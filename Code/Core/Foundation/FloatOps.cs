// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 1 演算ごとに float へ丸める計算。Unity 2022.3 の Mono は float の式の途中を倍精度のまま次の演算へ渡し、.NET(テストの
    /// ハーネス)は 1 演算ごとに float へ丸める。同じソースでも、同点やしきい値ちょうどの判定が割れて、テストで確かめた絵と利用者の
    /// 絵が変わる。明示の (float) は Mono でも丸めるので、コアの float の式はどれも 1 演算ごとに (float) を書く
    /// (scripts/float-check が、書いていない所を見つける)。
    /// <para>
    /// ここにあるのは、中で演算を重ねる UnityEngine の関数の代わり。演算の並びは同じなので、.NET での結果は 1 ビットも違わない。
    /// </para>
    /// </summary>
    internal static class FloatOps {
        /// <summary><c>Mathf.Lerp</c> の代わり。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float Lerp(float a, float b, float t) => (float)(a + (float)((float)(b - a) * Mathf.Clamp01(t)));

        /// <summary><c>Color32.Lerp</c> の代わり。</summary>
        internal static Color32 Lerp(Color32 a, Color32 b, float t) {
            t = Mathf.Clamp01(t);
            return new Color32(Mix(a.r, b.r, t), Mix(a.g, b.g, t), Mix(a.b, b.b, t), Mix(a.a, b.a, t));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte Mix(byte a, byte b, float t) => (byte)(float)(a + (float)((b - a) * t));

        /// <summary><c>Color.RGBToHSV</c> の代わり(六角錐の HSV。色相は 0〜1)。</summary>
        internal static void RgbToHsv(Color c, out float h, out float s, out float v) {
            // いちばん強い成分から測った色相の位置(赤 0・緑 2・青 4)と、残りの 2 成分の差
            float low, across, sector;
            if (c.b > c.g && c.b > c.r) {
                v = c.b;
                low = c.r > c.g ? c.g : c.r;
                across = (float)(c.r - c.g);
                sector = 4f;
            } else if (c.g > c.r) {
                v = c.g;
                low = c.b > c.r ? c.r : c.b;
                across = (float)(c.b - c.r);
                sector = 2f;
            } else {
                v = c.r;
                low = c.g > c.b ? c.b : c.g;
                across = (float)(c.g - c.b);
                sector = 0f;
            }
            if (v == 0f) {
                h = 0f;
                s = 0f;
                return;
            }
            float range = (float)(v - low);
            if (range != 0f) {
                s = (float)(range / v);
                h = (float)(sector + (float)(across / range));
            } else {
                s = 0f;
                h = (float)(sector + across);
            }
            h = (float)(h / 6);
            if (h < 0f) {
                h = (float)(h + 1f);
            }
        }
    }
}
