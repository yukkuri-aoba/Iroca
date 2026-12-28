// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 元の色と変更先の色の帯(ゾーンのカードのいちばん上)。左右の半分のどこを押しても、Unity の色を選ぶウィンドウが開く。
    ///
    /// 色を選ぶ動きは標準の ColorField のまま使う。ただし 2022.3 の ColorField は中が IMGUI で、USS では大きさも見た目も変えられず、角の丸みにも
    /// 不透明度にも従わない。そこで、縦に引き伸ばした欄を内側へ 2px 控えて下に敷き、上に載せた色の面(<see cref="ColorBandFill"/>)で隠す
    /// (面は押せないので、押すのは下の欄に届く)。角は、切り抜き(縁がなめらかにならない)ではなく、面ごとの丸みで作る。
    /// </summary>
    internal sealed class ColorBand : VisualElement {
        public const string UssClass = "iroca-color-band";

        public readonly Half Source, Target;

        public ColorBand(string sourceName, string targetName, Action<Color> setSource, Action<Color> setTarget) {
            AddToClassList(UssClass);
            Source = new Half("--source", sourceName, setSource);
            Target = new Half("--target", targetName, setTarget);
            Add(Source);
            Add(Target);
        }

        internal sealed class Half : VisualElement {
            private readonly ColorField _field;
            private readonly ColorBandFill _fill;
            private readonly Label _label;
            private Color _shown;
            private bool _set;

            public Half(string side, string fieldName, Action<Color> write) {
                AddToClassList(UssClass + "__half");
                // 色の α はどこでも使っていないので、透明度の帯を出さない。HDR も出さない。
                _field = new ColorField { name = fieldName, showEyeDropper = false, showAlpha = false, hdr = false };
                _field.AddToClassList(UssClass + "__field");
                _field.RegisterValueChangedCallback(e => {
                    // 中の IMGUI は、描いただけでも 8 ビットに丸めた値を返すことがある。同じ色なら触ったことにしない。
                    if (e.target == _field && !(_set && ((Color32)e.newValue).Equals((Color32)_shown))) {
                        write(e.newValue);
                    }
                });
                Add(_field);
                // 角の丸い面は細かい三角形に分けて描かれ、継ぎ目の 1 画素から下の欄が透ける。未設定の間は欄が白く目立つので、角の無い板で隠す。
                var back = new VisualElement { pickingMode = PickingMode.Ignore };
                back.AddToClassList(UssClass + "__back");
                Add(back);
                _fill = new ColorBandFill(UssClass + "__fill");
                _fill.AddToClassList(UssClass + "__fill" + side);
                Add(_fill);
                _label = new Label { pickingMode = PickingMode.Ignore };
                _label.AddToClassList(UssClass + "__label");
                Add(_label);
            }

            /// <summary>色を写す(前と同じなら触らない)。<paramref name="set"/> = 色を決めてあるか(まだなら地の色の面にして、そう書く)。</summary>
            public void Show(string label, Color color, bool set, string tooltip) {
                _shown = color;
                _set = set;
                if (_field.value != color) {
                    _field.SetValueWithoutNotify(color);
                }
                ZoneCard.SetTooltip(_field, tooltip);
                ZoneCard.SetText(_label, set ? label : string.Format(Localization.BandColorNotSetFormat, label));
                ZoneCard.SetClass(this, UssClass + "__half--empty", !set);
                if (set) {
                    _fill.Show(color);
                } else {
                    _fill.Clear();
                }
            }
        }
    }
}
