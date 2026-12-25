// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 操作中の、1 つのゾーンの縮小後の強さの控え。許容範囲を動かす手の多くは、選ぶ領域が変わらず「スポイト色から離れてよい階調」
        /// (<see cref="MaterialMap.NarrowLimit"/>)だけが変わる。階調しだいで強さが変わるのは、前といまの階調の間だけ離れた画素だけなので、縮小先の画素ごとに、
        /// 含まれる元の画素が離れている階調の段の印(<see cref="Levels"/>)を持ち、印が掛かる縮小先の画素だけを求め直す
        /// (<see cref="MaterialStrengthRows.ShrinkChanged"/>。求め直した値は、全部を求めたときと同じ)。選ぶ領域が変わった手も、変わった領域の周りだけを
        /// 求め直す(<see cref="MaterialStrengthRows.ShrinkMoved"/>)。
        /// 持ち主は元の解像度の地図(<see cref="MaterialScene"/>)。使う間は一覧から外して 1 つの処理だけが書く(<see cref="MaterialScene.TakeShrunk"/>)。
        /// </summary>
        internal sealed class ShrunkStrength {
            // 階調 0〜255 を 4 つずつ 64 段に分ける(印を 1 つの ulong に収める)。
            private const int LevelShift = 2;
            /// <summary>どの階調でも強さが 0 の画素の段。</summary>
            internal const byte NoLevel = 255;

            internal readonly string ZoneId;
            internal readonly int W, H;
            private readonly NativeBuffer _buffer;      // 段の印(ulong)・強さ(float)の順。どちらも W × H
            private MaterialDecisionNote _note;
            private NativeBitMask _common, _zone;       // この控えを作った除外マスク(参照を足して持つ)

            /// <summary>つながらない半透明を外すための境(null = 選んだ半透明が無い)。決めた材料(階調を除く)と除外マスクが同じ間は使える。</summary>
            internal TranslucentReach Reach;

            internal ShrunkStrength(string zoneId, int w, int h) {
                ZoneId = zoneId;
                W = w;
                H = h;
                _buffer = new NativeBuffer((long)w * h * (sizeof(ulong) + sizeof(float)), NativeUsage.Selection);
            }

            internal ulong* Levels => (ulong*)_buffer.Ptr;
            internal float* Strength => (float*)(Levels + (long)W * H);
            /// <summary>この控えの強さの、スポイト色から離れてよい階調・選んだ領域・境の帯。</summary>
            internal int Narrow => _note.Narrow;
            internal bool[] Selected => _note.Selected;
            internal MaterialMap.SoftEdge Edge => _note.Edge;

            /// <summary>どの画素も強さ 0 の控えにする。</summary>
            internal void Clear() {
                long pixels = (long)W * H;
                new Span<ulong>(Levels, checked((int)pixels)).Clear();
                new Span<float>(Strength, checked((int)pixels)).Clear();
            }

            /// <summary>同じ大きさの控え from の強さと段の印を写す。</summary>
            internal void CopyFrom(ShrunkStrength from) {
                long bytes = (long)W * H * (sizeof(ulong) + sizeof(float));
                Buffer.MemoryCopy(from.Levels, Levels, bytes, bytes);
            }

            /// <summary>階調 distance(0〜255)の段。</summary>
            internal static byte LevelOf(int distance) => (byte)(distance >> LevelShift);

            /// <summary>階調 lo〜hi(両端を含む。lo ≤ hi ≤ 255)に掛かる段の印。</summary>
            internal static ulong LevelsBetween(int lo, int hi) {
                return (ulong.MaxValue << LevelOf(lo)) & (ulong.MaxValue >> (63 - LevelOf(hi)));
            }

            /// <summary>選択を決めた材料が、離れてよい階調のほかは note と同じで、除外マスクも変わっていないか。</summary>
            internal bool SameButNarrow(SelectionCache.DecisionNote note, SelectionCache.MaskReuseCheck exclusionUnchanged) {
                return _note != null && _note.SameButNarrow(note) && exclusionUnchanged(NativeBitMask.BitsOf(_common), NativeBitMask.BitsOf(_zone));
            }

            /// <summary>選択を決めた材料が、離れてよい階調・選んだ領域・境の帯のほかは note と同じで、除外マスクも変わっていないか。</summary>
            internal bool SameButRegions(SelectionCache.DecisionNote note, SelectionCache.MaskReuseCheck exclusionUnchanged) {
                return _note != null && _note.SameButRegions(note) && exclusionUnchanged(NativeBitMask.BitsOf(_common), NativeBitMask.BitsOf(_zone));
            }

            /// <summary>いまの強さを決めた材料と除外マスクを覚える。</summary>
            internal void Remember(SelectionCache.DecisionNote note, NativeBitMask common, NativeBitMask zone) {
                NativeBitMask oldCommon = _common, oldZone = _zone;
                _note = (MaterialDecisionNote)note;
                _common = common?.AddRef();
                _zone = zone?.AddRef();
                oldCommon?.Release();
                oldZone?.Release();
            }

            internal void Release() {
                _common?.Release();
                _zone?.Release();
                _common = _zone = null;
                Reach?.Release();
                Reach = null;
                _buffer.Release();
            }
        }

        /// <summary>
        /// 操作中の縮小後の強さを、元の解像度の強さの配列を作らずに求めて probe.Into へ書く。同じゾーンの前のコマと、離れてよい階調だけが違うなら、
        /// 前の控えの変わる所だけを直す。選ぶ領域が違うなら、前の控えの写しの、変わった領域の周りだけを直す。(keepX, keepY) はスポイト位置(無ければ負)。
        /// </summary>
        private static void ShrinkStrength(RunContext run, MaterialScene scene, MaterialStrengthRows rows, SelectionCache.DecisionNote note, int keepX, int keepY,
            FullSelectionProbe probe) {
            ShrunkStrength kept = scene.TakeShrunk(probe.ZoneId, probe.W, probe.H, note, probe.ExclusionUnchanged, out bool sameButNarrow, out ShrunkStrength source);
            try {
                if (sameButNarrow) {
                    rows.ShrinkChanged(kept, kept.Narrow, run.Po);
                } else {
                    kept ??= new ShrunkStrength(probe.ZoneId, probe.W, probe.H);
                    kept.Reach?.Release();
                    kept.Reach = null;
                    kept.Reach = rows.ReachOf(scene.Translucent, keepX, keepY, run.Po);
                    if (source != null) {
                        rows.ShrinkMoved(kept, source, source.Selected, source.Edge, source.Narrow, run.Po);
                    } else {
                        rows.ShrinkInto(kept, run.Po);
                    }
                }
                long bytes = (long)probe.W * probe.H * sizeof(float);
                Buffer.MemoryCopy(kept.Strength, probe.Into, bytes, bytes);
                kept.Remember(note, probe.CommonMask, probe.ZoneMask);
                // 戻す前に手元の参照を外す(戻した物を、下の finally がもう一度戻したり手放したりしないように)。
                ShrunkStrength read = source, made = kept;
                source = kept = null;
                if (read != null) {
                    scene.PutShrunk(read);
                }
                scene.PutShrunk(made);
            } finally {
                if (source != null) {
                    scene.PutShrunk(source);
                }
                kept?.Release();    // 途中で取り消された控えは、中身が決まらないので手放す
            }
        }

        /// <summary>強さの箱平均の縮小(区切りと足し方は <see cref="StrengthShrink"/>)。</summary>
        internal static void BoxDownsampleStrength(float* src, int srcW, int srcH, float* dst, int dstW, int dstH, ParallelOptions po) {
            var grid = new StrengthShrink(srcW, srcH, dstW, dstH);
            RowLoop.For(0, dstH, po, y => {
                double* sums = stackalloc double[dstW];
                for (int x = 0; x < dstW; x++) {
                    sums[x] = 0.0;
                }
                grid.RowsOf(y, out int sy0, out int sy1);
                for (int sy = sy0; sy <= sy1; sy++) {
                    grid.Add(src + (long)sy * srcW, sums, 0, dstW);
                }
                grid.Average(sums, sy1 - sy0 + 1, dst + (long)y * dstW, 0, dstW);
            });
        }

        /// <summary>畳んだ強さを、1 行ずつ広げながら箱平均で縮める(<see cref="BoxDownsampleStrength(float*, int, int, float*, int, int, ParallelOptions)"/> と同じ値。
        /// 元の解像度の配列を作らない)。元の幅は <see cref="MaterialStrengthRows.CanShrink"/> が真のものだけ。</summary>
        internal static void BoxDownsampleStrength(NativeRunLengthFloats src, float* dst, int dstW, int dstH, ParallelOptions po) {
            var grid = new StrengthShrink(src.Width, src.Height, dstW, dstH);
            RowLoop.For(0, dstH, po, y => {
                float* row = stackalloc float[src.Width];
                double* sums = stackalloc double[dstW];
                for (int x = 0; x < dstW; x++) {
                    sums[x] = 0.0;
                }
                grid.RowsOf(y, out int sy0, out int sy1);
                for (int sy = sy0; sy <= sy1; sy++) {
                    src.CopyRow(sy, row);
                    grid.Add(row, sums, 0, dstW);
                }
                grid.Average(sums, sy1 - sy0 + 1, dst + (long)y * dstW, 0, dstW);
            });
        }

        /// <summary>強さの箱平均の縮小の、区切りと足し方(<see cref="BoxDownsampleRegionInto"/> と同じ区切り)。</summary>
        private sealed class StrengthShrink {
            private readonly int _srcH, _dstW;
            private readonly float _scale;
            private readonly int[] _cols;   // 縮小先の列ごとの、元の列の両端

            public StrengthShrink(int srcW, int srcH, int dstW, int dstH) {
                _srcH = srcH;
                _dstW = dstW;
                _scale = srcW >= srcH ? dstW / (float)srcW : dstH / (float)srcH;
                _cols = new int[dstW * 2];
                for (int x = 0; x < dstW; x++) {
                    int sx0 = Mathf.Clamp(Mathf.FloorToInt(x / _scale), 0, srcW - 1);
                    _cols[2 * x] = sx0;
                    _cols[2 * x + 1] = Mathf.Clamp(Mathf.CeilToInt((x + 1f) / _scale) - 1, sx0, srcW - 1);
                }
            }

            /// <summary>縮小先の行 y が平均する、元の行の両端。</summary>
            public void RowsOf(int y, out int sy0, out int sy1) {
                sy0 = Mathf.Clamp(Mathf.FloorToInt(y / _scale), 0, _srcH - 1);
                sy1 = Mathf.Clamp(Mathf.CeilToInt((y + 1f) / _scale) - 1, sy0, _srcH - 1);
            }

            /// <summary>縮小先の列 x が平均する、元の列の左端・右端。</summary>
            public int FirstColumn(int x) => _cols[2 * x];
            public int LastColumn(int x) => _cols[2 * x + 1];

            /// <summary>元の 1 行を、縮小先の列 [c0, c1) の和へ足す。元の解像度で「塗らない」強さ(RecolorMinStrength 以下)は 0 として扱う:
            /// 0 でない微小な値が広く残ると、後ろの段(デコンタミの背景の数え)が「選んだ画素」と読んで、背景の無い所を内部に固めてしまう。</summary>
            public void Add(float* row, double* sums, int c0, int c1) {
                fixed (int* cols = _cols) {
                    for (int x = c0; x < c1; x++) {
                        double sum = sums[x];
                        for (int kx = cols[2 * x], sx1 = cols[2 * x + 1]; kx <= sx1; kx++) {
                            if (row[kx] > RecolorMinStrength) {
                                sum += row[kx];
                            }
                        }
                        sums[x] = sum;
                    }
                }
            }

            /// <summary>元の 1 行の画素の段(<see cref="ShrunkStrength.LevelOf"/>)を、縮小先の列 [c0, c1) の印へ足す。</summary>
            public void Mark(byte* level, ulong* seen, int c0, int c1) {
                fixed (int* cols = _cols) {
                    for (int x = c0; x < c1; x++) {
                        ulong bits = seen[x];
                        for (int kx = cols[2 * x], sx1 = cols[2 * x + 1]; kx <= sx1; kx++) {
                            if (level[kx] != ShrunkStrength.NoLevel) {
                                bits |= 1UL << level[kx];
                            }
                        }
                        seen[x] = bits;
                    }
                }
            }

            /// <summary>rows 行ぶん足した列 [c0, c1) の和を平均して、縮小先の 1 行へ書く。</summary>
            public void Average(double* sums, int rows, float* dst, int c0, int c1) {
                for (int x = c0; x < c1; x++) {
                    double avg = sums[x] / ((long)rows * (_cols[2 * x + 1] - _cols[2 * x] + 1));
                    dst[x] = avg > RecolorMinStrength ? (float)avg : 0f;
                }
            }
        }
    }
}
