// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    // 自動調整の、素材の地図を使う部分。クリックの素材を決め、スポイト色を地色へ移し、管を決める。
    internal sealed unsafe partial class MaterialMap {
        // AI 提案の投票: クリックの素材が提案の中でこの割合より少なければ、提案の中でいちばん多い素材へ移る。
        internal const double VoteMinorityShare = 0.1;

        /// <summary>
        /// クリックの素材を決め(AI 提案は投票に使う)、スポイト色をその素材の地色(いちばん大きい領域の色)にする。
        /// px は地図を作った画素(スポイト位置を移すとき、移し先の画素を色で選ぶ。null なら領域の最初の画素)。
        /// ground は島の外の背景(null 可)。スポイト位置の移し先には選ばない(背景へ移すと、背景を押したのと同じになる)。onGround = 背景そのものを押したか。そのときは、移し先も背景の中から選ぶ
        /// (背景の外へ移すと、背景を塗らないゾーンになる)。
        /// </summary>
        public void TuneZone(ColorZone zone, int w, int h, bool* evidence, int evidenceW, int evidenceH, UnityEngine.Color32* px = null, BareGround ground = null, bool onGround = false)
        {
            int n = _regions.RegionCount;
            int home = zone.HasSampleUV ? HomeRegionOfSample(zone.sampleColor, zone.sampleUV, w, h) : 0;
            if (home <= 0)
            {
                OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float L, out float a, out float b);
                home = NearestRegion(L, a, b, zone.HasSampleUV);
            }
            if (home <= 0) return;
            float[] perRegion = null;
            if (evidence != null && evidenceW > 0 && evidenceH > 0)
            {
                perRegion = new float[n + 1];
                int* labels = _regions.Labels;
                for (int y = 0; y < evidenceH; y++)
                {
                    int ty = y * h / evidenceH;
                    for (int x = 0; x < evidenceW; x++)
                    {
                        if (!evidence[y * evidenceW + x]) continue;
                        perRegion[labels[ty * w + x * w / evidenceW]] += 1f;
                    }
                }
                perRegion[0] = 0f;
            }
            int material = PickMaterial(home, perRegion);
            UnityEngine.Color pressedColor = zone.sampleColor;
            UnityEngine.Vector2 pressedUv = zone.sampleUV;
            TuneToMaterial(zone, home, material, perRegion, w, h, px, ground, onGround);
            // 縁や点を押したら隣の大きな面や提案の素材へ寄せるが、寄せた先を塗っても押した所が塗られないなら、縁ではなく、それ自身の色の線や点。押した領域の素材に戻す。
            if (MaterialOfRegion[home] != material && !IsPainted(SelectedRegions(zone, w, h), home)) {
                zone.sampleColor = pressedColor;
                zone.sampleUV = pressedUv;
                TuneToMaterial(zone, home, MaterialOfRegion[home], perRegion, w, h, px, ground, onGround);
            }
        }

        // 押した領域 home が塗られるか: 選んだ領域か、選んだ領域とほかの領域の混色(縁。混色の帯が被覆率で塗る)。混色は、選んだ色が過半のときだけ塗られたとみる
        // (白い布の黒い点を押すと、点の中の濃淡は「白が少しだけ混ざった黒」とも読めるが、塗られる強さはその少しだけで、押した所は元の色のまま残る)。
        // ぼけた縁は何段もの領域に分かれるので、混色の両端は、home の隣ではなく、home の面の外側に接する領域から探す。
        private bool IsPainted(bool[] selected, int home) {
            if (selected[home]) {
                return true;
            }
            int[] face = Faces.FaceOfRegion;
            RegionInfo* table = _regions.Regions;
            // 色(8 bit に丸めた代表色)ごとに 1 つだけ調べる(粗い布では、外側の領域が数万ある)。
            Dictionary<int, int> on = new Dictionary<int, int>(), off = new Dictionary<int, int>();
            for (int r = 1; r < selected.Length; r++) {
                if (face[r] != face[home]) {
                    continue;
                }
                for (int k = _neighborStart[r]; k < _neighborStart[r + 1]; k++) {
                    int o = _neighbors[k];
                    if (face[o] != face[home]) {
                        (selected[o] ? on : off).TryAdd(((int)Math.Round(table[o].R) << 16) | ((int)Math.Round(table[o].G) << 8) | (int)Math.Round(table[o].B), o);
                    }
                }
            }
            var pressed = new UnityEngine.Color32((byte)Math.Round(table[home].R), (byte)Math.Round(table[home].G), (byte)Math.Round(table[home].B), 255);
            foreach (int a in on.Values) {
                foreach (int b in off.Values) {
                    if (RegionMap.OnMixtureSegment(pressed, table[a].R, table[a].G, table[a].B, table[b].R, table[b].G, table[b].B, out float share, out _) && share >= RegionMap.MajorityShare && share < 1f) {
                        return true;
                    }
                }
            }
            return false;
        }

        // ゾーンを素材に合わせる: 提案に見えた色で管と色の一覧を作り、クリックの色が素材の色でなければ、スポイト色と位置を素材の地色へ移す。
        private void TuneToMaterial(ColorZone zone, int home, int material, float[] perRegion, int w, int h, UnityEngine.Color32* px, BareGround ground, bool onGround) {
            int n = _regions.RegionCount;
            zone.materialTube = perRegion != null ? FitTube(material, perRegion) : null;
            zone.materialSeenColors = null;
            zone.materialSpreadColors = null;
            if (perRegion != null && zone.materialTube != null && zone.materialTube.Length > 3)
            {
                // 提案に見えた(半分以上が提案の中)・管に入る・選んだ素材の外の領域の代表色。重複を除いて昇順に並べて保存する。
                var keys = new List<(int, int, int)>();
                for (int r = 1; r <= n; r++)
                {
                    if (MaterialOfRegion[r] == material) continue;
                    if (!SeenInProposal((float)(perRegion[r] / Math.Max(_regions.Regions[r].Area, 1)))) continue;
                    if (!InTube(zone.materialTube, r)) continue;
                    SeenKey(_regions.Regions[r], out int k0, out int k1, out int k2);
                    keys.Add((k0, k1, k2));
                }
                if (keys.Count > 0) {
                    zone.materialSpreadColors = SpreadColorsOf(zone.materialTube, material, perRegion);
                }
                if (keys.Count > 0)
                {
                    keys.Sort();
                    var list = new List<int>();
                    for (int i = 0; i < keys.Count; i++)
                    {
                        if (i > 0 && keys[i].Equals(keys[i - 1])) continue;
                        list.Add(keys[i].Item1); list.Add(keys[i].Item2); list.Add(keys[i].Item3);
                    }
                    zone.materialSeenColors = list.ToArray();
                }
            }
            zone.tolerance = ZonesJsonDefaults.Tolerance;
            if (zone.extraSamples != null) zone.extraSamples.Clear();
            // クリックした領域の色が選んだ素材の色なら、スポイト色も位置もクリックしたまま(基準色は利用者がクリックした色から決める)。
            // 置き換えるのは、クリックの色が選んだ素材の色ではないとき(縁・点を踏んで隣の面の素材へ寄せた・投票で別の素材へ移した)だけ。
            // 縁の領域は、塗る側(MaterialOfColor)が隣の大きな面へ移して素材を読み直すので、押した領域が選んだ素材でも、読み直しが別の素材
            // (部品の縁なら余白)になることがある。そのときも地色へ移す。
            if (MaterialOfRegion[home] == material
                && MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h) == material) {
                return;
            }
            RegionInfo* table = _regions.Regions;
            // 地色は、その素材でいちばん大きい領域。
            int largest = GroundRegion(material, 0, ground, onGround);
            largest = largest == 0 && onGround ? GroundRegion(material, 0) : largest;      // 背景の画素がある領域が無い素材
            if (largest == 0) return;
            // 移す先に選べる画素か: 背景を押したのでなければ、背景の外。背景を押したなら、背景の中(その領域に背景が無ければ、どこでも)。
            bool anywhere = ground == null || (onGround && ground.PixelsIn[largest] == 0);
            float alpha = zone.sampleColor.a;
            zone.sampleColor = new UnityEngine.Color(table[largest].R / 255f, table[largest].G / 255f, table[largest].B / 255f, alpha);
            // スポイト位置も地色の領域へ移す(投票で素材を移したとき、元の位置を見て元の素材へ戻らないように)。
            // 移す先は、領域の代表色にいちばん近い色の画素。領域の端の画素は、ぼけの途中の色のことがあり、走査で最初に当たった画素にすると、画像の向きによって違う端に当たる。
            int* regionOf = _regions.Labels;
            RegionInfo filling = table[largest];
            (int distance, int color, int at) best = (int.MaxValue, 0, -1);
            RowLoop.For(filling.MinY, filling.MaxY + 1, CoreParallelism.Options(), () => (near: (distance: int.MaxValue, color: 0, at: -1), last: -1), (y, found) => {
                for (int i = y * w + filling.MinX, end = y * w + filling.MaxX; i <= end; i++) {
                    if (regionOf[i] != largest || (!anywhere && ground.Has(i) != onGround)) {
                        continue;
                    }
                    int color = px == null ? 0 : (px[i].r << 16) | (px[i].g << 8) | px[i].b;
                    if (color == found.last) {
                        continue;   // 直前に見た画素と同じ色なら、先に見た方が残る
                    }
                    found.last = color;
                    int distance = px == null ? 0 : (int)Math.Round(256.0 * Math.Max(Math.Abs((float)(px[i].r - filling.R)), Math.Max(Math.Abs((float)(px[i].g - filling.G)), Math.Abs((float)(px[i].b - filling.B)))));
                    if ((distance, color, i).CompareTo(found.near) < 0) {
                        found.near = (distance, color, i);
                    }
                }
                return found;
            }, found => {
                lock (this) {
                    if (found.near.at >= 0 && found.near.CompareTo(best) < 0) {
                        best = found.near;
                    }
                }
            });
            int at = best.at;
            if (at >= 0) {
                zone.sampleUV = new UnityEngine.Vector2((float)(at % w + 0.5f) / w, (float)(at / w + 0.5f) / h);
            }
        }

        /// <summary>
        /// 地色の領域: 素材の中の、仲間(sub。0 ならそれを問わない)でいちばん大きい領域。仲間の領域が無ければ素材の全体から。台紙を分けた地図では、台紙からは選ばない。
        /// 島の外の背景 ground(null 可)の画素は、広さに数えない。onGround(背景そのものを押した)なら、逆に、背景の画素だけを数える。
        /// </summary>
        private int GroundRegion(int material, int sub, BareGround ground = null, bool onGround = false) {
            RegionInfo* table = _regions.Regions;
            int AreaOf(int r) => ground == null ? table[r].Area : onGround ? ground.PixelsIn[r] : table[r].Area - ground.PixelsIn[r];
            int largest = 0;
            for (int pass = 0; pass < 2 && largest == 0; pass++) {
                for (int r = 1; r <= _regions.RegionCount; r++) {
                    if (MaterialOfRegion[r] != material || (pass == 0 && sub > 0 && SubOfRegion[r] != sub) || (_regions.PlainPixels != null && _regions.Sheet[r]) || AreaOf(r) <= 0) {
                        continue;
                    }
                    if (largest == 0 || AreaOf(r) > AreaOf(largest)) {
                        largest = r;
                    }
                }
            }
            return largest;
        }

        /// <summary>
        /// ゾーンが選ぶ素材の地色(クリックの色の仲間の中でいちばん大きい領域の代表色)。縁の混色の解析が「素材の色」に使う。
        /// スポイト色はクリックした濃淡のままなので、縁の解析がクリック位置に依らないよう、素材の側から決める。決まらなければスポイト色。
        /// </summary>
        internal UnityEngine.Color GroundColor(ColorZone zone, int w, int h) {
            int mine = MaterialOfColor(zone.sampleColor, zone.HasSampleUV, zone.sampleUV, w, h);
            if (mine <= 0) {
                return zone.sampleColor;
            }
            int anchor = SampleRegion(zone, w, h);
            int sub = anchor > 0 && MaterialOfRegion[anchor] == mine ? SubOfRegion[anchor] : 0;
            int largest = GroundRegion(mine, sub);
            if (largest == 0) {
                return zone.sampleColor;
            }
            RegionInfo* table = _regions.Regions;
            return new UnityEngine.Color(table[largest].R / 255f, table[largest].G / 255f, table[largest].B / 255f, 1f);
        }

        /// <summary>
        /// クリックした領域の素材。<paramref name="evidencePerRegion"/> は AI 提案の領域ごとの画素数(添字は領域の番号。無ければ null)。
        /// 縁や点(隣の面へ寄せられる小さな領域)をクリックして、寄せた先の素材が提案の中で少数なら、提案の中でいちばん多い素材を選ぶ。
        /// 面をクリックしたときは、提案がどこを覆っていてもクリックの素材。
        /// </summary>
        public int PickMaterial(int homeRegion, float[] evidencePerRegion)
        {
            int mine = MaterialOfRegion[AnchorRegion(homeRegion)];
            if (evidencePerRegion == null) return mine;
            RegionInfo* table = _regions.Regions;
            // 投票は、縁や点の色をクリックしたときの救い。面をクリックした(クリックの領域が小さな縁・点ではなく、アンカーへ移らない)ときは、
            // AI 提案がどこを覆っていても、クリックの素材を選んだとみなす(提案が隣の大きな部品を含む・別の部品へずれることがあるので)。
            if (AnchorRegion(homeRegion) == homeRegion) {
                return mine;
            }
            var share = new double[Count + 1];
            double total = 0.0;
            int n = Math.Min(evidencePerRegion.Length - 1, _regions.RegionCount);
            for (int r = 1; r <= n; r++)
            {
                double v = evidencePerRegion[r];
                if (v <= 0.0) continue;
                share[MaterialOfRegion[r]] += v;
                total += v;
            }
            if (total <= 0.0 || share[mine] >= VoteMinorityShare * total) return mine;
            int best = mine;
            for (int m = 1; m <= Count; m++)
                if (share[m] > share[best]) best = m;
            if (best == mine) return mine;
            // 提案が素材のどれだけを覆うか(提案の中の画素 / 素材の面積)で比べ、クリックの素材の方がよく覆われていれば移さない
            // (提案が大きな別の素材の一部を含むだけのとき、細い縁取りなどのクリックの素材を捨てない)。
            var area = new double[Count + 1];
            for (int r = 1; r <= _regions.RegionCount; r++) area[MaterialOfRegion[r]] += table[r].Area;
            if (share[mine] / Math.Max(area[mine], 1.0) >= share[best] / Math.Max(area[best], 1.0)) return mine;
            return best;
        }
    }
}
