// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using UnityEditor;
using UnityEngine.Networking;

namespace Iroca {
    /// <summary>
    /// AI マスク提案モデル(ONNX ペア)のモデル専用リポジトリ(raw ブランチ取得)からのダウンロード。
    /// ユーザーの明示ボタン操作でのみ開始し、sha256 検証後に
    /// <see cref="MaskSuggestBridge.ModelsDirectory"/> へ配置する。
    /// ネットワーク不可・検証失敗時は部分ファイルを残さない(手動配置のフォールバックは
    /// フォルダを開くボタンと マニュアルの手順で案内する)。
    /// </summary>
    internal static class MaskSuggestModelDownload {
        // AI モデルは本体と分離した「モデル専用リポジトリ」の main ブランチ直下に置き、
        // raw で取得する。GitHub Release の手順(タグ/資産アップロード)が不要で、main へ
        // push した時点で即配布される。
        // 配布先を変えるときは owner/repo をここだけ直す。
        // 注意: sha256 が本体側(下記 Files)に焼き込まれているため、モデルの差し替えは
        // 「モデルリポジトリへの push + 本体のハッシュ更新リリース」を必ずセットで行う。
        // モデルだけ差し替えると全既存クライアントがハッシュ不一致で失敗する(安全側だが配布は止まる)。
        public const string ModelRepo = "yukkuri-aoba/Iroca-Models"; // owner/repo
        public const string ModelBranch = "main";
        public const string BaseUrl =
            "https://raw.githubusercontent.com/" + ModelRepo + "/" + ModelBranch + "/";

        // export_meta.json (dev_safe/ml) で確定したエクスポート成果物のハッシュとバイト数。
        // リリースへは必ずこのハッシュのファイルをアップロードする。
        // size は「これを超えたら即打ち切る」上限として使う。sha256 は全量を受け取った後でしか
        // 検証できないため、それだけだと配布元異常や経路上の改竄で無制限に書き込まれ得る
        // (ストール検知で捕まえられるのは「止まる」場合だけで、「流れ続ける」場合は素通りする)。
        // 正しいファイルはこのサイズちょうどなので、超過した時点で異常と判断してよい。
        static readonly (string file, string sha256, long size)[] Files = {
            ("mobile_sam_encoder.onnx", "25fb1f619027c2e81a7e54425c148e16e99990c8f0d83eefd29a0f4495a75865", 27969755L),
            ("mobile_sam_decoder.onnx", "2196a2a4b153528d00383c7c6a363dd765725c10097bb06233917b171d8ceda4", 16353451L),
        };

        // モデルのライセンス表示(Apache-2.0 の全文と、変換の内容を書いた NOTICE)。Apache-2.0 は、モデルを
        // 受け取る人にこの 2 つも渡すことを求めるので、モデルと同じフォルダへ一緒に置く。
        // モデルは main から取るが、こちらはコミットを固定した URL から取る。モデルリポジトリの NOTICE を
        // 後で書き換えても、出回っているバージョンのハッシュが合わなくなってダウンロード全体が止まることがない。
        // 置き場はユーザー共通のフォルダなので、何のライセンスか分かる名前で置く。
        // (Fetch-Models.ps1 は Files の .onnx だけを読むので、こちらは別の表にしておく。)
        const string NoticeCommit = "8e30b7a569fe7f2d33d4260034f3b6ca13c1caea";
        static readonly (string remote, string file, string sha256, long size)[] NoticeFiles = {
            ("LICENSE", "MobileSAM-LICENSE.txt", "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30", 11358L),
            ("NOTICE", "MobileSAM-NOTICE.txt", "15d6804f44d7e362c17ecdfc48875fffd1a98f64d255ad7537003c0d0b72c009", 1426L),
        };

        // 上の 2 つと同じ中身の写しを、パッケージにも同梱している(パッケージのルートからの相対。中身が同じことは
        // scripts/source_checks/test_model_notices_bundled.py が sha256 で見る)。
        const string BundledNoticesFolder = "Code/MaskSuggest/Licenses";
        static bool s_bundledNoticesPlaced;

