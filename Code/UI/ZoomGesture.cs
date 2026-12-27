// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// Ctrl キーを押している時間。エディタ全体のキー入力(IrocaWindow.OnGlobalEvent)から受ける。Unity に依らない(scripts/unit-run でテストする)。
    /// </summary>
    internal struct CtrlKeyTime {
        // 押し続けている間に届く繰り返しの間隔の上限(Windows の最初の繰り返しは、設定でいちばん長くて約 1 秒後)。これより長く届かなければ、
        // 離したことが届かなかった(押したまま別のアプリへ移った)とみなす。
        private const double RepeatLimit = 1.2;

        private bool _held;
        private double _seen;

        /// <summary>いまの押し始めの時刻(秒)。押していなければ意味を持たない。</summary>
        internal double Down { get; private set; }

        internal void Note(bool down, double now) {
            if (down && (!_held || now - _seen > RepeatLimit)) {
                Down = now;
            }
            _held = down;
            _seen = now;
        }

        internal bool HeldFor(double seconds, double now) => _held && now - _seen <= RepeatLimit && now - Down >= seconds;
    }

    /// <summary>
    /// Ctrl+スクロールとして届いた入力が、タッチパッドのピンチかどうかの見分け。Unity に依らない(scripts/unit-run でテストする)。
    ///
    /// Windows はピンチを、Ctrl を押したことにした細かいスクロールとして届ける。同じ量でも指の動きは、Ctrl を押しながらの 2 本指の
    /// スクロールよりずっと大きいので、倍率の効きを分ける(ZoomSteps.Pinch)。人が Ctrl を押したときは、スクロールより先に押している。
    /// ピンチの Ctrl は、始まりのスクロールとほぼ同時に届く。始まりで決めて、続いている間は変えない。
    /// </summary>
    internal struct ZoomGesture {
        // これより長く途切れたら、次の入力は別の操作。
        private const double Gap = 0.3;
        // 人が Ctrl を押してからスクロールを始めるまでの、いちばん短い時間の見込み。
        private const double CtrlLead = 0.1;
        // マウスのホイールの 1 目盛りの量。
        private const float MouseNotch = 3f;

        private bool _any, _pinch, _pinchSeen;
        private double _last, _pinchCtrlDown;

        /// <summary>このピンチで縮めて 100% に着いたか(続けて縮めても 100% のままにする)。</summary>
        internal bool HeldAtFit;

        /// <param name="canTell">見分けられる環境か(Windows で、Ctrl を押したことを受けられている)。違えばピンチとみなさない。</param>
        internal bool Next(double now, float deltaY, bool canTell, in CtrlKeyTime ctrl) {
            if (!_any || now - _last > Gap) {
                // 指を置いたまま止めてから続けたときは、Ctrl が押しっぱなしに見える。前のピンチと同じ Ctrl なら、ピンチの続き。
                bool samePress = _pinchSeen && ctrl.Down == _pinchCtrlDown;
                _pinch = canTell && !IsMouseWheel(deltaY) && (samePress || !ctrl.HeldFor(CtrlLead, now));
                if (_pinch) {
                    _pinchSeen = true;
                    _pinchCtrlDown = ctrl.Down;
                }
                HeldAtFit = false;
            }
            _any = true;
            _last = now;
            return _pinch && !IsMouseWheel(deltaY);
        }

        // マウスのホイールは、目盛りの量のちょうど整数倍で届く。
        private static bool IsMouseWheel(float deltaY) {
            float notches = Math.Abs(deltaY) / MouseNotch;
            return notches > 0.99f && Math.Abs(notches - (float)Math.Round(notches)) < 0.001f;
        }
    }
}
