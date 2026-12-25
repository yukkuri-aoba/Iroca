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
        /// 選んだ半透明の画素ごとの、「選択に残るか」。不透明な選択にもスポイト位置にもつながらない半透明は塗らない
        /// (<see cref="DropDetachedTranslucent"/>)。不透明な選択かスポイト位置に隣り合う画素から、選んだ半透明を伝って広げて求める。
        /// 決めた領域・帯・除外マスクが同じ間は使える。
        /// </summary>
        internal sealed class TranslucentReach {
            // 数える半透明の画素の上限(1 画素に、作業 3 バイトと、選んだものだけ 16 バイト)。超える画像は強さの配列を作る道を使う。
            internal const int MaxPixels = 1 << 22;
            // 行を分ける 1 つの仕事の行の数(仕事の頭で 2 行を余分に求める)。
            private const int RowsPerTask = 64;

            private readonly int[] _first;          // 行の先頭の番号(長さ 行数 + 1)
            private readonly NativeBuffer _buffer;  // 列(ushort)・残るか(byte。0 か 1)の順。番号は行の順・列の昇順

            private TranslucentReach(int[] first) {
                _first = first;
                _buffer = new NativeBuffer(Math.Max(1L, first[first.Length - 1]) * (sizeof(ushort) + sizeof(byte)), NativeUsage.Selection);
            }

            private ushort* X => (ushort*)_buffer.Ptr;
            private byte* Kept => (byte*)(X + _first[_first.Length - 1]);

            internal void Release() => _buffer.Release();

            /// <summary>行 y の列 [x0, x1) の強さ row から、つながらない半透明を外す。</summary>
            public void Apply(int y, int x0, int x1, float* row) {
                ushort* xs = X;
                byte* kept = Kept;
                int end = _first[y + 1];
                for (int k = LowerBound(xs, _first[y], end, x0); k < end && xs[k] < x1; k++) {
                    if (kept[k] == 0) {
                        row[xs[k]] = 0f;
                    }
                }
            }

            /// <summary>2 つの境(null = 並びが空)で、並びにあるか・残るかが違う画素の (列, 行) を visit へ渡す。</summary>
            internal static void VisitDifferences(TranslucentReach a, TranslucentReach b, int h, System.Action<int, int> visit) {
                if (a == b) {
                    return;
                }
                for (int y = 0; y < h; y++) {
                    int i = a != null ? a._first[y] : 0, iEnd = a != null ? a._first[y + 1] : 0;
                    int j = b != null ? b._first[y] : 0, jEnd = b != null ? b._first[y + 1] : 0;
                    while (i < iEnd || j < jEnd) {
                        int xa = i < iEnd ? a.X[i] : int.MaxValue, xb = j < jEnd ? b.X[j] : int.MaxValue;
                        if (xa != xb || a.Kept[i] != b.Kept[j]) {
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
            /// 境を求める。rows = 画素の強さ、translucent = 画像の半透明の画素(数は <see cref="MaxPixels"/> 以下)、
            /// (keepX, keepY) = スポイト位置(無ければ負)。
            /// </summary>
            public static TranslucentReach Build(MaterialStrengthRows rows, TranslucentRows translucent, int w, int h, int keepX, int keepY, ParallelOptions po) {
                using var scratch = new WorkScratch();
                // 1) 選んだ半透明の画素を、行ごとに集める(置き場は画像の半透明の数から決めてある)。
                ushort* foundX = (ushort*)scratch.Byte(checked(translucent.Count * sizeof(ushort)), clear: false);
                byte* foundKept = scratch.Byte(translucent.Count, clear: false);
                var first = new int[h + 1];
                Parallel.ForEach(Partitioner.Create(0, h, RowsPerTask), po, rows.NewMemo, (range, _, memo) => {
                    Collect(rows, translucent, w, h, range.Item1, range.Item2, foundX, foundKept, first, memo);
                    return memo;
                }, _ => { });
                for (int y = 0; y < h; y++) {
                    first[y + 1] += first[y];
                }
                var reach = new TranslucentReach(first);
                try {
                    reach.Widen(rows, translucent, w, h, keepX, keepY, foundX, foundKept, scratch, po);
                } catch {
                    reach.Release();
                    throw;
                }
                return reach;
            }

            // 行 [y0, y1) の選んだ半透明の画素の、列と、4 近傍に不透明な選択があるか(直に残る)を書き、数を first[y + 1] へ書く。
            private static void Collect(MaterialStrengthRows rows, TranslucentRows translucent, int w, int h, int y0, int y1,
                ushort* foundX, byte* foundKept, int[] first, MaterialMap.SoftEdgeMemo memo) {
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
                        if (!Has(here, x) || !rows.IsTranslucent(x, y)) {
                            continue;
                        }
                        bool beside = (x > 0 && Has(here, x - 1) && !rows.IsTranslucent(x - 1, y))
                            || (x + 1 < w && Has(here, x + 1) && !rows.IsTranslucent(x + 1, y))
                            || (y > 0 && Has(up, x) && !rows.IsTranslucent(x, y - 1))
                            || (y + 1 < h && Has(down, x) && !rows.IsTranslucent(x, y + 1));
                        foundX[n] = (ushort)x;
                        foundKept[n++] = (byte)(beside ? 1 : 0);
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
                    rows.Row(at, x0, x1 + 1, row, memo);
                    for (int x = x0; x <= x1; x++) {
                        if (row[x] > 0f) {
                            set[x >> 6] |= 1UL << (x & 63);
                        }
                    }
                }
            }

            // 2) 集めた画素を詰めて並べ、つながりを伝って残る画素を広げる。
            private void Widen(MaterialStrengthRows rows, TranslucentRows translucent, int w, int h, int keepX, int keepY,
                ushort* foundX, byte* foundKept, WorkScratch scratch, ParallelOptions po) {
                int count = _first[h];
                if (count == 0) {
                    return;
                }
                ushort* xs = X;
                byte* kept = Kept;
                int[] first = _first;
                byte* sides = scratch.Byte(count, clear: false);        // 左右の隣も並びにあるか(HasLeft・HasRight)
                int* above = scratch.Int(count, clear: false), below = scratch.Int(count, clear: false);    // 上下の隣の番号(無ければ -1)
                const byte HasLeft = 1, HasRight = 2;
                RowLoop.For(0, h, po, y => {
                    for (int k = first[y], q = translucent.First[y]; k < first[y + 1]; k++, q++) {
                        xs[k] = foundX[q];
                        kept[k] = foundKept[q];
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
                    }
                });
                if (keepX >= 0 && keepX < w && keepY >= 0 && keepY < h) {
                    int k = LowerBound(xs, first[keepY], first[keepY + 1], keepX);
                    if (k < first[keepY + 1] && xs[k] == keepX) {
                        kept[k] = 1;
                    }
                }
                // 残ると分かった画素を積み、隣へ広げる。画素を積むのは、残ると分かったときの 1 回だけ。
                int* stack = scratch.Int(count, clear: false);
                int top = 0;
                for (int k = 0; k < count; k++) {
                    if (kept[k] != 0) {
                        stack[top++] = k;
                    }
                }
                while (top > 0) {
                    if ((top & 0xFFFF) == 0) {
                        po.CancellationToken.ThrowIfCancellationRequested();
                    }
                    int k = stack[--top];
                    if ((sides[k] & HasLeft) != 0) {
                        Keep(k - 1);
                    }
                    if ((sides[k] & HasRight) != 0) {
                        Keep(k + 1);
                    }
                    if (above[k] >= 0) {
                        Keep(above[k]);
                    }
                    if (below[k] >= 0) {
                        Keep(below[k]);
                    }
                }
                po.CancellationToken.ThrowIfCancellationRequested();

                // 完全に透明な画素は、つながりに依らず残す。
                RowLoop.For(0, h, po, y => {
                    for (int k = first[y]; k < first[y + 1]; k++) {
                        if (rows.IsClear(xs[k], y)) {
                            kept[k] = 1;
                        }
                    }
                });

                void Keep(int k) {
                    if (kept[k] == 0) {
                        kept[k] = 1;
                        stack[top++] = k;
                    }
                }
            }
        }
    }
}
