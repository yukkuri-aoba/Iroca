// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウの殻(UI Toolkit)のツリーを組み、ウィンドウの状態が要素へ写ること(docs/ui-toolkit-migration.md の段 2)。
    /// ウィンドウは表示せず、CreateGUI を直に呼んでツリーだけを作る(UI Test Framework は使わない)。見るのは、要素が組まれていることと、
    /// 状態(開いているテクスチャ・書き出しの設定・テクスチャの有無で変わる表示)が写ることだけで、見た目は撮影の比較で見る。
    /// </summary>
    public class WindowShellTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        private LanguageMode _languageBefore;
        private EditorWindow _panelHost;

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

        private T Q<T>(string name) where T : VisualElement {
            var e = _win.rootVisualElement.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        private static bool Shown(VisualElement e) => e.resolvedStyle.display != DisplayStyle.None
            && e.style.display != DisplayStyle.None;

        [Test]
        public void TreeIsBuiltAndStateIsCopied() {
            // 欄が組まれている。
            Q<VisualElement>("iroca-head");
            Q<Button>("iroca-head-more");
            Q<VisualElement>("iroca-top");
            Q<VisualElement>("iroca-export");
            Q<ScrollView>("iroca-settings");

            // 開いているテクスチャがテクスチャ欄に写り、テクスチャを開く前の案内は出ていない。
            Assert.AreSame(_win.SourceTexture, Q<ObjectField>("iroca-texture-field").value);
            Assert.IsFalse(Shown(Q<VisualElement>("iroca-empty")), "テクスチャを開いているのに、開く前の案内が出ている");
            Assert.AreEqual(Visibility.Visible, Q<Button>("iroca-texture-close").style.visibility.value, "テクスチャを開いているのに「閉じる」が無い");

            // 書き出しの設定が写る(値を書き換えて写し直すと、要素の値も変わる。変更の通知は出さない)。
            var saveAsNew = Q<Toggle>("iroca-export-save-as-new");
            var fileName = Q<TextField>("iroca-export-file-name");
            Assert.AreEqual(_win._exportView.saveAsNewFile, saveAsNew.value);
            _win._exportView.saveAsNewFile = false;
            _win._exportView.newFileName = "shell_test_name";
            _win.RefreshSections();
            Assert.IsFalse(saveAsNew.value);
            Assert.AreEqual("shell_test_name", fileName.value);
            Assert.IsFalse(fileName.enabledSelf, "新規ファイルにしないのに、ファイル名の欄が押せる");
            Assert.AreEqual(Localization.FileNameDisabledTooltip, fileName.tooltip, "無効のファイル名の欄に理由が出ていない");

            // テクスチャを閉じると、開く前の案内が出て、書き出しは理由つきで止まる。
            _win.SwitchSourceTexture(null);
            _win.RefreshSections();
            Assert.IsNull(Q<ObjectField>("iroca-texture-field").value);
            Assert.IsTrue(Shown(Q<VisualElement>("iroca-empty")), "テクスチャを閉じたのに、開く前の案内が出ない");
            Assert.AreEqual(Visibility.Hidden, Q<Button>("iroca-texture-close").style.visibility.value);
            Assert.IsFalse(Q<VisualElement>("iroca-export-main").enabledSelf);
            Assert.AreEqual(Localization.ExportDisabledNoTexture, Q<Button>("iroca-export-register").tooltip);
            Assert.AreEqual(Localization.ExportDisabledNoTexture, Q<Button>("iroca-export-texture").tooltip);
        }

        // 手順の途中のゾーンを 1 つ足す(done = 色も範囲も決まっていて、案内する手順が無い)。
        private ColorZone AddZone(string name, bool done) {
            var zone = new ColorZone { name = name, sampleColor = Color.red, tolerance = EditingSession.NewZoneInitialTolerance };
            zone.EnsureId();
            _win.Session.zones.Add(zone);
            if (done) {
                Finish(zone);
            }
            return zone;
        }

        private static void Finish(ColorZone zone) {
            zone.targetColor = Color.blue;
            zone.tolerance = EditingSession.NewZoneInitialTolerance + 0.1f;
        }

        // 「次の手順」の行は、済んで文が無くなっても場所を空けたままにし(設定列とプレビューが跳ねない)、テクスチャを替えたら詰める。
        // 一度も出していなければ場所を取らない。
        [Test]
        public void NextStepRow_KeepsItsPlaceUntilTheTextureChanges() {
            var tex = _win.SourceTexture;
            var row = Q<Label>("iroca-next-step");
            var zone = AddZone("服", done: false);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.Flex, row.style.display.value, "手順の途中なのに案内が出ない");
            Assert.AreNotEqual(Visibility.Hidden, row.style.visibility.value);

            Finish(zone);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.Flex, row.style.display.value, "手順が済んだときに行ごと消えて、下の欄が跳ねる");
            Assert.AreEqual(Visibility.Hidden, row.style.visibility.value, "手順が済んだのに案内が見えている");

            // 次の手順ができたら、空けておいた場所に出る。
            AddZone("靴", done: false);
            _win.RefreshSections();
            Assert.AreEqual(Visibility.Visible, row.style.visibility.value, "空けておいた行に次の案内が出ない");

            _win.SwitchSourceTexture(null);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.None, row.style.display.value, "テクスチャを閉じたのに行の場所が残っている");

            // 案内する手順の無いまま開いたときは、場所を取らない。
            _win.SwitchSourceTexture(tex);
            _win.Session.zones.Clear();
            AddZone("服", done: true);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.None, row.style.display.value, "一度も案内を出していないのに、行の場所を取っている");
        }

        // 長いゾーン名は文の中で切り、全文はツールチップに出す。
        [Test]
        public void NextStepRow_ShortensLongZoneNames() {
            string longName = "Very_Long_Zone_Name_For_The_Jacket_Sleeve";
            AddZone(longName, done: false);
            _win.RefreshSections();
            var row = Q<Label>("iroca-next-step");
            StringAssert.DoesNotContain(longName, WrappedText.Plain(row.text), "長いゾーン名がそのまま文に入っている");
            StringAssert.Contains(IrocaWindow.ShortZoneName(longName), WrappedText.Plain(row.text));
            StringAssert.Contains(longName, row.tooltip, "切った名前の全文がツールチップに無い");

            Assert.AreEqual("ゾーン 1", IrocaWindow.ShortZoneName("ゾーン 1"), "短い名前まで切っている");
            // 絵文字(2 文字で 1 字)の途中で切らない。
            string cut = IrocaWindow.ShortZoneName("abcdefghijklmn\U0001F600\U0001F600\U0001F600");
            Assert.IsFalse(char.IsHighSurrogate(cut[cut.Length - 2]), "絵文字の途中で切っている");
        }

        // 自動調整を勧める文は、ゾーンの選び方に合わせる(新しい選び方は、色の幅でなく、クリックした所の布や部品から範囲を決める)。
        [Test]
        public void NextStepRow_AutoTuneTextFollowsTheSelectionMethod() {
            var zone = AddZone("服", done: true);
            zone.tolerance = EditingSession.NewZoneInitialTolerance;
            var saved = MaskSuggestBridge.Service;
            try {
                // 自動調整を勧めるのは AI が使えるときだけなので、偽物の AI を置く。
                MaskSuggestBridge.Service = new FakeMaskSuggestService();
                foreach (var (method, format) in new[] {
                    (SelectionMethod.Material, Localization.NextStepAutoTuneMaterialFormat),
                    (SelectionMethod.Classic, Localization.NextStepAutoTuneFormat),
                }) {
                    zone.selectionMethod = method;
                    _win.RefreshSections();
                    Assert.AreEqual(string.Format(format, zone.name), WrappedText.Plain(Q<Label>("iroca-next-step").text), method.ToString());
                }
            } finally {
                MaskSuggestBridge.Service = saved;
            }
        }

        // AI が無い間は自動調整を勧めない(押しても導入の案内になるだけで、行がいつまでも残った)。色を決める所までの案内は出す。
        [TestCase(true, TestName = "NextStepRow_WithoutAi_DoesNotSuggestAutoTune(NoSentis)")]
        [TestCase(false, TestName = "NextStepRow_WithoutAi_DoesNotSuggestAutoTune(NoModel)")]
        public void NextStepRow_WithoutAi_DoesNotSuggestAutoTune(bool noSentis) {
            var zone = AddZone("服", done: true);
            zone.tolerance = EditingSession.NewZoneInitialTolerance;
            Assert.IsTrue(_win.IsUntunedNewZone(zone), "テストの前提: 自動調整をしていないゾーン");
            var saved = MaskSuggestBridge.Service;
            try {
                MaskSuggestBridge.Service = noSentis ? null : new FakeMaskSuggestService { phase = MaskSuggestPhase.NoModel };
                _win.RefreshSections();
                // 前に案内を出していれば、文だけを隠して行の場所は空けておく。
                var row = Q<Label>("iroca-next-step");
                Assert.IsTrue(row.style.display == DisplayStyle.None || row.style.visibility == Visibility.Hidden,
                    "AI が無いのに自動調整を勧めた: " + row.text);
                AddZone("靴", done: false);
                _win.RefreshSections();
                Assert.AreEqual(string.Format(Localization.NextStepPickTargetFormat, "靴"),
                    WrappedText.Plain(Q<Label>("iroca-next-step").text), "変更先を選ぶ案内まで消えた");
            } finally {
                MaskSuggestBridge.Service = saved;
            }
        }

        // プレビューの上のドラッグとスクロールは画像の中だけを変えるので、全部の欄を写し直さない(UI の版を進めない)。
        // 押す・離す・キーは進める。設定の欄の IMGUI が見る判定(MayChangeState)は変えない。
        [Test]
        public void PreviewDragAndScroll_DoNotAdvanceTheUiVersion() {
            foreach (var t in new[] { EventType.MouseDrag, EventType.ScrollWheel, EventType.Repaint, EventType.Layout, EventType.MouseMove }) {
                Assert.IsFalse(IrocaWindow.PreviewMayChangeState(t), t.ToString());
            }
            foreach (var t in new[] { EventType.MouseDown, EventType.MouseUp, EventType.KeyDown, EventType.ContextClick }) {
                Assert.IsTrue(IrocaWindow.PreviewMayChangeState(t), t.ToString());
            }
            Assert.IsTrue(IrocaWindow.MayChangeState(EventType.MouseDrag) && IrocaWindow.MayChangeState(EventType.ScrollWheel));
        }

        // ソロの入切で書き出し欄の要素を出し入れしない(欄の高さが変わると、見比べているプレビューの倍率が変わる)。全部のゾーンを
        // 保存することは、ボタンの字とツールチップで伝える。
        [Test]
        public void Solo_IsToldOnTheButtonWithoutAddingRows() {
            var zone = AddZone("服", done: true);
            _win.RefreshSections();
            var export = Q<VisualElement>("iroca-export");
            var button = Q<Button>("iroca-export-apply");
            Assert.AreEqual(Localization.ApplyAndSave, button.text);
            var before = ShownElements(export);

            _win.SetSoloZone(zone.id);
            _win.RefreshSections();
            Assert.AreEqual(Localization.ApplyAndSaveAllZones, button.text, "ソロの間、全部のゾーンを保存することがボタンに出ない");
            StringAssert.StartsWith(Localization.ExportSoloWarning, button.tooltip);
            CollectionAssert.AreEqual(before, ShownElements(export), "ソロの入切で書き出し欄の要素が出入りする");

            _win.SetSoloZone(null);
            _win.RefreshSections();
            Assert.AreEqual(Localization.ApplyAndSave, button.text);
        }

        private static List<VisualElement> ShownElements(VisualElement root) {
            var shown = new List<VisualElement>();
            root.Query<VisualElement>().ForEach(e => {
                if (e.style.display != DisplayStyle.None) {
                    shown.Add(e);
                }
            });
            return shown;
        }

        // テクスチャが無くて押せない間は、書き出し欄のどの操作要素も同じ理由を出す(「まだ保存していないので」のような違う理由を出さない)。
        [Test]
        public void ExportControls_TellWhyTheyAreDisabledWithoutATexture() {
            _win.SwitchSourceTexture(null);
            _win.RefreshSections();
            foreach (var name in new[] { "iroca-export-register", "iroca-export-texture", "iroca-export-apply", "iroca-export-save-as-new",
                         "iroca-export-file-name", "iroca-export-inherit", "iroca-export-open-folder", "iroca-export-reveal" }) {
                Assert.AreEqual(Localization.ExportDisabledNoTexture, Q<VisualElement>(name).tooltip, $"{name}: 押せない理由が出ていない");
            }
        }

        // 「保存される名前」は、ファイル名の欄に打っている間は出し入れしない(1 文字ごとに、打っている欄ごと上下に動く)。
        [Test]
        public void SavedNameRow_DoesNotComeAndGoWhileTyping() {
            var board = Q<VisualElement>("iroca-export-board");
            var field = Q<TextField>("iroca-export-file-name");
            var row = Q<Label>("iroca-export-saved-name");
            _win._exportView.saveAsNewFile = true;
            _win._exportView.newFileName = "name";
            _win.RefreshSections();
            Assert.IsFalse(Shown(row), "打った名前のまま保存するのに、保存される名前が出ている");

            // 欄にフォーカスを置くには、パネルに付いている必要がある。
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
            _panelHost.Show();
            _panelHost.rootVisualElement.Add(board);
            field.Focus();
            Assume.That(field.focusController?.focusedElement, Is.SameAs(field), "テストの前提: ファイル名の欄にフォーカスがある");
            _win._exportView.newFileName = "";
            _win._exportView.RefreshSection();
            Assert.AreEqual(DisplayStyle.None, row.style.display.value, "打っている途中に行が出て、欄が動く");

            field.Blur();
            _win._exportView.RefreshSection();
            Assert.AreEqual(DisplayStyle.Flex, row.style.display.value, "欄を抜けても、保存される名前が出ない");
            Assert.AreEqual(row.text, row.tooltip, "省略される名前の全文がツールチップに無い");

            // 出ている行も、打っている間は消さずに文だけ替える。
            field.Focus();
            _win._exportView.newFileName = "name2";
            _win._exportView.RefreshSection();
            Assert.AreEqual(DisplayStyle.Flex, row.style.display.value, "打っている途中に行が消えて、欄が動く");
            StringAssert.Contains("name2.png", row.text);
        }

        // 狭いウィンドウ(縦並び)の英語の主ボタンは短い字にし、全文はツールチップの 1 行目に出す。
        [Test]
        public void RegisterButton_PutsTheFullLabelFirstInTheTooltipWhenShortened() {
            Localization.CurrentLanguage = LanguageMode.English;
            _win.RefreshSections();
            Button register = null;
            Q<VisualElement>("iroca-export").Query<Button>().ForEach(b => {
                if (b.text == Localization.RegisterNonDestructive || b.text == Localization.RegisterNonDestructiveShort) {
                    register = b;
                }
            });
            Assert.IsNotNull(register, "登録のボタンが無い");
            if (_win.IsSideBySideLayout) {
                Assert.AreEqual(Localization.RegisterNonDestructive, register.text);
            } else {
                Assert.AreEqual(Localization.RegisterNonDestructiveShort, register.text);
                StringAssert.StartsWith(Localization.RegisterNonDestructive + "\n", register.tooltip);
            }
        }

        // 長い名前は欄の中で切れるので、テクスチャの欄のツールチップの 1 行目にパスを出す。
        [Test]
        public void TextureField_TooltipStartsWithThePath() {
            var field = Q<ObjectField>("iroca-texture-field");
            StringAssert.StartsWith(AssetDatabase.GetAssetPath(_win.SourceTexture) + "\n", field.tooltip);
            StringAssert.EndsWith(Localization.TextureTooltip, field.tooltip);
            _win.SwitchSourceTexture(null);
            _win.RefreshSections();
            Assert.AreEqual(Localization.TextureTooltip, field.tooltip, "閉じたテクスチャのパスが残っている");
        }

        // 設定列の幅は整数で、下限と上限の間に収まり、同じ入力には同じ答えになる。
        [Test]
        public void SettingsColumnWidth_IsAnIntegerWithinTheLimits() {
            for (float w = 600f; w <= 1600f; w += 37.3f) {
                for (float preview = 0f; preview <= 1200f; preview += 111.7f) {
                    float left = IrocaWindow.SettingsColumnWidthFor(w, preview);
                    Assert.AreEqual(Mathf.Floor(left), left, $"幅 {w}・プレビュー {preview}: 整数でない");
                    Assert.GreaterOrEqual(left, IrocaUiConsts.Layout.LeftColumnMin);
                    Assert.LessOrEqual(left, IrocaUiConsts.Layout.LeftColumnMax);
                    Assert.AreEqual(left, IrocaWindow.SettingsColumnWidthFor(w, preview));
                }
            }
        }

        // 縦並びと横並びを行き来しても、設定列のスクロールの位置は元に戻る。先頭にあるときは先頭のまま。
        [Test]
        public void SettingsScroll_ReturnsAfterCrossingTheWidthBoundary() {
            float entered = IrocaWindow.ShiftedSettingsScroll(120f, 64f, entering: true);
            Assert.AreEqual(184f, entered);
            Assert.AreEqual(120f, IrocaWindow.ShiftedSettingsScroll(entered, 64f, entering: false));
            Assert.AreEqual(0f, IrocaWindow.ShiftedSettingsScroll(0f, 64f, entering: true));
            Assert.AreEqual(0f, IrocaWindow.ShiftedSettingsScroll(30f, 64f, entering: false), "先頭より上へ行く");
        }

        // 同じ名前のマテリアルが並んでも、選択肢の文字列は重ならない(重なると 2 つ目を選べない)。
        [Test]
        public void MaterialChoices_AreUnique() {
            var labels = new List<string>();
            foreach (var name in new[] { "Body", "Body", string.Format(Localization.MaterialColorChoiceSameNameFormat, "Body", 2), "Body" }) {
                labels.Add(IrocaWindow.UniqueChoice(labels, name));
            }
            CollectionAssert.AllItemsAreUnique(labels);
            Assert.AreEqual("Body", labels[0]);
        }

        // IMGUI の描画の外(UI Toolkit の欄へ写すとき。EditorApplication.update から)でも、テクスチャを使うマテリアルの色の設定を
        // 読み直して、案内が出る。読み直しが「IMGUI の Layout のときだけ」のままだと、描画の外では Event.current が無く、
        // 案内が出なくなる(段 2 で案内を UI Toolkit へ移したときに、ここで落ちた)。
        [Test]
        public void MaterialColorNoticeAppearsWhenRefreshedOutsideGui() {
            var tex = _win.SourceTexture;
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex, color = new Color(0.5f, 0.6f, 0.7f) };
            var go = new GameObject("iroca_shell_material_color_test");
            try {
                go.transform.position = new Vector3(1000f, 1000f, 1000f);
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                // 開き直して、マテリアルを探し直させる(同じテクスチャのままでは、見つからなかった探し直しを繰り返さない)。
                _win.SwitchSourceTexture(null);
                _win.RefreshSections();
                Assert.IsFalse(Shown(Q<VisualElement>("iroca-notice-material-color")), "テクスチャが無いのに、マテリアルの色の案内が出ている");
                _win.SwitchSourceTexture(tex);
                _win.RefreshSections();
                Assert.IsTrue(Shown(Q<VisualElement>("iroca-notice-material-color")),
                    "メインカラーが白でないマテリアルがテクスチャを使っているのに、マテリアルの色の案内が出ない");
            } finally {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
            }
        }
    }
}
