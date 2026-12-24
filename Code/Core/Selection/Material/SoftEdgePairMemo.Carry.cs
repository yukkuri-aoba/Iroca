// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    // 組の控えのうち、同じゾーンの前の帯から引き継いで作る所。領域の地図を読むので、地図の無い単体検査(scripts/unit-run)から分けてある。
    internal sealed unsafe partial class SoftEdgePairMemo {
        /// <summary>前の帯の控えから値を写した組の数(<see cref="TryCarry"/>)。</summary>
        public int Carried { get; private set; }

        /// <summary>
        /// 同じゾーンの前の帯の控え previous から、帯 edge の控えを作る(前の帯と、一覧・幅が同じこと。listedBefore は前の帯の升の領域)。中身は <see cref="TryBuild"/> と同じ組で、
        /// 前と同じ値になる組には値を写し、ほかの組は「まだ計算していない」印のまま返す。
        /// <para>
        /// 組の値は、近くの領域の一覧に載る領域を選んだか・領域の核の幅・倍率・画素の色だけで決まる。だから、倍率が同じで、一覧に「選んだかか幅が変わった領域」が
        /// 1 つも載っていない領域の組は、前の値のまま。画素から集め直すのは、新しく帯に入った領域の組だけ。
        /// </para>
        /// </summary>
        public static SoftEdgePairMemo TryCarry(SoftEdgePairMemo previous, MaterialMap.SoftEdge edge, bool[] listedBefore, RegionMap regions, byte* rgba, int w, int h, int maxPairs) {
            SoftEdgeRegion[] table = edge.Table, before = previous._table;
            bool[] listed = edge.Listed;
            int n = table.Length - 1;
            var added = new bool[n + 1];
            var changed = new bool[n + 1];
            var box = new Box { MinX = w, MinY = h, MaxX = -1, MaxY = -1 };
            long addedPixels = 0;
            for (int r = 1; r <= n; r++) {
                changed[r] = table[r].SelectedWeight != before[r].SelectedWeight || table[r].InvWidth != before[r].InvWidth;
                if (listed[r] && !listedBefore[r]) {
                    added[r] = true;
                    RegionInfo info = regions.Regions[r];
                    box = new Box { MinX = Math.Min(box.MinX, info.MinX), MinY = Math.Min(box.MinY, info.MinY), MaxX = Math.Max(box.MaxX, info.MaxX), MaxY = Math.Max(box.MaxY, info.MaxY) };
                    addedPixels += info.Area;
                }
            }
            bool[] same = previous._lambda == edge.Lambda ? edge.Lists.WithoutAny(listed, changed) : new bool[n + 1];
            SoftEdgePairMemo fresh = null;
            try {
                if (addedPixels > 0) {
                    fresh = CollectWithin(added, table, edge.Width, edge.Lambda, regions.Labels, rgba, w, h, box, (int)Math.Min(maxPairs, addedPixels));
                    if (fresh.IsEmpty) {
                        return new SoftEdgePairMemo(table, edge.Width, edge.Lambda, w, h, null, 0, 0);
                    }
                }
                int kept = 0;
                for (int s = 0; s <= previous._mask; s++) {
                    long key = previous._slots[s].Key;
                    kept += key >= 0L && listed[key >> 24] ? 1 : 0;
                }
                long count = (long)kept + (fresh != null ? fresh.Count : 0);
                if (count == 0 || count > maxPairs) {
                    return new SoftEdgePairMemo(table, edge.Width, edge.Lambda, w, h, null, 0, 0);
                }
                SoftEdgePairMemo built = Allocate(table, edge.Width, edge.Lambda, w, h, (int)count);
                for (int s = 0; s <= previous._mask; s++) {
                    Slot old = previous._slots[s];
                    if (old.Key < 0L || !listed[old.Key >> 24]) {
                        continue;
                    }
                    int slot = built.Insert(old.Key);
                    if (same[old.Key >> 24]) {
                        built._slots[slot].Strength = old.Strength;
                        built._slots[slot].Source = old.Source;
                        built.Carried++;
                    }
                }
                for (int s = 0; fresh != null && s <= fresh._mask; s++) {
                    if (fresh._slots[s].Key >= 0L) {
                        built.Insert(fresh._slots[s].Key);
                    }
                }
                return built;
            } finally {
                fresh?.Release();
            }
        }
    }
}
