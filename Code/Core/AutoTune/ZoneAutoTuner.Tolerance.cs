// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    // ZoneAutoTuner: tolerance 導出(無彩/有彩/マルチサンプル)と自動トーン抽出。
    internal static unsafe partial class ZoneAutoTuner {
        // ─────────────────── クラスタ距離の共通定数 / マスク判定 ───────────────────

        private const int DistBins = 600;          // 距離 [0,1.5] を 600 分割（分解能 0.0025）
        private const float DistMax = 1.5f;

        // 距離ヒストグラム(DistBins 分割)の累積が total*pct に届いた bin の上端の距離。届かなければ DistMax。
        private static float DistUpperEdgeAtPercentile(int[] bins, int total, float pct) {
            int b = Histogram.FirstBinReaching(bins, DistBins, Mathf.CeilToInt((float)(total * pct)));
            return b >= 0 ? (float)((float)((b + 1) / (float)DistBins) * DistMax) : DistMax;
        }

        private static bool HasUsableMask(bool* excluded, int maskW, int maskH) {
            if (excluded == null || maskW <= 0 || maskH <= 0) {
                return false;
            }
            // 何も除外していない / 全部除外 のマスクは「パーツ分離」として使えない。除外と非除外の両方が見つかった所で
            // 抜ける(以前は全画素を数えていた。答えは「1 つ以上 かつ 全部ではない」で同じ)。
            int total = maskW * maskH;
            bool first = excluded[0];
            for (int i = 1; i < total; i++) {
                if (excluded[i] != first) {
                    return true;
                }
            }
            return false;
        }

        // ピクセル (x,y) がマスクで除外されているか。excluded==null なら常に false(マスク無し)。
        private static bool IsMaskExcluded(bool* excluded, int maskW, int maskH, int x, int y, int w, int h) {
            if (excluded == null) {
                return false;
            }
            int mx = Mathf.Clamp(x * maskW / w, 0, maskW - 1);
            int my = Mathf.Clamp(y * maskH / h, 0, maskH - 1);
            return excluded[my * maskW + mx];
        }

        // 格子の行(gy)を並列に回し、行ごとの数え上げ(長さ n の int)をスレッドごとに持って最後に足し合わせる。
        // 数は整数の和なので、足す順に依らず逐次と同じ値になる(浮動小数の和を取るループには使わない)。
        // 格子の行は gy·stride の画素の行(逐次のループの `y += stride` と同じ)。
        private static int[] ParallelGridCounts(HsvGrid hsv, int n, Action<int, int[]> rowBody) {
            var total = new int[n];
            var gate = new object();
            var po = CoreParallelism.Options(hsv.ct);
            Parallel.For(0, hsv.gh, po, () => new int[n],
                (gy, _, local) => { rowBody(gy, local); return local; },
                local => {
                    lock (gate) {
                        for (int i = 0; i < n; i++) {
                            total[i] += local[i];
                        }
                    }
                });
            return total;
        }

        private static int[] Slice(int[] a, int start, int n) {
            var r = new int[n];
            Array.Copy(a, start, r, 0, n);
            return r;
        }

        // マスクの除外を、格子の列ごとのマスクの列番号と、行ごとのマスクの行の先頭で引く表(IsMaskExcluded と同じ式を
        // 前もって計算したもの。画素ごとの割り算 2 回を省く)。excluded が null なら null。格子を走査するループはどれも
        // これで引く(除外マスクに限らず、証拠などの bool のマスクを最近傍で引くのにも使う)。IsMaskExcluded は、格子でない
        // 1 点を引く所のためだけに残している。
        private sealed class GridMaskLookup {
            internal int[] Col;   // 格子の列 gx → マスクの列
            internal int[] Row;   // 格子の行 gy → マスクの行 × maskW
            internal static GridMaskLookup Build(bool* excluded, int maskW, int maskH, int w, int h, int stride, int gw, int gh) {
                if (excluded == null) {
                    return null;
                }
                var m = new GridMaskLookup { Col = new int[gw], Row = new int[gh] };
                for (int gx = 0; gx < gw; gx++) {
                    m.Col[gx] = Mathf.Clamp(gx * stride * maskW / w, 0, maskW - 1);
                }
                for (int gy = 0; gy < gh; gy++) {
                    m.Row[gy] = Mathf.Clamp(gy * stride * maskH / h, 0, maskH - 1) * maskW;
                }
                return m;
            }
        }

        // ─────────────────── 無彩色(低彩度サンプル)の tolerance ───────────────────
        // 無彩色サンプル(白/黒/グレー)はマッチングがグレーモード=純 RGB 距離になる。
        // 旧来の「near-box の V 広がり(vSpread)+0.10、上限 0.50」は、(1)サンプルからの距離
        // ではなくパート全体の V 幅(両側)を使うため約 2 倍に過大評価し、(2)上限 0.50 が
        // 黒や(RGB が近ければ)有彩色まで巻き込む。代わりにマスク認識型と同じく「サンプルからの
        // 実 RGB 距離分布の高パーセンタイル」で導出する。クラスタは『無彩寄り(低彩度)かつ
        // サンプルと明度が近い』画素に限定し、別パート(黒/白)や有彩を距離分布から排除する。

        // ── 自動調整の有彩/無彩の分岐(地色を無彩として導くか) ──
        // 自動調整の分岐はすべて下の 2 つを通す(以前は各所が AchromaSampleSatMax と直に比べ、MergeAnalyzed は同じ 0.15 を直書きしていた)。
        // 無彩: 彩度が ColorZone.AchromaSampleSatMax(このサンプル彩度未満で無彩 tolerance を使う。照合のグレーモードの境と同じ)
        // 未満か、既定の chromaThreshold 以下(既定値が境より小さいうちは前者に含まれる。既定値が変わっても、自動調整は有彩・
        // 照合はグレーモードという組を作らないための守り。その組では選択がほとんど空になった。不変性の診断 2026-12-10)。
        // 明度は見ない: 照合は境より上の彩度を明度に依らずグレーモードにしないので、暗い色味のある色(濃い紺など)も有彩になる。
        // 無彩として導くと chromaThreshold は彩度 + 0.05(上限 0.20)で、照合も必ずグレーモードになる。
        // 2 つは S が NaN でないとき互いの否定。NaN のときはどちらも false(以前の「S &lt; 値」「S &gt;= 値」の比べ方と同じ向き)。

        /// <summary>地色(彩度 s)を無彩として導くか。</summary>
        private static bool IsAchromaSample(float s)
            => s < ColorZone.AchromaSampleSatMax || s <= DefaultChromaThreshold;

        /// <summary>地色(彩度 s)を有彩として導くか(<see cref="IsAchromaSample"/> の否定。NaN のときは false)。</summary>
        private static bool IsChromaSample(float s)
            => s >= ColorZone.AchromaSampleSatMax && s > DefaultChromaThreshold;
        private const float AchromaClusterSatMax = 0.20f; // クラスタに入れる画素の彩度上限(有彩を除外)
        private const float AchromaVWindow = 0.30f;       // サンプル明度からの V 窓(想定シェーディング幅)
        private const float AchromaPercentile = 0.95f;
        private const float AchromaMargin = 0.04f;
        private const float AchromaTolMin = 0.12f;
        private const float AchromaTolMax = 0.40f;

        private static bool TryDeriveAchromaticTolerance(Color32* pixels, int w, int h, ColorZone zone,
            bool* excluded, int maskW, int maskH, HsvGrid hsv, out float tolerance) {
            tolerance = 0f;
            FloatOps.RgbToHsv(zone.sampleColor, out _, out _, out float sV);
            float sr = zone.sampleColor.r, sg = zone.sampleColor.g, sb = zone.sampleColor.b;

            int stride = hsv.stride;
            float* gS = hsv.s, gV = hsv.v;
            int gw = hsv.gw;
            var ml = GridMaskLookup.Build(excluded, maskW, maskH, w, h, stride, gw, hsv.gh);
            // [0, DistBins) = 距離のヒストグラム、[DistBins] = 個数
            var acc = ParallelGridCounts(hsv, DistBins + 1, (gy, local) => {
                int y = gy * stride;
                int rowStart = y * w;
                int grow = gy * gw;
                for (int x = 0, gx = 0; x < w; x += stride, gx++) {
                    Color32 c = pixels[rowStart + x];
                    if (c.a < PixelProcessor.OpaqueAlphaMin) {
                        continue;
                    }
                    if (ml != null && excluded[ml.Row[gy] + ml.Col[gx]]) {
                        continue; // マスク除外領域は対象外
                    }
                    float r = (float)(c.r / 255f), g = (float)(c.g / 255f), b = (float)(c.b / 255f);
                    float pS = gS[grow + gx], pV = gV[grow + gx];
                    if (pS > AchromaClusterSatMax) {
                        continue;        // 有彩は別素材として距離分布に入れない
                    }
                    if (Mathf.Abs((float)(pV - sV)) > AchromaVWindow) {
                        continue; // 明度が遠い(黒/白の別パート)は除外
                    }
                    float dr = (float)(r - sr), dg = (float)(g - sg), db = (float)(b - sb);
                    float d = (float)(Mathf.Sqrt((float)((float)((float)(dr * dr) + (float)(dg * dg)) + (float)(db * db))) * ColorZone.InvSqrt3); // グレーモードの距離式と一致
                    int bi = Mathf.Clamp((int)(float)((float)(d / DistMax) * DistBins), 0, DistBins - 1);
                    local[bi]++;
                    local[DistBins]++;
                }
            });
            int count = acc[DistBins];
            var bins = Slice(acc, 0, DistBins);
            if (count < MinNearSampleCount) {
                return false;
            }

            float pctDist = DistUpperEdgeAtPercentile(bins, count, AchromaPercentile);
            tolerance = Mathf.Clamp((float)(pctDist + AchromaMargin), AchromaTolMin, AchromaTolMax);
            return true;
        }

        // ─────────────────── 有彩(中〜高彩度サンプル)の tolerance ───────────────────
        // 有彩サンプルの no-mask tolerance は従来 MergeAnalyzed で hSpread(色相広がり P90)+0.10 と
        // 導出していたが、(1) 実マッチ距離(彩度・明度項を含む)と切り離され、(2) 平坦な +0.10 マージンが
        // 暗い高彩度パーツ(明度が低いまま彩度がほぼ飽和した布地。濃紺・濃青の生地など)で過大選択を
        // 招いていた。この種のパーツは実距離分布が本来タイトなので、平坦マージンはその 1.5 倍規模の
        // tolerance を与え、隣接素材まで巻き込む(実測例: 導出 0.13 に対し最適 ~0.08。tol を最適側へ
        // 下げると precision 0.85→0.99)。無彩経路(TryDeriveAchromaticTolerance)と同じく
        // 「サンプル近傍クラスタの実距離分布の高パーセンタイル」から導出する。
        // 距離式は本番(ColorZone の照合)の HSV 側の項と同じ:
        //   d = hd + |dS|*satDistWeight + |dV|*valueWeight*(1 - clamp(pS/sS))
        // 本番が足す 2 つは入れていない: サンプルより明るい同色相の画素の明部免除と、暗いサンプル(V < 0.20)での RGB 距離との
        // 混合。その分は閉ループ検証(Verify.cs)が、導出した値を実際の照合に通して受け持つ。
        // 本番の式(色相の重みづけ・RGB との混合・明部免除)にそろえる案は 2026-11-13 に測って採らなかった: 汎化の物差しの 198 件の
        // うち動いたのは 22 件で、平均は動かず(+0.0001)、ケースごとの退行床の違反が 10 件出た。パーセンタイルと余白
        // (ChromaPercentile・ChromaMargin)がこの式の距離の分布に合わせてあるので、式だけを替えると合わなくなる。
        // クラスタは near-sample(色相<0.10, |dS|<0.20, |dV|<0.30 = サンプルに似た同パーツ相当の画素)に
        // 限定し、別パーツを距離分布から除外する。床は無彩/マスク認識(0.12)より低い 0.08 とし、暗い高彩度
        // パーツのタイトな分布に追従できるようにする(素直なパーツでは P95+margin がこの床に収まり、内部変動
        // が大きいパーツでは P95 が上がるので自然に広がる ⇒ 取りこぼしと過選択のバランスが取れる)。
        // クラスタが過少(<MinNearSampleCount)なら false を返し、MergeAnalyzed の hSpread tolerance を温存。
        //
        // 【無彩画素の混入対策】Unity の Color.RGBToHSV は無彩(R=G=B)画素の hue を 0 に丸める。
        // そのため暖色(hue≈0)かつ低彩度(sS<NearSatDist=0.20)のサンプルでは、背景や陰影の
        // グレー画素(pS≈0, hue=0)が near-sample クラスタに紛れ込み、その大きな value 項距離で
        // P95 が跳ね上がって tolerance が上限に張り付く(実測: 暖色 sS≈0.17 で 0.35〜0.40)。
        // クラスタは「色のついた同パーツ画素」を表すべきなので、サンプル彩度の一定割合に満たない
        // 無彩寄り画素を距離分布から除外する(無彩経路 TryDeriveAchromaticTolerance が彩度上限で
        // 有彩を除外するのと対称)。パーツ自身の中程度の陰影(pS ≳ sS*frac)は残り、彩度が大きく
        // 落ちる深い陰影は本番のシャドウ免除で選ばれるので tolerance で覆う必要はない。
        // 上限は HSV 距離で色相 0.22 ぶん(≈79°)までに抑える(0.40 は色相 144° 相当で広すぎた)。
        private const float ChromaPercentile = 0.95f;
        private const float ChromaMargin = 0.03f;
        private const float ChromaTolMin = 0.08f;
        private const float ChromaTolMax = 0.22f;
        private const float ChromaClusterSatFrac = 0.35f; // pS < sS*frac の無彩寄り画素はクラスタから除外

        // ── foreign-hue 隣接パーツ検出(adjacent-part bleed の打ち切り) ──
        // near 窓(hd<NearHueDist=0.10)内に「彩度/明度は近いが hue が自パーツの自然な広がりを超えて
        // 外れる」画素が多数あるとき、それは色相が近い別パーツ(例: 青の隣に水色)。tolerance がその
        // 距離を越えると巻き込む。自パーツ core の hue 広がり(P90)から許容 hue ゲートを導出し、それを
        // 超える foreign 画素の量(core 比)が閾値を超えたら、foreign の最小距離(P10)の直下で tolerance を
        // 打ち切る。通常の床(ChromaTolMin=0.08)より低い ForeignLowFloor まで下げてよい(隣接別パーツの
        // 存在という積極的根拠があるため)。foreign が無いテクスチャでは一切発火せず現行挙動と同一。
        // 特定の色相・キャラ・ピクセルに依存せず、テクスチャ統計(core hue spread / foreign 比)のみから決まる。
        private const int ForeignHueBins = 200;    // [0,NearHueDist] の hue ヒストグラム分解能
        private const float CoreHueWindow = 0.03f;  // core 抽出: サンプルからの hue 窓
        private const float CoreSatWindow = 0.15f;  // core 抽出: 彩度窓
        private const float CoreValWindow = 0.20f;  // core 抽出: 明度窓

        // ─────────────────── 照合の窓と距離(自動調整の中で共有。式はここだけ) ───────────────────

        /// <summary>
        /// サンプルの近く(同じパーツ相当)の窓: 色相・彩度・明度の差が NearHueDist・NearSatDist・NearValDist 未満。
        /// hd は色相距離(<see cref="HueDistance"/>)。
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static bool InNearWindow(float hd, float pS, float pV, float sS, float sV) =>
            hd < NearHueDist && Mathf.Abs((float)(pS - sS)) < NearSatDist && Mathf.Abs((float)(pV - sV)) < NearValDist;

        /// <summary>
        /// 芯(サンプルにごく近い画素)の窓: 無彩寄り(彩度がサンプルの ChromaClusterSatFrac 倍未満)でなく、色相・彩度・明度の
        /// 差が CoreHueWindow・CoreSatWindow・CoreValWindow 未満。
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static bool InCoreWindow(float hd, float pS, float pV, float sS, float sV) =>
            pS >= (float)(sS * ChromaClusterSatFrac) && hd < CoreHueWindow
            && Mathf.Abs((float)(pS - sS)) < CoreSatWindow && Mathf.Abs((float)(pV - sV)) < CoreValWindow;

        /// <summary>
        /// 近傍クラスタの距離 d = hd + |dS|·satDistWeight + |dV|·valueWeight·(1 − clamp(pS/sS))。本番(ColorZone の照合)の
        /// HSV 側の項と同じ式で、本番が足す明部免除と、暗いサンプルでの RGB 距離との混合は入れていない(TryDeriveChromaticTolerance の説明)。
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private static float NearClusterDistance(float hd, float pS, float pV, float sS, float sV,
            float satDistW, float valueW) {
            float sd = Mathf.Abs((float)(pS - sS));
            float vd = Mathf.Abs((float)(pV - sV));
            float sRatio = (sS > 0.01f) ? Mathf.Clamp01((float)(pS / sS)) : 1f;
            return (float)((float)(hd + (float)(sd * satDistW)) + (float)((float)(vd * valueW) * (float)(1f - sRatio)));
        }
        private const float ForeignGateK = 2.5f;   // 許容 hue ゲート = K*coreSpread + floor
        private const float ForeignGateFloor = 0.015f;
        private const float ForeignGateMin = 0.03f;  // ゲート下限(締まった core でもこの幅は同パーツ扱い)
        private const float ForeignRatioThresh = 0.25f;  // foreign/core 比がこれ超で隣接別パーツと判定
        private const float ForeignLowFloor = 0.04f;  // 打ち切り時に許す tolerance 下限(通常床 0.08 より低い)
        private const float ForeignCapEps = 0.005f; // foreign 最小距離(P10)からのマージン
        private const float CoreSpreadDefault = 0.02f;  // core が少なく P90 を取れないときの hue 広がり

        // 自パーツ core の hue 広がり(P90)から foreign 判定の hue ゲートを導出する。
        // core = サンプルにごく近い(hue/彩度/明度の窓内)有彩画素。その hue 広がりの数倍までを
        // 「同パーツの色相」とみなし、それを超える画素を foreign(別パーツ)候補にする。
        private static float CoreHueGate(Color32* pixels, int w, int h, bool* excluded, int maskW, int maskH,
            HsvGrid hsv, float sH, float sS, float sV) {
            // 同じ解析の中で同じ入力なら、記録した値を返す(HsvGrid の説明)。
            if (hsv.TryGetHueGate(sH, sS, sV, excluded, maskW, maskH, out float known)) {
                return known;
            }
            int stride = hsv.stride;
            float* gH = hsv.h, gS = hsv.s, gV = hsv.v;
            int gw = hsv.gw;
            var ml = GridMaskLookup.Build(excluded, maskW, maskH, w, h, stride, gw, hsv.gh);
            // [0, ForeignHueBins) = core の色相のヒストグラム、[ForeignHueBins] = 個数
            var acc = ParallelGridCounts(hsv, ForeignHueBins + 1, (gy, local) => {
                int y = gy * stride;
                int rowStart = y * w;
                int grow = gy * gw;
                for (int x = 0, gx = 0; x < w; x += stride, gx++) {
                    Color32 c = pixels[rowStart + x];
                    if (c.a < PixelProcessor.OpaqueAlphaMin) {
                        continue;
                    }
                    if (ml != null && excluded[ml.Row[gy] + ml.Col[gx]]) {
                        continue;
                    }
                    float pH = gH[grow + gx], pS = gS[grow + gx], pV = gV[grow + gx];
                    float hdc = HueDistance(pH, sH);
                    if (!InCoreWindow(hdc, pS, pV, sS, sV)) {
                        continue;
                    }
                    int cb = Mathf.Clamp((int)(float)((float)(hdc / NearHueDist) * ForeignHueBins), 0, ForeignHueBins - 1);
                    local[cb]++;
                    local[ForeignHueBins]++;
                }
            });
            float gate = HueGateFromCoreHist(Slice(acc, 0, ForeignHueBins), acc[ForeignHueBins]);
            hsv.RememberHueGate(sH, sS, sV, excluded, maskW, maskH, gate);
            return gate;
        }

        // core の hue ヒストグラム([0,NearHueDist] を ForeignHueBins 分割)の P90 を core の広がりとし、
        // 許容 hue ゲート K*coreSpread+floor を返す(自動トーン抽出の hue 純度ゲートも同じ式を使う)。
        private static float HueGateFromCoreHist(int[] coreHueBins, int coreHueCount) {
            float coreSpread = CoreSpreadDefault;
            if (coreHueCount >= MinNearSampleCount) {
                int b = Histogram.FirstBinReaching(coreHueBins, ForeignHueBins, Mathf.CeilToInt((float)(coreHueCount * 0.90f)));
                if (b >= 0) {
                    coreSpread = (float)((float)((b + 1) / (float)ForeignHueBins) * NearHueDist);
                }
            }
            return Mathf.Clamp((float)((float)(ForeignGateK * coreSpread) + ForeignGateFloor),
                               ForeignGateMin, NearHueDist);
        }

        // 単一経路とマルチ経路で共通の後処理: near クラスタ距離の P95 + margin を tolerance とし、
        // foreign 打ち切りの条件を満たせば foreign 距離の P10 の直下まで下げる。
        private static bool FinishChromaticTolerance(int[] bins, int count, int[] fgnBins, int fgnCount, int coreCount,
            out float tolerance, out bool foreignCapped) {
            tolerance = 0f;
            foreignCapped = false;
            if (count < MinNearSampleCount) {
                return false;
            }

            float pctDist = DistUpperEdgeAtPercentile(bins, count, ChromaPercentile);
            tolerance = Mathf.Clamp((float)(pctDist + ChromaMargin), ChromaTolMin, ChromaTolMax);

            // ── foreign 打ち切り: 色相の近い隣接別パーツを検出したら、その手前で tolerance を止める ──
            // foreign 画素が core に対して十分多い(=隣に別パーツがある)ときのみ発火。foreign の最小側
            // 距離(P10)の直下まで下げ、別パーツの巻き込みを防ぐ。取りこぼす暗部は本番のシャドウ免除で選ばれる。
            if (coreCount > 0 && fgnCount > (float)(coreCount * ForeignRatioThresh)) {
                float fgnP10 = DistUpperEdgeAtPercentile(fgnBins, fgnCount, 0.10f);
                float capped = Mathf.Clamp(Mathf.Min(tolerance, (float)(fgnP10 - ForeignCapEps)),
                                           ForeignLowFloor, ChromaTolMax);
                foreignCapped = capped < tolerance; // 実際に打ち切りが効いたときのみ報告
                tolerance = capped;
            }
            return true;
        }

        private static bool TryDeriveChromaticTolerance(Color32* pixels, int w, int h, ColorZone zone,
            bool* excluded, int maskW, int maskH, HsvGrid hsv, out float tolerance, out bool foreignCapped) {
            tolerance = 0f;
            foreignCapped = false;
            FloatOps.RgbToHsv(zone.sampleColor, out float sH, out float sS, out float sV);
            float satDistW = zone.satDistWeight;
            float valueW = zone.valueWeight;

            int stride = hsv.stride;

            // ── 事前パス: 自パーツ core の hue 広がり(P90)から foreign 判定の hue ゲートを導出 ──
            float effHueGate = CoreHueGate(pixels, w, h, excluded, maskW, maskH, hsv, sH, sS, sV);

            // ── 主パス: 既存の near-sample クラスタ距離 P95 + foreign 距離分布/個数を同時に集計 ──
            float* gH = hsv.h, gS = hsv.s, gV = hsv.v;
            int gw = hsv.gw;
            var ml = GridMaskLookup.Build(excluded, maskW, maskH, w, h, stride, gw, hsv.gh);
            // [0,DistBins) = 距離の分布、[DistBins, 2·DistBins) = foreign 画素(別 hue)の距離分布、
            // その後ろに 個数・foreign の個数・同パーツ core の個数(foreign 比の分母)
            int oCount = 2 * DistBins, oFgn = oCount + 1, oCore = oCount + 2;
            var acc = ParallelGridCounts(hsv, oCount + 3, (gy, local) => {
                int y = gy * stride;
                int rowStart = y * w;
                int grow = gy * gw;
                for (int x = 0, gx = 0; x < w; x += stride, gx++) {
                    Color32 c = pixels[rowStart + x];
                    if (c.a < PixelProcessor.OpaqueAlphaMin) {
                        continue;
                    }
                    if (ml != null && excluded[ml.Row[gy] + ml.Col[gx]]) {
                        continue; // マスク除外領域は対象外
                    }
                    float pH = gH[grow + gx], pS = gS[grow + gx], pV = gV[grow + gx];
                    float hd = HueDistance(pH, sH);
                    // near-sample クラスタ(サンプルに似た画素=同パーツ相当)に限定
                    if (!InNearWindow(hd, pS, pV, sS, sV)) {
                        continue;
                    }
                    // 無彩寄り画素(背景/陰影のグレー, hue=0 で暖色サンプルに誤マッチ)を除外
                    if (pS < (float)(sS * ChromaClusterSatFrac)) {
                        continue;
                    }
                    float d = NearClusterDistance(hd, pS, pV, sS, sV, satDistW, valueW);
                    int bi = Mathf.Clamp((int)(float)((float)(d / DistMax) * DistBins), 0, DistBins - 1);
                    local[bi]++;
                    local[oCount]++;
                    // core / foreign の振り分け(hue ゲートで分割)
                    if (hd < effHueGate) {
                        local[oCore]++;
                    } else { local[DistBins + bi]++; local[oFgn]++; }
                }
            });
            return FinishChromaticTolerance(Slice(acc, 0, DistBins), acc[oCount], Slice(acc, DistBins, DistBins),
                                            acc[oFgn], acc[oCore], out tolerance, out foreignCapped);
        }

        // ─────────────────── マルチサンプル tolerance 導出 ───────────────────
        // 主サンプル + 自動トーン抽出の内部サンプル（autoSamples。適用後は zone.extraSamples）から、
        // 各画素の「最も近いサンプルまでの距離」の高パーセンタイルで tolerance を決める。和集合マッチング
        // （ColorZone 側で全サンプルの max 強度）と整合する。内部サンプルが無いとき（autoSamples 空）は
        // 呼ばれず、既存の単一経路がそのまま走るので後方互換は保たれる。

        private struct SampleHSV {
            public float r, g, b;
            public float h, s, v;
            public float effHueGate; // foreign 判定の hue ゲート（このサンプルの core hue 広がりから導出）
        }

        private static SampleHSV[] BuildSampleHSVs(Color primary, List<Color> extras) {
            int extraN = extras?.Count ?? 0;
            var arr = new SampleHSV[1 + extraN];
            arr[0] = MakeSampleHSV(primary);
            for (int i = 0; i < extraN; i++) {
                arr[i + 1] = MakeSampleHSV(extras[i]);
            }
            return arr;
        }

        // ─────────────────── 自動トーン抽出（内部マルチサンプル） ───────────────────
        // スポイト1点(zone.sampleColor)から、同色相のパーツ全体のトーン分布を走査し、暗部・中間・
        // 明部の代表色を内部サンプルとして自動生成する。ユーザーの追加スポイト操作は一切不要。
        // 目的: スポイト位置（明るい所/暗い所/中間）に依存せず、トーン全域を和集合で覆い、
        // 「明部クリックで暗部を取りこぼす（または逆）」位置依存を解消する。
        //
        // 仕組み: まず主サンプル近傍クラスタ(near-window)の彩度分布から「パーツの彩度バンド」を
        // 推定し、その下限(satFloor)を求める。次に、同色相かつ satFloor 以上の画素を明度(V)で
        // ビン分けし、低/中/高パーセンタイルの代表色(そのVバンドの平均RGB)を取る。サンプル色や
        // 既存代表に近すぎる代表は重複として除く。無彩サンプルでは呼ばない(背景の白/黒と分離不能)。
        //
        // ★彩度バンドで限定する理由★: 同色相でも「彩度が著しく低い別マテリアル」(例: 暗い紺色の
        // パーツ S≈0.4 / パーツ本体 S≈0.85+)が暗部に大量にあると、単純な明度パーセンタイルの
        // 暗部代表がその別パーツの色になって巻き込む。パーツの彩度バンド内に絞れば、percentile 前に
        // 別マテリアルを除外でき、暗部代表がパーツ本来の暗い影になる。色だけでパーツ分離できない領域での
        // 過検出を防ぐための限定(汎化のため特定色・座標に依存せず、テクスチャ統計のみから決める)。
        private const float AutoToneHueBand = 0.06f;  // 同パーツとみなす hue 近傍
        private const float AutoToneSatFrac = ColorZone.HueReliableSatFrac;  // satFloor の下限 = sS*frac
        private const float AutoTonePartSatRelax = 0.85f; // satFloor = max(sS*frac, nearClusterSatP10*relax)
        private const float AutoToneDarkPct = 0.12f;  // 暗部代表のパーセンタイル
        private const float AutoToneMidPct = 0.50f;  // 中間代表のパーセンタイル
        private const float AutoToneLightPct = 0.85f;  // 明部代表のパーセンタイル
        private const float AutoToneMinSep = 0.10f;  // サンプル/既存代表とこの距離未満は重複として除外
        private const int AutoToneValueBins = 64;
        private const int AutoToneSatBins = 64;
        private const float AutoToneGapFloorFrac = 0.0005f; // V ヒストグラムの「空の谷」判定床(総数比)

        // vConnHiBin: V 連結領域ゲートで確定した「サンプルのトーン連結域」の V bin 範囲の上端
        // (AutoToneValueBins 分割)。明部ツヤ救済(VerifyBrightSheenRecall)が「連結域のすぐ上まで」を
        // ツヤとみなす上限に使う。ヒストグラムが作れず範囲を確定できなかったときは -1(無効)。
        private static List<Color> DeriveAutoTonalSamples(Color32* pixels, int w, int h,
            ColorZone zone, bool* excluded, int maskW, int maskH,
            HsvGrid hsv, out int vConnHiBin) {
            vConnHiBin = -1;
            var samples = new List<Color>();
            FloatOps.RgbToHsv(zone.sampleColor, out float sH, out float sS, out float sV);
            if (IsAchromaSample(sS)) {
                return samples; // 無彩は対象外
            }

            int stride = hsv.stride;

            // ── パス1: near-window(主サンプルに似た=パーツ本体相当の画素)の彩度 P10 を求める ──
            // |dS|<NearSatDist かつ |dV|<NearValDist の窓に入る同色相画素の彩度分布。低彩度の別
            // マテリアルはこの窓(サンプル彩度の近傍)に入らないので、P10 はパーツ本体の彩度下限を表す。
            // 同じループで core(サンプルにごく近い画素)の hue 広がりも集計し、代表色の hue 純度
            // ゲート(下記 TryAdd)に使う。窓・式は foreign 打ち切りの core 抽出と同一。
            float* gH = hsv.h, gS = hsv.s, gV = hsv.v;
            int gw = hsv.gw;
            var ml = GridMaskLookup.Build(excluded, maskW, maskH, w, h, stride, gw, hsv.gh);
            // [0, AutoToneSatBins) = 彩度、[oCoreH, oCoreH + ForeignHueBins) = core の色相、その後ろに near と core の個数
            int oNear = AutoToneSatBins, oCoreH = oNear + 1, oCoreN = oCoreH + ForeignHueBins;
            var acc = ParallelGridCounts(hsv, oCoreN + 1, (gy, local) => {
                int y = gy * stride;
                int rowStart = y * w;
                int grow = gy * gw;
                for (int x = 0, gx = 0; x < w; x += stride, gx++) {
                    Color32 c = pixels[rowStart + x];
                    if (c.a < PixelProcessor.OpaqueAlphaMin) {
                        continue;
                    }
                    if (ml != null && excluded[ml.Row[gy] + ml.Col[gx]]) {
                        continue;
                    }
                    float pH = gH[grow + gx], pS = gS[grow + gx], pV = gV[grow + gx];
                    float hd0 = HueDistance(pH, sH);
                    if (!InNearWindow(hd0, pS, pV, sS, sV)) {
                        continue;
                    }
                    int sb = Mathf.Clamp((int)(float)(pS * AutoToneSatBins), 0, AutoToneSatBins - 1);
                    local[sb]++; local[oNear]++;
                    if (InCoreWindow(hd0, pS, pV, sS, sV)) {
                        int cb = Mathf.Clamp((int)(float)((float)(hd0 / NearHueDist) * ForeignHueBins), 0, ForeignHueBins - 1);
                        local[oCoreH + cb]++;
                        local[oCoreN]++;
                    }
                }
            });
            var satBins = Slice(acc, 0, AutoToneSatBins);
            int nearCount = acc[oNear];
            var coreHueBins = Slice(acc, oCoreH, ForeignHueBins);
            int coreHueCount = acc[oCoreN];
            float nearSatP10 = 0f;
            if (nearCount >= MinNearSampleCount) {
                int b10 = Histogram.FirstBinReaching(satBins, AutoToneSatBins, Mathf.CeilToInt((float)(nearCount * 0.10f)));
                if (b10 >= 0) {
                    nearSatP10 = (float)(b10 / (float)AutoToneSatBins);
                }
            }
            // core hue 広がり(P90)→ 代表色に許す hue ずれの上限。foreign 打ち切りの effHueGate と
            // 同じ導出式(K*coreSpread+floor)。色相が一定のパーツではタイトに、陰影で色相が回る
            // パーツでは core 自体の広がりが大きくなるため自動的に緩む。
            float repHueGate = HueGateFromCoreHist(coreHueBins, coreHueCount);
            // これは CoreHueGate(同じサンプルの HSV・同じ除外マスク)と同じ値: 母集団(不透明・除外の外)・芯の窓
            // (InCoreWindow。芯の窓は near 窓の内側なので、near 窓で先にふるっても芯に入る画素は変わらない)・
            // 色相の bin・式(HueGateFromCoreHist)がどれも同じ。直後の複数サンプルの導出がサンプル 0 で記録を使えるよう、
            // ここで記録する(HsvGrid の説明)。
            if (!hsv.TryGetHueGate(sH, sS, sV, excluded, maskW, maskH, out _)) {
                hsv.RememberHueGate(sH, sS, sV, excluded, maskW, maskH, repHueGate);
            }
            // パーツの彩度バンド下限: sS*frac と「near-cluster の彩度 P10*relax」の大きい方。
            // 高彩度均一パーツでは P10≈0.85 のほうが下限になって低彩度の別マテリアルを弾く。脱彩する素材では
            // P10 が低く出るので下限も下がり、自パーツの中程度の影は残る。
            float satFloor = Mathf.Max((float)(sS * AutoToneSatFrac), (float)(nearSatP10 * AutoTonePartSatRelax));

            // ── パス2: 同色相 かつ 彩度バンド内 の画素を V でビン分け ──
            int VB = AutoToneValueBins;
            var cnt = new int[VB];
            // 和は double で持つ(float だと 8K・16K の大きい単色パーツで平均色が数階調ずれる)。
            var sumR = new double[VB];
            var sumG = new double[VB];
            var sumB = new double[VB];
            int total = 0;
            for (int y = 0, gy = 0; y < h; y += stride, gy++) {
                int rowStart = y * w;
                int grow = gy * hsv.gw;
                for (int x = 0, gx = 0; x < w; x += stride, gx++) {
                    Color32 c = pixels[rowStart + x];
                    if (c.a < PixelProcessor.OpaqueAlphaMin) {
                        continue;
                    }
                    if (ml != null && excluded[ml.Row[gy] + ml.Col[gx]]) {
                        continue;
                    }
                    float r = (float)(c.r / 255f), g = (float)(c.g / 255f), b = (float)(c.b / 255f);
                    float pH = hsv.h[grow + gx], pS = hsv.s[grow + gx], pV = hsv.v[grow + gx];
                    if (pS < satFloor) {
                        continue;                   // パーツの彩度バンド外(別マテリアル/脱彩)を除外
                    }
                    float hd = Mathf.Abs((float)(pH - sH));
                    if (hd > 0.5f) {
                        hd = (float)(1f - hd);
                    }
                    if (hd >= AutoToneHueBand) {
                        continue;              // 別色相パーツを除外
                    }
                    int vb = Mathf.Clamp((int)(float)(pV * VB), 0, VB - 1);
                    cnt[vb]++; sumR[vb] += r; sumG[vb] += g; sumB[vb] += b; total++;
                }
            }
            if (total < MinNearSampleCount) {
                return samples;
            }

            // ── V 連結領域ゲート: 代表色はサンプル自身のトーン連結域からのみ選ぶ ──
            // 連結域の求め方は TryConnectedValueRange（スポイト位置の正規化と共用）が正。
            // 同色相・彩度バンド内でもベース明度が段違いの別パーツから明部/暗部代表を取ると、
            // 和集合マッチがそのパーツ全体を巻き込む(実測例: 選択面積が正解の 5 倍まで膨張)。
            if (!TryConnectedValueRange(cnt, total, sV, out int loBin, out int hiBin)) {
                return samples;
            }
            if (loBin > 0 || hiBin < VB - 1) {
                int regionTotal = 0;
                for (int i = loBin; i <= hiBin; i++) {
                    regionTotal += cnt[i];
                }
                if (regionTotal < MinNearSampleCount) {
                    return samples;
                }
                for (int i = 0; i < loBin; i++) {
                    cnt[i] = 0;
                }
                for (int i = hiBin + 1; i < VB; i++) {
                    cnt[i] = 0;
                }
                total = regionTotal;
            }
            vConnHiBin = hiBin;

            // 指定パーセンタイルの V バンドの平均色を代表色として取る。
            Color RepAtPct(float pct) {
                int targetCount = Mathf.Clamp(Mathf.RoundToInt((float)(pct * total)), 1, total);
                int bin = Histogram.FirstBinReaching(cnt, VB, targetCount);
                if (bin < 0) {
                    bin = VB - 1;
                }
                // RepAtPct は累積が閾値を越えた bin を返すので cnt[bin] > 0 が保証される。
                double inv = 1.0 / cnt[bin];
                return new Color((float)(sumR[bin] * inv), (float)(sumG[bin] * inv), (float)(sumB[bin] * inv), 1f);
            }
            void TryAdd(float pct) {
                Color rep = RepAtPct(pct);
                if (ColorDist(rep, zone.sampleColor) < AutoToneMinSep) {
                    return; // クリック色と重複
                }
                foreach (var s in samples) {
                    if (ColorDist(rep, s) < AutoToneMinSep) {
                        return; // 既存代表と重複
                    }
                }
                // hue 純度ゲート: 代表色(bin 平均)の hue がサンプルの core hue 広がり由来のゲートを
                // 超えて外れる場合、その bin は hue 帯(AutoToneHueBand)内に含まれる近色相の
                // 「別パーツ」の画素が大半を占めている(例: 同 V 帯を占める hue差0.05 の隣接パーツが
                // V 連結ゲートの再正規化後の暗部/明部パーセンタイルに当たる)。同一パーツの
                // 暗部/明部代表は hue≈サンプルなので影響しない。棄却=安全側(単一サンプル挙動へ)。
                FloatOps.RgbToHsv(rep, out float repH, out _, out _);
                float repHd = Mathf.Abs((float)(repH - sH));
                if (repHd > 0.5f) {
                    repHd = (float)(1f - repHd);
                }
                if (repHd >= repHueGate) {
                    return;
                }
                samples.Add(rep);
            }
            TryAdd(AutoToneDarkPct);
            TryAdd(AutoToneMidPct);
            TryAdd(AutoToneLightPct);
            return samples;
        }

        private static float ColorDist(Color a, Color b) {
            float dr = (float)(a.r - b.r), dg = (float)(a.g - b.g), db = (float)(a.b - b.b);
            return (float)(Mathf.Sqrt((float)((float)((float)(dr * dr) + (float)(dg * dg)) + (float)(db * db))) * ColorZone.InvSqrt3);
        }

        private static SampleHSV MakeSampleHSV(Color c) {
            SampleHSV s;
            s.r = c.r; s.g = c.g; s.b = c.b;
            FloatOps.RgbToHsv(c, out s.h, out s.s, out s.v);
            s.effHueGate = ForeignGateMin;
            return s;
        }

        // 有彩マルチサンプル: 各画素を「いずれかのサンプルの near 窓に入る画素」に限定し、
        // その画素から全サンプルへの最小マッチ距離を距離分布に積む。P95+margin を tolerance とする。
        // foreign 打ち切り: どのサンプルの core hue ゲートにも入らない near 画素（=隣接別パーツ）が
        // core に対し多いとき、その最小距離手前で tolerance を止める（単一経路と同じ思想を和集合化）。
        private static bool TryDeriveChromaticToleranceMulti(Color32* pixels, int w, int h,
            ColorZone zone, SampleHSV[] samples, bool* excluded, int maskW, int maskH,
            HsvGrid hsv, out float tolerance, out bool foreignCapped) {
            tolerance = 0f;
            foreignCapped = false;
            float satDistW = zone.satDistWeight;
            float valueW = zone.valueWeight;
            int stride = hsv.stride;

            // ── 事前パス: 各サンプルの core hue 広がり(P90)→ effHueGate を導出 ──
            for (int si = 0; si < samples.Length; si++) {
                var sm = samples[si];
                if (IsAchromaSample(sm.s)) { samples[si].effHueGate = ForeignGateMin; continue; }
                samples[si].effHueGate = CoreHueGate(pixels, w, h, excluded, maskW, maskH, hsv, sm.h, sm.s, sm.v);
            }

            // ── 主パス: 最小距離分布 + foreign 集計 ──
            float* gH = hsv.h, gS = hsv.s, gV = hsv.v;
            int gw = hsv.gw;
            var ml = GridMaskLookup.Build(excluded, maskW, maskH, w, h, stride, gw, hsv.gh);
            // 並びは単一経路(TryDeriveChromaticTolerance)と同じ
            int oCount = 2 * DistBins, oFgn = oCount + 1, oCore = oCount + 2;
            var acc = ParallelGridCounts(hsv, oCount + 3, (gy, local) => {
                int y = gy * stride;
                int rowStart = y * w;
                int grow = gy * gw;
                for (int x = 0, gx = 0; x < w; x += stride, gx++) {
                    Color32 c = pixels[rowStart + x];
                    if (c.a < PixelProcessor.OpaqueAlphaMin) {
                        continue;
                    }
                    if (ml != null && excluded[ml.Row[gy] + ml.Col[gx]]) {
                        continue;
                    }
                    float pH = gH[grow + gx], pS = gS[grow + gx], pV = gV[grow + gx];

                    float minDist = float.MaxValue;
                    bool inAnyNear = false, isCore = false;
                    for (int si = 0; si < samples.Length; si++) {
                        var sm = samples[si];
                        float hd = HueDistance(pH, sm.h);
                        if (!InNearWindow(hd, pS, pV, sm.s, sm.v)) {
                            continue;
                        }
                        if (pS < (float)(sm.s * ChromaClusterSatFrac)) {
                            continue; // 無彩寄り画素を除外
                        }
                        inAnyNear = true;
                        float d = NearClusterDistance(hd, pS, pV, sm.s, sm.v, satDistW, valueW);
                        if (d < minDist) {
                            minDist = d;
                        }
                        if (hd < sm.effHueGate) {
                            isCore = true; // どれかのサンプル core hue 内なら core
                        }
                    }
                    if (!inAnyNear) {
                        continue;
                    }
                    int bi = Mathf.Clamp((int)(float)((float)(minDist / DistMax) * DistBins), 0, DistBins - 1);
                    local[bi]++;
                    local[oCount]++;
                    if (isCore) {
                        local[oCore]++;
                    } else { local[DistBins + bi]++; local[oFgn]++; }
                }
            });
            // P95 + margin と foreign 打ち切りは単一経路と共通
            return FinishChromaticTolerance(Slice(acc, 0, DistBins), acc[oCount], Slice(acc, DistBins, DistBins),
                                            acc[oFgn], acc[oCore], out tolerance, out foreignCapped);
        }
    }
}
