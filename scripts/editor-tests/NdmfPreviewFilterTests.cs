// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
#if IROCA_NDMF_PRESENT
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Iroca.NdmfIntegration;
using nadena.dev.ndmf;
using nadena.dev.ndmf.preview;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// シーン上のアバターへのプレビュー(<see cref="IrocaPreviewFilter"/>)を NDMF の API どおりに呼ぶ:
    /// 対象の選び方、プロキシへの差し替え、毎フレームの差し替え直し、後片付け、変化の監視。
    /// NDMF の描画の流れ(プロキシの入れ替え)そのものは NDMF の責任なので、ここでは呼び出し口までを見る。
    /// NDMF が入ったホスト(Iroca_Dev)でだけコンパイルされる(asmdef の IROCA_NDMF_PRESENT)。
    /// </summary>
    public class NdmfPreviewFilterTests {
        private const int W = 16, H = 16;
        private TestAssets _assets;
        private readonly List<Object> _created = new List<Object>();
        private readonly List<string> _cacheFiles = new List<string>();
        private LivePreview.Target _saved;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _saved = LivePreview.Current;
            LivePreview.SetTarget(null, null);
        }

        [TearDown]
        public void TearDown() {
            LivePreview.SetTarget(_saved?.source, _saved?.boundRecipe, _saved?.pendingShadowMatch);
            foreach (var o in _created) {
                if (o != null) {
                    Object.DestroyImmediate(o);
                }
            }
            _created.Clear();
            RecipeTextureBuilder.WaitForCacheWrites();   // 背景の書き込みが後から書いて残らないように
            foreach (var f in _cacheFiles) {
                if (System.IO.File.Exists(f)) {
                    System.IO.File.Delete(f);
                }
            }
            _cacheFiles.Clear();
            _assets.Dispose();
        }

        private T Track<T>(T o) where T : Object { _created.Add(o); return o; }

        private (Texture2D src, Material mat) SourceAndMaterial() {
            string path = _assets.WritePng("src", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var mat = Track(new Material(Shader.Find("Standard")) { mainTexture = src });
            return (src, mat);
        }

        private MeshRenderer Mesh(string name, Material mat, GameObject parent = null) {
            var go = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            go.name = name;
            if (parent != null) {
                go.transform.SetParent(parent.transform, false);
            }
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            return r;
        }

        private Renderer ProxyOf(Renderer original) {
            var copy = Track(Object.Instantiate(original.gameObject));
            copy.hideFlags = HideFlags.HideAndDontSave;
            return copy.GetComponent<Renderer>();
        }

        // RenderGroup.Renderers は ImmutableList(このアセンブリは参照しない)なので、フィルタに聞いて探す
        // (グループは差し替え先を持っているので、RenderGroup.For(r) とは等しくならない)。
        private static RenderGroup GroupOf(IEnumerable<RenderGroup> groups, Renderer r)
            => groups.FirstOrDefault(g => IrocaPreviewFilter.IsGroupOf(g, r));

        // アバターのルート(VRChat SDK があれば Avatar Descriptor を付ける。アバターの外のコンポーネントは映さないため)。
        private GameObject AvatarRoot() {
            var go = Track(new GameObject("avatar"));
            var descriptor = DescriptorType();
            if (descriptor != null) {
                go.AddComponent(descriptor);
            }
            return go;
        }

        private IrocaRecipe RedToGreen(Texture2D src) {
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
            string key = RecipeTextureBuilder.CacheKey(recipe, src);
            _cacheFiles.Add(RecipeTextureBuilder.CachePath(key));
            _cacheFiles.Add(RecipeZoneShares.CachePath(key));
            return recipe;
        }

        [Test]
        public void Live_ReplacesOnTheProxy_ReappliesEachFrame_AndCleansUp() {
            var (src, mat) = SourceAndMaterial();
            var renderer = Mesh("mesh", mat);
            LivePreview.SetTarget(src, null);

            var filter = new IrocaPreviewFilter();
            var group = GroupOf(filter.FindTargets(new ComputeContext("test")), renderer);
            Assert.IsNotNull(group, "編集中のテクスチャを使う Renderer が対象にならない");

            var proxy = ProxyOf(renderer);
            var instantiating = filter.Instantiate(group, new List<(Renderer, Renderer)> { (renderer, proxy) },
                new ComputeContext("node"));
            Assert.IsTrue(instantiating.IsCompleted, "ライブ(作り済みの RenderTexture)を待たせた");
            var node = instantiating.Result;
            Material swapped;
            try {
                swapped = proxy.sharedMaterial;
                Assert.AreNotSame(mat, swapped, "プロキシのマテリアルが差し替わっていない");
                Assert.IsInstanceOf<RenderTexture>(swapped.mainTexture);
                Assert.AreSame(src, mat.mainTexture, "元のマテリアルを書き換えた");
                Assert.AreSame(mat, renderer.sharedMaterial, "元の Renderer を書き換えた");
                Assert.AreEqual(1, LivePreview.RefCount(src));

                // NDMF は描画のたびに、描画用のプロキシを元のマテリアルへ戻してから OnFrame を呼ぶ。
                proxy.sharedMaterials = renderer.sharedMaterials;
                node.OnFrame(renderer, proxy);
                Assert.AreSame(swapped, proxy.sharedMaterial, "毎フレームの差し替え直しをしていない");
            } finally {
                node.Dispose();
            }
            Assert.AreEqual(0, LivePreview.RefCount(src), "借りたテクスチャを返していない");
            Assert.IsTrue(swapped == null, "マテリアルの複製を捨てていない");
        }

        private static void AssertColor(Color expected, Color actual, string message) {
            Assert.AreEqual(expected.r, actual.r, 1e-3f, message);
            Assert.AreEqual(expected.g, actual.g, 1e-3f, message);
            Assert.AreEqual(expected.b, actual.b, 1e-3f, message);
        }

        [Test]
        public void ShadowMatch_AppliesToTheCloneOnly_AndFollowsTheWindow() {
            var shader = Shader.Find("lilToon");
            if (shader == null) {
                Assert.Ignore("lilToon が入っていないホスト");
            }
            var (src, _) = SourceAndMaterial();
            var mat = Track(new Material(shader));
            mat.SetTexture(MaterialColorSettings.MainTextureProperty(mat), src);
            mat.SetFloat("_UseShadow", 1f);
            // 赤い布に合わせた赤みの影(布と色味の向きがそろっているので、塗り先へ回す)。変数名は以前のまま。
            var blue = new Color(0.85f, 0.62f, 0.6f, 1f);
            mat.SetColor("_ShadowColor", blue);
            var avatar = AvatarRoot();
            var mesh = Mesh("mesh", mat, avatar);
            var recipe = RedToGreen(src);
            var component = avatar.AddComponent<IrocaRecolor>();
            component.recipes.Add(recipe);

            var filter = new IrocaPreviewFilter();
            var plain = GroupOf(filter.FindTargets(new ComputeContext("test")), mesh);
            component.shadowMatchMaterials.Add(mat);
            var matching = GroupOf(filter.FindTargets(new ComputeContext("test")), mesh);
            Assert.AreNotEqual(plain, matching, "設定を変えたのに同じグループ(NDMF がノードを作り直さない)");

            // レシピの出来上がりを映すとき: レシピの色に合わせる(このマテリアルが映す所を塗るのは、このゾーンだけ)。
            var zones = RecipeStore.LoadZones(recipe);
            var sample = zones[0].sampleColor;
            var target = zones[0].targetColor;
            Assert.IsTrue(ShadowColorMatch.Differs(blue, ShadowColorMatch.Compute(blue, sample, target)), "影が変わらない組で確かめている");
            var proxy = ProxyOf(mesh);
            var node = TestAssets.Wait(filter.Instantiate(matching, new List<(Renderer, Renderer)> { (mesh, proxy) },
                new ComputeContext("node")));
            try {
                Assert.AreNotSame(mat, proxy.sharedMaterial);
                AssertColor(ShadowColorMatch.Compute(blue, sample, target), proxy.sharedMaterial.GetColor("_ShadowColor"), "レシピの色に合っていない");
                AssertColor(blue, mat.GetColor("_ShadowColor"), "元のマテリアルを書き換えた");
            } finally {
                node.Dispose();
            }

            // ウィンドウで編集中: ウィンドウの色に追従し、NDMF の作り直しは要らない。どのゾーンがどこを塗るかはプレビューの
            // 確定段が知らせる(ここでは、レシピの計算が記録したものを渡す)。
            LivePreview.SetTarget(src, recipe);
            LivePreview.SetShadowShares(src, RecipeZoneShares.Get(recipe, computeIfMissing: true));
            zones[0].targetColor = new Color(1f, 0.8f, 0.8f);
            LivePreview.SetShadowZoneColors(zones);
            var liveProxy = ProxyOf(mesh);
            var liveNode = TestAssets.Wait(filter.Instantiate(GroupOf(filter.FindTargets(new ComputeContext("test")), mesh),
                new List<(Renderer, Renderer)> { (mesh, liveProxy) }, new ComputeContext("node")));
            try {
                liveNode.OnFrame(mesh, liveProxy);
                var clone = liveProxy.sharedMaterial;
                AssertColor(ShadowColorMatch.Compute(blue, sample, new Color(1f, 0.8f, 0.8f)), clone.GetColor("_ShadowColor"), "ウィンドウの色に合っていない");

                zones[0].targetColor = target;
                LivePreview.SetShadowZoneColors(zones);
                liveNode.OnFrame(mesh, liveProxy);
                AssertColor(ShadowColorMatch.Compute(blue, sample, target), clone.GetColor("_ShadowColor"), "色の変更に追従していない");

                LivePreview.SetShadowZoneColors(null);
                liveNode.OnFrame(mesh, liveProxy);
                AssertColor(blue, clone.GetColor("_ShadowColor"), "色が決まらなくなったら元の影の色へ戻す");
                Assert.IsInstanceOf<RenderTexture>(clone.mainTexture, "テクスチャまで戻した");
            } finally {
                liveNode.Dispose();
                LivePreview.SetShadowZoneColors(null);
                LivePreview.SetShadowShares(src, null);
            }
        }

        // 登録前(「Iroca Recolor」が無い): ウィンドウが保留している影の色の設定で、ライブの複製の影の色をウィンドウの色に合わせる。
        // 保留が変わったら別のグループになる(NDMF がノードを作り直す)。
        [Test]
        public void PendingShadowMatch_BeforeRegistering_MatchesTheLiveClone() {
            var shader = Shader.Find("lilToon");
            if (shader == null) {
                Assert.Ignore("lilToon が入っていないホスト");
            }
            var (src, _) = SourceAndMaterial();
            var mat = Track(new Material(shader));
            mat.SetTexture(MaterialColorSettings.MainTextureProperty(mat), src);
            mat.SetFloat("_UseShadow", 1f);
            // 赤い布に合わせた赤みの影(上の ShadowMatch_AppliesToTheCloneOnly_AndFollowsTheWindow と同じ組)。
            var reddish = new Color(0.85f, 0.62f, 0.6f, 1f);
            mat.SetColor("_ShadowColor", reddish);
            var mesh = Mesh("mesh", mat, AvatarRoot());
            // どのゾーンがどこを塗るかと色は、登録していないレシピの計算で作る(ウィンドウのプレビューの確定段の代わり)。
            var recipe = RedToGreen(src);
            var zones = RecipeStore.LoadZones(recipe);
            var sample = zones[0].sampleColor;
            var target = zones[0].targetColor;

            var filter = new IrocaPreviewFilter();
            LivePreview.SetTarget(src, null);
            var plain = GroupOf(filter.FindTargets(new ComputeContext("test")), mesh);
            Assert.IsNotNull(plain, "テストの前提: 登録前のライブの対象になる");
            LivePreview.SetTarget(src, null, new[] { mat });
            var matching = GroupOf(filter.FindTargets(new ComputeContext("test")), mesh);
            Assert.AreNotEqual(plain, matching, "保留を変えたのに同じグループ(NDMF がノードを作り直さない)");

            LivePreview.SetShadowShares(src, RecipeZoneShares.Get(recipe, computeIfMissing: true));
            LivePreview.SetShadowZoneColors(zones);
            var proxy = ProxyOf(mesh);
            var node = TestAssets.Wait(filter.Instantiate(matching, new List<(Renderer, Renderer)> { (mesh, proxy) },
                new ComputeContext("node")));
            try {
                node.OnFrame(mesh, proxy);
                var clone = proxy.sharedMaterial;
                Assert.AreNotSame(mat, clone);
                Assert.IsInstanceOf<RenderTexture>(clone.mainTexture, "ライブを映していない");
                AssertColor(ShadowColorMatch.Compute(reddish, sample, target), clone.GetColor("_ShadowColor"), "保留した影の色が合っていない");
                AssertColor(reddish, mat.GetColor("_ShadowColor"), "元のマテリアルを書き換えた");
            } finally {
                node.Dispose();
                LivePreview.SetShadowZoneColors(null);
                LivePreview.SetShadowShares(src, null);
            }
        }

        [Test]
        public void Registered_ShowsTheRecipeOnlyInsideTheComponent() {
            var (src, mat) = SourceAndMaterial();
            var avatar = AvatarRoot();
            var inside = Mesh("inside", mat, avatar);
            var outside = Mesh("outside", mat);
            var recipe = RedToGreen(src);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(recipe);

            var filter = new IrocaPreviewFilter();
            var groups = filter.FindTargets(new ComputeContext("test"));
            Assert.IsNull(GroupOf(groups, outside), "範囲外(ビルドでも変わらない)に映している");
            var group = GroupOf(groups, inside);
            Assert.IsNotNull(group);

            var proxy = ProxyOf(inside);
            var instantiating = filter.Instantiate(group, new List<(Renderer, Renderer)> { (inside, proxy) },
                new ComputeContext("node"));
            // 初めて映すレシピは作りかけ。出来上がるまでプロキシに触らない(NDMF は前の表示を出し続ける)。
            Assert.IsFalse(instantiating.IsCompleted, "レシピを作り終えるまでエディタを止めた");
            Assert.AreSame(mat, proxy.sharedMaterial, "出来上がる前に差し替えた");
            var node = TestAssets.Wait(instantiating);
            try {
                var tex = proxy.sharedMaterial.mainTexture as Texture2D;
                Assert.IsNotNull(tex, "レシピの出来上がり(Texture2D)が入っていない");
                Assert.IsTrue(tex.name.EndsWith("(Iroca)"), tex.name);
                Assert.AreEqual((src.width, src.height, src.format), (tex.width, tex.height, tex.format),
                    "非破壊ビルドと同じテクスチャになっていない");
            } finally {
                node.Dispose();
            }

            // ウィンドウがこのレシピを編集し始めたら、同じ範囲にライブを映す(差し替え先が変わるので別のグループになる)。
            LivePreview.SetTarget(src, recipe);
            var liveGroup = GroupOf(filter.FindTargets(new ComputeContext("test")), inside);
            Assert.IsNotNull(liveGroup);
            Assert.AreNotEqual(group, liveGroup, "差し替え先が変わったのに同じグループ(NDMF がノードを作り直さない)");
            var liveNode = TestAssets.Wait(filter.Instantiate(liveGroup,
                new List<(Renderer, Renderer)> { (inside, ProxyOf(inside)) }, new ComputeContext("node")));
            try {
                Assert.AreEqual(1, LivePreview.RefCount(src), "編集中のレシピの範囲にライブを映していない");
            } finally {
                liveNode.Dispose();
            }
        }

        // VRChat SDK のアバターの目印(VRCAvatarDescriptor)。テストは SDK を参照しないので名前で探す(無いホストでは null)。
        private static System.Type DescriptorType() {
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) {
                var t = a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false);
                if (t != null) {
                    return t;
                }
            }
            return null;
        }

        // アバターの外の Iroca Recolor はビルドで反映されないので、シーンにも映さない(アバターの中に入れば映す)。
        [Test]
        public void ComponentOutsideAnAvatar_IsNotShown_UntilItIsInside() {
            var descriptor = DescriptorType();
            if (descriptor == null) {
                Assert.Ignore("VRChat SDK の無いホストでは、アバターの内側かを見分けない");
            }
            var (src, mat) = SourceAndMaterial();
            var root = Track(new GameObject("avatar"));
            var outfit = Track(new GameObject("outfit"));
            outfit.transform.SetParent(root.transform, false);
            var mesh = Mesh("mesh", mat, outfit);
            outfit.AddComponent<IrocaRecolor>().recipes.Add(RedToGreen(src));

            var filter = new IrocaPreviewFilter();
            Assert.IsNull(GroupOf(filter.FindTargets(new ComputeContext("test")), mesh),
                "アバターの外の部品(アップロードでは効かない)を映した");

            root.AddComponent(descriptor);
            Assert.IsNotNull(GroupOf(filter.FindTargets(new ComputeContext("test")), mesh), "アバターの中に入ったのに映さない");
        }

        // 上流のツール(MA の Material Setter など)が、プロキシの素材を元テクスチャを使うものへ差し替えた場合。NDMF の対象選びからは
        // 差し替えが見えないので、範囲の Renderer にはすべてノードを付ける(範囲の外には付けない)。差し替えが無ければ何も変えない。
        [Test]
        public void MaterialSwappedUpstream_IsRecolored_AndNodesOnUnusedRenderersChangeNothing() {
            var (src, mat) = SourceAndMaterial();
            var plain = Track(new Material(Shader.Find("Standard")) { name = "plain" });
            var avatar = AvatarRoot();
            var uses = Mesh("uses", mat, avatar);
            var swapped = Mesh("swapped", plain, avatar);   // 元は使っていない。上流が src の素材へ差し替える
            var untouched = Mesh("untouched", plain, avatar);
            var outside = Mesh("outside", plain);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(RedToGreen(src));

            var filter = new IrocaPreviewFilter();
            var groups = filter.FindTargets(new ComputeContext("test"));
            Assert.AreEqual(3, groups.Count, "範囲の Renderer の数だけノードを付ける(範囲の外には付けない)");
            Assert.IsNull(GroupOf(groups, outside));

            // 上流がプロキシの素材を差し替えた: 色替えが映る。
            var swappedProxy = ProxyOf(swapped);
            swappedProxy.sharedMaterial = mat;
            var swappedNode = TestAssets.Wait(filter.Instantiate(GroupOf(groups, swapped),
                new List<(Renderer, Renderer)> { (swapped, swappedProxy) }, new ComputeContext("node")));
            try {
                var tex = swappedProxy.sharedMaterial.mainTexture;
                Assert.IsTrue(tex != null && tex.name.EndsWith("(Iroca)"), $"上流で差し替えた素材に色替えが映らない: {tex}");
                Assert.AreSame(plain, swapped.sharedMaterial, "元の Renderer を書き換えた");
            } finally {
                swappedNode.Dispose();
            }

            // 差し替えが無い: ノードは何も変えない(毎フレームの差し替え直しでも)。
            var untouchedProxy = ProxyOf(untouched);
            var untouchedNode = TestAssets.Wait(filter.Instantiate(GroupOf(groups, untouched),
                new List<(Renderer, Renderer)> { (untouched, untouchedProxy) }, new ComputeContext("node")));
            try {
                Assert.AreSame(plain, untouchedProxy.sharedMaterial, "使っていない素材を差し替えた");
                untouchedNode.OnFrame(untouched, untouchedProxy);
                Assert.AreSame(plain, untouchedProxy.sharedMaterial, "毎フレームの差し替え直しで変えた");
                Assert.AreEqual((RenderAspects)0, untouchedNode.WhatChanged);
            } finally {
                untouchedNode.Dispose();
            }
        }

        // 入れ子の内側のレシピのゾーンがすべて無効なら、その範囲は元の色のまま映す(ビルドと同じ。外側の色で塗らない)。
        [Test]
        public void InnerRecipeWithNoEnabledZones_ShowsItsScopeInTheOriginalColor() {
            var (src, mat) = SourceAndMaterial();
            var avatar = AvatarRoot();
            var hair = Mesh("hair", mat, avatar);
            var accessory = Track(new GameObject("accessory"));
            accessory.transform.SetParent(avatar.transform, false);
            var inside = Mesh("accessoryMesh", mat, accessory);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(RedToGreen(src));
            var off = RedToGreen(src);
            var state = RecipeStore.Load(off);
            state.zones[0].enabled = false;
            RecipeStore.Save(off, state);
            accessory.AddComponent<IrocaRecolor>().recipes.Add(off);

            var filter = new IrocaPreviewFilter();
            var groups = filter.FindTargets(new ComputeContext("test"));
            var hairGroup = GroupOf(groups, hair);
            Assert.IsNotNull(hairGroup);
            var hairProxy = ProxyOf(hair);
            var hairNode = TestAssets.Wait(filter.Instantiate(hairGroup, new List<(Renderer, Renderer)> { (hair, hairProxy) },
                new ComputeContext("node")));
            try {
                var tex = hairProxy.sharedMaterial.mainTexture;
                Assert.IsTrue(tex != null && tex.name.EndsWith("(Iroca)"), $"外側の範囲に外側のレシピが映っていない: {tex}");
            } finally {
                hairNode.Dispose();
            }

            var insideGroup = GroupOf(groups, inside);
            if (insideGroup == null) {
                return;   // 映すものが無い(元の色のまま)
            }
            var insideProxy = ProxyOf(inside);
            var insideNode = TestAssets.Wait(filter.Instantiate(insideGroup,
                new List<(Renderer, Renderer)> { (inside, insideProxy) }, new ComputeContext("node")));
            try {
                Assert.AreSame(mat, insideProxy.sharedMaterial, "内側(ゾーンがすべて無効)の範囲に外側の色を映した");
            } finally {
                insideNode.Dispose();
            }
        }

        [Test]
        public void MaterialGoneWhileWaitingForTheRecipe_TheNodeStillFinishes() {
            // NDMF は全部のノードがそろってから次の表示へ切り替えるので、ノードが終わらないと
            // ほかのツールの分も含めてシーンのプレビューが止まる。
            var (src, mat) = SourceAndMaterial();
            var avatar = AvatarRoot();
            var inside = Mesh("inside", mat, avatar);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(RedToGreen(src));

            var filter = new IrocaPreviewFilter();
            var group = GroupOf(filter.FindTargets(new ComputeContext("test")), inside);
            var proxy = ProxyOf(inside);
            var instantiating = filter.Instantiate(group, new List<(Renderer, Renderer)> { (inside, proxy) },
                new ComputeContext("node"));
            Assert.IsFalse(instantiating.IsCompleted, "テストの前提(初めて映すレシピは作りかけ)が崩れている");
            Object.DestroyImmediate(mat);   // 待っている間に借りたマテリアルが消えた
            var node = TestAssets.Wait(instantiating);
            node.Dispose();
        }

        [Test]
        public void OneComponentWithSeveralRecipes_ShowsEachTexture() {
            string pathA = _assets.WritePng("a", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            string pathB = _assets.WritePng("b", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var texA = AssetDatabase.LoadAssetAtPath<Texture2D>(pathA);
            var texB = AssetDatabase.LoadAssetAtPath<Texture2D>(pathB);
            var avatar = AvatarRoot();
            var a = Mesh("a", Track(new Material(Shader.Find("Standard")) { mainTexture = texA }), avatar);
            var b = Mesh("b", Track(new Material(Shader.Find("Standard")) { mainTexture = texB }), avatar);
            var c = avatar.AddComponent<IrocaRecolor>();
            c.recipes.Add(RedToGreen(texA));
            c.recipes.Add(RedToGreen(texB));

            var filter = new IrocaPreviewFilter();
            var groups = filter.FindTargets(new ComputeContext("test"));
            foreach (var r in new[] { a, b }) {
                var group = GroupOf(groups, r);
                Assert.IsNotNull(group, $"{r.name}: 2 つ目以降のレシピのテクスチャが対象にならない");
                var proxy = ProxyOf(r);
                var node = TestAssets.Wait(filter.Instantiate(group, new List<(Renderer, Renderer)> { (r, proxy) },
                    new ComputeContext("node")));
                try {
                    var tex = proxy.sharedMaterial.mainTexture;
                    Assert.IsTrue(tex != null && tex.name.EndsWith("(Iroca)"), $"{r.name}: {tex}");
                } finally {
                    node.Dispose();
                }
            }
        }

        [Test]
        public void ReimportingASource_RebuildsOnlyTheNodesThatUseIt() {
            // 元テクスチャの取り込み直しで作り直すのは、そのテクスチャを借りているノードだけ。どれか 1 枚の取り込み直しで全部の
            // ノードを作り直すと、同じ Renderer に掛かる後段のツールのプレビューまで作り直しが連鎖する。
            var (srcA, matA) = SourceAndMaterial();
            string pathB = _assets.WritePng("srcB", TestAssets.Solid(W, H, new Color32(200, 40, 40, 255)), W, H);
            var srcB = AssetDatabase.LoadAssetAtPath<Texture2D>(pathB);
            var matB = Track(new Material(Shader.Find("Standard")) { mainTexture = srcB });
            var avatar = AvatarRoot();
            var meshA = Mesh("a", matA, avatar);
            var meshB = Mesh("b", matB, avatar);
            var recolor = avatar.AddComponent<IrocaRecolor>();
            recolor.recipes.Add(RedToGreen(srcA));
            recolor.recipes.Add(RedToGreen(srcB));

            int watchedBefore = IrocaPreviewFilter.WatchedSourceCount;
            var filter = new IrocaPreviewFilter();
            var groups = filter.FindTargets(new ComputeContext("test"));
            var groupA = GroupOf(groups, meshA);
            var groupB = GroupOf(groups, meshB);
            Assert.IsNotNull(groupA);
            Assert.IsNotNull(groupB);
            var contextA = new ComputeContext("nodeA");
            var contextB = new ComputeContext("nodeB");
            var nodeA = TestAssets.Wait(filter.Instantiate(groupA,
                new List<(Renderer, Renderer)> { (meshA, ProxyOf(meshA)) }, contextA));
            var nodeB = TestAssets.Wait(filter.Instantiate(groupB,
                new List<(Renderer, Renderer)> { (meshB, ProxyOf(meshB)) }, contextB));
            try {
                Assert.AreEqual(watchedBefore + 2, IrocaPreviewFilter.WatchedSourceCount, "借りた元テクスチャを見張っていない");
                IrocaPreviewFilter.OnAssetsImported(new[] { "Assets/NoSuchFolder/unrelated.png" });
                ComputeContext.FlushInvalidates();
                Assert.IsFalse(contextA.IsInvalidated, "関係ないアセットの取り込みでノードを作り直させた");
                Assert.IsFalse(contextB.IsInvalidated, "関係ないアセットの取り込みでノードを作り直させた");

                IrocaPreviewFilter.OnAssetsImported(new[] { pathB });
                ComputeContext.FlushInvalidates();
                Assert.IsTrue(contextB.IsInvalidated, "元テクスチャが取り込み直されたのに、ノードを作り直させない");
                Assert.IsFalse(contextA.IsInvalidated, "別のテクスチャの取り込み直しで、このノードまで作り直させた");
            } finally {
                nodeA.Dispose();
                nodeB.Dispose();
            }
            Assert.AreEqual(watchedBefore, IrocaPreviewFilter.WatchedSourceCount, "ノードを捨てた後も元テクスチャを見張り続けている");
        }

        [Test]
        public void ChangingWhatTheWindowEdits_InvalidatesThePreview() {
            var (src, mat) = SourceAndMaterial();
            Mesh("mesh", mat);
            LivePreview.SetTarget(src, null);

            var ctx = new ComputeContext("test");
            new IrocaPreviewFilter().FindTargets(ctx);
            Assert.IsFalse(ctx.IsInvalidated);
            LivePreview.SetTarget(null, null);
            ComputeContext.FlushInvalidates();
            Assert.IsTrue(ctx.IsInvalidated, "ウィンドウの編集対象が変わっても NDMF が対象を選び直さない");
        }

        [Test]
        public void OpeningAnUnrelatedTexture_KeepsTheGroupAndTheNode() {
            // ウィンドウで関係ないテクスチャを開いても、この Renderer の差し替え先は変わらない。グループが等しければ
            // NDMF はノードを使い回し、ノード自身もウィンドウの編集対象を監視しない(後段のツールまで作り直させない)。
            var (src, mat) = SourceAndMaterial();
            var avatar = AvatarRoot();
            var inside = Mesh("inside", mat, avatar);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(RedToGreen(src));

            var filter = new IrocaPreviewFilter();
            var group = GroupOf(filter.FindTargets(new ComputeContext("test")), inside);
            Assert.IsNotNull(group);
            var nodeContext = new ComputeContext("node");
            var node = TestAssets.Wait(filter.Instantiate(group,
                new List<(Renderer, Renderer)> { (inside, ProxyOf(inside)) }, nodeContext));
            try {
                string otherPath = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(10, 10, 200, 255)), W, H);
                LivePreview.SetTarget(AssetDatabase.LoadAssetAtPath<Texture2D>(otherPath), null);
                ComputeContext.FlushInvalidates();
                Assert.IsFalse(nodeContext.IsInvalidated, "関係ないテクスチャを開いただけでノードを作り直させた");
                var again = GroupOf(filter.FindTargets(new ComputeContext("test")), inside);
                Assert.AreEqual(group, again, "差し替え先が同じなのに別のグループになった(NDMF がノードを作り直す)");
            } finally {
                node.Dispose();
            }
        }

        [Test]
        public void Replacements_AreRegisteredAsTheOriginals_ForDownstreamTools() {
            // TexTransTool の MaterialModifier などは、指定されたマテリアル・テクスチャと「置き換え前が同じもの」を
            // NDMF の登録簿で探す。複製したマテリアルとレシピの出来上がりを、ノードを作るときの登録簿に知らせる。
            var (src, mat) = SourceAndMaterial();
            var avatar = AvatarRoot();
            var inside = Mesh("inside", mat, avatar);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(RedToGreen(src));
            var filter = new IrocaPreviewFilter();
            var group = GroupOf(filter.FindTargets(new ComputeContext("test")), inside);
            Assert.IsNotNull(group);

            var registry = new ObjectRegistry(null);
            var proxy = ProxyOf(inside);
            Task<IRenderFilterNode> instantiating;
            // NDMF はノードを作る間だけ登録簿を有効にする。レシピを待って後から差し替えても、覚えておいた登録簿に知らせる。
            using (new ObjectRegistryScope(registry)) {
                instantiating = filter.Instantiate(group, new List<(Renderer, Renderer)> { (inside, proxy) },
                    new ComputeContext("node"));
            }
            var node = TestAssets.Wait(instantiating);
            try {
                IObjectRegistry r = registry;
                var clone = proxy.sharedMaterial;
                Assert.AreNotSame(mat, clone);
                Assert.AreEqual(r.GetReference(mat), r.GetReference(clone, false),
                    "複製したマテリアルを元のマテリアルとして登録していない");
                var tex = clone.mainTexture;
                Assert.IsTrue(tex != null && tex.name.EndsWith("(Iroca)"), $"{tex}");
                Assert.AreEqual(r.GetReference(src), r.GetReference(tex, false),
                    "レシピの出来上がりを元テクスチャとして登録していない");
            } finally {
                node.Dispose();
            }
        }

        // 登録済みのレシピを映すノードを、作りかけのまま作る(NDMF の Instantiate と同じ呼び方)。
        private (Task<IRenderFilterNode> instantiating, ComputeContext context, Renderer proxy, Material mat,
            Texture2D src, IrocaRecipe recipe) WaitingNode() {
            var (src, mat) = SourceAndMaterial();
            var avatar = AvatarRoot();
            var inside = Mesh("inside", mat, avatar);
            var recipe = RedToGreen(src);
            avatar.AddComponent<IrocaRecolor>().recipes.Add(recipe);
            var filter = new IrocaPreviewFilter();
            var group = GroupOf(filter.FindTargets(new ComputeContext("test")), inside);
            Assert.IsNotNull(group);
            var context = new ComputeContext("node");
            var proxy = ProxyOf(inside);
            var instantiating = filter.Instantiate(group, new List<(Renderer, Renderer)> { (inside, proxy) }, context);
            Assert.IsFalse(instantiating.IsCompleted, "テストの前提(初めて映すレシピは作りかけ)が崩れている");
            return (instantiating, context, proxy, mat, src, recipe);
        }

        [Test]
        public void RecipeChangedWhileWaiting_TheObsoleteBuildIsDropped_AndTheNodeFinishesAtOnce() {
            // NDMF は作りかけのパイプラインを最後まで待ってから作り直す。待っている間にレシピの中身が変わったら
            // (鍵が変わる)、このノードだけが待っている作りかけは取り消し、元のテクスチャのまますぐ終わらせる。
            var (instantiating, context, proxy, mat, src, recipe) = WaitingNode();
            string oldCache = RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src));
            var state = RecipeStore.Load(recipe);
            state.zones[0].targetColor = new Color(0.2f, 0.2f, 0.9f);
            RecipeStore.Save(recipe, state);
            _cacheFiles.Add(RecipeTextureBuilder.CachePath(RecipeTextureBuilder.CacheKey(recipe, src)));
            context.Invalidate();   // NDMF はレシピの中身の変化を、ノードの文脈の無効化で知らせる
            ComputeContext.FlushInvalidates();
            var node = TestAssets.Wait(instantiating);
            try {
                Assert.AreSame(mat, proxy.sharedMaterial, "要らなくなったレシピの出来上がりを差し込んだ");
                Assert.IsFalse(System.IO.File.Exists(oldCache), "取り消した計算をキャッシュに書いた");
            } finally {
                node.Dispose();
            }
        }

        [Test]
        public void InvalidatedWhileWaiting_ButTheSameRecipeIsStillNeeded_KeepsWaiting() {
            // 素材の差し替えなどでノードが作り直されても、鍵が同じなら作り直したノードがまた使うので取り消さない
            // (取り消すと初めから計算し直すことになる)。
            var (instantiating, context, proxy, _, _, _) = WaitingNode();
            context.Invalidate();
            ComputeContext.FlushInvalidates();
            var node = TestAssets.Wait(instantiating);
            try {
                var tex = proxy.sharedMaterial.mainTexture;
                Assert.IsTrue(tex != null && tex.name.EndsWith("(Iroca)"), $"まだ要る作りかけを取り消した: {tex}");
            } finally {
                node.Dispose();
            }
        }

        [Test]
        public void WindowStartsEditingTheRecipeWhileWaiting_TheBuildIsDropped() {
            // ウィンドウがこのレシピを編集し始めたら、この Renderer にはライブを映すので、レシピの出来上がりは要らない。
            var (instantiating, context, proxy, mat, src, recipe) = WaitingNode();
            LivePreview.SetTarget(src, recipe);
            ComputeContext.FlushInvalidates();
            Assert.IsTrue(context.IsInvalidated, "ウィンドウがこのレシピを編集し始めたのに、ノードを作り直させない");
            var node = TestAssets.Wait(instantiating);
            try {
                Assert.AreSame(mat, proxy.sharedMaterial, "ライブに替わるのに、レシピの出来上がりを待って差し込んだ");
            } finally {
                node.Dispose();
            }
        }

        [Test]
        public void Refresh_ReusesTheNodeOnlyWhenNothingItUsesChanged() {
            var (src, mat) = SourceAndMaterial();
            var renderer = Mesh("mesh", mat);
            LivePreview.SetTarget(src, null);
            var filter = new IrocaPreviewFilter();
            var group = GroupOf(filter.FindTargets(new ComputeContext("test")), renderer);
            var context = new ComputeContext("node");
            var node = TestAssets.Wait(filter.Instantiate(group,
                new List<(Renderer, Renderer)> { (renderer, ProxyOf(renderer)) }, context));
            try {
                // 上流でブレンドシェイプ・メッシュだけが変わった: 同じ複製を新しいプロキシへ差し直して使い回す。
                var proxy = ProxyOf(renderer);
                var next = new ComputeContext("refresh");
                var reused = TestAssets.Wait(node.Refresh(new List<(Renderer, Renderer)> { (renderer, proxy) }, next,
                    RenderAspects.Shapes | RenderAspects.Mesh));
                Assert.AreSame(node, reused, "マテリアルに関係ない変化で作り直させた");
                Assert.AreEqual((RenderAspects)0, reused.WhatChanged, "使い回したのに後段へ変化を伝えた");
                Assert.AreNotSame(mat, proxy.sharedMaterial, "新しいプロキシに差し直していない");

                // 上流でマテリアルが変わった: 作り直してもらう。
                Assert.IsNull(TestAssets.Wait(node.Refresh(new List<(Renderer, Renderer)> { (renderer, ProxyOf(renderer)) },
                    new ComputeContext("refresh"), RenderAspects.Material)), "上流のマテリアルが変わったのに使い回した");

                // 元の Renderer の素材が変わった(アニメーションのプレビューなど): 作り直してもらう。
                var other = Track(new Material(Shader.Find("Standard")) { mainTexture = src });
                renderer.sharedMaterial = other;
                Assert.IsNull(TestAssets.Wait(node.Refresh(new List<(Renderer, Renderer)> { (renderer, ProxyOf(renderer)) },
                    new ComputeContext("refresh"), RenderAspects.Shapes)), "元の素材が変わったのに使い回した");
                renderer.sharedMaterial = mat;

                // 自分の入力が変わって無効になった(差し替えの変化は 0 で呼ばれる): 作り直してもらう。
                next.Invalidate();
                ComputeContext.FlushInvalidates();
                Assert.IsNull(TestAssets.Wait(node.Refresh(new List<(Renderer, Renderer)> { (renderer, ProxyOf(renderer)) },
                    new ComputeContext("refresh"), 0)), "入力が変わったのに使い回した");
            } finally {
                node.Dispose();
            }
        }
    }
}
#endif
