// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 「アバターに非破壊で登録」でコンポーネントが増えないこと: 同じオブジェクトへの登録は 1 つの
    /// <see cref="IrocaRecolor"/> にレシピを足し、同じテクスチャは置き換え、旧版で複数付いていたら
    /// 1 つにまとめる(結果は変えない・1 回の Undo で戻る)。旧版の保存形式(1 コンポーネント = 1 レシピ)の読み込み。
    /// </summary>
    public class RecipeRegistrationTests {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown() {
            foreach (var o in _created) {
                if (o == null) {
                    continue;
                }
                // 登録は Undo に記録する。記録を残したまま消すと、あとで Undo を巻き戻したとき
                // (テストランナーの後始末を含む)に空の GameObject として復活し、開いているシーンに残る。
                if (o is GameObject go) {
                    foreach (var c in go.GetComponents<Component>()) {
                        Undo.ClearUndo(c);
                    }
                }
                Undo.ClearUndo(o);
                Object.DestroyImmediate(o);
            }
            _created.Clear();
        }

        private T Track<T>(T o) where T : Object { _created.Add(o); return o; }

        // 選んだオブジェクトがアバターの外(複数のアバターをまとめた親など)なら、登録先にしない。
        [Test]
        public void SuggestTarget_SelectionOutsideAnAvatar_IsNotATarget() {
            if (DescriptorType() == null) {
                Assert.Ignore("VRChat SDK の無いホストでは、アバターの内側かを見分けない");
            }
            var group = Track(new GameObject("avatars"));
            var avatar = AvatarRoot("avatar");
            avatar.transform.SetParent(group.transform, false);
            var outfit = Track(new GameObject("outfit"));
            outfit.transform.SetParent(avatar.transform, false);

            Assert.IsNull(RecipeRegistration.SuggestTarget(null, group), "アバターの外の親を登録先にした");
            Assert.AreSame(avatar, RecipeRegistration.SuggestTarget(null, avatar));
            Assert.AreSame(outfit, RecipeRegistration.SuggestTarget(null, outfit));
        }

        private Texture2D Tex(string name) => Track(new Texture2D(2, 2) { name = name });

        private IrocaRecipe Recipe(string name, Texture2D source) {
            var r = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            r.name = name;
            r.sourceTexture = source;
            return r;
        }

        private GameObject Avatar() => Track(new GameObject("avatar"));

        // VRChat SDK のアバターの目印(VRCAvatarDescriptor)。テストは SDK を参照しないので名前で探す。
        // SDK の無いホストでは null(登録先の候補は、アバターの内側かを見分けない)。
        private static System.Type DescriptorType() {
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) {
                var t = a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false);
                if (t != null) {
                    return t;
                }
            }
            return null;
        }

        /// <summary>アバターのルート(SDK があれば Avatar Descriptor を付ける)。</summary>
        private GameObject AvatarRoot(string name) {
            var go = Track(new GameObject(name));
            var descriptor = DescriptorType();
            if (descriptor != null) {
                go.AddComponent(descriptor);
            }
            return go;
        }

        [Test]
        public void Attach_AddsToTheExistingComponent() {
            var go = Avatar();
            var rA = Recipe("a", Tex("a"));
            var rB = Recipe("b", Tex("b"));

            var c1 = RecipeRegistration.Attach(go, rA);
            var c2 = RecipeRegistration.Attach(go, rB);
            var c3 = RecipeRegistration.Attach(go, rA);   // 登録し直し(同じレシピ)

            Assert.AreSame(c1, c2);
            Assert.AreSame(c1, c3);
            Assert.AreEqual(1, go.GetComponents<IrocaRecolor>().Length, "登録のたびにコンポーネントが増えた");
            CollectionAssert.AreEqual(new[] { rA, rB }, c1.recipes);
        }

        [Test]
        public void Attach_SameTextureReplacesInPlace_AndDescribeSaysSo() {
            var go = Avatar();
            var texA = Tex("a");
            var rA = Recipe("a", texA);
            var rB = Recipe("b", Tex("b"));
            var rA2 = Recipe("a2", texA);
            RecipeRegistration.Attach(go, rA);
            RecipeRegistration.Attach(go, rB);

            RecipeRegistration.Describe(go, texA, rA2, out var replaced, out int components);
            Assert.AreSame(rA, replaced, "置き換えるレシピを確認画面に出せない");
            Assert.AreEqual(1, components);
            Assert.AreSame(rA, RecipeRegistration.ExistingFor(go, texA));

            var c = RecipeRegistration.Attach(go, rA2);
            CollectionAssert.AreEqual(new[] { rA2, rB }, c.recipes, "同じテクスチャはその場所で置き換える");

            RecipeRegistration.Describe(go, texA, rA2, out var none, out _);
            Assert.IsNull(none, "登録済みのレシピなのに置き換えると言っている");
        }

        [Test]
        public void Attach_MergesOldDuplicateComponents_InOneUndoStep() {
            var go = Avatar();
            var texA = Tex("a");
            var rA = Recipe("a", texA);
            var rB = Recipe("b", Tex("b"));
            var rA2 = Recipe("a2", texA);   // 旧版で同じテクスチャを 2 回登録していた(ビルドでは先の rA だけが効く)
            var rC = Recipe("c", Tex("c"));
            go.AddComponent<IrocaRecolor>().recipes.Add(rA);
            go.AddComponent<IrocaRecolor>().recipes.Add(rB);
            go.AddComponent<IrocaRecolor>().recipes.Add(rA2);

            RecipeRegistration.Describe(go, rC.sourceTexture, rC, out _, out int components);
            Assert.AreEqual(3, components);

            Undo.IncrementCurrentGroup();
            var c = RecipeRegistration.Attach(go, rC);
            var all = go.GetComponents<IrocaRecolor>();
            Assert.AreEqual(1, all.Length, "1 つにまとまっていない");
            Assert.AreSame(c, all[0]);
            CollectionAssert.AreEqual(new[] { rA, rB, rC }, c.recipes,
                "付いていた順に並べ、同じテクスチャは先のもの(ビルドで効いていた方)だけ残す");

            Undo.PerformUndo();
            var restored = go.GetComponents<IrocaRecolor>();
            Assert.AreEqual(3, restored.Length, "1 回の Undo で元に戻らない");
            CollectionAssert.AreEqual(new[] { rA }, restored[0].recipes);
        }

        private Material ShadowMat(string name, Texture2D main) =>
            Track(new Material(Shader.Find("Standard")) { name = name, mainTexture = main });

        // 2 つ目以降の「影の色を合わせる」設定は、そのコンポーネントから残ったレシピの分を引き継ぐ。1 回の Undo で戻る。
        [Test]
        public void MergeComponents_KeepsShadowMatchOfTheMergedRecipes_InOneUndoStep() {
            var go = Avatar();
            var texA = Tex("a");
            var texB = Tex("b");
            var mA = ShadowMat("mA", texA);
            var mB = ShadowMat("mB", texB);
            var c1 = go.AddComponent<IrocaRecolor>();
            c1.recipes.Add(Recipe("a", texA));
            c1.shadowMatchMaterials.Add(mA);
            var c2 = go.AddComponent<IrocaRecolor>();
            c2.recipes.Add(Recipe("b", texB));
            c2.shadowMatchMaterials.Add(mB);

            Undo.IncrementCurrentGroup();
            var keep = RecipeRegistration.MergeComponents(go);
            Assert.AreEqual(1, go.GetComponents<IrocaRecolor>().Length);
            CollectionAssert.AreEqual(new[] { mA, mB }, keep.shadowMatchMaterials, "2 つ目の影の色の設定が消えた");

            Undo.PerformUndo();
            var restored = go.GetComponents<IrocaRecolor>();
            Assert.AreEqual(2, restored.Length, "1 回の Undo で元に戻らない");
            CollectionAssert.AreEqual(new[] { mA }, restored[0].shadowMatchMaterials);
            CollectionAssert.AreEqual(new[] { mB }, restored[1].shadowMatchMaterials);
        }

        // 先のレシピに負けて落ちたレシピ(同じテクスチャ)の影の設定は、ビルドで使われていなかったので引き継がない。
        [Test]
        public void MergeComponents_DoesNotTakeShadowMatchOfADroppedRecipe() {
            var go = Avatar();
            var texA = Tex("a");
            var mA = ShadowMat("mA", texA);
            go.AddComponent<IrocaRecolor>().recipes.Add(Recipe("a", texA));
            var c2 = go.AddComponent<IrocaRecolor>();
            c2.recipes.Add(Recipe("a2", texA));
            c2.shadowMatchMaterials.Add(mA);

            var keep = RecipeRegistration.MergeComponents(go);
            Assert.AreEqual(1, keep.recipes.Count);
            CollectionAssert.IsEmpty(keep.shadowMatchMaterials, "負けて効いていなかった設定を新たに効かせた");
        }

        // 消えたレシピ(Missing)の欄はまとめても残す(ビルドを止める守り。空の欄だけ落とす)。
        [Test]
        public void MergeComponents_KeepsLostRecipeSlots() {
            var assets = TestAssets.Create();
            GameObject loaded = null;
            try {
                var (prefabPath, _) = LostRecipePrefab(assets, new[] { "alive" }, new[] { "lost", "empty" });
                loaded = PrefabUtility.LoadPrefabContents(prefabPath);
                var c2 = loaded.GetComponents<IrocaRecolor>()[1];
                Assert.IsTrue(NonDestructiveApplier.IsLostReference(c2, 0), "テストの前提(消えたレシピの欄)が崩れている");

                var keep = RecipeRegistration.MergeComponents(loaded);
                Assert.AreEqual(2, keep.recipes.Count, "空の欄を残した／消えたレシピの欄を落とした");
                Assert.IsNotNull(keep.recipes[0]);
                Assert.IsTrue(NonDestructiveApplier.IsLostReference(keep, 1), "消えたレシピの欄が残っていない(LostRecipe の守りが消える)");

                // 保存して読み直しても残る。
                PrefabUtility.SaveAsPrefabAsset(loaded, prefabPath);
                PrefabUtility.UnloadPrefabContents(loaded);
                loaded = PrefabUtility.LoadPrefabContents(prefabPath);
                var saved = loaded.GetComponents<IrocaRecolor>();
                Assert.AreEqual(1, saved.Length);
                Assert.IsTrue(NonDestructiveApplier.IsLostReference(saved[0], 1), "保存すると消えたレシピの欄が消えた");
            } finally {
                if (loaded != null) {
                    PrefabUtility.UnloadPrefabContents(loaded);
                }
                assets.Dispose();
            }
        }

        /// <summary>
        /// 消えたレシピ(Missing)の欄を持つプレハブ(利用者がレシピの .asset を消した状態。保存してから読み直すので、
        /// 欄は GUID で消えたアセットを指す)。<paramref name="first"/>・<paramref name="second"/>(null なら付けない)は
        /// コンポーネントごとの欄の並び: "alive" = 生きているレシピ、"lost" と "lost2" = 消えたレシピ、"empty" = 空の欄。
        /// 生きているレシピとその元テクスチャを返す。
        /// </summary>
        private static (string prefabPath, IrocaRecipe alive) LostRecipePrefab(TestAssets assets, string[] first,
            string[] second = null) {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                assets.WritePng("alive", TestAssets.Solid(4, 4, new Color32(200, 40, 40, 255)), 4, 4));
            var alive = ScriptableObject.CreateInstance<IrocaRecipe>();
            alive.sourceTexture = tex;
            AssetDatabase.CreateAsset(alive, assets.Folder + "/alive.asset");
            var lost = new Dictionary<string, IrocaRecipe>();
            foreach (var name in new[] { "lost", "lost2" }) {
                lost[name] = ScriptableObject.CreateInstance<IrocaRecipe>();
                AssetDatabase.CreateAsset(lost[name], assets.Folder + "/" + name + ".asset");
            }

            var go = new GameObject("avatar");
            try {
                foreach (var layout in new[] { first, second }) {
                    if (layout == null) {
                        continue;
                    }
                    var c = go.AddComponent<IrocaRecolor>();
                    foreach (var slot in layout) {
                        c.recipes.Add(slot == "alive" ? alive : slot == "empty" ? null : lost[slot]);
                    }
                }
                string prefabPath = assets.Folder + "/avatar.prefab";
                PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
                foreach (var name in lost.Keys) {
                    AssetDatabase.DeleteAsset(assets.Folder + "/" + name + ".asset");
                }
                return (prefabPath, alive);
            } finally {
                Object.DestroyImmediate(go);
            }
        }

        private IrocaRecipe OtherRecipe(TestAssets assets) {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                assets.WritePng("other", TestAssets.Solid(4, 4, new Color32(40, 40, 200, 255)), 4, 4));
            return Recipe("other", tex);
        }

        // ウィンドウの登録(確認を取る)は、消えたレシピの欄を外す: 足すレシピは最初の消えた欄の位置へ入り、残りは外れる(同じ Undo)。
        // ビルドのエラーの案内どおり登録し直しても、欄が残って止まり続けないように。
        [Test]
        public void Attach_ReplaceLost_PutsTheRecipeAtTheFirstLostSlot_AndRemovesTheRest_InOneUndoStep() {
            var assets = TestAssets.Create();
            try {
                var (prefabPath, alive) = LostRecipePrefab(assets, new[] { "lost", "alive", "lost2" });
                var instance = Track((GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)));
                var c = instance.GetComponent<IrocaRecolor>();
                Assert.AreEqual(2, RecipeRegistration.LostSlots(instance), "テストの前提(消えたレシピの欄が 2 つ)が崩れている");
                var other = OtherRecipe(assets);
                var plan = RegistrationService.Describe(instance, other.sourceTexture, other);
                Assert.AreEqual(2, plan.lostSlots, "確認画面に出す消えた欄の数");
                StringAssert.Contains(string.Format(Localization.RegisterLostSlotsFormat, 2),
                    IrocaWindow.RegisterMessage(plan, "recipe", overwritesRecipe: false), "確認画面で消えた欄を外すと知らせていない");

                Undo.IncrementCurrentGroup();
                RegistrationService.SwitchAndAttach(plan, other, keepShared: false, out var attached, replaceLost: true);
                Assert.AreSame(c, attached);
                Assert.AreEqual(2, c.recipes.Count);
                Assert.AreSame(other, c.recipes[0], "足したレシピが最初の消えた欄の位置に入っていない");
                Assert.AreEqual(alive.name, c.recipes[1].name);
                Assert.AreEqual(0, RecipeRegistration.LostSlots(instance), "消えたレシピの欄が残った(ビルドが止まり続ける)");

                Undo.PerformUndo();
                Assert.AreEqual(2, RecipeRegistration.LostSlots(instance), "1 回の Undo で消えたレシピの欄が戻らない");
                Assert.AreEqual(3, c.recipes.Count);
                Assert.IsTrue(NonDestructiveApplier.IsLostReference(c, 0));
                Assert.IsTrue(NonDestructiveApplier.IsLostReference(c, 2));
            } finally {
                assets.Dispose();
            }
        }

        // 置き換えでも外す(同じテクスチャのレシピはその場所で置き換え、消えた欄はすべて外れる)。
        [Test]
        public void Attach_ReplaceLost_WithASameTextureRecipe_ReplacesInPlace_AndRemovesAllLostSlots() {
            var assets = TestAssets.Create();
            try {
                var (prefabPath, alive) = LostRecipePrefab(assets, new[] { "lost", "alive" });
                var instance = Track((GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)));
                var newer = Recipe("newer", alive.sourceTexture);
                var c = RecipeRegistration.Attach(instance, newer, replaceLost: true);
                CollectionAssert.AreEqual(new[] { newer }, c.recipes, "同じテクスチャはその場所で置き換え、消えた欄は外す");
            } finally {
                assets.Dispose();
            }
        }

        // インスペクタの範囲の数: 内側(深い)の「Iroca Recolor」が同じテクスチャのレシピを持つ所は、そちらの受け持ちとして分けて数える
        // (シーンのプレビュー・ビルドと同じ「深い方が勝つ」。持ち主の決め方は PreviewTargeting.Plan.TryFindOwner)。
        [Test]
        public void Inspector_CountsTheScopeOfInnerComponentsSeparately() {
            var src = Tex("src");
            GameObject Child(string name, GameObject parent, bool usesSource) {
                var go = Track(new GameObject(name));
                go.transform.SetParent(parent.transform, false);
                if (usesSource) {
                    go.AddComponent<MeshRenderer>().sharedMaterial =
                        Track(new Material(Shader.Find("Standard")) { name = name, mainTexture = src });
                }
                return go;
            }
            var avatar = Avatar();
            Child("body", avatar, true);
            Child("hat", avatar, true);
            var outfit = Child("outfit", avatar, false);
            Child("jacket", outfit, true);
            var accessory = Child("accessory", outfit, false);
            Child("charm", accessory, true);
            Child("ring", accessory, true);
            var outer = RecipeRegistration.Attach(avatar, Recipe("outer", src));
            var mid = RecipeRegistration.Attach(outfit, Recipe("mid", src));
            RecipeRegistration.Attach(accessory, Recipe("deep", src));
            // 同じ GameObject に付いた別のコンポーネントは、内側ではない(範囲が同じ)。
            var sibling = avatar.AddComponent<IrocaRecolor>();
            sibling.recipes.Add(Recipe("sibling", src));

            var info = IrocaRecolorEditor.CountScope(outer, src);
            Assert.AreEqual(2, info.materials, "外側の部品が受け持つマテリアル(body・hat)");
            Assert.AreEqual(2, info.renderers);
            CollectionAssert.AreEquivalent(
                new[] { new KeyValuePair<string, int>("outfit", 1), new KeyValuePair<string, int>("accessory", 2) }, info.inner,
                "内側の部品ごとの受け持ち(いちばん深い部品が勝つ)");

            var midInfo = IrocaRecolorEditor.CountScope(mid, src);
            Assert.AreEqual(1, midInfo.materials, "中の部品が受け持つのは jacket だけ");
            CollectionAssert.AreEquivalent(new[] { new KeyValuePair<string, int>("accessory", 2) }, midInfo.inner);
        }

        // インスペクタは、消えたレシピ(Missing)の欄を、利用者が外した空の欄とは別の文で知らせる(消えた欄はビルドを止める)。
        [Test]
        public void Inspector_TellsLostSlotsApartFromEmptySlots() {
            var assets = TestAssets.Create();
            var lostOnlyAssets = TestAssets.Create();
            try {
                var (prefabPath, _) = LostRecipePrefab(assets, new[] { "lost", "alive", "empty" }, new[] { "alive", "empty" });
                var instance = Track((GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)));
                var components = instance.GetComponents<IrocaRecolor>();
                Assert.AreEqual((true, true), IrocaRecolorEditor.NullSlots(components[0]), "消えた欄と空の欄");
                Assert.AreEqual((true, false), IrocaRecolorEditor.NullSlots(components[1]), "空の欄だけ(消えた欄と取り違えた)");
                Assert.AreNotEqual(Localization.RecolorEmptyEntry, Localization.RecolorLostEntry, "同じ文で知らせている");

                var (lostOnlyPath, _) = LostRecipePrefab(lostOnlyAssets, new[] { "lost", "alive" });
                var lostOnly = Track((GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(lostOnlyPath)));
                Assert.AreEqual((false, true), IrocaRecolorEditor.NullSlots(lostOnly.GetComponent<IrocaRecolor>()),
                    "消えた欄だけ(空の欄と取り違えた)");
            } finally {
                lostOnlyAssets.Dispose();
                assets.Dispose();
            }
        }

        // 確認を取らない登録(自動化)は、消えたレシピの欄を外さない(ビルドを止める守りを何も知らせずに消さない)。
        [Test]
        public void Attach_WithoutReplaceLost_KeepsLostSlots() {
            var assets = TestAssets.Create();
            try {
                var (prefabPath, _) = LostRecipePrefab(assets, new[] { "lost", "alive" });
                var instance = Track((GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath)));
                var other = OtherRecipe(assets);
                var c = RecipeRegistration.Attach(instance, other);
                Assert.AreEqual(3, c.recipes.Count);
                Assert.IsTrue(NonDestructiveApplier.IsLostReference(c, 0), "確認を取らずに消えたレシピの欄を外した");
                Assert.AreSame(other, c.recipes[2], "足したレシピは後ろに入る");
            } finally {
                assets.Dispose();
            }
        }

        [Test]
        public void MergeComponents_LeavesASingleComponentAlone() {
            var go = Avatar();
            Assert.IsNull(RecipeRegistration.MergeComponents(go));
            var c = go.AddComponent<IrocaRecolor>();
            c.recipes.Add(null);   // 空の欄はまとめるときだけ落とす(1 つしか無ければ触らない)
            Assert.AreSame(c, RecipeRegistration.MergeComponents(go));
            Assert.AreEqual(1, c.recipes.Count);
        }

        [Test]
        public void ExportedImage_IsFound_SuggestsTheTarget_AndSwitchesBackUndoably() {
            // 以前「適用して保存」で書き出した画像(元の名前_recolored.png)をマテリアルに差していた場合。
            var assets = TestAssets.Create();
            try {
                var px = TestAssets.Solid(4, 4, new Color32(200, 40, 40, 255));
                var src = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("costume", px, 4, 4));
                var exported = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("costume_recolored", px, 4, 4));
                var other = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("other", px, 4, 4));
                var mat = new Material(Shader.Find("Standard")) { mainTexture = exported };
                AssetDatabase.CreateAsset(mat, assets.Folder + "/costume.mat");
                var untouched = new Material(Shader.Find("Standard")) { mainTexture = other };
                AssetDatabase.CreateAsset(untouched, assets.Folder + "/other.mat");

                var avatar = AvatarRoot("avatar");
                var outfit = Track(new GameObject("outfit"));
                outfit.transform.SetParent(avatar.transform, false);
                var mesh = Track(new GameObject("mesh"));
                mesh.transform.SetParent(outfit.transform, false);
                mesh.AddComponent<MeshRenderer>().sharedMaterials = new[] { mat, untouched };

                var exports = RecipeRegistration.ExportsOf(src);
                CollectionAssert.AreEquivalent(new Texture[] { exported }, exports, "書き出した画像を見つけられない");
                Assert.AreSame(mesh, RecipeRegistration.SuggestTarget(src, null),
                    "書き出した画像だけを使っている物を登録先の候補にしない");
                var users = RecipeRegistration.MaterialsUsing(avatar, exports);
                CollectionAssert.AreEqual(new[] { mat }, users);
                Assert.IsTrue(RecipeRegistration.IsEditableMaterial(mat));
                Assert.AreEqual(1, RecipeRegistration.CountSceneMaterialsUsing(exports));

                Undo.IncrementCurrentGroup();
                Assert.AreEqual(1, RecipeRegistration.SwitchToSource(users, src, exports));
                Assert.AreSame(src, mat.mainTexture, "元のテクスチャに戻っていない");
                Assert.AreSame(other, untouched.mainTexture, "関係ないマテリアルまで書き換えた");

                Undo.PerformUndo();
                Assert.AreSame(exported, mat.mainTexture, "Undo で書き出した画像に戻らない");
                Undo.ClearUndo(mat);
            } finally {
                assets.Dispose();
            }
        }

        [Test]
        public void OtherUsers_ListsOtherObjectsUsingTheRecipe() {
            // 登録先にレシピが無いと同じテクスチャのレシピを流用するので、そちらを使っている所を確認画面に出す。
            var a = Avatar();
            var b = Track(new GameObject("other avatar"));
            var recipe = Recipe("r", Tex("r"));
            var otherRecipe = Recipe("o", Tex("o"));
            var onA = RecipeRegistration.Attach(a, recipe);
            var onB = RecipeRegistration.Attach(b, recipe);
            var unrelated = RecipeRegistration.Attach(Track(new GameObject("unrelated")), otherRecipe);

            CollectionAssert.AreEqual(new[] { onB }, RecipeRegistration.OtherUsers(recipe, a), "登録先自身を数えた／ほかを見落とした");
            CollectionAssert.AreEqual(new[] { onA }, RecipeRegistration.OtherUsers(recipe, b));
            CollectionAssert.AreEqual(new[] { unrelated }, RecipeRegistration.OtherUsers(otherRecipe, a), "別のレシピの部品を数えた");
            Assert.IsEmpty(RecipeRegistration.OtherUsers(null, a));
        }

        [Test]
        public void UsedOutside_FindsMaterialsSharedWithObjectsOutsideTheTarget() {
            // 書き出した画像から元へ戻すのは .mat そのものなので、登録先の外で同じマテリアルを使う所も元の色に戻る。
            var assets = TestAssets.Create();
            try {
                var px = TestAssets.Solid(4, 4, new Color32(200, 40, 40, 255));
                var exported = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("costume_recolored", px, 4, 4));
                var sharedMat = new Material(Shader.Find("Standard")) { mainTexture = exported };
                AssetDatabase.CreateAsset(sharedMat, assets.Folder + "/shared.mat");
                var ownMat = new Material(Shader.Find("Standard")) { mainTexture = exported };
                AssetDatabase.CreateAsset(ownMat, assets.Folder + "/own.mat");

                var a = Avatar();
                var aMesh = Track(new GameObject("a_mesh"));
                aMesh.transform.SetParent(a.transform, false);
                aMesh.AddComponent<MeshRenderer>().sharedMaterials = new[] { sharedMat, ownMat };
                var other = Track(new GameObject("other"));
                other.AddComponent<MeshRenderer>().sharedMaterial = sharedMat;

                var shared = RecipeRegistration.UsedOutside(a, new[] { sharedMat, ownMat }, out int places);
                CollectionAssert.AreEqual(new[] { sharedMat }, shared, "範囲の外でも使うマテリアルを見分けていない");
                Assert.AreEqual(1, places);
            } finally {
                assets.Dispose();
            }
        }

        // カメラや空の物をたまたま選んでいただけなら、自動で決まる登録先を使う(断ったり、色の変わらない登録を勧めたりしない)。
        [Test]
        public void SelectionToRegister_IgnoresAnObjectWithNothingToPaint() {
            var assets = TestAssets.Create();
            try {
                var px = TestAssets.Solid(4, 4, new Color32(200, 40, 40, 255));
                var src = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("costume", px, 4, 4));
                var unused = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("unused", px, 4, 4));
                var mat = new Material(Shader.Find("Standard")) { mainTexture = src };
                AssetDatabase.CreateAsset(mat, assets.Folder + "/costume.mat");
                var avatar = AvatarRoot("avatar");
                var mesh = Track(new GameObject("mesh"));
                mesh.transform.SetParent(avatar.transform, false);
                mesh.AddComponent<MeshRenderer>().sharedMaterial = mat;
                var hat = Track(new GameObject("hat"));
                hat.transform.SetParent(avatar.transform, false);
                var camera = Track(new GameObject("camera"));
                // このテクスチャを今は使っていない衣装(差し替えた先でだけ使うことがある)。
                var outfit = Track(new GameObject("outfit"));
                outfit.transform.SetParent(avatar.transform, false);
                outfit.AddComponent<MeshRenderer>();

                Assert.IsNull(RecipeRegistration.SelectionToRegister(src, null));
                Assert.IsNull(RecipeRegistration.SelectionToRegister(src, camera), "アバターの外の物を選んでいるだけで断る");
                Assert.IsNull(RecipeRegistration.SelectionToRegister(src, hat), "塗る物の無い空の物を登録先にする");
                Assert.AreSame(outfit, RecipeRegistration.SelectionToRegister(src, outfit), "選んだ衣装を外して、別の物へ登録しようとした");
                // 使っている物・その親は、選んだまま。
                Assert.AreSame(mesh, RecipeRegistration.SelectionToRegister(src, mesh));
                Assert.AreSame(avatar, RecipeRegistration.SelectionToRegister(src, avatar));
                // 自動でも決まらないなら、選んだまま(理由の文に名前を出す)。
                Assert.AreSame(hat, RecipeRegistration.SelectionToRegister(unused, hat));
            } finally {
                assets.Dispose();
            }
        }

        [Test]
        public void SuggestTarget_DoesNotPickAParentOutsideTheAvatars() {
            // 同じ衣装を着た 2 体を空のオブジェクトの下にまとめていると、共通の親はアバターの外になる。そこに付けると、
            // シーンのプレビューでは色が変わるのに、ビルドでは変わらない。
            if (DescriptorType() == null) {
                Assert.Ignore("VRChat SDK の無いホストでは、アバターの内側かを見分けない");
            }
            var assets = TestAssets.Create();
            try {
                var px = TestAssets.Solid(4, 4, new Color32(200, 40, 40, 255));
                var src = AssetDatabase.LoadAssetAtPath<Texture2D>(assets.WritePng("costume", px, 4, 4));
                var mat = new Material(Shader.Find("Standard")) { mainTexture = src };
                AssetDatabase.CreateAsset(mat, assets.Folder + "/costume.mat");

                var group = Track(new GameObject("avatars"));
                MeshRenderer Body(string name) {
                    var avatar = AvatarRoot(name);
                    avatar.transform.SetParent(group.transform, false);
                    var mesh = Track(new GameObject(name + "_mesh"));
                    mesh.transform.SetParent(avatar.transform, false);
                    var r = mesh.AddComponent<MeshRenderer>();
                    r.sharedMaterial = mat;
                    return r;
                }
                var a = Body("a");
                var b = Body("b");
                Assert.IsNull(RecipeRegistration.SuggestTarget(src, null), "アバターの外の親を登録先にした");

                // 使っているのが 1 体だけなら、そのアバターの中で決める。
                b.sharedMaterial = null;
                Assert.AreSame(a.gameObject, RecipeRegistration.SuggestTarget(src, null));
            } finally {
                assets.Dispose();
            }
        }

        [Test]
        public void OldSaveFormat_SingleRecipeMovesIntoTheList() {
            var go = Avatar();
            var rOld = Recipe("old", Tex("old"));
            var rNew = Recipe("new", Tex("new"));
            var c = go.AddComponent<IrocaRecolor>();
            c.recipes.Add(rNew);

            // 旧版で保存されたシーンを読み込んだのと同じ: 旧フィールド recipe に値が入った状態で復元する。
            var so = new SerializedObject(c);
            so.FindProperty("recipe").objectReferenceValue = rOld;
            so.ApplyModifiedPropertiesWithoutUndo();

            CollectionAssert.AreEqual(new[] { rOld, rNew }, c.recipes, "旧形式のレシピが一覧の先頭へ移っていない");
            so.Update();
            Assert.IsNull(so.FindProperty("recipe").objectReferenceValue, "旧フィールドが空になっていない(二重に移る)");
        }
    }
}
