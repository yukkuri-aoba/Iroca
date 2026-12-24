// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// ジョブ(自動調整・書き出し)の間、欄を押せなくする。操作はすぐ止め、灰色にするのは少し待ってから
    /// (<see cref="IrocaWindow.JobVisualsShown"/>)。同じ画像の 2 回目からの自動調整は 0.3 秒もかからず終わるので、すぐ灰色にすると、
    /// スポイトのクリックのたびにウィンドウ全体が一瞬だけ薄くなって戻った(2026-12-24 に実測)。
    ///
    /// UI Toolkit の灰色は、無効にした要素のうちいちばん外側の 1 つに付く不透明度(unity-disabled)。待つ間はそこをインラインの値で
    /// 打ち消す。欄を止めると、欄の中で前から無効だった要素(まだ使えないボタンなど)の灰色は外れるので、その分は同じ薄さを付けて保つ。
    /// </summary>
    internal static class JobBlock {
        // 灰色を待っている欄と、薄さを保つために値を付けた中の要素。欄はウィンドウの要素の木と一緒に作り直されるので、欄に持たせる。
        private sealed class Held {
            public readonly List<VisualElement> inner = new List<VisualElement>();
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, Held> s_held =
            new System.Runtime.CompilerServices.ConditionalWeakTable<VisualElement, Held>();

        /// <summary>
        /// 欄を今の状態に合わせる(前と同じなら触らない)。
        /// </summary>
        /// <param name="section">止める欄。</param>
        /// <param name="enabled">押せるか。</param>
        /// <param name="holdLook">無効でも、まだ灰色にしないか(<see cref="Pending"/>)。</param>
        public static void Apply(VisualElement section, bool enabled, bool holdLook) {
            if (section == null) {
                return;
            }
            bool hold = !enabled && holdLook;
            bool held = s_held.TryGetValue(section, out var state);
            if (hold && !held) {
                // 止める前に、中で前から無効だった要素の薄さを読む(止めると、外側の 1 つだけに付け替わる)。
                state = new Held();
                if (section.enabledSelf) {
                    Collect(section, state.inner);
                }
                s_held.Add(section, state);
                section.style.opacity = 1f;
            } else if (!hold && held) {
                foreach (var e in state.inner) {
                    e.style.opacity = StyleKeyword.Null;
                }
                section.style.opacity = StyleKeyword.Null;
                s_held.Remove(section);
            }
            if (section.enabledSelf != enabled) {
                section.SetEnabled(enabled);
            }
        }

        /// <summary>ジョブ中で、まだ灰色にしないか。</summary>
        public static bool Pending(IrocaWindow host) => host != null && host.IsJobBlockingUI && !host.JobVisualsShown;

        private static void Collect(VisualElement parent, List<VisualElement> found) {
            int n = parent.hierarchy.childCount;
            for (int i = 0; i < n; i++) {
                var e = parent.hierarchy[i];
                if (e.enabledSelf) {
                    Collect(e, found);
                    continue;
                }
                float opacity = e.resolvedStyle.opacity;
                if (opacity < 1f) {
                    e.style.opacity = opacity;
                    found.Add(e);
                }
            }
        }
    }
}
