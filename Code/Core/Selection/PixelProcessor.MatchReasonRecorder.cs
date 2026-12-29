// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 照合の段の後に、デバッグの記録があるときだけ呼ぶ観察者。各画素の強さが照合のどの関門で決まったか
        /// (<see cref="MatchReason"/>)を記録する。
        /// <para>
        /// 関門の判定は照合そのもの(<see cref="ColorZone.Matcher.GetMatchScoresPrecomputedHSV"/> に reason を渡す)が書く。
        /// ここは照合のループ(<see cref="RunSelection"/>)と同じ道筋(除外 → 量子化のならし → 色の表 → 画素ごと)で、
        /// 同じ関数を reason 付きで呼び直すだけで、関門の論理を写さない。色の表の経路は色ごとに 1 回呼び、画素は表から引く。
        /// 照合のループは変えない(記録が無いときの速さに効かない)。
        /// </para>
        /// 呼び直した強さが照合の段の強さと 1 画素でも合わなければ、その画素を <see cref="MatchReason.Inconsistent"/> にする
        /// (道筋が照合のループとずれたことが記録の上で分かる)。
        /// </summary>
        private static class MatchReasonRecorder {
            internal static void Record(RunContext run, ColorZone zone, ColorZone.Matcher matcher,
                PalMatchEntry* palMatch, float* strength, ulong* zoneMask, bool[] exRows) {
                int w = run.W, h = run.H, len = run.Len;
                Color32* originalPixels = run.Original;
                var po = run.Po;
                var palette = run.Palette;
                float* pixH = run.PixH, pixS = run.PixS, pixV = run.PixV;
                int* pixIdx = run.PixIdx;
                ulong* commonMask = run.CommonBits;
                int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
                int maskW = run.MaskW;
                bool colorPick = zone.mode == SelectionMode.ColorPick;
                float tolerance = zone.tolerance;

                byte* reasons = s_bytePool.Rent(len);
                byte* palReason = null;
                try {
                    if (palMatch != null) {
                        int pc = palette.Count;
                        palReason = s_bytePool.Rent(pc);
                        Color32* pCol = palette.Colors;
                        float* pH = palette.H, pS = palette.S, pV = palette.V;
                        byte* outReason = palReason;
                        ForEachPaletteChunk(pc, po, (k0, k1) => {
                            for (int k = k0; k < k1; k++) {
                                byte r = 0;
                                matcher.GetMatchScoresPrecomputedHSV(pH[k], pS[k], pV[k], (Color)pCol[k],
                                    0, 0, w, h, out float ks, out _, out _, &r);
                                outReason[k] = ks == palMatch[k].Strength ? r : (byte)MatchReason.Inconsistent;
                            }
                        });
                    }
                    int* palIdx = palette != null ? palette.Index : null;
                    byte* palReasonLocal = palReason;
                    byte* reasonsLocal = reasons;
                    Parallel.For(0, h, po, y => {
                        int rowOff = y * w;
                        bool rowMayExclude = exRows != null && exRows[maskRowBase[y] / maskW];
                        for (int x = 0; x < w; x++) {
                            int i = rowOff + x;
                            if (rowMayExclude && IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask)) {
                                reasonsLocal[i] = (byte)MatchReason.Excluded;
                                continue;
                            }
                            byte r = 0;
                            float s;
                            PalMatchEntry* pm = palMatch != null ? palMatch + palIdx[i] : null;
                            if (colorPick
                                && (pm == null || pm->QuantMay)
                                && TryQuantSmoothedColor(originalPixels, x, y, w, h, tolerance, out Color qc)) {
                                FloatOps.RgbToHsv(qc, out float qh, out float qs, out float qv);
                                matcher.GetMatchScoresPrecomputedHSV(qh, qs, qv, qc, x, y, w, h,
                                    out s, out _, out _, &r);
                                r |= (byte)MatchReason.QuantSmoothedFlag;
                            } else if (pm != null) {
                                s = pm->Strength;
                                r = palReasonLocal[palIdx[i]];
                            } else {
                                matcher.GetMatchScoresPrecomputedHSV(pixH[HsvSlot(pixIdx, i)], pixS[HsvSlot(pixIdx, i)],
                                    pixV[HsvSlot(pixIdx, i)], (Color)originalPixels[i], x, y, w, h, out s, out _, out _, &r);
                            }
                            reasonsLocal[i] = s == strength[i] ? r : (byte)MatchReason.Inconsistent;
                        }
                    });
                    run.Debug.RecordMatchReasons(zone.id, ToManaged(reasons, len), w, h);
                } finally {
                    if (palReason != null) {
                        s_bytePool.Return(palReason);
                    }
                    s_bytePool.Return(reasons);
                }
            }
        }
    }
}
