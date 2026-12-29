// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Iroca.EditorTests {
    /// <summary>
    /// シーン上のアバターへのプレビューのうち、NDMF に依存しない部分。
    /// <list type="bullet">
    /// <item>どこに何を映すかの規則(<see cref="PreviewTargeting"/>)</item>
    /// <item>ウィンドウの結果を受け取って RenderTexture に書く受け渡し口(<see cref="LivePreview"/>)</item>
    /// <item>登録済みレシピの出来上がりの貸し借り(<see cref="RecipePreviewTextures"/>)</item>
    /// </list>
    /// NDMF を通した結合は <c>NdmfPreviewFilterTests</c>(NDMF があるホストでだけコンパイル)。
    /// </summary>
    public class LivePreviewTests {
        // 編集中のテクスチャが消えたら、シーンのプレビューの画素と RenderTexture を手放す。
        [Test]
        public void DestroyedSource_IsReleased() {
            var tex = new Texture2D(2, 2);
            LivePreview.SetTarget(tex, null);
            TestAssets.PushLive(tex, new Color32[4], 2, 2);
            int before = LivePreview.SlotCount;
            Assert.Greater(before, 0, "テストの前提: スロットがある");
            Object.DestroyImmediate(tex);

            LivePreview.PurgeDestroyedSources();
            Assert.AreEqual(before - 1, LivePreview.SlotCount, "消えたテクスチャの画素が残っている");
            Assert.IsNull(LivePreview.Current);
        }

        private readonly List<Object> _created = new List<Object>();
        private LivePreview.Target _savedTarget;

        [SetUp]
        public void SetUp() {
            // 開いているいろかウィンドウの編集対象を壊さない(終わったら戻す)。
            _savedTarget = LivePreview.Current;
            LivePreview.SetTarget(null, null);
        }

        [TearDown]
        public void TearDown() {
            LivePreview.SetTarget(_savedTarget?.source, _savedTarget?.boundRecipe, _savedTarget?.pendingShadowMatch);
            foreach (var o in _created) {
                if (o != null) {
                    Object.DestroyImmediate(o);
                }
            }
            _created.Clear();
        }

        private T Track<T>(T o) where T : Object { _created.Add(o); return o; }

        // 中身は青で埋める(作ったままの Texture2D は中身が不定で、赤の判定がぶれる)。
        private Texture2D Tex(string name, int size = 8) {
            var t = Track(new Texture2D(size, size, TextureFormat.RGBA32, false, false) { name = name });
            t.SetPixels32(TestAssets.Solid(size, size, new Color32(0, 0, 255, 255)));
            t.Apply();
            return t;
        }

        private IrocaRecipe Recipe(Texture2D source) {
            var r = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            r.sourceTexture = source;
            return r;
        }

        private GameObject Go(string name, GameObject parent = null) {
            var go = Track(new GameObject(name));
            if (parent != null) {
                go.transform.SetParent(parent.transform, false);
            }
            return go;
        }

        private static PreviewTargeting.Registered Reg(GameObject owner, IrocaRecipe recipe)
            => new PreviewTargeting.Registered(owner, recipe, recipe.sourceTexture);

        // ───────────── 規則 ─────────────

        [Test]
        public void Targeting_UnregisteredTexture_ShowsLiveEverywhereItIsUsed() {
            var tex = Tex("t");
            var avatarA = Go("A");
            var avatarB = Go("B");
            var meshB = Go("mesh", avatarB);

            var plan = new PreviewTargeting.Plan(new PreviewTargeting.Registered[0], new LivePreview.Target(tex, null));
            Assert.IsFalse(plan.IsEmpty);
            Assert.IsTrue(plan.TryResolve(avatarA.transform, tex, out var a));
            Assert.IsTrue(a.IsLive);
            Assert.IsTrue(plan.TryResolve(meshB.transform, tex, out var b), "登録前は、そのテクスチャを使うすべての Renderer に映す");
            Assert.IsTrue(b.IsLive);
            Assert.IsFalse(plan.TryResolve(meshB.transform, Tex("other"), out _), "編集していないテクスチャは差し替えない");
        }

        [Test]
        public void Targeting_RegisteredTexture_FollowsTheComponentScope() {
            var tex = Tex("t");
            var recipe = Recipe(tex);
            var avatar = Go("avatar");
            var inside = Go("inside", avatar);
            var outside = Go("outside");

            // ウィンドウがこのレシピを編集中 → 範囲内はライブ、範囲外はビルドでも変わらないので映さない。
            var bound = new PreviewTargeting.Plan(new[] { Reg(avatar, recipe) }, new LivePreview.Target(tex, recipe));
            Assert.IsTrue(bound.TryResolve(inside.transform, tex, out var live));
            Assert.IsTrue(live.IsLive);
            Assert.IsFalse(bound.TryResolve(outside.transform, tex, out _), "登録済みのテクスチャは範囲外に映さない");

            // ウィンドウが別のもの(結び付いていない)を編集中 → 範囲内はレシピの出来上がり。
            var unbound = new PreviewTargeting.Plan(new[] { Reg(avatar, recipe) }, new LivePreview.Target(tex, null));
            Assert.IsTrue(unbound.TryResolve(inside.transform, tex, out var fromRecipe));
            Assert.IsFalse(fromRecipe.IsLive);
            Assert.AreSame(recipe, fromRecipe.recipe);

            // ウィンドウを閉じた → レシピの出来上がり。
            var closed = new PreviewTargeting.Plan(new[] { Reg(avatar, recipe) }, null);
            Assert.IsTrue(closed.TryResolve(inside.transform, tex, out var stillRecipe));
            Assert.AreSame(recipe, stillRecipe.recipe);
            Assert.IsFalse(closed.TryResolve(outside.transform, tex, out _));
        }

        [Test]
        public void Targeting_NestedComponents_DeeperWinsLikeTheBuild() {
            var tex = Tex("t");
            var outerRecipe = Recipe(tex);
            var innerRecipe = Recipe(tex);
            var avatar = Go("avatar");
            var outfit = Go("outfit", avatar);
            var mesh = Go("mesh", outfit);
            var body = Go("body", avatar);

            var plan = new PreviewTargeting.Plan(new[] { Reg(avatar, outerRecipe), Reg(outfit, innerRecipe) }, null);
            Assert.IsTrue(plan.TryResolve(mesh.transform, tex, out var r1));
            Assert.AreSame(innerRecipe, r1.recipe, "近い(深い)コンポーネントが勝つ");
            Assert.IsTrue(plan.TryResolve(body.transform, tex, out var r2));
            Assert.AreSame(outerRecipe, r2.recipe);

            // 外側のレシピを編集中なら、外側の範囲だけライブ(内側は内側のレシピのまま)。
            var editingOuter = new PreviewTargeting.Plan(new[] { Reg(avatar, outerRecipe), Reg(outfit, innerRecipe) },
                new LivePreview.Target(tex, outerRecipe));
            Assert.IsTrue(editingOuter.TryResolve(body.transform, tex, out var r3));
            Assert.IsTrue(r3.IsLive);
            Assert.IsTrue(editingOuter.TryResolve(mesh.transform, tex, out var r4));
            Assert.AreSame(innerRecipe, r4.recipe);
        }

        // 登録前にウィンドウが保留している「影の色を合わせる」マテリアルは、持ち主のいないライブの差し替えに付く(シーンのプレビューで
        // 影の色が合う)。登録済みのテクスチャでは使わない(設定はコンポーネントのもの)。
        [Test]
        public void Targeting_PendingShadowMatch_AppliesToTheLiveReplacementBeforeRegistration() {
            var tex = Tex("t");
            var avatar = Go("avatar");
            var matched = Track(new Material(Shader.Find("Standard")));
            var other = Track(new Material(Shader.Find("Standard")));

            var plan = new PreviewTargeting.Plan(new PreviewTargeting.Registered[0],
                new LivePreview.Target(tex, null, new[] { matched }));
            Assert.IsTrue(plan.TryResolve(avatar.transform, tex, out var live));
            Assert.IsTrue(live.IsLive);
            Assert.IsTrue(live.MatchesShadow(matched), "保留したマテリアルの影の色がライブで合わない");
            Assert.IsFalse(live.MatchesShadow(other), "保留していないマテリアルまで合わせた");
            Assert.IsTrue(plan.RoutesFor(avatar.transform, usesLive: true).TryGet(tex, out var routed));
            Assert.IsTrue(routed.MatchesShadow(matched), "NDMF のグループに持たせる差し替え先に保留が載っていない");

            // 登録済みなら保留は使わない(コンポーネントの設定だけ)。
            var recipe = Recipe(tex);
            var registered = new PreviewTargeting.Plan(new[] { Reg(avatar, recipe) },
                new LivePreview.Target(tex, recipe, new[] { matched }));
            Assert.IsTrue(registered.TryResolve(avatar.transform, tex, out var owned));
            Assert.IsTrue(owned.IsLive);
            Assert.IsFalse(owned.MatchesShadow(matched), "登録済みなのに窓の保留を使った");
        }

        // 保留が変わったら知らせる(NDMF が対象を選び直し、影の色を合わせる複製を作り直す)。同じ中身なら知らせない。
        [Test]
        public void LivePreview_PendingShadowMatchChangesAreAnnounced() {
            var tex = Tex("t");
            var m = Track(new Material(Shader.Find("Standard")));
            int fired = 0;
            void OnChanged() => fired++;
            LivePreview.TargetChanged += OnChanged;
            try {
                LivePreview.SetTarget(tex, null);
                LivePreview.SetTarget(tex, null, new Material[0]);
                Assert.AreEqual(1, fired, "空の保留は保留なしと同じ");
                LivePreview.SetTarget(tex, null, new[] { m });
                Assert.AreEqual(2, fired, "保留が増えたのに知らせない");
                LivePreview.SetTarget(tex, null, new[] { m });
                Assert.AreEqual(2, fired, "同じ中身の別の配列で知らせた(ウィンドウは毎フレーム呼ぶ)");
                CollectionAssert.AreEqual(new[] { m }, LivePreview.Current.pendingShadowMatch);
                LivePreview.SetTarget(tex, null);
                Assert.AreEqual(3, fired, "保留が空になったのに知らせない");
            } finally {
                LivePreview.TargetChanged -= OnChanged;
            }
        }

        [Test]
        public void Targeting_OnlyTheRecipesOwnTextureIsReplaced() {
            var main = Tex("main");
            var emission = Tex("emission");
            var avatar = Go("avatar");
            var plan = new PreviewTargeting.Plan(new[] { Reg(avatar, Recipe(main)) }, null);
            Assert.IsTrue(plan.IsCandidate(main));
            Assert.IsFalse(plan.IsCandidate(emission));
            Assert.IsFalse(plan.TryResolve(avatar.transform, emission, out _));
            Assert.IsTrue(new PreviewTargeting.Plan(new PreviewTargeting.Registered[0], null).IsEmpty);
        }

        // ───────────── 受け渡し口 ─────────────

        [Test]
        public void LivePreview_TargetChangesAreAnnouncedOnce() {
            var tex = Tex("t");
            var recipe = Recipe(tex);
            int fired = 0;
            void OnChanged() => fired++;
            LivePreview.TargetChanged += OnChanged;
            try {
                LivePreview.SetTarget(tex, null);
                LivePreview.SetTarget(tex, null);
                Assert.AreEqual(1, fired, "同じ値で呼び直しても知らせない(ウィンドウは毎フレーム呼ぶ)");
                LivePreview.SetTarget(tex, recipe);
                Assert.AreEqual(2, fired, "レシピの結び付きが変わったら知らせる");
                LivePreview.SetTarget(null, recipe);
                Assert.IsNull(LivePreview.Current);
                Assert.AreEqual(3, fired);
            } finally {
                LivePreview.TargetChanged -= OnChanged;
            }
        }

        [Test]
        public void LivePreview_LendsOneTextureSizedLikeTheImportedSource() {
            var tex = Tex("t", 16);
            LivePreview.SetTarget(tex, null);
            var a = LivePreview.Acquire(tex);
            var b = LivePreview.Acquire(tex);
            Assert.AreSame(a, b, "同じ元テクスチャは 1 枚を共有する");
            Assert.AreEqual((16, 16), (a.width, a.height));
            Assert.AreEqual(2, LivePreview.RefCount(tex));
            LivePreview.Release(tex);
            LivePreview.Release(tex);
            Assert.AreEqual(0, LivePreview.RefCount(tex));
            Assert.IsTrue(a == null, "借り手がいなくなったら GPU 側を捨てる");
        }

        [Test]
        public void LivePreview_IgnoresResultsForATextureNoLongerBeingEdited() {
            var edited = Tex("edited");
            var previous = Tex("previous");
            LivePreview.SetTarget(edited, null);
            var rt = LivePreview.Acquire(previous);   // 前のテクスチャの借り手がまだ残っている
            try {
                // 切り替え直後に届いた前のテクスチャの結果は書かない(画素が無いので元の見た目のまま)。
                TestAssets.PushLive(previous, TestAssets.Solid(8, 8, new Color32(255, 0, 0, 255)), 8, 8);
                AssertPixelsIfGpu(rt, previous, expectRed: false);
            } finally {
                LivePreview.Release(previous);
            }
        }

        [Test]
        public void LivePreview_WritesPushedPixelsAndLaterResultsReplaceThem() {
            var tex = Tex("t");
            LivePreview.SetTarget(tex, null);
            // 借り手が現れる前に届いた結果も、借りたときに書かれる。
            TestAssets.PushLive(tex, TestAssets.Solid(8, 8, new Color32(255, 0, 0, 255)), 8, 8);
            var rt = LivePreview.Acquire(tex);
            try {
                AssertPixelsIfGpu(rt, tex, expectRed: true);
                // ドラッグ中の縮小版(寸法が違う)も同じ RenderTexture に引き伸ばして書く。
                TestAssets.PushLive(tex, TestAssets.Solid(4, 4, new Color32(0, 255, 0, 255)), 4, 4);
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null) {
                    var c = ReadCenter((RenderTexture)rt);
                    Assert.Greater(c.g, 200, $"後の結果で置き換わっていない: {c}");
                }
            } finally {
                LivePreview.Release(tex);
            }
        }

        // 手を止めたら、画素を GPU へ上げる中継だけを返す。映っているものはそのままで、次に届いた画素は中継を作り直して映す。
        [Test]
        public void LivePreview_TrimStaging_DropsOnlyTheStagingAndTheNextPushStillShows() {
            var tex = Tex("t");
            LivePreview.SetTarget(tex, null);
            var rt = LivePreview.Acquire(tex);
            try {
                TestAssets.PushLive(tex, TestAssets.Solid(8, 8, new Color32(255, 0, 0, 255)), 8, 8);
                Assert.Greater(LivePreview.StagingCount(tex), 0, "テストの前提: 中継がある");

                LivePreview.TrimStaging();
                Assert.AreEqual(0, LivePreview.StagingCount(tex), "中継が残っている");
                Assert.IsTrue(rt != null, "RenderTexture まで捨てた");
                AssertPixelsIfGpu(rt, tex, expectRed: true);   // 映っているものは変わらない

                TestAssets.PushLive(tex, TestAssets.Solid(8, 8, new Color32(0, 255, 0, 255)), 8, 8);
                Assert.AreEqual(1, LivePreview.StagingCount(tex), "次の画素で中継を作り直していない");
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null) {
                    Assert.Greater(ReadCenter((RenderTexture)rt).g, 200, "作り直した中継から映っていない");
                }
            } finally {
                LivePreview.Release(tex);
            }
        }

        // 借りている RenderTexture の GPU 側が失われたら(画面のロック・ドライバーの作り直しなど)、最後に届いた画素を上げ直す。
        [Test]
        public void LivePreview_RestoresALostTargetWhileBorrowed() {
            var tex = Tex("t");
            LivePreview.SetTarget(tex, null);
            var rt = (RenderTexture)LivePreview.Acquire(tex);
            try {
                TestAssets.PushLive(tex, TestAssets.Solid(8, 8, new Color32(255, 0, 0, 255)), 8, 8);
                rt.Release();   // GPU 側だけ失われた(オブジェクトは同じ)
                Assert.IsFalse(rt.IsCreated(), "テストの前提: GPU 側が無い");

                LivePreview.RestoreLostTargets();
                Assert.IsTrue(rt.IsCreated(), "失われた RenderTexture を作り直していない");
                AssertPixelsIfGpu(rt, tex, expectRed: true);
            } finally {
                LivePreview.Release(tex);
            }
        }

        // 中継への写しは帯に分けて並列に写す(8MB 以上で 2 帯以上になる)。中身は 1 画素も変わらない。
        [Test]
        public void CopyToStaging_KeepsEveryPixelWhenSplitIntoBands() {
            const int w = 2048, h = 1100;
            var source = new Color32[w * h];
            for (int i = 0; i < source.Length; i++) {
                source[i] = new Color32((byte)i, (byte)(i >> 8), (byte)(i >> 16), (byte)(i * 7));
            }
            var staging = Track(new Texture2D(w, h, TextureFormat.RGBA32, false, false));
            var pixels = NativePixels.CopyOf(source, w, h);
            try {
                LivePreview.CopyToStaging(pixels, staging);
                var written = staging.GetRawTextureData<Color32>();
                Assert.AreEqual(source.Length, written.Length);
                for (int i = 0; i < source.Length; i++) {
                    var c = written[i];
                    if (c.r != source[i].r || c.g != source[i].g || c.b != source[i].b || c.a != source[i].a) {
                        Assert.Fail($"画素 {i} が違う: {c} != {source[i]}");
                    }
                }
                var small = Track(new Texture2D(8, 8, TextureFormat.RGBA32, false, false));
                Assert.Throws<System.ArgumentException>(() => LivePreview.CopyToStaging(pixels, small));
            } finally { pixels.Release(); }
        }

        // シーンのプレビューもビルドと同じく取り込み設定の Alpha Source を当てる。
        [Test]
        public void AlphaSourceNone_MakesThePreviewOpaque() {
            using (var assets = TestAssets.Create()) {
                string path = assets.WritePng("alpha", TestAssets.Solid(8, 8, new Color32(200, 50, 50, 128)), 8, 8);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.alphaSource = TextureImporterAlphaSource.None;
                importer.SaveAndReimport();
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                LivePreview.SetTarget(tex, null);
                var rt = LivePreview.Acquire(tex);
                try {
                    var pixels = NativePixels.CopyOf(TestAssets.Solid(8, 8, new Color32(0, 200, 0, 128)), 8, 8);
                    try {
                        LivePreview.Push(tex, pixels, fromSourceFile: true);
                        Assert.AreEqual(128, pixels.ToArray()[0].a, "窓のプレビューも使う画素を書き換えた");
                        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null) {
                            Assert.AreEqual(255, ReadCenter((RenderTexture)rt).a, "Alpha Source を当てていない");
                        }
                        // 取り込み済みテクスチャの画素(PSD・TGA など。開けなかった PNG の代わりも)は、Unity が Alpha Source を
                        // 当て済みなので、もう一度は当てない(拡張子ではなく、読んだ経路で決める)。
                        LivePreview.Push(tex, pixels, fromSourceFile: false);
                        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null) {
                            Assert.AreEqual(128, ReadCenter((RenderTexture)rt).a, 2, "取り込み済みの画素に Alpha Source を当て直した");
                        }
                    } finally { pixels.Release(); }
                } finally {
                    LivePreview.Release(tex);
                    LivePreview.SetTarget(null, null);
                }
            }
        }

        private static void AssertPixelsIfGpu(Texture rt, Texture2D source, bool expectRed) {
            // batchmode の -nographics では RenderTexture を読み戻せないので、寸法だけ確かめる。
            Assert.AreEqual((source.width, source.height), (rt.width, rt.height));
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                return;
            }
            var c = ReadCenter((RenderTexture)rt);
            if (expectRed) {
                Assert.Greater(c.r, 200, $"書かれていない: {c}");
            } else {
                Assert.Less(c.r, 200, $"編集していないテクスチャの結果が書かれた: {c}");
            }
        }

        private static Color32 ReadCenter(RenderTexture rt) {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            try {
                t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                t.Apply();
                return t.GetPixel(rt.width / 2, rt.height / 2);
            } finally {
                RenderTexture.active = prev;
                Object.DestroyImmediate(t);
            }
        }
    }

    /// <summary>登録済みレシピの出来上がり(非破壊ビルドと同じテクスチャ)の貸し借り。</summary>
    public class RecipePreviewTexturesTests {
        private const int W = 16, H = 16;
        private TestAssets _assets;
        private readonly List<string> _cacheFiles = new List<string>();

        [SetUp] public void SetUp() => _assets = TestAssets.Create();

        [TearDown]
        public void TearDown() {
            RecipeTextureBuilder.WaitForCacheWrites();   // 背景の書き込みが後から書いて残らないように
            foreach (var f in _cacheFiles) {
                if (System.IO.File.Exists(f)) {
                    System.IO.File.Delete(f);
                }
            }
            _cacheFiles.Clear();
            _assets.Dispose();
        }

        private IrocaRecipe RedToGreen(Texture2D src, float tolerance) {
            var zone = new ColorZone {
                sampleColor = new Color(200 / 255f, 40 / 255f, 40 / 255f),
                sampleColorSet = true,
                targetColor = new Color(0.1f, 0.6f, 0.2f),
                tolerance = tolerance,
            };
            zone.EnsureId();
            var state = new IrocaSessionState();
            state.zones.Add(zone);
            var recipe = RecipeStore.Create(src, state, _assets.Folder);
            _cacheFiles.Add(RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src)));
            return recipe;
        }

        [Test]
        public void SameRecipeSharesOneTexture_EditedRecipeGetsANewOne() {
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var recipe = RedToGreen(src, 0.2f);
            int before = RecipePreviewTextures.Count;

            var pendingA = RecipePreviewTextures.Acquire(recipe, out var keyA);
            Assert.IsFalse(pendingA.IsCompleted, "初めて映すときは作りかけで返す(色替えの計算でエディタを止めない)");
            var pendingB = RecipePreviewTextures.Acquire(recipe, out var keyB);
            Assert.AreSame(pendingA, pendingB, "作りかけも共有する(同じものを 2 回作らない)");
            var a = TestAssets.Wait(pendingA);
            var b = TestAssets.Wait(pendingB);
            Assert.IsNotNull(a);
            Assert.AreSame(a, b, "同じ中身のレシピは 1 枚を共有する");
            Assert.AreEqual(keyA, keyB);
            Assert.AreEqual(before + 1, RecipePreviewTextures.Count);
            Assert.AreEqual((src.width, src.height, src.format), (a.width, a.height, a.format),
                "ビルドと同じく取り込み設定にそろえる");

            // レシピを編集すると別の鍵になり、古い借り手が返すまで両方が残る。
            var state = RecipeStore.Load(recipe);
            state.zones[0].targetColor = new Color(0.2f, 0.2f, 0.9f);
            RecipeStore.Save(recipe, state);
            _cacheFiles.Add(RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src)));
            var c = TestAssets.Wait(RecipePreviewTextures.Acquire(recipe, out var keyC));
            Assert.AreNotEqual(keyA, keyC);
            Assert.AreNotSame(a, c);

            RecipePreviewTextures.Release(keyA);
            Assert.IsTrue(a != null, "まだ借り手がいる");
            RecipePreviewTextures.Release(keyB);
            Assert.IsTrue(a == null, "最後の借り手が返したら捨てる");
            RecipePreviewTextures.Release(keyC);
            Assert.AreEqual(before, RecipePreviewTextures.Count);

            // 2 回目からはディスクのキャッシュがあるので、その場で貸す。
            var again = RecipePreviewTextures.Acquire(recipe, out var keyD);
            Assert.IsTrue(again.IsCompleted && again.Result != null, "キャッシュがあるのに作りかけで返した");
            RecipePreviewTextures.Release(keyD);
        }

        [Test]
        public void BuildIsCancelledOnlyWhenNoBorrowerWaitsForIt_AndBuiltAgainLater() {
            // NDMF は作りかけのパイプラインを最後まで待つので、要らなくなった作りかけは取り消す。ただし、ほかに
            // 待っている借り手がいれば取り消さない。取り消した分はキャッシュに書かず、次に借りたときに作り直す。
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            int before = RecipePreviewTextures.Count;

            var shared = RedToGreen(src, 0.2f);
            var a = RecipePreviewTextures.Acquire(shared, out var keyA);
            var b = RecipePreviewTextures.Acquire(shared, out var keyB);
            Assert.IsFalse(a.IsCompleted, "テストの前提(初めて映すレシピは作りかけ)が崩れている");
            RecipePreviewTextures.Abandon(keyA, a);
            Assert.IsNotNull(TestAssets.Wait(b), "ほかの借り手が待っているのに取り消した");
            RecipePreviewTextures.Release(keyA);
            RecipePreviewTextures.Release(keyB);

            var alone = RedToGreen(src, 0.3f);
            string cache = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(alone, src));
            var c = RecipePreviewTextures.Acquire(alone, out var keyC);
            Assert.IsFalse(c.IsCompleted);
            RecipePreviewTextures.Abandon(keyC, c);
            Assert.IsNull(TestAssets.Wait(c), "誰も待っていない作りかけを取り消していない");
            Assert.IsFalse(System.IO.File.Exists(cache), "取り消した計算をキャッシュに書いた");
            var d = RecipePreviewTextures.Acquire(alone, out var keyD);
            Assert.AreNotSame(c, d, "取り消した作りかけを後から借りた人に貸した");
            Assert.IsNotNull(TestAssets.Wait(d), "取り消した後に借りたのに作り直していない");
            RecipePreviewTextures.Release(keyC);
            RecipePreviewTextures.Release(keyD);
            Assert.AreEqual(before, RecipePreviewTextures.Count);
        }

        // 作りかけの間は Background Tasks に 1 本だけ出し、終わったら消す。キャッシュに当たったときは出さない。
        [Test]
        public void BuildingPreviewsShowOneBackgroundTask_CacheHitsShowNone() {
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            BackgroundProgress.TickAll();
            int before = BackgroundProgress.LiveCount;

            var first = RecipePreviewTextures.Acquire(RedToGreen(src, 0.2f), out var keyA);
            var secondRecipe = RedToGreen(src, 0.3f);
            var second = RecipePreviewTextures.Acquire(secondRecipe, out var keyB);
            Assert.AreEqual(before + 1, BackgroundProgress.LiveCount, "作りかけの間の表示が 1 本でない");
            TestAssets.Wait(first);
            TestAssets.Wait(second);
            BackgroundProgress.TickAll();
            Assert.AreEqual(before, BackgroundProgress.LiveCount, "出来上がったのに表示が残る");
            RecipePreviewTextures.Release(keyA);
            RecipePreviewTextures.Release(keyB);

            var again = RecipePreviewTextures.Acquire(secondRecipe, out var keyC);
            Assert.IsTrue(again.IsCompleted, "テストの前提: キャッシュがある");
            Assert.AreEqual(before, BackgroundProgress.LiveCount, "キャッシュに当たったのに表示を出した");
            RecipePreviewTextures.Release(keyC);
        }

        [Test]
        public void ReleasedWhileBuilding_TheResultIsDiscarded() {
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var recipe = RedToGreen(AssetDatabase.LoadAssetAtPath<Texture2D>(path), 0.2f);
            int before = RecipePreviewTextures.Count;

            var pending = RecipePreviewTextures.Acquire(recipe, out var key);
            Assert.IsFalse(pending.IsCompleted);
            RecipePreviewTextures.Release(key);   // 出来上がる前にプレビューが作り直された
            Assert.AreEqual(before, RecipePreviewTextures.Count);
            Assert.IsNull(TestAssets.Wait(pending), "返したあとに出来上がったものを貸し出した(誰も捨てない)");
            Assert.AreEqual(before, RecipePreviewTextures.Count);
        }

        [Test]
        public void SourceFileThatCannotBeOpened_FinishesWithNothing_AndIsBuiltAgainLater() {
            // 作りかけが終わらないと、NDMF のプレビューがシーンごと(ほかのツールの分も)止まる。
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var recipe = RedToGreen(AssetDatabase.LoadAssetAtPath<Texture2D>(path), 0.2f);
            int before = RecipePreviewTextures.Count;

            Texture2D failed;
            string keyA;
            using (new System.IO.FileStream(System.IO.Path.GetFullPath(path), System.IO.FileMode.Open,
                       System.IO.FileAccess.Read, System.IO.FileShare.None)) {
                var pending = RecipePreviewTextures.Acquire(recipe, out keyA);
                failed = TestAssets.Wait(pending);
            }
            Assert.IsNull(failed, "開けない原本から何か作った");

            // 開けるようになったら、次に借りるときに作り直す(作れなかった結果を貸し続けない)。
            var built = TestAssets.Wait(RecipePreviewTextures.Acquire(recipe, out var keyB));
            Assert.IsNotNull(built, "作れなかった結果を貸し続けている");
            RecipePreviewTextures.Release(keyA);
            RecipePreviewTextures.Release(keyB);
            Assert.AreEqual(before, RecipePreviewTextures.Count);
        }

        [Test]
        public void BrokenRecipe_LendsNothing() {
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var empty = ScriptableObject.CreateInstance<IrocaRecipe>();
            try {
                empty.sourceTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                var lent = RecipePreviewTextures.Acquire(empty, out var key);
                Assert.IsTrue(lent.IsCompleted && lent.Result == null);
                Assert.IsNull(key);
            } finally {
                Object.DestroyImmediate(empty);
            }
        }
    }
}
