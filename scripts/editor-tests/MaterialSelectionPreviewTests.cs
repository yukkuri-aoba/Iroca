// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 新しい選択(<see cref="ColorZone.UsesMaterialSelection"/>)のゾーンの、プレビューの経路。
    /// ウィンドウと zones JSON で作るゾーンは、選び方の既定(新しい選択)になる。new ColorZone で作るゾーンは旧い選択になるので、
    /// ここではゾーンの selectionMethod に Material を書く。
    /// <list type="bullet">
    /// <item>操作中と確定の一致(ProxyFromFull): 元の解像度の地図が無い最初の 1 回は作らず、地図ができたら作る。地図があっても、そのゾーンを
    /// 元の解像度で一度も選んでいない最初の 1 回は縮小の経路と同じ出力(粗くても先に出す)。一度選んだ後の操作中の変化画素は、
    /// 確定の出力を同じ縮小の鎖で縮めたものの変化画素と重なり、縮小した画像で選ぶ経路より遠くならない。</item>
    /// <item>ウィンドウの確定段の出力は、新しい選択でも SessionRecolor.Apply に同じ(ドラッグの追従と 2 回目以降の選択キャッシュを挟んで)。</item>
    /// <item>ドラッグ中のテクスチャの切り替え・ゾーンの削除で例外が出ず、借りた作業配列が全部返る(貸し出し中が元に戻る)。</item>
    /// </list>
    /// </summary>
    public class MaterialSelectionPreviewTests {
        // 表示(384)・操作中の縮小(512)より大きいので、操作中の段も走る。
        private const int W = 1024, H = 1024;

        private TestAssets _assets;
        private string _prefKey;
        private string _prefBefore;   // null = キーが無かった
        private IrocaWindow _win;
        private readonly List<string> _guids = new List<string>();

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
        }

        [TearDown]
        public void TearDown() {
            CloseWindow();
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var guid in _guids) {
                    foreach (var f in Directory.GetFiles(dir, guid + "*")) {
                        File.Delete(f);
                    }
                }
            }
            _assets.Dispose();
        }

        // ───────────── 操作中と確定の一致(API) ─────────────

        [Test]
        public unsafe void ProxyFromFull_IsMadeOnlyWithTheFullMap_AndStaysCloseToTheFinalOutput() {
            using (MaterialSelectionFlag.On()) {
                var image = Scene(W, H);
                var zone = new ColorZone {
                    name = "pf", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, tolerance = ZonesJsonDefaults.Tolerance,
                    sampleColor = new Color(30f / 255f, 60f / 255f, 200f / 255f, 1f), sampleColorSet = true,
                    targetColor = new Color(0.9f, 0.6f, 0.1f, 1f), targetColorSet = true,
                    sampleUV = new Vector2(0.05f, 0.5f),
                };
                zone.EnsureId();
                var zones = new List<ColorZone> { zone };
                var settings = RecolorSettings.Default;
                PixelProcessor.ComputeFitSize(W, H, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float pscale);

                var fullOut = (Color32[])image.Clone();
                PixelProcessor.ProcessPixelsArray(fullOut, W, H, null, zones, in settings, default);
                var fullSmall = PixelProcessor.BoxDownsample(fullOut, W, H, pw, ph, pscale);
                var rawSmall = PixelProcessor.BoxDownsample(image, W, H, pw, ph, pscale);
                Assert.Greater(Changed(fullSmall, rawSmall), 0, "テストの前提: 確定の出力が変わっている");

                var cache = new SelectionCache();
                try {
                    fixed (Color32* fp = image) {
                        var st = settings;
                        Assert.IsNull(PixelProcessor.TryCreateProxyFromFull(fp, W, H, in st, null, cache, zones),
                            "元の解像度の地図が無い最初の 1 回は作らない(縮小の道)");
                        var plain = PixelProcessor.BoxDownsample(image, W, H, pw, ph, pscale);
                        PixelProcessor.ProcessPixelsArray(plain, pw, ph, null, zones, in settings, default, sourcePixels: rawSmall);
                        double iouPlain = Iou(plain, fullSmall, rawSmall);

                        Color32* scenePx = fp;
                        cache.AcquireScene(W, H, () => new PixelProcessor.MaterialScene(scenePx, W, H)).Dispose();
                        var from = PixelProcessor.TryCreateProxyFromFull(fp, W, H, in st, null, cache, zones);
                        Assert.IsNotNull(from, "元の解像度の地図があれば元の解像度で選ぶ");
                        // 地図があっても、このゾーンを元の解像度で一度も選んでいない最初の 1 回は、縮小の経路で先に出す(同じ出力)。
                        var firstTime = PixelProcessor.BoxDownsample(image, W, H, pw, ph, pscale);
                        PixelProcessor.ProcessPixelsArray(firstTime, pw, ph, null, zones, in settings, default, sourcePixels: rawSmall, proxyFrom: from);
                        Assert.AreEqual(0, CountUnequal(plain, firstTime), "元の解像度で一度も選んでいないゾーンは、縮小の道と同じ出力");
                        // 元の解像度で一度選ぶと(確定の処理が記録する)、次からは元の解像度で選んで縮める。
                        var fullSel = new float[W * H];
                        fixed (float* fs = fullSel) {
                            PixelProcessor.SimulateSelection(fp, W, H, zone, in st, null, null, fs, default, cache);
                        }
                        var viaFull = PixelProcessor.BoxDownsample(image, W, H, pw, ph, pscale);
                        PixelProcessor.ProcessPixelsArray(viaFull, pw, ph, null, zones, in settings, default, sourcePixels: rawSmall, proxyFrom: from);
                        double iouFull = Iou(viaFull, fullSmall, rawSmall);
                        TestContext.WriteLine($"proxy IoU: 縮小の道 {iouPlain:F3} / 元の解像度の選択 {iouFull:F3}");
                        Assert.GreaterOrEqual(iouFull, 0.90, "操作中(元の解像度の選択)と確定の変化画素が重ならない");
                        Assert.GreaterOrEqual(iouFull, iouPlain - 1e-9, "元の解像度の選択が、縮小の道より確定から遠い");
                    }
                } finally {
                    cache.Dispose();
                }
            }
        }

        // 選択の境がなだらかな所(赤 → 青のぼかし)は、色移りの升の割合で塗る。操作中(元の解像度の選択を縮めた強さ)が
        // 升を持たないと、縁を固める段や統計の数え方が確定と変わって、色がずれる。
        [Test]
        public unsafe void ProxyFromFull_Blend_IsPaintedLikeTheFinalOutput() {
            using (MaterialSelectionFlag.On()) {
                var image = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        image[y * W + x] = Color32.Lerp(new Color32(200, 60, 60, 255), new Color32(60, 60, 200, 255), (x - 300) / 400f);
                    }
                }
                var zone = new ColorZone {
                    name = "se", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, tolerance = ZonesJsonDefaults.Tolerance,
                    sampleColor = new Color(200f / 255f, 60f / 255f, 60f / 255f, 1f), sampleColorSet = true,
                    targetColor = new Color(0.9f, 0.6f, 0.1f, 1f), targetColorSet = true,
                    sampleUV = new Vector2(0.1f, 0.5f),
                };
                zone.EnsureId();
                var zones = new List<ColorZone> { zone };
                var settings = RecolorSettings.Default;
                PixelProcessor.ComputeFitSize(W, H, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float pscale);
                var fullOut = (Color32[])image.Clone();
                var raw = PixelProcessor.BoxDownsample(image, W, H, pw, ph, pscale);
                var cache = new SelectionCache();
                try {
                    fixed (Color32* fp = image) {
                        // 確定の処理が、元の解像度の地図とゾーンの選択を記録する。
                        PixelProcessor.ProcessPixelsArray(fullOut, W, H, null, zones, in settings, default, selectionCache: cache, sourcePixels: image);
                        var from = PixelProcessor.TryCreateProxyFromFull(fp, W, H, in settings, null, cache, zones);
                        Assert.IsNotNull(from, "テストの前提: 元の解像度の選択で操作中を回す");
                        var stats = new Color32[pw * ph];
                        fixed (Color32* sp = stats) {
                            PixelProcessor.PointSampleInto(fp, W, H, sp, pw, ph, pscale);
                        }
                        var proxy = (Color32[])raw.Clone();
                        PixelProcessor.ProcessPixelsArray(proxy, pw, ph, null, zones, in settings, default, sourcePixels: raw, proxyFrom: from, statsPixels: stats);
                        var want = PixelProcessor.BoxDownsample(fullOut, W, H, pw, ph, pscale);
                        Assert.Greater(Changed(want, raw), 0, "テストの前提: 確定の出力が変わっている");
                        int worst = 0;
                        for (int i = 0; i < want.Length; i++) {
                            worst = Math.Max(worst, Math.Max(Math.Abs(want[i].r - proxy[i].r),
                                Math.Max(Math.Abs(want[i].g - proxy[i].g), Math.Abs(want[i].b - proxy[i].b))));
                        }
                        Assert.LessOrEqual(worst, 8, "操作中の境の色が確定と違う");
                    }
                } finally {
                    cache.Dispose();
                }
            }
        }

        // ───────────── ウィンドウ: 確定の出力・ドラッグの追従 ─────────────

        [Test]
        public void WindowFullStage_EqualsSessionRecolorApply_WithMaterialSelection() {
            using (MaterialSelectionFlag.On()) {
                var preview = Open("scene", Scene(W, H));
                var cacheBefore = preview.Pipeline.Selection;
                Assert.IsFalse(cacheBefore != null && cacheBefore.HasScene(W, H), "テストの前提: 最初は元の解像度の地図が無い");
                var state = JsonUtility.FromJson<IrocaSessionState>(JsonUtility.ToJson(_win.Editing.ToSaveState()));
                Assert.IsTrue(preview.TryGetTrueSourcePixels(_win.SourceTexture, out var src, out int w, out int h), "原本を読めない");
                var expected = src.ToArray();
                Assert.IsTrue(SessionRecolor.Apply(expected, w, h, state), "有効なゾーンが無い");

                Run(preview, dragOnly: false);   // 最初の 1 回(縮小の経路 → 確定。確定が元の解像度の地図を作る)
                AssertSamePixels(expected, preview.FullOutput.ToArray(), "確定段(1 回目)");
                Assert.IsTrue(preview.Pipeline.Selection.HasScene(W, H), "確定の後は元の解像度の地図が選択キャッシュにある");

                Run(preview, dragOnly: true);    // ドラッグの追従(元の解像度の選択で操作中を出す)
                Run(preview, dragOnly: false);   // 2 回目(選択キャッシュに当たる)
                AssertSamePixels(expected, preview.FullOutput.ToArray(), "確定段(ドラッグの後の 2 回目)");
            }
        }

        // ───────────── ウィンドウ: 途中の切り替えで例外が出ず、借りたものが返る ─────────────

        [Test]
        public void SwitchingTextureOrDeletingZoneDuringDrag_ThrowsNothing_AndReturnsEveryBuffer() {
            using (MaterialSelectionFlag.On()) {
                // AI のテストの後では、AI のサービスが前の画像を持っている。窓を閉じるとそれも手放されて数が合わないので、先に手放させる。
                MaskSuggestBridge.Service?.CancelAll();
                long pixelsBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
                var rented = RentedCounts();
                var other = _assets.WritePng("other", Scene(512, 512, shift: 40), 512, 512);
                _guids.Add(AssetDatabase.AssetPathToGUID(other));
                var otherTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(other);
                var preview = Open("scene", Scene(W, H));
                Run(preview, dragOnly: false);   // 元の解像度の地図を作っておく(次のドラッグが元の解像度の選択になる)

                // ドラッグ中(操作中の計算が走っている)にテクスチャを切り替える → 確定。
                preview.GeneratePreviewAsync(true);
                _win.SourceTexture = otherTexture;
                Run(preview, dragOnly: false);
                Assert.AreEqual(rented, RentedCounts(), "テクスチャの切り替えの後、借りた作業配列が返っていない");

                // ドラッグ中にゾーンを消す → 確定(有効なゾーンが無い)。
                preview.GeneratePreviewAsync(true);
                _win.Session.zones.Clear();
                Run(preview, dragOnly: false);
                Assert.AreEqual(rented, RentedCounts(), "ゾーンの削除の後、借りた作業配列が返っていない");

                CloseWindow();
                PreviewJobMainThread.Drain();
                Assert.AreEqual(rented, RentedCounts(), "窓を閉じた後、借りた作業配列が返っていない");
                Assert.AreEqual(pixelsBefore, IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), "窓を閉じた後、画素が残った");
            }
        }

        // ───────────── 手伝い ─────────────

        private PreviewView Open(string name, Color32[] pixels) {
            int side = (int)Math.Sqrt(pixels.Length);
            string path = _assets.WritePng(name, pixels, side, pixels.Length / side);
            string guid = AssetDatabase.AssetPathToGUID(path);
            _guids.Add(guid);
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            EditorPrefs.SetString(_prefKey, guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreSame(tex, _win.SourceTexture, "窓がテスト用のテクスチャを開いていない");
            var zone = new ColorZone {
                name = "blue",
                selectionMethod = SelectionMethod.Material,
                sampleColor = new Color(30f / 255f, 60f / 255f, 200f / 255f),
                sampleColorSet = true,
                targetColor = new Color(0.9f, 0.6f, 0.1f),
                targetColorSet = true,
                tolerance = 0.25f,
                sampleUV = new Vector2(0.05f, 0.5f),
            };
            zone.EnsureId();
            _win.Session.zones.Clear();
            _win.Session.zones.Add(zone);
            return _win.Preview;
        }

        private void CloseWindow() {
            if (_win == null) {
                return;
            }
            Undo.ClearUndo(_win);
            UnityEngine.Object.DestroyImmediate(_win);
            _win = null;
        }

        private static int[] RentedCounts() => new[] {
            WorkPools.Float.RentedCount, WorkPools.Bool.RentedCount, WorkPools.Byte.RentedCount,
            WorkPools.Rgba32.RentedCount, WorkPools.Int.RentedCount,
        };

        // 作り直して、概要段・確定段が終わるまでメインスレッドへの戻りを処理する。
        private static void Run(PreviewView preview, bool dragOnly) {
            preview.GeneratePreviewAsync(dragOnly);
            var watch = Stopwatch.StartNew();
            int idle = 0;
            while (idle < 3) {
                Assert.Less(watch.Elapsed.TotalSeconds, 120, "プレビューが終わらない");
                PreviewJobMainThread.Drain();
                idle = preview.IsGenerating ? 0 : idle + 1;
                Thread.Sleep(2);
            }
        }

        // 青い布(陰影・白い点の柄)と赤い帯。行 0 = 画像の下端。
        private static Color32[] Scene(int w, int h, int shift = 0) {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                float s = 0.7f + 0.3f * y / Mathf.Max(1, h - 1);
                for (int x = 0; x < w; x++) {
                    bool blueCloth = x < w * 7 / 10;
                    var c = blueCloth
                        ? new Color32((byte)(30 * s), (byte)(60 * s), (byte)(200 * s), 255)
                        : new Color32((byte)(200 * s), (byte)(40 * s), (byte)(40 * s), 255);
                    int dx = (x + shift) % 40 - 20, dy = y % 40 - 20;
                    if (blueCloth && dx * dx + dy * dy <= 16) {
                        c = new Color32(235, 235, 240, 255);
                    }
                    px[y * w + x] = c;
                }
            }
            return px;
        }

        private static bool Differs(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b))) > 2;

        private static int Changed(Color32[] a, Color32[] raw) {
            int n = 0;
            for (int i = 0; i < raw.Length; i++) {
                if (Differs(a[i], raw[i])) {
                    n++;
                }
            }
            return n;
        }

        // 1 成分でも違う画素の数(ビット一致の確かめ)。
        private static int CountUnequal(Color32[] a, Color32[] b) {
            int n = 0;
            for (int i = 0; i < a.Length; i++) {
                if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) {
                    n++;
                }
            }
            return n;
        }

        // 変化画素(元の縮小との差が 2 を超える画素)の IoU。
        private static double Iou(Color32[] proxyOut, Color32[] fullSmall, Color32[] rawSmall) {
            long inter = 0, uni = 0;
            for (int i = 0; i < rawSmall.Length; i++) {
                bool pc = Differs(proxyOut[i], rawSmall[i]), fc = Differs(fullSmall[i], rawSmall[i]);
                if (pc && fc) {
                    inter++;
                }
                if (pc || fc) {
                    uni++;
                }
            }
            return uni == 0 ? 1.0 : inter / (double)uni;
        }

        private static void AssertSamePixels(Color32[] expected, Color32[] actual, string what) {
            Assert.AreEqual(expected.Length, actual.Length, what + ": 画素数");
            for (int i = 0; i < expected.Length; i++) {
                var e = expected[i];
                var a = actual[i];
                if (e.r != a.r || e.g != a.g || e.b != a.b || e.a != a.a) {
                    Assert.Fail($"{what}: 画素 {i} が {e} ではなく {a}");
                }
            }
        }
    }
}
