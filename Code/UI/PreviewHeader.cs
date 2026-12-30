// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// プレビューの見出しの欄(UI Toolkit。docs/ui-toolkit-migration.md の段 6)。プレビューの上に置く。
    /// 1 行目(モードの行): クリックがいま何をするか(スポイト・ブラシ・シード指定・AI の待ち)か、使い方の案内・Scene で
    /// クリックした所が別のテクスチャだった案内と「開く」。右端に生成状態とソロ表示。
    /// 2 行目(ボタンの行): 見せ方の並び(前後比較・横並び・差分表示・元を表示。どれか 1 つがオンか、どれもオフ = 結果)と、ズームの表示・
    /// なめらか・元の解像度・アバターの色・リセット・広げる。1 行に入らない幅では 2 行にし、どちらの行も左右の端までそろえる。
    /// ボタンは画像に効くので、画像のすぐ上に置く(2026-12-29 のユーザーの指摘。前は間にモードの行があり、出すものが無いと帯が空いて見えた)。
    /// プレビューを一度も描いていない間は出さない(テクスチャの切り替え・読み直しの間は、前のまま出しておく)。
    ///
    /// 状態は <see cref="PreviewView"/> にあり、ここは写すだけ(<see cref="Refresh"/>。前と同じなら触らない)。書くのは要素の
    /// コールバックから PreviewView の入口へ。写し直すきっかけは、ホストの UI の版(RefreshSections)と、プレビューを描いた
    /// Repaint(<see cref="PreviewView.HeaderStamp"/>。ズームの値・生成中などは描く中で決まる)。
    /// 本体のウィンドウのプレビューの列と、プレビューの別ウィンドウ(<see cref="IrocaPreviewWindow"/>)が 1 つずつ持つ。
    /// </summary>
    internal sealed class PreviewHeader : VisualElement {
        public const string UssClass = "iroca-preview-header";

        private readonly Func<IrocaWindow> _host;
        private readonly Func<bool> _shown;

        private readonly VisualElement _row, _zoomGroup, _modeRow, _sceneOther;
        private readonly SegmentedBar _modes;
        private readonly Label _heading;
        private readonly Button _appearance;
        private readonly Label _zoomLabel;
        private readonly Button _smooth, _fullRes, _reset, _expand;
        private readonly Label _mode, _hint, _sceneOtherLabel, _generating, _solo;
        private readonly Button _sceneOpen;
        private readonly Image _generatingIcon;
        // 生成中の印と、プレビューを作れなかったときの印(Unity の Console の警告)。
        private readonly Texture _busyIcon, _failedIcon;

        // 生成状態の文言の先頭の記号(IMGUI の書体にはあるが、UI Toolkit の書体 Inter と代わりの書体には無い)。ここでは記号を外し、
        // Unity の「更新」のアイコンを前に置く。
        internal const string GeneratingGlyph = "⟳";

        // ズームの表示の文言(値か言語が変わったときだけ作り直す)。
        private int _zoomPercent = -1;
        private LanguageMode _zoomLang = (LanguageMode)(-1);
        // ズームの表示の幅を測った言語。
        private LanguageMode _zoomWidthLang = (LanguageMode)(-1);
        // 1 行に並べるのに要る幅(文字から測る。測り直すのは、言語か出ているボタンが変わったときだけ)と、測ったときの条件。
        private float _oneLineWidth, _zoomLineWidth;
        private bool _tight;
        private LanguageMode _oneLineLang = (LanguageMode)(-1);
        private bool _oneLineAppearance;

        /// <summary>
        /// ボタンにする見せ方(並べる順)。「広げる」の道具も同じ順に並べる。結果だけの表示はどのボタンもオフのときで、ボタンを置かない(「元を
        /// 表示」と「結果」が別のボタンだと、行き来に 2 つを押し分けることになる。2026-12-30 のユーザーの指摘)。
        /// </summary>
        internal static readonly PreviewMode[] Modes = { PreviewMode.Split, PreviewMode.Side, PreviewMode.Diff, PreviewMode.Original };

        /// <param name="host">いろかのウィンドウ(見つからなければ null。そのときは隠す)。</param>
        /// <param name="shown">見出しを出すか(本体のウィンドウは、プレビューを本体に描いている間だけ)。</param>
        /// <param name="expand">「広げる」を押したとき(null なら置かない。プレビューの別ウィンドウ)。</param>
        public PreviewHeader(string elementName, Func<IrocaWindow> host, Func<bool> shown, Action expand = null) {
            _host = host;
            _shown = shown;
            name = elementName;
            AddToClassList(UssClass);

            // モードの行。モードか案内のどれか 1 つを左に、生成状態とソロ表示を右に置く。
            _modeRow = new VisualElement { name = "iroca-preview-header-mode-row" };
            _modeRow.AddToClassList(UssClass + "__mode-row");
            Add(_modeRow);
            if (expand != null) {
                // 本体のウィンドウだけ、手順の見出しを左に置く(別ウィンドウは題名がタブに出ている)。
                _heading = IrocaParts.Heading("iroca-preview-header-heading");
                _heading.AddToClassList(UssClass + "__heading");
                _modeRow.Add(_heading);
                _modeRow.AddToClassList(UssClass + "__mode-row--titled");
            }

            _row = new VisualElement { name = elementName + "-row" };
            _row.AddToClassList(UssClass + "__row");
            _row.RegisterCallback<GeometryChangedEvent>(_ => FitRow());
            Add(_row);

            _modes = new SegmentedBar(UssClass + "__modes") { name = "iroca-preview-header-modes" };
            foreach (var mode in Modes) {
                _modes.Item(mode.ToString(), MakeButton("iroca-preview-header-" + mode.ToString().ToLowerInvariant(), () => View?.ToggleMode(mode)));
            }
            _row.Add(_modes);

            _zoomGroup = new VisualElement { name = "iroca-preview-header-zoom" };
            _zoomGroup.AddToClassList(UssClass + "__zoom");
            _row.Add(_zoomGroup);
            _zoomLabel = new Label { name = "iroca-preview-header-zoom-label" };
            _zoomLabel.AddToClassList(UssClass + "__zoom-label");
            // 書体が決まって配置された後でないと、文字の幅を測れない。
            _zoomLabel.RegisterCallback<GeometryChangedEvent>(_ => FixZoomLabelWidth());
            _zoomGroup.Add(_zoomLabel);
            _smooth = MakeButton("iroca-preview-header-smooth", () => View?.SetSmoothMagnify(!PreviewView.SmoothMagnify));
            _fullRes = MakeButton("iroca-preview-header-full-res",
                () => View?.SetDetailFullResolution(!PreviewView.DetailFullResolution));
            _appearance = MakeButton("iroca-preview-header-appearance", () => View?.SetAppearanceMode(!View.appearanceMode));
            _reset = MakeButton("iroca-preview-header-reset", () => View?.ResetZoom());
            foreach (var b in new[] { _smooth, _fullRes, _appearance, _reset }) {
                b.AddToClassList(UssClass + "__zoom-button");
                _zoomGroup.Add(b);
            }
            if (expand != null) {
                _expand = new IconButton("full", expand) { name = "iroca-preview-header-expand" };
                _expand.AddToClassList(UssClass + "__zoom-button");
                _zoomGroup.Add(_expand);
            }

            _mode = MiniLabel("iroca-preview-header-mode");
            _modeRow.Add(_mode);
            _sceneOther = new VisualElement { name = "iroca-preview-header-scene-other" };
            _sceneOther.AddToClassList(UssClass + "__scene-other");
            _modeRow.Add(_sceneOther);
            _sceneOtherLabel = MiniLabel("iroca-preview-header-scene-other-label");
            _sceneOther.Add(_sceneOtherLabel);
            _sceneOpen = MakeButton("iroca-preview-header-scene-open", () => View?.OpenSceneOtherTexture());
            _sceneOpen.AddBoldClass(UssClass + "__scene-open");
            _sceneOther.Add(_sceneOpen);
            _hint = MiniLabel("iroca-preview-header-hint");
            _modeRow.Add(_hint);
            var spacer = new VisualElement();
            spacer.AddToClassList(UssClass + "__spacer");
            _modeRow.Add(spacer);
            _generatingIcon = new Image { name = "iroca-preview-header-generating-icon" };
            _generatingIcon.AddToClassList(UssClass + "__generating-icon");
            _busyIcon = EditorGUIUtility.IconContent("Refresh").image;
            _failedIcon = EditorGUIUtility.IconContent("console.warnicon.sml").image;
            _generatingIcon.image = _busyIcon;
            _modeRow.Add(_generatingIcon);
            _generating = MiniLabel("iroca-preview-header-generating");
            _generating.AddToClassList(UssClass + "__status");
            _modeRow.Add(_generating);
            _solo = MiniLabel("iroca-preview-header-solo");
            _solo.AddToClassList(UssClass + "__status");
            _solo.AddToClassList(UssClass + "__solo");
            _modeRow.Add(_solo);

            NoticeView.SetDisplay(this, false);
        }

        private PreviewView View => _host()?.Preview;

        private Button MakeButton(string elementName, Action onClick) {
            var b = onClick != null ? new Button(onClick) : new Button();
            b.name = elementName;
            return b;
        }

        private static Label MiniLabel(string elementName) {
            var l = new Label { name = elementName };
            l.AddToClassList(UssClass + "__mini");
            return l;
        }

        /// <summary>ウィンドウの状態を写す(前と同じなら触らない)。</summary>
        public void Refresh() {
            var host = _host();
            var view = host != null ? host.Preview : null;
            bool shown = view != null && _shown() && view.HeaderShowsControls;
            NoticeView.SetDisplay(this, shown);
            if (!shown) {
                return;
            }
            JobBlock.Apply(this, !host.IsJobBlockingUI, JobBlock.Pending(host));
            RefreshModes(view);
            RefreshZoomGroup(view);
            RefreshModeRow(view);
            FitRow();
        }

        private void RefreshModes(PreviewView view) {
            // どれも元と見比べる見せ方なので、変更前の画像がまだ無い間は選べない。
            bool usable = view.HasRawPreview;
            foreach (var mode in Modes) {
                var b = _modes.ButtonOf(mode.ToString());
                ZoneCard.SetText(b, ModeName(mode));
                ZoneCard.SetTooltip(b, usable ? ModeTooltip(mode) : Localization.PreviewModeDisabledNoOriginal);
                if (b.enabledSelf != usable) {
                    b.SetEnabled(usable);
                }
            }
            _modes.Select(view.Mode.ToString(), true);
        }

        internal static string ModeName(PreviewMode mode) {
            switch (mode) {
                case PreviewMode.Split: return Localization.ComparisonMode;
                case PreviewMode.Side: return Localization.SideBySideMode;
                case PreviewMode.Diff: return Localization.DiffMode;
                default: return Localization.PeekOriginal;
            }
        }

        internal static string ModeTooltip(PreviewMode mode) {
            switch (mode) {
                case PreviewMode.Split: return Localization.SplitModeTooltip;
                case PreviewMode.Side: return Localization.ComparisonModeTooltip;
                case PreviewMode.Diff: return Localization.DiffModeTooltip;
                default: return Localization.PeekOriginalTooltip;
            }
        }

        /// <summary>1 行に並べるのに要る列の幅(左右の余白を含む。まだ測れていなければ 0)。</summary>
        internal float OneLineColumnWidth => _oneLineWidth <= 0f ? 0f
            : Mathf.Ceil(_oneLineWidth) + resolvedStyle.paddingLeft + resolvedStyle.paddingRight + RoundingSlack;

        // 列の幅は整数に、行の幅は画面の画素に丸められるので、ちょうどだと 1 未満足りずに 2 行へ折れる。
        private const float RoundingSlack = 2f;

        // 1 行に入るかを、文字の幅から決める。並びから測ると、2 行にしたことで幅が変わり、1 行との間を行き来する。
        private void FitRow() {
            float w = _row.layout.width;
            if (_row.panel == null || !(w > 1f)) {
                return;
            }
            bool appearance = _appearance.style.display != DisplayStyle.None;
            if (_oneLineLang != Localization.CurrentLanguage || _oneLineAppearance != appearance || _oneLineWidth <= 0f) {
                float sum = GroupGap;
                foreach (var mode in Modes) {
                    sum += Mathf.Max(ModeMinWidth, TextWidth(_modes.ButtonOf(mode.ToString()), ModeName(mode)) + ModePadding);
                }
                float zoom = TextWidth(_zoomLabel, string.Format(Localization.ZoomLabelShort, PreviewView.MaxZoomPercent));
                foreach (var b in new[] { _smooth, _fullRes, appearance ? _appearance : null, _reset, _expand }) {
                    if (b != null) {
                        zoom += ButtonGap + TextWidth(b, b == _expand ? Localization.ExpandPreview : b.text) + ButtonPadding + (b is IconButton ? IconWidth : 0f);
                    }
                }
                sum += zoom;
                if (float.IsNaN(sum)) {
                    return;
                }
                _oneLineWidth = sum;
                // 2 行のときの、ズームの行に要る幅。見せ方の分を除く。
                _zoomLineWidth = zoom;
                _oneLineLang = Localization.CurrentLanguage;
                _oneLineAppearance = appearance;
            }
            bool stack = w < _oneLineWidth;
            ZoneCard.SetClass(this, UssClass + "--stacked", stack);
            bool tight = w < _zoomLineWidth;
            if (_tight != tight) {
                _tight = tight;
                ZoneCard.SetClass(this, UssClass + "--tight", tight);
                RefreshExpand();
            }
            ZoneCard.SetClass(_modes, "iroca-seg--fill", stack);
            FixZoomLabelWidth();
        }

        // 幅の内訳(USS の iroca-seg・__zoom-button と同じ値)。
        private const float ModeMinWidth = 71f, ModePadding = 18f, ButtonPadding = 20f, ButtonGap = 8f, GroupGap = 14f, IconWidth = 22f;

        private static float TextWidth(TextElement font, string text) =>
            Mathf.Ceil(font.MeasureTextSize(text, 0f, MeasureMode.Undefined, 0f, MeasureMode.Undefined).x);

        private void RefreshZoomGroup(PreviewView view) {
            int percent = view.ZoomPercent;
            if (percent != _zoomPercent || _zoomLang != Localization.CurrentLanguage) {
                _zoomPercent = percent;
                _zoomLang = Localization.CurrentLanguage;
                // 短い表記(「ズーム: 100%」)だけを出す。操作方法(Ctrl+スクロール)はツールチップ。長い表記を出すと、その幅で
                // 折り返しが決まり、広いウィンドウでも 2 行になってプレビューが 1 行ぶん低くなった(段 6 の撮影で見た)。
                ZoneCard.SetText(_zoomLabel, string.Format(Localization.ZoomLabelShort, percent));
            }
            FixZoomLabelWidth();
            ZoneCard.SetTooltip(_zoomLabel, Localization.ZoomHint);
            SetToggle(_smooth, Localization.SmoothMagnify, Localization.SmoothMagnifyTooltip, PreviewView.SmoothMagnify);
            SetToggle(_fullRes, Localization.DetailFullResolution, Localization.DetailFullResolutionTooltip,
                PreviewView.DetailFullResolution);
            ZoneCard.SetText(_reset, Localization.ZoomReset);
            ZoneCard.SetTooltip(_reset, Localization.ZoomResetTooltip);
            // 「アバターの色」はマテリアルに色の設定があるときだけ出す。
            NoticeView.SetDisplay(_appearance, view.AppearanceAvailable);
            SetToggle(_appearance, Localization.AppearanceMode, Localization.AppearanceModeTooltip, view.appearanceMode);
            RefreshExpand();
        }

        private void RefreshExpand() {
            if (_expand != null) {
                ZoneCard.SetText(_expand, _tight ? "" : Localization.ExpandPreview);
                ZoneCard.SetTooltip(_expand, (_tight ? Localization.ExpandPreview + "\n" : "") + Localization.ExpandPreviewTooltip);
            }
        }

        // ズームの表示の幅を、いちばん大きい倍率の文字の幅にそろえる。文字なりの幅だと、桁が増えただけで見出しが 2 行に折り返し、
        // ズームの途中で枠が跳ねた(見出しの高さは設定列の幅にも効く)。測るのは言語ごとに 1 回で、測った幅は配置に依らないので、
        // 配置の変化から呼ばれても書き続けない。
        private void FixZoomLabelWidth() {
            // 2 行のときは残りの幅を全部取るので(ボタンは右へ寄る)、桁が変わっても動かない。下限があると、狭い列でボタンがはみ出す。
            if (ClassListContains(UssClass + "--stacked")) {
                if (_zoomWidthLang != (LanguageMode)(-1)) {
                    _zoomWidthLang = (LanguageMode)(-1);
                    _zoomLabel.style.minWidth = StyleKeyword.Null;
                }
                return;
            }
            if (_zoomWidthLang == Localization.CurrentLanguage || _zoomLabel.panel == null || !(_zoomLabel.layout.width > 1f)) {
                return;
            }
            float w = _zoomLabel.MeasureTextSize(string.Format(Localization.ZoomLabelShort, PreviewView.MaxZoomPercent),
                0f, MeasureMode.Undefined, 0f, MeasureMode.Undefined).x;
            if (!(w > 1f)) {
                return;
            }
            _zoomWidthLang = Localization.CurrentLanguage;
            _zoomLabel.style.minWidth = Mathf.Ceil(w);
        }

        // 狭いと末尾が「…」で欠ける文は、ツールチップの 1 行目に全文を出す(ゾーン名・テクスチャ名・Esc の案内が読めるように)。
        private static void SetElidedText(Label l, string text, string tooltip) {
            ZoneCard.SetText(l, text);
            ZoneCard.SetTooltip(l, text + "\n" + tooltip);
        }

        private void RefreshModeRow(PreviewView view) {
            if (_heading != null) {
                ZoneCard.SetText(_heading, Localization.StepPreview);
            }
            string mode = view.InteractionModeText();
            var hint = PreviewView.IdleHint.None;
            Texture2D other = null;
            if (mode == null) {
                hint = view.CurrentIdleHint(out other);
            }
            NoticeView.SetDisplay(_mode, mode != null);
            if (mode != null) {
                SetElidedText(_mode, mode, Localization.PreviewModeTooltip);
            }

            // 灰色のヒントと見分けられるよう、案内と「開く」の後ろに薄い色を敷く。
            bool sceneOther = hint == PreviewView.IdleHint.SceneOther;
            NoticeView.SetDisplay(_sceneOther, sceneOther);
            if (sceneOther) {
                SetElidedText(_sceneOtherLabel, string.Format(Localization.SceneClickOtherTextureFormat, other.name),
                    Localization.SceneClickOtherTextureTooltip);
                ZoneCard.SetText(_sceneOpen, Localization.SceneClickOpen);
                ZoneCard.SetTooltip(_sceneOpen, Localization.SceneClickOpenTooltip);
                SetBackground(_sceneOther, IrocaColors.SceneOtherNotice);
            }

            bool showHint = hint == PreviewView.IdleHint.ContextMenu || hint == PreviewView.IdleHint.SceneClick;
            NoticeView.SetDisplay(_hint, showHint);
            if (hint == PreviewView.IdleHint.ContextMenu) {
                SetElidedText(_hint, Localization.ContextMenuHint, Localization.ContextMenuHintTooltip);
            } else if (hint == PreviewView.IdleHint.SceneClick) {
                SetElidedText(_hint, Localization.SceneClickHint, Localization.SceneClickHintTooltip);
            }

            string generating = view.HeaderStatusText();
            NoticeView.SetDisplay(_generatingIcon, generating != null);
            // 作れなかったときは、対処をツールチップに出す(この行には短い文しか入らない)。
            bool failed = generating == Localization.PreviewFailed;
            var icon = failed ? _failedIcon : _busyIcon;
            if (_generatingIcon.image != icon) {
                _generatingIcon.image = icon;
            }
            string help = failed ? Localization.PreviewFailedHelp : "";
            ZoneCard.SetTooltip(_generatingIcon, help);
            ZoneCard.SetTooltip(_generating, help);
            if (generating != null && generating.StartsWith(GeneratingGlyph, StringComparison.Ordinal)) {
                generating = generating.Substring(GeneratingGlyph.Length).TrimStart();
            }
            ZoneCard.SetText(_generating, generating ?? " ");

            var solo = view.SoloZone;
            NoticeView.SetDisplay(_solo, solo != null);
            if (solo != null) {
                string zoneName = string.IsNullOrEmpty(solo.name) ? Localization.UnnamedZone : solo.name;
                SetElidedText(_solo, string.Format(Localization.PreviewSoloFormat, zoneName), Localization.PreviewSoloTooltip);
                var color = IrocaColors.SoloText;
                if (_solo.style.color != color) {
                    _solo.style.color = color;
                }
            }
        }

        // 押すと入り切りするボタン(入っているときは押したボタンの色)。
        private static void SetToggle(Button b, string text, string tooltip, bool on) {
            ZoneCard.SetText(b, text);
            ZoneCard.SetTooltip(b, tooltip);
            ZoneCard.SetClass(b, "iroca-button--on", on);
        }

        private static void SetBackground(VisualElement e, Color color) {
            if (e.style.backgroundColor != color) {
                e.style.backgroundColor = color;
            }
        }
    }
}
