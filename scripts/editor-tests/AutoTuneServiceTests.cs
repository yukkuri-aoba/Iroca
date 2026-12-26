// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 自動調整の流れ(<see cref="AutoTuneService"/>)。ウィンドウと自動化が同じ手順を使う: 位置の無いゾーンは証拠なし、
    /// 位置があれば AI の提案を待って証拠つき、背景まで広がった提案は証拠なし、AI が無ければ中止。結果は Core の解析を
    /// 直接呼んだものと同じ。AI は偽物(<see cref="FakeMaskSuggestService"/>)に差し替えるので Sentis の無いホストでも走る。
    /// 導出の値と手調整の見分けは、解析の違う選び方ごとに確かめる(<see cref="ClassicRedZone"/> は旧い選択、
    /// <see cref="RedZone"/> は新しいゾーンの既定 = 新しい選択)。待ち・取り消し・参照の数は、新しいゾーンの既定で見る。
    /// </summary>
    public class AutoTuneServiceTests {
        private const int W = 64, H = 64;
        private IMaskSuggestService _saved;
        private FakeMaskSuggestService _svc;
        private NativePixels _pixels;

        [SetUp]
        public void SetUp() {
            _saved = MaskSuggestBridge.Service;
            _svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = _svc;
            AiSuggestBroker.EnsureSubscribed();
            _pixels = NativePixels.CopyOf(Halves(), W, H);
        }

        [TearDown]
        public void TearDown() {
            _pixels.Release();
            MaskSuggestBridge.Service = _saved;
            AiSuggestBroker.EnsureSubscribed();
        }

        // 左半分は陰影のある赤、右半分は青(下原点)。
        private static Color32[] Halves() {
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    byte shade = (byte)(150 + (x * 7 + y * 3) % 70);
                    px[y * W + x] = x < W / 2 ? new Color32(shade, 30, 30, 255) : new Color32(30, 40, 200, 255);
                }
            }
            return px;
        }

        private static ColorZone RedZone(bool clicked) {
            var z = EditingSession.NewZone(new System.Collections.Generic.List<ColorZone>());
            z.sampleColor = new Color32(185, 30, 30, 255);
            z.targetColor = new Color(0.1f, 0.2f, 0.6f);
            if (clicked) {
                z.sampleUV = new Vector2(0.25f, 0.5f);
            }
            z.EnsureId();
            return z;
        }

        private static ColorZone ClassicRedZone(bool clicked) {
            var z = RedZone(clicked);
            z.selectionMethod = SelectionMethod.Classic;
            return z;
        }

        // 左半分(赤)を素材とする証拠。
        private static bool[] LeftHalfMask() {
            var m = new bool[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W / 2; x++) {
                    m[y * W + x] = true;
                }
            }
            return m;
        }

        // 提案の範囲はヒープの外で、受け取り先を呼んだ後に AiSuggestBroker が返す(テストは写しの LeftHalfMask と比べる)。
        private static MaskSuggestProposal LeftHalf(bool flood = false)
            => new MaskSuggestProposal { mask = NativeBools.CopyOf(LeftHalfMask(), W, H), width = W, height = H, floodWarning = flood };

        // 全体設定は既定、マスクは無し。この絵(左半分の赤・右半分の青)では、証拠(左半分)の外に塗られた塊が無いので、
        // 漏れの確かめは塊を探すだけで終わる(AI に提案を頼み直さない。確かめそのものは AutoTuneLeakCheckTests)。
        private AutoTuneService.Run Start(ColorZone zone, string key)
            => AutoTuneService.Start(zone, _pixels, key, null, 0, 0, RecolorSettings.Default, null);

        private static void WaitForAnalysis(AutoTuneService.Run run) {
            var sw = Stopwatch.StartNew();
            while (run.Status == AutoTuneService.Status.Analyzing) {
                Assert.Less(sw.Elapsed.TotalSeconds, 60, "解析が終わらない");
                run.Advance();
                Thread.Sleep(5);
            }
        }

        // 結果を当てたゾーンの導出値が、Core の解析を直接呼んだ結果と同じか。
        private static void AssertSameAsCore(AutoTuneService.Run run, ColorZone zone, ZoneAutoTuner.TuneResult expected) {
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            var applied = zone.Clone();
            run.ApplyTo(applied);
            Assert.IsTrue(AutoTuneService.ValuesIntact(applied, expected), "導出値が Core の解析と違う");
            Assert.AreEqual(expected.hasNormalizedSample, run.Result.hasNormalizedSample);
            Assert.AreEqual(expected.evidenceDiag, run.Result.evidenceDiag);
        }

        [Test]
        public unsafe void ZoneWithoutPosition_IsAnalysedWithoutEvidence_AndWithoutAskingTheAi() {
            var zone = ClassicRedZone(clicked: false);
            var run = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.Analyzing, run.Status);
            Assert.AreEqual(AutoTuneService.ReasonNoSamplePosition, run.ConventionalReason);
            Assert.IsFalse(run.AskedAi);
            Assert.AreEqual(0, _svc.queue.Count, "AI に求めない");
            WaitForAnalysis(run);
            var expected = ZoneAutoTuner.Analyze(_pixels.Ptr, W, H, zone.Clone());
            AssertSameAsCore(run, zone, expected);
            Assert.IsFalse(run.HadEvidence);
            StringAssert.StartsWith("conventional(no-sample-position)", run.Provenance);
            Assert.AreEqual(1, _pixels.RefCount, "解析が足した参照は返す");
        }

        // 結果を当てたゾーンが、新しい選択の解析を直接呼んで当てたゾーンと同じか。
        private static void AssertSameAsMaterialCore(AutoTuneService.Run run, ColorZone zone, ZoneAutoTuner.TuneResult expected) {
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            var applied = zone.Clone();
            run.ApplyTo(applied);
            var want = zone.Clone();
            expected.ApplyTo(want);
            Assert.AreEqual(SelectionMethod.Material, applied.selectionMethod, "自動調整が選び方を変えた");
            Assert.AreEqual(want.sampleColor, applied.sampleColor, "スポイト色");
            Assert.AreEqual(want.sampleUV, applied.sampleUV, "スポイト位置");
            Assert.AreEqual(want.tolerance, applied.tolerance, "許容範囲");
            Assert.AreEqual(want.valueBlend, applied.valueBlend, "模様保持");
            Assert.AreEqual(want.derivedValueBlend, applied.derivedValueBlend, "導いた模様保持の控え");
            Assert.AreEqual(want.materialTube, applied.materialTube, "素材の管");
            Assert.AreEqual(want.materialSeenColors, applied.materialSeenColors, "提案に見えた色");
            Assert.AreEqual(want.materialSpreadColors, applied.materialSpreadColors, "広げてよい色");
            Assert.AreEqual(want.autoTunedStamp, applied.autoTunedStamp, "自動調整の値の目印");
        }

        [Test]
        public unsafe void MaterialZoneWithoutPosition_IsAnalysedWithoutAskingTheAi() {
            var zone = RedZone(clicked: false);
            Assert.AreEqual(SelectionMethod.Material, zone.selectionMethod, "テストの前提: 新しいゾーンは新しい選択");
            var run = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.Analyzing, run.Status);
            Assert.IsFalse(run.AskedAi);
            Assert.AreEqual(0, _svc.queue.Count, "AI に求めない");
            WaitForAnalysis(run);
            var expected = ZoneAutoTuner.AnalyzeByMaterial(_pixels.Ptr, W, H, zone.Clone(), null, 0, 0, CancellationToken.None);
            AssertSameAsMaterialCore(run, zone, expected);
            Assert.IsFalse(run.HadEvidence);
            Assert.AreEqual(1, _pixels.RefCount, "解析が足した参照は返す");
        }

        [Test]
        public unsafe void ClickedMaterialZone_WaitsForTheAiAndUsesItsRegion() {
            var zone = RedZone(clicked: true);
            var run = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status, run.Failure + " " + run.FailureDetail);
            _svc.Finish(LeftHalf());
            WaitForAnalysis(run);
            var mask = LeftHalfMask();
            ZoneAutoTuner.TuneResult expected;
            fixed (bool* evidence = mask) {
                expected = ZoneAutoTuner.AnalyzeByMaterial(_pixels.Ptr, W, H, zone.Clone(), evidence, W, H, CancellationToken.None);
            }
            AssertSameAsMaterialCore(run, zone, expected);
            Assert.IsTrue(run.HadEvidence);
            Assert.AreEqual(1, _pixels.RefCount);
        }

        // 新しい選択でも、自動調整の値のままのゾーンは手調整と見ず(入力を忘れた後も)、許容範囲を手で動かしたら手調整と見る。
        [Test]
        public void UntouchedByUser_AfterAMaterialAutoTune() {
            var zone = RedZone(clicked: false);
            var run = Start(zone, "k");
            WaitForAnalysis(run);
            run.ApplyTo(zone);
            var input = run.ToInput();
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, input), "自動調整の値のまま");
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, null), "入力を忘れた後");
            zone.SetToleranceManually(zone.tolerance + 0.05f);
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, input), "手で動かした許容範囲");
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, null), "手で動かした許容範囲(入力なし)");
        }

        // 前の推論のエラーが残っていても、自動調整を押し直せば AI をもう一度試す。
        [Test]
        public void ClickedZone_AfterAnAiError_RetriesTheAi() {
            _svc.Set(MaskSuggestPhase.Error);
            var zone = RedZone(clicked: true);
            var run = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status, run.Failure + " " + run.FailureDetail);
            Assert.AreEqual(1, _svc.cancelAlls, "エラーを解いていない");
            run.Cancel();
        }

        [Test]
        public unsafe void ClickedZone_WaitsForTheAiAndUsesItsRegionAsEvidence() {
            var zone = ClassicRedZone(clicked: true);
            var run = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status);
            Assert.IsTrue(run.AskedAi);
            Assert.IsFalse(run.EvidencePreparing, "AI が待機中なら、その場で受け付けられる");
            Assert.AreEqual("k", _svc.sourceKey);
            var fake = _svc.queue.Peek();
            Assert.AreEqual(0.25f, fake.u, 1e-6f);
            Assert.AreEqual(0.5f, fake.v, 1e-6f);

            var evidence = LeftHalf();
            // 証拠の記録は、再現データを書き出せる環境(Code/Debug がある)でだけ取る。ここでは記録する側を確かめる。
            bool keepBefore = AutoTuneService.KeepEvidenceForRepro;
            AutoTuneService.KeepEvidenceForRepro = true;
            try {
                _svc.Finish(evidence);
                Assert.AreEqual(AutoTuneService.Status.Analyzing, run.Status);
                WaitForAnalysis(run);
            } finally {
                AutoTuneService.KeepEvidenceForRepro = keepBefore;
            }
            var expected = ZoneAutoTuner.AnalyzeWithEvidence(_pixels.Ptr, W, H, zone.Clone(), LeftHalfMask(), W, H);
            AssertSameAsCore(run, zone, expected);
            Assert.IsTrue(run.HadEvidence);
            var input = run.ToInput();
            Assert.IsNotNull(input.evidence, "再現データ用に証拠を詰めて持つ");
            Assert.AreEqual(W, input.evW);
            Assert.AreEqual(W, input.texW);
            Assert.AreEqual(1, _pixels.RefCount);
        }

        // 証拠の範囲は写さずに参照を足して持つ。解析が終わったら返し(漏れない)、中身も書き換えない(提案の範囲を共有してよい前提)。
        [Test]
        public void EvidenceRegion_IsReturnedAfterAnalysis_AndLeftUnchanged() {
            var zone = RedZone(clicked: true);
            var run = Start(zone, "k");
            var proposal = LeftHalf();
            var region = proposal.mask.AddRef();   // テストが中身と参照の数を見るための参照
            try {
                _svc.Finish(proposal);
                Assert.AreEqual(AutoTuneService.Status.Analyzing, run.Status);
                WaitForAnalysis(run);
                Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
                Assert.IsTrue(run.HadEvidence);
                Assert.AreEqual(1, region.RefCount, "解析が足した参照を返していない(提案の分は AiSuggestBroker が返す)");
                CollectionAssert.AreEqual(LeftHalfMask(), region.ToArray(), "解析が証拠の範囲を書き換えた");
            } finally {
                region.Release();
            }
        }

        [Test]
        public void EvidenceIsNotKept_WhenNothingCanDumpIt() {
            // 配布物(Code/Debug が無い)では、証拠の記録を読む者がいない。詰め直す時間と、ゾーンごとに持ち続けるメモリを使わない。
            var zone = RedZone(clicked: true);
            bool keepBefore = AutoTuneService.KeepEvidenceForRepro;
            AutoTuneService.KeepEvidenceForRepro = false;
            try {
                var run = Start(zone, "k");
                _svc.Finish(LeftHalf());
                WaitForAnalysis(run);
                Assert.IsTrue(run.HadEvidence, "証拠を使った解析そのものは変わらない");
                var input = run.ToInput();
                Assert.IsNull(input.evidence, "誰も読まない証拠の控えを持っている");
                Assert.AreEqual(W, input.texW);
            } finally {
                AutoTuneService.KeepEvidenceForRepro = keepBefore;
            }
        }

        [Test]
        public void RegionThatSpreadToTheBackground_IsNotUsedAsEvidence() {
            var zone = RedZone(clicked: true);
            var run = Start(zone, "k");
            _svc.Finish(LeftHalf(flood: true));
            Assert.AreEqual(AutoTuneService.ReasonEvidenceFlood, run.ConventionalReason);
            WaitForAnalysis(run);
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status);
            Assert.IsFalse(run.HadEvidence);
        }

        [Test]
        public void WaitsWhileTheAiPrepares() {
            _svc.encodeOnNewSource = true;
            var zone = RedZone(clicked: true);
            var run = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status);
            Assert.IsTrue(run.EvidencePreparing, "埋め込みの計算中は受け付けられていない");
            run.Advance();
            Assert.IsTrue(run.EvidencePreparing);
            _svc.Set(MaskSuggestPhase.Idle);
            run.Advance();
            Assert.IsFalse(run.EvidencePreparing, "待機中になったら求め直す");
            Assert.AreEqual(1, _svc.queue.Count);
            run.Cancel();
        }

        [Test]
        public void StopsWhenTheAiCannotBeUsed() {
            var zone = RedZone(clicked: true);

            Assert.AreEqual(AutoTuneService.Failure.SourceNotShared,
                Start(zone, null).Failure, "AI と共有できる元が無い");

            _svc.modelsOk = false;
            var noModel = Start(zone, "k");
            Assert.AreEqual(AutoTuneService.Status.Failed, noModel.Status);
            Assert.AreEqual(AutoTuneService.Failure.AiUnavailable, noModel.Failure, "証拠なしの導出へ落とさない");

            MaskSuggestBridge.Service = null;
            Assert.AreEqual(AutoTuneService.Failure.AiUnavailable,
                Start(zone, "k").Failure);
            Assert.AreEqual(1, _pixels.RefCount, "始められなかったら参照は返す");
        }

        [Test]
        public void CancelAndLostProposals_DoNotAnalyse() {
            var zone = RedZone(clicked: true);
            var run = Start(zone, "k");
            run.Cancel();
            Assert.AreEqual(AutoTuneService.Failure.Cancelled, run.Failure);
            Assert.IsFalse(AiSuggestBroker.HasLive, "待っていた提案も取り消す");
            Assert.AreEqual(1, _pixels.RefCount);

            var lost = Start(zone, "k");
            AiSuggestBroker.Release(new object());   // ほかの持ち主の取り消しでは消えない
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, lost.Status);
            AiSuggestBroker.Cancel(lost);            // 届かなかった(取り消し・破棄)
            Assert.AreEqual(AutoTuneService.Failure.NoEvidence, lost.Failure);

            var error = Start(zone, "k");
            _svc.queue.Clear();
            _svc.Set(MaskSuggestPhase.Error);
            Assert.AreEqual(AutoTuneService.Failure.AiError, error.Failure, "エラーで捨てられたらその理由");
            Assert.AreEqual("boom", error.FailureDetail);
            Assert.Throws<System.InvalidOperationException>(() => error.ApplyTo(zone), "終わっていない結果は当てない");
        }

        [Test]
        public void UntouchedByUser_NewZoneAndLastAutoTune() {
            var zone = ClassicRedZone(clicked: false);
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, null), "新しいゾーンの初期値は手調整ではない");
            zone.saturationGuard += 0.2f;
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, null));

            var run = Start(zone, "k");
            WaitForAnalysis(run);
            run.ApplyTo(zone);
            var input = run.ToInput();
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, input), "自動調整の値のまま");
            Assert.IsTrue(AutoTuneService.ParamsIntact(zone, input));
            zone.tolerance += 0.05f;
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, input));
        }

        // 自動調整 → Undo で適用前の値へ戻したゾーンは、入力(Undo では消えない)があっても手調整ではない。前回の適用値の
        // ままでなければ、初期値の判定に進む(以前は前回の適用値と比べるだけで、Undo の後の自動調整で上書きの確認が出た。
        // 点検 2026-11-09 自-1)。確認に並べる項目も、新しいゾーンの初期の許容範囲を既定へ均してから作る。
        [Test]
        public void UntouchedByUser_AfterUndoingTheAutoTune() {
            var zone = ClassicRedZone(clicked: false);
            var before = zone.Clone();
            var run = Start(zone, "k");
            WaitForAnalysis(run);
            run.ApplyTo(zone);
            var input = run.ToInput();
            Assume.That(AutoTuneService.ValuesIntact(before, input.applied), Is.False, "テストの前提: 自動調整で値が変わる");

            Assert.IsTrue(AutoTuneService.UntouchedByUser(before, input), "適用前の値へ戻したのに手調整と見た");
            CollectionAssert.IsEmpty(AutoTuneService.UserOverwrittenSettings(before), "初期の許容範囲を手調整として並べた");

            before.saturationGuard += 0.2f;
            Assert.IsFalse(AutoTuneService.UntouchedByUser(before, input));
            CollectionAssert.AreEqual(new[] { ZoneAutoTuner.TunedSetting.SaturationGuard },
                AutoTuneService.UserOverwrittenSettings(before), "手で変えた項目だけを並べる");
        }

        // サンプル色を取り直して、前の島から導いた値だけが既定へ戻ったゾーン(EditingSession.ClearIslandDerived)は、
        // 手で触っていないので上書きの確認を出さない。そのうえで手で変えたら確認を出す。
        [Test]
        public void UntouchedByUser_AfterTheColorRepickClearedTheIslandValues() {
            var zone = ClassicRedZone(clicked: false);
            var run = Start(zone, "k");
            WaitForAnalysis(run);
            var input = run.ToInput();
            // 証拠つきの導出が入れる島の値(この絵の従来の導出は入れないので、適用値として足す)。
            input.applied.shadowValueFloor = 0.3f;
            input.applied.partSatCeiling = 0.7f;
            input.applied.partHueBand = 0.12f;
            input.applied.chromaCeiling = 0.2f;
            input.applied.holeFillMargin = 0.25f;
            input.applied.matchCutoff = 0.04f;
            input.applied.ApplyTo(zone);
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, input), "テストの前提: 適用値のまま");
            // 新しい選択の自動調整が書く、素材の証拠(調整の項目ではないので、手調整の見分けには入らない)。
            zone.materialTube = new[] { 0.01f, 0.2f, 0.8f, 0.5f, 0.1f, 0.1f };
            zone.materialSeenColors = new[] { 200, 40, 40 };
            zone.materialSpreadColors = new[] { 0xC82828 };

            EditingSession.ClearIslandDerived(zone);
            Assert.AreEqual(0f, zone.matchCutoff, "照合の上限距離も島から導く値として戻す");
            Assert.IsNull(zone.materialTube, "前の素材の管が残った");
            Assert.IsNull(zone.materialSeenColors, "前の素材の、提案に見えた色が残った");
            Assert.IsNull(zone.materialSpreadColors, "前の素材の、広げてよい色が残った");
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, input), "色を取り直しただけで手調整と見た");
            zone.partHueBand = 0.05f;
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, input), "手で入れた値");
        }

        // ウィンドウが覚える入力は再読み込み・ウィンドウの開き直しで消える。そのときは、ゾーンと一緒に保存した自動調整の値の目印で
        // 「手で触っていない」かを見る(以前は既定と違う値を手調整と見て、スポイトの取り直しが何も知らせずに調整を飛ばした)。
        [Test]
        public void UntouchedByUser_WithoutTheInput_UsesTheStampSavedWithTheZone() {
            var zone = ClassicRedZone(clicked: false);
            var run = Start(zone, "k");
            WaitForAnalysis(run);
            var applied = run.ToInput().applied;
            // 証拠つきの導出が入れる島の値(この絵の従来の導出は入れないので、既定と違う値として足す)。
            applied.partHueBand = 0.12f;
            applied.matchCutoff = 0.04f;
            applied.ApplyTo(zone);
            Assume.That(AutoTuneService.UserOverwrittenSettings(zone), Is.Not.Empty, "テストの前提: 既定と違う値が入る");
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, null), "当てた直後");

            var state = IrocaSessionState.CreateDefault();
            state.zones.Clear();
            state.zones.Add(zone);
            var back = JsonUtility.FromJson<IrocaSessionState>(JsonUtility.ToJson(state)).zones[0];
            Assert.AreEqual(zone.autoTunedStamp, back.autoTunedStamp);
            Assert.IsTrue(AutoTuneService.UntouchedByUser(back, null), "保存して読み直した後");

            var repicked = back.Clone();
            EditingSession.ClearIslandDerived(repicked);
            Assert.IsTrue(ZoneAutoTuner.AutoTunedStampMatches(repicked), "色を取り直して島の値を戻しただけで印が外れた");
            Assert.IsTrue(AutoTuneService.UntouchedByUser(repicked, null), "色を取り直しただけで手調整と見た");
            repicked.SetToleranceManually(repicked.tolerance + 0.05f);
            Assert.IsFalse(AutoTuneService.UntouchedByUser(repicked, null), "色を取り直した後に許容範囲を手で動かした");

            back.SetToleranceManually(back.tolerance + 0.05f);
            Assert.IsFalse(AutoTuneService.UntouchedByUser(back, null), "許容範囲を手で動かした");

            var blend = zone.Clone();
            blend.valueBlend = blend.valueBlend > 0.5f ? 0.2f : 0.8f;
            Assert.IsFalse(AutoTuneService.UntouchedByUser(blend, null), "模様保持を手で動かした");

            zone.ResetTuningToDefault();
            Assert.IsEmpty(zone.autoTunedStamp, "既定へ戻した値は自動調整が入れたものではない");

            // 古いバージョンの保存(目印の欄が無い)は、目印なしとして読む。
            var legacy = JsonUtility.FromJson<IrocaSessionState>("{\"zones\":[{\"name\":\"z\"}]}");
            Assert.IsEmpty(legacy.zones[0].autoTunedStamp);
        }

        // 照合の上限距離は自動調整の適用だけが入れる。許容範囲を手で動かすと外れ(ColorZone.SetToleranceManually)、
        // それは手調整として見る(許容範囲が適用値と違う)。上限だけが適用値と違うゾーンも、適用値のままとは見ない。
        [Test]
        public void MatchCutoff_IsPartOfTheAppliedValues_AndMovingToleranceByHandClearsIt() {
            var zone = ClassicRedZone(clicked: false);
            var run = Start(zone, "k");
            WaitForAnalysis(run);
            var input = run.ToInput();
            input.applied.matchCutoff = 0.04f;
            input.applied.ApplyTo(zone);
            Assert.AreEqual(0.04f, zone.matchCutoff, "適用で入る");
            Assert.IsTrue(AutoTuneService.ValuesIntact(zone, input.applied), "テストの前提: 適用値のまま");

            var other = zone.Clone();
            other.matchCutoff = 0f;
            Assert.IsFalse(AutoTuneService.ValuesIntact(other, input.applied), "上限が違うのに適用値のままと見た");

            float tol = zone.tolerance;
            zone.SetToleranceManually(tol);
            Assert.AreEqual(0.04f, zone.matchCutoff, "同じ値を書いただけでは外さない");
            zone.SetToleranceManually(tol + 0.05f);
            Assert.AreEqual(tol + 0.05f, zone.tolerance, "許容範囲");
            Assert.AreEqual(0f, zone.matchCutoff, "許容範囲を手で動かしたら上限を外す");
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, input), "手で動かした許容範囲");
        }
    }
}
