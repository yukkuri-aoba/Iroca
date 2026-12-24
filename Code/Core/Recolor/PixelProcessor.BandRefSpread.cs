// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>境の帯の画素へ、近い成分の地色の基準を配る段。</summary>
    internal static unsafe partial class PixelProcessor {
        // 配る先の 1 画素ずつ、この距離(画素)までを輪で探す。見つからなかったものだけ、窓(余白はこの倍から倍々)で探す。結果には効かない。
        private const int SpreadFirstMargin = 16;
        // 1 つのスレッドがまとめて受け持つ、配る先・列の数。結果には効かない。
        private const int SpreadBlock = 64;

        /// <summary>
        /// 塗る帯の升の画素のうち地図に値が無いものへ、4 近傍の距離で最も近い地図のある画素の基準(mid・up の組)を配る。
        /// 同じ距離に複数あるときは mid の大きい方(同じなら up の大きい方)。値だけで決めるので、走査の順や上下反転に依らない。
        /// ゾーン全体の基準(zoneMid)より高い基準(暗く塗れる)のときだけ配る。もとから地図にあった画素の値は変えない。
        /// <para>
        /// 帯は選んだ部品の縁にあるので、最も近い地図の画素はたいてい数画素の所にある。まず配る先ごとに、距離 1 の輪から順に近い所だけを読む。
        /// 遠くて見つからなかった配る先は、升目に分け、升ごとに余白つきの窓の中だけで距離を求める。
        /// 見つかった距離が「窓の外までの距離」より短ければ、窓の外にもっと近い(同じ距離の)画素は無い。そうでない画素だけ、余白を倍にしてやり直す。
        /// 窓の合計が全体の広さに届いたら、全体を 1 つの窓にして並列に求める。どの道でも答えは同じ(定義だけで決まる)。
        /// </para>
        /// </summary>
        internal static void SpreadComponentRefToBand(float* strength, int w, int h, float* mid, float* up,
            BandPixels band, float zoneMid, in SelectionCache.PostBox scan, CancellationToken ct) {
            if (!scan.Has) {
                return;
            }
            // 座標は走査の箱(scan)の中で数える。箱の外の画素は、配る先にも配る元にもならない。
            int bw = scan.MaxX - scan.MinX + 1, bh = scan.MaxY - scan.MinY + 1;
            long corner = (long)scan.MinY * w + scan.MinX;
            float* boxMid = mid + corner, boxUp = up + corner;
            var po = CoreParallelism.Options(ct);
            using var scratch = new WorkScratch();
            int* targets = SpreadTargets(strength, w, mid, band, scan, po, scratch, out int count);
            if (count == 0) {
                return;
            }
            float* gotMid = scratch.Float(count, clear: false), gotUp = scratch.Float(count, clear: false);
            bool* done = scratch.Bool(count, clear: true);
            // 地図は全部決まるまで書かないので、配る先どうしは独立(分け方で変わるのは、輪を始める距離だけ)。
            RowLoop.For(0, (count + SpreadBlock - 1) / SpreadBlock, po, b =>
                NearestRefsOnRings(boxMid, boxUp, w, bw, bh, targets, b * SpreadBlock, Math.Min(count, (b + 1) * SpreadBlock), gotMid, gotUp, done));
            int* open = scratch.Int(count, clear: false);
            int openCount = 0;
            for (int j = 0; j < count; j++) {
                if (!done[j]) {
                    open[openCount++] = j;
                }
            }
            int* ordered = openCount > 0 ? scratch.Int(openCount, clear: false) : null;
            for (int margin = SpreadFirstMargin * 2; openCount > 0; margin *= 2) {
                using var round = new WorkScratch();
                SpreadWindow* windows = SpreadWindows(targets, open, openCount, ordered, bw, bh, margin, round, out int windowCount, out int largest);
                void Solve(int t, SpreadBuffers buffers, ParallelOptions inner) {
                    SpreadWindow win = windows[t];
                    NearestRefInWindow(boxMid, boxUp, w, win, buffers, inner);
                    int ww = win.X1 - win.X0 + 1;
                    for (int q = win.From; q < win.To; q++) {
                        int j = ordered[q];
                        int x = targets[j] % bw, y = targets[j] / bw;
                        int k = (y - win.Y0) * ww + (x - win.X0);
                        // 窓の外の画素までの、いちばん短い距離(窓が箱の端に届いている側には、外が無い)。
                        int outside = Math.Min(
                            Math.Min(win.X0 > 0 ? x - win.X0 + 1 : int.MaxValue, win.X1 < bw - 1 ? win.X1 - x + 1 : int.MaxValue),
                            Math.Min(win.Y0 > 0 ? y - win.Y0 + 1 : int.MaxValue, win.Y1 < bh - 1 ? win.Y1 - y + 1 : int.MaxValue));
                        if (outside == int.MaxValue || (buffers.Mid[k] >= 0f && buffers.Dist[k] < outside)) {
                            gotMid[j] = buffers.Mid[k];
                            gotUp[j] = buffers.Up[k];
                            done[j] = true;
                        }
                    }
                }
                if (windowCount * 2 <= CoreParallelism.Max()) {
                    // 窓が少ないときは、窓の中を並列に。
                    using var buffers = new SpreadBuffers(largest);
                    for (int t = 0; t < windowCount; t++) {
                        Solve(t, buffers, po);
                    }
                } else {
                    RowLoop.For(0, windowCount, po, () => new SpreadBuffers(largest), (t, buffers) => {
                        Solve(t, buffers, null);
                        return buffers;
                    }, buffers => buffers.Dispose());
                }
                int left = 0;
                for (int q = 0; q < openCount; q++) {
                    if (!done[open[q]]) {
                        open[left++] = open[q];
                    }
                }
                openCount = left;
            }
            // 配るのは全部決まってから(途中で書くと、配った画素がほかの画素の「地図のある画素」になる)。
            for (int j = 0; j < count; j++) {
                if (gotMid[j] > zoneMid) {
                    long i = (long)(targets[j] / bw) * w + targets[j] % bw;
                    boxMid[i] = gotMid[j];
                    boxUp[i] = gotUp[j];
                }
            }
        }

        // 配る先(塗る帯の升の画素のうち地図に値が無いもの)の並び(箱の中の y * 幅 + x。走査の順)。
        // 画素の 3 つの表を読むのは 1 回だけにし、1 画素 1 ビットの印に残して、並びは印から作る。
        private static int* SpreadTargets(float* strength, int w, float* mid, BandPixels band, SelectionCache.PostBox scan, ParallelOptions po,
            WorkScratch scratch, out int count) {
            int bw = scan.MaxX - scan.MinX + 1, bh = scan.MaxY - scan.MinY + 1;
            int minX = scan.MinX, minY = scan.MinY;
            int words = (bw + 63) >> 6;
            ulong* marks = (ulong*)scratch.Long(checked(words * bh), clear: false);
            int* rowStart = scratch.Int(bh + 1, clear: true);
            RowLoop.For(0, bh, po, y => {
                rowStart[y + 1] = MarkSpreadTargets(strength, mid, band, (y + minY) * w + minX, bw, marks + (long)y * words);
            });
            for (int y = 0; y < bh; y++) {
                rowStart[y + 1] += rowStart[y];
            }
            count = rowStart[bh];
            if (count == 0) {
                return null;
            }
            int* targets = scratch.Int(count, clear: false);
            RowLoop.For(0, bh, po, y => {
                int at = rowStart[y];
                if (at == rowStart[y + 1]) {
                    return;
                }
                ulong* row = marks + (long)y * words;
                for (int k = 0; k < words; k++) {
                    for (ulong bits = row[k]; bits != 0; bits &= bits - 1) {
                        // 立っている最も下のビットの番号 = それより下の 0 の数。
                        targets[at++] = y * bw + k * 64 + Bits.PopCount((bits - 1) & ~bits);
                    }
                }
            });
            return targets;
        }

        // 箱の 1 行(先頭の画素が row、幅 bw)の配る先に印を付け、その数を返す。
        private static int MarkSpreadTargets(float* strength, float* mid, in BandPixels band, int row, int bw, ulong* marks) {
            ulong signs = 0x8000000080000000UL;
            int found = 0;
            for (int x0 = 0; x0 < bw; x0 += 64) {
                int end = Math.Min(bw, x0 + 64);
                ulong bits = 0;
                for (int x = x0; x < end; x += 8) {
                    // 8 画素とも符号が正(地図に値がある)か、8 画素とも強さが 0 なら、配る先は無い。画像の大半はどちらか。
                    if (x + 8 <= end) {
                        ulong* m = (ulong*)(mid + row + x), s = (ulong*)(strength + row + x);
                        if (((m[0] | m[1] | m[2] | m[3]) & signs) == 0 || (s[0] | s[1] | s[2] | s[3]) == 0) {
                            continue;
                        }
                    }
                    int stop = Math.Min(end, x + 8);
                    for (int q = x; q < stop; q++) {
                        int i = row + q;
                        if (mid[i] < 0f && strength[i] > RecolorMinStrength && band.Is(i)) {
                            bits |= 1UL << (q - x0);
                        }
                    }
                }
                marks[x0 >> 6] = bits;
                found += Bits.PopCount(bits);
            }
            return found;
        }

        // 配る先 from〜to-1 について、距離 SpreadFirstMargin までの最も近い地図のある画素を求める。見つかったものだけ done を立てる。
        // 同じ行の前の配る先が g 画素左にあって最も近い距離が d なら、こちらの距離は d - g 以上(三角不等式)。それより内側の輪は読まない。
        private static void NearestRefsOnRings(float* boxMid, float* boxUp, int w, int bw, int bh, int* targets, int from, int to,
            float* gotMid, float* gotUp, bool* done) {
            int prevX = 0, prevY = -1, prevDist = 0;
            for (int j = from; j < to; j++) {
                int y = targets[j] / bw, x = targets[j] - y * bw;
                int first = y == prevY ? Math.Max(1, prevDist - (x - prevX)) : 1;
                int dist = NearestRefOnRings(boxMid, boxUp, w, bw, bh, x, y, first, SpreadFirstMargin, out float m, out float u);
                if (dist <= SpreadFirstMargin) {
                    gotMid[j] = m;
                    gotUp[j] = u;
                    done[j] = true;
                }
                prevX = x;
                prevY = y;
                prevDist = dist;
            }
        }

        // (x, y) からの 4 近傍の距離がちょうど r の画素(ひし形の縁)を、r = first〜last の順に読む。地図のある画素があった最初の輪で止まり、
        // その輪の中で mid の最も大きい(同じなら up の大きい)基準を返す。戻り値は距離(無ければ last + 1)。first より内側に地図の画素が無いこと。
        private static int NearestRefOnRings(float* boxMid, float* boxUp, int w, int bw, int bh, int x, int y, int first, int last,
            out float bestMid, out float bestUp) {
            float m = -1f, u = -1f;
            long at = (long)y * w + x;
            int r = first;
            for (; r <= last; r++) {
                int bottom = Math.Min(r, bh - 1 - y);
                for (int dy = Math.Max(-r, -y); dy <= bottom; dy++) {
                    int dx = r - Math.Abs(dy);
                    long row = at + (long)dy * w;
                    if (dx <= x) {
                        TakeHigherRef(boxMid, boxUp, row - dx, ref m, ref u);
                    }
                    if (dx > 0 && dx < bw - x) {
                        TakeHigherRef(boxMid, boxUp, row + dx, ref m, ref u);
                    }
                }
                if (m >= 0f) {
                    break;
                }
            }
            bestMid = m;
            bestUp = u;
            return r;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void TakeHigherRef(float* boxMid, float* boxUp, long k, ref float m, ref float u) {
            float v = boxMid[k];
            if (v >= 0f && (v > m || (v == m && boxUp[k] > u))) {
                m = v;
                u = boxUp[k];
            }
        }

        /// <summary>配る先の升 1 つ分の窓(箱の中の座標。端を含む)と、その升の配る先(並べ直した並びの From〜To-1)。</summary>
        private struct SpreadWindow {
            public int X0, Y0, X1, Y1;
            public int From, To;
        }

        // まだ決まっていない配る先を升目(1 辺は余白と同じ)に分け、升ごとに「配る先の外接矩形 + 余白」の窓を作る。ordered へは升の順に並べ直す。
        // 窓の合計が箱の広さ以上なら、箱の全体を 1 つの窓にする。
        private static SpreadWindow* SpreadWindows(int* targets, int* open, int openCount, int* ordered, int bw, int bh, int margin,
            WorkScratch scratch, out int windowCount, out int largest) {
            int cols = (bw + margin - 1) / margin, tiles = cols * ((bh + margin - 1) / margin);
            int TileOf(int target) => target / bw / margin * cols + target % bw / margin;
            int* start = scratch.Int(tiles + 1, clear: true);
            for (int q = 0; q < openCount; q++) {
                start[TileOf(targets[open[q]]) + 1]++;
            }
            int used = 0;
            for (int t = 0; t < tiles; t++) {
                used += start[t + 1] > 0 ? 1 : 0;
                start[t + 1] += start[t];
            }
            var windows = (SpreadWindow*)scratch.Byte(checked(used * sizeof(SpreadWindow)), clear: false);
            windowCount = 0;
            for (int t = 0; t < tiles; t++) {
                if (start[t + 1] > start[t]) {
                    windows[windowCount++] = new SpreadWindow { X0 = int.MaxValue, Y0 = int.MaxValue, X1 = -1, Y1 = -1, From = start[t], To = start[t + 1] };
                }
            }
            int* fill = scratch.Int(tiles, clear: false);
            new ReadOnlySpan<int>(start, tiles).CopyTo(new Span<int>(fill, tiles));
            for (int q = 0; q < openCount; q++) {
                ordered[fill[TileOf(targets[open[q]])]++] = open[q];
            }
            long area = 0;
            largest = 0;
            for (int k = 0; k < windowCount; k++) {
                SpreadWindow* win = windows + k;
                for (int q = win->From; q < win->To; q++) {
                    int x = targets[ordered[q]] % bw, y = targets[ordered[q]] / bw;
                    win->X0 = Math.Min(win->X0, x);
                    win->X1 = Math.Max(win->X1, x);
                    win->Y0 = Math.Min(win->Y0, y);
                    win->Y1 = Math.Max(win->Y1, y);
                }
                win->X0 = Math.Max(0, win->X0 - margin);
                win->Y0 = Math.Max(0, win->Y0 - margin);
                win->X1 = Math.Min(bw - 1, win->X1 + margin);
                win->Y1 = Math.Min(bh - 1, win->Y1 + margin);
                int size = (win->X1 - win->X0 + 1) * (win->Y1 - win->Y0 + 1);
                area += size;
                largest = Math.Max(largest, size);
            }
            if (area >= (long)bw * bh) {
                windowCount = 1;
                largest = bw * bh;
                windows[0] = new SpreadWindow { X0 = 0, Y0 = 0, X1 = bw - 1, Y1 = bh - 1, From = 0, To = openCount };
            }
            return windows;
        }

        // 窓 1 つの作業用の並び(窓の画素ごとの、最も近い地図のある画素までの距離とその基準)。並列の仕事ごとに 1 つ持つ。
        private sealed class SpreadBuffers : IDisposable {
            public readonly int* Dist;
            public readonly float* Mid, Up;
            private readonly WorkScratch _scratch = new WorkScratch();

            public SpreadBuffers(int pixels) {
                Dist = _scratch.Int(pixels, clear: false);
                Mid = _scratch.Float(pixels, clear: false);
                Up = _scratch.Float(pixels, clear: false);
            }

            public void Dispose() => _scratch.Dispose();
        }

        // 窓の全部の画素について、窓の中で最も近い地図のある画素(mid が 0 以上)の距離と基準を求める。地図のある画素が無ければ Mid は負。
        // 行の中の最も近い画素を左右の 2 回で求め、次に列を上下の 2 回で求める(障害物の無い 4 近傍の距離は、行と列に分けても正確)。
        // 行どうし・列どうしは読み書きが交わらないので、po があれば並列に回す。
        private static void NearestRefInWindow(float* boxMid, float* boxUp, int w, SpreadWindow win, SpreadBuffers buffers, ParallelOptions po) {
            int ww = win.X1 - win.X0 + 1, wh = win.Y1 - win.Y0 + 1;
            int* dist = buffers.Dist;
            float* m = buffers.Mid, u = buffers.Up;
            void Row(int y) {
                long row = (long)(y + win.Y0) * w + win.X0;
                int r = y * ww;
                for (int x = 0; x < ww; x++) {
                    bool has = boxMid[row + x] >= 0f;
                    dist[r + x] = has ? 0 : int.MaxValue - 1;
                    m[r + x] = has ? boxMid[row + x] : -1f;
                    u[r + x] = has ? boxUp[row + x] : -1f;
                    if (x > 0) {
                        TakeNearerRef(dist, m, u, r + x, r + x - 1);
                    }
                }
                for (int x = ww - 2; x >= 0; x--) {
                    TakeNearerRef(dist, m, u, r + x, r + x + 1);
                }
            }
            void Columns(int from, int to) {
                for (int y = 1; y < wh; y++) {
                    for (int x = from; x < to; x++) {
                        TakeNearerRef(dist, m, u, y * ww + x, (y - 1) * ww + x);
                    }
                }
                for (int y = wh - 2; y >= 0; y--) {
                    for (int x = from; x < to; x++) {
                        TakeNearerRef(dist, m, u, y * ww + x, (y + 1) * ww + x);
                    }
                }
            }
            if (po == null) {
                for (int y = 0; y < wh; y++) {
                    Row(y);
                }
                Columns(0, ww);
            } else {
                RowLoop.For(0, wh, po, Row);
                RowLoop.For(0, (ww + SpreadBlock - 1) / SpreadBlock, po, b => Columns(b * SpreadBlock, Math.Min(ww, (b + 1) * SpreadBlock)));
            }
        }

        // 窓の画素ごとに 4 回呼ぶ。Mono は大きめの関数を自分からは展開しないので、指定する。
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void TakeNearerRef(int* dist, float* m, float* u, int k, int from) {
            if (m[from] < 0f) {
                return;
            }
            int d = dist[from] + 1;
            if (d < dist[k] || (d == dist[k] && (m[from] > m[k] || (m[from] == m[k] && u[from] > u[k])))) {
                dist[k] = d;
                m[k] = m[from];
                u[k] = u[from];
            }
        }
    }
}
