// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 1 回の処理(ProcessPixelsArrayCore)の、ゾーンをまたいで変わらない入力と置き場。パイプラインを
        /// 「選択 → マスクの契約 → 再着色の段」の呼び出しに分けたので、段へはこれを渡す(0.4.0 の計画の 3-7a)。
        /// 指す先(画素・作業配列・色の表)は ProcessPixelsArrayCore が持っている間だけ生きている。
        /// 計測の時刻(<see cref="Tp"/>)は段の中で進めるので、呼ぶ側は呼ぶ前に入れ、戻ってから読み直す。
        /// </summary>
        private sealed class RunContext {
            public int W, H, Len;
            // 入力の控え(処理中は読むだけ)。
            public Color32* Original;
            // 出力(呼び出し側の画素。入力と同じ中身で渡され、段がその場で書き換える)。
            public Color32* Pixels;
            public ParallelOptions Po;
            public CancellationToken Ct;
            // 色の表(無ければ null)と画素ごとの HSV。
            public ColorPalette Palette;
            public PixelHsv Hsv;
            public float* PixH, PixS, PixV;
            public int* PixIdx;
            // 共通の除外マスク(持ち主は MaskSnapshot)と、作業座標 → マスクの画素の対応(マスクが無ければ null)。
            public NativeBitMask CommonMask;
            public ulong* CommonBits;
            public int MaskW, MaskH;
            public int[] MaskColOf, MaskRowBase;
            // 布の場所(持ち主は MaskSnapshot。メッシュが分からなければ IsKnown が偽)。
            public ClothArea Cloth;
            // 全体設定(RecolorSettings を展開したもの)。
            public float EdgeFeather, RelaxedSatMin;
            public int AntiAliasCleanup, HoleFillPasses, HoleFillMinNeighbors;
            public bool UseDecontamination;
            public int DecontaminationRadius;
            // ゾーンをまたいで使い回す作業配列。
            public RunBuffers Buf;
            public IDebugCapture Debug;
            public SelectionCache SelectionCache;
            // 新しい選択(T5)の領域と素材の地図(使うときに作り、処理の終わりに手放す。RunMaterialSelection)。
            public MaterialScene Materials;
            // 操作中の処理が、元の解像度で選んだゾーンの領域ごとの印を引くための、元の解像度の地図(PaintPixelsOf。持ち方は Materials と同じ)。
            public MaterialScene FullMaterials;
            // 段の控え(StageMemo)の鍵の 1 つ: 処理を終えた上のゾーンの控えの番号(上から順。添えない控えは 0)。
            // 上のゾーンの占有率(Claimed)が控えの判定に入るので、上が同じ控えのときだけ下の控えを使う。
            public List<long> MemoChain = new List<long>();
            // 上に添えない控えのゾーンがあった(上の判定が前の手と同じか分からないので、下のゾーンは控えを使わず添えない)。
            public bool MemoChainBroken;
            // 計測(値・分岐は変えない)。
            public long[] PhaseTicks;
            public ZonePerfEntry[] PerfZones;   // ゾーンごとの時間(PerfCount 個まで書いた)
            public int PerfCount;
            public SubPhaseClock Sub;
            public long Tp;
            // 選択だけを回すときの書き先(SimulateSelection)。null = ふつうの処理。あれば、ゾーンの処理はマスクの
            // 契約の後で強度をここへ書いて止まり、再着色の段は走らない。
            public SelectionSink SelectionOnly;
            // 操作中(縮小した画像の)処理で、選択を元の解像度で決めるための入力(ProxyFromFull)。null = その画像の解像度で決める。
            public ProxyFromFull FullSource;
            // 操作中(縮小した画像の)処理で、再着色の統計を数える色(平均していない色。PointSampleInto。長さ Len)。null = Original で数える。
            public Color32* StatsPixels;
        }

        /// <summary>
        /// 選択だけを回したときの書き先(<see cref="SimulateSelection"/>)。どちらも null 可、長さは Len。
        /// 指す先の持ち主は呼び出し側。
        /// </summary>
        private sealed class SelectionSink {
            public bool* Selected;     // 強度 > RecolorMinStrength(再着色のループが塗る画素)
            public float* Strength;    // マスクの契約を掛けた後の強度
            // どの照合で選ぶか(SimulateSelection の match)。選択キャッシュの鍵に入る(RunSelection)。
            public SelectionMatch Match;
            // 操作中の縮小の写し(RunMaterialSelectionFromFull)が、元の解像度の選択の途中へ差し込む口。null = 差し込まない。
            public FullSelectionProbe Probe;

            /// <summary>
            /// マスクの契約の後の強度を書く。後段が読むのは範囲 scan の中だけ(<see cref="ZoneState.Scan"/>)なので、
            /// その外は 0 として書く(ぼかしの書き先は範囲の外を書かない)。行ごとに自分の行だけを書く。
            /// 操作中の縮小の写しが差し込む口があれば、写さずにそのまま縮める(範囲の外の強さは 0 のまま)。
            /// </summary>
            public void Write(float* strength, int w, int h, in SelectionCache.PostBox scan, ParallelOptions po) {
                if (Probe != null) {
                    BoxDownsampleStrength(strength, w, h, Probe.Into, Probe.W, Probe.H, po);
                    return;
                }
                bool* sel = Selected;
                float* outS = Strength;
                bool has = scan.Has;
                int x0 = scan.MinX, x1 = scan.MaxX, y0 = scan.MinY, y1 = scan.MaxY;
                Parallel.For(0, h, po, y => {
                    int rowOff = y * w;
                    bool rowIn = has && y >= y0 && y <= y1;
                    for (int x = 0; x < w; x++) {
                        int i = rowOff + x;
                        float s = rowIn && x >= x0 && x <= x1 ? strength[i] : 0f;
                        if (sel != null) {
                            sel[i] = s > RecolorMinStrength;
                        }
                        if (outS != null) {
                            outS[i] = s;
                        }
                    }
                });
            }
        }

        /// <summary>
        /// 操作中の縮小の写し(<see cref="RunMaterialSelectionFromFull"/>)が、元の解像度の選択(<see cref="SimulateSelection"/>)の
        /// 途中へ差し込む口。縮小後の強さの書き先と、その控え(縮小用の選択キャッシュの項目)を持つ。
        /// 元の解像度の選択は、控えがあれば取り出してそこで止まり(<see cref="TryServe"/>・<see cref="TryServeDecided"/>)、無ければ
        /// 強さを行ごとに求めながら縮めるか(<see cref="MaterialStrengthRows.ShrinkInto"/>)、強さの配列を作ってから縮める(<see cref="SelectionSink.Write"/>)。
        ///
        /// 控えの鍵は「地図の番号(<see cref="MaterialScene.Id"/>。原本ごとに別) + 元の解像度の選択の鍵(許容範囲を含む) + 縮小側の選択の鍵
        /// (許容範囲を除く)」。縮小前の強さを決めるのは、原本・元の解像度の選択の鍵・除外マスクの 3 つで、除外マスクは取り出しが中身を比べる。
        /// 含めるマスクは鍵に入らないので、あるゾーンは控えない(Cache が null)。縮小の寸法は項目の寸法が見る。
        /// </summary>
        private sealed class FullSelectionProbe {
            /// <summary>縮小後の強さの書き先(W × H)。</summary>
            public float* Into;
            public int W, H;
            /// <summary>縮小用の選択キャッシュ(null = 控えない)と、その項目の鍵の材料。</summary>
            public SelectionCache Cache;
            public string ZoneId, KeyTail;
            public NativeBitMask CommonMask, ZoneMask;
            public SelectionCache.MaskReuseCheck ExclusionUnchanged;

            /// <summary>控えから取り出した(Into・Box・EntryId が揃っている)。</summary>
            public bool Served;
            public SelectionCache.PostBox Box;
            public long EntryId;
            /// <summary>この手の控えの鍵と、選択を決めた材料(決めていなければ null)。</summary>
            public string Key;
            public SelectionCache.DecisionNote Note;
            /// <summary>選択が決めた領域ごとの印(PaintKnown が偽なら、まだ分からない。Paint の null は「印が無い」)。</summary>
            public MaterialMap.RegionPaint Paint;
            public bool PaintKnown;

            /// <summary>地図 scene・元の解像度の選択の鍵 fullKey の強さを控えていれば取り出す。</summary>
            public bool TryServe(MaterialScene scene, string fullKey) {
                if (Cache == null) {
                    return false;
                }
                // 先頭の "ff|" で、縮小した画像で選ぶ道の鍵(BuildSelectionKey は数字で始まる)と取り違えない。
                Key = "ff|" + scene.Id + "|" + fullKey + "|" + KeyTail;
                if (!TryCopy()) {
                    return false;
                }
                KnowPaint(scene, Cache.DecisionOf(ZoneId, EntryId));
                return true;
            }

            /// <summary>取り出した選択を決めた材料 decision の領域ごとの印を使う(領域の選択からやり直さない)。</summary>
            public void KnowPaint(MaterialScene scene, SelectionCache.DecisionNote decision) {
                if (!PaintKnown) {
                    PaintKnown = scene.PaintOf(decision, out Paint);
                }
            }

            /// <summary>前の手と同じ材料 note から決めた選択なら、控えの鍵を付け替えて取り出す(<see cref="SelectionCache.TryRekey"/>)。</summary>
            public bool TryServeDecided(SelectionCache.DecisionNote note, CancellationToken ct) {
                Note = note;
                return Cache != null && Cache.TryRekey(ZoneId, Key, note, W, H, ct) && TryCopy();
            }

            private bool TryCopy() {
                Served = Cache.TryCopy(ZoneId, Key, W, H, Into, CommonMask, ZoneMask, ExclusionUnchanged, out Box, out EntryId);
                return Served;
            }
        }

        /// <summary>
        /// 1 回の処理で、ゾーンをまたいで持ち続ける作業配列の持ち主(0.4.0 の計画の 3-7b)。占有率(か、その印)だけで、
        /// 最初に借りて 0 で埋める。上のゾーンが書いた値を下のゾーンが読むので、ゾーンをまたぐ。
        /// 処理の終わり(例外・取り消しのときも)に <see cref="ReturnAll"/> が返す。
        /// ほかの作業配列(除外フラグ・混色帯の被覆率・デコンタミの 2 つ)はゾーンごと(<see cref="ZoneBuffers"/>)。
        /// </summary>
        private sealed class RunBuffers {
            // 占有率: 優先度の高い(リスト上位の)ゾーンが書き込んだカバレッジをピクセル単位で累積する。
            // ゾーンが 1 つのときは借りない(null)。上位のゾーンが無いので読む値はいつも 0 で、同じゾーンの後の段
            // (無彩のフチ消し)が見るのは「占有が 0.001 を超えたか」だけなので、それを ClaimedFlag に持つ
            // (4096² で 64MB → 16MB。2026-11-08)。フチ消しが走らないと分かっているゾーン(AchromaFringeMayRun が偽)では
            // それも借りない(null。合成の段は書かず、2026-11-14〜)。
            public float* Claimed;
            public bool* ClaimedFlag;

            public void ReturnAll() {
                if (Claimed != null) {
                    s_floatPool.Return(Claimed);
                }
                if (ClaimedFlag != null) {
                    s_boolPool.Return(ClaimedFlag);
                }
                ClaimedFlag = null;
                Claimed = null;
            }
        }

        /// <summary>
        /// 1 つのゾーンの処理で借りる作業配列の持ち主。段が借りたら入れ、途中で返したら null に戻す。ゾーンの終わり
        /// (例外・取り消しのときも)に <see cref="ReturnAll"/> が残っているものを返す。
        /// </summary>
        private sealed class ZoneBuffers {
            public float* Strength;        // 選択の強度(選択が借り、ぼかしで差し替わることがある)
            public float* HighlightPot;    // ハイライトの伝播の候補(選択の中で返す)
            public bool* MatchConf;        // 連結成分のコアの判定 = 照合の確信度 > 0(選択の中で返す。値は「> 0 か」しか読まないので 1 画素 1 バイト)
            // 色ごとの緩和マッチの値(色の数の長さ。色の表があるゾーンの穴埋め・境界回復が読み、選択の中で返す)。
            // PalFill は穴埋めの許可用で、許容範囲に余白があるときだけ別に借りる(無ければ PalRelaxed を読む)。
            public float* PalRelaxed;
            public float* PalFill;
            public bool* IncludedPx;       // 含めるマスクをテクスチャ解像度へ展開したもの(除外優先を焼き込み済み)
            public ushort* RegRefs;        // 成分の地図(再着色の統計がプールから借りたとき。ComponentRef の番号)
            public Color32* PalRecolored;  // 合成の段の色ごとの再着色の表(色の数の長さ。使うゾーンだけ)
            // デコンタミで AA 縁とした画素と、デコンタミ・混色帯で塗る色(設定が有効なとき。デコンタミの段が借りる)。
            // どちらもゾーンの中で書いてから読むので、ゾーンの終わりに返す(2026-11-08 まで 1 回の処理の初めに借りて
            // 最後まで持っていたので、次のゾーンの選択の間も 4096² で 80MB 寝ていた)。
            public bool* DecontamAaMask;
            public Color32* DecontamPixels;
            // 除外マスクの画素の位置。デコンタミ・混色帯・無彩のフチ消しのうち、最初に要る段が借り、どの段も自分の読む範囲を
            // 埋めてから読む(ゼロ初期化されない。前の段が埋めた所が残っていても壊れない作り)。除外マスクが無ければ借りない。
            public bool* MaskExcluded;
            // 新しい選択の、領域ごとの印(選択が決めたもの。PaintKnown が偽なら、後の段が、選択キャッシュの項目が覚えている材料 Kept から取り出すか、
            // 決め直す)。
            public MaterialMap.RegionPaint Paint;
            public bool PaintKnown;
            public SelectionCache.DecisionNote Kept;
            // 強さが元の解像度の選択から来た(RunMaterialSelectionFromFull)。縮めた 1 画素の中で塗る画素が占める割合なので、1 に固める段は掛けない。領域ごとの印も元の解像度の地図から引き、縮小の画素への写し
            // (SampledPaint)を段の控えに持つ(PaintPixelsOf)。Paint・PaintKnown は元の解像度の領域の物を指す。
            public bool PaintFromFull;
            // 混色帯の被覆率(AnalyzeMixtureBand が書き、淡い地の段が読む。混色帯モードのゾーンだけ)。解析が終わったら返す。後の段は並びの方(StageMemo.Mix)を読む。
            // この 2 つも、ゾーンの中で書いてから読み、ゾーンの後に読む所は無い。2026-11-13 まで 1 回の処理の終わりまで
            // 持っていたので、続くゾーンの選択の間も寝ていた(4K で最大 80MB・8K で最大 320MB)。
            public float* MixAlpha;
            // 追跡があるときだけ: 画素の強さを決めた式(MaterialTrace.PixelRule)。選択が借りて、記録を渡したら返す。
            public byte* PixelRule;

            public bool* MaskExcludedOrRent(int len) =>
                MaskExcluded != null ? MaskExcluded : (MaskExcluded = s_boolPool.Rent(len));

            public float* MixAlphaOrRent(int len) =>
                MixAlpha != null ? MixAlpha : (MixAlpha = s_floatPool.Rent(len));

            public void ReturnMixAlpha() {
                s_floatPool.Return(MixAlpha);
                MixAlpha = null;
            }

            public void ReturnPixelRule() {
                s_bytePool.Return(PixelRule);
                PixelRule = null;
            }

            public void ReturnAll() {
                if (PixelRule != null) {
                    ReturnPixelRule();
                }
                if (MaskExcluded != null) {
                    s_boolPool.Return(MaskExcluded);
                }
                if (MixAlpha != null) {
                    s_floatPool.Return(MixAlpha);
                }
                if (RegRefs != null) {
                    s_bytePool.Return((byte*)RegRefs);
                }
                if (HighlightPot != null) {
                    s_floatPool.Return(HighlightPot);
                }
                if (PalFill != null) {
                    s_floatPool.Return(PalFill);
                }
                if (PalRelaxed != null) {
                    s_floatPool.Return(PalRelaxed);
                }
                if (Strength != null) {
                    s_floatPool.Return(Strength);
                }
                if (MatchConf != null) {
                    s_boolPool.Return(MatchConf);
                }
                if (IncludedPx != null) {
                    s_boolPool.Return(IncludedPx);
                }
                if (PalRecolored != null) {
                    s_color32Pool.Return(PalRecolored);
                }
                if (DecontamPixels != null) {
                    s_color32Pool.Return(DecontamPixels);
                }
                if (DecontamAaMask != null) {
                    s_boolPool.Return(DecontamAaMask);
                }
                RegRefs = null;
                HighlightPot = Strength = PalFill = PalRelaxed = null;
                IncludedPx = DecontamAaMask = MatchConf = MaskExcluded = null;
                MixAlpha = null;
                PalRecolored = DecontamPixels = null;
            }
        }

        /// <summary>
        /// 1 つのゾーンの処理で、再着色の段から段へ渡す値(0.4.0 の計画の 3-7b)。ゾーンの入力と選択の出力を入れてから
        /// 段を順に呼び、各段は自分の出力をここへ書く。指す先(強度・含めるマスク)の持ち主は <see cref="ZoneBuffers"/>。
        /// </summary>
        private sealed class ZoneState {
            public ColorZone Zone;
            public ZoneBuffers Buffers;          // このゾーンで借りた作業配列の持ち主
            public ulong* ZoneMask;             // ゾーン別の除外マスクの語(無ければ null。持ち主は MaskSnapshot)
            public bool MixMode;                // 混色帯モード(IsMixtureBandZone)
            public bool MaterialSelected;       // 選択が新しい選択(RunMaterialSelection)か
            // 新しい選択のゾーンが選ぶ素材の色(素材の地図の地色。MaterialColorOf)。縁の段(混色帯モードかの判定・混色の解析・
            // 縁の色抜きと無彩のフチ消しの前景)が「素材の色」に使う。スポイト色(利用者がクリックした色。再着色の基準)とは別に持つ。
            // 旧の選択ではスポイト色。
            public Color MaterialColor;
            public float SampS;                 // サンプル色の彩度(再着色の統計と分岐の記録が読む)
            public bool* IncludedPx;            // 含めるマスクをテクスチャ解像度へ展開したもの(無ければ null)
            public SelectionCache.PostBox IncludedBox;   // 含めるマスクの画素の外接矩形(ApplyInclude が読む)
            // 選択の出力(除外を掛け直した強度と、後段が走査する範囲)。含めるマスクは、含める前の強さを読む段の後に
            // ApplyInclude が強度 1 で足す(RecolorStatsStage の中)。
            public float* Strength;
            public SelectionCache.PostBox Box;
            // マスクの契約の後に、強度が 0 でない画素がありうる範囲 = Box ∪ 含めるマスクの画素の外接矩形。
            // 選択が返した時点では Box の外の強度は 0 で、契約はその外に、含めるマスクの画素(強度 1)だけを足す。後の段は
            // 強度を「すでに 0 でない画素」でしか上げないので、ゾーンの終わりまで成り立つ。画像全体から強度を拾い直す走査
            // (無彩の固め・成分の地図・再着色の範囲)を、この中に限るのに使う。Box だけに限ると、離れた所の含める画素を落とす。
            public SelectionCache.PostBox Scan;
            // 無彩の固め: 無彩サンプル/極端無彩ターゲットの重み(ComputeAchromaWeight)。
            public float AchromaWeight;
            // デコンタミ: AA 縁とした画素と、そこへ塗る色(設定が無効なら null。指す先は ZoneBuffers)。
            public bool* AaMask;
            public Color32* Decontaminated;
            // 再着色の統計: ゾーン不変の再着色パラメータと、無彩パスの領域 L(全体の中央値と、成分ごとの地図。
            // 地図は無ければ null で、指す先は ZoneBuffers)。
            public RecolorParams Params;
            public float RegLmid;
            public ushort* RegRefs;
            // 混色帯: 再着色する範囲(画素が無ければ RcMaxX < 0)と、画像の大きさの形に直した帯の被覆率(デバッグの記録があるときだけ。無ければ null。指す先は ZoneBuffers)。
            public int RcMinX, RcMinY, RcMaxX, RcMaxY;
            public float* MixAlpha;
            // 段の控え(判定の結果。OpenStageMemo が用意し、CloseStageMemo が選択キャッシュへ戻すか手放す)。
            public StageMemo Memo;
        }

        /// <summary>
        /// 選択と再着色の境目(0.4.0 の計画の 3-7a)。選択(<see cref="RunSelection"/>・<see cref="RunMaterialSelection"/>)は、
        /// どちらもこの形で出す。旧い選択では、再着色の段が選択から読むのはこれだけ。新しい選択では、ほかに領域ごとの印(色移りの升など)
        /// (<see cref="PaintPixelsOf"/>)・素材の色(<see cref="ZoneState.MaterialColor"/>)・領域の地図が説明しなかった細い画素
        /// (ThinLeftoverOf)を読む。強さだけでは、縁の混色を元の色へ分けられないため。
        /// </summary>
        private struct SelectionResult {
            /// <summary>
            /// マスクを掛ける前の強度(長さ Len。内部 1・縁は被覆率)。ゾーンの作業配列(<see cref="ZoneBuffers.Strength"/>)と
            /// 同じものを指し、持ち主はゾーンの作業配列。
            /// </summary>
            public float* Strength;

            /// <summary>
            /// 後段(穴埋め・境界回復・ぼかし・デコンタミ・再着色の統計)が走査する範囲。選択の画素に余白を足したもので、
            /// 選択が返した時点では、この外の強度は 0。Has = false なら選択の画素が無い。含めるを足した後
            /// (ApplyInclude)は、含めるマスクの画素がこの外にも強度 1 で立ちうるので、「外は 0」を前提に読み飛ばさないこと。
            /// </summary>
            public SelectionCache.PostBox Box;

            /// <summary>
            /// 選択キャッシュから復元したときは使った項目、計算し直したときは保存した項目の番号(<c>SelectionCache.TryCopy</c>・<c>StoreFrom</c>)。
            /// 保存しなかったとき・キャッシュが無いときは 0。段の控え(<see cref="StageMemo"/>)を取り出す・戻すのに使う。
            /// </summary>
            public long CacheEntryId;

            /// <summary>
            /// 選択は元の解像度の結果を縮小後の控えから取り出し済みで、強さは書いていない(<see cref="FullSelectionProbe"/>)。
            /// 元の解像度の選択(選択だけの処理)が、ここで止まるのに使う。
            /// </summary>
            public bool Served;
        }
    }
}
