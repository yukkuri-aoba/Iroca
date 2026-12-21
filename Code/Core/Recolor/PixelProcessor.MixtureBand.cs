// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        // ───────── 混色帯(選択境界の AA・にじみ)の再着色 ─────────
        // 選択境界の画素は「素材と隣のものが混ざった色」で出来ている: p = α·F + (1−α)·B
        // (F = その場の素材色、B = 隣のもの、α = 素材の被覆率)。正しい色替えは素材のぶんだけを差し替えること:
        //     p' = α·F' + (1−α)·B = p + α·(F' − F)        F' = 素材色 F を再着色した色
        // 以前は混色の画素を
        //   ・マッチが落とす(元の色のまま残る = 縁に元の色の点・線)
        //   ・緩和マッチ(穴埋め・境界回復)が拾って「素材の色の一種」として全強度で再着色する(暗い灰との
        //     混色が明るく濁る。tolerance を上げると、ほぼ無彩の地まで縁から数 px 入り、輪のように残る)
        //   ・部分 strength で元の色と再着色をブレンドする / α·target + (1−α)·背景へ置き換える(α は主サンプル
        //     色への射影、色は生の target なので、陰影のある素材では素材色も塗り色も合わない)
        // のどれかで扱っていて、どれも上の式にならなかった。有彩サンプルのゾーンで境界クリーンアップが ON の
        // とき(混色帯モード)は、選択は主マッチの結果だけにして(緩和マッチは行わない)、境界の帯をここで
        // 上の式で塗る。
        //
        // α の求め方: 色度(RGB から平均を引いた成分 = 無彩軸に直交する 2 次元)で測る。
        //   c(p) = α·c(F) + (1−α)·c(B)
        // 無彩の背景は白でも灰でも黒でも c(B)=0 になるので、白い文字と暗い灰の地が同じ窓にあっても
        // (三者の境でも)α が背景の明るさに依らず決まる。RGB 3 成分の射影では背景を 1 色に決める必要が
        // あり、白と暗い灰の中間の灰を「素材が混ざった」と誤認する。
        // c(B) は、近くの「面になっている未選択画素」(3×3 が全部未選択で色度が揃っている = 混色でない)の
        // うち最も近いものから取る(仮説 1)。それで説明できない、または近くに面が無い(幅 2px 以下の線・文字)
        // ときは無彩の背景とみなす(仮説 2)。細い線は全画素が混色なので、面を作れない。透明(α = 0)から
        // ±MixBandRadius 以内も面にしない。UV 島の外周は素材と未知の下地の AA・余白(髪束の縁の幅 3px の
        // 淡い帯など)で、そこを面とみなすと帯が「背景」として元の色のまま縁取りに残る。
        // 色度だけでは決めきれないので、次の整合も見る(ClassifyMixture):
        //   ・素材と近くの面の色度が近く α が決まらないときは、画素が面と同じ色なら面の一部、そうでなければ
        //     無彩の背景の仮説で見る。
        //   ・無彩との混色は素材の色相をそのまま保つので、無彩の背景の仮説では向きのずれを約 6° までしか
        //     許さない(色相の近い別の色の縁取り・飾りを「素材 + 無彩」と取り違えない)。
        //   ・無彩の背景の仮説では、ほぼ無彩の画素(色度 ≤ MixFlatChroma)を混色とみなさない。わずかに色のある地
        //     (生成り・暖かい白、色度 10 前後)は、色のついた地そのものとしても説明でき、素材の寄与と区別できない。
        //   ・明るさも合成の式で説明できること(仮説 1: 面の明るさで、仮説 2: 暗黙の無彩 (p − αF)/(1 − α) が
        //     0..255 に収まること)。補色どうしの境の灰の線は、色度だけなら両者の混色に見える。
        //   ・色度は素材の向きなのに明るさが説明できない画素は、混色ではなく素材の濃淡(ハイライト・陰)。
        //   ・α が 1 を明らかに超える(素材色 F より鮮やか)なら、その F はこの画素の出所ではない。
        //   ・ほぼ無彩の画素は、有彩の面との混色(仮説 1)としては見ない(無彩の面となら見る)。補色に近い 2 面の境の灰の線は、
        //     色度でも明るさでも両者の混色と区別できないことがあり、素材の色へ寄せると区切り線が消える。
        // F は近くの「内側の選択画素」(3×3 が全部選択済み)の平均。まず窓 ±MixBandRadius、無ければ
        // 近傍半径まで輪を広げる(素材の細い線は、太い本体が数 px 離れている)。近くに確かな選択が無い
        // (素材そのものが細い線・点で、どの画素も混色)とき、または近くの F では説明できないときは、
        // ゾーンのサンプルのうち最も鮮やかな色を F にする。陰影が線形(暗い所 = 同じ色を暗くしたもの)なら、
        // どの明るさの素材色を F にしても α·(F'−F) は同じ値になるので、最も鮮やかな色で測れば α が 1 を
        // 超えない。F' は F を RecolorPixel に通した色(= パイプラインが素材の内側を塗る色そのもの)。
        //
        // 選択済み(strength ≥ MixSolidStrength)の画素を上書きするのは、色度の射影が近くの内側画素の
        // どれよりも低い(= 近くの素材の色のばらつきでは説明できない)ときだけ。素材自身の模様・陰影は
        // 今までどおり RecolorPixel が塗る。含めるマスクの画素は、利用者が素材と指定したので解析しない。
        // ただし、帯成長の候補の色をした面でない画素で、近く(±MixBandRadius)に自分より白い側の選ばれていない画素があるもの
        // (白い文字の縁など。ハイライト帯の成長が強さ 1 にする)は確かな選択から外し、未選択と同じく混色かを調べる
        // (IsBoundaryBandMixture)。外した後の確かな選択で判定するのは、外した画素だけ。ほかの画素の判定(素材色 F の推定・
        // 芯の射影・近くの選択の数・選択に囲まれているか)は、外す前の確かな選択で行う。外した画素以外は、外す条件に当たらなかった
        // (白い芯の縁の混色ではない)か、もともと解析する画素なので、外したことで扱いを変える理由が無い。外した後の選択で周りまで
        // 判定すると、近くの弱い選択・未選択の画素が背景に分けられ、塗り残しや筋が出た。
        // 外した画素も、先に外す前のまま(確かな選択として)調べ、それで混色・背景と分かればその結果を使う。未選択として調べ直すのは、
        // それで分からなかった(全強度で塗っていた)画素だけ。外した後の選択では素材色 F を縁から遠い内側で推定するので、縁の近くと
        // 奥で濃さの違う素材では被覆率を大きく見誤り、混色として塗れていた画素を素材そのものとして全強度で塗ることがあった。
        //
        // 近くに内側画素(芯)はあるがその色度が MixMinChroma 未満(暗い陰・淡い明部)の所は、どの画素も解析
        // しない(従来の経路 = 主マッチの strength で塗る)。素材の色度が小さいと α を色度で測れず、測れない
        // α で主マッチを上書きすると、確かな選択が元の色へ戻る(未選択の点の周りが四角い穴になる)、わずかに
        // 色のある地が色づく、縁のぼけた所が元の色の帯になる、のどれかになる。
        private const int MixBandRadius = 2;      // 境界の帯の幅: 選択の境からこの px 以内
        // 「素材として確かに選択された」とみなす strength 下限(デコンタミの内部判定と同じ 0.97)。これ未満の
        // 弱い選択(ハイライト伝播、彩度の確信度で割り引かれた画素)は、未選択と同じく「混色かもしれない
        // 画素」として調べる。
        private const float MixSolidStrength = DecontaminationInteriorThreshold;
        // 素材の色度の最小の大きさと、素材と背景の色度の最小の差(0..255 の RGB)。これ未満では 8bit の
        // 1 階調が α の 4% 以上に当たり、α が雑音で決まる。
        private const float MixMinChroma = 24f;
        private const float MixMinSeparation = 24f;
        // 色度が線分 c(B)–c(F) から外れてよい量。絶対値(8bit の量子化と雑音のぶん)と、その画素の色度が
        // 背景から離れた距離に対する比(約 14° の向きのずれ)の大きいほう。比を線分の長さで取ると、α の
        // 低い所で許容が広すぎて、素材の色度と斜めに少し重なるだけの別の色(赤い糸の隣の生成りの布)を
        // 「素材が 1〜2 割混ざった」と誤認する。
        private const float MixResidAbs = 8f;
        private const float MixResidFrac = 0.25f;
        // 背景が無彩(仮説 2、または無彩の面)のときの向きのずれの比(約 6°)。無彩と混ぜても色相は変わらないので、
        // ずれは素材色 F の推定誤差と量子化だけ。有彩の面のときは面の色度の推定誤差が乗るので MixResidFrac。
        private const float MixHueFrac = 0.10f;
        // 上の許容に足す、素材色を推定した画素の色度のばらつき(標準偏差)の倍率。ノイズ・質感のある素材では、
        // 混色の画素の色度も同じだけ揺れる。
        private const float MixNoiseK = 2f;
        // 明るさ(RGB の平均)が合成の式から外れてよい量。素材色 F は近くの内側画素の平均なので、陰影の
        // 勾配のぶん(数 px で 20 階調前後)はずれる。仮説 1 では、素材と面の明るさの差に対する比も許す。
        private const float MixLightAbs = 24f;
        private const float MixLightFrac = 0.25f;
        // 「面」とみなす色度の揃い方(3×3 の隣との色度の差の上限、0..255)。明るさの違い(陰影・織り目)は
        // 色度に出ないので数えない。
        private const float MixFlatChroma = 12f;
        // これ未満は素材がほぼ乗っていない(変えない)。無彩フチ消しの下限(AchromaFringeMinAlpha)と同じ 5%:
        // 残る色みは最大でも 13 階調ほどで見えず、背景の画素を数階調だけ動かす無駄な変化を作らない。
        private const float MixAlphaMin = AchromaFringeMinAlpha;
        // これ以上は素材そのもの。未選択なら、マッチが意図して落とした画素(包絡ゲート・彩度ガード等)とみて
        // 触らない。ただし選択に囲まれた小さな穴(IsEnclosedBySelection)は、色のばらつきで主マッチから漏れた
        // 素材の点・列なので全強度で塗る(ゲートが落とすのは成分・領域の単位で、囲まれた数 px の穴ではない)。
        // 1 + MixAlphaOver を超える(素材色 F より明らかに鮮やか)なら、その F は出所ではない。
        private const float MixAlphaPure = 0.90f;
        private const float MixAlphaOver = 0.15f;
        private const float MixCoreRangeMargin = 0.03f;  // 「内側画素のどれよりも低い」の余白
        // mixAlpha の値: 負 = 対象外(従来の経路で塗る)、0..1 = 被覆率(合成の式で塗る)、
        // MixAsMaterial = 弱く選択された画素だが素材そのもの・素材の濃淡(全強度で再着色する)。
        private const float MixAsMaterial = 2f;
        // AnalyzeMixtureBand の「面か」の覚え書きの値(0/1 = まだ調べていない)。
        private const byte FlatYesB = 1, FlatNoB = 2;

        // ClassifyMixture の判定。
        private const int MixOther = 0, MixMixture = 1, MixMaterial = 2, MixBackground = 3, MixOver = 4;

        /// <summary>
        /// 混色帯モードのゾーンか。境界クリーンアップ ON、境界ぼかし無し、主マッチがグレーモードでなく、ゾーンの
        /// サンプル(主 + 内部)のうち最も鮮やかな色の色度が MixMinChroma 以上(= 素材の色度で被覆率を測れる)のとき。
        /// 境界ぼかしは strength を空間に広げて「未選択の面」(背景の手がかり)を消すので、被覆率の推定と両立しない。
        /// そのときは従来の経路で塗る(ぼかしを意図して使う設定なので、従来どおりの見た目を保つ)。
        /// 主サンプル 1 色だけで決めると、同じ素材でもクリックした濃淡で判定が割れる(自動調整は内部サンプルに
        /// 素材の濃淡を足すので、最も鮮やかな色はクリック位置に依らない)。無彩のサンプルは色度で被覆率を
        /// 測れないので従来の経路(緩和マッチ + α 再合成 + 無彩フチ消し)のまま。
        /// 混色帯のゾーンでは穴埋め・境界回復を行わないので、穴埋めの余白(<see cref="ColorZone.holeFillMargin"/>)は
        /// 効かない。UI がそのスライダーを無効にするかの判定にもこれを使う(引数は全体設定の境界クリーンアップと
        /// 境界ぼかし。点検 選-4)。
        /// </summary>
        internal static bool IsMixtureBandZone(ColorZone zone, bool useDecontamination, float edgeFeather) {
            if (!useDecontamination || zone.mode != SelectionMode.ColorPick || edgeFeather > EdgeFeatherBlurMin) {
                return false;
            }
            Color.RGBToHSV(zone.sampleColor, out _, out float sS, out float sV);
            if (ColorZone.IsGrayModeSample(sS, sV, zone.chromaThreshold)) {
                return false;
            }
            return ChromaSq(MostChromaticSample(zone)) * (255f * 255f) >= MixMinChroma * MixMinChroma;
        }

        /// <summary>
        /// 新しい選択(領域と素材の地図)のゾーンが混色帯モードか。条件の形は <see cref="IsMixtureBandZone"/> と同じで、色だけを
        /// スポイト色ではなく素材の色(素材の地図の地色。<see cref="MaterialMap.GroundColor"/>)で見る。スポイト色はクリックした
        /// 濃淡のままなので、スポイト色で決めると、同じ素材でも淡い所をクリックしたときだけ無彩の経路(無彩のフチ消し)へ入り、
        /// 縁の外を塗る(旧の自動調整は、内部サンプルに素材の濃淡を足してクリック位置に依らないようにしていた)。
        /// </summary>
        internal static bool IsMixtureBandMaterial(ColorZone zone, Color material, bool useDecontamination, float edgeFeather) {
            if (!useDecontamination || zone.mode != SelectionMode.ColorPick || edgeFeather > EdgeFeatherBlurMin) {
                return false;
            }
            Color.RGBToHSV(material, out _, out float mS, out float mV);
            if (ColorZone.IsGrayModeSample(mS, mV, zone.chromaThreshold)) {
                return false;
            }
            return ChromaSq(material) * (255f * 255f) >= MixMinChroma * MixMinChroma;
        }

        /// <summary>ゾーンのサンプル(主 + 内部)のうち、色度(RGB − 平均)が最も大きい色。</summary>
        private static Color MostChromaticSample(ColorZone zone) {
            Color best = zone.sampleColor;
            float bestC = ChromaSq(best);
            var extra = zone.extraSamples;
            if (extra != null) {
                for (int i = 0; i < extra.Count; i++) {
                    float c2 = ChromaSq(extra[i]);
                    if (c2 > bestC) { bestC = c2; best = extra[i]; }
                }
            }
            return best;
        }

        // 実行系で割れない判定のための丸め(2026-11-23。dev_safe/docs/runtime-parity-2026-11-23.md)。Unity の Mono は float の
        // 式を倍精度のまま次の演算へ渡し、.NET は 1 演算ごとに float へ丸める。整数の和から作る平均・色度と、それを
        // きりのよいしきい値(面の色度の揃い・素材の色度の大きさ・明るさの差 24 など)と比べる量は、しきい値ちょうどに
        // 並びうる(背景の面の明るさが 83.0 か 83.0000076 かで、素材の外の画素を塗るかが変わり、Mono で最大 58 の段差が出た)。
        // そこで、それらの量は 1 演算ごとに (float) で丸める(明示の変換は Mono でも丸める)。.NET の結果は 1 ビットも変わらない。
        private static float SqLen3(float x, float y, float z)
            => (float)((float)((float)(x * x) + (float)(y * y)) + (float)(z * z));

        private static float ChromaSq(Color c) {
            float m = (c.r + c.g + c.b) * (1f / 3f);
            float r = c.r - m, g = c.g - m, b = c.b - m;
            return r * r + g * g + b * b;
        }

        /// <summary>
        /// 画素 p を「素材 F と背景の混色」として説明できるかを判定する(上のコメント参照)。色度 c と明るさ m
        /// (RGB の平均)はどれも 0..255。hasB = 近くの面(仮説 1 の背景)があるか。
        /// 戻り値: MixMixture(alpha = 被覆率)/ MixMaterial(素材そのもの・素材の濃淡)/ MixBackground(素材が
        /// 乗っていない)/ MixOver(F より鮮やか = この F は出所でない)/ MixOther(説明できない)。
        /// </summary>
        private static int ClassifyMixture(
            float cpR, float cpG, float cpB, float pm,
            float cfR, float cfG, float cfB, float cf2, float fm,
            bool hasB, float cbR, float cbG, float cbB, float bm, float noise,
            out float alpha) {
            alpha = 0f;
            float residAbs2 = MixResidAbs * MixResidAbs;
            float flat2 = MixFlatChroma * MixFlatChroma;
            float noiseTol = MixNoiseK * noise;
            // しきい値と比べる色度の大きさ・差・明るさの差は 1 演算ごとに丸める(SqLen3 のコメント)。
            float cp2 = SqLen3(cpR, cpG, cpB);
            float cb2 = SqLen3(cbR, cbG, cbB);
            // ほぼ無彩の画素は、有彩の面との混色としては見ない(仮説 2 だけで見る)。
            if (hasB && (cp2 > flat2 || cb2 <= flat2)) {
                float qR = (float)(cpR - cbR), qG = (float)(cpG - cbG), qB = (float)(cpB - cbB);
                float q2 = SqLen3(qR, qG, qB);
                float dR = (float)(cfR - cbR), dG = (float)(cfG - cbG), dB = (float)(cfB - cbB);
                float d2 = SqLen3(dR, dG, dB);
                if (d2 < MixMinSeparation * MixMinSeparation) {
                    // 素材と面の色度が近く α が決まらない。面と同じ色なら面の一部、そうでなければ仮説 2 で見る。
                    if (q2 <= residAbs2 && Mathf.Abs((float)(pm - bm)) <= MixLightAbs) {
                        return MixBackground;
                    }
                } else {
                    float a = (qR * dR + qG * dG + qB * dB) / d2;
                    float eR = qR - a * dR, eG = qG - a * dG, eB = qB - a * dB;
                    float res2 = eR * eR + eG * eG + eB * eB;
                    float frac = cb2 <= flat2 ? MixHueFrac : MixResidFrac;
                    float tol = Mathf.Max(MixResidAbs, frac * Mathf.Sqrt(q2)) + noiseTol;
                    float lightRes = Mathf.Abs(pm - (a * fm + (1f - a) * bm));
                    float lightTol = Mathf.Max(MixLightAbs, MixLightFrac * Mathf.Abs(fm - bm));
                    if (res2 <= tol * tol && lightRes <= lightTol) {
                        int k = ClassifyAlpha(a);
                        if (k == MixMixture) {
                            alpha = a;
                        }
                        return k;
                    }
                }
            }
            // 仮説 2: 背景は無彩(明るさは未知)。無彩と混ぜても色相は変わらない。
            float a1 = (cpR * cfR + cpG * cfG + cpB * cfB) / cf2;
            float e1R = cpR - a1 * cfR, e1G = cpG - a1 * cfG, e1B = cpB - a1 * cfB;
            float r1 = e1R * e1R + e1G * e1G + e1B * e1B;
            float tol1 = Mathf.Max(MixResidAbs, MixHueFrac * Mathf.Sqrt(cp2)) + noiseTol;
            if (r1 > tol1 * tol1) {
                return MixOther;
            }
            int k1 = ClassifyAlpha(a1);
            if (k1 != MixMixture) {
                return k1;
            }
            // ほぼ無彩の画素: わずかに色のある地そのものとしても説明でき、素材の寄与と区別できない。
            if (cp2 <= flat2) {
                return MixBackground;
            }
            // 暗黙の無彩の背景 (p − αF)/(1 − α) の明るさが 0..255 に収まるか。収まらない = 素材の濃淡。
            float rem = pm - a1 * fm;
            float bn = Mathf.Clamp(rem / (1f - a1), 0f, 255f);
            if (Mathf.Abs(rem - (1f - a1) * bn) > MixLightAbs) {
                return MixMaterial;
            }
            alpha = a1;
            return MixMixture;
        }

        // 被覆率 α の範囲による判定。負(画素が背景より素材から遠い)は合成では説明できない。
        private static int ClassifyAlpha(float a) {
            if (a > 1f + MixAlphaOver) {
                return MixOver;
            }
            if (a >= MixAlphaPure) {
                return MixMaterial;
            }
            if (a < -MixAlphaMin) {
                return MixOther;
            }
            if (a < MixAlphaMin) {
                return MixBackground;
            }
            return MixMixture;
        }

        private static readonly int[] EnclDx = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] EnclDy = { 0, 0, 1, -1, 1, -1, 1, -1 };

        /// <summary>
        /// (x, y) から 8 方向それぞれ、距離 1..reach のどこかに確かな選択(selBits)があるか。= 選択に囲まれた
        /// 小さな穴。画像の端で切れる方向は「無い」とみなす。
        /// </summary>
        private static bool IsEnclosedBySelection(ulong* selBits, int wpr, int x, int y, int w, int h, int reach) {
            for (int d = 0; d < 8; d++) {
                int dx = EnclDx[d], dy = EnclDy[d];
                bool hit = false;
                for (int k = 1; k <= reach && !hit; k++) {
                    int xx = x + dx * k, yy = y + dy * k;
                    if (xx < 0 || xx >= w || yy < 0 || yy >= h) {
                        break;
                    }
                    hit = (selBits[yy * wpr + (xx >> 6)] & (1UL << (xx & 63))) != 0;
                }
                if (!hit) {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 行ごとのビット列(1 画素 1 bit、1 行 wpr 語)で、矩形 [rx0..rx1]×[ry0..ry1] のうち範囲 [x0..x1]×[y0..y1] に
        /// 入る部分の立っているビットの数。
        /// </summary>
        private static int CountBitsInRect(ulong* bits, int wpr, int x0, int y0, int x1, int y1,
            int rx0, int ry0, int rx1, int ry1) {
            int xa = Mathf.Max(x0, rx0), xb = Mathf.Min(x1, rx1);
            int ya = Mathf.Max(y0, ry0), yb = Mathf.Min(y1, ry1);
            if (xb < xa || yb < ya) {
                return 0;
            }
            int wa = xa >> 6, wb = xb >> 6;
            ulong ma = ~0UL << (xa & 63);
            ulong mb = ~0UL >> (63 - (xb & 63));
            int n = 0;
            for (int y = ya; y <= yb; y++) {
                int o = y * wpr;
                if (wa == wb) { n += Bits.PopCount(bits[o + wa] & ma & mb); continue; }
                n += Bits.PopCount(bits[o + wa] & ma);
                for (int k = wa + 1; k < wb; k++) {
                    n += Bits.PopCount(bits[o + k]);
                }
                n += Bits.PopCount(bits[o + wb] & mb);
            }
            return n;
        }

        /// <summary>
        /// 確かな選択の画素 (x, y) が、素材と白っぽい別のものの混色かどうか。次の 3 つがそろうとき真:
        /// (1) 帯成長の候補の色(サンプル → 白の軸の上の、サンプルより淡い同色相。判定は <see cref="IsHighlightBandCandidate"/> そのもの)、
        /// (2) 面でない(3×3 の隣のどれかと色度の差が MixFlatChroma を超える)、
        /// (3) ±MixBandRadius に、選ばれていない不透明の画素で自分より白い側のもの(サンプルの色度の向きへの射影が自分より小さく、
        ///     明るさが自分以上)がある。unselBits(選ばれていない不透明の画素のビット列)の立っている画素だけを読む。
        ///
        /// 白い文字・細い白線の縁(素材と白の AA)は、明るく淡い同色相なので帯成長がハイライトとして強さ 1 にする。確かな選択の
        /// ままだと混色の解析に回らず(素材色の推定にも入って芯の射影の幅を広げる)、全強度で塗られる。暗い塗り先では明部の頭打ちで
        /// 理想の混色より暗く沈む。そこで、そういう輪だけを弱い選択と同じに解析へ回す。
        /// 混色は素材 F と相手 B の間にあるので、素材より淡い画素が混色で説明できるのは、相手が自分より白い側にあるときだけ。
        /// 暗い粒・濃い別の色の隣の明部は混色では説明できないので、今までどおりハイライトとして塗る。面になっている淡い同色相
        /// (数画素の幅がある縁取りなど)は素材の面なので確かな選択のまま。選ばれていない画素が近くに無い明部は、本物のハイライトの
        /// 内側なので今までどおり(暗い塗り先で白くしない)。
        /// 明るさは RGB の平均で比べる(混色帯が色度を c = rgb − 平均で測るのと同じ分け方で、平均も色度も混色に対して線形)。
        /// </summary>
        private static bool IsBoundaryBandMixture(Color32* px, ulong* unselBits, int wpr, int w, int h, int x, int y,
            float sH, float sS, float sV, float sR, float sG, float sB, float dR, float dG, float dB, float dsq,
            float hueCap, float satFloor) {
            Color32 op = px[y * w + x];
            Color.RGBToHSV(op, out float pH, out float pS, out float pV);
            // 塗る選択の帯成長と同じ下限(relaxVFloor)で判定する(混色帯は塗る選択でだけ走る)。
            if (!IsHighlightBandCandidate(pH, pS, pV, op, sH, sS, sV, sR, sG, sB, dR, dG, dB, dsq, hueCap, satFloor, true)) {
                return false;
            }
            // 面の判定は背景の「面」(AnalyzeMixtureBand の c(B) の候補)と同じ式・同じ丸め(SqLen3 のコメント)。
            float oM = (float)((op.r + op.g + op.b) * (1f / 3f));
            float ocR = (float)(op.r - oM), ocG = (float)(op.g - oM), ocB = (float)(op.b - oM);
            float flatSq = MixFlatChroma * MixFlatChroma;
            bool flat = true;
            for (int ny = y - 1; ny <= y + 1 && flat; ny++) {
                if (ny < 0 || ny >= h) {
                    continue;
                }
                for (int nx = x - 1; nx <= x + 1; nx++) {
                    if (nx < 0 || nx >= w || (nx == x && ny == y)) {
                        continue;
                    }
                    Color32 q = px[ny * w + nx];
                    float qM = (float)((q.r + q.g + q.b) * (1f / 3f));
                    float eR0 = (float)((float)(q.r - qM) - ocR);
                    float eG0 = (float)((float)(q.g - qM) - ocG);
                    float eB0 = (float)((float)(q.b - qM) - ocB);
                    if (SqLen3(eR0, eG0, eB0) > flatSq) {
                        flat = false;
                        break;
                    }
                }
            }
            if (flat) {
                return false;
            }
            // 相手が自分より白い側にあるか(上の説明の (3))。射影はサンプルの色度の向きへの内積(大小だけを比べるので割らない)。
            float sM = (float)((float)((float)(sR + sG) + sB) * (1f / 3f));
            float scR = (float)(sR - sM), scG = (float)(sG - sM), scB = (float)(sB - sM);
            float pProj = (float)((float)((float)(ocR * scR) + (float)(ocG * scG)) + (float)(ocB * scB));
            int x0 = Mathf.Max(0, x - MixBandRadius), x1 = Mathf.Min(w - 1, x + MixBandRadius);
            for (int ny = Mathf.Max(0, y - MixBandRadius); ny <= Mathf.Min(h - 1, y + MixBandRadius); ny++) {
                int o = ny * wpr;
                for (int nx = x0; nx <= x1; nx++) {
                    if ((unselBits[o + (nx >> 6)] & (1UL << (nx & 63))) == 0UL) {
                        continue;
                    }
                    Color32 q = px[ny * w + nx];
                    float qM = (float)((q.r + q.g + q.b) * (1f / 3f));
                    if (qM < oM) {
                        continue;
                    }
                    float qcR = (float)(q.r - qM), qcG = (float)(q.g - qM), qcB = (float)(q.b - qM);
                    float qProj = (float)((float)((float)(qcR * scR) + (float)(qcG * scG)) + (float)(qcB * scB));
                    if (qProj < pProj) {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 画素 (x, y) が面か: 3×3 の隣との色度(RGB − 平均)の差がどれも <see cref="MixFlatChroma"/> 以下。面でない = 縁・細い線・模様の画素。
        /// <see cref="IsBoundaryBandMixture"/> の面の判定と同じ式・同じ丸め(<see cref="SqLen3"/> のコメント)。
        /// </summary>
        private static bool IsFlat3x3(Color32* px, int w, int h, int x, int y) {
            Color32 op = px[y * w + x];
            float oM = (float)((op.r + op.g + op.b) * (1f / 3f));
            float ocR = (float)(op.r - oM), ocG = (float)(op.g - oM), ocB = (float)(op.b - oM);
            float flatSq = MixFlatChroma * MixFlatChroma;
            for (int ny = y - 1; ny <= y + 1; ny++) {
                if (ny < 0 || ny >= h) {
                    continue;
                }
                for (int nx = x - 1; nx <= x + 1; nx++) {
                    if (nx < 0 || nx >= w || (nx == x && ny == y)) {
                        continue;
                    }
                    Color32 q = px[ny * w + nx];
                    float qM = (float)((q.r + q.g + q.b) * (1f / 3f));
                    float eR = (float)((float)(q.r - qM) - ocR), eG = (float)((float)(q.g - qM) - ocG), eB = (float)((float)(q.b - qM) - ocB);
                    if (SqLen3(eR, eG, eB) > flatSq) {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// 混色帯の解析の結果のうち、塗り先で決まる最後の塗り(<see cref="PaintMixtureBand"/>)に渡す 1 画素ぶん。
        /// 解析(<see cref="AnalyzeMixtureBand"/>)は塗り先を読まずにこれを並べ、塗りは塗り先の色だけを足して
        /// mixedPixels[Index] = p + α·(F'−F) を書く(混色帯の解析と塗りを分けた。0.5.0 の E2)。
        /// </summary>
        private struct MixPaint {
            public int Index;
            public float Alpha;
            // F' を求めるときの領域の明るさ(近くの素材色のときだけ。成分の地図から引いた値)。
            public float RegL, RegU;
            public byte FR, FG, FB;
            public byte Kind;   // MixPaintKeep / MixPaintLocal / MixPaintZone / MixPaintMaterial / MixPaintSelf
        }

        // MixPaint.Kind: 素材が乗っていない(元の色のまま)/ 近くの素材色 F で塗る / ゾーンの素材色で塗る /
        // 塗らない「素材そのもの」の印(mixAlpha = MixAsMaterial。段の控えから mixAlpha を作り直すため。RestoreMixAlpha)。
        private const byte MixPaintKeep = 0, MixPaintLocal = 1, MixPaintZone = 2, MixPaintMaterial = 3;

        /// <summary>
        /// 混色帯の塗り(塗り先で決まる最後の式)。解析が並べた画素ごとに、素材色 F を再着色した F'(パイプラインが素材の内側を
        /// 塗るのと同じ RecolorPixel)で mixedPixels[i] = p + α·(F'−F) を書く。素材が乗っていない画素は元の色のまま。
        /// zoneMaterial と regLmid は解析に渡したものと同じ(ゾーンの素材色 F とその F' に使う)。
        /// </summary>
        private static void PaintMixtureBand(PaintList<MixPaint> plan, Color32* originalPixels, Color32* mixedPixels,
                                             in RecolorParams rc, float regLmid, Color zoneMaterial, ParallelOptions po) {
            int count = plan.Count;
            if (count == 0) {
                return;
            }
            MixPaint* items = plan.Items;
            byte zRb = (byte)Mathf.Clamp(Mathf.RoundToInt(zoneMaterial.r * 255f), 0, 255);
            byte zGb = (byte)Mathf.Clamp(Mathf.RoundToInt(zoneMaterial.g * 255f), 0, 255);
            byte zBb = (byte)Mathf.Clamp(Mathf.RoundToInt(zoneMaterial.b * 255f), 0, 255);
            // ゾーンの素材色で塗る画素があるのは、ゾーンの素材色の色度が足りるとき(解析の hasZoneMaterial)だけ。
            bool anyZone = false;
            for (int k = 0; k < count && !anyZone; k++) {
                anyZone = items[k].Kind == MixPaintZone;
            }
            var rcL = rc;
            Color32 zTo = anyZone
                ? RecolorPixel(zRb, zGb, zBb, Mathf.Max(zRb, Mathf.Max(zGb, zBb)) / 255f, 1f, in rcL, regLmid, AchromaFormOffset)
                : default;
            ForEachPaletteChunk(count, po, (k0, k1) => {
                for (int k = k0; k < k1; k++) {
                    MixPaint e = items[k];
                    if (e.Kind == MixPaintMaterial) {
                        continue;   // 素材そのもの(mixAlpha の印だけで、ここでは塗らない)
                    }
                    int i = e.Index;
                    Color32 op = originalPixels[i];
                    if (e.Kind == MixPaintKeep) {
                        mixedPixels[i] = op;
                        continue;
                    }
                    if (e.Kind == MixPaintSelf) {
                        continue;   // 淡い地の被覆率: 合成の段が、元の強さの代わりに倍率でふつうの経路で塗る
                    }
                    byte fRb = e.FR, fGb = e.FG, fBb = e.FB;
                    Color32 fTo = e.Kind == MixPaintLocal
                        ? RecolorPixel(fRb, fGb, fBb, Mathf.Max(fRb, Mathf.Max(fGb, fBb)) / 255f, 1f, in rcL, e.RegL, e.RegU)
                        : zTo;
                    float alpha = e.Alpha;
                    mixedPixels[i] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(op.r + alpha * (fTo.r - fRb)), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(op.g + alpha * (fTo.g - fGb)), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(op.b + alpha * (fTo.b - fBb)), 0, 255),
                        op.a);
                }
            });
        }

        /// <summary>
        /// 混色帯を解析し、合成の式で塗る画素について mixAlpha[i] = α (0..1) を書き、塗る画素を plan に並べる
        /// (上のコメント参照。塗り先は読まない。mixedPixels = p + α·(F'−F) は <see cref="PaintMixtureBand"/> が書く)。
        /// 対象外の画素は mixAlpha[i] = −1 のまま(呼び出し側の従来経路で塗る)。
        /// 読むのは originalPixels / strength だけ、書くのは自分の画素の mixAlpha と自分のスレッドの並びだけなので
        /// 行並列でも読み書きが交わらない。再着色ループが mixAlpha ≥ 0 の画素をこの結果で塗る。
        /// radius: 素材・背景を探す近傍半径(境界クリーンアップの近傍半径)。
        /// zoneMaterial: 近くの素材色で説明できない画素で、素材色に使う色(MostChromaticSample)。
        /// includedPx: 含めるマスクの画素(null = なし)。利用者が素材と指定したので解析せず、素材色の推定にも使わない。
        /// exMin/exMax: 書き込んだ可能性のある矩形(strength の bbox ± 近傍半径)。ループはここまで回す。
        /// maskExcluded: 除外マスク画素(null=マスクなし)。呼び出し側は矩形 ± (2·近傍半径+1) まで埋めること。
        /// 除外画素には書かず、背景の参照にも使わない(strength=0 だが背景ではない保護パーツでありうる)。
        /// bandSampleZone: 帯成長の候補の色を決めるゾーン(サンプル色と許容)。null なら境の帯の輪を確かな選択から外さない
        /// (<see cref="IsBoundaryBandMixture"/>)。
        /// thin: 新しい選択(領域と素材の地図。RunMaterialSelection)のゾーンだけ渡す(旧の選択では空 = 既定値)。領域の地図が説明できなかった画素
        /// (小さな塊で、色が割り当てた領域の箱から離れた画素。<see cref="ThinLeftover"/>)の判定。選ばれた領域に入った画素は領域の強さ 1 で
        /// 選ばれているが、色は確かめていないので、選択の近く(±B)を数えるときも、背景・白い側の相手を探すときも、未選択と同じに扱う。
        /// 選ばれていない領域(白い地など)に入った画素も同じ印で、そのような画素の近く(±R)の、3×3 が面でない(縁・線の)未選択の画素は、
        /// 選択の近くでなくても解析の候補にする(素材色はゾーンの素材色)。混色・背景と説明できた画素だけを塗り、ほかは元のまま
        /// (印の画素が素材そのもの(被覆率 0.9 以上)と分かれば、選ばれていなくても塗る)。領域の強さのままの画素は、説明できなければ
        /// そのまま領域として塗る(別の持ち物は持たず、領域の地図から画素ごとに求める)。
        /// </summary>
        private static void AnalyzeMixtureBand(
            Color32* originalPixels, float* strength, int w, int h, int radius,
            float* regMidMap, float* regUpMap, float regLmid,
            Color zoneMaterial, bool* includedPx,
            PaintListBuilder<MixPaint> plan, float* mixAlpha,
            int bbMinX, int bbMinY, int bbMaxX, int bbMaxY,
            out int exMinX, out int exMinY, out int exMaxX, out int exMaxY,
            bool* maskExcluded, CancellationToken ct = default, ColorZone bandSampleZone = null,
            ThinLeftover thin = default, bool orientFree = false, BandPixels interiorMix = default) {
            const int R = MixBandRadius;
            int B = Mathf.Max(radius, R + 1);
            int ex0 = Mathf.Max(0, bbMinX - B), ex1 = Mathf.Min(w - 1, bbMaxX + B);
            int ey0 = Mathf.Max(0, bbMinY - B), ey1 = Mathf.Min(h - 1, bbMaxY + B);
            exMinX = ex0; exMinY = ey0; exMaxX = ex1; exMaxY = ey1;
            // 素材を探す窓(±B)が読む範囲 G(その画素の 3×3 の選択数 n3 を使う)と、窓和の入力に要る範囲。
            int gx0 = Mathf.Max(0, ex0 - B), gx1 = Mathf.Min(w - 1, ex1 + B);
            int gy0 = Mathf.Max(0, ey0 - B), gy1 = Mathf.Min(h - 1, ey1 + B);
            int sx0 = Mathf.Max(0, gx0 - B), sx1 = Mathf.Min(w - 1, gx1 + B);
            int sy0 = Mathf.Max(0, gy0 - B), sy1 = Mathf.Min(h - 1, gy1 + B);

            // 「確かな選択」sel と「選択(強さを問わず)」any を 1 画素 1 bit の行ごとのビット列に持ち、窓の中の
            // 個数は窓の各行のビットを数えて求める(旧: float の 0/1 配列 2 本と、その累積和 2 本を全域に作って
            // いた=4K で 256MB を何度も読み書き)。数は整数なので、どちらで数えても同じ値。
            // ビットは範囲 S だけ立て、窓は S で切って数える(窓は常に S の内側か、S と同じく画像の端で切られる。
            // S = 調べる範囲 ± 2B、窓は最大 ±B を G = 調べる範囲 ± B から取る)。
            int wpr = (w + 63) >> 6;
            int bitBytes = h * wpr * sizeof(ulong);
            ulong* selBits = null;
            ulong* anyBits = null;
            ulong* innerBits = null;
            ulong* unselBits = null;
            ulong* thinBits = null;
            // 境の帯の混色の輪を外した後の確かな選択と、その内側(外した画素の判定だけに使う)。
            ulong* keptSelBits = null;
            ulong* keptInnerBits = null;
            // 「面か」の覚え書き(0 = まだ調べていない、FlatYesB / FlatNoB = 調べた結果)。背景の候補を探すのは
            // 調べる画素の ±B(= 範囲 G の中)だけなので、G の大きさで借り、番地は G の左上からの相対で引く
            // ((yy − gy0)·gW + (xx − gx0))。全部 0 にしてから使う。同じ画素を別の行のスレッドが同時に調べても、
            // 書く値は同じ(1 バイトの書き込みなので、途中の値が見えることもない)。
            int gW = Mathf.Max(0, gx1 - gx0 + 1), gH = Mathf.Max(0, gy1 - gy0 + 1);
            int gLen = gW * gH;
            byte* flatMemo = null;
            try {
                selBits = (ulong*)s_bytePool.Rent(bitBytes);
                anyBits = (ulong*)s_bytePool.Rent(bitBytes);
                new Span<byte>(selBits, bitBytes).Clear();
                new Span<byte>(anyBits, bitBytes).Clear();
                if (thin.Active) {
                    thinBits = (ulong*)s_bytePool.Rent(bitBytes);
                    new Span<byte>(thinBits, bitBytes).Clear();
                }
                var thinL = thinBits;
                flatMemo = s_bytePool.Rent(Mathf.Max(1, gLen));
                var po = CoreParallelism.Options(ct);
                // 確かな選択のうち、素材と白っぽい別のものの混色の輪は確かな選択から外す(IsBoundaryBandMixture)。判定は strength・α・
                // 元の色だけで決まり、ほかの画素を外したかに依らないので、行ごとに独立に外せる。先にビット列で境の帯(±R に選ばれて
                // いない不透明の画素がある)を絞り、色・面・白い側の相手の判定はその画素だけで行う。外した結果は別のビット列
                // (keptSelBits)に書き、selBits は外す前のまま残す(外した画素以外の判定に使う。先頭のコメント)。
                // 帯成長が働かないサンプル(灰色寄り・白)では候補の色が無い(GrowHighlightBand の早抜けと同じ条件)。
                float bH = 0f, bS = 0f, bV = 0f, bR = 0f, bG = 0f, bB = 0f, bdR = 0f, bdG = 0f, bdB = 0f, bdsq = 0f;
                if (bandSampleZone != null) {
                    Color bsc = bandSampleZone.sampleColor;
                    Color.RGBToHSV(bsc, out bH, out bS, out bV);
                    bR = bsc.r; bG = bsc.g; bB = bsc.b;
                    bdR = 1f - bR; bdG = 1f - bG; bdB = 1f - bB;
                    bdsq = bdR * bdR + bdG * bdG + bdB * bdB;
                }
                bool bandMixture = bandSampleZone != null && bS >= HlBandMinSampleSat && bdsq >= 1e-6f;
                if (bandMixture) {
                    // 選ばれていない不透明の画素のビット列。範囲 S は下の走査で一緒に立て、S の外の ±R の縁は後で足す。
                    unselBits = (ulong*)s_bytePool.Rent(bitBytes);
                    new Span<byte>(unselBits, bitBytes).Clear();
                }
                var unselL = unselBits;
                Parallel.For(sy0, sy1 + 1, po, y => {
                    int rowOff = y * w;
                    int wb = y * wpr;
                    ulong ws = 0, wa = 0, wu = 0, wt = 0;
                    for (int x = sx0; x <= sx1; x++) {
                        int i = rowOff + x;
                        bool opaque = originalPixels[i].a > 0;
                        float s = opaque ? strength[i] : 0f;
                        ulong bit = 1UL << (x & 63);
                        // 含める画素は選択には数えるが、素材色の推定(確かな選択)には使わない。
                        if (s >= MixSolidStrength && !thin.Is(i) && (includedPx == null || !includedPx[i])) {
                            ws |= bit;
                        }
                        bool isThin = thinL != null && opaque && thin.Is(i)
                            && (s > 0f || thin.OnMixtureSegment(i, zoneMaterial.r * 255f, zoneMaterial.g * 255f, zoneMaterial.b * 255f));
                        if (isThin) {
                            wt |= bit;
                        }
                        if (s > 0f && !isThin) {
                            wa |= bit;
                        } else if (opaque) {
                            wu |= bit;
                        }
                        if ((x & 63) == 63 || x == sx1) {
                            selBits[wb + (x >> 6)] = ws;
                            anyBits[wb + (x >> 6)] = wa;
                            if (thinL != null) {
                                thinL[wb + (x >> 6)] = wt;
                            }
                            if (unselL != null) {
                                unselL[wb + (x >> 6)] = wu;
                            }
                            ws = 0; wa = 0; wu = 0; wt = 0;
                        }
                    }
                });
                if (bandMixture) {
                    float bHueCap = ColorZone.HighlightHueCap(bandSampleZone.tolerance);
                    float bSatFloor = bS * HlBandMinSatFrac;
                    // 範囲 S の外の ±R の縁(境の帯の判定が読む所)。
                    int uy0 = Mathf.Max(0, sy0 - R), uy1 = Mathf.Min(h - 1, sy1 + R);
                    int ux0 = Mathf.Max(0, sx0 - R), ux1 = Mathf.Min(w - 1, sx1 + R);
                    for (int y = uy0; y <= uy1; y++) {
                        bool inRows = y >= sy0 && y <= sy1;
                        int rowOff = y * w;
                        int wb = y * wpr;
                        for (int x = ux0; x <= ux1; x++) {
                            if (inRows && x == sx0) {
                                x = sx1;
                                continue;
                            }
                            int i = rowOff + x;
                            if (originalPixels[i].a > 0 && !(strength[i] > 0f && !thin.Is(i))) {
                                unselL[wb + (x >> 6)] |= 1UL << (x & 63);
                            }
                        }
                    }
                    keptSelBits = (ulong*)s_bytePool.Rent(bitBytes);
                    Buffer.MemoryCopy(selBits, keptSelBits, bitBytes, bitBytes);
                    var selW = selBits;
                    var keptW = keptSelBits;
                    int k0 = sx0 >> 6, k1 = sx1 >> 6;
                    Parallel.For(sy0, sy1 + 1, po, y => {
                        int wb = y * wpr;
                        int ny0 = Mathf.Max(uy0, y - R), ny1 = Mathf.Min(uy1, y + R);
                        for (int k = k0; k <= k1; k++) {
                            ulong sel = selW[wb + k];
                            if (sel == 0UL) {
                                continue;
                            }
                            // ±R に選ばれていない画素がある位置のビット(縦は行の OR、横はずらした OR)。
                            ulong near = 0UL;
                            for (int ny = ny0; ny <= ny1; ny++) {
                                int o = ny * wpr;
                                ulong u = unselL[o + k];
                                ulong uL = k > 0 ? unselL[o + k - 1] : 0UL;
                                ulong uR = k + 1 < wpr ? unselL[o + k + 1] : 0UL;
                                near |= u;
                                for (int d = 1; d <= R; d++) {
                                    near |= (u >> d) | (uR << (64 - d));   // ビット x に x + d を
                                    near |= (u << d) | (uL >> (64 - d));   // ビット x に x − d を
                                }
                            }
                            ulong cand = sel & near;
                            ulong keep = sel;
                            while (cand != 0UL) {
                                ulong low = cand & (~cand + 1UL);
                                int x = (k << 6) + Bits.PopCount(low - 1UL);
                                if (IsBoundaryBandMixture(originalPixels, unselL, wpr, w, h, x, y,
                                        bH, bS, bV, bR, bG, bB, bdR, bdG, bdB, bdsq, bHueCap, bSatFloor)) {
                                    keep &= ~low;
                                }
                                cand &= cand - 1UL;
                            }
                            keptW[wb + k] = keep;
                        }
                    });
                }
                // 「内側の選択画素」(3×3 が全部確かな選択)のビット列。素材の画素を探す窓の中で画素ごとに 3×3 を
                // 数えていた(CountBitsInRect(…) &lt; 9)のを、行ごとに 1 回のビット演算にする。範囲 S の外と画像の外の
                // ビットは 0 なので、3×3 を S で切って数えて 9 に届くことと、3×3 の 9 ビットが全部立つことは同じ。
                // 窓が読むのは範囲 G の行だけなので、その行だけ作る。
                innerBits = (ulong*)s_bytePool.Rent(bitBytes);
                BuildInnerBits(selBits, innerBits, wpr, h, gy0, gy1, po);
                var innerL = innerBits;
                if (keptSelBits != null) {
                    keptInnerBits = (ulong*)s_bytePool.Rent(bitBytes);
                    BuildInnerBits(keptSelBits, keptInnerBits, wpr, h, gy0, gy1, po);
                }
                var keptSelL = keptSelBits;
                var keptInnerL = keptInnerBits;
                var flatL = flatMemo;
                ClearWorkParallel(flatL, gLen, po);

                float minChromaSq = MixMinChroma * MixMinChroma;
                float flatSq = MixFlatChroma * MixFlatChroma;
                int minSolidNear = 2 * B + 1;      // 未選択側: 窓 ±B を横切る 1 本の線ぶんの選択済み画素

                // 近くの素材色で説明できない画素で使う素材色(ゾーンの最も鮮やかなサンプル)。再着色後の色は塗り(PaintMixtureBand)で求める。
                byte zRb = (byte)Mathf.Clamp(Mathf.RoundToInt(zoneMaterial.r * 255f), 0, 255);
                byte zGb = (byte)Mathf.Clamp(Mathf.RoundToInt(zoneMaterial.g * 255f), 0, 255);
                byte zBb = (byte)Mathf.Clamp(Mathf.RoundToInt(zoneMaterial.b * 255f), 0, 255);
                // 整数の和からの平均・色度としきい値と比べる大きさは 1 演算ごとに丸める(SqLen3 のコメント)。
                float zM = (float)((zRb + zGb + zBb) * (1f / 3f));
                float zcR = (float)(zRb - zM), zcG = (float)(zGb - zM), zcB = (float)(zBb - zM);
                float zc2 = SqLen3(zcR, zcG, zcB);
                bool hasZoneMaterial = zc2 >= minChromaSq;

                Parallel.For(ey0, ey1 + 1, po, plan.NewChunk, (y, _, chunk) => {
                    // 素材の画素の候補(窓 ±B の中)の位置。行ごとに 1 回だけ確保する。
                    var setIdx = new int[(2 * B + 1) * (2 * B + 1)];
                    int row = y * w;
                    int ry0 = Mathf.Max(0, y - R), ry1 = Mathf.Min(h - 1, y + R);
                    int by0 = Mathf.Max(0, y - B), by1 = Mathf.Min(h - 1, y + B);
                    for (int xs = ex0; xs <= ex1; xs += MixSegment) {
                        int xe = Mathf.Min(ex1, xs + MixSegment - 1);
                        // 行の区間ごとに、下の画素ごとの早い打ち切りをまとめて判定する(どちらも区間の全画素で
                        // 画素ごとの判定と同じ結論になる。画素の窓は区間の窓の内側にあるので):
                        //  ・区間の ±R がすべて確かな選択 → どの画素も確かな選択で、窓 ±R が全部選択済み(内側)
                        //  ・区間の ±B に確かな選択が無く、±R に選択が無い → どの画素も未選択で、近くに選択が無い
                        // 大半の画素(選択の内部と遠くの地)はここで済み、画素ごとの窓和の読み出しが要らない。
                        {
                            int rx0 = Mathf.Max(0, xs - R), rx1 = Mathf.Min(w - 1, xe + R);
                            int areaR = (rx1 - rx0 + 1) * (ry1 - ry0 + 1);
                            bool skipSeg = CountBitsInRect(selBits, wpr, sx0, sy0, sx1, sy1, rx0, ry0, rx1, ry1) >= areaR
                                || ((thinBits == null || CountBitsInRect(thinBits, wpr, sx0, sy0, sx1, sy1, rx0, ry0, rx1, ry1) <= 0) && CountBitsInRect(selBits, wpr, sx0, sy0, sx1, sy1,
                                        Mathf.Max(0, xs - B), by0, Mathf.Min(w - 1, xe + B), by1) <= 0
                                    && CountBitsInRect(anyBits, wpr, sx0, sy0, sx1, sy1, rx0, ry0, rx1, ry1) <= 0);
                            if (skipSeg) {
                                for (int x = xs; x <= xe; x++) {
                                    mixAlpha[row + x] = -1f;
                                }
                                continue;
                            }
                        }
                        for (int x = xs; x <= xe; x++) {
                            int i = row + x;
                            mixAlpha[i] = -1f;
                            // 新しい選択では、境の帯の升の画素と色移りの升の画素(混色の画素も含む)は選択が決めた最終の値。縁の候補にしない
                            // (素材そのもの・混色と判定して全強度に固めると、帯が段差に戻る)。ふつうの経路が強さのぶんだけ塗る。
                            if (interiorMix.Active && interiorMix.IsSettled(i)) {
                                continue;
                            }
                            ulong xBit = 1UL << (x & 63);
                            bool wasSolid = (selBits[y * wpr + (x >> 6)] & xBit) != 0;
                            // 境の帯の混色の輪として確かな選択から外した画素は 2 回調べる。1 回目は外す前のまま(確かな選択として、
                            // 外す前の選択で)。それで混色・背景と分かれば、その結果を使う。分からなかったときだけ、2 回目に未選択として
                            // 外した後の選択で調べる。ほかの画素は外す前の選択で 1 回だけ調べる(先頭のコメント)。
                            // 下の continue は「この回では結果が出なかった」(次の回へ。最後の回なら従来の経路で塗る)。
                            bool removed = wasSolid && keptSelL != null && (keptSelL[y * wpr + (x >> 6)] & xBit) == 0;
                            for (int attempt = removed ? 0 : 1; attempt < 2; attempt++) {
                                bool asUnselected = removed && attempt == 1;
                                bool isSolid = wasSolid && !asUnselected;
                                ulong* sb = asUnselected ? keptSelL : selBits;
                                ulong* ib = asUnselected ? keptInnerL : innerL;
                                if (isSolid) {
                                    // 窓 ±R が全部選択済み = 内側。境界の帯ではない。
                                    int cnt = (Mathf.Min(w - 1, x + R) - Mathf.Max(0, x - R) + 1)
                                            * (Mathf.Min(h - 1, y + R) - Mathf.Max(0, y - R) + 1);
                                    if (CountBitsInRect(selBits, wpr, sx0, sy0, sx1, sy1, x - R, y - R, x + R, y + R) >= cnt) {
                                        continue;
                                    }
                                }
                                // 未選択・弱い選択の画素: 近く(±B)にまとまった選択があるか、選択(強さを問わず)から
                                // ±R 以内にあるものだけを調べる。
                                int nBi = CountBitsInRect(sb, wpr, sx0, sy0, sx1, sy1, x - B, y - B, x + B, y + B);
                                if (!isSolid && nBi < minSolidNear
                                    && CountBitsInRect(anyBits, wpr, sx0, sy0, sx1, sy1, x - R, y - R, x + R, y + R) <= 0
                                    && !(thinBits != null && CountBitsInRect(thinBits, wpr, sx0, sy0, sx1, sy1, x - R, y - R, x + R, y + R) > 0
                                        && !IsFlat3x3(originalPixels, w, h, x, y))) {
                                    continue;
                                }
                                if (includedPx != null && includedPx[i]) {
                                    continue;
                                }
                                Color32 op = originalPixels[i];
                                if (op.a == 0) {
                                    continue;
                                }
                                if (maskExcluded != null && maskExcluded[i]) {
                                    continue;
                                }
                                float st = strength[i];

                                // F: 近くの「内側の選択画素」(3×3 が全部選択済み)の平均。窓 ±R に無ければ輪を 1px ずつ
                                // 広げ、最初に見つかった輪で止める。それでも無ければ、未選択・弱い選択の画素に限り、
                                // 選択済み画素すべて(細い素材の線)で同じことをする。
                                int setN = 0;
                                if (nBi > 0) {
                                    for (int pass = 0; pass < 2 && setN == 0; pass++) {
                                        if (pass == 1 && isSolid) {
                                            break;
                                        }
                                        for (int d = R; d <= B && setN == 0; d++) {
                                            int y0w = Mathf.Max(0, y - d), y1w = Mathf.Min(h - 1, y + d);
                                            int x0w = Mathf.Max(0, x - d), x1w = Mathf.Min(w - 1, x + d);
                                            for (int yy = y0w; yy <= y1w; yy++) {
                                                int r2 = yy * w;
                                                int ady = yy > y ? yy - y : y - yy;
                                                for (int xx = x0w; xx <= x1w; xx++) {
                                                    // d > R のときは輪(チェビシェフ距離 = d)だけを見る。
                                                    if (d > R && ady < d && (xx > x ? xx - x : x - xx) < d) {
                                                        continue;
                                                    }
                                                    int j = r2 + xx;
                                                    if (j == i || (sb[yy * wpr + (xx >> 6)] & (1UL << (xx & 63))) == 0) {
                                                        continue;
                                                    }
                                                    if (pass == 0 && (ib[yy * wpr + (xx >> 6)] & (1UL << (xx & 63))) == 0) {
                                                        continue;
                                                    }
                                                    setIdx[setN++] = j;
                                                }
                                            }
                                        }
                                    }
                                }
                                float lfR = 0f, lfG = 0f, lfB = 0f, lcR = 0f, lcG = 0f, lcB = 0f, lc2 = 0f, lfM = 0f, lNoise = 0f;
                                bool local = setN > 0;
                                if (local) {
                                    for (int k = 0; k < setN; k++) {
                                        Color32 o = originalPixels[setIdx[k]];
                                        lfR += o.r; lfG += o.g; lfB += o.b;
                                    }
                                    // 平均・色度・色度の大きさは 1 演算ごとに丸める(SqLen3 のコメント)。
                                    float inv = (float)(1f / setN);
                                    lfR = (float)(lfR * inv); lfG = (float)(lfG * inv); lfB = (float)(lfB * inv);
                                    lfM = (float)((float)((float)(lfR + lfG) + lfB) * (1f / 3f));
                                    lcR = (float)(lfR - lfM); lcG = (float)(lfG - lfM); lcB = (float)(lfB - lfM);
                                    lc2 = SqLen3(lcR, lcG, lcB);
                                    // 素材色を推定した画素の色度のばらつき(ノイズ・質感の大きさ)。
                                    float v = 0f;
                                    // 向きに依らない版(orientFree)は倍精度で足す(setIdx は走査の順で、上下を反転すると並びが変わる。
                                    // float の和は順で丸めが変わる)。
                                    double vd = 0.0;
                                    for (int k = 0; k < setN; k++) {
                                        Color32 o = originalPixels[setIdx[k]];
                                        float oM = (o.r + o.g + o.b) * (1f / 3f);
                                        float dr = o.r - oM - lcR, dg = o.g - oM - lcG, db = o.b - oM - lcB;
                                        if (orientFree) {
                                            vd += dr * dr + dg * dg + db * db;
                                        } else {
                                            v += dr * dr + dg * dg + db * db;
                                        }
                                    }
                                    if (orientFree) {
                                        v = (float)vd;
                                    }
                                    lNoise = Mathf.Sqrt(v * inv);
                                    // 無彩に近い素材(ごく暗い陰・淡い明部): α を色度で測れないので解析しない(上のコメント参照)。
                                    if (lc2 < minChromaSq) {
                                        continue;
                                    }
                                }
                                // 外した画素を未選択として調べ直すときは、近くの素材色だけで判定する(ゾーンの素材色へは落とさない)。
                                // 近くの素材色で説明できない(より鮮やか)外した画素は、素材自身の明るい縁取りでありうる。それをゾーンの
                                // 最も鮮やかな色との混色として塗ると、明るい塗り先で縁取りが周りより暗く沈んだ。
                                if (!local && (!hasZoneMaterial || asUnselected)) {
                                    continue;
                                }

                                float pM = (float)((op.r + op.g + op.b) * (1f / 3f));
                                float cpR = (float)(op.r - pM), cpG = (float)(op.g - pM), cpB = (float)(op.b - pM);
                                if (isSolid) {
                                    // 色度の射影が、素材色の推定に使った画素(無ければゾーンの素材色)のどれよりも低いときだけ
                                    // 調べる。それ以上なら素材自身の模様・陰影の範囲(RecolorPixel が塗る)。
                                    float piMin;
                                    float piP;
                                    if (local) {
                                        piP = (cpR * lcR + cpG * lcG + cpB * lcB) / lc2;
                                        piMin = float.MaxValue;
                                        for (int k = 0; k < setN; k++) {
                                            Color32 o = originalPixels[setIdx[k]];
                                            float oM = (o.r + o.g + o.b) * (1f / 3f);
                                            float pi = ((o.r - oM) * lcR + (o.g - oM) * lcG + (o.b - oM) * lcB) / lc2;
                                            if (pi < piMin) {
                                                piMin = pi;
                                            }
                                        }
                                    } else {
                                        piP = (cpR * zcR + cpG * zcG + cpB * zcB) / zc2;
                                        piMin = 1f;
                                    }
                                    if (piP >= piMin - MixCoreRangeMargin) {
                                        continue;
                                    }
                                }

                                // c(B) の候補: 近くの「面になっている未選択画素」。輪を 1px ずつ広げ、最初に見つかった輪の平均。
                                float bR = 0f, bG = 0f, bB = 0f;
                                int bN = 0;
                                for (int d = 1; d <= B && bN == 0; d++) {
                                    int y0w = Mathf.Max(0, y - d), y1w = Mathf.Min(h - 1, y + d);
                                    int x0w = Mathf.Max(0, x - d), x1w = Mathf.Min(w - 1, x + d);
                                    for (int yy = y0w; yy <= y1w; yy++) {
                                        int r2 = yy * w;
                                        int gr2 = (yy - gy0) * gW - gx0;   // flatL の行の頭(G 相対。+ xx で引く)
                                        int ady = yy > y ? yy - y : y - yy;
                                        for (int xx = x0w; xx <= x1w; xx++) {
                                            if (ady < d && (xx > x ? xx - x : x - xx) < d) {
                                                continue;
                                            }
                                            int j = r2 + xx;
                                            if (strength[j] > 0f && !thin.Is(j)) {
                                                continue;
                                            }
                                            Color32 o = originalPixels[j];
                                            if (o.a == 0 || (maskExcluded != null && maskExcluded[j])) {
                                                continue;
                                            }
                                            byte fc = flatL[gr2 + xx];
                                            if (fc == 0) {
                                                // 面の判定: 3×3 の隣が全部未選択で、色度が揃っていて、±R に透明が無い。
                                                // 色度の揃いの判定(しきい値 flatSq)に使う量は 1 演算ごとに丸める(SqLen3 のコメント)。
                                                float oM = (float)((o.r + o.g + o.b) * (1f / 3f));
                                                float ocR = (float)(o.r - oM), ocG = (float)(o.g - oM), ocB = (float)(o.b - oM);
                                                bool flat = true;
                                                int ty1 = Mathf.Min(h - 1, yy + R), tx0 = Mathf.Max(0, xx - R), tx1 = Mathf.Min(w - 1, xx + R);
                                                for (int ny = Mathf.Max(0, yy - R); ny <= ty1 && flat; ny++) {
                                                    int r3 = ny * w;
                                                    for (int nx = tx0; nx <= tx1; nx++) {
                                                        if (originalPixels[r3 + nx].a == 0) { flat = false; break; }
                                                    }
                                                }
                                                for (int ny = yy - 1; ny <= yy + 1 && flat; ny++) {
                                                    if (ny < 0 || ny >= h) {
                                                        continue;
                                                    }
                                                    int r3 = ny * w;
                                                    for (int nx = xx - 1; nx <= xx + 1; nx++) {
                                                        if (nx < 0 || nx >= w) {
                                                            continue;
                                                        }
                                                        int k = r3 + nx;
                                                        if (k == j) {
                                                            continue;
                                                        }
                                                        if (strength[k] > 0f && !thin.Is(k)) { flat = false; break; }
                                                        Color32 q = originalPixels[k];
                                                        float qM = (float)((q.r + q.g + q.b) * (1f / 3f));
                                                        float eR0 = (float)((float)(q.r - qM) - ocR);
                                                        float eG0 = (float)((float)(q.g - qM) - ocG);
                                                        float eB0 = (float)((float)(q.b - qM) - ocB);
                                                        if (SqLen3(eR0, eG0, eB0) > flatSq) { flat = false; break; }
                                                    }
                                                }
                                                fc = flat ? FlatYesB : FlatNoB;
                                                flatL[gr2 + xx] = fc;
                                            }
                                            if (fc != FlatYesB) {
                                                continue;
                                            }
                                            bR += o.r; bG += o.g; bB += o.b; bN++;
                                        }
                                    }
                                }
                                float cbR = 0f, cbG = 0f, cbB = 0f, bM = 0f;
                                if (bN > 0) {
                                    // 面の平均・明るさ・色度は 1 演算ごとに丸める(SqLen3 のコメント。ClassifyMixture が明るさの差 24 と比べる)。
                                    float inv = (float)(1f / bN);
                                    float mR = (float)(bR * inv), mG = (float)(bG * inv), mB = (float)(bB * inv);
                                    bM = (float)((float)((float)(mR + mG) + mB) * (1f / 3f));
                                    cbR = (float)(mR - bM); cbG = (float)(mG - bM); cbB = (float)(mB - bM);
                                }

                                // 近くの素材色で判定し、それで説明できない(より鮮やか / そもそも無い)ときはゾーンの素材色で。
                                float alpha = 0f;
                                int kind = MixOther;
                                bool useLocal = local;
                                if (local) {
                                    kind = ClassifyMixture(cpR, cpG, cpB, pM, lcR, lcG, lcB, lc2, lfM,
                                        bN > 0, cbR, cbG, cbB, bM, lNoise, out alpha);
                                }
                                if ((!local || kind == MixOver) && hasZoneMaterial && !asUnselected) {
                                    useLocal = false;
                                    kind = ClassifyMixture(cpR, cpG, cpB, pM, zcR, zcG, zcB, zc2, zM,
                                        bN > 0, cbR, cbG, cbB, bM, lNoise, out alpha);
                                }

                                if (kind == MixMaterial) {
                                    // 素材そのもの・素材の濃淡。弱く選択されているなら全強度で塗る(確かな選択は従来どおり)。
                                    // 未選択でも、選択に囲まれた小さな穴(8 方向それぞれ B 以内に確かな選択がある)なら同じく
                                    // 全強度で塗る。色のばらつきで主マッチから漏れた素材の点・列を残さないため。囲まれている
                                    // ことを条件にするので選択の外側へは広がらない(境界の外の画素は外向きの方向に選択が無い)。
                                    if (!isSolid && (st > 0f || (thinBits != null && (thinBits[y * wpr + (x >> 6)] & xBit) != 0) || IsEnclosedBySelection(sb, wpr, x, y, w, h, B))) {
                                        mixAlpha[i] = MixAsMaterial;
                                        chunk.Add(new MixPaint { Index = i, Kind = MixPaintMaterial });
                                    }
                                    continue;
                                }
                                if (kind == MixBackground) {
                                    if (st > 0f) {
                                        // 選択されているが素材が乗っていない → 変えない
                                        mixAlpha[i] = 0f;
                                        chunk.Add(new MixPaint { Index = i, Kind = MixPaintKeep });
                                        break;
                                    }
                                    continue;
                                }
                                if (kind != MixMixture) {
                                    continue;   // 説明できない画素は従来の経路(strength どおり)
                                }

                                // F' − F は塗り(PaintMixtureBand)で、素材色をパイプラインが内側を塗るのと同じ関数に通して求める。
                                // ここでは素材色 F と、F' に要る領域の明るさ(塗り先に依らない)だけを並べる。
                                if (useLocal) {
                                    int fAt = setIdx[0];
                                    if (orientFree && regMidMap != null) {
                                        // 向きに依らない版は、素材色の画素の並びの先頭(走査の順で先の画素。上下を反転すると変わる)ではなく、
                                        // 領域の地図の値(明るさ・上端)が最小の画素から引く。
                                        int best = -1;
                                        for (int k = 0; k < setN; k++) {
                                            int j = setIdx[k];
                                            if (!(regMidMap[j] >= 0f)) {
                                                continue;
                                            }
                                            if (best < 0 || regMidMap[j] < regMidMap[best]
                                                || (regMidMap[j] == regMidMap[best] && regUpMap != null && regUpMap[j] < regUpMap[best])) {
                                                best = j;
                                            }
                                        }
                                        if (best >= 0) {
                                            fAt = best;
                                        }
                                    }
                                    bool hasMapL = regMidMap != null && regMidMap[fAt] >= 0f;
                                    chunk.Add(new MixPaint {
                                        Index = i, Alpha = alpha, Kind = MixPaintLocal,
                                        FR = (byte)Mathf.Clamp(Mathf.RoundToInt(lfR), 0, 255),
                                        FG = (byte)Mathf.Clamp(Mathf.RoundToInt(lfG), 0, 255),
                                        FB = (byte)Mathf.Clamp(Mathf.RoundToInt(lfB), 0, 255),
                                        RegL = hasMapL ? regMidMap[fAt] : regLmid,
                                        RegU = hasMapL && regUpMap != null ? regUpMap[fAt] : AchromaFormOffset,
                                    });
                                } else {
                                    chunk.Add(new MixPaint { Index = i, Alpha = alpha, Kind = MixPaintZone, FR = zRb, FG = zGb, FB = zBb });
                                }
                                mixAlpha[i] = alpha;
                                break;
                            }
                        }
                    }
                    return chunk;
                }, _ => { });
            } finally {
                if (flatMemo != null) {
                    s_bytePool.Return(flatMemo);
                }
                if (innerBits != null) {
                    s_bytePool.Return((byte*)innerBits);
                }
                if (keptInnerBits != null) {
                    s_bytePool.Return((byte*)keptInnerBits);
                }
                if (keptSelBits != null) {
                    s_bytePool.Return((byte*)keptSelBits);
                }
                if (unselBits != null) {
                    s_bytePool.Return((byte*)unselBits);
                }
                if (thinBits != null) {
                    s_bytePool.Return((byte*)thinBits);
                }
                if (anyBits != null) {
                    s_bytePool.Return((byte*)anyBits);
                }
                if (selBits != null) {
                    s_bytePool.Return((byte*)selBits);
                }
            }
        }

        /// <summary>
        /// 「内側の選択画素」(3×3 が全部 sel)のビット列 inner を、行 y0..y1 だけ作る。範囲の外と画像の外の sel のビットは 0 なので、
        /// 3×3 を範囲で切って数えて 9 に届くことと、3×3 の 9 ビットが全部立つことは同じ。
        /// </summary>
        private static void BuildInnerBits(ulong* sel, ulong* inner, int wpr, int h, int y0, int y1, ParallelOptions po) {
            Parallel.For(y0, y1 + 1, po, y => {
                int ob = y * wpr;
                for (int k = 0; k < wpr; k++) {
                    ulong acc = ~0UL;
                    for (int dy = -1; dy <= 1; dy++) {
                        int yy = y + dy;
                        if (yy < 0 || yy >= h) {
                            acc = 0;
                            break;
                        }
                        int o = yy * wpr;
                        ulong s = sel[o + k];
                        ulong left = (s << 1) | (k > 0 ? sel[o + k - 1] >> 63 : 0UL);         // ビット x に x-1 を
                        ulong right = (s >> 1) | (k + 1 < wpr ? sel[o + k + 1] << 63 : 0UL);  // ビット x に x+1 を
                        acc &= s & left & right;
                    }
                    inner[ob + k] = acc;
                }
            });
        }
    }
}
