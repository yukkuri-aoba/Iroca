// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
#if IROCA_SENTIS_PRESENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
#if IROCA_INFERENCE_ENGINE
using Unity.InferenceEngine;
#else
using Unity.Sentis;
#endif
using UnityEditor;
using UnityEngine;

namespace Iroca.SentisIntegration {
    /// <summary>
    /// MobileSAM の ONNX モデルを発見し、Sentis の Model へ変換・キャッシュ・ロードする。
    ///
    /// Sentis 2.x の ONNX 変換器(ONNXModelConverter)は internal のため、public API のみで
    /// 変換する: .onnx を Assets 内の一時フォルダへコピー → AssetDatabase インポート
    /// (ONNX ScriptedImporter が ModelAsset を生成) → ModelWriter.Save で .sentis を
    /// モデル置き場へキャッシュ → 一時アセット削除。2 回目以降は .sentis を
    /// ModelLoader.Load で直接ロードする(高速・Assets 非汚染)。
    /// キャッシュ名に Sentis パッケージのバージョンと ONNX の中身の目印(SHA-256 の先頭 8 桁)を含め、どちらかが変わったら自動再変換する。
    /// </summary>
    internal static class SentisModelRepository {
        public const string EncoderFileName = MaskSuggestBridge.EncoderFileName;
        public const string DecoderFileName = MaskSuggestBridge.DecoderFileName;
        // 実行ごとに一意名を作る。固定名フォルダを finally でフォルダごと消していたため、
        // ユーザーが偶然同名フォルダを持っていると中身ごと失われた。
        const string TempImportDirPrefix = "Assets/IrocaModelImportTemp_";

        static string ModelsDir => MaskSuggestBridge.ModelsDirectory;
        static string CacheDir => Path.Combine(ModelsDir, "cache");

        public static string EncoderOnnxPath => Path.Combine(ModelsDir, EncoderFileName);
        public static string DecoderOnnxPath => Path.Combine(ModelsDir, DecoderFileName);

        // パッケージのバージョンはドメインの間は変わらない(バージョンを替えるとスクリプトの読み直しになる)ので、1 回だけ調べる。
        // 以前はモデル 1 本ごと(エンコーダとデコーダで 2 回)に、パッケージの一覧を調べ直していた。
        static string s_sentisVersion;

        static string SentisVersion() {
            if (s_sentisVersion != null) {
                return s_sentisVersion;
            }
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(Worker).Assembly);
            // 調べられなかったときは覚えない(次に調べられたら正しい名前のキャッシュを使う)。
            if (info == null) {
                return "unknown";
            }
            return s_sentisVersion = info.version;
        }

        /// <summary>
        /// .onnx の変換済みキャッシュのパス(&lt;stem&gt;.&lt;Sentis のバージョン&gt;.&lt;ONNX の SHA-256 の先頭 8 桁&gt;.sentis)。
        /// 以前は &lt;stem&gt;.&lt;バージョン&gt;.sentis で、有効かを「キャッシュの時刻 ≥ ONNX の時刻」だけで見ていた。使うたびに
        /// キャッシュの時刻を今にする(<see cref="MarkUsed"/>)ので、ONNX を元の時刻のままコピーして置き直すと、古い .sentis を
        /// 使い続けた。中身の目印を名前に入れて、中身が違えば別のキャッシュにする(共有フォルダで別の ONNX を持つプロジェクト
        /// どうしも、作り直し合わない)。古い名前のキャッシュは <see cref="DeleteStaleCaches"/> が 30 日使われなければ消す。
        /// 読み込むたびに ONNX を 1 回読む(モデルを読み込むのはドメインごとに 1 回で、大きい方で 0.17 秒前後。
        /// ウィンドウが開いていれば、先に背景で計算した目印を受け取る。<see cref="PrefetchContentTags"/>)。
        /// </summary>
        static string CachePathFor(string onnxPath) =>
            Path.Combine(CacheDir,
                Path.GetFileNameWithoutExtension(onnxPath) + "." + SentisVersion() + "." + ContentTagFor(onnxPath) + ".sentis");

