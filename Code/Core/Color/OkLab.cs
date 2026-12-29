// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// sRGB と OkLab の変換。再着色の中核(<see cref="PixelProcessor"/>)と、自動化の手がかり
    /// (<c>TextureColorSummary</c>)が同じ式を使う(0.4.0 の 3-5 で PixelProcessor から切り出した)。
    /// </summary>
    internal static class OkLab {
        // ───────────── OkLab 知覚色空間ヘルパー (リング除去の中核) ─────────────
        // リング(ドーナツ)の根本原因は「HSV の V/S は知覚的でないため、S/V を保持して
        // 色相だけ変えると元の単調な輝度 falloff が変換先の色の輝度応答で非単調化する」こと。
        // OkLab で L(知覚明度)を保持し彩度(a,b)を sample→target の線形写像で移すことで、
        // 明度構造を完全保存しリング・白部サイズ変化・ベタ塗りを構造的に排除する。
        //
        // パフォーマンス(P1-3): 再着色ホットループは画素あたり ~9 回の Mathf.Pow を呼んでいた
        // (Pow は乗算の数十倍コスト)。Pow を以下で置換する:
        //  - SrgbToLinear: 入力が byte/255 の 256 通りしかない per-pixel 経路は 256 エントリ LUT で
        //    厳密置換(s_srgbToLinearLut)。任意 float 入力(ゾーン定数)は従来どおり Pow。
        //  - Cbrt: Mathf.Pow(x,1/3) は cbrt の近似。MathF.Cbrt へ置換すると精度が上がり、
        //    かつ Pow を除去できる。
        //  - LinearToSrgb: 出力は byte に量子化されるため LUT+線形補間で視覚的に無損失に置換。
        private const int LinToSrgbLutSize = 4096;
        private static readonly float[] s_srgbToLinearLut = BuildSrgbToLinearLut();
        private static readonly float[] s_linearToSrgbLut = BuildLinearToSrgbLut();

        private static float[] BuildSrgbToLinearLut() {
            var lut = new float[256];
            for (int i = 0; i < 256; i++) {
                lut[i] = SrgbToLinear((float)(i / 255f));
            }
            return lut;
        }

        private static float[] BuildLinearToSrgbLut() {
            // インデックス k は線形値 k/LinToSrgbLutSize に対応。線形補間用に末尾 +1 エントリ。
            var lut = new float[LinToSrgbLutSize + 1];
            for (int k = 0; k <= LinToSrgbLutSize; k++) {
                lut[k] = LinearToSrgbExact((float)((float)k / LinToSrgbLutSize));
            }
            return lut;
        }

        private static float SrgbToLinear(float c) {
            c = Mathf.Clamp01(c);
            return c <= 0.04045f ? (float)(c / 12.92f) : Mathf.Pow((float)((float)(c + 0.055f) / 1.055f), 2.4f);
        }

        private static float LinearToSrgbExact(float c) {
            c = Mathf.Clamp01(c);
            return c <= 0.0031308f ? (float)(c * 12.92f) : (float)((float)(1.055f * Mathf.Pow(c, 1f / 2.4f)) - 0.055f);
        }

        private static float LinearToSrgb(float c) {
            if (c <= 0f) {
                return 0f;
            }
            if (c >= 1f) {
                return 1f;
            }
            float f = (float)(c * LinToSrgbLutSize);
            int k = (int)f;                 // c<1 なので 0..LinToSrgbLutSize-1
            float frac = (float)(f - k);
            float a = s_linearToSrgbLut[k];
            return (float)(a + (float)((float)(s_linearToSrgbLut[k + 1] - a) * frac));
        }

        private static float Cbrt(float x) {
            // MathF.Cbrt は負値も正しく扱い、Mathf.Pow(x,1/3) より高精度。
            return MathF.Cbrt(x);
        }

        private static void OklabFromLinear(float lr, float lg, float lb,
            out float L, out float a, out float bb) {
            float l = (float)((float)((float)(0.4122214708f * lr) + (float)(0.5363325363f * lg)) + (float)(0.0514459929f * lb));
            float m = (float)((float)((float)(0.2119034982f * lr) + (float)(0.6806995451f * lg)) + (float)(0.1073969566f * lb));
            float s = (float)((float)((float)(0.0883024619f * lr) + (float)(0.2817188376f * lg)) + (float)(0.6299787005f * lb));
            float l_ = Cbrt(l), m_ = Cbrt(m), s_ = Cbrt(s);
            L = (float)((float)((float)(0.2104542553f * l_) + (float)(0.7936177850f * m_)) - (float)(0.0040720468f * s_));
            a = (float)((float)((float)(1.9779984951f * l_) - (float)(2.4285922050f * m_)) + (float)(0.4505937099f * s_));
            bb = (float)((float)((float)(0.0259040371f * l_) + (float)(0.7827717662f * m_)) - (float)(0.8086757660f * s_));
        }

        // 任意 float 入力版(ゾーン定数: sample/target 色)。
        internal static void RgbToOklab(float r, float g, float b,
            out float L, out float a, out float bb) {
            OklabFromLinear(SrgbToLinear(r), SrgbToLinear(g), SrgbToLinear(b), out L, out a, out bb);
        }

        // byte 入力版(per-pixel 経路)。SrgbToLinear を 256 エントリ LUT で厳密に表引きする。
        internal static void RgbToOklab(byte r, byte g, byte b,
            out float L, out float a, out float bb) {
            OklabFromLinear(s_srgbToLinearLut[r], s_srgbToLinearLut[g], s_srgbToLinearLut[b],
                out L, out a, out bb);
        }

        /// <summary>
        /// 画素 (cx, cy) の周り(半径 radius の正方形、画像の端で切る)の RGB のチャンネルごとの中央値を OkLab にする。
        /// px は w*h 画素。クリックした所の色を、縁取り・ノイズの 1 画素に当たっても地色で取るのに使う(AI 提案の
        /// 離れた塊を外す段 SamMaskRefine.DropForeignComponents と、「ここも塗る」の絞り込み PaintHereNarrowing)。
        /// </summary>
        internal static unsafe void MedianAround(Color32* px, int w, int h, int cx, int cy, int radius,
            out float L, out float a, out float b) {
            int xa = Mathf.Max(0, cx - radius), xb = Mathf.Min(w - 1, cx + radius);
            int ya = Mathf.Max(0, cy - radius), yb = Mathf.Min(h - 1, cy + radius);
            int n = (xb - xa + 1) * (yb - ya + 1);
            var rs = new byte[n];
            var gs = new byte[n];
            var bs = new byte[n];
            int i = 0;
            for (int y = ya; y <= yb; y++) {
                for (int x = xa; x <= xb; x++) {
                    var c = px[(long)y * w + x];
                    rs[i] = c.r; gs[i] = c.g; bs[i] = c.b;
                    i++;
                }
            }
            Array.Sort(rs);
            Array.Sort(gs);
            Array.Sort(bs);
            RgbToOklab(rs[n / 2], gs[n / 2], bs[n / 2], out L, out a, out b);
        }

        // OkLab → 線形 sRGB(切り詰めなし)。範囲の判定と変換で同じ値を使うために分けてある。
        private static void OklabToLinear(float L, float a, float b,
            out float lr, out float lg, out float lb) {
            float l_ = (float)((float)(L + (float)(0.3963377774f * a)) + (float)(0.2158037573f * b));
            float m_ = (float)((float)(L - (float)(0.1055613458f * a)) - (float)(0.0638541728f * b));
            float s_ = (float)((float)(L - (float)(0.0894841775f * a)) - (float)(1.2914855480f * b));
            float l = (float)((float)(l_ * l_) * l_), m = (float)((float)(m_ * m_) * m_), s = (float)((float)(s_ * s_) * s_);
            lr = (float)((float)((float)(+4.0767416621f * l) - (float)(3.3077115913f * m)) + (float)(0.2309699292f * s));
            lg = (float)((float)((float)(-1.2684380046f * l) + (float)(2.6097574011f * m)) - (float)(0.3413193965f * s));
            lb = (float)((float)((float)(-0.0041960863f * l) - (float)(0.7034186147f * m)) + (float)(1.7076147010f * s));
        }

        internal static void OklabToRgb(float L, float a, float b,
            out float r, out float g, out float bb) {
            OklabToLinear(L, a, b, out float lr, out float lg, out float lb);
            r = LinearToSrgb(lr);
            g = LinearToSrgb(lg);
            bb = LinearToSrgb(lb);
        }

        // 色域写像(2026-10-23): sRGB の範囲(線形で 0..1)を超える OkLab の色を、明度 L と色相(a:b の向き)を
        // 保ったまま彩度(a, b の大きさ)だけ縮めて範囲に収める。チャンネルごとに 0..1 へ切り詰めると、はみ出した
        // チャンネルだけが削られて色相と明度がずれる(明るい純色の明部が隣の色相へ転び、明るさも変わる)。明度と
        // 色相を固定して彩度を下げるのは色域写像の標準のやり方で、範囲内の色は今までとビット単位で同じ。
        // 範囲の判定は線形の値で行う(LinearToSrgb は 0..1 に切り詰めるので、sRGB に直した後では範囲外を見分け
        // られない)。L が 0..1 なら a = b = 0(灰)は必ず範囲内なので、縮める率は 0..1 の二分探索で必ず見つかる。
        private const float GamutEps = 1e-4f;      // 線形値の丸め誤差として範囲内に数える幅
        private const int GamutBisectSteps = 14;   // 縮める率の分解能 1/16384(8 ビットの出力には十分)

        private static bool InLinearGamut(float lr, float lg, float lb, float low)
            => lr >= low && lr <= 1f + GamutEps
            && lg >= low && lg <= 1f + GamutEps
            && lb >= low && lb <= 1f + GamutEps;

        // scaled(新しい選択): 下の端の許容を L³ に比例させる。線形の値は L の 3 乗で小さくなるので、固定の幅だと暗い色ほど許容が相対的に広い。青の色相は
        // 範囲の境をほとんど沿うように走り、許容の広さで縮める率が大きく変わるので、暗い布を青く塗った濃淡に、元に無い段や 1 画素幅の線が出る。
        internal static void OklabToRgbInGamut(float L, float a, float b,
            out float r, out float g, out float bb, bool scaled = false) {
            OklabToLinear(L, a, b, out float lr, out float lg, out float lb);
            float low = scaled ? (float)((float)((float)(-GamutEps * L) * L) * L) : -GamutEps;
            if (!InLinearGamut(lr, lg, lb, low)) {
                float lo = 0f, hi = 1f;
                for (int it = 0; it < GamutBisectSteps; it++) {
                    float k = (float)((float)(lo + hi) * 0.5f);
                    OklabToLinear(L, (float)(a * k), (float)(b * k), out float tr, out float tg, out float tb);
                    if (InLinearGamut(tr, tg, tb, low)) {
                        lo = k;
                    } else {
                        hi = k;
                    }
                }
                OklabToLinear(L, (float)(a * lo), (float)(b * lo), out lr, out lg, out lb);
            }
            r = LinearToSrgb(lr);
            g = LinearToSrgb(lg);
            bb = LinearToSrgb(lb);
        }
    }
}
