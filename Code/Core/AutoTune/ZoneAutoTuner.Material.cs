// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class ZoneAutoTuner {
        /// <summary>導出診断(<see cref="TuneResult.evidenceDiag"/>): 新しい選択(T5)の自動調整で、AI 提案を投票に使った。</summary>
        internal const string MaterialDiag = "material";
        /// <summary>導出診断: 新しい選択(T5)の自動調整で、AI 提案が無かった(素材はクリックの領域だけで決めた)。</summary>
        internal const string MaterialDiagNoEvidence = "material no-evidence";

        /// <summary>
        /// 新しい選択(<see cref="ColorZone.UsesMaterialSelection"/>)の自動調整の結果。素材を決めて、スポイト色を
        /// (クリックの色がその素材の色でないときだけ)素材の地色へ、スポイト位置をその領域へ移し、AI 提案から素材の内側を絞る管を作る
        /// (<see cref="MaterialMap.TuneZone"/>)。模様保持は旧の自動調整と同じ式で導く。旧の導出のほかの項目(許容範囲の切り詰め・彩度の天井など)は
        /// 導かず、ゾーンの今の値のまま。
        /// </summary>
        internal sealed class MaterialTune {
            public Color sampleColor;
            public Vector2 sampleUV;
            public float[] tube;
            public int[] seenColors;
            public int[] spreadColors;
            public float tolerance;
            /// <summary>模様保持。旧の自動調整と同じ式(<see cref="ValueBlendFor(Color, Color)"/>。スポイト色と塗り先の明るさの差だけを見る)。</summary>
            public float valueBlend;

            /// <summary>模様保持だけを差し替えた写し(塗り先を変えて導き直した値と比べるとき)。</summary>
            public MaterialTune WithValueBlend(float value) {
                var copy = (MaterialTune)MemberwiseClone();
                copy.valueBlend = value;
                return copy;
            }

            /// <summary>T5 の <see cref="MaterialMap.TuneZone"/> がゾーンへ書く項目と同じものを書く(内部サンプルは空にする)。</summary>
            public void ApplyTo(ColorZone zone) {
                zone.sampleColor = sampleColor;
                zone.sampleUV = sampleUV;
                zone.materialTube = tube;
                zone.materialSeenColors = seenColors;
                zone.materialSpreadColors = spreadColors;
                zone.tolerance = tolerance;
                zone.valueBlend = valueBlend;
                // 導いた模様保持を覚える(手で触っていなければ、塗り先を変えたときに導き直す。ZoneEdits.SetTarget)。
                zone.derivedValueBlend = valueBlend;
                zone.extraSamples = new List<Color>();
            }
        }

        /// <summary>
        /// 新しい選択(T5)の自動調整。evidence は AI 提案(下原点 evW×evH。無ければ null)。解析と同じく背景のスレッドで呼んでよい。
        /// selections があれば、その中の地図を使い回す(無ければ作って入れる。流れ専用のキャッシュ。終わった後に塗る側へ引き渡す)。
        /// 結果は <see cref="TuneResult.material"/> に入り、<see cref="TuneResult.ApplyTo"/> はそれだけを当てる。
        /// </summary>
        internal static TuneResult AnalyzeByMaterial(Color32* pixels, int width, int height, ColorZone zone,
            bool* evidence, int evW, int evH, CancellationToken ct, SelectionCache selections = null, ClothArea cloth = default) {
            ct.ThrowIfCancellationRequested();
            var tuned = zone.Clone();
            PixelProcessor.TuneZoneByMaterial(pixels, width, height, tuned, evidence, evW, evH, selections, ct, cloth);
            ct.ThrowIfCancellationRequested();
            return new TuneResult {
                material = new MaterialTune {
                    sampleColor = tuned.sampleColor,
                    sampleUV = tuned.sampleUV,
                    tube = tuned.materialTube,
                    seenColors = tuned.materialSeenColors,
                    spreadColors = tuned.materialSpreadColors,
                    tolerance = tuned.tolerance,
                    valueBlend = ValueBlendFor(tuned.sampleColor, tuned.targetColor),
                },
                overwrittenSettings = PreviewOverwrittenSettings(zone),
                autoSamples = new List<Color>(),
                evidenceDiag = evidence != null ? MaterialDiag : MaterialDiagNoEvidence,
            };
        }
    }
}
