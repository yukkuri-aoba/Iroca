// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// 新しい選択(T5。0.5.0 の作り直し)の領域の地図を確かめる口: --regions(領域・色の塊・素材を書き出す)と --regionselftest。
// T5 の枝(b5ed3711)の Harness.cs から移したもの。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        private static unsafe int RunRegions(string[] args)
        {
            var (w, h, rgba) = ReadRaw(args[1], 4);
            string prefix = args[2];
            var settings = RegionMapSettings.Default;
            if (args.Length >= 6)
            {
                settings.StepMax = int.Parse(args[3]);
                settings.WidthMax = int.Parse(args[4]);
                settings.MinArea = int.Parse(args[5]);
            }
            var sw = Stopwatch.StartNew();
            IrocaNativeMemory.ResetPeaks();
            fixed (byte* p = rgba)
            using (var map = RegionMap.Build((Color32*)p, w, h, settings))
            {
                long ms = sw.ElapsedMilliseconds;
                long peakWork = IrocaNativeMemory.PeakBytesOf(NativeUsage.Work);
                long peakSelection = IrocaNativeMemory.PeakBytesOf(NativeUsage.Selection);
                using (var fs = new FileStream(prefix + "_labels.raw", FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(w);
                    bw.Write(h);
                    bw.Write(new ReadOnlySpan<byte>(map.Labels, w * h * sizeof(int)));
                }
                using (var fs = new FileStream(prefix + "_mix.raw", FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(w);
                    bw.Write(h);
                    bw.Write(new ReadOnlySpan<byte>(map.Mix, w * h));
                }
                using (var fs = new FileStream(prefix + "_regions.bin", FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs))
                {
                    for (int r = 1; r <= map.RegionCount; r++)
                    {
                        RegionInfo info = map.Regions[r];
                        bw.Write(info.Area); bw.Write(info.InteriorArea);
                        bw.Write(info.MinX); bw.Write(info.MinY); bw.Write(info.MaxX); bw.Write(info.MaxY);
                        bw.Write(info.R); bw.Write(info.G); bw.Write(info.B);
                        bw.Write(info.BoxMin); bw.Write(info.BoxMax);
                    }
                }
                using (var fs = new FileStream(prefix + "_adj.bin", FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs))
                {
                    for (int pair = 0; pair < map.AdjacencyCount; pair++)
                    {
                        RegionAdjacency e = map.Adjacency[pair];
                        bw.Write(e.A); bw.Write(e.B); bw.Write(e.Contact); bw.Write(e.MixtureContact); bw.Write(e.SoftContact);
                    }
                }
                // 7 つ目の引数(radius をカンマで区切る): 半径ごとの色の塊を <outPrefix>_clusters_<i>.bin に(領域 1 から順の塊の番号)。
                var clusterCounts = new List<int>();
                long clusterMs = 0;
                if (args.Length >= 7)
                {
                    var radii = args[6].Split(',');
                    for (int k = 0; k < radii.Length; k++)
                    {
                        var csw = Stopwatch.StartNew();
                        var clusters = ColorClusters.Build(map, float.Parse(radii[k], System.Globalization.CultureInfo.InvariantCulture));
                        clusterMs = Math.Max(clusterMs, csw.ElapsedMilliseconds);
                        clusterCounts.Add(clusters.Count);
                        using var fs = new FileStream(prefix + $"_clusters_{k}.bin", FileMode.Create, FileAccess.Write);
                        using var bw = new BinaryWriter(fs);
                        for (int r = 1; r <= map.RegionCount; r++) bw.Write(clusters.ClusterOfRegion[r]);
                    }
                }
                // 素材の地図(L2)。領域 1 から順の素材の番号を <outPrefix>_materials.bin に。
                var matSw = Stopwatch.StartNew();
                var materials = MaterialMap.Build(map);
                long materialMs = matSw.ElapsedMilliseconds;
                using (var fs = new FileStream(prefix + "_materials.bin", FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs))
                {
                    for (int r = 1; r <= map.RegionCount; r++) bw.Write(materials.MaterialOfRegion[r]);
                }
                File.WriteAllText(prefix + "_info.json", JsonSerializer.Serialize(new
                {
                    w, h,
                    clusterCounts, clusterMs,
                    materialCount = materials.Count, materialMs,
                    stepMax = settings.StepMax, widthMax = settings.WidthMax, minArea = settings.MinArea,
                    regions = map.RegionCount, flat = map.FlatCount,
                    smallPixels = map.SmallPixels, mixturePixels = map.MixturePixels,
                    adjacency = map.AdjacencyCount,
                    ms, phaseMs = map.PhaseMs, peakWork, peakSelection,
                    stepHistogram = map.StepHistogram,
                }));
            }
            return 0;
        }

        // 背景の印の答え: 隣との差が 1 階調以内の画素を順に辿って面を求め、4 辺すべてに届く面に過半が入る領域を選ぶ(RegionMap.Background の作りとは別の求め方)。
        private static unsafe bool[] BackgroundByPixels(Color32[] px, int w, int h, RegionMap map) {
            var seen = new bool[px.Length];
            var stack = new Stack<int>();
            for (int s = 0; s < px.Length; s++) {
                if (seen[s] || px[s].a == 0) {
                    continue;
                }
                var member = new List<int>();
                int sides = 0;
                seen[s] = true;
                stack.Push(s);
                while (stack.Count > 0) {
                    int i = stack.Pop(), x = i % w, y = i / w;
                    member.Add(i);
                    sides |= (x == 0 ? 1 : 0) | (x == w - 1 ? 2 : 0) | (y == 0 ? 4 : 0) | (y == h - 1 ? 8 : 0);
                    foreach (int j in new[] { x > 0 ? i - 1 : -1, x + 1 < w ? i + 1 : -1, y > 0 ? i - w : -1, y + 1 < h ? i + w : -1 }) {
                        if (j < 0 || seen[j] || px[j].a == 0 || Math.Abs(px[i].r - px[j].r) > 1 || Math.Abs(px[i].g - px[j].g) > 1
                            || Math.Abs(px[i].b - px[j].b) > 1 || Math.Abs(px[i].a - px[j].a) > 1) {
                            continue;
                        }
                        seen[j] = true;
                        stack.Push(j);
                    }
                }
                if (sides != 15) {
                    continue;
                }
                if (DrawnToTheEdges(px, w, h, member)) {
                    return null;
                }
                var count = new int[map.RegionCount + 1];
                foreach (int i in member) {
                    count[map.Labels[i]]++;
                }
                var background = new bool[map.RegionCount + 1];
                for (int r = 1; r <= map.RegionCount; r++) {
                    background[r] = count[r] * 2 >= map.Regions[r].Area;
                }
                return background;
            }
            return null;
        }

        // 4 辺に届く面が、余白ではなく端まで描いた部品か。いちばん多い色から 2 階調以内の画素(塗りつぶしの地)の輪郭の過半が、同じ面のほかの画素へ続く。
        private static bool DrawnToTheEdges(Color32[] px, int w, int h, List<int> member) {
            var pixels = new SortedDictionary<int, int>();
            foreach (int i in member) {
                int color = px[i].r | (px[i].g << 8) | (px[i].b << 16);
                pixels.TryGetValue(color, out int n);
                pixels[color] = n + 1;
            }
            int most = pixels.Values.Max(), ground = pixels.First(p => p.Value == most).Key;
            var kind = new int[px.Length];
            foreach (int i in member) {
                bool near = Math.Abs(px[i].r - (ground & 255)) <= 2 && Math.Abs(px[i].g - ((ground >> 8) & 255)) <= 2 && Math.Abs(px[i].b - (ground >> 16)) <= 2;
                kind[i] = near ? 2 : 1;
            }
            int smooth = 0, visible = 0;
            for (int i = 0; i < px.Length; i++) {
                foreach (int j in new[] { i % w + 1 < w ? i + 1 : -1, i / w + 1 < h ? i + w : -1 }) {
                    if (j < 0 || px[i].a == 0 || px[j].a == 0 || (kind[i] == 2) == (kind[j] == 2)) {
                        continue;
                    }
                    if (kind[i] + kind[j] == 3) {
                        smooth++;
                    } else {
                        visible++;
                    }
                }
            }
            return smooth + visible > 0 && smooth >= visible;
        }

        /// <summary>
        /// --regionselftest: RegionMap を合成画像で確かめる。平塗り 2 色・1 画素の縁の混色・長いグラデの帯・透明に囲まれた島・
        /// 細い線と小さな点。終わったときに領域の用途の量が元へ戻ること。
        /// </summary>
        private static unsafe int RunRegionSelfTest()
        {
            int fails = 0;
            void Check(bool cond, string label)
            {
                Console.WriteLine($"REGIONSELFTEST {(cond ? "PASS" : "FAIL")} {label}");
                if (!cond) fails++;
            }
            long live0 = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            Color32 Rgb(int r, int g, int b) => new Color32((byte)r, (byte)g, (byte)b, 255);
            RegionMap Build(Color32[] px, int w, int h, RegionMapSettings s)
            {
                fixed (Color32* p = px) return RegionMap.Build(p, w, h, s);
            }
            var s0 = new RegionMapSettings { StepMax = 12, SoftStepMax = 12, WidthMax = 32, MinArea = 16 };
            const int N = 64;

            // 平塗り 2 色の硬い境目
            var two = new Color32[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                    two[y * N + x] = x < N / 2 ? Rgb(200, 30, 30) : Rgb(30, 30, 200);
            using (var m = Build(two, N, N, s0))
            {
                Check(m.RegionCount == 2, "硬い境目で 2 領域");
                Check(m.Labels[0] != m.Labels[N - 1], "左右で別の領域");
                Check(m.SmallPixels == 0, "小さな塊が無い");
                Check(m.AdjacencyCount == 1 && m.Adjacency[0].Contact == N && m.Adjacency[0].MixtureContact == 0, "隣接は 1 組で辺は高さの数");
                Check(m.Adjacency[0].SoftContact == 0, "硬い境目はなだらかな接触に入らない");
                int l = m.Labels[0];
                Check(m.Regions[l].Area == N * N / 2 && m.Regions[l].InteriorArea == N * N / 2, "面積");
                Check(Mathf.Abs(m.Regions[l].R - 200f) < 0.01f, "平均の色");
            }

            // 1 画素の縁の混色(50%)。高さが MinArea 以上だと縁の列が領域になるので、列を点線にして小さな塊にする
            var seam = (Color32[])two.Clone();
            for (int y = 0; y < N; y += 2) seam[y * N + N / 2] = Rgb(115, 30, 115);
            using (var m = Build(seam, N, N, s0))
            {
                Check(m.RegionCount == 2, "縁の混色は領域にならない");
                Check(m.MixturePixels == N / 2 && m.SmallPixels == N / 2, "縁の画素は全部混色");
                Check(m.MixtureIndex[0] == N / 2, "混色の画素の位置を覚える");
                Check(m.MixturePartner[0] > 0 && m.MixturePartner[0] != m.Labels[N / 2], "混色の相手は割り当てなかった側の領域");
                int mixValue = m.Mix[N / 2];
                Check(mixValue >= 128 && mixValue <= 140, "被覆率はおよそ半分");
                Check(m.Labels[N / 2] > 0, "縁の画素はどちらかの領域に入る");
                Check(m.AdjacencyCount == 1 && m.Adjacency[0].MixtureContact > 0, "混色の接触を数える");
            }

            // 長いグラデ(1 画素 1 階調): 幅の上限で帯に分かれ、上限が無ければ 1 つ
            var grad = new Color32[256 * 8];
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 256; x++)
                    grad[y * 256 + x] = Rgb(x, x, x);
            using (var m = Build(grad, 256, 8, s0))
            {
                Check(m.RegionCount >= 8 && m.RegionCount <= 32, $"グラデは帯に分かれる({m.RegionCount})");
                bool allSoft = m.AdjacencyCount > 0;
                for (int pair = 0; pair < m.AdjacencyCount; pair++) allSoft &= m.Adjacency[pair].SoftContact == m.Adjacency[pair].Contact;
                Check(allSoft, "帯の境目は全部なだらかな接触");
                bool narrow = true;
                for (int r = 1; r <= m.RegionCount; r++)
                    narrow &= (m.Regions[r].BoxMax & 255) - (m.Regions[r].BoxMin & 255) <= 32;
                Check(narrow, "どの帯も色の幅が上限以下");
            }
            var wide = s0;
            wide.WidthMax = 255;
            using (var m = Build(grad, 256, 8, wide))
                Check(m.RegionCount == 1, "幅の上限が無ければグラデは 1 領域");

            // 透明と、透明に囲まれた小さな島
            var island = new Color32[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                    island[y * N + x] = new Color32(0, 0, 0, 0);
            for (int y = 2; y < 4; y++)
                for (int x = 2; x < 4; x++)
                    island[y * N + x] = Rgb(10, 200, 10);
            using (var m = Build(island, N, N, s0))
            {
                Check(m.Labels[0] == 0, "透明は 0");
                Check(m.RegionCount == 1 && m.Regions[1].Area == 4, "透明に囲まれた島は小さくても領域");
            }

            // 透明な所にも絵が続いている布(縁のにじみ止め・α を透明度に使わないテクスチャ)は、透明な所も同じ布として塗る。透明な塗りつぶしの色(過半の色)だけが領域に入らない。
            for (int fill = 0; fill < 2; fill++) {
                for (int i = 0; i < island.Length; i++) {
                    int x = i % N, y = i / N, light = x / 4;
                    bool cloth = fill == 0 || y < 24;
                    island[i] = cloth ? new Color32((byte)(60 + light), (byte)(120 + light), (byte)(160 + light), (byte)(y < 16 ? 255 : 0)) : new Color32(0, 0, 0, 0);
                }
                using (var m = Build(island, N, N, s0)) {
                    var clothZone = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(67f / 255f, 127f / 255f, 167f / 255f, 1f), sampleUV = new Vector2(30.5f / N, 5.5f / N) };
                    bool[] chosen = MaterialMap.Build(m, m.Background).SelectedRegions(clothZone, N, N);
                    int left = 0, filled = 0;
                    for (int i = 0; i < island.Length; i++) {
                        left += island[i].r > 0 && !chosen[m.Labels[i]] ? 1 : 0;
                        filled += island[i].r == 0 && m.Labels[i] != 0 ? 1 : 0;
                    }
                    Check(left == 0 && filled == 0, $"透明な所へ続く布は、塗りつぶし{(fill == 0 ? "が無くても" : "の手前まで")}塗る(塗り残し {left}・領域に入った塗りつぶし {filled})");
                }
            }
            // 透明な塗りつぶしの色を、画素から直に数えた過半の色と比べる(過半ちょうど・無し・行ごとに色の偏りが違う絵)。
            for (int seed = 0; seed < 12; seed++) {
                var random = new System.Random(seed);
                var count = new Dictionary<int, int>();
                int clear = 0;
                for (int i = 0; i < island.Length; i++) {
                    int color = random.Next(100) < 30 + seed * 3 || i / N % 5 == seed % 5 ? 0 : 40 * random.Next(1, 4);
                    island[i] = new Color32((byte)color, 7, 9, (byte)(random.Next(4) == 0 ? 255 : 0));
                    if (island[i].a == 0) {
                        clear++;
                        count[color] = count.TryGetValue(color, out int c) ? c + 1 : 1;
                    }
                }
                using (var m = Build(island, N, N, s0)) {
                    int wrong = 0;
                    for (int i = 0; i < island.Length; i++) {
                        bool isFill = island[i].a == 0 && 2 * count[island[i].r] > clear;
                        wrong += isFill != (m.Labels[i] == 0) ? 1 : 0;
                    }
                    Check(wrong == 0, $"透明な塗りつぶし: 過半の色の画素だけが領域に入らない(種 {seed}・食い違い {wrong})");
                }
            }

            // 白の中の細い線(領域になる)と小さな点(周りへ入る)
            var line = new Color32[N * N];
            for (int i = 0; i < line.Length; i++) line[i] = Rgb(240, 240, 240);
            for (int x = 8; x < 56; x++) line[32 * N + x] = Rgb(20, 20, 20);
            line[8 * N + 8] = Rgb(120, 40, 40);
            using (var m = Build(line, N, N, s0))
            {
                Check(m.RegionCount == 2, "細い線は領域・小さな点は領域にならない");
                Check(m.Labels[32 * N + 20] != m.Labels[0], "線は別の領域");
                Check(m.Labels[8 * N + 8] == m.Labels[0], "点は周りの領域へ");
                Check(m.Mix[8 * N + 8] == RegionMap.MixThin, "点は細い塊の印");
            }

            // 素材の地図: 色の離れた 2 色は別の素材、同じ色は離れていても同じ素材、白と黒は明度の谷で別の素材
            var mats = new Color32[N * N];
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    int cell = (x < N / 2 ? 0 : 1) + (y < N / 2 ? 0 : 2);
                    mats[y * N + x] = cell == 0 ? Rgb(200, 30, 30) : cell == 1 ? Rgb(30, 30, 200)
                        : cell == 2 ? Rgb(255, 255, 255) : Rgb(20, 20, 20);
                }
            }
            for (int x = 0; x < 8; x++)
                for (int y = 0; y < 8; y++)
                    mats[(N / 2 + 8 + y) * N + 8 + x] = Rgb(200, 30, 30);   // 白の中の、離れた同じ赤
            using (var m = Build(mats, N, N, s0))
            {
                var map = MaterialMap.Build(m);
                int red = m.Labels[0], blue = m.Labels[N - 1], white = m.Labels[(N - 1) * N], black = m.Labels[(N - 1) * N + N - 1];
                int farRed = m.Labels[(N / 2 + 10) * N + 10];
                Check(map.MaterialOfRegion[red] != map.MaterialOfRegion[blue], "赤と青は別の素材");
                Check(map.MaterialOfRegion[white] != map.MaterialOfRegion[black], "白と黒は明度の谷で別の素材");
                Check(map.MaterialOfRegion[red] != map.MaterialOfRegion[white], "赤と白は別の素材");
                Check(map.MaterialOfRegion[red] == map.MaterialOfRegion[farRed], "離れた同じ赤は同じ素材");
                Check(map.PickMaterial(red, null) == map.MaterialOfRegion[red], "AI 提案が無ければクリックの素材");
                var evidence = new float[m.RegionCount + 1];
                evidence[blue] = 1000f;
                Check(map.PickMaterial(red, evidence) == map.MaterialOfRegion[red], "面をクリックしたら、提案が別の素材だけを覆っていても乗り換えない");

                var zone = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(200f / 255f, 30f / 255f, 30f / 255f, 1f) };
                var selected = map.SelectedRegions(zone, N, N);
                Check(selected[red] && selected[farRed], "スポイト色の素材は場所によらず選ぶ");
                Check(!selected[blue] && !selected[white], "別の素材は選ばない");
                zone.seedUV = new Vector2(0.1f, 0.1f);
                selected = map.SelectedRegions(zone, N, N);
                Check(selected[red] && !selected[farRed], "シードがあれば、シードからつながる領域だけ");
                zone.seedUV = new Vector2(-1f, -1f);

                var tuned = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(30f / 255f, 30f / 255f, 200f / 255f, 1f), sampleUV = new Vector2(0.9f, 0.1f) };
                map.TuneZone(tuned, N, N, null, 0, 0);
                Check(map.SelectedRegions(tuned, N, N)[blue], "自動調整の後もクリックの素材");
                Check(tuned.materialTube == null, "AI 提案が無ければ素材を絞らない");
            }

            // つまみ(許容範囲)を上げても、余白(4 辺に届く最大の 1 階調一様な面)は広げる候補に入れない。クリックが余白なら従来どおり。許容範囲が既定以下なら余白の有無で変わらない。
            var withMargin = new Color32[N * N];
            for (int i = 0; i < withMargin.Length; i++) {
                withMargin[i] = Rgb(250, 250, 250);
            }
            for (int y = 16; y < 48; y++) {
                for (int x = 16; x < 48; x++) {
                    withMargin[y * N + x] = x < 32 ? Rgb(200, 30, 30) : Rgb(235, 200, 200);
                }
            }
            using (var m = Build(withMargin, N, N, s0)) {
                bool[] background = m.Background;
                int margin = m.Labels[0], card = m.Labels[20 * N + 20];
                Check(background != null && background[margin] && !background[card], "余白は 4 辺に届く一様な面だけ");
                var plain = MaterialMap.Build(m);
                var aware = MaterialMap.Build(m, background);
                var cardZone = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(200f / 255f, 30f / 255f, 30f / 255f, 1f), sampleUV = new Vector2(20.5f / N, 20.5f / N) };
                var a0 = plain.SelectedRegions(cardZone, N, N);
                var b0 = aware.SelectedRegions(cardZone, N, N);
                bool same = true;
                for (int r = 1; r <= m.RegionCount; r++) {
                    same &= a0[r] == b0[r];
                }
                Check(same, "許容範囲が既定なら、余白の有無で選択は変わらない");
                cardZone.tolerance = 0.9f;
                Check(!aware.SelectedRegions(cardZone, N, N)[margin], "つまみを上げても余白は広げる候補に入れない");
                var marginZone = new ColorZone { tolerance = 0.9f, sampleColor = new Color(250f / 255f, 250f / 255f, 250f / 255f, 1f), sampleUV = new Vector2(0.5f / N, 0.5f / N) };
                var ma = aware.SelectedRegions(marginZone, N, N);
                var mp = plain.SelectedRegions(marginZone, N, N);
                same = true;
                for (int r = 1; r <= m.RegionCount; r++) {
                    same &= ma[r] == mp[r];
                }
                Check(same && ma[margin], "クリックが余白なら従来どおり");
            }

            // 純白の余白に、線で縁取られた白い布の裾だけが、線なしで接している。裾は余白とほとんど同じ色でも余白とは別の領域になり、布を押せば裾まで塗られ、余白は塗られない。
            for (int i = 0; i < withMargin.Length; i++) {
                int x = i % N, y = i / N;
                withMargin[i] = x < 16 || x >= 48 || y < 16 || y >= 48 ? Rgb(255, 255, 255) : y < 24 ? Rgb(251, 251, 251) : x < 18 || x >= 46 || y >= 46 ? Rgb(40, 40, 40) : Rgb(236, 236, 236);
            }
            using (var m = Build(withMargin, N, N, s0)) {
                int margin = m.Labels[0], cloth = m.Labels[35 * N + 30], hem = m.Labels[18 * N + 30];
                Check(margin != hem && m.Background != null && m.Background[margin] && !m.Background[hem], "余白: 余白とほとんど同じ色の裾も、余白とは別の領域になる");
                var clothZone = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(236f / 255f, 236f / 255f, 236f / 255f, 1f), sampleUV = new Vector2(30.5f / N, 35.5f / N) };
                bool[] chosen = MaterialMap.Build(m, m.Background).SelectedRegions(clothZone, N, N);
                Check(chosen[cloth] && chosen[hem], $"余白: 布を押すと、余白に接する裾まで塗る(布 {chosen[cloth]}・裾 {chosen[hem]})");
            }

            // 端まで描いた体(下地で塗りつぶした上に、ぼかして陰影を描く)は余白ではない。線で囲まれた、体と同じ色の別の板を押しても、体は塗られる。
            for (int i = 0; i < withMargin.Length; i++) {
                int x = i % N, y = i / N, light = Math.Clamp(Math.Abs((x + y) % 40 - 20) - 4, 0, 12);
                bool frame = x >= 20 && x < 44 && y >= 20 && y < 44, panel = x >= 23 && x < 41 && y >= 23 && y < 41;
                withMargin[i] = panel ? Rgb(200, 110, 100) : frame ? Rgb(40, 30, 30) : Rgb(200 + light, 110 + light, 100 + light);
            }
            using (var m = Build(withMargin, N, N, s0)) {
                var panelZone = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(200f / 255f, 110f / 255f, 100f / 255f, 1f), sampleUV = new Vector2(30.5f / N, 30.5f / N) };
                bool[] chosen = MaterialMap.Build(m, m.Background).SelectedRegions(panelZone, N, N);
                int left = 0;
                for (int i = 0; i < withMargin.Length; i++) {
                    left += withMargin[i].r >= 200 && !chosen[m.Labels[i]] ? 1 : 0;
                }
                Check(m.Background == null && left == 0, $"余白: 端までぼかして描いた体は余白とみなさず、同じ色の板を押せば体も塗る(背景 {(m.Background != null ? "あり" : "なし")}・塗り残し {left})");
            }

            // 地図は並列の帯の分け方に依らず、背景の印は「1 階調以内でつながる画素の面のうち、4 辺すべてに届く面(端まで描いた部品を除く)」を画素から直に求めたものと同じ。
            int backgrounds = 0;
            for (int seed = 0; seed < 6; seed++) {
                const int RW = 150, RH = 200;
                var rng = new System.Random(seed);
                var framed = new Color32[RW * RH];
                for (int y = 0; y < RH; y++) {
                    for (int x = 0; x < RW; x++) {
                        int cell = ((x / 23) * 7 + (y / 17) * 5 + seed) % 6;
                        bool frame = x < 6 || y < 6 || x >= RW - 6 || y >= RH - 6;
                        int n = rng.Next(seed % 3 + 1);
                        framed[y * RW + x] = frame || cell == 0 ? Rgb(120 + n, 121, 119) : Rgb(60 + cell * 12 + n, 90 + n, 40 + cell * 20);
                        if (!frame && rng.Next(60) == 0) {
                            framed[y * RW + x] = rng.Next(2) == 0 ? Rgb(rng.Next(256), rng.Next(256), 10) : new Color32(0, 0, 0, 0);
                        }
                    }
                }
                int saved = CoreParallelism.Override;
                try {
                    CoreParallelism.Override = 1;
                    using var one = Build(framed, RW, RH, s0);
                    CoreParallelism.Override = 6;
                    using var many = Build(framed, RW, RH, s0);
                    bool sameMap = one.RegionCount == many.RegionCount && one.AdjacencyCount == many.AdjacencyCount;
                    for (int i = 0; sameMap && i < framed.Length; i++) {
                        sameMap = one.Labels[i] == many.Labels[i] && one.Mix[i] == many.Mix[i];
                    }
                    Check(sameMap, $"地図は並列の帯の数に依らない(種 {seed})");
                    bool[] want = BackgroundByPixels(framed, RW, RH, one);
                    bool sameBackground = true;
                    for (int r = 1; r <= one.RegionCount; r++) {
                        bool expected = want != null && want[r];
                        sameBackground &= (one.Background != null && one.Background[r]) == expected && (many.Background != null && many.Background[r]) == expected;
                    }
                    backgrounds += want != null ? 1 : 0;
                    Check(sameBackground, $"背景の印は、画素の面から直に求めたものと同じ(種 {seed}・背景 {(want != null ? "あり" : "なし")})");
                } finally {
                    CoreParallelism.Override = saved;
                }
            }

            Check(backgrounds >= 3, $"上の場面の過半に背景がある({backgrounds} / 6)");

            // 根までの道が長い木を並列に平らにしても、どの番号も根を直に指すこと(ほかのスレッドの書き込みで、途中の先祖が残らない)。
            {
                const int Count = 3_000_000;
                int* parent = (int*)System.Runtime.InteropServices.Marshal.AllocHGlobal((IntPtr)((long)Count * sizeof(int)));
                try {
                    int wrong = 0;
                    for (int round = 0; round < 16; round++) {
                        var rng = new System.Random(round);
                        for (int k = 0; k < Count; k++) {
                            parent[k] = Math.Max(0, k - 1 - rng.Next(200));     // 少し前の番号の下に付く。根は 0
                        }
                        RegionMap.PointToRoots(parent, Count, CoreParallelism.Options());
                        for (int k = 0; k < Count; k++) {
                            wrong += parent[k] != 0 ? 1 : 0;
                        }
                    }
                    Check(wrong == 0, $"根までの道が長い木を並列に平らにしても、根でない番号が残らない({wrong})");
                } finally {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)parent);
                }
            }

            // 雑音の乗った広い余白: 1 階調の差でつながる塊が多く、並列に受け持つ束がいくつもできる。何度作っても、1 本ずつ求めた地図と同じこと。
            {
                const int GW = 1300, GH = 900;
                var rng = new System.Random(5);
                var grainy = new Color32[GW * GH];
                for (int y = 0; y < GH; y++) {
                    for (int x = 0; x < GW; x++) {
                        bool part = x % 260 > 200 && y % 180 > 130;
                        grainy[y * GW + x] = part ? Rgb(60 + rng.Next(3), 90, 40) : Rgb(230 + rng.Next(3), 231 + rng.Next(2), 229 + rng.Next(2));
                    }
                }
                int saved = CoreParallelism.Override;
                try {
                    CoreParallelism.Override = 1;
                    using var one = Build(grainy, GW, GH, s0);
                    int marked = one.Background == null ? 0 : Array.FindAll(one.Background, b => b).Length, wrong = 0;
                    CoreParallelism.Override = Math.Max(8, Environment.ProcessorCount);
                    for (int round = 0; round < 8; round++) {
                        using var many = Build(grainy, GW, GH, s0);
                        wrong += one.RegionCount == many.RegionCount && many.Background != null && one.Background.AsSpan().SequenceEqual(many.Background)
                            && new Span<int>(one.Labels, grainy.Length).SequenceEqual(new Span<int>(many.Labels, grainy.Length)) ? 0 : 1;
                    }
                    Check(marked > 0 && wrong == 0, $"雑音の乗った広い余白でも、地図は並列に作っても変わらない(背景の領域 {marked}・違った回 {wrong} / 8)");
                } finally {
                    CoreParallelism.Override = saved;
                }
            }

            // 管: 選んだ素材のなだらかな階調の途中と先は(階調の先の色は追加のサンプルで素材に入れる)、管の幅を超えるだけでは抜けない。戻すのは芯の下端から管の明度の上端までで、その外と硬い境の先は抜けたまま。
            const int RampW = 188, RampH = 16;
            var tubeRamp = new Color32[RampW * RampH];
            var tubeStep = new Color32[RampW * RampH];
            for (int y = 0; y < RampH; y++) {
                for (int x = 0; x < RampW; x++) {
                    tubeRamp[y * RampW + x] = Rgb(200, 80 + Mathf.Clamp(x - 63, 0, 60), 60);
                    tubeStep[y * RampW + x] = x < RampW / 2 ? Rgb(200, 80, 60) : Rgb(200, 140, 60);
                }
            }
            OkLab.RgbToOklab(200f / 255f, 80f / 255f, 60f / 255f, out float coreL, out float coreA, out float coreB);
            OkLab.RgbToOklab(200f / 255f, 140f / 255f, 60f / 255f, out float endL, out float endA, out float endB);
            float[] Tube(float lightHigh) => new[] { (float)MaterialMap.TubeWidthFloor, coreL - 0.3f, lightHigh, coreL, coreA, coreB };
            ColorZone TubeZone(float[] tube) => new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(200f / 255f, 80f / 255f, 60f / 255f, 1f), sampleUV = new Vector2(8.5f / RampW, 8.5f / RampH), materialTube = tube, extraSamples = new System.Collections.Generic.List<Color> { new Color(200f / 255f, 140f / 255f, 60f / 255f, 1f) } };
            var full = Tube(coreL + 0.3f);
            double endOff = MaterialMap.TubeResidual(full, endL, endA, endB, out double endChroma, out _);
            Check(endOff > Math.Max(MaterialMap.TubeWidthFloor, MaterialMap.TubeChromaShare * endChroma), "管の試験: 階調の先は管の幅の外");
            using (var m = Build(tubeRamp, RampW, RampH, s0)) {
                var map = MaterialMap.Build(m);
                int core = m.Labels[8 * RampW + 8], end = m.Labels[8 * RampW + RampW - 8];
                Check(core != end, "管の試験: 階調の両端は別の領域");
                var sel = map.SelectedRegions(TubeZone(full), RampW, RampH);
                bool all = true;
                for (int r = 1; r <= m.RegionCount; r++) all &= sel[r];
                Check(all, "なだらかな階調は、幅だけでは抜けない");
                Check(endL - coreL > 0.08f, "管の試験: 階調の先は明るい");
                var narrow = map.SelectedRegions(TubeZone(Tube(coreL + 0.08f)), RampW, RampH);
                Check(narrow[core] && !narrow[end], "明度の範囲の外は、なだらかにつながっても抜けたまま");
                var rim = map.SelectedRegions(TubeZone(Tube(endL + 0.03f)), RampW, RampH);
                Check(rim[core] && rim[end], "芯の明度の範囲の外でも、管の明度の上端までなら、幅の外の続きが戻る");
            }
            using (var m = Build(tubeStep, RampW, RampH, s0)) {
                var map = MaterialMap.Build(m);
                int core = m.Labels[8 * RampW + 8], end = m.Labels[8 * RampW + RampW - 8];
                var sel = map.SelectedRegions(TubeZone(full), RampW, RampH);
                Check(sel[core] && !sel[end], "硬い境の先の、幅の外の色は抜けたまま");
            }

            // 投票: 縁・点(隣の面へ寄せられる小さな領域)をクリックしたときだけ、AI 提案の中でいちばん多い素材へ移る
            const int Big = 1024, Split = 600;
            var bigImage = new Color32[Big * Big];
            for (int i = 0; i < bigImage.Length; i++) {
                bigImage[i] = Rgb(40, 40, 200);
            }
            for (int y = 0; y < Big; y++) {
                for (int x = 0; x < Split; x++) {
                    bigImage[y * Big + x] = Rgb(200, 30, 30);
                }
            }
            // 赤と青の境をまたぐ小さな紫の塊(縁の色)。隣が 2 つあるので、大きい方の面(赤)へ寄せられる
            for (int y = 100; y < 106; y++) {
                for (int x = Split - 3; x < Split + 3; x++) {
                    bigImage[y * Big + x] = Rgb(120, 35, 115);
                }
            }
            using (var m = Build(bigImage, Big, Big, s0)) {
                var map = MaterialMap.Build(m);
                int edge = m.Labels[102 * Big + Split], red = m.Labels[0], blue = m.Labels[Big - 1];
                Check(edge != red && edge != blue && map.AnchorRegion(edge) == red, "境の小さな塊は、隣の大きい面へ寄せる");
                var evidence = new float[m.RegionCount + 1];
                evidence[blue] = 400000f;   // 提案は青だけを覆う
                Check(map.PickMaterial(edge, evidence) == map.MaterialOfRegion[blue], "縁のクリックで、寄せた先が提案の中で少数なら、提案の中でいちばん多い素材へ");
                Check(map.PickMaterial(red, evidence) == map.MaterialOfRegion[red], "面のクリックは、提案が別の素材だけを覆っていても乗り換えない");
                evidence[red] = 100000f;
                Check(map.PickMaterial(edge, evidence) == map.MaterialOfRegion[red], "寄せた先が提案の中で少数でなければ、その素材");

                var tuned = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(120f / 255f, 35f / 255f, 115f / 255f, 1f), sampleUV = new Vector2((Split + 0.5f) / Big, 102.5f / Big) };
                var votes = new bool[Big * Big];
                for (int i = 0; i < votes.Length; i++) {
                    votes[i] = m.Labels[i] == blue;
                }
                fixed (bool* vp = votes) { map.TuneZone(tuned, Big, Big, vp, Big, Big); }
                var moved = map.SelectedRegions(tuned, Big, Big);
                Check(moved[blue] && !moved[red], "投票で移ったら、地色もスポイト位置も移した素材へ");
                Check(tuned.materialTube == null, "提案の中の領域が 1 つだけなら管を作らない");
            }

            // ツヤ: 囲まれて小さく明るい領域は足す。囲まれていても大きい部品、暗い領域、選択の外の領域は足さない
            const int GlintSize = 2048;
            var glintImage = new Color32[GlintSize * GlintSize];
            for (int y = 0; y < GlintSize; y++)
                for (int x = 0; x < GlintSize; x++)
                {
                    Color32 c = x < GlintSize / 2 ? Rgb(30, 30, 200) : Rgb(200, 30, 30);
                    if (x >= 100 && x < 110 && y >= 100 && y < 110) c = Rgb(70, 70, 240);            // 小さく明るい(彩度は同じ程度): ツヤ
                    if (x >= 150 && x < 160 && y >= 100 && y < 110) c = Rgb(255, 255, 255);          // 真っ白の点: 硬くは選ばない(色移りの升にもならず、白のまま)
                    if (x >= 200 && x < 210 && y >= 100 && y < 110) c = Rgb(5, 5, 20);               // 小さく暗い: 別の物
                    if (x >= 300 && x < 700 && y >= 300 && y < 700) c = Rgb(250, 250, 250);          // 大きく明るい: ロゴ
                    if (x >= GlintSize - 110 && x < GlintSize - 100 && y >= 100 && y < 110) c = Rgb(254, 254, 254);   // 選択の外のツヤ
                    glintImage[y * GlintSize + x] = c;
                }
            using (var m = Build(glintImage, GlintSize, GlintSize, s0))
            {
                var map = MaterialMap.Build(m);
                var z = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(30f / 255f, 30f / 255f, 200f / 255f, 1f), sampleUV = new Vector2(0.05f, 0.01f) };
                var picked = map.SelectedRegions(z, GlintSize, GlintSize, out bool[] glintDecisive);
                Check(picked[m.Labels[105 * GlintSize + 155]] && glintDecisive[m.Labels[105 * GlintSize + 155]], "囲まれた真っ白の点は、ツヤの足し方では仮の選択 E として足される(従来と同じ)");
                map.TintRegions(picked, glintDecisive);   // 升に採った島の E は硬い選択から外れる
                Check(picked[m.Labels[105 * GlintSize + 105]], "彩度が選んだ隣と同じ程度の、囲まれて小さく明るい領域はツヤとして足す");
                Check(!picked[m.Labels[105 * GlintSize + 155]], "囲まれた真っ白の点は硬く選ばない");
                Check(!picked[m.Labels[105 * GlintSize + 205]], "囲まれていても暗い領域は足さない");
                Check(!picked[m.Labels[500 * GlintSize + 500]], "囲まれていても大きい部品は足さない");
                Check(!picked[m.Labels[105 * GlintSize + GlintSize - 105]], "選択の外のツヤは足さない");

                // 追跡: 記録ありでも選択は同じ。ツヤで足した・暗くて足さなかった・別の素材・色移りの升に採って硬い選択から外した、が段と理由で言える
                var tr = new MaterialTrace(m.RegionCount + 1);
                var tracedPicked = map.SelectedRegions(z, GlintSize, GlintSize, out bool[] tracedDecisive, tr);
                var plainPicked = map.SelectedRegions(z, GlintSize, GlintSize, out bool[] plainDecisive);
                Check(tracedPicked.AsSpan().SequenceEqual(plainPicked) && tracedDecisive.AsSpan().SequenceEqual(plainDecisive), "追跡ありでも選択は同じ(ツヤ)");
                int rGlint = m.Labels[105 * GlintSize + 105], rWhiteDot = m.Labels[105 * GlintSize + 155], rDark = m.Labels[105 * GlintSize + 205], rLogo = m.Labels[500 * GlintSize + 500];
                Check((tr.Flags[rGlint] & MaterialTrace.FlagFinal) != 0, "追跡: 選んだ隣と同じ素材のツヤは、最終に選ばれている");
                Check(tr.EnterStage[rWhiteDot] == (byte)MaterialStage.Glint && tr.Reason[rWhiteDot] == (byte)MaterialReason.GlintAdded
                    && (tr.Flags[rWhiteDot] & MaterialTrace.FlagDecisive) != 0 && (tr.Flags[rWhiteDot] & MaterialTrace.FlagFinal) != 0,
                    "追跡: ツヤで足した領域は、入った段 Glint・理由 GlintAdded・仮の選択 E の旗・最終に選ばれた");
                Check(tr.Reason[rDark] == (byte)MaterialReason.GlintDarker && tr.EnterStage[rDark] == 0 && tr.Value[rDark] < tr.Limit[rDark],
                    "追跡: 暗くて足さなかった領域は、理由 GlintDarker(明度 < 隣の平均)");
                Check(tr.Reason[rLogo] == (byte)MaterialReason.GlintTooLarge && tr.Value[rLogo] > tr.Limit[rLogo] && tr.EnterStage[rLogo] == 0,
                    "追跡: 選んだ領域に囲まれた大きい部品は、理由 GlintTooLarge(面積の割合 > 上限)");
                map.TintRegions(tracedPicked, tracedDecisive, tr);
                Check(tr.EnterStage[rWhiteDot] == (byte)MaterialStage.Glint && tr.DropStage[rWhiteDot] == (byte)MaterialStage.Tint && tr.Reason[rWhiteDot] == (byte)MaterialReason.TintTakesGlint && !tracedPicked[rWhiteDot],
                    "追跡: 色移りの升に採った仮の選択 E は、入った段 Glint・外した段 Tint・理由 TintTakesGlint");
            }

            CheckFaces(Check);

            // 帯の画素の地色基準: 塗る帯の画素は、ゾーン全体の基準でなく近い部品の基準で塗る(暗く塗れるときだけ。明るい輪を作らない向き)。
            {
                const int BW = 9, BH = 5, Len = BW * BH;
                const float Zone = 0.3f;
                int* labels = stackalloc int[Len];
                byte* mix = stackalloc byte[Len];
                float* str = stackalloc float[Len];
                ushort* refs = stackalloc ushort[Len];
                ushort none = PixelProcessor.ComponentRef.None, light = PixelProcessor.ComponentRef.Of(153, 160), middle = PixelProcessor.ComponentRef.Of(128, 130),
                    dark = PixelProcessor.ComponentRef.Of(26, 40);
                var scan = new SelectionCache.PostBox { Has = true, MinX = 0, MinY = 0, MaxX = BW - 1, MaxY = BH - 1 };
                ushort[] Run(bool flipX, bool flipY) {
                    for (int y = 0; y < BH; y++) {
                        for (int x = 0; x < BW; x++) {
                            int sx = flipX ? BW - 1 - x : x, sy = flipY ? BH - 1 - y : y;
                            int i = y * BW + x;
                            // 左端の列 = 明るい基準の部品、右端の列 = 暗い基準の部品、右下の隅 = 中くらいの部品、間は帯。
                            refs[i] = sx == 0 ? light : sx < BW - 1 ? none : sy < BH - 1 ? dark : middle;
                            labels[i] = refs[i] == none ? 1 : 0;
                            mix[i] = 0;
                            str[i] = sx == 2 && sy == 0 ? 0f : 1f;
                        }
                    }
                    var band = new PixelProcessor.BandPixels(labels, mix, new[] { false, true }, null, null);
                    PixelProcessor.SpreadComponentRefToBand(str, BW, BH, refs, band, Zone, scan, default);
                    var r = new ushort[Len];
                    for (int y = 0; y < BH; y++) {
                        for (int x = 0; x < BW; x++) {
                            r[y * BW + x] = refs[(flipY ? BH - 1 - y : y) * BW + (flipX ? BW - 1 - x : x)];
                        }
                    }
                    return r;
                }
                ushort[] plain = Run(false, false);
                ushort At(int x, int y) => plain[y * BW + x];
                Check(At(1, 2) == light && At(3, 2) == light, "帯の基準: 近い部品の基準を配る");
                Check(At(4, 0) == light, "帯の基準: 同じ距離なら値の大きい方");
                Check(At(6, 1) == none, "帯の基準: ゾーン全体より暗い基準は配らない(ゾーン全体の基準のまま)");
                Check(At(7, 4) == middle, "帯の基準: 距離が近い方の部品");
                Check(At(2, 0) == none, "帯の基準: 塗らない画素には書かない");
                Check(At(0, 0) == light && At(8, 0) == dark, "帯の基準: 地図にあった画素の値は変えない");
                bool same = true;
                foreach (var f in new[] { (true, false), (false, true), (true, true) }) {
                    same &= plain.AsSpan().SequenceEqual(Run(f.Item1, f.Item2));
                }
                Check(same, "帯の基準: 左右・上下の反転で変わらない");
                CheckSpreadMatchesDefinition(Check);
                CheckComponentRefs(Check);
            }
            CheckPairsMatchDefinition(Check);
            CheckShrinkMatchesDefinition(Check);
            CheckCancelledDrag(Check);
            CheckMixtureOrder(Check);
            CheckDecisionBelongsToItsMap(Check);

            // 操作中(縮小)と確定が一致する: 元の解像度の地図があるときは、操作中の選択を元の解像度で決めて縮小の画素へ写す
            // (ProxyFromFull)。地図が無いときは作らない(null = 縮小の道。最初の 1 回)。同じ画像・同じゾーンで、操作中の変化画素が
            // 確定の出力を同じ縮小の鎖で縮めたものの変化画素と、縮小の道より近く、IoU 0.95 以上で重なる。
            {
                bool prevFlag = DebugCaptureHooks.UseMaterialSelection;
                DebugCaptureHooks.UseMaterialSelection = true;
                try {
                    var zone = new ColorZone { name = "pf", enabled = true, mode = SelectionMode.ColorPick, tolerance = ZonesJsonDefaults.Tolerance,
                        sampleColor = new Color(30f / 255f, 30f / 255f, 200f / 255f, 1f), targetColor = new Color(0.9f, 0.6f, 0.1f, 1f),
                        sampleUV = new Vector2(0.05f, 0.01f) };
                    zone.EnsureId();
                    var zones = new List<ColorZone> { zone };
                    var settings = new SettingsCfg().ToRecolorSettings();
                    PixelProcessor.ComputeFitSize(GlintSize, GlintSize, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float pscale);
                    var fullOut = (Color32[])glintImage.Clone();
                    PixelProcessor.ProcessPixelsArray(fullOut, GlintSize, GlintSize, null, zones, settings, default);
                    var fullSmall = PixelProcessor.BoxDownsample(fullOut, GlintSize, GlintSize, pw, ph, pscale);
                    var rawSmall = PixelProcessor.BoxDownsample(glintImage, GlintSize, GlintSize, pw, ph, pscale);
                    static bool Differs(Color32 a, Color32 b) => Math.Max(Math.Abs(a.r - b.r), Math.Max(Math.Abs(a.g - b.g), Math.Abs(a.b - b.b))) > 2;
                    double IouOf(Color32[] proxyOut) {
                        long inter = 0, uni = 0;
                        for (int i = 0; i < rawSmall.Length; i++) {
                            bool pc = Differs(proxyOut[i], rawSmall[i]), fc = Differs(fullSmall[i], rawSmall[i]);
                            if (pc && fc) { inter++; }
                            if (pc || fc) { uni++; }
                        }
                        return uni == 0 ? 1.0 : inter / (double)uni;
                    }
                    var cache = new SelectionCache();
                    var cold = new List<double>();
                    fixed (Color32* fp = glintImage) {
                        var st = settings;
                        Check(PixelProcessor.TryCreateProxyFromFull(fp, GlintSize, GlintSize, in st, null, cache) == null,
                            "操作中: 元の解像度の地図が無い最初の 1 回は作らない(縮小の道)");
                        var plain = PixelProcessor.BoxDownsample(glintImage, GlintSize, GlintSize, pw, ph, pscale);
                        PixelProcessor.ProcessPixelsArray(plain, pw, ph, null, zones, settings, default, sourcePixels: rawSmall);
                        double iouPlain = IouOf(plain);
                        Color32* scenePx = fp;
                        cache.AcquireScene(GlintSize, GlintSize, () => new PixelProcessor.MaterialScene(scenePx, GlintSize, GlintSize)).Dispose();
                        var from = PixelProcessor.TryCreateProxyFromFull(fp, GlintSize, GlintSize, in st, null, cache);
                        Check(from != null, "操作中: 元の解像度の地図があれば元の解像度で選ぶ");
                        // 地図があっても、このゾーンを元の解像度で一度も選んでいない最初の 1 回は、縮小の道で先に出す(同じ出力)。
                        var firstTime = PixelProcessor.BoxDownsample(glintImage, GlintSize, GlintSize, pw, ph, pscale);
                        PixelProcessor.ProcessPixelsArray(firstTime, pw, ph, null, zones, settings, default, sourcePixels: rawSmall, proxyFrom: from);
                        int unequal = 0;
                        for (int i = 0; i < plain.Length; i++) {
                            if (plain[i].r != firstTime[i].r || plain[i].g != firstTime[i].g || plain[i].b != firstTime[i].b || plain[i].a != firstTime[i].a) {
                                unequal++;
                            }
                        }
                        Check(unequal == 0, $"操作中: 元の解像度で一度も選んでいないゾーンは、縮小の道と同じ出力(違う画素 {unequal})");
                        // 元の解像度で一度選ぶと(確定の処理が控える)、次からは元の解像度で選んで縮める。
                        var fullSel = new float[GlintSize * GlintSize];
                        fixed (float* fullSelPtr = fullSel) {
                            PixelProcessor.SimulateSelection(fp, GlintSize, GlintSize, zone, in st, null, null, fullSelPtr, default, cache);
                        }
                        var viaFull = PixelProcessor.BoxDownsample(glintImage, GlintSize, GlintSize, pw, ph, pscale);
                        PixelProcessor.ProcessPixelsArray(viaFull, pw, ph, null, zones, settings, default, sourcePixels: rawSmall, proxyFrom: from);
                        double iouFull = IouOf(viaFull);
                        Check(iouFull >= 0.95, $"操作中(元の解像度の選択)と確定の変化画素が IoU 0.95 以上で重なる({iouFull:F3})");
                        Check(iouFull >= iouPlain - 1e-9, $"元の解像度の選択は、縮小の道より確定から遠くならない({iouFull:F3} / {iouPlain:F3})");
                    }
                    cache.Dispose();
                } finally {
                    DebugCaptureHooks.UseMaterialSelection = prevFlag;
                }
            }

            // 追跡: 管の段(明度の端・無彩の守り・広げる)。記録ありでも選択は同じ
            {
                const int Q = 1024;
                var img = new Color32[Q * Q];
                // 左 640 列は濃い青から明るい青へのなだらかな傾き(同じ色みで線形の明るさを 2.5 倍まで。明度の分布に谷が無く、同じ素材になる)。右は灰。
                // 灰の中の明るい青の島(x が 900 以上・下の 200 行)は、傾きの明るい端と同じ色で、硬い輪郭で離れた別の面。まわりの黒い線を背景とみなせば
                // 余白で離れた別の部品(管の段が決めたとおりに残る)、みなさなければ、線で囲まれた同じ布の柄の地。
                static byte Enc(double lin) => (byte)Mathf.Clamp(Mathf.RoundToInt((float)(255.0 * (lin <= 0.0031308 ? 12.92 * lin : 1.055 * Math.Pow(lin, 1.0 / 2.4) - 0.055))), 0, 255);
                for (int y = 0; y < Q; y++) {
                    for (int x = 0; x < Q; x++) {
                        if (x < 700 || (x >= 900 && y < 200)) {
                            double s = 1.0 + 1.5 * Math.Min(x, 639) / 639.0;
                            img[y * Q + x] = new Color32(Enc(0.02 * s), Enc(0.02 * s), Enc(0.35 * s), 255);
                        } else if (x >= 892 && y < 208) {
                            img[y * Q + x] = Rgb(0, 0, 0);
                        } else {
                            img[y * Q + x] = Rgb(200, 200, 200);
                        }
                    }
                }
                using (var m = Build(img, Q, Q, s0)) {
                    var ring = new bool[m.RegionCount + 1];
                    ring[m.Labels[10 * Q + 896]] = true;
                    var map = MaterialMap.Build(m, ring);
                    int rDeep = m.Labels[10 * Q + 3], rEnd = m.Labels[10 * Q + 636], rBright = m.Labels[10 * Q + 960], rGray = m.Labels[10 * Q + 800];
                    Check(map.MaterialOfRegion[rDeep] == map.MaterialOfRegion[rBright] && map.MaterialOfRegion[rDeep] != map.MaterialOfRegion[rGray], "追跡の場面: 濃い青と明るい青は同じ素材・灰は別の素材");
                    Check(map.Faces.FaceOfRegion[rDeep] == map.Faces.FaceOfRegion[rEnd] && map.Faces.FaceOfRegion[rBright] != map.Faces.FaceOfRegion[rEnd], "追跡の場面: 傾きの両端は同じ面・島は別の面");
                    Color32 deepColor = img[10 * Q + 3], brightColor = img[10 * Q + 636];
                    OkLab.RgbToOklab(deepColor.r / 255f, deepColor.g / 255f, deepColor.b / 255f, out float L1, out float a1, out float b1);
                    OkLab.RgbToOklab(brightColor.r / 255f, brightColor.g / 255f, brightColor.b / 255f, out float L2, out _, out _);
                    var tube = new[] { 0.3f, L1 - 0.1f, L1 + 0.1f, L1, a1, b1 };
                    Check(L2 > tube[2], "追跡の場面: 明るい青は管の上端より上");
                    var z = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(deepColor.r / 255f, deepColor.g / 255f, deepColor.b / 255f, 1f), sampleUV = new Vector2(3.5f / Q, 10.5f / Q), materialTube = tube };
                    var tr = new MaterialTrace(m.RegionCount + 1);
                    var traced = map.SelectedRegions(z, Q, Q, out _, tr);
                    var plain = map.SelectedRegions(z, Q, Q, out _);
                    Check(traced.AsSpan().SequenceEqual(plain), "追跡ありでも選択は同じ(管)");
                    Check(traced[rDeep] && !traced[rBright], "管の上端より明るい青は、既定の広さでは選ばない");
                    Check(tr.EnterStage[rBright] == (byte)MaterialStage.Material && tr.DropStage[rBright] == (byte)MaterialStage.Tube
                        && tr.Reason[rBright] == (byte)MaterialReason.TubeLightHigh && tr.Value[rBright] > tr.Limit[rBright] && (tr.Flags[rBright] & MaterialTrace.FlagFinal) == 0,
                        "追跡: 明度の端で落ちた領域は、入った段 Material・外した段 Tube・理由 TubeLightHigh(明度 > 管の上端)");
                    Check(traced[rEnd] && tr.DropStage[rEnd] == (byte)MaterialStage.Tube && tr.ReasonStage[rEnd] == (byte)MaterialStage.Face && tr.Reason[rEnd] == (byte)MaterialReason.FaceAdded,
                        "追跡: 同じ面の続きの明るい端は、管の段で外れ、面の中でそろえる段で入る");
                    Check(tr.Reason[rDeep] == (byte)MaterialReason.MaterialPicked && (tr.Flags[rDeep] & MaterialTrace.FlagFinal) != 0, "追跡: 管の芯の中の領域は選ばれたまま");
                    // 線を背景とみなさなければ、島は傾きと同じ布の中。塗った色と同じ色の片なので足す
                    var trs = new MaterialTrace(m.RegionCount + 1);
                    bool[] together = MaterialMap.Build(m).SelectedRegions(z, Q, Q, out _, trs);
                    Check(together[rBright] && !together[rGray] && trs.DropStage[rBright] == (byte)MaterialStage.Tube && trs.ReasonStage[rBright] == (byte)MaterialStage.SameColor
                        && trs.Reason[rBright] == (byte)MaterialReason.SameColorAdded, "追跡: 線で囲まれた、塗った色と同じ色の片は、管の段で外れ、同じ色の片を足す段で入る");
                    // 広さを上げる(x2): 管が落とした同じ素材の領域が、広げる段で入る
                    var zw = z.Clone();
                    zw.tolerance = 1f;
                    var trw = new MaterialTrace(m.RegionCount + 1);
                    var widened = map.SelectedRegions(zw, Q, Q, out _, trw);
                    var widePlain = map.SelectedRegions(zw, Q, Q, out _);
                    Check(widened.AsSpan().SequenceEqual(widePlain) && widened[rBright], "広さを上げると、管が落とした同じ素材の領域が入る(追跡ありでも同じ)");
                    Check(trw.ReasonStage[rBright] == (byte)MaterialStage.Widen && trw.Reason[rBright] == (byte)MaterialReason.WidenAdded && trw.DropStage[rBright] == (byte)MaterialStage.Tube,
                        "追跡: 広げて入った領域は、理由の段 Widen・WidenAdded(外した段 Tube は履歴に残る)");
                    // 無彩の守り: 管に色があり、領域の彩度が管の中心までの距離より小さい灰は、提案に見えた色でも足さない
                    var seenKey = new int[3];
                    MaterialMap.SeenKey(m.Regions[rGray], out seenKey[0], out seenKey[1], out seenKey[2]);
                    var tubeAll = new[] { 0.3f, L1 - 0.1f, 1.1f, L1, a1, b1 };
                    var ze = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = z.sampleColor, sampleUV = z.sampleUV, materialTube = tubeAll, materialSeenColors = seenKey };
                    var tre = new MaterialTrace(m.RegionCount + 1);
                    var guarded = map.SelectedRegions(ze, Q, Q, out _, tre);
                    Check(!guarded[rGray] && guarded.AsSpan().SequenceEqual(map.SelectedRegions(ze, Q, Q, out _)), "無彩の守りで、提案に見えた灰は足さない(追跡ありでも同じ)");
                    Check(tre.Reason[rGray] == (byte)MaterialReason.NeutralGuard && tre.ReasonStage[rGray] == (byte)MaterialStage.EvidenceSeen && tre.Value[rGray] < tre.Limit[rGray],
                        "追跡: 無彩の守りで足さなかった領域は、理由 NeutralGuard(彩度 < 管の中心までの距離)");
                    DebugCaptureHooks.EvidenceNeutralGuardOn = false;
                    try {
                        var trOff = new MaterialTrace(m.RegionCount + 1);
                        var open = map.SelectedRegions(ze, Q, Q, out _, trOff);
                        Check(open[rGray] && trOff.EnterStage[rGray] == (byte)MaterialStage.EvidenceSeen, "守りを外せば、同じ灰は証拠の段で入る(記録が段の動きと合う)");
                    } finally {
                        DebugCaptureHooks.EvidenceNeutralGuardOn = true;
                    }
                }
            }

            // 追跡の理由の取り決め: 選ばれなかった理由は最初の具体的な断りが残り(別の素材は譲る)、色移りの段の断りと後の段の断りは「最後に試した段」へ残る
            {
                var t = new MaterialTrace(4);
                t.Reject(1, MaterialStage.Material, MaterialReason.OtherMaterial, 2, 1);
                t.Reject(1, MaterialStage.EvidenceSeen, MaterialReason.NeutralGuard, 0.01, 0.05);
                t.Reject(1, MaterialStage.Glint, MaterialReason.GlintDarker, 0.3, 0.5);
                t.Reject(1, MaterialStage.Tint, MaterialReason.TintDirection, 9, 3);
                Check(t.Reason[1] == (byte)MaterialReason.NeutralGuard && t.ReasonStage[1] == (byte)MaterialStage.EvidenceSeen
                    && t.LastReason[1] == (byte)MaterialReason.TintDirection && t.LastStage[1] == (byte)MaterialStage.Tint,
                    "追跡: 選ばれなかった理由は最初の具体的な断り(NeutralGuard)が残り、後の断りは最後に試した段へ");
                t.Reject(2, MaterialStage.Material, MaterialReason.OtherMaterial, 2, 1);
                t.Reject(2, MaterialStage.Tint, MaterialReason.TintContact, 0.1, 0.5);
                Check(t.Reason[2] == (byte)MaterialReason.OtherMaterial && t.LastReason[2] == (byte)MaterialReason.TintContact, "追跡: 色移りの段の断りは、選ばれなかった理由(別の素材)を動かさない");
                t.Enter(3, MaterialStage.Material, MaterialReason.MaterialPicked, 1, 1);
                t.Drop(3, MaterialStage.KeepCore, MaterialReason.CoreHue, 2, 1);
                t.MarkKeptOut(3, 0.1, 0.5);
                t.Reject(3, MaterialStage.Tint, MaterialReason.TintContact, 0.1, 0.5);
                Check(t.Reason[3] == (byte)MaterialReason.CoreHue && t.DropStage[3] == (byte)MaterialStage.KeepCore && (t.Flags[3] & MaterialTrace.FlagKeptOut) != 0 && t.LastReason[3] == (byte)MaterialReason.TintContact,
                    "追跡: 外した領域の理由は外した段のまま、広げても戻さなかったことは旗に残る(最後に試した段は後の色移りの断り)");
            }

            // 色移り: 囲まれた「白」と「白と選んだ色の中間」の点。白は白のまま、中間は混ざっている割合 s だけ塗り先へ動く(出力 = p + s·(R(F) − F))
            {
                const int T = 512;
                var tintImage = new Color32[T * T];
                for (int y = 0; y < T; y++) {
                    for (int x = 0; x < T; x++) {
                        Color32 c = x < T / 2 ? Rgb(30, 30, 200) : Rgb(200, 30, 30);
                        if (x >= 100 && x < 110 && y >= 100 && y < 110) c = Rgb(255, 255, 255);
                        if (x >= 100 && x < 110 && y >= 200 && y < 210) c = Rgb(188, 188, 239);
                        if (x >= 100 && x < 110 && y >= 300 && y < 310) c = Rgb(150, 150, 150);          // 白の無彩の陰(灰色)
                        tintImage[y * T + x] = c;
                    }
                }
                var tz = new ColorZone {
                    name = "tint", enabled = true, mode = SelectionMode.ColorPick,
                    sampleColor = new Color(30f / 255f, 30f / 255f, 200f / 255f, 1f), targetColor = new Color(0.9f, 0.5f, 0.1f),
                    tolerance = ZonesJsonDefaults.Tolerance, sampleUV = new Vector2(0.05f, 0.5f),
                };
                tz.EnsureId();
                bool savedMaterial = DebugCaptureHooks.UseMaterialSelection, savedTint = DebugCaptureHooks.Tint;
                try {
                    DebugCaptureHooks.UseMaterialSelection = true;
                    DebugCaptureHooks.Tint = true;
                    var tpx = (Color32[])tintImage.Clone();
                    PixelProcessor.ProcessPixelsArray(tpx, T, T, null, new List<ColorZone> { tz }, new SettingsCfg().ToRecolorSettings(), default);
                    Color32 inner = tpx[400 * T + 50], whiteOut = tpx[105 * T + 105], midOut = tpx[205 * T + 105], grayOut = tpx[305 * T + 105];
                    Check(inner.r != 30 || inner.g != 30 || inner.b != 200, "色移り: 選んだ面は塗り先へ動く");
                    Check(whiteOut.r == 255 && whiteOut.g == 255 && whiteOut.b == 255, "囲まれた真っ白の点は、出力が変わらない(白のまま)");
                    Check(grayOut.r == 150 && grayOut.g == 150 && grayOut.b == 150, "囲まれた灰色の点(白の無彩の陰)は、出力が変わらない");
                    // 期待値: 無彩の軸を除いた成分 b = ((p−mean(p))·(F−mean(F)))/|F−mean(F)|²、out = p + b·(R(F) − F)。R(F) は選んだ面の出力(一様な面の画素)。F は選んだ面の色。
                    double fMean = (30.0 + 30.0 + 200.0) / 3.0, pMean = (188.0 + 188.0 + 239.0) / 3.0;
                    double ar = 30.0 - fMean, ag = 30.0 - fMean, ab = 200.0 - fMean;
                    double sExp = ((188.0 - pMean) * ar + (188.0 - pMean) * ag + (239.0 - pMean) * ab) / (ar * ar + ag * ag + ab * ab);
                    double eR = 188.0 + sExp * (inner.r - 30.0), eG = 188.0 + sExp * (inner.g - 30.0), eB = 239.0 + sExp * (inner.b - 200.0);
                    bool near = Math.Abs(midOut.r - eR) <= 2.0 && Math.Abs(midOut.g - eG) <= 2.0 && Math.Abs(midOut.b - eB) <= 2.0;
                    Check(near, $"囲まれた中間の点は、混ざっている割合 s={sExp:F3} だけ動く(期待 ({eR:F1}, {eG:F1}, {eB:F1})・出力 ({midOut.r}, {midOut.g}, {midOut.b}))");
                } finally {
                    DebugCaptureHooks.UseMaterialSelection = savedMaterial;
                    DebugCaptureHooks.Tint = savedTint;
                }
            }

            // 色の近い明度違いの組は、入り組んだ縞でも、接しているだけの 2 パーツでも、別の素材(押した方だけを塗る)
            const int Margin = Big / 8, StripeHeight = Big / 16;
            using (var stripes = Build(TwoTones(interleaved: true), Big, Big, s0))
            {
                var map = MaterialMap.Build(stripes);
                int dark = stripes.Labels[(Margin + 1) * Big + Big / 2], light = stripes.Labels[(Margin + StripeHeight + 1) * Big + Big / 2];
                Check(dark != light && map.MaterialOfRegion[dark] != map.MaterialOfRegion[light], "明度の違う 2 トーンの縞は別の素材");
            }
            using (var parts = Build(TwoTones(interleaved: false), Big, Big, s0))
            {
                var map = MaterialMap.Build(parts);
                int dark = parts.Labels[(Margin + 1) * Big + Big / 2], light = parts.Labels[(Big - Margin - 2) * Big + Big / 2];
                Check(dark != light && map.MaterialOfRegion[dark] != map.MaterialOfRegion[light], "接しているだけの明度の違う 2 パーツは別の素材");
            }
            Color32[] TwoTones(bool interleaved)
            {
                var image = new Color32[Big * Big];
                for (int y = 0; y < Big; y++)
                    for (int x = 0; x < Big; x++)
                    {
                        bool inside = x >= Margin && x < Big - Margin && y >= Margin && y < Big - Margin;
                        bool isDark = interleaved ? ((y - Margin) / StripeHeight) % 2 == 0 : y < Big / 2;
                        image[y * Big + x] = !inside ? Rgb(255, 255, 255) : isDark ? Rgb(34, 67, 115) : Rgb(57, 111, 191);
                    }
                return image;
            }

            // 管: 提案の中の領域が折れ線の区間より少なければ作らない。足りれば、提案の中の濃淡は残す
            const int Bands = MaterialMap.TubeSegments + 2;
            var shades = new Color32[Big * Big];
            for (int y = 0; y < Big; y++)
            {
                int band = y * Bands / Big;
                byte level = (byte)(200 - 15 * band), rest = (byte)(40 - 3 * band);
                for (int x = 0; x < Big; x++)
                    shades[y * Big + x] = x < Big / 2 ? Rgb(rest, rest, level) : Rgb(200, 30, 30);
            }
            using (var m = Build(shades, Big, Big, s0))
            {
                var map = MaterialMap.Build(m);
                var bands = new int[Bands];
                for (int b = 0; b < Bands; b++) bands[b] = m.Labels[(b * Big / Bands + 1) * Big + 1];
                bool oneMaterial = true;
                for (int b = 1; b < Bands; b++) oneMaterial &= bands[b] != bands[0] && map.MaterialOfRegion[bands[b]] == map.MaterialOfRegion[bands[0]];
                Check(oneMaterial, "濃淡の帯はそれぞれ別の領域で、同じ素材");

                bool[] VotesOf(int count)
                {
                    var votes = new bool[Big * Big];
                    for (int i = 0; i < votes.Length; i++)
                        for (int b = 0; b < count; b++)
                            votes[i] |= m.Labels[i] == bands[b];
                    return votes;
                }
                var tuned = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(40f / 255f, 40f / 255f, 200f / 255f, 1f), sampleUV = new Vector2(0.25f, 0.01f) };
                fixed (bool* vp = VotesOf(MaterialMap.TubeSegments - 1)) { map.TuneZone(tuned, Big, Big, vp, Big, Big); }
                Check(tuned.materialTube == null, "提案の中の領域が折れ線の区間より少なければ管を作らない");
                fixed (bool* vp = VotesOf(Bands)) { map.TuneZone(tuned, Big, Big, vp, Big, Big); }
                Check(tuned.materialTube != null, "提案の中の領域が足りれば素材を絞る管を持つ");
                var kept = map.SelectedRegions(tuned, Big, Big);
                bool allKept = true;
                foreach (int r in bands) allKept &= kept[r];
                Check(allKept, "提案の中の濃淡は管の中に残る");

                // 広さを既定より上げたとき(WidenInMaterial): 管のすぐ外の同じ素材の暗い帯は、広さを既定より少し上げると入り(それより遠い帯は入らない)、既定以下では入らない。
                // 管は手で作る(上の 3 本の帯が管の中・4 本目は管の下端のすぐ外・5 本目以降は遠い)。切り替え IROCA_WIDEN_TUBE=0(モード 0)は元の規則(広さの割合までスポイト色に近い順)。
                {
                    var lb = new double[Bands];
                    for (int b = 0; b < Bands; b++) {
                        OkLab.RgbToOklab(m.Regions[bands[b]].R / 255f, m.Regions[bands[b]].G / 255f, m.Regions[bands[b]].B / 255f, out float bl, out float _, out float _);
                        lb[b] = bl;
                    }
                    float[] hand = (float[])tuned.materialTube.Clone();
                    hand[1] = (float)(lb[3] + 0.01);
                    hand[2] = (float)(lb[0] + 0.001);
                    var wantedMat = new bool[map.Count + 1];
                    wantedMat[map.MaterialOfRegion[bands[0]]] = true;
                    bool[] Widen(double width, int mode) {
                        var sel = new bool[m.RegionCount + 1];
                        for (int b = 0; b < 3; b++) {
                            sel[bands[b]] = true;
                        }
                        var zone = new ColorZone { tolerance = (float)width, sampleColor = new Color(40f / 255f, 40f / 255f, 200f / 255f, 1f), materialTube = hand };
                        int old = DebugCaptureHooks.WidenTubeMode;
                        DebugCaptureHooks.WidenTubeMode = mode;
                        try {
                            map.WidenInMaterial(sel, zone, wantedMat);
                        } finally {
                            DebugCaptureHooks.WidenTubeMode = old;
                        }
                        return sel;
                    }
                    int Count(bool[] sel) {
                        int n = 0;
                        for (int b = 0; b < Bands; b++) {
                            n += sel[bands[b]] ? 1 : 0;
                        }
                        return n;
                    }
                    double gap = lb[3] - lb[4];
                    Check(gap > 0.02, "手で作った管の外の帯どうしの明度の間隔が十分ある");
                    Check(Count(Widen(ZonesJsonDefaults.Tolerance, 3)) == 3, "広さが既定のままなら、足さない");
                    Check(Count(Widen(1.0, 3)) == Bands, "広さが 1 のとき、素材の全部が入る(管を素材の端まで内挿)");
                    Check(Count(Widen(ZonesJsonDefaults.Tolerance + 0.01, 3)) < Bands, "広さを少し上げたときは、素材の端までは届かない(管を素材の端まで内挿)");
                    // 既定の直上で飛ばない: 管の中なのに別の段で外れた領域(bands[1])は、広さを既定よりわずかに上げても、1.0 にしても戻さない。
                    bool[] WidenGap(double width, int mode) {
                        var sel = new bool[m.RegionCount + 1];
                        sel[bands[0]] = true;
                        sel[bands[2]] = true;
                        var zone = new ColorZone { tolerance = (float)width, sampleColor = new Color(40f / 255f, 40f / 255f, 200f / 255f, 1f), materialTube = hand };
                        int old = DebugCaptureHooks.WidenTubeMode;
                        DebugCaptureHooks.WidenTubeMode = mode;
                        try {
                            map.WidenInMaterial(sel, zone, wantedMat);
                        } finally {
                            DebugCaptureHooks.WidenTubeMode = old;
                        }
                        return sel;
                    }
                    double justAbove = ZonesJsonDefaults.Tolerance + 0.001;
                    Check(!WidenGap(justAbove, 3)[bands[1]] && !WidenGap(1.0, 3)[bands[1]], "管の中で外れた領域は、既定の直上でも 1.0 でも戻さない");
                    Check(WidenGap(1.0, 3)[bands[3]] && WidenGap(1.0, 3)[bands[Bands - 1]], "広さが 1 のとき、管が落とした領域(管の外の帯)の全部が入る");
                    var gapMid = WidenGap(ZonesJsonDefaults.Tolerance + 0.5 * (1.0 - ZonesJsonDefaults.Tolerance), 3);
                    Check(gapMid[bands[3]] && !gapMid[bands[Bands - 1]] && !gapMid[bands[1]], "広さを中ほどまで上げると、管のすぐ外の帯が先に入り、いちばん遠い帯はまだ入らない");
                    Check(Count(Widen(0.45, 0)) < Bands, "切り替え(モード 0)は元の規則で、面積の割合までしか足さない");
                }
            }

            // 証拠の段(AddEvidenceInTube)の無彩の守り: 管の中心に色があるとき(有彩の所をクリックしたとき)は、提案に見えていても、別素材の無彩の領域は足さない。
            // 管の中心が無彩のとき(無彩の所をクリックしたとき)は今のまま足す。場面は青・灰・白・赤の 4 本の縦帯。管は手で作る(灰の明度に青の色みの線。幅 0.3 で灰は管の幅に入る)。
            {
                const int Q = 64;
                var stripes = new Color32[Q * Q];
                for (int y = 0; y < Q; y++) {
                    for (int x = 0; x < Q; x++) {
                        stripes[y * Q + x] = x < Q / 4 ? Rgb(40, 70, 200) : x < Q / 2 ? Rgb(150, 150, 150) : x < 3 * Q / 4 ? Rgb(255, 255, 255) : Rgb(200, 30, 30);
                    }
                }
                using (var m = Build(stripes, Q, Q, s0)) {
                    var map = MaterialMap.Build(m);
                    int blue = m.Labels[0], gray = m.Labels[Q / 4 + 2], white = m.Labels[Q / 2 + 2];
                    Check(map.MaterialOfRegion[blue] != map.MaterialOfRegion[gray] && map.MaterialOfRegion[gray] != map.MaterialOfRegion[white], "青・灰・白は別の素材");
                    OkLab.RgbToOklab(m.Regions[blue].R / 255f, m.Regions[blue].G / 255f, m.Regions[blue].B / 255f, out float bL, out float bA, out float bB);
                    OkLab.RgbToOklab(m.Regions[gray].R / 255f, m.Regions[gray].G / 255f, m.Regions[gray].B / 255f, out float gL, out float _, out float _);
                    MaterialMap.SeenKey(m.Regions[gray], out int s0k, out int s1k, out int s2k);
                    int[] seen = { s0k, s1k, s2k };
                    float[] colored = { 0.3f, 0f, 1.2f, gL - 0.05f, bA, bB, gL + 0.05f, bA, bB };
                    float[] neutral = { 0.3f, 0f, 1.2f, gL - 0.05f, 0f, 0f, gL + 0.05f, 0f, 0f };
                    bool[] Added(float[] tube, bool guard) {
                        var sel = new bool[m.RegionCount + 1];
                        sel[blue] = true;
                        DebugCaptureHooks.EvidenceNeutralGuardOn = guard;
                        try {
                            map.AddEvidenceInTube(sel, tube, seen, null);
                        } finally {
                            DebugCaptureHooks.EvidenceNeutralGuardOn = true;
                        }
                        return sel;
                    }
                    Check(MaterialMap.TubeResidual(colored, gL, 0.0, 0.0, out double centerChroma, out _) < 0.3 && centerChroma > MaterialMap.TubeWidthFloor, "灰は有彩の管の幅に入り、管の中心には色がある");
                    Check(!Added(colored, true)[gray], "有彩の所をクリックしたとき、提案が覆っていても、別素材の無彩の領域は証拠の段で足さない");
                    Check(Added(colored, false)[gray], "守りを切れば(切り替え IROCA_EVIDENCE_NEUTRAL_GUARD=0)、同じ場面で足す(元の契約)");
                    Check(Added(neutral, true)[gray], "無彩をクリックしたときは今のまま、提案が覆う無彩の領域を足す");
                }
            }

            // 管の芯: 外側の管に入るが芯の外にある同じ素材の領域は、選んだ所となだらかに接していれば残り、接していなければ外れる。
            // 場面は、左半分が青の長いグラデーション(上ほど明るい。幅 8 の細い領域に切れ、隣とは 1〜2 の差でつながる)、右半分が赤。
            // 上の 300 行を提案が覆う。島は赤の中に置いた同じ色の小さな四角(まわりとは硬い境)。
            //   明度の場面: グラデーションは純粋な陰影。提案が見た明度から 0.08〜0.15 離れた領域が「明度が芯の外」。
            //   色相の場面: 提案の下で赤みが少しずつ足され、また引いて戻る(色相の向きのずれが大きいと素材が分かれるので、ずれは小さく)。明度は芯の中のまま、色相の向きの外れが芯の幅を超える領域ができる。
            {
                var rampSettings = new RegionMapSettings { StepMax = 12, SoftStepMax = 12, WidthMax = 8, MinArea = 16 };
                const int VoteRows = 300, DriftStart = 330, DriftTop = 400, DriftHold = 480, DriftEnd = 550, DriftMax = 18;
                const int IslandX = 680, IslandY = 400, IslandSize = 60;
                Color32[] RampScene(bool drift, Color32? blob) {
                    var image = new Color32[Big * Big];
                    for (int y = 0; y < Big; y++) {
                        int level = 240 - y * 190 / (Big - 1), rest = level / 5;
                        int extra = !drift || y < DriftStart || y >= DriftEnd ? 0 : y < DriftTop ? (y - DriftStart) * DriftMax / (DriftTop - DriftStart) : y < DriftHold ? DriftMax : (DriftEnd - y) * DriftMax / (DriftEnd - DriftHold);
                        for (int x = 0; x < Big; x++) {
                            image[y * Big + x] = x < Big / 2 ? Rgb(rest + extra, rest, level) : Rgb(200, 30, 30);
                        }
                    }
                    if (blob.HasValue) {
                        for (int y = IslandY; y < IslandY + IslandSize; y++) {
                            for (int x = IslandX; x < IslandX + IslandSize; x++) {
                                image[y * Big + x] = blob.Value;
                            }
                        }
                    }
                    return image;
                }
                foreach (bool drift in new[] { false, true }) {
                    string kind = drift ? "色相の向き" : "明度";
                    Color32 islandColor = default;
                    for (int pass = 0; pass < 2; pass++) {
                        bool withIsland = pass == 1;
                        using (var m = Build(RampScene(drift, withIsland ? islandColor : (Color32?)null), Big, Big, rampSettings)) {
                            // 右の赤い所は背景とみなす(島は、余白で離れた別の部品)
                            var margin = new bool[m.RegionCount + 1];
                            margin[m.Labels[Big - 1]] = true;
                            var map = MaterialMap.Build(m, margin);
                            var votes = new bool[Big * Big];
                            for (int y = 0; y < VoteRows; y++) {
                                for (int x = 0; x < Big / 2; x++) {
                                    votes[y * Big + x] = true;
                                }
                            }
                            var tuned = new ColorZone { tolerance = ZonesJsonDefaults.Tolerance, sampleColor = new Color(48f / 255f, 48f / 255f, 240f / 255f, 1f), sampleUV = new Vector2(0.25f, 0.01f) };
                            fixed (bool* vp = votes) { map.TuneZone(tuned, Big, Big, vp, Big, Big); }
                            string tag = $"{kind}の場面" + (withIsland ? "(島あり)" : "(島なし)");
                            float[] tube = tuned.materialTube;
                            Check(tube != null, $"{tag}: 提案から管ができる");
                            if (tube == null) {
                                break;
                            }
                            double lo = tube[1] + MaterialMap.TubeLightMargin - MaterialMap.TubeSeenLightMargin;
                            double hi = tube[2] - MaterialMap.TubeLightMargin + MaterialMap.TubeSeenLightMargin;
                            double hueWidth = Math.Max(tube[0], MaterialMap.TubeHueFloor);
                            // グラデーションの領域(上から順)
                            var ramp = new List<int>();
                            var seenLabels = new HashSet<int>();
                            for (int y = 0; y < Big; y++) {
                                int label = m.Labels[y * Big + 1];
                                if (seenLabels.Add(label)) {
                                    ramp.Add(label);
                                }
                            }
                            bool oneMaterial = true;
                            foreach (int r in ramp) {
                                oneMaterial &= map.MaterialOfRegion[r] == map.MaterialOfRegion[ramp[0]];
                            }
                            Check(oneMaterial, $"{tag}: グラデーションの領域({ramp.Count})は全部同じ素材");
                            // 前提の分類。芯の外の候補 = 外側の管に入り、(明度の場面)明度が芯の外 / (色相の場面)明度は芯の中で色相の向きが芯の幅の 2 倍以上ずれる。境の近くは避ける。
                            var coreRegions = new List<int>();
                            var candidates = new List<int>();
                            var beyond = new List<int>();
                            foreach (int r in ramp) {
                                OkLab.RgbToOklab(m.Regions[r].R / 255f, m.Regions[r].G / 255f, m.Regions[r].B / 255f, out float L, out float a, out float b);
                                MaterialMap.TubeResidual(tube, L, a, b, out _, out double tangential);
                                if (L >= lo && L <= hi && tangential <= hueWidth) {
                                    coreRegions.Add(r);
                                } else if (!drift && L >= tube[1] + 0.01 && L <= lo - 0.01 && tangential <= hueWidth) {
                                    candidates.Add(r);
                                } else if (drift && L >= lo + 0.01 && L <= hi - 0.01 && tangential >= 1.2 * hueWidth) {
                                    candidates.Add(r);
                                } else if (!drift && L < tube[1] - 0.01) {
                                    beyond.Add(r);
                                }
                            }
                            Check(coreRegions.Count >= 4 && candidates.Count >= 2, $"{tag}: 芯の領域 {coreRegions.Count}・芯の外で管に入る領域 {candidates.Count}");
                            if (candidates.Count == 0) {
                                break;
                            }
                            if (!withIsland) {
                                // 島の色: 芯の外の領域のうち真ん中の 1 つの色
                                RegionInfo pick = m.Regions[candidates[candidates.Count / 2]];
                                islandColor = Rgb((int)(pick.R + 0.5f), (int)(pick.G + 0.5f), (int)(pick.B + 0.5f));
                                continue;
                            }
                            int islandRegion = m.Labels[(IslandY + IslandSize / 2) * Big + IslandX + IslandSize / 2];
                            Check(!seenLabels.Contains(islandRegion) && map.MaterialOfRegion[islandRegion] == map.MaterialOfRegion[ramp[0]], $"{tag}: 島はグラデーションと別の領域で、同じ素材");
                            var keptTrace = new MaterialTrace(m.RegionCount + 1);
                            var kept = map.SelectedRegions(tuned, Big, Big, out _, keptTrace);
                            bool coreKept = true, joinedKept = true, beyondRejoined = true;
                            foreach (int r in coreRegions) {
                                coreKept &= kept[r];
                            }
                            foreach (int r in candidates) {
                                joinedKept &= kept[r];
                            }
                            foreach (int r in beyond) {
                                beyondRejoined &= keptTrace.DropStage[r] == (byte)MaterialStage.KeepCore && kept[r] && keptTrace.Reason[r] == (byte)MaterialReason.SoftJoined;
                            }
                            Check(coreKept, $"{tag}: 芯の領域は選ぶ");
                            Check(joinedKept, $"{tag}: 芯の外でも、選んだ所となだらかに接していれば残る(陰影・グラデーションの続き)");
                            Check(!kept[islandRegion], $"{tag}: 同じ色でも、余白で離れた島は、芯の外なら外れる");
                            if (!drift) {
                                Check(beyond.Count > 0 && beyondRejoined, $"{tag}: 提案が見た明度よりずっと暗い所({beyond.Count} 領域)も、同じ素材で、なだらかに続いていれば残る(影は色の比を保ったまま暗くなる)");
                            }
                        }
                    }
                }
            }

            // 境の帯: 選択が、なだらかな接触の上で終わる所(入力に境が無い勾配の途中)は、段差にせず、強さを「近くの領域の色への近さの比」で決める
            // (面積で重みを掛けた、選んだ領域の核の和 / 全部の和 = 近い色の画素のうち選んだ画素の割合 ρ。核は幅 WidthMax のガウス。強さ = smoothstep(min(1, 2ρ))。選んだ升の画素も対象)。
            // 起点・一覧は領域の表から読む(MaterialMap.SoftEdgeBand)。
            string softSingle = "";
            string softSummaryA = "", softSummaryC = "", softSummaryD = "";
            // 場面 F: 青が 5 行ごとに 1 階調ずつ明るくなる縦のグラデーション(204 階調。幅 16 の領域の帯に切れ、帯どうしはなだらかに接する)。
            //   上の 400 行を含む帯までを選ぶ。場面 G: 同じ 400 行のあと、60 階調を一度に足す硬い境(差が StepMax を超える)。
            //   場面 H: 赤が横に・緑が縦に 1 画素 1 階調ずつ増える 2 次元のグラデーション(升に切れる)。代表色の R + G が一定の線で選ぶ・選ばないを分ける。
            {
                var edgeSettings = new RegionMapSettings { StepMax = 12, SoftStepMax = 12, WidthMax = 16, MinArea = 16 };
                double edgeWidth = edgeSettings.WidthMax;
                double edgeReach = MaterialMap.SoftEdgeReach * edgeWidth;
                float fWorstSaved = 0f;
                // 打ち切りで取りこぼす分: 一覧に入らない領域の核は exp(−4.5) ≒ 0.011 以下。一覧が変わる升の境で、取りこぼしの数(数領域)分だけ強さが跳びうる。
                const double Truncation = 0.05;
                // 隣り合う画素の強さの差の上限: 核の和の比 ρ の傾きは、選んだ・選んでいないの組の間隔 Δ(最大で打ち切りの幅の 2 倍)で Δ / (4 h²)(色は 1 画素で 1 階調)= 1.5 / h。
                // 強さは smoothstep(2ρ) なので傾きは ρ の傾きの最大 3 倍(smoothstep の傾き最大 1.5 × 2)。
                double stepBound = 3.0 * 1.5 / edgeWidth * 1.01 + Truncation;
                Color32[] Column(int jumpAt) {
                    var image = new Color32[Big * Big];
                    for (int y = 0; y < Big; y++) {
                        int level = 10 + y / 5 + (jumpAt >= 0 && y >= jumpAt ? 60 : 0);
                        for (int x = 0; x < Big; x++) {
                            image[y * Big + x] = Rgb(40, 40, level);
                        }
                    }
                    return image;
                }
                // 画素の強さ(帯の升は近さの比・帯の外は選んだ 1・選んでいない 0)
                float EdgeStrengthAt(MaterialMap map, MaterialMap.SoftEdge edge, bool[] selected, int label, Color32 c) {
                    if (edge != null && edge.Listed[label]) {
                        return map.SoftEdgeStrength(edge, label, c.r, c.g, c.b);
                    }
                    return selected[label] ? 1f : 0f;
                }
                bool[] SelectTop(RegionMap m, int rows) {
                    var selected = new bool[m.RegionCount + 1];
                    for (int y = 0; y < rows; y++) {
                        selected[m.Labels[y * Big + 1]] = true;
                    }
                    return selected;
                }
                // 一覧の検査: X の箱から打ち切りの幅以上離れた領域が入らない・X 自身が入る・選んだ・選んでいないの両方を含む領域がある
                void CheckLists(RegionMap m, MaterialMap.SoftEdge edge, bool[] selected, string tag) {
                    bool farExcluded = true, selfIn = true, sorted = true;
                    int mixedLists = 0, bandRegions = 0;
                    for (int x = 1; x <= m.RegionCount; x++) {
                        if (!edge.Listed[x]) {
                            continue;
                        }
                        bandRegions++;
                        bool hasSel = false, hasUn = false, hasSelf = false;
                        int previousId = 0;
                        foreach (int o in edge.Lists.ToArray(x)) {
                            int gap = 0;
                            for (int shift = 0; shift < 24; shift += 8) {
                                int loX = (m.Regions[x].BoxMin >> shift) & 255, hiX = (m.Regions[x].BoxMax >> shift) & 255;
                                int loO = (m.Regions[o].BoxMin >> shift) & 255, hiO = (m.Regions[o].BoxMax >> shift) & 255;
                                gap = Math.Max(gap, Math.Max(loX - hiO, loO - hiX));
                            }
                            farExcluded &= gap < edgeReach;
                            hasSel |= selected[o];
                            hasUn |= !selected[o];
                            hasSelf |= o == x;
                            sorted &= previousId < o;
                            previousId = o;
                        }
                        selfIn &= hasSelf;
                        mixedLists += hasSel && hasUn ? 1 : 0;
                    }
                    Check(bandRegions > 0 && selfIn && sorted, $"{tag}: 帯の升({bandRegions})の一覧は自身を含み、番号の昇順");
                    Check(farExcluded, $"{tag}: 一覧に、X の箱から打ち切りの幅({edgeReach:F0})以上離れた領域は入らない");
                    Check(mixedLists > 0, $"{tag}: 選んだ領域と選んでいない領域の両方を含む一覧がある({mixedLists})");
                }
                foreach (bool hard in new[] { false, true }) {
                    string tag = hard ? "境の帯(硬い境の場面 G)" : "境の帯(なだらかな場面 F)";
                    var image = Column(hard ? 400 : -1);
                    using (var m = Build(image, Big, Big, edgeSettings)) {
                        var map = MaterialMap.Build(m);
                        var selected = SelectTop(m, 400);
                        var edge = map.SoftEdgeBand(selected, edgeWidth);
                        if (hard) {
                            Check(!selected[m.Labels[(Big - 1) * Big + 1]], $"{tag}: 前提: 境の向こうの領域は選ばない");
                            Check(edge == null, $"{tag}: 硬い境には帯ができない(帯が無ければ、後の段の見分けの配列も無い)");
                            continue;
                        }
                        Check(edge != null, $"{tag}: 帯ができる");
                        if (edge == null) {
                            continue;
                        }
                        CheckLists(m, edge, selected, tag);
                        // 列をたどった強さ。境の色(選んだ最後の行 399 と最初の選んでいない行 400 の間)
                        double boundaryLevel = (image[399 * Big + 1].b + image[400 * Big + 1].b) / 2.0;
                        float previous = 1f, worst = 0f, worstRise = 0f, farSel = 1f, farUn = 0f;
                        fWorstSaved = 0f;
                        bool sawPartial = false;
                        for (int y = 0; y < Big; y++) {
                            int label = m.Labels[y * Big + 1];
                            float now = EdgeStrengthAt(map, edge, selected, label, image[y * Big + 1]);
                            worstRise = Math.Max(worstRise, now - previous);
                            worst = Math.Max(worst, Math.Abs(previous - now));
                            sawPartial |= now > 0.05f && now < 0.95f;
                            if (Math.Abs(image[y * Big + 1].b - boundaryLevel) >= edgeReach + edgeWidth) {
                                if (y < 400) {
                                    farSel = Math.Min(farSel, now);
                                } else {
                                    farUn = Math.Max(farUn, now);
                                }
                            }
                            previous = now;
                        }
                        fWorstSaved = worst;
                        float atLast = EdgeStrengthAt(map, edge, selected, m.Labels[399 * Big + 1], image[399 * Big + 1]);
                        float atFirst = EdgeStrengthAt(map, edge, selected, m.Labels[400 * Big + 1], image[400 * Big + 1]);
                        Check(sawPartial, $"{tag}: 境をはさんで強さが 0〜1 の間をとる(連続に落ちる)");
                        Check(worstRise <= Truncation, $"{tag}: 外へたどると強さが単調に下がる(上がりの最大 {worstRise:F4} ≦ 打ち切りの分 {Truncation})");
                        Check(worst <= stepBound, $"{tag}: 隣の行との強さの差が小さい(最大 {worst:F3} ≦ 上限 {stepBound:F3})");
                        Check(farSel >= 0.98f && farUn <= 0.02f, $"{tag}: 境から色で {edgeReach + edgeWidth:F0} 以上離れた画素は選んだ側 {farSel:F3}(≧0.98)・選んでいない側 {farUn:F3}(≦0.02)");
                        Check(atLast >= 0.98f, $"{tag}: ρ ≥ 0.5 の側(選んだ最後の行 399)は 1 に近い({atLast:F3})。境の外の最初の行 400 は {atFirst:F3}");
                        Check(edge.InBand != null && edge.InBand.Length == m.RegionCount + 1, $"{tag}: 帯の升の配列がある(領域の数の長さ)");
                        // 混ぜ直しの選んだ側の色 F(SoftEdgeSource): F = p + (1 − s)·(Fbar − Ubar)。s ≒ 1 の画素では F ≒ p、s が中間の画素では選んだ側(青の小さい側)へ寄る、
                        // 選んだ領域が近くに無い升では F = p。
                        {
                            int rowSel = 399, rowMid = -1;
                            for (int y = 400; y < Big; y++) {
                                float sy = EdgeStrengthAt(map, edge, selected, m.Labels[y * Big + 1], image[y * Big + 1]);
                                if (sy >= 0.3f && sy <= 0.7f) {
                                    rowMid = y;
                                    break;
                                }
                            }
                            Color32 pSel = image[rowSel * Big + 1];
                            map.SoftEdgeSource(edge, m.Labels[rowSel * Big + 1], pSel.r, pSel.g, pSel.b, out _, out _, out float fbSel);
                            float sSel = EdgeStrengthAt(map, edge, selected, m.Labels[rowSel * Big + 1], pSel);
                            double fMovedSel = Math.Abs(fbSel - pSel.b);
                            Check(fMovedSel <= (1.0 - sSel) * 60.0 + 1e-3, $"{tag}: s = {sSel:F3} の選んだ側の画素(行 {rowSel})では F が p にほぼ一致する(青 p {pSel.b}・F {fbSel:F2})");
                            float fbMid = 0f, pbMid = 0f, sMid = 0f;
                            bool midOk = false;
                            if (rowMid >= 0) {
                                Color32 pMid = image[rowMid * Big + 1];
                                map.SoftEdgeSource(edge, m.Labels[rowMid * Big + 1], pMid.r, pMid.g, pMid.b, out _, out _, out fbMid);
                                pbMid = pMid.b;
                                sMid = EdgeStrengthAt(map, edge, selected, m.Labels[rowMid * Big + 1], pMid);
                                midOk = fbMid < pbMid - 1.0f;
                            }
                            Check(midOk, $"{tag}: s = {sMid:F3} の画素(行 {rowMid})では、F が選んだ側(青の小さい側)へ寄る(青 p {pbMid:F0} → F {fbMid:F2})");
                            int noSelected = 0;
                            bool noSelectedSame = true;
                            for (int x = 1; x <= m.RegionCount; x++) {
                                if (!edge.Listed[x]) {
                                    continue;
                                }
                                bool any = false;
                                foreach (int o in edge.Lists.ToArray(x)) {
                                    any |= edge.Table[o].SelectedWeight > 0.0;
                                }
                                if (!any) {
                                    noSelected++;
                                    int cr = (int)(m.Regions[x].R + 0.5f), cg = (int)(m.Regions[x].G + 0.5f), cb = (int)(m.Regions[x].B + 0.5f);
                                    map.SoftEdgeSource(edge, x, cr, cg, cb, out float xr, out float xg, out float xb);
                                    noSelectedSame &= xr == cr && xg == cg && xb == cb;
                                }
                            }
                            Check(noSelectedSame, $"{tag}: 選んだ領域が近くに無い帯の升({noSelected})では F = p");
                            softSummaryD = $"[soft-edge] 混ぜ直しの F(列): s={sSel:F2} で青 {pSel.b}→{fbSel:F1}・s={sMid:F2} で青 {pbMid:F0}→{fbMid:F1}";
                        }
                        Check(map.SoftEdgeBand(selected, 0.0) == null, $"{tag}: 倍率 0(幅 0)なら帯は無い(無効)");
                        // 切り替え SoftEdgeFull: 合成のグラデーションは升の境が全部なだらかなので、同じ結果になる
                        bool savedAny = DebugCaptureHooks.SoftEdgeAny;
                        try {
                            DebugCaptureHooks.SoftEdgeAny = true;
                            var edgeAny = map.SoftEdgeBand(selected, edgeWidth);
                            float anyDiff = edgeAny == null ? float.MaxValue : 0f;
                            if (edgeAny != null) {
                                for (int y = 0; y < Big; y += 7) {
                                    int label = m.Labels[y * Big + 1];
                                    anyDiff = Math.Max(anyDiff, Math.Abs(EdgeStrengthAt(map, edge, selected, label, image[y * Big + 1]) - EdgeStrengthAt(map, edgeAny, selected, label, image[y * Big + 1])));
                                }
                            }
                            Check(anyDiff == 0f, $"{tag}: 接触を広げる切り替え(SoftEdgeAny)を立てても同じ強さ(最大の差 {anyDiff:G3})");
                        } finally {
                            DebugCaptureHooks.SoftEdgeAny = savedAny;
                        }
                        // 上下を反転した場面で、強さが反転した位置で一致する(選ぶのは色で決める: 青が 90 階調より暗い領域)
                        var flipped = new Color32[Big * Big];
                        for (int y = 0; y < Big; y++) {
                            Array.Copy(image, y * Big, flipped, (Big - 1 - y) * Big, Big);
                        }
                        bool[] ByColor(RegionMap rm) {
                            var sel = new bool[rm.RegionCount + 1];
                            for (int r = 1; r <= rm.RegionCount; r++) {
                                sel[r] = ((rm.Regions[r].BoxMax >> 16) & 255) < 90;
                            }
                            return sel;
                        }
                        using (var mf = Build(flipped, Big, Big, edgeSettings)) {
                            var mapF = MaterialMap.Build(mf);
                            var selA = ByColor(m);
                            var selF = ByColor(mf);
                            var edgeA = map.SoftEdgeBand(selA, edgeWidth);
                            var edgeF = mapF.SoftEdgeBand(selF, edgeWidth);
                            float diff = 0f;
                            for (int y = 0; y < Big; y++) {
                                float a = EdgeStrengthAt(map, edgeA, selA, m.Labels[y * Big + 1], image[y * Big + 1]);
                                float b = EdgeStrengthAt(mapF, edgeF, selF, mf.Labels[(Big - 1 - y) * Big + 1], flipped[(Big - 1 - y) * Big + 1]);
                                diff = Math.Max(diff, Math.Abs(a - b));
                            }
                            Check(diff <= 1e-6f, $"{tag}: 上下を反転しても、強さが反転した位置で一致する(最大の差 {diff:G3})");
                        }
                    }
                }
                {
                    const int Grad = 256;
                    var gradient = new Color32[Grad * Grad];
                    for (int y = 0; y < Grad; y++) {
                        for (int x = 0; x < Grad; x++) {
                            gradient[y * Grad + x] = Rgb(x, y, 128);
                        }
                    }
                    using (var m = Build(gradient, Grad, Grad, edgeSettings)) {
                        var map = MaterialMap.Build(m);
                        // 斜めの境: 代表色の R + G が 248 より小さい領域を選ぶ(升の対角の和 16 の倍数の間)
                        var selected = new bool[m.RegionCount + 1];
                        for (int r = 1; r <= m.RegionCount; r++) {
                            selected[r] = m.Regions[r].R + m.Regions[r].G < 248f;
                        }
                        var edge = map.SoftEdgeBand(selected, edgeWidth);
                        Check(edge != null, "境の帯(2 次元の場面 H): 帯ができる");
                        if (edge != null) {
                            CheckLists(m, edge, selected, "境の帯(2 次元の場面 H)");
                            // 升の境で強さが跳ばない: 隣り合う画素の強さの差
                            float worstJump = 0f;
                            for (int y = 0; y < Grad; y++) {
                                for (int x = 0; x < Grad; x++) {
                                    float here = EdgeStrengthAt(map, edge, selected, m.Labels[y * Grad + x], gradient[y * Grad + x]);
                                    if (x + 1 < Grad) {
                                        worstJump = Math.Max(worstJump, Math.Abs(here - EdgeStrengthAt(map, edge, selected, m.Labels[y * Grad + x + 1], gradient[y * Grad + x + 1])));
                                    }
                                    if (y + 1 < Grad) {
                                        worstJump = Math.Max(worstJump, Math.Abs(here - EdgeStrengthAt(map, edge, selected, m.Labels[(y + 1) * Grad + x], gradient[(y + 1) * Grad + x])));
                                    }
                                }
                            }
                            Check(worstJump <= stepBound, $"境の帯(2 次元の場面 H): 升の境で強さが跳ばない(最大 {worstJump:F3} ≦ {stepBound:F3})");
                            // 階段の形が残らない: 境に平行な線(R + G = 248。端から打ち切りの幅以上内側)に沿って画素をたどった強さの振れ。
                            // 強さが近さの比で決まるなら、境に平行な線の上では (ほぼ)一定。升目の階段なら 0 と 1 の間を振れる。
                            float lo = float.MaxValue, hi = float.MinValue;
                            int from = (int)Math.Ceiling(edgeReach), to = Grad - 1 - (int)Math.Ceiling(edgeReach);
                            for (int x = from; x <= to; x++) {
                                int y = 248 - x;
                                float v = EdgeStrengthAt(map, edge, selected, m.Labels[y * Grad + x], gradient[y * Grad + x]);
                                lo = Math.Min(lo, v);
                                hi = Math.Max(hi, v);
                            }
                            softSummaryA = $"[soft-edge] H の振れ {hi - lo:F3}(最小 {lo:F3}・最大 {hi:F3})・F の隣との差 {fWorstSaved:F3}";
                            Check(hi - lo <= 3.0 * Truncation, $"境の帯(2 次元の場面 H): 境に平行な線(R + G = 248)に沿った強さの振れが小さい(最小 {lo:F3}・最大 {hi:F3}・振れ {hi - lo:F3} ≦ {3.0 * Truncation:F2}。強さは ρ の smoothstep で傾きが最大 3 倍)");
                            // 切り替え SoftEdgeFull: 升の境が全部なだらかな合成のグラデーションでは、同じ強さ
                            bool savedAny = DebugCaptureHooks.SoftEdgeAny;
                            try {
                                DebugCaptureHooks.SoftEdgeAny = true;
                                var edgeAny = map.SoftEdgeBand(selected, edgeWidth);
                                float anyDiff = edgeAny == null ? float.MaxValue : 0f;
                                if (edgeAny != null) {
                                    for (int y = 0; y < Grad; y += 3) {
                                        for (int x = 0; x < Grad; x += 3) {
                                            int label = m.Labels[y * Grad + x];
                                            anyDiff = Math.Max(anyDiff, Math.Abs(EdgeStrengthAt(map, edge, selected, label, gradient[y * Grad + x]) - EdgeStrengthAt(map, edgeAny, selected, label, gradient[y * Grad + x])));
                                        }
                                    }
                                }
                                Check(anyDiff == 0f, $"境の帯(2 次元の場面 H): 接触を広げる切り替え(SoftEdgeAny)を立てても同じ強さ(最大の差 {anyDiff:G3})");
                            } finally {
                                DebugCaptureHooks.SoftEdgeAny = savedAny;
                            }
                        }
                    }
                }
                // 面積の重み: 数画素の切れ端と広い面が、なだらかにつながる(広い面の傾きの列 60→76・切れ端の 4 行 88・その先は硬い境)。
                {
                    var sliverImage = new Color32[Big * Big];
                    for (int y = 0; y < Big; y++) {
                        int level = y < 400 ? 60 + y * 16 / 399 : y < 404 ? 88 : 200;
                        for (int x = 0; x < Big; x++) {
                            sliverImage[y * Big + x] = Rgb(40, 40, level);
                        }
                    }
                    using (var m = Build(sliverImage, Big, Big, edgeSettings)) {
                        var map = MaterialMap.Build(m);
                        int big = m.Labels[10 * Big + 1], sliver = m.Labels[401 * Big + 1];
                        Check(big != sliver && m.Regions[sliver].Area * 20 < m.Regions[big].Area, $"境の帯(面積の重み): 前提: 広い面({m.Regions[big].Area})と切れ端({m.Regions[sliver].Area})が別の領域");
                        foreach (bool sliverSelected in new[] { true, false }) {
                            var selected = new bool[m.RegionCount + 1];
                            selected[sliverSelected ? sliver : big] = true;
                            var edge = map.SoftEdgeBand(selected, edgeWidth);
                            Check(edge != null && edge.Listed[big] && edge.Listed[sliver], $"境の帯(面積の重み・{(sliverSelected ? "切れ端を選ぶ" : "広い面を選ぶ")}): 前提: 両方が帯の升になる");
                            if (edge == null) {
                                continue;
                            }
                            float onBig = map.SoftEdgeStrength(edge, big, sliverImage[399 * Big + 1].r, sliverImage[399 * Big + 1].g, sliverImage[399 * Big + 1].b);
                            float onSliver = map.SoftEdgeStrength(edge, sliver, sliverImage[401 * Big + 1].r, sliverImage[401 * Big + 1].g, sliverImage[401 * Big + 1].b);
                            if (sliverSelected) {
                                Check(onBig < 0.05f && onSliver < 0.5f, $"境の帯(面積の重み・切れ端を選ぶ): 広い面の画素 {onBig:F3}(< 0.05)・切れ端の画素 {onSliver:F3}(弱くなる)");
                                softSummaryC = $"[soft-edge] 面積の重み: 切れ端を選ぶ 広い面 {onBig:F3}・切れ端 {onSliver:F3}";
                            } else {
                                Check(onSliver >= 0.95f, $"境の帯(面積の重み・広い面を選ぶ): 同じ色の選んでいない切れ端の画素は 1 に近い({onSliver:F3})");
                                softSummaryC += $"／広い面を選ぶ 切れ端 {onSliver:F3}";
                            }
                        }
                    }
                }
                // 選んだ升が 1 つだけ(周りは選んでいない升のグラデーション): その升の中心の色の強さ(倍率 1.0 と 0.625。合否は付けない)。
                {
                    const int Grad1 = 256;
                    var gradient1 = new Color32[Grad1 * Grad1];
                    for (int y = 0; y < Grad1; y++) {
                        for (int x = 0; x < Grad1; x++) {
                            gradient1[y * Grad1 + x] = Rgb(x, y, 128);
                        }
                    }
                    using (var m = Build(gradient1, Grad1, Grad1, edgeSettings)) {
                        var map = MaterialMap.Build(m);
                        int only = m.Labels[128 * Grad1 + 128];
                        var selected = new bool[m.RegionCount + 1];
                        selected[only] = true;
                        int cr = (int)(m.Regions[only].R + 0.5f), cg = (int)(m.Regions[only].G + 0.5f), cb = (int)(m.Regions[only].B + 0.5f);
                        var edgeW = map.SoftEdgeBand(selected, edgeWidth);
                        var edgeN = map.SoftEdgeBand(selected, 0.625 * edgeWidth);
                        float sw = edgeW == null ? -1f : map.SoftEdgeStrength(edgeW, only, cr, cg, cb);
                        float sn = edgeN == null ? -1f : map.SoftEdgeStrength(edgeN, only, cr, cg, cb);
                        softSummaryC += $"／升 1 つの中心 1.0→{sw:F3} 0.625→{sn:F3}";
                        // 選んだ領域が 1 つだけ近くにあるとき、F は p から選んだ領域の側(代表色の側)へ寄る。
                        int nbLabel = m.Labels[128 * Grad1 + 148];
                        float sfr = 148f, sfg = 128f, sfb = 128f;
                        bool single = edgeW != null && nbLabel != only && edgeW.Listed[nbLabel];
                        if (single) {
                            map.SoftEdgeSource(edgeW, nbLabel, 148, 128, 128, out sfr, out sfg, out sfb);
                        }
                        Check(single && sfr < 148f - 0.5f, $"境の帯(升が 1 つだけ): 選んだ領域が 1 つだけ近くにあるとき、F は p(148, 128, 128)から選んだ領域(R {m.Regions[only].R:F0})の側へ寄る(F の R {sfr:F2})");
                        softSingle = $"p(148, 128, 128)→({sfr:F1}, {sfg:F1}, {sfb:F1})";
                        Check(edgeW != null && edgeN != null, $"境の帯(升が 1 つだけ): 帯ができる。中心の色の強さ 倍率 1.0 → {sw:F3}・0.625 → {sn:F3}(合否は付けない)");
                        // クリックの倍率 λ: 選んだ升 1 つが広い選んでいない升に囲まれても、クリックの色(升の中心)の強さは 1。λ = 1 なら倍率なしの値と同じ。
                        if (edgeW != null) {
                            double lam = map.SoftEdgeClickLambda(edgeW, only, cr, cg, cb);
                            edgeW.Lambda = lam;
                            float sClick = map.SoftEdgeStrength(edgeW, only, cr, cg, cb);
                            edgeW.Lambda = 1.0;
                            float sPlain = map.SoftEdgeStrength(edgeW, only, cr, cg, cb);
                            Check(lam > 1.0 && sClick >= 0.999f, $"境の帯(クリックの倍率): 選んだ升 1 つが選んでいない升に囲まれても、クリックの色の強さは 1(λ {lam:F2}・強さ {sClick:F3}。倍率なしは {sPlain:F3})");
                            Check(sPlain == sw, $"境の帯(クリックの倍率): λ = 1 なら倍率なしの値と同じ({sPlain:F6} と {sw:F6})");
                            softSummaryC += $"／クリックの λ {lam:F2}→強さ {sClick:F3}";
                        }
                    }
                }
            }

            // 組の多いテクスチャでも隣接の表が壊れない(表を広げる処理を通す): 1 画素ずつ違う市松の組
            const int Many = 400;
            var noisy = new Color32[Many * Many];
            for (int y = 0; y < Many; y++)
                for (int x = 0; x < Many; x++)
                    noisy[y * Many + x] = ((x / 2 + y / 2) & 1) == 0 ? Rgb(40 + (x / 2 % 100) * 2, 200, 40 + (y / 2 % 100) * 2) : Rgb(200, 40 + (x / 2 % 100) * 2, 40 + (y / 2 % 100) * 2);
            using (var m = Build(noisy, Many, Many, new RegionMapSettings { StepMax = 0, SoftStepMax = 0, WidthMax = 0, MinArea = 1 }))
            {
                long contacts = 0;
                var seen = new HashSet<(int, int)>();
                for (int pair = 0; pair < m.AdjacencyCount; pair++)
                {
                    contacts += m.Adjacency[pair].Contact;
                    seen.Add((m.Adjacency[pair].A, m.Adjacency[pair].B));
                }
                long expected = 0;
                for (int y = 0; y < Many; y++)
                    for (int x = 0; x < Many; x++)
                    {
                        if (x + 1 < Many && m.Labels[y * Many + x] != m.Labels[y * Many + x + 1]) expected++;
                        if (y + 1 < Many && m.Labels[y * Many + x] != m.Labels[(y + 1) * Many + x]) expected++;
                    }
                Check(m.AdjacencyCount > 4096, $"組が表の初期の大きさを超える({m.AdjacencyCount})");
                Check(seen.Count == m.AdjacencyCount, "同じ組を 2 度入れない");
                Check(contacts == expected, "接触の合計が隣り合う画素の組の数と合う");
            }

            // 広さ: 既定なら素材そのまま。下げると減り、上げると増える。どちらも単調
            const int WidthSize = 256;
            var widthImage = new Color32[WidthSize * WidthSize];
            for (int y = 0; y < WidthSize; y++)
                for (int x = 0; x < WidthSize; x++)
                {
                    int band = y * 4 / WidthSize;
                    widthImage[y * WidthSize + x] = x < WidthSize / 2
                        ? Rgb(200 - 15 * band, 40 - 3 * band, 40 - 3 * band)
                        : x < WidthSize * 3 / 4 ? Rgb(150, 110, 30) : Rgb(30, 30, 200);
                }
            using (var m = Build(widthImage, WidthSize, WidthSize, s0))
            {
                var map = MaterialMap.Build(m);
                int reds = m.Labels[1 * WidthSize + 1], redFar = m.Labels[(WidthSize - 2) * WidthSize + 1];
                int orange = m.Labels[1 * WidthSize + WidthSize * 5 / 8], blue = m.Labels[1 * WidthSize + WidthSize - 2];
                bool[] At(float width)
                {
                    var z = new ColorZone { tolerance = width, sampleColor = new Color(200f / 255f, 40f / 255f, 40f / 255f, 1f), sampleUV = new Vector2(1.5f / WidthSize, 1.5f / WidthSize) };
                    return map.SelectedRegions(z, WidthSize, WidthSize);
                }
                bool Subset(bool[] x, bool[] y)
                {
                    for (int r = 1; r < x.Length; r++) if (x[r] && !y[r]) return false;
                    return true;
                }
                var standard = At(ZonesJsonDefaults.Tolerance);
                Check(map.MaterialOfRegion[reds] == map.MaterialOfRegion[redFar] && standard[reds] && standard[redFar] && !standard[orange] && !standard[blue], "既定の広さは素材そのまま");
                int Limit(float width)
                {
                    var z = new ColorZone { tolerance = width, sampleColor = new Color(200f / 255f, 40f / 255f, 40f / 255f, 1f), sampleUV = new Vector2(1.5f / WidthSize, 1.5f / WidthSize) };
                    return map.NarrowLimit(map.SelectedRegions(z, WidthSize, WidthSize), z);
                }
                Check(Limit(ZonesJsonDefaults.Tolerance) == -1 && Limit(0.5f) == -1, "既定以上の広さは画素で絞らない");
                Check(Limit(0f) == 0, "いちばん狭いとスポイト色の画素だけ");
                Check(Limit(0f) <= Limit(0.05f) && Limit(0.05f) <= Limit(0.1f) && Limit(0.1f) <= Limit(0.19f) && Limit(0.19f) > 0, "狭める側は単調");
                var wider = At(0.6f);
                var widest = At(1f);
                Check(Subset(standard, wider) && Subset(wider, widest), "広げる側は単調");
                Check(!At(0.3f)[orange] && !widest[orange] && !widest[blue], "広げても別の素材の領域は入らない");
            }

            // 地図の使い回し: 同じ原本なら作り直さず、Clear で手放す。使っている途中に Clear されても壊れない
            var sceneImage = new Color32[N * N];
            for (int i = 0; i < sceneImage.Length; i++) sceneImage[i] = i % N < N / 2 ? Rgb(200, 30, 30) : Rgb(30, 30, 200);
            fixed (Color32* scenePixels = sceneImage)
            {
                Color32* pixels = scenePixels;
                int builds = 0;
                Func<PixelProcessor.MaterialScene> build = () => { builds++; return new PixelProcessor.MaterialScene(pixels, N, N); };
                var cache = new SelectionCache();
                var first = cache.AcquireScene(N, N, build);
                var second = cache.AcquireScene(N, N, build);
                Check(ReferenceEquals(first, second) && builds == 1, "同じ原本なら地図を作り直さない");
                second.Dispose();
                cache.Clear();
                Check(first.Regions.RegionCount == 2, "使っている途中に手放されても読める");
                first.Dispose();
                var third = cache.AcquireScene(N, N, build);
                Check(builds == 2 && !ReferenceEquals(first, third), "Clear の後は作り直す");
                third.Dispose();
                cache.Dispose();
                var afterDispose = cache.AcquireScene(N, N, build);
                Check(builds == 3, "閉じた後は保存しない");
                afterDispose.Dispose();
            }

            Check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == live0, "領域の用途の量が元へ戻る");
            Check(WorkPools.Int.RentedCount == 0, "作業配列を全部返した");
            Console.WriteLine(softSummaryA);
            Console.WriteLine(softSummaryC);
            Console.WriteLine($"{softSummaryD}・単一の升 {softSingle}");
            Console.WriteLine(fails == 0 ? "REGIONSELFTEST ALL PASS" : $"REGIONSELFTEST {fails} FAILED");
            return fails == 0 ? 0 : 1;
        }

        // 組の控え(全部の組をまとめて求めたもの。SoftEdgeKernel.FillPairs)の強さと F が、画素ごとに定義どおり求めた値
        // (MaterialMap.SoftEdgeStrength・SoftEdgeSource)と 1 ビットも違わないこと。選び方・クリックの倍率・並列度を変える。
        // 同じゾーンの選び方を少しずつ変えて、前の帯の控えから引き継いだとき(SoftEdgePairMemo.TryCarry)も同じこと。
        private static unsafe void CheckPairsMatchDefinition(Action<bool, string> check) {
            const int W = 256, H = 256;
            var settings = new RegionMapSettings { StepMax = 12, SoftStepMax = 12, WidthMax = 16, MinArea = 4 };
            long inBand = 0, middle = 0, whole = 0, unset = 0, shared = 0, carried = 0, redone = 0, fullAgain = 0, entered = 0, left = 0, waiting = 0;
            bool noneLeft = true, heldFew = true, reused = true, keptNewest = true, emptyWhenOver = true;
            int heldMost = 0;
            bool strengthSame = true, sourceSame = true, weakOnly = true;
            for (int round = 0; round < 6; round++) {
                var rng = new System.Random(20261225 + round);
                // 2 方向のグラデーション + 小さなざらつき(近い色の小さな領域が多くでき、同じ色が何度も出る)。色の幅は、1 つの一覧が絵の一部だけに届く広さ。
                var image = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        int n = rng.Next(3);
                        image[y * W + x] = new Color32((byte)(10 + x * 4 / 5 + n), (byte)(10 + y * 4 / 5 + n), (byte)(40 + (x + y) / 16), 255);
                    }
                }
                int saved = CoreParallelism.Override;
                CoreParallelism.Override = new[] { 0, 1, 5 }[round % 3];
                try {
                    fixed (Color32* px = image) {
                        using var regions = RegionMap.Build(px, W, H, settings);
                        var map = MaterialMap.Build(regions);
                        // 3 回に 1 回は、選び方の違うゾーン 2 つを交互に動かす(控えを取り違えないこと)。
                        string[] zones = round % 3 == 2 ? new[] { "a", "b" } : new[] { "a" };
                        var selected = new bool[zones.Length][];
                        var listedBefore = new bool[zones.Length][];
                        var edgeBefore = new MaterialMap.SoftEdge[zones.Length];
                        for (int z = 0; z < zones.Length; z++) {
                            selected[z] = new bool[regions.RegionCount + 1];
                            for (int r = 1; r <= regions.RegionCount; r++) {
                                // 半分の回は色で分け(なだらかな境)、半分はでたらめ(選んだ・選んでいないが混ざる)。最後の回はごく一部だけ選び、塗らないほど弱い組を出す。
                                selected[z][r] = round % 2 == 0 ? regions.Regions[r].R + regions.Regions[r].G < 220f - 60f * z : rng.Next(round == 5 ? 80 : 3) == 0;
                            }
                        }
                        bool[][] initial = Array.ConvertAll(selected, s => (bool[])s.Clone());
                        long live = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
                        var lists = new HashSet<long>();
                        for (int step = 0; step < 7; step++) {
                            for (int z = 0; z < zones.Length; z++) {
                                // 許容範囲を 1 段動かしたときのように、選ぶ領域を 1〜3 個だけ変える。
                                int first = 1 + rng.Next(regions.RegionCount - 2);
                                for (int k = 0; step > 0 && k <= step % 3; k++) {
                                    selected[z][first + k] = !selected[z][first + k];
                                }
                                if (step == 4) {
                                    Array.Copy(initial[z], selected[z], selected[z].Length);    // 最初の選び方へ戻す(帯から外れる領域も出す)
                                }
                                var edge = map.SoftEdgeBand(selected[z], settings.WidthMax, zones[z]);
                                if (step == 3) {
                                    edgeBefore[z] = edge;
                                    continue;       // 控えを作らないまま次の帯に替わる: 2 つ前の帯から引き継ぐ
                                }
                                // 倍率は最後の回だけ変える(値は全部求め直し、組だけを引き継ぐ)。
                                edge.Lambda = (round < 3 ? 1.0 : 2.5) + (step == 6 ? 0.5 : 0.0);
                                if (step == 1) {
                                    using SoftEdgePairMemo before = map.AcquireSoftPairs(edgeBefore[z], (byte*)px, W, H);
                                    using SoftEdgePairMemo tooMany = SoftEdgePairMemo.TryCarry(before, edge, edgeBefore[z].Listed, regions, (byte*)px, W, H, 10);
                                    emptyWhenOver &= tooMany.IsEmpty;
                                }
                                using SoftEdgePairMemo pairs = map.AcquireSoftPairs(edge, (byte*)px, W, H);
                                edgeBefore[z] = edge;
                                heldFew &= map.SoftPairMemoCount <= zones.Length * MaterialMap.MaxBandsPerZone;
                                heldMost = Math.Max(heldMost, map.SoftPairMemoCount);
                                for (int r = 1; listedBefore[z] != null && r <= regions.RegionCount; r++) {
                                    entered += edge.Listed[r] && !listedBefore[z][r] ? 1 : 0;
                                    left += !edge.Listed[r] && listedBefore[z][r] ? 1 : 0;
                                }
                                listedBefore[z] = edge.Listed;
                                if (step > 0) {
                                    carried += pairs.Carried;
                                    redone += pairs.Count - pairs.Carried;
                                    fullAgain += pairs.Carried == 0 && step != 6 ? 1 : 0;
                                }
                                for (int i = 0; i < W * H; i++) {
                                    int region = regions.Labels[i];
                                    if (!edge.Listed[region]) {
                                        continue;
                                    }
                                    Color32 c = px[i];
                                    int slot = pairs.Find(SoftEdgePairMemo.KeyOf(region, c.r, c.g, c.b));
                                    float want = map.SoftEdgeStrength(edge, region, c.r, c.g, c.b), got = slot >= 0 ? *pairs.StrengthAt(slot) : float.NaN;
                                    strengthSame &= BitConverter.SingleToInt32Bits(want) == BitConverter.SingleToInt32Bits(got);
                                    uint source = slot >= 0 ? *pairs.SourceAt(slot) : 0u;
                                    if (source == 0u) {
                                        weakOnly &= want <= PixelProcessor.RecolorMinStrength;
                                        unset++;
                                    } else {
                                        map.SoftEdgeSource(edge, region, c.r, c.g, c.b, out float fr, out float fg, out float fb);
                                        sourceSame &= source == SoftEdgeKernel.PackRounded(fr, fg, fb);
                                    }
                                    inBand++;
                                    middle += want > 0f && want < 1f ? 1 : 0;
                                    whole += want == 1f ? 1 : 0;
                                    if (step == 0) {
                                        lists.Add(edge.Lists.IdentityOf(region));
                                    }
                                }
                                if (step > 0) {
                                    continue;
                                }
                                int listed = 0;
                                for (int r = 1; r <= regions.RegionCount; r++) {
                                    listed += edge.Listed[r] ? 1 : 0;
                                }
                                shared += listed - lists.Count;
                                lists.Clear();
                            }
                        }
                        // 直前の選び方へ戻すと、帯も控えも作り直さずに同じものが返る。
                        selected[0][1] = !selected[0][1];
                        var next = map.SoftEdgeBand(selected[0], settings.WidthMax, zones[0]);
                        next.Lambda = edgeBefore[0].Lambda;
                        using (SoftEdgePairMemo there = map.AcquireSoftPairs(next, (byte*)px, W, H)) {
                            selected[0][1] = !selected[0][1];
                            var back = map.SoftEdgeBand(selected[0], settings.WidthMax, zones[0]);
                            back.Lambda = edgeBefore[0].Lambda;
                            using SoftEdgePairMemo again = map.AcquireSoftPairs(back, (byte*)px, W, H);
                            using SoftEdgePairMemo first = map.AcquireSoftPairs(edgeBefore[0], (byte*)px, W, H);
                            reused &= back.Table == edgeBefore[0].Table && next.Table != back.Table && ReferenceEquals(again, first) && !ReferenceEquals(again, there);
                        }
                        // 動かし終えると、ゾーンごとに一番新しい 1 つだけになる。
                        foreach (string zone in zones) {
                            map.KeepNewestBand(zone);
                        }
                        keptNewest &= map.SoftPairMemoCount == zones.Length && map.SoftEdgeBand(selected[0], settings.WidthMax, zones[0]).Table == edgeBefore[0].Table;
                        waiting += map.SoftPairMemoCount;
                        map.RetainZoneBands(Array.Empty<string>());
                        noneLeft &= map.SoftPairMemoCount == 0 && IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == live;
                    }
                } finally {
                    CoreParallelism.Override = saved;
                }
            }
            check(inBand > 10000 && middle > 1000 && whole > 1000 && unset > 0 && shared > 0,
                $"組の控え: 前提: 途中の強さ({middle})・1({whole})・F を求めない弱い組({unset})・同じ一覧を持つ領域({shared})が出る(帯の画素 {inBand})");
            check(carried > 10000 && redone > 1000 && fullAgain < 6, $"組の控え: 前提: 前の帯から写した組({carried})と、求め直した組({redone})の両方が出る(1 つも写せなかった回 {fullAgain})");
            check(entered > 0 && left > 0 && waiting > 0, $"組の控え: 前提: 帯に入る領域({entered})・外れる領域({left})・ゾーンが無くなる前の控え({waiting})が出る");
            check(heldFew && heldMost > 2, $"組の控え: 帯が替わっても、持つ控えはゾーンごとに {MaterialMap.MaxBandsPerZone} つまで(最多 {heldMost})");
            check(reused, "組の控え: 前の選び方へ戻ると、帯と控えを作り直さない");
            check(keptNewest, "組の控え: 動かし終えると、ゾーンごとに一番新しい 1 つだけが残る");
            check(emptyWhenOver, "組の控え: 引き継いだ組が上限を超えるなら、空の控えになる");
            check(noneLeft, "組の控え: ゾーンが無くなると、控えは 1 つも残らない");
            check(strengthSame, "組の控え: 強さが、画素ごとに求めた値と 1 ビットも違わない");
            check(sourceSame, "組の控え: F が、画素ごとに求めた値と同じ");
            check(weakOnly, "組の控え: F を求めていない組は、合成の段が塗らない弱さだけ");
        }

        // 操作中の縮小後の強さ(元の解像度の強さの配列を作らずに縮めたもの MaterialStrengthRows.ShrinkInto と、離れてよい階調だけが違う前のコマの
        // 控えを直したもの ShrinkChanged)が、強さの配列を作ってから縮めた値と 1 ビットも違わないこと。階調を上げ下げし続けた控えも、最初から求めた控えと
        // 強さ・段の印が同じこと。選ぶ領域・帯・色移りの升・倍率が途中で変わる手(ShrinkMoved)も挟む。
        // 混色・細い領域・境の帯・色移りの升・除外・半透明が全部出る絵で、縮小の比と並列度を変える。つながらない半透明を外す段は、
        // 配列の側では定義(DropDetachedTranslucent)をそのまま通す。
        private static unsafe void CheckShrinkMatchesDefinition(Action<bool, string> check) {
            var settings = new RegionMapSettings { StepMax = 12, SoftStepMax = 12, WidthMax = 16, MinArea = 4 };
            long steps = 0, painted = 0, partial = 0, changed = 0, untouched = 0, mixture = 0, thin = 0, banded = 0, tinted = 0, excluded = 0;
            long clear = 0, dropped = 0, joined = 0, skipped = 0, moves = 0, movedTiles = 0, stillTiles = 0;
            bool rowSame = true, freshSame = true, updatedSame = true, levelsSame = true, foldedSame = true, noneLeft = true;
            for (int round = 0; round < 16; round++) {
                // 升の幅は画像の幅で変わる(1024 まで 16 列・4096 で 64 列)。後ろの 4 回は広い画像で回す。
                int W = round < 12 ? 331 : new[] { 1025, 2048, 4096, 5000 }[round - 12], H = round < 12 ? 257 : 53;
                var rng = new System.Random(20261226 + round);
                // なだらかな面の上に、はっきり違う色の帯・1 画素幅の線・その縁の混色を置く。
                var image = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        int n = rng.Next(3);
                        var c = new Color32((byte)(10 + x * 3 / 5 + n), (byte)(10 + y * 3 / 5 + n), (byte)(40 + (x + y) / 16), 255);
                        int sx = (x + y / 5) % 47;
                        if (sx < 9) {
                            var stripe = new Color32((byte)(200 + n), (byte)(60 + n), (byte)(180 + n), 255);
                            c = sx == 0 || sx == 8 ? Color32.Lerp(c, stripe, 0.25f + 0.5f * (y % 40) / 40f) : stripe;
                        } else if (sx == 28) {
                            c = new Color32((byte)(230 + n), (byte)(230 + n), 60, 255);
                        }
                        image[y * W + x] = c;
                    }
                }
                if (round >= 6) {
                    // 半透明: 細長い筋(つながりが長く伸びる)と、でたらめな点と、大きな面。
                    for (int y = 0; y < H; y++) {
                        for (int x = 0; x < W; x++) {
                            bool on = round % 3 == 0 ? (x * 3 + y) % 23 < 4 : round % 3 == 1 ? rng.Next(3) == 0 : y > 90 && x % 60 < 50;
                            if (on) {
                                image[y * W + x].a = (byte)(1 + rng.Next(127));
                            }
                        }
                    }
                }
                int saved = CoreParallelism.Override;
                CoreParallelism.Override = new[] { 0, 1, 5 }[round % 3];
                long live = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
                ulong* mask = (ulong*)System.Runtime.InteropServices.Marshal.AllocHGlobal(((W * H + 63) >> 6) * sizeof(ulong));
                var memos = new List<SoftEdgePairMemo>();
                try {
                    fixed (Color32* px = image) {
                        using var regions = RegionMap.Build(px, W, H, settings);
                        var map = MaterialMap.Build(regions);
                        int count = regions.RegionCount;
                        var selected = new bool[count + 1];
                        var skip = round % 6 == 4 ? new bool[count + 1] : null;
                        for (int r = 1; r <= count; r++) {
                            selected[r] = round % 2 == 0 ? regions.Regions[r].R + regions.Regions[r].G < 220f : rng.Next(3) == 0;
                            if (skip != null) {
                                skip[r] = rng.Next(6) == 0;
                            }
                        }
                        var edge = round % 6 == 5 ? null : map.SoftEdgeBand(selected, settings.WidthMax, "a");
                        if (edge != null && round >= 2) {
                            edge.TintOn = new bool[count + 1];
                            edge.TintR = new float[count + 1];
                            edge.TintG = new float[count + 1];
                            edge.TintB = new float[count + 1];
                            for (int r = 1; r <= count; r++) {
                                if (!selected[r] && rng.Next(8) == 0) {
                                    int f = rng.Next(2);        // 同じ島(同じ F)の升どうしも、違う島どうしも出す
                                    edge.TintOn[r] = edge.InBand[r] = true;
                                    edge.TintR[r] = 40f + 80f * f;
                                    edge.TintG[r] = 60f;
                                    edge.TintB[r] = 200f - 80f * f;
                                }
                            }
                        }
                        int[] colOf = null, rowBase = null;
                        if (round % 2 == 1) {
                            colOf = new int[W];
                            rowBase = new int[H];
                            for (int x = 0; x < W; x++) {
                                colOf[x] = x;
                            }
                            for (int y = 0; y < H; y++) {
                                rowBase[y] = y * W;
                            }
                            new Span<ulong>(mask, (W * H + 63) >> 6).Clear();
                            for (int y = H / 4; y < H / 2; y++) {
                                for (int x = 40; x < 170; x++) {
                                    mask[(y * W + x) >> 6] |= 1UL << ((y * W + x) & 63);
                                }
                            }
                        }
                        byte* rgba = (byte*)px;
                        SoftEdgePairMemo PairsOf(MaterialMap.SoftEdge band) {
                            SoftEdgePairMemo memo = band != null && round % 6 != 3 ? map.AcquireSoftPairs(band, rgba, W, H) : null;
                            if (memo != null) {
                                memos.Add(memo);
                            }
                            return memo;
                        }
                        SoftEdgePairMemo pairs = PairsOf(edge);
                        var sample = image[rng.Next(W * H)];
                        int keepX = round % 4 == 3 ? -1 : rng.Next(W), keepY = keepX < 0 ? -1 : rng.Next(H);
                        var translucent = PixelProcessor.TranslucentRows.Find(px, regions.Labels, W, H);
                        clear += translucent?.Count ?? 0;
                        Color32* source = px;
                        PixelProcessor.MaterialStrengthRows RowsOf(int limit) => new PixelProcessor.MaterialStrengthRows(map, regions, edge, pairs, source, W, H,
                            selected, skip, limit, sample, colOf, rowBase, colOf != null ? mask : null, null);
                        PixelProcessor.ComputeFitSize(W, H, new[] { 128, 97, 256 }[round % 3] * (W / 331), out int dw, out int dh, out _);
                        var po = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = CoreParallelism.Override > 0 ? CoreParallelism.Override : -1 };
                        float[] full = new float[W * H], want = new float[dw * dh], before = new float[dw * dh];
                        var kept = new PixelProcessor.ShrunkStrength("a", dw, dh) { Reach = RowsOf(-1).ReachOf(translucent, keepX, keepY, po) };
                        int narrow = new[] { -1, 40, 200 }[round % 3];
                        for (int step = 0; step < 14; step++) {
                            // 1 階調だけ・数階調・大きく・絞らない(負)・同じ、を行き来する。
                            int next = step == 0 ? narrow : step == 5 ? -1 : step == 6 ? 255 : step == 7 ? 0
                                : step % 3 == 0 ? rng.Next(256) : Math.Clamp((narrow < 0 ? 255 : narrow) + rng.Next(-9, 10), 0, 255);
                            bool[] selectedBefore = selected;
                            MaterialMap.SoftEdge edgeBefore = edge;
                            bool moving = step == 3 || step == 8 || step == 9 || step == 12;
                            if (moving) {
                                // 選ぶ領域を少しだけ入れ替えて、帯を作り直す。色移りの升は引き継いで 1 つ足し引きし、手によって倍率も変える。帯が無くなる手・
                                // 選ぶ領域は同じで帯だけが替わる手も挟む。
                                selected = (bool[])selected.Clone();
                                for (int k = step == 9 ? 0 : 1 + rng.Next(3); k > 0; k--) {
                                    int r = 1 + rng.Next(count);
                                    selected[r] = !selected[r];
                                }
                                edge = round % 6 == 5 || (step == 12 && round % 3 == 0) ? null : map.SoftEdgeBand(selected, settings.WidthMax, "a");
                                if (edge != null) {
                                    edge.Lambda = step == 9 && round % 2 == 0 ? 1.5 : edgeBefore?.Lambda ?? 1.0;
                                    if (edgeBefore?.TintOn != null) {
                                        edge.TintOn = (bool[])edgeBefore.TintOn.Clone();
                                        edge.TintR = (float[])edgeBefore.TintR.Clone();
                                        edge.TintG = (float[])edgeBefore.TintG.Clone();
                                        edge.TintB = (float[])edgeBefore.TintB.Clone();
                                        int turned = 1 + rng.Next(count);
                                        edge.TintOn[turned] = !edge.TintOn[turned];
                                        edge.TintR[turned] = 200f;
                                        for (int r = 1; r <= count; r++) {
                                            edge.TintOn[r] &= !selected[r];
                                            edge.InBand[r] |= edge.TintOn[r];
                                        }
                                    }
                                }
                                pairs = PairsOf(edge);
                            }
                            var rows = RowsOf(next);
                            fixed (float* f = full, d = want) {
                                // 正解の側は、升の印を見ずに全部の画素を読む(印の付け間違いが、両方に同じ穴を空けないように)。
                                var memo = rows.NewMemo();
                                float* one = stackalloc float[W];
                                for (int y = 0; y < H; y++) {
                                    bool any = rows.LiveRow(y, 0, W, f + y * W, null, memo);
                                    rowSame &= rows.Row(y, 0, W, one, null, memo) == any
                                        && new ReadOnlySpan<float>(one, W).SequenceEqual(new ReadOnlySpan<float>(f + y * W, W));
                                    for (int x = 0; x < W; x++) {
                                        skipped += rows.IsLive(x, y) ? 0 : 1;
                                    }
                                }
                                for (int i = 0; i < full.Length; i++) {
                                    joined += px[i].a < 128 && f[i] > 0f ? 1 : 0;
                                }
                                PixelProcessor.DropDetachedTranslucent(f, px, W, H, keepX, keepY, default, keepClear: true);
                                for (int i = 0; i < full.Length; i++) {
                                    dropped += px[i].a < 128 && f[i] > 0f ? 1 : 0;
                                }
                                PixelProcessor.BoxDownsampleStrength(f, W, H, d, dw, dh, po);
                                using var folded = NativeRunLengthFloats.Encode(f, W, H);
                                var viaFolded = new float[want.Length];
                                fixed (float* v = viaFolded) {
                                    PixelProcessor.BoxDownsampleStrength(folded, v, dw, dh, po);
                                }
                                foldedSame &= want.AsSpan().SequenceEqual(viaFolded);
                            }
                            var fresh = new PixelProcessor.ShrunkStrength("a", dw, dh) { Reach = rows.ReachOf(translucent, keepX, keepY, po) };
                            rows.ShrinkInto(fresh, po);
                            freshSame &= want.AsSpan().SequenceEqual(new ReadOnlySpan<float>(fresh.Strength, dw * dh));
                            if (step == 0) {
                                rows.ShrinkInto(kept, po);
                            } else if (moving) {
                                var moved = new PixelProcessor.ShrunkStrength("a", dw, dh) { Reach = rows.ReachOf(translucent, keepX, keepY, po) };
                                rows.ShrinkMoved(moved, kept, selectedBefore, edgeBefore, narrow, po);
                                kept.Release();
                                kept = moved;
                                moves++;
                                foreach (ulong across in rows.TilesMovedFrom(selectedBefore, edgeBefore)) {
                                    movedTiles += Bits.PopCount(across);
                                    stillTiles += rows.TilesAcross - Bits.PopCount(across);
                                }
                            } else {
                                rows.ShrinkChanged(kept, narrow, po);
                            }
                            updatedSame &= want.AsSpan().SequenceEqual(new ReadOnlySpan<float>(kept.Strength, dw * dh));
                            levelsSame &= new ReadOnlySpan<ulong>(fresh.Levels, dw * dh).SequenceEqual(new ReadOnlySpan<ulong>(kept.Levels, dw * dh));
                            fresh.Release();
                            for (int i = 0; i < want.Length; i++) {
                                painted += want[i] > 0f ? 1 : 0;
                                partial += want[i] > 0f && want[i] < 1f ? 1 : 0;
                                if (step > 0 && next != narrow) {
                                    changed += want[i] != before[i] ? 1 : 0;
                                    untouched += want[i] == before[i] ? 1 : 0;
                                }
                            }
                            Array.Copy(want, before, want.Length);
                            narrow = next;
                            steps++;
                        }
                        kept.Release();
                        mixture += regions.MixtureRowFirst[H];
                        for (int r = 1; r <= count; r++) {
                            thin += selected[r] && !regions.Regions[r].HasCore ? 1 : 0;
                            banded += edge != null && edge.Listed[r] ? 1 : 0;
                            tinted += edge?.TintOn != null && edge.TintOn[r] ? 1 : 0;
                        }
                        excluded += colOf != null ? 1 : 0;
                        map.RetainZoneBands(Array.Empty<string>());
                    }
                } finally {
                    foreach (SoftEdgePairMemo memo in memos) {
                        memo.Release();
                    }
                    System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)mask);
                    CoreParallelism.Override = saved;
                }
                noneLeft &= IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == live;
            }
            check(moves == 64 && movedTiles > 100 && stillTiles > 100, $"縮小の強さ: 前提: 選ぶ領域が変わる手({moves})で、求め直す升({movedTiles})と前のまま使う升({stillTiles})が出る");
            check(painted > 10000 && partial > 1000 && changed > 1000 && untouched > 1000,
                $"縮小の強さ: 前提: 塗る({painted})・途中の強さ({partial})・階調で変わる({changed})・変わらない({untouched})画素が出る({steps} 手)");
            check(mixture > 100 && thin > 10 && banded > 100 && tinted > 10 && excluded > 0,
                $"縮小の強さ: 前提: 混色({mixture})・細い領域({thin})・帯({banded})・色移りの升({tinted})・除外({excluded} 回)が出る");
            check(clear > 10000 && dropped > 1000 && joined - dropped > 1000, $"縮小の強さ: 前提: 半透明({clear})のうち、残る({dropped})・つながらず外れる({joined - dropped})画素が出る");
            check(skipped > 100000, $"縮小の強さ: 前提: 読まずに 0 とする画素({skipped})が出る");
            check(rowSame, "縮小の強さ: 塗る領域の無い升を読み飛ばした行が、全部の画素を読んだ行と 1 ビットも違わない");
            check(freshSame, "縮小の強さ: 配列を作らずに縮めた値が、配列を作ってから縮めた値と 1 ビットも違わない");
            check(updatedSame, "縮小の強さ: 前のコマの控えを直した値が、最初から求めた値と 1 ビットも違わない");
            check(foldedSame, "縮小の強さ: 畳んだ強さを 1 行ずつ広げて縮めた値が、配列から縮めた値と 1 ビットも違わない");
            check(levelsSame, "縮小の強さ: 段の印は、離れてよい階調に依らない");
            check(noneLeft, "縮小の強さ: 控えを手放すと、量が元へ戻る");
        }

        // 混色の画素の並びが、画像の向きに依らず番号の昇順で、行ごとの始まりと合うこと。地図は決まった向きに直した画像で作り、元の向きへ戻すので、
        // 上下・左右の反転を 4 通りとも通す(MaterialStrengthRows が、行の一部だけを二分探索で読む)。
        private static unsafe void CheckMixtureOrder(Action<bool, string> check) {
            const int W = 61, H = 47;
            var settings = new RegionMapSettings { StepMax = 12, SoftStepMax = 12, WidthMax = 16, MinArea = 4 };
            bool ordered = true, rowsMatch = true, samePairs = true;
            long most = 0;
            var turned = new HashSet<int>();
            for (int seed = 0; seed < 24; seed++) {
                var rng = new System.Random(20261227 + seed);
                var image = new Color32[W * H];
                for (int y = 0; y < H; y++) {
                    for (int x = 0; x < W; x++) {
                        image[y * W + x] = x / 10 % 2 == 0 ? new Color32(200, 40, 40, 255) : new Color32(40, 40, 200, 255);
                    }
                }
                // 縞の境に、混色の画素を行ごとに違う数だけ置く(向きを戻すとき、並びの真ん中が行の途中に来る)。
                for (int k = 0; k < 60; k++) {
                    int x = 10 * (1 + rng.Next(5)), y = 2 + (int)(rng.NextDouble() * rng.NextDouble() * (H - 4));
                    image[y * W + x] = Color32.Lerp(new Color32(200, 40, 40, 255), new Color32(40, 40, 200, 255), 0.3f + 0.4f * (float)rng.NextDouble());
                }
                for (int flip = 0; flip < 4; flip++) {
                    var view = new Color32[W * H];
                    for (int i = 0; i < view.Length; i++) {
                        int x = i % W, y = i / W;
                        view[((flip & 1) != 0 ? H - 1 - y : y) * W + ((flip & 2) != 0 ? W - 1 - x : x)] = image[i];
                    }
                    fixed (Color32* px = view) {
                        turned.Add(ImageOrientation.Canonical(px, W, H));
                        using var map = RegionMap.Build(px, W, H, settings);
                        most = Math.Max(most, map.MixturePixels);
                        for (int k = 0; k < map.MixturePixels; k++) {
                            int i = map.MixtureIndex[k];
                            ordered &= k == 0 || map.MixtureIndex[k - 1] < i;
                            rowsMatch &= map.MixtureRowFirst[i / W] <= k && k < map.MixtureRowFirst[i / W + 1];
                            samePairs &= map.Mix[i] != RegionMap.MixInterior && map.MixturePartner[k] != map.Labels[i];
                        }
                    }
                }
            }
            check(most > 20 && turned.Count == 4, $"混色の並び: 前提: 混色の画素({most})と、4 通りの向き({turned.Count})が出る");
            check(ordered && rowsMatch, "混色の並び: どの向きの画像でも、番号の昇順で、行ごとの始まりと合う");
            check(samePairs, "混色の並び: 並べ直しても、画素と相手の領域の組は変わらない");
        }

        // 濃淡のある赤い布・青い布に、白いツヤと淡い柄を置いた絵(256 × 256)。
        private static Color32[] ShadedCloth() {
            const int N = 256;
            var rng = new System.Random(20261228);
            var image = new Color32[N * N];
            for (int y = 0; y < N; y++) {
                for (int x = 0; x < N; x++) {
                    float shade = 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Sin(y * 0.05f + x * 0.02f));
                    int n = rng.Next(3);
                    Color32 c = x < N / 2 ? new Color32((byte)(200 * shade + n), (byte)(40 * shade + n), (byte)(50 * shade + n), 255)
                        : new Color32((byte)(50 * shade + n), (byte)(70 * shade + n), (byte)(190 * shade + n), 255);
                    int dx = x % 64 - 32, dy = y % 64 - 32, d = dx * dx + dy * dy;
                    if (d < 60) {
                        c = Color32.Lerp(new Color32(255, 250, 250, 255), c, d / 60f);
                    } else if (dy == 20 && dx > -15 && dx < 15) {
                        c = Color32.Lerp(c, new Color32(255, 255, 255, 255), 0.6f);
                    }
                    image[y * N + x] = c;
                }
            }
            return image;
        }

        // 選択を決めた材料は、作った地図の領域の番号で書いてある。縮小した画像で選んだ項目(最初の 1 回)を、元の解像度で決めた領域と
        // 番号の並びが同じだからといって使い回さないこと。平塗りで領域の少ない絵では、2 つの地図の領域の数も選んだ番号も同じになる。
        private static unsafe void CheckDecisionBelongsToItsMap(Action<bool, string> check) {
            const int N = 2048;
            var image = new Color32[N * N];
            Array.Fill(image, new Color32(0, 0, 255, 255));
            for (int y = 506; y < 516; y++) {
                for (int x = 506; x < 516; x++) {
                    image[y * N + x] = new Color32(255, 0, 0, 255);
                }
            }
            bool saved = DebugCaptureHooks.UseMaterialSelection;
            DebugCaptureHooks.UseMaterialSelection = true;
            try {
                var zone = new ColorZone { name = "map", enabled = true, mode = SelectionMode.ColorPick, tolerance = ZonesJsonDefaults.Tolerance,
                    sampleColor = new Color(1f, 0f, 0f, 1f), targetColor = new Color(0.1f, 0.7f, 0.3f, 1f), sampleUV = new Vector2(511.5f / N, 511.5f / N) };
                zone.EnsureId();
                var zones = new List<ColorZone> { zone };
                var settings = new SettingsCfg().ToRecolorSettings();
                PixelProcessor.ComputeFitSize(N, N, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float scale);
                var small = PixelProcessor.BoxDownsample(image, N, N, pw, ph, scale);
                // 標準の許容範囲までは、選ぶ領域が許容範囲に依らないこと(MaterialScene.ChooseRegions が、標準以下を 1 つの控えにまとめる前提)。
                // 絵は、素材の中に濃淡・ツヤ・淡い柄のあるもの(glintImage と同じ色の並び)と、いまの平塗りの 2 つ。
                bool standardSame = true;
                int standardPicked = 0;
                // つまみで広げる前までの選び方を使い回しても、最初から求めたのと同じこと(MaterialMap.Unwidened。広げる段より前で許容範囲を読む段が増えると、ここで食い違う)。
                bool reusedSame = true, choiceShared = true;
                int reused = 0, sharedChoices = 0;
                foreach (var (picture, size) in new[] { (image, N), (ShadedCloth(), 256) }) {
                    fixed (Color32* pp = picture) {
                        using var scene = new PixelProcessor.MaterialScene(pp, size, size);
                        for (int k = 0; k < 12; k++) {
                            var at = zone.Clone();
                            at.sampleUV = new Vector2((k % 4 + 0.5f) / 4f, (k / 4 + 0.5f) / 3f);
                            PreviewCoords.UvToPixel(at.sampleUV.x, at.sampleUV.y, size, size, out int px0, out int py0);
                            Color32 c = picture[py0 * size + px0];
                            at.sampleColor = new Color(c.r / 255f, c.g / 255f, c.b / 255f, 1f);
                            at.useFloodFill = k % 3 == 0;
                            at.seedUV = at.sampleUV;
                            at.tolerance = ZonesJsonDefaults.Tolerance;
                            bool[] want = scene.Materials.SelectedRegions(at, size, size, out bool[] wantGlint);
                            foreach (float t in new[] { 0.001f, 0.05f, 0.13f, 0.1999f }) {
                                at.tolerance = t;
                                bool[] got = scene.Materials.SelectedRegions(at, size, size, out bool[] gotGlint);
                                standardSame &= want.AsSpan().SequenceEqual(got) && wantGlint.AsSpan().SequenceEqual(gotGlint);
                            }
                            standardPicked += Array.FindAll(want, v => v).Length;
                            // つまみを上げて戻す手。管のあるゾーン(自動調整の後)と、無いゾーン。
                            foreach (bool tube in new[] { false, true }) {
                                if (tube) {
                                    PixelProcessor.TuneZoneByMaterial(pp, size, size, at, null, 0, 0);
                                }
                                MaterialMap.Unwidened held = null;
                                PixelProcessor.MaterialScene.RegionChoice last = null;
                                foreach (float t in new[] { 0.2f, 0.21f, 0.3f, 0.45f, 0.7f, 1f, 0.55f, 0.24f, 0.3f, 0.1f }) {
                                    at.tolerance = t;
                                    MaterialMap.Unwidened before = held, fresh = null;
                                    bool[] got = scene.Materials.SelectedRegions(at, size, size, ref held), all = scene.Materials.SelectedRegions(at, size, size, ref fresh);
                                    reused += before == held ? 1 : 0;
                                    reusedSame &= got.AsSpan().SequenceEqual(all) && held.GlintDecisive.AsSpan().SequenceEqual(fresh.GlintDecisive) && held.Glints.AsSpan().SequenceEqual(fresh.Glints);
                                    var choice = scene.ChooseRegions($"{k}{tube}", at);
                                    choiceShared &= choice.BeforeTint.AsSpan().SequenceEqual(all) && choice.Glints.AsSpan().SequenceEqual(fresh.Glints);
                                    sharedChoices += choice == last ? 1 : 0;
                                    last = choice;
                                }
                            }
                        }
                    }
                }
                check(standardSame && standardPicked > 100, $"材料と地図: 標準の許容範囲までは、選ぶ領域が許容範囲に依らない(選んだ領域 {standardPicked})");
                check(reusedSame && choiceShared && reused > 100 && sharedChoices > 20,
                    $"材料と地図: つまみで広げる前までの選び方を使い回しても同じ(使い回し {reused}・選び方の共有 {sharedChoices})");
                using var full = new SelectionCache();
                using var proxy = new SelectionCache();
                fixed (Color32* px = image) {
                    Color32* source = px;
                    PixelProcessor.ProcessPixelsArray((Color32[])small.Clone(), pw, ph, null, zones, settings, default, selectionCache: proxy, sourcePixels: small);
                    PixelProcessor.ProcessPixelsArray((Color32[])image.Clone(), N, N, null, zones, settings, default, selectionCache: full, sourcePixels: image);
                    int[] hits = new int[2];
                    bool same = true;
                    Color32[] Drag(SelectionCache cache) {
                        var from = PixelProcessor.TryCreateProxyFromFull(source, N, N, in settings, null, full);
                        var o = (Color32[])small.Clone();
                        PixelProcessor.ProcessPixelsArray(o, pw, ph, null, zones, settings, default, selectionCache: cache, sourcePixels: small, proxyFrom: from);
                        return o;
                    }
                    for (int step = 0; step < 2; step++) {
                        zone.tolerance += 0.01f;
                        int before = proxy.DecisionHits;
                        var kept = Drag(proxy);
                        hits[step] = proxy.DecisionHits - before;
                        var fresh = Drag(null);
                        for (int i = 0; i < kept.Length; i++) {
                            same &= kept[i].r == fresh[i].r && kept[i].g == fresh[i].g && kept[i].b == fresh[i].b && kept[i].a == fresh[i].a;
                        }
                    }
                    check(hits[1] == 1, $"材料と地図: 前提: 元の解像度で決めた項目は、次の手で使い回す({hits[1]})");
                    check(hits[0] == 0, $"材料と地図: 縮小した画像の地図で決めた項目を、元の解像度の選択として使い回さない({hits[0]})");
                    check(same, "材料と地図: 使い回しても、最初から求めた出力と同じ");
                    // 確定した選択を縮めて控えた項目も、選択を決めた材料を持つ(次の手で、決めた領域が同じだと分かる)。
                    using var after = new SelectionCache();
                    float confirmed = zone.tolerance;
                    PixelProcessor.ProcessPixelsArray((Color32[])image.Clone(), N, N, null, zones, settings, default, selectionCache: full, sourcePixels: image);
                    int[] hit = new int[2];
                    bool sameAfter = true;
                    for (int step = 0; step < 2; step++) {
                        zone.tolerance = confirmed + 0.01f * step;
                        int before = after.DecisionHits;
                        var kept = Drag(after);
                        hit[step] = after.DecisionHits - before;
                        var fresh = Drag(null);
                        for (int i = 0; i < kept.Length; i++) {
                            sameAfter &= kept[i].r == fresh[i].r && kept[i].g == fresh[i].g && kept[i].b == fresh[i].b && kept[i].a == fresh[i].a;
                        }
                    }
                    check(hit[0] == 0 && hit[1] == 1, $"材料と地図: 確定した選択を縮めた項目は、決めた材料を持ち、次の手で使い回す({hit[0]}・{hit[1]})");
                    check(sameAfter, "材料と地図: 確定した選択の材料を使い回しても、最初から求めた出力と同じ");
                }
            } finally {
                DebugCaptureHooks.UseMaterialSelection = saved;
            }
        }

        // 操作中のコマを途中で取り消しても、次のコマが、控えの無い状態から求めた出力と同じこと。縮小後の強さの控えは、使う間だけ一覧から外す
        // (MaterialScene.TakeShrunk)ので、取り消しで無くなったり中途半端な中身が残ったりしないこと・控えを全部手放すと量が元へ戻ることも見る。
        // 取り消す時期は経過時間で決まるので、どの段で抜けるかは回るたびに変わる。
        private static unsafe void CheckCancelledDrag(Action<bool, string> check) {
            const int N = 1400;
            var image = new Color32[N * N];
            // 1 つの色の、明るさが段々に違う部品を並べる。許容範囲を上げるほど、クリックした所から離れた明るさの部品まで選ぶ。
            const int Parts = 14;
            var levels = new System.Random(7);
            var light = new float[Parts * Parts];
            for (int k = 0; k < light.Length; k++) {
                light[k] = 0.4f + 0.04f * levels.Next(15);
            }
            for (int y = 0; y < N; y++) {
                for (int x = 0; x < N; x++) {
                    float v = light[y * Parts / N * Parts + x * Parts / N] + 0.002f * ((x + 2 * y) / 14 % 6);
                    image[y * N + x] = new Color32((byte)(220 * v), (byte)(120 * v), (byte)(160 * v), 255);
                }
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            long live = IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection);
            int finalized = IrocaNativeMemory.FinalizedCount(NativeUsage.Selection);
            bool saved = DebugCaptureHooks.UseMaterialSelection;
            DebugCaptureHooks.UseMaterialSelection = true;
            int cancelled = 0;
            bool same = true;
            var seen = new HashSet<int>();
            try {
                var zone = new ColorZone { name = "drag", enabled = true, mode = SelectionMode.ColorPick, tolerance = ZonesJsonDefaults.Tolerance,
                    targetColor = new Color(0.1f, 0.7f, 0.3f, 1f), sampleUV = new Vector2(0.4f, 0.4f) };
                PreviewCoords.UvToPixel(zone.sampleUV.x, zone.sampleUV.y, N, N, out int clickX, out int clickY);
                Color32 clicked = image[clickY * N + clickX];
                zone.sampleColor = new Color(clicked.r / 255f, clicked.g / 255f, clicked.b / 255f, 1f);
                OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out float labL, out float labA, out float labB);
                zone.materialTube = new[] { 0.02f, labL - 0.05f, labL + 0.05f, labL, labA, labB };   // 自動調整の後と同じ形
                zone.EnsureId();
                var zones = new List<ColorZone> { zone };
                var settings = new SettingsCfg().ToRecolorSettings();
                PixelProcessor.ComputeFitSize(N, N, IrocaConsts.Preview.ProxyMaxSize, out int pw, out int ph, out float scale);
                var small = PixelProcessor.BoxDownsample(image, N, N, pw, ph, scale);
                using var full = new SelectionCache { KeepAttachments = false };
                using var proxy = new SelectionCache();
                fixed (Color32* px = image) {
                    Color32* source = px;
                    PixelProcessor.ProcessPixelsArray((Color32[])image.Clone(), N, N, null, zones, settings, default, selectionCache: full, sourcePixels: image);
                    Color32[] Drag(SelectionCache fullCache, SelectionCache cache, System.Threading.CancellationToken ct) {
                        var from = PixelProcessor.TryCreateProxyFromFull(source, N, N, in settings, null, fullCache);
                        var o = (Color32[])small.Clone();
                        PixelProcessor.ProcessPixelsArray(o, pw, ph, null, zones, settings, ct, selectionCache: cache, sourcePixels: small, proxyFrom: from);
                        return o;
                    }
                    var rng = new System.Random(20261224);
                    long frame = 0;                     // 最後まで回った直近のコマの長さ(Stopwatch の刻み)
                    // 1 コマ回す。stopAt(コマの長さに対する割合)を渡すと、その時点で取り消す。戻り値は出力(取り消せたら null)。
                    Color32[] Step(double? stopAt) {
                        long begin = System.Diagnostics.Stopwatch.GetTimestamp();
                        using var cts = new System.Threading.CancellationTokenSource();
                        System.Threading.Thread stop = null;
                        if (stopAt is double part) {
                            // OS のタイマーは十数 ms の刻みで、1 コマより長い。待つ時間は自分で測る。
                            long until = begin + (long)(part * frame);
                            stop = new System.Threading.Thread(() => {
                                while (System.Diagnostics.Stopwatch.GetTimestamp() < until) {
                                    System.Threading.Thread.SpinWait(50);
                                }
                                cts.Cancel();
                            });
                            stop.Start();
                        }
                        try {
                            Color32[] o = Drag(full, proxy, cts.Token);
                            frame = System.Diagnostics.Stopwatch.GetTimestamp() - begin;
                            return o;
                        } catch (OperationCanceledException) {
                            return null;
                        } catch (AggregateException e) when (e.InnerException is OperationCanceledException) {
                            return null;
                        } finally {
                            stop?.Join();
                        }
                    }
                    // 半分は離れた値へ飛ぶ(選ぶ領域が変わり、前のコマの控えを読みながら新しい控えを作る)。残りは 1 刻みだけ動かす。
                    void Move() => zone.tolerance = rng.Next(2) == 0 ? 0.05f + 0.9f * (float)rng.NextDouble()
                        : Mathf.Clamp(zone.tolerance + (rng.Next(2) == 0 ? 0.01f : -0.01f), 0.02f, 1f);
                    for (int round = 0; round < 20; round++) {
                        // 続けて 2 コマ取り消す(PC の混み具合で最後まで回ってしまうことがあるので、取り消せるまで手を替えて試す)。
                        for (int k = 0, tries = 0; round > 0 && k < 2 && tries < 60; tries++) {
                            Move();
                            // 選択はコマの前の方で決まるので、取り消す時点も前へ寄せる。
                            double at = rng.NextDouble();
                            if (Step(at * at) == null) {
                                k++;
                                cancelled++;
                            }
                        }
                        Move();
                        Color32[] kept = Step(null);
                        using var clean = new SelectionCache { KeepAttachments = false };
                        PixelProcessor.ProcessPixelsArray((Color32[])image.Clone(), N, N, null, zones, settings, default, selectionCache: clean, sourcePixels: image);
                        clean.AcquireScene(N, N, () => new PixelProcessor.MaterialScene(source, N, N)).Dispose();
                        Color32[] want = Drag(clean, null, default);
                        int painted = 0;
                        for (int i = 0; i < want.Length; i++) {
                            same &= kept[i].r == want[i].r && kept[i].g == want[i].g && kept[i].b == want[i].b && kept[i].a == want[i].a;
                            painted += want[i].r != small[i].r || want[i].g != small[i].g || want[i].b != small[i].b ? 1 : 0;
                        }
                        seen.Add(painted);
                    }
                }
            } finally {
                DebugCaptureHooks.UseMaterialSelection = saved;
            }
            check(cancelled >= 19 && seen.Count > 6, $"取り消したコマ: 前提: 途中で取り消したコマ({cancelled})と、塗る範囲の違う手({seen.Count} 通り)が出る");
            check(same, "取り消したコマ: 次のコマが、控えの無い状態から求めた出力と 1 ビットも違わない");
            check(IrocaNativeMemory.LiveBytesOf(NativeUsage.Selection) == live && IrocaNativeMemory.FinalizedCount(NativeUsage.Selection) == finalized,
                "取り消したコマ: 控えを手放すと、量が元へ戻る(返し忘れをファイナライザが回収した分も無い)");
        }

        // 成分の地図の番号が、基準のビンと明部のビンの全部の組で、式どおりの値(余白 = min(0.16, 1.5 × (明部 − 基準)))を返し、番号の大小が (基準, 余白) の大小と同じで、
        // 同じ値の組は同じ番号になること。
        private static void CheckComponentRefs(Action<bool, string> check) {
            bool exact = true, ordered = true;
            for (int mid = 0; mid < 256; mid++) {
                ushort last = 0;
                for (int high = 0; high < 256; high++) {
                    ushort code = PixelProcessor.ComponentRef.Of(mid, high);
                    float m = mid / 255f, u = Mathf.Min(0.16f, 1.5f * Mathf.Max(0f, high / 255f - m));
                    exact &= code != PixelProcessor.ComponentRef.None && PixelProcessor.ComponentRef.Mid[code] == m && PixelProcessor.ComponentRef.Up[code] == u;
                    ordered &= high == 0 || (code == last) == (u == PixelProcessor.ComponentRef.Up[last]) && code >= last;
                    last = code;
                }
                ordered &= mid == 0 || PixelProcessor.ComponentRef.Of(mid, 0) > PixelProcessor.ComponentRef.Of(mid - 1, 255);
            }
            check(exact && PixelProcessor.ComponentRef.Mid[PixelProcessor.ComponentRef.None] < 0f, "成分の地図の番号: どの組も、式どおりの基準と余白を返す");
            check(ordered, "成分の地図の番号: 番号の大小が、基準 → 余白の大小と同じ(同じ値は同じ番号)");
        }

        // 帯の画素へ配る基準が、定義どおりの総当たり(箱の中の地図のある画素のうち、4 近傍の距離 → 番号の大きい方)と同じこと。
        // 近い所だけの窓・倍々に広げた窓・全体の 1 つの窓のどれも通るように、配る元の遠さと配る先の多さを変える。並列度にも依らない。
        private static unsafe void CheckSpreadMatchesDefinition(Action<bool, string> check) {
            const int W = 331, H = 257;
            var rng = new System.Random(20261224);
            for (int round = 0; round < 12; round++) {
                int[] labels = new int[W * H];
                var mix = new byte[W * H];
                var strength = new float[W * H];
                var refs = new ushort[W * H];
                var scan = round % 3 == 0
                    ? new SelectionCache.PostBox { Has = true, MinX = 0, MinY = 0, MaxX = W - 1, MaxY = H - 1 }
                    : new SelectionCache.PostBox { Has = true, MinX = 7 + round, MinY = 5, MaxX = W - 11, MaxY = H - 3 - round };
                int parts = 1 + round % 4;                                  // 地図のある矩形(少ないほど、遠い配る先ができる)
                for (int k = 0; k < parts; k++) {
                    int rx = rng.Next(W - 20), ry = rng.Next(H - 20), rw = 1 + rng.Next(18), rh = 1 + rng.Next(18);
                    int mid = rng.Next(1, 5) * 51;
                    ushort v = PixelProcessor.ComponentRef.Of(mid, Math.Min(255, mid + rng.Next(1, 3) * 8));    // 同じ基準の部品も混ぜる(同点の決め方)
                    for (int y = ry; y < ry + rh; y++) {
                        for (int x = rx; x < rx + rw; x++) {
                            refs[y * W + x] = v;
                        }
                    }
                }
                int spread = round < 4 ? 40 : round < 8 ? 6 : 2;            // 配る先の割合(1 / spread)
                for (int i = 0; i < W * H; i++) {
                    labels[i] = rng.Next(spread) == 0 ? 1 : 0;
                    strength[i] = rng.Next(5) == 0 ? 0f : 1f;
                    mix[i] = (byte)(rng.Next(9) == 0 ? 200 : 0);
                }
                const float Zone = 0.3f;
                var sources = new List<int>();
                for (int y = scan.MinY; y <= scan.MaxY; y++) {
                    for (int x = scan.MinX; x <= scan.MaxX; x++) {
                        // 総当たりを速くするため、まわり 4 画素が全部地図にある画素は、配る元の候補から外す(それより近い画素が必ずある)。
                        int i = y * W + x;
                        bool inner = x > scan.MinX && x < scan.MaxX && y > scan.MinY && y < scan.MaxY
                            && refs[i - 1] == refs[i] && refs[i + 1] == refs[i] && refs[i - W] == refs[i] && refs[i + W] == refs[i];
                        if (refs[i] != 0 && !inner) {
                            sources.Add(i);
                        }
                    }
                }
                var want = (ushort[])refs.Clone();
                for (int y = scan.MinY; y <= scan.MaxY; y++) {
                    for (int x = scan.MinX; x <= scan.MaxX; x++) {
                        int i = y * W + x;
                        if (refs[i] != 0 || !(strength[i] > 0.5f) || labels[i] != 1 || mix[i] >= 128) {
                            continue;
                        }
                        int best = int.MaxValue;
                        ushort nearest = 0;
                        foreach (int s in sources) {
                            int d = Math.Abs(s % W - x) + Math.Abs(s / W - y);
                            if (d < best || (d == best && refs[s] > nearest)) {
                                best = d;
                                nearest = refs[s];
                            }
                        }
                        if (PixelProcessor.ComponentRef.Mid[nearest] > Zone) {
                            want[i] = nearest;
                        }
                    }
                }
                foreach (int degree in new[] { 0, 1, 3 }) {
                    int saved = CoreParallelism.Override;
                    CoreParallelism.Override = degree;
                    var got = (ushort[])refs.Clone();
                    try {
                        fixed (int* pl = labels)
                        fixed (byte* px = mix)
                        fixed (float* ps = strength)
                        fixed (ushort* pr = got) {
                            var band = new PixelProcessor.BandPixels(pl, px, new[] { false, true }, null, null);
                            PixelProcessor.SpreadComponentRefToBand(ps, W, H, pr, band, Zone, scan, default);
                        }
                    } finally {
                        CoreParallelism.Override = saved;
                    }
                    check(got.AsSpan().SequenceEqual(want),
                        $"帯の基準: 定義どおりの総当たりと同じ(配置 {round}・並列度 {degree})");
                }
            }
        }
    }
}
