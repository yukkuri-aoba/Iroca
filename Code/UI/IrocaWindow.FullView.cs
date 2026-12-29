// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // プレビューの面と「広げる」。
    //
    // プレビューの面(_front。画像の枠と、下の「仕上がりから選ぶ」)は、いつもウィンドウの直下に重ねて置く。普段は設定列の右の空き(_slot)に
    // 合わせ、「広げる」ではウィンドウ全体に合わせる。普段の部品は消さずに下へ隠す: 消すと、戻すたびに全部の並べ直しと文字の作り直しが
    // 起きて、最初の 1 コマが 50 ミリ秒ほど遅れる(試作で測った。2026-12-28)。
    //
    // 「広げる」の間だけ、画像の上に浮かぶ道具(右。見せ方・仕上がり・ズームのリセット・戻す)と設定の板(左。ゾーンの一覧と、選んだゾーンの
    // 設定)を出す。設定の中身はゾーンのカードの本文をそのまま移して使う(ZoneCard.LendBody)。
    public partial class IrocaWindow {
        [SerializeField] private bool previewExpanded;
        // 浮かぶ設定を開いているか。横並びは画像が左右いっぱいに並ぶので、別に覚える。
        [SerializeField] private bool zonePanelOpen = true;
        [SerializeField] private bool zonePanelOpenSideBySide;
        [SerializeField] private bool candidatesOpen;

        [System.NonSerialized] private VisualElement _front, _slot, _view, _tools, _zonePanel, _zoneRowHost, _zonePanelBody;
        [System.NonSerialized] private CandidateStrip _candidates;
        [System.NonSerialized] private SegmentedBar _toolModes;
        [System.NonSerialized] private IconButton _toolCandidates, _toolReset, _toolBack;
        [System.NonSerialized] private RevealBox _zonePanelFields;
        [System.NonSerialized] private Button _zonePanelStart;
        [System.NonSerialized] private VisualElement _viewStatus;
        [System.NonSerialized] private Label _viewMode;
        [System.NonSerialized] private Button _viewSolo;
        // 生成中・読み込み中の文(見出しが隠れる「広げる」の間だけ)。
        [System.NonSerialized] private VisualElement _viewBusy;
        [System.NonSerialized] private Label _viewBusyText;
        [System.NonSerialized] private bool _busy;
        // 設定の板の一覧で最後に見せたゾーンと、見えるところまで寄せる途中の行。
        [System.NonSerialized] private ZoneCard _rowShownFor;
        [System.NonSerialized] private ZoneRow _rowToShow;
        [System.NonSerialized] private FloatFade[] _floating;
        [System.NonSerialized] private IrocaTween _dim;
        [System.NonSerialized] private float _floatingOpacity = 1f;
        [System.NonSerialized] private readonly List<ZoneRow> _zoneRows = new List<ZoneRow>();
        // 開閉を動かさずに写す間か(出し入れした直後は、もう済んだ形で出す)。
        [System.NonSerialized] private bool _placingFront;

        // 浮かぶ設定の板と画像のまわりの余白。
        private const float FloatMargin = PreviewView.FrameMargin;
        // 設定の板と、その下の知らせの間。
        private const float StatusGap = 8f;
        // 道具を縦(右の端)に置くか横(下の真ん中)に置くかの境: 縦に長い・低いウィンドウでは横に置く。
        private const float ToolsBelowAspect = 1.24f, ToolsBelowHeight = 400f;
        // 「広げる」を押したとき、設定の板を開いておくウィンドウの幅。
        private const float ZonePanelOpenMinWidth = 900f;

        /// <summary>プレビューを広げているか。</summary>
        internal bool PreviewExpanded => previewExpanded;

        /// <summary>「仕上がりから選ぶ」の列を開いているか。</summary>
        internal bool CandidatesOpen {
            get => candidatesOpen;
            set {
                if (candidatesOpen != value) {
                    candidatesOpen = value;
                    RequestRepaint();
                }
            }
        }

        private bool ZonePanelOpen {
            get => _previewView.comparisonMode ? zonePanelOpenSideBySide : zonePanelOpen;
            set {
                if (_previewView.comparisonMode) {
                    zonePanelOpenSideBySide = value;
                } else {
                    zonePanelOpen = value;
                }
            }
        }

        private VisualElement BuildFront() {
            _tools = BuildFloatingTools();
            // 道具は、置き場(画像の上に重ねた透明の枠)の右上か、狭いときは下の真ん中に置く。
            var dock = IrocaParts.Div("iroca-view__dock", _tools);
            dock.pickingMode = PickingMode.Ignore;
            _zonePanel = BuildZonePanel();
            // クリックが何をするか(スポイト・ブラシ・シード指定)とソロ表示の知らせ。見出しが隠れるので、設定の板の下に浮かべる。
            _viewMode = new Label { name = "iroca-view-mode" };
            _viewMode.AddToClassList("iroca-view__mode");
            _viewSolo = new Button(() => ToggleZoneSolo(SoloZone)) { name = "iroca-view-solo" };
            _viewStatus = IrocaParts.Div("iroca-float iroca-view__status", _viewMode, _viewSolo);
            NoticeView.SetDisplay(_viewStatus, false);
            // 知らせるだけなので、下の画像へのクリックやドラッグを通す。
            _viewBusyText = new Label { name = "iroca-view-busy", pickingMode = PickingMode.Ignore };
            _viewBusyText.AddToClassList("iroca-view__busy-text");
            _viewBusy = IrocaParts.Div("iroca-float iroca-view__busy", _viewBusyText);
            _viewBusy.pickingMode = PickingMode.Ignore;
            _view = IrocaParts.Div("iroca-view", _previewGui, dock, _zonePanel, _viewStatus, _viewBusy);
            _candidates = new CandidateStrip(this);
            _front = IrocaParts.Div("iroca-front", _view, _candidates);
            _front.name = "iroca-front";
            _floating = new[] { new FloatFade(_tools, new Vector2(8f, 0f)), new FloatFade(_zonePanel, new Vector2(-8f, 0f)) };
            _dim = new IrocaTween(_view);
            _floatingOpacity = 1f;
            foreach (var e in new[] { _tools, _zonePanel, _view, _viewStatus, _viewBusy }) {
                e.RegisterCallback<GeometryChangedEvent>(_ => CoverPreview());
            }
            return _front;
        }

        private VisualElement BuildFloatingTools() {
            _toolModes = new SegmentedBar("iroca-tools__modes") { name = "iroca-tools-modes" };
            foreach (var mode in PreviewHeader.Modes) {
                _toolModes.Item(mode.ToString(), Tool(IconOf(mode), "iroca-tool-" + mode.ToString().ToLowerInvariant(), () => _previewView.SetMode(mode)));
            }
            _toolCandidates = Tool("ups", "iroca-tool-candidates", () => CandidatesOpen = !CandidatesOpen);
            _toolReset = Tool("again", "iroca-tool-reset", () => _previewView.ResetZoom());
            _toolBack = Tool("back", "iroca-tool-back", () => SetPreviewExpanded(false));
            var tools = IrocaParts.Div("iroca-float iroca-tools", _toolModes, IrocaParts.Div("iroca-tools__line"), _toolCandidates, _toolReset, _toolBack);
            tools.name = "iroca-tools";
            return tools;
        }

        private static IconButton Tool(string icon, string elementName, System.Action clicked) =>
            new IconButton(icon, clicked, "iroca-button--quiet iroca-tool") { name = elementName };

        private static string IconOf(PreviewMode mode) {
            switch (mode) {
                case PreviewMode.Split: return "cmp";
                case PreviewMode.Side: return "side";
                case PreviewMode.Diff: return "dif";
                case PreviewMode.Original: return "src";
                default: return "res";
            }
        }

        private static string ShortNameOf(PreviewMode mode) =>
            mode == PreviewMode.Diff ? Localization.DiffModeShort : mode == PreviewMode.Original ? Localization.PeekOriginalShort
            : mode == PreviewMode.Side ? Localization.SideBySideShort : PreviewHeader.ModeName(mode);

        private VisualElement BuildZonePanel() {
            // 一覧はいつも出し、どの設定を開いていても 1 回で切り替えられるようにする。
            var rows = new ScrollView(ScrollViewMode.Vertical) { name = "iroca-zone-panel-rows" };
            rows.AddToClassList("iroca-zone-panel__rows");
            _zoneRowHost = rows;
            _zoneRows.Clear();
            _rowShownFor = null;
            _rowToShow = null;
            _zonePanelFields = new RevealBox("iroca-zone-panel__fields");
            _zonePanelBody = _zonePanelFields.Body;
            // ゾーンが 1 つも無い間の始め方(設定の列と同じボタン)。無いと、広げたままでは色を選び始められない。
            _zonePanelStart = new Button(() => {
                ToggleNewZoneEyedropper();
                RefreshSections();
            }) { name = "iroca-zone-panel-start" };
            _zonePanelStart.AddToClassList("iroca-zone-panel__start");
            var all = new ScrollView(ScrollViewMode.Vertical);
            all.AddToClassList("iroca-zone-panel__all");
            all.Add(IrocaParts.Div("iroca-zone-panel__content", _zonePanelStart, rows, _zonePanelFields));
            var panel = IrocaParts.Div("iroca-float iroca-zone-panel", all);
            panel.name = "iroca-zone-panel";
            return panel;
        }

        // ───────────── 出し入れ ─────────────

        /// <summary>
        /// プレビューを広げる・戻す。画像は、前の場所から新しい場所へ滑らせて、行き先を見失わないようにする。普段の部品はすぐに出し入れ
        /// する(薄く現すと、画面のほとんどが一瞬空になる)。
        /// </summary>
        internal void SetPreviewExpanded(bool on) {
            if (on == previewExpanded || (on && (!DrawsPreviewInWindow || SourceTexture == null))) {
                return;
            }
            _previewView.Glide();
            previewExpanded = on;
            _exportView.CloseBoard();
            if (on) {
                zonePanelOpen = position.width >= ZonePanelOpenMinWidth;
                zonePanelOpenSideBySide = false;
            }
            if (_shellBuilt) {
                ApplyExpanded(animate: on);
                RefreshSections();
            }
            RequestRepaint();
        }

        private void ApplyExpanded(bool animate) {
            foreach (var e in new[] { _head, _topScroll, _body, _exportSection }) {
                e.userData = previewExpanded ? IrocaParts.Away : null;
            }
            PlaceFront();
            foreach (var f in _floating) {
                f.Set(previewExpanded, animate);
            }
            _placingFront = true;
            RefreshFront();
            _placingFront = false;
        }

        // プレビューの面を、今の形の場所に置く(配置が変わるたびに呼ぶ。前と同じなら何も起きない)。
        private void PlaceFront() {
            if (_front == null) {
                return;
            }
            bool shown = DrawsPreviewInWindow;
            NoticeView.SetDisplay(_front, shown);
            var root = rootVisualElement;
            var size = root.layout.size;
            if (!shown || !(size.x > 1f)) {
                return;
            }
            Rect r;
            if (previewExpanded) {
                r = new Rect(Vector2.zero, size);
            } else {
                var slot = _slot.layout.size;
                if (!(slot.x > 0f) || !(slot.y >= 0f)) {
                    return;
                }
                r = _slot.ChangeCoordinatesTo(root, new Rect(Vector2.zero, slot));
            }
            IrocaParts.Put(_front, r);
        }

        /// <summary>
        /// 道具が覆っている幅をプレビューへ伝える。画像は、道具を避けた大きさと場所に置く。横並びは 1 枚の幅が狭いので、設定の板を
        /// 左でなく上から覆うものとして扱い、2 枚とも板の下に置く。
        /// </summary>
        private void CoverPreview() {
            float w = _view.layout.width, h = _view.layout.height;
            if (!(w > 0f) || !(h > 0f)) {
                return;
            }
            bool below = w < h * ToolsBelowAspect || h < ToolsBelowHeight;
            ZoneCard.SetClass(_view, "iroca-view--tools-below", below);
            _zonePanel.style.maxHeight = h - FloatMargin * 2f;
            _viewStatus.style.top = Mathf.Min(_zonePanel.layout.yMax + StatusGap, h - _viewStatus.layout.height - FloatMargin);
            bool changed;
            if (previewExpanded) {
                bool under = _previewView.comparisonMode;
                changed = _previewView.SetCover(under ? 0f : _zonePanel.layout.xMax, under ? _zonePanel.layout.yMax : 0f,
                    below ? 0f : w - _tools.layout.xMin, below ? h - _tools.layout.yMin : 0f);
            } else {
                changed = _previewView.SetCover(0f, 0f, 0f, 0f);
            }
            if (changed) {
                _previewGui.MarkDirtyRepaint();
            }
            PlaceBusy(w, h, below);
        }

        // 生成中の文を出し入れする。板・知らせ・道具のどれにも重ならない場所が無ければ出さない。
        private void PlaceBusy(float w, float h, bool below) {
            var size = _viewBusy.layout.size;
            Vector2 at = default;
            bool shown = previewExpanded && _busy && size.x > 0f && size.y > 0f
                && BusyPlace(new Vector2(w, h), _zonePanel.layout.xMax, _tools.layout, below, size, out at);
            if (shown) {
                _viewBusy.style.left = at.x;
                _viewBusy.style.top = at.y;
            }
            ZoneCard.SetClass(_viewBusy, "iroca-view__busy--shown", shown);
        }

        /// <summary>
        /// 生成中の文を置く左上の点: 設定の板(とその下の知らせ)の右・道具の左(道具が下にあれば上)の、下の真ん中。入らなければ false。
        /// 板の高さは中身で変わるので、板の下は使わない(板の列は丸ごと避ける)。internal はテストが見るため。
        /// </summary>
        internal static bool BusyPlace(Vector2 view, float panelRight, Rect tools, bool toolsBelow, Vector2 size, out Vector2 at) {
            float left = panelRight + StatusGap;
            float right = toolsBelow ? view.x - FloatMargin : tools.xMin - StatusGap;
            float bottom = toolsBelow ? tools.yMin - StatusGap : view.y - FloatMargin;
            at = new Vector2(Mathf.Floor((left + right - size.x) * 0.5f), Mathf.Floor(bottom - size.y));
            return size.x <= right - left && at.y >= FloatMargin;
        }

        /// <summary>見比べの線をつかんだ・離した(<see cref="PreviewView"/> から)。つかんでいる間は、浮かぶ板を薄くして下の画像を見せる。</summary>
        internal void OnSplitHoldChanged() {
            if (_dim == null || !previewExpanded) {
                return;
            }
            bool held = _previewView.HoldingSplit;
            float from = _floatingOpacity;
            void Ghost(bool on) {
                _tools.EnableInClassList("iroca-ghost", on);
                _zonePanel.EnableInClassList("iroca-ghost", on);
            }
            Ghost(true);
            _dim.Run(160f, k => {
                _floatingOpacity = Mathf.Lerp(from, held ? 0.12f : 1f, k);
                _tools.style.opacity = _zonePanel.style.opacity = _floatingOpacity;
            }, () => Ghost(held));
        }

        // ───────────── 状態を写す ─────────────

        /// <summary>プレビューの面(仕上がりの列・浮かぶ道具・設定の板)へ状態を写す(前と同じなら触らない)。</summary>
        private void RefreshFront() {
            if (_front == null || _previewView == null) {
                return;
            }
            if (previewExpanded && (!DrawsPreviewInWindow || SourceTexture == null)) {
                // 別ウィンドウへ切り出した・ウィンドウを小さくして、本体にプレビューを描かなくなった。または、テクスチャが無くなった
                // (Undo・Project での削除。広げたままだと、テクスチャを選ぶ欄が隠れている)。
                previewExpanded = false;
                ApplyExpanded(animate: false);
                return;
            }
            _candidates.Refresh(animate: !_placingFront);
            RefreshViewStatus();
            RefreshBusy();
            if (!previewExpanded) {
                PlaceBusy(0f, 0f, false);
                _rowShownFor = null;
                _rowToShow = null;
                ReturnLentBodies();
                return;
            }
            RefreshTools();
            RefreshZonePanel();
            CoverPreview();
        }

        // 生成中・読み込み中の文(見出しに出すものと同じ。短い計算では出さない)。
        private void RefreshBusy() {
            string text = previewExpanded ? _previewView.HeaderStatusText() : null;
            _busy = text != null;
            if (text != null) {
                ZoneCard.SetText(_viewBusyText, text.Replace(PreviewHeader.GeneratingGlyph, "").Trim());
            }
        }

        private void RefreshViewStatus() {
            string mode = previewExpanded ? _previewView.InteractionModeText() : null;
            var solo = previewExpanded ? SoloZone : null;
            NoticeView.SetDisplay(_viewStatus, mode != null || solo != null);
            NoticeView.SetDisplay(_viewMode, mode != null);
            if (mode != null) {
                ZoneCard.SetText(_viewMode, mode);
                ZoneCard.SetTooltip(_viewMode, Localization.PreviewModeTooltip);
            }
            NoticeView.SetDisplay(_viewSolo, solo != null);
            ZoneCard.SetClass(_viewSolo, "iroca-gap-top", mode != null);
            if (solo != null) {
                string zoneName = string.IsNullOrEmpty(solo.name) ? Localization.UnnamedZone : solo.name;
                ZoneCard.SetText(_viewSolo, string.Format(Localization.EndSoloFormat, ShortZoneName(zoneName)));
                ZoneCard.SetTooltip(_viewSolo, string.Format(Localization.PreviewSoloFormat, zoneName) + "\n" + Localization.EndSoloTooltip);
            }
        }

        private void RefreshTools() {
            bool raw = _previewView.HasRawPreview;
            foreach (var mode in PreviewHeader.Modes) {
                var b = _toolModes.ButtonOf(mode.ToString());
                bool usable = raw || mode == PreviewMode.Result;
                ZoneCard.SetText(b, ShortNameOf(mode));
                ZoneCard.SetTooltip(b, usable ? PreviewHeader.ModeTooltip(mode) : Localization.PreviewModeDisabledNoOriginal);
                if (b.enabledSelf != usable) {
                    b.SetEnabled(usable);
                }
            }
            _toolModes.Select(_previewView.Mode.ToString(), !_placingFront);
            bool any = _candidates.Usable;
            ZoneCard.SetText(_toolCandidates, Localization.CandidatesTool);
            ZoneCard.SetTooltip(_toolCandidates, any ? Localization.CandidatesToolTooltip : Localization.CandidatesDisabledTooltip);
            ZoneCard.SetClass(_toolCandidates, "iroca-button--on", _candidates.Open);
            if (_toolCandidates.enabledSelf != any) {
                _toolCandidates.SetEnabled(any);
            }
            ZoneCard.SetText(_toolReset, _previewView.ZoomPercent + "%");
            ZoneCard.SetTooltip(_toolReset, Localization.ZoomResetTooltip);
            ZoneCard.SetText(_toolBack, Localization.CollapsePreview);
            ZoneCard.SetTooltip(_toolBack, Localization.CollapsePreviewTooltip);
        }

        private void RefreshZonePanel() {
            var cards = _zoneSection.Cards;
            bool same = cards.Count == _zoneRows.Count;
            for (int i = 0; same && i < cards.Count; i++) {
                same = _zoneRows[i].Card == cards[i];
            }
            if (!same) {
                _zoneRows.Clear();
                _zoneRowHost.Clear();
                foreach (var card in cards) {
                    var row = new ZoneRow(this, card, OnZoneRowPressed);
                    row.RegisterCallback<GeometryChangedEvent>(_ => ShowCurrentRow());
                    _zoneRows.Add(row);
                    _zoneRowHost.Add(row);
                }
                _rowShownFor = null;
            }
            NoticeView.SetDisplay(_zonePanelStart, cards.Count == 0);
            ZoneListSection.RefreshAddColor(this, _zonePanelStart);
            int current = CurrentZoneIndex;
            var shown = current >= 0 && current < cards.Count ? cards[current] : null;
            bool open = ZonePanelOpen && shown != null;
            for (int i = 0; i < _zoneRows.Count; i++) {
                _zoneRows[i].Refresh(cards[i] == shown, open);
            }
            // 直しているゾーンが替わったとき(と広げた直後)だけ、その行を見せる。いつも見せると、手でスクロールした位置が戻る。
            if (shown != _rowShownFor) {
                _rowShownFor = shown;
                _rowToShow = shown != null ? _zoneRows[current] : null;
            }
            ShowCurrentRow();
            foreach (var card in cards) {
                if (card != shown) {
                    card.LendBody(null);
                }
            }
            shown?.LendBody(_zonePanelBody);
            DropOrphanBodies(shown?.Body);
            _zonePanelFields.Set(open, !_placingFront);
        }

        // 見せる行を、見えるところまで寄せる。並べ直しが済むまでは効かないので、寄せ終わるまで、行の配置と次の写し直しのたびに試す。
        private void ShowCurrentRow() {
            var row = _rowToShow;
            var rows = (ScrollView)_zoneRowHost;
            float h = rows.contentViewport.layout.height;
            if (row == null || row.parent != rows.contentContainer || !(row.layout.height > 0f) || !(h > 0f)) {
                return;
            }
            rows.ScrollTo(row);
            float top = row.layout.yMin - rows.scrollOffset.y;
            // 一覧が行より低いときは、これ以上は寄せられない。
            if ((top >= -1f && top + row.layout.height <= h + 1f) || h < row.layout.height) {
                _rowToShow = null;
            }
        }

        private void ReturnLentBodies() {
            foreach (var card in _zoneSection.Cards) {
                card.LendBody(null);
            }
            DropOrphanBodies(null);
        }

        // 貸している間にゾーンごと消えた(取り消し・テクスチャの切り替え・プリセットの読み込み)カードの本文は、返す先が無いので外す。
        private void DropOrphanBodies(VisualElement keep) {
            for (int i = _zonePanelBody.childCount - 1; i >= 0; i--) {
                if (_zonePanelBody[i] != keep) {
                    _zonePanelBody.RemoveAt(i);
                }
            }
        }

        // 一覧の行を押した。直しているゾーンなら設定を畳む・開く。ほかのゾーンなら切り替えるだけで、設定の開閉は変えない。
        private void OnZoneRowPressed(ZoneRow row) {
            int index = _zoneSection.IndexOf(row.Card);
            if (index < 0) {
                return;
            }
            if (index == CurrentZoneIndex) {
                ZonePanelOpen = !ZonePanelOpen;
            } else {
                ReleaseZoneFields();
                SetCurrentZoneIndex(index);
            }
            RefreshFront();
            RequestRepaint();
        }

        // しまってある部品(画像の面の下に重なっている・画面の外にある)へは、Tab で移さない。
        private void KeepFocusOnSeenParts(FocusEvent e) {
            if (!(e.target is VisualElement target) || IrocaParts.Seen(target)) {
                return;
            }
            var seen = rootVisualElement.Query<VisualElement>()
                .Where(x => x.canGrabFocus && x.tabIndex >= 0 && IrocaParts.Seen(x)).ToList();
            if (seen.Count > 0) {
                seen[e.direction == VisualElementFocusChangeDirection.left ? seen.Count - 1 : 0].Focus();
            }
        }
    }
}
