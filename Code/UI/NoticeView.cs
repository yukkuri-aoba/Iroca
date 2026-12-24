// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// ウィンドウの上部・書き出し欄の帯(UI Toolkit)。標準の HelpBox の右に、ボタンを縦に並べる(IMGUI の <see cref="NoticeBox"/> の置き換え)。
    /// 中身は <see cref="Set"/> で写す(前と同じなら触らない)。ボタンを押したら <see cref="Pressed"/> にその番号を渡す。
    /// 出す・出さないは <see cref="Show"/>(style.display)。高さは UI Toolkit が中身から測るので、見積もりは要らない。
    /// </summary>
    internal sealed class NoticeView : VisualElement {
        public const string UssClass = "iroca-notice";

        private readonly HelpBox _box;
        private readonly VisualElement _buttons;
        private readonly List<Button> _buttonList = new List<Button>();
        private string _text;
        private HelpBoxMessageType _type = HelpBoxMessageType.None;

        /// <summary>押されたボタンの番号(0 から)。</summary>
        public event Action<int> Pressed;

        public NoticeView(string name) {
            this.name = name;
            AddToClassList(UssClass);
            _box = new HelpBox();
            _box.AddToClassList(UssClass + "__box");
            Add(_box);
            _buttons = new VisualElement();
            _buttons.AddToClassList(UssClass + "__buttons");
            Add(_buttons);
        }

        /// <summary>帯の右のボタンの列(幅をほかの帯とそろえるときに使う)。ボタンが無ければ隠れている。</summary>
        public VisualElement ButtonColumn => _buttons;

        /// <summary>
        /// 本文・種類・ボタン(文言とツールチップの組)を写す。前と同じ所は触らない。
        /// </summary>
        public void Set(string text, MessageType type, params (string label, string tooltip)[] buttons) {
            if (_text != text) {
                _text = text;
                _box.text = JapaneseWrap.Apply(text);
            }
            var t = ToHelpBoxType(type);
            if (_type != t) {
                _type = t;
                _box.messageType = t;
            }
            int n = buttons != null ? buttons.Length : 0;
            while (_buttonList.Count < n) {
                int index = _buttonList.Count;
                var b = new Button(() => Pressed?.Invoke(index));
                b.AddToClassList(UssClass + "__button");
                _buttons.Add(b);
                _buttonList.Add(b);
            }
            for (int i = 0; i < _buttonList.Count; i++) {
                var b = _buttonList[i];
                bool shown = i < n;
                SetDisplay(b, shown);
                if (!shown) {
                    continue;
                }
                if (b.text != buttons[i].label) {
                    b.text = buttons[i].label;
                }
                if (b.tooltip != buttons[i].tooltip) {
                    b.tooltip = buttons[i].tooltip;
                }
            }
            SetDisplay(_buttons, n > 0);
        }

        public void Show(bool shown) => SetDisplay(this, shown);

        /// <summary>
        /// ボタンを本文の下に横に並べるか(狭いウィンドウ。本文の右に置くと本文が何行にも折り返す)。
        /// <paramref name="tooltip"/> は本文の枠のツールチップ(短い文にしたとき、全文をここに出す)。
        /// </summary>
        public void SetStacked(bool stacked, string tooltip = null) {
            EnableInClassList(UssClass + "--stacked", stacked);
            if (_box.tooltip != tooltip) {
                _box.tooltip = tooltip;
            }
        }

        public bool Shown => style.display != DisplayStyle.None;

        internal static void SetDisplay(VisualElement e, bool shown) {
            var d = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (e.style.display != d) {
                e.style.display = d;
            }
        }

        /// <summary>要素が縦に使っている高さ(上下の余白を含む)。まだ配置されていなければ 0。</summary>
        internal static float OuterHeight(VisualElement e) {
            float h = e != null ? e.layout.height : 0f;
            if (float.IsNaN(h) || h <= 0f) {
                return 0f;
            }
            h += e.resolvedStyle.marginTop + e.resolvedStyle.marginBottom;
            return float.IsNaN(h) ? 0f : h;
        }

        internal static HelpBoxMessageType ToHelpBoxType(MessageType type) {
            switch (type) {
                case MessageType.Info:
                    return HelpBoxMessageType.Info;
                case MessageType.Warning:
                    return HelpBoxMessageType.Warning;
                case MessageType.Error:
                    return HelpBoxMessageType.Error;
                default:
                    return HelpBoxMessageType.None;
            }
        }
    }
}
