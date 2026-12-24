// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 設定列の先頭の「② カラーゾーン」の欄(UI Toolkit。docs/ui-toolkit-migration.md の段 4)。見出しの折りたたみ・ゾーンのカード
    /// (<see cref="ZoneCard"/>。ゾーンの id ごとに 1 つ)・「スポイトで変えたい色を選ぶ / 別の色を追加」の行。☰ のドラッグで並べ替える。
    ///
    /// 状態はウィンドウと文書にあり、ここは写すだけ(<see cref="Refresh"/>)。並び順＝優先度(重なりは上のゾーンのみ適用)。説明は ☰ の
    /// ツールチップ(ZoneDragHandleTooltip)に集約し、常時表示の案内は置かない。
    /// </summary>
    internal sealed class ZoneListSection : VisualElement {
        public const string UssClass = "iroca-zones";

        internal IrocaWindow Host { get; }

        private readonly Foldout _foldout;
        private readonly Toggle _foldoutToggle;
        private readonly VisualElement _cards;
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

        // ゾーンの id が重なっている(壊れた保存・手で書いたプリセットなど)間は、鍵を番号にする(id で引くと 2 枚のカードが同じ
        // ゾーンを指す)。番号の鍵は並べ替えで別のゾーンを指しうるが、壊れた文書の間だけ。
        private bool _indexKeys;

        // 使用中の欄のために畳む/開くの切り替えを待っている間、空いたかを時々見る(ZoneToExpand)。
        private IVisualElementScheduledItem _expandWait;
        private const long ExpandWaitMs = 250;

        // 色の 2 行の色見本に残す幅(スポイトのボタンと並ぶサンプルカラーの色見本が潰れないように)と、カードの枠の余白＋ボタン間隔。
        private const float ColorSwatchMinWidth = 56f;
        private const float CardChrome = 16f;

        public ZoneListSection(IrocaWindow host) {
            Host = host;
            name = "iroca-zones";
            AddToClassList(UssClass);

            // 「通常 / 上級」モードトグルは廃止した。ゾーンごとの「詳細設定」折りたたみと同じ「どこまで見せるか」の軸を二重に
            // 制御しており、どちらを触ればよいのか分からなかった。表示の深さは「畳まれた折りたたみを開く」の一段に統一している
            // (2026-09-11 の UX 見直し)。
            _foldout = new Foldout { name = "iroca-zones-foldout" };
            _foldout.AddToClassList(UssClass + "__foldout");
            _foldoutToggle = _foldout.Q<Toggle>();
            _foldoutToggle.AddToClassList(UssClass + "__header");
            _foldout.text = "-";   // 見出しのラベルを作らせる(文言は Refresh)
            _foldout.Q<Label>(className: Foldout.textUssClassName)?.AddBoldClass(UssClass + "__title");
            _foldout.RegisterValueChangedCallback(e => {
                if (e.target == _foldout) {
                    Host.ZonesFoldout = e.newValue;
                    Refresh();
                }
            });
            Add(_foldout);

            // 中身の左の字下げを外すための目印(USS は自分の名前だけで選ぶ)。
            _foldout.Q(className: Foldout.contentUssClassName)?.AddToClassList(UssClass + "__foldout-content");

            _cards = new VisualElement { name = "iroca-zones-cards" };
            _cards.AddToClassList(UssClass + "__cards");
            _foldout.Add(_cards);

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
            // 2 色目以降も同じ操作で足す。空のゾーンを作る従来のボタンは、色を数値で入れたいとき用に横へ小さく残す。
            _addRow = new VisualElement { name = "iroca-zones-add-row" };
            _addRow.AddToClassList(UssClass + "__add-row");
            _addColor = new Button(() => {
                Host.ToggleNewZoneEyedropper();
                Refresh();
            }) { name = "iroca-zones-add-color" };
            _addColor.AddToClassList(UssClass + "__add-color");
            _addEmpty = new Button(() => {
                Host.AddEmptyZoneFromCard();
                Refresh();
            }) { name = "iroca-zones-add-empty" };
            _addEmpty.AddToClassList(UssClass + "__add-empty");
            _addRow.Add(_addColor);
            _addRow.Add(_addEmpty);
            _foldout.Add(_addRow);
            _foldout.Add(_indicator);
            _foldout.Add(_ghost);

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
            // いま直しているゾーンの枠・ドラッグの札の色はスキンで変える(IrocaColors.ActiveMaskTarget と同じ。USS の変数を
            // 付け替える)。スキンはエディタの設定で途中でも変わるので毎回写す。
            EnableInClassList(UssClass + "--light", !UnityEditor.EditorGUIUtility.isProSkin);
            bool open = Host.ZonesFoldout;
            if (_foldout.value != open) {
                _foldout.SetValueWithoutNotify(open);
            }
            // Foldout の text は見出しのラベルに写る(前と同じなら触らない)。
            string title = Localization.StepPrefixZones + Localization.ColorZones + (Host.StepZonesDone ? Localization.StepDoneMark : "");
            if (_foldout.text != title) {
                _foldout.text = title;
            }
            ZoneCard.SetTooltip(_foldoutToggle, Localization.ColorZonesTooltip);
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
            for (int i = 0; i < _keys.Count; i++) {
                if (!_byKey.TryGetValue(_keys[i], out var card)) {
                    card = new ZoneCard(this, _keys[i]);
                    card.Handle.AddManipulator(new ZoneDragManipulator(this, card));
                    _byKey.Add(_keys[i], card);
                }
                if (_cards.IndexOf(card) != i) {
                    // 並びを合わせるだけ(要素は動かしても、中の欄のフォーカスと色のウィンドウの行き先は保たれる)。
                    _cards.Insert(Mathf.Min(i, _cards.childCount), card);
                }
            }

            if (!open) {
                return;
            }

            // ラベルの幅(加工設定と同じ幅。色の 2 行だけは、スポイトのボタンと並ぶ色見本が潰れないよう詰める)。
            float contentW = _cards.layout.width;
            if (float.IsNaN(contentW) || contentW <= 1f) {
                contentW = 0f;
            }
            float labelW = Host.ZoneLabelWidth(contentW);
            float colorLabelW = contentW > 0f
                ? Mathf.Min(labelW, Mathf.Max(IrocaWindow.MinLabelWidth,
                    contentW - CardChrome - IrocaUiConsts.Layout.EyedropperButtonWidth - ColorSwatchMinWidth))
                : labelW;

            int current = Host.CurrentZoneIndex;
            int expanded = ZoneToExpand(zones, current);
            for (int i = 0; i < zones.Count; i++) {
                var card = _byKey[_keys[i]];
                card.ApplyLabelWidth(labelW, colorLabelW);
                card.Refresh(zones[i], expanded >= 0 && i != expanded, zones.Count >= 2 && i == current);
            }
        }

        private void RefreshAddRow() {
            bool first = !Host.AnyZoneEnabled;
            bool canSample = Host.CanSampleSource;
            bool armed = Host.EyedropperZoneId == IrocaWindow.NewZoneEyedropperId;
            ZoneCard.SetText(_addColor, armed ? Localization.StartWithEyedropperActive
                : first ? Localization.StartWithEyedropper : Localization.AddColorWithEyedropper);
            ZoneCard.SetTooltip(_addColor, canSample ? Localization.StartWithEyedropperTooltip : Localization.EyedropperDisabledNoSource);
            ZoneCard.SetClass(_addColor, ZoneCard.UssClass + "__button--armed", armed);
            ZoneCard.SetClass(_addRow, UssClass + "__add-row--first", first);
            if (_addColor.enabledSelf != canSample) {
                _addColor.SetEnabled(canSample);
            }
            ZoneCard.SetText(_addEmpty, Localization.AddZone);
            ZoneCard.SetTooltip(_addEmpty, Localization.AddZoneTooltip);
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
            if (zones.Count < 2 || current < 0 || current >= zones.Count) {
                return -1;
            }
            if (_dragCard != null) {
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
            bool inUse = want != now && Host.ZoneFieldsInUse();
            if (inUse) {
                WaitForFieldsToFree();
            } else {
                _expandWait?.Pause();
            }
            return ChooseExpanded(want, now, inUse);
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

        private void WaitForFieldsToFree() {
            if (_expandWait == null) {
                _expandWait = schedule.Execute(() => {
                    if (!Host.ZoneFieldsInUse()) {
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
            _ghostName.text = "☰  " + (zone == null || string.IsNullOrEmpty(zone.name) ? Localization.UnnamedZone : zone.name);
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
            float my = _foldout.contentContainer.WorldToLocal(position).y;
            Rect Local(ZoneCard c) => _foldout.contentContainer.WorldToLocal(c.worldBound);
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
