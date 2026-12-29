// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// マスクの欄(MaskSection・MeshPartSection)と、ウィンドウの上部の AI の知らせと導入の案内(AiAlertsView・AiSetupView。
    /// docs/ui-toolkit-migration.md の段 5b)の木を組み、ウィンドウの状態が要素へ写ることと、押せない要素が理由をツールチップに出すこと。
    /// 要素を通る経路(値を変える・ボタンを押す → コールバック → 入口)は、欄をテスト用の表示したウィンドウのパネルへ移して確かめる
    /// (パネルの無い要素は、値を変えてもコールバックを呼ばない)。
    /// </summary>
    public class MaskSectionTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private LanguageMode _languageBefore;
        private bool _developerBefore;
        private bool _restartBefore, _bannerDismissedBefore, _bannerHiddenBefore;
        private IMaskSuggestService _serviceBefore;
        private IrocaWindow _win;
        private EditorWindow _panelHost;

        [SetUp]
        public void SetUp() {
            _languageBefore = Localization.CurrentLanguage;
            _developerBefore = IrocaWindow.ShowDeveloperSettings;
            _restartBefore = SessionState.GetBool(MaskSuggestInstall.RestartRecommendedKey, false);
            _bannerDismissedBefore = SessionState.GetBool(IrocaPrefs.AiSetupBannerDismissed, false);
            _bannerHiddenBefore = MaskSuggestSection.BannerHidden;
            _serviceBefore = MaskSuggestBridge.Service;
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_win, null);
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
            IrocaWindow.ShowDeveloperSettings = _developerBefore;
            SessionState.SetBool(MaskSuggestInstall.RestartRecommendedKey, _restartBefore);
            SessionState.SetBool(IrocaPrefs.AiSetupBannerDismissed, _bannerDismissedBefore);
            if (MaskSuggestSection.BannerHidden != _bannerHiddenBefore) {
                MaskSuggestSection.BannerHidden = _bannerHiddenBefore;
            }
            MaskSuggestBridge.Service = _serviceBefore;
            if (_panelHost != null) {
                // 画面なしでは閉じるときも描く先が無いことをエラーで出す(TearDown はテスト本体と別に記録を見る)。
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                    LogAssert.ignoreFailingMessages = true;
                }
                _panelHost.Close();
                _panelHost = null;
            }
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

        private static T Q<T>(VisualElement root, string name) where T : VisualElement {
            var e = root.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        private MaskSection Section => Q<MaskSection>(_win.rootVisualElement, "iroca-mask");

        // 表示したウィンドウのパネルへ要素を移す(コールバックが呼ばれるように)。
        private void Mount(VisualElement e) {
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            // 画面なしの batchmode(-nographics)では、ウィンドウを出す・閉じるたびに Unity が描く先が無いことを Console にエラーで出す
            // (出る回数と文言は時機で変わる。パネルは作られ、イベントは届く)。このテストの間はエラーの記録で落とさない。
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
            _panelHost.Show();
            _panelHost.rootVisualElement.Add(e);
            Assert.IsNotNull(e.panel, "テストの前提: 要素がパネルに付いている");
        }

        // ボタンを押す(キーボードの決定と同じ経路。Button は押されたときと同じ処理を呼ぶ)。
        private static void Press(Button b) {
            using (var e = new NavigationSubmitEvent()) {
                e.target = b;
                b.SendEvent(e);
            }
        }

        // 開閉・編集対象のまとめ・ブラシが ON の印が写る。畳んだ欄は中身を写さない。
        [Test]
        public void MaskSection_MirrorsTheMaskView() {
            var mv = _win._maskView;
            mv.maskFoldout = true;
            mv.maskPaintActive = false;
            _win.RefreshSections();
            var section = Section;
            Assert.IsTrue(Q<Foldout>(section, "iroca-mask-foldout").value, "開いた状態が写っていない");
            Assert.AreEqual(string.Format(Localization.MaskCurrentTargetFormat, mv.ActiveTargetName(), mv.ActiveLayerName()),
                Q<Label>(section, "iroca-mask-summary").text, "編集対象のまとめ");
            var edit = Q<Button>(section, "iroca-mask-edit");
            Assert.AreEqual(Localization.MaskEditOpenTooltip, edit.tooltip);
            Assert.IsFalse(edit.ClassListContains("iroca-button--on"), "ブラシが OFF なのに色が付いている");

            mv.maskPaintActive = true;
            _win.RefreshSections();
            Assert.IsTrue(edit.ClassListContains("iroca-button--on"), "ブラシが ON の色が付かない");
            mv.maskPaintActive = false;

            mv.maskFoldout = false;
            _win.RefreshSections();
            Assert.IsFalse(Q<Foldout>(section, "iroca-mask-foldout").value, "畳んだ状態が写っていない");
        }

        // 「共通マスク」は製品の決まった文言なので、長い名前として切らない(英語の「Common Mask (All Zones)」が「Common Mask (…」になった)。
        [TestCase(LanguageMode.Japanese)]
        [TestCase(LanguageMode.English)]
        public void Summary_ShowsTheCommonMaskInFull(LanguageMode language) {
            Localization.CurrentLanguage = language;
            var mv = _win._maskView;
            mv.maskFoldout = true;
            Assert.IsTrue(mv.ActiveTargetIsCommon, "テストの前提: 編集対象が共通マスク");
            _win.RefreshSections();
            Assert.AreEqual(string.Format(Localization.MaskCurrentTargetFormat, Localization.MaskTargetCommon, mv.ActiveLayerName()),
                Q<Label>(Section, "iroca-mask-summary").text, "共通マスクの名前が切れた");
        }

        // 長いゾーン名でも、マスクの種類(除外・含める)は省略されずに見え、全文はツールチップの 1 行目で読める。
        [Test]
        public void Summary_KeepsTheLayerAndShowsTheFullNameInTheTooltip() {
            var mv = _win._maskView;
            mv.maskFoldout = true;
            const string longName = "とても長いゾーンの名前 Very_Long_Zone_Name_2026_final";
            int index = _win.Editing.AddZone();
            _win.Session.zones[index].name = longName;
            mv.SelectMaskTarget(index);
            _win.RefreshSections();
            var summary = Q<Label>(Section, "iroca-mask-summary");
            Assert.AreEqual(string.Format(Localization.MaskCurrentTargetFormat, MaskSection.ShortName(longName), mv.ActiveLayerName()),
                summary.text, "種類まで見えるまとめになっていない");
            Assert.AreEqual(string.Format(Localization.MaskCurrentTargetFormat, longName, mv.ActiveLayerName()),
                summary.tooltip.Split('\n')[0], "ツールチップの 1 行目に全文が無い");

            Assert.AreEqual("上着", MaskSection.ShortName("上着"), "短い名前を変えた");
            string cut = MaskSection.ShortName(longName);
            Assert.LessOrEqual(cut.Length, MaskSection.MaxSummaryNameLength);
            StringAssert.EndsWith("…", cut);
            // 絵文字(2 つで 1 文字)の途中で切ると、文字化けの記号が残る。
            string emoji = new string('a', MaskSection.MaxSummaryNameLength - 2) + "😀😀";
            Assert.IsFalse(char.IsHighSurrogate(MaskSection.ShortName(emoji)[MaskSection.ShortName(emoji).Length - 2]),
                "2 つで 1 文字の組の途中で切った");
        }

        // メッシュが無いとき、島の表示と UV の詳しい表示は押せず、理由と使えるようにする方法をツールチップに出す。
        [Test]
        public void MeshRow_DisabledTogglesExplainWhy() {
            IrocaWindow.ShowDeveloperSettings = true;
            _win._maskView.maskFoldout = true;
            var parts = _win._maskView.MeshParts;
            Assert.IsNotNull(parts, "テストの前提: メッシュの操作がある");
            _ = parts.Found;   // 探し終えた状態にする(描画の外へ回さない)
            Assert.IsFalse(parts.HasMesh, "テストの前提: テスト用のテクスチャを使うメッシュは無い");
            _win.RefreshSections();
            var section = Section;
            Assert.AreEqual(WrappedText.Of(Localization.MeshStatusNone), Q<Label>(section, "iroca-mesh-status").text);
            var islands = Q<Toggle>(section, "iroca-mesh-islands");
            Assert.IsFalse(islands.enabledSelf, "メッシュが無いのに島の表示が押せる");
            Assert.AreEqual(Localization.MeshShowIslandsNoMeshTooltip, islands.tooltip);
            var developer = Q<VisualElement>(section, "iroca-mesh-uv-details");
            Assert.AreEqual(DisplayStyle.Flex, developer.style.display.value, "開発者向けの設定を出しているのに UV の詳しい表示が無い");
            var fill = Q<Toggle>(section, "iroca-mesh-uv-fill");
            Assert.IsFalse(fill.enabledSelf);
            Assert.AreEqual(Localization.MeshShowIslandsNoMeshTooltip, fill.tooltip);

            IrocaWindow.ShowDeveloperSettings = false;
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.None, developer.style.display.value, "開発者向けの設定を隠しても UV の詳しい表示が残る");
        }

        // メッシュの行のラベルは、設定列が広ければほかの欄と同じ幅、狭ければ欄に幅を譲る。譲る境で幅が飛ばず、文字は欠けさせない。
        [Test]
        public void MeshRow_LabelGivesWayOnlyWhenTheColumnIsNarrow() {
            Assert.AreEqual(150f, MeshPartSection.RowLabelWidth(150f, float.PositiveInfinity, 48f), "測る前に縮めた");
            Assert.AreEqual(150f, MeshPartSection.RowLabelWidth(150f, 224f, 48f), "広い列で、ほかの欄とラベルの幅がそろわない");
            Assert.AreEqual(150f, MeshPartSection.RowLabelWidth(150f, 150f, 48f), "境でラベルの幅が飛ぶ");
            Assert.AreEqual(93f, MeshPartSection.RowLabelWidth(138f, 93f, 48f), "狭い列で欄に幅を譲らない");
            Assert.AreEqual(48f, MeshPartSection.RowLabelWidth(138f, -20f, 48f), "ラベルの文字が入る幅より縮めた");
            Assert.AreEqual(40f, MeshPartSection.RowLabelWidth(40f, -20f, 48f), "ほかの欄のラベルより広げた");
        }

        // 要素を通る経路: 見出しを押すとウィンドウの開閉の状態に写る(保存する内容ではないので Undo には載せない)。
        [Test]
        public void FoldingTheElement_WritesTheMaskViewState() {
            _win._maskView.maskFoldout = true;
            _win.RefreshSections();
            var section = Section;
            Mount(section);
            Q<Foldout>(section, "iroca-mask-foldout").value = false;
            Assert.IsFalse(_win._maskView.maskFoldout, "折りたたみの操作が窓の状態に写らない");
        }

        // ジョブの間は欄を止める(押せない)。
        [Test]
        public void MaskSection_IsDisabledDuringAJob() {
            _win.RefreshSections();
            var field = typeof(IrocaWindow).GetField("_autoTune", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "テストの前提: 自動調整の実行を持つ欄が無い");
            var refreshShell = typeof(IrocaWindow).GetMethod("RefreshShell", BindingFlags.Instance | BindingFlags.NonPublic);
            try {
                field.SetValue(_win, System.Runtime.Serialization.FormatterServices.GetUninitializedObject(field.FieldType));
                refreshShell.Invoke(_win, null);
                Assert.IsFalse(Section.enabledSelf, "ジョブ中にマスクの欄が押せる");
            } finally {
                field.SetValue(_win, null);
            }
            refreshShell.Invoke(_win, null);
            Assert.IsTrue(Section.enabledSelf, "ジョブが終わっても欄が止まったまま");
        }

        // Sentis が無いとき: 導入の案内と導入のボタンを出す。導入直後の再起動の勧めは「あとで」で消え、案内は「閉じる」で消える。
        [Test]
        public void AiNotices_ShowAndCloseThroughTheButtons() {
            MaskSuggestBridge.Service = null;
            SessionState.SetBool(MaskSuggestInstall.RestartRecommendedKey, true);
            SessionState.SetBool(IrocaPrefs.AiSetupBannerDismissed, false);
            if (MaskSuggestSection.BannerHidden) {
                MaskSuggestSection.BannerHidden = false;
            }
            _win.RefreshSections();
            var root = _win.rootVisualElement;
            var restart = Q<NoticeView>(root, "iroca-notice-ai-restart");
            Assert.IsTrue(restart.Shown, "導入直後の再起動の勧めが出ない");
            var setup = Q<AiSetupView>(root, "iroca-ai-setup");
            Assert.AreEqual(DisplayStyle.Flex, setup.style.display.value, "導入の案内が出ない");
            var install = Q<Button>(setup, "iroca-ai-setup-install");
            Assert.AreEqual(DisplayStyle.Flex, install.style.display.value, "導入のボタンが無い");
            Assert.IsFalse(string.IsNullOrEmpty(install.tooltip), "導入のボタンにツールチップが無い");
            Assert.AreEqual(DisplayStyle.None, Q<VisualElement>(setup, "iroca-ai-setup-download-row").style.display.value,
                "Sentis が無いのにモデルのダウンロードを出す");

            var top = Q<VisualElement>(root, "iroca-top");
            Mount(top);
            // 再起動の勧めの 2 つめのボタン(あとで)。
            var later = restart.Query<Button>().ToList()[1];
            Assert.AreEqual(Localization.AiSuggestRestartLater, later.text);
            Press(later);
            Assert.IsFalse(SessionState.GetBool(MaskSuggestInstall.RestartRecommendedKey, false), "「あとで」で勧めが消えない");
            _win.RefreshSections();
            Assert.IsFalse(restart.Shown, "「あとで」の後も勧めが出ている");

            // 導入の案内の 1 つめのボタン(閉じる)。
            var dismiss = Q<NoticeView>(setup, "iroca-notice-ai-setup").Query<Button>().ToList()[0];
            Assert.AreEqual(Localization.AiBannerDismiss, dismiss.text);
            Press(dismiss);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.None, setup.style.display.value, "「閉じる」の後も導入の案内が出ている");
        }

        // 「閉じる」「今後表示しない」で消した後でも、本人が導入を始めたら案内の帯が戻る(進み・失敗・次の手順はこの帯にしか出ない)。
        [Test]
        public void AiSetupBanner_ComesBackWhenTheUserStartsTheSetup() {
            MaskSuggestBridge.Service = null;
            MaskSuggestSection.DismissBannerForSession();
            MaskSuggestSection.BannerHidden = true;
            Assert.IsFalse(MaskSuggestSection.SetupBannerShown, "テストの前提: 帯を消してある");
            MaskSuggestSection.RestoreBanner();
            Assert.IsTrue(MaskSuggestSection.SetupBannerShown, "導入を始めても帯が戻らない");
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.Flex, Q<AiSetupView>(_win.rootVisualElement, "iroca-ai-setup").style.display.value);
        }

        // 表示の言語を切り替えると、見出し・メッシュの行の文言が付け直される。
        [Test]
        public void LanguageSwitch_RetextsTheSection() {
            _win._maskView.maskFoldout = true;
            foreach (var lang in new[] { LanguageMode.Japanese, LanguageMode.English, LanguageMode.Japanese }) {
                Localization.CurrentLanguage = lang;
                _win.RefreshSections();
                var section = Section;
                Assert.AreEqual(Localization.ExclusionMask, Q<Foldout>(section, "iroca-mask-foldout").text, $"{lang}: 見出し");
                Assert.AreEqual(Localization.MaskEditOpen, Q<Button>(section, "iroca-mask-edit").text, $"{lang}: 編集のボタン");
                // 図だけのボタンなので、名前はツールチップの 1 行目に出す。
                StringAssert.StartsWith(Localization.MeshResearch + "\n", Q<Button>(section, "iroca-mesh-research").tooltip, $"{lang}: 探し直す");
            }
        }
    }
}
