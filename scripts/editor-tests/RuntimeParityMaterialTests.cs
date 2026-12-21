// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// <see cref="RuntimeParityTests"/> の新しい選択版。新しい選択(0.5.0 の作り直し)を立てて製品の経路で回した出力が、
    /// ハーネス(net8)を IROCA_MATERIAL_SELECTION=1 で回した出力(scripts/headless-run/expected_material。
    /// 作り方は scripts/golden/make_material_expected.py)と一致するかを測る。新しい選択は領域と素材の地図・色の距離・
    /// 連結成分の計算が旧い選択と別なので、Mono と net8 の丸めの違いが別の所に出うる。
    /// 判定は RuntimeParityTests と同じ許容(最大差 2・差のある画素 1% まで)。
    /// </summary>
    public class RuntimeParityMaterialTests {
        private const int MaxAbsDiff = 2;
        private const double MaxDiffFrac = 0.01;

        private static string Repo => Environment.GetEnvironmentVariable("IROCA_REPO");
        private static string GoldenDir => Path.Combine(Repo ?? "", "scripts", "golden");
        // 期待値はハーネスの隣(EditMode を試作のコミットで回す --code-from がテストと一緒に送る場所)。入力と zones は scripts/golden。
        private static string ExpectedDir => Path.Combine(Repo ?? "", "scripts", "headless-run", "expected_material");

        public static IEnumerable<string> Labels() {
            string dir = ExpectedDir;
            if (string.IsNullOrEmpty(Repo) || !Directory.Exists(dir)) {
                return new[] { "(期待値なし)" };
            }
            return Directory.GetFiles(dir, "*.png")
                .Select(p => Path.GetFileNameWithoutExtension(p))
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
        }

        private TestAssets _assets;

        [SetUp] public void SetUp() => _assets = TestAssets.Create();
        [TearDown] public void TearDown() => _assets.Dispose();

        [TestCaseSource(nameof(Labels))]
        public void GoldenCase_MatchesHarness_WithMaterialSelection(string label) {
            if (string.IsNullOrEmpty(Repo) || label == "(期待値なし)") {
                Assert.Ignore("IROCA_REPO か scripts/headless-run/expected_material が無い。scripts/Run-EditorTests.ps1 から実行してください");
            }

            string input = Path.Combine(GoldenDir, "cases", label + ".png");
            string zones = File.ReadAllText(Path.Combine(GoldenDir, "cases", label + ".zones.json"));
            string expectedPng = Path.Combine(ExpectedDir, label + ".png");

            string src = _assets.WriteBytes(label + ".png", File.ReadAllBytes(input));
            string outPath = _assets.Folder + "/" + label + "_out.png";
            string json;
            using (MaterialSelectionFlag.On()) {
                Assert.IsTrue(DebugCaptureHooks.UseMaterialSelection, "テストの前提: 新しい選択が立っている");
                json = IrocaAutomation.RecolorWithZones(src, zones, outPath);
            }
            var result = JsonUtility.FromJson<IrocaAutomation.RecolorResult>(json);
            Assert.IsTrue(result.ok, $"{label}: 製品経路が失敗しました: {result.error}");

            var actual = Decode(File.ReadAllBytes(TestAssets.Abs(outPath)), out int w, out int h);
            var expected = Decode(File.ReadAllBytes(expectedPng), out int ew, out int eh);
            Assert.AreEqual((ew, eh), (w, h), $"{label}: 寸法");

            int maxDiff = 0, diffPx = 0;
            for (int i = 0; i < actual.Length; i++) {
                int d = Math.Max(Math.Max(Math.Abs(actual[i].r - expected[i].r), Math.Abs(actual[i].g - expected[i].g)),
                                 Math.Max(Math.Abs(actual[i].b - expected[i].b), Math.Abs(actual[i].a - expected[i].a)));
                if (d > 0) {
                    diffPx++;
                }
                if (d > maxDiff) {
                    maxDiff = d;
                }
            }
            double frac = diffPx / (double)actual.Length;
            string line = $"material:{label}\t{(diffPx == 0 ? "exact" : "differs")}\tmax_diff={maxDiff}\tdiff_px={diffPx}/{actual.Length}";
            TestContext.WriteLine(line);
            string report = Environment.GetEnvironmentVariable("IROCA_PARITY_REPORT");
            if (!string.IsNullOrEmpty(report)) {
                File.AppendAllText(report, line + "\n");
            }
            Assert.IsTrue(maxDiff <= MaxAbsDiff && frac <= MaxDiffFrac,
                $"{label}: Unity(Mono) とハーネス(net8) の新しい選択の出力が食い違います: 最大差 {maxDiff}、差のある画素 {diffPx}/{actual.Length} ({frac:P2})");
        }

        [Test]
        public void MaterialSelectionFlag_IsRestored() {
            bool before = DebugCaptureHooks.UseMaterialSelection;
            using (MaterialSelectionFlag.On()) {
                Assert.IsTrue(DebugCaptureHooks.UseMaterialSelection);
            }
            Assert.AreEqual(before, DebugCaptureHooks.UseMaterialSelection, "新しい選択の切り替えがテストの外へ漏れた");
        }

        private static Color32[] Decode(byte[] png, out int w, out int h) {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try {
                Assert.IsTrue(tex.LoadImage(png), "PNG を読めません");
                w = tex.width; h = tex.height;
                return tex.GetPixels32();
            } finally { UnityEngine.Object.DestroyImmediate(tex); }
        }
    }
}
