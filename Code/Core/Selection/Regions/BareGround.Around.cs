// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    // 島の外に描いてある物の扱い。アバターには写らないが、プレビューと書き出しの絵には見えるので、元の絵に無い線・縁取り・染みを作らない:
    //  ・輪郭のある面は、まるごと、多く接している側の島に合わせる(LeftRegions)。背景に接していない面(部品の上の模様)は、ふつうに色で選ぶ。
    //  ・背景の色からなだらかに続く所(ぼけ・淡い面)は、描いてある所をたどって、いちばん近くに着く島に合わせる(Follow)。
    //  ・面ではない画素(縁・細い線・点)は、すぐそばに塗る物があるときだけ塗る(EdgeBits)。
    //  ・塗る面と塗らない面の境を調べるときは、島の外どうしの接触を数えない(ContactsInside)。
    internal sealed unsafe partial class BareGround {
        /// <summary>行の中の、合わせる先の領域が同じ、ひと続き(列 X0〜X1。両端を含む)。</summary>
        internal struct Follower {
            public ushort X0, X1;
            public int Label;
        }

        /// <summary>島のまわりに描いてあって、背景に接している面(領域 Region)の画素のうち、いちばん近い島の面が領域 Island の物の数。</summary>
        private struct Neighbor {
            public int Region, Island, Pixels;
        }

        /// <summary>隣り合う領域の組の接触のうち、島の外どうしの分を除いた数(全部と、なだらかな物)。背景を残すゾーンでは、島の外の輪郭(ほかの部品と背景の境)は、塗る所の境ではない。</summary>
        internal (int Contact, int Soft) ContactsInside(in RegionAdjacency pair) {
            _outside.TryGetValue((pair.A, pair.B), out (int Contact, int Soft) outside);
            return (pair.Contact - outside.Contact, pair.SoftContact - outside.Soft);
        }

        /// <summary>
        /// 島の外に描いてあって、背景から、面ではない画素だけをたどって着ける画素(並びは <see cref="Bits"/> と同じ): 輪郭のアンチエイリアス・細い線・点と、背景の色からなだらかに続くぼけ。
        /// すぐそばに塗る物(面か、島の中まで続く線)が無ければ、背景と一緒に残す(強さの段が、ゾーンごとに見る)。残さないと、塗らない物の縁や、背景に描いてある線・点に、塗った色が付く。
        /// </summary>
        internal ulong* EdgeBits => _edge.Bits;

        /// <summary>
        /// 行 y の、背景の色からなだらかに続く画素(ぼけ・淡い面)と、合わせる先の領域。その領域を塗るゾーンでは塗り、塗らないゾーンでは残す。
        /// 描いてある所だけをたどって、いちばん近くに着く島の面。輪郭のある面の画素は、まるごと 1 つの答えにする(<see cref="LeftRegions"/>)。
        /// </summary>
        internal ReadOnlySpan<Follower> Follow(int y) =>
            _followFirst[y] == _followFirst[y + 1] ? default : new ReadOnlySpan<Follower>((Follower*)_follow.Ptr + _followFirst[y], _followFirst[y + 1] - _followFirst[y]);

        /// <summary>
        /// 塗る領域 painted のうち、島の外の画素を塗らずに残す物の印(領域の番号で引く。無ければ null)。島と背景のあいだに描いてある面は、島の塗り足しなので、画素の過半がいちばん近い島の側に、まるごと合わせる。
        /// 画素ごとに分けると、面の途中に、元の絵に無い境ができる。島の中まで続く面は、島の中の画素も数えるので、ふつうは自分の答えのまま。
        /// </summary>
        internal bool[] LeftRegions(RegionMap map, bool[] painted) {
            bool[] left = null;
            for (int k = 0, end; k < _neighbors.Length; k = end) {
                int region = _neighbors[k].Region;
                long away = 0;
                for (end = k; end < _neighbors.Length && _neighbors[end].Region == region; end++) {
                    away += painted[_neighbors[end].Island] ? 0 : _neighbors[end].Pixels;
                }
                if (away > (double)RegionMap.MajorityShare * map.Regions[region].Area && painted[region]) {
                    left ??= new bool[map.RegionCount + 1];
                    left[region] = true;
                }
            }
            return left;
        }

        // 島のまわりに描いてある物。
        private struct Surroundings {
            public NativeBuffer Follow;
            public int[] FollowFirst;
            public Neighbor[] Neighbors;
            public bool[] AtIslands, InIslands;
        }

        // 画素の見方(島のまわりを調べる間だけの表)。Cloth = 島の中、Seed = そのうち、芯のある領域の内側、Rim = 内側でない所(縁のアンチエイリアスの画素は、どちらの部品とも決まらない。たどるときは通り抜ける)、
        // Drawn = 島の外に描いてある画素(背景と透明な所を除く)。Soft = 背景の画素がある領域(背景の色からなだらかに続く所)。Drawn のうち: Inner = 輪郭のある面の内側、Face = Inner で、縁を探す幅の正方形より広い領域(IsFace)。
        [Flags]
        private enum Kind : byte { None = 0, Cloth = 1, Seed = 2, Rim = 4, Drawn = 8, Soft = 16, Inner = 32, Face = 64 }

        private static Kind* Classify(RegionMap map, NativeBitMask ground, NativeBitMask inside, int[] pixelsIn, int edgeReach, WorkScratch work, ParallelOptions po) {
            int w = map.Width, h = map.Height;
            int* labels = map.Labels;
            byte* mix = map.Mix;
            ulong* own = ground.Bits, cloth = inside.Bits;
            // 領域だけで決まる分。画素ごとには、縁の画素(混色)なら内側の印を落とすだけ。
            var outside = new Kind[map.RegionCount + 1];
            var within = new Kind[map.RegionCount + 1];
            for (int r = 1; r <= map.RegionCount; r++) {
                ref RegionInfo info = ref map.Regions[r];
                outside[r] = Kind.Drawn | (pixelsIn[r] > 0 ? Kind.Soft : !info.HasCore ? Kind.None : IsWideEnough(info, edgeReach) ? Kind.Inner | Kind.Face : Kind.Inner);
                within[r] = Kind.Cloth | (info.HasCore ? Kind.Seed : Kind.Rim) | (pixelsIn[r] > 0 ? Kind.Soft : Kind.None);
            }
            var kind = (Kind*)work.Byte(checked(w * h), clear: false);
            RowLoop.For(0, h, po, y => {
                for (int x = 0, i = y * w; x < w; x++, i++) {
                    ulong bit = 1UL << (i & 63);
                    Kind all = labels[i] <= 0 ? Kind.None : (cloth[i >> 6] & bit) != 0UL ? within[labels[i]] : (own[i >> 6] & bit) != 0UL ? Kind.None : outside[labels[i]];
                    kind[i] = mix[i] == RegionMap.MixInterior ? all : (all & ~(Kind.Seed | Kind.Inner | Kind.Face)) | ((all & Kind.Seed) != 0 ? Kind.Rim : Kind.None);
                }
            });
            return kind;
        }

        private static bool IsWideEnough(in RegionInfo info, int edgeReach) => info.Area >= 4 * edgeReach * edgeReach;

        // 島の外に描いてある画素の、合わせる先(背景の色からなだらかに続く画素は Follow、面の画素は領域ごとの数)。reach = 島のまわりとみる幅。
        // 背景を越えずに、描いてある画素だけを 4 近傍で 1 歩ずつたどる(間に背景がはさまっている物は、近くても別の物)。同じ歩数で着く領域が 2 つあれば、番号の小さい方(番号は向きに依らない)。
        // 背景の色からなだらかに続く所(背景と同じ領域)は、島のまわりより外まで続いていても、そのままたどる。距離で切ると、元の絵に境の無い所に、塗る・残すの境ができる。
        // target = 画素ごとの、いちばん近い島の面の領域(0 = 無い。Spread が書く)。
        private static Surroundings LookAroundIslands(RegionMap map, Kind* kind, int[] pixelsIn, int reach, int* target, ParallelOptions po) {
            int w = map.Width, h = map.Height;
            int* labels = map.Labels;
            Spread(labels, kind, target, w, h, reach, po);
            var rows = new List<Follower>[h];
            var faces = new List<Neighbor>[h];
            bool[] atIslands = new bool[map.RegionCount + 1], inIslands = new bool[map.RegionCount + 1];
            RowLoop.For(0, h, po, y => {
                List<Follower> found = null;
                List<Neighbor> beside = null;
                int lastIn = 0, lastAt = 0;
                for (int x = 0, i = y * w; x < w; x++, i++) {
                    bool cloth = (kind[i] & Kind.Cloth) != 0;
                    if (target[i] == 0 && !cloth) {
                        continue;
                    }
                    // 印は、どの行が書いても同じ値。もう立っていれば書かない(並んだ画素が同じ所へ書き合うと、とても遅い)。
                    int own = labels[i];
                    if (cloth) {
                        if (own != lastIn) {
                            lastIn = own;
                            Mark(inIslands, own);
                            Mark(atIslands, own);
                        }
                        continue;
                    }
                    if (own != lastAt) {
                        lastAt = own;
                        Mark(atIslands, own);
                    }
                    if ((kind[i] & Kind.Inner) != 0) {
                        beside ??= new List<Neighbor>();
                        int before = beside.Count - 1;
                        if (before >= 0 && beside[before].Region == own && beside[before].Island == target[i]) {
                            beside[before] = new Neighbor { Region = own, Island = target[i], Pixels = beside[before].Pixels + 1 };
                        } else {
                            beside.Add(new Neighbor { Region = own, Island = target[i], Pixels = 1 });
                        }
                        continue;
                    }
                    if ((kind[i] & Kind.Soft) == 0) {
                        continue;       // 輪郭のアンチエイリアス・細い線(EdgeBits)
                    }
                    found ??= new List<Follower>();
                    int last = found.Count - 1;
                    if (last >= 0 && found[last].Label == target[i] && found[last].X1 == x - 1) {
                        found[last] = new Follower { X0 = found[last].X0, X1 = (ushort)x, Label = target[i] };
                    } else {
                        found.Add(new Follower { X0 = (ushort)x, X1 = (ushort)x, Label = target[i] });
                    }
                }
                rows[y] = found;
                faces[y] = beside;
            });
            var first = new int[h + 1];
            for (int y = 0; y < h; y++) {
                first[y + 1] = first[y] + (rows[y]?.Count ?? 0);
            }
            NativeBuffer all = first[h] > 0 ? new NativeBuffer((long)first[h] * sizeof(Follower), NativeUsage.Selection) : null;
            for (int y = 0; y < h; y++) {
                for (int k = 0; k < first[y + 1] - first[y]; k++) {
                    ((Follower*)all.Ptr)[first[y] + k] = rows[y][k];
                }
            }
            return new Surroundings { Follow = all, FollowFirst = first, Neighbors = Total(faces, TouchesGround(map, pixelsIn)), AtIslands = atIslands, InIslands = inIslands };
        }

        private static void Mark(bool[] marks, int at) {
            if (!marks[at]) {
                marks[at] = true;
            }
        }

        // 領域ごとの、背景の画素がある領域に接している印。
        private static bool[] TouchesGround(RegionMap map, int[] pixelsIn) {
            var touches = new bool[map.RegionCount + 1];
            for (int k = 0; k < map.AdjacencyCount; k++) {
                int a = map.Adjacency[k].A, b = map.Adjacency[k].B;
                touches[a] |= pixelsIn[b] > 0;
                touches[b] |= pixelsIn[a] > 0;
            }
            return touches;
        }

        // 行ごとに数えた物を、領域と島の組ごとにまとめる。背景に接していない面(部品の上の模様)は除く。
        private static Neighbor[] Total(List<Neighbor>[] rows, bool[] touchesGround) {
            var sum = new Dictionary<(int Region, int Island), int>();
            foreach (List<Neighbor> row in rows) {
                for (int k = 0; row != null && k < row.Count; k++) {
                    if (!touchesGround[row[k].Region]) {
                        continue;
                    }
                    sum.TryGetValue((row[k].Region, row[k].Island), out int pixels);
                    sum[(row[k].Region, row[k].Island)] = pixels + row[k].Pixels;
                }
            }
            var all = new Neighbor[sum.Count];
            int n = 0;
            foreach (KeyValuePair<(int Region, int Island), int> one in sum) {
                all[n++] = new Neighbor { Region = one.Key.Region, Island = one.Key.Island, Pixels = one.Value };
            }
            Array.Sort(all, (a, b) => a.Region != b.Region ? a.Region.CompareTo(b.Region) : a.Island.CompareTo(b.Island));
            return all;
        }

        // 領域の組ごとの、両側とも島の外にある接触の数。数え方は地図の隣の表(RegionMap.Adjacency)と同じ。
        private static Dictionary<(int A, int B), (int Contact, int Soft)> ContactsOutside(Color32* px, RegionMap map, NativeBitMask inside, ParallelOptions po) {
            int w = map.Width, h = map.Height;
            int* labels = map.Labels;
            ulong* cloth = inside.Bits;
            bool InCloth(int i) => (cloth[i >> 6] & (1UL << (i & 63))) != 0UL;
            var rows = new List<(int a, int b, int contact, int soft)>[h];
            RowLoop.For(0, h, po, y => {
                List<(int a, int b, int contact, int soft)> found = null;
                for (int x = 0, i = y * w; x < w; x++, i++) {
                    for (int down = 0; down < 2; down++) {
                        int j = down == 0 ? i + 1 : i + w;
                        if ((down == 0 ? x + 1 >= w : y + 1 >= h) || labels[i] == labels[j] || labels[i] <= 0 || labels[j] <= 0 || InCloth(i) || InCloth(j)) {
                            continue;
                        }
                        int a = Math.Min(labels[i], labels[j]), b = Math.Max(labels[i], labels[j]), soft = RegionMap.ColorStep(px[i], px[j]) <= RegionMap.DefaultSoftStepMax ? 1 : 0;
                        found ??= new List<(int, int, int, int)>();
                        int last = found.Count - 1;
                        if (last >= 0 && found[last].a == a && found[last].b == b) {
                            found[last] = (a, b, found[last].contact + 1, found[last].soft + soft);
                        } else {
                            found.Add((a, b, 1, soft));
                        }
                    }
                }
                rows[y] = found;
            });
            var sum = new Dictionary<(int A, int B), (int Contact, int Soft)>();
            foreach (List<(int a, int b, int contact, int soft)> row in rows) {
                for (int k = 0; row != null && k < row.Count; k++) {
                    sum.TryGetValue((row[k].a, row[k].b), out (int Contact, int Soft) all);
                    sum[(row[k].a, row[k].b)] = (all.Contact + row[k].contact, all.Soft + row[k].soft);
                }
            }
            return sum;
        }

        // 背景から、面ではない画素だけをたどって着ける画素の印(EdgeBits)。部品の上の線や模様は、面に囲まれているので入らない。
        // たどるのは、縁とみる幅(edgeReach)まで。その先は、分かっている島のまわり(target。島の塗り足しの外の、広いぼけ)だけ。島の分からない布に細かい柄があると面が無いので、どこまでもたどると、柄の奥まで塗り残す。
        // 面の内側は入れない(島の分からない布の端を、中の線や柄に合わせて残さないように)。背景の領域に入った画素(背景の色からなだらかに続く縁)と、縁を探す幅の正方形より小さい領域
        // (縁の数画素が、たまたま 1 つの領域になった物)は、面とみない。
        private static NativeBitMask EdgesBesideGround(RegionMap map, NativeBitMask ground, Kind* kind, int edgeReach, int reach, int* target, ParallelOptions po) {
            int w = map.Width, h = map.Height;
            NativeBitMask into = NativeBitMask.Allocate(w, h);
            ulong* own = ground.Bits, edge = into.Bits;
            bool IsThin(int i) => (kind[i] & (Kind.Drawn | Kind.Face)) == Kind.Drawn;
            var starts = new List<int>[h];
            RowLoop.For(0, h, po, y => {
                List<int> found = null;
                for (int x = 0, i = y * w; x < w; x++, i++) {
                    if (IsThin(i) && Touches(own, i, x, y, w, h)) {
                        (found ??= new List<int>()).Add(i);
                    }
                }
                starts[y] = found;
            });
            List<int> wave = new List<int>(), next = new List<int>();
            foreach (List<int> row in starts) {
                if (row != null) {
                    wave.AddRange(row);
                }
            }
            foreach (int i in wave) {
                edge[i >> 6] |= 1UL << (i & 63);
            }
            for (int step = 2; step <= reach && wave.Count > 0; step++) {
                next.Clear();
                foreach (int i in wave) {
                    int x = i % w, y = i / w;
                    for (int side = 0; side < 4; side++) {
                        int n = i + (int)RegionMap.StepTo(side, w);
                        if (RegionMap.RoomAt(x, y, w, h, side) > 0 && IsThin(n) && (step <= edgeReach || target[n] != 0) && (edge[n >> 6] & (1UL << (n & 63))) == 0UL) {
                            edge[n >> 6] |= 1UL << (n & 63);
                            next.Add(n);
                        }
                    }
                }
                (wave, next) = (next, wave);
            }
            return into;
        }

        // 画素 i = (x, y) の隣(上下左右)に、印 bits の付いた画素があるか。
        private static bool Touches(ulong* bits, int i, int x, int y, int w, int h) {
            for (int side = 0; side < 4; side++) {
                if (RegionMap.RoomAt(x, y, w, h, side) > 0) {
                    long n = i + RegionMap.StepTo(side, w);
                    if ((bits[n >> 6] & (1UL << (int)(n & 63))) != 0UL) {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>島の外の画素 i が、描いてある面の内側か(縁ではないか)。地図は、これを作った地図。</summary>
        internal bool IsFace(RegionMap map, int i) {
            int label = map.Labels[i];
            return map.Mix[i] == RegionMap.MixInterior && map.Regions[label].HasCore && PixelsIn[label] == 0 && IsWideEnough(map.Regions[label], EdgeReach);
        }

        // 島の中の面(Kind.Seed)の領域を、まだ決まっていない、島の外に描いてある画素へ、steps 歩まで広げて to に書く。背景の色からなだらかに続く画素(Kind.Soft)には、その先も、続くかぎり広げる。
        private static void Spread(int* labels, Kind* kind, int* to, int w, int h, int steps, ParallelOptions po) {
            // 1 歩目: 始めの画素の隣。行ごとに集めるので、並びは行の順に決まる。
            var starts = new List<int>[h];
            RowLoop.For(0, h, po, y => {
                List<int> found = null;
                for (int x = 0, i = y * w; x < w; x++, i++) {
                    if ((kind[i] & (Kind.Drawn | Kind.Rim)) == 0) {
                        continue;
                    }
                    int label = 0;
                    for (int side = 0; side < 4; side++) {
                        if (RegionMap.RoomAt(x, y, w, h, side) == 0) {
                            continue;
                        }
                        int from = i + (int)RegionMap.StepTo(side, w);
                        if ((kind[from] & Kind.Seed) != 0 && (label == 0 || labels[from] < label)) {
                            label = labels[from];
                        }
                    }
                    if (label > 0) {
                        (found ??= new List<int>()).Add(i);
                        found.Add(label);
                    }
                }
                starts[y] = found;
            });
            List<int> wave = new List<int>(), next = new List<int>();
            foreach (List<int> row in starts) {
                for (int k = 0; row != null && k < row.Count; k += 2) {
                    to[row[k]] = row[k + 1];
                    wave.Add(row[k]);
                }
            }
            // 2 歩目から。同じ歩で着いた画素は -(領域の番号) で書き、番号の小さい方を残してから、歩の終わりに決める。
            for (int step = 2; wave.Count > 0; step++) {
                next.Clear();
                foreach (int i in wave) {
                    int x = i % w, y = i / w, label = to[i];
                    for (int side = 0; side < 4; side++) {
                        if (RegionMap.RoomAt(x, y, w, h, side) == 0) {
                            continue;
                        }
                        int n = i + (int)RegionMap.StepTo(side, w);
                        if (to[n] < 0) {
                            to[n] = Math.Max(to[n], -label);
                        } else if (to[n] == 0 && (kind[n] & (Kind.Drawn | Kind.Rim)) != 0 && (step <= steps || (kind[n] & Kind.Soft) != 0)) {
                            to[n] = -label;
                            next.Add(n);
                        }
                    }
                }
                foreach (int n in next) {
                    to[n] = -to[n];
                }
                (wave, next) = (next, wave);
            }
        }
    }
}
