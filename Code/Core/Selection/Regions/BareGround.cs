// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 島の外の背景: テクスチャを貼るメッシュの UV の島の外(<see cref="ClothArea"/>)にあって、画像のふちの背景と、目では見分けの付かない所。1 画素 1 ビット。
    /// 背景と同じ色の布を塗るゾーンは、この所だけを塗らずに残す(選んだ強さから引く)。島の中は全部が布なので、背景とまったく同じ色でも、絵に境が無くても塗る。どこまでが同じ素材か・模様や別の色の部品を
    /// どう扱うかには触らない。島の外に描いてある物は、島のまわりなら、その島の塗り足しなので、島に合わせる(<see cref="LeftRegions"/>・<see cref="Follow"/>)。島から離れた物(まだ見つかっていないメッシュの布)は、ふつうに色で選ぶ。
    /// ゾーンには依らない。地図(<see cref="RegionMap"/>)と布の場所だけで決まり、地図の持ち主が一緒に持つ。作った後は書き換えない。
    /// </summary>
    internal sealed unsafe partial class BareGround {
        // 島のまわりの、塗り足しとみる幅 = 画像の長い辺 / この値(4096 なら 64 画素)。作者の塗り足しは、ふつうその 1/4〜1/2 だが、縁のぼけや陰は、それより外まで続く。
        internal const int GutterShare = 64;

        private readonly NativeBitMask _mask;
        private readonly NativeBitMask _cloth;      // 島の中(画像の寸法に合わせた写し)。ほかの部品の島の縁に 1 画素だけ掛かった背景(Islands.IsOverlap)は除く
        private readonly NativeBitMask _edge;       // 島の外の、面ではない画素(EdgeBits)
        private readonly NativeBuffer _follow;      // Follower の並び(行の順、行の中では左から)
        private readonly int[] _followFirst;        // 行 y の Follower は [_followFirst[y], _followFirst[y + 1])
        private readonly Neighbor[] _neighbors;     // Region の順、その中では Island の順
        private readonly Dictionary<(int A, int B), (int Contact, int Soft)> _outside;     // 領域の組(番号の小さい方, 大きい方)ごとの、両側とも島の外にある接触の数
        private readonly long _wide;                // 広い塊の広さ(画素)
        /// <summary>領域ごとの、背景の画素の数(添字は領域の番号)。</summary>
        internal readonly int[] PixelsIn;
        /// <summary>領域ごとの、島の中か、島のまわり(<see cref="GutterShare"/>)に画素がある印。無い領域は、島から離れた物(まだ見つかっていないメッシュの布か、どのメッシュも使わない絵)。</summary>
        internal readonly bool[] AtIslands;
        /// <summary>領域ごとの、島の中に画素がある印。</summary>
        internal readonly bool[] InIslands;
        /// <summary>縁(アンチエイリアス・急なぼけ)とみる幅(画素)。</summary>
        internal readonly int EdgeReach;

        private BareGround(NativeBitMask mask, NativeBitMask cloth, NativeBitMask edge, Surroundings around, Dictionary<(int A, int B), (int Contact, int Soft)> outside, int[] pixelsIn, int edgeReach, long wide) {
            (_mask, _cloth, _edge, _follow, _followFirst, _neighbors) = (mask, cloth, edge, around.Follow, around.FollowFirst, around.Neighbors);
            (_outside, _wide) = (outside, wide);
            PixelsIn = pixelsIn;
            AtIslands = around.AtIslands;
            InIslands = around.InIslands;
            EdgeReach = edgeReach;
        }

        /// <summary>画素 i のビットは、語 i &gt;&gt; 6 の i &amp; 63 ビット目。</summary>
        internal ulong* Bits => _mask.Bits;
        /// <summary>島の中の画素(並びは <see cref="Bits"/> と同じ)。</summary>
        internal ulong* ClothBits => _cloth.Bits;

        internal bool Has(int i) => (Bits[i >> 6] & (1UL << (i & 63))) != 0UL;
        /// <summary>画素 i が島の中か。</summary>
        internal bool IsCloth(int i) => (ClothBits[i >> 6] & (1UL << (i & 63))) != 0UL;

        /// <summary>
        /// 選んだ領域 selected に、背景の広い塊が入っているか。入っていなければ、背景と違う色を塗るゾーンなので、残す物は無い(縁のアンチエイリアスの小さな領域に、背景の画素が少し混じるだけのことがある)。
        /// </summary>
        internal bool IsIn(bool[] selected) {
            long inside = 0;
            for (int r = 1; r < selected.Length; r++) {
                inside += selected[r] ? PixelsIn[r] : 0;
            }
            return inside >= _wide;
        }

        internal void Release() {
            _mask.Release();
            _cloth.Release();
            _edge.Release();
            _follow?.Release();
        }

        /// <summary>
        /// 地図 map と、それを作った画素 px から、布の場所 cloth の外の背景を探す。無ければ null(背景は、絵の輪郭から見分ける。<see cref="RegionMap.Sheet"/>)。
        /// 背景 = 島の外で、ふちの背景の色と見分けの付かない画素(<see cref="RegionMap.LooksLikeGround"/>)のつながりのうち、ちょうど背景の色の所が、
        /// 広い塊の広さ(<see cref="RegionMap.WideFlatShare"/>)以上ある物。布の塗り足しの中の、背景と似た明るさの所は、輪郭の線で背景と切れていれば入らない。
        /// 画像のふちに届かない(輪郭で囲まれた)所は、輪郭の過半が、分かっている島のまわりにあるときだけ背景: 部品の穴や、部品どうしのすき間。島の分からない部品の輪郭に囲まれた中は、人が見れば布と分かるので、塗る。
        /// 島のまわりより外の過半が背景でなければ、背景は無いとみる: 部品ごとの色で、すき間を塗りつぶした絵。1 つの色のすき間だけを残すと、塗り残しに見える。ただし、絵の輪郭から背景が分かる絵(<see cref="RegionMap.Sheet"/>)では、
        /// 過半に届かなくても背景とみる: シーンにアバターの一部しか無いと、ほかの部品の絵も島の外に数えるので、過半に届かない。
        /// </summary>
        internal static BareGround Find(Color32* px, RegionMap map, in ClothArea cloth, CancellationToken ct) {
            if (map.GroundTones == null || !cloth.IsKnown) {
                return null;
            }
            int w = map.Width, h = map.Height;
            int* labels = map.Labels;
            ParallelOptions po = CoreParallelism.Options();
            NativeBitMask mask = null, edges = null, inside = CopyOf(cloth, w, h, po);
            Surroundings around = default;
            try {
                var islands = new Islands(px, map, inside.Bits);
                ulong[] overlaps = islands.DropOverlaps(inside.Words, inside.Length, po);
                using RunLabels runs = RunLabeler.Label(h, (y, x0, x1) => {
                    int i = y * w, found = 0, last = RegionMap.NoColor;
                    bool looks = false, open = false;
                    for (int x = 0; x < w; x++, i++) {
                        int color = RegionMap.PackRgb(px[i]);
                        if (color != last) {
                            last = color;
                            looks = map.LooksLikeGround(color);
                        }
                        bool here = looks && labels[i] > 0 && !islands.In(i) && (overlaps[i >> 6] & (1UL << (i & 63))) == 0UL;
                        if (here && !open) {
                            if (x0 != null) {
                                x0[found] = x;
                            }
                            found++;
                        }
                        if (here && x1 != null) {
                            x1[found - 1] = x;
                        }
                        open = here;
                    }
                    return found;
                }, po, ct, withRows: true);
                if (runs.Count == 0) {
                    return null;
                }
                using var work = new WorkScratch();
                int* part = work.Int(runs.Count, clear: false);
                int parts = RunLabeler.NumberComponents(runs, part);
                int* exact = CountTones(px, w, h, map.GroundTones, runs, part, parts, work, po);
                sbyte* column = NearestInColumn(map, inside, work, po, out int reach);
                bool* other = EnclosedByOthers(runs, part, parts, w, h, column, reach, work);
                long visible = 0;
                for (int r = 1; r <= map.RegionCount; r++) {
                    visible += map.Clear != null && map.Clear[r] ? 0 : map.Regions[r].Area;
                }
                long floor = Math.Max(1, (long)(RegionMap.WideFlatShare * visible));
                var pixelsIn = new int[map.RegionCount + 1];
                for (int k = 0; k < runs.Count; k++) {
                    if (exact[part[k]] < floor || other[part[k]]) {
                        continue;
                    }
                    mask ??= NativeBitMask.Allocate(w, h);
                    long row = (long)runs.Y[k] * w;
                    Fill(mask.Bits, row + runs.X0[k], row + runs.X1[k]);
                    for (long i = row + runs.X0[k]; i <= row + runs.X1[k]; i++) {
                        pixelsIn[labels[i]]++;
                    }
                }
                if (mask == null) {
                    return null;
                }
                ct.ThrowIfCancellationRequested();
                if (map.Sheet == null && !IsMostOfRest(map, mask, inside, column, reach, po)) {
                    return null;
                }
                int edgeReach = RegionMap.SeenReach(w, h);
                Kind* kind = Classify(map, mask, inside, pixelsIn, edgeReach, work, po);
                int* target = work.Int(checked(w * h), clear: true);
                around = LookAroundIslands(map, kind, pixelsIn, reach, target, po);
                edges = EdgesBesideGround(map, mask, kind, edgeReach, reach, target, po);
                var made = new BareGround(mask, inside, edges, around, ContactsOutside(px, map, inside, po), pixelsIn, edgeReach, floor);
                mask = inside = edges = null;
                around.Follow = null;
                return made;
            } finally {
                mask?.Release();
                inside?.Release();
                edges?.Release();
                around.Follow?.Release();
            }
        }

        // 布の場所を、画像の寸法に合わせて写す。語(64 画素)ごとに受け持つので、行の境をまたぐ語を 2 つの仕事が書くことはない。
        private static NativeBitMask CopyOf(ClothArea cloth, int w, int h, ParallelOptions po) {
            NativeBitMask into = NativeBitMask.Allocate(w, h);
            ulong* bits = into.Bits;
            int[] columns = cloth.ColumnsOf(w);
            RowLoop.For(0, into.Words, po, k => {
                ulong word = 0UL;
                int i = k << 6, end = Math.Min(into.Length, i + 64), x = i % w, y = i / w;
                long row = cloth.RowOf(y, h);
                for (int bit = 0; i < end; i++, bit++) {
                    word |= cloth.Has(row, columns[x]) ? 1UL << bit : 0UL;
                    if (++x == w) {
                        x = 0;
                        row = cloth.RowOf(++y, h);
                    }
                }
                bits[k] = word;
            });
            return into;
        }

        // つながりごとの、ちょうど背景の色(tones)の画素の数。
        private static int* CountTones(Color32* px, int w, int h, int[] tones, RunLabels runs, int* part, int parts, WorkScratch work, ParallelOptions po) {
            int* exact = work.Int(parts, clear: true);
            RowLoop.For(0, h, po, y => {
                Color32* row = px + (long)y * w;
                for (int k = runs.RowStart[y]; k < runs.RowStart[y + 1]; k++) {
                    int same = 0, last = RegionMap.NoColor;
                    bool isTone = false;
                    for (int x = runs.X0[k]; x <= runs.X1[k]; x++) {
                        int color = RegionMap.PackRgb(row[x]);
                        if (color != last) {
                            last = color;
                            isTone = Array.BinarySearch(tones, color) >= 0;
                        }
                        same += isTone ? 1 : 0;
                    }
                    if (same > 0) {
                        Interlocked.Add(ref exact[part[k]], same);
                    }
                }
            });
            return exact;
        }

        // 同じ列の、reach の中に島の面が無い印(NearestInColumn)。
        private const sbyte None = sbyte.MaxValue;

        // 画素ごとの、同じ列でいちばん近い島の面までの行の差(上が負)。reach より遠ければ None。上下で同じ近さなら、領域の番号の小さい方(番号は向きに依らない)。
        // 面 = 島の中の、芯のある領域の内側(縁のアンチエイリアスの画素は、どちらの部品とも決まらないので見ない)。reach = 島のまわりとみる幅(GutterShare)。
        private static sbyte* NearestInColumn(RegionMap map, NativeBitMask inside, WorkScratch work, ParallelOptions po, out int reach) {
            int w = map.Width, h = map.Height, far = reach = Math.Min(None - 1, Math.Max(RegionMap.MixtureWindowRadius, (int)Math.Round(Math.Max(w, h) / (double)GutterShare)));
            int* labels = map.Labels;
            byte* mix = map.Mix;
            RegionInfo* table = map.Regions;
            ulong* cloth = inside.Bits;
            bool IsFace(int i) => (cloth[i >> 6] & (1UL << (i & 63))) != 0UL && labels[i] > 0 && mix[i] == RegionMap.MixInterior && table[labels[i]].HasCore;
            sbyte* near = (sbyte*)work.Byte(checked(w * h), clear: false);
            const int Block = 256;
            RowLoop.For(0, (w + Block - 1) / Block, po, b => {
                int x0 = b * Block, x1 = Math.Min(w, x0 + Block);
                for (int y = 0; y < h; y++) {
                    for (int x = x0; x < x1; x++) {
                        int i = y * w + x, above = y > 0 ? near[i - w] : None;
                        near[i] = IsFace(i) ? (sbyte)0 : above == None || above - 1 < -far ? None : (sbyte)(above - 1);
                    }
                }
                sbyte* below = stackalloc sbyte[Block];
                new Span<sbyte>(below, Block).Fill(None);
                for (int y = h - 1; y >= 0; y--) {
                    for (int x = x0; x < x1; x++) {
                        int i = y * w + x, down = below[x - x0];
                        down = near[i] == 0 ? 0 : down == None || down + 1 > far ? None : down + 1;
                        below[x - x0] = (sbyte)down;
                        if (down != None && (near[i] == None || down < -near[i] || (down == -near[i] && down > 0 && labels[i + down * w] < labels[i + near[i] * w]))) {
                            near[i] = (sbyte)down;
                        }
                    }
                }
            });
            return near;
        }

        // 画像のふちに届かないつながりのうち、輪郭の過半が、分かっている島のまわり(縦横とも reach)に無い物の印(つながりの番号で引く)。輪郭は、行ごとの左右の端で数える。
        private static bool* EnclosedByOthers(RunLabels runs, int* part, int parts, int w, int h, sbyte* column, int reach, WorkScratch work) {
            bool* other = work.Bool(parts, clear: true), open = work.Bool(parts, clear: true);
            for (int k = 0; k < runs.Count; k++) {
                open[part[k]] |= runs.X0[k] == 0 || runs.X1[k] == w - 1 || runs.Y[k] == 0 || runs.Y[k] == h - 1;
            }
            int* lead = work.Int(parts, clear: true);      // つながりごとの、島のまわりにある端の数 − 無い端の数
            bool IsNearIsland(int x, int y) {
                for (int xx = Math.Max(0, x - reach), last = Math.Min(w - 1, x + reach); xx <= last; xx++) {
                    if (column[y * w + xx] != None) {
                        return true;
                    }
                }
                return false;
            }
            for (int k = 0; k < runs.Count; k++) {
                if (!open[part[k]]) {
                    lead[part[k]] += (IsNearIsland(runs.X0[k], runs.Y[k]) ? 1 : -1) + (IsNearIsland(runs.X1[k], runs.Y[k]) ? 1 : -1);
                }
            }
            for (int c = 0; c < parts; c++) {
                other[c] = !open[c] && lead[c] < 0;
            }
            return other;
        }

        // 島のまわり(縦横とも reach)より外の、見える画素の過半が、背景 ground か。
        private static bool IsMostOfRest(RegionMap map, NativeBitMask ground, NativeBitMask inside, sbyte* column, int reach, ParallelOptions po) {
            int w = map.Width, h = map.Height;
            int* labels = map.Labels;
            long rest = 0, grounds = 0;
            RowLoop.For(0, h, po, y => {
                int row = y * w, last = -reach - 1, ahead = 0, all = 0, own = 0;      // last = 縦の近くに島の面がある、いちばん右の列(x + reach まで見た分)
                for (int x = 0; x < w; x++) {
                    for (; ahead < w && ahead <= x + reach; ahead++) {
                        last = column[row + ahead] != None ? ahead : last;
                    }
                    int i = row + x;
                    if (last >= x - reach || labels[i] <= 0 || (inside.Bits[i >> 6] & (1UL << (i & 63))) != 0UL) {
                        continue;
                    }
                    all++;
                    own += (ground.Bits[i >> 6] & (1UL << (i & 63))) != 0UL ? 1 : 0;
                }
                Interlocked.Add(ref rest, all);
                Interlocked.Add(ref grounds, own);
            });
            return grounds > 0 && grounds >= (double)RegionMap.MajorityShare * rest;
        }

        // 島の中(布の場所)の見方。
        private readonly struct Islands {
            private readonly Color32* _px;
            private readonly RegionMap _map;
            private readonly ulong* _inside;
            private readonly int _w, _h;

            public Islands(Color32* px, RegionMap map, ulong* inside) {
                _px = px;
                _map = map;
                _inside = inside;
                _w = map.Width;
                _h = map.Height;
            }

            public bool In(int i) => (_inside[i >> 6] & (1UL << (i & 63))) != 0UL;

            /// <summary>背景が 1 画素だけ掛かった島の縁(<see cref="IsOverlap"/>)を、島の外にする。戻り値は、外した画素(1 画素 1 ビット。並びは島と同じ)。</summary>
            public ulong[] DropOverlaps(int words, int length, ParallelOptions po) {
                Islands self = this;
                int w = _w;
                var drop = new ulong[words];        // 先に全部決めてから外す(外した順で答えが変わらないように)
                RowLoop.For(0, words, po, k => {
                    if (self._inside[k] == 0UL || self.IsAllInsideAround(k, length)) {
                        return;
                    }
                    for (int i = k << 6, end = Math.Min(length, i + 64), bit = 0; i < end; i++, bit++) {
                        drop[k] |= self.In(i) && self.IsOverlap(i % w, i / w) ? 1UL << bit : 0UL;
                    }
                });
                for (int k = 0; k < words; k++) {
                    _inside[k] &= ~drop[k];
                }
                return drop;
            }

            // 語 k の 64 画素と、そのまわりの 8 画素が、全部島の中か。
            private bool IsAllInsideAround(int k, int length) {
                long first = ((long)k << 6) - 1, last = ((long)k << 6) + 64;
                for (int row = -1; row <= 1; row++) {
                    long from = Math.Max(0, first + (long)row * _w), to = Math.Min(length - 1, last + (long)row * _w);
                    for (long word = from >> 6; from <= to && word <= to >> 6; word++) {
                        if (_inside[word] != ulong.MaxValue) {
                            return false;
                        }
                    }
                }
                return true;
            }

            // 島の中の画素 (x, y) が、背景と違う色の部品の島の縁に、背景が 1 画素だけ掛かった所か。島の縁は画素の途中を通るので、縁の 1 画素が、描いた部品の輪郭の外に出ることがある。
            // その部品を塗らないときに塗ると、縁に、塗った色の点が並ぶ。隣に、もっと内側まで続く同じ色があるか、隣も縁だけ(細い島)なら、何も描いていない布なので違う。
            private bool IsOverlap(int x, int y) {
                int at = y * _w + x;
                if (!IsRim(x, y) || !LooksLikeGround(at)) {
                    return false;
                }
                bool beside = false, part = false;
                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(_h - 1, y + 1); yy++) {
                    for (int xx = Math.Max(0, x - 1); xx <= Math.Min(_w - 1, x + 1); xx++) {
                        int i = yy * _w + xx;
                        if (i == at) {
                            continue;
                        }
                        if (!LooksLikeGround(i)) {
                            part |= In(i);
                        } else if (!In(i)) {
                            beside = true;
                        } else if (!IsRim(xx, yy)) {
                            return false;
                        }
                    }
                }
                return beside && part;
            }

            private bool LooksLikeGround(int i) => _map.Labels[i] > 0 && _map.LooksLikeGround(RegionMap.PackRgb(_px[i]));

            // 島の中の画素 (x, y) が、島の縁か(まわりの 8 画素に島の外がある)。画像の端は縁とみない。
            private bool IsRim(int x, int y) {
                for (int yy = Math.Max(0, y - 1); yy <= Math.Min(_h - 1, y + 1); yy++) {
                    for (int xx = Math.Max(0, x - 1); xx <= Math.Min(_w - 1, x + 1); xx++) {
                        if (!In(yy * _w + xx)) {
                            return true;
                        }
                    }
                }
                return false;
            }
        }

        // 画素 from〜to(両端を含む)のビットを立てる。
        private static void Fill(ulong* bits, long from, long to) {
            long first = from >> 6, last = to >> 6;
            ulong head = ulong.MaxValue << (int)(from & 63), tail = ulong.MaxValue >> (63 - (int)(to & 63));
            if (first == last) {
                bits[first] |= head & tail;
                return;
            }
            bits[first] |= head;
            for (long i = first + 1; i < last; i++) {
                bits[i] = ulong.MaxValue;
            }
            bits[last] |= tail;
        }
    }
}
