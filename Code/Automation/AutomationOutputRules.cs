// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 自動化(MCP の iroca_recolor・iroca_inspect、静的 API・batchmode の CLI)の安全の決まり。どの経路もここを呼ぶ
    /// (以前は MCP と静的 API で 2 系統あり、決まりが食い違っていた)。
    ///   - 読み書きするのはプロジェクトの下だけ。書き出すのは Assets/ の下の .png だけで、元のテクスチャそのものへは
    ///     置き換えの許しがあっても書かない。
    ///   - 既にあるファイルは、置き換えの許し(overwrite)があるときだけ置き換える。
    ///   - 比較画像は UserSettings/Iroca/mcp/preview に置く(Assets に増やさない。取り込みもしない)。
    ///   - 依頼の [u, v] は 0..1 の中だけ(NaN も断る)。
    /// ゾーンと全体設定の値の範囲は Core の <see cref="RecolorValueRanges"/> が受け持つ。
    /// </summary>
    internal static class AutomationOutputRules {
        /// <summary>
        /// 自動化が書く作業ファイルの置き場(比較画像・調べた縮小画像・CLI の結果)。git の追跡しない UserSettings の下に置き、
        /// Assets の取り込みの揺れを避ける。
        /// </summary>
        internal static string McpDir =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", "UserSettings/Iroca/mcp"));

        /// <summary>
        /// PNG の出力先を決めて確かめる。エラーなら文言、よければ null と出力先の絶対パス。
        /// 既にファイルがあれば、<paramref name="overwrite"/> が無い限り断る。既定の出力先は「適用して保存」の既定と同じ名前なので、
        /// 前に書き出してマテリアルに差している画像を黙って置き換えると、それを使うアバターの見た目まで変わる
        /// (UI の書き出しは同じ場面で確認を出す)。
        /// </summary>
        /// <param name="output">頼まれた出力先(空なら <paramref name="defaultOutput"/>)。</param>
        /// <param name="defaultOutput">既定の出力先。null なら出力先は必須。</param>
        /// <param name="sourceAbs">元のテクスチャの絶対パス(これと同じ所へは書かない)。null なら確かめない。</param>
        /// <param name="overwriteHint">既にあるときの案内に入れる、置き換えの許しの渡し方(MCP は "overwrite:true")。</param>
        internal static string ResolvePngOutput(string output, string defaultOutput, bool overwrite, string sourceAbs,
            string overwriteHint, out string outAbs) {
            outAbs = null;
            bool given = !string.IsNullOrWhiteSpace(output);
            if (!given && defaultOutput == null) {
                return "output path is empty.";
            }
            string path = given ? output.Trim() : defaultOutput;
            outAbs = ResolveOutputPath(path, out string invalidName);
            if (invalidName != null) {
                outAbs = null;
                return $"{(given ? "'output'" : "the default output")} has a name Windows cannot use: {invalidName} ({path})";
            }
            string rel = outAbs != null ? PathUtils.ToAssetsRelativeOrNull(outAbs) : null;
            if (rel == null) {
                outAbs = null;
                return given
                    ? $"'output' must be a .png path under Assets/: {output}"
                    : $"the default output ({path}) is outside Assets/; pass 'output' (a .png path under Assets/).";
            }
            // 出力先が元のテクスチャそのものだと、色替えの結果で原本を上書きして戻せなくなる。UI の「上書き保存」は
            // 明示の操作と確認がある(Undo は無い)が、自動化には何も無い。比べ方は大小無視(取りこぼして原本を壊すより断る)。
            if (sourceAbs != null && string.Equals(outAbs, sourceAbs, StringComparison.OrdinalIgnoreCase)) {
                outAbs = null;
                return "output must differ from the source texture "
                     + $"(recoloring in place would destroy the original irreversibly): {rel}";
            }
            if (!overwrite && File.Exists(outAbs)) {
                outAbs = null;
                return $"{rel} already exists (materials or avatars may use it). Ask the user before replacing it, "
                     + $"then call again with {overwriteHint}; or pass another 'output'.";
            }
            return null;
        }

        /// <summary>比較画像(左=前 / 中=後 / 右=変わった画素)の置き場の種類。</summary>
        internal const string PreviewKind = "preview";
        /// <summary>iroca_inspect の縮小画像の置き場の種類。</summary>
        internal const string InspectKind = "inspect";
        private static readonly string[] PerTextureKinds = { PreviewKind, InspectKind };

        /// <summary>
        /// テクスチャごとの作業画像の置き場(<c>mcp/&lt;種類&gt;/&lt;テクスチャ名&gt;_&lt;GUID&gt;.png</c>)。テクスチャごとに 1 枚
        /// (呼ぶたびに増えない)で、Assets の外。名前に GUID を全部入れるのは、テクスチャが消えた・名前が変わった画像を
        /// 見分けて消すため(<see cref="SweepPerTexturePngs"/>)。
        /// </summary>
        internal static string PerTexturePngPath(string kind, string textureAssetPath) {
            string stem = Path.GetFileNameWithoutExtension(textureAssetPath ?? "");
            string guid = string.IsNullOrEmpty(textureAssetPath) ? "" : AssetDatabase.AssetPathToGUID(textureAssetPath);
            return Path.Combine(McpDir, kind, $"{stem}_{(string.IsNullOrEmpty(guid) ? "x" : guid)}.png");
        }

        /// <summary>
        /// テクスチャごとの作業画像を書いてパスを返す。書く前に、もう要らない画像を消す(<see cref="SweepPerTexturePngs"/>)。
        /// </summary>
        internal static string WritePerTexturePng(string kind, string textureAssetPath, byte[] png) {
            SweepPerTexturePngs();
            string file = PerTexturePngPath(kind, textureAssetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            AtomicFile.WriteAllBytes(file, png);
            return file;
        }

        /// <summary>
        /// テクスチャごとの作業画像のうち、もう要らないものを消す: テクスチャが消えた・名前が変わった(今の名前の画像を別に書く)・
        /// 前の名前の形(GUID の先頭 8 桁)のもの・GUID の無いテクスチャのもの・書きかけの一時ファイル。画像は依頼の結果を
        /// 見るためだけのもので、消しても次の依頼でまた書く。メインスレッドで呼ぶ。消した数を返す(テスト用)。
        /// </summary>
        internal static int SweepPerTexturePngs() {
            int deleted = 0;
            foreach (string kind in PerTextureKinds) {
                string dir = Path.Combine(McpDir, kind);
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (string file in Directory.GetFiles(dir)) {
                    if (IsLivePerTexturePng(Path.GetFileName(file))) {
                        continue;
                    }
                    try {
                        File.Delete(file);
                        deleted++;
                    } catch (Exception) { /* 使用中などは次回 */ }
                }
            }
            return deleted;
        }

        // 「<今のテクスチャ名>_<引ける GUID>.png」か。
        private static bool IsLivePerTexturePng(string fileName) {
            if (!fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            string name = fileName.Substring(0, fileName.Length - ".png".Length);
            int sep = name.LastIndexOf('_');
            if (sep < 0) {
                return false;
            }
            string guid = name.Substring(sep + 1);
            if (guid.Length != 32) {
                return false;
            }
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            return !string.IsNullOrEmpty(assetPath)
                && AssetDatabase.GetMainAssetTypeAtPath(assetPath) != null
                && string.Equals(Path.GetFileNameWithoutExtension(assetPath), name.Substring(0, sep), StringComparison.Ordinal);
        }

        private static bool s_sweepScheduled;

        // 読み込み直しのたびと、アセットを消したときに 1 回点検する(置き場が無ければすぐ終わる)。
        [InitializeOnLoadMethod]
        private static void ScheduleSweep() {
            if (s_sweepScheduled) {
                return;
            }
            s_sweepScheduled = true;
            EditorApplication.delayCall += () => {
                s_sweepScheduled = false;
                try {
                    SweepPerTexturePngs();
                } catch (Exception ex) {
                    Debug.LogWarning($"[Iroca] Could not clean up the automation images: {ex.Message}");
                }
            };
        }

        private sealed class SweepOnDelete : AssetPostprocessor {
            private static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets,
                string[] movedAssets, string[] movedFromAssetPaths) {
                if ((deletedAssets != null && deletedAssets.Length > 0) || (movedAssets != null && movedAssets.Length > 0)) {
                    ScheduleSweep();
                }
            }
        }

        /// <summary>
        /// 依頼の [u, v](左下原点、0..1)を読む。無い・短い・範囲の外・NaN なら false。マスク操作・changes の at・
        /// iroca_inspect の points で共有する。JsonUtility は JSON の素の NaN を NaN のまま読むので、比べ方は「範囲の中か」
        /// にして NaN も落とす(以前の「&lt; 0 か &gt; 1」は NaN を通し、(int)NaN が端へ丸められて別の場所の色を拾った)。
        /// </summary>
        internal static bool TryReadUv(float[] at, out Vector2 uv) {
            uv = new Vector2(-1f, -1f);
            if (at == null || at.Length < 2 || !IsUnitInterval(at[0]) || !IsUnitInterval(at[1])) {
                return false;
            }
            uv = new Vector2(at[0], at[1]);
            return true;
        }

        /// <summary>0..1 の中か(NaN は false)。</summary>
        internal static bool IsUnitInterval(float x) => x >= 0f && x <= 1f;

        // Windows のファイル名に使えない文字(制御文字 0〜31 も)。Path.GetInvalidFileNameChars() は OS で変わるので自前で持つ。
        // 特に ':' は NTFS の代替データストリーム(名前:ストリーム名)の区切りで、土台の空ファイルが残ったり、
        // 別のファイル(元のテクスチャを含む)のストリームへ、置き換えの許しや元と同じ所への検査をすり抜けて書けたりする。
        private const string InvalidNameChars = "<>:\"|?*";

        private static readonly string[] ReservedNames = {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>
        /// パスの各区切り(フォルダ名・ファイル名)が Windows で使える名前かを確かめる。使えなければその理由、よければ null。
        /// 絶対パスの先頭のドライブ(C:)は見ない。"." と ".." はたどり直しなので、ここでは見ない(範囲の検査が受け持つ)。
        /// </summary>
        internal static string FindInvalidNamePart(string path) {
            string[] parts = path.Split('/', '\\');
            for (int i = 0; i < parts.Length; i++) {
                string part = parts[i];
                if (part.Length == 0 || part == "." || part == "..") {
                    continue;
                }
                if (i == 0 && part.Length == 2 && part[1] == ':' && char.IsLetter(part[0])) {
                    continue;
                }
                foreach (char c in part) {
                    if (c < 32 || InvalidNameChars.IndexOf(c) >= 0) {
                        string shown = c < 32 ? $"control character U+{(int)c:X4}" : $"'{c}'";
                        return $"{shown} is not allowed in '{part}'; names cannot contain < > : \" | ? * or control characters";
                    }
                }
                char last = part[part.Length - 1];
                if (last == ' ' || last == '.') {
                    return $"'{part}' must not end with a space or a period";
                }
                int dot = part.IndexOf('.');
                string stem = (dot < 0 ? part : part.Substring(0, dot)).TrimEnd(' ');
                if (Array.IndexOf(ReservedNames, stem.ToUpperInvariant()) >= 0) {
                    return $"'{part}' uses a reserved Windows name ({stem})";
                }
            }
            return null;
        }

        /// <summary>
        /// 出力パスを絶対パスへ解決する(無くてよい)。プロジェクトの下の .png だけ(自動化からの範囲外への書き込みと、
        /// 画像でないファイルを作るのを防ぐ)。満たさなければ null。名前に使えない文字などがあるときは null に加えて
        /// <paramref name="invalidName"/> にその理由を返す(生の文字列で見る。GetFullPath は ':' で例外になる版がある)。
        /// </summary>
        internal static string ResolveOutputPath(string path, out string invalidName) {
            invalidName = null;
            if (string.IsNullOrEmpty(path)) {
                return null;
            }
            invalidName = FindInvalidNamePart(path);
            if (invalidName != null) {
                return null;
            }
            string abs = ToProjectAbsolute(path);
            if (abs == null || !IsWithinProjectRoot(abs)) {
                return null;
            }
            if (!abs.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }
            // ".png" だけの名前は、名前の無い画像ファイルになる(Unity も拡張子だけのファイルとして扱う)。
            if (string.IsNullOrEmpty(Path.GetFileNameWithoutExtension(abs))) {
                invalidName = "the file name must have a name before '.png'";
                return null;
            }
            return abs;
        }

        /// <summary>絶対パスはそのまま、相対パスはプロジェクトのルートから絶対パスにする。できなければ null。</summary>
        internal static string ToProjectAbsolute(string path) {
            try {
                string projRoot = Path.GetDirectoryName(Application.dataPath);
                return Path.IsPathRooted(path)
                    ? Path.GetFullPath(path)
                    : Path.GetFullPath(Path.Combine(projRoot, path));
            } catch { return null; }
        }

        /// <summary>絶対パスがプロジェクトのルートの下か(パスのたどり直しや範囲外の読み書きを防ぐ)。</summary>
        internal static bool IsWithinProjectRoot(string absPath) {
            if (string.IsNullOrEmpty(absPath)) {
                return false;
            }
            string projRoot;
            try { projRoot = Path.GetFullPath(Path.GetDirectoryName(Application.dataPath)); } catch { return false; }
            // 末尾に区切りを付けて、"Proj" と "ProjectX" の前方一致の取り違えを防ぐ。
            string rootWithSep = projRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return absPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
        }
    }
}
