// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 新しい選択のゾーンの、画素ごとの印の引き方: 画素の領域の番号から、選択が領域ごとに決めた物(<see cref="MaterialMap.RegionPaint"/>。色移りの升・統計に数えない領域)を引く。
        /// 升が無い・旧い選択のゾーンは Active が偽。領域の数の配列と、領域の層だけを指す。
        /// </summary>
        internal readonly struct PaintPixels {
            private readonly int* _labels;
            private readonly byte* _mix;
            private readonly MaterialMap.RegionPaint _paint;
            private readonly MaterialMap.Tint _tint;
            private readonly ulong* _ground, _cloth;        // 塗らずに残す島の外の背景と、島の中(画素 i のビットは、語 i >> 6 の i & 63 ビット目)。布の場所が分からないか、残す背景が無ければ null
            /// <summary>新しい選択のゾーンか(印が 1 つも無くても真)。基準色の集計に、真っ黒の画素を数えない(<see cref="IsAnchorCore"/>)。</summary>
            public readonly bool Material;
            /// <summary>印の無い、新しい選択のゾーン。</summary>
            public static PaintPixels Unmarked => new PaintPixels(null, null, null);
            /// <summary>ground・cloth = paint の島の外の背景(<see cref="MaterialMap.RegionPaint.Ground"/>)と島の中を、labels と同じ画素の並びで引く物(無ければ null)。</summary>
            public PaintPixels(int* labels, byte* mix, MaterialMap.RegionPaint paint, ulong* ground = null, ulong* cloth = null) {
                Material = true;
                _labels = labels;
                _mix = mix;
                _paint = paint;
                _tint = paint?.Tint;
                _ground = ground;
                _cloth = cloth;
            }
            /// <summary>色移りの升があるか。</summary>
            public bool Active => _tint != null;
            /// <summary>色移りの升の画素(混色の画素も含む。Active のときだけ)。混色帯・淡い地・縁の置き換えより、升の式を優先する。</summary>
            public bool IsTint(int i) => _tint.IsOn(_labels[i]);
            /// <summary>色移りの升の画素のうち、混色の画素(種類が被覆率 = 128 以上)を除くもの(Active のときだけ)。</summary>
            public bool IsPlainTint(int i) => IsTint(i) && _mix[i] < RegionMap.MixCoverageMin;
            /// <summary>画素の升の式(<see cref="IsTint"/> が真の画素だけ)。</summary>
            public ref readonly MaterialMap.TintCell CellAt(int i) => ref _tint.CellOf(_labels[i]);
            public int LabelAt(int i) => _labels[i];
            /// <summary>
            /// 後ろの段(デコンタミの縁の候補・無彩の固め・混色帯の縁の候補)が画素 i の強さを固めてよいか・縁の候補にしてよいか。色移りの升の画素(混色の画素も含む。
            /// 升の式の割合や、相手が別の部品のときに掛けた被覆率が強さに入っている)だけ偽: 選択の段が最終の値を決めている。
            /// 升が無い・旧い選択のゾーンではいつも真。再着色の段が強さを書き換える所は、必ずここで確かめる(source_checks が見張る)。
            /// </summary>
            public bool MayAdjust(int i) => !Active || !IsTint(i);
            /// <summary>塗るが、再着色の統計には数えない画素(<see cref="MaterialMap.RegionPaint.Uncounted"/> の領域と、島の中だけを数えるゾーンの島の外)か。</summary>
            public bool IsUncounted(int i) => _paint != null && ((_paint.Uncounted != null && _paint.Uncounted[_labels[i]]) || (_cloth != null && _paint.CountsClothOnly && !IsCloth(i)));
            public bool HasUncounted => _paint != null && (_paint.Uncounted != null || (_cloth != null && _paint.CountsClothOnly));
            /// <summary>塗らずに残した台紙(<see cref="MaterialMap.RegionPaint.Sheet"/>。布の場所が分かるときは、選んだ領域に入っている島の外の背景 <see cref="MaterialMap.RegionPaint.Ground"/>)の画素か(HasSheet のときだけ)。</summary>
            public bool IsSheet(int i) => _ground == null ? _paint.Sheet[_labels[i]] : (_ground[i >> 6] & (1UL << (i & 63))) != 0UL && IsWanted(i);
            /// <summary>
            /// 塗る領域に入っているのに、塗らずに残した画素か: 台紙(<see cref="IsSheet"/>)と、島の外の、塗らない島に合わせた面・縁・細い線。strength = 画素の強さ(除外を掛ける前。掛けた後なら、除外した画素も入る)。
            /// 部品どうしのつながりと塗り足しでは、どちらも同じに扱う(HasSheet のときだけ)。
            /// </summary>
            public bool IsLeft(int i, float strength) => IsSheet(i) || (strength <= 0f && IsOutsideCloth(i) && IsWanted(i));
            public bool HasSheet => _ground != null || (_paint != null && _paint.Sheet != null);
            /// <summary>画素が島の中か(KnowsCloth のときだけ)。</summary>
            public bool IsCloth(int i) => (_cloth[i >> 6] & (1UL << (i & 63))) != 0UL;
            public bool KnowsCloth => _cloth != null;
            /// <summary>画素が島の外か(島が分からなければ偽)。島の外で、選択が塗らないと決めた画素は、後ろの段も塗らない(塗り足しを除く)。</summary>
            public bool IsOutsideCloth(int i) => _cloth != null && !IsCloth(i);
            /// <summary>画素の領域が、塗る領域か(KnowsCloth のときだけ)。塗る領域に入っていても、島の外の背景と、塗らない島に合わせた所は塗らない。</summary>
            public bool IsWanted(int i) => _paint.Selected[_labels[i]] || _paint.IsTint(_labels[i]);
            /// <summary>画素の領域が、島の中か島のまわりにあるか(<see cref="BareGround.AtIslands"/>。KnowsCloth のときだけ)。</summary>
            public bool IsAtIslands(int i) => _paint.Ground.AtIslands[_labels[i]];
            /// <summary>画素の種類(<see cref="RegionMap.Mix"/>。印の無いゾーンでは null)。</summary>
            public byte* Mix => _mix;
            /// <summary>画素の領域が選ばれているか(Active のときだけ)。</summary>
            public bool SelectedAt(int i) => _paint.Selected[_labels[i]];
        }

        /// <summary>
        /// 新しい選択のゾーンの、画素ごとの印の引き方。旧い選択では無効。選択が決めた物があればそれを、
        /// 選択キャッシュから戻したときは、項目が覚えている物か、同じ地図と選択で作り直したもの(同じ結果)を使う。地図は処理(選択キャッシュがあればキャッシュ)が持つものを使い、無ければ作る。
        /// 画素数の大きさの配列は作らない。
        /// </summary>
        private static PaintPixels PaintPixelsOf(RunContext run, ZoneState z) {
            if (!z.MaterialSelected) {
                return default;
            }
            ZoneBuffers zb = z.Buffers;
            if (zb.PaintFromFull) {
                return PaintPixelsFromFull(run, z);
            }
            MaterialScene scene = MaterialsOf(run, z.Zone);
            if (!zb.PaintKnown) {
                if (!run.Materials.PaintOf(zb.Kept, out zb.Paint)) {
                    zb.Paint = DecideMaterialRegions(scene, z.Zone, run.W, run.H, run.Original, run.Cloth, run.Ct).Paint;
                }
                zb.PaintKnown = true;
            }
            if (zb.Paint == null) {
                return PaintPixels.Unmarked;
            }
            BareGround ground = zb.Paint.Ground;
            return ground == null ? new PaintPixels(scene.Regions.Labels, scene.Regions.Mix, zb.Paint) : new PaintPixels(scene.Regions.Labels, scene.Regions.Mix, zb.Paint, ground.Bits, ground.ClothBits);
        }

        /// <summary>
        /// 操作中の処理で、元の解像度で選んだゾーンの、領域ごとの印(元の解像度の地図の領域の物)と、それを縮小の画素から引くための写し。
        /// 段の控え(<see cref="StageMemo"/>)に入れるので、選択が同じ間(塗り先の色だけ変えたコマ)は作り直さない。
        /// </summary>
        private sealed class SampledPaint {
            internal readonly MaterialMap.RegionPaint Paint;    // null = このゾーンに印は無い
            internal readonly SampledRegions Regions;           // 参照を 1 つ持つ(Paint が null なら null)
            private readonly NativeBitMask _ground, _cloth;     // 塗らずに残す島の外の背景と、島の中。参照を 1 つずつ持つ(残す背景が無ければ null)

            internal SampledPaint(MaterialMap.RegionPaint paint, MaterialScene scene, int w, int h) {
                Paint = paint;
                Regions = paint != null ? scene.AcquireSampled(w, h) : null;
                if (paint?.Ground != null) {
                    _ground = SampleBits(paint.Ground.Bits, scene.Width, scene.Height, w, h);
                    _cloth = SampleBits(paint.Ground.ClothBits, scene.Width, scene.Height, w, h);
                }
            }
            internal PaintPixels Pixels => Paint == null ? PaintPixels.Unmarked : new PaintPixels(Regions.Labels, Regions.Mix, Paint, NativeBitMask.BitsOf(_ground), NativeBitMask.BitsOf(_cloth));
            internal long Bytes => (Regions?.Bytes ?? 0) + (_ground != null ? 2L * _ground.Words * sizeof(ulong) : 0);
            internal void Release() {
                Regions?.Release();
                _ground?.Release();
                _cloth?.Release();
            }
        }

        /// <summary>
        /// 操作中の処理で、元の解像度で選んだゾーンの、画素ごとの印の引き方(<see cref="SampledPaint"/>)。段の控えにあればそれを使う。無ければ、同じコマの
        /// 元の解像度の選択が決めた物(<see cref="ZoneBuffers.Paint"/>。分からなければ、同じ地図と選択で決め直す)を縮小の画素から引けるようにする。
        /// </summary>
        private static PaintPixels PaintPixelsFromFull(RunContext run, ZoneState z) {
            SampledPaint sampled = z.Memo.Paint;
            if (sampled == null) {
                ZoneBuffers zb = z.Buffers;
                MaterialScene scene = FullMaterialsOf(run, z.Zone);
                if (!zb.PaintKnown) {
                    zb.Paint = DecideMaterialRegions(scene, z.Zone, run.FullSource.W, run.FullSource.H, run.FullSource.Pixels, run.Cloth, run.Ct).Paint;
                    zb.PaintKnown = true;
                }
                sampled = z.Memo.Paint = new SampledPaint(zb.Paint, scene, run.W, run.H);
            }
            return sampled.Pixels;
        }

        /// <summary>
        /// 再着色の段の 4 つ目「混色帯」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。再着色する範囲(強度が <see cref="RecolorMinStrength"/> を超える画素の矩形)を求め、
        /// 混色帯モードのゾーンでは境界の帯を解析して被覆率と塗る色を書き、範囲を帯まで広げる
        /// (<see cref="ZoneState.RcMinX"/> ほか)。被覆率は段の控えの並び(<see cref="StageMemo.Mix"/>・<see cref="StageMemo.MixRows"/>。帯が無ければ null)、
        /// 塗る色は同じ順の <see cref="ZoneState.Decontaminated"/>。
        /// </summary>
        private static class MixtureBandStage {
            internal static void Run(RunContext run, ZoneState z) {
                // ProcessPixelsArrayCore と同じ名前のローカルへ展開する(切り出した本体をそのまま読めるように)。
                int w = run.W, h = run.H, len = run.Len;
                Color32* originalPixels = run.Original;
                var po = run.Po;
                var cancellationToken = run.Ct;
                ulong* commonMask = run.CommonBits;
                int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
                int decontaminationRadius = run.DecontaminationRadius;
                var _sub = run.Sub;
                var zone = z.Zone;
                ulong* zoneMask = z.ZoneMask;
                bool zMixMode = z.MixMode;
                bool* includedPx = z.IncludedPx;
                var strengthForRecolor = z.Strength;
                var rcParams = z.Params;
                ushort* zRegRefs = z.RegRefs;

                // bbox 制限(P2-7): recolor ループは先頭で s<=0.001 を skip し近傍読みをしないため、
                // strength>0.001 の bbox だけを走査すれば出力はビット不変。マッチ領域が小さいゾーン
                // (ロゴ等)で OkLab 再着色の per-pixel コストを実マッチ範囲に限定する。bbox 走査は
                // 軽い比較 1 パスで、recolor の重い per-pixel コスト削減が上回る。
                // 走査自体は共通の並列 bbox ヘルパへ寄せる(同条件の逐次コピーだった)。強度が 0 でない画素は z.Scan の
                // 外に無い(含めるマスクの画素は Scan に入っている)ので、走査はその中だけ。
                TryComputeStrengthBBox(strengthForRecolor, w, h, RecolorMinStrength, z.Scan,
                    out int rcMinX, out int rcMinY, out int rcMaxX, out int rcMaxY, cancellationToken);
                _sub.Mark(SpRecolorBBox);
                // 混色帯(選択境界の AA・にじみ)の解析。境界クリーンアップ ON かつ有彩サンプルのゾーンでは、
                // 境界の画素を「被覆率ぶんだけ隣の素材の変化を足す」合成の式で塗る(PixelProcessor.MixtureBand.cs
                // の AnalyzeMixtureBand)。対象の画素の並びと色を、合成の段が読む。無彩サンプル(グレーモード相当)は色度で被覆率を測れないので、
                // 新しい選択では選択が決めた割合で塗り(下の AnalyzeShareEdges)、旧い選択では従来の経路。
                if (zMixMode && rcMaxX >= 0) {
                    var memo = z.Memo;
                    Color zoneMaterial = MostChromaticSample(zone);
                    if (z.MaterialSelected) {
                        // 新しい選択では、素材の色をスポイト色(クリックした濃淡のまま)ではなく、素材の地図の地色から取る
                        // (縁の解析がクリック位置に依らないように。旧の自動調整が内部サンプルで担っていた役目)。
                        zoneMaterial = z.MaterialColor;
                    }
                    if (!memo.Ready) {
                        float* mixAlpha = z.Buffers.MixAlphaOrRent(len);     // 解析だけが使う(淡い地の段が、混色帯の結果を画素の番号で引く)
                        bool* mixExcluded = null;
                        if (commonMask != null || zoneMask != null) {
                            // 解析が読むのは bbox ± (2·探索半径 + 1)。その範囲の除外フラグを埋める。
                            mixExcluded = z.Buffers.MaskExcludedOrRent(len);
                            int mm = 2 * Mathf.Max(MixBandRadius + 1, decontaminationRadius) + 1;
                            int my0 = Mathf.Max(0, rcMinY - mm), my1 = Mathf.Min(h - 1, rcMaxY + mm);
                            int mx0 = Mathf.Max(0, rcMinX - mm), mx1 = Mathf.Min(w - 1, rcMaxX + mm);
                            // 淡い地の被覆率が読む範囲まで広げる(混色帯が読む所の値は同じ)。
                            PaleGroundReadRect(w, h, rcMinX, rcMinY, rcMaxX, rcMaxY,
                                out int px0, out int py0, out int px1, out int py1);
                            mx0 = Mathf.Min(mx0, px0); my0 = Mathf.Min(my0, py0);
                            mx1 = Mathf.Max(mx1, px1); my1 = Mathf.Max(my1, py1);
                            FillExcludedRect(mixExcluded, w, mx0, my0, mx1, my1,
                                maskColOf, maskRowBase, commonMask, zoneMask, po);
                        }
                        // 解析(塗り先に依らない)。結果の並びと範囲は段の控えへ(0.5.0 の E2・E1)。
                        ThinLeftover thin = default;
                        // 元の解像度の選択を縮めたゾーン(操作中)では、細い画素も選択が決めた割合で塗る。縮小した画像の地図は作らない。
                        if (z.MaterialSelected && !z.Buffers.PaintFromFull) {
                            thin = ThinLeftoverOf(MaterialsOf(run, zone), originalPixels);
                        }
                        using (var builder = new PaintListBuilder<MixPaint>()) {
                            AnalyzeMixtureBand(originalPixels, strengthForRecolor, w, h, decontaminationRadius,
                                zRegRefs,
                                zoneMaterial, includedPx,
                                builder, mixAlpha,
                                rcMinX, rcMinY, rcMaxX, rcMaxY,
                                out memo.MixMinX, out memo.MixMinY, out memo.MixMaxX, out memo.MixMaxY,
                                mixExcluded, cancellationToken, zone, thin, z.MaterialSelected, PaintPixelsOf(run, z));
                            if (z.MaterialSelected) {
                                var rowCount = new int[rcMaxY - rcMinY + 2];
                                fixed (int* rows = rowCount) {
                                    AnalyzeShareEdges(originalPixels, strengthForRecolor, mixAlpha, w, h, decontaminationRadius, zRegRefs, includedPx,
                                        builder, rows, rcMinX, rcMinY, rcMaxX, rcMaxY, mixExcluded, PaintPixelsOf(run, z), po);
                                }
                            }
                            memo.Mix = builder.Build();
                        }
                        _sub.Mark(SpMixBand);
                        // 淡い地の被覆率: 混色帯の後に、選択が淡い勾配の途中で切れている所の塗りを弱める(PixelProcessor.PaleGround.cs)。
                        // 新しい選択では、色移りの升が強さを連続に決めているので要らない。
                        if (!z.MaterialSelected) {
                            PaleGroundResult pg = AnalyzePaleGround(originalPixels, strengthForRecolor, mixAlpha,
                                memo.MixMinX, memo.MixMinY, memo.MixMaxX, memo.MixMaxY, w, h,
                                zoneMaterial, includedPx, mixExcluded,
                                rcMinX, rcMinY, rcMaxX, rcMaxY, cancellationToken);
                            try {
                                ApplyPaleGround(pg, memo, mixAlpha, w, po);
                            } finally {
                                pg.Release();
                            }
                        }
                        memo.Mix = OrderByRow(memo.Mix, w, memo.MixMinY, memo.MixMaxY - memo.MixMinY + 1, out memo.MixRows);
                        z.Buffers.ReturnMixAlpha();
                        _sub.Mark(SpPaleGround);
                    } else if (memo.MixRows == null) {
                        throw new System.InvalidOperationException("段の控えに混色帯の並びが無い");
                    }
                    PaintMixture(run, z, zoneMaterial);
                    // 帯は選択の外側にも伸びるので、ループの範囲を広げる。
                    rcMinX = memo.MixMinX; rcMinY = memo.MixMinY; rcMaxX = memo.MixMaxX; rcMaxY = memo.MixMaxY;
                    if (run.Debug != null) {
                        MixtureStrengthRecorder.Record(run, zone, strengthForRecolor, z.MixAlpha,
                            rcMinX, rcMinY, rcMaxX, rcMaxY);
                    }
                }
                else if (z.MaterialSelected && run.UseDecontamination && rcMaxX >= 0) {
                    // 新しい選択の、混色帯モードでないゾーン(白・灰の布など): 弱い強さの縁の画素を、近くの素材の色を差し替えて塗る(AnalyzeShareEdges)。
                    var memo = z.Memo;
                    if (!memo.Ready) {
                        bool* mixExcluded = null;
                        if (commonMask != null || zoneMask != null) {
                            mixExcluded = z.Buffers.MaskExcludedOrRent(len);
                            FillExcludedRect(mixExcluded, w, Mathf.Max(0, rcMinX - decontaminationRadius), Mathf.Max(0, rcMinY - decontaminationRadius),
                                Mathf.Min(w - 1, rcMaxX + decontaminationRadius), Mathf.Min(h - 1, rcMaxY + decontaminationRadius),
                                maskColOf, maskRowBase, commonMask, zoneMask, po);
                        }
                        using (var builder = new PaintListBuilder<MixPaint>()) {
                            int rows = rcMaxY - rcMinY + 1, minY = rcMinY;
                            memo.MixRows = new PaintList<int>(rows + 1);
                            AnalyzeShareEdges(originalPixels, strengthForRecolor, null, w, h, decontaminationRadius, zRegRefs, includedPx,
                                builder, memo.MixRows.Items, rcMinX, rcMinY, rcMaxX, rcMaxY, mixExcluded, PaintPixelsOf(run, z), po);
                            memo.Mix = builder.BuildByRow(memo.MixRows.Items, rows, e => e.Index / w - minY);
                        }
                        memo.MixMinX = rcMinX; memo.MixMinY = rcMinY; memo.MixMaxX = rcMaxX; memo.MixMaxY = rcMaxY;
                    } else if (memo.MixRows == null) {
                        throw new System.InvalidOperationException("段の控えに縁の並びが無い");
                    }
                    PaintMixture(run, z, z.MaterialColor);
                }
                _sub.Mark(SpMixBand);

                z.RcMinX = rcMinX; z.RcMinY = rcMinY; z.RcMaxX = rcMaxX; z.RcMaxY = rcMaxY;
            }

            // 塗り(塗り先で決まる最後の式)。塗る画素は全体の一部なので、色は並びの順に持つ(画像の大きさの配列を借りない。4096 で 64MB)。
            private static void PaintMixture(RunContext run, ZoneState z, Color material) {
                z.Decontaminated = z.Buffers.DecontamPixels = s_color32Pool.Rent(Mathf.Max(1, z.Memo.Mix.Count));
                PaintMixtureBand(z.Memo.Mix, run.Original, z.Decontaminated, in z.Params, z.RegLmid, material, CoreParallelism.Options(run.Ct));
                if (run.Debug != null) {
                    // デバッグの記録(MixtureStrengthRecorder・RecolorBranchRecorder)だけが、画像の大きさの形で読む。
                    z.MixAlpha = z.Buffers.MixAlphaOrRent(run.Len);
                    RestoreMixAlpha(z.Memo, z.MixAlpha, run.W, run.Po);
                }
            }
        }
    }
}
