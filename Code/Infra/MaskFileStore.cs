// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// マスクデータ（<see cref="MaskState"/>）の永続化を担う。
    /// 保存先は <c>&lt;Project&gt;/UserSettings/Iroca/MaskCache/&lt;テクスチャGUID&gt;.iroca-mask.json</c> で、
    /// git 非追跡フォルダ（個人作業データ）に置く。GUID ベースのため
    /// テクスチャの rename / move には自動追従する。
    /// </summary>
    internal static class MaskFileStore {
        private const string CacheDirRelative = "UserSettings/Iroca/MaskCache";
        private const string MaskFileExtension = ".iroca-mask.json";

        // パス解決・GUID 指定削除・orphan 整理は SessionFileStore と共通（GuidFileCache）。
        private static readonly GuidFileCache Files =
            new GuidFileCache(CacheDirRelative, MaskFileExtension, () => LogText.KindMask);

        /// <summary>
        /// プロジェクトルート直下の <c>UserSettings/Iroca/MaskCache</c> 絶対パスを返す。
        /// </summary>
        public static string CacheDir => Files.CacheDir;

        private static string MaskFilePath(string texturePath) => Files.PathForAsset(texturePath);

        /// <summary>
        /// 指定テクスチャの <see cref="MaskState"/> を保存する。
        /// 中身が空（共通もゾーンも未設定）の場合は既存ファイルを削除して終わる。
        /// 保存先パスが解決できない（テクスチャ未設定/Assets 外）場合や中身が空の場合は
        /// 「保存すべきものが無い＝成功」として true。実際の書き込みに失敗したときだけ false。
        /// <para>
        /// <paramref name="lastLoadFailed"/> が true（このセッションで既存ファイルを
        /// 読み込めていない）のときは破壊的動作を抑止する: 空保存でも既存ファイルを
        /// 削除せず、上書き時は先に <c>.bak</c> へ退避する。ウイルススキャナ等による
        /// 一時的な読込失敗のせいで、空保存が無傷のファイルを恒久的に削除するのを防ぐ。
        /// </para>
        /// </summary>
        public static bool SaveMask(string texturePath, MaskState state, bool lastLoadFailed = false) {
            SaveQueue.Finish();
            return PrepareSave(texturePath, state, lastLoadFailed)();
        }

        /// <summary>
        /// <paramref name="state"/> をファイルへ書く処理を返す(決まりは <see cref="SaveMask"/> と同じ)。呼ぶのはメインスレッドだけ。
        /// 返した処理は、どのスレッドで動かしてもよい(<see cref="SaveQueue"/>)ので、<paramref name="state"/> はこの後で書き換えない
        /// (保存のたびに作る写しを渡す。<c>EditingSession.ToSaveState</c>)。
        /// </summary>
        internal static Func<bool> PrepareSave(string texturePath, MaskState state, bool lastLoadFailed) {
            string path = MaskFilePath(texturePath);
            if (string.IsNullOrEmpty(path)) {
                return () => true;
            }
            string dir = CacheDir;
            // 読めなかった保存が残っている間は、布の場所だけの内容で上書きしない。
            bool empty = state == null || IsEmpty(state) || (lastLoadFailed && !HasLayerData(state));
            if (!empty) {
                state.schemaVersion = MaskState.CurrentSchemaVersion;
                if (!HasLayerData(state)) {
                    // 布の場所だけのファイル。0.4.0 までは、寸法が 0 のファイルを「読めなかったマスク」とみなす(前のバージョンへ戻すと、開くたびに帯が出る)ので、
                    // 1×1 の空のマスクとして書く。読むときは、層が無ければ寸法を見ない(EditingSession.IsClothOnly)。
                    state = new MaskState { width = 1, height = 1, clothArea = state.clothArea, schemaVersion = MaskState.CurrentSchemaVersion };
                }
            }
            return () => Write(path, dir, empty ? null : state, lastLoadFailed);
        }

        // state が null なら空のマスク(ファイルを消す)。
        private static bool Write(string path, string dir, MaskState state, bool lastLoadFailed) {
            if (state == null) {
                if (File.Exists(path)) {
                    if (lastLoadFailed) {
                        IrocaLog.Warning(LogText.MaskKeptAfterLoadFailure(path));
                        return true;
                    }
                    try { File.Delete(path); } catch (Exception ex) { IrocaLog.Warning(LogText.MaskDeleteFailed(path), ex); return false; }
                }
                return true;
            }

            try {
                Directory.CreateDirectory(dir);
                if (lastLoadFailed && File.Exists(path)) {
                    // 読めなかった既存データを上書きする前に退避する（失敗しても保存は続行）。
                    try {
                        File.Copy(path, path + ".bak", overwrite: true);
                        IrocaLog.Info(LogText.MaskBackedUp(path + ".bak"));
                    } catch (Exception ex) { IrocaLog.Warning(LogText.MaskBackupFailed(path), ex); }
                }
                // 自動保存は編集のたびに来るが、マスクが変わっていなければファイルは同じ中身のまま(書かない)。
                AtomicFile.WriteAllTextIfChanged(path, JsonUtility.ToJson(state));
                return true;
            } catch (Exception ex) {
                IrocaLog.Warning(LogText.MaskSaveFailed(path), ex);
                return false;
            }
        }

        /// <summary>
        /// 指定テクスチャの <see cref="MaskState"/> を読み込む。
        /// ファイルが無い・破損していれば <c>null</c> を返す。
        /// <paramref name="unreadable"/> は「ファイルは存在するのに読めなかった」ときだけ true
        /// （呼び出し側はこのセッションでの破壊的保存を抑止すること）。
        /// </summary>
        public static MaskState LoadMask(string texturePath, out bool unreadable) {
            unreadable = false;
            SaveQueue.Finish();
            Files.RestoreOrphanFor(texturePath);
            string path = MaskFilePath(texturePath);
            if (string.IsNullOrEmpty(path)) {
                return null;
            }
            if (!File.Exists(path)) {
                return null;
            }
            try {
                var state = JsonUtility.FromJson<MaskState>(AtomicFile.ReadAllText(path));
                // JsonUtility は空文字や "null" で例外を投げずに null を返す。ここを見落とすと
                // 「ファイルはあるのに読めなかった」を「マスク無し」と誤認し、破壊的保存の抑止
                // (lastLoadFailed) が効かないまま空マスクで上書き＝手描きマスクの恒久喪失になる。
                // SessionFileStore.LoadSession は同じケースを unreadable=true にしており、
                // ここだけ非対称だった。
                if (state == null) { unreadable = true; return null; }
                return state;
            } catch (Exception ex) {
                IrocaLog.Warning(LogText.MaskLoadFailed(path), ex);
                unreadable = true;
                return null;
            }
        }

        /// <summary>
        /// GUID 直接指定でマスクファイルを <c>.orphan</c> へ退避する(テクスチャ削除フックから。<see cref="CleanupOrphans"/> の説明)。
        /// </summary>
        public static void RetireMaskByGuid(string guid) {
            SaveQueue.Finish();
            Files.RetireByGuid(guid);
        }

        /// <summary><see cref="RetireMaskByGuid"/> を複数の GUID にまとめて(フォルダの列挙は 1 回)。</summary>
        public static void RetireMasksByGuids(System.Collections.Generic.ICollection<string> guids) {
            SaveQueue.Finish();
            Files.RetireByGuids(guids);
        }

        /// <summary>
        /// MaskCache を走査し、対応するテクスチャ（GUID）が見つからないファイルを整理する。
        /// AssetWatcher の delete フックを取りこぼした場合の二段構え。
        /// <para>
        /// GUID が未解決というだけでは即削除しない: ブランチ切替中・Library 再構築中など
        /// 一時的に GUID を引けないだけのことがあり、その瞬間に消すと手描きマスクが恒久的に失われる
        /// （ブランチを戻しても復元不能）。そこで未解決ファイルは <c>.orphan</c> へリネーム退避し、
        /// GUID が再び解決できたら元名へ復元、猶予期間（30 日。<see cref="GuidFileCache"/> が持つ）を
        /// 超えて未解決のままの退避ファイルだけを実削除する。CleanupOrphans は Load より先に走る
        /// （<c>IrocaWindow.OnEnable</c>）ので、退避→復元は読み込み前に完了する。
        /// </para>
        /// </summary>
        public static void CleanupOrphans() {
            SaveQueue.Finish();
            Files.CleanupOrphans();
        }

        internal static bool IsEmpty(MaskState state) =>
            state == null || (!HasLayerData(state) && string.IsNullOrEmpty(state.clothArea));

        /// <summary>層(除外・含める)を 1 枚でも持つか。布の場所は数えない。</summary>
        internal static bool HasLayerData(MaskState state) {
            if (state == null) {
                return false;
            }
            bool hasCommon = !string.IsNullOrEmpty(state.commonMaskBase64);
            return hasCommon || HasAnyEntry(state.zones) || HasAnyEntry(state.zoneIncludes);
        }

        private static bool HasAnyEntry(System.Collections.Generic.List<MaskZoneEntry> entries) {
            if (entries == null) {
                return false;
            }
            foreach (var entry in entries) {
                if (entry == null) {
                    continue;
                }
                if (string.IsNullOrEmpty(entry.maskBase64)) {
                    continue;
                }
                return true;
            }
            return false;
        }
    }
}
