// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 境の帯の核(近くの領域の「面積 × 代表色への近さ」の和)から、強さ s と混ぜ直しの「選んだ側の色 F」を出す式と、組の控え
    /// (<see cref="SoftEdgePairMemo"/>)の全部の組をまとめて求める段(<see cref="FillPairs"/>)。
    /// 1 組ずつ求める <see cref="MaterialMap.SoftEdgeStrength"/>・<see cref="MaterialMap.SoftEdgeSource"/> と、和の項も足す順も同じなので、
    /// 結果は 1 ビットも変わらない(ハーネスの --self-check が突き合わせる)。
    /// </summary>
    internal static unsafe class SoftEdgeKernel {
        /// <summary>選んだ側の和 num・全部の和 den(0 より大きい)・選んだ側の倍率 lambda から、強さ。</summary>
        public static float Strength(double num, double den, double lambda) {
            double t = Math.Min(1.0, (lambda > 1.0 ? Vote(lambda * num, den - num) : num / den) / RegionMap.MajorityShare);
            return (float)(t * t * (3.0 - 2.0 * t));
        }

        /// <summary>
        /// 選んだ領域 1 つの面積の上限: 近くの選んでいない画素の数 = 選んでいない側の票の合計 un / いちばん近い物の近さ near。票は「近い色の画素の数」なので、上限が無いと、
        /// 色の離れた広い面が、面積だけで隣の別の色の部品を塗り替える。縁や点(<see cref="MaterialMap.AnchorArea"/>)より少ない数は、上限にしない。
        /// </summary>
        public static double MostArea(double un, double near) => Math.Max(un / near, MaterialMap.AnchorArea);

        // 選んだ側の票 sel(倍率を掛けた後)と選んでいない側の票 un の、選んだ側の割合。
        private static double Vote(double sel, double un) {
            return sel / (sel + un);
        }

        /// <summary>F を求める和。選んだ側・選んでいない側ごとの、重みと「重み × 代表色」。</summary>
        public struct Sums {
            public double Den, Sel, SelR, SelG, SelB, Un, UnR, UnG, UnB;

            /// <summary>領域 q の項を足す。k = 重み × 近さ、sel・un = そのうちの選んだ側・選んでいない側。</summary>
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            public void Add(SoftEdgeRegion* q, double k, double sel, double un) {
                Den += k;
                Sel += sel;
                SelR += sel * q->R;
                SelG += sel * q->G;
                SelB += sel * q->B;
                Un += un;
                UnR += un * q->R;
                UnG += un * q->G;
                UnB += un * q->B;
            }

            /// <summary>画素の色 r, g, b の F(成分ごとに 0〜255)。選んだ側か選んでいない側の和が 0 なら画素の色そのもの。</summary>
            public void Source(double lambda, double votes, int r, int g, int b, out float fr, out float fg, out float fb) {
                fr = r;
                fg = g;
                fb = b;
                if (!(Sel > 0.0) || !(Un > 0.0)) {
                    return;
                }
                double t = Math.Min(1.0, Vote(lambda * votes, Un) / RegionMap.MajorityShare);
                double rest = 1.0 - t * t * (3.0 - 2.0 * t);
                fr = (float)Math.Max(0.0, Math.Min(255.0, r + rest * (SelR / Sel - UnR / Un)));
                fg = (float)Math.Max(0.0, Math.Min(255.0, g + rest * (SelG / Sel - UnG / Un)));
                fb = (float)Math.Max(0.0, Math.Min(255.0, b + rest * (SelB / Sel - UnB / Un)));
            }
        }

        /// <summary>F を四捨五入して控えの値にする(<see cref="SoftEdgePairMemo.Pack"/>)。</summary>
        public static uint PackRounded(float fr, float fg, float fb) {
            return SoftEdgePairMemo.Pack(Mathf.Clamp(Mathf.RoundToInt(fr), 0, 255), Mathf.Clamp(Mathf.RoundToInt(fg), 0, 255), Mathf.Clamp(Mathf.RoundToInt(fb), 0, 255));
        }

        /// <summary>
        /// 組の控えの、まだ計算していない組(<see cref="SoftEdgePairMemo.IsUnset"/>。作った直後は全部)の強さと F を求めて書く。F は、強さが sourceMin より大きい組だけ(ほかは「まだ計算していない」のまま。使う所で要れば求める)。
        /// <para>
        /// 和の項の大半は指数関数で、項は (画素の色, 近くの領域, 核の幅) だけで決まる。同じ色の画素は多くの領域にまたがるので、組を色ごとにまとめ、
        /// 色ごとに 1 度求めた項を、その色の全部の組が使い回す(4096 の黒い布で 3.9 億回 → 1,450 万回)。足す順(領域の番号の昇順)は変えない。
        /// 同じ色・同じ幅で、近くの領域の一覧も同じ組(<see cref="NearRegionLists.IdentityOf"/>)は、和も同じなので 1 度だけ求める(同じ布で 10 万組 → 3 万組)。
        /// </para>
        /// </summary>
        public static void FillPairs(SoftEdgePairMemo memo, MaterialMap.SoftEdge edge, float sourceMin) {
            int pairs = 0, slots = memo.SlotCount;
            for (int s = 0; s < slots; s++) {
                pairs += memo.KeyAt(s) >= 0L && memo.IsUnset(s) ? 1 : 0;
            }
            if (pairs == 0) {
                return;
            }
            // 色のハッシュで組を区画へ分ける(数え上げ)。1 つの色は 1 つの区画に入り、区画どうしは独立なので並列に回せる。
            int bits = 0;
            while (bits < MaxBucketBits && (pairs >> bits) > PairsPerBucket) {
                bits++;
            }
            int buckets = 1 << bits;
            var start = new int[buckets + 1];
            for (int s = 0; s < slots; s++) {
                long key = memo.KeyAt(s);
                if (key >= 0L && memo.IsUnset(s)) {
                    start[BucketOf(key, bits) + 1]++;
                }
            }
            for (int b = 0; b < buckets; b++) {
                start[b + 1] += start[b];
            }
            using var orderBuffer = new NativeBuffer((long)pairs * sizeof(int), NativeUsage.Work);
            int* order = (int*)orderBuffer.Ptr;
            var next = new int[buckets];
            Array.Copy(start, next, buckets);
            for (int s = 0; s < slots; s++) {
                long key = memo.KeyAt(s);
                if (key >= 0L && memo.IsUnset(s)) {
                    order[next[BucketOf(key, bits)]++] = s;
                }
            }
            RowLoop.For(0, buckets, CoreParallelism.Options(), () => new Worker(edge, sourceMin), (b, worker) => {
                worker.Run(memo, order + start[b], start[b + 1] - start[b]);
                return worker;
            }, worker => worker.Dispose());
        }

        // 1 つの区画に入れる組の数のめやすと、区画の数の上限(2 の冪)。分け方だけで、結果には効かない。
        private const int PairsPerBucket = 64;
        private const int MaxBucketBits = 12;

        private static int BucketOf(long key, int bits) {
            uint color = (uint)(key & 0xFFFFFFL);
            return bits == 0 ? 0 : (int)((color * 0x9E3779B1u) >> (32 - bits));
        }

        // 並列の仕事ごとの作業用の並び。寿命は FillPairs の 1 回の間だけ。
        private sealed class Worker : IDisposable {
            // いまの色の、領域ごとの項。K = 重み × 近さ(負 = まだ求めていない)、Sel = そのうちの選んだ側(選んでいない領域なら 0)、Near = 近さ。
            private struct Term {
                public double K, Sel, Near;
            }

            private readonly MaterialMap.SoftEdge _edge;
            private readonly float _sourceMin;
            private readonly NativeBuffer _buffer;
            private readonly Term* _terms;
            private readonly int* _touched;     // いまの色で項を求めた領域(次の色の前に消す分だけ)
            private readonly Dictionary<long, int> _done = new Dictionary<long, int>();     // いまの色で求めた一覧 → 枠の番号
            private long[] _keys = new long[PairsPerBucket * 2];    // 区画の組。(色 << 32) | 枠の番号
            private float[] _widths = Array.Empty<float>();         // 組の領域の核の幅(GroupByWidth の並べ替えの鍵。添字は _keys と同じ)

            public Worker(MaterialMap.SoftEdge edge, float sourceMin) {
                _edge = edge;
                _sourceMin = sourceMin;
                int n = edge.Table.Length;
                _buffer = new NativeBuffer((long)n * (sizeof(Term) + sizeof(int)), NativeUsage.Work);
                _terms = (Term*)_buffer.Ptr;
                _touched = (int*)(_terms + n);
                for (int r = 0; r < n; r++) {
                    _terms[r].K = -1.0;
                }
            }

            public void Dispose() => _buffer.Release();

            /// <summary>区画の組(枠の番号 count 個)を、色ごとにまとめて求める。</summary>
            public void Run(SoftEdgePairMemo memo, int* slots, int count) {
                if (count > _keys.Length) {
                    _keys = new long[Math.Max(count, _keys.Length * 2)];
                }
                for (int k = 0; k < count; k++) {
                    _keys[k] = ((memo.KeyAt(slots[k]) & 0xFFFFFFL) << 32) | (uint)slots[k];
                }
                Array.Sort(_keys, 0, count);
                fixed (SoftEdgeRegion* table = _edge.Table) {
                    for (int k = 0; k < count;) {
                        long color = _keys[k] >> 32;
                        int r = (int)(color >> 16) & 255, g = (int)(color >> 8) & 255, b = (int)color & 255;
                        int touched = 0;
                        float inv = -1f;
                        _done.Clear();
                        GroupByWidth(memo, table, k, count);
                        for (; k < count && _keys[k] >> 32 == color; k++) {
                            int slot = (int)_keys[k], region = (int)(memo.KeyAt(slot) >> 24);
                            if (table[region].InvWidth != inv) {
                                // 項は核の幅でも変わる。幅の違う領域に移ったら、求め直す(同じ幅の組は続けて並んでいる)。
                                Forget(touched);
                                touched = 0;
                                _done.Clear();
                                inv = table[region].InvWidth;
                            }
                            long list = _edge.Lists.IdentityOf(region);
                            if (_done.TryGetValue(list, out int same)) {
                                *memo.StrengthAt(slot) = *memo.StrengthAt(same);
                                *memo.SourceAt(slot) = *memo.SourceAt(same);
                                continue;
                            }
                            touched = Pair(memo, slot, region, table, r, g, b, touched, out bool shareable);
                            if (shareable) {
                                _done.Add(list, slot);
                            }
                        }
                        Forget(touched);
                    }
                }
            }

            // from から始まる同じ色の組に、核の幅の違う領域が混ざっていれば、幅ごとに続くように並べ直す(交互に現れると、そのたびに項を求め直す)。
            private void GroupByWidth(SoftEdgePairMemo memo, SoftEdgeRegion* table, int from, int count) {
                long color = _keys[from] >> 32;
                float first = table[(int)(memo.KeyAt((int)_keys[from]) >> 24)].InvWidth;
                int to = from + 1;
                bool mixed = false;
                for (; to < count && _keys[to] >> 32 == color; to++) {
                    mixed |= table[(int)(memo.KeyAt((int)_keys[to]) >> 24)].InvWidth != first;
                }
                if (!mixed) {
                    return;
                }
                if (_widths.Length < _keys.Length) {
                    _widths = new float[_keys.Length];
                }
                for (int k = from; k < to; k++) {
                    _widths[k] = table[(int)(memo.KeyAt((int)_keys[k]) >> 24)].InvWidth;
                }
                // 同じ幅の中の順は、値に効かない(どの組も、項の和を領域の番号の昇順に取る)。
                Array.Sort(_widths, _keys, from, to - from);
            }

            private void Forget(int touched) {
                for (int t = 0; t < touched; t++) {
                    _terms[_touched[t]].K = -1.0;
                }
            }

            // 組 1 つを求める。shareable = 答えが (色, 一覧) だけで決まった(和が 0 で、領域が選ばれているかで決めた組は使い回さない)。
            private int Pair(SoftEdgePairMemo memo, int slot, int region, SoftEdgeRegion* table, int r, int g, int b, int touched, out bool shareable) {
                double inv = table[region].InvWidth;
                Term* terms = _terms;
                double num = 0.0, den = 0.0, near = 0.0;
                byte[] page = _edge.Lists.Page(region, out int at, out int count);
                fixed (byte* packed = page) {
                    byte* p = packed + at;
                    int id = 0;
                    for (int i = 0; i < count; i++) {
                        int step = *p++;    // 前の番号との差(NearRegionLists.Page)
                        if (step >= 128) {
                            step = NearRegionLists.ReadRest(step, ref p);
                        }
                        id += step;
                        Term* term = terms + id;
                        double k = term->K;
                        if (k < 0.0) {
                            SoftEdgeRegion* q = table + id;
                            double dr = r - q->R, dg = g - q->G, db = b - q->B;
                            double e = Math.Exp(-(dr * dr + dg * dg + db * db) * inv);
                            term->K = k = q->Weight * e;
                            term->Sel = q->SelectedWeight * e;
                            term->Near = e;
                            _touched[touched++] = id;
                        }
                        den += k;
                        num += term->Sel;
                        near = term->Sel > 0.0 ? near : Math.Max(near, term->Near);
                    }
                    shareable = den > 0.0;
                    if (!shareable) {
                        *memo.StrengthAt(slot) = _edge.Selected[region] ? 1f : 0f;
                        return touched;
                    }
                    double un = den - num;
                    if (num > 0.0 && un > 0.0 && near > 0.0) {
                        double most = SoftEdgeKernel.MostArea(un, near);
                        num = 0.0;
                        p = packed + at;
                        id = 0;
                        for (int i = 0; i < count; i++) {
                            int step = *p++;
                            if (step >= 128) {
                                step = NearRegionLists.ReadRest(step, ref p);
                            }
                            id += step;
                            num += Math.Min(table[id].SelectedWeight, most) * terms[id].Near;
                        }
                        den = num + un;
                    }
                    float strength = Strength(num, den, _edge.Lambda);
                    *memo.StrengthAt(slot) = strength;
                    if (strength == 1f) {
                        // 強さ 1 は「F = 画素の色 + (1 − 強さ) × …」の後ろの項が四捨五入に届かない(1e-5 階調に満たない)。
                        *memo.SourceAt(slot) = SoftEdgePairMemo.Pack(r, g, b);
                    } else if (strength > _sourceMin) {
                        Sums sums = default;
                        p = packed + at;
                        id = 0;
                        for (int i = 0; i < count; i++) {
                            int step = *p++;
                            if (step >= 128) {
                                step = NearRegionLists.ReadRest(step, ref p);
                            }
                            id += step;
                            // 選んだ領域の項は全部が選んだ側、選んでいない領域の項は全部が選んでいない側なので、引き算は丸めを生まない。
                            sums.Add(table + id, terms[id].K, terms[id].Sel, terms[id].K - terms[id].Sel);
                        }
                        sums.Source(_edge.Lambda, num, r, g, b, out float fr, out float fg, out float fb);
                        *memo.SourceAt(slot) = PackRounded(fr, fg, fb);
                    }
                }
                return touched;
            }
        }
    }
}
