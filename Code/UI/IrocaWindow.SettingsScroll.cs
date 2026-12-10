// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // 設定列のスクロールの位置を、スクリプトの再読み込み(ドメインの読み直し)をまたいで戻す。
    //
    // 窓の殻(IrocaWindow.Shell)の設定列は UI Toolkit の ScrollView で、要素の木は再読み込みのたびに CreateGUI で作り直される
    // ので、位置は木でなく窓のフィールドに持つ(docs/ui-toolkit-migration.md の 3.3。viewDataKey は使わない)。IMGUI の窓だった頃は
    // スクロールの位置(Vector2)を窓のフィールドに持ち、再読み込みでも Unity が残していたので、殻に移した後も同じにそろえる。
    //
    // 戻すのは、中身が測られて戻す位置までスクロールできる高さになってから(作り直した直後は中身が短く、当てても 0 に切られる)。
    // 戻すまでの間に届く位置の変化(作り直しで 0 になるなど)は覚えない。利用者がホイールかスクロールバーを触ったら、そちらを
    // 優先して戻すのをやめる。中身が伸びないまま(窓を高くした・ゾーンを消した)待ち続けないよう、待つのは少しの間だけ。
    public partial class IrocaWindow {
        // 設定列の縦のスクロールの位置(殻の ScrollView の scrollOffset.y)。
        [SerializeField] private float _settingsScrollY;
        // 位置を見張っている ScrollView(CreateGUI で作り直されたら付け直す)と、戻すのを待っているか・待ち始めた時刻。
        [System.NonSerialized] private ScrollView _settingsScrollTracked;
        [System.NonSerialized] private bool _settingsScrollRestoring;
        [System.NonSerialized] private double _settingsScrollRestoreSince;

        // 戻すのを待つ長さ(秒)。作り直しの後、欄の中身が測られるまでのエディタの更新数回で足りる。
        private const double SettingsScrollRestoreWait = 2.0;

        /// <summary>エディタの更新ごとに呼ぶ(TickRepaintWatch)。殻が作り直されたら見張りを付け直し、待っている位置を戻す。</summary>
        private void TrackSettingsScroll() {
            var sv = _settingsScroll;
            if (sv == null) {
                return;
            }
            if (!ReferenceEquals(sv, _settingsScrollTracked)) {
                _settingsScrollTracked = sv;
                _settingsScrollRestoring = _settingsScrollY > 0.5f;
                _settingsScrollRestoreSince = EditorApplication.timeSinceStartup;
                sv.verticalScroller.valueChanged += OnSettingsScrolled;
                sv.RegisterCallback<WheelEvent>(_ => _settingsScrollRestoring = false, TrickleDown.TrickleDown);
                sv.verticalScroller.RegisterCallback<PointerDownEvent>(_ => _settingsScrollRestoring = false,
                    TrickleDown.TrickleDown);
            }
            if (!_settingsScrollRestoring) {
                return;
            }
            if (EditorApplication.timeSinceStartup - _settingsScrollRestoreSince > SettingsScrollRestoreWait) {
                _settingsScrollRestoring = false;
                return;
            }
            float content = sv.contentContainer.layout.height;
            float viewport = sv.contentViewport.layout.height;
            if (float.IsNaN(content) || float.IsNaN(viewport) || content - viewport < _settingsScrollY - 0.5f) {
                return;
            }
            sv.scrollOffset = new Vector2(sv.scrollOffset.x, _settingsScrollY);
            _settingsScrollRestoring = false;
        }

        /// <summary>設定列のスクロールの見えている高さ(殻を組む前・測る前は 0)。</summary>
        internal float SettingsVisibleHeight {
            get {
                float h = _settingsScroll != null ? _settingsScroll.contentViewport.layout.height : 0f;
                return float.IsNaN(h) ? 0f : h;
            }
        }

        // 設定列の IMGUI の欄(加工設定から下)の中身の下端(欄の中の座標。前の Repaint のもの。まだなら 0)。
        [System.NonSerialized] private float _settingsGuiContentEnd;

        /// <summary>
        /// 設定列の中身の下端(スクロールの中の座標。まだ測っていなければ 0)。見えている高さと比べて、欄を開いても収まるかを見る
        /// (PresetsView)。IMGUI の欄の上にはゾーンの列(UI Toolkit)が並ぶので、IMGUI の欄の位置を足す。
        /// </summary>
        internal float SettingsContentEnd {
            get {
                if (_settingsGuiContentEnd <= 0f || _settingsGui == null) {
                    return 0f;
                }
                float top = _settingsGui.layout.y;
                return float.IsNaN(top) ? 0f : top + _settingsGuiContentEnd;
            }
        }

        // 設定列の IMGUI の欄を描き終えたところで呼ぶ(どのイベントでも呼んで、レイアウトの要素の数をそろえる)。
        private void RecordSettingsContentEnd() {
            float y = GUILayoutUtility.GetRect(0f, 0f).y;
            if (Event.current.type == EventType.Repaint) {
                _settingsGuiContentEnd = y;
            }
        }

        private void OnSettingsScrolled(float value) {
            if (_settingsScrollRestoring) {
                return;
            }
            _settingsScrollY = value;
        }
    }
}
