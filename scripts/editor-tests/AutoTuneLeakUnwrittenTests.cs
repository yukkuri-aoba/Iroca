// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 漏れの確かめで外すと判定したが、塗る選択がほとんど入らないので「塗らない」を書かない部品の合成の絵(256 × 256、下原点の行)。
    /// golden の scripts/golden/test_leak_lines.py の _pale_image と同じ場面(そちらでハーネスの --autotune-script に通して確かめてある)。
    /// クリックする水色の部品 A(上から下へ濃くなる陰とツヤの帯。導いたサンプルは陰の中の暗めの水色)と、その上の白い部品 B
    /// (下の端に、サンプルより明るく淡い水色の陰が 40 行)。探り針の照合は明部の免除で B の陰を選んで漏れの塊にし、塗る照合は
    /// それを芯にしないので B をほとんど選ばない。シナリオ: 証拠 = A、自動・細かい提案 = B。
    /// </summary>
    internal static class PaleScene {
        public const int W = 256, H = 256;
        public const int ClickX = 128, ClickY = 50;

        public static bool InA(int x, int y) => y >= 10 && y < 90 && x >= 20 && x < 236;
        public static bool InB(int x, int y) => y >= 120 && y < 250 && x >= 20 && x < 236;
        private static bool InSheen(int x, int y) => InA(x, y) && y >= 40 && y < 50 && x >= 60 && x < 180;

        private static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);

        // numpy の np.round と同じ、偶数への丸め(System.Math.Round の既定)。
        private static byte Round(double v) => (byte)System.Math.Round(v);

        public static Color32[] Image() {
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    var c = new Color32(120, 120, 120, 255);
                    if (InSheen(x, y)) {
                        c = new Color32(215, 240, 255, 255);
                    } else if (InA(x, y)) {
                        int k = (x * 7 + y * 3) % 9 - 4;
                        double f = 1 - 0.3 * Clamp01((y - 10) / 80.0);
                        double r = System.Math.Min(255, System.Math.Max(0, 172.0 + k));
                        double g = System.Math.Min(255, System.Math.Max(0, 217.0 + k));
                        c = new Color32(Round(r * f), Round(g * f), Round(254.0 * f), 255);
                    } else if (InB(x, y)) {
                        double t = Clamp01((40 - (y - 120)) / 40.0);
                        c = new Color32(Round(255 + t * (230 - 255)), Round(255 + t * (243 - 255)), 255, 255);
                    }
                    px[y * W + x] = c;
                }
            }
            return px;
        }

        public static MaskSuggestProposal Proposal(System.Func<int, int, bool> inside) {
            var m = new bool[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    m[y * W + x] = inside(x, y);
                }
            }
            return new MaskSuggestProposal { mask = NativeBools.CopyOf(m, W, H), width = W, height = H, floodWarning = false };
        }

        // 漏れの確かめは旧い選択の自動調整だけが回すので、選び方を名指しする。
        public static void SetUpZone(ColorZone z) {
            z.selectionMethod = SelectionMethod.Classic;
            z.sampleColor = Image()[ClickY * W + ClickX];
            z.sampleUV = new Vector2((ClickX + 0.5f) / W, (ClickY + 0.5f) / H);
            z.targetColor = new Color(0.95f, 0.6f, 0.7f);
            z.EnsureId();
        }
    }

    /// <summary>
    /// 外すと判定した部品のうち、塗る選択がほとんど入らない部品には「塗らない」を書かない(Core の JudgeLeaks の painted。
    /// 規則の細部は golden の test_leak_check.py)。完了の知らせの文の選び方(書いた・線だけ・両方)も確かめる。
    /// </summary>
    public class AutoTuneLeakUnwrittenTests {
        private const int W = PaleScene.W, H = PaleScene.H;
        private IMaskSuggestService _saved;
        private FakeMaskSuggestService _svc;
        private NativePixels _pixels;

        [SetUp]
        public void SetUp() {
            _saved = MaskSuggestBridge.Service;
            _svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = _svc;
            AiSuggestBroker.EnsureSubscribed();
            _pixels = NativePixels.CopyOf(PaleScene.Image(), W, H);
        }

        [TearDown]
        public void TearDown() {
            _pixels.Release();
            MaskSuggestBridge.Service = _saved;
            AiSuggestBroker.EnsureSubscribed();
        }

        [Test]
        public void PartWithoutPaintedSelection_IsJudgedButNotWritten() {
            var z = EditingSession.NewZone(new System.Collections.Generic.List<ColorZone>());
            PaleScene.SetUpZone(z);
            var run = AutoTuneService.Start(z, _pixels, "k", null, 0, 0, RecolorSettings.Default, null);
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status, run.Failure + " " + run.FailureDetail);
            // 証拠 = A、漏れの確かめの自動の提案 = B、細かい提案 = B。
            var answers = new System.Func<int, int, bool>[] { PaleScene.InA, PaleScene.InB, PaleScene.InB };
            int answered = 0;
            var sw = Stopwatch.StartNew();
            while (run.Status != AutoTuneService.Status.Done && run.Status != AutoTuneService.Status.Failed) {
                Assert.Less(sw.Elapsed.TotalSeconds, 60, "終わらない: " + run.Status);
                if (_svc.queue.Count > 0 && _svc.phase == MaskSuggestPhase.Decoding) {
                    Assert.Less(answered, answers.Length, "思っていたより多く提案を頼んだ");
                    _svc.Finish(PaleScene.Proposal(answers[answered]));
                    answered++;
                    continue;
                }
                Thread.Sleep(5);
                run.Advance();
            }
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            Assert.AreEqual(3, answered, "テストの前提: 細かい提案まで確かめた");
            Assert.AreEqual(0, run.LeakExcludedParts, "書いた部品は無い");
            Assert.AreEqual(1, run.LeakUnwrittenParts, "外すと判定して書かなかった部品が 1 つ");
            Assert.AreEqual(0, run.LeakExcludedPixels);
            Assert.IsFalse(run.HasLeakExclusion, "書かない部品の「塗らない」を持っている");
            Assert.IsFalse(run.HasLeakInclusion);
            StringAssert.Contains("leak=blobs 1 excluded 0 (0px) unwritten 1", run.Provenance);
            Assert.AreEqual(0, run.ToInput().leakParts);
            run.ReleaseLeakExclusion();
            Assert.AreEqual(1, _pixels.RefCount);
            Assert.IsFalse(AiSuggestBroker.HasLive);
        }

        [Test]
        public void DoneMessage_SaysLinesOnlyWhenNothingWasExcluded() {
            string done = Localization.AutoTuneDoneWithEvidence;
            string excluded = string.Format(Localization.AutoTuneLeakExcludedFormat, 2);
            // 両方書いたときは今までの 2 行(線の行は前の行を指す)。
            Assert.AreEqual(done + "\n" + excluded + "\n" + Localization.AutoTuneLeakLinesKept,
                IrocaWindow.AutoTuneDoneMessage(true, 2, true));
            // 「塗らない」を書かずに線だけ入れたときは、前の行を指さない 1 行。
            Assert.AreEqual(done + "\n" + Localization.AutoTuneLeakLinesOnly, IrocaWindow.AutoTuneDoneMessage(true, 0, true));
            Assert.AreEqual(done + "\n" + excluded, IrocaWindow.AutoTuneDoneMessage(true, 2, false));
            Assert.AreEqual(Localization.AutoTuneDone, IrocaWindow.AutoTuneDoneMessage(false, 0, false));
        }
    }
}
