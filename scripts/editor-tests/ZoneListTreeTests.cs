// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// ゾーンの列(ZoneListSection・ZoneCard。docs/ui-toolkit-migration.md の段 4)のツリーを組み、文書のゾーンが要素へ写ることと、
    /// 要素のコールバックが呼ぶウィンドウの入口が Undo 1 手で書くこと。ウィンドウは表示せず(パネルが無いので要素の値の変更はコールバックを呼ばない)、
    /// 入口を直に呼んで、写し直した要素を見る。要素とコールバックのつながりは、実機の入力の確かめ(dev_safe の scripts/ui_input_check の
    /// 段 4)で見る。
    /// </summary>
    public class ZoneListTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private LanguageMode _languageBefore;
        private IrocaWindow _win;

        [SetUp]
        public void SetUp() {
            _languageBefore = Localization.CurrentLanguage;
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_win, null);
        }

        [TearDown]
        public void TearDown() {
            Localization.CurrentLanguage = _languageBefore;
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

        private void AddZones(params string[] names) {
            foreach (var name in names) {
                Undo.IncrementCurrentGroup();
                int i = _win.Editing.AddZone();
                _win.Session.zones[i].name = name;
                Undo.IncrementCurrentGroup();
            }
        }

        private ZoneListSection Section {
            get {
                var s = _win.rootVisualElement.Q<ZoneListSection>("iroca-zones");
                Assert.IsNotNull(s, "ゾーンの列が組まれていない");
                return s;
            }
        }

        private ZoneCard Card(int index) {
            _win.RefreshSections();
            var cards = Section.Cards;
            Assert.Less(index, cards.Count, "カードが足りない");
            return cards[index];
        }

        private static T Q<T>(VisualElement root, string name) where T : VisualElement {
            var e = root.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        private string[] CardNames() {
            _win.RefreshSections();
            return Section.Cards.Select(c => c.Q<TextField>("iroca-zone-name").value).ToArray();
        }

        // ゾーンの数と順のとおりにカードが並び、名前・有効・色・値が写る。並べ替えてもカードの要素は作り直さない(欄のフォーカスと
        // 色のウィンドウの行き先がそのゾーンに付いたまま残る。ListView の行の使い回しでは別のゾーンを写した)。
        [Test]
        public void CardsMirrorZones_AndKeepTheirElementsWhenReordered() {
            AddZones("服", "靴", "帽子");
            var zones = _win.Session.zones;
            zones[1].enabled = false;
            zones[2].tolerance = 0.375f;
            CollectionAssert.AreEqual(new[] { "服", "靴", "帽子" }, CardNames());
            Assert.IsFalse(Card(1).Q<Toggle>("iroca-zone-enabled").value, "無効のゾーンの有効の印が立っている");
            Assert.AreEqual(0.375f, Card(2).Q<Slider>("iroca-zone-tolerance").value, 1e-6f, "許容範囲が写っていない");

            var hat = Card(2);
            Assert.IsTrue(_win.Editing.MoveZone(2, 0), "テストの前提: 並べ替えられる");
            CollectionAssert.AreEqual(new[] { "帽子", "服", "靴" }, CardNames(), "並べ替えがカードの順に写っていない");
            Assert.AreSame(hat, Card(0), "並べ替えでカードを作り直した");

            // 消すとカードが消え、Undo で戻る。
            Undo.IncrementCurrentGroup();
            _win.RemoveZoneFromCard(1);
            CollectionAssert.AreEqual(new[] { "帽子", "靴" }, CardNames());
            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { "帽子", "服", "靴" }, CardNames(), "Undo で消したゾーンのカードが戻らない");
        }

        // 値を書く入口は、書く前に文書の Undo を記録する(1 回の Undo で戻る)。許容範囲は自動調整の入れた照合の上限距離も外す。
        [Test]
        public void Entries_WriteWithOneUndoStep() {
            AddZones("服");
            var zone = _win.Session.zones[0];
            zone.tolerance = 0.2f;
            zone.matchCutoff = 0.3f;

            Undo.IncrementCurrentGroup();
            _win.SetZoneTolerance(zone, 0.6f);
            Assert.AreEqual(0.6f, _win.Session.zones[0].tolerance, 1e-6f);
            Assert.AreEqual(0f, _win.Session.zones[0].matchCutoff, "手で動かした許容範囲が照合の上限距離を外していない");
            Assert.AreEqual(0.6f, Card(0).Q<Slider>("iroca-zone-tolerance").value, 1e-6f, "書いた値がスライダーに写っていない");
            Undo.PerformUndo();
            Assert.AreEqual(0.2f, _win.Session.zones[0].tolerance, 1e-6f, "1 回の Undo で許容範囲が戻らない");
            Assert.AreEqual(0.3f, _win.Session.zones[0].matchCutoff, 1e-6f, "1 回の Undo で照合の上限距離が戻らない");
            Assert.AreEqual(0.2f, Card(0).Q<Slider>("iroca-zone-tolerance").value, 1e-6f, "Undo がスライダーに写っていない");

            // スライダーのドラッグ(同じ押下の中で続けて書く)は 1 手にまとまる。
            Undo.IncrementCurrentGroup();
            _win.WriteZone(_win.Session.zones[0], z => z.valueBlend = 0.3f);
            _win.WriteZone(_win.Session.zones[0], z => z.valueBlend = 0.4f);
            _win.WriteZone(_win.Session.zones[0], z => z.valueBlend = 0.5f);
            Assert.AreEqual(0.5f, Card(0).Q<Slider>("iroca-zone-pattern-preserve").value, 1e-6f);
            Undo.PerformUndo();
            Assert.AreEqual(1f, _win.Session.zones[0].valueBlend, 1e-6f, "続けた書き込みが 1 回の Undo で戻らない");

            Undo.IncrementCurrentGroup();
            _win.WriteZone(_win.Session.zones[0], z => z.name = "上着");
            Assert.AreEqual("上着", Card(0).Q<TextField>("iroca-zone-name").value);
            Undo.PerformUndo();
            Assert.AreEqual("服", _win.Session.zones[0].name, "名前が 1 回の Undo で戻らない");

            Undo.IncrementCurrentGroup();
            var color = new Color(0.1f, 0.6f, 0.3f, 1f);
            _win.SetZoneTargetFromField(_win.Session.zones[0], color);
            Assert.AreEqual(color, Card(0).Q<UnityEditor.UIElements.ColorField>("iroca-zone-target-color").value);
            Undo.PerformUndo();
            Assert.AreNotEqual(color, _win.Session.zones[0].targetColor, "変更先カラーが 1 回の Undo で戻らない");
        }

        // ☰ で掴んで離すと並べ替わり(Undo 1 手)、同じ位置で離すと何もしない。
        [Test]
        public void Reorder_ByDragEntry() {
            AddZones("服", "靴", "帽子");
            Undo.IncrementCurrentGroup();
            _win.BeginZoneDrag(0);
            Assert.IsTrue(_win.IsDraggingZone);
            Assert.IsTrue(_win.EndZoneDrag(2), "並べ替えなかった");
            Assert.IsFalse(_win.IsDraggingZone, "離した後もドラッグが続いている");
            CollectionAssert.AreEqual(new[] { "靴", "帽子", "服" }, CardNames());
            Undo.PerformUndo();
            CollectionAssert.AreEqual(new[] { "服", "靴", "帽子" }, CardNames(), "並べ替えが 1 回の Undo で戻らない");

            _win.BeginZoneDrag(1);
            Assert.IsFalse(_win.EndZoneDrag(1), "同じ位置で離したのに並べ替えた");
            CollectionAssert.AreEqual(new[] { "服", "靴", "帽子" }, CardNames());
        }

        // 押せない操作は、押せない理由をツールチップに出す。
        [Test]
        public void DisabledControls_ExplainWhy() {
            AddZones("服");
            var zone = _win.Session.zones[0];
            zone.useFloodFill = true;
            zone.seedUV = new Vector2(-1f, -1f);
            zone.highlightRecovery = false;
            zone.detailFoldout = true;
            var card = Card(0);

            // 元の色を選んでいないので自動調整は押せない。
            var autoTune = Q<Button>(card, "iroca-zone-autotune");
            Assert.IsFalse(autoTune.enabledSelf, "元の色が無いのに自動調整が押せる");
            Assert.AreEqual(Localization.AutoTuneDisabledTooltip, autoTune.tooltip);

            var clear = Q<Button>(card, "iroca-zone-seed-clear");
            Assert.IsFalse(clear.enabledSelf, "シードが無いのに「消す」が押せる");
            Assert.AreEqual(Localization.FloodFillClearDisabledTooltip, clear.tooltip);

            var band = Q<Toggle>(card, "iroca-zone-highlight-band-expand");
            Assert.IsFalse(band.enabledSelf, "ハイライト補助がオフなのにハイライト帯の拡張が押せる");
            Assert.AreEqual(Localization.HighlightBandExpandDisabledTooltip, band.tooltip);

            bool applies = IrocaWindow.HoleFillMarginApplies(zone, _win.Session);
            var margin = Q<Slider>(card, "iroca-zone-hole-fill-margin");
            Assert.AreEqual(applies, margin.enabledSelf);
            Assert.AreEqual(IrocaWindow.HoleFillMarginTooltip(applies), margin.tooltip);

            // 元の色があれば押せ、ふつうの説明に戻る。
            zone.sampleColor = Color.red;
            zone.sampleColorSet = true;
            zone.seedUV = new Vector2(0.5f, 0.5f);
            zone.highlightRecovery = true;
            card = Card(0);
            Assert.IsTrue(autoTune.enabledSelf);
            Assert.AreEqual(ZoneCard.AutoTuneTooltipFor(zone), autoTune.tooltip);
            Assert.IsTrue(clear.enabledSelf);
            Assert.AreEqual(Localization.FloodFillClearTooltip, clear.tooltip);
            Assert.IsTrue(band.enabledSelf);
            Assert.AreEqual(Localization.HighlightBandExpandTooltip, band.tooltip);

            // 古いプリセットの、矩形で選ぶゾーン。元の色があっても自動調整は使えず、その理由を出す。
            zone.mode = SelectionMode.Rect;
            card = Card(0);
            Assert.IsFalse(autoTune.enabledSelf, "矩形で選ぶゾーンなのに自動調整が押せる");
            Assert.AreEqual(Localization.AutoTuneDisabledRectMode, autoTune.tooltip);
        }

        // 名前の欄は狭く、長い名前は後ろが欠けるので、ツールチップの 1 行目に全文を出す。名前が無ければ説明だけ。
        [Test]
        public void NameTooltip_ShowsTheFullName() {
            const string longName = "とても長いゾーンの名前 Very_Long_Zone_Name_2026_final";
            AddZones(longName, "");
            string tooltip = Q<TextField>(Card(0), "iroca-zone-name").tooltip;
            Assert.AreEqual(longName, tooltip.Split('\n')[0], "ツールチップの 1 行目に名前の全文が無い");
            StringAssert.EndsWith(Localization.ZoneNameTooltip, tooltip, "欄の説明が消えた");
            Assert.AreEqual(Localization.ZoneNameTooltip, Q<TextField>(Card(1), "iroca-zone-name").tooltip,
                "名前が無いのに空の行を足した");
        }

        // 表示の言語を切り替えると、文言が付け直される。
        [Test]
        public void LanguageSwitch_RetextsTheCards() {
            AddZones("服");
            foreach (var lang in new[] { LanguageMode.Japanese, LanguageMode.English, LanguageMode.Japanese }) {
                Localization.CurrentLanguage = lang;
                var card = Card(0);
                Assert.AreEqual(Localization.AutoTune, Q<Button>(card, "iroca-zone-autotune").text, $"{lang}: 自動調整");
                Assert.AreEqual(Localization.Tolerance, Q<Slider>(card, "iroca-zone-tolerance").label, $"{lang}: 許容範囲");
                Assert.AreEqual(Localization.ZoneDetailFoldout, Q<Foldout>(card, "iroca-zone-details").text, $"{lang}: 詳細設定");
                Assert.AreEqual(Localization.ZoneSoloTooltip, Q<Button>(card, "iroca-zone-solo").tooltip, $"{lang}: ソロ");
                Assert.AreEqual(Localization.AddColorWithEyedropper, Q<Button>(Section, "iroca-zones-add-color").text, $"{lang}: 色の追加");
            }
        }

        // 「+ 空のゾーン」はテクスチャを選ぶ前にも作れる(作ったゾーンは選んだテクスチャへ持ち越す。WindowUndoTests の
        // ZonesMadeWithoutTexture_AreCarriedToTheTexture)。
        [Test]
        public void AddEmpty_WorksBeforeATextureIsChosen() {
            var texture = _win.SourceTexture;
            _win.SwitchSourceTexture(null);
            Assert.IsNull(_win.SourceTexture, "テストの前提: テクスチャを選んでいない");
            _win.AddEmptyZoneFromCard();
            Assert.AreEqual(1, _win.Session.zones.Count, "テクスチャを選ぶ前に空のゾーンを作れない");
            Assert.AreEqual(0, _win.CurrentZoneIndex, "作ったゾーンを直す対象にしていない");
            Assert.AreEqual(1, CardNames().Length, "カードが出ない");
            _win.SwitchSourceTexture(texture);
            Assert.AreEqual(1, _win.Session.zones.Count, "作ったゾーンが持ち越されない");
        }

        // カードを押すとそのゾーンを直す対象にする。× は消すだけで、直す対象を替えない。
        [Test]
        public void PressingACard_MakesItCurrent_ButRemoveDoesNot() {
            AddZones("服", "靴", "帽子");
            var card = Card(1);
            card.Pressed(card);
            Assert.AreEqual(1, _win.CurrentZoneIndex, "押したカードが直す対象にならない");
            var hat = Card(2);
            hat.Pressed(Q<Button>(hat, "iroca-zone-remove"));
            Assert.AreEqual(1, _win.CurrentZoneIndex, "× を押したら直す対象が替わった");
        }

        // カードを押してから離すまでは、開くカードを替えない(押した瞬間に替えると、上のカードの本文が消えた分だけ、押したカードがマウスの
        // 下から逃げる)。余白を押したときも同じ(ポインタを捕捉する要素が無い)。直す対象は押した時に替わる。
        [Test]
        public void PressingACard_HoldsTheOpenCardsUntilRelease() {
            AddZones("服", "靴", "帽子");
            var card = Card(1);
            Assert.IsTrue(card.Pressed(card), "カードの余白を押したのに、直す対象にしなかった");
            Assert.IsFalse(card.Pressed(Q<Button>(card, "iroca-zone-remove")), "× を押したのに、直す対象にした");
            Section.BeginPress();
            Assert.IsTrue(Section.FieldsInUse(), "押している間に開くカードを替えうる");
            Assert.AreEqual(1, _win.CurrentZoneIndex);
            Section.EndPress();
            Assert.IsFalse(Section.FieldsInUse(), "離した後も待ったまま");
        }

        // 足したゾーン・欄の外(プレビューの右クリックなど)で選んだゾーンのカードは見せる。押したカードは見えているので動かさない。
        // 直すゾーンを選んだのではない変化(削除)でも動かさない。
        [Test]
        public void CardIsRevealed_OnlyWhenAddedOrChosenOutsideTheList() {
            AddZones("服", "靴", "帽子");
            _win.RefreshSections();
            var field = typeof(ZoneListSection).GetField("_revealKey", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "テストの前提: 見せるカードを持つ欄が無い");
            string Reveal() {
                _win.RefreshSections();
                return (string)field.GetValue(Section);
            }
            Section.StopMoving();
            Assert.IsNull(Reveal(), "何もしていないのにカードを見せようとした");

            var card = Card(1);
            card.Pressed(card);
            Assert.IsNull(Reveal(), "押したカードを見せようとした");

            _win._maskView.activeMaskTarget = 2;   // プレビューの右クリックの「直すゾーンを変える」と同じ
            Assert.AreEqual(_win.Session.zones[2].id, Reveal(), "欄の外で選んだゾーンのカードを見せない");
            Section.StopMoving();

            _win.RemoveZoneFromCard(2);
            Assert.IsNull(Reveal(), "消しただけで別のカードを見せようとした");

            _win.AddEmptyZoneFromCard();
            Assert.AreEqual(_win.Session.zones[_win.CurrentZoneIndex].id, Reveal(), "足したゾーンのカードを見せない");

            // 見せる前に別のカードを押したら、見せるのをやめる(後から寄せると、押したカードが逃げる)。
            card = Card(0);
            card.Pressed(card);
            Assert.IsNull(Reveal(), "別のカードを押したのに、前のカードを見せようとした");
        }

        // 並べ替えてから配置が決まるまでは、開くカードを替えない(見出しの位置が並べ替える前のもので、☰ で落としたカードが掴む前の場所へ
        // 引き戻される)。まだ配置されていないカード(足したばかり)は数えない。本物のドラッグは dev_safe の scripts/ui_layout_audit で見る。
        [Test]
        public void CardPlaces_AreStaleOnlyWhileTheOrderDiffers() {
            Assert.IsFalse(ZoneListSection.AnyOutOfOrder(new float[0]));
            Assert.IsFalse(ZoneListSection.AnyOutOfOrder(new[] { 0f, 28f, 56f }), "並びどおりなのに待つ");
            Assert.IsTrue(ZoneListSection.AnyOutOfOrder(new[] { 28f, 56f, 0f }), "下へ動かした直後に気付かない");
            Assert.IsTrue(ZoneListSection.AnyOutOfOrder(new[] { 56f, 0f, 28f }), "上へ動かした直後に気付かない");
            Assert.IsFalse(ZoneListSection.AnyOutOfOrder(new[] { 0f, 28f, float.NaN }), "足したばかりのカードで待つ");
            Assert.IsTrue(ZoneListSection.AnyOutOfOrder(new[] { 28f, float.NaN, 0f }), "足したカードを挟むと気付かない");
        }

        // 設定列を動かす先: 全部見えていれば動かさず、外にあれば入るところまで寄せる。入りきらなければ上端を合わせる。同じ所からもう一度
        // 決めても動かない(配置の途中で何度呼ばれても行き過ぎない)。
        [Test]
        public void ScrollTarget_ShowsTheCardAndStaysThere() {
            const float visible = 300f, content = 1000f;
            float To(float y, float top, float bottom) => IrocaWindow.ScrollYToShow(y, top, bottom, visible, content);
            Assert.AreEqual(100f, To(100f, 120f, 380f), "全部見えているのに動かした");
            Assert.AreEqual(280f, To(100f, 400f, 580f), "下にあるカードの下端まで見せない");
            Assert.AreEqual(50f, To(100f, 50f, 200f), "上にあるカードの上端まで見せない");
            Assert.AreEqual(400f, To(100f, 400f, 800f), "入りきらないカードの上端を合わせない");
            Assert.AreEqual(700f, To(100f, 900f, 1000f), "動ける範囲を越えた");
            Assert.AreEqual(0f, IrocaWindow.ScrollYToShow(-150f, 20f, 40f, visible, 200f), "中身が短いのに動かした");
            foreach (var (top, bottom) in new[] { (120f, 380f), (400f, 580f), (400f, 800f), (50f, 200f), (900f, 1000f) }) {
                float once = To(100f, top, bottom);
                Assert.AreEqual(once, To(once, top, bottom), "もう一度決めたら動いた");
            }
        }

        // ウィンドウが掴んでいると言うのに欄が何も掴んでいない(掴んだ途中でスクリプトを読み直して欄が作り直された・捕捉を失った通知が
        // 来なかった)ときも、次に ☰ を押せば掴める。
        [Test]
        public void StaleDrag_DoesNotBlockTheNextGrab() {
            AddZones("服", "靴", "帽子");
            _win.RefreshSections();
            _win.BeginZoneDrag(0);
            Assert.IsTrue(_win.IsDraggingZone, "テストの前提: 窓は掴んでいる");
            var card = Card(2);
            Section.BeginDrag(card, card.Handle, 0, Vector2.zero);
            Assert.AreEqual(2, _win.DraggingZoneIndex, "古い掴みが残って、押したカードを掴めない");
            _win.CancelZoneDrag();
            Assert.IsFalse(_win.IsDraggingZone);
        }

        // id の無いゾーン(古い保存)には id を付け、id が重なっていても、カードは 1 枚ずつ自分のゾーンを写す。
        [Test]
        public void MissingOrDuplicateIds_StillGiveOneCardPerZone() {
            AddZones("服", "靴", "帽子");
            var zones = _win.Session.zones;
            zones[0].id = null;
            _win.RefreshSections();
            Assert.IsFalse(string.IsNullOrEmpty(zones[0].id), "id の無いゾーンに id を付けていない");
            CollectionAssert.AreEqual(new[] { "服", "靴", "帽子" }, CardNames());

            zones[2].id = zones[1].id;
            CollectionAssert.AreEqual(new[] { "服", "靴", "帽子" }, CardNames(), "id が重なると、カードが別のゾーンを写した");
            Assert.AreEqual(3, Section.Cards.Count);
            Assert.AreEqual(2, Section.IndexOf(Card(2)), "id が重なると、カードが別のゾーンを指した");
            Assert.AreSame(zones[2], Card(2).Zone);
        }

        // 自動調整などのジョブの間は、ゾーンの欄を止める(押せない)。入口も書かない。
        [Test]
        public void Section_IsDisabledDuringAJob() {
            AddZones("服");
            _win.RefreshSections();
            var field = typeof(IrocaWindow).GetField("_autoTune", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "テストの前提: 自動調整の実行を持つ欄が無い");
            var refreshShell = typeof(IrocaWindow).GetMethod("RefreshShell", BindingFlags.Instance | BindingFlags.NonPublic);
            try {
                // 走っている自動調整の代わり(中身は使わない。IsJobBlockingUI は有無だけを見る)。
                field.SetValue(_win, System.Runtime.Serialization.FormatterServices.GetUninitializedObject(field.FieldType));
                Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: ジョブ中");
                refreshShell.Invoke(_win, null);
                Assert.IsFalse(Section.enabledSelf, "ジョブ中にゾーンの欄が押せる");
                _win.AddEmptyZoneFromCard();
                Assert.AreEqual(1, _win.Session.zones.Count, "ジョブ中に空のゾーンを足した");
            } finally {
                field.SetValue(_win, null);
            }
            refreshShell.Invoke(_win, null);
            Assert.IsTrue(Section.enabledSelf, "ジョブが終わっても欄が止まったまま");
        }

        // 欄を使っている間(色のウィンドウが出ている・本文の入力欄に打っている途中)は、畳む/開くを替えない(畳むと欄が押せなくなり、
        // 選んでいる色が何も知らせずに捨てられた。dev_safe の docs/uitk_migration/stage4_design.md の 7 章)。実際の色のウィンドウとの
        // つながりは dev_safe の scripts/ui_input_check の zone_picker_collapse で見る。
        [Test]
        public void ExpandedCard_DoesNotChangeWhileItsFieldsAreInUse() {
            Assert.AreEqual(2, ZoneListSection.ChooseExpanded(2, 0, false), "空いているのに開くカードを替えない");
            Assert.AreEqual(0, ZoneListSection.ChooseExpanded(2, 0, true), "使用中に開くカードを替えた");
            Assert.AreEqual(-1, ZoneListSection.ChooseExpanded(1, -1, true), "使用中に全部開いた状態からカードを畳んだ");
            AddZones("服", "靴");
            _win.RefreshSections();
            Assert.IsFalse(_win.ZoneFieldsInUse(), "何も使っていないのに使用中とした");
            Assert.DoesNotThrow(() => _win.ReleaseZoneFields(), "使っていないときに手放すと例外");
        }

        // 境の近くで案内の 1 行(最大 2 行で約 30px)が出入りしても、カードの畳み/開きが入れ替わらない。余裕を求めるのは畳んでいるとき
        // だけで、全部開いているカードは、収まる限り畳まない。
        [Test]
        public void CollapseDecision_DoesNotFlipOnSmallHeightChanges() {
            const float total = 400f;
            Assert.IsTrue(ZoneListSection.FitsWhenAllOpen(total, 400f, collapsedNow: false), "収まるのに畳んだ");
            Assert.IsFalse(ZoneListSection.FitsWhenAllOpen(total, 399f, collapsedNow: false), "収まらないのに開いたままにした");
            // 案内が消えて 28px 高くなっても、また出れば入らないので、畳んだままにする。
            Assert.IsFalse(ZoneListSection.FitsWhenAllOpen(total, 428f, collapsedNow: true), "境の近くで開いた(案内が戻るとまた畳まれる)");
            Assert.IsTrue(ZoneListSection.FitsWhenAllOpen(total, 430f, collapsedNow: true), "余裕があるのに畳んだまま");
        }

        // マウスのボタンを押している途中(スライダーのつまみを掴んでいるなど)も使用中。0.4.0 は hotControl で数えていた。UI Toolkit の
        // つまみは hotControl を立てずにパネルの捕捉で押している途中になる(IrocaWindow.PointerHeld。捕捉の側は PointerHeldTests)。
        // 表示していないウィンドウにはパネルが無いので、ここは IMGUI の側(hotControl)で入口がつながっていることを見る。掴んだまま今のゾーンが
        // 替わってもカードが畳まれないことは、実機の入力の確かめ(dev_safe の scripts/ui_input_check の zone_collapse_while_held)で見る。
        [Test]
        public void HoldingThePointer_CountsAsFieldsInUse() {
            AddZones("服", "靴");
            _win.RefreshSections();
            GUIUtility.hotControl = 0;
            Assert.IsFalse(_win.ZoneFieldsInUse(), "何も使っていないのに使用中とした");
            GUIUtility.hotControl = 12345;
            try {
                Assert.IsTrue(_win.ZoneFieldsInUse(), "押している途中を使用中と見ない");
            } finally {
                GUIUtility.hotControl = 0;
            }
            Assert.IsFalse(_win.ZoneFieldsInUse(), "離した後も使用中のまま");
        }

        // 前の選び方だけが読む欄は、新しい選び方のゾーンのカードでは隠れ、前の選び方のカードでは出る(同じ窓でカードごと)。
        // 隠しても値は変えない。選び方が替わったら(Undo・プリセット)追従する。
        [Test]
        public void ClassicOnlyFields_AreHiddenPerCard() {
            AddZones("新", "旧");
            var zones = _win.Session.zones;
            zones[0].selectionMethod = SelectionMethod.Material;
            zones[1].selectionMethod = SelectionMethod.Classic;
            foreach (var z in zones) {
                z.edgeSoftness = 0.3f;
                z.partHueBand = 0.2f;
                z.highlightRecovery = false;
                z.valueWeight = 0.7f;   // 開発者向けの重みの組は、既定と違う値があると出る
            }
            var expected = SelectionDefaults.ClassicOnlyZoneFields.Concat(SelectionDefaults.ClassicOnlyDeveloperZoneFields)
                .Where(f => f != nameof(ColorZone.matchCutoff))     // 欄の無い値
                .ToArray();
            var material = Card(0);
            var classic = Card(1);
            foreach (var card in new[] { material, classic }) {
                CollectionAssert.AreEquivalent(expected, card.ClassicOnlyElements.Keys, "一覧と隠す欄が食い違う");
            }
            foreach (var pair in material.ClassicOnlyElements) {
                Assert.AreEqual(DisplayStyle.None, pair.Value.style.display.value, $"新しい選び方で隠れていない: {pair.Key}");
            }
            foreach (var pair in classic.ClassicOnlyElements) {
                Assert.AreNotEqual(DisplayStyle.None, pair.Value.style.display.value, $"前の選び方で隠れている: {pair.Key}");
            }
            foreach (var name in new[] {
                "iroca-zone-use-flood-fill", "iroca-zone-shadow-desaturation", "iroca-zone-chroma-threshold",
                "iroca-zone-auto-recolor-anchor", "iroca-zone-group-selection", "iroca-zone-group-shadow",
            }) {
                Assert.AreNotEqual(DisplayStyle.None, Q<VisualElement>(material, name).style.display.value, $"効く欄が隠れている: {name}");
            }
            // ハイライトの小見出しは、下に出すもの(開発者向けの白寄せ合成)があるときだけ残る。
            var wash = Q<VisualElement>(material, "iroca-zone-dev-wash").style.display.value;
            Assert.AreEqual(wash, Q<Label>(material, "iroca-zone-group-highlight").style.display.value, "小見出しだけが残る");
            Assert.AreNotEqual(DisplayStyle.None, Q<Label>(classic, "iroca-zone-group-highlight").style.display.value);

            Assert.AreEqual(0.3f, zones[0].edgeSoftness, "隠した欄の値を変えた");
            Assert.AreEqual(0.2f, zones[0].partHueBand, "隠した欄の値を変えた");
            Assert.AreEqual(0.7f, zones[0].valueWeight, "隠した欄の値を変えた");
            Assert.IsFalse(zones[0].highlightRecovery, "隠した欄の値を変えた");

            Undo.IncrementCurrentGroup();
            _win.WriteZone(zones[0], z => z.selectionMethod = SelectionMethod.Classic);
            var softness = Q<Slider>(Card(0), "iroca-zone-edge-softness");
            Assert.AreNotEqual(DisplayStyle.None, softness.style.display.value, "選び方が替わっても隠れたまま");
            Undo.PerformUndo();
            softness = Q<Slider>(Card(0), "iroca-zone-edge-softness");
            Assert.AreEqual(DisplayStyle.None, softness.style.display.value, "Undo に追従しない");
        }

        // 範囲の選び方が違うので、範囲に関わる欄の説明も、カードのゾーンの選び方に合わせる(前の選び方の説明では、許容範囲を上げたときの動きなどが合わない)。
        [Test]
        public void Tooltips_FollowTheSelectionMethodOfTheZone() {
            AddZones("新", "旧");
            var zones = _win.Session.zones;
            zones[0].selectionMethod = SelectionMethod.Material;
            zones[1].selectionMethod = SelectionMethod.Classic;
            foreach (var z in zones) {
                z.sampleColor = Color.red;
                z.sampleColorSet = true;
                z.useFloodFill = true;
            }
            var pairs = new[] {
                ("iroca-zone-tolerance", Localization.ToleranceMaterialTooltip, Localization.ToleranceTooltip),
                ("iroca-zone-sample-color", Localization.SampleColorMaterialTooltip, Localization.SampleColorTooltip),
                ("iroca-zone-use-flood-fill", Localization.UseFloodFillMaterialTooltip, Localization.UseFloodFillTooltip),
                ("iroca-zone-chroma-threshold", Localization.ChromaThresholdMaterialTooltip, Localization.ChromaThresholdTooltip),
                ("iroca-zone-reset-tuning", Localization.ResetZoneTuningMaterialTooltip, Localization.ResetZoneTuningTooltip),
            };
            foreach (var (name, material, classic) in pairs) {
                Assert.AreEqual(material, Q<VisualElement>(Card(0), name).tooltip, name);
                Assert.AreEqual(classic, Q<VisualElement>(Card(1), name).tooltip, name);
            }
            Assert.AreEqual(Localization.FloodFillSeedNotSetMaterial, Q<Label>(Card(0), "iroca-zone-seed-value").text);
            Assert.AreEqual(Localization.FloodFillSeedNotSet, Q<Label>(Card(1), "iroca-zone-seed-value").text);
        }

        // 「広げる」の設定の板には、直しているゾーンのカードの本文をそのまま移して使う。ゾーンを替えると本文も替わり、戻すとカードへ戻る。
        [Test]
        public void ExpandedView_BorrowsTheBodyOfTheCurrentCard() {
            AddZones("服", "靴");
            _win.SetCurrentZoneIndex(0);
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(PreviewView).GetField("_headerShowsControls", bf).SetValue(_win.Preview, true);
            // 本体にプレビューを描く形にする。表示していないウィンドウの幅は決まっていない。
            typeof(IrocaWindow).GetField("_stacked", bf).SetValue(_win, false);
            _win.RefreshSections();
            var panel = Q<VisualElement>(_win.rootVisualElement, "iroca-zone-panel");
            _win.SetPreviewExpanded(true);
            Assert.IsTrue(_win.PreviewExpanded, "テストの前提: プレビューを本体に描く形なのに、広げられない");
            Assert.IsTrue(panel.Contains(Card(0).Body), "直しているゾーンの設定が、浮かぶ板に無い");
            Assert.IsTrue(Card(0).Contains(Card(0).Header) && !panel.Contains(Card(1).Body), "ほかのゾーンの設定まで移っている");
            Assert.AreEqual(2, panel.Query<ZoneRow>().ToList().Count, "ゾーンの一覧が足りない");

            _win.SetCurrentZoneIndex(1);
            _win.RefreshSections();
            Assert.IsTrue(panel.Contains(Card(1).Body) && Card(0).Contains(Card(0).Body), "ゾーンを替えても、設定が前のゾーンのまま");

            // 見出しが隠れているので、クリックのモードとソロ表示は画像の上に知らせる。ソロはそこでやめられる。
            var mode = Q<Label>(_win.rootVisualElement, "iroca-view-mode");
            var solo = Q<Button>(_win.rootVisualElement, "iroca-view-solo");
            Assert.AreEqual(DisplayStyle.None, mode.parent.style.display.value, "知らせることが無いのに出ている");
            _win.EyedropperZoneId = IrocaWindow.NewZoneEyedropperId;
            _win.SetSoloZone(_win.Session.zones[0].id);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.Flex, mode.parent.style.display.value, "スポイトとソロの間、知らせが出ない");
            Assert.AreEqual(_win.Preview.InteractionModeText(), mode.text);
            StringAssert.Contains("服", solo.text);
            Assert.IsFalse(string.IsNullOrEmpty(solo.tooltip));
            _win.EyedropperZoneId = null;
            _win.SetSoloZone(null);
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.None, mode.parent.style.display.value, "終わったのに知らせが残る");

            // ゾーンが無くなったら、板から色を選び始められる。
            var start = Q<Button>(panel, "iroca-zone-panel-start");
            Assert.AreEqual(DisplayStyle.None, start.style.display.value, "ゾーンがあるのに、始めのボタンが出ている");
            var kept = _win.Session.zones.ToList();
            _win.Session.zones.Clear();
            _win.RefreshSections();
            Assert.AreEqual(DisplayStyle.Flex, start.style.display.value, "ゾーンが無いのに、始めのボタンが出ない");
            Assert.AreEqual(Localization.StartWithEyedropper, start.text);
            Assert.IsFalse(string.IsNullOrEmpty(start.tooltip));
            Assert.IsNull(panel.Q<Slider>("iroca-zone-tolerance"), "消えたゾーンの設定が板に残っている");
            _win.Session.zones.AddRange(kept);
            _win.SetCurrentZoneIndex(1);
            _win.RefreshSections();
            Assert.AreEqual(1, panel.Query<Slider>("iroca-zone-tolerance").ToList().Count, "設定が 1 つのゾーンの分だけ出ていない");

            _win.SetPreviewExpanded(false);
            Assert.IsTrue(Card(0).Contains(Card(0).Body) && Card(1).Contains(Card(1).Body), "戻しても、設定がカードに戻らない");
        }

        // 「仕上がりから選ぶ」の色は、直しているゾーンの変更先になり、オフのゾーンはオンになる。取り消しは 1 回で両方が戻る。
        [Test]
        public void ChooseCandidate_SetsTheTargetAndTurnsTheZoneOn_InOneUndoStep() {
            AddZones("服", "靴");
            _win.SetCurrentZoneIndex(1);
            var before = _win.Session.zones[1].targetColor;
            _win.Session.zones[1].enabled = false;
            Undo.IncrementCurrentGroup();
            var color = CandidateStrip.Colors[3];
            _win.ChooseCandidate(color);
            Assert.AreEqual(color, _win.Session.zones[1].targetColor);
            Assert.IsTrue(_win.Session.zones[1].enabled, "選んだ仕上がりどおりに塗られない(ゾーンがオフのまま)");
            Assert.AreNotEqual(color, _win.Session.zones[0].targetColor, "ほかのゾーンの色まで替わった");
            Undo.PerformUndo();
            Assert.AreEqual(before, _win.Session.zones[1].targetColor, "取り消しで色が戻らない");
            Assert.IsFalse(_win.Session.zones[1].enabled, "取り消しで有効・無効が戻らない");
        }

        // ソロ表示のまま別のゾーンへ移ると、何を直しても絵が変わらなかった。移ったらやめる。同じゾーンと、全ゾーン共通では続ける。
        [Test]
        public void MovingToAnotherZone_LeavesSolo() {
            AddZones("服", "靴");
            var zones = _win.Session.zones;
            var card = Card(0);
            card.Pressed(card);
            _win.ToggleZoneSolo(zones[0]);
            card.Pressed(card);
            Assert.AreEqual(zones[0].id, _win.SoloZoneId, "同じゾーンを押しただけでソロが終わった");
            _win._maskView.SelectMaskTarget(-1);
            Assert.AreEqual(zones[0].id, _win.SoloZoneId, "全ゾーン共通を選んだだけでソロが終わった");

            card = Card(1);
            card.Pressed(card);
            Assert.IsNull(_win.SoloZone, "別のゾーンのカードを押しても、前のゾーンのソロが残る");

            // 別のゾーンの「ソロ」を直に押すと、そのゾーンのソロになる(押した所でカードが先に選ばれる)。
            _win.ToggleZoneSolo(zones[1]);
            card = Card(0);
            card.Pressed(Q<Button>(card, "iroca-zone-solo"));
            _win.ToggleZoneSolo(zones[0]);
            Assert.AreEqual(zones[0].id, _win.SoloZoneId);

            _win._maskView.SelectMaskTarget(1);
            Assert.IsNull(_win.SoloZone, "マスク編集の対象を替えても、前のゾーンのソロが残る");

            _win.ToggleZoneSolo(zones[1]);
            _win.AddEmptyZoneFromCard();
            Assert.IsNull(_win.SoloZone, "ゾーンを足しても、前のゾーンのソロが残る");
        }

        // 名前は絵に効かないので、色替えを計算し直さない。自動保存はする。取り消しで戻る。
        [Test]
        public void Rename_SavesWithoutRecoloring() {
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic;
            AddZones("服");
            var pipeline = _win.Preview.Pipeline;
            var dirty = pipeline.GetType().GetField("_dirty", bf);
            var autosave = typeof(IrocaWindow).GetField("_autosave", bf).GetValue(_win);
            var due = typeof(AutosaveSchedule).GetField("_due", bf);
            Assert.IsNotNull(dirty, "テストの前提: 作り直しの印");
            Assert.IsNotNull(due, "テストの前提: 自動保存の予定");
            dirty.SetValue(pipeline, false);
            due.SetValue(autosave, 0.0);
            _win._maskView.maskDirty = false;

            Undo.IncrementCurrentGroup();
            _win.RenameZone(_win.Session.zones[0], "スカート");
            Assert.AreEqual("スカート", _win.Session.zones[0].name);
            Assert.IsFalse(pipeline.Dirty, "名前を変えただけで色替えを計算し直す");
            Assert.IsFalse(_win._maskView.maskDirty, "名前を変えただけでマスクの重ね表示を作り直す");
            Assert.IsTrue(((AutosaveSchedule)autosave).IsPending, "名前の変更を保存しない");
            Undo.PerformUndo();
            Assert.AreEqual("服", _win.Session.zones[0].name, "取り消しで名前が戻らない");

            dirty.SetValue(pipeline, false);
            _win.WriteZone(_win.Session.zones[0], z => z.valueBlend = 0.5f);
            Assert.IsTrue(pipeline.Dirty, "絵に効く編集で計算し直さない");
        }

        // 畳んだカードは、見出しに Tab で止まり、Enter・Space で開く。スイッチの上のキーと、開いているカードでは何もしない。
        [Test]
        public void CollapsedCard_OpensWithTheKeyboard() {
            AddZones("服", "靴");
            _win.SetCurrentZoneIndex(1);
            var card = Card(0);
            Assert.IsFalse(card.Header.focusable, "開いているカードの見出しに Tab で止まる");
            Assert.IsFalse(card.KeyPressed(card.Header, KeyCode.Return), "開いているカードで Enter を取った");

            card.Refresh(card.Zone, collapsed: true, current: false);
            Assert.IsTrue(card.Collapsed, "テストの前提: 畳んだ");
            Assert.IsTrue(card.Header.focusable, "畳んだカードの見出しに Tab で止まらない");
            Assert.IsFalse(card.KeyPressed(Q<Toggle>(card, "iroca-zone-enabled"), KeyCode.Space), "スイッチの上の Space を取った");
            Assert.IsFalse(card.KeyPressed(card.Header, KeyCode.A));
            Assert.AreEqual(1, _win.CurrentZoneIndex);
            Assert.IsTrue(card.KeyPressed(card.Header, KeyCode.Return));
            Assert.AreEqual(0, _win.CurrentZoneIndex, "Enter で直すゾーンが替わらない");

            card.Refresh(card.Zone, collapsed: false, current: true);
            Assert.IsFalse(card.Header.focusable, "開いた後も見出しに Tab で止まる");
        }

        // オフのゾーンの変更先を選んでも、勝手にオンにはせず、見た目が変わらない理由を知らせる。
        [Test]
        public void EditingTheColorOfADisabledZone_TellsWhyNothingChanges() {
            var field = typeof(EditorWindow).GetField("m_Notification", BindingFlags.Instance | BindingFlags.NonPublic);
            Assume.That(field, Is.Not.Null, "この Unity では知らせの文を読めない");
            // 知らせの文は、ウィンドウの幅に合わせて改行が入る。
            string Told() => (field.GetValue(_win) as GUIContent)?.text?.Replace("\n", "");
            AddZones("服");
            var zone = _win.Session.zones[0];
            field.SetValue(_win, null);
            _win.SetZoneTargetFromField(zone, Color.blue);
            Assert.AreNotEqual(Localization.NotifyZoneDisabledHint, Told(), "オンのゾーンで知らせた");

            zone.enabled = false;
            _win.SetZoneTargetFromField(zone, Color.green);
            Assert.AreEqual(Localization.NotifyZoneDisabledHint, Told(), "オフのゾーンで何も知らせない");
            Assert.IsFalse(zone.enabled, "勝手にオンにした");

            // 色のウィンドウでドラッグしている間、出し直し続けない(画像の真ん中が隠れたままになる)。
            field.SetValue(_win, null);
            _win.SetZoneTargetFromField(zone, Color.yellow);
            Assert.AreNotEqual(Localization.NotifyZoneDisabledHint, Told(), "続けて変えるたびに知らせを出し直した");
        }

        // 「塗らない」にした所をスポイトで取り直しても塗られない。理由を知らせ、マスクは変えない。
        [Test]
        public void RepickingAnExcludedSpot_TellsWhyItStaysUnpainted() {
            AddZones("服", "靴");
            var note = typeof(IrocaWindow).GetMethod("DontPaintNote", BindingFlags.Instance | BindingFlags.NonPublic);
            string Told(string zoneId, Vector2 uv) => (string)note.Invoke(_win, new object[] { zoneId, uv });
            string id = _win.Session.zones[0].id;
            var spot = new Vector2(0.25f, 0.25f);
            Assert.IsNull(Told(id, spot), "マスクが無いのに知らせた");

            var masks = _win._maskView;
            masks.activeMaskTarget = 0;
            masks.editIncludeLayer = false;
            masks.EnsureMasks();
            masks.PaintMask(spot, 1f);
            Assert.AreEqual(Localization.PickOnDontPaint, Told(id, spot));
            Assert.IsNull(Told(_win.Session.zones[1].id, spot), "別のゾーンのマスクで知らせた");
            Assert.IsNull(Told(null, spot), "新しいゾーンに、ほかのゾーンのマスクで知らせた");
            Assert.IsNull(Told(id, new Vector2(0.9f, 0.9f)), "マスクの外で知らせた");

            masks.activeMaskTarget = -1;
            masks.PaintMask(spot, 1f);
            Assert.AreEqual(Localization.NotifyCommonOverlap, Told(null, spot), "共通の「塗らない」を知らせない");
        }

        // もう塗ってある所に色を足したときの知らせ。まだ変更先を決めていないゾーンは、見た目を変えていないので数えない。
        [Test]
        public void PaintedAboveNote_NamesTheZoneThatAlreadyPaintsThere() {
            Assert.IsNull(IrocaWindow.PaintedAboveNote(null));
            var zone = new ColorZone { name = "服", sampleColor = Color.red };
            Assert.IsFalse(zone.HasTargetColor, "テストの前提: 変更先が未選択");
            Assert.IsNull(IrocaWindow.PaintedAboveNote(zone));
            zone.targetColor = Color.blue;
            Assert.AreEqual(string.Format(Localization.PickPaintedAboveFormat, "服"), IrocaWindow.PaintedAboveNote(zone));
        }
    }
}
