// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Iroca {
    // PreviewPipeline: 「仕上がりから選ぶ」の縮小画。1 つのゾーンの変更先だけを替えた仕上がりを、候補の色ごとに作る。
    //
    // 計算は、色のドラッグに追従する概要段(ScheduleProxyPreview)と同じ寸法・同じ選び方・同じ選択キャッシュで行う。縮めた画像で選び直すと、
    // 塗る範囲が本体の結果と食い違う(部品が元の色のまま残る。試作で見た。2026-12-27)。範囲は変更先の色で変わらないので、選ぶのは 1 回で
    // 済み、残りは塗る分だけになる。
    internal sealed unsafe partial class PreviewPipeline {
        private readonly PreviewJob<NativePixels[]> _candidateJob = new PreviewJob<NativePixels[]>();
        // 作り直しの番号(操作のたびに進む)と、最後に作った(作っている)縮小画の条件。
        private int _generationStamp;
        private int _candidateStamp = -1;
        private string _candidateZone;

        /// <summary>候補の縮小画を作っているか。</summary>
        internal bool BuildingCandidates => _candidateJob.IsRunning;

        /// <summary>
        /// 候補の縮小画が今の編集に対して古ければ作り始める(作り始めたら true)。プレビューの計算が先なので、それが残っている間は始めない。
        /// 計算の途中で編集が変わったら取り消し、プレビューが済んだ後にもう一度呼ばれるのを待つ。
        /// </summary>
        /// <param name="zoneId">変更先を替えて見せるゾーン。オフでも、選んだらどうなるかを見せるためにオンとして塗る。</param>
        /// <param name="targets">候補の色。</param>
        /// <param name="maxSide">縮小画の長い辺(画素)。</param>
        /// <param name="ready">できた縮小画(<paramref name="targets"/> と同じ順)を渡す。メインスレッドで呼び、呼び終えたら画素を手放す。</param>
        internal bool RefreshCandidates(string zoneId, IReadOnlyList<Color> targets, int maxSide, Action<NativePixels[]> ready) {
            if (_dirty || _lastDirtyTime > 0 || _proxyJob.IsRunning || _previewJob.IsRunning || string.IsNullOrEmpty(zoneId)
                || _cachedSrcPixels == null || !ReferenceEquals(_cachedSrcPixels, TrueSource)
                || (_candidateStamp == _generationStamp && _candidateZone == zoneId)) {
                return false;
            }
            _candidateStamp = _generationStamp;
            _candidateZone = zoneId;

            int srcW = _cachedSrcW, srcH = _cachedSrcH;
            PixelProcessor.ComputeFitSize(srcW, srcH, IrocaConsts.Preview.ProxyMaxSize, out int w, out int h, out float scale);
            PixelProcessor.ComputeFitSize(w, h, maxSide, out int outW, out int outH, out float outScale);
            var session = _host.Editing.State;
            var settings = RecolorSettings.From(session);
            var zones = new List<ColorZone>[targets.Count];
            for (int i = 0; i < targets.Count; i++) {
                zones[i] = ZonesWithTarget(session.zones, zoneId, targets[i]);
            }
            var masks = _host.Editing.Masks.ToSnapshot();
            var cache = _proxySelectionCache;
            var src = _cachedSrcPixels.AddRef();
            var fullSrc = PixelProcessor.TryCreateProxyFromFull(src.Ptr, srcW, srcH, in settings, masks, _selectionCache, zones[0]);
            // 縮小したコピーは、概要段が残したものがあれば使う。
            var kept = _proxySource != null && ReferenceEquals(_proxySource.src, _cachedSrcPixels) && _proxySource.w == w && _proxySource.h == h
                ? _proxySource : null;
            var keptProxy = kept?.proxy.AddRef();
            var keptStats = kept?.stats?.AddRef();
            _candidateJob.Schedule(
                work: token => {
                    NativePixels raw = null, stats = null, work = null;
                    var result = new NativePixels[zones.Length];
                    bool done = false;
                    try {
                        if (keptProxy != null) {
                            raw = keptProxy.AddRef();
                            stats = keptStats?.AddRef();
                        } else {
                            raw = NativePixels.Allocate(w, h);
                            if (scale < 1f) {
                                PixelProcessor.BoxDownsampleInto(src.Ptr, srcW, srcH, raw.Ptr, w, h, scale);
                                stats = NativePixels.Allocate(w, h);
                                PixelProcessor.PointSampleInto(src.Ptr, srcW, srcH, stats.Ptr, w, h, scale);
                            } else {
                                raw.CopyFrom(src);
                            }
                        }
                        work = NativePixels.Allocate(w, h);
                        for (int i = 0; i < zones.Length; i++) {
                            token.ThrowIfCancellationRequested();
                            work.CopyFrom(raw);
                            PixelProcessor.ProcessPixelsNative(work.Ptr, w, h, masks, zones[i], settings, token,
                                debug: null, selectionCache: cache, sourcePixels: raw.Ptr, proxyFrom: fullSrc,
                                statsPixels: stats != null ? stats.Ptr : null);
                            result[i] = NativePixels.Allocate(outW, outH);
                            if (outScale < 1f) {
                                PixelProcessor.BoxDownsampleInto(work.Ptr, w, h, result[i].Ptr, outW, outH, outScale);
                            } else {
                                result[i].CopyFrom(work);
                            }
                        }
                        done = true;
                        return result;
                    } finally {
                        raw?.Release();
                        stats?.Release();
                        work?.Release();
                        if (!done) {
                            ReleaseAll(result);
                        }
                    }
                },
                apply: result => {
                    try {
                        ready(result);
                    } finally {
                        ReleaseAll(result);
                    }
                    _host.RequestRepaint();
                },
                cleanup: () => {
                    src.Release();
                    keptProxy?.Release();
                    keptStats?.Release();
                    masks?.Release();
                },
                discard: ReleaseAll);
            return true;
        }

        // 縮小画を取り消し、次に作り直させる(編集が変わった・原本が替わった)。
        private void DropCandidates() {
            _candidateJob.Cancel();
            _candidateStamp = -1;
        }

        private static List<ColorZone> ZonesWithTarget(IEnumerable<ColorZone> zones, string zoneId, Color target) {
            var list = new List<ColorZone>();
            foreach (var z in zones) {
                bool shown = z != null && z.id == zoneId;
                if (z == null || (!z.enabled && !shown)) {
                    continue;
                }
                var copy = z.Clone();
                if (shown) {
                    copy.enabled = true;
                    ZoneEdits.SetTarget(copy, target);
                }
                list.Add(copy);
            }
            return list;
        }

        private static void ReleaseAll(NativePixels[] all) {
            foreach (var p in all) {
                p?.Release();
            }
        }
    }
}
