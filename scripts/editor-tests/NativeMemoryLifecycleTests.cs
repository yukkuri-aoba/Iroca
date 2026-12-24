// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;

namespace Iroca.EditorTests {
    /// <summary>
    /// 手を止めたときの作業配列の縮小(<see cref="NativeMemoryLifecycle"/>。0.4.0 の計画の 2-2)。計算が全部終わってから
    /// しばらく次の計算が無ければ、作業配列のプールの空きを OS へ返す。その間に計算が始まれば返さない。
    /// 待つ時間はテストの間だけ短くする。
    /// </summary>
    public class NativeMemoryLifecycleTests {
        private int _savedIdleMs;

        [SetUp]
        public void SetUp() {
            _savedIdleMs = NativeMemoryLifecycle.IdleTrimMilliseconds;
            NativeMemoryLifecycle.IdleTrimMilliseconds = 500;
            PixelProcessor.ReleaseWorkBuffers();
            Assume.That(NativeMemoryLifecycle.RunningWork, Is.EqualTo(0), "ほかの計算が走っている");
        }

        [TearDown]
        public void TearDown() {
            NativeMemoryLifecycle.IdleTrimMilliseconds = _savedIdleMs;
            PixelProcessor.ReleaseWorkBuffers();
        }

        [Test]
        public void IdleTrim_ReleasesFreeWorkArraysAfterTheLastWorkEnds() {
            RunWorkThatLeavesAFreeBlock();
            Assert.Greater(WorkPools.Float.FreeBytes, 0, "テストの前提: 空きが残っている");
            Assert.IsTrue(WaitUntil(() => WorkPools.Float.FreeBytes == 0, 5000), "手を止めても空きが返らない");
        }

        [Test]
        public void IdleTrim_IsCancelledByNewWork() {
            RunWorkThatLeavesAFreeBlock();
            NativeMemoryLifecycle.WorkStarted();   // 待っている間に次の計算が始まる
            try {
                Thread.Sleep(NativeMemoryLifecycle.IdleTrimMilliseconds * 3);
                Assert.Greater(WorkPools.Float.FreeBytes, 0, "計算中なのに空きを返した");
            } finally {
                NativeMemoryLifecycle.WorkEnded();
            }
            Assert.IsTrue(WaitUntil(() => WorkPools.Float.FreeBytes == 0, 5000), "計算が終わった後も空きが返らない");
        }

        // 多くの計算がほぼ同時に終わっても、最後に予約した番号が今の番号と食い違わない(食い違うと、次の計算が終わるまで
        // 空きを返さない)。以前は番号を進めるのと予約に書くのがロックの外で分かれていて、先に番号を取ったスレッドが
        // 後から古い番号を書けた。この食い違いが起きる時間は短いので、スレッドを並べて何周も回し、周ごとに予約を確かめる。
        [Test]
        public void IdleTrim_StaysArmedWhenManyWorksEndTogether() {
            const int rounds = 300, threadCount = 8, perThread = 100;
            for (int round = 0; round < rounds; round++) {
                var threads = new Thread[threadCount];
                using (var go = new ManualResetEventSlim(false)) {
                    for (int i = 0; i < threadCount; i++) {
                        threads[i] = new Thread(() => {
                            go.Wait();
                            for (int k = 0; k < perThread; k++) {
                                NativeMemoryLifecycle.WorkStarted();
                                NativeMemoryLifecycle.WorkEnded();
                            }
                        });
                        threads[i].Start();
                    }
                    go.Set();
                    foreach (var t in threads) {
                        t.Join();
                    }
                }
                Assert.AreEqual(0, NativeMemoryLifecycle.RunningWork, $"周 {round}: 計算の数が 0 に戻らない");
                Assert.IsTrue(NativeMemoryLifecycle.IdleTrimArmed, $"周 {round}: 計算が全部終わったのに、縮小の予約が古い番号のまま");
            }
            // 予約が生きていれば、実際に空きが返る。
            RunWorkThatLeavesAFreeBlock();
            Assert.IsTrue(WaitUntil(() => WorkPools.Float.FreeBytes == 0, 5000), "多くの計算の後で空きが返らない");
        }

        // 手を止めて空きを返す時期に、プレビューの予備の出力(PreviewOutputBuffers に置いた 1 本。4K で 64MB)も手放す
        // (性能の候補 U19。以前は閉じるかテクスチャを替えるまで持ち続けた)。閉じた後は購読を外すので、もう呼ばれない。
        [Test]
        public void IdleTrim_ReleasesTheRetainedPreviewOutput() {
            var buffers = new PreviewOutputBuffers();
            NativePixels kept = null;
            try {
                kept = NativePixels.Allocate(8, 8);
                buffers.Retire(kept);
                Assert.AreEqual(1, kept.RefCount, "テストの前提: 控えが置いてある");
                RunWorkThatLeavesAFreeBlock();
                Assert.IsTrue(WaitUntil(() => kept.RefCount == 0, 5000), "手を止めても出力の控えを持ち続けた");
                Assert.IsNull(buffers.Take(8, 8), "手放した控えを渡した");
            } finally {
                buffers.Close();
            }
            // 閉じた後の縮小では、閉じた置き場は呼ばれない(呼ばれても空。購読が外れていることは source_checks が見る)。
            RunWorkThatLeavesAFreeBlock();
            Assert.IsTrue(WaitUntil(() => WorkPools.Float.FreeBytes == 0, 5000), "閉じた後の縮小が止まった");
        }

        // 作業配列を 1 本借りて返す計算(終わるとプールに空きが 1 本残る)。
        private static unsafe void RunWorkThatLeavesAFreeBlock() {
            NativeMemoryLifecycle.WorkStarted();
            try {
                float* p = WorkPools.Float.Rent(1 << 16);
                WorkPools.Float.Return(p);
            } finally {
                NativeMemoryLifecycle.WorkEnded();
            }
        }

        private static bool WaitUntil(System.Func<bool> done, int timeoutMs) {
            var sw = Stopwatch.StartNew();
            while (!done()) {
                if (sw.ElapsedMilliseconds > timeoutMs) {
                    return false;
                }
                Thread.Sleep(20);
            }
            return true;
        }
    }
}
