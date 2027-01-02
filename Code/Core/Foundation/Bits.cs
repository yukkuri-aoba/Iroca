// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Runtime.CompilerServices;

namespace Iroca {
    /// <summary>
    /// 1 画素 1 bit のビット列の下回り(0.4.0 の計画の 3-5 で、混色帯と選択キャッシュの鍵が別々に持っていた
    /// 実装を 1 つにした)。
    /// </summary>
    internal static class Bits {
        /// <summary>立っているビットの数。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int PopCount(ulong v) {
#if NETCOREAPP3_0_OR_GREATER
            return System.Numerics.BitOperations.PopCount(v);
#else
            v -= (v >> 1) & 0x5555555555555555UL;
            v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
            v = (v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((v * 0x0101010101010101UL) >> 56);
#endif
        }

        /// <summary>ビット列 bits の、[from, to) を立てる(ビット i は語 i &gt;&gt; 6 の i &amp; 63)。</summary>
        internal static unsafe void SetRange(ulong* bits, long from, long to) {
            if (to <= from) {
                return;
            }
            long first = from >> 6, last = (to - 1) >> 6;
            ulong head = ~0UL << (int)(from & 63), tail = ~0UL >> (int)(63 - ((to - 1) & 63));
            if (first == last) {
                bits[first] |= head & tail;
                return;
            }
            bits[first] |= head;
            for (long k = first + 1; k < last; k++) {
                bits[k] = ~0UL;
            }
            bits[last] |= tail;
        }

        /// <summary>1 行ぶんのビット列 row の、列 x から n 個(1〜63)のビット。列 x のビットが最下位に来る。x + n は行の幅まで。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static unsafe ulong Window(ulong* row, int x, int n) {
            int k = x >> 6, s = x & 63;
            ulong v = row[k] >> s;
            if (s + n > 64) {
                v |= row[k + 1] << (64 - s);
            }
            return v & ((1UL << n) - 1UL);
        }

        /// <summary>行に並ぶ 64 個のビット c のうち、±d(1〜63)以内に立っているビットがある位置。left・right は左右の隣の 64 個。</summary>
        internal static ulong Near(ulong left, ulong c, ulong right, int d) {
            if (c == ~0UL || (left | c | right) == 0UL) {
                return c;
            }
            ulong near = c;
            for (int j = 1; j <= d; j++) {
                near |= (c >> j) | (right << (64 - j)) | (c << j) | (left >> (64 - j));
            }
            return near;
        }

        /// <summary>1 行ぶんのビット列 row で、列 x 以上 x1 以下の、最初に立っているビットの列。無ければ x1 より大きい値。</summary>
        internal static unsafe int Next(ulong* row, int x, int x1) {
            if (x > x1) {
                return x;
            }
            int k = x >> 6, last = x1 >> 6;
            ulong v = row[k] & (~0UL << (x & 63));
            while (v == 0UL) {
                if (++k > last) {
                    return x1 + 1;
                }
                v = row[k];
            }
            return (k << 6) + PopCount((v & (~v + 1UL)) - 1UL);
        }
    }
}
