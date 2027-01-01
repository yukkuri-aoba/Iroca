// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 1 つのゾーンの処理。ここがパイプラインの仕様(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore のゾーンの
        /// ループの中身を書き換えずに切り出した)。ゾーンの入力(マスク・混色帯モード・サンプルの HSV・含めるマスク)を
        /// 揃え、選択 → マスクの契約 → 再着色の段(無彩の固め → デコンタミ → 再着色の統計 → 混色帯 → 合成 →
        /// 無彩のフチ消し → 塗り足し)の順に呼ぶ。段どうしは <see cref="ZoneState"/> で値を受け渡す。
        /// 段の順と条件は出力のビット一致に効くので、変えるときは abcheck で確かめる。
        /// </summary>
        private static void RunZone(RunContext run, MaskSnapshot masks, ColorZone zone) {
            // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
            int w = run.W, h = run.H, len = run.Len;
            var po = run.Po;
            var cancellationToken = run.Ct;
            ulong* commonMask = run.CommonBits;
            int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
            bool useDecontamination = run.UseDecontamination;
            float edgeFeather = run.EdgeFeather;
            var _sub = run.Sub;

            cancellationToken.ThrowIfCancellationRequested();

            NativeBitMask zoneMaskLayer = null;
            if (masks != null && masks.zones != null && !string.IsNullOrEmpty(zone.id)) {
                masks.zones.TryGetValue(zone.id, out zoneMaskLayer);
            }
            ulong* zoneMask = NativeBitMask.BitsOf(zoneMaskLayer);
            // 含めるマスク(ゾーン別のみ)。除外と重なった画素は除外が勝つ。
            // 操作中の縮小の写し(Probe)が書く強さには足さない。写しを受け取る再着色が、確定と同じく統計の後で足す(除外と同じ。下の ApplyMaskContract)。
            NativeBitMask zoneIncludeLayer = null;
            if (masks != null && masks.zoneIncludes != null && !string.IsNullOrEmpty(zone.id) && run.SelectionOnly?.Probe == null) {
                masks.zoneIncludes.TryGetValue(zone.id, out zoneIncludeLayer);
            }
            ulong* zoneInclude = NativeBitMask.BitsOf(zoneIncludeLayer);

            // 混色帯モード(境界クリーンアップ ON かつ有彩サンプル): 選択は主マッチの結果だけにして(緩和マッチの
            // 穴埋め・境界回復は行わない)、境界の混色は再着色の直前に被覆率で塗る(PixelProcessor.MixtureBand.cs の
            // AnalyzeMixtureBand)。緩和マッチは選択を縁から一定の幅だけ広げるので、素材でない地まで拾うと
            // パーツの周りに輪が出る。
            // 新しい選択のゾーンは、素材の色(素材の地図の地色)で決める(クリックした濃淡に依らない。IsMixtureBandMaterial)。
            bool zMaterialSelected = zone.UsesMaterialSelection;
            bool zFromFull = zMaterialSelected && SelectsFromFull(run, zone);
            Color zMaterialColor = zMaterialSelected ? MaterialColorOf(run, zone, zFromFull) : zone.sampleColor;
            bool zMixMode = zMaterialSelected
                ? IsMixtureBandMaterial(zone, zMaterialColor, useDecontamination, edgeFeather)
                : IsMixtureBandZone(zone, useDecontamination, edgeFeather);
            long _tZone = Stopwatch.GetTimestamp();
            run.Tp = _tZone;
            _sub.Restart();

            // 作業配列の借用は per-zone の try/finally で必ず返却する。
            // Parallel.For は po.CancellationToken でキャンセル時に OperationCanceledException を投げる。
            // 後段ヘルパー(Decontaminate/AnalyzeAchromaFringe/GaussianBlur/FillSmallHoles/RecoverBoundaryEdges
            // /Solidify/GrowHighlightBand)にも cancellationToken を渡しており、内部 Parallel.For も
            // 同様にキャンセル例外を伝播するため、例外経路でもプールが汚染されないよう finally でガードする。
            var zb = new ZoneBuffers();
            try {
                // サンプル色の HSV(ゾーン内で不変。彩度天井ゲート・別パーツの色相幅・緩和マッチ・
                // 再着色パラメータが同じ値を使う)。
                FloatOps.RgbToHsv(zone.sampleColor, out float sampH, out float sampS, out float sampV);

                // 含めるマスクをテクスチャ解像度の bool[] へ展開する(除外優先を焼き込む)。
                // 用途は 2 つ: (a) 選択への強制適用(ApplyInclude。選択だけを回すときは除外の掛け直しの直後、
                //     再着色では含める前の強さを読む段 — 無彩の固め・デコンタミ・基準色・領域 L — の後)
                // (b) 混色帯の素材色の推定からの除外(MixtureBand)
                // 選択キャッシュは含める前の強さを持つので、キャッシュヒット時も作る(selCached と無関係)。
                // 含めるマスクが無ければ null のまま = 以降の全分岐が no-op(出力ビット不変)。
                // 展開しながら、含める画素の外接矩形も取る(後段の走査範囲 ZoneState.Scan に足す)。
                var includedBox = default(SelectionCache.PostBox);
                if (zoneInclude != null) {
                    zb.IncludedPx = s_boolPool.Rent(len);
                    var incLocal = zb.IncludedPx;
                    int incMinX = w, incMaxX = -1, incMinY = h, incMaxY = -1;
                    object incGate = new object();
                    RowLoop.For(0, h, po,
                        () => (minX: w, maxX: -1, minY: h, maxY: -1),
                        (y, loc) => {
                            int rowOff = y * w;
                            int first = -1, last = -1;
                            for (int x = 0; x < w; x++) {
                                bool inc = IsIncludedAt(maskColOf, maskRowBase, x, y, zoneInclude)
                                    && !IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask);
                                incLocal[rowOff + x] = inc;
                                if (inc) {
                                    if (first < 0) {
                                        first = x;
                                    }
                                    last = x;
                                }
                            }
                            if (first >= 0) {
                                if (first < loc.minX) {
                                    loc.minX = first;
                                }
                                if (last > loc.maxX) {
                                    loc.maxX = last;
                                }
                                if (y < loc.minY) {
                                    loc.minY = y;
                                }
                                if (y > loc.maxY) {
                                    loc.maxY = y;
                                }
                            }
                            return loc;
                        },
                        loc => {
                            lock (incGate) {
                                if (loc.minX < incMinX) {
                                    incMinX = loc.minX;
                                }
                                if (loc.maxX > incMaxX) {
                                    incMaxX = loc.maxX;
                                }
                                if (loc.minY < incMinY) {
                                    incMinY = loc.minY;
                                }
                                if (loc.maxY > incMaxY) {
                                    incMaxY = loc.maxY;
                                }
                            }
                        });
                    includedBox = new SelectionCache.PostBox {
                        Has = incMaxX >= 0,
                        MinX = incMinX,
                        MinY = incMinY,
                        MaxX = incMaxX,
                        MaxY = incMaxY,
                    };
                }
                bool* includedPx = zb.IncludedPx;

                // 選択。マスクを掛ける前の強度と後段の範囲を返す。強度の配列はゾーンの作業配列(zb)の
                // 持ち物で、ゾーンの終わりに返す。
                // 新しい選択(ColorZone.UsesMaterialSelection のゾーンだけ)は同じ形(SelectionResult)で返す。
                var sel = zMaterialSelected
                    ? RunMaterialSelection(run, zone, zb, zoneMaskLayer, zMixMode, zFromFull)
                    : RunSelection(run, zone, zb, zoneMaskLayer, zMixMode, sampH, sampS, sampV);
                if (sel.Served) {
                    return;   // 縮小の写しが控えから取り出し済み(FullSelectionProbe)。強さは書かない
                }
                float* strength = sel.Strength;
                _sub.Mark(SpBlurReapply);   // 新しい選択では除外を後の段が掛けるので、選択の時間がここで切れるようにする

                // マスクの契約の 1 つ目(除外の掛け直し)。含めるは ApplyInclude(再着色では RecolorStatsStage の中)。
                // 新しい選択の再着色では、統計が読み終わってから掛ける(RecolorStatsStage)。操作中の縮小の写し(Probe)が書く強さは、その再着色の入力。
                if (!zMaterialSelected || (run.SelectionOnly != null && run.SelectionOnly.Probe == null)) {
                    ApplyMaskContract(run, zone, strength, zoneMask);
                }

                // 選択だけを回すとき(SimulateSelection)は、含めるを足して強度を書いて止まる(作業配列は finally が返す)。
                if (run.SelectionOnly != null) {
                    ApplyInclude(run, zone, strength, includedPx, includedBox, null);
                    run.SelectionOnly.Write(strength, w, h, UnionBox(sel.Box, includedBox), po);
                    return;
                }

                // 再着色の段。段どうしは z で値を受け渡す(0.4.0 の計画の 3-7b)。
                var z = new ZoneState {
                    Zone = zone,
                    Buffers = zb,
                    ZoneMask = zoneMask,
                    MixMode = zMixMode,
                    MaterialSelected = zMaterialSelected,
                    MaterialColor = zMaterialColor,
                    SampS = sampS,
                    IncludedPx = includedPx,
                    IncludedBox = includedBox,
                    Strength = strength,
                    Box = sel.Box,
                    Scan = UnionBox(sel.Box, includedBox),
                };
                // 段の控え(0.5.0 の E1)。前の手と判定の入力が同じなら、判定(塗り先に依らない)を飛ばして塗りだけ回す。
                z.Memo = OpenStageMemo(run, z, sel.CacheEntryId, zoneIncludeLayer, zoneMaskLayer);
                try {
                    if (z.Memo.StatsReady) {
                        RestoreStageStrength(run, z);
                    } else {
                        AchromaSolidifyStage.Run(run, z);
                        DecontamStage.Analyze(run, z);
                        RecolorStatsStage.Analyze(run, z);
                        KeepStageStrength(run, z);
                    }
                    DecontamStage.Paint(run, z);
                    RecolorStatsStage.Run(run, z);
                    MixtureBandStage.Run(run, z);
                    SheetPaddingStage.Analyze(run, z);
                    ComposeStage.Run(run, z);
                    AchromaFringeStage.Run(run, z);
                    SheetPaddingStage.Paint(run, z);
                    CloseStageMemo(run, z, sel.CacheEntryId);
                } finally {
                    // 例外で抜けたときは控えを手放す(選択キャッシュへは戻さない)。下のゾーンは回らない。
                    z.Memo?.Release();
                    z.Memo = null;
                }

                if (run.Debug != null) {
                    RecolorBranchRecorder.Record(run, z);
                }
                run.PerfZones[run.PerfCount++] = new ZonePerfEntry(zone.id, TicksToMs(Stopwatch.GetTimestamp() - _tZone));
            } finally {
                zb.ReturnAll();
            }
        }
    }
}
