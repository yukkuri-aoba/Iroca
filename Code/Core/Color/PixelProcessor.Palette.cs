// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 元画素の「色の種類」の表。アバター用テクスチャは塗りが平坦で、色(RGBA)の種類が画素数の
        /// 0〜1% 程度しかない(4096² の実テクスチャ 10 枚で 1,369〜187,588 種)。色だけで決まる計算
        /// (HSV・ColorPick のマッチ・再着色)を色ごとに 1 回だけ行い、画素へは番号で配る。
        ///
        /// 同じ関数に同じ入力を与えるだけなので、画素ごとに計算した場合と結果はビット単位で同じ。
        /// 番号の振り方はハッシュ表への挿入順で実行ごとに変わりうるが、番号ごとの値は色だけで
        /// 決まるので出力には影響しない。**番号順に浮動小数を足し込むような使い方はしないこと**
        /// (足す順序が実行ごとに変わり、結果が揺れる)。
        ///
        /// 色の種類が多い画像(写真調・JPEG ノイズ)では表を引く手間が計算の節約を上回るので、
        /// 画素数の 1/<see cref="PaletteMaxColorsDivisor"/> を超えた時点で作るのをやめ、
        /// 呼び出し側は画素ごとの計算に戻る。
        /// </summary>
        private sealed class ColorPalette {
            internal int Count;
            internal Color32* Colors;    // 番号 → 色(ヒープの外。_colorsMem が持つ)
            // 画素 → 番号(長さ len)と、番号 → FloatOps.RgbToHsv((Color)色) の結果(長さ Count ずつ)。
            // どちらも Mono のヒープの外に置く(番号の表は 8K で 256MB。管理配列だと、表を捨てても縮まない
            // Mono のヒープにその分が残っていた)。最後の参照が外れたときに解放する。
            internal int* Index;
            internal float* H, S, V;
            // 表の色(= 画像の全画素の色)の α の最小。表を作るときに色を並べながら求める(作った後は変えない)。
            // 「α が OpaqueAlphaMin 未満の画素が 1 つも無い」は MinAlpha >= OpaqueAlphaMin と同じ(PixelHsv.AllOpaque へ渡す)。
            internal byte MinAlpha;
            // 番号 → OkLab.RgbToOklab(byte 版) の L と、C = sqrt(a²+b²)。EnsureOklab で初めて要るときに作る
            // (ヒープの外。L と C を Count ずつ並べた _oklabMem が持つ。0.4.0 の 3-12 で管理配列から移した)。
            internal float* OkL, OkC;
            private NativeBuffer _oklabMem;   // null = まだ作っていない(作ったら OkL・OkC を書いてから入れる)
            private readonly object _oklabLock = new object();

            // 参照の数。作った処理が 1、キャッシュに入れると +1。キャッシュから引いた処理も +1 して、
            // 使い終わったら Release する(キャッシュから追い出された表を、まだ使っている処理が読むことがある)。
            private int _refs = 1;
            // 領域の持ち主(それぞれの参照を 1 つずつ持つ)。表を捨て忘れても、ファイナライザが解放する。
            private readonly NativeBuffer _indexMem, _hsvMem, _colorsMem;

            // 確保済みの領域を受け取って持ち主になる(ここでは確保しないので、作るのに失敗して二重に解放する
            // ことはない)。hsvMem は H・S・V を count ずつ並べた領域、colorsMem は count 色。
            internal ColorPalette(int count, NativeBuffer colorsMem, NativeBuffer indexMem, NativeBuffer hsvMem) {
                Count = count;
                _colorsMem = colorsMem;
                Colors = (Color32*)colorsMem.Ptr;
                _indexMem = indexMem;
                _hsvMem = hsvMem;
                Index = (int*)indexMem.Ptr;
                H = (float*)hsvMem.Ptr;
                S = H + count;
                V = S + count;
            }

            internal void AddRef() => Interlocked.Increment(ref _refs);

            internal void Release() {
                int left = Interlocked.Decrement(ref _refs);
                if (left > 0) {
                    return;
                }
                if (left < 0) {
                    Interlocked.Increment(ref _refs);
                    throw new InvalidOperationException("色の表の参照を返しすぎました");
                }
                // 中断中(ドメインのアンロード)は、並列で読んでいる途中のスレッドが残っていることがあるので、
                // NativeBuffer.Release が解放せずにアンロードまで持つ。
                _indexMem.Release();
                _hsvMem.Release();
                _colorsMem.Release();
                Volatile.Read(ref _oklabMem)?.Release();
            }

            /// <summary>
            /// OkLab の表を作る(呼び出し側スレッドから、並列ループの外で呼ぶこと)。表は複数の処理から
            /// 同時に使われうるので、作るのは 1 回だけにし、L と C を書いてから持ち主を置き、持ち主が見えたら両方揃っているとする。
            /// </summary>
            internal void EnsureOklab(ParallelOptions po) {
                if (Volatile.Read(ref _oklabMem) != null) {
                    return;
                }
                lock (_oklabLock) {
                    if (_oklabMem != null) {
                        return;
                    }
                    var mem = new NativeBuffer(2L * Count * sizeof(float), NativeUsage.Palette);
                    try {
                        float* l = (float*)mem.Ptr, c = l + Count;
                        var colors = Colors;
                        ForEachPaletteChunk(Count, po, (k0, k1) => {
                            for (int k = k0; k < k1; k++) {
                                OkLab.RgbToOklab(colors[k].r, colors[k].g, colors[k].b, out float L, out float a, out float b);
                                l[k] = L;
                                c[k] = Mathf.Sqrt((float)((float)(a * a) + (float)(b * b)));
                            }
                        });
                        OkL = l;
                        OkC = c;
                    } catch {
                        mem.Dispose();
                        throw;
                    }
                    Volatile.Write(ref _oklabMem, mem);
                }
            }
        }

        // 色の表を元画素の中身ごとに使い回す(プレビューは同じ元画像を編集のたびに処理するので、毎回
        // 作り直さない)。鍵は寸法と全画素の 64bit ハッシュ。種類が多すぎて作らなかった結果(null)も覚える。
        // 表は色だけで決まり、番号は出力に影響しない(上の注意)ので、使い回しても出力はビット単位で同じ。
        // 2 枠 = プレビューの縮小段とフル解像度段が交互に来ても互いを追い出さない。
        // ただし大きい画像の表(画素 → 番号だけで 4K なら 64MB)は 1 枚までにする。別のテクスチャやシーン反映の
        // 処理が走ると大きい表が 2 枚残り、その分がずっとエディタのメモリになっていた。大きい表を作り直すのは
        // 別の画像に切り替わったときだけ。追い出した表は、使っている処理が Release した時点で解放する
        // (0.3.0 から表は Mono のヒープの外に置くので、解放した分は OS へ戻る)。
        private const int PaletteCacheSize = 2;
        private const int PaletteLargeLen = 1 << 20;   // これを超える画素数の表は 1 枚まで(縮小段 512² は小さい側)
        private sealed class PaletteCacheEntry {
            internal int W, H;
            internal ulong Hash;
            internal ColorPalette Palette;
        }
        private static readonly PaletteCacheEntry[] s_paletteCache = new PaletteCacheEntry[PaletteCacheSize];
        private static readonly object s_paletteCacheLock = new object();

        /// <summary>
        /// 色の表をキャッシュから取り出す。無ければ作って入れる(TryBuildPalette と同じく null もありうる)。
        /// 返した表は呼び出し側の参照を 1 つ持つので、使い終わったら Release すること。
        /// <paramref name="selectionCache"/> があれば、そこに覚えた原本のハッシュを使い、全画素を読み直さない
        /// (選択キャッシュは原本が替われば呼び出し側が Clear するので、覚えたハッシュは今の原本のもの)。
        /// </summary>
        private static ColorPalette GetOrBuildPalette(Color32* pixels, int w, int h, ParallelOptions po,
            SubPhaseClock sub = null, SelectionCache selectionCache = null) {
            // 色の表あり・なしの両経路が同じ出力になることを比べるテスト用(ハーネスの --no-palette)。
            if (DebugCaptureHooks.DisablePalette) {
                return null;
            }
            ulong hash;
            int epoch = 0;
            if (selectionCache == null || !selectionCache.TryGetSourceHash(w, h, out hash, out epoch)) {
                hash = HashPixels(pixels, w * h, po);
                selectionCache?.StoreSourceHash(w, h, hash, epoch, po.CancellationToken);
            }
            lock (s_paletteCacheLock) {
                for (int k = 0; k < PaletteCacheSize; k++) {
                    var e = s_paletteCache[k];
                    if (e == null || e.W != w || e.H != h || e.Hash != hash) {
                        continue;
                    }
                    for (int m = k; m > 0; m--) {
                        s_paletteCache[m] = s_paletteCache[m - 1];
                    }
                    s_paletteCache[0] = e;
                    sub?.Mark(SpPaletteHash);   // 当たったときはハッシュを取った時間だけ
                    // キャッシュが参照を持っている間に足すので、追い出しと行き違って解放されることはない。
                    e.Palette?.AddRef();
                    return e.Palette;
                }
            }
            var built = TryBuildPalette(pixels, w, h, po, sub);
            var evicted = new ColorPalette[PaletteCacheSize];
            int nEvicted = 0;
            lock (s_paletteCacheLock) {
                built?.AddRef();   // キャッシュの分
                // 新しい表を先頭に置き、残りを古い順に詰める。大きい表どうしは新しい方だけ残す
                // (追い出した表は、まだ使っている処理が Release するまで解放されない)。
                bool newLarge = w * h > PaletteLargeLen;
                var next = new PaletteCacheEntry[PaletteCacheSize];
                next[0] = new PaletteCacheEntry { W = w, H = h, Hash = hash, Palette = built };
                int filled = 1;
                for (int k = 0; k < PaletteCacheSize; k++) {
                    var e = s_paletteCache[k];
                    if (e == null) {
                        continue;
                    }
                    bool keep = filled < PaletteCacheSize
                        && !(newLarge && e.W * e.H > PaletteLargeLen && e.Palette != null);
                    if (keep) {
                        next[filled++] = e;
                    } else if (e.Palette != null) {
                        evicted[nEvicted++] = e.Palette;
                    }
                }
                Array.Copy(next, s_paletteCache, PaletteCacheSize);
            }
            for (int k = 0; k < nEvicted; k++) {
                evicted[k].Release();
            }
            return built;
        }

        /// <summary>
        /// 色の表の「画素 → 色の番号」だけを外へ見せる借り物(自動調整が、色だけで決まる照合を色ごとに 1 回で済ませるのに使う。
        /// ZoneAutoTuner.HsvGrid)。表の参照を 1 つ持ち、Dispose で返す。番号は同じ RGBA の画素どうしで同じで、違う RGBA なら違う。
        /// 番号の振り方は実行ごとに変わりうるので、番号は色の見分けにだけ使う(上の ColorPalette の注意)。
        /// </summary>
        internal sealed class ColorIndexLease : IDisposable {
            private ColorPalette _palette;
            /// <summary>色の種類の数(番号は 0 〜 Count − 1)。</summary>
            internal readonly int Count;
            /// <summary>画素(y * w + x)→ 色の番号。Dispose するまで読める。</summary>
            internal readonly int* Index;
            /// <summary>
            /// 番号 → FloatOps.RgbToHsv((Color)色) の H・S・V(長さ <see cref="Count"/> ずつ)。Dispose するまで読める。値は色だけで決まり、
            /// 同じ色を画素ごとに RGBToHSV へ渡した値とビット単位で同じ(<see cref="ColorPalette"/>)。
            /// </summary>
            internal readonly float* H, S, V;

            private ColorIndexLease(ColorPalette palette) {
                _palette = palette;
                Count = palette.Count;
                Index = palette.Index;
                H = palette.H;
                S = palette.S;
                V = palette.V;
            }

            /// <summary>
            /// 原本の色の表(キャッシュにあればそれ、無ければ作ってキャッシュへ入れる)の「画素 → 色の番号」を借りる。表を作らない
            /// とき(色の種類が多すぎる・<see cref="DebugCaptureHooks.DisablePalette"/>)は null。作った表は直後の選択(SimulateSelection・
            /// プレビュー)が同じキャッシュから引くので、作る手間は前へ移るだけ。
            /// <paramref name="selectionCache"/> があれば、原本のハッシュをそこから引く・そこへ覚える(<see cref="GetOrBuildPalette"/>。
            /// 自動調整は、続けて同じ原本で回す選択(SimulateSelection)へ同じキャッシュを渡し、全画素のハッシュを 1 回で済ませる)。
            /// </summary>
            internal static ColorIndexLease Acquire(Color32* pixels, int w, int h, ParallelOptions po,
                SelectionCache selectionCache = null) {
                var p = GetOrBuildPalette(pixels, w, h, po, null, selectionCache);
                return p == null ? null : new ColorIndexLease(p);
            }

            public void Dispose() => Interlocked.Exchange(ref _palette, null)?.Release();
        }

        /// <summary>
        /// 原本の色の表を、使う前に作ってキャッシュへ入れておく(塗るゾーンがまだ無いプレビュー。次に色を選んだときの処理が同じ表を引く)。
        /// </summary>
        internal static void PreparePalette(Color32* pixels, int w, int h, SelectionCache selectionCache, CancellationToken ct) {
            GetOrBuildPalette(pixels, w, h, CoreParallelism.Options(ct), null, selectionCache)?.Release();
        }

        /// <summary>色の表のキャッシュを空にする(使っている処理が無い表はすぐ解放される)。CoreMemory.ReleaseIdle が呼ぶ。</summary>
        internal static void ClearPaletteCache() {
            var drop = new ColorPalette[PaletteCacheSize];
            lock (s_paletteCacheLock) {
                for (int k = 0; k < PaletteCacheSize; k++) {
                    drop[k] = s_paletteCache[k]?.Palette;
                    s_paletteCache[k] = null;
                }
            }
            foreach (var p in drop) {
                p?.Release();
            }
        }

        /// <summary>
        /// 画素(RGBA)全体の 64bit ハッシュ。塊ごとに並列に混ぜ、塊のハッシュを順に畳む(実行ごとに同じ値)。
        /// 1 画素の違いでも塊のハッシュは必ず変わる(各段が全単射)。
        /// </summary>
        private static ulong HashPixels(Color32* px, int len, ParallelOptions po) {
            const int Chunk = 1 << 16;
            int n = (len + Chunk - 1) / Chunk;
            var part = new ulong[n];
            Parallel.For(0, n, po, c => {
                int i0 = c * Chunk, i1 = Math.Min(len, i0 + Chunk);
                ulong acc = 0x9E3779B97F4A7C15UL * (ulong)(c + 1);
                for (int i = i0; i < i1; i++) {
                    Color32 p = px[i];
                    ulong key = (uint)p.r | ((uint)p.g << 8) | ((uint)p.b << 16) | ((uint)p.a << 24);
                    acc ^= key * 0xC2B2AE3D27D4EB4FUL;
                    acc = ((acc << 31) | (acc >> 33)) * 0x9E3779B97F4A7C15UL;
                }
                part[c] = acc;
            });
            ulong hsh = (ulong)len * 0x165667B19E3779F9UL;
            for (int c = 0; c < n; c++) {
                hsh ^= part[c] * 0xC2B2AE3D27D4EB4FUL;
                hsh = ((hsh << 27) | (hsh >> 37)) * 0x9E3779B97F4A7C15UL + 0x85EBCA77C2B2AE63UL;
            }
            hsh ^= hsh >> 33; hsh *= 0xFF51AFD7ED558CCDUL;
            hsh ^= hsh >> 33; hsh *= 0xC4CEB9FE1A85EC53UL;
            hsh ^= hsh >> 33;
            return hsh;
        }

        // 色の種類の上限 = min(画素数 / これ, PaletteMaxColorsCap)。超えたら表を作らない。
        private const int PaletteMaxColorsDivisor = 4;
        private const int PaletteMaxColorsCap = 1 << 20;

        /// <summary>
        /// 元画素から色の表を作る。種類が上限を超えた・キャンセルされたときは null(呼び出し側は
        /// 画素ごとの計算に戻る)。
        /// </summary>
        private static ColorPalette TryBuildPalette(Color32* pixels, int w, int h, ParallelOptions po,
            SubPhaseClock sub = null) {
            int len = w * h;
            int maxColors = Math.Min(PaletteMaxColorsCap, Math.Max(256, len / PaletteMaxColorsDivisor));
            // 開番地法のハッシュ表。容量は上限の 2 倍以上(充填率 1/2 以下)にして探索を必ず終わらせる。
            int bits = 1;
            while ((1 << bits) < maxColors * 2) {
                bits++;
            }
            int capacity = 1 << bits;
            int mask = capacity - 1;
            int shift = 32 - bits;
            // 0 = 空き、それ以外 = RGBA の 32bit 値 + 1。
            // ハッシュ表とスロット → 番号の対応(4K で long 2^21 + int 2^21 = 24MB)は作るたびにヒープの外に取り、
            // 作り終えたら返す(下の finally)。表はキャッシュから引くので作り直すのは新しい画像のときだけだが、
            // 管理配列だと、作るたびに Mono の縮まないヒープのピークをその分押し上げていた(0.4.0 の 3-12)。
            NativeBuffer slotsMem = null, slotToIdMem = null;
            // 画素 → 番号と番号 → HSV は Mono のヒープの外に取り、表(ColorPalette)が持ち主になる。
            // 表に渡すまでは、確保した直後の持ち主(NativeBuffer)が守る。途中で抜けたとき(種類が多すぎた・
            // キャンセル)は下の finally で解放する。スクリプトの再読み込みでこのスレッドだけが中断されたときは、
            // 並列のスレッドがまだ書いているので解放せず、持ち主がアンロードまで持っておく(以前はここで
            // 先に解放していた。小さい画像では、書き込み中の領域がヒープに戻ってエディタごと落ちることがあった)。
            var indexMem = new NativeBuffer((long)len * sizeof(int), NativeUsage.Palette);
            int* index = (int*)indexMem.Ptr;
            NativeBuffer hsvMem = null, colorsMem = null;
            ColorPalette built = null;
            try {
                slotsMem = new NativeBuffer((long)capacity * sizeof(long), NativeUsage.Palette);
                long* slots = (long*)slotsMem.Ptr;
                ClearWork(slots, 0, capacity);
                int inserted = 0;
                int overflow = 0;

                // 1) 画素ごとに表の位置(スロット)を求めて index に書く。隣の画素と同じ色が続くことが
                //    多いので、直前の色と同じなら表を引かない。
                RowLoop.For(0, h, po, y => {
                    if (Volatile.Read(ref overflow) != 0) {
                        return;
                    }
                    int row = y * w;
                    uint lastKey = 0;
                    int lastSlot = -1;
                    for (int x = 0; x < w; x++) {
                        Color32 c = pixels[row + x];
                        uint key = (uint)c.r | ((uint)c.g << 8) | ((uint)c.b << 16) | ((uint)c.a << 24);
                        if (lastSlot >= 0 && key == lastKey) { index[row + x] = lastSlot; continue; }
                        long want = (long)key + 1;
                        int slot = (int)((key * 2654435761u) >> shift);
                        while (true) {
                            long cur = Volatile.Read(ref slots[slot]);
                            if (cur == want) {
                                break;
                            }
                            if (cur == 0) {
                                long prev = Interlocked.CompareExchange(ref slots[slot], want, 0);
                                if (prev == 0) {
                                    if (Interlocked.Increment(ref inserted) > maxColors) {
                                        Volatile.Write(ref overflow, 1);
                                        return;
                                    }
                                    break;
                                }
                                if (prev == want) {
                                    break;
                                }
                            }
                            slot = (slot + 1) & mask;
                        }
                        index[row + x] = slot;
                        lastKey = key;
                        lastSlot = slot;
                    }
                });
                sub?.Mark(SpPaletteHash);   // 種類が多すぎて作るのをやめた分もここに計上する
                if (overflow != 0 || po.CancellationToken.IsCancellationRequested) {
                    po.CancellationToken.ThrowIfCancellationRequested();
                    return null;
                }

                // 2) 使われたスロットに番号を振り、色と HSV を求める(種類数ぶんだけ)。
                //    slotToId は使われたスロットの位置だけ書いて読むので、0 で埋めなくてよい。
                int count = inserted;
                slotToIdMem = new NativeBuffer((long)capacity * sizeof(int), NativeUsage.Palette);
                int* slotToId = (int*)slotToIdMem.Ptr;
                colorsMem = new NativeBuffer((long)count * sizeof(Color32), NativeUsage.Palette);
                Color32* colors = (Color32*)colorsMem.Ptr;
                int n = 0;
                byte minAlpha = byte.MaxValue;   // 色の α の最小(どの画素の色も表にあるので、全画素の α の最小と同じ)
                for (int s = 0; s < capacity; s++) {
                    long v = slots[s];
                    if (v == 0) {
                        continue;
                    }
                    uint key = (uint)(v - 1);
                    slotToId[s] = n;
                    colors[n++] = new Color32((byte)key, (byte)(key >> 8), (byte)(key >> 16), (byte)(key >> 24));
                    if ((byte)(key >> 24) < minAlpha) {
                        minAlpha = (byte)(key >> 24);
                    }
                }
                hsvMem = new NativeBuffer(3L * count * sizeof(float), NativeUsage.Palette);
                float* hh = (float*)hsvMem.Ptr, ss = hh + count, vv = ss + count;
                ForEachPaletteChunk(count, po, (k0, k1) => {
                    for (int k = k0; k < k1; k++) {
                        FloatOps.RgbToHsv((Color)colors[k], out hh[k], out ss[k], out vv[k]);
                    }
                });

                sub?.Mark(SpPaletteIds);
                // 3) スロット番号を色番号へ置き換える。
                var slotToIdL = slotToId;
                RowLoop.For(0, h, po, y => {
                    int row = y * w;
                    for (int x = 0; x < w; x++) {
                        index[row + x] = slotToIdL[index[row + x]];
                    }
                });

                sub?.Mark(SpPaletteRemap);
                built = new ColorPalette(count, colorsMem, indexMem, hsvMem) { MinAlpha = minAlpha };
                return built;
            } finally {
                // ハッシュ表とスロット → 番号の対応は、作れたときも返す(表は持たない)。
                slotToIdMem?.Dispose();
                slotsMem?.Dispose();
                // 表に渡せなかったときだけ始末する。中断中(IrocaNativeMemory.CurrentThreadAborting)の Dispose は
                // 解放しないので、実質 `built == null && !CurrentThreadAborting` のときだけ解放される。
                if (built == null) {
                    indexMem.Dispose();
                    hsvMem?.Dispose();
                    colorsMem?.Dispose();
                }
            }
        }

        /// <summary>色番号(と塗りの並びの番号。PaintList)[0,count) を固定幅のチャンクに分けて並列に処理する。</summary>
        private static void ForEachPaletteChunk(int count, ParallelOptions po, Action<int, int> body) {
            const int Chunk = 256;
            int chunks = (count + Chunk - 1) / Chunk;
            RowLoop.For(0, chunks, po, c => {
                int k0 = c * Chunk;
                body(k0, Math.Min(count, k0 + Chunk));
            });
        }
    }
}
