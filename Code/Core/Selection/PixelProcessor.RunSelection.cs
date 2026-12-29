// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>照合のループが色ごとに配る値(色の表の番号ごとに 1 つ。<see cref="RunSelection"/> の中だけで使う)。</summary>
        private struct PalMatchEntry {
            public float Strength;
            public float Pot;
            public float Conf;
            /// <summary>量子化のならし(TryQuantSmoothedColor)の対象になりうる色か(<see cref="QuantSmoothMayApply"/>)。</summary>
            public bool QuantMay;
        }

        /// <summary>
        /// 選択(照合 → 彩度の天井・閉領域の中性 → ハイライト → 連結成分 → 穴埋め → 境界回復 → ぼかし →
        /// 選択キャッシュへの保存)。ProcessPixelsArrayCore から中身を書き換えずに切り出したもの(0.4.0 の計画の 3-7a)。
        /// マスクを掛ける前の強度と後段の範囲を返す(<see cref="SelectionResult"/>)。
        /// 借りた作業配列は <paramref name="zb"/> に入れる(途中で抜けてもゾーンの終わりに返る)。
        /// 計測の時刻は run.Tp で受け渡す。
        /// </summary>
        private static SelectionResult RunSelection(RunContext run, ColorZone zone, ZoneBuffers zb,
            NativeBitMask zoneMaskLayer, bool zMixMode, float sampH, float sampS, float sampV) {
            // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
            int w = run.W, h = run.H, len = run.Len;
            Color32* originalPixels = run.Original;
            var po = run.Po;
            var cancellationToken = run.Ct;
            var palette = run.Palette;
            var hsv = run.Hsv;
            float* pixH = run.PixH, pixS = run.PixS, pixV = run.PixV;
            int* pixIdx = run.PixIdx;
            ulong* commonMask = run.CommonBits;
            ulong* zoneMask = NativeBitMask.BitsOf(zoneMaskLayer);
            int maskW = run.MaskW, maskH = run.MaskH;
            int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
            float edgeFeather = run.EdgeFeather, relaxedSatMin = run.RelaxedSatMin;
            int antiAliasCleanup = run.AntiAliasCleanup, holeFillPasses = run.HoleFillPasses;
            int holeFillMinNeighbors = run.HoleFillMinNeighbors;
            var debug = run.Debug;
            // 照合の種類(SelectionMatch)。通常の塗りは Paint、選択だけを回すとき(SimulateSelection)は呼び手が決める。
            // 照合が違えば選択も違うので、鍵に入れて取り違えない(BuildSelectionKey)。
            var match = run.SelectionOnly != null ? run.SelectionOnly.Match : SelectionMatch.Paint;
            var selectionCache = run.SelectionCache;
            var _phaseTicks = run.PhaseTicks;
            var _sub = run.Sub;
            long _tp = run.Tp;
            float* strength = null;
            float* highlightPot = null;
            bool* matchConf = null;

            // 選択キャッシュ: ターゲット色など「再着色のみ」の変更では、マスクを掛ける直前の
            // strength(=生の選択)を復元して選択フェーズ(Match/Highlight/FloodFill/穴埋め/
            // 境界/ブラー)を丸ごと省く。
            string selKey = null;
            var cachedBox = default(SelectionCache.PostBox);
            bool selCached = false;
            long selEntryId = 0;   // 使った・保存した選択キャッシュの項目の番号(段の控えを取り出す・戻すとき。保存しなければ 0)
            if (selectionCache != null) {
                selKey = BuildSelectionKey(zone, edgeFeather, antiAliasCleanup, holeFillPasses,
                    holeFillMinNeighbors, relaxedSatMin, maskW, maskH, zMixMode, match);
            }

            // 1. 元のピクセルカラーを使用した強度マップを構築(キャッシュヒット時は復元のみ)
            strength = zb.Strength = s_floatPool.Rent(len);
            // matchConf は連結成分アンカリング(flood fill)のコア判定専用。FF が有効で
            // キャッシュミス時のみ確保・充填する(ヒット時は FF を省くため不要)。
            bool ffNeedsMatchConf = zone.mode == SelectionMode.ColorPick && zone.useFloodFill;
            // キャッシュにあれば strength へ写す(キャッシュの中身はネイティブメモリにあり、貸し出し中は
            // 手放されない)。除外マスクが保存時と中身まで同じときだけ使う(別の配列でも、1 画素も違わなければ同じ)。
            // 除外は連結成分の直前にも掛け直すので、変わった画素の照合が 0 でも選択は変わりうる(2026-11-11)。
            if (selKey != null) {
                selCached = selectionCache.TryCopy(zone.id, selKey, w, h, strength, run.CommonMask, zoneMaskLayer,
                    (oldCommon, oldZone) => ExclusionUnchanged(maskW, maskH, oldCommon, oldZone, commonMask, zoneMask),
                    out cachedBox, out selEntryId);
            }
            if (selCached) {
                // 復元した強さは照合〜ぼかしの全部の段の結果で、途中の段は走らない(記録も無い)。理由の記録が嘘を
                // つかないよう、復元したことを段として残す。
                debug?.RecordStage(zone.id, DebugStages.SelectionCacheRestore, ToManaged(strength, len), w, h);
            }
            bool needMatchConf = ffNeedsMatchConf && !selCached;

            if (!selCached) {
                // strength / highlightPot / matchConf は下のマッチのループが全画素に書く(除外マスクの
                // 画素には 0)ので、先にゼロで埋めない(旧: 3 本とも単一スレッドの Array.Clear)。
                if (zone.highlightRecovery) {
                    highlightPot = zb.HighlightPot = s_floatPool.Rent(len);
                }
                if (needMatchConf) {
                    matchConf = zb.MatchConf = s_boolPool.Rent(len);
                }

                var strengthLocal = strength;
                var highlightPotLocal = highlightPot;
                var matchConfLocal = matchConf;
                // 照合は、このゾーンのいまの設定から作る(書き換えないので、下の並列のループからそのまま呼べる)。
                var matcher = new ColorZone.Matcher(zone, wideBrightHueGate: match == SelectionMatch.ProbeWide,
                    paleForgivenNotCore: match == SelectionMatch.Paint);
                _sub.Mark(SpAlloc);
                // ColorPick のマッチは画素の色(と色から求めた HSV)だけで決まる(位置を見るのは
                // Rect モードだけ)ので、色の表があれば色ごとに 1 回だけ求めて配る。
                // 色の数の長さ(ノイズの多い 4K で数百万色)なので、Mono のヒープに作らずプールから借りる。
                // 色ごとの値は 1 色 1 つの構造体(16 バイト: strength・pot・conf・量子化のならしの対象になりうるか)に
                // まとめる。画素ごとに 3 本の配列を別々に引いていたのを、1 回の引きにする(入る値は以前と同じ)。
                PalMatchEntry* palMatch = null;
                try {
                    if (palette != null && zone.mode == SelectionMode.ColorPick) {
                        int pc = palette.Count;
                        palMatch = (PalMatchEntry*)s_bytePool.Rent(checked(pc * sizeof(PalMatchEntry)));
                        Color32* pCol = palette.Colors;
                        float* pH = palette.H, pS = palette.S, pV = palette.V;
                        PalMatchEntry* outMatch = palMatch;
                        float quantTol = zone.tolerance;
                        ForEachPaletteChunk(pc, po, (k0, k1) => {
                            for (int k = k0; k < k1; k++) {
                                matcher.GetMatchScoresPrecomputedHSV(pH[k], pS[k], pV[k], (Color)pCol[k],
                                    0, 0, w, h, out float ks, out float kp, out float kc);
                                PalMatchEntry* o = outMatch + k;
                                o->Strength = ks;
                                o->Pot = kp;
                                o->Conf = kc;
                                // ならしの早抜けは画素の色と許容幅だけで決まる(TryQuantSmoothedColor が最初に呼ぶのと
                                // 同じ関数で、近傍も位置も見ない)。対象外の色の画素では、ならしは必ず false なので、
                                // 近傍を読まずに表の値を使う(以前もその画素は表の値になっていた)。
                                o->QuantMay = QuantSmoothMayApply(pCol[k], quantTol);
                            }
                        });
                    }
                    int* palIdxMatch = palette != null ? palette.Index : null;
                    // 除外の立っていないマスクの行に当たる作業行では、画素ごとの除外の判定を飛ばす(ReapplyExclusion と
                    // 同じ行の印。印の無い行には除外の画素が 1 つも無いので、IsExcludedAt は必ず false)。
                    bool[] exRows = null;
                    if (maskColOf != null) {
                        exRows = new bool[maskH];
                        int exWords = MaskWordCount(maskW, maskH);
                        for (int wi = 0; wi < exWords; wi++) {
                            if ((MaskWord(commonMask, wi) | MaskWord(zoneMask, wi)) != 0UL) {
                                MarkMaskRows(exRows, wi, maskW, maskH);
                            }
                        }
                    }
                    Parallel.For(0, h, po, y => {
                        int rowOff = y * w;
                        bool rowMayExclude = exRows != null && exRows[maskRowBase[y] / maskW];
                        for (int x = 0; x < w; x++) {
                            int i = rowOff + x;
                            if (rowMayExclude && IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask)) {
                                strengthLocal[i] = 0f;
                                if (highlightPotLocal != null) {
                                    highlightPotLocal[i] = 0f;
                                }
                                if (matchConfLocal != null) {
                                    matchConfLocal[i] = false;
                                }
                                continue;
                            }

                            float s, hPot, mc;
                            PalMatchEntry* pm = palMatch != null ? palMatch + palIdxMatch[i] : null;
                            if (zone.mode == SelectionMode.ColorPick
                                && (pm == null || pm->QuantMay)
                                && TryQuantSmoothedColor(originalPixels, x, y, w, h, zone.tolerance, out Color qc)) {
                                FloatOps.RgbToHsv(qc, out float qh, out float qs, out float qv);
                                matcher.GetMatchScoresPrecomputedHSV(qh, qs, qv, qc, x, y, w, h,
                                    out s, out hPot, out mc);
                            } else if (pm != null) {
                                s = pm->Strength; hPot = pm->Pot; mc = pm->Conf;
                            } else {
                                matcher.GetMatchScoresPrecomputedHSV(pixH[HsvSlot(pixIdx, i)], pixS[HsvSlot(pixIdx, i)], pixV[HsvSlot(pixIdx, i)], (Color)originalPixels[i], x, y, w, h, out s, out hPot, out mc);
                            }
                            strengthLocal[i] = s;
                            if (highlightPotLocal != null) {
                                highlightPotLocal[i] = hPot;
                            }
                            if (matchConfLocal != null) {
                                matchConfLocal[i] = mc > 0f;   // 読むのは「> 0 か」だけ
                            }
                        }
                    });
                    // 照合のどの関門で決まったか(記録があるときだけ。上のループと同じ道筋で、同じ照合を理由つきで呼び直す)。
                    if (debug != null) {
                        MatchReasonRecorder.Record(run, zone, matcher, palMatch, strength, zoneMask, exRows);
                    }
                } finally {
                    if (palMatch != null) {
                        s_bytePool.Return((byte*)palMatch);
                    }
                }
                _sub.Mark(SpMatchLoop);
                debug?.RecordStage(zone.id, DebugStages.Match, ToManaged(strength, len), w, h);
                // 彩度天井ゲート(グレーモード以外では内部で no-op): 無彩素材の彩度包絡を
                // 超える独立した高彩度の別素材(クリーム布等)を選択から除去する。素材自身の
                // 高彩度装飾は低彩度コア近接で保護される。ハイライト伝播・FF・穴埋めより前に
                // 適用し、後段パスが別素材を再伝播/復元しないようにする。
                // どちらも「サンプル色が無彩か」を起点にしたグレーモード専用の絞り込みなので、
                // 色サンプルを持つ ColorPick モードでのみ適用する。Rect モードは sampleColor が
                // 既定の白のままで、mode を見ないと必ずグレーモード判定が真になり、有彩画素が
                // 削除されて矩形選択が壊れる（レビュー 2026-08-06 §4 中）。現行 UI から Rect は
                // 設定できないが、enum は public でシリアライズ対象＝旧プリセット JSON から到達し得る。
                if (zone.mode == SelectionMode.ColorPick) {
                    ApplyChromaCeilingGate(strength, matchConf, hsv, sampS, sampV,
                        zone.chromaThreshold, zone.chromaCeiling, w, h, cancellationToken);
                    _sub.Mark(SpChromaCeiling);
                    debug?.RecordStage(zone.id, DebugStages.ChromaCeiling, ToManaged(strength, len), w, h);
                    // 中性ツヤ復帰(グレーモード以外では内部で no-op): 彩度整合ゲートが純白
                    // パディングと一緒に落とした「素材自身の純白ツヤ」を、選択領域に囲まれた
                    // 閉領域という空間条件だけで戻す。連結性は大域演算なので画像全体で解く。
                    RecoverEnclosedNeutral(strength, hsv, originalPixels,
                        zone.sampleColor, zone.tolerance, sampS, sampV,
                        zone.chromaThreshold, w, h, cancellationToken);
                    debug?.RecordStage(zone.id, DebugStages.EnclosedNeutral, ToManaged(strength, len), w, h);
                }
                _sub.Mark(SpEnclosedNeutral);
            }
            _phaseTicks[PhMatch] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

            // 1.a 空間伝播によるハイライト領域の回収 (モルフォロジー拡張)
            if (highlightPot != null) {
                PropagateHighlights(strength, highlightPot, w, h, cancellationToken);
                _sub.Mark(SpHlPropagate);
                s_floatPool.Return(highlightPot);
                highlightPot = zb.HighlightPot = null;
                debug?.RecordStage(zone.id, DebugStages.HighlightPropagate, ToManaged(strength, len), w, h);
            }

            // 1.a.1 ハイライト帯成長: matched core から「sample→白 軸上の同色相の明部」へ
            //       strength を空間連結で伸ばし、薄いハイライトのベタ塗り化・取りこぼしを防ぐ。
            //       塗る選択だけ、サンプルに明るさの余地が無いときの下限を下げる(HlBandVFloor。探り針は今までの条件)。
            if (!selCached && zone.highlightBandExpand && zone.highlightRecovery) {
                GrowHighlightBand(strength, originalPixels, hsv, zone, w, h, cancellationToken,
                    palette, relaxVFloor: match == SelectionMatch.Paint);
                _sub.Mark(SpHlBand);
                debug?.RecordStage(zone.id, DebugStages.HighlightBandGrow, ToManaged(strength, len), w, h);
            }

            // 1.a.3 閉領域ハイライト復帰: 選択に囲まれ、グロー(本体より明るい周囲)に縁取られた
            //       「色相の回った有彩の芯」を空間条件で戻す(PixelProcessor.Highlight.cs の
            //       RecoverEnclosedHighlight 参照)。連結性は大域演算なので画像全体で解く。キャッシュヒット時は省く
            //       (復元した strength に反映済み)。ハイライト補助(highlightRecovery)の一部。
            if (!selCached && zone.mode == SelectionMode.ColorPick && zone.highlightRecovery) {
                // 2 つの復帰が作業配列と閉領域のラベルを共有する(EnclosedWork)。
                using var enclosedWork = new EnclosedWork(len);
                int nForced = RecoverEnclosedHighlight(strength, originalPixels,
                    hsv, zone, w, h, enclosedWork, cancellationToken);
                _sub.Mark(SpHlEnclosed);
                if (nForced > 0) {
                    debug?.RecordStage(zone.id, DebugStages.EnclosedHighlight, ToManaged(strength, len), w, h);
                }
                // 白へ抜ける淡いグラデーションの途中で選択が切れた穴を塞ぐ(同じく閉領域だけ)。走るかの条件は選択キャッシュの
                // 鍵と同じ所(EnclosedNearWhiteMayRun)で決める。
                if (EnclosedNearWhiteMayRun(zone)) {
                    int nNearWhite = RecoverEnclosedNearWhite(strength, originalPixels, hsv, zone, w, h, enclosedWork, cancellationToken);
                    _sub.Mark(SpHlEnclosed);
                    if (nNearWhite > 0) {
                        debug?.RecordStage(zone.id, DebugStages.EnclosedNearWhite, ToManaged(strength, len), w, h);
                    }
                }
            }

            _phaseTicks[PhHighlight] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

            // 1.a.2 連結成分アンカリング: 確信度コアを含む連結成分のみに strength を絞り込む。
            // キャッシュヒット時は省く(復元した strength に反映済み)。
            if (zone.mode == SelectionMode.ColorPick
                && zone.useFloodFill) {
                if (!selCached) {
                    int seedX = -1, seedY = -1;
                    if (zone.seedUV.x >= 0f) {
                        // スポイト・UI のクリックと同じ規約(floor + クランプ)で画素にする。
                        PreviewCoords.UvToPixel(zone.seedUV.x, zone.seedUV.y, w, h, out seedX, out seedY);
                    }
                    // 別パーツの色相幅は有彩サンプルでだけ意味を持つ(グレーモードの色相は不定)。
                    float ffHueBand =
                        !ColorZone.IsGrayModeSample(sampS, sampV, zone.chromaThreshold)
                            ? zone.partHueBand : 0f;
                    // スポイト位置を含む成分は、色の包絡ゲートで落とさない(クリックした場所を残す)。
                    int anchorX = -1, anchorY = -1;
                    if (zone.HasSampleUV) {
                        PreviewCoords.UvToPixel(zone.sampleUV.x, zone.sampleUV.y, w, h,
                            out anchorX, out anchorY);
                    }
                    // 除外は連結の壁にする: 照合は除外の画素に 0 を書くが、そのあとの伝播・帯成長・閉領域の復帰は
                    // 除外を通って strength を書き戻しうる(線の向こうの成分をつなぐ橋になる)。連結成分の判定の
                    // 直前に掛け直し、線の向こうにコアが無い成分は落とす。閉領域の判定は除外を通れるままにする
                    // (除外は選択の外ではなく、囲まれた穴として戻す)。最後に消す段(Masks.cs)は残す。
                    ReapplyExclusion(strength, w, h, maskColOf, maskRowBase, maskW, maskH, commonMask, zoneMask, po);
                    if (maskColOf != null) {
                        debug?.RecordStage(zone.id, DebugStages.ExclusionWall, ToManaged(strength, len), w, h);
                    }
                    ApplyConnectedComponentMask(strength, matchConf, originalPixels, w, h, seedX, seedY,
                        hsv, zone.shadowValueFloor, zone.partSatCeiling,
                        ffHueBand, sampH, (float)(sampS * ColorZone.HueReliableSatFrac),
                        anchorX, anchorY, cancellationToken);
                    _sub.Mark(SpFfComponents);
                    debug?.RecordStage(zone.id, DebugStages.FloodFill, ToManaged(strength, len), w, h);
                }
            }
            // matchConf を読むのは連結成分アンカリングまで。後段(穴埋め・ブラー・デコンタミ等)が
            // 借りる配列に回せるよう、ゾーンの終わりを待たずにプールへ返す(4K で 64MB)。
            if (matchConf != null) {
                s_boolPool.Return(matchConf);
                matchConf = zb.MatchConf = null;
            }

            _phaseTicks[PhFloodFill] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

            // 後段パス(穴埋め/境界回復/ブラー)を実マッチ範囲＋余白に限定する bbox (P2-7 拡張)。
            // strength>0 を新たに変えうるのは「現に matched な画素の近傍」だけで、各パスが領域を
            // 外側へ伸ばす最大幅は 穴埋め=±holeFillPasses / 境界回復=±antiAliasCleanup /
            // ブラー=±radius。その総和ぶん余白を取った bbox の外は、処理の前後で常に 0 のまま=
            // 出力ビット不変。bbox 内だけを走査することで、小マッチ(ロゴ等)で全 16.8M 画素の
            // 近傍走査を避ける。Array.Copy/Clear は全画素のまま(memcpy で安価)残し、重い近傍
            // 走査・relaxed 判定だけを bbox に絞る。マッチ皆無(hasPostBox=false)なら後段は全て no-op。
            // ヒット時は保存した bbox を使う(後段のデコンタミ・統計もこの範囲を読むので、計算し直したときと
            // 同じ範囲にする。復元した選択から取り直すと、含めるマスクの画素の分だけ範囲が変わりうる)。
            int ppMinX, ppMinY, ppMaxX, ppMaxY;
            bool hasPostBox;
            if (selCached) {
                hasPostBox = cachedBox.Has;
                ppMinX = cachedBox.MinX; ppMinY = cachedBox.MinY;
                ppMaxX = cachedBox.MaxX; ppMaxY = cachedBox.MaxY;
            } else {
                int ppBlurRadius = edgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt((float)(edgeFeather * GaussianRadiusPerSigma)) : 0;
                int ppMargin = holeFillPasses + Mathf.Max(0, antiAliasCleanup) + ppBlurRadius + 2;
                hasPostBox = TryComputeStrengthBBox(strength, w, h, 0f,
                    out ppMinX, out ppMinY, out ppMaxX, out ppMaxY, cancellationToken);
                if (hasPostBox) {
                    ppMinX = Mathf.Max(0, ppMinX - ppMargin);
                    ppMinY = Mathf.Max(0, ppMinY - ppMargin);
                    ppMaxX = Mathf.Min(w - 1, ppMaxX + ppMargin);
                    ppMaxY = Mathf.Min(h - 1, ppMaxY + ppMargin);
                } else { ppMinX = 0; ppMinY = 0; ppMaxX = -1; ppMaxY = -1; } // 空 bbox(後段スキップ)
            }
            _sub.Mark(SpPostBBox);

            // 1b. 孤立した穴を埋める：アンチエイリアス処理された端のピクセルは低彩度を持つことが多く
            //     satConfidenceで見落とされて、元のカラーの孤立したドットを残す
            //     ゼロ強度ピクセルが主にマッチしたピクセルに囲まれている場合は埋める。
            //     穴埋め relaxed ゲート (2026-06-07 再移植): 画素自身が relaxed マッチ
            //     (dist<tolerance) を通る色だけを穴埋め候補に許可する。薄いロゴ等で
            //     「マッチ領域に囲まれただけの背景グレー/白」を full strength に塗ってしまう
            //     フリンジ(白/灰ノイズ)を構造的に防ぐ。境界回復(RecoverBoundaryEdges)と同一基準。
            // relaxed ゲート(穴埋め/境界回復)にプライマリと同じ RGB 距離ブレンドを与えるための
            // chromaConfidence と sample RGB。低彩度サンプル(白/灰)で同色相の高彩度色を弾き、
            // 境界回復が無関係な色を周囲へスピルさせる(対象の縁に別色のハローが出る)のを防ぐ。
            // 有彩は cc≈1 で従来式。
            // 定数は ColorZone.BuildSampleCache の chromaConfidence と共有するが、割る数の作り方が違う: 主の照合は
            // (chromaThreshold + ChromaConfidenceSpan) − chromaThreshold で、丸めで ChromaConfidenceSpan と 1 ulp 違うことが
            // ある。そろえると出力が動くので、そのまま残している(違いの一覧は GetRelaxedMatchStrength の説明)。
            // 緩和マッチ(穴埋めの許可・境界回復)は主サンプルだけを見て、内部サンプル(extraSamples)は見ない。
            // 全サンプルの最大に変えて測った(2026-11-11。回帰 33 被写体 × クリック 3 点、証拠つき自動調整の経路):
            //   既定(混色帯): 変化 8 件、設計 IoU 0.7626→0.7625、見える塗り残し 29,200→29,198、明部の再現率 0.8126→0.8129。
            //     混色帯でないゾーン(縁のぼかし有りなど)にだけ効き、差はノイズ。
            //   デコンタミ OFF(穴埋め・境界回復が走る条件): 変化 28 件、設計 IoU 0.7594→0.7588、見える塗り残し
            //     26,724→24,044(−10%)、明部 0.8237→0.8253。良くなる 3 件(+0.002〜+0.004)に対し、
            //     1 件で IoU −0.066(+31 万画素の塗りすぎ)。内部サンプルは主サンプルの近くの色なので、緩和マッチを
            //     広げると主サンプルが拒む縁の別色まで通す。数が増えず悪化の幅の方が大きいので採らない。
            // ハイライトの段(帯成長・閉領域)は内部サンプルが主サンプルの色相 ±0.06 の中で、緩和マッチで差が出ないので試していない。
            float relaxedChromaConf = Mathf.Min(
                Mathf.Clamp01((float)((float)(sampS - zone.chromaThreshold) / ColorZone.ChromaConfidenceSpan)),
                Mathf.Clamp01((float)((float)(sampV - ColorZone.HueValueConfLo) / ColorZone.HueValueConfSpan)));
            float rgSampR = zone.sampleColor.r, rgSampG = zone.sampleColor.g, rgSampB = zone.sampleColor.b;
            // 緩和マッチ(穴埋めの許可判定と境界回復が同じ引数で呼ぶ)は色だけで決まるので、
            // 色の表があれば色ごとに 1 回だけ求めて両方で使う(ビット単位で同じ)。色の数の長さ(ノイズの多い 4K で
            // 数百万色)なので、Mono のヒープに作らずプールから借りる(持ち主はゾーンの作業配列。使い終えたらここで返す)。
            // どちらも照合の上限距離(zone.matchCutoff。主の照合が切り落とした色のまとまりを戻さない)を守る。
            float* RelaxedPalette(float tol) {
                float* outRel = s_floatPool.Rent(palette.Count);
                Color32* rCol = palette.Colors;
                float* rH = palette.H, rS = palette.S, rV = palette.V;
                try {
                    ForEachPaletteChunk(palette.Count, po, (k0, k1) => {
                        for (int k = k0; k < k1; k++) {
                            Color32 hop = rCol[k];
                            outRel[k] = GetRelaxedMatchStrengthWithinCutoff(
                                rH[k], rS[k], rV[k], sampH, sampS, sampV,
                                tol, zone.edgeSoftness, zone.valueWeight,
                                zone.satDistWeight, relaxedSatMin,
                                (float)(hop.r / 255f), (float)(hop.g / 255f), (float)(hop.b / 255f),
                                rgSampR, rgSampG, rgSampB, relaxedChromaConf, zone.chromaThreshold,
                                zone.chromaCeiling, zone.matchCutoff);
                        }
                    });
                } catch {
                    // 取り消しなどで抜けるとき、まだゾーンの作業配列に入れていないので、ここで返す。
                    s_floatPool.Return(outRel);
                    throw;
                }
                return outRel;
            }
            // 使うのは下の穴埋めと境界回復だけで、どちらも混色帯モードでは走らない。
            float* palRelaxed = null;
            if (palette != null && !selCached && hasPostBox && !zMixMode
                && (long)palette.Count * 2 <= (long)(ppMaxX - ppMinX + 1) * (ppMaxY - ppMinY + 1)) {
                palRelaxed = zb.PalRelaxed = RelaxedPalette(zone.tolerance);
            }
            int* palIdxRelaxed = palette != null ? palette.Index : null;
            if (!selCached && hasPostBox && !zMixMode) {
                // 穴埋めの許可だけ許容範囲に余白をつける(zone.holeFillMargin、証拠つき自動調整が入れる)。
                // 素材の色が境目をまたぐ所でノイズで落ちた穴を埋めるため。境界回復は余白なしのまま
                // (囲まれていない画素は広げない)。余白 0 なら許可は境界回復と同じ表を使う。
                float fillTol = zone.holeFillMargin > 0f
                    ? (float)(zone.tolerance * (float)(1f + zone.holeFillMargin)) : zone.tolerance;
                float* palFill = palRelaxed;
                if (palRelaxed != null && fillTol != zone.tolerance) {
                    palFill = zb.PalFill = RelaxedPalette(fillTol);
                }
                bool* fillAllowed = s_boolPool.Rent(len);
                try {
                    // fillAllowed は FillSmallHoles が中心画素 idx でのみ参照する(近傍は strength を読む)
                    // ため、bbox 内だけ計算すれば足りる。bbox 外は読まれない=出力ビット不変。
                    var fillAllowedLocal = fillAllowed;
                    Parallel.For(ppMinY, ppMaxY + 1, po, y => {
                        int rowOff = y * w;
                        if (palFill != null) {
                            for (int x = ppMinX; x <= ppMaxX; x++) {
                                int i = rowOff + x;
                                fillAllowedLocal[i] = palFill[palIdxRelaxed[i]] > 0f;
                            }
                            return;
                        }
                        for (int x = ppMinX; x <= ppMaxX; x++) {
                            int i = rowOff + x;
                            Color32 hop = originalPixels[i];
                            fillAllowedLocal[i] = GetRelaxedMatchStrengthWithinCutoff(
                                pixH[HsvSlot(pixIdx, i)], pixS[HsvSlot(pixIdx, i)], pixV[HsvSlot(pixIdx, i)], sampH, sampS, sampV,
                                fillTol, zone.edgeSoftness, zone.valueWeight,
                                zone.satDistWeight, relaxedSatMin,
                                (float)(hop.r / 255f), (float)(hop.g / 255f), (float)(hop.b / 255f),
                                rgSampR, rgSampG, rgSampB, relaxedChromaConf, zone.chromaThreshold,
                                zone.chromaCeiling, zone.matchCutoff) > 0f;
                        }
                    });
                    _sub.Mark(SpHoleFillGate);
                    FillSmallHoles(strength, w, h, holeFillPasses, holeFillMinNeighbors, fillAllowed,
                        ppMinX, ppMinY, ppMaxX, ppMaxY, cancellationToken);
                } finally {
                    s_boolPool.Return(fillAllowed);
                }
                if (zb.PalFill != null) {
                    s_floatPool.Return(zb.PalFill);
                    zb.PalFill = null;
                }
                // 走ったときだけ記録する(以前は走らなかったとき・キャッシュから復元したときも記録していて、
                // 復元した強さの全部が穴埋めの変化に見えていた)。
                debug?.RecordStage(zone.id, DebugStages.HoleFill, ToManaged(strength, len), w, h);
            }
            _sub.Mark(SpHoleFill);
            _phaseTicks[PhHoleFill] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

            // 1c. 境界復元：マッチしたピクセルに隣接するマッチしないピクセルを再評価
            //     緩和マッチ(relaxedSatMin)で、正しい段階的な強度を与える
            if (!selCached && antiAliasCleanup > 0 && hasPostBox && !zMixMode) {
                RecoverBoundaryEdges(strength, w, h, hsv,
                    zone.sampleColor, zone.tolerance, zone.edgeSoftness, zone.valueWeight,
                    zone.satDistWeight, relaxedSatMin, antiAliasCleanup,
                    ppMinX, ppMinY, ppMaxX, ppMaxY,
                    originalPixels, relaxedChromaConf, zone.chromaThreshold, zone.chromaCeiling,
                    cancellationToken, palRelaxed, palIdxRelaxed, zone.matchCutoff);
                _sub.Mark(SpBoundary);
                debug?.RecordStage(zone.id, DebugStages.BoundaryRecover, ToManaged(strength, len), w, h);
            }
            // 色ごとの緩和マッチの値を読むのは境界回復まで(ぼかしが借りる前に返す)。
            if (zb.PalRelaxed != null) {
                s_floatPool.Return(zb.PalRelaxed);
                palRelaxed = zb.PalRelaxed = null;
            }

            _phaseTicks[PhBoundary] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

            if (!selCached && edgeFeather > EdgeFeatherBlurMin && hasPostBox) {
                // ガウシアンブラー用の一時バッファ。GaussianBlur 内部の Parallel.For
                // でキャンセルが入っても blurOut が漏れないよう try/finally で囲む。
                // ぼかしの外への流出止め(ConstrainBlur)は置かない: ぼかしの窓(±半径、画像の端で切る)の中に選択の画素が
                // 1 つも無ければ、ぼかした値は重みと 0 の積の和でちょうど 0 になる。同じ半径の箱で数えて 0 に戻す段は
                // 何も変えていなかった(点検 選-5。4K で 192MB と全画素 3 回の走査)。
                float* blurOut = null;
                try {
                    blurOut = s_floatPool.Rent(len);
                    if (GaussianBlur(strength, blurOut, w, h, edgeFeather,
                        ppMinX, ppMinY, ppMaxX, ppMaxY, cancellationToken)) {
                        // strength の所有権を blurOut に移し、もとの strength は返却
                        s_floatPool.Return(strength);
                        strength = zb.Strength = blurOut;
                        blurOut = null; // 二重返却防止
                    }
                } finally {
                    if (blurOut != null) {
                        s_floatPool.Return(blurOut);
                    }
                }
                debug?.RecordStage(zone.id, DebugStages.Blur, ToManaged(strength, len), w, h);
            }

            _phaseTicks[PhBlur] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

            // 選択フェーズ(Match〜ブラー)完了。ここが「生の選択」の境界で、この後はマスクを掛け、
            // SolidifyAchromaInterior/decontam が target 依存で strength を破壊的に
            // 書き換える。ミス時のみ、この時点の strength(コピー)+ bbox を選択キャッシュへ保存し、
            // 次回「再着色のみ変更」した再生成で復元して選択フェーズを丸ごと省く(出力ビット不変)。
            // マスクを掛ける前を保存するので、ヒット時も下でマスクを掛ける。
            _sub.Mark(SpBlurReapply);
            if (!selCached && selectionCache != null) {
                var box = new SelectionCache.PostBox {
                    Has = hasPostBox,
                    MinX = ppMinX,
                    MinY = ppMinY,
                    MaxX = ppMaxX,
                    MaxY = ppMaxY,
                };
                // 計算し直した手でも項目の番号を返す。この手で終わった段の控えが項目に添うので、次に色だけ変えた手から判定を飛ばせる。
                selEntryId = selectionCache.StoreFrom(zone.id, selKey, strength, box,
                    run.CommonMask, zoneMaskLayer, maskW, maskH, w, h, cancellationToken);
            }
            _sub.Mark(SpSelCacheStore);

            run.Tp = _tp;
            return new SelectionResult {
                Strength = strength,
                CacheEntryId = selEntryId,
                Box = new SelectionCache.PostBox {
                    Has = hasPostBox,
                    MinX = ppMinX,
                    MinY = ppMinY,
                    MaxX = ppMaxX,
                    MaxY = ppMaxY,
                },
            };
        }

    }
}
