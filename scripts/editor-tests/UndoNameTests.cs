// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// Undo の名前(Edit メニューの「元に戻す」に出る)が、言語の設定どおりの <see cref="Localization"/> の文言になること。
    /// 以前は文書の操作(<see cref="EditingSession"/>)と登録が英語の直書きで、ウィンドウの側だけが Localization を通していた。
    /// </summary>
    public class UndoNameTests {
        private LanguageMode _languageBefore;
        private IrocaEditingDocument _host;
        private EditingSession _editing;

        [SetUp]
        public void SetUp() {
            _languageBefore = Localization.CurrentLanguage;
            _host = ScriptableObject.CreateInstance<IrocaEditingDocument>();
            _editing = new EditingSession(_host);
            Undo.ClearUndo(_host);
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
            Undo.ClearUndo(_host);
            _editing.Masks.Clear();
            _editing.MaskHistory.Clear();
            Object.DestroyImmediate(_host);
        }

        // 操作 1 回を新しいグループで行い、そのグループの名前を返す(グループの名前は最初に記録した操作の名前)。
        // RecordObject の記録は変化を確かめるまで溜まっているので、名前を読む前に流す(流さないと前のグループの名前が出る)。
        private static string GroupNameOf(System.Action op) {
            Undo.IncrementCurrentGroup();
            op();
            Undo.FlushUndoRecordObjects();
            string name = Undo.GetCurrentGroupName();
            Undo.IncrementCurrentGroup();
            return name;
        }

        [TestCase(LanguageMode.Japanese)]
        [TestCase(LanguageMode.English)]
        public void SessionOperations_UseLocalizedNames(LanguageMode language) {
            Localization.CurrentLanguage = language;
            Assert.AreEqual(Localization.UndoAddZone, GroupNameOf(() => _editing.AddZone()));
            var zone = _host.session.zones[0];
            Assert.AreEqual(Localization.UndoSampleColor,
                GroupNameOf(() => _editing.ApplySample(zone, new Color(0.2f, 0.4f, 0.6f, 1f), new Vector2(0.5f, 0.5f))));
            Assert.AreEqual(Localization.UndoResetZoneTuning, GroupNameOf(() => _editing.ResetZoneTuning(zone)));
            Assert.AreEqual(Localization.UndoRemoveZone, GroupNameOf(() => _editing.RemoveZoneAt(0)));
        }

        [Test]
        public void UndoNames_FollowLanguageAndCarryProductName() {
            Localization.CurrentLanguage = LanguageMode.Japanese;
            string ja = Localization.UndoAddZone;
            Localization.CurrentLanguage = LanguageMode.English;
            string en = Localization.UndoAddZone;
            Assert.AreNotEqual(ja, en, "言語を切り替えても Undo の名前が変わらない");
            StringAssert.StartsWith("いろか: ", ja);
            StringAssert.StartsWith("Iroca: ", en);
        }
    }
}
