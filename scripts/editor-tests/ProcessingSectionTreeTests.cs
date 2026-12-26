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
    /// 加工設定の欄(ProcessingSection)とプレビューを本体に描かない間の案内の欄(PreviewDetachedView。docs/ui-toolkit-migration.md の
    /// 段 5a)のツリーを組み、文書の値が要素へ写ることと、書き込みの入口が Undo 1 手で書くこと。要素を通る経路(値を変える → コールバック →
    /// 入口)は、欄をテスト用の表示したウィンドウのパネルへ移して確かめる(パネルの無い要素は、値を変えてもコールバックを呼ばない)。
    /// </summary>
    public class ProcessingSectionTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private LanguageMode _languageBefore;
        private IrocaWindow _win;
        private EditorWindow _panelHost;
        private IrocaPreviewWindow _previewWindow;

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
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
            if (_panelHost != null) {
                // 画面なしでは閉じるときも描く先が無いことをエラーで出す(TearDown はテスト本体と別に記録を見る)。
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                    LogAssert.ignoreFailingMessages = true;
                }
                _panelHost.Close();
                _panelHost = null;
            }
            if (_previewWindow != null) {
                Object.DestroyImmediate(_previewWindow);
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

        private ProcessingSection Section {
            get {
                var s = _win.rootVisualElement.Q<ProcessingSection>("iroca-processing");
                Assert.IsNotNull(s, "加工設定の欄が組まれていない");
                return s;
            }
        }

        private static T Q<T>(VisualElement root, string name) where T : VisualElement {
            var e = root.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        // 開くと文書の値が写り、押せない「境界クリーンアップの半径」は理由をツールチップに出す。
        [Test]
        public void ValuesMirrorTheDocument_AndDisabledRadiusExplainsWhy() {
            var s = _win.Session;
            s.edgeFeather = 0.25f;
            s.antiAliasCleanup = 2;
            s.useDecontamination = false;
            s.decontaminationRadius = 3;
            _win.ProcessingFoldout = true;
            _win.ProcessingDetailFoldout = true;
            _win.RefreshSections();
            var section = Section;
            Assert.IsTrue(Q<Foldout>(section, "iroca-processing-foldout").value, "開いた状態が写っていない");
            Assert.IsTrue(Q<Foldout>(section, "iroca-processing-details").value, "詳細設定を開いた状態が写っていない");
            Assert.AreEqual(0.25f, Q<Slider>(section, "iroca-processing-edge-feather").value, 1e-6f);
            Assert.AreEqual(2, Q<SliderInt>(section, "iroca-processing-aa-cleanup").value);
            Assert.IsFalse(Q<Toggle>(section, "iroca-processing-decontamination").value);
            var radius = Q<SliderInt>(section, "iroca-processing-decontamination-radius");
            Assert.AreEqual(3, radius.value);
            Assert.IsFalse(radius.enabledSelf, "境界クリーンアップがオフなのに半径が押せる");
            Assert.AreEqual(Localization.DecontaminationRadiusDisabledTooltip, radius.tooltip);

            s.useDecontamination = true;
            _win.RefreshSections();
            Assert.IsTrue(radius.enabledSelf, "境界クリーンアップをオンにしても半径が押せない");
            Assert.AreEqual(Localization.DecontaminationRadiusTooltip, radius.tooltip);
        }

        // 前の選び方だけが読む全体の設定は、全部のゾーンが新しい選び方のときだけ隠れる。有効のオン・オフは見ない。隠しても値は変えない。
        [Test]
        public void ClassicOnlySettings_AreHiddenOnlyWhenEveryZoneIsMaterial() {
            using var flag = MaterialSelectionFlag.On();   // ゾーンが無いときは、これから作るゾーンの選び方で決まる
            var s = _win.Session;
            s.zones.Clear();
            s.antiAliasCleanup = 2;
            s.holeFillPasses = 7;
            _win.ProcessingFoldout = true;
            _win.ProcessingDetailFoldout = true;
            void Check(bool shown, string what) {
                _win.RefreshSections();
                var section = Section;
                CollectionAssert.AreEquivalent(SelectionDefaults.ClassicOnlySettingFields, section.ClassicOnlyElements.Keys,
                    "一覧と隠す欄が食い違う");
                foreach (var pair in section.ClassicOnlyElements) {
                    Assert.AreEqual(shown, pair.Value.style.display.value != DisplayStyle.None, $"{what}: {pair.Key}");
                }
                Assert.AreNotEqual(DisplayStyle.None,
                    Q<SliderInt>(section, "iroca-processing-decontamination-radius").style.display.value, what + ": 効く欄が隠れている");
            }
            Check(false, "ゾーンなし");
            s.zones.Add(new ColorZone { selectionMethod = SelectionMethod.Material });
            Check(false, "新しい選び方だけ");
            s.zones.Add(new ColorZone { selectionMethod = SelectionMethod.Classic, enabled = false });
            Check(true, "無効の前の選び方が混ざる");
            s.zones[0].enabled = false;
            Check(true, "全部無効");
            s.zones.RemoveAt(1);
            Check(false, "前の選び方を消した");
            Assert.AreEqual(2, s.antiAliasCleanup, "隠した欄の値を変えた");
            Assert.AreEqual(7, s.holeFillPasses, "隠した欄の値を変えた");
        }

        // 書き込みの入口は、書く前に文書の Undo を記録する(続けた書き込みも 1 回の Undo で戻る)。
        [Test]
        public void WriteEntry_RecordsOneUndoStep() {
            _win.ProcessingFoldout = true;
            float before = _win.Session.edgeFeather;
            Undo.IncrementCurrentGroup();
            _win.WriteProcessing(s => s.edgeFeather = 0.3f);
            _win.WriteProcessing(s => s.edgeFeather = 0.6f);
            _win.RefreshSections();
            Assert.AreEqual(0.6f, Q<Slider>(Section, "iroca-processing-edge-feather").value, 1e-6f, "書いた値がスライダーに写っていない");
            Undo.PerformUndo();
            Assert.AreEqual(before, _win.Session.edgeFeather, 1e-6f, "続けた書き込みが 1 回の Undo で戻らない");
            _win.RefreshSections();
            Assert.AreEqual(before, Q<Slider>(Section, "iroca-processing-edge-feather").value, 1e-3f, "Undo がスライダーに写っていない");
        }

        // 要素を通る経路: 表示したウィンドウのパネルで値を変えると、コールバックがウィンドウの入口を呼んで文書に書き、1 回の Undo で戻る。
        // 写す(SetValueWithoutNotify)だけでは書かない。
        [Test]
        public void ChangingTheElement_WritesThroughTheWindowEntry() {
            _win.ProcessingFoldout = true;
            _win.Session.useDecontamination = true;
            _win.Session.antiAliasCleanup = 3;
            _win.RefreshSections();
            var section = Section;
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            // 画面なしの batchmode(-nographics)では、ウィンドウを出す・閉じるたびに Unity が描く先が無いことを Console にエラーで出す
            // (出る回数と文言は時機で変わる。パネルは作られ、イベントは届く)。このテストの間はエラーの記録で落とさない
            // (この設定はテストごとに戻る。閉じる時は TearDown でもう一度立てる)。
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
            _panelHost.Show();
            _panelHost.rootVisualElement.Add(section);
            Assert.IsNotNull(section.panel, "テストの前提: 欄がパネルに付いている");

            var aa = Q<SliderInt>(section, "iroca-processing-aa-cleanup");
            aa.SetValueWithoutNotify(1);
            Assert.AreEqual(3, _win.Session.antiAliasCleanup, "写しただけで文書に書いた");

            Undo.IncrementCurrentGroup();
            aa.value = 5;
            Assert.AreEqual(5, _win.Session.antiAliasCleanup, "スライダーの変更が文書に書かれない");
            var toggle = Q<Toggle>(section, "iroca-processing-decontamination");
            Undo.IncrementCurrentGroup();
            toggle.value = false;
            Assert.IsFalse(_win.Session.useDecontamination, "トグルの変更が文書に書かれない");
            _win.RefreshSections();
            Assert.IsFalse(Q<SliderInt>(section, "iroca-processing-decontamination-radius").enabledSelf,
                "トグルを切った後も半径が押せる");
            Undo.PerformUndo();
            Assert.IsTrue(_win.Session.useDecontamination, "トグルが 1 回の Undo で戻らない");
            Undo.PerformUndo();
            Assert.AreEqual(3, _win.Session.antiAliasCleanup, "スライダーが 1 回の Undo で戻らない");

            // 見出しの折りたたみを押す(値を変える)と、ウィンドウの開閉の状態に写る(保存する内容ではないので Undo には載せない)。
            Q<Foldout>(section, "iroca-processing-foldout").value = false;
            Assert.IsFalse(_win.ProcessingFoldout, "折りたたみの操作が窓の状態に写らない");
        }

        // ジョブの間は欄を止め(押せない)、入口も書かない。
        [Test]
        public void Section_IsDisabledDuringAJob() {
            _win.RefreshSections();
            var field = typeof(IrocaWindow).GetField("_autoTune", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "テストの前提: 自動調整の実行を持つ欄が無い");
            var refreshShell = typeof(IrocaWindow).GetMethod("RefreshShell", BindingFlags.Instance | BindingFlags.NonPublic);
            float before = _win.Session.edgeFeather;
            try {
                field.SetValue(_win, System.Runtime.Serialization.FormatterServices.GetUninitializedObject(field.FieldType));
                Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: ジョブ中");
                refreshShell.Invoke(_win, null);
                Assert.IsFalse(Section.enabledSelf, "ジョブ中に加工設定が押せる");
                _win.WriteProcessing(s => s.edgeFeather = before + 0.5f);
                Assert.AreEqual(before, _win.Session.edgeFeather, 1e-6f, "ジョブ中に加工設定を書いた");
            } finally {
                field.SetValue(_win, null);
            }
            refreshShell.Invoke(_win, null);
            Assert.IsTrue(Section.enabledSelf, "ジョブが終わっても欄が止まったまま");
        }

        // 表示の言語を切り替えると、見出し・ラベル・案内の文言が付け直される。
        [Test]
        public void LanguageSwitch_RetextsTheSection() {
            _win.ProcessingFoldout = true;
            foreach (var lang in new[] { LanguageMode.Japanese, LanguageMode.English, LanguageMode.Japanese }) {
                Localization.CurrentLanguage = lang;
                _win.RefreshSections();
                var section = Section;
                Assert.AreEqual(Localization.Processing, Q<Foldout>(section, "iroca-processing-foldout").text, $"{lang}: 見出し");
                Assert.AreEqual(Localization.EdgeFeather, Q<Slider>(section, "iroca-processing-edge-feather").label, $"{lang}: エッジぼかし");
                Assert.AreEqual(Localization.ProcessingDetailFoldout, Q<Foldout>(section, "iroca-processing-details").text, $"{lang}: 詳細設定");
            }
        }

        // 横並びでプレビューを別ウィンドウへ切り出している間は、プレビューの列の頭に案内を出す。利用者が別ウィンドウを閉じたら、
        // 閉じたウィンドウが UI の版を進め、次の殻の状態確認(定期の写し直しを待たない)で案内が隠れ、本体がプレビューを描く側へ戻る。
        [Test]
        public void ClosingThePreviewWindow_HidesTheColumnGuideOnTheNextPoll() {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            _win.position = new Rect(0f, 0f, IrocaUiConsts.Layout.SideBySideMinWidth + 400f, 800f);
            typeof(IrocaWindow).GetMethod("RefreshShell", flags).Invoke(_win, null);
            var poll = typeof(IrocaWindow).GetMethod("PollShellVersion", flags);
            var drawsInWindow = typeof(IrocaWindow).GetProperty("DrawsPreviewInWindow", flags);
            var column = Q<PreviewDetachedView>(_win.rootVisualElement, "iroca-preview-detached-column");
            Assert.IsFalse(IrocaPreviewWindow.IsOpen, "テストの前提: 別ウィンドウが開いていない");

            _previewWindow = ScriptableObject.CreateInstance<IrocaPreviewWindow>();
            typeof(IrocaPreviewWindow).GetField("_host", flags).SetValue(_previewWindow, _win);
            Assert.IsTrue(IrocaPreviewWindow.IsOpen, "テストの前提: 別ウィンドウが開いた扱いになる");
            _win.RequestRepaint();
            poll.Invoke(_win, null);
            Assert.AreEqual(DisplayStyle.Flex, column.style.display.value, "切り出している間、列に案内が出ない");
            Assert.IsFalse((bool)drawsInWindow.GetValue(_win), "切り出している間に本体もプレビューを描く");

            Object.DestroyImmediate(_previewWindow);
            _previewWindow = null;
            poll.Invoke(_win, null);
            Assert.IsFalse(IrocaPreviewWindow.IsOpen);
            Assert.AreEqual(DisplayStyle.None, column.style.display.value, "閉じた後の見回りで案内が隠れない");
            Assert.IsTrue((bool)drawsInWindow.GetValue(_win), "閉じた後に本体がプレビューを描く側へ戻らない");
        }
    }
}
