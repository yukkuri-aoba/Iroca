// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections;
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
    /// プレビューの見出し(PreviewHeader。docs/ui-toolkit-migration.md の段 6)のツリーを組み、プレビューの状態(PreviewView)が要素へ
    /// 写ることと、ボタンを押す経路(コールバック → PreviewView の入口)。テストではプレビューを描かないので、描いた後に立つ
    /// 「操作を出す」のフラグ(_headerShowsControls)は直に立てる。ボタンを押す経路は、見出しをテスト用の表示したウィンドウのパネルへ移して
    /// 確かめる(パネルの無い要素は、押してもコールバックを呼ばない)。
    /// </summary>
    public class PreviewHeaderTreeTests {
        private const int W = 4, H = 4;
        private const BindingFlags Bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private LanguageMode _languageBefore;
        private bool _smoothBefore;
        private IrocaWindow _win;
        private EditorWindow _panelHost;

        [SetUp]
        public void SetUp() {
            _languageBefore = Localization.CurrentLanguage;
            _smoothBefore = PreviewView.SmoothMagnify;
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", Bf).Invoke(_win, null);
            // 横並び(本体にプレビューを描く形)にする。表示していないウィンドウの幅は決まっていない。
            typeof(IrocaWindow).GetField("_stacked", Bf).SetValue(_win, false);
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
            PreviewView.SmoothMagnify = _smoothBefore;
            if (_panelHost != null) {
                // 画面なしでは閉じるときも描く先が無いことをエラーで出す(TearDown はテスト本体と別に記録を見る)。
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                    LogAssert.ignoreFailingMessages = true;
                }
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

        private static T Q<T>(VisualElement root, string name) where T : VisualElement {
            var e = root.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        private PreviewHeader Header => Q<PreviewHeader>(_win.rootVisualElement, "iroca-preview-header");
        private PreviewView View => _win.Preview;

        private static bool Shown(VisualElement e) => e.style.display != DisplayStyle.None;

        private static bool On(VisualElement e) => e.ClassListContains("iroca-preview-header__button--on");

        // プレビューを描けた後の形にする(描くと Draw が立てるフラグ)。
        private void PretendDrawn() {
            typeof(PreviewView).GetField("_headerShowsControls", Bf).SetValue(View, true);
        }

        // 表示したウィンドウのパネルへ要素を移す(コールバックが呼ばれるように)。
        private void Mount(VisualElement e) {
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            // 画面なしの batchmode(-nographics)では、ウィンドウを出す・閉じるたびに Unity が描く先が無いことを Console にエラーで出す
            // (出る回数と文言は時機で変わる。パネルは作られ、イベントは届く)。このテストの間はエラーの記録で落とさない。
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
            _panelHost.Show();
            _panelHost.rootVisualElement.Add(e);
            Assert.IsNotNull(e.panel, "テストの前提: 要素がパネルに付いている");
        }

        // ボタンを押す(キーボードの決定と同じ経路。Button は押されたときと同じ処理を呼ぶ)。
        private static void Press(Button b) {
            using (var e = new NavigationSubmitEvent()) {
                e.target = b;
                b.SendEvent(e);
            }
        }

        // プレビューを描くまでは題名だけ。描いた後は操作とモードの行が出る。
        [Test]
        public void Header_ShowsTheTitleOnlyUntilThePreviewIsDrawn() {
            _win.RefreshSections();
            var header = Header;
            Assert.IsTrue(Shown(header), "本体にプレビューを描く形なのに見出しが出ていない");
            Assert.AreEqual(Localization.StepPrefixPreview + Localization.Preview, Q<Label>(header, "iroca-preview-header-title").text);
            Assert.IsFalse(Shown(Q<VisualElement>(header, "iroca-preview-header-view")), "描く前に操作が出ている");
            Assert.IsFalse(Shown(Q<VisualElement>(header, "iroca-preview-header-mode-row")), "描く前にモードの行が出ている");

            PretendDrawn();
            _win.RefreshSections();
            Assert.IsTrue(Shown(Q<VisualElement>(header, "iroca-preview-header-view")), "描いた後に操作が出ない");
            Assert.IsTrue(Shown(Q<VisualElement>(header, "iroca-preview-header-zoom")), "描いた後にズームが出ない");
            Assert.IsTrue(Shown(Q<VisualElement>(header, "iroca-preview-header-mode-row")), "描いた後にモードの行が出ない");
        }

        // 比較・差分・ズーム・なめらかの状態が写り、どのボタンにもツールチップがある。比較中は「元を表示」が押せず、理由が出る。
        [Test]
        public void Header_MirrorsTheView() {
            PretendDrawn();
            View.comparisonMode = true;
            View.diffMode = false;
            View.previewZoom = 2f;
            PreviewView.SmoothMagnify = true;
            _win.RefreshSections();
            var header = Header;
            Assert.IsTrue(On(Q<Button>(header, "iroca-preview-header-compare")), "前後比較の入りが写らない");
            Assert.IsFalse(On(Q<Button>(header, "iroca-preview-header-diff")), "差分表示の切りが写らない");
            Assert.IsTrue(On(Q<Button>(header, "iroca-preview-header-smooth")), "なめらかの入りが写らない");
            StringAssert.Contains("200%", Q<Label>(header, "iroca-preview-header-zoom-label").text, "ズームの値が写らない");
            var peek = Q<Button>(header, "iroca-preview-header-peek");
            Assert.IsFalse(peek.enabledSelf, "前後比較の間に「元を表示」が押せる");
            Assert.AreEqual(Localization.PeekOriginalDisabledInComparison, peek.tooltip, "押せない理由が出ない");
            foreach (var name in new[] { "iroca-preview-header-compare", "iroca-preview-header-diff", "iroca-preview-header-smooth",
                         "iroca-preview-header-full-res", "iroca-preview-header-reset" }) {
                Assert.IsFalse(string.IsNullOrEmpty(Q<Button>(header, name).tooltip), $"{name} にツールチップが無い");
            }
            Assert.AreEqual(Localization.ZoomHint, Q<Label>(header, "iroca-preview-header-zoom-label").tooltip);

            View.comparisonMode = false;
            View.previewZoom = 1f;
            _win.RefreshSections();
            Assert.IsFalse(On(Q<Button>(header, "iroca-preview-header-compare")), "前後比較の切りが写らない");
            StringAssert.Contains("100%", Q<Label>(header, "iroca-preview-header-zoom-label").text);
        }

        // ボタンを押すと PreviewView の入口を通って状態が変わる。前後比較と差分表示はどちらか 1 つ。表示の設定なので Undo には載せない。
        [Test]
        public void PressingTheButtons_WritesTheViewState() {
            PretendDrawn();
            View.comparisonMode = false;
            View.diffMode = false;
            View.previewZoom = 4f;
            PreviewView.SmoothMagnify = false;
            _win.RefreshSections();
            var header = Header;
            Mount(header);
            int undoGroup = Undo.GetCurrentGroup();

            Press(Q<Button>(header, "iroca-preview-header-compare"));
            Assert.IsTrue(View.comparisonMode, "前後比較のボタンが写らない");
            Press(Q<Button>(header, "iroca-preview-header-diff"));
            Assert.IsTrue(View.diffMode, "差分表示のボタンが写らない");
            Assert.IsFalse(View.comparisonMode, "差分表示を入れたのに前後比較が残る");
            Press(Q<Button>(header, "iroca-preview-header-compare"));
            Assert.IsFalse(View.diffMode, "前後比較を入れたのに差分表示が残る");
            Press(Q<Button>(header, "iroca-preview-header-smooth"));
            Assert.IsTrue(PreviewView.SmoothMagnify, "なめらかのボタンが写らない");
            Press(Q<Button>(header, "iroca-preview-header-reset"));
            Assert.AreEqual(1f, View.previewZoom, "「100%」のボタンで 100% に戻らない");
            Assert.AreEqual(undoGroup, Undo.GetCurrentGroup(), "表示の設定の操作が Undo に載った");
        }

        // モードの行: スポイトを構えている間はその案内、ソロ表示中はその表示。外すと消える。
        [Test]
        public void ModeRow_FollowsTheInteractionMode() {
            PretendDrawn();
            if (_win.Session.zones.Count == 0) {
                _win.Session.zones.Add(new ColorZone { name = "Solo" });
            }
            var zone = _win.Session.zones[0];
            zone.EnsureId();
            _win.EyedropperZoneId = IrocaWindow.NewZoneEyedropperId;
            _win.RefreshSections();
            var header = Header;
            var mode = Q<Label>(header, "iroca-preview-header-mode");
            Assert.IsTrue(Shown(mode), "スポイトを構えているのにモードが出ない");
            Assert.AreEqual(Localization.PreviewModeEyedropper + Localization.PreviewModeEscHint, mode.text);
            Assert.AreEqual(mode.text + "\n" + Localization.PreviewModeTooltip, mode.tooltip, "欠けうる文の全文がツールチップの 1 行目に無い");

            _win.EyedropperZoneId = null;
            _win.RefreshSections();
            Assert.IsFalse(Shown(mode), "スポイトを外したのにモードが残る");
            _win.SetSoloZone(zone.id);
            _win.RefreshSections();
            var solo = Q<Label>(header, "iroca-preview-header-solo");
            Assert.IsTrue(Shown(solo), "ソロ表示が出ない");
            StringAssert.StartsWith(solo.text + "\n", solo.tooltip, "ソロ表示の全文がツールチップの 1 行目に無い");
            _win.SetSoloZone(null);
            _win.RefreshSections();
            Assert.IsFalse(Shown(Q<Label>(header, "iroca-preview-header-solo")), "ソロ表示が残る");
        }

        // 言語を切り替えると、見出しの文言が付いてくる。
        [Test]
        public void LanguageSwitch_RetextsTheHeader() {
            PretendDrawn();
            Localization.CurrentLanguage = LanguageMode.Japanese;
            _win.RefreshSections();
            var header = Header;
            string ja = Q<Button>(header, "iroca-preview-header-compare").text;
            string jaZoom = Q<Label>(header, "iroca-preview-header-zoom-label").text;
            Localization.CurrentLanguage = LanguageMode.English;
            _win.RefreshSections();
            Assert.AreNotEqual(ja, Q<Button>(header, "iroca-preview-header-compare").text, "ボタンの文言が切り替わらない");
            Assert.AreNotEqual(jaZoom, Q<Label>(header, "iroca-preview-header-zoom-label").text, "ズームの文言が切り替わらない");
        }

        // 生成中の文: 短い計算では出さない。続けて走るなら(間が短ければ)始まりの時刻を引き継いで 1 回だけ出し、間でも消さない。
        [Test]
        public void StatusDelay_ShowsOnlyLongWork_AndDoesNotBlinkBetweenShortJobs() {
            var d = new PreviewView.StatusDelay();
            double wait;
            Assert.IsNull(d.Update("a", false, 10.0, out wait), "始まった直後に出した");
            Assert.AreEqual(PreviewView.StatusDelay.ShowAfterSeconds, wait, 1e-6, "出す時刻を知らせない");
            Assert.IsNull(d.Update(null, false, 10.05, out wait), "短い計算で出した");
            Assert.AreEqual(0.0, wait, "出していないのに消す時刻を知らせる");

            // 0.05 秒の計算が 0.03 秒おきに続く(拡大中のパン)。出たら、続いている間は消えない。
            d = new PreviewView.StatusDelay();
            bool shown = false;
            double t = 20.0;
            for (int i = 0; i < 20; i++, t += 0.08) {
                foreach (var (label, at) in new[] { ("a", t), ((string)null, t + 0.05) }) {
                    string s = d.Update(label, false, at, out _);
                    Assert.IsFalse(shown && s == null, $"{at - 20.0:0.00} 秒で消えた");
                    shown |= s != null;
                    Assert.IsTrue(s == null || at - 20.0 >= PreviewView.StatusDelay.ShowAfterSeconds - 1e-6, "早すぎる");
                }
            }
            Assert.IsTrue(shown, "続けて走っているのに出ない");
            Assert.IsNull(d.Update(null, false, t + 1.0, out _), "終わった後も残る");

            // まだ絵が無い間はすぐ出し、段が替わっても出たまま。
            d = new PreviewView.StatusDelay();
            Assert.AreEqual("a", d.Update("a", true, 30.0, out _), "最初の 1 枚を待っている間にすぐ出ない");
            Assert.AreEqual("b", d.Update("b", false, 30.05, out _), "最初の絵が出た後の続きの計算で消えた");
        }

        // 一度プレビューを出した後は、テクスチャの読み直しの間も操作とモードの行を消さない(見出しの高さが変わると枠と設定列が動く)。
        [Test]
        public void Header_KeepsItsRowsWhileTheSourceIsReloaded() {
            PretendDrawn();
            _win.RefreshSections();
            var header = Header;
            typeof(PreviewView).GetField("_loadingAtLayout", Bf).SetValue(View, true);
            _win.RefreshSections();
            Assert.IsTrue(Shown(Q<VisualElement>(header, "iroca-preview-header-view")), "読み込み中に操作が消えた");
            Assert.IsTrue(Shown(Q<VisualElement>(header, "iroca-preview-header-mode-row")), "読み込み中にモードの行が消えた");
            Assert.AreEqual(Localization.PreviewLoadingSource, Q<Label>(header, "iroca-preview-header-generating").text,
                "絵が無い読み込み中の文がモードの行に出ない");
        }

        // ズームの表示の幅は、いちばん大きい倍率の文字に合わせて固定する(桁が変わっても見出しの折り返しが変わらない)。
        [UnityTest]
        public IEnumerator ZoomLabel_KeepsItsWidthWhileZooming() {
            // コマをまたぐ間にウィンドウの見回りが並べ方を決め直すので、横並びになる幅を持たせる(狭いと縦並びに戻り、見出しが隠れる)。
            _win.position = new Rect(0f, 0f, IrocaUiConsts.Layout.SideBySideMinWidth + 400f, 800f);
            PretendDrawn();
            View.previewZoom = 1f;
            _win.RefreshSections();
            var header = Header;
            Mount(header);
            IrocaStyles.AddWindowSheet(_panelHost.rootVisualElement);
            var label = Q<Label>(header, "iroca-preview-header-zoom-label");
            for (int i = 0; i < 30 && !(label.layout.width > 1f && label.style.minWidth.value.value > 1f); i++) {
                yield return null;
            }
            Assert.IsTrue(Shown(header), "テストの前提: 見出しが出ている");
            if (!(label.layout.width > 1f)) {
                Assert.Ignore("画面なしの実行で、要素が配置されない");
            }
            yield return null;
            float before = label.layout.width;
            View.previewZoom = PreviewView.MaxZoomPercent / 100f;
            _win.RefreshSections();
            header.Refresh();
            for (int i = 0; i < 5; i++) {
                yield return null;
            }
            StringAssert.Contains(PreviewView.MaxZoomPercent + "%", label.text);
            Assert.AreEqual(before, label.layout.width, 0.6f, "倍率の桁が増えると表示の幅が変わる");
        }

        // プレビューの別ウィンドウ: 言語を替えるとタブの名前も替わり、同じ名前のときは入れ直さない。ジョブの帯は本体と同じ条件で出て消える。
        [Test]
        public void PreviewWindow_FollowsTheLanguageAndTheJob() {
            Localization.CurrentLanguage = LanguageMode.Japanese;
            var win = ScriptableObject.CreateInstance<IrocaPreviewWindow>();
            var autoTune = typeof(IrocaWindow).GetField("_autoTune", Bf);
            var seenAt = typeof(IrocaWindow).GetField("_jobSeenAt", Bf);
            Assert.IsNotNull(autoTune, "テストの前提: 自動調整の実行を持つ欄が無い");
            Assert.IsNotNull(seenAt, "テストの前提: ジョブを最初に見た時刻の欄が無い");
            try {
                typeof(IrocaPreviewWindow).GetField("_host", Bf).SetValue(win, _win);
                typeof(IrocaPreviewWindow).GetMethod("CreateGUI", Bf).Invoke(win, null);
                var tick = typeof(IrocaPreviewWindow).GetMethod("TickHeader", Bf);
                tick.Invoke(win, null);
                string ja = win.titleContent.text;
                Assert.AreEqual(Localization.PreviewWindowTitle, ja);
                Localization.CurrentLanguage = LanguageMode.English;
                tick.Invoke(win, null);
                Assert.AreNotEqual(ja, win.titleContent.text, "タブの名前が前の言語のまま");
                Assert.AreEqual(Localization.PreviewWindowTitle, win.titleContent.text);
                var title = win.titleContent;
                tick.Invoke(win, null);
                Assert.AreSame(title, win.titleContent, "同じ名前なのにタブの名前を入れ直した");

                var job = Q<IMGUIContainer>(win.rootVisualElement, "iroca-preview-window-job");
                Assert.IsFalse(job.ClassListContains("iroca-window__job--shown"), "ジョブが無いのに帯が出ている");
                var run = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(autoTune.FieldType);
                autoTune.FieldType.GetField("_progress", Bf).SetValue(run, new PreviewJobProgress());
                autoTune.SetValue(_win, run);
                seenAt.SetValue(_win, EditorApplication.timeSinceStartup);
                tick.Invoke(win, null);
                Assert.IsFalse(job.ClassListContains("iroca-window__job--shown"), "始まった直後に帯が出る(短いジョブで点滅する)");
                seenAt.SetValue(_win, EditorApplication.timeSinceStartup - 10.0);
                tick.Invoke(win, null);
                Assert.IsTrue(job.ClassListContains("iroca-window__job--shown"), "ジョブが続いているのに帯が出ない");
                autoTune.SetValue(_win, null);
                tick.Invoke(win, null);
                Assert.IsFalse(job.ClassListContains("iroca-window__job--shown"), "ジョブが終わっても帯が残る");
            } finally {
                autoTune.SetValue(_win, null);
                seenAt.SetValue(_win, 0.0);
                Object.DestroyImmediate(win);
            }
        }

        // 前後比較の 2 枚目の上でのズームは、2 枚の間の間隔(倍率で伸びない)を数えない。画像の外のカーソルは近い縁へ丸める。
        [Test]
        public void ZoomAnchor_SkipsTheGapAndClampsToTheImage() {
            const float panel = 100f;
            float gap = IrocaConsts.Preview.PanelSpacing;
            var both = new Rect(20f, 10f, panel * 2f + gap, 80f);
            Assert.AreEqual(new Vector2(30f, 40f), PreviewView.ZoomAnchor(both, new Vector2(50f, 50f), panel, 2));
            Assert.AreEqual(new Vector2(130f, 40f), PreviewView.ZoomAnchor(both, new Vector2(20f + panel + gap + 30f, 50f), panel, 2),
                "2 枚目の上で間隔の分まで伸びるものとして数えた");
            Assert.AreEqual(panel, PreviewView.ZoomAnchor(both, new Vector2(20f + panel + gap * 0.5f, 50f), panel, 2).x, 1e-3f,
                "間隔の上で 1 枚目の右端を基準にしていない");
            var one = new Rect(20f, 10f, panel, 80f);
            Assert.AreEqual(new Vector2(0f, 80f), PreviewView.ZoomAnchor(one, new Vector2(5f, 300f), panel, 1), "画像の外で近い縁へ丸めない");
        }

        // 枠の見えている範囲は、スクロールの中の座標で「スクロール位置から枠の大きさの分」。画面の座標を覚えて比べないので、ウィンドウを
        // 動かした後も、描き直しを待たずに枠の上のズーム・右クリック・見本が効く。
        [Test]
        public void PreviewFrame_IsTheScrolledPartOfTheContent() {
            var inFrame = typeof(PreviewView).GetMethod("InPreviewFrame", Bf);
            Assert.IsNotNull(inFrame, "テストの前提: 枠の中かの判定が無い");
            bool In(float x, float y) => (bool)inFrame.Invoke(View, new object[] { new Vector2(x, y) });
            Assert.IsTrue(In(5000f, 5000f), "枠を測る前は、画像の矩形だけで決める");
            typeof(PreviewView).GetField("_previewFrameSize", Bf).SetValue(View, new Vector2(200f, 100f));
            typeof(PreviewView).GetField("_previewScrollPos", Bf).SetValue(View, new Vector2(300f, 50f));
            Assert.IsTrue(In(310f, 60f), "見えている左上の近く");
            Assert.IsTrue(In(490f, 140f), "見えている右下の近く");
            Assert.IsFalse(In(290f, 60f), "スクロールで左へ隠れた所");
            Assert.IsFalse(In(310f, 160f), "枠の下");
        }

        // スポイトの見本の札は、カーソルが枠のどこにあっても枠の中に収まり、下へ回せないときもカーソルの点を隠さない。
        [Test]
        public void SwatchLabel_StaysInsideTheFrame() {
            var frame = new Rect(0f, 0f, 300f, 300f);
            var size = new Vector2(90f, 16f);
            for (float y = 5f; y <= 295f; y += 10f) {
                for (float x = 5f; x <= 295f; x += 10f) {
                    var mouse = new Vector2(x, y);
                    // 見本は、右・下にはみ出すならカーソルの反対側(DrawEyedropperSwatch と同じ置き方)。
                    var swatch = new Rect(x + 16f + 28f > frame.xMax ? x - 44f : x + 16f, y + 16f + 28f > frame.yMax ? y - 44f : y + 16f, 28f, 28f);
                    var label = PreviewView.SwatchLabelRect(mouse, swatch, size, frame);
                    Assert.IsTrue(label.xMin >= frame.xMin && label.xMax <= frame.xMax && label.yMin >= frame.yMin && label.yMax <= frame.yMax,
                        $"カーソル {mouse} で札が枠からはみ出す: {label}");
                    Assert.IsFalse(label.Contains(mouse), $"カーソル {mouse} の点を札が隠す: {label}");
                }
            }
        }

        // 枠より上の高さ(見出しの欄)がまだ配置されていない間は、設定列の幅を比率で分ける(0 を返す)。配置された後の幅は
        // GUI.skin を読むので描画の中でしか求められない(呼び元は列の Layout)。そちらは撮影と入力のシナリオで見る。
        [Test]
        public void ColumnWidthForSquareFit_ReturnsZeroUntilTheHeaderIsLaidOut() {
            Assert.AreEqual(0f, View.ColumnWidthForSquareFit(700f, 0f), "見出しの高さが分からないのに幅を返した");
            Assert.AreEqual(0f, View.ColumnWidthForSquareFit(0f, 40f), "列の高さが分からないのに幅を返した");
        }
    }
}
