// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine;

namespace Iroca {
    internal static unsafe partial class PixelProcessor {
        /// <summary>
        /// 境の帯の画素の見分け(<see cref="MaterialMap.SoftEdgeBand"/>)。領域の数の配列(帯の升か)と、領域の層の画素の領域番号・種類だけを指す。
        /// 帯の升の画素のうち、混色の画素(種類が被覆率 = 128 以上)を除くものが <see cref="Is"/>。帯が無い・旧い選択のゾーンは Active が偽。
        /// </summary>
        internal readonly struct BandPixels {
            private readonly int* _labels;
            private readonly byte* _mix;
            private readonly bool[] _inBand;
            /// <summary>帯(一覧つき)と地図。合成の段が、選んでいない升の画素の「選んだ側の色」を引く。帯が無ければ null。</summary>
            public readonly MaterialMap.SoftEdge Edge;
            public readonly MaterialMap Map;
            /// <summary>
            /// 縮小の画素へ抜いた写し(<see cref="SampledBandPixels"/>)の、画素ごとの F の控え。写しでなければ null。
            /// 写しでは、地図の控え(元の解像度の領域番号で引く)の代わりにこれを使う。
            /// </summary>
            public readonly uint* Sources;
            /// <summary>新しい選択のゾーンか(帯が無くても真)。基準色の集計に、真っ黒の画素を数えない(<see cref="IsAnchorCore"/>)。</summary>
            public readonly bool Material;
            /// <summary>帯の無い、新しい選択のゾーン。</summary>
            public static BandPixels WithoutBand => new BandPixels(null, null, null, null, null);
            public BandPixels(int* labels, byte* mix, bool[] inBand, MaterialMap.SoftEdge edge, MaterialMap map, uint* sources = null) {
                Material = true;
                Sources = sources;
                _labels = labels;
                _mix = mix;
                _inBand = inBand;
                Edge = edge;
                Map = map;
            }
            public bool Active => _inBand != null;
            public bool Is(int i) => _inBand[_labels[i]] && _mix[i] < RegionMap.MixCoverageMin;
            public int LabelAt(int i) => _labels[i];
            /// <summary>色移りの升の画素(混色の画素も含む)。混色帯・淡い地・縁の置き換えより色移りの式を優先する。</summary>
            public bool IsTint(int i) => Edge.TintOn != null && Edge.TintOn[_labels[i]];
            /// <summary>
            /// 強さを選択の段が最終の値として決めていて、後ろの段(デコンタミの縁の候補・無彩の固め・混色帯の縁の候補・コンポーズの混ぜ直しの分岐)が
            /// 上書きしてはいけない画素。境の帯の升の画素(<see cref="Is"/>)と、色移りの升の画素(<see cref="IsTint"/>。混色の画素 Mix 128 以上を含む。
            /// 升の式の割合 b や、相手が別の部品のときに掛けた被覆率が強さに入っている)。
            /// </summary>
            public bool IsSettled(int i) => Is(i) || IsTint(i);
            /// <summary>
            /// 後ろの段が画素 i の強さを固めてよいか・縁の候補にしてよいか。選択が最終の値を決めた画素(<see cref="IsSettled"/>)だけ偽。
            /// 帯が無い・旧い選択のゾーンではいつも真。再着色の段が強さを書き換える所は、必ずここで確かめる(source_checks が見張る)。
            /// </summary>
            public bool MayAdjust(int i) => !Active || !IsSettled(i);
            /// <summary>塗るが、再着色の統計には数えない画素(<see cref="MaterialMap.SoftEdge.Uncounted"/>)か。</summary>
            public bool IsUncounted(int i) => HasUncounted && Edge.Uncounted[_labels[i]];
            public bool HasUncounted => Edge != null && Edge.Uncounted != null;
            /// <summary>画素の領域が選ばれているか(帯があるときだけ。領域の数の表から引く)。</summary>
            public bool SelectedAt(int i) => Edge.Selected[_labels[i]];
        }

