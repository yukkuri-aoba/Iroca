// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// レシピ(<see cref="IrocaRecipe"/>)のインスペクタ(UI Toolkit。docs/ui-toolkit-migration.md の段 3)。中身の要約と「いろかで開く」。
    ///
    /// 元テクスチャの欄は、Unity の標準どおり SerializedObject に結び付けた PropertyField(インスペクタが木を結び付ける)。
    /// Undo・プレハブの上書きの表示・複数選択の扱いは Unity に任せる(以前の IMGUI の PropertyField と同じ書き込みの入口。
    /// ウィンドウの欄が Bind を使わない理由は、状態がウィンドウと EditingSession にあり書き込みの入口が別にあることで、ここには当たらない)。
    /// ほかの表示は <see cref="Refresh"/> で写す(一定の間隔。前と同じなら触らない)。
    /// </summary>
    [CustomEditor(typeof(IrocaRecipe))]
    internal sealed class IrocaRecipeEditor : Editor {
        // 表示を写す間隔(ミリ秒)。レシピの中身(いろかのウィンドウが保存する)・言語の切り替えは、知らせが無いので間隔で見る。
        private const long RefreshIntervalMs = 250;

        private readonly RecipeSummaryCache _summary = new RecipeSummaryCache();

        private PropertyField _source;
        private HelpBox _noSource, _unreadable;
        private Label _zones;
        private NoticeView _outdated;
        private Button _open;

        public override VisualElement CreateInspectorGUI() {
            var root = new VisualElement { name = "iroca-recipe-inspector" };
            IrocaStyles.AddWindowSheet(root);
            root.AddToClassList("iroca-inspector");

            _source = new PropertyField(serializedObject.FindProperty(nameof(IrocaRecipe.sourceTexture)),
                Localization.RecipeSourceField) { name = "iroca-recipe-source" };
            root.Add(_source);
            _noSource = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-recipe-no-source" };
            root.Add(_noSource);
            _unreadable = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-recipe-unreadable" };
            root.Add(_unreadable);
            _zones = new Label { name = "iroca-recipe-zones" };
            _zones.AddToClassList("iroca-inspector__caption");
            _zones.AddToClassList("iroca-inspector__caption--wrap");
            root.Add(_zones);
            _outdated = RecipeOutputNotice.Build("iroca-recipe-outdated", () => target as IrocaRecipe, Refresh);
            root.Add(_outdated);
            _open = new Button(() => {
                if (target is IrocaRecipe recipe) {
                    IrocaWindow.OpenRecipe(recipe);
                }
            }) { name = "iroca-recipe-open" };
            root.Add(_open);

            // 元テクスチャを替えたら、すぐ写す(ほかは一定の間隔で)。
            root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            root.schedule.Execute(Refresh).Every(RefreshIntervalMs);
            Refresh();
            return root;
        }

        /// <summary>状態を要素へ写す。internal はテスト(SmallWindowTreeTests)が呼ぶため。</summary>
        internal void Refresh() {
            // インスペクタを閉じた後(この Editor が破棄された後)に、間隔の写しが 1 回残っていることがある。
            if (this == null) {
                return;
            }
            var recipe = target as IrocaRecipe;
            if (recipe == null || _open == null) {
                return;
            }
            InspectorUi.SetPropertyLabel(_source, serializedObject, Localization.RecipeSourceField,
                Localization.RecipeSourceFieldTooltip);

            var zones = _summary.Zones(recipe);
            bool noSource = recipe.sourceTexture == null;
            InspectorUi.ShowHelp(_noSource, noSource, Localization.RecolorNoSource);
            InspectorUi.ShowHelp(_unreadable, zones == null, Localization.RecolorUnreadable);
            NoticeView.SetDisplay(_zones, zones != null);
            if (zones != null) {
                InspectorUi.SetText(_zones, string.Format(Localization.RecipeInspectorZonesFormat,
                    zones.Count, RecolorInput.CountEnabled(zones)));
            }
            RecipeOutputNotice.Refresh(_outdated, recipe);

            InspectorUi.SetText(_open, Localization.OpenInIroca);
            InspectorUi.SetTooltip(_open, noSource ? Localization.OpenInIrocaDisabledNoSource : Localization.OpenInIrocaTooltip);
            if (_open.enabledSelf == noSource) {
                _open.SetEnabled(!noSource);
            }
        }
    }
}
