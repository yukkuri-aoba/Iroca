// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// --regionselftest のうち、押した布と同じ色の台紙(部品の後ろに見える、何も描いていない面。RegionMap.Sheet)を塗らない段の契約。
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        // 白い台紙の上の、白い布。輪郭の大半は目に見える境で終わるが、下の辺の一部(FadeX0〜FadeX1)だけは、台紙の白へ 1 階調ずつ消える。布の中には、台紙とちょうど同じ白の広い所(Glare)と、
        // 台紙の見える丸い穴(首の穴)がある。右には、左の縁だけが台紙へぼけた紺の部品。k は大きさの倍率(1 = 512 画素)。
        private sealed class ClothOnSheet {
            public const int Size = 512, FadeX0 = 218, FadeX1 = 242;
            public readonly int N;
            public readonly Color32[] Px;
            private readonly int _k;

            /// <summary>tones = 台紙の色(2 色なら、4 つに分けた市松に塗る)。flat = 布を、1 色で平らに塗り、輪郭を黒い線にする。</summary>
            public ClothOnSheet(int k, byte[] tones, bool flat = false) {
                _k = k;
                N = Size * k;
                Px = new Color32[N * N];
                for (int i = 0; i < Px.Length; i++) {
                    float x = (i % N + 0.5f) / k, y = (i / N + 0.5f) / k;
                    byte tone = tones[(x < Size / 2 ? 0 : 1) + (y < Size / 2 ? 0 : 1) & tones.Length - 1];
                    Px[i] = Color32.Lerp(new Color32(34, 44, 82, 255), new Color32(tone, tone, tone, 255), InNavy(x, y));
                    float rim = Rim(x, y), hole = Hole(x, y);
                    if (rim < 0f || hole < 0f) {
                        continue;
                    }
                    if (hole < 3f || (flat && rim < 3f)) {
                        Px[i] = new Color32(60, 60, 70, 255);
                    } else {
                        byte level = flat ? tone : Level(x, y, tone, i % N, i / N);
                        Px[i] = new Color32(level, level, level, 255);
                    }
                }
            }

            // 布の縁から内側への距離(外は負)・首の穴の縁から外側への距離(穴の中は負)。
            private static float Rim(float x, float y) => Math.Min(Math.Min(x - 100f, 360f - x), Math.Min(y - 100f, 420f - y));
            private static float Hole(float x, float y) => Away(x, y, 230f, 150f) - 22f;
            private static float Away(float x, float y, float cx, float cy) => Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
            private static float InNavy(float x, float y) => y < 100f || y >= 420f || x >= 480f ? 1f : Mathf.Clamp01((412f - x) / 12f);

            // 布の明るさ: 波のしわ。縁の近くは陰で暗い。Glare のまわりと、下の辺の消えていく所は、台紙の色へ近づく。1 階調の織り目で、広い 1 色の塊にはならない。
            private static byte Level(float x, float y, byte tone, int px, int py) {
                float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                float rim = FadesAt(x) ? Math.Min(Math.Min(x - 100f, 360f - x), y - 100f) : Rim(x, y);
                float shade = Math.Max(fold, Mathf.Clamp01((24f - rim) / 16f)) * Mathf.Clamp01((Away(x, y, 230f, 290f) - 45f) / 40f);
                float melt = FadesAt(x) ? Mathf.Clamp01((420f - y) / 60f) : 1f;
                float level = tone - 40f * shade * melt;
                return (byte)Mathf.Clamp(Mathf.RoundToInt(level) - (shade * melt > 0.1f && (px * 7 + py * 13) % 3 == 0 ? 1 : 0), 0, 255);
            }

            private static bool FadesAt(float x) => x >= FadeX0 && x < FadeX1;

            public ColorZone Press(float x, float y) => PressAt(Px, N, N, (int)(x * _k), (int)(y * _k));

            /// <summary>塗った絵 painted の点検: 台紙(どの部品からも 4 画素より離れた所)と首の穴の中で変わった画素の数・布の内側(消えていく所を除く)で変わらなかった画素の割合・紺の部品のぼけで変わった画素の数。</summary>
            public (int sheet, int hole, double missed, int blur) Look(Color32[] painted) {
                int sheet = 0, hole = 0, missed = 0, cloth = 0, blur = 0;
                for (int i = 0; i < painted.Length; i++) {
                    float x = (i % N + 0.5f) / _k, y = (i / N + 0.5f) / _k, rim = Rim(x, y);
                    int moved = Math.Max(Math.Abs(painted[i].r - Px[i].r), Math.Max(Math.Abs(painted[i].g - Px[i].g), Math.Abs(painted[i].b - Px[i].b)));
                    if (rim > 3f && Hole(x, y) > 6f && !(FadesAt(x) && y > 350f)) {
                        cloth++;
                        missed += moved <= 8 ? 1 : 0;
                    } else if (Hole(x, y) < -3f) {
                        hole += moved > 0 ? 1 : 0;
                    } else if (rim < -4f && InNavy(x, y) >= 1f && (y < 96f || y >= 424f || x < 396f || x >= 484f)) {
                        sheet += moved > 0 ? 1 : 0;
                    } else if (rim < -4f && y >= 104f && y < 416f && x >= 400f && x < 476f) {
                        blur += moved > 8 ? 1 : 0;
                    }
                }
                return (sheet, hole, missed / (double)cloth, blur);
            }
        }

        private static unsafe void CheckSheet(Action<bool, string> check) {
            CheckBorderCut(check);
            foreach ((string scene, byte[] tones) in new[] { ("白い台紙", new byte[] { 255 }), ("2 色の台紙", new byte[] { 255, 247 }), ("黒い台紙", new byte[] { 48 }) }) {
                var art = new ClothOnSheet(1, tones);
                foreach ((string at, float x, float y) in new[] { ("陰", 150f, 250f), ("台紙と同じ明るさの所のそば", 230f, 350f) }) {
                    Color32[] painted = PaintByMaterial(art.Px, art.N, art.N, art.Press(x, y));
                    var seen = art.Look(painted);
                    check(seen.sheet == 0 && seen.hole == 0, $"布と同じ色の台紙({scene}・押した所は{at}): 台紙も、布の穴から見える台紙も塗らない(変わった画素 {seen.sheet}・穴 {seen.hole})");
                    check(seen.missed <= 0.01, $"布と同じ色の台紙({scene}・押した所は{at}): 布は、台紙と同じ明るさの所も塗る(塗り残し {seen.missed:P2})");
                    check(seen.blur == 0, $"布と同じ色の台紙({scene}・押した所は{at}): 押していない部品の、台紙へのぼけは塗らない(変わった画素 {seen.blur})");
                    int seenPixels = 0, left = 0;
                    for (int y1 = 350; y1 < 420; y1++) {
                        for (int x1 = ClothOnSheet.FadeX0 + 4; x1 < ClothOnSheet.FadeX1 - 4; x1++) {
                            int i = y1 * art.N + x1;
                            bool visible = tones.All(tone => Math.Abs(art.Px[i].r - tone) >= 10);
                            seenPixels += visible ? 1 : 0;
                            left += visible && painted[i].Equals(art.Px[i]) ? 1 : 0;
                        }
                    }
                    check(seenPixels > 200 && left <= seenPixels / 100, $"布と同じ色の台紙({scene}・押した所は{at}): 台紙へ消えていく所も、布と見える所までは塗る(塗り残し {left} / {seenPixels})");
                }
                foreach (float share in new[] { 0.5f, 1.5f, 2f }) {
                    ColorZone zone = art.Press(150f, 250f);
                    zone.tolerance *= share;
                    var seen = art.Look(PaintByMaterial(art.Px, art.N, art.N, zone));
                    check(seen.sheet == 0 && seen.hole == 0, $"布と同じ色の台紙({scene}): 許容範囲を {share} 倍にしても、台紙は塗らない(変わった画素 {seen.sheet}・穴 {seen.hole})");
                }
            }
            CheckGapInOutline(check);
            CheckClothInsideLine(check);
            CheckFaintOnSheet(check);
            CheckBlurOnSheet(check);
            CheckSheetTurned(check);
            CheckClothInsideMarks(check);
            CheckSheetLeftAlone(check);
            CheckSheetOfOtherStyles(check);
            CheckTwoToneSheet(check);
            CheckBlankMiddleOfCloth(check);
            CheckSheetLostByClosing(check);
            CheckSheetWhileDragging(check);
            CheckClothArea(check);
            CheckPadding(check);
            CheckSameGrayAcrossParts(check);
            CheckPartsOffSheet(check);
            CheckBrightMiddleOfCuff(check);
            CheckSheetToneInCloth(check);
            CheckSkinBetweenOtherParts(check, wide: true);
            CheckSkinBetweenOtherParts(check, wide: false);
        }

        // 白い台紙の上の、淡い線で囲んで描いた白い束。束の中は台紙とちょうど同じ白で、下へ行くほど灰色になる。線には小さな切れ目があり、中は外の台紙とつながっている。
        // 人は線をつないで見るので、束の中は塗る。線の太さ・濃さ・傾き・切れ目の長さを振る。同じ絵にある、輪になっていないひもの横と、ひもの輪の中は、台紙なので塗らない。
        private static void CheckClothInsideLine(Action<bool, string> check) {
            const int N = 1024, Sheet = 255;
            Color32[] Draw(float thick, int depth, int gap, float angle) {
                float cos = Mathf.Cos(angle * Mathf.Deg2Rad), sin = Mathf.Sin(angle * Mathf.Deg2Rad);
                return Enumerable.Range(0, N * N).Select(i => {
                    int x = i % N, y = i / N, grain = (x * 7 + y * 13) % 5;
                    float u = (x - 300) * cos + (y - 420) * sin, v = (y - 420) * cos - (x - 300) * sin, edge = Math.Min(70f - Math.Abs(u), 260f - Math.Abs(v));
                    float value = Sheet;
                    if (edge >= 0f) {
                        float gray = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((v + 20f) / 220f)) * 110f;
                        bool open = u < 0f && Math.Abs(v + 120f) < gap * 0.5f && edge < thick;
                        value = Sheet - (edge < thick && !open ? Math.Max(gray, depth + grain) : gray);
                    } else if (x >= 560 && x < 940 && y >= 120 && y < 620) {
                        value = 246 - 34f * (0.5f + 0.5f * Mathf.Sin((x + 30f * Mathf.Sin(y / 70f)) / 26f)) - grain;
                    } else if (Ring(x, y, 250f, 880f, 60f) < 2.5f || (Ring(x, y, 720f, 840f, 90f) < 2.5f && y < 850)) {
                        value = 224 - grain;
                    }
                    byte tone = (byte)Mathf.RoundToInt(value);
                    return new Color32(tone, tone, tone, 255);
                }).ToArray();
            }
            float Ring(int x, int y, float cx, float cy, float radius) => Math.Abs(Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) - radius);
            foreach ((float thick, int depth, int gap, float angle) in new[] { (2f, 20, 1, 0f), (3f, 8, 2, 20f), (6f, 20, 2, 0f), (6f, 20, 2, 35f), (6f, 60, 6, 45f), (7f, 14, 4, 70f), (5f, 20, 0, 15f) }) {
                Color32[] art = Draw(thick, depth, gap, angle), painted = PaintByMaterial(art, N, N, PressAt(art, N, N, 700, 300));
                float cos = Mathf.Cos(angle * Mathf.Deg2Rad), sin = Mathf.Sin(angle * Mathf.Deg2Rad);
                int inside = 0, left = 0, sheet = 0;
                for (int i = 0; i < art.Length; i++) {
                    int x = i % N, y = i / N;
                    float u = (x - 300) * cos + (y - 420) * sin, v = (y - 420) * cos - (x - 300) * sin, edge = Math.Min(70f - Math.Abs(u), 260f - Math.Abs(v));
                    bool same = painted[i].Equals(art[i]);
                    if (edge > thick + 1f && v < 0f) {
                        inside++;
                        left += same ? 1 : 0;
                    } else if (edge < -12f && !(x >= 548 && x < 952 && y >= 108 && y < 632) && Ring(x, y, 250f, 880f, 60f) > 15f && Ring(x, y, 720f, 840f, 90f) > 15f) {
                        sheet += same ? 0 : 1;
                    }
                }
                check(left <= inside / 200 && sheet == 0, $"淡い線で囲まれた、台紙と同じ白の束(線の太さ {thick}・濃さ {depth}・切れ目 {gap}・傾き {angle} 度): 束の中は塗り、台紙とひもの輪の中は塗らない(塗り残し {left} / {inside}・変わった台紙 {sheet})");
            }
            // 左右・上下に反転しても、同じ所を塗る。
            Color32[] source = Draw(6f, 20, 2, 35f), plain = PaintByMaterial(source, N, N, PressAt(source, N, N, 700, 300));
            foreach ((bool acrossX, bool acrossY) in new[] { (true, false), (false, true), (true, true) }) {
                int To(int i) => (acrossY ? N - 1 - i / N : i / N) * N + (acrossX ? N - 1 - i % N : i % N);
                Color32[] turned = Enumerable.Range(0, N * N).Select(i => source[To(i)]).ToArray(), result = PaintByMaterial(turned, N, N, PressAt(turned, N, N, acrossX ? N - 1 - 700 : 700, acrossY ? N - 1 - 300 : 300));
                int differ = Enumerable.Range(0, N * N).Count(i => !result[i].Equals(plain[To(i)]));
                check(differ == 0, $"淡い線で囲まれた束: 絵を反転しても同じ所を塗る(左右 {acrossX}・上下 {acrossY}・違う画素 {differ})");
            }
        }

        // 白い台紙の上の、織り目のある白い布(押す)と、同じ色合いの脚。脚の輪郭には陰が付いているが、上の辺の真ん中(open 画素)だけは輪郭が無く、台紙とちょうど同じ色の中身が、そのまま台紙へ続いている。
        // 切れ目が短ければ、人が輪郭をつないで見るのと同じ所(上の辺)で切れて、脚は中まで塗り、台紙は塗らない。脚の陰がちょうど台紙の色を通る細い筋も、塗り残さない。
        // 上の辺の全部が開いていたら、どこまでが脚かは絵に描かれていないので、塗り残さないように台紙ごと塗る。
        private static void CheckGapInOutline(Action<bool, string> check) {
            const int N = 512, X0 = 40, X1 = 170, Y0 = 80, Y1 = 440;
            foreach ((byte tone, int open) in new[] { ((byte)255, 30), ((byte)60, 30), ((byte)255, X1 - X0) }) {
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N, level = tone;
                    if (x >= 210 && x < 490 && y >= Y0 && y < Y1) {
                        float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                        level = tone - Mathf.RoundToInt(36f * fold) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0);
                    } else if (x >= X0 && x < X1 && y >= Y0 && y < Y1) {
                        int rim = Math.Min(Math.Min(x - X0, X1 - 1 - x), Math.Min(Y1 - 1 - y, Math.Abs(2 * x + 1 - X0 - X1) < open ? N : y - Y0));
                        level = tone - Math.Max(0, 14 - rim / 2) + (y >= 200 && y < 230 ? Math.Min(2, Math.Min(y - 200, 229 - y) / 4) - 1 : 0);
                    }
                    level = Mathf.Clamp(level, 0, 255);
                    px[i] = new Color32((byte)level, (byte)level, (byte)level, 255);
                }
                Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 350, 260));
                int sheet = 0, left = 0, leg = 0;
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    bool moved = !painted[i].Equals(px[i]);
                    if (x >= X0 + 2 && x < X1 - 2 && y >= Y0 + 12 && y < Y1 - 2) {
                        leg++;
                        left += moved ? 0 : 1;
                    } else if (x < X0 - 4 || (x >= X1 + 4 && x < 206) || x >= 494 || y < Y0 - 12 || y >= Y1 + 4) {
                        sheet += moved ? 1 : 0;
                    }
                }
                bool closed = open < X1 - X0;
                check(sheet == 0 == closed, $"輪郭の切れた脚(台紙 {tone}・切れ目 {open} 画素): {(closed ? "台紙は塗らない" : "どこまでが脚かが描かれていないので、台紙ごと塗る")}(変わった画素 {sheet})");
                check(left <= (closed ? leg / 100 : 0), $"輪郭の切れた脚(台紙 {tone}・切れ目 {open} 画素): 台紙とちょうど同じ色の中身も塗る(塗り残し {left} / {leg})");
            }
        }

        // 白い台紙の上の、織り目のある白い布(押す)と、台紙より 3 階調だけ暗い平らな帯(目にはほとんど見えないが、輪郭のある布)と、紺の部品のまわりの、台紙からなだらかに始まって部品の際では目に見える濃さになるにじみ。帯は塗り、にじみは塗らない。
        private static void CheckFaintOnSheet(Action<bool, string> check) {
            foreach (bool smooth in new[] { false, true }) {
                CheckFaintOnSheet(check, smooth);
            }
        }

        // smooth = 紺の部品とにじみの間に、2 つの色の混ざった細い縁(アンチエイリアス)をはさむ。
        private static void CheckFaintOnSheet(Action<bool, string> check, bool smooth) {
            const int N = 512;
            var px = new Color32[N * N];
            float Haze(int x, int y) => Mathf.Sqrt((x - 410f) * (x - 410f) + (y - 330f) * (y - 330f)) - 60f;    // 紺の円の縁から外への距離
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                float haze = Haze(x, y);
                int level = 255 - (haze < 20f ? Mathf.RoundToInt(50f * (20f - Math.Max(haze, 0f)) * (20f - Math.Max(haze, 0f)) / 400f) : 0);
                if (x >= 60 && x < 260 && y >= 60 && y < 460) {
                    float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                    level = 255 - Mathf.RoundToInt(36f * fold) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0);
                } else if (x >= 300 && x < 480 && y >= 60 && y < 90) {
                    level = 252;
                } else if (x >= 290 && x < 500 && y >= 120 && y < 170) {
                    level = 40;     // 輪郭のはっきりした黒い部品
                }
                var around = new Color32((byte)level, (byte)level, (byte)level, 255);
                px[i] = haze < 0f ? new Color32(34, 44, 82, 255) : smooth && haze < 2f ? Color32.Lerp(new Color32(34, 44, 82, 255), around, haze < 1f ? 0.5f : 0.85f) : around;
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 160, 260));
            int left = 0, smeared = 0, sheet = 0;
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool moved = !painted[i].Equals(px[i]);
                left += x >= 301 && x < 479 && y >= 61 && y < 89 && !moved ? 1 : 0;
                smeared += Haze(x, y) > 2f && Haze(x, y) < 20f && moved ? 1 : 0;
                sheet += px[i].r == 255 && x >= 264 && y >= 94 && Haze(x, y) > 24f && (y < 116 || y >= 174) && moved ? 1 : 0;
            }
            string edge = smooth ? "縁のなめらかな部品" : "縁のくっきりした部品";
            check(left == 0, $"台紙より 3 階調だけ暗い帯({edge}のある絵): 輪郭があるので、布として塗る(塗り残し {left})");
            check(smeared == 0 && sheet == 0, $"塗らない部品のまわりの、輪郭の無いにじみ({edge}): 塗らない(変わった画素 {smeared}・台紙 {sheet})");
        }

        // 暗い台紙の上の、織り目のある暗い布(押す)と、縁が 60 画素ほどの幅で台紙へなだらかに消える淡い桃色の部品。ぼけの、台紙に近い暗い所は、布の陰と同じ色を通るが、桃色の部品の縁なので塗らない(塗ると、部品のまわりに色の輪ができる)。
        private static void CheckBlurOnSheet(Action<bool, string> check) {
            const int N = 512;
            Color32 ground = new Color32(67, 65, 74, 255), pink = new Color32(237, 218, 236, 255);
            var px = new Color32[N * N];
            float Inside(int x, int y) => Math.Min(Math.Min(x - 262, 501 - x), Math.Min(y - 60, 449 - y));     // 桃色の部品の、ぼけ始める所から内側への距離
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                px[i] = ground;
                if (x >= 40 && x < 250 && y >= 60 && y < 460) {
                    float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                    px[i] = Color32.Lerp(ground, new Color32(24, 23, 28, 255), fold);
                    px[i].b = (byte)(px[i].b + ((x * 7 + y * 13) % 3 == 0 ? 1 : 0));
                } else if (Inside(x, y) > 0f) {
                    float t = Mathf.Clamp01(Inside(x, y) / 60f);
                    px[i] = Color32.Lerp(ground, pink, t * t * t * (t * (6f * t - 15f) + 10f));
                }
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 145, 260));
            int ring = 0, sheet = 0;
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool moved = !painted[i].Equals(px[i]);
                ring += Inside(x, y) > 0f && moved ? 1 : 0;
                sheet += (x >= 254 || y < 56 || y >= 464) && Inside(x, y) < -2f && moved ? 1 : 0;
            }
            check(painted[260 * N + 145].r != px[260 * N + 145].r && sheet == 0, $"台紙へぼけた淡い部品: 布は塗り、台紙は塗らない(変わった台紙の画素 {sheet})");
            check(ring == 0, $"台紙へぼけた淡い部品: 布の陰と同じ色を通る、ぼけの途中は塗らない(変わった画素 {ring})");
        }

        // 台紙を分けた地図でも、上下・左右を反転した絵の結果は、反転する前の結果を反転した物とちょうど同じ。
        private static void CheckSheetTurned(Action<bool, string> check) {
            var art = new ClothOnSheet(1, new byte[] { 255 });
            Color32[] painted = PaintByMaterial(art.Px, art.N, art.N, art.Press(150f, 250f));
            for (int t = 1; t < 4; t++) {
                int x = (t & 2) != 0 ? art.N - 1 - 150 : 150, y = (t & 1) != 0 ? art.N - 1 - 250 : 250;
                Color32[] turned = FlipOrient(art.Px, art.N, art.N, t);
                Color32[] back = FlipOrient(PaintByMaterial(turned, art.N, art.N, PressAt(turned, art.N, art.N, x, y)), art.N, art.N, t);
                int differ = back.Where((c, i) => !c.Equals(painted[i])).Count();
                check(differ == 0, $"布と同じ色の台紙: 絵の向き({t})を変えても、塗った結果は同じ(違う画素 {differ})");
            }
        }

        // 台紙を分けるのは、分けないと台紙を塗ってしまう押し方のときだけ。台紙そのものを押したとき・ほかの色の部品を押したとき・平塗りの布が台紙とちょうど同じ色のときは、分ける前の地図のまま。
        private static unsafe void CheckSheetLeftAlone(Action<bool, string> check) {
            var art = new ClothOnSheet(1, new byte[] { 255 });
            int hazed = art.Look(PaintByMaterial(art.Px, art.N, art.N, art.Press(401f, 250f))).sheet;
            check(hazed > 1000, $"布と同じ色の台紙: 台紙の側に付く所(ほかの部品のぼけの、台紙に近い所)を押したら、台紙を押したのと同じに、台紙を塗る(塗った台紙 {hazed})");
            ColorZone cloth = art.Press(150f, 250f), added = art.Press(150f, 250f);
            added.extraSamples = new List<Color> { Color.white };
            fixed (Color32* p = art.Px) {
                using var scene = new PixelProcessor.MaterialScene(p, art.N, art.N);
                bool stopped = false;
                try {
                    scene.For(cloth, p, default, new System.Threading.CancellationToken(canceled: true));
                } catch (OperationCanceledException) {
                    stopped = true;
                }
                check(stopped, "布と同じ色の台紙: 取り消された処理は、分けた地図を作らない(原本が替わった後の地図に、古い画素から作った物を残さない)");
                check(scene.For(cloth, p, default, default) != scene && scene.For(art.Press(150f, 250f), p, default, default) == scene.For(cloth, p, default, default), "布と同じ色の台紙: 布を押したゾーンだけが、台紙を分けた地図を使う(作るのは 1 度だけ)");
                check(scene.For(art.Press(5f, 5f), p, default, default) == scene, "布と同じ色の台紙: 台紙そのものを押したら、台紙も塗る(地図を替えない)");
                check(scene.For(art.Press(450f, 250f), p, default, default) == scene, "布と同じ色の台紙: ほかの色の部品を押したときは、地図を替えない");
                check(scene.For(added, p, default, default) == scene, "布と同じ色の台紙: 台紙の色もゾーンに足してあるときは、台紙も塗る(地図を替えない)");
            }
            Color32[] ground = PaintByMaterial(art.Px, art.N, art.N, art.Press(5f, 5f));
            check(ground[5 * art.N + 5].r < 200, $"布と同じ色の台紙: 台紙を押すと、台紙が塗られる({ground[5 * art.N + 5].r})");
            var plain = new ClothOnSheet(1, new byte[] { 255 }, flat: true);
            fixed (Color32* p = plain.Px) {
                using var scene = new PixelProcessor.MaterialScene(p, plain.N, plain.N);
                check(scene.Regions.Sheet != null && scene.For(plain.Press(150f, 250f), p, default, default) == scene, "平塗りの布と同じ色の台紙: 平らなことは台紙の証拠にならないので、地図を替えない");
            }
        }

        // 台紙を分けてよいかを、絵の描き方で決める所。なめらかな陰の付いた肌は、同じ系統の色の台紙と、輪郭で分ける(1 階調ずつの帯が広いだけで、平塗りではない)。
        // 次の 3 つは、台紙ごと塗る: 地も柄も、くっきり塗り分けた 1 色の面の絵(着物)・地の色の上に陰をぼかして描いた絵(毛並み)・塗る所のほとんどが、台紙とちょうど同じ色の細かいすき間。
        private static unsafe void CheckSheetOfOtherStyles(Action<bool, string> check) {
            const int N = 512;
            Color32 skinSheet = new Color32(246, 217, 201, 255), skin = new Color32(250, 234, 221, 255);
            float Away(int x, int y, float cx, float cy) => Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
            Color32[] Draw(Func<int, int, Color32> at) => Enumerable.Range(0, N * N).Select(i => at(i % N, i / N)).ToArray();
            bool Apart(Color32[] px, int x, int y, out bool found) {
                fixed (Color32* p = px) {
                    using var scene = new PixelProcessor.MaterialScene(p, N, N);
                    found = scene.Regions.Sheet != null;
                    bool apart = scene.For(PressAt(px, N, N, x, y), p, default, default) != scene;
                    bool held = typeof(PixelProcessor.MaterialScene).GetField("_apart", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(scene) != null;
                    check(held == apart, "台紙ごと塗ると決めた絵: 作ってみた、台紙を分けた地図を持ち続けない");
                    return apart;
                }
            }
            Color32[] face = Draw((x, y) => Away(x, y, 256f, 256f) >= 210f ? skinSheet : Color32.Lerp(skin, new Color32(248, 226, 212, 255), Mathf.Clamp01((Away(x, y, 256f, 220f) - 90f) / 150f)));
            Color32[] painted = PaintByMaterial(face, N, N, PressAt(face, N, N, 256, 200));
            int sheet = 0, left = 0;
            for (int i = 0; i < face.Length; i++) {
                float away = Away(i % N, i / N, 256f, 256f);
                sheet += away > 213f && !painted[i].Equals(face[i]) ? 1 : 0;
                left += away < 207f && painted[i].Equals(face[i]) ? 1 : 0;
            }
            check(sheet == 0 && left == 0, $"なめらかな陰の肌と、同じ系統の色の台紙: 輪郭が見えるので、肌だけを塗る(変わった台紙 {sheet}・塗り残し {left})");

            Color32 ground = new Color32(243, 224, 243, 255), fold = new Color32(221, 190, 221, 255), petal = new Color32(230, 170, 215, 255);
            Color32[] kimono = Draw((x, y) => x >= 60 && x < 260 && y >= 80 && y < 440 && x - 60 < (y - 80) ? fold : x >= 300 && x % 60 < 22 && y % 60 < 22 ? petal : ground);
            check(!Apart(kimono, 90, 380, out bool found) && found, "くっきり塗り分けた平塗りの絵: 地は布の地かもしれないので、台紙ごと塗る");

            Color32 fur = new Color32(186, 122, 59, 255), dark = new Color32(150, 88, 36, 255), cream = new Color32(252, 224, 186, 255);
            Color32[] brushed = Draw((x, y) => x >= 290 && x < 482 && (x - 290) % 48 < 32 && y >= 60 && y < 450 ? cream : Color32.Lerp(dark, fur, Mathf.SmoothStep(0f, 1f, Math.Min(Away(x, y, 160f, 150f), Away(x, y, 160f, 370f)) / 95f)));
            check(!Apart(brushed, 160, 150, out found) && found, "地の色の上に陰をぼかして描いた絵: 陰に輪郭が無いので、台紙ごと塗る");

            Color32 slate = new Color32(53, 66, 75, 255), strand = new Color32(53, 60, 68, 255), white = new Color32(250, 248, 246, 255);
            Color32[] gaps = Draw((x, y) => x >= 40 && x < 240 && y >= 40 && y < 440 ? (x - 40) % 20 >= 7 && (x - 40) % 20 < 14 && (y - 40) % 20 >= 7 && (y - 40) % 20 < 14 ? slate : white : x >= 300 && x < 360 && y >= 200 && y < 300 ? strand : slate);
            check(!Apart(gaps, 330, 250, out found) && found, "塗る所のほとんどが、台紙とちょうど同じ色の細かいすき間: 台紙を押したのと変わらないので、台紙ごと塗る");

            // 次の 3 つは、押した色の布の形が台紙の上に見えないので、どこまでが布かを決めずに、台紙ごと塗る。どれも、平塗りの絵とみなされないように、陰を付けてある。
            Color32 Shade(Color32 c, int x, int y, float depth) {
                int d = Mathf.RoundToInt(depth * (0.5f + 0.5f * Mathf.Sin((x + 11f * Mathf.Sin(y / 23f)) / 9f))) + (x * 7 + y * 13) % 3;
                return new Color32((byte)Math.Max(0, c.r - d), (byte)Math.Max(0, c.g - d), (byte)Math.Max(0, c.b - d), 255);
            }
            Color32 rose = new Color32(238, 202, 196, 255), thread = new Color32(214, 160, 152, 255), shadow = new Color32(205, 165, 160, 255);
            Color32[] embroidered = Draw((x, y) => x >= 250 && y >= 30 && y < 480 && (x + y / 9) % 24 < 3 ? thread : Color32.Lerp(shadow, rose, Mathf.Clamp01((Away(x, y, 120f, 250f) - 60f) / 24f)));
            check(!Apart(embroidered, 120, 250, out found) && found, "台紙と同じ色の地に、刺しゅうの線とぼけた影だけがある絵: 面の形の布が見えないので、台紙ごと塗る");

            Color32 black = new Color32(0, 0, 0, 255), rim = new Color32(13, 13, 13, 255);
            bool InTile(int x, int y) => x >= 70 && y >= 70 && x < 490 && y < 490 && x / 70 % 2 == 0 && y / 70 % 2 == 0;
            Color32[] tiles = Draw((x, y) => !InTile(x, y) ? black : x % 70 < 7 ? Shade(rim, x, y, 2f) : white);
            check(!Apart(tiles, 143, 175, out found) && found, "黒い地に並んだ白い四角の、片側の暗い縁を押した絵: 縁はほかの色の物の一部で、黒い布の形は見えないので、台紙ごと塗る");

            Color32 night = new Color32(37, 37, 34, 255), gold = new Color32(196, 150, 70, 255), sash = new Color32(30, 30, 28, 255), frame = new Color32(6, 6, 6, 255);
            bool InSash(int x, int y, int inset) => x >= 30 + inset && x < 200 - inset && y >= 200 + inset && y < 290 - inset;
            Color32[] dragon = Draw((x, y) => InSash(x, y, 0) ? (InSash(x, y, 4) ? Shade(sash, x, y, 12f) : frame) : x >= 240 && x < 480 && y >= 40 && y < 480 && Away(x % 40, y % 40, 20f, 20f) is > 10f and < 17f ? gold : night);
            check(!Apart(dragon, 110, 245, out found) && found, "刺しゅうの輪の中に、台紙とちょうど同じ色の面がいくつも見える絵: 台紙の色は布の地でもあるので、台紙ごと塗る");

            // 反対に、柄のすき間の色を押しても、柄の載った物の形が台紙の上に見えていれば、台紙は塗らない。
            Color32 light = new Color32(240, 241, 244, 255), stripe = new Color32(92, 104, 98, 255), paper = new Color32(255, 255, 255, 255);
            Color32[] plaid = Draw((x, y) => Away(x, y, 256f, 256f) >= 170f ? paper : x % 14 < 6 || y % 14 < 6 ? Shade(stripe, x, y, 14f) : Shade(light, x, y, 16f));
            check(Apart(plaid, 262, 262, out found) && found, "台紙と近い色と、濃い色の格子柄の丸: 丸の形が見えるので、台紙は塗らない");
        }

        // 白(255)と、少し暗い白(247)の 2 色で、4 つに分けた市松に塗り分けた台紙。境目には 1 画素のなめらかな縁があり、布の右には、もう 1 色の小さな切れ端(広い塊の下限に届かない)がある。
        // 縁に沿った細い線も、切れ端も塗らない。
        private static void CheckTwoToneSheet(Action<bool, string> check) {
            const int N = 512;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                int level = x == 256 || y == 256 ? 251 : x < 256 == y < 256 ? 247 : 255;
                if (x >= 60 && x < 240 && y >= 60 && y < 460) {
                    float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                    level = 255 - Mathf.RoundToInt(44f * fold) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0);
                } else if (x >= 240 && x < 246 && y >= 380 && y < 387) {
                    level = 247;
                } else if (y >= 480 && x >= 100 && x < 400) {
                    level = 60;      // 台紙の輪郭が目に見えるように、ほかの部品
                }
                px[i] = new Color32((byte)level, (byte)level, (byte)level, 255);
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 150, 260));
            int edge = 0, piece = 0, left = 0;
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool moved = !painted[i].Equals(px[i]);
                left += x >= 62 && x < 238 && y >= 62 && y < 458 && !moved ? 1 : 0;
                piece += x >= 242 && x < 246 && y >= 380 && y < 387 && moved ? 1 : 0;
                edge += (x >= 250 || y < 56 || (y >= 464 && y < 476)) && moved ? 1 : 0;
            }
            check(left == 0 && edge == 0, $"濃さの違う 2 色の台紙: 境目のなめらかな縁に、線を残さない(変わった台紙 {edge}・布の塗り残し {left})");
            check(piece == 0, $"濃さの違う 2 色の台紙: もう 1 色の小さな切れ端も塗らない(変わった画素 {piece})");
        }

        // 白い台紙の上の、真ん中が台紙とちょうど同じ白の布。上下は陰からなだらかに白くなり、左右は細い線で閉じている。線の一部は、目に見えないほど淡い。真ん中は布の中なので、塗り残さない。
        private static void CheckBlankMiddleOfCloth(Action<bool, string> check) {
            const int N = 512, X0 = 330, X1 = 400;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, level = 255;
                if (x >= 40 && x < 250 && y >= 60 && y < 460) {
                    float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                    level = 255 - Mathf.RoundToInt(36f * fold) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0);
                } else if (x >= X0 && x < X1 && y >= 100 && y < 420) {
                    level = 255 - Math.Max(0, Math.Abs(y - 260) - 80) / 3;
                    level = x > X0 && x < X1 - 1 ? level : y >= 256 && y < 264 ? 252 : Math.Min(level, 226);
                }
                px[i] = new Color32((byte)level, (byte)level, (byte)level, 255);
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 150, 260));
            int left = 0, sheet = 0;
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                bool moved = !painted[i].Equals(px[i]);
                left += x > X0 && x < X1 - 1 && y >= 102 && y < 418 && !moved ? 1 : 0;
                sheet += (x >= 254 && x < X0 - 4 || x >= X1 + 4 || y < 56 || y >= 464) && moved ? 1 : 0;
            }
            check(left == 0 && sheet == 0, $"真ん中が台紙とちょうど同じ白の布: 淡いすき間があっても、真ん中まで塗る(塗り残し {left}・変わった台紙 {sheet})");
        }

        // 台紙の色が下の辺に届くのは、左の布の下の、ごく小さいすき間(広い塊の下限に届かない大きさ)だけの絵。左の布は、上の辺にも切れ目があり、中が台紙とちょうど同じ色。輪郭の切れ目を閉じると、下の辺に届く台紙が無くなり、台紙を分けられない。
        // そのときは、分ける前の地図のまま、台紙ごと塗る(落ちない)。
        private static unsafe void CheckSheetLostByClosing(Action<bool, string> check) {
            const int N = 1024, X0 = 60, X1 = 200, Y0 = 5, Y1 = 440;
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, level = 255;
                if (y < Y0) {
                    level = x >= 126 && x < 132 ? 255 : 50;
                } else if (x >= X0 && x < X1 && y < Y1) {
                    int rim = Math.Min(Math.Min(x - X0, X1 - 1 - x), x >= 126 && x < 132 ? N : Math.Min(y - Y0, Y1 - 1 - y));
                    level = 255 - Math.Max(0, 14 - rim / 2);
                } else if (x >= 260 && x < 470 && y >= 60 && y < 440) {
                    float fold = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f));
                    level = 255 - Mathf.RoundToInt(36f * fold) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0);
                }
                px[i] = new Color32((byte)level, (byte)level, (byte)level, 255);
            }
            fixed (Color32* p = px) {
                RegionMapSettings apart = RegionMapSettings.Default;
                apart.ApartSheet = true;
                using RegionMap whole = RegionMap.Build(p, N, N, RegionMapSettings.Default), closed = RegionMap.Build(p, N, N, apart);
                check(whole.Sheet != null && closed.Sheet == null, "閉じると台紙が無くなる絵: 場面では、分ける前の地図にだけ台紙がある");
            }
            Color32[] painted = PaintByMaterial(px, N, N, PressAt(px, N, N, 360, 250));
            check(painted[250 * N + 360].r != px[250 * N + 360].r && painted[250 * N + 130].r < 200, $"閉じると台紙が無くなる絵: 分ける前の地図で、台紙ごと塗る({painted[250 * N + 360].r}・{painted[250 * N + 130].r})");
        }

        // 操作中(縮小した絵。元の解像度の選択を縮めて使う)でも、確定と同じ所を塗る。自動調整も、確定が使う地図の上で素材を決める。
        private static unsafe void CheckSheetWhileDragging(Action<bool, string> check) {
            var art = new ClothOnSheet(4, new byte[] { 255 });
            ColorZone zone = art.Press(150f, 250f);
            zone.EnsureId();
            var zones = new List<ColorZone> { zone };
            var settings = new SettingsCfg().ToRecolorSettings();
            PixelProcessor.ComputeFitSize(art.N, art.N, IrocaConsts.Preview.ProxyMaxSize, out int w, out int h, out float scale);
            Color32[] small = PixelProcessor.BoxDownsample(art.Px, art.N, art.N, w, h, scale), dragged = (Color32[])small.Clone(), confirmed = (Color32[])art.Px.Clone();
            using (var full = new SelectionCache()) {
                using var proxy = new SelectionCache();
                PixelProcessor.ProcessPixelsArray(confirmed, art.N, art.N, null, zones, settings, default, selectionCache: full, sourcePixels: art.Px);
                fixed (Color32* source = art.Px) {
                    foreach (float red in new[] { 0.7f, 0.15f }) {      // 2 コマ目は、控えから取り出した選択で塗る
                        zone.targetColor = new Color(red, 0.4f, 0.5f);
                        dragged = (Color32[])small.Clone();
                        var from = PixelProcessor.TryCreateProxyFromFull(source, art.N, art.N, in settings, null, full, zones);
                        PixelProcessor.ProcessPixelsArray(dragged, w, h, null, zones, settings, default, selectionCache: proxy, sourcePixels: small, proxyFrom: from);
                    }
                }
            }
            var seen = art.Look(confirmed);
            check(seen.sheet == 0 && seen.hole == 0 && seen.missed <= 0.01, $"布と同じ色の台紙(操作中): 場面では、確定が布だけを塗る(台紙 {seen.sheet}・穴 {seen.hole}・塗り残し {seen.missed:P2})");
            Color32[] want = PixelProcessor.BoxDownsample(confirmed, art.N, art.N, w, h, scale);
            int apart = 0, far = 0;
            for (int i = 0; i < want.Length; i++) {
                int off = Math.Max(Math.Abs(want[i].r - dragged[i].r), Math.Max(Math.Abs(want[i].g - dragged[i].g), Math.Abs(want[i].b - dragged[i].b)));
                apart = Math.Max(apart, off);
                far += off > 16 ? 1 : 0;
            }
            check(far <= want.Length / 1000, $"布と同じ色の台紙(操作中): 操作中のコマが、確定の絵を縮めた物と揃う(16 階調より違う画素 {far} / {want.Length}・最大 {apart})");
        }

        // 白い台紙に載った、離れた部品。元が同じ灰色の所は、どの部品でも同じ色になる(部品どうしの明るさの関係は、元の絵のまま)。明るい所のある部品とない部品・台紙が 2 つに分かれた絵・
        // 縦横を半分に縮めた操作中の絵でも同じ。基準は布の色で決まり、台紙の白さでは決まらない。
        private static unsafe void CheckSameGrayAcrossParts(Action<bool, string> check) {
            const int N = 1024;
            var source = new Color32[N * N];
            Array.Fill(source, new Color32(255, 255, 255, 255));
            void Box(int x0, int y0, int x1, int y1, Func<int, int, float> level) {
                for (int y = y0; y < y1; y++) {
                    for (int x = x0; x < x1; x++) {
                        byte v = (byte)(Mathf.RoundToInt(level(x, y)) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0));
                        source[y * N + x] = new Color32(v, v, v, 255);
                    }
                }
            }
            const float Pale = 236f, Dark = 150f, Gray = 176f;
            Box(80, 80, 480, 480, (x, y) => Mathf.Lerp(Pale, Dark, Mathf.Clamp01((90f - Math.Abs(y - 370)) / 80f)));    // 大きな布。横に 1 本、濃い陰
            Box(560, 80, 760, 280, (x, y) => Mathf.Lerp(Dark, 200f, (y - 80f) / 200f));     // 灰色の部品
            Box(560, 340, 760, 540, (x, y) => Mathf.Lerp(Dark, Pale, Mathf.Clamp01((y - 340f) / 90f)));     // 灰色から始まり、半分は明るい部品
            Box(80, 640, 280, 840, (x, y) => Mathf.Lerp(Dark, 200f, (y - 640f) / 200f));    // 左右の端まで続く紺の帯の向こう(台紙が 2 つに分かれる)の、灰色の部品
            for (int y = 580; y < 600; y++) {
                new Span<Color32>(source, y * N, N).Fill(new Color32(34, 44, 82, 255));
            }
            for (int y = 640; y < 840; y++) {
                new Span<Color32>(source, y * N + 700, 200).Fill(new Color32(34, 44, 82, 255));
            }
            Box(780, 720, 820, 760, (x, y) => Mathf.Lerp(Dark, 200f, (y - 720f) / 40f));    // 紺の部品の中の、灰色の印(台紙に載っていない)
            // 部品ごとの、元の絵で Gray の濃さの画素(大きな布では、いちばん広い地の所)。
            (int x, int y) GrayAt(int x, int y0) {
                int y = y0;
                while (source[y * N + x].r < Gray) {
                    y++;
                }
                return (x, y);
            }
            (int x, int y)[] grays = { GrayAt(661, 80), GrayAt(661, 340), GrayAt(181, 640) };
            foreach (Color target in new[] { new Color(0.6f, 0.52f, 0.91f), new Color(0.15f, 0.4f, 0.5f) }) {
                ColorZone zone = PressAt(source, N, N, 281, 181);
                zone.targetColor = target;
                zone.EnsureId();
                zone.selectionMethod = SelectionMethod.Material;
                var zones = new List<ColorZone> { zone };
                RecolorSettings settings = new SettingsCfg().ToRecolorSettings();
                using var full = new SelectionCache();
                using var proxy = new SelectionCache();
                var done = (Color32[])source.Clone();
                PixelProcessor.ProcessPixelsArray(done, N, N, null, zones, settings, default, selectionCache: full, sourcePixels: source);
                Color32[] small = PixelProcessor.BoxDownsample(source, N, N, N / 2, N / 2, 0.5f);
                var dragged = (Color32[])small.Clone();
                fixed (Color32* px = source) {
                    PixelProcessor.ProcessPixelsArray(dragged, N / 2, N / 2, null, zones, settings, default, selectionCache: proxy, sourcePixels: small,
                        proxyFrom: PixelProcessor.TryCreateProxyFromFull(px, N, N, in settings, null, full, zones));
                }
                // 「ここも塗る」で、台紙を広く足して、紺の部品の中の印までつなげる。足した所は基準を動かさないので、先に塗れていた布の色は変わらない。
                var added = new bool[N * N];
                for (int i = 0; i < added.Length; i++) {
                    added[i] = i % N >= 320 && i % N < 800 && i / N >= 620 && i / N < 1000;
                }
                Color32[] wider = PaintByMaterial(source, N, N, zone, null, added);
                int moved = Math.Abs(wider[181 * N + 281].r - done[181 * N + 281].r) + Math.Abs(wider[181 * N + 281].g - done[181 * N + 281].g);
                check(!wider[900 * N + 400].Equals(source[900 * N + 400]) && moved <= 2, $"離れた部品の明るさ: 「ここも塗る」で台紙を足しても、先に塗れていた布の色は変わらない({done[181 * N + 281]} → {wider[181 * N + 281]})");
                check(done[20 * N + 20].Equals(source[20 * N + 20]) && Array.TrueForAll(grays, g => !done[g.y * N + g.x].Equals(source[g.y * N + g.x])),
                    $"離れた部品の明るさ(検査の前提): 台紙を塗らず、どの部品も塗る({done[20 * N + 20]}・{string.Join(" ", Array.ConvertAll(grays, g => done[g.y * N + g.x].ToString()))})");
                foreach ((string stage, Color32[] painted, int n) in new[] { ("確定", done, N), ("操作中", dragged, N / 2) }) {
                    float At(int x, int y) => Lightness(painted[y * n / N * n + x * n / N]);
                    float cloth = At(281, 181), aimed = Lightness((Color32)target);
                    float[] levels = Array.ConvertAll(grays, g => At(g.x, g.y));
                    check(Mathf.Max(levels) - Mathf.Min(levels) < 0.02f, $"離れた部品の明るさ({stage}): 元が同じ灰色の部品は、同じ明るさになる({string.Join(" ", Array.ConvertAll(levels, v => v.ToString("0.000")))})");
                    check(cloth - Mathf.Max(levels) > 0.1f, $"離れた部品の明るさ({stage}): 元が布より暗い部品は、塗った後も布より暗い(布 {cloth:0.000}・灰色 {Mathf.Max(levels):0.000})");
                    check(Math.Abs(cloth - aimed) < 0.03f, $"離れた部品の明るさ({stage}): 布の地色は、台紙の白さに引かれず、塗り先の明るさになる(布 {cloth:0.000}・塗り先 {aimed:0.000})");
                }
            }
        }

        // 白い台紙の上の、白い布(押す)と、小さな白い袖口。袖口は、左右に細い線の輪郭があり、上下の陰は、真ん中の真っ白な所へなだらかに消える。真ん中は台紙とちょうど同じ白で、部品に
        // 囲まれているが、境の過半がなだらかなので、部品の穴(台紙)ではなく布。くっきりした線で 4 辺を囲んだ、同じ大きさの所は、穴。
        private static void CheckBrightMiddleOfCuff(Action<bool, string> check) {
            const int N = 2560;
            var source = new Color32[N * N];
            for (int i = 0; i < source.Length; i++) {
                int x = i % N, y = i / N;
                float level = 255f;
                if (x >= 300 && x < 1500 && y >= 300 && y < 1500) {
                    level = 236f - 20f * Mathf.Cos(x / 90f) * Mathf.Sin(y / 70f) - ((x * 7 + y * 13) % 3 == 0 ? 1f : 0f);
                } else if (x >= 1700 && x < 1900 && y >= 400 && y < 600) {
                    // 上下の端から 60 画素の陰。真ん中へ 1 画素に 1.6 階調ずつ明るくなる。
                    level = x < 1702 || x >= 1898 ? 215f : 255f - Mathf.Clamp(1.6f * (60f - Math.Min(y - 400, 599 - y)), 0f, 40f);
                } else if (x >= 1700 && x < 1900 && y >= 800 && y < 1000) {
                    level = Math.Min(Math.Min(x - 1700, 1899 - x), Math.Min(y - 800, 999 - y)) < 40 ? 215f - ((x * 7 + y * 13) % 3 == 0 ? 1f : 0f) : 255f;
                }
                byte v = (byte)Mathf.RoundToInt(level);
                source[i] = new Color32(v, v, v, 255);
            }
            Color32[] painted = PaintByMaterial(source, N, N, PressAt(source, N, N, 900, 900));
            int left = 0, hole = 0;
            for (int d = -50; d < 50; d++) {
                for (int x = 1720; x < 1880; x++) {
                    left += d >= -30 && d < 30 && painted[(500 + d) * N + x].Equals(source[(500 + d) * N + x]) ? 1 : 0;
                }
            }
            for (int y = 860; y < 940; y++) {
                for (int x = 1760; x < 1840; x++) {
                    hole += painted[y * N + x].Equals(source[y * N + x]) ? 0 : 1;
                }
            }
            check(source[500 * N + 1800].r == 255 && left == 0, $"袖口の真ん中: 台紙とちょうど同じ白でも、陰がなだらかに消えていく所は塗る(塗り残し {left} 画素)");
            check(hole == 0 && painted[20 * N + 20].Equals(source[20 * N + 20]), $"袖口の真ん中: くっきりした縁に囲まれた所は、部品の穴なので塗らない(塗った {hole} 画素・台紙 {painted[20 * N + 20]})");
        }

        // 白い台紙の上の、紺の太い枠に囲まれた白い布(押す。台紙には載っていない)。枠の中の 2 つの印は、2 画素しか離れていない。
        // 「ここも塗る」で台紙の上の灰色の部品を足すと、足した部品は、台紙の白さではなく、自分の地の色が塗り先の明るさになる。
        // 縦横を半分に縮めた操作中の絵でも、2 つの印はつながらず、確定と同じ明るさのまま。
        private static unsafe void CheckPartsOffSheet(Action<bool, string> check) {
            const int N = 1024;
            var source = new Color32[N * N];
            Array.Fill(source, new Color32(255, 255, 255, 255));
            void Box(int x0, int y0, int x1, int y1, Func<int, int, float> level) {
                for (int y = y0; y < y1; y++) {
                    for (int x = x0; x < x1; x++) {
                        byte v = (byte)(level == null ? 0 : Mathf.RoundToInt(level(x, y)) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0));
                        source[y * N + x] = level == null ? new Color32(34, 44, 82, 255) : new Color32(v, v, v, 255);
                    }
                }
            }
            Box(80, 80, 620, 620, null);
            Box(120, 120, 580, 480, (x, y) => Mathf.Lerp(236f, 150f, Mathf.Clamp01((90f - Math.Abs(y - 330)) / 80f)));
            Box(200, 520, 261, 580, (x, y) => 236f);                                        // 明るい印
            Box(263, 520, 324, 580, (x, y) => Mathf.Lerp(150f, 176f, (y - 520f) / 60f));    // 灰色の印
            Box(700, 200, 900, 400, (x, y) => 60f);                                         // 台紙の上の、色では選ばれない濃い灰色の部品
            var target = new Color(0.6f, 0.52f, 0.91f);
            ColorZone zone = PressAt(source, N, N, 200, 160);
            zone.targetColor = target;
            zone.EnsureId();
            zone.selectionMethod = SelectionMethod.Material;
            var zones = new List<ColorZone> { zone };
            RecolorSettings settings = new SettingsCfg().ToRecolorSettings();
            using var full = new SelectionCache();
            using var proxy = new SelectionCache();
            var done = (Color32[])source.Clone();
            PixelProcessor.ProcessPixelsArray(done, N, N, null, zones, settings, default, selectionCache: full, sourcePixels: source);
            Color32[] small = PixelProcessor.BoxDownsample(source, N, N, N / 2, N / 2, 0.5f);
            var dragged = (Color32[])small.Clone();
            fixed (Color32* px = source) {
                PixelProcessor.ProcessPixelsArray(dragged, N / 2, N / 2, null, zones, settings, default, selectionCache: proxy, sourcePixels: small,
                    proxyFrom: PixelProcessor.TryCreateProxyFromFull(px, N, N, in settings, null, full, zones));
            }
            float bright = Lightness(done[550 * N + 230]), gray = Lightness(done[570 * N + 293]), grayDragged = Lightness(dragged[285 * N / 2 + 146]);
            check(!done[570 * N + 293].Equals(source[570 * N + 293]) && done[20 * N + 20].Equals(source[20 * N + 20]), $"台紙に載っていない部品(検査の前提): 印は塗り、台紙は塗らない({done[570 * N + 293]}・{done[20 * N + 20]})");
            var added = new bool[N * N];
            for (int i = 0; i < added.Length; i++) {
                added[i] = i % N >= 700 && i % N < 900 && i / N >= 200 && i / N < 400;
            }
            Color32[] wider = PaintByMaterial(source, N, N, zone, null, added);
            float dark = Lightness(wider[301 * N + 801]), aimed = Lightness((Color32)target);
            check(done[301 * N + 801].Equals(source[301 * N + 801]) && Math.Abs(dark - aimed) < 0.05f,
                $"台紙に載っていない部品: 「ここも塗る」で足した部品だけが台紙に載っているときは、足した部品の地の色が塗り先の明るさになる({dark:0.000}・塗り先 {aimed:0.000}・足す前 {done[301 * N + 801]})");
            check(Math.Abs(gray - grayDragged) < 0.03f, $"台紙に載っていない部品: 近くの 2 つの印は、操作中の絵でもつながらない(灰色の印の明るさ 確定 {gray:0.000}・操作中 {grayDragged:0.000}・明るい印 {bright:0.000})");
        }

        // 濃さの違う 2 色で塗り分けた台紙(4 つの市松)と、その上の白い布。布の縁の近くの、もう片方の台紙とちょうど同じ色の小さな所は、淡い輪郭ごしに台紙が見えていても、布として塗る。
        private static void CheckSheetToneInCloth(Action<bool, string> check) {
            const int N = 1024, Lo = 200, Hi = 824;
            var source = new Color32[N * N];
            for (int i = 0; i < source.Length; i++) {
                int x = i % N, y = i / N, rim = Math.Min(Math.Min(x - Lo, Hi - 1 - x), Math.Min(y - Lo, Hi - 1 - y));
                byte v = (byte)((x < N / 2) == (y < N / 2) ? 255 : 247);
                if (rim >= 0) {
                    v = (byte)(rim < 1 ? 238 : Mathf.RoundToInt(Mathf.Lerp(244f, 214f, 0.5f - 0.5f * Mathf.Cos(rim / 28f))) - ((x * 7 + y * 13) % 3 == 0 ? 1 : 0));
                    v = x >= 330 && x < 348 && y >= Lo + 1 && y < Lo + 11 ? (byte)247 : v;
                }
                source[i] = new Color32(v, v, v, 255);
            }
            Color32[] painted = PaintByMaterial(source, N, N, PressAt(source, N, N, 420, 420));
            int left = 0, sheet = 0;
            for (int i = 0; i < source.Length; i++) {
                int x = i % N, y = i / N;
                bool same = painted[i].Equals(source[i]);
                left += same && x >= Lo && x < Hi && y >= Lo && y < Hi ? 1 : 0;
                sheet += !same && (x < Lo - 8 || x >= Hi + 8 || y < Lo - 8 || y >= Hi + 8) ? 1 : 0;
            }
            check(left == 0, $"2 色の台紙: 布の中の、台紙とちょうど同じ色の所も塗る(塗り残し {left} 画素)");
            check(sheet == 0, $"2 色の台紙: 台紙は塗らない(塗った {sheet} 画素)");
        }

        // 肌の色の台紙と、その上の肌(押す)。もう 1 つの肌は、押していない黒い服の U 字のくぼみの中にあり、上のふちだけが、なだらかに台紙へ続く。
        // 台紙から始まって、押していない部品へ続いているが、境のほとんどが部品なので、部品のぼけではなく肌。くぼみの中まで塗る。
        // wide が偽なら、台紙へ続くのは幅 24 画素のすき間だけで、そこから、台紙と同じくらい淡い所が、くぼみの中ほどまで続く。すき間で触れているだけなので、淡い所も薄めない。
        private static void CheckSkinBetweenOtherParts(Action<bool, string> check, bool wide) {
            const int N = 1024;
            var skin = new Color(248f / 255f, 220f / 255f, 203f / 255f);
            float deep = wide ? 24f : 16f;
            var source = new Color32[N * N];
            for (int i = 0; i < source.Length; i++) {
                int x = i % N, y = i / N;
                float shade = 0f;       // 0 = 台紙と同じ色。1 で deep 階調濃い
                if (x >= 80 && x < 940 && y >= 80 && y < 420) {
                    shade = Mathf.Clamp01(Math.Min(Math.Min(x - 79, 940 - x), Math.Min(y - 79, 420 - y)) / 3f) * (0.55f + 0.45f * Mathf.Sin(x / 37f) * Mathf.Cos(y / 29f));
                }
                bool black = x >= 300 && x < 724 && y >= 520 && y < 800;
                if (x >= 400 && x < 624 && y >= 600 && y < 800) {
                    float side = Math.Abs(x - 512f), down = Math.Max(0f, 680f - y), pale = Mathf.Clamp01(Mathf.Sqrt(side * side + down * down) / 25f);
                    shade = Mathf.Clamp01((800 - y) / (wide ? 90f : 20f)) * (wide ? 0.8f + 0.2f * Mathf.Cos((x - 512) / 40f) : 0.1f + 0.9f * pale * pale);
                    black = !wide && y >= 790 && side > 12f;
                }
                byte At(float v) => (byte)Mathf.RoundToInt(255f * v - deep * shade);
                source[i] = black ? new Color32(0, 0, 0, 255) : new Color32(At(skin.r), At(skin.g), At(skin.b), 255);
            }
            Color32[] painted = PaintByMaterial(source, N, N, PressAt(source, N, N, 500, 250));
            int left = 0, sheet = 0;
            for (int y = 604; y < 760; y++) {
                for (int x = 404; x < 620; x++) {
                    left += painted[y * N + x].Equals(source[y * N + x]) ? 1 : 0;
                }
            }
            for (int x = 0; x < N; x++) {
                sheet += painted[950 * N + x].Equals(source[950 * N + x]) ? 0 : 1;
            }
            int streaks = 0;        // 元の絵ではなだらかなのに、塗った後に段の付いた所
            for (int y = 604; y < 760; y++) {
                for (int x = 404; x < 619; x++) {
                    int i = y * N + x;
                    int before = Math.Max(Math.Abs(source[i].r - source[i + 1].r), Math.Max(Math.Abs(source[i].g - source[i + 1].g), Math.Abs(source[i].b - source[i + 1].b)));
                    int after = Math.Max(Math.Abs(painted[i].r - painted[i + 1].r), Math.Max(Math.Abs(painted[i].g - painted[i + 1].g), Math.Abs(painted[i].b - painted[i + 1].b)));
                    streaks += before <= 1 && after > 8 ? 1 : 0;
                }
            }
            check(streaks == 0, $"ほかの部品に挟まれた肌({(wide ? "上のふち" : "すき間")}で台紙へ続く): 薄めた筋が出ない(元に無い段 {streaks} 画素)");
            check(left == 0, $"ほかの部品に挟まれた肌({(wide ? "上のふち" : "すき間")}で台紙へ続く): 部品のぼけと取り違えず、塗る(塗り残し {left} 画素)");
            check(sheet == 0, $"ほかの部品に挟まれた肌: 台紙は塗らない(塗った {sheet} 画素)");
        }

        private static float Lightness(Color32 c) {
            OkLab.RgbToOklab(c.r, c.g, c.b, out float lightness, out _, out _);
            return lightness;
        }

        // 塗り足し(PixelProcessor.SheetPaddingStage): 塗らずに残した台紙のうち、塗った所のまわりの 4 画素(長い辺の 1/256)だけを、同じ塗り方で続ける。残すと、離れて見たアバターで、部品の縁に台紙の色がにじむ。
        private static void CheckPadding(Action<bool, string> check) {
            const int Left = 200, Reach = 4;     // 布の左の縁の、最初の画素
            var art = new ClothOnSheet(2, new byte[] { 255 });
            int n = art.N;
            var source = (Color32[])art.Px.Clone();
            void Box(int x0, int y0, int x1, int y1, Color32 c) {
                for (int y = y0; y < y1; y++) {
                    new Span<Color32>(source, y * n + x0, x1 - x0).Fill(c);
                }
            }
            Box(180, 400, 195, 500, new Color32(60, 60, 70, 255));      // 布の 5 画素左の、押していない部品
            Box(60, 60, 63, 63, new Color32(222, 222, 222, 255));       // 布と同じ色の、3 画素四方の点
            Box(40, 200, 90, 300, new Color32(60, 60, 70, 255));        // 押していない部品と、その縁に残った、布と同じ色の幅 3 画素の線
            Box(90, 200, 93, 300, new Color32(222, 222, 222, 255));
            Box(774, 500, 798, 540, new Color32(222, 222, 222, 255));   // 紺の部品のぼけ(800 列から)のすぐそばの、小さな部品
            Box(100, 60, 140, 100, new Color32(222, 222, 222, 255));    // 布と同じ色の、小さな部品
            Box(500, 60, 506, 160, new Color32(222, 222, 222, 255));    // 布と同じ色の、幅 6 画素の部品
            Box(300, 900, 360, 960, new Color32(222, 222, 222, 255));   // 縁が同じ色で、地の明るさの違う 2 つの部品(すき間は 5 画素)。すき間は、同じ色で塗り足す
            Box(365, 900, 425, 960, new Color32(222, 222, 222, 255));
            Box(370, 905, 420, 955, new Color32(240, 240, 240, 255));
            bool[] Where(Func<int, int, bool> mark) {
                var marks = new bool[n * n];
                for (int i = 0; i < marks.Length; i++) {
                    marks[i] = mark(i % n, i / n);
                }
                return marks;
            }
            Color32[] Paint(Color target, bool[] excluded = null, bool[] included = null) {
                ColorZone zone = PressAt(source, n, n, 300, 500);
                zone.targetColor = target;
                return PaintByMaterial(source, n, n, zone, excluded, included);
            }
            // 列 [x0, x1)・行 [y0, y1) の画素が、全部塗ってあるか(1)・1 つも変わっていないか(0)・どちらでもないか(-1)。
            int State(Color32[] painted, int x0, int y0, int x1, int y1) {
                int moved = 0;
                for (int y = y0; y < y1; y++) {
                    for (int x = x0; x < x1; x++) {
                        moved += painted[y * n + x].r != source[y * n + x].r ? 1 : 0;
                    }
                }
                return moved == 0 ? 0 : moved == (x1 - x0) * (y1 - y0) ? 1 : -1;
            }
            var teal = new Color(0.15f, 0.4f, 0.5f);
            Color32[] plain = Paint(teal);
            check(State(plain, Left - Reach, 520, Left + 8, 690) == 1, "塗り足し: 布の縁から 4 画素までの台紙を、すき間なく塗る");
            check(State(plain, 0, 520, Left - Reach, 690) == 0, "塗り足し: 4 画素より遠い台紙は塗らない");
            check(State(plain, 180, 400, Left - 3, 500) == 0 && State(plain, Left - 3, 410, Left, 490) == 1, "塗り足し: 押していない部品の方が近い台紙は塗らない");
            check(State(plain, 60, 60, 63, 63) == 1 && State(plain, 50, 50, 60, 73) == 0 && State(plain, 63, 50, 73, 73) == 0, "塗り足し: 数画素の点からは広げない");
            check(State(plain, 90, 210, 93, 290) == 1 && State(plain, 93, 210, 110, 290) == 0, "塗り足し: ほかの部品の縁に残った細い線からは広げない");
            check(State(plain, 774, 505, 799, 535) == 1 && State(plain, 801, 505, 806, 535) == 0, "塗り足し: ほかの部品のぼけた縁は塗らない");
            check(State(plain, 100 - Reach, 65, 140 + Reach, 95) == 1 && State(plain, 80, 50, 100 - Reach, 110) == 0, "塗り足し: 小さな部品からは広げる");
            check(plain[930 * n + 298].Equals(plain[930 * n + 427]) && plain[930 * n + 362].Equals(plain[930 * n + 298]), "塗り足し: 地の明るさの違う部品でも、塗り足しの色は同じ(すき間に境ができない)");
            // 除外した布のまわりには塗り足さない。除外した台紙にも書かない。
            Color32[] cut = Paint(teal, Where((x, y) => (x >= Left && y < 600) || (x < Left && y >= 640 && y < 660)));
            check(State(cut, 0, 520, Left + 8, 590) == 0 && State(cut, Left - Reach, 610, Left + 8, 640) == 1, "塗り足し: 除外した布のまわりには塗り足さない");
            check(State(cut, 0, 640, Left, 660) == 0, "塗り足し: 除外した台紙には書かない");
            // 「ここも塗る」で足した台紙のまわりにも塗り足す。
            Color32[] added = Paint(teal, null, Where((x, y) => x >= 60 && x < 90 && y >= 900 && y < 930));
            check(State(added, 60 - Reach, 900, 90 + Reach, 930) == 1 && State(added, 40, 880, 60 - Reach, 950) == 0, "塗り足し: 含めるで足した所のまわりにも塗り足す");
            // 台紙を塗るゾーンが下にあれば、そちらの色が勝つ。
            ColorZone cloth = PressAt(source, n, n, 300, 500), sheet = PressAt(source, n, n, 20, 600);
            (cloth.targetColor, sheet.targetColor) = (teal, new Color(0.6f, 0.2f, 0.2f));
            var both = (Color32[])source.Clone();
            foreach (ColorZone zone in new[] { cloth, sheet }) {
                zone.EnsureId();
                zone.selectionMethod = SelectionMethod.Material;
            }
            PixelProcessor.ProcessPixelsArray(both, n, n, null, new List<ColorZone> { cloth, sheet }, new SettingsCfg().ToRecolorSettings(), default);
            check(both[600 * n + Left - 3].Equals(both[600 * n + 20]) && both[600 * n + Left + 40].Equals(plain[600 * n + Left + 40]), $"塗り足し: 台紙を塗るゾーンが下にあれば、台紙はそのゾーンの色になる({both[600 * n + Left - 3]}・{both[600 * n + 20]})");
            // 上のゾーンが塗った部品は、下のゾーンも選んでいても、まわりを上のゾーンの色で塗り足す。
            ColorZone body = PressAt(source, n, n, 300, 500), all = PressAt(source, n, n, 300, 500);
            (body.targetColor, all.targetColor, body.useFloodFill, body.seedUV) = (teal, new Color(0.6f, 0.2f, 0.2f), true, body.sampleUV);
            foreach (ColorZone zone in new[] { body, all }) {
                zone.EnsureId();
                zone.selectionMethod = SelectionMethod.Material;
            }
            Color32[] stacked = (Color32[])source.Clone(), alone = (Color32[])source.Clone();
            PixelProcessor.ProcessPixelsArray(stacked, n, n, null, new List<ColorZone> { body, all }, new SettingsCfg().ToRecolorSettings(), default);
            PixelProcessor.ProcessPixelsArray(alone, n, n, null, new List<ColorZone> { body }, new SettingsCfg().ToRecolorSettings(), default);
            check(stacked[600 * n + Left - 3].Equals(alone[600 * n + Left - 3]) && stacked[80 * n + 100 - 3].r > stacked[80 * n + 100 - 3].b && stacked[80 * n + 110].r > stacked[80 * n + 110].b,
                $"塗り足し: 上のゾーンが塗った部品のまわりは、上のゾーンの色で塗り足す({stacked[600 * n + Left - 3]}・下のゾーンだけの部品は {stacked[80 * n + 100 - 3]})");
            // 塗り先だけを変えた手(段の控えを使い回す)でも、最初から塗った絵と同じ。
            using var cache = new SelectionCache();
            foreach (Color target in new[] { teal, new Color(0.6f, 0.4f, 0.1f), new Color(0.1f, 0.1f, 0.1f) }) {
                cloth.targetColor = target;
                var kept = (Color32[])source.Clone();
                PixelProcessor.ProcessPixelsArray(kept, n, n, null, new List<ColorZone> { cloth }, new SettingsCfg().ToRecolorSettings(), default, selectionCache: cache, sourcePixels: source);
                check(kept.AsSpan().SequenceEqual(Paint(target)), $"塗り足し: 塗り先だけを変えた手でも、最初から塗った絵と同じ({target})");
            }
            // 塗り足しは、元が同じ色の布とちょうど同じ色。明るさの基準は、塗る所のまわりの数画素にしか配らないので、大きい絵では、その外まで塗り足す(縁の処理を切ると、小さい絵でも同じになる)。
            foreach (bool plainEdge in new[] { false, true }) {
                const int k = 2;
                var wide = new ClothOnSheet(k, new byte[] { 255 });
                ColorZone pressed = wide.Press(150f, 250f);
                pressed.targetColor = teal;
                pressed.EnsureId();
                pressed.selectionMethod = SelectionMethod.Material;
                var done = (Color32[])wide.Px.Clone();
                SettingsCfg edges = plainEdge ? new SettingsCfg { antiAliasCleanup = 0, holeFillPasses = 0, edgeFeather = 0f } : new SettingsCfg();
                PixelProcessor.ProcessPixelsArray(done, wide.N, wide.N, null, new List<ColorZone> { pressed }, edges.ToRecolorSettings(), default);
                Color32 At(float x, float y, int dx, int dy) => done[((int)(y * k) + dy) * wide.N + (int)(x * k) + dx];
                Color32 bright = At(230f, 290f, 0, 0);
                check(wide.Px[(int)(290f * k) * wide.N + (int)(230f * k)].r == 255 && bright.r < 240, $"塗り足し(検査の前提): 布の中に、台紙と同じ色の所がある({bright})");
                check(At(100f, 200f, -2 * k + 1, 0).Equals(bright) && At(200f, 100f, 0, -2 * k + 1).Equals(bright) && At(100f, 200f, -1, 0).Equals(bright),
                    $"塗り足し: 元が同じ色の布と、同じ色に塗る(縁の処理{(plainEdge ? "なし" : "あり")}: 布 {bright}・左 {At(100f, 200f, -2 * k + 1, 0)}・下 {At(200f, 100f, 0, -2 * k + 1)})");
            }
            // 塗る所のいちばん左の部品の 4 画素左に、押していない部品がある。真ん中より部品の側の台紙は塗らない(塗る範囲の外の部品も見る)。
            var beside = (Color32[])new ClothOnSheet(2, new byte[] { 255 }).Px;
            for (int y = 400; y < 500; y++) {
                new Span<Color32>(beside, y * n + 150, 46).Fill(new Color32(60, 60, 70, 255));
            }
            ColorZone edge = PressAt(beside, n, n, 300, 500);
            edge.targetColor = teal;
            Color32[] near = PaintByMaterial(beside, n, n, edge);
            int crossed = 0, filled = 0;
            for (int y = 410; y < 490; y++) {
                crossed += near[y * n + 196].Equals(beside[y * n + 196]) && near[y * n + 197].Equals(beside[y * n + 197]) ? 0 : 1;
                filled += near[y * n + 199].Equals(beside[y * n + 199]) ? 0 : 1;
            }
            check(crossed == 0 && filled == 80, $"塗り足し: いちばん端の部品でも、押していない部品の方が近い台紙は塗らない(塗った行 {crossed}・部品の隣 {filled})");
            CheckPaddingTurned(check, source, n, plain);
            CheckPaddingWhileDragging(check, source, n);
            CheckPaddingBesideSmoothEdge(check);
        }

        // 上下・左右を反転した絵を塗ると、同じ絵を反転した物になる。
        private static void CheckPaddingTurned(Action<bool, string> check, Color32[] source, int n, Color32[] plain) {
            for (int turn = 1; turn < 4; turn++) {
                int At(int i) => ((turn & 1) != 0 ? n - 1 - i / n : i / n) * n + ((turn & 2) != 0 ? n - 1 - i % n : i % n);
                Color32[] Turn(Color32[] px) {
                    var o = new Color32[px.Length];
                    for (int i = 0; i < o.Length; i++) {
                        o[i] = px[At(i)];
                    }
                    return o;
                }
                Color32[] turned = Turn(source);
                int press = At(500 * n + 300);
                ColorZone zone = PressAt(turned, n, n, press % n, press / n);
                zone.targetColor = new Color(0.15f, 0.4f, 0.5f);
                Color32[] back = Turn(PaintByMaterial(turned, n, n, zone));
                int apart = 0;
                for (int i = 0; i < back.Length; i++) {
                    apart += back[i].Equals(plain[i]) ? 0 : 1;
                }
                check(apart == 0, $"塗り足し: 絵を反転しても、同じ画素を同じ色に塗り足す(向き {turn}: 違う画素 {apart})");
            }
        }

        // 操作中(縦横を半分に縮めた絵)でも、確定と同じ部品のまわりに塗り足す(幅 6 画素の細い部品のまわりが、操作中だけ抜けない)。
        private static unsafe void CheckPaddingWhileDragging(Action<bool, string> check, Color32[] source, int n) {
            int half = n / 2;
            ColorZone cloth = PressAt(source, n, n, 300, 500);
            cloth.targetColor = new Color(0.15f, 0.4f, 0.5f);
            cloth.EnsureId();
            cloth.selectionMethod = SelectionMethod.Material;
            var zones = new List<ColorZone> { cloth };
            RecolorSettings settings = new SettingsCfg().ToRecolorSettings();
            using var full = new SelectionCache();
            using var proxy = new SelectionCache();
            var done = (Color32[])source.Clone();
            PixelProcessor.ProcessPixelsArray(done, n, n, null, zones, settings, default, selectionCache: full, sourcePixels: source);
            Color32[] small = PixelProcessor.BoxDownsample(source, n, n, half, half, 0.5f);
            var dragged = (Color32[])small.Clone();
            fixed (Color32* px = source) {
                PixelProcessor.ProxyFromFull from = PixelProcessor.TryCreateProxyFromFull(px, n, n, in settings, null, full, zones);
                check(from != null, "塗り足し(検査の前提): 操作中の処理が、確定の選び方を使う");
                PixelProcessor.ProcessPixelsArray(dragged, half, half, null, zones, settings, default, selectionCache: proxy, sourcePixels: small, proxyFrom: from);
            }
            Color32[] shown = PixelProcessor.BoxDownsample(done, n, n, half, half, 0.5f);
            // 縮めた絵の列 [x0, x1) の、塗った画素の数。
            int Count(Color32[] painted, int x0, int x1) {
                int count = 0;
                for (int y = 35; y < 75; y++) {
                    for (int x = x0; x < x1; x++) {
                        count += painted[y * half + x].r != small[y * half + x].r ? 1 : 0;
                    }
                }
                return count;
            }
            foreach ((string name, Color32[] painted) in new[] { ("確定", shown), ("操作中", dragged) }) {
                check(Count(painted, 248, 255) == 7 * 40 && Count(painted, 236, 248) == 0 && Count(painted, 255, 266) == 0,
                    $"塗り足し({name}): 細い部品のまわりの台紙も、縮めた絵で 2 画素ずつ塗る({Count(painted, 248, 255)}・外 {Count(painted, 236, 248) + Count(painted, 255, 266)})");
            }
        }

        // 縁をなめらかに描いた(縁の画素が布と台紙の混ざった色の)白い布。縁の画素も塗り切るので、布と塗り足しの間に、台紙の元の色が混ざった明るい線は残らない。ほかの部品を塗るゾーンが一緒にあっても同じ。
        private static void CheckPaddingBesideSmoothEdge(Action<bool, string> check) {
            const int N = 1024;
            const float Radius = 200f;
            var source = new Color32[N * N];
            float From(int i, float cx, float cy) => Mathf.Sqrt((i % N - cx) * (i % N - cx) + (i / N - cy) * (i / N - cy));
            for (int i = 0; i < source.Length; i++) {
                float d = From(i, 400.3f, 400.6f), blue = Mathf.Clamp01(80.5f - From(i, 760f, 760f));
                float level = 255f - 45f * Mathf.Clamp01((d - 90f) / 60f) * Mathf.Clamp01(Radius + 0.5f - d);
                byte cloth = (byte)Mathf.Clamp(Mathf.RoundToInt(level) - (level < 250f && (i % N * 7 + i / N * 13) % 3 == 0 ? 1 : 0), 0, 255);
                source[i] = Color32.Lerp(new Color32(cloth, cloth, cloth, 255), new Color32(40, 70, 190, 255), blue);
            }
            ColorZone white = PressAt(source, N, N, 400, 240), other = PressAt(source, N, N, 760, 760);
            (white.targetColor, other.targetColor) = (new Color(0.15f, 0.4f, 0.5f), new Color(0.7f, 0.2f, 0.2f));
            foreach (ColorZone zone in new[] { white, other }) {
                zone.EnsureId();
                zone.selectionMethod = SelectionMethod.Material;
            }
            foreach (var zones in new[] { new List<ColorZone> { white }, new List<ColorZone> { white, other }, new List<ColorZone> { other, white } }) {
                var painted = (Color32[])source.Clone();
                PixelProcessor.ProcessPixelsArray(painted, N, N, null, zones, new SettingsCfg().ToRecolorSettings(), default);
                int lightest = painted[400 * N + (int)(400f + Radius) + 3].r, bright = 0, ring = 0, far = 0;      // lightest = 塗り足しの色(白を塗った色)
                for (int i = 0; i < painted.Length; i++) {
                    float d = From(i, 400.3f, 400.6f);
                    if (d < Radius + 3f) {
                        ring++;
                        bright += painted[i].r > lightest + 2 ? 1 : 0;
                    } else if (d > Radius + 7f && From(i, 760f, 760f) > 90f) {
                        far += painted[i].Equals(source[i]) ? 0 : 1;
                    }
                }
                check(lightest < 230 && bright == 0 && ring > 100000, $"塗り足し: なめらかな縁に、台紙の元の色が混ざった明るい線が残らない(ゾーン {zones.Count}・先頭は{(zones[0] == white ? "布" : "ほか")}: 明るい画素 {bright}・塗り足しの色 {lightest})");
                check(far == 0, $"塗り足し: なめらかな縁の布でも、離れた台紙は塗らない(変わった画素 {far})");
            }
        }

        // 最小カット(BorderCut)を、分け方を全部試した答えと突き合わせる。同じ長さの分け方がいくつもあれば、始めの側がいちばん狭い物。
        private static unsafe void CheckBorderCut(Action<bool, string> check) {
            const int Nodes = 7;
            var random = new System.Random(20261231);
            int wrong = 0;
            for (int trial = 0; trial < 400; trial++) {
                using var scratch = new WorkScratch();
                var cut = new BorderCut(Nodes, 2 * Nodes + Nodes * Nodes, scratch);
                long[] start = new long[Nodes], end = new long[Nodes];
                var links = new List<(int a, int b, long weight)>();
                for (int v = 0; v < Nodes; v++) {
                    start[v] = Math.Max(0, random.Next(-4, 8));
                    end[v] = Math.Max(0, random.Next(-4, 8));
                    cut.LinkStart(v + 1, start[v]);
                    cut.LinkEnd(v + 1, end[v]);
                    for (int b = v + 1; b < Nodes; b++) {
                        int weight = Math.Max(0, random.Next(-4, 6));
                        if (weight > 0) {
                            links.Add((v, b, weight));
                            cut.Link(v + 1, b + 1, weight);
                        }
                    }
                }
                long CostOf(int side) => Enumerable.Range(0, Nodes).Sum(v => (side >> v & 1) != 0 ? end[v] : start[v]) + links.Sum(l => (side >> l.a & 1) != (side >> l.b & 1) ? l.weight : 0);
                int[] sides = Enumerable.Range(0, 1 << Nodes).ToArray();
                long least = sides.Min(CostOf);
                int narrowest = sides.Where(side => CostOf(side) == least).Aggregate((a, b) => a & b);
                cut.Solve();
                for (int v = 0; v < Nodes; v++) {
                    if (cut.IsStartSide(v + 1) != ((narrowest >> v & 1) != 0)) {
                        wrong++;
                        break;
                    }
                }
            }
            check(wrong == 0, $"境のいちばん短い分け方: 全部の分け方を試した答えと同じ(違った回数 {wrong} / 400)");
        }
    }
}
