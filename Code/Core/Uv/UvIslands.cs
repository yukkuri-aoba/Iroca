// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// メッシュの UV の島の中を、1 画素 1 ビットのマスクにする(布の場所。<see cref="ClothArea"/>)。画素は行 0 = 画像の下端。
    /// 三角形が少しでも掛かる画素を立てる。島の番号は要らないので、<see cref="UvChartMap"/> は使わない。
    /// </summary>
    internal static unsafe class UvIslands {
        // 1 つの三角形が 0..1 のマスをこれより多く覆うなら描かない(壊れた UV や、何百回もくり返して貼る面)。
        private const int MaxTiles = 64;
        // これ以下の面積(画素²の 2 倍)の三角形はつぶれているとみなす。
        private const double MinDoubleArea = 1e-6;
        private const int CancelCheckInterval = 1024;

        /// <summary>
        /// sources の三角形を w×h のテクスチャへ描く(参照 1)。0..1 の外の三角形は、整数の分だけずらして中へ折り返す。
        /// 何も描けなければ null。
        /// </summary>
        public static NativeBitMask Cover(int w, int h, IReadOnlyList<UvChartSource> sources, CancellationToken ct) {
            if (w <= 0 || h <= 0 || sources == null) {
                return null;
            }
            var mask = NativeBitMask.Allocate(w, h);
            bool done = false;
            try {
                int drawn = 0;
                foreach (var src in sources) {
                    if (src?.uv == null || src.triangles == null) {
                        continue;
                    }
                    var uv = src.uv;
                    var triangles = src.triangles;
                    for (int t = 0; t + 2 < triangles.Length; t += 3) {
                        if (++drawn % CancelCheckInterval == 0) {
                            ct.ThrowIfCancellationRequested();
                        }
                        int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                        if ((uint)a >= (uint)uv.Length || (uint)b >= (uint)uv.Length || (uint)c >= (uint)uv.Length) {
                            continue;
                        }
                        Draw(mask, src.Tile(uv[a]), src.Tile(uv[b]), src.Tile(uv[c]));
                    }
                }
                done = mask.Any();
                return done ? mask : null;
            } finally {
                if (!done) {
                    mask.Release();
                }
            }
        }

        // Tiling / Offset を掛けた UV の三角形 1 つを、掛かるマスの全部に描く。
        private static void Draw(NativeBitMask mask, Vector2 a, Vector2 b, Vector2 c) {
            double minU = Math.Min(a.x, Math.Min(b.x, c.x)), maxU = Math.Max(a.x, Math.Max(b.x, c.x));
            double minV = Math.Min(a.y, Math.Min(b.y, c.y)), maxV = Math.Max(a.y, Math.Max(b.y, c.y));
            // NaN(Math.Min・Max が伝える)と無限大も、この比較で外れる。
            if (!(maxU - minU <= MaxTiles && maxV - minV <= MaxTiles && Math.Abs(minU) < int.MaxValue / 2
                  && Math.Abs(minV) < int.MaxValue / 2)) {
                return;
            }
            int tileX0 = (int)Math.Floor(minU), tileX1 = Math.Max(tileX0, (int)Math.Ceiling(maxU) - 1);
            int tileY0 = (int)Math.Floor(minV), tileY1 = Math.Max(tileY0, (int)Math.Ceiling(maxV) - 1);
            if ((long)(tileX1 - tileX0 + 1) * (tileY1 - tileY0 + 1) > MaxTiles) {
                return;
            }
            int w = mask.Width, h = mask.Height;
            double* xs = stackalloc double[3];
            double* ys = stackalloc double[3];
            for (int ty = tileY0; ty <= tileY1; ty++) {
                for (int tx = tileX0; tx <= tileX1; tx++) {
                    xs[0] = ((double)a.x - tx) * w;
                    xs[1] = ((double)b.x - tx) * w;
                    xs[2] = ((double)c.x - tx) * w;
                    ys[0] = ((double)a.y - ty) * h;
                    ys[1] = ((double)b.y - ty) * h;
                    ys[2] = ((double)c.y - ty) * h;
                    Fill(mask, xs, ys);
                }
            }
        }

        // 画素の座標の三角形を、行の帯 [y, y + 1] ごとに切り、切った形の x の範囲に掛かる画素を立てる。
        private static void Fill(NativeBitMask mask, double* xs, double* ys) {
            double doubleArea = (xs[1] - xs[0]) * (ys[2] - ys[0]) - (xs[2] - xs[0]) * (ys[1] - ys[0]);
            if (!(Math.Abs(doubleArea) > MinDoubleArea)) {
                return;
            }
            int w = mask.Width, h = mask.Height;
            double minY = Math.Min(ys[0], Math.Min(ys[1], ys[2])), maxY = Math.Max(ys[0], Math.Max(ys[1], ys[2]));
            int row0 = (int)Math.Max(0d, Math.Floor(minY)), row1 = (int)Math.Min(h - 1d, Math.Ceiling(maxY) - 1d);
            for (int y = row0; y <= row1; y++) {
                double low = y, high = y + 1d;
                double min = double.MaxValue, max = double.MinValue;
                for (int i = 0; i < 3; i++) {
                    int j = i == 2 ? 0 : i + 1;
                    double x0 = xs[i], y0 = ys[i], x1 = xs[j], y1 = ys[j];
                    if (y0 >= low && y0 <= high) {
                        min = Math.Min(min, x0);
                        max = Math.Max(max, x0);
                    }
                    Cross(low, x0, y0, x1, y1, ref min, ref max);
                    Cross(high, x0, y0, x1, y1, ref min, ref max);
                }
                if (min > max) {
                    continue;
                }
                double first = Math.Max(0d, Math.Floor(min)), last = Math.Min(w - 1d, Math.Max(Math.Floor(min), Math.Ceiling(max) - 1d));
                if (first > last) {
                    continue;
                }
                long row = (long)y * w;
                Bits.SetRange(mask.Bits, row + (long)first, row + (long)last + 1);
            }
        }

        // 辺が高さ line をまたぐなら、交わる x を範囲へ足す。
        private static void Cross(double line, double x0, double y0, double x1, double y1, ref double min, ref double max) {
            if ((y0 < line && y1 > line) || (y0 > line && y1 < line)) {
                double x = x0 + (x1 - x0) * ((line - y0) / (y1 - y0));
                min = Math.Min(min, x);
                max = Math.Max(max, x);
            }
        }
    }
}
