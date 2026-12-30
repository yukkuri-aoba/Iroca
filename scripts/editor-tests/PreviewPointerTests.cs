// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// 画像の上の操作(PreviewView の入力)。ウィンドウは表示しないので、枠の入力のうち OnGUI の外でも呼べる所(押す・動かす・離す・
    /// どこを掴めるか)を直に呼ぶ。カーソルの形とイベントの届き方は、実機で確かめる。
    /// </summary>
    public class PreviewPointerTests {
        private const int W = 64, H = 48;
        private const int HotId = 4242;
        private static readonly Vector2 PressUv = new Vector2(0.75f, 0.5f);
        private static readonly Vector2 PressAt = new Vector2(50f, 50f);

        private TestAssets _assets;
        private string _prefKey;
        private string _prefBefore;
        private bool _autoTuneBefore;
        private IrocaWindow _win;
        private readonly List<string> _guids = new List<string>();

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _autoTuneBefore = IrocaWindow.AutoTuneOnPick;
            IrocaWindow.AutoTuneOnPick = false;
            GUIUtility.hotControl = 0;
        }

        [TearDown]
        public void TearDown() {
            if (_win != null) {
                Undo.ClearUndo(_win);
                Object.DestroyImmediate(_win);
                _win = null;
            }
            GUIUtility.hotControl = 0;
            IrocaWindow.AutoTuneOnPick = _autoTuneBefore;
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var guid in _guids) {
                    foreach (var f in Directory.GetFiles(dir, guid + "*")) {
                        File.Delete(f);
                    }
                }
            }
            _guids.Clear();
            _assets.Dispose();
        }

        private PreviewView View => _win.Preview;
        private ColorZone Zone => _win.Session.zones[0];

        private Texture2D WriteTexture(string name) {
            var px = new Color32[W * H];
            for (int i = 0; i < px.Length; i++) {
                px[i] = i % W < W / 2 ? new Color32(200, 40, 40, 255) : new Color32(40, 90, 200, 255);
            }
            string path = _assets.WritePng(name, px, W, H);
            _guids.Add(AssetDatabase.AssetPathToGUID(path));
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // ウィンドウを作り、結果を 1 枚表示できる所まで進める。
        private void Open() {
            var tex = WriteTexture("pointer");
            EditorPrefs.SetString(_prefKey, _guids[0]);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreSame(tex, _win.SourceTexture, "窓がテスト用のテクスチャを開いていない");
            var zone = new ColorZone {
                name = "red",
                sampleColor = new Color(0.78f, 0.16f, 0.16f),
                sampleColorSet = true,
                targetColor = new Color(0.10f, 0.60f, 0.60f),
                targetColorSet = true,
                tolerance = 0.25f,
                useFloodFill = true,
            };
            zone.EnsureId();
            _win.Session.zones.Clear();
            _win.Session.zones.Add(zone);
            ShowResult();
            View.SetFrame(new Vector2(100f, 100f), Vector2.zero);
            View.previewZoom = 4f;
        }

        private void ShowResult() {
            View.GeneratePreviewAsync();
            var watch = Stopwatch.StartNew();
            int idle = 0;
            while (idle < 3) {
                Assert.Less(watch.Elapsed.TotalSeconds, 60, "プレビューが終わらない");
                PreviewJobMainThread.Drain();
                idle = View.IsGenerating ? 0 : idle + 1;
                Thread.Sleep(2);
            }
            View.ApplyPendingResults();
            Assert.IsTrue(View.HasFrameForCurrentTexture, "前提: 今のテクスチャの結果を出している");
        }

        private Vector2 Pan => (Vector2)typeof(PreviewView).GetField("_pan", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(View);

        private void Press(PreviewView.PickTool tool) {
            View.BeginPick(tool, PressUv, PressAt, HotId);
            Assert.IsTrue(View.PickPressed);
            Assert.AreEqual(HotId, GUIUtility.hotControl, "押している間、マウスを掴んでいない");
        }

        private void AssertReleased() {
            Assert.IsFalse(View.PickPressed, "押したままになっている");
            Assert.AreEqual(0, GUIUtility.hotControl, "hotControl が残っている(以降のクリックが効かない)");
        }

        // 押した瞬間には決めず、離したときに「押した位置」の色を取る。
        [Test]
        public void Eyedropper_TakesThePressedPoint_OnRelease() {
            Open();
            var before = Zone.sampleColor;
            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            Assert.AreEqual(before, Zone.sampleColor, "押した瞬間に色を取った");

            View.DragPick(PressAt + new Vector2(3f, 3f), new Vector2(3f, 3f), canPan: true);
            Assert.IsTrue(View.ReleasePick(W, H), "しきい値より小さいずれで、色を取らない");
            AssertReleased();
            Assert.AreEqual(PressUv, Zone.sampleUV, "押した位置で取っていない");
            Assert.Greater(Zone.sampleColor.b, Zone.sampleColor.r, "押した位置(青)の色を取っていない");
            Assert.IsNull(_win.EyedropperZoneId, "取った後も構えたまま");
        }

        // はみ出しているときのドラッグは移動になり、色は取らず、スポイトは構えたまま。
        [Test]
        public void Eyedropper_DragPansTheZoomedImage_AndStaysArmed() {
            Open();
            var before = Zone.sampleColor;
            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            View.DragPick(PressAt + new Vector2(10f, 0f), new Vector2(10f, 0f), canPan: true);
            Assert.AreEqual(10f, Pan.x, 0.01f, "しきい値までの分が動いていない(掴んだ点がカーソルから離れる)");
            View.DragPick(PressAt, new Vector2(-10f, 0f), canPan: true);
            Assert.AreEqual(0f, Pan.x, 0.01f, "移動が続いていない");
            Assert.IsFalse(View.ReleasePick(W, H), "移動した後に(押した所へ戻って離しても)色を取った");
            AssertReleased();
            Assert.AreEqual(before, Zone.sampleColor);
            Assert.AreEqual(Zone.id, _win.EyedropperZoneId, "移動しただけで武装が解けた");
        }

        // 画像が枠に収まっているときは動かせないので、どれだけ動いても離したら取る。
        [Test]
        public void Eyedropper_DragOverAFittingImage_StillTakesTheColor() {
            Open();
            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            View.DragPick(PressAt + new Vector2(40f, 0f), new Vector2(40f, 0f), canPan: false);
            Assert.IsTrue(View.ReleasePick(W, H));
            Assert.AreEqual(PressUv, Zone.sampleUV);
        }

        // はみ出していても、動かせない向き(もう端まで動かしてある)へずれただけなら、クリックとして取る。
        [Test]
        public void Eyedropper_DragThatCannotMoveTheImage_StillTakesTheColor() {
            Open();
            while (View.PanBy(new Vector2(500f, 0f))) {
            }
            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            View.DragPick(PressAt + new Vector2(12f, 0f), new Vector2(12f, 0f), canPan: true);
            Assert.IsTrue(View.ReleasePick(W, H), "色も取らず、画像も動かなかった");
            AssertReleased();
        }

        // シード指定も同じ作り。
        [Test]
        public void SeedPick_WorksTheSameWay() {
            Open();
            _win.ArmSeedPick(Zone.id);
            Press(PreviewView.PickTool.Seed);
            Assert.IsFalse(ZoneEdits.HasFloodFillSeed(Zone), "押した瞬間に置いた");
            View.DragPick(PressAt + new Vector2(20f, 0f), new Vector2(20f, 0f), canPan: true);
            Assert.IsFalse(View.ReleasePick(W, H));
            Assert.IsFalse(ZoneEdits.HasFloodFillSeed(Zone), "移動しただけで置いた");
            Assert.AreEqual(Zone.id, _win.SeedPickZoneId);

            Press(PreviewView.PickTool.Seed);
            Assert.IsTrue(View.ReleasePick(W, H));
            AssertReleased();
            Assert.AreEqual(PressUv, Zone.seedUV);
            Assert.IsNull(_win.SeedPickZoneId);
        }

        // 押している間に武装が解けたら(Esc・ブラシ)、離した知らせを待たずにマウスを放す。
        [Test]
        public void DisarmingWhilePressed_ReleasesTheMouse() {
            Open();
            var before = Zone.sampleColor;
            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            View.WatchPick();
            Assert.IsTrue(View.PickPressed, "押しているだけでやめた");
            _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape);
            View.WatchPick();
            AssertReleased();

            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            _win._maskView.ActivateBrush(erase: false);
            Assert.IsFalse(View.ReleasePick(W, H), "ブラシに替えた後に色を取った");
            AssertReleased();
            _win._maskView.DeactivateBrush();
            Assert.AreEqual(before, Zone.sampleColor);

            _win.ArmEyedropper(Zone.id);
            Press(PreviewView.PickTool.Eyedropper);
            View.Suspend();
            AssertReleased();
        }

        // 「元を表示」のまま色を取ったら結果の表示へ戻す。結果も見えている見せ方は替えない。
        [Test]
        public void TakingAColor_LeavesTheOriginalView_ButKeepsTheOthers() {
            Open();
            foreach (PreviewMode mode in System.Enum.GetValues(typeof(PreviewMode))) {
                View.SetMode(mode);
                _win.ArmEyedropper(Zone.id);
                Assert.AreEqual(mode, View.Mode, "構えただけで見せ方が替わった");
                Press(PreviewView.PickTool.Eyedropper);
                Assert.IsTrue(View.ReleasePick(W, H));
                Assert.AreEqual(mode == PreviewMode.Original ? PreviewMode.Result : mode, View.Mode);
            }
        }

        // 別のテクスチャへ切り替えたら「元を表示」を持ち越さない。線での比較は残す。
        [Test]
        public void SwitchingTexture_LeavesTheOriginalView() {
            Open();
            View.SetMode(PreviewMode.Original);
            _win.SwitchSourceTexture(WriteTexture("pointer_other"));
            ShowResult();
            Assert.AreEqual(PreviewMode.Result, View.Mode, "前のテクスチャの「元を表示」が残っている");

            View.SetMode(PreviewMode.Split);
            _win.SwitchSourceTexture(WriteTexture("pointer_third"));
            ShowResult();
            Assert.AreEqual(PreviewMode.Split, View.Mode, "線での比較まで戻した");
        }

        // 開き直し・再読み込みの後へは「元を表示」を持ち越さない(保存しない)。
        [Test]
        public void OriginalView_IsNotSaved() {
            string json = JsonUtility.ToJson(new PreviewView { originalMode = true, splitMode = true });
            StringAssert.Contains("splitMode", json, "前提: 線での比較は保存される");
            StringAssert.DoesNotContain("originalMode", json);
        }

        // 見比べの線: スポイト・シード指定の間は線も札も掴めず、ブラシの間は札だけ掴める。
        [TestCase(true, true, false, false, true)]
        [TestCase(false, true, false, false, true)]
        [TestCase(false, false, false, false, false)]
        [TestCase(true, true, true, false, false)]
        [TestCase(false, true, true, false, false)]
        [TestCase(true, true, false, true, true)]
        [TestCase(false, true, false, true, false)]
        public void SplitLine_GivesWayToTheTools(bool onTag, bool onLine, bool picking, bool painting, bool expected) {
            Assert.AreEqual(expected, PreviewView.SplitTakesPress(onTag, onLine, picking, painting));
        }

        // 線は画像の中の割合で覚える。同じ画像の点を指せば、拡大して画像が枠より大きくなっても同じ値になる。
        [Test]
        public void SplitLine_IsAFractionOfTheWholeImage() {
            var fitted = new Rect(100f, 0f, 400f, 400f);
            var zoomed = new Rect(-300f, -200f, 1600f, 1600f);
            Assert.AreEqual(0.25f, PreviewView.SplitAt(fitted, 100f, 500f, 200f), 1e-5f);
            Assert.AreEqual(0.25f, PreviewView.SplitAt(zoomed, 0f, 600f, 100f), 1e-5f);
            // 見えている幅の外へは引けない。
            Assert.AreEqual(300f / 1600f, PreviewView.SplitAt(zoomed, 0f, 600f, -50f), 1e-5f);
        }

        // Mac の Control+クリック(右クリック)では塗らない。Windows・Linux の Ctrl は今までどおり塗る。
        [Test]
        public void ControlClickOnMac_DoesNotPaint() {
            var e = new Event { type = EventType.MouseDown, button = 0 };
            Assert.IsTrue(PreviewView.IsPaintPress(e, isMac: true));
            e.control = true;
            Assert.IsFalse(PreviewView.IsPaintPress(e, isMac: true));
            Assert.IsTrue(PreviewView.IsPaintPress(e, isMac: false));
            e.control = false;
            e.alt = true;
            Assert.IsFalse(PreviewView.IsPaintPress(e, isMac: false), "Alt は移動に譲る");
        }

        // AI 提案の待ち: 画像の解析の間だけ、進みを 5% 刻みで添える。
        [Test]
        public void AiWaitText_ShowsTheProgressWhileAnalyzing() {
            var svc = new FakeMaskSuggestService { phase = MaskSuggestPhase.Encoding, progress = 0.43f };
            Assert.AreEqual(string.Format(Localization.PreviewModeAiProgressFormat, 40), PreviewView.AiWaitText(svc));
            svc.progress = 0f;
            Assert.AreEqual(Localization.PreviewModeAi, PreviewView.AiWaitText(svc), "進みが分からない間に 0% と出す");
            svc.progress = 0.43f;
            svc.phase = MaskSuggestPhase.Decoding;
            Assert.AreEqual(Localization.PreviewModeAi, PreviewView.AiWaitText(svc));
            Assert.AreEqual(Localization.PreviewModeAi, PreviewView.AiWaitText(null));
            for (int i = 0; i <= 20; i++) {
                Assert.AreEqual(i * 5, PreviewView.AiProgressPercent(i / 20f), "刻みちょうどの値が 1 つ下へ落ちる");
            }
        }

        // Scene のクリックの塗り: 濃さが変わらない間は薄め始める時刻まで待ち、薄め始めたら待たない。
        [Test]
        public void SceneFill_WaitsUntilTheFadeStarts() {
            float held = PreviewView.SceneFillAlphaAt(0.0, out double wait);
            Assert.AreEqual(1.0, wait, 1e-6);
            Assert.AreEqual(held, PreviewView.SceneFillAlphaAt(0.75, out wait), 1e-6f, "待っている間に濃さが変わる");
            Assert.AreEqual(0.25, wait, 1e-6);
            float fading = PreviewView.SceneFillAlphaAt(1.5, out wait);
            Assert.AreEqual(0.0, wait);
            Assert.That(fading, Is.GreaterThan(0f).And.LessThan(held));
            Assert.AreEqual(0f, PreviewView.SceneFillAlphaAt(2.0, out _), 1e-6f);
        }
    }
}
