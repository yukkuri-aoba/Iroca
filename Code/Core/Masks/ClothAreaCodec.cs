// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.IO;
using System.IO.Compression;

namespace Iroca {
    /// <summary>
    /// 布の場所(<see cref="MaskState.clothArea"/>)の保存の書き方。UV の島は境が長く、マスクの層の RLE(<see cref="MaskRle"/>)では
    /// 4K で 300〜500KB になるので、行どうしがよく似ることを使う専用の形にする。
    /// <para>
    /// 行ごとに「0 と 1 が入れ替わる列」(境。最初の列より前は 0)を並べ、前の行と比べて書く。
    /// (a) 本数が同じで、どの境も 63 以内しか動かなければ、印 0 と、境ごとの動き(ジグザグの 1 バイト)。
    /// (b) 違えば、印 1 と、本数(可変長)と、境ごとに「前の行の境の何本目と対応するか(0 = 対応なし)」(可変長)。対応ありは
    /// 動き(1 バイト)、対応なしは前の境からの距離(可変長)。対応は、左から 8 以内の前の行の境。
    /// </para>
    /// <para>
    /// 全体の形は「形式の番号(1 バイト)・幅・高さ(各 2 バイト、下位が先)」と、Deflate で縮めた「動きの長さ・(b) の長さ(各 4 バイト)・
    /// 印(行の数)・動き・(b)」を、つないで Base64 にしたもの。Deflate の出力は実行環境で変わりうるので、読んだ文字列は、
    /// 中身が変わらないかぎりそのまま書き戻す(<see cref="MaskWorkspace"/>)。
    /// </para>
    /// </summary>
    internal static unsafe class ClothAreaCodec {
        /// <summary>扱える一辺の最大。これより大きい寸法は書かず、読まない。</summary>
        internal const int MaxSide = 8192;

        private const byte Format = 1;
        private const int HeaderBytes = 5;
        // 動きで書ける境の動きの最大(ジグザグで 1 バイトに収まる)。
        private const int MaxMove = 63;
        // 対応する前の行の境とみなす距離。
        private const int MatchReach = 8;
        // 展開後の量の上限(壊れた文字列が大きなメモリを取らないように)。
        private const int MaxBodyBytes = 256 << 20;

