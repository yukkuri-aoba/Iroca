// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    // スポイトの場所と色から、押した領域・素材を決める所。小さい領域(縁・点)は、色の近い隣の大きい領域へ寄せる。
    internal sealed unsafe partial class MaterialMap {
        // これより小さい領域(縁・点)をクリックしたら、色の近い隣の大きい領域へ移る。
        internal const int AnchorArea = 64;
        // 「色の近い隣」の OkLab の距離。
        internal const double AnchorNear = 0.05;
        // 移る回数の上限。
        internal const int AnchorHops = 3;
        // スポイト色がクリックの素材の色と言えるか(その素材のどこかの領域との OkLab の距離)。
        internal const double SampleOnMaterial = 0.03;

        /// <summary>小さな領域(縁・点)をクリックしたら、色の近い隣のいちばん大きい領域へ移す(地色への正規化)。</summary>
        public int AnchorRegion(int home)
        {
            RegionInfo* table = _regions.Regions;
            int r = home;
            for (int hop = 0; hop < AnchorHops; hop++)
            {
                if (table[r].Area >= AnchorArea) return r;
                int start = _neighborStart[r], end = _neighborStart[r + 1];
                if (start == end) return r;
                int bestNear = 0, bestAny = 0;
                for (int k = start; k < end; k++)
                {
                    int nb = _neighbors[k];
                    if (bestAny == 0 || table[nb].Area > table[bestAny].Area) bestAny = nb;
                    double dL = _lab[nb * 3] - _lab[r * 3], da = _lab[nb * 3 + 1] - _lab[r * 3 + 1], db = _lab[nb * 3 + 2] - _lab[r * 3 + 2];
                    if (dL * dL + da * da + db * db <= AnchorNear * AnchorNear
                        && (bestNear == 0 || table[nb].Area > table[bestNear].Area))
                        bestNear = nb;
                }
                // 色の近い隣が無く、隣の領域が 1 つだけ(平らな地に引いた細い線・小さな島)なら、縁ではなくそれ自身の色のもの。
                // 縁は 2 つ以上の領域の間にあるので、地色へ移す(1 つの地の上の線を地へ移すと、線の色を選べない)。
                if (bestNear == 0 && end - start == 1) return r;
                int best = bestNear != 0 ? bestNear : bestAny;
                if (table[best].Area <= table[r].Area) return r;
                r = best;
            }
            return r;
        }

        private double DistanceTo(int r, double L, double a, double b)
        {
            double dL = _lab[r * 3] - L, da = _lab[r * 3 + 1] - a, db = _lab[r * 3 + 2] - b;
            return Math.Sqrt(dL * dL + da * da + db * db);
        }

        // 領域の色が、指定された色の濃淡と言えるか: 色みの差が 2 色の鮮やかさの平均より小さく(灰色とのへだたりより互いに近い。どちらも淡い色なら、目で近いと見える幅まで)、
        // 明度の差が素材の明度の余裕に収まる。
        private bool IsVariantOf(int r, double L, double a, double b) {
            double ra = _lab[r * 3 + 1], rb = _lab[r * 3 + 2];
            double apart = Math.Sqrt((ra - a) * (ra - a) + (rb - b) * (rb - b)), vivid = (Math.Sqrt(ra * ra + rb * rb) + Math.Sqrt(a * a + b * b)) / 2.0;
            return apart <= Math.Max(SampleOnMaterial, vivid) && Math.Abs(_lab[r * 3] - L) <= TubeLightMargin;
        }

        // 色がいちばん近い領域(縁や点を基準にしないよう、大きい領域の中から。無ければ全部から)。placed は、絵の中の位置を持つ色か。位置を持たない色(JSON・自動化から
        // 色だけを渡したゾーン)は絵に無いことがあるので、その色の濃淡と言える領域(IsVariantOf)の中から選び、1 つも無ければ 0(何も選ばない)。
        private int NearestRegion(double L, double a, double b, bool placed)
        {
            RegionInfo* table = _regions.Regions;
            int best = 0, bestAny = 0;
            double bestDist = double.MaxValue, bestAnyDist = double.MaxValue;
            for (int r = 1; r <= _regions.RegionCount; r++)
            {
                if (!placed && !IsVariantOf(r, L, a, b)) {
                    continue;
                }
                double d = DistanceTo(r, L, a, b);
                if (d < bestAnyDist) { bestAnyDist = d; bestAny = r; }
                if (table[r].Area >= AnchorArea && d < bestDist) { bestDist = d; best = r; }
            }
            // 大きい領域にスポイト色の素材が無く、小さい領域がスポイト色そのもの(細い線・小さな島)なら、その小さい領域。
            if (best != 0 && bestAny != best && bestDist > SampleOnMaterial && bestAnyDist <= SampleOnMaterial) return bestAny;
            return best != 0 ? best : bestAny;
        }

        private int HomeRegionOfUv(UnityEngine.Vector2 uv, int w, int h)
        {
            PreviewCoords.UvToPixel(uv.x, uv.y, w, h, out int x, out int y);
            return _regions.Labels[y * w + x];
        }

        // 領域 home が、余白か、余白へほとんどにじんだ縁かもしれないか: 余白とひと続きの面の中の、余白と同じ素材で、地の色に近い領域か、面の中の余白と同じ素材の領域に接し、色が近い、芯の無い領域。
        // 面の中でも、余白と別の素材の所(余白へ消えるリボンの濃い所など)と、地の色から離れた所(白い布の、広くて濃い陰など)は、布。
        private bool MayBeMargin(int home) {
            bool Pale(int r) => _marginFace[r] && MaterialOfRegion[r] == MaterialOfRegion[_marginGround];
            if (_marginFace == null || (Pale(home) && DistanceTo(home, _lab[_marginGround * 3], _lab[_marginGround * 3 + 1], _lab[_marginGround * 3 + 2]) <= AnchorNear)) {
                return _marginFace != null;
            }
            for (int k = _neighborStart[home]; !_regions.Regions[home].HasCore && k < _neighborStart[home + 1]; k++) {
                int nb = _neighbors[k];
                if (Pale(nb) && DistanceTo(nb, _lab[home * 3], _lab[home * 3 + 1], _lab[home * 3 + 2]) <= AnchorNear) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>ゾーンで押した領域: スポイトの位置の領域。位置が無ければ(色を数値で決めたゾーンなど)、スポイト色にいちばん近い領域。無ければ 0。</summary>
        internal int PressedRegion(ColorZone zone, int w, int h) {
            if (zone.HasSampleUV) {
                return Math.Max(0, HomeRegionOfSample(zone.sampleColor, zone.sampleUV, w, h));
            }
            OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float L, out float a, out float b);
            return Math.Max(0, NearestRegion(L, a, b, false));
        }

        // スポイトの位置の領域。布の縁の、余白の色へほとんどにじんだ画素は、余白と同じ領域か、色が余白に近い細い領域に入る。余白はアバターに写らないので、余白の色そのものでない画素を押して、
        // すぐ隣に部品があるなら、その部品(いくつもあれば、いちばん大きい領域)を押したとみなす。押した色が余白の色なら、余白と地続きの布かもしれないので、そのまま。
        private int HomeRegionOfSample(UnityEngine.Color color, UnityEngine.Vector2 uv, int w, int h) => HomeRegionOfSample(color, uv, w, h, out _);

        // beside は、余白から隣の部品へ寄せたか。
        private int HomeRegionOfSample(UnityEngine.Color color, UnityEngine.Vector2 uv, int w, int h, out bool beside) {
            beside = false;
            int home = HomeRegionOfUv(uv, w, h);
            if (!MayBeMargin(home)) {
                return home;
            }
            RegionInfo ground = _regions.Regions[_marginGround == 0 ? home : _marginGround];
            if (Math.Max(Math.Abs((float)((float)(color.r * 255f) - ground.R)), Math.Max(Math.Abs((float)((float)(color.g * 255f) - ground.G)), Math.Abs((float)((float)(color.b * 255f) - ground.B)))) <= RegionMap.BackgroundStep + 0.5f) {
                return home;
            }
            PreviewCoords.UvToPixel(uv.x, uv.y, w, h, out int x, out int y);
            int part = 0;
            for (int yy = Math.Max(0, y - RegionMap.MixtureWindowRadius); yy <= Math.Min(h - 1, y + RegionMap.MixtureWindowRadius); yy++) {
                for (int xx = Math.Max(0, x - RegionMap.MixtureWindowRadius); xx <= Math.Min(w - 1, x + RegionMap.MixtureWindowRadius); xx++) {
                    int near = _regions.Labels[yy * w + xx];
                    if (near > 0 && near != home && !_marginFace[near] && (part == 0 || _regions.Regions[near].Area > _regions.Regions[part].Area)) {
                        part = near;
                    }
                }
            }
            // 寄せた先(小さな片なら、その隣の広い領域)が、余白とひと続きの面の中なら、余白と同じ色の布のしわなので、寄せない。
            beside = part > 0 && !_marginFace[AnchorRegion(part)];
            return beside ? part : home;
        }

        /// <summary>
        /// スポイト色の素材。スポイト位置があり、その場所の素材がスポイト色を含むならそれ(<see cref="RegionOfSample"/>。同じ色の別の素材と迷わない)。
        /// そうでなければ色がいちばん近い領域の素材(スポイト位置が無いゾーン、自動調整が地色へ置き換えたゾーン)。
        /// </summary>
        internal int MaterialOfColor(UnityEngine.Color color, bool hasUv, UnityEngine.Vector2 uv, int w, int h) {
            int region = RegionOfColor(color, hasUv, uv, w, h);
            return region > 0 ? MaterialOfRegion[region] : 0;
        }

        // スポイト色の素材を決める領域。
        private int RegionOfColor(UnityEngine.Color color, bool hasUv, UnityEngine.Vector2 uv, int w, int h) {
            OkLab.RgbToOklab(color.r, color.g, color.b, out float L, out float a, out float b);
            if (hasUv)
            {
                int home = HomeRegionOfSample(color, uv, w, h, out bool beside);
                // 余白から寄せたときのスポイト色は、余白へにじんだ色なので、部品の色とは比べない。
                int at = beside ? AnchorRegion(home) : RegionOfSample(home, L, a, b);
                if (at > 0) {
                    return at;
                }
            }
            return NearestRegion(L, a, b, hasUv);
        }

        // スポイトの位置 home が指す領域。縁や点なら、寄せた先(AnchorRegion)。寄せた先の素材にスポイト色が無ければ、押した領域そのもの(細い線・小さな点)。どちらの素材にも無ければ 0。
        private int RegionOfSample(int home, double L, double a, double b) {
            if (home <= 0) {
                return 0;
            }
            int anchor = AnchorRegion(home);
            if (HasColor(MaterialOfRegion[anchor], L, a, b)) {
                return anchor;
            }
            return HasColor(MaterialOfRegion[home], L, a, b) ? home : 0;
        }

        private bool HasColor(int material, double L, double a, double b) {
            for (int r = 1; r <= _regions.RegionCount; r++) {
                if (MaterialOfRegion[r] == material && DistanceTo(r, L, a, b) <= SampleOnMaterial) {
                    return true;
                }
            }
            return false;
        }

        // 素材を決めるときと同じ領域(RegionOfSample)。決まらなければ、寄せた先。スポイトの位置が無ければ 0。
        private int SampleRegion(ColorZone zone, int w, int h) {
            int home = zone.HasSampleUV ? HomeRegionOfSample(zone.sampleColor, zone.sampleUV, w, h) : 0;
            if (home <= 0) {
                return 0;
            }
            OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float L, out float a, out float b);
            int at = RegionOfSample(home, L, a, b);
            return at > 0 ? at : AnchorRegion(home);
        }
    }
}
