// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// --fliptest <in.raw>: 画像と、上下を反転した画像で領域・素材の地図を作り、段ごとに分割が同じかを比べる(読むだけ)。
//   段: つなぐ(MergeFlat の後)・領域(最終)・素材・素材のまとめ前。同じ分割 = 番号の付け方を除いて、同じ画素の集合に分かれている。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        private static string FlipCompare(int[] a, int[] b, int w, int h) {
            // b は反転済みの並びで渡される(a と同じ向きに戻したもの)。-1 と 0 は背景。
            var pair = new Dictionary<long, int>();
            for (int i = 0; i < a.Length; i++) {
                int x = a[i] <= 0 ? -1 : a[i], y = b[i] <= 0 ? -1 : b[i];
                long key = ((long)x << 32) | (uint)y;
                pair.TryGetValue(key, out int c);
                pair[key] = c + 1;
            }
            var outA = new Dictionary<int, int>();
            var outB = new Dictionary<int, int>();
            foreach (var kv in pair) {
                int x = (int)(kv.Key >> 32), y = (int)(uint)kv.Key;
                outA.TryGetValue(x, out int ca); outA[x] = ca + 1;
                outB.TryGetValue(y, out int cb); outB[y] = cb + 1;
            }
            long same = 0;
            foreach (var kv in pair) {
                int x = (int)(kv.Key >> 32), y = (int)(uint)kv.Key;
                if (outA[x] == 1 && outB[y] == 1) {
                    same += kv.Value;
                }
            }
            return string.Format(CultureInfo.InvariantCulture, "{{\"groups_a\":{0},\"groups_b\":{1},\"same_px\":{2:F6},\"diff_px\":{3}}}",
                outA.Count, outB.Count, (double)same / a.Length, a.Length - same);
        }

        private static T[] FlipOrient<T>(T[] src, int w, int h, int t) {
            // t の bit 0 = 上下反転・bit 1 = 左右反転。2 回かけると元に戻る。
            var r = new T[src.Length];
            for (int y = 0; y < h; y++) {
                int y2 = (t & 1) != 0 ? h - 1 - y : y;
                for (int x = 0; x < w; x++) {
                    r[(long)y2 * w + ((t & 2) != 0 ? w - 1 - x : x)] = src[(long)y * w + x];
                }
            }
            return r;
        }

        private static unsafe int RunFlipTest(string[] args) {
            var (w, h, pixels) = ReadRgbaRaw(args[1]);
            // 0 = 元・1 = 上下反転・2 = 左右反転・3 = 180 度回転。
            int[][] labels = new int[4][];
            int[][] mats = new int[4][];
            int[][] subs = new int[4][];
            var times = new long[4];
            var phases = new string[4];
            int[] counts = new int[4], matCounts = new int[4];
            for (int it = -1; it < 4; it++) {
                int k = it < 0 ? 0 : it;
                var src = k == 0 ? pixels : FlipOrient(pixels, w, h, k);
                var sw = Stopwatch.StartNew();
                PixelProcessor.MaterialScene scene;
                fixed (Color32* p = src) {
                    scene = new PixelProcessor.MaterialScene(p, w, h);
                }
                times[k] = sw.ElapsedMilliseconds;
                var lab = new int[w * h]; var mat = new int[w * h]; var sub = new int[w * h];
                int[] mor = scene.Materials.MaterialOfRegion, sor = scene.Materials.SubOfRegion;
                for (int i = 0; i < lab.Length; i++) {
                    int l = scene.Regions.Labels[i];
                    lab[i] = l; mat[i] = l > 0 ? mor[l] : 0; sub[i] = l > 0 ? sor[l] : 0;
                }
                phases[k] = string.Join(",", scene.Regions.PhaseMs);
                // 反転した入力の結果は、入力と同じ向きの並び。元の向きへ戻して並べる。
                labels[k] = k == 0 ? lab : FlipOrient(lab, w, h, k);
                mats[k] = k == 0 ? mat : FlipOrient(mat, w, h, k);
                subs[k] = k == 0 ? sub : FlipOrient(sub, w, h, k);
                counts[k] = scene.Regions.RegionCount; matCounts[k] = scene.Materials.Count;
                scene.Dispose();
            }
            var sb = new System.Text.StringBuilder();
            sb.Append("{\"size\":[" + w + "," + h + "]");
            string[] names = { "O", "V", "H", "R" };
            for (int k = 1; k < 4; k++) {
                sb.Append(",\"" + names[k] + "\":{\"ms\":[" + times[0] + "," + times[k] + "],\"phases\":[\"" + phases[0] + "\",\"" + phases[k] + "\"]"
                    + ",\"regions\":[" + counts[0] + "," + counts[k] + "],\"materials\":[" + matCounts[0] + "," + matCounts[k] + "]"
                    + ",\"labels\":" + FlipCompare(labels[0], labels[k], w, h)
                    + ",\"material\":" + FlipCompare(mats[0], mats[k], w, h)
                    + ",\"sub\":" + FlipCompare(subs[0], subs[k], w, h) + "}");
            }
            sb.Append("}");
            Console.WriteLine(sb.ToString());
            return 0;
        }
    }
}
