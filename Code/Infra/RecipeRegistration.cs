// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 「アバターに非破壊で登録」の登録先選びと、コンポーネントの付与。ウィンドウ(UI)から切り離してある。
    /// </summary>
    internal static class RecipeRegistration {
        /// <summary>
        /// 登録先の候補。シーン上の GameObject が選ばれていればそれ(アバターの外なら決めない)。無ければ、開いているシーンで
        /// <paramref name="texture"/>(か、それをいろかで書き出した画像)を使っている Renderer の共通の親
        /// (複数のアバター = ルートが複数にまたがるときや、共通の親がどのアバターの内側にも無いときは決めない)。
        /// 決まらなければ null。
        /// </summary>
        public static GameObject SuggestTarget(Texture2D texture, GameObject selected) {
            if (selected != null) {
                return IsSceneObject(selected) && (IsInsideAvatar(selected.transform) || IsInPrefabStage(selected)) ? selected : null;
            }
            if (texture == null) {
                return null;
            }

            var exports = ExportsOf(texture);
            var users = new List<Transform>();
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (!IsSceneObject(r.gameObject)) {
                    continue;
                }
                foreach (var m in r.sharedMaterials) {
                    if (m != null && (MaterialTextureSlots.References(m, texture) || MaterialTextureSlots.ReferencesAny(m, exports))) {
                        users.Add(r.transform);
                        break;
                    }
                }
            }
            if (users.Count == 0) {
                return null;
            }
            var root = users[0].root;
            foreach (var t in users) {
                if (t.root != root) {
                    return null;
                }
            }
            var common = CommonAncestor(users);
            // 複数のアバターを空のオブジェクトの下にまとめていると、共通の親はアバターの外になる。そこに付けると、
            // シーンのプレビューでは色が変わるのに、ビルド(アバターの中の部品だけを処理する)では変わらない。
            if (!IsInsideAvatar(common)) {
                return null;
            }
            return common.gameObject;
        }

        /// <summary>
        /// ウィンドウの「アバターに登録」で、選んでいる物を登録先として使うか。カメラ・ライト・空の物・アバターの外の物をたまたま選んで
        /// いただけなら null(自動で決める)。自動で決まらないときと、プレハブの編集画面の中の物は、選んだまま返す(断る理由の文に名前を出す)。
        /// Renderer のある物は、今このテクスチャを使っていなくても選んだまま: Modular Avatar の差し替えやアニメーションで切り替えた先で
        /// だけ使うことがあり、別のアバターへ替えてはいけない(使っている所が見つからないことは、確認の文が知らせる)。
        /// </summary>
        internal static GameObject SelectionToRegister(Texture2D texture, GameObject selected) {
            if (selected == null || IsInPrefabStage(selected)) {
                return selected;
            }
            bool works = IsSceneObject(selected) && IsInsideAvatar(selected.transform)
                && selected.GetComponentInChildren<Renderer>(true) != null;
            return works || SuggestTarget(texture, null) == null ? selected : null;
        }

        /// <summary>
        /// <paramref name="t"/> かその親がアバターのルート(VRChat の Avatar Descriptor が付いた物)か。
        /// VRChat SDK の無いプロジェクトではアバターを見分けられないので、常に true(従来どおり)。
        /// </summary>
        internal static bool IsInsideAvatar(Transform t) {
#if IROCA_VRCSDK_AVATARS
            return t != null && t.GetComponentInParent<VRC.SDKBase.VRC_AvatarDescriptor>(true) != null;
#else
            return t != null;
#endif
        }

        /// <summary>
        /// <paramref name="go"/> がプレハブの編集画面(Prefab モード)の中にあるか。衣装のプレハブはあとでアバターの下に置くので、
        /// アバターの外でも登録先にしてよい(インスペクタの「アバターの外」の警告も、ここでは出さない)。
        /// </summary>
        internal static bool IsInPrefabStage(GameObject go)
            => go != null && UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(go) != null;

        /// <summary>
        /// <paramref name="scope"/> とその子の Renderer のうち、<paramref name="texture"/> か <paramref name="exports"/>(いろかで
        /// 書き出した画像。登録のときに元へ戻す)を使っているものの数。0 なら、そこに登録しても色は変わらない。
        /// </summary>
        internal static int CountRenderersUsing(GameObject scope, Texture2D texture, HashSet<Texture> exports) {
            int count = 0;
            if (scope == null || texture == null) {
                return count;
            }
            foreach (var r in scope.GetComponentsInChildren<Renderer>(true)) {
                foreach (var m in r.sharedMaterials) {
                    if (m != null && (MaterialTextureSlots.References(m, texture) || MaterialTextureSlots.ReferencesAny(m, exports))) {
                        count++;
                        break;
                    }
                }
            }
            return count;
        }

        /// <summary>
        /// このプロジェクトでアバターを見分けられるか(VRChat SDK があるか)。無いときは <see cref="IsInsideAvatar"/> が常に true、
        /// <see cref="IsAvatarRoot"/> が常に false。
        /// </summary>
        internal static bool CanTellAvatars {
            get {
#if IROCA_VRCSDK_AVATARS
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// <paramref name="go"/> がアバターのルート(VRChat の Avatar Descriptor が付いた物)か。<see cref="IsInsideAvatar"/> と
        /// 同じ型で見る(自動化の一覧と登録の判定を食い違わせない)。アバターを見分けられないプロジェクトでは false。
        /// </summary>
        internal static bool IsAvatarRoot(GameObject go) {
#if IROCA_VRCSDK_AVATARS
            return go != null && go.GetComponent<VRC.SDKBase.VRC_AvatarDescriptor>() != null;
#else
            return false;
#endif
        }

        /// <summary>
        /// <paramref name="root"/> の子孫(自分は含めない)にあるアバターのルートを <paramref name="into"/> に足す。
        /// 複数のアバターを空のオブジェクトの下にまとめた構成で、登録できる先を一覧に出すのに使う。
        /// </summary>
        internal static void AvatarRootsUnder(GameObject root, List<GameObject> into) {
#if IROCA_VRCSDK_AVATARS
            if (root == null) {
                return;
            }
            foreach (var d in root.GetComponentsInChildren<VRC.SDKBase.VRC_AvatarDescriptor>(true)) {
                if (d != null && d.gameObject != root) {
                    into.Add(d.gameObject);
                }
            }
#endif
        }

        /// <summary>
        /// アバターと一緒にアップロードされる「Iroca Recolor」が持つ、元テクスチャのあるレシピ(部品の並び順)。
        /// EditorOnly タグの付いたオブジェクトとその下にある部品は、アップロードされない(VRChat SDK が外す)ので入れない。
        /// 同じレシピを複数の部品が持っていれば、その数だけ返す。
        /// </summary>
        internal static IEnumerable<IrocaRecipe> UploadedRecipes(GameObject avatar) {
            if (avatar == null) {
                yield break;
            }
            foreach (var component in avatar.GetComponentsInChildren<IrocaRecolor>(true)) {
                if (component.recipes == null || IsEditorOnly(component.transform, avatar.transform)) {
                    continue;
                }
                foreach (var recipe in component.recipes) {
                    if (recipe != null && recipe.sourceTexture != null) {
                        yield return recipe;
                    }
                }
            }
        }

        // t か、avatar までのその親に EditorOnly タグが付いているか。
        private static bool IsEditorOnly(Transform t, Transform avatar) {
            for (; t != null; t = t.parent) {
                if (t.CompareTag("EditorOnly")) {
                    return true;
                }
                if (t == avatar) {
                    break;
                }
            }
            return false;
        }

        /// <summary><paramref name="target"/> に既に登録されている、<paramref name="source"/> のレシピ(無ければ null)。</summary>
        public static IrocaRecipe ExistingFor(GameObject target, Texture2D source) {
            if (target == null || source == null) {
                return null;
            }
            foreach (var r in Recipes(target.GetComponents<IrocaRecolor>())) {
                if (r != null && r.sourceTexture == source) {
                    return r;
                }
            }
            return null;
        }

        /// <summary>
        /// 開いているシーンで <paramref name="recipe"/> を使っている <see cref="IrocaRecolor"/> のうち、<paramref name="target"/> 以外の
        /// もの。登録先にレシピが無いと同じテクスチャのレシピを流用するので、登録した後の編集はそちらの色にも効く。
        /// 確認画面で知らせるのに使う。開いていないシーン・プロジェクトの Prefab は数えない。
        /// </summary>
        public static List<IrocaRecolor> OtherUsers(IrocaRecipe recipe, GameObject target) {
            var found = new List<IrocaRecolor>();
            if (recipe == null) {
                return found;
            }
            foreach (var c in Object.FindObjectsByType<IrocaRecolor>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (c == null || c.gameObject == target || !IsSceneObject(c.gameObject)) {
                    continue;
                }
                if (c.recipes != null && c.recipes.Contains(recipe)) {
                    found.Add(c);
                }
            }
            return found;
        }

        /// <summary>
        /// 登録で <paramref name="target"/> に何が起きるか(確認画面に出す)。
        /// <paramref name="replaced"/> = 置き換えられる、同じ元テクスチャの別のレシピ(無ければ null)。
        /// <paramref name="components"/> = いま付いている <see cref="IrocaRecolor"/> の数(2 以上なら 1 つにまとめる)。
        /// </summary>
        public static void Describe(GameObject target, Texture2D source, IrocaRecipe recipe,
            out IrocaRecipe replaced, out int components) {
            replaced = null;
            var existing = target.GetComponents<IrocaRecolor>();
            components = existing.Length;
            foreach (var r in Recipes(existing)) {
                if (recipe != null && r == recipe) { replaced = null; return; }   // 登録済み(何も置き換えない)
                if (replaced == null && r != null && source != null && r.sourceTexture == source) {
                    replaced = r;
                }
            }
        }

        /// <summary>
        /// <paramref name="target"/> に付いている <see cref="IrocaRecolor"/> の、消えたレシピ(Missing)の欄の数。ビルドはこの欄で
        /// 止まる(<see cref="NonDestructiveApplier.Problem.LostRecipe"/>)。登録し直すと外すので、確認画面・警告に出す。
        /// </summary>
        public static int LostSlots(GameObject target) {
            int count = 0;
            if (target == null) {
                return count;
            }
            foreach (var c in target.GetComponents<IrocaRecolor>()) {
                count += LostIndices(c).Count;
            }
            return count;
        }

        // 消えたレシピ(Missing)の欄の位置(並び順)。空の欄(利用者が外した)は入れない。
        private static List<int> LostIndices(IrocaRecolor component) {
            var found = new List<int>();
            using (var so = new SerializedObject(component)) {
                var list = so.FindProperty(nameof(IrocaRecolor.recipes));
                for (int i = 0; list != null && i < list.arraySize; i++) {
                    var element = list.GetArrayElementAtIndex(i);
                    if (element.objectReferenceValue == null && element.objectReferenceInstanceIDValue != 0) {
                        found.Add(i);
                    }
                }
            }
            return found;
        }

        /// <summary>
        /// <paramref name="target"/> の <see cref="IrocaRecolor"/> に <paramref name="recipe"/> を足す(Undo 可。
        /// 1 回の Undo で戻る)。コンポーネントは 1 つにまとめる: 無ければ付け、旧版で複数付いていれば
        /// 先頭へまとめる。同じ元テクスチャの別のレシピがあればその場所で置き換える(同じテクスチャを
        /// 1 つのコンポーネントで 2 回色替えしても、先のものしか使われないため)。
        /// <paramref name="replaceLost"/> なら、消えたレシピ(Missing)の欄を外す(足すレシピは最初の消えた欄の位置へ入れる。
        /// 置き換えも登録済みも無いとき)。消えた欄はビルドを止める守りなので、確認を取ったウィンドウの登録だけが外す
        /// (エラーの案内どおり登録し直しても、欄が残ってビルドが止まり続けないように)。
        /// </summary>
        public static IrocaRecolor Attach(GameObject target, IrocaRecipe recipe, bool replaceLost = false) {
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Localization.UndoRegister);
            var c = MergeComponents(target);
            if (c == null) {
                c = Undo.AddComponent<IrocaRecolor>(target);
            }
            Undo.RecordObject(c, Localization.UndoRegister);
            c.recipes ??= new List<IrocaRecipe>();
            var lost = replaceLost ? LostIndices(c) : new List<int>();
            if (!c.recipes.Contains(recipe)) {
                var source = recipe != null ? recipe.sourceTexture : null;
                int same = c.recipes.FindIndex(r => r != null && source != null && r.sourceTexture == source);
                if (same >= 0) {
                    c.recipes[same] = recipe;
                } else if (lost.Count > 0) {
                    c.recipes[lost[0]] = recipe;
                    lost.RemoveAt(0);
                } else {
                    c.recipes.Add(recipe);
                }
            }
            for (int i = lost.Count - 1; i >= 0; i--) {
                c.recipes.RemoveAt(lost[i]);
            }
            Undo.CollapseUndoOperations(group);
            EditorUtility.SetDirty(c);
            return c;
        }

        /// <summary>
        /// <paramref name="target"/> に付いている <see cref="IrocaRecolor"/> を先頭の 1 つへまとめる(Undo 可)。
        /// レシピは付いていた順に並べ、同じ元テクスチャのレシピは先のものだけ残す(ビルドでも先のものしか
        /// 使われないので、結果は変わらない)。空の欄は除くが、消えたレシピ(Missing)の欄は残す(色替えしたかったことを示し、
        /// ビルドを止める守りになっているため)。2 つ目以降の「影の色を合わせる」設定は、そのコンポーネントから残った
        /// レシピの元テクスチャをメインに使うマテリアルの分だけ引き継ぐ(先のレシピに負けて使われていなかった設定は、
        /// 新たに有効にはしない)。1 つも無ければ null。
        /// </summary>
        public static IrocaRecolor MergeComponents(GameObject target) {
            var components = target.GetComponents<IrocaRecolor>();
            if (components.Length == 0) {
                return null;
            }
            var keep = components[0];
            if (components.Length == 1) {
                return keep;
            }

            // 消えたレシピ(Missing)の欄は、C# からは破棄済みのオブジェクト(== null だが参照としては null でない)に見える。
            // その参照ごと写すと、保存したときも消えたアセットを指したままになる(SerializedObject で instance ID を
            // 書いても残らない。2026-11-10 にプレハブで確かめた)。本当の null は空の欄。
            var slots = new List<(IrocaRecipe recipe, IrocaRecolor from)>();
            var seen = new HashSet<int>();
            var sources = new HashSet<Texture2D>();
            foreach (var c in components) {
                if (c.recipes == null) {
                    continue;
                }
                foreach (var r in c.recipes) {
                    if (ReferenceEquals(r, null) || r.GetInstanceID() == 0 || !seen.Add(r.GetInstanceID())) {
                        continue;
                    }
                    if (r != null) {
                        var source = r.sourceTexture;
                        if (source != null && !sources.Add(source)) {
                            continue;
                        }
                    }
                    slots.Add((r, c));
                }
            }

            var shadow = new List<Material>();
            if (keep.shadowMatchMaterials != null) {
                shadow.AddRange(keep.shadowMatchMaterials);
            }
            for (int k = 1; k < components.Length; k++) {
                var c = components[k];
                if (c.shadowMatchMaterials == null) {
                    continue;
                }
                foreach (var m in c.shadowMatchMaterials) {
                    if (m == null || shadow.Contains(m)) {
                        continue;
                    }
                    if (slots.Exists(s => s.from == c && s.recipe != null
                                          && MaterialShadowColors.MainTextureIs(m, s.recipe.sourceTexture))) {
                        shadow.Add(m);
                    }
                }
            }

            Undo.RecordObject(keep, Localization.UndoMergeRecolor);
            keep.recipes = slots.ConvertAll(s => s.recipe);
            keep.shadowMatchMaterials = shadow;
            for (int i = 1; i < components.Length; i++) {
                Undo.DestroyObjectImmediate(components[i]);
            }
            EditorUtility.SetDirty(keep);
            return keep;
        }

        /// <summary>
        /// <paramref name="component"/> の範囲で使っている <paramref name="materials"/> を、影の色を合わせるマテリアルに足す
        /// (Undo 可。呼び出し側の Undo グループに入る)。範囲で使っていないものは足さない(ビルドで反映されない)。足した数を返す。
        /// </summary>
        internal static int AddShadowMatch(IrocaRecolor component, IEnumerable<Material> materials) {
            var inScope = ShadowScopeMaterials(new[] { component });
            int added = 0;
            foreach (var m in materials) {
                if (!inScope.Contains(m) || (component.shadowMatchMaterials != null && component.shadowMatchMaterials.Contains(m))) {
                    continue;
                }
                if (added == 0) {
                    Undo.RecordObject(component, Localization.UndoMatchShadowColor);
                }
                component.shadowMatchMaterials ??= new List<Material>();
                component.shadowMatchMaterials.Add(m);
                added++;
            }
            if (added > 0) {
                EditorUtility.SetDirty(component);
            }
            return added;
        }

        /// <summary>
        /// <paramref name="components"/> の範囲(付いている物とその子)の Renderer が使うマテリアル。影の色を合わせる設定を
        /// 足せる(ビルドで反映される)のはこの中だけなので、ウィンドウの「影の色を合わせる」の候補もここに揃える。
        /// </summary>
        internal static HashSet<Material> ShadowScopeMaterials(IEnumerable<IrocaRecolor> components) {
            var inScope = new HashSet<Material>();
            foreach (var c in components) {
                if (c == null) {
                    continue;
                }
                foreach (var r in c.GetComponentsInChildren<Renderer>(true)) {
                    foreach (var m in r.sharedMaterials) {
                        if (m != null) {
                            inScope.Add(m);
                        }
                    }
                }
            }
            return inScope;
        }

        /// <summary>
        /// <paramref name="components"/> のどれかが、<paramref name="source"/> のレシピを持ち、<paramref name="material"/> の影の色を
        /// 合わせる設定になっているか(<see cref="AddShadowMatch"/> で足したもの)。編集画面が「影の色も合わせる」の案内を
        /// 出すかどうかを決めるのに使う。
        /// </summary>
        internal static bool HasShadowMatch(IrocaRecolor[] components, Material material, Texture2D source) {
            foreach (var c in components) {
                if (c == null || c.shadowMatchMaterials == null || !c.shadowMatchMaterials.Contains(material)) {
                    continue;
                }
                if (HasRecipeFor(c, source)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// <paramref name="components"/> のうち <paramref name="source"/> のレシピを持つものから、<paramref name="materials"/> の
        /// 影の色を合わせる設定を外す(Undo 可。呼び出し側の Undo グループに入る)。外した後は <see cref="HasShadowMatch"/> が
        /// false になる。外した数を返す。
        /// </summary>
        internal static int RemoveShadowMatch(IrocaRecolor[] components, IEnumerable<Material> materials, Texture2D source) {
            int removed = 0;
            foreach (var c in components) {
                if (c == null || c.shadowMatchMaterials == null || !HasRecipeFor(c, source)) {
                    continue;
                }
                bool recorded = false;
                foreach (var m in materials) {
                    if (!c.shadowMatchMaterials.Contains(m)) {
                        continue;
                    }
                    if (!recorded) {
                        Undo.RecordObject(c, Localization.UndoUnmatchShadowColor);
                        recorded = true;
                    }
                    removed += c.shadowMatchMaterials.RemoveAll(x => x == m);
                }
                if (recorded) {
                    EditorUtility.SetDirty(c);
                }
            }
            return removed;
        }

        private static bool HasRecipeFor(IrocaRecolor component, Texture2D source) {
            if (component.recipes == null) {
                return false;
            }
            foreach (var recipe in component.recipes) {
                if (recipe != null && recipe.sourceTexture == source) {
                    return true;
                }
            }
            return false;
        }

        private static IEnumerable<IrocaRecipe> Recipes(IrocaRecolor[] components) {
            foreach (var c in components) {
                if (c.recipes != null) {
                    foreach (var r in c.recipes) {
                        yield return r;
                    }
                }
            }
        }

        // ───────────── 書き出し済みの画像から非破壊へ移る ─────────────
        // 「適用して保存」で書き出した画像(元の名前_recolored*.png)をマテリアルに差していると、非破壊の色替えは
        // 元のテクスチャを探すので反映されない。登録のときに、範囲内のマテリアルを元のテクスチャへ戻す。

        /// <summary><paramref name="source"/> をいろかで書き出した画像(同じフォルダの「名前_recolored*」)。</summary>
        internal static HashSet<Texture> ExportsOf(Texture2D source) {
            if (source == null) {
                return new HashSet<Texture>();
            }
            var set = MeshUvLocator.TargetTextures(source);
            set.Remove(source);
            return set;
        }

        /// <summary><paramref name="scope"/> とその子のマテリアルのうち、<paramref name="exports"/> のどれかを使っているもの。</summary>
        internal static List<Material> MaterialsUsing(GameObject scope, HashSet<Texture> exports) {
            var found = new List<Material>();
            if (scope == null || exports == null || exports.Count == 0) {
                return found;
            }
            foreach (var r in scope.GetComponentsInChildren<Renderer>(true)) {
                foreach (var m in r.sharedMaterials) {
                    if (m != null && !found.Contains(m) && MaterialTextureSlots.ReferencesAny(m, exports)) {
                        found.Add(m);
                    }
                }
            }
            return found;
        }

        /// <summary>
        /// <paramref name="materials"/> のうち書き換えられるもの(<see cref="IsEditableMaterial"/>)で、<paramref name="scope"/> の
        /// 外(開いているシーンのほかの Renderer)でも使われているもの。<paramref name="places"/> = それらを使っている
        /// 範囲外の Renderer の数。書き出した画像から元へ戻すと .mat ごと書き換わり、そちらも元の色に戻るので、
        /// 戻す前に知らせるのに使う。開いていないシーンやプロジェクトの Prefab は数えない(全部の逆引きは重い)。
        /// </summary>
        internal static List<Material> UsedOutside(GameObject scope, IEnumerable<Material> materials, out int places) {
            places = 0;
            var shared = new List<Material>();
            var candidates = new HashSet<Material>();
            foreach (var m in materials) {
                if (IsEditableMaterial(m)) {
                    candidates.Add(m);
                }
            }
            if (scope == null || candidates.Count == 0) {
                return shared;
            }
            var scopeRoot = scope.transform;
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (!IsSceneObject(r.gameObject) || r.transform.IsChildOf(scopeRoot)) {
                    continue;
                }
                bool counted = false;
                foreach (var m in r.sharedMaterials) {
                    if (m == null || !candidates.Contains(m)) {
                        continue;
                    }
                    if (!shared.Contains(m)) {
                        shared.Add(m);
                    }
                    if (!counted) { places++; counted = true; }
                }
            }
            return shared;
        }

        /// <summary>開いているシーン全体で、<paramref name="exports"/> のどれかを使っているマテリアルの数。</summary>
        internal static int CountSceneMaterialsUsing(HashSet<Texture> exports) {
            if (exports == null || exports.Count == 0) {
                return 0;
            }
            var found = new HashSet<Material>();
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (!IsSceneObject(r.gameObject)) {
                    continue;
                }
                foreach (var m in r.sharedMaterials) {
                    if (m != null && MaterialTextureSlots.ReferencesAny(m, exports)) {
                        found.Add(m);
                    }
                }
            }
            return found.Count;
        }

        /// <summary>
        /// 書き換えてよいマテリアルか。Assets 配下の .mat かシーンの中のもの。FBX の中のマテリアル・
        /// パッケージのものは書き換えても保存されない(か、書き換えるべきでない)。
        /// </summary>
        internal static bool IsEditableMaterial(Material m) {
            if (m == null) {
                return false;
            }
            string path = AssetDatabase.GetAssetPath(m);
            if (string.IsNullOrEmpty(path)) {
                return true;
            }
            return path.StartsWith("Assets/", System.StringComparison.Ordinal)
                   && path.EndsWith(".mat", System.StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 書き出した画像の参照を元のテクスチャへ戻す(Undo 可。呼び出し側の Undo グループに入る)。
        /// 書き換えられないマテリアルは飛ばす。戻したマテリアルの数を返す。
        /// </summary>
        internal static int SwitchToSource(IEnumerable<Material> materials, Texture2D source, HashSet<Texture> exports) {
            int switched = 0;
            foreach (var m in materials) {
                if (!IsEditableMaterial(m)) {
                    continue;
                }
                Undo.RecordObject(m, Localization.UndoSwitchToSource);
                foreach (int id in m.GetTexturePropertyNameIDs()) {
                    if (exports.Contains(m.GetTexture(id))) {
                        m.SetTexture(id, source);
                    }
                }
                EditorUtility.SetDirty(m);
                switched++;
            }
            return switched;
        }

        internal static bool IsSceneObject(GameObject go)
            => go != null && !EditorUtility.IsPersistent(go) && go.scene.IsValid();

        private static Transform CommonAncestor(List<Transform> nodes) {
            var path = new List<Transform>();
            for (var t = nodes[0]; t != null; t = t.parent) {
                path.Add(t);
            }
            path.Reverse();   // ルート → 葉
            int depth = path.Count;
            foreach (var n in nodes) {
                var chain = new List<Transform>();
                for (var t = n; t != null; t = t.parent) {
                    chain.Add(t);
                }
                chain.Reverse();
                int k = 0;
                while (k < depth && k < chain.Count && chain[k] == path[k]) {
                    k++;
                }
                depth = k;
            }
            return path[Mathf.Max(0, depth - 1)];
        }
    }
}
