// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 小数のスライダー(UI Toolkit の <see cref="Slider"/>)の値を小数 3 桁で扱う補助。ゾーンカード(ZoneCard)と加工設定
    /// (ProcessingSection)が使う。整数のスライダーは使わない。
    ///
    /// 書くとき: つまみのドラッグ・溝のクリック・矢印キーで動かした値は 3 桁に丸めて書く(IMGUI の EditorGUI.Slider はドラッグの値を
    /// 画素の細かさで丸めていて、保存される値は 3 桁前後だった。丸めないと 0.5123457 のような値が保存され、数値欄の幅では末尾が
    /// 欠けて読めない)。数値欄に打ち込んだ値は IMGUI と同じく打ったまま書く。打ち込みかどうかは、数値欄がキーボードの
    /// フォーカスを持っているかで見分ける(数値欄の FocusIn から FocusOut まで。2022.3 と Unity 6 で、数値欄からつまみへ移ると
    /// 数値欄に FocusOut が届き、打った値は FocusOut より前に書かれることを確かめた。2026-12-11)。
    ///
    /// 見せるとき(<see cref="Show"/>): 保存値を 3 桁へ丸めて写す。丸めるのは見た目だけで、自動調整などが書いた桁の長い値は、
    /// 利用者が触らない限り変えない。数値欄に打っている間は、保存値がこの欄が最後に見た値(写した値か、自分が書いた値)のままなら
    /// 写さない(数値欄は 1 文字ごとに値を書き、読めない打ちかけの文字では書かない。どちらも打ちかけの文字を書き換えない)。外から
    /// 変わったとき(元に戻す・自動調整・MCP の書き込み)は打っている間でも写す。
    /// </summary>
    internal sealed class RoundedSliderInput {
        // 丸める桁(小数 3 桁)。数値欄の幅に収まり、0〜1 の範囲で 1000 段あれば足りる(IMGUI の丸めと同じくらい)。
        private const float Scale = 1000f;

        private readonly Slider _slider;
        private readonly TextField _input;
        private bool _typing;
        // この欄が最後に見た保存値(Show で写した値か、自分が書いた値。まだ無ければ NaN。NaN はどの値とも等しくない)。
        private float _lastSeen = float.NaN;

        /// <summary>
        /// <paramref name="slider"/> の値の変化を <paramref name="write"/> へ渡す(ドラッグなどは 3 桁に丸めて、打ち込みはそのまま)。
        /// 数値欄(<c>showInputField</c>)を出してから呼ぶ。
        /// </summary>
        internal RoundedSliderInput(Slider slider, System.Action<float> write) {
            _slider = slider;
            var input = _input = slider.Q<TextField>(className: BaseSlider<float>.textFieldClassName);
            if (input != null) {
                // 数値欄の中の文字の要素から上がってくる。スライダーが打った値を書くのは数値欄の FocusOut の受け手(登録が先)なので、
                // こちらの FocusOut はその後に来る。
                input.RegisterCallback<FocusInEvent>(_ => _typing = true);
                input.RegisterCallback<FocusOutEvent>(_ => _typing = false);
            }
            slider.RegisterValueChangedCallback(e => {
                if (e.target != slider) {
                    return;
                }
                float v = e.newValue;
                if (!_typing) {
                    v = Round(v, slider.lowValue, slider.highValue);
                    if (v != e.newValue) {
                        slider.SetValueWithoutNotify(v);
                    }
                }
                _lastSeen = v;
                write(v);
            });
        }

        /// <summary>保存値を 3 桁へ丸めて写す(打っている間で、保存値がこの欄が最後に見た値のままなら写さない)。</summary>
        internal void Show(float stored) {
            if (_typing && stored == _lastSeen) {
                return;
            }
            _lastSeen = stored;
            float shown = Round(stored, _slider.lowValue, _slider.highValue);
            if (_slider.value != shown) {
                _slider.SetValueWithoutNotify(shown);
            }
            // 数値欄にフォーカスがある間は、スライダーが数値欄の文字を書き換えない(2022.3・Unity 6 とも)。外から変わった値を
            // 見せるため、文字もここで書く(打ちかけの文字は捨てる。フォーカスを外しても書き戻さない)。
            if (_typing && _input != null) {
                string text = shown.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (_input.value != text) {
                    _input.SetValueWithoutNotify(text);
                }
            }
        }

        /// <summary>小数 3 桁へ丸めて範囲に収める。</summary>
        internal static float Round(float v, float min, float max) {
            return Mathf.Clamp(Mathf.Round(v * Scale) / Scale, min, max);
        }
    }
}
