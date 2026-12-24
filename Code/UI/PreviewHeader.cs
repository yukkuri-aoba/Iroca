// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// プレビューの見出しの欄(UI Toolkit。docs/ui-toolkit-migration.md の段 6)。プレビューの IMGUIContainer の上に置く。
    /// 1 行目: 題名「③ プレビュー」・前後比較／差分表示・元を表示・アバターの色・ズームの表示・なめらか・元の解像度・リセット。
    /// 幅が足りなければ flex-wrap で折り返す(ズームの組は右に寄せる)。
    /// 2 行目(モードの行): クリックがいま何をするか(スポイト・ブラシ・シード指定・AI の待ち)か、使い方の案内・Scene で
    /// クリックした所が別のテクスチャだった案内と「開く」。右端に生成状態とソロ表示。
    /// プレビューを一度も描いていない間は題名だけ(テクスチャの切り替え・読み直しの間は、前のまま出しておく)。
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

        private readonly Label _title;
        private readonly VisualElement _viewGroup, _zoomGroup, _modeRow, _sceneOther;
        private readonly Button _compare, _diff, _peek, _appearance;
        private readonly Label _zoomLabel;
        private readonly Button _smooth, _fullRes, _reset;
        private readonly Label _mode, _hint, _sceneOtherLabel, _generating, _solo;
        private readonly Button _sceneOpen;
        private readonly Image _generatingIcon;

        // 生成状態の文言の先頭の記号(IMGUI の書体にはあるが、UI Toolkit の書体 Inter と代わりの書体には無い)。ここでは記号を外し、
        // Unity の「更新」のアイコンを前に置く。
        private const string GeneratingGlyph = "⟳";

        // ズームの表示の文言(値か言語が変わったときだけ作り直す)。
        private int _zoomPercent = -1;
        private LanguageMode _zoomLang = (LanguageMode)(-1);
        // ズームの表示の幅を測った言語。
        private LanguageMode _zoomWidthLang = (LanguageMode)(-1);

        /// <param name="host">いろかのウィンドウ(見つからなければ null。そのときは隠す)。</param>
        /// <param name="shown">見出しを出すか(本体のウィンドウは、プレビューを本体に描いている間だけ)。</param>
        public PreviewHeader(string elementName, Func<IrocaWindow> host, Func<bool> shown) {
            _host = host;
            _shown = shown;
            name = elementName;
            AddToClassList(UssClass);

            var top = new VisualElement { name = elementName + "-row" };
            top.AddToClassList(UssClass + "__row");
            Add(top);

            _title = new Label { name = "iroca-preview-header-title" };
            _title.AddBoldClass(UssClass + "__title");
            top.Add(_title);

            _viewGroup = new VisualElement { name = "iroca-preview-header-view" };
            _viewGroup.AddToClassList(UssClass + "__group");
            top.Add(_viewGroup);
            _compare = MakeButton("iroca-preview-header-compare", () => View?.SetComparisonMode(!View.comparisonMode));
            _compare.AddToClassList(UssClass + "__toggle--left");
            _viewGroup.Add(_compare);
            _diff = MakeButton("iroca-preview-header-diff", () => View?.SetDiffMode(!View.diffMode));
            _diff.AddToClassList(UssClass + "__toggle--right");
            _viewGroup.Add(_diff);
            // 押している間だけ変更前を表示する(IMGUI の RepeatButton と同じ)。押したことは Clickable より先に受ける。
            _peek = MakeButton("iroca-preview-header-peek", null);
            _peek.RegisterCallback<PointerDownEvent>(e => {
                if (e.button == 0) {
                    View?.SetPeekHeld(true);
                }
            }, TrickleDown.TrickleDown);
            _peek.RegisterCallback<PointerUpEvent>(e => {
                if (e.button == 0) {
                    View?.SetPeekHeld(false);
                }
            }, TrickleDown.TrickleDown);
            _peek.RegisterCallback<PointerCaptureOutEvent>(_ => View?.SetPeekHeld(false));
            _viewGroup.Add(_peek);
            _appearance = MakeButton("iroca-preview-header-appearance", () => View?.SetAppearanceMode(!View.appearanceMode));
            _viewGroup.Add(_appearance);

            _zoomGroup = new VisualElement { name = "iroca-preview-header-zoom" };
            _zoomGroup.AddToClassList(UssClass + "__group");
            _zoomGroup.AddToClassList(UssClass + "__zoom");
            top.Add(_zoomGroup);
            _zoomLabel = new Label { name = "iroca-preview-header-zoom-label" };
            _zoomLabel.AddToClassList(UssClass + "__zoom-label");
            // 書体が決まって配置された後でないと、文字の幅を測れない。
            _zoomLabel.RegisterCallback<GeometryChangedEvent>(_ => FixZoomLabelWidth());
            _zoomGroup.Add(_zoomLabel);
            _smooth = MakeButton("iroca-preview-header-smooth", () => View?.SetSmoothMagnify(!PreviewView.SmoothMagnify));
            _zoomGroup.Add(_smooth);
            _fullRes = MakeButton("iroca-preview-header-full-res",
                () => View?.SetDetailFullResolution(!PreviewView.DetailFullResolution));
            _zoomGroup.Add(_fullRes);
            _reset = MakeButton("iroca-preview-header-reset", () => View?.ResetZoom());
            _zoomGroup.Add(_reset);

            // モードの行。モードか案内のどれか 1 つを左に、生成状態とソロ表示を右に置く。
            _modeRow = new VisualElement { name = "iroca-preview-header-mode-row" };
            _modeRow.AddToClassList(UssClass + "__mode-row");
            Add(_modeRow);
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
            _generatingIcon.image = EditorGUIUtility.IconContent("Refresh").image;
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
            b.AddToClassList(UssClass + "__button");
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
            bool shown = view != null && _shown();
            NoticeView.SetDisplay(this, shown);
            if (!shown) {
                return;
            }
            JobBlock.Apply(this, !host.IsJobBlockingUI, JobBlock.Pending(host));
            ZoneCard.SetText(_title, Localization.StepPrefixPreview + Localization.Preview);

            bool controls = view.HeaderShowsControls;
            NoticeView.SetDisplay(_viewGroup, controls);
            NoticeView.SetDisplay(_zoomGroup, controls);
            NoticeView.SetDisplay(_modeRow, controls);
            if (!controls) {
                // 押したまま操作が消えたら離したことにする(離したことが届かない)。
                view.SetPeekHeld(false);
                return;
            }
            RefreshViewGroup(view);
            RefreshZoomGroup(view);
            RefreshModeRow(view);
        }

        private void RefreshViewGroup(PreviewView view) {
            SetToggle(_compare, Localization.ComparisonMode, Localization.ComparisonModeTooltip, view.comparisonMode);
            SetToggle(_diff, Localization.DiffMode, Localization.DiffModeTooltip, view.diffMode);

            // 比較モード中は両方が既に並んでいるので押せない。押せないときは理由を出す。
            bool peekable = !view.comparisonMode && view.HasRawPreview;
            ZoneCard.SetText(_peek, Localization.PeekOriginal);
            ZoneCard.SetTooltip(_peek, peekable ? Localization.PeekOriginalTooltip
                : view.comparisonMode ? Localization.PeekOriginalDisabledInComparison
                : Localization.PeekOriginalDisabledNoOriginal);
            if (_peek.enabledSelf != peekable) {
                _peek.SetEnabled(peekable);
            }
            if (!peekable) {
                view.SetPeekHeld(false);
            }
            ZoneCard.SetClass(_peek, UssClass + "__button--on", view.PeekHeld);

            // 「アバターの色」はマテリアルに色の設定があるときだけ出す。
            NoticeView.SetDisplay(_appearance, view.AppearanceAvailable);
            SetToggle(_appearance, Localization.AppearanceMode, Localization.AppearanceModeTooltip, view.appearanceMode);
        }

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
        }

        // ズームの表示の幅を、いちばん大きい倍率の文字の幅にそろえる。文字なりの幅だと、桁が増えただけで見出しが 2 行に折り返し、
        // ズームの途中で枠が跳ねた(見出しの高さは設定列の幅にも効く)。測るのは言語ごとに 1 回で、測った幅は配置に依らないので、
        // 配置の変化から呼ばれても書き続けない。
        private void FixZoomLabelWidth() {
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
            ZoneCard.SetClass(b, UssClass + "__button--on", on);
        }

        private static void SetBackground(VisualElement e, Color color) {
            if (e.style.backgroundColor != color) {
                e.style.backgroundColor = color;
            }
        }
    }
}
