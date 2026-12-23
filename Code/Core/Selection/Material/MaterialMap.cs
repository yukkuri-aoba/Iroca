// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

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
    /// <item>山の中を明度の分布の深い谷で分ける(白・灰・黒は同じ山に入る)。</item>
    /// <item>白に近い素材と、なだらかにつながる素材をまとめる。白い布の影は色づくので、白と影が別の山に分かれるが、
    ///   グラデの続きは同じ素材(なだらかな接触は <see cref="RegionAdjacency.SoftContact"/>)。</item>
    /// </list>
    /// <para>
    /// 選択が「なだらかな接触」(接触の辺が全部なだらかな組)の上で終わる所(入力に境が無い勾配の途中)は、領域の升目をそのまま境にせず、
    /// 境の帯(<see cref="SoftEdgeBand"/>)の画素の強さを「近くの領域の色への近さの比」で決める。領域の面積で重みを掛けた、選んだ領域の核の和 / 全部の和が、
    /// なだらかにつながる近い色の画素のうち選んだ画素の割合 ρ で、核は幅 WidthMax のガウス。強さは smoothstep(min(1, 2ρ))(過半が選ばれていれば 1)。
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
        // 谷の深さ: 谷が両隣の山の低い方のこの割合より低いときだけ、素材を分ける。
        internal const double LightValleyRatio = 0.3;
        // 白に近い素材のまとめ直し: なだらかな接触の長さ / 小さい方の素材の境界の長さ がこれ以上の組。
        internal const double SoftMergeContact = 0.25;
        // 組のどちらかが、色の平面でこの半径以内(白に近い)のときだけ。色のある素材どうしはまとめない(肌と頬の赤みなど)。
        internal const double SoftMergeNeutralRadius = 0.75;
        // 組の色の平面の距離の上限。
        internal const double MergeDistance = 2.0;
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
        // 色の平面で近い組をまとめる条件(縞・市松の 2 トーン): 平面の距離、境界のうち相手との接触の割合、
        // 接触の長さ(同じ面積の正方形の周の何倍か)、面積の釣り合い。
        internal const double InterleaveDistance = 1.0;
        internal const double InterleaveContact = 0.7;
        internal const double InterleaveLength = 3.0;
        internal const double InterleaveArea = 0.25;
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

        // つまみ(zone.tolerance / 既定)が 1 を超えたら、「白へ判定」の接触の敷居を SoftMergeContact / r に下げたときにクリックの素材とつながる素材(推移的)を足す。足した素材は管(ApplyTube・芯)の検定から外す。
        private readonly List<(int a, int b, double ss)> _ladderEdges = new List<(int a, int b, double ss)>();
        private int[] _rootOfSub;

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
            map.Divide();
            return map;
        }

        private void Divide()
        {
            int n = _regions.RegionCount;
            RegionInfo* table = _regions.Regions;
            int size = (int)(PlaneExtent * 2.0 / PlaneCell) + 1;

            // (1) 色の平面の山
            var cellOfRegion = new int[n + 1];
            var planeA = new double[n + 1];
            var planeB = new double[n + 1];
            var hist = new double[size * size];
            for (int r = 1; r <= n; r++)
            {
                double light = Math.Max(_lab[r * 3], PlaneLightFloor);
                double a = _lab[r * 3 + 1] / light, b = _lab[r * 3 + 2] / light;
                double radius = Math.Sqrt(a * a + b * b);
                double scale = Math.Log(1.0 + radius / PlaneChromaScale) / Math.Max(radius, 1e-9);
                planeA[r] = a * scale;
                planeB[r] = b * scale;
                int ix = Clamp((int)((planeA[r] + PlaneExtent) / PlaneCell), size);
                int iy = Clamp((int)((planeB[r] + PlaneExtent) / PlaneCell), size);
                cellOfRegion[r] = iy * size + ix;
                hist[cellOfRegion[r]] += table[r].Area;
            }
            double[] density = Blur2D(hist, size, PlaneBandwidth / PlaneCell);
            int[] peak = ClimbToPeak(density, size);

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
                foreach (int r in regions)
                {
                    int bin = LightBin(r), segment = 0;
                    while (segment < cuts.Count && cuts[segment] <= bin) segment++;
                    MaterialOfRegion[r] = next + segment;
                }
                next += cuts.Count + 1;
            }
            Count = next - 1;
            SubOfRegion = (int[])MaterialOfRegion.Clone();
            MergeMaterials(planeA, planeB);
        }

        // 素材をまとめる(素材の番号は根の番号のまま。飛び番になる)。色の平面で近い組のうち、次のどちらかを満たすもの:
        // - 白に近い素材と、なだらかにつながる素材(白飛びへ続くツヤやグラデの続き)
        // - 互いの境界のほとんどが相手との接触で、接触が面積に比べて長く、面積も釣り合う組(縞・市松の 2 トーン。別の素材ならここまで入り組まない)
        /// <summary>素材をまとめる判定の記録(組ごと。追跡の表示用で、判定には使わない)。</summary>
        internal struct MergeRecord {
            public int A, B;
            public double Distance, RadiusMin, SoftRatio, ContactShare, ContactLength, AreaRatio, WeightA, WeightB;
            public bool SoftToWhite, Interleaved;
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
            if (pairs.Count == 0) return;

            var weight = new double[m];
            var centerA = new double[m];
            var centerB = new double[m];
            for (int r = 1; r <= _regions.RegionCount; r++)
            {
                int k = MaterialOfRegion[r];
                weight[k] += table[r].Area;
                centerA[k] += table[r].Area * planeA[r];
                centerB[k] += table[r].Area * planeB[r];
            }
            var radius = new double[m];
            for (int k = 0; k < m; k++)
            {
                double w = Math.Max(weight[k], 1e-6);
                centerA[k] /= w;
                centerB[k] /= w;
                radius[k] = Math.Sqrt(centerA[k] * centerA[k] + centerB[k] * centerB[k]);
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
                bool softToWhite = distance <= MergeDistance && Math.Min(radius[a], radius[b]) <= SoftMergeNeutralRadius
                    && pairs[key].soft >= SoftMergeContact * Math.Max(1.0, Math.Min(border[a], border[b]));
                bool interleaved = distance <= InterleaveDistance && smaller >= InterleaveArea * Math.Max(weight[a], weight[b])
                    && pairs[key].contact >= InterleaveContact * Math.Max(border[a], border[b])
                    && pairs[key].contact >= InterleaveLength * 4.0 * Math.Sqrt(smaller);
                records.Add(new MergeRecord {
                    A = a, B = b, Distance = distance, RadiusMin = Math.Min(radius[a], radius[b]),
                    SoftRatio = pairs[key].soft / Math.Max(1.0, Math.Min(border[a], border[b])),
                    ContactShare = pairs[key].contact / Math.Max(Math.Max(border[a], border[b]), 1e-9),
                    ContactLength = pairs[key].contact / (4.0 * Math.Sqrt(Math.Max(smaller, 1e-9))),
                    AreaRatio = smaller / Math.Max(Math.Max(weight[a], weight[b]), 1e-9),
                    WeightA = weight[a], WeightB = weight[b], SoftToWhite = softToWhite, Interleaved = interleaved,
                });
                if (!softToWhite && !interleaved && distance <= MergeDistance && Math.Min(radius[a], radius[b]) <= SoftMergeNeutralRadius) {
                    _ladderEdges.Add((a, b, pairs[key].soft / Math.Max(1.0, Math.Min(border[a], border[b]))));
                }
                if (!softToWhite && !interleaved) continue;
                int ra = Find(a), rb = Find(b);
                if (ra != rb) root[rb] = ra;
            }
            MergeRecords = records.ToArray();
            _rootOfSub = new int[m];
            for (int k = 0; k < m; k++) _rootOfSub[k] = Find(k);
            for (int r = 1; r <= _regions.RegionCount; r++) MaterialOfRegion[r] = Find(MaterialOfRegion[r]);
        }

        // つまみの倍率 r(> 1)で敷居を SoftMergeContact / r に下げたときに、wanted の素材とつながる素材(推移的。wanted に無いもの)。無ければ null。
        private bool[] LadderExtra(bool[] wanted, double r) {
            if (_rootOfSub == null || _ladderEdges.Count == 0) return null;
            double threshold = SoftMergeContact / r;
            var all = (bool[])wanted.Clone();
            bool any = false;
            for (bool changed = true; changed;) {
                changed = false;
                foreach (var e in _ladderEdges) {
                    if (e.ss < threshold) continue;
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

        // 山と山の間の谷のうち、十分に深いものの位置(明度のマス)。
        private static List<int> ValleyCuts(double[] d)
        {
            var cuts = new List<int>();
            int last = -1;
            for (int j = 0; j < d.Length; j++)
            {
                if (d[j] <= 0.0) continue;
                bool rising = j == 0 || d[j] >= d[j - 1];
                bool falling = j == d.Length - 1 || d[j] > d[j + 1];
                if (!rising || !falling) continue;
                if (last >= 0)
                {
                    int valley = last;
                    for (int v = last; v <= j; v++)
                        if (d[v] < d[valley]) valley = v;
                    if (d[valley] < LightValleyRatio * Math.Min(d[last], d[j])) cuts.Add(valley);
                }
                last = j;
            }
            return cuts;
        }

        private static double[] GaussianKernel(double sigma)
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

        private static double[] Blur1D(double[] src, int size, double[] kernel)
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

        private static double[] Blur2D(double[] src, int size, double sigma)
        {
            double[] kernel = GaussianKernel(sigma);
            int radius = kernel.Length / 2;
            var rows = new double[size * size];
            var dst = new double[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    double value = src[y * size + x];
                    if (value == 0.0) continue;
                    int k0 = Math.Max(-radius, -x), k1 = Math.Min(radius, size - 1 - x);
                    for (int k = k0; k <= k1; k++) rows[y * size + x + k] += value * kernel[k + radius];
                }
            }
            for (int y = 0; y < size; y++)
            {
                int k0 = Math.Max(-radius, -y), k1 = Math.Min(radius, size - 1 - y);
                for (int k = k0; k <= k1; k++)
                {
                    double w = kernel[k + radius];
                    int from = y * size, to = (y + k) * size;
                    for (int x = 0; x < size; x++) dst[to + x] += rows[from + x] * w;
                }
            }
            return dst;
        }

        // 各マスから、周り 8 マスでいちばん高いマスへ登り、着いた峰のマスの番号を返す。
        private static int[] ClimbToPeak(double[] density, int size)
        {
            var parent = new int[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int here = y * size + x, best = here;
                    double bestValue = density[here];
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= size) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx;
                            if (nx < 0 || nx >= size) continue;
                            double v = density[ny * size + nx];
                            if (v > bestValue)
                            {
                                bestValue = v;
                                best = ny * size + nx;
                            }
                        }
                    }
                    parent[here] = best;
                }
            }
            for (bool changed = true; changed;)
            {
                changed = false;
                for (int i = 0; i < parent.Length; i++)
                {
                    int up = parent[parent[i]];
                    if (up != parent[i])
                    {
                        parent[i] = up;
                        changed = true;
                    }
                }
            }
            return parent;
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

        /// <summary>
        /// スポイト色の素材。スポイト位置があり、その素材がスポイト色を含むならそれ(同じ色の別の素材と迷わない)。
        /// そうでなければ色がいちばん近い領域の素材(スポイト位置が無いゾーン、自動調整が地色へ置き換えたゾーン)。
        /// </summary>
        internal int MaterialOfColor(UnityEngine.Color color, bool hasUv, UnityEngine.Vector2 uv, int w, int h)
        {
            OkLab.RgbToOklab(color.r, color.g, color.b, out float L, out float a, out float b);
            if (hasUv)
            {
                int home = HomeRegionOfUv(uv, w, h);
                if (home > 0)
                {
                    int byUv = MaterialOfRegion[AnchorRegion(home)];
                    for (int r = 1; r <= _regions.RegionCount; r++)
                        if (MaterialOfRegion[r] == byUv && DistanceTo(r, L, a, b) <= SampleOnMaterial) return byUv;
                }
            }
            int nearest = NearestRegion(L, a, b);
            return nearest > 0 ? MaterialOfRegion[nearest] : 0;
        }

        /// <summary>
        /// ゾーンが選ぶ領域(添字は領域の番号)。スポイト色と内部サンプルの素材を全部選ぶ。場所は見ない(同じ色の別部品は同じ素材)。
        /// シード(Shift+クリック)があるときだけ、シードの領域からつながる領域に絞る。
        /// </summary>
        public bool[] SelectedRegions(ColorZone zone, int w, int h) => SelectedRegions(zone, w, h, out _);

        /// <summary>
        /// 同じ。glintDecisive は、ツヤの足し方(<see cref="AddGlints"/>)で「淡い側の、ごく小さいことの免除が決め手で足した領域」の印(仮の選択 E。選んだ領域の部分集合)。
        /// </summary>
        public bool[] SelectedRegions(ColorZone zone, int w, int h, out bool[] glintDecisive, MaterialTrace trace = null)
        {
            int n = _regions.RegionCount;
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
            bool[] ladderExtra = null;
            if (zone.tolerance > ZonesJsonDefaults.Tolerance) {
                ladderExtra = LadderExtra(wanted, zone.tolerance / ZonesJsonDefaults.Tolerance);
            }
            var wantedAll = wanted;
            if (ladderExtra != null) {
                wantedAll = (bool[])wanted.Clone();
                for (int k = 0; k < wantedAll.Length; k++) wantedAll[k] |= ladderExtra[k];
            }
            var selected = new bool[n + 1];
            bool[] skipBackground = BackgroundToSkip(zone, w, h);
            for (int r = 1; r <= n; r++) selected[r] = wanted[MaterialOfRegion[r]] || (wantedAll[MaterialOfRegion[r]] && (skipBackground == null || !skipBackground[r]));
            if (trace != null) {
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
            if (zone.materialTube != null && zone.materialTube.Length > 3 && (zone.materialSeenColors != null || zone.materialSpreadColors != null)) AddEvidenceInTube(selected, zone.materialTube, zone.materialSeenColors, zone.materialSpreadColors, trace);
            glintDecisive = new bool[n + 1];
            AddGlints(selected, glintDecisive, trace);
            WidenInMaterial(selected, zone, wantedAll, trace, skipBackground);
            if (zone.useFloodFill && zone.seedUV.x >= 0f)
            {
                int seed = HomeRegionOfUv(zone.seedUV, w, h);
                if (seed > 0 && selected[seed]) KeepConnected(selected, seed, trace);
            }
            // 余白(背景の面)は、クリックが背景の上でなければ選ばない(素材の統計は変えない。クリックの素材に余白の色が混ざって入っても、最後に外す)。クリックの場所が無いゾーンは従来どおり。
            if (skipBackground != null && zone.HasSampleUV) {
                for (int r = 1; r <= n; r++) {
                    if (selected[r] && skipBackground[r]) {
                        selected[r] = false;
                        trace?.Reject(r, MaterialStage.Widen, MaterialReason.Background);
                    }
                }
            }
            if (trace != null) {
                trace.Finish(selected);
                for (int r = 1; r <= n; r++) {
                    if (glintDecisive[r] && selected[r]) {
                        trace.Flags[r] |= MaterialTrace.FlagDecisive;
                    }
                }
            }
            return selected;
        }

        private void KeepConnected(bool[] selected, int seed, MaterialTrace trace = null)
        {
            var reached = new bool[selected.Length];
            var stack = new Stack<int>();
            reached[seed] = true;
            stack.Push(seed);
            while (stack.Count > 0)
            {
                int r = stack.Pop();
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++)
                {
                    int nb = _neighbors[k];
                    if (selected[nb] && !reached[nb])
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
        /// </summary>
        internal Tint TintRegions(bool[] selected, bool[] glintDecisive = null, MaterialTrace trace = null) {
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
            if (queue.Count == 0) return null;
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
            return result;
        }

        private bool[] _openRegion;

        /// <summary>領域が、画像の端か見えない画素(α = 0)に触れているか。最初に使うときに 1 度だけ求める(領域の数の配列)。</summary>
        private bool[] OpenRegions() {
            if (_openRegion != null) return _openRegion;
            int w = _regions.Width, h = _regions.Height, n = _regions.RegionCount;
            int* labels = _regions.Labels;
            var open = new bool[n + 1];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    int r = labels[y * w + x];
                    if (r <= 0 || open[r]) continue;
                    if (x == 0 || y == 0 || x == w - 1 || y == h - 1
                        || labels[y * w + x - 1] <= 0 || labels[y * w + x + 1] <= 0 || labels[(y - 1) * w + x] <= 0 || labels[(y + 1) * w + x] <= 0) {
                        open[r] = true;
                    }
                }
            }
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
        /// 広さ(許容のスライダー)を既定より下げたときの、スポイト色からの色の差の上限(RGB の最大の差)。既定以上なら -1。
        /// 値に比例して狭まる。領域の中にも色の幅があるので、絞るのは画素単位。0 は何も選ばない(呼ぶ側で扱う)。
        /// </summary>
        public int NarrowLimit(bool[] selected, ColorZone zone)
        {
            double width = zone.tolerance, standard = ToleranceStandard;
            if (width >= standard) return -1;
            double share = Math.Max(width, 0.0) / standard;
            int sr = RoundByte(zone.sampleColor.r), sg = RoundByte(zone.sampleColor.g), sb = RoundByte(zone.sampleColor.b);
            RegionInfo* table = _regions.Regions;
            int farthest = 0;
            for (int r = 1; r < selected.Length; r++)
            {
                if (!selected[r]) continue;
                int lo = table[r].BoxMin, hi = table[r].BoxMax;
                farthest = Math.Max(farthest, Math.Max(Math.Abs((lo & 255) - sr), Math.Abs((hi & 255) - sr)));
                farthest = Math.Max(farthest, Math.Max(Math.Abs(((lo >> 8) & 255) - sg), Math.Abs(((hi >> 8) & 255) - sg)));
                farthest = Math.Max(farthest, Math.Max(Math.Abs(((lo >> 16) & 255) - sb), Math.Abs(((hi >> 16) & 255) - sb)));
            }
            return (int)Math.Floor(share * farthest);
        }

        private static int RoundByte(float c) => Clamp((int)(c * 255f + 0.5f), 256);

        /// <summary>
        /// 広さを既定より上げたとき: 選んだ素材のまだ選ばれていない領域(管が落とした陰・ツヤ)だけを足す。
        /// スポイト色からの OkLab の距離の小さい順(同じなら領域番号順)に、候補の面積の累積が t × (候補の面積の合計)に届くまで
        /// (越える領域は足す)。t = (広さ - 既定) / (1 - 既定)。隣接は見ない。ほかの素材の領域は足さない。
        /// </summary>
        /// <summary>
        /// つまみで広げるとき(ラダー・<see cref="WidenInMaterial"/>)に候補と累積の分母から外す背景の領域の印。背景が無い・クリックが背景の上のとき(今の動きのまま)は null。
        /// 位置の無いゾーン(クリックの場所が無い)は、背景を外す側に倒す。
        /// </summary>
        // クリックの領域が縁の細い領域なら、素材を決めるときと同じく隣の地の領域へ移して(AnchorRegion)背景かを見る。
        private int AnchorOfHome(int home) => home > 0 ? AnchorRegion(home) : 0;

        internal bool[] BackgroundToSkip(ColorZone zone, int w, int h)
        {
            if (_background == null) {
                return null;
            }
            int home = zone.HasSampleUV ? AnchorOfHome(HomeRegionOfUv(zone.sampleUV, w, h)) : 0;
            if (home > 0 && _background[home]) {
                return null;
            }
            // 背景の面の上の小さな部品(平らな地に載った細部)をクリックしたときは、背景が素材の本体なので外さない。
            // 境が過半(MajorityShare)背景に接している領域は、背景の一部とみなす。
            if (home > 0) {
                double toBackground = 0, total = 0;
                for (int k = _neighborStart[home]; k < _neighborStart[home + 1]; k++) {
                    total += _neighborContact[k];
                    if (_background[_neighbors[k]]) {
                        toBackground += _neighborContact[k];
                    }
                }
                if (total > 0 && toBackground >= RegionMap.MajorityShare * total) {
                    return null;
                }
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
        /// 対象は「管が落とした領域」(明度が管の範囲の外か、幅のしきいの外)だけ。管の中にあるのに芯・なだらかな接触の段(<see cref="KeepCoreAndSoftlyJoined"/>)で外れた領域は戻さない(戻すと、広さが既定をわずかでも超えた所で一度に入って飛ぶ)。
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
        /// 境の帯(<see cref="SoftEdgeBand"/>)。帯の升ごとの「近くの領域」の一覧(CSR: Start[r]..Start[r+1] の Near。Start が空なら帯の外)と、
        /// 領域ごとの選んだ・選んでいない(強さの分子を数える)、色の核の幅(色の階調)。
        /// </summary>
        internal sealed class SoftEdge {
            public int[] Start;
            public int[] Near;
            public bool[] Selected;
            /// <summary>帯の升か(領域の数の配列。Start が空でないことと同じ)。</summary>
            public bool[] InBand;
            /// <summary>
            /// 帯を作ったときの、領域ごとの重み・代表色・選んだか(添字は領域の番号)。強さの和はこれを Near の番号で引く。Near と同じ並びに値を写して持つと、
            /// 一覧は領域の数のほぼ 2 乗で増える(4096 で 2,000 万項目を超える)ので、1 項目 4 バイトの番号だけにして値は領域の数だけ持つ。
            /// 帯の写しの間で共有し、書き換えない。強さ・F の控えの鍵にも使う(参照が同じなら同じ帯)。
            /// </summary>
            public SoftEdgeRegion[] Table;
            public double Width;
            /// <summary>色移りの升(<see cref="TintRegions"/>)。領域ごとの On と選んだ側の色 F。無ければ null。</summary>
            public bool[] TintOn;
            public float[] TintR, TintG, TintB;
            /// <summary>クリックした色が選んだ側と少なくとも五分になる、選んだ側の票の倍率(1 以上。1 なら従来の式と 1 ビットも変わらない)。</summary>
            public double Lambda = 1.0;

            /// <summary>
            /// 帯の写し。一覧(Start・Near・Near の値)は読むだけなので共有し、書き足される升の印(InBand)と選んだ領域(Selected)は別の配列に写す。
            /// 色移りの升・倍率は写さない(呼ぶ側が書く)。
            /// </summary>
            public SoftEdge Copy() {
                return new SoftEdge {
                    Start = Start, Near = Near, Selected = (bool[])Selected.Clone(), InBand = (bool[])InBand.Clone(),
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

        /// <summary>
        /// 境の帯の探索が読む形に直した領域のつながり: なだらかな接触(<see cref="SoftEdgeContact"/>)だけの隣の一覧(CSR)と、色の箱。
        /// 箱は成分ごとに 16 ビットの枠へ分けた 64 ビットで持ち、3 成分の比べを 1 回の引き算で済ませる。
        /// 探索は同じ隣を億の単位で見るので、接触の判定と箱のほどきを先に済ませておく。大きさは領域と隣の数で、寿命は 1 回の SoftEdgeBandCompute の間だけ。
        /// </summary>
        private sealed class SoftGraph {
            // 枠ごとの最上位のビット。値は 0〜255 なので、これを足してから引くと、枠をまたぐ借りが起きず「引かれる数 >= 引く数」がこのビットに残る。
            private const ulong Guard = 0x0000800080008000UL;

            public readonly int[] Start;
            public readonly int[] Neighbors;
            private readonly ulong[] _low, _high;
            private readonly int _gapMax;

            public SoftGraph(MaterialMap map, double reach) {
                int n = map._regions.RegionCount;
                RegionInfo* table = map._regions.Regions;
                Start = new int[n + 2];
                for (int r = 1; r <= n; r++) {
                    int kept = 0;
                    for (int k = map._neighborStart[r]; k < map._neighborStart[r + 1]; k++) {
                        if (map.SoftEdgeContact(k)) {
                            kept++;
                        }
                    }
                    Start[r + 1] = Start[r] + kept;
                }
                Neighbors = new int[Start[n + 1]];
                _low = new ulong[n + 1];
                _high = new ulong[n + 1];
                for (int r = 1; r <= n; r++) {
                    int at = Start[r];
                    for (int k = map._neighborStart[r]; k < map._neighborStart[r + 1]; k++) {
                        if (map.SoftEdgeContact(k)) {
                            Neighbors[at++] = map._neighbors[k];
                        }
                    }
                    _low[r] = Spread(table[r].BoxMin);
                    _high[r] = Spread(table[r].BoxMax);
                }
                // 隙間は整数なので、「隙間 < reach」は「隙間 <= reach より小さい最大の整数」と同じ。0 未満(重なり)はいつも届く。
                _gapMax = (int)Math.Min(255.0, Math.Ceiling(reach) - 1.0);
            }

            /// <summary>起点の箱を隙間の上限だけ広げた範囲(<see cref="Within"/> に渡す)。</summary>
            public void Range(int origin, out ulong low, out ulong high) {
                low = 0UL;
                high = 0UL;
                for (int shift = 0; shift < 48; shift += 16) {
                    int lo = (int)((_low[origin] >> shift) & 255UL), hi = (int)((_high[origin] >> shift) & 255UL);
                    low |= (ulong)(uint)Math.Max(0, lo - _gapMax) << shift;
                    high |= (ulong)(uint)Math.Min(255, hi + _gapMax) << shift;
                }
                high |= Guard;
            }

            /// <summary>領域 r の箱が、3 成分とも範囲に掛かるか。箱どうしの隙間(RGB の各成分の隙間の最大。重なる成分は 0)が打ち切りの幅より小さいことと同じ。</summary>
            public bool Within(int r, ulong low, ulong high) {
                return ((high - _low[r]) & ((_high[r] | Guard) - low) & Guard) == Guard;
            }

            private static ulong Spread(int rgb) {
                return (uint)(rgb & 255) | ((ulong)(uint)((rgb >> 8) & 255) << 16) | ((ulong)(uint)((rgb >> 16) & 255) << 32);
            }
        }

        // 並列の仕事ごとの探索の控え。持ち主は SoftEdgeBandCompute の Parallel.For の仕事(スレッド)ごとで、寿命は 1 回の SoftEdgeBandCompute の間だけ
        // (領域の数の並び 2 本。領域ごとの List を作らず、SoftEdgeBandCompute の 2 回の Parallel.For で袋に戻して使い回す)。
        private sealed class SoftReachScratch {
            /// <summary>届いた領域の印(1 領域 1 ビット)。番号の昇順に取り出しながら消すので、呼び出しの間はいつも全部 0。</summary>
            public readonly ulong[] Seen;
            /// <summary>届いた領域の並び(先頭 Count 個。探索の後は番号の昇順)。1 つの探索で届く領域は重ならないので、領域の数を超えない。</summary>
            public readonly int[] Found;
            /// <summary>塊の結果を詰める作業用の並び(倍々に伸ばし、塊をまたいで使い回す。塊が終わるたびにちょうどの長さへ写す)。</summary>
            public int[] Chunk = new int[1024];
            public int Count;

            public SoftReachScratch(int regionCount) {
                Seen = new ulong[(regionCount >> 6) + 1];
                Found = new int[regionCount + 1];
            }
        }

        // origin から、なだらかな接触だけを伝って届く領域(選んだ・選んでいないを問わない)のうち、origin の箱との隙間が打ち切りの幅より小さいもの(origin 自身を含む)。
        // 結果は scratch.Found の先頭 scratch.Count 個に、番号の昇順で入る(印のビットを下から読むので、並べ替えは要らない)。
        private static void SoftReach(int origin, SoftGraph graph, SoftReachScratch scratch) {
            int[] start = graph.Start, neighbors = graph.Neighbors, found = scratch.Found;
            ulong[] seen = scratch.Seen;
            graph.Range(origin, out ulong low, out ulong high);
            int count = 0;
            found[count++] = origin;
            seen[origin >> 6] |= 1UL << (origin & 63);
            int wordMin = origin >> 6, wordMax = wordMin;
            for (int head = 0; head < count; head++) {
                int at = found[head];
                int end = start[at + 1];
                for (int k = start[at]; k < end; k++) {
                    int nb = neighbors[k];
                    int word = nb >> 6;
                    ulong bit = 1UL << (nb & 63);
                    if ((seen[word] & bit) == 0UL && graph.Within(nb, low, high)) {
                        seen[word] |= bit;
                        found[count++] = nb;
                        wordMin = Math.Min(wordMin, word);
                        wordMax = Math.Max(wordMax, word);
                    }
                }
            }
            int n = 0;
            for (int word = wordMin; word <= wordMax; word++) {
                ulong bits = seen[word];
                if (bits == 0UL) {
                    continue;
                }
                seen[word] = 0UL;
                do {
                    ulong lowest = bits & (~bits + 1UL);
                    found[n++] = (word << 6) + Bits.PopCount(lowest - 1UL);
                    bits ^= lowest;
                } while (bits != 0UL);
            }
            scratch.Count = count;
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
        internal SoftEdge SoftEdgeBand(bool[] selected, double width) {
            // 帯は、選んだ領域・幅・なだらかな接触の判定(診断の切り替えを含む)だけで決まる。同じ入力なら、直前に作った帯を使い回す
            // (色だけ変えた手・許容範囲を元に戻した手は選びが同じ)。返すのは作り直した体裁の写し(呼ぶ側が升の印や倍率を書き足すので、控えは書かせない)。
            bool contactAny = DebugCaptureHooks.SoftEdgeAny;
            lock (_bandGate) {
                if (_bandSelected != null && width == _bandWidth && contactAny == _bandContactAny
                    && selected.AsSpan().SequenceEqual(_bandSelected)) {
                    return _bandEdge?.Copy();
                }
            }
            SoftEdge built = SoftEdgeBandCompute(selected, width);
            lock (_bandGate) {
                _bandSelected = (bool[])selected.Clone();
                _bandWidth = width;
                _bandContactAny = contactAny;
                _bandEdge = built;
            }
            return built?.Copy();
        }

        private readonly object _bandGate = new object();
        private bool[] _bandSelected;
        private double _bandWidth;
        private bool _bandContactAny;
        private SoftEdge _bandEdge;

        private SoftEdge SoftEdgeBandCompute(bool[] selected, double width) {
            if (!(width > 0.0)) {
                return null;
            }
            int regionCount = _regions.RegionCount;
            double reach = SoftEdgeReach * width;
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
            // 領域ごとの届く先の探索は互いに独立なので、領域の範囲ごとに並列に回す(探索の控えは並列の仕事ごと)。
            // 帯の升への印は true を書くだけ。一覧は領域の番号の順に並べるので、結果は直列のときと 1 つも違わない。
            // 一覧の合計は領域の数の 2 乗で増え(8192 で 1 億項目)、領域ごとの List・倍々の伸び・ToArray の写しで GB を捨てていた。
            // 探索は 2 回: (a) 境から帯の升の印、(b) 帯の升ごとの一覧を、連続した領域の塊ごとに 1 本の並び(塊の中は番号の昇順)へ詰める。
            // 塊の長さが分かったら一覧の始まりの位置が決まるので、結果の配列を正しい大きさで 1 回だけ確保し、塊の並びをそのまま写す。
            var inBand = new bool[regionCount + 1];
            var po = CoreParallelism.Options();
            var graph = new SoftGraph(this, reach);
            // 探索の控えは 2 回の Parallel.For で使い回す(持ち主はこの呼び出し。終われば捨てる)。
            var scratchPool = new System.Collections.Concurrent.ConcurrentBag<SoftReachScratch>();
            Parallel.For(1, regionCount + 1, po, () => scratchPool.TryTake(out var pooled) ? pooled : new SoftReachScratch(regionCount), (o, state, scratch) => {
                if (boundary[o]) {
                    SoftReach(o, graph, scratch);
                    for (int i = 0; i < scratch.Count; i++) {
                        inBand[scratch.Found[i]] = true;
                    }
                }
                return scratch;
            }, scratch => scratchPool.Add(scratch));
            // 帯の升ごとの一覧の長さは start[x + 1] に仮置きし、あとで累積して始まりの位置にする。
            var start = new int[regionCount + 2];
            int chunkSize = Math.Max(16, regionCount / (Math.Max(1, Environment.ProcessorCount) * 8));
            int chunkCount = (regionCount + chunkSize - 1) / chunkSize;
            // 塊ごとの結果(ちょうどの長さ)。持ち主はこの呼び出しで、結果の配列へ写したら捨てる。
            var chunkOut = new int[chunkCount][];
            Parallel.For(0, chunkCount, po, () => scratchPool.TryTake(out var pooled) ? pooled : new SoftReachScratch(regionCount), (c, state, scratch) => {
                int lo = 1 + c * chunkSize, hi = Math.Min(regionCount + 1, lo + chunkSize);
                int pos = 0;
                for (int x = lo; x < hi; x++) {
                    if (!inBand[x]) {
                        continue;
                    }
                    SoftReach(x, graph, scratch);
                    if (pos + scratch.Count > scratch.Chunk.Length) {
                        Array.Resize(ref scratch.Chunk, Math.Max(scratch.Chunk.Length * 2, pos + scratch.Count));
                    }
                    Array.Copy(scratch.Found, 0, scratch.Chunk, pos, scratch.Count);
                    pos += scratch.Count;
                    start[x + 1] = scratch.Count;
                }
                var exact = new int[pos];
                Array.Copy(scratch.Chunk, exact, pos);
                chunkOut[c] = exact;
                return scratch;
            }, scratch => scratchPool.Add(scratch));
            for (int x = 1; x <= regionCount; x++) {
                start[x + 1] += start[x];
            }
            int total = start[regionCount + 1];
            var table = new SoftEdgeRegion[regionCount + 1];
            RegionInfo* infos = _regions.Regions;
            for (int r = 1; r <= regionCount; r++) {
                table[r] = new SoftEdgeRegion(infos[r].Area, infos[r].R, infos[r].G, infos[r].B, selected[r]);
            }
            var edge = new SoftEdge { Start = start, Selected = (bool[])selected.Clone(), InBand = inBand, Table = table, Width = width };
            var nearIds = new int[total];
            // 書き込み先は塊ごとに重ならない範囲(塊の最初の領域の start から)。
            Parallel.For(0, chunkCount, po, c => {
                int[] ids = chunkOut[c];
                Array.Copy(ids, 0, nearIds, start[1 + c * chunkSize], ids.Length);
                chunkOut[c] = null;
            });
            edge.Near = nearIds;
            return edge;
        }

        /// <summary>
        /// 境の帯の強さ: 領域 region(帯の升)の画素(色 r, g, b。0〜255)について、近くの領域 r' の「重み × 代表色 m への近さ」
        /// K = 面積 × exp(−|c − m|² / (2 width²))(RGB のユークリッド距離)の、選んだ領域の和 / 全部の和を ρ とする。
        /// ρ は「なだらかにつながる近い色の画素のうち、選んだ画素の割合」で、面積で重みを掛けるので数画素の切れ端は広い面を動かさない。強さ = smoothstep(min(1, 2ρ))。ρ ≥ 0.5(近い色の画素の過半が選ばれている)なら 1 で、そこから外へだけ落ちる
        /// (0.5 は多数決の点)。分母が 0(下溢れ)のときは、region が選ばれていれば 1、いなければ 0。和は double で番号の昇順に取る。帯の外は 0。
        /// </summary>
        internal float SoftEdgeStrength(SoftEdge edge, int region, int r, int g, int b) {
            double inv = 1.0 / (2.0 * edge.Width * edge.Width);
            double num = 0.0, den = 0.0;
            int end = edge.Start[region + 1];
            fixed (int* near = edge.Near)
            fixed (SoftEdgeRegion* table = edge.Table) {
                for (int i = edge.Start[region]; i < end; i++) {
                    SoftEdgeRegion* q = table + near[i];
                    double dr = r - q->R, dg = g - q->G, db = b - q->B;
                    double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                    den += q->Weight * e;
                    num += q->SelectedWeight * e;
                }
            }
            if (!(den > 0.0)) {
                return edge.Selected[region] ? 1f : 0f;
            }
            double t = Math.Min(1.0, (edge.Lambda > 1.0 ? SoftEdgeVote(edge.Lambda * num, den - num) : num / den) / RegionMap.MajorityShare);
            return (float)(t * t * (3.0 - 2.0 * t));
        }

        // 選んだ側の票 sel(倍率を掛けた後)と選んでいない側の票 un の、選んだ側の割合。
        private static double SoftEdgeVote(double sel, double un) {
            return sel / (sel + un);
        }

        /// <summary>
        /// クリックの倍率 λ: クリックの画素(領域 region・色 r, g, b)が帯の升なら、その色での選んだ領域の票 S と選んでいない領域の票 U(<see cref="SoftEdgeStrength"/> と同じ核)から
        /// λ = max(1, U / S)(クリックの色は、少なくとも五分で選んだ側と見る)。帯の外・U = 0・S = 0 なら 1。
        /// </summary>
        internal double SoftEdgeClickLambda(SoftEdge edge, int region, int r, int g, int b) {
            if (region <= 0 || region >= edge.Start.Length - 1 || edge.Start[region + 1] <= edge.Start[region]) {
                return 1.0;
            }
            double inv = 1.0 / (2.0 * edge.Width * edge.Width);
            double sel = 0.0, un = 0.0;
            for (int i = edge.Start[region]; i < edge.Start[region + 1]; i++) {
                SoftEdgeRegion q = edge.Table[edge.Near[i]];
                double dr = r - q.R, dg = g - q.G, db = b - q.B;
                double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                sel += q.SelectedWeight * e;
                un += (q.Weight - q.SelectedWeight) * e;
            }
            if (!(sel > 0.0) || !(un > 0.0)) {
                return 1.0;
            }
            return Math.Max(ClickEvenOdds, un / sel);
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
            double inv = 1.0 / (2.0 * edge.Width * edge.Width);
            double den = 0.0, selSum = 0.0, selR = 0.0, selG = 0.0, selB = 0.0, unSum = 0.0, unR = 0.0, unG = 0.0, unB = 0.0;
            int end = edge.Start[region + 1];
            fixed (int* near = edge.Near)
            fixed (SoftEdgeRegion* table = edge.Table) {
                for (int i = edge.Start[region]; i < end; i++) {
                    SoftEdgeRegion* q = table + near[i];
                    double dr = r - q->R, dg = g - q->G, db = b - q->B;
                    double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                    double k = q->Weight * e, sel = q->SelectedWeight * e, un = (q->Weight - q->SelectedWeight) * e;
                    den += k;
                    selSum += sel;
                    selR += sel * q->R;
                    selG += sel * q->G;
                    selB += sel * q->B;
                    unSum += un;
                    unR += un * q->R;
                    unG += un * q->G;
                    unB += un * q->B;
                }
            }
            fr = r;
            fg = g;
            fb = b;
            if (!(selSum > 0.0) || !(unSum > 0.0)) {
                return true;
            }
            double t = Math.Min(1.0, (edge.Lambda > 1.0 ? SoftEdgeVote(edge.Lambda * selSum, unSum) : selSum / den) / RegionMap.MajorityShare);
            double rest = 1.0 - t * t * (3.0 - 2.0 * t);
            fr = (float)Math.Max(0.0, Math.Min(255.0, r + rest * (selR / selSum - unR / unSum)));
            fg = (float)Math.Max(0.0, Math.Min(255.0, g + rest * (selG / selSum - unG / unSum)));
            fb = (float)Math.Max(0.0, Math.Min(255.0, b + rest * (selB / selSum - unB / unSum)));
            return true;
        }

        // 画素ごとの F(<see cref="SoftEdgeSource"/> を四捨五入した色)の控え(新しい順。<see cref="SoftEdgeSourceMemo"/>)。
        private readonly object _sourceGate = new object();
        private readonly List<SoftEdgeSourceMemo> _sourceMemos = new List<SoftEdgeSourceMemo>();

        /// <summary>
        /// 帯 edge(画像 w × h)の、画素ごとの F の控えを借りる(使い終わったら <see cref="SoftEdgeSourceMemo.Release"/>)。同じ帯(一覧・幅・倍率が同じ)の控えが
        /// あればそれを、無ければ作って控えの一覧へ入れる。近くの領域が無い帯・上限(<see cref="SoftEdgeSourceMemo.MaxEntriesFor"/>)を超える帯は null(控えずに計算する)。
        /// 領域の表の面積から、画素を数えずに上限を見積もる。
        /// </summary>
        internal SoftEdgeSourceMemo AcquireSoftSource(SoftEdge edge, int w, int h) {
            if (edge == null || edge.Near.Length == 0) {
                return null;
            }
            lock (_sourceGate) {
                for (int k = 0; k < _sourceMemos.Count; k++) {
                    if (_sourceMemos[k].Matches(edge, w, h)) {
                        SoftEdgeSourceMemo hit = _sourceMemos[k];
                        _sourceMemos.RemoveAt(k);
                        _sourceMemos.Insert(0, hit);
                        return hit.AddRef();
                    }
                }
            }
            long pixels = (long)w * h;
            long maxEntries = SoftEdgeSourceMemo.MaxEntriesFor(pixels);
            long estimate = SoftEdgePixelEstimate(edge);
            if (estimate == 0 || estimate > maxEntries) {
                return null;
            }
            SoftEdgeSourceMemo built = SoftEdgeSourceMemo.TryBuild(edge, _regions.Labels, w, h, maxEntries);
            if (built == null) {
                return null;
            }
            lock (_sourceGate) {
                for (int k = 0; k < _sourceMemos.Count; k++) {
                    if (_sourceMemos[k].Matches(edge, w, h)) {
                        // 別の仕事が先に同じ控えを入れていた: そちらを使う。
                        built.Release();
                        SoftEdgeSourceMemo hit = _sourceMemos[k];
                        _sourceMemos.RemoveAt(k);
                        _sourceMemos.Insert(0, hit);
                        return hit.AddRef();
                    }
                }
                _sourceMemos.Insert(0, built);
                long budget = SoftEdgeSourceMemo.BudgetBytesFor(pixels);
                long held = 0;
                for (int k = 0; k < _sourceMemos.Count; k++) {
                    held += _sourceMemos[k].Bytes;
                }
                while (_sourceMemos.Count > 1 && (_sourceMemos.Count > SoftEdgeSourceMemo.MaxHeld || held > budget)) {
                    SoftEdgeSourceMemo old = _sourceMemos[_sourceMemos.Count - 1];
                    _sourceMemos.RemoveAt(_sourceMemos.Count - 1);
                    held -= old.Bytes;
                    old.Release();
                }
                return built.AddRef();
            }
        }

        // 帯の升の領域の画素の数(領域の表の面積から、画素を数えずに見積もる)。領域の数だけ回るので、同じ帯(一覧 Start が同じ)の間は直前の値を使い回す
        // (手ごとに 2 回借りる。領域の数が多い地図の Mono では、1 回で数 ms かかる)。値は領域の表と Start だけで決まる。
        private sealed class PixelEstimateMemo {
            public int[] Start;
            public long Value;
        }

        private PixelEstimateMemo _pixelEstimate;

        private long SoftEdgePixelEstimate(SoftEdge edge) {
            PixelEstimateMemo known = System.Threading.Volatile.Read(ref _pixelEstimate);
            if (known != null && ReferenceEquals(known.Start, edge.Start)) {
                return known.Value;
            }
            long estimate = 0;
            RegionInfo* table = _regions.Regions;
            for (int r = 1; r <= _regions.RegionCount; r++) {
                if (edge.Start[r + 1] > edge.Start[r]) {
                    estimate += table[r].Area;
                }
            }
            System.Threading.Volatile.Write(ref _pixelEstimate, new PixelEstimateMemo { Start = edge.Start, Value = estimate });
            return estimate;
        }

        // 組の控え((領域, 色) → (強さ, F)。新しい順。空の控えは「組が多すぎて作れない」の印。<see cref="SoftEdgePairMemo"/>)。画素ごとの控えが作れない帯だけ。
        private readonly object _pairGate = new object();
        private readonly List<SoftEdgePairMemo> _pairMemos = new List<SoftEdgePairMemo>();

        /// <summary>
        /// 帯 edge(画像 w × h。rgba は画素ごとの 4 バイト R, G, B, A = Color32 の並び)の、組の控え((領域, 色) → (強さ, F))を借りる(使い終わったら <see cref="SoftEdgePairMemo.Release"/>)。
        /// 画素ごとの控え(<see cref="AcquireSoftSource"/>)が作れる帯・近くの領域が無い帯・組が多すぎる帯(表が上限を超える・1 つの組が平均
        /// <see cref="SoftEdgePairMemo.PixelsPerPairMin"/> 画素に満たない)は null(呼ぶ側は画素ごとの控え、それも作れなければ今までどおりのスレッドごとの控えへ落ちる)。
        /// 同じ帯の控えがあればそれを、無ければ作って一覧へ入れる。組が多すぎた帯は空の控えを一覧に置いて、手ごとに数え直さない。
        /// </summary>
        internal SoftEdgePairMemo AcquireSoftPairs(SoftEdge edge, byte* rgba, int w, int h) {
            if (edge == null || edge.Near.Length == 0) {
                return null;
            }
            long pixels = (long)w * h;
            long estimate = SoftEdgePixelEstimate(edge);
            // 画素ごとの控えが作れる帯(上限に収まる)は、そちらを使う(今までどおり)。組の控えは、画素ごとの控えが上限を超える帯のためのもの
            // (画素ごとの控えが作れる帯で組の控えを先に使うと、許容範囲の手が遅くなる被写体があった。実測は dev_safe の記録)。
            if (estimate <= SoftEdgeSourceMemo.MaxEntriesFor(pixels)) {
                return null;
            }
            lock (_pairGate) {
                SoftEdgePairMemo known = FindPairMemoLocked(edge, w, h);
                if (known != null) {
                    return known.IsEmpty ? null : known.AddRef();
                }
            }
            // 組の数の上限: 表が 32MB に収まり、かつ 1 つの組が平均 PixelsPerPairMin 画素以上を受け持つこと(組が画素に近い帯は、集めるだけ損)。
            int maxPairs = estimate == 0 ? 0 : (int)Math.Min(SoftEdgePairMemo.MaxPairsFor(SoftEdgePairMemo.MaxTableBytes), estimate / SoftEdgePairMemo.PixelsPerPairMin);
            SoftEdgePairMemo built = SoftEdgePairMemo.TryBuild(edge.Start, edge.Table, edge.Width, edge.Lambda, _regions.Labels, rgba, w, h, maxPairs);
            lock (_pairGate) {
                SoftEdgePairMemo known = FindPairMemoLocked(edge, w, h);
                if (known != null) {
                    // 別の仕事が先に同じ控えを入れていた: そちらを使う。
                    built.Release();
                    return known.IsEmpty ? null : known.AddRef();
                }
                _pairMemos.Insert(0, built);
                long budget = SoftEdgePairMemo.BudgetBytesFor(pixels);
                long held = 0;
                for (int k = 0; k < _pairMemos.Count; k++) {
                    held += _pairMemos[k].Bytes;
                }
                while (_pairMemos.Count > 1 && (_pairMemos.Count > SoftEdgePairMemo.MaxHeld || held > budget)) {
                    SoftEdgePairMemo old = _pairMemos[_pairMemos.Count - 1];
                    _pairMemos.RemoveAt(_pairMemos.Count - 1);
                    held -= old.Bytes;
                    old.Release();
                }
                return built.IsEmpty ? null : built.AddRef();
            }
        }

        // 一覧から同じ鍵の控えを探し、あれば先頭へ移して返す(_pairGate を持って呼ぶ)。
        private SoftEdgePairMemo FindPairMemoLocked(SoftEdge edge, int w, int h) {
            for (int k = 0; k < _pairMemos.Count; k++) {
                if (_pairMemos[k].Matches(edge.Start, edge.Table, edge.Width, edge.Lambda, w, h)) {
                    SoftEdgePairMemo hit = _pairMemos[k];
                    _pairMemos.RemoveAt(k);
                    _pairMemos.Insert(0, hit);
                    return hit;
                }
            }
            return null;
        }

        /// <summary>画素ごとの F の控えと組の控えを全部手放す(地図を手放すとき)。使っている最中の仕事は自分の参照を持つので、そちらが返したときに解放される。</summary>
        internal void ReleaseSoftSources() {
            lock (_sourceGate) {
                for (int k = 0; k < _sourceMemos.Count; k++) {
                    _sourceMemos[k].Release();
                }
                _sourceMemos.Clear();
            }
            lock (_pairGate) {
                for (int k = 0; k < _pairMemos.Count; k++) {
                    _pairMemos[k].Release();
                }
                _pairMemos.Clear();
            }
            System.Threading.Volatile.Write(ref _pixelEstimate, null);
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
        // 管の段(ApplyTube)が幅だけで落とした領域(beforeTube にあって、明度は管の範囲の中)も、同じ「なだらかな接触」でつながれば戻す。
        // つながりは到達できるかだけで決まるので、領域の番号(走査の順)に依らない。
        private void KeepCoreAndSoftlyJoined(bool[] selected, float[] tube, MaterialTrace trace = null, bool[] beforeTube = null) {
            double lo = tube[1] + TubeLightMargin - TubeSeenLightMargin;
            double hi = tube[2] - TubeLightMargin + TubeSeenLightMargin;
            double hueWidth = Math.Max(tube[0], TubeHueFloor);
            var outside = new bool[selected.Length];
            var queue = new Queue<int>();
            for (int r = 1; r < selected.Length; r++) {
                if (!selected[r]) {
                    // 管の幅が落とした領域も、芯からぼけでつながれば戻す(なだらかな階調の途中の色が、測った幅をわずかに超えてまだらに残るのを防ぐ)。明度の範囲の外は戻さない。
                    if (beforeTube != null && beforeTube[r] && _lab[r * 3] >= lo && _lab[r * 3] <= hi) outside[r] = true;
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
            while (queue.Count > 0) {
                int r = queue.Dequeue();
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int other = _neighbors[k];
                    if (outside[other] && !selected[other] && _neighborSoft[k] >= SoftEdgesMin) {
                        selected[other] = true;
                        queue.Enqueue(other);
                        trace?.Enter(other, MaterialStage.KeepCore, MaterialReason.SoftJoined, _neighborSoft[k], 0.0);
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

        internal void ApplyTube(bool[] selected, float[] tube, MaterialTrace trace = null)
        {
            for (int r = 1; r < selected.Length; r++)
            {
                if (!selected[r]) continue;
                double L = _lab[r * 3];
                double residual;
                double chroma;
                if (trace != null) {
                    residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma, out double tangential);
                    trace.Tangential[r] = (float)tangential;
                } else {
                    residual = TubeResidual(tube, L, _lab[r * 3 + 1], _lab[r * 3 + 2], out chroma);
                }
                if (L < tube[1] || L > tube[2] || !WithinWidth(tube, residual, chroma)) {
                    selected[r] = false;
                    if (trace != null) {
                        if (L < tube[1]) {
                            trace.Drop(r, MaterialStage.Tube, MaterialReason.TubeLightLow, L, tube[1]);
                        } else if (L > tube[2]) {
                            trace.Drop(r, MaterialStage.Tube, MaterialReason.TubeLightHigh, L, tube[2]);
                        } else {
                            trace.Drop(r, MaterialStage.Tube, MaterialReason.TubeWidth, residual, TubeWidthLimit(tube, chroma));
                        }
                    }
                }
            }
        }

        /// <summary>
        /// クリックの素材を決め(AI 提案は投票に使う)、スポイト色をその素材の地色(いちばん大きい領域の色)にする。
        /// </summary>
        public void TuneZone(ColorZone zone, int w, int h, bool* evidence, int evidenceW, int evidenceH)
        {
            int n = _regions.RegionCount;
            int home = zone.HasSampleUV ? HomeRegionOfUv(zone.sampleUV, w, h) : 0;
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
            // 地色は、クリックの色の仲間(まとめる前の素材 = SubOfRegion)の中でいちばん大きい領域。素材は白へ続く色をまとめる(選ぶ範囲)が、
            // 地色まで素材の全体の最大にすると、同じ素材に入った純白の余白が地色になって、淡い色味の面の基準が白に乗ってしまう。
            int sub = GroundSub(home, material, perRegion);
            int largest = GroundRegion(material, sub);
            if (largest == 0) return;
            float alpha = zone.sampleColor.a;
            zone.sampleColor = new UnityEngine.Color(table[largest].R / 255f, table[largest].G / 255f, table[largest].B / 255f, alpha);
            // スポイト位置も地色の領域へ移す(投票で素材を移したとき、元の位置を見て元の素材へ戻らないように)。
            int* regionOf = _regions.Labels;
            for (int y = table[largest].MinY; y <= table[largest].MaxY; y++)
            {
                for (int x = table[largest].MinX; x <= table[largest].MaxX; x++)
                {
                    if (regionOf[y * w + x] != largest) continue;
                    zone.sampleUV = new UnityEngine.Vector2((x + 0.5f) / w, (y + 0.5f) / h);
                    return;
                }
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
            int home = zone.HasSampleUV ? HomeRegionOfUv(zone.sampleUV, w, h) : 0;
            int anchor = home > 0 ? AnchorRegion(home) : 0;
            int sub = anchor > 0 && MaterialOfRegion[anchor] == mine ? SubOfRegion[anchor] : 0;
            int largest = GroundRegion(mine, sub);
            if (largest == 0) {
                return zone.sampleColor;
            }
            RegionInfo* table = _regions.Regions;
            return new UnityEngine.Color(table[largest].R / 255f, table[largest].G / 255f, table[largest].B / 255f, 1f);
        }

        /// <summary>
        /// 地色を探す、まとめる前の素材の番号。クリックの素材のままなら、クリックした(アンカーへ移した)領域の仲間。
        /// 投票でほかの素材へ移したなら、その素材の中で AI 提案にいちばん多く見えた仲間。決まらなければ 0(素材の全体から探す)。
        /// </summary>
        private int GroundSub(int home, int material, float[] perRegion) {
            int anchor = AnchorRegion(home);
            if (MaterialOfRegion[anchor] == material) {
                return SubOfRegion[anchor];
            }
            if (perRegion == null) {
                return 0;
            }
            var seen = new Dictionary<int, double>();
            for (int r = 1; r <= _regions.RegionCount && r < perRegion.Length; r++) {
                if (MaterialOfRegion[r] != material || perRegion[r] <= 0f) {
                    continue;
                }
                seen.TryGetValue(SubOfRegion[r], out double v);
                seen[SubOfRegion[r]] = v + perRegion[r];
            }
            int best = 0;
            double bestValue = 0.0;
            foreach (var kv in seen) {
                if (kv.Value > bestValue || (kv.Value == bestValue && kv.Key < best)) {
                    best = kv.Key;
                    bestValue = kv.Value;
                }
            }
            return best;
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
