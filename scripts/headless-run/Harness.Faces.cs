// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// --regionselftest のうち、面の地図(FaceMap)と、面の中でそろえる段(MaterialMap.AlignWithinFaces)の契約。
using System;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        private static unsafe void CheckFaces(Action<bool, string> check) {
            // 上から: 明るい赤から暗い赤への長い階調(輪郭なし)、硬い輪郭で接する緑、明度の近い赤と青がぼけた輪郭(16 画素の移り変わり)でつながる帯、
            // 白と黒がぼけた輪郭(20 画素の移り変わり)でつながる帯。黒の右の端は、輪郭なしで縁取りの色へ溶ける。
            // 縁取りは暗い色で、4 辺に届くので背景になる。
            const int W = 256, H = 256, Edge = 4;
            var px = new Color32[W * H];
            Color32 At(int x, int y) {
                if (x < Edge || y < Edge || x >= W - Edge || y >= H - Edge) {
                    return new Color32(12, 12, 12, 255);
                }
                if (y < 64) {
                    int v = 220 - (x - Edge) / 2;
                    return new Color32((byte)v, (byte)(v / 5), (byte)(v / 5), 255);
                }
                if (y < 128) {
                    return new Color32(30, 180, 60, 255);
                }
                if (y < 192) {
                    int t = Math.Min(Math.Max(x - 120, 0), 16);
                    return new Color32((byte)(190 - t * 10), (byte)(30 + t * 4), (byte)(30 + t * 10), 255);
                }
                int v2 = 240 - 9 * Math.Min(Math.Max(x - 118, 0), 20) - Math.Max(x - 204, 0);
                return new Color32((byte)v2, (byte)v2, (byte)v2, 255);
            }
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    px[y * W + x] = At(x, y);
                }
            }
            RegionMap Regions(Color32[] image) {
                fixed (Color32* p = image) {
                    return RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
            }
            using RegionMap m = Regions(px);
            var map = MaterialMap.Build(m, m.Background);
            int[] face = map.Faces.FaceOfRegion;
            int RegionAt(int x, int y) => m.Labels[y * W + x];
            int FaceAt(int x, int y) => face[RegionAt(x, y)];
            check(RegionAt(8, 30) != RegionAt(W - 9, 30) && FaceAt(8, 30) == FaceAt(W - 9, 30), "面: 輪郭の無い階調は、領域が帯に分かれても 1 つの面");
            check(FaceAt(100, 30) != FaceAt(100, 100) && FaceAt(20, 150) != FaceAt(20, 100), "面: 硬い輪郭で接する所は別の面");
            // ぼけた輪郭でつながる 2 色は別の面。境は移り変わりの中だけに来る(両側の平らな所は、それぞれ 1 つの面のまま)。
            foreach ((int y, string scene) in new[] { (150, "赤と青"), (220, "白と黒") }) {
                int left = FaceAt(20, y), right = FaceAt(W - 60, y);
                bool two = left != right;
                for (int x = 20; x < W - 60; x++) {
                    two &= FaceAt(x, y) == (x < 118 ? left : right) || (x >= 118 && x < 140);
                }
                check(two, $"面: ぼけた輪郭でつながる{scene}は別の面で、境は移り変わりの中だけに来る");
            }
            int melted = 0;
            for (int k = 0; m.Background != null && k < m.AdjacencyCount; k++) {
                RegionAdjacency e = m.Adjacency[k];
                melted += m.Background[e.A] != m.Background[e.B] && e.SoftContact >= RegionMap.MajorityShare * e.Contact ? 1 : 0;
            }
            check(melted > 0, "面: 場面では、背景となだらかにつながる領域がある");
            bool alone = m.Background != null;
            for (int r = 1; alone && r <= m.RegionCount; r++) {
                for (int q = 1; q <= m.RegionCount; q++) {
                    alone &= q == r || !m.Background[r] || face[q] != face[r];
                }
            }
            check(alone, "面: 背景の領域は単独の面");

            // 階調の途中で切れる選択: 明度の幅で切った管で、階調の過半が入る場合と、届かない場合。
            int ramp = FaceAt(8, 30), first = RegionAt(20, 30);
            OkLab.RgbToOklab(m.Regions[first].R / 255f, m.Regions[first].G / 255f, m.Regions[first].B / 255f, out float L, out float a, out float b);
            var zone = new ColorZone {
                tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)px[30 * W + 20], sampleUV = new Vector2(20.5f / W, 30.5f / H),
            };
            long whole = 0;
            for (int r = 1; r <= m.RegionCount; r++) {
                whole += face[r] == ramp ? m.Regions[r].Area : 0;
            }
            // 場所を持たないスポイト色(placed が偽)は、色のいちばん近い領域を押した物とみなす。
            foreach ((bool most, bool placed) in new[] { (true, true), (false, true), (false, false) }) {
                zone.materialTube = new[] { 0.02f, L - (most ? 0.13f : 0.10f), L + 0.2f, L, a, b };
                zone.sampleUV = placed ? new Vector2(20.5f / W, 30.5f / H) : new Vector2(-1f, -1f);
                string scene = $"過半が{(most ? "選ばれた" : "選ばれていない")}・{(placed ? "場所つき" : "色だけ")}の場合";
                var tr = new MaterialTrace(m.RegionCount + 1);
                bool[] sel = map.SelectedRegions(zone, W, H, out _, tr);
                check(sel.AsSpan().SequenceEqual(map.SelectedRegions(zone, W, H)), "面の中でそろえる: 追跡ありでも選択は同じ");
                long before = 0, after = 0;
                bool told = true;
                for (int r = 1; r <= m.RegionCount; r++) {
                    bool added = tr.Reason[r] == (byte)MaterialReason.FaceAdded, dropped = tr.Reason[r] == (byte)MaterialReason.FaceDropped;
                    told &= (!added && !dropped) || (tr.ReasonStage[r] == (byte)MaterialStage.Face && sel[r] == added && tr.Value[r] >= 0f && (tr.Value[r] >= tr.Limit[r]) == added
                        && tr.Limit[r] <= RegionMap.MajorityShare);
                    if (face[r] == ramp) {
                        after += sel[r] ? m.Regions[r].Area : 0;
                        before += (sel[r] && !added) || dropped ? m.Regions[r].Area : 0;
                    }
                }
                check(most ? before > whole / 2 && before < whole : before > 0 && before < whole / 2, $"面の中でそろえる: 場面では、階調が途中で切れている({scene}。{before} / {whole})");
                check(after == whole, $"面の中でそろえる: 押した階調は、過半が選ばれていなくても塗る側へ全部そろう({scene}。{after} / {whole})");
                check(told, "面の中でそろえる: 足した・外した領域には、段 Face・理由・選ばれた割合が付く");
                // 上下・左右の反転: 同じ画素が選ばれる。
                for (int t = 1; t < 4; t++) {
                    using RegionMap turned = Regions(FlipOrient(px, W, H, t));
                    var turnedMap = MaterialMap.Build(turned, turned.Background);
                    var turnedZone = zone.Clone();
                    if (placed) {
                        turnedZone.sampleUV = new Vector2((t & 2) != 0 ? 1f - zone.sampleUV.x : zone.sampleUV.x, (t & 1) != 0 ? 1f - zone.sampleUV.y : zone.sampleUV.y);
                    }
                    check(turnedMap.Faces.FaceOfRegion.AsSpan().SequenceEqual(face) && turnedMap.SelectedRegions(turnedZone, W, H).AsSpan().SequenceEqual(sel),
                        $"面の中でそろえる: 画像の向き {t} でも、面と選択は同じ({scene})");
                }
            }

            // 階調のどこで切れていても、選ばれた画素が過半なら全部塗り、そうでなければ全部外す。外した領域は、仮の選択からも外れる。
            bool majority = true;
            for (int end = 40; end <= 220; end += 6) {
                var sel = new bool[m.RegionCount + 1];
                for (int x = Edge; x < end; x++) {
                    sel[RegionAt(x, 30)] = true;
                }
                long before = 0, after = 0;
                for (int r = 1; r <= m.RegionCount; r++) {
                    before += face[r] == ramp && sel[r] ? m.Regions[r].Area : 0;
                }
                bool[] chosen = (bool[])sel.Clone(), decisive = (bool[])sel.Clone();
                map.AlignWithinFaces(sel, decisive, Array.Empty<int>(), null);
                for (int r = 1; r <= m.RegionCount; r++) {
                    after += face[r] == ramp && sel[r] ? m.Regions[r].Area : 0;
                    majority &= decisive[r] == (chosen[r] && sel[r]);
                }
                majority &= after == (2 * before >= whole ? whole : 0);
            }
            check(majority, "面の中でそろえる: 階調のどこで切れていても、選ばれた画素の過半の側へ全部そろう。外した領域は、仮の選択からも外れる");

            // ぼけた輪郭でつながる別の色: 赤だけを選ぶ管では、赤い側だけが選ばれる。
            int red = RegionAt(20, 150), blue = RegionAt(W - 20, 150);
            OkLab.RgbToOklab(m.Regions[red].R / 255f, m.Regions[red].G / 255f, m.Regions[red].B / 255f, out L, out a, out b);
            var redZone = new ColorZone {
                tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)px[150 * W + 20], sampleUV = new Vector2(20.5f / W, 150.5f / H),
                materialTube = new[] { 0.02f, L - 0.1f, L + 0.1f, L, a, b },
            };
            bool[] onlyRed = map.SelectedRegions(redZone, W, H);
            check(onlyRed[red] && !onlyRed[blue], "面の中でそろえる: ぼけた輪郭でつながる、色みの違う部品は巻き込まない");
            CheckFaceClick(check);
            CheckFaceGradients(check);
            CheckFaceMottle(check);
        }

        // 上は明るい赤から暗い赤へ移る布、下は硬い輪郭で離れた平らな部品。布の暗い側だけが選ばれていて、部品が布の暗い側と同じ色なら、布を丸ごと外すと、同じ色が塗られる所と塗られない所に分かれる。
        // 布は、両端が平らで間が階調の物(明度の分布の山が 2 つ)と、端から端まで同じ調子で移る物(山が 1 つ)。
        private static unsafe void CheckFaceMottle(Action<bool, string> check) {
            const int W = 256, H = 256, Edge = 4, From = 60, To = 150;
            foreach ((bool flatEnds, bool sameColor, bool isPressed) in new[] { (true, true, false), (false, true, false), (true, false, false), (true, true, true), (false, true, true) }) {
                var px = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        int v = flatEnds ? 220 - 110 * Math.Min(Math.Max(x - From, 0), To - From) / (To - From) : 220 - (x - Edge) / 2;
                        bool rim = x < Edge || y < Edge || x >= W - Edge || y >= H - Edge || y / 16 == 5;
                        px[y * W + x] = rim ? new Color32(12, 12, 12, 255)
                            : y < 80 ? new Color32((byte)v, (byte)(v / 5), (byte)(v / 5), 255)
                            : sameColor ? new Color32(110, 22, 22, 255) : new Color32(30, 60, 180, 255);
                    }
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    int RegionAt(int x, int y) => m.Labels[y * W + x];
                    int[] face = map.Faces.FaceOfRegion;
                    int cloth = face[RegionAt(20, 40)], part = RegionAt(100, 160);
                    check(face[RegionAt(W - 10, 40)] == cloth && face[part] != cloth, "まだら: 場面では、上の布は 1 つの面で、下の部品は別の面");
                    var sel = new bool[m.RegionCount + 1];
                    sel[part] = true;
                    for (int x = flatEnds ? To - 5 : 180; x < W - Edge; x++) {
                        sel[RegionAt(x, 40)] = true;
                    }
                    var tr = new MaterialTrace(sel.Length);
                    bool[] before = (bool[])sel.Clone();
                    map.AlignWithinFaces(sel, new bool[sel.Length], isPressed ? new[] { RegionAt(W - 10, 40) } : Array.Empty<int>(), tr);
                    bool all = true, none = true, told = true;
                    for (int r = 1; r <= m.RegionCount; r++) {
                        all &= face[r] != cloth || sel[r];
                        none &= face[r] != cloth || !sel[r];
                        told &= (sel[r] != before[r]) == (tr.ReasonStage[r] == (byte)MaterialStage.Face);
                    }
                    int cuts = 0;
                    for (int x = Edge + 1; x < W - Edge; x++) {
                        cuts += sel[RegionAt(x, 40)] != sel[RegionAt(x - 1, 40)] ? 1 : 0;
                    }
                    if (!flatEnds && !isPressed) {
                        // つまみ(広さ)を上げていくと、管の外の続きと、面の段で外した管の中の所が一緒に入る。スポイト色に近い所だけが塗られずに残らない。
                        RegionInfo end = m.Regions[RegionAt(W - 10, 40)];
                        OkLab.RgbToOklab(end.R / 255f, end.G / 255f, end.B / 255f, out float L, out float a, out float b);
                        bool dropped = false, holes = false, whole = false;
                        for (int step = 0; step <= 10; step++) {
                            var zone = new ColorZone {
                                tolerance = Mathf.Lerp(ZonesJsonDefaults.Tolerance, 1f, step / 10f), sampleColor = new Color32(110, 22, 22, 255), sampleUV = new Vector2(100.5f / W, 160.5f / H),
                                materialTube = new[] { 0.02f, L - 0.1f, L + 0.1f, L, a, b },
                            };
                            bool[] wide = map.SelectedRegions(zone, W, H);
                            bool near = wide[RegionAt(W - 10, 40)], far = false;
                            whole = near;
                            for (int x = Edge; x < W - Edge; x++) {
                                far |= wide[RegionAt(x, 40)];
                                whole &= wide[RegionAt(x, 40)];
                            }
                            dropped |= step == 0 && !far && wide[part];
                            holes |= far && !near;
                        }
                        check(dropped && !holes && whole, $"つまみで広げる: 面の段で外した布の続きが入ったら、外した所も一緒に戻り、最大では布の全体を塗る(既定で外れる {dropped}・穴 {holes}・全体 {whole})");
                    }
                    check(told && sel[part], "まだら: そろえて変わった領域には段 Face の理由が付き、離れた部品は変わらない");
                    if (isPressed) {
                        check(all, "まだら: 押した布は、離れた部品と食い違っても、途中に切れ目を残さず全部塗る");
                    } else if (!sameColor) {
                        check(none, "まだら: 同じ色がほかに無ければ、過半が選ばれていない布は丸ごと外す");
                    } else if (!flatEnds) {
                        check(none, "まだら: 分ける谷の無い階調は、離れた部品と食い違っても、途中で切らずに丸ごと外す");
                    } else {
                        check(cuts == 1 && sel[RegionAt(To, 40)] && !sel[RegionAt(From, 40)], "まだら: 布を丸ごと外すと部品と食い違うので、階調の途中の画素の少ない所 1 か所で分けて、暗い側だけを塗る");
                    }
                }
            }
        }

        // 上は硬い輪郭で離れた平らな暗い赤、下は、同じ暗い赤の細い端から明るい赤へ移る 1 枚の布。真ん中は、両端が平らな紫の階調。
        private static unsafe void CheckFaceClick(Action<bool, string> check) {
            const int W = 384, H = 256, Edge = 4;
            var px = new Color32[W * H];
            byte Mix(int from, int to, int at, int width) => (byte)(from + (to - from) * Math.Min(Math.Max(at, 0), width) / width);
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    int v = Mix(90, 210, x - 34, 40);
                    bool rim = x < Edge || y < Edge || x >= W - Edge || y >= H - Edge;
                    px[y * W + x] = rim || y / 16 == 5 || y / 16 == 10 ? new Color32(12, 12, 12, 255)
                        : y < 80 ? new Color32(90, 15, 15, 255)
                        : y < 160 ? new Color32(Mix(60, 170, x - 120, 144), Mix(30, 130, x - 120, 144), Mix(90, 220, x - 120, 144), 255)
                        : new Color32((byte)v, (byte)(v / 6), (byte)(v / 6), 255);
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int RegionAt(int x, int y) => m.Labels[y * W + x];
                bool[] Press(int x, int y, bool connected) => map.SelectedRegions(new ColorZone {
                    tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)px[y * W + x], sampleUV = new Vector2((x + 0.5f) / W, (y + 0.5f) / H),
                    useFloodFill = connected, seedUV = connected ? new Vector2((x + 0.5f) / W, (y + 0.5f) / H) : new Vector2(-1f, -1f),
                }, W, H);
                int[] face = map.Faces.FaceOfRegion, material = map.MaterialOfRegion;
                check(material[RegionAt(20, 200)] == material[RegionAt(20, 40)] && material[RegionAt(20, 200)] != material[RegionAt(300, 200)] && face[RegionAt(20, 200)] == face[RegionAt(300, 200)],
                    "押した領域: 場面では、階調の暗い端は離れた平らな暗い赤と同じ素材で、明るい側とは別の素材・同じ面");
                bool[] all = Press(20, 200, false), joined = Press(20, 200, true);
                check(all[RegionAt(20, 200)] && all[RegionAt(20, 40)], "押した領域: 面の過半が別の素材でも、押した領域は外れない");
                check(joined[RegionAt(20, 200)] && !joined[RegionAt(20, 40)], "押した領域: つながる範囲だけを塗る指定(Shift+クリック)が、面の段の後も効く");
                check(face[RegionAt(20, 120)] == face[RegionAt(360, 120)] && material[RegionAt(20, 120)] == material[RegionAt(360, 120)],
                    "両端が平らな階調: 明度の谷が深くても、間の画素が多いので、面も素材も分けない");
                foreach (int x in new[] { 20, 190, 360 }) {
                    bool[] sel = Press(x, 120, false);
                    bool whole = true;
                    for (int q = Edge; q < W - Edge; q++) {
                        whole &= sel[RegionAt(q, 120)];
                    }
                    check(whole, $"両端が平らな階調: どこを押しても全体を塗る(x = {x})");
                }
            }
        }

        // 縦に色が移る布を、移りの長さ・色の組・ほかの部品との接し方を変えて並べ、面の分かれ方を見る。
        private static unsafe void CheckFaceGradients(Action<bool, string> check) {
            const int W = 96, H = 480, Edge = 6;
            Color32 back = new Color32(205, 205, 210, 255);
            byte Mix(int from, int to, double t) => (byte)Math.Round(from + (to - from) * Math.Min(Math.Max(t, 0.0), 1.0));
            Color32 Blend(Color32 from, Color32 to, double t) => new Color32(Mix(from.r, to.r, t), Mix(from.g, to.g, t), Mix(from.b, to.b, t), 255);
            // しわ: 色に 1 - depth * s * s を掛ける(s は 0〜1 の波)。
            Color32 Fold(Color32 c, double depth, int x, int y) {
                double s = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * (x + 18.0 * Math.Sin(y / 70.0)) / 64.0);
                return Blend(new Color32(0, 0, 0, 255), c, 1.0 - depth * s * s);
            }
            int fineParts = 0;   // 直前の Faces の布(x = 48 の列)が、面の中を細かく分けたときに分かれる数
            bool fineEnds = false;   // 直前の Faces の布の上の端と下の端が、細かく分けても同じ部分か
            void Faces(Func<int, int, Color32> inside, Action<Func<int, int, int>, Func<int, int, int>> look) {
                var px = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        px[y * W + x] = x < Edge || y < Edge || x >= W - Edge || y >= H - Edge ? back : inside(x, y);
                    }
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    var every = new bool[map.Faces.Count + 1];
                    Array.Fill(every, true);
                    int[] unit = map.Faces.RefineFaces(every, out _);
                    var parts = new System.Collections.Generic.HashSet<int>();
                    for (int y = Edge; y < H - Edge; y++) {
                        parts.Add(unit[m.Labels[y * W + 48]]);
                    }
                    fineParts = parts.Count;
                    fineEnds = unit[m.Labels[20 * W + 48]] == unit[m.Labels[(H - 20) * W + 48]];
                    look((x, y) => map.Faces.FaceOfRegion[m.Labels[y * W + x]], (x, y) => map.MaterialOfRegion[m.Labels[y * W + x]]);
                }
            }
            var pairs = new[] {
                ("空から紺", new Color32(140, 180, 240, 255), new Color32(30, 42, 80, 255)),
                ("桃からえんじ", new Color32(245, 180, 200, 255), new Color32(110, 60, 78, 255)),
                ("緑から深緑", new Color32(130, 200, 150, 255), new Color32(30, 66, 46, 255)),
            };
            foreach ((string name, Color32 from, Color32 to) in pairs) {
                // 移りが布の高さの 4 割から 6 割の間は、谷の深さが分ける境をまたぐ。どの長さでも 1 つの面・1 つの素材。
                for (int length = 180; length <= 280; length += 10) {
                    Faces((x, y) => Fold(Blend(from, to, (y - H / 2) / (double)length + 0.5), 0.06, x, y), (face, material) => {
                        check(face(48, 20) == face(48, H - 20) && material(48, 20) == material(48, H - 20), $"両端が平らな階調({name}・移り {length} 画素): 面も素材も 1 つ");
                    });
                }
                // 端から端まで同じ調子で移る階調には谷が無いので、細かく分けても 1 つのまま(領域の色の刻みで出来る浅いくぼみで切らない)。
                foreach (double reach in new[] { 0.25, 0.5, 0.75, 1.0 }) {
                    foreach (double fold in new[] { 0.0, 0.06 }) {
                        Faces((x, y) => Fold(Blend(from, to, reach * (y - Edge) / (H - 2 * Edge)), fold, x, y), (face, material) => {
                            check(fineParts == 1, $"同じ調子で移る階調({name}・移りの {reach:P0}・しわ {fold}): 細かく分けても 1 つ({fineParts})");
                        });
                    }
                }
                Faces((x, y) => Blend(from, to, (y - H / 2) / 12.0 + 0.5), (face, material) => {
                    check(face(48, 20) != face(48, H - 20) && material(48, 20) != material(48, H - 20), $"ぼけた輪郭でつながる 2 つの部品({name}・移り 12 画素): 面も素材も別");
                });
            }
            // 赤い布が、ぼけた輪郭の青い帯で上下に分かれている。面は色で分けるので上下の赤は 1 つ、細かく分けたときは、間でつながっていない上下は別(離れた似た色を巻き込まない)。
            Faces((x, y) => Blend(new Color32(40, 70, 190, 255), new Color32(190, 40, 40, 255), (Math.Abs(y - H / 2) - 60) / 30.0), (face, material) => {
                check(face(48, 20) == face(48, H - 20) && face(48, 20) != face(48, H / 2) && !fineEnds, $"別の色の帯で分かれた同じ色の布: 面は 1 つ、細かく分けると、つながっていない上下は別の部分({face(48, 20)}・{face(48, H / 2)}・{face(48, H - 20)}・{fineEnds})");
            });
            // 布の中の、ぼけた輪郭の別の色の丸。丸だけが別の面で、布は 1 つの面のまま。
            Color32 cream = new Color32(240, 225, 205, 255), dot = new Color32(190, 110, 110, 255);
            Faces((x, y) => {
                double far = Math.Sqrt((x - 48) * (x - 48) + (y - 150) * (y - 150));
                return Blend(dot, Blend(cream, new Color32(168, 158, 144, 255), y / (double)H), (far - 20.0) / 6.0);
            }, (face, material) => {
                check(face(48, 20) == face(48, H - 20) && face(48, 150) != face(48, 20), "布の中のぼけた丸: 丸だけが別の面で、布は 1 つの面のまま");
            });
            // 白い布の下の端に黒い帯、左に青い階調。青は白とも黒ともなだらかにつながらないように、下を溝で切る。
            Color32 white = new Color32(245, 245, 245, 255), black = new Color32(25, 25, 25, 255);
            Faces((x, y) => {
                if (x < 40 && y >= 330) {
                    return x >= 34 || y < 336 ? back : black;
                }
                Color32 cloth = Blend(Fold(white, 0.13, x, y), black, (y - 346) / 24.0);
                return Blend(Blend(new Color32(150, 190, 250, 255), new Color32(24, 34, 70, 255), y / 330.0), cloth, (x - 28) / 12.0);
            }, (face, material) => {
                check(face(70, 60) != face(70, H - 20) && face(70, 60) != face(12, 60), "白と黒の間の明度を、なだらかにつながる別の色の階調が埋めていても、白と黒は別の面");
            });
        }
    }
}
