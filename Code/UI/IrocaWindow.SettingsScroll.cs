// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // 設定列のスクロールの位置を、スクリプトの再読み込み(ドメインの読み直し)をまたいで戻す。
    //
    // ウィンドウの殻(IrocaWindow.Shell)の設定列は UI Toolkit の ScrollView で、要素の木は再読み込みのたびに CreateGUI で作り直される
    // ので、位置は木でなくウィンドウのフィールドに持つ(docs/ui-toolkit-migration.md の 3.3。viewDataKey は使わない)。IMGUI のウィンドウだった頃は
    // スクロールの位置(Vector2)をウィンドウのフィールドに持ち、再読み込みでも Unity が残していたので、殻に移した後も同じにそろえる。
    //
    // 戻すのは、中身が測られて戻す位置までスクロールできる高さになってから(作り直した直後は中身が短く、当てても 0 に切られる)。
    // 戻すまでの間に届く位置の変化(作り直しで 0 になるなど)は覚えない。利用者がホイールかスクロールバーを触ったら、そちらを
    // 優先して戻すのをやめる。中身が伸びないまま(ウィンドウを高くした・ゾーンを消した)待ち続けないよう、待つのは少しの間だけ。
    //
    // もう 1 つ、ゾーンの列が、開くカードを替えたときにカードを画面の同じ位置に留める・足したゾーンのカードを見せるために位置を動かす
    // 入口もここに置く(MoveSettingsScroll ほか。いつ動かすかは ZoneListSection が決める)。
    public partial class IrocaWindow {
        // 設定列の縦のスクロールの位置(殻の ScrollView の scrollOffset.y)。
        [SerializeField] private float _settingsScrollY;
        // 位置を監視している ScrollView(CreateGUI で作り直されたら付け直す)と、戻すのを待っているか・待ち始めた時刻。
        [System.NonSerialized] private ScrollView _settingsScrollTracked;
        [System.NonSerialized] private bool _settingsScrollRestoring;
        [System.NonSerialized] private double _settingsScrollRestoreSince;

        // 戻すのを待つ長さ(秒)。作り直しの後、欄の中身が測られるまでのエディタの更新数回で足りる。
        private const double SettingsScrollRestoreWait = 2.0;

        /// <summary>エディタの更新ごとに呼ぶ(TickRepaintWatch)。殻が作り直されたら監視を付け直し、待っている位置を戻す。</summary>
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
                sv.RegisterCallback<WheelEvent>(_ => OnSettingsScrollTouched(), TrickleDown.TrickleDown);
                sv.verticalScroller.RegisterCallback<PointerDownEvent>(_ => OnSettingsScrollTouched(), TrickleDown.TrickleDown);
                // 中身の高さが変わったら、ゾーンのカードを留める処理をもう一度合わせる。ScrollView 自身が同じ知らせで動ける範囲を直した後に
                // 呼ばれる(範囲が古いうちは、当てた位置が前の範囲に切られる)。位置を動かしても配置の計算は走らないので、繰り返さない。
                sv.contentContainer.RegisterCallback<GeometryChangedEvent>(_ => _zoneSection?.KeepCardInPlace());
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

        // 利用者がホイールかスクロールバーを触った。待っている位置(再読み込みの後・並びを替えた後)より、そちらを優先する。
        private void OnSettingsScrollTouched() {
            _settingsScrollRestoring = false;
            _settingsScrollShiftUntil = 0;
            _zoneSection?.StopMoving();
        }

        // ───────────── 縦並びと横並びが替わったとき ─────────────
        // 縦並びでは上部(テクスチャ欄と案内)が設定列の先頭に入る。その高さの分だけ中身がずれるので、位置を足し引きして、
        // 見ていた欄を同じ所に保つ。当てるのは、出し入れした後の中身が測られてから(配置の回の中で済むので、ずれた絵は出ない)。

        // 当てる位置と、待つのをやめる時刻(0 = 待っていない)。配置は何回かに分けて決まるので、少しの間は当て直す。
        [System.NonSerialized] private float _settingsScrollShiftTo;
        [System.NonSerialized] private double _settingsScrollShiftUntil;
        private const double SettingsScrollShiftWait = 0.5;

        // 上部を設定列へ入れる(entering)・外す前に呼び、当てる位置を決める。
        private void ShiftSettingsScrollForTopSection(bool entering) {
            // 再読み込みの後の位置を待っている間は、そちらに任せる。
            if (_settingsScroll == null || _settingsScrollRestoring) {
                return;
            }
            double now = EditorApplication.timeSinceStartup;
            // 前の足し引きがまだ当たっていなければ(境の近くを続けて行き来した)、当てるはずだった位置から数える。
            float from = now < _settingsScrollShiftUntil ? _settingsScrollShiftTo : _settingsScroll.scrollOffset.y;
            _settingsScrollShiftUntil = 0;
            _settingsScrollShiftTo = ShiftedSettingsScroll(from, _topSection.layout.height, entering);
            if (Mathf.Abs(_settingsScrollShiftTo - from) > 0.5f) {
                _settingsScrollShiftUntil = now + SettingsScrollShiftWait;
            }
        }

        /// <summary>
        /// 上部(高さ <paramref name="topHeight"/>)が設定列の先頭に入る・出るときの、スクロールの位置。先頭まで戻してあるときは動かさない
        /// (入った上部がそのまま見える)。internal はテストが見るため。
        /// </summary>
        internal static float ShiftedSettingsScroll(float offset, float topHeight, bool entering) {
            if (offset <= 0.5f || float.IsNaN(topHeight)) {
                return offset;
            }
            return entering ? offset + topHeight : Mathf.Max(0f, offset - topHeight);
        }

        // 設定列の中身が測られたときに呼ぶ(スクロールできる範囲は ScrollView が先に直している)。
        private void ApplySettingsScrollShift() {
            if (_settingsScrollShiftUntil <= 0) {
                return;
            }
            if (EditorApplication.timeSinceStartup >= _settingsScrollShiftUntil) {
                _settingsScrollShiftUntil = 0;
                return;
            }
            var offset = _settingsScroll.scrollOffset;
            if (Mathf.Abs(offset.y - _settingsScrollShiftTo) > 0.5f) {
                _settingsScroll.scrollOffset = new Vector2(offset.x, _settingsScrollShiftTo);
            }
        }

        // ───────────── ゾーンのカードを留める・見せる ─────────────

        /// <summary>
        /// 設定列のスクロールを、こちらから動かしてよいか。再読み込みの後の位置を戻し終えるまでは動かさない(戻す処理が後から上書きする)。
        /// </summary>
        internal bool CanMoveSettingsScroll => _settingsScroll != null && _settingsScroll.panel != null
            && ReferenceEquals(_settingsScroll, _settingsScrollTracked) && !_settingsScrollRestoring;

        /// <summary>設定列の縦のスクロールの位置(殻を組む前は 0)。</summary>
        internal float SettingsScrollY => _settingsScroll != null ? _settingsScroll.scrollOffset.y : 0f;

        /// <summary>設定列の中の要素の上端と下端(スクロールの中の座標＝位置を動かしても変わらない)。まだ配置されていなければ false。</summary>
        internal bool TryGetSettingsSpan(VisualElement e, out float top, out float bottom) {
            top = bottom = 0f;
            if (_settingsScroll == null || e?.panel == null || float.IsNaN(e.layout.height) || e.layout.height <= 1f) {
                return false;
            }
            var r = e.ChangeCoordinatesTo(_settingsScroll.contentContainer, new Rect(0f, 0f, e.layout.width, e.layout.height));
            if (float.IsNaN(r.yMin) || float.IsNaN(r.yMax)) {
                return false;
            }
            top = r.yMin;
            bottom = r.yMax;
            return true;
        }

        /// <summary>
        /// 設定列を <paramref name="y"/> へ動かす(動ける範囲に切る。前と同じなら触らない)。<paramref name="top"/>〜
        /// <paramref name="bottom"/> が見える範囲から出るなら、入るところまで寄せる(<see cref="ScrollYToShow"/>)。
        /// </summary>
        internal void MoveSettingsScroll(float y, float top, float bottom) {
            float content = _settingsScroll != null ? _settingsScroll.contentContainer.layout.height : float.NaN;
            float visible = SettingsVisibleHeight;
            if (!CanMoveSettingsScroll || float.IsNaN(content) || visible <= 0f) {
                return;
            }
            y = ScrollYToShow(y, top, bottom, visible, content);
            if (Mathf.Abs(y - SettingsScrollY) > 0.5f) {
                _settingsScroll.scrollOffset = new Vector2(_settingsScroll.scrollOffset.x, y);
            }
        }

        /// <summary>
        /// <paramref name="top"/>〜<paramref name="bottom"/> が見える、<paramref name="y"/> にいちばん近い位置。もう全部見えていれば
        /// <paramref name="y"/> のまま。見える高さに入りきらないときは上端を合わせる(カードなら見出しと変更先の色が上にある)。
        /// </summary>
        internal static float ScrollYToShow(float y, float top, float bottom, float visible, float content) {
            y = Mathf.Min(Mathf.Max(y, bottom - visible), top);
            return Mathf.Clamp(y, 0f, Mathf.Max(0f, content - visible));
        }

        /// <summary>設定列のスクロールの見えている高さ(殻を組む前・測る前は 0)。</summary>
        internal float SettingsVisibleHeight {
            get {
                float h = _settingsScroll != null ? _settingsScroll.contentViewport.layout.height : 0f;
                return float.IsNaN(h) ? 0f : h;
            }
        }

        /// <summary>
        /// 設定列の中身の下端(スクロールの中の座標。まだ測っていなければ 0)。見えている高さと比べて、欄を開いても収まるかを見る
        /// (PresetsView)。出している欄のうち、いちばん下の欄の下端。
        /// </summary>
        internal float SettingsContentEnd {
            get {
                if (_settingsScroll == null) {
                    return 0f;
                }
                float end = 0f;
                foreach (var child in _settingsScroll.contentContainer.Children()) {
                    if (child.resolvedStyle.display == DisplayStyle.None) {
                        continue;
                    }
                    float bottom = child.layout.yMax;
                    if (!float.IsNaN(bottom)) {
                        end = Mathf.Max(end, bottom);
                    }
                }
                return end;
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
