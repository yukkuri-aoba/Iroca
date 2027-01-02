// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // 塗る領域と塗らない領域の間の、画素の色から塗る割合を決める升(色移りの升)を決める所。選んだ領域に囲まれた淡い柄・白へ消える所。
    internal sealed unsafe partial class MaterialMap {
        // WidthMax(領域の色の幅の上限 16)から分けた、選ぶ側の 2 つの役。値は同じ(出力は変わらない)。根拠は台帳。
        // 色移りの島の色みの長さの下限(F⊥ の長さ)。
        internal const double TintLengthMin = 16.0;
        // 色移りの領域が F⊥ の線の上にあると見る残差の上限。
        internal const double TintLineWidth = 16.0;
        // 混色と言える幅(RegionMap.MixtureResidualMax)を超える残差は、線に沿った長さのこの割合まで(色みの向きのずれが約 20 度まで)。
        internal const double TintHueSlope = 0.35;

        // 重みつきの分位(値の小さい順に重みを足し、q に届いた所の値)。
        private static double WeightedQuantile(List<(double value, double weight)> items, double q) {
            items.Sort((a, b) => a.value.CompareTo(b.value));
            double total = 0.0, sum = 0.0;
            foreach (var it in items) {
                total += it.weight;
            }
            foreach (var it in items) {
                sum += it.weight;
                if (sum >= q * total) {
                    return it.value;
                }
            }
            return items[items.Count - 1].value;
        }

        /// <summary>
        /// 色移りの升 1 つの、画素の色から塗る割合を決める式と、塗る色。3 種類ある: 選んだ領域に囲まれた島、選んだ領域から薄まって消える所(<see cref="Fading"/>。島は消える所の無い同じ形)、
        /// 階調の途中に来た境(<see cref="Slope"/>)。
        /// </summary>
        internal readonly struct TintCell : IEquatable<TintCell> {
            // 消える所の無い升(選んだ領域に囲まれた島)の FadeEnd。
            internal const float NoFade = -1f;
            // 割合が色の 1 次式の升(階調の途中)の FadeEnd。
            private const float Sloped = -2f;

            /// <summary>選んだ側の色 F(0〜255)。階調の途中の升では使わない。</summary>
            public readonly float R, G, B;
            /// <summary>薄まって消える升の、地の色の位置(白 0〜F 1。ここで強さが 0 になる)。</summary>
            private readonly float _fadeEnd;
            /// <summary>階調の途中の升の、割合の式 LineR·r + LineG·g + LineB·b + LineK。ほかの升は 0。</summary>
            private readonly float _lineR, _lineG, _lineB, _lineK;

            private TintCell(float r, float g, float b, float fadeEnd, float lineR, float lineG, float lineB, float lineK) {
                R = r;
                G = g;
                B = b;
                _fadeEnd = fadeEnd;
                _lineR = lineR;
                _lineG = lineG;
                _lineB = lineB;
                _lineK = lineK;
            }

            /// <summary>選んだ側の色 (r, g, b) と白の混ざりの升。fadeEnd = 強さが 0 になる位置(<see cref="NoFade"/> なら白)。</summary>
            public static TintCell Fading(float r, float g, float b, float fadeEnd) => new TintCell(r, g, b, fadeEnd, 0f, 0f, 0f, 0f);

            /// <summary>階調の途中の升(<see cref="AddRamps"/>)。割合は red·r + green·g + blue·b + at。</summary>
            public static TintCell Slope(double red, double green, double blue, double at) => new TintCell(0f, 0f, 0f, Sloped, (float)red, (float)green, (float)blue, (float)at);

            /// <summary>割合が色の 1 次式の升か(階調の途中)。</summary>
            public bool IsBlend => _fadeEnd == Sloped;

            /// <summary>
            /// 画素の色 c の、塗る割合。階調の途中の升は、色の 1 次式。ほかの升は、画素を「白 + 選んだ色 F の混ざり + 無彩の陰」とみなした、F の混ざりの割合:
            /// 無彩の軸を除いた成分で b = clamp01((p⊥·F⊥) / |F⊥|²)(p⊥ = p − mean(p)·(1,1,1))。画素の色だけで決まる。
            /// </summary>
            public float ShareOf(UnityEngine.Color32 c) {
                if (IsBlend) {
                    float at = (float)((float)((float)((float)(_lineR * c.r) + (float)(_lineG * c.g)) + (float)(_lineB * c.b)) + _lineK);
                    return at < 0f ? 0f : (at > 1f ? 1f : at);
                }
                float fmean = (float)((float)((float)(R + G) + B) / 3f);
                float pmean = (float)((c.r + c.g + c.b) / 3f);
                float ar = (float)(R - fmean), ag = (float)(G - fmean), ab = (float)(B - fmean);
                float share = (float)((float)((float)((float)((float)(c.r - pmean) * ar) + (float)((float)(c.g - pmean) * ag)) + (float)((float)(c.b - pmean) * ab)) / (float)((float)((float)(ar * ar) + (float)(ag * ag)) + (float)(ab * ab)));
                if (_fadeEnd >= 0f) {
                    share = _fadeEnd < 1f ? (float)((float)(share - _fadeEnd) / (float)(1f - _fadeEnd)) : 0f;
                    share = share < 0f ? 0f : (share > 1f ? 1f : share);
                    return (float)((float)(share * share) * (float)(3f - (float)(2f * share)));
                }
                return share < 0f ? 0f : (share > 1f ? 1f : share);
            }

            public bool Equals(TintCell o) => R == o.R && G == o.G && B == o.B && _fadeEnd == o._fadeEnd
                && _lineR == o._lineR && _lineG == o._lineG && _lineB == o._lineB && _lineK == o._lineK;
            public override bool Equals(object obj) => obj is TintCell o && Equals(o);
            public override int GetHashCode() => HashCode.Combine(R, G, B, _fadeEnd, _lineR, _lineG, _lineB, _lineK);
        }

        /// <summary>
        /// 色移りの升(<see cref="TintRegions"/> の結果)。作った後は書き換えない。升になるのは領域の一部なので、式(1 つ 32 バイト)は升の分だけを詰めて持ち、
        /// 領域ごとには番号だけを持つ(許容範囲を動かす間、選び方の控えが 24 組まで持ち続ける)。
        /// </summary>
        internal sealed class Tint {
            private readonly int[] _cellOf;     // 領域の番号 → 式の番号(1 から。0 = 升ではない)
            private TintCell[] _cells = new TintCell[16];   // 添字 0 は使わない
            private int _count;

            public Tint(int regionSlots) {
                _cellOf = new int[regionSlots];
            }

            /// <summary>領域が升か。</summary>
            public bool IsOn(int region) => _cellOf[region] != 0;

            /// <summary>升の式(<see cref="IsOn"/> が真の領域だけ)。</summary>
            public ref readonly TintCell CellOf(int region) => ref _cells[_cellOf[region]];

            public void Set(int region, in TintCell cell) {
                if (_cellOf[region] == 0) {
                    if (++_count == _cells.Length) {
                        Array.Resize(ref _cells, 2 * _count);
                    }
                    _cellOf[region] = _count;
                }
                _cells[_cellOf[region]] = cell;
            }

            /// <summary>領域 region の扱い(升か・その式)が、a と b(どちらも null 可)で同じか。</summary>
            public static bool SameAt(Tint a, Tint b, int region) {
                bool on = a != null && a.IsOn(region);
                return on == (b != null && b.IsOn(region)) && (!on || a.CellOf(region).Equals(b.CellOf(region)));
            }

            /// <summary>全部の領域の扱いが同じか(null どうしは同じ。null と、升の 1 つも無い表は違う)。</summary>
            public static bool Same(Tint a, Tint b) {
                if (a == null || b == null) {
                    return a == b;
                }
                if (a._count != b._count || a._cellOf.Length != b._cellOf.Length) {
                    return false;
                }
                for (int r = 0; r < a._cellOf.Length; r++) {
                    if (!SameAt(a, b, r)) {
                        return false;
                    }
                }
                return true;
            }
        }

        /// <summary>
        /// 選択が領域ごとに決めて、強さと再着色の段が読む物: 選んだ領域・色移りの升・統計に数えない領域。領域の数の配列だけを持ち、作った後は書き換えない。
        /// </summary>
        internal sealed class RegionPaint {
            /// <summary>選んだ領域。</summary>
            public bool[] Selected;
            /// <summary>色移りの升(無ければ null)。</summary>
            public Tint Tint;
            /// <summary>
            /// 塗るが、再着色の統計(基準色・部品ごとの明るさ)には数えない領域。選んだ素材と同じ色の余白と、ツヤとして足した領域。余白は布の何倍も広いことが、
            /// ツヤは白い柄の花びらのように数が多いことがあり、数えると布の濃淡の基準が余白や柄の色になる。部品どうしを 1 つにつなぐ働きは、ほかの選んだ領域と同じ。
            /// 無ければ null。
            /// </summary>
            public bool[] Uncounted;
            /// <summary>塗らずに残した、部品と同じ素材の台紙(<see cref="Unwidened.Bare"/>)。塗り足し(SheetPaddingStage)が読む。無ければ null。</summary>
            public bool[] Sheet;
            /// <summary>塗らずに残す、島の外の背景(画素ごと)。選んだ領域に入っている画素があるときだけ。無ければ null。持ち主は地図の持ち主。</summary>
            public BareGround Ground;
            /// <summary>再着色の統計(基準色・部品ごとの明るさ)を、島の中の画素だけで数えるか(<see cref="Ground"/> があって、押した所が島の中のとき)。島の外はアバターに写らない。</summary>
            public bool CountsClothOnly;

            public bool IsTint(int region) => Tint != null && Tint.IsOn(region);

            /// <summary>領域 region の升の扱い(升か・その式)が、a と b(どちらも null 可)で同じか。</summary>
            public static bool SameTint(RegionPaint a, RegionPaint b, int region) => Tint.SameAt(a?.Tint, b?.Tint, region);

            /// <summary>選んだ領域・升・数えない印・台紙の印・島の外の背景が全部同じか(null どうしは同じ)。</summary>
            public static bool Same(RegionPaint a, RegionPaint b) {
                if (a == null || b == null) {
                    return a == b;
                }
                return a.Selected.AsSpan().SequenceEqual(b.Selected) && a.Uncounted.AsSpan().SequenceEqual(b.Uncounted)
                    && a.Sheet.AsSpan().SequenceEqual(b.Sheet) && a.Ground == b.Ground && a.CountsClothOnly == b.CountsClothOnly && Tint.Same(a.Tint, b.Tint);
            }
        }

        /// <summary>
        /// 色移りの升。選んだ素材より「はっきり淡い」領域のかたまり(島)は、選んだ色 F と白 W の混色とみなす。
        /// 種 = 選んだ領域に接し、明るさが接する選んだ領域の平均以上・彩度がその平均より <see cref="GlintChromaMargin"/> を超えて低い、未選択の領域。
        /// 領域の色の条件: 代表色の色みの成分 C⊥ が、F⊥ の線の上にある(t = clamp01((C⊥·F⊥)/|F⊥|²)・残差 |C⊥ − t·F⊥| ≤ WidthMax。白 t = 0 も通す)。種はさらにこれを満たすこと。広げるときは、基準より暗くなく、彩度が基準以下で、この条件を満たす領域を足す(基準は、自分が接する選んだ領域の平均。接する所の過半がツヤとして足した領域で、それに合わなければ、広げ元の基準)。glints はツヤとして足した領域の印(null 可)。
        /// 島として決める条件は次のとおり(新しい定数は無い): (1) 島の外周の接触のうち選んだ領域との接触が <see cref="GlintContact"/> 以上、
        /// (2) 島の面積の合計が接する選んだ領域の面積の合計より小さい(柄は、載っている布より小さい。比は 1)、(3) 無彩の軸を除いた F⊥(F − mean(F)·(1,1,1))の長さが WidthMax 以上(色みの無い色では割合が雑音で決まる)、(4) 島が硬く選んだ領域に囲まれている(島から、硬く選んでいない領域だけを伝って、画像の端か見えない画素に触れる領域へ行けない。選んだ領域の穴の中にある淡い柄で、広い淡い面は外へつながる)。
        /// 仮の選択 E(<see cref="AddGlints"/> が、淡い側のごく小さいことの免除だけで足した領域)は、島の材料と条件の数え方では選んでいないものとする。採った島の領域は全部、色移りの升にして(E は硬い選択からも外す)、採らなかった島の E は選んだまま(従来)。
        /// ただし、(5) 島の全部が E で、どれも、E を除いても過半が選ばれている面(<see cref="FaceMap"/>)の中にあり、もっと淡い(明るく、彩度が低い)選んだ領域に接しているなら、島にしない: 全部塗ると決めた布の、
        /// 濃い所と淡い所の間の色(ツヤの縁など)で、柄ではない。薄く塗ると、両側は全部塗られるので、そこだけ元の色が残る。別の面の白い文字や、いちばん淡い所そのもの(白い点など)は島のまま。
        /// 一部だけが当てはまる島も、そのまま(同じ島の中で扱いを分けると、そこに境ができる)。
        /// F = 島の外周の選んだ領域の代表色の、接触の辺の数で重みを付けた平均。島を採れば、その島の領域が色移りの升。
        /// 画素 p の強さは b = clamp01((p⊥·F⊥) / |F⊥|²)(⊥ は RGB の平均を引いた成分。白の無彩の陰は動かさない)で、画素の色だけで決まる(同じ色は同じ扱い。領域の割れ方・面積に依らない)。
        /// 使い回すのは GlintContact・GlintChromaMargin と「淡い方は白との混色」という前提だけ。色空間は RGB。
        /// 基準の受け継ぎは番号の昇順の幅優先で決める(同じ入力なら同じ結果)。
        /// 島の条件に合わなくても、選んだ領域からなだらかに続く淡い所は升にする(<see cref="AddSoftTint"/>)。margin は余白の印(<see cref="BackgroundToSkip"/>。null 可)。pressed は押した領域(<see cref="PressedRegion"/>。0 = 無い)。
        /// sheet は選択から外した台紙の印(<see cref="Unwidened.Sheet"/>。null 可)。ground は塗らずに残す島の外の背景(null 可)。
        /// </summary>
        internal Tint TintRegions(bool[] selected, bool[] glintDecisive = null, bool[] glints = null, MaterialTrace trace = null, bool[] margin = null, int pressed = 0, bool[] sheet = null, BareGround ground = null) {
            int n = selected.Length;
            var back = new Backdrop(this, sheet, ground);
            // 仮の選択 E(ツヤの免除が決め手で足した淡い領域)は、島の材料として「選んでいない」ものに数える。升に採った島の E は最後に硬い選択から外す。
            bool[] hard = selected;
            if (glintDecisive != null) {
                selected = (bool[])selected.Clone();
                for (int r = 1; r < n; r++) {
                    if (glintDecisive[r]) selected[r] = false;
                }
            }
            RegionInfo* table = _regions.Regions;
            // 領域の数の作業用の表は、プールから借りる(許容範囲を下げるドラッグでは値ごとに呼ばれ、管理配列だと 1 コマに 2MB の使い捨てが Mono のヒープに積もる)。
            using var scratch = new WorkScratch();
            bool* member = scratch.Bool(n, clear: true), touchSel = scratch.Bool(n, clear: true), touchCloth = scratch.Bool(n, clear: true);      // touchCloth = 接する選んだ領域の過半が、ツヤとして足した物でない布
            // 基準(接する選んだ領域の平均)。touchSel か member の付いた領域だけ、書いてから読む。
            double* refL = scratch.Double(n, clear: false), refC = scratch.Double(n, clear: false);
            double* refFr = scratch.Double(n, clear: false), refFg = scratch.Double(n, clear: false), refFb = scratch.Double(n, clear: false);
            ForEachRegion(n, r => {
                if (selected[r]) return;
                double touching = 0.0, cloth = 0.0, sumL = 0.0, sumC = 0.0, sumR = 0.0, sumG = 0.0, sumB = 0.0;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (!selected[nb]) continue;
                    double contact = _neighborContact[k];
                    touching += contact;
                    cloth += glints == null || !glints[nb] ? contact : 0.0;
                    sumL += contact * _lab[nb * 3];
                    sumC += contact * Chroma(nb);
                    sumR += contact * table[nb].R; sumG += contact * table[nb].G; sumB += contact * table[nb].B;
                }
                if (!(touching > 0.0)) return;
                touchSel[r] = true;
                touchCloth[r] = cloth > RegionMap.MajorityShare * touching;
                refL[r] = sumL / touching;
                refC[r] = sumC / touching;
                refFr[r] = sumR / touching; refFg[r] = sumG / touching; refFb[r] = sumB / touching;
                if (_lab[r * 3] >= refL[r] && Chroma(r) < refC[r] - GlintChromaMargin
                    && OnLine(table, r, refFr[r], refFg[r], refFb[r], TintLineWidth)) {
                    member[r] = true;
                }
            });
            // 並び(どの領域も 1 度しか入らない)。種は番号の昇順。
            int* queue = scratch.Int(n, clear: false);
            int head = 0, tail = 0;
            for (int r = 1; r < n; r++) {
                if (member[r]) {
                    queue[tail++] = r;
                }
            }
            if (tail == 0) {
                return AddRamps(hard, AddUnseenFade(hard, AddSoftTint(hard, null, trace, margin, back), trace, back), trace, margin, pressed, back);
            }
            while (head < tail) {
                int r = queue[head++];
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (selected[nb] || member[nb]) continue;
                    // 基準は、自分が接する選んだ領域の平均。接する所の過半がツヤとして足した領域なら、平均は布より淡いので、合わなければ広げ元の基準でも見る(見ないと、間の色の領域が、塗る側にも島にも入らず塗り残る)。
                    int from = touchSel[nb] && Follows(nb, nb) ? nb : !touchCloth[nb] && Follows(nb, r) ? r : 0;
                    if (from == 0) {
                        continue;
                    }
                    member[nb] = true;
                    refL[nb] = refL[from];
                    refC[nb] = refC[from];
                    refFr[nb] = refFr[from]; refFg[nb] = refFg[from]; refFb[nb] = refFb[from];
                    queue[tail++] = nb;
                }
            }
            // 色の条件: 明るさ・彩度の条件(基準より暗くなく、彩度が基準以下)を満たし、かつ 代表色の色みが F の色みの線の上にある(重い判定なので後)。
            // 彩度: 種は「はっきり淡い」(余白あり)。広げるときは、基準より高くなければ足す(選んだ色と島の間のぼけの領域。b が連続に受け持つ)。
            bool Follows(int nb, int from) => _lab[nb * 3] >= refL[from] && Chroma(nb) <= refC[from] && OnLine(table, nb, refFr[from], refFg[from], refFb[from], TintLineWidth);
            var outside = new OpenSearch();     // 囲まれているかの判定。要る島が出るまで何も借りない
            bool* seen = scratch.Bool(n, clear: true);
            int* countedFor = scratch.Int(n, clear: true);      // 選んだ領域を、接する領域として最後に数えた島(島の先頭の領域の番号)
            Tint result = null;
            // 島の全部が仮の選択 E で、E を除いても過半が選ばれている面の中にあり、もっと淡い選んだ領域に接しているか。面ごとの数は、E だけの島が出たときに 1 度だけ数える。
            double* paintedShare = null;
            bool IsBetweenPainted(ReadOnlySpan<int> regions) {
                bool paler = false;
                foreach (int r in regions) {
                    if (glintDecisive == null || !glintDecisive[r]) {
                        return false;
                    }
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1] && !paler; k++) {
                        int nb = _neighbors[k];
                        paler = selected[nb] && _lab[nb * 3] >= _lab[r * 3] && Chroma(nb) <= Chroma(r);
                    }
                }
                if (!paler) {
                    return false;
                }
                int[] face = Faces.FaceOfRegion;
                if (paintedShare == null) {
                    paintedShare = scratch.Double(Faces.Count + 1, clear: true);
                    double* area = scratch.Double(Faces.Count + 1, clear: true);
                    for (int r = 1; r < n; r++) {
                        area[face[r]] += table[r].Area;
                        paintedShare[face[r]] += selected[r] ? table[r].Area : 0.0;
                    }
                    for (int f = 1; f <= Faces.Count; f++) {
                        paintedShare[f] /= Math.Max(area[f], 1.0);
                    }
                }
                foreach (int r in regions) {
                    if (paintedShare[face[r]] < RegionMap.MajorityShare) {
                        return false;
                    }
                }
                return true;
            }
            for (int s0 = 1; s0 < n; s0++) {
                if (!member[s0] || seen[s0]) continue;
                seen[s0] = true;
                // 島の領域は、並びの先頭からの tail 個。集めながら、外周の接触を数える。
                queue[0] = s0;
                head = 0;
                tail = 1;
                long islandArea = 0, selArea = 0;
                double sw = 0.0, sr = 0.0, sg = 0.0, sb = 0.0, outerOther = 0.0;
                while (head < tail) {
                    int r = queue[head++];
                    islandArea += table[r].Area;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int nb = _neighbors[k];
                        double c = _neighborContact[k];
                        if (selected[nb]) {
                            sw += c; sr += c * table[nb].R; sg += c * table[nb].G; sb += c * table[nb].B;
                            if (countedFor[nb] != s0) {
                                countedFor[nb] = s0;
                                selArea += table[nb].Area;
                            }
                        } else if (!member[nb]) {
                            outerOther += c;
                        } else if (!seen[nb]) {
                            seen[nb] = true;
                            queue[tail++] = nb;
                        }
                    }
                }
                var island = new ReadOnlySpan<int>(queue, tail);
                double fr = sw > 0.0 ? sr / sw : 0.0, fg = sw > 0.0 ? sg / sw : 0.0, fb = sw > 0.0 ? sb / sw : 0.0;
                // 無彩の軸 (1,1,1) を除いた成分(F⊥ = F − mean(F)·(1,1,1))。白 + F の混ざり + 無彩の陰、のうち F の混ざりだけを取り出す。
                double fm = (fr + fg + fb) / 3.0;
                double ar = fr - fm, ag = fg - fm, ab = fb - fm;
                double len2 = ar * ar + ag * ag + ab * ab;
                double share = sw + outerOther > 0.0 ? sw / (sw + outerOther) : 0.0;
                string reason = "ok";
                MaterialReason traceReason = MaterialReason.TintAccepted;
                double traceValue = share, traceLimit = GlintContact;
                if (!(share >= GlintContact)) { reason = "contact"; traceReason = MaterialReason.TintContact; }
                else if (!(islandArea < selArea)) { reason = "direction"; traceReason = MaterialReason.TintDirection; traceValue = islandArea; traceLimit = selArea; }
                else if (len2 < TintLengthMin * TintLengthMin) { reason = "length"; traceReason = MaterialReason.TintLength; traceValue = len2; traceLimit = TintLengthMin * TintLengthMin; }
                else if (ReachesOutside(selected, s0, ref outside, scratch)) { reason = "open"; traceReason = MaterialReason.TintOpen; traceValue = double.NaN; traceLimit = double.NaN; }
                else if (IsBetweenPainted(island)) { reason = "between"; traceReason = MaterialReason.TintBetweenPainted; traceValue = double.NaN; traceLimit = double.NaN; }
                if (trace != null && reason != "ok") {
                    foreach (int r in island) {
                        trace.Reject(r, MaterialStage.Tint, traceReason, traceValue, traceLimit);
                    }
                }
                if (reason == "ok") {
                    // 採った島の領域は全部、色移りの升にする(領域の色が線分 W→F から外れていても、画素ごとの b が決める。白そのものは b = 0 で塗らない)。
                    foreach (int r in island) {
                        result ??= new Tint(n);
                        result.Set(r, TintCell.Fading((float)fr, (float)fg, (float)fb, TintCell.NoFade));
                        trace?.Enter(r, MaterialStage.Tint, MaterialReason.TintAccepted, traceValue, traceLimit);
                        if (glintDecisive != null && glintDecisive[r]) {
                            hard[r] = false;
                            trace?.Drop(r, MaterialStage.Tint, MaterialReason.TintTakesGlint);
                        }
                    }
                }
            }
            return AddRamps(hard, AddUnseenFade(hard, AddSoftTint(hard, result, trace, margin, back), trace, back), trace, margin, pressed, back);
        }

        // 選んだ領域から、なだらかな接触だけを伝って続く、白・灰に近い素材の淡い領域(白へ消えるグラデーション・ぼかした模様の縁)も升にする。色の条件は島と同じ(F の色みの線の上・
        // 基準より暗くなく、彩度が基準以下)。白・灰に近い素材に限るのは、色のある淡い部品がぼけて接しているだけのとき、その部品へ広げないため。
        // F は、その領域が接する選んだ領域の色(接していなければ、伝ってきた元の F)。境で強さが 1 から続き、白に近づくほど 0 へ下がる。
        // 余白(margin。余白を押したときも、余白の地)へは広げない: 余白を伝って、離れた別の部品まで升になる。
        // 選んだ部品とはっきりした輪郭で接する別の面へも広げない: 伝わったかたまり全体で、選んだ領域との境の過半がなだらかなときだけ升にする。JPEG のにじみのように、
        // 輪郭のどこか 1 辺がなだらかになっただけで、小さい領域を足がかりに、面全体が薄く染まるのを防ぐ。
        private Tint AddSoftTint(bool[] selected, Tint result, MaterialTrace trace, bool[] margin, Backdrop back) {
            int n = selected.Length;
            RegionInfo* table = _regions.Regions;
            // 領域ごとの、伝ってきた元の番号(選んだ領域に接する種は自分。0 = 届いていない)と、種の基準(F)の明度・彩度・色(種の所だけ書く)。
            using var scratch = new WorkScratch();
            int* reference = scratch.Int(n, clear: true);
            var seeds = (Reference*)scratch.Byte(checked(n * sizeof(Reference)), clear: false);
            int[] groundOf = GroundOfSubs();
            bool[] colored = _coloredSub;
            ForEachRegion(n, r => {
                if (selected[r] || (result != null && result.IsOn(r))) {
                    return;
                }
                double contact = 0.0, soft = 0.0;
                Reference f = default;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int s = _neighbors[k];
                    if (selected[s]) {
                        contact += _neighborContact[k];
                        double c = colored[SubOfRegion[s]] ? _neighborSoft[k] : 0.0;
                        soft += c;
                        f.Light += c == 0.0 ? 0.0 : c * Math.Max(_lab[s * 3], _lab[groundOf[SubOfRegion[s]] * 3]);
                        f.Chroma += c * Chroma(s);
                        f.Red += c * table[s].R;
                        f.Green += c * table[s].G;
                        f.Blue += c * table[s].B;
                    }
                }
                if (soft > 0.0 && soft >= RegionMap.MajorityShare * contact) {
                    f.Light /= soft;
                    f.Chroma /= soft;
                    f.Red /= soft;
                    f.Green /= soft;
                    f.Blue /= soft;
                    if (Fits(r, f)) {
                        reference[r] = r;
                        seeds[r] = f;
                    }
                }
            });
            bool Fits(int r, in Reference f) => (margin == null || !margin[r]) && !back.Has(r) && _neutralSub[SubOfRegion[r]] && _lab[r * 3] >= f.Light && Chroma(r) <= f.Chroma && OnLine(table, r, f.Red, f.Green, f.Blue, TintLineWidth);
            // 並び(どの領域も 1 度しか入らない)。種は番号の昇順。
            int* queue = scratch.Int(n, clear: false);
            int head = 0, tail = 0;
            for (int r = 1; r < n; r++) {
                if (reference[r] != 0) {
                    queue[tail++] = r;
                }
            }
            if (tail == 0) {
                return result;
            }
            while (head < tail) {
                int r = queue[head++], from = reference[r];
                Reference f = seeds[from];
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int next = _neighbors[k];
                    if (!selected[next] && reference[next] == 0 && (result == null || !result.IsOn(next)) && _neighborSoft[k] >= (float)(RegionMap.MajorityShare * _neighborContact[k]) && Fits(next, f)) {
                        reference[next] = from;
                        queue[tail++] = next;
                    }
                }
            }

            // 届いた領域を、なだらかな接触でつながるかたまりに分け、かたまりごとに決める。
            bool* waiting = scratch.Bool(n, clear: true);
            for (int k = 0; k < tail; k++) {
                waiting[queue[k]] = true;
            }
            var places = new List<(double value, double weight)>();
            for (int first = 1; first < n; first++) {
                if (!waiting[first]) {
                    continue;
                }
                waiting[first] = false;
                queue[0] = first;
                head = 0;
                tail = 1;
                long contact = 0, soft = 0;     // 選んだ領域と接する辺の数と、そのうちなだらかな数
                while (head < tail) {
                    int r = queue[head++];
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int nb = _neighbors[k];
                        if (selected[nb]) {
                            contact += _neighborContact[k];
                            soft += _neighborSoft[k];
                        } else if (waiting[nb] && _neighborSoft[k] >= SoftEdgesMin) {
                            waiting[nb] = false;
                            queue[tail++] = nb;
                        }
                    }
                }
                if (soft < (float)(RegionMap.MajorityShare * contact)) {
                    continue;
                }
                // 地の色の位置(白 0〜F 1)。ここで強さが 0 になる。
                places.Clear();
                for (int k = 0; k < tail; k++) {
                    places.Add((PlaceOnTint(queue[k], seeds[reference[queue[k]]]), table[queue[k]].Area));
                }
                float ground = (float)WeightedQuantile(places, RegionMap.MajorityShare);
                for (int k = 0; k < tail; k++) {
                    Reference f = seeds[reference[queue[k]]];
                    result ??= new Tint(n);
                    result.Set(queue[k], TintCell.Fading((float)f.Red, (float)f.Green, (float)f.Blue, ground));
                    trace?.Enter(queue[k], MaterialStage.Tint, MaterialReason.TintSoft);
                }
            }
            double PlaceOnTint(int r, in Reference f) {
                double fm = (f.Red + f.Green + f.Blue) / 3.0, cm = (float)((float)(table[r].R + table[r].G) + table[r].B) / 3.0;
                double x = f.Red - fm, y = f.Green - fm, z = f.Blue - fm;
                return Math.Min(1.0, Math.Max(0.0, ((table[r].R - cm) * x + (table[r].G - cm) * y + (table[r].B - cm) * z) / (x * x + y * y + z * z)));
            }
            return result;
        }

        // 淡い領域が受け継ぐ基準(接する選んだ領域の平均)。
        private struct Reference {
            public double Light, Chroma, Red, Green, Blue;
        }

        // ForEachRegion の 1 つの仕事が回す領域の数。分け方だけで、結果には効かない。
        private const int RegionsPerChunk = 1024;

        // 領域の番号 1〜n − 1 を並列に回す。body は、番号の順にも分け方にも依らないこと。
        private static void ForEachRegion(int n, Action<int> body) {
            RowLoop.For(0, (n + RegionsPerChunk - 1) / RegionsPerChunk, CoreParallelism.Options(), c => {
                for (int r = Math.Max(1, c * RegionsPerChunk), end = Math.Min(n, (c + 1) * RegionsPerChunk); r < end; r++) {
                    body(r);
                }
            });
        }

        private int[] _groundOfSub;
        // 素材(まとめる前)の地の色に、割合を測れるだけの色みがあるか。GroundOfSubs が作る。
        private bool[] _coloredSub;

        // まとめる前の素材の番号 → いちばん広い領域(同じなら番号の小さい方。無ければ 0)。最初に使うときに 1 度だけ求める。
        private int[] GroundOfSubs() {
            int[] ground = System.Threading.Volatile.Read(ref _groundOfSub);
            if (ground != null) {
                return ground;
            }
            RegionInfo* table = _regions.Regions;
            ground = new int[Count + 1];
            for (int r = 1; r <= _regions.RegionCount; r++) {
                ref int largest = ref ground[SubOfRegion[r]];
                if (largest == 0 || table[r].Area > table[largest].Area) {
                    largest = r;
                }
            }
            var colored = new bool[Count + 1];
            for (int sub = 1; sub < ground.Length; sub++) {
                RegionInfo g = table[ground[sub]];
                double mean = (float)((float)(g.R + g.G) + g.B) / 3.0, x = g.R - mean, y = g.G - mean, z = g.B - mean;
                colored[sub] = ground[sub] > 0 && x * x + y * y + z * z >= TintLengthMin * TintLengthMin;
            }
            _coloredSub = colored;
            System.Threading.Volatile.Write(ref _groundOfSub, ground);
            return ground;
        }

        // 布の色が白・灰の面へ、元の絵では見えない差(1 階調以内)で消えている所(余白の地との境は、AddRamps が受け持つ)。勾配の終わりは、その面と 1 つの領域になるので、面の領域を升にして、残った色の
        // 濃さだけ塗る(塗らないと、勾配の途中で塗りが切れて、その先に元の色が残る)。面のほかの辺が布とはっきりした輪郭で接していてもよい: 面の色そのものは割合 0 で変わらない。
        // 面は行き止まりで、面の先の部品へは伝わせない。
        private Tint AddUnseenFade(bool[] selected, Tint result, MaterialTrace trace, Backdrop back) {
            RegionInfo* table = _regions.Regions;
            var sums = new Dictionary<int, (double weight, double red, double green, double blue)>();
            RegionAdjacency* adjacency = _regions.Adjacency;
            for (int k = 0; k < _regions.AdjacencyCount; k++) {
                if (adjacency[k].UnseenContact < Math.Max(1.0, SoftMergeContact * adjacency[k].Contact)) {
                    continue;
                }
                int a = adjacency[k].A, b = adjacency[k].B;
                bool cellA = result != null && result.IsOn(a), cellB = result != null && result.IsOn(b);
                if ((selected[a] || cellA) == (selected[b] || cellB)) {
                    continue;
                }
                (int cloth, int face, bool cell) = selected[a] || cellA ? (a, b, cellA) : (b, a, cellB);
                if (!_neutralSub[SubOfRegion[face]] || _lab[face * 3] < _lab[cloth * 3] || back.Has(face)) {
                    continue;
                }
                double c = adjacency[k].UnseenContact, red = cell ? result.CellOf(cloth).R : table[cloth].R, green = cell ? result.CellOf(cloth).G : table[cloth].G, blue = cell ? result.CellOf(cloth).B : table[cloth].B;
                sums.TryGetValue(face, out var s);
                sums[face] = (s.weight + c, s.red + c * red, s.green + c * green, s.blue + c * blue);
            }
            foreach (KeyValuePair<int, (double weight, double red, double green, double blue)> one in sums) {
                int r = one.Key;
                double red = one.Value.red / one.Value.weight, green = one.Value.green / one.Value.weight, blue = one.Value.blue / one.Value.weight;
                double fm = (red + green + blue) / 3.0, cm = (float)((float)(table[r].R + table[r].G) + table[r].B) / 3.0, x = red - fm, y = green - fm, z = blue - fm, length = x * x + y * y + z * z;
                if (!(length > 0.0) || !OnLine(table, r, red, green, blue, TintLineWidth)) {
                    continue;
                }
                double place = Math.Min(1.0, Math.Max(0.0, ((table[r].R - cm) * x + (table[r].G - cm) * y + (table[r].B - cm) * z) / length));
                result ??= new Tint(selected.Length);
                result.Set(r, TintCell.Fading((float)red, (float)green, (float)blue, (float)place));
                trace?.Enter(r, MaterialStage.Tint, MaterialReason.TintSoft);
            }
            return result;
        }

        // ReachesOutside の作業場所(どれも領域の数)。1 つの選択の間、島から島へ持ち越す。
        private struct OpenSearch {
            public int* Found;      // 領域 → 最初に届いた探索の番号(0 = まだ)
            public int* Queue;
            public List<bool> Open;     // 探索の番号 → 外へ出られたか
        }

        /// <summary>
        /// 硬く選んでいない領域(selected が偽)だけを伝って、領域 from から、画像の端か見えない画素に触れる領域へ行けるか。島が「囲まれている」とは、行けないこと(選んだ領域の穴の中にある)。
        /// 行けると分かった所で探索を止める。途中で止めた探索が届いた所へ、後の探索が着いたら、そこからも行ける(最後まで探して行けなかった探索は、つながる領域の全部に
        /// 届いているので、後の探索とは出会わない)。
        /// </summary>
        private bool ReachesOutside(bool[] selected, int from, ref OpenSearch search, WorkScratch scratch) {
            if (search.Open == null) {
                int n = selected.Length;
                search = new OpenSearch { Found = scratch.Int(n, clear: true), Queue = scratch.Int(n, clear: false), Open = new List<bool> { false } };
            }
            int* found = search.Found, queue = search.Queue;
            if (found[from] != 0) {
                return search.Open[found[from]];
            }
            bool[] edge = OpenRegions();
            int id = search.Open.Count;
            bool open = edge[from];
            found[from] = id;
            queue[0] = from;
            for (int head = 0, tail = 1; head < tail && !open; head++) {
                int r = queue[head];
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1] && !open; k++) {
                    int nb = _neighbors[k];
                    if (selected[nb] || found[nb] == id) {
                        continue;
                    }
                    if (found[nb] != 0 || edge[nb]) {
                        open = true;
                    } else {
                        found[nb] = id;
                        queue[tail++] = nb;
                    }
                }
            }
            search.Open.Add(open);
            return open;
        }

        /// <summary>
        /// 領域の代表色 C の色みの成分 C⊥(RGB の平均を引いた成分)が、F の色みの成分 F⊥ の線(0 ≤ t ≤ 1)の上にあるか。t = clamp01((C⊥·F⊥)/|F⊥|²)・残差 |C⊥ − t·F⊥| ≤ WidthMax。
        /// 残差が混色と言える幅(<see cref="RegionMap.MixtureResidualMax"/>)を超えるなら、線に沿った長さ t·|F⊥| の <see cref="TintHueSlope"/> 倍までに限る(線に沿った長さがその幅以下の、ほぼ色の無い領域は、升に入れても染まらないので問わない)。淡い色は色みの長さが短く、
        /// 残差の幅だけで見ると、どの色相でも線の上になる(茶色の布に囲まれた灰桃色の別の布まで、茶色の写った白とみて染める)。
        /// 白・無彩の陰(C⊥ = 0、t = 0)も通る。F⊥ が 0 なら偽。
        /// </summary>
        private static bool OnLine(RegionInfo* table, int r, double fr, double fg, double fb, double widthMax) {
            double fm = (fr + fg + fb) / 3.0;
            double ar = fr - fm, ag = fg - fm, ab = fb - fm;
            double len2 = ar * ar + ag * ag + ab * ab;
            if (!(len2 > 1e-9)) return false;
            double cm = (float)((float)(table[r].R + table[r].G) + table[r].B) / 3.0;
            double cr = table[r].R - cm, cg = table[r].G - cm, cb = table[r].B - cm;
            double t = Math.Min(1.0, Math.Max(0.0, (cr * ar + cg * ag + cb * ab) / len2));
            double er = cr - t * ar, eg = cg - t * ag, eb = cb - t * ab;
            double residual = Math.Sqrt(er * er + eg * eg + eb * eb);
            double along = t * Math.Sqrt(len2);
            return residual <= widthMax && (Math.Min(residual, along) <= RegionMap.MixtureResidualMax || residual <= TintHueSlope * along);
        }

        private double Chroma(int r) => Math.Sqrt(_lab[r * 3 + 1] * _lab[r * 3 + 1] + _lab[r * 3 + 2] * _lab[r * 3 + 2]);
    }
}
