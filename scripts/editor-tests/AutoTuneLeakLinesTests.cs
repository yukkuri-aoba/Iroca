// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 漏れの確かめの線の段を通す合成の絵(256 × 256、下原点の行)。golden の scripts/golden/test_leak_lines.py と同じ場面
    /// (そちらでハーネスの --autotune-script に通して、B を外し・線の候補が 1 つ出て・線の提案が通ることを確かめてある)。
    /// クリックする明るい水色の部品 A(ツヤの帯つき)と、その上の白い部品 B(下の端から水色のなだらかな陰。陰の濃い所だけが
    /// 塗られて B は外れる)。B の白い所に白より少し暗い平らな淡い水色の線(幅 9・長さ 60)。
    /// シナリオ: 証拠 = A、自動・細かい提案 = B、線の提案 = 線。
    /// </summary>
    internal static class LinesScene {
        public const int W = 256, H = 256;
        public const int ClickX = 128, ClickY = 50;

        public static bool InA(int x, int y) => y >= 10 && y < 90 && x >= 20 && x < 236;
        public static bool InB(int x, int y) => y >= 120 && y < 250 && x >= 20 && x < 236;
        public static bool InLine(int x, int y) => x >= 100 && x < 109 && y >= 175 && y < 235;
        private static bool InSheen(int x, int y) => InA(x, y) && y >= 40 && y < 50 && x >= 60 && x < 180;

        public static Color32[] Image() {
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    var c = new Color32(120, 120, 120, 255);
                    if (InSheen(x, y)) {
                        c = new Color32(215, 240, 255, 255);
                    } else if (InA(x, y)) {
                        int k = (x * 7 + y * 3) % 9 - 4;
                        c = new Color32((byte)(172 + k), (byte)(217 + k), 255, 255);
                    } else if (InLine(x, y)) {
                        c = new Color32(236, 244, 251, 255);
                    } else if (InB(x, y)) {
                        // 白から下の端へ明るい水色(172, 217, 255)へのなだらかな陰(60 行)。golden と同じ丸め。
                        double t = System.Math.Min(1.0, System.Math.Max(0.0, (60 - (y - 120)) / 60.0));
                        c = new Color32((byte)System.Math.Round(255 + t * (172 - 255)), (byte)System.Math.Round(255 + t * (217 - 255)), 255, 255);
                    }
                    px[y * W + x] = c;
                }
            }
            return px;
        }

        public static bool[] Mask(System.Func<int, int, bool> inside) {
            var m = new bool[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    m[y * W + x] = inside(x, y);
                }
            }
            return m;
        }

        public static int Count(bool[] m) => m.Count(b => b);

        public static MaskSuggestProposal Proposal(System.Func<int, int, bool> inside)
            => new MaskSuggestProposal { mask = NativeBools.CopyOf(Mask(inside), W, H), width = W, height = H, floodWarning = false };

        public static Vector2 ClickUv => new Vector2((ClickX + 0.5f) / W, (ClickY + 0.5f) / H);

        // 線の段は旧い選択の自動調整だけが回すので、選び方を名指しする。
        public static void SetUpZone(ColorZone z) {
            z.selectionMethod = SelectionMethod.Classic;
            z.sampleColor = Image()[ClickY * W + ClickX];
            z.sampleUV = ClickUv;
            z.targetColor = new Color(0.95f, 0.6f, 0.7f);
            z.EnsureId();
        }

        // 証拠 A → 自動の提案 B → 細かい提案 B と返し、線の段の問い合わせが来るまで進める。
        public static void DriveToLineAsk(AutoTuneService.Run run, FakeMaskSuggestService svc) {
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status, run.Failure + " " + run.FailureDetail);
            svc.Finish(Proposal(InA));
            LeakScene.WaitForRequest(run, svc);
            svc.Finish(Proposal(InB));
            LeakScene.WaitForRequest(run, svc);
            svc.Finish(Proposal(InB));
            LeakScene.WaitForRequest(run, svc);
        }

        // 終わるまで(線の提案 = 線)。
        public static void Drive(AutoTuneService.Run run, FakeMaskSuggestService svc) {
            DriveToLineAsk(run, svc);
            svc.Finish(Proposal(InLine));
            LeakScene.WaitUntilFinished(run);
        }
    }

    /// <summary>
    /// 自動調整の流れの線の段(<see cref="AutoTuneService.Run.LeakInclusion"/>)。外す部品の中の淡い線の候補で細かい提案を頼み、
    /// 通った線を含める範囲にする。線の段の途中の失敗は線の段だけを飛ばし(外す範囲は残る)、取り消しは全体を止める。
    /// 判定の細かい規則は golden の test_leak_lines.py(ハーネス)。
    /// </summary>
    public class AutoTuneLeakLinesTests {
        private const int W = LinesScene.W, H = LinesScene.H;
        private IMaskSuggestService _saved;
        private FakeMaskSuggestService _svc;
        private NativePixels _pixels;

        [SetUp]
        public void SetUp() {
            _saved = MaskSuggestBridge.Service;
            _svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = _svc;
            AiSuggestBroker.EnsureSubscribed();
            _pixels = NativePixels.CopyOf(LinesScene.Image(), W, H);
        }

        [TearDown]
        public void TearDown() {
            AutoTuneService.EvidenceWaitSecondsForTests = 0;
            _pixels.Release();
            MaskSuggestBridge.Service = _saved;
            AiSuggestBroker.EnsureSubscribed();
        }

        private static ColorZone Zone() {
            var z = EditingSession.NewZone(new System.Collections.Generic.List<ColorZone>());
            LinesScene.SetUpZone(z);
            return z;
        }

        private AutoTuneService.Run Start(ColorZone zone)
            => AutoTuneService.Start(zone, _pixels, "k", null, 0, 0, RecolorSettings.Default, null);

        [Test]
        public void LineInTheExcludedPart_IsAskedWithAFineProposal_AndIncluded() {
            var run = Start(Zone());
            LinesScene.DriveToLineAsk(run, _svc);
            Assert.AreEqual(AutoTuneService.Status.CheckingLeaks, run.Status);
            var ask = _svc.queue.Peek();
            Assert.AreEqual(MaskSuggestGranularity.Fine, ask.granularity, "線の候補は細かい提案で確かめる");
            Assert.AreEqual(MaskSuggestUse.Evidence, ask.use);
            int lx = (int)(ask.u * W), ly = (int)(ask.v * H);
            Assert.IsTrue(LinesScene.InLine(lx, ly), $"点が線の中に無い: {lx},{ly}");

            _svc.Finish(LinesScene.Proposal(LinesScene.InLine));
            LeakScene.WaitUntilFinished(run);
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            Assert.AreEqual(1, run.LineAsks);
            Assert.AreEqual(1, run.LinePassed);
            Assert.IsNull(run.LineSkipReason);
            Assert.IsTrue(run.HasLeakExclusion);
            Assert.IsTrue(run.HasLeakInclusion);
            StringAssert.Contains("lines=asks 1 passed 1", run.Provenance);
            Assert.AreEqual(1, run.ToInput().lineParts);

            var b = LinesScene.Mask(LinesScene.InB);
            var line = LinesScene.Mask(LinesScene.InLine);
            var ws = new MaskWorkspace();
            try {
                ws.Reset(W, H);
                bool[] inc, exc;
                var incRegion = run.LeakInclusionRegionFor(ws, null);
                try {
                    inc = incRegion.ToArray();
                } finally {
                    incRegion.Release();
                }
                var excRegion = run.LeakRegionFor(ws, null);
                try {
                    exc = excRegion.ToArray();
                } finally {
                    excRegion.Release();
                }
                for (int i = 0; i < W * H; i++) {
                    Assert.IsFalse(inc[i] && exc[i], "外す範囲と含める範囲が重なる");
                    Assert.AreEqual(b[i], inc[i] || exc[i], "外す範囲 ∪ 含める範囲 が B でない");
                    if (line[i]) {
                        Assert.IsTrue(inc[i], "線を全部は含めない");
                    }
                }
                Assert.AreEqual(run.LineIncludedPixels, inc.Count(v => v));
                // 利用者が「塗らない」にした所は、含める範囲から外す。
                int kept = 200 * W + 104;
                ws.WritableLayer(false, run.ZoneId).Set(kept, true);
                var incAfter = run.LeakInclusionRegionFor(ws, null);
                try {
                    Assert.IsFalse(incAfter.ToArray()[kept], "利用者が「塗らない」にした所を塗る側へ戻した");
                } finally {
                    incAfter.Release();
                }
            } finally {
                ws.Clear();
            }
            run.ReleaseLeakExclusion();
            Assert.IsFalse(run.HasLeakExclusion);
            Assert.IsFalse(run.HasLeakInclusion, "ReleaseLeakExclusion で含める範囲も返す");
            Assert.AreEqual(1, _pixels.RefCount);
            Assert.IsFalse(AiSuggestBroker.HasLive);
        }

        [Test]
        public void AiErrorInTheLineStage_SkipsOnlyTheLineStage() {
            var run = Start(Zone());
            LinesScene.DriveToLineAsk(run, _svc);
            _svc.queue.Clear();
            _svc.Set(MaskSuggestPhase.Error);
            LeakScene.WaitUntilFinished(run);
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status);
            Assert.IsNull(run.LeakSkipReason, "漏れの確かめは飛ばさない");
            StringAssert.StartsWith(AutoTuneService.LeakSkipAi, run.LineSkipReason);
            Assert.IsTrue(run.HasLeakExclusion, "外す範囲は残る");
            Assert.IsFalse(run.HasLeakInclusion);
            StringAssert.Contains("lines=skipped(ai", run.Provenance);
            run.ReleaseLeakExclusion();
            Assert.AreEqual(1, _pixels.RefCount);
        }

        [Test]
        public void TimeoutInTheLineStage_SkipsOnlyTheLineStage() {
            var run = Start(Zone());
            _svc.Finish(LinesScene.Proposal(LinesScene.InA));
            LeakScene.WaitForRequest(run, _svc);
            _svc.Finish(LinesScene.Proposal(LinesScene.InB));
            LeakScene.WaitForRequest(run, _svc);
            // 期限は提案を頼んだときに決まる。細かい提案(頼み済み)を返す前に短くし、次に頼む線の提案だけを期限切れにする。
            AutoTuneService.EvidenceWaitSecondsForTests = 0.05;
            _svc.Finish(LinesScene.Proposal(LinesScene.InB));
            LeakScene.WaitForRequest(run, _svc);   // 線の提案を頼んだ
            Thread.Sleep(100);
            run.Advance();
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status);
            Assert.IsNull(run.LeakSkipReason, "漏れの確かめは飛ばさない");
            Assert.AreEqual(AutoTuneService.LeakSkipTimeout, run.LineSkipReason);
            Assert.IsTrue(run.HasLeakExclusion, "外す範囲は残る");
            Assert.IsFalse(run.HasLeakInclusion);
            Assert.IsFalse(AiSuggestBroker.HasLive, "待っていた提案を取り消す");
            run.ReleaseLeakExclusion();
            Assert.AreEqual(1, _pixels.RefCount);
        }

        // 線の提案が届かなかった(取り消し・破棄)候補は、その候補だけを落とす(線の段は飛ばさない)。
        [Test]
        public void LostLineProposal_DropsOnlyThatCandidate() {
            var run = Start(Zone());
            LinesScene.DriveToLineAsk(run, _svc);
            AiSuggestBroker.Cancel(run);
            LeakScene.WaitUntilFinished(run);
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status);
            Assert.IsNull(run.LineSkipReason, "線の段を飛ばした");
            Assert.AreEqual(1, run.LineAsks);
            Assert.AreEqual(0, run.LinePassed);
            Assert.IsTrue(run.HasLeakExclusion, "外す範囲は残る");
            Assert.IsFalse(run.HasLeakInclusion);
            StringAssert.Contains("lines=asks 1 passed 0", run.Provenance);
            run.ReleaseLeakExclusion();
        }

        [Test]
        public void Cancel_InTheLineStage_StopsEverything() {
            var run = Start(Zone());
            LinesScene.DriveToLineAsk(run, _svc);
            run.Cancel();
            Assert.AreEqual(AutoTuneService.Status.Failed, run.Status);
            Assert.AreEqual(AutoTuneService.Failure.Cancelled, run.Failure);
            Assert.IsFalse(run.HasLeakExclusion);
            Assert.IsFalse(run.HasLeakInclusion);
            Assert.IsFalse(AiSuggestBroker.HasLive);
            Assert.AreEqual(1, _pixels.RefCount);
        }

        // 線の判定の段(背景)を走らせている間に止めても、段が読む物と結果(含める範囲)は段の後に返す。
        [Test]
        public void Cancel_WhileTheLineStepRuns_ReturnsEverything() {
            long masksBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask);
            var run = Start(Zone());
            LinesScene.DriveToLineAsk(run, _svc);
            // 線の提案が届いたその場で、線の判定の段(背景)が始まる(点検 B18)。ここで Advance を挟まない: 段が先に終わっていた回には
            // Advance が結果を受け取って確かめが済み(Done)、取り消しにならない(時機で落ちるテストになる)。
            _svc.Finish(LinesScene.Proposal(LinesScene.InLine));
            run.Cancel();   // 走っている間(か、終わった直後で受け取る前)
            Assert.AreEqual(AutoTuneService.Failure.Cancelled, run.Failure);
            var sw = Stopwatch.StartNew();
            while (_pixels.RefCount != 1 || IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask) != masksBefore) {
                Assert.Less(sw.Elapsed.TotalSeconds, 30, "背景の段が返さない");
                Thread.Sleep(5);
            }
        }
    }

    /// <summary>
    /// ウィンドウが線の段の結果を当てる所: 外す範囲(「塗らない」)と含める範囲(「ここも塗る」)を、ゾーンの値と同じ「元に戻す」1 回分で
    /// 別々の操作として書く(記録が別なので、「ここのマスクを消す」で線だけを消せる)。
    /// </summary>
    public class AutoTuneLeakLinesWindowTests {
        private const int W = LinesScene.W, H = LinesScene.H;
        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        private IMaskSuggestService _saved;
        private FakeMaskSuggestService _svc;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("lines", LinesScene.Image(), W, H);
            _guid = AssetDatabase.AssetPathToGUID(tex);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            _win.Editing.Masks.Reset(W, H);
            _saved = MaskSuggestBridge.Service;
            _svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = _svc;
            AiSuggestBroker.EnsureSubscribed();
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearAll();
            MaskSuggestBridge.Service = _saved;
            AiSuggestBroker.EnsureSubscribed();
            if (_win != null) {
                Object.DestroyImmediate(_win);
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

        private int CountLayer(bool include, string zoneId) {
            var layer = _win.Editing.Masks.Layer(include, zoneId);
            if (layer == null) {
                return 0;
            }
            int n = 0;
            for (int i = 0; i < W * H; i++) {
                if (layer.Get(i)) {
                    n++;
                }
            }
            return n;
        }

        [Test]
        public void ExclusionAndLine_AreWrittenWithTheValues_UndoneTogether_AndTheLineClearsAlone() {
            Undo.IncrementCurrentGroup();
            int index = _win.Editing.AddZone();
            Undo.IncrementCurrentGroup();
            var zone = _win.Session.zones[index];
            LinesScene.SetUpZone(zone);
            string id = zone.id;

            var px = NativePixels.CopyOf(LinesScene.Image(), W, H);
            AutoTuneService.Run run;
            try {
                run = AutoTuneService.Start(zone, px, "k", null, 0, 0, RecolorSettings.Default, null);
                LinesScene.Drive(run, _svc);
            } finally {
                px.Release();
            }
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            Assert.IsTrue(run.HasLeakInclusion, "テストの前提: 線が通る");
            int b = LinesScene.Count(LinesScene.Mask(LinesScene.InB));
            int inc = run.LineIncludedPixels;

            _win.ApplyAutoTune(run);
            Assert.IsFalse(run.HasLeakExclusion || run.HasLeakInclusion, "当てた後に範囲を返していない");
            Assert.AreEqual(b - inc, CountLayer(false, id), "外す範囲がゾーンの「塗らない」に入っていない");
            Assert.AreEqual(inc, CountLayer(true, id), "線がゾーンの「ここも塗る」に入っていない");
            Assert.AreEqual(2, _win.Editing.Masks.Patches.Count, "外す範囲と線が別の記録になっていない");

            Undo.PerformUndo();
            Assert.AreEqual(0, CountLayer(false, id), "1 回の Undo で外す範囲が戻らない");
            Assert.AreEqual(0, CountLayer(true, id), "1 回の Undo で線が戻らない");
            Undo.PerformRedo();
            Assert.AreEqual(b - inc, CountLayer(false, id));
            Assert.AreEqual(inc, CountLayer(true, id));

            // 「ここのマスクを消す」を線の上で: 線(自動調整が含めた範囲)だけを消し、外す範囲は残す。
            Assert.IsTrue(_win.Editing.Masks.ClearMaskAt(id, 104, 205, MaskRegionEdit.ClearProbeRadius, null, out var r));
            Assert.AreEqual(inc, r.changed);
            Assert.AreEqual(0, CountLayer(true, id));
            Assert.AreEqual(b - inc, CountLayer(false, id), "線を消したら外す範囲も消えた");
        }
    }

    /// <summary>自動化(MCP)の自動調整も、線の段の含める範囲をゾーンの「ここも塗る」へ書く。</summary>
    public class AutoTuneLeakLinesAutomationTests {
        private const int W = LinesScene.W, H = LinesScene.H;
        private TestAssets _assets;
        private IMaskSuggestService _saved;
        private FakeMaskSuggestService _svc;

        // 依頼の changes が作るゾーンを旧い選択にする(漏れの確かめ・線の段は旧い選択の自動調整だけが回す)。
        private MaterialSelectionFlag _classic;

        [SetUp]
        public void SetUp() {
            _classic = MaterialSelectionFlag.Off();
            _assets = TestAssets.Create();
            IrocaAutomation.AssumeNdmfForTests = true;
            _saved = MaskSuggestBridge.Service;
            _svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = _svc;
            AiSuggestBroker.EnsureSubscribed();
        }

        [TearDown]
        public void TearDown() {
            _classic?.Dispose();
            IrocaAutomation.CancelRecolorJob();
            IrocaAutomation.AssumeNdmfForTests = false;
            MaskSuggestBridge.Service = _saved;
            AiSuggestBroker.EnsureSubscribed();
            _assets?.Dispose();
        }

        [Test]
        public void AutoTune_WritesTheLineAsPaintHere() {
            string tex = _assets.WritePng("lines", LinesScene.Image(), W, H);
            var uv = LinesScene.ClickUv;
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            string at = $"[{uv.x.ToString(ic)},{uv.y.ToString(ic)}]";
            string request = "{\"texture\":\"" + tex + "\",\"apply\":\"preview\",\"changes\":[{\"name\":\"blue\",\"at\":" + at
                + ",\"to\":\"#F29AB3\"}],\"masks\":[],\"autoTune\":true}";
            string json = IrocaAutomation.Recolor(request);
            foreach (var p in new[] {
                LinesScene.Proposal(LinesScene.InA), LinesScene.Proposal(LinesScene.InB), LinesScene.Proposal(LinesScene.InB),
                LinesScene.Proposal(LinesScene.InLine) }) {
                var wait = Stopwatch.StartNew();
                while (_svc.queue.Count == 0) {
                    Assert.IsTrue(json.Contains("\"pending\":true"), json);
                    Assert.Less(wait.Elapsed.TotalSeconds, 60, json);
                    Thread.Sleep(5);
                    json = IrocaAutomation.RecolorStatus();
                }
                _svc.Finish(p);
                json = IrocaAutomation.RecolorStatus();
            }
            var done = Stopwatch.StartNew();
            while (json.Contains("\"pending\":true")) {
                Assert.Less(done.Elapsed.TotalSeconds, 60, json);
                Thread.Sleep(5);
                json = IrocaAutomation.RecolorStatus();
            }
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            var zone = r.zones.Single();
            Assert.Greater(zone.includedFraction, 0f, "線がゾーンの「ここも塗る」に入っていない: " + json);
            int b = LinesScene.Count(LinesScene.Mask(LinesScene.InB));
            Assert.Less(zone.autoTuneExcludedPixels, b, "外す範囲から線が除かれていない: " + json);
            Assert.IsFalse(AiSuggestBroker.HasLive);
        }
    }
}
