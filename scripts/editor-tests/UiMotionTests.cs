// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウの動きを重い仕事に邪魔させない目印(<see cref="UiMotion"/>)。終わりの知らせが来なくても切れること、計算の本数を
    /// 抑えた後で必ず元に戻すこと、デバッグの画面で決めた本数を触らないこと。動きの時計(<see cref="IrocaTween"/>)が、画面の 1 コマより
    /// 十分細かく進み、終わったら止まること。動きの間はエディタを眠らせず(<see cref="UiAwake"/>)、終わったらやめること。折りたたみが、中の行を
    /// つぶさずに開くこと。
    /// </summary>
    public class UiMotionTests {
        private int _override;

        [SetUp]
        public void SetUp() {
            _override = CoreParallelism.Override;
            CoreParallelism.Override = 0;
            WaitUntilReleased();
        }

        [TearDown]
        public void TearDown() {
            UiMotion.Ended();
            WaitUntilReleased();
            CoreParallelism.Override = _override;
        }

        // 前のテストの編集で抑えていることがある(最長でも 1 秒足らず)。
        private static void WaitUntilReleased() {
            for (int i = 0; i < 200 && UiMotion.Limiting; i++) {
                Thread.Sleep(10);
                UiMotion.ReleaseWhenOver();
            }
            Assert.IsFalse(UiMotion.Limiting, "抑えたままになっている");
        }

        [Test]
        public void Running_EndsByItself_WithoutBeingToldSo() {
            UiMotion.Started(0.03);
            Assert.IsTrue(UiMotion.Running);
            Thread.Sleep(60);
            Assert.IsFalse(UiMotion.Running, "終わりの知らせが来ないと、重い仕事が止まり続ける");
        }

        [Test]
        public void KeepResponsive_HalvesTheThreads_ThenGivesThemBack() {
            if (Environment.ProcessorCount < 8) {
                Assert.Ignore("コアが少ない PC では抑えない");
            }
            UiMotion.KeepResponsive(0.03);
            Assert.AreEqual(Environment.ProcessorCount / 2, CoreParallelism.Max());
            UiMotion.ReleaseWhenOver();
            Assert.AreEqual(Environment.ProcessorCount / 2, CoreParallelism.Max(), "まだ途中なのに戻した");
            Thread.Sleep(60);
            UiMotion.ReleaseWhenOver();
            Assert.AreEqual(CoreParallelism.Default, CoreParallelism.Max(), "元の本数に戻っていない");
        }

        [Test]
        public void KeepResponsive_LeavesTheThreadsChosenInTheDebugView() {
            CoreParallelism.Override = 3;
            UiMotion.KeepResponsive(0.01);
            Assert.AreEqual(3, CoreParallelism.Override);
            Thread.Sleep(30);
            UiMotion.ReleaseWhenOver();
            Assert.AreEqual(3, CoreParallelism.Override, "決めてあった本数を消した");
        }

        // 画面なしの batchmode(-nographics)では、ウィンドウを出す・閉じるたびに Unity が描く先が無いことを Console にエラーで出す。
        private static EditorWindow OpenHost() {
            var w = ScriptableObject.CreateInstance<EditorWindow>();
            IgnoreMissingScreen();
            w.Show();
            return w;
        }

        private static void CloseHost(EditorWindow w) {
            IgnoreMissingScreen();
            w.Close();
        }

        private static void IgnoreMissingScreen() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
        }

        // 動きを頼み、時計を 1ms ずつ進めて、進んだ時刻(ms)を返す。
        private static List<int> StepTimes(IrocaTween tween, float ms, int until, Action<float> step = null, Action done = null) {
            var times = new List<int>();
            int now = 0;
            tween.Run(ms, k => {
                times.Add(now);
                step?.Invoke(k);
            }, done);
            times.Clear();
            double start = EditorApplication.timeSinceStartup;
            for (; now <= until; now++) {
                IrocaTween.TickAt(start + now / 1000.0);
            }
            return times;
        }

        [Test]
        public void Tween_StepsSeveralTimesPerScreenFrame() {
            var w = OpenHost();
            try {
                bool ended = false;
                float last = -1f;
                var times = StepTimes(new IrocaTween(w.rootVisualElement), 180f, 400, k => {
                    Assert.GreaterOrEqual(k, last, "戻った");
                    last = k;
                }, () => ended = true);
                Assert.IsTrue(ended);
                Assert.AreEqual(1f, last);
                // 60Hz の 1 コマ(16.7ms)に 3 回は進む。10ms ごとだと 1 回と 2 回が混ざり、移動量が行き来する。
                for (int i = 1; i < times.Count; i++) {
                    Assert.LessOrEqual(times[i] - times[i - 1], 5, "進む間隔が粗い");
                    Assert.GreaterOrEqual(times[i] - times[i - 1], 4, "細かすぎる(描き直しが増えるだけ)");
                }
                Assert.LessOrEqual(times[times.Count - 1], 190, "長さが延びた");
                Assert.IsFalse(IrocaTween.Ticking, "終わったのに時計が回り続けている");
                Assert.IsFalse(UiMotion.Running);
            } finally {
                CloseHost(w);
            }
        }

        [Test]
        public void Tween_WaitsWhileOutOfTheWindow_ThenGoesOn() {
            var w = OpenHost();
            try {
                var e = new VisualElement();
                w.rootVisualElement.Add(e);
                float last = 0f;
                bool ended = false;
                var tween = new IrocaTween(e);
                tween.Run(180f, k => last = k, () => ended = true);
                double start = EditorApplication.timeSinceStartup;
                IrocaTween.TickAt(start);
                IrocaTween.TickAt(start + 0.03);
                float before = last;
                Assert.Greater(before, 0f);
                e.RemoveFromHierarchy();
                IrocaTween.TickAt(start + 0.1);
                Assert.IsFalse(IrocaTween.Ticking, "閉じたウィンドウの動きで、時計が回り続けている");
                Assert.AreEqual(before, last);
                w.rootVisualElement.Add(e);
                start = EditorApplication.timeSinceStartup;
                IrocaTween.TickAt(start);
                Assert.AreEqual(before, last, 0.001f, "戻ったときに飛んだ");
                for (int ms = 0; ms < 400; ms++) {
                    IrocaTween.TickAt(start + ms / 1000.0);
                }
                Assert.IsTrue(ended, "戻った後に終わらない");
            } finally {
                CloseHost(w);
            }
        }

        [Test]
        public void Tween_ThatThrows_StopsAlone() {
            var w = OpenHost();
            try {
                bool ended = false;
                double start = EditorApplication.timeSinceStartup;
                new IrocaTween(w.rootVisualElement).Run(180f, k => {
                    if (k > 0f) {
                        throw new InvalidOperationException("動きの失敗");
                    }
                });
                new IrocaTween(w.rootVisualElement).Run(180f, _ => { }, () => ended = true);
                LogAssert.Expect(LogType.Error, new Regex("動きの失敗"));
                for (int ms = 0; ms < 400; ms++) {
                    IrocaTween.TickAt(start + ms / 1000.0);
                }
                Assert.IsTrue(ended, "ほかの動きまで止まった");
                Assert.IsFalse(IrocaTween.Ticking);
            } finally {
                CloseHost(w);
            }
        }

        [Test]
        public void Tween_KeepsTheEditorAwake_OnlyUntilItEnds() {
            var w = OpenHost();
            try {
                var tween = new IrocaTween(w.rootVisualElement);
                tween.Run(180f, _ => { });
                Assert.IsTrue(UiAwake.Any, "入力が無いとエディタは 100ms ずつ眠り、動きが 1 秒に 10 コマになる");
                tween.Finish();
                Assert.IsFalse(UiAwake.Any, "終わったのに描き直し続けている");
            } finally {
                CloseHost(w);
            }
        }

        [Test]
        public void Awake_EndsByItself_AndWhenTheWindowIsGone() {
            var w = OpenHost();
            try {
                double now = EditorApplication.timeSinceStartup;
                UiAwake.Keep(w.rootVisualElement, 0.2);
                UiAwake.Keep(w.rootVisualElement, 0.05);
                UiAwake.TickAt(now + 0.15);
                Assert.IsTrue(UiAwake.Any, "短い頼みで、先の頼みが縮んだ");
                UiAwake.TickAt(now + 0.5);
                Assert.IsFalse(UiAwake.Any, "頼んだ長さを過ぎても描き直し続けている");

                var e = new VisualElement();
                w.rootVisualElement.Add(e);
                UiAwake.Keep(e, 10);
                e.RemoveFromHierarchy();
                UiAwake.TickAt(EditorApplication.timeSinceStartup);
                Assert.IsFalse(UiAwake.Any, "ウィンドウから外れた部品のために描き直し続けている");
                UiAwake.Keep(e, 10);
                Assert.IsFalse(UiAwake.Any);
            } finally {
                CloseHost(w);
            }
        }

        // 始まりだけ速い進み方だと、最初の 1 コマで大きく跳んで、残りは止まって見える。
        [Test]
        public void Even_NeverRunsMuchFasterThanTheAverage() {
            Assert.AreEqual(0f, IrocaTween.Even(0f));
            Assert.AreEqual(1f, IrocaTween.Even(1f), 1e-6f);
            for (int i = 1; i <= 100; i++) {
                float step = (IrocaTween.Even(i / 100f) - IrocaTween.Even((i - 1) / 100f)) * 100f;
                Assert.GreaterOrEqual(step, 0f, "戻った");
                Assert.LessOrEqual(step, 1.34f, "速すぎるコマがある");
            }
        }

        // 並べ直しをその場で済ませる(画面なしの batchmode では、描き直しが来ない)。
        private static void Arrange(VisualElement root) {
            var panel = root.panel;
            panel.GetType().GetMethod("ValidateLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(panel, null);
        }

        [Test]
        public void Fold_KeepsItsRowsAtFullHeight_AndRestoresThem() {
            var w = OpenHost();
            try {
                var foldout = IrocaParts.DressFoldout(new Foldout { value = false });
                var rows = new List<VisualElement>();
                for (int i = 0; i < 3; i++) {
                    var row = new VisualElement();
                    row.style.height = 20f;
                    rows.Add(row);
                    foldout.Add(row);
                }
                rows[2].style.opacity = 0.5f;   // 使えない行のように、もともと薄い
                // 画面なしのウィンドウは高さが 0 で、そのまま置くと縮められる。
                var space = new VisualElement();
                (space.style.width, space.style.height, space.style.flexShrink) = (300f, 400f, 0f);
                space.Add(foldout);
                w.rootVisualElement.Add(space);
                Arrange(w.rootVisualElement);
                var content = foldout.contentContainer;
                var clip = content.parent;

                foreach (bool open in new[] { true, false }) {
                    foldout.value = open;
                    double start = EditorApplication.timeSinceStartup;
                    bool sawFaded = false, between = false;
                    float last = open ? 0f : 60f;
                    for (int ms = 0; ms < 500; ms += 5) {
                        IrocaTween.TickAt(start + ms / 1000.0);
                        Arrange(w.rootVisualElement);
                        if (!IrocaTween.Ticking) {
                            break;
                        }
                        Assert.AreEqual(60f, content.layout.height, 0.01f, "開き切るまで、中の行がつぶれている");
                        float h = clip.layout.height;
                        Assert.IsTrue(open ? h >= last - 0.01f : h <= last + 0.01f, "行きつ戻りつした");
                        last = h;
                        between |= h > 1f && h < 59f;
                        sawFaded |= rows[1].resolvedStyle.opacity < 0.9f;
                        Assert.LessOrEqual(rows[2].resolvedStyle.opacity, 0.5f, "もともと薄い行が、動きの間だけ濃くなった");
                    }
                    Assert.IsFalse(IrocaTween.Ticking, "終わらない");
                    Assert.IsTrue(between, "途中の高さが出ていない");
                    Assert.IsTrue(sawFaded, "端を横切る行が薄くならない");
                    Assert.AreEqual(open ? DisplayStyle.Flex : DisplayStyle.None, content.style.display.value);
                    Assert.AreEqual(open ? 60f : 0f, clip.layout.height, 0.01f);
                    Assert.AreEqual(StyleKeyword.Null, rows[0].style.opacity.keyword, "濃さの指定が残った");
                    Assert.AreEqual(0.5f, rows[2].style.opacity.value, "元の濃さへ戻っていない");
                }
            } finally {
                CloseHost(w);
            }
        }
    }
}
