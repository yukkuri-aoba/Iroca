// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 編集セッション（<see cref="IrocaSessionState"/> のうちマスク以外＝ゾーン定義・色・
    /// 処理パラメータ）の永続化を担う。保存先は
    /// <c>&lt;Project&gt;/UserSettings/Iroca/SessionCache/&lt;テクスチャGUID&gt;.iroca-session.json</c> で、
    /// git 非追跡フォルダ（個人作業データ）に置く。GUID ベースのため
    /// テクスチャの rename / move には自動追従する。<see cref="MaskFileStore"/> と対になり、
    /// 「ウィンドウを閉じても、開き直したテクスチャの編集内容がまるごと復元される」を実現する。
    /// <para>
    /// マスク（<see cref="MaskState"/>）は <see cref="MaskFileStore"/> が別ファイルで管理する唯一の正。
    /// ここでは巨大な base64 を二重に持たないよう、書き出し時に maskState を空へ差し替える。
    /// </para>
    /// </summary>
    internal static class SessionFileStore {
        private const string CacheDirRelative = "UserSettings/Iroca/SessionCache";
        private const string SessionFileExtension = ".iroca-session.json";

        // パス解決・GUID 指定削除・orphan 整理は MaskFileStore と共通（GuidFileCache）。
        private static readonly GuidFileCache Files =
            new GuidFileCache(CacheDirRelative, SessionFileExtension, () => LogText.KindSession);

        /// <summary>
        /// プロジェクトルート直下の <c>UserSettings/Iroca/SessionCache</c> 絶対パスを返す。
        /// </summary>
        public static string CacheDir => Files.CacheDir;

        private static string SessionFilePath(string texturePath) => Files.PathForAsset(texturePath);

        // このテクスチャに最後に結び付いたレシピの GUID(1 行。SessionPersistence.RecipeFor)。セッションのファイルと同じ所に置くが、
        // 編集内容ではないので別のファイル(空のセッションはファイルごと消す)。
        private static readonly GuidFileCache BoundRecipeFiles =
            new GuidFileCache(CacheDirRelative, ".iroca-recipe", () => LogText.KindBoundRecipe);

        /// <summary>テクスチャに最後に結び付いたレシピの GUID を覚える(null・空なら忘れる)。覚えられなくても編集は続けられるので、失敗は警告だけ。</summary>
        public static void SaveBoundRecipeGuid(string texturePath, string recipeGuid) {
            string path = BoundRecipeFiles.PathForAsset(texturePath);
            if (path == null) {
                return;
            }
            try {
                if (string.IsNullOrEmpty(recipeGuid)) {
                    if (File.Exists(path)) {
                        File.Delete(path);
                    }
                    return;
                }
                Directory.CreateDirectory(CacheDir);
                AtomicFile.WriteAllTextIfChanged(path, recipeGuid);
            } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
                IrocaLog.Warning(LogText.BoundRecipeNotRemembered, ex);
            }
        }

        /// <summary>テクスチャに最後に結び付いたレシピの GUID(無い・読めなければ null)。</summary>
        public static string LoadBoundRecipeGuid(string texturePath) {
            BoundRecipeFiles.RestoreOrphanFor(texturePath);
            string path = BoundRecipeFiles.PathForAsset(texturePath);
            if (path == null || !File.Exists(path)) {
                return null;
            }
            try { return File.ReadAllText(path).Trim(); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// 指定テクスチャのセッションを保存する。
        /// ゾーンが無い（＝再着色を生まない実質空）セッションの場合は既存ファイルを削除して終わる。
        /// 保存先パスが解決できない（テクスチャ未設定/Assets 外）場合や空セッションは
        /// 「保存すべきものが無い＝成功」として true。実際の書き込みに失敗したときだけ false。
        /// <para>
        /// <paramref name="lastLoadFailed"/> が true（このセッションで既存ファイルを読み込めていない）
        /// のときは破壊的動作を抑止する: 空保存でも既存ファイルを削除せず、上書き時は先に
        /// <c>.bak</c> へ退避する。ウイルススキャナ等による一時的な読込失敗のせいで、
        /// 空保存が無傷のファイルを恒久的に削除するのを防ぐ（<see cref="MaskFileStore"/> と同じ防御）。
        /// </para>
        /// </summary>
        public static bool SaveSession(string texturePath, IrocaSessionState state, bool lastLoadFailed = false) {
            SaveQueue.Finish();
            return PrepareSave(texturePath, state, lastLoadFailed)();
        }

        /// <summary>
        /// 今の中身を写し取り、それをファイルへ書く処理を返す(決まりは <see cref="SaveSession"/> と同じ)。呼ぶのはメインスレッドだけ。
        /// 返した処理は、どのスレッドで動かしてもよい(<see cref="SaveQueue"/>)。
        /// </summary>
        internal static Func<bool> PrepareSave(string texturePath, IrocaSessionState state, bool lastLoadFailed) {
            string path = SessionFilePath(texturePath);
            if (string.IsNullOrEmpty(path)) {
                return () => true;
            }
            string dir = CacheDir;
            // マスクは MaskFileStore が唯一の正。二重に保存しないよう、空にした写しを書く。
            string json = IsEmpty(state) ? null : JsonUtility.ToJson(state.WithMasks(new MaskState()));
            return () => Write(path, dir, json, lastLoadFailed);
        }

        // json が null なら空のセッション(ファイルを消す)。
        private static bool Write(string path, string dir, string json, bool lastLoadFailed) {
            if (json == null) {
                if (File.Exists(path)) {
                    if (lastLoadFailed) {
                        IrocaLog.Warning(LogText.SessionKeptAfterLoadFailure(path));
                        return true;
                    }
                    try { File.Delete(path); } catch (Exception ex) { IrocaLog.Warning(LogText.SessionDeleteFailed(path), ex); return false; }
                }
                return true;
            }
            try {
                Directory.CreateDirectory(dir);
                if (lastLoadFailed && File.Exists(path)) {
                    // 読めなかった既存データを上書きする前に退避する（失敗しても保存は続行）。
                    try {
                        File.Copy(path, path + ".bak", overwrite: true);
                        IrocaLog.Info(LogText.SessionBackedUp(path + ".bak"));
                    } catch (Exception ex) { IrocaLog.Warning(LogText.SessionBackupFailed(path), ex); }
                }
                // 中身が変わっていなければ書かない(自動保存はマスクだけ・何も変わらない編集でも来る)。
                AtomicFile.WriteAllTextIfChanged(path, json);
                return true;
            } catch (Exception ex) {
                IrocaLog.Warning(LogText.SessionSaveFailed(path), ex);
                return false;
            }
        }

        /// <summary>
        /// 指定テクスチャのセッションを読み込む。
        /// ファイルが無い・破損していれば <c>null</c> を返す。
        /// <paramref name="unreadable"/> は「ファイルは存在するのに読めなかった」ときだけ true
        /// （呼び出し側はこのセッションでの破壊的保存を抑止すること）。
        /// 返すオブジェクトの maskState は常に空（マスクは別ストアが復元する）。
        /// </summary>
        public static IrocaSessionState LoadSession(string texturePath, out bool unreadable) {
            unreadable = false;
            SaveQueue.Finish();
            Files.RestoreOrphanFor(texturePath);
            string path = SessionFilePath(texturePath);
            if (string.IsNullOrEmpty(path)) {
                return null;
            }
            if (!File.Exists(path)) {
                return null;
            }
            try {
                var state = JsonUtility.FromJson<IrocaSessionState>(AtomicFile.ReadAllText(path));
                if (state == null) { unreadable = true; return null; }
                // 保存時に空へしているが、防御的に初期化して null 参照を避ける。
                if (state.zones == null) {
                    state.zones = new List<ColorZone>();
                }
                if (state.maskState == null) {
                    state.maskState = new MaskState();
                }
                return state;
            } catch (Exception ex) {
                IrocaLog.Warning(LogText.SessionLoadFailed(path), ex);
                unreadable = true;
                return null;
            }
        }

        /// <summary>
        /// GUID 直接指定でセッションファイルを <c>.orphan</c> へ退避する(テクスチャ削除フックから。<see cref="CleanupOrphans"/> の説明)。
        /// </summary>
        public static void RetireSessionByGuid(string guid) {
            SaveQueue.Finish();
            Files.RetireByGuid(guid);
            BoundRecipeFiles.RetireByGuid(guid);
        }

        /// <summary><see cref="RetireSessionByGuid"/> を複数の GUID にまとめて(フォルダの列挙はそれぞれ 1 回)。</summary>
        public static void RetireSessionsByGuids(System.Collections.Generic.ICollection<string> guids) {
            SaveQueue.Finish();
            Files.RetireByGuids(guids);
            BoundRecipeFiles.RetireByGuids(guids);
        }

        /// <summary>
        /// SessionCache を走査し、対応するテクスチャ（GUID）が見つからないファイルを整理する。
        /// AssetWatcher の delete フックを取りこぼした場合の二段構え。
        /// <para>
        /// GUID が未解決というだけでは即削除しない: ブランチ切替中・Library 再構築中など
        /// 一時的に GUID を引けないだけのことがあり、その瞬間に消すと編集内容が恒久的に失われる
        /// （ブランチを戻しても復元不能）。そこで未解決ファイルは <c>.orphan</c> へリネーム退避し、
        /// GUID が再び解決できたら元名へ復元、猶予期間（30 日。<see cref="GuidFileCache"/> が持つ）を
        /// 超えて未解決のままの退避ファイルだけを実削除する。CleanupOrphans は Load より先に走る
        /// （<c>IrocaWindow.OnEnable</c>）ので、退避→復元は読み込み前に完了する。
        /// </para>
        /// </summary>
        public static void CleanupOrphans() {
            SaveQueue.Finish();
            Files.CleanupOrphans();
            BoundRecipeFiles.CleanupOrphans();
        }

        // ゾーンが無ければ再着色は生まれない＝実質空。処理パラメータだけでは出力に影響しないため
        // 保存対象にしない（ファイルを無駄に増やさない）。
        internal static bool IsEmpty(IrocaSessionState state)
            => state == null || state.zones == null || state.zones.Count == 0;
    }
}
