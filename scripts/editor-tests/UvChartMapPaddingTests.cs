// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// メッシュ右クリックの UV チャート地図は、にじみ代を割り当てたあと半径の外を落とした持ち主だけを持つ
    /// (<see cref="UvChartMap.AssignPaddingBaked"/>)。従来の「AssignPadding してから同じ半径で引く」と
    /// どの画素・どのマスクも同じになることを、ランダムな三角形で確かめる。
    /// AssignPadding 側(ハーネスが距離と持ち主を書き出す経路)のビット不変は refactor_abcheck の uvcharts が見る。
    /// </summary>
    public unsafe class UvChartMapPaddingTests {
        private static bool[] Take(NativeBools mask) {
            var array = mask.ToArray();
            mask.Release();
            return array;
        }

        // 離れた三角形と、辺を共有する四角(2 三角形で 1 チャート)を混ぜる。UV は 0..1 の外へ少しはみ出させる。
        private static List<UvChartSource> RandomSources(int seed) {
            var rng = new System.Random(seed);
            float R(float lo, float hi) => lo + (float)rng.NextDouble() * (hi - lo);
            var sources = new List<UvChartSource>();
            for (int s = 0; s < 3; s++) {
                var uv = new List<Vector2>();
                var tris = new List<int>();
                for (int k = 0; k < 6; k++) {
                    float cx = R(-0.05f, 1.05f), cy = R(-0.05f, 1.05f), r = R(0.01f, 0.12f);
                    int b = uv.Count;
                    if (k % 2 == 0) {
                        uv.Add(new Vector2(cx - r, cy - r)); uv.Add(new Vector2(cx + r, cy - r));
                        uv.Add(new Vector2(cx + r, cy + r)); uv.Add(new Vector2(cx - r, cy + r));
                        tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                    } else {
                        uv.Add(new Vector2(cx, cy + r)); uv.Add(new Vector2(cx - r, cy - r)); uv.Add(new Vector2(cx + R(0f, r), cy - r));
                        tris.AddRange(new[] { b, b + 1, b + 2 });
                    }
                }
                sources.Add(new UvChartSource {
                    name = "s" + s,
                    uv = uv.ToArray(),
                    triangles = tris.ToArray(),
                    scale = s == 2 ? new Vector2(0.5f, 0.5f) : Vector2.one,
                    offset = s == 2 ? new Vector2(0.25f, 0.5f) : Vector2.zero,
                });
            }
            return sources;
        }

        [TestCase(200, 150, 1, -1)]   // -1 = 既定の半径
        [TestCase(200, 150, 2, 0)]
        [TestCase(97, 61, 3, 3)]
        [TestCase(256, 256, 4, 20)]
        public void Baked_MatchesAssignPaddingThenLookup(int w, int h, int seed, int radius) {
            var sources = RandomSources(seed);
            using var full = UvChartMap.Build(w, h, sources);
            full.AssignPadding();
            using var baked = UvChartMap.Build(w, h, sources);
            if (radius < 0) {
                radius = baked.DefaultPaddingRadius;
            }
            baked.AssignPaddingBaked(radius);

            Assert.Greater(full.ChartCount, 0);
            int owned = 0;
            for (int y = -1; y <= h; y++) {
                for (int x = -1; x <= w; x++) {
                    int want = full.ChartAt(x, y, radius);
                    Assert.AreEqual(want, baked.ChartAt(x, y, radius), $"({x}, {y})");
                    if (want >= 0) {
                        owned++;
                    }
                }
            }
            Assert.Greater(owned, 0);

            System.Func<int, bool>[] selects = { c => c == 0, c => c % 2 == 1, c => true };
            foreach (var sel in selects) {
                CollectionAssert.AreEqual(Take(full.MaskOf(sel, radius)), Take(baked.MaskOf(sel, radius)));
            }
            CollectionAssert.AreEqual(Take(full.ExcludeOtherSources(new[] { 1 }, radius)),
                                      Take(baked.ExcludeOtherSources(new[] { 1 }, radius)));
        }

        [TestCase(200, 150, 1)]
        [TestCase(97, 61, 3)]
        [TestCase(256, 256, 4)]
        public void BuildBaked_MatchesBuildThenAssignPaddingBaked(int w, int h, int seed) {
            // 作る間も 2 バイトで持つ経路(BuildBaked)は、4 バイトで描いて焼き込む経路と全画素で同じ(Mono でも。全件の突き合わせは unit-run)。
            var sources = RandomSources(seed);
            using var full = UvChartMap.Build(w, h, sources);
            full.AssignPadding();
            using var fast = UvChartMap.BuildBaked(w, h, sources);
            int radius = fast.DefaultPaddingRadius;
            Assert.IsTrue(fast.Raster == null && fast.Owner == null);
            for (int y = -1; y <= h; y++) {
                for (int x = -1; x <= w; x++) {
                    Assert.AreEqual(full.ChartAt(x, y, radius), fast.ChartAt(x, y, radius), $"({x}, {y})");
                }
            }
            CollectionAssert.AreEqual(Take(full.MaskOf(c => c % 2 == 1, radius)), Take(fast.MaskOf(c => c % 2 == 1, radius)));
        }

        [Test]
        public void Baked_PacksOwnersIntoTwoBytesPerPixel() {
            // 焼き込んだ地図はウィンドウが開いている間ずっと持つ。島の数が 65535 未満なら 1 画素 2 バイト(以前は 4 バイト)。
            const int W = 128, H = 64;
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            using var map = UvChartMap.Build(W, H, RandomSources(6));
            map.AssignPaddingBaked(map.DefaultPaddingRadius);
            Assert.AreEqual((long)W * H * sizeof(ushort), IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) - before,
                "焼き込んだ地図が 1 画素 2 バイトになっていない");
            Assert.IsTrue(map.Owner == null, "詰め直した後も 4 バイトの持ち主が読める");
        }

        [Test]
        public void Baked_WithTooManyChartsKeepsFourBytesAndMatches() {
            // 島が 65535 以上あると 2 バイトに収まらないので、4 バイトのまま持つ。引いた結果は、詰め直さない経路(AssignPadding)と同じ。
            const int W = 600, H = 600, Side = 260;   // 260² = 67,600 個の離れた三角形 = 67,600 個の島
            var uv = new Vector2[Side * Side * 3];
            var tris = new int[Side * Side * 3];
            float cell = 1f / Side;
            for (int gy = 0; gy < Side; gy++) {
                for (int gx = 0; gx < Side; gx++) {
                    int b = (gy * Side + gx) * 3;
                    float x = gx * cell, y = gy * cell;
                    uv[b] = new Vector2(x + 0.1f * cell, y + 0.1f * cell);
                    uv[b + 1] = new Vector2(x + 0.9f * cell, y + 0.1f * cell);
                    uv[b + 2] = new Vector2(x + 0.1f * cell, y + 0.9f * cell);
                    tris[b] = b; tris[b + 1] = b + 1; tris[b + 2] = b + 2;
                }
            }
            var sources = new List<UvChartSource> { new UvChartSource { name = "many", uv = uv, triangles = tris } };
            using var full = UvChartMap.Build(W, H, sources);
            Assert.GreaterOrEqual(full.ChartCount, ushort.MaxValue, "テストの前提: 島が 65535 以上");
            full.AssignPadding();
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            using var baked = UvChartMap.Build(W, H, sources);
            int radius = baked.DefaultPaddingRadius;
            baked.AssignPaddingBaked(radius);
            Assert.AreEqual((long)W * H * sizeof(int), IrocaNativeMemory.LiveBytesOf(NativeUsage.Other) - before,
                "島が多い地図が 4 バイトのままでない");
            for (int y = 0; y < H; y += 7) {
                for (int x = 0; x < W; x += 5) {
                    Assert.AreEqual(full.ChartAt(x, y, radius), baked.ChartAt(x, y, radius), $"({x}, {y})");
                }
            }
            CollectionAssert.AreEqual(Take(full.MaskOf(c => c % 3 == 0, radius)), Take(baked.MaskOf(c => c % 3 == 0, radius)));
        }

        [Test]
        public void Baked_DropsArraysAndRejectsOtherRadius() {
            using var map = UvChartMap.Build(64, 64, RandomSources(5));
            map.AssignPaddingBaked(4);
            Assert.IsTrue(map.Raster == null);
            Assert.IsTrue(map.OwnerDistance == null);
            Assert.Throws<System.InvalidOperationException>(() => map.ChartAt(1, 1, 5));
            Assert.Throws<System.InvalidOperationException>(() => map.MaskOf(c => true, 3));
            Assert.Throws<System.InvalidOperationException>(() => map.AssignPadding());
        }

        [TestCase(0)]
        [TestCase(4)]
        public void Unpadded_LooksUpRasterOnly(int radius) {
            using var map = UvChartMap.Build(120, 90, RandomSources(6));
            int* raster = map.Raster;
            for (int y = 0; y < 90; y++) {
                for (int x = 0; x < 120; x++) {
                    Assert.AreEqual(raster[y * 120 + x], map.ChartAt(x, y, radius), $"({x}, {y})");
                }
            }
            int* dist = map.OwnerDistance;
            for (int i = 0; i < 120 * 90; i++) {
                Assert.AreEqual(raster[i] >= 0 ? 0 : int.MaxValue, dist[i]);
            }
        }

        [Test]
        public void Dispose_ReturnsTheMemory() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Other);
            var map = UvChartMap.Build(64, 64, RandomSources(7));
            map.AssignPadding();
            Assert.AreEqual(1, map.OwnerDistance != null ? 1 : 0);
            Assert.Greater(IrocaNativeMemory.LiveBytesOf(NativeUsage.Other), before);
            map.Dispose();
            map.Dispose();   // 何度呼んでもよい
            Assert.AreEqual(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Other));
        }
    }
}
