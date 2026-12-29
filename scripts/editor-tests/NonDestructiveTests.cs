// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Iroca.EditorTests {
    /// <summary>
    /// 非破壊の色替え(レシピ → テクスチャ → マテリアル差し替え)のうち、NDMF に依存しない部分。
    /// NDMF を通した結合は <c>NdmfProcessAvatarTests</c>(NDMF があるホストでだけコンパイル)。
    /// </summary>
    public class NonDestructiveTests {
        // 消えたレシピへの参照は、空の欄(外している)と見分ける。
        [Test]
        public void LostRecipeReference_IsToldFromAnEmptySlot() {
            using (var assets = TestAssets.Create()) {
                string tex = assets.WritePng("tex", TestAssets.Solid(4, 4, new Color32(200, 50, 50, 255)), 4, 4);
                var recipe = RecipeStore.Create(AssetDatabase.LoadAssetAtPath<Texture2D>(tex), new IrocaSessionState(), assets.Folder);
                string recipePath = AssetDatabase.GetAssetPath(recipe);
                var go = new GameObject("lost-recipe");
                try {
                    var component = go.AddComponent<IrocaRecolor>();
                    component.recipes = new System.Collections.Generic.List<IrocaRecipe> { recipe, null };
                    Assert.IsFalse(NonDestructiveApplier.IsLostReference(component, 0), "ある");
                    Assert.IsFalse(NonDestructiveApplier.IsLostReference(component, 1), "空の欄");
                    AssetDatabase.DeleteAsset(recipePath);
                    Assert.IsTrue(NonDestructiveApplier.IsLostReference(component, 0), "消えた");
                    Assert.IsFalse(NonDestructiveApplier.IsLostReference(component, 1), "空の欄");
                } finally { Object.DestroyImmediate(go); }
            }
        }

        private const int W = 64, H = 64;

        private TestAssets _assets;
        private readonly List<Object> _created = new List<Object>();

        [SetUp] public void SetUp() => _assets = TestAssets.Create();

        [TearDown]
        public void TearDown() {
            foreach (var o in _created) {
                if (o != null) {
                    Object.DestroyImmediate(o);
                }
            }
            _created.Clear();
            _assets.Dispose();
        }

        private T Track<T>(T o) where T : Object { _created.Add(o); return o; }

        // 上半分 = 赤、下半分 = 青。どちらも縦方向に明暗がある(再着色の明度リマップが実際に動く)。
        private static Color32[] Bands() {
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++) {
                float shade = 0.6f + 0.4f * y / (H - 1);
                for (int x = 0; x < W; x++) {
                    bool top = y >= H / 2;   // 行 0 = 画像下端
                    px[y * W + x] = top
                        ? new Color32((byte)(200 * shade), (byte)(40 * shade), (byte)(40 * shade), 255)
                        : new Color32((byte)(40 * shade), (byte)(90 * shade), (byte)(200 * shade), 255);
                }
            }
            return px;
        }

        // 赤 → 緑のゾーン 1 つ + 青の帯の左下を「含める」マスク。
        private static IrocaSessionState RedToGreenWithInclude() {
            var zone = new ColorZone {
                name = "red",
                sampleColor = new Color(0.78f, 0.16f, 0.16f),
                sampleColorSet = true,
                targetColor = new Color(0.10f, 0.60f, 0.20f),
                tolerance = 0.2f,
                valueBlend = 0.85f,
            };
            zone.EnsureId();
            var state = new IrocaSessionState();
            state.zones.Add(zone);
            var include = new bool[W * H];
            for (int y = 0; y < H / 4; y++) {
                for (int x = 0; x < W / 4; x++) {
                    include[y * W + x] = true;
                }
            }
            MaskStateCodec.Encode(state.maskState, W, H, null, null,
                new Dictionary<string, bool[]> { [zone.id] = include });
            return state;
        }

        private Texture2D ImportSource(bool readable = false, int maxSize = 0) {
            string path = _assets.WritePng("src", Bands(), W, H, readable);
            if (maxSize > 0) {
                var imp = (TextureImporter)AssetImporter.GetAtPath(path);
                imp.maxTextureSize = maxSize;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // ───────────── レシピ → 画素 ─────────────

        [Test]
        public void Recipe_RoundTrip_RecolorsExactlyLikeTheLiveSession() {
            var src = ImportSource();
            var state = RedToGreenWithInclude();

            var expected = Bands();
            Assert.IsTrue(SessionRecolor.Apply(expected, W, H, state));
            Assert.AreNotEqual(Bands()[(H - 1) * W], expected[(H - 1) * W], "赤の帯が色替えされていない(テストの前提が崩れている)");
            Assert.AreNotEqual(Bands()[0], expected[0], "含めるマスクの画素が色替えされていない(マスクが効いていない)");

            // JSON(JsonUtility)へ保存 → 読み戻し → 原本ファイルから読み直して当てる、の全経路。
            var recipe = RecipeStore.Create(src, state, _assets.Folder);
            Assert.IsTrue(RecipeTextureBuilder.TryRecolor(recipe, out var actual, out int w, out int h,
                out var failure), failure.ToString());
            Assert.AreEqual((W, H), (w, h));
            for (int i = 0; i < expected.Length; i++) {
                if (!expected[i].Equals(actual[i])) {
                    Assert.Fail($"画素 {i} が編集状態の直接適用と違います: {expected[i]} vs {actual[i]}");
                }
            }
        }

        [Test]
        public void TryRecolor_ReportsWhyItCannotRun() {
            var src = ImportSource();

            var noSource = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            Assert.IsFalse(RecipeTextureBuilder.TryRecolor(noSource, out _, out _, out _, out var f1));
            Assert.AreEqual(RecipeTextureBuilder.Failure.NoSourceTexture, f1);

            var empty = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            empty.sourceTexture = src;
            Assert.IsFalse(RecipeTextureBuilder.TryRecolor(empty, out _, out _, out _, out var f2));
            Assert.AreEqual(RecipeTextureBuilder.Failure.UnreadableRecipe, f2);

            var state = RedToGreenWithInclude();
            state.zones[0].enabled = false;
            var disabled = RecipeStore.Create(src, state, _assets.Folder);
            Assert.IsFalse(RecipeTextureBuilder.TryRecolor(disabled, out _, out _, out _, out var f3));
            Assert.AreEqual(RecipeTextureBuilder.Failure.NoEnabledZones, f3);
        }

        [Test]
        public void TryRecolor_SourceFileThatCannotBeOpened_ReportsUnreadable() {
            // ほかのアプリが開いたままにしている・同期サービスのオンライン専用ファイルなど、原本を開けないとき。
            // 例外で抜けるとビルドでは例外がそのまま出て、プレビューでは作りかけが終わらなくなる。
            var src = ImportSource();
            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            string file = System.IO.Path.GetFullPath(AssetDatabase.GetAssetPath(src));
            using (new System.IO.FileStream(file, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                       System.IO.FileShare.None)) {
                Assert.IsFalse(RecipeTextureBuilder.TryRecolor(recipe, out _, out _, out _, out var failure));
                Assert.AreEqual(RecipeTextureBuilder.Failure.SourceUnreadable, failure);
            }
            Assert.IsTrue(RecipeTextureBuilder.TryRecolor(recipe, out _, out _, out _, out var after), after.ToString());
        }

        // 原本の PNG の画素(IDAT)が壊れていて、取り込み済みも Read/Write が無く読めない。「ファイルを開けない」ではなく
        // 「壊れているか扱えない形式」と報告する(NDMF の案内を分けるため)。
        [Test]
        public void TryRecolor_BrokenSourceWithoutReadWrite_ReportsUndecodable() {
            var src = ImportSource(readable: false);
            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            TestAssets.BreakPngDeflate(TestAssets.Abs(AssetDatabase.GetAssetPath(src)));
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try {
                Assert.IsFalse(RecipeTextureBuilder.TryRecolor(recipe, out _, out _, out _, out var failure));
                Assert.AreEqual(RecipeTextureBuilder.Failure.SourceUndecodable, failure);
            } finally { UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false; }
        }

        // 取り込んだ後に、ディスクの原本の画素(IDAT)だけが壊れた(ヘッダーは読める)。同期のビルドもシーンのプレビュー(BuildAsync)も、
        // 取り込み済みの画素(Read/Write)から同じものを作る(ウィンドウと同期のビルドだけ色替えされ、シーンでは元の色、という食い違いを作らない)。
        [Test]
        public void Build_SourcePixelsBrokenAfterImport_UsesTheImportedPixels() {
            var src = ImportSource(readable: true);
            var state = RedToGreenWithInclude();
            var recipe = RecipeStore.Create(src, state, _assets.Folder);
            string cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
            var imported = WorkingResolution.NativePixelsOf(src, null);
            Color32[] px;
            try { px = imported.ToArray(); } finally { imported.Release(); }
            Assert.IsTrue(SessionRecolor.Apply(px, src.width, src.height, state));
            var expected = Track(RecipeTextureBuilder.CreateMatching(px, src.width, src.height, src)).GetRawTextureData();

            TestAssets.BreakPngDeflate(TestAssets.Abs(AssetDatabase.GetAssetPath(src)));
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try {
                DeleteCache(cacheFile);
                var built = Track(RecipeTextureBuilder.Build(recipe, out var failure));
                Assert.IsNotNull(built, failure.ToString());
                CollectionAssert.AreEqual(expected, built.GetRawTextureData(), "同期のビルド");

                DeleteCache(cacheFile);
                var later = Track(BuildAsyncAndWait(recipe));
                Assert.IsNotNull(later, "シーンのプレビューが作れなかった");
                CollectionAssert.AreEqual(expected, later.GetRawTextureData(), "シーンのプレビュー");
            } finally {
                UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false;
                DeleteCache(cacheFile);
            }
        }

        // シーンのプレビューの入口(BuildAsync)で作り、届くまでメインスレッドへの戻りを処理する。作れなければ null。
        private static Texture2D BuildAsyncAndWait(IrocaRecipe recipe) {
            bool called = false;
            Texture2D built = null;
            RecipeTextureBuilder.BuildAsync(recipe, t => { built = t; called = true; });
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!called) {
                if (sw.ElapsedMilliseconds > 30000) {
                    Assert.Fail("出来上がりが届かない");
                }
                PreviewJobMainThread.Drain();
                System.Threading.Thread.Sleep(2);
            }
            return built;
        }

        [Test]
        public void Recipe_Save_WritesOnlyWhenChanged() {
            var src = ImportSource();
            var state = RedToGreenWithInclude();
            var recipe = RecipeStore.Create(src, state, _assets.Folder);
            // 作った時点でファイルに書かれている(プロジェクト全体の SaveAssets に頼らない)。
            string file = AssetDatabase.GetAssetPath(recipe);
            Assert.IsFalse(EditorUtility.IsDirty(recipe), "作ったレシピが未保存のまま");
            StringAssert.Contains(state.zones[0].id, System.IO.File.ReadAllText(file), "レシピの中身がファイルに無い");
            Assert.IsFalse(RecipeStore.Save(recipe, state), "同じ内容で保存し直した");
            state.zones[0].tolerance = 0.3f;
            Assert.IsTrue(RecipeStore.Save(recipe, state));
            Assert.AreEqual(0.3f, RecipeStore.Load(recipe).zones[0].tolerance);
            CollectionAssert.AreEqual(new[] { recipe }, RecipeStore.FindForTexture(src));
        }

        [Test]
        public void Recipe_FindForTexture_UsesCurrentSourceEvenIfUnsaved() {
            // 探すときはファイルの参照先で絞ってから読む。保存前にインスペクタで元テクスチャを替えたレシピも、
            // 今の中身(sourceTexture)で数える(全部を読んで比べていた頃と同じ結果)。
            var src = ImportSource();
            var other = AssetDatabase.LoadAssetAtPath<Texture2D>(_assets.WritePng("other", Bands(), W, H, false));
            var saved = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            var moved = RecipeStore.Create(other, RedToGreenWithInclude(), _assets.Folder);
            var stays = RecipeStore.Create(other, RedToGreenWithInclude(), _assets.Folder);
            moved.sourceTexture = src;   // 保存しない(ファイルの参照先は other のまま)
            EditorUtility.SetDirty(moved);
            CollectionAssert.AreEquivalent(new[] { saved, moved }, RecipeStore.FindForTexture(src));
            CollectionAssert.AreEquivalent(new[] { stays }, RecipeStore.FindForTexture(other));
        }

        [Test]
        public void Recipe_PathForNew_IsWhereCreatePutsIt() {
            // 別フォルダに同じ名前のテクスチャがあると、2 つ目のレシピは連番の名前になる。
            // 登録の確認に出すパス(PathForNew)が、実際にできるパスと同じであること。
            AssetDatabase.CreateFolder(_assets.Folder, "a");
            AssetDatabase.CreateFolder(_assets.Folder, "b");
            var texA = AssetDatabase.LoadAssetAtPath<Texture2D>(
                _assets.WritePng("a/Body", TestAssets.Solid(4, 4, new Color32(255, 0, 0, 255)), 4, 4));
            var texB = AssetDatabase.LoadAssetAtPath<Texture2D>(
                _assets.WritePng("b/Body", TestAssets.Solid(4, 4, new Color32(0, 0, 255, 255)), 4, 4));
            string recipes = _assets.Folder + "/Recipes";

            Assert.AreEqual(recipes + "/Body.asset", RecipeStore.PathForNew(texA, recipes), "フォルダがまだ無いときは名前のまま");
            var ra = RecipeStore.Create(texA, null, recipes);
            Assert.AreEqual(recipes + "/Body.asset", AssetDatabase.GetAssetPath(ra));

            string shown = RecipeStore.PathForNew(texB, recipes);
            Assert.AreNotEqual(AssetDatabase.GetAssetPath(ra), shown, "すでにある別のテクスチャのレシピのパスを出した");
            var rb = RecipeStore.Create(texB, null, recipes);
            Assert.AreEqual(shown, AssetDatabase.GetAssetPath(rb));
        }

        // ───────────── 取り込み設定へそろえる ─────────────

        [Test]
        public void CreateMatching_FollowsImportedSizeFormatMipsAndColorSpace() {
            var like = ImportSource(maxSize: 32);
            Assert.AreEqual(32, like.width, "取り込み時の最大サイズが効いていない(テストの前提)");

            var tex = Track(RecipeTextureBuilder.CreateMatching(Bands(), W, H, like));
            Assert.AreEqual(like.width, tex.width);
            Assert.AreEqual(like.height, tex.height);
            Assert.AreEqual(like.format, tex.format, "圧縮形式が取り込みと違う(VRAM が変わる)");
            Assert.AreEqual(like.mipmapCount, tex.mipmapCount);
            Assert.AreEqual(GraphicsFormatUtility.IsSRGBFormat(like.graphicsFormat),
                GraphicsFormatUtility.IsSRGBFormat(tex.graphicsFormat), "色空間(sRGB)が取り込みと違う");
        }

        // 取り込みと同じ処理(TextureGenerator)で作ったものが取り込み済みと違う寸法・形式になったら、以前の作りへ戻す。その判定。
        // 取り込みの結果を変えるほかの仕組み(Build Settings の Asset Import Overrides など)があると、ここで渡す設定だけでは同じにならない。
        [Test]
        public void SameShape_ComparesSizeFormatAndMipCount() {
            var like = ImportSource(maxSize: 32);
            var same = Track(RecipeTextureBuilder.CreateMatching(Bands(), W, H, like));
            Assert.IsTrue(RecipeTextureBuilder.SameShape(same, like), "取り込みと同じ処理で作ったものが、取り込み済みと違う形になった");

            var bigger = Track(new Texture2D(like.width * 2, like.height * 2, like.format, like.mipmapCount > 1));
            Assert.IsFalse(RecipeTextureBuilder.SameShape(bigger, like), "寸法が違うのに同じとした(VRAM が 4 倍になる)");
            var otherFormat = Track(new Texture2D(like.width, like.height,
                like.format == TextureFormat.RGBA32 ? TextureFormat.RGB24 : TextureFormat.RGBA32, like.mipmapCount > 1));
            Assert.IsFalse(RecipeTextureBuilder.SameShape(otherFormat, like), "形式が違うのに同じとした");
            var noMips = Track(new Texture2D(like.width, like.height, like.format, like.mipmapCount <= 1));
            Assert.IsFalse(RecipeTextureBuilder.SameShape(noMips, like), "ミップの有無が違うのに同じとした");
            // 色空間は TextureFormat に出ない(同じ形式で sRGB と Linear がある)。違うと、同じ画素でも明るさが違って映る。
            // 違いが graphicsFormat に出るのは、プロジェクトの色空間が Linear のときだけ(Gamma のプロジェクトでは、どちらで
            // 作っても同じ形式になり、映り方も変わらない)。
            bool likeLinear = !GraphicsFormatUtility.IsSRGBFormat(like.graphicsFormat);
            var otherColorSpace = Track(new Texture2D(like.width, like.height, like.format, like.mipmapCount > 1, !likeLinear));
            Assert.AreEqual(like.format, otherColorSpace.format);
            if (otherColorSpace.graphicsFormat != like.graphicsFormat) {
                Assert.IsFalse(RecipeTextureBuilder.SameShape(otherColorSpace, like), "色空間(sRGB / Linear)が違うのに同じとした");
            } else {
                Assert.AreEqual(ColorSpace.Gamma, QualitySettings.activeColorSpace,
                    "Linear のプロジェクトなのに、色空間の違いが形式に出ていない(この確かめが効いていない)");
            }
        }

        // mipmap limit の設定(「Ignore Mipmap Limit」と Mipmap Limit Group)を元の取り込みから写す(利用者の画質設定の上限が
        // 元と同じように掛かる)。非圧縮(形式の詰め替えで作り直す)・圧縮・キャッシュからの 3 通り。Unity 6 では既定の作り方だと
        // 上限を無視するテクスチャになる(2022.3 は無視しない)ので、両方のバージョンで回す。
        [TestCase(false, null)]
        [TestCase(true, null)]
        [TestCase(false, "IrocaTestLimitGroup")]
        public void Build_CopiesTheMipmapLimitSettingsFromTheSource(bool ignore, string group) {
            foreach (var compressed in new[] { false, true }) {
                string path = _assets.WritePng(compressed ? "compressed" : "uncompressed", Bands(), W, H);
                var imp = (TextureImporter)AssetImporter.GetAtPath(path);
                imp.textureCompression = compressed ? TextureImporterCompression.Compressed : TextureImporterCompression.Uncompressed;
                imp.alphaSource = TextureImporterAlphaSource.None;   // 非圧縮なら RGB24(形式の詰め替えで作り直す経路)
                imp.ignoreMipmapLimit = ignore;
                imp.mipmapLimitGroupName = group ?? "";
                imp.SaveAndReimport();
                var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                Assert.Greater(src.mipmapCount, 1, "元にミップが無い(テストの前提)");
                Assert.AreEqual(ignore, src.ignoreMipmapLimit, "取り込み設定が効いていない(テストの前提)");
                string expectedGroup = src.mipmapLimitGroup;
                if (group != null) {
                    Assert.AreEqual(group, expectedGroup, "取り込み設定のグループが効いていない(テストの前提)");
                }

                var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
                string cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
                try {
                    DeleteCache(cacheFile);
                    for (int i = 0; i < 2; i++) {
                        string label = (compressed ? "圧縮 " : $"非圧縮({src.format}) ") + (i == 0 ? "作りたて" : "キャッシュから");
                        var tex = Track(RecipeTextureBuilder.Build(recipe, out var failure));
                        Assert.IsNotNull(tex, failure.ToString());
                        Assert.AreEqual(src.format, tex.format, label + ": 形式(テストの前提)");
                        Assert.AreEqual(ignore, tex.ignoreMipmapLimit, label + ": Ignore Mipmap Limit が元と違う");
                        Assert.AreEqual(expectedGroup ?? "", tex.mipmapLimitGroup ?? "", label + ": Mipmap Limit Group が元と違う");
                        RecipeTextureBuilder.WaitForCacheWrites();
                        Assert.IsTrue(File.Exists(cacheFile), label + ": キャッシュが書かれていない(2 回目がキャッシュから読まない)");
                    }
                } finally {
                    DeleteCache(cacheFile);
                }
            }
        }

        [Test]
        public void ResizeArea_AveragesBlocksForIntegerRatios() {
            var src = new Color32[4 * 4];
            for (int i = 0; i < src.Length; i++) {
                src[i] = new Color32((byte)(i * 10), 0, 0, 255);
            }
            var dst = WorkingResolution.ResizeArea(src, 4, 4, 2, 2);
            // 左下 2x2 = 画素 0,1,4,5 → (0+10+40+50)/4 = 25
            Assert.AreEqual(25, dst[0].r);
            // 右上 2x2 = 画素 10,11,14,15 → (100+110+140+150)/4 = 125
            Assert.AreEqual(125, dst[3].r);
        }

        [Test]
        public void Build_SecondCallComesFromCacheWithIdenticalData() {
            var src = ImportSource(readable: true);
            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            string cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
            try {
                var first = Track(RecipeTextureBuilder.Build(recipe, out var f1));
                Assert.IsNotNull(first, f1.ToString());
                RecipeTextureBuilder.WaitForCacheWrites();   // キャッシュは背景で書く
                Assert.IsTrue(File.Exists(cacheFile), "キャッシュが書かれていない");
                var second = Track(RecipeTextureBuilder.Build(recipe, out var f2));
                Assert.IsNotNull(second, f2.ToString());
                CollectionAssert.AreEqual(first.GetRawTextureData(), second.GetRawTextureData());
                Assert.AreEqual(first.format, second.format);
                Assert.AreEqual(first.mipmapCount, second.mipmapCount);

                // レシピが変われば別の鍵になる(古い色が出ない)。
                var changed = RedToGreenWithInclude();
                changed.zones[0].targetColor = Color.yellow;
                RecipeStore.Save(recipe, changed);
                Assert.AreNotEqual(cacheFile, RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src)));
            } finally {
                DeleteCache(cacheFile);
            }
        }

        // 進み具合を出す合図は、色替えを計算するときだけ 1 回(キャッシュに当たる通常の再生では何も出さない)。
        [Test]
        public void Build_SignalsOnlyWhenItHasToCompute() {
            var (recipe, cacheFile) = FreshRecipe();
            try {
                int signals = 0;
                Assert.IsNotNull(Track(RecipeTextureBuilder.Build(recipe, out var f1, () => signals++)), f1.ToString());
                Assert.AreEqual(1, signals, "計算するのに合図が無い");
                RecipeTextureBuilder.WaitForCacheWrites();
                Assert.IsNotNull(Track(RecipeTextureBuilder.Build(recipe, out var f2, () => signals++)), f2.ToString());
                Assert.AreEqual(1, signals, "キャッシュに当たったのに合図した");
            } finally {
                DeleteCache(cacheFile);
            }
        }

        // コンポーネントの説明は、今のボタン名を案内する。
        [Test]
        public void RecipesTooltip_NamesTheCurrentRegisterButton() {
            var field = typeof(IrocaRecolor).GetField(nameof(IrocaRecolor.recipes));
            var tooltip = (TooltipAttribute)System.Attribute.GetCustomAttribute(field, typeof(TooltipAttribute));
            StringAssert.Contains("「アバターに登録」", tooltip.tooltip);
        }

        // キャッシュの鍵の「コードの同一性」は、色替えの計算(Core)と読み込み・縮小・詰め替え(Services)の両方のアセンブリと、
        // Unity のバージョンを含む(Services だけを直したバージョンや Unity を上げたときに、Library の古い出来上がりを使い続けない)。
        [Test]
        public void CodeIdentity_CoversBothAssembliesAndTheUnityVersion() {
            string id = RecipeTextureBuilder.CodeIdentity;
            StringAssert.Contains(typeof(SessionRecolor).Assembly.ManifestModule.ModuleVersionId.ToString(), id, "Core");
            StringAssert.Contains(typeof(RecipeTextureBuilder).Assembly.ManifestModule.ModuleVersionId.ToString(), id, "Services");
            StringAssert.Contains(Application.unityVersion, id, "Unity の版");
            Assert.AreNotSame(typeof(SessionRecolor).Assembly, typeof(RecipeTextureBuilder).Assembly, "テストの前提: 別のアセンブリ");
        }

        // コードの同一性が違えば鍵も違う。入力の鍵はコードに依らない。
        [Test]
        public void CacheKey_ChangesWithTheCodeIdentity_InputsKeyDoesNot() {
            var src = ImportSource();
            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            string current = RecipeTextureBuilder.CacheKey(recipe, src);
            Assert.AreEqual(current, RecipeTextureBuilder.CacheKey(recipe, src, RecipeTextureBuilder.CodeIdentity));
            string other = RecipeTextureBuilder.CacheKey(recipe, src, RecipeTextureBuilder.CodeIdentity + "-patched");
            Assert.AreNotEqual(current, other, "コードが違うのに同じ鍵");
            Assert.AreEqual(current, RecipeTextureBuilder.CacheKey(recipe, src), "覚えた鍵が別のコードのものに替わった");
            string inputs = RecipeTextureBuilder.InputsKey(recipe, src);
            Assert.AreEqual(inputs, RecipeTextureBuilder.InputsKey(recipe, src));

            // 入力が変われば、入力の鍵も鍵も変わる。
            var changed = RedToGreenWithInclude();
            changed.zones[0].targetColor = Color.yellow;
            RecipeStore.Save(recipe, changed);
            Assert.AreNotEqual(inputs, RecipeTextureBuilder.InputsKey(recipe, src));
            Assert.AreNotEqual(current, RecipeTextureBuilder.CacheKey(recipe, src));
        }

        // 書いている途中でエディタが落ちると残る一時ファイル(<鍵>.tex.tmp)だけを消す。出来上がり(.tex)とほかのファイルは残す。
        [Test]
        public void LeftoverCacheTempFiles_AreRemoved() {
            string dir = Path.Combine(Path.GetTempPath(), "iroca-texcache-test-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string done = Path.Combine(dir, "aaa.tex"), leftover = Path.Combine(dir, "bbb.tex.tmp"), other = Path.Combine(dir, "note.txt");
                File.WriteAllText(done, "x");
                File.WriteAllText(leftover, "x");
                File.WriteAllText(other, "x");
                Assert.AreEqual(1, RecipeTextureBuilder.DeleteLeftoverTempFiles(dir));
                Assert.IsFalse(File.Exists(leftover), "書きかけの残りが消えていない");
                Assert.IsTrue(File.Exists(done), "出来上がりのキャッシュを消した");
                Assert.IsTrue(File.Exists(other), "関係の無いファイルを消した");
            } finally {
                Directory.Delete(dir, true);
            }
        }

        // 無効になったキャッシュは合計の上限を待たずにすぐ消す: レシピを編集して作り直したら、前の中身の出来上がりと
        // その影の色の記録を消す。レシピを消したら、点検(SweepCache)が今の出来上がりも消す。
        [Test]
        public void Cache_EditedRecipeDropsTheOldEntry_DeletedRecipeDropsAll() {
            var src = ImportSource(readable: true);
            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            string oldKey = RecipeTextureBuilder.CacheKey(recipe, src);
            string oldFile = RecipeTextureBuilder.CachePath(oldKey), oldShares = RecipeZoneShares.CachePath(oldKey);
            string newFile = null, newShares = null;
            try {
                Assert.IsNotNull(Track(RecipeTextureBuilder.Build(recipe, out var f1)), f1.ToString());
                RecipeTextureBuilder.WaitForCacheWrites();
                Assert.IsTrue(File.Exists(oldFile), "キャッシュが書かれていない(テストの前提)");
                Assert.IsTrue(File.Exists(oldShares), "影の色の控えが書かれていない(テストの前提)");

                var changed = RedToGreenWithInclude();
                changed.zones[0].targetColor = Color.yellow;
                RecipeStore.Save(recipe, changed);
                string newKey = RecipeTextureBuilder.CacheKey(recipe, src);
                newFile = RecipeTextureBuilder.CachePath(newKey);
                newShares = RecipeZoneShares.CachePath(newKey);
                Assert.IsNotNull(Track(RecipeTextureBuilder.Build(recipe, out var f2)), f2.ToString());
                RecipeTextureBuilder.WaitForCacheWrites();
                Assert.IsTrue(File.Exists(newFile), "作り直した出来上がりが書かれていない");
                Assert.IsFalse(File.Exists(oldFile), "編集する前の中身の出来上がりが残った");
                Assert.IsFalse(File.Exists(oldShares), "編集する前の中身の影の色の控えが残った");

                AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(recipe));
                RecipeTextureBuilder.SweepCache();
                Assert.IsFalse(File.Exists(newFile), "消したレシピの出来上がりが残った");
                Assert.IsFalse(File.Exists(newShares), "消したレシピの影の色の控えが残った");
            } finally {
                DeleteCache(oldFile);
                DeleteCache(oldShares);
                if (newFile != null) {
                    DeleteCache(newFile);
                    DeleteCache(newShares);
                }
            }
        }

        // 書いたときの判定: 同じレシピでも、同じ中身の別のビルド対象(PC と Android を行き来する)は残す。
        // 別のレシピ・今のコードのものは残し、別のコード(いろかの更新の前)・古い形式・壊れたものは消す。
        [Test]
        public void DeleteSuperseded_KeepsOtherTargetsAndRecipes_DropsStaleOnes() {
            string dir = Path.Combine(Path.GetTempPath(), "iroca-texcache-test-" + System.Guid.NewGuid().ToString("N"));
            string sharesDir = Path.Combine(dir, "shares");
            Directory.CreateDirectory(sharesDir);
            try {
                var me = new RecipeTextureBuilder.CacheOwner {
                    code = RecipeTextureBuilder.CodeIdentity, recipeGuid = "r1", sourceGuid = "s1", contentKey = "c2", buildTarget = 5,
                };
                string Entry(string name, RecipeTextureBuilder.CacheOwner o) {
                    string p = Path.Combine(dir, name + ".tex");
                    RecipeTextureBuilder.WriteOwnerOnlyForTest(p, o);
                    File.WriteAllText(Path.Combine(sharesDir, name + ".shares"), "x");
                    return p;
                }
                var sameTargetOld = me; sameTargetOld.contentKey = "c1";
                var otherTargetOld = me; otherTargetOld.contentKey = "c1"; otherTargetOld.buildTarget = 13;
                var otherTargetSame = me; otherTargetSame.buildTarget = 13;
                var reimported = me;   // 同じ中身・同じビルド対象で鍵が違う(元テクスチャを描き直した)
                var otherRecipe = me; otherRecipe.recipeGuid = "r2"; otherRecipe.contentKey = "c9";
                var oldCode = otherRecipe; oldCode.code = "old-version";

                string written = Entry("written", me);
                string[] drop = {
                    Entry("sameTargetOld", sameTargetOld), Entry("otherTargetOld", otherTargetOld),
                    Entry("reimported", reimported), Entry("oldCode", oldCode),
                };
                string[] keep = { Entry("otherTargetSame", otherTargetSame), Entry("otherRecipe", otherRecipe) };
                string broken = Path.Combine(dir, "broken.tex");
                File.WriteAllBytes(broken, new byte[] { 2, 0, 0, 0, 1 });   // 前の形式(2)の書き出し

                Assert.AreEqual(drop.Length + 1, RecipeTextureBuilder.DeleteSuperseded(dir, written, me, sharesDir));
                Assert.IsTrue(File.Exists(written), "書いたものを消した");
                foreach (var p in drop) {
                    Assert.IsFalse(File.Exists(p), Path.GetFileName(p) + " が残った");
                    string name = Path.GetFileNameWithoutExtension(p);
                    Assert.IsFalse(File.Exists(Path.Combine(sharesDir, name + ".shares")), name + " の控えが残った");
                }
                foreach (var p in keep) {
                    Assert.IsTrue(File.Exists(p), Path.GetFileName(p) + " を消した");
                }
                Assert.IsFalse(File.Exists(broken), "前の形式のものが残った");
            } finally {
                Directory.Delete(dir, true);
            }
        }

        // ───────────── 作業配列(ネイティブメモリ)の後始末 ─────────────

        // いろかのウィンドウを閉じた後に非破壊ビルド・シーンのプレビューが色替えを計算したら、終わった後に
        // 作業配列と色の表を OS へ返す(返さないと、ウィンドウを閉じたときの解放が打ち消されて残り続ける)。
        [Test]
        public void Build_WithoutWindow_ReturnsWorkBuffersAfterward() {
            Assume.That(IrocaWindow.FindAnyInstance(), Is.Null, "いろかのウィンドウが開いている");
            var (recipe, cacheFile) = FreshRecipe();
            try {
                PixelProcessor.ReleaseWorkBuffers();
                long before = IrocaNativeMemory.LiveBytes;
                Assert.IsNotNull(Track(RecipeTextureBuilder.Build(recipe, out var f)), f.ToString());
                Assert.IsTrue(WaitForNativeBytes(before), $"作業配列が残った({IrocaNativeMemory.LiveBytes - before} バイト)");
            } finally {
                DeleteCache(cacheFile);
            }
        }

        // シーンのプレビュー(非同期で作る)も同じ。
        [Test]
        public void BuildAsync_WithoutWindow_ReturnsWorkBuffersAfterward() {
            Assume.That(IrocaWindow.FindAnyInstance(), Is.Null, "いろかのウィンドウが開いている");
            var (recipe, cacheFile) = FreshRecipe();
            try {
                PixelProcessor.ReleaseWorkBuffers();
                long before = IrocaNativeMemory.LiveBytes;
                bool called = false;
                Texture2D built = null;
                RecipeTextureBuilder.BuildAsync(recipe, t => { built = t; called = true; });
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!called) {
                    if (sw.ElapsedMilliseconds > 30000) {
                        Assert.Fail("出来上がりが届かない");
                    }
                    PreviewJobMainThread.Drain();
                    System.Threading.Thread.Sleep(2);
                }
                Assert.IsNotNull(Track(built));
                Assert.IsTrue(WaitForNativeBytes(before), $"作業配列が残った({IrocaNativeMemory.LiveBytes - before} バイト)");
            } finally {
                DeleteCache(cacheFile);
            }
        }

        // シーンのプレビューが要らなくなった作りかけ: 取り消したら途中の結果を作らず、キャッシュにも書かず、
        // 計算の数のカウント(作業配列を手放す判断に使う)も元に戻る。
        [Test]
        public void BuildAsync_Cancelled_FinishesWithNothing_WithoutCacheOrLeftoverWork() {
            var (recipe, cacheFile) = FreshRecipe();
            try {
                int running = NativeMemoryLifecycle.RunningWork;
                Texture2D Run(System.Threading.CancellationTokenSource cts, bool startFirst) {
                    bool called = false;
                    Texture2D built = null;
                    RecipeTextureBuilder.BuildAsync(recipe, cts.Token, t => { built = t; called = true; });
                    if (startFirst) {
                        PreviewJobMainThread.Drain();   // 原本を読んで計算を始める
                    }
                    cts.Cancel();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (!called || NativeMemoryLifecycle.RunningWork != running) {
                        if (sw.ElapsedMilliseconds > 30000) {
                            Assert.Fail("取り消した計算が終わらない");
                        }
                        PreviewJobMainThread.Drain();
                        System.Threading.Thread.Sleep(2);
                    }
                    return built;
                }

                using (var cts = new System.Threading.CancellationTokenSource()) {
                    Assert.IsNull(Run(cts, startFirst: false), "計算を始める前に取り消したのに作った");
                }
                using (var cts = new System.Threading.CancellationTokenSource()) {
                    var built = Run(cts, startFirst: true);
                    if (built != null) {
                        Track(built);
                        Assert.Inconclusive("取り消す前に出来上がった(小さい画像で計算が速すぎた)");
                    }
                }
                Assert.AreEqual(running, NativeMemoryLifecycle.RunningWork, "取り消した計算の勘定が戻っていない");
                Assert.IsFalse(File.Exists(cacheFile), "取り消した計算をキャッシュに書いた");
            } finally {
                DeleteCache(cacheFile);
            }
        }

        // ウィンドウを開いている間は手放さない(編集の次の 1 手が作業配列と色の表を作り直さないように。
        // ウィンドウを閉じたときにまとめて返る)。
        [Test]
        public void Build_WithWindowOpen_KeepsWorkBuffers() {
            var (recipe, cacheFile) = FreshRecipe();
            var win = ScriptableObject.CreateInstance<IrocaWindow>();
            try {
                PixelProcessor.ReleaseWorkBuffers();
                long before = IrocaNativeMemory.LiveBytes;
                Assert.IsNotNull(Track(RecipeTextureBuilder.Build(recipe, out var f)), f.ToString());
                Assert.IsFalse(WaitForNativeBytes(before, timeoutMs: 300), "ウィンドウが開いているのに作業配列を手放した");
            } finally {
                Object.DestroyImmediate(win);
                DeleteCache(cacheFile);
            }
        }

        // キャッシュを消す(背景の書き込みが終わってから。先に消すと、後から書かれて残る)。
        private static void DeleteCache(string cacheFile) {
            RecipeTextureBuilder.WaitForCacheWrites();
            if (File.Exists(cacheFile)) {
                File.Delete(cacheFile);
            }
        }

        // キャッシュの無いレシピ(色替えの計算が走る)。
        private (IrocaRecipe recipe, string cacheFile) FreshRecipe() {
            var src = ImportSource(readable: true);
            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            string cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
            DeleteCache(cacheFile);
            return (recipe, cacheFile);
        }

        private static bool WaitForNativeBytes(long atMost, int timeoutMs = 5000)
            => PreviewJobTests.WaitForNativeBytes(atMost, timeoutMs);

        // 元ファイルが取り込み後より大きくても(辺が 8192 以下なら)、元の解像度で色替えしてから取り込み後の寸法へ
        // 縮める(書き出しと同じ解像度で色替えするので、色替えの中身がそろう)。
        [Test]
        public void Build_RecolorsAtSourceResolutionThenShrinks() {
            var like = ImportSource(maxSize: 32);
            Assert.AreEqual(32, like.width, "取り込み時の最大サイズが効いていない(テストの前提)");
            var state = RedToGreenWithInclude();
            var recipe = RecipeStore.Create(like, state, _assets.Folder);
            string key = RecipeTextureBuilder.CacheKey(recipe, like);
            try {
                var built = Track(RecipeTextureBuilder.Build(recipe, out var f1));
                Assert.IsNotNull(built, f1.ToString());
                var full = Bands();
                Assert.IsTrue(SessionRecolor.Apply(full, W, H, state));
                var expected = Track(RecipeTextureBuilder.CreateMatching(full, W, H, like));
                CollectionAssert.AreEqual(expected.GetRawTextureData(), built.GetRawTextureData(),
                    "元の解像度で色替えして縮めたものと違う");
            } finally {
                string file = RecipeTextureBuilder.CachePath(key);
                if (File.Exists(file)) {
                    File.Delete(file);
                }
            }
        }

        private static (bool on, int priority) StreamingOf(Texture2D tex) {
            using (var so = new SerializedObject(tex)) {
                return (so.FindProperty("m_StreamingMipmaps").boolValue,
                        so.FindProperty("m_StreamingMipmapsPriority").intValue);
            }
        }

        // mip streaming は元の取り込み設定をそのまま引き継ぐ(NDMF の CheckMipStreamingPass が見る値)。
        // 元がオフなら元のアバターでも VRChat SDK が止めるので、そこで元を直せば引き継いでオンになる。
        [TestCase(false, 0)]
        [TestCase(true, 3)]
        public void Build_InheritsMipStreamingFromSource(bool sourceStreaming, int sourcePriority) {
            string path = _assets.WritePng("src", Bands(), W, H);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.streamingMipmaps = sourceStreaming;
            imp.streamingMipmapsPriority = sourcePriority;
            imp.SaveAndReimport();
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Assert.Greater(src.mipmapCount, 1, "元にミップが無い(テストの前提)");
            Assert.AreEqual(sourceStreaming, StreamingOf(src).on, "取り込み設定が効いていない(テストの前提)");

            var recipe = RecipeStore.Create(src, RedToGreenWithInclude(), _assets.Folder);
            string cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
            try {
                // 1 回目 = 作りたて、2 回目 = キャッシュから。どちらも同じ設定になる。
                for (int i = 0; i < 2; i++) {
                    var tex = Track(RecipeTextureBuilder.Build(recipe, out var failure));
                    Assert.IsNotNull(tex, failure.ToString());
                    Assert.AreEqual((sourceStreaming, sourcePriority), StreamingOf(tex), i == 0 ? "作りたて" : "キャッシュから");
                }
            } finally {
                DeleteCache(cacheFile);
            }
        }

        // ───────────── マテリアルの差し替え ─────────────

        private sealed class FakeHost : NonDestructiveApplier.IHost {
            public readonly List<(NonDestructiveApplier.Problem, IrocaRecolor, IrocaRecipe, RecipeTextureBuilder.Failure)> Reports
                = new List<(NonDestructiveApplier.Problem, IrocaRecolor, IrocaRecipe, RecipeTextureBuilder.Failure)>();
            public readonly List<Object> Saved = new List<Object>();
            public readonly Dictionary<IrocaRecipe, Texture2D> Textures = new Dictionary<IrocaRecipe, Texture2D>();
            public int Builds;
            public bool Fail;
            // ゾーンがすべて無効のレシピ(作ると NoEnabledZones で null)。
            public readonly HashSet<IrocaRecipe> NoZones = new HashSet<IrocaRecipe>();

            public Texture2D BuildTexture(IrocaRecipe recipe, out RecipeTextureBuilder.Failure failure) {
                Builds++;
                if (NoZones.Contains(recipe)) {
                    failure = RecipeTextureBuilder.Failure.NoEnabledZones;
                    return null;
                }
                failure = Fail ? RecipeTextureBuilder.Failure.SourceUnreadable : RecipeTextureBuilder.Failure.None;
                if (Fail) {
                    return null;
                }
                var t = new Texture2D(2, 2) { name = "recolored:" + recipe.name };
                Textures[recipe] = t;
                return t;
            }
            public void SaveAsset(Object generated) => Saved.Add(generated);

            // 置き換えの登録(元, 置き換え後)と、保存した後に登録したもの(NDMF では参照を引いた後の登録が例外になる)。
            public readonly List<(Object original, Object replacement)> Replaced = new List<(Object, Object)>();
            public readonly List<Object> RegisteredAfterSave = new List<Object>();

            public void RegisterReplaced(Object original, Object replacement) {
                if (Saved.Contains(replacement)) {
                    RegisteredAfterSave.Add(replacement);
                }
                Replaced.Add((original, replacement));
            }
            public void Report(NonDestructiveApplier.Problem p, IrocaRecolor c, IrocaRecipe r, RecipeTextureBuilder.Failure f)
                => Reports.Add((p, c, r, f));

            // アニメーションのマテリアル切り替え(切り替える先の GameObject と、キーフレームのマテリアル)。
            public readonly List<(GameObject target, Material[] keys)> Animated = new List<(GameObject, Material[])>();

            public void RewriteAnimatedMaterials(System.Func<Transform, bool> inScope, System.Func<Material, Material> mapping) {
                foreach (var (target, keys) in Animated) {
                    if (!inScope(target.transform)) {
                        continue;
                    }
                    for (int i = 0; i < keys.Length; i++) {
                        if (keys[i] != null) {
                            keys[i] = mapping(keys[i]);
                        }
                    }
                }
            }
        }

        private Texture2D Tex(string name) => Track(new Texture2D(2, 2) { name = name });

        private Material Mat(string name, Texture tex) {
            var m = Track(new Material(Shader.Find("Standard")) { name = name });
            m.mainTexture = tex;
            return m;
        }

        private GameObject Node(string name, Transform parent, Material mat = null) {
            var go = Track(new GameObject(name));
            go.transform.SetParent(parent, false);
            if (mat != null) {
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            }
            return go;
        }

        private IrocaRecipe Recipe(string name, Texture2D source) {
            var r = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            r.name = name;
            r.sourceTexture = source;
            return r;
        }

        private static IrocaRecolor AddRecolor(GameObject go, IrocaRecipe recipe) {
            var c = go.AddComponent<IrocaRecolor>();
            c.recipes.Add(recipe);
            return c;
        }

        [Test]
        public void Applier_ReplacesOnlyMaterialsInScopeThatUseTheTexture() {
            var src = Tex("src");
            var other = Tex("other");
            var shared = Mat("shared", src);
            var unrelated = Mat("unrelated", other);

            var root = Node("avatar", null);
            var outfit = Node("outfit", root.transform);
            var a = Node("a", outfit.transform, shared);
            var a2 = Node("a2", outfit.transform, shared);
            var b = Node("b", outfit.transform, unrelated);
            var body = Node("body", root.transform, shared);   // 範囲外で同じマテリアル
            var recipe = Recipe("r", src);
            AddRecolor(outfit, recipe);

            var host = new FakeHost();
            int replaced = NonDestructiveApplier.Apply(root, host);

            var aMat = a.GetComponent<Renderer>().sharedMaterial;
            Assert.AreEqual(1, replaced);
            Assert.AreNotSame(shared, aMat, "範囲内のマテリアルが差し替わっていない");
            Assert.AreSame(host.Textures[recipe], aMat.mainTexture);
            Assert.AreSame(aMat, a2.GetComponent<Renderer>().sharedMaterial, "同じマテリアルの複製が共有されていない");
            Assert.AreSame(unrelated, b.GetComponent<Renderer>().sharedMaterial, "元テクスチャを使わないマテリアルまで複製した");
            Assert.AreSame(shared, body.GetComponent<Renderer>().sharedMaterial, "範囲外の Renderer まで差し替えた");
            Assert.AreSame(src, shared.mainTexture, "元のマテリアルを書き換えた");
            Assert.AreEqual(1, host.Builds);
            CollectionAssert.Contains(host.Saved, aMat);
            CollectionAssert.Contains(host.Saved, host.Textures[recipe]);
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true), "コンポーネントが残っている");
            Assert.IsEmpty(host.Reports);
        }

        [Test]
        public void Applier_SameRecipeOnSeparateObjects_SharesOneClone() {
            // 同じレシピを衣装の部位ごとに登録しても、同じマテリアルの複製は 1 つ(別物になると AAO などが
            // 同じマテリアルのスロットをまとめられず、スロットが増える)。
            var src = Tex("src");
            var shared = Mat("shared", src);
            var root = Node("avatar", null);
            var outer = Node("outerwear", root.transform, shared);
            var pants = Node("pants", root.transform, shared);
            var recipe = Recipe("r", src);
            AddRecolor(outer, recipe);
            AddRecolor(pants, recipe);

            var host = new FakeHost();
            int replaced = NonDestructiveApplier.Apply(root, host);

            var outerMat = outer.GetComponent<Renderer>().sharedMaterial;
            Assert.AreNotSame(shared, outerMat, "差し替わっていない");
            Assert.AreSame(outerMat, pants.GetComponent<Renderer>().sharedMaterial, "部位ごとに別の複製になった");
            Assert.AreEqual(1, replaced);
            Assert.AreEqual(1, host.Builds);
            Assert.IsEmpty(host.Reports, "複製を共有した側を「使っていない」と報告した");
        }

        [Test]
        public void Applier_DeeperComponentWinsWhereScopesOverlap() {
            var src = Tex("src");
            var mOuter = Mat("outer", src);
            var mInner = Mat("inner", src);
            var root = Node("avatar", null);
            var outerOnly = Node("outerOnly", root.transform, mOuter);
            var innerGo = Node("innerGroup", root.transform);
            var innerR = Node("innerR", innerGo.transform, mInner);
            var rOuter = Recipe("outer", src);
            var rInner = Recipe("inner", src);
            AddRecolor(root, rOuter);
            AddRecolor(innerGo, rInner);

            var host = new FakeHost();
            NonDestructiveApplier.Apply(root, host);

            Assert.AreSame(host.Textures[rInner], innerR.GetComponent<Renderer>().sharedMaterial.mainTexture,
                "入れ子の内側(近い方)のレシピが使われていない");
            Assert.AreSame(host.Textures[rOuter], outerOnly.GetComponent<Renderer>().sharedMaterial.mainTexture);
            Assert.IsEmpty(host.Reports);
        }

        // 「深い Iroca Recolor が勝つ」は、シーンのプレビューとインスペクタ(PreviewTargeting.Plan.TryFindOwner)と、ビルド(深い順に
        // 当てていく)で作りが違う。3 段の入れ子で、プレビューが調べて得る持ち主のレシピと、ビルドが実際に当てたレシピが、Renderer ごとに
        // 同じことを見る。
        [Test]
        public void Applier_AndThePreview_PickTheSameOwnerForEveryRenderer() {
            var src = Tex("src");
            var root = Node("avatar", null);
            var body = Node("body", root.transform, Mat("body", src));
            var outfit = Node("outfit", root.transform);
            var jacket = Node("jacket", outfit.transform, Mat("jacket", src));
            var accessory = Node("accessory", outfit.transform);
            var charm = Node("charm", accessory.transform, Mat("charm", src));
            var rOuter = Recipe("outer", src);
            var rMid = Recipe("mid", src);
            var rDeep = Recipe("deep", src);
            var components = new[] { AddRecolor(root, rOuter), AddRecolor(outfit, rMid), AddRecolor(accessory, rDeep) };

            // プレビューとインスペクタの側(ビルドはコンポーネントを外すので、先に調べておく)。
            var plan = PreviewTargeting.PlanOf(components);
            var expected = new Dictionary<GameObject, IrocaRecipe>();
            foreach (var go in new[] { body, jacket, charm }) {
                Assert.IsTrue(plan.TryResolve(go.transform, src, out var replacement), go.name);
                Assert.IsTrue(plan.TryFindOwner(go.transform, src, out var owner), go.name);
                Assert.AreSame(owner.recipe, replacement.recipe, go.name);
                expected[go] = replacement.recipe;
            }
            Assert.AreSame(rOuter, expected[body]);
            Assert.AreSame(rMid, expected[jacket]);
            Assert.AreSame(rDeep, expected[charm], "いちばん深い部品のレシピが持ち主になっていない");

            var host = new FakeHost();
            NonDestructiveApplier.Apply(root, host);
            foreach (var kv in expected) {
                Assert.AreSame(host.Textures[kv.Value], kv.Key.GetComponent<Renderer>().sharedMaterial.mainTexture,
                    kv.Key.name + ": ビルドが当てたレシピが、プレビューの持ち主と違う");
            }
        }

        // 内側のレシピのゾーンがすべて無効なら、その範囲は元の色のまま(外側の色で塗らない)。シーンのプレビュー
        // (いちばん深い持ち主を調べ、作れないので元の色)とインスペクタ(何も色替えしない)と同じ意味。
        [Test]
        public void Applier_InnerRecipeWithNoEnabledZones_KeepsItsScopeOriginal() {
            var src = Tex("src");
            var shared = Mat("shared", src);
            var root = Node("avatar", null);
            var hair = Node("hair", root.transform, shared);
            var accessory = Node("accessory", root.transform);
            var accessoryMesh = Node("accessoryMesh", accessory.transform, shared);
            var rOuter = Recipe("outer", src);
            var rInner = Recipe("inner", src);
            AddRecolor(root, rOuter);
            AddRecolor(accessory, rInner);

            var host = new FakeHost();
            host.NoZones.Add(rInner);
            NonDestructiveApplier.Apply(root, host);

            Assert.AreSame(host.Textures[rOuter], hair.GetComponent<Renderer>().sharedMaterial.mainTexture, "外側の範囲が色替えされていない");
            Assert.AreSame(shared, accessoryMesh.GetComponent<Renderer>().sharedMaterial, "内側(ゾーンがすべて無効)の範囲を外側の色で塗った");
            Assert.IsEmpty(host.Reports, "色替えを外しているだけなのに報告した");
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true));
        }

        // 1 つのコンポーネントに同じテクスチャのレシピが 2 つあり、先頭のゾーンがすべて無効なら、後ろのレシピも使われない
        // (インスペクタは「上のものしか使われない」、プレビューは先頭を使う)。
        [Test]
        public void Applier_SameTextureTwice_FirstHasNoEnabledZones_SecondDoesNotApply() {
            var src = Tex("src");
            var m = Mat("m", src);
            var root = Node("avatar", null);
            var r = Node("r", root.transform, m);
            var first = Recipe("first", src);
            var second = Recipe("second", src);
            var c = root.AddComponent<IrocaRecolor>();
            c.recipes.Add(first);
            c.recipes.Add(second);

            var host = new FakeHost();
            host.NoZones.Add(first);
            NonDestructiveApplier.Apply(root, host);

            Assert.AreSame(m, r.GetComponent<Renderer>().sharedMaterial, "先頭がすべて無効なのに後ろのレシピで塗った");
            CollectionAssert.AreEquivalent(new[] { (NonDestructiveApplier.Problem.TextureNotUsedInScope, second) },
                host.Reports.ConvertAll(x => (x.Item1, x.Item3)), "後ろのレシピは使われない(重複と同じ扱い)");
        }

        // 1 段目と 2 段目の間に、内側の範囲へ元テクスチャのマテリアルが足されても元の色のまま。全部無効のレシピは作り直さない。
        [Test]
        public void Applier_TwoStages_MaterialAddedInsideAnOptedOutScope_StaysOriginal() {
            var src = Tex("src");
            var shared = Mat("shared", src);
            var root = Node("avatar", null);
            var hair = Node("hair", root.transform, shared);
            var accessory = Node("accessory", root.transform);
            Node("accessoryMesh", accessory.transform, shared);
            var later = Node("later", accessory.transform, Mat("plain", Tex("plain")));
            var rOuter = Recipe("outer", src);
            var rInner = Recipe("inner", src);
            AddRecolor(root, rOuter);
            AddRecolor(accessory, rInner);

            var host = new FakeHost();
            host.NoZones.Add(rInner);
            var state = new NonDestructiveApplier.BuildState();
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.First);
            int builds = host.Builds;

            // 間に動くツールが、内側の範囲へ元のマテリアルを入れる。
            later.GetComponent<Renderer>().sharedMaterial = shared;
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.Late);

            Assert.AreSame(shared, later.GetComponent<Renderer>().sharedMaterial, "2 段目で内側の範囲を外側の色で塗った");
            Assert.AreSame(host.Textures[rOuter], hair.GetComponent<Renderer>().sharedMaterial.mainTexture);
            Assert.AreEqual(builds, host.Builds, "ゾーンがすべて無効と分かっているレシピを 2 段目で作り直した");
            Assert.IsEmpty(host.Reports);
        }

        // アニメーションで内側の Renderer に切り替わるマテリアルも元の色のまま(外側の範囲のアニメーションは色替えする)。
        [Test]
        public void Applier_MaterialSwitchedByAnimationInsideAnOptedOutScope_StaysOriginal() {
            var src = Tex("src");
            var shared = Mat("shared", src);
            var alt = Mat("alt", src);
            var plain = Mat("plain", Tex("plain"));
            var root = Node("avatar", null);
            var hair = Node("hair", root.transform, shared);
            var accessory = Node("accessory", root.transform);
            var accessoryMesh = Node("accessoryMesh", accessory.transform, plain);
            var rOuter = Recipe("outer", src);
            var rInner = Recipe("inner", src);
            AddRecolor(root, rOuter);
            AddRecolor(accessory, rInner);

            var host = new FakeHost();
            host.NoZones.Add(rInner);
            var innerKeys = new[] { alt };
            var outerKeys = new[] { alt };
            host.Animated.Add((accessoryMesh, innerKeys));
            host.Animated.Add((hair, outerKeys));
            NonDestructiveApplier.Apply(root, host);

            Assert.AreSame(alt, innerKeys[0], "内側(ゾーンがすべて無効)の範囲のアニメーションを外側の色で塗った");
            Assert.AreNotSame(alt, outerKeys[0], "外側の範囲のアニメーションが色替えされていない");
            Assert.AreSame(host.Textures[rOuter], outerKeys[0].mainTexture);
            Assert.IsEmpty(host.Reports);
        }

        [Test]
        public void Applier_ReportsProblemsAndStillRemovesComponents() {
            var src = Tex("src");
            var m = Mat("m", src);
            var root = Node("avatar", null);
            var noRecipe = Node("noRecipe", root.transform);
            AddRecolor(noRecipe, null);
            var notUsed = Node("notUsed", root.transform);
            Node("child", notUsed.transform, Mat("other", Tex("other")));
            AddRecolor(notUsed, Recipe("r", src));
            var failing = Node("failing", root.transform);
            var r = Node("r", failing.transform, m);
            AddRecolor(failing, Recipe("f", src));

            var host = new FakeHost { Fail = true };
            NonDestructiveApplier.Apply(root, host);

            var kinds = host.Reports.ConvertAll(x => x.Item1);
            CollectionAssert.AreEquivalent(new[] {
                NonDestructiveApplier.Problem.MissingRecipe,
                NonDestructiveApplier.Problem.TextureNotUsedInScope,
                NonDestructiveApplier.Problem.BuildFailed,
            }, kinds);
            Assert.AreSame(m, r.GetComponent<Renderer>().sharedMaterial, "失敗したのにマテリアルを差し替えた");
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true), "失敗時にコンポーネントが残っている");
        }

        [Test]
        public void Applier_OneComponentRecolorsSeveralTextures() {
            var texA = Tex("a");
            var texB = Tex("b");
            var both = Mat("both", texA);
            both.SetTexture("_EmissionMap", texB);
            var onlyB = Mat("onlyB", texB);
            var root = Node("avatar", null);
            var x = Node("x", root.transform, both);
            var y = Node("y", root.transform, onlyB);
            var rA = Recipe("rA", texA);
            var rB = Recipe("rB", texB);
            var c = root.AddComponent<IrocaRecolor>();
            c.recipes.Add(rA);
            c.recipes.Add(rB);

            var host = new FakeHost();
            NonDestructiveApplier.Apply(root, host);

            var xMat = x.GetComponent<Renderer>().sharedMaterial;
            Assert.AreSame(host.Textures[rA], xMat.mainTexture, "1 つ目のレシピが効いていない");
            Assert.AreSame(host.Textures[rB], xMat.GetTexture("_EmissionMap"), "同じマテリアルの 2 つ目のテクスチャが効いていない");
            Assert.AreSame(host.Textures[rB], y.GetComponent<Renderer>().sharedMaterial.mainTexture);
            Assert.AreSame(texA, both.mainTexture, "元のマテリアルを書き換えた");
            Assert.IsEmpty(host.Reports);
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true));
        }

        [Test]
        public void Applier_MaterialsSwitchedByAnimationAreRecoloredInScope() {
            var src = Tex("src");
            var plain = Mat("plain", Tex("plain"));
            var alt = Mat("alt", src);           // トグルで切り替える先(既定では使っていない)
            var shared = Mat("shared", src);     // 既定でもアニメーションでも使う
            var root = Node("avatar", null);
            var outfit = Node("outfit", root.transform);
            var mesh = Node("mesh", outfit.transform, plain);
            var other = Node("other", outfit.transform, shared);
            var body = Node("body", root.transform, plain);   // 範囲外
            var recipe = Recipe("r", src);
            AddRecolor(outfit, recipe);

            var host = new FakeHost();
            var meshKeys = new[] { plain, alt, shared };
            var bodyKeys = new[] { alt };
            host.Animated.Add((mesh, meshKeys));
            host.Animated.Add((body, bodyKeys));
            NonDestructiveApplier.Apply(root, host);

            var recolored = host.Textures[recipe];
            Assert.AreSame(plain, meshKeys[0], "元テクスチャを使わないマテリアルまで差し替えた");
            Assert.AreNotSame(alt, meshKeys[1], "アニメーションで切り替わるマテリアルが差し替わっていない");
            Assert.AreSame(recolored, meshKeys[1].mainTexture);
            Assert.AreSame(other.GetComponent<Renderer>().sharedMaterial, meshKeys[2],
                "既定とアニメーションで同じマテリアルなら同じ複製を使う");
            Assert.AreSame(alt, bodyKeys[0], "範囲外の Renderer へのアニメーションまで差し替えた");
            Assert.AreSame(src, alt.mainTexture, "元のマテリアルを書き換えた");
            Assert.AreEqual(1, host.Builds);
            Assert.IsEmpty(host.Reports);
        }

        [Test]
        public void Applier_TextureUsedOnlyByAnimation_IsNotReportedAsUnused_AndDeeperWins() {
            var src = Tex("src");
            var alt = Mat("alt", src);
            var root = Node("avatar", null);
            var inner = Node("inner", root.transform);
            var mesh = Node("mesh", inner.transform, Mat("plain", Tex("plain")));
            var outerRecipe = Recipe("outer", src);
            var innerRecipe = Recipe("inner", src);
            AddRecolor(root, outerRecipe);
            AddRecolor(inner, innerRecipe);

            var host = new FakeHost();
            var keys = new[] { alt };
            host.Animated.Add((mesh, keys));
            NonDestructiveApplier.Apply(root, host);

            Assert.AreSame(host.Textures[innerRecipe], keys[0].mainTexture, "アニメーションでも近い(深い)コンポーネントが勝つ");
            CollectionAssert.AreEquivalent(new[] {
                (NonDestructiveApplier.Problem.TextureNotUsedInScope, outerRecipe),   // 内側が差し替え済み
            }, host.Reports.ConvertAll(x => (x.Item1, x.Item3)),
                "アニメーションでだけ使うテクスチャを「使っていない」と報告した");
        }

        [Test]
        public void Applier_TwoStages_RecolorMaterialsAddedInBetween_WithOneTexture() {
            // VRCFury のように 1 段目(NDMF の Transforming)と 2 段目(最適化段)の間に動くツールが、
            // トグルなどで元のマテリアルを入れ直す場合。
            var src = Tex("src");
            var shared = Mat("shared", src);
            var root = Node("avatar", null);
            var outfit = Node("outfit", root.transform);
            var mesh = Node("mesh", outfit.transform, shared);
            var later = Node("later", outfit.transform, Mat("plain", Tex("plain")));
            var recipe = Recipe("r", src);
            AddRecolor(outfit, recipe);
            var empty = Node("empty", root.transform);
            empty.AddComponent<IrocaRecolor>();

            var host = new FakeHost();
            var state = new NonDestructiveApplier.BuildState();
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.First);
            var first = mesh.GetComponent<Renderer>().sharedMaterial;
            Assert.AreSame(host.Textures[recipe], first.mainTexture);
            Assert.IsNotEmpty(root.GetComponentsInChildren<IrocaRecolor>(true), "1 段目でコンポーネントを外した(2 段目が範囲を知れない)");

            // 間に動くツールが、元のマテリアルを既定とアニメーションで入れ直す。
            later.GetComponent<Renderer>().sharedMaterial = shared;
            var keys = new[] { shared };
            host.Animated.Add((later, keys));
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.Late);

            Assert.AreSame(first, later.GetComponent<Renderer>().sharedMaterial, "2 段目で入った元のマテリアルが 1 段目と同じ複製にならない");
            Assert.AreSame(first, keys[0], "2 段目で入ったアニメーションのマテリアルが差し替わっていない");
            Assert.AreEqual(1, host.Builds, "色替え済みテクスチャを 2 段目で作り直した(同じテクスチャが 2 枚入る)");
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true), "2 段目でコンポーネントが外れていない");
            CollectionAssert.AreEquivalent(new[] { NonDestructiveApplier.Problem.MissingRecipe },
                host.Reports.ConvertAll(x => x.Item1), "設定の問題は 1 回だけ報告する");
        }

        [Test]
        public void Applier_TwoStages_UnusedIsDecidedAtTheEnd() {
            // 1 段目では使われず、間に動くツールが入れたマテリアルでだけ使われるテクスチャ。
            var src = Tex("src");
            var root = Node("avatar", null);
            var mesh = Node("mesh", root.transform, Mat("plain", Tex("plain")));
            var used = Recipe("used", src);
            var unused = Recipe("unused", Tex("never"));
            var c = root.AddComponent<IrocaRecolor>();
            c.recipes.Add(used);
            c.recipes.Add(unused);

            var host = new FakeHost();
            var state = new NonDestructiveApplier.BuildState();
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.First);
            Assert.IsEmpty(host.Reports, "1 段目で「使っていない」と決めつけた");

            mesh.GetComponent<Renderer>().sharedMaterial = Mat("toggled", src);
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.Late);
            Assert.AreSame(host.Textures[used], mesh.GetComponent<Renderer>().sharedMaterial.mainTexture);
            CollectionAssert.AreEquivalent(new[] { (NonDestructiveApplier.Problem.TextureNotUsedInScope, unused) },
                host.Reports.ConvertAll(x => (x.Item1, x.Item3)));
        }

        [Test]
        public void Applier_SameTextureTwiceInOneComponent_FirstWins_AndEmptyListIsReported() {
            var src = Tex("src");
            var root = Node("avatar", null);
            var r = Node("r", root.transform, Mat("m", src));
            var first = Recipe("first", src);
            var second = Recipe("second", src);
            var c = root.AddComponent<IrocaRecolor>();
            c.recipes.Add(first);
            c.recipes.Add(second);
            var empty = Node("empty", root.transform);
            empty.AddComponent<IrocaRecolor>();

            var host = new FakeHost();
            NonDestructiveApplier.Apply(root, host);

            Assert.AreSame(host.Textures[first], r.GetComponent<Renderer>().sharedMaterial.mainTexture,
                "同じテクスチャは先のレシピが勝つ(並び順が優先順)");
            CollectionAssert.AreEquivalent(new[] {
                (NonDestructiveApplier.Problem.TextureNotUsedInScope, second),   // 先のレシピが差し替え済み
                (NonDestructiveApplier.Problem.MissingRecipe, (IrocaRecipe)null), // レシピの無いコンポーネント
            }, host.Reports.ConvertAll(x => (x.Item1, x.Item3)));
        }

        [Test]
        public void Applier_RegistersTheRecoloredTextureAsTheSource_OnceAndBeforeSaving() {
            // TexTransTool の TextureBlender などは、指定された元テクスチャと「置き換え前が同じもの」を探す。
            // 色替え済みテクスチャを元テクスチャの置き換えとして登録しないと、見つけられずに何も知らせず何もしない。
            var src = Tex("src");
            var shared = Mat("shared", src);
            var root = Node("avatar", null);
            Node("mesh", root.transform, shared);
            var later = Node("later", root.transform, Mat("plain", Tex("plain")));
            var recipe = Recipe("r", src);
            AddRecolor(root, recipe);

            var host = new FakeHost();
            var state = new NonDestructiveApplier.BuildState();
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.First);
            later.GetComponent<Renderer>().sharedMaterial = shared;   // 2 段目で同じテクスチャを使い回す
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.Late);

            var recolored = host.Textures[recipe];
            var textures = host.Replaced.FindAll(x => x.replacement is Texture);
            Assert.AreEqual(1, textures.Count, "色替え済みテクスチャを 2 回登録した(NDMF は 2 回目で例外を出す)");
            Assert.AreSame(src, textures[0].original);
            Assert.AreSame(recolored, textures[0].replacement);
            CollectionAssert.DoesNotContain(host.RegisteredAfterSave, recolored, "保存した後に登録した");
        }

        [Test]
        public void Applier_RendererMovedOutOfScopeDuringTheBuild_IsStillRecolored() {
            // Modular Avatar の Merge Armature・Bone Proxy や VRCFury の Armature Link は、衣装の骨の下の小物を
            // アバター本体の骨の下へ移す。範囲は移す前(Resolving 段で記録)の親子関係で決める。
            var src = Tex("src");
            var shared = Mat("shared", src);
            var root = Node("avatar", null);
            var bone = Node("Hips", root.transform);
            var body = Node("body", root.transform, shared);   // 範囲外(本体)
            var outfit = Node("outfit", root.transform);
            var outfitBone = Node("Hips", outfit.transform);
            var accessory = Node("accessory", outfitBone.transform, shared);
            var toggled = Node("toggled", outfitBone.transform, Mat("plain", Tex("plain")));
            var recipe = Recipe("r", src);
            AddRecolor(outfit, recipe);

            var host = new FakeHost();
            var state = new NonDestructiveApplier.BuildState();
            NonDestructiveApplier.RecordScopes(root, state);
            // 骨の統合: 衣装の骨の下の小物が本体の骨の下へ移る。
            accessory.transform.SetParent(bone.transform, true);
            toggled.transform.SetParent(bone.transform, true);
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.First);

            var recolored = accessory.GetComponent<Renderer>().sharedMaterial;
            Assert.AreNotSame(shared, recolored, "骨の下へ移された小物が色替えされていない");
            Assert.AreSame(host.Textures[recipe], recolored.mainTexture);
            Assert.AreSame(shared, body.GetComponent<Renderer>().sharedMaterial, "範囲外(本体)まで色替えした");

            // 1 段目と 2 段目の間のツールが、移した小物のトグル(アニメーション)で元のマテリアルを入れる。
            var keys = new[] { shared };
            host.Animated.Add((toggled, keys));
            var bodyKeys = new[] { shared };
            host.Animated.Add((body, bodyKeys));
            NonDestructiveApplier.Apply(root, host, state, NonDestructiveApplier.Stage.Late);
            Assert.AreSame(recolored, keys[0], "移した小物を切り替えるアニメーションが色替えされていない");
            Assert.AreSame(shared, bodyKeys[0], "範囲外(本体)のアニメーションまで書き換えた");
            Assert.IsFalse(host.Reports.Exists(x => x.Item1 == NonDestructiveApplier.Problem.TextureNotUsedInScope),
                "移した小物で使っているのに「使っていない」と報告した");
        }

        [Test]
        public void CreateMatching_UncompressedRgbImport_StaysRgb24() {
            // 圧縮なしで取り込んだアルファの無い画像(RGB24)を、色替え後も同じ形式にそろえる
            // (RGBA32 にするとアップロードの大きさが 1.33 倍になる)。
            string path = _assets.WritePng("rgb", Bands(), W, H);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.alphaSource = TextureImporterAlphaSource.None;
            imp.SaveAndReimport();
            var like = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (like.format != TextureFormat.RGB24) {
                Assert.Ignore($"取り込みが RGB24 にならない({like.format})");
            }

            var px = Bands();
            var tex = Track(RecipeTextureBuilder.CreateMatching(px, W, H, like));
            Assert.AreEqual(TextureFormat.RGB24, tex.format, "非圧縮の形式が取り込みと違う");
            Assert.AreEqual(like.mipmapCount, tex.mipmapCount);
            Assert.AreEqual(GraphicsFormatUtility.IsSRGBFormat(like.graphicsFormat),
                GraphicsFormatUtility.IsSRGBFormat(tex.graphicsFormat), "色空間(sRGB)が取り込みと違う");
            var got = tex.GetPixels32();
            for (int i = 0; i < px.Length; i++) {
                if (got[i].r != px[i].r || got[i].g != px[i].g || got[i].b != px[i].b) {
                    Assert.Fail($"画素 {i} が変わった: {px[i]} → {got[i]}");
                }
            }
            var mip1 = tex.GetPixels32(1);
            Assert.AreEqual((W / 2) * (H / 2), mip1.Length);
            Assert.AreNotEqual(new Color32(0, 0, 0, 0), mip1[0], "ミップの中身を写していない");
        }

        [Test]
        public void CreateMatching_FollowsTheAlphaSourceOfAPng() {
            // 原本の PNG はファイルから直接読む(取り込み設定を通らない)ので、アルファは PNG のまま届く。差し替える
            // テクスチャのアルファは取り込みの Alpha Source にそろえる(None = 不透明、From Gray Scale = RGB の平均)。
            var px = Bands();
            for (int i = 0; i < px.Length; i++) {
                px[i].a = (byte)(i % 3 == 0 ? 0 : 128);
            }
            string path = _assets.WritePng("alpha", px, W, H, readable: true);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);

            // From Gray Scale: Unity が取り込んだアルファと同じ(丸めの違いは 2 まで許す)。
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.alphaSource = TextureImporterAlphaSource.FromGrayScale;
            imp.SaveAndReimport();
            var like = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var imported = like.GetPixels32();
            var gray = Track(RecipeTextureBuilder.CreateMatching(px, W, H, like)).GetPixels32();
            for (int i = 0; i < px.Length; i++) {
                if (System.Math.Abs(gray[i].a - imported[i].a) > 2) {
                    Assert.Fail($"画素 {i}: From Gray Scale のアルファが取り込みと違う: {gray[i].a} (取り込み {imported[i].a})");
                }
            }

            // None: アルファを残す圧縮(BC7 など)でも不透明になる。
            imp.textureCompression = TextureImporterCompression.CompressedHQ;
            imp.alphaSource = TextureImporterAlphaSource.None;
            imp.SaveAndReimport();
            like = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var none = Track(RecipeTextureBuilder.CreateMatching(px, W, H, like));
            Assert.AreEqual(like.format, none.format);
            foreach (var c in none.GetPixels32()) {
                if (c.a < 250) {
                    Assert.Fail($"Alpha Source が None なのに透けている: {c}");
                }
            }
        }
    }
}
