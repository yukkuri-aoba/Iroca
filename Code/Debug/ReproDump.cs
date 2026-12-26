// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using Iroca;

namespace Iroca.DebugTools {
    /// <summary>
    /// 再現データ書き出し(開発者向け。Debug 衛星 asmdef に属し、配布 unitypackage / zip には含まれない。
    /// この asmdef ごと削除すればメニュー項目も機能も消える): 現在のセッション（テクスチャ・ゾーン・マスク・設定）を、
    /// headless ハーネス / dev_safe の回帰テストがそのまま読める 1 フォルダに書き出す。
    /// 実際に使っていて「ここが変」と思った瞬間の入力一式は後から復元できないため、
    /// その場でのワンアクション保存で、回帰ケースへ取り込めるようにする。
    ///
    /// 書き出しにはテクスチャ原本(texture.png)がフル解像度で含まれる。有償アバターのテクスチャは
    /// 再配布できないため、エンドユーザーに不具合報告として送らせる導線には使わない
    /// (配布物から外している理由)。
    ///
    /// 書式（すべて表示どおりの向きの PNG。ハーネスへの受け渡しと seedUV の v 反転は
    /// dev_safe/Tests/regression/test_repro_cases.py が行う）:
    ///   texture.png       true source 画素（エクスポートと同一経路のフル解像度）
    ///   zones.json        有効ゾーン + グローバル設定（ハーネス --zones と同一スキーマ =
    ///                     IrocaAutomation.ZoneDto/SettingsDto を共有）
    ///   mask_common.png   共通除外マスク（白=除外。マスク解像度のまま）
    ///   zone{i}_exclude.png / zone{i}_include.png   ゾーン別マスク（存在するものだけ）
    ///   meta.json         アセットパス・寸法・バージョン・ゾーン対応表・extraSamples・
    ///                     sampleUV(スポイト位置、下原点 UV)・autoTune(最後の自動調整の由来:
    ///                     証拠の有無・正規化の有無・導出診断。自動調整していなければ空)・
    ///                     自動調整の入力(autoTuneInputSample/Target・autoTuneEvidence・
    ///                     autoTuneMaskUsed・autoTuneParamsIntact。ワンショットの再現用 =
    ///                     test_repro_cases::test_repro_case_autotune が --autotune で導出し直す)
    ///   zone{i}_evidence.png  最後の自動調整で証拠にした AI 提案セグメント(白=素材。テクスチャ解像度)
    /// </summary>
    internal static class ReproDump {
        // 前回の書き出し先(EditorPrefs)。回帰ケース化の運用は「見つけたその場で書き出す」の
        // 積み重ねなので、毎回フォルダを辿り直す摩擦を無くす。開発機で一度
        // dev_safe/Tests/repro_cases を選べば、以後は書き出し=取り込み(移動不要)になる。
        private const string LastDirPrefKey = IrocaPrefs.ReproDumpLastDir;

        [MenuItem(IrocaUiConsts.MenuPath + "/再現データを書き出す...")]
        private static void ExportMenu() {
            IrocaWindow win = IrocaWindow.FindAnyInstance();
            if (win == null || win.SourceTexture == null) {
                EditorUtility.DisplayDialog("いろか",
                    "書き出す対象がありません。いろかウィンドウでテクスチャを開いてから実行してください。", "OK");
                return;
            }
            string remembered = EditorPrefs.GetString(LastDirPrefKey, "");
            if (!Directory.Exists(remembered)) {
                remembered = "";
            }
            string baseDir = EditorUtility.SaveFolderPanel("再現データの書き出し先", remembered, "");
            if (string.IsNullOrEmpty(baseDir)) {
                return;
            }
            EditorPrefs.SetString(LastDirPrefKey, baseDir);
            try {
                string outDir = Export(win, baseDir);
                EditorUtility.RevealInFinder(outDir);
                IrocaLog.Info(LogText.ReproDumped(outDir));
                IrocaLog.Detail(LogText.ReproDumpNextStep);
            } catch (Exception ex) {
                EditorUtility.DisplayDialog("いろか", $"書き出しに失敗しました: {ex.Message}", "OK");
            }
        }

