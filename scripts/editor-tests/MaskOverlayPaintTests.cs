// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// ブラシで塗っている間のマスクの重ね表示(<see cref="MaskPaintView"/>)。塗った円が離す前から見えること、画面に出ない全体用を
    /// 上げるのを後回しにしても、見えるときに取りこぼさないこと。画素はテクスチャの CPU 側の中身で見る(-nographics でも回る)。
    /// </summary>
    public class MaskOverlayPaintTests {
        private const int W = 32, H = 32;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;   // null = キーが無かった
        private IrocaWindow _win;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            string path = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _guid = AssetDatabase.AssetPathToGUID(path);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            _win.Editing.Masks.Reset(W, H);
            _win._maskView.activeMaskTarget = -1;
            _win._maskView.editIncludeLayer = false;
            _win._maskView.brushEraseMode = false;
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearAll();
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

        // マスクの無いところへの最初のひと塗り。どの円も、離す前から全体用・拡大表示用の両方に入っている。
        [TestCase(false, TestName = "FirstStroke_ShowsEveryStampBeforeRelease(Common)")]
        [TestCase(true, TestName = "FirstStroke_ShowsEveryStampBeforeRelease(Zone)")]
        public void FirstStroke_ShowsEveryStampBeforeRelease(bool zone) {
            var mv = _win._maskView;
            if (zone) {
                mv.activeMaskTarget = _win.Editing.AddZone();
            }
            BuildEmptyOverlays(mv);
            Assert.IsNull(Whole(mv, zone), "前提: 層が無ければテクスチャも無い");
            Assert.IsNull(Detail(mv, zone), "前提: 層が無ければテクスチャも無い");

            // 塗り始める前に予約した「層が無い」作り直しが、塗っている間に届く。
            mv.RebuildMaskOverlay(W, H);
            mv.RebuildDetailOverlay(W, H, 0, 0, W, H, W, H);
            Press(mv);
            mv.PaintMask(At(6, 6), 2f);
            mv.PaintMask(At(20, 20), 2f);
            Settle(mv);
            foreach (var tex in new[] { Whole(mv, zone), Detail(mv, zone) }) {
                Assert.IsNotNull(tex, "塗っているのに、重ね表示のテクスチャが無い");
                var px = tex.GetPixels32();
                Assert.Greater(px[6 * W + 6].a, 0, "塗り始めの円が見えない");
                Assert.Greater(px[20 * W + 20].a, 0, "次の円が見えない");
                Assert.AreEqual(0, px[6 * W + 20].a, "塗っていない所に色がある");
            }

            // 離した直後に、塗る前の作り直しの結果が当たって消えない。
            mv.FinishStroke();
            Settle(mv);
            Assert.IsNotNull(Whole(mv, zone), "離した直後に、塗った所が消えた");
            Assert.IsNotNull(Detail(mv, zone), "離した直後に、塗った所が消えた(拡大表示用)");
        }

        // 前からある層の作り直しを待っている間に塗り始めたときは、透明から始めない(前に塗った所が消えて見える)。
        [Test]
        public void FirstStroke_WhileExistingLayersAreLoading_DoesNotStartBlank() {
            var mv = _win._maskView;
            _win.Editing.Masks.WritableCommon().Set(3 * W + 3, true);
            mv.RebuildMaskOverlay(W, H);
            mv.maskDirty = false;
            Press(mv);
            mv.PaintMask(At(20, 20), 2f);
            Assert.IsNull(mv.maskOverlayTexture, "層があるのに、透明から始めた");
            Assert.IsTrue(mv.maskDirty, "作り直しを頼んでいない");
            Settle(mv);
            Assert.IsNotNull(mv.maskOverlayTexture, "作り直しが届かない");
            Assert.Greater(mv.maskOverlayTexture.GetPixels32()[3 * W + 3].a, 0, "前に塗った所が見えない");
            mv.FinishStroke();
        }

        // 拡大して塗っている間は全体用を上げずに持っておき、共通とゾーンを続けて塗っても、どちらも残っている。
        [Test]
        public void WholeOverlay_IsUploadedOnlyWhenDrawn_AndNeverForgotten() {
            var mv = _win._maskView;
            int zone = _win.Editing.AddZone();
            mv.activeMaskTarget = -1;
            BuildEmptyOverlays(mv);
            Press(mv);
            mv.PaintMask(At(6, 6), 2f);
            mv.FlushOverlayDirect();
            Assert.IsTrue(mv.WholeOverlayDirectPending(common: true), "拡大表示用と一緒に全体用まで上げた・忘れた");
            mv.FinishStroke();
            mv.activeMaskTarget = zone;
            Press(mv);
            mv.PaintMask(At(20, 20), 2f);
            mv.FlushOverlayDirect();
            Assert.IsTrue(mv.WholeOverlayDirectPending(common: false), "ゾーンの分を忘れた");
            Assert.IsTrue(mv.WholeOverlayDirectPending(common: true), "先に塗った共通の分を忘れた");
            mv.FlushWholeOverlayDirect();
            Assert.IsFalse(mv.WholeOverlayDirectPending(common: true) || mv.WholeOverlayDirectPending(common: false), "上げた後も残っている");
            mv.PaintMask(At(12, 20), 2f);
            mv.FinishStroke();
            Assert.IsTrue(mv.WholeOverlayDirectPending(common: false), "離したときに、上げていない分を忘れた");

            // 離した後の作り直しは全部を入れ替えて上げるので、後回しの分は残らない。
            mv.RebuildMaskOverlay(W, H);
            Settle(mv);
            Assert.IsFalse(mv.WholeOverlayDirectPending(common: false), "入れ替えた後も、前の直接書き込みが残っている");
            Assert.Greater(mv.maskOverlayTexture.GetPixels32()[6 * W + 6].a, 0);
            Assert.Greater(mv.zoneMaskOverlayTexture.GetPixels32()[20 * W + 20].a, 0);
        }

        // 全体用が画面に出るか: 切り出しが見えている範囲を覆っていれば出ない。動かして外れた・画像の端が見えているときも正しく決める。
        [Test]
        public void SeenOutside_IsTrueWheneverTheWholeOverlayShows() {
            var view = new Rect(0f, 0f, 400f, 300f);
            var image = new Rect(-1000f, -1000f, 3000f, 3000f);
            Assert.IsFalse(PreviewRenderer.SeenOutside(image, new Rect(-96f, -96f, 592f, 492f), view), "覆っているのに出ると見なした");
            Assert.IsTrue(PreviewRenderer.SeenOutside(image, new Rect(1f, -96f, 592f, 492f), view), "左が見えている");
            Assert.IsTrue(PreviewRenderer.SeenOutside(image, new Rect(-96f, 1f, 592f, 492f), view), "上が見えている");
            Assert.IsTrue(PreviewRenderer.SeenOutside(image, new Rect(-193f, -96f, 592f, 492f), view), "右が見えている");
            Assert.IsTrue(PreviewRenderer.SeenOutside(image, new Rect(-96f, -193f, 592f, 492f), view), "下が見えている");
            // 画像の端まで覆う切り出し(枠の余白には画像が無い)。
            var small = new Rect(50f, 40f, 200f, 200f);
            Assert.IsFalse(PreviewRenderer.SeenOutside(small, small, view), "画像の全部を覆っているのに出ると見なした");
            Assert.IsFalse(PreviewRenderer.SeenOutside(new Rect(900f, 0f, 50f, 50f), small, view), "枠の外の画像");
        }

        // ───────────── 手伝い ─────────────

        private static Texture2D Whole(MaskPaintView mv, bool zone) => zone ? mv.zoneMaskOverlayTexture : mv.maskOverlayTexture;
        private static Texture2D Detail(MaskPaintView mv, bool zone) => zone ? mv.detailZoneOverlayTexture : mv.detailMaskOverlayTexture;
        private static Vector2 At(int x, int y) => new Vector2((x + 0.5f) / W, (y + 0.5f) / H);

        // 押したところ(PreviewView.HandlePreviewPaintInput と同じ順)。
        private static void Press(MaskPaintView mv) {
            Undo.IncrementCurrentGroup();
            mv.isPainting = true;
            mv._maskStrokeStarted = false;
            mv.BeginStroke();
        }

        // 層が無い状態の重ね表示を作り終える(等倍の拡大表示用も、画像全体を範囲にして作る)。
        private static void BuildEmptyOverlays(MaskPaintView mv) {
            mv.RebuildMaskOverlay(W, H);
            mv.RebuildDetailOverlay(W, H, 0, 0, W, H, W, H);
            var watch = Stopwatch.StartNew();
            while (!mv.DetailOverlayMatches(W, H, 0, 0, W, H, W, H)) {
                Assert.Less(watch.Elapsed.TotalSeconds, 10, "拡大表示用の重ね表示が届かない");
                Settle(mv);
            }
        }

        // 走っている作り直しを受け取り、描画と同じように当てる。
        private static void Settle(MaskPaintView mv) {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 200) {
                PreviewJobMainThread.Drain();
                mv.ApplyPendingOverlay();
                mv.ApplyPendingDetailOverlay();
                Thread.Sleep(5);
            }
        }
    }
}
