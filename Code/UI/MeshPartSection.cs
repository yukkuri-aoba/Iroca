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
        // メッシュ欄(ラベルを除く)に確保したい幅。いちばん長い決まった表示「None (Game Object)」とアイコン・ピッカーのボタンが入る。
        // 設定列が狭くて足りないときは、この行だけラベルの幅を文字なりまで縮める。プリセットの「保存先」のボタンの左端も、この欄の左端に
        // そろえてある(USS の .iroca-presets__storage)。
        private const float ObjectFieldWidth = 176f;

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
        private readonly VisualElement _row;
        private readonly ObjectField _field;
        private readonly Button _research;
        private readonly Label _status;
        private readonly Toggle _islands;
        private readonly VisualElement _developer;
        // 開発者向けの UV の詳しい表示(UvDetailOverlay)。島の表示が ON のときだけ効くので、その下に字下げして置く。
        private readonly List<(Toggle toggle, System.Func<bool> get, System.Func<string> label, System.Func<string> tooltip)> _uvDetails =
            new List<(Toggle, System.Func<bool>, System.Func<string>, System.Func<string>)>();
        // 設定列のほかの欄と同じラベルの幅と、この行に当てたラベルの幅(狭い列では縮める。FitLabelWidth)。
        private float _columnLabelWidth;
        private float _appliedLabelWidth = -1f;

        // 探している間、状態の文の高さを保っているか(HoldStatusHeight)。
        private bool _statusHeld;

        // 状態の文言とメッシュの一覧のツールチップを作ったときの条件(探した結果・指定の有無・言語が同じなら作り直さない)。
        private MeshUvLocator.Result _textFor;
        private bool _textSearching, _textManual;
        private LanguageMode _textLang = (LanguageMode)(-1);

        public MeshPartSection(IrocaWindow host, MaskPaintView maskView) {
            _host = host;
            _maskView = maskView;
            name = "iroca-mesh";
            AddToClassList(UssClass);

            _row = new VisualElement { name = "iroca-mesh-row" };
            _row.AddToClassList(UssClass + "__row");
            _row.AddToClassList("iroca-line");
            _field = new ObjectField("-") { name = "iroca-mesh-field", objectType = typeof(GameObject), allowSceneObjects = true };
            _field.AddToClassList(UssClass + "__field");
            _field.RegisterValueChangedCallback(e => {
                if (e.target == _field && e.newValue != e.previousValue) {
                    Pick(e.newValue as GameObject);
                }
            });
            _row.Add(_field);
            // 字を出すとメッシュの名前の幅が足りないので、絵だけにする(何をするかはツールチップ)。
            _research = new IconButton("again", Rescan, "iroca-button--square") { name = "iroca-mesh-research" };
            _research.AddToClassList(UssClass + "__research");
            _row.Add(_research);
            Add(_row);
            // 行の幅(＝設定列の幅)かボタンの幅が変わったら、ラベルの幅を決め直す。どちらの幅もラベルの幅では変わらない(行は列いっぱい、
            // ボタンは文字なりで縮まない)ので、決め直しが次の決め直しを呼ぶことは無い。
            _row.RegisterCallback<GeometryChangedEvent>(_ => FitLabelWidth());
            _research.RegisterCallback<GeometryChangedEvent>(_ => FitLabelWidth());

            // 折り返す: 見つからない・読めないときの案内は設定列の幅に 1 行で入らない。
            _status = new Label { name = "iroca-mesh-status" };
            _status.AddToClassList(UssClass + "__status");
            Add(_status);

            _islands = MakeSwitch("iroca-mesh-islands");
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

        private static Toggle MakeSwitch(string elementName) {
            var toggle = IrocaParts.AsSwitch(new Toggle("-") { name = elementName });
            toggle.AddToClassList(IrocaParts.RowClass);
            toggle.AddToClassList("iroca-line");
            return toggle;
        }

        private void AddUvDetail(string elementName, System.Func<bool> get, System.Action<bool> set,
            System.Func<string> label, System.Func<string> tooltip) {
            var toggle = MakeSwitch(elementName);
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
        /// メッシュの欄のラベルの幅を合わせる(設定列のほかの欄と同じ幅。列が狭いときは <see cref="FitLabelWidth"/> が縮める)。欄は
        /// 狭くてもアイコンと名前の先頭・ピッカーが見えれば使えるので、最小幅はラベル＋<see cref="MinObjectFieldWidth"/>
        /// (右の「探し直す」と合わせて設定列より広くならないように)。
        /// </summary>
        public void ApplyLabelWidth(float labelWidth) {
            _columnLabelWidth = labelWidth;
            FitLabelWidth();
        }

        // 列が狭くて「None (Game Object)」やメッシュの名前が切れるときは、この行だけラベルを縮めて欄を広げる(前と同じなら触らない)。
        private void FitLabelWidth() {
            if (_columnLabelWidth <= 0f) {
                return;
            }
            // 足りていれば文字の幅は答えに効かないので、測らない(ドラッグの間は毎コマ、放っておいても 0.25 秒ごとに来る)。
            float room = RoomForLabel();
            float w = room >= _columnLabelWidth ? _columnLabelWidth : RowLabelWidth(_columnLabelWidth, room, TextLabelWidth());
            if (Mathf.Approximately(w, _appliedLabelWidth)) {
                return;
            }
            _appliedLabelWidth = w;
            var label = _field.labelElement;
            label.style.width = w;
            label.style.minWidth = w;
            label.style.maxWidth = w;
            _field.style.minWidth = w + MinObjectFieldWidth;
        }

        /// <summary>
        /// この行のラベルの幅。ふつうは設定列のほかの欄と同じ(<paramref name="column"/>)。欄に要る幅を引いた残り
        /// (<paramref name="room"/>)がそれより狭ければ残りに合わせ、ラベルの文字の幅(<paramref name="text"/>)より狭くはしない。
        /// </summary>
        internal static float RowLabelWidth(float column, float room, float text)
            => Mathf.Min(column, Mathf.Max(room, text));

        // 行の幅から、欄に確保したい幅と右のボタンを引いた残り(まだ配置されていなければ限りなし＝縮めない)。
        private float RoomForLabel() {
            float row = _row.layout.width, research = _research.layout.width;
            if (float.IsNaN(row) || float.IsNaN(research) || row <= 1f) {
                return float.PositiveInfinity;
            }
            float margins = _field.resolvedStyle.marginLeft + _field.resolvedStyle.marginRight
                + _field.labelElement.resolvedStyle.marginLeft + _field.labelElement.resolvedStyle.marginRight
                + _research.resolvedStyle.marginLeft + _research.resolvedStyle.marginRight;
            return Mathf.Floor(row - research - margins - ObjectFieldWidth);
        }

        // ラベルの文字がちょうど入る幅(まだ測れなければ設定列のラベルの幅＝縮めない)。
        private float TextLabelWidth() {
            var label = _field.labelElement;
            if (label.panel == null || string.IsNullOrEmpty(label.text)) {
                return _columnLabelWidth;
            }
            float text = label.MeasureTextSize(label.text, 0f, MeasureMode.Undefined, 0f, MeasureMode.Undefined).x;
            float w = Mathf.Ceil(text + label.resolvedStyle.paddingLeft + label.resolvedStyle.paddingRight) + LabelGap;
            return float.IsNaN(w) ? _columnLabelWidth : w;
        }

        // ラベルの文字と欄の間に空ける幅。
        private const float LabelGap = 4f;

        // 探している間の文は 1 行なので、前の文が 2 行以上だと下の欄がいったん上がって戻る。探している間だけ前の高さを保つ(終われば外す
        // ので、縦の幅はふだん取らない)。
        private void HoldStatusHeight(bool searching) {
            if (searching == _statusHeld) {
                return;
            }
            _statusHeld = searching;
            float h = _status.layout.height;
            _status.style.minHeight = searching && h > 0f ? new StyleLength(h) : new StyleLength(StyleKeyword.Null);
        }

        /// <summary>
        /// まだメッシュを探していなければ、その場で探す(マスク欄を開く動きの前に呼ぶ)。後から探すと、開き終わった後に状態の文の行数が
        /// 変わり、下の欄が動く。
        /// </summary>
        internal void SearchNow() {
            try {
                _ = _maskView.MeshParts?.Found;
            } catch (System.Exception ex) { IrocaLog.Unexpected(ex); }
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
            // 欄が狭いと名前の後ろが切れるので、指している物の名前を先頭に出す。
            ZoneCard.SetTooltip(_field, ZoneCard.TooltipWithName(current != null ? current.name : null, Localization.MeshSourceTooltip));
            ZoneCard.SetTooltip(_research, Localization.MeshResearch + "\n" + Localization.MeshResearchTooltip);
            // 言語の切り替えでラベルの文字が変わることがある。
            FitLabelWidth();
            HoldStatusHeight(searching);

            bool manual = parts.IsManual;
            if (_textFor != found || _textSearching != searching || _textManual != manual || _textLang != Localization.CurrentLanguage) {
                _textFor = found;
                _textSearching = searching;
                _textManual = manual;
                _textLang = Localization.CurrentLanguage;
                ZoneCard.SetText(_status, JapaneseWrap.Apply(searching ? Localization.MeshStatusSearching : StatusText(manual, found)));
                ZoneCard.SetTooltip(_status, MeshListTooltip(found));
            }

            // 島の表示は、メッシュが見つかっているときだけ効く(押せないときは理由をツールチップに出す)。
            bool hasMesh = !searching && found != null && found.found.Count > 0;
            bool islands = ShowIslands;
            if (_islands.value != islands) {
                _islands.SetValueWithoutNotify(islands);
            }
            SetLabel(_islands, Localization.MeshShowIslands);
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
                SetLabel(toggle, label());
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
