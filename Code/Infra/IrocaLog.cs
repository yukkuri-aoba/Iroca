// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// いろかが Console へ出すログの、ただ 1 つの出口（scripts/source_checks/test_log_single_outlet.py が守る）。
    ///
    /// ふだんは利用者が読む文だけを出す: 呼び手が渡す文（<see cref="LogText"/>・<see cref="Localization"/>）と、
    /// 例外があれば原因の 1 行。情報と警告はスタックトレースを付けない。「開発者向けの設定を表示」か
    /// デバッグモードがオンのとき（<see cref="Verbose"/>）は、例外の全文とスタックトレースも出し、
    /// <see cref="Detail"/> の内部の記録も出す。
    ///
    /// エラーは不具合の報告に要るので、ふだんでも 1 行目の文の後ろに例外の全文を残す。
    ///
    /// どのスレッドから呼んでもよい。
    /// </summary>
    [InitializeOnLoad]
    internal static class IrocaLog {
        private const string Prefix = "[Iroca] ";

        private static readonly int s_mainThreadId;
        private static volatile bool s_verbose;

        // InitializeOnLoadMethod は、再読み込みで戻るウィンドウの OnEnable(保存してあるマスクを読む)より後に呼ばれうるので、
        // 静的コンストラクタで差し込む。
        static IrocaLog() {
            s_mainThreadId = Thread.CurrentThread.ManagedThreadId;
            s_verbose = ReadVerbose();
            // 表示言語の設定は EditorPrefs にあるので、別のスレッドから文を作る前にメインスレッドで読んでおく。
            _ = Localization.IsJapanese;
            CoreLog.MaskDecodeFailed = e => Warning(LogText.MaskUnreadable, e);
        }

        /// <summary>詳しいログを出すか。EditorPrefs はメインスレッドだけで読み、別のスレッドでは最後に読んだ値を使う。</summary>
        internal static bool Verbose {
            get {
                if (Thread.CurrentThread.ManagedThreadId == s_mainThreadId) {
                    s_verbose = ReadVerbose();
                }
                return s_verbose;
            }
        }

        // テスト（batchmode）には持ち込まない。EditorPrefs は PC の全プロジェクトで共有で、ログの文が PC ごとに変わると
        // テストが文を比べられない。
        private static bool ReadVerbose() => !Application.isBatchMode
            && (EditorPrefs.GetBool(IrocaPrefs.ShowDeveloperSettings, false)
                || EditorPrefs.GetBool(IrocaPrefs.DebugMasterEnabled, false));

        /// <summary>利用者に知らせること（保存した・引き継いだなど）。</summary>
        public static void Info(string message, UnityEngine.Object context = null)
            => Write(LogType.Log, message, null, context);

        /// <summary>利用者が気に掛けた方がよいこと（読めなかった・保存できなかったなど）。</summary>
        public static void Warning(string message, Exception cause = null, UnityEngine.Object context = null)
            => Write(LogType.Warning, message, cause, context);

        /// <summary>頼まれた操作ができなかったこと（書き出し・自動調整の失敗など）。</summary>
        public static void Error(string message, Exception cause = null, UnityEngine.Object context = null)
            => Write(LogType.Error, message, cause, context);

        /// <summary>
        /// 想定していない例外（不具合）。報告に要るので、ふだんでも例外の全文を付ける。1 行目は利用者が読む文にする。
        /// </summary>
        public static void Unexpected(Exception e, UnityEngine.Object context = null)
            => Emit(LogType.Error, LogOption.NoStacktrace, Prefix + LogText.Unexpected + "\n" + e, context);

        /// <summary>
        /// 開発者だけが要る内部の記録（自動で立て直せた失敗・片付けの失敗など）。詳しいログがオンのときだけ出す。
        /// </summary>
        public static void Detail(string message, Exception cause = null, UnityEngine.Object context = null) {
            if (!Verbose) {
                return;
            }
            Emit(LogType.Log, LogOption.None, Prefix + message + (cause == null ? "" : "\n" + cause), context);
        }

        /// <summary>
        /// 呼び手が出すかどうかを決めた記録（AI の段ごとの計測・自動化の結果など）。文はそのまま出す。
        /// <paramref name="tag"/> は接頭辞に続ける札（[Iroca][tag]）。
        /// </summary>
        public static void Tagged(string tag, string message)
            => Emit(LogType.Log, Verbose ? LogOption.None : LogOption.NoStacktrace, "[Iroca][" + tag + "] " + message, null);

        private static void Write(LogType type, string message, Exception cause, UnityEngine.Object context) {
            bool verbose = Verbose;
            string text = Prefix + message;
            if (cause != null) {
                text += LogText.Cause(cause.GetBaseException().Message);
                // 1 行目は利用者が読む文のまま、全文は後ろの行(Console では下の詳細の欄)に置く。
                if (verbose || type == LogType.Error) {
                    text += "\n" + cause;
                }
            }
            // エラーは、どこで起きたかを不具合の報告に使うので、スタックトレースを残す。
            var option = verbose || type == LogType.Error ? LogOption.None : LogOption.NoStacktrace;
            Emit(type, option, text, context);
        }

        private static void Emit(LogType type, LogOption option, string text, UnityEngine.Object context)
            => Debug.LogFormat(type, option, context, "{0}", text);
    }
}
