// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 非破壊(NDMF)のレシピとの結び付け。
    /// <para>
    /// 編集中のテクスチャにレシピが結び付いていると、編集内容は UserSettings(個人の作業データ)に加えて
    /// レシピ(Assets。アバターの <see cref="IrocaRecolor"/> がビルド時に使う)にも保存し、開くときは
    /// レシピを正として読む。結び付くのは、そのレシピから開いたとき・登録したとき・そのテクスチャの
    /// レシピがプロジェクトに 1 つだけのとき。複数あって選ばれていなければ結び付けない(どれに書くか
    /// 決められないため。インスペクタの「いろかで開く」で選ぶ)。
    /// </para>
    /// </summary>
    public partial class IrocaWindow {
        // 自動化 API の窓口の実体(EditingWindows。自動化は UI の型を知らない)。
        private sealed class AutomationWindows : IEditingWindows {
            // 自動化からは確認を出さない(答える人がいない)。保存に失敗したまま切り替えたら false を返して警告にしてもらう。
            public bool OpenRecipe(IrocaRecipe recipe) => IrocaWindow.OpenRecipe(recipe, interactive: false);
            public bool OpenTexture(Texture2D texture) => IrocaWindow.OpenTexture(texture);
            public bool IsShowing(Texture2D texture, out IrocaRecipe boundRecipe) => IrocaWindow.IsShowing(texture, out boundRecipe);
            public IrocaSessionState EditingStateOf(Texture2D texture) => IrocaWindow.EditingStateOf(texture);
            public void ReloadFromRecipe(IrocaRecipe recipe, string undoName) => IrocaWindow.ReloadFromRecipe(recipe, undoName);

            public NativePixels ShareSourcePixels(Texture2D texture) {
                string path = texture != null ? AssetDatabase.GetAssetPath(texture) : null;
                foreach (var w in EditingSessionRegistry.Snapshot()) {
                    if (w is IrocaWindow win && win.Editing.Sources.ShareIfCurrent(texture, path) is NativePixels shared) {
                        return shared;
                    }
                }
                return null;
            }
        }

        [InitializeOnLoadMethod]
        private static void RegisterAutomationWindows() => EditingWindows.Current = new AutomationWindows();

        /// <summary>今のテクスチャに結び付いたレシピ(無ければ null)。</summary>
        internal IrocaRecipe BoundRecipe => EditingSession.BoundRecipeOf(Doc);

        /// <summary>
        /// インスペクタの「いろかで開く」から: レシピの元テクスチャを開き、そのレシピに結び付ける。
        /// 前のテクスチャの編集を保存できないまま切り替えたら false(<paramref name="interactive"/> なら切り替える前に確かめる)。
        /// </summary>
        internal static bool OpenRecipe(IrocaRecipe recipe, bool interactive = true) {
            if (recipe == null || recipe.sourceTexture == null) {
                return true;
            }
            // メニューと同じ開き方にする(素の GetWindow だとタブ名が型名になり、大きさも既定にならない)
            ShowWindow();
            var win = GetWindow<IrocaWindow>();
            win.Show();
            win.Focus();
            if (win.SourceTexture == recipe.sourceTexture && win.BoundRecipe == recipe) {
                return true;
            }
            win.SwitchSourceTexture(recipe.sourceTexture, recipe, interactive);
            return !win._lastSaveFailed;
        }

        /// <summary>
        /// 自動化 API(MCP)から: テクスチャを開く(そのテクスチャのレシピがプロジェクトに 1 つだけならそれに結び付く)。
        /// 既に開いていれば何もしない。確認は出さず、前のテクスチャの編集を保存できないまま切り替えたら false。
        /// </summary>
        internal static bool OpenTexture(Texture2D texture) {
            if (texture == null) {
                return true;
            }
            // メニューと同じ開き方にする(素の GetWindow だとタブ名が型名になり、大きさも既定にならない)
            ShowWindow();
            var win = GetWindow<IrocaWindow>();
            win.Show();
            win.Focus();
            if (win.SourceTexture == texture) {
                return true;
            }
            win.SwitchSourceTexture(texture);
            return !win._lastSaveFailed;
        }

        /// <summary>
        /// 編集するテクスチャを切り替える(今のテクスチャを保存 → 差し替え → 保存済みの編集内容を読む)。
        /// <paramref name="recipe"/> を渡すと、そのレシピに結び付けて読む。
        /// <paramref name="interactive"/> は利用者の操作から呼ぶとき: 保存に失敗したら、切り替える前に確かめる
        /// (<see cref="ConfirmSwitchAfterSaveFailure"/>)。自動化・テストの入口では確かめずに切り替え、通知だけ出す。
        /// 切り替えたら true(確かめてやめたら false)。
        /// </summary>
        internal bool SwitchSourceTexture(Texture2D newTex, IrocaRecipe recipe = null, bool interactive = false) {
            // 保存の失敗は何も知らせずに先へ進めない(前のテクスチャの編集は Undo の中にしか残らない)。
            if (!SavePersistedSessionForCurrentTexture()) {
                if (interactive && (SaveFailedSwitchChoiceForTests != null || !Application.isBatchMode)) {
                    if (!ConfirmSwitchAfterSaveFailure()) {
                        return false;
                    }
                } else {
                    ShowNotification(new GUIContent(Localization.EditSaveFailed));
                }
            }
            // Session をまるごと差し替えるため、深い Undo (RegisterCompleteObjectUndo) を使う。
            Editing.RecordMaskEdit(Localization.UndoChangeSourceTexture);
            // AI 提案の待ちは前のテクスチャのもの。マスクを読み直す道(RestoreFromSession)はテクスチャが無いと取り消さないので、
            // 「×」で閉じたときも残らないようにここで手放す。
            _maskView?.SuggestControllerIfCreated?.OnSourceChangedOrClosing();
            // テクスチャを選ぶ前に作ったゾーン・読んだプリセットは、そのテクスチャに編集内容が無ければ引き継ぐ。
            // Project で消したテクスチャ(参照は残るが == null)のゾーンは、そのテクスチャの編集なので引き継がない。
            var carried = ReferenceEquals(SourceTexture, null) && !SessionFileStore.IsEmpty(Session) ? Session : null;
            // Undo でこのテクスチャへ戻ったときに、同じゾーンを直す対象へ戻す。
            _maskView.RememberTargetOf(SourceTexture);
            SourceTexture = newTex;
            BindRecipe(recipe);
            _previewView.InvalidateSourceCache();
            _maskView.ClearBuffersOnTextureChange();
            _exportView?.OnSourceTextureChanged();
            if (SourceTexture != null) {
                var path = AssetDatabase.GetAssetPath(SourceTexture);
                _exportView.SetSourceTextureBaseName(Path.GetFileNameWithoutExtension(path));
            }
            LoadPersistedSessionForCurrentTexture();
            if (carried != null && SessionFileStore.IsEmpty(Session) && newTex != null) {
                Session = carried;
                Editing.NotifyChanged(EditChange.Replaced);
            }
            // そのテクスチャで直していたゾーンへ戻る。覚えは id で探すので、前のテクスチャのゾーン番号は引き継がない
            // (初めて開くテクスチャや、覚えたゾーンが無ければ先頭)。
            _maskView.RestoreTargetOf(SourceTexture);
            RememberLastEditedTexture();
            ReleaseSourceIfNone();
            Repaint();
            return true;
        }

        // テストが確認の画面を出さずに答える(0 = 再試行、1 = やめる、2 = 保存せずに切り替える。画面の戻り値と同じ)。
        // batchmode では画面が出ずに 0 が返るので、答えが無ければ確かめない(再試行が終わらなくなる)。
        internal static System.Func<int> SaveFailedSwitchChoiceForTests;

        /// <summary>
        /// 保存に失敗したまま切り替えようとしたときの確認。「再試行」で保存できれば切り替える。まだ失敗なら、もう一度聞く。
        /// 切り替えてよければ true(保存できた・保存せずに切り替えると選んだ)、やめるなら false。
        /// </summary>
        private bool ConfirmSwitchAfterSaveFailure() {
            while (true) {
                string name = SourceTexture != null ? SourceTexture.name : "";
                int choice = SaveFailedSwitchChoiceForTests?.Invoke() ?? EditorUtility.DisplayDialogComplex(
                    Localization.EditSaveFailed, string.Format(Localization.SwitchAfterSaveFailedFormat, name),
                    Localization.Retry, Localization.Cancel, Localization.SwitchWithoutSaving);
                if (choice == 1) {
                    return false;
                }
                if (choice == 2) {
                    return true;
                }
                if (SavePersistedSessionForCurrentTexture()) {
                    return true;
                }
            }
        }

        /// <summary>
        /// 開いたテクスチャのレシピを決めて、そこから編集内容(マスク込み)を読む。読めたら true。
        /// 既に結び付いているレシピ(レシピから開いた・ドメインリロード)を優先し、無ければ
        /// そのテクスチャのレシピがちょうど 1 つのときだけ結び付ける。
        /// </summary>
        private bool TryLoadSessionFromRecipe() {
            BindRecipe(SessionPersistence.RecipeFor(SourceTexture, BoundRecipe, out int foundCount));
            // いま探した数をそのまま使う(同じ探索を続けてもう一度しない)。
            SetUnboundRecipeCount(foundCount);
            if (Doc.boundRecipe == null) {
                return false;
            }

            // 壊れたレシピは読まない(保存も BoundRecipe 経由で上書きしない)。
            var state = SessionPersistence.LoadFromRecipe(Doc.boundRecipe);
            if (state == null) {
                return false;
            }
            Session = state;
            EnsureAllZoneIds();
            _maskView?.RestoreFromRecipeState();
            Editing.CommitMaskEdit();
            // 開いただけでは(古い形の)レシピを書き直さないよう、読んだ内容を保存するときの形を覚える。
            SessionPersistence.MarkRecipeOpened(Doc.boundRecipe, Editing.ToSaveState());
            Editing.NotifyChanged(EditChange.Replaced);
            // 前のバージョンの仕上がりで確かめたレシピなら知らせる(確かめたバージョンの記録は変えない。
            // 中身を変えて保存するか登録すると今のバージョンになる)。
            if (RecipeOutputVersion.IsOutdated(Doc.boundRecipe)) {
                ShowNotification(new GUIContent(string.Format(Localization.RecipeOutdatedNoticeFormat,
                    RecipeOutputVersion.ReleasesOf(Doc.boundRecipe.outputVersion))));
            }
            return true;
        }

        // 結び付いていないテクスチャのレシピの数(2 つ以上ならウィンドウに案内を出す。探すのはプロジェクトの走査なので毎回は数えない)。
        [System.NonSerialized] private int _unboundRecipeCount;
        internal int UnboundRecipeCount => _unboundRecipeCount;

        // 数えたときの(テクスチャ, 結び付いていたか)。数はこの組とプロジェクトのレシピの顔ぶれで決まる。
        [System.NonSerialized] private Texture2D _unboundCountFor;
        [System.NonSerialized] private bool _unboundCountWasBound;
        [System.NonSerialized] private bool _unboundCountValid;

        /// <summary>
        /// 結び付いていないテクスチャのレシピを数え直す。<paramref name="force"/> が false なら、前に数えたときと
        /// (テクスチャ, 結び付いているか)が同じときは探さない(Undo・ウィンドウの有効化。レシピの顔ぶれが変わったとき = 取り込み・削除は
        /// force で数え直す)。以前は、結び付いていないテクスチャで Ctrl+Z を押すたびに、プロジェクトの全レシピを探していた。
        /// </summary>
        private void RefreshUnboundRecipeCount(bool force = true) {
            bool bound = BoundRecipe != null;
            if (!force && _unboundCountValid && _unboundCountFor == SourceTexture && _unboundCountWasBound == bound) {
                return;
            }
            SetUnboundRecipeCount(SourceTexture != null && !bound ? RecipeStore.FindForTexture(SourceTexture).Count : 0);
        }

        // 探した結果の数を覚える(found が負 = 探していないので 0。結び付いていれば数は使わない)。
        private void SetUnboundRecipeCount(int found) {
            _unboundCountFor = SourceTexture;
            _unboundCountWasBound = BoundRecipe != null;
            _unboundCountValid = true;
            _unboundRecipeCount = SourceTexture != null && BoundRecipe == null ? System.Math.Max(0, found) : 0;
            // 1 つだけなのに結び付いていない(結び付いていたレシピが消えた・最後に結び付いたのが別のレシピ)なら、帯で結び付けられる
            // ようにそのレシピを覚える。ひとりでには結び付けない(SessionPersistence.RecipeFor)。
            _unboundSingleRecipe = _unboundRecipeCount == 1 ? RecipeStore.FindForTexture(SourceTexture)[0] : null;
        }

        // 結び付いていないテクスチャのレシピがちょうど 1 つのとき、そのレシピ(帯の「このレシピに結び付ける」の行き先)。
        [System.NonSerialized] private IrocaRecipe _unboundSingleRecipe;
        internal IrocaRecipe UnboundSingleRecipe => _unboundSingleRecipe;

        // 帯の「このレシピに結び付ける」で選んだレシピ(次の Layout で結び付ける。テクスチャ欄の切り替えと同じ理由)。
        [System.NonSerialized] private IrocaRecipe _pendingRecipeBind;

        /// <summary>
        /// 帯の「このレシピに結び付ける」: 今のテクスチャのまま、そのレシピに結び付けて中身を読む(インスペクタの「いろかで開く」と同じ。
        /// 今の編集は先に保存し、読み込みは Ctrl+Z で戻せる)。internal はテストがボタンを押さずに呼ぶため。
        /// </summary>
        internal void BindToRecipe(IrocaRecipe recipe) {
            if (recipe == null || SourceTexture == null || recipe.sourceTexture != SourceTexture) {
                return;
            }
            SwitchSourceTexture(SourceTexture, recipe, interactive: true);
        }

        /// <summary>結び付いたレシピへ今の編集内容を書く。<paramref name="saved"/> はマスク込みのもの(<see cref="EditingSession.ToSaveState"/>)。</summary>
        private void SaveSessionToBoundRecipe(IrocaSessionState saved) {
            // 外(git など)で書き換わったレシピを、ウィンドウの古い内容で上書きしない。ウィンドウが残るならレシピから読み直す。
            if (!Editing.SaveToBoundRecipe(saved)) {
                ScheduleRecipeReload();
            }
        }

        /// <summary>
        /// ビルド(NDMF)の直前に呼ばれる。ウィンドウで編集中の内容を、結び付いたレシピへ書き出しておく
        /// (ウィンドウの保存はテクスチャ切り替え・ウィンドウを閉じるときなので、そのままだと
        /// 直前の編集がアップロードに乗らない)。
        /// </summary>
        private void FlushToBoundRecipe() {
            if (BoundRecipe == null) {
                return;
            }
            FinishClothArea();
            SaveSessionToBoundRecipe(Editing.ToSaveState());
        }

        /// <summary>
        /// シーンのアバターへのプレビュー(NDMF)に、いま編集しているものを知らせる(毎フレーム呼ぶ。変化が
        /// 無ければ何もしない)。有効なゾーンが無ければ何も映さない(色が変わらないのに、アバターを
        /// プレビュー表示へ切り替えない)。画素は PreviewView がプレビューを作るたびに渡す。
        /// </summary>
        private void PublishLivePreviewTarget() {
            bool anyEnabled = SourceTexture != null && HasEnabledZone;
            if (anyEnabled) {
                // 登録前に保留している影の色の設定も渡す(このテクスチャの「Iroca Recolor」が無い間のライブにだけ反映される)。
                LivePreview.SetTarget(SourceTexture, BoundRecipe, PendingShadowMatchForPreview());
            } else {
                LivePreview.SetTarget(null, null);
            }
            // 影の色を合わせるときのゾーンの色(どのゾーンがどこを塗るかは、プレビューの確定段が知らせる)。
            LivePreview.SetShadowZoneColors(Session?.zones);
        }

        // ───────────── 外(自動化 API・MCP)からの変更 ─────────────

        /// <summary>
        /// <paramref name="texture"/> を表示しているウィンドウの、いまの編集内容の複製(マスク込み)。表示しているウィンドウが無ければ null。
        /// ウィンドウは編集をすぐにはレシピへ書かないので、自動化 API はこれを土台にして、利用者がウィンドウで見ているものに色替えを足す。
        /// </summary>
        internal static IrocaSessionState EditingStateOf(Texture2D texture) {
            var win = WindowShowing(texture);
            if (win == null) {
                return null;
            }
            // 布の場所は、今のゾーンに効かなくても渡す(自動化がこれから足すゾーンに効く。自動化が自分で探すと、ウィンドウで指定したメッシュと違うことがある)。
            win.FinishClothArea(always: true);
            return JsonUtility.FromJson<IrocaSessionState>(JsonUtility.ToJson(win.Editing.ToSaveState(keepClothArea: true)));
        }

        /// <summary>
        /// <paramref name="texture"/> を表示しているウィンドウがあれば true と、そのウィンドウが結び付いているレシピ(無ければ null)。
        /// 自動化 API が、ウィンドウの編集内容を書き込み先のレシピの土台にしてよいか(同じレシピか)を確かめるのに使う。
        /// </summary>
        internal static bool IsShowing(Texture2D texture, out IrocaRecipe boundRecipe) {
            var win = WindowShowing(texture);
            boundRecipe = win != null ? win.BoundRecipe : null;
            return win != null;
        }

        /// <summary>
        /// 自動化 API がレシピを書き換えた後に呼ぶ。そのテクスチャを表示しているウィンドウを、今の編集内容を保存せずに
        /// レシピから読み直す(保存すると、外の変更をウィンドウの古い内容で上書きしてしまう)。読み直しはウィンドウの Undo に
        /// 積むので、Ctrl+Z で外の変更の前に戻せる(戻した内容はウィンドウの次の保存でレシピにも書かれる)。
        /// </summary>
        internal static void ReloadFromRecipe(IrocaRecipe recipe, string undoName) {
            if (recipe == null || recipe.sourceTexture == null) {
                return;
            }
            var win = WindowShowing(recipe.sourceTexture);
            if (win == null) {
                return;
            }
            bool newlyBound = win.BoundRecipe != recipe;
            win.Editing.RecordMaskEdit(undoName);
            win.BindRecipe(recipe);
            // 新しく結び付いたときだけ(登録と同じ。「いろかで開く」で結び付けたレシピなら、開く前まで戻したら外す)。
            if (newlyBound) {
                win._recipeKeptOverUndo = recipe;
            }
            win.LoadPersistedSessionForCurrentTexture();
            win._maskView?.ResetActiveTarget();
            win.Repaint();
        }

        private static IrocaWindow WindowShowing(Texture2D texture) {
            if (texture == null) {
                return null;
            }
            foreach (var e in EditingSessionRegistry.Snapshot()) {
                if (e is IrocaWindow w && w.SourceTexture == texture) {
                    return w;
                }
            }
            return null;
        }

        // ───────────── 外(git など)でのレシピの書き換え ─────────────
        // ウィンドウが最後にレシピと同期した中身と違えば外からの変更とみなし、書き戻さずにレシピから読み直す
        // (仕組みと理由は SessionPersistence の「外でのレシピの書き換え」)。

        [System.NonSerialized] private bool _recipeReloadScheduled;
        // 読めないと分かったレシピの中身(同じ中身で読み直しを繰り返さない・警告を何度も出さない)。
        [System.NonSerialized] private string _unreadableRecipeJson;

        /// <summary>
        /// ウィンドウの有効化(開いた・ドメインリロード)で呼ぶ。ドメインリロードでは、レシピを読み直さずメモリ上の内容を
        /// 使うので、その前に取り込まれた変更(git の pull にスクリプトが含まれていた場合など)はここで反映する。
        /// </summary>
        private void CheckRecipeAfterEnable() => ScheduleRecipeReload();

        /// <summary>
        /// レシピ(.asset)が取り込まれた(git の pull・checkout の後など)ときに呼ばれる(<see cref="RecipeImportWatcher"/>)。
        /// 結び付いたレシピが外で書き換わっていれば読み直す。次の保存を待たないのは、古い内容のまま編集を続けさせないため。
        /// </summary>
        internal void OnRecipeAssetsImported() {
            if (SessionPersistence.RecipeChangedOutside(BoundRecipe)) {
                ScheduleRecipeReload();
            }
            RefreshUnboundRecipeCount();
        }

        /// <summary>
        /// .asset が削除されたときに呼ばれる(<see cref="RecipeImportWatcher"/>。消えたものの型は引けないので、レシピとは限らない)。
        /// 結び付いていないレシピの数を数え直す。以前は取り込みしか見ておらず、レシピを Project で消しても
        /// 「結び付いていないレシピが n 個」の案内が古い数のままだった。
        /// </summary>
        internal void OnAssetFilesDeleted() {
            // 結び付いていたレシピが消えた(参照は残るが == null)。以後の編集はレシピ(アバターの色)に入らないので知らせる。
            // 同じテクスチャのレシピが残っていても、ひとりでには結び付けない(別のアバター用かもしれない。帯で選ばせる)。
            var lost = Doc.boundRecipe;
            if (!ReferenceEquals(lost, null) && lost == null && SourceTexture != null) {
                Doc.boundRecipe = null;
                _editedRecipe = null;
                ShowNotification(new GUIContent(Localization.BoundRecipeDeletedNotice));
            }
            // 数が要るのは、テクスチャを開いていて結び付いていないときだけ(それ以外は探さない)。
            if (SourceTexture != null && BoundRecipe == null) {
                RefreshUnboundRecipeCount();
                Repaint();
            }
        }

        /// <summary>
        /// 開いているテクスチャが取り込み直されたら原本を読み直す。寸法が同じだと読み直しのきっかけが無く、プレビューは
        /// 古い画素のままで、ファイルから読む書き出しと食い違っていた。
        /// </summary>
        internal void OnSourceAssetImported(string[] importedAssets) {
            string path = CurrentTexturePath(SourceTexture);
            if (path != null && System.Array.IndexOf(importedAssets, path) >= 0) {
                InvalidateSourceAndRepaint();
            }
        }

        /// <summary>
        /// Undo/Redo の後に呼ぶ。結び付いたレシピの中身が、ウィンドウが前に同期したことのある中身へ戻っていれば
        /// (Undo でレシピも戻ったとき)、外からの変更ではないので同期した中身として覚え直す。
        /// internal は RecipeSyncTests が直接呼ぶため。
        /// </summary>
        internal void AdoptRecipeAfterUndo() {
            var recipe = BoundRecipe;
            if (recipe != null && SessionPersistence.RecipeChangedOutside(recipe)
                && SessionPersistence.WasRecipeSyncedBefore(recipe)) {
                SessionPersistence.MarkRecipeSynced(recipe);
            }
        }

        /// <summary>
        /// 外で書き換わったレシピを、次のエディタの更新で読み直す。保存の途中(閉じる・ビルドの直前など)からも
        /// 呼ばれるので、その場では読み直さない。
        /// </summary>
        private void ScheduleRecipeReload() {
            if (_recipeReloadScheduled) {
                return;
            }
            _recipeReloadScheduled = true;
            EditorApplication.delayCall += ReloadChangedRecipe;
        }

        // internal は RecipeSyncTests が次のエディタの更新を待たずに呼ぶため。
        internal void ReloadChangedRecipe() {
            _recipeReloadScheduled = false;
            if (this == null) {
                return;   // ウィンドウが閉じられた
            }
            var recipe = BoundRecipe;
            if (recipe == null) {
                return;
            }
            // 書き出し・自動調整の途中やマスクを塗っている途中は、終わってから見る。待つ間はエディタの更新のたびにここへ戻るので、
            // 外で変わったかの確認(レシピの JSON 全文のハッシュ。数 MB)より先に見る。以前は確認が先で、待つ間ずっと
            // 更新のたびにハッシュを取っていた。
            if (IsJobBlockingUI || (_maskView != null && _maskView.isPainting)) {
                ScheduleRecipeReload();
                return;
            }
            if (!SessionPersistence.RecipeChangedOutside(recipe)) {
                return;
            }
            // 読めない(新しい版のいろかで作られた・壊れた)なら読み直さない。保存もしない(覚えた中身と違うので)。
            // 「保存先のレシピ」に読めない旨が出る。
            if (ReferenceEquals(_unreadableRecipeJson, recipe.sessionJson)) {
                return;
            }
            if (RecipeStore.Load(recipe) == null) {
                _unreadableRecipeJson = recipe.sessionJson;
                return;
            }
            // 外の変更を読み込むのは後から(delayCall)なので、利用者が直前にした操作と同じ「元に戻す」にまとめない
            // (まとめると、Ctrl+Z 1 回で読み直しと一緒に直前の操作まで戻る)。
            SeparateUndo.Record(Localization.UndoReloadRecipe, () => {
                Editing.RecordMaskEdit(Localization.UndoReloadRecipe);
                LoadPersistedSessionForCurrentTexture();
                _maskView?.ResetActiveTarget();
            });
            string message = string.Format(Localization.RecipeReloadedFormat, recipe.name);
            IrocaLog.Info(message, recipe);
            ShowNotification(new GUIContent(message));
            Repaint();
        }

        // ───────────── 登録 ─────────────

        // テストが NDMF の無いプロジェクトを装う(null = 実際の状態)。
        internal static NdmfSupportState? NdmfStateForTests;

        /// <summary>「アバターに非破壊で登録」。登録先を決め、レシピを作るか更新し、コンポーネントを付ける。</summary>
        internal void RegisterToAvatar() {
            if (SourceTexture == null) {
                return;
            }
            // NDMF が無いと登録しても色は変わらず、アップロードも止まる。何もせずに理由と直し方を出す。
            var ndmf = NdmfStateForTests ?? NdmfSupport.State;
            if (ndmf != NdmfSupportState.Supported) {
                EditorUtility.DisplayDialog(Localization.RegisterNonDestructive,
                    Localization.NdmfUnavailable(ndmf), Localization.OK);
                return;
            }
            // 登録できるかの確かめ・登録先・使うレシピは RegistrationService.Prepare が決める(自動化と同じ順・同じ判断)。
            // ここは、断る理由と確認を画面に出すだけ。
            // 使うレシピ: 結び付いているもの → 登録先に既にあるこのテクスチャのレシピ(登録し直し = 更新)
            // → このテクスチャのレシピがプロジェクトにちょうど 1 つならそれ → 新しく作る。ほかのアバターが使うレシピも
            // 流用する(確認画面で知らせる。確認できない自動化は流用しない)。
            var selected = RecipeRegistration.SelectionToRegister(SourceTexture, Selection.activeGameObject);
            var prep = RegistrationService.Prepare(SourceTexture, selected, BoundRecipe,
                hasEnabledZones: RecolorInput.CountEnabled(Session?.zones) > 0,
                playing: EditorApplication.isPlayingOrWillChangePlaymode, shareWithOtherAvatars: true);
            var target = prep.target;
            var recipe = prep.recipe;
            string recipeLabel = recipe != null
                ? AssetDatabase.GetAssetPath(recipe)
                : string.Format(Localization.RegisterRecipeNew, RecipeStore.PathForNew(SourceTexture));
            if (prep.refusal != RegistrationService.Refusal.None) {
                EditorUtility.DisplayDialog(Localization.RegisterNonDestructive,
                    RegisterRefusalMessage(prep.refusal, selected, recipeLabel), Localization.OK);
                // 保存先のレシピが外(git など)で書き換わっていたら、ウィンドウの古い内容で上書きせず、読み直してから確かめてもらう。
                if (prep.refusal == RegistrationService.Refusal.RecipeChangedOutside) {
                    ScheduleRecipeReload();
                }
                return;
            }

            // ほかのアバターが使っているレシピを流用するときは、同じ色で共有するか、このアバター用に新しく作るかを選ばせる
            // (共有すると、後の編集が両方の色を変える)。新しく作るなら、下の確認と登録は新しく作るときと同じ経路を通る。
            int pick = AskRecipeForAnotherAvatar(target, recipe);
            if (pick == 1) {
                return;
            }
            if (pick == 2) {
                recipe = null;
                recipeLabel = string.Format(Localization.RegisterRecipeNew, RecipeStore.PathForNew(SourceTexture));
            }

            var plan = RegistrationService.Describe(target, SourceTexture, recipe);
            string message = RegisterMessage(plan, recipeLabel, RegistrationOverwritesRecipe(recipe),
                boundToWindow: recipe != null && recipe == BoundRecipe);
            // 0 = 登録、1 = キャンセル(閉じたときも)、2 = 共有のマテリアルは戻さずに登録。
            int choice = plan.shared.Count > 0
                ? EditorUtility.DisplayDialogComplex(Localization.RegisterNonDestructive, message,
                    Localization.RegisterOk, Localization.Cancel, Localization.RegisterKeepShared)
                : EditorUtility.DisplayDialog(Localization.RegisterNonDestructive, message,
                    Localization.RegisterOk, Localization.Cancel) ? 0 : 1;
            if (choice == 1) {
                return;
            }

            var component = CommitRegistration(plan, recipe, choice);
            EditorGUIUtility.PingObject(component);
            ShowNotification(new GUIContent(string.Format(Localization.RegisterDoneFormat, target.name)));
        }

        // テストが確認の画面を出さずに答える(0 = 同じ色で登録、1 = キャンセル、2 = このアバター用に新しいレシピを作る。
        // 画面の戻り値と同じ)。batchmode では画面が出ずに 0 が返る。
        internal static System.Func<int> AnotherAvatarRecipeChoiceForTests;

        /// <summary>
        /// 使うレシピ <paramref name="recipe"/> を、<paramref name="target"/> とは別のアバターが既に使っているとき(2 体目の登録)、
        /// 同じ色で登録するか(共有)、このアバター用に新しいレシピを作るかを聞く。答えは 0 = 共有、1 = キャンセル、2 = 新しく作る。
        /// 聞くまでもないとき(新しく作る・登録先に既にある・ほかのアバターが使っていない)は聞かずに 0。
        /// </summary>
        internal static int AskRecipeForAnotherAvatar(GameObject target, IrocaRecipe recipe) {
            if (recipe == null || RecipeRegistration.ExistingFor(target, recipe.sourceTexture) == recipe) {
                return 0;
            }
            var users = RegistrationService.OtherAvatarsUsing(recipe, target);
            if (users.Count == 0) {
                return 0;
            }
            return AnotherAvatarRecipeChoiceForTests?.Invoke() ?? EditorUtility.DisplayDialogComplex(
                Localization.RegisterNonDestructive,
                string.Format(Localization.RegisterAnotherAvatarFormat, AssetDatabase.GetAssetPath(recipe), NameList(users),
                    Localization.RegisterSameRecipe, Localization.RegisterNewRecipeForAvatar),
                Localization.RegisterSameRecipe, Localization.Cancel, Localization.RegisterNewRecipeForAvatar);
        }

        /// <summary>
        /// 登録を断るときの文(理由は <see cref="RegistrationService.Prepare"/> が決める)。<paramref name="selected"/> は利用者が
        /// 指していた登録先、<paramref name="recipeLabel"/> は使うはずだったレシピの呼び名。internal はテストが画面を出さずに文を見るため。
        /// </summary>
        internal static string RegisterRefusalMessage(RegistrationService.Refusal refusal, GameObject selected, string recipeLabel) {
            switch (refusal) {
                case RegistrationService.Refusal.Playing:
                    return Localization.RegisterInPlayMode;
                case RegistrationService.Refusal.NoZones:
                    return Localization.RegisterNoZones;
                case RegistrationService.Refusal.NotInScene:
                    return Localization.RegisterNotInScene;
                case RegistrationService.Refusal.OutsideAvatar:
                    return string.Format(Localization.RegisterOutsideAvatarFormat, selected != null ? selected.name : "");
                case RegistrationService.Refusal.Undecided:
                    return Localization.RegisterNoTarget;
                case RegistrationService.Refusal.RecipeUnreadable:
                    // 読めないレシピ(新しい版のいろかで作られた・壊れた)は上書きしない(戻せないため)。
                    return string.Format(Localization.RegisterRecipeUnreadableFormat, recipeLabel);
                case RegistrationService.Refusal.RecipeChangedOutside:
                    return string.Format(Localization.RegisterRecipeChangedOutsideFormat, recipeLabel);
                default:
                    return "";
            }
        }

        /// <summary>
        /// 登録で、結び付いていないレシピ(登録先にある・プロジェクトにひとつだけある同じテクスチャのもの)の中身を、ウィンドウの内容で
        /// 置き換えるか(流用するレシピの中身がウィンドウと違う)。そのレシピはウィンドウと同期したことが無いので、外での書き換えの確認には使えない。
        /// </summary>
        internal bool RegistrationOverwritesRecipe(IrocaRecipe recipe) =>
            recipe != null && recipe != BoundRecipe && JsonUtility.ToJson(Editing.ToSaveState()) != recipe.sessionJson;

        /// <summary>
        /// 登録の確認画面の文。登録で何が起きるか(<see cref="RegistrationService.Describe"/>)を出す。
        /// コンポーネントは登録先に 1 つ(既にあればそこへ足す)。置き換え・まとめが起きるなら先に知らせる。
        /// 以前「適用して保存」で書き出した画像を差しているマテリアルは、元のテクスチャへ戻す
        /// (戻さないと非破壊の色替えが働かない)。書き換えられない場所のものは知らせるだけ。
        /// 戻すのは .mat そのものなので、登録先の外で同じマテリアルを使っている所も元の色に戻る。開いているシーンで
        /// 数えて知らせ、それらは戻さずに登録することもできるようにする。
        /// <paramref name="overwritesRecipe"/> は流用するレシピの中身をウィンドウの内容で置き換えるとき(<see cref="RegistrationOverwritesRecipe"/>)。
        /// <paramref name="boundToWindow"/> は使うレシピがウィンドウに結び付いているとき(ウィンドウの編集がそのまま入る)。
        /// internal は WindowUndoTests が確認画面を出さずに文を見るため。
        /// </summary>
        internal static string RegisterMessage(RegistrationService.Plan plan, string recipeLabel, bool overwritesRecipe,
            bool boundToWindow = false) {
            string texture = plan.source.name;
            // 冒頭の「マテリアルは変わりません」は、戻すマテリアルがあるときは正しくない。
            var message = string.Format(plan.switchable > 0 ? Localization.RegisterConfirmSwitchFormat : Localization.RegisterConfirmFormat,
                plan.target.name, texture, recipeLabel);
            // 登録先の下に使う所が無ければ、登録しても色は変わらない。いちばん大事なので先頭に出す。
            if (plan.usersInScope == 0) {
                message = RegisterNoUsersMessage(plan) + "\n\n" + message;
            }
            if (overwritesRecipe) {
                message += "\n\n" + string.Format(Localization.RegisterRecipeOverwriteFormat, recipeLabel);
            }
            if (plan.switchable > 0) {
                message += "\n\n" + string.Format(Localization.RegisterSwitchExportsFormat, plan.switchable, texture);
            }
            if (plan.shared.Count > 0) {
                message += "\n\n" + string.Format(Localization.RegisterSharedExportsFormat, plan.shared.Count, plan.sharedPlaces,
                    Localization.RegisterKeepShared);
            }
            if (plan.exportUsers.Count > plan.switchable) {
                message += "\n\n" + string.Format(Localization.RegisterLockedExportsFormat, plan.exportUsers.Count - plan.switchable);
            }
            if (plan.components >= 2) {
                message += "\n\n" + string.Format(Localization.RegisterMergeFormat, plan.components);
            } else if (plan.components == 1) {
                // もう付いているレシピは足されないので、「足します」とは言わない。
                var attached = plan.target.GetComponent<IrocaRecolor>();
                if (plan.recipe != null && attached.recipes != null && attached.recipes.Contains(plan.recipe)) {
                    message += "\n\n" + Localization.RegisterAlreadyAttached;
                    if (boundToWindow && !overwritesRecipe) {
                        message += "\n" + Localization.RegisterEditsAlreadyApply;
                    }
                } else {
                    message += "\n\n" + Localization.RegisterAddToExisting;
                }
            }
            if (plan.replaced != null) {
                message += "\n\n" + string.Format(Localization.RegisterReplaceFormat, texture, AssetDatabase.GetAssetPath(plan.replaced));
            }
            // 消えたレシピ(Missing)の欄は、登録すると外す(残すとビルドが止まり続ける)。Git などで戻すならキャンセル。
            if (plan.lostSlots > 0) {
                message += "\n\n" + string.Format(Localization.RegisterLostSlotsFormat, plan.lostSlots);
            }
            // 流用するレシピ(別のアバターに登録済みの同じテクスチャのレシピなど)をほかでも使っていれば、
            // 登録した後の編集がそちらの色にも反映されることを知らせる。
            if (plan.otherUsers.Count > 0) {
                message += "\n\n" + string.Format(Localization.RegisterRecipeSharedFormat, NameList(plan.otherUsers));
            }
            return message;
        }

        // 登録先の下にこのテクスチャを使う Renderer が無いときの知らせ(自動で決まる登録先があればその名前と、名前を変えて
        // 書き出した画像を差しているときの直し方)。
        private static string RegisterNoUsersMessage(RegistrationService.Plan plan) {
            var message = string.Format(Localization.RegisterNoUsersFormat, plan.target.name, plan.source.name);
            if (plan.suggested != null && plan.suggested != plan.target) {
                message += string.Format(Localization.RegisterNoUsersSuggestFormat, plan.suggested.name);
            }
            return message + string.Format(Localization.RegisterNoUsersRenamedFormat, plan.source.name);
        }

        /// <summary>
        /// 確認の後の登録の本体: ウィンドウの内容(マスク込み)をレシピへ書き(<paramref name="recipe"/> が null なら新しく作る)、結び付け、
        /// マテリアルを戻してコンポーネントへ足す。<paramref name="choice"/> は確認画面の答え(0 = 登録、2 = 共有のマテリアルは
        /// 戻さずに登録)。付けた(足した)コンポーネントを返す。internal は WindowUndoTests が確認画面を出さずに呼ぶため。
        /// </summary>
        internal IrocaRecolor CommitRegistration(RegistrationService.Plan plan, IrocaRecipe recipe, int choice) {
            // マスク込みで保存する。
            FinishClothArea();
            var saved = Editing.ToSaveState();
            // 結び付いていないウィンドウから、ほかのレシピ(登録先にある・プロジェクトにひとつだけある同じテクスチャのもの)を流用するか
            // (登録し直し = 更新)。中身をウィンドウの内容で置き換えるので、下の Undo のまとまりの中で書く。
            bool reuse = recipe != null && recipe != BoundRecipe;
            if (recipe == null) {
                // 作ったアセットのファイルは Undo で消せない。新しく結び付いたので、それより前の記録まで戻しても外さないレシピとして覚える。
                recipe = RecipeStore.Create(SourceTexture, saved);
                BindRecipe(recipe);
                _recipeKeptOverUndo = recipe;
            } else if (!reuse) {
                // 結び付いているレシピはウィンドウと同期しているので、自動保存と同じく Undo に積まない(外さないレシピとしても覚えない。「いろかで開く」で
                // 結び付いたなら、開く前まで戻したら一緒に外す。外さないと、開く前の内容でレシピを上書きする)。
                RecipeStore.Save(recipe, saved);
            }

            // マテリアルを戻すのとコンポーネントの登録を 1 回の Undo にまとめる。
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Localization.UndoRegister);
            if (reuse) {
                // 流用するレシピの書く前の中身と、ウィンドウの結び付き(文書)を同じまとまりに記録する(RecipeStore.Save は Undo に積まない)。
                // Ctrl+Z 1 回でコンポーネント・レシピの中身・結び付きがそろって戻る。結び付きだけ残すと、戻ったレシピを外での書き換えと
                // 取り違えて読み直し、ウィンドウの内容が消える。外さないレシピとしては覚えない(戻したら結び付きも外す)。
                Undo.RegisterCompleteObjectUndo(recipe, Localization.UndoRegister);
                Undo.RegisterCompleteObjectUndo(UndoTarget, Localization.UndoRegister);
                RecipeStore.Save(recipe, saved);
                BindRecipe(recipe);
            }
            SessionPersistence.MarkRecipeSynced(recipe);
            // 消えたレシピの欄は確認画面で知らせてあるので外す(RegisterMessage)。
            RegistrationService.SwitchAndAttach(plan, recipe, keepShared: choice == 2, out var component, replaceLost: true);
            // 登録前に保留していた影の色の設定を、同じまとまりでコンポーネントへ書く(保留は空にする)。
            CommitPendingShadowMatch(component);
            // ウィンドウのプレビュー(今のバージョンの仕上がり)を見て登録したので、今のバージョンで確かめたことにする(中身が同じでも)。
            RecipeStore.MarkOutputChecked(recipe);
            Undo.CollapseUndoOperations(undoGroup);
            return component;
        }

        // 確認画面に出すオブジェクト名の並び(多ければ 3 つと残りの数)。
        private static string NameList(List<IrocaRecolor> components) {
            const int shown = 3;
            var names = new List<string>();
            for (int i = 0; i < components.Count && i < shown; i++) {
                names.Add(string.Format(Localization.NameQuoteFormat, components[i].gameObject.name));
            }
            string list = string.Join(Localization.NameListSeparator, names);
            return components.Count > shown ? string.Format(Localization.NameListMoreFormat, list, components.Count - shown) : list;
        }
    }
}
