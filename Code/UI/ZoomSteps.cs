// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// プレビューのズームの刻みと、スクロールした量から倍率を決める規則。Unity に依らない(scripts/unit-run でテストする)。
    ///
    /// 倍率はスクロールした量に比例して動かす。マウスの 1 目盛り(量 3)は必ず動き、タッチパッドの細かい量では少しずつ動く。
    /// 以前は「量が 4 たまるごとに、きりのよい倍率へ 1 段」で、マウスは何も起きない目盛りがあり、タッチパッドは止まっては飛んだ。
    /// 速さ(同じ量で進む段の数)はそのときの値のまま。タッチパッドのピンチだけは、指の動きに見合う速さにする(<see cref="Pinch"/>。
    /// 見分けるのは <see cref="ZoomGesture"/>)。
    /// </summary>
    internal static class ZoomSteps {
        // きりのよい倍率。25%〜12800%(全体表示が小さい狭いウィンドウでは、同じ表示倍率に届くのにズームの数字が大きくなる)。
        private static readonly float[] Stops = {
            0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f, 5f, 6f,
            8f, 10f, 12f, 16f, 20f, 24f, 32f, 40f, 48f, 64f, 80f, 96f, 128f
        };

        // 隣り合うきりのよい倍率の間を、いくつに分けるか。
        private const int StepsPerStop = 8;
        // きりのよい倍率 1 つ分を進むスクロールの量。大きいほど感度が下がる。マウスの 1 目盛りは量 3(0.75 段)。
        private const float ScrollPerStop = 4f;
        private const float ScrollPerStep = ScrollPerStop / StepsPerStop;
        private const float Epsilon = 1e-4f;

        private static readonly float[] Steps = BuildSteps();
        // 100%(全体表示)の刻みの番号。
        private static readonly int FitIndex = Array.IndexOf(Steps, 1f);

        /// <summary>倍率の上限(画像の大きさで決まる上限は、呼び出し側が別に渡す)。</summary>
        internal static float Max => Steps[Steps.Length - 1];

        private static float[] BuildSteps() {
            var steps = new float[(Stops.Length - 1) * StepsPerStop + 1];
            for (int i = 0; i < steps.Length - 1; i++) {
                float from = Stops[i / StepsPerStop], to = Stops[i / StepsPerStop + 1];
                steps[i] = from + (to - from) * (i % StepsPerStop) / StepsPerStop;
            }
            steps[steps.Length - 1] = Stops[Stops.Length - 1];
            return steps;
        }

        /// <summary>いちばん近い刻みの倍率(上限を超えない)。保存されていた半端な値や、上限が下がった後の値を整える。</summary>
        internal static float Snap(float zoom, float maxZoom) => Steps[IndexOf(zoom, maxZoom)];

        /// <summary>
        /// スクロールした後の倍率。<paramref name="deltaY"/> は上向き(拡大)が負。刻みに満たない量は
        /// <paramref name="pending"/> に残し、次のスクロールへ持ち越す(向きが変わったら捨てる。一瞬反対へ動かないように)。
        /// </summary>
        internal static float Scroll(float zoom, float deltaY, float maxZoom, ref float pending) {
            if (pending != 0f && Math.Sign(deltaY) != Math.Sign(pending)) {
                pending = 0f;
            }
            pending += deltaY;
            int moved = (int)(pending / ScrollPerStep);
            if (moved == 0) {
                return zoom;
            }
            pending -= moved * ScrollPerStep;

            int from = IndexOf(zoom, maxZoom);
            int to = Math.Min(LastIndex(maxZoom), Math.Max(0, from - moved));
            // 100% を通り過ぎるときは、いちど 100% で止める。刻みが細かいと、スクロールで全体表示へ戻したいときに行き過ぎる。
            if ((from < FitIndex && to > FitIndex) || (from > FitIndex && to < FitIndex)) {
                to = FitIndex;
                pending = 0f;
            }
            return Steps[to];
        }

        // ピンチの量 3(マウスの 1 目盛り分。指をタッチパッドの幅の 5 分の 1 ほど動かした分)で拡大する倍率。ユーザーが実機で触って選んだ。
        private const double PinchPerNotch = 2.2;
        private static readonly double PinchRate = Math.Log(PinchPerNotch) / 3.0;

        /// <summary>
        /// ピンチした後の倍率。量に対して同じ割合で拡大・縮小する(刻みの段の数ではなく倍率に比例するので、どの倍率でも指の動きと合う)。
        /// 刻みに満たない量は <paramref name="pending"/> に残す。縮めて 100% に着いたら、<paramref name="heldAtFit"/> を立てて、続く縮小を
        /// 受けない(全体表示へ戻したいときに、勢いで通り過ぎない)。
        /// </summary>
        internal static float Pinch(float zoom, float deltaY, float maxZoom, ref float pending, ref bool heldAtFit) {
            if (pending != 0f && Math.Sign(deltaY) != Math.Sign(pending)) {
                pending = 0f;
            }
            if (deltaY < 0f) {
                heldAtFit = false;
            } else if (heldAtFit) {
                return zoom;
            }
            pending += deltaY;
            int from = IndexOf(zoom, maxZoom), to = from, last = LastIndex(maxZoom);
            double target = Steps[from] * Math.Exp(-pending * PinchRate);
            while (pending < 0f && to < last && Steps[to + 1] <= target * (1.0 + Epsilon)) {
                to++;
            }
            while (pending > 0f && to > 0 && Steps[to - 1] >= target * (1.0 - Epsilon)) {
                to--;
            }
            if (from > FitIndex && to <= FitIndex) {
                to = FitIndex;
                pending = 0f;
                heldAtFit = true;
            } else if ((from < FitIndex && to > FitIndex) || (pending < 0f ? to == last : to == 0)) {
                // 拡大で 100% を通るときは、いちど止まるだけ。上限・下限では、行き止まりの量をためない。
                to = from < FitIndex && to > FitIndex ? FitIndex : to;
                pending = 0f;
            } else {
                pending += (float)(Math.Log(Steps[to] / Steps[from]) / PinchRate);
            }
            return to == from ? zoom : Steps[to];
        }

        // 上限を超えない最後の刻みの番号(100% より下にはしない。全体表示にはいつも届かせる)。
        private static int LastIndex(float maxZoom) {
            int last = Steps.Length - 1;
            while (last > FitIndex && Steps[last] > maxZoom + Epsilon) {
                last--;
            }
            return last;
        }

        private static int IndexOf(float zoom, float maxZoom) {
            int best = 0;
            for (int i = 1, last = LastIndex(maxZoom); i <= last; i++) {
                if (Math.Abs(zoom - Steps[i]) < Math.Abs(zoom - Steps[best])) {
                    best = i;
                }
            }
            return best;
        }
    }
}