        // ファイルの中身の SHA-256 の先頭 8 桁(16 進の小文字)。どのスレッドから呼んでもよい。
        static string ContentTag(string path) {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var sha = System.Security.Cryptography.SHA256.Create()) {
                byte[] digest = sha.ComputeHash(fs);
                return BitConverter.ToString(digest, 0, 4).Replace("-", "").ToLowerInvariant();
            }
        }

        // 背景で先に計算しておいた中身の目印(ONNX のパス → 計算)。読み込みは同期でメインスレッドを止め、そのうち
        // 中身の目印(2 本で 44MB。Mono の SHA256Managed で約 0.27 秒)が読み込み全体(約 0.4 秒)の 3 分の 2 を占めていた
        // (2026-11-14 に Iroca_Lite で実測)。モデルのファイルがあると分かった時点(<see cref="PrefetchContentTags"/>)で
        // 計算を始め、読み込むとき(<see cref="ContentTagFor"/>)に 1 回だけ受け取る。メインスレッドだけで触る。
        static readonly Dictionary<string, Task<PrefetchedTag>> s_prefetchedTags =
            new Dictionary<string, Task<PrefetchedTag>>(StringComparer.OrdinalIgnoreCase);

        sealed class PrefetchedTag {
            public readonly string tag;
            public readonly FileStamp stamp;

            public PrefetchedTag(string tag, FileStamp stamp) {
                this.tag = tag;
                this.stamp = stamp;
            }
        }

        // 中身を見本で確かめるときの、読む塊の大きさと数(ファイルの先頭から末尾まで等間隔。合わせて 1MB で、
        // 読んで SHA-256 を取るのは 44MB の全体の 50 分の 1 ほど。これ以下の大きさのファイルは全体を読む)。
        const int SampleBlockBytes = 64 * 1024;
        const int SampleBlockCount = 16;

        /// <summary>
        /// ファイルの状態(大きさ・作成と更新の時刻と、中身の見本の SHA-256)。計算してある目印を、その後でファイルが
        /// 書き換えられていないかを確かめるためだけに使い、目印の代わりにはしない。目印と組で覚えるのは、同じ Unity の間だけ
        /// (<see cref="KeepTagForSession"/>。Unity を起動し直したら、中身の全体から計算し直す)。
        /// 時刻と大きさだけにしないのは、以前、更新時刻で有効かを見ていて、ONNX を元の時刻のままコピーして置き直すと
        /// 古い .sentis を使い続けたため。同じ大きさ・同じ時刻で中身だけ違うファイルも、見本の塊のどこかが違えば別とみなす。
        /// </summary>
        sealed class FileStamp {
            readonly long _length, _writeTicks, _creationTicks;
            readonly byte[] _sample;

            FileStamp(long length, long writeTicks, long creationTicks, byte[] sample) {
                _length = length;
                _writeTicks = writeTicks;
                _creationTicks = creationTicks;
                _sample = sample;
            }

            /// <summary>1 行の文字列(スクリプトの再読み込みをまたいで覚えるため)。</summary>
            public override string ToString() => $"{_length},{_writeTicks},{_creationTicks},{Convert.ToBase64String(_sample)}";

            /// <summary>今の状態。読めなければ null。どのスレッドから呼んでもよい。</summary>
            public static FileStamp TryRead(string path) {
                try {
                    var info = new FileInfo(path);
                    if (!info.Exists) {
                        return null;
                    }
                    return new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks,
                        SampleDigest(path));
                } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                    return null;
                }
            }

            public bool SameAs(FileStamp other) {
                if (other == null || _length != other._length || _writeTicks != other._writeTicks
                    || _creationTicks != other._creationTicks || _sample.Length != other._sample.Length) {
                    return false;
                }
                for (int i = 0; i < _sample.Length; i++) {
                    if (_sample[i] != other._sample[i]) {
                        return false;
                    }
                }
                return true;
            }

            // 見本の SHA-256(SampleBlockCount 個の塊を等間隔に。小さいファイルは全体)。
            static byte[] SampleDigest(string path) {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var sha = System.Security.Cryptography.SHA256.Create()) {
                    long length = fs.Length;
                    if (length <= (long)SampleBlockBytes * SampleBlockCount) {
                        return sha.ComputeHash(fs);
                    }
                    var buffer = new byte[SampleBlockBytes];
                    for (int i = 0; i < SampleBlockCount; i++) {
                        fs.Position = (length - SampleBlockBytes) * i / (SampleBlockCount - 1);
                        int filled = 0;
                        while (filled < buffer.Length) {
                            int n = fs.Read(buffer, filled, buffer.Length - filled);
                            if (n <= 0) {
                                break;
                            }
                            filled += n;
                        }
                        sha.TransformBlock(buffer, 0, filled, null, 0);
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    return sha.Hash;
                }
            }
        }

        /// <summary>
        /// 2 本の ONNX の中身の目印を背景で計算し始める(モデルのファイルがあると分かったとき。読み込み前だけ呼ぶ)。
        /// 前に始めた計算は捨てる(ダウンロードで置き直した後にも呼ばれる)。メインスレッド専用。
        /// </summary>
        public static void PrefetchContentTags() {
            PrefetchContentTag(EncoderOnnxPath);
            PrefetchContentTag(DecoderOnnxPath);
        }

        static void PrefetchContentTag(string path) {
            string kept = SessionState.GetString(SessionTagKey(path), "");
            s_prefetchedTags[path] = Task.Run(() => ComputeTagInBackground(path, kept));
        }

        // 同じ Unity の間、目印とファイルの状態を組で覚えておく鍵(ファイルごと。スクリプトの再読み込みをまたぎ、Unity を閉じると消える)。
        // ウィンドウが開いていると、AI を使わなくても再読み込み(コンパイル・Play)のたびに 2 本の全体(44MB)を読んで
        // 約 0.27 秒の計算をしていた。状態が覚えたときと同じなら、見本(1 本 1MB)だけを読んで、覚えた目印を使う。
        static string SessionTagKey(string path) => "Iroca.ModelContentTag." + path;

        static string SessionTagValue(PrefetchedTag tag) => tag.tag + "|" + tag.stamp;

        // 背景の計算が終わったら、メインスレッドで覚える(SessionState はメインスレッドだけ)。
        static void KeepTagForSession(string path, PrefetchedTag tag) =>
            PreviewJobMainThread.Post(() => SessionState.SetString(SessionTagKey(path), SessionTagValue(tag)));

        // kept = 同じ Unity の間に計算して覚えた目印と状態(無ければ空)。今の状態と同じなら、全体を読まずにそれを使う。
        // 計算の前後でファイルの状態が変わっていれば使わない(書き換えの途中を読んだかもしれない)。
        // 読めなければ null で、読み込むときにその場で計算し直す(失敗の報告はそちらが受け持つ)。
        static PrefetchedTag ComputeTagInBackground(string path, string kept) {
            try {
                var before = FileStamp.TryRead(path);
                if (before == null) {
                    return null;
                }
                int bar = kept.IndexOf('|');
                if (bar > 0 && kept.Substring(bar + 1) == before.ToString()) {
                    return new PrefetchedTag(kept.Substring(0, bar), before);
                }
                string tag = ContentTag(path);
                if (!before.SameAs(FileStamp.TryRead(path))) {
                    return null;
                }
                var made = new PrefetchedTag(tag, before);
                KeepTagForSession(path, made);
                return made;
            } catch (Exception) {
                return null;
            }
        }

        /// <summary>
        /// 中身の目印。先に計算した目印があり、計算が済んでいて、ファイルが計算したときのままなら、それを使う(1 回だけ)。
        /// 無い・済んでいない・書き換えられていたら、今までどおりその場で計算する(待たない)。
        /// </summary>
        static string ContentTagFor(string path) {
            if (s_prefetchedTags.TryGetValue(path, out var task)) {
                s_prefetchedTags.Remove(path);
                if (task.Status == TaskStatus.RanToCompletion) {
                    var pre = task.Result;
                    if (pre != null && pre.stamp.SameAs(FileStamp.TryRead(path))) {
                        return pre.tag;
                    }
                }
            }
            return ContentTag(path);
        }

        // テスト専用: 変換済みのキャッシュがあるのに使えず、変換し直した回数(ログはふだん出ないので、テストはここを見る)。
        internal static int CacheReconversionsForTests;

        /// <summary>
        /// .onnx を Model としてロードする(.sentis キャッシュ経由)。失敗時は null + error。
        /// メインスレッド専用(AssetDatabase を使うため)。
        /// </summary>
        public static Model LoadOrConvert(string onnxPath, out string error) {
            error = null;
            try {
                if (!File.Exists(onnxPath)) {
                    error = string.Format(Localization.AiErrModelMissingFormat, onnxPath);
                    return null;
                }
                // 名前に ONNX の中身の目印が入っているので、あれば今の ONNX から作ったもの(時刻は見ない)。
                string cachePath = CachePathFor(onnxPath);
                if (File.Exists(cachePath)) {
                    var cached = TryLoadCache(cachePath, out bool locked, out string why);
                    if (cached != null) {
                        MarkUsed(cachePath);
                        DeleteStaleCaches(onnxPath, cachePath);
                        DeleteLeftoverTempCaches(onnxPath);
                        return cached;
                    }
                    if (locked) {
                        // 別の Unity が開いたまま閉じない。中身は壊れていないので消さずに、今回だけ変換し直す。
                        CacheReconversionsForTests++;
                        IrocaLog.Detail(LogText.AiModelCacheInUse(cachePath) + LogText.Cause(why));
                    } else if (why != null) {
                        // Save 中クラッシュ・空き容量枯渇等で壊れたキャッシュは「新しいタイムスタンプ」で
                        // 残り続け、従来はユーザーが手動で消すまで AI 機能が永続エラーだった。
                        // 削除して ONNX からの再変換にフォールバックする。
                        CacheReconversionsForTests++;
                        IrocaLog.Detail(LogText.AiModelCacheBroken(cachePath) + LogText.Cause(why));
                        try { File.Delete(cachePath); } catch { /* 削除失敗でも下の置き換えが上書きする */ }
                    }
                }

                var model = ConvertViaAssetPipeline(onnxPath, out error);
                if (model == null) {
                    return null;
                }

                var loaded = SaveAndLoad(cachePath, model, out error);
                if (loaded == null) {
                    return null;
                }
                DeleteStaleCaches(onnxPath, cachePath);
                DeleteLeftoverTempCaches(onnxPath);
                return loaded;
            } catch (Exception e) {
                error = string.Format(Localization.AiErrModelLoadFormat, e.Message);
                return null;
            }
        }

        // キャッシュは全プロジェクト共有のフォルダにあるので、別の Unity が同じファイルを読み書きしていることがある
        // (読み手どうしは共有で開けるが、旧版のいろかは共有なしで開く)。どちらも 1 秒前後で終わるので、
        // 開けないときは少し待って開き直す(合計 1.5 秒ほど)。
        static readonly int[] OpenRetryDelaysMs = { 50, 100, 200, 400, 750 };

        /// <summary>
        /// キャッシュを読む。読めなければ null で、locked = 別のプログラムが使っていて最後まで開けなかった
        /// (中身は壊れていない)、why = 理由(ファイルが無くなっていたときは null)。
        /// </summary>
        static Model TryLoadCache(string path, out bool locked, out string why) {
            locked = false;
            why = null;
            for (int attempt = 0; ; attempt++) {
                FileStream fs;
                try {
                    fs = OpenForRead(path);
                } catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException) {
                    return null;   // 開くまでの間に別の Unity が消した。変換し直せばよい
                } catch (Exception e) when (IsTransient(e)) {
                    if (attempt < OpenRetryDelaysMs.Length) {
                        System.Threading.Thread.Sleep(OpenRetryDelaysMs[attempt]);
                        continue;
                    }
                    locked = true;
                    why = e.Message;
                    return null;
                }
                try {
                    using (fs) {
                        // 中身が壊れていると Sentis はエラーをログに出して null を返す(バージョンによっては例外)。
                        var model = ModelLoader.Load(fs);
                        if (model == null) {
                            why = Localization.AiUnknownError;
                        }
                        return model;
                    }
                } catch (Exception e) {
                    why = e.Message;
                    return null;
                }
            }
        }

        // 読み手どうしはぶつからないように共有で開く。Delete も共有しておくと、別の Unity が変換し直した
        // キャッシュで置き換えるのも妨げない(開いている側は置き換え前の中身を最後まで読める)。
        static FileStream OpenForRead(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        // 共有違反・アクセス拒否(消しかけのファイル)は待てば直ることがある。パスの誤りなどは待っても直らない。
        static bool IsTransient(Exception e) =>
            e is UnauthorizedAccessException
            || (e is IOException
                && !(e is FileNotFoundException || e is DirectoryNotFoundException
                     || e is PathTooLongException || e is DriveNotFoundException));

        /// <summary>
        /// 変換したモデルをキャッシュへ保存し、保存したものを読み直して返す(キャッシュから読めることまで
        /// 今確かめる。次回起動時に壊れたキャッシュで失敗するより今失敗する方が診断しやすい)。
        /// 一時ファイルに書き切ってから置き換えるので、別の Unity が書きかけのキャッシュを読むことはない。
        /// 置き換えられなかった(別の Unity が古いキャッシュを使っている)ときも、読み直したモデルは使える。
        /// </summary>
        static Model SaveAndLoad(string cachePath, Model model, out string error) {
            error = null;
            Directory.CreateDirectory(CacheDir);
            // 一時ファイルは Unity ごとに分ける(同じ瞬間に 2 つの Unity が変換しても互いの書きかけを壊さない)。
            string tmp = cachePath + TempSuffix + System.Diagnostics.Process.GetCurrentProcess().Id;
            try {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) {
                    ModelWriter.Save(fs, model);
                }
                Model loaded;
                using (var fs = OpenForRead(tmp)) {
                    loaded = ModelLoader.Load(fs);
                }
                if (loaded == null) {
                    error = string.Format(Localization.AiErrModelLoadFormat, cachePath);
                    return null;
                }
                ReplaceBestEffort(tmp, cachePath);
                return loaded;
            } finally {
                try {
                    if (File.Exists(tmp)) {
                        File.Delete(tmp);
                    }
                } catch { /* 次の掃除で消す */ }
            }
        }

        const string TempSuffix = ".tmp.";

        static void ReplaceBestEffort(string tmp, string dst) {
            for (int attempt = 0; ; attempt++) {
                try {
                    // 試すたびに置き換え先の有無を見直す(同じ瞬間に別の Unity が作ったり消したりする)。
                    if (File.Exists(dst)) {
                        File.Replace(tmp, dst, null);
                    } else {
                        File.Move(tmp, dst);
                    }
                    return;
                } catch (Exception e) when (IsTransient(e) && attempt < OpenRetryDelaysMs.Length) {
                    System.Threading.Thread.Sleep(OpenRetryDelaysMs[attempt]);
                } catch (Exception e) {
                    IrocaLog.Detail(LogText.AiModelCacheNotSaved(dst), e);
                    return;
                }
            }
        }

        /// <summary>
        /// 保存の途中で Unity が落ちて残った一時ファイル(数十 MB)を消す。保存は数秒で終わるので、
        /// 1 日以上前のものは持ち主がもういない。失敗は無視する。
        /// </summary>
        static void DeleteLeftoverTempCaches(string onnxPath) {
            try {
                string stem = Path.GetFileNameWithoutExtension(onnxPath);
                foreach (string f in Directory.GetFiles(CacheDir, stem + ".*.sentis" + TempSuffix + "*")) {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromDays(1)) {
                        continue;
                    }
                    try { File.Delete(f); } catch { /* 次の機会に消す */ }
                }
            } catch { /* CacheDir 不在・列挙失敗も無視 */ }
        }

        // ほかの Sentis のバージョンのキャッシュは、これだけの日数使われていないものだけ消す。
        static readonly TimeSpan UnusedCacheLifetime = TimeSpan.FromDays(30);

        /// <summary>
        /// 読み込んだキャッシュの更新時刻を今にする(使った目印。<see cref="DeleteStaleCaches"/> が見る)。
        /// キャッシュが有効かは名前(ONNX の中身の目印)で決まるので、時刻を新しくしても判定は変わらない。
        /// 失敗は無視する(別の Unity が読んでいる最中など。その Unity が読み終えたときに新しくする)。
        /// </summary>
        static void MarkUsed(string cachePath) {
            try {
                File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow);
            } catch { /* 使った目印が付かないだけ */ }
        }

        /// <summary>
        /// 同じ .onnx の名前から作られたほかのキャッシュ(ほかの Sentis のバージョン・ほかの中身の ONNX・中身の目印の無い前の名前)のうち、
        /// 長く使われていないものを削除する。
        ///
        /// キャッシュ名は &lt;stem&gt;.&lt;version&gt;.&lt;sha8&gt;.sentis で、Sentis のバージョンや ONNX の中身が変わると別ファイルになる。
        /// 掃除しないとバージョンを上げるたびに 45MB 級の使われないファイルが %LOCALAPPDATA% に積み上がる。
        /// ただしこのフォルダは全プロジェクトで共有なので、ほかのバージョンは別のプロジェクト(Unity 2022 の Sentis と
        /// Unity 6 の Inference Engine など)が今も使っていることがある。無条件に消すと、行き来するたびに
        /// 互いのキャッシュを消し合って変換し直していた。使うたびに更新時刻を新しくし(<see cref="MarkUsed"/>)、
        /// <see cref="UnusedCacheLifetime"/> より長く使われていないバージョンだけを消す。
        /// 現行バージョンを読み込めた後にだけ呼ぶこと。失敗は無視する(掃除は best-effort で、
        /// 消せなくても AI マスク提案の動作には影響しない)。
        /// </summary>
        static void DeleteStaleCaches(string onnxPath, string keepPath) {
            try {
                string stem = Path.GetFileNameWithoutExtension(onnxPath);
                foreach (string f in Directory.GetFiles(CacheDir, stem + ".*.sentis")) {
                    // GetFiles の検索パターンは環境によって拡張子の前方一致まで返すことがあるため、
                    // 消す前に本当に .sentis かを明示的に確認する。
                    if (!f.EndsWith(".sentis", StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    if (string.Equals(f, keepPath, StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < UnusedCacheLifetime) {
                        continue;
                    }
                    try { File.Delete(f); } catch { /* 別インスタンスが読込中などは開かれたまま。次回の掃除で消せばよい */ }
                }
            } catch { /* CacheDir 不在・列挙失敗も無視 */ }
        }

        /// <summary>
        /// 前の変換の途中で Unity が落ちると、一時フォルダ(数十 MB の ONNX 入り)が Assets に残る。
        /// 名前が一時フォルダの形(接頭辞 + GUID 32 桁)で、中身がいろかのモデル(と .meta)だけのものに限って消す
        /// (ほかのファイルが入っていれば利用者のものとして触らない)。失敗しても変換は続ける。
        /// </summary>
        static void DeleteLeftoverTempDirs() {
            try {
                string prefix = Path.GetFileName(TempImportDirPrefix);
                foreach (string dir in Directory.GetDirectories(Application.dataPath, prefix + "*")) {
                    string name = Path.GetFileName(dir);
                    if (!IsTempDirName(name.Substring(prefix.Length))) {
                        continue;
                    }
                    if (Directory.GetDirectories(dir).Length > 0) {
                        continue;
                    }
                    bool onlyModels = true;
                    foreach (string f in Directory.GetFiles(dir)) {
                        onlyModels &= IsModelFileName(Path.GetFileName(f));
                    }
                    if (!onlyModels) {
                        continue;
                    }

                    string assetPath = "Assets/" + name;
                    if (AssetDatabase.IsValidFolder(assetPath)) {
                        AssetDatabase.DeleteAsset(assetPath);
                    } else {
                        Directory.Delete(dir, recursive: true);
                        if (File.Exists(dir + ".meta")) {
                            File.Delete(dir + ".meta");
                        }
                    }
                }
            } catch (Exception e) {
                IrocaLog.Warning(LogText.AiTempFolderNotDeleted(TempImportDirPrefix), e);
            }
        }

        static bool IsTempDirName(string guidPart) {
            if (guidPart.Length != 32) {
                return false;
            }
            foreach (char c in guidPart) {
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) {
                    return false;
                }
            }
            return true;
        }

        static bool IsModelFileName(string file) {
            foreach (string model in new[] { EncoderFileName, DecoderFileName }) {
                if (file == model || file == model + ".meta") {
                    return true;
                }
            }
            return false;
        }

        static Model ConvertViaAssetPipeline(string onnxPath, out string error) {
            error = null;
            DeleteLeftoverTempDirs();
            string tempDir = TempImportDirPrefix + Guid.NewGuid().ToString("N");
            string assetPath = tempDir + "/" + Path.GetFileName(onnxPath);
            bool createdTempDir = false;
            try {
                if (Directory.Exists(tempDir)) {
                    // GUID 衝突は現実には起きないが、起きたなら他人のフォルダなので触らない。
                    error = string.Format(Localization.AiErrTempDirCollisionFormat, tempDir);
                    return null;
                }
                Directory.CreateDirectory(tempDir);
                createdTempDir = true;
                File.Copy(onnxPath, assetPath, overwrite: true);
                AssetDatabase.ImportAsset(assetPath,
                    ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                var asset = AssetDatabase.LoadAssetAtPath<ModelAsset>(assetPath);
                if (asset == null) {
                    error = string.Format(Localization.AiErrOnnxImportFormat, onnxPath);
                    return null;
                }
                return ModelLoader.Load(asset);
            } finally {
                // 一時アセットは成功・失敗を問わず必ず消す(ユーザープロジェクトを汚さない)
                if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath) != null) {
                    AssetDatabase.DeleteAsset(assetPath);
                }
                // 自分が作ったフォルダのときだけ消す（既存フォルダを巻き込まない）
                if (createdTempDir && AssetDatabase.IsValidFolder(tempDir)) {
                    AssetDatabase.DeleteAsset(tempDir);
                }
            }
        }
    }
}
#endif
