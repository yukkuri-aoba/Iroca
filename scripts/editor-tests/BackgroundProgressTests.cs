// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;

namespace Iroca.EditorTests {
    /// <summary>
    /// 背景の処理を Unity の Background Tasks のウィンドウに出す項目(<see cref="BackgroundProgress"/>)が、終わり・取り消し・後始末の
    /// どの経路でも残らないこと(残ると Unity の右下で回り続ける)。
    /// Progress の項目は、Start・Report・Remove の結果がエディタの次の更新で一覧(EnumerateItems)に写るので、コマを挟んで見る。
    /// 書き出しの経路(終わり・再読み込みの前の取り消し・ウィンドウを閉じる)は WindowOutputParityTests が見る。
    /// </summary>
    public class BackgroundProgressTests {
        private const string Name = "Iroca test: background progress";
        private const int SyncFrames = 3;

        private static Progress.Item Find(string name) => Progress.EnumerateItems().FirstOrDefault(i => i.name == name);

        private static IEnumerator Frames() {
            for (int i = 0; i < SyncFrames; i++) {
                yield return null;
            }
        }

        [TearDown]
        public void TearDown() {
            // 失敗したテストが残した項目を消す(次のテストと Unity の右下に残さない)。
            foreach (var item in Progress.EnumerateItems().Where(i => i.name == Name).ToArray()) {
                Progress.Remove(item.id);
            }
        }

        [UnityTest]
        public IEnumerator Item_FollowsProgressAndIsRemovedWhenWorkStops() {
            int liveBefore = BackgroundProgress.LiveCount;
            bool running = true;
            float value = 0.25f;
            var task = BackgroundProgress.Track(Name, "desc", () => value, () => running, null);
            Assert.AreEqual(liveBefore + 1, BackgroundProgress.LiveCount);
            yield return Frames();
            var item = Find(Name);
            Assert.IsNotNull(item, "項目が出ていない");
            Assert.AreEqual(0.25f, item.progress, 1e-3f, "進みが写っていない");
            Assert.IsFalse(item.cancellable, "取り消せない処理に取り消しが付いた");

            value = 0.75f;
            yield return Frames();   // エディタの更新が BackgroundProgress.TickAll を回す
            Assert.AreEqual(0.75f, Find(Name).progress, 1e-3f, "進みが更新されない");

            running = false;
            yield return Frames();
            Assert.IsNull(Find(Name), "処理が止まったのに項目が残った");
            Assert.AreEqual(liveBefore, BackgroundProgress.LiveCount);
            Assert.AreEqual(-1, task.Id);
        }

        [UnityTest]
        public IEnumerator Cancel_FromBackgroundTasks_CallsTheCancelEntryAndRemovesTheItem() {
            bool running = true;
            int cancelled = 0;
            var task = BackgroundProgress.Track(Name, null, null, () => running, () => {
                cancelled++;
                running = false;
            });
            yield return Frames();
            var item = Find(Name);
            Assert.IsNotNull(item, "項目が出ていない");
            Assert.IsTrue(item.cancellable, "取り消しの入口が付いていない");
            Progress.Cancel(task.Id);
            Assert.AreEqual(1, cancelled, "取り消しの入口が呼ばれない");
            yield return Frames();
            Assert.IsNull(Find(Name), "取り消した後に項目が残った");
        }

        [UnityTest]
        public IEnumerator Dispose_RemovesTheItemAndTwiceIsHarmless() {
            int liveBefore = BackgroundProgress.LiveCount;
            var task = BackgroundProgress.Track(Name, null, () => 0f, () => true, null);
            yield return Frames();
            Assert.IsNotNull(Find(Name), "項目が出ていない");
            task.Dispose();
            Assert.AreEqual(liveBefore, BackgroundProgress.LiveCount);
            Assert.DoesNotThrow(() => task.Dispose());
            yield return Frames();
            Assert.IsNull(Find(Name), "消した項目が残った");
        }
    }
}
