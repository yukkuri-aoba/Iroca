// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Iroca {
    // 布の場所(テクスチャを貼るメッシュの UV の島の中。MaskSnapshot.clothArea)を渡したときの、自己検査(--regionselftest)。
    // 背景とまったく同じ色の布は、絵からはどこまでが布か言えないことがある。島の中は塗り、島の外の背景は残す。
    internal static partial class Harness {
        /// <summary>
        /// 白い背景の上の部品の絵(座標は 512 角。実際の大きさはその scale 倍)。布 A・B = 陰の付いた白い布。A は、何も描いていない帯(背景とちょうど同じ白)が縦に分ける。
        /// 紺 = ほかの色の部品。左の縁は島の外へぼけて白くなり、右の縁はくっきりしていて、島が 1 画素だけ背景に掛かる。枠 = 島の分からない部品。濃い輪郭で囲んで描いてあり、中は背景とちょうど同じ白。
        /// </summary>
        private sealed class ClothByIsland {
            public readonly int N, Scale;
            public readonly Color32[] Px;
            public readonly bool[] Island;
            private const float X0 = 50f, X1 = 250f, Y0 = 40f, Y1 = 300f, B0 = 130f, B1 = 165f;     // 布 A と帯
            private const float C0 = 50f, C1 = 250f, D0 = 340f, D1 = 470f;      // 布 B
            private const float P0 = 320f, P1 = 440f, Q0 = 60f, Q1 = 250f;      // 紺
            private const float F0 = 320f, F1 = 460f, G0 = 330f, G1 = 450f, Line = 4f;      // 枠

            public ClothByIsland(int scale, float blur) {
                Scale = scale;
                N = 512 * scale;
                Px = new Color32[N * N];
                Island = new bool[N * N];
                for (int i = 0; i < Px.Length; i++) {
                    float x = (i % N + 0.5f) / scale, y = (i / N + 0.5f) / scale;
                    byte level = (byte)(InA(x, y) && !InBand(x, y) ? Shade(x, y, Math.Min(RimOf(x, y, X0, X1, Y0, Y1), x < B0 ? B0 - x : x - B1), i) : InB(x, y) ? Shade(x, y, RimOf(x, y, C0, C1, D0, D1), i)
                        : InFrame(x, y) && !InFrameInside(x, y) ? 40 : 255);
                    Px[i] = new Color32(level, level, level, 255);
                    if (y >= Q0 && y < Q1 && x < P1 && x >= P0 - blur) {
                        float navy = x >= P0 ? 1f : 1f - (P0 - x) / blur;
                        Px[i] = Color32.Lerp(new Color32(255, 255, 255, 255), new Color32(34, 44, 82, 255), navy);
                    }
                    Island[i] = InA(x, y) || InB(x, y) || (x >= P0 && x < P1 + 1f / scale && y >= Q0 && y < Q1);
                }
            }

            public static float RimOf(float x, float y, float x0, float x1, float y0, float y1) => Math.Min(Math.Min(x - x0, x1 - x), Math.Min(y - y0, y1 - y));
            public static byte Shade(float x, float y, float rim, int i) {
                float fold = 0.04f + 0.96f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f)), shade = Math.Max(fold, Mathf.Clamp01((20f - rim) / 14f));
                return (byte)(255 - Mathf.RoundToInt(36f * shade) - (shade > 0.1f && i % 3 == 0 ? 1 : 0));
            }
            public static bool InA(float x, float y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
            public static bool InBand(float x, float y) => InA(x, y) && x >= B0 && x < B1;
            public static bool InB(float x, float y) => x >= C0 && x < C1 && y >= D0 && y < D1;
            private static bool InFrame(float x, float y) => x >= F0 && x < F1 && y >= G0 && y < G1;
            private static bool InFrameInside(float x, float y) => x >= F0 + Line && x < F1 - Line && y >= G0 + Line && y < G1 - Line;
            /// <summary>紺の部品のまわり(島の外と、島が背景に掛かった 1 画素)。</summary>
            private bool BesideNavy(float x, float y) => x >= P0 - 24f && x < P1 + 24f && y >= Q0 - 24f && y < Q1 + 24f && !(x >= P0 && x < P1 && y >= Q0 && y < Q1);

            public ColorZone Press(float x, float y) => PressAt(Px, N, N, (int)(x * Scale), (int)(y * Scale));

            /// <summary>塗った絵 done で、当てはまる所のうち、元の絵から変わった画素の割合。</summary>
            public double Changed(Color32[] done, Func<float, float, bool> where) {
                int all = 0, changed = 0;
                for (int i = 0; i < Px.Length; i++) {
                    if (where((i % N + 0.5f) / Scale, (i / N + 0.5f) / Scale)) {
                        all++;
                        changed += done[i].Equals(Px[i]) ? 0 : 1;
                    }
                }
                return changed / (double)Math.Max(1, all);
            }

            public double InA(Color32[] done) => Changed(done, InA);
            public double Band(Color32[] done) => Changed(done, InBand);
            public double InB(Color32[] done) => Changed(done, InB);
            public double Frame(Color32[] done) => Changed(done, InFrameInside);
            public double Navy(Color32[] done) => Changed(done, BesideNavy);
            /// <summary>どの部品からも離れた背景。</summary>
            public double Ground(Color32[] done) => Changed(done, (x, y) => (x < 40f || (x > 262f && x < 285f) || x > 475f || y < 28f || (y > 312f && y < 320f) || y > 482f));
        }

        private static void CheckClothArea(Action<bool, string> check) {
            CheckBlankCloth(check);
            CheckGroundLeftWhileDragging(check);
            CheckAnchorInIslandsOnly(check);
            CheckFilledGaps(check);
            CheckDrawnAroundIslands(check);
            CheckSoftRim(check);
            CheckMovedTilesAtIslands(check);
            CheckGroundOnlyWhenSelected(check);
            CheckTunedGround(check);
            CheckOneKnownMesh(check);
            CheckPatternOfUnknownMesh(check);
        }

        // つまみ(許容範囲)の途中のコマ: 前のコマから変わった所だけを求め直した強さが、全部を求め直した強さと 1 ビットも違わない。
        // 島の外の画素は、離れた島の領域に合わせて塗る・残すを決めるので、選んだ領域のまわりだけを求め直すと、古い画素が残る。
        private static unsafe void CheckMovedTilesAtIslands(Action<bool, string> check) {
            const int N = 1024;
            Color32[] px = DrawnAround.Paint(out bool[] island);
            MaskSnapshot masks = MaskSnapshot.FromBuffers(N, N, null, null, null, island);
            var po = new System.Threading.Tasks.ParallelOptions();
            int moves = 0, wrong = 0, follows = 0;
            try {
                fixed (Color32* source = px) {
                    using RegionMap map = RegionMap.Build(source, N, N, RegionMapSettings.Default);
                    BareGround ground = BareGround.Find(source, map, ClothArea.Of(masks.clothArea), default);
                    try {
                        var rng = new System.Random(7);
                        bool[] selected = Enumerable.Range(0, map.RegionCount + 1).Select(r => r > 0 && map.Regions[r].R > 200f).ToArray();
                        int[] large = Enumerable.Range(1, map.RegionCount).Where(r => map.Regions[r].Area > 200).ToArray();
                        for (int y = 0; y < N; y++) {
                            follows += ground.Follow(y).Length;
                        }
                        Color32* at = source;
                        PixelProcessor.MaterialStrengthRows RowsOf(bool[] of) => new PixelProcessor.MaterialStrengthRows(map, new MaterialMap.RegionPaint { Selected = of, Ground = ground }, at, N, N, of, null);
                        var kept = new PixelProcessor.ShrunkStrength("a", 256, 256);
                        RowsOf(selected).ShrinkInto(kept, po);
                        for (int step = 0; step < 24; step++) {
                            bool[] before = selected;
                            selected = (bool[])selected.Clone();
                            int turned = large[step < large.Length ? step : rng.Next(large.Length)];
                            selected[turned] = !selected[turned];
                            PixelProcessor.MaterialStrengthRows rows = RowsOf(selected);
                            PixelProcessor.ShrunkStrength moved = new PixelProcessor.ShrunkStrength("a", 256, 256), fresh = new PixelProcessor.ShrunkStrength("a", 256, 256);
                            rows.ShrinkMoved(moved, kept, before, new MaterialMap.RegionPaint { Selected = before, Ground = ground }, po);
                            rows.ShrinkInto(fresh, po);
                            wrong += new ReadOnlySpan<float>(moved.Strength, 256 * 256).SequenceEqual(new ReadOnlySpan<float>(fresh.Strength, 256 * 256)) ? 0 : 1;
                            moves++;
                            kept.Release();
                            fresh.Release();
                            kept = moved;
                        }
                        kept.Release();
                    } finally {
                        ground.Release();
                    }
                }
            } finally {
                masks.Release();
            }
            check(wrong == 0 && follows > 0, $"布の場所(つまみの途中): 変わった所だけを求め直した強さが、全部を求め直した物と同じ(違ったコマ {wrong} / {moves}・島に合わせるひと続き {follows})");
        }

        // 連続領域のゾーンで、背景と違う色の部品を押したときは、布の場所を渡しても変わらない: 余白を通ってつながりをたどるのは、選んだ所に背景があるときだけ。
        private static unsafe void CheckGroundOnlyWhenSelected(Action<bool, string> check) {
            const int N = 1024;
            Color32[] px = DrawnAround.Paint(out bool[] island);
            MaskSnapshot masks = MaskSnapshot.FromBuffers(N, N, null, null, null, island);
            try {
                fixed (Color32* source = px) {
                    using var scene = new PixelProcessor.MaterialScene(source, N, N);
                    ClothArea cloth = ClothArea.Of(masks.clothArea);
                    Color32* at = source;
                    bool[] asked = null;
                    BareGround Of(ColorZone zone, bool[] selected) {
                        asked = selected;
                        return scene.GroundOf(zone, selected, at, cloth, default);
                    }
                    ColorZone navy = PressAt(px, N, N, 700, 250), white = PressAt(px, N, N, 200, 250);
                    foreach (ColorZone zone in new[] { navy, white }) {
                        zone.useFloodFill = true;
                        zone.seedUV = zone.sampleUV;
                    }
                    scene.Materials.SelectedRegions(navy, N, N, out _, out _, groundOf: s => Of(navy, s));
                    bool across = Of(navy, asked) != null;
                    scene.Materials.SelectedRegions(white, N, N, out _, out _, groundOf: s => Of(white, s));
                    check(!across && Of(white, asked) != null, "布の場所(連続領域): 背景を通ってつながりをたどるのは、選んだ所に背景があるゾーンだけ");
                }
            } finally {
                masks.Release();
            }
        }

        // 自動調整が、スポイトの位置を別の素材の地色へ移すとき(縁や点を押した・提案の投票で移った)の、移す先。背景と同じ素材へ移すなら、背景を押したときは背景の中、そうでなければ背景の外(島の中の布)。
        // 背景を押したのに背景の外へ移すと、背景を塗らないゾーンになる。
        private static unsafe void CheckTunedGround(Action<bool, string> check) {
            const int N = DrawnAround.N;
            Color32[] px = DrawnAround.Paint(out bool[] island);
            MaskSnapshot masks = MaskSnapshot.FromBuffers(N, N, null, null, null, island);
            try {
                fixed (Color32* source = px) {
                    using var scene = new PixelProcessor.MaterialScene(source, N, N);
                    BareGround ground = scene.GroundOutside(source, ClothArea.Of(masks.clothArea), default);
                    int navy = scene.Regions.Labels[250 * N + 700], white = scene.Materials.MaterialOfRegion[scene.Regions.Labels[5 * N + 5]];
                    var tune = typeof(MaterialMap).GetMethod("TuneToMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var moved = new int[2];
                    for (int k = 0; k < 2; k++) {
                        ColorZone zone = PressAt(px, N, N, 700, 250);
                        tune.Invoke(scene.Materials, new object[] { zone, navy, white, null, N, N, System.Reflection.Pointer.Box(source, typeof(Color32*)), ground, k == 0 });
                        moved[k] = scene.PressedPixel(zone);
                    }
                    check(ground.Has(moved[0]) && !ground.Has(moved[1]) && island[moved[1]],
                        $"布の場所(自動調整): スポイトの位置を移す先は、背景を押したなら背景の中({moved[0] % N},{moved[0] / N})、そうでなければ島の中の布({moved[1] % N},{moved[1] / N})");
                }
            } finally {
                masks.Release();
            }
        }

        // シーンに 1 つのメッシュしか無いとき(上着だけを別のアバターに着せたときなど)。ほかの部品の島が分からないので、その絵も島の外に見えて、島の外の過半は背景の色でない。
        // それでも、分かっている布は、背景とまったく同じ色で何も描いていない帯まで塗り、背景は塗らない。
        private static void CheckOneKnownMesh(Action<bool, string> check) {
            const int N = 1024, X0 = 80, X1 = 400, Y0 = 80, Y1 = 940, B0 = 200, B1 = 260;
            static bool InCloth(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
            static bool InBand(int x, int y) => InCloth(x, y) && x >= B0 && x < B1;
            static bool InOthers(int x, int y, int grow) => y >= 60 - grow && y < 960 + grow && ((x >= 460 - grow && x < 740 + grow) || (x >= 770 - grow && x < 980 + grow));
            var px = new Color32[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N;
                byte level = InCloth(x, y) && !InBand(x, y) ? ClothByIsland.Shade(x, y, Math.Min(ClothByIsland.RimOf(x, y, X0, X1, Y0, Y1), x < B0 ? B0 - x : x - B1), i) : (byte)255;
                px[i] = InOthers(x, y, 0) ? new Color32(34, 44, 82, 255) : new Color32(level, level, level, 255);
            }
            bool[] known = Enumerable.Range(0, px.Length).Select(i => InCloth(i % N, i / N)).ToArray();
            Color32[] without = PaintByMaterial(px, N, N, PressAt(px, N, N, 140, 500)), with = PaintByMaterial(px, N, N, PressAt(px, N, N, 140, 500), cloth: known);
            double Painted(Color32[] done, Func<int, int, bool> where) {
                int all = 0, painted = 0;
                for (int i = 0; i < px.Length; i++) {
                    if (where(i % N, i / N)) {
                        all++;
                        painted += done[i].Equals(px[i]) ? 0 : 1;
                    }
                }
                return painted / (double)Math.Max(1, all);
            }
            static bool Away(int x, int y) => (x < X0 - 12 || x >= X1 + 12 || y < Y0 - 12 || y >= Y1 + 12) && !InOthers(x, y, 12);
            check(Painted(without, InBand) < 0.5, $"布の場所(1 つのメッシュだけ): (場面の確かめ)渡さないと、何も描いていない帯を塗り残す({Painted(without, InBand):P0})");
            check(Painted(with, InCloth) == 1.0 && Painted(with, Away) == 0.0 && Painted(with, (x, y) => InOthers(x, y, 0)) == 0.0,
                $"布の場所(1 つのメッシュだけ): ほかの部品の島が分からなくても、分かっている布を全部塗り、背景は塗らない(布 {Painted(with, InCloth):P2}・背景 {Painted(with, Away):P2})");
        }

        // 島の分からない布に、細かい柄と編み目のざらつきがあるとき。面が無いので、背景から縁をたどる所(BareGround.EdgeBits)が柄の奥まで入ると、布の途中に塗らない所ができる。渡さないときより塗り残さない。
        private static void CheckPatternOfUnknownMesh(Action<bool, string> check) {
            const int N = 1024;
            static bool InKnit(int x, int y) => x >= 420 && x < 940 && y >= 80 && y < 940;
            foreach (int cell in new[] { 6, 10 }) {
                var rng = new System.Random(3);
                var px = new Color32[N * N];
                var cream = new bool[N * N];
                var known = new bool[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N, rough = rng.Next(-16, 17);
                    known[i] = x >= 60 && x < 300 && y >= 60 && y < 960;
                    cream[i] = InKnit(x, y) && (Math.Abs(x % (4 * cell) - 2 * cell) + y) / cell % 2 == 0;
                    Color32 knit = cream[i] ? new Color32(250, 246, 240, 255) : new Color32(126, 168, 158, 255);
                    byte Rough(byte v) => (byte)Math.Clamp(v + rough, 0, 255);
                    px[i] = InKnit(x, y) ? new Color32(Rough(knit.r), Rough(knit.g), Rough(knit.b), 255) : known[i] ? new Color32(34, 44, 82, 255) : new Color32(255, 255, 255, 255);
                }
                int press = Enumerable.Range(0, px.Length).Where(i => cream[i] && cream[i - 1] && cream[i + 1] && cream[i - N] && cream[i + N]).OrderBy(i => Math.Abs(i % N - 680) + Math.Abs(i / N - 500)).ThenBy(i => i).First();
                double Left(bool[] cloth) {
                    Color32[] done = PaintByMaterial(px, N, N, PressAt(px, N, N, press % N, press / N), cloth: cloth);
                    return Enumerable.Range(0, px.Length).Count(i => cream[i] && done[i].Equals(px[i])) / (double)cream.Count(c => c);
                }
                double without = Left(null), with = Left(known);
                check(with <= without + 0.005, $"布の場所(見つからない部品の柄 {cell}): 島の分からない布の細かい柄の奥を、塗り残さない(塗り残し {with:P2}。渡さないとき {without:P2})");
            }
        }

        // 淡い色の丸い部品。島の外まで塗り足してあり、そこから背景の白へゆるくぼける。中心から外へたどって、塗らない画素の後に塗った画素が来ない(離れた細い線や点が無い)。
        private static void CheckSoftRim(Action<bool, string> check) {
            const int N = 512, Middle = N / 2, Island = 90, Solid = 110;
            foreach ((Color32 part, int blur) in new[] { (new Color32(253, 243, 241, 255), 24), (new Color32(253, 243, 241, 255), 8), (new Color32(236, 237, 240, 255), 24), (new Color32(214, 226, 250, 255), 40) }) {
                var px = new Color32[N * N];
                var island = new bool[N * N];
                float FromMiddle(int x, int y) => Mathf.Sqrt((x + 0.5f - Middle) * (x + 0.5f - Middle) + (y + 0.5f - Middle) * (y + 0.5f - Middle));
                for (int i = 0; i < px.Length; i++) {
                    float r = FromMiddle(i % N, i / N);
                    px[i] = Color32.Lerp(part, new Color32(255, 255, 255, 255), Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((r - Solid) / blur)));
                    island[i] = r < Island;
                }
                Color32[] done = PaintByMaterial(px, N, N, PressAt(px, N, N, Middle, Middle), cloth: island);
                int torn = 0, missed = 0;
                for (int turn = 0; turn < 720; turn++) {
                    bool left = false;
                    for (int r = 0; r < Solid + blur + 24; r++) {
                        int i = (int)(Middle + r * Mathf.Sin(turn * Mathf.PI / 360f)) * N + (int)(Middle + r * Mathf.Cos(turn * Mathf.PI / 360f));
                        bool painted = !done[i].Equals(px[i]);
                        torn += left && painted ? 1 : 0;
                        left |= !painted;
                        missed += r < Solid - 2 && !painted ? 1 : 0;
                    }
                }
                check(torn == 0 && missed == 0, $"布の場所: 背景へぼける縁の外側に、離れた細い線や点を残さない(部品 {part.r},{part.g},{part.b}・ぼけ {blur}: 離れて塗った所 {torn}・塗り残し {missed})");
            }
        }

        // 島の外に描いてある物(作者の塗り足し・ぼけ・面)のある絵。
        // 白い布(島 x 100〜300・y 100〜400)は、右へ 12 画素だけ灰色に塗り足してある。左は、紺の部品の塗り足しとのあいだに 6 画素のすき間がある。
        // 右の紺の部品には、灰色の面が付いている。その面の端に、6 画素角の小さい島がある。下にも灰色の面があり、外側で背景の白へなだらかに消える(島のまわりとみる幅より広い)。
        // 左の紺の部品には、島の中から塗り足しの所まで続く白い線がある。背景には、どの部品でもない灰色の細い線が 1 本ある。
        private static class DrawnAround {
            public const int N = 1024, Pad = 4, X0 = 100, X1 = 300, Y0 = 100, Y1 = 400, Over = 12, Gap = 6, P0 = 600, P1 = 800, F1 = 824, T0 = 815, Tiny = 6, TY = 240;
            public static bool InCloth(int x, int y) => x >= X0 && x < X1 && y >= Y0 && y < Y1;
            public static bool InNavy(int x, int y) => y >= Y0 && y < Y1 && ((x >= 20 && x < X0 - Gap) || (x >= P0 && x < P1));
            public static bool InFace(int x, int y) => x >= P1 && x < F1 && y >= 150 && y < 350;
            public static bool InTiny(int x, int y) => x >= T0 && x < T0 + Tiny && y >= TY && y < TY + Tiny;
            public static bool InLine(int x, int y) => x >= 30 && x < 88 && y >= 200 && y < 204;
            public static bool InStray(int x, int y) => x >= 100 && x < 560 && y >= 700 && y < 702;
            public static bool InSoft(int x, int y) => x >= 620 && x < 780 && y >= Y1 && y < Y1 + 60;
            public static Color32[] Paint(out bool[] island) {
                var px = new Color32[N * N];
                island = new bool[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    int level = InSoft(x, y) ? 240 + Mathf.RoundToInt(15f * Mathf.Clamp01(1f - Math.Min(Math.Min(x - 620, 779 - x), Y1 + 59 - y) / 16f)) : InCloth(x, y) ? 225 + Mathf.RoundToInt(28f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f)) * Mathf.Clamp01(Math.Min(Math.Min(x - X0, X1 - x), Math.Min(y - Y0, Y1 - y)) / 12f))
                        : x >= X1 && x < X1 + Over && y >= Y0 && y < Y1 ? 225
                        : InStray(x, y) ? 228 : x >= X0 - Gap && x < X0 && y >= 250 && y < Y1 ? 247 : 255;
                    px[i] = InNavy(x, y) && !InLine(x, y) ? new Color32(34, 44, 82, 255) : InFace(x, y) ? new Color32(240, 241, 245, 255) : new Color32((byte)level, (byte)level, (byte)level, 255);
                    island[i] = InCloth(x, y) || InTiny(x, y) || (InNavy(x, y) && (x < 60 || x >= P0));
                }
                return px;
            }
        }

        // 島の外に描いてある物は、アバターには写らないが、プレビューと書き出しの絵には見えるので、元の絵に無い線・縁取り・染みを作らない。
        private static void CheckDrawnAroundIslands(Action<bool, string> check) {
            const int N = DrawnAround.N, Pad = DrawnAround.Pad;
            Color32[] px = DrawnAround.Paint(out bool[] island);
            Color32[] done = PaintByMaterial(px, N, N, PressAt(px, N, N, 200, 250), cloth: island);
            double Painted(Func<int, int, bool> where) {
                int all = 0, painted = 0;
                for (int i = 0; i < px.Length; i++) {
                    if (where(i % N, i / N)) {
                        all++;
                        painted += done[i].Equals(px[i]) ? 0 : 1;
                    }
                }
                return painted / (double)Math.Max(1, all);
            }
            double cloth = Painted(DrawnAround.InCloth), over = Painted((x, y) => x >= DrawnAround.X1 && x < DrawnAround.X1 + DrawnAround.Over && y >= 110 && y < 390), rim = Painted((x, y) => x >= DrawnAround.X1 + DrawnAround.Over && x < DrawnAround.X1 + DrawnAround.Over + 20 && y >= 110 && y < 390);
            check(cloth == 1.0 && over == 1.0 && rim == 0.0, $"布の場所: 作者が島の外まで塗り足した所は、布と一緒に輪郭まで塗り、その外側に縁取りを足さない(布 {cloth:P1}・塗り足し {over:P1}・外側 {rim:P2})");
            double gap = Painted((x, y) => x >= DrawnAround.X0 - Pad && x < DrawnAround.X0 && y >= 110 && y < 390);
            check(gap == 1.0, $"布の場所: ほかの部品の塗り足しがすぐ隣でも、島の縁から {Pad} 画素は塗り足す({gap:P1})");
            double face = Painted((x, y) => DrawnAround.InFace(x, y) && !(x >= DrawnAround.T0 - Pad - 1 && x < DrawnAround.T0 + DrawnAround.Tiny + Pad + 1 && y >= DrawnAround.TY - Pad - 1 && y < DrawnAround.TY + DrawnAround.Tiny + Pad + 1)), tiny = Painted(DrawnAround.InTiny);
            double line = Painted(DrawnAround.InLine), stray = Painted(DrawnAround.InStray);
            check(line == 1.0, $"布の場所: 塗らない部品の上の、島の中から外まで続く線は、外の分も塗る({line:P1})");
            check(stray == 0.0, $"布の場所: 背景に描いてある細い線は塗らない({stray:P1})");
            double soft = Painted(DrawnAround.InSoft);
            check(soft == 0.0, $"布の場所: 塗らない部品から背景へなだらかに消える面は、島から離れた所も塗らない(塗った割合 {soft:P2})");
            check(face == 0.0 && tiny == 1.0, $"布の場所: 塗らない部品に付いた面は、小さい島があっても途中で塗り分けない(面 {face:P2}・小さい島 {tiny:P0})");
        }

        private static void CheckBlankCloth(Action<bool, string> check) {
            foreach (float blur in new[] { 0.5f, 3f, 7f }) {
                var art = new ClothByIsland(1, blur);
                string name = $"布の場所(ぼけ {blur}): ";
                Color32[] without = PaintByMaterial(art.Px, art.N, art.N, art.Press(90f, 170f)), with = PaintByMaterial(art.Px, art.N, art.N, art.Press(90f, 170f), cloth: art.Island);
                check(art.Band(without) < 0.5 || art.Ground(without) > 0.5, $"{name}(場面の確かめ)渡さないと、何も描いていない帯を塗り残すか、背景まで塗る(帯 {art.Band(without):P0}・背景 {art.Ground(without):P0})");
                check(art.InA(with) == 1.0 && art.InB(with) == 1.0 && art.Ground(with) == 0.0, $"{name}渡すと、帯も含めて島の中を全部塗り、離れた背景は塗らない(布 {art.InA(with):P2}・{art.InB(with):P2}・背景 {art.Ground(with):P2})");
                check(art.Navy(with) == 0.0, $"{name}塗らない部品の縁のぼけと、その島が背景に 1 画素だけ掛かった所に、塗った色の線や点を残さない({art.Navy(with):P3})");
                check(art.Frame(with) > 0.99, $"{name}島の分からない部品でも、輪郭で囲まれた中は塗る({art.Frame(with):P1})");
            }
            var scene = new ClothByIsland(1, 3f);
            Color32[] done = PaintByMaterial(scene.Px, scene.N, scene.N, scene.Press(90f, 170f), cloth: scene.Island);
            // 帯の色は、布の中のいちばん白い所と同じ。
            int whitest = Enumerable.Range(0, scene.Px.Length).Where(i => ClothByIsland.InA(i % scene.N + 0.5f, i / scene.N + 0.5f) && !ClothByIsland.InBand(i % scene.N + 0.5f, i / scene.N + 0.5f)).OrderByDescending(i => scene.Px[i].r).ThenBy(i => i).First();
            Color32 band = done[170 * scene.N + 147], white = done[whitest];
            int off = Math.Max(Math.Abs(band.r - white.r), Math.Max(Math.Abs(band.g - white.g), Math.Abs(band.b - white.b)));
            check(off <= 2, $"布の場所: 帯に塗る色は、布の中のいちばん白い所と同じ(差 {off} 階調)");
            Color32[] navy = PaintByMaterial(scene.Px, scene.N, scene.N, scene.Press(380f, 150f));
            check(navy.SequenceEqual(PaintByMaterial(scene.Px, scene.N, scene.N, scene.Press(380f, 150f), cloth: scene.Island)), "布の場所: 背景と違う色の部品を押したときは、渡しても変わらない");
            Color32[] ground = PaintByMaterial(scene.Px, scene.N, scene.N, scene.Press(10f, 10f), cloth: scene.Island);
            check(scene.Ground(ground) == 1.0, $"布の場所: 背景そのものを押したら、背景を塗る({scene.Ground(ground):P1})");
            bool[] inBand = Enumerable.Range(0, scene.Px.Length).Select(i => ClothByIsland.InBand(i % scene.N + 0.5f, i / scene.N + 0.5f)).ToArray();
            Color32[] excluded = PaintByMaterial(scene.Px, scene.N, scene.N, scene.Press(90f, 170f), excluded: inBand, cloth: scene.Island);
            check(scene.Band(excluded) == 0.0, $"布の場所: 帯に除外マスクを掛けると塗らない({scene.Band(excluded):P1})");
            // 連続領域: 背景と同じ色の布どうしは、地図の上では背景を通してつながっているが、背景を残すなら、押した布だけを塗る。
            ColorZone connected = scene.Press(90f, 170f);
            connected.useFloodFill = true;
            connected.seedUV = connected.sampleUV;
            Color32[] one = PaintByMaterial(scene.Px, scene.N, scene.N, connected, cloth: scene.Island);
            check(scene.InA(one) == 1.0 && scene.InB(one) == 0.0, $"布の場所: 連続領域では、背景をはさんで離れた布を塗らない(押した布 {scene.InA(one):P1}・離れた布 {scene.InB(one):P1})");
            for (int t = 1; t < 4; t++) {
                int tx = (t & 2) != 0 ? scene.N - 1 - 90 : 90, ty = (t & 1) != 0 ? scene.N - 1 - 170 : 170;
                Color32[] turned = FlipOrient(scene.Px, scene.N, scene.N, t);
                Color32[] back = FlipOrient(PaintByMaterial(turned, scene.N, scene.N, PressAt(turned, scene.N, scene.N, tx, ty), cloth: FlipOrient(scene.Island, scene.N, scene.N, t)), scene.N, scene.N, t);
                int differ = back.Where((v, i) => !v.Equals(done[i])).Count();
                check(differ == 0, $"布の場所: 絵と布の場所の向き({t})を変えても、同じ所を塗る(違う画素 {differ})");
            }
        }

        // 操作中(縮小した絵)でも、確定と同じ所を塗り、同じ所を残す。
        private static unsafe void CheckGroundLeftWhileDragging(Action<bool, string> check) {
            var art = new ClothByIsland(4, 3f);
            ColorZone zone = art.Press(90f, 170f);
            zone.EnsureId();
            var zones = new List<ColorZone> { zone };
            var settings = new SettingsCfg().ToRecolorSettings();
            MaskSnapshot masks = MaskSnapshot.FromBuffers(art.N, art.N, null, null, null, art.Island);
            PixelProcessor.ComputeFitSize(art.N, art.N, IrocaConsts.Preview.ProxyMaxSize, out int w, out int h, out float scale);
            Color32[] small = PixelProcessor.BoxDownsample(art.Px, art.N, art.N, w, h, scale), confirmed = (Color32[])art.Px.Clone(), dragged = null;
            try {
                using var full = new SelectionCache();
                using var proxy = new SelectionCache();
                PixelProcessor.ProcessPixelsArray(confirmed, art.N, art.N, masks, zones, settings, default, selectionCache: full, sourcePixels: art.Px);
                fixed (Color32* source = art.Px) {
                    foreach ((float red, float tolerance) in new[] { (0.7f, 1f), (0.15f, 1f), (0.6f, 0.9f), (0.6f, 1f) }) {      // 色だけ・許容範囲を動かして戻すコマも、控えから正しく塗る
                        zone.targetColor = new Color(red, 0.4f, 0.5f);
                        zone.tolerance = ZonesJsonDefaults.Tolerance * tolerance;
                        dragged = (Color32[])small.Clone();
                        PixelProcessor.ProxyFromFull from = PixelProcessor.TryCreateProxyFromFull(source, art.N, art.N, in settings, masks, full, zones);
                        PixelProcessor.ProcessPixelsArray(dragged, w, h, masks, zones, settings, default, selectionCache: proxy, sourcePixels: small, proxyFrom: from);
                    }
                }
                Color32[] again = (Color32[])art.Px.Clone(), fresh = (Color32[])art.Px.Clone();
                PixelProcessor.ProcessPixelsArray(again, art.N, art.N, masks, zones, settings, default, selectionCache: full, sourcePixels: art.Px);
                PixelProcessor.ProcessPixelsArray(fresh, art.N, art.N, masks, zones, settings, default);
                check(again.SequenceEqual(fresh), "布の場所(操作の後): 控えを使った確定が、最初から計算した物と同じ");
                confirmed = again;
            } finally {
                masks.Release();
            }
            check(art.InA(confirmed) == 1.0 && art.Ground(confirmed) == 0.0 && art.Navy(confirmed) == 0.0, $"布の場所(操作中): 場面では、確定が島の中だけを塗る(布 {art.InA(confirmed):P2}・背景 {art.Ground(confirmed):P2}・紺のまわり {art.Navy(confirmed):P3})");
            Color32[] want = PixelProcessor.BoxDownsample(confirmed, art.N, art.N, w, h, scale);
            int apart = 0, far = 0;
            for (int i = 0; i < want.Length; i++) {
                int off = Math.Max(Math.Abs(want[i].r - dragged[i].r), Math.Max(Math.Abs(want[i].g - dragged[i].g), Math.Abs(want[i].b - dragged[i].b)));
                apart = Math.Max(apart, off);
                far += off > 16 ? 1 : 0;
            }
            check(far <= want.Length / 1000, $"布の場所(操作中): 操作中のコマが、確定の絵を縮めた物と揃う(16 階調より違う画素 {far} / {want.Length}・最大 {apart})");
        }

        // 灰色の背景の、灰色の布。島の外に、同じ素材の明るい描き込みが広くある。明るさの基準は、アバターに写る島の中の画素だけで決める(描き込みの明るさに引かれて、布が暗く塗られない)。
        private static void CheckAnchorInIslandsOnly(Action<bool, string> check) {
            const int N = 512;
            Color32[] Art(bool bright) {
                var px = new Color32[N * N];
                for (int i = 0; i < px.Length; i++) {
                    int x = i % N, y = i / N;
                    int level = x >= 60 && x < 220 && y >= 60 && y < 220 ? 129 - (x + y) / 40 % 3 : bright && x >= 300 && x < 480 && y >= 250 && y < 470 ? 129 + Math.Min(90, (x - 300) * 2) : 129;
                    px[i] = new Color32((byte)level, (byte)level, (byte)level, 255);
                }
                return px;
            }
            bool[] island = Enumerable.Range(0, N * N).Select(i => i % N >= 60 && i % N < 220 && i / N >= 60 && i / N < 220).ToArray();
            Color32[] plain = Art(false), lit = Art(true);
            Color32 a = PaintByMaterial(plain, N, N, PressAt(plain, N, N, 140, 140), cloth: island)[140 * N + 140], b = PaintByMaterial(lit, N, N, PressAt(lit, N, N, 140, 140), cloth: island)[140 * N + 140];
            int off = Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b)));
            check(off <= 3, $"布の場所: 島の外の明るい描き込みがあっても、布の色は変わらない(差 {off} 階調。{a.r},{a.g},{a.b} と {b.r},{b.g},{b.b})");
        }

        // 部品ごとの色で、すき間を塗りつぶした絵(4 つの区画)。背景と言える 1 つの色が無いので、渡しても変わらない(1 つの区画のすき間だけが元の色で残ると、塗り残しに見える)。
        private static void CheckFilledGaps(Action<bool, string> check) {
            const int N = 512;
            var fills = new[] { new Color32(184, 64, 99, 255), new Color32(228, 92, 128, 255), new Color32(210, 78, 112, 255), new Color32(240, 120, 150, 255) };
            var px = new Color32[N * N];
            var island = new bool[N * N];
            for (int i = 0; i < px.Length; i++) {
                int x = i % N, y = i / N, k = (x >= N / 2 ? 1 : 0) + (y >= N / 2 ? 2 : 0), u = x % (N / 2), v = y % (N / 2);
                island[i] = u >= 40 && u < 200 && v >= 40 && v < 200;
                Color32 fill = fills[k];
                int dark = island[i] ? (u + v) / 12 % 4 : 0;
                px[i] = new Color32((byte)(fill.r - dark), (byte)(fill.g - dark), (byte)(fill.b - dark), 255);
            }
            check(PaintByMaterial(px, N, N, PressAt(px, N, N, 120, 120)).SequenceEqual(PaintByMaterial(px, N, N, PressAt(px, N, N, 120, 120), cloth: island)), "布の場所: 部品ごとの色ですき間を塗りつぶした絵では、渡しても変わらない");
        }
    }
}
