// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// 領域ごとの「近くの領域」の一覧。領域 X の一覧 = X からなだらかな接触だけを伝って届く領域のうち、X の色の箱との隙間が打ち切りの幅より
    /// 小さいもの(X 自身を含む。番号の昇順)。
    /// 地図・打ち切りの幅・接触の判定だけで決まり、選択・許容範囲・ゾーンに依らない。そこで素材の地図(<see cref="MaterialMap.NearRegions"/>)が 1 つ持ち、
    /// 領域ごとに、初めて要ったときに 1 度だけ作る(<see cref="Ensure"/>)。全部のゾーンの境の帯が同じ一覧を読む。
    /// <para>
    /// 一覧の合計は領域の数のほぼ 2 乗で増えうるので、番号の差分を可変長(7 ビットずつ。差が 128 未満なら 1 バイト)で詰め、中身が同じ一覧は 1 つだけ持つ。
    /// 詰めた並びは、作った回ごとに 1 本(ページ)。ページは作った後に書き換えないので、読む側は lock しない。
    /// </para>
    /// 寿命は素材の地図と同じ。管理ヒープに置くのは、地図を手放した後も、使っている途中の帯(<see cref="MaterialMap.SoftEdge"/>)が読むため。
    /// </summary>
    internal sealed unsafe class NearRegionLists {
        /// <summary>打ち切りの幅(色の階調)。</summary>
        public readonly double Reach;
        /// <summary>接触の判定を広げる診断の切り替え(<see cref="DebugCaptureHooks.SoftEdgeAny"/>)を立てて作ったか。</summary>
        public readonly bool ContactAny;

        private readonly int _regionCount;
        private readonly Graph _graph;
        private readonly object _gate = new object();
        private readonly long[] _at;                // 領域 → (ページの番号 << 32) | ページの中の位置。負 = まだ作っていない
        private byte[][] _pages = new byte[0][];    // 増やすときは新しい配列へ差し替える(読む側は lock しない)

        /// <summary>
        /// 領域は 1〜regionCount。boxOf は領域の色の箱(最小・最大。0xBBGGRR)、neighborStart・neighbors は領域の隣の一覧(CSR)、
        /// isSoft は隣の一覧の k 番目がなだらかな接触か。
        /// </summary>
        public NearRegionLists(int regionCount, Func<int, (int min, int max)> boxOf, int[] neighborStart, int[] neighbors, Func<int, bool> isSoft,
            double reach, bool contactAny) {
            Reach = reach;
            ContactAny = contactAny;
            _regionCount = regionCount;
            _graph = new Graph(regionCount, boxOf, neighborStart, neighbors, isSoft, reach);
            _at = new long[_regionCount + 1];
            _at.AsSpan().Fill(-1L);
        }

        /// <summary>詰めた一覧の合計のバイト数(計測用)。</summary>
        public long Bytes {
            get {
                long sum = 0;
                foreach (byte[] page in Volatile.Read(ref _pages)) {
                    sum += page.Length;
                }
                return sum;
            }
        }

        /// <summary>
        /// 印の付いた領域(長さは領域の数 + 1)の一覧を、無いものだけ作る。読む前に必ず呼ぶ。
        /// <para>
        /// 「届く範囲」(色の箱を隙間の上限だけ広げたもの)が同じ領域どうしは、片方の一覧にもう片方が載っていれば、一覧の中身も同じになる
        /// (一覧 = 範囲に掛かる領域だけを伝って届く集まりで、範囲が同じなら、同じ集まりの中のどこから始めても同じ)。そこで範囲ごとにまとめ、
        /// 探索は集まりごとに 1 回だけ回す。範囲が違っても中身が同じ一覧は多いので、同じ並びは 1 つだけ持つ
        /// (4096 の黒い布で、3.5 万の領域の一覧が 555 種類・2,200 万項目が 150 万項目)。
        /// </para>
        /// </summary>
        public void Ensure(bool[] wanted) {
            lock (_gate) {
                int missing = 0;
                for (int r = 1; r <= _regionCount; r++) {
                    if (wanted[r] && _at[r] < 0L) {
                        missing++;
                    }
                }
                if (missing == 0) {
                    return;
                }
                var todo = new int[missing];
                var ranges = new long[missing];
                for (int r = 1, k = 0; r <= _regionCount; r++) {
                    if (wanted[r] && _at[r] < 0L) {
                        todo[k] = r;
                        ranges[k++] = _graph.RangeOf(r);
                    }
                }
                Array.Sort(ranges, todo);
                // 範囲が同じ領域は同じ塊に入れる(塊の境は、範囲の変わり目まで後ろへずらす)。塊どうしは独立なので並列に回す。
                int chunkSize = Math.Max(16, missing / (Math.Max(1, Environment.ProcessorCount) * 8));
                var chunkStart = new List<int> { 0 };
                for (int k = chunkSize; k < missing; k++) {
                    if (k - chunkStart[chunkStart.Count - 1] >= chunkSize && ranges[k] != ranges[k - 1]) {
                        chunkStart.Add(k);
                    }
                }
                int chunks = chunkStart.Count;
                chunkStart.Add(missing);
                var made = new Made[chunks];
                var listOf = new int[_regionCount + 1];     // 領域 → 塊の中の一覧の番号 + 1(0 = この回では作っていない)
                var chunkOf = new int[_regionCount + 1];
                Parallel.For(0, chunks, CoreParallelism.Options(), () => new Scratch(_regionCount), (c, state, scratch) => {
                    scratch.Length = 0;
                    var starts = new List<int>();
                    for (int k = chunkStart[c]; k < chunkStart[c + 1]; k++) {
                        if (listOf[todo[k]] != 0) {
                            continue;       // 同じ範囲の前の領域の探索で届いた
                        }
                        _graph.Reach(todo[k], scratch);
                        starts.Add(scratch.Length);
                        scratch.AppendFound();
                        // 書くのは範囲が同じ領域だけなので、ほかの塊の仕事とは重ならない。
                        for (int f = 0; f < scratch.Count; f++) {
                            int found = scratch.Found[f];
                            if (_graph.RangeOf(found) == ranges[k]) {
                                listOf[found] = starts.Count;
                                chunkOf[found] = c;
                            }
                        }
                    }
                    starts.Add(scratch.Length);
                    made[c] = new Made { Packed = scratch.Packed.AsSpan(0, scratch.Length).ToArray(), Starts = starts };
                    return scratch;
                }, scratch => { });
                // 中身が同じ一覧をまとめ、新しいものだけを 1 本のページに並べる。
                int page = _pages.Length, length = 0;
                var fresh = new List<(int chunk, int from, int bytes)>();
                var place = new long[chunks][];
                for (int c = 0; c < chunks; c++) {
                    place[c] = new long[made[c].Starts.Count - 1];
                    for (int k = 0; k < place[c].Length; k++) {
                        int from = made[c].Starts[k], bytes = made[c].Starts[k + 1] - from;
                        ReadOnlySpan<byte> packed = made[c].Packed.AsSpan(from, bytes);
                        ulong hash = HashOf(packed);
                        if (_known.TryGetValue(hash, out Known known) && known.Bytes == bytes && BytesAt(known, page, fresh, made).SequenceEqual(packed)) {
                            place[c][k] = known.At;
                            continue;
                        }
                        long at = ((long)page << 32) | (uint)length;
                        // ハッシュだけが同じ別の一覧(まず無い)は、まとめずに両方を持つ。覚えるのは先のもの。
                        if (known.Bytes == 0) {
                            _known.Add(hash, new Known { At = at, Bytes = bytes, Fresh = fresh.Count });
                        }
                        fresh.Add((c, from, bytes));
                        place[c][k] = at;
                        length = checked(length + bytes);
                    }
                }
                if (length > 0) {
                    var joined = new byte[length];
                    int to = 0;
                    foreach ((int chunk, int from, int bytes) in fresh) {
                        Buffer.BlockCopy(made[chunk].Packed, from, joined, to, bytes);
                        to += bytes;
                    }
                    var pages = new byte[page + 1][];
                    Array.Copy(_pages, pages, page);
                    pages[page] = joined;
                    Volatile.Write(ref _pages, pages);
                }
                for (int r = 1; r <= _regionCount; r++) {
                    if (listOf[r] != 0 && _at[r] < 0L) {
                        _at[r] = place[chunkOf[r]][listOf[r] - 1];
                    }
                }
            }
        }

        // 塊 1 つが作った一覧(詰めた並びと、一覧ごとの始まり。最後に終わりを足してある)。
        private struct Made {
            public byte[] Packed;
            public List<int> Starts;
        }

        // 持っている一覧の控え: 詰めた並びのハッシュ → 置き場・長さ・(作っている途中のページにあるときの)順番。
        private struct Known {
            public long At;
            public int Bytes;
            public int Fresh;
        }

        private readonly Dictionary<ulong, Known> _known = new Dictionary<ulong, Known>();

        private ReadOnlySpan<byte> BytesAt(Known known, int buildingPage, List<(int chunk, int from, int bytes)> fresh, Made[] made) {
            int page = (int)(known.At >> 32);
            return page == buildingPage
                ? made[fresh[known.Fresh].chunk].Packed.AsSpan(fresh[known.Fresh].from, known.Bytes)
                : _pages[page].AsSpan((int)known.At, known.Bytes);
        }

        private static ulong HashOf(ReadOnlySpan<byte> bytes) {
            ulong hash = 14695981039346656037UL;
            foreach (byte b in bytes) {
                hash = (hash ^ b) * 1099511628211UL;
            }
            return hash;
        }

        /// <summary>
        /// 領域 region の一覧の見分け(<see cref="Ensure"/> した領域だけ)。同じ値なら、一覧の中身も同じ。
        /// </summary>
        public long IdentityOf(int region) => _at[region];

        /// <summary>
        /// 領域 region の一覧の置き場(<see cref="Ensure"/> した領域だけ)。戻り値の at バイト目から、番号の差分が count 個並ぶ(最初の 1 つは番号そのもの)。
        /// 読み方: 128 以上のバイトは下の 7 ビットに続きがある(<see cref="ReadRest"/>)。
        /// </summary>
        public byte[] Page(int region, out int at, out int count) {
            long where = _at[region];
            byte[] page = Volatile.Read(ref _pages)[(int)(where >> 32)];
            at = (int)where;
            count = 0;
            int shift = 0;
            byte b;
            do {
                b = page[at++];
                count |= (b & 127) << shift;
                shift += 7;
            } while (b >= 128);
            return page;
        }

        /// <summary>続きのある値の残り。first は読んだ最初のバイト(128 以上)、p はその次を指す。</summary>
        public static int ReadRest(int first, ref byte* p) {
            int value = first & 127, shift = 7;
            byte b;
            do {
                b = *p++;
                value |= (b & 127) << shift;
                shift += 7;
            } while (b >= 128);
            return value;
        }

        /// <summary>領域 region の一覧の長さ。</summary>
        public int CountOf(int region) {
            Page(region, out _, out int count);
            return count;
        }

        /// <summary>領域 region の一覧(番号の昇順)を配列で返す(検査用)。</summary>
        public int[] ToArray(int region) {
            byte[] page = Page(region, out int at, out int count);
            var ids = new int[count];
            fixed (byte* start = page) {
                byte* p = start + at;
                int id = 0;
                for (int k = 0; k < count; k++) {
                    int d = *p++;
                    if (d >= 128) {
                        d = ReadRest(d, ref p);
                    }
                    ids[k] = id += d;
                }
            }
            return ids;
        }

        /// <summary>印 from の付いた領域の一覧に載っている領域へ、印 into を付ける(from の一覧は <see cref="Ensure"/> 済み)。</summary>
        public void MarkListed(bool[] from, bool[] into) {
            // 書くのは true だけなので、同じ領域へ別の仕事が同時に書いてもよい。
            Parallel.For(1, _regionCount + 1, CoreParallelism.Options(), o => {
                if (!from[o]) {
                    return;
                }
                byte[] page = Page(o, out int at, out int count);
                fixed (byte* start = page) {
                    byte* p = start + at;
                    int id = 0;
                    for (int k = 0; k < count; k++) {
                        int d = *p++;
                        if (d >= 128) {
                            d = ReadRest(d, ref p);
                        }
                        into[id += d] = true;
                    }
                }
            });
        }

        /// <summary>印 of の付いた領域ごとに、一覧に any の印の領域が 1 つも載っていないか(<see cref="Ensure"/> した領域だけ)。中身が同じ一覧は 1 度だけ見る。</summary>
        public bool[] WithoutAny(bool[] of, bool[] any) {
            var without = new bool[_regionCount + 1];
            var known = new Dictionary<long, bool>();
            for (int r = 1; r <= _regionCount; r++) {
                if (!of[r]) {
                    continue;
                }
                if (!known.TryGetValue(_at[r], out bool none)) {
                    none = true;
                    byte[] page = Page(r, out int at, out int count);
                    fixed (byte* start = page) {
                        byte* p = start + at;
                        int id = 0;
                        for (int k = 0; k < count && none; k++) {
                            int d = *p++;
                            if (d >= 128) {
                                d = ReadRest(d, ref p);
                            }
                            none = !any[id += d];
                        }
                    }
                    known.Add(_at[r], none);
                }
                without[r] = none;
            }
            return without;
        }

        /// <summary>
        /// 探索が読む形に直した領域のつながり: なだらかな接触だけの隣の一覧(CSR)と、色の箱。
        /// 箱は成分ごとに 16 ビットの枠へ分けた 64 ビットで持ち、3 成分の比べを 1 回の引き算で済ませる。
        /// 探索は同じ隣を億の単位で見るので、接触の判定と箱のほどきを先に済ませておく。大きさは領域と隣の数。
        /// </summary>
        private sealed class Graph {
            // 枠ごとの最上位のビット。値は 0〜255 なので、これを足してから引くと、枠をまたぐ借りが起きず「引かれる数 >= 引く数」がこのビットに残る。
            private const ulong Guard = 0x0000800080008000UL;

            private readonly int[] _start;
            private readonly int[] _neighbors;
            private readonly ulong[] _low, _high;
            private readonly long[] _range;     // 届く範囲(箱を隙間の上限だけ広げたもの。下 24 ビットが下限・その上が上限の RGB)
            private readonly int _gapMax;

            public Graph(int n, Func<int, (int min, int max)> boxOf, int[] neighborStart, int[] neighbors, Func<int, bool> isSoft, double reach) {
                _start = new int[n + 2];
                for (int r = 1; r <= n; r++) {
                    int kept = 0;
                    for (int k = neighborStart[r]; k < neighborStart[r + 1]; k++) {
                        if (isSoft(k)) {
                            kept++;
                        }
                    }
                    _start[r + 1] = _start[r] + kept;
                }
                _neighbors = new int[_start[n + 1]];
                _low = new ulong[n + 1];
                _high = new ulong[n + 1];
                for (int r = 1; r <= n; r++) {
                    int at = _start[r];
                    for (int k = neighborStart[r]; k < neighborStart[r + 1]; k++) {
                        if (isSoft(k)) {
                            _neighbors[at++] = neighbors[k];
                        }
                    }
                    (int min, int max) = boxOf(r);
                    _low[r] = Spread(min);
                    _high[r] = Spread(max);
                }
                // 隙間は整数なので、「隙間 < reach」は「隙間 <= reach より小さい最大の整数」と同じ。0 未満(重なり)はいつも届く。
                _gapMax = (int)Math.Min(255.0, Math.Ceiling(reach) - 1.0);
                _range = new long[n + 1];
                for (int r = 1; r <= n; r++) {
                    (int min, int max) = boxOf(r);
                    long range = 0L;
                    for (int shift = 0; shift < 24; shift += 8) {
                        range |= (long)Math.Max(0, ((min >> shift) & 255) - _gapMax) << shift;
                        range |= (long)Math.Min(255, ((max >> shift) & 255) + _gapMax) << (shift + 24);
                    }
                    _range[r] = range;
                }
            }

            /// <summary>領域の「届く範囲」。範囲が同じ領域どうしは、つながっていれば一覧も同じ。</summary>
            public long RangeOf(int region) => _range[region];

            /// <summary>
            /// origin の一覧を求める(origin 自身を含む)。結果は scratch.Found の先頭 scratch.Count 個に、番号の昇順で入る
            /// (印のビットを下から読むので、並べ替えは要らない)。
            /// </summary>
            public void Reach(int origin, Scratch scratch) {
                int[] start = _start, neighbors = _neighbors, found = scratch.Found;
                ulong[] seen = scratch.Seen;
                Range(origin, out ulong low, out ulong high);
                int count = 0;
                found[count++] = origin;
                seen[origin >> 6] |= 1UL << (origin & 63);
                int wordMin = origin >> 6, wordMax = wordMin;
                for (int head = 0; head < count; head++) {
                    int at = found[head];
                    int end = start[at + 1];
                    for (int k = start[at]; k < end; k++) {
                        int nb = neighbors[k];
                        int word = nb >> 6;
                        ulong bit = 1UL << (nb & 63);
                        if ((seen[word] & bit) == 0UL && Within(nb, low, high)) {
                            seen[word] |= bit;
                            found[count++] = nb;
                            wordMin = Math.Min(wordMin, word);
                            wordMax = Math.Max(wordMax, word);
                        }
                    }
                }
                int n = 0;
                for (int word = wordMin; word <= wordMax; word++) {
                    ulong bits = seen[word];
                    if (bits == 0UL) {
                        continue;
                    }
                    seen[word] = 0UL;
                    do {
                        ulong lowest = bits & (~bits + 1UL);
                        found[n++] = (word << 6) + Bits.PopCount(lowest - 1UL);
                        bits ^= lowest;
                    } while (bits != 0UL);
                }
                scratch.Count = count;
            }

            // 起点の届く範囲を、Within に渡す形(成分ごとに 16 ビットの枠)にしたもの。
            private void Range(int origin, out ulong low, out ulong high) {
                low = Spread((int)(_range[origin] & 0xFFFFFFL));
                high = Spread((int)(_range[origin] >> 24)) | Guard;
            }

            // 領域 r の箱が、3 成分とも範囲に掛かるか。箱どうしの隙間(RGB の各成分の隙間の最大。重なる成分は 0)が打ち切りの幅より小さいことと同じ。
            private bool Within(int r, ulong low, ulong high) {
                return ((high - _low[r]) & ((_high[r] | Guard) - low) & Guard) == Guard;
            }

            private static ulong Spread(int rgb) {
                return (uint)(rgb & 255) | ((ulong)(uint)((rgb >> 8) & 255) << 16) | ((ulong)(uint)((rgb >> 16) & 255) << 32);
            }
        }

        // 並列の仕事ごとの作業用の並び(領域の数の 2 本と、詰めた一覧)。寿命は Ensure の 1 回の間だけ。
        private sealed class Scratch {
            /// <summary>届いた領域の印(1 領域 1 ビット)。番号の昇順に取り出しながら消すので、呼び出しの間はいつも全部 0。</summary>
            public readonly ulong[] Seen;
            /// <summary>届いた領域の並び(先頭 Count 個。探索の後は番号の昇順)。1 つの探索で届く領域は重ならないので、領域の数を超えない。</summary>
            public readonly int[] Found;
            public int Count;
            /// <summary>詰めた一覧(先頭 Length バイト。倍々に伸ばし、塊をまたいで使い回す)。</summary>
            public byte[] Packed = new byte[1024];
            public int Length;

            public Scratch(int regionCount) {
                Seen = new ulong[(regionCount >> 6) + 1];
                Found = new int[regionCount + 1];
            }

            /// <summary>Found の一覧(個数・番号の差分)を Packed の後ろへ足す。</summary>
            public void AppendFound() {
                long worst = Length + 5L * (Count + 1L);    // 1 つの値は多くて 5 バイト
                if (worst > Packed.Length) {
                    Array.Resize(ref Packed, checked((int)Math.Max(worst, 2L * Packed.Length)));
                }
                fixed (byte* start = Packed) {
                    byte* p = start + Length;
                    Write(ref p, (uint)Count);
                    int previous = 0;
                    for (int k = 0; k < Count; k++) {
                        Write(ref p, (uint)(Found[k] - previous));
                        previous = Found[k];
                    }
                    Length = (int)(p - start);
                }
            }

            private static void Write(ref byte* p, uint value) {
                while (value >= 128u) {
                    *p++ = (byte)(value | 128u);
                    value >>= 7;
                }
                *p++ = (byte)value;
            }
        }
    }
}
