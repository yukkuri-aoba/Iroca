// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// 並列ループのスレッドごとの小さな作業配列(集計のビン・直近の鍵など、長くても数千個)。型ごとに 1 スレッドが 1 本を持って使い回す。
    /// ループのたびに作ると、操作中のコマごとに Mono のヒープへ積もり、GC でコマが止まるのを早める。画素数・領域数の大きさの配列は
    /// <see cref="WorkScratch"/> か <see cref="NativeBuffer"/> で持つ(スレッドに残り続けるため)。
    /// </summary>
    internal static class ThreadArray<T> {
        [ThreadStatic] private static T[] t_free;

        /// <summary>先頭の count 個が既定値(0)の配列(長さは count 以上)。使い終わったら同じスレッドで <see cref="Return"/>。返し忘れても GC が片付ける。</summary>
        internal static T[] Rent(int count) {
            T[] a = t_free;
            if (a == null || a.Length < count) {
                return new T[count];
            }
            t_free = null;
            Array.Clear(a, 0, count);
            return a;
        }

        internal static void Return(T[] a) => t_free = a;
    }
}
