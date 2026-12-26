// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using UnityEngine;

namespace Iroca {
    // ─── --stagememo-audit <spec.json>: 段の控え(0.5.0 の E1)の鍵の漏れの検査 ───
    // 選択キャッシュを 2 つ持ち、片方は段の控えを持ち(製品の既定)、もう片方は持たない。同じ手の並びを両方で回し、
    // 手ごとに出力をバイトで比べる。控えの鍵に入れ忘れた入力があると、控えありの側だけ古い判定で塗って食い違う。
    // 手の並び:
    //   (1) 塗り先だけを変える(無彩の重みが変わる白・黒・灰を含む)。無彩のサンプルでも同じ。控えが実際に使われたかも数える。
    //   (1c) 許容範囲を変えて選択を計算し直し、その直後に塗り先だけを変える。計算し直した手の控えが、次の手で使われることを数える。
    //   (1d) 許容範囲を 1 段ずつ動かす。新しい選択で、決めた領域が前の手と同じ手は、選択の項目の鍵を付け替えて使い回す(SelectionCache.TryRekey)。
    //       使い回した数を数え、新しい選択なら 1 度も無ければ失敗にする。間に塗り先・含める・除外の変化も挟む。操作中の道では、途中で確定も挟む。
    //   (2) ゾーンの項目と全体の設定を 1 つずつ変える(項目は反射で数え、下の一覧に無い項目があれば失敗にする)。
    //   (3) 含める・除外マスクを足す・変える・外す。
    //   (4) 上のゾーンを足す・消す・並べ替える・上のゾーンの塗り先を白にする。
    //   (5) 元に戻す(塗り先・含めるを戻した後に、また控えが使われる)。
    // 行の形: "STAGEMEMO <群> <手> diff=<食い違う画素数> hits=<この手で控えを使ったゾーンの数> bytes=<控えのバイト数>"。
    // 最後に "STAGEMEMO_TOTAL steps=… mismatched=… hits=… unknown_fields=…"。食い違い・未知の項目・変えられない項目・
    // (1)・(1c)・(1d) で控えが 1 度も使われない、のどれかで終了コード 1。
    internal sealed class StageMemoAuditSpec {
        public string input { get; set; }
        public string mask { get; set; }
        public string zones { get; set; }
        // 検査するゾーン(zones の中の位置。既定は最後)。
        public int zone { get; set; } = -1;
        // 塗り先の色(0..1 の RGB)。白・黒・灰はこちらで足す。
        public List<float[]> targets { get; set; } = new List<float[]>();
        // (4) で上に足すゾーンのサンプル色(無ければ検査するゾーンのサンプルを少しずらす)。
        public float[] aboveSample { get; set; }
        // (1) の無彩のサンプル(無ければ灰)。
        public float[] achromaSample { get; set; }
        // true なら、操作中の道(元の解像度で選んで縮小の画素へ写す。PixelProcessor.TryCreateProxyFromFull)で回す。
        // 「控えあり」= 元の解像度の選択キャッシュと縮小用の選択キャッシュを手の間で持ち越す(製品の窓と同じ)。
        // 「控えなし」= 手ごとに元の解像度の選択キャッシュを作り直し(地図だけ先に作る)、縮小用の選択キャッシュは渡さない。
        // 入力は縮小寸法(ProxyMaxSize)より大きいこと。手ごとに同じ入力で 4 コマ回し(縮小後の強さの控えと段の控えが使われる)、
        // 4 コマとも「控えなし」と食い違わないことを見る。
        public bool proxy { get; set; }
    }

    internal static partial class Harness {
        // ColorZone の項目の一覧(変えたときに段の控えが正しく外れるかを (2) で見る)。項目を足したらここへ足し、
        // 検査で食い違わないことを確かめる。id はゾーンの同一性なので変えない(変えれば別のゾーン)。
        private static readonly HashSet<string> s_stageMemoZoneFields = new HashSet<string> {
            "name", "enabled", "mode", "selectionMethod", "sampleColor", "sampleColorSet", "tolerance", "extraSamples", "uvRect",
            "useFloodFill", "seedUV", "sampleUV", "targetColor", "targetColorSet", "valueBlend", "derivedValueBlend",
            "autoTunedStamp", "outputSaturation", "edgeSoftness", "saturationStrictness", "valueWeight", "satDistWeight",
            "satRampScale", "shadowDesaturation", "shadowForgivenessSatMin", "shadowValueFloor", "partSatCeiling",
            "partHueBand", "chromaCeiling", "holeFillMargin", "matchCutoff", "chromaThreshold", "saturationGuard",
            "highlightRecovery", "highlightBandExpand", "applyHighlightWash", "autoHighlightSample", "autoRecolorAnchor",
            "layerIndex", "id", "detailFoldout",
            // 新しい選択のゾーンだけが読む。選択の鍵に入る入力なので、変えると選択キャッシュの項目ごと替わり、控えも外れる。
            "materialTube", "materialSeenColors", "materialSpreadColors",
        };

