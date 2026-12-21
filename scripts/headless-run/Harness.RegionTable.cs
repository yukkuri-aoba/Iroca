// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// 新しい選択(0.5.0 の作り直し)の「どの領域を選ぶか」を表の上で試すための書き出しの口(読むだけ。製品の論理は変えない)。
//   - IROCA_REGIONTABLE_ZONE=<path>: --oneshot の自動調整の前後のゾーン(管を含む。ONESHOT 行には管が出ない)を JSON で書く。
//   - --regiontable <in.raw> <cases.json> <outDir>: テクスチャ 1 枚につき領域と素材の地図を 1 回だけ作り、テクスチャの表と、
//     ケース(自動調整の前後のゾーンと AI 提案)ごとの領域の状態を書く。ケースごとに、自動調整を同じ提案でやり直して
//     ワンショットの調整後のゾーンと一致するか、段を同じ順に呼んだ結果が SelectedRegions と一致するかを確かめる。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        private static Dictionary<string, object> AutoTuneWithRegionTableZone(EditSession s, ColorZone z) {
            string path = Environment.GetEnvironmentVariable("IROCA_REGIONTABLE_ZONE");
            if (string.IsNullOrEmpty(path)) {
                return s.AutoTune(z);
            }
            var before = RegionTableZoneState(z);
            var doc = s.AutoTune(z);
            File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, object> {
                ["before"] = before,
                ["after"] = RegionTableZoneState(z),
            }));
            return doc;
        }

        private static Dictionary<string, object> RegionTableZoneState(ColorZone z) => new Dictionary<string, object> {
            ["sample"] = new[] { z.sampleColor.r, z.sampleColor.g, z.sampleColor.b, z.sampleColor.a },
            ["sampleUV"] = new[] { z.sampleUV.x, z.sampleUV.y },
            ["tolerance"] = z.tolerance,
            ["tube"] = z.materialTube,
            ["extraSamples"] = z.extraSamples?.Count ?? 0,
            ["useFloodFill"] = z.useFloodFill,
            ["seedUV"] = new[] { z.seedUV.x, z.seedUV.y },
        };

        private static float[] RegionTableFloats(JsonElement e) {
            if (e.ValueKind != JsonValueKind.Array) {
                return null;
            }
            var list = new List<float>();
            foreach (var v in e.EnumerateArray()) {
                list.Add(v.GetSingle());
            }
            return list.ToArray();
        }

        private static ColorZone RegionTableZone(JsonElement st) {
            float[] c = RegionTableFloats(st.GetProperty("sample"));
            float[] uv = RegionTableFloats(st.GetProperty("sampleUV"));
            return new ColorZone {
                sampleColor = new Color(c[0], c[1], c[2], c[3]),
                sampleUV = new Vector2(uv[0], uv[1]),
                tolerance = st.GetProperty("tolerance").GetSingle(),
                materialTube = RegionTableFloats(st.GetProperty("tube")),
                extraSamples = new List<Color>(),
                useFloodFill = false,
            };
        }

        private static void RegionTableWriteInts(string path, int[] values, int from) {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);
            for (int i = from; i < values.Length; i++) {
                bw.Write(values[i]);
            }
        }

        private static bool SameTune(ColorZone x, ColorZone y) {
            bool tube = (x.materialTube == null && y.materialTube == null)
                || (x.materialTube != null && y.materialTube != null
                    && ((ReadOnlySpan<float>)x.materialTube).SequenceEqual(y.materialTube));
            return tube && x.sampleColor == y.sampleColor && x.sampleUV == y.sampleUV && Math.Abs(x.tolerance - y.tolerance) < 1e-6f;
        }

        private static unsafe int RunRegionTable(string[] args) {
            var total = Stopwatch.StartNew();
            var (w, h, pixels) = ReadRgbaRaw(args[1]);
            using var casesDoc = JsonDocument.Parse(File.ReadAllText(args[2]));
            string outDir = args[3];
            Directory.CreateDirectory(outDir);
            var buildSw = Stopwatch.StartNew();
            PixelProcessor.MaterialScene scene;
            fixed (Color32* p = pixels) {
                scene = new PixelProcessor.MaterialScene(p, w, h);
            }
            long buildMs = buildSw.ElapsedMilliseconds;
            int fails = 0;
            try {
                RegionMap regions = scene.Regions;
                MaterialMap materials = scene.Materials;
                int n = regions.RegionCount;
                int[] sub = materials.SubOfRegion;

                // テクスチャの表: ラベル(下原点の int32)・領域・隣接・混色の画素
                using (var fs = new FileStream(Path.Combine(outDir, "labels.bin"), FileMode.Create, FileAccess.Write)) {
                    fs.Write(new ReadOnlySpan<byte>(regions.Labels, w * h * sizeof(int)));
                }
                using (var fs = new FileStream(Path.Combine(outDir, "regions.bin"), FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs)) {
                    // 1 行 17 個(4 バイト): Area, Interior, MinX, MinY, MaxX, MaxY, BoxMin, BoxMax, material, sub(int)・R, G, B, L, a, b(float)・予備 0
                    for (int r = 1; r <= n; r++) {
                        RegionInfo info = regions.Regions[r];
                        OkLab.RgbToOklab(info.R / 255f, info.G / 255f, info.B / 255f, out float L, out float a, out float b);
                        bw.Write(info.Area); bw.Write(info.InteriorArea);
                        bw.Write(info.MinX); bw.Write(info.MinY); bw.Write(info.MaxX); bw.Write(info.MaxY);
                        bw.Write(info.BoxMin); bw.Write(info.BoxMax);
                        bw.Write(materials.MaterialOfRegion[r]); bw.Write(sub[r]);
                        bw.Write(info.R); bw.Write(info.G); bw.Write(info.B);
                        bw.Write(L); bw.Write(a); bw.Write(b);
                        bw.Write(0);
                    }
                }
                using (var fs = new FileStream(Path.Combine(outDir, "adj.bin"), FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs)) {
                    for (int k = 0; k < regions.AdjacencyCount; k++) {
                        RegionAdjacency e = regions.Adjacency[k];
                        bw.Write(e.A); bw.Write(e.B); bw.Write(e.Contact); bw.Write(e.MixtureContact); bw.Write(e.SoftContact);
                    }
                }
                using (var fs = new FileStream(Path.Combine(outDir, "mixture.bin"), FileMode.Create, FileAccess.Write))
                using (var bw = new BinaryWriter(fs)) {
                    // 1 行: 画素の番号(下原点)・相手の領域・被覆率(0〜255)
                    for (int k = 0; k < regions.MixturePixels; k++) {
                        int i = regions.MixtureIndex[k];
                        bw.Write(i); bw.Write(regions.MixturePartner[k]); bw.Write((int)regions.Mix[i]);
                    }
                }

                var caseDocs = new List<Dictionary<string, object>>();
                foreach (var c in casesDoc.RootElement.GetProperty("cases").EnumerateArray()) {
                    var csw = Stopwatch.StartNew();
                    string name = c.GetProperty("name").GetString();
                    ColorZone before = RegionTableZone(c.GetProperty("before"));
                    ColorZone after = RegionTableZone(c.GetProperty("after"));

                    // AI 提案(下原点)。領域ごとの画素数は MaterialMap.TuneZone と同じ数え方
                    bool[] ev = null;
                    int ew = 0, eh = 0;
                    var evPath = c.GetProperty("evidence");
                    if (evPath.ValueKind == JsonValueKind.String) {
                        (ew, eh, ev) = ReadMaskRaw(evPath.GetString());
                    }
                    var perRegion = new int[n + 1];
                    if (ev != null) {
                        int* lab = regions.Labels;
                        for (int y = 0; y < eh; y++) {
                            int ty = y * h / eh;
                            for (int x = 0; x < ew; x++) {
                                if (ev[y * ew + x]) {
                                    perRegion[lab[ty * w + x * w / ew]]++;
                                }
                            }
                        }
                        perRegion[0] = 0;
                    }

                    // 自動調整を同じ提案でやり直す(提案の取り違えの検査)
                    var retuned = before.Clone();
                    retuned.extraSamples = new List<Color>();
                    if (ev != null) {
                        fixed (bool* e = ev) {
                            materials.TuneZone(retuned, w, h, e, ew, eh);
                        }
                    } else {
                        materials.TuneZone(retuned, w, h, null, 0, 0);
                    }
                    bool tuneMatch = SameTune(retuned, after);
                    // 提案なしでやり直した結果とも比べる(提案を使わなかった自動調整か)
                    var retunedNoEv = before.Clone();
                    retunedNoEv.extraSamples = new List<Color>();
                    materials.TuneZone(retunedNoEv, w, h, null, 0, 0);
                    bool tuneMatchNoEvidence = SameTune(retunedNoEv, after);

                    // クリックの領域・アンカー・投票の前後の素材
                    PreviewCoords.UvToPixel(before.sampleUV.x, before.sampleUV.y, w, h, out int cx, out int cy);
                    int home = regions.Labels[cy * w + cx];
                    int anchor = home > 0 ? materials.AnchorRegion(home) : 0;
                    int mine = anchor > 0 ? materials.MaterialOfRegion[anchor] : 0;
                    float[] perRegionF = null;
                    if (ev != null) {
                        perRegionF = new float[n + 1];
                        for (int r = 0; r <= n; r++) {
                            perRegionF[r] = perRegion[r];
                        }
                    }
                    int picked = home > 0 ? materials.PickMaterial(home, perRegionF) : 0;

                    // 調整後のゾーンの選択を段ごとに。段の順序は書き写さず、SelectedRegions が記録する追跡(MaterialTrace)から読む
                    int m = materials.MaterialOfColor(after.sampleColor, after.HasSampleUV, after.sampleUV, w, h);
                    PreviewCoords.UvToPixel(after.sampleUV.x, after.sampleUV.y, w, h, out int gx, out int gy);
                    int ground = regions.Labels[gy * w + gx];
                    var trace = new MaterialTrace(n + 1);
                    bool[] final = materials.SelectedRegions(after, w, h, out _, trace);
                    var status = new byte[n + 1];
                    for (int r = 1; r <= n; r++) {
                        // bit1: 素材で選んだ  bit2: 管の後も選んでいる(管で落ちていない)  bit4: 最終
                        bool byMaterial = trace.EnterStage[r] == (byte)MaterialStage.Material;
                        if (byMaterial) {
                            status[r] |= 1;
                            if (trace.DropStage[r] != (byte)MaterialStage.Tube) {
                                status[r] |= 2;
                            }
                        }
                    }
                    // bit3: 管を全部の領域に当てたときに通るか(素材に依らない。管が無ければ全部通る)
                    var tubeAll = new bool[n + 1];
                    for (int r = 1; r <= n; r++) {
                        tubeAll[r] = true;
                    }
                    if (after.materialTube != null && after.materialTube.Length >= 3) {
                        materials.ApplyTube(tubeAll, after.materialTube);
                    }
                    for (int r = 1; r <= n; r++) {
                        if (tubeAll[r]) {
                            status[r] |= 8;
                        }
                    }
                    bool widened = after.tolerance > ZonesJsonDefaults.Tolerance;
                    bool selMatch = true;
                    for (int r = 1; r <= n; r++) {
                        if (final[r]) {
                            status[r] |= 4;
                        }
                        if (final[r] != ((trace.Flags[r] & MaterialTrace.FlagFinal) != 0)) {
                            selMatch = false;
                        }
                    }
                    if (!(tuneMatch || tuneMatchNoEvidence) || !selMatch) {
                        fails++;
                    }
                    File.WriteAllBytes(Path.Combine(outDir, name + "_status.bin"), status);
                    RegionTableWriteInts(Path.Combine(outDir, name + "_prop.bin"), perRegion, 0);
                    caseDocs.Add(new Dictionary<string, object> {
                        ["name"] = name,
                        ["home"] = home, ["anchor"] = anchor, ["mine"] = mine, ["picked"] = picked,
                        ["material"] = m, ["ground"] = ground,
                        ["tube"] = after.materialTube,
                        ["tolerance"] = after.tolerance,
                        ["widened"] = widened,
                        ["tuneMatch"] = tuneMatch, ["tuneMatchNoEvidence"] = tuneMatchNoEvidence, ["selMatch"] = selMatch,
                        ["evidenceSize"] = new[] { ew, eh },
                        ["ms"] = csw.ElapsedMilliseconds,
                    });
                }
                File.WriteAllText(Path.Combine(outDir, "info.json"), JsonSerializer.Serialize(new Dictionary<string, object> {
                    ["w"] = w, ["h"] = h, ["regions"] = n, ["materials"] = materials.Count,
                    ["adjacency"] = regions.AdjacencyCount, ["mixturePixels"] = regions.MixturePixels,
                    ["buildMs"] = buildMs, ["totalMs"] = total.ElapsedMilliseconds,
                    ["cases"] = caseDocs,
                }));
            } finally {
                scene.Dispose();
            }
            Console.WriteLine($"REGIONTABLE cases fails={fails.ToString(CultureInfo.InvariantCulture)}");
            return fails == 0 ? 0 : 1;
        }
    }
}
