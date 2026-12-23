// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 編集中のテクスチャを使っているメッシュを探し、UV チャート地図(<see cref="UvChartMap"/>)の入力を作る。
    /// 見つからなければ null を返し、呼び出し側は今まで通り(メッシュ情報なし)で動く。
    ///
    /// 自動で探す順:
    ///   1. 開いているシーンの Renderer
    ///   2. テクスチャと同じ素材フォルダ(Assets/&lt;作者やモデル名&gt;/ 配下)の Prefab のうち、
    ///      このテクスチャ(か書き出し物)に依存するもの(<see cref="PrefabsUsing"/>。読み込む前に依存で絞る)
    /// マテリアルの対応は「メインテクスチャがこのテクスチャ」か「このテクスチャを Iroca で書き出したもの
    /// (&lt;元の名前&gt;_recolored*.png、同じフォルダ)」。後者は、書き出し後にマテリアルを差し替えたあと
    /// 元のテクスチャを開き直したときに、メッシュを見失わないため。
    /// たどれないとき(FBX の既定マテリアルのまま等)は <see cref="FromObject"/> で手動指定する。
    /// </summary>
    internal static class MeshUvLocator {
        // メインテクスチャかもしれない欄を入れるリスト(MaterialColorSettings.MainTextureCandidates が入れる。
        // メインスレッドだけで使う)。
        private static readonly List<string> s_mainTextureCandidates = new List<string>();

        internal sealed class Found {
            public UvChartSource source;
            /// <summary>シーン上のパスや Prefab のパスと Renderer 名(表示・報告用)。</summary>
            public string origin;
            public Renderer renderer;
            public int submesh;
            /// <summary>マテリアルがこのテクスチャ(か書き出し物)を参照していたか。手動指定で参照が無いものは false。</summary>
            public bool matchedTexture;
        }

        internal sealed class Result {
            public readonly List<Found> found = new List<Found>();
            /// <summary>UV か三角形を読めなかったサブメッシュの数(Read/Write 無効など)。</summary>
            public int unreadable;
            /// <summary>どこで見つけたか("scene" / "project" / "manual")。</summary>
            public string via;

            /// <summary>
            /// このテクスチャ(か同じ名前)を使うサブメッシュが 1 つも無く、全部のサブメッシュを使っているか
            /// (手動指定の最後の段。<see cref="FromObject"/>)。別のテクスチャの UV の島も混ざるので、表示でそう知らせる。
            /// </summary>
            public bool NoneMatchedTexture => found.Count > 0 && !found.Exists(f => f.matchedTexture);

            public List<UvChartSource> Sources() {
                var list = new List<UvChartSource>(found.Count);
                foreach (var f in found) {
                    list.Add(f.source);
                }
                return list;
            }
        }

        /// <summary>
        /// シーン → 同じ素材フォルダの Prefab の順に探す。使っているメッシュが無ければ null。
        /// あったが 1 つも読めなければ found が空で unreadable &gt; 0 の結果を返す(案内を出すため)。
        /// </summary>
        public static Result FindForTexture(Texture2D texture)
            => texture != null ? FindForTexture(texture, TargetTextures(texture)) : null;

        /// <summary>
        /// <see cref="FindForTexture(Texture2D)"/> の、探すテクスチャの組(<see cref="TargetTextures"/>)を呼び出し側が持つ多重定義
        /// (編集画面は開いているテクスチャの組を覚えているので、同じアセットの検索を繰り返さない)。
        /// </summary>
        public static Result FindForTexture(Texture2D texture, HashSet<Texture> targets) {
            if (texture == null || targets == null) {
                return null;
            }

            var reads = new MeshReads();
            var scene = new Result { via = "scene" };
            foreach (var r in Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (EditorUtility.IsPersistent(r)) {
                    continue;
                }
                Collect(r, targets, scene, reads, requireMatch: true, originPrefix: ScenePath(r.transform));
            }
            if (scene.found.Count > 0) {
                return Dedup(scene);
            }

            var project = new Result { via = "project" };
            foreach (var path in PrefabsUsing(AssetRoot(AssetDatabase.GetAssetPath(texture)), targets)) {
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) {
                    continue;
                }
                foreach (var r in go.GetComponentsInChildren<Renderer>(true)) {
                    Collect(r, targets, project, reads, requireMatch: true, originPrefix: path + ":" + r.name);
                }
            }
            if (project.found.Count > 0) {
                return Dedup(project);
            }
            // 使っているメッシュはあったが読めなかった(Read/Write 無効など)。found は空で、件数だけ返す
            int unreadable = scene.unreadable + project.unreadable;
            return unreadable > 0 ? new Result { via = scene.unreadable > 0 ? "scene" : "project", unreadable = unreadable } : null;
        }

        // 素材フォルダから読み込む Prefab の上限(依存で絞った後)。同じテクスチャを使う Prefab が多い
        // (対応アバターごとの衣装の Prefab など)ときも、UV はほぼ同じなので先頭から読む分で足りる。
        private const int MaxProjectPrefabs = 8;

        /// <summary>
        /// 素材フォルダ(<paramref name="root"/>)の Prefab のうち、<paramref name="targets"/> のどれかに
        /// (マテリアルなどを通して)依存するもののパス。先頭から <see cref="MaxProjectPrefabs"/> 件まで。
        /// 依存は Prefab を読み込まずに引ける(AssetDatabase.GetDependencies)。以前はフォルダの Prefab を
        /// 全部読み込んでから調べていたので、衣装やアバターをまとめたフォルダでは、テクスチャを開いただけで
        /// エディタが止まり、読み込んだ分だけメモリも増えていた。
        /// 依存は Renderer のマテリアルへ届く種類だけをたどる(<see cref="MaterialCarriers"/>)。Unity に全部をたどらせると
        /// (recursive)、アニメーションやシェーダーの先まで読むので、アバターの Prefab 1 つで約 0.3 秒かかり、
        /// シーンにアバターが無いとテクスチャを開くたびにエディタが約 2 秒止まっていた(AssetDatabase はメインスレッド専用)。アバターの素材 69 枚で、
        /// 見つかるメッシュが全部たどったときと同じことを確かめてある(2026-11-01。依存の探索は 2777ms → 68ms)。
        /// </summary>
        internal static List<string> PrefabsUsing(string root, HashSet<Texture> targets) {
            var result = new List<string>();
            if (root == null || targets == null) {
                return result;
            }
            var targetPaths = new HashSet<string>();
            foreach (var t in targets) {
                string p = t != null ? AssetDatabase.GetAssetPath(t) : null;
                if (!string.IsNullOrEmpty(p)) {
                    targetPaths.Add(p);
                }
            }
            if (targetPaths.Count == 0) {
                return result;
            }

            // 同じ FBX・マテリアルを共有する Prefab が多いので、直接の依存は 1 回の探索の間だけ覚える。
            var direct = new Dictionary<string, string[]>();
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { root })) {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (ReachesAny(path, targetPaths, direct)) {
                    result.Add(path);
                }
                if (result.Count >= MaxProjectPrefabs) {
                    break;
                }
            }
            return result;
        }

        // Renderer のマテリアルを持ち得る種類(Prefab・ネストした Prefab・モデルの既定マテリアル・マテリアルの親・
        // ツールが .asset にまとめたマテリアル)。これ以外(.anim・.controller・.shader・.cs など)の先は、Renderer が
        // 直接使うマテリアルではないので、たどっても Collect で除かれる。
        private static readonly HashSet<string> MaterialCarriers = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase) {
            ".prefab", ".fbx", ".obj", ".dae", ".blend", ".3ds", ".max", ".ma", ".mb", ".dxf", ".mat", ".asset",
        };

        private static bool ReachesAny(string start, HashSet<string> targets, Dictionary<string, string[]> direct) {
            var seen = new HashSet<string> { start };
            var stack = new Stack<string>();
            stack.Push(start);
            while (stack.Count > 0) {
                string current = stack.Pop();
                if (!direct.TryGetValue(current, out var deps)) {
                    deps = AssetDatabase.GetDependencies(current, false);
                    direct.Add(current, deps);
                }
                foreach (var dep in deps) {
                    if (targets.Contains(dep)) {
                        return true;
                    }
                    if (MaterialCarriers.Contains(Path.GetExtension(dep)) && seen.Add(dep)) {
                        stack.Push(dep);
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 手動指定: シーンの GameObject・Prefab・FBX(モデル)の配下の Renderer から集める。
        /// 対応の強い順に 3 段で探す: (1) マテリアルがこのテクスチャ(か書き出し物)を参照、
        /// (2) 同じ名前のテクスチャを参照(FBX 付属のマテリアルが別フォルダの同名画像を指している場合)、
        /// (3) どれも無ければ全サブメッシュを matchedTexture = false で返す。
        /// </summary>
        public static Result FromObject(Object obj, Texture2D texture) {
            var go = obj as GameObject;
            if (go == null && obj != null) {
                go = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GetAssetPath(obj));
            }
            if (go == null) {
                return null;
            }
            var targets = texture != null ? TargetTextures(texture) : new HashSet<Texture>();
            string prefix = EditorUtility.IsPersistent(go) ? AssetDatabase.GetAssetPath(go) + ":" : "";

            var reads = new MeshReads();
            var matched = new Result { via = "manual" };
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) {
                Collect(r, targets, matched, reads, requireMatch: true, originPrefix: prefix + ScenePath(r.transform));
            }
            if (matched.found.Count > 0) {
                return Dedup(matched);
            }

            if (texture != null) {
                var byName = new Result { via = "manual" };
                foreach (var r in go.GetComponentsInChildren<Renderer>(true)) {
                    Collect(r, targets, byName, reads, requireMatch: true,
                            originPrefix: prefix + ScenePath(r.transform), nameStem: texture.name);
                }
                if (byName.found.Count > 0) {
                    return Dedup(byName);
                }
            }

            var all = new Result { via = "manual" };
            foreach (var r in go.GetComponentsInChildren<Renderer>(true)) {
                Collect(r, targets, all, reads, requireMatch: false, originPrefix: prefix + ScenePath(r.transform));
            }
            return all.found.Count > 0 || all.unreadable > 0 ? Dedup(all) : null;
        }

        /// <summary>
        /// このテクスチャ自身と、同じフォルダにある Iroca の書き出し物(&lt;名前&gt;_recolored*)。元が Assets の外
        /// (パッケージの中)なら、書き出しの置き場所(<see cref="PathUtils.ExportFolderFor"/>)にあるものも。
        /// </summary>
        internal static HashSet<Texture> TargetTextures(Texture2D texture) {
            var set = new HashSet<Texture> { texture };
            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path)) {
                return set;
            }
            string dir = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string stem = Path.GetFileNameWithoutExtension(path) + PathUtils.RecoloredSuffix;
            if (string.IsNullOrEmpty(dir)) {
                return set;
            }
            string exportDir = PathUtils.ExportFolderFor(path);
            var dirs = exportDir != dir && AssetDatabase.IsValidFolder(exportDir) ? new[] { dir, exportDir } : new[] { dir };
            foreach (var d in dirs) {
                foreach (var p in SiblingTexturePaths(d, stem)) {
                    if (!Path.GetFileNameWithoutExtension(p).StartsWith(stem, System.StringComparison.Ordinal)) {
                        continue;
                    }
                    var t = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                    if (t != null) {
                        set.Add(t);
                    }
                }
            }
            return set;
        }

        /// <summary>
        /// dir 直下にあって名前検索(stem)に掛かったテクスチャのパス。遅延列挙なので、名前の条件での絞り込みと
        /// 見つけた時点での打ち切りは呼び出し側(<see cref="TargetTextures"/> / <see cref="EditableSourceOf"/>)が行う。
        /// </summary>
        private static IEnumerable<string> SiblingTexturePaths(string dir, string stem) {
            foreach (var guid in AssetDatabase.FindAssets(stem + " t:Texture2D", new[] { dir })) {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetDirectoryName(p)?.Replace('\\', '/') != dir) {
                    continue;
                }
                yield return p;
            }
        }

        /// <summary>
        /// テクスチャの「素材フォルダ」= Assets/ 直下の 1 階層目(Assets/MyAvatar/Materials/... なら Assets/MyAvatar)。
        /// アバター素材は普通この単位で入っているので、プロジェクト全体を走査せずに済む。
        /// </summary>
        internal static string AssetRoot(string assetPath) {
            if (string.IsNullOrEmpty(assetPath)) {
                return null;
            }
            var parts = assetPath.Replace('\\', '/').Split('/');
            if (parts.Length < 3 || parts[0] != "Assets") {
                return null;
            }
            return parts[0] + "/" + parts[1];
        }

        /// <summary>
        /// 1 回の探索の間だけ、メッシュから読んだ UV と、結果ごとに見たサブメッシュを覚える。同じメッシュを
        /// 複数の Renderer・複数のサブメッシュから読むたびに、頂点の数の UV を読み直していた。
        /// </summary>
        private sealed class MeshReads {
            // メッシュ(インスタンス ID) → UV0(null = 読めなかった・空)
            public readonly Dictionary<int, Vector2[]> uv = new Dictionary<int, Vector2[]>();
            private readonly Dictionary<Result, Dictionary<(int, int), bool>> _seen =
                new Dictionary<Result, Dictionary<(int, int), bool>>();

            /// <summary>結果 result で見た (メッシュ, サブメッシュ) → 見つけたか(false = 読めなかった)。</summary>
            public Dictionary<(int, int), bool> For(Result result) {
                if (!_seen.TryGetValue(result, out var seen)) {
                    _seen.Add(result, seen = new Dictionary<(int, int), bool>());
                }
                return seen;
            }

            public Vector2[] UvOf(Mesh mesh) {
                int id = mesh.GetInstanceID();
                if (!uv.TryGetValue(id, out var arr)) {
                    MeshReading.TryReadUv0(mesh, out arr);
                    uv.Add(id, arr);
                }
                return arr;
            }
        }

        // reads: 同じ探索の中で読んだもの(MeshReads)。同じ (メッシュ, サブメッシュ) が 2 度目に来たら読み直さない:
        // 見つけたものは Dedup が後から落とすので足さず、読めなかったものは読めない数だけを足す(以前と同じ数)。
        private static void Collect(Renderer r, HashSet<Texture> targets, Result result, MeshReads reads,
                                    bool requireMatch, string originPrefix, string nameStem = null) {
            var seen = reads.For(result);
            Mesh mesh = SharedMeshOf(r);
            if (mesh == null) {
                return;
            }
            var mats = r.sharedMaterials;
            int n = Mathf.Min(mats.Length, mesh.subMeshCount);
            for (int s = 0; s < n; s++) {
                var mat = mats[s];
                bool match = MainTextureOf(mat, targets, nameStem, out string prop);
                if (requireMatch && !match) {
                    continue;
                }
                var key = (mesh.GetInstanceID(), s);
                if (seen.TryGetValue(key, out bool foundBefore)) {
                    if (!foundBefore) {
                        result.unreadable++;
                    }
                    continue;
                }
                var src = Read(mesh, s, reads, out bool notTriangles);
                // 線・点のサブメッシュは色を塗る面ではない。見つけた物にも、読めなかった数にも入れない。
                if (notTriangles) {
                    continue;
                }
                seen.Add(key, src != null);
                if (src == null) { result.unreadable++; continue; }
                src.name = r.name + (mesh.subMeshCount > 1 ? "[" + s + "]" : "");
                if (match && mat != null) {
                    src.scale = mat.GetTextureScale(prop);
                    src.offset = mat.GetTextureOffset(prop);
                }
                result.found.Add(new Found {
                    source = src,
                    origin = originPrefix,
                    renderer = r,
                    submesh = s,
                    matchedTexture = match,
                });
            }
        }

        /// <summary>マテリアルのメインテクスチャが targets のどれかなら true(そのプロパティ名も返す)。</summary>
        internal static bool UsesTexture(Material mat, HashSet<Texture> targets, out string property)
            => MainTextureOf(mat, targets, null, out property);

        /// <summary>
        /// マテリアルのメインテクスチャ(<see cref="MaterialColorSettings.MainTextureCandidates"/> の欄のうち、最初に
        /// テクスチャが差してあるもの)。無ければ null。
        /// </summary>
        internal static Texture MainTexture(Material mat) {
            if (mat == null) {
                return null;
            }
            MaterialColorSettings.MainTextureCandidates(mat, s_mainTextureCandidates);
            foreach (var p in s_mainTextureCandidates) {
                var t = mat.GetTexture(p);
                if (t != null) {
                    return t;
                }
            }
            return null;
        }

        /// <summary>
        /// いろかで開くテクスチャ。Iroca の書き出し物(&lt;名前&gt;_recolored*、同じフォルダ)なら元の &lt;名前&gt; を返す
        /// (書き出し物を開いて色を変えると二重に塗ることになる。<see cref="TargetTextures"/> の逆向き)。
        /// 画像のアセットでなければ null。
        /// </summary>
        internal static Texture2D EditableSourceOf(Texture tex) {
            var tex2d = tex as Texture2D;
            if (tex2d == null) {
                return null;
            }
            string path = AssetDatabase.GetAssetPath(tex2d);
            if (string.IsNullOrEmpty(path)) {
                return null;
            }
            string name = Path.GetFileNameWithoutExtension(path);
            int cut = name.IndexOf(PathUtils.RecoloredSuffix, System.StringComparison.Ordinal);
            if (cut <= 0) {
                return tex2d;
            }
            string stem = name.Substring(0, cut);
            // パッケージの中の元の書き出しは Assets/Iroca/Exports の下にある(元のフォルダへ戻して探す)。
            string dir = PathUtils.SourceFolderOfExport(Path.GetDirectoryName(path)?.Replace('\\', '/'));
            if (string.IsNullOrEmpty(dir) || !AssetDatabase.IsValidFolder(dir)) {
                return tex2d;
            }
            foreach (var p in SiblingTexturePaths(dir, stem)) {
                if (Path.GetFileNameWithoutExtension(p) != stem) {
                    continue;
                }
                var original = AssetDatabase.LoadAssetAtPath<Texture2D>(p);
                if (original != null) {
                    return original;
                }
            }
            return tex2d;
        }

        /// <summary>
        /// メインテクスチャが targets のどれかなら true。nameStem を渡すと、名前が同じ
        /// (か &lt;名前&gt;_recolored で始まる)テクスチャも対応とみなす(手動指定の 2 段目だけで使う)。
        /// </summary>
        private static bool MainTextureOf(Material mat, HashSet<Texture> targets, string nameStem, out string property) {
            property = null;
            if (mat == null) {
                return false;
            }
            MaterialColorSettings.MainTextureCandidates(mat, s_mainTextureCandidates);
            foreach (var p in s_mainTextureCandidates) {
                var t = mat.GetTexture(p);
                if (t == null) {
                    continue;
                }
                bool hit = targets.Contains(t)
                    || (nameStem != null && (t.name == nameStem
                        || t.name.StartsWith(nameStem + PathUtils.RecoloredSuffix, System.StringComparison.Ordinal)));
                if (hit) { property = p; return true; }
            }
            return false;
        }

        /// <summary>
        /// UV0 と三角形を読む(<see cref="MeshReading"/>)。読めなければ null。三角形でないサブメッシュ(線・点)は
        /// notTriangles = true で null(読めなかったのではない)。
        /// UV0 はメッシュで 1 つなので reads で 1 回だけ読み、同じメッシュのサブメッシュで同じ並びを共有する
        /// (UvChartSource の UV は読むだけ)。
        /// </summary>
        private static UvChartSource Read(Mesh mesh, int submesh, MeshReads reads, out bool notTriangles) {
            var kind = MeshReading.ReadTriangles(mesh, submesh, out var tris);
            notTriangles = kind == MeshReading.Triangles.NotTriangles;
            if (kind != MeshReading.Triangles.Ok) {
                return null;
            }
            var uv = reads.UvOf(mesh);
            return uv != null ? new UvChartSource { uv = uv, triangles = tris } : null;
        }

        /// <summary>
        /// <paramref name="renderers"/> のうち、<paramref name="material"/> で描くサブメッシュの UV(Tiling / Offset はそのマテリアルの
        /// メインテクスチャのもの)。<paramref name="rootOf"/> を渡すと、Renderer のマテリアルをそれで元のマテリアルへ戻してから比べる
        /// (非破壊ビルドの 2 段目は、Renderer に複製が入っている)。同じメッシュ・同じサブメッシュは 1 回。読めないものは飛ばす。
        /// 影の色をマテリアルごとに合わせるとき、マテリアルがテクスチャのどこを映すかを知るのに使う(<see cref="ShadowArea"/>)。
        /// </summary>
        internal static List<UvChartSource> SourcesUsing(Material material, IEnumerable<Renderer> renderers,
            System.Func<Material, Material> rootOf = null) {
            var list = new List<UvChartSource>();
            if (material == null || renderers == null) {
                return list;
            }
            var reads = new MeshReads();
            var seen = new HashSet<(int, int)>();
            foreach (var r in renderers) {
                Mesh mesh = r != null ? SharedMeshOf(r) : null;
                if (mesh == null) {
                    continue;
                }
                var mats = r.sharedMaterials;
                int n = Mathf.Min(mats.Length, mesh.subMeshCount);
                for (int s = 0; s < n; s++) {
                    var m = mats[s];
                    if (m == null || (rootOf != null ? rootOf(m) : m) != material || !seen.Add((mesh.GetInstanceID(), s))) {
                        continue;
                    }
                    var src = Read(mesh, s, reads, out _);
                    if (src == null) {
                        continue;
                    }
                    string prop = MaterialColorSettings.MainTextureProperty(m);
                    if (prop != null) {
                        src.scale = m.GetTextureScale(prop);
                        src.offset = m.GetTextureOffset(prop);
                    }
                    list.Add(src);
                }
            }
            return list;
        }

        /// <summary>
        /// <see cref="SourcesUsing"/> が読むサブメッシュの顔ぶれの指紋(メッシュ・サブメッシュ・頂点と添字の数・Tiling / Offset)。
        /// メッシュを読まずに求まるので、読んだ結果を使い回せるかの判定に使う。
        /// </summary>
        internal static long SourcesSignature(Material material, IEnumerable<Renderer> renderers,
            System.Func<Material, Material> rootOf = null) {
            unchecked {
                long hash = 17;
                if (material == null || renderers == null) {
                    return hash;
                }
                foreach (var r in renderers) {
                    Mesh mesh = r != null ? SharedMeshOf(r) : null;
                    if (mesh == null) {
                        continue;
                    }
                    var mats = r.sharedMaterials;
                    int n = Mathf.Min(mats.Length, mesh.subMeshCount);
                    for (int s = 0; s < n; s++) {
                        var m = mats[s];
                        if (m == null || (rootOf != null ? rootOf(m) : m) != material) {
                            continue;
                        }
                        hash = hash * 31 + mesh.GetInstanceID();
                        hash = hash * 31 + s;
                        hash = hash * 31 + mesh.vertexCount;
                        hash = hash * 31 + (long)mesh.GetIndexCount(s);
                        string prop = MaterialColorSettings.MainTextureProperty(m);
                        if (prop != null) {
                            hash = hash * 31 + m.GetTextureScale(prop).GetHashCode();
                            hash = hash * 31 + m.GetTextureOffset(prop).GetHashCode();
                        }
                    }
                }
                return hash;
            }
        }

        /// <summary>同じメッシュ・同じサブメッシュが複数の Renderer から見つかったら 1 つにする(UV は同じ)。</summary>
        private static Result Dedup(Result r) {
            var seen = new HashSet<(int, int)>();
            var outR = new Result { via = r.via, unreadable = r.unreadable };
            foreach (var f in r.found) {
                Mesh mesh = SharedMeshOf(f.renderer);
                if (mesh == null || seen.Add((mesh.GetInstanceID(), f.submesh))) {
                    outR.found.Add(f);
                }
            }
            return outR;
        }

        /// <summary>Renderer が描くメッシュ(SkinnedMeshRenderer か MeshFilter の sharedMesh)。無ければ null。</summary>
        private static Mesh SharedMeshOf(Renderer r)
            => r is SkinnedMeshRenderer smr ? smr.sharedMesh
                : r.TryGetComponent(out MeshFilter mf) ? mf.sharedMesh : null;

        private static string ScenePath(Transform t) {
            var names = new List<string>();
            for (; t != null; t = t.parent) {
                names.Add(t.name);
            }
            names.Reverse();
            return string.Join("/", names);
        }
    }
}
