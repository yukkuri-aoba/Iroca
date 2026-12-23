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
        // ───────── 無彩(achroma)パス: 無彩サンプル / 極端無彩ターゲットの再着色破綻対策 ─────────
        // 通常の再着色は sample 彩度 sC を「分母・基準」に使う前提(mag=oC/sC, 彩度ゲート
        // chromaFrac=oC/(sC·OklabRemapFullChromaFrac))。サンプルが無彩(白/黒/灰)だと前提が崩れ、白い地色→黒の
        // ような変換で (1) 彩度ゲートが白を明るく残す＝まだら (2) 2区間リマップが sL より明るい画素を 1.0 へ拡張
        // (3) mag=oC/sC が微小彩度ノイズを増幅＝脚色 が起きる。サンプルが無彩 or ターゲットが極端
        // 無彩(白/黒)のとき、L=成分の地色基準 regLmid を target 明度寄りの center に置き、偏差を AchromaFormGain
        // 倍する形維持リマップ / 彩度=uniform target chroma へ achromaWeight(ComputeAchromaWeight)で連続
        // ブレンドする。有彩×有彩では weight=0 で従来式とバイト不変。不変条件: 成分内で単調・順序保存。
        // 偏差の増幅は AchromaFormGain(知覚補償、下の定数コメント参照)だけ。
        // 成分の地図(BuildComponentMedianLMap)で「この画素は成分の外」を表す印。読む側は >= 0f を「地図あり」とする。
        // 純黒の成分の代表 L は 0 なので、0 を印にすると純黒が「地図なし」になる。NaN は毒入れの 0xFF と見分けられない。
        private const float ComponentMapNone = -1f;
        private const float AchromaSampleC = 0.06f;  // sample OkLab chroma がこれ未満で無彩扱い(→1)
        // 彩度を塗り先へ一律にする重みの上限を決める「素材の濃い側の彩度」(コア画素の彩度の AchromaDeepChromaPercentile 分位)。
        // 白へ抜ける色の布は、淡い所をクリックしても濃い側に色がある。濃い側が AchromaSampleC の AchromaDeepChromaFloorFrac 倍
        // 以下なら上限を掛けない(白っぽい布の布目の色味。重みを下げると揺れが増幅されて元に無い線が出る)。AchromaSampleC 以上なら
        // 重み 0。間は直線。
        private const float AchromaDeepChromaPercentile = 0.9f;
        private const float AchromaDeepChromaFloorFrac = 0.5f;
        // 濃い側が同じ素材の濃い所とみなせる、代表の彩度(中央値)に対する比の上限。白へ抜ける色の布では、白から全色まで
        // 一様に抜けても P90 ÷ 中央値 = 1.8 にしかならない。これを超える分は範囲に入った別の色の所なので上限を弱め、
        // この 2 倍の比で外す。
        private const float AchromaDeepSameMaterialRatio = 2f;
        private const float AchromaTargetC = 0.06f;  // target OkLab chroma がこれ未満で無彩扱い
        private const float AchromaNeutralTargetC = 0.01f;  // 明るい塗り先を「純白に近い」とみなす彩度(これ以上は色味が見える。OkLab の見分けの目安 0.02 の半分)
        private const float OkLabMidL = 0.5f;  // 明るい塗り先と暗い塗り先の境(塗り先の極端さ 1 − 4·L·(1 − L) が 0 になる明度)
        // 形(立体感)維持版: 成分の地色基準を target 側 offset に置き、偏差を gain 倍して陰影を知覚可能に拡張。
        // rangeRemap = center + (oL−regLmid)·gain。gain は per-pixel 偏差 (oL−regLmid) を一律に倍すため、
        // 入力 L の**高周波(質感/圧縮ノイズ)まで gain 倍**されブロックノイズになる。害が最大化するのは
        // 「明るい地の模様を暗いターゲットへ」のような、偏差の増幅幅が最も広がる無彩変換で、旧 gain=2.5
        // では出力の局所分散が入力の約 1.8 倍まで膨れ、元テクスチャに無いブロックノイズとして視認できた。
        // (高周波成分だけを分離して増幅する平滑化案は不採用。マスク無しで背景と連結・混入するケースで
        // 平滑化の基準 oLsmooth が背景色に汚染され、成分の陰影相関そのものを壊すため。)
        // gain=1.5 では pointwise 線形が保たれるので陰影相関は不変(相関はスケール不変で gain に依らない)、
        // 陰影の P90 コントラストも維持したまま、局所分散比が約 1.4 倍まで下がり視認域を下回る。
        private const float AchromaFormGain = 1.5f;    // 基準からの偏差の増幅率(知覚補償。ノイズ増幅を抑えるため 2.5→1.5)
        private const float AchromaFormOffset = 0.16f; // 地色基準(=target 明度)を端から離す余白(黒 target=0.16。白側はこれが上限で、成分の明部の幅に応じて狭める)
        // 成分の地色基準に使う L パーセンタイル。中央値(0.5)だと、ゆるい/広いマスクで対象より暗い
        // 隣接色の縁が成分に混入したとき基準が下振れし、同じ素材のはずの模様が 1 つずつ違う明るさに
        // 仕上がる。高め(0.8)にすると暗い混入に頑健で「素材本来の地色レベル」に揃い、並んだ同型の
        // 模様が均一になる。
        private const float AchromaRefPercentile = 0.80f;
        // 白側の余白(成分ごと): 地色基準(P80)より明るい側に、その成分が実際に持つ陰影の幅。
        // 余白 = min(AchromaFormOffset, AchromaFormGain × (コア画素の P90 − P80))。白側の余白を一律 0.16 にすると、
        // 陰影の無いべた塗り(UV の中のロゴ文字など)を白にしても地色が 0.84(RGB 約 205)の灰に止まった。
        // 余白は「明部の陰影を描く場所」なので、描く陰影が無い成分には要らない。陰影のある素材は明部の幅が
        // 十分あるので従来どおり 0.16 を取り、べた塗りは指定色の明るさに乗る。
        // 幅はコアマッチ(strength≥AnchorStrengthMin)の画素で測り、上位 10% は外す(P90)。どちらもアンカー推定
        // (TryComputeRecolorAnchor)と同じ考え方で、AA 縁の混色(隣が明るいと芯より明るい)と光点の芯を陰影と
        // 取り違えないため。全画素の P95 で測ると、細い文字では縁が上位に入り余白が 0.08 残った(芯 226)。
        // 黒側の余白(0.16)は、暗部の小さな陰影を見えるようにする知覚補償を兼ねるので変えない。
        private const float AchromaHeadroomPercentile = 0.90f;
        private const float AchromaRegionCoreThr = 0.5f; // 領域 L レンジを取る strength 下限

        // 彩度整合ゲート(緩和マッチのグレーモード分岐用)の定数は ColorZone.ChromaGate* を共有する
        // (二重定義で乖離しないよう一本化)。緩和マッチ(穴埋め/境界回復)のグレー分岐は主経路と同じ
        // 相対彩度床で純白(中性)を排除する。

        /// <summary>
        /// 無彩パスの内部固め: マッチ領域(strength&gt;matchThr)を erodePx だけ侵食した「内部」の
        /// strength を full(=strength→1 へ achromaWeight 比でフェード)に固める。AA 縁(侵食で
        /// 除いた帯)は元の taper を保つ。極端な無彩ターゲット(白↔黒)で、明るい画素ほど弱く
        /// マッチして元色が残る「中央の段差」を消すための前処理。陰影は後段 recolor の無彩パスの
        /// 形維持リマップ(AchromaFormGain)が担う。
        /// scan: マッチの画素がありうる範囲(<see cref="ZoneState.Scan"/>)。この外にマッチは無いので、印を作るのも
        /// 固めるのもこの周りだけで足りる(画像全体を走査したのと同じ結果)。
        /// </summary>
        private static void SolidifyAchromaInterior(float* strength, int w, int h, float achromaWeight,
            in SelectionCache.PostBox scan, CancellationToken ct = default, BandPixels mix = default) {
            const float matchThr = ColorZone.MatchStrengthFloor;
            if (!scan.Has) {
                return;   // マッチの画素が無い
            }
            int len = w * h;
            var po = CoreParallelism.Options(ct);
            // 内部の判定は、範囲の中の画素から距離 2 までの印を読む。印はその範囲(範囲 ± 2 を画像の端で切る)だけ埋める。
            int mx0 = Math.Max(0, scan.MinX - 2), mx1 = Math.Min(w - 1, scan.MaxX + 2);
            int my0 = Math.Max(0, scan.MinY - 2), my1 = Math.Min(h - 1, scan.MaxY + 2);
            // 固める画素は、範囲の中で、画像の端から 2 画素より内側(端の外は「非マッチ」なので、端の 2 画素は内部にならない)。
            int ex0 = Math.Max(2, scan.MinX), ex1 = Math.Min(w - 3, scan.MaxX);
            int ey0 = Math.Max(2, scan.MinY), ey1 = Math.Min(h - 3, scan.MaxY);
            bool* m = s_boolPool.Rent(len);
            try {
                // マッチの印(書き換える前の strength で決める)。行並列(要素独立=ビット不変)。
                var mInit = m;
                Parallel.For(my0, my1 + 1, po, y => {
                    int rowOff = y * w;
                    for (int x = mx0; x <= mx1; x++) {
                        int i = rowOff + x;
                        mInit[i] = strength[i] > matchThr;
                    }
                });
                // 4 近傍の erosion を 2 回(画像端の外は「非マッチ」、scipy 既定と同じ)した結果は、
                // 「マンハッタン距離 2 以内の 13 画素が全部画像の内側でマッチ」と同じ(1 回目の 4 近傍の
                // 4 近傍の和集合がその菱形)。旧: 作業配列 2 本で全画素を 2 回 erosion してから当てていた。
                // 判定は印 m だけを読むので、同じパスで strength を書き換えてよい。
                var mL = m;
                var strengthL = strength;
                Parallel.For(ey0, ey1 + 1, po, y => {
                    int rowOff = y * w;
                    for (int x = ex0; x <= ex1; x++) {
                        int i = rowOff + x;
                        if (!mL[i]) {
                            continue;
                        }
                        bool interior =
                            mL[i - 1] && mL[i + 1] && mL[i - w] && mL[i + w]
                            && mL[i - 2] && mL[i + 2] && mL[i - 2 * w] && mL[i + 2 * w]
                            && mL[i - w - 1] && mL[i - w + 1] && mL[i + w - 1] && mL[i + w + 1];
                        // 新しい選択では、境の帯の升の画素と色移りの升の画素(混色の画素も含む)は選択が決めた最終の値なので固めない。
                        if (interior && mix.MayAdjust(i)) {
                            strengthL[i] = strengthL[i] + (1f - strengthL[i]) * achromaWeight;
                        }
                    }
                });
            } finally {
                s_boolPool.Return(m);
            }
        }

        /// <summary>サンプルが無彩な度合い(0..1)。彩度を塗り先へ一律にする重みに使う。</summary>
        private static float ComputeAchromaSampleWeight(Color sample) {
            OkLab.RgbToOklab(sample.r, sample.g, sample.b, out _, out float sa, out float sb);
            return ComputeAchromaSampleWeight(Mathf.Sqrt(sa * sa + sb * sb));
        }

        /// <summary>
        /// 彩度 sC(OkLab)の素材が無彩な度合い(0..1)。再着色の統計の段では、sC に彩度の倍率の分母(基準色の自動補正を
        /// 採ったら素材の代表の彩度)を渡す。この重みは、分母が小さいと彩度の揺れが増幅される(oC/sC)のを止めるためのものなので、
        /// 実際に割る値で決める。クリックした画素の彩度で決めると、白へ抜ける布ではクリックの場所で仕上がりの濃淡が変わる。
        /// </summary>
        private static float ComputeAchromaSampleWeight(float sC) {
            return Mathf.Clamp01(1f - sC / AchromaSampleC);
        }

        /// <summary>
        /// 無彩パスの明度の重み(0..1)。明るい塗り先では、色味が見える(彩度が AchromaNeutralTargetC 以上の)ものには塗り先の
        /// 重みを使わない。無彩パスの基準 regLmid は成分ごとなので、淡い色へ塗ると元が同じ色の部品が部品ごとに違う明るさになる。
        /// 純白に近い塗り先は従来どおり(濃い布を白へ塗るときに、白に寄せる)。暗い塗り先は陰影を描く余白を作るために要る。
        /// 塗り先の極端さは tL = 0.5 で 0 なので、明暗の切り替えに段差は無い。
        /// sampleWeight はサンプル(素材)が無彩な度合い(<see cref="ComputeAchromaSampleWeight(float)"/>)。
        /// </summary>
        private static float ComputeAchromaLightWeight(float sampleWeight, Color target) {
            OkLab.RgbToOklab(target.r, target.g, target.b, out float tL, out float ta, out float tb);
            float tC = Mathf.Sqrt(ta * ta + tb * tb);
            float full = Mathf.Max(sampleWeight, ComputeAchromaTargetWeight(tL, tC));
            if (tL <= OkLabMidL) {
                return full;
            }
            float neutral = Mathf.Clamp01(1f - tC / AchromaNeutralTargetC);
            return Mathf.Max(sampleWeight, full * neutral);
        }

        /// <summary>塗り先が極端な無彩(白・黒)な度合い(0..1)。</summary>
        private static float ComputeAchromaTargetWeight(float tL, float tC) {
            float targetExtremeness = 1f - 4f * tL * (1f - tL);
            float targetAchroma = Mathf.Clamp01(1f - tC / AchromaTargetC);
            return targetExtremeness * targetAchroma;
        }

        /// <summary>
        /// 無彩パス/AA フィデリティ用: 「無彩サンプル / 極端無彩ターゲット」の重み(0..1)を sample/target
        /// 色から求める。有彩サンプル×有彩ターゲットで 0。
        /// </summary>
        private static float ComputeAchromaWeight(Color sample, Color target) {
            OkLab.RgbToOklab(sample.r, sample.g, sample.b, out _, out float sa, out float sb);
            OkLab.RgbToOklab(target.r, target.g, target.b, out float tL, out float ta, out float tb);
            float sC = Mathf.Sqrt(sa * sa + sb * sb);
            float tC = Mathf.Sqrt(ta * ta + tb * tb);
            return Mathf.Max(ComputeAchromaSampleWeight(sC), ComputeAchromaTargetWeight(tL, tC));
        }

        /// <summary>
        /// 無彩パスの形維持リマップ用: マッチ領域を 4 近傍連結成分に分け、各成分の OkLab L の
        /// **地色基準(AchromaRefPercentile=P80)** をその成分の全画素へ配る per-pixel マップを返す。
        /// center 基準を **成分ごとに局所化**することで、ゆるいマスクが明るい背景(L≈1.0)を巻き込んだ
        /// とき、全体中央値が背景側へ引きずられ、本来の対象(背景よりわずかに暗いだけの明るい地色)が
        /// ベタ黒へ潰れる不具合を防ぐ。基準に中央値でなく高パーセンタイル(P80)を使うのは、対象より
        /// 暗い隣接色の縁が成分に混入しても基準が下振れせず「素材本来の地色レベル」に揃い、並んだ
        /// 同型の模様が均一に仕上がるため。各成分は自分の地色を基準に再着色されるので、巻き込まれた
        /// 背景と対象の模様はそれぞれ自分の陰影を保ったまま target 側へ写る。
        /// strength>thr の画素のみ連結対象。マッチ無しは null。
        /// upMap: 同じ成分ごとに、白側の余白(AchromaHeadroomPercentile 参照、AchromaFormOffset 以下)を配る地図。
        /// 戻り値の地図と同じ画素に値が入る(戻り値が null なら null)。
        /// preMap / preUp(どちらも null か、どちらも非 null): 含めるマスクを足す前の強さで作った、この関数の地図
        /// (RecolorStatsStage)。渡すと新しく借りず、含めた後の強さでつないだ成分の基準をその地図へ書き直す(戻り値は
        /// preMap、upMap は preUp)。成分の基準は、成分の中の「含める前から地図に値があった画素」(色で選ばれていた画素)
        /// だけで数える。足した画素は基準を動かさず、つながった先の基準をそのまま使う。そうした画素が 1 つの値しか
        /// 持たない成分(含める前の成分 1 つに足した画素がつながった)は、その値をそのまま配る(先に塗れていた画素の色は
        /// 1 バイトも変わらない)。含める前の成分がいくつもつながった成分は、それらの画素を合わせた基準にそろえる
        /// (別々の基準のまま残すと、足した所との境や、足した所に残った小さな成分が段差・点になる)。含める前の画素が
        /// 無い成分(足した画素だけで成る)は、全画素で数える。
        /// </summary>
        // ゾーン全体の基準(zoneMid)より高い基準(暗く塗れる)のときだけ配る。
        // 塗る帯の升の画素のうち地図に値が無いものへ、4 近傍の距離で最も近い地図のある画素の基準(mid・up の組)を配る。
        // 同じ距離に複数あるときは mid の大きい方(同じなら up の大きい方)。値だけで決めるので、走査の順や上下反転に依らない。
        // 障害物の無い 4 近傍の距離は、左と上・右と下の 2 回の走査で正確に求まる。もとから地図にあった画素の値は変えない。
        internal static void SpreadComponentRefToBand(float* strength, int w, int h, float* mid, float* up,
            BandPixels band, float zoneMid, in SelectionCache.PostBox scan, CancellationToken ct) {
            if (!scan.Has) {
                return;
            }
            int x0 = scan.MinX, y0 = scan.MinY;
            int bw = scan.MaxX - x0 + 1, bh = scan.MaxY - y0 + 1;
            bool any = false;
            for (int y = 0; y < bh && !any; y++) {
                int row = (y + y0) * w + x0;
                for (int x = 0; x < bw; x++) {
                    int i = row + x;
                    if (mid[i] < 0f && strength[i] > RecolorMinStrength && band.Is(i)) {
                        any = true;
                        break;
                    }
                }
            }
            if (!any) {
                return;
            }
            int n = bw * bh;
            int* dist = null;
            float* m = null, u = null;
            try {
                dist = s_intPool.Rent(n);
                m = s_floatPool.Rent(n);
                u = s_floatPool.Rent(n);
                // 行の中の最も近い画素を左右の 2 回で求め、次に列を上下の 2 回で求める(4 近傍の距離は行と列に分けても正確)。
                // 行どうし・列どうしは読み書きが交わらないので並列にできる。
                var po = CoreParallelism.Options(ct);
                int* pd = dist;
                float* pm = m, pu = u, pmid = mid, pup = up, ps = strength;
                BandPixels bp = band;
                Parallel.For(0, bh, po, y => {
                    int row = (y + y0) * w + x0, r = y * bw;
                    for (int x = 0; x < bw; x++) {
                        bool has = pmid[row + x] >= 0f;
                        pd[r + x] = has ? 0 : int.MaxValue - 1;
                        pm[r + x] = has ? pmid[row + x] : -1f;
                        pu[r + x] = has ? pup[row + x] : -1f;
                        if (x > 0) {
                            TakeNearerRef(pd, pm, pu, r + x, r + x - 1);
                        }
                    }
                    for (int x = bw - 2; x >= 0; x--) {
                        TakeNearerRef(pd, pm, pu, r + x, r + x + 1);
                    }
                });
                Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, bw), po, range => {
                    for (int y = 1; y < bh; y++) {
                        for (int x = range.Item1; x < range.Item2; x++) {
                            TakeNearerRef(pd, pm, pu, y * bw + x, (y - 1) * bw + x);
                        }
                    }
                    for (int y = bh - 2; y >= 0; y--) {
                        for (int x = range.Item1; x < range.Item2; x++) {
                            TakeNearerRef(pd, pm, pu, y * bw + x, (y + 1) * bw + x);
                        }
                    }
                });
                Parallel.For(0, bh, po, y => {
                    int row = (y + y0) * w + x0;
                    for (int x = 0; x < bw; x++) {
                        int i = row + x, k = y * bw + x;
                        if (pmid[i] < 0f && pm[k] > zoneMid && ps[i] > RecolorMinStrength && bp.Is(i)) {
                            pmid[i] = pm[k];
                            pup[i] = pu[k];
                        }
                    }
                });
            } finally {
                if (dist != null) {
                    s_intPool.Return(dist);
                }
                if (m != null) {
                    s_floatPool.Return(m);
                }
                if (u != null) {
                    s_floatPool.Return(u);
                }
            }
        }

        private static void TakeNearerRef(int* dist, float* m, float* u, int k, int from) {
            if (m[from] < 0f) {
                return;
            }
            int d = dist[from] + 1;
            if (d < dist[k] || (d == dist[k] && (m[from] > m[k] || (m[from] == m[k] && u[from] > u[k])))) {
                dist[k] = d;
                m[k] = m[from];
                u[k] = u[from];
            }
        }

        // 返す地図(upMap も)は s_floatPool から借りる(呼び出し側がゾーンの終わりに返す)。preMap を渡したときは借りない。
        private static float* BuildComponentMedianLMap(
            Color32* px, float* strength, int w, int h, float thr, in SelectionCache.PostBox scan,
            out float* upMap, CancellationToken ct = default,
            ColorPalette palette = null, float* preMap = null, float* preUp = null, float* coreStrength = null) {
            upMap = null;
            int len = w * h;
            var bboxPo = CoreParallelism.Options(ct);
            // 対象画素の bbox(連結予測子と同条件)。連結成分アンカリングと同じ共通版を使う。対象の画素は scan
            // (ZoneState.Scan)の外に無いので、走査はその中だけ。
            if (!TryComputeMatchedBBox(strength, px, w, h, thr, scan,
                    out int minX, out int minY, out int maxX, out int maxY, ct)) {
                return null;
            }

            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            int bwh = bw * bh;
            // ヒストグラムのビン(OkLab L の 255 段)。色の表があれば色ごとに 1 回だけ求め、画素へは番号で
            // 引く(同じ色に同じ変換を当てた値なのでビット単位で同じ。bbox 全画素の L の配列も要らない)。
            // 無ければ L を bbox 全画素ぶん並列で前計算する(旧: 逐次 DFS の内側で RgbToOklab)。
            // 意図した変更では両経路を同時に直すこと(色の表あり・なしの出力の一致は scripts/golden/test_palette_parity.py が確かめる)。
            float* okL = null;
            int* pIdx = null; int* binOf = null;
            // 行 run 方式の連結成分ラベリングで使う配列(確保は run 数 R が確定してから)。run そのものは RunLabeler が持つ。
            RunLabels runs = default;
            int* comp = null, order = null;
            int* compStart = null, fillPos = null;
            float* med = null, up = null;
            try {
                if (palette != null) {
                    palette.EnsureOklab(bboxPo);
                    pIdx = palette.Index;
                    float* pL = palette.OkL;
                    // 色ごとのビン(色の数の長さ)はプールから借り、下の finally で返す(0.4.0 の 3-12)。
                    int* bins = binOf = s_intPool.Rent(palette.Count);
                    ForEachPaletteChunk(palette.Count, bboxPo, (k0, k1) => {
                        for (int k = k0; k < k1; k++) {
                            bins[k] = Mathf.Clamp((int)(pL[k] * 255f), 0, 255);
                        }
                    });
                    binOf = bins;
                } else {
                    okL = s_floatPool.Rent(bwh);
                    var okLL = okL;
                    Parallel.For(0, bh, bboxPo, ly => {
                        int lrb = ly * bw;
                        int grb = (ly + minY) * w + minX;
                        for (int lx = 0; lx < bw; lx++) {
                            var p = px[grb + lx];
                            OkLab.RgbToOklab(p.r, p.g, p.b, out float L, out _, out _);
                            okLL[lrb + lx] = L;
                        }
                    });
                }

                // ───────── 連結成分ラベリング: 行 run + union-find ─────────
                // 旧実装は画素単位の逐次 DFS で、bbox 全画素 × 4 近傍を単スレッドで舐めていた
                // (無彩サンプルのケースでは RegionStats フェーズの支配項)。ここでは
                //   ① 行内の連続 matched 区間(run)を行並列で抽出   ← O(N) 並列
                //   ② 上下に重なる run だけを union-find で結合     ← O(R α), R ≪ N
                //   ③ run 単位の連続アクセスでヒストグラム集計
                // に置き換える。run は「行内の左右連結」そのもの、上下は x 範囲の重なり = 4 近傍の
                // 縦連結そのものなので、成分の分割は DFS と厳密に同一。ラベル番号の付き方だけが
                // 変わるが、出力は「成分ごとの L の P80 をその成分の全画素へ配る」だけで番号に
                // 依存せず、ヒストグラムは整数加算なので集計順にも依存しない = 出力ビット不変。

                // run = 外接矩形の行の中で、強度がしきい値を超えて不透明な画素が並ぶ区間(手順は RunLabeler)。
                runs = RunLabeler.Label(bh, (ly, rx0, rx1) => {
                    int grb = (ly + minY) * w + minX;
                    int n = 0, lx = 0;
                    while (lx < bw) {
                        int gi = grb + lx;
                        if (!(strength[gi] > thr && px[gi].a >= OpaqueAlphaMin)) { lx++; continue; }
                        int s0 = lx;
                        while (lx < bw && strength[grb + lx] > thr && px[grb + lx].a >= OpaqueAlphaMin) {
                            lx++;
                        }
                        if (rx0 != null) { rx0[n] = s0; rx1[n] = lx - 1; }
                        n++;
                    }
                    return n;
                }, bboxPo, ct, withRows: true);
                int R = runs.Count;
                if (R == 0) {
                    return null;   // マッチ皆無(bbox はあるが α などで全て落ちた)
                }
                int[] rowOff = runs.RowStart;
                int* runX0 = runs.X0, runX1 = runs.X1, runY = runs.Y;

                // 成分番号。番号の付き方は出力に影響しない(成分ごとの値を配るだけ)。
                comp = s_intPool.Rent(R);
                int compCount = RunLabeler.NumberComponents(runs, comp);

                // run を成分ごとに並べ(計数ソート)、成分ごとに並列でヒストグラムを取って代表 L を出す。
                // ヒストグラムは整数加算なので、run を辿る順序に依存しない(旧: 全画素の逐次ループ)。
                compStart = s_intPool.Rent(compCount + 1);
                new Span<int>(compStart, compCount + 1).Clear();
                for (int r = 0; r < R; r++) {
                    compStart[comp[r] + 1]++;
                }
                for (int c = 0; c < compCount; c++) {
                    compStart[c + 1] += compStart[c];
                }
                order = s_intPool.Rent(R);
                fillPos = s_intPool.Rent(compCount);
                new Span<int>(compStart, compCount).CopyTo(new Span<int>(fillPos, compCount));
                for (int r = 0; r < R; r++) {
                    order[fillPos[comp[r]]++] = r;
                }

                med = s_floatPool.Rent(compCount);
                up = s_floatPool.Rent(compCount);
                int* compStartL = compStart;
                float* medL = med, upL = up;
                var orderL = order; var runX0L = runX0; var runX1L = runX1; var runYL = runY;
                float* preMapL = preMap, preUpL = preUp;
                float* coreL = coreStrength;
                Parallel.For(0, compCount, bboxPo, () => (new int[256], new int[256], coreL != null ? new int[256] : null), (c, _, hs) => {
                    var (hist, histCore, histRef) = hs;
                    Array.Clear(hist, 0, 256);
                    Array.Clear(histCore, 0, 256);
                    if (histRef != null) {
                        Array.Clear(histRef, 0, 256);
                    }
                    int size = 0, coreSize = 0, refSize = 0;
                    // 書き直し(preMap あり)のときは、成分の中の含める前から地図に値があった画素だけで数え、その値が
                    // 1 つだけかも見る。そういう画素が無い成分(足した画素だけで成る)は、全画素で数える(2 周目)。
                    bool uniform = true;
                    float firstMid = -1f, firstUp = 0f;
                    for (int pass = preMapL != null ? 0 : 1; pass < 2; pass++) {
                        bool preOnly = pass == 0;
                        for (int q = compStartL[c]; q < compStartL[c + 1]; q++) {
                            int r = orderL[q];
                            int x0 = runX0L[r], x1 = runX1L[r];
                            int grb = (runYL[r] + minY) * w + minX;
                            int lrb = runYL[r] * bw;
                            for (int lx = x0; lx <= x1; lx++) {
                                int gi = grb + lx;
                                if (preOnly) {
                                    float pm = preMapL[gi];
                                    if (pm < 0f) {
                                        continue;
                                    }
                                    float pu = preUpL[gi];
                                    if (firstMid < 0f) {
                                        firstMid = pm; firstUp = pu;
                                    } else if (pm != firstMid || pu != firstUp) {
                                        uniform = false;
                                    }
                                }
                                int bin = binOf != null
                                    ? binOf[pIdx[gi]]
                                    : Mathf.Clamp((int)(okL[lrb + lx] * 255f), 0, 255);
                                hist[bin]++;
                                size++;
                                if (strength[gi] >= AnchorStrengthMin) { histCore[bin]++; coreSize++; }
                                if (histRef != null && coreL[gi] >= AnchorStrengthMin) { histRef[bin]++; refSize++; }
                            }
                        }
                        if (size > 0) {
                            break;
                        }
                    }
                    if (firstMid >= 0f && uniform) {
                        // 含める前の成分 1 つに足した画素がつながった成分: 含める前の値をそのまま配る。数え直すと、含めて
                        // 強さ 1 になった画素がコアに入り、白側の余白がわずかに変わる。
                        medL[c] = firstMid;
                        upL[c] = firstUp;
                        return hs;
                    }
                    // 地色の基準。coreStrength があるときは芯の画素だけで数える(芯が 1 つも無い成分は全画素)。
                    medL[c] = refSize > 0
                        ? Histogram.ValueAtPercentile(histRef, refSize, AchromaRefPercentile, 1f)
                        : Histogram.ValueAtPercentile(hist, size, AchromaRefPercentile, 1f);
                    // 明部の幅はコアマッチ(strength≥AnchorStrengthMin)の画素だけで測る。AA 縁は素材と隣の色の
                    // 混色で、隣が明るいと芯より明るい画素が並ぶが、それは陰影ではない(アンカー推定と同じ除外)。
                    // コアが無い成分(全体が淡い縁など)は全画素で測る。
                    float hi = coreSize > 0
                        ? Histogram.ValueAtPercentile(histCore, coreSize, AchromaHeadroomPercentile, 1f)
                        : Histogram.ValueAtPercentile(hist, size, AchromaHeadroomPercentile, 1f);
                    upL[c] = Mathf.Min(AchromaFormOffset, AchromaFormGain * Mathf.Max(0f, hi - medL[c]));
                    return hs;
                }, _ => { });

                // 成分 → 代表 L の配り直し。行ごとに書き込み先が独立なので並列化しても同一結果。
                // run の外は ComponentMapNone(読む側は < 0 を「地図なし」として全体の中央値へ戻す)。upMap は地図ありの
                // 画素だけ読まれるが、run の外も 0 にしておく(借りた配列は前の中身が残る)。
                // 各画素を 1 回だけ書く: 行ごとに「run の間は印・run は値」を左から順に埋める(run は行の中で左から
                // 重ならずに並ぶ)。bbox の外の行は印だけ。以前は全域を印で埋めてから run をもう 1 回書いていた
                // (4K で 128MB の全域書き + run の分。書く値は同じなので出力は変わらない)。
                if (preMapL != null) {
                    // 書き直し: run の画素だけに書く。run の外は含める前も地図の外(含める前に値があった画素は、強さが
                    // 下がらないので run の中にある)なので、印のまま触らない。
                    Parallel.For(0, bh, bboxPo, ly => {
                        long rowBase = (long)(ly + minY) * w + minX;
                        for (int k = rowOff[ly]; k < rowOff[ly + 1]; k++) {
                            float v = medL[comp[k]];
                            float u = upL[comp[k]];
                            for (int lx = runX0[k]; lx <= runX1[k]; lx++) {
                                preMapL[rowBase + lx] = v;
                                preUpL[rowBase + lx] = u;
                            }
                        }
                    });
                    upMap = preUpL;
                    return preMapL;
                }
                float* map = s_floatPool.Rent(len);
                float* umap = s_floatPool.Rent(len);
                // 呼び出し側へ渡す前に抜けたら(キャンセル)、借りた地図はここで返す。
                try {
                    var mapL = map; var umapL = umap;
                    Parallel.For(0, h, bboxPo, y => {
                        float* mrow = mapL + (long)y * w;
                        float* urow = umapL + (long)y * w;
                        int x = 0;
                        int ly = y - minY;
                        if (ly >= 0 && ly < bh) {
                            for (int k = rowOff[ly]; k < rowOff[ly + 1]; k++) {
                                int x0 = minX + runX0[k];
                                int x1 = minX + runX1[k];
                                for (; x < x0; x++) { mrow[x] = ComponentMapNone; urow[x] = 0f; }
                                float v = medL[comp[k]];
                                float u = upL[comp[k]];
                                for (; x <= x1; x++) { mrow[x] = v; urow[x] = u; }
                            }
                        }
                        for (; x < w; x++) { mrow[x] = ComponentMapNone; urow[x] = 0f; }
                    });
                } catch {
                    s_floatPool.Return(map);
                    s_floatPool.Return(umap);
                    throw;
                }
                upMap = umap;
                return map;
            } finally {
                if (up != null) {
                    s_floatPool.Return(up);
                }
                if (med != null) {
                    s_floatPool.Return(med);
                }
                if (fillPos != null) {
                    s_intPool.Return(fillPos);
                }
                if (compStart != null) {
                    s_intPool.Return(compStart);
                }
                if (order != null) {
                    s_intPool.Return(order);
                }
                if (comp != null) {
                    s_intPool.Return(comp);
                }
                runs.Dispose();
                if (okL != null) {
                    s_floatPool.Return(okL);
                }
                if (binOf != null) {
                    s_intPool.Return(binOf);
                }
            }
        }

        /// <summary>
        /// 無彩パスのレンジリマップ用: マッチ領域の OkLab L の中央値(成分別マップが無い画素の地色基準)を求める。
        /// core 画素(strength>=AchromaRegionCoreThr かつ α>=128)が少なすぎる場合は strength>0 へ
        /// フォールバック。マッチ画素が無ければ false(呼び出し側は achroma パスをスキップ)。
        /// 特定色/座標非依存の領域統計のみ(脚色しない不変条件)。percentile はヒストグラム離散化のため
        /// 厳密値と ≤1/255 の差を許容する。
        /// </summary>
        // bbMinX..bbMaxY: 対象(strength>0)が存在しうる矩形。呼び出し側が後段 bbox を渡す。
        // 集計対象はこの矩形の外に 1 画素も無いので、走査を絞ってもヒストグラム(整数加算・
        // 順序非依存)は全画素走査と完全に一致する = 出力ビット不変。
        // 含めるマスクの画素は、ここを読んだ後で強さ 1 になる(ApplyInclude)ので、含める前の強さで数える。手動で足した
        // 画素が領域 L 中央値を汚し、無彩リマップがゾーン全体で遠隔に変わるのを防ぐ。足した画素の再着色は、色マッチ画素
        // から求めた中央値で「同素材として」写像される。
        // 成分別の地色基準(BuildComponentMedianLMap)は含めた後の強さでつないだ成分で作るが、基準は含める前から選ばれて
        // いた画素だけで数える(RecolorStatsStage)。足した画素はつながった先の基準で塗られ、同じ素材の離れた島を足せば、
        // その島は自分の成分の基準になる。足した画素まで数えていたころは、足した地が文字とつながって文字の基準が地の
        // 明るさへ上がり、文字が黒へ押し潰された(2026-11-22)。
        private static bool TryComputeRegionLRange(
            Color32* px, float* strength, int w,
            int bbMinX, int bbMinY, int bbMaxX, int bbMaxY,
            out float mid,
            CancellationToken ct = default,
            ColorPalette palette = null,
            BandPixels mix = default) {
            mid = 0.5f;
            // 色の表があれば L は色ごとの表から読む(ビット単位で同じ)。
            int* pIdx = null;
            float* pL = null;
            if (palette != null) {
                palette.EnsureOklab(CoreParallelism.Options(ct));
                pIdx = palette.Index; pL = palette.OkL;
            }
            var hist = new int[256];
            int count = 0;
            float thr = AchromaRegionCoreThr;
            for (int pass = 0; pass < 2; pass++) {
                Array.Clear(hist, 0, hist.Length);
                float passThr = thr;   // ラムダは ref ローカルを捕獲できないのでパス毎に固定する
                count = Histogram.AccumulateParallelRows(bbMinY, bbMaxY + 1, hist, (y0, y1, localHist) => {
                    int n = 0;
                    for (int y = y0; y < y1; y++) {
                        int rowOff = y * w;
                        for (int x = bbMinX; x <= bbMaxX; x++) {
                            int i = rowOff + x;
                            if (mix.Active && mix.Is(i)) {
                                // 境の帯の升は、強さに依らず領域が選ばれているかだけで決める(強さ 0 = 除外・範囲外は数えない)。
                                if (!(strength[i] > 0f) || !mix.SelectedAt(i) || px[i].a < OpaqueAlphaMin) {
                                    continue;
                                }
                            } else {
                                if (strength[i] < passThr || px[i].a < OpaqueAlphaMin) {
                                    continue;
                                }
                                if (mix.Active && strength[i] < 1f && mix.Is(i)) {
                                    continue;   // 境の帯は領域 L の統計に入れない
                                }
                            }
                            float L;
                            if (pIdx != null) {
                                L = pL[pIdx[i]];
                            } else {
                                OkLab.RgbToOklab(px[i].r, px[i].g, px[i].b, out L, out _, out _);
                            }
                            localHist[Mathf.Clamp((int)(L * 255f), 0, 255)]++;
                            n++;
                        }
                    }
                    return n;
                }, ct);
                if (count >= 50 || pass == 1) {
                    break;
                }
                thr = 1e-4f;   // フォールバック: strength>0 の全マッチ画素
            }
            if (count < 1) {
                return false;
            }
            mid = Histogram.ValueAtPercentile(hist, count, 0.50f, 1f);
            return true;
        }
    }
}
