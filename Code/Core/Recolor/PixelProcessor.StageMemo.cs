// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 再着色の統計のうち、塗り先に依らない値(<see cref="RecolorStatsStage.Analyze"/> が求め、
        /// <see cref="RecolorStatsStage.Run"/> が読む)。
        /// </summary>
        private struct StatsAnalysis {
            public bool Anchored;              // 基準色の自動補正を採ったか(TryComputeRecolorAnchor)
            public float AnchorL, AnchorC;     // 基準色の明度・彩度
            public float CoreMedianC, DeepC;   // 塗る範囲の彩度の中央値と、濃い側の彩度(ComputeCoreChromaMedianAndPercentile)
            public bool HasRegL;               // 無彩パスの領域 L を求めたか(TryComputeRegionLRange)
            public float RegLmid;              // その中央値(求めなければ既定の 0.5)
        }

        /// <summary>
        /// 段の控え(0.5.0 の E1)。再着色の段のうち塗り先に依らない「判定」の結果を 1 つにまとめた入れ物で、ゾーン 1 つの
        /// 処理の間はいつも 1 つある(<see cref="ZoneState.Memo"/>)。判定の段はここへ書き、塗りの段はここから読む。
        /// <list type="bullet">
        /// <item>判定(塗り先を読まない): 無彩の固めとデコンタミの後の強さ、デコンタミの縁の並び、基準色と領域 L(<see cref="StatsAnalysis"/>)、
        ///   混色帯の並びと範囲、無彩のフチ消しと塗り足しの並び、操作中の領域ごとの印と写し(<see cref="SampledPaint"/>)。</item>
        /// <item>塗り(塗り先で決まる最後の式): デコンタミの縁の色、成分の地図(色だけの手が続くときは畳んで持つ。<see cref="RegRef"/>)と含めるの適用、
        ///   再着色のパラメータ、混色帯の塗り、合成、フチ消しと塗り足しの塗り。</item>
        /// </list>
        /// 選択キャッシュの項目があるゾーン(復元したか、計算し直して保存した)では、終わった控えをその項目に添えて持つ(寿命は選択と同じ。
        /// <see cref="SelectionCache.Attachment"/>)。次の手で鍵(<see cref="BuildStageMemoKey"/>・含めるマスク・上のゾーンの控え)が
        /// 合えば判定を飛ばして塗りだけを回し、合わなければその場で手放して判定からやり直す。色だけ変えた手が速くなる。
        /// 鍵に入れ忘れた入力があると古い判定で塗ってしまうので、ハーネスの --stagememo-audit が「控えあり」と「控えなし」の
        /// 出力を、塗り先・ゾーンと全体設定の項目・マスク・上のゾーンを変える手ごとにバイトで比べる。
        /// 中身はどれもヒープの外。持ち主は 1 つ(処理中のゾーンか、選択キャッシュの項目)で、移すときは取り出して渡す。
        /// </summary>
        private sealed class StageMemo : SelectionCache.Attachment {
            private static long s_nextSerial;

            // ── 鍵 ──
            private readonly string _key;
            private readonly NativeBitMask _include;   // 含めるマスク(参照を 1 つ持つ。無ければ null)
            private readonly long[] _above;            // 上のゾーンの控えの番号(上から順)
            private readonly NativeBitMask _common, _zone;   // 除外マスク(共通・ゾーン。参照を 1 つずつ持つ。無ければ null)

            /// <summary>選択キャッシュに添えられる控えの番号(上のゾーンの鍵として下のゾーンが覚える)。0 = 添えない使い捨て。</summary>
            internal readonly long Serial;

            /// <summary>判定の結果がそろっている(前の手の控えを取り出した)。偽なら判定の段を回してここへ書く。</summary>
            internal bool Ready;

            /// <summary>
            /// マスクに依らない判定(<see cref="Strength"/>・<see cref="Stats"/>・<see cref="RegRef"/>・<see cref="Paint"/>)が、前の手の控えのもの。<see cref="Ready"/> が偽でも
            /// これが真なら、混色帯・フチ消し・塗り足しの判定だけを回す(除外・含めるマスクだけが変わった手。<see cref="TakeStats"/>)。
            /// </summary>
            internal bool StatsReady;

            // ── 判定の結果 ──
            internal NativeRunLengthFloats Strength;      // 無彩の固めとデコンタミの後(含める前)の強さ。添える控えだけ持つ
            internal PaintList<EdgePaint> Decontam;       // デコンタミの縁(混色帯モード・デコンタミ無効では null)
            internal StatsAnalysis Stats;
            internal PaintList<MixPaint> Mix;              // 混色帯の並び(混色帯が走らなければ null)
            internal int MixMinX, MixMinY, MixMaxX, MixMaxY; // 混色帯が書いた範囲
            internal PaintList<int> MixRows;              // Mix は行の順・行の中は左から順で、行 MixMinY + r は [r] 番目から [r + 1] 番目の手前まで(混色帯が走らなければ null)
            internal PaintList<EdgePaint> Fringe;         // 無彩のフチ消し(走らなければ null)
            internal PaintList<PaddingRun> Padding;       // 塗り足し(台紙を塗らずに残した絵だけ。ほかは null)
            internal SampledPaint Paint;                  // 操作中に元の解像度の地図から引いた領域ごとの印(それ以外の道・まだ引いていないなら null)

            /// <summary>
            /// 成分ごとの地色の基準の地図(中央値と白側の余白。色移りの升へ配った後)。塗り先に依らないが、4096 で 1 枚 64MB あり、許容範囲を動かしている間は
            /// 使い回せないので、同じ控えを 2 回目に使った手(色だけ変えた手)で初めて畳んで持つ。まだ持っていないなら null。
            /// </summary>
            internal NativeRunLengthFloats RegRef;
            internal bool RegMapsFromFull;                // その地図を、元の解像度の選択を縮めた強さで作ったか(成分に数える下限が違う)

            private int _released;

            internal StageMemo(string key, NativeBitMask include, long[] above, NativeBitMask common, NativeBitMask zone, bool attachable) {
                _key = key;
                _include = include;
                _above = above;
                _common = common;
                _zone = zone;
                Serial = attachable ? Interlocked.Increment(ref s_nextSerial) : 0;
            }

            /// <summary>マスクのほかの鍵が合うか(文字列・上のゾーンの控えの番号の並び)。</summary>
            internal bool Matches(string key, List<long> above) {
                if (_key != key || _above.Length != above.Count) {
                    return false;
                }
                for (int i = 0; i < _above.Length; i++) {
                    if (_above[i] != above[i]) {
                        return false;
                    }
                }
                return true;
            }

            /// <summary>含めるマスクの中身が同じか。</summary>
            internal bool SameInclude(NativeBitMask include) => SameMask(_include, include);

            /// <summary>作ったときの除外が、いまの除外(共通 ∪ ゾーン)と 1 画素も違わないか。</summary>
            internal bool SameExclusion(int maskW, int maskH, ulong* common, ulong* zone) =>
                ExclusionUnchanged(maskW, maskH, NativeBitMask.BitsOf(_common), NativeBitMask.BitsOf(_zone), common, zone);

            /// <summary>
            /// 除外・含めるマスクだけが違う前の控え from から、マスクに依らない判定を引き取る(持ち主が移る)。新しい選択のゾーンだけで使う: どの判定も、除外を掛ける前・
            /// 含める前の強さから求めている(<see cref="RecolorStatsStage"/>)。旧い選択は、選択も統計も除外を読む。
            /// 番号(<see cref="Serial"/>)は引き取らない(下のゾーンは、このゾーンが塗った範囲を読むので、マスクが変われば判定し直す)。
            /// </summary>
            internal void TakeStats(StageMemo from) {
                Strength = from.Strength;
                Stats = from.Stats;
                RegRef = from.RegRef;
                RegMapsFromFull = from.RegMapsFromFull;
                Paint = from.Paint;
                from.Strength = null;
                from.RegRef = null;
                from.Paint = null;
                StatsReady = true;
            }

            /// <summary>中身が持つヒープの外のバイト数(計測用)。</summary>
            internal override long Bytes =>
                (Strength != null ? Strength.Bytes : 0) + (Decontam?.Bytes ?? 0) + (Mix?.Bytes ?? 0) + (MixRows?.Bytes ?? 0) + (Fringe?.Bytes ?? 0) + (Paint?.Bytes ?? 0)
                + (RegRef?.Bytes ?? 0) + (Padding?.Bytes ?? 0);

            internal override void Release() {
                if (Interlocked.Exchange(ref _released, 1) != 0) {
                    return;
                }
                Strength?.Release();
                Decontam?.Release();
                Mix?.Release();
                MixRows?.Release();
                Fringe?.Release();
                Padding?.Release();
                Paint?.Release();
                RegRef?.Release();
                _include?.Release();
                _common?.Release();
                _zone?.Release();
                Strength = null;
                Decontam = null;
                Mix = null;
                MixRows = null;
                Fringe = null;
                Padding = null;
                Paint = null;
                RegRef = null;
            }

            // 2 つのマスクの中身が同じか(どちらも null なら同じ。片方だけ null なら違う)。
            private static bool SameMask(NativeBitMask a, NativeBitMask b) {
                if (ReferenceEquals(a, b)) {
                    return true;
                }
                if (a == null || b == null || a.Width != b.Width || a.Height != b.Height) {
                    return false;
                }
                ulong* pa = a.Bits, pb = b.Bits;
                int words = a.Words;
                for (int i = 0; i < words; i++) {
                    if (pa[i] != pb[i]) {
                        return false;
                    }
                }
                return true;
            }
        }

        /// <summary>
        /// 段の控えの鍵の文字列。判定の段が読む入力のうち、選択キャッシュの鍵と除外マスクの比べ直し(控えは選択の項目に添えるので、
        /// そちらが合ったときだけ取り出す)と、含めるマスク・上のゾーンの控え(<see cref="StageMemo.Matches"/>)に入らないもの。
        /// 塗り先そのものは入れない(色だけ変えた手で外れないように)。塗り先が判定に入る道は無彩の重みだけなので、重みの float の
        /// ビットを入れる(効かない小さな重みは 0 にそろえる。どの段も <see cref="AchromaWeightActiveMin"/> を超えるかだけを見る)。
        /// 混色帯モードか(デコンタミの判定の形が変わる)と、占有率の持ち方(ゾーンが 1 つか)も入れる(フチ消しと基準色が読む)。
        /// </summary>
        private static string BuildStageMemoKey(RunContext run, ColorZone zone, float achromaWeight, bool mixMode) {
            var sb = new StringBuilder(48);
            sb.Append(BitConverter.SingleToInt32Bits(achromaWeight > AchromaWeightActiveMin ? achromaWeight : 0f)).Append(',');
            sb.Append(run.UseDecontamination ? '1' : '0').Append(',');
            sb.Append(run.DecontaminationRadius).Append(',');
            sb.Append(zone.autoRecolorAnchor ? '1' : '0').Append(',');
            sb.Append(mixMode ? '1' : '0').Append(',');
            sb.Append(run.Buf.Claimed != null ? '1' : '0');
            sb.Append(run.Buf.ClaimedFlag != null ? '1' : '0');
            sb.Append(run.StatsPixels != null ? '1' : '0').Append(',');   // 統計を数える色(中身は原本と寸法で決まる)
            // 混色帯の解析が許容範囲から読む値。選択キャッシュの項目は、決めた領域が同じなら許容範囲をまたいで使い回される(SelectionCache.TryRekey)。
            sb.Append(BitConverter.SingleToInt32Bits(ColorZone.HighlightHueCap(zone.tolerance)));
            return sb.ToString();
        }

        /// <summary>
        /// ゾーンの段の控えを用意する(<see cref="RunZone"/> が再着色の段の前に呼ぶ。無彩の重みもここで求める)。
        /// 選択キャッシュから選択を復元したゾーンなら、項目に添えた控えを取り出し、鍵が合えばそれを返す(判定がそろっている)。
        /// 新しい選択で、除外・含めるマスクだけが変わったなら、マスクに依らない判定を引き取った新しい控えを返す(<see cref="StageMemo.TakeStats"/>)。
        /// 合わなければその場で手放し、新しい控え(添えられる)を返す。計算し直した選択を保存したゾーンも、新しい控え(添えられる)になる。
        /// 選択キャッシュの項目が無い・デバッグの記録中・上のゾーンに添えられない控えがある、のどれかなら使い捨ての控え(<see cref="StageMemo.Serial"/> が 0)を返す。
        /// </summary>
        private static StageMemo OpenStageMemo(RunContext run, ZoneState z, long cacheEntryId, NativeBitMask includeLayer, NativeBitMask zoneLayer) {
            var zone = z.Zone;
            z.AchromaWeight = ComputeAchromaWeight(zone.sampleColor, zone.targetColor);
            var cache = run.SelectionCache;
            bool attachable = cache != null && cache.KeepAttachments && run.Debug == null && cacheEntryId != 0
                && !run.MemoChainBroken && !string.IsNullOrEmpty(zone.id);
            if (!attachable) {
                return new StageMemo(null, null, null, null, null, attachable: false);
            }
            string key = BuildStageMemoKey(run, zone, z.AchromaWeight, z.MixMode);
            StageMemo made = null;
            if (cache.TakeAttachment(zone.id, cacheEntryId) is StageMemo old) {
                bool matches = old.Ready && old.Matches(key, run.MemoChain);
                if (matches && old.SameInclude(includeLayer) && old.SameExclusion(run.MaskW, run.MaskH, run.CommonBits, z.ZoneMask)) {
                    cache.NoteAttachmentHit();
                    return old;
                }
                made = NewStageMemo(run, key, includeLayer, zoneLayer);
                if (matches && z.MaterialSelected) {
                    made.TakeStats(old);
                    cache.NoteStatsHit();
                }
                old.Release();   // 鍵が外れた控えは、上限や時機を待たずにその場で手放す
            }
            return made ?? NewStageMemo(run, key, includeLayer, zoneLayer);
        }

        private static StageMemo NewStageMemo(RunContext run, string key, NativeBitMask includeLayer, NativeBitMask zoneLayer) =>
            new StageMemo(key, includeLayer?.AddRef(), run.MemoChain.ToArray(), run.CommonMask?.AddRef(), zoneLayer?.AddRef(), attachable: true);

        /// <summary>
        /// 段を回し終えたゾーンの控えを片付ける。添えられる控えは選択キャッシュの項目へ戻し(持ち主が移る)、使い捨ては手放す。
        /// 下のゾーンの鍵に、この控えの番号を足す(使い捨てなら、下のゾーンは控えを添えない)。
        /// </summary>
        private static void CloseStageMemo(RunContext run, ZoneState z, long cacheEntryId) {
            var memo = z.Memo;
            z.Memo = null;
            run.MemoChain.Add(memo.Serial);
            if (memo.Serial == 0) {
                run.MemoChainBroken = true;
                memo.Release();
                return;
            }
            memo.Ready = memo.StatsReady = true;
            run.SelectionCache.PutAttachment(z.Zone.id, cacheEntryId, memo, run.Ct);
        }

        /// <summary>判定の後の強さを控えに写す(添えられる控えだけ。使い捨てには要らない)。</summary>
        private static void KeepStageStrength(RunContext run, ZoneState z) {
            if (z.Memo.Serial != 0) {
                z.Memo.Strength = NativeRunLengthFloats.Encode(z.Strength, run.W, run.H);
            }
        }

        /// <summary>控えの強さ(無彩の固めとデコンタミの後)を、選択の強さへ書き戻す(全画素)。</summary>
        private static void RestoreStageStrength(RunContext run, ZoneState z) {
            z.Memo.Strength.CopyTo(z.Strength, run.W, run.H);
        }

        /// <summary>
        /// 混色帯の並びから、画像の大きさの被覆率 mixAlpha を作る(範囲の全画素を −1 にしてから、並べた画素の値を書く)。デバッグの記録だけが使う。
        /// </summary>
        private static void RestoreMixAlpha(StageMemo memo, float* mixAlpha, int w, ParallelOptions po) {
            int x0 = memo.MixMinX, x1 = memo.MixMaxX;
            if (x1 >= x0) {
                RowLoop.For(memo.MixMinY, memo.MixMaxY + 1, po, y => {
                    float* row = mixAlpha + (long)y * w;
                    for (int x = x0; x <= x1; x++) {
                        row[x] = -1f;
                    }
                });
            }
            var list = memo.Mix;
            MixPaint* items = list.Items;
            for (int k = 0; k < list.Count; k++) {
                mixAlpha[items[k].Index] = items[k].Alpha;
            }
        }
    }
}
