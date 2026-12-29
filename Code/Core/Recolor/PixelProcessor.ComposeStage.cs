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
                bool* includedPx = z.IncludedPx;
                var aaMaskLocal = z.AaMask;
                var decontaminatedLocal = z.Decontaminated;
                // 占有率(ゾーンが 1 つなら null で、読む値はいつも 0。そのときは「占有が 0.001 を超えたか」だけを
                // claimedFlag へ書く。どちらも書く値・判定は同じ式。RunBuffers.ClaimedFlag)
                var claimedLocal = run.Buf.Claimed;
                var claimedFlag = run.Buf.ClaimedFlag;
                var rcParams = z.Params;
                float zRegLmid = z.RegLmid;
                ushort* zRegRefs = z.RegRefs;
                float[] refMid = ComponentRef.Mid, refUp = ComponentRef.Up;
                int rcMinX = z.RcMinX, rcMinY = z.RcMinY, rcMaxX = z.RcMaxX, rcMaxY = z.RcMaxY;
                // 混色の割合は、並び(StageMemo.Mix)を行ごとに左から引く。混色の画素の色も、並びと同じ順にある。
                int* mixRows = z.Memo.MixRows != null ? z.Memo.MixRows.Items : null;
                MixPaint* mixList = mixRows != null ? z.Memo.Mix.Items : null;
                int mixMinY = z.Memo.MixMinY;
                // 新しい選択の色移りの升の画素は、升の式で塗る(MaterialMap.TintCell)。
                PaintPixels paint = PaintPixelsOf(run, z);
                bool tintActive = paint.Active;

                // 再着色色は画素の色(RGBA と色から求めた V)とゾーン定数だけで決まる。成分別 L マップ
                // (無彩パス)を使わないゾーンでは色ごとに 1 回だけ求めて配る。表の大きさが再着色の
                // 範囲より大きい(小さなロゴ等)ときは画素ごとに求めたほうが安いので使わない。
                Color32* palRecolored = null;
                if (palette != null && zRegRefs == null && rcMaxX >= 0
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
                            outRc[k] = RecolorPixel(c.r, c.g, c.b, pV[k], (float)(c.a / 255f), in rcParamsLocal, lmid, AchromaFormOffset);
                        }
                    });
                    palRecolored = outRc;
                }
                // デコンタミの縁の色 d = α·T + (1−α)·背景 を、前景を内側と同じ写し方に通した d′ = d + α·(T_eff − T) へ
                // 差し替える(点検 D-16。EdgeForeground)。T_eff は画素ごとに、内側と同じく成分の地図の白側の余白で決める
                // (ゾーンで 1 つにすると、白のべた塗りで縁だけ 0.84 に止まって輪になる)。
                var edgeFg = aaMaskLocal != null ? new EdgeForeground(z.MaterialColor) : default;
                float edgeTR = (float)(zone.targetColor.r * 255f), edgeTG = (float)(zone.targetColor.g * 255f), edgeTB = (float)(zone.targetColor.b * 255f);
                int* palIdxRecolor = palette != null ? palette.Index : null;
                // 色ごとの表を作れないゾーン(成分別 L マップあり)は、スレッドごとのメモで使い回す。
                int recolorMemoEpoch = palette != null && palRecolored == null && rcMaxX >= 0
                    ? NextRecolorMemoEpoch() : 0;
                // rcMaxX<0 はマッチ画素なし → 全画素 continue で何もしないのと同じ(出力不変)。
                if (rcMaxX >= 0) {
                    RowLoop.For(rcMinY, rcMaxY + 1, po, () => tintActive && zRegRefs == null ? TintMemo.Rent() : default, (y, tintMemo) => {
                        int rowOff = y * w;
                        long lastTintKey = -1L;
                        float lastTintMid = float.NaN, lastTintUp = float.NaN;
                        TintDelta lastTint = default;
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
                            // 色移りの升の画素は、混色帯・淡い地・縁の置き換えでなく、下の升の式で塗る(二重に掛けない。割合が 1 の画素は、ふつうの塗り替え)。
                            bool tintPx = tintActive && paint.IsTint(i);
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
                                s = (float)(maRaw - MixSelfBase);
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
                            float room = (float)(1f - claimedNow);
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
                                        pixels[i] = AddScaledDelta(pixels[i], mt, mo, (float)(a / ma));
                                    }
                                    SetClaimed(claimedLocal, claimedFlag, i, Mathf.Min(1f, (float)(claimedNow + a)));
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
                                float ea = (float)(decon.a / 255f);
                                if (ea > 0f) {
                                    float edgeUp = zRegRefs != null && zRegRefs[i] != ComponentRef.None ? refUp[zRegRefs[i]] : AchromaFormOffset;
                                    if (!(edgeUp == lastEdgeUp)) {
                                        Color32 te = edgeFg.Target(in rcParams, edgeUp);
                                        edgeDR = (float)(te.r - edgeTR); edgeDG = (float)(te.g - edgeTG); edgeDB = (float)(te.b - edgeTB);
                                        lastEdgeUp = edgeUp;
                                    }
                                    decon = new Color32(
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(decon.r + (float)(ea * edgeDR))), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(decon.g + (float)(ea * edgeDG))), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(decon.b + (float)(ea * edgeDB))), 0, 255),
                                        decon.a);
                                }
                                decon.a = originalPixels[i].a;
                                // 淡い地の色み(pgSelf)は、同じ縁の値へ強さ s のぶんだけ寄せる(元の塗りより遠くへは行かない)。
                                if (room >= 0.999f) {
                                    pixels[i] = pgSelf ? FloatOps.Lerp(originalPixels[i], decon, s) : decon;
                                } else if (ea > 0f) {
                                    float a = ea < room ? ea : room;
                                    pixels[i] = AddScaledDelta(pixels[i], decon, originalPixels[i], pgSelf ? (float)((float)(a / ea) * s) : (float)(a / ea));
                                    SetClaimed(claimedLocal, claimedFlag, i, Mathf.Min(1f, (float)(claimedNow + a)));
                                    continue;
                                } else {
                                    continue;
                                }
                                SetClaimed(claimedLocal, claimedFlag, i,
                                    claimedLocal != null ? Mathf.Min(1f, (float)(claimedNow + ea)) : 1f);
                                continue;
                            }
                            Color32 op = originalPixels[i];
                            float alpha = (float)(op.a / 255f);
                            int regRef = zRegRefs != null ? zRegRefs[i] : ComponentRef.None;
                            float regMid = regRef != ComponentRef.None ? refMid[regRef] : zRegLmid;
                            float regUp = regRef != ComponentRef.None ? refUp[regRef] : AchromaFormOffset;
                            // 色移りの升の画素 p(強さ s): 選んだ側の色 F を塗り先へ写して混ぜ直す。out = p + s·(R(F) − F)。
                            // ぼかしの升は、その画素自身の塗り替えを強さのぶんだけ混ぜる(塗る面の側とも段なしに続く)ので、下のふつうの経路で塗る。
                            // 割合が 1 の画素も同じ: 色みが F と同じか F より濃く、白は混ざっていない(F は囲む領域の平均なので、隣に淡い縁があると、本当の布より淡い)。F の差だけを足すと、
                            // すぐ隣の、選んだ領域の画素より塗りが足りず、元の色が点々と残る。
                            if (tintPx && !paint.CellAt(i).IsBlend && paint.CellAt(i).ShareOf(op) < 1f) {
                                TintDelta td;
                                long key = ((long)paint.LabelAt(i) << 32) | ((long)((op.r << 16) | (op.g << 8) | op.b) << 8) | op.a;
                                if (tintMemo.Active) {
                                    td = tintMemo.Get(key, in paint.CellAt(i), op, in rcParams, regMid, regUp);
                                } else if (key == lastTintKey && regMid == lastTintMid && regUp == lastTintUp) {
                                    td = lastTint;
                                } else {
                                    td = ComputeTintDelta(in paint.CellAt(i), op, in rcParams, regMid, regUp);
                                    lastTintKey = key; lastTintMid = regMid; lastTintUp = regUp; lastTint = td;
                                }
                                if (td.Valid) {
                                    if (includedPx != null && includedPx[i]) {
                                        td = WholeTintDelta(td, in paint.CellAt(i), op, in rcParams, regMid, regUp);
                                    }
                                    Color32 baseColor = topMost ? op : pixels[i];
                                    pixels[i] = new Color32(
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(baseColor.r + (float)(es * td.R))), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(baseColor.g + (float)(es * td.G))), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(baseColor.b + (float)(es * td.B))), 0, 255),
                                        (byte)Mathf.Clamp(Mathf.RoundToInt((float)(baseColor.a + (float)(es * td.A))), 0, 255));
                                    SetClaimed(claimedLocal, claimedFlag, i, es >= 1f ? 1f : Mathf.Min(1f, (float)(claimedNow + es)));
                                    continue;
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
                                pixels[i] = es >= 0.999f ? recolored : FloatOps.Lerp(pgSelf ? op : pixels[i], recolored, es);
                            } else {
                                // 下位ゾーン: front-to-back over。透明な残り領域へ es 分だけ色を充填する。
                                // pixels[i] += (recolored - original) * es （上位が置いた色は保持される）。
                                Color32 cur = pixels[i];
                                pixels[i] = new Color32(
                                    (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.r + (float)((recolored.r - op.r) * es))), 0, 255),
                                    (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.g + (float)((recolored.g - op.g) * es))), 0, 255),
                                    (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.b + (float)((recolored.b - op.b) * es))), 0, 255),
                                    (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.a + (float)((recolored.a - op.a) * es))), 0, 255));
                            }
                            SetClaimed(claimedLocal, claimedFlag, i, es >= 1f ? 1f : Mathf.Min(1f, (float)(claimedNow + es)));
                        }
                        return tintMemo;
                    }, tintMemo => tintMemo.Return());
                }
                _sub.Mark(SpRecolorLoop);
                debug?.RecordStage(zone.id, DebugStages.Recolor, ToManaged(strength, len), w, h);
            }
        }

        // 色移りの升の、選んだ側の色 F の塗り替えの差 D = R(F) − F(RGB と α)。Valid が偽なら F が画素と同じ色で、ふつうの経路(画素そのものの再着色)に戻す。
        private struct TintDelta {
            public bool Valid;
            public float R, G, B, A;
        }

        // 升 cell の画素 op の差 D: F を四捨五入した RGB を再着色の核に通した R(F) − F。V は F の最大成分 / 255、α・地色基準 L・白側の余白はその画素のもの。
        private static TintDelta ComputeTintDelta(in MaterialMap.TintCell cell, Color32 op, in RecolorParams p, float regMid, float regUp) {
            TintDelta d = default;
            int ir = Mathf.Clamp(Mathf.RoundToInt(cell.R), 0, 255), ig = Mathf.Clamp(Mathf.RoundToInt(cell.G), 0, 255), ib = Mathf.Clamp(Mathf.RoundToInt(cell.B), 0, 255);
            if (ir == op.r && ig == op.g && ib == op.b) {
                return d;
            }
            float v = (float)(Mathf.Max(ir, Mathf.Max(ig, ib)) / 255f);
            Color32 rf = RecolorPixel((byte)ir, (byte)ig, (byte)ib, v, (float)(op.a / 255f), in p, regMid, regUp);
            d.Valid = true;
            d.R = rf.r - ir;
            d.G = rf.g - ig;
            d.B = rf.b - ib;
            d.A = rf.a - op.a;
            return d;
        }

        // 「ここも塗る」で足した升の画素 op(強さは 1 に上書きされている)の差。tint は F の差 D。画素は「F が share・残りの色 Q が 1 − share」の混ざりなので、
        // F の分には D を、Q の分には Q 自身の塗り替えを足す: share·D + (1 − share)·(R(Q) − Q)。D だけを強さ 1 で足すと、F が混ざっていない
        // 白い文字に差を丸ごと足して、元にも塗り先にも無い色になる(青い帯の白い文字を赤へ塗ると黄色)。
        private static TintDelta WholeTintDelta(TintDelta tint, in MaterialMap.TintCell cell, Color32 op, in RecolorParams p, float regMid, float regUp) {
            float share = cell.ShareOf(op), rest = (float)(1f - share);     // 割合が 1 の画素は、ここへ来ない
            int qr = Mathf.Clamp(Mathf.RoundToInt((float)((float)(op.r - (float)(share * cell.R)) / rest)), 0, 255);
            int qg = Mathf.Clamp(Mathf.RoundToInt((float)((float)(op.g - (float)(share * cell.G)) / rest)), 0, 255);
            int qb = Mathf.Clamp(Mathf.RoundToInt((float)((float)(op.b - (float)(share * cell.B)) / rest)), 0, 255);
            float v = (float)(Mathf.Max(qr, Mathf.Max(qg, qb)) / 255f);
            Color32 rq = RecolorPixel((byte)qr, (byte)qg, (byte)qb, v, (float)(op.a / 255f), in p, regMid, regUp);
            tint.R = (float)(share * tint.R) + (float)(rest * (rq.r - qr));
            tint.G = (float)(share * tint.G) + (float)(rest * (rq.g - qg));
            tint.B = (float)(share * tint.B) + (float)(rest * (rq.b - qb));
            tint.A = (float)(share * tint.A) + (float)(rest * (rq.a - op.a));
            return tint;
        }

        // 升の差の控え(スレッドごとに 1 つ。成分別 L マップが無いゾーンだけ: 同じ升・同じ色なら差は同じ)。衝突したら計算し直して上書きするだけ。
        // 中身(1 本 100KB を超える)は作業配列のプールから借りる。管理配列で作ると、色や許容範囲を動かしている間、コマごとに
        // 2MB 近くが Mono のヒープに積もり、1 秒に 1 回ほど GC が回って、そのコマだけ 20〜30ms 遅れた(2026-12-24)。
        private readonly struct TintMemo {
            private const int TintSlots = 4096;
            private readonly long* _keys;
            private readonly TintDelta* _values;

            private TintMemo(byte* buffer) {
                _keys = (long*)buffer;
                _values = (TintDelta*)(_keys + TintSlots);
                new System.Span<long>(_keys, TintSlots).Fill(-1L);
            }

            public bool Active => _keys != null;

            public static TintMemo Rent() => new TintMemo(s_bytePool.Rent(TintSlots * (sizeof(long) + sizeof(TintDelta))));

            public void Return() {
                if (Active) {
                    s_bytePool.Return((byte*)_keys);
                }
            }

            public TintDelta Get(long key, in MaterialMap.TintCell cell, Color32 op, in RecolorParams p, float regMid, float regUp) {
                int slot = (int)(((uint)key * 2654435761u) ^ (uint)(key >> 32) * 40503u ^ (uint)(key >> 12)) & (TintSlots - 1);
                if (_keys[slot] == key) {
                    return _values[slot];
                }
                TintDelta d = ComputeTintDelta(in cell, op, in p, regMid, regUp);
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
                (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.r + (float)((to.r - from.r) * k))), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.g + (float)((to.g - from.g) * k))), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt((float)(cur.b + (float)((to.b - from.b) * k))), 0, 255),
                cur.a);
    }
}
