// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 画像の「正準の向き」。そのまま・上下反転・左右反転・180 度回転の 4 通りのうち、画素を走査順に読んだ列が辞書順で最小の向き。
    /// どの向きの画像から始めても同じ画像が選ばれるので、向きに依らない結果が要る処理(領域の地図・AI 提案)は、
    /// この向きの複製で作ってから結果を元の向きへ戻す。向きは bit 0 = 上下反転・bit 1 = 左右反転(0 はそのまま)。
    /// 90 度回転(転置)は幅と高さが入れ替わり、画像の形そのものが変わるので含めない。
    /// </summary>
    internal static unsafe class ImageOrientation {
        /// <summary>
        /// 向きを選ぶ。4 通りの向きで画素を走査順に読んだ列を、最初に違う画素まで比べて、辞書順で最小の向きにする。
        /// 同じ列が複数あれば(対称な絵)どれで作っても同じ結果になるので、先の向きでよい。
        /// 縁が透明・単色で長く同じでも、最悪で全画素を 1 回なめるだけ。
        /// </summary>
        public static int Canonical(Color32* px, int w, int h) {
            uint* p = (uint*)px;
            int best = 0;
            for (int t = 1; t < 4; t++) {
                if (ScanLess(p, w, h, t, best)) {
                    best = t;
                }
            }
            return best;
        }

        /// <summary>画素の領域の向きを選ぶ(<see cref="Canonical(Color32*, int, int)"/> の、unsafe を使わない呼び出し側向け)。</summary>
        public static int Canonical(NativePixels px) => Canonical(px.Ptr, px.Width, px.Height);

        // 向き a で読んだ列が、向き b で読んだ列より辞書順で小さいか。
        static bool ScanLess(uint* p, int w, int h, int a, int b) {
            int stepA = (a & 2) != 0 ? -1 : 1, stepB = (b & 2) != 0 ? -1 : 1;
            for (int y = 0; y < h; y++) {
                uint* ra = p + (long)((a & 1) != 0 ? h - 1 - y : y) * w + ((a & 2) != 0 ? w - 1 : 0);
                uint* rb = p + (long)((b & 1) != 0 ? h - 1 - y : y) * w + ((b & 2) != 0 ? w - 1 : 0);
                for (int x = 0; x < w; x++) {
                    uint va = ra[x * stepA], vb = rb[x * stepB];
                    if (va != vb) {
                        return va < vb;
                    }
                }
            }
            return false;
        }

        /// <summary>src を向き orientation へ並べ替えて dst へ写す(同じ寸法。別の領域。向きの入れ替えは 2 回で元に戻る)。</summary>
        public static void Copy(Color32* src, Color32* dst, int w, int h, int orientation) {
            bool flipV = (orientation & 1) != 0, flipH = (orientation & 2) != 0;
            int rowsPerBlock = Math.Max(8, (h + 127) / 128);
            int blocks = (h + rowsPerBlock - 1) / rowsPerBlock;
            Parallel.For(0, blocks, CoreParallelism.Options(), b => {
                int y0 = b * rowsPerBlock, y1 = Math.Min(h, y0 + rowsPerBlock);
                for (int y = y0; y < y1; y++) {
                    Color32* s = src + (long)(flipV ? h - 1 - y : y) * w;
                    Color32* d = dst + (long)y * w;
                    if (!flipH) {
                        Buffer.MemoryCopy(s, d, (long)w * sizeof(Color32), (long)w * sizeof(Color32));
                    } else {
                        for (int x = 0; x < w; x++) {
                            d[x] = s[w - 1 - x];
                        }
                    }
                }
            });
        }

        /// <summary>画素を向き orientation へ並べ替えた新しい領域を作る(参照 1 で返る。呼び出し側が Release)。</summary>
        public static NativePixels Oriented(NativePixels src, int orientation) {
            var dst = NativePixels.Allocate(src.Width, src.Height);
            try {
                Copy(src.Ptr, dst.Ptr, src.Width, src.Height, orientation);
                return dst;
            } catch {
                dst.Release();
                throw;
            }
        }

        /// <summary>範囲を向き orientation へ並べ替えた新しい領域を作る(参照 1 で返る。呼び出し側が Release)。</summary>
        public static NativeBools Oriented(NativeBools src, int orientation) {
            int w = src.Width, h = src.Height;
            var dst = NativeBools.AllocateUninitialized(w, h);
            try {
                bool flipV = (orientation & 1) != 0, flipH = (orientation & 2) != 0;
                bool* sp = src.Ptr, dp = dst.Ptr;
                Parallel.For(0, h, CoreParallelism.Options(), y => {
                    bool* s = sp + (long)(flipV ? h - 1 - y : y) * w;
                    bool* d = dp + (long)y * w;
                    if (!flipH) {
                        Buffer.MemoryCopy(s, d, w, w);
                    } else {
                        for (int x = 0; x < w; x++) {
                            d[x] = s[w - 1 - x];
                        }
                    }
                });
                return dst;
            } catch {
                dst.Release();
                throw;
            }
        }

        /// <summary>UV(連続座標。向きを替えた画像の UV へ。2 回で元に戻る)。</summary>
        public static void MapUv(int orientation, ref float u, ref float v) {
            if ((orientation & 2) != 0) {
                u = (float)(1 - (double)u);
            }
            if ((orientation & 1) != 0) {
                v = (float)(1 - (double)v);
            }
        }
    }
}
