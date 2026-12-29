// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca {
    /// <summary>
    /// Console に出す文(日本語と英語)。出すのは <c>IrocaLog</c> だけで、接頭辞 [Iroca] と原因はそちらが付ける。
    /// 画面にも出す文は <see cref="Localization"/> にある。
    /// </summary>
    internal static class LogText {
        private static bool Ja => Localization.IsJapanese;

        // ───────────── 共通 ─────────────

        public static string Unexpected => Ja
            ? "予期しないエラーが起きました。何度も起きるときは、このログの全文を添えて不具合を知らせてください。"
            : "An unexpected error occurred. If it keeps happening, please report it with the full text of this log.";

        public static string Cause(string message) => Ja ? $"（原因: {message}）" : $" (cause: {message})";

        // ───────────── マスク ─────────────

        public static string MaskUnreadable => Ja
            ? "保存してあるマスクを読み込めませんでした（データが壊れている可能性があります）。"
            : "A saved mask could not be read (its data may be broken).";

        public static string MaskPartSkipped => Ja
            ? "保存してあるマスクの一部を読み込めませんでした（データが壊れているか、テクスチャの大きさと合いません）。"
            : "Part of the saved mask could not be loaded (its data is broken or does not match the texture size).";

        public static string MaskLoadFailed(string path) => Ja
            ? $"マスクのファイルを読み込めませんでした: {path}"
            : $"The mask file could not be read: {path}";

        public static string MaskKeptAfterLoadFailure(string path) => Ja
            ? $"マスクのファイルを読み込めなかったので、空のマスクでは消さずに残しました: {path}"
            : $"The mask file could not be read earlier, so it was kept instead of being deleted for an empty mask: {path}";

        public static string MaskDeleteFailed(string path) => Ja
            ? $"マスクのファイルを消せませんでした。次に開くと、消したマスクが戻ることがあります: {path}"
            : $"The mask file could not be deleted. A cleared mask may come back the next time: {path}";

        public static string MaskBackedUp(string path) => Ja
            ? $"読み込めなかったマスクのファイルは、上書きする前に控えを残しました: {path}"
            : $"The mask file that could not be read was backed up before being overwritten: {path}";

        public static string MaskBackupFailed(string path) => Ja
            ? $"読み込めなかったマスクのファイルの控えを作れないまま上書きします: {path}"
            : $"The mask file that could not be read will be overwritten without a backup: {path}";

        public static string MaskSaveFailed(string path) => Ja
            ? $"マスクを保存できませんでした: {path}"
            : $"The mask could not be saved: {path}";

        public static string MaskResized(int oldWidth, int oldHeight, int width, int height) => Ja
            ? $"テクスチャの大きさが {oldWidth}×{oldHeight} から {width}×{height} に変わったので、マスクの大きさを合わせました。"
            : $"The texture size changed from {oldWidth}×{oldHeight} to {width}×{height}, so the masks were resized to match.";

        public static string MaskUndoNotKept => Ja
            ? "スクリプトの再読み込みの後は、それより前のマスクの操作を「元に戻す」で戻せません。"
            : "After the script reload, Undo cannot bring back mask edits made before it.";

        // ───────────── 編集内容(テクスチャごとの保存) ─────────────

        public static string SessionLoadFailed(string path) => Ja
            ? $"編集内容のファイルを読み込めませんでした: {path}"
            : $"The file with your edits could not be read: {path}";

        public static string SessionKeptAfterLoadFailure(string path) => Ja
            ? $"編集内容のファイルを読み込めなかったので、空の内容では消さずに残しました: {path}"
            : $"The file with your edits could not be read earlier, so it was kept instead of being deleted: {path}";

        public static string SessionDeleteFailed(string path) => Ja
            ? $"編集内容のファイルを消せませんでした。次に開くと、消した内容が戻ることがあります: {path}"
            : $"The file with your edits could not be deleted. Removed edits may come back the next time: {path}";

        public static string SessionBackedUp(string path) => Ja
            ? $"読み込めなかった編集内容のファイルは、上書きする前に控えを残しました: {path}"
            : $"The file with your edits that could not be read was backed up before being overwritten: {path}";

        public static string SessionBackupFailed(string path) => Ja
            ? $"読み込めなかった編集内容のファイルの控えを作れないまま上書きします: {path}"
            : $"The file with your edits that could not be read will be overwritten without a backup: {path}";

        public static string SessionSaveFailed(string path) => Ja
            ? $"編集内容を保存できませんでした: {path}"
            : $"Your edits could not be saved: {path}";

        public static string BoundRecipeNotRemembered => Ja
            ? "このテクスチャで使っているレシピを記録できませんでした。次に開くときに、選び直しが要ることがあります。"
            : "Could not remember which recipe this texture uses. You may need to choose it again the next time.";

        // ───────────── テクスチャごとの保存ファイルの整理 ─────────────

        public static string KindMask => Ja ? "マスク" : "mask";

        public static string KindSession => Ja ? "編集内容" : "edits";

        public static string KindBoundRecipe => Ja ? "レシピの記録" : "recipe link";

        public static string CarryOverFailed(string kind) => Ja
            ? $"以前の版で保存した{kind}を引き継げませんでした。"
            : $"The {kind} saved by an earlier version could not be carried over.";

        public static string SetAsideRestoreFailed(string kind, string path) => Ja
            ? $"よけておいた{kind}を元に戻せませんでした: {path}"
            : $"The {kind} that had been set aside could not be restored: {path}";

        public static string StoredFilesNotListed(string kind) => Ja
            ? $"保存してある{kind}の一覧を読めなかったので、整理を次の機会に回します。"
            : $"Could not list the saved {kind} files; they will be tidied up later.";

        public static string SetAsideFailed(string kind) => Ja
            ? $"使われていない{kind}のファイルをよけられませんでした。"
            : $"An unused {kind} file could not be set aside.";

        public static string OldFileNotDeleted(string kind) => Ja
            ? $"古い{kind}のファイルを消せませんでした。"
            : $"An old {kind} file could not be deleted.";

        public static string DeletedAssetEditsNotSetAside(string assetPath) => Ja
            ? $"消したアセットの保存内容をよけられませんでした: {assetPath}"
            : $"Could not set aside the saved edits of the deleted asset: {assetPath}";

        // ───────────── プリセット ─────────────

        public static string NotPresetFile(string path) => Ja
            ? $"いろかのプリセットではないファイルです: {path}"
            : $"Not an Iroca preset file: {path}";

        public static string PresetLoadFailed(string path) => Ja
            ? $"プリセットを読み込めませんでした: {path}"
            : $"The preset could not be loaded: {path}";

        public static string PresetDeleteFailed(string path) => Ja
            ? $"プリセットを削除できませんでした: {path}"
            : $"The preset could not be deleted: {path}";

        public static string PresetListFailed(string folder) => Ja
            ? $"プリセットの一覧を読み込めませんでした: {folder}"
            : $"The preset list could not be read: {folder}";

        public static string PresetFolderFailed(string folder) => Ja
            ? $"プリセットの保存先フォルダを作れませんでした: {folder}"
            : $"The preset folder could not be created: {folder}";

        public static string PresetSaveFailed(string path) => Ja
            ? $"プリセットを保存できませんでした: {path}"
            : $"The preset could not be saved: {path}";

        // ───────────── レシピ・非破壊の色替え ─────────────

        public static string RecipeUnreadable(string name) => Ja
            ? $"レシピ「{name}」を読み込めませんでした。"
            : $"The recipe \"{name}\" could not be read.";

        public static string RecipeTooNew(string name) => Ja
            ? $"レシピ「{name}」は、今より新しい版のいろかで作られているため読み込めません。いろかを最新の版に更新してください。"
            : $"The recipe \"{name}\" was made with a newer version of Iroca and cannot be read. Update Iroca to the latest version.";

        public static string SourceUnreadableForRecolor(string path) => Ja
            ? $"元テクスチャのファイルを読み込めないので、色替えできません。ファイルがあるか、ほかのアプリが使っていないかを確かめてください: {path}"
            : $"Cannot recolor because the source texture file could not be read. Check that the file exists and that no other app is using it: {path}";

        public static string RecoloredShapeAdjusted(string path) => Ja
            ? $"色替えしたテクスチャがインポート設定どおりの形にならなかったので、取り込み済みのテクスチャに合わせて作りました。ミップマップのフィルタ設定（Kaiser など）は反映されません。Build Settings の Asset Import Overrides が原因のことがあります: {path}"
            : $"The recolored texture did not come out as the import settings describe, so it was built to match the imported texture. Mipmap filter settings (such as Kaiser) are not applied. Asset Import Overrides in Build Settings can cause this: {path}";

        public static string RecoloredShapeDetail(string built, string imported) => Ja
            ? $"作れた形: {built} / 取り込み済みの形: {imported}"
            : $"Built: {built} / imported: {imported}";

        public static string RecoloredFormatKept(string format) => Ja
            ? $"色替えしたテクスチャを {format} にできなかったので、RGBA32 のままにします（見た目は同じですが、容量が大きくなります）。"
            : $"The recolored texture could not be converted to {format}, so it stays RGBA32 (it looks the same but takes more memory).";

        public static string TextureCacheUnreadable => Ja
            ? "作り置きのテクスチャを読み込めなかったので作り直します。"
            : "A cached texture could not be read, so it will be rebuilt.";

        public static string TextureCacheNotWritten => Ja
            ? "テクスチャを作り置きできませんでした（次に使うときに作り直します）。"
            : "The texture could not be cached (it will be rebuilt the next time).";

        public static string TextureCacheNotCleaned => Ja
            ? "作り置きのテクスチャを片付けられませんでした。"
            : "Cached textures could not be cleaned up.";

        public static string ShadowRecordNotWritten => Ja
            ? "影の色の記録を保存できませんでした（必要なときに作り直します）。"
            : "The shadow color record could not be saved (it will be rebuilt when needed).";

        // ───────────── 元の画像・書き出し・自動調整 ─────────────

        public static string SourceLoadFailed(string name) => Ja
            ? $"「{name}」の元のファイルを読み込めなかったので、Unity に取り込んだ画像を使います。画質が元のファイルより落ちることがあります。"
            : $"The source file of \"{name}\" could not be loaded, so the image imported by Unity is used. Its quality may be lower than the original file.";

        public static string SourceLocked(string name) => Ja
            ? $"「{name}」の元のファイルを開けませんでした。ほかのアプリで開いていないか確かめてください。開けるようになるまで、可能なら Unity に取り込んだ画像を使います。"
            : $"The source file of \"{name}\" could not be opened. Check that no other app is using it. Until it can be opened, the image imported by Unity is used if possible.";

        public static string ImportSettingsNotInherited(string metaPath) => Ja
            ? $"元のテクスチャのインポート設定を引き継げませんでした。書き出した画像のインポート設定を確かめてください（元の .meta ファイル: {metaPath}）。"
            : $"The import settings of the source texture could not be copied. Check the import settings of the exported image (source .meta file: {metaPath}).";

        public static string Exported(string path, double seconds) => Ja
            ? $"書き出しました: {path}（{seconds:F1} 秒）"
            : $"Exported: {path} ({seconds:F1} s)";

        public static string ExportFailed => Ja ? "書き出しに失敗しました。" : "The export failed.";

        public static string PreviewFailed => Ja ? "プレビューを作れませんでした。" : "The preview could not be updated.";

        public static string AutoTuneFailed => Ja ? "自動調整に失敗しました。" : "Auto-tune failed.";

        // ───────────── ウィンドウ ─────────────

        public static string EscKeyNotInstalled => Ja
            ? "ウィンドウの外で Esc キーを受け取る設定ができませんでした。"
            : "Could not set up the Esc key to work outside the window.";

        public static string EscKeyNotRemoved => Ja
            ? "Esc キーを受け取る設定を解除できませんでした。"
            : "Could not remove the Esc key setup.";

        public static string DiffViewUnavailable => Ja
            ? "差分の表示に使うファイルが見つからないため、差分を表示できません。VCC か ALCOM でいろかを入れ直してください。"
            : "A file needed by the difference view was not found, so differences cannot be shown. Reinstall Iroca with VCC or ALCOM.";

        public static string UvDetailFailed => Ja
            ? "UV の詳しい表示を作れませんでした。"
            : "The detailed UV view could not be built.";

        public static string FontsUnavailable => Ja
            ? "いろかのフォントを用意できなかったので、Unity の標準のフォントで表示します。"
            : "The Iroca fonts could not be prepared, so Unity's default fonts are used.";

        // ───────────── 自動操作(MCP・CLI) ─────────────

        public static string AutomationImagesNotCleaned => Ja
            ? "自動操作で作った画像を片付けられませんでした。"
            : "Images made by automation could not be cleaned up.";

        public static string AutomationResultNotWritten(string path) => Ja
            ? $"自動操作の結果のファイルを書けませんでした: {path}"
            : $"The automation result file could not be written: {path}";

        // ───────────── AI マスク提案 ─────────────

        public static string AiModelsCarriedOver(string from, string to) => Ja
            ? $"以前のフォルダにあった AI モデルを、共有フォルダへ引き継ぎました: {from} → {to}"
            : $"Moved over the AI models from the old folder to the shared folder: {from} → {to}";

        public static string AiModelsNotCarriedOver => Ja
            ? "AI モデルを新しい保存先へ引き継げませんでした。必要なときは、もう一度ダウンロードしてください。"
            : "The AI models could not be moved to the new folder. Download them again if asked.";

        public static string AiOldModelsDeleted(long megabytes, string folder) => Ja
            ? $"共有フォルダへ引き継いだ後の古い AI モデルを消しました（{megabytes} MB）: {folder}"
            : $"Deleted the old AI models after moving them to the shared folder ({megabytes} MB): {folder}";

        public static string AiRetryOnCpu => Ja
            ? "GPU で AI の計算に失敗したので、CPU でやり直します（時間が長くかかります）。"
            : "The AI computation failed on the GPU, so it is retried on the CPU (this takes longer).";

        public static string AiFailedGpuStep(string step) => Ja
            ? $"GPU で失敗した処理: {step}"
            : $"Step that failed on the GPU: {step}";

        public static string AiGpuPrepareFailed => Ja
            ? "GPU の準備に失敗しましたが、AI の計算はそのまま続けます。"
            : "Preparing the GPU failed; the AI computation continues anyway.";

        public static string AiZoomFailed => Ja
            ? "拡大してのやり直しに失敗したので、全体から作った提案を表示します。"
            : "The zoomed-in pass failed, so the suggestion made from the whole image is shown.";

        public static string AiModelCacheInUse(string path) => Ja
            ? $"変換済みの AI モデルを別のプログラムが使っていて開けないので、今回は変換し直します: {path}"
            : $"The converted AI model is in use by another program, so it is converted again this time: {path}";

        public static string AiModelCacheBroken(string path) => Ja
            ? $"変換済みの AI モデルを読み込めなかったので、削除して変換し直します: {path}"
            : $"The converted AI model could not be read, so it is deleted and converted again: {path}";

        public static string AiModelCacheNotSaved(string path) => Ja
            ? $"変換した AI モデルを保存できませんでした（次に使うときにもう一度変換します）: {path}"
            : $"The converted AI model could not be saved (it will be converted again the next time): {path}";

        public static string AiTempFolderNotDeleted(string prefix) => Ja
            ? $"AI モデルの変換に使った一時フォルダを消せませんでした。名前が {prefix} で始まるフォルダは、手で消してかまいません。"
            : $"A temporary folder used to convert the AI model could not be deleted. You can delete the folders whose names start with {prefix} by hand.";

        // ───────────── 開発者向け ─────────────

        /// <summary>使い終わった作業用メモリの返し忘れ(不具合の検出用)。<paramref name="list"/> は用途と回数。</summary>
        public static string WorkMemoryNotReturned(string list) => Ja
            ? $"返し忘れた作業用メモリを後から解放しました（用途=回数）:{list}"
            : $"Work memory that was never returned had to be freed later (usage=count):{list}";

        public static string WorkMemoryRemaining(string list) => Ja
            ? $"解放の後に残っている作業用メモリ:{list}"
            : $"Work memory still held after release:{list}";

        public static string DebugDumpEmpty => Ja
            ? "書き出すデバッグ情報がありません。"
            : "There is no debug data to write out.";

        public static string DebugDumpFailed => Ja
            ? "デバッグ情報を書き出せませんでした。"
            : "The debug data could not be written out.";

        public static string ReproDumped(string folder) => Ja
            ? $"再現データを書き出しました: {folder}"
            : $"Wrote the repro data: {folder}";

        public static string ReproDumpNextStep => Ja
            ? "回帰ケースにするには、フォルダを dev_safe/Tests/repro_cases/<名前>/ に置きます（詳しくは同じフォルダの README.md）。"
            : "To make it a regression case, put the folder in dev_safe/Tests/repro_cases/<name>/ (see README.md there).";
    }
}
