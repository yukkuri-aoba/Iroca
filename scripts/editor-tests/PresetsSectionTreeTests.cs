// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// プリセットの欄(PresetsSection。docs/ui-toolkit-migration.md の段 5c)のツリーを組み、ウィンドウの状態(PresetsView)が要素へ写ることと、
    /// 要素を通る経路(値を変える・ボタンを押す → コールバック → PresetsView の入口)。保存と削除は利用者のフォルダ(全プロジェクト
    /// 共通)へ、ほかと重ならない名前で書いて、終わったら消す。要素を通る経路は、欄をテスト用の表示したウィンドウのパネルへ移して確かめる
    /// (パネルの無い要素は、値を変えてもコールバックを呼ばない)。
    /// </summary>
    public class PresetsSectionTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private LanguageMode _languageBefore;
        private IrocaWindow _win;
        private EditorWindow _panelHost;
        private string _presetName;

        [SetUp]
        public void SetUp() {
            _languageBefore = Localization.CurrentLanguage;
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_win, null);
            _presetName = "IrocaPresetsSectionTest_" + System.Guid.NewGuid().ToString("N");
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
            PresetsView.DeleteConfirmForTests = null;
            string saved = PresetStore.PresetFilePath(PresetStore.UserPresetFolder, _presetName);
            if (File.Exists(saved)) {
                File.Delete(saved);
            }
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

        private PresetsSection Section => Q<PresetsSection>(_win.rootVisualElement, "iroca-presets");
        private PresetsView View => _win._presetsView;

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

        // 一覧の行のうち、名前が name のもの(無ければ null)。
        private static VisualElement RowOf(VisualElement section, string name) {
            var label = section.Query<Label>("iroca-presets-item-name").ToList().FirstOrDefault(l => l.text == name);
            return label?.parent;
        }

        // 開閉・保存名・保存先・「詳細」の中身が写る。畳んだ欄は見出しだけ。
        [Test]
        public void PresetsSection_MirrorsTheView() {
            var view = View;
            view.presetsFoldout = true;
            view.presetSaveName = "Mirror";
            view.presetStorageProject = false;
            view.presetAdvancedFoldout = true;
            view.presetIncludeMasks = false;
            view.presetApplyMasks = true;
            _win.RefreshSections();
            var section = Section;
            Assert.IsTrue(Q<Foldout>(section, "iroca-presets-foldout").value, "開いた状態が写っていない");
            Assert.AreEqual("Mirror", Q<TextField>(section, "iroca-presets-name").value, "保存名");
            Assert.IsFalse(Q<Button>(section, "iroca-presets-storage-project").ClassListContains("iroca-presets__segment--on"));
            Assert.IsTrue(Q<Button>(section, "iroca-presets-storage-user").ClassListContains("iroca-presets__segment--on"),
                "選んでいる保存先の印が無い");
            Assert.IsTrue(Q<Foldout>(section, "iroca-presets-advanced").value, "「詳細」の開閉");
            Assert.IsFalse(Q<Toggle>(section, "iroca-presets-include-masks").value, "マスクを保存する");
            Assert.IsTrue(Q<Toggle>(section, "iroca-presets-apply-masks").value, "マスクも読み込む");
            foreach (var name in new[] { "iroca-presets-save", "iroca-presets-storage-project", "iroca-presets-storage-user",
                         "iroca-presets-export-json", "iroca-presets-import-json" }) {
                Assert.IsFalse(string.IsNullOrEmpty(Q<Button>(section, name).tooltip), $"{name} にツールチップが無い");
            }
            Assert.AreEqual(Localization.PresetNameTooltip, Q<TextField>(section, "iroca-presets-name").tooltip);

            view.presetsFoldout = false;
            _win.RefreshSections();
            Assert.IsFalse(Q<Foldout>(section, "iroca-presets-foldout").value, "畳んだ状態が写っていない");
        }

        // 要素を通る経路: 見出し・保存名・保存先・「詳細」・チェックボックスを操作すると、ウィンドウの状態(PresetsView)に写る。どれも文書ではないので
        // Undo には載せない。
        [Test]
        public void EditingTheElements_WritesTheViewState() {
            View.presetsFoldout = true;
            View.presetAdvancedFoldout = true;
            View.presetStorageProject = true;
            View.presetIncludeMasks = true;
            _win.RefreshSections();
            var section = Section;
            Mount(section);
            int undoGroup = Undo.GetCurrentGroup();

            Q<TextField>(section, "iroca-presets-name").value = "Typed";
            Assert.AreEqual("Typed", View.presetSaveName, "保存名の入力が写らない");
            Press(Q<Button>(section, "iroca-presets-storage-user"));
            Assert.IsFalse(View.presetStorageProject, "保存先のボタンが写らない");
            Q<Toggle>(section, "iroca-presets-include-masks").value = false;
            Assert.IsFalse(View.presetIncludeMasks, "マスクを保存するの印が写らない");
            Q<Foldout>(section, "iroca-presets-advanced").value = false;
            Assert.IsFalse(View.presetAdvancedFoldout, "「詳細」の開閉が写らない");
            Q<Foldout>(section, "iroca-presets-foldout").value = false;
            Assert.IsFalse(View.presetsFoldout, "見出しの開閉が写らない");
            Assert.AreEqual(undoGroup, Undo.GetCurrentGroup(), "表示の設定の操作が Undo に載った");
        }

        // 「保存」で利用者のフォルダに書き、一覧に行(このテクスチャの印つき)が出る。行の「×」で(確かめてから)消え、行も消える。
        [Test]
        public void SaveAndDelete_ThroughTheButtons() {
            View.presetsFoldout = true;
            View.presetStorageProject = false;
            View.presetSaveName = _presetName;
            _win.RefreshSections();
            var section = Section;
            Mount(section);
            Press(Q<Button>(section, "iroca-presets-save"));
            string saved = PresetStore.PresetFilePath(PresetStore.UserPresetFolder, _presetName);
            Assert.IsTrue(File.Exists(saved), "「保存」で書かれていない");

            _win.RefreshSections();
            var row = RowOf(section, _presetName);
            Assert.IsNotNull(row, "保存したプリセットの行が一覧に出ない");
            Assert.IsNotNull(row.Q<Label>("iroca-presets-item-mark"), "このテクスチャで作った印が無い");
            Assert.AreEqual(Localization.LoadPresetTooltip, row.Q<Button>("iroca-presets-item-load").tooltip);
            Assert.AreEqual(Localization.DeletePresetTooltip, row.Q<Button>("iroca-presets-item-delete").tooltip);

            PresetsView.DeleteConfirmForTests = () => false;
            Press(row.Q<Button>("iroca-presets-item-delete"));
            Assert.IsTrue(File.Exists(saved), "確かめで「やめる」を選んだのに消えた");
            PresetsView.DeleteConfirmForTests = () => true;
            Press(row.Q<Button>("iroca-presets-item-delete"));
            Assert.IsFalse(File.Exists(saved), "「×」で消えない");
            _win.RefreshSections();
            Assert.IsNull(RowOf(section, _presetName), "消したプリセットの行が残る");
        }

        // ジョブの間は欄を止める(押せない)。
        [Test]
        public void PresetsSection_IsDisabledDuringAJob() {
            _win.RefreshSections();
            var field = typeof(IrocaWindow).GetField("_autoTune", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "テストの前提: 自動調整の実行を持つ欄が無い");
            var refreshShell = typeof(IrocaWindow).GetMethod("RefreshShell", BindingFlags.Instance | BindingFlags.NonPublic);
            try {
                field.SetValue(_win, System.Runtime.Serialization.FormatterServices.GetUninitializedObject(field.FieldType));
                refreshShell.Invoke(_win, null);
                Assert.IsFalse(Section.enabledSelf, "ジョブ中にプリセットの欄が押せる");
            } finally {
                field.SetValue(_win, null);
            }
            refreshShell.Invoke(_win, null);
            Assert.IsTrue(Section.enabledSelf, "ジョブが終わっても欄が止まったまま");
        }

        // 表示の言語を切り替えると文言が付け直され、保存名は変わらない(ラベルの付け直しの合図で保存名を上書きしない)。
        [Test]
        public void LanguageSwitch_RetextsTheSectionAndKeepsTheName() {
            View.presetsFoldout = true;
            View.presetAdvancedFoldout = true;
            View.presetSaveName = "Keep";
            var section = Section;
            Mount(section);
            foreach (var lang in new[] { LanguageMode.Japanese, LanguageMode.English, LanguageMode.Japanese }) {
                Localization.CurrentLanguage = lang;
                _win.RefreshSections();
                Assert.AreEqual(Localization.Presets, Q<Foldout>(section, "iroca-presets-foldout").text, $"{lang}: 見出し");
                Assert.AreEqual(Localization.PresetName, Q<TextField>(section, "iroca-presets-name").label, $"{lang}: 保存名");
                Assert.AreEqual(Localization.SavePreset, Q<Button>(section, "iroca-presets-save").text, $"{lang}: 保存");
                Assert.AreEqual(Localization.PresetSaveDestination, Q<Label>(section, "iroca-presets-destination-label").text,
                    $"{lang}: 保存先");
                Assert.AreEqual(Localization.PresetApplyMasks, Q<Toggle>(section, "iroca-presets-apply-masks").text, $"{lang}: 印");
                Assert.AreEqual("Keep", View.presetSaveName, $"{lang}: 言語の切り替えで保存名が変わった");
            }
        }
    }
}
