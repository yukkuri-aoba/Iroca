// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 本体ウィンドウのマスク欄の「メッシュ」行(UI Toolkit。docs/ui-toolkit-migration.md の段 5b)。右クリックの「パーツ」操作と
    /// UV の島の表示に使うメッシュ(FBX・Prefab)を見せ、差し替えられるようにする。
    ///
    /// 以前は自動で見つけたメッシュがどこにも出ず、手動の指定も「Project で選んでから右クリック」しか
    /// なかったので、見つかったのか・どう指定するのかが分からなかった(2026-09-30 のユーザー指摘)。
    /// 状態は <see cref="MeshPartController"/> とユーザーごとの表示設定(EditorPrefs)が持ち、ここは写すだけ(<see cref="Refresh"/>)と、
    /// 要素のコールバックからの入口。マスク欄を開いている間だけ写す(畳んでいる間はメッシュを探さない)。
    /// </summary>
    internal sealed class MeshPartSection : VisualElement {
        public const string UssClass = "iroca-mesh";

        private const string ShowIslandsPrefKey = IrocaPrefs.ShowMeshIslands;
        // ツールチップに並べるメッシュ名の上限(多いアバターでツールチップが画面を覆わないように)
        private const int MaxListedMeshes = 20;
        // メッシュ欄(ラベルを除く)の最小幅。ピッカーのボタンと名前の先頭が見える程度。
        private const float MinObjectFieldWidth = 30f;

        /// <summary>
        /// プレビューに UV の島の輪郭を重ねるか(ユーザーごとの表示設定)。プレビューの描画のたびに読むので、値は覚えておく
        /// (EditorPrefs を毎回引かない。書くのはここだけ。<see cref="IrocaWindow.ShowDeveloperSettings"/> と同じ形)。
        /// </summary>
        public static bool ShowIslands {
            get => s_showIslands ??= EditorPrefs.GetBool(ShowIslandsPrefKey, false);
            set {
                s_showIslands = value;
                EditorPrefs.SetBool(ShowIslandsPrefKey, value);
            }
        }
        private static bool? s_showIslands;

        private readonly IrocaWindow _host;
        private readonly MaskPaintView _maskView;
        private readonly ObjectField _field;
        private readonly Button _research;
        private readonly Label _status;
        private readonly Toggle _islands;
        private readonly VisualElement _developer;
        // 開発者向けの UV の詳しい表示(UvDetailOverlay)。島の表示が ON のときだけ効くので、その下に字下げして置く。
        private readonly List<(Toggle toggle, System.Func<bool> get, System.Func<string> label, System.Func<string> tooltip)> _uvDetails =
            new List<(Toggle, System.Func<bool>, System.Func<string>, System.Func<string>)>();
        private float _appliedLabelWidth = -1f;

        // 状態の文言とメッシュの一覧のツールチップを作ったときの条件(探した結果・指定の有無・言語が同じなら作り直さない)。
        private MeshUvLocator.Result _textFor;
        private bool _textSearching, _textManual;
        private LanguageMode _textLang = (LanguageMode)(-1);

        public MeshPartSection(IrocaWindow host, MaskPaintView maskView) {
            _host = host;
            _maskView = maskView;
            name = "iroca-mesh";
            AddToClassList(UssClass);

            var row = new VisualElement { name = "iroca-mesh-row" };
            row.AddToClassList(UssClass + "__row");
            _field = new ObjectField("-") { name = "iroca-mesh-field", objectType = typeof(GameObject), allowSceneObjects = true };
            _field.AddToClassList(UssClass + "__field");
            _field.RegisterValueChangedCallback(e => {
                if (e.target == _field && e.newValue != e.previousValue) {
                    Pick(e.newValue as GameObject);
                }
            });
            row.Add(_field);
            _research = new Button(Rescan) { name = "iroca-mesh-research" };
            _research.AddToClassList(UssClass + "__research");
            row.Add(_research);
            Add(row);

            // 折り返す: 見つからない・読めないときの案内は設定列の幅に 1 行で入らない。
            _status = new Label { name = "iroca-mesh-status" };
            _status.AddToClassList(UssClass + "__status");
            Add(_status);

            _islands = new Toggle { name = "iroca-mesh-islands" };
            _islands.AddToClassList(UssClass + "__toggle");
            _islands.RegisterValueChangedCallback(e => {
                if (e.target == _islands) {
                    ShowIslands = e.newValue;
                    _host.RequestRepaint();
                }
            });
            Add(_islands);

            _developer = new VisualElement { name = "iroca-mesh-uv-details" };
            _developer.AddToClassList(UssClass + "__developer");
            Add(_developer);
            AddUvDetail("iroca-mesh-uv-fill", () => UvDetailOverlay.ShowFill, v => UvDetailOverlay.ShowFill = v,
                () => Localization.UvDetailFill, () => Localization.UvDetailFillTooltip);
            AddUvDetail("iroca-mesh-uv-wire", () => UvDetailOverlay.ShowWire, v => UvDetailOverlay.ShowWire = v,
                () => Localization.UvDetailWire, () => Localization.UvDetailWireTooltip);
            AddUvDetail("iroca-mesh-uv-overlap", () => UvDetailOverlay.ShowOverlap, v => UvDetailOverlay.ShowOverlap = v,
                () => Localization.UvDetailOverlap, () => Localization.UvDetailOverlapTooltip);
            AddUvDetail("iroca-mesh-uv-hover", () => UvDetailOverlay.ShowHoverInfo, v => UvDetailOverlay.ShowHoverInfo = v,
                () => Localization.UvDetailHoverInfo, () => Localization.UvDetailHoverInfoTooltip);
        }

        private void AddUvDetail(string elementName, System.Func<bool> get, System.Action<bool> set,
            System.Func<string> label, System.Func<string> tooltip) {
            var toggle = new Toggle { name = elementName };
            toggle.AddToClassList(UssClass + "__toggle");
            toggle.RegisterValueChangedCallback(e => {
                if (e.target == toggle) {
                    set(e.newValue);
                    _host.RequestRepaint();
                }
            });
            _developer.Add(toggle);
            _uvDetails.Add((toggle, get, label, tooltip));
        }

        /// <summary>
        /// メッシュの欄のラベルの幅を合わせる(設定列のほかの欄と同じ幅)。欄は狭くてもアイコンと名前の先頭・ピッカーが見えれば使えるので、
        /// 最小幅はラベル＋<see cref="MinObjectFieldWidth"/>(右の「探し直す」と合わせて設定列より広くならないように)。
        /// </summary>
        public void ApplyLabelWidth(float labelWidth) {
            if (Mathf.Approximately(labelWidth, _appliedLabelWidth)) {
                return;
            }
            _appliedLabelWidth = labelWidth;
            var label = _field.labelElement;
            label.style.width = labelWidth;
            label.style.minWidth = labelWidth;
            label.style.maxWidth = labelWidth;
            _field.style.minWidth = labelWidth + MinObjectFieldWidth;
        }

        /// <summary>状態を写す(マスク欄を開いている間だけ呼ぶ。前と同じなら触らない)。</summary>
        public void Refresh() {
            var parts = _maskView.MeshParts;
            bool shown = parts != null && _host.SourceTexture != null;
            NoticeView.SetDisplay(this, shown);
            if (!shown) {
                return;
            }
            // 初回は描画の外(次のエディタの更新)でメッシュを探し、それまで「探しています」を出す(テクスチャ単位でキャッシュ)。
            var found = parts.FoundForDrawing;
            bool searching = parts.Searching;
            var current = searching ? null : parts.SourceObject;
            if (_field.value != current) {
                _field.SetValueWithoutNotify(current);
            }
            SetLabel(_field, Localization.MeshSource);
            ZoneCard.SetTooltip(_field, Localization.MeshSourceTooltip);
            ZoneCard.SetText(_research, Localization.MeshResearch);
            ZoneCard.SetTooltip(_research, Localization.MeshResearchTooltip);

            bool manual = parts.IsManual;
            if (_textFor != found || _textSearching != searching || _textManual != manual || _textLang != Localization.CurrentLanguage) {
                _textFor = found;
                _textSearching = searching;
                _textManual = manual;
                _textLang = Localization.CurrentLanguage;
                ZoneCard.SetText(_status, searching ? Localization.MeshStatusSearching : StatusText(manual, found));
                ZoneCard.SetTooltip(_status, MeshListTooltip(found));
            }

            // 島の表示は、メッシュが見つかっているときだけ効く(押せないときは理由をツールチップに出す)。
            bool hasMesh = !searching && found != null && found.found.Count > 0;
            bool islands = ShowIslands;
            if (_islands.value != islands) {
                _islands.SetValueWithoutNotify(islands);
            }
            if (_islands.text != Localization.MeshShowIslands) {
                _islands.text = Localization.MeshShowIslands;
            }
            SetEnabled(_islands, hasMesh);
            string noMesh = searching ? Localization.MeshShowIslandsSearchingTooltip : Localization.MeshShowIslandsNoMeshTooltip;
            ZoneCard.SetTooltip(_islands, hasMesh ? Localization.MeshShowIslandsTooltip : noMesh);

            bool developer = IrocaWindow.ShowDeveloperSettings;
            NoticeView.SetDisplay(_developer, developer);
            if (!developer) {
                return;
            }
            bool detailsUsable = hasMesh && islands;
            foreach (var (toggle, get, label, tooltip) in _uvDetails) {
                bool v = get();
                if (toggle.value != v) {
                    toggle.SetValueWithoutNotify(v);
                }
                if (toggle.text != label()) {
                    toggle.text = label();
                }
                SetEnabled(toggle, detailsUsable);
                ZoneCard.SetTooltip(toggle, detailsUsable ? tooltip()
                    : hasMesh ? Localization.UvDetailNeedsIslandsTooltip : noMesh);
            }
        }

        // ───── 要素のコールバックからの入口 ─────

        // 欄で物を選んだ・空にした(空にすると自動に戻る)。
        private void Pick(GameObject picked) {
            var parts = _maskView.MeshParts;
            if (parts == null) {
                return;
            }
            if (picked == null) {
                parts.Research();
            } else if (parts.UseObject(picked)) {
                _host.ShowNotification(new GUIContent(string.Format(Localization.NotifyMeshFoundFormat, parts.Found.found.Count)));
            } else {
                _host.ShowNotification(new GUIContent(string.Format(Localization.NotifyMeshNotUsableFormat, picked.name)));
            }
            _host.RequestRepaint();
        }

        /// <summary>ウィンドウへのドラッグ＆ドロップで渡された物を、欄で選んだときと同じに使う(IrocaWindow.DropTarget)。</summary>
        internal void UseDropped(GameObject dropped) => Pick(dropped);

        // 「探し直す」(手動の指定も外す)。
        private void Rescan() {
            var parts = _maskView.MeshParts;
            if (parts == null) {
                return;
            }
            parts.Research();
            _host.ShowNotification(new GUIContent(parts.HasMesh
                ? string.Format(Localization.NotifyMeshFoundFormat, parts.Found.found.Count)
                : Localization.NotifyMeshNotFound));
            _host.RequestRepaint();
        }

        private static string StatusText(bool manual, MeshUvLocator.Result found) {
            if (found == null) {
                return Localization.MeshStatusNone;
            }
            if (found.found.Count == 0) {
                return found.unreadable > 0
                    ? string.Format(Localization.MeshStatusUnreadableFormat, found.unreadable)
                    : Localization.MeshStatusNone;
            }
            if (manual) {
                return string.Format(found.NoneMatchedTexture
                    ? Localization.MeshStatusManualAllFormat
                    : Localization.MeshStatusManualFormat, found.found.Count);
            }
            return string.Format(found.via == "scene"
                ? Localization.MeshStatusSceneFormat
                : Localization.MeshStatusProjectFormat, found.found.Count);
        }

        /// <summary>使っているメッシュの名前(どれが使われているかの確認用)。</summary>
        private static string MeshListTooltip(MeshUvLocator.Result found) {
            if (found == null || found.found.Count == 0) {
                return Localization.MeshSourceTooltip;
            }
            var sb = new StringBuilder(Localization.MeshListTooltipHeader);
            for (int i = 0; i < found.found.Count && i < MaxListedMeshes; i++) {
                sb.Append('\n').Append(found.found[i].source.name);
            }
            if (found.found.Count > MaxListedMeshes) {
                sb.Append("\n…(+").Append(found.found.Count - MaxListedMeshes).Append(')');
            }
            return sb.ToString();
        }

        private static void SetLabel<T>(BaseField<T> field, string text) {
            if (field.label != text) {
                field.label = text;
            }
        }

        private static void SetEnabled(VisualElement e, bool on) {
            if (e.enabledSelf != on) {
                e.SetEnabled(on);
            }
        }
    }
}
