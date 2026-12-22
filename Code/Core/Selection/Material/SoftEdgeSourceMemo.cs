// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// 境の帯の混ぜ直しの「選んだ側の色 F」(<see cref="MaterialMap.SoftEdgeSource"/> を四捨五入した RGB)の、画素ごとの控え。
    /// F は (帯・領域・画素の色) だけで決まり、塗り先の色に依らない。色だけ変えた手は同じ帯を使い回すので、
    /// 近くの領域の数だけ <c>Math.Exp</c> を回す F の計算を、手ごとにやり直さずに済む。
    /// 同じ索引で、画素ごとの強さ(<see cref="MaterialMap.SoftEdgeStrength"/>。同じ鍵 = 帯・倍率・幅・画像の大きさで決まる)も控える(4 バイト。
    /// 許容範囲だけ動かした手が、強さの exp の和をやり直さずに済む)。
    /// 控えるのは帯の升の領域(近くの領域の一覧が空でない領域)の画素だけで、1 画素 4 バイトの詰めた並び(ヒープの外)。
    /// 場所は、1 画素 1 ビットの印(行ごとの語)と、語ごとの先頭の通し番号(その語より前の印の数)から引く。
    /// 値は 0 = まだ計算していない、0 でなければ <see cref="Pack"/> した RGB。値は決まっているので、同じ画素へ別の手が同時に
    /// 書いても同じ値になる(書くのは、その画素のある行を受け持つ仕事だけ)。出力は控えが無いときと 1 ビットも変わらない。
    /// 寿命は <see cref="MaterialMap"/> の持つ控えの一覧と同じ(素材の地図 = 選択キャッシュが持つ地図と同じ。地図を手放すとき一緒に手放す)。
    /// 持ち方は参照の数: 作った側(一覧)が 1 つ目を持ち、使う側は <see cref="MaterialMap.AcquireSoftSource"/> で足し、<see cref="Release"/> で返す。
    /// 上限(控えを持つかの判断)は <see cref="MaterialMap.AcquireSoftSource"/> が決める。
    /// </summary>
    internal sealed unsafe class SoftEdgeSourceMemo : IDisposable {
        // 鍵: F を決める入力。一覧の配列(Start・NearSelected)は作った帯のものを共有して読むだけなので、参照が同じなら中身も同じ。
        private readonly int[] _start;
        private readonly bool[] _nearSelected;
        private readonly double _width;
        private readonly double _lambda;
        private readonly int _w, _h;

        private readonly NativeBuffer _index;   // 印の語(ulong × 行 × 行ごとの語数)+ 語ごとの先頭の通し番号(int × 同じ数)
        private readonly NativeBuffer _values;  // 控えの値(uint × 印の数)
        private readonly ulong* _bits;
        private readonly int* _wordBase;
        private readonly uint* _entries;
        private readonly NativeBuffer _strengthBuffer;  // 強さの値(float × 印の数。F と同じ並び・同じ寿命)
        private readonly float* _strengths;
        private readonly int _wordsPerRow;
        private int _refs = 1;

        // 控えを持つ上限(速さと使う量の取り引きだけで、出力には効かない)。1 つの控えは帯の升の画素の数が画素数の半分まで
        // (かつ 8M 画素 = 32MB まで)、持つ数は 3 つまで・合計は画素数 × 3 バイト(かつ 96MB)まで。超える帯は控えずに今までどおり計算する。
        internal const int MaxHeld = 3;
        internal static long MaxEntriesFor(long pixels) => Math.Min(pixels / 2, 8L << 20);
        internal static long BudgetBytesFor(long pixels) => Math.Min(pixels * 3, 96L << 20);

        /// <summary>この控えがヒープの外に持つバイト数。</summary>
        public long Bytes { get; }

        private SoftEdgeSourceMemo(MaterialMap.SoftEdge edge, int w, int h, NativeBuffer index, NativeBuffer values, NativeBuffer strengths, int wordsPerRow, long entryCount) {
            _start = edge.Start;
            _nearSelected = edge.NearSelected;
            _width = edge.Width;
            _lambda = edge.Lambda;
            _w = w;
            _h = h;
            _index = index;
            _values = values;
            _strengthBuffer = strengths;
            _wordsPerRow = wordsPerRow;
            _bits = (ulong*)index.Ptr;
            _wordBase = (int*)((byte*)index.Ptr + (long)h * wordsPerRow * sizeof(ulong));
            _entries = (uint*)values.Ptr;
            _strengths = (float*)strengths.Ptr;
            Bytes = index.Bytes + values.Bytes + strengths.Bytes;
        }

        /// <summary>F を決める入力(帯の一覧・幅・クリックの倍率・画像の大きさ)が同じか。</summary>
        public bool Matches(MaterialMap.SoftEdge edge, int w, int h) {
            return ReferenceEquals(_start, edge.Start) && ReferenceEquals(_nearSelected, edge.NearSelected)
                && _width == edge.Width && _lambda == edge.Lambda && _w == w && _h == h;
        }

        public SoftEdgeSourceMemo AddRef() {
            if (Interlocked.Increment(ref _refs) <= 1) {
                Interlocked.Decrement(ref _refs);
                throw new ObjectDisposedException(nameof(SoftEdgeSourceMemo));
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
                throw new InvalidOperationException("帯の色の控えの参照を返しすぎました");
            }
            _index.Release();
            _values.Release();
            _strengthBuffer.Release();
        }

        /// <summary>四捨五入した F(RGB。0〜255)を値にする。0 にならない(印のビットを立てる)。</summary>
        public static uint Pack(int r, int g, int b) {
            return 0x01000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }

        /// <summary>画素 (x, y) の控えの置き場。帯の升の領域の画素でなければ null。</summary>
        public uint* SlotAt(int x, int y) {
            int index = EntryIndex(x, y);
            return index < 0 ? null : _entries + index;
        }

        /// <summary>
        /// 画素 (x, y) の強さ(<see cref="MaterialMap.SoftEdgeStrength"/>)の控えの置き場(F と同じ印の索引を共有する)。帯の升の領域の画素でなければ null。
        /// 値の並びは「まだ計算していない」印(符号ビットが立った値)で埋めてあり、<see cref="TryGetStrength"/> / <see cref="StoreStrength"/> で読み書きする。
        /// </summary>
        public float* StrengthSlotAt(int x, int y) {
            int index = EntryIndex(x, y);
            return index < 0 ? null : _strengths + index;
        }

        // 強さの未計算の印。強さは 0 以上(t は 0〜1 に収めた smoothstep、境の外れ値は 1f / 0f)なので、符号ビットが立った値は計算した値と混ざらない
        // (並びは全ビット 1 = 符号つきの NaN で埋める)。計算した値が符号ビットを持つことは無いが、持ってしまったら書かない(印と見分けがつかなくなるため)。

        /// <summary>控えに強さがあれば true(value に入れる)。</summary>
        public static bool TryGetStrength(float* slot, out float value) {
            uint bits = *(uint*)slot;
            if ((bits & 0x80000000u) != 0u) {
                value = 0f;
                return false;
            }
            value = *slot;
            return true;
        }

        /// <summary>
        /// 計算した強さを控えへ書く。同じ画素へ別の仕事が同時に書いても、強さは (帯・領域・画素の色) だけで決まる(鍵が同じなら同じ値)ので
        /// 同じビットが書かれるだけで、読む側は「印」か「確定した値」のどちらかを見る(4 バイトの揃った書き込みは割れない)。
        /// </summary>
        public static void StoreStrength(float* slot, float value) {
            if ((*(uint*)&value & 0x80000000u) != 0u) {
                return;
            }
            *slot = value;
        }

        // 画素 (x, y) の、詰めた並びの中の通し番号。印が無ければ -1。
        private int EntryIndex(int x, int y) {
            int word = y * _wordsPerRow + (x >> 6);
            ulong bits = _bits[word];
            int bit = x & 63;
            if (((bits >> bit) & 1UL) == 0UL) {
                return -1;
            }
            return _wordBase[word] + Bits.PopCount(bits & ((1UL << bit) - 1UL));
        }

        /// <summary>
        /// 控えを作る(値は全部「まだ計算していない」)。印の数を数えて上限(maxEntries)を超えるか 0 なら null。
        /// labels は画素ごとの領域番号(w × h)。帯の升の領域 = 近くの領域の一覧が空でない領域。
        /// </summary>
        public static SoftEdgeSourceMemo TryBuild(MaterialMap.SoftEdge edge, int* labels, int w, int h, long maxEntries) {
            int wordsPerRow = (w + 63) >> 6;
            long words = (long)h * wordsPerRow;
            var index = new NativeBuffer(words * (sizeof(ulong) + sizeof(int)), NativeUsage.Selection);
            ulong* bits = (ulong*)index.Ptr;
            int* wordBase = (int*)((byte*)index.Ptr + words * sizeof(ulong));
            int[] start = edge.Start;
            int[] rowCount = new int[h];
            var po = CoreParallelism.Options();
            Parallel.For(0, h, po, y => {
                ulong* row = bits + (long)y * wordsPerRow;
                int* rowLabels = labels + (long)y * w;
                int n = 0;
                for (int k = 0; k < wordsPerRow; k++) {
                    ulong word = 0UL;
                    int x1 = Math.Min(w, (k + 1) << 6);
                    for (int x = k << 6; x < x1; x++) {
                        int label = rowLabels[x];
                        if (start[label + 1] > start[label]) {
                            word |= 1UL << (x & 63);
                        }
                    }
                    row[k] = word;
                    n += Bits.PopCount(word);
                }
                rowCount[y] = n;
            });
            long total = 0;
            var rowStart = new long[h];
            for (int y = 0; y < h; y++) {
                rowStart[y] = total;
                total += rowCount[y];
            }
            if (total == 0 || total > maxEntries) {
                index.Release();
                return null;
            }
            Parallel.For(0, h, po, y => {
                ulong* row = bits + (long)y * wordsPerRow;
                int* baseRow = wordBase + (long)y * wordsPerRow;
                int run = (int)rowStart[y];
                for (int k = 0; k < wordsPerRow; k++) {
                    baseRow[k] = run;
                    run += Bits.PopCount(row[k]);
                }
            });
            var values = new NativeBuffer(total * sizeof(uint), NativeUsage.Selection);
            new Span<byte>((void*)values.Ptr, checked((int)values.Bytes)).Clear();
            var strengths = new NativeBuffer(total * sizeof(float), NativeUsage.Selection);
            new Span<byte>((void*)strengths.Ptr, checked((int)strengths.Bytes)).Fill(0xFF);
            return new SoftEdgeSourceMemo(edge, w, h, index, values, strengths, wordsPerRow, total);
        }
    }
}
