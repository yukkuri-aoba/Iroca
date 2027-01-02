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
        // 布が余白の地へ、元の絵では見えない差で消えている所も同じ。余白の地の割合は動かさず(塗らないなら 0・塗るなら 1)、布の側だけを薄める(白へ消えるリボンを黒く塗っても、白との境が切り立たない)。
        // 選択から外した台紙も、余白の地と同じに扱う(back)。
        private Tint AddRamps(bool[] selected, Tint result, MaterialTrace trace, bool[] margin, int pressed, Backdrop back) {
            int n = selected.Length;
            if (_neighbors.Length == 0) {
                return result;
            }
            using var scratch = new WorkScratch();
            // 割合が伝わる接触か(隣の一覧と同じ並び)・割合を動かさない領域・境のところの厚み(0 = 升にしない領域)。
            bool* open = scratch.Bool(_neighbors.Length, clear: true), deep = scratch.Bool(n, clear: true);
            double* width = scratch.Double(n, clear: true);
            bool* edgeOnly = scratch.Bool(n, clear: true);      // 余白の地に接していて、割合は動かさず、縁の色だけを薄める領域
            List<int> ramp = FindRamps(selected, result, margin, pressed, back, edgeOnly, open, deep, width, scratch);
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
                        moved += open[k] ? _neighborContact[k] * (ShareBeside(r, _neighbors[k], selected, result, back, edgeOnly, width, share, out _, out _, out _) - share[r]) : 0.0;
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
                if (TrySlope(r, selected, result, back, edgeOnly, open, width, share, out TintCell cell)) {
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

        // 階調の途中の境と、その両側 RampLayers 層までの領域を探す。edgeOnly・open・deep・width を書く。戻り値は升にする領域(境に近い層から)。
        // 階調の途中の境 = 接触の過半がなだらかで、薄い方の領域の厚み(面積 ÷ 接触)が、境のぼけの幅(色の差 ÷ 1 画素あたりの段)の BlurThickness 倍まで。色の近い 2 つの部品が
        // 隣り合うだけの所(淡い桃色の布と白い布など)は、数画素で変わり切って両側とも厚いので、入らない。
        // 厚みが境のところの FadeGrowth 倍を超える領域は、もう面(髪との境が数画素ぼけた先の、広い肌など)なので、動かさない。
        // 余白の地との境は、元の絵では見えない差で接していれば、厚くても階調の途中とみる(fading。厚みは、余白の地の FadeGrowth 倍まで)。ただし、次の領域は割合を動かさず(deep)、縁の色だけを薄める(edgeOnly):
        // 消えていく先のいちばん濃い所・面の過半を占める布の地・厚くて、領域自身は地の色から続いていない平らな布。押した領域は薄めない。
        // 台紙から見分けの付かない所のうち、布の側と決めた領域(DivideFaint)も薄めない。
        private List<int> FindRamps(bool[] selected, Tint result, bool[] margin, int pressed, Backdrop back, bool* edgeOnly, bool* open, bool* deep, double* width, WorkScratch scratch) {
            int n = selected.Length;
            RegionInfo* table = _regions.Regions;
            RegionAdjacency* pairs = _regions.Adjacency;
            int pairCount = _regions.AdjacencyCount;
            bool Free(int r) => (result == null || !result.IsOn(r)) && (margin == null || !margin[r]) && !back.Has(r) && !(selected[r] && back.IsFaint(r));
            // 境の薄い方の領域が、境のぼけの幅に比べて厚いか(厚いなら、面とみる)。
            bool IsThick(int k) => (double)Math.Min(table[pairs[k].A].Area, table[pairs[k].B].Area) / pairs[k].SoftContact * pairs[k].StepSum > BlurThickness * Apart(table[pairs[k].A], table[pairs[k].B]) * (double)pairs[k].SoftContact;
            // 塗る領域 own と塗らない領域 other の境か。fades = 片方が余白の地で、もう片方がその地へ消えている。
            bool Crosses(int k, out int own, out int other, out bool fades) {
                (own, other) = selected[pairs[k].A] ? (pairs[k].A, pairs[k].B) : (pairs[k].B, pairs[k].A);
                fades = false;
                if (selected[own] == selected[other] || back.Has(own) == back.Has(other)) {
                    return selected[own] != selected[other] && Free(own) && Free(other);
                }
                int cloth = back.Has(own) ? other : own;
                fades = Free(cloth) && (cloth != pressed || !selected[cloth]) && back.IsFadedInto(cloth, pairs[k]);
                return fades;
            }
            // 面の組ごとの境。過半がなだらかな組だけを見る(JPEG のにじみなどで、はっきりした輪郭のどこか 1 辺がなだらかになっただけの所を、階調の途中とみなさない)。
            // 島の外の背景を残すゾーンでは、島の中の境だけで決める(ほかの部品と背景の輪郭を、塗る所の境に数えない)。島の中に境の無い組(まだ見つかっていないメッシュの布)は、全部で決める。
            int[] face = Faces.FaceOfRegion;
            var borders = new Dictionary<(int own, int other), (double soft, double contact, double inSoft, double inContact)>();
            double* across = scratch.Double(n, clear: true);    // 境の向こう側との、なだらかな接触の長さ
            for (int k = 0; k < pairCount; k++) {
                if (Crosses(k, out int own, out int other, out _)) {
                    across[own] += pairs[k].SoftContact;
                    across[other] += pairs[k].SoftContact;
                    borders.TryGetValue((face[own], face[other]), out var b);
                    (int contact, int soft) = back.ContactsInside(pairs[k]);
                    borders[(face[own], face[other])] = (b.soft + pairs[k].SoftContact, b.contact + pairs[k].Contact, b.inSoft + soft, b.inContact + contact);
                }
            }
            double* fits = scratch.Double(n, clear: true);      // そのうち、階調の途中で、厚みも向こう側と合う長さ
            int* fill = scratch.Int(n, clear: false);
            for (int r = 0; r < n; r++) {
                fill[r] = _neighborStart[r];
            }
            bool* flat = scratch.Bool(n, clear: true), fading = scratch.Bool(n, clear: true);       // 余白の地に接する、厚くて平らな布・余白の地へ消えていく所の領域
            for (int k = 0; k < pairCount; k++) {
                int a = pairs[k].A, b = pairs[k].B, atA = fill[a]++, atB = fill[b]++;     // 隣の一覧(コンストラクター)と同じ並び
                double soft = pairs[k].SoftContact;
                bool crosses = Crosses(k, out int inner, out int outer, out bool fades);
                if (!fades && (soft < (float)(RegionMap.MajorityShare * pairs[k].Contact) || !Inside(a) || !Inside(b))) {
                    continue;
                }
                if (crosses) {
                    // 余白の地とは、輪郭のほかの所がはっきりしていてもよい(部品の一方の端だけが、余白へ消える)。
                    var border = borders[(face[inner], face[outer])];
                    if (!fades && (border.inContact > 0.0 ? border.inSoft < RegionMap.MajorityShare * border.inContact : border.soft < RegionMap.MajorityShare * border.contact)) {
                        continue;
                    }
                    double thin = Math.Min(table[a].Area, table[b].Area) / soft;
                    if (fades) {
                        (int cloth, int ground) = back.Has(inner) ? (outer, inner) : (inner, outer);
                        flat[cloth] |= IsThick(k) && !FadesFrom(table[cloth], table[ground]);
                    } else if (IsThick(k)) {
                        // 元の絵では見えない境で直接つながる 2 つの広い面(差の小さい階調)は、割合は動かさず、境の色のところだけを移り変わりにする。
                        if (pairs[k].UnseenContact >= SoftMergeContact * pairs[k].Contact) {
                            open[atA] = open[atB] = deep[a] = deep[b] = true;
                        }
                        continue;
                    }
                    Meet(a, b);
                    Meet(b, a);
                    void Meet(int r, int beyond) {
                        if (!back.Has(r) && table[r].Area / across[r] <= FadeGrowth * table[beyond].Area / soft) {
                            fits[r] += soft;
                            width[r] += thin * soft;
                            fading[r] |= fades;
                        }
                    }
                }
                open[atA] = open[atB] = true;
            }
            bool Inside(int r) => (margin == null || !margin[r]) && !back.Has(r);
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
                                fading[r] |= fading[nb];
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
            // ここまでに入った領域は、割合を動かす。ただし、余白の地へ消えていく所のうち、押した領域・平らな布・面の過半を占める布の地・いちばん濃い所は、動かさない。
            foreach (int r in ramp) {
                deep[r] = fading[r] && ((r == pressed && selected[r]) || flat[r] || IsMostOfFace(r) || IsEndOfFade(r));
            }
            // そのうち、余白の地に接していない物は、升にせず全部塗る(塗らない)。隣の升が、色の真ん中で 1(0)に着く。
            ramp.RemoveAll(r => {
                bool whole = deep[r] && !MeetsGround(r, selected, open, back);
                width[r] = whole ? 0.0 : width[r];
                return whole;
            });
            // 余白の地へ消えていく所の、いちばん濃い所か(なだらかに続く同じ側の隣に、地からもっと離れた色が無い)。ここは割合を動かさない(支える面の無い小さな島が、全体に薄くならない)。
            bool IsEndOfFade(int r) {
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (open[k] && selected[nb] == selected[r] && !back.Has(nb) && FromGround(nb) > FromGround(r)) {
                        return false;
                    }
                }
                return true;
            }
            double FromGround(int r) => Apart(table[r], table[back.Widest]);
            // 見えない境でつながる広い面。割合は動かさない。
            for (int r = 1; r < n; r++) {
                if (deep[r] && layer[r] <= 0) {
                    width[r] = table[r].Area;
                    ramp.Add(r);
                }
                edgeOnly[r] = fading[r] && deep[r] && MeetsGround(r, selected, open, back);
            }
            return ramp;
        }

        // 薄める段で、割合を動かさない端とみる面: 余白の地と、選択から外した台紙(sheet。null 可)。下の説明の「余白の地」は、台紙も含む。
        private sealed class Backdrop {
            private readonly bool[] _marks;     // 領域の印(null = 無い)
            private readonly float[] _away;     // 領域ごとの、台紙の色との差(台紙を外していなければ null)
            private readonly RegionMap _regions;
            private readonly BareGround _ground;    // 塗らずに残す島の外の背景(無ければ null)
            /// <summary>いちばん広い領域(無ければ 0)。</summary>
            public readonly int Widest;

            public Backdrop(MaterialMap map, bool[] sheet, BareGround ground) {
                _regions = map._regions;
                _ground = ground;
                _marks = map._background;
                Widest = map._marginGround;
                if (sheet == null) {
                    return;
                }
                RegionInfo* table = map._regions.Regions;
                _marks = (bool[])sheet.Clone();
                _away = map.AwayFromSheet();
                Widest = 0;
                for (int r = 1; r < _marks.Length; r++) {
                    _marks[r] |= map._background != null && map._background[r];
                    Widest = _marks[r] && (Widest == 0 || table[r].Area > table[Widest].Area) ? r : Widest;
                }
            }

            public bool Has(int r) => _marks != null && _marks[r];

            /// <summary>組 pair の接触の数(全部と、なだらかな物)。島の外の背景を残すゾーンでは、島の外どうしの分を除く(<see cref="BareGround.ContactsInside"/>)。</summary>
            public (int contact, int soft) ContactsInside(in RegionAdjacency pair) => _ground == null ? (pair.Contact, pair.SoftContact) : _ground.ContactsInside(pair);

            /// <summary>台紙の色から見分けの付かない領域か(台紙を外していなければ、いつも偽)。</summary>
            public bool IsFaint(int r) => _away != null && _away[r] < RegionMap.SheetSeenStep;

            /// <summary>領域 cloth が、組 pair の相手(端とみる面)へ、元の絵では見えない差で消えているか。相手が外した台紙なら、縁のにじみの幅まで見て決める(<see cref="RegionMap.GentleContact"/>)。</summary>
            public bool IsFadedInto(int cloth, in RegionAdjacency pair) => _away != null && _regions.Sheet[pair.A == cloth ? pair.B : pair.A]
                ? _regions.GentleContact[cloth] >= Math.Max(1.0, (double)RegionMap.MajorityShare * _regions.SheetContact[cloth]) && IsEndOfCloth(cloth)
                : pair.UnseenContact >= Math.Max(1.0, SoftMergeContact * pair.Contact);

            // 台紙に接する領域 cloth が、布の端か: 台紙に接する長さが、領域の差し渡し(面積の平方根)の半分以上。布の中の淡い所が、細いすき間で台紙に触れているだけなら偽(薄めると、台紙から
            // 離れた所まで、台紙に近い色の所に薄い筋が出る)。
            private bool IsEndOfCloth(int cloth) => _regions.SheetContact[cloth] >= RegionMap.MajorityShare * Math.Sqrt(_regions.Regions[cloth].Area);
        }

        // 2 つの領域の色の差(いちばん離れた成分)。
        private static float Apart(in RegionInfo a, in RegionInfo b) => Math.Max(Math.Abs((float)(a.R - b.R)), Math.Max(Math.Abs((float)(a.G - b.G)), Math.Abs((float)(a.B - b.B))));

        // 余白の地 ground に接する領域 cloth が、地の色から続くグラデーションか(偽なら、地とほとんど同じ色の平らな布)。いちばん離れた色成分で見る:
        // 領域の色の幅が、地から平均の色までより広く(平らな布は、幅が狭い)、平均の色が、地から領域のいちばん遠い色までの半分より先にある(しわのある平らな布は、平均が地の側に寄る)。
        private static bool FadesFrom(in RegionInfo cloth, in RegionInfo ground) {
            float apart = Apart(cloth, ground);
            (int low, int high, _) = Range(cloth, ground);
            return high - low >= apart && apart >= (float)(RegionMap.MajorityShare * Farthest(cloth, ground));
        }

        // 余白の地 ground から、領域 cloth のいちばん遠い色までの差(平均の色がいちばん離れた色成分で)。
        private static float Farthest(in RegionInfo cloth, in RegionInfo ground) {
            (int low, int high, float from) = Range(cloth, ground);
            return Math.Max(Math.Abs((float)(low - from)), Math.Abs((float)(high - from)));
        }

        // 平均の色が、地 ground からいちばん離れた色成分での、領域 cloth の色の範囲と、地の値。
        private static (int low, int high, float from) Range(in RegionInfo cloth, in RegionInfo ground) {
            float apart = Apart(cloth, ground);
            (float from, int shift) = apart == Math.Abs((float)(cloth.R - ground.R)) ? (ground.R, 0) : apart == Math.Abs((float)(cloth.G - ground.G)) ? (ground.G, 8) : (ground.B, 16);
            return ((cloth.BoxMin >> shift) & 255, (cloth.BoxMax >> shift) & 255, from);
        }

        // 領域 r から見た、隣 nb の割合と、その割合になる色(r の色との差)。升にしない隣と、縁だけを薄める隣(edgeOnly。自分の平均の色より手前で 1・0 に着く)は、2 つの領域の色の真ん中に
        // 置く(境で割合が 1・0 に着く)。余白の地だけは、地の色そのもので 1・0 にする。
        private double ShareBeside(int r, int nb, bool[] selected, Tint result, Backdrop back, bool* edgeOnly, double* width, double* share, out double red, out double green, out double blue) {
            RegionInfo* table = _regions.Regions;
            bool moves = width[nb] > 0.0;
            double reach = (moves && !edgeOnly[nb]) || back.Has(nb) ? 1.0 : 0.5;
            red = reach * (float)(table[nb].R - table[r].R);
            green = reach * (float)(table[nb].G - table[r].G);
            blue = reach * (float)(table[nb].B - table[r].B);
            return moves ? share[nb]
                : result != null && result.IsOn(nb) && !back.Has(nb) ? result.CellOf(nb).ShareOf(new UnityEngine.Color32((byte)(table[r].R + red), (byte)(table[r].G + green), (byte)(table[r].B + blue), 255))
                : selected[nb] ? 1.0 : 0.0;
        }

        // 領域 r の割合の 1 次式。傾きは、隣の割合に、接触の長さで重みを付けた最小二乗で合わせる。領域の色の範囲のどこでも割合が元のまま(塗る側で 1・塗らない側で 0)なら偽。
        // 縁だけを薄める領域(edgeOnly)は、別の式にする(EdgeSlope)。
        private bool TrySlope(int r, bool[] selected, Tint result, Backdrop back, bool* edgeOnly, bool* open, double* width, double* share, out TintCell cell) {
            RegionInfo own = _regions.Regions[r];
            double xx = 0.0, xy = 0.0, xz = 0.0, yy = 0.0, yz = 0.0, zz = 0.0, bx = 0.0, by = 0.0, bz = 0.0;
            for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                if (!open[k]) {
                    continue;
                }
                double w = _neighborContact[k], d = w * (ShareBeside(r, _neighbors[k], selected, result, back, edgeOnly, width, share, out double x, out double y, out double z) - share[r]);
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
            double at = share[r] - (red * own.R + green * own.G + blue * own.B);
            if (edgeOnly[r]) {
                EdgeSlope(r, selected, open, back, ref red, ref green, ref blue, ref at);
            }
            double low = at, high = at;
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

        // 領域 r が、塗る・塗らないの違う余白の地に、割合の伝わる接触で接しているか。
        private bool MeetsGround(int r, bool[] selected, bool* open, Backdrop back) {
            for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                if (open[k] && back.Has(_neighbors[k]) && selected[_neighbors[k]] != selected[r]) {
                    return true;
                }
            }
            return false;
        }

        // 割合を動かさない領域 r の、余白の地との縁の式。地に接していなければ、そのまま。塗る領域なら、地の雑音の幅(GroundNoise)の外で 0、領域自身の色の揺れの外側で 1 にして、縁のにじみだけを薄める
        // (織り目のある布の、明るい目だけが塗り残らない)。塗らない領域なら、逆。1 になる色は、平均の色から、いちばん遠い色までの幅だけ地の側へ戻した所(平均までの半ばより地の側へは戻さない)で、
        // 0 になる色は、それより 1 階調以上、地の側に置く。
        private void EdgeSlope(int r, bool[] selected, bool* open, Backdrop back, ref double red, ref double green, ref double blue, ref double at) {
            RegionInfo* table = _regions.Regions;
            double contact = 0.0, fromR = 0.0, fromG = 0.0, fromB = 0.0;
            for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                int nb = _neighbors[k];
                if (open[k] && back.Has(nb) && selected[nb] != selected[r]) {
                    contact += _neighborContact[k];
                    fromR += (float)(_neighborContact[k] * table[nb].R);
                    fromG += (float)(_neighborContact[k] * table[nb].G);
                    fromB += (float)(_neighborContact[k] * table[nb].B);
                }
            }
            if (!(contact > 0.0)) {
                return;
            }
            RegionInfo own = table[r], ground = new RegionInfo { R = (float)(fromR / contact), G = (float)(fromG / contact), B = (float)(fromB / contact) };
            double x = (float)(own.R - ground.R), y = (float)(own.G - ground.G), z = (float)(own.B - ground.B), length = x * x + y * y + z * z, apart = Apart(own, ground);
            if (!(length > 0.0)) {
                return;
            }
            double full = Math.Max(RegionMap.MajorityShare, 2.0 - Farthest(own, ground) / apart), none = Math.Min(RegionMap.GroundNoise / apart, full - 1.0 / apart), slope = (selected[r] ? 1.0 : -1.0) / ((full - none) * length);
            red = slope * x;
            green = slope * y;
            blue = slope * z;
            at = (selected[r] ? 0.0 : 1.0) - (selected[r] ? 1.0 : -1.0) * none / (full - none) - (red * ground.R + green * ground.G + blue * ground.B);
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