        internal static string Export(IrocaWindow win, string baseDir) {
            var tex = win.SourceTexture;
            if (!win.Preview.TryGetTrueSourcePixels(tex, out var px, out int w, out int h)) {
                throw new InvalidOperationException(
                    "ソース画素を取得できません（元ファイル読込失敗かつ非 Readable）");
            }

            string dir = Path.Combine(baseDir, $"iroca_repro_{DateTime.Now:yyyyMMdd_HHmmss}");
            Directory.CreateDirectory(dir);

            DebugImaging.WritePng(Path.Combine(dir, "texture.png"), px.ToArray(), w, h);

            var zones = new List<ColorZone>();
            foreach (var z in win.Session.zones) {
                if (z != null && z.enabled) {
                    zones.Add(z);
                }
            }

            // zones.json はハーネス --zones と同一スキーマ。DTO を自動化と共有して乖離を防ぐ
            // （スキーマ整合は test_zones_schema_parity.py が機械検査している）。
            var req = new IrocaAutomation.ZonesRequest();
            foreach (var z in zones) {
                req.zones.Add(ToDto(z));
            }
            req.settings = ToSettingsDto(win.Session);
            File.WriteAllText(Path.Combine(dir, "zones.json"), JsonUtility.ToJson(req, true));

            var snap = win.BuildMaskSnapshot();
            // 書き出しの途中で投げても(IOException など)、スナップショットが借りたマスクは返す。
            try {
                var meta = new MetaDto {
                    assetPath = AssetDatabase.GetAssetPath(tex),
                    textureW = w,
                    textureH = h,
                    maskW = snap?.width ?? 0,
                    maskH = snap?.height ?? 0,
                    unityVersion = Application.unityVersion,
                    packageVersion = PackageVersion(),
                    createdAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                };
                if (snap != null) {
                    WriteMaskPng(Path.Combine(dir, "mask_common.png"), snap.common?.ToWords(), snap.width, snap.height);
                }
                for (int i = 0; i < zones.Count; i++) {
                    var zm = new ZoneMetaDto { name = zones[i].name, id = zones[i].id };
                    if (zones[i].extraSamples != null) {
                        foreach (var c in zones[i].extraSamples) {
                            zm.extraSamples.AddRange(new[] { c.r, c.g, c.b });
                        }
                    }
                    if (zones[i].HasSampleUV) {
                        zm.sampleUV.AddRange(new[] { zones[i].sampleUV.x, zones[i].sampleUV.y });
                    }
                    zm.autoTune = win.AutoTuneProvenance(zones[i].id);
                    // 自動調整の入力(ワンショット再現用)。証拠はテクスチャ解像度のときだけ書く
                    // (テクスチャ差し替え後の古い証拠は寸法が合わないので載せない)。
                    if (win.TryGetAutoTuneInput(zones[i].id, out var ati) && ati.texW == w && ati.texH == h) {
                        zm.autoTuneInputSample.AddRange(new[] { ati.sample.r, ati.sample.g, ati.sample.b });
                        zm.autoTuneInputTarget.AddRange(new[] { ati.target.r, ati.target.g, ati.target.b });
                        zm.autoTuneMaskUsed = ati.maskUsed;
                        zm.autoTuneParamsIntact = AutoTuneService.ParamsIntact(zones[i], ati);
                        zm.autoTuneLeakParts = ati.leakParts;
                        zm.autoTuneLeakPixels = ati.leakPixels;
                        zm.autoTuneLineParts = ati.lineParts;
                        zm.autoTuneLinePixels = ati.linePixels;
                        if (ati.evidence != null && ati.evW == w && ati.evH == h
                            && ati.evidence.Length >= ((long)w * h + 63) >> 6) {
                            zm.autoTuneEvidence = $"zone{i}_evidence.png";
                            WriteMaskPng(Path.Combine(dir, zm.autoTuneEvidence), ati.evidence, w, h);
                        }
                    }
                    if (snap != null) {
                        NativeBitMask packed;
                        if (snap.zones != null && snap.zones.TryGetValue(zones[i].id, out packed) && packed != null) {
                            zm.excludeMask = $"zone{i}_exclude.png";
                            WriteMaskPng(Path.Combine(dir, zm.excludeMask), packed.ToWords(), snap.width, snap.height);
                        }
                        if (snap.zoneIncludes != null && snap.zoneIncludes.TryGetValue(zones[i].id, out packed) && packed != null) {
                            zm.includeMask = $"zone{i}_include.png";
                            WriteMaskPng(Path.Combine(dir, zm.includeMask), packed.ToWords(), snap.width, snap.height);
                        }
                    }
                    meta.zones.Add(zm);
                }
                File.WriteAllText(Path.Combine(dir, "meta.json"), JsonUtility.ToJson(meta, true));
            } finally {
                snap?.Release();
            }
            return dir;
        }

        // 本体アセンブリのバージョンを書く(この Debug 衛星は配布パッケージの一部ではない)。
        private static string PackageVersion() => IrocaAutomation.ExtractVersion();

