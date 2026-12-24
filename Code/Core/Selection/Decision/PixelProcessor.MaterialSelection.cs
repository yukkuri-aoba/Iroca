// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Iroca
{
    internal static unsafe partial class PixelProcessor
    {
        /// <summary>
        /// 領域と素材の地図(テクスチャの色だけで決まる)。作るのが重いので、選択キャッシュがあれば原本が替わるまで使い回す
        /// (<see cref="SelectionCache.AcquireScene{T}"/>)。持ち方は参照の数: 作った側が 1 つ目を持ち、最後の <see cref="Dispose"/> で解放する。
        /// </summary>
        internal sealed class MaterialScene : SelectionCache.ISharedScene
        {
            private int _refs = 1;
            public int Width { get; }
            public int Height { get; }
            public readonly RegionMap Regions;
            public readonly MaterialMap Materials;

            public MaterialScene(Color32* pixels, int w, int h)
            {
                Width = w;
                Height = h;
                Regions = RegionMap.Build(pixels, w, h, RegionMapSettings.Default);
                Materials = MaterialMap.Build(Regions, Regions.Background);
            }

            public void AddRef() => Interlocked.Increment(ref _refs);

            public void Dispose()
            {
                if (Interlocked.Decrement(ref _refs) == 0) {
                    Materials.ReleaseSoftSources();
                    lock (_sampledBands) {
                        foreach (var held in _sampledBands) {
                            held.Release();
                        }
                        _sampledBands.Clear();
                    }
                    Regions.Dispose();
                }
            }

            // 操作中の縮小の画素への、境の帯の写し(新しい順。SampledBandPixels)と、その数の上限(1 つ約 2.3MB。色だけ変えたコマは段の控えが持つ)。
            private const int MaxSampledBands = 3;
            private readonly List<SampledBandPixels> _sampledBands = new List<SampledBandPixels>();

            /// <summary>帯 edge を縮小の画素(w × h)へ写したものを借りる(使い終わったら Release)。同じ帯の写しがあればそれを返す。</summary>
            internal SampledBandPixels AcquireSampledBand(MaterialMap.SoftEdge edge, int w, int h) {
                lock (_sampledBands) {
                    int k = _sampledBands.FindIndex(b => b.Matches(edge, w, h));
                    SampledBandPixels band = k >= 0 ? _sampledBands[k] : new SampledBandPixels(edge, Regions, Width, Height, w, h);
                    if (k >= 0) {
                        _sampledBands.RemoveAt(k);
                    }
                    _sampledBands.Insert(0, band);
                    if (_sampledBands.Count > MaxSampledBands) {
                        _sampledBands[_sampledBands.Count - 1].Release();
                        _sampledBands.RemoveAt(_sampledBands.Count - 1);
                    }
                    return band.AddRef();
                }
            }

            public void RetainZones(ICollection<string> liveZoneIds) => Materials.RetainZoneBands(liveZoneIds);
        }

        /// <summary>
        /// 新しい選択(T5 の L3)。ゾーンの素材の領域を塗り、縁の混色の画素は素材の側の被覆率にする。
        /// マスクを掛ける前の強度と後段の範囲を返す(<see cref="SelectionResult"/>。旧の選択と同じ形)。
        /// </summary>
        /// <summary>
        /// ゾーンが選ぶ素材の色(素材の地図の地色)。地図は処理(選択キャッシュがあればキャッシュ)が持つものを使い、無ければ作る。
        /// </summary>
        private static Color MaterialColorOf(RunContext run, ColorZone zone)
        {
            int w = run.W, h = run.H;
            Color32* original = run.Original;
            var scene = run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h))
                : new MaterialScene(original, w, h);
            return scene.Materials.GroundColor(zone, w, h);
        }

        // 境の帯の幅(色の階調)。
        private static double MaterialBandWidth() {
            return MaterialMap.SoftEdgeBandWidth;
        }

        /// <summary>新しい選択が領域の単位で決めたもの(<see cref="DecideMaterialRegions"/>)。画素数の大きさの配列は持たない。</summary>
        private struct MaterialDecision {
            /// <summary>硬く選んだ領域(領域番号で引く)。色移りの升に採った島は外れている。</summary>
            public bool[] Selected;
            /// <summary>スポイト色から離れてよい階調(負 = 絞らない)。</summary>
            public int Narrow;
            /// <summary>境の帯と色移りの升(どちらも無ければ null)。</summary>
            public MaterialMap.SoftEdge Edge;
        }

        /// <summary>
        /// 新しい選択の、領域の単位の決定: 領域の選択 → 許容 0 の扱い → 色移りの升 → 境の帯。選択(<see cref="RunMaterialSelection"/>)と、
        /// 選択キャッシュから戻したゾーンの再着色の段(<see cref="MaterialBandOf"/>)の両方がここを通る。手順を分けて書くと、強さと帯が食い違う。
        /// 地図・ゾーンの値・原本だけで決まるので、同じ入力なら同じ結果になる。
        /// </summary>
        private static MaterialDecision DecideMaterialRegions(MaterialScene scene, ColorZone zone, int w, int h, Color32* original, MaterialTrace trace = null) {
            bool[] selected = scene.Materials.SelectedRegions(zone, w, h, out bool[] glintDecisive, trace);
            int narrow = scene.Materials.NarrowLimit(selected, zone);
            // 広さ 0 は何も塗らない(スポイト色と同じ画素だけを塗ると、グラデの等高線に沿った点々になる)。
            if (zone.tolerance <= 0f) {
                Array.Clear(selected, 0, selected.Length);
            }
            // 境の帯: 選択が、なだらかな接触の上で終わる所は、強さを近くの領域の色への近さの比で連続に決める(選んだ升の画素も対象)。
            // 色移りの升: 升に採った島の仮の選択 E は硬い選択から外れる(selected を書き換える)。
            MaterialMap.Tint tint = DebugCaptureHooks.Tint ? scene.Materials.TintRegions(selected, glintDecisive, trace) : null;
            return new MaterialDecision {
                Selected = selected,
                Narrow = narrow,
                Edge = MaterialBandBuild(scene, zone, selected, tint, w, h, original),
            };
        }

        /// <summary>
        /// 境の帯を作り、クリックした色(スポイト位置・シード位置の画素)が選んだ側と少なくとも五分になる倍率 λ を決める
        /// (<see cref="MaterialMap.SoftEdgeClickLambda"/>。位置が無い経路は λ = 1)。
        /// </summary>
        private static MaterialMap.SoftEdge MaterialBandBuild(MaterialScene scene, ColorZone zone, bool[] selected, MaterialMap.Tint tint, int w, int h, Color32* original)
        {
            MaterialMap.SoftEdge edge = scene.Materials.SoftEdgeBand(selected, MaterialBandWidth(), zone.id);
            // 色移りの升: 選んだ素材よりはっきり淡い領域は、選んだ色と白の混色として、画素ごとの割合で塗る。境の帯が無くても、空の帯(升なし)に載せる。
            if (tint != null) {
                if (edge == null) {
                    int regionCount = selected.Length - 1;
                    edge = new MaterialMap.SoftEdge {
                        Listed = new bool[regionCount + 1], Selected = (bool[])selected.Clone(), InBand = new bool[regionCount + 1],
                        Table = new SoftEdgeRegion[0],
                        Width = MaterialBandWidth(),
                    };
                }
                edge.TintOn = tint.On; edge.TintR = tint.R; edge.TintG = tint.G; edge.TintB = tint.B;
                for (int r = 1; r < tint.On.Length; r++) {
                    if (tint.On[r]) {
                        edge.InBand[r] = true;
                    }
                }
                DebugCaptureHooks.SoftEdgeNote?.Invoke($"[tint] regions {tint.Count} area {tint.Area}");
            }
            if (edge == null) {
                return edge;
            }
            int* labels = scene.Regions.Labels;
            double lambda = MaterialMap.ClickEvenOdds;
            for (int s = 0; s < 2; s++) {
                UnityEngine.Vector2 uv = s == 0 ? zone.sampleUV : zone.seedUV;
                if (!(uv.x >= 0f)) {
                    continue;
                }
                PreviewCoords.UvToPixel(uv.x, uv.y, w, h, out int x, out int y);
                int i = y * w + x;
                Color32 c = original[i];
                lambda = Math.Max(lambda, scene.Materials.SoftEdgeClickLambda(edge, labels[i], c.r, c.g, c.b));
            }
            edge.Lambda = lambda;
            if (lambda > 1.0) {
                DebugCaptureHooks.SoftEdgeNote?.Invoke($"[soft-edge] click lambda {lambda:G6}");
            }
            return edge;
        }

        private static SelectionResult RunMaterialSelection(RunContext run, ColorZone zone, ZoneBuffers zb, NativeBitMask zoneMaskLayer, bool zMixMode)
        {
            // 操作中で、このゾーンを元の解像度で一度でも選んだ(確定か操作中の写しが控えた)ときだけ、元の解像度で選んで縮める。
            // 一度も選んでいない最初の 1 回は、地図があっても縮小の道で先に出す(元の解像度の境の帯を作り終えるまで、大きな面では
            // 数秒なにも出ないため。ユーザーの判断「粗くても先に出す」)。確定が届けば置き換わり、次の操作から元の解像度で選ぶ。
            if (run.FullSource != null && (run.FullSource.W != run.W || run.FullSource.H != run.H)
                && run.FullSource.Cache.HasZoneSelection(zone.id, run.FullSource.W, run.FullSource.H)) {
                return RunMaterialSelectionFromFull(run, zone, zb, zoneMaskLayer, zMixMode);
            }
            int w = run.W, h = run.H, len = run.Len;
            Color32* original = run.Original;
            var selectionCache = run.SelectionCache;
            int maskW = run.MaskW, maskH = run.MaskH;
            ulong* commonMask = run.CommonBits;
            ulong* zoneMask = NativeBitMask.BitsOf(zoneMaskLayer);
            // 選択キャッシュ(旧の選択と同じ使い方): 選択に効く入力(ゾーンの値・全体設定・マスクの寸法)の鍵が同じで、除外が 1 画素も
            // 変わっていなければ、保存した選択を写して地図の取得から全部省く。色だけ変えた手・同じ設定でもう一度、で効く。
            // 鍵は旧の選択の鍵(BuildSelectionKey)に管と新しい選択の印を足したもの。
            string selKey = null;
            if (selectionCache != null)
            {
                var match = run.SelectionOnly != null ? run.SelectionOnly.Match : SelectionMatch.Paint;
                float edgeFeather = run.EdgeFeather, relaxedSatMin = run.RelaxedSatMin;
                int antiAliasCleanup = run.AntiAliasCleanup, holeFillPasses = run.HoleFillPasses, holeFillMinNeighbors = run.HoleFillMinNeighbors;
                selKey = BuildSelectionKey(zone, edgeFeather, antiAliasCleanup, holeFillPasses, holeFillMinNeighbors,
                    relaxedSatMin, maskW, maskH, zMixMode, match, material: true);
                SelectionCache.MaskReuseCheck exclusionUnchanged = (oldCommon, oldZone) => ExclusionUnchanged(maskW, maskH, oldCommon, oldZone, commonMask, zoneMask);
                // 操作中の縮小の写し(RunMaterialSelectionFromFull)が元の解像度の選択を回しているときは、項目が合う(取り出す前)ところで
                // 項目の番号を渡す。縮小後の強さを写し側が持っていれば、ここで止まる(全画素の取り出し・書き出し・縮小をしない)。
                // 項目が合うかの見方(鍵・除外マスクの比べ直し)は下の取り出しと同じで、値は写さない。
                var probe = run.SelectionOnly?.Probe;
                if (probe != null) {
                    probe.EntryId = 0;
                    if (selectionCache.TryCopy(zone.id, selKey, w, h, null, run.CommonMask, zoneMaskLayer, exclusionUnchanged,
                            out _, out long probedEntryId) && probe.TryServe(probedEntryId)) {
                        probe.EntryId = probedEntryId;
                        return new SelectionResult { Served = true };
                    }
                }
                float* restored = zb.Strength = s_floatPool.Rent(len);
                if (selectionCache.TryCopy(zone.id, selKey, w, h, restored, run.CommonMask, zoneMaskLayer, exclusionUnchanged,
                        out var cachedBox, out long cachedEntryId))
                {
                    if (probe != null) {
                        probe.EntryId = cachedEntryId;
                    }
                    return new SelectionResult { Strength = restored, Box = cachedBox, CacheEntryId = cachedEntryId };
                }
                s_floatPool.Return(restored);
                zb.Strength = null;
            }
            var scene = run.Materials ??= run.SelectionCache != null
                ? run.SelectionCache.AcquireScene(w, h, () => new MaterialScene(original, w, h))
                : new MaterialScene(original, w, h);
            RegionMap regions = scene.Regions;
            // 追跡(新しい選択の領域ごとの理由)は、デバッグの記録があるときだけ作る。無ければ null で、段は何も記録しない。
            MaterialTrace trace = run.Debug != null ? new MaterialTrace(regions.RegionCount + 1) : null;
            MaterialDecision decision = DecideMaterialRegions(scene, zone, w, h, original, trace);
            bool[] selected = decision.Selected;
            int narrow = decision.Narrow;
            MaterialMap.SoftEdge edge = decision.Edge;
            byte sampleR = (byte)Mathf.Clamp(Mathf.RoundToInt(zone.sampleColor.r * 255f), 0, 255);
            byte sampleG = (byte)Mathf.Clamp(Mathf.RoundToInt(zone.sampleColor.g * 255f), 0, 255);
            byte sampleB = (byte)Mathf.Clamp(Mathf.RoundToInt(zone.sampleColor.b * 255f), 0, 255);
            bool WithinNarrow(Color32 c) => narrow < 0
                || (Math.Abs(c.r - sampleR) <= narrow && Math.Abs(c.g - sampleG) <= narrow && Math.Abs(c.b - sampleB) <= narrow);

            if (trace != null) {
                trace.Finish(selected);
                trace.MarkTintAndBand(edge);
            }
            zb.Band = edge;
            zb.BandKnown = true;
            if (run.SelectionOnly?.Probe is FullSelectionProbe bandTo) {
                bandTo.Band = edge;
                bandTo.BandKnown = true;
            }
            MaterialMap map = scene.Materials;
            float* strength = zb.Strength = s_floatPool.Rent(len);
            var strengthLocal = strength;
            Color32* originalLocal = original;
            int* labels = regions.Labels;
            // 余白(背景の面)は、クリックが背景の上でなければ塗らない(境の帯・色移りの升にも載せない)。クリックの場所が無いゾーンは従来どおり。
            bool[] backgroundSkip = zone.HasSampleUV ? map.BackgroundToSkip(zone, w, h) : null;
            int[] maskColOf = run.MaskColOf, maskRowBase = run.MaskRowBase;
            // 帯の強さは、同じ領域・同じ色なら同じ値なので、スレッドごとの小さな控え(MaterialMap.SoftEdgeMemo)に覚える。
            // 加えて、画素ごとの強さの控え(SoftEdgeSourceMemo。F の控えと同じ帯の鍵・同じ索引)を借りる。同じ帯の間(許容範囲だけ動かした手・
            // 色だけ変えた手)は、強さが (帯・領域・画素の色) だけで決まるので、手をまたいで使い回して exp の和を回さない。
            // 選択キャッシュが無い処理(地図を使い回さない)・上限を超える帯は null で、今までどおり計算する。
            // さらにその前に、組の控え((領域, 色) → 強さ。帯の画素の 1% ほどの組で足りるので、画素ごとの控えの上限を超える帯でも持てる)を借りる。
            // 組の控えがあれば画素ごとの控えは借りない(組の控えが作れなかった帯・組が多すぎる帯だけが、画素ごとの控え → スレッドごとの控えへ落ちる)。
            using SoftEdgePairMemo pairMemo = edge != null && run.SelectionCache != null ? map.AcquireSoftPairs(edge, (byte*)original, w, h) : null;
            using SoftEdgeSourceMemo pixelMemo = edge != null && run.SelectionCache != null && pairMemo == null ? map.AcquireSoftSource(edge, w, h) : null;
            Parallel.For(0, h, run.Po, () => edge != null && pairMemo == null ? new MaterialMap.SoftEdgeMemo() : null, (y, loopState, memo) =>
            {
                int rowOff = y * w;
                long lastPairKey = -1L;
                int lastPairSlot = -1;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x;
                    int label = labels[i];
                    if (backgroundSkip != null && backgroundSkip[label]) {
                        strengthLocal[i] = 0f;
                        continue;
                    }
                    if (edge != null && edge.TintOn != null && edge.TintOn[label]) {
                        // 色移りの升: 画素を「白 + 選んだ色 F の混ざり + 無彩の陰」とみなし、F の混ざりの割合だけを取る。
                        // 無彩の軸を除いた成分で b = clamp01((p⊥·F⊥) / |F⊥|²)(p⊥ = p − mean(p)·(1,1,1))。画素の色だけで決まる。
                        Color32 c = originalLocal[i];
                        float fmean = (edge.TintR[label] + edge.TintG[label] + edge.TintB[label]) / 3f;
                        float pmean = (c.r + c.g + c.b) / 3f;
                        float ar = edge.TintR[label] - fmean, ag = edge.TintG[label] - fmean, ab = edge.TintB[label] - fmean;
                        float sT = ((c.r - pmean) * ar + (c.g - pmean) * ag + (c.b - pmean) * ab) / (ar * ar + ag * ag + ab * ab);
                        strengthLocal[i] = WithinNarrow(c) && !IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask)
                            ? (sT < 0f ? 0f : (sT > 1f ? 1f : sT)) : 0f;
                        continue;
                    }
                    if (edge != null && edge.Listed[label]) {
                        Color32 c = originalLocal[i];
                        if (!WithinNarrow(c) || IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask)) {
                            strengthLocal[i] = 0f;
                            continue;
                        }
                        // 組の控え(領域, 色)か画素ごとの控えに強さがあれば使う。無ければ計算して書く(同じ組・画素へ別の仕事が書いても同じ値。SoftEdgeSourceMemo.StoreStrength)。
                        float* slot = null;
                        if (pairMemo != null) {
                            long pairKey = SoftEdgePairMemo.KeyOf(label, c.r, c.g, c.b);
                            if (pairKey != lastPairKey) {
                                lastPairKey = pairKey;
                                lastPairSlot = pairMemo.Find(pairKey);
                            }
                            if (lastPairSlot >= 0) {
                                slot = pairMemo.StrengthAt(lastPairSlot);
                            }
                        } else if (pixelMemo != null) {
                            slot = pixelMemo.StrengthSlotAt(x, y);
                        }
                        if (slot != null && SoftEdgeSourceMemo.TryGetStrength(slot, out float known)) {
                            strengthLocal[i] = known;
                            continue;
                        }
                        float computed = memo != null ? memo.Strength(map, edge, label, c.r, c.g, c.b) : map.SoftEdgeStrength(edge, label, c.r, c.g, c.b);
                        if (slot != null) {
                            SoftEdgeSourceMemo.StoreStrength(slot, computed);
                        }
                        strengthLocal[i] = computed;
                        continue;
                    }
                    bool ok = selected[label] && WithinNarrow(originalLocal[i]) && !IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask);
                    strengthLocal[i] = ok ? 1f : 0f;
                }
                return memo;
            }, memo => { });

            // 2 つの領域の混色の画素: 片方だけが選ばれていれば、その側の被覆率。
            byte* mix = regions.Mix;
            int* index = regions.MixtureIndex;
            int* partner = regions.MixturePartner;
            for (int k = 0; k < regions.MixturePixels; k++)
            {
                int i = index[k];
                if (edge != null && edge.TintOn != null && edge.TintOn[labels[i]]) {
                    // 升の領域の混色の画素: 升の式(上の b)で塗る。相手が選んだ領域か同じ島の升なら b のまま、
                    // 相手が選んでいない別の部品なら、相手の色みを F の混ざりと数えないよう、自分の側の被覆率を掛ける。
                    int pr = partner[k], own0 = labels[i];
                    bool sameF = edge.TintOn[pr] && edge.TintR[pr] == edge.TintR[own0] && edge.TintG[pr] == edge.TintG[own0] && edge.TintB[pr] == edge.TintB[own0];
                    if (!selected[pr] && !sameF) {
                        strength[i] *= mix[i] / 255f;
                    }
                    continue;
                }
                bool own = selected[labels[i]], other = selected[partner[k]];
                if (own == other) continue;
                if (IsExcludedAt(maskColOf, maskRowBase, i % w, i / w, commonMask, zoneMask)) continue;
                if (!WithinNarrow(original[i])) continue;
                float cover = mix[i] / 255f;
                strength[i] = own ? cover : 1f - cover;
            }

            // 幅 2 画素以下の細い領域(1 画素幅の縁の列)の画素: 選ばれた側と選ばれていない側の色を結ぶ線分に乗っていれば、混色として被覆率にする。
            if (regions.ThinRegions > 0) {
                ApplyThinFringe(regions, original, selected, strength, w, h, run.Po, edge != null ? edge.TintOn : null,
                    (x, y) => IsExcludedAt(maskColOf, maskRowBase, x, y, commonMask, zoneMask), WithinNarrow);
            }

            // 除外は壁: 連続領域のシードがあるとき、除外した画素で切り離された面は塗らない(領域のつながり KeepConnected は除外を見ず、
            // 1 つの領域が線の両側にまたがることもあるので、画素でたどる)。除外が 1 画素も無ければ何もしない。
            if (zone.useFloodFill && zone.seedUV.x >= 0f) {
                PreviewCoords.UvToPixel(zone.seedUV.x, zone.seedUV.y, w, h, out int seedX, out int seedY);
                CutBehindExclusion(strength, w, h, seedX, seedY, labels, selected, edge, maskColOf, maskRowBase, maskW, maskH, commonMask, zoneMask, run.Po);
            }

            // 不透明な選択にもスポイト位置にもつながらない半透明は塗らない(別の部位の半透明の重ね)。
            int keepX = -1, keepY = -1;
            if (zone.HasSampleUV) PreviewCoords.UvToPixel(zone.sampleUV.x, zone.sampleUV.y, w, h, out keepX, out keepY);
            DropDetachedTranslucent(strength, run.Original, w, h, keepX, keepY, run.Ct);

            int blurRadius = run.EdgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt(run.EdgeFeather * GaussianRadiusPerSigma) : 0;
            int margin = run.HoleFillPasses + Mathf.Max(0, run.AntiAliasCleanup) + blurRadius + 2;
            bool has = TryComputeStrengthBBox(strength, w, h, 0f, out int minX, out int minY, out int maxX, out int maxY, run.Ct);
            var box = new SelectionCache.PostBox
            {
                Has = has,
                MinX = has ? Mathf.Max(0, minX - margin) : 0,
                MinY = has ? Mathf.Max(0, minY - margin) : 0,
                MaxX = has ? Mathf.Min(w - 1, maxX + margin) : 0,
                MaxY = has ? Mathf.Min(h - 1, maxY + margin) : 0,
            };
            if (trace != null) {
                FillMaterialTrace(trace, scene, strength, w, h);
                run.Debug.RecordMaterialTrace(zone.id, trace);
            }
            // 計算し直した手でも項目の番号を返す。この手で終わった段の控えが項目に添うので、次に色だけ変えた手から判定を飛ばせる。
            long entryId = selKey != null
                ? selectionCache.StoreFrom(zone.id, selKey, strength, box, run.CommonMask, zoneMaskLayer, maskW, maskH, w, h, run.Ct)
                : 0;
            return new SelectionResult { Strength = strength, Box = box, CacheEntryId = entryId };
        }

        /// <summary>
        /// 除外が無ければシードから 4 近傍で届く画素(塗る画素と、除外した画素のうち塗る側になりうる領域のもの = 壁)のうち、壁を通らないと
        /// 届かないものの強さを 0 にする。シードの画素が塗られない・除外されているときは何もしない。
        /// たどる単位は行の中の連続(ラン)で、作業配列の大きさはランの数に比例する(画素数の大きさの配列は持たない)。
        /// 塗るランと壁のランを 1 つの一覧に並べ、先に塗るランどうしだけをつなぎ(除外を避けたつながり)、続けて壁も通してつなぐ
        /// (除外が無かったときのつながり)。画素を読むのは、数えるときと書き出すときの 2 回だけ。
        /// </summary>
        private static void CutBehindExclusion(float* strength, int w, int h, int seedX, int seedY, int* labels, bool[] selected,
            MaterialMap.SoftEdge edge, int[] maskColOf, int[] maskRowBase, int maskW, int maskH, ulong* commonMask, ulong* zoneMask, ParallelOptions po) {
            bool[] maskRows = maskColOf != null ? MaskRowsWithBits(maskW, maskH, commonMask, zoneMask) : null;
            if (maskRows == null || !(strength[seedY * w + seedX] > 0f)
                || IsExcludedAt(maskColOf, maskRowBase, seedX, seedY, commonMask, zoneMask)) {
                return;
            }
            var runs = new RunForest(h);
            try {
                Parallel.For(0, h, po, y => {
                    runs.RowFirst[y + 1] = ScanRuns(y, null, null, null, out runs.RowHasWall[y]);
                });
                if (Array.IndexOf(runs.RowHasWall, true) < 0) {
                    return;     // 除外は塗る側の領域に掛かっていない
                }
                runs.Allocate();
                int* start = runs.Start, end = runs.End;
                RunKind* kind = runs.Kind;
                Parallel.For(0, h, po, y => {
                    int first = runs.RowFirst[y];
                    ScanRuns(y, start + first, end + first, kind + first, out _);
                });

                int seedRun = runs.RunAt(seedY, seedX);
                runs.Connect(false, po.CancellationToken);
                if (!runs.MarkOpenOutside(runs.Find(seedRun))) {
                    return;     // 除外を避けても全部つながっている
                }
                runs.Connect(true, po.CancellationToken);
                bool[] cutRows = runs.MarkCut(runs.Find(seedRun));
                Parallel.For(0, h, po, y => {
                    if (!cutRows[y]) {
                        return;
                    }
                    float* row = strength + (long)y * w;
                    for (int k = runs.RowFirst[y]; k < runs.RowFirst[y + 1]; k++) {
                        if (kind[k] == RunKind.Cut) {
                            for (int x = start[k]; x < end[k]; x++) {
                                row[x] = 0f;
                            }
                        }
                    }
                });
            } finally {
                runs.Release();
            }

            // 除外が無かったとしたら塗る側になりうる領域か(除外した画素を通れるか)。
            bool Passable(int label) => selected[label] || (edge != null && label > 0
                && (edge.Listed[label] || (edge.TintOn != null && edge.TintOn[label])));

            // 行 y のランを数える(start が null でなければ書き出す)。
            int ScanRuns(int y, int* start, int* end, RunKind* kind, out bool hasWall) {
                const long BothOne = 0x3F8000003F800000L;   // 1f が 2 つ並んだビット
                int count = 0, width = w;
                float* row = strength + (long)y * width;
                hasWall = false;
                if (!maskRows[maskRowBase[y] / maskW]) {
                    // 除外の無い行(ほとんどの行): 塗る画素の連続だけ。同じ値の並び(0 か 1)は 2 画素ずつ読む。
                    int x = 0;
                    while (true) {
                        while (x + 1 < width && *(long*)(row + x) == 0L) {
                            x += 2;
                        }
                        while (x < width && !(row[x] > 0f)) {
                            x++;
                        }
                        if (x >= width) {
                            return count;
                        }
                        int from = x;
                        while (x < width && row[x] > 0f) {
                            x++;
                            while (x + 1 < width && *(long*)(row + x) == BothOne) {
                                x += 2;
                            }
                        }
                        if (start != null) {
                            start[count] = from;
                            end[count] = x;
                            kind[count] = RunKind.Open;
                        }
                        count++;
                    }
                }
                int* rowLabels = labels + (long)y * width;
                int[] colOf = maskColOf, rowBase = maskRowBase;
                ulong* common = commonMask, own = zoneMask;
                RunKind current = RunKind.None;
                int runFrom = 0;
                for (int x = 0; x <= width; x++) {
                    RunKind here = RunKind.None;
                    if (x < width) {
                        if (IsExcludedAt(colOf, rowBase, x, y, common, own)) {
                            here = Passable(rowLabels[x]) ? RunKind.Wall : RunKind.None;
                        } else {
                            here = row[x] > 0f ? RunKind.Open : RunKind.None;
                        }
                    }
                    if (here == current) {
                        continue;
                    }
                    if (current != RunKind.None) {
                        if (start != null) {
                            start[count] = runFrom;
                            end[count] = x;
                            kind[count] = current;
                        }
                        count++;
                    }
                    hasWall |= here == RunKind.Wall;
                    current = here;
                    runFrom = x;
                }
                return count;
            }
        }

        /// <summary>ランの種類。Outside = 塗るランのうち、除外を避けるとシードに届かないもの。Cut = そのうち、除外が無ければ届いたもの。</summary>
        private enum RunKind : byte { None, Open, Wall, Outside, Cut }

        /// <summary>
        /// 行ごとのランと、そのつながり(素集合)。<see cref="RowFirst"/> に行ごとの本数を、<see cref="RowHasWall"/> に壁の有無を書いてから
        /// <see cref="Allocate"/> で作業配列を借り、ランを書いてから <see cref="Connect"/> する。借りた配列は <see cref="Release"/> で返す。
        /// </summary>
        private sealed class RunForest {
            public readonly int[] RowFirst;     // 行の先頭のランの番号(長さ 行数 + 1)
            public readonly bool[] RowHasWall;
            public int* Start, End;             // ランの左端と右端の次
            public RunKind* Kind;
            private int* _parent;

            public RunForest(int rows) {
                RowFirst = new int[rows + 1];
                RowHasWall = new bool[rows];
            }

            private int Count => RowFirst[RowFirst.Length - 1];

            public void Allocate() {
                for (int y = 1; y < RowFirst.Length; y++) {
                    RowFirst[y] += RowFirst[y - 1];
                }
                int n = Math.Max(1, Count);
                Start = s_intPool.Rent(n);
                End = s_intPool.Rent(n);
                Kind = (RunKind*)s_bytePool.Rent(n);
                _parent = s_intPool.Rent(n);
                for (int k = 0; k < n; k++) {
                    _parent[k] = k;
                }
            }

            /// <summary>
            /// 隣り合うランをつなぐ。throughWalls が偽なら塗るランどうしだけ、真なら片方でも壁の組だけ(偽の後に続けて呼ぶと、壁も通したつながりになる)。
            /// </summary>
            public void Connect(bool throughWalls, CancellationToken ct) {
                for (int y = 0; y < RowHasWall.Length; y++) {
                    ct.ThrowIfCancellationRequested();
                    int k = RowFirst[y], kEnd = RowFirst[y + 1];
                    if (throughWalls && RowHasWall[y]) {
                        // 同じ行で端が接するランは、必ず種類が違う(塗るランと壁)。
                        for (int j = k + 1; j < kEnd; j++) {
                            if (End[j - 1] == Start[j]) {
                                Join(j - 1, j);
                            }
                        }
                    }
                    if (y == 0 || (throughWalls && !RowHasWall[y] && !RowHasWall[y - 1])) {
                        continue;
                    }
                    int up = RowFirst[y - 1], upEnd = k;
                    while (up < upEnd && k < kEnd) {
                        if (Start[up] < End[k] && Start[k] < End[up] && (Kind[up] == RunKind.Wall || Kind[k] == RunKind.Wall) == throughWalls) {
                            Join(up, k);
                        }
                        if (End[up] < End[k]) {
                            up++;
                        } else {
                            k++;
                        }
                    }
                }
            }

            /// <summary>塗るランのうち、根が seedRoot でないものに Outside の印を付ける。1 つも無ければ偽。</summary>
            public bool MarkOpenOutside(int seedRoot) {
                bool any = false;
                for (int k = 0; k < Count; k++) {
                    if (Kind[k] == RunKind.Open && Find(k) != seedRoot) {
                        Kind[k] = RunKind.Outside;
                        any = true;
                    }
                }
                return any;
            }

            /// <summary>Outside のランのうち、根が seedRoot になったものに Cut の印を付け、それがある行を返す。</summary>
            public bool[] MarkCut(int seedRoot) {
                var rows = new bool[RowHasWall.Length];
                for (int y = 0; y < rows.Length; y++) {
                    for (int k = RowFirst[y]; k < RowFirst[y + 1]; k++) {
                        if (Kind[k] == RunKind.Outside && Find(k) == seedRoot) {
                            Kind[k] = RunKind.Cut;
                            rows[y] = true;
                        }
                    }
                }
                return rows;
            }

            private void Join(int a, int b) {
                a = Find(a);
                b = Find(b);
                if (a != b) {
                    _parent[b] = a;
                }
            }

            public int Find(int k) {
                while (_parent[k] != k) {
                    _parent[k] = _parent[_parent[k]];
                    k = _parent[k];
                }
                return k;
            }

            public int RunAt(int y, int x) {
                int k = RowFirst[y];
                while (End[k] <= x) {
                    k++;
                }
                return k;
            }

            public void Release() {
                if (Start != null) {
                    s_intPool.Return(Start);
                }
                if (End != null) {
                    s_intPool.Return(End);
                }
                if (Kind != null) {
                    s_bytePool.Return((byte*)Kind);
                }
                if (_parent != null) {
                    s_intPool.Return(_parent);
                }
                Start = End = _parent = null;
                Kind = null;
            }
        }

        /// <summary>
        /// 操作中(縮小した画像)の処理で使う、元の解像度の入力。縮小した画像で領域・素材の地図を作り直すと、選択が確定(元の解像度)と
        /// 食い違う(細い境が縮小でつぶれて連結が変わる・領域の定数は画素の絶対値)ので、選択は元の解像度で決めて、縮小の画素へ平均で写す。
        /// 持ち主は呼び出し側(処理が返るまで保つ)。Cache は元の解像度の選択キャッシュ(確定の処理と同じものなら領域・素材の地図を使い回す)。
        /// </summary>
        internal sealed class ProxyFromFull
        {
            public Color32* Pixels;
            public int W, H;
            public RecolorSettings Settings;
            public MaskSnapshot Masks;
            public SelectionCache Cache;
        }

        /// <summary>
        /// 操作中の処理を、元の解像度の選択で行えるなら <see cref="ProxyFromFull"/> を作る(行えなければ null = 縮小した画像で選ぶ今の道)。
        /// 行える条件: 新しい選択が有効で、元の解像度の領域・素材の地図を <paramref name="cache"/> が既に持っている
        /// (確定の処理か自動調整の受け渡しが作ったもの)。地図が無い最初の 1 回は縮小の道で出し、操作を止めない(元の解像度の地図を
        /// 作ると 4K で 0.4〜1.1 秒かかる)。地図ができた次の回から切り替わる。地図があっても、元の解像度で一度も選んでいないゾーンは
        /// そのゾーンだけ縮小の道で選ぶ(<see cref="RunMaterialSelection"/>。境の帯を作る間、操作を止めない)。作った物が指す画素・マスクの持ち主は呼び出し側で、
        /// 操作中の処理が返るまで保つこと(ここでは参照を足さない)。
        /// </summary>
        internal static ProxyFromFull TryCreateProxyFromFull(Color32* pixels, int w, int h, in RecolorSettings settings,
            MaskSnapshot masks, SelectionCache cache)
        {
            if (!DebugCaptureHooks.UseMaterialSelection || pixels == null || cache == null || !cache.HasScene(w, h)) {
                return null;
            }
            return new ProxyFromFull { Pixels = pixels, W = w, H = h, Settings = settings, Masks = masks, Cache = cache };
        }

        /// <summary>
        /// 元の解像度で選択を決め(<see cref="SimulateSelection"/>。確定の処理と同じ道・同じ強度)、縮小した画素の強さにする
        /// (<see cref="BoxDownsampleStrength"/>)。縮小した画像の領域の地図は選択に使わない。
        /// 境の帯は元の解像度の地図から引く(<see cref="MaterialBandOf"/>)。帯を捨てると、帯の升の画素の混ぜ直しと統計の数え方が確定と変わり、
        /// 選んでいない淡い所まで塗り先の色で塗られたり、無彩の面の明るさが変わったりする。
        ///
        /// 縮小後の強さは、縮小用の選択キャッシュ(<see cref="RunContext.SelectionCache"/>)の項目に控える。鍵は
        /// 「元の解像度の選択キャッシュの項目の番号 + 縮小側の選択の鍵」(<see cref="ProxyStrengthKey"/>)。項目の番号は選択キャッシュを
        /// 作るたびに進む通し番号で、元の解像度の選択の鍵・除外マスクの中身・原本ごとに別になる(元の解像度の選択が同じ項目を取り出せる
        /// ときだけ、同じ番号になる)ので、同じ番号 = 縮小前の強さが同じ。縮小の寸法は項目の寸法(<c>W</c>・<c>H</c>)が見る。
        /// 同じ項目の間(色だけ変えたコマ)は、元の解像度の取り出し・書き出し・縮小を飛ばし、返す項目の番号も渡す
        /// (<see cref="SelectionResult.CacheEntryId"/>)ので、段の控え(<see cref="StageMemo"/>)も縮小の道と同じに効く。
        /// 元の解像度の選択を計算し直したコマは項目の番号が分からないので控えない(次のコマで同じ項目を取り出したときに控える)。
        /// 控えが使えない・使わない場合(縮小用の選択キャッシュが無い・ゾーンに含めるマスクがある)は、いつもの道(控えず、番号は 0)。
        /// 含めるマスクは、元の解像度の選択の出力(強さ)に掛かる(<see cref="ApplyInclude"/>)のに、項目の番号の鍵に入らないので、
        /// あるゾーンは控えを使わない。
        /// </summary>
        private static SelectionResult RunMaterialSelectionFromFull(RunContext run, ColorZone zone, ZoneBuffers zb,
            NativeBitMask zoneMaskLayer, bool zMixMode)
        {
            var fs = run.FullSource;
            int w = run.W, h = run.H, len = run.Len;
            float* strength = zb.Strength = s_floatPool.Rent(len);
            float* full = s_floatPool.Rent(fs.W * fs.H);
            var cache = run.SelectionCache;
            bool keep = cache != null && cache.KeepsWholeSelection && !string.IsNullOrEmpty(zone.id)
                && !(fs.Masks?.zoneIncludes != null && fs.Masks.zoneIncludes.ContainsKey(zone.id));
            FullSelectionProbe probe = null;
            string proxyKeyTail = null;
            SelectionCache.PostBox servedBox = default;
            long servedEntryId = 0;
            bool served = false;
            if (keep) {
                int maskW = run.MaskW, maskH = run.MaskH;
                ulong* commonMask = run.CommonBits;
                ulong* zoneMask = NativeBitMask.BitsOf(zoneMaskLayer);
                proxyKeyTail = BuildSelectionKey(zone, run.EdgeFeather, run.AntiAliasCleanup, run.HoleFillPasses, run.HoleFillMinNeighbors,
                    run.RelaxedSatMin, maskW, maskH, zMixMode, SelectionMatch.Paint, material: true);
                var commonLayer = run.CommonMask;
                float* servedInto = strength;
                probe = new FullSelectionProbe {
                    TryServe = fullEntryId => {
                        if (cache.TryCopy(zone.id, ProxyStrengthKey(fullEntryId, proxyKeyTail), w, h, servedInto, commonLayer, zoneMaskLayer,
                                (oldCommon, oldZone) => ExclusionUnchanged(maskW, maskH, oldCommon, oldZone, commonMask, zoneMask),
                                out servedBox, out servedEntryId)) {
                            served = true;
                            return true;
                        }
                        return false;
                    },
                };
            }
            SelectionCache.PostBox box;
            try {
                SimulateSelectionCore(fs.Pixels, fs.W, fs.H, zone, in fs.Settings, fs.Masks, null, full, run.Ct, fs.Cache, SelectionMatch.Paint, probe);
                if (!served) {
                    BoxDownsampleStrength(full, fs.W, fs.H, strength, w, h, run.Po);
                }
            } finally {
                s_floatPool.Return(full);
            }
            zb.BandFromFull = true;   // 境の帯は、要る段が元の解像度の地図から引く(MaterialBandOf)
            if (probe != null && probe.BandKnown) {
                zb.Band = probe.Band;   // このコマで選び直したなら、選択が決めた帯をそのまま使う
                zb.BandKnown = true;
            }
            if (served) {
                return new SelectionResult { Strength = strength, Box = servedBox, CacheEntryId = servedEntryId };
            }
            int blurRadius = run.EdgeFeather > EdgeFeatherBlurMin ? Mathf.CeilToInt(run.EdgeFeather * GaussianRadiusPerSigma) : 0;
            int margin = run.HoleFillPasses + Mathf.Max(0, run.AntiAliasCleanup) + blurRadius + 2;
            bool has = TryComputeStrengthBBox(strength, w, h, 0f, out int minX, out int minY, out int maxX, out int maxY, run.Ct);
            box = new SelectionCache.PostBox
            {
                Has = has,
                MinX = has ? Mathf.Max(0, minX - margin) : 0,
                MinY = has ? Mathf.Max(0, minY - margin) : 0,
                MaxX = has ? Mathf.Min(w - 1, maxX + margin) : 0,
                MaxY = has ? Mathf.Min(h - 1, maxY + margin) : 0,
            };
            // 元の解像度の選択が項目を取り出して縮小した(項目の番号が分かる)なら、縮小後の強さを控える。
            if (probe != null && probe.EntryId != 0) {
                cache.StoreFrom(zone.id, ProxyStrengthKey(probe.EntryId, proxyKeyTail), strength, box, run.CommonMask, zoneMaskLayer,
                    run.MaskW, run.MaskH, w, h, run.Ct);
            }
            return new SelectionResult { Strength = strength, Box = box };
        }

        /// <summary>
        /// 縮小後の強さの控え(<see cref="RunMaterialSelectionFromFull"/>)の鍵。先頭の "ff|" で、縮小した画像で選ぶ道の鍵
        /// (<see cref="BuildSelectionKey"/> は数字で始まる)と取り違えない。
        /// </summary>
        private static string ProxyStrengthKey(long fullEntryId, string proxyKeyTail) {
            return "ff|" + fullEntryId + "|" + proxyKeyTail;
        }

        /// <summary>強さの箱平均の縮小(<see cref="BoxDownsampleRegionInto"/> と同じ区切り)。</summary>
        private static void BoxDownsampleStrength(float* src, int srcW, int srcH, float* dst, int dstW, int dstH, ParallelOptions po)
        {
            float scale = srcW >= srcH ? dstW / (float)srcW : dstH / (float)srcH;
            var cols = new int[dstW * 2];
            for (int x = 0; x < dstW; x++) {
                int sx0 = Mathf.Clamp(Mathf.FloorToInt(x / scale), 0, srcW - 1);
                cols[2 * x] = sx0;
                cols[2 * x + 1] = Mathf.Clamp(Mathf.CeilToInt((x + 1f) / scale) - 1, sx0, srcW - 1);
            }
            Parallel.For(0, dstH, po, y => {
                int sy0 = Mathf.Clamp(Mathf.FloorToInt(y / scale), 0, srcH - 1);
                int sy1 = Mathf.Clamp(Mathf.CeilToInt((y + 1f) / scale) - 1, sy0, srcH - 1);
                for (int x = 0; x < dstW; x++) {
                    int sx0 = cols[2 * x], sx1 = cols[2 * x + 1];
                    double sum = 0.0;
                    for (int ky = sy0; ky <= sy1; ky++) {
                        float* p = src + (long)ky * srcW;
                        for (int kx = sx0; kx <= sx1; kx++) {
                            if (p[kx] > RecolorMinStrength) {
                                sum += p[kx];
                            }
                        }
                    }
                    // 元の解像度で「塗らない」強さ(RecolorMinStrength 以下)は 0 として平均する。0 でない微小な値が広く残ると、
                    // 後ろの段(デコンタミの背景の数え)が「選んだ画素」と読んで、背景の無い所を内部に固めてしまう。
                    double avg = sum / ((long)(sy1 - sy0 + 1) * (sx1 - sx0 + 1));
                    dst[(long)y * dstW + x] = avg > RecolorMinStrength ? (float)avg : 0f;
                }
            });
        }

        /// <summary>
        /// 追跡に、領域の表示用の情報(面積・代表色・素材・選択段の強さの平均)と、画素ごとの理由の画像を書き足す。記録があるときだけ呼ぶ(画素数に比例する)。
        /// </summary>
        private static void FillMaterialTrace(MaterialTrace trace, MaterialScene scene, float* strength, int w, int h) {
            RegionMap regions = scene.Regions;
            int n = regions.RegionCount;
            int* labels = regions.Labels;
            RegionInfo* table = regions.Regions;
            trace.Width = w;
            trace.Height = h;
            trace.Area = new int[n + 1];
            trace.Rgb = new byte[(n + 1) * 3];
            trace.Material = new int[n + 1];
            trace.SubMaterial = new int[n + 1];
            trace.Merges = scene.Materials.MergeRecords;
            trace.MeanStrength = new float[n + 1];
            var sum = new double[n + 1];
            var count = new long[n + 1];
            int len = w * h;
            byte* pixelReason = s_bytePool.Rent(len);
            try {
                for (int i = 0; i < len; i++) {
                    int r = labels[i];
                    if (r <= 0 || r > n) {
                        pixelReason[i] = 0;
                        continue;
                    }
                    sum[r] += strength[i];
                    count[r]++;
                    pixelReason[i] = (byte)(trace.Reason[r] | ((trace.Flags[r] & MaterialTrace.FlagFinal) != 0 ? MaterialTrace.PixelFinalBit : 0));
                }
                trace.PixelReason = ToManaged(pixelReason, len);
            } finally {
                s_bytePool.Return(pixelReason);
            }
            for (int r = 1; r <= n; r++) {
                trace.Area[r] = table[r].Area;
                trace.Rgb[r * 3] = (byte)Mathf.Clamp(Mathf.RoundToInt(table[r].R), 0, 255);
                trace.Rgb[r * 3 + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(table[r].G), 0, 255);
                trace.Rgb[r * 3 + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(table[r].B), 0, 255);
                trace.Material[r] = scene.Materials.MaterialOfRegion[r];
                trace.SubMaterial[r] = scene.Materials.SubOfRegion[r];
                trace.MeanStrength[r] = count[r] > 0 ? (float)(sum[r] / count[r]) : 0f;
            }
        }

        /// <summary>
        /// 細い領域(<see cref="RegionInfo.HasCore"/> が偽。1 画素幅の縁の列など)の画素が、選ばれた領域の色 S と選ばれていない領域の色 U の混色なら、
        /// 強さを S の被覆率にする。上下左右それぞれに、細い領域・小さな塊の画素を飛び越えて(<see cref="RegionMap.MixtureWindowRadius"/> 画素まで)
        /// 最初に見つかる芯のある領域の画素を相手の候補とし、色が線分 S-U に乗る(残差 <see cref="RegionMap.MixtureResidualMax"/> 以下・両端の差
        /// <see cref="RegionMap.MixtureEndsMin"/> 以上)組のうち残差の小さいものを採る。混色と言えなければ領域の選択のまま。
        /// 領域の地図は 4 画素未満の小さな塊の混色(<see cref="RegionMap.Mix"/>)しか見ないので、長い縁の列が 1 つの領域になると、混色が選択に出なかった。
        /// 組・端の決め方は向きに依らない(同じ残差なら領域の番号で決める)。
        /// 色移りの升の領域(tintOn)の画素は飛ばす: 升の画素は、選んだ色 F の混ざりの割合 b(升の式)で強さが決まっていて、線分 S-U の被覆率で上書きすると、
        /// 白に近い画素(被覆率 0)が塗られず元の色のまま残る。
        /// </summary>
        private static void ApplyThinFringe(RegionMap regions, Color32* px, bool[] selected, float* strength, int w, int h,
            ParallelOptions po, bool[] tintOn, Func<int, int, bool> excluded, Func<Color32, bool> withinNarrow) {
            int* labels = regions.Labels;
            byte* mix = regions.Mix;
            RegionInfo* table = regions.Regions;
            int reach = RegionMap.MixtureWindowRadius;
                        Parallel.For(0, h, po, y => {
                int* candLabel = stackalloc int[4];
                int* candIndex = stackalloc int[4];
                for (int x = 0; x < w; x++) {
                    int i = y * w + x;
                    int l = labels[i];
                    if (l <= 0 || table[l].HasCore || mix[i] != RegionMap.MixInterior) {
                        continue;
                    }
                    if (tintOn != null && tintOn[l]) {
                        continue;
                    }
                    if (excluded(x, y) || !withinNarrow(px[i])) {
                        continue;
                    }
                    int count = 0;
                    for (int d = 0; d < 4; d++) {
                        int dx = d == 0 ? 1 : d == 1 ? -1 : 0, dy = d == 2 ? 1 : d == 3 ? -1 : 0;
                        int xx = x, yy = y;
                        for (int k = 1; k <= reach; k++) {
                            xx += dx; yy += dy;
                            if (xx < 0 || xx >= w || yy < 0 || yy >= h) {
                                break;
                            }
                            int j = yy * w + xx;
                            int lj = labels[j];
                            if (lj > 0 && table[lj].HasCore && mix[j] == RegionMap.MixInterior) {
                                candLabel[count] = lj; candIndex[count] = j; count++;
                                break;
                            }
                        }
                    }
                    Color32 p = px[i];
                    float bestRes = float.MaxValue, bestT = 0f;
                    int bestS = int.MaxValue, bestU = int.MaxValue;
                    for (int a = 0; a < count; a++) {
                        if (!selected[candLabel[a]]) {
                            continue;
                        }
                        Color32 cs = px[candIndex[a]];
                        for (int b = 0; b < count; b++) {
                            if (selected[candLabel[b]]) {
                                continue;
                            }
                            Color32 cu = px[candIndex[b]];
                            if (!RegionMap.OnMixtureSegment(p, cs.r, cs.g, cs.b, cu.r, cu.g, cu.b, out float t, out float res)) {
                                continue;
                            }
                            int sl = candLabel[a], ul = candLabel[b];
                            // 同じ残差・同じ領域の組で相手の画素だけ違うとき(上下左右の見つけた順は上下を反転すると変わる)は、被覆率 t の小さい方。
                            if (res < bestRes || (res == bestRes && (sl < bestS || (sl == bestS && (ul < bestU || (ul == bestU && t < bestT)))))) {
                                bestRes = res; bestT = t; bestS = sl; bestU = ul;
                            }
                        }
                    }
                    if (bestS != int.MaxValue) {
                        strength[i] = bestT;
                    }
                }
            });
        }

        /// <summary>
        /// 小さな塊(MixThin。細い線・文字の縁で、混色とも領域とも決められなかった画素)のうち、色が割り当てた領域の色の箱から離れた画素の判定。
        /// 領域の地図から画素ごとに求める(別の配列は持たない。持ち主は <see cref="MaterialScene"/>)。
        /// </summary>
        internal readonly struct ThinLeftover
        {
            private readonly int* _labels;
            private readonly byte* _mix;
            private readonly RegionInfo* _table;
            private readonly Color32* _px;
            private readonly int _margin;

            public ThinLeftover(RegionMap regions, Color32* px, int margin)
            {
                _labels = regions.Labels; _mix = regions.Mix; _table = regions.Regions; _px = px; _margin = margin;
            }

            public bool Active => _mix != null;

            /// <summary>
            /// 画素 i の色が、素材色 f と、入っていた領域の平均色を結ぶ線分の上(各成分の差の最大が
            /// <see cref="RegionMap.MixtureResidualMax"/> 以内 = 領域の地図が混色と認めるのと同じ許し)にあるか。
            /// 選ばれていない領域に入った画素が「素材とその領域の混色」と言えるかの確かめ(別のもの(白い筋)との混色は線分から外れる)。
            /// </summary>
            public bool OnMixtureSegment(int i, float fr, float fg, float fb)
            {
                int l = _labels[i];
                return l > 0 && RegionMap.OnMixtureSegment(_px[i], fr, fg, fb, _table[l].R, _table[l].G, _table[l].B, out _, out _);
            }

            public bool Is(int i)
            {
                return _mix != null && _mix[i] == RegionMap.MixThin && !InRegionBox(_table, _labels[i], _px[i], _margin);
            }
        }

        // 箱の余白は、被覆率が「素材そのもの」(MixAlphaPure = 0.9)とみなせる範囲 = 素材から 1 − 0.9 の割合(各成分で 255 × 0.1 = 26)。
        private static readonly int ThinLeftoverMargin = (int)Math.Ceiling((1f - MixAlphaPure) * 255f);

        internal static ThinLeftover ThinLeftoverOf(MaterialScene scene, Color32* px)
        {
            return new ThinLeftover(scene.Regions, px, ThinLeftoverMargin);
        }

        // 画素の色が、領域の内側の色の箱(各成分の最小〜最大)を StepMax だけ広げた中にあるか。
        private static bool InRegionBox(RegionInfo* table, int label, Color32 c, int m)
        {
            if (label <= 0) return true;
            int lo = table[label].BoxMin, hi = table[label].BoxMax;
            return c.r >= (lo & 255) - m && c.r <= (hi & 255) + m
                && c.g >= ((lo >> 8) & 255) - m && c.g <= ((hi >> 8) & 255) + m
                && c.b >= ((lo >> 16) & 255) - m && c.b <= ((hi >> 16) & 255) + m;
        }

        /// <summary>
        /// 自動調整の新しい形(T5 の P2 の先取り): クリックの素材を決め、スポイト色をその素材の地色にする。
        /// AI 提案(無ければ null)は、クリックが端の色や縁に当たったときに素材を選び直す投票に使う。
        /// </summary>
        internal static void TuneZoneByMaterial(Color32* pixels, int w, int h, ColorZone zone, bool* evidence, int evidenceW, int evidenceH,
            SelectionCache selections = null)
        {
            using var scene = selections != null
                ? selections.AcquireScene(w, h, () => new MaterialScene(pixels, w, h))
                : new MaterialScene(pixels, w, h);
            scene.Materials.TuneZone(zone, w, h, evidence, evidenceW, evidenceH);
        }
    }
}
