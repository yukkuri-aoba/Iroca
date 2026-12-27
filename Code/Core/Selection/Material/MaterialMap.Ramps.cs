// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // 塗る面と塗らない面の境が、グラデーションの途中に来た所を、画素ごとの割合で塗る升にする所。
    internal sealed unsafe partial class MaterialMap {
        // 階調の途中とみる領域の厚みの上限(境のところのぼけの幅との比)。これを超えて厚い領域は、もう面(AddRamps)。
        internal const double FadeGrowth = 3.0;
        // 階調の途中とみる境の、薄い方の領域の厚みの上限(境のぼけの幅との比)。階調の途中なら 1 前後、色の近い 2 つの部品が隣り合うだけなら 10 以上(AddRamps)。
        internal const double BlurThickness = 6.0;
        // 階調の途中に来た境の、両側それぞれの、割合の升にする領域の層の数と、割合をならす回数(AddRamps)。領域 1 つの色の幅は RegionMap.DefaultWidthMax まで。
        internal const int RampLayers = 6;

        // 塗る面と塗らない面の境が、なだらかに続く色の途中に来た所(毛先だけ色の付いた髪・2 色の間で変わる布など)は、境の両側の領域を、画素ごとの割合で塗る升にする。
        // 途中のどこで塗り終えても、元に無い境ができるため。割合は、塗る側 1・塗らない側 0 から始めて、なだらかに続く隣との平均を RampLayers 回取り、境の近くだけをなめらかにつなぐ
        // (両側の面の色を結ぶ線は引かないので、広い面の無い、色が 2 方向以上に変わるグラデーションでも効く)。画素の割合は、領域ごとに、隣の値に合わせた色の 1 次式で決める。
        private Tint AddRamps(bool[] selected, Tint result, MaterialTrace trace, bool[] margin, int pressed) {
            int n = selected.Length;
            if (_neighbors.Length == 0) {
                return result;
            }
            using var scratch = new WorkScratch();
            // 割合が伝わる接触か(隣の一覧と同じ並び)・割合を動かさない領域・境のところの厚み(0 = 升にしない領域)。
            bool* open = scratch.Bool(_neighbors.Length, clear: true), deep = scratch.Bool(n, clear: true);
            double* width = scratch.Double(n, clear: true);
            List<int> ramp = FindRamps(selected, result, margin, open, deep, width, scratch);
            if (ramp.Count == 0) {
                return result;
            }
            // 押した所は、指定した色にする(境のすぐそばや、塗る領域が 1 つだけの所を押しても、薄くしない)。
            deep[pressed] |= selected[pressed];
            double* share = scratch.Double(n, clear: false), next = scratch.Double(ramp.Count, clear: false);
            foreach (int r in ramp) {
                share[r] = selected[r] ? 1.0 : 0.0;
            }
            for (int step = 0; step < RampLayers; step++) {
                for (int i = 0; i < ramp.Count; i++) {
                    int r = ramp[i];
                    next[i] = share[r];
                    if (deep[r]) {
                        continue;
                    }
                    double contact = 0.0, moved = 0.0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        contact += _neighborContact[k];
                        moved += open[k] ? _neighborContact[k] * (ShareBeside(r, _neighbors[k], selected, result, width, share, out _, out _, out _) - share[r]) : 0.0;
                    }
                    // 動く速さ: 境のところの厚みと同じ大きさの正方形の領域で半分。細い領域は隣にすぐ追い付き、広い領域はゆっくり動く。
                    double pace = contact * width[r] / (4.0 * _regions.Regions[r].Area);
                    next[i] += pace / (1.0 + pace) * moved / contact;
                }
                for (int i = 0; i < ramp.Count; i++) {
                    share[ramp[i]] = next[i];
                }
            }
            // 式が全部決まってから升にする(先に升にすると、隣の式から見た割合が変わる)。
            var cells = new List<(int region, TintCell cell)>();
            foreach (int r in ramp) {
                if (TrySlope(r, selected, result, open, width, share, out TintCell cell)) {
                    cells.Add((r, cell));
                }
            }
            foreach (var (r, cell) in cells) {
                result ??= new Tint(n);
                result.Set(r, cell);
                trace?.Enter(r, MaterialStage.Tint, MaterialReason.TintSoft);
            }
            return result;
        }

        // 階調の途中の境と、その両側 RampLayers 層までの領域を探す。open・deep・width を書く。戻り値は升にする領域(境に近い層から)。
        // 階調の途中の境 = 接触の過半がなだらかで、薄い方の領域の厚み(面積 ÷ 接触)が、境のぼけの幅(色の差 ÷ 1 画素あたりの段)の BlurThickness 倍まで。色の近い 2 つの部品が
        // 隣り合うだけの所(淡い桃色の布と白い布など)は、数画素で変わり切って両側とも厚いので、入らない。
        // 厚みが境のところの FadeGrowth 倍を超える領域は、もう面(髪との境が数画素ぼけた先の、広い肌など)なので、動かさない。
        private List<int> FindRamps(bool[] selected, Tint result, bool[] margin, bool* open, bool* deep, double* width, WorkScratch scratch) {
            int n = selected.Length;
            RegionInfo* table = _regions.Regions;
            RegionAdjacency* pairs = _regions.Adjacency;
            int pairCount = _regions.AdjacencyCount;
            bool Free(int r) => (result == null || !result.IsOn(r)) && (margin == null || !margin[r]) && (_background == null || !_background[r]);
            bool Crosses(int k, out int own, out int other) {
                (own, other) = selected[pairs[k].A] ? (pairs[k].A, pairs[k].B) : (pairs[k].B, pairs[k].A);
                return selected[own] != selected[other] && Free(own) && Free(other);
            }
            // 面の組ごとの境。過半がなだらかな組だけを見る(JPEG のにじみなどで、はっきりした輪郭のどこか 1 辺がなだらかになっただけの所を、階調の途中とみなさない)。
            int[] face = Faces.FaceOfRegion;
            var borders = new Dictionary<(int own, int other), (double soft, double contact)>();
            double* across = scratch.Double(n, clear: true);    // 境の向こう側との、なだらかな接触の長さ
            for (int k = 0; k < pairCount; k++) {
                if (Crosses(k, out int own, out int other)) {
                    across[own] += pairs[k].SoftContact;
                    across[other] += pairs[k].SoftContact;
                    borders.TryGetValue((face[own], face[other]), out var b);
                    borders[(face[own], face[other])] = (b.soft + pairs[k].SoftContact, b.contact + pairs[k].Contact);
                }
            }
            double* fits = scratch.Double(n, clear: true);      // そのうち、階調の途中で、厚みも向こう側と合う長さ
            int* fill = scratch.Int(n, clear: false);
            for (int r = 0; r < n; r++) {
                fill[r] = _neighborStart[r];
            }
            for (int k = 0; k < pairCount; k++) {
                int a = pairs[k].A, b = pairs[k].B, atA = fill[a]++, atB = fill[b]++;     // 隣の一覧(コンストラクター)と同じ並び
                double soft = pairs[k].SoftContact;
                if (soft < RegionMap.MajorityShare * pairs[k].Contact || !Inside(a) || !Inside(b)) {
                    continue;
                }
                if (Crosses(k, out int inner, out int outer)) {
                    var border = borders[(face[inner], face[outer])];
                    if (border.soft < RegionMap.MajorityShare * border.contact) {
                        continue;
                    }
                    double thin = Math.Min(table[a].Area, table[b].Area) / soft;
                    double apart = Math.Max(Math.Abs(table[a].R - table[b].R), Math.Max(Math.Abs(table[a].G - table[b].G), Math.Abs(table[a].B - table[b].B)));
                    if (thin * pairs[k].StepSum > BlurThickness * apart * soft) {
                        // 元の絵では見えない境で直接つながる 2 つの広い面(差の小さい階調)は、割合は動かさず、境の色のところだけを移り変わりにする。
                        if (pairs[k].UnseenContact >= SoftMergeContact * pairs[k].Contact) {
                            open[atA] = open[atB] = deep[a] = deep[b] = true;
                        }
                        continue;
                    }
                    Meet(a, b);
                    Meet(b, a);
                    void Meet(int r, int beyond) {
                        if (table[r].Area / across[r] <= FadeGrowth * table[beyond].Area / soft) {
                            fits[r] += soft;
                            width[r] += thin * soft;
                        }
                    }
                }
                open[atA] = open[atB] = true;
            }
            bool Inside(int r) => (margin == null || !margin[r]) && (_background == null || !_background[r]);
            // 境に接する層。厚みは、接触の過半で合えばよい(1 画素の細い隣や、角だけで接する広い面 1 つで決めない)。
            var ramp = new List<int>();
            int* layer = scratch.Int(n, clear: true);
            for (int r = 1; r < n; r++) {
                if (fits[r] > 0.0 && fits[r] >= RegionMap.MajorityShare * across[r]) {
                    width[r] /= fits[r];
                    layer[r] = 1;
                    ramp.Add(r);
                } else {
                    width[r] = 0.0;
                }
            }
            for (int depth = 1, first = 0; depth < RampLayers; depth++) {
                int end = ramp.Count;
                for (int i = first; i < end; i++) {
                    int near = ramp[i];
                    for (int j = _neighborStart[near]; j < _neighborStart[near + 1]; j++) {
                        int r = _neighbors[j];
                        if (layer[r] != 0 || selected[r] != selected[near] || !open[j] || !Free(r)) {
                            continue;
                        }
                        layer[r] = -1;      // 1 度だけ見る
                        double contact = 0.0, sum = 0.0;
                        for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                            int nb = _neighbors[k];
                            if (layer[nb] == depth && selected[nb] == selected[r] && open[k]) {
                                contact += _neighborContact[k];
                                sum += _neighborContact[k] * width[nb];
                            }
                        }
                        if (table[r].Area <= FadeGrowth * sum) {
                            layer[r] = depth + 1;
                            width[r] = sum / contact;       // 比べる相手は、いつも境のところの厚み(足し込むと、少しずつ厚くなって面まで入る)
                            ramp.Add(r);
                        }
                    }
                }
                first = end;
            }
            // 見えない境でつながる広い面。割合は動かさない(階調の途中として、もう入っている領域は別)。
            foreach (int r in ramp) {
                deep[r] = false;
            }
            for (int r = 1; r < n; r++) {
                if (deep[r] && layer[r] <= 0) {
                    width[r] = table[r].Area;
                    ramp.Add(r);
                }
            }
            return ramp;
        }

        // 領域 r から見た、隣 nb の割合と、その割合になる色(r の色との差)。升にしない隣は、2 つの領域の色の真ん中に置く(境で割合が 1・0 に着く)。
        private double ShareBeside(int r, int nb, bool[] selected, Tint result, double* width, double* share, out double red, out double green, out double blue) {
            RegionInfo* table = _regions.Regions;
            bool moves = width[nb] > 0.0;
            double reach = moves ? 1.0 : 0.5;
            red = reach * (table[nb].R - table[r].R);
            green = reach * (table[nb].G - table[r].G);
            blue = reach * (table[nb].B - table[r].B);
            return moves ? share[nb]
                : result != null && result.IsOn(nb) ? result.CellOf(nb).ShareOf(new UnityEngine.Color32((byte)(table[r].R + red), (byte)(table[r].G + green), (byte)(table[r].B + blue), 255))
                : selected[nb] ? 1.0 : 0.0;
        }

        // 領域 r の割合の 1 次式。傾きは、隣の割合に、接触の長さで重みを付けた最小二乗で合わせる。領域の色の範囲のどこでも割合が元のまま(塗る側で 1・塗らない側で 0)なら偽。
        private bool TrySlope(int r, bool[] selected, Tint result, bool* open, double* width, double* share, out TintCell cell) {
            RegionInfo own = _regions.Regions[r];
            double xx = 0.0, xy = 0.0, xz = 0.0, yy = 0.0, yz = 0.0, zz = 0.0, bx = 0.0, by = 0.0, bz = 0.0;
            for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                if (!open[k]) {
                    continue;
                }
                double w = _neighborContact[k], d = w * (ShareBeside(r, _neighbors[k], selected, result, width, share, out double x, out double y, out double z) - share[r]);
                xx += w * x * x;
                xy += w * x * y;
                xz += w * x * z;
                yy += w * y * y;
                yz += w * y * z;
                zz += w * z * z;
                bx += d * x;
                by += d * y;
                bz += d * z;
            }
            // 色が 1 方向・2 方向にしか変わらない所でも解けるように、対角に小さな値を足す(変わらない方向の傾きは 0 になる)。
            double guard = TubeGuard * (xx + yy + zz);
            xx += guard;
            yy += guard;
            zz += guard;
            double cx = yy * zz - yz * yz, cy = xz * yz - xy * zz, cz = xy * yz - xz * yy, det = xx * cx + xy * cy + xz * cz;
            double red = 0.0, green = 0.0, blue = 0.0;
            if (det > 0.0) {
                red = (bx * cx + by * cy + bz * cz) / det;
                green = (bx * cy + by * (xx * zz - xz * xz) + bz * (xy * xz - xx * yz)) / det;
                blue = (bx * cz + by * (xy * xz - xx * yz) + bz * (xx * yy - xy * xy)) / det;
            }
            double at = share[r] - (red * own.R + green * own.G + blue * own.B), low = at, high = at;
            Cover(red, 0);
            Cover(green, 8);
            Cover(blue, 16);
            void Cover(double slope, int shift) {
                double min = slope * ((own.BoxMin >> shift) & 255), max = slope * ((own.BoxMax >> shift) & 255);
                low += Math.Min(min, max);
                high += Math.Max(min, max);
            }
            cell = TintCell.Slope(red, green, blue, at);
            return selected[r] ? low < 1.0 : high > 0.0;
        }

        private bool[] _openRegion;

        /// <summary>領域が、画像の端か見えない画素(α = 0)に触れているか。最初に使うときに 1 度だけ求める(領域の数の配列)。</summary>
        private bool[] OpenRegions() {
            if (_openRegion != null) return _openRegion;
            int w = _regions.Width, h = _regions.Height, n = _regions.RegionCount;
            int* labels = _regions.Labels;
            var open = new bool[n + 1];
            // どの行も true を書くだけなので、行の順にも、同じ領域へ同時に書くことにも依らない。
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                for (int x = 0; x < w; x++) {
                    int r = labels[y * w + x];
                    if (r <= 0 || open[r]) continue;
                    if (x == 0 || y == 0 || x == w - 1 || y == h - 1
                        || labels[y * w + x - 1] <= 0 || labels[y * w + x + 1] <= 0 || labels[(y - 1) * w + x] <= 0 || labels[(y + 1) * w + x] <= 0) {
                        open[r] = true;
                    }
                }
            });
            _openRegion = open;
            return open;
        }
    }
}
