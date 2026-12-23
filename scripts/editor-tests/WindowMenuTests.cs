// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// いろかウィンドウのタブの「⋮」メニュー(<see cref="IHasCustomMenu"/>)に、Preferences の「いろか」の頁を開く項目があること
    /// (Editor Design System の設定のパターン。dev_safe の docs/unity_best_practices_2026-12-10.md の 2.8)。
    /// 頁を実際に開くのは Preferences のウィンドウを出すので、ここでは項目が開く関数につながっていることまでを見る。
    /// </summary>
    public class WindowMenuTests {
        private LanguageMode _languageBefore;
        private IrocaWindow _win;

        [SetUp]
        public void SetUp() {
            _languageBefore = Localization.CurrentLanguage;
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
        }

        // GenericMenu は項目を読む公開の API を持たないので、中の一覧(m_MenuItems の content と func)を読む。
        // Unity のバージョンで中の作りが変わったら、項目の数だけを見る。
        private static List<(string text, string method)> Items(GenericMenu menu) {
            var result = new List<(string, string)>();
            var field = typeof(GenericMenu).GetField("m_MenuItems", BindingFlags.Instance | BindingFlags.NonPublic);
            if (!(field?.GetValue(menu) is IList list)) {
                return null;
            }
            foreach (var item in list) {
                var t = item.GetType();
                var content = t.GetField("content")?.GetValue(item) as GUIContent;
                var func = t.GetField("func")?.GetValue(item) as GenericMenu.MenuFunction;
                result.Add((content?.text, func?.Method.Name));
            }
            return result;
        }

        [TestCase(LanguageMode.Japanese)]
        [TestCase(LanguageMode.English)]
        public void MoreMenu_HasPreferencesItem(LanguageMode language) {
            Localization.CurrentLanguage = language;
            var menu = new GenericMenu();
            ((IHasCustomMenu)_win).AddItemsToMenu(menu);
            Assert.GreaterOrEqual(menu.GetItemCount(), 2, "「⋮」に Preferences と開発者向けの設定の項目が無い");

            var items = Items(menu);
            if (items == null) {
                Assert.Inconclusive("この版の GenericMenu の中の作りが読めない(項目の数だけ確かめた)");
            }
            var prefs = items.Find(i => i.text == Localization.OpenIrocaPreferences);
            Assert.IsNotNull(prefs.text, "「⋮」に Preferences の「いろか」を開く項目が無い");
            Assert.AreEqual(nameof(IrocaWindow.OpenIrocaPreferences), prefs.method,
                "Preferences の項目が頁を開く関数につながっていない");
            Assert.IsFalse(prefs.text.EndsWith("…") || prefs.text.EndsWith("..."),
                "追加の入力が要らない項目の名前に「…」を付けない(Editor Design System)");
        }

        [Test]
        public void PreferencesPath_IsUnderPreferences() {
            // 開く先の頁は UpdateNotice の SettingsProvider が登録する。ページ名はメニューの名前と同じ「いろか」。
            StringAssert.StartsWith("Preferences/", UpdateNotice.PreferencesPath);
            Localization.CurrentLanguage = LanguageMode.Japanese;
            StringAssert.EndsWith(Localization.PreferencesLabel, UpdateNotice.PreferencesPath);
        }
    }
}
