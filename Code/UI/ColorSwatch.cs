// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 色の欄(ゾーンのカードの「元の色」「変更先」)。どこを押しても、Unity の色を選ぶウィンドウが開く。
    ///
    /// 色を選ぶ動きは標準の ColorField のまま使う。ただし 2022.3 の ColorField は中が IMGUI で、USS では高さも見た目も変えられず、角の丸みにも
    /// 不透明度にも従わない。そこで、欄を内側へ 2px 控えて下に敷き、上に載せた色の面で隠す(面は押せないので、押すのは下の欄に届く)。
    /// </summary>
    internal sealed class ColorSwatch : VisualElement {
        public const string UssClass = "iroca-swatch";

        private readonly ColorField _field;
        private readonly VisualElement _fill;
        private readonly Label _note;
        private Color _shown;
        private bool _set;

        public ColorSwatch(string fieldName, Action<Color> write) {
            AddToClassList(UssClass);
            // 色の α はどこでも使っていないので、透明度の帯を出さない。HDR も出さない。Unity 純正のスポイト(画面の色を取る)も出さない: 色を
            // 取るのは、実テクスチャの画素を読む独自のスポイトに一本化している(純正のものはガンマ空間の画面の色を読むので精度が劣る)。
            _field = new ColorField { name = fieldName, showEyeDropper = false, showAlpha = false, hdr = false };
            _field.AddToClassList(UssClass + "__field");
            _field.RegisterValueChangedCallback(e => {
                // 中の IMGUI は、描いただけでも 8 ビットに丸めた値を返すことがある。同じ色なら触ったことにしない。
                if (e.target == _field && !(_set && ((Color32)e.newValue).Equals((Color32)_shown))) {
                    write(e.newValue);
                }
            });
            Add(_field);
            // 角の丸い面は細かい三角形に分けて描かれ、継ぎ目の 1 画素から下の欄が透ける。角の無い板で隠す。
            Add(Cover("__back"));
            _fill = Cover("__fill");
            Add(_fill);
            _note = new Label { pickingMode = PickingMode.Ignore };
            _note.AddToClassList(UssClass + "__note");
            Add(_note);
        }

        private static VisualElement Cover(string part) {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.AddToClassList(UssClass + part);
            return e;
        }

        /// <summary>色を写す(前と同じなら触らない)。<paramref name="set"/> = 色を決めてあるか(まだなら地の色の面にして、そう書く)。</summary>
        public void Show(Color color, bool set, string tooltip) {
            if (_field.value != color) {
                _field.SetValueWithoutNotify(color);
            }
            ZoneCard.SetTooltip(_field, tooltip);
            ZoneCard.SetText(_note, Localization.ColorNotSet);
            NoticeView.SetDisplay(_note, !set);
            if (_set != set || _shown != color) {
                Color opaque = color;
                opaque.a = 1f;
                _fill.style.backgroundColor = set ? new StyleColor(opaque) : new StyleColor(StyleKeyword.Null);
            }
            _shown = color;
            _set = set;
        }
    }
}
