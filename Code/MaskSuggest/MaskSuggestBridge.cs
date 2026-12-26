// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;

namespace Iroca {
    /// <summary>AI マスク提案サービスの状態。</summary>
    internal enum MaskSuggestPhase {
        /// <summary>モデルファイル未配置(UI は導入案内を出す)。</summary>
        NoModel,
        /// <summary>
        /// モデルファイルは置いてあるが、まだ読み込んでいない(UI は準備済みとして扱う)。読み込みは使うとき
        /// (右クリックの提案・自動調整・MCP からの要求)に <see cref="IMaskSuggestService.TryEnsureModels"/> が行う。
        /// </summary>
        NotLoaded,
        /// <summary>モデルの変換・ロード中。</summary>
        LoadingModel,
        /// <summary>待機(クリック受付可)。</summary>
        Idle,
        /// <summary>画像埋め込みを計算中(テクスチャ毎 1 回)。</summary>
        Encoding,
        /// <summary>クリックに対する提案を推論中。</summary>
        Decoding,
        /// <summary>提案が取得可能(TryTakeProposal で受け取る)。</summary>
        ProposalReady,
        /// <summary>エラー(ErrorMessage 参照)。</summary>
        Error,
    }

    // 1 クリック分の提案(MaskSuggestProposal)と用途(MaskSuggestUse)は、後処理の段(SamProposalSteps)と一緒に
    // ハーネスが取り込む Ops 配下(Code/MaskSuggest/Ops/SamProposal.cs・MaskSuggestUse.cs)に置いた。

    /// <summary>
    /// AI マスク提案サービス。実装は Sentis 統合アセンブリ(Iroca.SentisIntegration)が提供し、
    /// [InitializeOnLoad] で <see cref="MaskSuggestBridge.Service"/> に登録する。
    /// Sentis パッケージ不在時は Service == null のままで、UI は何も表示しない(バイト不変)。
    ///
    /// スレッド規約: 全メソッドはメインスレッドから呼ぶ。重い処理は実装側が内部で
    /// 分割実行し、状態変化を StateChanged で通知する(購読側は Repaint に使う)。
    /// </summary>
    internal interface IMaskSuggestService {
        MaskSuggestPhase Phase { get; }
        /// <summary>Encoding/LoadingModel 中の進捗 0..1(不明時は 0)。</summary>
        float Progress { get; }
        /// <summary>Phase == Error のときの表示用メッセージ。</summary>
        string ErrorMessage { get; }
        /// <summary>
        /// Phase == Error の原因がモデルのファイルを読めなかったこと(ONNX の取り込みの失敗・ファイルの欠け)か。
        /// このときは再起動では直らないので、UI は取り直しだけを案内する。
        /// </summary>
        bool ErrorIsModelFile { get; }

        /// <summary>
        /// 推論が Burst 依存の CPU バックエンドで走っているか(モデル未ロード時は false)。
        /// GPU バックエンドの推論カーネルはコンピュートシェーダで Burst を通らないため、
        /// Burst のコンパイル失敗をユーザーに警告してよいのはこれが true のときだけ。
        /// </summary>
        bool UsesCpuBackend { get; }

        /// <summary>
        /// モデルを読み込む(まだなら。初回は変換込みで数秒、進捗バーを出してエディタを止める)。
        /// false = 未配置(NoModel)か、読み込みに失敗した(Error)。使う直前に呼ぶこと。
        /// </summary>
        bool TryEnsureModels();

        /// <summary>
        /// モデルのファイルがあるかだけを見直す(File.Exists だけで、読み込まない)。読み込む前なら、状態を
        /// NoModel / NotLoaded に合わせる。ウィンドウを描くたびに呼んでよい。
        /// </summary>
        void RefreshModelFiles();

        /// <summary>
        /// 提案対象のソース画像を設定し、必要なら埋め込み計算を開始する。
        /// cacheKey と canonicalOrientation が前回と同一なら no-op(埋め込みキャッシュ)。
        /// canonicalOrientation = 画像を決まった向き(<see cref="ImageOrientation"/>)にそろえてから AI に見せるか。そろえると、
        /// 上下左右を反転した同じ絵でも同じ提案になる。提案は元の向きで返る。
        /// pixels は下原点(GetPixels32 順)。呼び出し後に画素を書き換えないこと。サービスは自分の参照を足して
        /// 持つ(次のソース・<see cref="CancelAll"/> で返す)ので、呼び出し側の参照はそのまま返してよい。
        /// </summary>
        void SetSource(string cacheKey, NativePixels pixelsBottomUp, bool canonicalOrientation);

        /// <summary>
        /// プレビュー UV(下原点)のクリックに対する提案を要求する。推論中に来たクリックは
        /// FIFO で処理待ちに積まれ、順に処理・反映される(捨てられない)。
        /// 戻り値 = 受理したか(false: モデル未ロード・エラー中・ソース未設定)。
        /// use = 何に使うか(後処理の段が変わる)。
        /// </summary>
        bool RequestProposal(float u, float v, MaskSuggestGranularity granularity, MaskSuggestUse use);

