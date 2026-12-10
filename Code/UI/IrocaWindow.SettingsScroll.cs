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

        private void OnSettingsScrolled(float value) {
            if (_settingsScrollRestoring) {
                return;
            }
            _settingsScrollY = value;
        }
    }
}
