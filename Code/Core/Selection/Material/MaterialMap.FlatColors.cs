// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // 平らに塗った同じ色の部品の、塗る・塗らないをそろえる所。
    internal sealed unsafe partial class MaterialMap {
        private FlatPalette _flatPalette;

        /// <summary>
        /// 1 つの色で平らに塗られた単位(そろえた面か部分で、いちばん広い領域が過半を占める物)の塗る・塗らないを、同じ色の平らな単位の、広い方にそろえる。離れた所にある
        /// 同じ色の部品の一方だけが、数画素のなだらかな接触やぼけた境を伝って入る・外れることがあるため。押した領域と、押した所のある単位の地と同じ色は、塗る側にそろえる。
        /// 足すのは、押した素材(wanted。null なら問わない)の色だけ。塗った部品に過半を囲まれた単位は外さない(布の中の陰)。
        /// 余白とツヤ(glints)は、数えず、動かさない。余白は塗らないと決めてあるだけで、ツヤは囲まれ方で足した物なので、どちらも、その色を塗るかどうかの証拠にならない
        /// (余白を数えると、余白と同じ白の布が、余白の広さに負けて外れる)。
        /// </summary>
        internal void AgreeOnFlatColors(bool[] selected, bool[] glints, int[] clicked, int[] unit, MaterialTrace trace, bool[] wanted = null) {
            RegionInfo* table = _regions.Regions;
            FlatPalette palette = Flats();
            int units = Faces.UnitCount;
            long[] area = new long[units + 1], on = new long[units + 1];
            int[] ground = new int[units + 1];
            for (int r = 1; r < selected.Length; r++) {
                int u = unit[r];
                area[u] += table[r].Area;
                on[u] += selected[r] ? table[r].Area : 0;
                if (ground[u] == 0 || IsWider(table[r], table[ground[u]])) {
                    ground[u] = r;
                }
            }
            // 色ごとの、平らな単位の広さと、そのうち塗る単位の広さ。
            long[] all = new long[palette.Count], painted = new long[palette.Count];
            bool some = false, other = false;
            for (int u = 1; u <= units; u++) {
                int r = ground[u];
                if (r == 0 || palette.ColorOfRegion[r] < 0 || table[r].Area < RegionMap.MajorityShare * area[u] || glints[r] || (_background != null && _background[r])) {
                    ground[u] = 0;
                    continue;
                }
                bool paint = 2 * on[u] >= area[u];
                all[palette.ColorOfRegion[r]] += area[u];
                painted[palette.ColorOfRegion[r]] += paint ? area[u] : 0;
                some |= paint;
                other |= !paint;
            }
            if (!some || !other) {
                return;
            }
            var pressed = new bool[palette.Count];
            foreach (int r in clicked) {
                if (r > 0 && selected[r]) {
                    Press(r);
                    Press(ground[unit[r]] > 0 ? ground[unit[r]] : r);
                }
            }
            void Press(int r) {
                foreach (int color in palette.Near(table[r])) {
                    pressed[color] = true;
                }
            }
            var turn = new sbyte[units + 1];
            for (int u = 1; u <= units; u++) {
                int r = ground[u];
                if (r == 0) {
                    continue;
                }
                int color = palette.ColorOfRegion[r];
                bool now = 2 * on[u] >= area[u], paint = pressed[color] || 2 * palette.Sum(painted, color) >= palette.Sum(all, color);
                if (now != paint && (!paint || wanted == null || IsWanted(wanted, r))) {
                    turn[u] = (sbyte)(paint ? 1 : -1);
                }
            }
            // 塗った部品に囲まれた単位。
            long[] contact = new long[units + 1], beside = new long[units + 1];
            for (int r = 1; r < selected.Length; r++) {
                int u = unit[r];
                if (turn[u] >= 0) {
                    continue;
                }
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int next = _neighbors[k];
                    if (unit[next] != u) {
                        contact[u] += _neighborContact[k];
                        beside[u] += selected[next] && turn[unit[next]] >= 0 ? _neighborContact[k] : 0;
                    }
                }
            }
            for (int r = 1; r < selected.Length; r++) {
                int u = unit[r], t = turn[u];
                if (t == 0 || selected[r] == t > 0 || (t < 0 && beside[u] > RegionMap.MajorityShare * contact[u])) {
                    continue;
                }
                selected[r] = t > 0;
                if (selected[r]) {
                    trace?.Enter(r, MaterialStage.SameColor, MaterialReason.FlatColorAdded);
                } else {
                    trace?.Drop(r, MaterialStage.SameColor, MaterialReason.FlatColorDropped);
                }
            }
        }

        // a が b より広いか。同じ広さなら、代表色で決める(領域の番号で決めると、画像の向きで答えが変わる)。
        private static bool IsWider(in RegionInfo a, in RegionInfo b) => a.Area != b.Area ? a.Area > b.Area : (a.R, a.G, a.B).CompareTo((b.R, b.G, b.B)) > 0;

        // 平らな色の一覧。最初に使うときに 1 度だけ作る。
        private FlatPalette Flats() {
            FlatPalette made = System.Threading.Volatile.Read(ref _flatPalette);
            if (made == null) {
                made = new FlatPalette(_regions);
                System.Threading.Volatile.Write(ref _flatPalette, made);
            }
            return made;
        }

        // 縁や点でない(AnchorArea 以上の)領域の代表色の一覧。平らな面の代表色は、ぼけた縁の画素の分だけ揺れるので、RegionMap.GroundNoise 以内の色を同じ色とみなす。
        private sealed class FlatPalette {
            /// <summary>領域の番号 → 色の番号(0 から。縁や点は −1)。</summary>
            public readonly int[] ColorOfRegion;
            /// <summary>色の数。</summary>
            public int Count => _keys.Count;
            private readonly List<int> _keys = new List<int>();
            private readonly Dictionary<int, int> _colorOfKey = new Dictionary<int, int>();
            private readonly int[][] _near;     // 色の番号 → 同じ色とみなす色の番号(使った色の分だけ作る)

            public FlatPalette(RegionMap regions) {
                RegionInfo* table = regions.Regions;
                ColorOfRegion = new int[regions.RegionCount + 1];
                ColorOfRegion[0] = -1;
                for (int r = 1; r <= regions.RegionCount; r++) {
                    ColorOfRegion[r] = -1;
                    if (table[r].Area < AnchorArea) {
                        continue;
                    }
                    int key = KeyOf(table[r]);
                    if (!_colorOfKey.TryGetValue(key, out int color)) {
                        _colorOfKey.Add(key, color = _keys.Count);
                        _keys.Add(key);
                    }
                    ColorOfRegion[r] = color;
                }
                _near = new int[_keys.Count][];
            }

            // 代表色を 8 bit に丸めた値。成分ごとに 10 bit ずつ(足し引きしても隣の成分へあふれない)。
            private static int KeyOf(in RegionInfo r) => (((int)Math.Round(r.R) + 256) << 20) | (((int)Math.Round(r.G) + 256) << 10) | ((int)Math.Round(r.B) + 256);

            /// <summary>領域 r の代表色と同じ色とみなす、一覧の色の番号。</summary>
            public int[] Near(in RegionInfo r) => Near(KeyOf(r));

            private int[] Near(int key) {
                var near = new List<int>();
                for (int red = -RegionMap.GroundNoise; red <= RegionMap.GroundNoise; red++) {
                    for (int green = -RegionMap.GroundNoise; green <= RegionMap.GroundNoise; green++) {
                        for (int blue = -RegionMap.GroundNoise; blue <= RegionMap.GroundNoise; blue++) {
                            if (_colorOfKey.TryGetValue(key + (red << 20) + (green << 10) + blue, out int color)) {
                                near.Add(color);
                            }
                        }
                    }
                }
                return near.ToArray();
            }

            /// <summary>色ごとの広さ areas の、色 color と同じ色とみなす物の合計。</summary>
            public long Sum(long[] areas, int color) {
                // 並べて呼ばれても、同じ中身を 2 度作るだけ。
                int[] near = System.Threading.Volatile.Read(ref _near[color]);
                if (near == null) {
                    near = Near(_keys[color]);
                    System.Threading.Volatile.Write(ref _near[color], near);
                }
                long sum = 0;
                foreach (int k in near) {
                    sum += areas[k];
                }
                return sum;
            }
        }
    }
}
