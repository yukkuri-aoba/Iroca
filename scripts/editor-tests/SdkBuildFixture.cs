// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// VRChat SDK のビルド・アップロードのシナリオ(<c>Sdk/SdkBuildScenario.cs</c>)が使う合成アバター。
    /// 第三者のアバターを使わないため、メッシュ 1 枚(板)・生成したテクスチャ・マテリアル・いろかのレシピだけをコードで組み立てる。
    /// SDK の型を使わない部分(いろかの内部の型が要る部分)だけをここへ置く。SDK の asmdef は Iroca の内部を見られないため。
    /// テクスチャは左半分が赤(色替え対象・緑へ)、右半分が青(対象外)。
    ///
    /// <see cref="CreateFromPrefab"/> は、手元の実アバターの prefab を置いて、指定したマテリアルのテクスチャを色替えする
    /// (被写体の名前を公開リポに書かないよう、prefab とマテリアルは呼ぶ側が実行時に渡す)。元のアセットは書き換えない。
    /// </summary>
    public sealed class SdkBuildFixture : IDisposable {
        private const int Size = 64;

        /// <summary>比べる 2 点の UV(1 つ目は色替えされる平らな面、2 つ目は変わらない平らな面)。ミップや圧縮のにじみを避けるため面の中ほど。</summary>
        public Vector2[] Samples { get; private set; } = { new Vector2(0.25f, 0.5f), new Vector2(0.75f, 0.5f) };

        public GameObject Avatar { get; private set; }
        public Renderer Renderer { get; private set; }
        public string SourceTexturePath { get; private set; }
        public string MaterialPath { get; private set; }

        /// <summary>色替えしたマテリアルの、レンダラーの中の番号。</summary>
        public int MaterialSlot { get; private set; }

        /// <summary>アバターの根からレンダラーまでの Transform のパス(根そのものなら空)。バンドルの中で同じものを探すのに使う。</summary>
        public string RendererPath { get; private set; } = "";

        private string _prefabPath;
        private byte[] _prefabBytes;

        /// <summary>一時アセットのフォルダ(Dispose で消える)。</summary>
        public string Folder => _assets.Folder;

        /// <summary>SampleUv の位置の、元の色と、色替え後の期待値(レシピから作り直したもの)。</summary>
        public Color32[] Original { get; private set; }
        public Color32[] Expected { get; private set; }

        private TestAssets _assets;
        private string _cacheFile;
        private byte[] _texBytes;
        private byte[] _matBytes;

        /// <param name="shaderName">マテリアルのシェーダー。既定は Standard。Android(Quest)向けは SDK が許すモバイルのシェーダーにする。</param>
        public static SdkBuildFixture Create(string shaderName = "Standard") {
            var f = new SdkBuildFixture();
            try {
                f.Build(shaderName);
            } catch {
                f.Dispose();
                throw;
            }
            return f;
        }

        /// <summary>
        /// 実アバターの prefab を今のシーンに置いて unpack し、<paramref name="materialName"/> のマテリアルのメインテクスチャに、
        /// <paramref name="pickUv"/> の色(スポイトで 1 回クリックしたのと同じく、その位置の色)を緑へ替えるレシピを付ける。
        /// 比べる 2 点は、色替えの前後の画素から、平らで大きく変わる所と、平らで変わらない所を選ぶ。
        /// </summary>
        public static SdkBuildFixture CreateFromPrefab(string prefabPath, string materialName, Vector2 pickUv) {
            var f = new SdkBuildFixture();
            try {
                f.BuildFromPrefab(prefabPath, materialName, pickUv);
            } catch {
                f.Dispose();
                throw;
            }
            return f;
        }

        private void BuildFromPrefab(string prefabPath, string materialName, Vector2 pickUv) {
            _assets = TestAssets.Create();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            if (prefab == null) {
                throw new InvalidOperationException("prefab が無い: " + prefabPath);
            }
            _prefabPath = prefabPath;
            _prefabBytes = File.ReadAllBytes(TestAssets.Abs(prefabPath));
            Avatar = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            PrefabUtility.UnpackPrefabInstance(Avatar, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);

            Material mat = null;
            foreach (var r in Avatar.GetComponentsInChildren<Renderer>(true)) {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) {
                    if (mats[i] != null && mats[i].name == materialName) {
                        Renderer = r;
                        MaterialSlot = i;
                        mat = mats[i];
                        break;
                    }
                }
                if (mat != null) {
                    break;
                }
            }
            if (mat == null) {
                throw new InvalidOperationException("マテリアルを使うレンダラーが無い: " + materialName);
            }
            RendererPath = AnimationUtility.CalculateTransformPath(Renderer.transform, Avatar.transform);
            MaterialPath = AssetDatabase.GetAssetPath(mat);
            var src = mat.mainTexture as Texture2D;
            SourceTexturePath = src != null ? AssetDatabase.GetAssetPath(src) : null;
            if (string.IsNullOrEmpty(SourceTexturePath) || string.IsNullOrEmpty(MaterialPath)) {
                throw new InvalidOperationException("マテリアルかテクスチャがアセットでない: " + materialName);
            }

            // 元の画素(原本のファイル)。色替えの結果と同じ向き(下の行から)で並ぶ。
            var file = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            Color32[] orig;
            int ow, oh;
            try {
                if (!file.LoadImage(File.ReadAllBytes(TestAssets.Abs(SourceTexturePath)))) {
                    throw new InvalidOperationException("原本のファイルを読めない: " + SourceTexturePath);
                }
                orig = file.GetPixels32();
                ow = file.width;
                oh = file.height;
            } finally {
                UnityEngine.Object.DestroyImmediate(file);
            }
            var picked = BlockMean(orig, ow, oh, (int)(pickUv.x * ow), (int)(pickUv.y * oh), 4);

            var zone = new ColorZone {
                sampleColor = picked,
                sampleColorSet = true,
                targetColor = new Color(0.1f, 0.6f, 0.2f),
                tolerance = 0.2f,
            };
            zone.EnsureId();
            var state = new IrocaSessionState();
            state.zones.Add(zone);
            var recipe = RecipeStore.Create(src, state, _assets.Folder);
            _cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
            Renderer.gameObject.AddComponent<IrocaRecolor>().recipes.Add(recipe);

            if (!RecipeTextureBuilder.TryRecolor(recipe, out var recolored, out int w, out int h, out var failure)) {
                throw new InvalidOperationException("期待値を作れない: " + failure);
            }
            if (w != ow || h != oh) {
                throw new InvalidOperationException($"色替えの結果の寸法 {w}x{h} が原本 {ow}x{oh} と違う");
            }
            Samples = PickSamples(orig, recolored, w, h, out var o, out var e);
            Original = o;
            Expected = e;
            AssetDatabase.SaveAssets();
            _texBytes = File.ReadAllBytes(TestAssets.Abs(SourceTexturePath));
            _matBytes = File.ReadAllBytes(TestAssets.Abs(MaterialPath));
        }

        private static Color32 BlockMean(Color32[] px, int w, int h, int cx, int cy, int half) {
            long r = 0, g = 0, b = 0, n = 0;
            for (int y = cy - half; y < cy + half; y++) {
                for (int x = cx - half; x < cx + half; x++) {
                    var p = px[Mathf.Clamp(y, 0, h - 1) * w + Mathf.Clamp(x, 0, w - 1)];
                    r += p.r;
                    g += p.g;
                    b += p.b;
                    n++;
                }
            }
            return new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), 255);
        }

        // 平らな(ブロックの中の色の幅が小さい)ブロックから、色替えで最も大きく動いたものと、まったく動かず幅の最も小さいものを選ぶ。
        // ブロックは辺の 1/128(4K で 32 画素)。ビルドで縮んでも(Quest の 2048 など)読み戻す 8x8 の窓がブロックの中に収まる。
        private static Vector2[] PickSamples(Color32[] orig, Color32[] rec, int w, int h, out Color32[] o, out Color32[] e) {
            int bs = Mathf.Max(8, Mathf.Min(w, h) / 128);
            const int FlatRange = 12;
            int bestChanged = -1, bestSame = int.MaxValue;
            Vector2 changedUv = default, sameUv = default;
            for (int by = bs; by + 2 * bs <= h; by += bs) {
                for (int bx = bs; bx + 2 * bs <= w; bx += bs) {
                    int rangeO = Range(orig, w, bx, by, bs), rangeR = Range(rec, w, bx, by, bs);
                    if (rangeO > FlatRange || rangeR > FlatRange) {
                        continue;
                    }
                    var mo = BlockMean(orig, w, h, bx + bs / 2, by + bs / 2, bs / 2);
                    var mr = BlockMean(rec, w, h, bx + bs / 2, by + bs / 2, bs / 2);
                    int d = Mathf.Max(Mathf.Abs(mo.r - mr.r), Mathf.Max(Mathf.Abs(mo.g - mr.g), Mathf.Abs(mo.b - mr.b)));
                    var uv = new Vector2((bx + bs / 2f) / w, (by + bs / 2f) / h);
                    if (d > bestChanged) {
                        bestChanged = d;
                        changedUv = uv;
                    }
                    if (d == 0 && !BlockChanged(orig, rec, w, bx, by, bs) && rangeO < bestSame) {
                        bestSame = rangeO;
                        sameUv = uv;
                    }
                }
            }
            if (bestChanged < 60 || bestSame == int.MaxValue) {
                throw new InvalidOperationException($"比べる所が見つからない(平らで色替えされた所の最大の動き {bestChanged}・平らで変わらない所 {(bestSame == int.MaxValue ? "なし" : "あり")})");
            }
            var uvs = new[] { changedUv, sameUv };
            o = new Color32[2];
            e = new Color32[2];
            for (int i = 0; i < 2; i++) {
                int cx = (int)(uvs[i].x * w), cy = (int)(uvs[i].y * h);
                o[i] = BlockMean(orig, w, h, cx, cy, 4);
                e[i] = BlockMean(rec, w, h, cx, cy, 4);
            }
            return uvs;
        }

        private static int Range(Color32[] px, int w, int bx, int by, int bs) {
            int r0 = 255, r1 = 0, g0 = 255, g1 = 0, b0 = 255, b1 = 0;
            for (int y = by; y < by + bs; y++) {
                for (int x = bx; x < bx + bs; x++) {
                    var p = px[y * w + x];
                    r0 = Mathf.Min(r0, p.r);
                    r1 = Mathf.Max(r1, p.r);
                    g0 = Mathf.Min(g0, p.g);
                    g1 = Mathf.Max(g1, p.g);
                    b0 = Mathf.Min(b0, p.b);
                    b1 = Mathf.Max(b1, p.b);
                }
            }
            return Mathf.Max(r1 - r0, Mathf.Max(g1 - g0, b1 - b0));
        }

        private static bool BlockChanged(Color32[] a, Color32[] b, int w, int bx, int by, int bs) {
            for (int y = by; y < by + bs; y++) {
                for (int x = bx; x < bx + bs; x++) {
                    var p = a[y * w + x];
                    var q = b[y * w + x];
                    if (p.r != q.r || p.g != q.g || p.b != q.b) {
                        return true;
                    }
                }
            }
            return false;
        }

        private void Build(string shaderName) {
            _assets = TestAssets.Create();
            var px = new Color32[Size * Size];
            for (int y = 0; y < Size; y++) {
                for (int x = 0; x < Size; x++) {
                    px[y * Size + x] = x < Size / 2 ? new Color32(200, 40, 40, 255) : new Color32(40, 40, 200, 255);
                }
            }
            SourceTexturePath = _assets.WritePng("src", px, Size, Size, readable: true);
            // VRChat 向けのアバターと同じく mip streaming をオンにする(オフだと NDMF が差し込みテクスチャを警告する。NdmfProcessAvatarTests と同じ)。
            var importer = (TextureImporter)AssetImporter.GetAtPath(SourceTexturePath);
            importer.streamingMipmaps = true;
            importer.SaveAndReimport();
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(SourceTexturePath);

            var shader = Shader.Find(shaderName);
            if (shader == null) {
                throw new InvalidOperationException("シェーダーが見つからない: " + shaderName);
            }
            var mat = new Material(shader) { mainTexture = src };
            MaterialPath = _assets.Folder + "/m.mat";
            AssetDatabase.CreateAsset(mat, MaterialPath);

            var mesh = new Mesh {
                name = "quad",
                vertices = new[] { new Vector3(-0.5f, 0, 0), new Vector3(0.5f, 0, 0), new Vector3(0.5f, 1, 0), new Vector3(-0.5f, 1, 0) },
                uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) },
                triangles = new[] { 0, 2, 1, 0, 3, 2 },
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, _assets.Folder + "/quad.asset");

            var zone = new ColorZone {
                sampleColor = new Color(200 / 255f, 40 / 255f, 40 / 255f),
                sampleColorSet = true,
                targetColor = new Color(0.1f, 0.6f, 0.2f),
                tolerance = 0.2f,
            };
            zone.EnsureId();
            var state = new IrocaSessionState();
            state.zones.Add(zone);
            var recipe = RecipeStore.Create(src, state, _assets.Folder);
            _cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));

            Avatar = new GameObject("IrocaSdkSmokeAvatar");
            var outfit = new GameObject("outfit");
            outfit.transform.SetParent(Avatar.transform, false);
            outfit.AddComponent<MeshFilter>().sharedMesh = mesh;
            Renderer = outfit.AddComponent<MeshRenderer>();
            Renderer.sharedMaterial = mat;
            outfit.AddComponent<IrocaRecolor>().recipes.Add(recipe);
            RendererPath = "outfit";

            // 期待値: NDMF のテストと同じく、レシピから作り直した画素(GPU を使わずに出せる)。
            if (!RecipeTextureBuilder.TryRecolor(recipe, out var recolored, out int w, out int h, out var failure)) {
                throw new InvalidOperationException("期待値を作れない: " + failure);
            }
            Original = new Color32[Samples.Length];
            Expected = new Color32[Samples.Length];
            for (int i = 0; i < Samples.Length; i++) {
                int x = (int)(Samples[i].x * w), y = (int)(Samples[i].y * h);
                Original[i] = px[y * Size + x];
                Expected[i] = recolored[y * w + x];
            }

            AssetDatabase.SaveAssets();
            _texBytes = File.ReadAllBytes(TestAssets.Abs(SourceTexturePath));
            _matBytes = File.ReadAllBytes(TestAssets.Abs(MaterialPath));
        }

        /// <summary>ビルドの前後で元のアセット(テクスチャ・マテリアルのファイル)と、シーン上のアバターが変わっていないかを確かめ、変わったものの説明を返す。</summary>
        public List<string> FindChanges() {
            var changes = new List<string>();
            AssetDatabase.SaveAssets();
            if (!BytesEqual(_texBytes, File.ReadAllBytes(TestAssets.Abs(SourceTexturePath)))) {
                changes.Add("元のテクスチャのファイルが変わった");
            }
            if (!BytesEqual(_matBytes, File.ReadAllBytes(TestAssets.Abs(MaterialPath)))) {
                changes.Add("元のマテリアルのファイルが変わった");
            }
            if (_prefabPath != null && !BytesEqual(_prefabBytes, File.ReadAllBytes(TestAssets.Abs(_prefabPath)))) {
                changes.Add("元の prefab のファイルが変わった");
            }
            if (Avatar == null) {
                changes.Add("シーンのアバターが無くなった");
                return changes;
            }
            if (Avatar.GetComponentsInChildren<IrocaRecolor>(true).Length != 1) {
                changes.Add("シーンのアバターのいろかのコンポーネントが消えた(ビルドは複製でやるはず)");
            }
            var mats = Renderer != null ? Renderer.sharedMaterials : null;
            var mat = mats != null && MaterialSlot < mats.Length ? mats[MaterialSlot] : null;
            if (mat == null || AssetDatabase.GetAssetPath(mat) != MaterialPath) {
                changes.Add("シーンのアバターのマテリアルが元のアセットでなくなった");
            } else if (AssetDatabase.GetAssetPath(mat.mainTexture) != SourceTexturePath) {
                changes.Add("シーンのアバターのマテリアルのテクスチャが元のアセットでなくなった");
            }
            return changes;
        }

        private static bool BytesEqual(byte[] a, byte[] b) {
            if (a.Length != b.Length) {
                return false;
            }
            for (int i = 0; i < a.Length; i++) {
                if (a[i] != b[i]) {
                    return false;
                }
            }
            return true;
        }

        public void Dispose() {
            RecipeTextureBuilder.WaitForCacheWrites();
            if (_cacheFile != null && File.Exists(_cacheFile)) {
                File.Delete(_cacheFile);
            }
            if (Avatar != null) {
                UnityEngine.Object.DestroyImmediate(Avatar);
                Avatar = null;
            }
            _assets?.Dispose();
            _assets = null;
        }
    }
}
