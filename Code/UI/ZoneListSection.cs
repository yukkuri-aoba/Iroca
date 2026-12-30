// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 設定列の先頭のゾーンの欄(UI Toolkit。docs/ui-toolkit-migration.md の段 4)。ゾーンのカード
    /// (<see cref="ZoneCard"/>。ゾーンの id ごとに 1 つ)・「スポイトで変えたい色を選ぶ / 別の色を追加」の行。☰ のドラッグで並べ替える。
    ///
    /// 状態はウィンドウと文書にあり、ここは写すだけ(<see cref="Refresh"/>)。並び順＝優先度(重なりは上のゾーンのみ適用)。説明は ☰ の
    /// ツールチップ(ZoneDragHandleTooltip)に集約し、常時表示の案内は置かない。
    /// </summary>
    internal sealed class ZoneListSection : VisualElement {
        public const string UssClass = "iroca-zones";

        internal IrocaWindow Host { get; }

        private readonly VisualElement _cards;
        private readonly Label _heading;
        private readonly VisualElement _indicator, _ghost, _ghostSwatch;
        private readonly Label _ghostName;
        private readonly VisualElement _addRow;
        private readonly Button _addColor, _addEmpty;

        // カード(ゾーンの鍵ごと)。並びは文書のゾーンの順に合わせる。
        private readonly Dictionary<string, ZoneCard> _byKey = new Dictionary<string, ZoneCard>();
        private readonly List<string> _keys = new List<string>();

        // ドラッグ(☰ を押してから離すまで)。
        private ZoneCard _dragCard;
        private VisualElement _dragHandle;
        private int _dragPointerId = -1;
        private float _grabOffsetY;
        private int _dragInsertAt = -1;

        private bool _refreshing;
        // 一度は配置されて、形が落ち着いているか(まだなら、カードの開閉を動かさない)。
        private bool _settled;

        // ゾーンの id が重なっている(壊れた保存・手で書いたプリセットなど)間は、鍵を番号にする(id で引くと 2 枚のカードが同じ
        // ゾーンを指す)。番号の鍵は並べ替えで別のゾーンを指しうるが、壊れた文書の間だけ。
        private bool _indexKeys;

        // 使用中の欄のために畳む/開くの切り替えを待っている間、空いたかを時々見る(ZoneToExpand)。
        private IVisualElementScheduledItem _expandWait;
        private bool _expandWaiting;
        private const long ExpandWaitMs = 250;

        // カードを押してから離すまで(BeginPress)。イベントを受ける先(パネルの根)も覚える。
        private bool _pressing;
        private VisualElement _pressRoot;

        // 押して直すゾーンを替えたカードの鍵(開くカードが替わるまで)。
        private string _pressedKey;

        // 開くカードが替わった後、画面の同じ位置に留めるカード(HoldCard)と、替わる前の見出しの位置(見える範囲の上端から)。
        private ZoneCard _heldCard;
        private float _heldAt;
        private bool _heldPressed;

        // 見える範囲に入れるカードの鍵(ShowCard)と、配置が落ち着くのを待つ予定。
        private string _revealKey;
        private IVisualElementScheduledItem _settle;
        private bool _settling;
        // カードの開閉が動き終わるまで(ZoneCard.FoldMs)と、その後の配置の分。
        private const long SettleMs = (long)ZoneCard.FoldMs + 60;
        // 開くカードを替えてから、まだ配置が決まっていないか(重い処理が挟まると、待つ時間が配置より先に過ぎる)。待ち直しは回数で切る。
        private bool _awaitingLayout;
        private int _settleTries;
        private const int MaxSettleTries = 50;

        // 前に写したときの、直しているゾーンとゾーンの並び(欄の外で直すゾーンを替えたかを見る。NoteCurrentZone)。
        private string _notedCurrentKey;
        private readonly List<string> _notedKeys = new List<string>();

        public ZoneListSection(IrocaWindow host) {
            Host = host;
            name = "iroca-zones";
            AddToClassList(UssClass);

            // 「通常 / 上級」モードトグルは廃止した。ゾーンごとの「詳細設定」折りたたみと同じ「どこまで見せるか」の軸を二重に
            // 制御しており、どちらを触ればよいのか分からなかった。表示の深さは「畳まれた折りたたみを開く」の一段に統一している
            // (2026-09-11 の UX 見直し)。
            // 見出しでは欄ごと畳めない(2026-12-28)。ゾーンはこのウィンドウの主な中身で、畳むと何も直せなくなる。
            _heading = IrocaParts.Heading("iroca-zones-heading");
            _heading.AddToClassList(UssClass + "__heading");
            Add(_heading);
            _cards = new VisualElement { name = "iroca-zones-cards" };
            _cards.AddToClassList(UssClass + "__cards");
            Add(_cards);

            // ドラッグ中の差し込み位置の線と、マウスに付いて動く札(どちらも押せない飾り)。
            _indicator = new VisualElement { name = "iroca-zones-indicator", pickingMode = PickingMode.Ignore };
            _indicator.AddToClassList(UssClass + "__indicator");
            _ghost = new VisualElement { name = "iroca-zones-ghost", pickingMode = PickingMode.Ignore };
            _ghost.AddToClassList(UssClass + "__ghost");
            _ghostSwatch = new VisualElement { pickingMode = PickingMode.Ignore };
            _ghostSwatch.AddToClassList(UssClass + "__ghost-swatch");
            _ghostName = new Label { pickingMode = PickingMode.Ignore };
            _ghostName.AddBoldClass(UssClass + "__ghost-name");
            _ghost.Add(_ghostSwatch);
            _ghost.Add(_ghostName);
            NoticeView.SetDisplay(_indicator, false);
            NoticeView.SetDisplay(_ghost, false);

            // 色を足す入口は「スポイトで色を選ぶ → プレビューをクリック」に一本化する(NewZoneEyedropperId 参照)。有効なゾーンが
            // 無いときは大きく出して開始点にし(条件は NextStepHint の NextStepAddZone と揃える)、あるときは「別の色を追加」として
            // 2 色目以降も同じ操作で足す。空のゾーンを作る従来のボタンは、色を数値で入れたいとき用に横へ残す。
            _addRow = new VisualElement { name = "iroca-zones-add-row" };
            _addRow.AddToClassList(UssClass + "__add-row");
            _addColor = new Button(() => {
                Host.ToggleNewZoneEyedropper();
                Refresh();
            }) { name = "iroca-zones-add-color" };
            _addColor.AddToClassList(UssClass + "__add-color");
            _addEmpty = new IconButton("plus", () => {
                Host.AddEmptyZoneFromCard();
                Refresh();
            }) { name = "iroca-zones-add-empty" };
            _addEmpty.AddToClassList(UssClass + "__add-empty");
            _addRow.Add(_addColor);
            _addRow.Add(_addEmpty);
            Add(_addRow);
            Add(_indicator);
            Add(_ghost);

            // 見えている高さ(ウィンドウの大きさ・上の案内の出入り)やカードの高さが変わったら、畳むカードを決め直す。
            RegisterCallback<GeometryChangedEvent>(_ => Refresh());
        }

        /// <summary>カードの並び(テストが見る)。</summary>
        internal List<ZoneCard> Cards {
            get {
                var list = new List<ZoneCard>();
                foreach (var c in _cards.Children()) {
                    if (c is ZoneCard card) {
                        list.Add(card);
                    }
                }
                return list;
            }
        }

        private List<ColorZone> Zones => Host.Session?.zones;

        private string KeyOf(ColorZone z, int index) => !_indexKeys && !string.IsNullOrEmpty(z?.id) ? z.id : "#" + index;

        /// <summary>カードのゾーン(文書から鍵で引く。消えていれば null)。</summary>
        internal ColorZone ZoneOf(ZoneCard card) {
            int i = IndexOf(card);
            return i >= 0 ? Zones[i] : null;
        }

        /// <summary>カードのゾーンの番号(消えていれば -1)。</summary>
        internal int IndexOf(ZoneCard card) {
            var zones = Zones;
            if (zones == null || card == null) {
                return -1;
            }
            for (int i = 0; i < zones.Count; i++) {
                if (KeyOf(zones[i], i) == card.Key) {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>文書とウィンドウの状態を写す(前と同じなら触らない)。</summary>
        public void Refresh() {
            if (_refreshing) {
                return;
            }
            _refreshing = true;
            try {
                RefreshInner();
            } finally {
                _refreshing = false;
            }
        }

        private void RefreshInner() {
            var zones = Zones;
            RefreshAddRow();
            if (zones == null) {
                return;
            }

            // 掴んでいたゾーンが消えた(自動化・プリセットの読み込みなど)。掴んだ番号のままでは離す処理を通らない。
            if (Host.IsDraggingZone && Host.DraggingZoneIndex >= zones.Count) {
                Host.CancelZoneDrag();
            }

            // カードを鍵で合わせる(並べ替え・Undo でも要素は作り直さない)。id の無いゾーン(古い保存)には付ける。
            var ids = new HashSet<string>();
            bool duplicate = false;
            foreach (var z in zones) {
                z?.EnsureId();
                if (z != null && !ids.Add(z.id)) {
                    duplicate = true;
                }
            }
            _indexKeys = duplicate;
            _keys.Clear();
            for (int i = 0; i < zones.Count; i++) {
                _keys.Add(KeyOf(zones[i], i));
            }
            var stale = new List<string>();
            foreach (var key in _byKey.Keys) {
                if (!_keys.Contains(key)) {
                    stale.Add(key);
                }
            }
            foreach (var key in stale) {
                _byKey[key].RemoveFromHierarchy();
                _byKey.Remove(key);
            }
            bool fresh = _byKey.Count == 0;
            for (int i = 0; i < _keys.Count; i++) {
                if (!_byKey.TryGetValue(_keys[i], out var card)) {
                    card = new ZoneCard(this, _keys[i]);
                    card.Handle.AddManipulator(new ZoneDragManipulator(this, card));
                    card.RegisterCallback<GeometryChangedEvent>(_ => KeepCardInPlace());
                    _byKey.Add(_keys[i], card);
                }
                if (_cards.IndexOf(card) != i) {
                    // 並びを合わせるだけ(要素は動かしても、中の欄のフォーカスと色のウィンドウの行き先は保たれる)。
                    _cards.Insert(Mathf.Min(i, _cards.childCount), card);
                }
            }

            int current = Host.CurrentZoneIndex;
            NoteCurrentZone(current);

            // ラベルの幅(加工設定と同じ幅)。
            float contentW = _cards.layout.width;
            if (float.IsNaN(contentW) || contentW <= 1f) {
                contentW = 0f;
            }
            float labelW = Host.ZoneLabelWidth(contentW);

            int expanded = ZoneToExpand(zones, current);
            // 欄を組んだ直後と、別のゾーンの組へ替わったとき(テクスチャ・プリセット)は、動かさずに形を合わせる。
            bool animate = _settled && !fresh;
            bool switching = false;
            for (int i = 0; i < zones.Count; i++) {
                switching |= _byKey[_keys[i]].Collapsed != (expanded >= 0 && i != expanded);
            }
            if (switching && current >= 0 && current < zones.Count) {
                HoldCard(_byKey[_keys[current]], _keys[current] == _pressedKey);
            }
            for (int i = 0; i < zones.Count; i++) {
                var card = _byKey[_keys[i]];
                card.ApplyLabelWidth(labelW);
                // 1 枚だけ開いているときは、開いているカードが直しているゾーンだと見て分かるので、枠を付けない。
                card.Refresh(zones[i], expanded >= 0 && i != expanded, zones.Count >= 2 && i == current && expanded < 0, animate);
            }
            _settled = !float.IsNaN(layout.width);
            if (!_pressing && !_expandWaiting) {
                _pressedKey = null;
            }
            // 開くカードがまた替わったら待ち直す。替えるのを待っている間は、見せるのも待つ。
            if (switching || (_revealKey != null && !_settling && !_expandWaiting)) {
                _awaitingLayout |= switching;
                _settleTries = 0;
                StartSettle();
            }
        }

        /// <summary>「スポイトで変えたい色を選ぶ / 別の色を追加」のボタンへ状態を写す(「広げる」の設定の板にも同じボタンを置く)。</summary>
        internal static void RefreshAddColor(IrocaWindow host, Button button) {
            bool first = !host.AnyZoneEnabled;
            bool canSample = host.CanSampleSource;
            bool armed = host.EyedropperZoneId == IrocaWindow.NewZoneEyedropperId;
            ZoneCard.SetText(button, armed ? Localization.StartWithEyedropperActive
                : first ? Localization.StartWithEyedropper : Localization.AddColorWithEyedropper);
            ZoneCard.SetTooltip(button, canSample ? Localization.StartWithEyedropperTooltip : Localization.EyedropperDisabledNoSource);
            ZoneCard.SetClass(button, "iroca-button--on", armed);
            if (button.enabledSelf != canSample) {
                button.SetEnabled(canSample);
            }
        }

        private void RefreshAddRow() {
            RefreshAddColor(Host, _addColor);
            ZoneCard.SetClass(_addRow, UssClass + "__add-row--first", !Host.AnyZoneEnabled);
            ZoneCard.SetText(_addEmpty, Localization.AddZone);
            ZoneCard.SetTooltip(_addEmpty, Localization.AddZoneTooltip);
            ZoneCard.SetText(_heading, Localization.StepZones);
        }

        /// <summary>
        /// 開いておくカードの番号(-1 = 全部開く)。全部のカードを開くと設定列の見えている高さに収まらないときだけ、いま直している
        /// ゾーンのカードを残してほかを畳む。収まるなら全部開く(畳むと、別のゾーンの値を見る・触るのに 1 回押す手間が増える。
        /// 2026-11-12 のユーザーの要望で、常に畳むのをやめた)。全部開いたときの高さは、今の欄の高さに、畳んだカードの本文(隠して
        /// 並べてある)の高さを足し、開いている詳細設定の中身を引いて求める(ZoneCard.ExtraHeightIfAllOpen)。畳んだかどうかで
        /// 変わらないので、畳む/開くを行き来しない(境には余裕も持たせる。<see cref="FitsWhenAllOpen"/>)。ドラッグの途中は
        /// 変えない(掴んだカードの位置がずれる)。
        /// </summary>
        private int ZoneToExpand(List<ColorZone> zones, int current) {
            _expandWaiting = false;
            if (zones.Count < 2 || current < 0 || current >= zones.Count) {
                return -1;
            }
            if (_dragCard != null || AnyFolding()) {
                return CurrentlyExpanded();
            }
            float visible = Host.SettingsVisibleHeight;
            float own = layout.height;
            if (visible <= 0f || float.IsNaN(own) || own <= 0f) {
                return CurrentlyExpanded();
            }
            float total = own;
            foreach (var card in _byKey.Values) {
                total += card.ExtraHeightIfAllOpen();
            }
            int now = CurrentlyExpanded();
            int want = FitsWhenAllOpen(total, visible, now >= 0) ? -1 : current;
            bool inUse = want != now && (FieldsInUse() || PlacesAreStale());
            _expandWaiting = inUse;
            if (inUse) {
                WaitForFieldsToFree();
            } else {
                _expandWait?.Pause();
            }
            return ChooseExpanded(want, now, inUse);
        }

        // カードを開いている・畳んでいる途中か。途中の高さで決めると、決めた先が 1 コマごとに変わりうる(終わったら決め直す。ZoneCard.Fold)。
        private bool AnyFolding() {
            foreach (var card in _byKey.Values) {
                if (card.Folding) {
                    return true;
                }
            }
            return false;
        }

        // 畳んだカードを全部開くのに要る余裕(上の「次の手順」の案内 2 行分)。
        internal const float ExpandSlack = 30f;

        /// <summary>
        /// 全部開いて収まるか。畳んでいるときだけ余裕を求める: 見えている高さは上の案内の 1 行の出入りで、全部開いた高さはカードの注記や
        /// 端数で少し動くので、同じ境で決めると、色を 1 つ決めただけで触っていないカードまでまとめて開いたり畳まれたりした。
        /// </summary>
        internal static bool FitsWhenAllOpen(float total, float visible, bool collapsedNow)
            => total <= visible - (collapsedNow ? ExpandSlack : 0f);

        /// <summary>
        /// 開いておくカードを決める(<paramref name="want"/> = 高さから決めた先、<paramref name="now"/> = 今)。欄を使っている間
        /// (このウィンドウの色のウィンドウが出ている・本文の入力欄に打っている途中)は替えない。畳むと欄が押せなくなり、選んでいる色・打ちかけの値が
        /// 何も知らせずに捨てられる。空いたら替える。別のカードを押したときは、押した側で手放してから来る(ZoneCard.Pressed →
        /// IrocaWindow.ReleaseZoneFields)。
        /// </summary>
        internal static int ChooseExpanded(int want, int now, bool fieldsInUse) => fieldsInUse ? now : want;

        // 開くカードを替えてはいけない間か。ウィンドウの側の「使用中」(IrocaWindow.ZoneFieldsInUse)に、カードを押してから離すまでを足す。
        // 見出しの余白やカードの地を押したときは、ポインタを捕捉する要素が無いので PointerHeld では分からない。
        internal bool FieldsInUse() => _pressing || Host.ZoneFieldsInUse();

        // カードの並びを替えてから、まだ配置が決まっていないか(見出しの位置は並べ替える前のまま)。この間に開くカードを替えると、留める位置を
        // 取り違え、☰ で落としたカードが掴む前の場所へ引き戻される(Unity 6 では、離した知らせの中でもう替えられる)。
        private bool PlacesAreStale() {
            var tops = new List<float>(_keys.Count);
            foreach (var key in _keys) {
                tops.Add(_byKey[key].layout.yMin);
            }
            return AnyOutOfOrder(tops);
        }

        /// <summary>上から並ぶはずの位置が入れ替わっているか(配置される前の NaN は数えない)。</summary>
        internal static bool AnyOutOfOrder(IReadOnlyList<float> tops) {
            float last = float.NegativeInfinity;
            foreach (float top in tops) {
                if (float.IsNaN(top)) {
                    continue;
                }
                if (top < last) {
                    return true;
                }
                last = top;
            }
            return false;
        }

        private void WaitForFieldsToFree() {
            if (_expandWait == null) {
                _expandWait = schedule.Execute(() => {
                    if (!FieldsInUse()) {
                        _expandWait.Pause();
                        Refresh();
                    }
                }).Every(ExpandWaitMs);
            } else {
                _expandWait.Resume();
            }
        }

        /// <summary>カードの本文の入力欄(名前欄は除く。畳んでも押せる)に打っている途中か。</summary>
        internal bool BodyTextFocused() {
            foreach (var card in _byKey.Values) {
                if (card.BodyTextFocused) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>カードの本文の入力欄のフォーカスを外す(打ちかけの値はその欄のゾーンに入る)。</summary>
        internal void BlurBodyText() {
            foreach (var card in _byKey.Values) {
                card.BlurBodyText();
            }
        }

        // 今の開き方(どれかを畳んでいれば開いているカードの番号、全部開いていれば -1)。足したばかりのカードは開いた状態で末尾に付くので、
        // 開いているカードが 2 枚あるときは先の方を返す(後の方を返すと、使用中のカードを畳んでしまう)。
        private int CurrentlyExpanded() {
            int open = -1;
            bool anyCollapsed = false;
            for (int i = 0; i < _keys.Count; i++) {
                if (_byKey.TryGetValue(_keys[i], out var c)) {
                    if (c.Collapsed) {
                        anyCollapsed = true;
                    } else if (open < 0) {
                        open = i;
                    }
                }
            }
            return anyCollapsed ? open : -1;
        }

        // ───────────── 押している間・開くカードが替わった後の位置 ─────────────

        /// <summary>
        /// カードを押した(<see cref="ZoneCard"/> から)。離すまで開くカードを替えない: 押した瞬間に替えると、上のカードの本文が消えた分だけ、
        /// 押したカードがマウスの下から逃げる。直すゾーンの番号は押した時に替わっている。
        /// </summary>
        internal void BeginPress() {
            EndPress();
            _pressing = true;
            // 離したことは根で先に受ける(TrickleDown)。どこで離しても届き、押した要素のクリックはその後にそのまま効く。
            _pressRoot = panel?.visualTree;
            _pressRoot?.RegisterCallback<PointerUpEvent>(OnPressUp, TrickleDown.TrickleDown);
            _pressRoot?.RegisterCallback<PointerCancelEvent>(OnPressCancel, TrickleDown.TrickleDown);
            _pressRoot?.RegisterCallback<PointerCaptureOutEvent>(OnPressCaptureOut, TrickleDown.TrickleDown);
            _pressRoot?.RegisterCallback<PointerMoveEvent>(OnPressMove, TrickleDown.TrickleDown);
        }

        /// <summary>カードを押していた手を離した。</summary>
        internal void EndPress() {
            if (!_pressing) {
                return;
            }
            _pressing = false;
            _pressRoot?.UnregisterCallback<PointerUpEvent>(OnPressUp, TrickleDown.TrickleDown);
            _pressRoot?.UnregisterCallback<PointerCancelEvent>(OnPressCancel, TrickleDown.TrickleDown);
            _pressRoot?.UnregisterCallback<PointerCaptureOutEvent>(OnPressCaptureOut, TrickleDown.TrickleDown);
            _pressRoot?.UnregisterCallback<PointerMoveEvent>(OnPressMove, TrickleDown.TrickleDown);
            _pressRoot = null;
            // 開くカードを替えるのは次のエディタの更新(いま届いているクリックの処理が済んでから)。
            Host.RequestRepaint();
        }

        private void OnPressUp(PointerUpEvent e) => EndPress();

        private void OnPressCancel(PointerCancelEvent e) => EndPress();

        // ボタンやスライダーを押したときは、押した要素がポインタを捕捉し、離した知らせは根を通らないことがある。
        private void OnPressCaptureOut(PointerCaptureOutEvent e) => EndPress();

        // ウィンドウの外や、押して出た別のウィンドウの上で離すと、離した知らせが来ないことがある。ボタンを押していない移動が来たら離している。
        private void OnPressMove(PointerMoveEvent e) {
            if (e.pressedButtons == 0 || (e.imguiEvent != null && e.imguiEvent.rawType == EventType.MouseMove)) {
                EndPress();
            }
        }

        /// <summary>
        /// カードを押して直すゾーンを替える(ウィンドウへ書く前に呼ぶ)。替わった後、押したカードを画面の同じ位置に留める。別のカードを見せるのを
        /// 待っていた(色のウィンドウが出ている間にスポイトで足したなど)ならやめる: 押した人は次へ移ったので、後から寄せると押したカードが逃げる。
        /// </summary>
        internal void NotePressed(ZoneCard card) {
            _pressedKey = card.Key;
            _revealKey = null;
        }

        /// <summary>
        /// ゾーンのカードを見える範囲に入れる(ゾーンを足した後に呼ぶ)。足したカードは一覧の末尾＝画面の外にできることがあり、次に決める
        /// 「変更先カラー」がどこか分からなかった。動かすのは、開くカードが替わり終わって配置が落ち着いてから 1 回だけで、カードが全部
        /// 見えていれば動かさない。
        /// </summary>
        internal void ShowCard(int index) {
            var zones = Zones;
            if (zones == null || index < 0 || index >= zones.Count) {
                return;
            }
            zones[index]?.EnsureId();
            _revealKey = KeyOf(zones[index], index);
        }

        // 直すゾーンが欄の外で替わった(プレビューの右クリックの「直すゾーンを変える」・マスク編集ウィンドウの編集対象)なら、そのカードを
        // 見せる。カードを押したときは見えているので動かさない。ゾーンの並びも一緒に変わったとき(削除・Undo・並べ替え・テクスチャの
        // 切り替え)は、直すゾーンを選んだのではないので動かさない。
        private void NoteCurrentZone(int current) {
            string key = current >= 0 && current < _keys.Count ? _keys[current] : null;
            bool sameZones = _notedKeys.Count == _keys.Count;
            for (int i = 0; sameZones && i < _keys.Count; i++) {
                sameZones = _notedKeys[i] == _keys[i];
            }
            if (sameZones && key == _notedCurrentKey) {
                return;
            }
            if (sameZones && key != null && key != _pressedKey) {
                _revealKey = key;
            }
            _notedCurrentKey = key;
            _notedKeys.Clear();
            _notedKeys.AddRange(_keys);
        }

        // 開くカードを替える直前に、直しているカードの見出しの位置を覚える(覚えている間にまた替わったら、最初の位置のまま)。
        // 押したのでなければ(ウィンドウの高さが変わったなど)、見出しが見えているときだけ留める。
        private void HoldCard(ZoneCard card, bool pressed) {
            if (_heldCard == card) {
                _heldPressed |= pressed;
                return;
            }
            _heldCard = null;
            // 先頭まで戻してあるなら、押したのでない限り先頭のままにする(狭いウィンドウでは、先頭に入ったテクスチャ欄が隠れてしまう)。
            if (!pressed && Host.SettingsScrollY <= 0.5f) {
                return;
            }
            if (!Host.CanMoveSettingsScroll || !Host.TryGetSettingsSpan(card.Header, out float top, out float bottom)) {
                return;
            }
            float at = top - Host.SettingsScrollY;
            if (!pressed && (at < 0f || at + bottom - top > Host.SettingsVisibleHeight)) {
                return;
            }
            _heldCard = card;
            _heldAt = at;
            _heldPressed = pressed;
        }

        /// <summary>
        /// 開くカードが替わって配置が決まったら、留めているカードの見出しが替わる前と同じ高さに来るように設定列のスクロールを動かす
        /// (カードと設定列の中身の大きさ・位置が変わるたびに呼ばれる)。先頭まで来ていて動かせない分は残る。動かす先は配置だけで決まり、
        /// 今のスクロールの位置によらないので、配置の途中で何度呼ばれても行き過ぎない。
        /// </summary>
        internal void KeepCardInPlace() {
            _awaitingLayout = false;
            if (_heldCard == null || !Host.TryGetSettingsSpan(_heldCard.Header, out float top, out float bottom)) {
                return;
            }
            float y = top - _heldAt;
            // 押したカードの見出しは、必ず見える範囲に入れる。そうでなければ、位置を留めるだけ(見せるために寄せない)。
            Host.MoveSettingsScroll(y, _heldPressed ? top : y, _heldPressed ? bottom : y);
        }

        /// <summary>カードを留める・見せるのをやめる(利用者が自分でスクロールした・欄をたたんだ)。</summary>
        internal void StopMoving() {
            _heldCard = null;
            _revealKey = null;
            _awaitingLayout = false;
        }

        // 配置が落ち着くのを待つ(待っている間に開くカードがまた替わったら、待ち直す)。
        private void StartSettle() {
            _settle?.Pause();
            _settling = true;
            _settle = schedule.Execute(EndSettle).StartingIn(SettleMs);
        }

        private void EndSettle() {
            _settling = false;
            if (_awaitingLayout && ++_settleTries < MaxSettleTries) {
                StartSettle();
                return;
            }
            _awaitingLayout = false;
            _heldCard = null;
            // 使用中の欄を待っている間は、開くカードが替わってから見せる。
            if (_revealKey == null || _expandWaiting) {
                return;
            }
            if (!_byKey.TryGetValue(_revealKey, out var card) || !Host.CanMoveSettingsScroll) {
                _revealKey = null;
                return;
            }
            bool placed = Host.TryGetSettingsSpan(card, out float top, out float bottom);
            if (!placed && ++_settleTries < MaxSettleTries) {
                StartSettle();   // 足したばかりで、まだ配置されていない
                return;
            }
            _revealKey = null;
            if (placed) {
                Host.MoveSettingsScroll(Host.SettingsScrollY, top, bottom);
            }
        }

        // ───────────── 並べ替え(☰ のドラッグ) ─────────────

        /// <summary>☰ を押した(マニピュレータから。internal はテストも呼ぶため)。</summary>
        internal void BeginDrag(ZoneCard card, VisualElement handle, int pointerId, Vector2 position) {
            // ウィンドウの側は掴んでいる状態なのに、欄は何も掴んでいない(掴んだ途中で欄が作り直された・捕捉を失った通知が来なかった)。
            // 古い掴んだ状態を捨てる。捨てないと、二度と掴めない。
            if (Host.IsDraggingZone && _dragCard == null) {
                Host.CancelZoneDrag();
            }
            int index = IndexOf(card);
            if (index < 0 || Host.IsDraggingZone) {
                return;
            }
            Host.BeginZoneDrag(index);
            if (!Host.IsDraggingZone) {
                return;
            }
            _dragCard = card;
            _dragHandle = handle;
            _dragPointerId = pointerId;
            _grabOffsetY = position.y - card.worldBound.yMin;
            _dragInsertAt = index;
            handle.CapturePointer(pointerId);
            card.AddToClassList(ZoneCard.UssClass + "--dragging");
            var zone = ZoneOf(card);
            Color sw = zone != null ? zone.targetColor : Color.white;
            sw.a = 1f;
            _ghostSwatch.style.backgroundColor = sw;
            _ghostName.text = (zone == null || string.IsNullOrEmpty(zone.name) ? Localization.UnnamedZone : zone.name);
            NoticeView.SetDisplay(_indicator, true);
            NoticeView.SetDisplay(_ghost, true);
            MoveDrag(position);
        }

        // 差し込み位置: 掴んだカードを今のマウスの位置に置いたとき、上か下のカードに 0.6 行ぶん重なったら、その前(後)へ。
        private void MoveDrag(Vector2 position) {
            if (_dragCard == null) {
                return;
            }
            var cards = Cards;
            int from = cards.IndexOf(_dragCard);
            if (from < 0) {
                return;
            }
            float my = this.WorldToLocal(position).y;
            Rect Local(ZoneCard c) => this.WorldToLocal(c.worldBound);
            float projTop = my - _grabOffsetY;
            float projBottom = projTop + Local(_dragCard).height;
            float overlapTrigger = ZoneCard.RowHeight * 0.6f;

            int slot = from;
            for (int k = 0; k < from; k++) {
                if (projTop < Local(cards[k]).yMax - overlapTrigger) {
                    slot = k;
                    break;
                }
            }
            if (slot == from) {
                for (int k = cards.Count - 1; k > from; k--) {
                    if (projBottom > Local(cards[k]).yMin + overlapTrigger) {
                        slot = k + 1;
                        break;
                    }
                }
            }
            _dragInsertAt = slot > from ? slot - 1 : slot;

            var src = Local(_dragCard);
            float lineY = slot < cards.Count ? Local(cards[slot]).yMin : Local(cards[cards.Count - 1]).yMax;
            _indicator.style.left = src.xMin;
            _indicator.style.width = src.width;
            _indicator.style.top = lineY - 1.5f;
            _ghost.style.left = src.xMin;
            _ghost.style.width = src.width;
            _ghost.style.top = projTop;
        }

        private void EndDrag() {
            if (_dragCard == null) {
                return;
            }
            int to = _dragInsertAt;
            ClearDragVisuals();
            if (Host.IsDraggingZone) {
                Host.EndZoneDrag(to);
            }
            Refresh();
        }

        /// <summary>ドラッグを並べ替えずにやめる(ウィンドウの CancelZoneDrag から。ポインタを捕捉していれば放す)。</summary>
        internal void CancelDrag() {
            if (_dragCard == null) {
                return;
            }
            ClearDragVisuals();
            Refresh();
        }

        private void ClearDragVisuals() {
            var handle = _dragHandle;
            int pointerId = _dragPointerId;
            _dragCard?.RemoveFromClassList(ZoneCard.UssClass + "--dragging");
            _dragCard = null;
            _dragHandle = null;
            _dragPointerId = -1;
            NoticeView.SetDisplay(_indicator, false);
            NoticeView.SetDisplay(_ghost, false);
            if (handle != null && pointerId >= 0 && handle.HasPointerCapture(pointerId)) {
                handle.ReleasePointer(pointerId);
            }
        }

        /// <summary>
        /// ☰ の入力。押して捕捉し(ウィンドウの外で離しても届く)、動かして差し込み位置を示し、離して並べ替える。捕捉を奪われた
        /// (PointerCaptureOutEvent: ほかのウィンドウ・ダイアログが取った)ときは並べ替えずにやめる。
        /// </summary>
        private sealed class ZoneDragManipulator : PointerManipulator {
            private readonly ZoneListSection _section;
            private readonly ZoneCard _card;

            public ZoneDragManipulator(ZoneListSection section, ZoneCard card) {
                _section = section;
                _card = card;
                activators.Add(new ManipulatorActivationFilter { button = MouseButton.LeftMouse });
            }

            protected override void RegisterCallbacksOnTarget() {
                target.RegisterCallback<PointerDownEvent>(OnDown);
                target.RegisterCallback<PointerMoveEvent>(OnMove);
                target.RegisterCallback<PointerUpEvent>(OnUp);
                target.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            }

            protected override void UnregisterCallbacksFromTarget() {
                target.UnregisterCallback<PointerDownEvent>(OnDown);
                target.UnregisterCallback<PointerMoveEvent>(OnMove);
                target.UnregisterCallback<PointerUpEvent>(OnUp);
                target.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut);
            }

            private void OnDown(PointerDownEvent e) {
                if (!CanStartManipulation(e) || !target.enabledInHierarchy) {
                    return;
                }
                _section.BeginDrag(_card, target, e.pointerId, e.position);
                e.StopPropagation();
            }

            private void OnMove(PointerMoveEvent e) {
                if (_section._dragCard != _card || !target.HasPointerCapture(e.pointerId)) {
                    return;
                }
                _section.MoveDrag(e.position);
                e.StopPropagation();
            }

            private void OnUp(PointerUpEvent e) {
                if (_section._dragCard != _card || !target.HasPointerCapture(e.pointerId) || !CanStopManipulation(e)) {
                    return;
                }
                _section.EndDrag();
                e.StopPropagation();
            }

            private void OnCaptureOut(PointerCaptureOutEvent e) {
                if (_section._dragCard != _card) {
                    return;
                }
                // 自分で放した(離した・やめた)のではなく、奪われた。
                _section._dragHandle = null;
                _section._dragPointerId = -1;
                _section.ClearDragVisuals();
                _section.Host.CancelZoneDrag();
                _section.Refresh();
            }
        }
    }
}
