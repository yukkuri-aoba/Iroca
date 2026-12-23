// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 書き出しの手順（<see cref="ExportPipeline"/>・<see cref="ExportService"/>）。ユーザーのファイルを書き換える唯一の経路なので、
    /// 「原本を import 設定に左右されず読む」「読めない形式は取り込み済みで代替する」「書いた画素が
    /// そのまま戻る」「import 設定を引き継ぐ」「上書きで GUID（マテリアルからの参照）を保つ」を実機で見る。
    /// </summary>
    public class ExportPipelineTests {
        // 上書きできるのは Assets の下だけ。パッケージの中は取り込まれず、更新で消える。
        [Test]
        public void OverwritingInPlace_OnlyUnderAssets() {
            Assert.IsTrue(ExportPipeline.CanOverwriteInPlace("Assets/a/b.png"));
            Assert.IsFalse(ExportPipeline.CanOverwriteInPlace("Packages/com.example/b.png"));
        }

        private TestAssets _assets;

        [SetUp] public void SetUp() => _assets = TestAssets.Create();
        [TearDown] public void TearDown() => _assets.Dispose();

        // 書き出しが通る書き込み(ExportService.WriteAndImport。PNG はヒープの外)へ、管理配列の PNG を渡す。
        private static string WriteAndImport(string outputPath, byte[] png, string srcPath, bool inheritImportSettings) {
            using (var native = new Unity.Collections.NativeArray<byte>(png, Unity.Collections.Allocator.Persistent)) {
                return ExportService.WriteAndImport(outputPath, native, srcPath, inheritImportSettings);
            }
        }

        private static Color32[] Pattern(int w, int h) {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    px[y * w + x] = new Color32((byte)(x * 13), (byte)(y * 7), (byte)((x + y) * 3), (byte)(x == 0 ? 0 : 255 - y));
                }
            }
            return px;
        }

        // ─── 出力先 ───

        [Test]
        public void SingleOutputPath_OverwriteKeepsFolderAndSwapsExtension() {
            Assert.AreEqual("Assets/Tex/a.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", false, null)));
            // 元が PNG 以外なら隣に .png を作る（元ファイルは上書きしない）。
            Assert.AreEqual("Assets/Tex/a.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.jpg", false, null)));
        }

        // 拡張子が大文字の .PNG を上書きしても、ディスク上の名前を変えない(Windows は置き換えるときに、渡した名前の大小で
        // 付け直す。大小を区別するファイルシステムでは隣に別のファイルができる)。
        [Test]
        public void Overwrite_UpperCasePng_KeepsTheFileName() {
            Assert.AreEqual("Assets/Tex/Body.PNG", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/Body.PNG", false, null)));

            string src = _assets.WriteBytes("Body.PNG", ExportPipeline.EncodePng(Pattern(8, 8), 8, 8));
            string guid = AssetDatabase.AssetPathToGUID(src);
            string output = ExportPipeline.SingleOutputPath(src, false, null);
            Assert.AreEqual(src, Norm(output));
            WriteAndImport(TestAssets.Abs(output), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, true);
            var names = new System.Collections.Generic.List<string>();
            foreach (var f in Directory.GetFiles(TestAssets.Abs(_assets.Folder))) {
                if (!f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) {
                    names.Add(Path.GetFileName(f));
                }
            }
            CollectionAssert.AreEqual(new[] { "Body.PNG" }, names);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(src));
        }

        // 元が PNG 以外で隣に同じ名前の PNG があると、それを置き換える。「新規作成」と案内して何も知らせずに失わせない。
        [Test]
        public void InPlaceSaveConfirm_NonPngWithExistingPng_AsksToReplaceIt() {
            var png = ExportView.InPlaceSaveConfirm("Assets/Tex/a.png", "Assets/Tex/a.png", outputExists: true);
            Assert.AreEqual(Localization.OverwriteConfirm, png.message);
            Assert.AreEqual(Localization.Overwrite, png.ok);

            var psdAlone = ExportView.InPlaceSaveConfirm("Assets/Tex/a.psd", "Assets/Tex/a.png", outputExists: false);
            Assert.AreEqual(Localization.OverwriteNonPngConfirm("a.png"), psdAlone.message);
            Assert.AreEqual(Localization.OK, psdAlone.ok);

            var psdWithPng = ExportView.InPlaceSaveConfirm("Assets/Tex/a.psd", "Assets/Tex/a.png", outputExists: true);
            Assert.AreEqual(Localization.FileExistsConfirm("Assets/Tex/a.png"), psdWithPng.message);
            Assert.AreEqual(Localization.Overwrite, psdWithPng.ok);
        }

        // レシピのある(非破壊で登録したことがある)テクスチャの元の PNG は上書きしない(ビルドで色替えが二重にかかる)。
        // PNG 以外は隣に別の .png を作るので断らない。
        [Test]
        public void InPlaceOverwrite_IsRefusedForPngWithRecipe() {
            Assert.IsTrue(ExportView.InPlaceOverwriteRefused("Assets/Tex/a.png", hasRecipe: true));
            Assert.IsTrue(ExportView.InPlaceOverwriteRefused("Assets/Tex/a.PNG", hasRecipe: true));
            Assert.IsFalse(ExportView.InPlaceOverwriteRefused("Assets/Tex/a.png", hasRecipe: false));
            Assert.IsFalse(ExportView.InPlaceOverwriteRefused("Assets/Tex/a.psd", hasRecipe: true));
        }

        // 「保存される名前」は、入れた名前と違うときだけ出す。拡張子まで入れた名前がそのまま保存されるときは出さない。
        [Test]
        public void SavedNameHint_OnlyWhenTheSavedNameDiffersFromTheTypedOne() {
            Assert.IsNull(ExportView.SavedNameHintFor("foo"));
            Assert.IsNull(ExportView.SavedNameHintFor("foo.png"));
            Assert.IsNull(ExportView.SavedNameHintFor("foo.png "));
            Assert.IsNull(ExportView.SavedNameHintFor("foo "));
            Assert.AreEqual("foo.png", ExportView.SavedNameHintFor("foo.PNG"));
            Assert.AreEqual("foo.png", ExportView.SavedNameHintFor("foo.psd"));
            Assert.AreEqual("recolored.png", ExportView.SavedNameHintFor(""));
        }

        [Test]
        public void SingleOutputPath_NewFileNameIsSanitized() {
            Assert.AreEqual("Assets/Tex/_CON.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "CON")));
            Assert.AreEqual("Assets/Tex/.._evil.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "../evil")));
            Assert.AreEqual("Assets/Tex/recolored.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "  ")));
        }

        // 名前の欄に拡張子まで入れても .png を二重にしない(大文字の .PNG も .png にそろえる)。
        [Test]
        public void SingleOutputPath_NewFileNameWithImageExtension_IsNotDoubled() {
            Assert.AreEqual("Assets/Tex/foo.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "foo.png")));
            Assert.AreEqual("Assets/Tex/foo.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "foo.PNG")));
            Assert.AreEqual("Assets/Tex/foo.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "foo.jpg")));
            Assert.AreEqual("Assets/Tex/_CON.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "CON.png")));
            Assert.AreEqual("Assets/Tex/recolored.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, ".png")));
            // 画像でない拡張子は名前の一部として残す。
            Assert.AreEqual("Assets/Tex/foo.v2.png", Norm(ExportPipeline.SingleOutputPath("Assets/Tex/a.png", true, "foo.v2")));
        }

        // 「新規ファイルとして保存」の名前が元と同じなら、ウィンドウは書かずに止める。同じかは大小を区別しない。
        [Test]
        public void SingleOutputPath_NewFileWithTheSourceName_IsTheSourceFile() {
            foreach (var name in new[] { "Body", "body", "Body.png", "BODY.PNG" }) {
                Assert.IsTrue(ExportPipeline.IsSameFile(
                    ExportPipeline.SingleOutputPath("Assets/Tex/Body.png", true, name), "Assets/Tex/Body.png"), name);
            }
            Assert.IsFalse(ExportPipeline.IsSameFile(
                ExportPipeline.SingleOutputPath("Assets/Tex/Body.psd", true, "Body"), "Assets/Tex/Body.psd"));
            Assert.IsFalse(ExportPipeline.IsSameFile(
                ExportPipeline.SingleOutputPath("Assets/Tex/Body.png", true, "Body_recolored"), "Assets/Tex/Body.png"));
        }

        [Test]
        public void BatchOutputPath_AddsSuffix()
            => Assert.AreEqual("Assets/Tex/a_recolored.png", Norm(ExportPipeline.BatchOutputPath("Assets/Tex/a.tga")));

        // ─── 一括書き出しの計画(出力先の重なり) ───

        private static ExportPipeline.BatchPlan<string> Plan(params string[] sources)
            => ExportPipeline.PlanBatch(sources, s => s);

        // 元の拡張子を捨てるので、Body.psd と Body.png はどちらも Body_recolored.png に書く(2 つ目が何も知らせずに上書きしていた)。
        [Test]
        public void PlanBatch_SameNameWithDifferentExtensions_SharesTheOutput() {
            var plan = Plan("Assets/Tex/Body.psd", "Assets/Tex/Hair.png", "Assets/Tex/Body.png");
            Assert.IsTrue(plan.HasConflicts);
            Assert.AreEqual(1, plan.SharedOutputs.Count);
            Assert.AreEqual("Assets/Tex/Body_recolored.png", Norm(plan.SharedOutputs[0].output));
            CollectionAssert.AreEqual(new[] { "Assets/Tex/Body.psd", "Assets/Tex/Body.png" }, plan.SharedOutputs[0].sources);
            CollectionAssert.IsEmpty(plan.OverwritesASource);
            StringAssert.Contains("Body_recolored.png", ExportPipeline.DescribeConflicts(plan));
        }

        // X.png と X_recolored.png を並べると、X.png の書き出しが X_recolored.png を書き換え、続く項目がそれを読んで二重に色替えする。
        // 大小だけ違うパスも同じファイル。
        [Test]
        public void PlanBatch_OutputThatIsAnotherSource_IsAConflict() {
            var plan = Plan("Assets/Tex/X.png", "Assets/Tex/x_RECOLORED.png");
            Assert.IsTrue(plan.HasConflicts);
            Assert.AreEqual(1, plan.OverwritesASource.Count);
            Assert.AreEqual("Assets/Tex/X.png", plan.OverwritesASource[0].source);
            Assert.AreEqual("Assets/Tex/X_recolored.png", Norm(plan.OverwritesASource[0].output));
            CollectionAssert.IsEmpty(plan.SharedOutputs);
        }

        // 同じテクスチャを 2 回入れても 1 回だけ書く(重なりとは言わない)。空の欄は飛ばす。
        [Test]
        public void PlanBatch_DuplicatesAreDroppedWithoutConflict() {
            var plan = Plan("Assets/Tex/A.png", null, "Assets/Tex/B.tga", "Assets/Tex/A.png", "");
            Assert.IsFalse(plan.HasConflicts);
            CollectionAssert.AreEqual(new[] { "Assets/Tex/A.png", "Assets/Tex/B.tga" }, plan.Items);
        }

        [Test]
        public void OutputPath_PackageSourceGoesUnderAssets() {
            // パッケージのフォルダは VCC / ALCOM の更新で丸ごと入れ替わり、中に書いた画像が消える。
            Assert.AreEqual("Assets/Iroca/Exports/Packages/com.example/Tex/a_recolored.png",
                Norm(ExportPipeline.BatchOutputPath("Packages/com.example/Tex/a.png")));
            Assert.AreEqual("Assets/Iroca/Exports/Packages/com.example/Tex/b.png",
                Norm(ExportPipeline.SingleOutputPath("Packages/com.example/Tex/a.png", true, "b")));
            // 上書き（新しいファイルにしない）は利用者が元そのものを選んだので、元の場所のまま。
            Assert.AreEqual("Packages/com.example/Tex/a.png",
                Norm(ExportPipeline.SingleOutputPath("Packages/com.example/Tex/a.png", false, null)));
        }

        [Test]
        public void WriteAndImport_CreatesTheOutputFolder() {
            string src = _assets.WritePng("src", Pattern(8, 8), 8, 8);
            string outAsset = _assets.Folder + "/Exports/Packages/com.example/out.png";
            string rel = WriteAndImport(TestAssets.Abs(outAsset), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, true);
            Assert.AreEqual(outAsset, rel);
            Assert.IsNotNull(AssetDatabase.LoadAssetAtPath<Texture2D>(outAsset), "新しいフォルダの中の画像が取り込まれていない");
        }

        private static string Norm(string p) => p.Replace('\\', '/');

        // ─── 原本の読み込み ───

        [Test]
        public void ReadSource_PngIsDecodedFromFileIgnoringImportSettings() {
            // import 側を縮小（maxTextureSize=32）しても、書き出しは原本の 64x64 を使うこと。
            var px = Pattern(64, 64);
            string path = _assets.WritePng("src", px, 64, 64);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.maxTextureSize = 32;
            imp.SaveAndReimport();
            var imported = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Assert.AreEqual(32, imported.width, "前提: 取り込み側は縮小されている");

            var kind = TestAssets.ReadSourcePixels(path, imported, out var got, out int w, out int h);
            Assert.AreEqual(ExportPipeline.SourceKind.File, kind);
            Assert.AreEqual((64, 64), (w, h));
            CollectionAssert.AreEqual(px, got);
        }

        [Test]
        public void ReadSource_TgaFallsBackToImportedTextureWhenReadable() {
            string path = _assets.WriteBytes("src.tga", Tga(8, 4, new Color32(10, 200, 30, 255)), readable: true);
            var imported = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var kind = TestAssets.ReadSourcePixels(path, imported, out var got, out int w, out int h);
            Assert.AreEqual(ExportPipeline.SourceKind.ImportedTexture, kind, "TGA は LoadImage で読めないので取り込み済みを使う");
            Assert.AreEqual((8, 4), (w, h));
            Assert.AreEqual(new Color32(10, 200, 30, 255), got[0]);
        }

        [Test]
        public void ReadSource_TgaWithoutReadWriteIsUnavailable() {
            string path = _assets.WriteBytes("src.tga", Tga(8, 4, new Color32(10, 200, 30, 255)), readable: false);
            var imported = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Assert.AreEqual(ExportPipeline.SourceKind.Unavailable,
                TestAssets.ReadSourcePixels(path, imported, out _, out _, out _));
        }

        // 書き出し(「適用して保存」)はヒープの外へ、元の解像度で読む(ExportPipeline.ReadSource)。上の管理配列の読み方と同じ画素・
        // 同じ区別。
        [Test]
        public void ReadSource_EqualsTheManagedRead() {
            var px = Pattern(64, 64);
            string png = _assets.WritePng("src", px, 64, 64);
            var imp = (TextureImporter)AssetImporter.GetAtPath(png);
            imp.maxTextureSize = 32;
            imp.SaveAndReimport();
            string tga = _assets.WriteBytes("src.tga", Tga(8, 4, new Color32(10, 200, 30, 255)), readable: true);
            string locked = _assets.WriteBytes("locked.tga", Tga(8, 4, new Color32(10, 200, 30, 255)), readable: false);

            foreach (var path in new[] { png, tga }) {
                var imported = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                var expectedKind = TestAssets.ReadSourcePixels(path, imported, out var expected, out int w, out int h);
                var kind = ExportPipeline.ReadSource(path, imported, workingSize: false, out NativePixels got, out _);
                try {
                    Assert.AreEqual(expectedKind, kind, path);
                    Assert.AreEqual((w, h), (got.Width, got.Height), path);
                    // 圧縮された取り込み済みテクスチャを GPU で展開すると、DXT は丸めで最大 1 段違う(PngFileDecoderTests)。
                    int allowed = kind == ExportPipeline.SourceKind.ImportedTexture
                        && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null ? 1 : 0;
                    var actual = got.ToArray();
                    for (int i = 0; i < actual.Length; i++) {
                        Assert.LessOrEqual(Math.Abs(expected[i].r - actual[i].r), allowed, path);
                        Assert.LessOrEqual(Math.Abs(expected[i].g - actual[i].g), allowed, path);
                        Assert.LessOrEqual(Math.Abs(expected[i].b - actual[i].b), allowed, path);
                        Assert.LessOrEqual(Math.Abs(expected[i].a - actual[i].a), allowed, path);
                    }
                } finally { got.Release(); }
            }
            Assert.AreEqual(ExportPipeline.SourceKind.Unavailable, ExportPipeline.ReadSource(locked,
                AssetDatabase.LoadAssetAtPath<Texture2D>(locked), workingSize: false, out var none, out _));
            Assert.IsNull(none);
        }

        // 原本のファイルをほかのアプリがつかんでいて開けないとき: 取り込み済みテクスチャ(縮小・圧縮済み)が読めても、
        // 何も知らせずに代えることはしない。Locked と OS の理由を返し、代えるかは呼ぶ側が決める
        // (ウィンドウだけが代える。書き出し・ビルド・自動化は止まる)。
        [TestCase(false, TestName = "ReadSource_FileHeldByAnotherApp_ReportsLocked(OriginalSize)")]
        [TestCase(true, TestName = "ReadSource_FileHeldByAnotherApp_ReportsLocked(WorkingSize)")]
        public void ReadSource_FileHeldByAnotherApp_ReportsLocked(bool workingSize) {
            string png = _assets.WritePng("held", Pattern(8, 8), 8, 8, readable: true);
            var imported = AssetDatabase.LoadAssetAtPath<Texture2D>(png);
            using (new FileStream(TestAssets.Abs(png), FileMode.Open, FileAccess.Read, FileShare.None)) {
                Assert.AreEqual(ExportPipeline.SourceKind.Locked,
                    ExportPipeline.ReadSource(png, imported, workingSize, out var none, out string openError));
                Assert.IsNull(none, "開けないのに画素を返した(取り込み済みテクスチャで代えた)");
                Assert.IsFalse(string.IsNullOrEmpty(openError), "開けなかった理由が無い");
                Assert.IsFalse(ExportPipeline.HasPixels(ExportPipeline.SourceKind.Locked));
                // 代わりを取るのは、呼ぶ側が選んだときだけ(ウィンドウ)。
                Assert.AreEqual(ExportPipeline.SourceKind.ImportedTexture, ExportPipeline.ReadImported(png, imported, out var fallback));
                fallback.Release();
            }
            Assert.AreEqual(ExportPipeline.SourceKind.File,
                ExportPipeline.ReadSource(png, imported, workingSize, out var pixels, out string noError));
            pixels.Release();
            Assert.IsNull(noError);
        }

        // ファイルの無いテクスチャ(その場で作ったもの)は、テクスチャそのものの画素を読む。
        [Test]
        public void ReadSource_TextureWithoutAFile_ReadsTheTextureItself() {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            try {
                tex.SetPixels32(Pattern(4, 4));
                tex.Apply();
                Assert.AreEqual(ExportPipeline.SourceKind.ImportedTexture,
                    ExportPipeline.ReadSource(AssetDatabase.GetAssetPath(tex), tex, workingSize: true, out var pixels, out _));
                CollectionAssert.AreEqual(Pattern(4, 4), pixels.ToArray());
                pixels.Release();
                Assert.AreEqual(ExportPipeline.SourceKind.Unavailable,
                    ExportPipeline.ReadSource("", null, workingSize: true, out var none, out _));
                Assert.IsNull(none);
            } finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        // 原本の PNG の画素(IDAT)だけが壊れたとき: 取り込み済みが読めればそれを使い、読めなければ「壊れているか扱えない形式」と
        // 分けて返す(Read/Write を有効にしてと案内するだけの「読めない」と区別する)。
        [Test]
        public void ReadSource_BrokenPng_FallsBackOrReportsUndecodable() {
            string readable = _assets.WritePng("readable", Pattern(8, 8), 8, 8, readable: true);
            string noReadWrite = _assets.WritePng("noReadWrite", Pattern(8, 8), 8, 8, readable: false);
            TestAssets.BreakPngDeflate(TestAssets.Abs(readable));
            TestAssets.BreakPngDeflate(TestAssets.Abs(noReadWrite));
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try {
                Assert.AreEqual(ExportPipeline.SourceKind.ImportedTexture, ExportPipeline.ReadSource(readable,
                    AssetDatabase.LoadAssetAtPath<Texture2D>(readable), workingSize: false, out var pixels, out _));
                pixels.Release();
                Assert.AreEqual(ExportPipeline.SourceKind.Undecodable, ExportPipeline.ReadSource(noReadWrite,
                    AssetDatabase.LoadAssetAtPath<Texture2D>(noReadWrite), workingSize: false, out var none, out _));
                Assert.IsNull(none);
                Assert.AreEqual(ExportPipeline.SourceKind.Undecodable, ExportPipeline.ReadSource(noReadWrite,
                    AssetDatabase.LoadAssetAtPath<Texture2D>(noReadWrite), workingSize: true, out var noneWorking, out _));
                Assert.IsNull(noneWorking);
            } finally { UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false; }
        }

        // 自動化（IrocaAutomation）も原本を同じ手順で読むが、取り込み済みテクスチャは渡さない（PNG/JPG のみ）。
        // 読めない原本では取り込み済みで代えず、デコード失敗のエラーを返すこと。
        private const string AutomationZones = "{\"zones\":[{\"name\":\"z\"}]}";

        [Test]
        public void ReadSource_AutomationReportsUndecodableSource() {
            // 取り込むと Unity が読み込みエラーを出すので、AssetDatabase に載らないプロジェクト内（Temp/）に置く。
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp",
                                      "iroca_export_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string src = Path.Combine(dir, "broken.png");
                File.WriteAllBytes(src, System.Text.Encoding.ASCII.GetBytes("this is not a png"));
                string outAsset = _assets.Folder + "/out.png";
                var result = JsonUtility.FromJson<IrocaAutomation.RecolorResult>(
                    IrocaAutomation.RecolorWithZones(src, AutomationZones, outAsset));
                Assert.IsFalse(result.ok);
                Assert.AreEqual("failed to decode source image.", result.error);
                Assert.IsFalse(File.Exists(TestAssets.Abs(outAsset)), "出力を書かないこと");
            } finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void ReadSource_AutomationDoesNotFallBackToImportedTexture() {
            // 書き出しなら取り込み済みで代替できる（Read/Write 有効の）TGA でも、自動化は受け付けない。
            string src = _assets.WriteBytes("src.tga", Tga(8, 4, new Color32(10, 200, 30, 255)), readable: true);
            var result = JsonUtility.FromJson<IrocaAutomation.RecolorResult>(
                IrocaAutomation.RecolorWithZones(src, AutomationZones, _assets.Folder + "/out.png"));
            Assert.IsFalse(result.ok);
            Assert.AreEqual("failed to decode source image.", result.error);
        }

        /// <summary>無圧縮 32bit TGA（左下原点）。</summary>
        private static byte[] Tga(int w, int h, Color32 c) {
            var b = new byte[18 + w * h * 4];
            b[2] = 2;                                  // 無圧縮トゥルーカラー
            b[12] = (byte)w; b[13] = (byte)(w >> 8);
            b[14] = (byte)h; b[15] = (byte)(h >> 8);
            b[16] = 32;                                // bpp
            b[17] = 8;                                 // α 8bit
            for (int i = 0; i < w * h; i++) {
                b[18 + i * 4] = c.b; b[19 + i * 4] = c.g; b[20 + i * 4] = c.r; b[21 + i * 4] = c.a;
            }
            return b;
        }

        // ─── PNG 化 ───

        [Test]
        public void EncodePng_RoundTripsVisiblePixelsExactly() {
            var px = Pattern(16, 9);
            byte[] png = ExportPipeline.EncodePng(px, 16, 9);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try {
                Assert.IsTrue(tex.LoadImage(png));
                Assert.AreEqual((16, 9), (tex.width, tex.height));
                var got = tex.GetPixels32();
                for (int i = 0; i < px.Length; i++) {
                    Assert.AreEqual(px[i].a, got[i].a, $"α @{i}");
                    if (px[i].a > 0) {
                        Assert.AreEqual(px[i], got[i], $"画素 @{i}");
                    }
                }
            } finally { UnityEngine.Object.DestroyImmediate(tex); }
        }

        [Test]
        public void EncodePng_MatchesRgbaByteArrayPath() {
            // 0.3.0 で、PNG 化の前に RGBA のバイト列へ写し直すのをやめた(Color32[] をそのまま渡す。8K で 256MB 減る)。
            // 写し直していた頃と同じバイト列になること(α=0 の画素を含む模様で比べる)。
            var px = Pattern(37, 23);
            var rgba = new byte[px.Length * 4];
            for (int i = 0; i < px.Length; i++) {
                rgba[i * 4] = px[i].r; rgba[i * 4 + 1] = px[i].g; rgba[i * 4 + 2] = px[i].b; rgba[i * 4 + 3] = px[i].a;
            }
            byte[] viaBytes = ImageConversion.EncodeArrayToPNG(rgba, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, 37, 23);
            CollectionAssert.AreEqual(viaBytes, ExportPipeline.EncodePng(px, 37, 23));
        }

        [Test]
        public void EncodePng_RunsOnBackgroundThreadAndMatchesMainThread() {
            // 書き出しは PNG 化をバックグラウンドで行う（ExportView）。その前提が実機で成り立つこと。
            var px = Pattern(64, 48);
            byte[] onMain = ExportPipeline.EncodePng(px, 64, 48);
            byte[] onWorker = null;
            Exception error = null;
            var worker = new System.Threading.Thread(() => {
                try { onWorker = ExportPipeline.EncodePng(px, 64, 48); } catch (Exception e) { error = e; }
            });
            worker.Start();
            Assert.IsTrue(worker.Join(30000), "バックグラウンドの PNG 化が終わらない");
            Assert.IsNull(error, error?.ToString());
            CollectionAssert.AreEqual(onMain, onWorker);
        }

        // ─── 書き込みと取り込み ───

        [Test]
        public void WriteAndImport_InheritsImportSettingsWithNewGuid() {
            string src = _assets.WritePng("src", Pattern(8, 8), 8, 8);
            var srcImp = (TextureImporter)AssetImporter.GetAtPath(src);
            srcImp.sRGBTexture = false;
            srcImp.filterMode = FilterMode.Point;
            srcImp.maxTextureSize = 256;
            srcImp.SaveAndReimport();

            string outAsset = _assets.Folder + "/out.png";
            string rel = WriteAndImport(TestAssets.Abs(outAsset), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, true);
            Assert.AreEqual(outAsset, rel);
            var outImp = (TextureImporter)AssetImporter.GetAtPath(outAsset);
            Assert.IsNotNull(outImp, "取り込まれていること");
            Assert.IsFalse(outImp.sRGBTexture);
            Assert.AreEqual(FilterMode.Point, outImp.filterMode);
            Assert.AreEqual(256, outImp.maxTextureSize);
            Assert.AreNotEqual(AssetDatabase.AssetPathToGUID(src), AssetDatabase.AssetPathToGUID(outAsset), "GUID は複製しない");
        }

        [Test]
        public void WriteAndImport_OverwriteKeepsGuid() {
            // 上書き保存で GUID が変わると、そのテクスチャを参照するマテリアルが外れる。
            string src = _assets.WritePng("src", Pattern(8, 8), 8, 8);
            string guid = AssetDatabase.AssetPathToGUID(src);
            WriteAndImport(TestAssets.Abs(src), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, true);
            Assert.AreEqual(guid, AssetDatabase.AssetPathToGUID(src));
        }

        [Test]
        public void WriteAndImport_CrlfSourceMetaKeepsGuidOfExistingOutput() {
            // Windows の Git(autocrlf)で取り出したプロジェクトでは元の .meta が CRLF。以前は GUID を差し替えられず、
            // 元と同じ GUID の .meta を写していた(書き出し直した画像に新しい GUID が振られ、マテリアルから外れる)。
            string src = _assets.WritePng("src", Pattern(8, 8), 8, 8);
            string outAsset = _assets.Folder + "/out.png";
            WriteAndImport(TestAssets.Abs(outAsset), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, true);
            string outGuid = AssetDatabase.AssetPathToGUID(outAsset);
            Assert.IsNotEmpty(outGuid);

            string srcMeta = TestAssets.Abs(src) + ".meta";
            File.WriteAllText(srcMeta, File.ReadAllText(srcMeta).Replace("\r\n", "\n").Replace("\n", "\r\n"));
            WriteAndImport(TestAssets.Abs(outAsset), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, true);

            Assert.AreEqual(outGuid, AssetDatabase.AssetPathToGUID(outAsset), "書き出し直した画像の GUID が変わった");
            Assert.AreNotEqual(AssetDatabase.AssetPathToGUID(src), outGuid);
        }

        [Test]
        public void PreApplyImportSettings_WritesWithoutBom_AndSkipsTheSourceItself() {
            string src = _assets.WritePng("src", Pattern(8, 8), 8, 8);
            string srcMeta = TestAssets.Abs(src) + ".meta";
            string outAsset = _assets.Folder + "/out.png";
            ExportPipeline.PreApplyImportSettings(src, outAsset);
            var bytes = File.ReadAllBytes(TestAssets.Abs(outAsset) + ".meta");
            Assert.IsFalse(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "BOM 付きで書いた");

            // 元そのものへの上書きでは、元の .meta を書き直さない(中身が同じでも差分が出る)。
            byte[] before = File.ReadAllBytes(srcMeta);
            var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(srcMeta, stamp);
            ExportPipeline.PreApplyImportSettings(src, src);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(srcMeta));
            Assert.AreEqual(stamp, File.GetLastWriteTimeUtc(srcMeta), "元の .meta を書き直した");
            File.Delete(TestAssets.Abs(outAsset) + ".meta");
        }

        [Test]
        public void WriteAndImport_WithoutInheritUsesDefaults() {
            string src = _assets.WritePng("src", Pattern(8, 8), 8, 8);
            var srcImp = (TextureImporter)AssetImporter.GetAtPath(src);
            srcImp.sRGBTexture = false;
            srcImp.SaveAndReimport();
            string outAsset = _assets.Folder + "/out.png";
            WriteAndImport(TestAssets.Abs(outAsset), ExportPipeline.EncodePng(Pattern(8, 8), 8, 8), src, false);
            Assert.IsTrue(((TextureImporter)AssetImporter.GetAtPath(outAsset)).sRGBTexture);
        }

        [Test]
        public void WriteAndImport_OutsideAssetsWritesButDoesNotImport() {
            string dir = Path.Combine(Path.GetTempPath(), "iroca_export_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string p = Path.Combine(dir, "x.png");
                Assert.IsNull(WriteAndImport(p, ExportPipeline.EncodePng(Pattern(4, 4), 4, 4), "Assets/none.png", true));
                Assert.IsTrue(File.Exists(p));
            } finally { Directory.Delete(dir, true); }
        }

        [Test]
        public void IsSameFile_NormalizesSeparators() {
            Assert.IsTrue(ExportPipeline.IsSameFile("Assets/Tex/a.png", Path.Combine("Assets", "Tex", "a.png")));
            Assert.IsFalse(ExportPipeline.IsSameFile("Assets/Tex/a.png", "Assets/Tex/b.png"));
        }
    }
}
