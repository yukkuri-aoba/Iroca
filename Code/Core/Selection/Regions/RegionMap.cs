// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca
{
    /// <summary>領域の層の決め方。</summary>
    internal struct RegionMapSettings
    {
        /// <summary>隣り合う画素をつなぐ色の差の上限(RGBA の各成分の差の最大)。</summary>
        public int StepMax;
        /// <summary>なだらかな接触と見る辺の色の差の上限(<see cref="StepMax"/> から分けた役。値は同じ)。</summary>
        public int SoftStepMax;
        /// <summary>1 つの領域の中の色の幅の上限(RGB の各成分の最大と最小の差)。なだらかなグラデが別の色へ続くときはここで分かれる。</summary>
        public int WidthMax;
        /// <summary>これより画素の少ない塊は領域にせず、縁や点として周りの領域へ割り当てる。</summary>
        public int MinArea;
        /// <summary>台紙(<see cref="RegionMap.Sheet"/>)を、色が続いていても、ほかの塊と 1 つの領域にしない。</summary>
        public bool ApartSheet;

        public static RegionMapSettings Default => new RegionMapSettings
        {
            StepMax = RegionMap.DefaultStepMax,
            SoftStepMax = RegionMap.DefaultSoftStepMax,
            WidthMax = RegionMap.DefaultWidthMax,
            MinArea = RegionMap.DefaultMinArea,
        };
    }

    /// <summary>1 つの領域の表。番号は 1 から。</summary>
    internal struct RegionInfo
    {
        public int Area;
        /// <summary>縁や点として割り当てられた画素を除いた数。</summary>
        public int InteriorArea;
        public int MinX, MinY, MaxX, MaxY;
        /// <summary>内側の画素の平均の色(0〜255)。内側が無ければ全部の画素の平均。</summary>
        public float R, G, B;
        /// <summary>色の範囲。R | G &lt;&lt; 8 | B &lt;&lt; 16 に詰める。</summary>
        public int BoxMin, BoxMax;
        /// <summary>
        /// 領域の中に、8 近傍がすべて同じ領域の画素(芯)が 1 つでもあるか。無ければ幅 2 画素以下の細い領域(1 画素幅の縁の列・線)で、
        /// 隣の 2 つの領域の混色の縁かもしれない(<see cref="RegionMap.ThinRegions"/>)。
        /// </summary>
        public bool HasCore;
    }

    /// <summary>隣り合う 2 つの領域(A &lt; B)。</summary>
    internal struct RegionAdjacency
    {
        public int A, B;
        /// <summary>接している辺の数。</summary>
        public int Contact;
        /// <summary>そのうち、どちらかの画素が 2 つの領域の混色のもの。</summary>
        public int MixtureContact;
        /// <summary>
        /// そのうち、色の差が <see cref="RegionMapSettings.StepMax"/> 以下の辺(なだらかな接触)。幅の上限で帯に切れたグラデの境目はここに入る。
        /// 同じ素材の陰影の強い手掛かり(別の素材の境目は、ふつう色が飛ぶか輪郭線を挟む)。
        /// </summary>
        public int SoftContact;
        /// <summary>そのうち、色の差が <see cref="RegionMap.BackgroundStep"/> 以下の辺(元の絵では見えない境)。</summary>
        public int UnseenContact;
        /// <summary>なだらかな接触(<see cref="SoftContact"/>)の辺の、色の差の合計。1 画素あたりの段の大きさ(境がどれだけ急か)を測る。</summary>
        public int StepSum;
    }

    /// <summary>
    /// 選択の再設計(T5)の L1: テクスチャを色の境目で区切った領域の地図。テクスチャごとに 1 回作り、中身は画素の色だけで決まる。
    /// 領域は「差が <see cref="RegionMapSettings.StepMax"/> 以下の隣でつながり、色の幅が <see cref="RegionMapSettings.WidthMax"/> 以下の塊」で、
    /// 差の小さい辺から順につなぐので、走査の向きの偏りが出にくい。幅の上限があるので、グラデは帯に分かれることがあるが、
    /// 別の色まで 1 つの領域に飲み込まない(分かれすぎは判断の単位が増えるだけで、飲み込みは後の段で直せない)。
    /// <see cref="RegionMapSettings.MinArea"/> より小さい塊は縁や点とみなし、近くの 2 領域の混色なら被覆率の高い側へ、
    /// そうでなければ色の近い隣へ割り当てる。
    /// 中身はヒープの外に持つので、使い終わったら <see cref="Dispose"/> する。
    /// </summary>
    internal sealed unsafe partial class RegionMap : IDisposable
    {
        internal const int DefaultStepMax = 12;
        internal const int DefaultSoftStepMax = 12;
        internal const int DefaultWidthMax = 16;
        internal const int DefaultMinArea = 4;
        // 背景(余白)の判定: 隣り合う画素の各チャンネルの差がこの階調以内なら同じ面(8 bit の 1 階調)。
        internal const int BackgroundStep = 1;
        // 塗りつぶしの地の雑音の幅。1 階調ずつでつながる雑音は 3 階調にわたり、いちばん多い色がその端のこともある。
        internal const int GroundNoise = 2 * BackgroundStep;
        // 混色の相手を探す窓の半径(縁のにじみの幅)。
        internal const int MixtureWindowRadius = 2;
        // 2 色を結ぶ線分からの色のずれがこれ以下なら混色とみなす。
        internal const int MixtureResidualMax = 8;
        // 両端の色の差がこれより小さいと、混色と揺れを区別できない。
        internal const int MixtureEndsMin = 24;

        /// <summary><see cref="Mix"/> の値: 領域の内側。</summary>
        internal const byte MixInterior = 0;
        /// <summary><see cref="Mix"/> の値: 混色でない小さな塊の画素。128 以上は、割り当てた領域の被覆率(値 / 255)。</summary>
        internal const byte MixThin = 1;

        /// <summary><see cref="Mix"/> の値の下限: 128 以上は、割り当てた領域の被覆率(値 / 255)。128 未満は <see cref="MixInterior"/>・<see cref="MixThin"/> などの印。</summary>
        internal const byte MixCoverageMin = 128;

        /// <summary>過半: 半分以上を「多数の側」と見る。混色の画素をどちらの領域へ割り当てるか(被覆率)・領域の半分以上が AI 提案の中か・面(<see cref="FaceMap"/>)をつなぐ境の過半と、面の中でそろえる側で使う。</summary>
        internal const float MajorityShare = 0.5f;

        private const int MaxMixtureCandidates = 4;

        public readonly int Width, Height;
        private readonly NativeBuffer _labels;
        private readonly NativeBuffer _mix;
        private NativeBuffer _regions;
        private NativeBuffer _mixtureIndex, _mixturePartner, _adjacency;

        /// <summary>領域の数(番号は 1〜RegionCount)。</summary>
        public int RegionCount { get; private set; }
        /// <summary>画素 → 領域の番号。0 は透明な塗りつぶし(<see cref="ClearFill"/>)。並びは画素と同じ。</summary>
        public int* Labels => (int*)_labels.Ptr;
        /// <summary>画素の種類(<see cref="MixInterior"/>・<see cref="MixThin"/>・128 以上は被覆率)。</summary>
        public byte* Mix => (byte*)_mix.Ptr;
        /// <summary>混色の画素の位置(<see cref="MixturePixels"/> 個)。</summary>
        public int* MixtureIndex => _mixtureIndex != null ? (int*)_mixtureIndex.Ptr : null;
        /// <summary>混色の画素の、割り当てなかった側の領域(<see cref="MixtureIndex"/> と同じ並び)。</summary>
        public int* MixturePartner => _mixturePartner != null ? (int*)_mixturePartner.Ptr : null;
        /// <summary>混色の画素の並び(<see cref="MixtureIndex"/>)は画素の番号の昇順。行 y のぶんは [MixtureRowFirst[y], MixtureRowFirst[y + 1])。</summary>
        public int[] MixtureRowFirst { get; private set; }
        /// <summary>領域の表。添字は領域の番号(0 は使わない)。</summary>
        public RegionInfo* Regions => (RegionInfo*)_regions.Ptr;

        /// <summary>隣り合う領域の組(<see cref="AdjacencyCount"/> 個)。</summary>
        public RegionAdjacency* Adjacency => _adjacency != null ? (RegionAdjacency*)_adjacency.Ptr : null;
        public int AdjacencyCount { get; private set; }
        /// <summary>隣り合う見える画素の組の、色の差の分布(添字が差)。テクスチャの揺れの推定に使う。</summary>
        public readonly long[] StepHistogram = new long[256];
        /// <summary>同じ色の塊の数。</summary>
        public int FlatCount { get; private set; }
        /// <summary>小さな塊の画素の数。</summary>
        public int SmallPixels { get; private set; }
        /// <summary>そのうち 2 領域の混色と分かった画素の数。</summary>
        public int MixturePixels { get; private set; }
        /// <summary>芯の無い細い領域(<see cref="RegionInfo.HasCore"/> が偽)の数。</summary>
        public int ThinRegions { get; private set; }
        /// <summary>段ごとの時間(ms): 同じ色の塊・つなぐ・小さな塊・表。</summary>
        public readonly long[] PhaseMs = new long[4];

        private RegionMap(int width, int height)
        {
            Width = width;
            Height = height;
            _labels = new NativeBuffer((long)width * height * sizeof(int), NativeUsage.Selection);
            _mix = new NativeBuffer((long)width * height, NativeUsage.Selection);
            MixtureRowFirst = new int[height + 1];
        }

        public void Dispose()
        {
            _labels.Release();
            _mix.Release();
            _regions?.Release();
            _regions = null;
            _mixtureIndex?.Release();
            _mixturePartner?.Release();
            _adjacency?.Release();
            _mixtureIndex = _mixturePartner = _adjacency = null;
        }

        /// <summary>
        /// 背景(UV の余白)の領域の印(添字は領域の番号)。隣り合う画素の差が 8 bit の 1 階調以内(<see cref="BackgroundStep"/>)でつながる面のうち、画像の 4 辺すべてに届く面を背景とし、
        /// その面の塗りつぶしの地(いちばん多い色から <see cref="GroundNoise"/> 以内)の画素でできた領域を背景の領域とする(縁として割り当てられた少数の画素は地の外でもよい)。
        /// 地から 1 階調ずつ続く先は、余白へ消える布の端や、余白と同じ白の布の陰で、背景ではない(<see cref="BackgroundFace"/>)。背景の地は、色が近くても、ほかの塊と 1 つの領域にしない。
        /// 端まで描かれた部品(下地の色で塗りつぶした上に、ぼかして陰影を描いた面)も 4 辺に届く。塗りつぶしの地の輪郭の過半がなだらかに続く面は、部品とみて背景にしない(<see cref="IsDrawnSurface"/>)。
        /// 色のしきいは使わない。背景が無ければ(全部透明など)null。透明な塗りつぶしは領域に入らないので、もともと背景の外。
        /// 平らな 1 色の服が画像の端に届くテクスチャでは、その服も背景になりうる(画素だけでは余白と見分けられない)。
        /// 面は、地図を作る途中の「同じ色の塊」を差 1 の辺でつないで求める(画素をもう一度つなぎ直さない)。
        /// </summary>
        public bool[] Background { get; private set; }

        /// <summary>
        /// 背景とひと続きの面の領域の印: <see cref="Background"/> と、そこから 1 階調ずつ続く先。地の色からどれだけ離れても、元の絵では境が見えない。余白なのか、余白と同じ色の布なのかを
        /// 画素だけでは見分けられないので、押した所の判定(余白を押したとみなすか)・素材の分布・再着色の統計は、こちらを余白とみる。背景が無ければ null。
        /// </summary>
        public bool[] BackgroundFace { get; private set; }

        /// <summary>
        /// 透明(α = 0)な画素でできた領域の印(添字は領域の番号)。無ければ null。透明な所にも色が続くテクスチャだけにある(<see cref="ClearFill"/>)。見える画素とは、同じ色でも別の領域にする:
        /// 縁のにじみ止めに外へ延ばした色は、離れた部品どうしの間でつながることがあり、「連続領域」が、見えない所を通って別の部品へ渡ってしまう(MaterialMap.KeepConnected が見る)。
        /// </summary>
        public bool[] Clear { get; private set; }

        // 同じ色の塊 flat のうち、背景の面に入るものの印を作る(1 = 塗りつぶしの地、2 = 地から 1 階調ずつ続く先、0 = 面の外)。edges は差が BackgroundStep の辺(塊の番号の組が count 個)。背景の面が無ければ null。
        // 4 辺すべてに届く面だけが余白(枠のように画像全体へ広がる)。1 つの辺にしか届かない平らな布は、余白と見ない。左右をつなぐ面と上下をつなぐ面は必ず
        // 交わるので、4 辺すべてに届く面は多くても 1 つ。
        private static int* BackgroundFlats(int* labels, int w, int h, int flatCount, int* edges, long count, int* colorOf, int* area, WorkScratch scratch)
        {
            if (flatCount == 0) return null;
            int* root = scratch.Int(flatCount, clear: false);
            for (int k = 0; k < flatCount; k++) root[k] = k;
            var po = CoreParallelism.Options();
            // 面の根は、面の中でいちばん小さい番号。つなぐ順に依らないので並列につなぐ。
            RowLoop.For(0, (int)((count + FlatChunk - 1) / FlatChunk), po, c => {
                int lastA = -1, lastB = -1;
                for (long e = (long)c * FlatChunk, end = Math.Min(count, e + FlatChunk); e < end; e++) {
                    int a = edges[e * 2], b = edges[e * 2 + 1];
                    if (a == lastA && b == lastB) {
                        continue;   // 境に沿って同じ組が続く
                    }
                    lastA = a;
                    lastB = b;
                    UnionShared(root, a, b);
                }
            });
            var sides = RootsOf(labels, root, 0, 1, w);
            sides.IntersectWith(RootsOf(labels, root, (h - 1) * w, 1, w));
            sides.IntersectWith(RootsOf(labels, root, 0, w, h));
            sides.IntersectWith(RootsOf(labels, root, w - 1, w, h));
            if (sides.Count == 0) return null;
            int best = int.MaxValue;
            foreach (int side in sides) best = Math.Min(best, side);
            PointToRoots(root, flatCount, po);
            RowLoop.For(0, (flatCount + FlatChunk - 1) / FlatChunk, po, c => {
                for (int k = c * FlatChunk, end = Math.Min(flatCount, k + FlatChunk); k < end; k++) {
                    root[k] = root[k] == best ? 1 : 0;
                }
            });
            if (IsDrawnSurface(labels, w, h, flatCount, root, colorOf, area, out int ground)) {
                return null;
            }
            // 地の色の所(1)と、そこから 1 階調ずつ続く先(2)。
            RowLoop.For(0, (flatCount + FlatChunk - 1) / FlatChunk, po, c => {
                for (int k = c * FlatChunk, end = Math.Min(flatCount, k + FlatChunk); k < end; k++) {
                    root[k] = root[k] == 0 ? 0 : PackedStep(colorOf[k], ground) <= GroundNoise ? 1 : 2;
                }
            });
            return root;
        }

        // 4 辺に届く面 face が、余白ではなく、端まで描かれた部品か。面のいちばん多い色から GroundNoise 以内の画素を塗りつぶしの地とし、地の輪郭のうち、
        // 同じ面のほかの画素へ続く所(ぼかして描いた陰影)が過半なら部品。余白の地は、部品の縁の見える境で終わる所が大半になる。groundColor = 地の色(PackRgb)。
        // colorOf・area は、同じ色の塊ごとの色(PackRgb)と画素数。透明な画素と画像の端は輪郭に数えない。
        private static bool IsDrawnSurface(int* labels, int w, int h, int flatCount, int* face, int* colorOf, int* area, out int groundColor) {
            var pixelsOfColor = new Dictionary<int, long>();
            RowLoop.For(0, (flatCount + FlatChunk - 1) / FlatChunk, CoreParallelism.Options(), () => new Dictionary<int, long>(), (c, local) => {
                for (int k = c * FlatChunk, end = Math.Min(flatCount, k + FlatChunk); k < end; k++) {
                    if (face[k] != 0) {
                        local.TryGetValue(colorOf[k], out long pixels);
                        local[colorOf[k]] = pixels + area[k];
                    }
                }
                return local;
            }, local => {
                lock (pixelsOfColor) {
                    foreach (var kv in local) {
                        pixelsOfColor.TryGetValue(kv.Key, out long pixels);
                        pixelsOfColor[kv.Key] = pixels + kv.Value;
                    }
                }
            });
            int ground = 0;
            long most = 0;
            foreach (var kv in pixelsOfColor) {
                // 同じ数なら色の値で決める(塊の番号 = 走査の順に依らない)。
                if (kv.Value > most || (kv.Value == most && kv.Key < ground)) {
                    ground = kv.Key;
                    most = kv.Value;
                }
            }
            groundColor = ground;
            if (pixelsOfColor.Count <= 1) {
                return false;
            }
            long smooth = 0, outline = 0;
            Parallel.For(0, h, CoreParallelism.Options(), y => {
                long rowSmooth = 0, rowOutline = 0;
                int* row = labels + (long)y * w;
                for (int x = 0; x < w; x++) {
                    int a = row[x];
                    if (a < 0) {
                        continue;
                    }
                    for (int side = 0; side < 2; side++) {
                        if (side == 0 ? x + 1 >= w : y + 1 >= h) {
                            continue;
                        }
                        int b = side == 0 ? row[x + 1] : row[x + w];
                        if (b < 0 || b == a) {
                            continue;
                        }
                        bool groundA = face[a] != 0 && PackedStep(colorOf[a], ground) <= GroundNoise;
                        bool groundB = face[b] != 0 && PackedStep(colorOf[b], ground) <= GroundNoise;
                        if (groundA == groundB) {
                            continue;
                        }
                        rowOutline++;
                        if (face[groundA ? b : a] != 0) {
                            rowSmooth++;
                        }
                    }
                }
                System.Threading.Interlocked.Add(ref outline, rowOutline);
                System.Threading.Interlocked.Add(ref smooth, rowSmooth);
            });
            return outline > 0 && smooth >= (float)(MajorityShare * outline);
        }

        // 塊・辺を並列に見るとき、1 スレッドが 1 回に受け持つ数。
        private const int FlatChunk = 1 << 12;

        private static int PackedStep(int a, int b) {
            int red = Math.Abs((a & 255) - (b & 255)), green = Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)), blue = Math.Abs((a >> 16) - (b >> 16));
            return Math.Max(red, Math.Max(green, blue));
        }

        private static HashSet<int> RootsOf(int* labels, int* parent, int start, int step, int count)
        {
            var roots = new HashSet<int>();
            int last = -1;
            for (int k = 0, i = start; k < count; k++, i += step)
            {
                if (labels[i] < 0 || labels[i] == last) continue;
                last = labels[i];
                roots.Add(Find(parent, last));
            }
            return roots;
        }

        private static void Union(int* parent, int a, int b)
        {
            int ra = Find(parent, a), rb = Find(parent, b);
            if (ra != rb) parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }

        // 並列に呼んでよい Union。大きい番号の根を小さい番号の根の下へ付けるので、根は塊の中でいちばん小さい番号になり、付ける順に依らない。
        private static void UnionShared(int* parent, int a, int b) {
            for (;;) {
                int ra = Find(parent, a), rb = Find(parent, b);
                if (ra == rb) {
                    return;
                }
                int hi = Math.Max(ra, rb), lo = Math.Min(ra, rb);
                if (System.Threading.Interlocked.CompareExchange(ref parent[hi], lo, hi) == hi) {
                    return;
                }
            }
        }

        // どの番号からも根を直に指すようにする。並列に書くのは自分の番号だけ。Find でたどると、通り道を縮める書き込みが、ほかのスレッドが
        // 書き終えた根を、先に読んだ途中の先祖で上書きすることがある。
        internal static void PointToRoots(int* parent, int count, ParallelOptions po) {
            RowLoop.For(0, (count + FlatChunk - 1) / FlatChunk, po, c => {
                for (int k = c * FlatChunk, end = Math.Min(count, k + FlatChunk); k < end; k++) {
                    int root = k;
                    while (parent[root] != root) {
                        root = parent[root];
                    }
                    parent[k] = root;
                }
            });
        }

        // 塊の根。通り道を縮める書き込みは、どれも先祖の番号なので、UnionShared から並列に呼んでも、戻り値はその時点の根になる
        // (並列に呼んだ後の表の中身は、根とは限らない。根が要るなら PointToRoots)。
        private static int Find(int* parent, int a)
        {
            while (parent[a] != a)
            {
                parent[a] = parent[parent[a]];
                a = parent[a];
            }
            return a;
        }

        internal static int PackRgb(Color32 c) => c.r | (c.g << 8) | (c.b << 16);

        internal static int ColorStep(Color32 a, Color32 b)
        {
            int d = Math.Abs(a.r - b.r);
            d = Math.Max(d, Math.Abs(a.g - b.g));
            d = Math.Max(d, Math.Abs(a.b - b.b));
            return Math.Max(d, Math.Abs(a.a - b.a));
        }

        private static int RgbDistance(Color32 a, Color32 b)
        {
            int d = Math.Abs(a.r - b.r);
            d = Math.Max(d, Math.Abs(a.g - b.g));
            return Math.Max(d, Math.Abs(a.b - b.b));
        }

        /// <summary>
        /// 画素(並びは GetPixels32 と同じ)から領域の地図を作る。呼び出し側が <see cref="Dispose"/> する。
        /// 地図の作り方は、辺をつなぐ順・小さな塊の割り当ての同点を画素の走査順で決めるので、上下や左右を反転した画像では結果が変わる。
        /// 画像の向きに依らないよう、そのまま・上下反転・左右反転・180 度回転の 4 通りのうち、画素を走査順に読んだ列が辞書順で最小の向きで作る
        /// (<see cref="ImageOrientation.Canonical"/>)。向きを替えたときは、並べ替えた複製で作り、できた地図を元の向きへ戻す。
        /// 90 度回転(転置)は幅と高さが入れ替わり、画像の形そのものが変わるので含めない。
        /// </summary>
        public static RegionMap Build(Color32* px, int w, int h, in RegionMapSettings settings)
        {
            if (w <= 0 || h <= 0) throw new ArgumentOutOfRangeException(nameof(w), $"invalid size: {w}x{h}");
            int orientation = ImageOrientation.Canonical(px, w, h);
            if (orientation == 0) return BuildCore(px, w, h, settings);
            // 原本の画素は別のスレッドも読むので、その場で並べ替えずに複製する。
            using var moved = new NativeBuffer((long)w * h * sizeof(Color32), NativeUsage.Work);
            Color32* mp = (Color32*)moved.Ptr;
            ImageOrientation.Copy(px, mp, w, h, orientation);
            RegionMap map = BuildCore(mp, w, h, settings);
            try
            {
                map.Reorient(orientation);
                return map;
            }
            catch
            {
                map.Dispose();
                throw;
            }
        }

        // 向きを替えて作った地図を、元の向きへ戻す(画素の並びを持つ表・混色の画素の位置・領域の範囲)。向きの入れ替えは 2 回で元に戻るので、同じ操作。
        // 領域の番号と隣り合う組は向きに依らない。
        private void Reorient(int orientation)
        {
            int w = Width, h = Height;
            bool flipV = (orientation & 1) != 0, flipH = (orientation & 2) != 0;
            int* labels = Labels;
            byte* mix = Mix;
            Parallel.For(0, h, CoreParallelism.Options(), y =>
            {
                int y2 = flipV ? h - 1 - y : y;
                for (int x = 0; x < w; x++)
                {
                    int x2 = flipH ? w - 1 - x : x;
                    long i = (long)y * w + x, j = (long)y2 * w + x2;
                    if (i >= j) continue;
                    int t = labels[i]; labels[i] = labels[j]; labels[j] = t;
                    byte m = mix[i]; mix[i] = mix[j]; mix[j] = m;
                }
            });
            for (int k = 0; k < MixturePixels; k++)
            {
                int i = MixtureIndex[k];
                int y = i / w, x = i % w;
                MixtureIndex[k] = (flipV ? h - 1 - y : y) * w + (flipH ? w - 1 - x : x);
            }
            SortMixtureRows(w, h, flipV, flipH);
            RegionInfo* table = Regions;
            for (int r = 1; r <= RegionCount; r++)
            {
                int minX = table[r].MinX, minY = table[r].MinY;
                if (flipH)
                {
                    table[r].MinX = w - 1 - table[r].MaxX;
                    table[r].MaxX = w - 1 - minX;
                }
                if (flipV)
                {
                    table[r].MinY = h - 1 - table[r].MaxY;
                    table[r].MaxY = h - 1 - minY;
                }
            }
        }

        // 混色の画素の並び(番号の昇順)の、行ごとの始まりを数える。
        private void CountMixtureRows(int w, int h) {
            int[] first = MixtureRowFirst;
            Array.Clear(first, 0, first.Length);
            for (int k = 0; k < MixturePixels; k++) {
                first[MixtureIndex[k] / w + 1]++;
            }
            for (int y = 0; y < h; y++) {
                first[y + 1] += first[y];
            }
        }

        // 向きを替えた後の混色の画素を、番号の昇順へ並べ直す。替える前は昇順なので、上下を替えると行の並びが逆順に、左右を替えると行の中の並びが
        // 逆順になっている。上下を替えたら全体を逆にし(行の中も逆になる)、行の中が逆順で残る向き(上下だけ・左右だけ)は、行ごとにも逆にする。
        private void SortMixtureRows(int w, int h, bool flipV, bool flipH) {
            if (flipV) {
                ReverseMixture(0, MixturePixels);
            }
            CountMixtureRows(w, h);
            if (flipV != flipH) {
                for (int y = 0; y < h; y++) {
                    ReverseMixture(MixtureRowFirst[y], MixtureRowFirst[y + 1]);
                }
            }
        }

        // 混色の画素の並びの [from, to) を逆順にする。
        private void ReverseMixture(int from, int to) {
            for (int a = from, b = to - 1; a < b; a++, b--) {
                SwapMixture(a, b);
            }
        }

        private void SwapMixture(int a, int b) {
            int index = MixtureIndex[a], partner = MixturePartner[a];
            MixtureIndex[a] = MixtureIndex[b];
            MixturePartner[a] = MixturePartner[b];
            MixtureIndex[b] = index;
            MixturePartner[b] = partner;
        }

        private static RegionMap BuildCore(Color32* px, int w, int h, in RegionMapSettings settings)
        {
            var map = new RegionMap(w, h);
            try
            {
                var sw = Stopwatch.StartNew();
                using (var scratch = new WorkScratch())
                {
                    int flatCount = LabelFlat(px, w, h, map.Labels, scratch);
                    if (settings.ApartSheet) {
                        flatCount = CloseOutlines(px, w, h, map.Labels, flatCount);
                    }
                    map.FlatCount = flatCount;
                    map.PhaseMs[0] = sw.ElapsedMilliseconds;
                    sw.Restart();

                    int* parent = scratch.Int(Math.Max(1, flatCount), clear: false);
                    int* area = scratch.Int(Math.Max(1, flatCount), clear: true);
                    FlatMarks marks = MergeFlat(px, w, h, map.Labels, flatCount, parent, area, settings, map.StepHistogram, scratch);
                    map.GroundTones = marks.GroundTones;
                    map.PhaseMs[1] = sw.ElapsedMilliseconds;
                    sw.Restart();

                    map.AssignSmall(px, parent, area, flatCount, settings.MinArea, marks, scratch);
                    map.PhaseMs[2] = sw.ElapsedMilliseconds;
                    sw.Restart();
                }
                map.BuildTables(px, settings.SoftStepMax);
                if (map.PlainPixels != null) {
                    map.MeasureSheetContact(px);
                }
                map.PhaseMs[3] = sw.ElapsedMilliseconds;
                return map;
            }
            catch
            {
                map.Dispose();
                throw;
            }
        }

        /// <summary>
        /// 透明(α = 0)な画素の塗りつぶしの色。透明な画素の過半が同じ色なら、その色。透明な画素が無いか、過半の色が無ければ、どの色とも違う値(<see cref="NoColor"/>)。
        /// 透明な所にも絵が続いていることがある(縁のにじみ止めに外へ延ばした色・α を透明度に使わないテクスチャ)。塗りつぶしの色だけを絵の無い所とみて、
        /// ほかの色は見える画素と同じに扱う。扱わないと、透明な所の手前で塗りが切れて、元の色が残る。
        /// </summary>
        private static int ClearFill(Color32* px, int w, int h) {
            // 過半の色の候補を 1 つに絞り(多数決の相殺。行の帯ごとに求めて足し合わせても、過半の色は必ず残る)、その数を数えて確かめる。
            var votes = new (int color, long lead, long clear)[h];
            Parallel.For(0, h, CoreParallelism.Options(), y => {
                (int color, long lead, long clear) vote = (NoColor, 0, 0);
                Color32* row = px + (long)y * w;
                for (int x = 0; x < w; x++) {
                    if (row[x].a == 0) {
                        vote.clear++;
                        Majority(ref vote.color, ref vote.lead, PackRgb(row[x]), 1);
                    }
                }
                votes[y] = vote;
            });
            int fill = NoColor;
            long lead = 0, clear = 0;
            foreach (var vote in votes) {
                clear += vote.clear;
                Majority(ref fill, ref lead, vote.color, vote.lead);
            }
            if (lead == 0) {
                return NoColor;
            }
            long same = 0;
            Parallel.For(0, h, CoreParallelism.Options(), y => {
                Color32* row = px + (long)y * w;
                long count = 0;
                for (int x = 0; x < w; x++) {
                    if (row[x].a == 0 && PackRgb(row[x]) == fill) {
                        count++;
                    }
                }
                System.Threading.Interlocked.Add(ref same, count);
            });
            return same > (float)(MajorityShare * clear) ? fill : NoColor;
        }

        // どの色(PackRgb は 0 以上)とも違う値。
        internal const int NoColor = -1;

        // 候補の色 color(リード lead)に、色 other の count 票を足す。違う色の票は打ち消し合う。
        private static void Majority(ref int color, ref long lead, int other, long count) {
            if (other == color) {
                lead += count;
            } else if (count > lead) {
                color = other;
                lead = count - lead;
            } else {
                lead -= count;
            }
        }

        // 同じ色(RGBA)でつながる画素に 0 からの番号を振る。透明な塗りつぶし(ClearFill)の画素は -1。戻り値は塊の数。
        private static int LabelFlat(Color32* px, int w, int h, int* labels, WorkScratch scratch)
        {
            // 仮の番号は行の帯ごとに並列に振る。帯の番号は「帯の最初の画素の位置」から始めるので、帯どうしで重ならず、画素の走査順に大きくなる。
            // 帯の境目をつないだ後の根は、塊の最初の画素(走査順)の仮の番号。根を小さい順に詰めるので、番号は帯の分け方に依らない。
            int len = w * h;
            int* parent = scratch.Int(len, clear: false);
            int bands = Math.Max(1, Math.Min(CoreParallelism.Max(), h / LabelBandMinRows));
            var used = new int[bands];
            int clearFill = ClearFill(px, w, h);
            Parallel.For(0, bands, CoreParallelism.Options(), b =>
            {
                int y0 = (int)((long)h * b / bands), y1 = (int)((long)h * (b + 1) / bands);
                used[b] = LabelRows(px, w, y0, y1, labels, parent, clearFill);
            });
            for (int b = 1; b < bands; b++)
            {
                int i0 = (int)((long)h * b / bands) * w;
                for (int i = i0; i < i0 + w; i++)
                {
                    if (labels[i] >= 0 && *(uint*)(px + i) == *(uint*)(px + i - w)) Union(parent, labels[i], labels[i - w]);
                }
            }

            // 根の番号順に詰める(親は必ず自分より小さい番号なので、順に見れば根まで解決できる)。
            int count = 0;
            for (int b = 0; b < bands; b++)
                for (int k = (int)((long)h * b / bands) * w; k < used[b]; k++)
                    parent[k] = parent[k] == k ? -(++count) : parent[parent[k]];
            // 画素ごとの付け替え(読むのは根の番号の表だけ)は、行の帯ごとに並列に回す。
            int rowsPerBlockL = Math.Max(8, (h + 127) / 128);
            int blocksL = (h + rowsPerBlockL - 1) / rowsPerBlockL;
            Parallel.For(0, blocksL, CoreParallelism.Options(), b =>
            {
                int i0 = b * rowsPerBlockL * w, i1 = Math.Min(h, (b + 1) * rowsPerBlockL) * w;
                for (int i = i0; i < i1; i++)
                    if (labels[i] >= 0) labels[i] = -parent[labels[i]] - 1;
            });
            return count;
        }

        // 塊の仮の番号を並列に振る帯の、行の数の下限(小さいと、並列の起動と境目のつなぎのほうが高い)。
        private const int LabelBandMinRows = 32;

        // 行 y0〜y1-1 の画素に、同じ色でつながる塊の仮の番号を振る(y0 * w から順に。上の帯とはつながない)。戻り値は次の番号。
        private static int LabelRows(Color32* px, int w, int y0, int y1, int* labels, int* parent, int clearFill)
        {
            int next = y0 * w;
            for (int y = y0, i = y0 * w; y < y1; y++)
            {
                for (int x = 0; x < w; x++, i++)
                {
                    if (px[i].a == 0 && PackRgb(px[i]) == clearFill) {
                        labels[i] = -1;
                        continue;
                    }
                    uint c = *(uint*)(px + i);
                    int left = x > 0 && *(uint*)(px + i - 1) == c ? labels[i - 1] : -1;
                    int down = y > y0 && *(uint*)(px + i - w) == c ? labels[i - w] : -1;
                    if (left < 0 && down < 0)
                    {
                        parent[next] = next;
                        labels[i] = next++;
                    }
                    else if (left >= 0 && down >= 0)
                    {
                        // 面の内側では、左と下はたいてい同じ番号。
                        int a = left, b = down;
                        if (a != b)
                        {
                            a = Find(parent, left);
                            b = Find(parent, down);
                            if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
                        }
                        labels[i] = Math.Min(a, b);
                    }
                    else
                    {
                        labels[i] = Math.Max(left, down);
                    }
                }
            }
            return next;
        }

        // 同じ色の塊ごとの印(塊の番号で引く)。
        private struct FlatMarks {
            public bool* Clear;         // 透明な画素の塊か
            public int* Background;     // 背景の面(BackgroundFlats)。無ければ null
            public int* Sheet;          // 台紙(SheetFlats)。無ければ null
            public int[] SheetTones;
            public bool ApartSheet;     // 台紙を、ほかの塊とつながないか
            public List<(int flat, int area)> Wide;     // 広くて平らな 1 色の塊と、その画素の数
            public int[] GroundTones;   // ふちの背景の色(GroundTonesOf)。無ければ null
            public List<(int flat, int area)> Crisp;    // そのうち、くっきり塗り分けた面(KeepCrisp)。ApartSheet で台紙があるときだけ。ほかは null
        }

        // 同じ色の塊を、差の小さい辺から順につなぐ。つないだ先の色の幅が上限を超える辺は使わない。戻り値は塊の印。
        private static FlatMarks MergeFlat(Color32* px, int w, int h, int* labels, int flatCount,
            int* parent, int* area, in RegionMapSettings s, long[] hist, WorkScratch scratch)
        {
            int len = w * h;
            int stepMax = Math.Min(s.StepMax, 255);
            int* boxMin = scratch.Int(Math.Max(1, flatCount), clear: false);
            int* boxMax = scratch.Int(Math.Max(1, flatCount), clear: false);
            bool* isClear = scratch.Bool(Math.Max(1, flatCount), clear: false);
            for (int k = 0; k < flatCount; k++) parent[k] = k;
            // 1 回目の走査(塊の面積・色の範囲・隣の差の分布)と 2 回目(差の小さい順に並べる辺の書き出し)を、行の帯ごとに並列に回す。
            // 辺の並びは、差ごとに「画素の走査順」で決まる(つなぐ順が結果に効く)ので、帯ごとの辺の数を先に数え、帯の置き場を
            // 前の帯の数の合計のあとに決めて書く。並びは直列のときと 1 つも違わない。面積は帯をまたぐので Interlocked で足す
            // (同じ塊の画素は行の中で続くので、続きを 1 回にまとめて足す)。色の範囲は塊の中で同じ値なので、どの帯が書いても同じ。
            int rowsPerBlock = Math.Max(8, (h + 127) / 128);
            int blocks = (h + rowsPerBlock - 1) / rowsPerBlock;
            var blockHist = new long[blocks][];
            var po = CoreParallelism.Options();
            Parallel.For(0, blocks, po, b =>
            {
                var hh = new long[256];
                int y0 = b * rowsPerBlock, y1 = Math.Min(h, y0 + rowsPerBlock);
                for (int y = y0; y < y1; y++)
                {
                    int i = y * w;
                    int runLabel = -1, runLen = 0;
                    for (int x = 0; x < w; x++, i++)
                    {
                        int a = labels[i];
                        if (a < 0)
                        {
                            if (runLen > 0) System.Threading.Interlocked.Add(ref area[runLabel], runLen);
                            runLabel = -1;
                            runLen = 0;
                            continue;
                        }
                        if (a == runLabel)
                        {
                            runLen++;
                        }
                        else
                        {
                            if (runLen > 0) System.Threading.Interlocked.Add(ref area[runLabel], runLen);
                            runLabel = a;
                            runLen = 1;
                            boxMin[a] = boxMax[a] = PackRgb(px[i]);
                            isClear[a] = px[i].a == 0;
                        }
                        if (x + 1 < w && labels[i + 1] >= 0)
                            hh[labels[i + 1] == a ? 0 : ColorStep(px[i], px[i + 1])]++;
                        if (y + 1 < h && labels[i + w] >= 0)
                            hh[labels[i + w] == a ? 0 : ColorStep(px[i], px[i + w])]++;
                    }
                    if (runLen > 0) System.Threading.Interlocked.Add(ref area[runLabel], runLen);
                }
                blockHist[b] = hh;
            });
            for (int b = 0; b < blocks; b++)
                for (int d = 0; d < 256; d++) hist[d] += blockHist[b][d];

            // 差ごとの置き場所を決める。差 0 は塊の内側なのでつなぐ辺に入らない。
            var offset = new long[stepMax + 2];
            long total = 0;
            for (int d = 1; d <= stepMax; d++)
            {
                offset[d] = total;
                total += hist[d];
            }
            offset[stepMax + 1] = total;
            if (total > int.MaxValue / 2)
                throw new InvalidOperationException($"edges too many: {total}");
            int* ends = total > 0 ? scratch.Int((int)total * 2, clear: false) : null;
            // 帯 b の差 d の最初の置き場所 = 差 d の置き場所 + 前の帯の差 d の辺の数の合計。
            var blockFill = new long[blocks][];
            var running = (long[])offset.Clone();
            for (int b = 0; b < blocks; b++)
            {
                blockFill[b] = (long[])running.Clone();
                for (int d = 1; d <= stepMax; d++) running[d] += blockHist[b][d];
            }
            Parallel.For(0, blocks, po, b =>
            {
                long[] fill = blockFill[b];
                int y0 = b * rowsPerBlock, y1 = Math.Min(h, y0 + rowsPerBlock);
                for (int y = y0; y < y1; y++)
                {
                    int i = y * w;
                    for (int x = 0; x < w; x++, i++)
                    {
                        int a = labels[i];
                        if (a < 0) continue;
                        if (x + 1 < w && labels[i + 1] >= 0 && labels[i + 1] != a)
                        {
                            int d = ColorStep(px[i], px[i + 1]);
                            if (d > 0 && d <= stepMax)     // 差 0 は、台紙を切れ目で分けた所(CloseOutlines)
                            {
                                long at = fill[d]++ * 2;
                                ends[at] = a;
                                ends[at + 1] = labels[i + 1];
                            }
                        }
                        if (y + 1 < h && labels[i + w] >= 0 && labels[i + w] != a)
                        {
                            int d = ColorStep(px[i], px[i + w]);
                            if (d > 0 && d <= stepMax)
                            {
                                long at = fill[d]++ * 2;
                                ends[at] = a;
                                ends[at + 1] = labels[i + w];
                            }
                        }
                    }
                }
            });

            // 辺は差の小さい順に並んでいるので、差 BackgroundStep(= 1)の辺は先頭にまとまっている。
            long unseen = stepMax >= BackgroundStep ? hist[BackgroundStep] : 0;
            int* background = BackgroundFlats(labels, w, h, flatCount, ends, unseen, boxMin, area, scratch);
            var marks = new FlatMarks { Clear = isClear, Background = background, ApartSheet = s.ApartSheet, Wide = WideFlats(area, isClear, flatCount) };
            marks.GroundTones = GroundTonesOf(labels, w, h, boxMin, marks.Wide);
            marks.Sheet = SheetFlats(labels, w, h, flatCount, boxMin, marks.Wide, scratch, out marks.SheetTones);
            int* sheet = s.ApartSheet ? marks.Sheet : null;
            if (sheet != null) {
                marks.Crisp = KeepCrisp(px, labels, w, h, flatCount, marks.Wide, boxMin, marks.SheetTones, scratch);
                if (marks.SheetTones.Length > 1) {
                    AddToneEdges(labels, w, h, flatCount, boxMin, sheet, marks.SheetTones, scratch);
                }
            }
            int widthMax = s.WidthMax;
            // 背景の面は、色が近くても、ほかの塊とつながない(白い布の裾が余白と 1 つの領域になると、余白と一緒に選択から外れる)。台紙を分けるときは、台紙も。
            // 透明な所は、見える所とつながない(Clear)。つなぐのは 1 本ずつなので、表を引くのは先に並列で済ませ、またぐ辺に印(端の番号 −1)を付けておく。
            RowLoop.For(0, (int)((total + FlatChunk - 1) / FlatChunk), po, c => {
                for (long e = (long)c * FlatChunk, end = Math.Min(total, e + FlatChunk); e < end; e++) {
                    int a = ends[e * 2], b = ends[e * 2 + 1];
                    if (isClear[a] != isClear[b] || (background != null && background[a] != background[b]) || (sheet != null && sheet[a] != sheet[b])) {
                        ends[e * 2] = -1;
                    }
                }
            });
            for (long e = 0; e < total; e++)
            {
                if (ends[e * 2] < 0) {
                    continue;
                }
                int ra = Find(parent, ends[e * 2]);
                int rb = Find(parent, ends[e * 2 + 1]);
                if (ra == rb) continue;
                int minA = boxMin[ra], minB = boxMin[rb], maxA = boxMax[ra], maxB = boxMax[rb];
                int rMin = Math.Min(minA & 255, minB & 255), rMax = Math.Max(maxA & 255, maxB & 255);
                if (rMax - rMin > widthMax) continue;
                int gMin = Math.Min((minA >> 8) & 255, (minB >> 8) & 255), gMax = Math.Max((maxA >> 8) & 255, (maxB >> 8) & 255);
                if (gMax - gMin > widthMax) continue;
                int bMin = Math.Min((minA >> 16) & 255, (minB >> 16) & 255), bMax = Math.Max((maxA >> 16) & 255, (maxB >> 16) & 255);
                if (bMax - bMin > widthMax) continue;
                if (area[ra] < area[rb]) { int t = ra; ra = rb; rb = t; }
                parent[rb] = ra;
                area[ra] += area[rb];
                boxMin[ra] = rMin | (gMin << 8) | (bMin << 16);
                boxMax[ra] = rMax | (gMax << 8) | (bMax << 16);
            }
            return marks;
        }

        // 塊に領域の番号を付ける。小さな塊の画素は、混色なら被覆率の高い側へ、そうでなければ色の近い隣へ割り当てる。
        private void AssignSmall(Color32* px, int* parent, int* area, int flatCount, int minArea, in FlatMarks marks, WorkScratch scratch)
        {
            int* background = marks.Background;
            bool* clear = marks.Clear;
            const int Pending = -2, InFrontier = -3;
            int w = Width, h = Height;
            int* labels = Labels;
            byte* mix = Mix;
            int* regionOf = scratch.Int(Math.Max(1, flatCount), clear: false);
            int regions = 0;
            for (int k = 0; k < flatCount; k++)
            {
                int root = Find(parent, k);
                if (root != k) continue;
                regionOf[k] = area[k] >= minArea ? ++regions : Pending;
            }
            // 背景の地・地から続く先の塊は、それぞれ同じ印どうしでしかつながっていないので、根の印が領域の印になる。
            for (int k = 0; background != null && k < flatCount; k++) {
                if (background[k] != 0 && parent[k] == k && regionOf[k] > 0) {
                    Background ??= new bool[regions + 1];
                    BackgroundFace ??= new bool[regions + 1];
                    Background[regionOf[k]] = background[k] == 1;
                    BackgroundFace[regionOf[k]] = true;
                }
            }
            for (int k = 0; k < flatCount; k++) {
                if (clear[k] && parent[k] == k && regionOf[k] > 0) {
                    Clear ??= new bool[regions + 1];
                    Clear[regionOf[k]] = true;
                }
            }

            // 根でない塊も、根と同じ番号を表に持たせる(画素ごとの付け替えは表を読むだけにして、並列に回す)。
            for (int k = 0; k < flatCount; k++)
                regionOf[k] = regionOf[Find(parent, k)];
            MarkSheet(marks, regionOf, flatCount, regions);
            int rowsPerBlock = Math.Max(8, (h + 127) / 128);
            int blocks = (h + rowsPerBlock - 1) / rowsPerBlock;
            var smallOf = new int[blocks];
            Parallel.For(0, blocks, CoreParallelism.Options(), b =>
            {
                int i0 = b * rowsPerBlock * w, i1 = Math.Min(h, (b + 1) * rowsPerBlock) * w;
                int n0 = 0;
                for (int i = i0; i < i1; i++)
                {
                    int flat = labels[i];
                    if (flat < 0) { labels[i] = 0; mix[i] = MixInterior; continue; }
                    int region = regionOf[flat];
                    labels[i] = region;
                    mix[i] = MixInterior;
                    if (region == Pending) n0++;
                }
                smallOf[b] = n0;
            });
            int small = 0;
            for (int b = 0; b < blocks; b++) small += smallOf[b];
            SmallPixels = small;
            if (small == 0) { RegionCount = regions; return; }

            int* list = scratch.Int(small, clear: false);
            int* assigned = scratch.Int(small, clear: false);
            int n = small;
            var listStart = new int[blocks];
            for (int b = 1; b < blocks; b++) listStart[b] = listStart[b - 1] + smallOf[b - 1];
            Parallel.For(0, blocks, CoreParallelism.Options(), b =>
            {
                if (smallOf[b] == 0) return;
                int at = listStart[b];
                for (int i = b * rowsPerBlock * w, end = Math.Min(h, (b + 1) * rowsPerBlock) * w; i < end; i++)
                {
                    if (labels[i] != Pending) continue;
                    list[at] = i;
                    at++;
                }
            });

            // 窓の中で見るのは大きな領域の画素だけ(割り当ての順で結果が変わらないように、書き戻しは後で)。
            // 小さな塊の画素ごとの混色の判定は、この時点の領域の番号(labels。この間は書かない)だけを読み、自分の位置にだけ書くので、並列に回せる。
            int mixture = 0;
            int* partners = scratch.Int(small, clear: false);
            int smallBlock = 1 << 12;
            int smallBlocks = (n + smallBlock - 1) / smallBlock;
            var mixtureOf = new int[smallBlocks];
            Parallel.For(0, smallBlocks, CoreParallelism.Options(), b => {
                int count = 0;
                for (int k = b * smallBlock, end = Math.Min(n, k + smallBlock); k < end; k++) {
                    int i = list[k];
                    if (TryMixture(px, labels, w, h, i % w, i / w, out int label, out int partner, out byte coverage)) {
                        assigned[k] = label;
                        partners[k] = partner;
                        mix[i] = coverage;
                        count++;
                    } else {
                        assigned[k] = Pending;
                        mix[i] = MixThin;
                    }
                }
                mixtureOf[b] = count;
            });
            for (int b = 0; b < smallBlocks; b++) {
                mixture += mixtureOf[b];
            }
            MixturePixels = mixture;
            if (mixture > 0)
            {
                _mixtureIndex = new NativeBuffer((long)mixture * sizeof(int), NativeUsage.Selection);
                _mixturePartner = new NativeBuffer((long)mixture * sizeof(int), NativeUsage.Selection);
                int at = 0;
                for (int k = 0; k < n; k++)
                {
                    if (mix[list[k]] < MixCoverageMin) continue;
                    MixtureIndex[at] = list[k];
                    MixturePartner[at] = partners[k];
                    at++;
                }
            }
            CountMixtureRows(w, h);
            for (int k = 0; k < n; k++)
                labels[list[k]] = assigned[k];

            // 残りは外側から順に、色の近い隣の領域へ。
            int* cur = scratch.Int(small, clear: false);
            int* next = scratch.Int(small, clear: false);
            int nCur = 0;
            for (int k = 0; k < n; k++)
            {
                int i = list[k];
                if (labels[i] != Pending) continue;
                int x = i % w, y = i / w;
                if ((x > 0 && labels[i - 1] > 0) || (x + 1 < w && labels[i + 1] > 0)
                    || (y > 0 && labels[i - w] > 0) || (y + 1 < h && labels[i + w] > 0))
                {
                    labels[i] = InFrontier;
                    cur[nCur++] = i;
                }
            }
            while (nCur > 0)
            {
                for (int k = 0; k < nCur; k++)
                {
                    int i = cur[k], x = i % w, y = i / w;
                    int best = 0, bestDist = int.MaxValue;
                    if (x > 0) Consider(px, labels, i, i - 1, ref best, ref bestDist);
                    if (x + 1 < w) Consider(px, labels, i, i + 1, ref best, ref bestDist);
                    if (y > 0) Consider(px, labels, i, i - w, ref best, ref bestDist);
                    if (y + 1 < h) Consider(px, labels, i, i + w, ref best, ref bestDist);
                    assigned[k] = best;
                }
                for (int k = 0; k < nCur; k++)
                    labels[cur[k]] = assigned[k];
                int nNext = 0;
                for (int k = 0; k < nCur; k++)
                {
                    int i = cur[k], x = i % w, y = i / w;
                    if (x > 0 && labels[i - 1] == Pending) { labels[i - 1] = InFrontier; next[nNext++] = i - 1; }
                    if (x + 1 < w && labels[i + 1] == Pending) { labels[i + 1] = InFrontier; next[nNext++] = i + 1; }
                    if (y > 0 && labels[i - w] == Pending) { labels[i - w] = InFrontier; next[nNext++] = i - w; }
                    if (y + 1 < h && labels[i + w] == Pending) { labels[i + w] = InFrontier; next[nNext++] = i + w; }
                }
                int* swap = cur; cur = next; next = swap;
                nCur = nNext;
            }

            // どの領域にも届かない小さな塊(透明に囲まれた小さな島)は、それぞれ 1 つの領域にする。
            for (int k = 0; k < n; k++)
            {
                if (labels[list[k]] != Pending) continue;
                int id = ++regions;
                int top = 0;
                cur[top++] = list[k];
                labels[list[k]] = id;
                while (top > 0)
                {
                    int i = cur[--top], x = i % w, y = i / w;
                    if (x > 0 && labels[i - 1] == Pending) { labels[i - 1] = id; cur[top++] = i - 1; }
                    if (x + 1 < w && labels[i + 1] == Pending) { labels[i + 1] = id; cur[top++] = i + 1; }
                    if (y > 0 && labels[i - w] == Pending) { labels[i - w] = id; cur[top++] = i - w; }
                    if (y + 1 < h && labels[i + w] == Pending) { labels[i + w] = id; cur[top++] = i + w; }
                }
            }
            RegionCount = regions;
            Background = Grown(Background, regions + 1);
            BackgroundFace = Grown(BackgroundFace, regions + 1);
            Clear = Grown(Clear, regions + 1);
            Sheet = Grown(Sheet, regions + 1);
            PlainPixels = Grown(PlainPixels, regions + 1);
        }

        // 領域ごとの表を、後から増えた領域の分まで伸ばす(増えた分は偽・0。null は null のまま)。
        private static T[] Grown<T>(T[] marks, int length) {
            if (marks != null && marks.Length < length) {
                Array.Resize(ref marks, length);
            }
            return marks;
        }

        private static void Consider(Color32* px, int* labels, int i, int neighbor, ref int best, ref int bestDist)
        {
            int l = labels[neighbor];
            if (l <= 0) return;
            int d = RgbDistance(px[i], px[neighbor]);
            if (d < bestDist)
            {
                bestDist = d;
                best = l;
            }
        }

        // 窓の中の 2 つの領域の色(いちばん近い画素の色。グラデの中でもその場の色になる)を結ぶ線分に乗っていれば混色。
        /// <summary>
        /// 色 p が、2 色 a・b を結ぶ線分の上(各成分の差の最大 <see cref="MixtureResidualMax"/> 以下)にあるか。両端が
        /// <see cref="MixtureEndsMin"/> 以上離れているときだけ(離れていないと割合が決まらない)。t は a の割合(0〜1)、
        /// residual は線分からの残差。領域の地図の小さな塊の混色(<see cref="TryMixture"/>)・細い領域の縁・混色帯の細い線が、
        /// 同じ判定で「2 つの色の混色か」を決める(判定を 1 か所にする)。
        /// </summary>
        internal static bool OnMixtureSegment(Color32 p, float ar, float ag, float ab, float br, float bg, float bb,
            out float t, out float residual)
        {
            t = 0f;
            residual = float.MaxValue;
            float dr = (float)(ar - br), dg = (float)(ag - bg), db = (float)(ab - bb);
            if (Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db))) < MixtureEndsMin) return false;
            t = (float)((float)((float)((float)((float)(p.r - br) * dr) + (float)((float)(p.g - bg) * dg)) + (float)((float)(p.b - bb) * db)) / (float)((float)((float)(dr * dr) + (float)(dg * dg)) + (float)(db * db)));
            t = t < 0f ? 0f : t > 1f ? 1f : t;
            residual = Math.Max(Math.Abs((float)(p.r - (float)(br + (float)(t * dr)))),
                Math.Max(Math.Abs((float)(p.g - (float)(bg + (float)(t * dg)))), Math.Abs((float)(p.b - (float)(bb + (float)(t * db))))));
            return residual <= MixtureResidualMax;
        }

        /// <summary>
        /// 画素の色どうしの <see cref="OnMixtureSegment(Color32,float,float,float,float,float,float,out float,out float)"/>。色の差と内積は整数のまま足す(float が誤差なく
        /// 持てる大きさなので、答えは同じ)。float に丸めるのは割り算からあとだけ。
        /// </summary>
        internal static bool OnMixtureSegment(Color32 p, Color32 a, Color32 b, out float t, out float residual) {
            t = 0f;
            residual = float.MaxValue;
            int dr = a.r - b.r, dg = a.g - b.g, db = a.b - b.b;
            if (Math.Max(Math.Abs(dr), Math.Max(Math.Abs(dg), Math.Abs(db))) < MixtureEndsMin) {
                return false;
            }
            float share = (float)((float)((p.r - b.r) * dr + (p.g - b.g) * dg + (p.b - b.b) * db) / (float)(dr * dr + dg * dg + db * db));
            share = share < 0f ? 0f : share > 1f ? 1f : share;
            float r = Math.Abs((float)(p.r - (float)(b.r + (float)(share * dr))));
            float g = Math.Abs((float)(p.g - (float)(b.g + (float)(share * dg))));
            float bl = Math.Abs((float)(p.b - (float)(b.b + (float)(share * db))));
            float worst = r > g ? r : g;
            worst = worst > bl ? worst : bl;
            t = share;
            residual = worst;
            return worst <= MixtureResidualMax;
        }

        private static bool TryMixture(Color32* px, int* labels, int w, int h, int x, int y, out int label, out int partner, out byte coverage)
        {
            label = 0;
            partner = 0;
            coverage = 0;
            int* candLabel = stackalloc int[MaxMixtureCandidates];
            int* candDist = stackalloc int[MaxMixtureCandidates];
            int* candIndex = stackalloc int[MaxMixtureCandidates];
            int count = 0;
            int y0 = Math.Max(0, y - MixtureWindowRadius), y1 = Math.Min(h - 1, y + MixtureWindowRadius);
            int x0 = Math.Max(0, x - MixtureWindowRadius), x1 = Math.Min(w - 1, x + MixtureWindowRadius);
            for (int ny = y0; ny <= y1; ny++)
            {
                for (int nx = x0; nx <= x1; nx++)
                {
                    int ni = ny * w + nx;
                    int l = labels[ni];
                    if (l <= 0) continue;
                    int dist = Math.Abs(nx - x) + Math.Abs(ny - y);
                    int found = -1;
                    for (int c = 0; c < count; c++)
                        if (candLabel[c] == l) { found = c; break; }
                    if (found >= 0)
                    {
                        if (dist < candDist[found]) { candDist[found] = dist; candIndex[found] = ni; }
                    }
                    else if (count < MaxMixtureCandidates)
                    {
                        candLabel[count] = l;
                        candDist[count] = dist;
                        candIndex[count] = ni;
                        count++;
                    }
                }
            }
            if (count < 2) return false;

            Color32 p = px[y * w + x];
            float bestResidual = float.MaxValue, bestT = 0f;
            int bestA = 0, bestB = 0;
            for (int a = 0; a < count; a++)
            {
                Color32 ca = px[candIndex[a]];
                for (int b = a + 1; b < count; b++)
                {
                    Color32 cb = px[candIndex[b]];
                    if (!OnMixtureSegment(p, ca, cb, out float t, out float res)) continue;
                    if (res < bestResidual)
                    {
                        bestResidual = res;
                        bestT = t;
                        bestA = candLabel[a];
                        bestB = candLabel[b];
                    }
                }
            }
            if (bestResidual > MixtureResidualMax) return false;
            label = bestT >= MajorityShare ? bestA : bestB;
            partner = bestT >= MajorityShare ? bestB : bestA;
            float cover = Math.Max(bestT, (float)(1f - bestT));
            coverage = (byte)Math.Max(MixCoverageMin, Math.Min(255, (int)(float)((float)(cover * 255f) + 0.5f)));
            return true;
        }

        private void BuildTables(Color32* px, int stepMax)
        {
            int w = Width, h = Height, count = RegionCount;
            int* labels = Labels;
            byte* mix = Mix;
            _regions = new NativeBuffer((long)(count + 1) * sizeof(RegionInfo), NativeUsage.Selection);
            RegionInfo* table = Regions;
            new Span<RegionInfo>(table, count + 1).Clear();
            using var sums = new NativeBuffer((long)(count + 1) * 6 * sizeof(long), NativeUsage.Work);
            long* sum = (long*)sums.Ptr;
            new Span<long>(sum, (count + 1) * 6).Clear();
            for (int r = 1; r <= count; r++)
            {
                table[r].MinX = w;
                table[r].MinY = h;
                table[r].MaxX = -1;
                table[r].MaxY = -1;
                table[r].BoxMin = 255 | (255 << 8) | (255 << 16);
            }
            using var pairs = new PairTable();
            // 隣り合う組の数え上げ(辺の出現順に並ぶ表)は、行の帯ごとに自分の表へ並列に数え、帯の順に本体の表へ足す
            // (表の並びは「画素の走査順で最初に現れた順」なので、帯を順に足せば直列のときと同じ並びになる)。
            int rowsPerBlock = Math.Max(8, (h + 127) / 128);
            int blocks = (h + rowsPerBlock - 1) / rowsPerBlock;
            var locals = new PairTable[blocks];
            Parallel.For(0, blocks, CoreParallelism.Options(), b =>
            {
                var local = new PairTable();
                locals[b] = local;
                int y0 = b * rowsPerBlock, y1 = Math.Min(h, y0 + rowsPerBlock);
                for (int y = y0; y < y1; y++)
                {
                    int i = y * w;
                    for (int x = 0; x < w; x++, i++)
                    {
                        if (labels[i] <= 0) continue;
                        if (x + 1 < w) NotePair(px, i, i + 1, labels, mix, local, stepMax);
                        if (y + 1 < h) NotePair(px, i, i + w, labels, mix, local, stepMax);
                    }
                }
            });
            for (int b = 0; b < blocks; b++)
            {
                pairs.MergeFrom(locals[b]);
                locals[b].Dispose();
                locals[b] = null;
            }
            // 領域ごとの面積・範囲・色の合計は、画素の足し算・最小・最大・論理和だけなので、行の帯ごとに自分の表へ並列に集めて、あとで足し合わせても
            // 直列のときと 1 ビットも違わない。帯ごとの表の合計が、画素の領域の層(labels と同じ大きさ)を超えない数まで帯を分ける(1 つなら直列のまま)。
            long perBand = (long)(count + 1) * (sizeof(RegionInfo) + 6 * sizeof(long));
            int bandCount = (int)Math.Max(1L, Math.Min(Math.Min(CoreParallelism.Max(), h), (long)w * h * sizeof(int) / Math.Max(1L, perBand)));
            if (bandCount == 1) {
                AccumulateRegions(px, labels, mix, w, h, 0, h, table, sum);
            } else {
                var extraTables = new NativeBuffer[bandCount];
                try {
                    Parallel.For(0, bandCount, CoreParallelism.Options(), b => {
                        int y0 = (int)((long)h * b / bandCount), y1 = (int)((long)h * (b + 1) / bandCount);
                        if (b == 0) {
                            AccumulateRegions(px, labels, mix, w, h, y0, y1, table, sum);
                            return;
                        }
                        var buffer = extraTables[b] = new NativeBuffer(perBand, NativeUsage.Work);
                        RegionInfo* local = (RegionInfo*)buffer.Ptr;
                        long* localSum = (long*)((byte*)buffer.Ptr + (long)(count + 1) * sizeof(RegionInfo));
                        InitRegionTable(local, localSum, count, w, h);
                        AccumulateRegions(px, labels, mix, w, h, y0, y1, local, localSum);
                    });
                    for (int b = 1; b < bandCount; b++) {
                        RegionInfo* local = (RegionInfo*)extraTables[b].Ptr;
                        long* localSum = (long*)((byte*)extraTables[b].Ptr + (long)(count + 1) * sizeof(RegionInfo));
                        for (int r = 1; r <= count; r++) {
                            ref RegionInfo into = ref table[r];
                            ref RegionInfo from = ref local[r];
                            into.Area += from.Area;
                            into.InteriorArea += from.InteriorArea;
                            into.HasCore |= from.HasCore;
                            if (from.MinX < into.MinX) {
                                into.MinX = from.MinX;
                            }
                            if (from.MaxX > into.MaxX) {
                                into.MaxX = from.MaxX;
                            }
                            if (from.MinY < into.MinY) {
                                into.MinY = from.MinY;
                            }
                            if (from.MaxY > into.MaxY) {
                                into.MaxY = from.MaxY;
                            }
                            into.BoxMin = Math.Min(into.BoxMin & 255, from.BoxMin & 255) | (Math.Min((into.BoxMin >> 8) & 255, (from.BoxMin >> 8) & 255) << 8)
                                | (Math.Min((into.BoxMin >> 16) & 255, (from.BoxMin >> 16) & 255) << 16);
                            into.BoxMax = Math.Max(into.BoxMax & 255, from.BoxMax & 255) | (Math.Max((into.BoxMax >> 8) & 255, (from.BoxMax >> 8) & 255) << 8)
                                | (Math.Max((into.BoxMax >> 16) & 255, (from.BoxMax >> 16) & 255) << 16);
                            for (int k = r * 6, end = k + 6; k < end; k++) {
                                sum[k] += localSum[k];
                            }
                        }
                    }
                } finally {
                    for (int b = 1; b < bandCount; b++) {
                        extraTables[b]?.Release();
                    }
                }
            }
            int thinRegions = 0;
            for (int r = 1; r <= count; r++)
            {
                ref RegionInfo info = ref table[r];
                if (!info.HasCore && info.Area > 0) thinRegions++;
                int at = r * 6;
                int offset = info.InteriorArea > 0 ? 3 : 0;
                float n = Math.Max(1, info.InteriorArea > 0 ? info.InteriorArea : info.Area);
                info.R = sum[at + offset] / n;
                info.G = sum[at + offset + 1] / n;
                info.B = sum[at + offset + 2] / n;
            }
            ThinRegions = thinRegions;
            _adjacency = pairs.TakeEntries();
            AdjacencyCount = pairs.Count;
        }

        // 領域の表(と、色の合計の表)を空の状態にする(範囲は反対の端から・色の範囲は単位元から)。
        private static void InitRegionTable(RegionInfo* table, long* sum, int count, int w, int h) {
            new Span<RegionInfo>(table, count + 1).Clear();
            new Span<long>(sum, (count + 1) * 6).Clear();
            for (int r = 1; r <= count; r++) {
                table[r].MinX = w;
                table[r].MinY = h;
                table[r].MaxX = -1;
                table[r].MaxY = -1;
                table[r].BoxMin = 255 | (255 << 8) | (255 << 16);
            }
        }

        // 行 y0〜y1-1 の画素を、領域の表と色の合計へ集める。
        private static void AccumulateRegions(Color32* px, int* labels, byte* mix, int w, int h, int y0, int y1, RegionInfo* table, long* sum) {
            for (int y = y0, i = y0 * w; y < y1; y++) {
                for (int x = 0; x < w; x++, i++) {
                    int l = labels[i];
                    if (l <= 0) {
                        continue;
                    }
                    ref RegionInfo info = ref table[l];
                    Color32 c = px[i];
                    info.Area++;
                    if (!info.HasCore && x > 0 && x + 1 < w && y > 0 && y + 1 < h
                        && labels[i - 1] == l && labels[i + 1] == l
                        && labels[i - w - 1] == l && labels[i - w] == l && labels[i - w + 1] == l
                        && labels[i + w - 1] == l && labels[i + w] == l && labels[i + w + 1] == l) {
                        info.HasCore = true;
                    }
                    if (x < info.MinX) {
                        info.MinX = x;
                    }
                    if (x > info.MaxX) {
                        info.MaxX = x;
                    }
                    if (y < info.MinY) {
                        info.MinY = y;
                    }
                    if (y > info.MaxY) {
                        info.MaxY = y;
                    }
                    int at = l * 6;
                    sum[at] += c.r;
                    sum[at + 1] += c.g;
                    sum[at + 2] += c.b;
                    if (mix[i] == MixInterior) {
                        info.InteriorArea++;
                        sum[at + 3] += c.r;
                        sum[at + 4] += c.g;
                        sum[at + 5] += c.b;
                        info.BoxMin = Math.Min(info.BoxMin & 255, c.r) | (Math.Min((info.BoxMin >> 8) & 255, c.g) << 8)
                            | (Math.Min((info.BoxMin >> 16) & 255, c.b) << 16);
                        info.BoxMax = Math.Max(info.BoxMax & 255, c.r) | (Math.Max((info.BoxMax >> 8) & 255, c.g) << 8)
                            | (Math.Max((info.BoxMax >> 16) & 255, c.b) << 16);
                    }
                }
            }
        }

        private static void NotePair(Color32* px, int i, int j, int* labels, byte* mix, PairTable pairs, int stepMax)
        {
            int a = labels[i], b = labels[j];
            if (a == b || b <= 0) return;
            if (a > b) { int t = a; a = b; b = t; }
            RegionAdjacency* e = pairs.GetOrAdd(a, b);
            e->Contact++;
            if (mix[i] >= MixCoverageMin || mix[j] >= MixCoverageMin) e->MixtureContact++;
            int step = ColorStep(px[i], px[j]);
            if (step <= stepMax) {
                e->SoftContact++;
                e->StepSum += step;
            }
            if (step <= BackgroundStep) {
                e->UnseenContact++;
            }
        }

        // 隣り合う領域の組の表。組の数は領域の多いテクスチャで数百万になるのでヒープの外に置く(開番地のハッシュ表)。
        // 組は最初に現れた順に並ぶので、結果は画素の並びだけで決まる。
        private sealed class PairTable : IDisposable
        {
            private const int InitialBits = 12;
            private NativeBuffer _slots;     // 組の添字 + 1。0 は空き
            private NativeBuffer _entries;
            private int _bits;
            private int _entryCapacity;

            public int Count { get; private set; }

            public PairTable()
            {
                AllocateSlots(InitialBits);
                _entryCapacity = 1 << (InitialBits - 1);
                _entries = new NativeBuffer((long)_entryCapacity * sizeof(RegionAdjacency), NativeUsage.Selection);
            }

            private void AllocateSlots(int bits)
            {
                _bits = bits;
                _slots?.Release();
                _slots = new NativeBuffer((long)sizeof(int) << bits, NativeUsage.Work);
                new Span<int>((void*)_slots.Ptr, 1 << bits).Clear();
            }

            private int SlotOf(int a, int b)
            {
                ulong key = ((ulong)(uint)a << 32) | (uint)b;
                return (int)((key * 0x9E3779B97F4A7C15UL) >> (64 - _bits));
            }

            // 直前に引いた組(境界に沿って同じ組が続くので、ハッシュを引かずに済む)。
            private int _lastA = -1, _lastB = -1, _lastIndex;

            public RegionAdjacency* GetOrAdd(int a, int b)
            {
                int* slots = (int*)_slots.Ptr;
                var entries = (RegionAdjacency*)_entries.Ptr;
                if (a == _lastA && b == _lastB) return entries + _lastIndex;
                int mask = (1 << _bits) - 1;
                int at = SlotOf(a, b);
                while (slots[at] != 0)
                {
                    RegionAdjacency* e = entries + (slots[at] - 1);
                    if (e->A == a && e->B == b)
                    {
                        _lastA = a; _lastB = b; _lastIndex = slots[at] - 1;
                        return e;
                    }
                    at = (at + 1) & mask;
                }
                if (Count == _entryCapacity) entries = GrowEntries();
                // 半分より埋まったら広げる(開番地は埋まるほど遅くなる)。
                if ((Count + 1) * 2L > 1L << _bits)
                {
                    GrowSlots();
                    slots = (int*)_slots.Ptr;
                    mask = (1 << _bits) - 1;
                    at = SlotOf(a, b);
                    while (slots[at] != 0) at = (at + 1) & mask;
                }
                slots[at] = Count + 1;
                RegionAdjacency* added = entries + Count;
                *added = new RegionAdjacency { A = a, B = b };
                _lastA = a; _lastB = b; _lastIndex = Count;
                Count++;
                return added;
            }

            private RegionAdjacency* GrowEntries()
            {
                int capacity = _entryCapacity * 2;
                var grown = new NativeBuffer((long)capacity * sizeof(RegionAdjacency), NativeUsage.Selection);
                Buffer.MemoryCopy((void*)_entries.Ptr, (void*)grown.Ptr, (long)capacity * sizeof(RegionAdjacency), (long)Count * sizeof(RegionAdjacency));
                _entries.Release();
                _entries = grown;
                _entryCapacity = capacity;
                return (RegionAdjacency*)grown.Ptr;
            }

            private void GrowSlots()
            {
                AllocateSlots(_bits + 1);
                int* slots = (int*)_slots.Ptr;
                var entries = (RegionAdjacency*)_entries.Ptr;
                int mask = (1 << _bits) - 1;
                for (int k = 0; k < Count; k++)
                {
                    int at = SlotOf(entries[k].A, entries[k].B);
                    while (slots[at] != 0) at = (at + 1) & mask;
                    slots[at] = k + 1;
                }
            }

            /// <summary>別の表の組を、その並びの順に足す(数は足し合わせる。新しい組はこの表の後ろに並ぶ)。</summary>
            public void MergeFrom(PairTable other)
            {
                var src = (RegionAdjacency*)other._entries.Ptr;
                for (int k = 0; k < other.Count; k++)
                {
                    RegionAdjacency* e = GetOrAdd(src[k].A, src[k].B);
                    e->Contact += src[k].Contact;
                    e->MixtureContact += src[k].MixtureContact;
                    e->SoftContact += src[k].SoftContact;
                    e->UnseenContact += src[k].UnseenContact;
                    e->StepSum += src[k].StepSum;
                }
            }

            /// <summary>組の並びを手放す(以後の持ち主が <see cref="NativeBuffer.Release"/> する)。</summary>
            public NativeBuffer TakeEntries()
            {
                NativeBuffer taken = _entries;
                _entries = null;
                return taken;
            }

            public void Dispose()
            {
                _slots?.Release();
                _entries?.Release();
                _slots = _entries = null;
            }
        }
    }
}
