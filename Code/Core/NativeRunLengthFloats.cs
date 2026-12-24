// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// w×h 個の float を、行ごとのランレングスでヒープの外に持つ(選択キャッシュの強さ。<see cref="SelectionCache"/>)。
    /// 可逆で、戻した値はビットまで元と同じ(値の比べは float でなくビットで行うので、−0 と +0・NaN のビットもそのまま戻る)。
    /// 選択の強さは、選んだ所の外が 0、内側が 1 の長い連なりで、縁だけが途中の値なので、全画素の float(4K で 64MB・8K で 256MB)
    /// より大幅に小さくなる。全部ばらばらの値でも、生の float に行の表とヘッダ(1 行あたり 2 語と 1 語)を足した大きさで収まる。
    ///
    /// 形式は 32bit 語の並び。先頭の h+1 語が行の表で、語 y が行 y の最初のトークンの位置(塊の先頭からの語の番号)、
    /// 語 h が全体の語数。行の中はトークンの並びで、行をまたがない:
    /// <list type="bullet">
    /// <item>ヘッダ 1 語。最上位ビットが 1 なら繰り返し、下位 31 ビットが画素数。</item>
    /// <item>繰り返しなら続く 1 語が値(のビット)。そのままなら続く画素数ぶんの語が値。</item>
    /// </list>
    /// 持ち方は <see cref="NativeFloatBuffer"/> と同じ参照の数(<see cref="NativeBuffer"/>。作った側が 1 つ目を持ち、写している間の
    /// 読み手は <see cref="AddRef"/> して持ち、<see cref="Release"/> で返す)。中身を書き換える <see cref="Write"/> は、ほかに
    /// 持ち主がいないとき(持ち主が確かめる)だけ呼ぶ。
    /// </summary>
    internal sealed unsafe class NativeRunLengthFloats : IDisposable {
        // 繰り返しのトークンにする最短の長さ。繰り返しは 2 語(ヘッダ・値)で、行の途中の連なりを繰り返しにすると、後ろに続く
        // そのままの画素にヘッダが 1 語要るので、合わせて 3 語。そのまま並べれば長さぶんの語なので、4 以上で得をし、3 では
        // 同じ(損はしない)。4 にしておくと、1 行の語数はどんな値の並びでも「画素数 + 1」を超えない(全部ばらばらで ヘッダ 1 語 +
        // 値)。出力に影響しない、格納形式の定数(どの値でも戻す値は同じ)。
        internal const int MinRepeat = 4;

        private const uint RepeatFlag = 0x80000000u;
        private const uint CountMask = 0x7FFFFFFFu;

        // 行の帯に分けて並列にするときの、1 本の帯の最小の画素数(1MB の float)。これより小さい画像は 1 本で回す
        // (帯を配る手間の方が大きい)。<see cref="NativeBuffer.CopyParallel"/> の帯(4MB)より小さいのは、1 画素の手間が
        // 写すだけより大きいから。分け方で結果は変わらない(行ごとに独立して書く)。
        private const long MinBandPixels = 1L << 18;

        private readonly NativeBuffer _mem;

        /// <summary>確保した語の数(使い回すかを持ち主が決めるため)。</summary>
        public long CapacityWords { get; }

        /// <summary>今の中身の幅・高さ(<see cref="Write"/> の前は 0)。</summary>
        public int Width { get; private set; }

        public int Height { get; private set; }

        /// <summary>今の中身が使っている語の数(行の表を含む)。</summary>
        public long UsedWords { get; private set; }

        /// <summary>確保した語の数だけの領域を作る(中身は空。<see cref="Write"/> で書く)。参照 1 で返る。</summary>
        public NativeRunLengthFloats(long capacityWords) {
            if (capacityWords <= 0) {
                throw new ArgumentOutOfRangeException(nameof(capacityWords));
            }
            CapacityWords = capacityWords;
            _mem = new NativeBuffer(capacityWords * sizeof(uint), NativeUsage.Selection);
        }

        /// <summary>いまの参照の数(持ち主が「自分だけが持っているか」を見るため)。</summary>
        public int RefCount => _mem.RefCount;

        /// <summary>確保したバイト数。</summary>
        public long Bytes => _mem.Bytes;

        /// <summary>参照を 1 つ足す(解放済みなら投げる)。</summary>
        public NativeRunLengthFloats AddRef() {
            _mem.AddRef();
            return this;
        }

        /// <summary>参照を 1 つ返す。最後の参照なら解放する。返しすぎは投げる。</summary>
        public void Release() => _mem.Release();

        /// <summary>持ち主が 1 つのときの後始末(<see cref="Release"/> と同じ)。</summary>
        public void Dispose() => Release();

        /// <summary>
        /// 1 回目の走査で数えた、書くのに要る大きさ。<see cref="RowStart"/> は行の表そのもの(h+1 個。語 y が行 y の始まり、
        /// 語 h が全体の語数)で、<see cref="Write"/> がそのまま塊の先頭へ写す。
        /// </summary>
        internal sealed class Layout {
            internal readonly int W, H;
            internal readonly uint[] RowStart;

            internal Layout(int w, int h, uint[] rowStart) {
                W = w;
                H = h;
                RowStart = rowStart;
            }

            /// <summary>全体の語数(行の表を含む)。</summary>
            internal long TotalWords => RowStart[H];
        }

        /// <summary>
        /// src(w×h 個)を圧縮したときの行ごとの語数を数える(行の帯で並列)。書くのは <see cref="Write"/>(同じ src で呼ぶ)。
        /// </summary>
        public static Layout Measure(float* src, int w, int h) {
            if (src == null) {
                throw new ArgumentNullException(nameof(src));
            }
            if (w <= 0 || h <= 0 || (long)w * h > int.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(w), $"寸法 {w}x{h}");
            }
            var rowStart = new uint[h + 1];
            uint* s = (uint*)src;
            ForRowBands(w, h, (y0, y1) => {
                for (int y = y0; y < y1; y++) {
                    rowStart[y + 1] = (uint)EncodeRow(s + (long)y * w, w, null);
                }
            });
            // 累積して、行の表の位置(塊の先頭からの語の番号)にする。行の表が先頭の h+1 語。
            ulong acc = (ulong)h + 1;
            rowStart[0] = (uint)acc;
            for (int y = 0; y < h; y++) {
                acc += rowStart[y + 1];
                if (acc > uint.MaxValue) {
                    throw new ArgumentOutOfRangeException(nameof(h), $"寸法 {w}x{h} は行の表に収まらない");
                }
                rowStart[y + 1] = (uint)acc;
            }
            return new Layout(w, h, rowStart);
        }

        /// <summary>
        /// src を圧縮して書く(行の帯で並列)。layout は同じ src を <see cref="Measure"/> したもので、大きさは
        /// <see cref="CapacityWords"/> 以下であること。ほかの持ち主がいないときだけ呼ぶ(読み手と同時に書かない)。
        /// </summary>
        public void Write(float* src, Layout layout) {
            uint* words = (uint*)_mem.Ptr;
            if (words == null) {
                throw new ObjectDisposedException(nameof(NativeRunLengthFloats));
            }
            if (src == null || layout == null) {
                throw new ArgumentNullException(src == null ? nameof(src) : nameof(layout));
            }
            if (layout.TotalWords > CapacityWords) {
                throw new ArgumentOutOfRangeException(nameof(layout), $"語数 {layout.TotalWords} が確保した {CapacityWords} を超える");
            }
            int w = layout.W, h = layout.H;
            uint[] rowStart = layout.RowStart;
            // 書いている途中で例外が出ても、前の寸法のまま読まれないように先に空にする。
            Width = 0;
            Height = 0;
            UsedWords = 0;
            fixed (uint* rs = rowStart) {
                Buffer.MemoryCopy(rs, words, (long)(h + 1) * sizeof(uint), (long)(h + 1) * sizeof(uint));
            }
            uint* s = (uint*)src;
            ForRowBands(w, h, (y0, y1) => {
                for (int y = y0; y < y1; y++) {
                    int n = EncodeRow(s + (long)y * w, w, words + rowStart[y]);
                    if (n != rowStart[y + 1] - rowStart[y]) {
                        throw new InvalidOperationException($"行 {y} の語数が数えたときと違う(数えた後に元の値が変わった)");
                    }
                }
            });
            Width = w;
            Height = h;
            UsedWords = layout.TotalWords;
        }

        /// <summary>数えてちょうどの大きさを確保し、書く(<see cref="Measure"/> → 確保 → <see cref="Write"/>)。</summary>
        public static NativeRunLengthFloats Encode(float* src, int w, int h) {
            var layout = Measure(src, w, h);
            var buf = new NativeRunLengthFloats(layout.TotalWords);
            try {
                buf.Write(src, layout);
            } catch {
                buf.Release();
                throw;
            }
            return buf;
        }

        /// <summary><see cref="Encode(float*, int, int)"/> の配列版(長さ w*h 以上)。</summary>
        public static NativeRunLengthFloats Encode(float[] src, int w, int h) {
            if ((long)w * h > src.Length) {
                throw new ArgumentOutOfRangeException(nameof(src));
            }
            fixed (float* p = src) {
                return Encode(p, w, h);
            }
        }

        /// <summary>
        /// 全画素(w×h 個)を dst へ戻す(行の帯で並列。dst の中身は問わない)。w・h が今の中身の寸法と違えば例外。
        /// </summary>
        public void CopyTo(float* dst, int w, int h) {
            uint* words = (uint*)_mem.Ptr;
            if (words == null) {
                throw new ObjectDisposedException(nameof(NativeRunLengthFloats));
            }
            if (w != Width || h != Height || w <= 0) {
                throw new ArgumentException($"寸法 {w}x{h} が中身の {Width}x{Height} と違う");
            }
            uint* d = (uint*)dst;
            ForRowBands(w, h, (y0, y1) => {
                for (int y = y0; y < y1; y++) {
                    DecodeRow(words + words[y], w, d + (long)y * w);
                }
            });
        }

        /// <summary>行 y の全画素(<see cref="Width"/> 個)を dst へ戻す。</summary>
        public void CopyRow(int y, float* dst) {
            uint* words = (uint*)_mem.Ptr;
            if (words == null) {
                throw new ObjectDisposedException(nameof(NativeRunLengthFloats));
            }
            if (y < 0 || y >= Height) {
                throw new ArgumentOutOfRangeException(nameof(y));
            }
            DecodeRow(words + words[y], Width, (uint*)dst);
        }

        /// <summary><see cref="CopyTo(float*, int, int)"/> の配列版(長さ w*h 以上)。</summary>
        public void CopyTo(float[] dst, int w, int h) {
            if ((long)w * h > dst.Length) {
                throw new ArgumentOutOfRangeException(nameof(dst));
            }
            fixed (float* p = dst) {
                CopyTo(p, w, h);
            }
        }

        /// <summary>
        /// 少数の画素だけを読む(右クリックの宛先を決める 5×5 画素など。indices は y*w+x)。範囲外は例外。
        /// 添字が同じ行で昇順に並んでいれば、行の中を続きからたどる(全画素を順に渡しても、全画素を戻すのと同じ手間)。
        /// </summary>
        public void ReadAt(int[] indices, float[] dst) {
            uint* words = (uint*)_mem.Ptr;
            if (words == null) {
                throw new ObjectDisposedException(nameof(NativeRunLengthFloats));
            }
            if (dst.Length < indices.Length) {
                throw new ArgumentOutOfRangeException(nameof(dst));
            }
            int w = Width;
            long len = (long)w * Height;
            int curY = -1, tokX = 0;
            uint* tok = null;
            fixed (float* dp = dst) {
                uint* d = (uint*)dp;
                for (int i = 0; i < indices.Length; i++) {
                    int k = indices[i];
                    if (k < 0 || k >= len) {
                        throw new ArgumentOutOfRangeException(nameof(indices));
                    }
                    int y = k / w, x = k - y * w;
                    if (y != curY || x < tokX) {
                        curY = y;
                        tok = words + words[y];
                        tokX = 0;
                    }
                    while (true) {
                        uint head = *tok;
                        int n = (int)(head & CountMask);
                        if (x < tokX + n) {
                            break;
                        }
                        tok += (head & RepeatFlag) != 0 ? 2 : 1 + n;
                        tokX += n;
                    }
                    d[i] = (*tok & RepeatFlag) != 0 ? tok[1] : tok[1 + (x - tokX)];
                }
            }
        }

        // 1 行(w 個)を圧縮する。dst が null なら数えるだけ。返すのはこの行の語数。値はビット(uint)で比べる。
        private static int EncodeRow(uint* s, int w, uint* dst) {
            int words = 0, x = 0, rawStart = 0;
            while (x < w) {
                uint v = s[x];
                int r = 1;
                while (x + r < w && s[x + r] == v) {
                    r++;
                }
                if (r < MinRepeat) {
                    x += r;   // そのままの並びに足す
                    continue;
                }
                words += PutRaw(s, rawStart, x - rawStart, dst, words);
                if (dst != null) {
                    dst[words] = RepeatFlag | (uint)r;
                    dst[words + 1] = v;
                }
                words += 2;
                x += r;
                rawStart = x;
            }
            words += PutRaw(s, rawStart, x - rawStart, dst, words);
            return words;
        }

        // そのままのトークン(ヘッダと値 n 個)を dst[at..] へ書く。n が 0 なら何も書かない。返すのは語数。
        private static int PutRaw(uint* s, int from, int n, uint* dst, int at) {
            if (n <= 0) {
                return 0;
            }
            if (dst != null) {
                dst[at] = (uint)n;
                Buffer.MemoryCopy(s + from, dst + at + 1, (long)n * sizeof(uint), (long)n * sizeof(uint));
            }
            return 1 + n;
        }

        // 1 行(w 個)を戻す。
        private static void DecodeRow(uint* t, int w, uint* d) {
            int x = 0;
            while (x < w) {
                uint head = *t;
                int n = (int)(head & CountMask);
                if ((head & RepeatFlag) != 0) {
                    uint v = t[1];
                    if (v == 0) {
                        new Span<uint>(d + x, n).Clear();
                    } else {
                        new Span<uint>(d + x, n).Fill(v);
                    }
                    t += 2;
                } else {
                    Buffer.MemoryCopy(t + 1, d + x, (long)n * sizeof(uint), (long)n * sizeof(uint));
                    t += 1 + n;
                }
                x += n;
            }
        }

        // 行 [0, h) を帯に分けて body(y0, y1) を回す。帯の数は CoreParallelism.Max() まで、1 本は MinBandPixels 以上。
        // メインスレッドから呼んでよい(呼んだスレッドも帯を受け持ち、終わるまで戻らない)。
        private static void ForRowBands(int w, int h, Action<int, int> body) {
            long pixels = (long)w * h;
            int bands = (int)Math.Min(Math.Min(CoreParallelism.Max(), h), Math.Max(1L, pixels / MinBandPixels));
            if (bands <= 1) {
                body(0, h);
                return;
            }
            Parallel.For(0, bands, CoreParallelism.Options(degree: bands), b => {
                int y0 = (int)((long)h * b / bands), y1 = (int)((long)h * (b + 1) / bands);
                body(y0, y1);
            });
        }
    }
}
