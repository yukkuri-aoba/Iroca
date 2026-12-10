// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 縁の塗り 1 画素ぶん(デコンタミ・無彩のフチ消し)。判定(塗り先に依らない)が、α 分解の被覆率と背景の色
        /// (窓のドナーの平均)を積み、塗り(塗り先で決まる最後の式)が「α·前景 + (1−α)·背景」を書く(0.5.0 の E3)。
        /// </summary>
        private struct EdgePaint {
            public int Index;
            public float Alpha;
            public float BR, BG, BB;
        }

        /// <summary>
        /// 塗りの並びの積み手(0.5.0 の E2・E3)。判定と塗りを分けた段(混色帯・デコンタミ・無彩のフチ消し)の判定が、
        /// 塗る画素ごとの結果を積む。判定の並列のループのスレッドごとに塊を持ち(<see cref="NewChunk"/>。作業配列のプールから
        /// 借り、足りなければ倍に借り直す)、判定が終わったら <see cref="Build"/> で 1 本の並び(<see cref="PaintList{T}"/>)に
        /// まとめる。1 つの画素を判定するのは 1 本のスレッドなので、同じ画素を 2 回積んだときも、まとめた並びの中で積んだ順に並ぶ。
        /// </summary>
        private sealed class PaintListBuilder<T> : IDisposable where T : unmanaged {
            internal sealed class Chunk {
                public T* Items;
                public int Count, Capacity;

                public void Add(in T e) {
                    if (Count == Capacity) {
                        int nc = Capacity == 0 ? PaintChunkInitial : Capacity * 2;
                        var n = (T*)s_bytePool.Rent(checked(nc * sizeof(T)));
                        if (Items != null) {
                            Buffer.MemoryCopy(Items, n, (long)nc * sizeof(T), (long)Count * sizeof(T));
                            s_bytePool.Return((byte*)Items);
                        }
                        Items = n;
                        Capacity = nc;
                    }
                    Items[Count++] = e;
                }
            }

            private readonly List<Chunk> _chunks = new List<Chunk>();

            /// <summary>判定のスレッド 1 本ぶんの塊を作って持つ(Parallel.For の localInit から呼ぶ)。</summary>
            internal Chunk NewChunk() {
                var c = new Chunk();
                lock (_chunks) {
                    _chunks.Add(c);
                }
                return c;
            }

            /// <summary>
            /// 積んだものを 1 本の並びへまとめる(塊の順。塊の中は積んだ順)。並びはヒープの外に置き、持ち主は呼んだ側
            /// (<see cref="PaintList{T}.Release"/> で返す)。
            /// </summary>
            internal PaintList<T> Build() {
                long n = 0;
                foreach (var c in _chunks) {
                    n += c.Count;
                }
                var list = new PaintList<T>(checked((int)n));
                T* dst = list.Items;
                long at = 0;
                foreach (var c in _chunks) {
                    if (c.Count > 0) {
                        long bytes = (long)c.Count * sizeof(T);
                        Buffer.MemoryCopy(c.Items, dst + at, bytes, bytes);
                        at += c.Count;
                    }
                }
                return list;
            }

            public void Dispose() {
                foreach (var c in _chunks) {
                    if (c.Items != null) {
                        s_bytePool.Return((byte*)c.Items);
                        c.Items = null;
                    }
                    c.Count = c.Capacity = 0;
                }
                _chunks.Clear();
            }
        }

        // 塗りの並びの、判定のスレッドごとの最初の大きさ(要素の数)。足りなければ倍にする。速さの都合だけで、出力に効かない。
        private const int PaintChunkInitial = 256;

        /// <summary>
        /// 塗りの並び(<see cref="PaintListBuilder{T}.Build"/> がまとめたもの)。ヒープの外の 1 本で、持ち主は 1 つ
        /// (段の中の一時なら段)。空なら塊を持たない。
        /// </summary>
        private sealed class PaintList<T> where T : unmanaged {
            private readonly NativeBuffer _mem;
            internal readonly int Count;

            internal PaintList(int count) {
                Count = count;
                if (count > 0) {
                    _mem = new NativeBuffer((long)count * sizeof(T), NativeUsage.Selection);
                }
            }

            internal T* Items => _mem != null ? (T*)_mem.Ptr : null;

            /// <summary>持っている塊のバイト数(計測用)。</summary>
            internal long Bytes => _mem?.Bytes ?? 0;

            internal void Release() => _mem?.Release();
        }
    }
}
