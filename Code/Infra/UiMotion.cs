// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using UnityEditor;

namespace Iroca {
    /// <summary>
    /// ウィンドウの動きと反応を、重い仕事に邪魔させないための目印。メインスレッドだけで使う。
    /// <list type="bullet">
    /// <item><b>部品が動いている途中</b>(開く・畳む・広げるなどの 0.2 秒ほど。<see cref="Running"/>)は、メインスレッドの重い仕事(AI の準備・
    ///   計算結果の受け取り・自動保存)を後へ回す。割り込むとコマが抜けて、動きが引っかかって見える。</item>
    /// <item><b>動いている途中と、編集した直後</b>(<see cref="KeepResponsive"/>)は、裏の計算が使うスレッドの数をコアの半分に抑える。既定
    ///   (コアの数 − 2)で走ると、速いコアとメモリの帯域をふさぎ、メインスレッドの描き直しが 10 ミリ秒から 55 ミリ秒に延びていた
    ///   (16 論理コア・4096² の色替え。2026-12-28)。半分にすると延びず、色替えの確定は 85 → 97 ミリ秒、ドラッグに追従する概要は
    ///   変わらない。長い計算(最初の選択など)は、目印が切れた後のループから元の数に戻る。結果は数に依らない。</item>
    /// </list>
    /// どちらも、始まりに言った長さで必ず切れる(終わりの知らせが来なくても、抑えたままにならない。隠れたタブでは部品の時計が進まない)。
    /// </summary>
    internal static class UiMotion {
        // コアが少ない PC では抑えない(空けてあるのが 1 本だけで、減らすと計算が何割も遅くなる)。
        private const int MinProcessorsToLimit = 8;

        private static double s_movingUntil, s_limitUntil;
        // いま抑えているスレッドの数(0 = 抑えていない)。
        private static int s_limit;

        /// <summary>部品が動いている途中か。</summary>
        internal static bool Running => s_movingUntil > 0 && EditorApplication.timeSinceStartup < s_movingUntil;

        /// <summary>動きが始まった。<paramref name="seconds"/> は長くてもこの長さで終わる目安。</summary>
        internal static void Started(double seconds) {
            s_movingUntil = Math.Max(s_movingUntil, EditorApplication.timeSinceStartup + seconds);
            KeepResponsive(seconds);
        }

        /// <summary>動いている部品が無くなった。</summary>
        internal static void Ended() => s_movingUntil = 0;

        /// <summary>これから <paramref name="seconds"/> 秒の間に始まる計算のループは、スレッドの数を抑える。</summary>
        internal static void KeepResponsive(double seconds) {
            s_limitUntil = Math.Max(s_limitUntil, EditorApplication.timeSinceStartup + seconds);
            // もう抑えてある・デバッグの画面で数を決めてあるときは触らない。
            if (CoreParallelism.Override != 0 || Environment.ProcessorCount < MinProcessorsToLimit) {
                return;
            }
            s_limit = Environment.ProcessorCount / 2;
            CoreParallelism.Override = s_limit;
            EditorApplication.update -= ReleaseWhenOver;
            EditorApplication.update += ReleaseWhenOver;
        }

        /// <summary>計算のスレッドの数を抑えているか(テスト用)。</summary>
        internal static bool Limiting => s_limit != 0;

        // internal はテストが呼ぶため(EditMode の同期のテストでは EditorApplication.update が回らない)。
        internal static void ReleaseWhenOver() {
            if (EditorApplication.timeSinceStartup < s_limitUntil) {
                return;
            }
            EditorApplication.update -= ReleaseWhenOver;
            // 途中でデバッグの画面が数を決めたなら、そちらを残す。
            if (CoreParallelism.Override == s_limit) {
                CoreParallelism.Override = 0;
            }
            s_limit = 0;
        }
    }
}
