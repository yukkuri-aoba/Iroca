// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 拡大表示の解像度の設定（「元の解像度」。<see cref="PreviewView.DetailFullResolution"/>。0.4.0 の計画の 1-1）。
    /// 元が 64×64・取り込みの Max Size が 32 のテクスチャで、オフなら 32、オンなら 64 の画素で拡大表示を作る。
    /// どちらでも、変更後の切り出し・変更前の切り出し（「元を表示」）・マスクの重ね表示が同じ格子・同じ範囲になること、
    /// 切り替えても色替えをやり直さず、確定段の出力（書き出しと同じもの）は変わらないことを確かめる。
    /// 見えている範囲から切り出しを決める所は GUI の中でしか動かないので、切り出しは範囲を指定して予約する
    /// （<see cref="DetailPreviewView.ScheduleRange"/>。範囲はタイルの格子で広がるので、テストは格子を小さくして
    /// 範囲がちょうどタイルの境目になるようにする）。
    /// </summary>
    public class DetailResolutionTests {
        private const int W = 64, H = 64, Import = 32;

        private TestAssets _assets;
        private string _path;
        private string _guid;
        private Texture2D _texture;
        private string _prefKey;
        private string _prefBefore;   // null = キーが無かった
        private bool _fullResBefore;
        private bool _fullResHadKey;
        private int _tileTexelsBefore;
        private IrocaWindow _win;

        // 大きな枠では見えているタイルが多い。下限の枚数で切ると、先読みが見えているタイルを追い出して毎回作り直す。
        [Test]
        public void TileCache_KeepsWhatTheViewNeeds_AboveTheDefaultLimit() {
            int saved = DetailTileGrid.TileTexels;
            DetailTileGrid.TileTexels = 2;
            var px = NativePixels.Allocate(64, 64);
            var cache = new DetailTileCache();
            try {
                var grid = DetailTileGrid.For(64, 64, 0.5f);
                Assert.Greater(grid.Columns * grid.Rows, DetailTileCache.MaxTiles, "テストの前提: 下限より多いタイル");
                cache.Retarget(grid, 1);
                cache.EnsureCapacity(grid.Columns * grid.Rows);
                for (int r = 0; r < grid.Rows; r++) {
                    for (int c = 0; c < grid.Columns; c++) {
                        Assert.IsTrue(cache.Prefetch(grid, 1, c, r, px));
                    }
                }
                Assert.AreEqual(grid.Columns * grid.Rows, cache.Count, "求めた枚数を控えていない");

                cache.Clear();
                cache.EnsureCapacity(1);
                cache.Retarget(grid, 1);
                for (int r = 0; r < grid.Rows; r++) {
                    for (int c = 0; c < grid.Columns; c++) {
                        Assert.IsTrue(cache.Prefetch(grid, 1, c, r, px));
                    }
                }
                Assert.AreEqual(DetailTileCache.MaxTiles, cache.Count, "下限を守っていない");
            } finally {
                cache.Clear();
                px.Release();
                DetailTileGrid.TileTexels = saved;
            }
        }

        // 取り込みで縦横比が変わる(1500×1000 → 1024×1024)と、土台の 1 画素の画面の大きさが縦と横で違う。拡大表示は
        // 画像の矩形にちょうど重なる(1 つの倍率で置くと縦に 1.5 倍へ伸び、ブラシ・スポイトの位置とずれていた)。
        [Test]
        public void DetailRect_AspectChangedOnImport_StaysOnTheImageRect() {
            var dv = new DetailPreviewView();
            var tex = new Texture2D(2, 2);
            try {
                dv.detailPreviewTexture = tex;
                dv.detailOriginX = dv.detailOriginY = 0;
                dv.detailCropW = dv.detailCropH = 1024;
                var image = new Rect(10f, 20f, 300f, 200f);   // 元の 3:2 の矩形
                Assert.AreEqual(image, dv.ComputeDetailScreenRect(image, 1024, 1024), "全体を覆う切り出し");

                // 行 0 は画像の下端なので、上半分の切り出しは原点の行が 512。
                dv.detailOriginY = 512;
                dv.detailCropH = 512;
                Assert.AreEqual(new Rect(10f, 20f, 300f, 100f), dv.ComputeDetailScreenRect(image, 1024, 1024), "上半分の切り出し");
            } finally { Object.DestroyImmediate(tex); }
        }

        // 画像は、枠の余白(と道具が覆う幅)の内側から外れない。空きより小さければ真ん中に置いて動かさず、大きければ、両端が余白の
        // 端に来る所までしか動かせない。
        [Test]
        public void Place_KeepsTheImageInsideTheFrame() {
            const float m = PreviewView.FrameMargin;
            foreach (float size in new[] { 50f, 380f, 400f, 900f, 5000f }) {
                foreach (var (start, end) in new[] { (0f, 0f), (120f, 0f), (0f, 60f), (120f, 60f) }) {
                    foreach (float want in new[] { 0f, 37f, -9000f, 9000f }) {
                        float pan = want;
                        float at = PreviewView.Place(size, 400f, start, end, ref pan);
                        string what = $"大きさ {size}・覆い {start}/{end}・ずらし {want}: {at}";
                        float a = start + m, b = 400f - end - m;
                        if (size <= b - a) {
                            Assert.AreEqual((a + b - size) * 0.5f, at, 1e-3f, "空きの真ん中でない。" + what);
                            Assert.AreEqual(0f, pan, "動かせないのにずれが残る。" + what);
                        } else {
                            Assert.LessOrEqual(at, a + 1e-3f, "始まりの側に空きができた。" + what);
                            Assert.GreaterOrEqual(at + size, b - 1e-3f, "終わりの側に空きができた。" + what);
                            float again = pan;
                            Assert.AreEqual(at, PreviewView.Place(size, 400f, start, end, ref again), 1e-3f, "同じずれで場所が変わる。" + what);
                        }
                    }
                }
            }
        }

        [SetUp]
        public void SetUp() {
            _fullResHadKey = EditorPrefs.HasKey(PreviewView.DetailFullResolutionPrefKey);
            _fullResBefore = PreviewView.DetailFullResolution;
            _tileTexelsBefore = DetailTileGrid.TileTexels;

            _assets = TestAssets.Create();
            _path = _assets.WritePng("detail", Scene(), W, H);
            var importer = (TextureImporter)AssetImporter.GetAtPath(_path);
            importer.maxTextureSize = Import;
            importer.SaveAndReimport();
            _guid = AssetDatabase.AssetPathToGUID(_path);
            _texture = AssetDatabase.LoadAssetAtPath<Texture2D>(_path);
            Assert.AreEqual((Import, Import), (_texture.width, _texture.height), "取り込みで縮んでいない(テストの前提が崩れている)");

            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
        }

        [TearDown]
        public void TearDown() {
            if (_win != null) {
                Undo.ClearUndo(_win);
                Object.DestroyImmediate(_win);
            }
            _win = null;
            PreviewView.DetailFullResolution = _fullResBefore;
            DetailTileGrid.TileTexels = _tileTexelsBefore;
            if (!_fullResHadKey) {
                EditorPrefs.DeleteKey(PreviewView.DetailFullResolutionPrefKey);
            }
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, _guid + "*")) {
                    File.Delete(f);
                }
            }
            _assets.Dispose();
        }

        [TestCase(false, TestName = "DetailLayersShareOneGrid(Off_ImportSize)")]
        [TestCase(true, TestName = "DetailLayersShareOneGrid(On_FullResolution)")]
        public void DetailLayersShareOneGrid(bool fullRes) {
            PreviewView.DetailFullResolution = fullRes;
            OpenWindow();
            var preview = _win.Preview;
            preview.Pipeline.DetailWanted = true;
            RunFullStage(preview);
            WaitForDetailBases(preview);

            int det = fullRes ? W : Import;
            Assert.AreEqual((det, det), (preview.DetailW, preview.DetailH), "拡大表示の寸法");
            var source = TrueSource(preview);
            var full = preview.FullOutput.ToArray();
            var expectedSource = fullRes ? source : WorkingResolution.ResizeArea(source, W, H, det, det);
            var expectedOutput = fullRes ? full : WorkingResolution.ResizeArea(full, W, H, det, det);
            Assert.AreNotEqual(Changed(source, full), 0, "色替えが起きていない(テストの前提が崩れている)");
            AssertSamePixels(expectedSource, preview.DetailSource.ToArray(), det, "拡大表示の変更前の土台");
            AssertSamePixels(expectedOutput, preview.DetailOutput.ToArray(), det, "拡大表示の変更後の土台");

            // 共通の「塗らない」の境目(元の画像の x = 16。拡大表示では det/4)をまたぐ範囲を等倍で切り出す
            // (格子を det/8 にして、範囲をちょうどタイルの境目にする)。
            DetailTileGrid.TileTexels = det / 8;
            int x0 = det / 8, y0 = det / 8, cw = det / 2, ch = det / 2;
            var dv = preview.DetailView;
            Assert.IsTrue(dv.ScheduleRange(x0, y0, x0 + cw, y0 + ch, 2f), "切り出しを予約しない");
            Wait(() => dv.HasPendingResult, "拡大表示の切り出し");
            dv.ApplyPendingResult();
            Assert.AreEqual((x0, y0, cw, ch), (dv.detailOriginX, dv.detailOriginY, dv.detailCropW, dv.detailCropH));
            var after = dv.detailPreviewTexture;
            Assert.AreEqual((cw, ch), (after.width, after.height), "変更後の切り出しの寸法");
            AssertSamePixels(Crop(expectedOutput, det, x0, y0, cw, ch), after.GetPixels32(), cw, "変更後の切り出し");

            Assert.IsTrue(dv.EnsureDetailRaw(), "変更前の切り出しを作れない");
            var before = dv.detailRawTexture;
            Assert.AreEqual((cw, ch), (before.width, before.height), "変更前の切り出しの寸法");
            AssertSamePixels(Crop(expectedSource, det, x0, y0, cw, ch), before.GetPixels32(), cw, "変更前の切り出し");

            var masks = _win._maskView;
            preview.RebuildDetailMaskOverlay();
            Wait(() => {
                masks.ApplyPendingDetailOverlay();
                return masks.DetailOverlayMatches(det, det, x0, y0, cw, ch, cw, ch);
            }, "マスクの重ね表示");
            var overlay = masks.detailMaskOverlayTexture;
            Assert.IsNotNull(overlay, "共通のマスクの重ね表示が無い");
            Assert.AreEqual((cw, ch), (overlay.width, overlay.height), "マスクの重ね表示の寸法");
            var ov = overlay.GetPixels32();
            int edge = det / 4 - x0;   // 切り出しの中で、塗らないの範囲が終わる列
            for (int y = 0; y < ch; y++) {
                for (int x = 0; x < cw; x++) {
                    bool covered = ov[y * cw + x].a > 0;
                    if (covered != x < edge) {
                        Assert.Fail($"マスクの重ね表示が切り出しとずれている: (x={x}, y={y}) が {(covered ? "塗らない" : "空き")}"
                                    + $"(塗らないは切り出しの x < {edge})");
                    }
                }
            }
        }

        [Test]
        public void Toggling_RebuildsTheDetailBaseWithoutRecoloring() {
            PreviewView.DetailFullResolution = false;
            OpenWindow();
            var preview = _win.Preview;
            preview.Pipeline.DetailWanted = true;
            RunFullStage(preview);
            WaitForDetailBases(preview);
            var fullRef = preview.FullOutput;
            var full = fullRef.ToArray();
            var shrunkByJob = preview.DetailOutput.ToArray();
            Assert.AreEqual(Import * Import, shrunkByJob.Length);

            PreviewView.DetailFullResolution = true;
            preview.SyncDetailResolution();
            Assert.IsFalse(preview.IsGenerating, "切り替えで色替えをやり直した");
            Assert.AreEqual((W, H), (preview.DetailW, preview.DetailH), "オン: 作業解像度で映す");
            Assert.AreSame(fullRef, preview.FullOutput, "確定段の出力が替わった");
            Assert.AreSame(preview.FullOutput, preview.DetailOutput, "オン: 確定段の出力をそのまま映す");
            Assert.IsNull(preview.DetailView.detailPreviewTexture, "前の寸法の切り出しが残っている");

            PreviewView.DetailFullResolution = false;
            preview.SyncDetailResolution();
            Assert.IsFalse(preview.IsGenerating, "切り替えで色替えをやり直した");
            Assert.AreEqual((Import, Import), (preview.DetailW, preview.DetailH), "オフ: 取り込み後の寸法で映す");
            // 縮めた原本・出力は背景で作る(メインスレッドでは縮めない)。
            WaitForDetailBases(preview);
            Assert.IsFalse(preview.IsGenerating, "切り替えで色替えをやり直した");
            Assert.AreSame(fullRef, preview.FullOutput, "確定段の出力が替わった");
            AssertSamePixels(shrunkByJob, preview.DetailOutput.ToArray(), Import, "オフへ戻して縮めたものと、確定段のジョブが縮めたもの");
            AssertSamePixels(full, preview.FullOutput.ToArray(), W, "確定段の出力");
        }

        // 差分表示の間に作り始めた切り出しは、同じ範囲の変更前の切り出しを持ってくる(差分はこの 2 枚から GPU で描く。1-2)。
        // それは「元を表示」と同じメソッド(EnsureDetailRaw)がその場で作るものと同じ画素で、同じ範囲なら作り直さない。
        [Test]
        public void DiffMode_CropBringsTheSameBeforeCropAsEnsureDetailRaw()
            => AssertCropBringsTheSameBeforeCrop(preview => preview.diffMode = true);

        // 前後比較も同じ(変更前を左に並べる)。以前は差分表示だけが持ってきて、前後比較では拡大してパンするたびに
        // 描画の途中で変更前を組み立てていた。
        [Test]
        public void ComparisonMode_CropBringsTheSameBeforeCropAsEnsureDetailRaw()
            => AssertCropBringsTheSameBeforeCrop(preview => preview.comparisonMode = true);

        // 「元を表示」も同じ(切り替えたままにできる見せ方なので、拡大してパンするたびに描画の途中で組み立てていた)。
        [Test]
        public void OriginalMode_CropBringsTheSameBeforeCropAsEnsureDetailRaw()
            => AssertCropBringsTheSameBeforeCrop(preview => preview.originalMode = true);

        // 変更前を見せなくなった後に倍率を変えたら、もう使わない前の倍率の変更前のタイルを手放す。同じ倍率の間は残す
        // (「元を表示」を何度も切り替えるとき、描画の途中で作り直さない)。
        [Test]
        public void BeforeTiles_OfTheOldZoom_AreReleasedWhenNotShown() {
            PreviewView.DetailFullResolution = true;   // 土台は 64×64
            OpenWindow();
            var preview = _win.Preview;
            RunFullStage(preview);
            DetailTileGrid.TileTexels = 4;
            var dv = preview.DetailView;
            preview.originalMode = true;
            Show(dv, 8, 8, 32, 32);
            Assert.Greater(dv.BeforeTiles.Count, 0, "前提: 変更前のタイルがある");

            preview.originalMode = false;
            dv.ReleaseDetailRaw();
            int held = dv.BeforeTiles.Count;
            Show(dv, 16, 16, 40, 40);
            Assert.AreEqual(held, dv.BeforeTiles.Count, "同じ倍率なのに手放した");

            Assert.IsTrue(dv.ScheduleRange(16, 16, 40, 40, 0.25f), "切り出しを予約しない");
            Assert.AreEqual(0, dv.BeforeTiles.Count, "前の倍率の変更前のタイルが残っている");
        }

        private void AssertCropBringsTheSameBeforeCrop(System.Action<PreviewView> setMode) {
            PreviewView.DetailFullResolution = false;
            OpenWindow();
            var preview = _win.Preview;
            preview.Pipeline.DetailWanted = true;
            RunFullStage(preview);
            WaitForDetailBases(preview);
            setMode(preview);
            var dv = preview.DetailView;
            // 縮めて切り出す(表示の 1 画素に元の 2×2 画素。タイルは元の 8 画素四方を 4 画素四方に縮める)。
            DetailTileGrid.TileTexels = 4;
            Assert.IsTrue(dv.ScheduleRange(3, 5, 23, 23, 0.5f), "切り出しを予約しない");
            Wait(() => dv.HasPendingResult, "拡大表示の切り出し");
            dv.ApplyPendingResult();
            var raw = dv.detailRawTexture;
            var after = dv.detailPreviewTexture;
            Assert.IsNotNull(raw, "差分表示・前後比較の間の切り出しが、変更前の切り出しを持ってこない");
            Assert.AreEqual((0, 0, 24, 24), (dv.detailOriginX, dv.detailOriginY, dv.detailCropW, dv.detailCropH),
                "範囲を覆うタイルの並び(元の 8 画素四方 × 3)");
            Assert.AreEqual((12, 12), (after.width, after.height), "変更後の切り出しの寸法");
            Assert.AreEqual((after.width, after.height), (raw.width, raw.height), "変更前の切り出しの寸法");
            var fromJob = raw.GetPixels32();
            int version = dv.detailRawVersion;
            Assert.IsTrue(dv.EnsureDetailRaw());
            Assert.AreEqual(version, dv.detailRawVersion, "同じ範囲なのに作り直した");

            dv.ReleaseDetailRaw();
            Assert.IsTrue(dv.EnsureDetailRaw(), "変更前の切り出しを作れない");
            AssertSamePixels(dv.detailRawTexture.GetPixels32(), fromJob, after.width, "ジョブの変更前の切り出しと、その場で作ったもの");
        }

        // 切り出しの細かさは画面の画素に合わせる(Mac の Retina・Windows の表示倍率)。pt に合わせると、拡大率 200% の画面で
        // 半分の細かさになってぼけ、全体表示では切り出しそのものが出なかった。
        [Test]
        public void Crop_FollowsTheDisplayScale() {
            PreviewView.DetailFullResolution = true;   // 土台は 64×64
            OpenWindow();
            var preview = _win.Preview;
            RunFullStage(preview);
            DetailTileGrid.TileTexels = 4;
            var dv = preview.DetailView;

            // 全体表示(1 画素 = 1pt)は、拡大率 100% なら切り出しが要らず、200% なら要る。
            Assert.IsFalse(DetailPreviewView.NeedsDetail(1f, 1f), "拡大率 100% の全体表示");
            Assert.IsTrue(DetailPreviewView.NeedsDetail(1f, 2f), "拡大率 200% の全体表示");

            // 土台の 64 画素を 32pt に映す(元の 1 画素が 0.5pt)。
            foreach (var (pixelsPerPoint, width) in new[] { (1f, 32), (2f, 64) }) {
                Assert.IsTrue(dv.ScheduleRange(0, 0, 64, 64, DetailPreviewView.TileScale(0.5f, 0.5f, pixelsPerPoint)), "切り出しを予約しない");
                Wait(() => dv.HasPendingResult, "拡大表示の切り出し");
                dv.ApplyPendingResult();
                Assert.AreEqual((64, width), (dv.detailCropW, dv.detailPreviewTexture.width), $"32pt = 画面の {width} 画素");
            }
        }

        // 拡大表示はタイルを並べて作る(0.4.0 の計画の 3.5 の案 A)。並べたものはタイルを 1 枚ずつ縮めたものと同じで、
        // パンではキャッシュにあるタイルを使う(見えている範囲の周り 1 枚分は先読みしてある)。タイルの並びが変わらなければ
        // 作り直さず、確定段の出力が新しくなったら作り直す。
        [Test]
        public void Tiles_AreReusedOnPan_AndRebuiltForANewOutput() {
            PreviewView.DetailFullResolution = true;   // 土台は 64×64
            OpenWindow();
            var preview = _win.Preview;
            RunFullStage(preview);
            DetailTileGrid.TileTexels = 4;   // 元の 8 画素四方を 4 画素四方に縮める(8×8 枚)
            var dv = preview.DetailView;
            var cache = dv.AfterTiles;

            // タイル 1〜3 列 × 1〜3 行を並べる。周りの 1 枚分(0〜4)も先読みする。
            Show(dv, 8, 8, 32, 32);
            Assert.AreEqual((8, 8, 24, 24), (dv.detailOriginX, dv.detailOriginY, dv.detailCropW, dv.detailCropH));
            Assert.AreEqual(25, cache.ComputedTiles, "並べた 9 枚と先読みの 16 枚");
            AssertSamePixels(TilesShrunkAlone(preview.DetailOutput.ToArray(), 1, 1, 4, 4),
                dv.detailPreviewTexture.GetPixels32(), 12, "並べたタイルと、1 枚ずつ縮めたもの");

            // 同じタイルの並びに収まる範囲なら作り直さない。
            Assert.IsFalse(dv.ScheduleRange(9, 9, 31, 31, 0.5f), "同じタイルの並びなのに作り直した");

            // 1 枚分パンする。並べる 9 枚はキャッシュにあるので作らない(作るのは新しい周りの 9 枚だけ)。
            Show(dv, 16, 16, 40, 40);
            Assert.AreEqual(34, cache.ComputedTiles, "パンで、控えにあるタイルを作り直した");
            AssertSamePixels(TilesShrunkAlone(preview.DetailOutput.ToArray(), 2, 2, 5, 5),
                dv.detailPreviewTexture.GetPixels32(), 12, "パンした後の並び");

            // 確定段の出力が新しくなったら、同じ並びでも作り直す(前の出力のタイルは使わない)。
            _win.Session.zones[0].targetColor = new Color(0.9f, 0.8f, 0.1f);
            RunFullStage(preview);
            Show(dv, 16, 16, 40, 40);
            Assert.AreEqual(34 + 9 + 16, cache.ComputedTiles, "新しい出力のタイルを並べる 9 枚と先読みの 16 枚");
            AssertSamePixels(TilesShrunkAlone(preview.DetailOutput.ToArray(), 2, 2, 5, 5),
                dv.detailPreviewTexture.GetPixels32(), 12, "新しい出力の並び");
        }

        // 範囲 [x0,x1)×[y0,y1) を、元の 1 画素が画面の 0.5 画素の倍率で並べ、届くのと先読みが終わるのを待つ。
        private static void Show(DetailPreviewView dv, int x0, int y0, int x1, int y1) {
            Assert.IsTrue(dv.ScheduleRange(x0, y0, x1, y1, 0.5f), "切り出しを予約しない");
            Wait(() => dv.HasPendingResult, "拡大表示の切り出し");
            dv.ApplyPendingResult();
            Wait(() => !dv.IsPrefetching, "先読み");
        }

        // 64×64 の出力のタイル(元の 8 画素四方)を 1 枚ずつ 4 画素四方へ縮めて、列 [c0,c1) × 行 [r0,r1) を並べたもの。
        private static Color32[] TilesShrunkAlone(Color32[] output, int c0, int r0, int c1, int r1) {
            int ow = (c1 - c0) * 4, oh = (r1 - r0) * 4;
            var dst = new Color32[ow * oh];
            for (int r = r0; r < r1; r++) {
                for (int c = c0; c < c1; c++) {
                    var tile = PixelProcessor.BoxDownsampleRegion(output, W, c * 8, r * 8, 8, 8, 4, 4, 0.5f);
                    for (int y = 0; y < 4; y++) {
                        System.Array.Copy(tile, y * 4, dst, ((r - r0) * 4 + y) * ow + (c - c0) * 4, 4);
                    }
                }
            }
            return dst;
        }

        // 確定段が走っている間に切り替えても、終わったときの拡大表示の土台は設定どおりで、確定段の出力と食い違わない。
        [TestCase(false, TestName = "TogglingWhileGenerating_EndsConsistent(ToOn)")]
        [TestCase(true, TestName = "TogglingWhileGenerating_EndsConsistent(ToOff)")]
        public void TogglingWhileGenerating_EndsConsistent(bool startFullRes) {
            PreviewView.DetailFullResolution = startFullRes;
            OpenWindow();
            var preview = _win.Preview;
            preview.Pipeline.DetailWanted = true;
            preview.GeneratePreviewAsync();
            PreviewView.DetailFullResolution = !startFullRes;
            preview.SyncDetailResolution();
            Drain(preview);
            WaitForDetailBases(preview);

            Assert.IsNotNull(preview.FullOutput, "確定段の出力が無い");
            var full = preview.FullOutput.ToArray();
            int det = startFullRes ? Import : W;
            Assert.AreEqual((det, det), (preview.DetailW, preview.DetailH), "拡大表示の寸法");
            Assert.IsNotNull(preview.DetailOutput, "拡大表示の変更後の土台が無い");
            var expected = det == W ? full : WorkingResolution.ResizeArea(full, W, H, det, det);
            AssertSamePixels(expected, preview.DetailOutput.ToArray(), det, "拡大表示の変更後の土台");
        }

        // 拡大表示が要らない間(倍率が低い)は、確定しても取り込み後の寸法へ縮めない(原本も縮めない)。寸法だけは決まっている
        // (拡大表示の座標と、拡大表示が要るかの判定に使う)。
        [Test]
        public void DetailNotWanted_FinalDoesNotShrink() {
            PreviewView.DetailFullResolution = false;
            OpenWindow();
            var preview = _win.Preview;
            var p = preview.Pipeline;
            p.DetailWanted = false;
            RunFullStage(preview);
            RunFullStage(preview);
            Assert.AreEqual((Import, Import), (preview.DetailW, preview.DetailH), "拡大表示の寸法");
            Assert.IsFalse(p.BuildingDetailBases, "要らないのに縮めている");
            Assert.IsNull(p.DetailSource, "要らないのに原本を縮めた");
            Assert.IsNull(p.DetailOutput, "要らないのに確定段の出力を縮めた");

            // 拡大して縮めた後に拡大をやめて確定すると、古くなった出力の縮小は手放し、作り直さない。
            p.DetailWanted = true;
            WaitForDetailBases(preview);
            p.DetailWanted = false;
            RunFullStage(preview);
            Assert.IsNull(p.DetailOutput, "古くなった出力の縮小を持っている・作り直した");
            Assert.IsFalse(p.BuildingDetailBases, "要らないのに縮めている");
        }

        // 拡大表示が要るようになったら、背景で縮めて届ける(メインスレッドでは縮めない)。中身は、拡大したまま確定したときに
        // 確定段のジョブが縮めるもの(今までの作り)と全画素一致。拡大したままの確定は、前の縮小を使い回す。
        [Test]
        public void DetailWanted_BuildsInBackground_SameAsTheFinalJobShrink() {
            PreviewView.DetailFullResolution = false;
            OpenWindow();
            var preview = _win.Preview;
            var p = preview.Pipeline;
            int ready = 0;
            p.DetailBasesReady += () => ready++;
            RunFullStage(preview);
            Assert.IsNull(p.DetailOutput, "前提: まだ縮めていない");

            p.DetailWanted = true;
            Assert.IsNull(p.DetailSource, "原本をメインスレッドで縮めた");
            Assert.IsNull(p.DetailOutput, "確定段の出力をメインスレッドで縮めた");
            Assert.IsTrue(p.BuildingDetailBases, "縮めるジョブを始めていない");
            WaitForDetailBases(preview);
            Assert.Greater(ready, 0, "届いたことを知らせていない");
            Assert.IsFalse(preview.IsGenerating, "色替えをやり直した");
            var source = TrueSource(preview);
            var full = preview.FullOutput.ToArray();
            AssertSamePixels(WorkingResolution.ResizeArea(source, W, H, Import, Import), p.DetailSource.ToArray(), Import,
                "背景で縮めた原本");
            var byBackground = p.DetailOutput.ToArray();
            AssertSamePixels(WorkingResolution.ResizeArea(full, W, H, Import, Import), byBackground, Import, "背景で縮めた出力");

            // 拡大したまま同じ入力で確定し直す: 確定段のジョブが縮めたものと同じ画素。
            RunFullStage(preview);
            Assert.IsFalse(p.BuildingDetailBases, "確定段が縮めたのに、背景でも縮めている");
            var firstByJob = p.DetailOutput;
            Assert.IsNotNull(firstByJob, "拡大している間の確定段が縮めていない");
            AssertSamePixels(byBackground, firstByJob.ToArray(), Import, "背景の縮小と確定段のジョブの縮小");
            // もう 1 回確定すると、前の前の縮小(誰も読んでいない)を使い回す。
            RunFullStage(preview);
            RunFullStage(preview);
            Assert.AreSame(firstByJob, p.DetailOutput, "寸法が同じで誰も読んでいない縮小を使い回していない");
            AssertSamePixels(byBackground, p.DetailOutput.ToArray(), Import, "使い回した縮小");
        }

        // 縮めている途中でテクスチャを替えても、古い原本の縮小は新しいテクスチャに当たらず、閉じた後にヒープの外の画素が残らない。
        [Test]
        public void SwitchingTextureWhileShrinking_DoesNotApplyTheOldResult() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            PreviewView.DetailFullResolution = false;
            var other = Scene();
            for (int i = 0; i < other.Length; i++) {
                other[i] = new Color32(other[i].b, other[i].r, other[i].g, 255);
            }
            string otherPath = _assets.WritePng("detail_other", other, W, H);
            var importer = (TextureImporter)AssetImporter.GetAtPath(otherPath);
            importer.maxTextureSize = Import;
            importer.SaveAndReimport();
            var otherTex = AssetDatabase.LoadAssetAtPath<Texture2D>(otherPath);
            string otherGuid = AssetDatabase.AssetPathToGUID(otherPath);
            try {
                OpenWindow();
                var preview = _win.Preview;
                var p = preview.Pipeline;
                RunFullStage(preview);
                p.DetailWanted = true;
                Assert.IsTrue(p.BuildingDetailBases, "縮めるジョブを始めていない");
                // 計算は済んでいても受け取り(メインスレッド)の前に替える。
                Thread.Sleep(50);
                _win.SwitchSourceTexture(otherTex);
                Assert.IsNull(p.DetailSource, "替えた後に古い原本の縮小が残っている");
                Assert.IsNull(p.DetailOutput, "替えた後に古い出力の縮小が残っている");
                for (int i = 0; i < 20; i++) {
                    PreviewJobMainThread.Drain();
                    Thread.Sleep(2);
                }
                Assert.IsNull(p.DetailOutput, "古い出力の縮小が新しいテクスチャに当たった");
                Assert.IsTrue(p.DetailSource == null || ReferenceEquals(p.Sources.Texture, otherTex),
                    "古い原本の縮小が新しいテクスチャに当たった");

                // 新しいテクスチャで確定すると、その原本・出力を縮めたものになる。
                RunFullStage(preview);
                WaitForDetailBases(preview);
                Assert.AreSame(otherTex, p.Sources.Texture);
                Assert.IsTrue(preview.TryGetTrueSourcePixels(otherTex, out var src, out _, out _));
                AssertSamePixels(WorkingResolution.ResizeArea(src.ToArray(), W, H, Import, Import), p.DetailSource.ToArray(),
                    Import, "新しい原本の縮小");
                AssertSamePixels(WorkingResolution.ResizeArea(preview.FullOutput.ToArray(), W, H, Import, Import),
                    p.DetailOutput.ToArray(), Import, "新しい出力の縮小");

                // 縮めている途中で閉じても残らない。
                p.DetailWanted = false;
                Assert.IsFalse(p.BuildingDetailBases);
                preview.InvalidateSourceCache();
                RunFullStage(preview);
                p.DetailWanted = true;
                Undo.ClearUndo(_win);
                Object.DestroyImmediate(_win);
                _win = null;
                Wait(() => IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels) == before, "閉じた後の画素の解放");
            } finally {
                foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                    if (!Directory.Exists(dir)) {
                        continue;
                    }
                    foreach (var f in Directory.GetFiles(dir, otherGuid + "*")) {
                        File.Delete(f);
                    }
                }
            }
        }

        // 手を止めたとき(作業配列を返す時期)に拡大表示していなければ、縮めた原本・出力を手放す。拡大すれば背景で作り直す
        // (中身は同じ)。拡大している間は手放さない。
        [Test]
        public void IdleTrim_ReleasesTheShrunkBasesOnlyWhenNotZoomed() {
            int savedIdle = NativeMemoryLifecycle.IdleTrimMilliseconds;
            NativeMemoryLifecycle.IdleTrimMilliseconds = 200;
            try {
                PreviewView.DetailFullResolution = false;
                OpenWindow();
                var preview = _win.Preview;
                var p = preview.Pipeline;
                p.DetailWanted = true;
                RunFullStage(preview);
                WaitForDetailBases(preview);
                var shrunk = p.DetailOutput.ToArray();

                // 拡大している間は、手を止めても手放さない。
                WaitIdleTrim();
                Assert.IsNotNull(p.DetailSource, "拡大しているのに原本の縮小を手放した");
                Assert.IsNotNull(p.DetailOutput, "拡大しているのに出力の縮小を手放した");

                // 手放す時期は上の待ちで 1 回過ぎている。拡大をやめたところから数え直す(計算が無くても手放す)。
                p.DetailWanted = false;
                Assert.IsNotNull(p.DetailOutput, "前提: 拡大をやめただけではすぐには手放さない");
                long held = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
                WaitIdleTrim();
                Assert.IsNull(p.DetailSource, "拡大していないのに原本の縮小を手放さない");
                Assert.IsNull(p.DetailOutput, "拡大していないのに出力の縮小を手放さない");
                Assert.Less(IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), held, "画素が減っていない");

                p.DetailWanted = true;
                WaitForDetailBases(preview);
                AssertSamePixels(shrunk, p.DetailOutput.ToArray(), Import, "作り直した出力の縮小");
            } finally {
                NativeMemoryLifecycle.IdleTrimMilliseconds = savedIdle;
            }
        }

        // 拡大していない間に色替えの結果が変わったら、表示中の切り出しを捨てる(次に拡大した瞬間に前の色の四角が重ならない)。
        // 変わっていなければ残す(拡大し直したとき、作り直しが届くまでの間に描く)。
        [Test]
        public void NotZoomed_DropsTheShownCropOnlyWhenItIsStale() {
            PreviewView.DetailFullResolution = true;   // 土台は 64×64
            OpenWindow();
            var preview = _win.Preview;
            RunFullStage(preview);
            DetailTileGrid.TileTexels = 4;
            var dv = preview.DetailView;
            Show(dv, 8, 8, 32, 32);

            Assert.IsFalse(dv.ShownStale, "同じ出力なのに古いと見なした");
            preview.ReleaseDetailWhileNotZoomed();
            Assert.IsNotNull(dv.detailPreviewTexture, "古くない切り出しまで捨てた");

            _win.Session.zones[0].targetColor = new Color(0.9f, 0.8f, 0.1f);
            RunFullStage(preview);
            Assert.IsTrue(dv.ShownStale, "確定段の出力が新しくなったのに古いと見なさない");
            preview.ReleaseDetailWhileNotZoomed();
            Assert.IsNull(dv.detailPreviewTexture, "拡大していない間に古くなった切り出しが残っている");
            Assert.IsFalse(dv.ShownStale);
        }

        // 確定の結果が届いたら、その前に届いていてまだ貼っていない切り出し(古い出力のもの)は貼らずに捨てる。
        // 貼ると、新しい色の上に前の色の四角が出る(ドラッグの追従でも同じ)。
        [Test]
        public void FinalResult_DiscardsTheCropThatArrivedForTheOldOutput() {
            PreviewView.DetailFullResolution = true;   // 土台は 64×64
            OpenWindow();
            var preview = _win.Preview;
            RunFullStage(preview);
            preview.ApplyPendingResults();
            DetailTileGrid.TileTexels = 4;
            var dv = preview.DetailView;
            Show(dv, 8, 8, 32, 32);

            // 前の出力で次の切り出しを作り、届いたところ(まだ貼っていない)で確定段をやり直す。
            Assert.IsTrue(dv.ScheduleRange(16, 16, 40, 40, 0.5f), "切り出しを予約しない");
            Wait(() => dv.HasPendingResult, "拡大表示の切り出し");
            _win.Session.zones[0].targetColor = new Color(0.9f, 0.8f, 0.1f);
            RunFullStage(preview);
            Assert.IsTrue(dv.HasPendingResult, "前提: 前の出力の切り出しが届いたまま");

            preview.ApplyPendingResults();
            Assert.IsFalse(dv.HasPendingResult, "前の出力の切り出しが残っている");
            Assert.AreEqual((8, 8), (dv.detailOriginX, dv.detailOriginY), "前の出力の切り出しを貼った");
        }

        // 別のテクスチャへ切り替えたら、新しいテクスチャの結果が届くまで前のテクスチャの絵を出さない(その上のクリックが
        // 新しいテクスチャに適用される)。届いたら、前のテクスチャで拡大していた倍率と位置は戻し、比較のモードは残す。
        [Test]
        public void SwitchingTexture_HidesTheOldPicture_AndResetsTheZoom() {
            var other = Scene();
            string otherPath = _assets.WritePng("detail_other", other, W, H);
            var otherTex = AssetDatabase.LoadAssetAtPath<Texture2D>(otherPath);
            string otherGuid = AssetDatabase.AssetPathToGUID(otherPath);
            try {
                OpenWindow();
                var preview = _win.Preview;
                RunFullStage(preview);
                preview.ApplyPendingResults();
                Assert.IsTrue(preview.HasFrameForCurrentTexture, "前提: 今のテクスチャの結果を出している");
                preview.previewZoom = 4f;
                preview.comparisonMode = true;

                _win.SwitchSourceTexture(otherTex);
                Assert.IsNotNull(preview.previewTexture, "前提: 前のテクスチャの絵が残っている");
                Assert.IsFalse(preview.HasFrameForCurrentTexture, "切り替えた直後に前のテクスチャの絵を出す");

                RunFullStage(preview);
                preview.ApplyPendingResults();
                Assert.IsTrue(preview.HasFrameForCurrentTexture, "新しいテクスチャの結果を出さない");
                Assert.AreEqual(1f, preview.previewZoom, "前のテクスチャの倍率が残っている");
                Assert.IsTrue(preview.comparisonMode, "比較のモードを戻した");
            } finally {
                foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                    if (!Directory.Exists(dir)) {
                        continue;
                    }
                    foreach (var f in Directory.GetFiles(dir, otherGuid + "*")) {
                        File.Delete(f);
                    }
                }
            }
        }

        // 計算が無いまま手放す時期を過ぎ、メインスレッドへの戻りを捌き終えるまで待つ。
        private static void WaitIdleTrim() {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalMilliseconds < NativeMemoryLifecycle.IdleTrimMilliseconds * 4) {
                PreviewJobMainThread.Drain();
                Thread.Sleep(10);
            }
            PreviewJobMainThread.Drain();
        }

        // ───────────── 手順 ─────────────

        // 赤い帯の大部分を色替えし、共通の「塗らない」で左の 16 列を外す。
        private void OpenWindow() {
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreSame(_texture, _win.SourceTexture, "窓がテスト用のテクスチャを開いていない");
            var zone = new ColorZone {
                name = "red",
                sampleColor = new Color(0.78f, 0.16f, 0.16f),
                sampleColorSet = true,
                targetColor = new Color(0.10f, 0.60f, 0.60f),
                targetColorSet = true,
                tolerance = 0.25f,
            };
            zone.EnsureId();
            _win.Session.zones.Clear();
            _win.Session.zones.Add(zone);
            var region = new bool[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < 16; x++) {
                    region[y * W + x] = true;
                }
            }
            Assert.IsTrue(_win._maskView.ApplyRegion(region,
                new MaskPaintView.MaskDestination(null, MaskRegionOp.DontPaintHere), out _), "共通の塗らない");
        }

        private static void RunFullStage(PreviewView preview) {
            preview.GeneratePreviewAsync();
            Drain(preview);
            Assert.IsNotNull(preview.FullOutput, "確定段の出力が無い");
            Assert.AreEqual(W * H, preview.FullOutput.Length);
        }

        // 概要段・確定段が終わるまでメインスレッドへの戻りを捌く(WindowOutputParityTests と同じ待ち方)。
        private static void Drain(PreviewView preview) {
            var watch = Stopwatch.StartNew();
            int idle = 0;
            while (idle < 3) {
                Assert.Less(watch.Elapsed.TotalSeconds, 60, "プレビューが終わらない");
                PreviewJobMainThread.Drain();
                idle = preview.IsGenerating ? 0 : idle + 1;
                Thread.Sleep(2);
            }
        }

        // 拡大表示の土台(取り込み後の寸法へ縮めた原本・出力)を背景で縮め終えるまで待つ(要るとき = DetailWanted だけ作る)。
        private static void WaitForDetailBases(PreviewView preview) {
            var p = preview.Pipeline;
            Wait(() => !p.BuildingDetailBases && p.DetailSource != null && p.DetailOutput != null, "拡大表示の土台の縮小");
        }

        private static void Wait(System.Func<bool> done, string what) {
            var watch = Stopwatch.StartNew();
            while (true) {
                PreviewJobMainThread.Drain();
                if (done()) {
                    return;
                }
                Assert.Less(watch.Elapsed.TotalSeconds, 30, what + "が終わらない");
                Thread.Sleep(2);
            }
        }

        private Color32[] TrueSource(PreviewView preview) {
            Assert.IsTrue(preview.TryGetTrueSourcePixels(_texture, out var src, out int w, out int h), "原本を読めない");
            Assert.AreEqual((W, H), (w, h), "作業解像度は元の解像度");
            return src.ToArray();
        }

        // ───────────── 入力と比べ方 ─────────────

        // 左半分は赤、右半分は青。縦に陰影をつけ、1 画素おきに明るさを変える(縮めると平均の値になり、間引きとは違う)。
        // 行 0 = 画像の下端。
        private static Color32[] Scene() {
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                float s = 0.6f + 0.4f * y / (H - 1);
                for (int x = 0; x < W; x++) {
                    float k = ((x + y) & 1) == 0 ? s : s * 0.85f;
                    px[y * W + x] = x < W / 2 ? Shade(200, 40, 40, k) : Shade(40, 90, 200, k);
                }
            }
            return px;
        }

        private static Color32 Shade(int r, int g, int b, float s)
            => new Color32((byte)(r * s), (byte)(g * s), (byte)(b * s), 255);

        private static Color32[] Crop(Color32[] px, int w, int x0, int y0, int cw, int ch) {
            var dst = new Color32[cw * ch];
            for (int y = 0; y < ch; y++) {
                System.Array.Copy(px, (y0 + y) * w + x0, dst, y * cw, cw);
            }
            return dst;
        }

        private static int Changed(Color32[] a, Color32[] b) {
            int n = 0;
            for (int i = 0; i < a.Length; i++) {
                if (!Same(a[i], b[i])) {
                    n++;
                }
            }
            return n;
        }

        private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

        private static void AssertSamePixels(Color32[] expected, Color32[] actual, int w, string what) {
            Assert.AreEqual(expected.Length, actual.Length, what + ": 寸法が違う");
            int diff = 0, first = -1;
            for (int i = 0; i < expected.Length; i++) {
                if (!Same(expected[i], actual[i])) {
                    diff++;
                    if (first < 0) {
                        first = i;
                    }
                }
            }
            if (diff > 0) {
                Assert.Fail($"{what}: {diff} 画素が違う。最初は (x={first % w}, y={first / w}) で {expected[first]} と {actual[first]}");
            }
        }
    }
}
