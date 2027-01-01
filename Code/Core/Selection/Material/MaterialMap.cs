// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca
{
    /// <summary>
    /// 選択の再設計(T5)の L2: テクスチャの中の素材の地図。領域(<see cref="RegionMap"/>)の色の分布の谷で素材に分ける。
    /// テクスチャごとに 1 回作り、クリックは素材を 1 つ選ぶだけにする(クリックの位置で結果がぶれにくい)。
    /// <para>
    /// 「近い色」はテクスチャの中で相対的に決める(10-24 のユーザー決定)ので、幅を固定せず、そのテクスチャの色の分布に谷があるかで分ける。
    /// 面積で重みをつけるので、縁の混色(面積が小さい)は 2 つの素材の橋にならない。場所は見ない(同じ色の別部品は同じ素材)。
    /// </para>
    /// <list type="number">
    /// <item>(a, b) を明度で割り、半径だけ対数で縮めた平面で、領域の面積の分布の山に分ける。同じ素材の陰影は明度が変わっても
    ///   (a, b) / L があまり動かず、彩度の揺れは比で効くので、低彩度は細かく、高彩度は粗く見る平面になる。</item>
    /// <item>山の中を明度の分布の深い谷で分ける(白・灰・黒は同じ山に入る)。両側が輪郭の無い同じ面(<see cref="FaceMap"/>)の中で続いている所は、1 つの布の陰影なので分けない。</item>
    /// <item>白・灰・黒に近い素材と、なだらかにつながるその影をまとめる(<see cref="IsShade"/>)。白い布の影は色づくので、白と影が別の山に分かれる。
    ///   色のある布が白へ消える所(影ではなく、色が薄れるだけ)はまとめず、画素ごとの色の濃さだけ塗る(<see cref="TintRegions"/>)。</item>
    /// </list>
    /// <para>
    /// 選んだ素材は、輪郭の無い布の途中で塗りが切れないよう、面ごとに過半でそろえる(<see cref="FaceMap"/>・<see cref="AlignWithinFaces"/>)。
    /// </para>
    /// <para>
    /// 選択が、輪郭の無い階調の途中で終わる所は、領域の升目をそのまま境にせず、途中の領域を色移りの升にして、画素の色から塗る割合を決める(<see cref="TintRegions"/>)。
    /// 升の画素は選択が決めた最終の値なので、後の段(無彩の固め・色抜き・縁の混色帯・再着色の統計)は触らない・数えない。
    /// </para>
    /// <para>
    /// このファイルは地図を作る所。使う所は、スポイトの場所から素材を決める(Sample)・領域を選ぶ(Select)・平らな同じ色の扱いをそろえる(FlatColors)・AI の提案の色の管(Tube)・色移りの升(Tint)・
    /// グラデーションの途中の境(Ramps)・押した布と同じ色の台紙を塗らない所(Sheet)・自動調整(Tune)に分けて、MaterialMap.*.cs に置く。
    /// </para>
    /// </summary>
    internal sealed unsafe partial class MaterialMap
    {
        // 色の平面の半径の縮め方: r' = log(1 + r / PlaneChromaScale)。
        internal const double PlaneChromaScale = 0.01;
        // 明度で割るときの下限(黒の近くで (a, b) / L が暴れないように)。
        internal const double PlaneLightFloor = 0.1;
        // 色の平面の分布のぼかしの幅(山の細かさ)。
        internal const double PlaneBandwidth = 0.3;
        // 色の平面のマスの大きさと、平面の端(r' の上限より十分外)。
        internal const double PlaneCell = 0.05;
        internal const double PlaneExtent = 4.5;
        // 明度の分布のマスの数とぼかしの幅(明度 0〜1 に対する幅)。
        internal const int LightBins = 128;
        internal const double LightBandwidth = 0.03;
        // 谷の深さ: 谷の浅い方から順に山をつなぎ、谷が両側の(つないだ後の)山の低い方のこの割合より低い所だけで分ける。素材と面(FaceMap)の両方で使う。
        internal const double LightValleyRatio = 0.3;
        // 面だけの条件: 谷の間の画素が、両側の画素の少ない方のこの割合以上なら、ぼけた輪郭ではなく 1 つの階調なので分けない。
        internal const double LightGradientShare = 0.5;
        // 白・灰・黒に近い素材と、その影のまとめ直し: なだらかな接触の長さ / 小さい方の素材の境界の長さ がこれ以上の組。
        internal const double SoftMergeContact = 0.25;
        // 組のどちらかが、色の平面でこの半径以内(白に近い)のときだけ。色のある素材どうしはまとめない(肌と頬の赤みなど)。
        internal const double SoftMergeNeutralRadius = 0.75;
        // 色のある素材の明暗のまとめ: 暗い方の明度が、明るい方のこの割合以上(sameHue。MergeMaterials)。白・灰・黒に近い素材の影は、明度の差が 1 − この値まで(白い布の影は、明度で半分まで)。
        internal const double ShadeLightRatio = 0.5;
        // ぼかしの窓の半径(幅の何倍まで見るか)。
        internal const double KernelTruncate = 4.0;
        // 領域の間をなだらかにつなぐのに要る、なだらかな辺(隣の差が StepMax 以下)の本数の下限。1 本でもあればなだらかな接触がある。
        internal const int SoftEdgesMin = 1;

        // つまみ(zone.tolerance / 既定)が 1 を超えたら、影をまとめる条件の敷居を 1 / r に下げたときにクリックの素材とつながる素材(推移的)を足す(LadderExtra)。足した素材は管(ApplyTube・芯)の検定から外す。
        private readonly List<(int a, int b, double near)> _ladderEdges = new List<(int a, int b, double near)>();
        private int[] _rootOfSub;
        // まとめる前の素材の番号 → 色の平面の山の番号。明度の谷で分けた素材どうしは同じ山。
        private readonly List<int> _peakOfSub = new List<int> { -1 };
        // まとめる前の素材が、白・灰・黒に近いか(色の平面の半径が SoftMergeNeutralRadius 以内)。
        private bool[] _neutralSub;
        // まとめる前の素材が、隣の素材の影としてまとめた、色のある暗い方か(MergeMaterials の (2))。
        private bool[] _shadeSub;

        private readonly RegionMap _regions;
        private readonly double[] _lab;
        private readonly int[] _neighborStart;
        private readonly int[] _neighbors;
        private readonly int[] _neighborContact;
        private readonly int[] _neighborSoft;
        private readonly long _visibleArea;
        // 余白の塗りつぶしの地の領域の印(RegionMap.Background。領域の番号で引く。背景が無ければ null)。つまみで広げるときの候補と分母・白へ消える色の升・同じ色の部品をそろえる段から外し、
        // 階調の途中の境(AddRamps)では、割合の動かない端にする。素材の分布から除くのは、下の _marginFace。
        private readonly bool[] _background;
        // 背景とひと続きの面の領域の印(RegionMap.BackgroundFace。背景が無ければ null)。
        private readonly bool[] _marginFace;
        // 余白の地の、いちばん広い領域(無ければ 0)。
        private int _marginGround;
        // 面ごとの画素数(背景が無ければ null)。
        private long[] _areaOfFace;
        // 余白と同じ素材に入っていたのを、布だけの分布で決め直した領域(SettleBesideMargin。無ければ null)。
        private bool[] _besideMargin;

        /// <summary>素材の数(番号は 1〜Count)。</summary>
        public int Count { get; private set; }
        /// <summary>領域の番号 → 素材の番号。添字 0(透明)は 0。大きさは領域の数なので画素数ほど大きくならない。</summary>
        public readonly int[] MaterialOfRegion;
        /// <summary>まとめる前(<see cref="MergeMaterials"/> の前)の素材の番号。読むだけ(ハーネスの領域の表の書き出し)。</summary>
        internal int[] SubOfRegion { get; private set; }

        /// <summary>面の地図(<see cref="AlignWithinFaces"/> が使う)。</summary>
        internal FaceMap Faces { get; private set; }

        private MaterialMap(RegionMap regions, bool[] background)
        {
            _regions = regions;
            _background = background;
            _marginFace = background != null ? regions.BackgroundFace ?? background : null;
            int n = regions.RegionCount;
            MaterialOfRegion = new int[n + 1];
            _lab = new double[(n + 1) * 3];
            RegionInfo* table = regions.Regions;
            for (int r = 1; r <= n; r++)
            {
                OkLab.RgbToOklab((float)(table[r].R / 255f), (float)(table[r].G / 255f), (float)(table[r].B / 255f), out float L, out float a, out float b);
                _lab[r * 3] = L;
                _lab[r * 3 + 1] = a;
                _lab[r * 3 + 2] = b;
            }

            // 隣の一覧
            _neighborStart = new int[n + 2];
            RegionAdjacency* adjacency = regions.Adjacency;
            int pairCount = regions.AdjacencyCount;
            for (int k = 0; k < pairCount; k++)
            {
                _neighborStart[adjacency[k].A + 1]++;
                _neighborStart[adjacency[k].B + 1]++;
            }
            for (int r = 1; r <= n + 1; r++) _neighborStart[r] += _neighborStart[r - 1];
            _neighbors = new int[_neighborStart[n + 1]];
            _neighborContact = new int[_neighborStart[n + 1]];
            _neighborSoft = new int[_neighborStart[n + 1]];
            var fill = (int[])_neighborStart.Clone();
            for (int k = 0; k < pairCount; k++)
            {
                int a = adjacency[k].A, b = adjacency[k].B;
                _neighborContact[fill[a]] = adjacency[k].Contact;
                _neighborSoft[fill[a]] = adjacency[k].SoftContact;
                _neighbors[fill[a]++] = b;
                _neighborContact[fill[b]] = adjacency[k].Contact;
                _neighborSoft[fill[b]] = adjacency[k].SoftContact;
                _neighbors[fill[b]++] = a;
            }
            for (int r = 1; r <= n; r++) _visibleArea += table[r].Area;
        }

        public static MaterialMap Build(RegionMap regions, bool[] background = null)
        {
            var map = new MaterialMap(regions, background);
            var lightBin = new int[regions.RegionCount + 1];
            for (int r = 1; r < lightBin.Length; r++) {
                lightBin[r] = map.LightBin(r);
            }
            double[] planeA = new double[regions.RegionCount + 1], planeB = new double[regions.RegionCount + 1];
            int[] planeCell = map.PlaceOnPlane(planeA, planeB);
            map.Faces = new FaceMap(regions, background, planeCell, PlaneSide, PlaneBandwidth / PlaneCell, lightBin, map.SameColorCells(planeA, planeB));
            map.Divide(planeA, planeB, planeCell);
            return map;
        }

        // 領域ごとの、同じ色とみなす升の番号。升の幅は、山と谷を見るときのぼかしの幅。
        private long[] SameColorCells(double[] planeA, double[] planeB) {
            var cell = new long[planeA.Length];
            for (int r = 1; r < cell.Length; r++) {
                long a = (long)Math.Floor((planeA[r] + PlaneExtent) / PlaneBandwidth), b = (long)Math.Floor((planeB[r] + PlaneExtent) / PlaneBandwidth);
                cell[r] = (((a << 20) | b) << 20) | (long)Math.Floor(_lab[r * 3] / LightBandwidth);
            }
            return cell;
        }

        // 色の平面のマスの、1 辺の数。
        private const int PlaneSide = (int)(PlaneExtent * 2.0 / PlaneCell) + 1;

        // 領域ごとの、色の平面の座標(planeA・planeB へ書く)とマスの番号(戻り値)。
        private int[] PlaceOnPlane(double[] planeA, double[] planeB) {
            int n = _regions.RegionCount;
            var cellOfRegion = new int[n + 1];
            for (int r = 1; r <= n; r++) {
                double light = Math.Max(_lab[r * 3], PlaneLightFloor);
                double a = _lab[r * 3 + 1] / light, b = _lab[r * 3 + 2] / light;
                double radius = Math.Sqrt(a * a + b * b);
                double scale = Math.Log(1.0 + radius / PlaneChromaScale) / Math.Max(radius, 1e-9);
                planeA[r] = a * scale;
                planeB[r] = b * scale;
                int ix = Clamp((int)((planeA[r] + PlaneExtent) / PlaneCell), PlaneSide);
                int iy = Clamp((int)((planeB[r] + PlaneExtent) / PlaneCell), PlaneSide);
                cellOfRegion[r] = iy * PlaneSide + ix;
            }
            return cellOfRegion;
        }

        private void Divide(double[] planeA, double[] planeB, int[] cellOfRegion)
        {
            int n = _regions.RegionCount, cells = PlaneSide * PlaneSide;
            RegionInfo* table = _regions.Regions;

            // (1) 色の平面の山
            var hist = new double[cells];
            for (int r = 1; r <= n; r++) {
                hist[cellOfRegion[r]] += table[r].Area;
            }
            var density = new double[cells];
            Blur2D(hist, PlaneSide, PlaneSide, GaussianKernel(PlaneBandwidth / PlaneCell), new double[PlaneSide], density);
            var peak = new int[cells];
            ClimbToPeak(density, PlaneSide, PlaneSide, peak);

            // (2) 山ごとに、明度の分布の谷で分ける
            var byPeak = new Dictionary<int, List<int>>();
            for (int r = 1; r <= n; r++)
            {
                int key = peak[cellOfRegion[r]];
                if (!byPeak.TryGetValue(key, out var list)) byPeak[key] = list = new List<int>();
                list.Add(r);
            }
            var keys = new List<int>(byPeak.Keys);
            keys.Sort();
            int next = 1;
            var division = new Dictionary<int, (int first, List<int> cuts)>();   // 色の平面の山 → 素材の番号の始まりと、明度の谷
            var light1 = new double[LightBins];
            var kernel = GaussianKernel(LightBandwidth * LightBins);
            foreach (int key in keys)
            {
                var regions = byPeak[key];
                Array.Clear(light1, 0, LightBins);
                foreach (int r in regions) light1[LightBin(r)] += table[r].Area;
                double[] d = Blur1D(light1, LightBins, kernel);
                List<int> cuts = ValleyCuts(d);
                JoinWithinFaces(cuts, regions);
                foreach (int r in regions)
                {
                    MaterialOfRegion[r] = next + SegmentOf(cuts, LightBin(r));
                }
                division[key] = (next, cuts);
                next += cuts.Count + 1;
                while (_peakOfSub.Count < next) {
                    _peakOfSub.Add(key);
                }
            }
            Count = next - 1;
            SettleBesideMargin(hist, peak, cellOfRegion, division);
            SubOfRegion = (int[])MaterialOfRegion.Clone();
            _neutralSub = new bool[Count + 1];
            _shadeSub = new bool[Count + 1];
            MergeMaterials(planeA, planeB);
            if (_marginFace != null || _regions.PlainPixels != null) {
                MeasureFaces();
            }
        }

        // 余白は布ではないが、広いので、色の近い淡い布を自分の山へ引き寄せ、1 枚の布を 2 つの素材に割る。余白と同じ素材に入った布と、余白が無ければその素材に入る布は、
        // 余白の画素を除いた分布の山で決め直す: 領域の色から登った山の色が属する素材(明度は領域のまま)。ほかの布は動かさない。
        private void SettleBesideMargin(double[] hist, int[] peak, int[] cellOfRegion, Dictionary<int, (int first, List<int> cuts)> division) {
            if (_marginFace == null) {
                return;
            }
            RegionInfo* table = _regions.Regions;
            int ground = 0;
            for (int r = 1; r < cellOfRegion.Length; r++) {
                if (_marginFace[r]) {
                    hist[cellOfRegion[r]] -= table[r].Area;
                }
                if (_background[r] && (ground == 0 || table[r].Area > table[ground].Area)) {
                    ground = r;
                }
            }
            var density = new double[hist.Length];
            Blur2D(hist, PlaneSide, PlaneSide, GaussianKernel(PlaneBandwidth / PlaneCell), new double[PlaneSide], density);
            var clothPeak = new int[hist.Length];
            ClimbToPeak(density, PlaneSide, PlaneSide, clothPeak);
            _marginGround = ground;
            int margin = ground > 0 ? MaterialOfRegion[ground] : 0;
            for (int r = 1; r < cellOfRegion.Length; r++) {
                if (_marginFace[r] || !division.TryGetValue(peak[clothPeak[cellOfRegion[r]]], out var place)) {
                    continue;
                }
                int settled = place.first + SegmentOf(place.cuts, LightBin(r));
                if (settled != margin && MaterialOfRegion[r] == margin) {
                    _besideMargin ??= new bool[cellOfRegion.Length];
                    _besideMargin[r] = true;
                }
                if (settled == margin || MaterialOfRegion[r] == margin) {
                    MaterialOfRegion[r] = settled;
                }
            }
        }

        // 面ごとの画素数を数える。
        private void MeasureFaces() {
            _areaOfFace = new long[Faces.Count + 1];
            for (int r = 1; r < MaterialOfRegion.Length; r++) {
                _areaOfFace[Faces.FaceOfRegion[r]] += _regions.Regions[r].Area;
            }
        }

        // 面の画素の過半を占める領域か(布の地)。
        private bool IsMostOfFace(int r) => _regions.Regions[r].Area >= (float)(RegionMap.MajorityShare * _areaOfFace[Faces.FaceOfRegion[r]]);

        // 明度の谷のうち、両側が同じ面の中で続いている所(少ない方の画素の過半が、同じ面の中で反対側の同じ数の画素と一緒にある)を外す。
        // 輪郭の無い 1 枚の布の、明るい所と暗い所。regions は同じ色の山の領域。
        // 面はぼけた輪郭では分かれているので(FaceMap)、白い布と黒い部品のように境のある 2 つは、つながらない。
        private void JoinWithinFaces(List<int> cuts, List<int> regions) {
            if (cuts.Count == 0) {
                return;
            }
            var total = new double[cuts.Count + 1];
            var inFace = new Dictionary<long, double>();   // (面, 谷の何番目の間か) → 画素数
            foreach (int r in regions) {
                int segment = SegmentOf(cuts, LightBin(r));
                long key = (long)Faces.FaceOfRegion[r] * LightBins + segment;
                inFace.TryGetValue(key, out double area);
                inFace[key] = area + _regions.Regions[r].Area;
                total[segment] += _regions.Regions[r].Area;
            }
            var shared = new double[cuts.Count];   // 谷ごとの、同じ面の中で反対側と釣り合う画素
            foreach (KeyValuePair<long, double> part in inFace) {
                int segment = (int)(part.Key % LightBins);
                if (segment < cuts.Count && inFace.TryGetValue(part.Key + 1, out double above)) {
                    shared[segment] += Math.Min(part.Value, above);
                }
            }
            for (int i = cuts.Count - 1; i >= 0; i--) {
                if (shared[i] >= RegionMap.MajorityShare * Math.Min(total[i], total[i + 1])) {
                    cuts.RemoveAt(i);
                }
            }
        }

        // 素材をまとめる(素材の番号は根の番号のまま。飛び番になる)。まとめるのは次の 2 つ。
        // (1) 白・灰・黒に近い素材と、なだらかにつながるその影。影にしては深すぎる暗さ(白いシャツと、ぼけて接する紺の布)はまとめない。余白は布の影ではないので、余白の側が暗い境は、なだらかでも、つながりに
        //     数えない(数えると、縁が黒い余白へぼけた暗い布と、余白と、ほかの黒い部品が、1 つの素材になる)。
        // (2) 隣り合う、色のある素材の明暗(明度の谷で分けた、同じ色の山の組)。影は色の比を保ったまま暗くするので、色の平面での離れ方がぼかしの幅(見分けられる限り)に収まり、
        //     暗さが影の範囲(ShadeLightRatio)なら、同じ布の明るい所と暗い所。面の向きや重なりの影のように、境のはっきりした暗い所も入る。
        // 白・灰・黒に近い組は、違う布どうしでも色の比が同じ(白い布と黒い布)なので、(2) ではまとめない。
        /// <summary>素材をまとめる判定の記録(組ごと。追跡の表示用で、判定には使わない)。</summary>
        internal struct MergeRecord {
            public int A, B;
            public double Distance, RadiusMin, SoftRatio, ContactShare, AreaRatio, WeightA, WeightB;
            public bool Shade, Merged;
        }

        /// <summary>素材の組ごとの、まとめた・まとめなかったの記録(<see cref="MergeMaterials"/>)。</summary>
        internal MergeRecord[] MergeRecords = new MergeRecord[0];

        private void MergeMaterials(double[] planeA, double[] planeB)
        {
            RegionInfo* table = _regions.Regions;
            int m = Count + 1;
            var border = new double[m];
            var pairs = new Dictionary<long, (double contact, double soft)>();
            RegionAdjacency* adjacency = _regions.Adjacency;
            for (int k = 0; k < _regions.AdjacencyCount; k++)
            {
                ref RegionAdjacency e = ref adjacency[k];
                int a = MaterialOfRegion[e.A], b = MaterialOfRegion[e.B];
                if (a == b) continue;
                border[a] += e.Contact;
                border[b] += e.Contact;
                long key = (long)Math.Min(a, b) * m + Math.Max(a, b);
                pairs.TryGetValue(key, out var v);
                pairs[key] = (v.contact + e.Contact, v.soft + (IsDarkMargin(e.A, e.B) || IsDarkMargin(e.B, e.A) ? 0.0 : e.SoftContact));
            }
            // 領域 r が、余白とひと続きの面の中の、余白と同じ素材の所で、隣 beside より暗いか。
            bool IsDarkMargin(int r, int beside) => _marginFace != null && _marginFace[r] && MaterialOfRegion[r] == MaterialOfRegion[_marginGround] && _lab[r * 3] < _lab[beside * 3];
            var weight = new double[m];
            var centerA = new double[m];
            var centerB = new double[m];
            double[] red = new double[m], green = new double[m], blue = new double[m], light = new double[m];
            for (int r = 1; r <= _regions.RegionCount; r++)
            {
                int k = MaterialOfRegion[r];
                weight[k] += table[r].Area;
                centerA[k] += table[r].Area * planeA[r];
                centerB[k] += table[r].Area * planeB[r];
                light[k] += table[r].Area * _lab[r * 3];
                red[k] += table[r].Area * (double)table[r].R;
                green[k] += table[r].Area * (double)table[r].G;
                blue[k] += table[r].Area * (double)table[r].B;
            }
            var radius = new double[m];
            for (int k = 0; k < m; k++)
            {
                double w = Math.Max(weight[k], 1e-6);
                centerA[k] /= w;
                centerB[k] /= w;
                light[k] /= w;
                red[k] /= w;
                green[k] /= w;
                blue[k] /= w;
                radius[k] = Math.Sqrt(centerA[k] * centerA[k] + centerB[k] * centerB[k]);
            }

            for (int k = 0; k < m; k++) {
                _neutralSub[k] = radius[k] <= SoftMergeNeutralRadius;
            }
            if (pairs.Count == 0) {
                return;
            }

            var root = new int[m];
            for (int k = 0; k < m; k++) root[k] = k;
            int Find(int k)
            {
                while (root[k] != k)
                {
                    root[k] = root[root[k]];
                    k = root[k];
                }
                return k;
            }
            var keys = new List<long>(pairs.Keys);
            keys.Sort();
            var records = new List<MergeRecord>(keys.Count);
            foreach (long key in keys)
            {
                int a = (int)(key / m), b = (int)(key % m);
                double da = centerA[a] - centerA[b], db = centerB[a] - centerB[b];
                double distance = Math.Sqrt(da * da + db * db);
                double smaller = Math.Min(weight[a], weight[b]);
                double soft = pairs[key].soft / Math.Max(1.0, Math.Min(border[a], border[b]));
                double likeness = _peakOfSub[a] != _peakOfSub[b] && Math.Min(radius[a], radius[b]) <= SoftMergeNeutralRadius
                    ? ShadeLikeness(red[a] - red[b], green[a] - green[b], blue[a] - blue[b]) : 0.0;
                // 影の深さ: 白い布の影は、明度で半分まで(黒い布の濃淡は、比では大きくても、差は小さい)。
                double depth = Math.Abs(light[a] - light[b]) / (1.0 - ShadeLightRatio);
                bool shade = likeness >= 1.0 && depth <= 1.0;
                bool sameHue = _peakOfSub[a] == _peakOfSub[b] && Math.Min(radius[a], radius[b]) > SoftMergeNeutralRadius && distance <= PlaneBandwidth
                    && Math.Min(light[a], light[b]) >= ShadeLightRatio * Math.Max(light[a], light[b]);
                bool merged = (shade && soft >= SoftMergeContact) || sameHue;
                if (sameHue) {
                    _shadeSub[light[a] < light[b] ? a : b] = true;
                }
                records.Add(new MergeRecord {
                    A = a, B = b, Distance = distance, RadiusMin = Math.Min(radius[a], radius[b]), SoftRatio = soft,
                    ContactShare = pairs[key].contact / Math.Max(Math.Max(border[a], border[b]), 1e-9),
                    AreaRatio = smaller / Math.Max(Math.Max(weight[a], weight[b]), 1e-9),
                    WeightA = weight[a], WeightB = weight[b], Shade = shade, Merged = merged,
                });
                if (!merged) {
                    // まとめる条件にどれだけ近いか(1 で届く)。影らしさ・接触・影の深さの全部が届いたときだけまとめるので、いちばん遠い物。
                    double near = Math.Min(Math.Min(likeness, soft / SoftMergeContact), 1.0 / Math.Max(depth, 1e-9));
                    if (near > 0.0) {
                        _ladderEdges.Add((a, b, near));
                    }
                    continue;
                }
                int ra = Find(a), rb = Find(b);
                if (ra != rb) root[rb] = ra;
            }
            MergeRecords = records.ToArray();
            _rootOfSub = new int[m];
            for (int k = 0; k < m; k++) _rootOfSub[k] = Find(k);
            for (int r = 1; r <= _regions.RegionCount; r++) MaterialOfRegion[r] = Find(MaterialOfRegion[r]);
        }

        // 色の差(2 つの素材の、色の成分ごとの差)が影の付き方か: 暗い方はどの成分も下がっていて、暗くなった分(いちばん下がらない成分)が、
        // 色づいた分(成分の下がり方の差)以上。色のある布が白へ消える所や、白い布と別の色の部品がぼけて接する所では、どれかの成分がほとんど下がらない。
        internal static bool IsShade(double red, double green, double blue) => ShadeLikeness(red, green, blue) >= 1.0;

        // 影らしさ: 暗くなった分 / 色づいた分。1 以上なら影とみなす(IsShade)。どれかの成分が下がっていなければ 0 以下。
        private static double ShadeLikeness(double red, double green, double blue) {
            double sign = red + green + blue < 0.0 ? -1.0 : 1.0;
            double least = Math.Min(sign * red, Math.Min(sign * green, sign * blue)), most = Math.Max(sign * red, Math.Max(sign * green, sign * blue));
            return most > least ? least / (most - least) : double.PositiveInfinity;
        }

        // つまみの倍率 r(> 1)で、まとめる条件(影らしさと、なだらかな接触)の敷居をどちらも 1 / r に下げたときに、wanted の素材とつながる素材(推移的。
        // wanted に無いもの)。無ければ null。条件から遠い組ほど大きな倍率が要るので、つまみをわずかに上げただけで一度に入ることは無い。
        private bool[] LadderExtra(bool[] wanted, double r) {
            if (_rootOfSub == null || _ladderEdges.Count == 0) return null;
            double threshold = 1.0 / r;
            var all = (bool[])wanted.Clone();
            bool any = false;
            for (bool changed = true; changed;) {
                changed = false;
                foreach (var e in _ladderEdges) {
                    if (e.near < threshold) continue;
                    int ra = _rootOfSub[e.a], rb = _rootOfSub[e.b];
                    if (ra == rb || all[ra] == all[rb]) continue;
                    all[ra] = true; all[rb] = true;
                    changed = true; any = true;
                }
            }
            if (!any) return null;
            var extra = new bool[Count + 1];
            for (int k = 0; k < all.Length; k++) extra[k] = all[k] && !wanted[k];
            return extra;
        }

        private int LightBin(int r) => Clamp((int)(_lab[r * 3] * LightBins), LightBins);

        private static int Clamp(int v, int size) => v < 0 ? 0 : v >= size ? size - 1 : v;

        // 明度のマスが、谷(昇順)の何番目の間に入るか。
        internal static int SegmentOf(List<int> cuts, int bin) {
            int segment = 0;
            while (segment < cuts.Count && cuts[segment] <= bin) {
                segment++;
            }
            return segment;
        }

        // 山と山の間の谷のうち、十分に深いものの位置(明度のマス。昇順)。
        // 隣り合う山を、間の谷の浅い方から順につなぐ。谷が、両側の(つないだ後の)山の低い方の LightValleyRatio 倍以上なら同じ山で、つながらずに残った谷で分ける。
        // 隣り合う山どうしを 1 度比べるだけだと、大きな 2 つの山の間の低い裾に小さな山があるとき、小さい山を基準にした浅い谷ばかりになり、2 つの山が分かれない。
        // area(ぼかす前の画素数)を渡すと、谷が深くても、谷の間の画素が両側の少ない方の LightGradientShare 倍以上ある所はつなぐ(IsGradient)。
        // ratio は LightValleyRatio の代わりの値(大きいほど浅い谷でも分ける)。area を渡すときは LightValleyRatio のまま使う(IsGradient の数え方と合わせるため)。
        internal static List<int> ValleyCuts(double[] d, double[] area = null, double ratio = LightValleyRatio) {
            var peaks = new List<int>();
            for (int j = 0; j < d.Length; j++) {
                if (d[j] > 0.0 && (j == 0 || d[j] >= d[j - 1]) && (j == d.Length - 1 || d[j] > d[j + 1])) {
                    peaks.Add(j);
                }
            }
            // valleys[i] は、山 i と山 i + 1 の間のいちばん低いマス。
            var valleys = new List<int>();
            for (int i = 0; i + 1 < peaks.Count; i++) {
                int valley = peaks[i];
                for (int v = peaks[i]; v <= peaks[i + 1]; v++) {
                    if (d[v] < d[valley]) {
                        valley = v;
                    }
                }
                valleys.Add(valley);
            }
            var shallowFirst = new List<int>();
            for (int i = 0; i < valleys.Count; i++) {
                shallowFirst.Add(i);
            }
            shallowFirst.Sort((x, y) => d[valleys[x]] != d[valleys[y]] ? d[valleys[y]].CompareTo(d[valleys[x]]) : x.CompareTo(y));
            // つないだ山のまとまりは、山の並びの中の一続き。高さはまとまりの両端の山の欄にだけ持つ。
            var height = new double[peaks.Count];
            var other = new int[peaks.Count];   // まとまりの端の山 → 反対の端の山
            for (int i = 0; i < peaks.Count; i++) {
                height[i] = d[peaks[i]];
                other[i] = i;
            }
            var cuts = new List<int>();
            foreach (int i in shallowFirst) {
                int left = other[i], right = other[i + 1];
                double lower = Math.Min(height[i], height[i + 1]);
                if (d[valleys[i]] < ratio * lower
                    && (area == null || !IsGradient(d, area, valleys[i], left == 0 ? 0 : valleys[left - 1], right == peaks.Count - 1 ? d.Length : valleys[right], lower))) {
                    cuts.Add(valleys[i]);
                    continue;
                }
                height[left] = height[right] = Math.Max(height[i], height[i + 1]);
                other[left] = right;
                other[right] = left;
            }
            cuts.Sort();
            return cuts;
        }

        // 谷の間の画素が、両側の画素の少ない方の LightGradientShare 倍以上か。両側は from 以上・to 未満のマスの残り。
        // 谷の間は、valley から左右へ、分布の高さが「谷の底から低い方の山 lower までの LightValleyRatio」に届かない続き。
        // 高さを底から測るのは、谷の深さが分ける境ぎりぎりのときに、谷の間が 0 マスになって、なだらかな階調を分けないように。
        private static bool IsGradient(double[] d, double[] area, int valley, int from, int to, double lower) {
            double floor = d[valley] + LightValleyRatio * (lower - d[valley]);
            int first = valley, last = valley;
            while (first > from && d[first - 1] < floor) {
                first--;
            }
            while (last < to - 1 && d[last + 1] < floor) {
                last++;
            }
            double below = 0.0, between = 0.0, above = 0.0;
            for (int j = from; j < to; j++) {
                if (j < first) {
                    below += area[j];
                } else if (j <= last) {
                    between += area[j];
                } else {
                    above += area[j];
                }
            }
            return between >= LightGradientShare * Math.Min(below, above);
        }

        internal static double[] GaussianKernel(double sigma)
        {
            int radius = (int)(KernelTruncate * sigma + 0.5);
            var kernel = new double[radius * 2 + 1];
            double sum = 0.0;
            for (int i = -radius; i <= radius; i++)
            {
                kernel[i + radius] = Math.Exp(-0.5 * i * i / (sigma * sigma));
                sum += kernel[i + radius];
            }
            for (int i = 0; i < kernel.Length; i++) kernel[i] /= sum;
            return kernel;
        }

        internal static double[] Blur1D(double[] src, int size, double[] kernel)
        {
            int radius = kernel.Length / 2;
            var dst = new double[size];
            for (int i = 0; i < size; i++)
            {
                double v = 0.0;
                int k0 = Math.Max(-radius, -i), k1 = Math.Min(radius, size - 1 - i);
                for (int k = k0; k <= k1; k++) v += src[i + k] * kernel[k + radius];
                dst[i] = v;
            }
            return dst;
        }

        // 幅 w・高さ h のマスの分布 src を縦横にぼかして dst へ書く(先頭の w × h を使う)。row は 1 行ぶんの作業用。中身の無い行は飛ばす。
        internal static void Blur2D(double[] src, int w, int h, double[] kernel, double[] row, double[] dst) {
            int radius = kernel.Length / 2;
            Array.Clear(dst, 0, w * h);
            for (int y = 0; y < h; y++) {
                bool empty = true;
                for (int x = 0; x < w; x++) {
                    double value = src[y * w + x];
                    if (value == 0.0) {
                        continue;
                    }
                    if (empty) {
                        Array.Clear(row, 0, w);
                        empty = false;
                    }
                    int k0 = Math.Max(-radius, -x), k1 = Math.Min(radius, w - 1 - x);
                    for (int k = k0; k <= k1; k++) {
                        row[x + k] += value * kernel[k + radius];
                    }
                }
                if (empty) {
                    continue;
                }
                int up = Math.Max(-radius, -y), down = Math.Min(radius, h - 1 - y);
                for (int k = up; k <= down; k++) {
                    double weight = kernel[k + radius];
                    int to = (y + k) * w;
                    for (int x = 0; x < w; x++) {
                        dst[to + x] += row[x] * weight;
                    }
                }
            }
        }

        // 各マスから、周り 8 マスでいちばん高いマスへ登り、着いた峰のマスの番号を parent へ書く(幅 w・高さ h。先頭の w × h を使う)。
        internal static void ClimbToPeak(double[] density, int w, int h, int[] parent) {
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    int here = y * w + x, best = here;
                    double bestValue = density[here];
                    for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++) {
                        for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++) {
                            double v = density[ny * w + nx];
                            if (v > bestValue) {
                                bestValue = v;
                                best = ny * w + nx;
                            }
                        }
                    }
                    parent[here] = best;
                }
            }
            for (bool changed = true; changed;) {
                changed = false;
                for (int i = 0; i < w * h; i++) {
                    int up = parent[parent[i]];
                    if (up != parent[i]) {
                        parent[i] = up;
                        changed = true;
                    }
                }
            }
        }
    }
}
