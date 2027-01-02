// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Linq;
using UnityEngine;

namespace Iroca {
    // 布に描いた文字や線で囲まれた所の、明るさの基準の自己検査(--regionselftest)。
    internal static partial class Harness {
        /// <summary>
        /// 紺の地の上の灰色の布(1024 角の x 100〜900・y 200〜800)。左の明るい所(225)から右の暗い所(105)へなだらかに変わり、暗い所に、紺の線で 1 文字だけ描いてある(中心 (780, 480))。
        /// shape = 文字の形(O = 円の輪・D = 四角の輪・A = 三角の輪。無ければ文字を描かない)、stroke = 線の太さ、inner = 輪の中の明るさ(0 なら、まわりの布と同じ)。
        /// </summary>
        private static Color32[] ClothWithLetter(char shape, int stroke, int inner, out bool[] inside) {
            const int N = 1024, X = 780, Y = 480, R = 44;
            var px = new Color32[N * N];
            inside = new bool[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, dx = x - X, dy = y - Y;
                // 輪の外側の縁からの深さ(負 = 外)。
                float depth = shape == 'O' ? R - Mathf.Sqrt(dx * dx + dy * dy) : shape == 'D' ? R - Math.Max(Math.Abs(dx), Math.Abs(dy)) : shape == 'A' ? Math.Min(dy + R, (R - dy - 2f * Math.Abs(dx)) / 2.236f) : -1f;
                inside[i] = depth >= stroke + 3;       // 線のにじみを避けた、輪の中
                int level = 225 - Mathf.RoundToInt(120f * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((x - 250) / 400f)));
                level = depth >= stroke && inner > 0 ? inner : level;
                px[i] = x < 100 || x >= 900 || y < 200 || y >= 800 || (depth >= 0f && depth < stroke) ? new Color32(34, 44, 82, 255) : new Color32((byte)level, (byte)level, (byte)level, 255);
            }
            return px;
        }

        // 輪の中は、まわりの布と同じ布: 文字を描いても、輪の中の色は、描かないときと変わらない。輪の中だけを別の部品と数えると、そこだけが塗り先の明るさまで持ち上がって、薄く見える。
        private static void CheckClothInsideMarks(Action<bool, string> check) {
            const int N = 1024;
            Color32[] Paint(Color32[] px, int x = 160, int y = 480) => PaintByMaterial(px, N, N, PressAt(px, N, N, x, y));
            int Apart(Color32[] a, Color32[] b, bool[] where) => Enumerable.Range(0, a.Length).Where(i => where[i]).Max(i => Math.Max(Math.Abs(a[i].r - b[i].r), Math.Max(Math.Abs(a[i].g - b[i].g), Math.Abs(a[i].b - b[i].b))));
            Color32[] plain = Paint(ClothWithLetter(' ', 0, 0, out _));
            foreach ((char shape, int stroke) in new[] { ('O', 2), ('O', 4), ('O', 8), ('D', 3), ('A', 5) }) {
                Color32[] art = ClothWithLetter(shape, stroke, 0, out bool[] inside), done = Paint(art);
                int off = Apart(done, plain, inside);
                check(off <= 3, $"布の文字: 輪の中は、まわりの布と同じ色に塗る({shape}・線の太さ {stroke}: 文字の無い布との差 {off} 階調)");
                for (int t = 1; stroke == 4 && t < 4; t++) {
                    int x = (t & 2) != 0 ? N - 1 - 160 : 160, y = (t & 1) != 0 ? N - 1 - 480 : 480;
                    bool same = FlipOrient(Paint(FlipOrient(art, N, N, t), x, y), N, N, t).SequenceEqual(done);
                    check(same, $"布の文字: 絵の向き({t})を変えても、同じ色に塗る");
                }
            }
            // 輪の中の明るさが違う(別の部品を縁取った)なら、つながない: 太い輪で離したときと同じ。
            Color32[] thin = Paint(ClothWithLetter('O', 4, 190, out _)), thick = Paint(ClothWithLetter('O', 20, 190, out bool[] core));
            check(Apart(thin, thick, core) <= 3, $"布の文字: 輪の中の明るさが違えば、別の部品のまま(太い輪で離したときとの差 {Apart(thin, thick, core)} 階調)");
        }
    }
}
