// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 編集の合図(<see cref="EditingSession.Changed"/>)を受ける所: プレビューの作り直し・マスクの重ね表示・
    /// 自動保存(<see cref="AutosaveSchedule"/>)。
    /// </summary>
    public partial class IrocaWindow {
        [System.NonSerialized] private AutosaveSchedule _autosave;

        private AutosaveSchedule Autosave => _autosave ??= new AutosaveSchedule(
            // 書き出し・手動の自動調整の最中や、マスクを塗っている途中は待つ(終わってから 1 回保存する)。
            () => IsJobBlockingUI || (_maskView != null && _maskView.isPainting),
            SaveSessionInBackground,
            // 登録済みなら、レシピ(Unity のアセット)への保存がメインスレッドを 0.1 秒近く止める。手が止まるのを待つ。
            () => UiMotion.Running || PointerHeld
                || (BoundRecipe != null && EditorApplication.timeSinceStartup - _lastInputAt < InputRestSeconds));

        // このウィンドウで最後にマウスかキーを使った時刻(EditorApplication.timeSinceStartup)と、手が止まったとみなす長さ。
        [System.NonSerialized] private double _lastInputAt;
        private const double InputRestSeconds = 0.6;
        private const double EditResponseSeconds = 0.3;
        // 押した後、色や印の移り変わり(USS の transition。長くて 0.18 秒)が終わるまでの長さ。
        private const double PressMotionSeconds = 0.25;

        // 殻を組むときに呼ぶ(CreateGUI)。
        private void WatchInput(VisualElement root) {
            void Seen(EventBase _) => _lastInputAt = EditorApplication.timeSinceStartup;
            void Pressed(EventBase e) {
                Seen(e);
                UiAwake.Keep(root, PressMotionSeconds);
            }
            root.RegisterCallback<PointerMoveEvent>(Seen, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerDownEvent>(Pressed, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerUpEvent>(Pressed, TrickleDown.TrickleDown);
            root.RegisterCallback<WheelEvent>(Seen, TrickleDown.TrickleDown);
            // キーで切り替えたスイッチのつまみも、マウスで押したときと同じ長さだけ起こしておく。
            root.RegisterCallback<KeyDownEvent>(Pressed, TrickleDown.TrickleDown);
        }

        // OnEnable の初めで呼ぶ(有効化の途中の読み込みも編集として受ける。前の作りでは、開いた直後の読み込みも
        // 自動保存の予定を立てていた)。二重に購読しないよう、一度外してから付ける。
        private void SubscribeEditChanges() {
            Editing.Changed -= OnEditChanged;
            Editing.Changed += OnEditChanged;
            Autosave.Start(Editing);
        }

        // OnDisable で呼ぶ(この後で保存するので、自動保存の予定は消す)。
        private void UnsubscribeEditChanges() {
            if (_editing != null) {
                _editing.Changed -= OnEditChanged;
            }
            _autosave?.Stop();
        }

        private void OnEditChanged(EditChange kind) {
            // 名前だけの変更では、色替えを計算し直さない(1 文字打つたびに最初から走っていた)。表示だけを写し直す。
            if (kind == EditChange.Label) {
                BumpUiState();
                return;
            }
            // マスクが変わった・まるごと差し替わったなら、重ね表示も作り直す。
            if (kind != EditChange.Content && _maskView != null) {
                _maskView.maskDirty = true;
            }
            // この編集の計算が、直後の動きと描き直しを引っかからせないようにする(ふつうの色替えはこの長さで済む)。
            UiMotion.KeepResponsive(EditResponseSeconds);
            // 眠ると、次の操作と結果に気づくのが最大 0.1 秒遅れる(ドラッグ中に眠ると、画面の替わる回数が半分になる)。描き直しは頼まず、更新だけを
            // 来させる。描き直し続けるより軽い(確定まで 90 → 69 ミリ秒、つまみを離した後の確定 111 → 61 ミリ秒。2026-12-29)。起こせない版の Unity では描き直し続ける。
            if (EditorWake.Supported) {
                EditorWake.KeepTicking(EditResponseSeconds);
            } else {
                UiAwake.Keep(rootVisualElement, EditResponseSeconds);
            }
            MarkPreviewDirty();
            // 編集(自動化・Undo の書き戻しを含む)も UI の版を進める(殻と別ウィンドウが描き直す)。
            BumpUiState();
        }
    }
}
