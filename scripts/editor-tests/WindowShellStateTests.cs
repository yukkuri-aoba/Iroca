// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウの殻の状態の移り変わり: Esc で閉じる順・「広げる」の出入り・テクスチャが無くなったときの後始末・見えていない間と
    /// 動いている間に休む読み直し。ウィンドウは表示せず、CreateGUI を直に呼んで要素の木だけを作る(WindowShellTreeTests と同じ)。
    /// </summary>
    public class WindowShellStateTests {
        private const int W = 4, H = 4;
        private const BindingFlags Bf = BindingFlags.Instance | BindingFlags.NonPublic;

        private TestAssets _assets;
        private string _tex;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        private EditorWindow _panelHost;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(_tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", Bf).Invoke(_win, null);
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearAll();
            if (_panelHost != null) {
                // 画面なしでは閉じるときも描く先が無いことをエラーで出す(TearDown はテスト本体と別に記録を見る)。
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                    LogAssert.ignoreFailingMessages = true;
                }
                if (_win != null) {
                    _win.rootVisualElement.RemoveFromHierarchy();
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

        // 表示したウィンドウのパネルへ要素を移す。
        private void Mount(VisualElement e) {
            _panelHost = ScriptableObject.CreateInstance<EditorWindow>();
            // 画面なしの batchmode では、ウィンドウを出す・閉じるたびに描く先が無いことがエラーで出る(MaskSectionTreeTests と同じ)。
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;
            }
            _panelHost.Show();
            _panelHost.rootVisualElement.Add(e);
            Assert.IsNotNull(e.panel, "テストの前提: 要素がパネルに付いている");
        }

        private static FieldInfo Field(string name) {
            var f = typeof(IrocaWindow).GetField(name, Bf);
            Assert.IsNotNull(f, $"テストの前提: 欄 {name} が無い");
            return f;
        }

        // 本体にプレビューを描く形(横並び)にして広げる。表示していないウィンドウの幅は決まっていない。
        private void Expand() {
            Field("_stacked").SetValue(_win, false);
            _win.SetPreviewExpanded(true);
            Assert.IsTrue(_win.PreviewExpanded, "テストの前提: 広げられる");
        }

        private void Escape(bool main) => _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: true, mainFocused: main);

        // Esc は、手前にあるものから 1 回に 1 つだけ: 書き出しの板 → 構えているスポイト → 「広げる」。
        [Test]
        public void Escape_ClosesOneThingAtATime() {
            Expand();
            typeof(ExportView).GetMethod("SetBoardOpen", Bf).Invoke(_win._exportView, new object[] { true });
            Assert.IsTrue(_win._exportView.BoardOpen, "テストの前提: 書き出しの板が開いている");
            _win.ArmEyedropper(IrocaWindow.NewZoneEyedropperId);

            Escape(main: true);
            Assert.IsFalse(_win._exportView.BoardOpen, "Esc で書き出しの板が閉じない");
            Assert.IsNotNull(_win.EyedropperZoneId, "板と一緒にスポイトまで解除した");
            Escape(main: true);
            Assert.IsNull(_win.EyedropperZoneId, "Esc でスポイトが解除されない");
            Assert.IsTrue(_win.PreviewExpanded, "スポイトと一緒に「広げる」まで戻した");
            Escape(main: false);
            Assert.IsTrue(_win.PreviewExpanded, "本体の外の Esc で「広げる」が戻った");
            Escape(main: true);
            Assert.IsFalse(_win.PreviewExpanded, "Esc で「広げる」から戻らない");
        }

        // 広げたままテクスチャが無くなったら、テクスチャを選ぶ欄のある普段の画面へ戻る。テクスチャが無い間は広げられない。
        [Test]
        public void ExpandedView_ReturnsWhenTheTextureIsGone() {
            Expand();
            _win.SwitchSourceTexture(null);
            _win.RefreshSections();
            Assert.IsFalse(_win.PreviewExpanded, "テクスチャが無いのに広げたまま(選ぶ欄が隠れている)");
            _win.SetPreviewExpanded(true);
            Assert.IsFalse(_win.PreviewExpanded, "テクスチャが無いのに広げられる");
        }

        // 生成中の文は、設定の板・道具のどれにも重ねない。入る場所が無ければ出さない。
        [Test]
        public void BusyPlace_NeverOverlapsThePanelOrTheTools() {
            var size = new Vector2(130f, 28f);
            int placed = 0;
            foreach (float w in new[] { 350f, 480f, 530f, 728f, 1200f }) {
                foreach (float h in new[] { 300f, 500f, 780f }) {
                    foreach (bool below in new[] { false, true }) {
                        var tools = below ? new Rect(w * 0.5f - 160f, h - 62f, 320f, 50f) : new Rect(w - 74f, 12f, 62f, 330f);
                        if (!IrocaWindow.BusyPlace(new Vector2(w, h), 312f, tools, below, size, out var at)) {
                            continue;
                        }
                        placed++;
                        var r = new Rect(at, size);
                        string where = $"{w}x{h} below={below}";
                        Assert.GreaterOrEqual(r.xMin, 312f, where + ": 設定の板の列に重なる");
                        Assert.IsFalse(r.Overlaps(tools), where + ": 道具に重なる");
                        Assert.IsTrue(r.xMax <= w && r.yMin >= 0f && r.yMax <= h, where + ": 画像の枠からはみ出す");
                    }
                }
            }
            Assert.Greater(placed, 10, "ふつうの大きさのウィンドウで出る場所が無い");
            Assert.IsFalse(IrocaWindow.BusyPlace(new Vector2(350f, 780f), 312f, new Rect(15f, 718f, 320f, 50f), true, size, out _),
                "入らないのに置いた");
        }

        // 生成中の文は知らせるだけなので、下の画像へのクリックを取らない。
        [Test]
        public void BusyLabel_LetsClicksThrough() {
            var label = _win.rootVisualElement.Q<Label>("iroca-view-busy");
            Assert.IsNotNull(label, "生成中の文が組まれていない");
            Assert.AreEqual(PickingMode.Ignore, label.pickingMode);
            Assert.AreEqual(PickingMode.Ignore, label.parent.pickingMode);
            Assert.IsFalse(label.parent.ClassListContains("iroca-view__busy--shown"), "広げていないのに出ている");
        }

        private void LoadSourcePixels() {
            Assert.IsTrue(_win.Preview.TryGetTrueSourcePixels(_win.SourceTexture, out _, out _, out _), "原本を読めない");
            Assert.IsNotNull(_win.Editing.Sources.Pixels, "テストの前提: 原本の画素を持っている");
        }

        // Undo・Redo で「テクスチャなし」へ戻ったら、前のテクスチャの画素を手放す(描く側はテクスチャが無いと何もしないので、残り続けた)。
        [Test]
        public void SourcePixels_AreReleasedWhenUndoLeavesNoTexture() {
            Undo.IncrementCurrentGroup();
            _win.SwitchSourceTexture(null);
            Undo.IncrementCurrentGroup();
            Undo.PerformUndo();
            Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "テストの前提: Undo でテクスチャが戻る");
            LoadSourcePixels();
            Undo.PerformRedo();
            Assert.IsTrue(_win.SourceTexture == null, "テストの前提: Redo でテクスチャなしになる");
            Assert.IsNull(_win.Editing.Sources.Pixels, "テクスチャが無いのに原本の画素を持ち続けた");
        }

        // 開いているテクスチャを Project で消したときも同じ。編集内容には触らない。
        [Test]
        public void SourcePixels_AreReleasedWhenTheTextureIsDeleted() {
            _win.Editing.AddZone();
            string other = _assets.WritePng("other", TestAssets.Solid(W, H, Color.white), W, H);
            LoadSourcePixels();
            Assert.IsTrue(AssetDatabase.DeleteAsset(other));
            Assert.IsNotNull(_win.Editing.Sources.Pixels, "関係の無い削除で原本の画素を手放した");
            Assert.IsTrue(AssetDatabase.DeleteAsset(_tex));
            Assert.IsTrue(_win.SourceTexture == null, "テストの前提: 消したテクスチャは == null");
            Assert.IsNull(_win.Editing.Sources.Pixels, "消したテクスチャの画素を持ち続けた");
            Assert.AreEqual(1, _win.Session.zones.Count, "編集内容まで捨てた");
        }

        // テクスチャを外したら、作業配列(と、同じときに返す色の表)を OS へ返す。手を止めたときの返却(10 秒)より前に返る。
        [Test]
        public unsafe void ClosingTheTexture_ReturnsTheWorkBuffers() {
            Assume.That(NativeMemoryLifecycle.RunningWork, Is.EqualTo(0), "ほかの計算が走っている");
            PixelProcessor.ReleaseWorkBuffers();
            WorkPools.Float.Return(WorkPools.Float.Rent(1 << 16));
            Assert.Greater(WorkPools.Float.FreeBytes, 0, "テストの前提: 空きが残っている");
            _win.SwitchSourceTexture(null);
            var sw = Stopwatch.StartNew();
            while (WorkPools.Float.FreeBytes > 0 && sw.ElapsedMilliseconds < 5000) {
                Thread.Sleep(10);
            }
            Assert.AreEqual(0, WorkPools.Float.FreeBytes, "テクスチャを外しても作業配列を持ち続けた");
        }

        // 裏のタブ(要素がパネルに付いていない)では、一定の間隔の写し直しを休む。表に戻ったら次の見回りで写す。UI の版が進んだ分は裏でも写す。
        [Test]
        public void TimedRefresh_RestsOnlyWhileTheWindowIsHidden() {
            Assert.IsNull(_win.rootVisualElement.panel, "テストの前提: 表示していないウィンドウ");
            Assume.That(IrocaPreviewWindow.IsShown, Is.False, "プレビューの別ウィンドウが見えている");
            var poll = typeof(IrocaWindow).GetMethod("PollShellVersion", Bf);
            var due = Field("_sectionsPollAt");
            void Settle() {
                Field("_shellVersion").SetValue(_win, Field("_uiStateVersion").GetValue(_win));
                Field("_shellBlocking").SetValue(_win, _win.IsJobBlockingUI);
                due.SetValue(_win, 0.0);
            }
            Settle();
            poll.Invoke(_win, null);
            Assert.AreEqual(0.0, (double)due.GetValue(_win), "見えていないのに、時間で写し直した");

            _win.BumpUiState();
            poll.Invoke(_win, null);
            Assert.Greater((double)due.GetValue(_win), 0.0, "見えていない間、状態の変化を写さなくなった");

            Settle();
            Mount(_win.rootVisualElement);
            Settle();
            poll.Invoke(_win, null);
            Assert.Greater((double)due.GetValue(_win), 0.0, "見えているのに、時間で写し直さない");
        }

        // マテリアルの値の読み直しは、入力の直後は待つ。手を止めれば読み直し、動かし続けていても待たせ過ぎない。
        [Test]
        public void MaterialColors_AreNotRereadRightAfterInput() {
            Assume.That(IrocaTween.AnyRunning, Is.False, "ほかの部品が動いている");
            var tex = _win.SourceTexture;
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex, color = new Color(0.5f, 0.6f, 0.7f) };
            var go = new GameObject("iroca_shell_state_material_test");
            try {
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                _win.SwitchSourceTexture(null);
                _win.RefreshSections();
                _win.SwitchSourceTexture(tex);
                _win.RefreshMaterialColors(outsideGui: true);
                var first = _win.AppearanceReport;
                Assert.IsNotNull(first, "テストの前提: マテリアルの色が読める");
                void At(double sinceRead, double sinceInput) {
                    double now = EditorApplication.timeSinceStartup;
                    Field("_materialColorsReadAt").SetValue(_win, now - sinceRead);
                    Field("_lastInputAt").SetValue(_win, now - sinceInput);
                    _win.RefreshMaterialColors(outsideGui: true);
                }
                At(sinceRead: 1.0, sinceInput: 0.0);
                Assert.AreSame(first, _win.AppearanceReport, "入力の直後に読み直した");
                At(sinceRead: 1.0, sinceInput: 5.0);
                var second = _win.AppearanceReport;
                Assert.AreNotSame(first, second, "手を止めても読み直さない");
                At(sinceRead: 10.0, sinceInput: 0.0);
                Assert.AreNotSame(second, _win.AppearanceReport, "入力が続く間、いつまでも読み直さない");
            } finally {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
            }
        }

        // マスクの欄は、開く動きが高さを測る前にメッシュを探し終える(後から文の行数が変わると、下の欄が動く)。
        [Test]
        public void OpeningTheMaskSection_FinishesTheMeshSearchFirst() {
            _win._maskView.maskFoldout = false;
            _win.RefreshSections();
            var parts = _win._maskView.MeshParts;
            parts.Research();
            Assert.IsTrue(parts.Searching, "テストの前提: まだ探していない");
            var section = _win.rootVisualElement.Q<MaskSection>("iroca-mask");
            Mount(section);
            section.Q<Foldout>("iroca-mask-foldout").value = true;
            Assert.IsFalse(parts.Searching, "開いた後に探す(結果で文の行数が変わる)");
            Assert.AreEqual(WrappedText.Of(Localization.MeshStatusNone), section.Q<Label>("iroca-mesh-status").text,
                "開き始めたときに、状態の文が結果になっていない");
        }

        // 自動保存に失敗し始めたとき、帯の隠れている「広げる」の間だけ 1 回知らせる。
        [TestCase(true)]
        [TestCase(false)]
        public void AutosaveFailure_IsToldOnceWhileExpanded(bool expanded) {
            var notification = typeof(EditorWindow).GetField("m_Notification", Bf);
            Assume.That(notification, Is.Not.Null, "この Unity では通知の文を読めない");
            if (expanded) {
                Expand();
            }
            string Shown() => (notification.GetValue(_win) as GUIContent)?.text;
            var saved = typeof(IrocaWindow).GetMethod("OnSavedInBackground", Bf);
            notification.SetValue(_win, null);
            try {
                saved.Invoke(_win, new object[] { false });
                Assert.AreEqual(expanded, !string.IsNullOrEmpty(Shown()), "広げている間だけ知らせる");
                notification.SetValue(_win, null);
                saved.Invoke(_win, new object[] { false });
                Assert.IsTrue(string.IsNullOrEmpty(Shown()), "失敗が続く間に、また知らせた");
            } finally {
                saved.Invoke(_win, new object[] { true });
            }
            Assert.IsFalse(_win.LastSaveFailed);
        }
    }
}