        private static IrocaAutomation.ZoneDto ToDto(ColorZone z) {
            return new IrocaAutomation.ZoneDto {
                name = z.name,
                sample = new[] { z.sampleColor.r, z.sampleColor.g, z.sampleColor.b },
                target = new[] { z.targetColor.r, z.targetColor.g, z.targetColor.b },
                selectionMethod = SelectionDefaults.NameOf(z.selectionMethod),
                tolerance = z.tolerance,
                valueBlend = z.valueBlend,
                edgeSoftness = z.edgeSoftness,
                saturationStrictness = z.saturationStrictness,
                saturationGuard = z.saturationGuard,
                chromaThreshold = z.chromaThreshold,
                shadowDesaturation = z.shadowDesaturation,
                shadowForgivenessSatMin = z.shadowForgivenessSatMin,
                shadowValueFloor = z.shadowValueFloor,
                partSatCeiling = z.partSatCeiling,
                partHueBand = z.partHueBand,
                chromaCeiling = z.chromaCeiling,
                holeFillMargin = z.holeFillMargin,
                matchCutoff = z.matchCutoff,
                outputSaturation = z.outputSaturation,
                highlightRecovery = z.highlightRecovery,
                highlightBandExpand = z.highlightBandExpand,
                applyHighlightWash = z.applyHighlightWash,
                autoHighlightSample = z.autoHighlightSample,
                autoRecolorAnchor = z.autoRecolorAnchor,
                layerIndex = z.layerIndex,
                useFloodFill = z.useFloodFill,
                // 下原点 UV のまま書く(表示向き PNG に合わせた v 反転は取り込み側が行う)。
                seedUV = z.seedUV.x >= 0f ? new[] { z.seedUV.x, z.seedUV.y } : null,
                sampleUV = z.HasSampleUV ? new[] { z.sampleUV.x, z.sampleUV.y } : null,
                materialTube = z.materialTube,
                materialSeenColors = z.materialSeenColors,
                materialSpreadColors = z.materialSpreadColors,
            };
        }

        private static IrocaAutomation.SettingsDto ToSettingsDto(IrocaSessionState s) {
            return new IrocaAutomation.SettingsDto {
                edgeFeather = s.edgeFeather,
                antiAliasCleanup = s.antiAliasCleanup,
                holeFillPasses = s.holeFillPasses,
                holeFillMinNeighbors = s.holeFillMinNeighbors,
                relaxedSatMin = s.relaxedSatMin,
                relaxedSatRamp = s.relaxedSatRamp,
                useDecontamination = s.useDecontamination,
                decontaminationRadius = s.decontaminationRadius,
            };
        }

        private static void WriteMaskPng(string path, ulong[] packed, int w, int h) {
            var px = new Color32[w * h];
            var on = new Color32(255, 255, 255, 255);
            var off = new Color32(0, 0, 0, 255);
            for (int i = 0; i < px.Length; i++) {
                px[i] = MaskSnapshot.GetBit(packed, i) ? on : off;
            }
            DebugImaging.WritePng(path, px, w, h);
        }

        [Serializable]
        private class ZoneMetaDto {
            public string name = "";
            public string id = "";
            public string excludeMask = "";
            public string includeMask = "";
            // [r,g,b, r,g,b, ...] のフラット列。JsonUtility が float[][] を書けないため。
            public List<float> extraSamples = new List<float>();
            // スポイト位置 [u, v](下原点、0-1)。未設定なら空。自動調整の証拠(SAM セグメント)は
            // この位置から取られるので、失敗ケースの再現・調査に要る。
            public List<float> sampleUV = new List<float>();
            // 最後に適用した自動調整の由来(IrocaWindow.AutoTuneProvenance)。未実行なら空。
            public string autoTune = "";
            // 自動調整の入力(ワンショット再現用。AutoTuneService.Input)。未実行なら空。
            // sample は正規化「前」のスポイト色(zones.json の sample は正規化後)。
            public List<float> autoTuneInputSample = new List<float>();
            public List<float> autoTuneInputTarget = new List<float>();
            public string autoTuneEvidence = "";     // zone{i}_evidence.png(証拠なし導出なら空)
            public bool autoTuneMaskUsed;
            // 書き出し時点でゾーンのパラメータが自動調整の適用値のまま(手で触っていない)か。
            public bool autoTuneParamsIntact;
            // 自動調整の漏れの確かめで「塗らない」を書いた部品の数と画素数(作業解像度。外すと判定して書かなかった部品は入らない。
            // その数は由来の "unwritten N")。0 でなければ、excludeMask には導出の後に足した
            // 「塗らない」が入っている(導出の時点の除外マスクより広い。由来 autoTune の "leak=…" にも載る)。
            public int autoTuneLeakParts;
            public int autoTuneLeakPixels;
            // 漏れの確かめの線の段で含めた(外す部品の中の淡い線を「ここも塗る」へ書いた)提案の数と画素数(作業解像度)。0 でなければ、
            // includeMask には導出の後に足した「ここも塗る」が入っている(由来 autoTune の "lines=…" にも載る)。
            public int autoTuneLineParts;
            public int autoTuneLinePixels;
        }

        [Serializable]
        private class MetaDto {
            public string assetPath = "";
            public int textureW, textureH;
            public int maskW, maskH;
            public string unityVersion = "";
            public string packageVersion = "";
            public string createdAt = "";
            public List<ZoneMetaDto> zones = new List<ZoneMetaDto>();
        }
    }
}
