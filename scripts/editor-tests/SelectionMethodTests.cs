// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using F = Iroca.EditorTests.OldFormatFixtures;

namespace Iroca.EditorTests {
    /// <summary>
    /// ゾーンの選び方(<see cref="ColorZone.selectionMethod"/>)の契約。欄の無い保存データは旧い選択(Classic)と読み、新しく作る
    /// ゾーンは新しい選択(Material)になり、ゾーンを写す・保存して読み直す・元に戻す・詳細設定を戻す操作は選び方を変えない。
    /// </summary>
    public class SelectionMethodTests {
        private IrocaEditingDocument _host;
        private EditingSession _editing;
        private TestAssets _assets;
        // 画面のあるエディタでは開発者向けの切り替えが効くので、製品の既定を名指しする。
        private MaterialSelectionFlag _productDefault;

        [SetUp]
        public void SetUp() {
            _productDefault = MaterialSelectionFlag.On();
            _host = ScriptableObject.CreateInstance<IrocaEditingDocument>();
            _editing = new EditingSession(_host);
            _assets = TestAssets.Create();
            Undo.ClearUndo(_host);
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearUndo(_host);
            _editing.Masks.Clear();
            _editing.MaskHistory.Clear();
            Object.DestroyImmediate(_host);
            _assets.Dispose();
            _productDefault?.Dispose();
        }

        private List<ColorZone> Zones => _host.session.zones;

        // ───────────── 欄の無いデータは旧い選択 ─────────────

        // 選び方の欄を持たない版(0.4.x まで)が書いた形。
        private const string SessionWithoutTheField =
            "{\"zones\":[{\"name\":\"z\",\"mode\":0,\"tolerance\":0.2,\"matchCutoff\":0.05,\"derivedValueBlend\":-1,\"autoTunedStamp\":\"\"}]}";

        private static void AssertAllClassic(List<ColorZone> zones, string what) {
            Assert.IsNotNull(zones, what + ": 読めない");
            Assert.IsNotEmpty(zones, what + ": ゾーンが無い");
            foreach (var z in zones) {
                Assert.AreEqual(SelectionMethod.Classic, z.selectionMethod, $"{what}: ゾーン {z.name}");
            }
        }

        [Test]
        public void SessionData_WithoutTheField_IsReadAsClassic() {
            foreach (var json in new[] { SessionWithoutTheField, F.V030SessionFile, F.V030RecipeSession }) {
                AssertAllClassic(JsonUtility.FromJson<IrocaSessionState>(json).zones, json.Substring(0, 40));
            }
        }

        [Test]
        public void Recipes_WithoutTheField_AreReadAsClassic() {
            var recipe = RecipeStore.Create(Texture(), IrocaSessionState.CreateDefault(), _assets.Folder);
            foreach (var json in new[] { SessionWithoutTheField, F.V030RecipeSession }) {
                recipe.sessionJson = json;
                recipe.formatVersion = 1;
                AssertAllClassic(RecipeStore.Load(recipe).zones, "レシピ");
                AssertAllClassic(RecipeStore.LoadZones(recipe), "レシピのゾーンだけを読む口");
            }
        }

        [Test]
        public void Presets_WithoutTheField_AreAppliedAsClassic() {
            foreach (var json in new[] { F.V010Preset, F.V030Preset }) {
                var preset = PresetStore.Parse(json);
                Assert.IsNotNull(preset, "プリセットを読めない");
                var state = new IrocaSessionState();
                PresetApplier.ApplyZonesAndSettings(preset, state);
                AssertAllClassic(state.zones, "プリセット");
            }
        }

        // ───────────── 新しく作るゾーンは新しい選択 ─────────────

        [Test]
        public void ZonesMadeInTheWindow_AreMaterial() {
            Assert.AreEqual(SelectionMethod.Material, ZoneEdits.NewZone("z").selectionMethod, "ZoneEdits");
            Assert.AreEqual(SelectionMethod.Material, EditingSession.NewZone(Zones).selectionMethod, "EditingSession.NewZone");
            _editing.AddZone();
            _editing.AddZoneFromSample(Color.red, new Vector2(0.5f, 0.5f));
            Assert.AreEqual(SelectionMethod.Material, _editing.NewZoneFromSample(Color.red, new Vector2(0.5f, 0.5f)).selectionMethod);
            Assert.AreEqual(2, Zones.Count, "テストの前提: ゾーンを 2 つ足した");
            foreach (var z in Zones) {
                Assert.AreEqual(SelectionMethod.Material, z.selectionMethod, z.name);
            }
        }

        private static IrocaSessionState FromZonesJson(string zoneFields, out string error)
            => IrocaAutomation.StateFromZonesJson("{\"zones\":[{\"name\":\"z\"" + zoneFields + "}]}", new List<string>(), out error);

        [Test]
        public void ZonesJson_WithoutTheField_IsMaterial_AndTheFieldWins() {
            Assert.AreEqual(SelectionMethod.Material, FromZonesJson("", out _).zones[0].selectionMethod, "欄を省いた");
            Assert.AreEqual(SelectionMethod.Material, FromZonesJson(",\"selectionMethod\":\"material\"", out _).zones[0].selectionMethod);
            Assert.AreEqual(SelectionMethod.Classic, FromZonesJson(",\"selectionMethod\":\"classic\"", out _).zones[0].selectionMethod);
            Assert.IsNull(FromZonesJson(",\"selectionMethod\":\"Classic2\"", out string error), "知らない名前を通した");
            StringAssert.Contains("unknown selectionMethod", error);
        }

