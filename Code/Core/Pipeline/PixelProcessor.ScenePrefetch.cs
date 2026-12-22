// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
namespace Iroca
{
    internal static unsafe partial class PixelProcessor
    {
        /// <summary>
        /// 新しい選択(<see cref="DebugCaptureHooks.UseMaterialSelection"/>)の領域と素材の地図を、背景のスレッドで先に作り始める
        /// (スポイトを構えた時点。最初のクリックで 4K 1.4〜3.0 秒かかる構築を待たせない)。出来た地図は <paramref name="cache"/>
        /// (塗る側の選択キャッシュ)が持ち、プレビュー・自動調整(<see cref="SelectionCache.ShareSceneFrom"/>)が使い回す。
        /// 作っている間の要求は、作りかけを待って使う(重複して作らない。<see cref="SelectionCache.AcquireScene{T}"/>)。
        /// 旧い選択(切り替えオフ)・画素なし・既に持つか作っている途中なら何もしない(false)。出力は変えない
        /// (地図は元の画素だけで決まり、後から塗る側が作るものと同じ)。
        /// 元の画素は作り終えるまで参照を足して持つ(持ち主が先に手放しても読み続けられる)。作った地図が要らなくなっていても
        /// (原本が替わった・窓を閉じた)作る処理は取り消せないので、出来た後でキャッシュが手放す。
        /// </summary>
        internal static bool PrefetchMaterialScene(SelectionCache cache, NativePixels pixels, int w, int h)
        {
            if (!DebugCaptureHooks.UseMaterialSelection || cache == null || pixels == null || w <= 0 || h <= 0
                || pixels.Width != w || pixels.Height != h) {
                return false;
            }
            var held = pixels.AddRef();
            bool started = false;
            try {
                started = cache.BeginSceneBuild(w, h, () => {
                    try {
                        return new MaterialScene(held.Ptr, w, h);
                    } finally {
                        held.Release();
                    }
                });
            } finally {
                if (!started) {
                    held.Release();
                }
            }
            return started;
        }
    }
}