        /// <summary>処理待ちクリック数(処理中の 1 件を含む)。UI の件数表示用。</summary>
        int PendingClickCount { get; }

        /// <summary>
        /// 処理待ちクリックを破棄する(Undo 割り込み・Esc での取り消し時)。進行中の推論は
        /// 中断せず完走させるが、その提案は ProposalReady にせず捨てる。
        /// ソース・埋め込みは保持する(<see cref="CancelAll"/> との違い)。
        /// </summary>
        void FlushPendingClicks();

        /// <summary>ProposalReady の提案を取り出す(処理待ちがあれば続行し、なければ Idle に戻る)。</summary>
        bool TryTakeProposal(out MaskSuggestProposal proposal);

        /// <summary>進行中の処理を破棄する(テクスチャ切替・ウィンドウ破棄時)。</summary>
        void CancelAll();

        /// <summary>
        /// いろかのウィンドウを閉じたとき。進行中の処理を破棄し、推論のワーカー(GPU のメモリ)を手放す。
        /// 読み込んだモデルと埋め込みのキャッシュ(どちらも CPU 側)は残すので、次に使うときはワーカーを
        /// 作り直すだけで済む(<see cref="TryEnsureModels"/> が作り直す)。
        /// </summary>
        void ReleaseGpuResources();

        /// <summary>Phase/Progress が変化したとき(メインスレッド)。UI の Repaint 用。</summary>
        event System.Action StateChanged;
    }

    /// <summary>
    /// 本体アセンブリと Sentis 統合アセンブリの結合点。
    /// 依存方向は SentisIntegration → 本体のみ(逆参照なし)。
    /// </summary>
    internal static class MaskSuggestBridge {
        /// <summary>登録済みサービス(null = Sentis 不在 = 機能 OFF)。</summary>
        public static IMaskSuggestService Service;

        public static bool Available => Service != null;

        /// <summary>配布モデル(MobileSAM)の onnx ファイル名(正は <see cref="SamModelFiles"/>。ハーネスも同じものを読む)。</summary>
        internal const string EncoderFileName = SamModelFiles.EncoderFileName;
        internal const string DecoderFileName = SamModelFiles.DecoderFileName;

        /// <summary>
        /// モデル配置ディレクトリ。モデル(ONNX と .sentis 変換キャッシュ)はプロジェクトに
        /// 依存しない同一バイナリなので、プロジェクトごとに複製せず「ユーザー単位の共有フォルダ」に
        /// 1 か所だけ置く。こうするとプロジェクトを増やしても AI モデルがストレージを圧迫せず、
        /// 一度ダウンロードすれば別プロジェクトでも再ダウンロード不要になる。
        /// 保存先: Windows は %LOCALAPPDATA%\Iroca\Models、mac/Linux は ~/.local/share 等。
        /// (取得できない特殊環境ではプロジェクト内 UserSettings/Iroca/Models へフォールバック)
        /// </summary>
        public static string ModelsDirectory {
            get {
                string root = System.Environment.GetFolderPath(
                    System.Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(root)) {
                    return System.IO.Path.GetFullPath(
                        System.IO.Path.Combine(root, "Iroca", "Models"));
                }
                return LegacyProjectModelsDirectory;
            }
        }

        /// <summary>
        /// 配布モデル(ONNX 2 本)が共有フォルダに揃っているか。ロードはしない。Sentis の有無に関係なく使える
        /// (Sentis 不在でも「モデルが要る」案内を出すため)。Sentis の連携もこれを使う: 以前は同じ判定を別に持っていて、
        /// そちらはパスの例外を受け止めず、描画まで抜けうる形だった。
        /// </summary>
        public static bool ModelFilesPresent {
            get {
                try {
                    string d = ModelsDirectory;
                    return System.IO.File.Exists(System.IO.Path.Combine(d, EncoderFileName))
                        && System.IO.File.Exists(System.IO.Path.Combine(d, DecoderFileName));
                } catch { return false; }
            }
        }

        /// <summary>
        /// 共有フォルダ化(80d1000)より前は、モデルをこのプロジェクト内パスへ置いていた。
        /// 既存プロジェクトからの「引き継ぎ元」としてのみ参照する(新規配置先ではない)。
        /// </summary>
        static string LegacyProjectModelsDirectory =>
            System.IO.Path.GetFullPath(System.IO.Path.Combine(
                Application.dataPath, "..", "UserSettings", "Iroca", "Models"));

        // 変換キャッシュのフォルダ名(AI 統合アセンブリの SentisModelRepository.CacheDir と同じ名前。旧フォルダの掃除で見る)。
        const string LegacyCacheFolderName = "cache";

        static bool _legacyMigrationDone;

