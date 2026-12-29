// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    // ZoneAutoTuner: 漏れの確かめの後の「線の段」。外すと決めた部品の中の、サンプルと同じ色相で描かれた淡い線を「ここも塗る」で戻す。
    //
    // 【解決する問題】漏れの確かめ(ZoneAutoTuner.Leak.cs)は、別の部品へ漏れたと判定した部品を丸ごと「塗らない」にする。その部品の
    // 中に、サンプルと同じ色相の淡い線(白い服の脇の線・裾の縫い目など)が描かれていると、線も塗られずに元の色で残る
    // (dev_safe の _spike/pale_part_blotch_2026-11-29 の lines2_notes.md・lines3_notes.md)。
    //
    // 【流れ】(1) FindLeakLineCandidates: 外す部品 D(P2 ∖ 証拠)ごとに、調整後のゾーンのハイライト候補(highlightPot > 0)のうち
    // 漏れの塊を探した選択に入っていない画素 T' の 8 近傍の連結成分(LeakMinBlobArea 以上)を求め、縁の見分けられない割合の小さい順に
    // 1 部品 LeakMaxBlobs 個まで(合計は 2 × LeakMaxBlobs まで)、成分のいちばん深い点を問い合わせ点にする → (2) 呼び出し側が点ごとに細かい提案 Pf を取る →
    // (3) JudgeLeakLines: 次を全部満たす提案を通し、Pf ∩ D(外す部品の中)と、そこから線のインクの模型で広げた所(GrowLineInk。Pf のうち D の外は線のインクの所だけ。
    // ZoneAutoTuner.LeakLinesGrow.cs)を含める範囲にする:
    //   - 多数決: Pf の半分以上が T'(どれかの外す部品の)。
    //   - くっきり: 成分の縁のまたぎ(縁の組を 1 画素ずつ外へ離して比べる)で見分けられない組が半分未満(ぼかし・陰を落とす)。
    //   - 小ささ: |Pf ∩ D| が D の半分未満(部品そのものを返した提案を落とす)。
    // 新しい定数は無い(多数決・半分と、漏れの確かめの LeakMinBlobArea・LeakMaxBlobs・EvCutSeamDeltaE を使う)。
    //
    // 【画素の並び】ZoneAutoTuner.Leak.cs と同じ(w*h 要素、添字 y*w + x、行 0 = 画像の下端)。
    internal static unsafe partial class ZoneAutoTuner {
        /// <summary>線の段で問い合わせる成分 1 つ(<see cref="FindLeakLineCandidates"/>)。</summary>
        internal struct LeakLineCand {
            /// <summary>問い合わせ点(成分の中で外までのユークリッド距離が最大の画素。同じなら添字の小さい方)。</summary>
            public int X, Y;
            /// <summary>成分の画素数(8 近傍の連結)。</summary>
            public int Area;
            /// <summary>縁の組の数(成分の画素と、画像の中の成分の外の 4 近傍の組)と、そのうち入力の色の差が EvCutSeamDeltaE 未満の組の数。</summary>
            public int Outline, SeamPairs;
            /// <summary>縁の組を「またいで」比べたとき(内側は 1 つ内、外側は 1 つ外の画素)の見分けられない組の数。</summary>
            public int SeamPairsX;
            /// <summary>成分の属する外す部品(漏れの塊の番号。提案の並び)。</summary>
            public int Part;
        }

        /// <summary>線の段の候補 1 つの判定の結果(<see cref="JudgeLeakLines"/> の outcomes。判断の記録用)。</summary>
        internal enum LeakLineResult : byte {
            /// <summary>通った(含める範囲にした)。</summary>
            Passed,
            /// <summary>細かい提案が来なかった。</summary>
            NoProposal,
            /// <summary>提案が背景まで広がった。</summary>
            Flood,
            /// <summary>属する部品の提案が無い。</summary>
            NoPart,
            /// <summary>多数決で落ちた(提案の半分以上が T' でない)。</summary>
            Majority,
            /// <summary>くっきりしていない(またいで見分けられない組が縁の組の半分以上)。</summary>
            Blurry,
            /// <summary>大きすぎる(提案が部品 D の半分以上)。</summary>
            TooLarge,
        }

        /// <summary>線の段の候補 1 つの判定の結果と材料(数えていない値は -1)。</summary>
        internal struct LeakLineOutcome {
            public LeakLineResult Result;
            /// <summary>|Pf| と |Pf ∩ T'|(多数決)。</summary>
            public long ProposalPixels, ProposalInT;
            /// <summary>|D| と |Pf ∩ D|(小ささ。D = 部品の提案 ∖ 証拠)。</summary>
            public long PartPixels, ProposalInPart;
        }

        /// <summary>
        /// 外すと判定した部品ごとに T' の成分を求め、問い合わせる成分を返す(ファイルの冒頭の説明の (1))。
        /// T' = 部品の提案 ∧ ¬証拠 ∧ ¬選択 ∧ 調整後のゾーンのハイライト候補(highlightPot &gt; 0)。<paramref name="tOut"/>(w*h 要素。全画素を書く)に
        /// 外す部品すべての T' の和を書く。成分は面積 <see cref="LeakMinBlobArea"/> 以上のもので、部品ごとに縁の見分けられない割合
        /// (SeamPairs / Outline)の小さい順(同じなら面積の大きい順、同じなら最初の画素の添字の小さい順)に最大 <see cref="LeakMaxBlobs"/> 個。
        /// 合計は 2 × <see cref="LeakMaxBlobs"/> まで(部品ごとに確かめる順の候補を 1 つずつ順に取る)。並びは部品の順。無ければ空の配列。
        /// </summary>
        /// <param name="selected">漏れの塊を探した選択(w*h 要素)。</param>
        /// <param name="tuned">導いた値を当てた後のゾーン。</param>
        /// <param name="proposals">塊ごとの自動の提案(<see cref="JudgeLeaks"/> に渡したもの)。</param>
        /// <param name="verdicts"><see cref="JudgeLeaks"/> の判定(proposals と同じ並び)。</param>
        internal static LeakLineCand[] FindLeakLineCandidates(Color32* pixels, bool* evidence, bool* selected, ColorZone tuned,
            LeakProposal[] proposals, LeakVerdict[] verdicts, int w, int h, bool* tOut, CancellationToken ct = default) {
            int len = CheckLeakArgs(selected, evidence, w, h);
            if (pixels == null) {
                throw new ArgumentNullException(nameof(pixels));
            }
            if (tuned == null) {
                throw new ArgumentNullException(nameof(tuned));
            }
            if (proposals == null || verdicts == null || verdicts.Length != proposals.Length) {
                throw new ArgumentException("verdicts の長さが proposals と違います", nameof(verdicts));
            }
            if (tOut == null) {
                throw new ArgumentNullException(nameof(tOut));
            }
            new Span<bool>(tOut, len).Clear();
            var po = CoreParallelism.Options(ct);
            var matcher = new ColorZone.Matcher(tuned);
            // 部品ごとの候補(各 LeakMaxBlobs 個まで、部品の中は確かめる順)。T' は全部の部品で求める(多数決の土台)。
            var perPart = new System.Collections.Generic.List<System.Collections.Generic.List<LeakLineCand>>();
            for (int b = 0; b < proposals.Length; b++) {
                ct.ThrowIfCancellationRequested();
                bool* p2 = proposals[b].Mask;
                if (verdicts[b].Decision != LeakDecision.Exclude || p2 == null) {
                    continue;
                }
                if (!MaskRegionEdit.RegionBounds(p2, w, h, out int bx0, out int by0, out int bx1, out int by1)) {
                    continue;
                }
                var part = new System.Collections.Generic.List<LeakLineCand>();
                AddPartLineCandidates(pixels, evidence, selected, matcher, p2, b, w, h, bx0, by0, bx1 - bx0, by1 - by0, tOut,
                    po, ct, part);
                perPart.Add(part);
            }
            // 問い合わせの合計は、漏れの確かめが確かめる塊の上限と同じ 2 × LeakMaxBlobs まで。部品ごとに確かめる順の候補を
            // 1 つずつ順に取る(部品が 2 つまでなら全部。3 つなら 4 個ずつ)。並びは部品の順、部品の中は確かめる順のまま。
            var take = new int[perPart.Count];
            int total = 0, cap = 2 * LeakMaxBlobs;
            for (bool more = true; more && total < cap;) {
                more = false;
                for (int p = 0; p < perPart.Count && total < cap; p++) {
                    if (take[p] < perPart[p].Count) {
                        take[p]++;
                        total++;
                        more = true;
                    }
                }
            }
            var cands = new System.Collections.Generic.List<LeakLineCand>(total);
            for (int p = 0; p < perPart.Count; p++) {
                cands.AddRange(perPart[p].GetRange(0, take[p]));
            }
            return cands.ToArray();
        }

        // 部品 1 つ(外接矩形 bx0, by0, bw × bh)の T' の成分から、問い合わせる成分を cands の後ろへ足す。
        private static void AddPartLineCandidates(Color32* pixels, bool* evidence, bool* selected, ColorZone.Matcher matcher,
            bool* p2, int part, int w, int h, int bx0, int by0, int bw, int bh, bool* tOut, ParallelOptions po,
            CancellationToken ct, System.Collections.Generic.List<LeakLineCand> cands) {
            int n = checked(bw * bh);
            using var scratch = new WorkScratch();
            // この部品の T'(矩形の中の並び)。和は tOut へ。
            bool* tb = scratch.Bool(n, clear: false);
            for (int y = 0; y < bh; y++) {
                if ((y & 255) == 0) {
                    ct.ThrowIfCancellationRequested();
                }
                int gy = y + by0;
                for (int x = 0; x < bw; x++) {
                    int gx = x + bx0;
                    int i = gy * w + gx;
                    bool on = false;
                    if (p2[i] && !evidence[i] && !selected[i]) {
                        Color c = pixels[i];
                        FloatOps.RgbToHsv(c, out float ph, out float ps, out float pv);
                        matcher.GetMatchScoresPrecomputedHSV(ph, ps, pv, c, gx, gy, w, h, out _, out float pot, out _);
                        on = pot > 0f;
                    }
                    tb[y * bw + x] = on;
                    if (on) {
                        tOut[i] = true;
                    }
                }
            }
            // 8 近傍の連結は、run の右端を 1 つ伸ばして 4 近傍のラベル付けに渡す(FindLeakBlobs と同じ)。X1 は実際の右端 + 1。
            var runs = RunLabeler.Label(bh, (r, rx0, rx1) => {
                bool* row = tb + (long)r * bw;
                int cnt = 0, x = 0;
                while (x < bw) {
                    if (!row[x]) {
                        x++;
                        continue;
                    }
                    int s = x;
                    while (x < bw && row[x]) {
                        x++;
                    }
                    if (rx0 != null) {
                        rx0[cnt] = s;
                        rx1[cnt] = x;
                    }
                    cnt++;
                }
                return cnt;
            }, po, ct, withRows: true);
            try {
                if (runs.Count == 0) {
                    return;
                }
                int* comp = scratch.Int(runs.Count, false);
                int nComp = RunLabeler.NumberComponents(runs, comp);
                long* area = scratch.Long(nComp, true);
                for (int k = 0; k < runs.Count; k++) {
                    area[comp[k]] += runs.X1[k] - runs.X0[k];
                }
                // 成分の番号 + 1 の格子(0 = 成分の外)。縁の組の内外を見る。
                int* lab = scratch.Int(n, true);
                for (int k = 0; k < runs.Count; k++) {
                    int* row = lab + (long)runs.Y[k] * bw;
                    for (int x = runs.X0[k], end = runs.X1[k]; x < end; x++) {
                        row[x] = comp[k] + 1;
                    }
                }
                long* outline = scratch.Long(nComp, true), seam = scratch.Long(nComp, true), seamX = scratch.Long(nComp, true);
                CountLineOutlines(runs, comp, area, lab, pixels, w, h, bx0, by0, bw, bh, outline, seam, seamX);
                // 縁の見分けられない割合の小さい順(同じなら面積の大きい順、同じなら成分の番号の順)に最大 LeakMaxBlobs 個。
                bool Before(int a, int c) {
                    long lhs = seam[a] * Math.Max(1L, outline[c]), rhs = seam[c] * Math.Max(1L, outline[a]);
                    if (lhs != rhs) {
                        return lhs < rhs;
                    }
                    return area[a] > area[c];
                }
                var pick = new int[LeakMaxBlobs];
                int nPick = 0;
                for (int c = 0; c < nComp; c++) {
                    if (area[c] < LeakMinBlobArea) {
                        continue;
                    }
                    int at = nPick;
                    while (at > 0 && Before(c, pick[at - 1])) {
                        at--;
                    }
                    if (at >= LeakMaxBlobs) {
                        continue;
                    }
                    for (int j = Math.Min(nPick, LeakMaxBlobs - 1); j > at; j--) {
                        pick[j] = pick[j - 1];
                    }
                    pick[at] = c;
                    nPick = Math.Min(nPick + 1, LeakMaxBlobs);
                }
                for (int p = 0; p < nPick; p++) {
                    ct.ThrowIfCancellationRequested();
                    int c = pick[p];
                    DeepestPoint(runs, comp, c, bw, po, out int dx, out int dy, out _);
                    cands.Add(new LeakLineCand {
                        X = dx + bx0, Y = dy + by0, Area = (int)area[c], Outline = (int)outline[c], SeamPairs = (int)seam[c],
                        SeamPairsX = (int)seamX[c], Part = part,
                    });
                }
            } finally {
                runs.Dispose();
            }
        }

        // 資格のある成分(面積が下限以上)ごとに、縁の組の数・そのうち見分けられない組の数・またいで見分けられない組の数を数える。
        // 縁の組 = 成分の画素 i と、画像の中で成分の外の 4 近傍 j の組。またぎ = i の 1 つ内側(成分の中なら。外なら i)と j の 1 つ外側
        // (画像の中で成分の外なら。そうでなければ j)を比べる。成分の外は矩形の外を含む。runs の右端(X1)は実際の右端 + 1。
        private static void CountLineOutlines(in RunLabels runs, int* comp, long* area, int* lab, Color32* pixels, int w, int h,
            int bx0, int by0, int bw, int bh, long* outline, long* seam, long* seamX) {
            float seam2 = EvCutSeamDeltaE * EvCutSeamDeltaE;
            for (int k = 0; k < runs.Count; k++) {
                int c = comp[k];
                if (area[c] < LeakMinBlobArea) {
                    continue;
                }
                int ly = runs.Y[k];
                int gy = ly + by0;
                for (int lx = runs.X0[k], end = runs.X1[k]; lx < end; lx++) {
                    int gx = lx + bx0;
                    int i = gy * w + gx;
                    for (int d = 0; d < 4; d++) {
                        int ddx = d == 0 ? -1 : d == 1 ? 1 : 0, ddy = d == 2 ? -1 : d == 3 ? 1 : 0;
                        int xx = gx + ddx, yy = gy + ddy;
                        if (xx < 0 || yy < 0 || xx >= w || yy >= h) {
                            continue;
                        }
                        if (InLineComp(lab, bx0, by0, bw, bh, xx, yy, c)) {
                            continue;
                        }
                        int j = yy * w + xx;
                        outline[c]++;
                        if (OkLabDist2(pixels[i], pixels[j]) < seam2) {
                            seam[c]++;
                        }
                        int ix = gx - ddx, iy = gy - ddy;
                        int ii = ix >= 0 && iy >= 0 && ix < w && iy < h && InLineComp(lab, bx0, by0, bw, bh, ix, iy, c)
                            ? iy * w + ix : i;
                        int ox = xx + ddx, oy = yy + ddy;
                        int jj = ox >= 0 && oy >= 0 && ox < w && oy < h && !InLineComp(lab, bx0, by0, bw, bh, ox, oy, c)
                            ? oy * w + ox : j;
                        if (OkLabDist2(pixels[ii], pixels[jj]) < seam2) {
                            seamX[c]++;
                        }
                    }
                }
            }
        }

        // 画素 (x, y)(画像の座標)が成分 c に入るか(矩形の外は入らない)。
        private static bool InLineComp(int* lab, int bx0, int by0, int bw, int bh, int x, int y, int c) {
            int lx = x - bx0, ly = y - by0;
            return lx >= 0 && ly >= 0 && lx < bw && ly < bh && lab[ly * bw + lx] == c + 1;
        }

        // 2 つの画素の OkLab の差の 2 乗。
        private static float OkLabDist2(Color32 a, Color32 b) {
            OkLab.RgbToOklab(a.r, a.g, a.b, out float aL, out float aa, out float ab);
            OkLab.RgbToOklab(b.r, b.g, b.b, out float bL, out float ba, out float bb);
            float dL = (float)(aL - bL), da = (float)(aa - ba), db = (float)(ab - bb);
            return (float)((float)((float)(dL * dL) + (float)(da * da)) + (float)(db * db));
        }

        /// <summary>
        /// 線の段の判定(ファイルの冒頭の説明の (3))。問い合わせた成分ごとの細かい提案(<paramref name="fine"/>。cands と同じ並び)のうち、
        /// 多数決・くっきり・小ささを全部満たすものを通し、Pf ∩ D(D = 部品の提案 ∖ 証拠)と <see cref="GrowLineInk"/> で広げた所(D の外は Pf のうち線のインクの所だけ)を
        /// <paramref name="includeOut"/>(w*h 要素。全画素を書く。true = 含める)へ書く。戻り値は含める画素数。
        /// 提案が無い・空・背景まで広がった成分は通さない。
        /// </summary>
        /// <param name="t"><see cref="FindLeakLineCandidates"/> の tOut(外す部品すべての T' の和)。</param>
        /// <param name="coarse">塊ごとの自動の提案(cands の Part で引く。D = 提案 ∖ 証拠)。</param>
        /// <param name="tuned">導いた値を当てた後のゾーン(広げるときのハイライト候補)。</param>
        /// <param name="passed">通った提案の数。</param>
        /// <param name="outcomes">候補ごとの結果と材料を書く先(cands と同じ長さ。null なら書かない。判断の記録用で、判定には効かない)。</param>
        internal static int JudgeLeakLines(Color32* pixels, bool* evidence, bool* t, ColorZone tuned, LeakProposal[] coarse,
            LeakLineCand[] cands, LeakProposal[] fine, int w, int h, bool* includeOut, out int passed, CancellationToken ct = default,
            LeakLineOutcome[] outcomes = null) {
            int len = CheckLeakArgs(t, evidence, w, h);
            if (pixels == null) {
                throw new ArgumentNullException(nameof(pixels));
            }
            if (cands == null || fine == null || fine.Length != cands.Length) {
                throw new ArgumentException("fine の長さが cands と違います", nameof(fine));
            }
            if (coarse == null) {
                throw new ArgumentNullException(nameof(coarse));
            }
            if (includeOut == null) {
                throw new ArgumentNullException(nameof(includeOut));
            }
            if (outcomes != null && outcomes.Length != cands.Length) {
                throw new ArgumentException("outcomes の長さが cands と違います", nameof(outcomes));
            }
            new Span<bool>(includeOut, len).Clear();
            passed = 0;
            for (int k = 0; k < fine.Length; k++) {
                ct.ThrowIfCancellationRequested();
                var f = fine[k];
                var cc = cands[k];
                var oc = new LeakLineOutcome { ProposalPixels = -1, ProposalInT = -1, PartPixels = -1, ProposalInPart = -1 };
                if (f.Mask == null || f.Flood || cc.Part < 0 || cc.Part >= coarse.Length) {
                    if (outcomes != null) {
                        oc.Result = f.Mask == null ? LeakLineResult.NoProposal : f.Flood ? LeakLineResult.Flood : LeakLineResult.NoPart;
                        outcomes[k] = oc;
                    }
                    continue;
                }
                bool* p2 = coarse[cc.Part].Mask;
                if (p2 == null) {
                    if (outcomes != null) {
                        oc.Result = LeakLineResult.NoPart;
                        outcomes[k] = oc;
                    }
                    continue;
                }
                // 多数決: |Pf ∩ T'| × 2 ≥ |Pf|。
                CountMaskAnd(f.Mask, t, w, h, out long n, out long nt);
                oc.ProposalPixels = n;
                oc.ProposalInT = nt;
                if (n == 0 || 2 * nt < n) {
                    if (outcomes != null) {
                        oc.Result = LeakLineResult.Majority;
                        outcomes[k] = oc;
                    }
                    continue;
                }
                // くっきり: またいで見分けられない組が縁の組の半分未満。
                if (2L * cc.SeamPairsX >= cc.Outline) {
                    if (outcomes != null) {
                        oc.Result = LeakLineResult.Blurry;
                        outcomes[k] = oc;
                    }
                    continue;
                }
                // 小ささ: |Pf ∩ D| × 2 < |D|(D = 部品の提案 ∖ 証拠)。
                CountPartAndProposal(p2, evidence, f.Mask, w, h, out long nD, out long nPD);
                oc.PartPixels = nD;
                oc.ProposalInPart = nPD;
                if (2 * nPD >= nD) {
                    if (outcomes != null) {
                        oc.Result = LeakLineResult.TooLarge;
                        outcomes[k] = oc;
                    }
                    continue;
                }
                if (outcomes != null) {
                    oc.Result = LeakLineResult.Passed;
                    outcomes[k] = oc;
                }
                passed++;
                if (MaskRegionEdit.RegionBounds(f.Mask, w, h, out int fx0, out int fy0, out int fx1, out int fy1)) {
                    for (int y = fy0; y < fy1; y++) {
                        for (int x = fx0; x < fx1; x++) {
                            int i = y * w + x;
                            if (f.Mask[i] && p2[i] && !evidence[i]) {
                                includeOut[i] = true;
                            }
                        }
                    }
                }
                GrowLineInk(pixels, p2, evidence, f.Mask, tuned, w, h, includeOut, ct);
            }
            return (int)CountTrue(includeOut, w, h, CoreParallelism.Options(ct));
        }

        // |mask| と |mask ∩ other|(mask の外接矩形の中だけを見る。矩形の外に mask の画素は無い)。
        private static void CountMaskAnd(bool* mask, bool* other, int w, int h, out long count, out long countBoth) {
            count = 0;
            countBoth = 0;
            if (!MaskRegionEdit.RegionBounds(mask, w, h, out int x0, out int y0, out int x1, out int y1)) {
                return;
            }
            for (int y = y0; y < y1; y++) {
                for (int x = x0; x < x1; x++) {
                    int i = y * w + x;
                    if (mask[i]) {
                        count++;
                        if (other[i]) {
                            countBoth++;
                        }
                    }
                }
            }
        }

        // |D| と |D ∩ proposal|(D = part ∖ 証拠。part の外接矩形の中だけを見る)。
        private static void CountPartAndProposal(bool* part, bool* evidence, bool* proposal, int w, int h,
            out long nD, out long nBoth) {
            nD = 0;
            nBoth = 0;
            if (!MaskRegionEdit.RegionBounds(part, w, h, out int x0, out int y0, out int x1, out int y1)) {
                return;
            }
            for (int y = y0; y < y1; y++) {
                for (int x = x0; x < x1; x++) {
                    int i = y * w + x;
                    if (part[i] && !evidence[i]) {
                        nD++;
                        if (proposal[i]) {
                            nBoth++;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 外す範囲から含める範囲を除く(<paramref name="exclude"/>[i] &amp;&amp;= !<paramref name="include"/>[i])。外す範囲に残った画素数を返す。
        /// 画素ごとに独立なので、どう分けても中身は同じ。
        /// </summary>
        internal static int SubtractInclusion(bool* exclude, bool* include, int w, int h) {
            long total = 0;
            object gate = new object();
            Parallel.For(0, h, CoreParallelism.Options(), () => 0L, (y, _, local) => {
                long row = (long)y * w;
                for (int x = 0; x < w; x++) {
                    long i = row + x;
                    if (include[i]) {
                        exclude[i] = false;
                    } else if (exclude[i]) {
                        local++;
                    }
                }
                return local;
            }, local => {
                lock (gate) {
                    total += local;
                }
            });
            return (int)total;
        }
    }
}
