// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// 小数のスライダーの値の扱い(RoundedSliderInput。ゾーンカードと加工設定が同じ補助を使う): つまみのドラッグ・溝のクリック・
    /// 矢印キーで動かした値は小数 3 桁に丸めて書き、数値欄に打ち込んだ値は打ったまま書く。見せるのは 3 桁で、自動調整などが
    /// 書いた桁の長い値は、利用者が触らない限り変えない。要素を通る経路は、欄をテスト用の表示したウィンドウのパネルへ移して確かめる
    /// (パネルの無い要素は、値を変えてもコールバックを呼ばない)。ドラッグはスライダーの値を変えること、打ち込みは数値欄に
    /// フォーカスを置いて文字を変えることで代える(本物の入力は dev_safe の scripts/ui_input_check)。
    /// </summary>
    public class RoundedSliderInputTests {
        private const int W = 4, H = 4;
        // ドラッグで出る丸めていない値と、自動調整が書くような桁の長い値。
        private const float DraggedRaw = 0.5123457f;
        private const float LongStored = 0.80859375f;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        private EditorWindow _panelHost;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_win, null);
            // 画面なしの batchmode(-nographics)では、ウィンドウを出す・閉じるたびに Unity が描く先が無いことを Console にエラーで出す
            // (パネルは作られ、イベントは届く)。この設定はテストごとに戻るので、閉じる TearDown でもう一度立てる。
            IgnoreNoGraphicsErrors();
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            _panelHost.Show();
        }

        [TearDown]
        public void TearDown() {
            if (_panelHost != null) {
                IgnoreNoGraphicsErrors();
                _panelHost.Close();
                _panelHost = null;
            }
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, _guid + "*")) {
                    File.Delete(f);
                }
            }
            _assets.Dispose();
        }

        private static void IgnoreNoGraphicsErrors() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
        }

        // 欄を表示したウィンドウのパネルへ移し、名前でスライダーを探す。
        private Slider MountAndFind(string sectionName, string sliderName) {
            var section = _win.rootVisualElement.Q(sectionName);
            Assert.IsNotNull(section, $"欄 {sectionName} が組まれていない");
            _panelHost.rootVisualElement.Add(section);
            Assert.IsNotNull(section.panel, "テストの前提: 欄がパネルに付いている");
            var slider = section.Q<Slider>(sliderName);
            Assert.IsNotNull(slider, $"スライダー {sliderName} が組まれていない");
            return slider;
        }

        private static TextField InputOf(Slider slider) {
            var input = slider.Q<TextField>(className: BaseSlider<float>.textFieldClassName);
            Assert.IsNotNull(input, "テストの前提: スライダーに数値欄がある");
            return input;
        }

        // ドラッグは 3 桁に丸めて書き(Undo は 1 手)、数値欄も 3 桁。打ち込みは打ったまま書き、見せるのは 3 桁。
        private void DragRoundsAndTypingKeeps(Slider slider, System.Func<float> stored, float before) {
            Undo.IncrementCurrentGroup();
            slider.value = DraggedRaw;
            slider.value = DraggedRaw + 0.1f;
            Assert.AreEqual(0.612f, stored(), 1e-6f, "ドラッグの値が 3 桁に丸めて書かれていない");
            Assert.AreEqual(0.612f, slider.value, 1e-6f, "ドラッグの値がスライダーで 3 桁に丸まっていない");
            Assert.AreEqual("0.612", InputOf(slider).text, "ドラッグの後の数値欄が 3 桁でない");
            Undo.PerformUndo();
            Assert.AreEqual(before, stored(), 1e-6f, "続けたドラッグが 1 回の Undo で戻らない");

            var input = InputOf(slider);
            input.Focus();
            input.value = "0.12345";
            input.Blur();
            Assert.AreEqual(0.12345f, stored(), 1e-7f, "打ち込んだ値が打ったまま書かれていない");
            _win.RefreshSections();
            Assert.AreEqual("0.123", InputOf(slider).text, "打ち込んだ値の見せ方が 3 桁でない");
            Assert.AreEqual(0.12345f, stored(), 1e-7f, "写しただけで打ち込んだ値が変わった");

            // 打っている間(数値欄にフォーカスがある)でも、外から保存値が変わったら(元に戻す)、欄は新しい保存値を写す。
            Undo.IncrementCurrentGroup();
            input.Focus();
            input.value = "0.4";
            Assert.AreEqual(0.4f, stored(), 1e-6f, "テストの前提: 打った値が書かれた");
            _win.RefreshSections();
            Assert.AreEqual("0.4", InputOf(slider).text, "打っている間に、この欄が書いた値を写し直した");
            Undo.PerformUndo();
            Assert.AreEqual(0.12345f, stored(), 1e-7f, "テストの前提: 元に戻すで保存値が戻った");
            _win.RefreshSections();
            Assert.AreEqual("0.123", InputOf(slider).text, "打っている間に外から戻した値が欄に写らない");
            Assert.AreEqual(0.123f, slider.value, 1e-6f, "打っている間に外から戻した値がスライダーに写らない");
            Assert.AreEqual(0.12345f, stored(), 1e-7f, "写しただけで戻した値が変わった");
            input.Blur();

            // フォーカスを入れただけ・読めない打ちかけ(この欄はまだ書いていない)では、写し直しで数値欄の文字を書き換えない。
            // 空にすると、スライダーは空を 0 と読んで書く(2022.3・Unity 6 とも。打ったのと同じ扱い)。
            Undo.IncrementCurrentGroup();
            input.Focus();
            _win.RefreshSections();
            Assert.AreEqual("0.123", InputOf(slider).text, "テストの前提: フォーカスを入れただけでは何も変わらない");
            input.SetValueWithoutNotify("0.");
            _win.RefreshSections();
            Assert.AreEqual("0.", InputOf(slider).text, "打ちかけの文字を写し直しで書き換えた");
            Assert.AreEqual(0.12345f, stored(), 1e-7f, "打ちかけで保存値が変わった");
            input.value = "";
            float afterEmpty = stored();
            _win.RefreshSections();
            Assert.AreEqual(string.Empty, InputOf(slider).text, "空にした数値欄を写し直しで書き換えた");
            Assert.AreEqual(afterEmpty, stored(), "写しただけで保存値が変わった");
            input.value = "0.2";
            _win.RefreshSections();
            Assert.AreEqual(0.2f, stored(), 1e-6f, "空にした後に打った値が書かれない");
            Assert.AreEqual("0.2", InputOf(slider).text);
            input.Blur();
        }

        [Test]
        public void ProcessingSlider_RoundsDragsButKeepsTypedValues() {
            _win.ProcessingFoldout = true;
            _win.Session.edgeFeather = LongStored;
            _win.RefreshSections();
            var slider = MountAndFind("iroca-processing", "iroca-processing-edge-feather");
            Assert.AreEqual("0.809", InputOf(slider).text, "桁の長い保存値の見せ方が 3 桁でない");
            Assert.AreEqual(LongStored, _win.Session.edgeFeather, "写しただけで桁の長い保存値が変わった");
            DragRoundsAndTypingKeeps(slider, () => _win.Session.edgeFeather, LongStored);
        }

        [Test]
        public void ZoneCardSlider_RoundsDragsButKeepsTypedValues() {
            Undo.IncrementCurrentGroup();
            int i = _win.Editing.AddZone();
            Undo.IncrementCurrentGroup();
            var zone = _win.Session.zones[i];
            zone.valueBlend = LongStored;
            _win.RefreshSections();
            var slider = MountAndFind("iroca-zones", "iroca-zone-pattern-preserve");
            Assert.AreEqual("0.809", InputOf(slider).text, "桁の長い保存値の見せ方が 3 桁でない");
            Assert.AreEqual(LongStored, zone.valueBlend, "写しただけで桁の長い保存値が変わった");
            DragRoundsAndTypingKeeps(slider, () => _win.Session.zones[i].valueBlend, LongStored);
        }
    }
}
