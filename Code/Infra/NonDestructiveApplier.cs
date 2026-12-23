// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 非破壊の色替えをアバターの複製に当てる本体。NDMF のパス(Iroca.NdmfIntegration)から呼ばれるが、
    /// NDMF には依存しない(EditMode テストから直接叩けるようにするため)。
    /// <para>
    /// 規則:
    /// <list type="bullet">
    /// <item>範囲は <see cref="IrocaRecolor"/> を置いた GameObject とその子。コンポーネントはレシピを
    ///   複数持てる(テクスチャごとに 1 つ)。ビルド中にほかのツールが範囲の外へ移した Renderer(衣装の骨の下の
    ///   小物など)も、移す前に記録しておいて範囲に含める(<see cref="RecordScopes"/>)。</item>
    /// <item>範囲内の Renderer のマテリアルのうち、レシピの元テクスチャをどこかのテクスチャ枠で参照している
    ///   ものだけを複製し、その参照を色替え済みテクスチャへ差し替える。同じマテリアルを複数の Renderer が
    ///   使っていれば複製も共有する。範囲外の Renderer は元のマテリアルのまま。</item>
    /// <item>アニメーションで切り替わるマテリアル(衣装・表情のトグルなどのキーフレーム)も、切り替える先の
    ///   Renderer が範囲内なら同じ規則で差し替える(Renderer と同じマテリアルなら同じ複製を使う)。</item>
    /// <item>入れ子で範囲が重なったら、深い(近い)コンポーネントが勝つ。先に深い方を処理すると、
    ///   差し替え済みのマテリアルは元テクスチャを参照しなくなるので、浅い方は自然に何も変えなくなる。
    ///   同じコンポーネントに同じテクスチャのレシピが複数あれば、同じ理由で先のものが勝つ。</item>
    /// <item>ゾーンがすべて無効のレシピ(利用者が色替えを外している)は、その範囲を元の色のまま残す。同じ段で後から
    ///   処理する浅いコンポーネントと、同じコンポーネントの後ろのレシピも、同じ元テクスチャならその範囲を塗らない
    ///   (シーンのプレビューとインスペクタと同じ意味。外側の色で塗ると、ビルドでだけ色が変わる)。</item>
    /// <item>最後にコンポーネントをすべて取り除く(エラーがあっても)。</item>
    /// <item>ビルドでは 2 段で当てる(<see cref="Stage"/>)。1 段目(NDMF の Transforming 段)の後に動くツール
    ///   (VRCFury は NDMF の前半と最適化段の間に動く)がトグルなどで元のマテリアルを入れ直すので、2 段目
    ///   (最適化段)で同じ規則をもう一度当てる。複製と色替え済みテクスチャは <see cref="BuildState"/> で
    ///   使い回し、同じテクスチャを 2 枚入れない。</item>
    /// <item>コンポーネントの <see cref="IrocaRecolor.shadowMatchMaterials"/> にあるマテリアルは、複製の影の色も塗り先に
    ///   合わせる(<see cref="MaterialShadowColors"/>)。</item>
    /// </list>
    /// 元のアセット(テクスチャ・マテリアル)には一切書き込まない。
    /// </para>
    /// </summary>
    internal static class NonDestructiveApplier {
        internal enum Problem {
            /// <summary>コンポーネントにレシピが設定されていない。</summary>
            MissingRecipe,
            /// <summary>設定したレシピのアセットが無い(Missing)。元の色のまま上がらないように止める。</summary>
            LostRecipe,
            /// <summary>範囲内に元テクスチャを使うマテリアルが無い(何も変わらない)。</summary>
            TextureNotUsedInScope,
            /// <summary>色替え済みテクスチャを作れなかった(詳細は <see cref="RecipeTextureBuilder.Failure"/>)。</summary>
            BuildFailed,
        }

        /// <summary>ビルド環境(NDMF なら BuildContext)への橋渡し。</summary>
        internal interface IHost {
            /// <summary>レシピから差し替え用テクスチャを作る(失敗は null)。</summary>
            Texture2D BuildTexture(IrocaRecipe recipe, out RecipeTextureBuilder.Failure failure);
            /// <summary>生成物(テクスチャ・マテリアル)をビルドの成果物として保存する。</summary>
            void SaveAsset(Object generated);
            /// <summary>元のオブジェクト(マテリアル・テクスチャ)が複製・色替え済みのものに置き換わったことを知らせる。</summary>
            void RegisterReplaced(Object original, Object replacement);
            /// <summary><paramref name="recipe"/> はどのレシピの問題か(レシピが無い・空の欄なら null)。</summary>
            void Report(Problem problem, IrocaRecolor component, IrocaRecipe recipe, RecipeTextureBuilder.Failure failure);
            /// <summary>
            /// アニメーションで切り替わるマテリアルのうち、切り替える先の Renderer(の Transform)が
            /// <paramref name="inScope"/> を満たすものを <paramref name="mapping"/> で書き換える(同じものが返れば触らない)。
            /// アニメーションを扱えない環境では何もしない。
            /// </summary>
            void RewriteAnimatedMaterials(System.Func<Transform, bool> inScope, System.Func<Material, Material> mapping);
        }

        /// <summary>ビルドの直前に呼ばれる(いろかウィンドウが購読し、編集中の内容をレシピへ書き出す)。</summary>
        internal static event System.Action BeforeApply;

        /// <summary>どの段で当てるか。</summary>
        internal enum Stage {
            /// <summary>1 回で全部(テスト・NDMF を通さない呼び出し)。</summary>
            Single,
            /// <summary>1 段目: 設定の問題を報告し、コンポーネントは残す。</summary>
            First,
            /// <summary>2 段目: 後から入ったマテリアルも差し替え、使われなかったレシピを報告し、コンポーネントを外す。</summary>
            Late,
        }

        /// <summary>段をまたいで持ち越す状態(NDMF では BuildContext.GetState で 1 ビルドに 1 つ)。</summary>
        internal sealed class BuildState {
            /// <summary>レシピ → 色替え済みテクスチャ(2 段目も同じものを使う)。</summary>
            internal readonly Dictionary<IrocaRecipe, Texture2D> built = new Dictionary<IrocaRecipe, Texture2D>();
            /// <summary>作れなかったレシピ(2 段目は試さず、報告もしない)。</summary>
            internal readonly HashSet<IrocaRecipe> failed = new HashSet<IrocaRecipe>();
            /// <summary>
            /// ゾーンがすべて無効のレシピ(利用者が色替えを外している)。その範囲は元の色のまま残し、2 段目も作り直さない。
            /// </summary>
            internal readonly HashSet<IrocaRecipe> optedOut = new HashSet<IrocaRecipe>();
            /// <summary>
            /// レシピごとの 元マテリアル → 複製(null = 元テクスチャを使わないので触らない)。複製の中身は
            /// 元マテリアルとレシピだけで決まるので、同じレシピを別々のオブジェクトに登録していても 1 つを共有する
            /// (別物にすると AAO などが同じマテリアルのスロットをまとめられず、スロットが増える)。
            /// </summary>
            internal readonly Dictionary<IrocaRecipe, Dictionary<Material, Material>> clones =
                new Dictionary<IrocaRecipe, Dictionary<Material, Material>>();
            /// <summary>
            /// <see cref="clones"/> の、影の色を塗り先に合わせた複製の表(合わせるかはコンポーネントごとの設定なので、
            /// 同じレシピでも合わせない複製とは分ける)。
            /// </summary>
            internal readonly Dictionary<IrocaRecipe, Dictionary<Material, Material>> shadowMatchedClones =
                new Dictionary<IrocaRecipe, Dictionary<Material, Material>>();
            /// <summary>複製 → 元のマテリアル(別のレシピの複製をさらに複製しても、利用者が選んだ元をたどれるように)。</summary>
            internal readonly Dictionary<Material, Material> cloneRoots = new Dictionary<Material, Material>();
            /// <summary>範囲内で元テクスチャが使われた (コンポーネント, レシピ)。</summary>
            internal readonly HashSet<(IrocaRecolor, IrocaRecipe)> used = new HashSet<(IrocaRecolor, IrocaRecipe)>();
            /// <summary>
            /// ほかのツールが親子関係を変える前(<see cref="RecordScopes"/>)に、コンポーネントの範囲にあった Renderer。
            /// </summary>
            internal readonly Dictionary<IrocaRecolor, Renderer[]> recordedScopes = new Dictionary<IrocaRecolor, Renderer[]>();
        }

        /// <summary>
        /// 各コンポーネントの範囲にある Renderer を、ほかのツールが親子関係を変える前に記録する(NDMF の Resolving 段で呼ぶ)。
        /// Modular Avatar の Merge Armature・Bone Proxy や VRCFury の Armature Link は、衣装の骨の下の小物を
        /// アバター本体の骨の下へ移す。範囲をその時点の子だけで決めると、移された小物は色替えされない
        /// (シーンのプレビューとインスペクタは編集中の親子関係で範囲を見るので、色が変わって見えていた)。
        /// 1・2 段目では、その時点の子と、ここで記録したものを合わせて範囲にする。
        /// </summary>
        public static void RecordScopes(GameObject root, BuildState state) {
            foreach (var component in root.GetComponentsInChildren<IrocaRecolor>(true)) {
                state.recordedScopes[component] = component.GetComponentsInChildren<Renderer>(true);
            }
        }

        /// <summary>
        /// <paramref name="root"/>(ビルド用に複製されたアバター)配下の <see cref="IrocaRecolor"/> をすべて処理する。
        /// 差し替えたマテリアルの数を返す。
        /// </summary>
        public static int Apply(GameObject root, IHost host) => Apply(root, host, new BuildState(), Stage.Single);

        // テストがビルドせずに書き出しの合図を出す。
        internal static void RaiseBeforeApplyForTests() => BeforeApply?.Invoke();

        public static int Apply(GameObject root, IHost host, BuildState state, Stage stage) {
            // 開いているいろかウィンドウの編集中の内容をレシピへ書き出させる(直前の編集をビルドに乗せる)。
            if (stage != Stage.Late) {
                BeforeApply?.Invoke();
            }

            var components = new List<IrocaRecolor>(root.GetComponentsInChildren<IrocaRecolor>(true));
            int replaced = 0;
            // レシピを何枚作っても作業配列は使い回し、この段が終わったらまとめて手放す。
            var keepWorkBuffers = RecipeTextureBuilder.KeepWorkBuffers();
            try {
                // 深い順(同じ深さは見つかった順)。1 つのコンポーネントのレシピは並び順。
                var order = new List<(int depth, int index, IrocaRecolor c)>();
                for (int i = 0; i < components.Count; i++) {
                    order.Add((Depth(components[i].transform, root.transform), i, components[i]));
                }
                order.Sort((a, b) => a.depth != b.depth ? b.depth.CompareTo(a.depth) : a.index.CompareTo(b.index));

                // この段で、ゾーンがすべて無効のレシピが元の色のまま残した (コンポーネント, 元テクスチャ)。先に処理した
                // (自分か深い)ものだけが入るので、後から処理するものはその範囲を塗らない(深い方が勝つのと同じ順)。
                // 段ごとに作り直す(段の間に親子関係が変わると処理の順も変わるため)。
                var keptOriginal = new List<(IrocaRecolor component, Texture source)>();
                foreach (var (_, _, component) in order) {
                    var recipes = component.recipes;
                    if (recipes == null || recipes.Count == 0) {
                        if (stage != Stage.Late) {
                            host.Report(Problem.MissingRecipe, component, null, RecipeTextureBuilder.Failure.None);
                        }
                        continue;
                    }
                    for (int i = 0; i < recipes.Count; i++) {
                        // 消えたレシピへの参照は、空の欄(利用者が外している)と違って、色替えしたかったことを示す。
                        if (recipes[i] == null && stage != Stage.Late && IsLostReference(component, i)) {
                            host.Report(Problem.LostRecipe, component, null, RecipeTextureBuilder.Failure.None);
                        } else {
                            replaced += ApplyOne(component, recipes[i], host, state, stage, keptOriginal);
                        }
                    }
                }
            } finally {
                keepWorkBuffers.Dispose();
                // 1 段目はコンポーネントを残す(2 段目が範囲を知るため)。残っても VRChat SDK が
                // EditorOnly として外すので、2 段目が走らない経路でもアバターには残らない。
                if (stage != Stage.First) {
                    foreach (var c in components) {
                        if (c != null) {
                            Object.DestroyImmediate(c);
                        }
                    }
                }
            }
            return replaced;
        }

        // 欄に参照はあるのにアセットが無い(Missing)か。
        internal static bool IsLostReference(IrocaRecolor component, int index) {
            using (var so = new UnityEditor.SerializedObject(component)) {
                var list = so.FindProperty(nameof(IrocaRecolor.recipes));
                if (list == null || index >= list.arraySize) {
                    return false;
                }
                var element = list.GetArrayElementAtIndex(index);
                return element.objectReferenceValue == null && element.objectReferenceInstanceIDValue != 0;
            }
        }

        private static int ApplyOne(IrocaRecolor component, IrocaRecipe recipe, IHost host, BuildState state,
            Stage stage, List<(IrocaRecolor component, Texture source)> keptOriginal) {
            // 設定の問題は 1 回だけ報告する(2 段目では何も知らせずに飛ばす)。
            bool reportSetup = stage != Stage.Late;
            if (recipe == null) {
                if (reportSetup) {
                    host.Report(Problem.MissingRecipe, component, null, RecipeTextureBuilder.Failure.None);
                }
                return 0;
            }
            var source = recipe.sourceTexture;
            if (source == null) {
                if (reportSetup) {
                    host.Report(Problem.BuildFailed, component, recipe, RecipeTextureBuilder.Failure.NoSourceTexture);
                }
                return 0;
            }
            if (state.failed.Contains(recipe)) {
                return 0;
            }
            var key = (component, recipe);
            if (state.optedOut.Contains(recipe)) {
                // 前の段(か、同じレシピのほかのコンポーネント)で、ゾーンがすべて無効と分かっている。作り直さない。
                keptOriginal.Add((component, source));
                state.used.Add(key);
                return 0;
            }

            // 元マテリアル → 複製(null = 元テクスチャを参照していないので触らない)。2 段目も、同じレシピの
            // ほかのコンポーネントも同じ表を使う。
            if (!state.clones.TryGetValue(recipe, out var clones)) {
                state.clones[recipe] = clones = new Dictionary<Material, Material>();
            }
            if (!state.shadowMatchedClones.TryGetValue(recipe, out var shadowMatched)) {
                state.shadowMatchedClones[recipe] = shadowMatched = new Dictionary<Material, Material>();
            }
            state.built.TryGetValue(recipe, out var recolored);
            bool failed = false;
            // ゾーンがすべて無効と分かった(この範囲は元の色のまま)。
            bool keepOriginal = false;
            int replaced = 0;

            // 先に処理した(自分か深い)コンポーネントが、ゾーンがすべて無効のレシピでこの元テクスチャを元の色のまま
            // 残した範囲(その子か、親子関係が変わる前にその範囲にあったもの)か。
            bool anyKept = keptOriginal.Exists(k => k.source == source);
            bool KeptOriginal(Transform t) {
                if (!anyKept) {
                    return false;
                }
                foreach (var (keeper, kept) in keptOriginal) {
                    if (kept != source || keeper == null) {
                        continue;
                    }
                    if (t.IsChildOf(keeper.transform)) {
                        return true;
                    }
                    if (state.recordedScopes.TryGetValue(keeper, out var before)) {
                        foreach (var was in before) {
                            if (was != null && was.transform == t) {
                                return true;
                            }
                        }
                    }
                }
                return false;
            }

            // このコンポーネントで影の色を合わせると選ばれた、このレシピのメインテクスチャのマテリアルか。
            bool MatchesShadow(Material material, out Material root) {
                root = state.cloneRoots.TryGetValue(material, out var r) ? r : material;
                return component.shadowMatchMaterials != null && component.shadowMatchMaterials.Contains(root)
                       && MaterialShadowColors.MainTextureIs(root, source);
            }

            // 影の色を合わせる複製に、そのマテリアルが映す所を一番多く塗ったゾーンの色で影の色を書く(どのゾーンもほとんど
            // 塗っていなければ元の色のまま)。映す所は、このコンポーネントの範囲で元のマテリアル(か、その複製)を使う Renderer から
            // 求める。どこを塗るかの記録は、テクスチャを作った計算が残したもの(無ければここで 1 回計算する)。
            ZoneShareGrid shadowShares = null;
            bool shadowSharesRead = false;
            List<Renderer> shadowScope = null;
            Material RootOf(Material m) => state.cloneRoots.TryGetValue(m, out var cloneRoot) ? cloneRoot : m;
            void MatchShadow(Material clone, Material root) {
                if (!shadowSharesRead) {
                    shadowSharesRead = true;
                    shadowShares = RecipeZoneShares.Get(recipe, computeIfMissing: true);
                }
                shadowScope ??= new List<Renderer>(component.GetComponentsInChildren<Renderer>(true));
                var area = ShadowArea.Of(root, shadowScope, RootOf);
                if (MaterialShadowColors.TryChooseColors(shadowShares, area, MaterialShadowColors.ColorsOf(recipe),
                        out var sample, out var target)) {
                    MaterialShadowColors.Apply(clone, root, sample, target);
                }
            }

            // 元テクスチャを参照していれば複製して差し替えたものを返す(参照していなければ null)。
            // Renderer の欄とアニメーションのキーフレームの両方から呼ぶ(同じマテリアルは同じ複製になる)。
            Material Swap(Material original) {
                if (original == null || failed || keepOriginal) {
                    return null;
                }
                bool matchShadow = MatchesShadow(original, out var root);
                var table = matchShadow ? shadowMatched : clones;
                if (table.TryGetValue(original, out var known)) {
                    if (known != null) {
                        state.used.Add(key);   // 先に作られた複製を使った(このコンポーネントの範囲でも使われている)
                    }
                    return known;
                }
                Material clone = null;
                if (MaterialTextureSlots.References(original, source)) {
                    state.used.Add(key);
                    if (recolored == null) {
                        recolored = host.BuildTexture(recipe, out var failure);
                        if (recolored == null && failure == RecipeTextureBuilder.Failure.NoEnabledZones) {
                            // 利用者が色替えを外している: 失敗ではない(報告しない)。この範囲は元の色のまま残す。
                            keepOriginal = true;
                            state.optedOut.Add(recipe);
                            return null;
                        }
                        if (recolored == null) {
                            failed = true;
                            state.failed.Add(recipe);
                            host.Report(Problem.BuildFailed, component, recipe, failure);
                            return null;
                        }
                        // 元テクスチャが色替え済みテクスチャに置き換わったことを知らせる。TexTransTool の
                        // TextureBlender・TextureConfigurator などは、元テクスチャを指定されると「置き換え前が同じもの」を
                        // 探すので、知らせないと色替えしたテクスチャを見つけられず、知らせも出さずに何もしない。NDMF は新しい物の参照を
                        // 一度でも引いた後に登録すると例外を出すので、作った直後(保存より前)に 1 回だけ登録する
                        // (2 段目は作ったものを使い回すので、ここを通らない)。範囲外で元テクスチャを使っている所はそのまま
                        // 元テクスチャなので、TexTransTool の効果が及ぶ範囲は色替えしないときと変わらない。
                        host.RegisterReplaced(source, recolored);
                        host.SaveAsset(recolored);
                        state.built[recipe] = recolored;
                    }
                    clone = Object.Instantiate(original);
                    clone.name = original.name;
                    ReplaceTexture(clone, source, recolored);
                    state.cloneRoots[clone] = root;
                    if (matchShadow) {
                        MatchShadow(clone, root);
                    }
                    host.SaveAsset(clone);
                    host.RegisterReplaced(original, clone);
                    replaced++;
                }
                table[original] = clone;
                return clone;
            }

            // 範囲 = いまの子 + 親子関係が変わる前に範囲にあったもの(ほかのツールが骨の下へ移した小物など)。
            var scope = component.transform;
            var renderers = new List<Renderer>(component.GetComponentsInChildren<Renderer>(true));
            HashSet<Transform> moved = null;
            if (state.recordedScopes.TryGetValue(component, out var recorded)) {
                foreach (var r in recorded) {
                    if (r == null || r.transform.IsChildOf(scope)) {
                        continue;
                    }
                    moved ??= new HashSet<Transform>();
                    if (moved.Add(r.transform)) {
                        renderers.Add(r);
                    }
                }
            }

            foreach (var renderer in renderers) {
                if (KeptOriginal(renderer.transform)) {
                    continue;
                }
                var mats = renderer.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++) {
                    var clone = Swap(mats[i]);
                    if (clone == null) {
                        continue;
                    }
                    mats[i] = clone;
                    changed = true;
                }
                if (failed) {
                    return replaced;
                }
                if (keepOriginal) {
                    return KeepOriginal();
                }
                if (changed) {
                    renderer.sharedMaterials = mats;
                }
            }

            // 衣装・表情のトグルなど、アニメーションで後から切り替わるマテリアルも同じ規則で差し替える。
            host.RewriteAnimatedMaterials(
                t => (t.IsChildOf(scope) || (moved != null && moved.Contains(t))) && !KeptOriginal(t),
                m => Swap(m) ?? m);
            if (failed) {
                return replaced;
            }
            if (keepOriginal) {
                return KeepOriginal();
            }

            // 「使っていない」は最後の段で判断する(2 段目で入ったマテリアルで使われることがある)。
            if (stage != Stage.First && !state.used.Contains(key)) {
                host.Report(Problem.TextureNotUsedInScope, component, recipe, RecipeTextureBuilder.Failure.None);
            }
            return replaced;

            // ゾーンがすべて無効と分かった(最初に元テクスチャを使う所で分かるので、まだ何も差し替えていない)。
            // この範囲を、この段で後から処理するものに知らせる。
            int KeepOriginal() {
                keptOriginal.Add((component, source));
                state.used.Add(key);
                return replaced;
            }
        }

        private static void ReplaceTexture(Material material, Texture from, Texture to) {
            foreach (int id in material.GetTexturePropertyNameIDs()) {
                if (material.GetTexture(id) == from) {
                    material.SetTexture(id, to);
                }
            }
        }

        private static int Depth(Transform t, Transform root) {
            int d = 0;
            for (var p = t; p != null && p != root; p = p.parent) {
                d++;
            }
            return d;
        }
    }
}
