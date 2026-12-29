// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using UnityEngine;

namespace Iroca {
    // ZoneAutoTuner: 線の段の「線のインクの模型」(ZoneAutoTuner.LeakLines.cs の (3) で通った提案から広げる)。
    //
    // 【解決する問題】通った提案 Pf は線の一部(提案の切れ目まで)しか返さないことがあり、裾の縫い目のように陰と地続きの線は
    // 成分にすらならない。Pf の色の範囲へ広げると陰まで広く含まれた(lines2_notes.md の段 8)。そこで、部品の地の色と線の芯の色を結ぶ
    // 向きへの射影(どれだけ「線のインク」か)で測り、芯と同じ濃さ以上の細い所だけを足す(lines3_notes.md の段 11〜13)。
    //
    // 【模型】D = 部品の提案 ∖ 証拠、種 = Pf ∧ D。D には漏れの塊を探した選択に入っていた画素も入れる(意図どおり)。線は外す前に
    // 一部が選ばれていることがあり、選ばれていない画素(T')だけを土台にすると、選ばれていた所で線が途切れる。
    //   地 g = D の中でいちばん多い RGB(同数なら詰めた値 r<<16|g<<8|b の小さい方)。
    //   芯 = 種のうち、種の外(矩形の外を含む)までのユークリッド距離が最大の距離の半分以上の画素。c = 芯の OkLab の成分ごとの中央値。
    //   t(p) = <c(p) − g, c − g> / |c − g|²(OkLab)。λ = 芯の t の中央値。w = 種の太さ(最大の距離 × 2)。
    //   広げる土台 U = (D ∪ Pf) ∖ 証拠(Pf のうち D の外へはみ出た線の端も、線のインクの所なら入れる。はみ出しは部品の提案の縁のずれ)。
    //   G1: U ∧ t ≥ λ。 G2: 調整後のゾーンのハイライト候補(highlightPot > 0)だけ(別の色の線を落とす)。
    //   G3: 半径 w の円板の opening に入る所を引く(陰の芯・広いセル影・勾配の広い所を落とす)。
    //   G4: 外接矩形の長い辺が w より短い連結成分(8 近傍)を落とす(粒・切れ端)。
    //   最後に残りを 8 近傍で 1 画素広げ(U の中だけ)、種と一緒に含める。D の外の Pf の画素は G1〜G4 と縁の 1 画素を満たす所だけで、
    //   提案に紛れた隣の部品の色の画素は入らない。地 g・芯・λ・w は D の中の種から決める。
    // 新しい定数は無い(中央値・半分・2 倍と、部品・種から測った量だけ)。距離は厳密なユークリッド距離の 2 乗(列ごとの 1 次元の
    // 距離 → 行ごとに放物線の下側の包絡。DeepestPoint と同じ Felzenszwalb & Huttenlocher)。
    // 既知の弱点(直していない): むらのある線は中央値より薄い所が落ちる・線と同じ濃さの陰の上を通る線は G3 で削られる・縫い目に接して
    // 深まる陰が一緒に入る(lines3_notes.md の段 13)。
    //
    // 【メモリ】作業配列は D と U の外接矩形の大きさで、作業配列のプールから借りて返す(D の格子に bool 1 つ・int 1 つ、U の格子に bool 2 つ・int 1 つ)。
    // 地の最頻の色は D の画素の色を基数ソートで並べて数える(D の画素数の int 2 本)。
    internal static unsafe partial class ZoneAutoTuner {
        /// <summary>
        /// 線のインクの模型で広げる(ファイルの冒頭の説明)。D = <paramref name="part"/> ∧ ¬証拠、種 = <paramref name="seedProposal"/> ∧ D。
        /// 含める画素(U = (D ∪ 提案) ∖ 証拠 の中)を <paramref name="includeOut"/> へ足し(消さない)、新しく立てた画素数を返す。並びは ZoneAutoTuner.Leak.cs と同じ。
        /// </summary>
        /// <param name="tuned">導いた値を当てた後のゾーン(G2 のハイライト候補)。</param>
        internal static int GrowLineInk(Color32* pixels, bool* part, bool* evidence, bool* seedProposal, ColorZone tuned,
            int w, int h, bool* includeOut, CancellationToken ct = default) {
            if (pixels == null) {
                throw new ArgumentNullException(nameof(pixels));
            }
            if (part == null) {
                throw new ArgumentNullException(nameof(part));
            }
            if (evidence == null) {
                throw new ArgumentNullException(nameof(evidence));
            }
            if (seedProposal == null) {
                throw new ArgumentNullException(nameof(seedProposal));
            }
            if (includeOut == null) {
                throw new ArgumentNullException(nameof(includeOut));
            }
            if (tuned == null) {
                throw new ArgumentNullException(nameof(tuned));
            }
            // D の外接矩形(含む端)
            if (!MaskRegionEdit.RegionBounds(part, w, h, out int px0, out int py0, out int px1, out int py1)) {
                return 0;
            }
            int x0 = px1, y0 = py1, x1 = -1, y1 = -1;
            long nD = 0;
            for (int y = py0; y < py1; y++) {
                for (int x = px0; x < px1; x++) {
                    int i = y * w + x;
                    if (part[i] && !evidence[i]) {
                        nD++;
                        x0 = Math.Min(x0, x);
                        x1 = Math.Max(x1, x);
                        y0 = Math.Min(y0, y);
                        y1 = Math.Max(y1, y);
                    }
                }
            }
            if (x1 < 0) {
                return 0;
            }
            int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
            int n = checked(bw * bh);
            using var scratch = new WorkScratch();

            // 地: D の最頻の RGB
            ModeColor(pixels, part, evidence, w, x0, y0, bw, bh, checked((int)nD), scratch, out byte gr, out byte gg, out byte gbB);
            OkLab.RgbToOklab(gr, gg, gbB, out float gL, out float ga, out float gb);

            // 種と、種の外までの距離の 2 乗
            bool* seed = scratch.Bool(n, clear: false);
            bool anySeed = false;
            for (int y = 0; y < bh; y++) {
                for (int x = 0; x < bw; x++) {
                    int i = (y + y0) * w + (x + x0);
                    bool s = seedProposal[i] && part[i] && !evidence[i];
                    seed[y * bw + x] = s;
                    anySeed |= s;
                }
            }
            if (!anySeed) {
                return 0;
            }
            int* dist = scratch.Int(n, clear: false);
            DistanceSq(seed, false, bw, bh, true, dist, ct);
            long dmax2 = 0;
            for (int k = 0; k < n; k++) {
                if (seed[k] && dist[k] > dmax2) {
                    dmax2 = dist[k];
                }
            }
            if (dmax2 == 0) {
                return 0;
            }
            // 芯(距離 ≥ 最大の半分 ⇔ 4 × 距離² ≥ 最大²)の色の中央値
            int nCore = 0;
            for (int k = 0; k < n; k++) {
                if (seed[k] && 4L * dist[k] >= dmax2) {
                    nCore++;
                }
            }
            float* cl = scratch.Float(nCore, clear: false), ca = scratch.Float(nCore, clear: false), cb = scratch.Float(nCore, clear: false);
            int m0 = 0;
            for (int y = 0; y < bh; y++) {
                for (int x = 0; x < bw; x++) {
                    int k = y * bw + x;
                    if (!seed[k] || 4L * dist[k] < dmax2) {
                        continue;
                    }
                    var c = pixels[(y + y0) * w + (x + x0)];
                    OkLab.RgbToOklab(c.r, c.g, c.b, out cl[m0], out ca[m0], out cb[m0]);
                    m0++;
                }
            }
            float uL = (float)(MedianInPlace(cl, nCore) - gL), ua = (float)(MedianInPlace(ca, nCore) - ga), ub = (float)(MedianInPlace(cb, nCore) - gb);
            float uu = (float)((float)((float)(uL * uL) + (float)(ua * ua)) + (float)(ub * ub));
            if (uu <= 0f) {
                return 0;
            }
            // 芯の t(地 g・芯・λ は D の中の種から決める)
            float* core = cl;   // 芯の色の中央値は求め終えたので使い回す
            int m1 = 0;
            for (int y = 0; y < bh; y++) {
                for (int x = 0; x < bw; x++) {
                    int k = y * bw + x;
                    if (!seed[k] || 4L * dist[k] < dmax2) {
                        continue;
                    }
                    var c = pixels[(y + y0) * w + (x + x0)];
                    OkLab.RgbToOklab(c.r, c.g, c.b, out float L, out float A, out float B);
                    core[m1++] = (float)((float)((float)((float)(L - gL) * uL) + (float)((float)(A - ga) * ua)) + (float)((float)(B - gb) * ub)) / uu;
                }
            }
            float lambda = MedianInPlace(core, m1);
            double wLine = 2 * Math.Sqrt(dmax2);

            // 広げる土台 U = (D ∪ Pf) ∖ 証拠 の外接矩形(D の矩形を、D の外へはみ出た通った提案の分だけ広げる)。
            int ux0 = x0, uy0 = y0, ux1 = x1, uy1 = y1;
            if (MaskRegionEdit.RegionBounds(seedProposal, w, h, out int sx0, out int sy0, out int sx1, out int sy1)) {
                for (int y = sy0; y < sy1; y++) {
                    for (int x = sx0; x < sx1; x++) {
                        int i = y * w + x;
                        if (seedProposal[i] && !evidence[i]) {
                            ux0 = Math.Min(ux0, x);
                            ux1 = Math.Max(ux1, x);
                            uy0 = Math.Min(uy0, y);
                            uy1 = Math.Max(uy1, y);
                        }
                    }
                }
            }
            int gw = ux1 - ux0 + 1, gh = uy1 - uy0 + 1;
            int gn = checked(gw * gh);

            // G1 + G2(U の画素。t ≥ λ かつハイライト候補)
            var matcher = new ColorZone.Matcher(tuned);
            bool* m = scratch.Bool(gn, clear: true);
            for (int y = 0; y < gh; y++) {
                if ((y & 255) == 0) {
                    ct.ThrowIfCancellationRequested();
                }
                for (int x = 0; x < gw; x++) {
                    int i = (y + uy0) * w + (x + ux0);
                    if (!(part[i] || seedProposal[i]) || evidence[i]) {
                        continue;
                    }
                    var c32 = pixels[i];
                    OkLab.RgbToOklab(c32.r, c32.g, c32.b, out float L, out float A, out float B);
                    float t = (float)((float)((float)((float)((float)(L - gL) * uL) + (float)((float)(A - ga) * ua)) + (float)((float)(B - gb) * ub)) / uu);
                    if (t < lambda) {
                        continue;
                    }
                    Color c = c32;
                    FloatOps.RgbToHsv(c, out float ph, out float ps, out float pv);
                    matcher.GetMatchScoresPrecomputedHSV(ph, ps, pv, c, x + ux0, y + uy0, w, h, out _, out float pot, out _);
                    if (pot > 0f) {
                        m[y * gw + x] = true;
                    }
                }
            }
            // G3: opening(半径 w の円板)を引く。E = M のうち ¬M(矩形の外も ¬M)までの距離 > w、opening = E から距離 ≤ w の所。
            long r2 = (long)Math.Floor(wLine * wLine);
            int* gdist = gn == n ? dist : scratch.Int(gn, clear: false);
            DistanceSq(m, false, gw, gh, true, gdist, ct);
            bool* e = scratch.Bool(gn, clear: false);
            bool anyE = false;
            for (int k = 0; k < gn; k++) {
                bool on = m[k] && gdist[k] > r2;
                e[k] = on;
                anyE |= on;
            }
            if (anyE) {
                DistanceSq(e, true, gw, gh, false, gdist, ct);
                for (int k = 0; k < gn; k++) {
                    if (m[k] && gdist[k] <= r2) {
                        m[k] = false;
                    }
                }
            }
            // G4: 外接矩形の長い辺が w より短い成分(8 近傍)を落とす。
            DropShortComponents(m, gw, gh, wLine, ct);
            // 残りを 8 近傍で 1 画素広げ(U の中だけ)、種と一緒に書く。D の外(通った提案のはみ出し)は、線のインクの所と
            // その縁だけが入る(提案に紛れた隣の部品の画素は入らない)。
            int added = 0;
            for (int y = 0; y < gh; y++) {
                for (int x = 0; x < gw; x++) {
                    int k = y * gw + x;
                    int i = (y + uy0) * w + (x + ux0);
                    if (!(part[i] || seedProposal[i]) || evidence[i]) {
                        continue;
                    }
                    bool on = m[k] || (seedProposal[i] && part[i]);
                    for (int dy = -1; dy <= 1 && !on; dy++) {
                        int yy = y + dy;
                        if (yy < 0 || yy >= gh) {
                            continue;
                        }
                        for (int dx = -1; dx <= 1; dx++) {
                            int xx = x + dx;
                            if (xx >= 0 && xx < gw && m[yy * gw + xx]) {
                                on = true;
                                break;
                            }
                        }
                    }
                    if (on && !includeOut[i]) {
                        includeOut[i] = true;
                        added++;
                    }
                }
            }
            return added;
        }

