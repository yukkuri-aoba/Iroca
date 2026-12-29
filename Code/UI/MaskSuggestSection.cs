// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 「AI マスク提案」の UI。置き場は役割で 2 つに分かれる:
    ///
    ///   <see cref="AiSetupView"/>      … メインウィンドウの上部の案内(と <see cref="AiAlertsView"/>)。**一度きりの有効化**
    ///                                    (Sentis 導入・モデル取得・要再起動の案内)だけを持つ。
    ///                                    ここに無いと、Sentis を手動導入した環境でしか AI 機能に
    ///                                    到達できず、機能の存在にも気づけない。ここには、出す条件と押したときの入口を置く。
    ///   <see cref="MaskBrushPalette"/> … マスク編集ウィンドウ(UI Toolkit)。AI 提案(プレビューの右クリック
    ///                                    メニューから使う)の**設定と状態**(粒度・進捗・警告)。ここには、
    ///                                    そこから呼ぶ入口(取り直し・再起動)だけを置く。
    ///
    /// 分け方の基準は「編集中に触るものか」。編集中に触るものはすべてマスク編集ウィンドウへ寄せる
    /// (対象ゾーン・マスクの種類・ツール・粒度が別ウィンドウに散っていると取り違えが起きる。
    ///  2026-08-22 のユーザー指摘)。
    /// </summary>
    internal static class MaskSuggestSection {
        /// <summary>
        /// AI 提案が今すぐ使えるか(エラー中は true = 選べば再試行する。モデルを置いてあってまだ読み込んでいない
        /// ときも true = 選んだときに読み込む)。false なら右クリックメニューの
        /// 項目を無効表示にし、有効化はメインウィンドウ上部のバナー(<see cref="AiSetupView"/>)へ誘導する。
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
        /// メインウィンドウ上部（元テクスチャ欄の下）に出す AI の準備の帯。準備が済んでいる間は出さない（常設の説明は編集ウィンドウ側の
        /// ツールチップが持つ）。
        ///
        /// 2026-09-11 まで、これはウィンドウを開いた瞬間の **モーダルダイアログ** だった
        /// （MaskSuggestSetupPrompt を delayCall で起動）。Editor 全体をブロックするうえ、
        /// 「あとで」を選ぶと案内ごと消えて、自動調整だけが何も知らせないまま使えない状態で残った。
        /// マスク欄の中にも導線はあったが、欄を畳んでいると見えず、機能の存在にも気づけない。
        /// 常に見える非モーダルの帯へ移し、導入・ダウンロード・再起動をここへ集約している。
        /// 帯は 2 つに分かれる: いつも出す知らせ(<see cref="AiAlertsView"/>。導入直後の再起動の勧め・Burst の失敗)と、閉じられる導入の
        /// 案内(<see cref="AiSetupView"/>。ウィンドウの上のほかの閉じられるお知らせと一緒に、縦が足りなければ 1 行にまとめられる)。
        /// 知らせは「閉じる」で隠さない。AI が動かない状態そのものであり、隠すと原因不明の不調として残るため。
        /// </summary>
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

        /// <summary>導入の案内を、このセッションの間は出さない(「閉じる」。Unity を再起動すると戻る)。</summary>
        internal static void DismissBannerForSession() => SessionState.SetBool(BannerDismissedKey, true);

        /// <summary>
        /// 導入のダイアログを出し、本人が導入を始めたら案内の帯を戻す(<see cref="RestoreBanner"/>)。戻り値 = 導入を始めたか。
        /// </summary>
        internal static bool PromptSetup() {
            if (!MaskSuggestSetupPrompt.PromptIfNeeded()) {
                return false;
            }
            RestoreBanner();
            return true;
        }

        /// <summary>
        /// 「閉じる」「今後表示しない」で消した案内の帯を戻す。導入の進み・失敗・次の手順(Sentis の後のモデルのダウンロード)を出すのは
        /// この帯だけなので、消したまま導入を始めると、途中で止まっても気づけない。準備が済めば帯は出ない。
        /// </summary>
        internal static void RestoreBanner() {
            SessionState.SetBool(BannerDismissedKey, false);
            if (BannerHidden) {
                BannerHidden = false;
            }
        }

        /// <summary>
        /// 手で置いたモデルを検出する(上部を写すたびに、導入の案内を出すかを決める前に呼ぶ)。見るのはファイルがあるかだけで、読み込みは
        /// 使うときまでしない。以前は読み込んでいたので、ウィンドウが見えているだけで、コンパイルや Play の開始のたびに進捗バーが出て
        /// 一瞬止まっていた。
        /// </summary>
        internal static void PickUpPlacedModels() {
            var svc = MaskSuggestBridge.Service;
            if (svc != null && svc.Phase == MaskSuggestPhase.NoModel && !MaskSuggestModelDownload.InProgress) {
                svc.RefreshModelFiles();
            }
        }

        /// <summary>
        /// 状態の文言に、処理待ちのクリックの件数を同じ行で添える(件数が minCount 以上のとき)。
        /// 別の行にすると、件数が出たり消えたりするたびに下の要素が上下に動く。クリックは FIFO で全て順に反映されるため、
        /// 「押した分が消えていない」ことをここで明示する(プレビュー上のマーカーと対)。マスク編集ウィンドウ(MaskBrushPalette)が使う。
        /// </summary>
        internal static string WithPendingClicks(string status, IMaskSuggestService svc, int minCount) {
            int pending = svc.PendingClickCount;
            if (pending < minCount) {
                return status;
            }
            return status + string.Format(Localization.AiSuggestPendingClicksFormat, pending);
        }

        /// <summary>
        /// Sentis 導入直後に「Unity 再起動」を促すか。導入時のドメインリロードで Burst の
        /// コールドスタート失敗を踏むと、その世代だけ AI が動かない。再起動でクリーンな
        /// Burst 初期化になるため、確実に有効化したいユーザー向けの導線。
        /// SessionState はエディタ再起動で消えるので、再起動すれば自動的に消える。
        /// </summary>
        internal static bool RestartRecommended => SessionState.GetBool(MaskSuggestInstall.RestartRecommendedKey, false);

        /// <summary>再起動の勧めを「あとで」にする(このセッションの間は出さない)。</summary>
        internal static void PostponeRestart() => SessionState.SetBool(MaskSuggestInstall.RestartRecommendedKey, false);

        /// <summary>
        /// このセッションで Burst のコンパイル失敗を観測していて、AI が使えない状態だと知らせるか。
        /// Unity を再起動するまで直らないため、クリックを試す前に出す。
        ///
        /// ただし出すのは推論が CPU バックエンドで走るときだけ。Burst は Sentis アセンブリの
        /// 関数ポインタをドメインロード時に一括で先行コンパイルするので、GPU バックエンドしか
        /// 使わない環境でも Unity.Sentis.CPUBackend の失敗ログは出る。そこで警告すると
        /// 「正常に動いているのに再起動を促される」誤検出になる。
        /// </summary>
        internal static bool BurstFailureShown {
            get {
                var svc = MaskSuggestBridge.Service;
                return svc != null && MaskSuggestBurstWatch.FailedThisSession && svc.UsesCpuBackend;
            }
        }

        // 「モデルを確認して取り直す」の結果。照合は 44 MB を読むので押したときだけ行い、
        // 結果はエラーが変わるまで出し続ける(エラー文字列が変われば別の失敗なので捨てる)。
        static string _recheckForError;
        static bool _recheckFoundOk;

        /// <summary>
        /// 「モデルを確認して取り直す」で、いまのエラーのときに照合してモデルが配布物と一致したか(「一致しました」を出す)。
        /// エラーのときの取り直しの導線は、マスク編集ウィンドウ(MaskBrushPalette)にある。モデルの存在しか見ない帯(NoModel 時のみ)
        /// では、壊れたファイルや別物を手動配置した場合に取り直す手段が UI から消えていた。
        /// </summary>
        internal static bool RecheckVerifiedOk {
            get {
                string currentError = MaskSuggestBridge.Service?.ErrorMessage;
                return _recheckForError != null && _recheckForError == currentError && _recheckFoundOk;
            }
        }

        /// <summary>
        /// モデルを配布物と照合し、一致しなければダウンロードし直す(完了後、次に使うときに読み込み直す)。
        /// </summary>
        internal static void RecheckModels() {
            _recheckForError = MaskSuggestBridge.Service?.ErrorMessage;
            _recheckFoundOk = MaskSuggestModelDownload.LocalModelsMatchRelease();
            if (!_recheckFoundOk) {
                MaskSuggestModelDownload.Start();
            }
        }

        /// <summary>
        /// Unity を再起動する(現在のプロジェクトを開き直す)。シーンに保存していない変更があれば、Unity が保存するかを聞く
        /// (「Scene(s) Have Been Modified」。2022.3.22f1 で確認)。そこでキャンセルすると再起動しない。
        /// </summary>
        internal static void RestartUnity() {
            // 現在のプロジェクトを開き直す = エディタ再起動(Burst をクリーンに初期化)。
            // CWD はプロジェクトルートである保証がない（batchmode 起動やスクリプトからの
            // Directory.SetCurrentDirectory で変わる）。ズレていると別のフォルダを
            // プロジェクトとして開こうとするので、dataPath から確実に導出する。
            string project = System.IO.Path.GetDirectoryName(Application.dataPath);
            // 押したイベントが終わってから呼ぶ。イベントの中で呼ぶと、保存の確認画面がその処理の途中で開く。
            // 再起動を勧める案内のフラグ(SessionState)はここで消さない。再起動すれば消え、確認でキャンセルしたときは案内が残る。
            EditorApplication.delayCall += () => EditorApplication.OpenProject(project);
        }
    }
}
