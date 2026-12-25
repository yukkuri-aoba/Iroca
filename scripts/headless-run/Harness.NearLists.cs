// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    internal static partial class Harness {
        // 領域の番号 1〜count の、隣の一覧(両向き)から NearRegionLists を作る。色の箱は全部同じ(どの領域も届く範囲に入る)。
        private static NearRegionLists NearListsOf(int count, List<(int a, int b)> links) {
            var start = new int[count + 2];
            foreach ((int a, int b) in links) {
                start[a + 1]++;
                start[b + 1]++;
            }
            for (int r = 1; r <= count + 1; r++) {
                start[r] += start[r - 1];
            }
            var next = (int[])start.Clone();
            var neighbors = new int[links.Count * 2];
            foreach ((int a, int b) in links) {
                neighbors[next[a]++] = b;
                neighbors[next[b]++] = a;
            }
            return new NearRegionLists(count, r => (0x808080, 0x828282), start, neighbors, k => true, 48.0, false);
        }

        private static NearRegionLists NearGrid(int side, Func<int, int> number) {
            var links = new List<(int a, int b)>();
            for (int y = 0; y < side; y++) {
                for (int x = 0; x < side; x++) {
                    int at = y * side + x;
                    if (x + 1 < side) {
                        links.Add((number(at), number(at + 1)));
                    }
                    if (y + 1 < side) {
                        links.Add((number(at), number(at + side)));
                    }
                }
            }
            return NearListsOf(side * side, links);
        }

        private static bool[] Every(int count, Func<int, bool> pick) {
            var on = new bool[count + 1];
            for (int r = 1; r <= count; r++) {
                on[r] = pick(r);
            }
            return on;
        }

        // 一面がざらついた絵のように、ごく多くの領域がひと続きになっても、近くの領域の一覧があふれないこと。
        // 上限を超える一覧は、周の単位で止まる(番号の付け方 = 絵の向きにも、作る順にも依らない)。上限に届かない一覧は、届く所の全部。
        private static void CheckNearListLimit(Action<bool, string> check) {
            const int Side = 640, Count = Side * Side;
            NearRegionLists lists = NearGrid(Side, at => at + 1), turned = NearGrid(Side, at => Count - at);
            lists.Ensure(Every(Count, r => true));
            var points = new (int x, int y)[] { (160, 160), (0, 0), (639, 100), (57, 2), (200, 638) };
            turned.Ensure(Every(Count, r => r % 50 == 0));      // ほかの領域を先に作ってから、比べる所を作る
            turned.Ensure(Every(Count, r => Array.Exists(points, p => p.y * Side + p.x == Count - r)));
            int most = lists.Most, rings = 0;
            while (2 * (rings + 1) * (rings + 2) + 1 <= most) {
                rings++;
            }
            long items = 0;
            int longest = 0;
            for (int r = 1; r <= Count; r++) {
                items += lists.CountOf(r);
                longest = Math.Max(longest, lists.CountOf(r));
            }
            check(longest <= most && items > 0 && most < Count, $"一覧の上限: ひと続きの {Count} 領域で、どの一覧も上限({most})まで(いちばん長い {longest})");
            check(lists.Bytes < 4L * most * Count && lists.Bytes < int.MaxValue / 4, $"一覧の上限: 詰めた一覧の合計({lists.Bytes / 1e6:0} MB)が収まる");
            bool diamond = true, same = true;
            foreach ((int x, int y) in points) {
                int at = y * Side + x;
                var got = new HashSet<int>(lists.ToArray(at + 1));
                for (int k = 0; k < Count; k++) {
                    int far = Math.Abs(k % Side - x) + Math.Abs(k / Side - y);
                    diamond &= x != 160 || got.Contains(k + 1) == (far <= rings);
                }
                foreach (int other in turned.ToArray(Count - at)) {
                    same &= got.Remove(Count - other + 1);
                }
                same &= got.Count == 0;
            }
            check(diamond, $"一覧の上限: 止まるのは周の切れ目(いちばん近い {rings} 周まで)");
            check(same, "一覧の上限: 番号の付け方を逆にしても、作る順を変えても、同じ領域が載る");

            // 全部とつながる大きな領域(地)と、互いにはつながらない小さな領域。地の一覧はすぐ隣の全部、小さな領域の一覧は自分と地だけ。
            const int Leaves = 100000;
            var star = new List<(int a, int b)>();
            for (int r = 2; r <= Leaves + 1; r++) {
                star.Add((1, r));
            }
            NearRegionLists hub = NearListsOf(Leaves + 1, star);
            hub.Ensure(Every(Leaves + 1, r => true));
            check(hub.CountOf(1) == Leaves + 1 && hub.CountOf(2) == 2 && hub.CountOf(Leaves + 1) == 2, $"一覧の上限: すぐ隣は、上限({hub.Most})より多くても全部載せる({hub.CountOf(1)})");

            // 上限に届かない集まりが並ぶ絵。どの一覧も、つながった全部。
            const int Chains = 2000, Length = 50;
            var chains = new List<(int a, int b)>();
            for (int r = 1; r <= Chains * Length; r++) {
                if (r % Length != 0) {
                    chains.Add((r, r + 1));
                }
            }
            NearRegionLists small = NearListsOf(Chains * Length, chains);
            small.Ensure(Every(Chains * Length, r => r % 7 == 0));
            bool all = true;
            for (int r = 7; r <= Chains * Length; r += 7) {
                int first = (r - 1) / Length * Length + 1;
                int[] got = small.ToArray(r);
                all &= got.Length == Length && got[0] == first && got[Length - 1] == first + Length - 1;
            }
            check(all && small.Most >= Length, "一覧の上限: 上限に届かない集まりは、つながった全部が載る");
        }
    }
}