        /// <summary>
        /// モデルの置き場にライセンス表示(<see cref="NoticeFiles"/>)が無ければ、パッケージに同梱した写しを置く(通信しない)。
        /// モデルが置き場に揃っているときに呼ぶ。ダウンロードのときに置く分は、0.3.x 以前にモデルを入れた人・旧フォルダから
        /// 引き継いだ人・手で置いた人には届かない(モデルがあると、ダウンロードの操作が出ない)。
        /// ドメインごとに 1 回だけ確かめる。置けなくても(フォルダが読み取り専用など)AI は止めない。
        /// </summary>
        public static void PlaceBundledNoticesIfMissing() {
            if (s_bundledNoticesPlaced || InProgress) {
                return;   // ダウンロード中は、ダウンロードが置く
            }
            s_bundledNoticesPlaced = true;
            try {
                string dir = MaskSuggestBridge.ModelsDirectory;
                string packageRoot = null;
                foreach (var (_, file, _, _) in NoticeFiles) {
                    string dst = Path.Combine(dir, file);
                    if (File.Exists(dst)) {
                        continue;
                    }
                    if (packageRoot == null) {
                        var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(MaskSuggestModelDownload).Assembly);
                        if (pkg == null || string.IsNullOrEmpty(pkg.resolvedPath)) {
                            return;   // パッケージとして入っていない(同梱の置き場が分からない)
                        }
                        packageRoot = pkg.resolvedPath;
                    }
                    string src = Path.Combine(packageRoot, BundledNoticesFolder, file);
                    if (File.Exists(src)) {
                        File.Copy(src, dst, overwrite: false);
                    }
                }
            } catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException) {
                // 置けないだけ。次に Unity を開いたときにもう一度試す。
            }
        }

        // 実際に取る順。小さいライセンス表示を先に取り、通信できないときは大きいモデルをダウンロードする前に止める。
        static readonly (string url, string file, string sha256, long size)[] Downloads = BuildDownloads();

        static (string url, string file, string sha256, long size)[] BuildDownloads() {
            string noticeBase = "https://raw.githubusercontent.com/" + ModelRepo + "/" + NoticeCommit + "/";
            var list = new System.Collections.Generic.List<(string url, string file, string sha256, long size)>();
            foreach (var (remote, file, sha256, size) in NoticeFiles) {
                list.Add((noticeBase + remote, file, sha256, size));
            }
            foreach (var (file, sha256, size) in Files) {
                list.Add((BaseUrl + file, file, sha256, size));
            }
            return list.ToArray();
        }

        static readonly long DownloadsTotalSize = SumSizes(Downloads.Length);

        // 先頭から count 個のバイト数の合計。
        static long SumSizes(int count) {
            long sum = 0;
            for (int i = 0; i < count; i++) {
                sum += Downloads[i].size;
            }
            return sum;
        }

        static UnityWebRequest _request;
        // Unity の Background Tasks のウィンドウにも出す項目(BackgroundProgress)。ダウンロードの間だけある。
        static BackgroundProgress s_task;
        static int _fileIndex = -1;

        // ストール検知: UnityWebRequest.timeout(全体時間)だと大きいモデルの正当な低速 DL まで
        // 切ってしまうため、「downloadedBytes が一定時間進まない」ことをタイムアウト条件にする。
        const double StallTimeoutSeconds = 30.0;
        static double _lastProgressTime;
        static ulong _lastProgressBytes;

        public static bool InProgress => _fileIndex >= 0;
        public static string Error { get; private set; }

        /// <summary>全体進捗 0..1(バイト数で重み付け。数 KB のライセンス表示で進捗が飛ばないように)。</summary>
        public static float Progress {
            get {
                if (!InProgress || _fileIndex >= Downloads.Length) {
                    return 0f;
                }
                float cur = _request != null ? UnityEngine.Mathf.Clamp01(_request.downloadProgress) : 0f;
                double done = SumSizes(_fileIndex) + cur * (double)Downloads[_fileIndex].size;
                return (float)(done / DownloadsTotalSize);
            }
        }

        /// <summary>
        /// 置いてあるモデルが配布物そのもの(サイズ + sha256)か。モデルの読み込みに失敗したとき、
        /// 取り直すべきかを判定するのに使う。存在だけを見る <see cref="MaskSuggestBridge.ModelFilesPresent"/>
        /// では、壊れたファイルや別物を手動配置した場合も「揃っている」扱いになり、取り直しの
        /// 導線が出なかった。44 MB を読むので、描画のたびではなくボタン操作時だけ呼ぶこと。
        /// </summary>
        public static bool LocalModelsMatchRelease() {
            try {
                foreach (var (file, sha256, size) in Files) {
                    string path = Path.Combine(MaskSuggestBridge.ModelsDirectory, file);
                    if (!File.Exists(path) || new FileInfo(path).Length != size) {
                        return false;
                    }
                    if (!string.Equals(Sha256Of(path), sha256, System.StringComparison.OrdinalIgnoreCase)) {
                        return false;
                    }
                }
                return true;
            } catch {
                return false;
            }
        }

        /// <summary>ダウンロードを開始する(進行中なら no-op)。完了/失敗は状態プロパティで観測する。</summary>
        public static void Start() {
            if (InProgress) {
                return;
            }
            Error = null;
            try {
                Directory.CreateDirectory(MaskSuggestBridge.ModelsDirectory);
            } catch (System.Exception e) {
                // ここで例外を投げると UI のボタンハンドラへ素通しになり、Error にも載らないため
                // 画面には何も出ない（押しても無反応に見える）。Error に載せて表示させる。
                Error = string.Format(Localization.AiErrModelDirFormat, e.Message);
                return;
            }
            DeleteLeftoverDownloads();
            _fileIndex = 0;
            EditorApplication.update += Tick;
            // ドメインリロードで static 状態(進捗・購読)は消えるため、ネイティブの
            // UnityWebRequest と部分ファイルだけはリロード前に後始末する。これが無いと
            // ダウンロード中のスクリプトコンパイルでリクエストがリークし .download が残る。
            // Unity を閉じるときも同じ(リロード前の通知は来ない)。
            AssemblyReloadEvents.beforeAssemblyReload += CleanupOnUnload;
            EditorApplication.quitting += CleanupOnUnload;
            // 取り消しは「中止」と同じ入口。終われば(成功・失敗・取り消し) InProgress が false になり、項目は消える。
            s_task = BackgroundProgress.Track(Localization.ProgressModelDownloadName, null,
                () => Progress, () => InProgress, Cancel);
            BeginCurrentFile();
        }

        /// <summary>進行中のダウンロードを中止する(部分ファイルは削除・エラー表示なし)。</summary>
        public static void Cancel() {
            if (!InProgress) {
                return;
            }
            string tmp = _fileIndex < Downloads.Length ? TempPath(Downloads[_fileIndex].file) : null;
            AbortRequest();
            Error = null;
            try {
                if (tmp != null && File.Exists(tmp)) {
                    File.Delete(tmp);
                }
            } catch { }
            Finish();
        }

        static void BeginCurrentFile() {
            var (url, file, sha, _) = Downloads[_fileIndex];

            // 既に検証済みのファイルが置いてあるなら取り直さない。再試行は常に file 0 から
            // 始まるため、2 個目で失敗するたびに 1 個目(約 20MB)をダウンロードし直していた
            // （レビュー §5 低）。ハッシュ計算は再取得に比べれば桁違いに安い。
            try {
                string existing = Path.Combine(MaskSuggestBridge.ModelsDirectory, file);
                if (File.Exists(existing) &&
                    string.Equals(Sha256Of(existing), sha, System.StringComparison.OrdinalIgnoreCase)) {
                    AdvanceToNextFile();
                    return;
                }
            } catch (System.Exception) {
                // 既存ファイルを検証できない場合は再ダウンロードへ進む。
            }

            string tmp = TempPath(file);
            try {
                if (File.Exists(tmp)) {
                    File.Delete(tmp);
                }
                _request = new UnityWebRequest(url, UnityWebRequest.kHttpVerbGET) {
                    // 中止したときは Unity が途中までのファイルを消す(既定では残る)。
                    downloadHandler = new DownloadHandlerFile(tmp) { removeFileOnAbort = true },
                };
                _request.SendWebRequest();
                _lastProgressBytes = 0;
                _lastProgressTime = EditorApplication.timeSinceStartup;
            } catch (System.Exception e) {
                // .download が別プロセス/AV にロックされている等。例外を漏らすと
                // InProgress=true のままリクエスト無しで固まるため、必ず Fail へ回す。
                Fail($"{file}: {e.Message}", tmp);
            }
        }

        // update から呼ばれる入口。例外を漏らすと同じフレームに並んだ他ツールの update が飛ばされ、
        // しかも毎フレーム繰り返す。ログに出してダウンロードを失敗として止める。
        static void Tick() {
            try {
                TickCore();
            } catch (System.Exception e) {
                UnityEngine.Debug.LogException(e);
                try {
                    string tmp = _fileIndex >= 0 && _fileIndex < Downloads.Length ? TempPath(Downloads[_fileIndex].file) : null;
                    AbortRequest();
                    Fail(e.Message, tmp);
                } catch (System.Exception inner) { UnityEngine.Debug.LogException(inner); }
            }
        }

        static void TickCore() {
            if (_request == null) {
                return;
            }

            if (!_request.isDone) {
                ulong got = _request.downloadedBytes;
                // サイズ超過検知。sha256 は全量取得後にしか確かめられないので、その前にここで止める。
                // 放置すると異常な応答でディスクを埋め尽くされる。
                long expected = Downloads[_fileIndex].size;
                if (expected > 0 && got > (ulong)expected) {
                    string oversized = Downloads[_fileIndex].file;
                    string oversizedTmp = TempPath(oversized);
                    AbortRequest();
                    Fail(string.Format(Localization.AiErrDownloadOversizedFormat, oversized, expected), oversizedTmp);
                    return;
                }
                if (got != _lastProgressBytes) {
                    _lastProgressBytes = got;
                    _lastProgressTime = EditorApplication.timeSinceStartup;
                } else if (EditorApplication.timeSinceStartup - _lastProgressTime > StallTimeoutSeconds) {
                    string stalled = Downloads[_fileIndex].file;
                    string stalledTmp = TempPath(stalled);
                    AbortRequest();
                    Fail(string.Format(Localization.AiErrDownloadStalledFormat, stalled, StallTimeoutSeconds), stalledTmp);
                }
                return;
            }

            var (_, file, sha, _) = Downloads[_fileIndex];
            string tmp = TempPath(file);
            bool ok = _request.result == UnityWebRequest.Result.Success;
            string netError = _request.error;
            _request.Dispose();
            _request = null;

            if (!ok) {
                Fail($"{file}: {netError}", tmp);
                return;
            }
            // ハッシュ検証〜配置は IO 例外(AV の一時ロック・別インスタンスとの競合等)が現実的に
            // 起きる区間。例外が Tick から漏れると _request=null のまま InProgress=true が永続し、
            // 進捗バーが出続けたままエラーも出ず、先へ進めない状態になるため、必ず Fail へ回す。
            try {
                string actual = Sha256Of(tmp);
                if (!string.Equals(actual, sha, System.StringComparison.OrdinalIgnoreCase)) {
                    Fail(string.Format(Localization.AiErrDownloadHashFormat, file, actual), tmp);
                    return;
                }
                string dst = Path.Combine(MaskSuggestBridge.ModelsDirectory, file);
                // 別インスタンスが同じ onnx をロード中かもしれない。Delete→Move だと
                // 「一瞬ファイルが存在しない」時間ができ、読み込み中のファイルを消すことにもなる。
                // Replace は原子的に差し替えるので、読み手は旧か新のどちらかを必ず見る
                // （ロックされていれば例外 → Fail へ回る。気づかないうちに壊すより良い）。
                if (File.Exists(dst)) {
                    File.Replace(tmp, dst, null);
                } else {
                    File.Move(tmp, dst);
                }
            } catch (System.Exception e) {
                Fail($"{file}: {e.Message}", tmp);
                return;
            }

            AdvanceToNextFile();
        }

        /// <summary>次のファイルへ進む。全部終わっていれば完了処理。</summary>
        static void AdvanceToNextFile() {
            _fileIndex++;
            if (_fileIndex >= Downloads.Length) {
                Finish();
                // 読み込みは使うときに行う(ここで読み込むと、ダウンロードが終わった瞬間にエディタが止まる)。
                // 失敗していた状態も解いて、次に使うときに置き直したモデルを読み込ませる。
                MaskSuggestBridge.Service?.RefreshModelFiles();
            } else {
                BeginCurrentFile();
            }
        }

        static void Fail(string message, string tmpToDelete) {
            Error = message;
            try {
                if (tmpToDelete != null && File.Exists(tmpToDelete)) {
                    File.Delete(tmpToDelete);
                }
            } catch { }
            Finish();
        }

        static void Finish() {
            _fileIndex = -1;
            s_task?.Dispose();
            s_task = null;
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= CleanupOnUnload;
            EditorApplication.quitting -= CleanupOnUnload;
        }

        static void AbortRequest() {
            if (_request == null) {
                return;
            }
            try { _request.Abort(); } catch { }
            _request.Dispose();
            _request = null;
        }

        // リロード前・終了時に呼ばれる入口。例外を漏らすと、同じタイミングの他ツールの後始末が飛ばされる。
        static void CleanupOnUnload() {
            try { AbortRequest(); } catch (System.Exception e) { UnityEngine.Debug.LogException(e); }
            if (_fileIndex >= 0 && _fileIndex < Downloads.Length) {
                try {
                    string tmp = TempPath(Downloads[_fileIndex].file);
                    if (File.Exists(tmp)) {
                        File.Delete(tmp);
                    }
                } catch { }
            }
        }

        // 一時ファイル名は Unity プロセスごとに分ける。モデル置き場は LOCALAPPDATA の
        // 全プロジェクト共有なので、"<file>.download" 固定だと、別インスタンスがダウンロードしている
        // 最中の一時ファイルを開始時の無条件削除で壊していた（レビュー §5 中）。
        // プロセス ID はドメインリロードを跨いでも同じなので、リロード時の後始末とも整合する。
        const string TempMarker = ".download.";
        static readonly int CurrentProcessId = System.Diagnostics.Process.GetCurrentProcess().Id;
        static readonly string TempSuffix = TempMarker + CurrentProcessId;

        static string TempPath(string file) =>
            Path.Combine(MaskSuggestBridge.ModelsDirectory, file + TempSuffix);

        /// <summary>
        /// 前にダウンロードの途中で Unity が落ちたときの一時ファイル(&lt;file&gt;.download.&lt;プロセス ID&gt;、
        /// 最大で数十 MB)を消す。落ちると後始末が動かないので、次に始めるときに片付ける。
        /// 別の Unity が今ダウンロードしている最中のもの(そのプロセスが動いている)は消さない。ただしプロセス ID は
        /// 使い回されることがあるので、1 日以上前のものは消す(ダウンロードは長くても数分で終わる)。
        /// 自分のプロセスの分は <see cref="BeginCurrentFile"/> が消す。失敗は無視する。
        /// </summary>
        internal static void DeleteLeftoverDownloads() {
            try {
                string dir = MaskSuggestBridge.ModelsDirectory;
                if (!Directory.Exists(dir)) {
                    return;
                }
                foreach (var (_, file, _, _) in Downloads) {
                    string prefix = file + TempMarker;
                    foreach (string path in Directory.GetFiles(dir, prefix + "*")) {
                        string name = Path.GetFileName(path);
                        if (name.Length <= prefix.Length ||
                            !int.TryParse(name.Substring(prefix.Length), out int pid) || pid == CurrentProcessId) {
                            continue;
                        }
                        bool old = System.DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > System.TimeSpan.FromDays(1);
                        if (!old && ProcessAlive(pid)) {
                            continue;
                        }
                        try { File.Delete(path); } catch { /* 次に始めるときにまた試す */ }
                    }
                }
            } catch { /* 置き場を読めないだけ。ダウンロードは続ける */ }
        }

        static bool ProcessAlive(int pid) {
            try {
                using (var p = System.Diagnostics.Process.GetProcessById(pid)) {
                    return !p.HasExited;
                }
            } catch (System.ArgumentException) { return false; }   // そのプロセスはもう無い
            catch { return true; }                               // 確かめられないときは消さない(1 日たてば消える)
        }

        static string Sha256Of(string path) {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var fs = File.OpenRead(path);
            var hash = sha.ComputeHash(fs);
            var sb = new System.Text.StringBuilder(hash.Length * 2);
            foreach (byte b in hash) {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
