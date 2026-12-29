// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 縮小の画素ごとの、元の解像度の地図の領域番号・種類(1 画素ずつ抜いた写し。<see cref="PointSampleIndex"/>)。原本と寸法だけで決まるので、
        /// 全部のゾーン・コマで使い回せる。元の解像度の地図(<see cref="MaterialScene"/>)が持ち、地図と一緒に手放す。
        /// </summary>
        internal sealed class SampledRegions {
            private readonly int _w, _h;
            private readonly NativeBuffer _buffer;          // 領域番号(int)・種類(byte)の順。どちらも縮小の画素数ぶん

            internal SampledRegions(RegionMap regions, int fullW, int fullH, int w, int h) {
                _w = w;
                _h = h;
                _buffer = new NativeBuffer((long)w * h * (sizeof(int) + sizeof(byte)), NativeUsage.Selection);
                float scale = fullW >= fullH ? (float)(w / (float)fullW) : (float)(h / (float)fullH);
                int* labels = Labels, srcLabels = regions.Labels;
                byte* mix = Mix, srcMix = regions.Mix;
                RowLoop.For(0, h, CoreParallelism.Options(), y => {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        int s = PointSampleIndex(x, y, fullW, fullH, scale);
                        labels[rowOff + x] = srcLabels[s];
                        mix[rowOff + x] = srcMix[s];
                    }
                });
            }

            internal bool IsOf(int w, int h) => _w == w && _h == h;

            internal int* Labels => (int*)_buffer.Ptr;
            internal byte* Mix => (byte*)((int*)_buffer.Ptr + (long)_w * _h);
            internal long Bytes => _buffer.Bytes;

            internal SampledRegions AddRef() {
                _buffer.AddRef();
                return this;
            }
            internal void Release() => _buffer.Release();
        }
    }
}
