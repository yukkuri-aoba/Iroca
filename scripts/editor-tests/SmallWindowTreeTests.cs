// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// マスク編集のウィンドウと 2 つのインスペクターの木(UI Toolkit。docs/ui-toolkit-migration.md の段 3)を組み、状態が要素へ写ること。
    /// ウィンドウは表示せず、CreateGUI・CreateInspectorGUI を直に呼んで木だけを作る。写すのも、書き込みの入口を呼ぶのも IMGUI の描画の外
    /// (Event.current の無い所)で、実際のウィンドウでエディタの更新・要素のコールバックから呼ばれるのと同じ。描画の中だけで意味のある状態に
    /// 頼った作りが残っていると、ここで例外になるか、写した値が変わらない(段 2 で見つけた罠)。
    /// 木はパネルに付いていないので、要素の変更のコールバックは走らない。コールバックが呼ぶ書き込みの入口を直に呼ぶ。
    /// </summary>
    public class SmallWindowTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        private readonly List<Object> _created = new List<Object>();

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
        }

        [TearDown]
        public void TearDown() {
            foreach (var o in _created) {
                if (o == null) {
                    continue;
                }
                if (o is GameObject go) {
                    foreach (var c in go.GetComponents<Component>()) {
                        Undo.ClearUndo(c);
                    }
                }
                Undo.ClearUndo(o);
                Object.DestroyImmediate(o);
            }
            _created.Clear();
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

        private T Track<T>(T o) where T : Object {
            _created.Add(o);
            return o;
        }

        private static T Q<T>(VisualElement root, string name) where T : VisualElement {
            var e = root.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        private static bool Shown(VisualElement e) => e.style.display != DisplayStyle.None;

        // ───── マスク編集のウィンドウ ─────

        private MaskBrushWindow OpenBrushWindow(IrocaWindow host) {
            var brush = Track(ScriptableObject.CreateInstance<MaskBrushWindow>());
            typeof(MaskBrushWindow).GetField("_host", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(brush, host);
            typeof(MaskBrushWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(brush, null);
            return brush;
        }

        [Test]
        public void BrushPalette_CopiesStateAndWritesThroughMaskPaintView() {
            var brush = OpenBrushWindow(_win);
            var root = brush.rootVisualElement;
            var mv = _win._maskView;
            mv.activeMaskTarget = -1;
            mv.editIncludeLayer = false;
            mv.maskPaintActive = false;
            brush.RefreshPalette();

            Assert.IsFalse(Shown(Q<VisualElement>(root, "iroca-brush-missing-host")), "本体があるのに、本体が無いときの案内が出ている");
            Assert.IsTrue(Shown(Q<VisualElement>(root, "iroca-brush-scroll")));
            var target = Q<PopupField<int>>(root, "iroca-brush-target");
            Assert.AreEqual(-1, target.value, "編集対象(共通)が写っていない");
            // 共通マスクには「含める」が無いので、理由と使い方をツールチップに出して止める。
            var include = Q<Button>(root, "iroca-brush-include");
            Assert.IsFalse(include.enabledSelf, "共通マスクなのに「含める」が押せる");
            Assert.AreEqual(Localization.IncludeLayerDisabledCommon, include.tooltip);
            Assert.IsTrue(Q<Button>(root, "iroca-brush-exclude").ClassListContains("iroca-brush__pair-button--exclude"));
            Assert.IsFalse(Q<Button>(root, "iroca-brush-paint").ClassListContains("iroca-brush__pair-button--exclude"),
                "ブラシが切れているのに、塗るが武装の色");

            // 無効のゾーンを足して、それを編集対象にする(要素のコールバックが呼ぶ入口)。
            int index = _win.Editing.AddZone();
            var zone = _win.Session.zones[index];
            zone.name = "brush_test_zone";
            zone.enabled = false;
            mv.SelectMaskTarget(index);
            brush.RefreshPalette();
            Assert.AreEqual(index, target.value, "選んだ編集対象が写っていない");
            Assert.AreEqual(index + 2, target.choices.Count, "選択肢が共通＋ゾーンの数になっていない");
            Assert.IsTrue(Shown(Q<HelpBox>(root, "iroca-brush-zone-disabled")), "無効のゾーンへ塗るときの注意が出ない");
            Assert.IsTrue(include.enabledSelf, "ゾーンを選んだのに「含める」が押せない");
            Assert.AreEqual(Localization.IncludeLayerTooltip, include.tooltip);

            mv.SelectIncludeLayer(true);
            // 武装は ActivateBrush で(ToggleBrushTool の武装は、表示していない本体だと別ウィンドウのプレビューを開く)。
            mv.ActivateBrush(erase: false);
            mv.SetBrushSize(20);
            brush.RefreshPalette();
            Assert.IsTrue(mv.maskPaintActive && !mv.brushEraseMode, "塗るを押してもブラシが武装しない");
            Assert.IsTrue(include.ClassListContains("iroca-brush__pair-button--include"));
            Assert.IsTrue(Q<Button>(root, "iroca-brush-paint").ClassListContains("iroca-brush__pair-button--include"),
                "含めるを塗っているのに、塗るが含めるの色でない");
            Assert.AreEqual(20, Q<SliderInt>(root, "iroca-brush-size").value, "ブラシの大きさが写っていない");
            StringAssert.Contains("brush_test_zone", Q<Button>(root, "iroca-brush-clear").text, "クリアの文言に対象のゾーンが無い");

            mv.ActivateBrush(erase: true);
            brush.RefreshPalette();
            Assert.IsTrue(Q<Button>(root, "iroca-brush-erase").ClassListContains("iroca-button--on"));
            // 武装中の消すのボタンをもう一度押すと、ブラシが切れる。
            mv.ToggleBrushTool(erase: true);
            Assert.IsFalse(mv.maskPaintActive);

            // 塗った所が無い間はクリアを押せず、理由が出る。塗ると押せる。
            var clear = Q<Button>(root, "iroca-brush-clear");
            Assert.IsFalse(clear.enabledSelf, "塗った所が無いのにクリアが押せる");
            StringAssert.EndsWith("\n" + Localization.ClearMaskDisabledEmpty, clear.tooltip);
            mv.EnsureMasks();
            _win.Editing.Masks.WritableLayer(true, zone.id).Set(1, true);
            brush.RefreshPalette();
            Assert.IsTrue(clear.enabledSelf, "塗ったのにクリアが押せない");
            StringAssert.EndsWith("\n" + Localization.ClearMaskTooltip, clear.tooltip);

            // クリアは Undo 1 回分で、描画の外から呼んでも例外にならない。
            Assert.DoesNotThrow(() => mv.ClearActiveMaskWithUndo());
            Assert.IsFalse(mv.ActiveMaskHasPixels, "クリアしたのに残っている");
            brush.RefreshPalette();
            Assert.IsFalse(clear.enabledSelf, "消した後もクリアが押せる");

            // AI 提案の欄は、Sentis が載っているときだけ出る。
            var ai = Q<VisualElement>(root, "iroca-brush-ai");
            Assert.AreEqual(mv.SuggestControllerIfCreated != null && MaskSuggestBridge.Service != null, Shown(ai));
        }

        // 右クリックの AI 提案の注意書きは結果のたびに出入りするので、操作のボタンより下にまとまっていて、出入りしてもボタンを動かさない。
        // 処理中の案内も、中身の並びに入らず下端に重なる。
        [Test]
        public void BrushPalette_NotesThatComeAndGoStayBelowTheButtons() {
            var root = OpenBrushWindow(_win).rootVisualElement;
            var content = Q<VisualElement>(root, "iroca-brush-content");
            var notes = Q<VisualElement>(root, "iroca-brush-ai-notes");
            foreach (string name in new[] { "iroca-brush-ai-no-zone", "iroca-brush-ai-flood", "iroca-brush-ai-empty-proposal",
                         "iroca-brush-ai-empty-restart", "iroca-brush-ai-commit" }) {
                Assert.AreSame(notes, Q<VisualElement>(root, name).parent, $"{name} が、いちばん下の入れ物に無い");
            }
            Assert.AreEqual(content.childCount - 1, content.IndexOf(notes), "注意書きがいちばん下に無い");
            Assert.Less(content.IndexOf(Q<Button>(root, "iroca-brush-clear")), content.IndexOf(notes));
            // AI が無いときは、前の結果の注意書きごと隠れる。
            Assert.AreEqual(Shown(Q<VisualElement>(root, "iroca-brush-ai")), Shown(notes));

            var job = Q<VisualElement>(root, "iroca-brush-job");
            Assert.IsFalse(content.Contains(job), "処理中の案内が中身の並びに入っている");
            Assert.IsTrue(job.ClassListContains("iroca-brush__job"), "処理中の案内が下端に重ねる見た目になっていない");
        }

        // クリアのボタンは長い名前を省略するので、種類を先に書き、全文をツールチップの 1 行目に出す。
        [Test]
        public void BrushPalette_ClearButtonKeepsKindFirstAndFullTextInTooltip() {
            var brush = OpenBrushWindow(_win);
            var clear = Q<Button>(brush.rootVisualElement, "iroca-brush-clear");
            var mv = _win._maskView;
            mv.SelectMaskTarget(-1);
            brush.RefreshPalette();
            StringAssert.Contains(Localization.MaskTargetCommonShort, clear.text);
            StringAssert.StartsWith(string.Format(Localization.ClearMaskTargetFormat, Localization.MaskTargetCommon, Localization.Exclude) + "\n",
                clear.tooltip);

            int index = _win.Editing.AddZone();
            string name = new string('W', 80);
            _win.Session.zones[index].name = name;
            mv.SelectMaskTarget(index);
            mv.SelectIncludeLayer(true);
            brush.RefreshPalette();
            int kind = clear.text.IndexOf(Localization.Include, System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(kind, 0, "どちらの種類を消すかが無い");
            Assert.Less(kind, clear.text.IndexOf(name, System.StringComparison.Ordinal), "省略で先に欠ける所に種類がある");
            StringAssert.StartsWith(clear.text + "\n", clear.tooltip, "全文がツールチップの 1 行目に無い");
            Assert.IsFalse(clear.displayTooltipWhenElided, "省略したときに Unity がツールチップを差し替え、操作の説明が消える");
        }

        // 一覧の項目は、名前の「/」でサブメニューに割れず、同じ名前でも見分けられる。
        [Test]
        public void ZoneMenuItems_AreNumberedAndHaveNoSeparator() {
            Assert.AreEqual("1. 袖／裾", MenuText.ZoneItem(0, "袖/裾"));
            Assert.AreNotEqual(MenuText.ZoneItem(0, "同じ"), MenuText.ZoneItem(1, "同じ"));
        }

        // 言語を替えると、開いたままのマスク編集ウィンドウのタブの名前も替わる(替わらないときは作り直さない)。
        [Test]
        public void BrushWindow_TitleFollowsLanguage() {
            var before = Localization.CurrentLanguage;
            try {
                Localization.CurrentLanguage = LanguageMode.Japanese;
                var brush = OpenBrushWindow(_win);
                brush.RefreshPalette();
                Assert.AreEqual(Localization.MaskEditWindowTitle, brush.titleContent.text);
                Localization.CurrentLanguage = LanguageMode.English;
                brush.RefreshPalette();
                Assert.AreEqual(Localization.MaskEditWindowTitle, brush.titleContent.text, "タブの名前が前の言語のまま");
            } finally {
                Localization.CurrentLanguage = before;
            }
        }

        // インスペクターの影の色の行は、チェックの中の要素に省略のクラスを付ける。Unity の中の作りが変わって見つからなくなったら知らせる。
        [Test]
        public void ToggleParts_UsedForEllipsisExist() {
            var toggle = new Toggle { text = "material" };
            Assert.IsNotNull(toggle.Q(className: Toggle.inputUssClassName));
            Assert.IsNotNull(toggle.Q(className: Toggle.checkmarkUssClassName));
            Assert.IsNotNull(toggle.Q<Label>(className: Toggle.textUssClassName));
        }

        // 前の版で作ったレシピの案内に、差し込んだ範囲との間の余計な空白が無い(「より前 の版」にならない)。
        [Test]
        public void OutdatedRecipeText_HasNoStraySpaceInJapanese() {
            var before = Localization.CurrentLanguage;
            try {
                Localization.CurrentLanguage = LanguageMode.Japanese;
                string range = RecipeOutputVersion.ReleasesOf(0);
                foreach (string text in new[] {
                             string.Format(Localization.RecipeOutdatedFormat, range),
                             string.Format(Localization.RecipeOutdatedNoticeFormat, range),
                             string.Format(Localization.OutdatedUploadFormat, 1, range, "") }) {
                    StringAssert.Contains(range + "の版で", text);
                }
            } finally {
                Localization.CurrentLanguage = before;
            }
        }

        [Test]
        public void BrushPalette_ShowsMissingHostAndNoTexture() {
            var brush = OpenBrushWindow(null);
            var root = brush.rootVisualElement;
            brush.RefreshPalette();
            Assert.IsTrue(Shown(Q<VisualElement>(root, "iroca-brush-missing-host")), "本体が無いのに案内が出ない");
            Assert.IsFalse(Shown(Q<VisualElement>(root, "iroca-brush-scroll")));
            Assert.AreEqual(Localization.OpenIrocaWindowTooltip, Q<Button>(root, "iroca-brush-open-iroca").tooltip);

            var withHost = OpenBrushWindow(_win);
            _win.SwitchSourceTexture(null);
            withHost.RefreshPalette();
            Assert.IsTrue(Shown(Q<HelpBox>(withHost.rootVisualElement, "iroca-brush-no-texture")), "テクスチャが無いのに案内が出ない");
            Assert.IsFalse(Shown(Q<VisualElement>(withHost.rootVisualElement, "iroca-brush-scroll")));
        }

        // ───── インスペクター ─────

        private (IrocaRecipe readable, IrocaRecipe noSource, Texture2D tex) Recipes() {
            var tex = _win.SourceTexture;
            var zone = new ColorZone {
                sampleColor = new Color(200 / 255f, 50 / 255f, 50 / 255f),
                sampleColorSet = true,
                targetColor = new Color(0.1f, 0.6f, 0.2f),
                tolerance = 0.2f,
            };
            zone.EnsureId();
            var state = new IrocaSessionState();
            state.zones.Add(zone);
            var readable = RecipeStore.Create(tex, state, _assets.Folder);
            var noSource = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            noSource.name = "no_source";
            return (readable, noSource, tex);
        }

        private GameObject RecolorObject(Texture2D tex, params IrocaRecipe[] recipes) {
            var go = Track(new GameObject("iroca_small_window_recolor"));
            go.transform.position = new Vector3(1000f, 1000f, 1000f);
            var child = new GameObject("mesh");
            child.transform.SetParent(go.transform, false);
            child.AddComponent<MeshRenderer>().sharedMaterial = Track(new Material(Shader.Find("Standard")) { mainTexture = tex });
            var c = go.AddComponent<IrocaRecolor>();
            c.recipes.Clear();
            c.recipes.AddRange(recipes);
            return go;
        }

        [Test]
        public void RecolorInspector_CopiesScopeAndReasons() {
            var (readable, noSource, tex) = Recipes();
            var go = RecolorObject(tex, readable, noSource, null);
            var editor = (IrocaRecolorEditor)Track(Editor.CreateEditor(go.GetComponent<IrocaRecolor>()));
            var root = editor.CreateInspectorGUI();
            editor.Refresh();

            Assert.IsNotNull(root.Q("iroca-recolor-recipes"), "レシピの欄が組まれていない");
            var first = Q<VisualElement>(root, "iroca-recolor-recipe-0");
            var scope = Q<Label>(first, "iroca-recolor-recipe-scope");
            Assert.IsTrue(Shown(scope), "読めるレシピなのに範囲の数が出ない");
            Assert.AreEqual(string.Format(Localization.RecolorScopeFormat, 1, 1), scope.text, "範囲(子のマテリアル)が数えられていない");
            Assert.AreEqual(readable.name, Q<Label>(first, "iroca-recolor-recipe-name").tooltip, "省略された名前の全文が出ない");
            Assert.IsTrue(Q<Button>(first, "iroca-recolor-recipe-open").enabledSelf);

            var second = Q<VisualElement>(root, "iroca-recolor-recipe-1");
            var status = Q<HelpBox>(second, "iroca-recolor-recipe-status");
            Assert.IsTrue(Shown(status));
            Assert.AreEqual(WrappedText.Of(Localization.RecolorNoSource), status.text, "元テクスチャが無いことを知らせない");
            var open = Q<Button>(second, "iroca-recolor-recipe-open");
            Assert.IsFalse(open.enabledSelf, "元テクスチャが無いのに「いろかで開く」が押せる");
            Assert.AreEqual(Localization.OpenInIrocaDisabledNoSource, open.tooltip);
            Assert.IsTrue(Shown(Q<HelpBox>(root, "iroca-recolor-empty-entry")), "空の欄を知らせない");
            Assert.IsFalse(Shown(Q<HelpBox>(root, "iroca-recolor-merge-notice")), "1 つしか付いていないのに、まとめる導線が出ている");

            // レシピを外すと、欄が隠れ、レシピが無いことを知らせる。
            go.GetComponent<IrocaRecolor>().recipes.Clear();
            editor.Refresh();
            Assert.IsTrue(Shown(Q<HelpBox>(root, "iroca-recolor-no-recipe")));
            Assert.IsFalse(Shown(first), "外したレシピの欄が残っている");
        }

        // 旧版で同じオブジェクトに複数付いていたら、1 つにまとめる導線を出す。まとめると表示中の部品が消えることがあり、
        // その後に写しても例外にならない(以前の IMGUI は GUIUtility.ExitGUI でその回の描画を打ち切っていた)。
        [Test]
        public void RecolorInspector_MergeRemovesShownComponentWithoutThrowing() {
            var (readable, noSource, tex) = Recipes();
            var go = RecolorObject(tex, readable);
            var second = go.AddComponent<IrocaRecolor>();
            second.recipes.Clear();
            second.recipes.Add(noSource);
            var editor = (IrocaRecolorEditor)Track(Editor.CreateEditor(second));
            var root = editor.CreateInspectorGUI();
            editor.Refresh();
            Assert.IsTrue(Shown(Q<HelpBox>(root, "iroca-recolor-merge-notice")), "2 つ付いているのに、まとめる導線が出ない");
            Assert.IsTrue(Shown(Q<Button>(root, "iroca-recolor-merge")));

            typeof(IrocaRecolorEditor).GetMethod("OnMergeClicked", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editor, null);
            Assert.AreEqual(1, go.GetComponents<IrocaRecolor>().Length, "まとめても部品が 1 つにならない");
            Assert.IsTrue(second == null, "表示していた 2 つ目が残っている(この試しの前提)");
            Assert.DoesNotThrow(() => editor.Refresh());
        }

        [Test]
        public void RecipeInspector_CopiesSummaryAndDisablesOpenWithoutSource() {
            var (readable, noSource, _) = Recipes();
            var editor = (IrocaRecipeEditor)Track(Editor.CreateEditor(readable));
            var root = editor.CreateInspectorGUI();
            editor.Refresh();
            var zones = Q<Label>(root, "iroca-recipe-zones");
            Assert.IsTrue(Shown(zones));
            Assert.AreEqual(string.Format(Localization.RecipeInspectorZonesFormat, 1, 1), zones.text, "ゾーンの数が写っていない");
            Assert.IsFalse(Shown(Q<HelpBox>(root, "iroca-recipe-no-source")));
            Assert.IsFalse(Shown(Q<VisualElement>(root, "iroca-recipe-outdated")), "今の版で作ったレシピに、前の版の案内が出ている");
            Assert.IsTrue(Q<Button>(root, "iroca-recipe-open").enabledSelf);

            var emptyEditor = (IrocaRecipeEditor)Track(Editor.CreateEditor(noSource));
            var emptyRoot = emptyEditor.CreateInspectorGUI();
            emptyEditor.Refresh();
            Assert.IsTrue(Shown(Q<HelpBox>(emptyRoot, "iroca-recipe-no-source")), "元テクスチャが無いことを知らせない");
            Assert.IsTrue(Shown(Q<HelpBox>(emptyRoot, "iroca-recipe-unreadable")), "中身の無いレシピを読めると扱っている");
            Assert.IsTrue(Shown(Q<VisualElement>(emptyRoot, "iroca-recipe-outdated")), "印の無いレシピに、前の版の案内が出ない");
            var open = Q<Button>(emptyRoot, "iroca-recipe-open");
            Assert.IsFalse(open.enabledSelf);
            Assert.AreEqual(Localization.OpenInIrocaDisabledNoSource, open.tooltip);
        }
    }
}
