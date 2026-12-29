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
        // 無彩フチ消し(AnalyzeAchromaFringe)の定数。マッチ境界の外側に残る「地色の残った」混色画素
        // (背景より地色寄り=明るく、暗い再着色色に対し明るいフチに見える)を α 分解で背景へ寄せて消す。
        private const int AchromaFringeMatchRadius = 2;    // マッチ境界からこの px 以内の外側を対象
        private const float AchromaFringeMinAlpha = 0.05f; // これ未満=地色の残りがほぼ無い→触らない
        private const float AchromaFringeMaxAlpha = 0.70f; // これ超=地色寄り→除外(白拒否を維持)
        private const int AchromaFringeBgRadius = 4;       // BG 推定の窓半径
        // AnalyzeAchromaFringe が maskExcluded を読む最大マージン(bbox からの距離)。
        // 書き込み側は bbox±MatchRadius、BG ドナー収集はさらに ±BgRadius まで読む。
        // 呼び出し側はこのマージン分だけ除外フラグを埋めれば足りる(単一ソース化して
        // 「呼び出し側が狭く埋めて未初期化を読む」事故を防ぐ)。
        internal const int AchromaFringeExclusionMargin =
            AchromaFringeMatchRadius + AchromaFringeBgRadius;

        /// <summary>
        /// AA 境界での α 分解 + 再合成（color decontamination / alpha matting）。
        /// 元テクスチャは「pixel = α × FG + (1-α) × BG」で合成されているため、
        /// 通常の再着色(RecolorPixel)を直接適用すると AA ピクセル（混色）が薄汚れた中間色になる（halo）。
        /// このメソッドは BG を局所近傍の strength=0 ピクセルから推定し、
        /// α を RGB 空間の射影で計算して、新色 target で再合成する。
        ///
        /// shares は、弱い強さが「2 つの色の混ざりの割合」として決まっているか(新しい選択)。真なら、ぼけた縁の途中の画素は固めない(<see cref="IsEdgeShare"/>)。縁の塗りは混色の段(<see cref="AnalyzeShareEdges"/>)が
        /// 受け持つので、solidifyOnly と一緒に使う。
        ///
        /// 判定と塗りを分けてある(0.5.0 の E3)。ここは判定(塗り先を読まない): 強さを固める画素は strength に 1 を書き、
        /// α 分解する縁の画素は被覆率と背景の色を paints に積む。塗り(<see cref="PaintDecontamination"/>)が
        /// aaMask[i] = true と decontaminatedPixels[i] = α·塗り先 + (1−α)·背景 を書く。aaMask が立った画素は合成の段が
        /// decontaminatedPixels[i] で塗り、それ以外は通常の再着色にフォールバックする。
        /// </summary>
        private static void DecontaminateAaBoundary(
            Color32* originalPixels, float* strength, int w, int h,
            Color sampleColor,
            int radius, float interiorThreshold,
            PaintListBuilder<EdgePaint> paints, bool hasMatch = true,
            CancellationToken ct = default, bool* maskExcluded = null,
            int boxMinX = 0, int boxMinY = 0, int boxMaxX = -1, int boxMaxY = -1,
            bool solidifyOnly = false, PaintPixels interiorMix = default, bool shares = false) {
            // solidifyOnly(混色帯モード)では縁を分解しない(DecomposeAaPixel を呼ばない)ので、paints は null でよい。
            // そうでないときは要る。
            if (paints == null && !solidifyOnly) {
                throw new ArgumentNullException(nameof(paints));
            }
            // マッチ皆無(strength>0 が無い)なら AA 境界画素も存在しないので、背景の推定を丸ごと省く。
            if (!hasMatch) {
                return;
            }

            // 処理矩形(P2-7 の後段 bbox)。α 分解が触るのは 0<strength<interiorThreshold の画素だけ=
            // 定義上 strength>0 の bbox 内なので、矩形外は前後で常に無変更=出力ビット不変。
            // 未指定(boxMaxX<0)なら従来どおり全画素。背景(ドナー)は矩形の各画素から窓 ±radius だけ読む。
            if (boxMaxX < 0) { boxMinX = 0; boxMinY = 0; boxMaxX = w - 1; boxMaxY = h - 1; }

            var decontamPo = CoreParallelism.Options(ct);
            int winSide = 2 * radius + 1;
            float interiorBgDensityMin = Mathf.Max(1f, (float)(winSide * winSide * DecontamInteriorBgFrac));
            // α 分解の対象(0<strength<しきい)は選択の縁の細い帯であることが多い。その数を先に数え、
            // 候補の窓を直接足す方が安ければそうする(矩形全体の窓和 ×4 と作業配列 5 本を払わない)。
            // 足す値は 0..255 の整数(と個数)で、窓和は最大 (2·12+1)²·255 < 2^24 なので、どちらの経路で数えても
            // 同じ整数になり、出力はビット単位で同じ。
            long candCount = CountDecontamCandidates(strength, w, boxMinX, boxMinY, boxMaxX, boxMaxY,
                interiorThreshold, decontamPo, interiorMix);
            if (candCount == 0) {
                return;
            }
            long boxArea = (long)(boxMaxX - boxMinX + 1) * (boxMaxY - boxMinY + 1);
            int costRatio = solidifyOnly ? DecontamDirectCostRatioSolid : DecontamDirectCostRatioFull;
            if (candCount * winSide * winSide <= costRatio * boxArea) {
                DecontaminateAaDirect(originalPixels, strength, w, h, sampleColor, radius,
                    interiorThreshold, interiorBgDensityMin, paints, maskExcluded,
                    boxMinX, boxMinY, boxMaxX, boxMaxY, solidifyOnly, decontamPo, interiorMix, shares);
                return;
            }

            DecontaminateAaBanded(originalPixels, strength, w, h, sampleColor, radius,
                interiorThreshold, interiorBgDensityMin, paints, maskExcluded,
                boxMinX, boxMinY, boxMaxX, boxMaxY, solidifyOnly, decontamPo, interiorMix, shares);
        }

        /// <summary>
        /// デコンタミの塗り(塗り先で決まる最後の式。0.5.0 の E3)。aaMask(null なら借りていない)を全部消してから、判定が積んだ
        /// 縁の画素に印を立て、decontaminatedPixels[i] = α·塗り先 + (1−α)·背景 を書く(a には被覆率。DecontamCoverageByte)。
        /// decontaminatedPixels は印を立てた位置だけ書き、合成の段もその位置だけ読む(混色帯の塗りが同じ配列の別の画素に書く)。
        /// </summary>
        private static void PaintDecontamination(PaintList<EdgePaint> paints, bool* aaMask, Color32* decontaminatedPixels,
            int len, Color targetColor, ParallelOptions po) {
            // aaMask は合成の段が範囲の全画素で読むので、全部消してから書く(作業配列はゼロ初期化されない)。
            if (aaMask != null) {
                ClearWork(aaMask, 0, len);
            }
            int count = paints != null ? paints.Count : 0;
            if (count == 0) {
                return;
            }
            EdgePaint* items = paints.Items;
            float tR = (float)(targetColor.r * 255f);
            float tG = (float)(targetColor.g * 255f);
            float tB = (float)(targetColor.b * 255f);
            ForEachPaletteChunk(count, po, (k0, k1) => {
                for (int k = k0; k < k1; k++) {
                    EdgePaint e = items[k];
                    float alpha = e.Alpha;
                    float oneMinusAlpha = (float)(1f - alpha);
                    float resR = (float)((float)(alpha * tR) + (float)(oneMinusAlpha * e.BR));
                    float resG = (float)((float)(alpha * tG) + (float)(oneMinusAlpha * e.BG));
                    float resB = (float)((float)(alpha * tB) + (float)(oneMinusAlpha * e.BB));
                    aaMask[e.Index] = true;
                    decontaminatedPixels[e.Index] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(resR), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(resG), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(resB), 0, 255),
                        DecontamCoverageByte(alpha));
                }
            });
        }

        // ‖sample - BG‖² の下限(≈1 階調)。これ未満は sample≈BG で α が定義できない。
        private const float DecontamDegenEps = 1f;

        // [DecontamBeyondSampleNote] サンプルを BG と反対側へ越えた画素(射影の α > 1。例: サンプルより明るい
        // 白い布の純白、暗いサンプルより暗い陰)は、BG とサンプルの混色ではなく素材そのものの濃淡。α を 1 に
        // 丸めて目標色をそのまま塗ると、明るさを保つ再着色をした内側と段差ができ、縁が目標色の線になっていた
        // (実測 2026-10-20、固定設定: 生成りの上衣の模様のまわりの暗い帯、暗い布の白い三角のまわりの明るい
        // 縁取り、淡い部品の鮮やかな輪郭)。分解しないだけ(部分強度のまま)だと元の色の輪やまだらが残ったので、
        // 内部と同じく強度 1 に固めて通常の再着色に任せる。線分から外れる色(距離の判定)は従来どおり触らない。

        // デコンタミの縁の色(decontaminatedPixels)の a には、元の α ではなく α 分解の被覆率(0..1)を 0..255 で詰める。
        // 合成(ComposeStage)は a を元の画素の α に戻して書くので出力は変わらない。縁の画素がどれだけこのゾーンの
        // 素材かを合成の段まで運ぶため(点検 再着色-2 の準備。画素数の大きさのバッファを増やさない)。
        // 混色帯(MixtureBand)が同じバッファに書く色の a は従来どおり元の α。
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static byte DecontamCoverageByte(float alpha) => (byte)Mathf.Clamp(Mathf.RoundToInt((float)(alpha * 255f)), 0, 255);

        /// <summary>
        /// α 分解の縁(デコンタミ・無彩のフチ消し)が前景に塗る色 T_eff(点検 D-16)。
        /// 縁は「α·サンプル + (1−α)·背景」と見て、前景のサンプルを塗り先 T へ置き換える。ところが内側は T そのものでなく、
        /// 再着色の核(<see cref="RecolorPixel"/>)の補正(outputSaturation・基準色の補正・無彩パスの余白)を通った色で
        /// 塗られる。T のままだと α≈1 の縁が内側と食い違う(白→黒で内側は L 0.16 なのに縁は 0 の暗い輪、
        /// outputSaturation &lt; 1 で縁だけ鮮やか)。前景のサンプルを内側と同じ写し方に通した色を塗る
        /// (混色帯が素材色を RecolorPixel に通すのと同じ考え方)。
        /// 地色の基準はサンプル自身の L(無彩パスで各成分の地色が中心へ写るのにそろえる)。白側の余白 regUp は呼び出し側が
        /// 渡す(縁の画素の成分の地図の値、無ければ AchromaFormOffset。内側の合成と同じ決め方)。
        /// </summary>
        private readonly struct EdgeForeground {
            private readonly byte _sR, _sG, _sB;
            private readonly float _sL, _sV;

            internal EdgeForeground(Color sampleColor) {
                _sR = (byte)Mathf.Clamp(Mathf.RoundToInt((float)(sampleColor.r * 255f)), 0, 255);
                _sG = (byte)Mathf.Clamp(Mathf.RoundToInt((float)(sampleColor.g * 255f)), 0, 255);
                _sB = (byte)Mathf.Clamp(Mathf.RoundToInt((float)(sampleColor.b * 255f)), 0, 255);
                OkLab.RgbToOklab(_sR, _sG, _sB, out _sL, out _, out _);
                _sV = Mathf.Max(_sR, Mathf.Max(_sG, _sB)) / 255f;   // Color.RGBToHSV の V と同じ(画素の pixV と同じ量)
            }

            /// <summary>前景のサンプルを内側と同じ写し方に通した色(α は使わない)。</summary>
            internal Color32 Target(in RecolorParams p, float regUp) => RecolorPixel(_sR, _sG, _sB, _sV, 1f, in p, _sL, regUp);
        }

        // BG–sample 線分からの距離² の上限(各 ch 約 31 階調)。これを超える色は α 分解の前提
        // (2 色の混色)が成り立たない。AA デコンタミの両経路と無彩フチ消しで共通。
        private const float DecontamLineDistSqMax = 3000f;

        // 候補の窓を直接足す方を選ぶ目安: 候補数 × 窓の面積 ≤ この値 × 矩形の面積。
        // 矩形全体の窓和は窓の半径に依らず 1 画素あたり一定(作業配列の充填 + 窓和の 2 パス)で、
        // 色の和も要る経路(4 ch)は密度だけの経路(1 ch)の約 3.5 倍かかる。.NET 8 の実測
        // (4K、半径 4)で損益分岐はおよそ 45 と 13。読み比べの誤差を見込んで少し手前に置く。
        private const int DecontamDirectCostRatioFull = 32;
        private const int DecontamDirectCostRatioSolid = 8;

        /// <summary>矩形内の α 分解の対象(0 &lt; strength &lt; interiorThreshold)の数。</summary>
        private static long CountDecontamCandidates(float* strength, int w,
            int boxMinX, int boxMinY, int boxMaxX, int boxMaxY, float interiorThreshold, ParallelOptions po, PaintPixels interiorMix = default) {
            long total = 0;
            RowLoop.For(boxMinY, boxMaxY + 1, po, () => 0L, (y, acc) => {
                int rowOff = y * w;
                for (int x = boxMinX; x <= boxMaxX; x++) {
                    float s = strength[rowOff + x];
                    if (!(s <= 0f || s >= interiorThreshold || !interiorMix.MayAdjust(rowOff + x))) {
                        acc++;   // 本体の候補判定と同じ形(NaN も同じ側)
                    }
                }
                return acc;
            }, acc => Interlocked.Add(ref total, acc));
            return total;
        }

        /// <summary>
        /// DecontaminateAaBoundary の候補がまばらなときの経路。背景(ドナー)の窓和を、候補の画素に
        /// ついてだけ窓を直接足して求める。ドナーの条件・判定・再合成は矩形全体の経路と同じ。
        /// 候補を固める(strength=1)書き込みは並行して読まれるが、ドナーの条件(strength ≤ 0)は
        /// 候補(strength &gt; 0)の書き換えで変わらないので、読む順序に依存しない。
        /// </summary>
        private static void DecontaminateAaDirect(
            Color32* originalPixels, float* strength, int w, int h,
            Color sampleColor, int radius,
            float interiorThreshold, float interiorBgDensityMin,
            PaintListBuilder<EdgePaint> paints, bool* maskExcluded,
            int boxMinX, int boxMinY, int boxMaxX, int boxMaxY, bool solidifyOnly, ParallelOptions po, PaintPixels interiorMix = default, bool shares = false) {
            float sR = (float)(sampleColor.r * 255f);
            float sG = (float)(sampleColor.g * 255f);
            float sB = (float)(sampleColor.b * 255f);
            // 縁を分解しない(solidifyOnly)ときは並びを持たない(塊を作らない)。
            Func<PaintListBuilder<EdgePaint>.Chunk> newChunk = paints != null ? paints.NewChunk : (() => null);
            RowLoop.For(boxMinY, boxMaxY + 1, po, newChunk, (y, chunk) => {
                int rowOff = y * w;
                int wy0 = Mathf.Max(0, y - radius), wy1 = Mathf.Min(h - 1, y + radius);
                for (int x = boxMinX; x <= boxMaxX; x++) {
                    int i = rowOff + x;
                    float s = strength[i];
                    if (s <= 0f || s >= interiorThreshold || !interiorMix.MayAdjust(i)) {
                        continue;
                    }
                    int wx0 = Mathf.Max(0, x - radius), wx1 = Mathf.Min(w - 1, x + radius);
                    int sumR = 0, sumG = 0, sumB = 0, cnt = 0;
                    for (int yy = wy0; yy <= wy1; yy++) {
                        int r2 = yy * w;
                        for (int xx = wx0; xx <= wx1; xx++) {
                            int j = r2 + xx;
                            if (!(strength[j] <= 0f)) {
                                continue;   // ドナーの条件は矩形全体の経路と同じ形
                            }
                            Color32 o = originalPixels[j];
                            if (o.a == 0) {
                                continue;
                            }
                            if (maskExcluded != null && maskExcluded[j]) {
                                continue;
                            }
                            sumR += o.r; sumG += o.g; sumB += o.b; cnt++;
                        }
                    }
                    float density = cnt;
                    if (density < interiorBgDensityMin) {
                        // 背景が実質無い=選択の内部(矩形全体の経路と同じ)
                        if (!shares || !IsEdgeShare(strength, w, h, x, y, radius)) {
                            strength[i] = 1f;
                        }
                        continue;
                    }
                    if (solidifyOnly) {
                        continue;
                    }
                    DecomposeAaPixel(i, sumR, sumG, sumB, density, originalPixels, strength, chunk, sR, sG, sB);
                }
                return chunk;
            }, _ => { });
        }

        // 近くに塗らない画素が(ほとんど)無い弱い画素 (x, y) が、数画素かけてぼけた縁の途中か。上下左右のどれかへ、強さが増えずに下がっていく画素だけを伝って
        // (ThinEdgeReach 画素まで)塗らない画素に着き、その着いた所のまわりの過半が塗らない画素なら、縁。着かないか、着いた先が点のように小さいなら、細かい線や質感の
        // 間で割合を読み違えた画素なので、選択の内部として固める。
        // 縁の置き換えは並列に固めながらこれを呼ぶが、伝う途中の画素は、同じ向きへ伝って同じ所に着くのでどれも縁で、固められない。固めた画素は強さ 1 で、そこから
        // 先へは伝わない(固める前も着けなかった画素)。そのため、ほかのスレッドが固めている最中に読んでも結果は変わらない。固めても 1 に届かない段
        // (SolidifyAchromaInterior)は、全部見終えてから書く。
        internal static bool IsEdgeShare(float* strength, int w, int h, int x, int y, int radius) {
            for (int d = 0; d < 4; d++) {
                int dx = d == 0 ? 1 : d == 1 ? -1 : 0, dy = d == 2 ? 1 : d == 3 ? -1 : 0;
                float last = strength[(long)y * w + x];
                int xx = x, yy = y;
                for (int k = 1; k <= ThinEdgeReach; k++) {
                    xx += dx;
                    yy += dy;
                    if (xx < 0 || xx >= w || yy < 0 || yy >= h) {
                        break;
                    }
                    float s = strength[(long)yy * w + xx];
                    if (s <= 0f) {
                        if (IsMostlyUnpainted(strength, w, h, xx, yy, radius)) {
                            return true;
                        }
                        break;
                    }
                    if (s > last || s >= DecontaminationInteriorThreshold) {
                        break;
                    }
                    last = s;
                }
            }
            return false;
        }

        // (x, y) の ±radius(画像の中だけ)の過半が、塗らない画素か。除外マスクで塗らない画素も数える(隣の部品や地をマスクで守っても、縁は縁のまま)。
        private static bool IsMostlyUnpainted(float* strength, int w, int h, int x, int y, int radius) {
            int x0 = Mathf.Max(0, x - radius), x1 = Mathf.Min(w - 1, x + radius), y0 = Mathf.Max(0, y - radius), y1 = Mathf.Min(h - 1, y + radius);
            int count = 0;
            for (int yy = y0; yy <= y1; yy++) {
                for (int xx = x0; xx <= x1; xx++) {
                    long j = (long)yy * w + xx;
                    count += strength[j] <= 0f ? 1 : 0;
                }
            }
            return count >= (float)(RegionMap.MajorityShare * ((x1 - x0 + 1) * (y1 - y0 + 1)));
        }

        /// <summary>
        /// AA 境界の 1 画素の α 分解と再合成(候補がまばらな経路・密な経路で共通。式はここだけ)。
        /// 背景 B = 窓のドナーの和 ÷ 個数(density)。画素を B → サンプルの線分へ射影して被覆率 α を求め、
        /// 線分から大きく外れる色は触らない。サンプルを越えた画素(α &gt; 1)は素材そのものとして強度 1 に固める
        /// (DecontamBeyondSampleNote)。それ以外は被覆率 α と背景 B を chunk に積む(塗り PaintDecontamination が
        /// 「α·塗り先 + (1−α)·B」を decontaminatedPixels に書いて aaMask を立てる)。
        /// 無彩のフチ消し(AnalyzeAchromaFringe)の α 分解は、α を一続きの式で出す・通す α の範囲が違うなど式の形が違うので、
        /// ここへは寄せていない(寄せると、浮動小数の途中の持ち方が変わって結果が動きうる)。
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static void DecomposeAaPixel(int i, int sumR, int sumG, int sumB, float density,
            Color32* originalPixels, float* strength, PaintListBuilder<EdgePaint>.Chunk chunk,
            float sR, float sG, float sB) {
            float bR = (float)(sumR / density);
            float bG = (float)(sumG / density);
            float bB = (float)(sumB / density);

            float dirR = (float)(sR - bR);
            float dirG = (float)(sG - bG);
            float dirB = (float)(sB - bB);
            float dirSq = (float)((float)((float)(dirR * dirR) + (float)(dirG * dirG)) + (float)(dirB * dirB));
            if (dirSq < DecontamDegenEps) {
                return; // sample ≈ BG → α が定義できない
            }

            float pR = originalPixels[i].r;
            float pG = originalPixels[i].g;
            float pB = originalPixels[i].b;

            float dot = (float)((float)((float)((float)(pR - bR) * dirR) + (float)((float)(pG - bG) * dirG)) + (float)((float)(pB - bB) * dirB));
            float alpha = (float)(dot / dirSq);
            bool beyondSample = alpha > 1f;
            if (alpha < 0f) {
                alpha = 0f;
            } else if (beyondSample) {
                alpha = 1f;
            }

            // BG–sample 線分から大きく外れる色は、α 分解の前提が成り立たないためスキップする。
            float projR = (float)(bR + (float)(alpha * dirR));
            float projG = (float)(bG + (float)(alpha * dirG));
            float projB = (float)(bB + (float)(alpha * dirB));
            float distSq = (float)((float)((float)((float)(pR - projR) * (float)(pR - projR)) + (float)((float)(pG - projG) * (float)(pG - projG))) + (float)((float)(pB - projB) * (float)(pB - projB)));
            if (distSq > DecontamLineDistSqMax) {
                return; // 許容誤差。各チャンネル約31のズレまで許容
            }

            // サンプルを BG と反対側へ越えた画素は素材そのもの(説明は DecontamBeyondSampleNote)。
            if (beyondSample) {
                strength[i] = 1f;
                return;
            }

            chunk.Add(new EdgePaint { Index = i, Alpha = alpha, BR = bR, BG = bG, BB = bB });
        }

        // DecontaminateAaBanded の帯の行数の上限。帯ごとに窓の上下 radius 行ぶん余分に足すので、窓より十分に高くする。
        private const int DecontamBandRows = 128;
        // 同、下限(窓の高さ 2·radius+1 の何倍か)。矩形が低いときは、並列度ぶんに分かれるように帯を低くするが、
        // これより低くはしない(帯ごとの余分が、帯の行数の 1/4 を超えない)。
        private const int DecontamBandMinWindows = 4;

        /// <summary>
        /// DecontaminateAaBoundary の候補が密なときの経路。背景(ドナー)の窓和を、行の帯ごとに列の和を
        /// 縦に滑らせ、行の中で横に滑らせて求める。以前は 4 ch の窓和を全画面の float 配列(作業 6 本。
        /// 4K で 384MB)に箱フィルタで作っていた。足す値は 0..255 の整数(と個数)で、窓は画像の端で切る。
        /// 窓和は最大 (2·12+1)²·255 &lt; 2^24 なので、float で足していた頃も常に正確な整数で、整数で数えた値を
        /// float にしたものと同じ=出力はビット単位で同じ。
        /// ドナーの条件(strength ≤ 0)は候補(strength &gt; 0)を固める書き込みで変わらないので、
        /// 帯を並行に処理しても読む値は同じ(DecontaminateAaDirect と同じ理由)。
        /// </summary>
        private static void DecontaminateAaBanded(
            Color32* originalPixels, float* strength, int w, int h,
            Color sampleColor, int radius,
            float interiorThreshold, float interiorBgDensityMin,
            PaintListBuilder<EdgePaint> paints, bool* maskExcluded,
            int boxMinX, int boxMinY, int boxMaxX, int boxMaxY, bool solidifyOnly, ParallelOptions po, PaintPixels interiorMix = default, bool shares = false) {
            float sR = (float)(sampleColor.r * 255f);
            float sG = (float)(sampleColor.g * 255f);
            float sB = (float)(sampleColor.b * 255f);
            // 列の和を持つ範囲 = 横の窓が読む列(矩形 ± radius を画像の端で切る)。
            int cx0 = Mathf.Max(0, boxMinX - radius), cx1 = Mathf.Min(w - 1, boxMaxX + radius);
            int span = cx1 - cx0 + 1;
            int nch = solidifyOnly ? 1 : 4;
            // 帯の行数は矩形の高さから決める: 並列度ぶんに分かれる高さを、下限(窓の高さの DecontamBandMinWindows 倍)と
            // 上限(DecontamBandRows)の間に収める。固定の 128 行だと、横に長く低い矩形(高さ 128 行以下)が 1 本の帯に
            // なって 1 スレッドで走っていた。窓和は整数なので、帯の分け方を変えても値は同じ(出力はビット単位で同じ)。
            int boxRows = boxMaxY - boxMinY + 1;
            int workers = Math.Max(1, po.MaxDegreeOfParallelism);
            int bandRows = Math.Min(DecontamBandRows,
                Math.Max(DecontamBandMinWindows * (2 * radius + 1), (boxRows + workers - 1) / workers));
            int bandCount = (boxRows + bandRows - 1) / bandRows;
            // スレッドごとの状態: 列の和(作業配列)と、縁の並びの塊(縁を分解しない solidifyOnly では null)。
            RowLoop.For(0, bandCount, po,
                () => ((IntPtr)s_intPool.Rent(span * nch), paints?.NewChunk()),
                (band, local) => {
                    int* cols = (int*)local.Item1;
                    var chunk = local.Item2;
                    int* colD = cols;
                    int* colR = solidifyOnly ? null : cols + span;
                    int* colG = solidifyOnly ? null : cols + 2 * span;
                    int* colB = solidifyOnly ? null : cols + 3 * span;
                    for (int k = 0; k < span * nch; k++) {
                        cols[k] = 0;
                    }
                    int by0 = boxMinY + band * bandRows;
                    int by1 = Math.Min(boxMaxY, by0 + bandRows - 1);
                    // 行 yy のドナーを列の和へ足す(sign = +1)・引く(-1)。
                    void AddRow(int yy, int sign) {
                        int rb = yy * w;
                        for (int x = cx0; x <= cx1; x++) {
                            int j = rb + x;
                            if (!(strength[j] <= 0f)) {
                                continue;
                            }
                            Color32 o = originalPixels[j];
                            if (o.a == 0) {
                                continue;
                            }
                            if (maskExcluded != null && maskExcluded[j]) {
                                continue;
                            }
                            int c = x - cx0;
                            colD[c] += sign;
                            if (colR != null) { colR[c] += sign * o.r; colG[c] += sign * o.g; colB[c] += sign * o.b; }
                        }
                    }
                    for (int yy = Math.Max(0, by0 - radius), ye = Math.Min(h - 1, by0 + radius); yy <= ye; yy++) {
                        AddRow(yy, 1);
                    }
                    for (int y = by0; y <= by1; y++) {
                        if (y > by0) {
                            int sub = y - 1 - radius, add = y + radius;
                            if (sub >= 0) {
                                AddRow(sub, -1);
                            }
                            if (add < h) {
                                AddRow(add, 1);
                            }
                        }
                        int rowOff = y * w;
                        // 横の窓 [x-radius, x+radius] を画像の端で切った和を、x を進めながら滑らせる。
                        int sumD = 0, sumR = 0, sumG = 0, sumB = 0;
                        for (int xx = Math.Max(0, boxMinX - radius), xe = Math.Min(w - 1, boxMinX + radius); xx <= xe; xx++) {
                            int c = xx - cx0;
                            sumD += colD[c];
                            if (colR != null) { sumR += colR[c]; sumG += colG[c]; sumB += colB[c]; }
                        }
                        for (int x = boxMinX; x <= boxMaxX; x++) {
                            if (x > boxMinX) {
                                int subX = x - 1 - radius, addX = x + radius;
                                if (subX >= 0) {
                                    int c = subX - cx0;
                                    sumD -= colD[c];
                                    if (colR != null) { sumR -= colR[c]; sumG -= colG[c]; sumB -= colB[c]; }
                                }
                                if (addX < w) {
                                    int c = addX - cx0;
                                    sumD += colD[c];
                                    if (colR != null) { sumR += colR[c]; sumG += colG[c]; sumB += colB[c]; }
                                }
                            }
                            int i = rowOff + x;
                            float s = strength[i];
                            if (s <= 0f || s >= interiorThreshold || !interiorMix.MayAdjust(i)) {
                                continue;
                            }
                            float density = sumD;
                            if (density < interiorBgDensityMin) {
                                // 近傍 radius 内に背景(非選択)画素が実質無い = この弱AA画素は選択領域の「内部」。
                                // 背景が無いので α 分解で再合成できないが、内部なら元色を残すべきでない。weak strength
                                // のままだと再着色が部分的になり元色(例: 白文字×青地の縁の薄青)が残留する。full に
                                // 固めて完全再着色する(SolidifyAchromaInterior の有彩ターゲット版・内部限定)。
                                // 「実質無い」= 窓面積比 DecontamInteriorBgFrac 未満。点在ピンホール(偽ドナー)は
                                // 内部扱いで固め、境界(背景に面し密度が高い縁)は従来どおり α 分解されるので
                                // AA ソフトさは不変。
                                // 新しい選択(shares)の弱い強さは、ぼけた縁の途中なら 2 つの色の混ざりの割合なので固めない(IsEdgeShare。塗るのは混色の段)。
                                if (!shares || !IsEdgeShare(strength, w, h, x, y, radius)) {
                                    strength[i] = 1f;
                                }
                                continue;
                            }
                            if (solidifyOnly) {
                                continue;
                            }
                            DecomposeAaPixel(i, sumR, sumG, sumB, density, originalPixels, strength, chunk, sR, sG, sB);
                        }
                    }
                    return local;
                },
                local => s_intPool.Return((int*)local.Item1));
        }

        /// <summary>
        /// 無彩(白↔黒)再着色のエッジに残る「地色の残り」フチ消し(無彩ゾーンのみ呼ばれる)。
        /// 二値マッチ+デコンタミは選択 tolerance ちょうどで止まるため、その外側 1〜2px に
        /// 「地色↔背景の混色で、背景より地色寄り(=明るい)」画素が残り、暗い再着色色に対して明るい
        /// フチに見える。ここをマッチ境界の外側 AchromaFringeMatchRadius px に限り α 分解
        /// (出力 = α·target + (1-α)·背景)で背景側へ寄せてフチを消す。背景優勢(α 小)の画素だけ
        /// 対象にし、白寄り(α≈1)の画素は除外して白拒否を維持する。脚色でなく元の混色の打ち消し。
        ///
        /// maskExcluded: 除外マスク画素の位置(null=マスクなし)。呼び出し側は
        /// bbox±AchromaFringeExclusionMargin の範囲を必ず埋めること。
        /// DecontaminateAaBoundary と同じ 2 つの理由で参照する:
        ///   - BG ドナーから隠す … 除外画素は strength=0 だが「背景」ではない(サンプル同色の
        ///     保護パーツであり得る)。ドナーに入れると BG 推定がサンプル色で汚染される。
        ///   - 書き込み対象から外す … ユーザーが「触るな」と指定した画素であり、
        ///     target 混色を塗るのはマスク契約の違反。
        ///
        /// 判定と塗りを分けてある(0.5.0 の E3)。ここは判定(塗り先を読まない)で、触る画素の被覆率と背景の色を並びにして返す
        /// (持ち主は呼んだ側)。塗り(<see cref="PaintAchromaFringe"/>)が出力と占有率を書く。判定が読む占有率は上のゾーンが
        /// 書いたものだけ(触る画素は強さ ≤ 1e-4 で、同じゾーンの合成は書かない)。
        /// </summary>
        private static PaintList<EdgePaint> AnalyzeAchromaFringe(
            Color32* originalPixels, float* strength, float* claimed,
            int w, int h, Color sampleColor,
            int bbMinX, int bbMinY, int bbMaxX, int bbMaxY, CancellationToken ct = default,
            bool* maskExcluded = null, bool* claimedFlag = null) {
            float sR = (float)(sampleColor.r * 255f), sG = (float)(sampleColor.g * 255f), sB = (float)(sampleColor.b * 255f);
            int x0 = Mathf.Max(0, bbMinX - AchromaFringeMatchRadius);
            int x1 = Mathf.Min(w - 1, bbMaxX + AchromaFringeMatchRadius);
            int y0 = Mathf.Max(0, bbMinY - AchromaFringeMatchRadius);
            int y1 = Mathf.Min(h - 1, bbMaxY + AchromaFringeMatchRadius);
            if (x1 < x0 || y1 < y0) {
                return new PaintList<EdgePaint>(0);   // 対象矩形が空(マッチ皆無) → 何もしない
            }
            // フチ消しが触るのは矩形 [x0..x1]×[y0..y1] のうち、マッチ境界の外側(マッチから
            // AchromaFringeMatchRadius 以内の未マッチ画素)の細い帯だけ。
            //   ・「マッチが近くにあるか」は、範囲 F(矩形 ± 背景の窓の半径)の整数の累積和から引く
            //   ・背景(ドナー)の窓和は、帯の画素についてだけ窓を直接足す
            // 以前は窓和(半径 4)を作業配列 10 本と箱フィルタ ×5 で矩形全体に作っていた。足す値は
            // 0..255 の整数(と個数)で、窓和は最大 (2·4+1)²·255 < 2^24 なので浮動小数でも常に正確な整数。
            // ここで直接足した値と同じになり、出力はビット単位で同じ。
            const int FringeBgRadius = AchromaFringeBgRadius;
            int fx0 = Mathf.Max(0, x0 - FringeBgRadius), fx1 = Mathf.Min(w - 1, x1 + FringeBgRadius);
            int fy0 = Mathf.Max(0, y0 - FringeBgRadius), fy1 = Mathf.Min(h - 1, y1 + FringeBgRadius);
            int fw = fx1 - fx0 + 1, fh = fy1 - fy0 + 1;
            int* satM = null;
            var paints = new PaintListBuilder<EdgePaint>();
            try {
                satM = s_intPool.Rent(fw * fh);
                var po = CoreParallelism.Options(ct);
                // マッチ指標(strength > MatchStrengthFloor)の累積和。近傍の窓(±AchromaFringeMatchRadius)は F の内側か、
                // F と同じく画像の端で切られる(F = 矩形 ± 背景の窓の半径 ⊇ 矩形 ± マッチの窓の半径)。
                BuildCountSat(strength, satM, w, fx0, fy0, fx1, fy1, po, ColorZone.MatchStrengthFloor);
                var satML = satM;
                RowLoop.For(y0, y1 + 1, po, paints.NewChunk, (y, chunk) => {
                    int row = y * w;
                    int wy0 = Mathf.Max(0, y - FringeBgRadius), wy1 = Mathf.Min(h - 1, y + FringeBgRadius);
                    for (int xs = x0; xs <= x1; xs += MixSegment) {
                        int xe = Mathf.Min(x1, xs + MixSegment - 1);
                        // 行の区間の ±AchromaFringeMatchRadius にマッチが無ければ、区間のどの画素も「マッチ境界の
                        // 近傍」でない(画素の窓は区間の窓の内側)。画素ごとの判定と同じ結論なのでまとめて飛ばす。
                        if (CountInRect(satML, fw, fx0, fy0, fx1, fy1,
                                xs - AchromaFringeMatchRadius, y - AchromaFringeMatchRadius,
                                xe + AchromaFringeMatchRadius, y + AchromaFringeMatchRadius) < 1) {
                            continue;
                        }
                        for (int x = xs; x <= xe; x++) {
                            int i = row + x;
                            if (strength[i] > 1e-4f) {
                                continue;            // マッチ済みは既存処理が担当
                            }
                            if (originalPixels[i].a == 0) {
                                continue;            // 透明画素の RGB は触らない(切り抜きの縁の補間・mipmap に効く)
                            }
                            if (maskExcluded != null && maskExcluded[i]) {
                                continue; // 除外マスクは不可侵
                            }
                            // 上位ゾーン占有は不可侵(ゾーンが 1 つのときは claimed の代わりに claimedFlag。RunBuffers.ClaimedFlag)
                            // 上のゾーンが縁として自分の被覆率だけ占有した画素(残りの room がある)は、下で重ねる。
                            float claimedNow = claimed != null ? claimed[i] : 0f;
                            if (claimed != null ? (float)(1f - claimedNow) <= ClaimedFlagThreshold : claimedFlag != null && claimedFlag[i]) {
                                continue;
                            }
                            if (CountInWindow(satML, fw, fx0, fy0, fx1, fy1, x, y, AchromaFringeMatchRadius) < 1) {
                                continue;                                 // マッチ境界の近傍のみ
                            }
                            // 背景候補(非マッチ かつ α>0。除外マスク画素はドナーから隠す=マスク中立化。
                            // DecontaminateAaBoundary と同じ扱い)の窓和。
                            int sumR = 0, sumG = 0, sumB = 0, cnt = 0;
                            int wx0 = Mathf.Max(0, x - FringeBgRadius), wx1 = Mathf.Min(w - 1, x + FringeBgRadius);
                            for (int yy = wy0; yy <= wy1; yy++) {
                                int r2 = yy * w;
                                for (int xx = wx0; xx <= wx1; xx++) {
                                    int j = r2 + xx;
                                    if (!(strength[j] <= 0f)) {
                                        continue;   // 以前のドナー充填と同じ形(NaN も同じ側)
                                    }
                                    Color32 o = originalPixels[j];
                                    if (o.a == 0) {
                                        continue;
                                    }
                                    if (maskExcluded != null && maskExcluded[j]) {
                                        continue;
                                    }
                                    sumR += o.r; sumG += o.g; sumB += o.b; cnt++;
                                }
                            }
                            float density = cnt;
                            if (density < 1f) {
                                continue;
                            }
                            float bR = (float)(sumR / density), bG = (float)(sumG / density), bB = (float)(sumB / density);
                            float dirR = (float)(sR - bR), dirG = (float)(sG - bG), dirB = (float)(sB - bB);
                            float dirSq = (float)((float)((float)(dirR * dirR) + (float)(dirG * dirG)) + (float)(dirB * dirB));
                            if (dirSq < DecontamDegenEps) {
                                continue;       // sample≈BG → α 未定義
                            }
                            // ここの α 分解は DecomposeAaPixel(デコンタミ)と考え方は同じだが、式の形が違うので寄せていない。
                            float pR = originalPixels[i].r, pG = originalPixels[i].g, pB = originalPixels[i].b;
                            float alpha = (float)((float)((float)((float)((float)(pR - bR) * dirR) + (float)((float)(pG - bG) * dirG)) + (float)((float)(pB - bB) * dirB)) / dirSq);
                            // 地色の残りがある背景優勢画素のみ。地色寄り(α≈1)は除外=白拒否を維持。
                            if (alpha < AchromaFringeMinAlpha || alpha > AchromaFringeMaxAlpha) {
                                continue;
                            }
                            float projR = (float)(bR + (float)(alpha * dirR)), projG = (float)(bG + (float)(alpha * dirG)), projB = (float)(bB + (float)(alpha * dirB));
                            float distSq = (float)((float)((float)((float)(pR - projR) * (float)(pR - projR)) + (float)((float)(pG - projG) * (float)(pG - projG))) + (float)((float)(pB - projB) * (float)(pB - projB)));
                            if (distSq > DecontamLineDistSqMax) {
                                continue; // 線から外れる=別色 → 触らない
                            }
                            chunk.Add(new EdgePaint { Index = i, Alpha = alpha, BR = bR, BG = bG, BB = bB });
                        }
                    }
                    return chunk;
                }, _ => { });
                return paints.Build();
            } finally {
                paints.Dispose();
                if (satM != null) {
                    s_intPool.Return(satM);
                }
            }
        }

        /// <summary>
        /// 無彩のフチ消しの塗り(塗り先で決まる最後の式。0.5.0 の E3)。判定(<see cref="AnalyzeAchromaFringe"/>)が積んだ画素に、
        /// 出力 = α·fgTarget + (1−α)·背景 を書き、自分の被覆率 α だけ占有する。上のゾーンの縁が占有した残りがある画素は、
        /// 残りのぶんだけ変化を足す(混色帯と同じ形)。どの画素も自分の出力と占有率だけを読み書きする。
        /// fgTarget: 式の target。塗り先そのものでなく、サンプルを内側と同じ写し方に通した色(EdgeForeground。点検 D-16)。
        /// </summary>
        private static void PaintAchromaFringe(PaintList<EdgePaint> paints, Color32* pixels, Color32* originalPixels,
            float* claimed, bool* claimedFlag, Color32 fgTarget, ParallelOptions po) {
            int count = paints != null ? paints.Count : 0;
            if (count == 0) {
                return;
            }
            EdgePaint* items = paints.Items;
            float tR = fgTarget.r, tG = fgTarget.g, tB = fgTarget.b;
            ForEachPaletteChunk(count, po, (k0, k1) => {
                for (int k = k0; k < k1; k++) {
                    EdgePaint e = items[k];
                    int i = e.Index;
                    float alpha = e.Alpha;
                    float claimedNow = claimed != null ? claimed[i] : 0f;
                    float om = (float)(1f - alpha);
                    byte fR = (byte)Mathf.Clamp(Mathf.RoundToInt((float)((float)(alpha * tR) + (float)(om * e.BR))), 0, 255);
                    byte fG = (byte)Mathf.Clamp(Mathf.RoundToInt((float)((float)(alpha * tG) + (float)(om * e.BG))), 0, 255);
                    byte fB = (byte)Mathf.Clamp(Mathf.RoundToInt((float)((float)(alpha * tB) + (float)(om * e.BB))), 0, 255);
                    if (claimedNow <= ClaimedFlagThreshold) {
                        pixels[i] = new Color32(fR, fG, fB, originalPixels[i].a);
                    } else {
                        // 上のゾーンの縁が占有した残り(room)のぶんだけ、混色帯と同じ形で変化を足す。
                        float ra = alpha < (float)(1f - claimedNow) ? alpha : (float)(1f - claimedNow);
                        pixels[i] = AddScaledDelta(pixels[i], new Color32(fR, fG, fB, 0), originalPixels[i], (float)(ra / alpha));
                        alpha = Mathf.Min(1f, (float)(claimedNow + ra));
                    }
                    // 自分の被覆率 α だけ占有する(残りは下位ゾーンが塗る)。上のゾーンが占有した画素は判定で飛ばしている。
                    SetClaimed(claimed, claimedFlag, i, alpha);
                }
            });
        }

        /// <summary>
        /// src &gt; minExclusive を 1 と数えた個数の累積和を、範囲 [x0..x1]×[y0..y1] について作る。
        /// sat[(y−y0)·satW + (x−x0)] = (x0,y0) からその画素までの矩形の個数(satW = x1−x0+1)。
        /// 余白の行・列を持たないので、16K 全面でも配列プールの上限(16384²)に収まる。
        /// 行ごとの累積は行並列、列方向の累積は列の帯ごとに並列(どちらも整数加算なので順序に依存しない)。
        /// </summary>
        private static void BuildCountSat(float* src, int* sat, int w, int x0, int y0, int x1, int y1,
            ParallelOptions po, float minExclusive = 0.5f) {
            int satW = x1 - x0 + 1, rows = y1 - y0 + 1;
            RowLoop.For(0, rows, po, r => {
                int srcRow = (y0 + r) * w;
                int o = r * satW;
                int acc = 0;
                for (int x = x0; x <= x1; x++) {
                    if (src[srcRow + x] > minExclusive) {
                        acc++;
                    }
                    sat[o + (x - x0)] = acc;
                }
            });
            const int Band = 64;
            int bands = (satW + Band - 1) / Band;
            RowLoop.For(0, bands, po, b => {
                int c0 = b * Band, c1 = Mathf.Min(satW, c0 + Band);
                for (int r = 1; r < rows; r++) {
                    int o = r * satW, prev = o - satW;
                    for (int c = c0; c < c1; c++) {
                        sat[o + c] += sat[prev + c];
                    }
                }
            });
        }

        // 無彩フチ消し(AnalyzeAchromaFringe)で、早い打ち切りをまとめて判定する行の区間の長さ(px)。
        private const int MixSegment = 32;

        /// <summary>矩形 [rx0..rx1]×[ry0..ry1] のうち範囲 [x0..x1]×[y0..y1] に入る部分の個数(BuildCountSat の表から)。</summary>
        private static int CountInRect(int* sat, int satW, int x0, int y0, int x1, int y1,
            int rx0, int ry0, int rx1, int ry1) {
            int xa = Mathf.Max(x0, rx0) - x0, xb = Mathf.Min(x1, rx1) - x0;
            int ya = Mathf.Max(y0, ry0) - y0, yb = Mathf.Min(y1, ry1) - y0;
            if (xb < xa || yb < ya) {
                return 0;
            }
            int s = sat[yb * satW + xb];
            if (xa > 0) {
                s -= sat[yb * satW + xa - 1];
            }
            if (ya > 0) {
                int up = (ya - 1) * satW;
                s -= sat[up + xb];
                if (xa > 0) {
                    s += sat[up + xa - 1];
                }
            }
            return s;
        }

        /// <summary>(x, y) を中心とする ±r の窓のうち範囲 [x0..x1]×[y0..y1] に入る部分の個数(BuildCountSat の表から)。</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static int CountInWindow(int* sat, int satW, int x0, int y0, int x1, int y1, int x, int y, int r) {
            int xa = Mathf.Max(x0, x - r) - x0, xb = Mathf.Min(x1, x + r) - x0;
            int ya = Mathf.Max(y0, y - r) - y0, yb = Mathf.Min(y1, y + r) - y0;
            int s = sat[yb * satW + xb];
            if (xa > 0) {
                s -= sat[yb * satW + xa - 1];
            }
            if (ya > 0) {
                int up = (ya - 1) * satW;
                s -= sat[up + xb];
                if (xa > 0) {
                    s += sat[up + xa - 1];
                }
            }
            return s;
        }
    }
}
