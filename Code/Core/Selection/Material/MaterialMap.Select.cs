// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // ゾーンの設定から、塗る領域を選ぶ所。素材を決め、つまみ(許容範囲)で広げる・狭める、面ごと・柄ごとにそろえる、ツヤを足す、シードからつながる所に絞る。
    internal sealed unsafe partial class MaterialMap {
        // ツヤを足す条件: 選んだ領域との接触の割合、見える画素に対する領域の面積の割合、彩度と色みの向きの余裕、くり返しの回数。
        // 境目のはっきりした白は、ツヤとも別の部品とも言えるので、ごく小さいものだけ足す(GlintTinyArea)。
        // なだらかにつながるなら(選んだ領域との接触のうち GlintSoftContact 以上)ツヤなので GlintArea まで足す。
        internal const double GlintContact = 0.3;
        internal const double GlintArea = 1e-4;
        internal const double GlintTinyArea = 3e-5;
        internal const double GlintSoftContact = 0.3;
        internal const double GlintChromaMargin = 0.02;
        internal const double GlintHueMargin = 0.04;
        internal const int GlintPasses = 3;
        // つまみ(許容範囲)の既定。これ以下は狭め、これより上は広げる(広げる量の割合 s = (広さ − 既定) / (1 − 既定))。利用者の設定の既定値(ZonesJsonDefaults)と同じ値。
        internal const float ToleranceStandard = ZonesJsonDefaults.Tolerance;

        /// <summary>
        /// ゾーンが選ぶ領域(添字は領域の番号)。スポイト色と内部サンプルの素材を全部選ぶ(同じ色の別部品は同じ素材)。場所を見るのは、素材を決めるときと、押した面をそろえるとき(<see cref="AlignWithinFaces"/>)だけ。
        /// シード(Shift+クリック)があるときだけ、シードの領域からつながる領域に絞る。
        /// </summary>
        public bool[] SelectedRegions(ColorZone zone, int w, int h) => SelectedRegions(zone, w, h, out _);

        /// <summary>
        /// 同じ。glints(null 可。長さは領域の数 + 1)へは、ツヤとして足した領域と、その色と同じなので足した片の印を書く(塗るが、基準色には数えない)。
        /// glintDecisive は、ツヤの足し方(<see cref="AddGlints"/>)で「淡い側の、ごく小さいことの免除が決め手で足した領域」の印(仮の選択 E。選んだ領域の部分集合)。
        /// </summary>
        public bool[] SelectedRegions(ColorZone zone, int w, int h, out bool[] glintDecisive, MaterialTrace trace = null, bool[] glints = null) => SelectedRegions(zone, w, h, out glintDecisive, out _, trace, glints);

        /// <summary>同じ。fresh = つまみで広げる前の選び方。groundOf は下の版と同じ。</summary>
        internal bool[] SelectedRegions(ColorZone zone, int w, int h, out bool[] glintDecisive, out Unwidened fresh, MaterialTrace trace = null, bool[] glints = null, Func<bool[], BareGround> groundOf = null) {
            fresh = null;
            bool[] selected = SelectedRegions(zone, w, h, ref fresh, trace, groundOf);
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
            /// <summary>塗らない台紙と、台紙の側に付く所の印(<see cref="SheetToSkip"/>)。選択からは外してある。台紙を分けていない地図では null。</summary>
            internal bool[] Sheet;
            /// <summary>Sheet のうち、塗った所のまわりに塗り足す台紙の印(<see cref="BareSheet"/>)。無ければ null。</summary>
            internal bool[] Bare;
            /// <summary>台紙が布の地か、布と見分けられないか(<see cref="MayBeGroundOfCloth"/>)。台紙を分けていない地図では偽。</summary>
            internal bool SheetIsCloth;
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
        /// groundOf = 選んだ領域から、塗らずに残す島の外の背景を引く(MaterialScene.GroundOf。null 可)。背景を残すゾーンでは、シードからのつながりを、余白の領域も通ってたどる:
        /// 何も描いていない布が余白と同じ領域に入るので、ここでは切らず、島の外の背景を壁にして画素で切る(PixelProcessor.CutBehindExclusion)。
        /// </summary>
        internal bool[] SelectedRegions(ColorZone zone, int w, int h, ref Unwidened unwidened, MaterialTrace trace = null, Func<bool[], BareGround> groundOf = null) {
            bool[] clicked = unwidened != null ? unwidened.Clicked : ClickedMaterials(zone, w, h);
            bool[] extra = zone.tolerance > ToleranceStandard ? LadderExtra(clicked, (float)(zone.tolerance / ToleranceStandard)) : null;
            if (unwidened == null || !extra.AsSpan().SequenceEqual(unwidened.Extra)) {
                unwidened = SelectUnwidened(zone, w, h, clicked, extra, trace);
            }
            int n = _regions.RegionCount;
            var selected = (bool[])unwidened.Selected.Clone();
            bool[] skipBackground = BackgroundToSkip(zone, w, h);
            if (zone.tolerance > ToleranceStandard) {
                WidenInMaterial(selected, zone, unwidened.Wanted, trace, SkipWhenWidening(skipBackground, clicked));
                AlignWidened(selected, unwidened.BeforePattern, unwidened.Selected, unwidened.Pattern, trace, MaterialReason.WidenPatternRejoined, MaterialReason.PatternDropped);
                AlignWidened(selected, unwidened.BeforeAlign, unwidened.Selected, unwidened.Unit, trace, MaterialReason.WidenRejoined, MaterialReason.FaceDropped);
                Drop(unwidened.Sheet, selected, null, null, trace);
                trace?.EndStage(MaterialStage.Widen, selected);
            } else if (zone.tolerance < ToleranceStandard) {
                unwidened.Parts ??= MeasureParts(unwidened, zone, ClickedRegions(zone, w, h));
                NarrowByParts(selected, unwidened.Parts, (float)(zone.tolerance / ToleranceStandard), trace);
                trace?.EndStage(MaterialStage.Narrow, selected);
            }
            if (zone.useFloodFill && zone.seedUV.x >= 0f)
            {
                int seed = HomeRegionOfUv(zone.seedUV, w, h);
                if (seed > 0 && selected[seed]) KeepConnected(selected, seed, groundOf?.Invoke(selected) != null ? null : skipBackground, trace);
                trace?.EndStage(MaterialStage.KeepConnected, selected);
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
            Add(RegionOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h));
            if (zone.extraSamples != null)
            {
                foreach (var extra in zone.extraSamples)
                {
                    Add(RegionOfColor(extra, false, default, w, h));
                }
            }
            return wanted;

            void Add(int region) {
                if (region > 0) {
                    wanted[MaterialOfRegion[region]] = true;
                    wanted[0] |= _marginFace != null && _marginFace[region] && MaterialOfRegion[region] == MaterialOfRegion[_marginGround];
                }
            }
        }

        // 領域 r が、押した素材(wanted)か。余白そのものを押したとき(wanted[0])は、余白と地続きの布かもしれないので、余白の素材に入っていた布も押した素材とみなす。
        private bool IsWanted(bool[] wanted, int r) => wanted[MaterialOfRegion[r]] || (wanted[0] && _besideMargin != null && _besideMargin[r]);

        /// <summary>標準の許容範囲での選び方(つまみで足す素材は無い)。</summary>
        internal Unwidened SelectAtStandard(ColorZone zone, int w, int h) => SelectUnwidened(zone, w, h, ClickedMaterials(zone, w, h), null, null);

        // 広げる段より前の全部。許容範囲(zone.tolerance)を読まないこと(読む段を足すなら、使い回す条件 = Extra の一致に加える)。
        private Unwidened SelectUnwidened(ColorZone zone, int w, int h, bool[] wanted, bool[] ladderExtra, MaterialTrace trace) {
            int n = _regions.RegionCount;
            var wantedAll = wanted;
            if (ladderExtra != null) {
                wantedAll = (bool[])wanted.Clone();
                for (int k = 0; k < wantedAll.Length; k++) wantedAll[k] |= ladderExtra[k];
            }
            var selected = new bool[n + 1];
            bool[] skip = SkipWhenWidening(BackgroundToSkip(zone, w, h), wanted);
            for (int r = 1; r <= n; r++) selected[r] = IsWanted(wanted, r) || (IsWanted(wantedAll, r) && (skip == null || !skip[r]));
            if (trace != null) {
                int mine = MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h);
                for (int r = 1; r <= n; r++) {
                    if (selected[r]) {
                        trace.Enter(r, MaterialStage.Material, MaterialReason.MaterialPicked, MaterialOfRegion[r], mine);
                    } else {
                        trace.Reject(r, MaterialStage.Material, MaterialReason.OtherMaterial, MaterialOfRegion[r], mine);
                    }
                }
                trace.EndStage(MaterialStage.Material, selected);
            }
            if (zone.materialTube != null && zone.materialTube.Length >= 3) {
                var beforeTube = (bool[])selected.Clone();
                ApplyTube(selected, zone.materialTube, trace);
                trace?.EndStage(MaterialStage.Tube, selected);
                KeepCoreAndSoftlyJoined(selected, zone.materialTube, trace, beforeTube);
                trace?.EndStage(MaterialStage.KeepCore, selected);
                if (ladderExtra != null) {
                    for (int r = 1; r <= n; r++) {
                        if (!selected[r] && ladderExtra[MaterialOfRegion[r]] && (skip == null || !skip[r])) {
                            selected[r] = true;
                            trace?.Enter(r, MaterialStage.ExtraMaterial, MaterialReason.ExtraMaterial, MaterialOfRegion[r]);
                        }
                    }
                    trace?.EndStage(MaterialStage.ExtraMaterial, selected);
                }
            }
            bool[] beforePattern = (bool[])selected.Clone();
            int[] pattern = AlignWithinPatterns(selected, wanted, ClickedRegions(zone, w, h), trace);
            trace?.EndStage(MaterialStage.Pattern, selected);
            if (zone.materialTube != null && zone.materialTube.Length > 3 && (zone.materialSeenColors != null || zone.materialSpreadColors != null)) {
                AddEvidenceInTube(selected, zone.materialTube, zone.materialSeenColors, zone.materialSpreadColors, trace);
                trace?.EndStage(MaterialStage.EvidenceSeen, selected);
                trace?.EndStage(MaterialStage.EvidenceSpread, selected);
            }
            bool[] glintDecisive = new bool[n + 1], glints = new bool[n + 1], beforeGlints = (bool[])selected.Clone();
            AddGlints(selected, glintDecisive, trace);
            trace?.EndStage(MaterialStage.Glint, selected);
            for (int r = 1; r <= n; r++) {
                glints[r] = selected[r] && !beforeGlints[r];
            }
            var beforeAlign = (bool[])selected.Clone();
            int[] unit = AlignWithinFaces(selected, glintDecisive, ClickedRegions(zone, w, h), trace, wantedAll);
            trace?.EndStage(MaterialStage.Face, selected);
            AgreeOnFlatColors(selected, glints, ClickedRegions(zone, w, h), unit, trace, wantedAll, skip);
            trace?.EndStage(MaterialStage.FlatColor, selected);
            AddSameColorLeftovers(selected, trace, glints);
            trace?.EndStage(MaterialStage.SameColor, selected);
            // いちばん最後に足す(模様・面の多数決より前に足すと、足した点に引かれて、まわりの別の色の柄まで塗る)。
            if (zone.materialTube != null && zone.materialTube.Length >= 3) {
                AddBlurredDots(selected, zone.materialTube, trace);
                trace?.EndStage(MaterialStage.BlurredDot, selected);
            }
            bool[] sheet = SheetToSkip(selected);
            bool[] bare = BareSheet(sheet, selected, wantedAll);
            Drop(sheet, selected, glintDecisive, glints, trace);
            trace?.EndStage(MaterialStage.Sheet, selected);
            bool sheetIsCloth = sheet != null && MayBeGroundOfCloth(selected, wantedAll);
            return new Unwidened {
                Clicked = wanted, Extra = ladderExtra, Wanted = wantedAll, BeforeAlign = beforeAlign, Selected = selected,
                GlintDecisive = glintDecisive, Glints = glints, Unit = unit, BeforePattern = beforePattern, Pattern = pattern, Sheet = sheet, Bare = bare, SheetIsCloth = sheetIsCloth,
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
                own[r] = wanted == null || selected[r] || IsWanted(wanted, r);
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
            bool Piece(int r) => IsWanted(wanted, r) && _regions.Regions[r].Area <= limit && (_background == null || !_background[r]);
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
                    trace?.Enter(r, MaterialStage.Pattern, MaterialReason.PatternAdded, share[p], line[p]);
                } else {
                    trace?.Drop(r, MaterialStage.Pattern, MaterialReason.PatternDropped, share[p], line[p]);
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
                    trace?.Drop(r, MaterialStage.Narrow, MaterialReason.NarrowTooFar, parts.OfRegion[r], limit);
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
        // rejoined・dropped は記録に書く理由(面と模様で分ける)。
        private void AlignWidened(bool[] selected, bool[] beforeAlign, bool[] aligned, int[] unit, MaterialTrace trace, MaterialReason rejoined, MaterialReason dropped) {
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
                    trace?.Rejoin(r, rejoined, share[u], RegionMap.MajorityShare);
                } else if (!paint && selected[r]) {
                    trace?.Drop(r, MaterialStage.Widen, dropped, share[u], RegionMap.MajorityShare);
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
                AddNearest(clicked, zone.sampleColor, zone.HasSampleUV);
            }
            if (zone.extraSamples != null) {
                foreach (UnityEngine.Color extra in zone.extraSamples) {
                    AddNearest(clicked, extra, false);
                }
            }
            return clicked.ToArray();
        }

        // 色のいちばん近い領域と、同じ色の領域の全部(離れた平塗りの部品など。1 つに決めると、領域の番号の付き方で結果が変わる)。
        private void AddNearest(List<int> clicked, UnityEngine.Color color, bool placed) {
            OkLab.RgbToOklab(color.r, color.g, color.b, out float L, out float a, out float b);
            int nearest = NearestRegion(L, a, b, placed);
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
            if (margin != null && _marginFace[seed]) {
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

        /// <summary>
        /// 選んだ領域に囲まれた、より明るく彩度の低い小さな領域を足す(ツヤ)。白へ抜けるツヤは色の平面で素材から離れるので、
        /// 色だけでは同じ素材にならない。囲まれていることを条件にするので、選択の外へは広がらない。小さいものに限るので、
        /// 囲まれた大きな部品(ロゴなど)は足さない。境目のはっきりした小さな白い部品を巻き込まないよう、なだらかにつながるものと
        /// ごく小さいものに限る。足した領域も次の回の「選んだ領域」に数える(ツヤの中の白い芯まで届くように)。
        /// ツヤは布の色に白い光が混ざった色なので、色みの向きも見る(<see cref="OffHighlightLine"/>)。彩度の低さだけで見ると、青紫の布の淡い黄色の縫い目もツヤになる。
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
                    double total = 0.0, touching = 0.0, soft = 0.0, sumL = 0.0, sumC = 0.0, sumA = 0.0, sumB = 0.0;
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
                        sumA += contact * _lab[nb * 3 + 1];
                        sumB += contact * _lab[nb * 3 + 2];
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
                    double off = OffHighlightLine(_lab[r * 3 + 1], _lab[r * 3 + 2], sumA / touching, sumB / touching);
                    if (_lab[r * 3] < sumL / touching) {
                        trace?.Reject(r, MaterialStage.Glint, MaterialReason.GlintDarker, _lab[r * 3], sumL / touching);
                    } else if (Chroma(r) > sumC / touching + GlintChromaMargin) {
                        trace?.Reject(r, MaterialStage.Glint, MaterialReason.GlintChroma, Chroma(r), sumC / touching + GlintChromaMargin);
                    } else if (off > GlintHueMargin) {
                        trace?.Reject(r, MaterialStage.Glint, MaterialReason.GlintHue, off, GlintHueMargin);
                    } else {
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
        /// 余白として扱う領域の印。クリックが余白の上のとき(余白そのものを塗る)と、余白が無い絵では null。位置の無いゾーンでは余白として扱う。
        /// 選んだ素材と同じ色の余白は塗るが、再着色の統計に数えず(<see cref="RegionPaint.Uncounted"/>)、ひとつながりの所をたどるとき(連続領域・色移りの升)は伝わらない。
        /// 違う色の余白は、つまみで広げるときの候補と累積の分母から外す(<see cref="WidenInMaterial"/>)。
        /// 限界: 画像の 4 辺まで届く平らな服は、画素だけでは余白と見分けられず、余白とみなすことがある。塗り残しは出ないが、しわだけが統計に入るので、地が塗り先より明るく塗られうる。
        /// </summary>
        internal bool[] BackgroundToSkip(ColorZone zone, int w, int h)
        {
            if (_background == null) {
                return null;
            }
            int home = SampleRegion(zone, w, h);
            if (home > 0 && _marginFace[home]) {
                return null;
            }
            return _background;
        }

        // つまみで広げるときに足さない領域の印(skipBackground が null なら null)。余白の地と、余白とひと続きの面の中の、押した素材(clicked)でない所。後の方は、余白と同じ白の布のしわかもしれず、
        // 足すと、布の地を残してしわだけを塗る。
        private bool[] SkipWhenWidening(bool[] skipBackground, bool[] clicked) {
            if (skipBackground == null) {
                return null;
            }
            var skip = (bool[])skipBackground.Clone();
            for (int r = 1; r < skip.Length; r++) {
                skip[r] |= _marginFace[r] && !IsWanted(clicked, r);
            }
            return skip;
        }

        // 色み (a, b) の、布の色み (clothA, clothB) と無彩を結ぶ線分からの距離。布の色に白い光が混ざった色は、この線分の上にある。
        private static double OffHighlightLine(double a, double b, double clothA, double clothB) {
            double length = clothA * clothA + clothB * clothB;
            double at = length > 0.0 ? Math.Min(1.0, Math.Max(0.0, (a * clothA + b * clothB) / length)) : 0.0;
            double da = a - at * clothA, db = b - at * clothB;
            return Math.Sqrt(da * da + db * db);
        }
    }
}