        /// <summary>
        /// 共有モデルフォルダにモデルが無く、旧プロジェクト内フォルダ(共有化以前の配置先)に
        /// 残っているときだけ、共有フォルダへ onnx を引き継ぐ。共有化(80d1000)後に既存ユーザーが
        /// 「モデル無し」に戻って再ダウンロードを強いられるのを防ぐ。
        /// 共有フォルダに同じ大きさのモデルが揃ったら(引き継いだ・前からあった)、旧フォルダのモデルと変換キャッシュを消す
        /// (旧フォルダはもう読まれず、プロジェクトごとに 44MB と変換キャッシュが残っていた)。既存の共有ファイルは上書きしない。
        /// ベストエフォート(失敗してもダウンロード導線で復帰できる)。セッション中 1 回だけ実行する。
        /// </summary>
        public static void MigrateLegacyModelsIfNeeded() {
            if (_legacyMigrationDone) {
                return;
            }
            _legacyMigrationDone = true;
            try {
                string shared = ModelsDirectory;
                string legacy = LegacyProjectModelsDirectory;
                if (string.Equals(shared, legacy, System.StringComparison.OrdinalIgnoreCase)) {
                    return; // 共有先＝旧先の環境(LocalAppData 取得不可)は移行不要
                }

                string sharedEnc = System.IO.Path.Combine(shared, EncoderFileName);
                string sharedDec = System.IO.Path.Combine(shared, DecoderFileName);
                string legacyEnc = System.IO.Path.Combine(legacy, EncoderFileName);
                string legacyDec = System.IO.Path.Combine(legacy, DecoderFileName);
                bool legacyEncExists = System.IO.File.Exists(legacyEnc), legacyDecExists = System.IO.File.Exists(legacyDec);
                if (!legacyEncExists && !legacyDecExists) {
                    return; // 旧フォルダにモデルが無い(ふつうはここ)
                }

                if (legacyEncExists && legacyDecExists
                    && !(System.IO.File.Exists(sharedEnc) && System.IO.File.Exists(sharedDec))) {
                    System.IO.Directory.CreateDirectory(shared);
                    if (!System.IO.File.Exists(sharedEnc)) {
                        System.IO.File.Copy(legacyEnc, sharedEnc);
                    }
                    if (!System.IO.File.Exists(sharedDec)) {
                        System.IO.File.Copy(legacyDec, sharedDec);
                    }
                    IrocaLog.Info(LogText.AiModelsCarriedOver(legacy, shared));
                }

                // 共有先に同じ大きさのものが揃っていれば、旧フォルダの分はもう要らない(読まれない)。
                if ((!legacyEncExists || SameLength(legacyEnc, sharedEnc)) && (!legacyDecExists || SameLength(legacyDec, sharedDec))) {
                    DeleteLegacyModels(legacy);
                }
            } catch (System.Exception e) {
                IrocaLog.Warning(LogText.AiModelsNotCarriedOver, e);
            }
        }

        static bool SameLength(string a, string b)
            => System.IO.File.Exists(b) && new System.IO.FileInfo(a).Length == new System.IO.FileInfo(b).Length;

        // 旧フォルダのモデル(onnx 2 本)と、そこで作った変換キャッシュ(<モデル名>.*.sentis とその書きかけ)を消し、空になれば
        // フォルダも消す。ほかのファイルには触らない。変換キャッシュはバージョンによって旧フォルダの直下か、その下の cache に
        // ある(今の置き場は <モデルの置き場>/cache)ので、両方を見る。
        internal static void DeleteLegacyModels(string legacy) {
            long freed = 0;
            string legacyCache = System.IO.Path.Combine(legacy, LegacyCacheFolderName);
            bool hasCacheFolder = System.IO.Directory.Exists(legacyCache);
            foreach (string model in new[] { EncoderFileName, DecoderFileName }) {
                string stem = System.IO.Path.GetFileNameWithoutExtension(model);
                var files = new System.Collections.Generic.List<string> { System.IO.Path.Combine(legacy, model) };
                files.AddRange(System.IO.Directory.GetFiles(legacy, stem + ".*.sentis*"));
                if (hasCacheFolder) {
                    files.AddRange(System.IO.Directory.GetFiles(legacyCache, stem + ".*.sentis*"));
                }
                foreach (string f in files) {
                    try {
                        var info = new System.IO.FileInfo(f);
                        if (!info.Exists) {
                            continue;
                        }
                        long length = info.Length;
                        info.Delete();
                        freed += length;
                    } catch (System.Exception) { /* 使用中などは次のセッションで */ }
                }
            }
            try {
                if (hasCacheFolder && System.IO.Directory.GetFileSystemEntries(legacyCache).Length == 0) {
                    System.IO.Directory.Delete(legacyCache);
                }
                if (System.IO.Directory.GetFileSystemEntries(legacy).Length == 0) {
                    System.IO.Directory.Delete(legacy);
                }
            } catch (System.Exception) { /* 残っても害は無い */ }
            if (freed > 0) {
                IrocaLog.Info(LogText.AiOldModelsDeleted(freed / (1024 * 1024), legacy));
            }
        }
    }
}
