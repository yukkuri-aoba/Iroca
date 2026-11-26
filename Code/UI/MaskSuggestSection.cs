// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 「AI マスク提案」の UI。置き場は役割で 2 つに分かれる:
    ///
    ///   <see cref="DrawSetup"/>        … メインウィンドウのマスク欄。**一度きりの有効化**
    ///                                    (Sentis 導入・モデル取得・要再起動の案内)だけを持つ。
    ///                                    ここに無いと、Sentis を手動導入した環境でしか AI 機能に
    ///                                    到達できず、機能の存在にも気づけない。
    ///   <see cref="DrawToolControls"/> … マスク編集ウィンドウ。AI 提案(プレビューの右クリック
    ///                                    メニューから使う)の**設定と状態**(粒度・進捗・警告)。
    ///
    /// 分け方の基準は「編集中に触るものか」。編集中に触るものはすべてマスク編集ウィンドウへ寄せる
    /// (対象ゾーン・マスクの種類・ツール・粒度が別ウィンドウに散っていると取り違えが起きる。
    ///  2026-08-22 のユーザー指摘)。
    /// </summary>
    internal static class MaskSuggestSection {
        /// <summary>
        /// AI 提案が今すぐ使えるか(エラー中は true = 選べば再試行する。モデルを置いてあってまだ読み込んでいない
        /// ときも true = 選んだときに読み込む)。false なら右クリックメニューの
        /// 項目を無効表示にし、有効化はメインウィンドウ上部のバナー(<see cref="DrawSetupBanner"/>)へ誘導する。
        /// </summary>
        public static bool ToolReady {
            get {
                var svc = MaskSuggestBridge.Service;
                return svc != null && svc.Phase != MaskSuggestPhase.NoModel;
            }
        }

        // バナーを「このセッションでは閉じた」フラグ。SessionState なので Unity 再起動で戻る。
        const string BannerDismissedKey = IrocaPrefs.AiSetupBannerDismissed;

        // バナーを「今後表示しない」にしたか(EditorPrefs。AI を使わないと決めた人に毎回出さない)。消えても導入へは、
        // プレビューの右クリックの「AI を導入する…」と「自動調整」ボタンのダイアログから行ける。
        static bool? s_bannerHidden;

        internal static bool BannerHidden {
            get => s_bannerHidden ??= EditorPrefs.GetBool(IrocaPrefs.AiSetupBannerHidden, false);
            set {
                s_bannerHidden = value;
                EditorPrefs.SetBool(IrocaPrefs.AiSetupBannerHidden, value);
            }
        }

        /// <summary>
        /// メインウィンドウ上部（元テクスチャ欄の下）に描く AI の準備バナー。
        /// 準備が済んでいる間は何も描かない（常設の説明は編集ウィンドウ側のツールチップが持つ）。
        ///
        /// 2026-09-11 まで、これはウィンドウを開いた瞬間の **モーダルダイアログ** だった
        /// （MaskSuggestSetupPrompt を delayCall で起動）。Editor 全体をブロックするうえ、
        /// 「あとで」を選ぶと案内ごと消えて、自動調整だけが黙って使えない状態が残った。
        /// マスク欄の中にも導線はあったが、欄を畳んでいると見えず、機能の存在にも気づけない。
        /// 常に見える非モーダルの帯へ移し、導入・ダウンロード・再起動をここへ集約している。
        /// 帯は 2 つに分かれる: いつも出す知らせ(<see cref="DrawSetupAlerts"/>)と、閉じられる導入の案内
        /// (<see cref="DrawSetupBanner"/>。窓の上のほかの閉じられるお知らせと一緒に、縦が足りなければ 1 行にまとめられる)。
        ///
        /// AI が動かない状態の知らせ(導入直後の再起動の勧め・Burst の失敗)。閉じられるお知らせ(<see cref="DrawSetupBanner"/>)と
        /// 違い、まとめずにいつも出す。手で置いたモデルを拾うのもここ(<see cref="SetupBannerShown"/> より前に呼ぶ)。
        /// </summary>
        public static void DrawSetupAlerts() {
            // 導入直後の「Unity 再起動」案内は、サービスが載ったか(Burst 失敗で載らない場合も含む)に
            // かかわらず出したいので、サービス分岐より前に描く。
            DrawPostInstallRestartNoticeIfNeeded();

            var svc = MaskSuggestBridge.Service;
            // Burst が失敗した世代では推論が空を返すだけで、エラーも出ずに「動かない」ように
            // 見える。クリックを試す前に気づけるよう、右クリックメニューを使う前から知らせる。
            // ★これと再起動案内は「閉じる」で隠さない★ — AI が動かない状態そのものであり、
            // 隠すと原因不明の不調として残るため。
            if (svc != null) {
                DrawBurstFailureNoticeIfNeeded(svc);
            }

            // 手で置いたモデルを拾う。バナーを描くかを決める前に、Layout のときだけ呼ぶ
            // （状態をその場で書き換えるので、描いた後に呼ぶと同じフレームの
            // Repaint だけバナーが消え、Layout と Repaint で並ぶ要素が食い違っていた）。
            // 見るのはファイルがあるかだけで、読み込みは使うときまでしない。以前はここで読み込んでいたので、
            // ウィンドウが見えているだけで、コンパイルや Play の開始のたびに進捗バーが出て一瞬止まっていた。
            if (svc != null && svc.Phase == MaskSuggestPhase.NoModel && !MaskSuggestModelDownload.InProgress
                && Event.current.type == EventType.Layout) {
                svc.RefreshModelFiles();
            }
        }

        /// <summary>AI の導入の案内(<see cref="DrawSetupBanner"/>)を出すか。</summary>
        public static bool SetupBannerShown {
            get {
                var svc = MaskSuggestBridge.Service;
                bool needsSentis = svc == null;
                bool needsModel = svc != null && svc.Phase == MaskSuggestPhase.NoModel;
                if (!needsSentis && !needsModel) {
                    return false;
                }
                return !SessionState.GetBool(BannerDismissedKey, false) && !BannerHidden;
            }
        }

        /// <summary>
        /// <see cref="DrawSetupBanner"/> が使う高さの見積もり(窓の上のお知らせを 1 行にまとめるかの判断に使う)。
        /// 描く物を変えたら、ここも合わせる。
        /// </summary>
        public static float SetupBannerHeight(float totalWidth) {
            bool needsSentis = MaskSuggestBridge.Service == null;
            float h = 2f + NoticeBox.Height(needsSentis ? Localization.AiBannerSentis : Localization.AiBannerModel, MessageType.Info,
                NoticeBox.ColumnWidth(), 2, totalWidth);
            if (needsSentis) {
                if (MaskSuggestInstall.InProgress) {
                    return h + NoticeBox.HelpBoxHeight(Localization.AiSuggestInstalling, MessageType.Info, totalWidth);
                }
                if (MaskSuggestInstall.Error != null) {
                    h += NoticeBox.HelpBoxHeight(string.Format(Localization.AiSuggestInstallFailed, MaskSuggestInstall.Error),
                        MessageType.Warning, totalWidth);
                }
                string replaced = MaskSuggestInstall.VersionThatWouldBeReplaced();
                if (replaced != null) {
                    h += NoticeBox.HelpBoxHeight(string.Format(Localization.AiSuggestSentisVersionReplace,
                        replaced, MaskSuggestInstall.SentisPackageVersion), MessageType.Warning, totalWidth);
                }
                var conflicts = MaskSuggestInstall.OnnxImporterConflicts();
                if (conflicts.Count > 0) {
                    h += NoticeBox.HelpBoxHeight(string.Format(Localization.AiSuggestOnnxConflict,
                        string.Join(Localization.AiOnnxConflictSeparator, conflicts)), MessageType.Warning, totalWidth);
                }
                return h + NoticeBox.ButtonLineHeight();
            }
            if (MaskSuggestModelDownload.InProgress) {
                return h + NoticeBox.ButtonLineHeight();
            }
            if (MaskSuggestModelDownload.Error != null) {
                h += NoticeBox.HelpBoxHeight(string.Format(Localization.AiSuggestDownloadFailed, MaskSuggestModelDownload.Error),
                    MessageType.Warning, totalWidth);
            }
            return h + NoticeBox.ButtonLineHeight();
        }

        /// <summary>
        /// AI の導入の案内を描く。出すかどうかは呼ぶ側が <see cref="SetupBannerShown"/> で決める(Layout のときに決めて覚える)。
        /// </summary>
        public static void DrawSetupBanner() {
            bool needsSentis = MaskSuggestBridge.Service == null;
            EditorGUILayout.Space(2);
            // 「閉じる」「今後表示しない」は案内の右(上部のほかの案内とそろえる。NoticeBox)。導入・ダウンロードの操作は
            // 本文の下に全幅で置く(進み具合の棒や、版を含む長い文言のボタンがあるため)。
            int pressed = NoticeBox.Draw(needsSentis ? Localization.AiBannerSentis : Localization.AiBannerModel, MessageType.Info,
                TempContent.Of(Localization.AiBannerDismiss, Localization.AiBannerDismissTooltip),
                TempContent.Of(Localization.AiBannerHide, Localization.AiBannerHideTooltip));
            if (pressed == 0) {
                SessionState.SetBool(BannerDismissedKey, true);
            } else if (pressed == 1) {
                BannerHidden = true;
            }

            if (needsSentis) {
                DrawSentisSetup();
            } else {
                DrawModelDownload();
            }
        }

        /// <summary>
        /// マスク編集ウィンドウに常に出す AI 提案の設定・状態表示(提案そのものは右クリックメニューから)。
        /// 追加先はメニューで選ぶ時点で決まるので、ここには置かない。
        /// </summary>
        public static void DrawToolControls(IrocaWindow host, MaskPaintView maskView) {
            var svc = MaskSuggestBridge.Service;
            var ctl = maskView.SuggestControllerIfCreated;
            if (svc == null || ctl == null) {
                return;
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(
                TempContent.Of(Localization.AiSuggestGranularity, Localization.AiSuggestGranularityTooltip),
                GUILayout.Width(70));
            if (s_granularityOptions == null || s_granularityLang != Localization.CurrentLanguage) {
                s_granularityLang = Localization.CurrentLanguage;
                s_granularityOptions = new[] {
                    new GUIContent(Localization.AiSuggestGranularityAuto, Localization.AiSuggestGranularityAutoTooltip),
                    new GUIContent(Localization.AiSuggestGranularityFine, Localization.AiSuggestGranularityFineTooltip),
                    new GUIContent(Localization.AiSuggestGranularityCoarse, Localization.AiSuggestGranularityCoarseTooltip),
                };
            }
            int gran = GUILayout.Toolbar((int)ctl.Granularity, s_granularityOptions);
            if (gran != (int)ctl.Granularity) {
                ctl.Granularity = (MaskSuggestGranularity)gran;
            }
            EditorGUILayout.EndHorizontal();

            // 状態は Layout のときに決めて、同じフレームの Repaint もそれで描く。推論は裏で進むので、
            // 間で状態が変わると Layout と Repaint で並ぶ要素が食い違う。
            if (Event.current.type == EventType.Layout) {
                s_drawnPhase = svc.Phase;
            }
            switch (s_drawnPhase) {
                case MaskSuggestPhase.NoModel:
                    // 取得操作そのものはメインウィンドウ上部のバナー(DrawSetupBanner)が持つ。
                    // ここへ複製すると「同じボタンが 2 か所」になり、集約した意味が無くなる。
                    EditorGUILayout.HelpBox(Localization.AiSuggestNoModelInEditor, MessageType.Info);
                    break;

                case MaskSuggestPhase.LoadingModel:
                    EditorGUILayout.HelpBox(Localization.AiSuggestLoadingModel, MessageType.Info);
                    break;

                case MaskSuggestPhase.Encoding: {
                        var r = EditorGUILayout.GetControlRect(false, StatusRowHeight);
                        EditorGUI.ProgressBar(r, Mathf.Clamp01(svc.Progress),
                                              WithPendingClicks(Localization.AiSuggestEncoding, svc, minCount: 1));
                        break;
                    }

                case MaskSuggestPhase.Decoding: {
                        var r = EditorGUILayout.GetControlRect(false, StatusRowHeight);
                        EditorGUI.LabelField(r, WithPendingClicks(Localization.AiSuggestDecoding, svc, minCount: 2),
                                             EditorStyles.miniLabel);
                        break;
                    }

                case MaskSuggestPhase.Error:
                    EditorGUILayout.HelpBox(svc.ErrorMessage ?? Localization.AiUnknownError, MessageType.Error);
                    if (svc.ErrorIsModelFile && MaskSuggestInstall.OnnxImporterConflicts().Count > 0) {
                        // .onnx を取り込むパッケージがほかにもあると、Unity はどれも使わなくなり、モデルの変換(.onnx の取り込み)が
                        // 失敗する。モデルのファイルは正しいので、取り直しも再起動も効かない。ぶつかっているパッケージを知らせる
                        // (導入欄の警告は、Sentis を入れる前にしか出ない)。
                        EditorGUILayout.HelpBox(
                            string.Format(Localization.AiSuggestOnnxConflictBlocksModel,
                                          string.Join(Localization.AiOnnxConflictSeparator, MaskSuggestInstall.OnnxImporterConflicts())),
                            MessageType.Warning);
                        break;
                    }
                    if (svc.ErrorIsModelFile) {
                        // モデルのファイルを読めなかった(壊れている・欠けている)。再起動では直らないので、
                        // 取り直しだけを出す(取り直しで直ることは確認済み)。
                        EditorGUILayout.HelpBox(Localization.AiSuggestModelFileErrorHint, MessageType.Info);
                        DrawModelRecheck();
                        break;
                    }
                    // 推論の失敗は Burst のコールドスタート失敗が原因のことが多く、その世代では
                    // 何度クリックしても直らない。再起動導線をエラーと同じ場所に出す。
                    EditorGUILayout.HelpBox(Localization.AiSuggestErrorRestartHint, MessageType.Info);
                    DrawRestartButton();
                    DrawModelRecheck();
                    break;

                default:
                    // 待機中の操作説明は出さない。同じウィンドウの最下部に
                    // 右クリックメニューのヒント(Localization.MaskHintContextMenu)が出ており、二重になる。
                    // 行は空けておく: 推論中(Encoding/Decoding)と同じ高さを取らないと、提案を出すたびに
                    // 下の「元に戻す」などが上下に動く。
                    EditorGUILayout.GetControlRect(false, StatusRowHeight);
                    break;
            }

            DrawTargetAndWarnings(host, ctl);
        }

        /// <summary>
        /// AI モデル(2 ファイル・約 45MB)の取得導線。ユーザー共通フォルダへ 1 か所だけ置くので
        /// プロジェクトごとの再取得は要らない。Sentis 導入と対で「一度きりの有効化」に属する。
        /// </summary>
        static void DrawModelDownload() {
            // 何が足りないかの説明は呼び出し元のバナー（AiBannerModel）が出す。ここは操作だけ。
            if (MaskSuggestModelDownload.InProgress) {
                DrawDownloadProgressRow();
            } else {
                DrawDownloadErrorIfAny();
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(TempContent.Of(Localization.AiSuggestDownload,
                        string.Format(Localization.AiSuggestDownloadTooltip,
                                      MaskSuggestModelDownload.BaseUrl)))) {
                    MaskSuggestModelDownload.Start();
                }
                if (GUILayout.Button(TempContent.Of(Localization.AiSuggestOpenModelFolder,
                                                    Localization.AiSuggestOpenModelFolderTooltip))) {
                    System.IO.Directory.CreateDirectory(MaskSuggestBridge.ModelsDirectory);
                    EditorUtility.RevealInFinder(MaskSuggestBridge.ModelsDirectory);
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        /// <summary>
        /// モデルのダウンロード中の行(進捗バーと中止ボタン)。バナー(<see cref="DrawModelDownload"/>)と
        /// エラー時の取り直し欄(<see cref="DrawModelRecheck"/>)で同じ見た目にするため 1 か所に置く。
        /// </summary>
        static void DrawDownloadProgressRow() {
            EditorGUILayout.BeginHorizontal();
            var pr = EditorGUILayout.GetControlRect(false, 18f);
            EditorGUI.ProgressBar(pr, MaskSuggestModelDownload.Progress,
                                  Localization.AiSuggestDownloading);
            if (GUILayout.Button(TempContent.Of(Localization.AiSuggestDownloadCancel,
                                                Localization.AiSuggestDownloadCancelTooltip),
                                 GUILayout.Width(IrocaWindow.FitButtonWidth(48f, Localization.AiSuggestDownloadCancel)))) {
                MaskSuggestModelDownload.Cancel();
            }
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>直前のダウンロードが失敗していれば、その理由を警告で出す。</summary>
        static void DrawDownloadErrorIfAny() {
            if (MaskSuggestModelDownload.Error != null) {
                EditorGUILayout.HelpBox(
                    string.Format(Localization.AiSuggestDownloadFailed,
                                  MaskSuggestModelDownload.Error),
                    MessageType.Warning);
            }
        }

        /// <summary>
        /// 反映待ちクリックの件数表示。クリックは FIFO で全て順に反映されるため、
        /// 「押した分が消えていない」ことをここで明示する(プレビュー上のマーカーと対)。
        /// </summary>
        // 推論中の状態表示の行の高さ。待機中も同じ高さを空けておく。
        const float StatusRowHeight = 18f;

        // DrawToolControls が描いている状態（Layout のときの svc.Phase）。
        static MaskSuggestPhase s_drawnPhase;
        static GUIContent[] s_granularityOptions;
        static LanguageMode s_granularityLang;

        /// <summary>
        /// 状態の文言に、処理待ちのクリックの件数を同じ行で添える(件数が minCount 以上のとき)。
        /// 別の行にすると、件数が出たり消えたりするたびに下の要素が上下に動く。
        /// </summary>
        static string WithPendingClicks(string status, IMaskSuggestService svc, int minCount) {
            int pending = svc.PendingClickCount;
            if (pending < minCount) {
                return status;
            }
            return status + "  " + string.Format(Localization.AiSuggestPendingClicksFormat, pending);
        }

        /// <summary>
        /// Sentis 導入直後に「Unity 再起動」を促す。導入時のドメインリロードで Burst の
        /// コールドスタート失敗を踏むと、その世代だけ AI が動かない。再起動でクリーンな
        /// Burst 初期化になるため、確実に有効化したいユーザー向けの導線。
        /// SessionState はエディタ再起動で消えるので、再起動すれば自動的に消える。
        /// </summary>
        static void DrawPostInstallRestartNoticeIfNeeded() {
            if (!SessionState.GetBool(MaskSuggestInstall.RestartRecommendedKey, false)) {
                return;
            }
            EditorGUILayout.Space(4);
            int pressed = NoticeBox.Draw(Localization.AiSuggestRestartRecommended, MessageType.Info,
                RestartButtonContent(),
                TempContent.Of(Localization.AiSuggestRestartLater, Localization.AiSuggestRestartLaterTooltip));
            if (pressed == 0) {
                RestartUnity();
            } else if (pressed == 1) {
                SessionState.SetBool(MaskSuggestInstall.RestartRecommendedKey, false);
            }
        }

        /// <summary>
        /// このセッションで Burst のコンパイル失敗を観測していたら、AI が使えない状態だと知らせる。
        /// Unity を再起動するまで直らないため、クリックを試す前に出す。
        ///
        /// ただし出すのは推論が CPU バックエンドで走るときだけ。Burst は Sentis アセンブリの
        /// 関数ポインタをドメインロード時に一括で先行コンパイルするので、GPU バックエンドしか
        /// 使わない環境でも Unity.Sentis.CPUBackend の失敗ログは出る。そこで警告すると
        /// 「正常に動いているのに再起動を促される」誤検出になる。
        /// </summary>
        static void DrawBurstFailureNoticeIfNeeded(IMaskSuggestService svc) {
            if (!MaskSuggestBurstWatch.FailedThisSession) {
                return;
            }
            if (!svc.UsesCpuBackend) {
                return;
            }
            EditorGUILayout.Space(4);
            if (NoticeBox.Draw(Localization.AiSuggestBurstFailed, MessageType.Warning, RestartButtonContent()) == 0) {
                RestartUnity();
            }
        }

        // 「モデルを確認して取り直す」の結果。照合は 44 MB を読むので押したときだけ行い、
        // 結果はエラーが変わるまで出し続ける(エラー文字列が変われば別の失敗なので捨てる)。
        static string _recheckForError;
        static bool _recheckFoundOk;

        /// <summary>
        /// エラー時の「モデルを取り直す」導線。モデルの存在しか見ない帯(NoModel 時のみ)では、
        /// 壊れたファイルや別物を手動配置した場合に取り直す手段が UI から消えていた。
        /// 配布物と一致しなければダウンロードし直す(完了後、次に使うときに読み込み直す)。
        /// </summary>
        static void DrawModelRecheck() {
            if (MaskSuggestModelDownload.InProgress) {
                DrawDownloadProgressRow();
                return;
            }

            DrawDownloadErrorIfAny();

            string currentError = MaskSuggestBridge.Service?.ErrorMessage;
            if (_recheckForError != null && _recheckForError == currentError && _recheckFoundOk) {
                EditorGUILayout.HelpBox(Localization.AiSuggestModelsVerifiedOk, MessageType.Info);
            }

            if (!GUILayout.Button(TempContent.Of(Localization.AiSuggestRecheckModels,
                                                 Localization.AiSuggestRecheckModelsTooltip))) {
                return;
            }
            _recheckForError = currentError;
            _recheckFoundOk = MaskSuggestModelDownload.LocalModelsMatchRelease();
            if (!_recheckFoundOk) {
                MaskSuggestModelDownload.Start();
            }
        }

        /// <summary>Unity を再起動する(現在のプロジェクトを開き直す)ボタンの文言。</summary>
        static GUIContent RestartButtonContent() =>
            TempContent.Of(Localization.AiSuggestRestartNow, Localization.AiSuggestRestartNowTooltip);

        /// <summary>Unity を再起動するボタン(全幅。マスク欄の中のエラー表示で使う)。</summary>
        static void DrawRestartButton() {
            if (GUILayout.Button(RestartButtonContent())) {
                RestartUnity();
            }
        }

        /// <summary>
        /// Unity を再起動する(現在のプロジェクトを開き直す)。シーンに保存していない変更があれば、Unity が保存するかを聞く
        /// (「Scene(s) Have Been Modified」。2022.3.22f1 で確認)。そこでキャンセルすると再起動しない。
        /// </summary>
        static void RestartUnity() {
            // 現在のプロジェクトを開き直す = エディタ再起動(Burst をクリーンに初期化)。
            // CWD はプロジェクトルートである保証がない（batchmode 起動やスクリプトからの
            // Directory.SetCurrentDirectory で変わる）。ズレていると別のフォルダを
            // プロジェクトとして開こうとするので、dataPath から確実に導出する。
            string project = System.IO.Path.GetDirectoryName(Application.dataPath);
            // 描画が終わってから呼ぶ。ボタンを押したイベントの中で呼ぶと、保存の確認画面が OnGUI の途中で開く。
            // 再起動を勧める案内の印(SessionState)はここで消さない。再起動すれば消え、確認でキャンセルしたときは案内が残る。
            EditorApplication.delayCall += () => EditorApplication.OpenProject(project);
        }

        /// <summary>
        /// Sentis 未導入時の導線。AI 機能の存在を知らせ、Package Manager 経由の
        /// ワンクリック導入ボタンを出す(導入後 Unity が再コンパイルして機能が有効になる)。
        /// </summary>
        static void DrawSentisSetup() {
            // 何が足りないかの説明は呼び出し元のバナー（AiBannerSentis）が出す。ここは操作だけ。
            if (MaskSuggestInstall.InProgress) {
                EditorGUILayout.HelpBox(Localization.AiSuggestInstalling, MessageType.Info);
                return;
            }

            if (MaskSuggestInstall.Error != null) {
                EditorGUILayout.HelpBox(
                    string.Format(Localization.AiSuggestInstallFailed, MaskSuggestInstall.Error),
                    MessageType.Warning);
            }

            // この導線は「Sentis 統合アセンブリが不在」で出るため、未導入だけでなく
            // 対応範囲外の版が既に入っている場合も含む。押すと他ツールが入れた Sentis を
            // 差し替えることになるので、黙って実行せず先に伝える。
            string replaced = MaskSuggestInstall.VersionThatWouldBeReplaced();
            if (replaced != null) {
                EditorGUILayout.HelpBox(
                    string.Format(Localization.AiSuggestSentisVersionReplace,
                                  replaced, MaskSuggestInstall.SentisPackageVersion),
                    MessageType.Warning);
            }

            // Barracuda など .onnx を取り込む別のパッケージがあると、Sentis を足した時点で両方の AI が動かなくなる。
            // 押す前から見えるように知らせ、押したときは確認画面で止める(既定は導入しない)。
            var conflicts = MaskSuggestInstall.OnnxImporterConflicts();
            if (conflicts.Count > 0) {
                EditorGUILayout.HelpBox(
                    string.Format(Localization.AiSuggestOnnxConflict,
                                  string.Join(Localization.AiOnnxConflictSeparator, conflicts)),
                    MessageType.Warning);
            }

            string label = replaced != null
                ? string.Format(Localization.AiSuggestReplaceSentis, MaskSuggestInstall.SentisPackageVersion)
                : Localization.AiSuggestInstallSentis;
            if (GUILayout.Button(TempContent.Of(
                    label,
                    string.Format(Localization.AiSuggestInstallSentisTooltip,
                                  MaskSuggestInstall.SentisPackageId,
                                  MaskSuggestInstall.SentisPackageVersion)))
                && MaskSuggestInstall.ConfirmDespiteOnnxConflicts()) {
                MaskSuggestInstall.StartInstall();
            }
        }

        /// <summary>
        /// 効果が出ない/外した場合の注意書き。クリック 1 回で即マスクへ反映されるため
        /// (積み上げ・確定ボタンは無い)、「反映されない」に先に気づけるよう常時表示する。
        ///
        /// 「追加先: ゾーン / 種類」の明示ラベルはここには置かない。同じウィンドウの数行上に
        /// 対象プルダウンと種類ボタンが現物として見えており、文字での言い直しは冗長なため
        /// (別ウィンドウに散っていた頃は取り違え防止に必要だった)。
        /// </summary>
        static void DrawTargetAndWarnings(IrocaWindow host, MaskSuggestController ctl) {
            var zones = host.Session?.zones;

            // マスクは色ゾーンの色替え範囲を制限する機能。有効な色ゾーンが無いと足しても
            // 出力は変わらない(=「反映されない」の主因の一つ)。ここで先に気づけるようにする。
            bool anyEnabledZone = zones != null && zones.Exists(z => z != null && z.enabled);
            if (!anyEnabledZone) {
                EditorGUILayout.HelpBox(Localization.AiSuggestNoZoneWarning, MessageType.Warning);
            }

            // 直近クリックが背景まで広がった可能性があれば、Ctrl+Z で戻す誘導を出す。
            if (ctl.LastClickFloodWarning) {
                EditorGUILayout.HelpBox(Localization.AiSuggestAreaWarning, MessageType.Warning);
            }

            // 推論が完走してもマスクが変わらないと、画面上は「何も起きない」としか見えない。
            // 「AI が領域を返していない(エンジンの異常を疑う)」と「すでに追加済みだった(正常)」を
            // 区別して出し、Unity 再起動が要る状況かどうかがその場で分かるようにする。
            if (ctl.LastProposalEmpty) {
                EditorGUILayout.HelpBox(Localization.AiSuggestEmptyProposal, MessageType.Warning);
                DrawRestartButton();
            } else if (ctl.LastCommitNearColorDone) {
                EditorGUILayout.HelpBox(Localization.NotifyPaintHereNearColorDone, MessageType.Info);
            } else if (ctl.LastCommitEmpty) {
                EditorGUILayout.HelpBox(Localization.AiSuggestEmptyCommit, MessageType.Info);
            }
        }
    }
}