        /// <summary>mask を保存の文字列にする。null か、一辺が <see cref="MaxSide"/> を超えるなら空文字列。</summary>
        public static string Encode(NativeBitMask mask) {
            if (mask == null || mask.Width > MaxSide || mask.Height > MaxSide) {
                return "";
            }
            int w = mask.Width, h = mask.Height;
            var marks = new byte[h];
            var moves = new MemoryStream();
            var raw = new MemoryStream();
            int[] previous = new int[w], current = new int[w];
            int previousCount = 0;
            for (int y = 0; y < h; y++) {
                int count = Boundaries(mask, y, current);
                bool near = count == previousCount;
                for (int i = 0; near && i < count; i++) {
                    near = Math.Abs(current[i] - previous[i]) <= MaxMove;
                }
                if (near) {
                    for (int i = 0; i < count; i++) {
                        moves.WriteByte(ZigZag(current[i] - previous[i]));
                    }
                } else {
                    marks[y] = 1;
                    WriteVar(raw, count);
                    int next = 0, last = 0;
                    for (int i = 0; i < count; i++) {
                        int x = current[i];
                        int match = next;
                        while (match < previousCount && previous[match] < x - MatchReach) {
                            match++;
                        }
                        if (match < previousCount && previous[match] <= x + MatchReach) {
                            WriteVar(raw, match - next + 1);
                            raw.WriteByte(ZigZag(x - previous[match]));
                            next = match + 1;
                        } else {
                            WriteVar(raw, 0);
                            WriteVar(raw, x - last);
                        }
                        last = x;
                    }
                }
                (previous, current) = (current, previous);
                previousCount = count;
            }

            var output = new MemoryStream();
            output.WriteByte(Format);
            output.WriteByte((byte)w);
            output.WriteByte((byte)(w >> 8));
            output.WriteByte((byte)h);
            output.WriteByte((byte)(h >> 8));
            using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true)) {
                WriteInt(deflate, (int)moves.Length);
                WriteInt(deflate, (int)raw.Length);
                deflate.Write(marks, 0, marks.Length);
                deflate.Write(moves.GetBuffer(), 0, (int)moves.Length);
                deflate.Write(raw.GetBuffer(), 0, (int)raw.Length);
            }
            return Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
        }

        /// <summary><see cref="Encode"/> の文字列を読む(参照 1)。空・壊れている・大きすぎる寸法なら null(例外は投げない)。</summary>
        public static NativeBitMask Decode(string text) {
            if (string.IsNullOrEmpty(text)) {
                return null;
            }
            NativeBitMask mask = null;
            bool done = false;
            try {
                byte[] data = Convert.FromBase64String(text);
                if (data.Length <= HeaderBytes || data[0] != Format) {
                    return null;
                }
                int w = data[1] | (data[2] << 8), h = data[3] | (data[4] << 8);
                if (w <= 0 || h <= 0 || w > MaxSide || h > MaxSide) {
                    return null;
                }
                byte[] body = Inflate(data, HeaderBytes, out int length);
                if (body == null || length < 8) {
                    return null;
                }
                long movesLength = ReadInt(body, 0), rawLength = ReadInt(body, 4);
                if (movesLength < 0 || rawLength < 0 || 8 + h + movesLength + rawLength != length) {
                    return null;
                }
                mask = NativeBitMask.Allocate(w, h);
                done = ReadRows(body, h, (int)movesLength, mask);
                return done ? mask : null;
            } catch (Exception) {
                return null;
            } finally {
                if (!done) {
                    mask?.Release();
                }
            }
        }

        private static bool ReadRows(byte[] body, int h, int movesLength, NativeBitMask mask) {
            int w = mask.Width;
            int move = 8 + h, movesEnd = move + movesLength, raw = movesEnd, rawEnd = movesEnd + ReadInt(body, 4);
            int[] previous = new int[w], current = new int[w];
            int previousCount = 0;
            for (int y = 0; y < h; y++) {
                byte mark = body[8 + y];
                int count;
                if (mark == 0) {
                    count = previousCount;
                    int before = -1;
                    for (int i = 0; i < count; i++) {
                        if (move >= movesEnd) {
                            return false;
                        }
                        int x = previous[i] + UnZigZag(body[move++]);
                        if (x <= before || x >= w) {
                            return false;
                        }
                        current[i] = before = x;
                    }
                } else if (mark == 1) {
                    if (!ReadVar(body, ref raw, rawEnd, out count) || count > w) {
                        return false;
                    }
                    int next = 0, last = 0, before = -1;
                    for (int i = 0; i < count; i++) {
                        if (!ReadVar(body, ref raw, rawEnd, out int skip)) {
                            return false;
                        }
                        long x;
                        if (skip == 0) {
                            if (!ReadVar(body, ref raw, rawEnd, out int distance)) {
                                return false;
                            }
                            x = (long)last + distance;
                        } else {
                            long match = (long)next + skip - 1;
                            if (match >= previousCount || raw >= rawEnd) {
                                return false;
                            }
                            x = previous[match] + UnZigZag(body[raw++]);
                            next = (int)match + 1;
                        }
                        if (x <= before || x >= w) {
                            return false;
                        }
                        current[i] = before = last = (int)x;
                    }
                } else {
                    return false;
                }
                long row = (long)y * w;
                for (int i = 0; i < count; i += 2) {
                    Bits.SetRange(mask.Bits, row + current[i], row + (i + 1 < count ? current[i + 1] : w));
                }
                (previous, current) = (current, previous);
                previousCount = count;
            }
            return move == movesEnd && raw == rawEnd;
        }

        // 行 y の、0 と 1 が入れ替わる列(最初の列より前は 0)を xs へ並べて、本数を返す。
        private static int Boundaries(NativeBitMask mask, int y, int[] xs) {
            int w = mask.Width, words = mask.Words, count = 0;
            ulong* bits = mask.Bits;
            long start = (long)y * w;
            ulong carry = 0UL;
            for (int x = 0; x < w; x += 64) {
                int n = Math.Min(64, w - x);
                long at = start + x;
                int k = (int)(at >> 6), s = (int)(at & 63);
                ulong v = bits[k] >> s;
                if (s != 0 && k + 1 < words) {
                    v |= bits[k + 1] << (64 - s);
                }
                ulong valid = n == 64 ? ~0UL : (1UL << n) - 1UL;
                v &= valid;
                ulong change = (v ^ ((v << 1) | carry)) & valid;
                carry = (v >> (n - 1)) & 1UL;
                while (change != 0UL) {
                    xs[count++] = x + Bits.PopCount((change & (~change + 1UL)) - 1UL);
                    change &= change - 1UL;
                }
            }
            return count;
        }

        private static byte[] Inflate(byte[] data, int offset, out int length) {
            length = 0;
            using var input = new MemoryStream(data, offset, data.Length - offset, writable: false);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            var output = new MemoryStream();
            var chunk = new byte[1 << 16];
            int read;
            while ((read = deflate.Read(chunk, 0, chunk.Length)) > 0) {
                if (output.Length + read > MaxBodyBytes) {
                    return null;
                }
                output.Write(chunk, 0, read);
            }
            length = (int)output.Length;
            return output.GetBuffer();
        }

        private static byte ZigZag(int v) => (byte)((v << 1) ^ (v >> 31));

        private static int UnZigZag(byte v) => (v >> 1) ^ -(v & 1);

        private static void WriteVar(Stream s, int v) {
            uint u = (uint)v;
            while (u >= 0x80u) {
                s.WriteByte((byte)(u | 0x80u));
                u >>= 7;
            }
            s.WriteByte((byte)u);
        }

        private static bool ReadVar(byte[] data, ref int at, int end, out int value) {
            value = 0;
            for (int shift = 0; shift < 28; shift += 7) {
                if (at >= end) {
                    return false;
                }
                byte b = data[at++];
                value |= (b & 0x7F) << shift;
                if (b < 0x80) {
                    return true;
                }
            }
            return false;
        }

        private static void WriteInt(Stream s, int v) {
            s.WriteByte((byte)v);
            s.WriteByte((byte)(v >> 8));
            s.WriteByte((byte)(v >> 16));
            s.WriteByte((byte)(v >> 24));
        }

        private static int ReadInt(byte[] data, int at) =>
            data[at] | (data[at + 1] << 8) | (data[at + 2] << 16) | (data[at + 3] << 24);
    }
}
