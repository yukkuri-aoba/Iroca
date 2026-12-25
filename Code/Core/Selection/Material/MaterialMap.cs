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
    /// 選択が「なだらかな接触」(接触の辺が全部なだらかな組)の上で終わる所(入力に境が無い勾配の途中)は、領域の升目をそのまま境にせず、
    /// 境の帯(<see cref="SoftEdgeBand"/>)の画素の強さを「近くの領域の色への近さの比」で決める。領域の面積で重みを掛けた、選んだ領域の核の和 / 全部の和が、
    /// なだらかにつながる近い色の画素のうち選んだ画素の割合 ρ で、核は幅 WidthMax のガウス。選んだ領域 1 つの面積は、近くの選んでいない画素の数までにする(<see cref="SoftEdgeKernel.MostArea"/>)。強さは smoothstep(min(1, 2ρ))(過半が選ばれていれば 1)。
    /// 領域の代表色は階調の格子に並ぶので、ガウスの和が格子の凹凸を均し、強さの等値線は升目の階段ではなくなだらかな線になる。
    /// 帯の升の画素(混色の画素を除く)は選択が決めた最終の値なので、後の段(無彩の固め・色抜き・縁の混色帯・再着色の統計)は触らない・数えない。
    /// 再着色の合成では、帯の升の画素 p(強さ s)を「選んだ側の色 F が s・ほかの色 B が 1 − s で混ざった色」と見て、
    /// F だけを塗り先 R(F) へ写して混ぜ直す: out = s·R(F) + (1 − s)·B = p + s·(R(F) − F)。F は p が連続につながる形
    /// F = p + (1 − s)·(近くの選んだ色の平均 − 近くの選んでいない色の平均)(<see cref="SoftEdgeSource"/>)で、s = 1 なら F = p(選んだ側の内側と同じ)。
    /// 新しい定数は核の打ち切り(<see cref="SoftEdgeReach"/>)だけ。
    /// </para>
    /// </summary>
    internal sealed unsafe class MaterialMap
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
        // 色のある素材の明暗のまとめ: 暗い方の明度が、明るい方のこの割合以上(sameHue。MergeMaterials)。
        internal const double ShadeLightRatio = 0.5;
        // ぼかしの窓の半径(幅の何倍まで見るか)。
        internal const double KernelTruncate = 4.0;
        // これより小さい領域(縁・点)をクリックしたら、色の近い隣の大きい領域へ移る。
        internal const int AnchorArea = 64;
        // 「色の近い隣」の OkLab の距離。
        internal const double AnchorNear = 0.05;
        // 移る回数の上限。
        internal const int AnchorHops = 3;
        // AI 提案の投票: クリックの素材が提案の中でこの割合より少なければ、提案の中でいちばん多い素材へ移る。
        internal const double VoteMinorityShare = 0.1;
        // ツヤを足す条件: 選んだ領域との接触の割合、見える画素に対する領域の面積の割合、彩度の余裕、くり返しの回数。
        // 境目のはっきりした白は、ツヤとも別の部品とも言えるので、ごく小さいものだけ足す(GlintTinyArea)。
        // なだらかにつながるなら(選んだ領域との接触のうち GlintSoftContact 以上)ツヤなので GlintArea まで足す。
        internal const double GlintContact = 0.3;
        // WidthMax(領域の色の幅の上限 16)から分けた、選ぶ側の 3 つの役。値は同じ(出力は変わらない)。根拠は台帳。
        // 色移りの島の色みの長さの下限(F⊥ の長さ)。
        internal const double TintLengthMin = 16.0;
        // 色移りの領域が F⊥ の線の上にあると見る残差の上限。
        internal const double TintLineWidth = 16.0;
        // 境の帯の核の幅(色の階調)。
        internal const double SoftEdgeBandWidth = 16.0;
        internal const double GlintArea = 1e-4;
        internal const double GlintTinyArea = 3e-5;
        internal const double GlintSoftContact = 0.3;
        internal const double GlintChromaMargin = 0.02;
        internal const int GlintPasses = 3;
        // 素材の内側を AI 提案の色で絞る管: 提案の中の領域の面積がこれ以上のときだけ。
        internal const double TubeMinEvidence = 64.0;
        // 管の線を引くときの、明度で分ける区間の数。
        internal const int TubeSegments = 4;
        // 管の幅と明度の範囲を測る分位(提案の縁に混じる少数の色を入れない)。
        internal const double TubeQuantile = 0.95;
        // 管の幅の倍率と下限、明度の範囲の余白。
        internal const double TubeWidthScale = 1.5;
        internal const double TubeWidthFloor = 0.02;
        internal const double TubeLightMargin = 0.15;
        // つまみ(許容範囲)の既定。これ以下は狭め、これより上は広げる(広げる量の割合 s = (広さ − 既定) / (1 − 既定))。利用者の設定の既定値(ZonesJsonDefaults)と同じ値。
        internal const float ToleranceStandard = ZonesJsonDefaults.Tolerance;
        // クリックした色は、選んだ側と選んでいない側の票が少なくとも同じ(五分)と見る。境の帯の倍率 λ の下限。
        internal const double ClickEvenOdds = 1.0;
        // 領域の間をなだらかにつなぐのに要る、なだらかな辺(隣の差が StepMax 以下)の本数の下限。1 本でもあればなだらかな接触がある。
        internal const int SoftEdgesMin = 1;
        // 彩度の高い素材は (a, b) の揺れも大きいので、管の幅は線の彩度のこの割合までは広げる。
        internal const double TubeChromaShare = 0.4;
        // 管の芯(AI 提案が直接支える範囲)の明度の余白。提案が見た明度の範囲(分位)からこの余白までを芯にする(KeepCoreAndSoftlyJoined)。
        internal const double TubeSeenLightMargin = 0.08;
        // 芯の色相の向きの幅の下限(平塗りで測った幅が 0 に近い素材のために)。
        internal const double TubeHueFloor = 0.01;
        // 提案の外へ色で広げる条件。ある色(8bit)の被覆(提案の中の画素 / 管に入るその色の全画素)が、提案が選んだ素材を見た割合のこの倍以上なら、その色を広げてよい。
        // その色の過半がクリックした物に属するときだけ広げる(提案がほとんど見ていない色は、同じ色でも提案の外へ広げない)。
        internal const double SpreadMajority = 0.5;
        // ゼロ割りと重みの 0 を避ける小さな値。
        private const double TubeGuard = 1e-3;
        // スポイト色がクリックの素材の色と言えるか(その素材のどこかの領域との OkLab の距離)。
        internal const double SampleOnMaterial = 0.03;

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
        // 背景(余白)の領域の印(領域の番号で引く。背景が無ければ null)。統計(山・谷・まとめ直し)には使わない。つまみで広げるときの候補と分母から外すためだけ。
        private readonly bool[] _background;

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
            int n = regions.RegionCount;
            MaterialOfRegion = new int[n + 1];
            _lab = new double[(n + 1) * 3];
            RegionInfo* table = regions.Regions;
            for (int r = 1; r <= n; r++)
            {
                OkLab.RgbToOklab(table[r].R / 255f, table[r].G / 255f, table[r].B / 255f, out float L, out float a, out float b);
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
                next += cuts.Count + 1;
                while (_peakOfSub.Count < next) {
                    _peakOfSub.Add(key);
                }
            }
            Count = next - 1;
            SubOfRegion = (int[])MaterialOfRegion.Clone();
            _neutralSub = new bool[Count + 1];
            _shadeSub = new bool[Count + 1];
            MergeMaterials(planeA, planeB);
        }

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
        // (1) 白・灰・黒に近い素材と、なだらかにつながるその影。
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
                pairs[key] = (v.contact + e.Contact, v.soft + e.SoftContact);
            }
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
                bool shade = likeness >= 1.0;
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
                    // まとめる条件にどれだけ近いか(1 で届く)。影らしさと接触の両方が届いたときだけまとめるので、遠い方。
                    double near = Math.Min(likeness, soft / SoftMergeContact);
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

        // 色がいちばん近い領域(縁や点を基準にしないよう、大きい領域の中から。無ければ全部から)。
        private int NearestRegion(double L, double a, double b)
        {
            RegionInfo* table = _regions.Regions;
            int best = 0, bestAny = 0;
            double bestDist = double.MaxValue, bestAnyDist = double.MaxValue;
            for (int r = 1; r <= _regions.RegionCount; r++)
            {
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

        // 領域 home が余白なら home、余白へほとんどにじんだ細い縁(余白に接し、色が余白に近い、芯の無い領域)なら、その余白。どちらでもなければ 0。
        private int MarginOf(int home) {
            if (_background == null || _background[home]) {
                return _background == null ? 0 : home;
            }
            for (int k = _neighborStart[home]; !_regions.Regions[home].HasCore && k < _neighborStart[home + 1]; k++) {
                int nb = _neighbors[k];
                if (_background[nb] && DistanceTo(nb, _lab[home * 3], _lab[home * 3 + 1], _lab[home * 3 + 2]) <= AnchorNear) {
                    return nb;
                }
            }
            return 0;
        }

        // スポイトの位置の領域。布の縁の、余白の色へほとんどにじんだ画素は、余白と同じ領域か、色が余白に近い細い領域に入る。余白はアバターに写らないので、余白の色そのものでない画素を押して、
        // すぐ隣に部品があるなら、その部品(いくつもあれば、いちばん大きい領域)を押したとみなす。押した色が余白の色なら、余白と地続きの布かもしれないので、そのまま。
        private int HomeRegionOfSample(UnityEngine.Color color, UnityEngine.Vector2 uv, int w, int h) => HomeRegionOfSample(color, uv, w, h, out _);

        // beside は、余白から隣の部品へ寄せたか。
        private int HomeRegionOfSample(UnityEngine.Color color, UnityEngine.Vector2 uv, int w, int h, out bool beside) {
            beside = false;
            int home = HomeRegionOfUv(uv, w, h);
            int margin = MarginOf(home);
            if (margin == 0) {
                return home;
            }
            RegionInfo ground = _regions.Regions[margin];
            if (Math.Max(Math.Abs(color.r * 255f - ground.R), Math.Max(Math.Abs(color.g * 255f - ground.G), Math.Abs(color.b * 255f - ground.B))) <= RegionMap.BackgroundStep + 0.5f) {
                return home;
            }
            PreviewCoords.UvToPixel(uv.x, uv.y, w, h, out int x, out int y);
            int part = 0;
            for (int yy = Math.Max(0, y - RegionMap.MixtureWindowRadius); yy <= Math.Min(h - 1, y + RegionMap.MixtureWindowRadius); yy++) {
                for (int xx = Math.Max(0, x - RegionMap.MixtureWindowRadius); xx <= Math.Min(w - 1, x + RegionMap.MixtureWindowRadius); xx++) {
                    int near = _regions.Labels[yy * w + xx];
                    if (near > 0 && near != home && !_background[near] && (part == 0 || _regions.Regions[near].Area > _regions.Regions[part].Area)) {
                        part = near;
                    }
                }
            }
            beside = part > 0;
            return beside ? part : home;
        }

        /// <summary>
        /// スポイト色の素材。スポイト位置があり、その場所の素材がスポイト色を含むならそれ(<see cref="RegionOfSample"/>。同じ色の別の素材と迷わない)。
        /// そうでなければ色がいちばん近い領域の素材(スポイト位置が無いゾーン、自動調整が地色へ置き換えたゾーン)。
        /// </summary>
        internal int MaterialOfColor(UnityEngine.Color color, bool hasUv, UnityEngine.Vector2 uv, int w, int h)
        {
            OkLab.RgbToOklab(color.r, color.g, color.b, out float L, out float a, out float b);
            if (hasUv)
            {
                int home = HomeRegionOfSample(color, uv, w, h, out bool beside);
                // 余白から寄せたときのスポイト色は、余白へにじんだ色なので、部品の色とは比べない。
                int at = beside ? AnchorRegion(home) : RegionOfSample(home, L, a, b);
                if (at > 0) {
                    return MaterialOfRegion[at];
                }
            }
            int nearest = NearestRegion(L, a, b);
            return nearest > 0 ? MaterialOfRegion[nearest] : 0;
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

        /// <summary>
        /// ゾーンが選ぶ領域(添字は領域の番号)。スポイト色と内部サンプルの素材を全部選ぶ(同じ色の別部品は同じ素材)。場所を見るのは、素材を決めるときと、押した面をそろえるとき(<see cref="AlignWithinFaces"/>)だけ。
        /// シード(Shift+クリック)があるときだけ、シードの領域からつながる領域に絞る。
        /// </summary>
        public bool[] SelectedRegions(ColorZone zone, int w, int h) => SelectedRegions(zone, w, h, out _);

        /// <summary>
        /// 同じ。glints(null 可。長さは領域の数 + 1)へは、ツヤとして足した領域と、その色と同じなので足した片の印を書く(塗るが、基準色には数えない)。
        /// glintDecisive は、ツヤの足し方(<see cref="AddGlints"/>)で「淡い側の、ごく小さいことの免除が決め手で足した領域」の印(仮の選択 E。選んだ領域の部分集合)。
        /// </summary>
        public bool[] SelectedRegions(ColorZone zone, int w, int h, out bool[] glintDecisive, MaterialTrace trace = null, bool[] glints = null) {
            Unwidened fresh = null;
            bool[] selected = SelectedRegions(zone, w, h, ref fresh, trace);
            glintDecisive = fresh.GlintDecisive;
            if (glints != null) {
                Array.Copy(fresh.Glints, glints, glints.Length);
            }
            return selected;
        }

        /// <summary>
        /// つまみ(許容範囲)で広げる前までの、領域の選び方。許容範囲のうちこれを決めるのは、つまみで足す素材(<see cref="Extra"/>)だけなので、
        /// 許容範囲だけを動かす間は使い回せる。作った後は書き換えない(<see cref="Parts"/> だけは、初めて下げたときに書く。いつ書いても同じ値)。
        /// </summary>
        internal sealed class Unwidened {
            /// <summary>クリックした色の素材と、つまみで足す素材(<see cref="LadderExtra"/>。無ければ null)と、その両方。</summary>
            internal bool[] Clicked, Extra, Wanted;
            /// <summary>模様でそろえる前の選択と、領域ごとの模様の番号(<see cref="AlignWithinPatterns"/>)。</summary>
            internal bool[] BeforePattern;
            internal int[] Pattern;
            /// <summary>面でそろえる前の選択と、そろえて同じ色の片を足した後の選択。</summary>
            internal bool[] BeforeAlign, Selected;
            internal bool[] GlintDecisive, Glints;
            internal int[] Unit;    // 領域ごとの、面でそろえた単位(AlignWithinFaces)
            /// <summary>選んだ部分の、スポイト色からの遠さ(<see cref="NarrowByParts"/>)。許容範囲を既定より下げるまでは null。</summary>
            internal PartDistances Parts;
        }

        /// <summary>選んだ部分の平均の色が、スポイト色から何階調離れているか。</summary>
        internal sealed class PartDistances {
            /// <summary>領域ごとの、入っている部分の遠さ。選んでいない領域と、押した所のある部分の領域は負(どこまで下げても外さない)。</summary>
            internal double[] OfRegion;
            /// <summary>いちばん遠い部分の遠さ(押した所のある部分も含む)。</summary>
            internal double Farthest;
        }

        /// <summary>
        /// 同じ。unwidened に、許容範囲のほかは同じゾーンで前に作った物を渡すと、つまみで足す素材が同じ間は、広げる段より前を求め直さない(null 可。使った物か、
        /// 作り直した物が入る)。追跡(trace)を記録するときは null を渡す。
        /// </summary>
        internal bool[] SelectedRegions(ColorZone zone, int w, int h, ref Unwidened unwidened, MaterialTrace trace = null) {
            bool[] clicked = unwidened != null ? unwidened.Clicked : ClickedMaterials(zone, w, h);
            bool[] extra = zone.tolerance > ToleranceStandard ? LadderExtra(clicked, zone.tolerance / ToleranceStandard) : null;
            if (unwidened == null || !extra.AsSpan().SequenceEqual(unwidened.Extra)) {
                unwidened = SelectUnwidened(zone, w, h, clicked, extra, trace);
            }
            int n = _regions.RegionCount;
            var selected = (bool[])unwidened.Selected.Clone();
            bool[] skipBackground = BackgroundToSkip(zone, w, h);
            if (zone.tolerance > ToleranceStandard) {
                WidenInMaterial(selected, zone, unwidened.Wanted, trace, skipBackground);
                AlignWidened(selected, unwidened.BeforePattern, unwidened.Selected, unwidened.Pattern, trace);
                AlignWidened(selected, unwidened.BeforeAlign, unwidened.Selected, unwidened.Unit, trace);
            } else if (zone.tolerance < ToleranceStandard) {
                unwidened.Parts ??= MeasureParts(unwidened, zone, ClickedRegions(zone, w, h));
                NarrowByParts(selected, unwidened.Parts, zone.tolerance / ToleranceStandard, trace);
            }
            if (zone.useFloodFill && zone.seedUV.x >= 0f)
            {
                int seed = HomeRegionOfUv(zone.seedUV, w, h);
                if (seed > 0 && selected[seed]) KeepConnected(selected, seed, skipBackground, trace);
            }
            if (trace != null) {
                trace.Finish(selected);
                for (int r = 1; r <= n; r++) {
                    if (unwidened.GlintDecisive[r] && selected[r]) {
                        trace.Flags[r] |= MaterialTrace.FlagDecisive;
                    }
                }
            }
            return selected;
        }

        // スポイト色と内部サンプルの素材。
        private bool[] ClickedMaterials(ColorZone zone, int w, int h) {
            var wanted = new bool[Count + 1];
            int mine = MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h);
            if (mine > 0) wanted[mine] = true;
            if (zone.extraSamples != null)
            {
                foreach (var extra in zone.extraSamples)
                {
                    int m = MaterialOfColor(extra, false, default, w, h);
                    if (m > 0) wanted[m] = true;
                }
            }
            return wanted;
        }

        // 広げる段より前の全部。許容範囲(zone.tolerance)を読まないこと(読む段を足すなら、使い回す条件 = Extra の一致に加える)。
        private Unwidened SelectUnwidened(ColorZone zone, int w, int h, bool[] wanted, bool[] ladderExtra, MaterialTrace trace) {
            int n = _regions.RegionCount;
            var wantedAll = wanted;
            if (ladderExtra != null) {
                wantedAll = (bool[])wanted.Clone();
                for (int k = 0; k < wantedAll.Length; k++) wantedAll[k] |= ladderExtra[k];
            }
            var selected = new bool[n + 1];
            bool[] skipBackground = BackgroundToSkip(zone, w, h);
            for (int r = 1; r <= n; r++) selected[r] = wanted[MaterialOfRegion[r]] || (wantedAll[MaterialOfRegion[r]] && (skipBackground == null || !skipBackground[r]));
            if (trace != null) {
                int mine = MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h);
                for (int r = 1; r <= n; r++) {
                    if (selected[r]) {
                        trace.Enter(r, MaterialStage.Material, MaterialReason.MaterialPicked, MaterialOfRegion[r], mine);
                    } else {
                        trace.Reject(r, MaterialStage.Material, MaterialReason.OtherMaterial, MaterialOfRegion[r], mine);
                    }
                }
            }
            if (zone.materialTube != null && zone.materialTube.Length >= 3) {
                var beforeTube = (bool[])selected.Clone();
                ApplyTube(selected, zone.materialTube, trace);
                KeepCoreAndSoftlyJoined(selected, zone.materialTube, trace, beforeTube);
                if (ladderExtra != null) {
                    for (int r = 1; r <= n; r++) if (ladderExtra[MaterialOfRegion[r]] && (skipBackground == null || !skipBackground[r])) selected[r] = true;
                }
            }
            bool[] beforePattern = (bool[])selected.Clone();
            int[] pattern = AlignWithinPatterns(selected, wanted, ClickedRegions(zone, w, h), trace);
            if (zone.materialTube != null && zone.materialTube.Length > 3 && (zone.materialSeenColors != null || zone.materialSpreadColors != null)) AddEvidenceInTube(selected, zone.materialTube, zone.materialSeenColors, zone.materialSpreadColors, trace);
            bool[] glintDecisive = new bool[n + 1], glints = new bool[n + 1], beforeGlints = (bool[])selected.Clone();
            AddGlints(selected, glintDecisive, trace);
            for (int r = 1; r <= n; r++) {
                glints[r] = selected[r] && !beforeGlints[r];
            }
            var beforeAlign = (bool[])selected.Clone();
            int[] unit = AlignWithinFaces(selected, glintDecisive, ClickedRegions(zone, w, h), trace, wantedAll);
            AddSameColorLeftovers(selected, trace, glints);
            return new Unwidened {
                Clicked = wanted, Extra = ladderExtra, Wanted = wantedAll, BeforeAlign = beforeAlign, Selected = selected,
                GlintDecisive = glintDecisive, Glints = glints, Unit = unit, BeforePattern = beforePattern, Pattern = pattern,
            };
        }

        /// <summary>
        /// 塗る・塗らないを、面(<see cref="FaceMap"/>)ごとに、選ばれた画素の過半でそろえる。外した領域は仮の選択 E(glintDecisive)からも外す(E は選んだ領域の部分集合)。
        /// clicked(押した領域。0 は無し)のうち、ここまでに選ばれている物の面は、過半でなくても塗る側にそろえる(選ばれた押した所を、この段で外さない)。
        /// そろえるとかえってまだらになる面(<see cref="FaceMap.CausesMottle"/>)は、中を色と明度の浅い谷でも分け、つながっていない所どうしも別にした部分ごとにそろえる(<see cref="FaceMap.RefineFaces"/>)。
        /// 押した所のある面で、画素の過半が押した素材(wanted = 素材の番号 → 選んだ素材か。null なら問わない)なら、押した素材の所は部分ごとの過半に依らず全部塗る(押した布の途中に
        /// 切れ目を残さない)。ほかの素材の所は、部分ごとの過半で決める(押したことを理由に丸ごと塗ると、質感や縁取りでつながった別の色の部品まで塗る)。
        /// 戻り値は、領域ごとの、そろえた単位の番号。
        /// </summary>
        internal int[] AlignWithinFaces(bool[] selected, bool[] glintDecisive, int[] clicked, MaterialTrace trace, bool[] wanted = null) {
            // 選んだ素材の領域(管や芯の段で外れた分も)と、選ばれている領域。
            var own = new bool[selected.Length];
            for (int r = 1; r < own.Length; r++) {
                own[r] = wanted == null || selected[r] || wanted[MaterialOfRegion[r]];
            }
            Vote(own, Array.Empty<int>(), Faces.FaceOfRegion, Faces.Count, out float[] ownShare, out _);
            Vote(selected, clicked, Faces.FaceOfRegion, Faces.Count, out float[] share, out float[] line);
            var paint = new bool[share.Length];
            for (int f = 1; f < paint.Length; f++) {
                paint[f] = share[f] >= line[f];
            }
            var pressed = new bool[share.Length];
            foreach (int r in clicked) {
                if (r > 0 && selected[r]) {
                    pressed[Faces.FaceOfRegion[r]] = ownShare[Faces.FaceOfRegion[r]] >= RegionMap.MajorityShare;
                }
            }
            int[] unit = Faces.RefineFaces(Faces.CausesMottle(selected, paint));
            Vote(selected, clicked, unit, Faces.UnitCount, out share, out line);
            for (int r = 1; r < selected.Length; r++) {
                int u = unit[r];
                if (selected[r] == (share[u] >= line[u] || (own[r] && pressed[Faces.FaceOfRegion[r]]))) {
                    continue;
                }
                selected[r] = !selected[r];
                if (selected[r]) {
                    trace?.Enter(r, MaterialStage.Face, MaterialReason.FaceAdded, share[u], line[u]);
                } else {
                    glintDecisive[r] = false;
                    trace?.Drop(r, MaterialStage.Face, MaterialReason.FaceDropped, share[u], line[u]);
                }
            }
            return unit;
        }

        /// <summary>塗った色と同じ色なのに、柄の線などで布から切り離されて残っている片を足す(<see cref="FaceMap.SameColorLeftovers"/>)。</summary>
        internal void AddSameColorLeftovers(bool[] selected, MaterialTrace trace, bool[] glints = null) {
            bool[] ofGlint = glints != null ? Faces.MostlyMarked(glints, selected) : null;
            float[] share = Faces.SameColorLeftovers(selected);
            for (int r = 1; r < selected.Length; r++) {
                if (share[r] > 0f) {
                    selected[r] = true;
                    trace?.Enter(r, MaterialStage.SameColor, MaterialReason.SameColorAdded, share[r], RegionMap.MajorityShare);
                    if (glints != null) {
                        glints[r] = ofGlint[r];
                    }
                }
            }
        }

        // 細かい模様(刺しゅうの糸・織り目・粒)の中の、押した素材(wanted)の片の塗る・塗らないをそろえる。糸 1 本ごとの色は照り返しで大きく揺れるので、片を 1 つずつ管・芯にかけると、
        // 1 つの模様の中で塗る片と塗らない片が混ざる。片どうしの境ははっきりしているので、なだらかな接触でつなぐ面(FaceMap)ではそろわない。
        // 模様は、押した素材の小さな領域(ツヤとみる大きさ GlintArea まで)が隣り合う続き。ほかの素材の片は伝わない(伝うと、絵じゅうの細かい柄が 1 つの模様になり、
        // 離れた所の過半に引かれて、無関係な柄まで塗る)。
        // 押した素材の画素の過半がここまでに選ばれている模様は、その素材を丸ごと塗り、届かない模様は塗らない。ほかの素材の片は変えない。
        // 戻り値は、領域ごとの模様の番号(押した素材の片だけ。ほかは 0)。
        private int[] AlignWithinPatterns(bool[] selected, bool[] wanted, int[] clicked, MaterialTrace trace) {
            int n = _regions.RegionCount;
            double limit = GlintArea * _visibleArea;
            bool Piece(int r) => wanted[MaterialOfRegion[r]] && _regions.Regions[r].Area <= limit && (_background == null || !_background[r]);
            var faceArea = new long[Faces.Count + 1];
            for (int r = 1; r <= n; r++) {
                faceArea[Faces.FaceOfRegion[r]] += _regions.Regions[r].Area;
            }
            var pattern = new int[n + 1];
            var joined = new Queue<int>();
            int count = 0;
            for (int first = 1; first <= n; first++) {
                if (pattern[first] != 0 || !Piece(first)) {
                    continue;
                }
                pattern[first] = ++count;
                joined.Enqueue(first);
                while (joined.Count > 0) {
                    int r = joined.Dequeue();
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if (pattern[other] == 0 && Piece(other)) {
                            pattern[other] = count;
                            joined.Enqueue(other);
                        }
                    }
                }
            }
            Vote(selected, clicked, pattern, count, out float[] share, out float[] line);
            for (int r = 1; r <= n; r++) {
                int p = pattern[r];
                if (p == 0 || selected[r] == share[p] >= line[p] || (selected[r] && faceArea[Faces.FaceOfRegion[r]] > limit)) {
                    continue;
                }
                selected[r] = !selected[r];
                if (selected[r]) {
                    trace?.Enter(r, MaterialStage.Face, MaterialReason.FaceAdded, share[p], line[p]);
                } else {
                    trace?.Drop(r, MaterialStage.Face, MaterialReason.FaceDropped, share[p], line[p]);
                }
            }
            return pattern;
        }

        // つまみを既定より下げたとき: 選んだ部分(面の段でそろえた単位。細かい模様は模様ごと)を、平均の色がスポイト色から遠い順に外す。離れてよい差は、既定で選んだ部分の
        // いちばん遠い差に、つまみの割合を掛けた値。部分ごとに外すので、布の途中に切れ目ができない(画素ごとに切ると、なだらかな濃淡に粒状の境ができる)。
        // 押した所のある部分は外さない。ツヤは、いちばん長く接する部分と一緒に外す(ツヤだけが先に外れると、布に穴が開く)。
        private static void NarrowByParts(bool[] selected, PartDistances parts, double share, MaterialTrace trace) {
            double limit = share * parts.Farthest;
            for (int r = 1; r < selected.Length; r++) {
                if (parts.OfRegion[r] > limit) {
                    selected[r] = false;
                    trace?.Drop(r, MaterialStage.Face, MaterialReason.FaceDropped, (float)parts.OfRegion[r], (float)limit);
                }
            }
        }

        // 既定で選んだ部分ごとの、スポイト色からの遠さ。許容範囲に依らないので、下げる手の間は使い回す。
        private PartDistances MeasureParts(Unwidened unwidened, ColorZone zone, int[] clicked) {
            int n = _regions.RegionCount;
            bool[] selected = unwidened.Selected;
            RegionInfo* table = _regions.Regions;
            var part = new int[n + 1];
            for (int r = 1; r <= n; r++) {
                if (selected[r] && !unwidened.Glints[r]) {
                    part[r] = unwidened.Pattern[r] > 0 ? n + unwidened.Pattern[r] : unwidened.Unit[r];
                }
            }
            var waiting = new List<int>();
            for (int r = 1; r <= n; r++) {
                if (selected[r] && part[r] == 0) {
                    waiting.Add(r);
                }
            }
            // ツヤがツヤにだけ接していることもあるので、部分に接する物から順に決める(同じ周の中では、その周に決まった物を見ない)。
            for (var found = new List<(int Region, int Part)>(); waiting.Count > 0; found.Clear()) {
                foreach (int r in waiting) {
                    int best = 0;
                    float longest = 0f;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = part[_neighbors[k]];
                        if (other != 0 && (_neighborContact[k] > longest || (_neighborContact[k] == longest && other < best))) {
                            longest = _neighborContact[k];
                            best = other;
                        }
                    }
                    if (best != 0) {
                        found.Add((r, best));
                    }
                }
                if (found.Count == 0) {
                    break;
                }
                foreach ((int r, int best) in found) {
                    part[r] = best;
                }
                waiting.RemoveAll(r => part[r] != 0);
            }
            var sums = new double[4 * (2 * n + 2)];
            for (int r = 1; r <= n; r++) {
                if (selected[r] && !unwidened.Glints[r]) {
                    double area = table[r].Area;
                    int p = 4 * part[r];
                    sums[p] += area;
                    sums[p + 1] += area * table[r].R;
                    sums[p + 2] += area * table[r].G;
                    sums[p + 3] += area * table[r].B;
                }
            }
            double red = zone.sampleColor.r * 255.0, green = zone.sampleColor.g * 255.0, blue = zone.sampleColor.b * 255.0, farthest = 0.0;
            double Away(int p) => sums[4 * p] > 0.0
                ? Math.Max(Math.Abs(sums[4 * p + 1] / sums[4 * p] - red), Math.Max(Math.Abs(sums[4 * p + 2] / sums[4 * p] - green), Math.Abs(sums[4 * p + 3] / sums[4 * p] - blue))) : 0.0;
            for (int r = 1; r <= n; r++) {
                farthest = selected[r] ? Math.Max(farthest, Away(part[r])) : farthest;
            }
            var pressed = new HashSet<int>();
            foreach (int r in clicked) {
                if (r > 0 && selected[r]) {
                    pressed.Add(part[r]);
                }
            }
            var distances = new double[n + 1];
            for (int r = 1; r <= n; r++) {
                distances[r] = selected[r] && !pressed.Contains(part[r]) ? Away(part[r]) : -1.0;
            }
            return new PartDistances { OfRegion = distances, Farthest = farthest };
        }

        // つまみで広げた後の塗る・塗らないを、面の段と同じ単位でそろえ直す。広げた領域が入った単位は、面の段の前に選ばれていた画素と広げて入った画素を合わせて過半なら丸ごと塗り、
        // 過半に届かなければ、広げた分も塗らない。どの広さでも、布の途中に切れ目や、スポイト色に近い所だけの塗り残しができない。割合で決めるので、つまみをわずかに上げただけで、面の段が外した所が一度に戻ることも無い。
        // beforeAlign は面の段の前、aligned は広げる段の前の選択。細かい模様(AlignWithinPatterns)も、模様の番号を unit にして同じようにそろえる(番号 0 の領域は変えない)。
        private void AlignWidened(bool[] selected, bool[] beforeAlign, bool[] aligned, int[] unit, MaterialTrace trace) {
            var filled = new bool[selected.Length];
            var widened = new HashSet<int>();
            for (int r = 1; r < selected.Length; r++) {
                filled[r] = selected[r] || beforeAlign[r];
                if (unit[r] > 0 && selected[r] && !aligned[r]) {
                    widened.Add(unit[r]);
                }
            }
            Vote(filled, Array.Empty<int>(), unit, Math.Max(Faces.UnitCount, _regions.RegionCount), out float[] share, out _);
            for (int r = 1; r < selected.Length; r++) {
                int u = unit[r];
                if (!widened.Contains(u) || aligned[r]) {
                    continue;
                }
                bool paint = share[u] >= RegionMap.MajorityShare;
                if (paint && !selected[r]) {
                    trace?.Rejoin(r, share[u], RegionMap.MajorityShare);
                } else if (!paint && selected[r]) {
                    trace?.Drop(r, MaterialStage.Widen, MaterialReason.FaceDropped, share[u], RegionMap.MajorityShare);
                }
                selected[r] = paint;
            }
        }

        // 単位(領域ごとの番号 unit。1〜count)ごとの、選ばれた画素の割合 share と、塗る側にそろえる割合の下限 line(過半。押した所が選ばれている単位は、その割合まで下げる)。
        private void Vote(bool[] selected, int[] clicked, int[] unit, int count, out float[] share, out float[] line) {
            long[] on = new long[count + 1], area = new long[count + 1];
            for (int r = 1; r < unit.Length; r++) {
                area[unit[r]] += _regions.Regions[r].Area;
                on[unit[r]] += selected[r] ? _regions.Regions[r].Area : 0;
            }
            share = new float[count + 1];
            line = new float[count + 1];
            for (int u = 1; u <= count; u++) {
                share[u] = (float)(on[u] / (double)Math.Max(area[u], 1));
                line[u] = RegionMap.MajorityShare;
            }
            foreach (int r in clicked) {
                if (r > 0 && selected[r]) {
                    line[unit[r]] = Math.Min(share[unit[r]], line[unit[r]]);
                }
            }
        }

        // 押した領域: スポイトの位置の領域と、縁や点なら移した先(AnchorRegion)、Shift+クリックのシードの領域。場所を持たないスポイト色(追加の色も)は、色のいちばん近い領域の全部。0 は無し。
        private int[] ClickedRegions(ColorZone zone, int w, int h) {
            int home = zone.HasSampleUV ? HomeRegionOfSample(zone.sampleColor, zone.sampleUV, w, h) : 0;
            int seed = zone.useFloodFill && zone.seedUV.x >= 0f ? HomeRegionOfUv(zone.seedUV, w, h) : 0;
            var clicked = new List<int> { home, home > 0 ? AnchorRegion(home) : 0, seed };
            if (home <= 0) {
                AddNearest(clicked, zone.sampleColor);
            }
            if (zone.extraSamples != null) {
                foreach (UnityEngine.Color extra in zone.extraSamples) {
                    AddNearest(clicked, extra);
                }
            }
            return clicked.ToArray();
        }

        // 色のいちばん近い領域と、同じ色の領域の全部(離れた平塗りの部品など。1 つに決めると、領域の番号の付き方で結果が変わる)。
        private void AddNearest(List<int> clicked, UnityEngine.Color color) {
            OkLab.RgbToOklab(color.r, color.g, color.b, out float L, out float a, out float b);
            int nearest = NearestRegion(L, a, b);
            if (nearest <= 0) {
                return;
            }
            double distance = DistanceTo(nearest, L, a, b);
            for (int r = 1; r <= _regions.RegionCount; r++) {
                if (DistanceTo(r, L, a, b) == distance) {
                    clicked.Add(r);
                }
            }
        }

        // margin(余白の印。null 可)は残さず、伝いもしない(布と同じ色の余白を伝うと、離れた部品が全部つながる)。シードが余白の上なら、余白もふつうの領域として扱う。
        // 透明な所(RegionMap.Clear)は残すが、その先へは伝わらない。
        private void KeepConnected(bool[] selected, int seed, bool[] margin, MaterialTrace trace = null)
        {
            bool[] clear = _regions.Clear;
            if (margin != null && margin[seed]) {
                margin = null;
            }
            var reached = new bool[selected.Length];
            var stack = new Stack<int>();
            reached[seed] = true;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                int r = stack.Pop();
                if (clear != null && clear[r] && !clear[seed]) {
                    continue;
                }
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++)
                {
                    int nb = _neighbors[k];
                    if (selected[nb] && !reached[nb] && (margin == null || !margin[nb]))
                    {
                        reached[nb] = true;
                        stack.Push(nb);
                    }
                }
            }
            if (trace != null) {
                for (int r = 1; r < selected.Length; r++) {
                    if (selected[r] && !reached[r]) {
                        trace.Drop(r, MaterialStage.KeepConnected, MaterialReason.NotConnectedToSeed);
                    }
                }
            }
            Array.Copy(reached, selected, selected.Length);
        }

        // 重みつきの分位(値の小さい順に重みを足し、q に届いた所の値)。
        private static double WeightedQuantile(List<(double value, double weight)> sorted, double total, double q)
        {
            double target = q * total, sum = 0.0;
            for (int i = 0; i < sorted.Count; i++)
            {
                sum += sorted[i].weight;
                if (sum >= target) return sorted[i].value;
            }
            return sorted[sorted.Count - 1].value;
        }

        private static double WeightedQuantile(List<(double value, double weight)> items, double q)
        {
            items.Sort((a, b) => a.value.CompareTo(b.value));
            double total = 0.0;
            foreach (var it in items) total += it.weight;
            return WeightedQuantile(items, total, q);
        }

        // 折れ線からの (a, b) の距離。線の外は、暗い側は黒へ・明るい側は白へ向かう直線(黒・白との混色)で延ばす。
        // tube = [幅(提案から測った値。下限を掛ける前), 明度の下限, 明度の上限, L0, a0, b0, L1, a1, b1, ...]。chroma はその明度での線の彩度。
        private static double TubeResidual(float[] tube, double L, double a, double b, out double chroma)
        {
            return TubeResidual(tube, L, a, b, out chroma, out _);
        }

        // tangential = 外れのうち、線の (a, b) に直角な成分(色相の向き)。線が無彩(彩度 0)なら 0。
        internal static double TubeResidual(float[] tube, double L, double a, double b, out double chroma, out double tangential)
        {
            int knots = (tube.Length - 3) / 3;
            double ea, eb;
            double firstL = tube[3], lastL = tube[3 + (knots - 1) * 3];
            if (L < firstL)
            {
                double f = Math.Min(1.0, Math.Max(0.0, L / Math.Max(firstL, TubeGuard)));
                ea = tube[4] * f;
                eb = tube[5] * f;
            }
            else if (L > lastL)
            {
                double f = Math.Min(1.0, Math.Max(0.0, (1.0 - L) / Math.Max(1.0 - lastL, TubeGuard)));
                ea = tube[3 + (knots - 1) * 3 + 1] * f;
                eb = tube[3 + (knots - 1) * 3 + 2] * f;
            }
            else
            {
                int k = 0;
                while (k < knots - 2 && L > tube[3 + (k + 1) * 3]) k++;
                double L0 = tube[3 + k * 3], L1 = knots > 1 ? tube[3 + (k + 1) * 3] : L0;
                double t = L1 > L0 ? (L - L0) / (L1 - L0) : 0.0;
                int next = knots > 1 ? k + 1 : k;
                ea = tube[3 + k * 3 + 1] + (tube[3 + next * 3 + 1] - tube[3 + k * 3 + 1]) * t;
                eb = tube[3 + k * 3 + 2] + (tube[3 + next * 3 + 2] - tube[3 + k * 3 + 2]) * t;
            }
            chroma = Math.Sqrt(ea * ea + eb * eb);
            double da = a - ea, db = b - eb;
            tangential = chroma > 1e-9 ? Math.Abs(da * eb - db * ea) / chroma : 0.0;
            return Math.Sqrt(da * da + db * db);
        }

        /// <summary>
        /// 素材の内側を絞る管を、AI 提案の中にあるその素材の領域から作る(提案に無い色の別部品を落とす)。
        /// 提案の中の領域が足りなければ null(素材を丸ごと選ぶ)。
        /// </summary>
        private float[] FitTube(int material, float[] perRegion)
        {
            RegionInfo* table = _regions.Regions;
            var teach = new List<int>();
            double evidence = 0.0;
            for (int r = 1; r <= _regions.RegionCount; r++)
            {
                if (MaterialOfRegion[r] != material || perRegion[r] < RegionMap.MajorityShare * Math.Max(table[r].Area, 1)) continue;
                teach.Add(r);
                evidence += perRegion[r];
            }
            // 領域が折れ線の区間より少ないと線を引けない(広い素材の一部の、ツヤの数領域だけが提案に入ったときなど)。
            if (teach.Count < TubeSegments || evidence < TubeMinEvidence) return null;

            var byL = new List<(double value, double weight)>(teach.Count);
            foreach (int r in teach) byL.Add((_lab[r * 3], Math.Max(perRegion[r], TubeGuard)));
            byL.Sort((x, y) => x.value.CompareTo(y.value));
            double total = 0.0;
            foreach (var it in byL) total += it.weight;

            // 明度の区間ごとの中央の色をつないで折れ線にする
            var knots = new List<float>();
            double previousL = double.NegativeInfinity;
            for (int seg = 0; seg < TubeSegments; seg++)
            {
                double lo = WeightedQuantile(byL, total, seg / (double)TubeSegments);
                double hi = WeightedQuantile(byL, total, (seg + 1) / (double)TubeSegments);
                var ls = new List<(double value, double weight)>();
                var es = new List<(double value, double weight)>();
                var bs = new List<(double value, double weight)>();
                foreach (int r in teach)
                {
                    double L = _lab[r * 3];
                    if (L < lo || L > hi) continue;
                    double w = Math.Max(perRegion[r], TubeGuard);
                    ls.Add((L, w));
                    es.Add((_lab[r * 3 + 1], w));
                    bs.Add((_lab[r * 3 + 2], w));
                }
                if (ls.Count == 0) continue;
                double kL = WeightedQuantile(ls, 0.5);
                if (kL - previousL <= 1e-5) continue;
                knots.Add((float)kL);
                knots.Add((float)WeightedQuantile(es, 0.5));
                knots.Add((float)WeightedQuantile(bs, 0.5));
                previousL = kL;
            }
            var tube = new float[3 + knots.Count];
            knots.CopyTo(tube, 3);

            var residuals = new List<(double value, double weight)>(teach.Count);
            foreach (int r in teach)
                residuals.Add((TubeResidual(tube, _lab[r * 3], _lab[r * 3 + 1], _lab[r * 3 + 2], out _), Math.Max(perRegion[r], TubeGuard)));
            // 幅は、提案から測った値のまま持つ(芯の判定に使う)。下限と彩度の割合は、判定のときに掛ける(WithinWidth)。
            tube[0] = (float)(WeightedQuantile(residuals, TubeQuantile) * TubeWidthScale);
            tube[1] = (float)(WeightedQuantile(byL, total, 1.0 - TubeQuantile) - TubeLightMargin);
            tube[2] = (float)(WeightedQuantile(byL, total, TubeQuantile) + TubeLightMargin);
            return tube;
        }

        /// <summary>
        /// 選んだ領域に囲まれた、より明るく彩度の低い小さな領域を足す(ツヤ)。白へ抜けるツヤは色の平面で素材から離れるので、
        /// 色だけでは同じ素材にならない。囲まれていることを条件にするので、選択の外へは広がらない。小さいものに限るので、
        /// 囲まれた大きな部品(ロゴなど)は足さない。境目のはっきりした小さな白い部品を巻き込まないよう、なだらかにつながるものと
        /// ごく小さいものに限る。足した領域も次の回の「選んだ領域」に数える(ツヤの中の白い芯まで届くように)。
        /// </summary>
        internal void AddGlints(bool[] selected, bool[] glintDecisive = null, MaterialTrace trace = null)
        {
            RegionInfo* table = _regions.Regions;
            long maxArea = (long)(GlintArea * _visibleArea);
            long tinyArea = (long)(GlintTinyArea * _visibleArea);
            var added = new List<int>();
            for (int pass = 0; pass < GlintPasses; pass++)
            {
                added.Clear();
                for (int r = 1; r < selected.Length; r++)
                {
                    // 大きすぎる領域は選ばない。理由を残すのは記録があるときだけ。接触が足りなければ小さい領域と同じ GlintContactLow、足りていれば GlintTooLarge。
                    // (離れている大きい部品に「大きすぎる」と書くと、本当の理由 = 離れていることを隠す)。
                    bool tooLarge = table[r].Area > maxArea;
                    if (selected[r] || (tooLarge && trace == null)) continue;
                    double total = 0.0, touching = 0.0, soft = 0.0, sumL = 0.0, sumC = 0.0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++)
                    {
                        int nb = _neighbors[k];
                        double contact = _neighborContact[k];
                        total += contact;
                        if (!selected[nb]) continue;
                        touching += contact;
                        soft += _neighborSoft[k];
                        sumL += contact * _lab[nb * 3];
                        sumC += contact * Chroma(nb);
                    }
                    if (touching <= 0.0 || touching < GlintContact * total) {
                        trace?.Reject(r, MaterialStage.Glint, MaterialReason.GlintContactLow, total > 0.0 ? touching / total : 0.0, GlintContact);
                        continue;
                    }
                    if (tooLarge) {
                        trace.Reject(r, MaterialStage.Glint, MaterialReason.GlintTooLarge, (double)table[r].Area / _visibleArea, GlintArea);
                        continue;
                    }
                    if (table[r].Area > tinyArea && soft < GlintSoftContact * touching) {
                        trace?.Reject(r, MaterialStage.Glint, MaterialReason.GlintNotSoft, soft / touching, GlintSoftContact);
                        continue;
                    }
                    if (trace != null && !(_lab[r * 3] >= sumL / touching && Chroma(r) <= sumC / touching + GlintChromaMargin)) {
                        if (_lab[r * 3] < sumL / touching) {
                            trace.Reject(r, MaterialStage.Glint, MaterialReason.GlintDarker, _lab[r * 3], sumL / touching);
                        } else {
                            trace.Reject(r, MaterialStage.Glint, MaterialReason.GlintChroma, Chroma(r), sumC / touching + GlintChromaMargin);
                        }
                    }
                    if (_lab[r * 3] >= sumL / touching && Chroma(r) <= sumC / touching + GlintChromaMargin) {
                        added.Add(r);
                        trace?.Enter(r, MaterialStage.Glint, MaterialReason.GlintAdded, touching / total, GlintContact);
                        // 選んだ隣よりはっきり淡い(彩度が GlintChromaMargin を超えて低い)領域が、ごく小さいことの免除だけで足された: 仮の選択の印 E。
                        // 硬い選択のままにするかは TintRegions が島ごとに決める(升に採った島の E は外す・採らなかった島の E は選んだまま)。
                        if (glintDecisive != null && soft < GlintSoftContact * touching && Chroma(r) < sumC / touching - GlintChromaMargin) {
                            glintDecisive[r] = true;
                        }
                    }
                }
                if (added.Count == 0) break;
                foreach (int r in added) selected[r] = true;
            }
        }

        /// <summary>
        /// 色移りの升(<see cref="TintRegions"/> の結果)。領域ごとに、色移りの升か(On)と、選んだ側の色 F(島ごとに 1 つ)。
        /// </summary>
        internal sealed class Tint {
            public bool[] On;
            public float[] R, G, B;
            public int Count;
            public long Area;
        }

        /// <summary>
        /// 色移りの升。選んだ素材より「はっきり淡い」領域のかたまり(島)は、選んだ色 F と白 W の混色とみなす。
        /// 種 = 選んだ領域に接し、明るさが接する選んだ領域の平均以上・彩度がその平均より <see cref="GlintChromaMargin"/> を超えて低い、未選択の領域。
        /// 領域の色の条件: 代表色の色みの成分 C⊥ が、F⊥ の線の上にある(t = clamp01((C⊥·F⊥)/|F⊥|²)・残差 |C⊥ − t·F⊥| ≤ WidthMax。白 t = 0 も通す)。種はさらにこれを満たすこと。広げるときは、この条件だけで決める(明るさ・彩度の比べは無い。F は、広げ元の基準の F を受け継ぐ)。
        /// 島として決める条件は 3 つ(新しい定数は無い): (1) 島の外周の接触のうち選んだ領域との接触が <see cref="GlintContact"/> 以上、
        /// (2) 島の面積の合計が接する選んだ領域の面積の合計より小さい(柄は、載っている布より小さい。比は 1)、(3) 無彩の軸を除いた F⊥(F − mean(F)·(1,1,1))の長さが WidthMax 以上(色みの無い色では割合が雑音で決まる)、(4) 島が硬く選んだ領域に囲まれている(島から、硬く選んでいない領域だけを伝って、画像の端か見えない画素に触れる領域へ行けない。選んだ領域の穴の中にある淡い柄で、広い淡い面は外へつながる)。
        /// 仮の選択 E(<see cref="AddGlints"/> が、淡い側のごく小さいことの免除だけで足した領域)は、島の材料と条件の数え方では選んでいないものとする。採った島の領域は全部、色移りの升にして(E は硬い選択からも外す)、採らなかった島の E は選んだまま(従来)。
        /// F = 島の外周の選んだ領域の代表色の、接触の辺の数で重みを付けた平均。島を採れば、その島の領域が色移りの升。
        /// 画素 p の強さは b = clamp01((p⊥·F⊥) / |F⊥|²)(⊥ は RGB の平均を引いた成分。白の無彩の陰は動かさない)で、画素の色だけで決まる(同じ色は同じ扱い。領域の割れ方・面積に依らない)。
        /// 使い回すのは GlintContact・GlintChromaMargin と「淡い方は白との混色」という前提だけ。色空間は RGB(境の帯と同じ)。
        /// 基準の受け継ぎは番号の昇順の幅優先で決める(同じ入力なら同じ結果)。
        /// 島の条件に合わなくても、選んだ領域からなだらかに続く淡い所は升にする(<see cref="AddSoftTint"/>)。margin は余白の印(<see cref="BackgroundToSkip"/>。null 可)。
        /// </summary>
        internal Tint TintRegions(bool[] selected, bool[] glintDecisive = null, MaterialTrace trace = null, bool[] margin = null) {
            int n = selected.Length;
            // 仮の選択 E(ツヤの免除が決め手で足した淡い領域)は、島の材料として「選んでいない」ものに数える。升に採った島の E は最後に硬い選択から外す。
            bool[] hard = selected;
            if (glintDecisive != null) {
                selected = (bool[])selected.Clone();
                for (int r = 1; r < n; r++) {
                    if (glintDecisive[r]) selected[r] = false;
                }
            }
            RegionInfo* table = _regions.Regions;
            var member = new bool[n];
            var touchSel = new bool[n];
            var refL = new double[n];
            var refC = new double[n];
            var refFr = new double[n];
            var refFg = new double[n];
            var refFb = new double[n];
            var queue = new Queue<int>();
            for (int r = 1; r < n; r++) {
                if (selected[r]) continue;
                double touching = 0.0, sumL = 0.0, sumC = 0.0, sumR = 0.0, sumG = 0.0, sumB = 0.0;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (!selected[nb]) continue;
                    double contact = _neighborContact[k];
                    touching += contact;
                    sumL += contact * _lab[nb * 3];
                    sumC += contact * Chroma(nb);
                    sumR += contact * table[nb].R; sumG += contact * table[nb].G; sumB += contact * table[nb].B;
                }
                if (!(touching > 0.0)) continue;
                touchSel[r] = true;
                refL[r] = sumL / touching;
                refC[r] = sumC / touching;
                refFr[r] = sumR / touching; refFg[r] = sumG / touching; refFb[r] = sumB / touching;
                if (_lab[r * 3] >= refL[r] && Chroma(r) < refC[r] - GlintChromaMargin
                    && OnLine(table, r, refFr[r], refFg[r], refFb[r], TintLineWidth)) {
                    member[r] = true;
                    queue.Enqueue(r);
                }
            }
            if (queue.Count == 0) {
                return AddSoftTint(hard, null, trace, margin);
            }
            while (queue.Count > 0) {
                int r = queue.Dequeue();
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (selected[nb] || member[nb]) continue;
                    double rl = touchSel[nb] ? refL[nb] : refL[r], rc = touchSel[nb] ? refC[nb] : refC[r];
                    double rfr = touchSel[nb] ? refFr[nb] : refFr[r], rfg = touchSel[nb] ? refFg[nb] : refFg[r], rfb = touchSel[nb] ? refFb[nb] : refFb[r];
                    // 広げる先の彩度: 種は「はっきり淡い」(余白あり)。広げるときは、基準より高くなければ足す(選んだ色と島の間のぼけの領域。b が連続に受け持つ)。
                    bool chromaOk = Chroma(nb) <= rc;
                    // 色の条件: 代表色の色みが F の色みの線の上にあり、かつ 明るさ・彩度の条件(基準より暗くなく、彩度が基準以下)を満たす。
                    bool ok = OnLine(table, nb, rfr, rfg, rfb, TintLineWidth) && _lab[nb * 3] >= rl && chromaOk;
                    if (ok) {
                        member[nb] = true;
                        refL[nb] = rl;
                        refC[nb] = rc;
                        refFr[nb] = rfr; refFg[nb] = rfg; refFb[nb] = rfb;
                        queue.Enqueue(nb);
                    }
                }
            }
            int[] comp = UnselectedComponents(selected, out bool[] compOpen);
            var seen = new bool[n];
            Tint result = null;
            var island = new List<int>();
            for (int s0 = 1; s0 < n; s0++) {
                if (!member[s0] || seen[s0]) continue;
                island.Clear();
                seen[s0] = true;
                queue.Enqueue(s0);
                while (queue.Count > 0) {
                    int r = queue.Dequeue();
                    island.Add(r);
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int nb = _neighbors[k];
                        if (member[nb] && !seen[nb]) {
                            seen[nb] = true;
                            queue.Enqueue(nb);
                        }
                    }
                }
                long islandArea = 0;
                double sw = 0.0, sr = 0.0, sg = 0.0, sb = 0.0, outerOther = 0.0;
                var selNb = new HashSet<int>();
                foreach (int r in island) {
                    islandArea += table[r].Area;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int nb = _neighbors[k];
                        double c = _neighborContact[k];
                        if (selected[nb]) {
                            sw += c; sr += c * table[nb].R; sg += c * table[nb].G; sb += c * table[nb].B;
                            selNb.Add(nb);
                        } else if (!member[nb]) {
                            outerOther += c;
                        }
                    }
                }
                long selArea = 0;
                foreach (int nb in selNb) selArea += table[nb].Area;
                double fr = sw > 0.0 ? sr / sw : 0.0, fg = sw > 0.0 ? sg / sw : 0.0, fb = sw > 0.0 ? sb / sw : 0.0;
                // 無彩の軸 (1,1,1) を除いた成分(F⊥ = F − mean(F)·(1,1,1))。白 + F の混ざり + 無彩の陰、のうち F の混ざりだけを取り出す。
                double fm = (fr + fg + fb) / 3.0;
                double ar = fr - fm, ag = fg - fm, ab = fb - fm;
                double len2 = ar * ar + ag * ag + ab * ab;
                double share = sw + outerOther > 0.0 ? sw / (sw + outerOther) : 0.0;
                // 島が硬く選んだ領域に囲まれているか(未選択の領域だけを伝って、画像の端・見えない画素に出られない)。
                bool enclosed = !compOpen[comp[island[0]]];
                string reason = "ok";
                MaterialReason traceReason = MaterialReason.TintAccepted;
                double traceValue = share, traceLimit = GlintContact;
                if (!(share >= GlintContact)) { reason = "contact"; traceReason = MaterialReason.TintContact; }
                else if (!(islandArea < selArea)) { reason = "direction"; traceReason = MaterialReason.TintDirection; traceValue = islandArea; traceLimit = selArea; }
                else if (len2 < TintLengthMin * TintLengthMin) { reason = "length"; traceReason = MaterialReason.TintLength; traceValue = len2; traceLimit = TintLengthMin * TintLengthMin; }
                else if (!enclosed) { reason = "open"; traceReason = MaterialReason.TintOpen; traceValue = double.NaN; traceLimit = double.NaN; }
                if (trace != null && reason != "ok") {
                    foreach (int r in island) {
                        trace.Reject(r, MaterialStage.Tint, traceReason, traceValue, traceLimit);
                    }
                }
                if (reason == "ok") {
                    // 採った島の領域は全部、色移りの升にする(領域の色が線分 W→F から外れていても、画素ごとの b が決める。白そのものは b = 0 で塗らない)。
                    foreach (int r in island) {
                        if (result == null) {
                            result = new Tint { On = new bool[n], R = new float[n], G = new float[n], B = new float[n] };
                        }
                        result.On[r] = true;
                        trace?.Enter(r, MaterialStage.Tint, MaterialReason.TintAccepted, traceValue, traceLimit);
                        if (glintDecisive != null && glintDecisive[r]) {
                            hard[r] = false;
                            trace?.Drop(r, MaterialStage.Tint, MaterialReason.TintTakesGlint);
                        }
                        result.R[r] = (float)fr; result.G[r] = (float)fg; result.B[r] = (float)fb;
                        result.Count++;
                        result.Area += table[r].Area;
                    }
                }
            }
            return AddSoftTint(hard, result, trace, margin);
        }

        // 選んだ領域から、なだらかな接触だけを伝って続く、白・灰に近い素材の淡い領域(白へ消えるグラデーション・ぼかした模様の縁)も升にする。色の条件は島と同じ(F の色みの線の上・
        // 基準より暗くなく、彩度が基準以下)。白・灰に近い素材に限るのは、色のある淡い部品がぼけて接しているだけのとき、その部品へ広げないため。
        // F は、その領域が接する選んだ領域の色(接していなければ、伝ってきた元の F)。境で強さが 1 から続き、白に近づくほど 0 へ下がる。
        // 余白(margin)へは広げない: 余白を伝って、離れた別の部品まで升になる。
        // 選んだ部品とはっきりした輪郭で接する別の面へも広げない: 伝わったかたまり全体で、選んだ領域との境の過半がなだらかなときだけ升にする。JPEG のにじみのように、
        // 輪郭のどこか 1 辺がなだらかになっただけで、小さい領域を足がかりに、面全体が薄く染まるのを防ぐ。
        private Tint AddSoftTint(bool[] selected, Tint result, MaterialTrace trace, bool[] margin) {
            int n = selected.Length;
            RegionInfo* table = _regions.Regions;
            // 伝ってきた元の番号(選んだ領域に接する領域は自分)と、その基準(F)の明度・彩度・色。種が見つかるまで作らない。
            int[] reference = null;
            var seeds = new List<(double light, double chroma, double red, double green, double blue)> { default };
            var queue = new Queue<int>();
            for (int r = 1; r < n; r++) {
                if (selected[r] || (result != null && result.On[r])) {
                    continue;
                }
                double contact = 0.0, soft = 0.0;
                (double light, double chroma, double red, double green, double blue) f = default;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int s = _neighbors[k];
                    if (selected[s]) {
                        contact += _neighborContact[k];
                        double c = _neighborSoft[k];
                        soft += c;
                        f.light += c * _lab[s * 3];
                        f.chroma += c * Chroma(s);
                        f.red += c * table[s].R;
                        f.green += c * table[s].G;
                        f.blue += c * table[s].B;
                    }
                }
                if (soft > 0.0 && soft >= RegionMap.MajorityShare * contact) {
                    f.light /= soft;
                    f.chroma /= soft;
                    f.red /= soft;
                    f.green /= soft;
                    f.blue /= soft;
                    double mean = (f.red + f.green + f.blue) / 3.0, x = f.red - mean, y = f.green - mean, z = f.blue - mean;
                    if (x * x + y * y + z * z >= TintLengthMin * TintLengthMin && Fits(r, f)) {
                        reference ??= new int[n];
                        reference[r] = seeds.Count;
                        seeds.Add(f);
                        queue.Enqueue(r);
                    }
                }
            }
            bool Fits(int r, in (double light, double chroma, double red, double green, double blue) f) => (margin == null || !margin[r]) && _neutralSub[SubOfRegion[r]] && _lab[r * 3] >= f.light && Chroma(r) <= f.chroma && OnLine(table, r, f.red, f.green, f.blue, TintLineWidth);
            if (queue.Count == 0) {
                return result;
            }
            var faded = new bool[n];
            while (queue.Count > 0) {
                int r = queue.Dequeue(), from = reference[r];
                var f = seeds[from];
                faded[r] = true;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int next = _neighbors[k];
                    if (!selected[next] && reference[next] == 0 && (result == null || !result.On[next]) && _neighborSoft[k] >= RegionMap.MajorityShare * _neighborContact[k] && Fits(next, f)) {
                        reference[next] = from;
                        queue.Enqueue(next);
                    }
                }
            }

            int[] pieceOf = SoftPieces(faded, out int pieces);
            long[] contactOf = new long[pieces + 1], softOf = new long[pieces + 1];   // かたまり → 選んだ領域と接する辺の数と、そのうちなだらかな数
            for (int r = 1; r < n; r++) {
                for (int k = _neighborStart[r]; faded[r] && k < _neighborStart[r + 1]; k++) {
                    if (selected[_neighbors[k]]) {
                        contactOf[pieceOf[r]] += _neighborContact[k];
                        softOf[pieceOf[r]] += _neighborSoft[k];
                    }
                }
            }
            for (int r = 1; r < n; r++) {
                if (!faded[r] || softOf[pieceOf[r]] < RegionMap.MajorityShare * contactOf[pieceOf[r]]) {
                    continue;
                }
                var f = seeds[reference[r]];
                result ??= new Tint { On = new bool[n], R = new float[n], G = new float[n], B = new float[n] };
                result.On[r] = true;
                result.R[r] = (float)f.red;
                result.G[r] = (float)f.green;
                result.B[r] = (float)f.blue;
                result.Count++;
                result.Area += table[r].Area;
                trace?.Enter(r, MaterialStage.Tint, MaterialReason.TintSoft);
            }
            return result;
        }

        // 印の付いた領域を、なだらかな接触でつながるかたまりに分ける。戻り値は領域ごとのかたまりの番号(1 から。印の無い領域は 0)、count はかたまりの数。
        private int[] SoftPieces(bool[] marked, out int count) {
            int n = _regions.RegionCount;
            var pieceOf = new int[n + 1];
            count = 0;
            var queue = new Queue<int>();
            for (int first = 1; first <= n; first++) {
                if (!marked[first] || pieceOf[first] != 0) {
                    continue;
                }
                pieceOf[first] = ++count;
                queue.Enqueue(first);
                while (queue.Count > 0) {
                    int r = queue.Dequeue();
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if (marked[other] && pieceOf[other] == 0 && _neighborSoft[k] >= SoftEdgesMin) {
                            pieceOf[other] = count;
                            queue.Enqueue(other);
                        }
                    }
                }
            }
            return pieceOf;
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

        /// <summary>
        /// 硬く選んでいない領域(selected が偽)だけを伝って、画像の端か見えない画素に触れる領域へ行けるか。領域ごとに、つながった未選択のかたまりの番号(1 から)を返し、
        /// かたまりが「開いている」(行ける)なら open[かたまり] が真。島が「囲まれている」とは、島のかたまりが開いていないこと(選んだ領域の穴の中にある)。
        /// </summary>
        private int[] UnselectedComponents(bool[] selected, out bool[] open) {
            int n = selected.Length;
            bool[] edge = OpenRegions();
            var comp = new int[n];
            var openList = new List<bool> { false };
            var queue = new Queue<int>();
            for (int s0 = 1; s0 < n; s0++) {
                if (selected[s0] || comp[s0] != 0) continue;
                int id = openList.Count;
                bool o = false;
                comp[s0] = id;
                queue.Enqueue(s0);
                while (queue.Count > 0) {
                    int r = queue.Dequeue();
                    o |= edge[r];
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int nb = _neighbors[k];
                        if (!selected[nb] && comp[nb] == 0) {
                            comp[nb] = id;
                            queue.Enqueue(nb);
                        }
                    }
                }
                openList.Add(o);
            }
            open = openList.ToArray();
            return comp;
        }

        /// <summary>
        /// 領域の代表色 C の色みの成分 C⊥(RGB の平均を引いた成分)が、F の色みの成分 F⊥ の線(0 ≤ t ≤ 1)の上にあるか。t = clamp01((C⊥·F⊥)/|F⊥|²)・残差 |C⊥ − t·F⊥| ≤ WidthMax。
        /// 白・無彩の陰(C⊥ = 0、t = 0)も通る。F⊥ が 0 なら偽。
        /// </summary>
        private static bool OnLine(RegionInfo* table, int r, double fr, double fg, double fb, double widthMax) {
            double fm = (fr + fg + fb) / 3.0;
            double ar = fr - fm, ag = fg - fm, ab = fb - fm;
            double len2 = ar * ar + ag * ag + ab * ab;
            if (!(len2 > 1e-9)) return false;
            double cm = (table[r].R + table[r].G + table[r].B) / 3.0;
            double cr = table[r].R - cm, cg = table[r].G - cm, cb = table[r].B - cm;
            double t = Math.Min(1.0, Math.Max(0.0, (cr * ar + cg * ag + cb * ab) / len2));
            double er = cr - t * ar, eg = cg - t * ag, eb = cb - t * ab;
            return er * er + eg * eg + eb * eb <= widthMax * widthMax;
        }

        private double Chroma(int r) => Math.Sqrt(_lab[r * 3 + 1] * _lab[r * 3 + 1] + _lab[r * 3 + 2] * _lab[r * 3 + 2]);

        /// <summary>
        /// 広さを既定より上げたとき: 選んだ素材のまだ選ばれていない領域(管が落とした陰・ツヤ)だけを足す。
        /// スポイト色からの OkLab の距離の小さい順(同じなら領域番号順)に、候補の面積の累積が t × (候補の面積の合計)に届くまで
        /// (越える領域は足す)。t = (広さ - 既定) / (1 - 既定)。隣接は見ない。ほかの素材の領域は足さない。
        /// </summary>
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

        /// <summary>
        /// 余白として扱う領域の印。クリックが余白の上のとき(余白そのものを塗る)と、余白が無い絵では null。位置の無いゾーンでは余白として扱う。
        /// 選んだ素材と同じ色の余白は塗るが、再着色の統計に数えず(<see cref="SoftEdge.Uncounted"/>)、ひとつながりの所をたどるとき(連続領域・色移りの升)は伝わらない。
        /// 違う色の余白は、つまみで広げるときの候補と累積の分母から外す(<see cref="WidenInMaterial"/>)。
        /// 限界: 画像の 4 辺まで届く平らな服は、画素だけでは余白と見分けられず、余白とみなすことがある。塗り残しは出ないが、しわだけが統計に入るので、地が塗り先より明るく塗られうる。
        /// </summary>
        internal bool[] BackgroundToSkip(ColorZone zone, int w, int h)
        {
            if (_background == null) {
                return null;
            }
            int home = SampleRegion(zone, w, h);
            if (home > 0 && _background[home]) {
                return null;
            }
            return _background;
        }

        internal void WidenInMaterial(bool[] selected, ColorZone zone, bool[] wanted, MaterialTrace trace = null, bool[] skipBackground = null)
        {
            double width = zone.tolerance, standard = ToleranceStandard;
            if (width <= standard) {
                return;
            }
            if (DebugCaptureHooks.WidenTubeMode != 0 && zone.materialTube != null && zone.materialTube.Length >= 3) {
                WidenAlongTube(selected, zone.materialTube, wanted, width, standard, trace, skipBackground);
                return;
            }
            OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float L, out float a, out float b);
            RegionInfo* table = _regions.Regions;
            var candidates = new List<(double d2, int region)>();
            double total = 0;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || !wanted[MaterialOfRegion[r]]) {
                    continue;
                }
                if (skipBackground != null && skipBackground[r]) {
                    trace?.Reject(r, MaterialStage.Widen, MaterialReason.Background);
                    continue;
                }
                double dL = _lab[r * 3] - L, da = _lab[r * 3 + 1] - a, db = _lab[r * 3 + 2] - b;
                candidates.Add((dL * dL + da * da + db * db, r));
                total += table[r].Area;
            }
            candidates.Sort((x, y) => x.d2 != y.d2 ? x.d2.CompareTo(y.d2) : x.region.CompareTo(y.region));
            double limit = (width - standard) / (1 - standard) * total;
            double cumulative = 0;
            int addedCount = 0;
            foreach (var (_, region) in candidates) {
                if (cumulative >= limit) {
                    break;
                }
                selected[region] = true;
                cumulative += table[region].Area;
                addedCount++;
            }
            if (trace != null) {
                double lastDist = addedCount > 0 ? Math.Sqrt(candidates[addedCount - 1].d2) : 0.0;
                for (int k = 0; k < addedCount; k++) {
                    trace.Enter(candidates[k].region, MaterialStage.Widen, MaterialReason.WidenOrder, Math.Sqrt(candidates[k].d2), lastDist);
                }
            }
        }

        /// <summary>
        /// 広さを既定より上げたとき、管そのものを広げる(管が落とした理由と同じ向きに、管のすぐ外から順に入る)。選んだ素材の、まだ選ばれていない領域だけが対象。
        /// s = (広さ − 既定) / (1 − 既定)。明度の範囲の端を、管の端から対象の領域の明度の最小・最大へ s で内挿し、幅のしきいに対する比の上限を 1 から対象の領域の比の最大へ s で内挿する。
        /// 対象は「管が落とした領域」(明度が管の範囲の外か、幅のしきいの外)だけ。管の中にあるのに芯・なだらかな接触の段(<see cref="KeepCoreAndSoftlyJoined"/>)で外れた領域は戻さない(戻すと、広さが既定をわずかでも超えた所で一度に入って飛ぶ)。広げた後は、面の段と同じ単位でそろえ直す(<see cref="AlignWidened"/>)。
        /// 広さが 1 のとき、管が落とした領域の全部が入る。新しい定数は無い。
        /// </summary>
        private void WidenAlongTube(bool[] selected, float[] tube, bool[] wanted, double width, double standard, MaterialTrace trace = null, bool[] skipBackground = null)
        {
            var candidates = new List<(int region, double L, double ratio)>();
            double minL = double.MaxValue, maxL = double.MinValue, maxRatio = 1.0;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || !wanted[MaterialOfRegion[r]]) {
                    continue;
                }
                if (skipBackground != null && skipBackground[r]) {
                    trace?.Reject(r, MaterialStage.Widen, MaterialReason.Background);
                    continue;
                }
                double L = _lab[r * 3];
                double residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out double chroma);
                if (L >= tube[1] && L <= tube[2] && WithinWidth(tube, residual, chroma)) {
                    trace?.MarkKeptOut(r, residual, TubeWidthLimit(tube, chroma));
                    continue;
                }
                double limit = Math.Max(Math.Max(tube[0], TubeWidthFloor), TubeChromaShare * chroma);
                double ratio = residual / limit;
                candidates.Add((r, L, ratio));
                minL = Math.Min(minL, L);
                maxL = Math.Max(maxL, L);
                maxRatio = Math.Max(maxRatio, ratio);
            }
            double lo, hi, ratioLimit;
            double s = Math.Min(1.0, (width - standard) / (1.0 - standard));
            if (s >= 1.0) {
                lo = double.NegativeInfinity;
                hi = double.PositiveInfinity;
                ratioLimit = double.PositiveInfinity;
            } else {
                lo = tube[1] + s * (Math.Min(minL, tube[1]) - tube[1]);
                hi = tube[2] + s * (Math.Max(maxL, tube[2]) - tube[2]);
                ratioLimit = 1.0 + s * (maxRatio - 1.0);
            }
            foreach (var (region, L, ratio) in candidates) {
                if (L >= lo && L <= hi && ratio <= ratioLimit) {
                    selected[region] = true;
                    trace?.Enter(region, MaterialStage.Widen, MaterialReason.WidenAdded, ratio, ratioLimit);
                }
            }
        }

        // 領域の過半が AI 提案の中にある(提案に見えた色の領域)。
        private static bool SeenInProposal(float share) => share >= RegionMap.MajorityShare;

        /// <summary>
        /// 半分以上が AI 提案の中にある領域で、管(陰影の線と幅・明度の範囲)に入るものを、素材に依らず足す。
        /// 部品が明度の谷で別の素材に割れたとき(白と灰・クリームと純白)に、提案の中の分だけ拾う。
        /// </summary>
        /// <summary>
        /// 証拠の段の無彩の守り: 管に色がある(管の結び目の彩度の最大が <see cref="TubeWidthFloor"/> を超える)とき、領域の代表色が無彩の軸のほうが管の中心より近い
        /// (領域の彩度 &lt; 管の中心までの距離)なら true。有彩の素材を選んだときに、提案に見えた別の部品の白・灰・黒を足さないために使う。
        /// 明度に対する割合では見ない: 暗い所では 1〜3 階調の色のにじみ(JPEG)でも割合が大きくなり、黒い布を色のある布と見て、布の一部を外す(2026-12-25 に試して戻した)。
        /// 中心の彩度は管の端(暗部・明部)で 0 へ細る外挿を見ず、結び目の最大で決める。管の端の外の領域は、外挿のために管の中心が軸へ寄るので、守りをすり抜ける(足す側のまま)。
        /// 新しい定数は無い(<see cref="TubeWidthFloor"/> を管に色があるかの下限に使う)。
        /// </summary>
        private bool AxisCloserThanCenter(float[] tube, int r) => AxisCloserThanCenter(tube, r, out _, out _);

        private bool AxisCloserThanCenter(float[] tube, int r, out double chroma, out double residual)
        {
            double a = _lab[r * 3 + 1], b = _lab[r * 3 + 2];
            residual = TubeResidual(tube, _lab[r * 3], a, b, out _);
            chroma = Math.Sqrt(a * a + b * b);
            double knotChroma = 0.0;
            for (int k = 3; k + 2 < tube.Length; k += 3) {
                knotChroma = Math.Max(knotChroma, Math.Sqrt((double)tube[k + 1] * tube[k + 1] + (double)tube[k + 2] * tube[k + 2]));
            }
            return knotChroma > TubeWidthFloor && chroma < residual;
        }

        internal void AddEvidenceInTube(bool[] selected, float[] tube, int[] seenColors, int[] spreadColors, MaterialTrace trace = null)
        {
            for (int r = 1; r < selected.Length; r++)
            {
                if (selected[r] || !InTube(tube, r) || !IsSeenColor(seenColors, r)) continue;
                if (DebugCaptureHooks.EvidenceNeutralGuardOn && AxisCloserThanCenter(tube, r, out double guardChroma, out double guardCenter)) {
                    trace?.Reject(r, MaterialStage.EvidenceSeen, MaterialReason.NeutralGuard, guardChroma, guardCenter);
                    continue;
                }
                selected[r] = true;
                if (trace != null) {
                    double chroma;
                    double residual = TubeResidual(tube, _lab[r * 3], _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma);
                    trace.Enter(r, MaterialStage.EvidenceSeen, MaterialReason.EvidenceSeen, residual, TubeWidthLimit(tube, chroma));
                }
            }
            if (spreadColors == null || spreadColors.Length == 0) {
                return;
            }
            // 提案の中の小さな点と同じ色(8bit に丸めた色)の領域のうち、選んだ領域から同じ色の領域だけを通ってつながる分を足す。
            // つながりを問わないと、同じ色の別の部品(UV の余白など)まで漏れる。
            var candidate = new bool[selected.Length];
            bool any = false;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r] || !InTube(tube, r)) {
                    continue;
                }
                if (DebugCaptureHooks.EvidenceNeutralGuardOn && AxisCloserThanCenter(tube, r, out double guardChroma, out double guardCenter)) {
                    trace?.Reject(r, MaterialStage.EvidenceSpread, MaterialReason.NeutralGuard, guardChroma, guardCenter);
                    continue;
                }
                RegionInfo info = _regions.Regions[r];
                if (Array.BinarySearch(spreadColors, Quantized(info.R, info.G, info.B)) >= 0) {
                    candidate[r] = true;
                    any = true;
                }
            }
            if (!any) {
                return;
            }
            var stack = new Stack<int>();
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r]) {
                    stack.Push(r);
                }
            }
            while (stack.Count > 0) {
                int r = stack.Pop();
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (candidate[nb] && !selected[nb]) {
                        selected[nb] = true;
                        stack.Push(nb);
                        trace?.Enter(nb, MaterialStage.EvidenceSpread, MaterialReason.SpreadConnected);
                    }
                }
            }
            if (trace != null) {
                for (int r = 1; r < selected.Length; r++) {
                    if (candidate[r] && !selected[r]) {
                        trace.Reject(r, MaterialStage.EvidenceSpread, MaterialReason.SpreadDisconnected);
                    }
                }
            }
        }

        // 提案の外へ広げてよい色(0xRRGGBB の昇順・重複なし。無ければ null)。管に入る・選んだ素材の外・提案に見えた領域の色のうち、
        // その色の被覆(提案の中の画素 / 管に入るその色の全画素)が、提案が選んだ素材を見た割合の SpreadMajority 倍以上のもの。
        private int[] SpreadColorsOf(float[] tube, int material, float[] perRegion)
        {
            int n = _regions.RegionCount;
            double seenM = 0.0, areaM = 0.0;
            var seenBy = new Dictionary<int, double>();
            var areaBy = new Dictionary<int, double>();
            for (int r = 1; r <= n; r++) {
                if (!InTube(tube, r)) {
                    continue;
                }
                RegionInfo info = _regions.Regions[r];
                if (MaterialOfRegion[r] == material) {
                    seenM += perRegion[r];
                    areaM += info.Area;
                }
                int q = Quantized(info.R, info.G, info.B);
                seenBy.TryGetValue(q, out double s0);
                seenBy[q] = s0 + perRegion[r];
                areaBy.TryGetValue(q, out double a0);
                areaBy[q] = a0 + info.Area;
            }
            double coverM = areaM > 0.0 ? seenM / areaM : 0.0;
            var colors = new SortedSet<int>();
            for (int r = 1; r <= n; r++) {
                if (MaterialOfRegion[r] == material || !SeenInProposal(perRegion[r] / Math.Max(_regions.Regions[r].Area, 1)) || !InTube(tube, r)) {
                    continue;
                }
                RegionInfo info = _regions.Regions[r];
                int q = Quantized(info.R, info.G, info.B);
                if (areaBy[q] > 0.0 && seenBy[q] / areaBy[q] >= SpreadMajority * coverM) {
                    colors.Add(q);
                }
            }
            if (colors.Count == 0) {
                return null;
            }
            var result = new int[colors.Count];
            colors.CopyTo(result);
            return result;
        }

        /// <summary>
        /// 境の帯(<see cref="SoftEdgeBand"/>)。帯の升(近くの領域の一覧を持つ領域)の印と、領域ごとの選んだ・選んでいない(強さの分子を数える)、
        /// 色の核の幅(色の階調)。一覧そのもの(<see cref="NearRegionLists"/>)は地図の持ち物で、全部の帯が共有する。
        /// </summary>
        internal sealed class SoftEdge {
            /// <summary>領域ごとの「近くの領域」の一覧。帯の升(<see cref="Listed"/>)の分は作り終えている。色移りの升だけの帯では null。</summary>
            public NearRegionLists Lists;
            /// <summary>帯の升 = 強さを「近くの領域の色への近さの比」で決める領域(長さは領域の数 + 1)。帯の写しの間で共有し、書き換えない。</summary>
            public bool[] Listed;
            public bool[] Selected;
            /// <summary>後ろの段が帯の画素として扱う領域(<see cref="Listed"/> と色移りの升)。</summary>
            public bool[] InBand;
            /// <summary>
            /// 帯を作ったときの、領域ごとの重み・代表色・選んだか(添字は領域の番号)。強さの和はこれを一覧の番号で引く。
            /// 帯の写しの間で共有し、書き換えない。帯を作るたびに新しい配列なので、強さ・F の控えの鍵にも使う(参照が同じなら同じ帯)。
            /// </summary>
            public SoftEdgeRegion[] Table;
            public double Width;
            /// <summary>色移りの升(<see cref="TintRegions"/>)。領域ごとの On と選んだ側の色 F。無ければ null。</summary>
            public bool[] TintOn;
            public float[] TintR, TintG, TintB;
            /// <summary>
            /// 塗るが、再着色の統計(基準色・部品ごとの明るさ)には数えない領域。選んだ素材と同じ色の余白と、ツヤとして足した領域。余白は布の何倍も広いことが、
            /// ツヤは白い柄の花びらのように数が多いことがあり、数えると布の濃淡の基準が余白や柄の色になる。部品どうしを 1 つにつなぐ働きは、ほかの選んだ領域と同じ。
            /// 無ければ null。
            /// </summary>
            public bool[] Uncounted;
            /// <summary>クリックした色が選んだ側と少なくとも五分になる、選んだ側の票の倍率(1 以上。1 なら従来の式と 1 ビットも変わらない)。</summary>
            public double Lambda = 1.0;

            /// <summary>
            /// 帯の写し。一覧・帯の升の印・領域の表は読むだけなので共有し、書き足される升の印(InBand)と選んだ領域(Selected)は別の配列に写す。
            /// 色移りの升・数えない領域・倍率は写さない(呼ぶ側が書く)。
            /// </summary>
            public SoftEdge Copy() {
                return new SoftEdge {
                    Lists = Lists, Listed = Listed, Selected = (bool[])Selected.Clone(), InBand = (bool[])InBand.Clone(),
                    Table = Table, Width = Width,
                };
            }
        }

        // 核の打ち切り(幅の何倍まで見るか)。ガウスの 3σ より外の寄与は 1% ほど。
        internal const double SoftEdgeReach = 3.0;

        // 境の帯がなだらかな接触と数える、接する辺の数の下限。
        internal const int SoftEdgeMinContactEdges = 3;

        // 境の帯が伝わるなだらかな接触か: 接触の辺が全部なだらかな組だけ(部品どうしの境は、大半が硬く、ごく一部の辺だけなだらかなことがあり、
        // そこから別の部品へ伝わらないように)。試作の切り替え SoftEdgeAny では、差 12 以下の辺が 1 本でもある組まで広げる。
        private bool SoftEdgeContact(int k) {
            bool soft = DebugCaptureHooks.SoftEdgeAny ? _neighborSoft[k] >= SoftEdgesMin : _neighborSoft[k] >= SoftEdgesMin && _neighborSoft[k] == _neighborContact[k];
            // 辺が 1〜2 本の接触(角・針の穴)は、連続したなだらかさの証拠にしない。根拠: dev_safe/_spike/gradient_2026-12-16/diag/x3_cmp19.txt
            return soft && _neighborContact[k] >= SoftEdgeMinContactEdges;
        }

        private readonly object _nearGate = new object();
        private NearRegionLists _near;

        /// <summary>
        /// 領域ごとの「近くの領域」の一覧(なだらかな接触を伝って届き、色の箱の隙間が reach より小さい領域)。地図の持ち物で、選択・ゾーンに依らない。
        /// 使う領域は、読む前に <see cref="NearRegionLists.Ensure"/> する。持つのは 1 つだけ(幅はふつう変わらない)。
        /// </summary>
        internal NearRegionLists NearRegions(double reach) {
            bool contactAny = DebugCaptureHooks.SoftEdgeAny;
            lock (_nearGate) {
                if (_near == null || _near.Reach != reach || _near.ContactAny != contactAny) {
                    _near = new NearRegionLists(_regions.RegionCount, r => (_regions.Regions[r].BoxMin, _regions.Regions[r].BoxMax), _neighborStart, _neighbors,
                        SoftEdgeContact, reach, contactAny);
                }
                return _near;
            }
        }

        /// <summary>
        /// 境の帯。選んだ領域 s と選んでいない領域 u がなだらかに接する(入力に境が無い)所は、選択が終わる所を段差にせず、
        /// 画素の強さを「近くの領域の色への近さの比」で決める(<see cref="SoftEdgeStrength"/>)。
        /// 境の升 = そのような s と u の両方。帯の升 T = 境の升と、そこからなだらかな接触だけを伝って届く領域のうち、起点の境の升の色の箱との隙間が
        /// 打ち切りの幅(<see cref="SoftEdgeReach"/> × width)より小さいもの。T の升 X ごとに、X 自身と、X からなだらかな接触だけを伝って届き X の箱との隙間が
        /// 打ち切りの幅より小さい領域(選んだ・選んでいない・T の外も含む)を「近くの領域」の一覧にする。width は色の幅の上限(倍率 × WidthMax)で、
        /// 結果は領域の集合と色だけで決まる(番号・走査の順・向きに依らない。一覧は番号の昇順)。境の升が無ければ null。
        /// 領域の数の配列だけを持つ(画素数の大きさの配列は作らない)。
        /// </summary>
        internal SoftEdge SoftEdgeBand(bool[] selected, double width, string zoneId = null) {
            // 帯は、選んだ領域・幅・なだらかな接触の判定(診断の切り替えを含む)だけで決まる。ゾーンごとに直近の数個を持ち、入力が同じ手(許容範囲だけ
            // 動かして選ぶ領域が変わらない手・行き来して前の選び方に戻った手・ほかのゾーンだけ変えた手)は使い回す。強さと F の控えも一緒に残る。
            // 返すのは写し(呼ぶ側が升の印や倍率を書き足すので、控えは書かせない)。
            bool contactAny = DebugCaptureHooks.SoftEdgeAny;
            lock (_bandGate) {
                int k = _bands.FindIndex(held => held.Width == width && held.ContactAny == contactAny && selected.AsSpan().SequenceEqual(held.Selected));
                if (k >= 0) {
                    HeldBand hit = _bands[k];
                    _bands.RemoveAt(k);
                    _bands.Insert(0, hit);
                    return hit.Edge?.Copy();
                }
            }
            SoftEdge built = SoftEdgeBandCompute(selected, width);
            var added = new HeldBand {
                ZoneId = zoneId ?? "", Selected = built != null ? built.Selected : (bool[])selected.Clone(), Width = width, ContactAny = contactAny, Edge = built,
            };
            lock (_bandGate) {
                _bands.Insert(0, added);
                KeepNewestBandsLocked(added.ZoneId, MaxBandsPerZone);
                if (_bands.Count > MaxHeldBands) {
                    HeldBand oldest = _bands[_bands.Count - 1];
                    DropBandsLocked(held => held == oldest);
                }
            }
            return built?.Copy();
        }

        /// <summary>
        /// 前に <see cref="SoftEdgeBand"/> が返した帯 edge(null か、升なしの帯なら、いつも真)を、まだ持っているか。持っていれば、使ったことにして
        /// 一番新しい所へ移す(強さと F の控えが一緒に残る)。
        /// </summary>
        internal bool StillHeld(SoftEdge edge) {
            if (edge == null || edge.Lists == null) {
                return true;
            }
            lock (_bandGate) {
                int k = _bands.FindIndex(held => held.Edge != null && held.Edge.Table == edge.Table);
                if (k > 0) {
                    HeldBand hit = _bands[k];
                    _bands.RemoveAt(k);
                    _bands.Insert(0, hit);
                }
                return k >= 0;
            }
        }

        /// <summary>ゾーンの境の帯。</summary>
        private sealed class HeldBand {
            public string ZoneId;
            public bool[] Selected;
            public double Width;
            public bool ContactAny;
            public SoftEdge Edge;       // null = 帯は無い
        }

        // 持つ帯の数の上限(全部のゾーンの合計)。無くなったゾーンの分は RetainZoneBands が、動かし終えたゾーンの古い分は KeepNewestBand が外す。
        internal const int MaxHeldBands = 32;
        // 1 つのゾーンの、持つ帯の数の上限。許容範囲を既定より下げると、部分が 1 つ外れるごとに帯が替わる。ウィンドウのつまみの既定より下は 21 画素分なので、
        // 行き来してもその全部を作り直さずに済む数にする(3 のときは、行き来のたびに追い出し合って、画面の更新が半分以下になった)。
        internal const int MaxBandsPerZone = 24;

        private readonly object _bandGate = new object();
        private readonly List<HeldBand> _bands = new List<HeldBand>();   // 新しい順

        // 帯を外す(_bandGate を持って呼ぶ)。外した帯の強さ・F の控えは二度と引けない(鍵の表は帯を作るたびに新しい)ので、一緒に手放す。
        private void DropBandsLocked(Predicate<HeldBand> which) {
            for (int k = _bands.Count - 1; k >= 0; k--) {
                if (which(_bands[k])) {
                    SoftEdge edge = _bands[k].Edge;
                    _bands.RemoveAt(k);
                    ReleaseSoftPairsOf(edge);
                }
            }
        }

        // ゾーンの帯を、新しい順に keep 個だけ残す(_bandGate を持って呼ぶ)。
        private void KeepNewestBandsLocked(string zoneId, int keep) {
            List<HeldBand> own = _bands.FindAll(held => held.ZoneId == zoneId);
            if (own.Count > keep) {
                own.RemoveRange(0, keep);
                DropBandsLocked(own.Contains);
            }
        }

        /// <summary>ゾーンの境の帯を、一番新しい 1 つだけにする(動かし終えた後の確定から。帯の控えは大きいので、行き来のための分は残さない)。</summary>
        internal void KeepNewestBand(string zoneId) {
            lock (_bandGate) {
                KeepNewestBandsLocked(zoneId ?? "", 1);
            }
        }

        /// <summary>liveZoneIds に無いゾーンの境の帯を手放す(<see cref="SelectionCache.RetainOnly"/> から)。</summary>
        internal void RetainZoneBands(ICollection<string> liveZoneIds) {
            lock (_bandGate) {
                DropBandsLocked(held => !liveZoneIds.Contains(held.ZoneId));
            }
        }

        // 面の片側(選んだ側・選んでいない側)の、色の平均と広がりを出すための和。
        private struct FaceSide {
            public double Area, R, G, B, RR, GG, BB, RG, GB, BR;

            public void Add(in RegionInfo region) {
                double area = region.Area, r = region.R, g = region.G, b = region.B;
                Area += area;
                R += area * r;
                G += area * g;
                B += area * b;
                RR += area * r * r;
                GG += area * g * g;
                BB += area * b * b;
                RG += area * r * g;
                GB += area * g * b;
                BR += area * b * r;
            }

            // 単位ベクトル (x, y, z) の向きの、色の標準偏差。
            public double Deviation(double x, double y, double z) {
                double mean = (R * x + G * y + B * z) / Area;
                double square = (RR * x * x + GG * y * y + BB * z * z + 2.0 * (RG * x * y + GB * y * z + BR * z * x)) / Area;
                return Math.Sqrt(Math.Max(0.0, square - mean * mean));
            }
        }

        // 面の片側の番号(BandWidthOfSide の添字)。
        private int SideOf(int region, bool[] selected) => 2 * Faces.FaceOfRegion[region] + (selected[region] ? 1 : 0);

        /// <summary>
        /// 面(<see cref="FaceMap"/>)の片側(選んだ側・選んでいない側)ごとの、境の帯の核の幅。上限は width。
        /// 幅が一定だと、色の近い 2 つの平らな面(黒と濃紺など)が接する所で、選んでいない面の全体が薄く塗られる。向かいの面の票が、この面の平均の色で、
        /// 選んでいない側なら塗らない強さ(<see cref="PixelProcessor.RecolorMinStrength"/>)に、選んだ側なら全部塗る強さに収まる、いちばん広い幅にする。
        /// 向かいの面が小さければ票も小さいので、狭まらない。2 つの面の色の広がり(一様に広がっているとみた幅 = 標準偏差の √3 倍)が重なるなら、階調の続きなので狭めない(狭めると、階調の途中に境ができる)。
        /// </summary>
        internal double[] BandWidthOfSide(bool[] selected, double width) {
            var widthOfSide = new double[2 * (Faces.Count + 1)];
            for (int s = 0; s < widthOfSide.Length; s++) {
                widthOfSide[s] = width;
            }
            // 色の集計は、境で向かい合う面だけ(面は数万あり、向かい合うのは一部)。slot は面の番号 → 集計の番号(1 から。0 は集計しない)。
            var slot = new int[Faces.Count + 1];
            int facing = 0;
            for (int r = 1; r < selected.Length; r++) {
                for (int k = _neighborStart[r]; selected[r] && k < _neighborStart[r + 1]; k++) {
                    if (FacesAcross(r, k, selected)) {
                        Need(Faces.FaceOfRegion[r]);
                        Need(Faces.FaceOfRegion[_neighbors[k]]);
                    }
                }
            }
            void Need(int face) {
                if (slot[face] == 0) {
                    slot[face] = ++facing;
                }
            }
            if (facing == 0) {
                return widthOfSide;
            }
            var sides = new FaceSide[2 * (facing + 1)];
            for (int r = 1; r < selected.Length; r++) {
                int s = slot[Faces.FaceOfRegion[r]];
                if (s != 0) {
                    sides[2 * s + (selected[r] ? 1 : 0)].Add(_regions.Regions[r]);
                }
            }
            // 強さは、選んだ票の割合 ρ の smoothstep(ρ / 過半) ≦ 3 (ρ / 過半)²。塗らない強さになる ρ と、選んでいない票に対する選んだ票の比。
            double faint = Math.Sqrt(PixelProcessor.RecolorMinStrength / 3.0) * RegionMap.MajorityShare, odds = faint / (1.0 - faint);
            for (int r = 1; r < selected.Length; r++) {
                if (!selected[r]) {
                    continue;
                }
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    if (!FacesAcross(r, k, selected)) {
                        continue;
                    }
                    int o = _neighbors[k], on = SideOf(r, selected), off = SideOf(o, selected);
                    ref FaceSide a = ref sides[2 * slot[Faces.FaceOfRegion[r]] + 1], b = ref sides[2 * slot[Faces.FaceOfRegion[o]]];
                    double x = b.R / b.Area - a.R / a.Area, y = b.G / b.Area - a.G / a.Area, z = b.B / b.Area - a.B / a.Area;
                    double distance = Math.Sqrt(x * x + y * y + z * z);
                    if (!(distance > Math.Sqrt(3.0) * (a.Deviation(x / distance, y / distance, z / distance) + b.Deviation(x / distance, y / distance, z / distance)))) {
                        continue;
                    }
                    // 両側に同じ幅を使う(違う幅だと、境で強さが一度に変わる)。幅は面の片側ごとに 1 つなので、色の近い面と遠い面の両方に接する面では、遠い面との境で両側の幅が違う。
                    // 境ごとに幅を決めると、色の近い小さな面が並ぶ所で帯が細くなりすぎ、1 階調の揺れが塗る・塗らないに分かれる(試して不採用)。
                    double limit = Math.Min(WidthFor(distance, b.Area / a.Area), WidthFor(distance, a.Area / b.Area / odds));
                    widthOfSide[on] = Math.Min(widthOfSide[on], limit);
                    widthOfSide[off] = Math.Min(widthOfSide[off], limit);
                }
            }
            return widthOfSide;
        }

        // 選んだ領域 r と、その k 番の隣が、境の帯の接触で、選んでいない別の面の領域か。
        private bool FacesAcross(int r, int k, bool[] selected) =>
            !selected[_neighbors[k]] && Faces.FaceOfRegion[r] != Faces.FaceOfRegion[_neighbors[k]] && SoftEdgeContact(k);

        // 距離 distance の色から入る票が、ratio 分の 1 に薄まる核の幅(ratio ≦ 1 なら、どの幅でもよい)。
        private static double WidthFor(double distance, double ratio) => ratio > 1.0 ? distance / Math.Sqrt(2.0 * Math.Log(ratio)) : double.PositiveInfinity;

        private SoftEdge SoftEdgeBandCompute(bool[] selected, double width) {
            if (!(width > 0.0)) {
                return null;
            }
            int regionCount = _regions.RegionCount;
            var boundary = new bool[regionCount + 1];
            bool any = false;
            for (int r = 1; r <= regionCount; r++) {
                if (!selected[r]) {
                    continue;
                }
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (SoftEdgeContact(k) && !selected[nb]) {
                        boundary[r] = true;
                        boundary[nb] = true;
                        any = true;
                    }
                }
            }
            if (!any) {
                return null;
            }
            // 帯の升 = 境の升の一覧に載っている領域。その領域の一覧も要る。
            NearRegionLists lists = NearRegions(SoftEdgeReach * width);
            lists.Ensure(boundary);
            var inBand = new bool[regionCount + 1];
            lists.MarkListed(boundary, inBand);
            lists.Ensure(inBand);
            var table = new SoftEdgeRegion[regionCount + 1];
            RegionInfo* infos = _regions.Regions;
            double[] widthOfSide = BandWidthOfSide(selected, width);
            for (int r = 1; r <= regionCount; r++) {
                table[r] = new SoftEdgeRegion(infos[r].Area, infos[r].R, infos[r].G, infos[r].B, selected[r], widthOfSide[SideOf(r, selected)]);
            }
            return new SoftEdge { Lists = lists, Listed = inBand, Selected = (bool[])selected.Clone(), InBand = inBand, Table = table, Width = width };
        }

        /// <summary>
        /// 境の帯の強さ: 領域 region(帯の升)の画素(色 r, g, b。0〜255)について、近くの領域 r' の「重み × 代表色 m への近さ」
        /// K = 面積 × exp(−|c − m|² / (2 σ²))(RGB のユークリッド距離。σ は region の側の核の幅 <see cref="BandWidthOfSide"/>)の、選んだ領域の和 / 全部の和を ρ とする。
        /// ρ は「なだらかにつながる近い色の画素のうち、選んだ画素の割合」で、面積で重みを掛けるので数画素の切れ端は広い面を動かさない。強さ = smoothstep(min(1, 2ρ))。ρ ≥ 0.5(近い色の画素の過半が選ばれている)なら 1 で、そこから外へだけ落ちる
        /// (0.5 は多数決の点)。分母が 0(下溢れ)のときは、region が選ばれていれば 1、いなければ 0。和は double で番号の昇順に取る。帯の外は 0。
        /// </summary>
        internal float SoftEdgeStrength(SoftEdge edge, int region, int r, int g, int b) {
            if (!edge.Listed[region]) {
                return edge.Selected[region] ? 1f : 0f;
            }
            double inv = edge.Table[region].InvWidth;
            double num = 0.0, den = 0.0;
            byte[] page = edge.Lists.Page(region, out int at, out int count);
            fixed (byte* packed = page)
            fixed (SoftEdgeRegion* table = edge.Table) {
                byte* p = packed + at;
                SoftEdgeRegion* q = table;
                for (int i = 0; i < count; i++) {
                    int step = *p++;    // 前の番号との差(NearRegionLists.Page)
                    if (step >= 128) {
                        step = NearRegionLists.ReadRest(step, ref p);
                    }
                    q += step;
                    double dr = r - q->R, dg = g - q->G, db = b - q->B;
                    double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                    den += q->Weight * e;
                    num += q->SelectedWeight * e;
                }
            }
            if (!(den > 0.0)) {
                return edge.Selected[region] ? 1f : 0f;
            }
            if (num > 0.0 && den - num > 0.0) {
                double un = den - num;
                num = CappedVotes(edge, region, r, g, b, num, un);
                den = num + un;
            }
            return SoftEdgeKernel.Strength(num, den, edge.Lambda);
        }

        // 選んだ側の票の合計 sel を、1 つの領域の面積に上限(SoftEdgeKernel.MostArea)を掛けて数え直した値。un = 選んでいない側の票の合計。
        private static double CappedVotes(SoftEdge edge, int region, int r, int g, int b, double sel, double un) {
            double inv = edge.Table[region].InvWidth, near = 0.0, most = double.PositiveInfinity, votes = 0.0;
            byte[] page = edge.Lists.Page(region, out int at, out int count);
            fixed (byte* packed = page)
            fixed (SoftEdgeRegion* table = edge.Table) {
                for (int pass = 0; pass < 2; pass++) {
                    byte* p = packed + at;
                    SoftEdgeRegion* q = table;
                    for (int i = 0; i < count; i++) {
                        int step = *p++;
                        if (step >= 128) {
                            step = NearRegionLists.ReadRest(step, ref p);
                        }
                        q += step;
                        if (q->SelectedWeight > 0.0 != (pass == 1)) {
                            continue;
                        }
                        double dr = r - q->R, dg = g - q->G, db = b - q->B;
                        double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                        near = pass == 0 ? Math.Max(near, e) : near;
                        votes += Math.Min(q->SelectedWeight, most) * e;
                    }
                    if (!(near > 0.0)) {
                        return sel;
                    }
                    most = SoftEdgeKernel.MostArea(un, near);
                }
            }
            return votes;
        }

        /// <summary>
        /// クリックの倍率 λ: クリックの画素(領域 region・色 r, g, b)が帯の升なら、その色での選んだ領域の票 S と選んでいない領域の票 U(<see cref="SoftEdgeStrength"/> と同じ核)から
        /// λ = max(1, U / S)(クリックの色は、少なくとも五分で選んだ側と見る)。帯の外・U = 0・S = 0 なら 1。
        /// </summary>
        internal double SoftEdgeClickLambda(SoftEdge edge, int region, int r, int g, int b) {
            if (region <= 0 || !edge.Listed[region]) {
                return 1.0;
            }
            double inv = edge.Table[region].InvWidth;
            double sel = 0.0, un = 0.0;
            foreach (int near in edge.Lists.ToArray(region)) {
                SoftEdgeRegion q = edge.Table[near];
                double dr = r - q.R, dg = g - q.G, db = b - q.B;
                double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                sel += q.SelectedWeight * e;
                un += (q.Weight - q.SelectedWeight) * e;
            }
            if (!(sel > 0.0) || !(un > 0.0)) {
                return 1.0;
            }
            return Math.Max(ClickEvenOdds, un / CappedVotes(edge, region, r, g, b, sel, un));
        }

        /// <summary>
        /// 境の帯の画素 p(色 r, g, b)の、混ぜ直しの「選んだ側の色」F。p = s·F + (1 − s)·B(s は <see cref="SoftEdgeStrength"/> と同じ値)と見て、
        /// F − B を、近くの領域の「選んだ色の平均 Fbar − 選んでいない色の平均 Ubar」(同じ一覧・同じ核 K の重みつき平均。double で番号の昇順)で見積もる:
        /// F = p + (1 − s)·(Fbar − Ubar)(成分ごとに 0〜255 へ収める)。s → 1 で F → p(選んだ側の内側と同じ式)、s → 0 で F → p + (Fbar − Ubar)。
        /// 選んだ側か選んでいない側の和が 0 なら F = p。常に true(呼ぶ側を単純にするため)。
        /// </summary>
        internal bool SoftEdgeSource(SoftEdge edge, int region, int r, int g, int b, out float fr, out float fg, out float fb) {
            if (edge.TintOn != null && edge.TintOn[region]) {
                fr = edge.TintR[region]; fg = edge.TintG[region]; fb = edge.TintB[region];
                return true;
            }
            if (!edge.Listed[region]) {
                fr = r;
                fg = g;
                fb = b;
                return true;
            }
            double inv = edge.Table[region].InvWidth;
            SoftEdgeKernel.Sums sums = default;
            byte[] page = edge.Lists.Page(region, out int at, out int count);
            fixed (byte* packed = page)
            fixed (SoftEdgeRegion* table = edge.Table) {
                byte* p = packed + at;
                SoftEdgeRegion* q = table;
                for (int i = 0; i < count; i++) {
                    int step = *p++;    // 前の番号との差(NearRegionLists.Page)
                    if (step >= 128) {
                        step = NearRegionLists.ReadRest(step, ref p);
                    }
                    q += step;
                    double dr = r - q->R, dg = g - q->G, db = b - q->B;
                    double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                    sums.Add(q, q->Weight * e, q->SelectedWeight * e, (q->Weight - q->SelectedWeight) * e);
                }
            }
            double un = sums.Den - sums.Sel;
            sums.Source(edge.Lambda, sums.Sel > 0.0 && un > 0.0 ? CappedVotes(edge, region, r, g, b, sums.Sel, un) : sums.Sel, r, g, b, out fr, out fg, out fb);
            return true;
        }

        // 組の控え((領域, 色) → (強さ, F)。新しい順。空の控えは「組が多すぎて作れない」の印。<see cref="SoftEdgePairMemo"/>)。
        private readonly object _pairGate = new object();
        private readonly List<SoftEdgePairMemo> _pairMemos = new List<SoftEdgePairMemo>();

        /// <summary>
        /// 帯 edge(画像 w × h。rgba は画素ごとの 4 バイト R, G, B, A = Color32 の並び)の、組の控え((領域, 色) → (強さ, F))を借りる(使い終わったら <see cref="SoftEdgePairMemo.Release"/>)。
        /// 同じ帯の控えがあればそれを、無ければ全部の組をまとめて求めて(<see cref="SoftEdgeKernel.FillPairs"/>)一覧へ入れる。
        /// 同じゾーンのほかの帯の控えがあれば、一番新しいものから値の変わらない組を写し、変わった組だけを求める
        /// (<see cref="SoftEdgePairMemo.TryCarry"/>。許容範囲を 1 段動かすと選ぶ領域が少しだけ変わる)。
        /// 近くの領域が無い帯・組が多すぎる帯(表が上限を超える)は null(呼ぶ側は画素ごとに計算する)。多すぎた帯は空の控えを一覧に置いて、手ごとに数え直さない。
        /// </summary>
        internal SoftEdgePairMemo AcquireSoftPairs(SoftEdge edge, byte* rgba, int w, int h) {
            if (edge == null || edge.Lists == null) {
                return null;
            }
            lock (_pairGate) {
                SoftEdgePairMemo known = FindPairMemoLocked(edge, w, h);
                if (known != null) {
                    return known.IsEmpty ? null : known.AddRef();
                }
            }
            SoftEdgePairMemo previous = AcquireNewestOfZone(edge, out SoftEdge before);
            long bandPixels = 0;    // 帯の升の画素の数(領域の表の面積から)。組の数はこれを超えない
            for (int r = 1; r <= _regions.RegionCount; r++) {
                if (edge.Listed[r]) {
                    bandPixels += _regions.Regions[r].Area;
                }
            }
            int maxPairs = (int)Math.Min(SoftEdgePairMemo.MaxPairsFor(SoftEdgePairMemo.MaxTableBytes), bandPixels);
            SoftEdgePairMemo built;
            try {
                built = previous != null
                    ? SoftEdgePairMemo.TryCarry(previous, edge, before.Listed, _regions, rgba, w, h, maxPairs)
                    : SoftEdgePairMemo.TryBuild(edge.Listed, edge.Table, edge.Width, edge.Lambda, _regions.Labels, rgba, w, h, maxPairs);
            } finally {
                previous?.Release();
            }
            if (!built.IsEmpty) {
                try {
                    SoftEdgeKernel.FillPairs(built, edge, PixelProcessor.RecolorMinStrength);
                } catch {
                    built.Release();
                    throw;
                }
            }
            lock (_pairGate) {
                SoftEdgePairMemo known = FindPairMemoLocked(edge, w, h);
                if (known != null) {
                    // 別の仕事が先に同じ控えを入れていた: そちらを使う。
                    built.Release();
                    return known.IsEmpty ? null : known.AddRef();
                }
                _pairMemos.Insert(0, built);
                long budget = SoftEdgePairMemo.BudgetBytesFor((long)w * h);
                long held = 0;
                for (int k = 0; k < _pairMemos.Count; k++) {
                    held += _pairMemos[k].Bytes;
                }
                while (_pairMemos.Count > 1 && (_pairMemos.Count > MaxHeldBands || held > budget)) {
                    SoftEdgePairMemo old = _pairMemos[_pairMemos.Count - 1];
                    _pairMemos.RemoveAt(_pairMemos.Count - 1);
                    held -= old.Bytes;
                    old.Release();
                }
                return built.IsEmpty ? null : built.AddRef();
            }
        }

        /// <summary>
        /// 帯 edge の升の画素(labels・rgba は w × h の画素ごとの領域番号と 4 バイトの色)の F を、まとめて求めて sources へ書く(0 = まだ、の所だけ)。
        /// 値は <see cref="SoftEdgeSource"/> を四捨五入した物と同じ。操作中の縮小の画素は平均した色なので、元の解像度の組の控えに無く、1 画素ずつ求めると
        /// 帯が替わったコマだけ 0.4 秒止まっていた(4096 の黒い布。.NET・16 並列)。組にまとめると、指数関数の項を同じ色の画素で使い回せる。
        /// 書くのは強さ strength が strengthMin より大きい画素だけ(塗らない画素の F は読まれない)。色移りの升(別の式)と、近くの領域の和が 0 の組も
        /// 書かない。書かなかった画素の F が要れば、使う所で 1 つずつ求める。
        /// </summary>
        internal void FillSources(SoftEdge edge, int* labels, byte* rgba, int w, int h, float* strength, float strengthMin, uint* sources) {
            if (edge.Lists == null) {
                return;
            }
            // 求める画素だけ領域の番号を残し、ほかは 0(帯の升でない)にした写し。
            using var wantedBuffer = new NativeBuffer((long)w * h * sizeof(int), NativeUsage.Work);
            int* wanted = (int*)wantedBuffer.Ptr;
            int wantedCount = 0;
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                int found = 0;
                for (int i = y * w, end = i + w; i < end; i++) {
                    int label = labels[i];
                    bool want = sources[i] == 0u && strength[i] > strengthMin && edge.Listed[label] && !(edge.TintOn != null && edge.TintOn[label]);
                    wanted[i] = want ? label : 0;
                    found += want ? 1 : 0;
                }
                if (found > 0) {
                    System.Threading.Interlocked.Add(ref wantedCount, found);
                }
            });
            if (wantedCount == 0) {
                return;
            }
            // 組の数は、求める画素の数を超えない(帯が同じ間は、許容範囲を動かして新しく塗る画素だけなので、組を集める表が小さく済む)。
            using SoftEdgePairMemo pairs = SoftEdgePairMemo.TryBuild(edge.Listed, edge.Table, edge.Width, edge.Lambda, wanted, rgba, w, h,
                Math.Min(wantedCount, SoftEdgePairMemo.MaxPairsFor(SoftEdgePairMemo.MaxTableBytes)));
            if (pairs.IsEmpty) {
                return;
            }
            SoftEdgeKernel.FillPairs(pairs, edge, -1f);     // どの強さの組の F も求める(縮小の画素の強さは、組の強さと別に決まる)
            RowLoop.For(0, h, CoreParallelism.Options(), y => {
                for (int i = y * w, end = i + w; i < end; i++) {
                    if (wanted[i] != 0) {
                        byte* p = rgba + (long)i * 4;
                        int slot = pairs.Find(SoftEdgePairMemo.KeyOf(wanted[i], p[0], p[1], p[2]));
                        sources[i] = slot >= 0 ? *pairs.SourceAt(slot) : 0u;
                    }
                }
            });
        }

        // 帯 edge と同じゾーンのほかの帯の、組の控えのうち一番新しいものを借りる(無ければ null。使い終わったら Release)。before はその帯。
        private SoftEdgePairMemo AcquireNewestOfZone(SoftEdge edge, out SoftEdge before) {
            lock (_bandGate) {
                string zoneId = _bands.Find(held => held.Edge != null && held.Edge.Table == edge.Table)?.ZoneId;
                foreach (HeldBand held in _bands) {
                    before = held.Edge;
                    if (held.ZoneId != zoneId || before == null || before.Table == edge.Table || before.Lists != edge.Lists || before.Width != edge.Width) {
                        continue;
                    }
                    SoftEdgeRegion[] table = before.Table;
                    lock (_pairGate) {
                        SoftEdgePairMemo memo = _pairMemos.Find(m => m.IsOf(table) && !m.IsEmpty);
                        if (memo != null) {
                            return memo.AddRef();
                        }
                    }
                }
            }
            before = null;
            return null;
        }

        /// <summary>地図が持っている組の控えの数(検査用)。</summary>
        internal int SoftPairMemoCount {
            get {
                lock (_pairGate) {
                    return _pairMemos.Count;
                }
            }
        }

        // 一覧から同じ鍵の控えを探し、あれば先頭へ移して返す(_pairGate を持って呼ぶ)。
        private SoftEdgePairMemo FindPairMemoLocked(SoftEdge edge, int w, int h) {
            for (int k = 0; k < _pairMemos.Count; k++) {
                if (_pairMemos[k].Matches(edge.Table, edge.Width, edge.Lambda, w, h)) {
                    SoftEdgePairMemo hit = _pairMemos[k];
                    _pairMemos.RemoveAt(k);
                    _pairMemos.Insert(0, hit);
                    return hit;
                }
            }
            return null;
        }

        // 帯 edge(null 可)の、強さと F の控えを手放す(使っている最中の仕事は自分の参照を持つ)。
        private void ReleaseSoftPairsOf(SoftEdge edge) {
            if (edge == null) {
                return;
            }
            lock (_pairGate) {
                for (int k = _pairMemos.Count - 1; k >= 0; k--) {
                    if (_pairMemos[k].IsOf(edge.Table)) {
                        _pairMemos[k].Release();
                        _pairMemos.RemoveAt(k);
                    }
                }
            }
        }

        /// <summary>組の控えを全部手放す(地図を手放すとき)。使っている最中の仕事は自分の参照を持つので、そちらが返したときに解放される。</summary>
        internal void ReleaseSoftPairs() {
            lock (_pairGate) {
                for (int k = 0; k < _pairMemos.Count; k++) {
                    _pairMemos[k].Release();
                }
                _pairMemos.Clear();
            }
        }

        /// <summary>
        /// 境の帯の強さの控え(スレッドごとに 1 つ)。同じ領域・同じ色の画素は同じ強さなので、直接写像の小さな表(鍵 = 領域の番号と RGB)に覚える。
        /// 衝突したら計算し直して上書きするだけで、結果は <see cref="SoftEdgeStrength"/> と 1 ビットも変わらない。
        /// </summary>
        internal sealed class SoftEdgeMemo {
            private const int Slots = 4096;
            private readonly long[] _keys = new long[Slots];
            private readonly float[] _values = new float[Slots];

            public SoftEdgeMemo() {
                Array.Fill(_keys, -1L);
            }

            public float Strength(MaterialMap map, SoftEdge edge, int region, int r, int g, int b) {
                int rgb = (r << 16) | (g << 8) | b;
                long key = ((long)region << 24) | (uint)rgb;
                int slot = (int)(((uint)region * 2654435761u) ^ ((uint)rgb * 40503u) ^ ((uint)rgb >> 7)) & (Slots - 1);
                if (_keys[slot] == key) {
                    return _values[slot];
                }
                float v = map.SoftEdgeStrength(edge, region, r, g, b);
                _keys[slot] = key;
                _values[slot] = v;
                return v;
            }
        }

        private static int Quantized(float r, float g, float b) {
            return ((int)(r + 0.5f) << 16) | ((int)(g + 0.5f) << 8) | (int)(b + 0.5f);
        }

        // 領域の代表色が管(陰影の線と幅・明度の範囲)に入るか(AddEvidenceInTube と TuneZone が同じ判定を使う)。
        private bool InTube(float[] tube, int r)
        {
            double L = _lab[r * 3];
            if (L < tube[1] || L > tube[2]) return false;
            double residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out double chroma);
            return WithinWidth(tube, residual, chroma);
        }

        // 管の幅の判定。幅は、測った幅と下限の大きい方。彩度の高い素材では線の彩度の割合まで広げる。
        private static bool WithinWidth(float[] tube, double residual, double chroma) {
            return residual <= TubeWidthLimit(tube, chroma);
        }

        private static double TubeWidthLimit(float[] tube, double chroma) {
            return Math.Max(Math.Max(tube[0], TubeWidthFloor), TubeChromaShare * chroma);
        }

        // 管を 2 段に使う。芯 = AI 提案が直接支える範囲(色相の向きの外れが提案から測った幅まで・明度が提案の見た範囲 ± TubeSeenLightMargin)は
        // そのまま選ぶ。芯の外で管に入るだけの領域(幅の下限・彩度の割合・明度の広い余白で入った分)は、選んだ所から「なだらかな接触」で
        // つながる分だけ選ぶ。陰影やグラデーションの続きは境なしで選び、離れた所にある色相や明るさの違う別の色は選ばない。
        // 管の段(ApplyTube)が幅だけで落とした領域(beforeTube にあって、明度は芯の下端から管の上端まで)も、同じ「なだらかな接触」でつながれば戻す。
        // ただし、管の明度の下端より暗い領域は、つながった一続きの過半が下端より明るい所だけ戻す(DropDarkParts)。
        // つながりは到達できるかだけで決まるので、領域の番号(走査の順)に依らない。
        private void KeepCoreAndSoftlyJoined(bool[] selected, float[] tube, MaterialTrace trace = null, bool[] beforeTube = null) {
            double lo = tube[1] + TubeLightMargin - TubeSeenLightMargin;
            double hi = tube[2] - TubeLightMargin + TubeSeenLightMargin;
            double hueWidth = Math.Max(tube[0], TubeHueFloor);
            var outside = new bool[selected.Length];
            // 幅の外で芯の上端より明るい、縁や点でない(AnchorArea 以上の)領域の、あとどれだけなだらかに接すれば戻すか(辺の数。ほかの領域は 0)。
            var needed = new double[selected.Length];
            var queue = new Queue<int>();
            for (int r = 1; r < selected.Length; r++) {
                if (!selected[r]) {
                    // 管の幅が落とした領域も、芯からぼけでつながれば戻す(なだらかな階調の途中の色が、測った幅をわずかに超えてまだらに残るのを防ぐ)。明るい側は、幅の中の領域と同じく管の上端までを戻す
                    // (芯の上端までにすると、網目の布の明るい糸のように、幅も明度も少しずつ外れた画素だけが元の色で残る)。ただし、芯の上端より明るい所は、
                    // 色の違う別の部品かもしれないので、同じ素材の領域と接する長さのうち、選んだ側となだらかに接する割合が SoftMergeContact(素材をまとめる段と同じ)に
                    // 届いたときだけ戻す(硬い輪郭に、なだらかに見える所が数画素あるだけでは続きとみなさない)。
                    if (beforeTube != null && beforeTube[r] && _lab[r * 3] >= lo && _lab[r * 3] <= tube[2]) {
                        outside[r] = true;
                        needed[r] = _lab[r * 3] > hi && _regions.Regions[r].Area >= AnchorArea ? 1.0 : 0.0;
                    }
                    continue;
                }
                double L = _lab[r * 3];
                bool core = L >= lo && L <= hi;
                double tangential = double.NaN;
                if (core) {
                    TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out _, out tangential);
                    core = tangential <= hueWidth;
                }
                if (core) {
                    queue.Enqueue(r);
                } else {
                    outside[r] = true;
                    selected[r] = false;
                    if (trace != null) {
                        if (L < lo) {
                            trace.Drop(r, MaterialStage.KeepCore, MaterialReason.CoreLight, L, lo);
                        } else if (L > hi) {
                            trace.Drop(r, MaterialStage.KeepCore, MaterialReason.CoreLight, L, hi);
                        } else {
                            trace.Drop(r, MaterialStage.KeepCore, MaterialReason.CoreHue, tangential, hueWidth);
                        }
                    }
                }
            }
            DropDarkParts(selected, outside, tube[1]);
            for (int r = 1; r < needed.Length; r++) {
                if (needed[r] > 0.0) {
                    long contact = 0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        contact += selected[_neighbors[k]] || outside[_neighbors[k]] ? _neighborContact[k] : 0;
                    }
                    needed[r] = SoftMergeContact * contact;
                }
            }
            while (queue.Count > 0) {
                int r = queue.Dequeue();
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int other = _neighbors[k];
                    if (!outside[other] || selected[other] || _neighborSoft[k] < SoftEdgesMin) {
                        continue;
                    }
                    needed[other] -= _neighborSoft[k];      // 選んだ領域は 1 度ずつ取り出すので、同じ組は 1 度だけ数える
                    if (needed[other] <= 0.0) {
                        selected[other] = true;
                        queue.Enqueue(other);
                        trace?.Enter(other, MaterialStage.KeepCore, MaterialReason.SoftJoined, _neighborSoft[k], 0.0);
                    }
                }
            }
        }

        // 芯 core と、戻す候補 outside を合わせて、なだらかにつながった一続きごとに見て、明度 darkest(管の下端)より暗い画素が過半の所では、その暗い領域を候補から外す。
        // 影は、明るい地のある布の一部なので、地とつながっている。離れた暗い部品も、その中のいちばん明るい数十画素だけは芯の明度に届くことがあり、
        // そこを足がかりに部品が丸ごと戻ると、布の影として真っ黒に塗られる。色の比が同じなので影としてまとめた素材(_shadeSub)は、暗い側だけの一続きでも影なので数えない。
        private void DropDarkParts(bool[] core, bool[] outside, double darkest) {
            RegionInfo* table = _regions.Regions;
            bool Dark(int r) => _lab[r * 3] < darkest && !_shadeSub[SubOfRegion[r]];
            var reached = new bool[core.Length];
            var joined = new List<int>();
            for (int first = 1; first < core.Length; first++) {
                if (!core[first] || reached[first]) {
                    continue;
                }
                joined.Clear();
                joined.Add(first);
                reached[first] = true;
                long area = 0, dark = 0;
                for (int i = 0; i < joined.Count; i++) {
                    int r = joined[i];
                    area += table[r].Area;
                    dark += Dark(r) ? table[r].Area : 0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int other = _neighbors[k];
                        if ((core[other] || outside[other]) && !reached[other] && _neighborSoft[k] >= SoftEdgesMin) {
                            reached[other] = true;
                            joined.Add(other);
                        }
                    }
                }
                if (dark <= RegionMap.MajorityShare * area) {
                    continue;
                }
                foreach (int r in joined) {
                    if (Dark(r)) {
                        outside[r] = false;
                    }
                }
            }
        }

        // 提案に見えた色の一覧(R・G・B の 3 つ組を R, G, B の順に昇順で並べた int の列)の鍵。領域の代表色の float のビットをそのまま使う(丸めない)。
        internal static void SeenKey(RegionInfo info, out int k0, out int k1, out int k2)
        {
            k0 = BitConverter.SingleToInt32Bits(info.R);
            k1 = BitConverter.SingleToInt32Bits(info.G);
            k2 = BitConverter.SingleToInt32Bits(info.B);
        }

        // 領域の代表色が、保存された「提案に見えた色の一覧」にあるか(二分探索。領域の番号は使わない)。
        private bool IsSeenColor(int[] seenColors, int r)
        {
            if (seenColors == null) return false;
            SeenKey(_regions.Regions[r], out int k0, out int k1, out int k2);
            int lo = 0, hi = seenColors.Length / 3 - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int c = seenColors[mid * 3].CompareTo(k0);
                if (c == 0) c = seenColors[mid * 3 + 1].CompareTo(k1);
                if (c == 0) c = seenColors[mid * 3 + 2].CompareTo(k2);
                if (c == 0) return true;
                if (c < 0) lo = mid + 1; else hi = mid - 1;
            }
            return false;
        }

        // 選んだ素材のうち、色が管の幅から外れる領域と、管の上端より明るい領域を外す。暗い側では外さない: 影は色の比を保ったまま暗くなるので、同じ素材の暗い所は
        // 同じ布の影(提案が見た明度から離れた領域は、次の段 KeepCoreAndSoftlyJoined が、なだらかにつながる分だけ残す)。明るい側は、白に近づくほど色の比が
        // 決まらなくなり、紺と白い布が同じ素材に入ることがあるので、上端で切る。
        internal void ApplyTube(bool[] selected, float[] tube, MaterialTrace trace = null)
        {
            for (int r = 1; r < selected.Length; r++)
            {
                if (!selected[r]) continue;
                double L = _lab[r * 3];
                double residual, chroma;
                if (trace != null) {
                    residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma, out double tangential);
                    trace.Tangential[r] = (float)tangential;
                } else {
                    residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma);
                }
                if (L > tube[2]) {
                    selected[r] = false;
                    trace?.Drop(r, MaterialStage.Tube, MaterialReason.TubeLightHigh, L, tube[2]);
                } else if (!WithinWidth(tube, residual, chroma)) {
                    selected[r] = false;
                    trace?.Drop(r, MaterialStage.Tube, MaterialReason.TubeWidth, residual, TubeWidthLimit(tube, chroma));
                }
            }
        }

        /// <summary>
        /// クリックの素材を決め(AI 提案は投票に使う)、スポイト色をその素材の地色(いちばん大きい領域の色)にする。
        /// px は地図を作った画素(スポイト位置を移すとき、移し先の画素を色で選ぶ。null なら領域の最初の画素)。
        /// </summary>
        public void TuneZone(ColorZone zone, int w, int h, bool* evidence, int evidenceW, int evidenceH, UnityEngine.Color32* px = null)
        {
            int n = _regions.RegionCount;
            int home = zone.HasSampleUV ? HomeRegionOfSample(zone.sampleColor, zone.sampleUV, w, h) : 0;
            if (home <= 0)
            {
                OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float L, out float a, out float b);
                home = NearestRegion(L, a, b);
            }
            if (home <= 0) return;
            float[] perRegion = null;
            if (evidence != null && evidenceW > 0 && evidenceH > 0)
            {
                perRegion = new float[n + 1];
                int* labels = _regions.Labels;
                for (int y = 0; y < evidenceH; y++)
                {
                    int ty = y * h / evidenceH;
                    for (int x = 0; x < evidenceW; x++)
                    {
                        if (!evidence[y * evidenceW + x]) continue;
                        perRegion[labels[ty * w + x * w / evidenceW]] += 1f;
                    }
                }
                perRegion[0] = 0f;
            }
            int material = PickMaterial(home, perRegion);
            UnityEngine.Color pressedColor = zone.sampleColor;
            UnityEngine.Vector2 pressedUv = zone.sampleUV;
            TuneToMaterial(zone, home, material, perRegion, w, h, px);
            // 縁や点を押したら隣の大きな面や提案の素材へ寄せるが、寄せた先を塗っても押した所が塗られないなら、縁ではなく、それ自身の色の線や点。押した領域の素材に戻す。
            if (MaterialOfRegion[home] != material && !IsPainted(SelectedRegions(zone, w, h), home)) {
                zone.sampleColor = pressedColor;
                zone.sampleUV = pressedUv;
                TuneToMaterial(zone, home, MaterialOfRegion[home], perRegion, w, h, px);
            }
        }

        // 押した領域 home が塗られるか: 選んだ領域か、選んだ領域とほかの領域の混色(縁。混色の帯が被覆率で塗る)。混色は、選んだ色が過半のときだけ塗られたとみる
        // (白い布の黒い点を押すと、点の中の濃淡は「白が少しだけ混ざった黒」とも読めるが、塗られる強さはその少しだけで、押した所は元の色のまま残る)。
        // ぼけた縁は何段もの領域に分かれるので、混色の両端は、home の隣ではなく、home の面の外側に接する領域から探す。
        private bool IsPainted(bool[] selected, int home) {
            if (selected[home]) {
                return true;
            }
            int[] face = Faces.FaceOfRegion;
            RegionInfo* table = _regions.Regions;
            // 色(8 bit に丸めた代表色)ごとに 1 つだけ調べる(粗い布では、外側の領域が数万ある)。
            Dictionary<int, int> on = new Dictionary<int, int>(), off = new Dictionary<int, int>();
            for (int r = 1; r < selected.Length; r++) {
                if (face[r] != face[home]) {
                    continue;
                }
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int o = _neighbors[k];
                    if (face[o] != face[home]) {
                        (selected[o] ? on : off).TryAdd(((int)Math.Round(table[o].R) << 16) | ((int)Math.Round(table[o].G) << 8) | (int)Math.Round(table[o].B), o);
                    }
                }
            }
            var pressed = new UnityEngine.Color32((byte)Math.Round(table[home].R), (byte)Math.Round(table[home].G), (byte)Math.Round(table[home].B), 255);
            foreach (int a in on.Values) {
                foreach (int b in off.Values) {
                    if (RegionMap.OnMixtureSegment(pressed, table[a].R, table[a].G, table[a].B, table[b].R, table[b].G, table[b].B, out float share, out _) && share >= RegionMap.MajorityShare && share < 1f) {
                        return true;
                    }
                }
            }
            return false;
        }

        // ゾーンを素材に合わせる: 提案に見えた色で管と色の一覧を作り、クリックの色が素材の色でなければ、スポイト色と位置を素材の地色へ移す。
        private void TuneToMaterial(ColorZone zone, int home, int material, float[] perRegion, int w, int h, UnityEngine.Color32* px) {
            int n = _regions.RegionCount;
            zone.materialTube = perRegion != null ? FitTube(material, perRegion) : null;
            zone.materialSeenColors = null;
            zone.materialSpreadColors = null;
            if (perRegion != null && zone.materialTube != null && zone.materialTube.Length > 3)
            {
                // 提案に見えた(半分以上が提案の中)・管に入る・選んだ素材の外の領域の代表色。重複を除いて昇順に並べて保存する。
                var keys = new List<(int, int, int)>();
                for (int r = 1; r <= n; r++)
                {
                    if (MaterialOfRegion[r] == material) continue;
                    if (!SeenInProposal(perRegion[r] / Math.Max(_regions.Regions[r].Area, 1))) continue;
                    if (!InTube(zone.materialTube, r)) continue;
                    SeenKey(_regions.Regions[r], out int k0, out int k1, out int k2);
                    keys.Add((k0, k1, k2));
                }
                if (keys.Count > 0) {
                    zone.materialSpreadColors = SpreadColorsOf(zone.materialTube, material, perRegion);
                }
                if (keys.Count > 0)
                {
                    keys.Sort();
                    var list = new List<int>();
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (i > 0 && keys[i].Equals(keys[i - 1])) continue;
                        list.Add(keys[i].Item1); list.Add(keys[i].Item2); list.Add(keys[i].Item3);
                    }
                    zone.materialSeenColors = list.ToArray();
                }
            }
            zone.tolerance = ZonesJsonDefaults.Tolerance;
            if (zone.extraSamples != null) zone.extraSamples.Clear();
            // クリックした領域の色が選んだ素材の色なら、スポイト色も位置もクリックしたまま(基準色は利用者がクリックした色から決める)。
            // 置き換えるのは、クリックの色が選んだ素材の色ではないとき(縁・点を踏んで隣の面の素材へ寄せた・投票で別の素材へ移した)だけ。
            // 縁の領域は、塗る側(MaterialOfColor)が隣の大きな面へ移して素材を読み直すので、押した領域が選んだ素材でも、読み直しが別の素材
            // (部品の縁なら余白)になることがある。そのときも地色へ移す。
            if (MaterialOfRegion[home] == material
                && MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h) == material) {
                return;
            }
            RegionInfo* table = _regions.Regions;
            // 地色は、その素材でいちばん大きい領域。
            int largest = GroundRegion(material, 0);
            if (largest == 0) return;
            float alpha = zone.sampleColor.a;
            zone.sampleColor = new UnityEngine.Color(table[largest].R / 255f, table[largest].G / 255f, table[largest].B / 255f, alpha);
            // スポイト位置も地色の領域へ移す(投票で素材を移したとき、元の位置を見て元の素材へ戻らないように)。
            // 移す先は、領域の代表色にいちばん近い色の画素。塗る側は、この画素の色から境の帯の強さを決める(MaterialBandBuild)。領域の端の画素は、ぼけの途中の色のことがあり、
            // 走査で最初に当たった画素にすると、画像の向きによって違う端に当たって、上下を反転した絵で帯の塗りが変わる。
            int* regionOf = _regions.Labels;
            RegionInfo ground = table[largest];
            (int distance, int color, int at) best = (int.MaxValue, 0, -1);
            RowLoop.For(ground.MinY, ground.MaxY + 1, CoreParallelism.Options(), () => (near: (distance: int.MaxValue, color: 0, at: -1), last: -1), (y, found) => {
                for (int i = y * w + ground.MinX, end = y * w + ground.MaxX; i <= end; i++) {
                    if (regionOf[i] != largest) {
                        continue;
                    }
                    int color = px == null ? 0 : (px[i].r << 16) | (px[i].g << 8) | px[i].b;
                    if (color == found.last) {
                        continue;   // 直前に見た画素と同じ色なら、先に見た方が残る
                    }
                    found.last = color;
                    int distance = px == null ? 0 : (int)Math.Round(256.0 * Math.Max(Math.Abs(px[i].r - ground.R), Math.Max(Math.Abs(px[i].g - ground.G), Math.Abs(px[i].b - ground.B))));
                    if ((distance, color, i).CompareTo(found.near) < 0) {
                        found.near = (distance, color, i);
                    }
                }
                return found;
            }, found => {
                lock (this) {
                    if (found.near.at >= 0 && found.near.CompareTo(best) < 0) {
                        best = found.near;
                    }
                }
            });
            int at = best.at;
            if (at >= 0) {
                zone.sampleUV = new UnityEngine.Vector2((at % w + 0.5f) / w, (at / w + 0.5f) / h);
            }
        }

        /// <summary>
        /// 地色の領域: 素材の中の、仲間(sub。0 ならそれを問わない)でいちばん大きい領域。仲間の領域が無ければ素材の全体から。
        /// </summary>
        private int GroundRegion(int material, int sub) {
            RegionInfo* table = _regions.Regions;
            int largest = 0;
            for (int pass = 0; pass < 2 && largest == 0; pass++) {
                for (int r = 1; r <= _regions.RegionCount; r++) {
                    if (MaterialOfRegion[r] != material || (pass == 0 && sub > 0 && SubOfRegion[r] != sub)) {
                        continue;
                    }
                    if (largest == 0 || table[r].Area > table[largest].Area) {
                        largest = r;
                    }
                }
            }
            return largest;
        }

        /// <summary>
        /// ゾーンが選ぶ素材の地色(クリックの色の仲間の中でいちばん大きい領域の代表色)。縁の混色の解析が「素材の色」に使う。
        /// スポイト色はクリックした濃淡のままなので、縁の解析がクリック位置に依らないよう、素材の側から決める。決まらなければスポイト色。
        /// </summary>
        internal UnityEngine.Color GroundColor(ColorZone zone, int w, int h) {
            int mine = MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h);
            if (mine <= 0) {
                return zone.sampleColor;
            }
            int anchor = SampleRegion(zone, w, h);
            int sub = anchor > 0 && MaterialOfRegion[anchor] == mine ? SubOfRegion[anchor] : 0;
            int largest = GroundRegion(mine, sub);
            if (largest == 0) {
                return zone.sampleColor;
            }
            RegionInfo* table = _regions.Regions;
            return new UnityEngine.Color(table[largest].R / 255f, table[largest].G / 255f, table[largest].B / 255f, 1f);
        }

        /// <summary>
        /// クリックした領域の素材。<paramref name="evidencePerRegion"/> は AI 提案の領域ごとの画素数(添字は領域の番号。無ければ null)。
        /// 縁や点(隣の面へ寄せられる小さな領域)をクリックして、寄せた先の素材が提案の中で少数なら、提案の中でいちばん多い素材を選ぶ。
        /// 面をクリックしたときは、提案がどこを覆っていてもクリックの素材。
        /// </summary>
        public int PickMaterial(int homeRegion, float[] evidencePerRegion)
        {
            int mine = MaterialOfRegion[AnchorRegion(homeRegion)];
            if (evidencePerRegion == null) return mine;
            RegionInfo* table = _regions.Regions;
            // 投票は、縁や点の色をクリックしたときの救い。面をクリックした(クリックの領域が小さな縁・点ではなく、アンカーへ移らない)ときは、
            // AI 提案がどこを覆っていても、クリックの素材を選んだとみなす(提案が隣の大きな部品を含む・別の部品へずれることがあるので)。
            if (AnchorRegion(homeRegion) == homeRegion) {
                return mine;
            }
            var share = new double[Count + 1];
            double total = 0.0;
            int n = Math.Min(evidencePerRegion.Length - 1, _regions.RegionCount);
            for (int r = 1; r <= n; r++)
            {
                double v = evidencePerRegion[r];
                if (v <= 0.0) continue;
                share[MaterialOfRegion[r]] += v;
                total += v;
            }
            if (total <= 0.0 || share[mine] >= VoteMinorityShare * total) return mine;
            int best = mine;
            for (int m = 1; m <= Count; m++)
                if (share[m] > share[best]) best = m;
            if (best == mine) return mine;
            // 提案が素材のどれだけを覆うか(提案の中の画素 / 素材の面積)で比べ、クリックの素材の方がよく覆われていれば移さない
            // (提案が大きな別の素材の一部を含むだけのとき、細い縁取りなどのクリックの素材を捨てない)。
            var area = new double[Count + 1];
            for (int r = 1; r <= _regions.RegionCount; r++) area[MaterialOfRegion[r]] += table[r].Area;
            if (share[mine] / Math.Max(area[mine], 1.0) >= share[best] / Math.Max(area[best], 1.0)) return mine;
            return best;
        }
    }
}
