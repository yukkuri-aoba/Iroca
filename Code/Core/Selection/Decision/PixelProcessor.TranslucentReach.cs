// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // 新しい選択で、つながっていなければ外す画素か。完全に透明な画素(α = 0)は外さない(MaterialStrengthRows.IsClear)。
        private static bool IsFaint(Color32 c) => c.a != 0 && c.a < OpaqueAlphaMin;

        /// <summary>画像の半透明の画素(領域に入る、α &lt; OpaqueAlphaMin の画素)の、行ごとの数と左右の端。画像だけで決まる。</summary>
        internal sealed class TranslucentRows {
            /// <summary>行 y より前にある数(長さ 行数 + 1)。</summary>
            public readonly int[] First;
            /// <summary>行の中の左端と右端(含む)。無い行は右端が左端より小さい。</summary>
            public readonly int[] X0, X1;
            public int Count => First[First.Length - 1];

            private TranslucentRows(int h) {
                First = new int[h + 1];
                X0 = new int[h];
                X1 = new int[h];
            }

            /// <summary>半透明の画素を数える。外すことがある画素(完全に透明でないもの)が 1 つも無ければ null。labels は画素の領域の番号(0 = 透明な塗りつぶし)。</summary>
            public static TranslucentRows Find(Color32* px, int* labels, int w, int h) {
                var rows = new TranslucentRows(h);
                int faint = 0;
                RowLoop.For(0, h, CoreParallelism.Options(), y => {
                    Color32* p = px + (long)y * w;
                    int* label = labels + (long)y * w;
                    int count = 0, first = w, last = -1;
                    bool hasFaint = false;
                    for (int x = 0; x < w; x++) {
                        if (p[x].a < OpaqueAlphaMin && label[x] > 0) {
                            hasFaint |= p[x].a != 0;
                            first = Math.Min(first, x);
                            last = x;
                            count++;
                        }
                    }
                    rows.First[y + 1] = count;
                    rows.X0[y] = first;
                    rows.X1[y] = last;
                    if (hasFaint) {
                        System.Threading.Volatile.Write(ref faint, 1);
                    }
                });
                for (int y = 0; y < h; y++) {
                    rows.First[y + 1] += rows.First[y];
                }
                return faint != 0 ? rows : null;
            }
        }

        /// <summary>
        /// 選んだ半透明の画素ごとの、「選択に残る、離れてよい階調の下限」。不透明な選択にもスポイト位置にもつながらない半透明は塗らない
        /// (<see cref="DropDetachedTranslucent"/>)。つながりは離れてよい階調(<see cref="MaterialMap.NarrowLimit"/>)で変わるが、階調を広げると選ぶ
        /// 画素は増えるだけなので、画素ごとに「この階調以上なら残る」という境が 1 つ決まる。境 = 不透明な選択(かスポイト位置)までの道のうち、
        /// 道の上の画素がスポイト色から離れている階調の最大が最も小さいものの、その最大。階調の小さい順に広げて求める。
        /// 決めた領域・帯・除外マスクが同じ間は、階調だけを変えても使える。
        /// </summary>
        internal sealed class TranslucentReach {
            // どの階調でも残らない画素の境。
            private const ushort Never = 256;
            // 数える半透明の画素の上限(1 画素に、作業 4 バイトと、選んだものだけ 21 バイト)。超える画像は強さの配列を作る道を使う。
            internal const int MaxPixels = 1 << 22;
            // 行を分ける 1 つの仕事の行の数(仕事の頭で 2 行を余分に求める)。
            private const int RowsPerTask = 64;

            private readonly int[] _first;          // 行の先頭の番号(長さ 行数 + 1)
            private readonly NativeBuffer _buffer;  // 列(ushort)・境(ushort)の順。番号は行の順・列の昇順

            private TranslucentReach(int[] first) {
                _first = first;
                _buffer = new NativeBuffer(Math.Max(1L, first[first.Length - 1]) * 2 * sizeof(ushort), NativeUsage.Selection);
            }

            private ushort* X => (ushort*)_buffer.Ptr;
            private ushort* Least => X + _first[_first.Length - 1];

            internal void Release() => _buffer.Release();

            /// <summary>
            /// 行 y の列 [x0, x1) の強さ row(階調 limit で求めたもの)から、つながらない半透明を外す。level(null 可)には、境の階調の段を書く。
            /// </summary>
            public void Apply(int y, int x0, int x1, float* row, byte* level, int limit) {
                ushort* xs = X, least = Least;
                int end = _first[y + 1];
                for (int k = LowerBound(xs, _first[y], end, x0); k < end && xs[k] < x1; k++) {
                    if (least[k] > limit) {
                        row[xs[k]] = 0f;
                    }
                    if (level != null) {
                        level[xs[k]] = least[k] < Never ? ShrunkStrength.LevelOf(least[k]) : ShrunkStrength.NoLevel;
                    }
                }
            }

            /// <summary>2 つの境(null = 並びが空)で、並びにあるか・境の階調が違う画素の (列, 行) を visit へ渡す。</summary>
            internal static void VisitDifferences(TranslucentReach a, TranslucentReach b, int h, System.Action<int, int> visit) {
                if (a == b) {
                    return;
                }
                for (int y = 0; y < h; y++) {
                    int i = a != null ? a._first[y] : 0, iEnd = a != null ? a._first[y + 1] : 0;
                    int j = b != null ? b._first[y] : 0, jEnd = b != null ? b._first[y + 1] : 0;
                    while (i < iEnd || j < jEnd) {
                        int xa = i < iEnd ? a.X[i] : int.MaxValue, xb = j < jEnd ? b.X[j] : int.MaxValue;
                        if (xa != xb || a.Least[i] != b.Least[j]) {
                            visit(Math.Min(xa, xb), y);
                        }
                        i += xa <= xb ? 1 : 0;
                        j += xb <= xa ? 1 : 0;
                    }
                }
            }

            // 昇順の xs[from..to) で、x 以上の最初の番号。
            private static int LowerBound(ushort* xs, int from, int to, int x) {
                while (from < to) {
                    int mid = (from + to) >> 1;
                    if (xs[mid] < x) {
                        from = mid + 1;
                    } else {
                        to = mid;
                    }
                }
                return from;
            }

            /// <summary>
            /// 境を求める。open = 離れてよい階調で絞らない強さ、translucent = 画像の半透明の画素(数は <see cref="MaxPixels"/> 以下)、
            /// (keepX, keepY) = スポイト位置(無ければ負)。
            /// </summary>
            public static TranslucentReach Build(MaterialStrengthRows open, TranslucentRows translucent, int w, int h, int keepX, int keepY, ParallelOptions po) {
                using var scratch = new WorkScratch();
                // 1) 選んだ半透明の画素を、行ごとに集める(置き場は画像の半透明の数から決めてある)。
                ushort* foundX = (ushort*)scratch.Byte(checked(translucent.Count * sizeof(ushort)), clear: false);
                ushort* foundLeast = (ushort*)scratch.Byte(checked(translucent.Count * sizeof(ushort)), clear: false);
                var first = new int[h + 1];
                Parallel.ForEach(Partitioner.Create(0, h, RowsPerTask), po, open.NewMemo, (range, _, memo) => {
                    Collect(open, translucent, w, h, range.Item1, range.Item2, foundX, foundLeast, first, memo);
                    return memo;
                }, _ => { });
                for (int y = 0; y < h; y++) {
                    first[y + 1] += first[y];
                }
                var reach = new TranslucentReach(first);
                try {
                    reach.Widen(open, translucent, w, h, keepX, keepY, foundX, foundLeast, scratch, po);
                } catch {
                    reach.Release();
                    throw;
                }
                return reach;
            }

            // 行 [y0, y1) の選んだ半透明の画素の、列と、最初の境(4 近傍の不透明な選択から直に残る階調。無ければ Never)を書き、数を first[y + 1] へ書く。
            private static void Collect(MaterialStrengthRows open, TranslucentRows translucent, int w, int h, int y0, int y1,
                ushort* foundX, ushort* foundLeast, int[] first, MaterialMap.SoftEdgeMemo memo) {
                int words = (w + 63) >> 6;
                float* row = stackalloc float[w];
                ulong* bits = stackalloc ulong[words * 3];
                // 上・自分・下の行の、選んだ画素の印。続きの行では 1 行ずつ送る。
                ulong* up = bits, here = bits + words, down = bits + words * 2;
                int filled = int.MinValue;      // here に入っている行
                for (int y = y0; y < y1; y++) {
                    if (translucent.X1[y] < translucent.X0[y]) {
                        first[y + 1] = 0;
                        continue;
                    }
                    if (filled == y - 1) {
                        ulong* old = up;
                        up = here;
                        here = down;
                        down = old;
                    } else {
                        Selected(y - 1, up);
                        Selected(y, here);
                    }
                    Selected(y + 1, down);
                    filled = y;
                    int n = translucent.First[y];
                    for (int x = translucent.X0[y]; x <= translucent.X1[y]; x++) {
                        if (!Has(here, x) || !open.IsTranslucent(x, y)) {
                            continue;
                        }
                        int near = Never;
                        if (x > 0 && Has(here, x - 1) && !open.IsTranslucent(x - 1, y)) {
                            near = Math.Min(near, open.DistanceAt(x - 1, y));
                        }
                        if (x + 1 < w && Has(here, x + 1) && !open.IsTranslucent(x + 1, y)) {
                            near = Math.Min(near, open.DistanceAt(x + 1, y));
                        }
                        if (y > 0 && Has(up, x) && !open.IsTranslucent(x, y - 1)) {
                            near = Math.Min(near, open.DistanceAt(x, y - 1));
                        }
                        if (y + 1 < h && Has(down, x) && !open.IsTranslucent(x, y + 1)) {
                            near = Math.Min(near, open.DistanceAt(x, y + 1));
                        }
                        foundX[n] = (ushort)x;
                        foundLeast[n++] = (ushort)Math.Max(near, open.DistanceAt(x, y));
                    }
                    first[y + 1] = n - translucent.First[y];
                }

                static bool Has(ulong* set, int x) => (set[x >> 6] & (1UL << (x & 63))) != 0;

                // 行 at の選んだ画素の印を作る。読むのは、上下 1 行までの半透明の画素と、その左右の隣だけ。
                void Selected(int at, ulong* set) {
                    new Span<ulong>(set, words).Clear();
                    if (at < 0 || at >= h) {
                        return;
                    }
                    int x0 = w, x1 = -1;
                    for (int near = Math.Max(0, at - 1); near <= Math.Min(h - 1, at + 1); near++) {
                        x0 = Math.Min(x0, translucent.X0[near]);
                        x1 = Math.Max(x1, translucent.X1[near]);
                    }
                    x0 = Math.Max(0, x0 - 1);
                    x1 = Math.Min(w - 1, x1 + 1);
                    if (x1 < x0) {
                        return;
                    }
                    open.Row(at, x0, x1 + 1, row, null, memo);
                    for (int x = x0; x <= x1; x++) {
                        if (row[x] > 0f) {
                            set[x >> 6] |= 1UL << (x & 63);
                        }
                    }
                }
            }

            // 2) 集めた画素を詰めて並べ、つながりを伝って境を下げる。
            private void Widen(MaterialStrengthRows open, TranslucentRows translucent, int w, int h, int keepX, int keepY,
                ushort* foundX, ushort* foundLeast, WorkScratch scratch, ParallelOptions po) {
                int count = _first[h];
                if (count == 0) {
                    return;
                }
                ushort* xs = X, least = Least;
                int[] first = _first;
                byte* own = scratch.Byte(count, clear: false);          // その画素が離れている階調
                byte* sides = scratch.Byte(count, clear: false);        // 左右の隣も並びにあるか(HasLeft・HasRight)と、境が決まったか(Settled)
                int* above = scratch.Int(count, clear: false), below = scratch.Int(count, clear: false);    // 上下の隣の番号(無ければ -1)
                const byte HasLeft = 1, HasRight = 2, Settled = 4;
                RowLoop.For(0, h, po, y => {
                    for (int k = first[y], q = translucent.First[y]; k < first[y + 1]; k++, q++) {
                        xs[k] = foundX[q];
                        least[k] = foundLeast[q];
                    }
                });
                RowLoop.For(0, h, po, y => {
                    int from = first[y], to = first[y + 1];
                    int a = y > 0 ? first[y - 1] : 0, aEnd = y > 0 ? from : 0;
                    int b = to, bEnd = y + 1 < h ? first[y + 2] : to;
                    for (int k = from; k < to; k++) {
                        int x = xs[k];
                        while (a < aEnd && xs[a] < x) {
                            a++;
                        }
                        while (b < bEnd && xs[b] < x) {
                            b++;
                        }
                        above[k] = a < aEnd && xs[a] == x ? a : -1;
                        below[k] = b < bEnd && xs[b] == x ? b : -1;
                        sides[k] = (byte)((k > from && xs[k - 1] == x - 1 ? HasLeft : 0) | (k + 1 < to && xs[k + 1] == x + 1 ? HasRight : 0));
                        own[k] = (byte)open.DistanceAt(x, y);
                    }
                });
                if (keepX >= 0 && keepX < w && keepY >= 0 && keepY < h) {
                    int k = LowerBound(xs, first[keepY], first[keepY + 1], keepX);
                    if (k < first[keepY + 1] && xs[k] == keepX) {
                        least[k] = own[k];
                    }
                }
                // 境の候補ごとの山(つなぎの並び)へ入れ、小さい方から決めていく。画素が山に入るのは多くて 2 回: 最初の境と、最初に隣が決まったとき
                // (隣は境の小さい順に決まるので、2 つ目の隣からは下がらない)。1 回目の札は番号 k、2 回目は count + k。
                int* next = scratch.Int(checked(count * 2), clear: false);
                int* head = stackalloc int[Never];
                new Span<int>(head, Never).Fill(-1);
                for (int k = 0; k < count; k++) {
                    if (least[k] < Never) {
                        next[k] = head[least[k]];
                        head[least[k]] = k;
                    }
                }
                for (int at = 0; at < Never; at++) {
                    po.CancellationToken.ThrowIfCancellationRequested();
                    while (head[at] >= 0) {
                        int ticket = head[at];
                        head[at] = next[ticket];
                        int k = ticket < count ? ticket : ticket - count;
                        if ((sides[k] & Settled) != 0) {
                            continue;
                        }
                        sides[k] |= Settled;
                        if ((sides[k] & HasLeft) != 0) {
                            Lower(k - 1, at);
                        }
                        if ((sides[k] & HasRight) != 0) {
                            Lower(k + 1, at);
                        }
                        if (above[k] >= 0) {
                            Lower(above[k], at);
                        }
                        if (below[k] >= 0) {
                            Lower(below[k], at);
                        }
                    }
                }

                // 完全に透明な画素は、つながりに依らず残す(境 = 自分の階調)。
                RowLoop.For(0, h, po, y => {
                    for (int k = first[y]; k < first[y + 1]; k++) {
                        if (open.IsClear(xs[k], y)) {
                            least[k] = own[k];
                        }
                    }
                });

                // 境 at で残る画素の隣 k は、at と自分の階調の大きい方で残る。
                void Lower(int k, int at) {
                    int through = Math.Max(own[k], at);
                    if (through < least[k]) {
                        least[k] = (ushort)through;
                        next[count + k] = head[through];
                        head[through] = count + k;
                    }
                }
            }
        }
    }
}