        // D(矩形の中の part ∧ ¬証拠。nD 画素)の最頻の RGB。同数なら詰めた値(r<<16 | g<<8 | b)の小さい方。
        // 詰めた値を 8 ビットずつ 3 回の基数ソートで並べ、同じ値の続く長さを数える(作業領域は D の画素数の int 2 本)。
        private static void ModeColor(Color32* pixels, bool* part, bool* evidence, int w, int x0, int y0, int bw, int bh, int nD,
            WorkScratch scratch, out byte r, out byte g, out byte b) {
            int* keys = scratch.Int(nD, clear: false), tmp = scratch.Int(nD, clear: false);
            int k0 = 0;
            for (int y = 0; y < bh; y++) {
                for (int x = 0; x < bw; x++) {
                    int i = (y + y0) * w + (x + x0);
                    if (part[i] && !evidence[i]) {
                        var c = pixels[i];
                        keys[k0++] = (c.r << 16) | (c.g << 8) | c.b;
                    }
                }
            }
            int* count = stackalloc int[256];
            for (int shift = 0; shift < 24; shift += 8) {
                new Span<int>(count, 256).Clear();
                for (int k = 0; k < nD; k++) {
                    count[(keys[k] >> shift) & 255]++;
                }
                int sum = 0;
                for (int v = 0; v < 256; v++) {
                    int c = count[v];
                    count[v] = sum;
                    sum += c;
                }
                for (int k = 0; k < nD; k++) {
                    tmp[count[(keys[k] >> shift) & 255]++] = keys[k];
                }
                int* swap = keys;
                keys = tmp;
                tmp = swap;
            }
            int bestKey = keys[0], bestN = 0;
            for (int k = 0; k < nD;) {
                int j = k + 1;
                while (j < nD && keys[j] == keys[k]) {
                    j++;
                }
                if (j - k > bestN) {
                    bestN = j - k;
                    bestKey = keys[k];
                }
                k = j;
            }
            r = (byte)(bestKey >> 16);
            g = (byte)(bestKey >> 8);
            b = (byte)bestKey;
        }

