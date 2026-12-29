// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// 領域(<see cref="RegionMap"/>)を「面」にまとめた地図。面は、輪郭の無い一続きの中の、1 つの色のまとまり。
    /// 色の幅(管)や素材の境で選ぶと、輪郭の無い布の途中で塗りが切れたり、2 つの色の移り変わりの途中だけが塗られたりする。
    /// 元の絵に無い境を作らないよう、塗る・塗らないは面ごとに、選ばれた画素の過半でそろえる(<see cref="MaterialMap.AlignWithinFaces"/>)。
    /// ただし、そろえると同じ色のほかの面と食い違って、かえってまだらになる面(<see cref="CausesMottle"/>)は、もっと細かく分けてからそろえる(<see cref="RefineFaces"/>)。
    /// 分け方は 3 段で、2 と 3 は素材を分ける段(<see cref="MaterialMap"/>)と同じ見方を、一続きの中だけで行う:
    /// <list type="number">
    /// <item>接する境の過半がなだらか(<see cref="RegionAdjacency.SoftContact"/>)な領域を全部つなぐ。背景の領域は、つながずにそれぞれ単独の面にする。</item>
    /// <item>色の平面の分布の山で分ける。移り変わりの途中の色は画素が少ないので、たいてい自分の山を持たずに、どちらかの色の面に入る。
    ///   隣り合う山は、間の鞍が低い方の山の <see cref="ColorValleyRatio"/> 倍以上なら 1 つにする。</item>
    /// <item>明度の分布の深い谷で分ける(白い布と黒い部品が、ぼけた境でつながっていても分かれる)。
    ///   谷の間の画素が多い所は、ぼけた輪郭ではなく 1 つの階調なので分けない(<see cref="MaterialMap.LightGradientShare"/>)。</item>
    /// </list>
    /// 分け方に領域の番号を使わないので、番号の付き方・画像の向きに依らない。テクスチャごとに 1 回作り、持つ配列は領域の数の大きさだけ。
    /// </summary>
    internal sealed unsafe class FaceMap {
        // 色の平面の隣り合う山を分けるときの、間の鞍の高さ(低い方の山との比)の上限。
        internal const double ColorValleyRatio = 0.5;
        // 面の中をもっと細かく分けるとき(RefineFaces)の、色の山の間の鞍と明度の谷の高さ(低い方の山との比)の上限。これより浅いくぼみは、領域の色の刻みで出来るものとみて分けない。
        internal const double FineValleyRatio = 0.85;
        // まだらと切れ目の釣り合い: 切れ目の 1 辺を、画像の長い方の辺のこの割合の幅のまだらと同じ重さに数える。
        internal const double CutWidthShare = 1.0 / 144.0;

        /// <summary>面の数(番号は 1〜Count。面に入る領域の番号の最小の順)。</summary>
        public readonly int Count;
        /// <summary>領域の番号 → 面の番号。添字 0(透明)は 0。</summary>
        public readonly int[] FaceOfRegion;
        private readonly RegionMap _regions;
        // 面の中を、色の平面の分布の山と明度の分布の谷の、浅い物でも分けて、さらに離れた所どうしを別にした部分の番号(1〜_partCount。面をまたがない)。
        private readonly int[] _partOfRegion;
        private readonly int _partCount;
        /// <summary><see cref="RefineFaces"/> の番号の上限。</summary>
        internal int UnitCount => Count + _partCount;
        // 同じ色とみなす升(色の平面と明度を、素材を分ける段のぼかしの幅で区切る)と面の組。背景の領域は組 0(数えない)。
        private readonly int[] _pairOfRegion, _faceOfPair, _colorOfPair;
        private readonly long[] _areaOfPair, _areaOfColor;
        // 島(背景で区切られた、ひとつながりの領域。UV の 1 枚の布など。透明な所に続く色も伝う)と、同じ色とみなす升の組。背景の領域は組 0(数えない)。
        private readonly int[] _islandColorOfRegion;
        private readonly long[] _areaOfIslandColor;

        /// <summary>
        /// colorCell は領域ごとの色の平面のマスの番号(1 辺 side マス)、colorKernel はマスを単位にしたぼかしの重み(標準偏差 colorSigma マス)、
        /// lightBin は領域ごとの明度のマス(0〜<see cref="MaterialMap.LightBins"/> − 1)。colorOfRegion は領域ごとの、同じ色とみなす升の番号(<see cref="CausesMottle"/>)。
        /// </summary>
        internal FaceMap(RegionMap regions, bool[] background, int[] colorCell, int side, double colorSigma, int[] lightBin, long[] colorOfRegion) {
            _regions = regions;
            int[] face = Join(regions, background, null, RegionMap.MajorityShare, out int count);
            face = Split(face, ref count, SplitByColor(face, count, colorCell, side, colorSigma, ColorValleyRatio));
            face = Split(face, ref count, SplitByLight(face, count, lightBin, false));
            FaceOfRegion = face;
            Count = count;
            int[] part = Split(face, ref count, SplitByColor(face, count, colorCell, side, colorSigma, FineValleyRatio));
            part = Split(part, ref count, SplitByLight(part, count, lightBin, true));
            _partOfRegion = Join(regions, background, part, RegionMap.MajorityShare, out _partCount);
            int[] island = Join(regions, background, null, 0.0, out _);

            _pairOfRegion = new int[face.Length];
            _islandColorOfRegion = new int[face.Length];
            var colors = new Dictionary<long, int>();
            var pairs = new Dictionary<long, int>();
            var islandColors = new Dictionary<long, int>();
            var faceOfPair = new List<int> { 0 };
            var colorOfPair = new List<int> { 0 };
            for (int r = 1; r < face.Length; r++) {
                if (background != null && background[r]) {
                    continue;
                }
                if (!colors.TryGetValue(colorOfRegion[r], out int color)) {
                    colors.Add(colorOfRegion[r], color = colors.Count + 1);
                }
                long key = ((long)face[r] << 32) | (uint)color;
                if (!pairs.TryGetValue(key, out int pair)) {
                    pairs.Add(key, pair = pairs.Count + 1);
                    faceOfPair.Add(face[r]);
                    colorOfPair.Add(color);
                }
                _pairOfRegion[r] = pair;
                key = ((long)island[r] << 32) | (uint)color;
                if (!islandColors.TryGetValue(key, out int islandColor)) {
                    islandColors.Add(key, islandColor = islandColors.Count + 1);
                }
                _islandColorOfRegion[r] = islandColor;
            }
            _faceOfPair = faceOfPair.ToArray();
            _colorOfPair = colorOfPair.ToArray();
            _areaOfPair = PairArea(null);
            _areaOfColor = ColorArea(_areaOfPair, colors.Count);
            _areaOfIslandColor = IslandColorArea(null, islandColors.Count);
        }

        // 島と色の組ごとの、選ばれた画素の数(selected が null なら全部)。
        private long[] IslandColorArea(bool[] selected, int count) {
            var area = new long[count + 1];
            for (int r = 1; r < _islandColorOfRegion.Length; r++) {
                if (_islandColorOfRegion[r] > 0 && (selected == null || selected[r])) {
                    area[_islandColorOfRegion[r]] += _regions.Regions[r].Area;
                }
            }
            return area;
        }

        // 領域ごとに、同じ島の同じ色の選ばれた画素の過半に印があるか。
        internal bool[] MostlyMarked(bool[] marked, bool[] selected) {
            int count = _areaOfIslandColor.Length - 1;
            var both = new bool[selected.Length];
            for (int r = 1; r < both.Length; r++) {
                both[r] = marked[r] && selected[r];
            }
            long[] of = IslandColorArea(both, count), all = IslandColorArea(selected, count);
            var mostly = new bool[selected.Length];
            for (int r = 1; r < mostly.Length; r++) {
                int color = _islandColorOfRegion[r];
                mostly[r] = color > 0 && of[color] > (float)(RegionMap.MajorityShare * all[color]);
            }
            return mostly;
        }

        // 組ごとの、選ばれた画素の数(selected が null なら全部)。
        private long[] PairArea(bool[] selected) {
            var area = new long[_faceOfPair.Length];
            for (int r = 1; r < _pairOfRegion.Length; r++) {
                if (_pairOfRegion[r] > 0 && (selected == null || selected[r])) {
                    area[_pairOfRegion[r]] += _regions.Regions[r].Area;
                }
            }
            return area;
        }

        private long[] ColorArea(long[] areaOfPair, int colors) {
            var area = new long[colors + 1];
            for (int p = 1; p < areaOfPair.Length; p++) {
                area[_colorOfPair[p]] += areaOfPair[p];
            }
            return area;
        }

        /// <summary>
        /// 面ごとに、塗る・塗らないを paint(面の番号 → 塗るか)へそろえると、減る切れ目よりも増えるまだらの方が目立つか。
        /// <list type="bullet">
        /// <item>切れ目: 面の中の、なだらかに接する領域どうしで、塗る・塗らないが分かれている辺の数。そろえると 0 になる。</item>
        /// <item>まだら: 向きを変える画素のうち、面の外にある同じ色の画素と食い違うようになる数(そろうようになる数は引く)。
        ///   相手はいつも、そろえる前の選択で数えるので、面を見る順に依らない。面の外の同じ色が面の中より少なければ、その比で軽く数える。</item>
        /// </list>
        /// </summary>
        internal bool[] CausesMottle(bool[] selected, bool[] paint) {
            long[] onOfPair = PairArea(selected);
            long[] onOfColor = ColorArea(onOfPair, _areaOfColor.Length - 1);
            var mottle = new long[Count + 1];
            for (int p = 1; p < _faceOfPair.Length; p++) {
                long area = _areaOfPair[p], turned = (paint[_faceOfPair[p]] ? area : 0) - onOfPair[p];
                long outside = _areaOfColor[_colorOfPair[p]] - area;
                if (turned == 0 || outside == 0) {
                    continue;
                }
                double painted = (onOfColor[_colorOfPair[p]] - onOfPair[p]) / (double)outside;
                // 組ごとに画素の数へ丸めてから足す(足す順で結果が変わらない)。
                mottle[_faceOfPair[p]] += (long)Math.Round(Math.Min(1.0, outside / (double)area) * turned * (1.0 - 2.0 * painted));
            }
            var cut = new long[Count + 1];
            RegionAdjacency* pairs = _regions.Adjacency;
            for (int k = 0; k < _regions.AdjacencyCount; k++) {
                int a = pairs[k].A, b = pairs[k].B;
                if (selected[a] != selected[b] && FaceOfRegion[a] == FaceOfRegion[b]) {
                    cut[FaceOfRegion[a]] += pairs[k].SoftContact;
                }
            }
            double width = CutWidthShare * Math.Max(_regions.Width, _regions.Height);
            var causes = new bool[Count + 1];
            for (int f = 1; f <= Count; f++) {
                causes[f] = mottle[f] > width * cut[f];
            }
            return causes;
        }

        /// <summary>
        /// 領域ごとの、塗る・塗らないをそろえる単位の番号(1〜<see cref="UnitCount"/>。使わない番号もあり、領域の数を超えることもある)。refine(面の番号 → 印)の付いた面は、
        /// 中を、色と明度の分布の浅い谷(<see cref="FineValleyRatio"/>)でも分け、なだらかにつながっていない所どうしも別にした部分を 1 つずつの単位にし、ほかは面のまま。
        /// 離れた所を別にするのは、同じ部分に入っていても、色の少し違う離れた部品を巻き込まないため(そろえて消える切れ目も、間には無い)。
        /// </summary>
        internal int[] RefineFaces(bool[] refine) {
            var unit = new int[FaceOfRegion.Length];
            for (int r = 1; r < unit.Length; r++) {
                unit[r] = refine[FaceOfRegion[r]] ? Count + _partOfRegion[r] : FaceOfRegion[r];
            }
            return unit;
        }

        /// <summary>
        /// 塗った色と同じ色なのに残っている片を探す(柄の線に囲まれて、布から切り離された地の色など)。
        /// 片は、選ばれていない領域のうち、同じ面の中でなだらかにつながったもの。次の 2 つを満たす片を、丸ごと足してよい片とする:
        /// <list type="bullet">
        /// <item>片の画素の過半が、同じ島(背景で区切られたひとつながり)の中でその色の画素の過半が選ばれている色。</item>
        /// <item>足して消えるまだら(同じ色の画素 − 違う色の画素)が、増える切れ目より重い(<see cref="CutWidthShare"/>。切れ目が減るなら、いつも満たす)。</item>
        /// </list>
        /// 島をまたがないので、余白で離れた別の部品へは広がらない。戻り値は領域ごとの、足してよい片の中の同じ色の画素の割合(足さない領域は 0)。
        /// </summary>
        internal float[] SameColorLeftovers(bool[] selected) {
            int n = _regions.RegionCount;
            var parent = new int[n + 1];
            for (int r = 0; r <= n; r++) {
                parent[r] = r;
            }
            bool Left(int r) => !selected[r] && _islandColorOfRegion[r] > 0;
            RegionAdjacency* pairs = _regions.Adjacency;
            for (int k = 0; k < _regions.AdjacencyCount; k++) {
                int a = pairs[k].A, b = pairs[k].B;
                if (pairs[k].SoftContact >= MaterialMap.SoftEdgesMin && Left(a) && Left(b) && FaceOfRegion[a] == FaceOfRegion[b]) {
                    a = Find(parent, a);
                    b = Find(parent, b);
                    parent[Math.Max(a, b)] = Math.Min(a, b);
                }
            }
            // 片の番号(根の領域の番号。片でない領域は 0)。
            var piece = new int[n + 1];
            for (int r = 1; r <= n; r++) {
                piece[r] = Left(r) ? Find(parent, r) : 0;
            }
            long[] area = new long[n + 1], same = new long[n + 1];
            long[] on = IslandColorArea(selected, _areaOfIslandColor.Length - 1);
            for (int r = 1; r <= n; r++) {
                int color = _islandColorOfRegion[r];
                if (piece[r] > 0) {
                    area[piece[r]] += _regions.Regions[r].Area;
                    same[piece[r]] += on[color] > (float)(RegionMap.MajorityShare * _areaOfIslandColor[color]) ? _regions.Regions[r].Area : 0;
                }
            }
            // 足す片どうしの境には切れ目ができないので、色の条件を満たす片を全部足したとして数え、切れ目に見合わない片を外す。外れる片が無くなるまで繰り返す(外す順に依らない)。
            var add = new bool[n + 1];
            for (int p = 1; p <= n; p++) {
                add[p] = 2 * same[p] > area[p];
            }
            double width = CutWidthShare * Math.Max(_regions.Width, _regions.Height);
            var cut = new long[n + 1];
            for (bool changed = true; changed;) {
                Array.Clear(cut, 0, cut.Length);
                for (int k = 0; k < _regions.AdjacencyCount; k++) {
                    int a = pairs[k].A, b = pairs[k].B, pieceA = piece[a], pieceB = piece[b];
                    if (_islandColorOfRegion[a] == 0 || _islandColorOfRegion[b] == 0 || pieceA == pieceB) {
                        continue;
                    }
                    // 塗る側との切れ目は消え、塗らない側との間には新しくできる。
                    cut[pieceA] += selected[b] || add[pieceB] ? -pairs[k].SoftContact : pairs[k].SoftContact;
                    cut[pieceB] += selected[a] || add[pieceA] ? -pairs[k].SoftContact : pairs[k].SoftContact;
                }
                changed = false;
                for (int p = 1; p <= n; p++) {
                    if (add[p] && 2 * same[p] - area[p] < width * cut[p]) {
                        add[p] = false;
                        changed = true;
                    }
                }
            }
            var share = new float[n + 1];
            for (int r = 1; r <= n; r++) {
                if (add[piece[r]]) {
                    share[r] = (float)(same[piece[r]] / (double)area[piece[r]]);
                }
            }
            return share;
        }

        // 接する境のうち、なだらかな割合が softShare 以上の領域を全部つなぐ(0 なら、接していればつなぐ)。within を渡すと、その番号が同じ領域どうしだけをつなぐ。戻り値は領域ごとの番号(1〜count。入る領域の番号の最小の順)。
        private static int[] Join(RegionMap regions, bool[] background, int[] within, double softShare, out int count) {
            int n = regions.RegionCount;
            var parent = new int[n + 1];
            for (int r = 0; r <= n; r++) {
                parent[r] = r;
            }
            RegionAdjacency* pairs = regions.Adjacency;
            for (int k = 0; k < regions.AdjacencyCount; k++) {
                int a = pairs[k].A, b = pairs[k].B;
                if (pairs[k].SoftContact < softShare * pairs[k].Contact || (background != null && (background[a] || background[b])) || (within != null && within[a] != within[b])) {
                    continue;
                }
                a = Find(parent, a);
                b = Find(parent, b);
                parent[Math.Max(a, b)] = Math.Min(a, b);
            }
            // 根はまとまりの中の最小の番号なので、番号順に見れば、根が先に番号をもらう。
            var joined = new int[n + 1];
            count = 0;
            for (int r = 1; r <= n; r++) {
                int root = Find(parent, r);
                joined[r] = root == r ? ++count : joined[root];
            }
            return joined;
        }

        private static int Find(int[] parent, int r) {
            while (parent[r] != r) {
                parent[r] = parent[parent[r]];
                r = parent[r];
            }
            return r;
        }

        // 番号(1〜count)ごとに領域を番号順に並べる(数え上げの並べ替え)。番号 k の領域は members[start[k]] から members[start[k + 1] - 1] まで。
        private static void Group(int[] groupOfRegion, int count, out int[] start, out int[] members) {
            start = new int[count + 2];
            for (int r = 1; r < groupOfRegion.Length; r++) {
                start[groupOfRegion[r] + 1]++;
            }
            for (int k = 1; k <= count + 1; k++) {
                start[k] += start[k - 1];
            }
            members = new int[groupOfRegion.Length - 1];
            var fill = (int[])start.Clone();
            for (int r = 1; r < groupOfRegion.Length; r++) {
                members[fill[groupOfRegion[r]]++] = r;
            }
        }

        // 面を、面の中の何番目の部分か(part。0 から。面の中だけで通じる番号)で分け直す。戻り値は新しい番号(入る領域の番号の最小の順)。
        private static int[] Split(int[] face, ref int count, int[] part) {
            var next = new int[face.Length];
            var first = new int[count + 1];                    // 部分 0 の新しい番号
            var others = new Dictionary<long, int>();          // (面, 0 でない部分) → 新しい番号
            int faces = 0;
            for (int r = 1; r < face.Length; r++) {
                if (part[r] == 0) {
                    if (first[face[r]] == 0) {
                        first[face[r]] = ++faces;
                    }
                    next[r] = first[face[r]];
                    continue;
                }
                long key = ((long)face[r] << 32) | (uint)part[r];
                if (!others.TryGetValue(key, out int f)) {
                    others.Add(key, f = ++faces);
                }
                next[r] = f;
            }
            count = faces;
            return next;
        }

        // 色の平面の分布を見るときの作業用の配列(面の色が入る箱の大きさ。並列の 1 本ごとに使い回し、足りなくなったら倍以上に広げる)。
        private sealed class ColorScratch {
            public readonly double[] Row;
            public double[] Area = new double[0], Density;
            public int[] Peak;

            public ColorScratch(int side) {
                Row = new double[side];
            }

            public void Prepare(int size) {
                if (Area.Length < size) {
                    int length = Math.Min(Math.Max(size, Area.Length * 2), Row.Length * Row.Length);
                    Area = new double[length];
                    Density = new double[length];
                    Peak = new int[length];
                }
                Array.Clear(Area, 0, size);
            }
        }

        // 面ごとに、色の平面の分布の山で分ける。間の鞍が、低い方の山の ratio 倍以上の山は分けない。戻り値は領域ごとの部分の番号(山の頂のマスの番号 + 1。色の差し渡しが狭くて見るまでもない面は 0)。
        private int[] SplitByColor(int[] face, int count, int[] cell, int side, double sigma, double ratio) {
            Group(face, count, out int[] start, out int[] members);
            var part = new int[face.Length];
            double[] kernel = MaterialMap.GaussianKernel(sigma);
            Parallel.For(1, count + 1, CoreParallelism.Options(), () => new ColorScratch(side), (f, state, scratch) => {
                int minX = side, maxX = 0, minY = side, maxY = 0;
                for (int i = start[f]; i < start[f + 1]; i++) {
                    int c = cell[members[i]];
                    minX = Math.Min(minX, c % side);
                    maxX = Math.Max(maxX, c % side);
                    minY = Math.Min(minY, c / side);
                    maxY = Math.Max(maxY, c / side);
                }
                // 差し渡しがぼかしの幅の 2 倍以内の分布は、ぼかすと必ず山が 1 つになる。
                double spanX = maxX - minX, spanY = maxY - minY;
                if (spanX * spanX + spanY * spanY <= 4.0 * sigma * sigma) {
                    return scratch;
                }
                int w = maxX - minX + 1, h = maxY - minY + 1;
                scratch.Prepare(w * h);
                int CellAt(int r) => (cell[r] / side - minY) * w + cell[r] % side - minX;
                for (int i = start[f]; i < start[f + 1]; i++) {
                    scratch.Area[CellAt(members[i])] += _regions.Regions[members[i]].Area;
                }
                MaterialMap.Blur2D(scratch.Area, w, h, kernel, scratch.Row, scratch.Density);
                MaterialMap.ClimbToPeak(scratch.Density, w, h, scratch.Peak);
                Dictionary<int, int> joined = JoinPeaks(scratch.Density, scratch.Peak, w, h, ratio);
                for (int i = start[f]; i < start[f + 1]; i++) {
                    int peak = scratch.Peak[CellAt(members[i])];
                    part[members[i]] = Root(joined, peak) + 1;
                }
                return scratch;
            }, scratch => { });
            return part;
        }

        // 隣り合う山を、間の鞍の高い方から順につなぐ。鞍が、両側の(つないだ後の)低い方の山の ratio 倍以上なら 1 つの山。戻り値は、つながれた頂 → つないだ先の頂。
        private static Dictionary<int, int> JoinPeaks(double[] density, int[] peak, int w, int h, double ratio) {
            var saddles = new Dictionary<long, double>();      // (番号の小さい頂, 大きい頂) → 間のいちばん高い所
            void Meet(int a, int b) {
                if (peak[a] == peak[b]) {
                    return;
                }
                double height = Math.Min(density[a], density[b]);
                long key = ((long)Math.Min(peak[a], peak[b]) << 32) | (uint)Math.Max(peak[a], peak[b]);
                if (height > 0.0 && (!saddles.TryGetValue(key, out double known) || height > known)) {
                    saddles[key] = height;
                }
            }
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    int here = y * w + x;
                    if (x + 1 < w) {
                        Meet(here, here + 1);
                    }
                    if (y + 1 < h) {
                        Meet(here, here + w);
                        if (x + 1 < w) {
                            Meet(here, here + w + 1);
                        }
                        if (x > 0) {
                            Meet(here, here + w - 1);
                        }
                    }
                }
            }
            var joined = new Dictionary<int, int>();
            var highFirst = new List<KeyValuePair<long, double>>(saddles);
            highFirst.Sort((p, q) => p.Value != q.Value ? q.Value.CompareTo(p.Value) : p.Key.CompareTo(q.Key));
            foreach (KeyValuePair<long, double> saddle in highFirst) {
                int a = Root(joined, (int)(saddle.Key >> 32)), b = Root(joined, (int)(saddle.Key & 0xFFFFFFFF));
                if (a == b || saddle.Value < ratio * Math.Min(density[a], density[b])) {
                    continue;
                }
                // 根は、いつもまとまりのいちばん高い頂。
                bool keepA = density[a] != density[b] ? density[a] > density[b] : a < b;
                joined[keepA ? b : a] = keepA ? a : b;
            }
            return joined;
        }

        private static int Root(Dictionary<int, int> joined, int peak) {
            while (joined.TryGetValue(peak, out int to)) {
                peak = to;
            }
            return peak;
        }

        // 面ごとに、明度の分布の深い谷で分ける。fine なら、浅い谷(FineValleyRatio)でも、谷の間の画素が多くても分ける。戻り値は領域ごとの、谷の何番目の間か(谷の無い面は 0)。
        private int[] SplitByLight(int[] face, int count, int[] lightBin, bool fine) {
            Group(face, count, out int[] start, out int[] members);
            var part = new int[face.Length];
            double[] kernel = MaterialMap.GaussianKernel(MaterialMap.LightBandwidth * MaterialMap.LightBins);
            var light = new double[MaterialMap.LightBins];
            for (int f = 1; f <= count; f++) {
                int low = MaterialMap.LightBins, high = 0;
                for (int i = start[f]; i < start[f + 1]; i++) {
                    low = Math.Min(low, lightBin[members[i]]);
                    high = Math.Max(high, lightBin[members[i]]);
                }
                // 差し渡しがぼかしの幅の 2 倍以内の分布は、ぼかすと必ず山が 1 つになる。
                if (high - low <= 2.0 * MaterialMap.LightBandwidth * MaterialMap.LightBins) {
                    continue;
                }
                Array.Clear(light, 0, light.Length);
                for (int i = start[f]; i < start[f + 1]; i++) {
                    light[lightBin[members[i]]] += _regions.Regions[members[i]].Area;
                }
                double[] density = MaterialMap.Blur1D(light, light.Length, kernel);
                List<int> cuts = fine ? MaterialMap.ValleyCuts(density, null, FineValleyRatio) : MaterialMap.ValleyCuts(density, light);
                for (int i = start[f]; i < start[f + 1]; i++) {
                    part[members[i]] = MaterialMap.SegmentOf(cuts, lightBin[members[i]]);
                }
            }
            return part;
        }
    }
}
