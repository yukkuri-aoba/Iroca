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
        /// 除外マスクも読まない(<see cref="ApplyMaskContract"/> が掛ける)。
        /// 確定(<see cref="RunMaterialSelection"/>)は全部の行を強さの配列へ書き、操作中(<see cref="ShrinkInto"/>)は行を溜めずに縮小先へ
        /// 足し込む。式はここだけにあるので、2 つの道の強さは食い違わない。
        /// 指す先(地図・原本)の持ち主は呼び出し側で、使い終わるまで保つこと。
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
            // 強さが 0 より大きくなりうる升の印。升は高さ 1 << TileRowShift 行・幅 1 << _tileShift 列(横に 64 個まで)で、横の 1 並びを 1 つの値に持つ。
            // 印の無い升の画素は読まない。
            private const int TileRowShift = 4;
            private readonly ulong[] _live;
            private readonly int _tileShift;

            /// <summary>backgroundSkip = 余白の領域(null 可。選んでいれば塗り、選んでいなければ帯も載せない)。narrow = スポイト色から離れてよい階調(負 = 絞らない)。pairs = 帯の組の控え(null 可)。</summary>
            public MaterialStrengthRows(MaterialMap map, RegionMap regions, MaterialMap.SoftEdge edge, SoftEdgePairMemo pairs, Color32* px, int w, int h,
                bool[] selected, bool[] backgroundSkip, int narrow, Color32 sample) {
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
                _tileShift = 4;
                while ((w - 1) >> _tileShift >= 64) {
                    _tileShift++;
                }
                _live = LiveTiles();
            }

            // 印を立てるのは、塗る側の領域(選んだ領域・帯・色移りの升)の外接矩形を、混色の相手を探す距離(混色・細い領域の縁の長い方)だけ広げた所。
            // 塗らない領域の画素に強さが付くのは、選んだ領域がその距離の中にある混色(MixtureRow)と細い領域の縁(TryThinCoverage)だけ。
            private ulong[] LiveTiles() {
                ulong[] live = NoTiles();
                for (int r = 1; r < _kindOf.Length; r++) {
                    if ((_kindOf[r] & ~Kind.Thin) != Kind.None || _selected[r]) {
                        MarkTiles(live, r);
                    }
                }
                return live;
            }

            private ulong[] NoTiles() => new ulong[(_h + (1 << TileRowShift) - 1) >> TileRowShift];

            // 領域 r の外接矩形を、混色の相手を探す距離だけ広げた所に掛かる升へ印を付ける。
            private void MarkTiles(ulong[] tiles, int r) {
                int reach = System.Math.Max(RegionMap.MixtureWindowRadius, ThinEdgeReach);
                RegionInfo* info = _regions.Regions + r;
                if (info->MaxX < info->MinX) {
                    return;
                }
                ulong across = TilesBetween(System.Math.Max(0, info->MinX - reach), System.Math.Min(_w - 1, info->MaxX + reach));
                int t1 = System.Math.Min(_h - 1, info->MaxY + reach) >> TileRowShift;
                for (int t = System.Math.Max(0, info->MinY - reach) >> TileRowShift; t <= t1; t++) {
                    tiles[t] |= across;
                }
            }

            // 列 x0〜x1(両端を含む)に掛かる升の印。
            private ulong TilesBetween(int x0, int x1) => (ulong.MaxValue << (x0 >> _tileShift)) & (ulong.MaxValue >> (63 - (x1 >> _tileShift)));

            /// <summary>画素 (x, y) の升に、強さが 0 より大きくなりうる印があるか(無ければ <see cref="Row"/> は読まずに 0 とする)。</summary>
            public bool IsLive(int x, int y) => ((_live[y >> TileRowShift] >> (x >> _tileShift)) & 1UL) != 0UL;

            /// <summary>横に並ぶ升の数。</summary>
            public int TilesAcross => ((_w - 1) >> _tileShift) + 1;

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
            public MaterialMap.SoftEdgeMemo NewMemo() => _edge != null && _edge.Lists != null && _pairs == null ? new MaterialMap.SoftEdgeMemo() : null;

            /// <summary>
            /// 行 y の列 [x0, x1) の強さを row(列の番号で引く)へ書く。戻り値は、強さが 0 より大きい半透明の画素(α &lt; OpaqueAlphaMin)があるか。
            /// level(null 可)には、離れてよい階調しだいで強さが変わりうる画素に、その画素が離れている階調の段(<see cref="ShrunkStrength.LevelOf"/>)を、
            /// ほかの画素(階調に依らず 0)に <see cref="ShrunkStrength.NoLevel"/> を書く。
            /// </summary>
            public bool Row(int y, int x0, int x1, float* row, byte* level, MaterialMap.SoftEdgeMemo memo) {
                ulong live = _live[y >> TileRowShift];
                bool translucent = false;
                for (int x = x0, end; x < x1; x = end) {
                    // 印の同じ升が続く間を、まとめて扱う。
                    int tile = x >> _tileShift;
                    bool on = ((live >> tile) & 1UL) != 0UL;
                    do {
                        end = ++tile << _tileShift;
                    } while (end < x1 && ((live >> tile) & 1UL) != 0UL == on);
                    end = System.Math.Min(end, x1);
                    if (on) {
                        translucent |= LiveRow(y, x, end, row, level, memo);
                        continue;
                    }
                    new System.Span<float>(row + x, end - x).Clear();
                    if (level != null) {
                        new System.Span<byte>(level + x, end - x).Fill(ShrunkStrength.NoLevel);
                    }
                }
                return translucent;
            }

            /// <summary><see cref="Row"/> の、印のある升の分(升の印を見ずに、列 [x0, x1) の画素を全部読む)。</summary>
            public bool LiveRow(int y, int x0, int x1, float* row, byte* level, MaterialMap.SoftEdgeMemo memo) {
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
                    // 選んでいない領域の画素(境の帯・色移りを除く)のうち、どの面とも決まらない細い画素だけは、両側の面から割合を決める。
                    if ((kind & ~Kind.Thin) == Kind.None && (!TryThinShare(x, y, px[x], mix[x], kind == Kind.Thin, out rim) || rim <= 0f)) {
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
                    if (distance > _limit) {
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
                    if ((kind & Kind.Thin) != 0 && kind != Kind.Thin && mix[x] == RegionMap.MixInterior && TryThinCoverage(x, y, c, (kind & Kind.Band) != 0 ? RegionMap.MixtureWindowRadius : ThinEdgeReach, out float cover)) {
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
                    // 選んでいない細い線との混色は、線がどちらの面の物かから決める。
                    float edge = 0f;
                    bool line = (_kindOf[labels[i]] == Kind.Thin || _kindOf[partner[k]] == Kind.Thin) && TryEdgeShare(x, y, _px[i], out edge);
                    if (own == other && (!line || edge <= 0f)) {
                        continue;
                    }
                    int distance = DistanceFromSample(_px[i]);
                    if (level != null) {
                        level[x] = ShrunkStrength.LevelOf(distance);
                    }
                    if (distance > _limit) {
                        continue;
                    }
                    // 選んだ領域と色移りの升の間は、色の続きなので、升の式で決める(被覆率だと、両側より弱い点ができる)。
                    float cover = mix[i] / 255f;
                    row[x] = line ? edge : own && IsTint(partner[k]) ? TintShare(partner[k], _px[i]) : own ? cover : 1f - cover;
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
                        if (!IsRamp(y * w + x, candIndex[a], candIndex[b], cs, cu)) {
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

            // 選んでいない細い画素(どの面とも決まらない画素)の、塗る割合 share。ぼけた縁(TryThinCoverage)・塗る画素に接する縁(TryRimShare)・細い輪郭線(TryEdgeShare)の順に見る。
            // thin は、画素が芯の無い細い領域に入っているか。偽なら、どの領域とも決まらなかった小さな塊の画素だけが対象(線がたまたま 4 画素続いて領域になった所と、
            // ならなかった所で、答えが変わらないように、どちらも同じ輪郭線の式で決める)。
            private bool TryThinShare(int x, int y, Color32 p, byte mix, bool thin, out float share) {
                share = 0f;
                if (thin ? mix >= RegionMap.MixCoverageMin : mix != RegionMap.MixThin) {
                    return false;
                }
                if (thin ? mix == RegionMap.MixInterior && TryThinCoverage(x, y, p, ThinEdgeReach, out share) : TryRimShare(x, y, p, _regions.Labels[y * _w + x], out share)) {
                    return true;
                }
                return TryEdgeShare(x, y, p, out share);
            }

            // 画素 j が、塗る・塗らないの決まった面の画素か。1 = 塗る(芯のある選んだ領域の内側)、-1 = 塗らない(芯のある選んでいない領域の内側)、0 = どちらでもない(細い線・縁・
            // 小さな片)、2 = 伝わらない(領域の外・色移りの升)。塗る側にも芯を求める(選ばれた小さな片を面とみなすと、絵の具の筋の多い絵で、片の周りの筋へ塗りが広がる)。
            private int SideOf(int j) {
                int l = _regions.Labels[j];
                if (l <= 0 || IsTint(l)) {
                    return 2;
                }
                if (_regions.Mix[j] != RegionMap.MixInterior) {
                    return 0;
                }
                return !_regions.Regions[l].HasCore ? 0 : _selected[l] ? 1 : -1;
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

            // 色 c が、塗る面 s の輪郭線の色と言えるか: s と u の混ざりか、s の影(<see cref="MaterialMap.IsShade"/>)。別の色の線(黄色い布の赤い縁取りなど)は、塗る面の物ではない。
            private static bool IsLineOf(Color32 c, Color32 s, Color32 u) =>
                RegionMap.OnMixtureSegment(c, s.r, s.g, s.b, u.r, u.g, u.b, out _, out _)
                || (c.r + c.g + c.b < s.r + s.g + s.b && MaterialMap.IsShade(s.r - c.r, s.g - c.g, s.b - c.b));

            // 塗る面 s と塗らない面 u の間にある細い画素 q(色 c)を、どれだけ塗るか。選んだ領域に入った画素は全部、塗る画素に接する縁(TryRimShare)はその割合、
            // s の輪郭線の色なら s と u を結ぶ線の上の位置。どれでもなければ(別の色の線)偽。
            private bool TryLineShare(int q, Color32 c, Color32 s, Color32 u, out float share) {
                int label = _regions.Labels[q];
                byte mix = _regions.Mix[q];
                share = 1f;
                if (mix < RegionMap.MixCoverageMin && label > 0 && _selected[label]) {
                    return true;
                }
                if (mix == RegionMap.MixThin && TryRimShare(q % _w, q / _w, c, label, out share)) {
                    return true;
                }
                if (!IsLineOf(c, s, u)) {
                    return false;
                }
                RegionMap.OnMixtureSegment(c, s.r, s.g, s.b, u.r, u.g, u.b, out share, out _);
                return true;
            }

            // どの面とも決まらない細い画素 (x, y)(4 画素未満の小さな塊・芯の無い選んでいない領域・それらとの混色)の、塗る割合 share。1〜2 画素の輪郭線と、その縁がこれに当たる。
            // 上下左右へ、同じように決まらない画素を飛び越えて、塗る面 S と塗らない面 U を探し、S から手前の画素 q までのどれかと U の混ざりとみて、その割合に q を塗る割合(TryLineShare)を
            // 掛ける。混ざりと言えなくても、S の輪郭線の色(IsLineOf)なら、q と U を結ぶ線の上の位置(外は端に丸める)で決める。
            // 線からの残りがいちばん小さい組を採り、同じなら割合の小さい方(見る向きの順に依らない)。S か U が無い・どの組も言えないなら偽。
            private bool TryEdgeShare(int x, int y, Color32 p, out float share) {
                int at = y * _w + x;
                int* side = stackalloc int[4];      // 見つけた画素。無ければ -1
                int* steps = stackalloc int[4];     // 見つけた画素までの距離。塗らない面なら負
                int painted = 0, kept = 0;
                for (int d = 0; d < 4; d++) {
                    int dx = d == 0 ? 1 : d == 1 ? -1 : 0, dy = d == 2 ? 1 : d == 3 ? -1 : 0;
                    side[d] = -1;
                    for (int k = 1; k <= ThinEdgeReach; k++) {
                        int xx = x + dx * k, yy = y + dy * k;
                        if (xx < 0 || xx >= _w || yy < 0 || yy >= _h) {
                            break;
                        }
                        int j = yy * _w + xx, which = SideOf(j);
                        if (which == 0) {
                            continue;
                        }
                        if (which != 2) {
                            side[d] = j;
                            steps[d] = which * k;
                            painted += which > 0 ? 1 : 0;
                            kept += which < 0 ? 1 : 0;
                        }
                        break;
                    }
                }
                share = 0f;
                if (painted == 0 || kept == 0) {
                    return false;
                }
                float bestRes = float.MaxValue;
                for (int a = 0; a < 4; a++) {
                    if (side[a] < 0 || steps[a] < 0) {
                        continue;
                    }
                    Color32 s = _px[side[a]];
                    int step = a == 0 ? 1 : a == 1 ? -1 : a == 2 ? _w : -_w;
                    for (int b = 0; b < 4; b++) {
                        // 遠くの相手は、画素をはさんで向かい合う組だけ(TryThinCoverage と同じ。線の先が塗る面に突き当たる所では、線を塗らない)。
                        if (side[b] < 0 || steps[b] > 0 || ((a ^ 1) != b && Mathf.Max(steps[a], -steps[b]) > RegionMap.MixtureWindowRadius)) {
                            continue;
                        }
                        Color32 u = _px[side[b]];
                        for (int q = side[a]; q != at; q -= step) {
                            Color32 c = _px[q];
                            float own = 1f;
                            if (q != side[a] && !TryLineShare(q, c, s, u, out own)) {
                                continue;
                            }
                            RegionMap.OnMixtureSegment(p, c.r, c.g, c.b, u.r, u.g, u.b, out float t, out float res);
                            if (res == float.MaxValue || (res > RegionMap.MixtureResidualMax && !IsLineOf(p, s, u))) {
                                continue;
                            }
                            // 離れた線との混ざりは、間の色が線から順に離れていくときだけ(線の外側の白い筋をはさんだ先の画素は、線の縁ではない)。
                            if (res <= RegionMap.MixtureResidualMax && !IsRamp(at, q, side[b], c, u)) {
                                continue;
                            }
                            t *= own;
                            if (res < bestRes || (res == bestRes && t < share)) {
                                bestRes = res;
                                share = t;
                            }
                        }
                    }
                }
                return bestRes != float.MaxValue;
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
                into.Clear();
                ShrinkWhere(into, 0UL, _live, po);
            }

            /// <summary>
            /// 離れてよい階調だけが違う前のコマの控え into(階調は before)を、いまの階調の強さに直す。強さが変わりうるのは、前といまの階調の間だけ離れた画素を
            /// 含む縮小先の画素だけなので、そこだけを最初から求め直す(<see cref="ShrunkStrength.Levels"/>)。値は <see cref="ShrinkInto"/> と同じ。
            /// </summary>
            public void ShrinkChanged(ShrunkStrength into, int before, ParallelOptions po) {
                ulong crossed = LevelsMovedFrom(before);
                if (crossed != 0UL) {
                    ShrinkWhere(into, crossed, null, po);
                }
            }

            /// <summary>
            /// 選んだ領域・境の帯・離れてよい階調のほかは同じ材料で作った前のコマの控え from から、いまの強さの控え into を作る(from は書き換えない)。selected・edge・
            /// before は前のコマの選んだ領域・帯・階調、into.Reach はいまの境。強さが変わりうる升と階調の所だけを最初から求め直す。値は <see cref="ShrinkInto"/> と同じ。
            /// </summary>
            public void ShrinkMoved(ShrunkStrength into, ShrunkStrength from, bool[] selected, MaterialMap.SoftEdge edge, int before, ParallelOptions po) {
                ulong[] tiles = TilesMovedFrom(selected, edge);
                TranslucentReach.VisitDifferences(from.Reach, into.Reach, _h, (x, y) => tiles[y >> TileRowShift] |= 1UL << (x >> _tileShift));
                into.CopyFrom(from);
                ShrinkWhere(into, LevelsMovedFrom(before), tiles, po);
            }

            // 前のコマの階調 before といまの階調の間に掛かる段の印(同じなら 0)。
            private ulong LevelsMovedFrom(int before) {
                int from = before < 0 ? 255 : before;
                return from == _limit ? 0UL : ShrunkStrength.LevelsBetween(System.Math.Min(from, _limit) + 1, System.Math.Max(from, _limit));
            }

            /// <summary>
            /// 前のコマの選んだ領域 selected・帯 edge から、画素の強さの式が変わる領域に掛かる升の印(1 つの値が、升の横の 1 並び)。強さは、画素の領域と、
            /// 混色の相手を探す距離の中の領域だけで決まるので、印の無い升の強さは前のコマのまま。
            /// </summary>
            public ulong[] TilesMovedFrom(bool[] selected, MaterialMap.SoftEdge edge) {
                ulong[] tiles = NoTiles();
                bool[] same = _edge != null ? SoftEdgePairMemo.SameStrength(edge, _edge) : null;
                for (int r = 1; r < _kindOf.Length; r++) {
                    bool listed = _edge != null && _edge.Listed[r];
                    if (selected[r] != _selected[r] || (edge != null && edge.Listed[r]) != listed || (listed && !same[r]) || !SameTint(r, edge)) {
                        MarkTiles(tiles, r);
                    }
                }
                return tiles;
            }

            // 色移りの升の扱い(升か・選んだ側の色)が、帯 edge と同じか。
            private bool SameTint(int region, MaterialMap.SoftEdge edge) {
                bool now = IsTint(region);
                if ((edge != null && edge.TintOn != null && edge.TintOn[region]) != now) {
                    return false;
                }
                return !now || (_edge.TintR[region] == edge.TintR[region] && _edge.TintG[region] == edge.TintG[region] && _edge.TintB[region] == edge.TintB[region]);
            }

            // 縮小先の画素のうち、段の印が crossed に掛かるもの・升の印 tiles(null = 無し)に掛かるものを、最初から求め直す。段の印は、升の印があるときだけ
            // 書き直す(離れてよい階調だけが違うなら変わらない)。
            private void ShrinkWhere(ShrunkStrength into, ulong crossed, ulong[] tiles, ParallelOptions po) {
                int dstW = into.W;
                float* dst = into.Strength;
                ulong* levels = into.Levels;
                TranslucentReach reach = into.Reach;
                ForEachShrunkRow(dstW, into.H, po, (y, grid, row, level, sums, memo) => {
                    ulong* seen = levels + (long)y * dstW;
                    grid.RowsOf(y, out int sy0, out int sy1);
                    ulong marked = 0UL;
                    for (int t = sy0 >> TileRowShift; tiles != null && t <= sy1 >> TileRowShift; t++) {
                        marked |= tiles[t];
                    }
                    if (tiles == null) {
                        level = null;
                    }
                    bool Moved(int x) => (seen[x] & crossed) != 0UL || (marked != 0UL && (marked & TilesBetween(grid.FirstColumn(x), grid.LastColumn(x))) != 0UL);
                    for (int x = 0; x < dstW; x++) {
                        if (!Moved(x)) {
                            continue;
                        }
                        int c0 = x;
                        for (; x < dstW && Moved(x); x++) {
                            sums[x] = 0.0;
                            if (level != null) {
                                seen[x] = 0UL;
                            }
                        }
                        int x0 = grid.FirstColumn(c0), x1 = grid.LastColumn(x - 1) + 1;
                        for (int sy = sy0; sy <= sy1; sy++) {
                            Row(sy, x0, x1, row, level, memo);
                            reach?.Apply(sy, x0, x1, row, level, _limit);
                            grid.Add(row, sums, c0, x);
                            if (level != null) {
                                grid.Mark(level, seen, c0, x);
                            }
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
