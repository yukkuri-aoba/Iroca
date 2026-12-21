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
            public BandPixels(int* labels, byte* mix, bool[] inBand, MaterialMap.SoftEdge edge, MaterialMap map) {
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
            /// <summary>画素の領域が選ばれているか(帯があるときだけ。領域の数の表から引く)。</summary>
            public bool SelectedAt(int i) => Edge.Selected[_labels[i]];
        }

        /// <summary>
        /// 新しい選択のゾーンの、境の帯の画素の見分け。旧い選択・帯が無いときは無効。選択が帯を決めていればそれを、
        /// 選択キャッシュから戻したときは同じ地図と選択で作り直す(同じ結果)。地図は処理(選択キャッシュがあればキャッシュ)が持つものを使い、無ければ作る。
        /// 画素数の大きさの配列は作らない。
        /// </summary>
        private static BandPixels MaterialBandOf(RunContext run, ZoneState z) {
            if (!z.MaterialSelected) {
                return default;
            }
            Color32* original = run.Original;
            int w = run.W, h = run.H;
            var scene = run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h))
                : new MaterialScene(original, w, h);
            ZoneBuffers zb = z.Buffers;
            if (!zb.BandKnown) {
                zb.Band = MaterialBandFor(scene, z.Zone, w, h, original);
                zb.BandKnown = true;
            }
            return zb.Band == null ? default : new BandPixels(scene.Regions.Labels, scene.Regions.Mix, zb.Band.InBand, zb.Band, scene.Materials);
        }

        /// <summary>
        /// 再着色の段の 4 つ目「混色帯」(0.4.0 の計画の 3-7b で ProcessPixelsArrayCore から中身を書き換えずに
        /// 切り出した)。再着色する範囲(強度が <see cref="RecolorMinStrength"/> を超える画素の矩形)を求め、
        /// 混色帯モードのゾーンでは境界の帯を解析して被覆率と塗る色を書き、範囲を帯まで広げる
        /// (<see cref="ZoneState.RcMinX"/> ほか・<see cref="ZoneState.MixAlpha"/>。帯が無ければ null)。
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
                Color32* decontaminatedPixels = z.Decontaminated;
                var rcParams = z.Params;
                float zRegLmid = z.RegLmid;
                float* zRegMidMap = z.RegMidMap;
                float* zRegUpMap = z.RegUpMap;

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
                // の AnalyzeMixtureBand)。対象の画素は mixAlpha ≥ 0、色は decontaminatedPixels に入り、
                // 下のループが読む。無彩サンプル(グレーモード相当)は色度で被覆率を測れないので従来の経路。
                float* mixAlphaLocal = null;
                if (zMixMode && rcMaxX >= 0) {
                    var memo = z.Memo;
                    float* mixAlpha = z.Buffers.MixAlphaOrRent(len);
                    Color zoneMaterial = MostChromaticSample(zone);
                    if (z.MaterialSelected) {
                        // 新しい選択では、素材の色をスポイト色(クリックした濃淡のまま)ではなく、素材の地図の地色から取る
                        // (縁の解析がクリック位置に依らないように。旧の自動調整が内部サンプルで担っていた役目)。
                        zoneMaterial = z.MaterialColor;
                    }
                    if (!memo.Ready) {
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
                        if (z.MaterialSelected) {
                            var materialScene = run.Materials ??= run.SelectionCache != null
                                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(originalPixels, w, h))
                                : new MaterialScene(originalPixels, w, h);
                            thin = ThinLeftoverOf(materialScene, originalPixels);
                        }
                        using (var builder = new PaintListBuilder<MixPaint>()) {
                            AnalyzeMixtureBand(originalPixels, strengthForRecolor, w, h, decontaminationRadius,
                                zRegMidMap, zRegUpMap, zRegLmid,
                                zoneMaterial, includedPx,
                                builder, mixAlpha,
                                rcMinX, rcMinY, rcMaxX, rcMaxY,
                                out memo.MixMinX, out memo.MixMinY, out memo.MixMaxX, out memo.MixMaxY,
                                mixExcluded, cancellationToken, zone, thin, z.MaterialSelected, MaterialBandOf(run, z));
                            memo.Mix = builder.Build();
                        }
                        _sub.Mark(SpMixBand);
                        // 淡い地の被覆率: 混色帯の後に、選択が淡い勾配の途中で切れている所の塗りを弱める(PixelProcessor.PaleGround.cs)。
                        PaleGroundResult pg = AnalyzePaleGround(originalPixels, strengthForRecolor, mixAlpha,
                            memo.MixMinX, memo.MixMinY, memo.MixMaxX, memo.MixMaxY, w, h,
                            zRegMidMap, zRegUpMap, zRegLmid, zoneMaterial, includedPx, mixExcluded,
                            rcMinX, rcMinY, rcMaxX, rcMaxY, cancellationToken, z.MaterialSelected);
                        try {
                            ApplyPaleGround(pg, memo, mixAlpha, w, po);
                        } finally {
                            pg.Release();
                        }
                        _sub.Mark(SpPaleGround);
                    } else {
                        // 控えがそろっている: 解析は回さず、被覆率を並びから作り直す。
                        if (memo.Mix == null) {
                            throw new System.InvalidOperationException("段の控えに混色帯の並びが無い");
                        }
                        RestoreMixAlpha(memo, mixAlpha, w, po);
                    }
                    // 塗り(塗り先で決まる最後の式)。
                    PaintMixtureBand(memo.Mix, originalPixels, decontaminatedPixels, in rcParams, zRegLmid, zoneMaterial,
                        CoreParallelism.Options(cancellationToken));
                    // 帯は選択の外側にも伸びるので、ループの範囲を広げる。
                    rcMinX = memo.MixMinX; rcMinY = memo.MixMinY; rcMaxX = memo.MixMaxX; rcMaxY = memo.MixMaxY;
                    mixAlphaLocal = mixAlpha;
                    if (run.Debug != null) {
                        MixtureStrengthRecorder.Record(run, zone, strengthForRecolor, mixAlpha,
                            rcMinX, rcMinY, rcMaxX, rcMaxY);
                    }
                }
                _sub.Mark(SpMixBand);

                z.RcMinX = rcMinX; z.RcMinY = rcMinY; z.RcMaxX = rcMaxX; z.RcMaxY = rcMaxY;
                z.MixAlpha = mixAlphaLocal;
            }
        }
    }
}
