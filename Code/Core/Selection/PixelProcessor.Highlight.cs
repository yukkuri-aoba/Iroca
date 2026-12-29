// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// ハイライト候補領域をコア領域から空間伝播させてマスク化する。
        /// strengthの強いピクセル(コア)から、ハイライト候補スコア(highlightPot)を持つ隣接ピクセルへ
        /// strengthを徐々に伝播させ、孤立した白いシャツなどを染めないようにする。
        /// </summary>
        private static void PropagateHighlights(float* strength, float* highlightPot, int w, int h,
            CancellationToken ct = default) {
            // bbox 制限(P1-5): strength を更新し得るのは下のガード `pot > 0f` を満たす画素のみ。
            // highlightPot>0 の bbox だけ走査すれば、bbox 外画素は元々 skip(何もしない)、bbox 端の
            // 近傍読み(i±1 / i±w)が指す bbox 外画素は pot=0 で本関数では不変のため値が一致し、
            // スイープ順序も bbox 内の pot>0 画素の相対順は全面走査と同一。よって出力はビット不変。
            // ハイライト候補はテクスチャの一部に偏在するため実効コストを大きく削減できる。
            // bbox 走査は行ごとに独立(min/max のマージ)なので並列化しても逐次と同一結果。
            if (!TryComputeStrengthBBox(highlightPot, w, h, 0f,
                    out int minX, out int minY, out int maxX, out int maxY, ct)) {
                return;   // pot>0 の画素が無い → 伝播対象なし
            }

            // 候補画素(pot>0)だけをラスタ順のパック座標列に畳む(出力ビット不変)。
            // 旧実装は bbox の全画素を最大 6 回(3 パス × 前方/後方)走査していたが、
            // 外側ガード `pot > 0f` を満たさない画素は訪問しても読み書きが一切ない。
            // 同じ画素集合を同じ順序(前方=ラスタ順・後方=その逆順)で辿るので、近傍読みが
            // 見る途中経過まで含めて逐次スイープと完全に一致する。ハイライト候補は
            // テクスチャ中で疎なため、bbox 内でもさらに大きく実効走査量が減る。
            // 始めから strength >= pot の画素(マッチ済みのコアなど)も畳まない。strength は伝播で上がるだけ
            // なので、その画素は `strength < pot` を最後まで満たさず、どのスイープでも書かれない(近傍として
            // 読まれる値も変わらない)。候補は「まだ上がる余地のある画素」(IsHlPropCandidate)。
            var po = CoreParallelism.Options(ct);
            int bh = maxY - minY + 1;
            var rowCount = new int[bh];
            Parallel.For(0, bh, po, ly => {
                int rb = (ly + minY) * w;
                int n = 0;
                for (int x = minX; x <= maxX; x++) {
                    if (IsHlPropCandidate(highlightPot[rb + x], strength[rb + x])) {
                        n++;
                    }
                }
                rowCount[ly] = n;
            });
            var rowOff = new int[bh + 1];
            for (int ly = 0; ly < bh; ly++) {
                rowOff[ly + 1] = rowOff[ly] + rowCount[ly];
            }
            int nCand = rowOff[bh];
            if (nCand == 0) {
                return;
            }

            // パック座標 (y<<16)|x で保持する(index からの %w・/w を避ける。w/h は Unity の
            // 最大テクスチャ 16384 でも 16bit に収まる)。
            int* cand = s_intPool.Rent(nCand);
            try {
                Parallel.For(0, bh, po, ly => {
                    int y = ly + minY;
                    int rb = y * w;
                    int k = rowOff[ly];
                    for (int x = minX; x <= maxX; x++) {
                        if (IsHlPropCandidate(highlightPot[rb + x], strength[rb + x])) {
                            cand[k++] = (y << 16) | x;
                        }
                    }
                });

                // 伝播スイープを、タイル(HlPropTile 角)の斜めの列ごとに並列に回す(出力ビット不変)。
                // 前方スイープで画素が読む 4 近傍は、左・上 = 更新済み、右・下 = 未更新(このスイープでは
                // まだ触っていない)の値。タイル (tx,ty) を斜め D = tx+ty の順に処理すると、
                //   ・左/上のタイル(D-1)は先に終わっている、右/下のタイル(D+1)はまだ触っていない
                //   ・同じ D のタイル同士は 4 近傍で接しない(斜めにしか隣り合わない)
                // ので、タイルの中をラスタ順に辿れば、各画素が読む値はラスタ順の逐次スイープと同じになる。
                // 後方スイープはその逆(D の降順、タイルの中は逆ラスタ順)。候補でない画素(pot=0)は
                // このスイープで書かれないので、どこから読んでも同じ。変化の有無は OR なので順序に依存しない。
                int ntx = (maxX - minX) / HlPropTile + 1, nty = (maxY - minY) / HlPropTile + 1;
                int nTiles = ntx * nty;
                // 候補をタイルごとに分ける(タイルの中はラスタ順のまま)。タイル行ごとに並列。
                var tileCount = new int[nTiles];
                Parallel.For(0, nty, po, ty => {
                    int ly0 = ty * HlPropTile, ly1 = Math.Min(bh, ly0 + HlPropTile);
                    for (int k = rowOff[ly0]; k < rowOff[ly1]; k++) {
                        tileCount[ty * ntx + ((cand[k] & 0xFFFF) - minX) / HlPropTile]++;
                    }
                });
                var tileStart = new int[nTiles + 1];
                for (int t = 0; t < nTiles; t++) {
                    tileStart[t + 1] = tileStart[t] + tileCount[t];
                }
                int* tiled = s_intPool.Rent(nCand);
                try {
                    Parallel.For(0, nty, po, ty => {
                        var fill = new int[ntx];
                        for (int t = 0; t < ntx; t++) {
                            fill[t] = tileStart[ty * ntx + t];
                        }
                        int ly0 = ty * HlPropTile, ly1 = Math.Min(bh, ly0 + HlPropTile);
                        for (int k = rowOff[ly0]; k < rowOff[ly1]; k++) {
                            int c = cand[k];
                            tiled[fill[((c & 0xFFFF) - minX) / HlPropTile]++] = c;
                        }
                    });

                    // 斜めの列ごとに全員を待ち合わせる代わりに、タイルの行を流れ作業で回す。行 ty のタイル tx は
                    // 「1 つ前の行(前方なら上、後方なら下)が tx まで終わった」のを待ってから処理する。
                    // 同じ行の左(後方なら右)のタイルは同じ担当が先に済ませ、右(後方なら左)と次の行はまだ
                    // 触っていない(次の行はこのタイルの完了を待つ)ので、4 近傍の読みは斜めの列の順と同じ。
                    // 行は番号順に取るので、待つ相手の行は必ず誰かが処理中か処理済み(待ちが循環しない)。
                    // 変化の無かったタイルは飛ばす。スイープ s でタイル T が読むのは、T 自身と、s で T より先に
                    // 処理する隣(前方なら左と上、後方なら右と下)の s での値と、後に処理する隣の s-1 での値。
                    // 1 つ前のスイープ s-1(逆向き)で T が読んだのは、後者が同じ値、前者は s-2 での値。
                    // よって「T が s-1 で変化せず、先に処理する隣が s-1 でも s でも変化していない」なら、T が
                    // 読む値は s-1 と全部同じで、s-1 と同じく何も変わらない(画素を辿る順が逆でも、何も
                    // 変わらないなら各画素の判定は同じ値を読む)。飛ばしても出力はビット単位で同じ。
                    int passes = 3;
                    var progress = new int[nty];
                    int workers = Math.Max(1, Math.Min(CoreParallelism.Max(), nty));
                    var changedPrev = new bool[nTiles];   // 1 つ前のスイープで変化したタイル
                    var changedCur = new bool[nTiles];    // このスイープで変化したタイル
                    int sweep = 0;
                    for (int p = 0; p < passes; p++) {
                        int changedFlag = 0;
                        for (int dir = 0; dir < 2; dir++) {
                            ct.ThrowIfCancellationRequested();
                            bool forward = dir == 0;
                            Array.Clear(progress, 0, nty);
                            Array.Clear(changedCur, 0, nTiles);
                            bool canSkip = sweep > 0;
                            var prevL = changedPrev; var curL = changedCur;
                            int nextRow = 0;
                            Parallel.For(0, workers, po, _ => {
                                bool changedLocal = false;
                                while (true) {
                                    int r = Interlocked.Increment(ref nextRow) - 1;
                                    if (r >= nty) {
                                        break;
                                    }
                                    int ty = forward ? r : nty - 1 - r;
                                    int prevTy = forward ? ty - 1 : ty + 1;
                                    for (int c = 0; c < ntx; c++) {
                                        if (r > 0) {
                                            int spins = 0;
                                            while (Volatile.Read(ref progress[prevTy]) <= c) {
                                                if (++spins < 64) {
                                                    Thread.SpinWait(16);
                                                } else {
                                                    Thread.Yield();
                                                }
                                            }
                                        }
                                        int tx = forward ? c : ntx - 1 - c;
                                        int t = ty * ntx + tx;
                                        bool skip = false;
                                        if (canSkip && !prevL[t]) {
                                            // 先に処理する隣(同じ行の手前のタイルと、1 つ前の行のタイル)。
                                            int ta = c > 0 ? (forward ? t - 1 : t + 1) : -1;
                                            int tb = r > 0 ? prevTy * ntx + tx : -1;
                                            skip = (ta < 0 || (!prevL[ta] && !curL[ta]))
                                                && (tb < 0 || (!prevL[tb] && !curL[tb]));
                                        }
                                        if (!skip && PropagateHighlightRange(strength, highlightPot, tiled,
                                                tileStart[t], tileStart[t + 1], w, h, forward)) {
                                            curL[t] = true;
                                            changedLocal = true;
                                        }
                                        Volatile.Write(ref progress[ty], c + 1);
                                    }
                                }
                                if (changedLocal) {
                                    Volatile.Write(ref changedFlag, 1);
                                }
                            });
                            var tmpChanged = changedPrev; changedPrev = changedCur; changedCur = tmpChanged;
                            sweep++;
                        }

                        if (Volatile.Read(ref changedFlag) == 0) {
                            break;
                        }
                    }
                } finally {
                    s_intPool.Return(tiled);
                }
            } finally {
                s_intPool.Return(cand);
            }
        }

        // ハイライト伝播の並列化のタイルの一辺(px)。斜めの列の数(=並列の段数)とタイル内の逐次量の兼ね合い。
        private const int HlPropTile = 64;

        // 伝播で strength が上がり得る画素か。pot > 0 は従来の候補の条件(bbox もこれで取る)で、
        // pot > strength はスイープの更新条件そのもの(strength は上がるだけなので、始めに満たさなければ以後も満たさない)。
        private static bool IsHlPropCandidate(float pot, float strength) => pot > 0f && strength < pot;

        /// <summary>
        /// 候補 tiled[k0..k1) を前方(forward=true: 並び順)または後方(逆順)に 1 回辿り、伝播で strength を上げる。
        /// 1 画素の更新規則は従来の逐次スイープと同じ(近傍の読む順序も同じ)。変化があれば true。
        /// </summary>
        private static bool PropagateHighlightRange(float* strength, float* highlightPot, int* tiled,
            int k0, int k1, int w, int h, bool forward) {
            bool changed = false;
            if (forward) {
                for (int k = k0; k < k1; k++) {
                    int packed = tiled[k];
                    int x = packed & 0xFFFF, y = packed >> 16;
                    int i = y * w + x;
                    float pot = highlightPot[i];
                    if (strength[i] < pot) {
                        float maxNeighbor = 0f;
                        if (x > 0) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i - 1]);
                        }
                        if (y > 0) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i - w]);
                        }

                        if (x < w - 1) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i + 1]);
                        }
                        if (y < h - 1) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i + w]);
                        }

                        if (maxNeighbor > 0.1f) {
                            float newS = Mathf.Min(pot, (float)(maxNeighbor * 0.95f));
                            if (newS > strength[i]) {
                                strength[i] = newS;
                                changed = true;
                            }
                        }
                    }
                }
            } else {
                for (int k = k1 - 1; k >= k0; k--) {
                    int packed = tiled[k];
                    int x = packed & 0xFFFF, y = packed >> 16;
                    int i = y * w + x;
                    float pot = highlightPot[i];
                    if (strength[i] < pot) {
                        float maxNeighbor = 0f;
                        if (x < w - 1) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i + 1]);
                        }
                        if (y < h - 1) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i + w]);
                        }

                        if (x > 0) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i - 1]);
                        }
                        if (y > 0) {
                            maxNeighbor = Mathf.Max(maxNeighbor, strength[i - w]);
                        }

                        if (maxNeighbor > 0.1f) {
                            float newS = Mathf.Min(pot, (float)(maxNeighbor * 0.95f));
                            if (newS > strength[i]) {
                                strength[i] = newS;
                                changed = true;
                            }
                        }
                    }
                }
            }
            return changed;
        }

        // ハイライト帯成長で使用する定数。
        // internal: ZoneAutoTuner の閉ループ検証が「帯候補になり得る画素」を同一条件で
        // シミュレートするために参照する（手動同期による定数ドリフトを避ける）。
        internal const float HlBandCoreThreshold = 0.90f;  // 信頼コア（本体）とみなす strength 下限
        internal const float HlBandAxisEps = 0.10f;  // sample→白 軸からの許容残差（RGB ユークリッド）
        // 源色がこれ未満（灰色寄り）なら無効。スポイト補正(HighlightSampleCorrector.MinSampleSat)も同じ値だが、
        // 別の機能の別の量なので結び付けていない(片方を調整して、もう片方が黙って動かないように)。
        internal const float HlBandMinSampleSat = 0.20f;
        internal const float HlBandMinSatFrac = 0.15f;  // 帯候補の彩度下限（源色相対）。白素材への流入を防ぐ

        /// <summary>
        /// ハイライト帯成長: matched core（本体）から「sample→白 直線上に乗った同色相の
        /// 明部画素」へ strength を空間連結で伸ばす。グローバル tolerance を上げずに
        /// 描き込みハイライトの薄い帯を full strength で拾い、ベタ塗り化・取りこぼしを防ぐ。
        ///
        /// 判定（元テクスチャと比較して「本体色が白く飛んだ画素」か）:
        ///   候補 = pV&gt;vFloor ∧ 同色相(hd&lt;hueCap) ∧ sample→白 軸からの残差&lt;eps
        ///          ∧ sS×MinSatFrac ≤ pS &lt; sS
        ///   vFloor は <see cref="HlBandVFloor"/>(基本は sV =「サンプルより明るい」。塗る選択では、サンプルに明るさの
        ///   余地が無いときだけ下げる)。
        /// 安全ゲート（俯瞰: 周囲の構造を見る）:
        ///   候補のうち core(strength≥THR) に 4 連結で到達できる画素のみ採用。
        ///   孤立した同系色の島（別パーツ・白素材）は core に触れないので入らない。
        /// 採用画素は strength=1 にし、後段のハイライト白寄せ合成で階調を保ったまま再着色する。
        /// </summary>
        private static void GrowHighlightBand(
            float* strength, Color32* originalPixels,
            PixelHsv hsv, ColorZone zone, int w, int h,
            CancellationToken ct = default, ColorPalette palette = null, bool relaxVFloor = false) {
            float* pixH = hsv.H, pixS = hsv.S, pixV = hsv.V; int* pixIdx = hsv.Index;
            float sH, sS, sV;
            FloatOps.RgbToHsv(zone.sampleColor, out sH, out sS, out sV);
            if (sS < HlBandMinSampleSat) {
                return;
            }

            float sR = zone.sampleColor.r, sG = zone.sampleColor.g, sB = zone.sampleColor.b;
            float dR = (float)(1f - sR), dG = (float)(1f - sG), dB = (float)(1f - sB);   // sample → 白 方向
            float dsq = (float)((float)((float)(dR * dR) + (float)(dG * dG)) + (float)(dB * dB));
            if (dsq < 1e-6f) {
                return;
            }

            float hueCap = ColorZone.HighlightHueCap(zone.tolerance);
            float satFloor = (float)(sS * HlBandMinSatFrac);
            float vFloor = HlBandVFloor(sV, relaxVFloor);

            int len = w * h;
            var hlbPo = CoreParallelism.Options(ct);
            // 候補判定は画素の色(と色から求めた HSV)だけで決まるので、色の表があれば色ごとに 1 回だけ
            // 判定して配る(同じ式に同じ入力を与えた結果なのでビット単位で同じ)。候補の色が 1 つも無ければ、
            // 帯は 1 画素も育たない(下の R == 0 と同じ)ので、全画素を見ずに抜ける。
            // 色ごとの判定(色の数の長さ)、候補、run ごとの印はプールから Rent(ゼロ初期化されない)し、
            // 早期 return / キャンセル例外を含む全経路で finally から Return する。
            bool* candByColor = null;
            int* pIdx = palette != null ? palette.Index : null;
            bool* candidate = null, touchesCore = null, reach = null;
            RunLabels runs = default;
            try {
                if (palette != null) {
                    bool* byColor = candByColor = s_boolPool.Rent(palette.Count);
                    var cols = palette.Colors;
                    float* qH = palette.H, qS = palette.S, qV = palette.V;
                    ForEachPaletteChunk(palette.Count, hlbPo, (k0, k1) => {
                        MarkHighlightBandCandidates(qH, qS, qV, cols, byColor, k0, k1,
                            sH, sS, vFloor, sR, sG, sB, dR, dG, dB, dsq, hueCap, satFloor);
                    });
                    if (new ReadOnlySpan<bool>(byColor, palette.Count).IndexOf(true) < 0) {
                        return;
                    }
                }
                // 画素ごとの候補の配列(全画素ぶん)は、色の表が無いときだけ作る。色の表があれば、下の run の列挙が
                // 色ごとの判定(byColor[pIdx[i]])を直接引く(画素ごとに写していた値と同じものを読むので、run は同じ)。
                bool* candLocal = null, byColorLocal = candByColor;
                if (byColorLocal == null) {
                    // 候補は下の判定が全画素に真偽を書く。
                    candidate = s_boolPool.Rent(len);
                    // 候補判定: 各画素は独立(他画素を参照しない)なので並列化する。candidate[] は
                    // 走査順に依存せず、書き込みは distinct index のため出力は逐次版とビット不変。
                    // 行並列(per-index デリゲートの 1670 万回呼び出しを避ける)。全画素に真偽を書くので、先に 0 で埋めない。
                    candLocal = candidate;
                    Parallel.For(0, h, hlbPo, y => {
                        int rowOff = y * w;
                        if (pixIdx == null) {
                            // 色の表が無い: H・S・V が画素の並びのまま入っているので、行をまとめて判定する
                            // (画素ごとに関数を呼ばない。式は MarkHighlightBandCandidates の 1 か所だけ)。
                            MarkHighlightBandCandidates(pixH, pixS, pixV, originalPixels, candLocal, rowOff, rowOff + w,
                                sH, sS, vFloor, sR, sG, sB, dR, dG, dB, dsq, hueCap, satFloor);
                            return;
                        }
                        // 画素 → 番号だけがあって色の表を渡されていないとき(今の呼び出しには無い)。
                        for (int x = 0; x < w; x++) {
                            int i = rowOff + x;
                            int slot = pixIdx[i];
                            candLocal[i] = IsHighlightBandCandidate(pixH[slot], pixS[slot], pixV[slot], originalPixels[i],
                                sH, sS, sV, sR, sG, sB, dR, dG, dB, dsq, hueCap, satFloor, relaxVFloor);
                        }
                    });
                }

                // core(strength ≥ HlBandCoreThreshold)から、core でない候補だけを 4 近傍で辿って届く画素を
                // strength=1 にする。core は全部が出発点なので、core を経由する道はその core から始まる道と
                // 同じ。よって届く集合は「core でない候補の 4 連結成分のうち、core に 4 近傍で接する成分」
                // そのもので、辿る順序に依存しない。行 run + union-find で成分を求め、core に接する成分を
                // 塗る(旧: core の全画素=数百万を種にした単一スレッドの幅優先探索)。集合は探索と同じなので
                // 出力はビット単位で同じ。core の判定は書き換える前の strength で行う(探索も同じ)。
                // 条件の形(!(s >= THR)、s < 1 のときだけ 1 にする)も探索と同じにしてある。
                // run = 行の中で、core でない候補の画素が並ぶ区間(手順は RunLabeler。根は確定済みで読むだけ)。
                // 候補の引き方(色の表か画素ごとの配列か)だけが違う 2 つの列挙。画素ごとに分岐しないよう、関数ごと分ける。
                RowRunScanner scan;
                if (byColorLocal != null) {
                    scan = (y, ox0, ox1) => {
                        int rb = y * w, n = 0, x = 0;
                        while (x < w) {
                            int i = rb + x;
                            if (!byColorLocal[pIdx[i]] || strength[i] >= HlBandCoreThreshold) { x++; continue; }
                            int s0 = x;
                            while (x < w && byColorLocal[pIdx[rb + x]] && !(strength[rb + x] >= HlBandCoreThreshold)) {
                                x++;
                            }
                            if (ox0 != null) { ox0[n] = s0; ox1[n] = x - 1; }
                            n++;
                        }
                        return n;
                    };
                } else {
                    scan = (y, ox0, ox1) => {
                        int rb = y * w, n = 0, x = 0;
                        while (x < w) {
                            int i = rb + x;
                            if (!candLocal[i] || strength[i] >= HlBandCoreThreshold) { x++; continue; }
                            int s0 = x;
                            while (x < w && candLocal[rb + x] && !(strength[rb + x] >= HlBandCoreThreshold)) {
                                x++;
                            }
                            if (ox0 != null) { ox0[n] = s0; ox1[n] = x - 1; }
                            n++;
                        }
                        return n;
                    };
                }
                runs = RunLabeler.Label(h, scan, hlbPo, ct);
                int R = runs.Count;
                if (R == 0) {
                    return;
                }
                int[] rowOff = runs.RowStart;
                int* rx0 = runs.X0, rx1 = runs.X1, par = runs.Root;
                bool* touches = touchesCore = s_boolPool.Rent(R);   // 下のループが全 run に書く
                Parallel.For(0, h, hlbPo, y => {
                    int rb = y * w;
                    for (int k = rowOff[y]; k < rowOff[y + 1]; k++) {
                        int s0 = rx0[k], s1 = rx1[k];
                        // この run が core に 4 近傍で接するか(左右の隣、上下の行の同じ x 範囲)。
                        bool t = (s0 > 0 && strength[rb + s0 - 1] >= HlBandCoreThreshold)
                              || (s1 < w - 1 && strength[rb + s1 + 1] >= HlBandCoreThreshold);
                        if (!t && y > 0) {
                            int ub = rb - w;
                            for (int xx = s0; xx <= s1; xx++) {
                                if (strength[ub + xx] >= HlBandCoreThreshold) { t = true; break; }
                            }
                        }
                        if (!t && y < h - 1) {
                            int db = rb + w;
                            for (int xx = s0; xx <= s1; xx++) {
                                if (strength[db + xx] >= HlBandCoreThreshold) { t = true; break; }
                            }
                        }
                        touches[k] = t;
                    }
                });
                // core に接する run の根に印を付ける。
                bool* reached = reach = s_boolPool.Rent(R);
                ClearWork(reached, 0, R);
                for (int r = 0; r < R; r++) {
                    if (touches[r]) {
                        reached[par[r]] = true;
                    }
                }
                Parallel.For(0, h, hlbPo, y => {
                    int rb = y * w;
                    for (int k = rowOff[y]; k < rowOff[y + 1]; k++) {
                        if (!reached[par[k]]) {
                            continue;
                        }
                        for (int x = rx0[k]; x <= rx1[k]; x++) {
                            if (strength[rb + x] < 1f) {
                                strength[rb + x] = 1f;
                            }
                        }
                    }
                });
            } finally {
                runs.Dispose();
                if (reach != null) {
                    s_boolPool.Return(reach);
                }
                if (touchesCore != null) {
                    s_boolPool.Return(touchesCore);
                }
                if (candidate != null) {
                    s_boolPool.Return(candidate);
                }
                if (candByColor != null) {
                    s_boolPool.Return(candByColor);
                }
            }
        }

        /// <summary>
        /// 帯成長の候補判定を、並んだ色 [j0, j1) にまとめて行う(dst[j] に真偽を書く)。**式はここだけ**に置く。
        /// 色の表があれば色の並び(表の H・S・V・色)に、無ければ画素の並び(画素ごとの H・S・V・元の画素)に、同じ関数を当てる。
        /// 範囲で受けるのは、画素ごとに関数を呼ばないため(エディタの既定の最適化では関数がインライン化されず、色の表の無い
        /// 画像で 1,670 万回の呼び出しになる。2026-11-13 まで、そのために画素のループへ同じ式を写していた)。
        /// 色の表あり・なしの出力の一致は scripts/golden/test_palette_parity.py が確かめる。
        /// vFloor は明るさの下限(<see cref="HlBandVFloor"/> の値。これより明るい画素だけが候補)。
        /// </summary>
        private static void MarkHighlightBandCandidates(float* pH, float* pS, float* pV, Color32* color, bool* dst,
            int j0, int j1,
            float sH, float sS, float vFloor, float sR, float sG, float sB,
            float dR, float dG, float dB, float dsq, float hueCap, float satFloor) {
            for (int j = j0; j < j1; j++) {
                dst[j] = false;
                if (pV[j] <= vFloor) {
                    continue;
                }
                float s = pS[j];
                if (!(s < sS && s >= satFloor)) {
                    continue;
                }
                float hd = Mathf.Abs((float)(pH[j] - sH));
                if (hd > 0.5f) {
                    hd = (float)(1f - hd);
                }
                if (!(hd < hueCap)) {
                    continue;
                }
                Color32 op = color[j];
                float pr = (float)(op.r / 255f), pg = (float)(op.g / 255f), pb = (float)(op.b / 255f);
                float ox = (float)(pr - sR), oy = (float)(pg - sG), oz = (float)(pb - sB);
                float wv = (float)((float)((float)((float)(ox * dR) + (float)(oy * dG)) + (float)(oz * dB)) / dsq);
                if (wv < 0f) {
                    wv = 0f;
                } else if (wv > 1f) {
                    wv = 1f;
                }
                float rr = (float)(pr - (float)(sR + (float)(wv * dR)));
                float rg = (float)(pg - (float)(sG + (float)(wv * dG)));
                float rb = (float)(pb - (float)(sB + (float)(wv * dB)));
                dst[j] = (float)((float)((float)(rr * rr) + (float)(rg * rg)) + (float)(rb * rb)) < HlBandAxisEps * HlBandAxisEps;
            }
        }

        /// <summary>
        /// 帯成長の候補判定の 1 色版(<see cref="MarkHighlightBandCandidates"/> を 1 個の範囲で呼ぶだけ。式は持たない)。
        /// 自動調整の閉ループ検証(ZoneAutoTuner.VerifyHighlightRecoveryGrowth)が格子のセルごとに呼ぶ。
        /// relaxVFloor の意味は <see cref="HlBandVFloor"/>。
        /// </summary>
        internal static bool IsHighlightBandCandidate(float pH, float pS, float pV, Color32 op,
            float sH, float sS, float sV, float sR, float sG, float sB,
            float dR, float dG, float dB, float dsq, float hueCap, float satFloor, bool relaxVFloor = false) {
            bool result;
            MarkHighlightBandCandidates(&pH, &pS, &pV, &op, &result, 0, 1,
                sH, sS, HlBandVFloor(sV, relaxVFloor), sR, sG, sB, dR, dG, dB, dsq, hueCap, satFloor);
            return result;
        }

        /// <summary>
        /// 帯成長の候補の明るさ(V)の下限。基本は sV(=「サンプルより明るい」)。
        ///
        /// サンプルの V が上限に近いと、この条件は役目を果たせない。V は RGB の最大の成分なので、鮮やかな色
        /// (成分のどれかが 255 = sV 1.0)では白へ向かっても V が変わらず、「サンプルより明るい」画素が 1 つも無い
        /// (帯成長が一度も動かない)。sV が 1.0 のすぐ下(自動調整が平均でサンプルを作ると 0.998 など)でも、8 bit の
        /// 1〜数段の差だけで候補かどうかが決まり、サンプルより数段暗いだけの淡い縁取りが芯の隣に塗り残される。
        ///
        /// relax が真のときは、下限を「sV と 1 − <see cref="HlBandAxisEps"/> の小さい方」にする。明るさの余地(1 − sV)が
        /// 軸の許容より狭いサンプルでだけ、足りない分を下へ広げる形で、余地が軸の許容以上あるサンプルでは sV のまま
        /// (今までと同じ)。幅に軸の許容と同じ量を使うので、新しい定数は無い。サンプルより暗い側へ許容を広げる働きは
        /// 持たせない(V の条件を外す形は、暗い別の部品へ広がったので採らなかった)。
        ///
        /// 真にするのは塗る選択(<see cref="SelectionMatch.Paint"/>)と、その広がりを数える自動調整の検証だけ。
        /// 漏れの塊を探す探り針(Probe・ProbeWide)は sV のまま: 探り針まで広げると、漏れの確かめが外していた淡い別の部品を
        /// 外さなくなる例があった。探り針が外した部品には、塗る選択の帯成長も入らない(除外は成長の後に掛け直す)。
        /// </summary>
        internal static float HlBandVFloor(float sV, bool relax) {
            return relax ? Mathf.Min(sV, 1f - HlBandAxisEps) : sV;
        }

        // ─────────────────── 閉領域ハイライト復帰(有彩サンプル専用) ───────────────────
        //
        // 【解決する問題】描き込みのハイライト芯は「地色より明るく・脱彩し・色相が回る」(実測: 青紫の
        // スニーカー(色相 245°)の芯が水色 215°、S 0.45、V 0.97)。既存のハイライト経路は色相帯を
        // hlHueCap(= max(0.05, tol×0.3) ≈ 18°)に絞り、帯成長は sample→白 軸からの残差で判定する
        // ため、色相が 30〜40° 回った芯は原理的に届かず、赤く塗った靴の真ん中に青い楕円が残る。
        // 色相帯を広げるだけでは「サンプルより明るい同色相の隣接素材」(肌など)を巻き込む
        // (ZoneAutoTuner.Verify の成長テストが守っている失敗)。
        //
        // 【アプローチ】色だけでは決まらないので空間構造で決める。ハイライト芯は必ず本体の
        // 内側にある: 選択に囲まれた閉領域(画像端から未選択画素を辿って届かない)で、しかも
        // **その周囲(グロー)が本体の典型明度より明るい** ときだけ、色相帯を ForgivenessHueGate
        // (同色相とみなす免除ゲート)まで広げて芯を戻す。RecoverEnclosedNeutral(グレーモードの中性
        // ツヤ復帰)と同じ「閉領域」の空間条件に、明部の文脈条件を足したもの。
        // GT スクリーニング(2026-09-01、14 被写体 × 3 クリック = 42 ケース、dev_safe の p25/p50/p95
        // 出力): 正解回収 3.2k〜5.5k px/位置(sneakers の芯 3 島すべて、skirt の星雲光)、誤回収は
        // 流出済み選択(precision 0.37)の内側の 148 px のみ。
        //
        // 【落とすもの(実測で確認した偽陽性)】
        //   ・平坦な地色に囲まれた淡色の模様(赤帯の中の淡黄ダイヤ): 周囲が本体の典型明度そのもの
        //     でグローが無い → リング明度ゲートで落ちる。色だけ(明るい・脱彩・色相差 30°)では
        //     本物の芯と区別できない。
        //   ・囲まれた白/灰の装飾(ロゴ・目の白目・金具): 中央値 S が彩度床未満 → 色相が信用できない
        //     ので対象外(白ツヤは既存の highlightRecovery / 穴埋めの担当)。
        //   ・微小成分: 穴埋め(holeFillPasses)の守備範囲かつ中央値統計が不安定 → 最小画素数で除外。
        //   ・大きな閉領域(囲まれた別パネル): 選択量比の上限で除外(ハイライト芯は本体の数%)。
        // 統計はすべて成分の中央値と「成分から 2〜4px 外側の選択画素」の平均で取る。1px 隣接帯は
        // AA 混色で成分自身の色に引っ張られる(実測: 淡黄ダイヤの隣接リング V 0.95 に対し 2〜4px
        // 外側は 0.87=地色)ため使わない。判定は色量の比と連結性のみで、特定色・座標に依存しない。
        //
        // 連結性は大域演算なので画像全体で解く(画像の一部だけで呼ぶと、切り口に接した閉領域を開領域と誤判定する)。
        internal const int EnclosedHlMinPixels = 64;    // 成分の最小不透明画素数(8×8 相当。これ未満は穴埋めの守備範囲)
        internal const float EnclosedHlMaxSelFrac = 0.05f; // 成分の最大画素数(選択画素数比)。芯は本体の数%
        internal const float EnclosedHlSatFrac = 0.60f; // 芯の中央値 S < min(サンプル S, リング S) × これ(脱彩の定義。ZoneAutoTuner.EvSheenSatFrac と同値)
        internal const int EnclosedHlRingRadius = 4;     // リング = 成分境界から Chebyshev 距離 2..この値 の選択画素

        /// <summary>
        /// 選択に囲まれた「色相の回った有彩ハイライト芯」を空間条件で復帰させる(有彩サンプル専用)。
        /// 復帰した画素は strength=1。matchConf は触らない: 連結成分アンカリングは「コア(matchConf>0)を
        /// 含む成分」を残すので、復帰画素をコアにすると芯を囲む選択が流出成分だった場合にそれごと
        /// 錨止めしてしまう。芯の採否は囲んでいる成分の採否に従わせる(同じ連結成分なので一緒に残る/落ちる)。
        /// 戻り値は復帰画素数。
        /// </summary>
        private static int RecoverEnclosedHighlight(
            float* strength, Color32* pixels,
            PixelHsv hsv, ColorZone zone, int w, int h, EnclosedWork work,
            CancellationToken ct = default) {
            float* pixH = hsv.H, pixS = hsv.S, pixV = hsv.V; int* pixIdx = hsv.Index;
            FloatOps.RgbToHsv(zone.sampleColor, out float sH, out float sS, out _);
            if (sS < HlBandMinSampleSat) {
                return 0;   // 灰色寄りのサンプルでは色相が信用できない(帯成長と同じ床)
            }
            // 彩度床: 色相が完全に信用できる彩度(chromaConfidence が 1 に達する chromaThreshold+0.10)と
            // 帯成長の相対床の大きい方。上限はサンプル比の脱彩。窓が空なら対象外。
            float satFloor = Mathf.Max((float)(sS * HlBandMinSatFrac), (float)(zone.chromaThreshold + ColorZone.ChromaConfidenceSpan));
            float satCap = (float)(sS * EnclosedHlSatFrac);
            if (satFloor >= satCap) {
                return 0;
            }

            const float matchThr = ColorZone.MatchStrengthFloor;
            const float hueGate = ColorZone.ForgivenessHueGate;
            var po = CoreParallelism.Options(ct);

            // 1) 前提チェック: 候補色(未選択・不透明・同色相帯・脱彩した有彩)の画素が無ければ何もしない。
            //    同時に選択画素(不透明)の V ヒストグラムを取り、本体の典型明度(中央値)を得る。
            var vHist = new int[256];
            int selCount = 0;
            bool anyCand = false;
            var mergeGate = new object();
            // 全画素が不透明(α ≥ OpaqueAlphaMin)と分かっていれば(hsv.AllOpaque)、下の `α < OpaqueAlphaMin` はどの画素でも
            // 偽なので α を読まない(判定の結果は同じ)。
            bool allOpaque = hsv.AllOpaque;
            Parallel.For(0, h, po,
                () => (hist: new int[256], sel: 0, cand: false),
                (y, _, local) => {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        int i = rowOff + x;
                        if (!allOpaque && pixels[i].a < OpaqueAlphaMin) {
                            continue;
                        }
                        if (strength[i] > matchThr) {
                            local.hist[Mathf.Clamp((int)(float)(pixV[HsvSlot(pixIdx, i)] * 256f), 0, 255)]++;
                            local.sel++;
                            continue;
                        }
                        if (local.cand) {
                            continue;
                        }
                        float pS = pixS[HsvSlot(pixIdx, i)];
                        if (pS < satFloor || pS >= satCap) {
                            continue;
                        }
                        float hd = Mathf.Abs((float)(pixH[HsvSlot(pixIdx, i)] - sH));
                        if (hd > 0.5f) {
                            hd = (float)(1f - hd);
                        }
                        if (hd < hueGate) {
                            local.cand = true;
                        }
                    }
                    return local;
                },
                local => {
                    lock (mergeGate) {
                        for (int b = 0; b < 256; b++) {
                            vHist[b] += local.hist[b];
                        }
                        selCount += local.sel;
                        anyCand |= local.cand;
                    }
                });
            if (!anyCand || selCount == 0) {
                return 0;
            }
            int maxPixels = (int)(float)(selCount * EnclosedHlMaxSelFrac);
            if (maxPixels < EnclosedHlMinPixels) {
                return 0;
            }
            // グロー閾値: 本体の典型明度(選択の中央値 V)から、明部免除の立ち上がり(ヘッドルーム比)だけ明るい。
            float medSelV = HistogramMedian(vHist, selCount, 256f);
            float glowThr = (float)(medSelV + (float)((float)(1f - medSelV) * ColorZone.HighlightValueHeadroomFrac));
            if (glowThr >= 1f) {
                return 0;
            }

            // 閉領域(未選択の通路のうち画像端から届かない所)の連結成分を、最初の画素のラスタ順に並べる(不透明画素の数つき)。
            // 大きさの条件で落ちる成分は辿らない。残る成分は、旧実装(ラスタ順に走査して見つけるたびに辿る)と同じ最初の画素から
            // 同じ順で辿るので、キューの並び(リングの和の順)も同じ。ラベルは後の RecoverEnclosedNearWhite の 1 回目と共有する
            // (EnclosedWork)。
            work.LabelUnselected(strength, pixels, w, h, ct);
            bool* free = work.Free, open = work.Open;
            int* stamp = work.Stamp, queue = work.Queue;
            var enc = work.Enc;
            int idBase = work.TakeIds(enc.Count);
            int recovered = 0;
            try {
                var hS = new int[256];
                var hHd = new int[256];   // 色相距離 0..0.5 を 256 bin
                for (int e = 0; e < enc.Count; e++) {
                    {
                        int nOpaque = enc.Opaque[e];
                        if (nOpaque < EnclosedHlMinPixels || nOpaque > maxPixels) {
                            continue;
                        }
                        ct.ThrowIfCancellationRequested();

                        // 2) 閉領域成分を 4 近傍 flood で集める(free ∧ !open)。
                        int compId = idBase + e + 1;
                        int qTail = FloodEnclosed(enc.Seed[e], compId, free, open, stamp, queue, w, h);

                        // 3) 成分の色ゲート(中央値): 同色相帯・脱彩した有彩。ヒストグラムは大きさの条件を
                        //    通った成分でだけ作る(1px の穴など、ほとんどの成分はここまで来ない)。
                        Array.Clear(hS, 0, 256); Array.Clear(hHd, 0, 256);
                        for (int k = 0; k < qTail; k++) {
                            int packed = queue[k];
                            int i = (packed >> 16) * w + (packed & 0xFFFF);
                            if (pixels[i].a < OpaqueAlphaMin) {
                                continue;
                            }
                            hS[Mathf.Clamp((int)(float)(pixS[HsvSlot(pixIdx, i)] * 256f), 0, 255)]++;
                            float hd = Mathf.Abs((float)(pixH[HsvSlot(pixIdx, i)] - sH));
                            if (hd > 0.5f) {
                                hd = (float)(1f - hd);
                            }
                            hHd[Mathf.Clamp((int)(float)(hd * 512f), 0, 255)]++;
                        }
                        float medHd = HistogramMedian(hHd, nOpaque, 512f);
                        if (medHd >= hueGate) {
                            continue;
                        }
                        float medS = HistogramMedian(hS, nOpaque, 256f);
                        if (medS < satFloor || medS >= satCap) {
                            continue;
                        }

                        // 4) リング(成分境界から Chebyshev 距離 2..R の選択画素)の平均 V/S。
                        //    成分に 8 隣接する画素(距離 1 = AA 混色帯)は除く。
                        SumRing(queue, qTail, compId, stamp, strength, pixels, pixV, pixS, pixIdx, w, h, false,
                            out double sumV, out double sumS, out int ringN, out _, out _);
                        if (ringN == 0) {
                            continue;
                        }
                        float ringV = (float)(sumV / ringN), ringS = (float)(sumS / ringN);
                        // 5) 文脈ゲート: 周囲がグロー(本体の典型明度より明るい)で、芯はその周囲よりも脱彩している。
                        if (ringV <= glowThr) {
                            continue;
                        }
                        if (medS >= (float)(Mathf.Min(sS, ringS) * EnclosedHlSatFrac)) {
                            continue;
                        }

                        // 6) 復帰: 成分の不透明画素を full strength へ。
                        for (int k = 0; k < qTail; k++) {
                            int packed = queue[k];
                            int i = (packed >> 16) * w + (packed & 0xFFFF);
                            if (pixels[i].a < OpaqueAlphaMin) {
                                continue;
                            }
                            strength[i] = 1f;
                            recovered++;
                        }
                    }
                }
            } finally {
                if (recovered > 0) {
                    work.InvalidateLabel();   // 通路(未選択)が変わった
                }
            }
            return recovered;
        }

        /// <summary>
        /// 白へ抜ける淡いグラデーションの途中で選択が切れた所を空間条件で塞ぐ(色のはっきりしたサンプル専用)。明部免除は彩度
        /// ChromaGateActivateSat 未満の画素と、サンプルより暗い画素に効かないので、地色から白へなめらかに抜ける布では、ほぼ白の
        /// 所が元の色味のまま選択から落ち、周りだけ塗られて境目で色相が反転し、変換前には無かった白い穴や輪郭に見える。
        /// ほぼ白は余白の白と色では分けられない(許容を広げると余白まで塗る)ので、空間で分ける。2 回に分けて戻す:
        /// <list type="number">
        /// <item>選択に囲まれた閉領域(<see cref="RecoverEnclosedNeutral"/> と同じ)。純白の芯を含む穴や、周りより淡い筋。</item>
        /// <item>色味の残ったほぼ白のかたまりで、選択と純白に挟まれて画像の端に届かないもの。純白の余白へ開いた布の、白へ
        ///   抜ける途中。純白は戻さないので白のまま。余白にまで色むらがある画像は端に届くので戻らない。塗り先が穏やかな
        ///   ときだけ(<see cref="NearWhiteRecolorIsGentle"/>)。</item>
        /// </list>
        /// どちらも、布の中の白い装飾(ロゴ・白目・暗い布の窓)は戻さない: 成分から 2〜4px 外側の選択画素が明るく、サンプルより
        /// 十分に脱彩していて(周りも白へ抜けている途中で)、成分がそれより淡く、同じ色相のときだけ戻す。戻した所は周りと同じ扱いで
        /// 塗られる(暗い塗り先では純白も明るさの上限まで下がる)。matchConf は触らない(<see cref="RecoverEnclosedHighlight"/> と
        /// 同じ理由)。戻り値は戻した画素数。
        /// </summary>
        private static int RecoverEnclosedNearWhite(
            float* strength, Color32* pixels,
            PixelHsv hsv, ColorZone zone, int w, int h, EnclosedWork work,
            CancellationToken ct = default) {
            float* pixS = hsv.S, pixV = hsv.V; int* pixIdx = hsv.Index;
            if (!EnclosedNearWhiteMayRun(zone)) {
                return 0;
            }
            FloatOps.RgbToHsv(zone.sampleColor, out _, out float sS, out _);
            float ringSatMax = (float)(sS * EnclosedHlSatFrac);

            var po = CoreParallelism.Options(ct);

            // 前提: 色味のわずかに残った未選択の明るい画素(これが無ければ穴の輪郭は出ない)。選択画素の数も取る。
            int selCount = 0, anyCand = 0;
            // 全画素が不透明(α ≥ OpaqueAlphaMin)と分かっていれば(hsv.AllOpaque)、下の `α < OpaqueAlphaMin` はどの画素でも
            // 偽なので α を読まない(判定の結果は同じ)。
            bool allOpaque = hsv.AllOpaque;
            Parallel.For(0, h, po, () => 0, (y, _, sel) => {
                int rowOff = y * w;
                bool cand = false;
                for (int x = 0; x < w; x++) {
                    int i = rowOff + x;
                    if (!allOpaque && pixels[i].a < OpaqueAlphaMin) {
                        continue;
                    }
                    if (strength[i] > ColorZone.MatchStrengthFloor) { sel++; continue; }
                    if (cand) {
                        continue;
                    }
                    float pS = pixS[HsvSlot(pixIdx, i)];
                    if (pS > 0f && pS < ringSatMax && pixV[HsvSlot(pixIdx, i)] >= ColorZone.HighlightValueMin) {
                        cand = true;
                    }
                }
                // 共有の印は行ごとに 1 回だけ書く(候補の画素ごとに書くと全コアで同じキャッシュ行を取り合う)。
                if (cand) {
                    Volatile.Write(ref anyCand, 1);
                }
                return sel;
            }, sel => Interlocked.Add(ref selCount, sel));
            if (anyCand == 0 || selCount == 0) {
                return 0;
            }
            int maxPixels = (int)(float)(selCount * EnclosedHlMaxSelFrac);
            if (maxPixels < EnclosedHlMinPixels) {
                return 0;
            }

            // 1 回目で戻した所は、2 回目では選択として周りの判定に使う。
            int recovered = RecoverNearWhitePass(false, strength, pixels, hsv, zone, w, h, maxPixels, ringSatMax, work, ct);
            if (NearWhiteRecolorIsGentle(zone)) {
                recovered += RecoverNearWhitePass(true, strength, pixels, hsv, zone, w, h, maxPixels, ringSatMax, work, ct);
            }
            return recovered;
        }

        /// <summary>
        /// 閉領域の復帰(<see cref="RecoverEnclosedHighlight"/>・<see cref="RecoverEnclosedNearWhite"/>)が共有する作業配列と、
        /// 閉領域のラベル。選択の段の 1 回の中だけ生きる(RunSelection が持ち、終わりに返す)。
        /// ハイライトの復帰が何も戻さなかったときは、白い穴の復帰の 1 回目の通路(未選択)が同じなので、初期化とラベリングを
        /// やり直さずにそのまま使う(点検 D1)。成分の番号は呼び出しをまたいで重ねない(<see cref="TakeIds"/>)ので、stamp は
        /// 借りたときに 1 回だけ 0 にすればよく、前の呼び出しが書いた印(±番号)を今の成分の印と読み違えない。
        /// </summary>
        private sealed class EnclosedWork : IDisposable {
            private readonly int _len;
            internal bool* Free;    // 探索の通路
            internal bool* Open;    // 画像端から到達できた通路の画素(ラベリングだけが書く)
            internal int* Stamp;    // +id=その成分の画素, -id=その成分のリング判定済み
            internal int* Queue;    // 成分 flood のキュー(パック座標 (y<<16)|x)
            internal EnclosedComponents Enc;
            private bool _unselectedLabel;   // Free/Open/Enc が「未選択が通路」のラベルで、その後 strength が変わっていない
            private int _nextId;

            internal EnclosedWork(int len) {
                _len = len;
            }

            /// <summary>通路を「未選択(strength ≤ MatchStrengthFloor)」にしてラベルを付ける。前のラベルが同じ通路のまま使えるなら何もしない。</summary>
            internal void LabelUnselected(float* strength, Color32* pixels, int w, int h, CancellationToken ct) {
                if (_unselectedLabel) {
                    return;
                }
                EnsureBuffers(w, h, ct);
                bool* free = Free, open = Open;
                Parallel.For(0, h, CoreParallelism.Options(ct), y => {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        int i = rowOff + x;
                        free[i] = strength[i] <= ColorZone.MatchStrengthFloor;
                        open[i] = false;
                    }
                });
                Relabel(pixels, w, h, ct);
                _unselectedLabel = true;
            }

            /// <summary>呼び手が Free を埋めた(Open も false にした)あとでラベルを付ける。未選択のラベルは無効になる。</summary>
            internal void LabelCustom(Color32* pixels, int w, int h, CancellationToken ct) {
                _unselectedLabel = false;
                Relabel(pixels, w, h, ct);
            }

            internal void EnsureBuffers(int w, int h, CancellationToken ct) {
                if (Free != null) {
                    return;
                }
                Free = s_boolPool.Rent(_len);
                Open = s_boolPool.Rent(_len);
                Stamp = s_intPool.Rent(_len);
                Queue = s_intPool.Rent(_len);
                int* stamp = Stamp;
                Parallel.For(0, h, CoreParallelism.Options(ct), y => {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        stamp[rowOff + x] = 0;
                    }
                });
            }

            private void Relabel(Color32* pixels, int w, int h, CancellationToken ct) {
                Enc.Dispose();
                Enc = default;
                Enc = LabelFreeComponents(Free, Open, pixels, w, h, ct);
            }

            /// <summary>strength を書き換えた(通路が変わった)。</summary>
            internal void InvalidateLabel() {
                _unselectedLabel = false;
            }

            /// <summary>count 個の成分の番号の始まり(番号は戻り値 + 1 〜 戻り値 + count)。</summary>
            internal int TakeIds(int count) {
                int b = _nextId;
                _nextId += count;
                return b;
            }

            public void Dispose() {
                Enc.Dispose();
                if (Queue != null) { s_intPool.Return(Queue); Queue = null; }
                if (Stamp != null) { s_intPool.Return(Stamp); Stamp = null; }
                if (Open != null) { s_boolPool.Return(Open); Open = null; }
                if (Free != null) { s_boolPool.Return(Free); Free = null; }
            }
        }

        /// <summary>
        /// <see cref="RecoverEnclosedNearWhite"/> が選択を変えうるか(画素に依らない、ゾーンの設定だけで決まる条件)。呼ぶ側の
        /// 条件(色で選ぶゾーン・ハイライト補助)と、中の早抜け(色相を全面的に信用するサンプルだけ。それ以外の白に近い
        /// サンプルは明部免除が純白にも効く)をまとめたもの。偽なら 2 回目を行うか(<see cref="NearWhiteRecolorIsGentle"/>)は
        /// 選択に効かないので、選択キャッシュの鍵(BuildSelectionKey)もここを通して、そのときは塗り先の色を鍵に映さない
        /// (塗り先の色を動かして境目をまたぐたびに選択を計算し直していた)。呼ぶ側・中の早抜け・鍵の 3 つが同じ条件を
        /// 見るよう、ここ以外に書かない(ずれると、古い選択を使い回す)。
        /// </summary>
        private static bool EnclosedNearWhiteMayRun(ColorZone zone) {
            if (zone.mode != SelectionMode.ColorPick || !zone.highlightRecovery) {
                return false;
            }
            FloatOps.RgbToHsv(zone.sampleColor, out _, out float sS, out _);
            // 以前の早抜け(sS < しきい なら戻さない)の否定の形のまま(NaN のときも同じ側に倒れる)。
            return !(sS < (float)(zone.chromaThreshold + ColorZone.ChromaConfidenceSpan));
        }

        // 塗り先の彩度がサンプルのこの倍までなら、ほぼ白(色味の OkLab の彩度 0.006 程度)の変化は見て分からない大きさに収まる。
        private const float EnclosedNearWhiteMaxChromaGain = 2f;
        // 模様保持で下がるほぼ白の明るさ(OkLab)の上限。見分けられる色差 0.02 の半分。
        private const float EnclosedNearWhiteMaxLightnessDrop = 0.01f;

        /// <summary>
        /// RecoverEnclosedNearWhite の 2 回目を行うか。2 回目は純白を戻さないので、ほぼ白の仕上がりと純白の差がそのまま
        /// 境目になる。暗い塗り先ではほぼ白が明るさの上限まで下がり、鮮やかな塗り先や彩度の低いサンプルでは色が乗り、模様保持を
        /// 下げると暗くなって、硬い縁が出る。
        /// 塗り先の色で選択が変わるので、選択キャッシュの鍵に入れる(BuildSelectionKey。<see cref="EnclosedNearWhiteMayRun"/> が
        /// 真のときだけ。偽なら 2 回目は走らない)。
        /// </summary>
        private static bool NearWhiteRecolorIsGentle(ColorZone zone) {
            OkLab.RgbToOklab(zone.sampleColor.r, zone.sampleColor.g, zone.sampleColor.b, out _, out float sa, out float sb);
            OkLab.RgbToOklab(zone.targetColor.r, zone.targetColor.g, zone.targetColor.b, out float tL, out float ta, out float tb);
            if ((float)(tL * HighlightLMult) < 1f) {
                return false;
            }
            // 彩度の低いサンプル(ComputeAchromaWeight が無彩寄りと見るもの)は、ほぼ白にも色が乗りやすい。
            if ((float)((float)(sa * sa) + (float)(sb * sb)) < AchromaSampleC * AchromaSampleC) {
                return false;
            }
            // 模様保持(valueBlend)を下げると、明るさが塗り先の明るさへ寄って、ほぼ白も暗くなる。
            if ((float)((float)(1f - zone.valueBlend) * (float)(1f - tL)) > EnclosedNearWhiteMaxLightnessDrop) {
                return false;
            }
            return (float)((float)(ta * ta) + (float)(tb * tb)) <= (float)((float)((float)((float)(sa * sa) + (float)(sb * sb)) * EnclosedNearWhiteMaxChromaGain) * EnclosedNearWhiteMaxChromaGain);
        }

        // RecoverEnclosedNearWhite の採否: 成分の境界の画素 1 つあたりの、周りの密な選択の画素の数の下限。リングの幅は 3 画素なので、
        // 全周が接すると約 3、片側が選択で反対側が純白(白へ抜ける途中)だと約 1.5 になる。
        private const float EnclosedNearWhiteSolidPerBoundary = 1.25f;
        // サンプルと同じ明るさとみなす幅(8bit の 2 段。明度のヒストグラムのビンの中心とサンプルの丸めの分)。
        private const float EnclosedNearWhiteSameValue = 2f / 255f;

        // (x,y) の窓(半径 EnclosedHlRingRadius)に未選択の画素が実質無いか。デコンタミが「選択の内部」と見て固める条件
        // (DecontamInteriorBgFrac)と同じなので、弱い選択でも実際に塗られる画素かを選択の段で見分けられる。調べている
        // 成分は戻せば選択になるので数えない(数えると、まっすぐな境目のそばは密と判定されない)。
        private static bool IsSolidSelected(float* strength, int* stamp, int compId, int x, int y, int w, int h) {
            int side = 2 * EnclosedHlRingRadius + 1;
            float limit = Mathf.Max(1f, (float)(side * side * DecontamInteriorBgFrac));
            int yLo = Mathf.Max(0, y - EnclosedHlRingRadius), yHi = Mathf.Min(h - 1, y + EnclosedHlRingRadius);
            int xLo = Mathf.Max(0, x - EnclosedHlRingRadius), xHi = Mathf.Min(w - 1, x + EnclosedHlRingRadius);
            int unselected = 0;
            for (int yy = yLo; yy <= yHi; yy++) {
                int row = yy * w;
                for (int xx = xLo; xx <= xHi; xx++) {
                    if (strength[row + xx] <= ColorZone.MatchStrengthFloor && stamp[row + xx] != compId && ++unselected >= limit) {
                        return false;
                    }
                }
            }
            return true;
        }

        // RecoverEnclosedNearWhite の 1 回分。tintedOnly = false なら未選択の画素すべてが通路(閉領域)、true なら色味の残った
        // ほぼ白の未選択の画素だけが通路(純白と選択が壁)。
        private static int RecoverNearWhitePass(bool tintedOnly,
            float* strength, Color32* pixels, PixelHsv hsv, ColorZone zone, int w, int h,
            int maxPixels, float ringSatMax, EnclosedWork work, CancellationToken ct) {
            float* pixH = hsv.H, pixS = hsv.S, pixV = hsv.V; int* pixIdx = hsv.Index;
            FloatOps.RgbToHsv(zone.sampleColor, out float sH, out _, out float sV);
            // 閉領域の成分を最初の画素のラスタ順に並べ、大きさで落ちる成分は辿らない(RecoverEnclosedHighlight と同じ)。
            // 1 回目の通路(未選択)はハイライトの復帰と同じなので、その後 strength が変わっていなければラベルをそのまま使う。
            if (!tintedOnly) {
                work.LabelUnselected(strength, pixels, w, h, ct);
            } else {
                work.EnsureBuffers(w, h, ct);
                bool* freeW = work.Free, openW = work.Open;
                Parallel.For(0, h, CoreParallelism.Options(ct), y => {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        int i = rowOff + x;
                        bool passage = strength[i] <= ColorZone.MatchStrengthFloor;
                        if (passage) {
                            float pS = pixS[HsvSlot(pixIdx, i)];
                            passage = pS > 0f && pS < ColorZone.ChromaGateActivateSat
                                      && pixV[HsvSlot(pixIdx, i)] >= ColorZone.HighlightValueMin;
                        }
                        freeW[i] = passage;
                        openW[i] = false;
                    }
                });
                work.LabelCustom(pixels, w, h, ct);
            }
            bool* free = work.Free, open = work.Open;
            int* stamp = work.Stamp, queue = work.Queue;
            var enc = work.Enc;
            int idBase = work.TakeIds(enc.Count);

            var hS = new int[256];
            var hV = new int[256];
            var hHd = new int[256];   // 色味のある画素の色相距離 0..0.5(ビンの幅は hS と同じ)
            int recovered = 0;
            for (int e = 0; e < enc.Count; e++) {
                {
                    int nOpaque = enc.Opaque[e];
                    // 大きさの上限は閉領域だけ(囲まれた別の部品)。2 回目は周りの接し方で絞れていて、1 つの部品だけを塗るときは
                    // ほぼ白の帯が選択の数 % を超える。
                    if (nOpaque < EnclosedHlMinPixels || (!tintedOnly && nOpaque > maxPixels)) {
                        continue;
                    }
                    ct.ThrowIfCancellationRequested();

                    // 成分を 4 近傍 flood で集める。
                    int compId = idBase + e + 1;
                    int qTail = FloodEnclosed(enc.Seed[e], compId, free, open, stamp, queue, w, h);

                    // 成分の色(中央値): 明るく、色味があるなら同じ色相(純白の色相は意味が無いので数えない)。
                    Array.Clear(hS, 0, 256); Array.Clear(hV, 0, 256); Array.Clear(hHd, 0, 256);
                    int nTinted = 0;
                    for (int k = 0; k < qTail; k++) {
                        int packed = queue[k];
                        int i = (packed >> 16) * w + (packed & 0xFFFF);
                        if (pixels[i].a < OpaqueAlphaMin) {
                            continue;
                        }
                        float pS = pixS[HsvSlot(pixIdx, i)];
                        hS[Mathf.Clamp((int)(float)(pS * 256f), 0, 255)]++;
                        hV[Mathf.Clamp((int)(float)(pixV[HsvSlot(pixIdx, i)] * 256f), 0, 255)]++;
                        if (pS <= 0f) {
                            continue;
                        }
                        float hd = Mathf.Abs((float)(pixH[HsvSlot(pixIdx, i)] - sH));
                        if (hd > 0.5f) {
                            hd = (float)(1f - hd);
                        }
                        hHd[Mathf.Clamp((int)(float)(hd * 256f), 0, 255)]++;
                        nTinted++;
                    }
                    if (HistogramMedian(hV, nOpaque, 256f) < ColorZone.HighlightValueMin) {
                        continue;
                    }
                    if (nTinted > 0 && HistogramMedian(hHd, nTinted, 256f) >= ColorZone.ForgivenessHueGate) {
                        continue;
                    }

                    // 周り(成分境界から Chebyshev 距離 2..R の選択画素)の平均 V・S。距離 1 は混色帯なので除く。
                    SumRing(queue, qTail, compId, stamp, strength, pixels, pixV, pixS, pixIdx, w, h, true,
                        out double sumV, out double sumS, out int ringN, out int boundaryN, out int solidN);
                    if (ringN == 0 || sumV / ringN < ColorZone.HighlightValueMin || sumS / ringN >= ringSatMax) {
                        continue;
                    }
                    // 周りが実際に塗られる所か。白い服のように弱い選択が点在しているだけの部品(デコンタミが固めず、色が付かない)は、
                    // グラデーションの続きではない。
                    if (solidN < (float)(boundaryN * EnclosedNearWhiteSolidPerBoundary)) {
                        continue;
                    }
                    // 成分はほぼ白。サンプルと同じ明るさで彩度だけが抜けた所は、周りの彩度以下でもよい(明部免除はサンプルより
                    // 明るい画素にしか効かないので、白に近いサンプルでは丸めで 1 段暗いだけで落ちる)。別の白い部品は明るさが違う。
                    float medS = HistogramMedian(hS, nOpaque, 256f);
                    if (medS >= ColorZone.ChromaGateActivateSat) {
                        bool sameValue = Mathf.Abs((float)(HistogramMedian(hV, nOpaque, 256f) - sV)) <= EnclosedNearWhiteSameValue;
                        if (!sameValue || medS >= sumS / ringN) {
                            continue;
                        }
                    }

                    for (int k = 0; k < qTail; k++) {
                        int packed = queue[k];
                        int i = (packed >> 16) * w + (packed & 0xFFFF);
                        if (pixels[i].a < OpaqueAlphaMin) {
                            continue;
                        }
                        strength[i] = 1f;
                        recovered++;
                    }
                }
            }
            if (recovered > 0) {
                work.InvalidateLabel();   // 通路(未選択)が変わった
            }
            return recovered;
        }

        /// <summary>
        /// 閉領域の 1 成分(queue[0..qTail) のパック座標。stamp == compId)の周りの輪の集計。成分の境界の画素から Chebyshev 距離
        /// EnclosedHlRingRadius 以内にある選択画素(強度が MatchStrengthFloor を超え、不透明)のうち、成分に 8 隣接するもの
        /// (距離 1 = AA 混色帯)を除いた画素の V・S の和と数を返す。見た画素は stamp に −compId を書いて 2 度数えない。
        /// countSolid なら、輪のうち実際に塗られる画素(<see cref="IsSolidSelected"/>)の数も数える(数えないときは 0)。
        /// boundaryN は成分の境界の画素数。走査の順(キューの順 → 行 → 列)は和を足す順なので変えないこと
        /// (double の和は足す順で変わる)。
        /// </summary>
        private static void SumRing(int* queue, int qTail, int compId, int* stamp, float* strength, Color32* pixels,
            float* pixV, float* pixS, int* pixIdx, int w, int h, bool countSolid,
            out double sumV, out double sumS, out int ringN, out int boundaryN, out int solidN) {
            double accV = 0, accS = 0;
            int n = 0, nBoundary = 0, nSolid = 0;
            const int R = EnclosedHlRingRadius;
            for (int k = 0; k < qTail; k++) {
                int packed = queue[k];
                int x = packed & 0xFFFF, y = packed >> 16;
                int i = y * w + x;
                bool boundary = x == 0 || y == 0 || x == w - 1 || y == h - 1
                    || stamp[i - 1] != compId || stamp[i + 1] != compId
                    || stamp[i - w] != compId || stamp[i + w] != compId;
                if (!boundary) {
                    continue;
                }
                nBoundary++;
                int yLo = Mathf.Max(0, y - R), yHi = Mathf.Min(h - 1, y + R);
                int xLo = Mathf.Max(0, x - R), xHi = Mathf.Min(w - 1, x + R);
                for (int yy = yLo; yy <= yHi; yy++) {
                    int rowJ = yy * w;
                    for (int xx = xLo; xx <= xHi; xx++) {
                        int j = rowJ + xx;
                        int sj = stamp[j];
                        if (sj == compId || sj == -compId) {
                            continue;
                        }
                        stamp[j] = -compId;   // この成分については判定済み
                        if (strength[j] <= ColorZone.MatchStrengthFloor || pixels[j].a < OpaqueAlphaMin) {
                            continue;
                        }
                        if (IsAdjacent8ToStamp(stamp, compId, xx, yy, w, h)) {
                            continue;
                        }
                        accV += pixV[HsvSlot(pixIdx, j)]; accS += pixS[HsvSlot(pixIdx, j)]; n++;
                        if (countSolid && IsSolidSelected(strength, stamp, compId, xx, yy, w, h)) {
                            nSolid++;
                        }
                    }
                }
            }
            sumV = accV; sumS = accS; ringN = n; boundaryN = nBoundary; solidN = nSolid;
        }

        // 閉領域の 1 成分を、最初の画素 seed から 4 近傍の幅優先で辿り、画素を queue(パック座標)に並べて数を返す。
        // 辿れるのは free ∧ !open(閉領域)の画素で、stamp に compId を書いたものを訪問済みとする(open はラベリングの結果のまま
        // 残し、ラベルを次の呼び出しと共有できるようにする。compId は呼び出しをまたいで重ならないので、前の印と取り違えない)。
        // 近傍を見る順は旧実装(成分の走査の中の flood)と同じ。
        private static int FloodEnclosed(int seed, int compId, bool* free, bool* open, int* stamp, int* queue, int w, int h) {
            int qHead = 0, qTail = 0;
            int i0 = (seed >> 16) * w + (seed & 0xFFFF);
            stamp[i0] = compId; queue[qTail++] = seed;
            while (qHead < qTail) {
                int packed = queue[qHead++];
                int x = packed & 0xFFFF, y = packed >> 16;
                int i = y * w + x;
                if (x > 0 && free[i - 1] && !open[i - 1] && stamp[i - 1] != compId) { stamp[i - 1] = compId; queue[qTail++] = (y << 16) | (x - 1); }
                if (x < w - 1 && free[i + 1] && !open[i + 1] && stamp[i + 1] != compId) { stamp[i + 1] = compId; queue[qTail++] = (y << 16) | (x + 1); }
                if (y > 0 && free[i - w] && !open[i - w] && stamp[i - w] != compId) { stamp[i - w] = compId; queue[qTail++] = ((y - 1) << 16) | x; }
                if (y < h - 1 && free[i + w] && !open[i + w] && stamp[i + w] != compId) { stamp[i + w] = compId; queue[qTail++] = ((y + 1) << 16) | x; }
            }
            return qTail;
        }

        // 画素 (x,y) の 8 近傍に stamp==id の画素があるか(成分に隣接する AA 混色帯の除外用)。
        private static bool IsAdjacent8ToStamp(int* stamp, int id, int x, int y, int w, int h) {
            int yLo = Mathf.Max(0, y - 1), yHi = Mathf.Min(h - 1, y + 1);
            int xLo = Mathf.Max(0, x - 1), xHi = Mathf.Min(w - 1, x + 1);
            for (int yy = yLo; yy <= yHi; yy++) {
                int row = yy * w;
                for (int xx = xLo; xx <= xHi; xx++) {
                    if (stamp[row + xx] == id) {
                        return true;
                    }
                }
            }
            return false;
        }

        // ヒストグラム(bin 幅 1/scale)の中央値(bin 中心)。n は総度数。
        private static float HistogramMedian(int[] hist, int n, float scale) {
            int b = Histogram.FirstBinReaching(hist, hist.Length, (n + 1) / 2);
            return b >= 0 ? (float)((float)(b + 0.5f) / scale) : (float)((float)(hist.Length - 0.5f) / scale);
        }
    }
}
