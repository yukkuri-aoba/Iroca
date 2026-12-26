// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// レシピ(<see cref="IrocaRecipe"/>)の読み書きと検索。中身は編集状態
    /// (<see cref="IrocaSessionState"/>: ゾーン・処理設定・マスク)の JSON で、
    /// <see cref="SessionFileStore"/>(UserSettings、マスク抜き)と違いマスクまで丸ごと持つ。
    /// アバターと一緒に持ち運ぶ「正」はこちら。
    /// </summary>
    internal static class RecipeStore {
        /// <summary>新しく作るレシピの置き場所(既定)。元テクスチャのフォルダ(配布元の素材フォルダ)を汚さない。</summary>
        internal const string DefaultFolder = "Assets/Iroca/Recipes";

        /// <summary>
        /// レシピの中身を読む。空・壊れている・未対応のバージョンなら null。
        /// 戻り値は毎回新しいオブジェクト(呼び出し側が自由に変更してよい)。
        /// </summary>
        public static IrocaSessionState Load(IrocaRecipe recipe) {
            if (!HasReadableFormat(recipe)) {
                return null;
            }
            try {
                var state = JsonUtility.FromJson<IrocaSessionState>(recipe.sessionJson);
                if (state == null) {
                    return null;
                }
                if (state.zones == null) {
                    state.zones = new List<ColorZone>();
                }
                if (state.maskState == null) {
                    state.maskState = new MaskState();
                }
                return state;
            } catch (Exception ex) {
                IrocaLog.Warning(LogText.RecipeUnreadable(recipe.name), ex, recipe);
                return null;
            }
        }

        // 中身があり、このバージョンで読める形式か(新しいバージョンの形式なら警告を出す)。
        private static bool HasReadableFormat(IrocaRecipe recipe) {
            if (recipe == null || string.IsNullOrEmpty(recipe.sessionJson)) {
                return false;
            }
            if (recipe.formatVersion > IrocaRecipe.CurrentFormatVersion) {
                IrocaLog.Warning(LogText.RecipeTooNew(recipe.name), context: recipe);
                return false;
            }
            return true;
        }

        /// <summary>
        /// この中身を書くときの形式のバージョン。素材の領域で選ぶゾーンがあれば 2、無ければ 1。0.4.x までのいろかは選び方の欄を
        /// 知らず、そのまま読むと別の範囲を塗り、保存すると欄を消す。2 なら「新しい形式」と断る。使っていないゾーンも、
        /// 保存で欄が消えるのは同じなので数える。
        /// </summary>
        internal static int FormatVersionOf(IrocaSessionState state) {
            if (state?.zones != null) {
                foreach (var z in state.zones) {
                    if (z != null && z.selectionMethod == SelectionMethod.Material) {
                        return IrocaRecipe.CurrentFormatVersion;
                    }
                }
            }
            return IrocaRecipe.BaseFormatVersion;
        }

        // ゾーンだけを読むための形(マスクの文字列を作らない)。
        [Serializable]
        private sealed class ZonesOnly {
            public List<ColorZone> zones = new List<ColorZone>();
        }

        /// <summary>
        /// レシピのゾーンだけを読む。読めなければ null(判定は <see cref="Load"/> と同じ)。インスペクタと書き出し欄の要約に使う。
        /// 全部を読むと、マスクの文字列(4K で数 MB)まで作って持つことになる。
        /// </summary>
        public static List<ColorZone> LoadZones(IrocaRecipe recipe) {
            if (!HasReadableFormat(recipe)) {
                return null;
            }
            try {
                var summary = JsonUtility.FromJson<ZonesOnly>(recipe.sessionJson);
                if (summary == null) {
                    return null;
                }
                return summary.zones ?? new List<ColorZone>();
            } catch (Exception ex) {
                IrocaLog.Warning(LogText.RecipeUnreadable(recipe.name), ex, recipe);
                return null;
            }
        }

        /// <summary>
        /// 編集状態(マスクを含む全部)をレシピへ書く。内容が変わったときだけアセットを保存する。
        /// 変わったら true。マスクは呼び出し側で作業用バッファから state.maskState へ同期しておくこと。
        /// </summary>
        public static bool Save(IrocaRecipe recipe, IrocaSessionState state) => Save(recipe, state, keepUnreadable: false);

        /// <summary>
        /// <see cref="Save(IrocaRecipe, IrocaSessionState)"/> と同じだが、今の中身が読めないレシピ(新しいバージョンで
        /// 作られた等)は上書きしない(自動保存用)。読めるかは書き換えるときだけ確かめる。以前は自動保存のたびに
        /// マスク込みの全体を読み直していた。
        /// </summary>
        /// <param name="keepAsIs">
        /// 書こうとする JSON を受け取り、true なら書かない(その JSON がレシピの今の中身と同じ意味のままのとき。開いただけの
        /// 古い形のレシピを新しい形で書き直さない。<see cref="SessionPersistence"/>)。null なら見ない。
        /// </param>
        /// <param name="contentKnownReadable">
        /// 今の中身(文字列)は読めると、呼び出し側が分かっている(ウィンドウが自分で読んだ・書いた中身のまま)。true なら、読めるかを
        /// 確かめるために中身を読み直さない(変更のある自動保存のたびに、マスク込みの古い中身を全部解析していた)。
        /// 形式のバージョンはどちらでも確かめる。
        /// </param>
        public static bool SaveUnlessUnreadable(IrocaRecipe recipe, IrocaSessionState state, Func<string, bool> keepAsIs = null,
                                                bool contentKnownReadable = false)
            => Save(recipe, state, keepUnreadable: true, keepAsIs, contentKnownReadable);

        private static bool Save(IrocaRecipe recipe, IrocaSessionState state, bool keepUnreadable, Func<string, bool> keepAsIs = null,
                                 bool contentKnownReadable = false) {
            if (recipe == null || state == null) {
                return false;
            }
            string json = JsonUtility.ToJson(state);
            int formatVersion = FormatVersionOf(state);
            if (json == recipe.sessionJson && recipe.formatVersion == formatVersion) {
                return false;
            }
            if (keepAsIs != null && keepAsIs(json)) {
                return false;
            }
            if (keepUnreadable && !string.IsNullOrEmpty(recipe.sessionJson)) {
                bool readable = contentKnownReadable ? HasReadableFormat(recipe) : Load(recipe) != null;
                if (!readable) {
                    return false;
                }
            }
            // Undo には積まない(編集の Undo はウィンドウの編集状態側が持つ。自動保存のたびに
            // アセットの記録が積まれると、ウィンドウの Undo と二重になる)。
            recipe.sessionJson = json;
            recipe.formatVersion = formatVersion;
            // 中身を変えたのは今のバージョンの仕上がり(ウィンドウのプレビュー)を見てのことなので、
            // 今のバージョンで確かめたことにする。
            recipe.outputVersion = RecipeOutputVersion.Current;
            EditorUtility.SetDirty(recipe);
            AssetDatabase.SaveAssetIfDirty(recipe);
            return true;
        }

        /// <summary>
        /// 今のバージョンの仕上がりで確かめたことにする(<see cref="RecipeOutputVersion"/>。登録・インスペクタの「確かめた」・
        /// 確かめてからのアップロード)。<paramref name="undoName"/> を渡すと Undo に積む。変えたら true。
        /// </summary>
        public static bool MarkOutputChecked(IrocaRecipe recipe, string undoName = null) {
            if (recipe == null || recipe.outputVersion == RecipeOutputVersion.Current) {
                return false;
            }
            if (undoName != null) {
                Undo.RecordObject(recipe, undoName);
            }
            recipe.outputVersion = RecipeOutputVersion.Current;
            EditorUtility.SetDirty(recipe);
            AssetDatabase.SaveAssetIfDirty(recipe);
            return true;
        }

        /// <summary>指定テクスチャを元にするレシピを全部探す(パス順)。</summary>
        public static List<IrocaRecipe> FindForTexture(Texture2D texture) {
            var found = new List<IrocaRecipe>();
            if (texture == null) {
                return found;
            }
            var paths = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(IrocaRecipe))) {
                paths.Add(AssetDatabase.GUIDToAssetPath(guid));
            }
            paths.Sort(StringComparer.Ordinal);
            // レシピはマスク込みの編集状態(4K で数 MB の文字列)を持つので、全部を読み込むと重い。読み込む前に、
            // ファイルの参照先(GetDependencies。読み込まずに引ける)にテクスチャがあるものへ絞る。読み込み済みの
            // レシピは、保存前にインスペクタで元テクスチャを替えたものもあるので、参照先によらず中身で確かめる
            // (読み込み済みなので軽い)。最後はどれも今の中身(sourceTexture)で決めるので、結果は全部を読んだときと同じ。
            string texturePath = AssetDatabase.GetAssetPath(texture);
            HashSet<string> loaded = null;
            foreach (var r in Resources.FindObjectsOfTypeAll<IrocaRecipe>()) {
                string p = AssetDatabase.GetAssetPath(r);
                if (!string.IsNullOrEmpty(p)) {
                    (loaded ??= new HashSet<string>(StringComparer.Ordinal)).Add(p);
                }
            }
            foreach (var path in paths) {
                if (!string.IsNullOrEmpty(texturePath) && (loaded == null || !loaded.Contains(path))
                    && Array.IndexOf(AssetDatabase.GetDependencies(path, false), texturePath) < 0) {
                    continue;
                }
                var recipe = AssetDatabase.LoadAssetAtPath<IrocaRecipe>(path);
                if (recipe != null && recipe.sourceTexture == texture) {
                    found.Add(recipe);
                }
            }
            return found;
        }

        /// <summary>
        /// <see cref="Create"/> がこのテクスチャのレシピを作る先のパス。名前は元テクスチャ名で、
        /// 別フォルダの同名テクスチャのレシピなどと重なれば連番になる。登録の確認に出すパスと
        /// 実際にできるパスを同じ規則で求めるため、ここ 1 か所にまとめる。
        /// </summary>
        public static string PathForNew(Texture2D texture, string folder = DefaultFolder) {
            if (texture == null) {
                throw new ArgumentNullException(nameof(texture));
            }
            string path = $"{folder}/{PathUtils.SanitizeFileName(texture.name, "recipe")}.asset";
            // フォルダがまだ無ければ重なる物も無い(GenerateUniqueAssetPath は無いフォルダに空文字を返す)。
            return AssetDatabase.IsValidFolder(folder) ? AssetDatabase.GenerateUniqueAssetPath(path) : path;
        }

        /// <summary>
        /// 新しいレシピを作る(既定の置き場所は <see cref="DefaultFolder"/>)。名前は元テクスチャ名(重複したら連番)。
        /// </summary>
        public static IrocaRecipe Create(Texture2D texture, IrocaSessionState state, string folder = DefaultFolder) {
            if (texture == null) {
                throw new ArgumentNullException(nameof(texture));
            }
            EnsureFolder(folder);
            string path = PathForNew(texture, folder);
            var recipe = ScriptableObject.CreateInstance<IrocaRecipe>();
            recipe.sourceTexture = texture;
            recipe.sessionJson = state != null ? JsonUtility.ToJson(state) : "";
            recipe.formatVersion = FormatVersionOf(state);
            recipe.outputVersion = RecipeOutputVersion.Current;
            // CreateAsset がその場でファイルに書く。SaveAssets は呼ばない(プロジェクトの未保存のアセットを
            // 全部、利用者の知らないところで保存してしまう)。
            AssetDatabase.CreateAsset(recipe, path);
            return recipe;
        }

        private static void EnsureFolder(string assetFolder) {
            if (AssetDatabase.IsValidFolder(assetFolder)) {
                return;
            }
            string parent = Path.GetDirectoryName(assetFolder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent)) {
                EnsureFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, Path.GetFileName(assetFolder));
        }
    }
}
