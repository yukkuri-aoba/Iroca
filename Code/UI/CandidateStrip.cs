// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 画像のすぐ下の「仕上がりから選ぶ」。見出しを押すとその場で開き、色ごとの仕上がりの縮小画を並べる。縮小画を押すと、直しているゾーンの
    /// 変更先がその色になる。どのゾーンの色を選ぶのかが分かるよう、見出しにゾーンの名前を入れる。
    ///
    /// 「広げる」では画像を大きく見せるため、閉じている間は見出しも出さず、右の道具の「仕上がり」で開く。縮小画の計算は
    /// <see cref="PreviewPipeline.RefreshCandidates"/>(閉じている間は計算しない)。
    /// </summary>
    internal sealed class CandidateStrip : VisualElement {
        public const string UssClass = "iroca-candidates";

        // 縮小画の辺(pt)。USS の .iroca-candidates__picture と同じ値。
        private const float PictureSize = 76f;
        // 見出しに入れるゾーンの名前の長さ(超えた分は …)。
        private const int MaxNameLength = 14;

        // 候補の色(色相をひと回り。名前は一般的な色の名前だけを使う)。
        internal static readonly Color[] Colors = {
            new Color32(255, 0, 0, 255), new Color32(255, 128, 0, 255), new Color32(255, 210, 0, 255), new Color32(40, 170, 70, 255),
            new Color32(60, 190, 220, 255), new Color32(140, 70, 200, 255), new Color32(255, 130, 170, 255),
        };

        private readonly IrocaWindow _host;
        private readonly Button _head;
        private readonly Label _title;
        private readonly RevealBox _top, _list;
        private readonly Button[] _cards = new Button[Colors.Length];
        private readonly VisualElement[] _pictures = new VisualElement[Colors.Length];
        private readonly Label[] _names = new Label[Colors.Length];
        private readonly Texture2D[] _textures = new Texture2D[Colors.Length];

        public CandidateStrip(IrocaWindow host) {
            _host = host;
            name = "iroca-candidates";
            AddToClassList(UssClass);

            _head = new Button(() => _host.CandidatesOpen = !_host.CandidatesOpen) { name = "iroca-candidates-head" };
            _head.AddToClassList(UssClass + "__head");
            var mark = IrocaParts.Div(IrocaParts.TriangleClass + " " + UssClass + "__mark");
            mark.pickingMode = PickingMode.Ignore;
            _head.Add(mark);
            _title = new Label { pickingMode = PickingMode.Ignore };
            _title.AddToClassList(UssClass + "__title");
            _head.Add(_title);
            _top = new RevealBox(UssClass + "__top");
            _top.Body.Add(_head);
            Add(_top);

            var lane = new ScrollView(ScrollViewMode.Horizontal) { name = "iroca-candidates-lane" };
            lane.AddToClassList(UssClass + "__lane");
            for (int i = 0; i < Colors.Length; i++) {
                int index = i;
                var card = new Button(() => _host.ChooseCandidate(Colors[index])) { name = "iroca-candidate" };
                card.AddToClassList(UssClass + "__card");
                _pictures[i] = new VisualElement { pickingMode = PickingMode.Ignore };
                _pictures[i].AddToClassList(UssClass + "__picture");
                card.Add(_pictures[i]);
                _names[i] = new Label { pickingMode = PickingMode.Ignore };
                _names[i].AddToClassList("iroca-button__caption");
                card.Add(_names[i]);
                _cards[i] = card;
                lane.Add(card);
            }
            _list = new RevealBox(UssClass + "__list");
            _list.Body.Add(lane);
            Add(_list);
            RegisterCallback<DetachFromPanelEvent>(_ => ReleaseTextures());
        }

        /// <summary>使えるか(直すゾーンがあり、プレビューが出ている)。</summary>
        internal bool Usable => Zone != null && _host.Preview != null && _host.Preview.HeaderShowsControls;

        /// <summary>開いて見せているか。プレビューを別ウィンドウに出している間などは、この列は見えないので計算しない。</summary>
        internal bool Open => _host.CandidatesOpen && Usable && _host.DrawsPreviewInWindow;

        private ColorZone Zone {
            get {
                var zones = _host.Session?.zones;
                int i = _host.CurrentZoneIndex;
                return zones != null && i >= 0 && i < zones.Count ? zones[i] : null;
            }
        }

        /// <summary>ウィンドウの状態を写す(前と同じなら触らない)。開いていて縮小画が古ければ、作り直しを始める。</summary>
        internal void Refresh(bool animate) {
            bool usable = Usable;
            var zone = Zone;
            string zoneName = zone == null ? null : string.IsNullOrEmpty(zone.name) ? Localization.UnnamedZone : zone.name;
            ZoneCard.SetText(_title, zoneName == null ? Localization.CandidatesTitle
                : string.Format(Localization.CandidatesTitleFormat, ShortName(zoneName)));
            ZoneCard.SetTooltip(_head, usable ? string.Format(Localization.CandidatesTooltipFormat, zoneName) : Localization.CandidatesDisabledTooltip);
            if (_head.enabledSelf != usable) {
                _head.SetEnabled(usable);
            }
            bool open = Open;
            ZoneCard.SetClass(this, UssClass + "--open", open);
            _top.Set(_host.SourceTexture != null && (!_host.PreviewExpanded || open), animate);
            _list.Set(open, animate);
            if (!open) {
                return;
            }
            for (int i = 0; i < Colors.Length; i++) {
                string colorName = Localization.CandidateColorName(i);
                ZoneCard.SetText(_names[i], colorName);
                ZoneCard.SetTooltip(_cards[i], string.Format(Localization.CandidateTooltipFormat, zoneName, colorName));
                ZoneCard.SetClass(_cards[i], "iroca-button--on", zone.HasTargetColor && ((Color32)zone.targetColor).Equals((Color32)Colors[i]));
            }
            // 画面が動いている間は計算を始めない(計算が終わった所の処理で、動きの途中のコマが抜ける)。
            if (IrocaTween.AnyRunning || _host.PointerHeld) {
                return;
            }
            zone.EnsureId();
            int side = Mathf.CeilToInt(PictureSize * EditorGUIUtility.pixelsPerPoint);
            _host.Preview.Pipeline?.RefreshCandidates(zone.id, Colors, side, Show);
        }

        private void Show(NativePixels[] results) {
            if (panel == null) {
                return;
            }
            for (int i = 0; i < _textures.Length; i++) {
                PreviewRenderer.UploadPixels(ref _textures[i], results[i]);
                _pictures[i].style.backgroundImage = _textures[i];
                _pictures[i].MarkDirtyRepaint();
            }
        }

        private void ReleaseTextures() {
            for (int i = 0; i < _textures.Length; i++) {
                _pictures[i].style.backgroundImage = StyleKeyword.Null;
                TextureSlot.Release(ref _textures[i]);
            }
        }

        // 2 つで 1 文字の組(絵文字など)の途中では切らない。
        internal static string ShortName(string name) {
            if (name.Length <= MaxNameLength) {
                return name;
            }
            int keep = char.IsHighSurrogate(name[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength;
            return name.Substring(0, keep) + "…";
        }
    }
}
