// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    // ゾーンリストの描画・編集（追加/削除/並べ替え）。並び順＝優先度。
    // GUILayout 安全のため、確定したミューテーションは次の Layout イベントで適用する（遅延ミューテーション）。
    public partial class IrocaWindow {
        [SerializeField] private bool zonesFoldout = true;

        // ExitGUI() をネストしたレイアウトグループ内から呼ぶと
        // Layout/Repaint 間のコントロール数不一致が起きるため、
        // 変更を次の Layout イベント開始時まで遅延させる。
        private bool _pendingAddZone;
        private int _pendingRemoveZoneIndex = -1;
        // ヘッダーの「リセット」(確認済み)。ゾーンが全部無くなるので、これも次の Layout で行う。
        private bool _pendingReset;

        // 「スポイトで変えたい色を選ぶ / 別の色を追加」のクリックで作るゾーン（NewZoneEyedropperId 参照）。
        // プレビューの MouseDown で受け、ゾーンの追加と色の設定をその後で一緒に行う(RequestNewZoneFromSample)。
        private bool _pendingNewZoneFromSample;
        private Color _pendingNewZoneColor;
        private Vector2 _pendingNewZoneUV;

        // 「いま直しているゾーン」= マスクの編集対象(_maskView.activeMaskTarget)。ブラシと、どのゾーンも塗って
        // いない所での右クリックの「ここも塗る / ここは塗らない / この部分だけ塗る」は、ここに当たる(塗られている所の
        // 右クリックは、塗っているゾーンに当たる。PreviewView.ShowPreviewContextMenu)。専用の選択操作は
        // 足さず(手数を増やさない)、最後に触ったゾーン(作った・カードのどこかを押した。スポイトや自動調整も
        // カードのボタンから始まる)へ追従させる。どれかはカードの枠で示す(ゾーンが 2 つ以上のとき。DrawZoneCard)。
        private void SetCurrentZoneIndex(int index) {
            if (_maskView == null || index < 0 || index >= zones.Count || _maskView.activeMaskTarget == index) {
                return;
            }
            _maskView.activeMaskTarget = index;
            _maskView.maskDirty = true;     // 明るく出すマスク(編集中)が変わる
            // ブラシを使っている間に替わったら、塗り先のゾーンを知らせる。カードを開いて設定を見ただけでも、次の一筆はそのゾーンに
            // 入る(開くと宛先も替わるのは今の仕様。点検の D-19 で (a) 今のままにして知らせる、に決めた)。
            if (_maskView.maskPaintActive) {
                ShowNotification(new GUIContent(string.Format(Localization.NotifyBrushTargetFormat,
                    _maskView.ActiveTargetName(), _maskView.ActiveLayerName())));
            }
            Repaint();
        }

        // 前の描画で記録したゾーンカードの矩形(カードを押したらそのゾーンを直す対象にする判定用)。
        [System.NonSerialized] private List<Rect> _zoneCardRects;
        // 同じ描画で記録した各カードの × の矩形(× を押しても直す対象を替えない判定用)と、描いている途中の 1 枚分。
        [System.NonSerialized] private List<Rect> _zoneRemoveRects;
        [System.NonSerialized] private Rect _lastRemoveButtonRect;
        // 描いている途中の矩形の置き場。イベントごとに List を作らず、Repaint のたびに上の記録と入れ替えて使い回す
        // (記録と置き場は、いつも別の List)。
        [System.NonSerialized] private List<Rect> _zoneCardRectsScratch, _zoneRemoveRectsScratch;

        private bool OnZoneRemoveButton(int index, Vector2 mouse) =>
            _zoneRemoveRects != null && index < _zoneRemoveRects.Count && _zoneRemoveRects[index].Contains(mouse);

        /// <summary>
        /// 「スポイトで色を追加」のクリックで、その色のゾーンを作る。クリックはプレビューの入力の途中なので、作るのはその後:
        /// 本体の次の Layout か、次のエディタの更新(EditorApplication.update を 1 回だけ)の先に来た方(印で二重に作らない)。
        /// 本体が裏のタブだと OnGUI が来ないので、別窓のプレビューでクリックしてもゾーンができなかった。
        /// (delayCall はテストランナーの数フレームでは回らなかったので、毎回回る update を使う。)
        /// </summary>
        internal void RequestNewZoneFromSample(Color picked, Vector2 uv) {
            _pendingNewZoneFromSample = true;
            _pendingNewZoneColor = picked;
            _pendingNewZoneUV = uv;
            EditorApplication.update -= ApplyPendingNewZoneFromSampleOnUpdate;
            EditorApplication.update += ApplyPendingNewZoneFromSampleOnUpdate;
            Repaint();
        }

        private void ApplyPendingNewZoneFromSampleOnUpdate() {
            EditorApplication.update -= ApplyPendingNewZoneFromSampleOnUpdate;
            ApplyPendingNewZoneFromSample();
        }

        private void ApplyPendingNewZoneFromSample() {
            if (this == null || !_pendingNewZoneFromSample) {
                return;
            }
            _pendingNewZoneFromSample = false;
            // 設定がオンなら自動調整まで済ませてから足す(IrocaWindow.AutoTune の AddZoneByEyedropper)。
            AddZoneByEyedropper(_pendingNewZoneColor, _pendingNewZoneUV);
        }

        // ゾーン並べ替え（ドラッグ）用。並び順が優先度なので、リスト上のドラッグで優先度を変える。
        // _dragZoneIndex: 現在ドラッグ中のゾーン index（-1 = ドラッグなし）。
        // _pendingReorder*: 確定した移動を次の Layout イベントで適用する（遅延ミューテーション）。
        private int _dragZoneIndex = -1;
        private int _pendingReorderFrom = -1;
        private int _pendingReorderTo = -1;
        // 掴んだ位置とゾーン上端の差。ゴースト(追従パネル)を掴んだ位置基準で描くために保持。
        private float _dragGrabOffsetY;
        // ドラッグ操作の hotControl 用 ID。HandleZoneReorderDrag で毎フレーム確保して保持し、
        // MouseDown で hotControl に据える。hotControl を取ると Unity がマウスをキャプチャし、
        // ウィンドウ外リリースでも MouseUp が届く＝_dragZoneIndex が残留して次の無関係な MouseUp で
        // 誤並べ替え（＝優先度変更＝出力変化）が確定する事故を防ぐ。
        private int _dragControlId;
        // ドラッグを始めたときに hotControl に据えた ID(離すときの照合に使う)。
        private int _dragCapturedId;

        /// <summary>☰ でゾーンを掴んで動かしている途中か。</summary>
        internal bool IsDraggingZone => _dragZoneIndex >= 0;

        /// <summary>
        /// ☰ を押してゾーンを掴む。マウスを掴み(hotControl)、ウィンドウの外で離しても MouseUp を受け取る。
        /// <paramref name="controlId"/> は前のフレームの <see cref="HandleZoneReorderDrag"/> が確保した ID。押したときの値を控え、
        /// 離すときはそれで照合する(並びが変わって次のフレームの ID がずれても離せるように)。internal はテストが呼ぶため。
        /// </summary>
        internal void BeginZoneDrag(int index, float grabOffsetY, int controlId) {
            _dragZoneIndex = index;
            _dragGrabOffsetY = grabOffsetY;
            _dragCapturedId = controlId;
            GUIUtility.hotControl = controlId;
        }

        /// <summary>
        /// ☰ のドラッグを並べ替えずにやめる。自分がマウスを掴んでいれば放す。ドラッグの途中でゾーンが減った・Undo で並びが
        /// 変わった・欄をたたんだときに呼ぶ。掴んだままにすると、離す処理(<see cref="HandleZoneReorderDrag"/>)が来ないので、
        /// ほかの操作がマウスを取れなくなる。
        /// </summary>
        private void CancelZoneDrag() {
            if (_dragZoneIndex < 0) {
                return;
            }
            _dragZoneIndex = -1;
            if (GUIUtility.hotControl == _dragCapturedId) {
                GUIUtility.hotControl = 0;
            }
            Repaint();
        }

        // 設定列のスクロールの見えている範囲(画面座標。前の Repaint のもの)。スクロールの外のクリックでも座標はスクロールの中へ
        // 写されるので、これを見ないと、書き出し欄を押したのに隠れたカードが選ばれる。
        [System.NonSerialized] private Rect _settingsScrollScreenRect;

        // 設定列の欄(IrocaWindow.Shell の DrawSettingsGUI)の最後で呼ぶ。欄はスクロールの中身なので、欄の座標でスクロール位置の所が
        // 見えている範囲の上端になる。
        private void RecordSettingsScrollRect() {
            if (Event.current.type != EventType.Repaint || _settingsScroll == null) {
                return;
            }
            var viewport = _settingsScroll.contentViewport.layout;
            if (float.IsNaN(viewport.width) || float.IsNaN(viewport.height)) {
                return;
            }
            var top = GUIUtility.GUIToScreenPoint(new Vector2(0f, _settingsScroll.scrollOffset.y));
            _settingsScrollScreenRect = new Rect(top, viewport.size);
        }

        /// <summary>設定列のスクロールの見えている高さ(前の Repaint のもの。まだなら 0)。</summary>
        internal float SettingsVisibleHeight => _settingsScrollScreenRect.height;

        // 設定列のスクロールの中身の下端(スクロールの中の座標。前の Repaint のもの。まだなら 0)。
        [System.NonSerialized] private float _settingsContentEnd;

        /// <summary>設定列の中身の高さ(前の Repaint のもの。まだなら 0)。見えている高さと比べて、欄を開いても収まるかを見る。</summary>
        internal float SettingsContentEnd => _settingsContentEnd;

        // 設定列のスクロールの中身を描き終えたところで呼ぶ(どのイベントでも呼んで、レイアウトの要素の数をそろえる)。
        private void RecordSettingsContentEnd() {
            float y = GUILayoutUtility.GetRect(0f, 0f).y;
            if (Event.current.type == EventType.Repaint) {
                _settingsContentEnd = y;
            }
        }

        private bool MouseInSettingsScroll() =>
            _settingsScrollScreenRect.width <= 0f
            || _settingsScrollScreenRect.Contains(GUIUtility.GUIToScreenPoint(Event.current.mousePosition));

        // ゾーンの並び(前に見たもの。下の ReleaseZoneFields)。
        [System.NonSerialized] private int _zoneOrderHash;

        private int ZoneOrderHash() {
            int hash = 17;
            var list = zones;
            if (list == null) {
                return hash;
            }
            unchecked {
                foreach (var z in list) {
                    hash = hash * 31 + (z?.id?.GetHashCode() ?? 0);
                }
            }
            return hash;
        }

        // 名前欄と色の窓は入力先をコントロールの番号で覚えていて、番号はカードの並びで決まる。並びが変わったら(並べ替え・削除・Undo・
        // 読み込み)手放す。残すと、打ちかけの名前や選びかけの色が別のゾーンに入る。
        private void ReleaseZoneFields() {
            int hash = ZoneOrderHash();
            if (hash == _zoneOrderHash) {
                return;
            }
            bool first = _zoneOrderHash == 0;
            _zoneOrderHash = hash;
            ForgetGoneZoneCardHeights();
            if (first) {
                return;
            }
            ReleaseZoneFieldsNow();
        }

        // 名前欄の入力のフォーカスと、この窓の色の欄から開いた色の窓を手放す(並びが変わった・別のカードを押して開くカードが替わる)。
        private void ReleaseZoneFieldsNow() {
            // 入力のフォーカスはエディタ全体で 1 つ。この窓に無いとき(AI が裏でゾーンを足した・ほかの窓で作業している間の Undo)は、
            // ほかの窓で打っている途中の欄を手放させない(この窓の名前欄は、フォーカスが無ければ打ちかけではない)。
            if (focusedWindow == this) {
                GUIUtility.keyboardControl = 0;
                EditorGUIUtility.editingTextField = false;
            }
            // 色の窓(Unity の ColorPicker)もエディタ全体で 1 つ。この窓の色の欄から開いたものだけを閉じる(以前は、マテリアルの
            // インスペクタやほかのツールから開いた色の窓まで閉じていた)。
            foreach (var w in Resources.FindObjectsOfTypeAll<EditorWindow>()) {
                if (w.GetType().Name == ColorPickerTypeName && ColorPickerMayBelongTo(w, this)) {
                    w.Close();
                }
            }
        }

        /// <summary>
        /// この窓のゾーンの欄が使用中か: ボタン・スライダーを押している途中、名前欄に打っている途中、この窓の色の欄から開いた
        /// 色の窓が出ている。使用中に開くカードを替えると、コントロールの番号がずれて、押したボタンが効かない・打ちかけの名前や
        /// 選びかけの色が別のゾーンに入る。
        /// </summary>
        private bool ZoneFieldsInUse() {
            if (GUIUtility.hotControl != 0) {
                return true;
            }
            if (focusedWindow == this && EditorGUIUtility.editingTextField) {
                return true;
            }
            foreach (var w in Resources.FindObjectsOfTypeAll<EditorWindow>()) {
                if (w.GetType().Name == ColorPickerTypeName && ColorPickerMayBelongTo(w, this)) {
                    return true;
                }
            }
            return false;
        }

        // 欄が使用中なので、開くカードの切り替えを待っているか。空いたら描き直す(TickZoneExpandWait)。
        [System.NonSerialized] private bool _zoneExpandWaiting;
        [System.NonSerialized] private double _zoneExpandCheckAt;
        private const double ZoneExpandCheckSeconds = 0.25;

        // EditorApplication.update から(TickRepaintWatch)。待っている間は描き直しを繰り返さず、欄が空いたかを時々見る。
        private void TickZoneExpandWait() {
            if (!_zoneExpandWaiting || EditorApplication.timeSinceStartup < _zoneExpandCheckAt) {
                return;
            }
            _zoneExpandCheckAt = EditorApplication.timeSinceStartup + ZoneExpandCheckSeconds;
            if (!ZoneFieldsInUse()) {
                _zoneExpandWaiting = false;
                Repaint();
            }
        }

        private const string ColorPickerTypeName = "ColorPicker";

        // 色の窓は、開いた欄のある窓の表示枠(GUIView)を覚えていて、選んだ色をそこへ送る。持ち主を知る公開の API は無いので、
        // 非公開のフィールドを読む(名前は 2022.3・6000.0 で同じ。docs/unity-version-migration.md の「公開されていない API」)。
        private const System.Reflection.BindingFlags PrivateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        private static readonly System.Reflection.FieldInfo s_windowView = typeof(EditorWindow).GetField("m_Parent", PrivateInstance);
        private static System.Type s_pickerType;
        private static System.Reflection.FieldInfo s_pickerView;

        /// <summary>
        /// 色の窓 <paramref name="picker"/> が、<paramref name="window"/> の色の欄から開いたものでありうるか。
        /// 確かめられないとき(将来の Unity で中身が変わった)は true(以前と同じく閉じる。閉じないと、選びかけの色が
        /// 並びの変わった別のゾーンへ入る)。
        /// </summary>
        internal static bool ColorPickerMayBelongTo(EditorWindow picker, EditorWindow window) {
            if (picker == null || window == null) {
                return false;
            }
            try {
                var type = picker.GetType();
                if (s_pickerType != type) {
                    s_pickerType = type;
                    s_pickerView = type.GetField("m_DelegateView", PrivateInstance);
                }
                if (s_pickerView == null || s_windowView == null) {
                    return true;
                }
                return SameView(s_pickerView.GetValue(picker), s_windowView.GetValue(window));
            } catch (System.Exception) {
                return true;
            }
        }

        // 表示枠が同じか。どちらかが無い(窓が表示されていない・色の窓がどこにも結び付いていない)なら、この窓のものではない。
        internal static bool SameView(object pickerView, object windowView)
            => pickerView != null && windowView != null && ReferenceEquals(pickerView, windowView);

        private void ProcessPendingZoneChanges() {
            if (Event.current.type != EventType.Layout) {
                return;
            }
            if (_pendingReset) {
                _pendingReset = false;
                // 押してからここまでの間にテクスチャが外れた・ジョブが始まったなら、何もしない(ボタンを無効にする条件と同じ)。
                if (SourceTexture != null && !IsJobBlockingUI) {
                    ResetCurrentSession();
                }
            }
            ReleaseZoneFields();

            if (_pendingRemoveZoneIndex >= 0) {
                int idx = _pendingRemoveZoneIndex;
                _pendingRemoveZoneIndex = -1;
                var removing = zones != null && idx < zones.Count ? zones[idx] : null;
                string removedName = removing == null || string.IsNullOrEmpty(removing.name) ? Localization.UnnamedZone : removing.name;
                // ゾーンとそのマスクを消す(Undo 1 ステップで両方戻る。EditingSession.RemoveZoneAt)。
                // × に確認は出さない(手数を増やさない)代わりに、戻し方を知らせる。
                if (Editing.RemoveZoneAt(idx)) {
                    _maskView.OnZoneRemoved(idx);
                    ShowNotification(new GUIContent(string.Format(Localization.NotifyZoneRemovedFormat, removedName)));
                }
            }
            if (_pendingAddZone) {
                _pendingAddZone = false;
                SetCurrentZoneIndex(Editing.AddZone());
            }
            ApplyPendingNewZoneFromSample();
            if (_pendingReorderFrom >= 0 && _pendingReorderTo >= 0) {
                int from = _pendingReorderFrom;
                int to = _pendingReorderTo;
                _pendingReorderFrom = -1;
                _pendingReorderTo = -1;
                // 並び順(優先度)だけを変え、編集中マスクターゲット(index 参照)を移動に追従させる。
                if (Editing.MoveZone(from, to)) {
                    _maskView.OnZoneReordered(from, to);
                }
            }
            ReleaseZoneFields();
        }

        // ゾーンリストのヘッダ行は毎フレーム×ゾーン数で描画されるため、GUIStyle/GUIContent を
        // 静的キャッシュして毎フレームのアロケーションを避ける。文字列は Localization 由来なので、
        // 言語切替時(CurrentLanguage 変化)だけ再構築する。GUIContent は IMGUI が即時消費するため
        // 単一インスタンスの共有で問題ない。
        private static GUIStyle s_dragHandleStyle;
        private static LanguageMode s_zoneCacheLang = (LanguageMode)(-1);
        private static GUIContent[] s_languageLabels;
        private static GUIContent s_dragHandleContent, s_zoneEnabledContent, s_zoneNameContent,
            s_removeZoneContent, s_zoneSoloContent,
            s_autoTuneEnabledContent, s_autoTuneDisabledContent,
            s_eyedropperIdleContent, s_eyedropperActiveContent,
            s_seedPickIdleContent, s_seedPickActiveContent,
            s_sampleUvMissingContent;

        private static void EnsureZoneListCache() {
            if (s_dragHandleStyle == null) {
                s_dragHandleStyle = new GUIStyle(EditorStyles.label) {
                    alignment = TextAnchor.MiddleCenter,
                    fontStyle = FontStyle.Bold,
                };
            }
            if (s_zoneCacheLang == Localization.CurrentLanguage && s_dragHandleContent != null) {
                return;
            }
            s_zoneCacheLang = Localization.CurrentLanguage;
            s_languageLabels = new[] {
                new GUIContent(Localization.LangAuto, Localization.LanguageToolbarTooltip),
                new GUIContent(Localization.LangJapanese, Localization.LanguageToolbarTooltip),
                new GUIContent(Localization.LangEnglish, Localization.LanguageToolbarTooltip),
            };
            s_dragHandleContent = new GUIContent("☰", Localization.ZoneDragHandleTooltip);
            s_zoneEnabledContent = new GUIContent("", Localization.ZoneEnabledTooltip);
            s_zoneNameContent = new GUIContent("", Localization.ZoneNameTooltip);
            s_removeZoneContent = new GUIContent("×", Localization.RemoveZoneTooltip);
            s_autoTuneEnabledContent = new GUIContent(Localization.AutoTune, Localization.AutoTuneTooltip);
            s_autoTuneDisabledContent = new GUIContent(Localization.AutoTune, Localization.AutoTuneDisabledTooltip);
            s_eyedropperIdleContent = new GUIContent(Localization.EyedropperIdle, Localization.EyedropperTooltip);
            s_eyedropperActiveContent = new GUIContent(Localization.EyedropperActive, Localization.EyedropperTooltip);
            s_zoneSoloContent = new GUIContent(Localization.ZoneSolo, Localization.ZoneSoloTooltip);
            s_seedPickIdleContent = new GUIContent(Localization.FloodFillSeedPick, Localization.FloodFillSeedPickTooltip);
            s_seedPickActiveContent = new GUIContent(Localization.FloodFillSeedPickActive, Localization.FloodFillSeedPickTooltip);
            s_sampleUvMissingContent = new GUIContent(Localization.SampleUvMissing, Localization.SampleUvTooltip);
        }

        private void DrawZoneList() {
            // 「通常 / 上級」モードトグルは廃止した。ゾーンごとの「詳細設定」折りたたみと
            // 同じ「どこまで見せるか」の軸を二重に制御しており（プリセットの「詳細」を
            // 含めると三重）、どちらを触ればよいのか分からなかった。表示の深さは
            // 「畳まれた折りたたみを開く」の一段に統一している（2026-09-11 の UX 見直し）。
            // 旧・上級限定のパラメータは、ゾーン側は「詳細設定」内の「マッチング距離の重み」、
            // 加工設定側は「詳細設定」の折りたたみへ移した。
            zonesFoldout = FoldoutHeaderGroupKeepingChanged(zonesFoldout,
                TempContent.Of(Localization.StepPrefixZones + Localization.ColorZones
                    + (StepZonesDone ? Localization.StepDoneMark : ""), Localization.ColorZonesTooltip));
            if (!zonesFoldout) {
                // たたんでいる間は離す処理(HandleZoneReorderDrag)を通らない。
                CancelZoneDrag();
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            // 並び順＝優先度（重なりは上のゾーンのみ適用）。説明は ☰ ハンドルのツールチップ
            // (ZoneDragHandleTooltip) に集約し、常時表示の HelpBox は置かない。

            // 掴んでいたゾーンが消えた(自動化・プリセットの読み込みなど)。掴んだ番号のままでは離す処理を通らない。
            if (_dragZoneIndex >= zones.Count) {
                CancelZoneDrag();
            }

            // ドラッグハンドル用スタイルとヘッダ行の GUIContent は静的キャッシュを使う
            // (毎フレーム×ゾーン数のアロケーション回避。言語切替時のみ再構築)。
            EnsureZoneListCache();
            var zoneRects = _zoneCardRectsScratch ??= new List<Rect>(zones.Count);
            zoneRects.Clear();

            // カードのどこかを押したら、そのゾーンを「いま直しているゾーン」にする。カードの中の操作より
            // 先に見るので、前の描画で記録した矩形で判定する(イベントは消費しない＝押した操作はそのまま効く)。
            var ev = Event.current;

            // 開いておくカードは Layout のときだけ決める。押したイベントの途中で畳む/開くを変えると、Layout で
            // 並べた要素と食い違って IMGUI がエラーを出す。押した結果は次の Layout(Repaint の前)で開く。
            // ドラッグ中は変えない。☰ を押すとカードを押したことにもなり、たたんだカードなら次の Layout で開く。
            // ドラッグの途中で並びが変わると、ドラッグ用の control ID(HandleZoneReorderDrag)が押したときと
            // ずれて、離してもドラッグが終わらなかった。開くのは離した後の Layout。
            // 欄を使っている間も変えない(ZoneFieldsInUse)。見えている高さが変わっただけ(窓の大きさ・案内の出入り)でも開く
            // カードは替わるので、使用中に番号がずれると、押したボタンが効かない・打ちかけの名前や色が別のゾーンに入る。
            // 欄が空いたら替える(TickZoneExpandWait が描き直す)。
            if (ev.type == EventType.Layout && _dragZoneIndex < 0) {
                ForgetZoneCardHeightsOnLanguageChange();
                int want = ZoneToExpand();
                if (want == _expandedZoneIndex) {
                    _zoneExpandWaiting = false;
                } else if (ZoneFieldsInUse()) {
                    _zoneExpandWaiting = true;
                } else {
                    _expandedZoneIndex = want;
                    _zoneExpandWaiting = false;
                }
            }
            if (ev.type == EventType.MouseDown && _zoneCardRects != null && MouseInSettingsScroll()) {
                for (int i = 0; i < _zoneCardRects.Count && i < zones.Count; i++) {
                    if (!_zoneCardRects[i].Contains(ev.mousePosition)) {
                        continue;
                    }
                    // × は押したゾーンを消すだけで、直す対象を替えない。替えると、消した後に同じ位置の別のゾーンが直す対象に
                    // なっていた(A を直している途中に B を消すと C に替わる)。
                    if (!OnZoneRemoveButton(i, ev.mousePosition)) {
                        SetCurrentZoneIndex(i);
                        // 別のカードを押して開くカードが替わるなら、前のカードの名前欄・色の窓はここで手放す(押した人は次へ移った)。
                        // 手放さないと、使用中として切り替えを待ち、押したカードが開かない。番号がずれるのは次の Layout なので、
                        // いま押した先のボタン・欄はそのまま効く。
                        if (ZoneToExpand() != _expandedZoneIndex) {
                            ReleaseZoneFieldsNow();
                        }
                    }
                    break;
                }
            }

            int removeIndex = -1;
            var removeRects = _zoneRemoveRectsScratch ??= new List<Rect>(zones.Count);
            removeRects.Clear();
            for (int i = 0; i < zones.Count; i++) {
                _lastZoneDetailFoldoutBottom = -1f;
                if (DrawZoneCard(zones[i], i)) {
                    removeIndex = i;
                }
                removeRects.Add(_lastRemoveButtonRect);
                // ドロップ位置判定・インジケータ描画用に、このゾーン全体の矩形を記録。
                // GetLastRect は Layout パスではダミー値だが、判定・描画は非 Layout パスでのみ行う。
                var cardRect = GUILayoutUtility.GetLastRect();
                zoneRects.Add(cardRect);
                if (ev.type == EventType.Repaint) {
                    RecordZoneCardOpenHeight(zones[i], cardRect, _lastZoneDetailFoldoutBottom);
                }
                EditorGUILayout.Space(2);
            }

            if (ev.type == EventType.Repaint) {
                // いまの矩形を記録にし、前の記録だった List を次のイベントの置き場にする。
                _zoneCardRectsScratch = _zoneCardRects;
                _zoneCardRects = zoneRects;
                _zoneRemoveRectsScratch = _zoneRemoveRects;
                _zoneRemoveRects = removeRects;
                // 測った高さで畳む/開くが変わるなら、もう 1 回描く(エディタウィンドウは頼まないと描き直さない)。
                // 見積もりは開いたときの高さだけで決まり、畳んだ結果には左右されないので繰り返さない。
                // 欄の使用中で待っている間は頼まない(毎フレーム描き直し続けることになる。空いたら TickZoneExpandWait が頼む)。
                if (_dragZoneIndex < 0 && !_zoneExpandWaiting && ZoneToExpand() != _expandedZoneIndex) {
                    Repaint();
                }
            }

            HandleZoneReorderDrag(zoneRects);

            if (removeIndex >= 0) {
                _pendingRemoveZoneIndex = removeIndex;
                Repaint();
            }

            DrawAddColorRow();

            EditorGUILayout.EndFoldoutHeaderGroup();
            EditorGUILayout.Space(4);
        }

        // 色を足す入口は「スポイトで色を選ぶ → プレビューをクリック」に一本化する（NewZoneEyedropperId 参照）。
        // 有効なゾーンが無いときは大きく出して開始点にし（条件は NextStepHint の NextStepAddZone と揃える）、
        // あるときは「別の色を追加」として 2 色目以降も同じ操作で足す。以前は 2 色目から
        // 「+ ゾーン追加」→「スポイト」→ クリックの 3 手で、1 色目と操作が違っていた（2026-10-05）。
        // 空のゾーンを作る従来の入口は、色を数値で入れたいとき用に横へ小さく残す。
        private void DrawAddColorRow() {
            bool first = !HasEnabledZone;
            bool canSample = CanReadSource(SourceTexture);
            bool armed = EyedropperZoneId == NewZoneEyedropperId;
            var height = GUILayout.Height(first
                ? EditorGUIUtility.singleLineHeight * 1.8f
                : EditorGUIUtility.singleLineHeight + 2f);

            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!canSample)) {
                var content = TempContent.Of(
                    armed ? Localization.StartWithEyedropperActive
                          : first ? Localization.StartWithEyedropper : Localization.AddColorWithEyedropper,
                    Localization.StartWithEyedropperTooltip);
                // MinWidth(0): 狭い設定列でも右の「+ 空のゾーン」を押し出さず、こちらが縮む。
                if (ArmedToggleButton(content, armed, height, GUILayout.MinWidth(0), GUILayout.ExpandWidth(true))) {
                    // トグル: 武装↔解除。
                    ArmEyedropper(armed ? null : NewZoneEyedropperId);
                    if (!armed) {
                        EnsureClickablePreview();
                        WarmAiForPick();   // クリックの後の自動調整の待ちを短くする
                    }
                    Repaint();
                }
            }

            if (ButtonKeepingChanged(TempContent.Of(Localization.AddZone, Localization.AddZoneTooltip),
                    height, GUILayout.ExpandWidth(false))) {
                _pendingAddZone = true;
                Repaint();
            }
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>
        /// 武装トグルボタン（色の追加・ゾーンのスポイト・シード指定）。武装中は背景を強調色にし、押されたら true を返す。
        /// 武装は出力を変えないので、ボタンが立てる GUI.changed を押す前の値へ戻す。
        /// 設定列は ChangeCheck で囲まれており、立ったままだと押すたびにプレビューを再生成していた。
        /// 押されたときの処理（武装 id の付け替え・Repaint）は GUI.changed にも背景色にも触れないので、
        /// 戻した後に呼び出し側で行う。DisabledScope は呼び出し側に置く。
        /// </summary>
        /// <summary>
        /// 編集内容を変えないボタン(ソロ・×・「+ 空のゾーン」・自動調整)。押すと立つ GUI.changed を戻す
        /// (<see cref="ArmedToggleButton"/> と同じ理由)。ソロは表示だけ、× と追加は次の Layout でゾーンを足し引きした所が
        /// 変更を知らせ、自動調整は結果を当てた所が知らせるので、押した時点で立てる必要が無い。立ったままだと、押すたびに
        /// プレビューの作り直しと 2 秒後の保存の試みが余分に走り、自動調整では解析と CPU を取り合っていた。
        /// </summary>
        private static bool ButtonKeepingChanged(GUIContent content, params GUILayoutOption[] options) {
            bool prevChanged = GUI.changed;
            bool clicked = GUILayout.Button(content, options);
            GUI.changed = prevChanged;
            return clicked;
        }

        private static bool ArmedToggleButton(GUIContent content, bool armed, params GUILayoutOption[] options) {
            var prevBg = GUI.backgroundColor;
            if (armed) {
                GUI.backgroundColor = IrocaColors.ActiveMaskTarget;
            }
            bool prevChanged = GUI.changed;
            bool clicked = GUILayout.Button(content, options);
            GUI.changed = prevChanged;
            GUI.backgroundColor = prevBg;
            return clicked;
        }

        // 中身まで開いて描くカード(いま直しているゾーン)。-1 = 全部開く(ゾーンが 1 つ・全ゾーン共通を直しているとき)。
        // 決めるのは Layout のときだけ(DrawZoneList)。
        [System.NonSerialized] private int _expandedZoneIndex = -1;

        // カードを開いて描いたときの高さ(ゾーンの id ごと。前の Repaint のもの)。詳細設定は閉じた高さで数える。
        [System.NonSerialized] private readonly Dictionary<string, float> _zoneCardOpenHeights = new Dictionary<string, float>();

        // 描いたばかりのカードの「詳細設定」の行の下端(Repaint のときだけ。-1 = 畳んで描いたので行が無い)。
        [System.NonSerialized] private float _lastZoneDetailFoldoutBottom = -1f;

        // 詳細設定を閉じたカードで測った、その行の下端からカードの下端までの高さ(枠の内側の余白)。-1 = まだ測っていない。
        [System.NonSerialized] private float _zoneCardTailBelowDetail = -1f;

        // いまのゾーンに無い id の高さを忘れる(消したゾーン・前のテクスチャ)。残すと、まだ測っていないカードの見積もり
        // (測ったものの最大)に効いて、畳みすぎる。
        private void ForgetGoneZoneCardHeights() {
            if (_zoneCardOpenHeights.Count == 0) {
                return;
            }
            List<string> gone = null;
            foreach (var id in _zoneCardOpenHeights.Keys) {
                bool alive = false;
                foreach (var z in zones) {
                    if (z != null && z.id == id) {
                        alive = true;
                        break;
                    }
                }
                if (!alive) {
                    (gone ??= new List<string>()).Add(id);
                }
            }
            if (gone == null) {
                return;
            }
            foreach (var id in gone) {
                _zoneCardOpenHeights.Remove(id);
            }
        }

        // 高さを測ったときの表示言語。言語を替えると行の折り返しが変わるので、測り直す。
        [System.NonSerialized] private bool _zoneHeightsEnglish;

        private void ForgetZoneCardHeightsOnLanguageChange() {
            bool english = !Localization.IsJapanese;
            if (english == _zoneHeightsEnglish) {
                return;
            }
            _zoneHeightsEnglish = english;
            _zoneCardOpenHeights.Clear();
            _zoneCardTailBelowDetail = -1f;
        }

        /// <summary>
        /// 開いて描いたカードの高さを、詳細設定を閉じたときの高さで覚える(畳むかどうかの見積もり。ZoneToExpand)。
        /// 詳細設定の中身まで数えると、どれか 1 枚で開いただけで全部開いた高さが列を超え、ほかのカードが畳まれていた。
        /// 詳細設定は開けば中身だけで列を越えやすく、開いたのは使う人なので、その分は列をスクロールしてもらう
        /// (2026-11-12 のユーザーの要望: 詳細設定の開け閉めで畳む/開くが変わらないように)。
        /// </summary>
        private void RecordZoneCardOpenHeight(ColorZone zone, Rect cardRect, float detailFoldoutBottom) {
            if (detailFoldoutBottom < 0f || string.IsNullOrEmpty(zone.id)) {
                return;
            }
            float tail = cardRect.yMax - detailFoldoutBottom;
            if (!zone.detailFoldout) {
                _zoneCardTailBelowDetail = tail;
                _zoneCardOpenHeights[zone.id] = cardRect.height;
                return;
            }
            if (_zoneCardTailBelowDetail < 0f) {
                // まだ閉じたカードを描いていない。枠の内側の下の余白で見積もる。
                _zoneCardTailBelowDetail = Mathf.Max(EditorStyles.helpBox.padding.bottom, EditorStyles.foldout.margin.bottom);
            }
            _zoneCardOpenHeights[zone.id] = detailFoldoutBottom - cardRect.y + _zoneCardTailBelowDetail;
        }

        /// <summary>
        /// 開いておくカードの番号(-1 = 全部開く)。全部のカードを開くと設定列の見えている高さに収まらないときだけ、
        /// いま直しているゾーンのカードを残してほかを畳む。収まるなら全部開く(畳むと、別のゾーンの値を見る・触るのに
        /// 1 回押す手間が増える。2026-11-12 のユーザーの要望で、常に畳むのをやめた)。
        /// 開いたときの高さは前に開いて描いたときの実測で、まだ測っていないカードは測ったものの最大で見積もる。
        /// </summary>
        private int ZoneToExpand() {
            int cur = _maskView != null ? _maskView.activeMaskTarget : -1;
            if (zones.Count < 2 || cur < 0 || cur >= zones.Count) {
                return -1;
            }
            float visible = _settingsScrollScreenRect.height;
            if (visible <= 0f || _zoneCardOpenHeights.Count == 0) {
                return -1;
            }
            float known = 0f;
            foreach (var h in _zoneCardOpenHeights.Values) {
                known = Mathf.Max(known, h);
            }
            // 欄の見出しと「別の色を追加」の行のぶん。
            float total = (EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing) * 3f;
            foreach (var z in zones) {
                total += (z.id != null && _zoneCardOpenHeights.TryGetValue(z.id, out float h) ? h : known) + 2f;
            }
            return total > visible ? cur : -1;
        }

        // 1 ゾーン分のカード（ヘッダ行＋採色/変更先＋自動調整＋許容範囲＋模様保持/出力彩度＋
        // 畳んだ詳細設定）を描画する。
        // 全部のカードを開くと設定列に収まらないときだけ、いま直しているゾーンのカードを開き、ほかは見出しの 1 行に畳む
        // (ZoneToExpand)。1 枚 8 行ほどあり、4〜5 色に増えると目的のゾーンまでスクロールが要ったため。開くのに
        // 専用の操作は足さず、「カードを押すと、そのゾーンを直す」に相乗りする(押したカードが開く)。
        // 戻り値 true = このカードの削除(×)ボタンが押された。
        private bool DrawZoneCard(ColorZone zone, int index) {
            bool removeRequested = false;
            zone.EnsureId();
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);

            if (DrawZoneHeaderRow(zone, index)) {
                removeRequested = true;
            }

            if (_expandedZoneIndex >= 0 && index != _expandedZoneIndex) {
                EditorGUILayout.EndVertical();
                return removeRequested;
            }

            // ゾーン別マスクの編集は除外マスク欄の「編集対象」プルダウン＋「ブラシで編集」に
            // 一本化した（かつてここにあった専用ボタンは経路重複のため削除）。

            // 選択モード(UV の矩形で選ぶ)の欄は出さない。0.1.0 のプリセットから来た矩形のゾーンは、画面には欄が無いまま、
            // 保存されている矩形でそのまま動く(Core の SelectionMode.Rect の経路は互換のために残してある)。

            DrawZoneColorRows(zone);

            // スポイト位置が無いときだけ知らせる。自動調整はこの位置に AI マスク提案をかけて証拠にするため、
            // 位置が無いゾーン（カラーフィールドで色を決めた／Undo で無効化された）では
            // 導出経路が変わる。押してから通知で知るのでは遅いので、事前に見えるようにする。
            // 位置があるのは普通の状態なので、常時の 1 行は出さない（2026-10-04、カードの常時表示を減らした）。
            if (zone.HasSampleColor && !zone.HasSampleUV) {
                // 折り返しあり: 英語文は狭い設定列の 1 行に収まらず、末尾（肝心の
                // "AI suggestion"）が欠けていた。GUILayout.Label は折り返し後の高さを確保する
                // （EditorGUILayout.LabelField は 1 行固定高で、折り返した 2 行目が隠れる）。
                GUILayout.Label(s_sampleUvMissingContent, EditorStyles.wordWrappedMiniLabel);
            }

            DrawZoneAutoTuneButton(zone);

            // 手で動かしたら、自動調整が入れた照合の上限距離を外す(SetToleranceManually)。スライダーが Undo を記録してから
            // 返すので、許容範囲と上限は同じ Undo で戻る。
            zone.SetToleranceManually(UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.Tolerance, Localization.ToleranceTooltip),
                zone.tolerance, 0f, 1f));

            // 変更先カラーは自動調整の入力なのでボタンの上（採色の直下）へ移した。
            // ここには自動調整が書き換える出力系スライダーだけを残す。
            zone.valueBlend = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.PatternPreserve, Localization.PatternPreserveTooltip),
                zone.valueBlend, 0f, 1f);
            zone.outputSaturation = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.OutputSaturation, Localization.OutputSaturationTooltip),
                zone.outputSaturation, 0f, 1f);

            // 基本の項目（色・自動調整・許容範囲・模様保持・出力彩度）だけを常時見せ、
            // 残り（連続領域モードを含む）は「詳細設定」へ畳む（既定で閉じる）。旧・上級モード限定だった
            // マッチング距離の重みもこの中に入っている（モードトグル廃止。DrawZoneList 参照）。
            EditorGUILayout.Space(2);
            zone.detailFoldout = FoldoutKeepingChanged(
                zone.detailFoldout,
                TempContent.Of(Localization.ZoneDetailFoldout, Localization.ZoneDetailFoldoutTooltip));
            if (Event.current.type == EventType.Repaint) {
                // 畳むかどうかの見積もりは詳細設定を閉じた高さで測る(ZoneToExpand)。ここが閉じたカードの下端の手前。
                _lastZoneDetailFoldoutBottom = GUILayoutUtility.GetLastRect().yMax;
            }
            if (zone.detailFoldout) {
                DrawZoneAdvancedParams(zone);
            }

            EditorGUILayout.EndVertical();

            // いま直しているゾーン(ブラシと、塗られていない所での右クリックの宛先)を枠で示す。ゾーンが 1 つなら自明なので出さない。
            if (Event.current.type == EventType.Repaint && zones.Count >= 2
                && _maskView != null && _maskView.activeMaskTarget == index) {
                DrawRectOutline(GUILayoutUtility.GetLastRect(), IrocaColors.ActiveMaskTarget, 2f);
            }
            return removeRequested;
        }

        // カードの見出し行（ドラッグハンドル・有効・名前・ソロ・削除）。
        // 戻り値 true = 削除(×)ボタンが押された。
        private bool DrawZoneHeaderRow(ColorZone zone, int index) {
            bool removeRequested = false;
            EditorGUILayout.BeginHorizontal();
            // ドラッグハンドル: 掴んでリストを並べ替える＝優先度を変える。
            // 幅は行高(singleLineHeight)に追従させ、エディタのフォントサイズが大きいときも
            // 縦長に潰れないようにする（高さだけ追従して幅が固定だと非対称になる）。
            float rowH = EditorGUIUtility.singleLineHeight;
            GUILayout.Label(s_dragHandleContent,
                s_dragHandleStyle, GUILayout.Width(rowH), GUILayout.Height(rowH));
            Rect handleRect = GUILayoutUtility.GetLastRect();
            EditorGUIUtility.AddCursorRect(handleRect, MouseCursor.Pan);
            if (GUI.enabled && Event.current.type == EventType.MouseDown
                && handleRect.Contains(Event.current.mousePosition) && MouseInSettingsScroll()) {
                BeginZoneDrag(index, Event.current.mousePosition.y - handleRect.y, _dragControlId);
                Event.current.Use();
            }
            zone.enabled = UndoHelper.ToggleLeft(UndoTarget,
                s_zoneEnabledContent,
                zone.enabled, GUILayout.Width(rowH));
            // MinWidth(0): ラベル無しでも EditorGUILayout.TextField(GUIContent, ...) は
            // 「labelWidth + fieldWidth + 5」を最小幅として要求する。ソロボタンを足した
            // この行は設定列で最も幅を要求し、スクロール内容がカラムより広がって全行の右端が
            // 縦スクロールバーの下に隠れていた。名前欄だけを伸縮させて行をカラム内に収める。
            zone.name = UndoHelper.TextField(UndoTarget,
                s_zoneNameContent,
                zone.name,
                GUILayout.MinWidth(0), GUILayout.ExpandWidth(true));

            // 元の色 → 変更先の色の見本。畳んだカードでも、どのゾーンが何色を何色に変えるかが名前を読まずに分かる。
            DrawZoneHeaderSwatches(zone, rowH);

            // ソロ表示: このゾーンだけでプレビューを作り直す。ゾーンが実際にどこを拾って
            // いるかを確かめる手段が差分表示（全ゾーン混在）しか無かったため追加した。
            // 表示専用で、保存内容には影響しない（Undo にも載せない＝編集ではない）。
            {
                bool soloed = !string.IsNullOrEmpty(zone.id) && SoloZoneId == zone.id;
                var prevSoloBg = GUI.backgroundColor;
                if (soloed) {
                    GUI.backgroundColor = IrocaColors.ActiveMaskTarget;
                }
                if (ButtonKeepingChanged(s_zoneSoloContent, GUILayout.Width(IrocaUiConsts.Layout.SmallButtonWidth))) {
                    zone.EnsureId();
                    SetSoloZone(soloed ? null : zone.id);
                    Repaint();
                }
                GUI.backgroundColor = prevSoloBg;
            }

            // 「ソロ」と × の押し間違いを減らす隙間。
            GUILayout.Space(RemoveButtonGap);
            if (ButtonKeepingChanged(s_removeZoneContent, GUILayout.Width(IrocaUiConsts.Layout.RemoveButtonWidth))) {
                removeRequested = true;
            }
            // カードを押したときに × かを見分ける(DrawZoneList)。
            _lastRemoveButtonRect = GUILayoutUtility.GetLastRect();
            EditorGUILayout.EndHorizontal();
            return removeRequested;
        }

        // 見出しの「ソロ」と × の間の隙間。
        private const float RemoveButtonGap = 8f;

        // 見出しの色見本 1 つの幅と、2 つの間の矢印の幅。
        private const float HeaderSwatchWidth = 14f;
        private const float HeaderSwatchArrowWidth = 14f;

        /// <summary>
        /// カードの見出しに「元の色 → 変更先の色」の小さな見本を描く(表示だけ)。まだ決めていない色は枠だけにする。
        /// </summary>
        private static void DrawZoneHeaderSwatches(ColorZone zone, float rowH) {
            var rect = GUILayoutUtility.GetRect(HeaderSwatchWidth * 2f + HeaderSwatchArrowWidth, rowH,
                GUILayout.Width(HeaderSwatchWidth * 2f + HeaderSwatchArrowWidth), GUILayout.Height(rowH));
            // ツールチップのためのラベル(描くのは下の見本と矢印)。
            GUI.Label(rect, TempContent.Of("", Localization.ZoneHeaderSwatchTooltip));
            if (Event.current.type != EventType.Repaint) {
                return;
            }
            float pad = 3f;
            var from = new Rect(rect.x, rect.y + pad, HeaderSwatchWidth, rect.height - pad * 2f);
            var to = new Rect(rect.xMax - HeaderSwatchWidth, from.y, HeaderSwatchWidth, from.height);
            DrawHeaderSwatch(from, zone.sampleColor, zone.HasSampleColor);
            DrawHeaderSwatch(to, zone.targetColor, zone.HasTargetColor);
            var arrow = new Rect(from.xMax, rect.y, HeaderSwatchArrowWidth, rect.height);
            EditorStyles.centeredGreyMiniLabel.Draw(arrow, TempContent.Of("→"), false, false, false, false);
        }

        private static void DrawHeaderSwatch(Rect r, Color color, bool set) {
            var edge = new Color(0f, 0f, 0f, 0.5f);
            if (set) {
                color.a = 1f;
                EditorGUI.DrawRect(r, color);
            }
            DrawRectOutline(r, edge, 1f);
        }

        // カードの色の 2 行（サンプルカラー＋スポイト、変更先カラー）。
        private void DrawZoneColorRows(ColorZone zone) {
            // ColorPick UI（常時表示）。カラーフィールドとプレビュー直接スポイトは
            // どちらも sampleColor を決める手段なので 1 行に統合してカードの行数を抑える。
            // 色の 2 行だけラベル幅を詰める。設定列のラベル幅は最長ラベルに合わせて広がるので
            // （英語表示で顕著）、スポイトボタン(96px)と並ぶサンプルカラーの色見本が ~20px まで
            // 潰れていた。色見本に最低 ColorSwatchMinWidth を残し、変更先カラーも同じ幅にして
            // 2 つの色見本の左端を揃える。どちらのラベルも短いので詰めても欠けない。
            const float ColorSwatchMinWidth = 56f;
            const float CardChrome = 16f; // helpBox の余白＋ボタン間隔
            float prevColorRowsLabelWidth = EditorGUIUtility.labelWidth;
            if (_settingsContentWidth > 1f) {
                EditorGUIUtility.labelWidth = Mathf.Min(prevColorRowsLabelWidth, Mathf.Max(95f,
                    _settingsContentWidth - CardChrome
                    - IrocaUiConsts.Layout.EyedropperButtonWidth - ColorSwatchMinWidth));
            }

            EditorGUILayout.BeginHorizontal();
            // MinWidth(0): 見出し行の名前欄と同じ理由（ラベル付きフィールドの最小幅＋スポイト
            // ボタン幅が狭いカラムの内容幅を超える）。カラーフィールド側を縮めて行を収める。
            Color fieldSampleColor = UndoHelper.ColorField(UndoTarget,
                TempContent.Of(Localization.SampleColor, Localization.SampleColorTooltip),
                zone.sampleColor,
                GUILayout.MinWidth(0), GUILayout.ExpandWidth(true));
            // 色が変わったら、サンプル指定済みの印を立て、スポイト位置(欄の色はクリック画素の色ではない)と前の島から
            // 導いた値を外す(規則は Core の ZoneEdits.SetSampleFromField。--script の set も同じ)。
            // UndoHelper.ColorField が代入前に記録済みなので、Undo で色と位置が対で戻る。
            if (ZoneEdits.SetSampleFromField(zone, fieldSampleColor)) {
                Editing.NotifyChanged(EditChange.Content);
            }

            // カラーピッカーを経由せず、プレビュー上のクリックでこのゾーンのサンプルカラーを
            // 実テクスチャ画素から直接取得する（PreviewView 側が実画素を読む）。画素を取れないときだけ押せない。
            {
                bool canSample = CanReadSource(SourceTexture)
                    && zone.mode == SelectionMode.ColorPick;
                bool armed = !string.IsNullOrEmpty(zone.id) && EyedropperZoneId == zone.id;
                using (new EditorGUI.DisabledScope(!canSample)) {
                    if (ArmedToggleButton(armed ? s_eyedropperActiveContent : s_eyedropperIdleContent, armed,
                        GUILayout.Width(FitButtonWidth(IrocaUiConsts.Layout.EyedropperButtonWidth,
                            s_eyedropperIdleContent.text, s_eyedropperActiveContent.text)))) {
                        // トグル：武装↔解除。武装は id で保持し、並べ替え・削除で別ゾーンを指さないようにする
                        // （クリックで一発取得→自動解除）。
                        zone.EnsureId();
                        ArmEyedropper(armed ? null : zone.id);
                        if (!armed) {
                            EnsureClickablePreview();
                            WarmAiForPick();   // 取り直しで自動調整し直すときの待ちを短くする
                        }
                        Repaint();
                    }
                }
            }
            EditorGUILayout.EndHorizontal();

            // 自動調整の直上に置く。ZoneAutoTuner は sampleColor だけでなく targetColor も
            // 入力に取り（両者の明度差から模様保持 valueBlend を決める）、変更先が未決のまま
            // 押すと既定色を前提とした結果になる。「元の色 → 変更先の色 → 自動調整」の順に
            // 並べることで、入力が全てボタンの上・書き換わる項目が全て下に揃う。
            // 変更先を選んだ＝手順案内を「自動調整」へ進める（白を選んだ場合も既定の白と区別する）。
            // UndoHelper.ColorField が代入前に記録済みなので、Undo で色とフラグが対で戻る。
            // 変わったら選んだ印を立てる(規則は Core の ZoneEdits.SetTargetFromField。--script の set も同じ)。
            ZoneEdits.SetTargetFromField(zone, UndoHelper.ColorField(UndoTarget,
                TempContent.Of(Localization.TargetColor, Localization.TargetColorTooltip),
                zone.targetColor));
            EditorGUIUtility.labelWidth = prevColorRowsLabelWidth;
        }

        // スポイト1点から、パーツの濃淡（暗部/中間/明部）を内部で自動サンプリングして
        // 許容範囲などを最適化する。ユーザーが濃淡を手で採り直す必要はない。
        private void DrawZoneAutoTuneButton(ColorZone zone) {
            bool canTune =
                CanReadSource(SourceTexture)
                && zone.mode == SelectionMode.ColorPick
                && zone.HasSampleColor;
            using (new EditorGUI.DisabledScope(!canTune)) {
                if (ButtonKeepingChanged(canTune ? s_autoTuneEnabledContent : s_autoTuneDisabledContent)) {
                    RunAutoTune(zone);
                }
            }
        }

        // 連続領域モード（つながった塊だけに絞る）とシード。既定（自動アンカリング・シードなし）のまま
        // 使う人がほとんどなので、ゾーンカードの常時表示から詳細設定の「選択の範囲」へ移した（2026-10-04）。
        // シードはプレビューの Shift+クリックでも置け、置いた位置はプレビューに目印が出る。
        private void DrawZoneFloodFillParams(ColorZone zone) {
            // 既定は自動アンカリング(シード不要)。確信度の高い芯を含む連結領域だけ残し、
            // 物理的に離れた同色パーツや背景へのにじみを自動除去する。シードは任意の上書き。
            bool prevUseFloodFill = zone.useFloodFill;
            zone.useFloodFill = UndoHelper.Toggle(UndoTarget,
                TempContent.Of(Localization.UseFloodFill, Localization.UseFloodFillTooltip),
                zone.useFloodFill);
            if (zone.useFloodFill != prevUseFloodFill) {
                Editing.NotifyChanged(EditChange.Content);
            }

            if (zone.useFloodFill) {
                using (new EditorGUI.IndentLevelScope()) {
                    string seedLabel = zone.seedUV.x >= 0f
                        ? $"UV ({zone.seedUV.x:F3}, {zone.seedUV.y:F3})"
                        : Localization.FloodFillSeedNotSet;
                    // 値とボタンは 2 行に分ける。1 行（ラベル＋値＋指定＋クリア）だと、設定列の
                    // 下限幅では値に ~30px しか残らず、「自動 (シードなし)」も UV 座標も
                    // 途中で切れて読めなかった。MinWidth(0) は値テキストの実幅を行の最小幅に
                    // しないため（長い UV 文字列で行がカラムより広がり、右端が隠れる）。
                    EditorGUILayout.LabelField(
                        TempContent.Of(Localization.FloodFillSeedPoint, Localization.FloodFillSeedHint),
                        TempContent.Of(seedLabel, Localization.FloodFillSeedHint),
                        GUILayout.MinWidth(0), GUILayout.ExpandWidth(true));

                    // ボタン行は値と同じ列（ラベル幅ぶん右）から始め、どの項目の操作かを揃えて示す。
                    EditorGUILayout.BeginHorizontal();
                    GUILayout.Space(EditorGUIUtility.labelWidth);

                    // シードを「このゾーンに」置くための武装ボタン（スポイトと同じ一発取得）。
                    // Shift+クリック経路は残すが、あちらは対象ゾーンを「マスク編集対象、無ければ
                    // 先頭の該当ゾーン」と暗黙に選ぶため、どのゾーンへ入るかが画面から読めなかった。
                    {
                        bool seedArmed = !string.IsNullOrEmpty(zone.id) && SeedPickZoneId == zone.id;
                        if (ArmedToggleButton(seedArmed ? s_seedPickActiveContent : s_seedPickIdleContent, seedArmed,
                                GUILayout.MinWidth(0))) {
                            zone.EnsureId();
                            ArmSeedPick(seedArmed ? null : zone.id);
                            if (!seedArmed) {
                                EnsureClickablePreview();
                            }
                            Repaint();
                        }
                    }

                    using (new EditorGUI.DisabledScope(!ZoneEdits.HasFloodFillSeed(zone))) {
                        if (GUILayout.Button(
                            TempContent.Of(Localization.FloodFillClear, Localization.FloodFillClearTooltip),
                            GUILayout.MinWidth(0))) {
                            Editing.ClearFloodFillSeed(zone);
                        }
                    }
                    EditorGUILayout.EndHorizontal();
                }
            }

        }

        // 開発者向けの設定（ハイライト白寄せ合成とその自動補正・マッチング距離の重み）を出すか。
        // どれも既定 OFF／内部の距離式そのもので、普段の色替えで触る必要が無いのに詳細設定の項目数を
        // 増やし、どれを触ればよいかを分かりにくくしていたので既定では隠す（2026-10-04）。
        // 切り替えはウィンドウのタブの「⋮」メニュー（AddItemsToMenu）。自動調整はこれらを書き換えないが、
        // プリセットで既定から変わっているゾーンでは効いている値が見えなくならないよう、設定に関係なく出す。
        // 開発用のパフォーマンス表示(Code/Debug の PerfView。配布物には入らない)も、これが ON のときだけ出す。
        private const string ShowDeveloperSettingsPrefKey = IrocaPrefs.ShowDeveloperSettings;
        private static bool? s_showDeveloperSettings;
        internal static bool ShowDeveloperSettings {
            get => s_showDeveloperSettings ??= EditorPrefs.GetBool(ShowDeveloperSettingsPrefKey, false);
            set {
                s_showDeveloperSettings = value;
                EditorPrefs.SetBool(ShowDeveloperSettingsPrefKey, value);
            }
        }

        public void AddItemsToMenu(GenericMenu menu) {
            menu.AddItem(new GUIContent(Localization.OpenIrocaPreferences), false, OpenIrocaPreferences);
            menu.AddItem(new GUIContent(Localization.ShowDeveloperSettings), ShowDeveloperSettings, () => {
                ShowDeveloperSettings = !ShowDeveloperSettings;
                Repaint();
            });
        }

        // 「⋮」メニューから Preferences の「いろか」の頁を開く(PC ごとの設定はそこにある。UpdateNotice)。
        internal static void OpenIrocaPreferences() {
            SettingsService.OpenUserPreferences(UpdateNotice.PreferencesPath);
        }

        private static ColorZone s_zoneDefaults;
        private static ColorZone ZoneDefaults => s_zoneDefaults ??= new ColorZone();

        // 既定から変わっていたので出したゾーン（id）。一度出したらウィンドウを開いている間は出し続ける。
        // 値を既定へ戻した瞬間に項目ごと消えると、ドラッグ中のスライダーが途中で無くなる。
        [System.NonSerialized] private HashSet<string> _devParamsRevealed;

        private bool ShowDevParams(ColorZone zone, string group, bool isDefault) {
            if (ShowDeveloperSettings) {
                return true;
            }
            _devParamsRevealed ??= new HashSet<string>();
            string key = (zone.id ?? "") + "/" + group;
            if (!isDefault) {
                _devParamsRevealed.Add(key);
            }
            return _devParamsRevealed.Contains(key);
        }

        private static bool HighlightWashIsDefault(ColorZone z) =>
            z.applyHighlightWash == ZoneDefaults.applyHighlightWash
            && z.autoHighlightSample == ZoneDefaults.autoHighlightSample;

        private static bool MatchingWeightsAreDefault(ColorZone z) =>
            Mathf.Approximately(z.valueWeight, ZoneDefaults.valueWeight)
            && Mathf.Approximately(z.satDistWeight, ZoneDefaults.satDistWeight)
            && Mathf.Approximately(z.satRampScale, ZoneDefaults.satRampScale);

        /// <summary>
        /// 穴埋めの余白(<see cref="ColorZone.holeFillMargin"/>)が効くか。穴埋めは、縁を混色の割合で塗るゾーン
        /// (境界クリーンアップ ON・エッジぼかし 0・色のあるサンプル。<see cref="PixelProcessor.IsMixtureBandZone"/>)では走らない。
        /// </summary>
        internal static bool HoleFillMarginApplies(ColorZone zone, IrocaSessionState session)
            => session != null
               && ZoneEdits.HoleFillMarginApplies(zone, session.useDecontamination, session.edgeFeather);   // 規則は Core(--script の set も同じ)

        /// <summary>穴埋めの余白のスライダーのツールチップ(効かないときは、その理由)。</summary>
        internal static string HoleFillMarginTooltip(bool applies)
            => applies ? Localization.HoleFillMarginTooltip : Localization.HoleFillMarginMixtureBandTooltip;

        // 「詳細設定」を開いたときに出るパラメータ。
        //
        // 役割ごとに小見出しで束ねる。以前は「彩度制限」「彩度ガード」「シャドウ彩度低下」
        // 「シャドウ巻き込み最低彩度」「自動しきい値(無彩色判定)」が同じ平面に並んでおり、
        // どれも名前に“彩度”が入るのに効く対象が違うため、どれを触るべきか読み取れなかった
        // （2026-09-11 の UX 見直し）。並び順は「どの画素を選ぶか → 明部 → 暗部/無彩色 →
        // 選んだ画素をどう塗るか → 内部の距離重み」で、処理の流れと一致させている。
        private void DrawZoneAdvancedParams(ColorZone zone) {
            // ── 選択の範囲（どの画素を対象にするか） ──
            EditorGUILayout.LabelField(Localization.ZoneGroupSelection, EditorStyles.boldLabel);
            DrawZoneFloodFillParams(zone);
            zone.edgeSoftness = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.EdgeSoftness, Localization.EdgeSoftnessTooltip),
                zone.edgeSoftness, 0f, 1f);
            zone.saturationStrictness = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.SaturationStrictness, Localization.SaturationStrictnessTooltip),
                zone.saturationStrictness, 0f, 1f);
            zone.saturationGuard = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.SaturationGuard, Localization.SaturationGuardTooltip),
                zone.saturationGuard, 0f, 1f);
            // 縁を混色の割合で塗るゾーン(既定の色のあるゾーン)は穴埋めをしないので、余白は効かない(点検 選-4)。
            // 押せなくして、ツールチップで理由を出す。
            bool holeFillApplies = HoleFillMarginApplies(zone, Session);
            using (new EditorGUI.DisabledScope(!holeFillApplies)) {
                zone.holeFillMargin = UndoHelper.Slider(UndoTarget,
                    TempContent.Of(Localization.HoleFillMargin, HoleFillMarginTooltip(holeFillApplies)),
                    zone.holeFillMargin, 0f, 1f);
            }

            // ── ハイライト（光沢・明部の拾い方と塗り方） ──
            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField(Localization.ZoneGroupHighlight, EditorStyles.boldLabel);

            zone.highlightRecovery = UndoHelper.Toggle(UndoTarget,
                TempContent.Of(Localization.HighlightRecovery, Localization.HighlightRecoveryTooltip),
                zone.highlightRecovery);

            // ハイライト帯の拡張は「ハイライト補助」が ON のときのみ有効なので、
            // OFF のときはグレーアウトして関係を明示する。
            using (new EditorGUI.DisabledScope(!zone.highlightRecovery)) {
                EditorGUI.indentLevel++;
                zone.highlightBandExpand = UndoHelper.Toggle(UndoTarget,
                    TempContent.Of(Localization.HighlightBandExpand, Localization.HighlightBandExpandTooltip),
                    zone.highlightBandExpand);
                EditorGUI.indentLevel--;
            }

            // 白寄せ合成とその自動補正は開発者向け（ShowDeveloperSettings 参照）。
            if (ShowDevParams(zone, "wash", HighlightWashIsDefault(zone))) {
                zone.applyHighlightWash = UndoHelper.Toggle(UndoTarget,
                    TempContent.Of(Localization.ApplyHighlightWash, Localization.ApplyHighlightWashTooltip),
                    zone.applyHighlightWash);

                // 俯瞰スポイト補正(wash サンプル自動導出)は「ハイライト白寄せ合成」が ON の
                // ときのみ意味を持つので、OFF のときはグレーアウトして関係を明示する。
                using (new EditorGUI.DisabledScope(!zone.applyHighlightWash)) {
                    EditorGUI.indentLevel++;
                    zone.autoHighlightSample = UndoHelper.Toggle(UndoTarget,
                        TempContent.Of(Localization.AutoHighlightSample, Localization.AutoHighlightSampleTooltip),
                        zone.autoHighlightSample);
                    EditorGUI.indentLevel--;
                }
            }

            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField(Localization.ShadowHighlightSection, EditorStyles.boldLabel);

            zone.shadowDesaturation = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.ShadowDesaturation, Localization.ShadowDesaturationTooltip),
                zone.shadowDesaturation, 0f, 1f);
            zone.shadowForgivenessSatMin = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.ShadowForgivenessSatMin, Localization.ShadowForgivenessSatMinTooltip),
                zone.shadowForgivenessSatMin, 0f, 1f);
            zone.shadowValueFloor = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.ShadowValueFloor, Localization.ShadowValueFloorTooltip),
                zone.shadowValueFloor, 0f, 1f);
            zone.partSatCeiling = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.PartSatCeiling, Localization.PartSatCeilingTooltip),
                zone.partSatCeiling, 0f, 1f);
            zone.partHueBand = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.PartHueBand, Localization.PartHueBandTooltip),
                zone.partHueBand, 0f, 0.5f);
            zone.chromaThreshold = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.ChromaThreshold, Localization.ChromaThresholdTooltip),
                zone.chromaThreshold, 0f, 1f);
            zone.chromaCeiling = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.ChromaCeiling, Localization.ChromaCeilingTooltip),
                zone.chromaCeiling, 0f, 1f);

            // ── 色の写り方（選んだ画素をどう塗るか。選択範囲は変えない） ──
            EditorGUILayout.Space(2);
            EditorGUILayout.LabelField(Localization.ZoneGroupRecolor, EditorStyles.boldLabel);
            zone.autoRecolorAnchor = UndoHelper.Toggle(UndoTarget,
                TempContent.Of(Localization.AutoRecolorAnchor, Localization.AutoRecolorAnchorTooltip),
                zone.autoRecolorAnchor);

            // ── マッチング距離の重み（内部の距離式そのもの。開発者向け、ShowDeveloperSettings 参照） ──
            if (ShowDevParams(zone, "weights", MatchingWeightsAreDefault(zone))) {
                EditorGUILayout.Space(2);
                EditorGUILayout.LabelField(Localization.ZoneGroupMatching, EditorStyles.boldLabel);
                zone.valueWeight = UndoHelper.Slider(UndoTarget,
                    TempContent.Of(Localization.ValueWeight, Localization.ValueWeightTooltip),
                    zone.valueWeight, 0f, 1f);
                zone.satDistWeight = UndoHelper.Slider(UndoTarget,
                    TempContent.Of(Localization.SatDistWeight, Localization.SatDistWeightTooltip),
                    zone.satDistWeight, 0f, 1f);
                zone.satRampScale = UndoHelper.Slider(UndoTarget,
                    TempContent.Of(Localization.SatRampScale, Localization.SatRampScaleTooltip),
                    zone.satRampScale, 0.01f, 0.5f);
            }

            EditorGUILayout.Space(2);
            if (GUILayout.Button(TempContent.Of(Localization.ResetZoneTuning, Localization.ResetZoneTuningTooltip))) {
                Editing.ResetZoneTuning(zone);
            }
        }

        // 判定・描画は非 Layout パスでのみ行う（Layout パスの GetLastRect はダミー値のため）。
        private void HandleZoneReorderDrag(List<Rect> zoneRects) {
            // hotControl 用 ID を毎フレーム無条件に確保して IMGUI の ID 割り当てを安定させる。
            // MouseDown（カード描画中＝この呼び出しより前）は前フレームの値を読むが、ドラッグ中は
            // UI 構造が不変なので同値になる。
            _dragControlId = GUIUtility.GetControlID(FocusType.Passive);

            if (!(_dragZoneIndex >= 0 && _dragZoneIndex < zoneRects.Count && zoneRects.Count > 0)) {
                return;
            }

            var evt = Event.current;
            float my = evt.mousePosition.y;

            // ドラッグ中ゾーンを「掴み位置オフセットぶん」投影した想定矩形。
            // ゾーンは縦長なので、中心同士を比較すると隣の高さの半分も運ぶ必要があり、
            // 「かなり上まで持っていかないと入れ替わらない」状態になる。
            // 代わりに、この投影矩形が隣ゾーンに少しでも重なった瞬間に入れ替える
            // ことで、移動距離をゾーン高さに依存しない最小限にする。
            float projTop = my - _dragGrabOffsetY;
            float projBottom = projTop + zoneRects[_dragZoneIndex].height;
            // 隙間や微小なブレで誤入れ替えしない最小の重なり量(px)。
            float overlapTrigger = EditorGUIUtility.singleLineHeight * 0.6f;

            int slot = _dragZoneIndex;
            for (int k = 0; k < _dragZoneIndex; k++) {
                if (projTop < zoneRects[k].yMax - overlapTrigger) { slot = k; break; }
            }
            if (slot == _dragZoneIndex) {
                for (int k = zoneRects.Count - 1; k > _dragZoneIndex; k--) {
                    if (projBottom > zoneRects[k].yMin + overlapTrigger) { slot = k + 1; break; }
                }
            }
            // remove 後の挿入 index に変換（自分より後ろへ落とすと 1 詰まる）。
            int insertAt = slot > _dragZoneIndex ? slot - 1 : slot;

            if (evt.type == EventType.Repaint) {
                Rect src = zoneRects[_dragZoneIndex];
                Color accent = IrocaColors.ActiveMaskTarget;

                EditorGUI.DrawRect(src, new Color(0f, 0f, 0f, 0.18f));

                float lineY = slot < zoneRects.Count
                    ? zoneRects[slot].yMin
                    : zoneRects[zoneRects.Count - 1].yMax;
                EditorGUI.DrawRect(new Rect(src.xMin, lineY - 1.5f, src.width, 3f), accent);

                float gh = EditorGUIUtility.singleLineHeight + 8f;
                float gy = evt.mousePosition.y - _dragGrabOffsetY;
                Rect ghost = new Rect(src.xMin, gy, src.width, gh);
                Color fill = accent; fill.a = 0.35f;
                EditorGUI.DrawRect(ghost, fill);
                DrawRectOutline(ghost, accent, 1f);

                var dz = zones[_dragZoneIndex];
                Rect swatch = new Rect(ghost.x + 22f, ghost.y + 5f, 14f, gh - 10f);
                Color sw = dz.targetColor; sw.a = 1f;
                EditorGUI.DrawRect(swatch, sw);
                DrawRectOutline(swatch, new Color(0f, 0f, 0f, 0.4f), 1f);
                string gname = string.IsNullOrEmpty(dz.name) ? Localization.UnnamedZone : dz.name;
                GUI.Label(new Rect(swatch.xMax + 6f, ghost.y + 3f, ghost.width - 64f, EditorGUIUtility.singleLineHeight),
                    TempContent.Of("☰  " + gname), EditorStyles.boldLabel);
            } else if (evt.type == EventType.MouseDrag) {
                if (GUIUtility.hotControl == _dragCapturedId) {
                    evt.Use();
                    Repaint();
                }
            } else if (evt.rawType == EventType.MouseUp) {
                // 自分がキャプチャした MouseUp のときだけ確定する（ウィンドウ外リリースでも hotControl
                // 経由で必ずここに届く）。hotControl が自分のものでない MouseUp(ほかの操作がマウスを取った・
                // キャプチャが外れた)では並べ替えずにドラッグだけ終える。残すと、離した後もゴーストが
                // マウスに付いて回る。
                if (GUIUtility.hotControl == _dragCapturedId) {
                    GUIUtility.hotControl = 0;
                    if (insertAt != _dragZoneIndex) {
                        _pendingReorderFrom = _dragZoneIndex;
                        _pendingReorderTo = insertAt;
                    }
                    evt.Use();
                }
                _dragZoneIndex = -1;
                Repaint();
            }
        }

        private static void DrawRectOutline(Rect r, Color color, float thickness) {
            EditorGUI.DrawRect(new Rect(r.xMin, r.yMin, r.width, thickness), color);
            EditorGUI.DrawRect(new Rect(r.xMin, r.yMax - thickness, r.width, thickness), color);
            EditorGUI.DrawRect(new Rect(r.xMin, r.yMin, thickness, r.height), color);
            EditorGUI.DrawRect(new Rect(r.xMax - thickness, r.yMin, thickness, r.height), color);
        }
    }
}
