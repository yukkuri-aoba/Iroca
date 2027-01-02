// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウで開いたテクスチャを貼るメッシュがシーンにあるとき、布の場所(UV の島の中)は裏で作って後から届く。届く前に書き出しても・
    /// 自動化やビルドが編集内容を読んでも、届いた後のプレビューと同じ絵になることを見る(プレビューと出力を違えない)。
    /// 絵は、白い背景の上の白い布。布の真ん中に、背景とちょうど同じ白で、何も描いていない帯がある(布の場所が分からなければ、塗り残すか、背景ごと塗る)。
    /// </summary>
    public class ClothAreaWindowTests {
        private const int N = 512, X0 = 60, X1 = 260, B0 = 140, B1 = 170, P0 = 320, P1 = 450, Y0 = 60, Y1 = 440;

        private TestAssets _assets;
        private string _path;
        private string _guid;
        private Texture2D _texture;
        private string _prefKey;
        private string _prefBefore;   // null = キーが無かった
        private GameObject _sceneObject;
        private Mesh _mesh;
        private IrocaWindow _win;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _path = _assets.WritePng("cloth_on_white", Scene(), N, N);
            _guid = AssetDatabase.AssetPathToGUID(_path);
            _texture = AssetDatabase.LoadAssetAtPath<Texture2D>(_path);
            var material = new Material(Shader.Find("Standard")) { mainTexture = _texture };
            AssetDatabase.CreateAsset(material, _assets.Folder + "/cloth.mat");
            _mesh = Quads((X0, X1), (P0, P1));
            _sceneObject = new GameObject("IrocaClothAreaWindowTest");
            _sceneObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _sceneObject.AddComponent<MeshRenderer>().sharedMaterial = material;

            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreSame(_texture, _win.SourceTexture, "窓がテスト用のテクスチャを開いていない");
            _win.Session.zones.Clear();
            _win.Session.zones.Add(PressCloth());
        }

        [TearDown]
        public void TearDown() {
            if (_win != null) {
                Undo.ClearUndo(_win);
                Object.DestroyImmediate(_win);
            }
            _win = null;
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, _guid + "*")) {
                    File.Delete(f);
                }
            }
            Object.DestroyImmediate(_sceneObject);
            Object.DestroyImmediate(_mesh);
            _assets.Dispose();
        }

        // 探索は次のエディタの更新で始まるので、開いてすぐ書き出すと、布の場所はまだ無い。
        [Test]
        public void ExportRightAfterOpening_EqualsPreviewAfterwards() {
            Assert.IsNull(_win.Editing.Masks.Cloth, "テストの前提: 布の場所がまだ届いていない");
            var exported = ExportFromWindow("cloth_right_away");
            AssertClothOnly(exported, "開いてすぐの書き出し");
            AssertSamePixels(RunFullStage(), exported, "開いてすぐの書き出し");
        }

        // 自動化(MCP)とビルドが読む編集内容。ビルドと同じ入口で塗って比べる。
        [Test]
        public void StateReadRightAfterOpening_PaintsTheSamePicture() {
            var state = IrocaWindow.EditingStateOf(_texture);
            Assert.IsNotEmpty(state.maskState.clothArea, "布の場所が入っていない");
            var px = Scene();
            Assert.IsTrue(SessionRecolor.Apply(px, N, N, state), "有効なゾーンが無い");
            AssertClothOnly(px, "読んだ編集内容");
            AssertSamePixels(RunFullStage(), px, "読んだ編集内容");
        }

        // 布の場所が効くゾーンがまだ無くても、自動化には渡す(自動化がこれから足すゾーンに効く)。保存には付けない。
        [Test]
        public void StateForAutomation_HasClothAreaBeforeAnyZone() {
            _win.Session.zones.Clear();
            Assert.IsNotEmpty(IrocaWindow.EditingStateOf(_texture).maskState.clothArea);
            Assert.IsEmpty(_win.Editing.ToSaveState().maskState.clothArea);
        }

        // ───────────── 場面 ─────────────

        // 行 0 = 画像の下端。
        private static Color32[] Scene() {
            var px = new Color32[N * N];
            for (int y = 0; y < N; y++) {
                for (int x = 0; x < N; x++) {
                    bool tall = y >= Y0 && y < Y1, cloth = tall && x >= X0 && x < X1 && !(x >= B0 && x < B1);
                    // 布のひだと、縁の陰。
                    float rim = Mathf.Min(Mathf.Min(x - X0, X1 - x), Mathf.Min(y - Y0, Y1 - y)), fold = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (x + 18f * Mathf.Sin(y / 40f)) / 64f);
                    byte level = (byte)(cloth ? 255 - Mathf.RoundToInt(36f * Mathf.Max(0.04f + 0.96f * fold, Mathf.Clamp01((20f - rim) / 14f))) : 255);
                    px[y * N + x] = tall && x >= P0 && x < P1 ? new Color32(34, 44, 82, 255) : new Color32(level, level, level, 255);
                }
            }
            return px;
        }

        // 絵の x の範囲ごとに 1 枚の四角(高さはどれも Y0〜Y1)。
        private static Mesh Quads(params (int x0, int x1)[] ranges) {
            var vertices = new Vector3[ranges.Length * 4];
            var uv = new Vector2[ranges.Length * 4];
            var triangles = new int[ranges.Length * 6];
            for (int k = 0; k < ranges.Length; k++) {
                for (int c = 0; c < 4; c++) {
                    int x = c == 0 || c == 3 ? ranges[k].x0 : ranges[k].x1, y = c < 2 ? Y0 : Y1;
                    vertices[k * 4 + c] = new Vector3(x, y, 0f) / N;
                    uv[k * 4 + c] = new Vector2((float)x / N, (float)y / N);
                }
                int[] order = { 0, 1, 2, 0, 2, 3 };
                for (int t = 0; t < 6; t++) {
                    triangles[k * 6 + t] = k * 4 + order[t];
                }
            }
            return new Mesh { name = "cloth_quads", vertices = vertices, uv = uv, triangles = triangles };
        }

        private static ColorZone PressCloth() {
            Color32 pressed = Scene()[250 * N + 90];
            var zone = new ColorZone {
                name = "cloth",
                selectionMethod = SelectionMethod.Material,
                sampleColor = pressed,
                sampleColorSet = true,
                sampleUV = new Vector2(90.5f / N, 250.5f / N),
                tolerance = MaterialMap.ToleranceStandard,
                targetColor = new Color(0.15f, 0.4f, 0.5f),
                targetColorSet = true,
            };
            zone.EnsureId();
            return zone;
        }

        // 島の中(何も描いていない帯も)は全部塗り、離れた背景は塗らない。
        private static void AssertClothOnly(Color32[] done, string what) {
            var source = Scene();
            int missed = 0, spilled = 0;
            for (int y = 0; y < N; y++) {
                for (int x = 0; x < N; x++) {
                    bool changed = !Same(source[y * N + x], done[y * N + x]);
                    missed += x >= X0 && x < X1 && y >= Y0 && y < Y1 && !changed ? 1 : 0;
                    spilled += (x < X0 - 12 || x > P1 + 12 || y < Y0 - 12 || y > Y1 + 12) && changed ? 1 : 0;
                }
            }
            Assert.AreEqual((0, 0), (missed, spilled), what + ": (布の塗り残し, 塗った背景) の画素");
        }

        // ───────────── 経路と比べ方(WindowOutputParityTests と同じ) ─────────────

        private Color32[] ExportFromWindow(string fileName) {
            var export = _win._exportView;
            export.saveAsNewFile = true;
            export.newFileName = fileName;
            string output = ExportPipeline.SingleOutputPath(_path, true, fileName);
            export.ApplyRecolor();
            var watch = Stopwatch.StartNew();
            while (export.IsExporting) {
                Assert.Less(watch.Elapsed.TotalSeconds, 60, "書き出しが終わらない");
                PreviewJobMainThread.Drain();
                Thread.Sleep(2);
            }
            Assert.IsTrue(File.Exists(output), "書き出していない: " + output);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(output)));
                return texture.GetPixels32();
            } finally { Object.DestroyImmediate(texture); }
        }

        private Color32[] RunFullStage() {
            var preview = _win.Preview;
            preview.GeneratePreviewAsync();
            var watch = Stopwatch.StartNew();
            int idle = 0;
            while (idle < 3) {
                Assert.Less(watch.Elapsed.TotalSeconds, 60, "プレビューが終わらない");
                PreviewJobMainThread.Drain();
                idle = preview.IsGenerating ? 0 : idle + 1;
                Thread.Sleep(2);
            }
            Assert.IsNotNull(preview.FullOutput, "確定段の出力が無い");
            return preview.FullOutput.ToArray();
        }

        private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

        private static void AssertSamePixels(Color32[] expected, Color32[] actual, string what) {
            Assert.AreEqual(expected.Length, actual.Length, what + ": 寸法が違う");
            int diff = 0;
            for (int i = 0; i < expected.Length; i++) {
                diff += Same(expected[i], actual[i]) ? 0 : 1;
            }
            Assert.AreEqual(0, diff, what + ": 布の場所が届いた後のプレビューと違う画素");
        }
    }
}