        /// <summary>
        /// 新しい選択のゾーンの、境の帯の画素の見分け。旧い選択・帯が無いときは無効。選択が帯を決めていればそれを、
        /// 選択キャッシュから戻したときは、項目が覚えている帯か、同じ地図と選択で作り直したもの(同じ結果)を使う。地図は処理(選択キャッシュがあればキャッシュ)が持つものを使い、無ければ作る。
        /// 画素数の大きさの配列は作らない。
        /// </summary>
        private static BandPixels MaterialBandOf(RunContext run, ZoneState z, bool needSources = false) {
            if (!z.MaterialSelected) {
                return default;
            }
            Color32* original = run.Original;
            int w = run.W, h = run.H;
            ZoneBuffers zb = z.Buffers;
            if (zb.BandFromFull) {
                return MaterialBandFromFull(run, z, needSources);
            }
            var scene = run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h), run.Ct)
                : new MaterialScene(original, w, h);
            if (!zb.BandKnown) {
                if (!scene.HeldBandOf(zb.Kept, out zb.Band)) {
                    zb.Band = DecideMaterialRegions(scene, z.Zone, w, h, original).Edge;
                }
                zb.BandKnown = true;
            }
            return zb.Band == null ? BandPixels.WithoutBand : new BandPixels(scene.Regions.Labels, scene.Regions.Mix, zb.Band.InBand, zb.Band, scene.Materials);
        }

        /// <summary>
        /// 操作中の処理で、元の解像度で選んだゾーンの境の帯を、縮小の画素へ写したもの。帯(領域の数の表)は元の解像度の地図のものを参照し、
        /// 画素ごとの値は <see cref="SampledBandPixels"/> が持つ。段の控え(<see cref="StageMemo"/>)に入れるので、選択が同じ間
        /// (塗り先の色だけ変えたコマ)は作り直さない。
        /// </summary>
        private sealed class SampledBand {
            internal readonly MaterialMap.SoftEdge Edge;   // null = このゾーンに帯は無い
            internal readonly MaterialMap Map;
            internal readonly SampledBandPixels Pixels;     // 参照を 1 つ持つ(Edge が null なら null)

            internal SampledBand(MaterialMap.SoftEdge edge, MaterialMap map, SampledBandPixels pixels) {
                Edge = edge;
                Map = map;
                Pixels = pixels;
            }
            internal long Bytes => Pixels?.Bytes ?? 0;
            internal void Release() => Pixels?.Release();
        }

        /// <summary>
        /// 縮小の画素ごとの、元の解像度の地図の領域番号・種類(1 画素ずつ抜いた写し。<see cref="PointSampleIndex"/>)と、合成の段が求めた
        /// 「選んだ側の色 F」(<see cref="SoftEdgePairMemo.Pack"/>。0 = まだ)。F は (帯の一覧・幅・倍率, 領域, 縮小の画素の色) だけで決まり、
        /// 縮小の画素の色は原本と寸法で決まるので、帯の一覧が同じ間(許容範囲だけ動かして選ぶ領域が変わらないコマ)は使い回せる。
        /// 控えは元の解像度の地図(<see cref="MaterialScene"/>)が持ち、地図と一緒に手放す。同じ画素へ別の処理が書いても同じ値になる。
        /// </summary>
        internal sealed class SampledBandPixels {
            private readonly SoftEdgeRegion[] _table;
            private readonly double _width, _lambda;
            private readonly int _w, _h;
            private readonly NativeBuffer _buffer;          // 領域番号(int)・F(uint)・種類(byte)の順。どれも縮小の画素数ぶん

            internal SampledBandPixels(MaterialMap.SoftEdge edge, RegionMap regions, int fullW, int fullH, int w, int h) {
                _table = edge.Table;
                _width = edge.Width;
                _lambda = edge.Lambda;
                _w = w;
                _h = h;
                int len = w * h;
                _buffer = new NativeBuffer((long)len * (sizeof(int) + sizeof(uint) + sizeof(byte)), NativeUsage.Selection);
                new System.Span<uint>(Sources, len).Clear();
                float scale = fullW >= fullH ? w / (float)fullW : h / (float)fullH;
                int* labels = Labels, srcLabels = regions.Labels;
                byte* mix = Mix, srcMix = regions.Mix;
                RowLoop.For(0, h, CoreParallelism.Options(), y => {
                    int rowOff = y * w;
                    for (int x = 0; x < w; x++) {
                        int s = PointSampleIndex(x, y, fullW, fullH, scale);
                        labels[rowOff + x] = srcLabels[s];
                        mix[rowOff + x] = srcMix[s];
                    }
                });
            }

            internal bool Matches(MaterialMap.SoftEdge edge, int w, int h) =>
                ReferenceEquals(_table, edge.Table)
                && _width == edge.Width && _lambda == edge.Lambda && _w == w && _h == h;

            internal int* Labels => (int*)_buffer.Ptr;
            internal uint* Sources => (uint*)_buffer.Ptr + (long)_w * _h;
            internal byte* Mix => (byte*)((uint*)_buffer.Ptr + 2L * _w * _h);
            internal long Bytes => _buffer.Bytes;

            /// <summary>塗る画素の、まだ求めていない F をまとめて求める(<see cref="MaterialMap.FillSources"/>)。original・strength は縮小の画素とその強さ。</summary>
            internal void FillSources(MaterialMap map, MaterialMap.SoftEdge edge, Color32* original, float* strength) {
                map.FillSources(edge, Labels, (byte*)original, _w, _h, strength, RecolorMinStrength, Sources);
            }
            internal SampledBandPixels AddRef() {
                _buffer.AddRef();
                return this;
            }
            internal void Release() => _buffer.Release();
        }

        /// <summary>
        /// 操作中の処理で、元の解像度で選んだゾーンの境の帯(<see cref="SampledBand"/>)。段の控えにあればそれを使う。無ければ、同じコマの
        /// 元の解像度の選択が決めた帯(<see cref="ZoneBuffers.Band"/>。分からなければ、同じ地図と選択で決め直す)を縮小の画素へ写す。
        /// needSources = 画素ごとの F を読む(合成の段)。まだなら、ここでまとめて求める。
        /// </summary>
        private static BandPixels MaterialBandFromFull(RunContext run, ZoneState z, bool needSources) {
            SampledBand band = z.Memo.Band;
            if (band == null) {
                ZoneBuffers zb = z.Buffers;
                var fs = run.FullSource;
                Color32* full = fs.Pixels;
                int fw = fs.W, fh = fs.H;
                MaterialScene scene = FullMaterialsOf(run);
                if (!zb.BandKnown) {
                    zb.Band = DecideMaterialRegions(scene, z.Zone, fw, fh, full).Edge;
                    zb.BandKnown = true;
                }
                band = z.Memo.Band = new SampledBand(zb.Band, scene.Materials,
                    zb.Band != null ? scene.AcquireSampledBand(zb.Band, run.W, run.H) : null);
            }
            if (band.Edge == null) {
                return BandPixels.WithoutBand;
            }
            if (needSources) {
                band.Pixels.FillSources(band.Map, band.Edge, run.Original, z.Strength);
            }
            return new BandPixels(band.Pixels.Labels, band.Pixels.Mix, band.Edge.InBand, band.Edge, band.Map, band.Pixels.Sources);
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
                        if (z.MaterialSelected && !z.Buffers.BandFromFull) {
                            var materialScene = run.Materials ??= run.SelectionCache != null
                                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(originalPixels, w, h), run.Ct)
                                : new MaterialScene(originalPixels, w, h);
                            thin = ThinLeftoverOf(materialScene, originalPixels);
                        }
                        using (var builder = new PaintListBuilder<MixPaint>()) {
                            AnalyzeMixtureBand(originalPixels, strengthForRecolor, w, h, decontaminationRadius,
                                zRegRefs,
                                zoneMaterial, includedPx,
                                builder, mixAlpha,
                                rcMinX, rcMinY, rcMaxX, rcMaxY,
                                out memo.MixMinX, out memo.MixMinY, out memo.MixMaxX, out memo.MixMaxY,
                                mixExcluded, cancellationToken, zone, thin, z.MaterialSelected, MaterialBandOf(run, z));
                            if (z.MaterialSelected) {
                                var rowCount = new int[rcMaxY - rcMinY + 2];
                                fixed (int* rows = rowCount) {
                                    AnalyzeShareEdges(originalPixels, strengthForRecolor, mixAlpha, w, h, decontaminationRadius, zRegRefs, includedPx,
                                        builder, rows, rcMinX, rcMinY, rcMaxX, rcMaxY, mixExcluded, MaterialBandOf(run, z), po);
                                }
                            }
                            memo.Mix = builder.Build();
                        }
                        _sub.Mark(SpMixBand);
                        // 淡い地の被覆率: 混色帯の後に、選択が淡い勾配の途中で切れている所の塗りを弱める(PixelProcessor.PaleGround.cs)。
                        // 新しい選択では、境の帯が強さを連続に決めているので要らない。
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
                                builder, memo.MixRows.Items, rcMinX, rcMinY, rcMaxX, rcMaxY, mixExcluded, MaterialBandOf(run, z), po);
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
