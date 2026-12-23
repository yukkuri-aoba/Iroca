// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// ウィンドウの上部の閉じられるお知らせを 1 行にまとめるかの判断(<see cref="ShouldCollapse"/>)。お知らせの帯そのものは UI Toolkit の
    /// <see cref="NoticeView"/>(IMGUI で描いていた頃の帯はここにあった。AI の準備の帯が段 5b で UI Toolkit に移り、使う所が無くなった)。
    /// </summary>
    internal static class NoticeBox {
        /// <summary>
        /// 閉じられるお知らせを 1 行にまとめるか。お知らせが 2 つ以上あり、全部出すとプレビューの枠がお知らせ無しのときより
        /// 小さくなるときだけまとめる(縦に余裕があれば全部出す。ゾーンのカードを畳むのと同じ考え)。
        /// 枠は正方形の画像を全体表示したときの辺で比べる。辺は、カラムの高さで決まる辺と幅で決まる辺の小さい方。
        /// <paramref name="sideByHeight"/> はお知らせを 1 つも出さないときの高さで決まる辺、<paramref name="noticesHeight"/> は
        /// お知らせを全部出したときに上部が増える高さ。どちらも今まとめているかに依らない値を渡す(まとめる → 収まる → 開く →
        /// 収まらない、の行き来を起こさない)。
        /// </summary>
        public static bool ShouldCollapse(int closableCount, float noticesHeight, float sideByHeight, float sideByWidth) {
            if (closableCount < 2) {
                return false;
            }
            float without = Mathf.Min(sideByHeight, sideByWidth);
            float with = Mathf.Min(sideByHeight - noticesHeight, sideByWidth);
            return with < without - 0.5f;
        }
    }
}
