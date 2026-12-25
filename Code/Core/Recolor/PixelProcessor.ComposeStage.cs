// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // 占有率を書く(ゾーンが 1 つのときは、フチ消しが見る「0.001 を超えたか」だけを書く。RunBuffers.ClaimedFlag)。
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void SetClaimed(float* claimed, bool* claimedFlag, int i, float v) {
            if (claimed != null) {
                claimed[i] = v;
            } else if (claimedFlag != null) {
                claimedFlag[i] = v > ClaimedFlagThreshold;
            }
        }

        // 無彩のフチ消しが「上位ゾーン(と同じゾーンの合成)が占有した」とみなす占有率(AnalyzeAchromaFringe)。
        private const float ClaimedFlagThreshold = 0.001f;

        /// <summary>
        /// 再着色の段の 5 つ目「合成」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。再着色の範囲の画素ごとに、再着色の核(<see cref="RecolorPixel"/>。色の表があれば色ごとの表か
        /// スレッドごとのメモで使い回す)が出した色を、強度・占有率・デコンタミ・混色帯に従って出力へ重ねる。
        /// </summary>
        private static class ComposeStage {
            internal static void Run(RunContext run, ZoneState z) {
                // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
                int w = run.W, h = run.H, len = run.Len;
                Color32* pixels = run.Pixels;
                Color32* originalPixels = run.Original;
                var po = run.Po;
                var palette = run.Palette;
                float* pixV = run.PixV;
                int* pixIdx = run.PixIdx;
                var debug = run.Debug;
                var _sub = run.Sub;
                var zone = z.Zone;
                float* strength = z.Strength;
                var strengthForRecolor = strength;
                var aaMaskLocal = z.AaMask;
                var decontaminatedLocal = z.Decontaminated;
                // 占有率(ゾーンが 1 つなら null で、読む値はいつも 0。そのときは「占有が 0.001 を超えたか」だけを
                // claimedFlag へ書く。どちらも書く値・判定は同じ式。RunBuffers.ClaimedFlag)
                var claimedLocal = run.Buf.Claimed;
                var claimedFlag = run.Buf.ClaimedFlag;
                var rcParams = z.Params;
                float zRegLmid = z.RegLmid;
                float* zRegMidMap = z.RegMidMap;
                float* zRegUpMap = z.RegUpMap;
                int rcMinX = z.RcMinX, rcMinY = z.RcMinY, rcMaxX = z.RcMaxX, rcMaxY = z.RcMaxY;
                // 混色の割合は、並び(StageMemo.Mix)を行ごとに左から引く。混色の画素の色も、並びと同じ順にある。
                int* mixRows = z.Memo.MixRows != null ? z.Memo.MixRows.Items : null;
                MixPaint* mixList = mixRows != null ? z.Memo.Mix.Items : null;
                int mixMinY = z.Memo.MixMinY;
                // 境の帯(新しい選択)の選んでいない升の画素は、混ぜ直す。
                BandPixels band = MaterialBandOf(run, z, needSources: rcMaxX >= 0);
                bool remixActive = band.Active;
                // 帯の升の画素の F(選んだ側の色)は、選択の段と同じ組の控え((領域, 色) → F)から引く。色だけ変えた手では同じ帯なので、
                // F の計算(近くの領域の数だけ exp)をやり直さない。控えが無い帯(組が多すぎる)だけ画素ごとに計算する。参照はこのメソッドの終わりで返す。
                using SoftEdgePairMemo remixPairs = remixActive && band.Sources == null && rcMaxX >= 0 ? band.Map.AcquireSoftPairs(band.Edge, (byte*)originalPixels, w, h) : null;

                // 再着色色は画素の色(RGBA と色から求めた V)とゾーン定数だけで決まる。成分別 L マップ
                // (無彩パス)を使わないゾーンでは色ごとに 1 回だけ求めて配る。表の大きさが再着色の
                // 範囲より大きい(小さなロゴ等)ときは画素ごとに求めたほうが安いので使わない。
                Color32* palRecolored = null;
                if (palette != null && zRegMidMap == null && rcMaxX >= 0
                    && (long)palette.Count * 2 <= (long)(rcMaxX - rcMinX + 1) * (rcMaxY - rcMinY + 1)) {
                    int pc = palette.Count;
                    // 表(色の数の長さ)はプールから借り、ゾーンの終わりに返す(0.4.0 の 3-12。管理配列だと
                    // ゾーンを処理するたびに Mono のヒープに積んでいた)。
                    Color32* outRc = z.Buffers.PalRecolored = s_color32Pool.Rent(pc);
                    Color32* pCol = palette.Colors;
                    float* pV = palette.V;
                    var rcParamsLocal = rcParams;
                    float lmid = zRegLmid;
                    ForEachPaletteChunk(pc, po, (k0, k1) => {
                        for (int k = k0; k < k1; k++) {
                            Color32 c = pCol[k];
                            outRc[k] = RecolorPixel(c.r, c.g, c.b, pV[k], c.a / 255f, in rcParamsLocal, lmid, AchromaFormOffset);
                        }
                    });
                    palRecolored = outRc;
                }
                // デコンタミの縁の色 d = α·T + (1−α)·背景 を、前景を内側と同じ写し方に通した d′ = d + α·(T_eff − T) へ
                // 差し替える(点検 D-16。EdgeForeground)。T_eff は画素ごとに、内側と同じく成分の地図の白側の余白で決める
                // (ゾーンで 1 つにすると、白のべた塗りで縁だけ 0.84 に止まって輪になる)。
                var edgeFg = aaMaskLocal != null ? new EdgeForeground(z.MaterialColor) : default;
                float edgeTR = zone.targetColor.r * 255f, edgeTG = zone.targetColor.g * 255f, edgeTB = zone.targetColor.b * 255f;
                int* palIdxRecolor = palette != null ? palette.Index : null;
                // 色ごとの表を作れないゾーン(成分別 L マップあり)は、スレッドごとのメモで使い回す。
                int recolorMemoEpoch = palette != null && palRecolored == null && rcMaxX >= 0
                    ? NextRecolorMemoEpoch() : 0;
                // rcMaxX<0 はマッチ画素なし → 全画素 continue で何もしないのと同じ(出力不変)。
                if (rcMaxX >= 0) {
                    RowLoop.For(rcMinY, rcMaxY + 1, po, () => remixActive && zRegMidMap == null ? RemixMemo.Rent() : default, (y, remixMemo) => {
                        int rowOff = y * w;
                        long lastRemixKey = -1L;
                        long lastPairKey = -1L;
                        int lastPairSlot = -1;
                        float lastRemixMid = float.NaN, lastRemixUp = float.NaN;
                        RemixDelta lastRemix = default;
                        // メモは行の初めに 1 回だけ取り出す。直前の画素と同じ(色番号, 地色基準 L)なら、その結果をそのまま使う
                        // (隣り合う画素は同じ色・同じ成分であることが多い。どちらも同じ入力で RecolorPixel を呼んだ結果)。
                        RecolorMemo memo = recolorMemoEpoch != 0 ? RecolorMemoOfThread() : null;
                        int lastId = -1;
                        float lastMid = float.NaN, lastUp = float.NaN;
                        Color32 lastOut = default;
                        // 縁の T_eff − T も、直前の縁の画素と白側の余白が同じなら使い回す(成分ごとに同じ値なので)。
                        float lastEdgeUp = float.NaN, edgeDR = 0f, edgeDG = 0f, edgeDB = 0f;
                        int mixAt = 0, mixEnd = 0, mixNext = -1;
                        if (mixRows != null) {
                            mixAt = mixRows[y - mixMinY];
                            mixEnd = mixRows[y - mixMinY + 1];
                            mixNext = mixAt < mixEnd ? mixList[mixAt].Index : -1;
                        }
                        for (int x = rcMinX; x <= rcMaxX; x++) {
                            int i = rowOff + x;
                            float s = strengthForRecolor[i];
                            // 色移りの升の画素は、混色帯・淡い地・縁の置き換えでなく、下の混ぜ直し(色移りの式)で塗る(二重に掛けない)。
                            bool tintPx = remixActive && band.IsTint(i);
                            float maRaw = -1f;
                            int mixColorAt = 0;
                            if (i == mixNext) {
                                if (!tintPx) {
                                    maRaw = mixList[mixAt].Alpha;
                                    mixColorAt = mixAt;
                                }
                                mixNext = ++mixAt < mixEnd ? mixList[mixAt].Index : -1;
                            }
                            // 淡い地の被覆率で弱めた画素: 強さの代わりに倍率でふつうの経路を塗る(縁の置き換えも使わない)。
                            bool pgSelf = false;
                            if (maRaw >= MixSelfBase) {
                                s = maRaw - MixSelfBase;
                                maRaw = -1f;
                                pgSelf = true;
                            }
                            // 解析が「素材そのもの」と判定した弱い選択の画素: 全強度で再着色する。
                            if (maRaw >= MixAsMaterial) { s = 1f; maRaw = -1f; }
                            bool mix = maRaw >= 0f;
                            if (s <= RecolorMinStrength && !mix) {
                                continue;
                            }
                            // 上位(リスト上位)ゾーンが既に占有した分を差し引いた実効強度 es。
                            // 残り(room)が無ければこのゾーンは適用しない(= 上位が排他)。
                            float claimedNow = claimedLocal != null ? claimedLocal[i] : 0f;
                            float room = 1f - claimedNow;
                            if (room <= 0.001f) {
                                continue;
                            }
                            if (mix) {
                                // 混色帯: 被覆率 α のぶんだけ、隣の素材の変化(decontaminatedLocal − 元)を足す。
                                // 占有も α だけ。残り(1−α)は背景のぶんで、下位ゾーンが自分の被覆率ぶんを重ねられる。
                                float ma = maRaw;
                                float a = ma < room ? ma : room;
                                if (a > 0f) {
                                    Color32 mo = originalPixels[i], mt = decontaminatedLocal[mixColorAt];
                                    if (a >= ma && claimedNow <= 0.0001f) {
                                        pixels[i] = mt;
                                    } else {
                                        pixels[i] = AddScaledDelta(pixels[i], mt, mo, a / ma);
                                    }
                                    SetClaimed(claimedLocal, claimedFlag, i, Mathf.Min(1f, claimedNow + a));
                                }
                                continue;
                            }
                            float es = s < room ? s : room;
                            bool topMost = claimedNow <= 0.0001f;
                            if (aaMaskLocal != null && aaMaskLocal[i] && !tintPx) {
                                // AA pixel: use decontaminated value (overrides standard mix)。
                                // a には被覆率 α が入っている(DecontamCoverageByte)ので、元の α に戻して書く。
                                // 縁は自分の被覆率 α だけ占有し、残り(背景のぶん)は下位ゾーンが塗る(混色帯と同じ規則)。
                                // 最上位(room=1)なら従来どおり完全置換。下位は混色帯と同じ形で、残りのぶんだけ変化を足す。
                                // ゾーンが 1 つ(claimedLocal が null)のときは従来どおり占有率 1 を書く(出力不変)。
                                Color32 decon = decontaminatedLocal[i];
                                float ea = decon.a / 255f;
                                if (ea > 0f) {
                                    bool edgeHasMap = zRegMidMap != null && zRegMidMap[i] >= 0f;
                                    float edgeUp = edgeHasMap && zRegUpMap != null ? zRegUpMap[i] : AchromaFormOffset;
                                    if (!(edgeUp == lastEdgeUp)) {
                                        Color32 te = edgeFg.Target(in rcParams, edgeUp);
                                        edgeDR = te.r - edgeTR; edgeDG = te.g - edgeTG; edgeDB = te.b - edgeTB;
                                        lastEdgeUp = edgeUp;
                                    }
                                    decon = new Color32(
                                        (byte)Mathf.Clamp(Mathf.RoundToInt(decon.r + ea * edgeDR), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt(decon.g + ea * edgeDG), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt(decon.b + ea * edgeDB), 0, 255),
                                        decon.a);
                                }
                                decon.a = originalPixels[i].a;
                                // 淡い地の色み(pgSelf)は、同じ縁の値へ強さ s のぶんだけ寄せる(元の塗りより遠くへは行かない)。
                                if (room >= 0.999f) {
                                    pixels[i] = pgSelf ? Color32.Lerp(originalPixels[i], decon, s) : decon;
                                } else if (ea > 0f) {
                                    float a = ea < room ? ea : room;
                                    pixels[i] = AddScaledDelta(pixels[i], decon, originalPixels[i], pgSelf ? a / ea * s : a / ea);
                                    SetClaimed(claimedLocal, claimedFlag, i, Mathf.Min(1f, claimedNow + a));
                                    continue;
                                } else {
                                    continue;
                                }
                                SetClaimed(claimedLocal, claimedFlag, i,
                                    claimedLocal != null ? Mathf.Min(1f, claimedNow + ea) : 1f);
                                continue;
                            }
                            Color32 op = originalPixels[i];
                            float alpha = op.a / 255f;
                            bool hasMapMid = zRegMidMap != null && zRegMidMap[i] >= 0f;
                            float regMid = hasMapMid ? zRegMidMap[i] : zRegLmid;
                            float regUp = hasMapMid && zRegUpMap != null ? zRegUpMap[i] : AchromaFormOffset;
                            if (remixActive && band.IsSettled(i)) {
                                int bandLabel = band.LabelAt(i);
                                {
                                    // 帯の升の画素 p(強さ s): 選んだ色 F を塗り先へ写して混ぜ直す。out = p + s·(R(F) − F)。F = p + (1 − s)·(近くの選んだ色の平均 − 選んでいない色の平均)。
                                    // F を四捨五入した色が p と同じなら(s = 1 など)、ふつうの経路(画素そのものの再着色)をそのまま使う。
                                    RemixDelta rd;
                                    long rkey = ((long)bandLabel << 32) | ((long)((op.r << 16) | (op.g << 8) | op.b) << 8) | op.a;
                                    // この画素の F の控えの置き場(色移りの升は F が塗り先と無関係な別の式なので使わない)。
                                    uint* fSlot = null;
                                    if ((band.Sources != null || remixPairs != null) && !(band.Edge.TintOn != null && band.Edge.TintOn[bandLabel])) {
                                        if (band.Sources != null) {
                                            fSlot = band.Sources + i;
                                        } else {
                                            long pairKey = SoftEdgePairMemo.KeyOf(bandLabel, op.r, op.g, op.b);
                                            if (pairKey != lastPairKey) {
                                                lastPairKey = pairKey;
                                                lastPairSlot = remixPairs.Find(pairKey);
                                            }
                                            if (lastPairSlot >= 0) {
                                                fSlot = remixPairs.SourceAt(lastPairSlot);
                                            }
                                        }
                                    }
                                    if (remixMemo.Active) {
                                        rd = remixMemo.Get(rkey, band, bandLabel, op, in rcParams, regMid, regUp, fSlot);
                                    } else if (rkey == lastRemixKey && regMid == lastRemixMid && regUp == lastRemixUp) {
                                        rd = lastRemix;
                                        if (fSlot != null && *fSlot == 0u) {
                                            *fSlot = rd.F;
                                        }
                                    } else {
                                        rd = ComputeRemixDelta(band, bandLabel, op, in rcParams, regMid, regUp, fSlot);
                                        lastRemixKey = rkey; lastRemixMid = regMid; lastRemixUp = regUp; lastRemix = rd;
                                    }
                                    if (rd.Valid) {
                                        Color32 baseColor = topMost ? op : pixels[i];
                                        pixels[i] = new Color32(
                                            (byte)Mathf.Clamp(Mathf.RoundToInt(baseColor.r + es * rd.R), 0, 255),
                                            (byte)Mathf.Clamp(Mathf.RoundToInt(baseColor.g + es * rd.G), 0, 255),
                                            (byte)Mathf.Clamp(Mathf.RoundToInt(baseColor.b + es * rd.B), 0, 255),
                                            (byte)Mathf.Clamp(Mathf.RoundToInt(baseColor.a + es * rd.A), 0, 255));
                                        SetClaimed(claimedLocal, claimedFlag, i, es >= 1f ? 1f : Mathf.Min(1f, claimedNow + es));
                                        continue;
                                    }
                                }
                            }
                            Color32 recolored;
                            if (palRecolored != null) {
                                recolored = palRecolored[palIdxRecolor[i]];
                            } else if (memo != null) {
                                int cid = palIdxRecolor[i];
                                if (cid == lastId && regMid == lastMid && regUp == lastUp) {
                                    recolored = lastOut;
                                } else {
                                    recolored = RecolorPixelMemo(memo, recolorMemoEpoch, cid, regMid, regUp,
                                        op, pixV[HsvSlot(pixIdx, i)], alpha, in rcParams);
                                    lastId = cid; lastMid = regMid; lastUp = regUp; lastOut = recolored;
                                }
                            } else {
                                recolored = RecolorPixel(
                                    op.r, op.g, op.b,
                                    pixV[HsvSlot(pixIdx, i)], alpha,
                                    in rcParams,
                                    regMid, regUp);
                            }
                            if (topMost) {
                                // 最上位の寄与(claimed≈0)。es=s なので従来挙動と完全一致し、
                                // 単一ゾーン/非重複ピクセルの出力はバイト単位で不変。
                                // 淡い地の色み(pgSelf)は元の画素から寄せる(前の段が書いた値から寄せると、全強度の塗りより遠くへ出ることがある)。
                                pixels[i] = es >= 0.999f ? recolored : Color32.Lerp(pgSelf ? op : pixels[i], recolored, es);
                            } else {
                                // 下位ゾーン: front-to-back over。透明な残り領域へ es 分だけ色を充填する。
                                // pixels[i] += (recolored - original) * es （上位が置いた色は保持される）。
                                Color32 cur = pixels[i];
                                pixels[i] = new Color32(
                                    (byte)Mathf.Clamp(Mathf.RoundToInt(cur.r + (recolored.r - op.r) * es), 0, 255),
                                    (byte)Mathf.Clamp(Mathf.RoundToInt(cur.g + (recolored.g - op.g) * es), 0, 255),
                                    (byte)Mathf.Clamp(Mathf.RoundToInt(cur.b + (recolored.b - op.b) * es), 0, 255),
                                    (byte)Mathf.Clamp(Mathf.RoundToInt(cur.a + (recolored.a - op.a) * es), 0, 255));
                            }
                            SetClaimed(claimedLocal, claimedFlag, i, es >= 1f ? 1f : Mathf.Min(1f, claimedNow + es));
                        }
                        return remixMemo;
                    }, remixMemo => remixMemo.Return());
                }
                _sub.Mark(SpRecolorLoop);
                debug?.RecordStage(zone.id, DebugStages.Recolor, ToManaged(strength, len), w, h);
            }
        }

        // 境の帯の混ぜ直しの差 D = R(F) − F(RGB と α)。Valid が偽なら F が p と同じ色で、ふつうの経路(画素そのものの再着色)に戻す。
        private struct RemixDelta {
            public bool Valid;
            public float R, G, B, A;
            /// <summary>四捨五入した F(<see cref="SoftEdgePairMemo.Pack"/>)。Valid が偽でも入る(控えへ書くため)。</summary>
            public uint F;
        }

        // 帯の升の画素 op の差 D: 選んだ側の色 F(MaterialMap.SoftEdgeSource)を四捨五入した RGB を再着色の核に通した R(F) − F。
        // V は F の最大成分 / 255、α・地色基準 L・白側の余白はその画素のもの。
        // fSlot は、この画素の F の控えの置き場(組の控えか、縮小の画素ごとの写し。無ければ null)。値があれば exp の和(SoftEdgeSource)を回さず、無ければ計算して書く。
        private static RemixDelta ComputeRemixDelta(BandPixels band, int label, Color32 op, in RecolorParams p, float regMid, float regUp, uint* fSlot) {
            RemixDelta d = default;
            int ir, ig, ib;
            uint packed = fSlot != null ? *fSlot : 0u;
            if (packed == 0u) {
                band.Map.SoftEdgeSource(band.Edge, label, op.r, op.g, op.b, out float fr, out float fg, out float fb);
                packed = SoftEdgeKernel.PackRounded(fr, fg, fb);
                if (fSlot != null) {
                    *fSlot = packed;
                }
            }
            ir = (int)((packed >> 16) & 255u);
            ig = (int)((packed >> 8) & 255u);
            ib = (int)(packed & 255u);
            d.F = packed;
            if (ir == op.r && ig == op.g && ib == op.b) {
                return d;
            }
            float v = Mathf.Max(ir, Mathf.Max(ig, ib)) / 255f;
            Color32 rf = RecolorPixel((byte)ir, (byte)ig, (byte)ib, v, op.a / 255f, in p, regMid, regUp);
            d.Valid = true;
            d.R = rf.r - ir;
            d.G = rf.g - ig;
            d.B = rf.b - ib;
            d.A = rf.a - op.a;
            return d;
        }

        // 混ぜ直しの差の控え(スレッドごとに 1 つ。成分別 L マップが無いゾーンだけ: 同じ領域・同じ色なら差は同じ)。衝突したら計算し直して上書きするだけ。
        // 中身(1 本 100KB を超える)は作業配列のプールから借りる。管理配列で作ると、色や許容範囲を動かしている間、コマごとに
        // 2MB 近くが Mono のヒープに積もり、1 秒に 1 回ほど GC が回って、そのコマだけ 20〜30ms 遅れた(2026-12-24)。
        private readonly struct RemixMemo {
            private const int RemixSlots = 4096;
            private readonly long* _keys;
            private readonly RemixDelta* _values;

            private RemixMemo(byte* buffer) {
                _keys = (long*)buffer;
                _values = (RemixDelta*)(_keys + RemixSlots);
                new System.Span<long>(_keys, RemixSlots).Fill(-1L);
            }

            public bool Active => _keys != null;

            public static RemixMemo Rent() => new RemixMemo(s_bytePool.Rent(RemixSlots * (sizeof(long) + sizeof(RemixDelta))));

            public void Return() {
                if (Active) {
                    s_bytePool.Return((byte*)_keys);
                }
            }

            public RemixDelta Get(long key, BandPixels band, int label, Color32 op, in RecolorParams p, float regMid, float regUp, uint* fSlot) {
                int slot = (int)(((uint)key * 2654435761u) ^ (uint)(key >> 32) * 40503u ^ (uint)(key >> 12)) & (RemixSlots - 1);
                if (_keys[slot] == key) {
                    RemixDelta hit = _values[slot];
                    if (fSlot != null && *fSlot == 0u) {
                        *fSlot = hit.F;
                    }
                    return hit;
                }
                RemixDelta d = ComputeRemixDelta(band, label, op, in p, regMid, regUp, fSlot);
                _keys[slot] = key;
                _values[slot] = d;
                return d;
            }
        }

        /// <summary>
        /// cur に、(to − from) の k 倍を足した色(RGB。α は cur のまま)。上のゾーンが置いた色を残して、このゾーンの
        /// 被覆率ぶんの変化だけを重ねる合成で、混色帯・デコンタミの縁・無彩のフチ消しが使う(式はここだけ)。
        /// 最上位でない通常の再着色は α も同じ形で足すので、これを使わずに合成の段に書いてある。
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static Color32 AddScaledDelta(Color32 cur, Color32 to, Color32 from, float k) =>
            new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(cur.r + (to.r - from.r) * k), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(cur.g + (to.g - from.g) * k), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(cur.b + (to.b - from.b) * k), 0, 255),
                cur.a);
    }
}
