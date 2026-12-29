// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Iroca.EditorTests {
    /// <summary>
    /// 塗り先の色を変えたら、自動調整の導いた模様保持(valueBlend)を今の式で導き直す(Core の ZoneEdits.SetTarget)。
    /// スポイトのクリックで自動調整するときの塗り先は既定の白なので、導き直さないと「クリック → 塗り先 → 自動調整」と違う値が残る。
    /// 手で触った模様保持・自動調整していないゾーン・この項目の無い古いデータは変えない。AI は使わない(従来の解析)。
    /// </summary>
    public class PickValueBlendTests {
        private const int W = 64, H = 64;
        private NativePixels _pixels;
        private static readonly Color Dark = new Color(0.05f, 0.05f, 0.1f);

        [SetUp]
        public void SetUp() => _pixels = NativePixels.CopyOf(Halves(), W, H);

        [TearDown]
        public void TearDown() => _pixels.Release();

        // 左半分は陰影のある赤、右半分は青(下原点)。AutoTuneServiceTests と同じ絵。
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

        private static ColorZone RedZone() {
            var z = EditingSession.NewZone(new System.Collections.Generic.List<ColorZone>());
            z.sampleColor = new Color32(185, 30, 30, 255);
            z.sampleColorSet = true;
            // ここは旧い選択の解析(ZoneAutoTuner.Analyze)の模様保持を見る。新しい選択の分は下の 1 件。
            z.selectionMethod = SelectionMethod.Classic;
            z.EnsureId();
            return z;
        }

        private unsafe ZoneAutoTuner.TuneResult Tune(ColorZone zone) {
            var r = ZoneAutoTuner.Analyze(_pixels.Ptr, W, H, zone.Clone());
            r.ApplyTo(zone);
            return r;
        }

        [Test]
        public void TargetAfterAutoTune_GivesTheSameValuesAsTargetFirst() {
            var first = RedZone();
            ZoneEdits.SetTarget(first, Dark);
            var expected = Tune(first);

            var later = RedZone();   // 塗り先は既定の白のまま調整する(スポイトのクリックで自動調整したとき)
            Tune(later);
            Assume.That(later.valueBlend, Is.Not.EqualTo(first.valueBlend), "テストの前提: 白で調整すると模様保持が違う");

            ZoneEdits.SetTarget(later, Dark);
            Assert.AreEqual(first.valueBlend, later.valueBlend, "塗り先を選んだ後に模様保持を導き直していない");
            Assert.IsTrue(AutoTuneService.ValuesIntact(later, expected), "順番で導出値が違う");
            Assert.IsTrue(later.ValueBlendIsDerived, "導き直した値も、自動調整の値として続けて導き直す");

            // 色の欄から選んでも同じ(ウィンドウ・--script の set)。
            ZoneEdits.SetTargetFromField(later, Color.white);
            Assert.AreEqual(ZoneAutoTuner.ValueBlendFor(later.sampleColor, Color.white), later.valueBlend);
        }

        // 新しい選択の自動調整でも、塗り先を後から選んで同じ模様保持になる。
        [Test]
        public unsafe void TargetAfterAMaterialAutoTune_GivesTheSameValueBlendAsTargetFirst() {
            ColorZone MaterialZone() {
                var z = RedZone();
                z.selectionMethod = SelectionMethod.Material;
                return z;
            }
            void TuneByMaterial(ColorZone z) => ZoneAutoTuner.AnalyzeByMaterial(_pixels.Ptr, W, H, z.Clone(), null, 0, 0,
                CancellationToken.None).ApplyTo(z);

            var first = MaterialZone();
            ZoneEdits.SetTarget(first, Dark);
            TuneByMaterial(first);

            var later = MaterialZone();
            TuneByMaterial(later);
            Assume.That(later.valueBlend, Is.Not.EqualTo(first.valueBlend), "テストの前提: 白で調整すると模様保持が違う");
            ZoneEdits.SetTarget(later, Dark);
            Assert.AreEqual(first.valueBlend, later.valueBlend, "塗り先を選んだ後に模様保持を導き直していない");
            Assert.IsTrue(later.ValueBlendIsDerived);
        }

        [Test]
        public void ValueBlendChangedByHand_IsKept() {
            var zone = RedZone();
            Tune(zone);
            zone.valueBlend = 0.8f;   // 模様保持のスライダー
            Assert.IsFalse(zone.ValueBlendIsDerived);
            ZoneEdits.SetTarget(zone, Dark);
            Assert.AreEqual(0.8f, zone.valueBlend, "手で触った模様保持を書き換えた");
            ZoneEdits.SetTargetFromField(zone, Color.white);
            Assert.AreEqual(0.8f, zone.valueBlend);
        }

        [Test]
        public void ZoneNeverAutoTuned_KeepsTheValueBlend() {
            var zone = RedZone();
            Assert.Less(zone.derivedValueBlend, 0f, "新しいゾーンは自動調整の値を持たない");
            ZoneEdits.SetTarget(zone, Dark);
            Assert.AreEqual(1f, zone.valueBlend, "自動調整していないゾーンの模様保持を変えた(スポイトの直後に塗る出力が変わる)");
        }

        [Test]
        public void ResettingTheTuning_IsNotAnAutoTunedValue() {
            var zone = RedZone();
            ZoneEdits.SetTarget(zone, Dark);
            Tune(zone);
            zone.ResetTuningToDefault();
            ZoneEdits.SetTarget(zone, Color.white);
            ZoneEdits.SetTarget(zone, Dark);
            Assert.AreEqual(1f, zone.valueBlend, "既定へ戻した模様保持を導き直した");
        }

        // この項目の無い古いデータ(保存したセッション・プリセット)は、自動調整の値を持たないものとして読む。
        [Test]
        public void OldDataWithoutTheField_IsReadAsNotDerived() {
            var zone = JsonUtility.FromJson<ColorZone>("{\"name\":\"a\",\"valueBlend\":0.7}");
            Assert.Less(zone.derivedValueBlend, 0f);
            Assert.IsFalse(zone.ValueBlendIsDerived);
            var state = JsonUtility.FromJson<IrocaSessionState>("{\"zones\":[{\"name\":\"a\",\"valueBlend\":0.7}]}");
            Assert.AreEqual(1, state.zones.Count);
            Assert.Less(state.zones[0].derivedValueBlend, 0f, "リストの中のゾーンに既定が入っていない");
            ZoneEdits.SetTarget(state.zones[0], Dark);
            Assert.AreEqual(0.7f, state.zones[0].valueBlend, "古いデータの模様保持を書き換えた");

            // 書いて読み直すと残る(Undo・保存)。
            var tuned = RedZone();
            Tune(tuned);
            var back = JsonUtility.FromJson<ColorZone>(JsonUtility.ToJson(tuned));
            Assert.AreEqual(tuned.derivedValueBlend, back.derivedValueBlend);
            Assert.IsTrue(back.ValueBlendIsDerived);
        }

        // 塗り先を変えて模様保持を導き直したゾーンは、手で触っていない(上書きの確認を出さない・取り直しで調整し直す)。
        [Test]
        public void UntouchedByUser_AfterTheTargetRederivedTheValueBlend() {
            var zone = RedZone();
            zone.sampleUV = new Vector2(-1f, -1f);
            var run = AutoTuneService.Start(zone, _pixels, "k", null, 0, 0, RecolorSettings.Default, null);
            var sw = Stopwatch.StartNew();
            while (run.Status == AutoTuneService.Status.Analyzing) {
                Assert.Less(sw.Elapsed.TotalSeconds, 60, "解析が終わらない");
                run.Advance();
                Thread.Sleep(5);
            }
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            run.ApplyTo(zone);
            var input = run.ToInput();
            ZoneEdits.SetTarget(zone, Dark);
            Assume.That(zone.valueBlend, Is.Not.EqualTo(input.applied.valueBlend), "テストの前提: 導き直すと値が変わる");
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, input), "導き直した模様保持を手調整と見た");
            zone.valueBlend = 0.95f;
            Assert.IsFalse(AutoTuneService.UntouchedByUser(zone, input), "手で触った模様保持");
        }
    }

    /// <summary>
    /// スポイトのクリックで自動調整まで済ませてから塗る(2026-11-23。IrocaWindow.AutoTune の AddZoneByEyedropper・
    /// ApplyEyedropperSample)。待つ間は塗らず(ゾーンを足さない・色を替えない)、届いたら「元に戻す」1 回分で書く。
    /// 設定がオフ・AI が無い・失敗・期限切れなら、自動調整しないときと同じに塗る。取り消し・Undo・テクスチャの切り替え・
    /// ウィンドウを閉じたら何も残さない。既にあるゾーンの取り直しは、手で調整していなければ調整し直す。
    /// AI は偽物(<see cref="FakeMaskSuggestService"/>)なので Sentis の無いホストでも走る。絵は漏れの確かめの合成の絵(LeakScene)。
    /// </summary>
    public class PickAutoTuneWindowTests {
        private const int W = LeakScene.W, H = LeakScene.H;
        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private bool _pickHadKey;
        private bool _pickBefore;
        private bool _notifiedBefore;
        private IrocaWindow _win;
        private IMaskSuggestService _saved;
        private FakeMaskSuggestService _svc;
        private readonly System.Collections.Generic.List<string> _otherTextures = new System.Collections.Generic.List<string>();

        [SetUp]
        public void SetUp() {
            _pickHadKey = EditorPrefs.HasKey(IrocaPrefs.AutoTuneOnPick);
            _pickBefore = IrocaWindow.AutoTuneOnPick;
            IrocaWindow.AutoTuneOnPick = true;
            _notifiedBefore = IrocaWindow.PickNeedsAiNotified;
            IrocaWindow.PickNeedsAiNotified = false;
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("pick", LeakScene.Image(), W, H);
            _guid = AssetDatabase.AssetPathToGUID(tex);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
            _saved = MaskSuggestBridge.Service;
            _svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = _svc;
            AiSuggestBroker.EnsureSubscribed();
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            _win.Editing.Masks.Reset(W, H);
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearAll();
            AutoTuneService.EvidenceWaitSecondsForTests = 0;
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
            MaskSuggestBridge.Service = _saved;
            AiSuggestBroker.EnsureSubscribed();
            IrocaWindow.AutoTuneOnPick = _pickBefore;
            IrocaWindow.PickNeedsAiNotified = _notifiedBefore;
            if (!_pickHadKey) {
                EditorPrefs.DeleteKey(IrocaPrefs.AutoTuneOnPick);
            }
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            var guids = new System.Collections.Generic.List<string> { _guid };
            foreach (var p in _otherTextures) {
                guids.Add(AssetDatabase.AssetPathToGUID(p));
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var g in guids) {
                    foreach (var f in Directory.GetFiles(dir, g + "*")) {
                        File.Delete(f);
                    }
                }
            }
            _otherTextures.Clear();
            _assets.Dispose();
        }

        private static Color ColorAt(int x, int y) {
            Color32 c = LeakScene.Image()[y * W + x];
            return new Color(c.r / 255f, c.g / 255f, c.b / 255f, 1f);
        }

        private static Vector2 UvAt(int x, int y) => new Vector2((x + 0.5f) / W, (y + 0.5f) / H);

        // 自動調整の結果がゾーンに入っているか。新しい選択はスポイト位置を素材の領域へ移すことがあるので、位置は結果の値と比べる。
        private static void AssertTuned(ColorZone zone, AutoTuneService.Run run, Vector2 clickedUv, string message) {
            var material = run.Result.material;
            if (material == null) {
                Assert.AreEqual(clickedUv, zone.sampleUV, message + ": スポイトの位置");
                Assert.IsTrue(AutoTuneService.ValuesIntact(zone, run.Result), message);
                return;
            }
            Assert.AreEqual(material.sampleUV, zone.sampleUV, message + ": スポイトの位置");
            Assert.AreEqual(material.sampleColor, zone.sampleColor, message + ": スポイト色");
            Assert.AreEqual(material.tolerance, zone.tolerance, message + ": 許容範囲");
            Assert.AreEqual(material.valueBlend, zone.valueBlend, message + ": 模様保持");
            Assert.AreEqual(material.tube, zone.materialTube, message + ": 素材の管");
        }

        private static MaterialSelectionFlag NewZonesUse(SelectionMethod method)
            => method == SelectionMethod.Material ? MaterialSelectionFlag.On() : MaterialSelectionFlag.Off();

        private System.Collections.Generic.List<ColorZone> Zones => _win.Session.zones;

        // 「次の手順」の行の文。
        private string NextStep() => (string)typeof(IrocaWindow).GetMethod("NextStepHint",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(_win, new object[] { null });

        private int Excluded(string zoneId) {
            var layer = _win.Editing.Masks.Layer(false, zoneId);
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

        // 偽物の AI に答えて終わるまで進め(1 つ目の要求 = 証拠に部品 A、後の要求 = 漏れの確かめに部品 B)、ウィンドウに当てさせる。
        private AutoTuneService.Run DriveAndApply() {
            var run = _win.RunningAutoTune;
            Assert.IsNotNull(run, "自動調整が走っていない");
            Assert.AreEqual(AutoTuneService.Status.WaitingForEvidence, run.Status, run.Failure + " " + run.FailureDetail);
            int answered = 0;
            var sw = Stopwatch.StartNew();
            while (run.Status != AutoTuneService.Status.Done && run.Status != AutoTuneService.Status.Failed) {
                Assert.Less(sw.Elapsed.TotalSeconds, 60, "終わらない: " + run.Status);
                if (_svc.queue.Count > 0 && _svc.phase == MaskSuggestPhase.Decoding) {
                    _svc.Finish(LeakScene.Proposal(answered == 0 ? (System.Func<int, int, bool>)LeakScene.InA : LeakScene.InB));
                    answered++;
                    continue;
                }
                Thread.Sleep(5);
                run.Advance();
            }
            Assert.AreEqual(AutoTuneService.Status.Done, run.Status, run.Failure + " " + run.FailureDetail);
            Assert.IsTrue(_win.PickAutoTunePending, "テストの前提: 届くまでは当てていない");
            _win.TickAutoTune();
            Assert.IsFalse(_win.IsJobBlockingUI, "当てた後も待ちの印が残った");
            Assert.IsFalse(_win.PickAutoTunePending);
            return run;
        }

        // 漏れの確かめで外す範囲ができるのは旧い選択だけなので、両方の選び方で回す。
        [TestCase(SelectionMethod.Material)]
        [TestCase(SelectionMethod.Classic)]
        public void PickOn_PaintsNothingWhileWaiting_ThenAddsTheTunedZoneAsOneUndo(SelectionMethod method) {
            using var newZones = NewZonesUse(method);
            var picked = ColorAt(LeakScene.ClickX, LeakScene.ClickY);
            var uv = LeakScene.ClickUv;
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(picked, uv);
            Assert.IsTrue(_win.IsJobBlockingUI, "自動調整を待っていない: " + _win.RunningAutoTune?.Failure);
            Assert.IsTrue(_win.PickAutoTunePending);
            Assert.AreEqual(0, Zones.Count, "待っている間にゾーンを足した(塗った)");
            Assert.AreEqual(Localization.NextStepTuningPick, NextStep(), "待っている間も「スポイトで…を押して」のまま");

            var run = DriveAndApply();
            Assert.AreEqual(1, Zones.Count, "ゾーンができない");
            Assert.AreNotEqual(Localization.NextStepTuningPick, NextStep(), "終わっても待ちの案内のまま");
            var zone = Zones[0];
            string id = zone.id;
            Assert.AreEqual(method, zone.selectionMethod, "作ったゾーンの選び方");
            AssertTuned(zone, run, uv, "調整の値が入っていない");
            Assert.IsTrue(_win.TryGetAutoTuneInput(id, out _), "自動調整の入力を覚えていない(上書きの確認・取り直しの判定に使う)");
            Assert.IsFalse(_win.IsUntunedNewZone(zone), "「自動調整を押す」の案内が残る");
            // 由来はウィンドウが持つので、開き直すと消える。別の id の写し(由来が無い)を保存の形で読み直して見分ける。
            var reopened = JsonUtility.FromJson<ColorZone>(JsonUtility.ToJson(zone));
            reopened.id = "reopened";
            Assert.IsFalse(_win.IsUntunedNewZone(reopened), "開き直すと「自動調整を押す」の案内がまた出る");
            Assert.AreEqual(0, _win._maskView.activeMaskTarget, "作ったゾーンを直す対象にしていない");
            int excluded = run.LeakExcludedPixels > 0 ? LeakScene.Count(LeakScene.Mask(LeakScene.InB)) : 0;
            Assert.AreEqual(excluded, Excluded(id), "外す範囲がゾーンの「塗らない」に入っていない");

            Undo.PerformUndo();
            Assert.AreEqual(0, Zones.Count, "1 回の Undo でゾーンの追加ごと戻らない");
            Assert.AreEqual(0, Excluded(id), "1 回の Undo でマスクが戻らない");

            Undo.PerformRedo();
            Assert.AreEqual(1, Zones.Count, "やり直しでゾーンが戻らない");
            AssertTuned(Zones[0], run, uv, "やり直しで値が戻らない");
            Assert.AreEqual(excluded, Excluded(id), "やり直しでマスクが戻らない");
        }

        [Test]
        public void PickOff_PaintsAtOnceWithTheInitialTolerance() {
            IrocaWindow.AutoTuneOnPick = false;
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsFalse(_win.IsJobBlockingUI, "設定がオフなのに待った");
            Assert.AreEqual(1, Zones.Count);
            Assert.AreEqual(EditingSession.NewZoneInitialTolerance, Zones[0].tolerance, 1e-6f);
            Assert.AreEqual(0, _svc.requests, "設定がオフなのに AI に求めた");
        }

        [TestCase(true, TestName = "PickWithoutAi_PaintsAtOnceWithTheInitialTolerance(NoSentis)")]
        [TestCase(false, TestName = "PickWithoutAi_PaintsAtOnceWithTheInitialTolerance(NoModel)")]
        public void PickWithoutAi_PaintsAtOnceWithTheInitialTolerance(bool noSentis) {
            if (noSentis) {
                MaskSuggestBridge.Service = null;
                AiSuggestBroker.EnsureSubscribed();
            } else {
                _svc.modelsOk = false;   // モデルが読めない(Unavailable)
            }
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsFalse(_win.IsJobBlockingUI, "AI が無いのに待った");
            Assert.AreEqual(1, Zones.Count, "AI が無いときに塗らなかった");
            Assert.AreEqual(EditingSession.NewZoneInitialTolerance, Zones[0].tolerance, 1e-6f);
        }

        // AI が無いときは、クリックのたびに塗り、知らせは Unity のセッションで 1 回だけ(フラグが立つ)。
        [Test]
        public void PickWithoutAi_Twice_PaintsBothTimes_AndMarksTheNotice() {
            MaskSuggestBridge.Service = null;
            AiSuggestBroker.EnsureSubscribed();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.AreEqual(1, Zones.Count, "1 回目に塗らなかった");
            Assert.IsTrue(IrocaWindow.PickNeedsAiNotified, "知らせた印が立たない");
            _win.AddZoneByEyedropper(ColorAt(40, 10), UvAt(40, 10));
            Assert.IsFalse(_win.IsJobBlockingUI, "AI が無いのに待った");
            Assert.AreEqual(2, Zones.Count, "2 回目に塗らなかった");
            Assert.AreEqual(EditingSession.NewZoneInitialTolerance, Zones[1].tolerance, 1e-6f);
            Assert.IsTrue(IrocaWindow.PickNeedsAiNotified);
        }

        // 待っている間に AI が失敗・期限切れになったら、自動調整しないときと同じに塗る(自分の「元に戻す」1 回分)。
        [TestCase(false, TestName = "PickFailsWhileWaiting_PaintsWithTheInitialTolerance(Timeout)")]
        [TestCase(true, TestName = "PickFailsWhileWaiting_PaintsWithTheInitialTolerance(AiError)")]
        public void PickFailsWhileWaiting_PaintsWithTheInitialTolerance(bool aiError) {
            AutoTuneService.EvidenceWaitSecondsForTests = 0.05;
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            if (aiError) {
                _svc.Set(MaskSuggestPhase.Error);
            } else {
                Thread.Sleep(150);
            }
            _win.TickAutoTune();
            Assert.IsFalse(_win.IsJobBlockingUI, "失敗の後も待ちの印が残った");
            Assert.AreEqual(1, Zones.Count, "失敗したら塗る");
            Assert.AreEqual(EditingSession.NewZoneInitialTolerance, Zones[0].tolerance, 1e-6f);
            Assert.AreEqual(LeakScene.ClickUv, Zones[0].sampleUV);
            Assert.IsFalse(_win.TryGetAutoTuneInput(Zones[0].id, out _), "自動調整していないのに入力を覚えた");
            Undo.PerformUndo();
            Assert.AreEqual(0, Zones.Count, "1 回の Undo で戻らない");
        }

        // 中止(ウィンドウの無効化・Undo・テクスチャの切り替えが呼ぶもの)では塗らない。
        [Test]
        public void PickCancelled_LeavesNoZone() {
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            _win.CancelAutoTune();
            Assert.IsFalse(_win.IsJobBlockingUI);
            Assert.IsFalse(_win.PickAutoTunePending, "取り消した後も当て先が残った");
            Assert.IsFalse(AiSuggestBroker.HasLive, "AI への要求が残った");
            _win.TickAutoTune();
            Assert.AreEqual(0, Zones.Count, "取り消したのにゾーンができた");
        }

        // 待っている間の Esc: 塗らずにやめ、Undo の記録も増やさない(次の Ctrl+Z は、クリックの前の編集だけを戻す)。構えているブラシがあれば
        // 1 回目はそれだけ。いろかのウィンドウの外の Esc では止めない。
        [Test]
        public void EscapeWhileWaiting_LeavesNoZoneAndKeepsTheUndoHistory() {
            Undo.IncrementCurrentGroup();
            _win.Editing.AddZone();
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            _win._maskView.ActivateBrush(erase: false);

            _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: true);
            Assert.IsFalse(_win._maskView.maskPaintActive, "1 回目でブラシが切れない");
            Assert.IsTrue(_win.PickAutoTunePending, "1 回目で自動調整の待ちまで止めた");
            _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: false);
            Assert.IsTrue(_win.PickAutoTunePending, "いろかのウィンドウの外の Esc で待ちを止めた");

            _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: true);
            Assert.IsFalse(_win.IsJobBlockingUI, "Esc で待ちが止まらない");
            Assert.IsFalse(_win.PickAutoTunePending);
            Assert.IsFalse(AiSuggestBroker.HasLive, "AI への要求が残った");
            Assert.AreEqual(1, Zones.Count, "塗らずにやめたのに、ゾーンの数が変わった");
            Undo.PerformUndo();
            Assert.AreEqual(0, Zones.Count, "クリックの前の編集が、1 回の Undo で戻らない");
        }

        // 待っている間の進み具合のボタン「調整せずに塗る」: 待ちを止め、クリックした色で許容範囲の初期値で塗る(Undo 1 回で消える)。
        [Test]
        public void PaintWithoutWaiting_AddsTheZoneWithTheInitialTolerance() {
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            var run = _win.RunningAutoTune;
            _win.PaintPickWithoutWaiting();
            Assert.IsFalse(_win.IsJobBlockingUI, "待ちの印が残った");
            Assert.IsFalse(_win.PickAutoTunePending, "当て先が残った");
            Assert.AreEqual(AutoTuneService.Status.Failed, run.Status, "自動調整が止まっていない");
            Assert.IsFalse(AiSuggestBroker.HasLive, "AI への要求が残った");
            Assert.AreEqual(1, Zones.Count, "塗らなかった");
            Assert.AreEqual(EditingSession.NewZoneInitialTolerance, Zones[0].tolerance, 1e-6f);
            Assert.AreEqual(LeakScene.ClickUv, Zones[0].sampleUV);
            Assert.IsFalse(_win.TryGetAutoTuneInput(Zones[0].id, out _), "自動調整していないのに入力を覚えた");
            _win.TickAutoTune();
            Assert.AreEqual(1, Zones.Count, "後から自動調整の結果を当てた");
            Undo.PerformUndo();
            Assert.AreEqual(0, Zones.Count, "1 回の Undo で消えない");
        }

        // 取り直しの待ちで「調整せずに塗る」: 色と位置だけを替える(調整の値は変えない。Undo 1 回で戻る)。
        [Test]
        public void PaintWithoutWaiting_Repick_OnlyChangesTheColor() {
            IrocaWindow.AutoTuneOnPick = false;
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Undo.IncrementCurrentGroup();
            var zone = Zones[0];
            var before = zone.Clone();
            IrocaWindow.AutoTuneOnPick = true;

            var picked = ColorAt(40, 10);
            var uv = UvAt(40, 10);
            _win.ApplyEyedropperSample(zone, picked, uv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 調整し直しを待っている");
            _win.PaintPickWithoutWaiting();
            Assert.IsFalse(_win.IsJobBlockingUI);
            Assert.IsFalse(AiSuggestBroker.HasLive, "AI への要求が残った");
            Assert.AreEqual(1, Zones.Count);
            Assert.AreEqual(picked, zone.sampleColor, "色を取り直していない");
            Assert.AreEqual(uv, zone.sampleUV);
            Assert.AreEqual(before.tolerance, zone.tolerance, 1e-6f, "調整の値を変えた");

            Undo.PerformUndo();
            zone = Zones[0];
            Assert.AreEqual(before.sampleColor, zone.sampleColor, "1 回の Undo で色が戻らない");
            Assert.AreEqual(before.sampleUV, zone.sampleUV, "1 回の Undo で位置が戻らない");
        }

        [Test]
        public void PickInterruptedByUndo_LeavesNoZone() {
            Undo.IncrementCurrentGroup();
            _win.Editing.AddZone();
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            Undo.PerformUndo();
            Assert.IsFalse(_win.IsJobBlockingUI, "Undo で止まっていない");
            Assert.IsFalse(_win.PickAutoTunePending);
            Assert.AreEqual(0, Zones.Count, "Undo の後にゾーンが残った・できた");
        }

        [Test]
        public void PickInterruptedByTextureSwitch_LeavesNoZone() {
            string other = _assets.WritePng("pick-other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            _otherTextures.Add(other);
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(other));
            Assert.IsFalse(_win.IsJobBlockingUI, "テクスチャの切り替えで止まっていない");
            Assert.IsFalse(_win.PickAutoTunePending);
            Assert.AreEqual(0, Zones.Count, "切り替えた先にゾーンができた");
        }

        [Test]
        public void WindowClosedWhileWaiting_LeavesNoRequest() {
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 待っている");
            var run = _win.RunningAutoTune;
            Object.DestroyImmediate(_win);
            _win = null;
            Assert.AreEqual(AutoTuneService.Status.Failed, run.Status, "閉じても自動調整が止まっていない");
            Assert.IsFalse(AiSuggestBroker.HasLive, "AI への要求が残った");
        }

        // 手で調整していないゾーンでスポイトを取り直したら、取り直した色で調整し直す(届くまで色も替えない。1 回の Undo で戻る)。
        [Test]
        public void Repick_UntouchedZone_TunesAgainAsOneUndo() {
            IrocaWindow.AutoTuneOnPick = false;
            Undo.IncrementCurrentGroup();
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            Undo.IncrementCurrentGroup();
            var zone = Zones[0];
            var before = zone.Clone();
            IrocaWindow.AutoTuneOnPick = true;

            var picked = ColorAt(40, 10);
            var uv = UvAt(40, 10);
            Assume.That(picked, Is.Not.EqualTo(before.sampleColor), "テストの前提: 色が変わる");
            _win.ApplyEyedropperSample(zone, picked, uv);
            Assert.IsTrue(_win.IsJobBlockingUI, "手で調整していないのに調整し直さない: " + _win.RunningAutoTune?.Failure);
            Assert.AreEqual(before.sampleColor, zone.sampleColor, "待っている間に色を替えた");
            Assert.AreEqual(before.sampleUV, zone.sampleUV);

            var run = DriveAndApply();
            Assert.AreEqual(1, Zones.Count);
            AssertTuned(zone, run, uv, "調整し直した値が入っていない");

            Undo.PerformUndo();
            zone = Zones[0];
            Assert.AreEqual(before.sampleColor, zone.sampleColor, "1 回の Undo で色が戻らない");
            Assert.AreEqual(before.sampleUV, zone.sampleUV, "1 回の Undo で位置が戻らない");
            Assert.AreEqual(before.tolerance, zone.tolerance, 1e-6f, "1 回の Undo で値が戻らない");
        }

        // ウィンドウが覚える自動調整の入力は、再読み込み・ウィンドウの開き直しで消える。その後も、自動調整の値のままのゾーンは取り直しで
        // 調整し直す(ゾーンと一緒に保存したフラグで見る。以前は既定と違う値を手調整と見て、何も知らせずに色だけ替えていた)。
        [TestCase(SelectionMethod.Material)]
        [TestCase(SelectionMethod.Classic)]
        public void Repick_AfterTheWindowForgotTheAutoTune_TunesAgain(SelectionMethod method) {
            using var newZones = NewZonesUse(method);
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            DriveAndApply();
            var zone = Zones[0];
            // 新しい選択が書くのは許容範囲の初期値と模様保持だけなので、この前提は旧い選択でだけ立つ。
            if (method == SelectionMethod.Classic) {
                Assume.That(AutoTuneService.UserOverwrittenSettings(zone), Is.Not.Empty, "テストの前提: 自動調整で既定と違う値が入る");
            }
            _win.ForgetAutoTuneRecords();
            Assert.IsFalse(_win.TryGetAutoTuneInput(zone.id, out _), "テストの前提: 入力を忘れた");

            var picked = ColorAt(40, 10);
            var uv = UvAt(40, 10);
            Assume.That(picked, Is.Not.EqualTo(zone.sampleColor), "テストの前提: 色が変わる");
            _win.ApplyEyedropperSample(zone, picked, uv);
            Assert.IsTrue(_win.IsJobBlockingUI, "自動調整の値のままなのに調整し直さない: " + _win.RunningAutoTune?.Failure);

            var run = DriveAndApply();
            AssertTuned(zone, run, uv, "調整し直した値が入っていない");
        }

        // 手で調整したゾーンは、今までどおり色と位置だけを取り直す(調整し直さない)。
        [Test]
        public void Repick_ZoneAdjustedByHand_OnlyChangesTheColor() {
            IrocaWindow.AutoTuneOnPick = false;
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            var zone = Zones[0];
            zone.SetToleranceManually(0.35f);   // 許容範囲のスライダー
            IrocaWindow.AutoTuneOnPick = true;

            var picked = ColorAt(40, 10);
            var uv = UvAt(40, 10);
            _win.ApplyEyedropperSample(zone, picked, uv);
            Assert.IsFalse(_win.IsJobBlockingUI, "手で調整したゾーンを調整し直した");
            Assert.AreEqual(picked, zone.sampleColor, "色を取り直していない");
            Assert.AreEqual(uv, zone.sampleUV);
            Assert.AreEqual(0.35f, zone.tolerance, 1e-6f, "手で入れた値を変えた");
            Assert.AreEqual(0, _svc.requests, "手で調整したゾーンで AI に求めた");
        }

        // 自動調整したゾーンに塗り先の色を選ぶと、模様保持を導き直す(ウィンドウの色の欄と同じ ZoneEdits)。
        [Test]
        public void TargetPickedAfterThePick_RederivesTheValueBlend() {
            _win.AddZoneByEyedropper(ColorAt(LeakScene.ClickX, LeakScene.ClickY), LeakScene.ClickUv);
            DriveAndApply();
            var zone = Zones[0];
            var dark = new Color(0.05f, 0.05f, 0.05f);
            Assert.IsTrue(ZoneEdits.SetTargetFromField(zone, dark));
            Assert.AreEqual(ZoneAutoTuner.ValueBlendFor(zone.sampleColor, dark), zone.valueBlend, "塗り先で導き直していない");
            Assert.IsTrue(_win.TryGetAutoTuneInput(zone.id, out var input));
            Assert.IsTrue(AutoTuneService.UntouchedByUser(zone, input), "導き直した模様保持を手調整と見た");
        }

        // スポイトのボタンを押したら(設定がオン)、次のエディタの更新で元の画像を AI に渡しておく(埋め込みの計算が先に始まる)。
        [UnityTest]
        public IEnumerator ArmingTheEyedropper_HandsTheSourceToTheAi() {
            _win.ArmEyedropper(IrocaWindow.NewZoneEyedropperId);
            _win.WarmAiForPick();
            for (int i = 0; i < 5 && _svc.sourceKey == null; i++) {
                yield return null;
            }
            Assert.IsNotNull(_svc.sourceKey, "元の画像を渡していない");
            Assert.AreEqual(_win.Preview.TrueSourceCacheKey(), _svc.sourceKey, "自動調整と同じ鍵で渡していない");
            Assert.IsTrue(_svc.canonicalOrientation, "新しい選択のゾーンを塗る前なのに、向きをそろえずに渡した");
            Assert.AreEqual(0, _svc.requests, "温めるだけで提案を求めた");
        }

        // スポイトのボタンを押したら、新しい選択では領域と素材の地図を背景で作り始め、塗る側の選択キャッシュが持つ
        // (最初のクリックで作らせない)。自動調整をオフにしても作る。旧い選択では作らない。
        [UnityTest]
        public IEnumerator ArmingTheEyedropper_PrefetchesTheMaterialScene_OnlyWithTheNewSelection() {
            var pipeline = _win.Preview.Pipeline;
            IrocaWindow.AutoTuneOnPick = false;
            _win.ArmEyedropper(IrocaWindow.NewZoneEyedropperId);
            using (MaterialSelectionFlag.Off()) {
                _win.WarmAiForPick();
                for (int i = 0; i < 5; i++) {
                    yield return null;
                }
            }
            Assert.IsFalse(pipeline.Selection.HasScene(pipeline.TrueSourceW, pipeline.TrueSourceH), "旧い選択なのに地図を作った");

            using (MaterialSelectionFlag.On()) {
                _win.WarmAiForPick();
                var end = System.DateTime.UtcNow.AddSeconds(60);
                while (System.DateTime.UtcNow < end
                       && !(pipeline.TrueSourceW > 0 && pipeline.Selection.HasScene(pipeline.TrueSourceW, pipeline.TrueSourceH))) {
                    yield return null;
                }
                Assert.IsTrue(pipeline.Selection.HasScene(pipeline.TrueSourceW, pipeline.TrueSourceH), "地図を作らなかった");
            }
        }

        [UnityTest]
        public IEnumerator ArmingTheEyedropper_DoesNothing_WhenOffOrTheAiFailed() {
            IrocaWindow.AutoTuneOnPick = false;
            _win.ArmEyedropper(IrocaWindow.NewZoneEyedropperId);
            _win.WarmAiForPick();
            for (int i = 0; i < 3; i++) {
                yield return null;
            }
            Assert.IsNull(_svc.sourceKey, "設定がオフなのに渡した");

            IrocaWindow.AutoTuneOnPick = true;
            _svc.Set(MaskSuggestPhase.Error);
            _win.WarmAiForPick();
            for (int i = 0; i < 3; i++) {
                yield return null;
            }
            Assert.IsNull(_svc.sourceKey, "AI がエラーなのに渡した");
            Assert.AreEqual(MaskSuggestPhase.Error, _svc.phase, "温めるだけでエラーを解いた");
        }
    }
}
