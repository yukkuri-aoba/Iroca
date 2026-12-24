// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// スポイト位置（ColorZone.sampleUV）が Undo/Redo で sampleColor と対で戻るか。
    /// 位置は自動調整が AI 提案の証拠を取るアンカーで、消えると次の自動調整が何も知らせずに
    /// 「スポイト位置なし」の導出に切り替わる。以前は Undo の外に置いて色の食い違いで
    /// 無効化していたため、Ctrl+Y で色だけ戻って位置が失われていた。
    /// Undo の書き戻しは Unity のシリアライザが行うので、実機でしか検査できない。
    /// </summary>
    public class SampleUvUndoTests {
        private static readonly Color Red = new Color(0.8f, 0.2f, 0.2f);
        private static readonly Color Blue = new Color(0.2f, 0.3f, 0.9f);
        private static readonly Vector2 Uv1 = new Vector2(0.25f, 0.75f);
        private static readonly Vector2 Uv2 = new Vector2(0.6f, 0.1f);

        private IrocaEditingDocument _host;
        private EditingSession _editing;

        [SetUp]
        public void SetUp() {
            _host = ScriptableObject.CreateInstance<IrocaEditingDocument>();
            _editing = new EditingSession(_host);
            var z = new ColorZone { name = "服" };
            z.EnsureId();
            _host.session.zones.Add(z);
            Undo.ClearUndo(_host);
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearUndo(_host);
            _editing.Masks.Clear();
            _editing.MaskHistory.Clear();
            Object.DestroyImmediate(_host);
        }

        // 毎回リストから引き直す（Undo の書き戻しでインスタンスが作り直されても追える）。
        private ColorZone Zone => _host.session.zones[0];

        // 操作ごとに Undo グループを分ける（同じグループだと 1 ステップに合流する）。
        private void Pick(Color c, Vector2 uv) {
            Undo.IncrementCurrentGroup();
            _editing.ApplySample(Zone, c, uv);
            Undo.IncrementCurrentGroup();
        }

        [Test]
        public void Redo_RestoresPositionWithColor() {
            Pick(Red, Uv1);
            Undo.PerformUndo();
            Assert.IsFalse(Zone.HasSampleUV, "Undo で位置も取る前へ戻る");
            Assert.IsFalse(Zone.sampleColorSet);

            Undo.PerformRedo();
            Assert.AreEqual(Red, Zone.sampleColor);
            Assert.IsTrue(Zone.HasSampleUV, "Redo で色と一緒に位置も戻る");
            Assert.AreEqual(Uv1, Zone.sampleUV);
        }

        [Test]
        public void Undo_RestoresPreviousPosition() {
            Pick(Red, Uv1);
            Pick(Blue, Uv2);
            Undo.PerformUndo();
            Assert.AreEqual(Red, Zone.sampleColor);
            Assert.AreEqual(Uv1, Zone.sampleUV, "ひとつ前のスポイト位置へ戻る（消えない）");
        }

        [Test]
        public void SameColorRepick_MovesPositionUndoably() {
            Pick(Red, Uv1);
            Pick(Red, Uv2); // 同じ色を別の島でスポイトし直す
            Assert.AreEqual(Uv2, Zone.sampleUV);
            Undo.PerformUndo();
            Assert.AreEqual(Uv1, Zone.sampleUV, "位置だけの変更も 1 ステップで戻る");
            Undo.PerformRedo();
            Assert.AreEqual(Uv2, Zone.sampleUV);
        }

        // 包絡ゲートの無い連続領域のゾーンでも、位置だけを変えたらプレビューを作り直す(位置は離れた半透明の島を
        // 落とす段の「残す起点」にも使われる。点検 選-2。Core は 33f164bf)。連続領域でなければ作り直さない。
        [Test]
        public void PositionOnlyRepick_WithoutGates_AsksForAPreviewInFloodFillMode() {
            Assume.That(Zone.shadowValueFloor == 0f && Zone.partSatCeiling == 0f && Zone.partHueBand == 0f,
                "テストの前提: 包絡ゲートが無い");
            Zone.mode = SelectionMode.ColorPick;
            Zone.useFloodFill = true;
            Pick(Red, Uv1);
            int changed = 0;
            _editing.Changed += c => {
                if (c == EditChange.Content) {
                    changed++;
                }
            };

            Undo.IncrementCurrentGroup();
            Assert.IsTrue(_editing.ApplySample(Zone, Red, Uv2), "連続領域なのに、位置だけの変更でプレビューを作り直さない");
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(1, changed, "編集を知らせていない");

            Zone.useFloodFill = false;
            Undo.IncrementCurrentGroup();
            Assert.IsFalse(_editing.ApplySample(Zone, Red, Uv1), "連続領域でないなら、位置は出力に効かない");
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(1, changed);
            Assert.AreEqual(Uv1, Zone.sampleUV, "位置そのものは書く");
        }

        // サンプル色を取り直したら、前の部位の島から導いた値(内部サンプル・包絡ゲート・彩度天井・穴埋めの余白・
        // 照合の上限距離)を既定へ戻す(点検 自-3)。許容範囲は残す。Undo 1 回で色と一緒に戻る。同じ色を別の場所で
        // スポイトし直しただけなら残す。
        [Test]
        public void ColorRepick_ClearsTheValuesDerivedFromThePreviousIsland_AndUndoBringsThemBack() {
            Pick(Red, Uv1);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_host, "Auto-tune Zone");
            Zone.extraSamples.Add(new Color(0.6f, 0.1f, 0.1f));
            Zone.shadowValueFloor = 0.3f;
            Zone.partSatCeiling = 0.7f;
            Zone.partHueBand = 0.12f;
            Zone.chromaCeiling = 0.2f;
            Zone.holeFillMargin = 0.25f;
            Zone.matchCutoff = 0.06f;
            Zone.tolerance = 0.33f;
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();

            Pick(Red, Uv2);   // 同じ色を別の場所で: 残す
            Assert.AreEqual(0.3f, Zone.shadowValueFloor, "色が同じなら残す");

            Pick(Blue, Uv1);
            Assert.AreEqual(0, Zone.extraSamples.Count, "内部サンプル");
            Assert.AreEqual(0f, Zone.shadowValueFloor, "陰影の明度下限");
            Assert.AreEqual(0f, Zone.partSatCeiling, "別パーツの彩度上限");
            Assert.AreEqual(0f, Zone.partHueBand, "別パーツの色相幅");
            Assert.AreEqual(0f, Zone.chromaCeiling, "彩度天井");
            Assert.AreEqual(0f, Zone.holeFillMargin, "穴埋めの余白");
            Assert.AreEqual(0f, Zone.matchCutoff, "照合の上限距離");
            Assert.AreEqual(0.33f, Zone.tolerance, "許容範囲は残す");

            Undo.PerformUndo();
            Assert.AreEqual(Red, Zone.sampleColor);
            Assert.AreEqual(1, Zone.extraSamples.Count, "Undo で内部サンプルも戻る");
            Assert.AreEqual(0.3f, Zone.shadowValueFloor);
            Assert.AreEqual(0.7f, Zone.partSatCeiling);
            Assert.AreEqual(0.12f, Zone.partHueBand);
            Assert.AreEqual(0.2f, Zone.chromaCeiling);
            Assert.AreEqual(0.25f, Zone.holeFillMargin);
            Assert.AreEqual(0.06f, Zone.matchCutoff);
        }

        // 許容範囲を手で動かしたら照合の上限距離を外す(ColorZone.SetToleranceManually)。ウィンドウのスライダーと同じく、
        // 記録(Undo.RecordObject)してから書くと、Undo 1 回で許容範囲と上限がそろって戻る。
        [Test]
        public void ManualToleranceChange_ClearsMatchCutoff_AndUndoBringsBothBack() {
            Pick(Red, Uv1);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_host, "Auto-tune Zone");
            Zone.tolerance = 0.3f;
            Zone.matchCutoff = 0.06f;
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();

            Undo.RecordObject(_host, "Iroca Edit");
            Zone.SetToleranceManually(0.45f);
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            Assert.AreEqual(0.45f, Zone.tolerance);
            Assert.AreEqual(0f, Zone.matchCutoff, "手で動かしたら上限を外す");

            Undo.PerformUndo();
            Assert.AreEqual(0.3f, Zone.tolerance, "Undo で許容範囲が戻る");
            Assert.AreEqual(0.06f, Zone.matchCutoff, "同じ Undo で上限も戻る");
        }

        [Test]
        public void UnrelatedUndo_KeepsPosition() {
            Pick(Red, Uv1);
            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_host, "Iroca Edit");
            Zone.tolerance = 0.4f;
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual(Uv1, Zone.sampleUV, "色に触れない Undo では位置が残る");
            Undo.PerformRedo();
            Assert.AreEqual(Uv1, Zone.sampleUV);
        }

        [Test]
        public void UndoZoneRemoval_RestoresPosition() {
            Pick(Red, Uv1);
            Undo.IncrementCurrentGroup();
            Assert.IsTrue(_editing.RemoveZoneAt(0));
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual(1, _host.session.zones.Count);
            Assert.AreEqual(Uv1, Zone.sampleUV, "削除を戻したゾーンに位置も戻る");
        }

        // ─── 永続化 ───

        [Test]
        public void Preset_CarriesSamplePosition_AndKeepsTheEditingOne() {
            // プリセットにも位置を書く（同じテクスチャへ読み直したとき、保存したときと同じ出力に戻るように）。
            Pick(Red, Uv1);
            var preset = new IrocaPresetData { zones = _host.session.zones.ConvertAll(z => z.Clone()) };
            var back = JsonUtility.FromJson<IrocaPresetData>(JsonUtility.ToJson(preset));
            Assert.AreEqual(Uv1, back.zones[0].sampleUV);
            Assert.AreEqual(Red, back.zones[0].sampleColor);
            Assert.AreEqual(Uv1, Zone.sampleUV, "編集中の位置はそのまま");
        }

        [Test]
        public void PresetLoad_KeepsSamplePositionOnlyOnTheSameTexture() {
            // 位置はそのテクスチャ上の位置なので、別のテクスチャ・どのテクスチャのものか分からないプリセットでは外す（起点と同じ条件）。
            var assets = TestAssets.Create();
            try {
                string path = Path.Combine(TestAssets.Abs(assets.Folder), "with-uv.json");
                var z = new ColorZone { sampleColor = Red, sampleUV = Uv1 };
                var data = new IrocaPresetData { sourceTextureGuid = "tex-a", zones = { z } };
                Assert.IsTrue(PresetStore.SaveToPath(path, data));
                StringAssert.Contains("sampleUV", File.ReadAllText(path));

                var loaded = PresetStore.Load(path);
                Assert.AreEqual(Uv1, loaded.zones[0].sampleUV, "読み込みだけでは外さない");
                var same = IrocaSessionState.CreateDefault();
                PresetApplier.ApplyZonesAndSettings(loaded, same, "tex-a");
                Assert.AreEqual(Uv1, same.zones[0].sampleUV, "同じテクスチャでは残す");
                Assert.AreEqual(Red, same.zones[0].sampleColor);

                var other = IrocaSessionState.CreateDefault();
                PresetApplier.ApplyZonesAndSettings(PresetStore.Load(path), other, "tex-b");
                Assert.IsFalse(other.zones[0].HasSampleUV, "別のテクスチャへ位置を運んだ");
                Assert.AreEqual(Red, other.zones[0].sampleColor, "色は残す");
            } finally { assets.Dispose(); }
        }

        [Test]
        public void Session_KeepsSamplePosition() {
            // セッションはテクスチャ単位なので位置も持ち越す（開き直しても自動調整が AI 提案を使える）。
            var s = IrocaSessionState.CreateDefault();
            s.zones.Add(new ColorZone { sampleColor = Red, sampleUV = Uv1 });
            var back = JsonUtility.FromJson<IrocaSessionState>(JsonUtility.ToJson(s));
            Assert.AreEqual(Uv1, back.zones[0].sampleUV);

            // 位置を持たない旧セッション JSON は「位置なし」で読める。
            var legacy = JsonUtility.FromJson<IrocaSessionState>("{\"zones\":[{\"name\":\"z\"}]}");
            Assert.IsFalse(legacy.zones[0].HasSampleUV);
        }
    }
}
