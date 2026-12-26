// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Iroca.EditorTests {
    /// <summary>
    /// 自動化 API（<see cref="IrocaAutomation"/>。MCP・batchmode の入口）が、UI でプリセットを読み込んで
    /// 書き出したときと同じ処理を通るか。プリセットに入っているマスク（除外・含める）も当たること。
    /// </summary>
    public class AutomationTests {
        private const int W = 16, H = 8;
        private static readonly Color32 Red = new Color32(200, 30, 30, 255);

        private TestAssets _assets;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            // 登録（apply=avatar）は NDMF が使えないと断る。NDMF の無いホストでも登録の経路を確かめるため、
            // 判定だけを使えるとみなす（断る判定そのものは AvatarApplyBlocked_InPlayModeOrWithoutNdmf で見る）。
            IrocaAutomation.AssumeNdmfForTests = true;
        }

        [TearDown]
        public void TearDown() {
            IrocaAutomation.CancelRecolorJob();   // 待ちのまま落ちたテストの依頼を、次のテストへ持ち越さない
            IrocaAutomation.AssumeNdmfForTests = false;
            _assets?.Dispose();
        }

        [Test]
        public void RecolorByPreset_WithoutMask_ChangesEveryPixel() {
            var px = Run(RedToBlue(out _), out var result);
            Assert.AreEqual(W * H, result.changedPixels);
            Assert.IsTrue(px.All(c => !Same(c, Red)), "全部変わること");
        }

        [Test]
        public void RecolorByPreset_AppliesCommonExclusionMask() {
            var preset = RedToBlue(out _);
            preset.maskWidth = W;
            preset.maskHeight = H;
            preset.commonMaskBase64 = MaskRle.Encode(LeftHalf(W, H), W, H);
            AssertOnlyRightHalfChanged(Run(preset, out _));
        }

        [Test]
        public void RecolorByPreset_AppliesZoneExclusionMask() {
            var preset = RedToBlue(out var zone);
            preset.maskWidth = W;
            preset.maskHeight = H;
            preset.zoneMasks.Add(new ZoneMaskEntry { zoneId = zone.id, maskBase64 = MaskRle.Encode(LeftHalf(W, H), W, H) });
            AssertOnlyRightHalfChanged(Run(preset, out _));
        }

        [Test]
        public void RecolorByPreset_ScalesMaskOfOtherSize() {
            // マスクは編集時の作業解像度で保存されるので、原本と寸法が違ってよい（半分の寸法でも同じ所を外す）。
            var preset = RedToBlue(out _);
            preset.maskWidth = W / 2;
            preset.maskHeight = H / 2;
            preset.commonMaskBase64 = MaskRle.Encode(LeftHalf(W / 2, H / 2), W / 2, H / 2);
            AssertOnlyRightHalfChanged(Run(preset, out _));
        }

        // ─── 範囲の外・NaN の値(点検 A-8: 断らずに丸めて知らせる) ───

        // zones JSON の設定とゾーンの値が範囲の外なら、Core の入口と同じく丸める。出力は丸めた値を渡したときとビット単位で
        // 同じで、丸めた欄を warnings で知らせる。JsonUtility は素の NaN を NaN のまま読むので、NaN は既定値へ戻す。
        [Test]
        public void ZonesJson_OutOfRangeValues_AreClampedLikeTheirClampedValues_AndReported() {
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            const string zone = "\"name\":\"z\",\"sample\":[0.784,0.118,0.118],\"target\":[0.1,0.2,0.8]";
            string outOfRange = "{\"zones\":[{" + zone + ",\"tolerance\":1.7,\"valueBlend\":-0.5,\"partHueBand\":NaN}],"
                + "\"settings\":{\"edgeFeather\":9,\"antiAliasCleanup\":-2,\"holeFillPasses\":40,\"holeFillMinNeighbors\":0,"
                + "\"relaxedSatMin\":NaN,\"decontaminationRadius\":99}}";
            // 丸めた値(NaN は既定値: partHueBand 0・relaxedSatMin は zones JSON の既定と同じなので書かない)。
            string clamped = "{\"zones\":[{" + zone + ",\"tolerance\":1,\"valueBlend\":0,\"partHueBand\":0}],"
                + "\"settings\":{\"edgeFeather\":5,\"antiAliasCleanup\":0,\"holeFillPasses\":10,\"holeFillMinNeighbors\":1,"
                + "\"decontaminationRadius\":12}}";
            Assume.That(RecolorSettings.DefaultRelaxedSatMin, Is.EqualTo(ZonesJsonDefaults.RelaxedSatMin), "テストの前提");

            var a = StaticResult(IrocaAutomation.RecolorWithZones(src, outOfRange, _assets.Folder + "/out_of_range.png"));
            var b = StaticResult(IrocaAutomation.RecolorWithZones(src, clamped, _assets.Folder + "/clamped.png"));
            Assert.IsTrue(a.ok, a.error);
            Assert.IsTrue(b.ok, b.error);
            Assert.Greater(b.changedPixels, 0, "テストの前提: 色が変わる");
            CollectionAssert.AreEqual(File.ReadAllBytes(b.output), File.ReadAllBytes(a.output), "範囲の外の値と丸めた値で出力が違う");

            string settingsWarning = a.warnings.SingleOrDefault(w => w.StartsWith("settings out of range"));
            Assert.IsNotNull(settingsWarning, string.Join("\n", a.warnings));
            foreach (var name in new[] { "edgeFeather", "antiAliasCleanup", "holeFillPasses", "holeFillMinNeighbors",
                         "relaxedSatMin", "decontaminationRadius" }) {
                StringAssert.Contains(name, settingsWarning);
            }
            StringAssert.DoesNotContain("relaxedSatRamp", settingsWarning, "範囲の中の値は知らせない");
            string zoneWarning = a.warnings.SingleOrDefault(w => w.StartsWith("zone 'z': values out of range"));
            Assert.IsNotNull(zoneWarning, string.Join("\n", a.warnings));
            foreach (var name in new[] { "tolerance", "valueBlend", "partHueBand" }) {
                StringAssert.Contains(name, zoneWarning);
            }
            StringAssert.DoesNotContain("saturationGuard", zoneWarning, "範囲の中の値は知らせない");
            Assert.IsFalse(b.warnings.Any(w => w.Contains("clamped")), "範囲の中の値なのに知らせた: " + string.Join("\n", b.warnings));
        }

        // 前の選び方だけが読む欄に、既定と違う値を書くと、新しい選び方のゾーンでは効かないことを知らせる。前の選び方のゾーンと、既定のままの欄では知らせない。
        [Test]
        public void ZonesJson_FieldsOnlyTheClassicMethodReads_AreReportedForMaterialZones() {
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            string[] NoEffect(string method, string fields, string settings) {
                string json = "{\"zones\":[{\"name\":\"z\",\"sample\":[0.784,0.118,0.118],\"target\":[0.1,0.2,0.8],\"selectionMethod\":\"" + method + "\"" + fields + "}],"
                    + "\"settings\":{" + settings + "}}";
                var r = StaticResult(IrocaAutomation.RecolorWithZones(src, json, _assets.Folder + "/classic_only_" + method + ".png", overwrite: true));
                Assert.IsTrue(r.ok, r.error);
                return r.warnings.Where(w => w.Contains("no effect")).ToArray();
            }
            const string fields = ",\"partHueBand\":0.1,\"saturationGuard\":0.5", settings = "\"holeFillPasses\":7";
            Assume.That(ZonesJsonDefaults.PartHueBand != 0.1f && ZonesJsonDefaults.SaturationGuard != 0.5f && ZonesJsonDefaults.HoleFillPasses != 7, "テストの前提: 既定と違う値");

            string[] material = NoEffect(SelectionDefaults.MaterialName, fields, settings);
            Assert.AreEqual(2, material.Length, string.Join("\n", material));
            StringAssert.Contains("partHueBand", material[0]);
            StringAssert.Contains("saturationGuard", material[0]);
            StringAssert.DoesNotContain("matchCutoff", material[0], "既定のままの欄は知らせない");
            StringAssert.Contains("holeFillPasses", material[1]);
            CollectionAssert.IsEmpty(NoEffect(SelectionDefaults.MaterialName, "", ""), "既定の値だけなら知らせない");
            CollectionAssert.IsEmpty(NoEffect(SelectionDefaults.ClassicName, fields, settings), "前の選び方には効くので知らせない");
        }

        // 自動化の知らせと、窓で隠す欄は、同じ一覧(SelectionDefaults)を読む。一覧のどの欄も zones JSON に書け、知らせに名前が出る。
        [Test]
        public void ZonesJson_EveryClassicOnlyField_IsReported() {
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            string Written<T>(string name) where T : new() {
                var field = typeof(T).GetField(name);
                Assert.IsNotNull(field, $"{typeof(T).Name} に欄が無い: {name}");
                object value = field.GetValue(new T());
                string other = value is bool b ? (b ? "false" : "true") : value is int i ? (i + 1).ToString()
                    : ((float)value + 0.25f).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return $"\"{name}\":{other}";
            }
            string zoneFields = string.Join(",", SelectionDefaults.ClassicOnlyZoneFields.Select(Written<IrocaAutomation.ZoneDto>));
            string settings = string.Join(",", SelectionDefaults.ClassicOnlySettingFields.Select(Written<IrocaAutomation.SettingsDto>));
            string json = "{\"zones\":[{\"name\":\"z\",\"sample\":[0.784,0.118,0.118],\"target\":[0.1,0.2,0.8],\"selectionMethod\":\""
                + SelectionDefaults.MaterialName + "\"," + zoneFields + "}],\"settings\":{" + settings + "}}";
            var r = StaticResult(IrocaAutomation.RecolorWithZones(src, json, _assets.Folder + "/classic_only_all.png", overwrite: true));
            Assert.IsTrue(r.ok, r.error);
            string warnings = string.Join("\n", r.warnings.Where(w => w.Contains("no effect")));
            foreach (var name in SelectionDefaults.ClassicOnlyZoneFields.Concat(SelectionDefaults.ClassicOnlySettingFields)) {
                StringAssert.Contains(name, warnings);
            }
        }

        // 手で書いたプリセットの範囲の外の値も、同じく丸めて知らせる(MCP の preset も同じ関数を通る)。
        [Test]
        public void Preset_OutOfRangeValues_AreReported() {
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            var preset = RedToBlue(out var zone);
            zone.tolerance = 3f;
            zone.outputSaturation = float.NaN;
            preset.decontaminationRadius = 64;
            var r = StaticResult(IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(preset), _assets.Folder + "/preset.png"));
            Assert.IsTrue(r.ok, r.error);
            Assert.IsTrue(r.warnings.Any(w => w.StartsWith("settings out of range") && w.Contains("decontaminationRadius")),
                string.Join("\n", r.warnings));
            Assert.IsTrue(r.warnings.Any(w => w.StartsWith("zone 'red'") && w.Contains("tolerance") && w.Contains("outputSaturation")),
                string.Join("\n", r.warnings));
        }

        // ─── 静的 API・CLI の出力先(MCP の iroca_recolor と同じ決まり) ───

        private static IrocaAutomation.RecolorResult StaticResult(string json)
            => JsonUtility.FromJson<IrocaAutomation.RecolorResult>(json);

        [Test]
        public void StaticApi_RefusesToReplaceAnExistingFileUnlessOverwrite() {
            // 3 引数の多重定義は既にあるファイルを置き換えない(以前は何も知らせずに置き換え、その画像を使うアバターの見た目まで変わった)。
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            string output = _assets.Folder + "/out.png";
            var blue = RedToBlue(out _);
            var green = RedToBlue(out var greenZone);
            greenZone.targetColor = new Color(0.1f, 0.8f, 0.2f, 1f);
            var first = StaticResult(IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(blue), output));
            Assert.IsTrue(first.ok, first.error);
            byte[] written = File.ReadAllBytes(first.output);

            var refused = StaticResult(IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(green), output));
            Assert.IsFalse(refused.ok);
            StringAssert.Contains("already exists", refused.error);
            StringAssert.Contains("overwrite", refused.error);
            CollectionAssert.AreEqual(written, File.ReadAllBytes(first.output), "断ったときは書かないこと");

            var replaced = StaticResult(IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(green), output, overwrite: true));
            Assert.IsTrue(replaced.ok, replaced.error);
            CollectionAssert.AreNotEqual(written, File.ReadAllBytes(first.output));

            // 元テクスチャ自身は overwrite があっても書かない。
            var self = StaticResult(IrocaAutomation.RecolorWithZones(src, "{\"zones\":[{\"name\":\"z\"}]}", src, overwrite: true));
            Assert.IsFalse(self.ok);
            StringAssert.Contains("must differ from the source", self.error);
        }

        [TestCase("Packages/iroca_automation_static_out.png")]
        [TestCase("ProjectSettings/iroca_automation_static_out.png")]
        [TestCase("Library/iroca_automation_static_out.png")]
        [TestCase("iroca_automation_static_out.png")]
        public void StaticApi_WritesOnlyUnderAssets(string output) {
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            string abs = TestAssets.Abs(output);
            try {
                var r = StaticResult(IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(RedToBlue(out _)), output));
                Assert.IsFalse(r.ok, r.output);
                StringAssert.Contains("under Assets/", r.error);
                Assert.IsFalse(File.Exists(abs), "Assets の外に書いた");
            } finally {
                if (File.Exists(abs)) {
                    File.Delete(abs);
                }
            }
        }

        [Test]
        public void StaticApi_WritesThePreviewOutsideAssets() {
            // 比較画像は MCP と同じ UserSettings/Iroca/mcp/preview に書く(以前は出力の隣の <名前>_preview.png に書いて取り込み、
            // 出力先ごとに Assets にテクスチャが増えた)。
            Run(RedToBlue(out _), out var result);
            StringAssert.Contains(Path.Combine("UserSettings", "Iroca", "mcp", "preview"), result.preview);
            Assert.IsTrue(File.Exists(result.preview), "比較画像を書くこと");
            Assert.IsFalse(File.Exists(TestAssets.Abs(_assets.Folder + "/out_preview.png")), "Assets に比較画像を書いた");
        }

        // テクスチャごとの作業画像(比較画像・調べた縮小画像)は、今のテクスチャの分だけ残す。テクスチャが消えた・名前が
        // 変わった・前の名前の形(GUID の先頭 8 桁)の画像は消す(以前は誰も消さなかった)。
        [Test]
        public void PerTextureImages_OnlyTheLiveOnesAreKept() {
            string src = _assets.WritePng("live", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            string guid = UnityEditor.AssetDatabase.AssetPathToGUID(src);
            string live = AutomationOutputRules.PerTexturePngPath(AutomationOutputRules.InspectKind, src);
            string dir = Path.GetDirectoryName(live);
            string renamed = Path.Combine(dir, $"before-rename_{guid}.png");
            string shortName = Path.Combine(dir, $"live_{guid.Substring(0, 8)}.png");
            string gone = Path.Combine(dir, $"gone_{System.Guid.NewGuid():N}.png");
            var all = new[] { live, renamed, shortName, gone };
            try {
                StringAssert.EndsWith($"live_{guid}.png", live);
                Directory.CreateDirectory(dir);
                foreach (var f in all) {
                    File.WriteAllBytes(f, new byte[] { 1 });
                }
                Assert.GreaterOrEqual(AutomationOutputRules.SweepPerTexturePngs(), 3);
                Assert.IsTrue(File.Exists(live), "今のテクスチャの画像を消した");
                Assert.IsFalse(File.Exists(renamed), "名前が変わる前の画像が残った");
                Assert.IsFalse(File.Exists(shortName), "前の名前の形の画像が残った");
                Assert.IsFalse(File.Exists(gone), "消えたテクスチャの画像が残った");
            } finally {
                foreach (var f in all) {
                    if (File.Exists(f)) {
                        File.Delete(f);
                    }
                }
            }
        }

        [System.Serializable]
        private class PresetListJson {
            public System.Collections.Generic.List<PresetEntryJson> presets = new System.Collections.Generic.List<PresetEntryJson>();
        }

        [System.Serializable]
        private class PresetEntryJson { public string name = ""; public string path = ""; public string scope = ""; }

        [Test]
        public void ListPresets_UserPresetPath_CanBePassedAsThePreset() {
            // ListPresets が返すユーザー側(%APPDATA%)のプリセットの path は、プロジェクトの外でもそのまま使える(読むだけ)。
            string name = "IrocaAutomationTest_" + System.Guid.NewGuid().ToString("N");
            var preset = RedToBlue(out _);
            preset.name = name;
            Assert.IsTrue(PresetStore.SaveToUser(name, preset));
            string saved = PresetStore.PresetFilePath(PresetStore.UserPresetFolder, name);
            // 名前の前の部分だけが同じ隣のフォルダ(区切りまで見ていないと中に見える)。
            string outsideDir = PresetStore.UserPresetFolder + "_" + name;
            string outside = Path.Combine(outsideDir, name + ".json");
            try {
                var list = JsonUtility.FromJson<PresetListJson>(IrocaAutomation.ListPresets());
                var entry = list.presets.Single(p => p.name == name);
                Assert.AreEqual("user", entry.scope);

                string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
                string json = IrocaAutomation.RecolorByPreset(src, entry.path, _assets.Folder + "/out.png");
                Assert.IsTrue(JsonUtility.FromJson<IrocaAutomation.RecolorResult>(json).ok, json);

                // ユーザーのプリセットのフォルダの外は、これまでどおり読まない。
                Directory.CreateDirectory(outsideDir);
                File.Copy(saved, outside, overwrite: true);
                json = IrocaAutomation.RecolorByPreset(src, outside, _assets.Folder + "/out2.png");
                StringAssert.Contains("preset not found", JsonUtility.FromJson<IrocaAutomation.RecolorResult>(json).error);
            } finally {
                if (File.Exists(saved)) {
                    File.Delete(saved);
                }
                if (Directory.Exists(outsideDir)) {
                    Directory.Delete(outsideDir, recursive: true);
                }
            }
        }

        // ─── 調べる(Inspect) ───

        [Test]
        public void Inspect_Texture_ReturnsEachColorWithPositionInsideIt() {
            // 左半分が赤・右半分が青(64×32)。2 色が半分ずつで、代表点はそれぞれの側の内側。
            var blue = new Color32(30, 40, 200, 255);
            var px = new Color32[64 * 32];
            for (int y = 0; y < 32; y++) {
                for (int x = 0; x < 64; x++) {
                    px[y * 64 + x] = x < 32 ? Red : blue;
                }
            }
            string src = _assets.WritePng("halves", px, 64, 32);

            var r = Inspect(src);
            Assert.AreEqual("texture", r.kind);
            var info = r.textures.Single();
            Assert.AreEqual(src, info.path);
            Assert.AreEqual(2, info.colors.Count, string.Join(",", info.colors.Select(c => c.hex)));
            var red = info.colors.Single(c => c.hex == "#C81E1E");
            var bl = info.colors.Single(c => c.hex == "#1E28C8");
            Assert.AreEqual(0.5f, red.coverage, 1e-4f);
            Assert.Less(red.uv[0], 0.5f);
            Assert.Greater(bl.uv[0], 0.5f);
            Assert.AreEqual(1f, red.regionShare, 1e-4f);
            Assert.IsTrue(File.Exists(info.thumbnail), "印付きの縮小画像を書くこと");
        }

        [Test]
        public void Inspect_SceneObject_ListsMainTexturesUnderIt() {
            string src = _assets.WritePng("body", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            var root = new GameObject("IrocaInspectTestAvatar");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            try {
                var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                body.name = "Body";
                body.transform.SetParent(root.transform);
                body.GetComponent<Renderer>().sharedMaterial = mat;

                var r = Inspect("IrocaInspectTestAvatar");
                Assert.AreEqual("object", r.kind);
                var info = r.textures.Single();
                Assert.AreEqual(src, info.path);
                CollectionAssert.AreEqual(new[] { "IrocaInspectTestAvatar/Body" }, info.renderers);
                CollectionAssert.IsEmpty(info.colors, "オブジェクトでは色を出さない(テクスチャを渡したときだけ)");

                Assert.AreEqual(src, Inspect("IrocaInspectTestAvatar/Body").textures.Single().path);
                Assert.AreEqual(src, Inspect("#" + root.GetInstanceID()).textures.Single().path);

                var scene = Inspect("");
                Assert.AreEqual("scene", scene.kind);
                Assert.AreEqual(1, scene.objects.Single(o => o.path == "IrocaInspectTestAvatar").textureCount);
            } finally {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void Inspect_UnknownTarget_IsError() {
            string json = IrocaAutomation.Inspect("NoSuchObject_IrocaTest");
            var r = JsonUtility.FromJson<IrocaAutomation.InspectResult>(json);
            Assert.IsFalse(r.ok, json);
            StringAssert.StartsWith("not found:", r.error);
        }

        [Test]
        public void SceneObject_SameNamedRootsOrChildren_AreNotGuessed() {
            // 同じ名前のルート・途中の段の子が 2 つ以上あれば、何も知らせずに先頭を選ぶことはせず、#インスタンス ID とパスを並べて断る。
            // Recolor の avatar と Open も同じ探し方を使う。
            var a = new GameObject("IrocaDupRoot");
            var b = new GameObject("IrocaDupRoot");
            var c = new GameObject("IrocaDupParent");
            try {
                foreach (var parent in new[] { a, b, c, c }) {
                    var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    body.name = "Body";
                    body.transform.SetParent(parent.transform);
                }
                foreach (var target in new[] { "IrocaDupRoot", "IrocaDupRoot/Body", "IrocaDupParent/Body" }) {
                    string json = IrocaAutomation.Inspect(target);
                    var r = JsonUtility.FromJson<IrocaAutomation.InspectResult>(json);
                    Assert.IsFalse(r.ok, target + ": " + json);
                    StringAssert.Contains("matches 2 objects", r.error, target);
                    StringAssert.Contains("#", r.error, target);
                }
                StringAssert.Contains("#" + a.GetInstanceID(), IrocaAutomation.Inspect("IrocaDupRoot"));
                StringAssert.Contains("#" + b.GetInstanceID(), IrocaAutomation.Inspect("IrocaDupRoot"));
                Assert.IsFalse(IrocaAutomation.ResolveOpenTarget("IrocaDupRoot", out _, out _, out string openError));
                StringAssert.Contains("matches 2 objects", openError);

                // #インスタンス ID なら選べる。シーンの一覧にも ID を出す。
                Assert.AreEqual("IrocaDupRoot", Inspect("#" + b.GetInstanceID()).target);
                var listed = Inspect("").objects.Where(o => o.path == "IrocaDupRoot").Select(o => o.instanceId).ToList();
                CollectionAssert.AreEquivalent(new[] { a.GetInstanceID(), b.GetInstanceID() }, listed);
            } finally {
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
                Object.DestroyImmediate(c);
            }
        }

        private static IrocaAutomation.InspectResult Inspect(string target) {
            string json = IrocaAutomation.Inspect(target);
            var r = JsonUtility.FromJson<IrocaAutomation.InspectResult>(json);
            Assert.IsTrue(r.ok, json);
            return r;
        }

        // ─── 色替え(Recolor) ───

        private static readonly Color32 Blue = new Color32(30, 40, 200, 255);

        // 左半分が赤・右半分が青(32×16)。
        private string Halves() {
            var px = new Color32[32 * 16];
            for (int y = 0; y < 16; y++) {
                for (int x = 0; x < 32; x++) {
                    px[y * 32 + x] = x < 16 ? Red : Blue;
                }
            }
            return _assets.WritePng("halves", px, 32, 16);
        }

        // 自動調整は別のテストで見る(ここでは新しいゾーンの初期値のまま、結果を決まった形にする)。
        private static string Request(string texture, string apply, string changes, string extra = "",
                                      bool autoTune = false)
            => "{\"texture\":\"" + texture + "\",\"apply\":\"" + apply + "\",\"changes\":" + changes + extra
               + ",\"autoTune\":" + (autoTune ? "true" : "false") + "}";

        private static IrocaAutomation.RecolorTextureResult RecolorOk(string request) {
            string json = RecolorWaitingOnThisThread(request);
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            return r;
        }

        // 依頼を出し、途中経過(pending)なら終わるまで問い合わせ直す。png の仕上げは背景のスレッドで進むので、
        // editor のコマを挟まなくても終わる(自動調整を待つ依頼は RecolorUntilDone で)。
        private static string RecolorWaitingOnThisThread(string request)
            => WaitOnThisThread(IrocaAutomation.Recolor(request));

        private static string WaitOnThisThread(string json, double timeoutSeconds = 60) {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (json.Contains("\"pending\":true")) {
                Assert.Less(watch.Elapsed.TotalSeconds, timeoutSeconds, "書き出しが終わらない: " + json);
                System.Threading.Thread.Sleep(5);
                json = IrocaAutomation.RecolorStatus();
            }
            return json;
        }

        [Test]
        public void Recolor_Preview_SavesNothingAndChangesOnlyTheClickedColor() {
            string src = Halves();
            var r = RecolorOk(Request(src, "preview", "[{\"name\":\"red\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]"));
            Assert.AreEqual(0.5f, r.changedFraction, 1e-4f);
            Assert.AreEqual("#C81E1E", r.zones.Single().from);
            Assert.AreEqual("#1A2B5C", r.zones.Single().to);
            Assert.IsTrue(File.Exists(r.preview), "比較画像を書くこと");
            Assert.IsEmpty(r.recipe);
            Assert.IsEmpty(r.output);
            CollectionAssert.IsEmpty(UnityEditor.AssetDatabase.FindAssets("t:IrocaRecipe", new[] { _assets.Folder }));
        }

        [Test]
        public void Recolor_ThatChangesAlmostNothing_SucceedsWithAWarning() {
            // テクスチャに無い色を from に渡した色替えは、失敗にはせず(登録・書き出しは済む)、塗れていないことを warnings で知らせる。
            string src = _assets.WritePng("red", Enumerable.Repeat(Red, 32 * 16).ToArray(), 32, 16);
            var r = RecolorOk(Request(src, "preview", "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]"));
            Assert.Less(r.changedFraction, 0.0002f);
            Assert.IsTrue(r.warnings.Any(w => w.Contains("changed almost nothing")), string.Join("\n", r.warnings));
        }

        [Test]
        public void Recolor_UnknownFields_MisspelledIsErrorAndOthersAreWarned() {
            // JsonUtility は知らない欄を何も知らせずに捨てる。大文字小文字と '_' だけ違う欄は入れ子の中でも断り、
            // ほかの知らない欄は warnings。
            string src = Halves();
            string json = IrocaAutomation.Recolor(Request(src, "preview", "[{\"from\":\"#C81E1E\",\"To\":\"#1A2B5C\"}]"));
            var failed = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsFalse(failed.ok, json);
            StringAssert.Contains("unknown field 'changes[0].To': did you mean 'to'?", failed.error);
            var r = RecolorOk(Request(src, "preview", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\",\"note\":\"x\"}]", ",\"comment\":\"x\""));
            Assert.IsTrue(r.warnings.Any(w => w.Contains("'comment'")), string.Join("\n", r.warnings));
            Assert.IsTrue(r.warnings.Any(w => w.Contains("'changes[0].note'")), string.Join("\n", r.warnings));
        }

        // プリセットのスポイトの位置は、同じテクスチャで作ったプリセットのときだけ残す(ウィンドウの読み込みと同じ規則)。
        [Test]
        public void Recolor_Preset_KeepsSamplePositionOnlyOnTheSameTexture() {
            string src = Halves();
            float[] RunWith(string guid, string file) {
                var preset = RedToBlue(out var zone);
                zone.sampleUV = new Vector2(0.25f, 0.5f);
                preset.sourceTextureGuid = guid;
                Assert.IsTrue(PresetStore.SaveToPath(Path.Combine(TestAssets.Abs(_assets.Folder), file), preset));
                var r = RecolorOk(Request(src, "preview", "[]", ",\"preset\":\"" + _assets.Folder + "/" + file + "\""));
                return r.zones.Single().at;
            }
            CollectionAssert.AreEqual(new[] { 0.25f, 0.5f }, RunWith(UnityEditor.AssetDatabase.AssetPathToGUID(src), "same.json"));
            CollectionAssert.IsEmpty(RunWith("another-texture", "other.json"), "別のテクスチャへ位置を運んだ");
        }

        [Test]
        public void Recolor_Png_WritesRecoloredNextToSource() {
            string src = Halves();
            var r = RecolorOk(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            Assert.AreEqual(TestAssets.Abs(_assets.Folder + "/halves_recolored.png"), r.output);
            var tex = new Texture2D(2, 2);
            try {
                Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(r.output)));
                var px = tex.GetPixels32();
                Assert.IsFalse(Same(px[0], Red), "赤い側が変わること");
                Assert.IsTrue(Same(px[31], Blue), "青い側は変わらないこと");
            } finally { Object.DestroyImmediate(tex); }
        }

        [Test]
        public void Recolor_ReturnsItsPixelsOffTheHeap_InEveryMode() {
            // 色替えの画素(作業解像度の原本・色替えした写し・元の解像度の画素)はヒープの外に置き、終わったら返す
            // (0.4.0 の計画の A6。管理配列だと 8K で 1GB 近くが Mono のヒープを広げたまま残った)。
            string src = Halves();
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            RecolorOk(Request(src, "preview", "[{\"name\":\"red\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]"));
            Assert.AreEqual(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), "preview");
            RecolorOk(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            Assert.AreEqual(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), "png");
            RecolorFails(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"), "already exists");
            Assert.AreEqual(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), "断った依頼");
            Run(RedToBlue(out _), out _);
            Assert.AreEqual(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels), "静的 API");
        }

        // ウィンドウが無いと、次にプレビューの計算が走るとは限らない。色替えが終わったら作業配列と色の表を OS へ返す
        // (返さないと 8K で約 3GB が、次のスクリプトの読み込みまで残っていた)。
        [TestCase("preview", "[{\"name\":\"red\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]")]
        [TestCase("png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]")]
        public void Recolor_WithoutWindow_ReturnsTheWorkArraysAndColorTable(string apply, string changes) {
            Assume.That(EditingSessionRegistry.Any, Is.False, "ほかのテストの窓が残っている");
            string src = Halves();
            PixelProcessor.ReleaseWorkBuffers();
            RecolorOk(Request(src, apply, changes));
            Assert.IsTrue(WaitForMemoryReturned(), "作業配列 " + IrocaNativeMemory.LiveBytesOf(NativeUsage.Work)
                + " バイト・色の表 " + IrocaNativeMemory.LiveBytesOf(NativeUsage.Palette) + " バイトが残っている");
        }

        [Test]
        public void RecolorByPreset_WithoutWindow_ReturnsTheWorkArraysAndColorTable() {
            Assume.That(EditingSessionRegistry.Any, Is.False, "ほかのテストの窓が残っている");
            PixelProcessor.ReleaseWorkBuffers();
            Run(RedToBlue(out _), out _);
            Assert.IsTrue(WaitForMemoryReturned(), "作業配列 " + IrocaNativeMemory.LiveBytesOf(NativeUsage.Work)
                + " バイト・色の表 " + IrocaNativeMemory.LiveBytesOf(NativeUsage.Palette) + " バイトが残っている");
        }

        // 返すのはスレッドプールで進むので、少し待つ。
        private static bool WaitForMemoryReturned() {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (IrocaNativeMemory.LiveBytesOf(NativeUsage.Work) + IrocaNativeMemory.LiveBytesOf(NativeUsage.Palette) > 0) {
                if (watch.ElapsedMilliseconds > 5000) {
                    return false;
                }
                System.Threading.Thread.Sleep(20);
            }
            return true;
        }

        // 同じ名前で別の色を頼み直したら、前の場所の調整で導いた内部サンプルを残さない(残すと前の場所も塗る)。
        // MCP の PNG も、ウィンドウの書き出しの既定と同じく取り込み設定を元から引き継ぐ(既定の Max Size 2048 では 4K が粗くなる)。
        [Test]
        public void Recolor_Png_InheritsTheImportSettings() {
            string src = Halves();
            var importer = (UnityEditor.TextureImporter)UnityEditor.AssetImporter.GetAtPath(src);
            importer.maxTextureSize = 8192;
            importer.sRGBTexture = false;
            importer.SaveAndReimport();

            var r = RecolorOk(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            var outImporter = (UnityEditor.TextureImporter)UnityEditor.AssetImporter.GetAtPath(_assets.Folder + "/halves_recolored.png");
            Assert.AreEqual(TestAssets.Abs(_assets.Folder + "/halves_recolored.png"), r.output);
            Assert.AreEqual(8192, outImporter.maxTextureSize);
            Assert.IsFalse(outImporter.sRGBTexture);
            Assert.AreNotEqual(UnityEditor.AssetDatabase.AssetPathToGUID(src),
                UnityEditor.AssetDatabase.AssetPathToGUID(_assets.Folder + "/halves_recolored.png"), "GUID は別にする");
        }

        [Test]
        public void Recolor_SameNameWithAnotherColor_DropsTheOldInternalSamples() {
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            var state = IrocaSessionState.CreateDefault();
            state.zones.Clear();
            var zone = EditingSession.NewZone(state.zones, "x");
            zone.sampleColor = new Color(0f, 1f, 0f);
            zone.sampleColorSet = true;
            zone.targetColor = new Color(0.1f, 0.2f, 0.4f);
            zone.targetColorSet = true;
            zone.extraSamples = new System.Collections.Generic.List<Color> { new Color(30 / 255f, 40 / 255f, 200 / 255f) };   // 右半分の青
            state.zones.Add(zone);
            RecipeStore.Create(tex, state, _assets.Folder);

            // 基準を左半分の赤へ替える。青が残っていると全面(1.0)が変わる。
            var r = RecolorOk(Request(src, "preview", "[{\"name\":\"x\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            Assert.AreEqual(0.5f, r.changedFraction, 1e-4f, "前の場所も塗っている");
        }

        [Test]
        public unsafe void ApplyChange_AnotherColor_ResetsEverythingDerivedFromThePreviousIsland() {
            // ウィンドウでサンプル色を取り直したときと同じに、前の島から導いた内部サンプルと 6 項目を既定へ戻す
            // (点検 自-3)。許容範囲などほかの調整値は残す。
            var state = IrocaSessionState.CreateDefault();
            state.zones.Clear();
            var zone = EditingSession.NewZone(state.zones, "x");
            zone.sampleColor = new Color(0f, 1f, 0f);
            zone.sampleColorSet = true;
            zone.extraSamples = new System.Collections.Generic.List<Color> { new Color(0.1f, 0.2f, 0.9f) };
            zone.shadowValueFloor = 0.3f;
            zone.partSatCeiling = 0.6f;
            zone.partHueBand = 0.1f;
            zone.chromaCeiling = 0.5f;
            zone.holeFillMargin = 0.2f;
            zone.matchCutoff = 0.15f;
            zone.tolerance = 0.37f;
            state.zones.Add(zone);

            var work = NativePixels.CopyOf(new[] { Red }, 1, 1);
            string err;
            ColorZone z;
            try {
                err = IrocaAutomation.ApplyChange(state,
                    new IrocaAutomation.ChangeRequest { name = "x", from = "#C81E1E", to = "#1A2B5C" }, work, out z);
            } finally {
                work.Release();
            }
            Assert.IsNull(err);
            Assert.AreSame(zone, z);
            var d = new ColorZone();
            Assert.AreEqual(0, zone.extraSamples.Count, "内部サンプル");
            Assert.AreEqual(d.shadowValueFloor, zone.shadowValueFloor, "shadowValueFloor");
            Assert.AreEqual(d.partSatCeiling, zone.partSatCeiling, "partSatCeiling");
            Assert.AreEqual(d.partHueBand, zone.partHueBand, "partHueBand");
            Assert.AreEqual(d.chromaCeiling, zone.chromaCeiling, "chromaCeiling");
            Assert.AreEqual(d.holeFillMargin, zone.holeFillMargin, "holeFillMargin");
            Assert.AreEqual(d.matchCutoff, zone.matchCutoff, "matchCutoff");
            Assert.AreEqual(0.37f, zone.tolerance, "許容範囲は残す");
        }

        [Test]
        public void Recolor_Png_ShrunkOnImport_WritesTheOriginalResolutionInTheBackground() {
            // png の仕上げは途中経過を返し、元の解像度の色替えと PNG 化は背景で進める(大きいテクスチャで MCP の
            // 時間切れにしない)。取り込みで縮めて編集していても、書き出しは元の解像度で読み直す。
            var px = Enumerable.Repeat(Red, 64 * 64).ToArray();
            string src = _assets.WritePng("big", px, 64, 64);
            var importer = (UnityEditor.TextureImporter)UnityEditor.AssetImporter.GetAtPath(src);
            importer.maxTextureSize = 32;
            importer.SaveAndReimport();

            string json = IrocaAutomation.Recolor(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            StringAssert.Contains("\"pending\":true", json);
            json = WaitOnThisThread(json);
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            Assert.AreEqual(1f, r.changedFraction, 1e-4f, "変化の指標は作業解像度で数える");
            Assert.IsTrue(File.Exists(r.preview), "比較画像を書くこと");
            var tex = new Texture2D(2, 2);
            try {
                Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(r.output)));
                Assert.AreEqual((64, 64), (tex.width, tex.height), "元の解像度で書き出す");
                Assert.IsFalse(tex.GetPixels32().Any(c => Same(c, Red)), "全部変わること");
            } finally { Object.DestroyImmediate(tex); }
        }

        [Test]
        public void Recolor_Png_RefusesToReplaceAnExistingFileUnlessOverwrite() {
            // 既定の出力先は「適用して保存」の既定名と同じ。前に書いた画像は、overwrite が無ければ置き換えない。
            string src = Halves();
            var first = RecolorOk(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            byte[] written = File.ReadAllBytes(first.output);
            string again = "[{\"from\":\"#C81E1E\",\"to\":\"#FFAA00\"}]";
            RecolorFails(Request(src, "png", again), "already exists");
            CollectionAssert.AreEqual(written, File.ReadAllBytes(first.output), "断ったときは書かないこと");

            var replaced = RecolorOk(Request(src, "png", again, ",\"overwrite\":true"));
            Assert.AreEqual(first.output, replaced.output);
            CollectionAssert.AreNotEqual(written, File.ReadAllBytes(first.output));

            // 元テクスチャ自身は overwrite があっても書かない。
            RecolorFails(Request(src, "png", again, ",\"output\":\"" + src + "\",\"overwrite\":true"), "must differ from the source");
        }

        // 画素を読まなくても断れる依頼は、元の画像をデコードする前に断る(8K の原本のデコードは数百 ms と 256MB)。
        // 読めない元画像と、既にある出力先が重なった依頼では、出力先の断りが先に返る。
        [Test]
        public void Recolor_Png_RefusesBeforeDecodingTheSource() {
            string src = Halves();
            RecolorOk(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));   // 出力先を作る
            // 元のファイルを壊す。取り込み直さないので、アセットは読み込まれたまま(Read/Write は無効なので、画素は読めない)。
            File.WriteAllBytes(TestAssets.Abs(src), new byte[] { 1, 2, 3, 4 });
            string again = "[{\"from\":\"#C81E1E\",\"to\":\"#FFAA00\"}]";
            LogAssert.ignoreFailingMessages = true;
            try {
                RecolorFails(Request(src, "png", again), "already exists");
                // テストの前提: 出力先の断りが無ければ、画素を読む所で断られる。
                RecolorFails(Request(src, "png", again, ",\"overwrite\":true"), "could not read the pixels");
            } finally { LogAssert.ignoreFailingMessages = false; }
        }

        [TestCase("Packages/iroca_automation_test_out.png")]
        [TestCase("ProjectSettings/iroca_automation_test_out.png")]
        [TestCase("Library/iroca_automation_test_out.png")]
        [TestCase("iroca_automation_test_out.png")]
        public void Recolor_Png_WritesOnlyUnderAssets(string output) {
            string src = Halves();
            RecolorFails(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", ",\"output\":\"" + output + "\""),
                "under Assets/");
            Assert.IsFalse(File.Exists(TestAssets.Abs(output)));
        }

        // Windows で使えない名前。':' は NTFS の代替データストリームの区切りで、土台の空ファイルが残ったり、既にあるファイル
        // (元のテクスチャを含む)のストリームへ検査をすり抜けて書けたりした。失敗の応答のうえ、何も残らないこと。
        [TestCase("ou:t*?.png", "':'")]
        [TestCase("out_12:30.png", "':'")]
        [TestCase("a.png:b.png", "':'")]
        [TestCase("star*.png", "'*'")]
        [TestCase("what?.png", "'?'")]
        [TestCase("dot..png.", "end with")]
        [TestCase("nul.png", "reserved")]
        [TestCase("COM1.png", "reserved")]
        [TestCase("Lpt9.tmp.png", "reserved")]
        [TestCase("dir./out.png", "end with")]
        [TestCase("aux/out.png", "reserved")]
        [TestCase(".png", "before '.png'")]
        public void Recolor_Png_RefusesNamesWindowsCannotUse_AndLeavesNothing(string name, string reason) {
            string src = Halves();
            string folder = TestAssets.Abs(_assets.Folder);
            string[] before = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();
            string output = _assets.Folder + "/" + name;
            RecolorFails(Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", ",\"output\":\"" + output + "\",\"overwrite\":true"),
                "Windows cannot use");
            string json = RecolorWaitingOnThisThread(
                Request(src, "png", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", ",\"output\":\"" + output + "\""));
            string error = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json).error;
            StringAssert.Contains(reason, error);
            StringAssert.DoesNotContain("under Assets/", error);
            string[] after = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();
            CollectionAssert.AreEqual(before, after, "失敗したのに出力先のフォルダに何かが残った");
        }

        [Test]
        public void StaticApi_RefusesStreamNameOnExistingFile_AndKeepsIt() {
            // 元のテクスチャのストリーム(src.png:x.png)へ、overwrite があっても書かない。
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            byte[] original = File.ReadAllBytes(TestAssets.Abs(src));
            var r = StaticResult(IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(RedToBlue(out _)), src + ":x.png", overwrite: true));
            Assert.IsFalse(r.ok);
            StringAssert.Contains("Windows cannot use", r.error);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(TestAssets.Abs(src)));
        }

        private static void RecolorFails(string request, string error) {
            string json = RecolorWaitingOnThisThread(request);
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsFalse(r.ok, json);
            StringAssert.Contains(error, r.error);
        }

        // VRChat SDK のあるホストでは、何も選ばずに登録すると、アバターの外を登録先にしない。テストのルートを
        // アバターにする(テストは SDK を参照しないので名前で探す。SDK の無いホストでは何もしない)。
        private static void MarkAsAvatar(GameObject root) {
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) {
                var t = a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false);
                if (t != null) { root.AddComponent(t); return; }
            }
        }

        // シーンの一覧のアバターの目印は、登録の判定と同じ見方で付く。まとめ用の空のオブジェクトの下のアバターも一覧に出る。
        [Test]
        public void Inspect_Scene_MarksAvatarsTheWayRegistrationSeesThem() {
            bool hasSdk = System.AppDomain.CurrentDomain.GetAssemblies()
                .Any(a => a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false) != null);
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            var avatar = new GameObject("IrocaAvatarRootTest");
            var group = new GameObject("IrocaAvatarGroupTest");
            try {
                MarkAsAvatar(avatar);
                var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                body.transform.SetParent(avatar.transform);
                body.GetComponent<Renderer>().sharedMaterial = mat;
                var inner = new GameObject("Inner");
                inner.transform.SetParent(group.transform);
                MarkAsAvatar(inner);
                var innerBody = GameObject.CreatePrimitive(PrimitiveType.Quad);
                innerBody.transform.SetParent(inner.transform);
                innerBody.GetComponent<Renderer>().sharedMaterial = mat;

                var scene = Inspect("");
                var a = scene.objects.Single(o => o.path == "IrocaAvatarRootTest");
                var g = scene.objects.Single(o => o.path == "IrocaAvatarGroupTest");
                bool warned = scene.warnings.Any(w => w.Contains("VRChat SDK is not installed"));
                if (!hasSdk) {
                    Assert.IsFalse(a.isAvatar, "SDK が無ければ見分けられない");
                    Assert.IsTrue(warned, "見分けられないことを知らせる");
                    return;
                }
                Assert.IsFalse(warned);
                Assert.IsTrue(a.isAvatar);
                Assert.IsFalse(g.isAvatar, "まとめ用のルートはアバターではない");
                var n = scene.objects.Single(o => o.path == "IrocaAvatarGroupTest/Inner");
                Assert.IsTrue(n.isAvatar, "その下のアバターも一覧に出る");
                Assert.AreEqual(1, n.rendererCount);
                Assert.AreEqual(inner.GetInstanceID(), n.instanceId);
            } finally {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(group);
                Object.DestroyImmediate(mat);
            }
        }

        // アバターの外を明示されても登録しない(シーンのプレビューでは色が変わるのに、アップロードでは変わらない)。
        [Test]
        public void Recolor_Avatar_OutsideAnAvatar_IsRefused() {
            bool hasSdk = System.AppDomain.CurrentDomain.GetAssemblies()
                .Any(a => a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false) != null);
            if (!hasSdk) {
                Assert.Ignore("VRChat SDK の無いホストでは、アバターの内側かを見分けない");
            }
            string src = Halves();
            var root = new GameObject("IrocaOutsideTestGroup");
            try {
                RecolorFails(Request(src, "avatar", "[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]",
                    ",\"avatar\":\"IrocaOutsideTestGroup\""), "not inside an avatar");
                Assert.IsNull(root.GetComponent<IrocaRecolor>());
            } finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void Recolor_Avatar_RegistersRecipeAndReplacesZoneOfSameName() {
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            bool hadRecipeFolder = UnityEditor.AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder);
            bool hadIrocaFolder = UnityEditor.AssetDatabase.IsValidFolder("Assets/Iroca");
            var root = new GameObject("IrocaRecolorTestAvatar");
            MarkAsAvatar(root);
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            string recipePath = null;
            try {
                var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                body.name = "Body";
                body.transform.SetParent(root.transform);
                body.GetComponent<Renderer>().sharedMaterial = mat;

                // 登録先の既定は、そのテクスチャを使うレンダラーの共通の親(1 つならそのレンダラー。UI と同じ)。
                string first = "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]";
                var r = RecolorOk(Request(src, "avatar", first));
                recipePath = r.recipe;
                Assert.AreEqual("IrocaRecolorTestAvatar/Body", r.avatar);
                var component = body.GetComponent<IrocaRecolor>();
                Assert.IsNotNull(component, "コンポーネントを付けること");
                var recipe = component.recipes.Single();
                Assert.AreEqual(tex, recipe.sourceTexture);
                Assert.AreEqual(recipePath, UnityEditor.AssetDatabase.GetAssetPath(recipe));

                // 同じ名前で頼み直す(登録先は明示) → 同じレシピのまま、ゾーンは 1 つで変更先が替わる。
                string again = "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#FFAA00\"}]";
                var r2 = RecolorOk(Request(src, "avatar", again, ",\"avatar\":\"IrocaRecolorTestAvatar/Body\""));
                Assert.AreEqual(recipePath, r2.recipe);
                var state = RecipeStore.Load(recipe);
                Assert.AreEqual(1, state.zones.Count);
                Assert.AreEqual("#FFAA00", "#" + ColorUtility.ToHtmlStringRGB(state.zones[0].targetColor));
                Assert.AreEqual(1, body.GetComponents<IrocaRecolor>().Length);
            } finally {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mat);
                if (!string.IsNullOrEmpty(recipePath)) {
                    UnityEditor.AssetDatabase.DeleteAsset(recipePath);
                }
                if (!hadRecipeFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset(RecipeStore.DefaultFolder);
                }
                if (!hadIrocaFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset("Assets/Iroca");
                }
            }
        }

        [Test]
        public void Recolor_Avatar_UndoRestoresTheRecipeEvenWithoutTheWindow() {
            // ウィンドウを開いていなくても、登録済みのレシピの書き換えは Ctrl+Z(Undo)で戻る。
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            bool hadRecipeFolder = UnityEditor.AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder);
            bool hadIrocaFolder = UnityEditor.AssetDatabase.IsValidFolder("Assets/Iroca");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            var root = new GameObject("IrocaUndoTestAvatar");
            MarkAsAvatar(root);
            string recipePath = null;
            try {
                var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                body.name = "Body";
                body.transform.SetParent(root.transform);
                body.GetComponent<Renderer>().sharedMaterial = mat;
                string target = ",\"avatar\":\"IrocaUndoTestAvatar/Body\"";
                recipePath = RecolorOk(Request(src, "avatar", "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]", target)).recipe;
                var recipe = UnityEditor.AssetDatabase.LoadAssetAtPath<IrocaRecipe>(recipePath);
                string first = recipe.sessionJson;

                RecolorOk(Request(src, "avatar", "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#FFAA00\"}]", target));
                Assert.AreNotEqual(first, recipe.sessionJson);
                UnityEditor.Undo.PerformUndo();
                Assert.AreEqual(first, recipe.sessionJson, "Undo でレシピの中身が 1 回前に戻ること");
            } finally {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mat);
                if (!string.IsNullOrEmpty(recipePath)) {
                    UnityEditor.AssetDatabase.DeleteAsset(recipePath);
                }
                if (!hadRecipeFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset(RecipeStore.DefaultFolder);
                }
                if (!hadIrocaFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset("Assets/Iroca");
                }
            }
        }

        [UnityTest]
        public IEnumerator Recolor_Avatar_RecipeEditedWhileWaiting_IsNotOverwritten() {
            // 自動調整を待つ間にレシピが編集された(ウィンドウの自動保存など)ら、仕上げで上書きせずにやめて、呼び直すよう伝える。
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            bool hadRecipeFolder = UnityEditor.AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder);
            bool hadIrocaFolder = UnityEditor.AssetDatabase.IsValidFolder("Assets/Iroca");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            var root = new GameObject("IrocaWaitTestAvatar");
            MarkAsAvatar(root);
            string recipePath = null;
            try {
                var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                body.name = "Body";
                body.transform.SetParent(root.transform);
                body.GetComponent<Renderer>().sharedMaterial = mat;
                string target = ",\"avatar\":\"IrocaWaitTestAvatar/Body\"";
                recipePath = RecolorOk(Request(src, "avatar", "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]", target)).recipe;
                var recipe = UnityEditor.AssetDatabase.LoadAssetAtPath<IrocaRecipe>(recipePath);

                string json = IrocaAutomation.Recolor(Request(src, "avatar",
                    "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]", target, autoTune: true));
                if (!json.Contains("\"pending\":true")) {
                    Assert.Inconclusive("解析が 1 回目の呼び出しの中で終わった(待ちが無い)");
                }

                // 待っている間の手直し(ゾーンの色を変える)。
                var edited = RecipeStore.Load(recipe);
                edited.zones[0].targetColor = Color.white;
                RecipeStore.Save(recipe, edited);
                string editedJson = recipe.sessionJson;

                double deadline = UnityEditor.EditorApplication.timeSinceStartup + 120;
                while (json.Contains("\"pending\":true")) {
                    Assert.Less(UnityEditor.EditorApplication.timeSinceStartup, deadline, "自動調整が終わらない: " + json);
                    yield return null;
                    json = IrocaAutomation.RecolorStatus();
                }
                var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
                Assert.IsFalse(r.ok, json);
                StringAssert.Contains("Call iroca_recolor again", r.error);
                Assert.AreEqual(editedJson, recipe.sessionJson, "待つ間の手直しを上書きしない");
            } finally {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(mat);
                if (!string.IsNullOrEmpty(recipePath)) {
                    UnityEditor.AssetDatabase.DeleteAsset(recipePath);
                }
                if (!hadRecipeFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset(RecipeStore.DefaultFolder);
                }
                if (!hadIrocaFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset("Assets/Iroca");
                }
            }
        }

        [UnityTest]
        public IEnumerator Recolor_Avatar_TargetDeletedWhileWaiting_LeavesNoRecipe() {
            // 結果を待つ間に登録先が消えたら、レシピのアセットを作らずに断る(作ってから気づくと、どこにも登録されないレシピが残る)。
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            bool hadRecipeFolder = UnityEditor.AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder);
            bool hadIrocaFolder = UnityEditor.AssetDatabase.IsValidFolder("Assets/Iroca");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            var root = new GameObject("IrocaGoneTestAvatar");
            MarkAsAvatar(root);
            try {
                var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                body.name = "Body";
                body.transform.SetParent(root.transform);
                body.GetComponent<Renderer>().sharedMaterial = mat;
                int recipesBefore = hadRecipeFolder
                    ? UnityEditor.AssetDatabase.FindAssets("t:IrocaRecipe", new[] { RecipeStore.DefaultFolder }).Length : 0;

                string json = IrocaAutomation.Recolor(Request(src, "avatar",
                    "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]", ",\"avatar\":\"IrocaGoneTestAvatar/Body\""));
                if (!json.Contains("\"pending\":true")) {
                    Assert.Inconclusive("比較が 1 回目の呼び出しの中で終わった(待ちが無い)");
                }
                Object.DestroyImmediate(root);   // 待っている間に登録先を消す

                double deadline = UnityEditor.EditorApplication.timeSinceStartup + 120;
                while (json.Contains("\"pending\":true")) {
                    Assert.Less(UnityEditor.EditorApplication.timeSinceStartup, deadline, "比較が終わらない: " + json);
                    yield return null;
                    json = IrocaAutomation.RecolorStatus();
                }
                var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
                Assert.IsFalse(r.ok, json);
                StringAssert.Contains("was deleted or its scene was closed", r.error);
                int recipesAfter = UnityEditor.AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder)
                    ? UnityEditor.AssetDatabase.FindAssets("t:IrocaRecipe", new[] { RecipeStore.DefaultFolder }).Length : 0;
                Assert.AreEqual(recipesBefore, recipesAfter, "登録されないレシピのアセットを残さない");
            } finally {
                if (root != null) {
                    Object.DestroyImmediate(root);
                }
                Object.DestroyImmediate(mat);
                if (!hadRecipeFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset(RecipeStore.DefaultFolder);
                }
                if (!hadIrocaFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset("Assets/Iroca");
                }
            }
        }

        [Test]
        public void Recolor_Avatar_DoesNotReuseTheRecipeOfAnotherAvatar() {
            // 同じテクスチャを使うアバターが 2 体あり、片方だけ登録済み。もう片方の登録では、そのレシピを流用して
            // 書き換えない(流用すると先のアバターの色も変わる)。新しいレシピを作り、共有先を知らせる。
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            bool hadRecipeFolder = UnityEditor.AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder);
            bool hadIrocaFolder = UnityEditor.AssetDatabase.IsValidFolder("Assets/Iroca");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex };
            var a = new GameObject("IrocaShareTestA");
            var b = new GameObject("IrocaShareTestB");
            MarkAsAvatar(a);
            MarkAsAvatar(b);
            var recipePaths = new System.Collections.Generic.List<string>();
            try {
                foreach (var root in new[] { a, b }) {
                    var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    body.name = "Body";
                    body.transform.SetParent(root.transform);
                    body.GetComponent<Renderer>().sharedMaterial = mat;
                }
                var ra = RecolorOk(Request(src, "avatar", "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]",
                    ",\"avatar\":\"IrocaShareTestA/Body\""));
                recipePaths.Add(ra.recipe);
                string before = UnityEditor.AssetDatabase.LoadAssetAtPath<IrocaRecipe>(ra.recipe).sessionJson;

                var rb = RecolorOk(Request(src, "avatar", "[{\"name\":\"skirt\",\"at\":[0.25,0.5],\"to\":\"#FFAA00\"}]",
                    ",\"avatar\":\"IrocaShareTestB/Body\""));
                recipePaths.Add(rb.recipe);
                Assert.AreNotEqual(ra.recipe, rb.recipe, "別のレシピを作ること");
                Assert.IsTrue(rb.warnings.Any(w => w.Contains("IrocaShareTestA/Body")), string.Join("\n", rb.warnings));
                Assert.AreEqual(before, UnityEditor.AssetDatabase.LoadAssetAtPath<IrocaRecipe>(ra.recipe).sessionJson,
                    "先のアバターのレシピは変えない");
            } finally {
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
                Object.DestroyImmediate(mat);
                foreach (var p in recipePaths) {
                    if (!string.IsNullOrEmpty(p)) {
                        UnityEditor.AssetDatabase.DeleteAsset(p);
                    }
                }
                if (!hadRecipeFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset(RecipeStore.DefaultFolder);
                }
                if (!hadIrocaFolder) {
                    UnityEditor.AssetDatabase.DeleteAsset("Assets/Iroca");
                }
            }
        }

        [TestCase("preview", "[{\"at\":[0.25,0.5],\"to\":\"darkish blue\"}]", "'to' must be a color")]
        [TestCase("preview", "[{\"at\":[1.5,0.5],\"to\":\"#000000\"}]", "'at' must be [u, v]")]
        // JsonUtility は素の NaN を NaN のまま読む(2022.3・6000.0)。以前は範囲の判定を通り、端の画素の色を読み取った。
        [TestCase("preview", "[{\"at\":[NaN,0.5],\"to\":\"#000000\"}]", "'at' must be [u, v]")]
        [TestCase("preview", "[{\"at\":[0.5,Infinity],\"to\":\"#000000\"}]", "'at' must be [u, v]")]
        [TestCase("preview", "[{\"to\":\"#000000\"}]", "give 'at'")]
        [TestCase("preview", "[]", "no enabled zones")]
        [TestCase("save", "[{\"from\":\"#C81E1E\",\"to\":\"#000000\"}]", "unknown apply")]
        public void Recolor_InvalidRequest_IsError(string apply, string changes, string error) {
            string json = IrocaAutomation.Recolor(Request(Halves(), apply, changes));
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsFalse(r.ok, json);
            StringAssert.Contains(error, r.error);
        }

        [Test]
        public void AvatarApplyBlocked_InPlayModeOrWithoutNdmf() {
            // Play 中の登録は Play を止めると消える。NDMF が使えなければ登録しても色替えされない。どちらも断って代わりを案内する。
            Assert.IsNull(IrocaAutomation.AvatarApplyBlocked(false, NdmfSupportState.Supported));
            StringAssert.Contains("Play mode", IrocaAutomation.AvatarApplyBlocked(true, NdmfSupportState.Supported));
            foreach (var state in new[] { NdmfSupportState.Missing, NdmfSupportState.TooOld, NdmfSupportState.TooNew }) {
                StringAssert.Contains("apply='png'", IrocaAutomation.AvatarApplyBlocked(false, state), state.ToString());
            }
        }

        // ─── PNG の書き出し(作業解像度の画素を使い回すか) ───

        [Test]
        public void IsFullResolution_SameSizePng_ReadsTheSamePixelsAsTheExport() {
            // 取り込みで縮まない PNG: 作業解像度で読んだ画素が、書き出しで読む画素とビット一致する(読み直さなくてよい)。
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            string abs = TestAssets.Abs(src);
            var kind = TestAssets.ReadSourcePixels(abs, tex, out var work, out int w, out int h, workingSize: true);
            TestAssets.ReadSourcePixels(abs, tex, out var full, out int fw, out int fh);
            Assert.IsTrue(IrocaAutomation.IsFullResolution(kind, tex, w, h));
            Assert.AreEqual((fw, fh), (w, h));
            CollectionAssert.AreEqual(full, work);
        }

        [Test]
        public void IsFullResolution_PngOver8192ShrunkOnImport_IsFalse() {
            // 辺が 8192 を超える元ファイルは取り込み後の寸法で編集する(WorkingResolution)。そのときは、書き出しで
            // 元の解像度を読み直す。細長くして、画素数は小さく保つ。
            const int fw = WorkingResolution.MaxSourceSide + 8, fh = 4;
            // Unity 6 の -nographics は 8192 より大きいテクスチャを作れない(GPU のあるホストでは通る)。
            if (SystemInfo.maxTextureSize < fw) {
                Assert.Ignore($"このホストのテクスチャの上限は {SystemInfo.maxTextureSize}");
            }
            string src = _assets.WritePng("wide", Enumerable.Repeat(Red, fw * fh).ToArray(), fw, fh);
            var importer = (UnityEditor.TextureImporter)UnityEditor.AssetImporter.GetAtPath(src);
            importer.maxTextureSize = 4096;
            importer.SaveAndReimport();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            var kind = TestAssets.ReadSourcePixels(TestAssets.Abs(src), tex, out _, out int w, out int h, workingSize: true);
            Assert.AreEqual((tex.width, tex.height), (w, h), "テストの前提(作業解像度が取り込み後の寸法)");
            Assert.Less(w, fw, "テストの前提(取り込みで縮んでいる)");
            Assert.IsFalse(IrocaAutomation.IsFullResolution(kind, tex, w, h));
        }

        [Test]
        public void IsFullResolution_PngUpTo8192ShrunkOnImport_IsTrue() {
            // 辺が 8192 以下なら、取り込みで縮んでいても元の解像度で編集する(465cb3c)。読み直さなくてよい。
            var px = Enumerable.Repeat(Red, 64 * 64).ToArray();
            string src = _assets.WritePng("big", px, 64, 64);
            var importer = (UnityEditor.TextureImporter)UnityEditor.AssetImporter.GetAtPath(src);
            importer.maxTextureSize = 32;
            importer.SaveAndReimport();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            var kind = TestAssets.ReadSourcePixels(TestAssets.Abs(src), tex, out _, out int w, out int h, workingSize: true);
            Assert.AreEqual((32, 32), (tex.width, tex.height), "テストの前提(取り込みで縮んでいる)");
            Assert.AreEqual((64, 64), (w, h), "辺が 8192 以下は元の解像度で編集する");
            Assert.IsTrue(IrocaAutomation.IsFullResolution(kind, tex, w, h));
        }

        [Test]
        public void IsFullResolution_ImportedTexture_ReadsTheSamePixelsAsTheExport() {
            // PNG/JPG として読めない原本(TGA)は、作業解像度でも書き出しでも取り込み済みテクスチャの同じ画素を読む。
            var b = new byte[18 + 8 * 4 * 4];
            b[2] = 2; b[12] = 8; b[14] = 4; b[16] = 32; b[17] = 8;
            for (int i = 0; i < 8 * 4; i++) { b[18 + i * 4] = 30; b[19 + i * 4] = 200; b[20 + i * 4] = 10; b[21 + i * 4] = 255; }
            string src = _assets.WriteBytes("src.tga", b, readable: true);
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            string abs = TestAssets.Abs(src);
            var kind = TestAssets.ReadSourcePixels(abs, tex, out var work, out int w, out int h, workingSize: true);
            TestAssets.ReadSourcePixels(abs, tex, out var full, out _, out _);
            Assert.AreEqual(ExportPipeline.SourceKind.ImportedTexture, kind);
            Assert.IsTrue(IrocaAutomation.IsFullResolution(kind, tex, w, h));
            CollectionAssert.AreEqual(full, work);
        }

        [Test]
        public void PngOutput_HasTheSamePixelsAsTexture2DEncode() {
            // 書き出しのエンコードを Texture2D.EncodeToPNG から ExportPipeline.EncodePng に替えた。読み戻した画素が同じこと。
            var rng = new System.Random(7);
            const int pw = 37, ph = 23;
            var px = new Color32[pw * ph];
            for (int i = 0; i < px.Length; i++) {
                px[i] = new Color32((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
            }
            var viaTexture = new Texture2D(pw, ph, TextureFormat.RGBA32, false);
            var a = new Texture2D(2, 2);
            var c = new Texture2D(2, 2);
            try {
                viaTexture.SetPixels32(px);
                Assert.IsTrue(a.LoadImage(viaTexture.EncodeToPNG()));
                Assert.IsTrue(c.LoadImage(ExportPipeline.EncodePng(px, pw, ph)));
                CollectionAssert.AreEqual(a.GetPixels32(), c.GetPixels32());
                CollectionAssert.AreEqual(px, c.GetPixels32());
            } finally {
                Object.DestroyImmediate(viaTexture);
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(c);
            }
        }

        // ─── 自動調整 ───

        // 自動調整を待つ依頼を、終わるまで問い合わせ直す(MCP のサーバーと同じ。間に editor の 1 コマを挟む)。
        private static IEnumerator RecolorUntilDone(string request, System.Action<string> done, double timeoutSeconds = 120) {
            string json = IrocaAutomation.Recolor(request);
            double deadline = UnityEditor.EditorApplication.timeSinceStartup + timeoutSeconds;
            while (json.Contains("\"pending\":true")) {
                Assert.Less(UnityEditor.EditorApplication.timeSinceStartup, deadline, "自動調整が終わらない: " + json);
                yield return null;
                json = IrocaAutomation.RecolorStatus();
            }
            done(json);
        }

        [UnityTest]
        public IEnumerator Recolor_AutoTune_ZoneGivenByColor_UsesConventionalAnalysis() {
            // 色で指定したゾーン(スポイト位置なし)は、UI と同じく AI を使わない導出で調整する。
            string src = Halves();
            string json = null;
            yield return RecolorUntilDone(
                Request(src, "preview", "[{\"name\":\"red\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", autoTune: true),
                j => json = j);
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            Assert.AreEqual("conventional", r.zones.Single().autoTune, json);
            Assert.AreEqual(0.5f, r.changedFraction, 1e-4f, "赤い側だけ変わること");
        }

        [UnityTest, Timeout(1200000)]
        public IEnumerator Recolor_AutoTune_ClickedZone_UsesAiEvidenceWhenAvailable() {
            // スポイト位置のあるゾーンは AI の提案を証拠にする。AI が無いホストでは、UI と同じく初期値のまま残して知らせる。
            var svc = MaskSuggestBridge.Service;
            bool ai = svc != null && MaskSuggestBridge.ModelFilesPresent && svc.TryEnsureModels();
            string src = Halves();
            string json = null;
            // -nographics では推論エンジンが GPU のカーネルが無いと LogError してから CPU へ切り替える
            // (MaskSuggestInferenceTests と同じ)。切り替え後に通ることを見るので、エラーログでは落とさない。
            LogAssert.ignoreFailingMessages = true;
            try {
                yield return RecolorUntilDone(
                    Request(src, "preview", "[{\"name\":\"red\",\"at\":[0.25,0.5],\"to\":\"#1A2B5C\"}]", autoTune: true),
                    j => json = j, timeoutSeconds: 600);
            } finally { LogAssert.ignoreFailingMessages = false; }
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            string how = r.zones.Single().autoTune;
            if (ai) {
                StringAssert.DoesNotStartWith("skipped", how, json);
            } else {
                StringAssert.StartsWith("skipped", how, json);
                Assert.IsTrue(r.warnings.Any(w => w.Contains("AI")), json);
            }
            Assert.AreEqual(0.5f, r.changedFraction, 1e-4f, "赤い側だけ変わること");
        }

        [UnityTest]
        public IEnumerator Recolor_WhileAnotherIsWaiting_IsRefusedAndTheFirstStillFinishes() {
            // 待っている依頼があるうちの依頼は断る(前の依頼を捨てて結果を取り違えない)。前の依頼はそのまま終わる。
            string src = Halves();
            string first = Request(src, "preview", "[{\"name\":\"red\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", autoTune: true);
            string json = IrocaAutomation.Recolor(first);
            if (!json.Contains("\"pending\":true")) {
                Assert.Inconclusive("解析が 1 回目の呼び出しの中で終わった(待ちが無い)");
            }

            RecolorFails(Request(src, "preview", "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]"), "still running");

            double deadline = UnityEditor.EditorApplication.timeSinceStartup + 120;
            while (json.Contains("\"pending\":true")) {
                Assert.Less(UnityEditor.EditorApplication.timeSinceStartup, deadline, "自動調整が終わらない: " + json);
                yield return null;
                json = IrocaAutomation.RecolorStatus();
            }
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            Assert.AreEqual("red", r.zones.Single().name, "先の依頼の結果を返すこと");

            // 受け取った後は次の依頼を受ける。
            RecolorOk(Request(src, "preview", "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]"));
        }

        [UnityTest]
        public IEnumerator Recolor_AfterAFinishedButUnreceivedCall_IsAcceptedAndTellsAboutIt() {
            // MCP のサーバーが問い合わせをやめた後に前の依頼が終わると、結果は受け取られないまま残る。それで次の依頼を
            // "still running" で断らない(以前は 60 秒断った)。前の依頼の結末は、次の結果の warnings で知らせる。
            string src = Halves();
            string json = IrocaAutomation.Recolor(Request(src, "preview",
                "[{\"name\":\"red\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", autoTune: true));
            if (!json.Contains("\"pending\":true")) {
                Assert.Inconclusive("解析が 1 回目の呼び出しの中で終わった(待ちが無い)");
            }
            // RecolorStatus は呼ばずに、エディタのコマ(update)だけで仕上げまで進める。
            double deadline = UnityEditor.EditorApplication.timeSinceStartup + 30;
            while (RecolorRunning() && UnityEditor.EditorApplication.timeSinceStartup < deadline) {
                yield return null;
            }
            Assert.IsFalse(RecolorRunning(), "終わった依頼が recolorRunning のまま");

            var r = RecolorOk(Request(src, "preview", "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]"));
            Assert.AreEqual("blue", r.zones.Single().name, "新しい依頼の結果を返すこと");
            Assert.IsTrue(r.warnings.Any(w => w.Contains("previous iroca_recolor call") && w.Contains("succeeded")),
                string.Join("\n", r.warnings));
        }

        [UnityTest]
        public IEnumerator RecolorStatus_WithAnotherRequest_IsRefused_AndTheSameRequestGetsItsResult() {
            // 依頼の中身で、どの依頼の問い合わせかを見分ける。スクリプトの読み直しで依頼が消えた後に別の依頼が始まると、
            // 前の依頼の問い合わせ(サーバーは止めない)が新しい依頼の結果を取っていた。
            string src = Halves();
            string first = Request(src, "preview", "[{\"name\":\"red\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]", autoTune: true);
            string json = IrocaAutomation.Recolor(first);
            if (!json.Contains("\"pending\":true")) {
                Assert.Inconclusive("解析が 1 回目の呼び出しの中で終わった(待ちが無い)");
            }
            string other = Request(src, "preview", "[{\"name\":\"blue\",\"from\":\"#1E28C8\",\"to\":\"#FFAA00\"}]", autoTune: true);
            var refused = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(IrocaAutomation.RecolorStatus(other));
            Assert.IsFalse(refused.ok);
            StringAssert.Contains("not in progress", refused.error);

            // 同じ依頼なら、欄の順・空白・知らない欄(MCP の action)が違っても続きを返す。
            string same = "{ \"action\": \"status\", " + first.Substring(1);
            double deadline = UnityEditor.EditorApplication.timeSinceStartup + 120;
            while (json.Contains("\"pending\":true")) {
                Assert.Less(UnityEditor.EditorApplication.timeSinceStartup, deadline, "自動調整が終わらない: " + json);
                yield return null;
                json = IrocaAutomation.RecolorStatus(same);
            }
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(json);
            Assert.IsTrue(r.ok, json);
            Assert.AreEqual("red", r.zones.Single().name);
        }

        [Test]
        public void Recolor_PreviewAndAvatar_CompareInTheBackground() {
            // avatar・preview の比較画像(作業解像度の色替え)も、png と同じく背景で計算する(8K ではメインスレッドが数秒止まった)。
            // 依頼はその場で途中経過を返し、問い合わせ直しで結果を返す。
            string src = Halves();
            string json = IrocaAutomation.Recolor(Request(src, "preview", "[{\"name\":\"red\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]"));
            StringAssert.Contains("\"pending\":true", json);
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(WaitOnThisThread(json));
            Assert.IsTrue(r.ok, json);
            Assert.AreEqual(0.5f, r.changedFraction, 1e-4f);
            Assert.IsTrue(File.Exists(r.preview), "比較画像を書くこと");
        }

        private static bool RecolorRunning()
            => JsonUtility.FromJson<IrocaAutomation.InspectResult>(IrocaAutomation.Inspect(null)).recolorRunning;

        [Test]
        public void RecolorStatus_WithoutJob_IsError() {
            var r = JsonUtility.FromJson<IrocaAutomation.RecolorTextureResult>(IrocaAutomation.RecolorStatus());
            Assert.IsFalse(r.ok);
            StringAssert.Contains("no recolor is in progress", r.error);
        }

        // ─── ウィンドウで開く(Open) ───
        // ウィンドウを実際に開くのは GUI のホストで確かめる(batchmode -nographics ではウィンドウを出さない)。
        // ここでは何を開くかの解決だけ。

        [Test]
        public void OpenTarget_TextureAndRecipeAndObject() {
            string src = Halves();
            var tex = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            Assert.IsTrue(IrocaAutomation.ResolveOpenTarget(src, out var t, out var rec, out string err), err);
            Assert.AreEqual(tex, t);
            Assert.IsNull(rec);

            var state = IrocaSessionState.CreateDefault();
            var recipe = RecipeStore.Create(tex, state, _assets.Folder);
            Assert.IsTrue(IrocaAutomation.ResolveOpenTarget(UnityEditor.AssetDatabase.GetAssetPath(recipe), out t, out rec, out err), err);
            Assert.AreEqual(recipe, rec);
            Assert.AreEqual(tex, t);

            var go = new GameObject("IrocaOpenTestAvatar");
            try {
                Assert.IsFalse(IrocaAutomation.ResolveOpenTarget("IrocaOpenTestAvatar", out _, out _, out err));
                StringAssert.StartsWith("no Iroca recipe", err);
                go.AddComponent<IrocaRecolor>().recipes = new System.Collections.Generic.List<IrocaRecipe> { recipe };
                Assert.IsTrue(IrocaAutomation.ResolveOpenTarget("IrocaOpenTestAvatar", out t, out rec, out err), err);
                Assert.AreEqual(recipe, rec);
            } finally { Object.DestroyImmediate(go); }
        }

        // ─── 道具 ───

        private static IrocaPresetData RedToBlue(out ColorZone zone) {
            zone = new ColorZone {
                name = "red",
                sampleColor = (Color)Red,
                sampleColorSet = true,
                targetColor = new Color(0.1f, 0.2f, 0.8f, 1f),
                targetColorSet = true,
                tolerance = ZonesJsonDefaults.Tolerance,   // ColorZone の既定は 0（何も選ばない）。UI の新規ゾーンと同じ値
            };
            zone.EnsureId();
            var preset = new IrocaPresetData { name = "test" };
            preset.zones.Add(zone);
            return preset;
        }

        // 左半分が true の (w×h) マスク。
        private static bool[] LeftHalf(int w, int h) {
            var m = new bool[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w / 2; x++) {
                    m[y * w + x] = true;
                }
            }
            return m;
        }

        // 原本(一面の赤)をプリセット(インライン JSON)で色替えし、書き出した PNG の画素を返す。
        private Color32[] Run(IrocaPresetData preset, out IrocaAutomation.RecolorResult result) {
            string src = _assets.WritePng("src", Enumerable.Repeat(Red, W * H).ToArray(), W, H);
            string json = IrocaAutomation.RecolorByPreset(src, JsonUtility.ToJson(preset), _assets.Folder + "/out.png");
            result = JsonUtility.FromJson<IrocaAutomation.RecolorResult>(json);
            Assert.IsTrue(result.ok, json);
            CollectionAssert.IsEmpty(result.warnings, json);

            var tex = new Texture2D(2, 2);
            try {
                Assert.IsTrue(tex.LoadImage(File.ReadAllBytes(result.output)));
                Assert.AreEqual(W, tex.width);
                Assert.AreEqual(H, tex.height);
                return tex.GetPixels32();
            } finally { Object.DestroyImmediate(tex); }
        }

        private static void AssertOnlyRightHalfChanged(Color32[] px) {
            for (int y = 0; y < H; y++) {
                for (int x = 0; x < W; x++) {
                    var c = px[y * W + x];
                    if (x < W / 2) {
                        Assert.IsTrue(Same(c, Red), $"除外した ({x},{y}) が変わった: {c}");
                    } else {
                        Assert.IsFalse(Same(c, Red), $"({x},{y}) が変わっていない");
                    }
                }
            }
        }

        private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
    }
}
