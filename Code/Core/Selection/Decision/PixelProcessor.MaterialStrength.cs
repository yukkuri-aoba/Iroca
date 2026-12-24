// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // 縁の画素が、混ざり合う 2 つの色の相手を探す距離。ぼかして描いた境は数画素の幅があり、途中の画素は 1〜2 画素幅の細い領域になる。
        // ゆるやかな階調(境の帯が受け持つ)では、遠くの色との混ざりと見誤るので、細かい縁と同じ RegionMap.MixtureWindowRadius まで。
        private const int ThinEdgeReach = 8;

        /// <summary>
        /// 新しい選択の、画素ごとの強さ(領域の決定の後の段)。1 行ずつ、ほかの行の強さを見ずに求められるところまでを受け持つ:
        /// 選んだ領域・境の帯・色移りの升 → 2 つの領域の混色 → 細い領域の縁。行をまたぐ段(除外の壁・つながらない半透明)は持たない。
        /// 確定(<see cref="RunMaterialSelection"/>)は全部の行を強さの配列へ書き、操作中(<see cref="ShrinkInto"/>)は行を溜めずに縮小先へ
        /// 足し込む。式はここだけにあるので、2 つの道の強さは食い違わない。
        /// 指す先(地図・原本・マスク)の持ち主は呼び出し側で、使い終わるまで保つこと。
        /// </summary>
        internal sealed class MaterialStrengthRows {
            /// <summary>領域ごとの扱い。Selected・Band・Tint は強さの式で、どれか 1 つ。Thin は細い領域(混色の画素なら被覆率にする)の印。None = いつも強さ 0(画素を読まない)。</summary>
            [System.Flags]
            private enum Kind : byte { None = 0, Selected = 1, Band = 2, Tint = 4, Thin = 8 }

            // 行の作業をスタックに置く幅の上限(Unity のテクスチャの辺の上限)。
            private const int MaxStackRow = 16384;
            private readonly MaterialMap _map;
            private readonly RegionMap _regions;
            private readonly MaterialMap.SoftEdge _edge;
            private readonly SoftEdgePairMemo _pairs;
            private readonly Color32* _px;
            private readonly int _w, _h;
            private readonly bool[] _selected;
            private readonly Kind[] _kindOf;
            private readonly int _sampleR, _sampleG, _sampleB;
            private int _limit;             // スポイト色から離れてよい階調(絞らないときは最大の 255)。作った後は変えない
            private readonly int[] _maskColOf, _maskRowBase;
            private readonly ulong* _commonMask;
            private readonly ulong* _zoneMask;
            private readonly bool _masked;

            /// <summary>backgroundSkip = 余白の領域(null 可。選んでいれば塗り、選んでいなければ帯も載せない)。narrow = スポイト色から離れてよい階調(負 = 絞らない)。pairs = 帯の組の控え(null 可)。</summary>
            public MaterialStrengthRows(MaterialMap map, RegionMap regions, MaterialMap.SoftEdge edge, SoftEdgePairMemo pairs, Color32* px, int w, int h,
                bool[] selected, bool[] backgroundSkip, int narrow, Color32 sample, int[] maskColOf, int[] maskRowBase, ulong* commonMask, ulong* zoneMask) {
                _map = map;
                _regions = regions;
                _edge = edge;
                _pairs = pairs;
                _px = px;
                _w = w;
                _h = h;
                _selected = selected;
                _limit = narrow < 0 ? 255 : narrow;
                _sampleR = sample.r;
                _sampleG = sample.g;
                _sampleB = sample.b;
                _maskColOf = maskColOf;
                _maskRowBase = maskRowBase;
                _commonMask = commonMask;
                _zoneMask = zoneMask;
                _masked = maskColOf != null && (commonMask != null || zoneMask != null);
                _kindOf = new Kind[regions.RegionCount + 1];
                RegionInfo* table = regions.Regions;
                for (int r = 0; r < _kindOf.Length; r++) {
                    bool tint = IsTint(r);
                    Kind kind = backgroundSkip != null && backgroundSkip[r] ? selected[r] ? Kind.Selected : Kind.None
                        : tint ? Kind.Tint
                        : edge != null && edge.Listed[r] ? Kind.Band
                        : selected[r] ? Kind.Selected : Kind.None;
                    _kindOf[r] = r > 0 && !table[r].HasCore && !tint ? kind | Kind.Thin : kind;
                }
            }

            /// <summary>離れてよい階調で絞らないときの強さ(ほかは同じ)。</summary>
            public MaterialStrengthRows WithoutLimit() {
                var open = (MaterialStrengthRows)MemberwiseClone();
                open._limit = 255;
                return open;
            }

            public bool IsTranslucent(int x, int y) => _px[(long)y * _w + x].a < OpaqueAlphaMin;

            /// <summary>画素 (x, y) が完全に透明か。つながらない半透明を外す段は、透明な画素を伝うが、外さない(見えないので害が無い。α を透明度に使わないテクスチャでは絵がある)。</summary>
            public bool IsClear(int x, int y) => _px[(long)y * _w + x].a == 0;

            /// <summary>画素の色が、スポイト色から何階調離れているか。</summary>
            public int DistanceAt(int x, int y) => DistanceFromSample(_px[(long)y * _w + x]);

            private bool IsTint(int region) => _edge != null && _edge.TintOn != null && _edge.TintOn[region];

            // 画素の色が、スポイト色から何階調離れているか(成分ごとの差の最大)。
            private int DistanceFromSample(Color32 c) =>
                System.Math.Max(System.Math.Abs(c.r - _sampleR), System.Math.Max(System.Math.Abs(c.g - _sampleG), System.Math.Abs(c.b - _sampleB)));

            /// <summary>スレッドごとの控え(組の控えを作れない帯だけ要る。ほかは null)。</summary>
            public MaterialMap.SoftEdgeMemo NewMemo() => _edge != null && _pairs == null ? new MaterialMap.SoftEdgeMemo() : null;

            /// <summary>
            /// 行 y の列 [x0, x1) の強さを row(列の番号で引く)へ書く。戻り値は、強さが 0 より大きい半透明の画素(α &lt; OpaqueAlphaMin)があるか。
            /// level(null 可)には、離れてよい階調しだいで強さが変わりうる画素に、その画素が離れている階調の段(<see cref="ShrunkStrength.LevelOf"/>)を、
            /// ほかの画素(階調に依らず 0)に <see cref="ShrunkStrength.NoLevel"/> を書く。
            /// </summary>
            public bool Row(int y, int x0, int x1, float* row, byte* level, MaterialMap.SoftEdgeMemo memo) {
                long rowOff = (long)y * _w;
                int* labels = _regions.Labels + rowOff;
                byte* mix = _regions.Mix + rowOff;
                Color32* px = _px + rowOff;
                bool distances = _limit < 255 || level != null;
                int lastLabel = -1;
                Kind kind = Kind.None;
                long lastPairKey = -1L;
                int lastPairSlot = -1;
                bool translucent = false;
                for (int x = x0; x < x1; x++) {
                    int label = labels[x];
                    if (label != lastLabel) {
                        lastLabel = label;
                        kind = _kindOf[label];
                    }
                    float rim = 0f;
                    if (kind == Kind.None && (mix[x] != RegionMap.MixThin || !TryRimShare(x, y, px[x], label, out rim))) {
                        row[x] = 0f;
                        if (level != null) {
                            level[x] = ShrunkStrength.NoLevel;
                        }
                        continue;
                    }
                    Color32 c = px[x];
                    int distance = distances ? DistanceFromSample(c) : 0;
                    if (level != null) {
                        level[x] = ShrunkStrength.LevelOf(distance);
                    }
                    if (distance > _limit || (_masked && IsExcludedAt(_maskColOf, _maskRowBase, x, y, _commonMask, _zoneMask))) {
                        row[x] = 0f;
                        continue;
                    }
                    float s;
                    if ((kind & Kind.Selected) != 0) {
                        s = 1f;
                    } else if ((kind & Kind.Band) != 0) {
                        // 帯の強さは (帯・領域・画素の色) だけで決まるので、組((領域, 色))ごとに 1 度だけまとめて求めた控えから引く。組が
                        // 多すぎて控えを作れない帯だけ、画素ごとに計算し、スレッドごとの小さな控え(MaterialMap.SoftEdgeMemo)に覚える。
                        if (_pairs != null) {
                            long pairKey = SoftEdgePairMemo.KeyOf(label, c.r, c.g, c.b);
                            if (pairKey != lastPairKey) {
                                lastPairKey = pairKey;
                                lastPairSlot = _pairs.Find(pairKey);
                            }
                            s = lastPairSlot >= 0 ? *_pairs.StrengthAt(lastPairSlot) : _map.SoftEdgeStrength(_edge, label, c.r, c.g, c.b);
                        } else {
                            s = memo.Strength(_map, _edge, label, c.r, c.g, c.b);
                        }
                    } else {
                        s = (kind & Kind.Tint) != 0 ? TintShare(label, c) : rim;
                    }
                    if ((kind & Kind.Thin) != 0 && mix[x] == RegionMap.MixInterior && TryThinCoverage(x, y, c, (kind & Kind.Band) != 0 ? RegionMap.MixtureWindowRadius : ThinEdgeReach, out float cover)) {
                        s = cover;
                    }
                    row[x] = s;
                    translucent |= s > 0f && IsFaint(c);
                }
                return MixtureRow(y, x0, x1, row, level) || translucent;
            }

            // 色移りの升: 画素を「白 + 選んだ色 F の混ざり + 無彩の陰」とみなし、F の混ざりの割合だけを取る。
            // 無彩の軸を除いた成分で b = clamp01((p⊥·F⊥) / |F⊥|²)(p⊥ = p − mean(p)·(1,1,1))。画素の色だけで決まる。
            private float TintShare(int label, Color32 c) {
                float fmean = (_edge.TintR[label] + _edge.TintG[label] + _edge.TintB[label]) / 3f;
                float pmean = (c.r + c.g + c.b) / 3f;
                float ar = _edge.TintR[label] - fmean, ag = _edge.TintG[label] - fmean, ab = _edge.TintB[label] - fmean;
                float sT = ((c.r - pmean) * ar + (c.g - pmean) * ag + (c.b - pmean) * ab) / (ar * ar + ag * ag + ab * ab);
                return sT < 0f ? 0f : (sT > 1f ? 1f : sT);
            }

            // 行 y の列 [x0, x1) にある、2 つの領域の混色の画素: 片方だけが選ばれていれば、その側の被覆率。level と戻り値は Row と同じ。
            private bool MixtureRow(int y, int x0, int x1, float* row, byte* level) {
                int first = _regions.MixtureRowFirst[y], end = _regions.MixtureRowFirst[y + 1];
                if (first == end) {
                    return false;
                }
                long rowOff = (long)y * _w;
                int* labels = _regions.Labels;
                byte* mix = _regions.Mix;
                int* index = _regions.MixtureIndex;
                int* partner = _regions.MixturePartner;
                bool translucent = false;
                // 並びは番号の昇順なので、x0 より前は二分探索で飛ばし、x1 に着いたら終える。
                for (int hi = end; first < hi;) {
                    int mid = (first + hi) >> 1;
                    if (index[mid] < rowOff + x0) {
                        first = mid + 1;
                    } else {
                        hi = mid;
                    }
                }
                for (int k = first; k < end && index[k] < rowOff + x1; k++) {
                    int i = index[k], x = (int)(i - rowOff);
                    if (IsTint(labels[i])) {
                        // 升の領域の混色の画素: 升の式(TintShare)で塗る。相手が選んだ領域か別の升なら b のまま、
                        // 相手が選んでいない別の部品なら、相手の色みを F の混ざりと数えないよう、自分の側の被覆率を掛ける。
                        int pr = partner[k];
                        if (!_selected[pr] && !_edge.TintOn[pr]) {
                            row[x] *= mix[i] / 255f;
                        }
                        continue;
                    }
                    bool own = _selected[labels[i]], other = _selected[partner[k]];
                    if (own == other) {
                        continue;
                    }
                    int distance = DistanceFromSample(_px[i]);
                    if (level != null) {
                        level[x] = ShrunkStrength.LevelOf(distance);
                    }
                    if (distance > _limit
                        || (_masked && IsExcludedAt(_maskColOf, _maskRowBase, x, y, _commonMask, _zoneMask))) {
                        continue;
                    }
                    // 選んだ領域と色移りの升の間は、色の続きなので、升の式で決める(被覆率だと、両側より弱い点ができる)。
                    float cover = mix[i] / 255f;
                    row[x] = own && IsTint(partner[k]) ? TintShare(partner[k], _px[i]) : own ? cover : 1f - cover;
                    translucent |= row[x] > 0f && IsFaint(_px[i]);
                }
                return translucent;
            }

            /// <summary>
            /// 細い領域(<see cref="RegionInfo.HasCore"/> が偽。1 画素幅の縁の列など)の画素 p が、選ばれた領域の色 S と選ばれていない領域の色 U の混色なら、
            /// 強さにする S の被覆率 t を返す。上下左右それぞれに、細い領域・小さな塊の画素を飛び越えて(reach 画素まで)
            /// 最初に見つかる芯のある領域の画素を相手の候補とし、色が線分 S-U に乗る(残差 <see cref="RegionMap.MixtureResidualMax"/> 以下・両端の差
            /// <see cref="RegionMap.MixtureEndsMin"/> 以上)組のうち残差の小さいものを採る。混色と言えなければ偽(領域の選択のまま)。
            /// 領域の地図は 4 画素未満の小さな塊の混色(<see cref="RegionMap.Mix"/>)しか見ないので、長い縁の列が 1 つの領域になると、混色が選択に出なかった。
            /// 組・端の決め方は向きに依らない(同じ残差なら領域の番号で決める)。
            /// 色移りの升の領域の画素には使わない: 升の画素は、選んだ色 F の混ざりの割合 b(升の式)で強さが決まっていて、線分 S-U の被覆率で上書きすると、
            /// 白に近い画素(被覆率 0)が塗られず元の色のまま残る。
            /// </summary>
            private bool TryThinCoverage(int x, int y, Color32 p, int reach, out float bestT) {
                int* labels = _regions.Labels;
                byte* mix = _regions.Mix;
                RegionInfo* table = _regions.Regions;
                Color32* px = _px;
                int w = _w, h = _h;
                int* candLabel = stackalloc int[4];
                int* candIndex = stackalloc int[4];
                int* candSide = stackalloc int[4];      // 見つけた方向(0・1 = 左右、2・3 = 上下)。MixtureWindowRadius より遠くで見つけたら + 4
                int count = 0;
                for (int d = 0; d < 4; d++) {
                    int dx = d == 0 ? 1 : d == 1 ? -1 : 0, dy = d == 2 ? 1 : d == 3 ? -1 : 0;
                    int xx = x, yy = y;
                    for (int k = 1; k <= reach; k++) {
                        xx += dx;
                        yy += dy;
                        if (xx < 0 || xx >= w || yy < 0 || yy >= h) {
                            break;
                        }
                        int j = yy * w + xx;
                        int lj = labels[j];
                        if (lj > 0 && table[lj].HasCore && mix[j] == RegionMap.MixInterior) {
                            candLabel[count] = lj;
                            candIndex[count] = j;
                            candSide[count] = k > RegionMap.MixtureWindowRadius ? d + 4 : d;
                            count++;
                            break;
                        }
                    }
                }
                float bestRes = float.MaxValue;
                bestT = 0f;
                int bestS = int.MaxValue, bestU = int.MaxValue;
                for (int a = 0; a < count; a++) {
                    if (!_selected[candLabel[a]]) {
                        continue;
                    }
                    Color32 cs = px[candIndex[a]];
                    for (int b = 0; b < count; b++) {
                        if (_selected[candLabel[b]]) {
                            continue;
                        }
                        // 遠くの相手は、画素をはさんで向かい合う組だけ(線の先が別の色の部品に突き当たる所では、線の色が 2 色の混ざりに見えても、線はぼけた境ではない)。
                        bool far = candSide[a] >= 4 || candSide[b] >= 4;
                        if (far && (candSide[a] & 3) != ((candSide[b] & 3) ^ 1)) {
                            continue;
                        }
                        Color32 cu = px[candIndex[b]];
                        if (!RegionMap.OnMixtureSegment(p, cs.r, cs.g, cs.b, cu.r, cu.g, cu.b, out float t, out float res)) {
                            continue;
                        }
                        if (far && !IsRamp(y * w + x, candIndex[a], candIndex[b], cs, cu)) {
                            continue;
                        }
                        int sl = candLabel[a], ul = candLabel[b];
                        // 同じ残差・同じ領域の組で相手の画素だけ違うとき(上下左右の見つけた順は上下を反転すると変わる)は、被覆率 t の小さい方。
                        if (res < bestRes || (res == bestRes && (sl < bestS || (sl == bestS && (ul < bestU || (ul == bestU && t < bestT)))))) {
                            bestRes = res;
                            bestT = t;
                            bestS = sl;
                            bestU = ul;
                        }
                    }
                }
                return bestS != int.MaxValue;
            }

            // 塗らない領域 label に入った、どの領域とも決まらなかった小さな塊の画素 p(<see cref="RegionMap.MixThin"/>)が、上下左右の隣の塗る画素の色と label の色の混ざりなら、
            // 塗る側の割合 share を返す。1〜2 画素の輪郭線の縁がこれに当たる: 線が細くて芯が無いので、縁の画素は地の側に入り、線の色が縁に残る。
            // 残差の小さい組を採り、同じなら割合の小さい方(見る向きの順に依らない)。
            // 混ざりと言えなくても、塗る隣との差が地との差の半分に満たないなら、塗る側の物の一部として全部塗る(線の芯や、縮小のときのシャープ処理で
            // 周りより濃くなった縁。線分の外側に出るので、混ざりにはならない)。
            private bool TryRimShare(int x, int y, Color32 p, int label, out float share) {
                share = 0f;
                if (label <= 0) {
                    return false;
                }
                RegionInfo ground = _regions.Regions[label];
                float bestRes = float.MaxValue;
                bool near = false;
                float toGround = Mathf.Max(Mathf.Abs(p.r - ground.R), Mathf.Max(Mathf.Abs(p.g - ground.G), Mathf.Abs(p.b - ground.B)));
                for (int d = 0; d < 4; d++) {
                    int xx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), yy = y + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (xx < 0 || xx >= _w || yy < 0 || yy >= _h) {
                        continue;
                    }
                    int j = yy * _w + xx, side = _regions.Labels[j];
                    if (side <= 0 || !_selected[side] || IsTint(side)) {
                        continue;
                    }
                    Color32 s = _px[j];
                    if (RegionMap.OnMixtureSegment(p, s.r, s.g, s.b, ground.R, ground.G, ground.B, out float t, out float res)
                        && (res < bestRes || (res == bestRes && t < share))) {
                        bestRes = res;
                        share = t;
                    }
                    near |= Mathf.Max(Mathf.Abs(p.r - s.r), Mathf.Max(Mathf.Abs(p.g - s.g), Mathf.Abs(p.b - s.b))) < RegionMap.MajorityShare * toGround;
                }
                if (bestRes == float.MaxValue && near) {
                    share = 1f;
                }
                return share > 0f;
            }

            // 画素 at から、選んだ色 cs の画素 s までと、選んでいない色 cu の画素 u まで(同じ行か同じ列)の色が、順に cs へ・cu へ近づくか。戻りは MixtureResidualMax まで許す。
            // 布の色の揺れや細い柄は、近くの別の部品との混ざりに見えることがあるが、間の画素で色が戻る。
            private bool IsRamp(int at, int s, int u, Color32 cs, Color32 cu) {
                float dr = cs.r - cu.r, dg = cs.g - cu.g, db = cs.b - cu.b, length = Mathf.Sqrt(dr * dr + dg * dg + db * db);
                // 線分の上の位置(階調の単位。cu の側が 0)。
                float Along(int i) => ((_px[i].r - cu.r) * dr + (_px[i].g - cu.g) * dg + (_px[i].b - cu.b) * db) / length;
                bool Toward(int end, float sign) {
                    int step = Mathf.Abs(end - at) >= _w ? (end > at ? _w : -_w) : (end > at ? 1 : -1);
                    float farthest = Along(at) * sign;
                    for (int i = at + step; i != end; i += step) {
                        float here = Along(i) * sign;
                        if (here < farthest - RegionMap.MixtureResidualMax) {
                            return false;
                        }
                        farthest = Mathf.Max(farthest, here);
                    }
                    return true;
                }
                return Toward(s, 1f) && Toward(u, -1f);
            }

            /// <summary>
            /// 元の幅 w の画像の強さを、配列に溜めずに幅 dstW へ縮められるか(<see cref="ShrinkInto"/>・<see cref="ShrinkChanged"/>)。行の作業を
            /// スタックに置けない幅と、半透明の画素が多すぎる画像(<see cref="TranslucentReach"/>)では偽。
            /// </summary>
            public static bool CanShrink(int w, int dstW, TranslucentRows translucent) =>
                w <= MaxStackRow && dstW <= MaxStackRow && (translucent == null || translucent.Count <= TranslucentReach.MaxPixels);

            /// <summary>
            /// 強さを、元の解像度の配列に溜めずに、縮小先の控え into へ箱平均で縮める(<see cref="BoxDownsampleStrength"/> と同じ値)。つながらない
            /// 半透明を外す段(<see cref="DropDetachedTranslucent"/>)の分は、into.Reach から引く(先に <see cref="ReachOf"/> で求めておく)。
            /// </summary>
            public void ShrinkInto(ShrunkStrength into, ParallelOptions po) {
                int dstW = into.W;
                float* dst = into.Strength;
                ulong* levels = into.Levels;
                TranslucentReach reach = into.Reach;
                ForEachShrunkRow(dstW, into.H, po, (y, grid, row, level, sums, memo) => {
                    ulong* seen = levels + (long)y * dstW;
                    for (int x = 0; x < dstW; x++) {
                        sums[x] = 0.0;
                        seen[x] = 0UL;
                    }
                    grid.RowsOf(y, out int sy0, out int sy1);
                    for (int sy = sy0; sy <= sy1; sy++) {
                        Row(sy, 0, _w, row, level, memo);
                        reach?.Apply(sy, 0, _w, row, level, _limit);
                        grid.Add(row, sums, 0, dstW);
                        grid.Mark(level, seen);
                    }
                    grid.Average(sums, sy1 - sy0 + 1, dst + (long)y * dstW, 0, dstW);
                });
            }

            /// <summary>
            /// 離れてよい階調だけが違う前のコマの控え into(階調は before)を、いまの階調の強さに直す。強さが変わりうるのは、前といまの階調の間だけ離れた画素を
            /// 含む縮小先の画素だけなので、そこだけを最初から求め直す(<see cref="ShrunkStrength.Levels"/>)。値は <see cref="ShrinkInto"/> と同じ。
            /// </summary>
            public void ShrinkChanged(ShrunkStrength into, int before, ParallelOptions po) {
                int from = before < 0 ? 255 : before;
                if (from == _limit) {
                    return;
                }
                ulong crossed = ShrunkStrength.LevelsBetween(System.Math.Min(from, _limit) + 1, System.Math.Max(from, _limit));
                int dstW = into.W;
                float* dst = into.Strength;
                ulong* levels = into.Levels;
                TranslucentReach reach = into.Reach;
                ForEachShrunkRow(dstW, into.H, po, (y, grid, row, level, sums, memo) => {
                    ulong* seen = levels + (long)y * dstW;
                    grid.RowsOf(y, out int sy0, out int sy1);
                    for (int x = 0; x < dstW; x++) {
                        if ((seen[x] & crossed) == 0UL) {
                            continue;
                        }
                        int c0 = x;
                        for (; x < dstW && (seen[x] & crossed) != 0UL; x++) {
                            sums[x] = 0.0;
                        }
                        int x0 = grid.FirstColumn(c0), x1 = grid.LastColumn(x - 1) + 1;
                        for (int sy = sy0; sy <= sy1; sy++) {
                            Row(sy, x0, x1, row, null, memo);
                            reach?.Apply(sy, x0, x1, row, null, _limit);
                            grid.Add(row, sums, c0, x);
                        }
                        grid.Average(sums, sy1 - sy0 + 1, dst + (long)y * dstW, c0, x);
                    }
                });
            }

            /// <summary>つながらない半透明を外すための境(選んだ半透明の画素が無ければ null)。離れてよい階調には依らない。(keepX, keepY) はスポイト位置(無ければ負)。</summary>
            public TranslucentReach ReachOf(TranslucentRows translucent, int keepX, int keepY, ParallelOptions po) =>
                translucent != null ? TranslucentReach.Build(WithoutLimit(), translucent, _w, _h, keepX, keepY, po) : null;

            private delegate void ShrunkRow(int y, StrengthShrink grid, float* row, byte* level, double* sums, MaterialMap.SoftEdgeMemo memo);

            // 縮小先の行ごとに body を並列に呼ぶ。row・level は元の 1 行ぶん、sums は縮小先の 1 行ぶんの作業(中身は決まらない)。
            private void ForEachShrunkRow(int dstW, int dstH, ParallelOptions po, ShrunkRow body) {
                var grid = new StrengthShrink(_w, _h, dstW, dstH);
                RowLoop.For(0, dstH, po, NewMemo, (y, memo) => {
                    float* row = stackalloc float[_w];
                    byte* level = stackalloc byte[_w];
                    double* sums = stackalloc double[dstW];
                    body(y, grid, row, level, sums, memo);
                    return memo;
                }, _ => { });
            }
        }
    }
}