        // RecolorSettings の項目の一覧(同上)。
        private static readonly HashSet<string> s_stageMemoSettingFields = new HashSet<string> {
            "edgeFeather", "antiAliasCleanup", "holeFillPasses", "holeFillMinNeighbors", "relaxedSatMin",
            "relaxedSatRamp", "useDecontamination", "decontaminationRadius",
        };

        private static int RunStageMemoAudit(string specPath) {
            var spec = JsonSerializer.Deserialize<StageMemoAuditSpec>(File.ReadAllText(specPath), CaseInsensitiveJson);
            var (w, h, basePixels) = ReadRgbaRaw(spec.input);
            var (mw, mh, common) = ReadMaskRaw(spec.mask);
            var (zonesLoaded, stCfg, zoneMaskFiles, _) = LoadZones(spec.zones);
            if (zoneMaskFiles.Count > 0) {
                throw new InvalidOperationException("--stagememo-audit: zones のゾーン別マスクは使わない(マスクは検査が作る)");
            }
            int zi = spec.zone >= 0 ? spec.zone : zonesLoaded.Count - 1;
            RecolorSettings baseSettings = stCfg.ToRecolorSettings();

            int steps = 0, mismatched = 0, totalHits = 0, unknown = 0, unperturbable = 0;
            int targetHits = 0, freshHits = 0, rekeyed = 0;
            using var on = new SelectionCache { KeepAttachments = true };
            using var off = new SelectionCache { KeepAttachments = false };
            // 操作中の道(spec.proxy)のとき、「控えあり」が手の間で持ち越す元の解像度の選択キャッシュ(on は縮小用)。
            using var onFull = new SelectionCache { KeepAttachments = true };
            int confirms = 0;    // 「控えあり」の側で、操作中の道の前に確定を通した回数
            bool confirmNext = false;   // 次のコマの前に、控えがあっても確定を通す(手を離して確定した後に、また動かす)
            int proxyW = w, proxyH = h;
            Color32[] proxyRaw = null;
            if (spec.proxy) {
                PixelProcessor.ComputeFitSize(w, h, IrocaConsts.Preview.ProxyMaxSize, out proxyW, out proxyH, out float proxyScale);
                if (proxyW == w && proxyH == h) {
                    throw new InvalidOperationException("--stagememo-audit: proxy の入力は縮小寸法より大きいこと");
                }
                proxyRaw = PixelProcessor.BoxDownsample(basePixels, w, h, proxyW, proxyH, proxyScale);
            }

            // マスク: 含める・除外は画像の一部の四角(検査用に作る。中身は画像に依らない)。
            NativeBitMask Rect(float x0, float y0, float x1, float y1) {
                var m = new bool[mw * mh];
                for (int y = (int)(y0 * mh); y < (int)(y1 * mh); y++) {
                    for (int x = (int)(x0 * mw); x < (int)(x1 * mw); x++) {
                        m[y * mw + x] = true;
                    }
                }
                return NativeBitMask.FromBools(m, mw, mh);
            }

            // 操作中の道(製品の PreviewPipeline.ScheduleProxyPreview と同じ組み立て): 元の解像度の地図があれば、選択を元の解像度で決めて
            // 縮小の画素へ写す。cache が on なら、元の解像度の選択キャッシュを持ち越し、縮小用に cache を渡す。off なら手ごとに作り直す。
            // 元の解像度で一度も選んでいないゾーンは、製品では縮小の道で粗く先に出し、確定が届いてから元の解像度で選ぶ。ここで見たいのは
            // 確定が届いた後の道なので、選んでいないゾーンがあれば先に確定を 1 回通す(off は毎回通る。確定の選択を縮めた物がお手本になる)。
            unsafe Color32[] RunProxyLikeProduct(SelectionCache cache, MaskSnapshot masks, List<ColorZone> zones, RecolorSettings st) {
                var fullCache = ReferenceEquals(cache, on) ? onFull : new SelectionCache { KeepAttachments = false };
                try {
                    var px = (Color32[])proxyRaw.Clone();
                    fixed (Color32* fullPx = basePixels) {
                        Color32* scenePx = fullPx;
                        int sw = w, sh = h;
                        fullCache.AcquireScene(sw, sh, () => new PixelProcessor.MaterialScene(scenePx, sw, sh)).Dispose();
                        if (confirmNext || zones.Exists(z => !fullCache.HasZoneSelection(z.id, w, h))) {
                            confirmNext = false;
                            PixelProcessor.ProcessPixelsArray((Color32[])basePixels.Clone(), w, h, masks, zones, st,
                                selectionCache: fullCache, sourcePixels: basePixels);
                            confirms += ReferenceEquals(fullCache, onFull) ? 1 : 0;
                        }
                        var from = PixelProcessor.TryCreateProxyFromFull(fullPx, w, h, in st, masks, fullCache, zones);
                        // 選び方・モードを変えて新しい選択のゾーンが無くなった手は、製品と同じく縮小の道で回す(from = null)。
                        if (from == null && PixelProcessor.AnyUsesMaterialSelection(zones)) {
                            throw new InvalidOperationException("--stagememo-audit: 元の解像度の地図があるのに、元の解像度で選べない");
                        }
                        try {
                            PixelProcessor.ProcessPixelsArray(px, proxyW, proxyH, masks, zones, st,
                                selectionCache: ReferenceEquals(cache, on) ? cache : null, sourcePixels: proxyRaw, proxyFrom: from,
                                statsPixels: ProxyStatsPixels(basePixels, w, h));
                        } finally {
                            masks.Release();
                        }
                    }
                    return px;
                } finally {
                    if (!ReferenceEquals(fullCache, onFull)) {
                        fullCache.Dispose();
                    }
                }
            }

            // 1 手: 両方の選択キャッシュで回し、出力を比べる。
            // zoneMasks: (ゾーン id, 含めるか, マスク)。マスクの参照は手ごとに足して渡し、手の終わりに返す。
            void Step(string group, string label, List<ColorZone> zones, RecolorSettings st,
                      List<(string id, bool include, NativeBitMask m)> zoneMasks = null, bool[] commonOverride = null) {
                Color32[] Run(SelectionCache cache) {
                    var masks = new MaskSnapshot {
                        common = NativeBitMask.FromBools(commonOverride ?? common, mw, mh),
                        width = mw,
                        height = mh,
                    };
                    if (zoneMasks != null) {
                        foreach (var (id, include, m) in zoneMasks) {
                            var dict = include
                                ? (masks.zoneIncludes ??= new Dictionary<string, NativeBitMask>())
                                : (masks.zones ??= new Dictionary<string, NativeBitMask>());
                            dict[id] = m.AddRef();
                        }
                    }
                    var live = new List<string>();
                    foreach (var z in zones) {
                        live.Add(z.id);
                    }
                    cache.RetainOnly(live);
                    if (spec.proxy) {
                        return RunProxyLikeProduct(cache, masks, zones, st);
                    }
                    var px = (Color32[])basePixels.Clone();
                    try {
                        PixelProcessor.ProcessPixelsArray(px, w, h, masks, zones, st,
                            selectionCache: cache, sourcePixels: basePixels);
                    } finally {
                        masks.Release();
                    }
                    return px;
                }
                int before = on.AttachmentHits;
                var selects = spec.proxy ? onFull : on;     // 選択を決める側の選択キャッシュ
                int rekeyedBefore = selects.DecisionHits;
                // 操作中の道は、縮小後の強さの控え(2 コマ目で作り、3 コマ目から使う)と段の控え(4 コマ目から使う)が働くまで、同じ手を 4 コマ回す。
                int reps = spec.proxy ? 4 : 1;
                var aList = new List<Color32[]>();
                for (int rep = 0; rep < reps; rep++) {
                    aList.Add(Run(on));
                }
                int hits = on.AttachmentHits - before;
                int rekeyedNow = selects.DecisionHits - rekeyedBefore;
                rekeyed += rekeyedNow;
                var b = Run(off);
                int diff = 0;
                foreach (var a in aList) {
                    for (int i = 0; i < a.Length; i++) {
                        if (a[i].r != b[i].r || a[i].g != b[i].g || a[i].b != b[i].b || a[i].a != b[i].a) {
                            diff++;
                        }
                    }
                }
                steps++;
                totalHits += hits;
                if (group == "target") {
                    targetHits += hits;
                }
                if (group == "fresh" && label.EndsWith("_next")) {
                    freshHits += hits;
                }
                if (diff != 0) {
                    mismatched++;
                }
                Console.WriteLine($"STAGEMEMO {group} {label} diff={diff} hits={hits} rekeyed={rekeyedNow} bytes={on.AttachmentBytes}");
            }

            List<ColorZone> CloneAll(List<ColorZone> src) {
                var l = new List<ColorZone>();
                foreach (var z in src) {
                    l.Add(z.Clone());
                }
                return l;
            }
            List<ColorZone> WithTarget(List<ColorZone> src, int idx, Color t) {
                var l = CloneAll(src);
                l[idx].targetColor = t;
                l[idx].targetColorSet = true;
                return l;
            }
            Color C(float[] a) => new Color(a[0], a[1], a[2], 1f);

            var targets = new List<Color>();
            foreach (var t in spec.targets) {
                targets.Add(C(t));
            }
            if (targets.Count < 3) {
                throw new InvalidOperationException("--stagememo-audit: targets は 3 色以上");
            }
            Color ta = targets[0], tb = targets[1], tc = targets[2];
            var sweep = new List<(string, Color)>();
            for (int i = 0; i < targets.Count; i++) {
                sweep.Add(($"t{i}", targets[i]));
            }
            sweep.Add(("white", Color.white));
            sweep.Add(("t0_again", ta));
            sweep.Add(("black", Color.black));
            sweep.Add(("gray", new Color(0.5f, 0.5f, 0.5f, 1f)));
            sweep.Add(("near_white", new Color(0.97f, 0.96f, 0.98f, 1f)));
            sweep.Add(("t1_again", tb));
            sweep.Add(("t2_again", tc));

            var baseZones = CloneAll(zonesLoaded);

            // ── (1) 塗り先だけ ──
            foreach (var (name, t) in sweep) {
                Step("target", name, WithTarget(baseZones, zi, t), baseSettings);
            }
            {
                var gz = CloneAll(baseZones);
                gz[zi].sampleColor = spec.achromaSample != null ? C(spec.achromaSample) : new Color(0.55f, 0.55f, 0.55f, 1f);
                gz[zi].sampleColorSet = true;
                foreach (var (name, t) in sweep) {
                    Step("target", "achroma_sample_" + name, WithTarget(gz, zi, t), baseSettings);
                }
            }

            // ── (1b) 操作中の道だけ: 選択が大きく変わる許容範囲・サンプル色(縮小後の強さの控えが古いまま使われれば、出力が食い違う) ──
            // (2) の項目の変え方は小さく、選択が変わらないことがあるので、ここで大きく動かす。
            if (spec.proxy) {
                List<ColorZone> WithTolerance(List<ColorZone> src, int idx, float tol, Color t) {
                    var l = WithTarget(src, idx, t);
                    l[idx].tolerance = tol;
                    return l;
                }
                foreach (var tol in new[] { 0.08f, 0.55f, 0.95f, 0.08f, 0.55f, 0.2f }) {
                    Step("tol", $"tol_{tol:F2}_a", WithTolerance(baseZones, zi, tol, ta), baseSettings);
                    Step("tol", $"tol_{tol:F2}_b", WithTolerance(baseZones, zi, tol, tb), baseSettings);
                }
                var sampleZones = CloneAll(baseZones);
                sampleZones[zi].sampleColor = spec.aboveSample != null ? C(spec.aboveSample) : new Color(0.2f, 0.4f, 0.8f, 1f);
                sampleZones[zi].sampleColorSet = true;
                Step("tol", "sample_other_a", WithTarget(sampleZones, zi, ta), baseSettings);
                Step("tol", "sample_other_b", WithTarget(sampleZones, zi, tb), baseSettings);
                Step("tol", "sample_back_a", WithTarget(baseZones, zi, ta), baseSettings);
                Step("tol", "sample_back_b", WithTarget(baseZones, zi, tb), baseSettings);
            }

            // ── (1c) 選択を計算し直した直後の手 ──
            // 計算し直した手は、選択の道が作業配列に残した値(領域ごとの印など)から判定を回す。その控えを次の手が使っても、控えなしと同じか。
            if (!spec.proxy) {
                foreach (var tol in new[] { 0.10f, 0.45f, 0.80f, 0.10f, 0.25f }) {
                    ColorZone[] pair = new ColorZone[2];
                    for (int k = 0; k < 2; k++) {
                        pair[k] = WithTarget(baseZones, zi, k == 0 ? ta : tb)[zi];
                        pair[k].tolerance = tol;
                    }
                    for (int k = 0; k < 2; k++) {
                        var l = CloneAll(baseZones);
                        l[zi] = pair[k];
                        Step("fresh", $"tol_{tol:F2}_{(k == 0 ? "recomputed" : "next")}", l, baseSettings);
                    }
                }
            }

            // ── (1d) 許容範囲を 1 段ずつ(上げて、戻して、ゼロにして、また戻す) ──
            {
                List<ColorZone> At(float tol, Color t) {
                    var l = WithTarget(baseZones, zi, t);
                    l[zi].tolerance = tol;
                    return l;
                }
                float t0 = baseZones[zi].tolerance;
                var walk = Rect(0.30f, 0.30f, 0.60f, 0.50f);
                try {
                    var ex = new List<(string, bool, NativeBitMask)> { (baseZones[zi].id, false, walk) };
                    var inc = new List<(string, bool, NativeBitMask)> { (baseZones[zi].id, true, walk) };
                    foreach (int k in new[] { 0, 1, 2, 3, 4, 6, 9, 13, 9, 6, 3, 2, 1, 0, -1, -2, -4, -2, 0 }) {
                        Step("rekey", $"step_{k}", At(Mathf.Max(0f, t0 + 0.01f * k), ta), baseSettings);
                    }
                    Step("rekey", "color_after", At(t0, tb), baseSettings);
                    Step("rekey", "both_at_once", At(t0 + 0.01f, tc), baseSettings);
                    Step("rekey", "exclude_same_tolerance", At(t0 + 0.01f, tc), baseSettings, ex);
                    Step("rekey", "exclude_next", At(t0 + 0.02f, tc), baseSettings, ex);
                    Step("rekey", "exclude_off_next", At(t0 + 0.01f, tc), baseSettings);
                    Step("rekey", "include_next", At(t0 + 0.02f, tc), baseSettings, inc);
                    Step("rekey", "include_off_next", At(t0 + 0.01f, tc), baseSettings);
                    Step("rekey", "zero", At(0f, ta), baseSettings);
                    Step("rekey", "zero_back", At(t0, ta), baseSettings);
                    if (spec.proxy) {
                        // 動かして離し(確定が、動かしている間の控えを 1 つへ減らす)、また動かす。行き来で前の控えへ戻る手も挟む。
                        foreach (int k in new[] { -3, 6, -3, 2, 6 }) {
                            Step("rekey", $"drag_{k}", At(Mathf.Max(0f, t0 + 0.01f * k), ta), baseSettings);
                            confirmNext = true;
                            Step("rekey", $"release_{k}", At(Mathf.Max(0f, t0 + 0.01f * k), ta), baseSettings);
                            Step("rekey", $"after_release_{k - 1}", At(Mathf.Max(0f, t0 + 0.01f * (k - 1)), ta), baseSettings);
                            Step("rekey", $"after_release_{k + 2}", At(Mathf.Max(0f, t0 + 0.01f * (k + 2)), ta), baseSettings);
                        }
                    }
                } finally {
                    walk.Release();
                }
            }

            // ── (2) ゾーンの項目・全体の設定を 1 つずつ ──
            foreach (var f in typeof(ColorZone).GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                if (!s_stageMemoZoneFields.Contains(f.Name)) {
                    Console.WriteLine($"STAGEMEMO_UNKNOWN zone {f.Name}");
                    unknown++;
                    continue;
                }
                if (f.Name == "id") {
                    continue;
                }
                var pz = WithTarget(baseZones, zi, tc);
                if (!TryPerturbField(pz[zi], f)) {
                    Console.WriteLine($"STAGEMEMO_UNPERTURBABLE zone {f.Name}");
                    unperturbable++;
                    continue;
                }
                Step("field", "warm_a_" + f.Name, WithTarget(baseZones, zi, ta), baseSettings);
                Step("field", "warm_b_" + f.Name, WithTarget(baseZones, zi, tb), baseSettings);
                Step("field", "zone." + f.Name, pz, baseSettings);
            }
            foreach (var f in typeof(RecolorSettings).GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                if (!s_stageMemoSettingFields.Contains(f.Name)) {
                    Console.WriteLine($"STAGEMEMO_UNKNOWN settings {f.Name}");
                    unknown++;
                    continue;
                }
                object boxed = baseSettings;
                object v = f.GetValue(boxed);
                object nv;
                if (f.FieldType == typeof(bool)) {
                    nv = !(bool)v;
                } else if (f.FieldType == typeof(float)) {
                    nv = (float)v + 0.1237f;
                } else if (f.FieldType == typeof(int)) {
                    nv = (int)v > 1 ? (int)v - 1 : (int)v + 1;
                } else {
                    Console.WriteLine($"STAGEMEMO_UNPERTURBABLE settings {f.Name}");
                    unperturbable++;
                    continue;
                }
                f.SetValue(boxed, nv);
                var ps = (RecolorSettings)boxed;
                Step("field", "warm_a_s_" + f.Name, WithTarget(baseZones, zi, ta), baseSettings);
                Step("field", "warm_b_s_" + f.Name, WithTarget(baseZones, zi, tb), baseSettings);
                Step("field", "settings." + f.Name, WithTarget(baseZones, zi, tc), ps);
            }

            // ── (3) 含める・除外マスク ──
            string zid = baseZones[zi].id;
            var incA = Rect(0.40f, 0.40f, 0.55f, 0.55f);
            var incB = Rect(0.10f, 0.60f, 0.30f, 0.80f);
            var exA = Rect(0.20f, 0.20f, 0.45f, 0.45f);
            try {
                var incOnlyA = new List<(string, bool, NativeBitMask)> { (zid, true, incA) };
                var incOnlyB = new List<(string, bool, NativeBitMask)> { (zid, true, incB) };
                var exOnly = new List<(string, bool, NativeBitMask)> { (zid, false, exA) };
                var both = new List<(string, bool, NativeBitMask)> { (zid, true, incA), (zid, false, exA) };
                Step("mask", "warm_a", WithTarget(baseZones, zi, ta), baseSettings);
                Step("mask", "warm_b", WithTarget(baseZones, zi, tb), baseSettings);
                Step("mask", "include_a", WithTarget(baseZones, zi, tc), baseSettings, incOnlyA);
                Step("mask", "include_a_t0", WithTarget(baseZones, zi, ta), baseSettings, incOnlyA);
                Step("mask", "include_a_t1", WithTarget(baseZones, zi, tb), baseSettings, incOnlyA);
                Step("mask", "include_b", WithTarget(baseZones, zi, tc), baseSettings, incOnlyB);
                Step("mask", "include_off", WithTarget(baseZones, zi, ta), baseSettings);
                Step("mask", "include_off_t1", WithTarget(baseZones, zi, tb), baseSettings);
                Step("mask", "exclude", WithTarget(baseZones, zi, tc), baseSettings, exOnly);
                Step("mask", "exclude_t0", WithTarget(baseZones, zi, ta), baseSettings, exOnly);
                Step("mask", "exclude_t1", WithTarget(baseZones, zi, tb), baseSettings, exOnly);
                Step("mask", "include_and_exclude", WithTarget(baseZones, zi, tc), baseSettings, both);
                Step("mask", "include_and_exclude_t0", WithTarget(baseZones, zi, ta), baseSettings, both);
                var common2 = (bool[])common.Clone();
                for (int y = mh / 2; y < mh * 3 / 5; y++) {
                    for (int x = 0; x < mw; x++) {
                        common2[y * mw + x] = true;
                    }
                }
                Step("mask", "common_changed", WithTarget(baseZones, zi, tc), baseSettings, null, common2);
                Step("mask", "common_changed_t0", WithTarget(baseZones, zi, ta), baseSettings, null, common2);
                Step("mask", "common_back", WithTarget(baseZones, zi, tb), baseSettings);
                Step("mask", "common_back_t2", WithTarget(baseZones, zi, tc), baseSettings);
            } finally {
                incA.Release();
                incB.Release();
                exA.Release();
            }

            // ── (4) 上のゾーン ──
            {
                var above = baseZones[zi].Clone();
                above.id = Guid.NewGuid().ToString("N");
                above.name = "above";
                above.sampleColor = spec.aboveSample != null
                    ? C(spec.aboveSample)
                    : new Color(Mathf.Clamp01(above.sampleColor.r * 0.85f), above.sampleColor.g,
                        Mathf.Clamp01(above.sampleColor.b * 1.1f + 0.02f), 1f);
                above.tolerance = Mathf.Max(above.tolerance, 0.2f);
                above.targetColor = new Color(0.2f, 0.6f, 0.3f, 1f);
                above.targetColorSet = true;
                List<ColorZone> Stack(params ColorZone[] zs) => new List<ColorZone>(zs);
                var me = baseZones[zi];
                ColorZone Me(Color t) {
                    var c = me.Clone();
                    c.targetColor = t;
                    c.targetColorSet = true;
                    return c;
                }
                ColorZone Above(Color t) {
                    var c = above.Clone();
                    c.targetColor = t;
                    c.targetColorSet = true;
                    return c;
                }
                var green = new Color(0.2f, 0.6f, 0.3f, 1f);
                var violet = new Color(0.55f, 0.3f, 0.7f, 1f);
                Step("zones", "alone_a", Stack(Me(ta)), baseSettings);
                Step("zones", "alone_b", Stack(Me(tb)), baseSettings);
                Step("zones", "add_above", Stack(Above(green), Me(tc)), baseSettings);
                Step("zones", "add_above_t0", Stack(Above(green), Me(ta)), baseSettings);
                Step("zones", "add_above_t1", Stack(Above(green), Me(tb)), baseSettings);
                Step("zones", "above_target_only", Stack(Above(violet), Me(tc)), baseSettings);
                Step("zones", "above_target_white", Stack(Above(Color.white), Me(ta)), baseSettings);
                Step("zones", "above_target_white_t1", Stack(Above(Color.white), Me(tb)), baseSettings);
                Step("zones", "above_target_back", Stack(Above(green), Me(tc)), baseSettings);
                Step("zones", "reorder", Stack(Me(ta), Above(green)), baseSettings);
                Step("zones", "reorder_t1", Stack(Me(tb), Above(green)), baseSettings);
                Step("zones", "reorder_back", Stack(Above(green), Me(tc)), baseSettings);
                Step("zones", "delete_above", Stack(Me(ta)), baseSettings);
                Step("zones", "delete_above_t1", Stack(Me(tb)), baseSettings);
                var above2 = above.Clone();
                above2.id = Guid.NewGuid().ToString("N");
                above2.name = "above2";
                Step("zones", "add_other_above", Stack(Above(green), Me(tc)), baseSettings);
                Step("zones", "add_other_above_t0", Stack(Above(green), Me(ta)), baseSettings);
                {
                    var a2 = above2.Clone();
                    a2.targetColor = violet;
                    a2.targetColorSet = true;
                    Step("zones", "swap_above_zone", Stack(a2, Me(tb)), baseSettings);
                }
                Step("zones", "three_zones", Stack(Above(green), Me(tc), Above(violet)), baseSettings);
            }

            // ── (5) 元に戻す ──
            var incU = Rect(0.40f, 0.40f, 0.55f, 0.55f);
            try {
                var inc = new List<(string, bool, NativeBitMask)> { (zid, true, incU) };
                Step("undo", "a", WithTarget(baseZones, zi, ta), baseSettings);
                Step("undo", "b", WithTarget(baseZones, zi, tb), baseSettings);
                Step("undo", "to_white", WithTarget(baseZones, zi, Color.white), baseSettings);
                Step("undo", "undo_white", WithTarget(baseZones, zi, tb), baseSettings);
                Step("undo", "after_undo_white", WithTarget(baseZones, zi, tc), baseSettings);
                Step("undo", "include", WithTarget(baseZones, zi, tc), baseSettings, inc);
                Step("undo", "undo_include", WithTarget(baseZones, zi, tc), baseSettings);
                Step("undo", "after_undo_include", WithTarget(baseZones, zi, ta), baseSettings);
            } finally {
                incU.Release();
            }

            Console.WriteLine($"STAGEMEMO_TOTAL steps={steps} mismatched={mismatched} hits={totalHits} target_hits={targetHits} fresh_hits={freshHits} rekeyed={rekeyed} confirms={confirms} "
                + $"unknown_fields={unknown} unperturbable={unperturbable}");
            return mismatched == 0 && unknown == 0 && unperturbable == 0 && targetHits > 0 && (spec.proxy || freshHits > 0)
                && (rekeyed > 0 || !baseZones[zi].UsesMaterialSelection) ? 0 : 1;
        }
    }
}
