// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    // ゾーンの列(追加・削除・並べ替え・値の書き込み)の、ウィンドウの側の状態と書き込みの入口。並び順＝優先度。
    //
    // 要素の木はゾーンの欄(ZoneListSection・ZoneCard。UI Toolkit。docs/ui-toolkit-migration.md の段 4)で、ここは状態と、要素の
    // コールバックが呼ぶ入口だけを持つ。入口は UI Toolkit のコールバック(IMGUI の描画の外)から呼ばれるので、Event.current・
    // hotControl・GUILayout に頼らない。どの入口も、文書を書く前に Undo を記録し、編集を知らせ(NotifyChanged)、UI の版を進める
    // (RequestRepaint。殻が欄へ写し直し、プレビューと別ウィンドウが描き直す)。
    public partial class IrocaWindow {
        // ゾーンの欄(殻を組むときに作る。CreateGUI を呼ばないテストでは null)。
        [System.NonSerialized] private ZoneListSection _zoneSection;

        // 「スポイトで変えたい色を選ぶ / 別の色を追加」のクリックで作るゾーン(NewZoneEyedropperId 参照)。
        // プレビューの MouseDown で受け、ゾーンの追加と色の設定をその後で一緒に行う(RequestNewZoneFromSample)。
        private bool _pendingNewZoneFromSample;
        private Color _pendingNewZoneColor;
        private Vector2 _pendingNewZoneUV;

        /// <summary>
        /// 「仕上がりから選ぶ」の色を、直しているゾーンの変更先にする。縮小画はそのゾーンを塗った仕上がりを見せているので、オフのゾーンは
        /// オンにする。取り消し(Undo)は 1 回で両方が戻る。
        /// </summary>
        internal void ChooseCandidate(Color color) {
            int index = CurrentZoneIndex;
            if (index < 0 || index >= zones.Count) {
                return;
            }
            var zone = zones[index];
            int group = Undo.GetCurrentGroup();
            // 先にオンにする(後だと、オフのゾーンの知らせが出る)。
            if (!zone.enabled) {
                WriteZone(zone, z => z.enabled = true);
            }
            SetZoneTargetFromField(zone, color);
            Undo.CollapseUndoOperations(group);
        }

        // 「いま直しているゾーン」= マスクの編集対象(_maskView.activeMaskTarget)。ブラシと、どのゾーンも塗って
        // いない所での右クリックの「ここも塗る / ここは塗らない / この部分だけ塗る」は、ここに当たる(塗られている所の
        // 右クリックは、塗っているゾーンに当たる。PreviewView.ShowPreviewContextMenu)。専用の選択操作は
        // 足さず(手数を増やさない)、最後に触ったゾーン(作った・カードのどこかを押した。スポイトや自動調整も
        // カードのボタンから始まる)へ追従させる。どれかはカードの枠で示す(ゾーンが 2 つ以上のとき。ZoneCard)。
        internal void SetCurrentZoneIndex(int index) {
            if (_maskView == null || index < 0 || index >= zones.Count) {
                return;
            }
            LeaveSoloFor(index);
            if (_maskView.activeMaskTarget == index) {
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
            RequestRepaint();
        }

        /// <summary>
        /// 直すゾーンを <paramref name="index"/> へ移すとき、別のゾーンのソロ表示をやめる(残すと、移った先で何を直しても絵が
        /// 変わらない)。全ゾーン共通(-1)へ移るときと、Undo で直すゾーンが追従するときは、やめない。
        /// </summary>
        internal void LeaveSoloFor(int index) {
            if (string.IsNullOrEmpty(SoloZoneId) || index < 0 || index >= zones.Count || zones[index]?.id == SoloZoneId) {
                return;
            }
            SetSoloZone(null);
        }

        /// <summary>
        /// いま直しているゾーンのカードを、設定列の見える範囲に入れる(ゾーンを足した後に呼ぶ。動かすのは配置が落ち着いてから。
        /// ZoneListSection.ShowCard)。
        /// </summary>
        private void ShowCurrentZoneCard() => _zoneSection?.ShowCard(CurrentZoneIndex);

        /// <summary>いま直しているゾーンの番号(全ゾーン共通・マスクの欄が無いときは -1)。</summary>
        internal int CurrentZoneIndex => _maskView != null ? _maskView.activeMaskTarget : -1;

        /// <summary>
        /// 「スポイトで色を追加」のクリックで、その色のゾーンを作る。クリックはプレビューの入力(IMGUI)の途中なので、作るのはその後の
        /// エディタの更新(EditorApplication.update を 1 回だけ)。本体が裏のタブでも、別ウィンドウのプレビューのクリックで作れる。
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
            if (this == null || !_pendingNewZoneFromSample) {
                return;
            }
            _pendingNewZoneFromSample = false;
            // 設定がオンなら自動調整まで済ませてから足す(IrocaWindow.AutoTune の AddZoneByEyedropper)。
            AddZoneByEyedropper(_pendingNewZoneColor, _pendingNewZoneUV);
        }

        // ───────────── 並べ替え(☰ のドラッグ) ─────────────
        // 掴む・離すの入力は欄(ZoneListSection のマニピュレータ。ポインタを捕捉するのでウィンドウの外で離しても届く)。ここは掴んでいる番号だけを
        // 持つ(Undo・ゾーンの数の変化・欄をたたんだときに、欄の外からやめさせるため)。

        // 保存しない: 掴んだ途中でスクリプトを読み直すと欄(と掴んだ要素)は作り直されるので、掴んだ番号だけ残ると、次に ☰ を
        // 押しても「掴んでいる途中」として始められない(ZoneListSection.BeginDrag)。
        [System.NonSerialized] private int _dragZoneIndex = -1;

        /// <summary>☰ でゾーンを掴んで動かしている途中か。</summary>
        internal bool IsDraggingZone => _dragZoneIndex >= 0;

        /// <summary>掴んでいるゾーンの番号(-1 = 掴んでいない)。</summary>
        internal int DraggingZoneIndex => _dragZoneIndex;

        /// <summary>☰ を押してゾーンを掴む(欄のマニピュレータが呼ぶ。internal はテストも呼ぶため)。</summary>
        internal void BeginZoneDrag(int index) {
            if (index < 0 || index >= zones.Count) {
                return;
            }
            _dragZoneIndex = index;
        }

        /// <summary>
        /// ☰ のドラッグを並べ替えずにやめる。ドラッグの途中でゾーンが減った・Undo で並びが変わった・欄をたたんだときに呼ぶ。
        /// 欄がポインタを捕捉していれば放す(放さないと、ほかの操作がマウスを取れない)。
        /// </summary>
        internal void CancelZoneDrag() {
            if (_dragZoneIndex < 0) {
                return;
            }
            _dragZoneIndex = -1;
            _zoneSection?.CancelDrag();
            RequestRepaint();
        }

        /// <summary>
        /// ☰ を離した。<paramref name="to"/> = 取り除いた後の挿入位置。並び順(優先度)だけを変え、編集中のマスクの宛先(番号で
        /// 指す)を移動に追従させる。並べ替えたら true。
        /// </summary>
        internal bool EndZoneDrag(int to) {
            int from = _dragZoneIndex;
            _dragZoneIndex = -1;
            bool moved = from >= 0 && from != to && Editing.MoveZone(from, to);
            if (moved) {
                _maskView.OnZoneReordered(from, to);
            }
            RequestRepaint();
            return moved;
        }

        // ───────────── 追加・削除 ─────────────

        /// <summary>「+ 空のゾーン」: 空のゾーンを末尾に足し、直す対象にする。</summary>
        internal void AddEmptyZoneFromCard() {
            // テクスチャを選ぶ前にも作れる(作ったゾーンは選んだテクスチャへ持ち越す。WindowUndoTests の
            // ZonesMadeWithoutTexture_AreCarriedToTheTexture)。
            if (IsJobBlockingUI) {
                return;
            }
            // 押した人は新しいゾーンへ移ったので、前のカードの欄(色のウィンドウ・打ちかけの入力)を手放す(畳んだカードを押したときと同じ)。
            // 手放さないと、色のウィンドウが出たまま元のカードが畳まれ、選んだ色が何も知らせずに捨てられうる。打ちかけの値が
            // 入るのは手放したときなので、ゾーンを足す前に呼ぶ。
            ReleaseZoneFields();
            CancelZoneDrag();
            SetCurrentZoneIndex(Editing.AddZone());
            ShowCurrentZoneCard();
            RequestRepaint();
        }

        /// <summary>×: ゾーンとそのマスクを消す(Undo 1 ステップで両方戻る。EditingSession.RemoveZoneAt)。</summary>
        internal void RemoveZoneFromCard(int index) {
            if (IsJobBlockingUI || index < 0 || index >= zones.Count) {
                return;
            }
            CancelZoneDrag();
            var removing = zones[index];
            string removedName = removing == null || string.IsNullOrEmpty(removing.name) ? Localization.UnnamedZone : removing.name;
            // × に確認は出さない(手数を増やさない)代わりに、戻し方を知らせる。
            if (Editing.RemoveZoneAt(index)) {
                _maskView.OnZoneRemoved(index);
                ShowNotification(new GUIContent(string.Format(Localization.NotifyZoneRemovedFormat, removedName)));
            }
            RequestRepaint();
        }

        // ───────────── 値の書き込み(カードの要素のコールバックから) ─────────────

        /// <summary>
        /// ゾーンの値を書く。書く前に文書の Undo を記録し(同じ押下の中の続けた書き込みは 1 手にまとまる)、編集を知らせる。
        /// 有効・スライダー・トグルはここを通す。名前は <see cref="RenameZone"/>、許容範囲は <see cref="SetZoneTolerance"/>、
        /// 色は Set*FromField。
        /// </summary>
        internal void WriteZone(ColorZone zone, System.Action<ColorZone> apply, EditChange kind = EditChange.Content) {
            if (zone == null || IsJobBlockingUI) {
                return;
            }
            Undo.RecordObject(UndoTarget, Localization.UndoEdit);
            apply(zone);
            Editing.NotifyChanged(kind);
            RequestRepaint();
        }

        /// <summary>ゾーンの名前を書く。絵に効かないので、色替えを計算し直さない知らせ方をする。</summary>
        internal void RenameZone(ColorZone zone, string name) => WriteZone(zone, z => z.name = name, EditChange.Label);

        /// <summary>
        /// 許容範囲を手で動かした。自動調整が入れた照合の上限距離を外す(SetToleranceManually)。Undo を記録してから書くので、
        /// 許容範囲と上限は同じ Undo で戻る。
        /// </summary>
        internal void SetZoneTolerance(ColorZone zone, float value) {
            if (zone == null || IsJobBlockingUI || zone.tolerance == value) {
                return;
            }
            Undo.RecordObject(UndoTarget, Localization.UndoEdit);
            zone.SetToleranceManually(value);
            Editing.NotifyChanged(EditChange.Content);
            RequestRepaint();
        }

        /// <summary>
        /// サンプルカラーの欄で色を選んだ。サンプル指定済みのフラグを立て、スポイト位置(欄の色はクリック画素の色ではない)と前の島から
        /// 導いた値を外す(規則は Core の ZoneEdits.SetSampleFromField。--script の set も同じ)。記録が先なので、Undo で色と位置が対で戻る。
        /// </summary>
        internal void SetZoneSampleFromField(ColorZone zone, Color color) {
            if (zone == null || IsJobBlockingUI) {
                return;
            }
            Undo.RecordObject(UndoTarget, Localization.UndoEdit);
            if (ZoneEdits.SetSampleFromField(zone, color)) {
                Editing.NotifyChanged(EditChange.Content);
            }
            RequestRepaint();
        }

        /// <summary>
        /// 変更先カラーの欄で色を選んだ。選んだフラグを立てる(規則は Core の ZoneEdits.SetTargetFromField。--script の set も同じ)。
        /// 変更先を選んだ＝手順の案内を「自動調整」へ進める(白を選んだ場合も既定の白と区別する)。
        /// </summary>
        internal void SetZoneTargetFromField(ColorZone zone, Color color) {
            if (zone == null || IsJobBlockingUI) {
                return;
            }
            Undo.RecordObject(UndoTarget, Localization.UndoEdit);
            if (ZoneEdits.SetTargetFromField(zone, color)) {
                Editing.NotifyChanged(EditChange.Content);
                if (!zone.enabled) {
                    NotifyDisabledZoneEdited();
                }
            }
            RequestRepaint();
        }

        // オフのゾーンの色を最後に変えた時刻と、続けて変えているとみなす間隔。
        [System.NonSerialized] private double _disabledZoneEditedAt = double.NegativeInfinity;
        private const double DisabledZoneNoteGapSeconds = 5.0;

        // オフのゾーンの色を変えた: 見た目が変わらない理由を知らせる。色のウィンドウでドラッグしている間は 1 回だけ(出し直し続けると、
        // 画像の真ん中が知らせで隠れたままになる)。
        private void NotifyDisabledZoneEdited() {
            double now = EditorApplication.timeSinceStartup;
            bool goingOn = now - _disabledZoneEditedAt < DisabledZoneNoteGapSeconds;
            _disabledZoneEditedAt = now;
            if (!goingOn) {
                ShowNotification(new GUIContent(Localization.NotifyZoneDisabledHint));
            }
        }

        // ───────────── 使用中の欄(畳むカードの切り替え) ─────────────

        /// <summary>
        /// このウィンドウのゾーンの欄が使用中か: マウスのボタンを押している途中(スライダーのつまみを掴んでいるなど。<see cref="PointerHeld"/>)、
        /// このウィンドウの色の欄から開いた色のウィンドウが出ている、カードの本文の入力欄に打っている途中。
        /// 使用中にその欄のカードを畳むと、欄が押せなくなって、選んでいる色・打ちかけの値が何も知らせずに捨てられる(色の欄は中身が IMGUI で、
        /// 色のウィンドウは選んだ色をこのウィンドウの表示枠へ送り、押せない欄は受け取らない。2026-12-10 に Lite で確かめた)。掴んでいるつまみは
        /// 見えなくなる(0.4.0 は hotControl で押している途中を数えていた。UI Toolkit のつまみは hotControl を立てないので、
        /// 移した後は数えていなかった。2026-12-11)。使用中は畳む/開くを替えない(ZoneListSection.ZoneToExpand)。離したら、殻の
        /// 見回りが描き直しを頼み、欄の写し直しで替わる。
        /// </summary>
        internal bool ZoneFieldsInUse() {
            if (PointerHeld) {
                return true;
            }
            if (_zoneSection != null && _zoneSection.BodyTextFocused()) {
                return true;
            }
            foreach (var w in Resources.FindObjectsOfTypeAll<EditorWindow>()) {
                if (w.GetType().Name == ColorPickerTypeName && ColorPickerMayBelongTo(w, this)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// カードの入力欄のフォーカスと、このウィンドウの色の欄から開いた色のウィンドウを手放す。畳んだカードを押して開くカードを替えるとき
        /// (押した人は次へ移った。手放さないと、使用中として切り替えを待ち、押したカードが開かない)に呼ぶ。畳んだカードの欄は
        /// 押せないので、手放す色のウィンドウは押したカードのものではない。
        /// </summary>
        internal void ReleaseZoneFields() {
            _zoneSection?.BlurBodyText();
            // 色のウィンドウ(Unity の ColorPicker)はエディタ全体で 1 つ。このウィンドウの色の欄から開いたものだけを閉じる(マテリアルの
            // インスペクタやほかのツールから開いた色のウィンドウは閉じない)。
            foreach (var w in Resources.FindObjectsOfTypeAll<EditorWindow>()) {
                if (w.GetType().Name == ColorPickerTypeName && ColorPickerMayBelongTo(w, this)) {
                    w.Close();
                }
            }
        }

        private const string ColorPickerTypeName = "ColorPicker";

        // 色のウィンドウは、選んだ色を送る先を覚えている。2022.3 の色の欄(中身が IMGUI)はウィンドウの表示枠(GUIView)へ、6000.0 の色の欄は
        // 欄のコールバック(持ち主は欄)へ送る。持ち主を知る公開の API は無いので、非公開のフィールドを読む(名前は
        // 2022.3・6000.0 で同じ。docs/unity-version-migration.md の「公開されていない API」)。
        private const System.Reflection.BindingFlags PrivateInstance =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        private static readonly System.Reflection.FieldInfo s_windowView = typeof(EditorWindow).GetField("m_Parent", PrivateInstance);
        private static System.Type s_pickerType;
        private static System.Reflection.FieldInfo s_pickerView;
        private static System.Reflection.FieldInfo s_pickerCallback;

        /// <summary>
        /// 色のウィンドウ <paramref name="picker"/> が、<paramref name="window"/> の色の欄から開いたものでありうるか。
        /// 確かめられないとき(将来の Unity で中身が変わった)は true(使用中として扱い、手放すときは閉じる)。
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
                    s_pickerCallback = type.GetField("m_ColorChangedCallback", PrivateInstance);
                }
                if (s_pickerView == null || s_windowView == null || s_pickerCallback == null) {
                    return true;
                }
                // 送り先が UI Toolkit の欄なら、欄がこのウィンドウにあるか。
                if (s_pickerCallback.GetValue(picker) is System.Delegate callback
                    && callback.Target is UnityEngine.UIElements.VisualElement field) {
                    return field.panel != null && field.panel == window.rootVisualElement?.panel;
                }
                return SameView(s_pickerView.GetValue(picker), s_windowView.GetValue(window));
            } catch (System.Exception) {
                return true;
            }
        }

        // 表示枠が同じか。どちらかが無い(ウィンドウが表示されていない・
        // 色のウィンドウがどこにも結び付いていない)なら、このウィンドウのものではない。
        internal static bool SameView(object pickerView, object windowView)
            => pickerView != null && windowView != null && ReferenceEquals(pickerView, windowView);

        /// <summary>ゾーンの「詳細設定」を開閉する(表示だけ。保存する内容を変えないので、編集を知らせない)。</summary>
        internal void SetZoneDetailFoldout(ColorZone zone, bool open) {
            if (zone == null || zone.detailFoldout == open) {
                return;
            }
            zone.detailFoldout = open;
            RequestRepaint();
        }

        // ───────────── 武装・表示(編集ではない) ─────────────

        /// <summary>
        /// 「スポイトで変えたい色を選ぶ / 別の色を追加」。押すと武装、もう一度押すと解除。色を足す入口は「スポイトで色を選ぶ →
        /// プレビューをクリック」に一本化してある(NewZoneEyedropperId 参照)。
        /// </summary>
        internal void ToggleNewZoneEyedropper() {
            bool armed = EyedropperZoneId == NewZoneEyedropperId;
            ArmEyedropper(armed ? null : NewZoneEyedropperId);
            if (!armed) {
                EnsureClickablePreview();
                WarmAiForPick();   // クリックの後の自動調整の待ちを短くする
            }
            RequestRepaint();
        }

        /// <summary>
        /// カードの「スポイト」。プレビュー上のクリックでこのゾーンのサンプルカラーを実テクスチャ画素から直接取得する(PreviewView 側が
        /// 実画素を読む。クリックで一発取得→自動解除)。武装は id で持ち、並べ替え・削除で別ゾーンを指さないようにする。
        /// </summary>
        internal void ToggleZoneEyedropper(ColorZone zone) {
            if (zone == null) {
                return;
            }
            zone.EnsureId();
            bool armed = EyedropperZoneId == zone.id;
            ArmEyedropper(armed ? null : zone.id);
            if (!armed) {
                EnsureClickablePreview();
                WarmAiForPick();   // 取り直しで自動調整し直すときの待ちを短くする
            }
            RequestRepaint();
        }

        /// <summary>シードを「このゾーンに」置く武装(スポイトと同じ一発取得)。</summary>
        internal void ToggleZoneSeedPick(ColorZone zone) {
            if (zone == null) {
                return;
            }
            zone.EnsureId();
            bool armed = SeedPickZoneId == zone.id;
            ArmSeedPick(armed ? null : zone.id);
            if (!armed) {
                EnsureClickablePreview();
            }
            RequestRepaint();
        }

        /// <summary>
        /// ソロ表示: このゾーンだけでプレビューを作り直す。表示専用で、保存内容には影響しない(Undo にも載せない＝編集ではない)。
        /// </summary>
        internal void ToggleZoneSolo(ColorZone zone) {
            if (zone == null) {
                return;
            }
            zone.EnsureId();
            SetSoloZone(SoloZoneId == zone.id ? null : zone.id);
            RequestRepaint();
        }

        /// <summary>カードのボタンから自動調整を始める。</summary>
        internal void RunAutoTuneFromCard(ColorZone zone) {
            if (zone == null || IsJobBlockingUI) {
                return;
            }
            RunAutoTune(zone);
            RequestRepaint();
        }

        /// <summary>シードを消す(シードを置いていないときの範囲に戻る)。</summary>
        internal void ClearZoneSeedFromCard(ColorZone zone) {
            if (zone == null || IsJobBlockingUI) {
                return;
            }
            Editing.ClearFloodFillSeed(zone);
            RequestRepaint();
        }

        /// <summary>詳細の調整値を既定へ戻す。</summary>
        internal void ResetZoneTuningFromCard(ColorZone zone) {
            if (zone == null || IsJobBlockingUI) {
                return;
            }
            Editing.ResetZoneTuning(zone);
            RequestRepaint();
        }

        /// <summary>カードの色を足す入口・スポイトが使えるか(画素を読めるテクスチャを開いている)。</summary>
        internal bool CanSampleSource => CanReadSource(SourceTexture);

        /// <summary>有効なゾーンが 1 つ以上あるか(無ければ「スポイトで変えたい色を選ぶ」を大きく出して開始点にする)。</summary>
        internal bool AnyZoneEnabled => HasEnabledZone;

        // ───────────── 開発者向けの項目 ─────────────

        // 開発者向けの設定（ハイライト白寄せ合成とその自動補正・マッチング距離の重み）を出すか。
        // どれも既定 OFF／内部の距離式そのもので、普段の色替えで触る必要が無いのに詳細設定の項目数を
        // 増やし、どれを触ればよいかを分かりにくくしていたので既定では隠す（2026-10-04）。
        // 切り替えはウィンドウのタブの「⋮」メニュー（AddItemsToMenu）。自動調整はこれらを書き換えないが、
        // プリセットで既定から変わっているゾーンでは使われている値が見えなくならないよう、設定に関係なく出す。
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
                RequestRepaint();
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

        /// <summary>開発者向けの項目の組(<paramref name="group"/>)をこのゾーンのカードに出すか。</summary>
        internal bool ShowDevParams(ColorZone zone, string group, bool isDefault) {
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

        internal static bool HighlightWashIsDefault(ColorZone z) =>
            z.applyHighlightWash == ZoneDefaults.applyHighlightWash
            && z.autoHighlightSample == ZoneDefaults.autoHighlightSample;

        internal static bool MatchingWeightsAreDefault(ColorZone z) =>
            Mathf.Approximately(z.valueWeight, ZoneDefaults.valueWeight)
            && Mathf.Approximately(z.satDistWeight, ZoneDefaults.satDistWeight)
            && Mathf.Approximately(z.satRampScale, ZoneDefaults.satRampScale);

        /// <summary>
        /// 穴埋めの余白(<see cref="ColorZone.holeFillMargin"/>)が使われるか。穴埋めは、縁を混色の割合で塗るゾーン
        /// (境界クリーンアップ ON・エッジぼかし 0・色のあるサンプル。<see cref="PixelProcessor.IsMixtureBandZone"/>)では走らない。
        /// </summary>
        internal static bool HoleFillMarginApplies(ColorZone zone, IrocaSessionState session)
            => session != null
               && ZoneEdits.HoleFillMarginApplies(zone, session.useDecontamination, session.edgeFeather);   // 規則は Core(--script の set も同じ)

        /// <summary>穴埋めの余白のスライダーのツールチップ(使われないときは、その理由)。</summary>
        internal static string HoleFillMarginTooltip(bool applies)
            => applies ? Localization.HoleFillMarginTooltip : Localization.HoleFillMarginMixtureBandTooltip;
    }
}
