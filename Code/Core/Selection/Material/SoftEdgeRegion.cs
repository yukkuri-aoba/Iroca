// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Runtime.InteropServices;

namespace Iroca {
    /// <summary>境の帯の「近くの領域」1 つの値(<see cref="MaterialMap.SoftEdge.Table"/>)。32 バイトで、強さの和のループが 1 つずつ引く。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SoftEdgeRegion {
        /// <summary>重み(領域の面積)。</summary>
        public double Weight;
        /// <summary>選んだ領域なら重み、選んでいなければ 0。和を条件分岐なしで分けるため(0 を足しても和は変わらない)。</summary>
        public double SelectedWeight;
        /// <summary>代表色(0〜255)。</summary>
        public float R, G, B;
        /// <summary>この領域の画素の強さを決めるときの、核の幅 σ の 1 / (2σ²)(<see cref="MaterialMap.BandWidthOfSide"/>)。</summary>
        public float InvWidth;

        public SoftEdgeRegion(int area, float r, float g, float b, bool selected, double width) {
            Weight = area;
            SelectedWeight = selected ? area : 0.0;
            R = r;
            G = g;
            B = b;
            InvWidth = (float)(1.0 / (2.0 * width * width));
        }
    }
}