        // 自動化の changes: 新しい名前のゾーンは新しい選択、今あるゾーンを頼み直したら選び方はそのまま。
        [Test]
        public void AutomationChanges_MakeMaterialZones_AndKeepTheMethodOfExistingOnes() {
            var state = IrocaSessionState.CreateDefault();
            state.zones.Clear();
            state.zones.Add(Zone(SelectionMethod.Classic, "old"));
            var work = NativePixels.CopyOf(new[] { new Color32(200, 30, 30, 255) }, 1, 1);
            try {
                foreach (var (name, want) in new[] { ("new", SelectionMethod.Material), ("old", SelectionMethod.Classic) }) {
                    string error = IrocaAutomation.ApplyChange(state,
                        new IrocaAutomation.ChangeRequest { name = name, from = "#C81E1E", to = "#1A2B5C" }, work, out var zone);
                    Assert.IsNull(error);
                    Assert.AreEqual(want, zone.selectionMethod, name);
                }
            } finally {
                work.Release();
            }
        }

        // ───────────── 写しても・保存しても・戻しても変わらない ─────────────

        private static ColorZone Zone(SelectionMethod method, string name = "z") {
            var z = new ColorZone {
                name = name,
                selectionMethod = method,
                sampleColor = Color.red,
                sampleColorSet = true,
                tolerance = 0.3f,
            };
            z.EnsureId();
            return z;
        }

        private Texture2D Texture() {
            string path = _assets.WritePng("selection", TestAssets.Solid(8, 8, new Color32(200, 30, 30, 255)), 8, 8);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // 新しく作るゾーンの既定を逆にして回す(読み直しで選び方を落とすと、既定の値になって落ちる)。
        [TestCase(SelectionMethod.Classic)]
        [TestCase(SelectionMethod.Material)]
        public void CopiesAndRoundTrips_KeepTheMethod(SelectionMethod method) {
            using var opposite = method == SelectionMethod.Classic ? MaterialSelectionFlag.On() : MaterialSelectionFlag.Off();
            var zone = Zone(method);
            Assert.AreEqual(method, zone.Clone().selectionMethod, "複製");

            var state = IrocaSessionState.CreateDefault();
            state.zones.Clear();
            state.zones.Add(zone);
            var session = JsonUtility.FromJson<IrocaSessionState>(JsonUtility.ToJson(state));
            Assert.AreEqual(method, session.zones[0].selectionMethod, "編集中のデータ");

            var recipe = RecipeStore.Create(Texture(), state, _assets.Folder);
            Assert.AreEqual(method, RecipeStore.Load(recipe).zones[0].selectionMethod, "レシピ");
            Assert.AreEqual(method, RecipeStore.LoadZones(recipe)[0].selectionMethod, "レシピのゾーンだけを読む口");

            // 素材の領域で選ぶゾーンのあるレシピだけ、0.4.x が「新しい形式」と断るバージョンにする。
            int format = method == SelectionMethod.Material ? 2 : 1;
            Assert.AreEqual(format, recipe.formatVersion, "作ったレシピの形式のバージョン");
            Assert.IsFalse(RecipeStore.Save(recipe, state), "中身が同じなのに書き直した");
            recipe.formatVersion = 3 - format;
            Assert.IsTrue(RecipeStore.Save(recipe, state), "形式のバージョンの食い違いを直さない");
            Assert.AreEqual(format, recipe.formatVersion, "保存したレシピの形式のバージョン");

            // プリセットは別のテクスチャへ読むときに、絵に依る値を落とす。選び方は残す。
            var preset = new IrocaPresetData { name = "p", zones = new List<ColorZone> { zone.Clone() } };
            var applied = new IrocaSessionState();
            PresetApplier.ApplyZonesAndSettings(PresetStore.Parse(JsonUtility.ToJson(preset)), applied, "another-texture");
            Assert.AreEqual(method, applied.zones[0].selectionMethod, "プリセット");

            zone.ResetTuningToDefault();
            Assert.AreEqual(method, zone.selectionMethod, "詳細設定を既定へ戻す");
        }

        // 操作ごとに Undo グループを分ける(同じグループだと 1 ステップに合流する)。
        private static void Step(System.Action op) {
            Undo.IncrementCurrentGroup();
            op();
            Undo.IncrementCurrentGroup();
        }

        [Test]
        public void Undo_RestoresTheMethodOfTheZone() {
            Zones.Add(Zone(SelectionMethod.Classic));

            Step(() => _editing.RemoveZoneAt(0));
            Assert.AreEqual(0, Zones.Count, "テストの前提: 消した");
            Undo.PerformUndo();
            Assert.AreEqual(SelectionMethod.Classic, Zones[0].selectionMethod, "削除を戻した");

            Step(() => _editing.ResetZoneTuning(Zones[0]));
            Assert.AreEqual(SelectionMethod.Classic, Zones[0].selectionMethod, "詳細設定を戻した");
            Undo.PerformUndo();
            Assert.AreEqual(SelectionMethod.Classic, Zones[0].selectionMethod, "詳細設定のリセットを戻した");

            Step(() => {
                Undo.RegisterCompleteObjectUndo(_host, "selection method");
                Zones[0].selectionMethod = SelectionMethod.Material;
            });
            Undo.PerformUndo();
            Assert.AreEqual(SelectionMethod.Classic, Zones[0].selectionMethod, "選び方の変更を戻せない");
            Undo.PerformRedo();
            Assert.AreEqual(SelectionMethod.Material, Zones[0].selectionMethod, "やり直せない");
        }
    }
}
