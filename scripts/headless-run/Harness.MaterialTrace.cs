// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
// 新しい選択の領域ごとの追跡(MaterialTrace)の表と理由の画像(--explain)。開発者だけが使う調査用の機能で、製品の出力は変えない。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Iroca {
    internal static partial class Harness {
        // 理由ごとの色。列挙の番号から決める(段・理由を足したら自動で色が付く)。選んだ・足した理由は明るく、足さなかった理由はその色を暗くして描く。
        // 見分けやすい色(理由の番号で引く。足りなければ番号から決まる色)。
        private static readonly Color32[] s_materialPalette = {
            new Color32(230, 25, 75, 255), new Color32(60, 180, 75, 255), new Color32(255, 225, 25, 255), new Color32(0, 130, 200, 255),
            new Color32(245, 130, 48, 255), new Color32(145, 30, 180, 255), new Color32(70, 240, 240, 255), new Color32(240, 50, 230, 255),
            new Color32(210, 245, 60, 255), new Color32(250, 190, 212, 255), new Color32(0, 128, 128, 255), new Color32(220, 190, 255, 255),
            new Color32(170, 110, 40, 255), new Color32(255, 250, 200, 255), new Color32(128, 0, 0, 255), new Color32(170, 255, 195, 255),
            new Color32(128, 128, 0, 255), new Color32(255, 215, 180, 255), new Color32(0, 0, 128, 255), new Color32(255, 255, 255, 255),
        };

        private static Color32 MaterialReasonColor(byte reason) {
            reason = (byte)(reason & ~MaterialTrace.PixelFinalBit);
            if (reason == 0) {
                return new Color32(90, 90, 90, 255);
            }
            if (reason <= s_materialPalette.Length) {
                return s_materialPalette[reason - 1];
            }
            Color c = Color.HSVToRGB(((reason * 0.381966f) % 1f), 0.75f, 1f);
            return c;
        }

        private static string F(float v) => float.IsNaN(v) ? "" : v.ToString("0.####", CultureInfo.InvariantCulture);

        /// <summary>領域ごとの TSV(領域番号・面積・代表色・素材・入った段・外した段・理由の段・理由・量・しきい・最後に試した段と理由・旗・選択段の強さの平均)。</summary>
        private static void WriteMaterialTraceTsv(string path, MaterialTrace tr) {
            var sb = new StringBuilder();
            sb.Append("region\tarea\trgb\tmaterial\tenter\tdrop\treason_stage\treason\tvalue\tlimit\tlast_stage\tlast_reason\tkept_out\tfinal\ttint\tglint_e\tmean_strength\n");
            for (int r = 1; r < tr.Count; r++) {
                byte fl = tr.Flags[r];
                sb.Append(r).Append('\t').Append(tr.Area[r]).Append('\t')
                    .Append(tr.Rgb[r * 3].ToString("x2")).Append(tr.Rgb[r * 3 + 1].ToString("x2")).Append(tr.Rgb[r * 3 + 2].ToString("x2")).Append('\t')
                    .Append(tr.Material[r]).Append('\t')
                    .Append(tr.EnterStage[r] == 0 ? "" : MaterialTrace.StageName(tr.EnterStage[r])).Append('\t')
                    .Append(tr.DropStage[r] == 0 ? "" : MaterialTrace.StageName(tr.DropStage[r])).Append('\t')
                    .Append(tr.ReasonStage[r] == 0 ? "" : MaterialTrace.StageName(tr.ReasonStage[r])).Append('\t')
                    .Append(tr.Reason[r] == 0 ? "" : MaterialTrace.ReasonName(tr.Reason[r])).Append('\t')
                    .Append(F(tr.Value[r])).Append('\t').Append(F(tr.Limit[r])).Append('\t')
                    .Append(tr.LastStage[r] == 0 ? "" : MaterialTrace.StageName(tr.LastStage[r])).Append('\t')
                    .Append(tr.LastReason[r] == 0 ? "" : MaterialTrace.ReasonName(tr.LastReason[r])).Append('\t')
                    .Append((fl & MaterialTrace.FlagKeptOut) != 0 ? 1 : 0).Append('\t')
                    .Append((fl & MaterialTrace.FlagFinal) != 0 ? 1 : 0).Append('\t')
                    .Append((fl & MaterialTrace.FlagTint) != 0 ? 1 : 0).Append('\t')
                    .Append((fl & MaterialTrace.FlagDecisive) != 0 ? 1 : 0).Append('\t')
                    .Append(F(tr.MeanStrength[r])).Append('\n');
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            // 素材をまとめる判定の記録(組ごと)と、領域ごとのまとめる前の素材。
            var mg = new StringBuilder();
            mg.Append("pair\ta\tb\tdistance\tradius_min\tsoft_ratio\tcontact_share\tarea_ratio\tweight_a\tweight_b\tshade\tmerged\n");
            if (tr.Merges != null) {
                for (int k = 0; k < tr.Merges.Length; k++) {
                    var m = tr.Merges[k];
                    mg.Append("P\t").Append(m.A).Append('\t').Append(m.B).Append('\t').Append(m.Distance.ToString("G6", CultureInfo.InvariantCulture)).Append('\t').Append(m.RadiusMin.ToString("G6", CultureInfo.InvariantCulture)).Append('\t')
                        .Append(m.SoftRatio.ToString("G6", CultureInfo.InvariantCulture)).Append('\t').Append(m.ContactShare.ToString("G6", CultureInfo.InvariantCulture)).Append('\t')
                        .Append(m.AreaRatio.ToString("G6", CultureInfo.InvariantCulture)).Append('\t').Append(m.WeightA.ToString("G6", CultureInfo.InvariantCulture)).Append('\t').Append(m.WeightB.ToString("G6", CultureInfo.InvariantCulture)).Append('\t')
                        .Append(m.Shade ? 1 : 0).Append('\t').Append(m.Merged ? 1 : 0).Append('\n');
                }
            }
            if (tr.SubMaterial != null) {
                for (int r = 1; r < tr.Count; r++) {
                    mg.Append("R\t").Append(r).Append('\t').Append(tr.SubMaterial[r]).Append('\n');
                }
            }
            if (tr.Tangential != null) {
                for (int r = 1; r < tr.Count && r < tr.Tangential.Length; r++) {
                    if (!float.IsNaN(tr.Tangential[r])) {
                        mg.Append("T\t").Append(r).Append('\t').Append(tr.Tangential[r].ToString("G6", CultureInfo.InvariantCulture)).Append('\n');
                    }
                }
            }
            File.WriteAllText(path.Replace("_material_trace.tsv", "_material_merge.tsv"), mg.ToString(), new UTF8Encoding(false));
        }

        /// <summary>領域ごとの履歴の TSV(起きた順の 1 行ずつ: 通し番号・領域・段・何が起きたか・理由・その後の扱い(0 = 塗らない・1 = 塗る・2 = 色移りの升)・量・しきい)。</summary>
        private static void WriteMaterialSteps(string path, MaterialTrace tr) {
            using var o = new StreamWriter(path, false, new UTF8Encoding(false));
            o.Write("order\tregion\tstage\tkind\treason\tstate\tvalue\tlimit\n");
            for (int k = 0; k < tr.Steps.Count; k++) {
                MaterialTrace.Step s = tr.Steps[k];
                o.Write($"{k}\t{s.Region}\t{s.Stage}\t{s.Kind}\t{s.Reason}\t{s.State}\t{F(s.Value)}\t{F(s.Limit)}\n");
            }
        }

        // 走った順の段ごとの、足した・外した・断った・記録せずに変えた領域の数。
        private static List<object> MaterialStageSummary(MaterialTrace tr) {
            var counts = new Dictionary<MaterialStage, int[]>();
            foreach (MaterialTrace.Step s in tr.Steps) {
                if (!counts.TryGetValue(s.Stage, out int[] c)) {
                    counts[s.Stage] = c = new int[4];
                }
                c[(int)s.Kind]++;
            }
            var rows = new List<object>();
            foreach (MaterialStage stage in tr.Stages) {
                int[] c = counts.TryGetValue(stage, out int[] found) ? found : new int[4];
                rows.Add(new Dictionary<string, object> {
                    ["stage"] = stage.ToString(), ["entered"] = c[(int)MaterialTrace.StepKind.Enter], ["dropped"] = c[(int)MaterialTrace.StepKind.Drop],
                    ["rejected"] = c[(int)MaterialTrace.StepKind.Reject], ["unrecorded"] = c[(int)MaterialTrace.StepKind.Unrecorded],
                });
            }
            return rows;
        }

        private static Color32 PixelRuleColor(MaterialPixelRule rule) => rule switch {
            MaterialPixelRule.None => new Color32(60, 60, 60, 255),
            MaterialPixelRule.Region => new Color32(255, 255, 255, 255),
            MaterialPixelRule.TintCell => new Color32(70, 240, 240, 255),
            MaterialPixelRule.ThinCoverage => new Color32(255, 160, 0, 255),
            MaterialPixelRule.RimShare => new Color32(240, 50, 230, 255),
            MaterialPixelRule.EdgeShare => new Color32(230, 25, 75, 255),
            MaterialPixelRule.Mixture => new Color32(60, 180, 75, 255),
            MaterialPixelRule.TintMixture => new Color32(0, 130, 200, 255),
            MaterialPixelRule.TintBeside => new Color32(145, 90, 255, 255),
            MaterialPixelRule.CutByExclusion => new Color32(128, 0, 0, 255),
            MaterialPixelRule.DetachedTranslucent => new Color32(128, 128, 0, 255),
            MaterialPixelRule.OutsideCloth => new Color32(0, 0, 128, 255),
            _ => new Color32(255, 0, 255, 255),
        };

        /// <summary>
        /// 画素の強さを決めた式の画像と、比べる道具(dev_safe の trace_diff.py)が読む画像を書く。
        /// _pixel_rule.png = 式ごとの色(凡例は legend.json の pixelRules)。強さが 0 の画素は暗く、塗る領域の内側は元の絵の明るさを透かす。
        /// _data_regions.png = 領域の番号(R + G × 256 + B × 65536)。_data_pixels.png = R: 式の番号・G: 選択の段の強さ・B: 最後の強さ(どちらも × 255)。
        /// </summary>
        private static List<object> WritePixelRules(string prefix, ExplainCapture.ZoneTrace t, Color32[] original, float[] final, int w, int h) {
            var pixels = new long[128];
            var painted = new long[128];
            var sum = new double[128];
            using (var view = new PngRgbWriter(prefix + "_pixel_rule.png", w, h))
            using (var regions = new PngRgbWriter(prefix + "_data_regions.png", w, h))
            using (var data = new PngRgbWriter(prefix + "_data_pixels.png", w, h)) {
                Color32[] viewRow = new Color32[w], regionRow = new Color32[w], dataRow = new Color32[w];
                for (int line = 0; line < h; line++) {
                    int y = s_explainTopOrigin ? line : h - 1 - line;
                    for (int x = 0; x < w; x++) {
                        int i = y * w + x, region = t.Regions[i];
                        byte code = (byte)(t.PixelRule[i] & ~MaterialTrace.PixelRuleOn);
                        float s = t.MaterialStrength[i];
                        pixels[code]++;
                        painted[code] += s > 0f ? 1 : 0;
                        sum[code] += s;
                        Color32 o = original[i];
                        byte g = (byte)((o.r * 299 + o.g * 587 + o.b * 114) / 1000);
                        var rule = (MaterialPixelRule)code;
                        viewRow[x] = Shade(Mix(PixelRuleColor(rule), new Color32(g, g, g, 255), rule == MaterialPixelRule.Region || rule == MaterialPixelRule.None ? 0.4f : 0.9f), s > 0f ? 1f : 0.45f);
                        regionRow[x] = new Color32((byte)region, (byte)(region >> 8), (byte)(region >> 16), 255);
                        dataRow[x] = new Color32(code, ToByte(s), ToByte(final[i]), 255);
                    }
                    view.WriteRow(viewRow);
                    regions.WriteRow(regionRow);
                    data.WriteRow(dataRow);
                }
            }
            var legend = new List<object>();
            for (int k = 0; k < pixels.Length; k++) {
                if (pixels[k] > 0) {
                    Color32 c = PixelRuleColor((MaterialPixelRule)k);
                    legend.Add(new Dictionary<string, object> {
                        ["code"] = k, ["rule"] = ((MaterialPixelRule)k).ToString(), ["color"] = new int[] { c.r, c.g, c.b },
                        ["pixels"] = pixels[k], ["painted"] = painted[k], ["meanStrength"] = Math.Round(sum[k] / pixels[k], 4),
                    });
                }
            }
            return legend;
        }

        private static byte ToByte(float strength) => (byte)Mathf.Clamp(Mathf.RoundToInt(strength * 255f), 0, 255);

        /// <summary>
        /// 理由ごとに領域を色分けした画像。選ばれた領域(最終・色移り)は理由の色を明るく、選ばれなかった領域は暗く。理由の無い画素(領域の外)と余白は元の明るさを落とした灰色。
        /// 凡例(出てきた理由の色と領域数・画素数)を返す。
        /// </summary>
        private static List<object> WriteMaterialTraceImage(string path, MaterialTrace tr, Color32[] original, int w, int h) {
            var regions = new long[256];
            var pixels = new long[256];
            for (int r = 1; r < tr.Count; r++) {
                regions[tr.Reason[r]]++;
                pixels[tr.Reason[r]] += tr.Area[r];
            }
            using (var png = new PngRgbWriter(path, w, h)) {
                var row = new Color32[w];
                for (int line = 0; line < h; line++) {
                    int y = s_explainTopOrigin ? line : h - 1 - line;
                    for (int x = 0; x < w; x++) {
                        int i = y * w + x;
                        Color32 o = original[i];
                        byte g = (byte)((o.r * 299 + o.g * 587 + o.b * 114) / 1000);
                        Color32 gray = new Color32(g, g, g, 255);
                        byte rs = tr.PixelReason[i];
                        // 選ばれた領域は理由の色を明るく、選ばれなかった領域は暗く(影のように落とす)。
                        bool fin = (rs & MaterialTrace.PixelFinalBit) != 0;
                        row[x] = (rs & ~MaterialTrace.PixelFinalBit) == 0 ? Shade(gray, 0.35f) : Shade(Mix(MaterialReasonColor(rs), gray, 0.7f), fin ? 1f : 0.55f);
                    }
                    png.WriteRow(row);
                }
            }
            var legend = new List<object>();
            for (int k = 1; k < 256; k++) {
                if (regions[k] > 0) {
                    Color32 c = MaterialReasonColor((byte)k);
                    legend.Add(new Dictionary<string, object> {
                        ["reason"] = MaterialTrace.ReasonName((byte)k), ["color"] = new int[] { c.r, c.g, c.b },
                        ["regions"] = regions[k], ["pixels"] = pixels[k],
                    });
                }
            }
            return legend;
        }
    }
}
