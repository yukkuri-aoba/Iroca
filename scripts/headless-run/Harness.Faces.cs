// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// --regionselftest のうち、面の地図(FaceMap)と、面の中でそろえる段(MaterialMap.AlignWithinFaces)の契約。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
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

            // 階調の途中で切れる選択: 途中から暗い側の色が管の幅を外れる(管の線がそこで別の色へ折れる)場合。階調の過半が入るときと、届かないとき。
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
                float cut = L - (most ? 0.13f : 0.10f);
                float below = (float)(MaterialMap.TubeLightMargin - MaterialMap.TubeSeenLightMargin);   // 芯の明度の下端が cut に来るように
                zone.materialTube = new[] { 0.02f, cut - below, L + 0.2f, cut - 0.002f, a + 0.6f, b, cut, a, b, L, a, b };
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
            CheckWidenAmongManyParts(check);
            CheckSameColorLeftovers(check);
            CheckTubeGrowth(check);
            CheckSameColorCut(check);
            CheckEdgeBetweenFlatFaces(check);
            CheckPressedDetail(check);
            CheckPressedDot(check);
            CheckShadeOfWhite(check);
            CheckFadeToWhite(check);
            CheckFadeOnlyToWhite(check);
            CheckClothOnMargin(check);
            CheckGrayStep(check);
            CheckChromaGate(check);
            CheckWhiteShade(check);
            CheckFadeIntoMargin(check);
            CheckFadeAcrossOutline(check);
            CheckConnectedOnly(check);
            CheckIncludeBesideMargin(check);
            CheckBlurredEdge(check);
            CheckLineEnd(check);
            CheckGrayEdge(check);
            CheckMaskedEdge(check);
            CheckShadeOfCloth(check);
            CheckMovedSample(check);
            CheckDarkPartApart(check);
            CheckNarrowDropsWholeParts(check);
            CheckPieceOfLargeFace(check);
            CheckFoldBesidePainted(check);
            CheckStripesOfSimilarHue(check);
            CheckColorNotInPicture(check);
            CheckThinBlends(check);
            CheckEdgeOfOtherCloths(check);
            CheckPressBesideMargin(check);
            CheckUnseenFadeIntoWhite(check);
            CheckFadeBesideWhiteCloth(check);
            CheckPressFoldOnMargin(check);
            CheckPressMeltedEdge(check);
            CheckPressBesideOutline(check);
            CheckSameClothMelted(check);
            CheckMarginFades(check);
            CheckTwoWayRamp(check);
            CheckCloseColoredParts(check);
            CheckWeaveOfPaleCloth(check);
            CheckPaleClothOnMargin(check);
            CheckBroadBlend(check);
            CheckVividNeighbor(check);
            CheckEdgeShare(check);
            CheckKnobReachesWhite(check);
            CheckKnobSkipsFolds(check);
            CheckSeamAboveFade(check);
            CheckDarkClothOnBlackMargin(check);
            CheckLightOnMarginColoredCloth(check);
            CheckPressDeepShadeBesideOutline(check);
            CheckFaintShadeOfPaintedColor(check);
            CheckWhiteBesideNavy(check);
            CheckNavyIsNotShade(check);
            CheckFlatColorsAgree(check);
            CheckMarginDoesNotVote(check);
            CheckThinOutline(check);
            CheckSpeckledThreadRim(check);
            CheckLineOwner(check);
            CheckBlackGroundKeepsShading(check);
            CheckThinWhiteOnDark(check);
            CheckWeave(check);
            CheckGoldThreads(check);
            CheckKnitShade(check);
            CheckWhitePetals(check);
            CheckNoiseBesideStripe(check);
            CheckDetachedOverlay(check);
            CheckWallBesideClear(check);
            CheckMarginOfZone(check);
            CheckExcludeKeepsColors(check);
            CheckMaskOnlySteps(check);
            CheckDragMatchesConfirm(check);
            CheckDarkCast(check);
            CheckTintHue(check);
            CheckPressedMinority(check);
            CheckPartBesideWideFace(check);
            CheckSheet(check);
        }

        // 灰色の線をはさんだ黒い布の、わずかに紫へにじんだ所(押した所)と、にじみの無い所。JPEG の 3 階調ほどのにじみなので、同じ黒い布として両方塗る
        // (紫の側を「色のある布」と見て、色の無い所を別の部品として外さない)。
        private static unsafe void CheckDarkCast(Action<bool, string> check) {
            const int Q = 64;
            var px = new Color32[Q * Q];
            for (int i = 0; i < px.Length; i++) {
                px[i] = i % Q < 24 ? new Color32(32, 30, 35, 255) : i % Q < 40 ? new Color32(150, 150, 150, 255) : new Color32(27, 27, 27, 255);
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, Q, Q, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m);
                int cast = m.Labels[0], plain = m.Labels[Q - 1];
                OkLab.RgbToOklab(32 / 255f, 30 / 255f, 35 / 255f, out float L, out float a, out float b);
                var tube = new[] { 0f, L - (float)MaterialMap.TubeLightMargin, L + (float)MaterialMap.TubeLightMargin, L, a, b };
                check(cast != plain, "黒い布のにじみ: 場面では、にじんだ所とそうでない所が別の領域");
                MaterialMap.SeenKey(m.Regions[plain], out int k0, out int k1, out int k2);
                var sel = new bool[m.RegionCount + 1];
                sel[cast] = true;
                map.AddEvidenceInTube(sel, tube, new[] { k0, k1, k2 }, null);
                check(sel[cast] && sel[plain], "黒い布のにじみ: 提案に見えた、にじみの無い黒も一緒に塗る");
            }
        }

        // 茶色の布に囲まれた 2 つの四角。茶色と白の混ざった色(布の色の写り込み)は塗り替わり、灰桃色の別の布は元の色のまま。
        private static unsafe void CheckTintHue(Action<bool, string> check) {
            const int Q = 512;
            Color32 cloth = new Color32(153, 97, 53, 255), cast = new Color32(204, 176, 154, 255), other = new Color32(156, 135, 140, 255);
            var px = new Color32[Q * Q];
            for (int i = 0; i < px.Length; i++) {
                int x = i % Q, y = i / Q;
                bool inside = y >= 200 && y < 300;
                px[i] = inside && x >= 80 && x < 180 ? cast : inside && x >= 320 && x < 420 ? other : cloth;
            }
            var zone = new ColorZone {
                name = "tint", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)cloth, targetColor = new Color(0.15f, 0.4f, 0.5f),
                tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(20.5f / Q, 20.5f / Q),
            };
            zone.EnsureId();
            PixelProcessor.ProcessPixelsArray(px, Q, Q, null, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
            Color32 c = px[250 * Q + 130], o = px[250 * Q + 370];
            check(px[0].r < 100 && c.r < cast.r - 20, $"色移りの向き: 布の色の写り込みは、混ざった分だけ塗り替わる({c.r},{c.g},{c.b})");
            check(Math.Abs(o.r - other.r) <= 2 && Math.Abs(o.g - other.g) <= 2 && Math.Abs(o.b - other.b) <= 2, $"色移りの向き: 囲まれた灰桃色の別の布は、元の色のまま({o.r},{o.g},{o.b})");
        }

        // 上は、生成りから灰色へゆるやかに移る 1 つの面。下は、硬い輪郭で離れた、上の生成りの側と同じ色の部品。灰色の素材は上の面の過半に届かず、上の生成りまで塗ると下の生成りと食い違うので、灰色を押しても生成りは塗らない。生成りを押せば、面の過半なので全部塗る。
        private static unsafe void CheckPressedMinority(Action<bool, string> check) {
            const int W = 512, H = 192, Edge = 4, From = 60, To = 460;
            Color32 cream = new Color32(150, 135, 105, 255), gray = new Color32(150, 150, 150, 255);
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    bool rim = x < Edge || y < Edge || x >= W - Edge || y >= H - Edge || y / 8 == 11 || (y > H / 2 && x > W / 2);
                    px[y * W + x] = rim ? new Color32(12, 12, 12, 255) : Color32.Lerp(cream, gray, Mathf.Clamp01((x - From) / (float)(To - From)));
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int left = m.Labels[H / 4 * W + 20], right = m.Labels[H / 4 * W + W - 20];
                int[] face = map.Faces.FaceOfRegion, material = map.MaterialOfRegion;
                long own = 0, whole = 0;
                for (int r = 1; r <= m.RegionCount; r++) {
                    whole += face[r] == face[left] ? m.Regions[r].Area : 0;
                    own += face[r] == face[left] && material[r] == material[right] ? m.Regions[r].Area : 0;
                }
                check(face[left] == face[right] && material[left] != material[right] && 2 * own < whole, $"押した少数の色: 場面では、生成りと灰色は同じ面の別の素材で、灰色は面の過半に届かない({own} / {whole})");
                bool[] Press(int x) => map.SelectedRegions(new ColorZone {
                    tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)px[H / 4 * W + x], sampleUV = new Vector2((x + 0.5f) / W, (H / 4 + 0.5f) / H),
                }, W, H);
                bool[] byCream = Press(20), byGray = Press(W - 20);
                check(byGray[right] && !byGray[left], "押した少数の色: 灰色を押すと灰色を塗り、面の過半を占める生成りは塗らない");
                check(byCream[left] && byCream[right], "押した少数の色: 生成りを押すと、面の過半なので全部塗る");
            }
        }

        // 広い平らな紫灰の面が、ぼけた境で、青緑寄りの灰色の部品の暗い端につながる。暗い端は細く、部品の残りは明るい側へ移る。紫灰だけを塗るとき、部品の暗い端は、色が離れているので塗らない。
        private static unsafe void CheckPartBesideWideFace(Action<bool, string> check) {
            const int W = 1024, H = 128, From = 872, To = 880, End = 888;
            Color32 wide = new Color32(89, 88, 106, 255), dark = new Color32(108, 120, 127, 255), light = new Color32(163, 171, 167, 255);
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    px[y * W + x] = x < End ? Color32.Lerp(wide, dark, Mathf.Clamp01((x - From) / (float)(To - From))) : Color32.Lerp(dark, light, (x - End) / (float)(W - 1 - End));
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m);
                var sel = new bool[m.RegionCount + 1];
                int big = m.Labels[10], end = m.Labels[(To + End) / 2];
                sel[big] = true;
                check(big != end && m.Regions[end].Area * 10 < m.Regions[big].Area, "広い面の隣: 場面では、部品の暗い端は、広い面よりずっと小さい別の領域");
                float[] row = FirstRowStrength(px, W, H, m, map, sel);
                float onBig = row[10], onEnd = row[(To + End) / 2];
                check(onBig == 1f && onEnd < 0.05f, $"広い面の隣: 広い面は塗り、色の離れた部品の端は、面積の差があっても塗らない(強さ {onBig:F3}・{onEnd:F3})");
            }
        }

        // 色移りの升を、追跡に記録しながら決める。記録せずに升にした領域があれば、例外にする(実物の絵では動かないことの多い経路も、合成の場面で見る)。
        private static MaterialMap.Tint TintRecorded(MaterialMap map, bool[] selected) {
            var trace = new MaterialTrace(selected.Length);
            trace.EndStage(MaterialStage.Material, selected);   // 始めの選択を覚えさせる(ここまでは記録なしに数えられる)
            int before = trace.Unrecorded;
            MaterialMap.Tint tint = map.TintRegions(selected, trace: trace);
            trace.EndStage(MaterialStage.Tint, selected, tint);
            if (trace.Unrecorded != before) {
                throw new InvalidOperationException($"色移りの段に、記録せずに扱いを変えた領域が {trace.Unrecorded - before} ある");
            }
            return tint;
        }

        // 領域 selected を選んだときの、いちばん上の行の強さ(色移りの升を決めて、強さの段を通す)。
        private static unsafe float[] FirstRowStrength(Color32[] px, int w, int h, RegionMap m, MaterialMap map, bool[] selected) {
            var picked = (bool[])selected.Clone();
            var paint = new MaterialMap.RegionPaint { Selected = picked, Tint = TintRecorded(map, picked) };
            var row = new float[w];
            fixed (Color32* p = px)
            fixed (float* r = row) {
                new PixelProcessor.MaterialStrengthRows(m, paint, p, w, h, picked, null).Row(0, 0, w, r);
            }
            return row;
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
                        // つまみ(広さ)を上げていくと、管の外の続きが過半に届いた所で、面の段で外した管の中の所も一緒に、布が丸ごと入る。途中のどの広さでも、布の一部だけが塗られることは無い。
                        RegionInfo end = m.Regions[RegionAt(W - 10, 40)];
                        OkLab.RgbToOklab(end.R / 255f, end.G / 255f, end.B / 255f, out float L, out float a, out float b);
                        bool dropped = false, partial = false, whole = false, jumped = false;
                        for (int step = 0; step <= 40; step++) {
                            var zone = new ColorZone {
                                tolerance = Mathf.Lerp(ZonesJsonDefaults.Tolerance, 1f, step / 40f), sampleColor = new Color32(110, 22, 22, 255), sampleUV = new Vector2(100.5f / W, 160.5f / H),
                                materialTube = new[] { 0.02f, L - 0.1f, L + 0.1f, L, a, b },
                            };
                            bool[] wide = map.SelectedRegions(zone, W, H);
                            bool any = false;
                            whole = true;
                            for (int x = Edge; x < W - Edge; x++) {
                                any |= wide[RegionAt(x, 40)];
                                whole &= wide[RegionAt(x, 40)];
                            }
                            dropped |= step == 0 && !any && wide[part];
                            partial |= any && !whole;
                            jumped |= any && step <= 4;
                        }
                        check(dropped && !partial && whole, $"つまみで広げる: 面の段で外した布は、広げた画素が過半に届くまで塗らず、届いたら丸ごと塗る(既定で外れる {dropped}・途中で一部だけ塗る {partial}・最大で全体 {whole})");
                        check(!jumped, "つまみで広げる: 既定をわずかに超えただけでは、面の段が外した布は戻らない");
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

        // 選んだ領域(提案に見えた分)だけから作った管。続く色へは伸ばさない。
        private static unsafe float[] SeenOnlyTube(RegionMap m, Func<RegionInfo, bool> seen) {
            var lab = new double[3 * (m.RegionCount + 1)];
            var regions = new List<int>();
            var weight = new List<int>();
            for (int r = 1; r <= m.RegionCount; r++) {
                OkLab.RgbToOklab(m.Regions[r].R / 255f, m.Regions[r].G / 255f, m.Regions[r].B / 255f, out float L, out float a, out float b);
                lab[r * 3] = L;
                lab[r * 3 + 1] = a;
                lab[r * 3 + 2] = b;
                if (seen(m.Regions[r])) {
                    regions.Add(r);
                    weight.Add(m.Regions[r].Area);
                }
            }
            return new TubeFitter(lab, regions, weight).Fit();
        }

        // 管が、提案に見えた分から、色のすき間なく続く所へ伸びること(MaterialMap.FitTube)。縦の帯 1 本が 1 つの色。左の 8 本だけを提案が覆う。
        // 帯の色は、提案の外で少しずつ離れていく(糸ごとに色の違う布)。右端は、同じ素材と判定されていても、色の離れた別の部品。
        private static unsafe void CheckTubeGrowth(Action<bool, string> check) {
            const int Strip = 8, Strips = 32, Seen = 8, W = Strip * Strips, H = 64;
            void Scene(Func<int, Color32> colorOf, int marginStrip, Action<MaterialMap, RegionMap, float[], bool[]> then) {
                var px = new Color32[W * H];
                for (int i = 0; i < px.Length; i++) {
                    px[i] = colorOf(i % W / Strip);
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    bool[] margin = null;
                    if (marginStrip >= 0) {
                        margin = new bool[m.RegionCount + 1];
                        margin[m.Labels[marginStrip * Strip + Strip / 2]] = true;
                    }
                    var map = MaterialMap.Build(m, margin);
                    var votes = new bool[W * H];
                    for (int i = 0; i < votes.Length; i++) {
                        votes[i] = i % W < Seen * Strip;
                    }
                    for (int r = 1; r <= m.RegionCount; r++) {
                        map.MaterialOfRegion[r] = map.MaterialOfRegion[m.Labels[0]];     // 管だけを見るので、素材は 1 つにそろえる
                    }
                    var zone = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = px[2 * Strip], sampleUV = new Vector2((2 * Strip + 0.5f) / W, 0.5f) };
                    fixed (bool* vp = votes) {
                        map.TuneZone(zone, W, H, vp, W, H);
                    }
                    var inside = new bool[m.RegionCount + 1];
                    for (int r = 1; r <= m.RegionCount; r++) {
                        inside[r] = true;
                    }
                    map.ApplyTube(inside, zone.materialTube);
                    then(map, m, zone.materialTube, inside);
                }
            }
            Color32 Gold(int strip) {
                double light = 150 + strip * 7 % 5 * 14, blue = 0.45 + (strip < Seen ? 0.004 * (strip % 4) : 0.015 * (strip - Seen + 1));
                return strip >= 28 ? new Color32(230, 150, 10, 255) : new Color32((byte)light, (byte)(light * 0.78), (byte)(light * blue), 255);
            }
            Scene(Gold, -1, (map, m, tube, inside) => {
                int At(int strip) => m.Labels[strip * Strip + Strip / 2];
                var before = new bool[m.RegionCount + 1];
                for (int r = 1; r <= m.RegionCount; r++) {
                    before[r] = true;
                }
                map.ApplyTube(before, SeenOnlyTube(m, r => r.MaxX < Seen * Strip));
                int cloth = 0, first = 0;
                for (int k = 0; k < 28; k++) {
                    cloth += inside[At(k)] ? 1 : 0;
                    first += before[At(k)] ? 1 : 0;
                }
                check(first < 28 && first >= Seen, $"管が伸びる: 場面では、提案に見えた分だけの管は、布の帯の一部({first} / 28)にしか届かない");
                check(cloth == 28, $"管が伸びる: 色がすき間なく続く帯は、提案の外でも全部入る({cloth} / 28)");
                check(!inside[At(28)] && !inside[At(31)], "管が伸びる: 色の離れた部品は、同じ素材でも入らない");
            });
            // 同じ島の中で、すぐ隣に色相の近い別の素材がある。管の広い幅(彩度の割合)には入るが、色が離れているので、材料に加えず、芯は広がらない。
            Color32 Red(int strip) => strip < 16 ? new Color32((byte)(160 + strip * 7 % 5 * 14), (byte)((160 + strip * 7 % 5 * 14) * 0.22), (byte)((160 + strip * 7 % 5 * 14) * 0.31), 255) : new Color32(206, 82, 42, 255);
            Scene(Red, -1, (map, m, tube, inside) => {
                double Off(int strip) {
                    RegionInfo it = m.Regions[m.Labels[strip * Strip + Strip / 2]];
                    OkLab.RgbToOklab(it.R / 255f, it.G / 255f, it.B / 255f, out float L, out float a, out float b);
                    MaterialMap.TubeResidual(tube, L, a, b, out _, out double tangential);
                    return tangential;
                }
                double core = MaterialMap.HueWidthOf(tube);
                check(inside[m.Labels[20 * Strip]], "管が伸びる: 場面では、隣の近い色は、管の広い幅には入る");
                check(Off(12) <= core && Off(20) > core, $"管が伸びる: 同じ島の、色相の近い別の素材は、材料に加えない(芯の幅 {core:F3}・隣の外れ {Off(20):F3})");
            });
            // 同じ帯の並びを、提案に見えた所のすぐ外で余白が区切る。色の揺れは押した部品の中から学ぶので、離れた部品の、少しずつ離れていく色へは伸びない。
            Scene(strip => strip == Seen ? new Color32(128, 128, 128, 255) : Gold(strip), Seen, (map, m, tube, inside) => {
                int At(int strip) => m.Labels[strip * Strip + Strip / 2];
                check(inside[At(Seen + 1)] && !inside[At(27)], "管が伸びる: 余白で離れた部品は、押した部品の色の幅に入る帯だけが入り、離れていく色へは伸びない");
            });
            Color32 Navy(int strip) => strip == 0 ? new Color32(40, 120, 235, 255) : new Color32((byte)(14 + strip % 5 * 3), (byte)(24 + strip % 5 * 5), (byte)(52 + strip % 5 * 10), 255);
            Scene(Navy, -1, (map, m, tube, inside) => {
                int At(int strip) => m.Labels[strip * Strip + Strip / 2];
                bool all = true;
                for (int k = 0; k < Strips; k++) {
                    all &= inside[At(k)];
                }
                check(inside[At(0)], "管が伸びる: 広い布の色が加わっても、提案に見えた鮮やかな帯は、管からこぼれない");
                check(all, "管が伸びる: 提案に見えた帯と、同じ色の続きの布は、どちらも入る");
            });
        }

        // 塗った色と同じ色の片を足す段。白い布 2 枚(余白で離れている)。左の布には、太い赤い枠の中の白い地・赤い枠の中の淡い青・枠の線が左の辺まで届いて布の本体から切り離された白い帯がある。
        private static unsafe void CheckSameColorLeftovers(Action<bool, string> check) {
            const int W = 256, H = 192, Edge = 8;
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    bool cloth = y >= Edge && y < H - Edge && ((x >= Edge && x < 120) || (x >= 136 && x < W - Edge));
                    bool frame = (x >= 24 && x < 104 && y >= 40 && y < 88) || (x >= Edge && x < 120 && y >= 140 && y < 148);
                    bool white = x >= 32 && x < 60 && y >= 48 && y < 80, blue = x >= 68 && x < 96 && y >= 48 && y < 80;
                    px[y * W + x] = !cloth ? new Color32(12, 12, 12, 255) : blue ? new Color32(190, 205, 250, 255) : frame && !white ? new Color32(200, 30, 40, 255) : new Color32(236, 232, 226, 255);
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int RegionAt(int x, int y) => m.Labels[y * W + x];
                int body = RegionAt(14, 20), inside = RegionAt(46, 64), band = RegionAt(60, 170), tinted = RegionAt(82, 64), line = RegionAt(64, 64), other = RegionAt(190, 90);
                check(m.Background != null && m.Background[RegionAt(2, 2)] && !m.Background[body] && !m.Background[other] && body != inside && body != band && body != other, "同じ色の片: 場面では、余白が背景で、白い所は 4 つの別の領域");
                var sel = new bool[m.RegionCount + 1];
                sel[body] = true;
                var tr = new MaterialTrace(sel.Length);
                map.AddSameColorLeftovers(sel, tr);
                check(sel[inside] && sel[band] && tr.ReasonStage[inside] == (byte)MaterialStage.SameColor && tr.Reason[band] == (byte)MaterialReason.SameColorAdded, "同じ色の片: 柄の線で布から切り離された、同じ色の所を足す");
                check(!sel[tinted] && !sel[line], "同じ色の片: 色の違う所(淡い青・枠の線)は足さない");
                check(!sel[other], "同じ色の片: 余白で離れた別の布は、同じ色でも足さない");
                sel = new bool[m.RegionCount + 1];
                sel[inside] = true;
                map.AddSameColorLeftovers(sel, null);
                check(sel[inside] && !sel[body] && !sel[band], "同じ色の片: 島の中のその色の過半が塗られていなければ、足さない");
            }
        }

        // 赤い枠の中が、白と淡い青の、なだらかに移る縞(白と青の平らな所の幅は whiteWidth)。白い布の本体を塗ったとき、白い縞だけを足すと、縞の両側に切れ目ができる。
        // 足す画素が切れ目の長さに見合うほど縞が太ければ足し、細ければ足さない。
        private static unsafe void CheckSameColorCut(Action<bool, string> check) {
            const int W = 2048, H = 256, Edge = 8, Left = 40, Right = 700, Low = 60, High = 200;
            foreach (int whiteWidth in new[] { 120, 20 }) {
                var px = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        bool cloth = x >= Edge && y >= Edge && x < W - Edge && y < H - Edge, frame = x >= Left && x < Right && y >= Low && y < High;
                        bool inside = x >= Left + 8 && x < Right - 8 && y >= Low + 8 && y < High - 8;
                        int period = 2 * (whiteWidth + 12), at = (x - Left - 8) % period;
                        int t = !inside ? 0 : 8 * Math.Min(Math.Max(at < period / 2 ? at - whiteWidth : period - at, 0), 12);
                        px[y * W + x] = !cloth ? new Color32(12, 12, 12, 255) : frame && !inside ? new Color32(200, 30, 40, 255) : new Color32((byte)(236 - t), (byte)(232 - t / 2), (byte)(226 + t / 4), 255);
                    }
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    int RegionAt(int x, int y) => m.Labels[y * W + x];
                    int first = Left + 8 + 2 * (whiteWidth + 12), body = RegionAt(1400, 128), white = RegionAt(first + whiteWidth / 2, 128), blue = RegionAt(first - 12 - whiteWidth / 2, 128);
                    check(body != white && map.Faces.FaceOfRegion[white] != map.Faces.FaceOfRegion[blue], $"同じ色の片(白い所の幅 {whiteWidth}): 場面では、枠の中の白と青は別の面");
                    var sel = new bool[m.RegionCount + 1];
                    sel[body] = true;
                    map.AddSameColorLeftovers(sel, null);
                    check(sel[white] == (whiteWidth > 60) && !sel[blue], $"同じ色の片(白い所の幅 {whiteWidth}): 新しくできる切れ目に見合う広さがあるときだけ足す");
                }
            }
        }

        // 硬い輪郭で離れた小さな部品がたくさんあり、最後に、部品と同じ色から明るい赤へ移る布がある。布はそろえるとまだらになるので、部分ごとの番号が付く。
        // 面の番号と部分の番号を合わせると、領域の数を超える。それでも、つまみを上げた塗りが、部品も布も最後まで塗り切る。
        private static unsafe void CheckWidenAmongManyParts(Action<bool, string> check) {
            const int W = 256, H = 256, Cell = 16, Cloth = 192;
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    bool rim = y < Cloth ? x % Cell < 4 || y % Cell < 4 : x < 4 || x >= W - 4 || y < Cloth + 4 || y >= H - 4;
                    int v = 220 - 110 * Math.Min(Math.Max(x - 80, 0), 90) / 90;
                    px[y * W + x] = rim ? new Color32(12, 12, 12, 255) : y < Cloth ? new Color32(110, 22, 22, 255) : new Color32((byte)v, (byte)(v / 5), (byte)(v / 5), 255);
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int part = m.Labels[8 * W + 8], end = m.Labels[(Cloth + 30) * W + W - 10];
                RegionInfo info = m.Regions[part];
                OkLab.RgbToOklab(info.R / 255f, info.G / 255f, info.B / 255f, out float L, out float a, out float b);
                // 部品と、布の暗い端だけが選ばれている。
                var dark = new bool[m.RegionCount + 1];
                for (int r = 1; r < dark.Length; r++) {
                    dark[r] = m.Regions[r].R > 60f && m.Regions[r].R < 115f;
                }
                int largest = 0;
                foreach (int u in map.AlignWithinFaces(dark, new bool[dark.Length], Array.Empty<int>(), null)) {
                    largest = Math.Max(largest, u);
                }
                bool all = true;
                foreach (float tolerance in new[] { ZonesJsonDefaults.Tolerance, 0.5f * (1f + ZonesJsonDefaults.Tolerance), 1f }) {
                    var zone = new ColorZone {
                        tolerance = tolerance, sampleColor = new Color32(110, 22, 22, 255), sampleUV = new Vector2(8.5f / W, 8.5f / H), materialTube = new[] { 0.02f, L - 0.1f, L + 0.08f, L, a, b },
                    };
                    bool[] selected = map.SelectedRegions(zone, W, H);
                    all &= selected[part] && (tolerance < 1f || selected[end]);
                }
                check(largest > m.RegionCount && all, $"つまみで広げる: 離れた部品が多く、そろえる単位の番号({largest})が領域の数({m.RegionCount})を超えても塗れる");
            }
        }

        // 色の近い 2 つの平らな面(黒と濃紺)が、ぼけた境でなだらかに接する。黒だけを選んだとき、濃紺の面の真ん中は塗らず、黒の真ん中は全部塗り、間はなめらかに移る。
        private static unsafe void CheckEdgeBetweenFlatFaces(Action<bool, string> check) {
            const int W = 512, H = 128, From = 246, To = 266;
            Color32 dark = new Color32(43, 43, 43, 255), navy = new Color32(23, 31, 52, 255);
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    px[y * W + x] = Color32.Lerp(dark, navy, Mathf.Clamp01((x - From) / (float)(To - From)));
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m);
                int left = m.Labels[W / 4], right = m.Labels[3 * W / 4];
                int[] face = map.Faces.FaceOfRegion;
                check(face[left] != face[right], "近い色の 2 つの面: 場面では、黒と濃紺は別の面");
                var sel = new bool[m.RegionCount + 1];
                for (int r = 1; r < sel.Length; r++) {
                    sel[r] = face[r] == face[left];
                }
                float[] row = FirstRowStrength(px, W, H, m, map, sel);
                float At(int x) => row[x];
                float jump = 0f, rise = 0f;
                for (int x = From - 4; x < To + 4; x++) {
                    jump = Mathf.Max(jump, At(x) - At(x + 1));
                    rise = Mathf.Max(rise, At(x + 1) - At(x));
                }
                check(At(W / 4) == 1f && At(3 * W / 4) < 0.02f, $"近い色の 2 つの面: 選んだ面の真ん中は 1、選んでいない面の真ん中は塗らない(強さ {At(W / 4):F3}・{At(3 * W / 4):F3})");
                check(jump < 0.5f && rise < 0.02f, $"近い色の 2 つの面: 境では、強さが一度に落ちずに移る(最大の段 {jump:F3}・逆向き {rise:F3})");
            }
        }

        // 上は硬い輪郭で離れた平らな暗い赤、下は、同じ暗い赤の細い端から明るい赤へ移る 1 枚の布。真ん中は、両端が平らな紫の階調。
        private static unsafe void CheckFaceClick(Action<bool, string> check) {
            const int W = 384, H = 256, Edge = 4;
            var px = new Color32[W * H];
            byte Mix(int from, int to, int at, int width) => (byte)(from + (to - from) * Math.Min(Math.Max(at, 0), width) / width);
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    int v = Mix(60, 210, x - 34, 40);
                    bool rim = x < Edge || y < Edge || x >= W - Edge || y >= H - Edge;
                    px[y * W + x] = rim || y / 16 == 5 || y / 16 == 10 ? new Color32(12, 12, 12, 255)
                        : y < 80 ? new Color32(60, 10, 10, 255)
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

        // 赤と青の布の間の細い黒い線を、離れて 3 か所に置く(1 か所は 64 画素未満なので、押すと隣の大きな布へ寄せられる)。
        // 線は布どうしの混色ではないので、布を塗っても押した線は塗られない。押した線の素材(3 か所とも)に戻す。布どうしの混色の縁なら、今までどおり布へ寄せる。
        private static unsafe void CheckPressedDetail(Action<bool, string> check) {
            const int W = 96, H = 96;
            Color32 red = new Color32(200, 40, 40, 255), blue = new Color32(40, 60, 200, 255);
            foreach ((bool line, Color32 middle) in new[] { (true, new Color32(12, 12, 12, 255)), (false, new Color32(120, 50, 120, 255)) }) {
                var px = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        bool between = (x == 48 || x == 49) && y % 32 >= 6 && y % 32 < 30;
                        px[y * W + x] = between ? middle : x < 49 ? red : blue;
                    }
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    int RegionAt(int x, int y) => m.Labels[y * W + x];
                    var zone = new ColorZone {
                        tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)px[16 * W + 48], sampleUV = new Vector2(48.5f / W, 16.5f / H), seedUV = new Vector2(-1f, -1f),
                    };
                    var votes = new bool[W * H];
                    for (int i = 0; i < votes.Length; i++) {
                        votes[i] = i % W < 48;
                    }
                    fixed (bool* vp = votes) {
                        map.TuneZone(zone, W, H, vp, W, H);
                    }
                    bool[] selected = map.SelectedRegions(zone, W, H);
                    if (line) {
                        check(m.Regions[RegionAt(48, 16)].Area < MaterialMap.AnchorArea && map.AnchorRegion(RegionAt(48, 16)) != RegionAt(48, 16), "細い線を押す: 場面では、押した線は小さく、隣の布へ寄せられる");
                        check(selected[RegionAt(48, 16)] && selected[RegionAt(48, 48)] && selected[RegionAt(48, 80)], "細い線を押す: 寄せた布を塗っても押した線は塗られないので、線の素材を選ぶ(離れた同じ線も)");
                        check(!selected[RegionAt(10, 16)] && !selected[RegionAt(90, 16)], "細い線を押す: 隣の布は選ばない");
                    } else {
                        check(selected[RegionAt(10, 16)] != selected[RegionAt(90, 16)], "2 つの布の混色の縁を押す: 片方の布を選ぶ(縁は混色の帯が塗る)");
                    }
                }
            }
        }

        // 白い布の、濃さの違う 2 色でできた小さな黒い点(3 か所)。AI 提案は白い布を指している。点の明るい方の色は「白が少しだけ混ざった黒」とも読めるが、
        // 白を塗っても押した点はほとんど塗られないので、点の素材を選ぶ。
        private static unsafe void CheckPressedDot(Action<bool, string> check) {
            const int N = 96;
            var px = new Color32[N * N];
            var votes = new bool[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool dot = x >= 44 && x < 52 && y % 32 >= 12 && y % 32 < 24;
                px[i] = !dot ? new Color32(246, 246, 246, 255) : y % 32 < 18 ? new Color32(58, 58, 58, 255) : new Color32(34, 34, 34, 255);
                votes[i] = !dot;
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, null);
                int pressed = m.Labels[14 * N + 48];
                var zone = new ColorZone {
                    tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)px[14 * N + 48], sampleUV = new Vector2(48.5f / N, 14.5f / N), seedUV = new Vector2(-1f, -1f),
                };
                fixed (bool* vp = votes) {
                    map.TuneZone(zone, N, N, vp, N, N);
                }
                bool[] selected = map.SelectedRegions(zone, N, N);
                check(m.Regions[pressed].Area < MaterialMap.AnchorArea, "黒い点を押す: 場面では、押した所は小さい");
                check(selected[pressed] && selected[m.Labels[46 * N + 48]] && !selected[m.Labels[0]], $"黒い点を押す: 白い布ではなく、押した点と、離れた同じ点を選ぶ(押した点 {selected[pressed]}・白 {selected[m.Labels[0]]})");
            }
        }

        // 横に色 a から色 b へ移る絵(移りは x = From〜To)。まわりは黒い枠。
        private static Color32[] Fade(int w, int h, Color32 a, Color32 b, int from, int to) {
            var px = new Color32[w * h];
            for (int i = 0; i < px.Length; i++) {
                int x = i % w, y = i / w;
                bool rim = x < 4 || y < 4 || x >= w - 4 || y >= h - 4;
                px[i] = rim ? new Color32(12, 12, 12, 255) : Color32.Lerp(a, b, Mathf.Clamp01((x - from) / (float)(to - from)));
            }
            return px;
        }

        // 白に近い色と、なだらかにつながる別の色: 影(どの成分も下がる)なら 1 つの素材、別の色の部品がぼけて接しているだけなら別の素材。
        private static unsafe void CheckShadeOfWhite(Action<bool, string> check) {
            const int W = 192, H = 96;
            foreach ((string name, Color32 a, Color32 b, bool one) in new[] {
                ("白い布と青みがかった影", new Color32(253, 253, 254, 255), new Color32(202, 204, 222, 255), true),
                ("黒い布と赤みがかった影", new Color32(60, 60, 61, 255), new Color32(42, 36, 39, 255), true),
                ("肌と青みがかった白い布", new Color32(251, 231, 227, 255), new Color32(215, 222, 223, 255), false),
                ("白い体と薄紫のぼかし", new Color32(253, 253, 254, 255), new Color32(210, 219, 254, 255), false),
            }) {
                Color32[] px = Fade(W, H, a, b, 80, 112);
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    int[] material = MaterialMap.Build(m, m.Background).MaterialOfRegion;
                    int left = m.Labels[48 * W + 20], right = m.Labels[48 * W + 172];
                    check((material[left] == material[right]) == one, $"白とその影: {name}は{(one ? "1 つの素材" : "別の素材")}(素材 {material[left]}・{material[right]})");
                }
            }
        }

        // 選んだ色からなだらかに続く淡い所を、色の濃さだけ塗るのは、白・灰に近い所へ消えるときだけ。色のある淡い部品がぼけて接しているだけなら、その部品へは広げない。
        private static unsafe void CheckFadeOnlyToWhite(Action<bool, string> check) {
            const int W = 192, H = 96;
            foreach ((string name, Color32 a, Color32 b, bool fades) in new[] {
                ("桃色から白", new Color32(238, 196, 203, 255), new Color32(254, 254, 254, 255), true),
                ("茶色から淡い茶色", new Color32(133, 102, 97, 255), new Color32(160, 138, 121, 255), false),
            }) {
                Color32[] px = Fade(W, H, a, b, 88, 104);
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    int left = m.Labels[48 * W + 20], right = m.Labels[48 * W + 172];
                    var selected = new bool[m.RegionCount + 1];
                    for (int r = 1; r < selected.Length; r++) {
                        selected[r] = map.MaterialOfRegion[r] == map.MaterialOfRegion[left];
                    }
                    check(!selected[right], $"淡い所へ続く色: 場面({name})では、両端は別の素材");
                    MaterialMap.Tint tint = TintRecorded(map, selected);
                    check((tint != null && tint.IsOn(right)) == fades, $"淡い所へ続く色: {name}は{(fades ? "色の濃さだけ塗る" : "別の部品なので広げない")}");
                }
            }
        }

        // 色から白へなだらかに消える絵(両端は平ら)の、色の方を押す。白い端はほぼ元のまま残り、途中の出力は、1 画素で大きく変わる所(元の絵に無い段)を作らずに移る。
        private static void CheckFadeToWhite(Action<bool, string> check) {
            const int W = 320, H = 96, Middle = 160;
            foreach (Color32 color in new[] { new Color32(238, 196, 203, 255), new Color32(210, 221, 255, 255) }) {
                foreach (int width in new[] { 24, 40 }) {
                    Color32[] px = Fade(W, H, color, new Color32(254, 254, 254, 255), Middle - width / 2, Middle + width / 2);
                    var zone = new ColorZone {
                        name = "fade", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)color, targetColor = new Color(0.15f, 0.4f, 0.5f),
                        tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(10.5f / W, 48.5f / H),
                    };
                    zone.EnsureId();
                    PixelProcessor.ProcessPixelsArray(px, W, H, null, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
                    int row = H / 2 * W, start = px[row + 20].r, end = px[row + 300].r, step = 0;
                    for (int x = 10; x < 310; x++) {
                        step = Math.Max(step, Math.Abs(px[row + x + 1].r - px[row + x].r));
                    }
                    // 移りの幅で割った平均の 4 倍まで。
                    int limit = 4 * (end - start) / width;
                    check(end >= 245 && step <= limit, $"白へ消える色: 白い端はほぼ元のまま・途中に段ができない(色 {color.r},{color.g},{color.b}・移りの幅 {width}・端 254→{end}・最大の段 {step}、上限 {limit})");
                }
            }
        }

        // 純白の余白の上に、3 辺を線で縁取った白い布(濃淡つき)と、縁取りの無い白い布(しわだけが描いてあり、地は余白と地続き)を置き、縁取った布を押す。
        // 地続きの布も塗ること(余白を外すと、布の地も一緒に外れる)と、押した所が塗り先の色になること(余白は布の何倍も広いので、統計に数えると、布が暗く塗られる)。
        private static void CheckClothOnMargin(Action<bool, string> check) {
            const int Cloth = 96;
            var target = new Color32(38, 101, 128, 255);
            foreach (int pad in new[] { 16, 160 }) {
                int w = Cloth + 2 * pad, h = 2 * Cloth + 3 * pad;
                var px = new Color32[w * h];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % w - pad, y = i / w - pad, below = y - Cloth - pad;
                    px[i] = new Color32(255, 255, 255, 255);
                    if (x >= 0 && x < Cloth && y >= 0 && y < Cloth) {
                        bool line = x < 2 || x >= Cloth - 2 || y >= Cloth - 2;   // 上の辺は、線なしで余白に接する
                        px[i] = line ? new Color32(30, 30, 30, 255) : Color32.Lerp(new Color32(246, 246, 248, 255), new Color32(196, 198, 214, 255), Mathf.Clamp01((x - 40) / 30f));
                    } else if (x >= 0 && x < Cloth && below >= 0 && below < Cloth) {
                        px[i] = Color32.Lerp(new Color32(206, 208, 220, 255), px[i], Math.Abs(below % 32 - 16) / 10f);
                    }
                }
                int press = (pad + 30) * w + pad + 20;
                var zone = new ColorZone {
                    name = "margin", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)px[press], targetColor = (Color)target,
                    tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2((press % w + 0.5f) / w, (press / w + 0.5f) / h),
                };
                zone.EnsureId();
                PixelProcessor.ProcessPixelsArray(px, w, h, null, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
                Color32 flat = px[(2 * pad + Cloth) * w + pad + 48], fold = px[(2 * pad + Cloth + 16) * w + pad + 48], at = px[press];
                check(flat.r < 200 && fold.r < 200, $"余白と地続きの布: 地もしわも塗る(余白 {pad}・地 {flat.r},{flat.g},{flat.b}・しわ {fold.r},{fold.g},{fold.b})");
                int off = Math.Max(Math.Abs(at.r - target.r), Math.Max(Math.Abs(at.g - target.g), Math.Abs(at.b - target.b)));
                check(off <= 4, $"余白は統計に数えない: 押した所が塗り先の色になる(余白 {pad}・出力 {at.r},{at.g},{at.b}・塗り先 {target.r},{target.g},{target.b})");
            }
        }

        // 青みがかった影から白へ移る布の、影を押す。白い所の色は 1 階調だけ紫に寄っていて、完全な灰色の細い線が 2 本ある。元の絵では見えない 1 階調の差が、出力でも見えないこと。
        private static void CheckGrayStep(Action<bool, string> check) {
            const int W = 240, H = 96;
            Color32[] px = Fade(W, H, new Color32(169, 170, 189, 255), new Color32(245, 244, 245, 255), 50, 90);
            for (int y = 10; y < H - 10; y++) {
                px[y * W + 150] = px[y * W + 190] = new Color32(245, 245, 245, 255);
            }
            var zone = new ColorZone {
                name = "gray", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)px[48 * W + 20], targetColor = new Color(0.15f, 0.4f, 0.5f),
                tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(20.5f / W, 48.5f / H),
            };
            zone.EnsureId();
            PixelProcessor.ProcessPixelsArray(px, W, H, null, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
            Color32 line = px[48 * W + 150], beside = px[48 * W + 140];
            int step = Math.Max(Math.Abs(line.r - beside.r), Math.Max(Math.Abs(line.g - beside.g), Math.Abs(line.b - beside.b)));
            check(beside.r < 200 && step <= 8, $"灰色ちょうどの線: 隣と 1 階調しか違わない画素が、別の明るさにならない(線 {line.r},{line.g},{line.b}・隣 {beside.r},{beside.g},{beside.b})");
        }

        // 白い布から深い影まで続く陰影を、濃い青緑へ塗る。影が布より暗くなる量は元の絵と同じくらいで(強めない)、いちばん深い影の中でも、元で暗い所ほど暗いまま(一面の黒にならない)。
        // 模様保持(陰影の残し具合)のつまみを下げれば、下げた分だけ陰影が弱まる。
        private static void CheckWhiteShade(Action<bool, string> check) {
            const int W = 400, H = 96;
            Color32[] src = Fade(W, H, new Color32(250, 250, 252, 255), new Color32(130, 130, 145, 255), 200, 390);
            var zone = new ColorZone {
                name = "shade", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)src[48 * W + 60], targetColor = new Color(0.15f, 0.4f, 0.5f),
                tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(60.5f / W, 48.5f / H),
            };
            zone.EnsureId();
            Color32[] Paint(float keep) {
                var image = (Color32[])src.Clone();
                zone.valueBlend = keep;
                PixelProcessor.ProcessPixelsArray(image, W, H, null, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
                return image;
            }
            float Light(Color32[] image, int x) {
                Color32 c = image[48 * W + x];
                OkLab.RgbToOklab(c.r, c.g, c.b, out float l, out _, out _);
                return l;
            }
            Color32[] px = Paint(1f), px8 = Paint(0.8f), px6 = Paint(0.6f);
            float strongest = 0f;
            bool painted = true, falls = true;
            for (int x = 230; x < 385; x += 5) {
                painted &= px[48 * W + x].r != src[48 * W + x].r;
                strongest = Mathf.Max(strongest, (Light(px, 60) - Light(px, x)) / (Light(src, 60) - Light(src, x)));
                falls &= Light(px, x + 5) < Light(px, x);
            }
            check(painted && strongest <= 1.1f, $"白い布の影: 濃い色へ塗っても、影の濃さが元より強くならない(元の {strongest:F2} 倍)");
            check(falls, "白い布の影: いちばん深い影の中でも、元で暗い所ほど暗い");
            float Drop(Color32[] image) => Light(image, 60) - Light(image, 300);
            float full = Drop(px), at8 = Drop(px8) / full, at6 = Drop(px6) / full;
            check(at8 < 0.95f && at6 < at8 - 0.1f, $"白い布の影: 模様保持を下げると陰影が弱まる(1 のときを 1 として、0.8 で {at8:F2}・0.6 で {at6:F2})");
            // 自動調整が模様保持を 1・0.9・0.7 にする塗り先のどれでも、自動調整のままなら元の強さ。つまみを 1 へ上げても元より強くならない
            // (塗り先を少し暗くしただけで、陰影の強さが跳ばない)。黒と白へ塗るときの増幅は変えない。
            bool same = true, ends = true;
            foreach (Color t in new[] { new Color(0.8f, 0.1f, 0.15f), new Color(0.15f, 0.4f, 0.5f), new Color(0.1f, 0.17f, 0.36f) }) {
                foreach (float keep in new[] { ZoneAutoTuner.ValueBlendFor(zone.sampleColor, t), 1f }) {
                    same &= Mathf.Abs(PixelProcessor.FormGainFor(zone.sampleColor, t, keep) * keep - 1f) < 1e-4f;
                }
            }
            foreach (float keep in new[] { 1f, 0.9f, 0.7f }) {
                ends &= PixelProcessor.FormGainFor(zone.sampleColor, Color.black, keep) == 1.5f && Mathf.Abs(PixelProcessor.FormGainFor(zone.sampleColor, Color.white, keep) - 1.5f) < 1e-3f;
            }
            check(same, "陰影の増幅: 色のある塗り先では、自動調整のままでもつまみを 1 へ上げても、元の強さ");
            check(ends, "陰影の増幅: 黒と白の塗り先では 1.5 倍のまま");
        }

        // 明度の彩度ゲート: 移る幅がどれだけ狭くても、8 bit の 1 階調ぶんの彩度の違いで動く開き具合は 1/8 まで。広いゲートには何もしない。
        private static void CheckChromaGate(Action<bool, string> check) {
            float worst = 0f;
            foreach (float light in new[] { 0.3f, 0.6f, 0.95f }) {
                OkLab.OklabToRgb(light, 0f, 0f, out float gray, out _, out _);
                OkLab.RgbToOklab(gray, gray - 1f / 255f, gray, out _, out float a, out float b);
                float step = Mathf.Sqrt(a * a + b * b);
                for (float gate = 0.5f * step; gate < 80f * step; gate *= 1.1f) {
                    float open = PixelProcessor.GateOpen(gate, light);
                    for (int n = 0; n < 40; n++) {
                        worst = Mathf.Max(worst, PixelProcessor.GateFraction((n + 1) * step, gate, open) - PixelProcessor.GateFraction(n * step, gate, open));
                    }
                }
                check(PixelProcessor.GateOpen(80f * step, light) == 0f, $"彩度ゲート: 広いゲートは開けない(明度 {light})");
            }
            check(worst <= 0.1251f, $"彩度ゲート: 1 階調で動く開き具合は 1/8 まで(最大 {worst:F3})");
        }

        // 白い余白の上の、余白へなだらかに消える桃色の布と、余白にじかに接する別の淡い部品。桃色を押したとき、余白も、余白を伝った先の淡い部品も、色移りの升にしない。
        private static unsafe void CheckFadeIntoMargin(Action<bool, string> check) {
            const int N = 160;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                px[i] = new Color32(255, 255, 255, 255);
                if (y >= 30 && y < 90 && x >= 20 && x < 120) {
                    // 布は、4 辺とも余白へなだらかに消える
                    px[i] = Color32.Lerp(px[i], new Color32(238, 180, 190, 255), Math.Min(Math.Min(x - 20, 119 - x), Math.Min(y - 30, 89 - y)) / 20f);
                } else if (y >= 110 && y < 140 && x >= 40 && x < 100) {
                    px[i] = new Color32(251, 244, 246, 255);
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int cloth = m.Labels[60 * N + 30], other = m.Labels[125 * N + 70], margin = m.Labels[5 * N + 5];
                bool[] Picked() {
                    var picked = new bool[m.RegionCount + 1];
                    for (int r = 1; r < picked.Length; r++) {
                        picked[r] = map.MaterialOfRegion[r] == map.MaterialOfRegion[cloth];
                    }
                    return picked;
                }
                MaterialMap.Tint through = MaterialMap.Build(m).TintRegions(Picked()), pressed = map.TintRegions(Picked()), kept = map.TintRegions(Picked(), null, null, null, m.Background);
                check(m.Background != null && m.Background[margin] && through != null && through.IsOn(margin) && through.IsOn(other), "余白へ消える色: 場面では、余白の無い絵とみなすと、余白と、その先の淡い部品まで升になる");
                foreach (MaterialMap.Tint tint in new[] { kept, pressed }) {
                    check(tint == null || (!tint.IsOn(margin) && !tint.IsOn(other)), $"余白へ消える色: 余白も、余白を伝った先の部品も、升にしない(余白とひと続きの布を{(tint == kept ? "押していない" : "押した")}とき)");
                }
            }
        }

        // 選んだ部品と、はっきりした輪郭で接する淡い面。輪郭のごく一部だけが、JPEG のにじみのようになだらかでも、そこから面全体を薄く染めない。
        // 「小さな斑点」= 輪郭に接する、周りと少し色の違う斑点の所だけがなだらか。「片側」= 淡い面のうち、少し暗い側の輪郭だけがなだらかで、輪郭のはっきりした明るい側へ続く。
        private static unsafe void CheckFadeAcrossOutline(Action<bool, string> check) {
            const int W = 192, H = 96, Edge = 96;
            Color32 ear = new Color32(253, 217, 219, 255), pale = new Color32(254, 250, 249, 255), stain = new Color32(234, 226, 224, 255);
            foreach (string scene in new[] { "小さな斑点", "片側" }) {
                var px = new Color32[W * H];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % W, y = i / W;
                    // 淡い面の中で、少し暗い所の割合。なだらかに変わる
                    float dark = scene == "片側" ? Mathf.Clamp01((y - 50) / 12f) : Mathf.Clamp01((14 - Math.Max(x - Edge, 2 * Math.Abs(y - 45))) / 5f);
                    Color32 side = Color32.Lerp(pale, stain, dark);
                    px[i] = x < 4 || y < 4 || x >= W - 4 || y >= H - 4 ? new Color32(12, 12, 12, 255)
                        : x == Edge - 1 && dark >= 1f ? Color32.Lerp(ear, side, 0.5f) : x < Edge ? ear : side;
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    int left = m.Labels[20 * W + 20], right = m.Labels[20 * W + 172];
                    var selected = new bool[m.RegionCount + 1];
                    for (int r = 1; r < selected.Length; r++) {
                        selected[r] = map.MaterialOfRegion[r] == map.MaterialOfRegion[left];
                    }
                    MaterialMap.Tint tint = TintRecorded(map, selected);
                    int entry = m.Labels[(scene == "片側" ? 80 : 45) * W + Edge + 4];
                    check(!selected[right] && !selected[entry] && entry != right, $"輪郭を越えない色移り: 場面({scene})では、にじんだ所と淡い面は、選んでいない別の領域");
                    check(tint == null || !tint.IsOn(right), $"輪郭を越えない色移り: {scene}の輪郭だけがにじんでいても、輪郭のはっきりした淡い面は染めない");
                }
            }
        }

        // 連続領域(シードからひとつながりの所だけ): 布と同じ色の余白を伝って離れた布へ渡らない。透明な所へ延ばした色も伝わない。
        private static unsafe void CheckConnectedOnly(Action<bool, string> check) {
            const int N = 128;
            foreach (bool dilated in new[] { false, true }) {
                var px = new Color32[N * N];
                Color32 cloth = dilated ? new Color32(190, 60, 60, 255) : new Color32(240, 240, 240, 255);
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    bool part = y >= 30 && y < 98 && ((x >= 16 && x < 50) || (x >= 78 && x < 112));
                    // 透明な所には、上は緑・真ん中は布と同じ赤・下は青を延ばしてある(過半の色は無い)。
                    px[i] = part ? cloth : !dilated ? new Color32(255, 255, 255, 255)
                        : y < 42 ? new Color32(60, 150, 70, 0) : y < 86 ? new Color32(190, 60, 60, 0) : new Color32(60, 70, 170, 0);
                }
                RegionMap m;
                fixed (Color32* p = px) {
                    m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                }
                using (m) {
                    var map = MaterialMap.Build(m, m.Background);
                    int left = m.Labels[64 * N + 30], right = m.Labels[64 * N + 95];
                    var zone = new ColorZone {
                        tolerance = ZonesJsonDefaults.Tolerance, sampleColor = (Color)(new Color32(cloth.r, cloth.g, cloth.b, 255)), sampleUV = new Vector2(30.5f / N, 64.5f / N), seedUV = new Vector2(-1f, -1f),
                    };
                    bool[] all = map.SelectedRegions(zone, N, N);
                    zone.useFloodFill = true;
                    zone.seedUV = zone.sampleUV;
                    bool[] connected = map.SelectedRegions(zone, N, N);
                    string where = dilated ? "透明な所へ延ばした色" : "布と同じ色の余白";
                    check(left != right && all[left] && all[right], $"連続領域: 場面({where})では、2 つの布は別の領域で、ふつうに押せば両方を選ぶ");
                    check(connected[left] && !connected[right], $"連続領域: {where}を伝って、離れた布へ渡らない");
                }
            }
        }

        // 線で囲まれた白い布を押す(同じ色の余白も塗られる)。余白に接する暗い部品を「含める」で足しても、先に塗れていた余白と布の色は変わらない
        // (余白だけの成分は、足した画素の明るさを基準にしない)。
        private static void CheckIncludeBesideMargin(Action<bool, string> check) {
            const int N = 128;
            var source = new Color32[N * N];
            var include = new bool[N * N];
            for (int i = 0; i < source.Length; i++) {
                int x = i % N, y = i / N;
                bool cloth = x >= 20 && x < 60 && y >= 20 && y < 100, line = cloth && (x < 22 || x >= 58 || y < 22 || y >= 98);
                include[i] = x >= 80 && x < 110 && y >= 40 && y < 80;
                source[i] = line ? new Color32(20, 20, 20, 255) : cloth ? new Color32(238, 238, 240, 255) : include[i] ? new Color32(120, 122, 128, 255) : new Color32(255, 255, 255, 255);
            }
            var zone = new ColorZone {
                name = "include", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)source[60 * N + 40], targetColor = new Color(0.15f, 0.4f, 0.5f),
                tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(40.5f / N, 60.5f / N),
            };
            zone.EnsureId();
            Color32[] Paint(bool[] added) {
                var px = (Color32[])source.Clone();
                MaskSnapshot masks = added == null ? null : MaskSnapshot.FromBuffers(N, N, null, null, new Dictionary<string, bool[]> { { zone.id, added } });
                try {
                    PixelProcessor.ProcessPixelsArray(px, N, N, masks, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
                } finally {
                    masks?.Release();
                }
                return px;
            }
            Color32[] plain = Paint(null), with = Paint(include);
            Color32 margin0 = plain[5 * N + 5], margin1 = with[5 * N + 5], cloth0 = plain[60 * N + 40], cloth1 = with[60 * N + 40], added1 = with[60 * N + 95];
            check(margin0.r < 200 && added1.r < 110, $"含める: 場面では、布と同じ色の余白が塗られ、足した部品も塗られる(余白 {margin0.r}・足した所 {added1.r})");
            check(margin0.r == margin1.r && margin0.g == margin1.g && margin0.b == margin1.b && cloth0.r == cloth1.r && cloth0.g == cloth1.g && cloth0.b == cloth1.b,
                $"含める: 余白に接する部品を足しても、先に塗れていた色は変わらない(余白 {margin0.r},{margin0.g},{margin0.b} → {margin1.r},{margin1.g},{margin1.b})");
        }

        // 色の違う 2 つの部品の境が、斜めに数画素でぼけている絵の、左を押す。境の画素は、左の色が混ざっている割合だけ塗り先へ動く(塗る・塗らないに分かれると、元の色の細い縁が残る)。
        // 2 つ目の組は、境の途中の色が左の色の影の色に似ている(髪と茶色)。3 つ目は、左がほぼ無彩(白い布と青)。
        private static void CheckBlurredEdge(Action<bool, string> check) {
            const int W = 200, H = 120;
            const double Unseen = 5.0;      // ぼけた境の途中で、並べても見分けられない差(階調)
            foreach ((Color32 left, Color32 right, int width, double limit) in new[] {
                (new Color32(200, 60, 80, 255), new Color32(40, 40, 44, 255), 6, Unseen), (new Color32(200, 60, 80, 255), new Color32(40, 40, 44, 255), 10, Unseen),
                (new Color32(249, 211, 180, 255), new Color32(107, 57, 49, 255), 4, 18.0), (new Color32(249, 211, 180, 255), new Color32(107, 57, 49, 255), 12, 19.0),
                (new Color32(235, 235, 238, 255), new Color32(70, 90, 150, 255), 6, 8.0), (new Color32(235, 235, 238, 255), new Color32(70, 90, 150, 255), 10, 8.0),
            }) {
                var px = new Color32[W * H];
                var share = new float[W * H];
                for (int i = 0; i < px.Length; i++) {
                    float t = Mathf.Clamp01((i % W + 0.13f * (i / W) - 105f) / width);
                    share[i] = 1f - t * t * (3f - 2f * t);
                    px[i] = Color32.Lerp(right, left, share[i]);
                }
                var before = (Color32[])px.Clone();
                var zone = new ColorZone {
                    name = "edge", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)left, targetColor = new Color(0.15f, 0.4f, 0.5f),
                    tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(20.5f / W, 60.5f / H),
                };
                zone.EnsureId();
                PixelProcessor.ProcessPixelsArray(px, W, H, null, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
                Color32 painted = px[60 * W + 20];
                double sum = 0.0;
                int count = 0;
                for (int i = 0; i < px.Length; i++) {
                    if (share[i] > 0.02f && share[i] < 0.98f) {
                        double r = px[i].r - (before[i].r + share[i] * (painted.r - left.r)), g = px[i].g - (before[i].g + share[i] * (painted.g - left.g)), b = px[i].b - (before[i].b + share[i] * (painted.b - left.b));
                        sum += Math.Max(Math.Abs(r), Math.Max(Math.Abs(g), Math.Abs(b)));
                        count++;
                    }
                }
                check(count > 300 && sum / count <= limit, $"ぼけた境: 境の画素は、混ざっている割合だけ動く(左 {left.r},{left.g},{left.b}・幅 {width}・ずれの平均 {sum / count:F1} 階調、上限 {limit})");
            }
        }

        // 新しい選択で、ゾーン 1 つを塗った出力。
        private static Color32[] PaintByMaterial(Color32[] source, int w, int h, ColorZone zone, bool[] excluded = null, bool[] included = null, bool[] cloth = null) {
            zone.EnsureId();
            zone.selectionMethod = SelectionMethod.Material;
            var px = (Color32[])source.Clone();
            MaskSnapshot masks = excluded == null && included == null && cloth == null ? null
                : MaskSnapshot.FromBuffers(w, h, excluded, null, included == null ? null : new Dictionary<string, bool[]> { { zone.id, included } }, cloth);
            try {
                PixelProcessor.ProcessPixelsArray(px, w, h, masks, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default);
                // どの場面でも、追跡に記録しながら塗って、出力が同じことと、記録せずに選択を変えた段が無いことを見る。
                var traced = (Color32[])source.Clone();
                var capture = new ExplainCapture();
                PixelProcessor.ProcessPixelsArray(traced, w, h, masks, new List<ColorZone> { zone }, new SettingsCfg().ToRecolorSettings(), default, capture);
                int unrecorded = capture.Zones.Sum(z => z.Material?.Unrecorded ?? 0);
                if (unrecorded > 0 || !MemoryMarshal.AsBytes(traced.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(px.AsSpan()))) {
                    throw new InvalidOperationException($"追跡: 記録せずに選択を変えた領域が {unrecorded}・出力は{(unrecorded > 0 ? "見ていない" : "記録すると変わる")}");
                }
            } finally {
                masks?.Release();
            }
            return px;
        }

        private static ColorZone PressAt(Color32[] px, int w, int h, int x, int y) => new ColorZone {
            name = "press", enabled = true, mode = SelectionMode.ColorPick, selectionMethod = SelectionMethod.Material, sampleColor = (Color)new Color32(px[y * w + x].r, px[y * w + x].g, px[y * w + x].b, 255), targetColor = new Color(0.15f, 0.4f, 0.5f),
            tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2((x + 0.5f) / w, (y + 0.5f) / h),
        };

        // 広い純白の余白の上に、生成りの布・もっと淡い生成りの布・灰色の部品を離して置く。どちらの布を押しても両方を塗り、余白と灰色は塗らない。
        // 余白の画素を素材の分布に数えると、淡い布が余白の仲間になって、押す所で範囲が変わる。余白を押したときは、余白と地続きの布かもしれないので、淡い布も塗る。
        private static void CheckPaleClothOnMargin(Action<bool, string> check) {
            const int N = 600;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool wide = x >= 50 && x < 550;
                px[i] = wide && y >= 30 && y < 280 ? new Color32(247, 238, 226, 255) : wide && y >= 320 && y < 440 ? new Color32(252, 249, 244, 255)
                    : x >= 60 && x < 160 && y >= 480 && y < 540 ? new Color32(147, 147, 147, 255) : new Color32(255, 255, 255, 255);
            }
            bool Moved(Color32[] painted, int x, int y) => painted[y * N + x].r != px[y * N + x].r;
            foreach ((string name, int x, int y) in new[] { ("生成り", 300, 100), ("淡い生成り", 300, 380) }) {
                Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, x, y));
                check(Moved(painted, 300, 100) && Moved(painted, 300, 380), $"余白のそばの淡い布: {name}を押すと、2 枚とも塗る(生成り {Moved(painted, 300, 100)}・淡い生成り {Moved(painted, 300, 380)})");
                check(!Moved(painted, 5, 5) && !Moved(painted, 100, 510), $"余白のそばの淡い布: {name}を押しても、余白と灰色の部品は塗らない(余白 {Moved(painted, 5, 5)}・灰色 {Moved(painted, 100, 510)})");
            }
            Color32[] ground = PaintByMaterial(px, N, N, PressAt(px, N, N, 5, 5));
            check(Moved(ground, 5, 5) && Moved(ground, 300, 380), "余白のそばの淡い布: 余白を押すと、余白と、余白とほとんど同じ色の布を塗る");
        }

        // 毛先だけ色の付いた黒い髪: 房(12 画素幅)ごとに、色の付き始めの高さが違う、輪郭の無い広い階調。毛先を押したとき、元でなだらかな所に、塗った色との段を作らない。
        private static void CheckBroadBlend(Action<bool, string> check) {
            const int W = 240, H = 520;
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W, start = 60 + 37 * (x / 12) % 61;
                bool rim = x < 6 || y < 6 || x >= W - 6 || y >= H - 6;
                px[i] = rim ? new Color32(255, 255, 255, 255) : Color32.Lerp(new Color32(34, 66, 80, 255), new Color32(44, 45, 48, 255), Mathf.Clamp01((y - start) / 120f));
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 100, 30));
            int Step(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
            int worst = 0;
            for (int y = 8; y < H - 9; y++) {
                for (int x = 8; x < W - 9; x++) {
                    int i = y * W + x;
                    worst = Math.Max(worst, Step(painted[i], painted[i + W]) - Step(px[i], px[i + W]));
                }
            }
            check(painted[30 * W + 100].r != px[30 * W + 100].r && worst <= 16, $"輪郭の無い階調: 途中に段を作らない(元より増えた段 {worst} 階調)");
        }

        // 生成りの布に、ほとんど見えない明るい織り目がある。濃い色へ塗っても、織り目の明るさの差を、元の 2 倍より強めない。
        private static void CheckWeaveOfPaleCloth(Action<bool, string> check) {
            const int N = 160;
            Color32 ground = new Color32(247, 238, 226, 255), thread = new Color32(252, 248, 241, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool cloth = x >= 20 && x < N - 20 && y >= 20 && y < N - 20;
                px[i] = !cloth ? new Color32(60, 60, 64, 255) : x % 4 == 0 && y % 4 < 2 ? thread : ground;
            }
            double Light(Color32 c) {
                OkLab.RgbToOklab(c.r, c.g, c.b, out float L, out _, out _);
                return L;
            }
            foreach (Color target in new[] { new Color(0.15f, 0.4f, 0.5f), new Color(0.78f, 0.16f, 0.16f) }) {
                ColorZone zone = PressAt(px, N, N, 82, 82);
                zone.targetColor = target;
                Color32[] painted = PaintByMaterial(px, N, N, zone);
                double before = Light(thread) - Light(ground), after = Light(painted[80 * N + 80]) - Light(painted[82 * N + 82]);
                check(painted[82 * N + 82].r != ground.r && after <= 2.0 * before, $"生成りの織り目: 塗っても、明るさの差が元の 2 倍より強くならない({after / before:F2} 倍)");
            }
        }

        // 3 辺ははっきりした輪郭で、右だけ、水色から白い余白へ 1 階調ずつ消える布。色のある方を押す。勾配の終わりは余白と 1 つの領域になるが、途中で塗りを切らない。
        // 余白の純白は変えない。
        private static void CheckUnseenFadeIntoWhite(Action<bool, string> check) {
            const int N = 256, Pad = 32, Ramp = 150;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool cloth = x >= Pad && x < N - Pad && y >= Pad && y < N - Pad;
                px[i] = cloth ? Color32.Lerp(new Color32(172, 217, 254, 255), new Color32(255, 255, 255, 255), Mathf.Clamp01((x - Pad) / (float)Ramp)) : new Color32(255, 255, 255, 255);
            }
            ColorZone zone = PressAt(px, N, N, Pad + 8, N / 2);
            zone.targetColor = new Color(0.24f, 0.63f, 0.35f);
            Color32[] painted = PaintByMaterial(px, N, N, zone);
            int row = N / 2 * N, worst = 0;
            for (int x = Pad + 2; x < N - 2; x++) {
                Color32 a = painted[row + x], b = painted[row + x + 1];
                worst = Math.Max(worst, Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b))));
            }
            Color32 margin = painted[5 * N + 5];
            check(painted[row + Pad + 8].b != px[row + Pad + 8].b && worst <= 24, $"見えない差で白へ消える布: 途中で塗りが切れない(隣との最大の段 {worst} 階調)");
            check(margin.r == 255 && margin.g == 255 && margin.b == 255, $"見えない差で白へ消える布: 純白の余白は変えない({margin.r},{margin.g},{margin.b})");
        }

        // 白い余白の上に、下の端が 1 階調ずつ余白へ消える水色のリボンと、淡い青の陰が余白から 1 階調ずつ続く白い服を、離して置く。リボンを黄色へ塗ったとき、白へ消える途中に水色が残らず、
        // 余白を伝った先の服の陰(リボンの白い端とちょうど同じ色の、ごく淡い平らな所も)は変わらない(リボンの端も服の陰も、余白とひと続きの面に入る)。右端の暗い縞は、地を余白と見分けるための、輪郭のはっきりした部品。
        private static unsafe void CheckFadeBesideWhiteCloth(Action<bool, string> check) {
            const int W = 360, H = 320;
            Color32 white = new Color32(255, 255, 255, 255), blue = new Color32(197, 227, 255, 255), shade = new Color32(232, 242, 252, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                int faint = Math.Min(Math.Min(x - 270, 319 - x), Math.Min(y - 200, 259 - y));      // 服のごく淡い陰(余白と 3 階調だけ違う、平らな所)
                bool ribbon = x >= 40 && x < 100 && y >= 30 && y < 300;
                float deep = Mathf.Clamp01(1f - Mathf.Sqrt((x - 220f) * (x - 220f) + (y - 160f) * (y - 160f)) / 90f);
                px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : ribbon ? Color32.Lerp(blue, white, Mathf.Clamp01((y - 90) / 180f))
                    : faint >= 4 ? new Color32(252, 253, 255, 255) : faint >= 2 ? new Color32(253, 253, 255, 255) : faint >= 0 ? new Color32(254, 254, 255, 255) : Color32.Lerp(white, shade, deep);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                int shadow = m.Labels[230 * W + 295];
                check(m.Background != null && m.Background[m.Labels[2 * W + 2]] && !m.Background[shadow] && m.BackgroundFace[shadow], "余白へ消えるリボン: 場面では、白い地は余白で、服のごく淡い陰は、余白とひと続きの面の中");
            }
            ColorZone zone = PressAt(px, W, H, 70, 60);
            zone.targetColor = new Color(254f / 255f, 226f / 255f, 140f / 255f);
            Color32[] painted = PaintByMaterial(px, W, H, zone);
            int left = 0, moved = 0;
            for (int y = 32; y < 298; y++) {
                Color32 was = px[y * W + 70], now = painted[y * W + 70];
                left = was.b - was.r >= 6 ? Math.Max(left, now.b - now.r) : left;
            }
            for (int y = 60; y < 260; y++) {
                for (int x = 125; x < 320; x++) {
                    Color32 was = px[y * W + x], now = painted[y * W + x];
                    moved = Math.Max(moved, Math.Max(Math.Abs(was.r - now.r), Math.Max(Math.Abs(was.g - now.g), Math.Abs(was.b - now.b))));
                }
            }
            check(painted[60 * W + 70].b < 160 && left <= 2, $"余白へ消えるリボン: 白へ消える途中に元の水色が残らない(残った青み {left} 階調)");
            check(moved <= 2, $"余白へ消えるリボン: 余白を伝った先の、白い服の淡い陰は変えない(変わった {moved} 階調)");
            zone = PressAt(px, W, H, 70, 60);
            zone.targetColor = new Color(0.16f, 0.16f, 0.17f);
            painted = PaintByMaterial(px, W, H, zone);
            int step = 0;
            for (int y = 32; y < 297; y++) {
                Color32 one = painted[y * W + 70], two = painted[(y + 1) * W + 70];
                step = Math.Max(step, Math.Max(Math.Abs(one.r - two.r), Math.Max(Math.Abs(one.g - two.g), Math.Abs(one.b - two.b))));
            }
            check(painted[60 * W + 70].b < 80 && step <= 24, $"余白へ消えるリボン: 黒く塗っても、白へ消える端が切り立たない(隣との最大の段 {step} 階調)");
        }

        // 余白とほとんど同じ白(しわだけが 1 階調ずつ濃くなる)の布と、もっと広いクリーム色の布。しわの端の、余白より 3 階調だけ暗い画素を押したら、白い布の地も塗り(しわだけが帯になって残らない)、
        // クリーム色の布は塗らない。
        private static unsafe void CheckPressFoldOnMargin(Action<bool, string> check) {
            const int W = 360, H = 320;
            Color32 white = new Color32(255, 255, 255, 255), fold = new Color32(232, 226, 218, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                float deep = x >= 40 && x < 310 ? Mathf.Clamp01(1f - Math.Abs(y - 50) / 38f) : 0f;
                px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255)
                    : x >= 20 && x < 310 && y >= 110 && y < 310 ? new Color32(247, 238, 223, 255) : Color32.Lerp(white, fold, deep);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                check(m.Background != null && m.Background[m.Labels[2 * W + 2]], "余白と同じ白の布のしわの端を押す: 場面では、白い地は余白");
            }
            int press = 0;
            while (px[press * W + 180].r != 252) {
                press++;
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 180, press));
            Color32 ground = painted[100 * W + 180], dark = painted[50 * W + 180], cream = painted[260 * W + 180];
            check(ground.r < 200 && dark.r < 200, $"余白と同じ白の布のしわの端を押す: 地もしわも塗る(地 {ground.r},{ground.g},{ground.b}・しわ {dark.r},{dark.g},{dark.b})");
            check(cream.r == 247 && cream.b == 223, $"余白と同じ白の布のしわの端を押す: 離れたクリーム色の布は塗らない({cream.r},{cream.g},{cream.b})");
        }

        // 白い余白の上に、縁だけが 1 階調ずつ白へにじんだクリーム色の布(左の辺だけ。ほかの辺ははっきりした輪郭)。にじんだ所のどの画素を押しても、すぐ隣が布なら布を塗り、余白は塗らない。
        private static void CheckPressMeltedEdge(Action<bool, string> check) {
            const int N = 160;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                byte melted = (byte)(255 - Mathf.Clamp(x - 45, 0, 4));
                px[i] = y < 40 || y >= 120 || x >= 130 ? new Color32(255, 255, 255, 255) : x < 50 ? new Color32(melted, melted, melted, 255) : new Color32(236, 220, 200, 255);
            }
            foreach (int x in new[] { 48, 49 }) {
                Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, x, 80));
                check(painted[80 * N + 90].r != 236 && painted[10 * N + 10].r == 255, $"余白へにじんだ縁: {px[80 * N + x].r} の画素を押すと、余白でなく布を塗る(布 {painted[80 * N + 90].r}・余白 {painted[10 * N + 10].r})");
            }
        }

        // 下の端が 1 階調ずつ白い余白へ消える水色のリボンの、横の辺に黒い輪郭線がある。輪郭線のすぐ隣の、リボンの濃い所(余白と見分けられないほど淡くはない所)のどこを押しても、
        // リボンを塗り、輪郭線は塗らない。輪郭線の隣の 1 列は、線が少しにじんで暗い(芯の無い細い領域)。
        private static void CheckPressBesideOutline(Action<bool, string> check) {
            const int W = 240, H = 320;
            Color32 white = new Color32(255, 255, 255, 255), blue = new Color32(172, 217, 254, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                bool rows = y >= 30 && y < 300;
                px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : rows && x >= 36 && x < 40 ? new Color32(20, 20, 24, 255)
                    : rows && x >= 40 && x < 120 ? Color32.Lerp(x == 40 ? new Color32(164, 207, 242, 255) : blue, white, Mathf.Clamp01((y - 60) / 220f)) : white;
            }
            int missed = 0;
            for (int y = 40; y < 160; y += 6) {
                Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 40 + y / 6 % 2, y));
                missed += painted[y * W + 80].r == px[y * W + 80].r || painted[y * W + 37].r != 20 ? 1 : 0;
            }
            check(missed == 0, $"余白へ消えるリボン: 輪郭線のすぐ隣を押しても、輪郭線でなくリボンを塗る(違った所 {missed})");
        }

        // 白い余白の上に、生成りの広い布と、同じ淡い生成り(1 階調の織り目つき)の布 2 枚を離して置く。淡い布の 1 枚は輪郭がはっきりしていて、もう 1 枚は縁が 1 階調ずつ余白へにじむ。
        // 生成りの布を押して黒く塗ったとき、淡い布は 2 枚とも同じように塗る(縁のにじみ方だけで、同じ色の布の扱いを変えない)。にじむ方も、織り目がまだらにならず、にじんだ縁は切り立たない。
        // にじみの幅と布の大きさを 2 倍にしても同じ。輪郭のはっきりした方がにじむ方より狭いときも、はっきりした方は塗る(にじむ方の広さに負けて外れない)。
        private static unsafe void CheckSameClothMelted(Action<bool, string> check) {
            foreach ((int scale, int right, string scene) in new[] { (1, 320, "1 倍"), (2, 320, "2 倍"), (1, 200, "にじむ方が広い") }) {
                int n = 600 * scale;
                Color32 white = new Color32(255, 255, 255, 255);
                var px = new Color32[n * n];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % n / scale, y = i / n / scale, weave = (i % n / 2 + i / n / 2) % 2;
                    float inner = Math.Min(Math.Min(i % n - 340 * scale, 560 * scale - 1 - i % n), Math.Min(i / n - 320 * scale, 460 * scale - 1 - i / n)) / (11f * scale);
                    var pale = new Color32((byte)(252 - weave), (byte)(249 - weave), (byte)(244 - weave), 255);
                    px[i] = x >= 575 && x < 595 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : x >= 50 && x < 550 && y >= 30 && y < 280 ? new Color32(247, 238, 226, 255)
                        : x >= 30 && x < right && y >= 320 && y < 460 ? pale : Color32.Lerp(white, inner >= 1f ? pale : new Color32(252, 249, 244, 255), inner);
                }
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, n, n, RegionMapSettings.Default);
                    int inside = m.Labels[(390 * n + 450) * scale];
                    check(m.Background != null && m.Background[m.Labels[2 * n + 2]] && !m.Background[inside] && m.BackgroundFace[inside] && m.Regions[inside].Area > 20000 * scale * scale, $"同じ色の布の縁のにじみ({scene}): 場面では、白い地は余白で、縁のにじむ布は、余白でなく、余白とひと続きの面の中");
                }
                ColorZone zone = PressAt(px, n, n, 300 * scale, 100 * scale);
                zone.targetColor = new Color(0.16f, 0.16f, 0.17f);
                Color32[] painted = PaintByMaterial(px, n, n, zone);
                (int dark, int light) Tones(int x, int y) {
                    int dark = 255, light = 0;
                    for (int k = 0; k < 16; k++) {
                        int g = painted[(y * scale + k / 4) * n + x * scale + k % 4 * 2].g;
                        dark = Math.Min(dark, g);
                        light = Math.Max(light, g);
                    }
                    return (dark, light);
                }
                var sharp = Tones(160, 390);
                var melted = Tones(450, 390);
                check(sharp.light < 120, $"同じ色の布の縁のにじみ({scene}): 縁がはっきりした布を塗る({sharp.dark}〜{sharp.light})");
                if (right < 320) {
                    continue;
                }
                check(Math.Abs(sharp.dark - melted.dark) <= 4 && Math.Abs(sharp.light - melted.light) <= 4, $"同じ色の布の縁のにじみ({scene}): 縁がはっきりした布 {sharp.dark}〜{sharp.light} と、縁が余白へにじむ布 {melted.dark}〜{melted.light} を同じように塗る");
                int step = 0;
                for (int x = 330 * scale; x < 360 * scale; x++) {
                    step = Math.Max(step, Math.Abs(painted[390 * scale * n + x].g - painted[390 * scale * n + x + 1].g));
                }
                check(step <= 100, $"同じ色の布の縁のにじみ({scene}): にじんだ縁が切り立たない(隣との最大の段 {step} 階調)");
            }
        }

        // 余白との境の薄め方。白い余白の上に、周りの全部が 1 階調ずつ余白へ消える淡い青の丸と、同じ青の広い布を置く。
        // 青を黒く塗ったとき、丸のいちばん濃い所も、布と同じくらい濃く塗る(島全体を薄くしない)。
        // 余白を押して黒く塗ったとき、丸の青い所へ続く境が切り立たない。
        private static unsafe void CheckMarginFades(Action<bool, string> check) {
            const int W = 460, H = 460;
            Color32 white = new Color32(255, 255, 255, 255), blue = new Color32(235, 246, 255, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                float spot = Mathf.Clamp01((80f - Mathf.Sqrt((x - 110f) * (x - 110f) + (y - 110f) * (y - 110f))) / 20f);
                px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : x >= 230 && x < 400 && y >= 40 && y < 200 ? blue
                    : Color32.Lerp(white, blue, spot);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                check(m.Background != null && m.Background[m.Labels[2 * W + 2]] && !m.Background[m.Labels[110 * W + 110]], "余白との境の薄め方: 場面では、白い地は余白で、丸は余白でない");
            }
            Color32[] Black(int x, int y) {
                ColorZone zone = PressAt(px, W, H, x, y);
                zone.targetColor = new Color(0.16f, 0.16f, 0.17f);
                return PaintByMaterial(px, W, H, zone);
            }
            Color32[] painted = Black(315, 120);
            check(painted[120 * W + 315].b < 80 && painted[110 * W + 110].b < 100, $"余白へ消える丸: いちばん濃い所は、同じ色の布と同じくらい濃く塗る(布 {painted[120 * W + 315].b}・丸 {painted[110 * W + 110].b})");
            painted = Black(10, 225);
            int step = 0;
            for (int x = 20; x < 108; x++) {
                Color32 one = painted[110 * W + x], two = painted[110 * W + x + 1];
                step = Math.Max(step, Math.Max(Math.Abs(one.r - two.r), Math.Max(Math.Abs(one.g - two.g), Math.Abs(one.b - two.b))));
            }
            check(painted[225 * W + 10].b < 80 && step <= 40, $"余白を押す: 余白へ消える丸との境が切り立たない(隣との最大の段 {step} 階調)");
        }

        // 色が横と縦の 2 方向に 1 階調ずつ変わる面(広い面が無く、どの色も 2 色を結ぶ線に乗らない)。塗り終えた所に、元に無い段(領域の形の階段)を作らない。
        private static void CheckTwoWayRamp(Action<bool, string> check) {
            const int N = 256;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                px[i] = new Color32((byte)(i % N), (byte)(i / N), 0, 255);
            }
            foreach ((int x, int y) in new[] { (42, 164), (204, 51), (128, 128) }) {
                ColorZone zone = PressAt(px, N, N, x, y);
                zone.targetColor = new Color(0.52f, 0.5f, 1f);
                Color32[] painted = PaintByMaterial(px, N, N, zone);
                int worst = 0, changed = 0;
                for (int i = 0; i < px.Length; i++) {
                    changed += painted[i].b != px[i].b ? 1 : 0;
                    worst = Math.Max(worst, Math.Max(i % N < N - 1 ? StepBetween(painted[i], painted[i + 1]) : 0, i < px.Length - N ? StepBetween(painted[i], painted[i + N]) : 0));
                }
                check(changed > px.Length / 20 && worst <= 24, $"2 方向のグラデーション({x},{y}): 塗り終えた所に段ができない(隣との最大の段 {worst} 階調・塗った {100f * changed / px.Length:F0}%)");
            }
        }

        private static int StepBetween(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));

        // 色の近い 2 つの部品(紺の靴底と、焦げ茶の革)が、2 画素のぼけだけで隣り合う。色の差は小さくても階調の途中ではないので、押した部品だけを塗り、隣の部品を薄く染めない。
        private static void CheckCloseColoredParts(Action<bool, string> check) {
            const int N = 192, Edge = 96;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                px[i] = Color32.Lerp(new Color32(26, 23, 38, 255), new Color32(48, 30, 33, 255), Mathf.Clamp01((i % N - Edge + 1) / 3f));
            }
            ColorZone zone = PressAt(px, N, N, 30, N / 2);
            zone.targetColor = new Color(0.15f, 0.4f, 0.5f);
            Color32[] painted = PaintByMaterial(px, N, N, zone);
            int far = N / 2 * N + 150, own = N / 2 * N + 30, near = N / 2 * N + Edge + 6;
            check(StepBetween(painted[own], px[own]) > 20, $"色の近い別の部品: 押した部品は塗る({painted[own].r},{painted[own].g},{painted[own].b})");
            check(StepBetween(painted[far], px[far]) <= 1 && StepBetween(painted[near], px[near]) <= 1, $"色の近い別の部品: 隣の部品は薄く染めない(中ほど {painted[far].r},{painted[far].g},{painted[far].b}・境のそば {painted[near].r},{painted[near].g},{painted[near].b})");
        }

        // 明るい髪の中の、2 画素幅の影の線が、茶色の部品に突き当たる。影の線の色は髪と茶色の混ざりに見えるが、線の先端だけ塗り方が変わらない(ぼけた境ではない)。
        private static void CheckLineEnd(Action<bool, string> check) {
            const int W = 160, H = 120, End = 80;
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                px[i] = y >= End ? new Color32(120, 70, 30, 255) : x % 20 >= 9 && x % 20 < 11 && y > 20 ? new Color32(175, 130, 90, 255) : new Color32(230, 190, 150, 255);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 5, 40));
            Color32 middle = painted[45 * W + 69], near = painted[(End - 5) * W + 69];
            check(painted[40 * W + 5].r < 150 && middle.r == near.r && middle.g == near.g && middle.b == near.b,
                $"線の先端: 別の部品に突き当たる所でも、線の塗り方は途中と同じ(途中 {middle.r},{middle.g},{middle.b}・先端の近く {near.r},{near.g},{near.b})");
        }

        // クリーム色の布と茶色の縞。縞の脇の 7 画素(圧縮の升の中など)だけ、布の色が 1 画素ごとに揺れている。揺れで茶色へ少し寄った画素も、縞とのぼけた境ではないので
        // (間の画素で色が布の色へ戻る)、縞から離れた所の同じ揺れと同じに塗る。
        private static void CheckNoiseBesideStripe(Action<bool, string> check) {
            const int W = 240, H = 160;
            Color32 cream = new Color32(236, 232, 226, 255), brown = new Color32(90, 60, 50, 255);
            var random = new System.Random(5);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W % 60;
                bool shaky = (x >= 43 && x < 50) || (x >= 20 && x < 27);
                px[i] = x >= 50 ? brown : Color32.Lerp(cream, brown, shaky ? 0.02f + 0.35f * (float)random.NextDouble() : 0f);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 72, 80));
            double beside = 0.0, away = 0.0;
            for (int i = 0; i < px.Length; i++) {
                int x = i % W % 60, moved = px[i].r - painted[i].r;
                beside += x >= 43 && x < 47 ? moved : 0;
                away += x >= 20 && x < 24 ? moved : 0;
            }
            check(away > 0.0 && beside >= 0.99 * away, $"縞の脇の布の揺れ: 縞から離れた同じ揺れと同じに塗る(動きの比 {beside / away:F3})");
        }

        // 赤い布の編み目の影。影は布と同じ色の比のまま暗く、縁がなだらかに布へ続く。AI の提案が影を見ていなくても(管の明度の範囲より暗い)、布と一緒に塗る。
        // 離れた所の、同じ暗さの別の部品は塗らない。
        private static unsafe void CheckKnitShade(Action<bool, string> check) {
            const int N = 320;
            Color32 cloth = new Color32(200, 60, 50, 255), gray = new Color32(150, 150, 150, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, toPit = Math.Max(Math.Abs(x % 32 - 16), Math.Abs(y % 32 - 16));
                float shade = x < 200 ? Mathf.Clamp01((toPit - 3) / 12f) * 0.55f + 0.45f : 0.45f;     // 影の底は布の 0.45 倍の明るさ。12 画素かけて布へ続く
                bool part = x < 200 || (x >= 240 && x < 300 && y >= 100 && y < 160);
                px[i] = part ? new Color32((byte)(cloth.r * shade + 0.5f), (byte)(cloth.g * shade + 0.5f), (byte)(cloth.b * shade + 0.5f), 255) : gray;
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                var map = MaterialMap.Build(m, m.Background);
                OkLab.RgbToOklab(cloth.r / 255f, cloth.g / 255f, cloth.b / 255f, out float L, out float a, out float b);
                ColorZone zone = PressAt(px, N, N, 1, 1);
                zone.materialTube = new[] { 0.02f, L - (float)MaterialMap.TubeLightMargin, L + (float)MaterialMap.TubeLightMargin, L, a, b };
                bool[] selected = map.SelectedRegions(zone, N, N);
                int pit = m.Labels[(5 * 32 + 16) * N + 3 * 32 + 16], other = m.Labels[130 * N + 270];
                OkLab.RgbToOklab(m.Regions[pit].R / 255f, m.Regions[pit].G / 255f, m.Regions[pit].B / 255f, out float pitL, out _, out _);
                check(pitL < zone.materialTube[1] && selected[pit], $"編み目の影: 提案が見た明度より暗くても、なだらかに続く同じ色の比の影は塗る(影の明度 {pitL:F2}・管の下端 {zone.materialTube[1]:F2})");
                check(!selected[other], "編み目の影: 離れた所の、同じ暗さの別の部品は塗らない");
            }
        }

        // 濃い灰色の布と白い布が、ぼけた境で接する。灰色は白い布の影とも言える明るさで、ほかの所に中間の灰色もあるので、1 つの素材に入る。
        // 提案が見た明度よりずっと明るい白い布は、なだらかにつながっていても塗らない(暗い側の影とは扱いが違う)。
        private static unsafe void CheckWhiteBesideNavy(Action<bool, string> check) {
            const int N = 320, Split = 200;
            Color32 navy = new Color32(110, 113, 126, 255), white = new Color32(238, 242, 246, 255), band = new Color32(180, 40, 40, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                px[i] = y >= Split && y < Split + 6 ? band : Color32.Lerp(navy, white, y < Split ? (x - 140) / 30f : x / (N - 1f));
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                var map = MaterialMap.Build(m, m.Background);
                OkLab.RgbToOklab(navy.r / 255f, navy.g / 255f, navy.b / 255f, out float L, out float a, out float b);
                ColorZone zone = PressAt(px, N, N, 60, 100);
                zone.materialTube = new[] { 0.02f, L - (float)MaterialMap.TubeLightMargin, L + (float)MaterialMap.TubeLightMargin, L, a, b };
                int cloth = m.Labels[100 * N + 60], other = m.Labels[100 * N + 260];
                bool[] selected = map.SelectedRegions(zone, N, N);
                check(map.MaterialOfRegion[cloth] == map.MaterialOfRegion[other] && map.Faces.FaceOfRegion[cloth] != map.Faces.FaceOfRegion[other], "灰色と白い布: 場面では、同じ素材の別の面");
                check(selected[cloth] && !selected[other], "灰色と白い布: 灰色を押しても、ぼけた境でつながる白い布は塗らない");
            }
        }

        // 紺の布と白いシャツが、ぼけた境で接する。紺はどの色成分も白より大きく下がっているが、白い布の影にしては暗すぎるので、AI の提案が無くても、紺を押して白は塗らない。
        private static unsafe void CheckNavyIsNotShade(Action<bool, string> check) {
            const int N = 320;
            Color32 navy = new Color32(73, 77, 105, 255), white = new Color32(253, 253, 254, 255), shade = new Color32(176, 178, 192, 255);
            foreach (bool dark in new[] { true, false }) {
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    px[i] = Color32.Lerp(dark ? navy : shade, white, (i % N - 140) / 24f);
                }
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                    var map = MaterialMap.Build(m, m.Background);
                    bool[] selected = map.SelectedRegions(PressAt(px, N, N, 60, 100), N, N);
                    int left = m.Labels[100 * N + 60], right = m.Labels[100 * N + 260];
                    check(selected[left] && selected[right] != dark, dark ? "紺と白いシャツ: 紺を押しても、白いシャツは塗らない" : "紺と白いシャツ: 白い布の影の明るさなら、影を押して白も塗る");
                }
            }
        }

        // 平らに塗った同じ色の部品の扱いをそろえる段。白い地に、同じ灰色の部品が 3 つ(広い 1 つ・狭い 2 つ)。狭い 1 つは黒い太い線で囲まれ、中に陰のような濃い灰色がある。
        private static unsafe void CheckFlatColorsAgree(Action<bool, string> check) {
            const int W = 400, H = 200;
            Color32 gray = new Color32(154, 154, 154, 255), other = new Color32(120, 60, 60, 255), inner = new Color32(90, 90, 96, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                bool wide = x >= 20 && x < 160 && y >= 20 && y < 180, small = x >= 200 && x < 260 && y >= 20 && y < 90, third = x >= 200 && x < 260 && y >= 110 && y < 180;
                bool cloth = x >= 290 && x < 380 && y >= 20 && y < 180, pit = x >= 320 && x < 350 && y >= 80 && y < 120, alone = x >= 60 && x < 120 && y >= 60 && y < 140;
                px[i] = pit || alone ? inner : wide || small || third ? gray : cloth ? other : new Color32(255, 255, 255, 255);
                if (small) {
                    px[i].b += 1;    // 見えない差
                }
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int At(int x, int y) => m.Labels[y * W + x];
                int wide = At(30, 100), small = At(230, 50), third = At(230, 150), cloth = At(300, 30), pit = At(335, 100), alone = At(90, 100);
                check(new HashSet<int> { wide, small, third, cloth, pit, alone }.Count == 6, "同じ色をそろえる: 場面では、部品は別々の領域");
                bool[] Agree(int[] on, int clicked = 0, int glint = 0, int[] unit = null) {
                    var sel = new bool[m.RegionCount + 1];
                    foreach (int r in on) {
                        sel[r] = true;
                    }
                    var glints = new bool[sel.Length];
                    glints[glint] = glint > 0;
                    map.AgreeOnFlatColors(sel, glints, new[] { clicked }, unit ?? map.Faces.FaceOfRegion, null);
                    return sel;
                }
                bool[] few = Agree(new[] { small }), most = Agree(new[] { wide, third }), press = Agree(new[] { small }, small);
                check(!few[small] && !few[wide] && !few[third], "同じ色をそろえる: 狭い 1 つだけが塗られていたら、塗らない側にそろえる");
                check(most[small] && most[wide] && most[third] && !most[cloth], "同じ色をそろえる: 広い方が塗られていたら、残りも塗る(違う色は変えない)");
                check(press[small] && press[wide] && press[third], "同じ色をそろえる: 押した色は、狭くても、同じ色を全部塗る");
                // 押した所(濃い灰色)が、狭い灰色の部品と 1 つの単位の中にある。単位の地は灰色なので、色だけで見ると、広い灰色に合わせて外れてしまう。
                int[] joined = (int[])map.Faces.FaceOfRegion.Clone();
                joined[pit] = joined[small];
                bool[] within = Agree(new[] { small, pit }, pit, 0, joined);
                check(within[pit] && within[small], "同じ色をそろえる: 押した所のある部品は、同じ色の広い部品が塗られていなくても外さない");
                var elsewhere = new bool[map.Count + 1];
                elsewhere[map.MaterialOfRegion[cloth]] = true;
                var ofOther = new bool[m.RegionCount + 1];
                ofOther[wide] = ofOther[cloth] = true;
                map.AgreeOnFlatColors(ofOther, new bool[ofOther.Length], new[] { cloth }, map.Faces.FaceOfRegion, null, elsewhere);
                check(ofOther[wide] && !ofOther[small] && !ofOther[third], "同じ色をそろえる: 押した素材でない色は、広い方が塗られていても足さない");
                bool[] shade = Agree(new[] { cloth, pit });
                check(shade[pit] && !shade[alone], "同じ色をそろえる: 塗った布に囲まれた陰は、よそに同じ色の塗らない部品があっても外さない");
                bool[] glinted = Agree(new[] { small }, 0, small);
                check(glinted[small] && !glinted[wide], "同じ色をそろえる: ツヤとして足した所は、数えず、動かさない");
            }
        }

        // 余白と同じ白の布。余白は塗らないと決めてあるだけなので、広くても、同じ色の布を外す理由にしない。
        private static unsafe void CheckMarginDoesNotVote(Action<bool, string> check) {
            const int W = 400, H = 240;
            Color32 white = new Color32(252, 252, 252, 255), line = new Color32(60, 60, 60, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                bool Frame(int left, int right) => x >= left && x < right && y >= 60 && y < 180 && (x < left + 4 || x >= right - 4 || y < 64 || y >= 176);
                px[i] = Frame(40, 160) || Frame(220, 300) ? line : white;
            }
            RegionMap m;
            fixed (Color32* p = px) {
                m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
            }
            using (m) {
                var map = MaterialMap.Build(m, m.Background);
                int margin = m.Labels[10 * W + 10], cloth = m.Labels[120 * W + 100], small = m.Labels[120 * W + 260];
                check(m.Background != null && m.Background[margin] && !m.Background[cloth] && !m.Background[small] && cloth != small, "余白は数えない: 場面では、線で囲まれた 2 枚の布は余白でない別々の領域");
                var sel = new bool[m.RegionCount + 1];
                sel[cloth] = true;
                map.AgreeOnFlatColors(sel, new bool[sel.Length], new[] { 0 }, map.Faces.FaceOfRegion, null);
                check(sel[cloth] && sel[small] && !sel[margin], "余白は数えない: 余白と同じ白の布を、余白の広さで外さない(同じ白の狭い布は足し、余白は塗らない)");
            }
        }

        // 黒い余白の上に、縁が数画素ぼけた暗い布と、縁取りのある黒い部品。布を押したら布だけを塗り、余白と、離れた黒い部品は塗らない(余白は布の影ではない)。
        private static unsafe void CheckDarkClothOnBlackMargin(Action<bool, string> check) {
            const int N = 420;
            foreach (Color32 cloth in new[] { new Color32(60, 60, 70, 255), new Color32(30, 30, 36, 255), new Color32(45, 40, 40, 255) }) {
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    float inner = Math.Min(Math.Min(x - 60, 249 - x), Math.Min(y - 60, 299 - y)) + 0.5f;
                    bool box = x >= 300 && x < 390 && y >= 80 && y < 200, frame = box && (x < 304 || x >= 386 || y < 84 || y >= 196);
                    px[i] = x >= 396 && x < 416 && y % 8 < 4 && y >= 8 ? new Color32(200, 90, 40, 255) : frame ? new Color32(150, 60, 60, 255) : box ? new Color32(0, 0, 0, 255)
                        : Color32.Lerp(new Color32(0, 0, 0, 255), cloth, 1f / (1f + Mathf.Exp(-1.7f * inner / 3.5f)));
                }
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                    check(m.Background != null && m.Background[m.Labels[2 * N + 2]], $"黒い余白へぼけた暗い布({cloth.r}): 場面では、黒い地は余白");
                }
                Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 155, 180));
                check(painted[180 * N + 155].b != cloth.b && painted[10 * N + 10].b == 0 && painted[140 * N + 345].b == 0, $"黒い余白へぼけた暗い布({cloth.r}): 布だけを塗る(余白 {painted[10 * N + 10].b}・離れた黒い部品 {painted[140 * N + 345].b})");
            }
        }

        // 余白と同じ紺の布に、はっきりした縁の、同じ色の明るい面(面の向きの違い)が載っている。明るい面を押したら、紺の所も同じ布として塗る(余白を影とみなさないのは、ぼけてつながる影の判定だけ)。
        private static void CheckLightOnMarginColoredCloth(Action<bool, string> check) {
            const int N = 360;
            Color32 navy = new Color32(40, 50, 100, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                px[i] = x >= N - 28 && x < N - 6 && y % 8 < 4 && y >= 8 ? new Color32(200, 90, 40, 255) : x >= 80 && x < 240 && y >= 100 && y < 260 ? new Color32(70, 88, 175, 255) : navy;
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 160, 180));
            check(painted[180 * N + 160].b != 175 && painted[40 * N + 160].b != 100, $"余白と同じ紺の布の明るい面を押す: 紺の所も塗る(明るい面 {painted[180 * N + 160].b}・紺 {painted[40 * N + 160].b})");
        }

        // 白い余白と同じ白の布の、1 階調ずつ濃くなった先の、広くて平らな陰に、黒い輪郭線がある。輪郭線のすぐ隣の陰を押したら、輪郭線でなく、陰と、余白と同じ白の布を塗る。
        private static void CheckPressDeepShadeBesideOutline(Action<bool, string> check) {
            const int N = 400;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                byte tone = (byte)(255 - Mathf.Clamp(Math.Min(Math.Min(x - 40, 340 - x), Math.Min(y - 40, 360 - y)) / 2, 0, 22));
                px[i] = x >= N - 28 && x < N - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : x >= 200 && x < 204 && y >= 120 && y < 280 ? new Color32(20, 20, 24, 255) : new Color32(tone, tone, tone, 255);
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 205, 200));
            check(painted[200 * N + 150].b != 233 && painted[200 * N + 201].b == 24, $"白い布の濃い陰の、輪郭線のすぐ隣を押す: 陰を塗り、輪郭線は塗らない(陰 {painted[200 * N + 150].b}・輪郭線 {painted[200 * N + 201].b})");
        }

        // 白い余白の上に、淡い青の布と、ほとんど白の小さな布、余白から 1 階調ずつ続く白い服の、それと同じ色の淡い陰。青を押して、小さな布も一緒に塗れたとき、服の陰は塗らない(白い服に、まだらな色が付かない)。
        private static unsafe void CheckFaintShadeOfPaintedColor(Action<bool, string> check) {
            const int W = 420, H = 320;
            Color32 white = new Color32(255, 255, 255, 255), pale = new Color32(251, 253, 255, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W, shade = Math.Min(Math.Min(x - 300, 353 - x), Math.Min(y - 60, 113 - y));
                px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : x >= 30 && x < 250 && y >= 30 && y < 200 ? new Color32(238, 247, 255, 255)
                    : x >= 30 && x < 90 && y >= 230 && y < 290 ? pale : shade >= 0 ? new Color32((byte)(255 - Math.Min(4, shade / 2 + 1)), (byte)(255 - Math.Min(2, shade / 2 + 1)), 255, 255) : white;
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                int shadow = m.Labels[86 * W + 326];
                check(m.Background != null && m.Background[m.Labels[2 * W + 2]] && !m.Background[shadow] && m.BackgroundFace[shadow], "塗った布と同じ色の、白い服の淡い陰: 場面では、陰は、余白でなく、余白とひと続きの面の中");
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 140, 110));
            check(painted[260 * W + 60].g != 253, $"塗った布と同じ色の、白い服の淡い陰: 場面では、同じ色の小さな布は塗られる({painted[260 * W + 60].g})");
            check(painted[86 * W + 326].r == 251, $"塗った布と同じ色の、白い服の淡い陰: 陰は塗らない({painted[86 * W + 326].r})");
        }

        // 白い余白から水色へ、水色から青緑へと、1 階調ずつ続く帯。水色を押して黒く塗ったとき、余白から離れた青緑との境も、切り立たない(上下を反転しても)。
        private static void CheckSeamAboveFade(Action<bool, string> check) {
            const int W = 300, H = 560;
            Color32 white = new Color32(255, 255, 255, 255), sky = new Color32(197, 227, 255, 255), teal = new Color32(172, 227, 235, 255);
            foreach (bool flip in new[] { false, true }) {
                var px = new Color32[W * H];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % W, y = flip ? H - 1 - i / W : i / W;
                    px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : x < 40 || x >= 240 || y < 30 || y >= 530 ? white
                        : y < 88 ? Color32.Lerp(white, sky, (y - 30) / 58f) : Color32.Lerp(sky, teal, Mathf.Clamp01((y - 288) / 25f));
                }
                int Row(int y) => flip ? H - 1 - y : y;
                ColorZone zone = PressAt(px, W, H, 140, Row(190));
                zone.targetColor = new Color(0.16f, 0.16f, 0.17f);
                Color32[] painted = PaintByMaterial(px, W, H, zone);
                int step = 0;
                for (int y = 240; y < 360; y++) {
                    Color32 one = painted[Row(y) * W + 140], two = painted[Row(y + 1) * W + 140];
                    step = Math.Max(step, Math.Max(Math.Abs(one.r - two.r), Math.Max(Math.Abs(one.g - two.g), Math.Abs(one.b - two.b))));
                }
                check(painted[Row(190) * W + 140].b < 80 && step <= 24, $"余白へ消える帯の先の、別の色との境が切り立たない({(flip ? "上下反転" : "そのまま")}・隣との最大の段 {step} 階調)");
            }
        }

        // 白い余白の上に、余白と同じ白の服(しわだけが 1 階調ずつ濃くなる)と、縁が数画素ぼけたクリーム色の布。クリーム色を押してつまみを上げると、余白の白の素材も足されるが、服のしわだけを選ばない
        // (服の地は余白と見分けられず、白のまま残る)。離れた所に、しわと同じ灰色の、輪郭のはっきりした部品があっても同じ。
        private static unsafe void CheckKnobSkipsFolds(Action<bool, string> check) {
            const int W = 640, H = 360;
            Color32 white = new Color32(255, 255, 255, 255), cream = new Color32(247, 238, 226, 255), fold = new Color32(238, 238, 238, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                float deep = x >= 40 && x < 310 ? Mathf.Clamp01(1f - Math.Abs(y - 50) / 30f) : 0f, inner = Math.Min(Math.Min(x - 30, 309 - x), Math.Min(y - 120, 339 - y)) / 5f;
                px[i] = x >= W - 28 && x < W - 6 && y % 8 < 4 && y >= 8 ? new Color32(60, 60, 60, 255) : x >= 340 && x < 600 && y >= 140 && y < 280 ? new Color32(245, 245, 245, 255)
                    : inner > 0f ? Color32.Lerp(white, cream, inner) : Color32.Lerp(white, fold, deep);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                var map = MaterialMap.Build(m, m.Background);
                int home = m.Labels[230 * W + 170], dark = m.Labels[50 * W + 170], ground = m.Labels[2 * W + 2], gray = m.Labels[210 * W + 470];
                ColorZone zone = PressAt(px, W, H, 170, 230);
                MaterialMap.Unwidened held = null;
                zone.tolerance = Mathf.Min(1f, ZonesJsonDefaults.Tolerance * 5f);
                bool[] selected = map.SelectedRegions(zone, W, H, ref held);
                check(m.Background != null && m.Background[ground] && !m.Background[dark] && m.BackgroundFace[dark] && held.Extra != null && held.Extra[map.MaterialOfRegion[dark]], "つまみと白い服のしわ: 場面では、しわは余白とひと続きの面の中で、つまみで余白の素材が足される");
                check(selected[home] && selected[gray] && !selected[dark] && !selected[ground], "つまみと白い服のしわ: 服の地を残して、しわだけを選ばない");
            }
        }

        // つまみ(許容範囲)を上げたとき: クリーム色の布は、なだらかにつながる純白の所まで塗る(AI が使えないときの道)。わずかに上げただけでは入らない。
        // 肌と青みがかった白い布のように、どれかの色成分が下がらない組は、最大まで上げても入らない。
        private static unsafe void CheckKnobReachesWhite(Action<bool, string> check) {
            const int N = 240;
            foreach ((Color32 cloth, Color32 white, bool reaches, string scene) in new[] {
                (new Color32(238, 224, 208, 255), new Color32(253, 252, 251, 255), true, "クリーム色と純白"),
                (new Color32(250, 226, 218, 255), new Color32(236, 242, 246, 255), false, "肌と青みがかった白"),
            }) {
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    px[i] = Color32.Lerp(cloth, white, (i % N - 105) / 30f);
                }
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                    var map = MaterialMap.Build(m, m.Background);
                    int home = m.Labels[120 * N + 40], other = m.Labels[120 * N + 200];
                    bool At(float times) {
                        ColorZone zone = PressAt(px, N, N, 40, 120);
                        zone.tolerance = Mathf.Min(1f, ZonesJsonDefaults.Tolerance * times);
                        bool[] selected = map.SelectedRegions(zone, N, N);
                        check(selected[home], $"つまみと白: 押した布は選ばれている({scene}・{times} 倍)");
                        return selected[other];
                    }
                    check(map.MaterialOfRegion[home] != map.MaterialOfRegion[other], $"つまみと白: 場面では、別の素材({scene})");
                    check(!At(1f) && !At(1.1f), $"つまみと白: 既定と、わずかに上げただけでは入らない({scene})");
                    check(At(2.5f) == reaches && At(5f) == reaches, $"つまみと白: 大きく上げると、白へ続く布は入り、別の色の布は入らない({scene})");
                    // つまみで素材が足される所をまたいで動かしても、広げる前までの選び方の使い回しが、最初から求めたのと同じ(足す素材が変わったコマだけ作り直す)。
                    ColorZone moved = PressAt(px, N, N, 40, 120);
                    MaterialMap.Unwidened held = null;
                    bool same = true;
                    int remade = 0;
                    foreach (float times in new[] { 1f, 1.05f, 2.5f, 5f, 2.4f, 1.1f, 1f, 4f }) {
                        moved.tolerance = Mathf.Min(1f, ZonesJsonDefaults.Tolerance * times);
                        MaterialMap.Unwidened before = held;
                        same &= map.SelectedRegions(moved, N, N, ref held).AsSpan().SequenceEqual(map.SelectedRegions(moved, N, N));
                        remade += before != null && before != held ? 1 : 0;
                    }
                    check(same && remade == (reaches ? 3 : 0), $"つまみと白: 広げる前までの選び方を使い回しても同じ({scene}・作り直し {remade})");
                }
            }
        }

        // 弱い強さの画素を、ぼけた縁の途中(混ざりの割合のまま塗る)と、細かい線や質感の間で割合を読み違えた点(全部塗る)に分ける。
        private static unsafe void CheckEdgeShare(Action<bool, string> check) {
            const int W = 40, H = 40, Row = 20;
            var px = new Color32[W * H];
            var strength = new float[W * H];
            bool At(Func<int, int, float> of, int x) {
                for (int i = 0; i < px.Length; i++) {
                    px[i] = new Color32(200, 200, 200, 255);
                    strength[i] = of(i % W, i / W);
                }
                fixed (Color32* p = px)
                fixed (float* s = strength) {
                    return PixelProcessor.IsEdgeShare(s, W, H, x, Row, 2);
                }
            }
            check(At((x, y) => Mathf.Clamp01((26 - x) / 6f), 21), "縁の割合: 強さが下がり続けて、広い塗らない所に着く画素は縁");
            check(!At((x, y) => x == 21 && y == Row ? 0.6f : 1f, 21), "縁の割合: まわりが全部塗られた 1 点は縁ではない");
            check(!At((x, y) => x == 21 && y == Row ? 0.6f : x == 22 && y == Row ? 0f : 1f, 21), "縁の割合: 塗らない所が点のように小さければ縁ではない");
            check(!At((x, y) => x == 21 ? 0.4f : x == 22 ? 0.9f : x > 22 ? 0f : 1f, 21), "縁の割合: 途中で強さが戻る所は縁ではない");
            check(!At((x, y) => x < 21 ? 1f : x < 21 + 10 ? 0.6f : 0f, 21), "縁の割合: 塗らない所が遠すぎれば縁ではない");
            // 無彩の固め: 固めた後も 1 に届かない重みで、固める画素と縁の画素が並ぶ列。左右・縦横を入れ替えても同じ結果(見ていく順番に依らない)。
            float[] column = { 0f, 0f, 0f, 0f, 0f, 0f, 0.1f, 0.3f, 0.2f, 0.5f, 1f };
            // along(x, y) = 列の番号、at(k) = 列の k 番目を読む画素。
            float[] Solidify(Func<int, int, int> along, Func<int, int> at) {
                for (int i = 0; i < px.Length; i++) {
                    px[i] = new Color32(200, 200, 200, 255);
                    strength[i] = column[Math.Min(column.Length - 1, Math.Max(0, along(i % W, i / W) - 8))];
                }
                var box = new SelectionCache.PostBox { Has = true, MinX = 0, MinY = 0, MaxX = W - 1, MaxY = H - 1 };
                fixed (Color32* p = px)
                fixed (float* s = strength) {
                    PixelProcessor.SolidifyAchromaInterior(s, W, H, 0.2f, in box, default, default, true);
                }
                var line = new float[W];
                for (int k = 0; k < W; k++) {
                    line[k] = strength[at(k)];
                }
                return line;
            }
            float[] right = Solidify((x, y) => x, k => Row * W + k), left = Solidify((x, y) => W - 1 - x, k => Row * W + W - 1 - k), down = Solidify((x, y) => y, k => k * W + Row);
            check(right.AsSpan().SequenceEqual(left) && right.AsSpan().SequenceEqual(down), "無彩の固め: 向きを変えても同じ画素を同じだけ固める");
        }

        // 白い地の上の、左から右へ明るくなる青みがかった灰色の帯(色みが薄く、色度では混ざりの割合を測れない)。上下の縁の 1 画素は、帯の色が 0.75 混ざる。
        // 縁の画素は、暗い所でも明るい所でも、すぐ内側の色が動いた分の 0.75 だけ動く(素材の色を絵全体で 1 つにすると、明るい所の縁がほとんど塗られない)。
        private static void CheckGrayEdge(Action<bool, string> check) {
            const int W = 300, H = 120, Top = 30, Bottom = 90;
            const float Share = 0.75f;
            Color32 white = new Color32(254, 254, 254, 255), dark = new Color32(73, 76, 92, 255), light = new Color32(150, 154, 180, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                Color32 cloth = Color32.Lerp(dark, light, (x - 20) / 260f);
                bool inside = x >= 20 && x < 280 && y >= Top && y <= Bottom;
                px[i] = !inside ? white : y == Top || y == Bottom ? Color32.Lerp(white, cloth, Share) : cloth;
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 60, 60));
            double worst = 0.0;
            int at = 0;
            for (int x = 30; x < 270; x += 6) {
                int edge = Top * W + x, inner = (Top + 3) * W + x;
                double miss = Math.Max(Math.Abs(painted[edge].r - px[edge].r - Share * (painted[inner].r - px[inner].r)), Math.Max(
                    Math.Abs(painted[edge].g - px[edge].g - Share * (painted[inner].g - px[inner].g)), Math.Abs(painted[edge].b - px[edge].b - Share * (painted[inner].b - px[inner].b))));
                if (miss > worst) {
                    worst = miss;
                    at = x;
                }
            }
            check(painted[60 * W + 60].r < 60 && painted[60 * W + 250].r != px[60 * W + 250].r && worst <= 8.0,
                $"灰色の帯の縁: 暗い所も明るい所も、すぐ内側と同じ割合で塗る(ずれの最大 {worst:F1} 階調・x = {at}、上限 8)");
        }

        // 重なりの影や面の向きのように、布の中に境のはっきりした暗い所がある。色の比が布と同じで、明るさが半分以上なら、どちらを押しても両方を塗る。
        // 色の比の違う所・半分より暗い所(濃い色の別の布)・灰色の中の暗い灰色(色の比では見分けられない)は、別の素材のまま。
        private static unsafe void CheckShadeOfCloth(Action<bool, string> check) {
            const int N = 240;
            foreach ((Color32 cloth, Color32 dark, bool joins, string scene) in new[] {
                (new Color32(188, 168, 214, 255), new Color32(98, 87, 111, 255), true, "薄紫の布の、色の比の同じ暗い所"), (new Color32(228, 204, 53, 255), new Color32(145, 129, 32, 255), true, "黄色の布の、色の比の同じ暗い所"),
                (new Color32(188, 168, 214, 255), new Color32(98, 80, 84, 255), false, "色の比の違う暗い所"), (new Color32(188, 168, 214, 255), new Color32(40, 34, 48, 255), false, "色の比は同じだが、ずっと暗い所"),
                (new Color32(180, 180, 180, 255), new Color32(100, 100, 100, 255), false, "灰色の布の中の、暗い灰色"),
            }) {
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    px[i] = x < 10 || x >= 230 || y < 10 || y >= 230 ? new Color32(250, 250, 250, 255) : x >= 80 && x < 180 && y >= 90 && y < 130 ? dark : cloth;
                }
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                    var map = MaterialMap.Build(m, m.Background);
                    int home = m.Labels[30 * N + 40], shade = m.Labels[110 * N + 130];
                    bool[] fromCloth = map.SelectedRegions(PressAt(px, N, N, 40, 30), N, N), fromShade = map.SelectedRegions(PressAt(px, N, N, 130, 110), N, N);
                    check(home != shade && fromCloth[home] && fromCloth[shade] == joins && fromShade[shade] && fromShade[home] == joins, $"布の中の暗い所: どちらを押しても、{(joins ? "両方を塗る" : "押した方だけを塗る")}({scene})");
                }
            }
        }

        // くすんだ灰青の板(左)と、色相が同じで鮮やかな明るい青の布(右)が、硬い境で接していて、境の途中に数画素だけ、ぼけた所がある。AI の提案が板だけを見たとき、
        // 布は板の続きではないので塗らない。境の全部がなだらかなら、続きとして塗る。
        private static unsafe void CheckVividNeighbor(Action<bool, string> check) {
            const int W = 200, H = 100, Edge = 100;
            Color32 dull = new Color32(58, 101, 131, 255), vivid = new Color32(20, 140, 225, 255);
            foreach ((int soft, bool joins) in new[] { (6, false), (H, true) }) {
                var px = new Color32[W * H];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % W, y = i / W;
                    px[i] = y >= 47 - soft / 2 && y < 53 + soft / 2 ? Color32.Lerp(dull, vivid, (x - Edge + 10) / 20f) : x < Edge ? dull : vivid;
                }
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                    var map = MaterialMap.Build(m);
                    OkLab.RgbToOklab(dull.r / 255f, dull.g / 255f, dull.b / 255f, out float L, out float a, out float b);
                    OkLab.RgbToOklab(vivid.r / 255f, vivid.g / 255f, vivid.b / 255f, out float top, out _, out _);
                    ColorZone zone = PressAt(px, W, H, 20, 50);
                    zone.extraSamples = new List<Color> { (Color)vivid };
                    zone.materialTube = new[] { (float)MaterialMap.TubeWidthFloor, L - 0.3f, top + 0.03f, L, a, b };
                    bool[] sel = map.SelectedRegions(zone, W, H);
                    int left = m.Labels[50 * W + 20], right = m.Labels[10 * W + 180];
                    check(left != right && sel[left] && sel[right] == joins, $"鮮やかな隣の布: 境の {soft} 行だけがなだらかなとき、{(joins ? "続きとして塗る" : "塗らない")}");
                }
            }
        }

        // 紫の広い面の縁に、なだらかに暗くなる小さな出っ張りがあり、その両脇に、同じ素材の明るい小さな片(AI の提案の明るさの外)が硬い境で接している。
        // 小さな片の続きを数えると塗らない片が過半だが、出っ張りは広い面の一部なので外さない(後の面の段が戻すまでの間に、ツヤや色移りの判断が変わる)。
        private static unsafe void CheckPieceOfLargeFace(Action<bool, string> check) {
            const int N = 1024;
            var body = new Color32(140, 130, 160, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool face = x >= 100 && x < 300 && y >= 100 && y < 300, bump = x >= 198 && x < 203 && y >= 300 && y < 308;
                bool light = y >= 300 && y < 308 && ((x >= 192 && x < 198) || (x >= 203 && x < 209));
                px[i] = face ? body : bump ? new Color32((byte)(136 - 4 * (y - 300)), (byte)(126 - 4 * (y - 300)), (byte)(156 - 4 * (y - 300)), 255) : light ? new Color32(196, 184, 218, 255) : new Color32(60, 110, 60, 255);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                var map = MaterialMap.Build(m);
                OkLab.RgbToOklab(body.r / 255f, body.g / 255f, body.b / 255f, out float L, out float a, out float b);
                ColorZone zone = PressAt(px, N, N, 150, 150);
                zone.materialTube = new[] { (float)MaterialMap.TubeWidthFloor, L - 0.3f, L + 0.03f, L, a, b };
                var tr = new MaterialTrace(m.RegionCount + 1);
                bool[] sel = map.SelectedRegions(zone, N, N, out _, tr);
                int large = m.Labels[150 * N + 150], bumped = m.Labels[306 * N + 200], beside = m.Labels[304 * N + 195];
                check(large != bumped && map.MaterialOfRegion[beside] == map.MaterialOfRegion[large] && !sel[beside], "広い面の小さな出っ張り: 場面では、出っ張りは別の小さな領域で、両脇は塗らない同じ素材の片");
                check(sel[large] && sel[bumped] && tr.DropStage[bumped] == 0, "広い面の小さな出っ張り: 両脇の塗らない片が多くても、途中でも外さずに、面と一緒に塗る");
            }
        }

        // どの画素も布の色との混ざりで、芯の無い細い所: 青い布の中の 2 画素の淡い線(白が 75%)と、部品のふちの 3 画素の淡い帯(灰が 65%)。どちらも、混ざっている割合だけ塗る
        // (塗らないと、塗り替えた布に元の青が細く残る)。
        private static void CheckThinBlends(Action<bool, string> check) {
            const int W = 160, H = 120, Band = 100;
            Color32 blue = new Color32(52, 0, 255, 255), white = new Color32(250, 250, 252, 255), gray = new Color32(165, 165, 167, 255), clear = new Color32(0, 0, 0, 0);
            var px = new Color32[W * H];
            var share = new float[W * H];     // 青の割合
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                bool line = x % 40 >= 20 && x % 40 < 22 && y >= 20 && y < 80;
                share[i] = y >= Band + 3 ? 0f : y >= Band ? 0.35f : line ? 0.25f : 1f;
                px[i] = y >= Band + 3 ? clear : Color32.Lerp(y >= Band ? gray : white, blue, share[i]);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 5, 40));
            Color32 full = painted[40 * W + 5];
            float worst = 0f;
            for (int i = 0; i < px.Length; i++) {
                if (share[i] > 0f && share[i] < 1f) {
                    Color32 ideal = Color32.Lerp(i / W >= Band ? gray : white, full, share[i]);
                    worst = Mathf.Max(worst, Mathf.Max(Mathf.Abs(painted[i].r - ideal.r), Mathf.Max(Mathf.Abs(painted[i].g - ideal.g), Mathf.Abs(painted[i].b - ideal.b))));
                }
            }
            check(full.b < 200 && worst <= 8f, $"芯の無い細い所: 布の中の淡い線と、ふちの淡い帯は、混ざっている割合だけ塗る(ずれの最大 {worst:F0} 階調)");
        }

        // 濃淡のある肌色の部品と、離れた所で接する 3 つの布(紫・桃色・淡い桃色)。境は 8 画素かけてぼけ、途中の色は肌色の濃淡と余白の混ざりに見える。肌色を塗っても、
        // その境には触らない(近くに塗る画素が無い所の色を素材との混色と読むと、境に沿って細い線が出る)。
        private static void CheckEdgeOfOtherCloths(Action<bool, string> check) {
            const int W = 200, H = 160;
            const float Blur = 8f;
            Vector3 lit = new Vector3(255, 237, 233), dim = new Vector3(244, 199, 193), purple = new Vector3(128, 94, 120), pink = new Vector3(230, 170, 191), pale = new Vector3(248, 233, 238);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = H - 1 - i / W;
                float t = Mathf.Clamp01((x + (y - 115) - 100) / Blur), u = Mathf.Clamp01((y - 118 + 0.3f * (x - 100)) / Blur);
                Vector3 c = x >= 196 && y >= 156 ? lit : x >= 10 && x < 190 && y >= 10 && y < 60 ? Vector3.Lerp(lit, dim, (y - 10) / 50f)
                    : x >= 20 && x < 186 && y >= 80 && y < 146 ? Vector3.Lerp(purple, Vector3.Lerp(pink, pale, u), t) : new Vector3(255, 255, 255);
                px[i] = new Color32((byte)Mathf.RoundToInt(c.x), (byte)Mathf.RoundToInt(c.y), (byte)Mathf.RoundToInt(c.z), 255);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 40, H - 1 - 14));
            int touched = 0;
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = H - 1 - i / W;
                bool cloth = x >= 20 && x < 186 && y >= 80 && y < 146;
                touched += cloth && (painted[i].r != px[i].r || painted[i].g != px[i].g || painted[i].b != px[i].b) ? 1 : 0;
            }
            check(painted[(H - 1 - 14) * W + 40].r < 200 && touched == 0, $"離れた別の布の境: 塗る所から離れた、別の布どうしのぼけた境には触らない(変わった画素 {touched})");
        }

        // 位置を持たず、色だけを渡したゾーン。絵に無い色なら何も塗らず、目で見て書いたくらいの近い色なら、その素材を塗る。
        private static void CheckColorNotInPicture(Action<bool, string> check) {
            const int W = 96, H = 96;
            var gray = new Color32[W * H];
            var red = new Color32[W * H];
            for (int i = 0; i < gray.Length; i++) {
                byte v = (byte)(235 - 195 * (i / W) / (H - 1));
                gray[i] = new Color32(v, v, v, 255);
                red[i] = i % W < 48 ? new Color32(176, 40, 44, 255) : new Color32(245, 245, 245, 255);
            }
            foreach (var (name, px, color, paints) in new[] {
                ("灰色の絵に赤", gray, new Color32(200, 50, 50, 255), false), ("赤い布に青", red, new Color32(30, 40, 200, 255), false), ("赤い布に黒", red, new Color32(20, 20, 20, 255), false),
                ("赤い布に、少し明るい赤", red, new Color32(200, 48, 40, 255), true), ("赤い布に、少し暗い赤", red, new Color32(150, 40, 50, 255), true), ("白い布に灰みの白", red, new Color32(230, 230, 226, 255), true),
            }) {
                ColorZone zone = PressAt(px, W, H, 0, 0);
                zone.sampleColor = color;
                zone.sampleUV = new Vector2(-1f, -1f);
                Color32[] painted = PaintByMaterial(px, W, H, zone);
                int changed = 0;
                for (int i = 0; i < px.Length; i++) {
                    changed += painted[i].r != px[i].r || painted[i].g != px[i].g || painted[i].b != px[i].b ? 1 : 0;
                }
                check(paints ? changed > W * H / 3 : changed == 0, $"位置の無い色({name}): {(paints ? "近い色の素材を塗る" : "絵に無いので塗らない")}(変わった画素 {changed})");
            }
        }

        // 桃色と、色みの似た藤色の縦縞。境の 1 列は、2 色が 3 割・7 割で混ざった色。桃色を塗ると、境の列は、塗った色と藤色の同じ割合の混ざりになる
        // (色みだけから割合を測ると、藤色に近い暗い列を桃色の濃い影と読み違えて、境に濃い線が出る)。
        private static void CheckStripesOfSimilarHue(Action<bool, string> check) {
            const int W = 160, H = 120, Period = 32;
            Color32 pink = new Color32(207, 177, 175, 255), mauve = new Color32(120, 91, 105, 255);
            var px = new Color32[W * H];
            var share = new float[W * H];     // 桃色の割合
            for (int i = 0; i < px.Length; i++) {
                int at = i % W % Period;
                share[i] = at < 15 ? 1f : at == 15 ? 0.3f : at < 31 ? 0f : 0.7f;
                px[i] = Color32.Lerp(mauve, pink, share[i]);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 72, 60));
            Color32 full = painted[60 * W + 72];
            float worst = 0f;
            for (int i = 0; i < px.Length; i++) {
                if (share[i] > 0f && share[i] < 1f && i % W > Period && i % W < W - Period) {
                    Color32 ideal = Color32.Lerp(mauve, full, share[i]);
                    worst = Mathf.Max(worst, Mathf.Max(Mathf.Abs(painted[i].r - ideal.r), Mathf.Max(Mathf.Abs(painted[i].g - ideal.g), Mathf.Abs(painted[i].b - ideal.b))));
                }
            }
            check(full.r != pink.r && worst <= 8f, $"色みの似た縞の境: 境の列は、混ざっている割合だけ塗る(ずれの最大 {worst:F0} 階調)");
        }

        // 左に赤い布、右に白い布。赤い布には、暗い 1 画素のひだの短い線が何本もあり、先が白い布に突き当たる。白い布を押しても、赤い布の中のひだは塗らない
        // (ひだの色は白い布の影とも言えるが、線の両側は赤い布で、色もそちらに近い)。
        private static void CheckFoldBesidePainted(Action<bool, string> check) {
            const int W = 160, H = 96, Edge = 80;
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                bool frame = x < 6 || x >= W - 6 || y < 6 || y >= H - 6, fold = y % 9 == 4 && x >= Edge - 7;
                px[i] = frame ? new Color32(40, 60, 90, 255) : x >= Edge ? new Color32(246, 246, 246, 255) : fold ? new Color32(160, 130, 130, 255) : new Color32(200, 90, 90, 255);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, 120, 48));
            int touched = 0;
            for (int y = 8; y < H - 8; y++) {
                for (int x = 8; x < Edge - 2; x++) {
                    int i = y * W + x;
                    touched += painted[i].r != px[i].r || painted[i].g != px[i].g || painted[i].b != px[i].b ? 1 : 0;
                }
            }
            check(painted[48 * W + 120].r != px[48 * W + 120].r && touched == 0, $"隣の布のひだ: 塗る布に突き当たる、隣の布の中の線は塗らない(塗った {touched} 画素)");
        }

        // 白い余白の上の、クリーム色の布。縁の 1 画素は、ほとんど白くにじんでいて、余白と同じ領域に入る。その画素を押しても、余白でなく布を塗る。
        // 余白の色そのものの画素を押したときは、余白と地続きの白い布かもしれないので、寄せない。
        private static void CheckPressBesideMargin(Action<bool, string> check) {
            const int N = 128, Edge = 30;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool cloth = x >= Edge && x < N - Edge && y > Edge && y < N - Edge;
                px[i] = cloth ? new Color32(246, 236, 223, 255) : y == Edge && x >= Edge && x < N - Edge ? new Color32(254, 252, 250, 255) : new Color32(255, 255, 255, 255);
            }
            bool Moved(Color32[] painted, int x, int y) => painted[y * N + x].r != px[y * N + x].r;
            Color32[] rim = PaintByMaterial(px, N, N, PressAt(px, N, N, 60, Edge)), white = PaintByMaterial(px, N, N, PressAt(px, N, N, 60, Edge - 1));
            check(Moved(rim, 60, 60) && !Moved(rim, 5, 5), "余白のそばの縁: 白くにじんだ縁の画素を押すと、余白でなく布を塗る");
            check(!Moved(white, 60, 60), "余白のそばの縁: 余白の色の画素を押したときは、布へ寄せない");
        }

        // 左に、なだらかな濃淡にざらつきの乗った赤い布。右に、硬い輪郭で離れた、同じ素材の少し暗い赤の部品。許容範囲を下げていくと、右の部品は丸ごと外れ、
        // 押した布は、どこまで下げても欠けない(画素の色の差で切ると、濃淡の途中に粒状の境ができる)。
        private static void CheckNarrowDropsWholeParts(Action<bool, string> check) {
            const int W = 240, H = 96;
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W, grain = (x * 7 + y * 13) % 5 - 2;
                float shade = 1f - 0.25f * y / H;
                bool cloth = x >= 6 && x < 120, part = x >= 140 && x < 234;
                Color32 red = cloth ? new Color32((byte)(210 * shade + grain), (byte)(70 * shade + grain), (byte)(74 * shade + grain), 255) : new Color32((byte)(150 + grain), (byte)(50 + grain), (byte)(53 + grain), 255);
                px[i] = y < 6 || y >= H - 6 || (!cloth && !part) ? new Color32(30, 60, 40, 255) : red;
            }
            float Share(Color32[] painted, int from, int to) {
                int on = 0, all = 0;
                for (int y = 8; y < H - 8; y++) {
                    for (int x = from; x < to; x++) {
                        all++;
                        on += painted[y * W + x].r != px[y * W + x].r ? 1 : 0;
                    }
                }
                return on / (float)all;
            }
            string log = "";
            bool whole = true, dropped = false, back = false;
            foreach (float tolerance in new[] { 0.2f, 0.15f, 0.1f, 0.05f, 0.018f, 0.005f }) {
                ColorZone zone = PressAt(px, W, H, 60, 20);
                zone.tolerance = tolerance;
                Color32[] painted = PaintByMaterial(px, W, H, zone);
                float left = Share(painted, 8, 118), right = Share(painted, 142, 232);
                whole &= left == 1f && (right == 0f || right == 1f);
                back |= dropped && right > 0f;
                dropped |= right == 0f;
                log += $" {tolerance}:{left:F2}/{right:F2}";
            }
            check(whole && dropped && !back && log.StartsWith(" 0.2:1.00/1.00"), $"許容範囲を下げる: 押した布は欠けず、色の離れた部品が丸ごと外れて、戻らない(許容範囲:布/部品{log})");
        }

        // クリーム色の布(左。上から下へ、なだらかに灰色まで暗くなる)と、硬い輪郭で離れた灰色の部品(右。小さな明るい所が 1 つだけある)。AI の提案が布の明るい所だけを見たとき、
        // 布の影は戻るが、灰色の部品は、中の小さな明るい所を足がかりに丸ごと戻らない(戻ると、布の影として真っ黒に塗られる)。
        private static unsafe void CheckDarkPartApart(Action<bool, string> check) {
            const int W = 260, H = 200;
            Color32 cream = new Color32(230, 215, 206, 255), gray = new Color32(116, 105, 100, 255), glint = new Color32(196, 183, 175, 255);
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                float spot = Mathf.Clamp01(1.4f - Mathf.Sqrt((x - 200) * (x - 200) + (y - 100) * (y - 100)) / 14f);
                bool cloth = x >= 8 && x < 126, part = x >= 134 && x < 252;
                px[i] = y < 8 || y >= H - 8 || (!cloth && !part) ? new Color32(20, 20, 60, 255) : cloth ? Color32.Lerp(cream, gray, (y - 40) / 140f) : Color32.Lerp(gray, glint, spot);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, W, H, RegionMapSettings.Default);
                var map = MaterialMap.Build(m, m.Background);
                OkLab.RgbToOklab(cream.r / 255f, cream.g / 255f, cream.b / 255f, out float L, out float a, out float b);
                ColorZone zone = PressAt(px, W, H, 60, 20);
                zone.materialTube = new[] { 0.03f, L - 0.25f, L + 0.2f, L, a, b };
                bool[] sel = map.SelectedRegions(zone, W, H);
                int bright = m.Labels[20 * W + 60], dark = m.Labels[185 * W + 60], apart = m.Labels[160 * W + 160];
                check(map.MaterialOfRegion[bright] == map.MaterialOfRegion[apart], "離れた灰色の部品: 場面では、布と灰色の部品は同じ素材(布の影と色が同じ)");
                check(sel[bright] && sel[dark], "離れた灰色の部品: 布の影は、なだらかにつながるので塗る");
                check(!sel[apart], "離れた灰色の部品: 中の小さな明るい所を足がかりに、部品を丸ごと塗らない");
            }
        }

        // 部品の中の棒の、にじんだ縁を押して、自動調整がスポイト位置を部品の地色へ移すとき、移し先の画素の色は、画像を上下・左右に反転しても同じ。部品は、下の端だけがなだらかに、広い布へぼける。
        private static unsafe void CheckMovedSample(Action<bool, string> check) {
            const int N = 256, X0 = 113, X1 = 143, Y0 = 113, Y1 = 143, Fade = 12, BarX = 128, BarY = 119;
            Color32 cloth = new Color32(190, 150, 150, 255), part = new Color32(160, 155, 185, 255), bar = new Color32(90, 210, 90, 255), line = new Color32(20, 18, 18, 255);
            var source = new Color32[N * N];
            for (int i = 0; i < source.Length; i++) {
                int x = i % N, y = i / N;
                bool column = x >= X0 && x < X1, inBar = y >= BarY && y < BarY + 10 && x >= BarX - 1 && x <= BarX + 6;
                source[i] = inBar ? x == BarX - 1 || x == BarX + 6 ? Color32.Lerp(part, bar, 0.25f) : bar
                    : column && y >= Y0 && y < Y1 ? part : column && y >= Y1 && y < Y1 + Fade ? Color32.Lerp(part, cloth, (y - Y1 + 1f) / (Fade + 1))
                    : x >= X0 - 3 && x < X1 + 3 && y >= Y0 - 3 && y < Y1 + Fade ? line : cloth;
            }
            var seen = new List<Color32>();
            bool moved = true;
            foreach ((bool flipX, bool flipY) in new[] { (false, false), (true, false), (false, true), (true, true) }) {
                int At(int x, int y) => (flipY ? N - 1 - y : y) * N + (flipX ? N - 1 - x : x);
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    px[At(i % N, i / N)] = source[i];
                }
                int press = At(BarX - 1, BarY + 5);
                fixed (Color32* p = px) {
                    using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                    ColorZone zone = PressAt(px, N, N, press % N, press / N);
                    Vector2 pressed = zone.sampleUV;
                    MaterialMap.Build(m, m.Background).TuneZone(zone, N, N, null, 0, 0, p);
                    moved &= zone.sampleUV != pressed;
                    seen.Add(px[(int)(zone.sampleUV.y * N) * N + (int)(zone.sampleUV.x * N)]);
                }
            }
            check(moved, "スポイト位置の移動: 場面では、棒の縁を押すと、位置がまわりの部品へ移る");
            check(seen.TrueForAll(c => c.r == seen[0].r && c.g == seen[0].g && c.b == seen[0].b), $"スポイト位置の移動: 移し先の色は、画像を反転しても同じ({string.Join(" / ", seen.ConvertAll(c => $"{c.r},{c.g},{c.b}"))})");
        }

        // 灰・黒・白の布の、数画素かけてぼけた縁。(1) 縁のすぐ外の地を除外マスクで守っても、縁の塗りは変わらない(縁を布の内部とみなして全部塗ると、黒や白の縁取りが出る)。
        // (2) 縁のそばの別の色の部品を「ここも塗る」で足しても、足した部品の色が縁の素材の色に混ざらない(背景の色の見積もりから部品が抜ける分だけは動く)。
        private static void CheckMaskedEdge(Action<bool, string> check) {
            const int N = 72, Edge = 30;
            foreach ((Color32 cloth, Color32 ground, int blur) in new[] {
                (new Color32(200, 200, 200, 255), new Color32(60, 60, 60, 255), 4), (new Color32(25, 25, 27, 255), new Color32(240, 240, 240, 255), 4), (new Color32(235, 235, 238, 255), new Color32(40, 40, 40, 255), 6),
            }) {
                var px = new Color32[N * N];
                bool[] covered = new bool[N * N], added = new bool[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    covered[i] = x >= Edge + blur;
                    added[i] = covered[i] && x < 62 && y >= 20 && y < 40;
                    px[i] = Color32.Lerp(cloth, ground, (x - Edge + 0.5f) / blur);
                }
                var patched = (Color32[])px.Clone();
                for (int i = 0; i < px.Length; i++) {
                    patched[i] = added[i] ? new Color32(210, 40, 40, 255) : px[i];
                }
                // 布と縁の、2 つの出力の差のいちばん大きい所。besideAdded が偽なら、足した部品と同じ高さの行は見ない(縁の外の地が、部品に替わっているので)。
                int Worst(Color32[] a, Color32[] b, bool besideAdded) {
                    int worst = 0;
                    for (int i = 0; i < a.Length; i++) {
                        if (!covered[i] && (besideAdded || i / N < 20 || i / N >= 40)) {
                            worst = Math.Max(worst, Math.Max(Math.Abs(a[i].r - b[i].r), Math.Max(Math.Abs(a[i].g - b[i].g), Math.Abs(a[i].b - b[i].b))));
                        }
                    }
                    return worst;
                }
                ColorZone Zone() {
                    ColorZone zone = PressAt(px, N, N, 8, 36);
                    zone.targetColor = new Color(30f / 255f, 90f / 255f, 200f / 255f);
                    zone.EnsureId();
                    return zone;
                }
                Color32[] plain = PaintByMaterial(px, N, N, Zone()), masked = PaintByMaterial(px, N, N, Zone(), covered);
                Color32[] joined = PaintByMaterial(patched, N, N, Zone(), null, added);
                int mask = Worst(plain, masked, true), include = Worst(plain, joined, false);
                check(plain[36 * N + 8].b > plain[36 * N + 8].r + 40 && mask <= 12, $"マスクのそばの縁: 縁のすぐ外を除外しても、縁の色は変わらない(布 {cloth.r}・ぼけ {blur}・差の最大 {mask} 階調、上限 12)");
                check(include <= 48, $"マスクのそばの縁: 縁のそばの別の色の部品を足しても、足した所の外の縁は、部品が無いときとほぼ同じ(布 {cloth.r}・ぼけ {blur}・差の最大 {include} 階調、上限 48)");
            }
        }

        // 灰色の地(織りで明るさが揺れる)に、白い小さな花の柄。地を押すと花もツヤとして塗られるが、基準の明るさは押した地から取るので、地が真っ黒につぶれない。
        private static void CheckWhitePetals(Action<bool, string> check) {
            const int N = 1024;
            var random = new System.Random(3);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                byte v = (byte)(x % 9 >= 4 && y % 9 >= 4 ? 252 : 120 + (y / 9 * 7 + x / 9 * 3) % 40 + random.Next(4));
                px[i] = new Color32(v, v, v, 255);
            }
            ColorZone zone = PressAt(px, N, N, 9 * 50 + 1, 9 * 50 + 1);
            Color32[] painted = PaintByMaterial(px, N, N, zone);
            double ground = 0.0, petal = 0.0;
            int groundCount = 0, petalCount = 0;
            for (int i = 0; i < px.Length; i++) {
                int light = painted[i].r + painted[i].g + painted[i].b;
                if (px[i].r == 252) {
                    petal += light;
                    petalCount++;
                } else {
                    ground += light;
                    groundCount++;
                }
            }
            ground /= groundCount;
            petal /= petalCount;
            double wanted = 255.0 * (zone.targetColor.r + zone.targetColor.g + zone.targetColor.b);
            check(Math.Abs(ground - wanted) < 0.3 * wanted && petal > ground, $"白い花の柄の地: 押した地が指定色の明るさになる(地 {ground:F0}・花 {petal:F0}・指定色 {wanted:F0})");
        }

        // 青緑の布の、1〜2 画素の細かい織り目の暗い糸。糸の色は布と灰色の混ざりにも見えるが、近くに塗らない所が無いので混ざる相手が居ない。
        // 同じ 2 色を太い縞に描いたときの暗い縞と同じに塗る(元の色が混ざって、まだらにならない)。
        private static void CheckWeave(Action<bool, string> check) {
            const int N = 240;
            Color32 light = new Color32(138, 220, 208, 255), dark = new Color32(111, 174, 163, 255);
            Color32 Dark(bool fine) {
                var px = new Color32[N * N];
                int at = -1;
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    bool thread = fine ? (y % 4 == 0 && (x + y / 4 * 3) % 6 < 2) : x % 48 < 4;    // どちらも、暗い画素は 12 分の 1
                    px[i] = thread ? dark : light;
                    at = thread && at < 0 && x > 100 && y > 100 ? i : at;
                }
                return PaintByMaterial(px, N, N, PressAt(px, N, N, 121, 122))[at];
            }
            Color32 fineThread = Dark(true), wideStripe = Dark(false);
            check(Math.Abs(fineThread.r - wideStripe.r) <= 4 && Math.Abs(fineThread.g - wideStripe.g) <= 4 && Math.Abs(fineThread.b - wideStripe.b) <= 4 && wideStripe.r < 80,
                $"織り目の暗い糸: 太い縞の同じ色と同じに塗る(糸 {fineThread.r},{fineThread.g},{fineThread.b}・縞 {wideStripe.r},{wideStripe.g},{wideStripe.b})");
        }

        // 暗い地の上の、金の糸の刺しゅう 2 枚。4 画素四方の片ごとに照り返しが違い、提案の色の幅に入る片と外れる片が、はっきりした境で並ぶ(間に赤い糸も混ざる)。
        // 1 枚の中では、金の片は全部塗るか全部塗らないかのどちらか(過半が幅に入る左は塗り、入らない右は塗らない)。赤い糸は塗らない。つまみをどこまで広げても、1 枚の中で混ざらない。
        private static void CheckGoldThreads(Action<bool, string> check) {
            CheckGoldThreads(check, false);
            CheckGoldThreads(check, true);
        }

        // bridged は、2 枚の間を別の色の細かい片の帯でつないだ場面。別の模様なので、右の 1 枚は塗る側へ倒れない。
        private static unsafe void CheckGoldThreads(Action<bool, string> check, bool bridged) {
            const int N = 480;
            Color32 pale = new Color32(188, 159, 111, 255), deep = new Color32(204, 159, 74, 255), red = new Color32(150, 30, 24, 255), blue = new Color32(40, 70, 150, 255), ground = new Color32(35, 35, 33, 255);
            var px = new Color32[N * N];
            var kind = new byte[N * N];     // 0 = 地、1・2 = 左・右の金、3 = 赤
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, tx = x / 4, ty = y / 4, side = x < N / 2 ? 0 : 1;
                bool patch = y >= 80 && y < 400 && x % (N / 2) >= 40 && x % (N / 2) < 200;
                bool strip = bridged && y >= 236 && y < 244 && x >= 200 && x < 280;
                bool minor = tx % 2 == 0 && ty % 2 == 0, thread = tx % 2 == 1 && ty % 6 == 1;
                kind[i] = (byte)(!patch ? 0 : thread ? 3 : side + 1);
                Color32 color = strip ? ((tx + ty) % 2 == 0 ? red : blue) : !patch ? ground : thread ? red : minor == (side == 0) ? deep : pale;
                float glint = patch ? 1f + 0.08f * ((tx + 2 * ty) % 3 - 1) : 1f;     // 隣の片とは明るさも違う
                px[i] = new Color32((byte)(color.r * glint + 0.5f), (byte)(color.g * glint + 0.5f), (byte)(color.b * glint + 0.5f), 255);
            }
            fixed (Color32* p = px) {
                using RegionMap m = RegionMap.Build(p, N, N, RegionMapSettings.Default);
                var map = MaterialMap.Build(m, m.Background);
                OkLab.RgbToOklab(pale.r / 255f, pale.g / 255f, pale.b / 255f, out float L, out float a, out float b);
                ColorZone zone = PressAt(px, N, N, 45, 81);
                zone.materialTube = new[] { 0.02f, L - (float)MaterialMap.TubeLightMargin, L + (float)MaterialMap.TubeLightMargin, L, a, b };
                string mixed = "";
                double[] standard = null;
                foreach (float tolerance in new[] { ZonesJsonDefaults.Tolerance, 0.3f, 0.5f, 0.8f, 1f }) {
                    zone.tolerance = tolerance;
                    bool[] selected = map.SelectedRegions(zone, N, N);
                    double[] on = new double[4], all = new double[4];
                    for (int i = 0; i < px.Length; i++) {
                        all[kind[i]]++;
                        on[kind[i]] += selected[m.Labels[i]] ? 1 : 0;
                    }
                    for (int k = 0; k < 4; k++) {
                        on[k] /= all[k];
                    }
                    standard ??= on;
                    mixed += (on[1] > 0.0 && on[1] < 1.0) || (on[2] > 0.0 && on[2] < 1.0) ? $" {tolerance}: 左 {on[1]:F2} 右 {on[2]:F2}" : "";
                }
                if (bridged) {
                    check(standard[1] == 1.0 && standard[2] < 0.5, $"金の刺しゅう: 別の色の細かい片でつながっていても、2 枚は別々に決まる(塗った割合 左 {standard[1]:F2}・右 {standard[2]:F2})");
                    return;
                }
                int inside = m.Labels[81 * N + 45], outside = m.Labels[81 * N + 41];
                check(outside != inside && map.MaterialOfRegion[inside] == map.MaterialOfRegion[outside], "金の刺しゅう: 場面では、照り返しの違う片が同じ素材");
                check(standard[1] == 1.0 && standard[2] == 0.0 && standard[3] == 0.0, $"金の刺しゅう: 1 枚の中の金の片は、過半の側へそろう(塗った割合 左 {standard[1]:F2}・右 {standard[2]:F2}・赤い糸 {standard[3]:F2})");
                check(mixed == "", $"金の刺しゅう: つまみを広げても、1 枚の中で塗る片と塗らない片が混ざらない({mixed})");
            }
        }

        // 暗い地に、明るい糸で描いた細い輪と、同じ色の丸。糸の色は画素のかたまりごとに揺れ、縁は地へ半分ずつ混ざる。丸を押して塗ったとき、
        // 塗った糸のすぐ隣に、糸の色の画素が元の色のまま点々と残らない。
        private static void CheckSpeckledThreadRim(Action<bool, string> check) {
            var cream = new Color32(232, 224, 210, 255);
            var ink = new Color32(37, 37, 33, 255);
            var navy = new Color32(30, 40, 80, 255);
            int edge = 0, left = 0;
            foreach (var (ground, width, noise) in new[] { (ink, 2.4, 0.14), (ink, 2.3, 0.12), (navy, 2.5, 0.16) }) {
                SpeckledThreads(cream, ground, width, noise, ref edge, ref left);
            }
            check(edge > 10000 && left < 0.012f * edge, $"色の揺れる細い糸: 塗った糸の隣に、元の色の点が残らない(残った画素 {left} / {edge})");
        }

        // 上の場面の 1 枚。edge = 糸の色が 4 割以上で、塗った画素に接する画素の数。left = そのうち元の色のままの数。
        private static void SpeckledThreads(Color32 thread, Color32 ground, double width, double noise, ref int edge, ref int left) {
            const int N = 360;
            var px = new Color32[N * N];
            var part = new bool[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = N - 1 - i / N;     // 上の行から数えた高さ
                double cx = 60 + x / 120 * 120, cy = 60 + y / 120 * 120, radius = 28 + 3 * (x / 120) + 7 * (y / 120);
                double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius;                    // 線の中心からの距離(外が正)
                bool disk = x < 120 && y < 120;
                double cover = Math.Min(Math.Max(disk ? 0.5 - d : width / 2 + 0.5 - Math.Abs(d), 0), 1);
                uint hash = unchecked((uint)(x / 2 + 1) * 73856093u ^ (uint)(y / 2 + 1) * 19349663u);
                hash = unchecked((hash ^ (hash >> 13)) * 0x5bd1e995u);
                hash ^= hash >> 15;
                double light = 1 + (disk ? 0 : noise) * (hash % 2001 / 1000.0 - 1);                          // 2×2 画素ごとの明るさの揺れ(毎回同じ)
                byte Mix(byte g, byte t) => (byte)(g * (1 - cover) + Math.Min(t * light, 255) * cover + 0.5);
                px[i] = new Color32(Mix(ground.r, thread.r), Mix(ground.g, thread.g), Mix(ground.b, thread.b), 255);
                part[i] = !disk && cover >= 0.4;
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 60, N - 1 - 60));
            var moved = new int[N * N];
            for (int i = 0; i < px.Length; i++) {
                moved[i] = Math.Max(Math.Abs(painted[i].r - px[i].r), Math.Max(Math.Abs(painted[i].g - px[i].g), Math.Abs(painted[i].b - px[i].b)));
            }
            for (int i = 0; i < px.Length; i++) {
                if (!part[i]) {
                    continue;
                }
                bool beside = false;
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        int x = i % N + dx, y = i / N + dy;
                        beside |= x >= 0 && x < N && y >= 0 && y < N && moved[y * N + x] > 40;
                    }
                }
                if (beside) {
                    edge++;
                    left += moved[i] < 8 ? 1 : 0;
                }
            }
        }

        // 白い地に描いた、細い(1.2 画素の)輪郭線のある水色の丸。輪郭線を塗った所では、線と白い地の間の画素も、線の割合だけ塗る
        // (地の側に入った縁の画素が元の色のまま残ると、輪郭に点々と元の色が見える)。
        private static void CheckThinOutline(Action<bool, string> check) {
            const int N = 360;
            const float Width = 1.2f;
            Color32 white = new Color32(255, 255, 255, 255), fill = new Color32(195, 219, 254, 255), line = new Color32(98, 98, 138, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                float cx = 60f + x / 120 * 120, cy = 60f + y / 120 * 120, radius = 28f + 3f * (x / 120) + 7f * (y / 120);
                float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius;                    // 線の中心からの距離(外が正)
                px[i] = Color32.Lerp(d < 0f ? fill : white, line, Mathf.Clamp01(Width / 2f + 0.5f - Mathf.Abs(d)));
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 60, 60));
            static int Far(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
            // 塗った隣に、白い地よりずっと(2 倍以上)近い色の画素。塗った隣と同じ物の縁なので、元の色のまま残らない。
            int edge = 0, left = 0;
            for (int i = N; i < px.Length - N; i++) {
                bool beside = false;
                foreach (int j in new[] { i - 1, i + 1, i - N, i + N }) {
                    beside |= Far(painted[j], px[j]) > 40 && 2 * Far(px[i], px[j]) < Far(px[i], white);
                }
                if (beside && Far(px[i], white) > 40) {
                    edge++;
                    left += Far(painted[i], px[i]) == 0 ? 1 : 0;
                }
            }
            check(edge > 1000 && left < 0.01f * edge, $"細い輪郭線の縁: 塗った線に接する縁の画素も塗る(元の色のまま {left} / {edge})");
        }

        // 濃い紫の布の上の、細い白い斜めの線。布を赤く塗ったとき、線の縁(紫と白の混ざり)は、赤と白の同じ割合の混ざりになる
        // (布より明るい混ざりを布の影と読むと、縁だけが明るく浮く)。
        private static void CheckThinWhiteOnDark(Action<bool, string> check) {
            const int N = 200;
            Color32 cloth = new Color32(24, 0, 118, 255), white = new Color32(250, 250, 252, 255);
            var px = new Color32[N * N];
            var cover = new float[N * N];     // 線の割合
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                float d = Mathf.Abs((x + 0.55f * y) % 24f - 12f) / 1.14f;
                cover[i] = x > 40 ? Mathf.Clamp01(1.4f - d) : 0f;
                px[i] = Color32.Lerp(cloth, white, cover[i]);
            }
            ColorZone zone = PressAt(px, N, N, 20, 100);
            zone.targetColor = new Color(0.9f, 0.1f, 0.1f);
            Color32[] painted = PaintByMaterial(px, N, N, zone);
            Color32 full = painted[100 * N + 20];
            double off = 0;
            int edge = 0;
            for (int i = 0; i < px.Length; i++) {
                if (cover[i] > 0.1f && cover[i] < 0.9f) {
                    Color32 ideal = Color32.Lerp(full, white, cover[i]);
                    off += Math.Max(Math.Abs(painted[i].r - ideal.r), Math.Max(Math.Abs(painted[i].g - ideal.g), Math.Abs(painted[i].b - ideal.b)));
                    edge++;
                }
            }
            off /= edge;
            check(edge > 1000 && off < 8.0, $"濃い布の細い白い線: 縁は、塗った布と白の混ざりの色になる(ずれの平均 {off:F1} 階調・{edge} 画素)");
        }

        // 紺の布が、なだらかに暗くなって、真っ黒の地へ消える絵。布を押しても、布の暗い所は暗いまま残る
        // (黒い地を布の基準色に数えると、基準がほぼ黒になり、布の濃淡が明るく平らに持ち上がる。
        // 崩れるのは、黒い地が集計の 8 割をわずかに切る広さのとき。広すぎると基準が決まらず、押した色で塗るので目立たない)。
        private static void CheckBlackGroundKeepsShading(Action<bool, string> check) {
            const int W = 170, H = 120, Fade = 110, Press = 45, Dark = 90;
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                int x = i % W, y = i / W;
                float light = Mathf.Clamp01((Fade - x) / 105f) * 1.6f;
                px[i] = y < 5 || y >= H - 5 || x < 5 || x >= W - 5 ? new Color32(150, 150, 150, 255) : new Color32((byte)(12 * light), (byte)(29 * light), (byte)(50 * light), 255);
            }
            Color32[] painted = PaintByMaterial(px, W, H, PressAt(px, W, H, Press, 60));
            Color32 pressed = painted[60 * W + Press], shade = painted[60 * W + Dark];
            check(shade.r + shade.g + shade.b < 0.6f * (pressed.r + pressed.g + pressed.b), $"黒い地に消える布: 布の暗い所は暗いまま(押した所 {pressed}・暗い所 {shade})");
        }

        // 線で縁取った丸を押したときの、線の芯の画素。布の影と言える色の細い輪郭線は、太さに依らず線の全体を塗る(線の画素が 4 画素続いて 1 つの領域になった所だけ
        // 元の色で残ると、輪郭が点線になる)。布と別の色の縁取りは、塗る面の物ではないので塗らない。
        private static void CheckLineOwner(Action<bool, string> check) {
            var white = new Color32(255, 255, 255, 255);
            var hair = new Color32(195, 219, 254, 255);
            var hairLine = new Color32(98, 98, 138, 255);
            foreach (float width in new[] { 1f, 1.6f, 2.2f }) {
                float outline = LinePainted(hair, hairLine, white, width);
                check(outline > 0.99f, $"細い輪郭線の持ち主: 布の影の色の線は、太さ {width} でも途切れず塗る(塗った割合 {outline:F2})");
            }
            float hem = LinePainted(new Color32(245, 180, 75, 255), new Color32(225, 90, 80, 255), new Color32(37, 37, 33, 255), 2.2f);
            check(hem < 0.01f, $"細い輪郭線の持ち主: 布と別の色の縁取りは塗らない(塗った割合 {hem:F2})");
            float stripes = StripesPainted();
            check(stripes < 0.01f, $"細い輪郭線の持ち主: 白い筋をはさんだ灰色の筋は、灰色の地と白い布の混ざりではないので塗らない(塗った割合 {stripes:F2})");
        }

        // 灰色の地に置いた白い布の、下の縁に沿う柄。白い布 → 灰色の筋 2 画素 → 白い筋 1 画素 → 灰色の筋 2 画素 → 白い筋 1 画素 → 地。灰色の筋は地より明るく、
        // 白と地の混ざりにも見える色。布を押したとき、布に接する灰色の筋の画素のうち、塗った割合。
        private static float StripesPainted() {
            const int N = 160, Edge = 80;
            var white = new Color32(255, 255, 255, 255);
            var stripe = new Color32(197, 193, 189, 255);
            var ground = new Color32(148, 144, 146, 255);
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, below = y - Edge;
                bool cloth = x >= 20 && x < 140 && y >= 20;
                px[i] = !cloth || below >= 6 ? ground : below < 0 || below % 3 == 2 ? white : stripe;
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 80, 50));
            int all = 0, on = 0;
            for (int y = Edge; y < Edge + 2; y++) {
                for (int x = 30; x < 130; x++) {
                    all++;
                    on += Math.Abs(painted[y * N + x].r - stripe.r) > 20 ? 1 : 0;
                }
            }
            return on / (float)all;
        }

        // 地 ground の上の、太さ width の線 line で縁取った丸 fill を 9 つ描き、1 つの内側を押す。線の芯(中心から 0.35 画素以内)の画素のうち、塗った割合。
        private static float LinePainted(Color32 fill, Color32 line, Color32 ground, float width) {
            const int N = 360;
            var px = new Color32[N * N];
            var core = new bool[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                float cx = 60f + x / 120 * 120, cy = 60f + y / 120 * 120, radius = 28f + 3f * (x / 120) + 7f * (y / 120);
                float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius;                    // 線の中心からの距離(外が正)
                px[i] = Color32.Lerp(d < 0f ? fill : ground, line, Mathf.Clamp01(width / 2f + 0.5f - Mathf.Abs(d)));
                core[i] = Mathf.Abs(d) < 0.35f;
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 60, 60));
            int all = 0, on = 0;
            for (int i = 0; i < px.Length; i++) {
                if (core[i]) {
                    all++;
                    on += Math.Max(Math.Abs(painted[i].r - px[i].r), Math.Max(Math.Abs(painted[i].g - px[i].g), Math.Abs(painted[i].b - px[i].b))) > 20 ? 1 : 0;
                }
            }
            return on / (float)all;
        }

        // 赤い不透明の布と、離れた所の、赤い半透明の重ね(α が外へ薄れて 0 になる)。布を押しても、つながっていない重ねは塗らない(外周の透明な画素を足がかりにしない)。
        private static void CheckDetachedOverlay(Action<bool, string> check) {
            const int N = 160;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                float away = Mathf.Sqrt((x - 115) * (x - 115) + (y - 80) * (y - 80));
                px[i] = x >= 10 && x < 60 && y >= 20 && y < 140 ? new Color32(190, 60, 60, 255)
                    : away < 26f ? new Color32(190, 60, 60, (byte)Mathf.RoundToInt(90f * Mathf.Clamp01((22f - away) / 12f))) : new Color32(0, 0, 0, 0);
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 30, 80));
            check(painted[80 * N + 30].r < 150 && painted[80 * N + 115].r == 190, $"離れた半透明の重ね: 布は塗り、重ねは塗らない(布 {painted[80 * N + 30].r}・重ね {painted[80 * N + 115].r})");
        }

        // 赤い布のまわりの透明な所に、同じ赤を延ばした絵。連続領域のシードを左に置き、布を縦に横切る除外の線を引くと、線の右は塗らない(透明な所を回り込まない)。
        private static void CheckWallBesideClear(Action<bool, string> check) {
            const int N = 128;
            var px = new Color32[N * N];
            var wall = new bool[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool cloth = x >= 24 && x < 104 && y >= 24 && y < 104;
                px[i] = cloth ? new Color32(190, 60, 60, 255) : y < 12 ? new Color32(60, 150, 70, 0) : y >= 116 ? new Color32(60, 70, 170, 0) : new Color32(190, 60, 60, 0);
                wall[i] = cloth && x >= 62 && x < 66;
            }
            // 塗りつぶし(透明な画素の過半の色)が無いように、透明な赤の半分を少し違う赤にする。
            for (int i = 0; i < px.Length; i++) {
                if (px[i].a == 0 && px[i].r == 190 && (i % N) % 2 == 0) {
                    px[i].g = 61;
                }
            }
            ColorZone zone = PressAt(px, N, N, 40, 64);
            zone.useFloodFill = true;
            zone.seedUV = zone.sampleUV;
            Color32[] open = PaintByMaterial(px, N, N, zone), walled = PaintByMaterial(px, N, N, zone, wall);
            check(open[64 * N + 90].r < 150, "除外の線と透明な所: 場面では、線が無ければ布の右も塗る");
            check(walled[64 * N + 40].r < 150 && walled[64 * N + 90].r == 190, $"除外の線と透明な所: 透明な所へ延ばした色を回り込まない(左 {walled[64 * N + 40].r}・右 {walled[64 * N + 90].r})");
        }

        // 1 枚の布に、暗い面と明るい面が広い境でなだらかに続く。明るい面を「塗らない」にしても、残した所の色は 1 階調も変わらない(除外のすぐ脇の縁は除く)。
        // 無彩の布は成分ごとの明るさの基準、有彩の布は基準色が、外した面の画素で決まっている。含めるマスクで別の部品を足してあるときも同じ。
        private static void CheckExcludeKeepsColors(Action<bool, string> check) {
            const int N = 192, Edge = 4;
            foreach ((string name, Color32 bright, float dark) in new[] {
                ("無彩の布", new Color32(96, 98, 108, 255), 0.5f), ("有彩の布", new Color32(214, 70, 78, 255), 0.5f),
            }) {
                var px = new Color32[N * N];
                bool[] excluded = new bool[N * N], added = new bool[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    bool cloth = x >= 12 && x < 180 && y >= 12 && y < 140;
                    float shade = Mathf.Lerp(dark, 1f, Mathf.Clamp01((x - 60) / 50f));
                    added[i] = x >= 60 && x < 100 && y >= 150 && y < 180;
                    excluded[i] = x >= 85;
                    px[i] = cloth ? new Color32((byte)(bright.r * shade + 0.5f), (byte)(bright.g * shade + 0.5f), (byte)(bright.b * shade + 0.5f), 255)
                        : added[i] ? new Color32(70, 140, 90, 255) : new Color32(236, 226, 190, 255);
                    added[i] |= cloth && x < 84 && y >= 130;
                }
                foreach (bool[] include in new[] { null, added }) {
                    Color32[] before = PaintByMaterial(px, N, N, PressAt(px, N, N, 30, 70), null, include);
                    Color32[] after = PaintByMaterial(px, N, N, PressAt(px, N, N, 30, 70), excluded, include);
                    int painted = 0, removed = 0, moved = 0, most = 0, touched = 0;
                    for (int i = 0; i < px.Length; i++) {
                        bool on = Differ(before[i], px[i]) > 8;
                        int change = Differ(before[i], after[i]);
                        if (excluded[i]) {
                            removed += on ? 1 : 0;
                            touched += Differ(after[i], px[i]) > 0 ? 1 : 0;
                        } else if (i % N < 85 - Edge) {
                            painted += on ? 1 : 0;
                            moved += change > 0 ? 1 : 0;
                            most = Math.Max(most, change);
                        }
                    }
                    string where = name + (include != null ? "・含めるマスクあり" : "");
                    check(painted > 6000 && removed > 9000 && touched == 0, $"塗らない({where}): 場面では、外す面も残す面も塗られていて、外した所は元の色に戻る(残す {painted}・外す {removed}・戻らない {touched})");
                    check(moved == 0, $"塗らない({where}): 残した所の色は変わらない(変わった画素 {moved}・最大 {most} 階調)");
                }
            }

            static int Differ(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
        }

        // 除外・含めるマスクだけを変えていく手(なぞって足す・消す・ゾーンだけの除外・「ここも塗る」)で、選択と統計の控えを引き継いでも、控えの無い状態から求めた出力と 1 ビットも違わないこと。
        // 操作中のコマと確定の両方を回す。連続領域のシードがあるゾーンは、除外が壁になって選択が変わるので、引き継がない。
        private static unsafe void CheckMaskOnlySteps(Action<bool, string> check) {
            const int N = 768;
            var image = new Color32[N * N];
            for (int i = 0; i < image.Length; i++) {
                int x = i % N, y = i / N;
                float shade = 0.6f + 0.4f * Mathf.Clamp01((y - 200) / 300f);
                bool red = x >= 60 && x < 330 && y >= 80 && y < 690, gray = x >= 400 && x < 710 && y >= 80 && y < 690;
                float edge = red ? Mathf.Clamp01(Mathf.Min(x - 60, 330 - x) / 4f) : gray ? Mathf.Clamp01(Mathf.Min(x - 400, 710 - x) / 4f) : 0f;
                var cloth = red ? new Color32((byte)(200 * shade), (byte)(60 * shade), (byte)(70 * shade), 255) : new Color32((byte)(130 * shade), (byte)(132 * shade), (byte)(138 * shade), 255);
                image[i] = Color32.Lerp(new Color32(238, 230, 205, 255), cloth, edge);
                if (gray) {
                    // 明るさの違う島を並べ、間を同じ無彩の明るい地へ長くぼかす(塗る帯の画素へ、近い島の明るさを配る段が動く)。
                    int cell = (y - 80) / 122;
                    float into = Mathf.Clamp01(Mathf.Min(Mathf.Min(x - 400, 710 - x), Mathf.Min((y - 80) % 122, 122 - (y - 80) % 122)) / 26f);
                    byte level = (byte)(cell % 2 == 0 ? 74 : 128);
                    image[i] = Color32.Lerp(new Color32(172, 172, 174, 255), new Color32(level, level, (byte)(level + 3), 255), into);
                }
            }
            ColorZone Zone(int x, int y, bool wall) {
                ColorZone z = PressAt(image, N, N, x, y);
                z.EnsureId();
                z.targetColor = new Color(0.25f, 0.45f, 0.75f, 1f);
                z.useFloodFill = wall;
                z.seedUV = wall ? z.sampleUV : new Vector2(-1f, -1f);
                return z;
            }
            NativeBitMask Stripes(params (int x0, int y0, int x1, int y1)[] parts) {
                NativeBitMask mask = NativeBitMask.Allocate(N, N);
                foreach (var (x0, y0, x1, y1) in parts) {
                    for (int y = y0; y < y1; y++) {
                        for (int x = x0; x < x1; x++) {
                            mask.Set(y * N + x, true);
                        }
                    }
                }
                return mask;
            }
            var settings = new SettingsCfg().ToRecolorSettings();
            PixelProcessor.ComputeFitSize(N, N, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float scale);
            Color32[] small = PixelProcessor.BoxDownsample(image, N, N, pw, ph, scale);
            foreach ((string name, List<ColorZone> zones, bool wall) in new[] {
                ("有彩の布", new List<ColorZone> { Zone(200, 400, false) }, false), ("無彩の布", new List<ColorZone> { Zone(560, 400, false) }, false),
                ("2 つの布", new List<ColorZone> { Zone(200, 400, false), Zone(560, 400, false) }, false), ("壁のあるゾーン", new List<ColorZone> { Zone(200, 400, true) }, true),
            }) {
                MaskSnapshot Mask(NativeBitMask common, NativeBitMask own, NativeBitMask include = null) => new MaskSnapshot {
                    common = common, width = N, height = N, zones = own != null ? new Dictionary<string, NativeBitMask> { [zones[0].id] = own } : null,
                    zoneIncludes = include != null ? new Dictionary<string, NativeBitMask> { [zones[0].id] = include } : null,
                };
                (int, int, int, int) line = (50, 280, 720, 400), more = (180, 100, 230, 680), grayPart = (440, 320, 700, 560), ownPart = (100, 420, 680, 600), added = (300, 600, 460, 740);
                // 除外のある所から始める(控えが最初にできるのが除外のある手で、後から消す順。配る先が除外で決まる物を控えに入れると、ここで食い違う)。
                MaskSnapshot[] steps = {
                    Mask(Stripes(line, more, grayPart), null), Mask(Stripes(more), null), Mask(null, null), Mask(Stripes(line), null),
                    Mask(Stripes(line, more), Stripes(ownPart)), Mask(null, Stripes(ownPart)), Mask(null, null),
                    // 「ここも塗る」を足す・除外と重ねる・外す。
                    Mask(null, null, Stripes(added)), Mask(Stripes(line, more), null, Stripes(added, ownPart)), Mask(Stripes(line), null), Mask(null, null),
                };
                Color32[] Confirm(MaskSnapshot masks, SelectionCache full) {
                    var o = (Color32[])image.Clone();
                    PixelProcessor.ProcessPixelsArray(o, N, N, masks, zones, settings, default, selectionCache: full, sourcePixels: image);
                    return o;
                }
                Color32[] Drag(MaskSnapshot masks, SelectionCache full, SelectionCache proxy) {
                    fixed (Color32* source = image) {
                        var from = PixelProcessor.TryCreateProxyFromFull(source, N, N, in settings, masks, full, zones);
                        var o = (Color32[])small.Clone();
                        PixelProcessor.ProcessPixelsArray(o, pw, ph, masks, zones, settings, default, selectionCache: proxy, sourcePixels: small, proxyFrom: from);
                        return o;
                    }
                }
                using var full = new SelectionCache();
                using var proxy = new SelectionCache();
                Confirm(steps[0], full);
                int wrong = 0, changed = 0;
                Color32[] last = null;
                foreach (MaskSnapshot masks in steps) {
                    using var freshFull = new SelectionCache();
                    using var freshProxy = new SelectionCache();
                    Confirm(steps[0], freshFull);
                    Color32[] dragged = Drag(masks, full, proxy);
                    wrong += SamePixels(dragged, Drag(masks, freshFull, freshProxy)) ? 0 : 1;
                    // 同じ除外でもう 1 コマ(引き継いだ控えが、そのまま使える控えに育っていること)。
                    wrong += SamePixels(dragged, Drag(masks, full, proxy)) ? 0 : 1;
                    Color32[] confirmed = Confirm(masks, full);
                    using var none = new SelectionCache();
                    wrong += SamePixels(confirmed, Confirm(masks, none)) ? 0 : 1;
                    changed += last != null && !SamePixels(last, confirmed) ? 1 : 0;
                    last = confirmed;
                }
                check(changed >= 2, $"マスクだけの手({name}): 場面では、除外を変えると出力が変わる({changed})");
                check(wrong == 0, $"マスクだけの手({name}): 控えを引き継いでも、控えの無い状態から求めた出力と同じ(違う手 {wrong})");
                // 壁のあるゾーンでも、含めるマスクだけが変わった手(1 つ)は引き継ぐ。
                check(wall ? full.StatsHits <= 1 && proxy.StatsHits <= 1 : full.StatsHits >= steps.Length - 1 && proxy.StatsHits >= steps.Length - 1,
                    $"マスクだけの手({name}): {(wall ? "壁のあるゾーンは、除外が変わったら引き継がない" : "選択と統計の控えを引き継ぐ")}(確定 {full.StatsHits}・操作中 {proxy.StatsHits})");
            }

            static bool SamePixels(Color32[] a, Color32[] b) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(b.AsSpan()));
        }

        // 操作中のコマの色が、確定の絵を縮めた色と揃うこと。
        // 「細かい柄」= 縮めた 1 画素の中に、塗る白い糸と塗らない色の糸が混ざる(強さは塗る割合なので、1 に固めると柄まで塗りつぶされる)。
        // 色は縮めた後の混ざった色から塗るので、柄の所はぴったりにはならない。「ここも塗る」= 布から明るい所まで広く足しても、暗い布の色の基準は変わらない(足した画素は、統計の後で足す)。
        private static unsafe void CheckDragMatchesConfirm(Action<bool, string> check) {
            const int N = 2048;
            foreach (string scene in new[] { "細かい柄", "ここも塗る" }) {
                bool woven = scene == "細かい柄";
                var image = new Color32[N * N];
                for (int i = 0; i < image.Length; i++) {
                    int x = i % N, y = i / N;
                    bool cloth = x >= 100 && x < 1300 && y >= 100 && y < 1900, other = x >= 1400 && x < 1950 && y >= 100 && y < 1900;
                    byte level = (byte)(woven ? 238 + 12 * (y - 100) / 1800 : 38 + 30 * (y - 100) / 1800);
                    image[i] = woven && cloth && y >= 1100 && x / 2 % 2 == 0 ? new Color32(214, 120, 62, 255)
                        : cloth ? new Color32(level, level, level, 255)
                        : other ? (woven ? new Color32(60, 90, 160, 255) : new Color32(232, 230, 226, 255)) : new Color32(20, 120, 40, 255);
                }
                ColorZone zone = PressAt(image, N, N, 700, 500);
                zone.EnsureId();
                zone.targetColor = new Color(0.9f, 0.2f, 0.4f, 1f);
                NativeBitMask added = null;
                if (!woven) {
                    added = NativeBitMask.Allocate(N, N);
                    for (int i = 0; i < image.Length; i++) {
                        if (i % N >= 1200 && i % N < 1950 && i / N >= 100 && i / N < 1900) {
                            added.Set(i, true);
                        }
                    }
                }
                var masks = new MaskSnapshot { width = N, height = N, zoneIncludes = added != null ? new Dictionary<string, NativeBitMask> { [zone.id] = added } : null };
                var zones = new List<ColorZone> { zone };
                var settings = new SettingsCfg().ToRecolorSettings();
                PixelProcessor.ComputeFitSize(N, N, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float scale);
                Color32[] small = PixelProcessor.BoxDownsample(image, N, N, pw, ph, scale), dragged = (Color32[])small.Clone(), confirmed = (Color32[])image.Clone();
                using var full = new SelectionCache();
                using var proxy = new SelectionCache();
                PixelProcessor.ProcessPixelsArray(confirmed, N, N, masks, zones, settings, default, selectionCache: full, sourcePixels: image);
                fixed (Color32* source = image) {
                    var from = PixelProcessor.TryCreateProxyFromFull(source, N, N, in settings, masks, full, zones);
                    PixelProcessor.ProcessPixelsArray(dragged, pw, ph, masks, zones, settings, default, selectionCache: proxy, sourcePixels: small, proxyFrom: from);
                }
                check(!proxy.HasScene(pw, ph), $"操作中と確定({scene}): 元の解像度の地図があるコマは、縮小した画像の地図を作らない(素材の色も元の解像度の地図から引く)");
                Color32[] want = PixelProcessor.BoxDownsample(confirmed, N, N, pw, ph, scale);
                // 布の内側(縁から離れた所)だけを比べる。細かい柄の場面では、柄のある所。
                double off = 0, moved = 0;
                int count = 0;
                for (int y = (int)((woven ? 1150 : 150) * scale); y < (int)(1850 * scale); y++) {
                    for (int x = (int)(150 * scale); x < (int)(1150 * scale); x++) {
                        int i = y * pw + x;
                        off += Differ(dragged[i], want[i]);
                        moved += Differ(want[i], small[i]);
                        count++;
                    }
                }
                check(moved / count > 20, $"操作中と確定({scene}): 場面では、布が塗られる(元から {moved / count:0.0} 階調)");
                check(off / count < (woven ? 40 : 4), $"操作中と確定({scene}): 操作中のコマの色が、確定の絵を縮めた色と揃う(平均 {off / count:0.0} 階調)");
            }

            static int Differ(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
        }

        // 余白の印は、押した所が余白のときだけ外す。クリックの場所の無いゾーン(色の欄で選んだ・プリセット)では、余白として扱う(白へ消える色を、余白の先の部品へ広げない)。
        private static unsafe void CheckMarginOfZone(Action<bool, string> check) {
            const int N = 96;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                px[i] = x >= 20 && x < 70 && y >= 20 && y < 70 ? new Color32(190, 60, 60, 255) : new Color32(255, 255, 255, 255);
            }
            fixed (Color32* p = px) {
                using (var scene = new PixelProcessor.MaterialScene(p, N, N)) {
                    ColorZone cloth = PressAt(px, N, N, 40, 40), margin = PressAt(px, N, N, 5, 5), unplaced = PressAt(px, N, N, 40, 40);
                    unplaced.sampleUV = new Vector2(-1f, -1f);
                    check(scene.ChooseRegions("cloth", cloth).Margin != null && scene.ChooseRegions("margin", margin).Margin == null && scene.ChooseRegions("unplaced", unplaced).Margin != null,
                        "余白の印: 布を押したときと、場所の無いゾーンでは余白として扱い、余白を押したときだけ、ふつうの素材として扱う");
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
                    int[] unit = map.Faces.RefineFaces(every);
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
