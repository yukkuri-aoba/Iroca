// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 「Iroca Recolor」のインスペクタ(UI Toolkit。docs/ui-toolkit-migration.md の段 3)。レシピ(テクスチャごとに 1 つ)の一覧と、
    /// レシピごとに何が起きるか(範囲内の対象マテリアル数)・色替えされない理由(元テクスチャ無し・同じテクスチャの重複・範囲に無い・
    /// ゾーンがすべて無効・NDMF 無し)をビルド前に見せる。レシピが無い・ゾーンがすべて無効は、色替えを外している
    /// 状態なのでビルドでは報告せず、ここだけで知らせる。旧版で同じオブジェクトに複数付いていれば 1 つに
    /// まとめる導線を出す。
    ///
    /// レシピの一覧の欄は、Unity の標準どおり SerializedObject に結び付けた PropertyField(インスペクタが木を結び付ける)。
    /// Undo・プレハブの上書きの表示は Unity に任せる(以前の IMGUI の PropertyField と同じ書き込みの入口。ウィンドウの欄が Bind を使わない
    /// 理由は、状態がウィンドウと EditingSession にあり書き込みの入口が別にあることで、ここには当たらない)。複数選択には以前どおり対応しない。
    /// 影の色を合わせるチェックは、以前どおり Undo.RecordObject を通して書く(一覧のままは見せない欄なので)。
    /// ほかの表示は <see cref="Refresh"/> で写す(一定の間隔と、欄を変えたとき。前と同じなら触らない)。
    /// </summary>
    [CustomEditor(typeof(IrocaRecolor))]
    internal sealed class IrocaRecolorEditor : Editor {
        // 表示を写す間隔(ミリ秒)。シーンの Renderer・マテリアル・レシピの中身・言語の切り替えは、知らせが無いので間隔で見る。
        private const long RefreshIntervalMs = 250;

        // レシピの JSON の読み直しはレシピごとに覚える(並べ替えても取り違えないよう、レシピで引く)。
        private readonly Dictionary<IrocaRecipe, RecipeSummaryCache> _summaries =
            new Dictionary<IrocaRecipe, RecipeSummaryCache>();

        // 範囲(子の全 Renderer の素材)を数えた結果のキャッシュ(元テクスチャごと)。写すたびに子の全 Renderer を走査しないよう覚え、
        // 数え直すのは、シーンの Renderer の顔ぶれが変わったか(SceneRendererChanges)、前に数えてから ScopeRefreshSeconds
        // 経ったとき(素材の中身が変わっても版の番号は進まないので、その分だけ遅れて見える)。
        private readonly Dictionary<Texture2D, ScopeInfo> _scopes = new Dictionary<Texture2D, ScopeInfo>();
        private int _scopesVersion = -1;
        private double _scopesAt;
        private const double ScopeRefreshSeconds = 0.5;

        // internal は RecipeRegistrationTests が、範囲の数え方(CountScope)を画面を出さずに見るため。
        internal sealed class ScopeInfo {
            public int materials;
            public int renderers;
            public readonly List<KeyValuePair<string, int>> inner = new List<KeyValuePair<string, int>>();
            public readonly List<Material> shadowMaterials = new List<Material>();
            // 子の全 Renderer(影の色を合わせるとき、マテリアルが映す所を求める。ShadowArea)。
            public readonly List<Renderer> scopeRenderers = new List<Renderer>();
            // どのゾーンがどこを塗るか(ビルドかシーンのプレビューが記録したもの。無ければ null)。数えた後、最初に影の欄を
            // 写すときに 1 回だけ読む。
            public ZoneShareGrid shares;
            public bool sharesRead;
        }

        // 要素(CreateInspectorGUI で組む)。
        private VisualElement _root;
        private HelpBox _help, _ndmf, _outsideAvatar, _mergeNotice, _noRecipe, _lostEntry, _emptyEntry;
        private Button _merge;
        private PropertyField _recipesField;
        private VisualElement _recipeList;
        private readonly List<RecipeBlock> _blocks = new List<RecipeBlock>();

        private void ForgetStaleScopes() {
            double now = EditorApplication.timeSinceStartup;
            if (_scopesVersion != SceneRendererChanges.Version || now - _scopesAt >= ScopeRefreshSeconds) {
                _scopes.Clear();
                _scopesVersion = SceneRendererChanges.Version;
                _scopesAt = now;
            }
        }

        private ScopeInfo Scope(IrocaRecolor component, Texture2D source) {
            if (!_scopes.TryGetValue(source, out var info)) {
                _scopes[source] = info = CountScope(component, source);
            }
            return info;
        }

        public override VisualElement CreateInspectorGUI() {
            _root = new VisualElement { name = "iroca-recolor-inspector" };
            IrocaStyles.AddWindowSheet(_root);
            _root.AddToClassList("iroca-inspector");

            _help = new HelpBox("", HelpBoxMessageType.None) { name = "iroca-recolor-help" };
            _root.Add(_help);
            _ndmf = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-recolor-ndmf" };
            _root.Add(_ndmf);
            _outsideAvatar = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-recolor-outside-avatar" };
            _root.Add(_outsideAvatar);
            // 旧版(1 コンポーネント = 1 レシピ)で同じオブジェクトに複数付いているとき、1 つにまとめる導線。
            _mergeNotice = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-recolor-merge-notice" };
            _root.Add(_mergeNotice);
            _merge = new Button(OnMergeClicked) { name = "iroca-recolor-merge" };
            _root.Add(_merge);

            _recipesField = new PropertyField(serializedObject.FindProperty(nameof(IrocaRecolor.recipes)),
                Localization.RecipeField) { name = "iroca-recolor-recipes" };
            _root.Add(_recipesField);

            _noRecipe = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-recolor-no-recipe" };
            _root.Add(_noRecipe);
            _recipeList = new VisualElement { name = "iroca-recolor-recipe-list" };
            _root.Add(_recipeList);
            // 消えたレシピ(Missing)の欄はビルドを止める(LostRecipe)ので、利用者が外した空の欄とは別の文で知らせる。
            _lostEntry = new HelpBox("", HelpBoxMessageType.Error) { name = "iroca-recolor-lost-entry" };
            _root.Add(_lostEntry);
            _emptyEntry = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-recolor-empty-entry" };
            _root.Add(_emptyEntry);

            // レシピの欄を変えたら、すぐ写す(ほかは一定の間隔で)。
            _root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            _root.schedule.Execute(Refresh).Every(RefreshIntervalMs);
            Refresh();
            return _root;
        }

        private void OnMergeClicked() {
            var component = target as IrocaRecolor;
            if (component == null) {
                return;
            }
            // 表示中のコンポーネントが消えることがある。インスペクタは Unity が組み直し、消えた後の写しは何もしない(Refresh の先頭)。
            // 以前の IMGUI は、ここでこの回の描画を打ち切っていた(GUIUtility.ExitGUI)。
            RecipeRegistration.MergeComponents(component.gameObject);
            Refresh();
        }

        /// <summary>状態を要素へ写す。internal はテスト(SmallWindowTreeTests)が呼ぶため。</summary>
        internal void Refresh() {
            // インスペクタを閉じた後(この Editor が破棄された後)に、間隔の写しが 1 回残っていることがある。
            if (this == null) {
                return;
            }
            var component = target as IrocaRecolor;
            if (component == null || _root == null) {
                return;
            }
            ForgetStaleScopes();
            InspectorUi.ShowHelp(_help, true, Localization.RecolorInspectorHelp);
#if !IROCA_NDMF_PRESENT
            InspectorUi.ShowHelp(_ndmf, true, Localization.NdmfUnavailable(NdmfSupport.State));
#else
            NoticeView.SetDisplay(_ndmf, false);
#endif
            // ビルドはアバターの中の部品だけを処理し、シーンのプレビューもそれに合わせて映さない。プレハブの編集画面
            // (衣装のプレハブなど。あとでアバターの下に置く)とプロジェクトのアセットでは言わない。
            bool outside = RecipeRegistration.IsSceneObject(component.gameObject)
                && UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(component.gameObject) == null
                && !RecipeRegistration.IsInsideAvatar(component.transform);
            InspectorUi.ShowHelp(_outsideAvatar, outside, Localization.RecolorOutsideAvatar);

            int count = component.GetComponents<IrocaRecolor>().Length;
            bool merge = count >= 2;
            InspectorUi.ShowHelp(_mergeNotice, merge, merge ? string.Format(Localization.RecolorMergeFormat, count) : null);
            NoticeView.SetDisplay(_merge, merge);
            if (merge) {
                InspectorUi.SetText(_merge, Localization.RecolorMergeButton);
                InspectorUi.SetTooltip(_merge, Localization.RecolorMergeButtonTooltip);
            }

            InspectorUi.SetPropertyLabel(_recipesField, serializedObject, Localization.RecipeField, Localization.RecipeFieldTooltip);

            var recipes = component.recipes;
            bool none = recipes == null || recipes.Count == 0;
            InspectorUi.ShowHelp(_noRecipe, none, Localization.RecolorNoRecipe);
            var seen = new HashSet<Texture2D>();
            bool anyNull = false;
            int shown = 0;
            if (!none) {
                foreach (var recipe in recipes) {
                    if (recipe == null) {
                        anyNull = true;
                        continue;
                    }
                    if (_blocks.Count <= shown) {
                        var block = new RecipeBlock(this, _blocks.Count);
                        _blocks.Add(block);
                        _recipeList.Add(block);
                    }
                    _blocks[shown].Refresh(component, recipe, seen);
                    shown++;
                }
            }
            for (int i = 0; i < _blocks.Count; i++) {
                NoticeView.SetDisplay(_blocks[i], i < shown);
            }
            bool empty = false, lost = false;
            if (anyNull) {
                (empty, lost) = NullSlots(component);
            }
            InspectorUi.ShowHelp(_lostEntry, lost, Localization.RecolorLostEntry);
            InspectorUi.ShowHelp(_emptyEntry, empty, Localization.RecolorEmptyEntry);
        }

        /// <summary>
        /// レシピの欄のうち、空の欄(参照が無い。利用者が外した)と、消えたレシピ(Missing。参照はあるのにアセットが無い)の欄が
        /// あるか。C# からはどちらも null に見えるので、保存された参照で分ける(NonDestructiveApplier.IsLostReference と同じ判定)。
        /// </summary>
        internal static (bool empty, bool lost) NullSlots(IrocaRecolor component) {
            bool empty = false, lost = false;
            if (component == null) {
                return (empty, lost);
            }
            using (var so = new SerializedObject(component)) {
                var list = so.FindProperty(nameof(IrocaRecolor.recipes));
                for (int i = 0; list != null && i < list.arraySize; i++) {
                    var element = list.GetArrayElementAtIndex(i);
                    if (element.objectReferenceValue != null) {
                        continue;
                    }
                    if (element.objectReferenceInstanceIDValue != 0) {
                        lost = true;
                    } else {
                        empty = true;
                    }
                }
            }
            return (empty, lost);
        }

        private RecipeSummaryCache Summary(IrocaRecipe recipe) {
            if (!_summaries.TryGetValue(recipe, out var cache)) {
                _summaries[recipe] = cache = new RecipeSummaryCache();
            }
            return cache;
        }

        /// <summary>
        /// レシピ 1 つ分の欄(名前・前のバージョンの案内・色替えされない理由か範囲の数・影の色を合わせる・「いろかで開く」)。
        /// 一覧の並びの何番目かで使い回す(写すたびに作り直さない)。
        /// </summary>
        private sealed class RecipeBlock : VisualElement {
            private readonly IrocaRecolorEditor _editor;
            private readonly Label _name;
            private readonly NoticeView _outdated;
            private readonly HelpBox _status;
            private readonly Label _scope;
            private readonly VisualElement _inner;
            private readonly VisualElement _shadow;
            private readonly Label _shadowHeader;
            private readonly VisualElement _shadowRows;
            private readonly Button _open;
            private readonly List<ShadowRow> _rows = new List<ShadowRow>();
            private IrocaRecipe _recipe;

            public RecipeBlock(IrocaRecolorEditor editor, int index) {
                _editor = editor;
                name = "iroca-recolor-recipe-" + index;
                AddToClassList("iroca-inspector__recipe");
                _name = new Label { name = "iroca-recolor-recipe-name" };
                _name.AddBoldClass("iroca-inspector__recipe-name");
                Add(_name);
                _outdated = RecipeOutputNotice.Build("iroca-recolor-recipe-outdated", () => _recipe, editor.Refresh);
                Add(_outdated);
                _status = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-recolor-recipe-status" };
                Add(_status);
                _scope = new Label { name = "iroca-recolor-recipe-scope" };
                _scope.AddToClassList("iroca-inspector__caption");
                _scope.AddToClassList("iroca-inspector__caption--wrap");
                Add(_scope);
                _inner = new VisualElement { name = "iroca-recolor-recipe-inner" };
                Add(_inner);
                // 範囲で元テクスチャをメインに使う、影のあるマテリアルごとの「影の色を合わせる」。
                _shadow = new VisualElement { name = "iroca-recolor-recipe-shadow" };
                _shadowHeader = new Label();
                _shadowHeader.AddToClassList("iroca-inspector__caption");
                _shadowHeader.AddToClassList("iroca-inspector__caption--wrap");
                _shadowHeader.AddBoldClass("iroca-inspector__caption--bold");
                _shadow.Add(_shadowHeader);
                _shadowRows = new VisualElement();
                _shadow.Add(_shadowRows);
                Add(_shadow);
                _open = new Button(() => {
                    if (_recipe != null) {
                        IrocaWindow.OpenRecipe(_recipe);
                    }
                }) { name = "iroca-recolor-recipe-open" };
                Add(_open);
            }

            public void Refresh(IrocaRecolor component, IrocaRecipe recipe, HashSet<Texture2D> seen) {
                _recipe = recipe;
                // 長い名前は「…」に省略する(USS)ので、全文をツールチップに出す。
                InspectorUi.SetText(_name, recipe.name);
                InspectorUi.SetTooltip(_name, recipe.name);
                RecipeOutputNotice.Refresh(_outdated, recipe);

                var source = recipe.sourceTexture;
                string status = null;
                var statusType = HelpBoxMessageType.Warning;
                ScopeInfo scope = null;
                if (source == null) {
                    status = Localization.RecolorNoSource;
                } else if (!seen.Add(source)) {
                    // 同じテクスチャは先のレシピしか使われない(ビルドと同じ)。
                    status = string.Format(Localization.RecolorDuplicateSourceFormat, source.name);
                } else if (!_editor.Summary(recipe).Readable(recipe)) {
                    status = Localization.RecolorUnreadable;
                } else if (RecolorInput.CountEnabled(_editor.Summary(recipe).Zones(recipe)) == 0) {
                    // 色替えを外している状態(ビルドでは NDMF Console に出さないので、ここで知らせる)。
                    status = Localization.RecolorNoEnabledZones;
                    statusType = HelpBoxMessageType.Info;
                } else {
                    scope = _editor.Scope(component, source);
                    if (scope.materials == 0 && scope.inner.Count == 0) {
                        status = string.Format(Localization.RecolorNotUsedFormat, source.name);
                    }
                }
                InspectorUi.ShowHelp(_status, status != null, status);
                if (status != null && _status.messageType != statusType) {
                    _status.messageType = statusType;
                }
                bool counted = scope != null && status == null;
                NoticeView.SetDisplay(_scope, counted);
                if (counted) {
                    InspectorUi.SetText(_scope, string.Format(Localization.RecolorScopeFormat, scope.materials, scope.renderers));
                }
                RefreshInner(scope);
                RefreshShadow(component, recipe, source, scope);

                InspectorUi.SetText(_open, Localization.OpenInIroca);
                bool noSource = source == null;
                InspectorUi.SetTooltip(_open, noSource ? Localization.OpenInIrocaDisabledNoSource : Localization.OpenInIrocaTooltip);
                if (_open.enabledSelf == noSource) {
                    _open.SetEnabled(!noSource);
                }
            }

            private void RefreshInner(ScopeInfo scope) {
                int n = scope != null ? scope.inner.Count : 0;
                while (_inner.childCount < n) {
                    _inner.Add(new HelpBox("", HelpBoxMessageType.Info));
                }
                for (int i = 0; i < _inner.childCount; i++) {
                    var box = (HelpBox)_inner[i];
                    bool shown = i < n;
                    InspectorUi.ShowHelp(box, shown, shown
                        ? string.Format(Localization.RecolorInnerScopeFormat, scope.inner[i].Key, scope.inner[i].Value)
                        : null);
                }
            }

            // 設定はこのコンポーネントが持ち、マテリアルそのものは変えない。合わせる色はマテリアルごとに、そのマテリアルが映す所を
            // 一番多く塗ったゾーンの色(どこを塗るかは、ビルドかシーンのプレビューが記録したもの。まだ無ければ見本を出さない)。
            private void RefreshShadow(IrocaRecolor component, IrocaRecipe recipe, Texture2D source, ScopeInfo scope) {
                var materials = scope != null ? scope.shadowMaterials : null;
                bool shown = materials != null && materials.Count > 0;
                NoticeView.SetDisplay(_shadow, shown);
                if (!shown) {
                    return;
                }
                InspectorUi.SetText(_shadowHeader, Localization.ShadowMatchHeader);
                if (!scope.sharesRead) {
                    scope.sharesRead = true;
                    scope.shares = RecipeZoneShares.Get(recipe, computeIfMissing: false);
                }
                var colors = MaterialShadowColors.ColorsOf(recipe);
                while (_rows.Count < materials.Count) {
                    var row = new ShadowRow(_editor);
                    _rows.Add(row);
                    _shadowRows.Add(row);
                }
                for (int i = 0; i < _rows.Count; i++) {
                    // 数えた後に消えた素材は出さない(次に数え直すと外れる)。
                    var m = i < materials.Count ? materials[i] : null;
                    NoticeView.SetDisplay(_rows[i], m != null);
                    if (m != null) {
                        _rows[i].Refresh(component, m, source, scope, colors);
                    }
                }
            }
        }

        /// <summary>影の色を合わせるマテリアル 1 つ分の行(チェック・見本・合わせない理由・影色テクスチャの案内)。</summary>
        private sealed class ShadowRow : VisualElement {
            private readonly IrocaRecolorEditor _editor;
            private readonly Toggle _toggle;
            private Label _toggleText;
            private readonly VisualElement _swatch, _before, _after;
            private readonly Label _note;
            private readonly VisualElement _textures;
            private Material _material;

            public ShadowRow(IrocaRecolorEditor editor) {
                _editor = editor;
                AddToClassList("iroca-inspector__shadow");
                var line = new VisualElement();
                line.AddToClassList("iroca-inspector__shadow-line");
                _toggle = new Toggle { name = "iroca-recolor-shadow-toggle" };
                _toggle.AddToClassList("iroca-inspector__shadow-toggle");
                _toggle.Q(className: Toggle.inputUssClassName)?.AddToClassList("iroca-inspector__shadow-input");
                _toggle.Q(className: Toggle.checkmarkUssClassName)?.AddToClassList("iroca-inspector__shadow-check");
                _toggle.RegisterValueChangedCallback(e => {
                    SetShadowMatch(_editor.target as IrocaRecolor, _material, e.newValue);
                    _editor.Refresh();
                });
                line.Add(_toggle);
                _swatch = new VisualElement { name = "iroca-recolor-shadow-swatch" };
                _swatch.AddToClassList("iroca-inspector__swatch");
                _before = new VisualElement();
                _before.AddToClassList("iroca-inspector__swatch-half");
                _after = new VisualElement();
                _after.AddToClassList("iroca-inspector__swatch-half");
                _swatch.Add(_before);
                _swatch.Add(_after);
                line.Add(_swatch);
                Add(line);
                _note = new Label { name = "iroca-recolor-shadow-note" };
                _note.AddToClassList("iroca-inspector__caption");
                _note.AddToClassList("iroca-inspector__caption--wrap");
                Add(_note);
                _textures = new VisualElement();
                Add(_textures);
            }

            public void Refresh(IrocaRecolor component, Material m, Texture2D source, ScopeInfo scope, ZoneColors colors) {
                _material = m;
                bool on = component.shadowMatchMaterials != null && component.shadowMatchMaterials.Contains(m);
                var shares = scope.shares;
                Color sample = default, target = default;
                bool chosen = on && shares != null && MaterialShadowColors.TryChooseColors(shares,
                    ShadowArea.Of(m, scope.scopeRenderers), colors, out sample, out target);
                if (_toggle.value != on) {
                    _toggle.SetValueWithoutNotify(on);
                }
                if (_toggle.text != m.name) {
                    _toggle.text = m.name;
                }
                // 長いマテリアル名は、右の色の見本に重ならないよう「…」に省略する(全文はツールチップの 1 行目)。
                // チェックの中の文字の要素は、文字を入れたときに Unity が作るので、入れた後に 1 回だけ付ける。
                if (_toggleText == null) {
                    _toggleText = _toggle.Q<Label>(className: Toggle.textUssClassName);
                    _toggleText?.AddToClassList("iroca-inspector__shadow-name");
                }
                InspectorUi.SetTooltip(_toggle, m.name + "\n" + Localization.ShadowMatchToggleTooltip);
                Color before = default, after = default;
                bool preview = chosen && MaterialShadowColors.TryGetPreview(m, sample, target, out before, out after);
                NoticeView.SetDisplay(_swatch, preview);
                if (preview) {
                    SetColor(_before, new Color(before.r, before.g, before.b, 1f));
                    SetColor(_after, new Color(after.r, after.g, after.b, 1f));
                }
                // オンでも、このマテリアルが映す所をどのゾーンもほとんど塗っていなければ(色替えしていないパーツ)、影の色は変えない。
                // 塗っていても、影がそのパーツの元の色に合わせたものでなければ(画風の影・白黒灰のパーツ)変えない。
                string note = null;
                if (on && shares != null && !chosen) {
                    note = Localization.ShadowMatchNotRecoloredHere;
                } else if (chosen && !MaterialShadowColors.NeedsMatch(m, sample, target)) {
                    note = Localization.ShadowMatchNotForThisPart;
                }
                NoticeView.SetDisplay(_note, note != null);
                if (note != null) {
                    InspectorUi.SetText(_note, JapaneseWrap.Apply(note));
                }
                // 影色テクスチャが別に描かれていると、影の色を合わせても影の部分はそのテクスチャの色のまま。
                var separate = MaterialShadowColors.SeparateShadowTextures(m, source);
                while (_textures.childCount < separate.Count) {
                    _textures.Add(new HelpBox("", HelpBoxMessageType.Info));
                }
                for (int i = 0; i < _textures.childCount; i++) {
                    bool shown = i < separate.Count;
                    InspectorUi.ShowHelp((HelpBox)_textures[i], shown, shown
                        ? string.Format(Localization.ShadowColorTextureNoticeFormat, m.name, separate[i].name)
                        : null);
                }
            }

            private static void SetColor(VisualElement e, Color c) {
                if (e.style.backgroundColor != c) {
                    e.style.backgroundColor = c;
                }
            }
        }

        // 影の色を合わせるマテリアルを出し入れする(Undo の 1 手)。マテリアルそのものは変えない。
        private static void SetShadowMatch(IrocaRecolor component, Material m, bool on) {
            if (component == null || m == null) {
                return;
            }
            bool current = component.shadowMatchMaterials != null && component.shadowMatchMaterials.Contains(m);
            if (current == on) {
                return;
            }
            Undo.RecordObject(component, Localization.UndoToggleShadowMatch);
            component.shadowMatchMaterials ??= new List<Material>();
            if (on) {
                component.shadowMatchMaterials.Add(m);
            } else {
                component.shadowMatchMaterials.Remove(m);
            }
            EditorUtility.SetDirty(component);
        }

        // 子の全 Renderer を 1 回だけ走査して、範囲の数と影の色を合わせられる素材(RecipeBlock の範囲と影の欄)を求める。
        internal static ScopeInfo CountScope(IrocaRecolor component, Texture2D source) {
            var info = new ScopeInfo();
            var materials = new HashSet<Material>();
            // 内側(深い)の「Iroca Recolor」が同じテクスチャのレシピを持つ所は、そちらが受け持つ(ビルドでもシーンの
            // プレビューでも深い方が優先され、内側のゾーンがすべて無効ならそこは元の色のまま)。このコンポーネントの数から除く。
            // 持ち主の決め方は、シーンのプレビューと同じもの(PreviewTargeting.Plan.TryFindOwner)。内側 = このコンポーネントの
            // GameObject より下に付いた部品。
            var innerPlan = PreviewTargeting.PlanOf(InnerComponents(component));
            var inner = new Dictionary<GameObject, HashSet<Material>>();
            foreach (var r in component.GetComponentsInChildren<Renderer>(true)) {
                info.scopeRenderers.Add(r);
                GameObject owner = innerPlan.TryFindOwner(r.transform, source, out var registered) ? registered.owner : null;
                bool any = false;
                foreach (var m in r.sharedMaterials) {
                    if (m == null) {
                        continue;
                    }
                    // 影の色を合わせる素材は、範囲の内外を問わず子の Renderer のメインテクスチャで選ぶ(以前の影の欄と同じ)。
                    if (!info.shadowMaterials.Contains(m) && MaterialShadowColors.IsEligible(m)
                        && MaterialShadowColors.MainTextureIs(m, source)) {
                        info.shadowMaterials.Add(m);
                    }
                    if (!MaterialTextureSlots.References(m, source)) {
                        continue;
                    }
                    if (owner != null) {
                        if (!inner.TryGetValue(owner, out var handled)) {
                            inner[owner] = handled = new HashSet<Material>();
                        }
                        handled.Add(m);
                    } else {
                        materials.Add(m);
                        any = true;
                    }
                }
                if (any) {
                    info.renderers++;
                }
            }
            info.materials = materials.Count;
            foreach (var kv in inner) {
                info.inner.Add(new KeyValuePair<string, int>(kv.Key.name, kv.Value.Count));
            }
            return info;
        }

        // component の GameObject より下に付いた「Iroca Recolor」(同じ GameObject のものは内側ではない)。
        private static IEnumerable<IrocaRecolor> InnerComponents(IrocaRecolor component) {
            foreach (var c in component.GetComponentsInChildren<IrocaRecolor>(true)) {
                if (c.transform != component.transform) {
                    yield return c;
                }
            }
        }
    }

    /// <summary>
    /// 前のバージョンのいろかの仕上がりで確かめたレシピ(<see cref="RecipeOutputVersion"/>)の案内と「確かめた」ボタン(UI Toolkit)。
    /// 「Iroca Recolor」とレシピのインスペクタが使う。ボタンは本文の下に全幅で置く(インスペクタは狭いので)。
    /// </summary>
    internal static class RecipeOutputNotice {
        /// <param name="recipe">押したときのレシピ(写すたびに替わる)。</param>
        /// <param name="changed">「確かめた」を押した後に呼ぶ(写し直す)。</param>
        public static NoticeView Build(string name, System.Func<IrocaRecipe> recipe, System.Action changed) {
            var view = new NoticeView(name);
            view.SetStacked(true);
            view.Pressed += _ => {
                if (RecipeStore.MarkOutputChecked(recipe(), Localization.UndoOutputChecked)) {
                    changed?.Invoke();
                }
            };
            view.Show(false);
            return view;
        }

        public static void Refresh(NoticeView view, IrocaRecipe recipe) {
            bool outdated = recipe != null && RecipeOutputVersion.IsOutdated(recipe);
            view.Show(outdated);
            if (outdated) {
                view.Set(string.Format(Localization.RecipeOutdatedFormat, RecipeOutputVersion.ReleasesOf(recipe.outputVersion)),
                    MessageType.Info, (Localization.OutputCheckedButton, Localization.OutputCheckedButtonTooltip));
            }
        }
    }

    /// <summary>インスペクタ(UI Toolkit)の要素へ写す補助の関数。前と同じなら触らない。</summary>
    internal static class InspectorUi {
        public static void SetText(TextElement e, string text) {
            if (e.text != text) {
                e.text = text;
            }
        }

        public static void SetTooltip(VisualElement e, string tooltip) {
            if (e.tooltip != tooltip) {
                e.tooltip = tooltip;
            }
        }

        /// <summary>HelpBox を出す・隠す。出すときは本文を写す。</summary>
        public static void ShowHelp(HelpBox box, bool shown, string text) {
            NoticeView.SetDisplay(box, shown);
            if (!shown) {
                return;
            }
            string wrapped = JapaneseWrap.Apply(text);
            if (box.text != wrapped) {
                box.text = wrapped;
            }
        }

        /// <summary>
        /// SerializedObject に結び付けた欄の見出しとツールチップ。見出しが変わったとき(言語の切り替え)は結び付け直して、
        /// 中の欄を作り直させる。ツールチップは欄の中の見出しにも付ける(付けないと、項目の [Tooltip] が見出しに出る)。
        /// </summary>
        public static void SetPropertyLabel(PropertyField field, SerializedObject so, string label, string tooltip) {
            if (field.label != label) {
                field.label = label;
                if (field.panel != null) {
                    field.Bind(so);
                }
            }
            SetTooltip(field, tooltip);
            // 見出しは、一覧なら折りたたみの見出し、ほかは欄のラベル(一覧の中の各項目のラベルには付けない)。
            var foldout = field.Q<Foldout>();
            var heading = foldout != null ? foldout.Q<Toggle>() : (VisualElement)field.Q<Label>(className: BaseField<int>.labelUssClassName);
            if (heading != null) {
                SetTooltip(heading, tooltip);
            }
        }
    }

    /// <summary>
    /// インスペクタは写すたびに中身を見るので、レシピの JSON(マスク込みで数 MB になり得る)は
    /// 中身が変わったときだけ読み直す。持つのはゾーンだけ(以前は読んだ編集状態を、マスクの文字列ごと持ち続けていた)。
    /// </summary>
    internal sealed class RecipeSummaryCache {
        private string _json;
        private int _version;
        private List<ColorZone> _zones;

        /// <summary>レシピのゾーン。読めないレシピ(空・壊れている・新しい版の形式)なら null。</summary>
        public List<ColorZone> Zones(IrocaRecipe recipe) {
            if (!ReferenceEquals(_json, recipe.sessionJson) || _version != recipe.formatVersion) {
                _json = recipe.sessionJson;
                _version = recipe.formatVersion;
                _zones = RecipeStore.LoadZones(recipe);
            }
            return _zones;
        }

        public bool Readable(IrocaRecipe recipe) => Zones(recipe) != null;
    }
}
