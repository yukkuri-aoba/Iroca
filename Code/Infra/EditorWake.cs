// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace Iroca {
    /// <summary>
    /// 眠っているエディタを起こして、<c>EditorApplication.update</c> をすぐ 1 回来させる。
    /// Unity のエディタは、入力も描き直しも無いと次の更新まで約 100ms 眠る(前面にあっても、Interaction Mode が No Throttling でも)。
    /// マウスを止めて待っていると、裏の計算や AI の推論が終わっても、気づくのが段ごとに最大 0.1 秒遅れる。
    /// 結果が届いた所・次の更新で続きをする所から呼ぶ。描き直しを頼み続けて起こしておく(<c>UiAwake</c>)のと違い、待っている間は眠ったままでよい。
    /// </summary>
    internal static class EditorWake {
        // Unity の内部の関数(どのスレッドからでも呼べる印が付いている。2022.3 と 6000.0 で確かめた)。無い版では、これまでどおり
        // 眠りから覚めるのを待つだけになる。
        private static readonly Action Signal = FindSignal();

        // After の予約(Stopwatch の時刻)。早い順に 1 つずつ起こす。後から来た近い予約が、先に入れた遠い予約を消さないように全部持つ。
        // 予約 1 つにつき更新が 1 回増えるので、更新のたびに次を入れる見回りは Beat を通す(そのまま呼ぶと、別の理由で来た更新の数だけ
        // 予約が増え続け、休みなく回る)。
        private static readonly object Gate = new object();
        private static readonly SortedSet<long> Dues = new SortedSet<long>();
        private static Timer s_timer;
        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        /// <summary>起こせる Unity か。</summary>
        internal static bool Supported => Signal != null;

        /// <summary>予約の数と、いちばん早い予約までの秒数(テスト用)。</summary>
        internal static (int count, double nextIn) DuesForTests {
            get {
                lock (Gate) {
                    return (Dues.Count, Dues.Count > 0
                        ? (Dues.Min - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency
                        : double.PositiveInfinity);
                }
            }
        }

        private static Action FindSignal() {
            try {
                var method = typeof(EditorApplication).GetMethod("SignalTick",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                return method == null ? null : (Action)Delegate.CreateDelegate(typeof(Action), method, false);
            } catch (Exception) {
                return null;
            }
        }

        /// <summary>すぐ起こす。どのスレッドからでも呼べる。</summary>
        public static void Now() => Signal?.Invoke();

        /// <summary><paramref name="seconds"/> 秒後に 1 回起こす(描き直しの予約など)。どのスレッドからでも呼べる。</summary>
        public static void After(double seconds) {
            if (Signal == null) {
                return;
            }
            if (seconds <= 0) {
                Now();
                return;
            }
            // 1 ミリ秒の余裕を足す。早く起きると、呼んだ側の時刻の判定がまだ通らず、そのまま眠り直す。
            long due = Stopwatch.GetTimestamp() + (long)((seconds * 1000.0 + 1.0) * TicksPerMs);
            lock (Gate) {
                if (Dues.Add(due) && Dues.Min == due) {
                    SetTimer();
                }
            }
        }

        /// <summary><paramref name="task"/> が終わったら(失敗・取り消しでも)起こす。終わったかを更新のたびに見ている待ちに付ける。</summary>
        public static void When(Task task) {
            if (Signal != null) {
                task.ContinueWith(_ => Now(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        /// <summary>
        /// 更新のたびに見に行く待ちの、一定の間隔の予約。何度 <see cref="Next"/> を呼んでも、鳴る前の予約は 1 つだけ。
        /// </summary>
        internal struct Beat {
            private long _next;

            /// <summary>前の予約の時刻を過ぎていれば、<paramref name="seconds"/> 秒後に起きる予約を入れる。</summary>
            public void Next(double seconds) {
                long now = Stopwatch.GetTimestamp();
                if (now < _next) {
                    return;
                }
                _next = now + (long)(seconds * 1000.0 * TicksPerMs);
                After(seconds);
            }
        }

        // KeepTicking の終わりの時刻(EditorApplication.timeSinceStartup)と、その間の更新の間隔(秒)。
        private static double s_tickUntil;
        private static Beat s_tickBeat;
        private const double TickSeconds = 0.004;

        /// <summary>
        /// これから <paramref name="seconds"/> 秒の間、更新を続けて来させる(操作が続いている間に使う)。描き直しは頼まないので、
        /// 何も変わっていなければ描かない。メインスレッドで呼ぶ。
        /// </summary>
        public static void KeepTicking(double seconds) {
            s_tickUntil = Math.Max(s_tickUntil, EditorApplication.timeSinceStartup + seconds);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            s_tickBeat.Next(TickSeconds);
        }

        private static void Tick() {
            if (EditorApplication.timeSinceStartup >= s_tickUntil) {
                EditorApplication.update -= Tick;
            } else {
                s_tickBeat.Next(TickSeconds);
            }
        }

        // いちばん早い予約に時計を合わせる(Gate の中で呼ぶ)。
        private static void SetTimer() {
            if (Dues.Count == 0) {
                return;
            }
            double wait = Math.Max(0.0, (Dues.Min - Stopwatch.GetTimestamp()) / TicksPerMs);
            long ms = (long)Math.Min(Math.Ceiling(wait), int.MaxValue);
            if (s_timer == null) {
                s_timer = new Timer(_ => Ring(), null, ms, Timeout.Infinite);
            } else {
                s_timer.Change(ms, Timeout.Infinite);
            }
        }

        private static void Ring() {
            lock (Gate) {
                long now = Stopwatch.GetTimestamp();
                while (Dues.Count > 0 && Dues.Min <= now) {
                    Dues.Remove(Dues.Min);
                }
                SetTimer();
            }
            Now();
        }
    }
}
