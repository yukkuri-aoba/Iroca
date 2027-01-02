// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    // 明るさの基準を決める成分(BuildComponentMedianLMap)のうち、布に描いた文字や模様で切り離された所を、まわりの布とつなぐ所。
    internal static unsafe partial class PixelProcessor {
        // 成分の縁から、塗らない画素をはさんだ向こうの成分を見た結果の、ひと続き。Other = 向こうの成分(無いか、色が違えば -1)、Edges = 縁の画素の数。
        private struct AcrossMark {
            public int Own, Other, Edges;
        }

        /// <summary>
        /// 布に描いた文字や模様の輪の中(「O」の中など)を、まわりの布と同じ成分にする。輪の中は、4 近傍ではつながっていないので別の成分になり、自分だけの明るさの基準を持つ。布の暗い所に描いた文字では、
        /// 輪の中だけが塗り先の明るさまで持ち上がって、薄く見える。人は、文字の外と中を同じ布と見る。
        /// つなぐのは、成分の縁の過半から、塗らない物をはさんだ向こうに、同じ 1 つの成分があり、両側の色が続いている(差が <see cref="RegionMap.DefaultStepMax"/> まで。縁のにじみを避けて、
        /// <see cref="RegionMap.MixtureWindowRadius"/> だけ内側で比べる)とき。はさむ物の太さは問わない(太い文字でも、人には同じ布に見える。元が同じ色の所を、同じ色に塗るだけなので、離れた部品がつながっても害が無い)。
        /// 線で分かれた升目や、横に並んだ部品どうしは、1 つの相手が縁の過半に届かないので、つながない。
        /// comp は run ごとの成分の番号で、書き換える。戻り値は成分の数。marks は成分に数える画素の印(1 行 = words 語)。
        /// </summary>
        private static int JoinInsideMarks(Color32* px, int w, int h, int minX, int minY, int bw, in RunLabels runs, int* comp, int compCount, ulong* marks, int words, ParallelOptions po) {
            if (compCount < 2) {
                return compCount;
            }
            RunLabels all = runs;
            int rows = all.RowStart.Length - 1;
            bool Marked(int x, int y) => (marks[(long)y * words + (x >> 6)] & (1UL << (x & 63))) != 0UL;
            // 印の付いた画素 (x, y) から、縁のにじみの分だけ内側の画素の色。step は内側への向き。
            Color32 Inner(int x, int y, int dx, int dy) {
                for (int k = 0; k < RegionMap.MixtureWindowRadius; k++) {
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || xx >= bw || yy < 0 || yy >= rows || !Marked(xx, yy)) {
                        break;
                    }
                    (x, y) = (xx, yy);
                }
                return px[(long)(y + minY) * w + minX + x];
            }
            static bool Continues(Color32 a, Color32 b) =>
                Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Max(Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b))) <= RegionMap.DefaultStepMax;
            static void Add(List<AcrossMark> into, int own, int other) {
                int last = into.Count - 1;
                if (last >= 0 && into[last].Own == own && into[last].Other == other) {
                    into[last] = new AcrossMark { Own = own, Other = other, Edges = into[last].Edges + 1 };
                } else {
                    into.Add(new AcrossMark { Own = own, Other = other, Edges = 1 });
                }
            }

            // 横: 同じ行の、隣の run どうし。
            var sideways = new List<AcrossMark>[rows];
            RowLoop.For(0, rows, po, y => {
                int from = all.RowStart[y], to = all.RowStart[y + 1];
                if (from == to) {
                    return;
                }
                var found = sideways[y] = new List<AcrossMark>(2 * (to - from));
                Add(found, comp[from], -1);
                for (int k = from + 1; k < to; k++) {
                    bool joined = comp[k] != comp[k - 1] && Continues(Inner(all.X1[k - 1], y, -1, 0), Inner(all.X0[k], y, 1, 0));
                    Add(found, comp[k - 1], joined ? comp[k] : -1);
                    Add(found, comp[k], joined ? comp[k - 1] : -1);
                }
                Add(found, comp[to - 1], -1);
            });
            // 縦: 列の帯ごとに、上の行から順に見る。
            const int Block = 256;
            int blocks = (bw + Block - 1) / Block;
            var upright = new List<AcrossMark>[blocks];
            RowLoop.For(0, blocks, po, b => {
                int x0 = b * Block, x1 = Math.Min(bw, x0 + Block);
                var found = upright[b] = new List<AcrossMark>();
                int* lastComp = stackalloc int[Block], lastRow = stackalloc int[Block];      // 列ごとの、いちばん下で見た印の画素の成分と行
                new Span<int>(lastComp, Block).Fill(-1);
                for (int y = 0; y < rows; y++) {
                    for (int k = FirstRunFrom(all, y, x0); k < all.RowStart[y + 1] && all.X0[k] < x1; k++) {
                        for (int x = Math.Max(x0, all.X0[k]), end = Math.Min(x1 - 1, all.X1[k]); x <= end; x++) {
                            int own = comp[k], above = lastComp[x - x0], gap = y - lastRow[x - x0] - 1;
                            if (above < 0 || gap > 0) {
                                bool joined = above >= 0 && above != own && Continues(Inner(x, lastRow[x - x0], 0, -1), Inner(x, y, 0, 1));
                                Add(found, own, joined ? above : -1);
                                if (above >= 0) {
                                    Add(found, above, joined ? own : -1);
                                }
                            }
                            lastComp[x - x0] = own;
                            lastRow[x - x0] = y;
                        }
                    }
                }
                for (int x = x0; x < x1; x++) {
                    if (lastComp[x - x0] >= 0) {
                        Add(found, lastComp[x - x0], -1);
                    }
                }
            });

            var edges = new long[compCount];
            var across = new Dictionary<(int own, int other), long>();
            foreach (List<AcrossMark>[] lists in new[] { sideways, upright }) {
                foreach (List<AcrossMark> list in lists) {
                    for (int k = 0; list != null && k < list.Count; k++) {
                        AcrossMark e = list[k];
                        edges[e.Own] += e.Edges;
                        if (e.Other >= 0) {
                            across.TryGetValue((e.Own, e.Other), out long before);
                            across[(e.Own, e.Other)] = before + e.Edges;
                        }
                    }
                }
            }
            int[] root = null;
            foreach (var kv in across) {
                // 過半に届く相手は 1 つしか無い。互いに過半で囲み合うことは無いが、同じ数ずつ向き合う 2 つ(線で半分に切った布)でも、つなげば 1 つ。
                if (kv.Value * 2 > edges[kv.Key.own]) {
                    if (root == null) {
                        root = new int[compCount];
                        for (int c = 0; c < compCount; c++) {
                            root[c] = c;
                        }
                    }
                    int a = Root(root, kv.Key.own), other = Root(root, kv.Key.other);
                    root[Math.Max(a, other)] = Math.Min(a, other);
                }
            }
            if (root == null) {
                return compCount;
            }
            var to1 = new int[compCount];
            int count = 0;
            for (int c = 0; c < compCount; c++) {
                int r = Root(root, c);
                to1[c] = r == c ? count++ : to1[r];     // 根は、まとまりの中でいちばん小さい番号
            }
            for (int r = 0; r < all.Count; r++) {
                comp[r] = to1[comp[r]];
            }
            return count;
        }

        private static int Root(int[] root, int c) {
            while (root[c] != c) {
                root[c] = root[root[c]];
                c = root[c];
            }
            return c;
        }

        // 行 y の run のうち、右端が x 以上の最初の物の番号(無ければ行の終わり)。
        private static int FirstRunFrom(in RunLabels runs, int y, int x) {
            int lo = runs.RowStart[y], hi = runs.RowStart[y + 1];
            while (lo < hi) {
                int mid = (lo + hi) >> 1;
                if (runs.X1[mid] < x) {
                    lo = mid + 1;
                } else {
                    hi = mid;
                }
            }
            return lo;
        }
    }
}
