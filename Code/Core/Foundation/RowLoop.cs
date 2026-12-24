// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    /// <summary>
    /// 行(や、重さのそろわない小さな仕事)の並列のループ。使い方と見え方は <see cref="Parallel.For(int, int, ParallelOptions, Action{int})"/> と同じで、
    /// 操作中の小さな画像(512 行。1 つの段が 0.2〜3ms)で遅れにくい。違いは 2 つ(数字は Unity 2022.3 の Mono・16 論理コア)。
    /// <list type="bullet">
    /// <item>行を区間に分けて渡さず、手の空いたスレッドが次の数行を自分で取りに行く。Parallel.For では、終わりぎわに、重い行の固まりや遅い
    ///   コア(省電力のコア)を持ったスレッドをほかの全部が待ち、許容範囲のドラッグで働いていたのは 14 スレッドの半分ほどだった。</item>
    /// <item>スレッドプールへは仕事をそのまま積む。Parallel.For は 1 回ごとに 20〜40µs と 3.5KB の割り当てが要り、1 コマに 40〜100 回回すと、
    ///   積もった割り当てで約 1 秒ごとに GC がコマを止めていた。</item>
    /// </list>
    /// 手伝い終えたスレッドをその場で次のループまで待たせる作りも試した(2026-12-24)。0・50・200µs で差は無く、1000µs では遅くなったので入れていない。
    /// 呼んだスレッドは必ず自分でも行を取り、待つのは「すでに中に入った手伝い」だけなので、スレッドプールが空いていなくても進む。
    /// 取り消しは OperationCanceledException、body の例外は AggregateException で出る(Parallel.For と同じ)。
    /// 行を配る順は決まらないので、body は行の順にもスレッドの分け方にも依らないこと(Parallel.For と同じ)。
    /// </summary>
    internal static class RowLoop {
        // 1 回に取る行の数 = 行の数 / (スレッドの数 × これ)、下限 1。終わりぎわに待つのは、1 スレッドの受け持ちのこの分の 1 まで。
        private const int GrabsPerWorker = 32;
        private static readonly WaitCallback s_help = state => ((Loop)state).Join();

        internal static void For(int from, int to, ParallelOptions po, Action<int> body) =>
            For<object>(from, to, po, null, (y, none) => {
                body(y);
                return none;
            }, null);

        /// <summary>スレッドごとの持ち物 T を使う版。init はスレッドが最初の行を取る前、done は最後の行の後(例外・取り消しのときも)に呼ぶ。どちらも null 可。</summary>
        internal static void For<T>(int from, int to, ParallelOptions po, Func<T> init, Func<int, T, T> body, Action<T> done) {
            CancellationToken ct = po.CancellationToken;
            ct.ThrowIfCancellationRequested();
            int count = to - from;
            if (count <= 0) {
                return;
            }
            int workers = Math.Min(po.MaxDegreeOfParallelism > 0 ? po.MaxDegreeOfParallelism : Environment.ProcessorCount, count);
            var loop = new Loop<T>(from, count, workers, ct, init, body, done);
            for (int k = 1; k < workers; k++) {
                ThreadPool.UnsafeQueueUserWorkItem(s_help, loop);
            }
            loop.Work();
            loop.WaitForHelpers();
            loop.ThrowIfFailed();
            ct.ThrowIfCancellationRequested();
        }

        // ── 1 回のループ ──

        private abstract class Loop {
            private readonly int _count;
            private readonly int _grab;
            private readonly CancellationToken _ct;
            private int _taken;         // 配った行の数。_count を超えても、超えるのはスレッドの数 × _grab までなので桁はあふれない
            private int _inside;        // 中にいる手伝いの数
            private int _closed;        // 1 = 呼んだスレッドが行を取り終えた(もう誰も入れない)
            private List<Exception> _errors;

            protected Loop(int count, int workers, CancellationToken ct) {
                _count = count;
                _grab = Math.Max(1, count / (workers * GrabsPerWorker));
                _ct = ct;
            }

            /// <summary>手伝いとして入って行を取る。もう閉じていれば何もしない。</summary>
            internal void Join() {
                // 先に入ったと数えてから、閉じたかを見る。呼んだスレッドは閉じてから数を見るので、どちらかが必ず相手に気付く。
                Interlocked.Increment(ref _inside);
                try {
                    if (Volatile.Read(ref _closed) == 0) {
                        Work();
                    }
                } finally {
                    if (Interlocked.Decrement(ref _inside) == 0 && Volatile.Read(ref _closed) != 0) {
                        lock (this) {
                            Monitor.PulseAll(this);
                        }
                    }
                }
            }

            /// <summary>行が無くなるまで取って回す(例外は覚えておき、ほかのスレッドも止める)。</summary>
            internal void Work() {
                if (Volatile.Read(ref _taken) >= _count) {
                    return;         // 遅れて来た。持ち物を作るまでもない
                }
                try {
                    Rows();
                } catch (Exception e) {
                    lock (this) {
                        (_errors ??= new List<Exception>()).Add(e);
                    }
                    Volatile.Write(ref _taken, _count);
                }
            }

            protected abstract void Rows();

            /// <summary>次に回す行 [first, end)(0 から数えた番号)を取る。無ければ偽。</summary>
            protected bool Grab(out int first, out int end) {
                first = end = 0;
                if (_ct.IsCancellationRequested || Volatile.Read(ref _taken) >= _count) {
                    return false;
                }
                first = Interlocked.Add(ref _taken, _grab) - _grab;
                end = Math.Min(_count, first + _grab);
                return first < _count;
            }

            /// <summary>もう誰も入れなくして、中にいる手伝いが出るのを待つ。たいていはすぐなので少し回って待ち、長ければ眠る。</summary>
            internal void WaitForHelpers() {
                Interlocked.Exchange(ref _closed, 1);
                for (int k = 0; k < 200 && Volatile.Read(ref _inside) != 0; k++) {
                    Thread.SpinWait(20);
                }
                if (Volatile.Read(ref _inside) != 0) {
                    lock (this) {
                        while (Volatile.Read(ref _inside) != 0) {
                            Monitor.Wait(this);
                        }
                    }
                }
            }

            internal void ThrowIfFailed() {
                if (_errors == null) {
                    return;
                }
                if (_ct.IsCancellationRequested && _errors.TrueForAll(e => e is OperationCanceledException)) {
                    _ct.ThrowIfCancellationRequested();
                }
                throw new AggregateException(_errors);
            }
        }

        private sealed class Loop<T> : Loop {
            private readonly int _from;
            private readonly Func<T> _init;
            private readonly Func<int, T, T> _body;
            private readonly Action<T> _done;

            internal Loop(int from, int count, int workers, CancellationToken ct, Func<T> init, Func<int, T, T> body, Action<T> done)
                : base(count, workers, ct) {
                _from = from;
                _init = init;
                _body = body;
                _done = done;
            }

            protected override void Rows() {
                T local = _init != null ? _init() : default;
                try {
                    while (Grab(out int first, out int end)) {
                        for (int k = first; k < end; k++) {
                            local = _body(_from + k, local);
                        }
                    }
                } finally {
                    _done?.Invoke(local);
                }
            }
        }
    }
}
