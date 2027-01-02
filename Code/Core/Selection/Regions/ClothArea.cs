// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;

namespace Iroca {
    /// <summary>
    /// 布の場所(<c>MaskSnapshot.clothArea</c>)を、選択の段へ渡す形。布の場所 = テクスチャを貼るメッシュの UV の島の中。
    /// 島の中は布、島の外の、背景と同じ色の平らな所は背景、と決めるのに使う(島の中の模様や、ほかの色の部品は、色と形で決める)。
    /// メッシュが分からない画像では <see cref="IsKnown"/> が偽で、絵に描いてある境だけで背景を見分ける。
    /// </summary>
    internal readonly unsafe struct ClothArea {
        private readonly ulong* _bits;
        private readonly int _width, _height;
        /// <summary>中身の見分け(同じなら中身も同じとみなす)。分からないときは 0。</summary>
        public readonly ulong Key;

        private ClothArea(ulong* bits, int width, int height, ulong key) {
            _bits = bits;
            _width = width;
            _height = height;
            Key = key;
        }

        public bool IsKnown => _bits != null;

        /// <summary>布の場所の層 layer(<c>MaskSnapshot.clothArea</c>。null 可)を読む形。中身の参照は持たないので、層を持っている間だけ使う。</summary>
        public static ClothArea Of(NativeBitMask layer) {
            return layer == null ? default : new ClothArea(layer.Bits, layer.Width, layer.Height, KeyOf(layer));
        }

        /// <summary>幅 w の画像の列 → マスクの列(<see cref="Has"/> に渡す)。画像とマスクの寸法は違ってよい(ほかのマスクと同じ対応)。</summary>
        public int[] ColumnsOf(int w) {
            var columns = new int[w];
            for (int x = 0; x < w; x++) {
                columns[x] = (int)((long)x * _width / w);
            }
            return columns;
        }

        /// <summary>高さ h の画像の行 y の、マスクの行の先頭(<see cref="Has"/> に渡す)。</summary>
        public long RowOf(int y, int h) => (long)y * _height / h * _width;

        /// <summary>画素が布の場所に入るか(row = <see cref="RowOf"/>、column = <see cref="ColumnsOf"/> の値)。</summary>
        public bool Has(long row, int column) => ((_bits[(row + column) >> 6] >> (int)((row + column) & 63)) & 1) != 0;

        // 寸法と中身の全部から作る 64 ビットの値(0 にはしない)。
        private static ulong KeyOf(NativeBitMask layer) {
            ulong key = 14695981039346656037UL;
            void Mix(ulong value) => key = (key ^ value) * 1099511628211UL ^ (key >> 29);
            Mix((ulong)layer.Width);
            Mix((ulong)layer.Height);
            long words = ((long)layer.Width * layer.Height + 63) >> 6;
            for (long i = 0; i < words; i++) {
                Mix(layer.Bits[i]);
            }
            return Math.Max(1UL, key);
        }
    }
}
