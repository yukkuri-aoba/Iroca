// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // 縁の画素が、混ざり合う 2 つの色の相手を探す距離。ぼかして描いた境は数画素の幅があり、途中の画素は 1〜2 画素幅の細い領域になる。
        // ゆるやかな階調(色移りの升が受け持つ)では、遠くの色との混ざりと見誤るので、細かい縁と同じ RegionMap.MixtureWindowRadius まで。
        private const int ThinEdgeReach = 8;

        /// <summary>
        /// 新しい選択の、画素ごとの強さ(領域の決定の後の段)。1 行ずつ、ほかの行の強さを見ずに求められるところまでを受け持つ:
        /// 選んだ領域・色移りの升 → 2 つの領域の混色 → 細い領域の縁。行をまたぐ段(除外の壁・つながらない半透明)は持たない。
        /// 除外マスクも読まない(<see cref="ApplyMaskContract"/> が掛ける)。
        /// 確定(<see cref="RunMaterialSelection"/>)は全部の行を強さの配列へ書き、操作中(<see cref="ShrinkInto"/>)は行を溜めずに縮小先へ
        /// 足し込む。式はここだけにあるので、2 つの道の強さは食い違わない。
        /// 指す先(地図・原本)の持ち主は呼び出し側で、使い終わるまで保つこと。
        /// </summary>
        internal sealed class MaterialStrengthRows {
            /// <summary>領域ごとの扱い。Selected・Tint は強さの式で、どちらか 1 つ。Thin は細い領域(混色の画素なら被覆率にする)の印(階調の途中の升にも付く)。None = いつも強さ 0(画素を読まない)。</summary>
            [System.Flags]
            private enum Kind : byte { None = 0, Selected = 1, Tint = 2, Thin = 4 }

            // 行の作業をスタックに置く幅の上限(Unity のテクスチャの辺の上限)。
            private const int MaxStackRow = 16384;
            private readonly RegionMap _regions;
            private readonly MaterialMap.RegionPaint _paint;
            private readonly BareGround _ground;        // 塗らずに残す島の外の背景(無ければ null)
            private readonly Color32* _px;
            private readonly int _w, _h;
            private readonly bool[] _selected;
            private readonly bool[] _painted;           // 塗る領域(MostlyPainted。_ground が無ければ null)
            private readonly bool[] _left;              // そのうち、島の外の画素を塗らずに残す物(BareGround.LeftRegions。無ければ null)
            private readonly Kind[] _kindOf;
            // 強さが 0 より大きくなりうる升の印。升は高さ 1 << TileRowShift 行・幅 1 << _tileShift 列(横に 64 個まで)で、横の 1 並びを 1 つの値に持つ。
            // 印の無い升の画素は読まない。
            private const int TileRowShift = 4;
            private readonly ulong[] _live;
            private readonly int _tileShift;

            /// <summary>backgroundSkip = 余白の領域(null 可。選んでいれば塗り、選んでいなければ升も載せない)。paint = 領域ごとの印(null 可)。</summary>
            public MaterialStrengthRows(RegionMap regions, MaterialMap.RegionPaint paint, Color32* px, int w, int h, bool[] selected, bool[] backgroundSkip) {
                _regions = regions;
                _paint = paint;
                _ground = paint?.Ground;
                _px = px;
                _w = w;
                _h = h;
                _selected = selected;
                _kindOf = new Kind[regions.RegionCount + 1];
                if (_ground != null) {
                    _painted = MostlyPainted(selected, paint);
                    _left = _ground.LeftRegions(regions, _painted);
                }
                RegionInfo* table = regions.Regions;
                for (int r = 0; r < _kindOf.Length; r++) {
                    bool tint = IsTint(r);
                    Kind kind = backgroundSkip != null && backgroundSkip[r] ? selected[r] ? Kind.Selected : Kind.None
                        : tint ? Kind.Tint
                        : selected[r] ? Kind.Selected : Kind.None;
                    _kindOf[r] = r > 0 && !table[r].HasCore && (!tint || paint.Tint.CellOf(r).IsBlend) ? kind | Kind.Thin : kind;
                }
                _tileShift = 4;
                while ((w - 1) >> _tileShift >= 64) {
                    _tileShift++;
                }
                _live = LiveTiles();
            }

            // 印を立てるのは、塗る側の領域(選んだ領域・色移りの升)の外接矩形を、混色の相手を探す距離(混色・細い領域の縁の長い方)だけ広げた所。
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
                int reach = System.Math.Max(System.Math.Max(RegionMap.MixtureWindowRadius, ThinEdgeReach), _ground?.EdgeReach ?? 0);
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

            public bool IsTranslucent(int x, int y) => _px[(long)y * _w + x].a < OpaqueAlphaMin;

            /// <summary>画素 (x, y) が完全に透明か。つながらない半透明を外す段は、透明な画素を伝うが、外さない(見えないので害が無い。α を透明度に使わないテクスチャでは絵がある)。</summary>
            public bool IsClear(int x, int y) => _px[(long)y * _w + x].a == 0;

            private bool IsTint(int region) => _paint != null && _paint.IsTint(region);

            /// <summary>
            /// 行 y の列 [x0, x1) の強さを row(列の番号で引く)へ書く。戻り値は、強さが 0 より大きい半透明の画素(α &lt; OpaqueAlphaMin)があるか。
            /// rules(null 可。列の番号で引く)へは、強さを決めた式(<see cref="MaterialTrace.PixelRule"/>)を書く。追跡だけが渡す。
            /// </summary>
            public bool Row(int y, int x0, int x1, float* row, byte* rules = null) {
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
                        translucent |= LiveRow(y, x, end, row, rules);
                        continue;
                    }
                    new System.Span<float>(row + x, end - x).Clear();
                    if (rules != null) {
                        new System.Span<byte>(rules + x, end - x).Clear();
                    }
                }
                return translucent;
            }

            /// <summary><see cref="Row"/> の、印のある升の分(升の印を見ずに、列 [x0, x1) の画素を全部読む)。</summary>
            public bool LiveRow(int y, int x0, int x1, float* row, byte* rules = null) {
                long rowOff = (long)y * _w;
                int* labels = _regions.Labels + rowOff;
                byte* mix = _regions.Mix + rowOff;
                Color32* px = _px + rowOff;
                int lastLabel = -1;
                Kind kind = Kind.None;
                bool translucent = false;
                float cover = 0f;
                for (int x = x0; x < x1; x++) {
                    int label = labels[x];
                    if (label != lastLabel) {
                        lastLabel = label;
                        kind = _kindOf[label];
                    }
                    float rim = 0f;
                    var rule = MaterialPixelRule.None;
                    // 選んでいない領域の画素(色移りの升を除く)のうち、どの面とも決まらない細い画素だけは、両側の面から割合を決める。
                    if ((kind & ~Kind.Thin) == Kind.None && (!TryThinShare(x, y, px[x], mix[x], kind == Kind.Thin, out rim, out rule) || rim <= 0f)) {
                        row[x] = 0f;
                        if (rules != null) {
                            rules[x] = (byte)rule;
                        }
                        continue;
                    }
                    Color32 c = px[x];
                    float s = (kind & Kind.Selected) != 0 ? 1f : (kind & Kind.Tint) != 0 ? TintShare(label, c) : rim;
                    bool thin = (kind & Kind.Thin) != 0 && kind != Kind.Thin && mix[x] == RegionMap.MixInterior && TryThinCoverage(x, y, c, (kind & Kind.Tint) != 0, out cover);
                    if (thin) {
                        s = cover;
                    }
                    row[x] = s;
                    translucent |= s > 0f && IsFaint(c);
                    if (rules != null) {
                        rules[x] = Noted(thin ? MaterialPixelRule.ThinCoverage : (kind & Kind.Selected) != 0 ? MaterialPixelRule.Region : (kind & Kind.Tint) != 0 ? MaterialPixelRule.TintCell : rule, s);
                    }
                }
                translucent |= MixtureRow(y, x0, x1, row, rules);
                if (_ground != null) {
                    LeaveGround(y, x0, x1, row, rules);
                }
                return translucent;
            }

            // 行 y の列 [x0, x1) のうち、島の外の背景と、塗らない島のまわりに描いてある面と縁(BareGround.LeftRegions・Follow)と、そばに塗る物の無い縁・細い線・点(EdgeBits)を、塗らない所にする。
            private void LeaveGround(int y, int x0, int x1, float* row, byte* rules) {
                ulong* bits = _ground.Bits, edges = _ground.EdgeBits;
                long rowOff = (long)y * _w;
                for (int x = x0, end; x < x1; x = end) {
                    long i = rowOff + x;
                    end = System.Math.Min(x1, x + 64 - (int)(i & 63));
                    ulong word = bits[i >> 6] >> (int)(i & 63), edge = edges[i >> 6] >> (int)(i & 63);
                    for (int k = x; (word | edge) != 0UL && k < end; k++, word >>= 1, edge >>= 1) {
                        if ((word & 1UL) != 0UL || ((edge & 1UL) != 0UL && row[k] > 0f && !IsBesidePainted(k, y))) {
                            Leave(k, row, rules);
                        }
                    }
                }
                for (int x = x0; _left != null && x < x1; x++) {
                    if (row[x] > 0f && IsLeft((int)(rowOff + x))) {
                        Leave(x, row, rules);
                    }
                }
                foreach (BareGround.Follower near in _ground.Follow(y)) {
                    if (near.X1 < x0 || near.X0 >= x1 || _painted[near.Label]) {
                        continue;
                    }
                    for (int k = System.Math.Max(x0, near.X0), last = System.Math.Min(x1 - 1, near.X1); k <= last; k++) {
                        Leave(k, row, rules);
                    }
                }
            }

            // 領域ごとの、塗るかの印。割合で塗る升(色移りの升)は、平均の色の割合が半分以上のときだけ塗る(塗らない面の、ツヤの裾などは、ほとんど塗らない升になる)。
            private bool[] MostlyPainted(bool[] selected, MaterialMap.RegionPaint paint) {
                var painted = new bool[_regions.RegionCount + 1];
                for (int r = 1; r < painted.Length; r++) {
                    ref RegionInfo info = ref _regions.Regions[r];
                    painted[r] = paint != null && paint.IsTint(r)
                        ? paint.Tint.CellOf(r).ShareOf(new Color32((byte)info.R, (byte)info.G, (byte)info.B, 255)) >= RegionMap.MajorityShare : selected[r];
                }
                return painted;
            }

            // 画素 i が、塗る領域の、塗らずに残す島の外か。
            private bool IsLeft(int i) => _left != null && _left[_regions.Labels[i]] && !_ground.IsCloth(i);

            // 面ではない画素 (x, y) が、島の中まで続く塗る線の一部か、上下左右の、縁の幅(BareGround.EdgeReach)の中に、塗る面か塗る線があるか。
            // 背景の色からなだらかに続く画素は、自分が淡い面の一部のことがあるので、背景に接する側の反対側が、塗らない所か、また背景のときだけ、無いとみる(塗らない物の縁のぼけか、背景に描いてある細い線)。
            private bool IsBesidePainted(int x, int y) {
                int at = y * _w + x, own = _regions.Labels[at];
                bool soft = _ground.PixelsIn[own] > 0;
                if (!soft && _ground.InIslands[own] && _painted[own]) {
                    return true;
                }
                for (int side = 0; side < 4; side++) {
                    Sight near = See(at, x, y, side);
                    if (!soft && near == Sight.Painted) {
                        return true;
                    }
                    if (soft && near == Sight.Ground && See(at, x, y, side ^ 1) is Sight.Ground or Sight.Unpainted) {
                        return false;
                    }
                }
                return soft;
            }

            private enum Sight { Nothing, Ground, Painted, Unpainted }

            // 画素 at = (x, y) から、向き side へ縁の幅だけ見て、最初に当たる物。塗る領域の縁の画素は、面か、島の中まで続く線に当たるまで先を見る。
            private Sight See(int at, int x, int y, int side) {
                int step = (int)RegionMap.StepTo(side, _w);
                for (int t = System.Math.Min(_ground.EdgeReach, RegionMap.RoomAt(x, y, _w, _h, side)); t > 0; t--) {
                    at += step;
                    int label = _regions.Labels[at];
                    if (label <= 0) {
                        break;
                    }
                    if (_ground.Has(at)) {
                        return Sight.Ground;
                    }
                    if (!_painted[label] || IsLeft(at)) {
                        return Sight.Unpainted;
                    }
                    if (_ground.IsCloth(at) || _ground.IsFace(_regions, at) || (_ground.InIslands[label] && _ground.PixelsIn[label] == 0)) {
                        return Sight.Painted;
                    }
                }
                return Sight.Nothing;
            }

            private static void Leave(int x, float* row, byte* rules) {
                if (row[x] > 0f) {
                    row[x] = 0f;
                    if (rules != null) {
                        rules[x] = (byte)MaterialPixelRule.OutsideCloth;
                    }
                }
            }

            private static byte Noted(MaterialPixelRule rule, float strength) => (byte)((byte)rule | (strength > 0f ? MaterialTrace.PixelRuleOn : 0));

            // 色移りの升 label の、画素の色 c の塗る割合。
            private float TintShare(int label, Color32 c) => _paint.Tint.CellOf(label).ShareOf(c);

            // 行 y の列 [x0, x1) にある、2 つの領域の混色の画素: 片方だけが選ばれていれば、その側の被覆率。戻り値は Row と同じ。
            private bool MixtureRow(int y, int x0, int x1, float* row, byte* rules) {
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
                        // 升の領域の混色の画素: 升の式(TintShare)で塗る。相手が選んだ領域か別の升ならそのまま、
                        // 相手が選んでいない別の部品なら、相手の色みを F の混ざりと数えないよう、自分の側の被覆率を掛ける。
                        int pr = partner[k];
                        if (!_selected[pr] && !IsTint(pr)) {
                            row[x] *= (float)(mix[i] / 255f);
                            if (rules != null) {
                                rules[x] = Noted(MaterialPixelRule.TintMixture, row[x]);
                            }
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
                    // 選んだ領域と色移りの升の間は、色の続きなので、升の式で決める(被覆率だと、両側より弱い点ができる)。
                    float cover = (float)(mix[i] / 255f);
                    row[x] = line ? edge : own && IsTint(partner[k]) ? TintShare(partner[k], _px[i]) : own ? cover : 1f - cover;
                    if (rules != null) {
                        rules[x] = Noted(line ? MaterialPixelRule.EdgeShare : own && IsTint(partner[k]) ? MaterialPixelRule.TintBeside : MaterialPixelRule.Mixture, row[x]);
                    }
                    translucent |= row[x] > 0f && IsFaint(_px[i]);
                }
                return translucent;
            }

            /// <summary>
            /// 細い領域(<see cref="RegionInfo.HasCore"/> が偽。1 画素幅の縁の列など)の画素 p が、選ばれた領域の色 S と選ばれていない領域の色 U の混色なら、
            /// 強さにする S の被覆率 t を返す。上下左右それぞれに、細い領域・小さな塊の画素を飛び越えて(<see cref="ThinEdgeReach"/> 画素まで)
            /// 最初に見つかる芯のある領域の画素を相手の候補とし、色が線分 S-U に乗る(残差 <see cref="RegionMap.MixtureResidualMax"/> 以下・両端の差
            /// <see cref="RegionMap.MixtureEndsMin"/> 以上)組のうち残差の小さいものを採る。混色と言えなければ偽(領域の選択のまま)。
            /// 領域の地図は 4 画素未満の小さな塊の混色(<see cref="RegionMap.Mix"/>)しか見ないので、長い縁の列が 1 つの領域になると、混色が選択に出なかった。
            /// 組・端の決め方は向きに依らない(同じ残差なら領域の番号で決める)。
            /// 色移りの升の領域の画素には使わない: 升の画素は、選んだ色 F の混ざりの割合 b(升の式)で強さが決まっていて、線分 S-U の被覆率で上書きすると、
            /// 白に近い画素(被覆率 0)が塗られず元の色のまま残る。階調の途中の升(<see cref="MaterialMap.TintCell.IsBlend"/>)だけは別で、急なぼけの途中(ramp が真)なら、両側の面から決める方が
            /// 正確なので、この式を優先する。ただし、相手の面も升なら、割合が 1・0 ではないので使わない。
            /// </summary>
            private bool TryThinCoverage(int x, int y, Color32 p, bool ramp, out float bestT) {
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
                    for (int k = 1; k <= ThinEdgeReach; k++) {
                        xx += dx;
                        yy += dy;
                        if (xx < 0 || xx >= w || yy < 0 || yy >= h) {
                            break;
                        }
                        int j = yy * w + xx;
                        int lj = labels[j];
                        if (lj > 0 && table[lj].HasCore && mix[j] == RegionMap.MixInterior) {
                            if (ramp && IsTint(lj)) {
                                bestT = 0f;
                                return false;
                            }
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
                        if (!RegionMap.OnMixtureSegment(p, cs, cu, out float t, out float res)) {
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
            // rule には、割合を決めた式(偽なら None)が入る。
            private bool TryThinShare(int x, int y, Color32 p, byte mix, bool thin, out float share, out MaterialPixelRule rule) {
                share = 0f;
                rule = MaterialPixelRule.None;
                if (thin ? mix >= RegionMap.MixCoverageMin : mix != RegionMap.MixThin) {
                    return false;
                }
                if (thin ? mix == RegionMap.MixInterior && TryThinCoverage(x, y, p, false, out share) : TryRimShare(x, y, p, _regions.Labels[y * _w + x], out share)) {
                    rule = thin ? MaterialPixelRule.ThinCoverage : MaterialPixelRule.RimShare;
                    return true;
                }
                if (!TryEdgeShare(x, y, p, out share)) {
                    return false;
                }
                rule = MaterialPixelRule.EdgeShare;
                return true;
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
                float toGround = Mathf.Max(Mathf.Abs((float)(p.r - ground.R)), Mathf.Max(Mathf.Abs((float)(p.g - ground.G)), Mathf.Abs((float)(p.b - ground.B))));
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
                    near |= Mathf.Max(Mathf.Abs(p.r - s.r), Mathf.Max(Mathf.Abs(p.g - s.g), Mathf.Abs(p.b - s.b))) < (float)(RegionMap.MajorityShare * toGround);
                }
                if (bestRes == float.MaxValue && near) {
                    share = 1f;
                }
                return share > 0f;
            }

            // 色 c が、塗る面 s の輪郭線の色と言えるか: s と u の混ざりか、s の影(<see cref="MaterialMap.IsShade"/>。u の方に近い色なら u の物とみる)。別の色の線(黄色い布の赤い縁取りなど)は、塗る面の物ではない。
            private static bool IsLineOf(Color32 c, Color32 s, Color32 u) =>
                RegionMap.OnMixtureSegment(c, s, u, out _, out _)
                || (c.r + c.g + c.b < s.r + s.g + s.b && MaterialMap.IsShade(s.r - c.r, s.g - c.g, s.b - c.b) && SquaredDistance(c, s) <= SquaredDistance(c, u));

            private static int SquaredDistance(Color32 a, Color32 b) {
                int r = a.r - b.r, g = a.g - b.g, bl = a.b - b.b;
                return r * r + g * g + bl * bl;
            }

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
                RegionMap.OnMixtureSegment(c, s, u, out share, out _);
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
                    // 塗る面へ向かう向きと直角の両側が、もっと近い塗らない面なら、塗らない面の中の線(布のひだなど)の先が塗る面に突き当たっているだけ。
                    int one = a < 2 ? 2 : 0, two = one + 1;
                    if (side[one] >= 0 && side[two] >= 0 && steps[one] < 0 && steps[two] < 0 && Mathf.Max(-steps[one], -steps[two]) < steps[a]) {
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
                            RegionMap.OnMixtureSegment(p, c, u, out float t, out float res);
                            if (res == float.MaxValue || (res > RegionMap.MixtureResidualMax && !IsLineOf(p, s, u))) {
                                continue;
                            }
                            // 離れた線との混ざりは、間の色が線から順に離れていくときだけ(線の外側の白い筋をはさんだ先の画素は、線の縁ではない)。
                            if (res <= RegionMap.MixtureResidualMax && !IsRamp(at, q, side[b], c, u)) {
                                continue;
                            }
                            t = (float)(t * own);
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
                float dr = cs.r - cu.r, dg = cs.g - cu.g, db = cs.b - cu.b, length = Mathf.Sqrt((float)((float)((float)(dr * dr) + (float)(dg * dg)) + (float)(db * db)));
                // 線分の上の位置(階調の単位。cu の側が 0)。
                float Along(int i) => (float)((float)((float)((float)((_px[i].r - cu.r) * dr) + (float)((_px[i].g - cu.g) * dg)) + (float)((_px[i].b - cu.b) * db)) / length);
                bool Toward(int end, float sign) {
                    int step = Mathf.Abs(end - at) >= _w ? (end > at ? _w : -_w) : (end > at ? 1 : -1);
                    float farthest = (float)(Along(at) * sign);
                    for (int i = at + step; i != end; i += step) {
                        float here = (float)(Along(i) * sign);
                        if (here < (float)(farthest - RegionMap.MixtureResidualMax)) {
                            return false;
                        }
                        farthest = Mathf.Max(farthest, here);
                    }
                    return true;
                }
                return Toward(s, 1f) && Toward(u, -1f);
            }

            /// <summary>
            /// 元の幅 w の画像の強さを、配列に溜めずに幅 dstW へ縮められるか(<see cref="ShrinkInto"/>・<see cref="ShrinkMoved"/>)。行の作業を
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
                ShrinkWhere(into, _live, po);
            }

            /// <summary>
            /// 選んだ領域・色移りの升のほかは同じ材料で作った前のコマの控え from から、いまの強さの控え into を作る(from は書き換えない)。selected・paint は
            /// 前のコマの選んだ領域・領域ごとの印、into.Reach はいまの境。強さが変わりうる升の所だけを最初から求め直す。値は <see cref="ShrinkInto"/> と同じ。
            /// </summary>
            public void ShrinkMoved(ShrunkStrength into, ShrunkStrength from, bool[] selected, MaterialMap.RegionPaint paint, ParallelOptions po) {
                ulong[] tiles = TilesMovedFrom(selected, paint);
                TranslucentReach.VisitDifferences(from.Reach, into.Reach, _h, (x, y) => tiles[y >> TileRowShift] |= 1UL << (x >> _tileShift));
                into.CopyFrom(from);
                ShrinkWhere(into, tiles, po);
            }

            /// <summary>
            /// 前のコマの選んだ領域 selected・領域ごとの印 paint から、画素の強さの式が変わる領域に掛かる升の印(1 つの値が、升の横の 1 並び)。強さは、画素の領域と、
            /// 混色の相手を探す距離の中の領域だけで決まるので、印の無い升の強さは前のコマのまま。島の外の背景を残すゾーンでは、島の外の画素が、離れた島の領域に合わせて
            /// 塗る・残すを決めるので、合わせる先の変わった画素にも印を付ける。
            /// </summary>
            public ulong[] TilesMovedFrom(bool[] selected, MaterialMap.RegionPaint paint) {
                ulong[] tiles = NoTiles();
                for (int r = 1; r < _kindOf.Length; r++) {
                    if (selected[r] != _selected[r] || !MaterialMap.RegionPaint.SameTint(paint, _paint, r)) {
                        MarkTiles(tiles, r);
                    }
                }
                if (_ground == null) {
                    return tiles;
                }
                bool[] painted = MostlyPainted(selected, paint), left = _ground.LeftRegions(_regions, painted);
                bool same = true;
                for (int r = 1; r < painted.Length; r++) {
                    same &= painted[r] == _painted[r];
                    if ((left != null && left[r]) != (_left != null && _left[r])) {
                        MarkTiles(tiles, r);
                    }
                }
                for (int y = 0; y < _h && !same; y++) {
                    foreach (BareGround.Follower near in _ground.Follow(y)) {
                        if (painted[near.Label] != _painted[near.Label]) {
                            tiles[y >> TileRowShift] |= TilesBetween(near.X0, near.X1);
                        }
                    }
                }
                return tiles;
            }

            // 縮小先の画素のうち、升の印 tiles に掛かるものを、最初から求め直す。
            private void ShrinkWhere(ShrunkStrength into, ulong[] tiles, ParallelOptions po) {
                int dstW = into.W;
                float* dst = into.Strength;
                TranslucentReach reach = into.Reach;
                ForEachShrunkRow(dstW, into.H, po, (y, grid, row, sums) => {
                    grid.RowsOf(y, out int sy0, out int sy1);
                    ulong marked = 0UL;
                    for (int t = sy0 >> TileRowShift; t <= sy1 >> TileRowShift; t++) {
                        marked |= tiles[t];
                    }
                    if (marked == 0UL) {
                        return;
                    }
                    bool Moved(int x) => (marked & TilesBetween(grid.FirstColumn(x), grid.LastColumn(x))) != 0UL;
                    for (int x = 0; x < dstW; x++) {
                        if (!Moved(x)) {
                            continue;
                        }
                        int c0 = x;
                        for (; x < dstW && Moved(x); x++) {
                            sums[x] = 0.0;
                        }
                        int x0 = grid.FirstColumn(c0), x1 = grid.LastColumn(x - 1) + 1;
                        for (int sy = sy0; sy <= sy1; sy++) {
                            Row(sy, x0, x1, row);
                            reach?.Apply(sy, x0, x1, row);
                            grid.Add(row, sums, c0, x);
                        }
                        grid.Average(sums, sy1 - sy0 + 1, dst + (long)y * dstW, c0, x);
                    }
                });
            }

            /// <summary>つながらない半透明を外すための境(選んだ半透明の画素が無ければ null)。(keepX, keepY) はスポイト位置(無ければ負)。</summary>
            public TranslucentReach ReachOf(TranslucentRows translucent, int keepX, int keepY, ParallelOptions po) =>
                translucent != null ? TranslucentReach.Build(this, translucent, _w, _h, keepX, keepY, po) : null;

            private delegate void ShrunkRow(int y, StrengthShrink grid, float* row, double* sums);

            // 縮小先の行ごとに body を並列に呼ぶ。row は元の 1 行ぶん、sums は縮小先の 1 行ぶんの作業(中身は決まらない)。
            private void ForEachShrunkRow(int dstW, int dstH, ParallelOptions po, ShrunkRow body) {
                var grid = new StrengthShrink(_w, _h, dstW, dstH);
                RowLoop.For(0, dstH, po, y => {
                    float* row = stackalloc float[_w];
                    double* sums = stackalloc double[dstW];
                    body(y, grid, row, sums);
                });
            }
        }
    }
}
