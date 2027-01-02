// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 布の場所(テクスチャを貼るメッシュの UV の島の中): 保存の書き方の往復(<see cref="ClothAreaCodec"/>)、島を画素へ写す所
    /// (<see cref="UvIslands"/>)、マスクと一緒に持つ所(<see cref="MaskWorkspace"/>・<see cref="MaskFileStore"/>)。
    /// </summary>
    public class ClothAreaTests {
        private const int W = 141, H = 53;   // 語(64 画素)の境目をまたぎ、幅が 64 の倍数でない寸法

        private static NativeBitMask Make(int w, int h, Func<int, int, bool> on) {
            var m = new bool[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    m[y * w + x] = on(x, y);
                }
            }
            return NativeBitMask.FromBools(m, w, h);
        }

        private static string Bits(NativeBitMask m) {
            var chars = new char[m.Length];
            for (int i = 0; i < chars.Length; i++) {
                chars[i] = m.Get(i) ? '1' : '0';
            }
            return m.Width + "x" + m.Height + ":" + new string(chars);
        }

        private static void RoundTrip(NativeBitMask mask) {
            var back = ClothAreaCodec.Decode(ClothAreaCodec.Encode(mask));
            try {
                Assert.IsNotNull(back);
                Assert.AreEqual(Bits(mask), Bits(back));
            } finally {
                back?.Release();
                mask.Release();
            }
        }

        [Test]
        public void Codec_RoundTrips() {
            var rng = new System.Random(5);
            RoundTrip(Make(W, H, (x, y) => false));
            RoundTrip(Make(W, H, (x, y) => true));
            RoundTrip(Make(W, H, (x, y) => x < 3 || x >= W - 2 || y == 0 || y == H - 1));   // 端に触れる島
            RoundTrip(Make(W, H, (x, y) => x == 70 || y == 20 || x == y));                  // 細い島
            RoundTrip(Make(W, H, (x, y) => rng.NextDouble() < 0.5));
            RoundTrip(Make(W, H, (x, y) => rng.NextDouble() < 0.02));
            RoundTrip(Make(1, 1, (x, y) => true));
            RoundTrip(Make(400, 40, (x, y) => (x + y * 90) % 300 < 100));                  // 63 より大きく動く境
        }

        [Test]
        public void Codec_BrokenText_ReturnsNull() {
            var mask = Make(W, H, (x, y) => (x / 7 + y / 5) % 2 == 0);
            string text = ClothAreaCodec.Encode(mask);
            mask.Release();
            byte[] huge = Convert.FromBase64String(text);
            huge[1] = 0xff;
            huge[2] = 0xff;
            foreach (var broken in new[] { null, "", "abc", "AAAAAAAA", "!!!!", text.Substring(0, text.Length / 2),
                                           Convert.ToBase64String(huge) }) {
                Assert.IsNull(ClothAreaCodec.Decode(broken), broken);
            }
        }

        private static NativeBitMask Cover(int w, int h, Vector2[] uv, int[] triangles, Vector2? scale = null,
                                           Vector2? offset = null) {
            var source = new UvChartSource {
                name = "m",
                uv = uv,
                triangles = triangles,
                scale = scale ?? Vector2.one,
                offset = offset ?? Vector2.zero,
            };
            return UvIslands.Cover(w, h, new List<UvChartSource> { source }, CancellationToken.None);
        }

        private static readonly int[] QuadTriangles = { 0, 1, 2, 0, 2, 3 };

        private static Vector2[] Quad(float u0, float v0, float u1, float v1) =>
            new[] { new Vector2(u0, v0), new Vector2(u1, v0), new Vector2(u1, v1), new Vector2(u0, v1) };

        private static void AssertCover(NativeBitMask got, Func<int, int, bool> expected) {
            var want = Make(64, 64, expected);
            try {
                Assert.IsNotNull(got);
                Assert.AreEqual(Bits(want), Bits(got));
            } finally {
                want.Release();
                got?.Release();
            }
        }

        [Test]
        public void Cover_Quad_And_OutsideUnitSquare() {
            Func<int, int, bool> inside = (x, y) => x >= 8 && x < 32 && y >= 16 && y < 48;
            AssertCover(Cover(64, 64, Quad(0.125f, 0.25f, 0.5f, 0.75f), QuadTriangles), inside);
            // 整数の分だけ外にある島は、中へ折り返して同じになる。
            AssertCover(Cover(64, 64, Quad(2.125f, -0.75f, 2.5f, -0.25f), QuadTriangles), inside);
            // Tiling / Offset。
            AssertCover(Cover(64, 64, Quad(0f, 0f, 0.375f, 0.5f), QuadTriangles, new Vector2(1f, 1f),
                new Vector2(0.125f, 0.25f)), inside);
        }

        [Test]
        public void Cover_StraddlingBorder_WrapsToBothSides() {
            AssertCover(Cover(64, 64, Quad(0.875f, 0f, 1.125f, 0.5f), QuadTriangles),
                (x, y) => (x >= 56 || x < 8) && y < 32);
        }

        [Test]
        public void Cover_Degenerate_ReturnsNull() {
            Assert.IsNull(Cover(64, 64, Quad(0.1f, 0.1f, 0.1f, 0.9f), QuadTriangles));   // 面積 0
            Assert.IsNull(Cover(64, 64, Quad(0f, 0f, 1f, 1f), new[] { 0, 1, 9 }));        // 番号が範囲の外
            Assert.IsNull(Cover(64, 64, Quad(float.NaN, 0f, 1f, 1f), QuadTriangles));
            Assert.IsNull(Cover(64, 64, Quad(0f, 0f, 100f, 100f), QuadTriangles));        // 広がりすぎる三角形
        }

        private static MaskWorkspace WithCloth() {
            var ws = new MaskWorkspace();
            ws.Reset(W, H);
            ws.SetClothArea(Make(W, H, (x, y) => x < 40));
            return ws;
        }

        [Test]
        public void LayerOperations_KeepClothArea() {
            var ws = WithCloth();
            var history = new MaskState();
            ws.EncodeTo(history);
            string cloth = history.clothArea;
            Assert.IsNotEmpty(cloth);

            ws.SetCommon(Make(W, H, (x, y) => y < 3));
            ws.SetLayer(false, "z", Make(W, H, (x, y) => y > 30));
            ws.RetainZones(new HashSet<string>());
            ws.Rescale(W * 2, H * 2);
            ws.DecodeFrom(new MaskState());   // プリセット・履歴の読み込み(布の場所を持たない)
            ws.Clear();
            ws.Reset(W, H);

            var now = new MaskState();
            ws.EncodeTo(now);
            Assert.AreEqual(cloth, now.clothArea);
            ws.DropClothArea();
        }

        [Test]
        public void Add_And_Set() {
            var ws = WithCloth();
            Assert.IsFalse(ws.AddClothArea(Make(W, H, (x, y) => x < 10)));   // 増えない
            Assert.IsTrue(ws.AddClothArea(Make(W, H, (x, y) => x >= 100)));
            Assert.IsTrue(ws.Cloth.Get(0) && ws.Cloth.Get(100) && !ws.Cloth.Get(60));
            Assert.IsTrue(ws.SetClothArea(Make(W, H, (x, y) => x == 60)));
            Assert.IsFalse(ws.Cloth.Get(0));
            Assert.IsTrue(ws.AddClothArea(Make(8, 8, (x, y) => true)));       // 寸法が違えば置き換える
            Assert.AreEqual(8, ws.Cloth.Width);
            ws.DropClothArea();
            Assert.IsNull(ws.Cloth);
        }

        [Test]
        public void SaveAndLoad_KeepsContentAndText() {
            var ws = WithCloth();
            var saved = new MaskState();
            ws.EncodeTo(saved);
            Assert.AreEqual(0, saved.width);                    // 層が無い
            Assert.IsFalse(MaskFileStore.IsEmpty(saved));
            Assert.IsFalse(MaskFileStore.HasLayerData(saved));

            var loaded = new MaskWorkspace();
            loaded.LoadClothAreaFrom(saved);
            Assert.AreEqual(Bits(ws.Cloth), Bits(loaded.Cloth));
            var again = new MaskState();
            loaded.EncodeTo(again);
            Assert.AreEqual(JsonUtility.ToJson(saved), JsonUtility.ToJson(again));
            ws.DropClothArea();
            loaded.DropClothArea();
        }

        [Test]
        public void Snapshot_WithoutLayers_CarriesClothArea() {
            var ws = new MaskWorkspace();
            ws.SetClothArea(Make(W, H, (x, y) => x < 40));
            var saved = new MaskState();
            ws.EncodeTo(saved);
            var fromWorkspace = ws.ToSnapshot();
            var fromSaved = MaskStateCodec.ToSnapshot(saved);
            try {
                foreach (var snap in new[] { fromWorkspace, fromSaved }) {
                    Assert.IsNotNull(snap);
                    Assert.AreEqual(W, snap.width);
                    Assert.AreEqual(H, snap.height);
                    Assert.AreEqual(Bits(ws.Cloth), Bits(snap.clothArea));
                }
            } finally {
                fromWorkspace.Release();
                fromSaved?.Release();
                ws.DropClothArea();
            }
        }

        [Test]
        public void EditingSession_SavesClothAreaOnlyWithZones() {
            var state = IrocaSessionState.CreateDefault();
            var document = IrocaEditingDocument.Create(state, null, null);
            var session = new EditingSession(document);
            try {
                session.Masks.SetClothArea(Make(W, H, (x, y) => x < 40));
                Assert.IsTrue(MaskFileStore.IsEmpty(session.ToSaveState().maskState));
                document.session.zones.Add(new ColorZone());      // 前の選び方のゾーンには効かないので、開いただけのレシピを書き換えない
                Assert.IsTrue(MaskFileStore.IsEmpty(session.ToSaveState().maskState));
                document.session.zones.Add(new ColorZone { selectionMethod = SelectionMethod.Material });
                Assert.IsNotEmpty(session.ToSaveState().maskState.clothArea);
            } finally {
                session.Masks.DropClothArea();
                UnityEngine.Object.DestroyImmediate(document);
            }
        }

        // 布の場所だけのファイルは、0.4.0 までで「読めなかったマスク」にならない形で書く(寸法が 0 のファイルをそうみなして、開くたびに帯を出す)。今の版では、布の場所だけを読む。
        [Test]
        public void File_WithOnlyClothArea_LooksLikeAnEmptyMaskToOlderVersions() {
            var assets = TestAssets.Create();
            string path = assets.WritePng("cloth", TestAssets.Solid(8, 8, new Color32(200, 50, 50, 255)), 8, 8);
            var document = IrocaEditingDocument.Create(IrocaSessionState.CreateDefault(), AssetDatabase.LoadAssetAtPath<Texture2D>(path), null);
            var session = new EditingSession(document);
            var ws = WithCloth();
            try {
                var saved = new MaskState();
                ws.EncodeTo(saved);
                Assert.IsTrue(MaskFileStore.SaveMask(path, saved));
                Assert.AreEqual(0, saved.width, "渡した物を書き換えた");
                var loaded = MaskFileStore.LoadMask(path, out bool unreadable);
                Assert.IsFalse(unreadable);
                Assert.AreEqual(saved.clothArea, loaded.clothArea);
                Assert.IsTrue(loaded.width > 0 && loaded.height > 0 && !MaskFileStore.HasLayerData(loaded));

                Assert.IsFalse(session.RestoreMasksFromFile());
                Assert.IsFalse(session.MaskLoadFailed, "今の版でも「読めなかった」にした");
                Assert.AreEqual(Bits(ws.Cloth), Bits(session.Masks.Cloth));
                Assert.IsFalse(session.Masks.HasLayers);
            } finally {
                MaskFileStore.SaveMask(path, new MaskState());
                session.Masks.DropClothArea();
                ws.DropClothArea();
                UnityEngine.Object.DestroyImmediate(document);
                assets.Dispose();
            }
        }

        [Test]
        public void Preset_KeepsClothArea() {
            var ws = WithCloth();
            var ms = new MaskState();
            ws.EncodeTo(ms);
            ws.DecodeFrom(PresetApplier.MaskStateOf(new IrocaPresetData()));
            var after = new MaskState();
            ws.EncodeTo(after);
            Assert.AreEqual(ms.clothArea, after.clothArea);
            ws.DropClothArea();
        }
    }
}
