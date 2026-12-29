// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Iroca.EditorTests {
    /// <summary>
    /// 眠っているエディタを起こす部品(<see cref="EditorWake"/>)。Unity の内部の関数を名前で引くので、Unity の版が変わって無くなったら
    /// ここで気づく(無くても動くが、マウスを止めて待つときの待ち時間が元へ戻る)。
    /// </summary>
    public sealed class EditorWakeTests {
        [Test]
        public void ThisUnity_CanBeWoken() {
            Assert.IsTrue(EditorWake.Supported, "EditorApplication.SignalTick が見つからない。眠りから覚ます別の口を探す");
        }

        [Test]
        public void CallsFromAnyThread_DoNotThrow() {
            Assert.DoesNotThrow(EditorWake.Now);
            Assert.DoesNotThrow(() => EditorWake.After(0));
            Assert.DoesNotThrow(() => EditorWake.After(0.01));
            Assert.DoesNotThrow(() => Task.Run(() => {
                EditorWake.Now();
                EditorWake.After(0.005);
            }).Wait());
        }

        // 終わりを待っている側へ、失敗や取り消しでも起こす合図が行く(行かないと、失敗に気づくのだけが遅れる)。
        [Test]
        public void When_AcceptsFailedTask() {
            var failed = Task.FromException(new InvalidOperationException("test"));
            Assert.DoesNotThrow(() => EditorWake.When(failed));
            Assert.IsNotNull(failed.Exception);   // 見なかった例外として後で投げ直されないようにする
        }

        // 後から来た近い予約が、先に入れた遠い予約を消さない(消すと、手を止めた後の確定が始まるのが最大 0.1 秒遅れる)。
        [Test]
        public void After_KeepsBothTheNearAndTheFar() {
            int before = EditorWake.DuesForTests.count;
            EditorWake.After(5);
            EditorWake.After(1);
            var (count, nextIn) = EditorWake.DuesForTests;
            Assert.AreEqual(before + 2, count);
            Assert.Less(nextIn, 2.0);
        }

        // 更新のたびに次を入れる見回りは、マウスや描き直しで余分に更新が来ても、予約を増やさない(増えると、休みなく回り続ける)。
        [Test]
        public void Beat_KeepsOneReservation_HoweverOftenItIsAsked() {
            var beat = new EditorWake.Beat();
            int before = EditorWake.DuesForTests.count;
            for (int i = 0; i < 100; i++) {
                beat.Next(3);
            }
            Assert.AreEqual(before + 1, EditorWake.DuesForTests.count);
        }
    }
}
