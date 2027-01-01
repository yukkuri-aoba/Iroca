// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // 押した布と同じ色の台紙(部品の後ろに見える、何も描いていない面。RegionMap.Sheet)を、塗らない所。台紙を分けて作った地図(RegionMapSettings.ApartSheet)でだけ働く。
    internal sealed unsafe partial class MaterialMap {
        // 台紙から見分けの付かない所を分けるときの、見える布との境を切る重み(台紙との境・見分けの付かない所どうしの境は 1)。布の側へ寄せるのは、塗り残した穴は、余分に塗った縁より目立つから。
        internal const int SheetClothWeight = 4;
        // 台紙との境のうち、推測で引いた所(RegionMap.GuessedContact)がこの割合より多ければ、台紙ごと塗る。
        internal const float SheetGuessShare = 0.025f;
        // 台紙に載った物のうち、塗る色がこの割合より少ない物は、その色の布とはみない(ほかの色の物の縁・刺しゅうや柄のすき間。ShowsCloth)。
        internal const float SheetObjectShare = 0.2f;
        // 面の形とみる太さの下限(画像の長い辺 / この値。塗り足しの幅の 2 倍)。これより細い物は、線(刺しゅう・柄・縫い目)とみる(ShowsCloth)。
        internal const int SheetFaceShare = 128;
        // 台紙と同じ色の囲まれた面が、塗る布のこの割合より広ければ、台紙の色は布の地の色でもあるとみる(UsesSheetInside)。
        internal const float SheetInsideShare = 0.1f;

        // 領域ごとの、いちばん近い台紙の色との差(台紙が無ければ null)。初めて使うときに 1 度だけ求める。
        private float[] _awayFromSheet;

        /// <summary>台紙を分けていない地図での選び方 chosen に、台紙の画素を持つ領域が入っているか。</summary>
        internal bool PaintsSheet(Unwidened chosen) {
            bool[] sheet = _regions.Sheet;
            for (int r = 1; sheet != null && r < sheet.Length; r++) {
                if (sheet[r] && chosen.Selected[r]) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 台紙を分けた地図での選び方 chosen のゾーンが、台紙を塗らないか。次のときは、台紙も塗る(この地図を使わない): 台紙か、台紙の側に付く所(<see cref="Unwidened.Sheet"/>。
        /// 台紙から目では見分けの付かない所・ほかの部品のぼけ)を押した(その色を足したときも)。台紙が布の地か、布と見分けられない(<see cref="Unwidened.SheetIsCloth"/>)。
        /// </summary>
        internal bool LeavesSheet(Unwidened chosen, ColorZone zone, int w, int h) =>
            !chosen.SheetIsCloth && !Array.Exists(ClickedRegions(zone, w, h), r => r > 0 && chosen.Sheet[r]);

        // 台紙の側を外した選択 selected から見て、台紙が布の地か、布と見分けられないか。次のどれか。台紙はアバターに写らないので、迷うときは、塗り残すより塗る。
        // ・塗る所の過半が、くっきり塗り分けた 1 色の面(平塗りの絵)か、台紙とちょうど同じ色(RegionMap.PlainPixels)。平塗りの絵では、何も描いていないことが台紙の証拠にならない(着物の地は、1 色で画像の端まで続く)。
        //   台紙と同じ色ばかりを塗るなら、台紙を押したのと変わらない。
        // ・台紙との境の過半に、輪郭が無い(台紙の色から 1 階調ずつ続く)。布の地に描いたしわかもしれない。台紙にまったく接していない布(太い枠で囲んだ布など)は、これに当たらない。
        // ・台紙との境に、推測で引いた所が多い(SheetGuessShare)。背景も肌の地の色で塗ってある肌の絵のように、どこまでが布かが描かれていない。推測が外れた所は、アバターで穴になる。
        // ・台紙が押した素材(wanted)と同じ素材で、その色の布が台紙の上に見えていない(ShowsCloth)か、台紙の色が布の中でも使われている(UsesSheetInside)。刺しゅうの地・柄の地が台紙と同じ色の絵で、人が見ても、どこまでが布かを言えない。
        //   台紙が違う素材なら、色の違いで境が見えるので、細い物でも迷わない(白い背景の、金の飾り)。
        private bool MayBeGroundOfCloth(bool[] selected, bool[] wanted) {
            long plain = 0, painted = 0, guessed = 0, vague = 0, border = 0;
            for (int r = 1; r < selected.Length; r++) {
                if (selected[r]) {
                    plain += _regions.PlainPixels[r];
                    painted += _regions.Regions[r].Area;
                    guessed += _regions.GuessedContact[r];
                    vague += _regions.VagueContact[r];
                    border += _regions.SheetContact[r];
                }
            }
            return plain >= (double)RegionMap.MajorityShare * painted || (vague > 0 && vague >= (double)RegionMap.MajorityShare * border) || guessed > SheetGuessShare * (double)border
                || (IsSheetOfMaterial(wanted) && (!ShowsCloth(selected) || UsesSheetInside(selected, wanted)));
        }

        // 台紙の面積の過半が、素材 wanted か。
        private bool IsSheetOfMaterial(bool[] wanted) {
            long all = 0, same = 0;
            for (int r = 1; r < _regions.Sheet.Length; r++) {
                all += _regions.Sheet[r] ? _regions.Regions[r].Area : 0;
                same += _regions.Sheet[r] && IsWanted(wanted, r) ? _regions.Regions[r].Area : 0;
            }
            return same > 0 && same >= (double)RegionMap.MajorityShare * all;
        }

        // 塗る色 selected の布が、台紙に載った物(台紙でない領域のつながり)として見えているか。塗る色の物 = 広さの SheetObjectShare 以上が塗る色の物。それより少ない物の中の塗る色は、ほかの色の物の縁か、刺しゅうや柄のすき間。
        // 塗る色の物が 1 つも無いか、その台紙との境の過半が線(太さが SheetFaceShare より細い物)なら、見えていない(布の上に描いた刺しゅうや柄とみる)。太さ = 広さの 2 倍 / 台紙との境の長さ(帯なら、ちょうど幅になる)。
        private bool ShowsCloth(bool[] selected) {
            double thinnest = Math.Max(_regions.Width, _regions.Height) / (double)SheetFaceShare;
            bool any = false;
            long border = 0, faces = 0;
            var seen = new bool[selected.Length];
            var thing = new List<int>();
            for (int s = 1; s < selected.Length; s++) {
                if (seen[s] || _regions.Sheet[s]) {
                    continue;
                }
                thing.Clear();
                thing.Add(s);
                seen[s] = true;
                long area = 0, edge = 0, own = 0, ownEdge = 0;
                for (int i = 0; i < thing.Count; i++) {
                    int r = thing[i];
                    area += _regions.Regions[r].Area;
                    edge += _regions.SheetContact[r];
                    own += selected[r] ? _regions.Regions[r].Area : 0;
                    ownEdge += selected[r] ? _regions.SheetContact[r] : 0;
                    for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                        int nb = _neighbors[k];
                        if (!seen[nb] && !_regions.Sheet[nb]) {
                            seen[nb] = true;
                            thing.Add(nb);
                        }
                    }
                }
                if (own >= SheetObjectShare * (double)area) {
                    any |= own > 0;
                    border += ownEdge;
                    faces += 2.0 * area >= thinnest * edge ? ownEdge : 0;
                }
            }
            return any && faces >= (double)RegionMap.MajorityShare * border;
        }

        // 素材 wanted の台紙のうち、画像のふちに届かない(囲まれた)面が、塗る布 selected の SheetInsideShare より広いか。
        private bool UsesSheetInside(bool[] selected, bool[] wanted) {
            RegionInfo* table = _regions.Regions;
            long painted = 0, inside = 0;
            for (int r = 1; r < selected.Length; r++) {
                bool enclosed = table[r].MinX > 0 && table[r].MinY > 0 && table[r].MaxX < _regions.Width - 1 && table[r].MaxY < _regions.Height - 1;
                painted += selected[r] ? table[r].Area : 0;
                inside += _regions.Sheet[r] && enclosed && IsWanted(wanted, r) ? table[r].Area : 0;
            }
            return inside > SheetInsideShare * (double)painted;
        }

        // 選んだ領域 selected から外す、台紙と、台紙の側に付く所の印。台紙を分けていない地図では null。
        private bool[] SheetToSkip(bool[] selected) {
            if (_regions.PlainPixels == null) {
                return null;
            }
            var skip = (bool[])_regions.Sheet.Clone();
            DivideFaint(selected, skip);
            SkipBlurOfOthers(selected, skip);
            SkipEdgesOfOthers(selected, skip);
            return skip;
        }

        // 台紙から目では見分けの付かない所(どれかの台紙の色との差が SheetSeenStep 未満)を、台紙の側(塗らない)と布の側(塗る)に分け、台紙の側を skip に足す。
        // どこで分けても、元の絵に無い境ができうるので、新しい境がいちばん短くなるように分ける(BorderCut)。元の絵にもう見えている段は、新しい境に数えない(NewBorder)。
        // 台紙との境は、台紙の色からなだらかに始まる辺(RegionMap.GentleContact)は台紙の側へ、輪郭のある辺は布の側へ引く。
        private void DivideFaint(bool[] selected, bool[] skip) {
            bool[] sheet = _regions.Sheet;
            float[] away = AwayFromSheet();
            bool Faint(int r) => selected[r] && !sheet[r] && away[r] < RegionMap.SheetSeenStep;
            // 台紙に接する、見分けの付かない領域から、なだらかに続く分まで。
            int n = selected.Length;
            var node = new int[n];
            var faint = new List<int> { 0 };
            for (int r = 1; r < n; r++) {
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1] && node[r] == 0 && Faint(r); k++) {
                    if (sheet[_neighbors[k]]) {
                        node[r] = faint.Count;
                        faint.Add(r);
                    }
                }
            }
            for (int i = 1; i < faint.Count; i++) {
                for (int k = _neighborStart[faint[i]]; k < _neighborStart[faint[i] + 1]; k++) {
                    int nb = _neighbors[k];
                    if (node[nb] == 0 && _neighborSoft[k] > 0 && Faint(nb)) {
                        node[nb] = faint.Count;
                        faint.Add(nb);
                    }
                }
            }
            if (faint.Count == 1) {
                return;
            }
            using var scratch = new WorkScratch();
            RegionAdjacency* pairs = _regions.Adjacency;
            int links = 2 * faint.Count;
            for (int k = 0; k < _regions.AdjacencyCount; k++) {
                links += node[pairs[k].A] > 0 || node[pairs[k].B] > 0 ? 1 : 0;
            }
            var cut = new BorderCut(faint.Count - 1, links, scratch);
            for (int i = 1; i < faint.Count; i++) {
                int r = faint[i];
                cut.LinkStart(i, (long)RegionMap.SheetSeenStep * _regions.GentleContact[r]);
                cut.LinkEnd(i, (long)RegionMap.SheetSeenStep * (_regions.SheetContact[r] - _regions.GentleContact[r]));
            }
            for (int k = 0; k < _regions.AdjacencyCount; k++) {
                int a = node[pairs[k].A], b = node[pairs[k].B], other = a > 0 ? pairs[k].B : pairs[k].A;
                if (a > 0 && b > 0) {
                    cut.Link(a, b, NewBorder(pairs[k]));
                } else if (a + b > 0 && !sheet[other] && selected[other]) {
                    cut.LinkEnd(a + b, SheetClothWeight * NewBorder(pairs[k]));
                }
            }
            cut.Solve();
            for (int i = 1; i < faint.Count; i++) {
                skip[faint[i]] = cut.IsStartSide(i);
            }
        }

        // 2 つの領域の片方だけを塗ったときに、新しくできる境の長さ(1/SheetSeenStep 画素の単位)。元の絵で SheetSeenStep 以上の段がある所は、もう境が見えているので 0、段が小さいほど 1 画素に近い。
        private static long NewBorder(in RegionAdjacency pair) => Math.Max(0L, (long)RegionMap.SheetSeenStep * pair.SoftContact - pair.StepSum);

        // 台紙から始まって、塗らない部品へ続くまとまり(その部品の縁のぼけ)を skip に足す。まとまり = なだらかな接触が過半の境でつながる、塗る領域。
        // 台紙との境の過半がなだらかに始まり(輪郭が無い)、反対側の、台紙からもっと離れた色の塗らない領域とも、同じくらいの長さ(短い方が長い方の半分以上)で接し、そのまとまりより小さい物。
        // 境のほとんどが塗らない部品で、台紙とはすき間で触れるだけの所は、ぼけではない(黒い服のくぼみから見える肌など)。
        private void SkipBlurOfOthers(bool[] selected, bool[] skip) {
            int n = selected.Length;
            RegionInfo* table = _regions.Regions;
            float[] away = AwayFromSheet();
            bool Mine(int r) => selected[r] && !skip[r];
            var root = new int[n];
            for (int r = 1; r < n; r++) {
                root[r] = r;
            }
            int Root(int r) {
                while (root[r] != r) {
                    root[r] = root[root[r]];
                    r = root[r];
                }
                return r;
            }
            for (int r = 1; r < n; r++) {
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (nb > r && !skip[r] && !skip[nb] && Mine(r) == Mine(nb) && _neighborSoft[k] >= (double)RegionMap.MajorityShare * _neighborContact[k]) {
                        int a = Root(r), b = Root(nb);
                        root[Math.Max(a, b)] = Math.Min(a, b);
                    }
                }
            }
            // まとまりごとの、広さ・台紙(とその側に付く所)との境の長さと、そのうちなだらかに始まる長さ・反対側の塗らない領域との境の長さと、そのまとまりの広さ。
            long[] area = new long[n], border = new long[n], gentle = new long[n], beyond = new long[n], behind = new long[n];
            for (int r = 1; r < n; r++) {
                area[Root(r)] += table[r].Area;
                if (Mine(r)) {
                    border[Root(r)] += _regions.SheetContact[r];
                    gentle[Root(r)] += _regions.GentleContact[r];
                }
            }
            int[] part = PartsBehind(selected, skip, away);
            var counted = new HashSet<(int, int)>();
            RegionAdjacency* pairs = _regions.Adjacency;
            for (int k = 0; k < _regions.AdjacencyCount; k++) {
                (int r, int nb) = Mine(pairs[k].A) && !(Mine(pairs[k].B) && away[pairs[k].A] > away[pairs[k].B]) ? (pairs[k].A, pairs[k].B) : (pairs[k].B, pairs[k].A);
                int own = Root(r);
                if (!Mine(r) || _regions.Sheet[nb] || Root(nb) == own) {
                    continue;       // 台紙との境は、SheetContact で数えた
                }
                if (skip[nb]) {
                    border[own] += pairs[k].Contact;
                    gentle[own] += pairs[k].UnseenContact;
                } else if (part[nb] > 0 && away[nb] > away[r]) {
                    beyond[own] += pairs[k].Contact;
                    behind[own] += counted.Add((own, Root(part[nb]))) ? area[Root(part[nb])] : 0;
                }
            }
            bool IsBlur(int g) => gentle[g] > 0 && gentle[g] >= (double)RegionMap.MajorityShare * border[g] && IsAlike(border[g], beyond[g]) && area[g] < behind[g];
            var blur = new List<int>();
            for (int r = 1; r < n; r++) {
                if (Mine(r) && IsBlur(Root(r))) {
                    blur.Add(r);
                }
            }
            foreach (int r in blur) {
                skip[r] = true;
            }
        }

        // 2 つの長さが同じくらいか(短い方が長い方の半分以上)。
        private static bool IsAlike(long a, long b) => Math.Min(a, b) >= (double)RegionMap.MajorityShare * Math.Max(a, b);

        // 領域ごとの、その所の、または、その先の(台紙から色がもっと離れていく側の)、塗らない部品の領域。塗らない領域は、芯があればそれ自身。
        // 芯の無い領域(アンチエイリアスの縁。塗る側に入った物も)は、もっと離れた色の、いちばん長く接する隣の先。無ければ、塗らない領域はそれ自身、塗る領域は 0。
        private int[] PartsBehind(bool[] selected, bool[] skip, float[] away) {
            RegionInfo* table = _regions.Regions;
            int[] part = new int[selected.Length], order = new int[selected.Length];
            for (int r = 1; r < part.Length; r++) {
                order[r] = r;
                part[r] = selected[r] || skip[r] ? 0 : r;
            }
            Array.Sort(order, (a, b) => away[a] != away[b] ? away[b].CompareTo(away[a]) : a.CompareTo(b));
            foreach (int r in order) {
                if (r == 0 || skip[r] || table[r].HasCore) {
                    continue;
                }
                int longest = 0;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    if (away[nb] > away[r] && part[nb] > 0 && _neighborContact[k] > longest) {
                        (part[r], longest) = (part[nb], _neighborContact[k]);
                    }
                }
            }
            return part;
        }

        // 台紙と、塗らない部品の間の細い縁(アンチエイリアス・急なぼけ)を skip に足す。縁 = 台紙から部品へ、色がだんだん離れていく、芯の無い(幅 2 画素以下の)領域の並びのうち、
        // 台紙の側と部品の側に、同じくらいの長さ(短い方が長い方の半分以上)で接していて、それが境の過半を占める物。先だけが台紙に触れる白い縫い目やツヤ・塗る布の中の線は、縁ではない。
        private void SkipEdgesOfOthers(bool[] selected, bool[] skip) {
            int n = selected.Length;
            float[] away = AwayFromSheet();
            var thin = new List<int>();
            var isThin = new bool[n];
            for (int r = 1; r < n; r++) {
                if (selected[r] && !skip[r] && !_regions.Regions[r].HasCore) {
                    thin.Add(r);
                    isThin[r] = true;
                }
            }
            // 台紙の側・部品の側と接する長さ。間に並ぶ細い領域は、その領域自身が台紙(部品)の側と接する長さまでを、その側に数える。色の順に見るので、1 度ずつでよい。
            thin.Sort((a, b) => away[a] != away[b] ? away[a].CompareTo(away[b]) : a.CompareTo(b));
            long[] toSheet = new long[n], toPart = new long[n];
            for (int i = 0; i < thin.Count; i++) {
                int r = thin[i];
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    toSheet[r] += skip[nb] ? _neighborContact[k] : isThin[nb] && away[nb] < away[r] ? Math.Min(_neighborContact[k], toSheet[nb]) : 0;
                }
            }
            for (int i = thin.Count - 1; i >= 0; i--) {
                int r = thin[i];
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int nb = _neighbors[k];
                    toPart[r] += !(away[nb] > away[r]) ? 0 : isThin[nb] ? Math.Min(_neighborContact[k], toPart[nb]) : !selected[nb] && !skip[nb] ? _neighborContact[k] : 0;
                }
            }
            foreach (int r in thin) {
                long around = 0;
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    around += _neighborContact[k];
                }
                skip[r] = toSheet[r] + toPart[r] >= (double)RegionMap.MajorityShare * around && IsAlike(toSheet[r], toPart[r]);
            }
        }

        // 選択 selected から外す所 skip(null 可)のうち、塗った所のまわりに塗り足す台紙(SheetPaddingStage)の印。無ければ null。押した素材(wanted)と同じ素材の台紙と、台紙から目では見分けの付かない所。
        // 部品と違う色の台紙には塗り足さない(作者も、部品のまわりの塗り足しとしては使っていない)。ほかの部品のぼけと縁も除く。
        private bool[] BareSheet(bool[] skip, bool[] selected, bool[] wanted) {
            float[] away = AwayFromSheet();
            bool[] bare = null;
            for (int r = 1; skip != null && r < skip.Length; r++) {
                if (skip[r] && selected[r] && (_regions.Sheet[r] ? IsWanted(wanted, r) : away[r] < RegionMap.SheetSeenStep)) {
                    bare ??= new bool[skip.Length];
                    bare[r] = true;
                }
            }
            return bare;
        }

        // 領域ごとの、平均の色の、いちばん近い台紙の色との差(いちばん離れた成分)。台紙が無ければ null。
        private float[] AwayFromSheet() {
            float[] away = System.Threading.Volatile.Read(ref _awayFromSheet);
            if (away != null || _regions.SheetTones == null) {
                return away;
            }
            RegionInfo* table = _regions.Regions;
            away = new float[_regions.RegionCount + 1];
            for (int r = 1; r < away.Length; r++) {
                away[r] = float.MaxValue;
                foreach (int tone in _regions.SheetTones) {
                    away[r] = Math.Min(away[r], Apart(table[r], new RegionInfo { R = tone & 255, G = (tone >> 8) & 255, B = tone >> 16 }));
                }
            }
            System.Threading.Volatile.Write(ref _awayFromSheet, away);
            return away;
        }

        // 印 skip(null 可)の付いた領域を、選択と、ツヤの印から外す。
        private static void Drop(bool[] skip, bool[] selected, bool[] glintDecisive, bool[] glints, MaterialTrace trace) {
            for (int r = 1; skip != null && r < selected.Length; r++) {
                if (skip[r] && selected[r]) {
                    selected[r] = false;
                    trace?.Drop(r, MaterialStage.Sheet, MaterialReason.SheetSkipped);
                    if (glints != null) {
                        glintDecisive[r] = glints[r] = false;
                    }
                }
            }
        }
    }
}
