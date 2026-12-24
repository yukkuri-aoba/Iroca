// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// 境の帯の「(領域, 画素の色) → (強さ, F)」の控え(組の控え)。強さ(<see cref="MaterialMap.SoftEdgeStrength"/>)と
    /// 混ぜ直しの F(<see cref="MaterialMap.SoftEdgeSource"/> を四捨五入した RGB)は、(帯・領域・画素の色) だけで決まる。
    /// 帯の升の画素は 1,000 万を超えることがあるが、異なる (領域, 色) の組は多くて数十万なので、組ごとに 1 つだけ持つ。
    /// 大きさは組の数で決まる(開番地法の表。負荷 0.5 以下)。
    /// <para>
    /// 作り方: 帯の升の領域の画素から異なる鍵 <see cref="KeyOf"/> を並列に集め(ヒープの外の 1 つの表へ、空き枠への CAS で入れて重複を除く。
    /// 行の中で直前と同じ鍵・スレッドごとに直近に見た鍵は飛ばす)、数えた組の数に合わせた表へ移す。値は、作った直後に
    /// <see cref="SoftEdgeKernel.FillPairs"/> が全部の組をまとめて求める。塗らない弱さの組の F だけは「まだ計算していない」印(0)のままで、要る所があれば計算して書く
    /// (同じ組へ別の仕事が同時に書いても、値は (帯・領域・色) だけで決まるので同じビット。4 バイトの揃った書き込みは割れない)。
    /// 出力は控えが無いときと 1 ビットも変わらない。
    /// </para>
    /// 寿命は <see cref="MaterialMap"/> の持つ控えの一覧と同じ(素材の地図 = 選択キャッシュが持つ地図と同じ)。持ち方は参照の数:
    /// 作った側(一覧)が 1 つ目を持ち、使う側は <see cref="MaterialMap.AcquireSoftPairs"/> で足し、<see cref="Release"/> で返す。
    /// 組が多すぎて作れなかった帯は、同じ鍵の「空の控え」(<see cref="IsEmpty"/>)を一覧に置き、毎回数え直さない(使う側へは null を返す)。
    /// </summary>
    internal sealed unsafe partial class SoftEdgePairMemo : IDisposable {
        // 鍵: 強さと F を決める入力。領域の表(Table)は帯を作るたびに新しい配列で、作った後は書き換えないので、参照が同じなら同じ帯。
        // 色移りの升(TintOn)は鍵に入れない: 色移りの升の領域は、強さの側でも F の側でも、この控えを引く前に別の式へ分かれる(引かない)。
        // 強さ・F が読むのは帯の一覧(Lists・Listed)・Table・Selected(どれも Table と同じ帯のもの)・Width・Lambda だけ。
        private readonly SoftEdgeRegion[] _table;
        private readonly double _width;
        private readonly double _lambda;
        private readonly int _w, _h;

        // 枠 1 つ = 鍵・強さ・F を隣り合わせの 16 バイトに置く(引いた枠の強さ・F が同じキャッシュ行に入る)。
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Slot {
            public long Key;
            public float Strength;
            public uint Source;
        }

        private readonly NativeBuffer _buffer;
        private readonly Slot* _slots;
        private readonly int _shift;            // 64 - 枠の数の log2
        private readonly int _mask;             // 枠の数 - 1
        private int _refs = 1;

        // 控えを持つ上限(速さと使う量の取り引きだけで、出力には効かない)。組の表は 1 つ 64MB(枠 4M・組 2M)まで。
        // 持つ数は、持つ帯の数まで(空の控えを含む)・合計は画素数 × 3 バイト(16〜96MB の間)まで。
        // 下限が要るのは小さい画像: 1024² の 3MB では、2MB の表を 2 つ持てず、ゾーンが 2 つあるだけで毎回追い出し合う。
        internal const long MaxTableBytes = 64L << 20;
        internal const int BytesPerSlot = 16;
        internal static long BudgetBytesFor(long pixels) => Math.Min(Math.Max(pixels * 3, 16L << 20), 96L << 20);

        /// <summary>組が多すぎて作れなかった帯の印(表は無い。<see cref="Find"/> は使えない)。</summary>
        public bool IsEmpty => _buffer == null;

        /// <summary>異なる組の数。</summary>
        public int Count { get; }

        /// <summary>この控えがヒープの外に持つバイト数。</summary>
        public long Bytes => _buffer != null ? _buffer.Bytes : 0L;

        private SoftEdgePairMemo(SoftEdgeRegion[] table, double width, double lambda, int w, int h, NativeBuffer buffer, int slots, int count) {
            _table = table;
            _width = width;
            _lambda = lambda;
            _w = w;
            _h = h;
            Count = count;
            if (buffer != null) {
                _buffer = buffer;
                _slots = (Slot*)buffer.Ptr;
                _shift = 64 - Log2(slots);
                _mask = slots - 1;
            }
        }

        /// <summary>強さ・F を決める入力(帯・幅・クリックの倍率・画像の大きさ)が同じか。</summary>
        public bool Matches(SoftEdgeRegion[] table, double width, double lambda, int w, int h) {
            return IsOf(table) && _width == width && _lambda == lambda && _w == w && _h == h;
        }

        /// <summary>領域の表が table の帯の控えか。</summary>
        public bool IsOf(SoftEdgeRegion[] table) => ReferenceEquals(_table, table);

        public SoftEdgePairMemo AddRef() {
            if (Interlocked.Increment(ref _refs) <= 1) {
                Interlocked.Decrement(ref _refs);
                throw new ObjectDisposedException(nameof(SoftEdgePairMemo));
            }
            return this;
        }

        /// <summary>使う側の後始末(<see cref="Release"/> と同じ。`using` で書く)。</summary>
        public void Dispose() => Release();

        public void Release() {
            int left = Interlocked.Decrement(ref _refs);
            if (left > 0) {
                return;
            }
            if (left < 0) {
                Interlocked.Increment(ref _refs);
                throw new InvalidOperationException("組の控えの参照を返しすぎました");
            }
            _buffer?.Release();
        }

        /// <summary>組の鍵(領域の番号と画素の RGB。0〜255)。</summary>
        public static long KeyOf(int region, int r, int g, int b) {
            return ((long)region << 24) | (uint)((r << 16) | (g << 8) | b);
        }

        /// <summary>鍵の枠の番号。組が無ければ -1(使う側は控えずに計算する)。</summary>
        public int Find(long key) {
            int slot = (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> _shift);
            while (true) {
                long k = _slots[slot].Key;
                if (k == key) {
                    return slot;
                }
                if (k < 0L) {
                    return -1;
                }
                slot = (slot + 1) & _mask;
            }
        }

        /// <summary>枠の数(空きを含む)。</summary>
        public int SlotCount => _mask + 1;

        /// <summary>枠の鍵(<see cref="KeyOf"/>)。空きは負。</summary>
        public long KeyAt(int slot) => _slots[slot].Key;

        /// <summary>枠の強さの置き場(作った直後 = まとめて求める前は、全ビット 1)。</summary>
        public float* StrengthAt(int slot) => &_slots[slot].Strength;

        /// <summary>枠の F の置き場(0 = まだ計算していない、0 でなければ <see cref="Pack"/> した RGB)。</summary>
        public uint* SourceAt(int slot) => &_slots[slot].Source;

        /// <summary>四捨五入した F(RGB。0〜255)を値にする。0 にならない(印のビットを立てる)。</summary>
        public static uint Pack(int r, int g, int b) {
            return 0x01000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }

        private static int Log2(int pow2) {
            int n = 0;
            while ((1 << n) < pow2) {
                n++;
            }
            return n;
        }

        /// <summary>
        /// 控えの上限(maxTableBytes。表の大きさ)に収まる最大の組の数(負荷 0.5)。0 なら控えは作れない。
        /// </summary>
        internal static int MaxPairsFor(long maxTableBytes) {
            long slots = Math.Min(maxTableBytes, MaxTableBytes) / BytesPerSlot;
            int pow2 = 1;
            while ((long)pow2 * 2 <= slots && pow2 < (1 << 30)) {
                pow2 *= 2;
            }
            return slots < 2 ? 0 : pow2 / 2;
        }

        /// <summary>
        /// 組の控えを作る(値は全部「まだ計算していない」)。帯の升の領域(listed の付いた領域)の画素から異なる (領域, 色) の組を集め、
        /// 組の数が maxPairs を超えるか 0 なら、空の控え(<see cref="IsEmpty"/>)を返す。labels は画素ごとの領域番号、rgba は画素ごとの 4 バイト(R, G, B, A)。
        /// </summary>
        public static SoftEdgePairMemo TryBuild(bool[] listed, SoftEdgeRegion[] table, double width, double lambda, int* labels, byte* rgba, int w, int h, int maxPairs) {
            return CollectWithin(listed, table, width, lambda, labels, rgba, w, h, new Box { MaxX = w - 1, MaxY = h - 1 }, maxPairs);
        }

        // 範囲 box の画素から集める。集める表は、ふつうの帯が収まる大きさから始める(上限の大きさは、書き始めるだけで数 ms かかる)。あふれたら上限で集め直す。
        private static SoftEdgePairMemo CollectWithin(bool[] listed, SoftEdgeRegion[] table, double width, double lambda, int* labels, byte* rgba, int w, int h, Box box, int maxPairs) {
            int first = Math.Min(maxPairs, FirstMaxPairs);
            SoftEdgePairMemo built = TryCollect(listed, table, width, lambda, labels, rgba, w, h, box, first);
            return built.IsEmpty && first < maxPairs ? TryCollect(listed, table, width, lambda, labels, rgba, w, h, box, maxPairs) : built;
        }

        // 集める画素の範囲(両端を含む)。
        private struct Box {
            public int MinX, MinY, MaxX, MaxY;
        }

        // count 個の組が入る空の表(鍵 = 空き・強さと F = 未計算の印)。
        private static SoftEdgePairMemo Allocate(SoftEdgeRegion[] table, double width, double lambda, int w, int h, int count) {
            int slots = SlotsFor(count);
            var buffer = new NativeBuffer((long)slots * BytesPerSlot, NativeUsage.Selection);
            Slot* filled = (Slot*)buffer.Ptr;
            for (int k = 0; k < slots; k++) {
                filled[k].Key = -1L;
                filled[k].Strength = BitConverter.Int32BitsToSingle(-1);
                filled[k].Source = 0u;
            }
            return new SoftEdgePairMemo(table, width, lambda, w, h, buffer, slots, count);
        }

        // 表に無い鍵を入れ、枠の番号を返す(作っている間だけ。1 つの仕事から呼ぶ)。
        private int Insert(long key) {
            int slot = (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> _shift);
            while (_slots[slot].Key >= 0L) {
                slot = (slot + 1) & _mask;
            }
            _slots[slot].Key = key;
            return slot;
        }

        /// <summary>枠の組の値が、まだ計算していない印のままか(強さの印。空きの枠も真)。</summary>
        public bool IsUnset(int slot) => BitConverter.SingleToInt32Bits(_slots[slot].Strength) == -1;

        // 最初に試す組の数の上限(集める表 4MB)。集め直すかどうかだけで、結果には効かない。
        private const int FirstMaxPairs = 1 << 18;

        private static SoftEdgePairMemo TryCollect(bool[] listed, SoftEdgeRegion[] table, double width, double lambda, int* labels, byte* rgba, int w, int h, Box box, int maxPairs) {
            if (maxPairs <= 0) {
                return new SoftEdgePairMemo(table, width, lambda, w, h, null, 0, 0);
            }
            // 集める表(鍵だけ。ヒープの外。大きさは上限の組の数 × 2 の枠)。スレッドをまたいで 1 つを共有し、鍵は CAS で空き枠へ入れる
            // (managed の集合をスレッドごとに作ると、LOH の使い捨てが GC を呼び、あとの段の時間に載る)。入れた数が上限を超えたら全員が止める。
            int tempSlots = SlotsFor(maxPairs);
            int tempMask = tempSlots - 1;
            int tempShift = 64 - Log2(tempSlots);
            var tempBuffer = new NativeBuffer((long)tempSlots * sizeof(long), NativeUsage.Selection);
            long* tempKeys = (long*)tempBuffer.Ptr;
            new Span<byte>((void*)tempKeys, checked(tempSlots * sizeof(long))).Fill(0xFF);
            int count = 0;
            int over = 0;
            try {
                var po = CoreParallelism.Options();
                Parallel.For(box.MinY, box.MaxY + 1, po, () => new long[RecentSlots], (y, loopState, recent) => {
                    if (Volatile.Read(ref over) != 0) {
                        loopState.Stop();
                        return recent;
                    }
                    int* rowLabels = labels + (long)y * w;
                    byte* row = rgba + (long)y * w * 4;
                    long last = -1L;
                    for (int x = box.MinX; x <= box.MaxX; x++) {
                        int label = rowLabels[x];
                        if (!listed[label]) {
                            continue;
                        }
                        byte* p = row + (long)x * 4;
                        long key = KeyOf(label, p[0], p[1], p[2]);
                        if (key == last) {
                            continue;
                        }
                        last = key;
                        int r = (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> (64 - RecentBits));
                        if (recent[r] == key + 1) {
                            continue;   // このスレッドが直近に入れた(または見つけた)鍵(0 を空きにするため +1 して持つ)
                        }
                        recent[r] = key + 1;
                        int slot = (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> tempShift);
                        while (true) {
                            long k = Volatile.Read(ref tempKeys[slot]);
                            if (k == key) {
                                break;
                            }
                            if (k < 0L) {
                                if (Interlocked.CompareExchange(ref tempKeys[slot], key, -1L) == -1L) {
                                    if (Interlocked.Increment(ref count) > maxPairs) {
                                        Volatile.Write(ref over, 1);
                                        loopState.Stop();
                                        return recent;
                                    }
                                    break;
                                }
                                if (Volatile.Read(ref tempKeys[slot]) == key) {
                                    break;   // 同時に同じ鍵を別のスレッドが入れた
                                }
                            }
                            slot = (slot + 1) & tempMask;
                        }
                    }
                    return recent;
                }, recent => { });
                if (over != 0 || count == 0) {
                    return new SoftEdgePairMemo(table, width, lambda, w, h, null, 0, 0);
                }
                // 数えた組の数に合わせた表(値つき)へ移す。
                SoftEdgePairMemo built = Allocate(table, width, lambda, w, h, count);
                for (int t = 0; t < tempSlots; t++) {
                    if (tempKeys[t] >= 0L) {
                        built.Insert(tempKeys[t]);
                    }
                }
                return built;
            } finally {
                tempBuffer.Release();
            }
        }

        // 組の数 count を負荷 0.5 以下で入れる 2 の冪の枠の数(2 以上)。
        private static int SlotsFor(int count) {
            int slots = 2;
            while (slots < count * 2) {
                slots *= 2;
            }
            return slots;
        }

        // スレッドごとの「直近に見た鍵」の直接写像(表を引き直さないため。結果には効かない)。
        private const int RecentBits = 10;
        private const int RecentSlots = 1 << RecentBits;
    }
}