        // 中央値(並べ替えて真ん中。偶数個なら中の 2 つの平均)。v は並べ替わる。0 個なら 0。
        private static float MedianInPlace(float* v, int n) {
            if (n <= 0) {
                return 0f;
            }
            HeapSort(v, n);
            return (n & 1) == 1 ? v[n / 2] : (float)((float)(v[n / 2 - 1] + v[n / 2]) / 2);
        }

        private static void HeapSort(float* v, int n) {
            for (int s = n / 2 - 1; s >= 0; s--) {
                SiftDown(v, s, n);
            }
            for (int end = n - 1; end > 0; end--) {
                float tmp = v[0];
                v[0] = v[end];
                v[end] = tmp;
                SiftDown(v, 0, end);
            }
        }

        private static void SiftDown(float* v, int root, int n) {
            while (true) {
                int child = 2 * root + 1;
                if (child >= n) {
                    return;
                }
                if (child + 1 < n && v[child + 1] > v[child]) {
                    child++;
                }
                if (!(v[child] > v[root])) {
                    return;
                }
                float tmp = v[root];
                v[root] = v[child];
                v[child] = tmp;
                root = child;
            }
        }

        // 外接矩形の長い辺が wLine より短い、8 近傍の連結成分を m から消す。
        private static void DropShortComponents(bool* m, int bw, int bh, double wLine, CancellationToken ct) {
            var po = CoreParallelism.Options(ct);
            // 8 近傍の連結は、run の右端を 1 つ伸ばして 4 近傍のラベル付けに渡す(FindLeakBlobs と同じ)。X1 は実際の右端 + 1。
            var runs = RunLabeler.Label(bh, (r, rx0, rx1) => {
                bool* row = m + (long)r * bw;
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
                using var scratch = new WorkScratch();
                int* comp = scratch.Int(runs.Count, false);
                int nComp = RunLabeler.NumberComponents(runs, comp);
                int* bounds = scratch.Int(4 * nComp, false);   // 成分ごとに minX, maxX, minY, maxY
                for (int c = 0; c < nComp; c++) {
                    bounds[4 * c] = int.MaxValue;
                    bounds[4 * c + 1] = -1;
                    bounds[4 * c + 2] = int.MaxValue;
                    bounds[4 * c + 3] = -1;
                }
                for (int k = 0; k < runs.Count; k++) {
                    int* bd = bounds + 4 * comp[k];
                    bd[0] = Math.Min(bd[0], runs.X0[k]);
                    bd[1] = Math.Max(bd[1], runs.X1[k] - 1);
                    bd[2] = Math.Min(bd[2], runs.Y[k]);
                    bd[3] = Math.Max(bd[3], runs.Y[k]);
                }
                for (int k = 0; k < runs.Count; k++) {
                    int* bd = bounds + 4 * comp[k];
                    int longSide = Math.Max(bd[1] - bd[0] + 1, bd[3] - bd[2] + 1);
                    if (longSide >= wLine) {
                        continue;
                    }
                    bool* row = m + (long)runs.Y[k] * bw;
                    for (int x = runs.X0[k], end = runs.X1[k]; x < end; x++) {
                        row[x] = false;
                    }
                }
            } finally {
                runs.Dispose();
            }
        }

        // 各画素から最も近い目標の画素までのユークリッド距離の 2 乗を outD(gw×gh)へ書く。目標 = mark が markIsTarget と同じ画素。
        // outsideIsTarget なら格子の外も目標とみなす。目標が 1 つも無ければ int.MaxValue。
        // 列ごとに上下の目標までの距離を outD に置き、行ごとにその 2 乗を f にして放物線の下側の包絡を取り、同じ行へ書き戻す
        // (行の計算はその行の列の距離しか読まない)。
        private static void DistanceSq(bool* mark, bool markIsTarget, int gw, int gh, bool outsideIsTarget, int* outD,
            CancellationToken ct) {
            for (int x = 0; x < gw; x++) {
                long last = outsideIsTarget ? -1 : long.MinValue;
                for (int y = 0; y < gh; y++) {
                    if (mark[y * gw + x] == markIsTarget) {
                        last = y;
                    }
                    outD[y * gw + x] = last == long.MinValue ? int.MaxValue : (int)(y - last);
                }
                long nxt = outsideIsTarget ? gh : long.MaxValue;
                for (int y = gh - 1; y >= 0; y--) {
                    if (mark[y * gw + x] == markIsTarget) {
                        nxt = y;
                    }
                    if (nxt != long.MaxValue && nxt - y < outD[y * gw + x]) {
                        outD[y * gw + x] = (int)(nxt - y);
                    }
                }
            }
            // 格子の外を目標とするときは、行の左右の外(位置 -1 と gw)に f = 0 の点を足す。
            int ext = outsideIsTarget ? 2 : 0;
            int cnt = gw + ext;
            var f = new double[cnt];
            var pos = new int[cnt];
            var v = new int[cnt];
            var z = new double[cnt + 1];
            for (int y = 0; y < gh; y++) {
                if ((y & 255) == 0) {
                    ct.ThrowIfCancellationRequested();
                }
                int* row = outD + (long)y * gw;
                int q0 = 0;
                if (outsideIsTarget) {
                    f[0] = 0;
                    pos[0] = -1;
                    q0 = 1;
                }
                for (int x = 0; x < gw; x++) {
                    int c = row[x];
                    f[q0 + x] = c == int.MaxValue ? double.MaxValue : (double)c * c;
                    pos[q0 + x] = x;
                }
                if (outsideIsTarget) {
                    f[cnt - 1] = 0;
                    pos[cnt - 1] = gw;
                }
                int k = 0;
                v[0] = 0;
                z[0] = double.NegativeInfinity;
                z[1] = double.PositiveInfinity;
                for (int q = 1; q < cnt; q++) {
                    double s = IntersectAt(f, pos, q, v[k]);
                    while (s <= z[k]) {
                        k--;
                        s = IntersectAt(f, pos, q, v[k]);
                    }
                    k++;
                    v[k] = q;
                    z[k] = s;
                    z[k + 1] = double.PositiveInfinity;
                }
                k = 0;
                for (int x = 0; x < gw; x++) {
                    while (z[k + 1] < x) {
                        k++;
                    }
                    double dq = x - pos[v[k]];
                    double fv = f[v[k]];
                    row[x] = fv == double.MaxValue ? int.MaxValue : (int)Math.Round(dq * dq + fv);
                }
            }
        }

        // 位置 pos の放物線 q と p の下側の包絡の交点(列の位置が飛ぶ形。DeepestPoint の Intersect と同じ式)。
        private static double IntersectAt(double[] f, int[] pos, int q, int p) {
            double xq = pos[q], xp = pos[p];
            return ((f[q] + xq * xq) - (f[p] + xp * xp)) / (2 * (xq - xp));
        }
    }
}
