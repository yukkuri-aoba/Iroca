// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace Iroca {
    /// <summary>
    /// 自動保存のファイルの書き込みを、メインスレッドの外で、頼んだ順に 1 つずつ行う列。
    ///
    /// 壊れないように書く(<see cref="AtomicFile"/>)と、ディスクへ書き切るまで待つので、数 KB でも 1 回に 10〜60 ミリ秒かかる。
    /// 自動保存は最後の編集の 2 秒後 = 次の操作を始めるころに来るので、メインスレッドで待つと、ウィンドウの動きがときどき引っかかる。
    ///
    /// 同じファイルを読む・書く・消す側は、先に <see cref="Finish"/> で頼んである書き込みを終わらせる(<see cref="SessionFileStore"/>・
    /// <see cref="MaskFileStore"/> の入口が呼ぶ)。閉じる・テクスチャを替えるときの保存もそこを通るので、古い中身が後から上書きしない。
    /// </summary>
    internal static class SaveQueue {
        private sealed class Item {
            public Func<bool> write;
            public Action<bool> done;
            public Task task;
            public bool ok;
            public volatile bool finished;
        }

        // メインスレッドだけで触る。
        private static readonly Queue<Item> Pending = new Queue<Item>();
        private static Task s_last = Task.CompletedTask;
        private static int s_mainThreadId;

        [InitializeOnLoadMethod]
        private static void Install() {
            s_mainThreadId = Thread.CurrentThread.ManagedThreadId;
            AssemblyReloadEvents.beforeAssemblyReload -= Finish;
            AssemblyReloadEvents.beforeAssemblyReload += Finish;
            EditorApplication.quitting -= Finish;
            EditorApplication.quitting += Finish;
        }

        /// <summary>まだ終わっていない書き込みがあるか。</summary>
        internal static bool Busy => Pending.Count > 0;

        /// <summary>
        /// 書き込みを列の最後に足す(メインスレッドから呼ぶ)。<paramref name="write"/> は別のスレッドで動くので、Unity の
        /// オブジェクトや編集中の値を読まない(呼ぶ側が先に写し取っておく)。書けたかを <paramref name="done"/> にメインスレッドで渡す。
        /// </summary>
        internal static void Run(Func<bool> write, Action<bool> done) {
            var item = new Item { write = write, done = done };
            Pending.Enqueue(item);
            item.task = s_last = s_last.ContinueWith(_ => {
                try { item.ok = item.write(); } catch (Exception e) { IrocaLog.Unexpected(e); }
                item.finished = true;
                PreviewJobMainThread.Post(ReportFinished);
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// 頼んである書き込みが全部終わるまで待ち、結果を知らせる。メインスレッドの外(列の書き込みの中)から呼んだら何もしない。
        /// </summary>
        internal static void Finish() {
            if (Thread.CurrentThread.ManagedThreadId != s_mainThreadId) {
                return;
            }
            while (Pending.Count > 0) {
                var item = Pending.Dequeue();
                item.task.Wait();
                item.done?.Invoke(item.ok);
            }
        }

        private static void ReportFinished() {
            while (Pending.Count > 0 && Pending.Peek().finished) {
                var item = Pending.Dequeue();
                item.done?.Invoke(item.ok);
            }
        }
    }
}
