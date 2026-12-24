// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 「アバターに非破壊で登録」の判断(<see cref="RegistrationService"/>)。ウィンドウ(確認画面)と自動化(警告)が同じ判断を
    /// 使う: 使うレシピの順(結び付き → 登録先のもの → プロジェクトにちょうど 1 つ)と、ほかのアバターのレシピを流用しない
    /// 選び方、登録の計画(書き出した画像・共有のマテリアル)、共有のマテリアルを戻さない登録。
    /// 登録の部品そのものは RecipeRegistrationTests、自動化の通しは AutomationTests が見る。
    /// </summary>
    public class RegistrationServiceTests {
        private readonly List<Object> _created = new List<Object>();
        private TestAssets _assets;

        [SetUp]
        public void SetUp() => _assets = TestAssets.Create();

        [TearDown]
        public void TearDown() {
            foreach (var o in _created) {
                if (o == null) {
                    continue;
                }
                // 登録は Undo に記録する。記録を残したまま消すと、Undo の巻き戻しで空の GameObject として復活する。
                if (o is GameObject go) {
                    foreach (var c in go.GetComponents<Component>()) {
                        Undo.ClearUndo(c);
                    }
                }
                Undo.ClearUndo(o);
                Object.DestroyImmediate(o);
            }
            _created.Clear();
            _assets.Dispose();
        }

        private T Track<T>(T o) where T : Object { _created.Add(o); return o; }

        private Texture2D Png(string name) => AssetDatabase.LoadAssetAtPath<Texture2D>(
            _assets.WritePng(name, TestAssets.Solid(4, 4, new Color32(200, 40, 40, 255)), 4, 4));

        private GameObject Make(string name, GameObject parent = null) {
            var go = Track(new GameObject(name));
            if (parent != null) {
                go.transform.SetParent(parent.transform, false);
            }
            return go;
        }

        private IrocaRecipe ProjectRecipe(Texture2D source)
            => RecipeStore.Create(source, IrocaSessionState.CreateDefault(), _assets.Folder);

        // アバターのルート。VRChat SDK があれば Avatar Descriptor を付ける(テストは SDK を参照しないので名前で探す)。
        // SDK の無いホストでは、登録先がアバターの内側かは見分けない。
        private GameObject AvatarRoot(string name) {
            var go = Make(name);
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) {
                var t = a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false);
                if (t != null) {
                    go.AddComponent(t);
                    break;
                }
            }
            return go;
        }

        // 登録の下ごしらえ: 断る理由を決まった順に返し、通れば登録先と使うレシピを決める(ウィンドウは確認画面に、自動化はエラーにする)。
        [Test]
        public void Prepare_RefusesInAFixedOrder_ThenChoosesTargetAndRecipe() {
            var src = Png("costume");
            var avatar = AvatarRoot("avatar");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = src };
            AssetDatabase.CreateAsset(mat, _assets.Folder + "/costume.mat");
            Make("mesh", avatar).AddComponent<MeshRenderer>().sharedMaterial = mat;
            var outside = Make("outside");
            var prefab = PrefabUtility.SaveAsPrefabAsset(Make("asset"), _assets.Folder + "/asset.prefab");

            RegistrationService.Refusal Of(GameObject selected, IrocaRecipe bound = null, bool zones = true, bool playing = false)
                => RegistrationService.Prepare(src, selected, bound, zones, playing, shareWithOtherAvatars: true).refusal;

            Assert.AreEqual(RegistrationService.Refusal.Playing, Of(prefab, zones: false, playing: true), "再生中がいちばん先");
            Assert.AreEqual(RegistrationService.Refusal.NoZones, Of(prefab, zones: false));
            Assert.AreEqual(RegistrationService.Refusal.NotInScene, Of(prefab), "Prefab のアセットは登録先にできない");
            if (RecipeRegistration.CanTellAvatars) {
                Assert.AreEqual(RegistrationService.Refusal.OutsideAvatar, Of(outside));
            }
            Assert.AreEqual(RegistrationService.Refusal.Undecided,
                RegistrationService.Prepare(Png("unused"), null, null, true, false, true).refusal, "どこにも使われていないテクスチャ");

            // 登録先を指していなければ、テクスチャを使っている Renderer から決める。レシピが無ければ新しく作る(null)。
            var auto = RegistrationService.Prepare(src, null, null, true, false, true);
            Assert.AreEqual(RegistrationService.Refusal.None, auto.refusal);
            Assert.IsNotNull(auto.target);
            Assert.IsTrue(auto.target.transform.IsChildOf(avatar.transform));
            Assert.IsNull(auto.recipe);

            // 結び付いているレシピが外で書き換わっていたら(同期したことが無いものも)断る。同期済みなら通る。
            var bound = ProjectRecipe(src);
            Assert.AreEqual(RegistrationService.Refusal.RecipeChangedOutside, Of(avatar, bound));
            SessionPersistence.MarkRecipeSynced(bound);
            var ok = RegistrationService.Prepare(src, avatar, bound, true, false, true);
            Assert.AreEqual(RegistrationService.Refusal.None, ok.refusal);
            Assert.AreSame(avatar, ok.target);
            Assert.AreSame(bound, ok.recipe);

            // 読めないレシピは使わない(外での書き換えより先に見る。断ったレシピは返す = 文に出す)。
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            try {
                bound.sessionJson = "{ not a recipe";
                Assert.IsTrue(RegistrationService.IsUnreadable(bound), "テストの前提: 読めないレシピ");
                var unreadable = RegistrationService.Prepare(src, avatar, bound, true, false, true);
                Assert.AreEqual(RegistrationService.Refusal.RecipeUnreadable, unreadable.refusal);
                Assert.AreSame(bound, unreadable.recipe);
            } finally { UnityEngine.TestTools.LogAssert.ignoreFailingMessages = false; }
        }

        // 断る理由のどれにも、ウィンドウが出す文がある(理由を足して文を足し忘れると、空の確認画面が出る)。
        [Test]
        public void RegisterRefusalMessage_HasATextForEveryReason() {
            foreach (RegistrationService.Refusal r in System.Enum.GetValues(typeof(RegistrationService.Refusal))) {
                if (r != RegistrationService.Refusal.None) {
                    Assert.IsNotEmpty(IrocaWindow.RegisterRefusalMessage(r, null, "recipe"), r.ToString());
                }
            }
        }

        // 登録先の下にそのテクスチャを使う Renderer が無ければ、確認画面で知らせる(登録しても色は変わらない)。自動で決まる
        // 登録先があればその名前と、名前を変えて書き出した画像を差しているときの直し方も出す。使っていれば知らせない。
        [Test]
        public void Describe_TargetWithoutUsers_IsWarnedInTheConfirmation() {
            var src = Png("costume");
            var avatar = AvatarRoot("avatar");
            var mat = new Material(Shader.Find("Standard")) { mainTexture = src };
            AssetDatabase.CreateAsset(mat, _assets.Folder + "/costume.mat");
            var body = Make("body", avatar);
            body.AddComponent<MeshRenderer>().sharedMaterial = mat;
            var hair = Make("hair", avatar);
            hair.AddComponent<MeshRenderer>();

            var empty = RegistrationService.Describe(hair, src, null);
            Assert.AreEqual(0, empty.usersInScope);
            Assert.AreSame(body, empty.suggested, "自動で決まる登録先");
            string message = IrocaWindow.RegisterMessage(empty, "recipe", overwritesRecipe: false);
            StringAssert.Contains(string.Format(Localization.RegisterNoUsersFormat, hair.name, src.name), message);
            StringAssert.Contains(string.Format(Localization.RegisterNoUsersSuggestFormat, body.name), message);
            StringAssert.Contains(string.Format(Localization.RegisterNoUsersRenamedFormat, src.name), message);

            var used = RegistrationService.Describe(avatar, src, null);
            Assert.AreEqual(1, used.usersInScope);
            Assert.IsNull(used.suggested);
            StringAssert.DoesNotContain(string.Format(Localization.RegisterNoUsersFormat, avatar.name, src.name),
                IrocaWindow.RegisterMessage(used, "recipe", overwritesRecipe: false));
        }

        // プレハブの編集画面(Prefab モード)の中は、アバターの外でも登録先にできる(インスペクタと同じ扱い。衣装のプレハブは
        // あとでアバターの下に置く)。
        [Test]
        public void Prepare_InPrefabStage_DoesNotRefuseOutsideAvatar() {
            var src = Png("costume");
            var root = Make("costume");
            string path = _assets.Folder + "/costume.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, path);
            var stage = UnityEditor.SceneManagement.PrefabStageUtility.OpenPrefab(path);
            try {
                var inStage = stage.prefabContentsRoot;
                Assert.IsTrue(RecipeRegistration.IsInPrefabStage(inStage), "テストの前提: プレハブの編集画面の中");
                var prep = RegistrationService.Prepare(src, inStage, null, true, false, true);
                Assert.AreEqual(RegistrationService.Refusal.None, prep.refusal);
                Assert.AreSame(inStage, prep.target);
                Assert.IsFalse(RecipeRegistration.IsInPrefabStage(root), "シーンの物は編集画面の中ではない");
            } finally {
                UnityEditor.SceneManagement.StageUtility.GoToMainStage();
            }
        }

        [Test]
        public void ChooseRecipe_BoundThenTargetsOwnThenTheOnlyOneInTheProject() {
            var src = Png("costume");
            var inProject = ProjectRecipe(src);
            var avatar = Make("avatar");

            Assert.AreSame(inProject, RegistrationService.ChooseRecipe(avatar, src, null, true, out _, out _),
                "プロジェクトにちょうど 1 つならそれ");

            var own = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            own.sourceTexture = src;
            RecipeRegistration.Attach(avatar, own);
            Assert.AreSame(own, RegistrationService.ChooseRecipe(avatar, src, null, true, out _, out _),
                "登録先に既にあるもの(登録し直し)");

            var bound = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            Assert.AreSame(bound, RegistrationService.ChooseRecipe(avatar, src, bound, true, out _, out _),
                "結び付いているものがいちばん先");
        }

        [Test]
        public void ChooseRecipe_DoesNotShareAnotherAvatarsRecipeWhenAsked() {
            var src = Png("costume");
            var recipe = ProjectRecipe(src);
            var a = Make("avatar A");
            var b = Make("avatar B");
            var aBody = Make("body", a);
            var usedOnA = RecipeRegistration.Attach(aBody, recipe);

            Assert.AreSame(recipe, RegistrationService.ChooseRecipe(b, src, null, shareWithOtherAvatars: true,
                out var notShared, out _), "ウィンドウは流用する(確認画面で知らせる)");
            Assert.IsNull(notShared);

            Assert.IsNull(RegistrationService.ChooseRecipe(b, src, null, shareWithOtherAvatars: false,
                out notShared, out var users), "自動化は流用しない(新しく作る)");
            Assert.AreSame(recipe, notShared);
            CollectionAssert.AreEqual(new[] { usedOnA }, users);

            var aHead = Make("head", a);
            Assert.AreSame(recipe, RegistrationService.ChooseRecipe(aHead, src, null, shareWithOtherAvatars: false,
                out _, out _), "同じアバターの中なら流用する");
            Assert.AreSame(recipe, RegistrationService.ChooseRecipe(null, src, null, shareWithOtherAvatars: false,
                out _, out _), "登録先が無い(書き出し・比較画像)なら、そのまま使う");
        }

        [Test]
        public void Describe_AndSwitchAndAttach_KeepSharedMaterialsWhenAsked() {
            var src = Png("costume");
            var exported = Png("costume_recolored");
            var sharedMat = new Material(Shader.Find("Standard")) { mainTexture = exported };
            AssetDatabase.CreateAsset(sharedMat, _assets.Folder + "/shared.mat");
            var ownMat = new Material(Shader.Find("Standard")) { mainTexture = exported };
            AssetDatabase.CreateAsset(ownMat, _assets.Folder + "/own.mat");
            var avatar = Make("avatar");
            Make("mesh", avatar).AddComponent<MeshRenderer>().sharedMaterials = new[] { sharedMat, ownMat };
            Make("other").AddComponent<MeshRenderer>().sharedMaterial = sharedMat;
            var recipe = Track(ScriptableObject.CreateInstance<IrocaRecipe>());
            recipe.sourceTexture = src;

            var plan = RegistrationService.Describe(avatar, src, recipe);
            CollectionAssert.AreEquivalent(new[] { sharedMat, ownMat }, plan.exportUsers);
            Assert.AreEqual(2, plan.switchable);
            CollectionAssert.AreEqual(new[] { sharedMat }, plan.shared);
            Assert.AreEqual(1, plan.sharedPlaces);
            Assert.AreEqual(0, plan.components);
            Assert.IsEmpty(plan.otherUsers);

            Undo.IncrementCurrentGroup();
            Assert.AreEqual(1, RegistrationService.SwitchAndAttach(plan, recipe, keepShared: true, out var component));
            Assert.AreSame(src, ownMat.mainTexture, "登録先だけのマテリアルは戻す");
            Assert.AreSame(exported, sharedMat.mainTexture, "共有のマテリアルは戻さない");
            CollectionAssert.Contains(component.recipes, recipe);
            Undo.ClearUndo(ownMat);
        }
    }
}
