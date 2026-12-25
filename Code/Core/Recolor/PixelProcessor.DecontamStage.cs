// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 再着色の段の 2 つ目「デコンタミ」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。AA 境界の画素を α 分解して新色で再合成した色を作る(<see cref="ZoneState.AaMask"/>・
        /// <see cref="ZoneState.Decontaminated"/>。設定が無効なら null のまま)。
        /// 判定(<see cref="Analyze"/>。強さを固め、縁の画素を段の控えに並べる。塗り先を読まない)と塗り(<see cref="Paint"/>。
        /// 縁の色を塗り先で書く)に分けてある(0.5.0 の E3。控えがそろっていれば判定は回らない。E1)。
        /// </summary>
        private static class DecontamStage {
            internal static void Analyze(RunContext run, ZoneState z) {
                if (!run.UseDecontamination) {
                    return;
                }
                // 新しい選択では、この段は内部の強さを 1 に固めるだけ。元の解像度の選択を縮めた強さ(操作中のコマ)は塗る画素の割合なので、固めない(AchromaSolidifyStage と同じ)。
                if (z.Buffers.BandFromFull) {
                    return;
                }
                // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
                int w = run.W, h = run.H, len = run.Len;
                Color32* originalPixels = run.Original;
                var po = run.Po;
                var cancellationToken = run.Ct;
                ulong* commonMask = run.CommonBits;
                int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
                int decontaminationRadius = run.DecontaminationRadius;
                var _sub = run.Sub;
                var zone = z.Zone;
                ulong* zoneMask = z.ZoneMask;
                bool zMixMode = z.MixMode;
                float* strength = z.Strength;
                bool hasPostBox = z.Box.Has;
                int ppMinX = z.Box.MinX, ppMinY = z.Box.MinY, ppMaxX = z.Box.MaxX, ppMaxY = z.Box.MaxY;

                // 3b. AA 境界の α 分解（オプション）：strength が 0 < s < interiorThreshold の
                //     ピクセルを「α×FG + (1-α)×BG」と見て元テクスチャの合成を逆算し、
                //     新色で再合成する。halo（薄汚れた中間色）を構造的に除去する。
                // ここは判定: 強さを固め、α 分解する縁の画素を並べる。混色帯モード(solidifyOnly)では α 分解をしない
                // (内部を固めるだけ)ので並びは作らない。
                // 内部固め(上)が無彩ターゲットの内部を均一化したので、旧 AA フィデリティ修正の
                // interior_threshold=1.01(全画素 α 再合成)は不要(むしろ内部を背景色で再合成して
                // 段差を復活させる)。常に通常閾値で AA 縁だけをデコンタミする。
                float effInteriorThreshold = DecontaminationInteriorThreshold;
                // 除外マスク画素は strength=0 だが「背景」ではない(サンプル同色の保護パーツで
                // あり得る)。BG ドナーに入れると推定色がサンプル色で汚染され、マスク境界の外側に
                // 誤色の点ノイズを塗るため、位置を渡してドナーから隠す(マスク中立化)。
                // 新しい選択の強さは除外を掛ける前のものなので、強さ 0 の画素は除外に依らず背景(隠さない)。
                bool* deconExcluded = null;
                if (!z.MaterialSelected && (commonMask != null || zoneMask != null)) {
                    deconExcluded = z.Buffers.MaskExcludedOrRent(len);
                    // デコンタミが除外フラグを読むのは BG ドナー範囲(後段 bbox ± radius)だけ
                    // なので、そこだけ埋める。範囲外は読まれない=出力ビット不変
                    // (バッファはこのゾーンの後の段も使うが、どの段も自分の読む範囲を必ず埋める)。
                    int exY0 = Mathf.Max(0, ppMinY - decontaminationRadius);
                    int exY1 = Mathf.Min(h - 1, ppMaxY + decontaminationRadius);
                    int exX0 = Mathf.Max(0, ppMinX - decontaminationRadius);
                    int exX1 = Mathf.Min(w - 1, ppMaxX + decontaminationRadius);
                    if (hasPostBox) {
                        FillExcludedRect(deconExcluded, w, exX0, exY0, exX1, exY1,
                            maskColOf, maskRowBase, commonMask, zoneMask, po);
                    }
                }
                // 後段 bbox(ppMin/Max)を渡してデコンタミを実マッチ範囲に限定する。α 分解が
                // 触るのは 0<strength<threshold の画素だけ=定義上この bbox 内なので出力ビット不変。
                _sub.Mark(SpDecontamExcl);
                // 新しい選択では、縁は混色の段が、部品ごとの明るさが決まった後に、近くの素材の色で塗る(AnalyzeShareEdges)。ここは内部を固めるだけ。
                using (var builder = zMixMode || z.MaterialSelected ? null : new PaintListBuilder<EdgePaint>()) {
                    // 前景の色は素材の色(新しい選択では素材の地図の地色。旧の選択ではスポイト色。ZoneState.MaterialColor)。
                    DecontaminateAaBoundary(originalPixels, strength, w, h,
                        z.MaterialColor,
                        decontaminationRadius, effInteriorThreshold,
                        builder, hasPostBox, cancellationToken,
                        deconExcluded, ppMinX, ppMinY, ppMaxX, ppMaxY,
                        solidifyOnly: zMixMode || z.MaterialSelected, interiorMix: MaterialBandOf(run, z), shares: z.MaterialSelected);
                    z.Memo.Decontam = builder?.Build();
                }
                _sub.Mark(SpDecontam);
            }

            internal static void Paint(RunContext run, ZoneState z) {
                int w = run.W, h = run.H, len = run.Len;
                var debug = run.Debug;
                var _phaseTicks = run.PhaseTicks;
                long _tp = run.Tp;
                var zone = z.Zone;
                bool zMixMode = z.MixMode;
                float* strength = z.Strength;

                bool* aaMask = null;
                Color32* decontaminatedPixels = null;
                if (run.UseDecontamination) {
                    // 塗り(塗り先で決まる最後の式)。ゾーンの作業配列として借りる(ゾーンの終わりに返す。ZoneBuffers)。
                    // 中身は不定で、AA 縁の印は塗りが全域を消してから立て、塗る色は印を付けた画素と混色帯の対象にだけ
                    // 書いてから読む。混色帯モードでは印は 1 つも立たないので借りずに null(合成の段は「全部 false」と同じに
                    // 読む。4K で 16MB。性能の候補 K4)。デバッグの記録があるときだけは、記録の中身(全部 false の印)を
                    // 変えないよう従来どおり借りる。
                    if ((!zMixMode && !z.MaterialSelected) || debug != null) {
                        aaMask = z.Buffers.DecontamAaMask = s_boolPool.Rent(len);
                    }
                    // 混色帯モードと新しい選択では、縁の色は混色の段が、塗る画素の数だけ借りて書く(MixtureBandStage)。
                    if (!zMixMode && !z.MaterialSelected) {
                        decontaminatedPixels = z.Buffers.DecontamPixels = s_color32Pool.Rent(len);
                    }
                    PaintDecontamination(z.Memo.Decontam, aaMask, decontaminatedPixels, len, zone.targetColor, run.Po);
                    run.Sub.Mark(SpDecontam);
                    debug?.RecordDecontamination(zone.id, ToManaged(aaMask, len), w, h);
                    // α 分解は、背景が実質無い画素の強さを 1 にする(選択の内部とみなす)ので、強さも記録する。
                    debug?.RecordStage(zone.id, DebugStages.Decontaminate, ToManaged(strength, len), w, h);
                }

                _phaseTicks[PhDecontam] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

                z.AaMask = aaMask;
                z.Decontaminated = decontaminatedPixels;
                run.Tp = _tp;
            }
        }
    }
}
