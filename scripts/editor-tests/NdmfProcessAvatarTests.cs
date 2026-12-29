// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
#if IROCA_NDMF_PRESENT
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// NDMF を通した結合: <c>AvatarProcessor.ProcessAvatar</c> でいろかのプラグインが走り、
    /// 元のアセットを書き換えずにマテリアルが差し替わり、コンポーネントが消えること。
    /// NDMF が入ったホスト(Iroca_Dev)でだけコンパイルされる(asmdef の IROCA_NDMF_PRESENT)。
    /// </summary>
    public class NdmfProcessAvatarTests {
        private const int W = 32, H = 32;
        private TestAssets _assets;
        private readonly List<Object> _created = new List<Object>();
        private string _cacheFile;

        [SetUp] public void SetUp() => _assets = TestAssets.Create();

        [TearDown]
        public void TearDown() {
            // このテストが作ったテクスチャのキャッシュを残さない。
            RecipeTextureBuilder.WaitForCacheWrites();   // 背景の書き込みが後から書いて残らないように
            if (_cacheFile != null && System.IO.File.Exists(_cacheFile)) {
                System.IO.File.Delete(_cacheFile);
            }
            foreach (var o in _created) {
                if (o != null) {
                    Object.DestroyImmediate(o);
                }
            }
            _created.Clear();
            nadena.dev.ndmf.AvatarProcessor.CleanTemporaryAssets();
            _assets.Dispose();
        }

        [Test]
        public void StatesThatIntentionallyRecolorNothing_AreNotReportedToNdmf() {
            // NDMF は重大度に関係なく 1 件でもあれば NDMF Console を開いて前に出す。レシピが無い・ゾーンがすべて
            // 無効は利用者が色替えを外している状態なので報告しない(インスペクタに出す)。範囲に元テクスチャが
            // 無いのは設定ミスかもしれないので警告を残す。色替えできなかったものはアップロードを止める。
            Assert.IsNull(Iroca.NdmfIntegration.NdmfMessages.Classify(NonDestructiveApplier.Problem.MissingRecipe,
                RecipeTextureBuilder.Failure.None).Item2, "レシピが無いのを報告した");
            Assert.IsNull(Iroca.NdmfIntegration.NdmfMessages.Classify(NonDestructiveApplier.Problem.BuildFailed,
                RecipeTextureBuilder.Failure.NoEnabledZones).Item2, "ゾーンがすべて無効なのを報告した");
            var notUsed = Iroca.NdmfIntegration.NdmfMessages.Classify(NonDestructiveApplier.Problem.TextureNotUsedInScope,
                RecipeTextureBuilder.Failure.None);
            Assert.AreEqual((nadena.dev.ndmf.ErrorSeverity.NonFatal, "iroca.texture_not_used"), notUsed);
            Assert.AreEqual(nadena.dev.ndmf.ErrorSeverity.Error, Iroca.NdmfIntegration.NdmfMessages.Classify(
                NonDestructiveApplier.Problem.BuildFailed, RecipeTextureBuilder.Failure.SourceUnreadable).Item1);
            // 壊れた画像は「ほかのアプリで開いているなら閉じて」ではなく、画像が壊れているか扱えない形式だと案内する。
            Assert.AreEqual((nadena.dev.ndmf.ErrorSeverity.Error, "iroca.build_failed.source_undecodable"),
                Iroca.NdmfIntegration.NdmfMessages.Classify(NonDestructiveApplier.Problem.BuildFailed,
                    RecipeTextureBuilder.Failure.SourceUndecodable));
        }

        // エラー画面の対処は、今のボタン名と、実際にできる直し方を案内する。
        [Test]
        public void ErrorHints_NameTheCurrentButtonAndAWayThatWorks() {
            var ja = Iroca.NdmfIntegration.NdmfMessages.Ja;
            StringAssert.Contains("「アバターに登録」", ja["iroca.build_failed.lost_recipe:hint"]);
            // 読めないレシピは、開き直して登録し直すと登録が断られる(RegistrationService)。戻すか消すかを案内する。
            StringAssert.Contains("レシピを消してから", ja["iroca.build_failed.unreadable_recipe:hint"]);
            StringAssert.Contains("delete it",
                Iroca.NdmfIntegration.NdmfMessages.En["iroca.build_failed.unreadable_recipe:hint"]);
        }

        [Test]
        public void ProcessAvatar_SwapsInRecoloredTextureWithoutTouchingAssets() {
            var px = TestAssets.Solid(W, H, new Color32(200, 40, 40, 255));
            // 読み書き可能にしておく(差し込まれたテクスチャも元にそろって読めるので、生データを比べられる)。
            string texPath = _assets.WritePng("src", px, W, H, readable: true);
            // VRChat 向けのアバターと同じく mip streaming をオンにしておく(取り込みの既定はオフ)。
            // オフのままだと、引き継いだ差し込みテクスチャを NDMF が「他のツールが生成した」として警告する。
            var importer = (TextureImporter)AssetImporter.GetAtPath(texPath);
            importer.streamingMipmaps = true;
            importer.SaveAndReimport();
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);

            var mat = new Material(Shader.Find("Standard")) { mainTexture = src };
            string matPath = _assets.Folder + "/m.mat";
            AssetDatabase.CreateAsset(mat, matPath);
            byte[] matBefore = System.IO.File.ReadAllBytes(TestAssets.Abs(matPath));
            byte[] texBefore = System.IO.File.ReadAllBytes(TestAssets.Abs(texPath));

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

            var root = new GameObject("avatar");
            _created.Add(root);
            var outfit = new GameObject("outfit");
            outfit.transform.SetParent(root.transform, false);
            var mesh = new GameObject("mesh");
            mesh.transform.SetParent(outfit.transform, false);
            var renderer = mesh.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            outfit.AddComponent<IrocaRecolor>().recipes.Add(recipe);

            nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(root);

            var after = renderer.sharedMaterial;
            Assert.AreNotSame(mat, after, "マテリアルが差し替わっていない(プラグインが走っていない?)");
            Assert.IsTrue(after.mainTexture.name.EndsWith("(Iroca)"), after.mainTexture.name);
            Assert.AreSame(src, mat.mainTexture, "元のマテリアルを書き換えた");
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true), "コンポーネントが残っている");
            AssetDatabase.SaveAssets();
            CollectionAssert.AreEqual(matBefore, System.IO.File.ReadAllBytes(TestAssets.Abs(matPath)), "マテリアルのファイルが変わった");
            CollectionAssert.AreEqual(texBefore, System.IO.File.ReadAllBytes(TestAssets.Abs(texPath)), "テクスチャのファイルが変わった");

            // 差し込まれたテクスチャの中身 = 同じレシピから作り直したもの(GPU を使わずに比べる。
            // batchmode の -nographics では RenderTexture 経由の読み戻しが使えない)。
            var tex = (Texture2D)after.mainTexture;
            Assert.AreEqual((src.width, src.height, src.format, src.mipmapCount),
                (tex.width, tex.height, tex.format, tex.mipmapCount), "取り込み設定にそろっていない");
            Assert.IsTrue(RecipeTextureBuilder.TryRecolor(recipe, out var recolored, out int w, out int h, out var failure),
                failure.ToString());
            var center = recolored[(H / 2) * W + W / 2];
            Assert.Greater(center.g, center.r, $"色替えされていない: {center}");
            var fresh = RecipeTextureBuilder.CreateMatching(recolored, w, h, src);
            try {
                CollectionAssert.AreEqual(fresh.GetRawTextureData(), tex.GetRawTextureData(),
                    "差し込まれたテクスチャがレシピから作ったものと違う");
            } finally {
                Object.DestroyImmediate(fresh);
            }
        }

        // 入れ子の内側のレシピのゾーンをすべて無効にしたら、その範囲は元の色のまま上がる(外側の色で塗らない)。
        // シーンのプレビューとインスペクタと同じ意味。
        [Test]
        public void ProcessAvatar_InnerRecipeWithNoEnabledZones_KeepsItsScopeOriginal() {
            string texPath = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var importer = (TextureImporter)AssetImporter.GetAtPath(texPath);
            importer.streamingMipmaps = true;   // 上のテストと同じ理由(VRChat 向けの取り込み設定にそろえる)
            importer.SaveAndReimport();
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            var mat = new Material(Shader.Find("Standard")) { mainTexture = src };
            AssetDatabase.CreateAsset(mat, _assets.Folder + "/m.mat");

            IrocaSessionState RedToGreen(bool enabled) {
                var zone = new ColorZone {
                    sampleColor = new Color(200 / 255f, 40 / 255f, 40 / 255f),
                    sampleColorSet = true,
                    targetColor = new Color(0.1f, 0.6f, 0.2f),
                    tolerance = 0.2f,
                    enabled = enabled,
                };
                zone.EnsureId();
                var state = new IrocaSessionState();
                state.zones.Add(zone);
                return state;
            }
            var outerRecipe = RecipeStore.Create(src, RedToGreen(true), _assets.Folder);
            var innerRecipe = RecipeStore.Create(src, RedToGreen(false), _assets.Folder);
            _cacheFile = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(outerRecipe, src));

            var root = new GameObject("avatar");
            _created.Add(root);
            var hair = new GameObject("hair");
            hair.transform.SetParent(root.transform, false);
            hair.AddComponent<MeshRenderer>().sharedMaterial = mat;
            var accessory = new GameObject("accessory");
            accessory.transform.SetParent(root.transform, false);
            var accessoryMesh = new GameObject("accessoryMesh");
            accessoryMesh.transform.SetParent(accessory.transform, false);
            accessoryMesh.AddComponent<MeshRenderer>().sharedMaterial = mat;
            root.AddComponent<IrocaRecolor>().recipes.Add(outerRecipe);
            accessory.AddComponent<IrocaRecolor>().recipes.Add(innerRecipe);

            nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(root);

            var hairTex = hair.GetComponent<Renderer>().sharedMaterial.mainTexture;
            Assert.IsTrue(hairTex.name.EndsWith("(Iroca)"), $"外側の範囲が色替えされていない: {hairTex.name}");
            // 元のアセットかどうかはパスで見る(上のテストと同じ理由)。
            Assert.AreEqual(texPath, AssetDatabase.GetAssetPath(accessoryMesh.GetComponent<Renderer>().sharedMaterial.mainTexture),
                "内側(ゾーンがすべて無効)の範囲を外側の色で塗った");
            Assert.IsEmpty(root.GetComponentsInChildren<IrocaRecolor>(true));
        }

        [Test]
        public void ProcessAvatar_RecolorsMaterialsSwitchedByAnimation() {
            string texPath = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var importer = (TextureImporter)AssetImporter.GetAtPath(texPath);
            importer.streamingMipmaps = true;   // 上のテストと同じ理由(VRChat 向けの取り込み設定にそろえる)
            importer.SaveAndReimport();
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);

            // 既定は色替え対象外のマテリアル。トグルのアニメーションで src を使うマテリアルへ切り替える。
            var plain = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(plain, _assets.Folder + "/plain.mat");
            var alt = new Material(Shader.Find("Standard")) { mainTexture = src };
            AssetDatabase.CreateAsset(alt, _assets.Folder + "/alt.mat");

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

            var root = new GameObject("avatar");
            _created.Add(root);
            var outfit = new GameObject("outfit");
            outfit.transform.SetParent(root.transform, false);
            var mesh = new GameObject("mesh");
            mesh.transform.SetParent(outfit.transform, false);
            mesh.AddComponent<MeshRenderer>().sharedMaterial = plain;
            var body = new GameObject("body");                 // 範囲外(同じマテリアルへ切り替える)
            body.transform.SetParent(root.transform, false);
            body.AddComponent<MeshRenderer>().sharedMaterial = plain;
            outfit.AddComponent<IrocaRecolor>().recipes.Add(recipe);

            var meshSlot = EditorCurveBinding.PPtrCurve("outfit/mesh", typeof(MeshRenderer), "m_Materials.Array.data[0]");
            var bodySlot = EditorCurveBinding.PPtrCurve("body", typeof(MeshRenderer), "m_Materials.Array.data[0]");
            var clip = new AnimationClip();
            AnimationUtility.SetObjectReferenceCurve(clip, meshSlot,
                new[] { new ObjectReferenceKeyframe { time = 0, value = alt } });
            AnimationUtility.SetObjectReferenceCurve(clip, bodySlot,
                new[] { new ObjectReferenceKeyframe { time = 0, value = alt } });
            AssetDatabase.CreateAsset(clip, _assets.Folder + "/toggle.anim");
            var controller = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPathWithClip(
                _assets.Folder + "/toggle.controller", clip);
            root.AddComponent<Animator>().runtimeAnimatorController = controller;

            nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(root);

            var built = root.GetComponent<Animator>().runtimeAnimatorController;
            Assert.IsNotNull(built);
            var builtClip = built.animationClips[0];
            var meshKey = AnimationUtility.GetObjectReferenceCurve(builtClip, meshSlot)[0].value as Material;
            Assert.IsNotNull(meshKey);
            Assert.AreNotSame(alt, meshKey, "アニメーションで切り替わるマテリアルが差し替わっていない");
            Assert.IsTrue(meshKey.mainTexture.name.EndsWith("(Iroca)"), meshKey.mainTexture.name);
            // 範囲外・既定のマテリアルは「色替えされていない」で見る(後続のツールがマテリアルを複製したり、
            // ビルド中にアセットが読み直されて手元の C# の参照と別のインスタンスになったりするので、
            // 同じオブジェクトかどうかでは見ない)。
            var bodyKey = AnimationUtility.GetObjectReferenceCurve(builtClip, bodySlot)[0].value as Material;
            Assert.AreEqual(texPath, AssetDatabase.GetAssetPath(bodyKey.mainTexture),
                "範囲外の Renderer へのアニメーションまで色替えした");
            Assert.IsNull(mesh.GetComponent<Renderer>().sharedMaterial.mainTexture, "既定のマテリアルまで差し替えた");
            // 元のアセットも同じ理由でパスで見る。
            string altPath = _assets.Folder + "/alt.mat";
            var origKey = AnimationUtility.GetObjectReferenceCurve(
                AssetDatabase.LoadAssetAtPath<AnimationClip>(_assets.Folder + "/toggle.anim"), meshSlot)[0].value as Material;
            Assert.AreEqual(altPath, AssetDatabase.GetAssetPath(origKey), "元のアニメーションを書き換えた");
            Assert.AreEqual(texPath, AssetDatabase.GetAssetPath(
                AssetDatabase.LoadAssetAtPath<Material>(altPath).mainTexture), "元のマテリアルを書き換えた");
        }

        // ───────────── アニメーターの拡張は要るときだけ開く ─────────────

        private nadena.dev.ndmf.BuildContext NewContext() {
            var root = new GameObject("avatar");
            _created.Add(root);
            root.AddComponent<Animator>();
            // 引数 3 つの版を呼ぶ(2 つだと VRChat SDK 用の BuildContext(VRCAvatarDescriptor, string) も候補になり、
            // このアセンブリが参照しない VRChat SDK の型が要る)。
            return new nadena.dev.ndmf.BuildContext(root, null, true);
        }

        private static bool Active<T>(nadena.dev.ndmf.BuildContext ctx) where T : nadena.dev.ndmf.IExtensionContext
            => Iroca.NdmfIntegration.AnimatorServicesOnDemand.IsActive<T>(ctx);

        [Test]
        public void AnimatorServices_OpenedOnlyWhenAsked_AndClosedAfterward() {
            var ctx = NewContext();
            using (var animators = new Iroca.NdmfIntegration.AnimatorServicesOnDemand(ctx)) {
                Assert.IsFalse(Active<nadena.dev.ndmf.animator.AnimatorServicesContext>(ctx),
                    "取り出す前に開いた(いろかを使わないアバターでも開くことになる)");
                Assert.IsNotNull(animators.Get());
                Assert.IsTrue(Active<nadena.dev.ndmf.animator.AnimatorServicesContext>(ctx));
                Assert.IsTrue(Active<nadena.dev.ndmf.animator.VirtualControllerContext>(ctx));
            }
            // 開いたまま抜けると、NDMF が知らないまま後続のツールの変更を最後の書き戻しで上書きする。
            Assert.IsFalse(Active<nadena.dev.ndmf.animator.AnimatorServicesContext>(ctx), "自分で開いたものを閉じていない");
            Assert.IsFalse(Active<nadena.dev.ndmf.animator.VirtualControllerContext>(ctx), "自分で開いたものを閉じていない");
        }

        [Test]
        public void AnimatorServices_AlreadyOpenByAnEarlierPass_AreLeftOpen() {
            var ctx = NewContext();
            ctx.ActivateExtensionContextRecursive<nadena.dev.ndmf.animator.AnimatorServicesContext>();
            try {
                using (var animators = new Iroca.NdmfIntegration.AnimatorServicesOnDemand(ctx)) {
                    Assert.AreSame(ctx.Extension<nadena.dev.ndmf.animator.AnimatorServicesContext>(), animators.Get());
                }
                // 前のパス(MA など)から開いているものは NDMF が管理しているので、閉じると後続のパスが使えなくなる。
                Assert.IsTrue(Active<nadena.dev.ndmf.animator.AnimatorServicesContext>(ctx), "前から開いていたものを閉じた");
                Assert.IsTrue(Active<nadena.dev.ndmf.animator.VirtualControllerContext>(ctx), "前から開いていたものを閉じた");
            } finally {
                ctx.DeactivateAllExtensionContexts();
            }
        }
    }
}
#endif
