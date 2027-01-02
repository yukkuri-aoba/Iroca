// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Buffers;
using System.Collections.Concurrent;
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
        // 偏差の増幅は AchromaFormGain(知覚補償、下の定数コメント参照)だけ。新しい選択では、塗り先に応じて弱めた値(FormGainFor)。
        /// <summary>
        /// 成分の地図(<see cref="BuildComponentMedianLMap"/>)が画素に持つ、地色の基準(明るさ)と白側の余白の組の番号。値は <see cref="Mid"/>・<see cref="Up"/> から引く。
        /// 基準も明部の明るさも 256 段のヒストグラムのビンなので、組は数千しか無く、画素ごとに float を 2 つ持つ代わりに 2 バイトで足りる(4096 で 128MB → 32MB)。
        /// 番号は基準の低い順、同じなら余白の小さい順なので、大小の比べは番号のままできる。同じ値の組は同じ番号。
        /// </summary>
        internal static class ComponentRef {
            /// <summary>成分の外(地図なし)。読む側は全体の中央値へ戻す。</summary>
            internal const ushort None = 0;
            private const int Bins = 256;
            // 余白は AchromaFormOffset で頭打ちなので、明部と基準の差は、頭打ちになる段までを区別する(最後の 1 段が「頭打ち」)。
            private const int Steps = (int)(AchromaFormOffset / AchromaFormGain * (Bins - 1)) + 2;
            /// <summary>番号 → 地色の基準(<see cref="None"/> は −1)と、白側の余白。</summary>
            internal static readonly float[] Mid = new float[Bins * Steps + 1], Up = new float[Bins * Steps + 1];

            static ComponentRef() {
                Mid[None] = -1f;
                for (int mid = 0; mid < Bins; mid++) {
                    for (int step = 0; step < Steps; step++) {
                        int code = 1 + mid * Steps + step;
                        Mid[code] = Value(mid);
                        Up[code] = step == Steps - 1 ? AchromaFormOffset : Headroom(mid, mid + step);
                    }
                }
            }

            /// <summary>基準のビン mid と、明部のビン high(基準より暗ければ余白 0)の組の番号。</summary>
            internal static ushort Of(int mid, int high) {
                int step = Headroom(mid, high) >= AchromaFormOffset ? Steps - 1 : Math.Max(0, high - mid);
                return (ushort)(1 + mid * Steps + step);
            }

            private static float Value(int bin) => (float)(bin / (float)(Bins - 1));

            private static float Headroom(int mid, int high) => Mathf.Min(AchromaFormOffset, (float)(AchromaFormGain * Mathf.Max(0f, (float)(Value(high) - Value(mid)))));
        }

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
        private const float AchromaFormGain = 1.5f;    // 基準からの偏差の増幅率(知覚補償。ノイズ増幅を抑えるため 2.5→1.5)。新しい選択では FormGainFor が塗り先に応じて弱める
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
        internal static void SolidifyAchromaInterior(float* strength, int w, int h, float achromaWeight,
            in SelectionCache.PostBox scan, CancellationToken ct = default, PaintPixels mix = default, bool shares = false) {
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
                RowLoop.For(my0, my1 + 1, po, y => {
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
                // ぼけた縁の途中かを確かめる弱い画素だけは、全部の行を見終えてから書く。IsEdgeShare は近くの強さの下がり方を読むので、
                // 途中で書くと(重みが 1 に届かないと、固めた後も弱いまま残る)、行の処理の順番で結果が変わる。
                using var later = new PaintListBuilder<int>();
                RowLoop.For(ey0, ey1 + 1, po, later.NewChunk, (y, raised) => {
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
                        // 新しい選択では、色移りの升の画素(混色の画素も含む)は選択が決めた最終の値なので固めない。
                        // 1 でない強さは 2 つの色の混ざりの割合なので、ぼけた縁の途中の画素も固めない(shares。旧い選択では偽)。
                        if (!interior || !mix.MayAdjust(i)) {
                            continue;
                        }
                        if (!shares || strengthL[i] >= DecontaminationInteriorThreshold) {
                            strengthL[i] = strengthL[i] + (float)((float)(1f - strengthL[i]) * achromaWeight);
                        } else if (!IsEdgeShare(strengthL, w, h, x, y, 2)) {
                            raised.Add(i);
                        }
                    }
                    return raised;
                }, _ => { });
                PaintList<int> raise = later.Build();
                try {
                    for (int k = 0; k < raise.Count; k++) {
                        int i = raise.Items[k];
                        strengthL[i] = strengthL[i] + (float)((float)(1f - strengthL[i]) * achromaWeight);
                    }
                } finally {
                    raise.Release();
                }
            } finally {
                s_boolPool.Return(m);
            }
        }

        /// <summary>サンプルが無彩な度合い(0..1)。彩度を塗り先へ一律にする重みに使う。</summary>
        private static float ComputeAchromaSampleWeight(Color sample) {
            OkLab.RgbToOklab(sample.r, sample.g, sample.b, out _, out float sa, out float sb);
            return ComputeAchromaSampleWeight(Mathf.Sqrt((float)((float)(sa * sa) + (float)(sb * sb))));
        }

        /// <summary>
        /// 彩度 sC(OkLab)の素材が無彩な度合い(0..1)。再着色の統計の段では、sC に彩度の倍率の分母(基準色の自動補正を
        /// 採ったら素材の代表の彩度)を渡す。この重みは、分母が小さいと彩度の揺れが増幅される(oC/sC)のを止めるためのものなので、
        /// 実際に割る値で決める。クリックした画素の彩度で決めると、白へ抜ける布ではクリックの場所で仕上がりの濃淡が変わる。
        /// </summary>
        private static float ComputeAchromaSampleWeight(float sC) {
            return Mathf.Clamp01((float)(1f - (float)(sC / AchromaSampleC)));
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
            float tC = Mathf.Sqrt((float)((float)(ta * ta) + (float)(tb * tb)));
            float full = Mathf.Max(sampleWeight, ComputeAchromaTargetWeight(tL, tC));
            if (tL <= OkLabMidL) {
                return full;
            }
            float neutral = Mathf.Clamp01((float)(1f - (float)(tC / AchromaNeutralTargetC)));
            return Mathf.Max(sampleWeight, (float)(full * neutral));
        }

        /// <summary>
        /// 新しい選択での、無彩パスの陰影の増幅率。増幅は、白・黒に塗ると元のわずかな陰影が見えなくなるのを補うためのものなので、塗り先が白・黒に
        /// 近い度合いだけ今までどおり掛ける。それ以外の塗り先では、自動調整が導く模様保持(<see cref="ZoneAutoTuner.ValueBlendFor(Color, Color)"/>)を
        /// 掛けた後の強さが、元の絵と同じ(1 倍)になるようにする。つまみをそこから下げると、下げた分だけ陰影が弱まる。上げても元より強くはしない
        /// (強くすると、白い布を濃い色へ塗ったとき、影だけが黒に近くなる)。
        /// </summary>
        internal static float FormGainFor(Color sample, Color target, float valueBlend) {
            OkLab.RgbToOklab(target.r, target.g, target.b, out float tL, out float ta, out float tb);
            float same = (float)(1f / Mathf.Max(valueBlend, ZoneAutoTuner.ValueBlendFor(sample, target)));
            return (float)(same + (float)((float)(AchromaFormGain - same) * ComputeAchromaTargetWeight(tL, Mathf.Sqrt((float)((float)(ta * ta) + (float)(tb * tb))))));
        }

        /// <summary>塗り先が極端な無彩(白・黒)な度合い(0..1)。</summary>
        private static float ComputeAchromaTargetWeight(float tL, float tC) {
            float targetExtremeness = (float)(1f - (float)((float)(4f * tL) * (float)(1f - tL)));
            float targetAchroma = Mathf.Clamp01((float)(1f - (float)(tC / AchromaTargetC)));
            return (float)(targetExtremeness * targetAchroma);
        }

        /// <summary>
        /// 無彩パス/AA フィデリティ用: 「無彩サンプル / 極端無彩ターゲット」の重み(0..1)を sample/target
        /// 色から求める。有彩サンプル×有彩ターゲットで 0。
        /// </summary>
        private static float ComputeAchromaWeight(Color sample, Color target) {
            OkLab.RgbToOklab(sample.r, sample.g, sample.b, out _, out float sa, out float sb);
            OkLab.RgbToOklab(target.r, target.g, target.b, out float tL, out float ta, out float tb);
            float sC = Mathf.Sqrt((float)((float)(sa * sa) + (float)(sb * sb)));
            float tC = Mathf.Sqrt((float)((float)(ta * ta) + (float)(tb * tb)));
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
        /// paint: 新しい選択の色移りの升。升の画素(混色の画素を除く)は、強さの大小に依らず、領域が選ばれていれば強さ 1・いなければ 0 とみなす(強さ 0 =
        /// 除外・範囲外は 0 のまま)。included(null 可)を渡すと、含めた画素も選ばれた扱いにする。判定は <see cref="MarkComponentRow"/>。
        /// refFromCore: 地色の基準を、強さが芯(AnchorStrengthMin 以上)の画素だけで数える(芯が 1 つも無い成分は全画素)。
        /// 塗らずに残した台紙(<see cref="PaintPixels.IsSheet"/>)に載った部品は、まとめて 1 つの成分にする(台紙の画素は基準には数えない)。部品ごとに基準を
        /// 決めると、元が同じ灰色の部品が、部品ごとに違う明るさになる。布に描いた文字や線の輪の中も、まわりの布と同じ成分にする(JoinInsideMarks)。
        /// 地図の値は、基準と、同じ成分の白側の余白(AchromaHeadroomPercentile 参照、AchromaFormOffset 以下)の組の番号(<see cref="ComponentRef"/>)。
        /// 作業配列は <see cref="ComponentMapBytes"/> だけ借りる。
        /// preMap: 含めるマスクを足す前の強さで作った、この関数の地図
        /// (RecolorStatsStage)。渡すと新しく借りず、含めた後の強さでつないだ成分の基準をその地図へ書き直す(戻り値は
        /// preMap)。成分の基準は、成分の中の「含める前から地図に値があった画素」(色で選ばれていた画素)
        /// だけで数える。足した画素は基準を動かさず、つながった先の基準をそのまま使う。そうした画素が 1 つの値しか
        /// 持たない成分(含める前の成分 1 つに足した画素がつながった)は、その値をそのまま配る(先に塗れていた画素の色は
        /// 1 バイトも変わらない)。含める前の成分がいくつもつながった成分は、それらの画素を合わせた基準にそろえる
        /// (別々の基準のまま残すと、足した所との境や、足した所に残った小さな成分が段差・点になる)。含める前の画素が
        /// 無い成分(足した画素だけで成る)は、全画素で数える。
        /// </summary>
        // 返す地図は s_bytePool から借りる(呼び出し側がゾーンの終わりに返す)。preMap を渡したときは借りない。
        private static ushort* BuildComponentMedianLMap(
            Color32* px, float* strength, int w, int h, float thr, in SelectionCache.PostBox scan,
            PaintPixels paint, bool* included, bool refFromCore,
            CancellationToken ct = default,
            ColorPalette palette = null, ushort* preMap = null) {
            var bboxPo = CoreParallelism.Options(ct);
            if (!scan.Has) {
                return null;
            }
            // 対象の画素は scan(ZoneState.Scan)の外に無いので、行も列も scan の中の座標で数える。
            int minX = scan.MinX, minY = scan.MinY;
            int bw = scan.MaxX - minX + 1, bh = scan.MaxY - minY + 1;
            // 成分に数える画素の印(1 画素 1 ビット。scan の 1 行 = words 語)。
            int words = (bw + 63) >> 6;
            ulong* marks = null;
            // ヒストグラムのビン(OkLab L の 255 段)。色の表があれば色ごとに 1 回だけ求め、画素へは番号で
            // 引く(同じ色に同じ変換を当てた値なのでビット単位で同じ)。無ければ数えるときに画素ごとに求める(ComponentRuns.Count)。
            // 意図した変更では両経路を同時に直すこと(色の表あり・なしの出力の一致は scripts/golden/test_palette_parity.py が確かめる)。
            int* pIdx = null; int* binOf = null;
            // 行 run 方式の連結成分ラベリングで使う配列(確保は run 数 R が確定してから)。run そのものは RunLabeler が持つ。
            RunLabels runs = default;
            int* comp = null, order = null;
            int* compStart = null, fillPos = null;
            ushort* refs = null;
            try {
                if (palette != null) {
                    palette.EnsureOklab(bboxPo);
                    pIdx = palette.Index;
                    float* pL = palette.OkL;
                    // 色ごとのビン(色の数の長さ)はプールから借り、下の finally で返す(0.4.0 の 3-12)。
                    int* bins = binOf = s_intPool.Rent(palette.Count);
                    ForEachPaletteChunk(palette.Count, bboxPo, (k0, k1) => {
                        for (int k = k0; k < k1; k++) {
                            bins[k] = Mathf.Clamp((int)(float)(pL[k] * 255f), 0, 255);
                        }
                    });
                    binOf = bins;
                }

                // ───────── 連結成分ラベリング: 行 run + union-find ─────────
                // 旧実装は画素単位の逐次 DFS で、bbox 全画素 × 4 近傍を単スレッドで舐めていた
                // (無彩サンプルのケースでは RegionStats フェーズの支配項)。ここでは
                //   ① 画素の印を行並列で付け、行内の連続区間(run)を印から抽出   ← O(N) 並列
                //   ② 上下に重なる run だけを union-find で結合     ← O(R α), R ≪ N
                //   ③ run 単位の連続アクセスでヒストグラム集計
                // に置き換える。run は「行内の左右連結」そのもの、上下は x 範囲の重なり = 4 近傍の
                // 縦連結そのものなので、成分の分割は DFS と厳密に同一。ラベル番号の付き方だけが
                // 変わるが、出力は「成分ごとの L の P80 をその成分の全画素へ配る」だけで番号に
                // 依存せず、ヒストグラムは整数加算なので集計順にも依存しない = 出力ビット不変。

                // 強さ・原本・帯の表を読むのは、印を付ける 1 回だけ(run の列挙は 2 回回るが、印だけを読む)。
                marks = (ulong*)s_bytePool.Rent(checked(words * bh * (paint.HasSheet ? 2 : 1) * sizeof(ulong)));
                ulong* marksL = marks, onSheet = paint.HasSheet ? marks + (long)words * bh : null;
                RowLoop.For(0, bh, bboxPo, ly =>
                    MarkComponentRow(px, strength, thr, paint, included, (ly + minY) * w + minX, bw, marksL + (long)ly * words, onSheet == null ? null : onSheet + (long)ly * words));

                // run = 行の中で印が並ぶ区間(手順は RunLabeler)。
                runs = RunLabeler.Label(bh, (ly, rx0, rx1) => {
                    ulong* row = marksL + (long)ly * words;
                    int n = 0;
                    for (int s0 = NextMark(row, words, 0, 0UL); s0 < bw;) {
                        int end = NextMark(row, words, s0, ulong.MaxValue);
                        if (rx0 != null) { rx0[n] = s0; rx1[n] = end - 1; }
                        n++;
                        s0 = NextMark(row, words, end, 0UL);
                    }
                    return n;
                }, bboxPo, ct, withRows: true);
                int R = runs.Count;
                if (R == 0) {
                    return null;   // マッチ皆無
                }
                int[] rowOff = runs.RowStart;
                int* runX0 = runs.X0, runX1 = runs.X1, runY = runs.Y;

                // 成分番号。番号の付き方は出力に影響しない(成分ごとの値を配るだけ)。
                comp = s_intPool.Rent(R);
                int compCount = RunLabeler.NumberComponents(runs, comp);
                if (onSheet != null) {
                    compCount = JoinOnSheet(runs, comp, compCount, onSheet, words);
                }
                compCount = JoinInsideMarks(px, w, h, minX, minY, bw, runs, comp, compCount, marks, words, bboxPo);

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

                refs = (ushort*)s_bytePool.Rent(checked(compCount * sizeof(ushort)));
                int* compStartL = compStart;
                ushort* refsL = refs, preMapL = preMap;
                var counter = new ComponentRuns {
                    Px = px, Strength = strength, Paint = paint, W = w, MinX = minX, MinY = minY,
                    Order = order, X0 = runX0, X1 = runX1, Y = runY, Index = pIdx, BinOf = binOf, Pre = preMap,
                };
                // 1 つの成分が選択の大半を占めることが多く(1 枚の布など)、成分ごとの並列だけでは 1 本に偏る。画素の 1/4 を超える成分
                // (多くて 3 つ)は run の束に分けて数え、整数の個数を足し合わせる(足す順に依らない)。
                long splitOver = counter.Pixels(0, R) / 4;
                RowLoop.For(0, compCount, bboxPo, ComponentCounts.OfThread, (c, counts) => {
                    if (counter.Pixels(compStartL[c], compStartL[c + 1]) <= splitOver) {
                        counts.Clear();
                        // 書き直し(preMap あり)のときは、成分の中の含める前から地図に値があった画素だけで数え、その値が
                        // 1 つだけかも見る。そういう画素が無い成分(足した画素だけで成る)は、全画素で数える。
                        if (preMapL != null) {
                            counter.Count(compStartL[c], compStartL[c + 1], true, counts);
                            if (counts.Total == 0) {
                                counter.Count(compStartL[c], compStartL[c + 1], true, counts, all: true);
                            }
                        }
                        if (counts.Total == 0) {
                            counter.Count(compStartL[c], compStartL[c + 1], false, counts);
                        }
                        if (counts.Total == 0) {
                            counter.Count(compStartL[c], compStartL[c + 1], false, counts, all: true);
                        }
                        refsL[c] = counts.Reference(refFromCore);
                    }
                    return counts;
                }, _ => { });
                for (int c = 0; c < compCount; c++) {
                    if (counter.Pixels(compStartL[c], compStartL[c + 1]) > splitOver) {
                        var counts = new ComponentCounts();
                        if (preMapL != null) {
                            counter.CountParallel(compStartL[c], compStartL[c + 1], true, counts, bboxPo);
                            if (counts.Total == 0) {
                                counter.CountParallel(compStartL[c], compStartL[c + 1], true, counts, bboxPo, all: true);
                            }
                        }
                        if (counts.Total == 0) {
                            counter.CountParallel(compStartL[c], compStartL[c + 1], false, counts, bboxPo);
                        }
                        if (counts.Total == 0) {
                            counter.CountParallel(compStartL[c], compStartL[c + 1], false, counts, bboxPo, all: true);
                        }
                        refsL[c] = counts.Reference(refFromCore);
                    }
                }

                // 成分 → 代表 L の配り直し。行ごとに書き込み先が独立なので並列化しても同一結果。
                // run の外は ComponentRef.None(借りた配列は前の中身が残るので、必ず書く)。
                // 各画素を 1 回だけ書く: 行ごとに「run の間は印・run は値」を左から順に埋める(run は行の中で左から
                // 重ならずに並ぶ)。scan の外の行は印だけ。以前は全域を印で埋めてから run をもう 1 回書いていた
                // (書く値は同じなので出力は変わらない)。
                if (preMapL != null) {
                    // 書き直し: run の画素だけに書く。run の外は含める前も地図の外(含める前に値があった画素は、強さが
                    // 下がらないので run の中にある)なので、印のまま触らない。
                    RowLoop.For(0, bh, bboxPo, ly => {
                        long rowBase = (long)(ly + minY) * w + minX;
                        for (int k = rowOff[ly]; k < rowOff[ly + 1]; k++) {
                            FillRefs(preMapL + rowBase, runX0[k], runX1[k] + 1, refsL[comp[k]]);
                        }
                    });
                    return preMapL;
                }
                ushort* map = (ushort*)s_bytePool.Rent(ComponentMapBytes(w, h));
                // 呼び出し側へ渡す前に抜けたら(キャンセル)、借りた地図はここで返す。
                try {
                    var mapL = map;
                    RowLoop.For(0, h, bboxPo, y => {
                        ushort* row = mapL + (long)y * w;
                        int x = 0;
                        int ly = y - minY;
                        if (ly >= 0 && ly < bh) {
                            for (int k = rowOff[ly]; k < rowOff[ly + 1]; k++) {
                                int x0 = minX + runX0[k];
                                int x1 = minX + runX1[k];
                                FillRefs(row, x, x0, ComponentRef.None);
                                FillRefs(row, x0, x1 + 1, refsL[comp[k]]);
                                x = x1 + 1;
                            }
                        }
                        FillRefs(row, x, w, ComponentRef.None);
                    });
                } catch {
                    s_bytePool.Return((byte*)map);
                    throw;
                }
                return map;
            } finally {
                if (refs != null) {
                    s_bytePool.Return((byte*)refs);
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
                if (marks != null) {
                    s_bytePool.Return((byte*)marks);
                }
                if (binOf != null) {
                    s_intPool.Return(binOf);
                }
            }
        }

        // 地図の 1 行の [x0, x1) を、同じ番号で埋める。
        private static void FillRefs(ushort* row, int x0, int x1, ushort value) => new Span<ushort>(row + x0, x1 - x0).Fill(value);

        // 成分の地図の大きさ。控えに畳むとき(StageMemo.RegRef)は 2 画素を 1 語として読むので、幅が奇数なら 1 行を 1 画素ぶん長く数える。
        private static int ComponentMapBytes(int w, int h) => checked(ComponentMapWords(w) * h * sizeof(uint));

        private static int ComponentMapWords(int w) => (w + 1) / 2;

        // 1 行(先頭の画素が row、幅 bw)の、成分に数える画素に印を付ける。
        // 色移りの升の画素は、領域が選ばれているか(included を渡したら、含めた画素も)だけで決める。それ以外は強さが thr を超える画素。
        // どちらも強さ 0 と、不透明でない画素は数えない。書くのは自分の行の語だけなので、行を回す順・本数に依らない。
        // 塗らずに残した台紙は、塗らないが数える(部品どうしをつなぐ)。onSheet には、そのうち台紙の画素の印を書く(台紙の無い絵では null)。
        private static void MarkComponentRow(Color32* px, float* strength, float thr, in PaintPixels paint, bool* included, int row, int bw,
            ulong* marks, ulong* onSheet) {
            bool hasTint = paint.Active, hasSheet = onSheet != null;
            for (int x0 = 0; x0 < bw; x0 += 64) {
                int end = Math.Min(bw, x0 + 64);
                ulong bits = 0, sheetBits = 0;
                for (int lx = x0; lx < end; lx++) {
                    int i = row + lx;
                    float s = strength[i];
                    bool sheet = hasSheet && paint.IsLeft(i, s);
                    if ((!(s > 0f) && !sheet) || px[i].a < OpaqueAlphaMin) {
                        continue;
                    }
                    bool on = sheet || (hasTint && paint.IsPlainTint(i) ? paint.SelectedAt(i) || (included != null && included[i]) : s > thr);
                    if (on) {
                        bits |= 1UL << (lx - x0);
                        sheetBits |= sheet ? 1UL << (lx - x0) : 0;
                    }
                }
                marks[x0 >> 6] = bits;
                if (hasSheet) {
                    onSheet[x0 >> 6] = sheetBits;
                }
            }
        }

        // 台紙の画素(印 onSheet。1 行 = words 語)のある成分を、まとめて 1 つ(番号 0)にし、残りを 1 から詰める。comp は run ごとの成分の番号で、書き換える。戻り値は成分の数。
        private static int JoinOnSheet(in RunLabels runs, int* comp, int compCount, ulong* onSheet, int words) {
            int* to = s_intPool.Rent(compCount);
            try {
                new Span<int>(to, compCount).Fill(1);
                bool any = false;
                for (int r = 0; r < runs.Count; r++) {
                    if (to[comp[r]] != 0 && NextMark(onSheet + (long)runs.Y[r] * words, words, runs.X0[r], 0UL) <= runs.X1[r]) {
                        to[comp[r]] = 0;
                        any = true;
                    }
                }
                if (!any) {
                    return compCount;
                }
                int count = 1;
                for (int c = 0; c < compCount; c++) {
                    to[c] = to[c] == 0 ? 0 : count++;
                }
                for (int r = 0; r < runs.Count; r++) {
                    comp[r] = to[comp[r]];
                }
                return count;
            } finally {
                s_intPool.Return(to);
            }
        }

        // 印の 1 行(words 語)で、x 以上の最初の「印のある」位置。flip に全ビット 1 を渡すと「印の無い」位置。無ければ words * 64。
        private static int NextMark(ulong* row, int words, int x, ulong flip) {
            int k = x >> 6;
            if (k >= words) {
                return words * 64;
            }
            ulong bits = (row[k] ^ flip) & (ulong.MaxValue << (x & 63));
            while (bits == 0) {
                if (++k >= words) {
                    return words * 64;
                }
                bits = row[k] ^ flip;
            }
            return k * 64 + Bits.PopCount((bits - 1) & ~bits);   // 最も下のビットの番号
        }

        /// <summary>
        /// 1 つの成分の画素の、明るさ(OkLab L の 255 段)ごとの個数。整数の個数だけなので、run を分けて数えて <see cref="Add"/> で
        /// 合わせても、分け方・合わせる順に依らない。並列の仕事ごとに 1 つ持って使い回す。
        /// </summary>
        private sealed class ComponentCounts {
            // 1 画素はどれか 1 つにだけ数える(3 つの分布へ別々に足すより軽い): 強さが芯(AnchorStrengthMin 以上)・芯でない色移りの升の画素・残り。
            public readonly int[] Core = new int[256], Band = new int[256], Rest = new int[256];
            // 含める前の地図の値(ComponentRuns.Count の preOnly)。まだ見ていなければ ComponentRef.None。値が 2 種類以上あれば Uniform が偽。
            public ushort First;
            public bool Uniform = true;
            public int Total;

            [ThreadStatic] private static ComponentCounts t_ofThread;

            /// <summary>並列のループの、いまのスレッドの空の 1 つ(スレッドが持ち続けて使い回す。同じスレッドで同時に 2 つは使えない)。</summary>
            public static ComponentCounts OfThread() {
                ComponentCounts own = t_ofThread ??= new ComponentCounts();
                own.Clear();
                return own;
            }

            public void Clear() {
                Array.Clear(Core, 0, Core.Length);
                Array.Clear(Band, 0, Band.Length);
                Array.Clear(Rest, 0, Rest.Length);
                First = ComponentRef.None;
                Uniform = true;
                Total = 0;
            }

            /// <summary>同じ成分の別の run を数えた結果を足す。</summary>
            public void Add(ComponentCounts other) {
                for (int b = 0; b < Core.Length; b++) {
                    Core[b] += other.Core[b];
                    Band[b] += other.Band[b];
                    Rest[b] += other.Rest[b];
                }
                Total += other.Total;
                if (other.First == ComponentRef.None) {
                    return;
                }
                if (First == ComponentRef.None) {
                    First = other.First;
                    Uniform = other.Uniform;
                } else {
                    Uniform &= other.Uniform && other.First == First;
                }
            }

            /// <summary>成分の地色の基準と白側の余白の組(<see cref="ComponentRef"/>)を求める。個数の並びは累計に書き換わるので、続けて数えるなら <see cref="Clear"/> する。</summary>
            public ushort Reference(bool refFromCore) {
                if (First != ComponentRef.None && Uniform) {
                    // 含める前の成分 1 つに足した画素がつながった成分: 含める前の値をそのまま配る。数え直すと、含めて
                    // 強さ 1 になった画素がコアに入り、白側の余白がわずかに変わる。
                    return First;
                }
                int[] core = Core, coreAndBand = Band, all = Rest;
                int coreSize = 0, coreAndBandSize = 0;
                for (int b = 0; b < core.Length; b++) {
                    coreAndBand[b] += core[b];
                    all[b] += coreAndBand[b];
                    coreSize += core[b];
                    coreAndBandSize += coreAndBand[b];
                }
                // 地色の基準。refFromCore なら芯の画素だけで数える(芯が 1 つも無い成分は全画素)。
                int mid = refFromCore && coreSize > 0
                    ? Histogram.BinAtPercentile(core, coreSize, AchromaRefPercentile)
                    : Histogram.BinAtPercentile(all, Total, AchromaRefPercentile);
                // 明部の幅はコアマッチ(strength≥AnchorStrengthMin。色移りの升で選ばれた画素は強さ 1 とみなすので入る)の画素だけで
                // 測る。AA 縁は素材と隣の色の混色で、隣が明るいと芯より明るい画素が並ぶが、それは陰影ではない(アンカー推定と
                // 同じ除外)。コアが無い成分(全体が淡い縁など)は全画素で測る。
                int high = coreAndBandSize > 0
                    ? Histogram.BinAtPercentile(coreAndBand, coreAndBandSize, AchromaHeadroomPercentile)
                    : Histogram.BinAtPercentile(all, Total, AchromaHeadroomPercentile);
                return ComponentRef.Of(mid, high);
            }
        }

        /// <summary>成分ごとに並べた run と、その画素から読む表。作った後は書き換えない(並列に読んでよい)。</summary>
        private sealed class ComponentRuns {
            public Color32* Px;
            public float* Strength;
            public PaintPixels Paint;
            public int W, MinX, MinY;          // 画像の幅と、run の座標の原点
            public int* Order, X0, X1, Y;      // 成分の順に並べた run の番号と、run の左端・右端(含む)・行
            public int* Index, BinOf;          // 画素 → 色の番号 → ビン(色の表が無ければ BinOf が null)
            public ushort* Pre;                // 含める前の地図(preOnly のときだけ読む)

            /// <summary>並びの [from, to) の run の画素数。</summary>
            public long Pixels(int from, int to) {
                long n = 0;
                for (int q = from; q < to; q++) {
                    n += X1[Order[q]] - X0[Order[q]] + 1;
                }
                return n;
            }

            /// <summary>
            /// 並びの [from, to) の run の画素を into へ数え足す。preOnly なら、含める前から地図に値があった画素だけ。
            /// 選んだ素材と同じ色の余白(<see cref="PaintPixels.IsUncounted"/>)と、塗らずに残した台紙は、all でなければ数えない(余白だけの成分は、呼ぶ側が all で数え直す)。
            /// 台紙は、preOnly なら all でも数えない(台紙に載っているのが、足した部品だけの成分は、足した部品の画素で数える)。
            /// </summary>
            public void Count(int from, int to, bool preOnly, ComponentCounts into, bool all = false) {
                Color32* px = Px;
                float* strength = Strength;
                int* index = Index, binOf = BinOf;
                PaintPixels paint = Paint;
                bool hasTint = paint.Active, skip = paint.HasUncounted && !all, skipSheet = paint.HasSheet && (!all || preOnly);
                int total = 0;
                fixed (int* core = into.Core, inBand = into.Band, rest = into.Rest) {
                    for (int q = from; q < to; q++) {
                        int r = Order[q];
                        int row = (Y[r] + MinY) * W + MinX;
                        int end = row + X1[r];
                        for (int i = row + X0[r]; i <= end; i++) {
                            if ((skip && paint.IsUncounted(i)) || (skipSheet && paint.IsLeft(i, strength[i]))) {
                                continue;
                            }
                            if (preOnly) {
                                ushort pre = Pre[i];
                                if (pre == ComponentRef.None) {
                                    continue;
                                }
                                if (into.First == ComponentRef.None) {
                                    into.First = pre;
                                } else if (pre != into.First) {
                                    into.Uniform = false;
                                }
                            }
                            int bin;
                            if (binOf != null) {
                                bin = binOf[index[i]];
                            } else {
                                OkLab.RgbToOklab(px[i].r, px[i].g, px[i].b, out float L, out _, out _);
                                bin = Mathf.Clamp((int)(float)(L * 255f), 0, 255);
                            }
                            if (strength[i] >= AnchorStrengthMin) {
                                core[bin]++;
                            } else if (hasTint && paint.IsPlainTint(i)) {
                                inBand[bin]++;
                            } else {
                                rest[bin]++;
                            }
                            total++;
                        }
                    }
                }
                into.Total += total;
            }

            /// <summary><see cref="Count"/> を run の束に分けて並列に回す(1 つの成分が画像の大半を占めるとき)。</summary>
            public void CountParallel(int from, int to, bool preOnly, ComponentCounts into, ParallelOptions po, bool all = false) {
                // 1 つの成分の run は行の順に並んでいて数も多い(絵の細かさによる)ので、まとめて渡して数える。
                int step = Math.Max(1, (to - from) / 512);
                RowLoop.For(0, (to - from + step - 1) / step, po, ComponentCounts.OfThread, (k, local) => {
                    int q0 = from + k * step;
                    Count(q0, Math.Min(to, q0 + step), preOnly, local, all);
                    return local;
                }, local => {
                    lock (into) {
                        into.Add(local);
                    }
                });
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
            PaintPixels mix = default) {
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
                            if (mix.IsUncounted(i)) {
                                continue;   // 選んだ素材と同じ色の余白
                            }
                            if (mix.Active && mix.IsPlainTint(i)) {
                                // 色移りの升は、強さに依らず領域が選ばれているかだけで決める(強さ 0 = 除外・範囲外は数えない)。
                                if (!(strength[i] > 0f) || !mix.SelectedAt(i) || px[i].a < OpaqueAlphaMin) {
                                    continue;
                                }
                            } else {
                                if (strength[i] < passThr || px[i].a < OpaqueAlphaMin) {
                                    continue;
                                }
                            }
                            float L;
                            if (pIdx != null) {
                                L = pL[pIdx[i]];
                            } else {
                                OkLab.RgbToOklab(px[i].r, px[i].g, px[i].b, out L, out _, out _);
                            }
                            localHist[Mathf.Clamp((int)(float)(L * 255f), 0, 255)]++;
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
