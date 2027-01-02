// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Diagnostics;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 無彩のフチ消し(<see cref="AchromaFringeStage"/>)が走りうるか(ゾーンの設定だけで決まる条件)。無彩の重み
        /// (<see cref="ComputeAchromaWeight"/>)が効いていて、混色帯モード(<see cref="IsMixtureBandZone"/>)でないこと。
        /// 混色帯モードでは、再着色する範囲があれば帯の解析が被覆率を書く(外側の縁もそちらが塗る)ので走らず、範囲が
        /// 無ければ範囲の条件で走らない。ほかに画素で決まる条件(再着色する範囲があるか)があるので、真でも走らないことはある。
        /// フチ消しだけが読む作業配列(ゾーンが 1 つのときの占有の印 <see cref="RunBuffers.ClaimedFlag"/>)を借りるかも
        /// ここで決める(段と借りる所で条件がずれると、借りずに読む・読まないのに借りる)。
        /// </summary>
        private static bool AchromaFringeMayRun(float achromaWeight, bool mixMode) =>
            achromaWeight > AchromaWeightActiveMin && !mixMode;

        /// <summary>
        /// ゾーンを処理する前に <see cref="AchromaFringeMayRun(float, bool)"/> を求める(段が使う値と同じ式: 無彩の重みは
        /// 無彩の固めの段、混色帯モードは RunZone が、同じゾーンの値から求める)。
        /// </summary>
        private static bool AchromaFringeMayRun(ColorZone zone, bool useDecontamination, float edgeFeather) =>
            AchromaFringeMayRun(ComputeAchromaWeight(zone.sampleColor, zone.targetColor),
                // 新しい選択のゾーンは、混色帯モードかを素材の地図の地色で決める(IsMixtureBandMaterial)。ここではまだ地図が無いので、
                // 走りうる側に倒す(印を借りて読まないのは無害。借りずに読むのは不可)。
                !zone.UsesMaterialSelection && IsMixtureBandZone(zone, useDecontamination, edgeFeather));

        /// <summary>
        /// 再着色の段の 6 つ目「無彩のフチ消し」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。無彩(白↔黒)の再着色で、マッチ境界の外側に残る地色の混色画素を背景へ寄せる。
        /// 有彩のゾーンと、混色帯で縁を塗り終えたゾーンでは何もしない。
        /// </summary>
        private static class AchromaFringeStage {
            internal static void Run(RunContext run, ZoneState z) {
                // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
                int w = run.W, h = run.H, len = run.Len;
                Color32* pixels = run.Pixels;
                Color32* originalPixels = run.Original;
                var po = run.Po;
                var cancellationToken = run.Ct;
                ulong* commonMask = run.CommonBits;
                int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
                var rb = run.Buf;
                var _phaseTicks = run.PhaseTicks;
                var _sub = run.Sub;
                long _tp = run.Tp;
                var zone = z.Zone;
                ulong* zoneMask = z.ZoneMask;
                float zAchromaWeight = z.AchromaWeight;
                var strengthForRecolor = z.Strength;
                var claimedLocal = rb.Claimed;
                int rcMinX = z.RcMinX, rcMinY = z.RcMinY, rcMaxX = z.RcMaxX, rcMaxY = z.RcMaxY;

                // 無彩(白↔黒)再着色のエッジに残る「地色の残り」フチ消し。マッチ境界の外側 2px に残る
                // 背景より明るい混色画素を α 分解で背景へ寄せ、暗い再着色色に対する明るいフチを消す。
                // 有彩(zAchromaWeight≈0)では呼ばれず完全 no-op。共有のマッチ/合成経路は変更しない。
                // 混色帯の解析が走ったゾーン(有彩サンプル)では、外側の縁もそちらが合成の式で塗り終えている。
                // ゾーンの設定で決まる条件は AchromaFringeMayRun(占有の印を借りるかと同じ判定)。
                if (AchromaFringeMayRun(zAchromaWeight, z.MixMode) && rcMaxX >= 0) {
                    // 除外マスク画素の位置をフチ消しへ渡す。渡さないとフチ消しは
                    //   (a) 除外画素を BG ドナーに数えて BG 推定をサンプル色で汚染し
                    //   (b) 除外画素そのものへ target 混色を書き込む(マスク契約違反)
                    // という DecontaminateAaBoundary では 05ecca8 で塞いだ穴を残す。
                    // 埋める範囲はフチ消しが読む bbox±AchromaFringeExclusionMargin だけ
                    // (デコンタミ側の充填は ppMin/Max±decontaminationRadius かつ
                    //  useDecontamination 時のみなので、ここは独立に埋める必要がある)。
                    bool* fringeExcluded = null;
                    PaintPixels paint = PaintPixelsOf(run, z);
                    if (commonMask != null || zoneMask != null || paint.KnowsCloth) {
                        fringeExcluded = z.Buffers.MaskExcludedOrRent(len);
                        const int fm = AchromaFringeExclusionMargin;
                        int fy0 = Mathf.Max(0, rcMinY - fm), fy1 = Mathf.Min(h - 1, rcMaxY + fm);
                        int fx0 = Mathf.Max(0, rcMinX - fm), fx1 = Mathf.Min(w - 1, rcMaxX + fm);
                        FillExcludedRect(fringeExcluded, w, fx0, fy0, fx1, fy1,
                            maskColOf, maskRowBase, commonMask, zoneMask, po);
                        if (paint.KnowsCloth) {
                            // 島の外で塗らないと決めた画素(残した背景と、塗らない物の縁)も、除外した画素と同じ。塗った所と同じ色の背景なので、書き換えると、塗った所から 2 画素離れて線が出る。
                            RowLoop.For(fy0, fy1 + 1, po, y => {
                                for (int x = fx0, i = y * w + fx0; x <= fx1; x++, i++) {
                                    fringeExcluded[i] |= strengthForRecolor[i] <= 0f && paint.IsOutsideCloth(i);
                                }
                            });
                        }
                    }
                    // 前景(サンプル)は塗り先そのものでなく、内側と同じ写し方に通した色へ置き換える(点検 D-16。EdgeForeground)。
                    // フチ消しの画素はマッチの外側で成分の地図に載らないので、白側の余白は地図なしと同じ AchromaFormOffset
                    // (ゾーンで 1 つ)。
                    // 前景の色は素材の色(新しい選択では素材の地図の地色。旧の選択ではスポイト色。ZoneState.MaterialColor)。
                    Color32 fringeTarget = new EdgeForeground(z.MaterialColor).Target(in z.Params, AchromaFormOffset);
                    // 判定(塗り先を読まない)と塗り(塗り先で決まる最後の式)を分けて回す(0.5.0 の E3)。判定の並びは段の控えが
                    // 持ち、控えがそろっていれば判定は回さない(E1)。
                    var memo = z.Memo;
                    if (!memo.Ready) {
                        memo.Fringe = AnalyzeAchromaFringe(originalPixels, strengthForRecolor, claimedLocal,
                            w, h, z.MaterialColor, rcMinX, rcMinY, rcMaxX, rcMaxY,
                            cancellationToken, fringeExcluded, rb.ClaimedFlag);
                    } else if (memo.Fringe == null) {
                        throw new System.InvalidOperationException("段の控えに無彩のフチ消しの並びが無い");
                    }
                    PaintAchromaFringe(memo.Fringe, pixels, originalPixels, claimedLocal, rb.ClaimedFlag, fringeTarget, po);
                }

                _sub.Mark(SpAchromaFringe);
                _phaseTicks[PhRecolor] += Stopwatch.GetTimestamp() - _tp; _tp = Stopwatch.GetTimestamp();

                run.Tp = _tp;
            }
        }
    }
}
