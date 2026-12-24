// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace Iroca.EditorTests {
    /// <summary>
    /// 保存ファイルの読み込みのファザー。利用者のディスクの上の JSON(セッション・マスク・プリセット・レシピ・結び付いたレシピの GUID)を、
    /// 製品の保存の関数で正しく作ってから、木の単位(項目の削除・型違い・範囲外・配列の長さ違い・ゾーン 0 個〜数百個・id の重複・
    /// マスクの寸法の食い違い・壊れた Base64・巨大な数)と文字の単位(切り詰め・空・BOM)で壊して読ませる。カテゴリ Fuzz。
    /// IROCA_FUZZ_SEEDS が無ければ Ignore(<see cref="FuzzEnv"/>)。
    /// <para>
    /// 検査する決まり(根拠): 読めないファイルは例外を外へ出さず null と unreadable で返す(SessionFileStore.LoadSession・
    /// MaskFileStore.LoadMask・PresetStore.Load・RecipeStore.Load の catch)。読めなかったファイルは、次の保存で消さない
    /// (EditingSessionPersistenceTests.UnreadableFiles_AreNotDeletedByAnEmptySave)。値は処理の入口で範囲へ丸められる
    /// (PixelProcessor の ClampZone・RecolorSettings の丸め。RecolorValueRanges)。読めた状態でその後の再着色が落ちない。
    /// 書いた直後のファイルは読み戻せる。ヒープの外の確保(マスク・画素)を漏らさない。
    /// </para>
    /// </summary>
    [Category("Fuzz")]
    public class FuzzPersistenceTests {
        private const string Target = "persistence";
        private const int TexW = 8, TexH = 4;

        private FuzzRecorder _rec;
        private FuzzLogCapture _log;
        private TestAssets _assets;
        private Texture2D _tex;
        private string _guid;
        private string _tempDir;
        private string _input = "";
        private readonly List<EditingSession> _sessions = new List<EditingSession>();

        private string SessionPath => Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
        private string MaskPath => Path.Combine(MaskFileStore.CacheDir, _guid + ".iroca-mask.json");

        [Test, Timeout(2700000)]
        public void Fuzz_SavedFiles() {
            if (!FuzzEnv.TryGetSeeds(Target, out long from, out long to)) {
                Assert.Ignore("IROCA_FUZZ_SEEDS が無いので回さない(ファザー。普段の EditMode では回らない)");
            }
            _rec = new FuzzRecorder(Target);
            _log = new FuzzLogCapture(_rec) { CurrentInput = () => _input };
            bool stoppedEarly = false;
            try {
                _assets = TestAssets.Create();
                string path = _assets.WritePng("tex", TestAssets.Solid(TexW, TexH, new Color32(200, 50, 50, 255)), TexW, TexH);
                _tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                _guid = AssetDatabase.AssetPathToGUID(path);
                _tempDir = Path.Combine(Path.GetTempPath(), "iroca-fuzz-persist-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(_tempDir);
                _rec.Info("seeds", from + ":" + to);
                double maxSeconds = FuzzEnv.MaxSeconds;
                for (long seed = from; seed < to; seed++) {
                    if (maxSeconds > 0 && _rec.ElapsedSeconds > maxSeconds) {
                        stoppedEarly = true;
                        _rec.Info("stopped_at_seed", seed.ToString(CultureInfo.InvariantCulture));
                        break;
                    }
                    RunCase(seed);
                    _rec.Total++;
                    if (seed % 200 == 199) {
                        Undo.ClearAll();
                    }
                }
            } finally {
                DisposeSessions();
                _log?.Dispose();
                try {
                    DeleteCacheFiles();
                    if (_tempDir != null && Directory.Exists(_tempDir)) {
                        Directory.Delete(_tempDir, true);
                    }
                    _assets?.Dispose();
                } catch (Exception ex) {
                    Debug.LogWarning("[FuzzPersistence] cleanup failed: " + ex.Message);
                }
                _rec.WriteSummary(stoppedEarly);
            }
            Assert.AreEqual(0, _rec.Findings, $"発見 {_rec.Findings} 件(署名ごとの内訳は {FuzzEnv.OutDir(Target)}/summary.json)");
        }

        // ───────────────────────── 1 件 ─────────────────────────

        private void RunCase(long seed) {
            var r = new Random((int)seed);
            _log.CurrentSeed = seed;
            _input = "";
            long maskBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask);
            long pixelsBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            var watch = Stopwatch.StartNew();
            int mode = r.Next(100);
            string label = mode < 50 ? "session" : mode < 75 ? "preset" : mode < 90 ? "recipe" : "boundrecipe";
            try {
                if (mode < 50) {
                    CaseSessionFiles(r, seed);
                } else if (mode < 75) {
                    CasePreset(r, seed);
                } else if (mode < 90) {
                    CaseRecipe(r, seed);
                } else {
                    CaseBoundRecipe(r, seed);
                }
            } catch (Exception ex) {
                _rec.Finding(FuzzSig.Of(ex), seed, label + ": " + FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message,
                    ("input.txt", _input), ("exception.txt", FuzzSig.Describe(ex)));
            } finally {
                DisposeSessions();
                DeleteCacheFiles();
            }
            long maskAfter = IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask);
            long pixelsAfter = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            if (maskAfter != maskBefore || pixelsAfter != pixelsBefore) {
                _rec.Finding("LEAK:native-memory-not-returned", seed,
                    $"{label}: マスク {maskAfter - maskBefore} バイト・画素 {pixelsAfter - pixelsBefore} バイトが残った", ("input.txt", _input));
            }
            if (watch.Elapsed.TotalSeconds > 20) {
                _rec.Finding("SLOW-CASE", seed, $"{label}: {watch.Elapsed.TotalSeconds:F1} 秒かかった", ("input.txt", _input));
            }
        }

        private EditingSession Open() {
            var e = new EditingSession(IrocaEditingDocument.Create(IrocaSessionState.CreateDefault(), _tex, null));
            _sessions.Add(e);
            return e;
        }

        private void DisposeSessions() {
            foreach (var e in _sessions) {
                try {
                    e.Masks.Clear();
                    e.MaskHistory.Clear();
                    Object.DestroyImmediate(e.Document);
                } catch (Exception ex) {
                    Debug.LogWarning("[FuzzPersistence] dispose failed: " + ex.Message);
                }
            }
            _sessions.Clear();
        }

        private void DeleteCacheFiles() {
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, _guid + "*")) {
                    try { File.Delete(f); } catch (IOException) { /* 次の件で消える */ }
                }
            }
        }

        // ───────────────────────── 正しい保存の作り方 ─────────────────────────

        private static ColorZone RandomZone(Random r, int index) {
            var z = new ColorZone {
                name = "zone" + index,
                sampleColor = new Color((float)r.NextDouble(), (float)r.NextDouble(), (float)r.NextDouble(), 1f),
                sampleColorSet = true,
                targetColor = new Color((float)r.NextDouble(), (float)r.NextDouble(), (float)r.NextDouble(), 1f),
                targetColorSet = true,
                tolerance = (float)r.NextDouble(),
                valueBlend = (float)r.NextDouble(),
                edgeSoftness = (float)r.NextDouble(),
                enabled = r.NextDouble() < 0.9,
                sampleUV = new Vector2((float)r.NextDouble(), (float)r.NextDouble()),
            };
            if (r.NextDouble() < 0.3) {
                z.extraSamples.Add(new Color((float)r.NextDouble(), (float)r.NextDouble(), (float)r.NextDouble(), 1f));
            }
            z.EnsureId();
            return z;
        }

        private static int ZoneCount(Random r) {
            double x = r.NextDouble();
            if (x < 0.06) {
                return 0;
            }
            if (x < 0.50) {
                return 1;
            }
            if (x < 0.90) {
                return r.Next(2, 6);
            }
            if (x < 0.99) {
                return r.Next(20, 120);
            }
            return r.Next(300, 500);
        }

        private static bool[] RandomMask(Random r, int w, int h) {
            var m = new bool[w * h];
            for (int i = 0; i < m.Length; i++) {
                m[i] = r.NextDouble() < 0.4;
            }
            return m;
        }

        // 保存の関数で正しく作る(ゾーン・設定・マスクを持つ編集 → Save)。
        private IrocaSessionState BuildAndSave(Random r) {
            var e = Open();
            int n = ZoneCount(r);
            for (int i = 0; i < n; i++) {
                e.State.zones.Add(RandomZone(r, i));
            }
            e.State.edgeFeather = (float)(r.NextDouble() * 5);
            e.State.antiAliasCleanup = r.Next(0, 6);
            e.State.holeFillPasses = r.Next(0, 11);
            e.Masks.Reset(TexW, TexH);
            if (r.NextDouble() < 0.6) {
                e.Masks.SetCommon(NativeBitMask.FromBools(RandomMask(r, TexW, TexH), TexW, TexH));
            }
            foreach (var z in e.State.zones) {
                if (r.NextDouble() < 0.5) {
                    e.Masks.SetLayer(false, z.id, NativeBitMask.FromBools(RandomMask(r, TexW, TexH), TexW, TexH));
                }
                if (r.NextDouble() < 0.2) {
                    e.Masks.SetLayer(true, z.id, NativeBitMask.FromBools(RandomMask(r, TexW, TexH), TexW, TexH));
                }
            }
            e.Save(saveMasks: true, out _);
            var saved = e.ToSaveState();
            DisposeSessions();
            return saved;
        }

        // 木を変異させ、ときどき文字の単位でも壊す。ファイルに書く文字列を返す。
        private static string BreakText(string text, Random r, int minMutations) {
            object tree = FuzzJson.Parse(text);
            if (tree is Dictionary<string, object>) {
                int n = Math.Max(minMutations, r.Next(100) < 20 ? 0 : 1 + r.Next(4));
                for (int i = 0; i < n; i++) {
                    FuzzJson.MutateOnce(tree, r, arrayCap: 600);
                }
                text = FuzzJson.Write(tree);
            }
            double x = r.NextDouble();
            if (x < 0.20) {
                text = FuzzJson.MutateText(text, r);
            } else if (x < 0.23) {
                text = Pick(r, "", "null", "{}", "[]", "\"\"", "0", "{\"zones\":", "﻿{}", new string('{', 5000));
            }
            return text;
        }

        private static T Pick<T>(Random r, params T[] xs) => xs[r.Next(xs.Length)];

        private static void WriteFile(string path, string text, Random r) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (r.NextDouble() < 0.03) {
                // バイト列としても壊れたもの(UTF-8 ではない)
                var bytes = new byte[r.Next(0, 300)];
                r.NextBytes(bytes);
                File.WriteAllBytes(path, bytes);
            } else {
                File.WriteAllText(path, text, new UTF8Encoding(false));
            }
        }

        // ───────────────────────── セッション・マスクのファイル ─────────────────────────

        private void CaseSessionFiles(Random r, long seed) {
            var saved = BuildAndSave(r);
            string sessionText = File.Exists(SessionPath) ? File.ReadAllText(SessionPath) : JsonUtility.ToJson(IrocaSessionState.CreateDefault());
            string maskText = File.Exists(MaskPath) ? File.ReadAllText(MaskPath) : JsonUtility.ToJson(saved.maskState);
            int which = r.Next(10);   // 0-3 セッションだけ・4-7 マスクだけ・8-9 両方
            string newSession = which < 4 || which >= 8 ? BreakText(sessionText, r, 1) : sessionText;
            string newMask = which >= 4 ? BreakText(maskText, r, 1) : maskText;
            WriteFile(SessionPath, newSession, r);
            WriteFile(MaskPath, newMask, r);
            _input = "mode: session+mask files (guid " + _guid + ")";
            Sidecar("session.json", newSession);
            Sidecar("mask.json", newMask);

            var e = Open();
            e.LoadSessionFromFile();
            bool restored = e.RestoreMasksFromFile();
            e.RecheckSessionFile(adoptMissed: r.NextDouble() < 0.5);
            e.RecheckMaskFile();
            AfterLoad(seed, e, "session", true);
            // 読み直しの別の関数(レシピの状態からのマスク)
            e.RestoreMasksFromRecipeState();
            _rec.Observe(restored ? "session: masks restored" : "session: masks not restored");
            _rec.Observe(e.SessionLoadFailed ? "session: marked unreadable" : "session: read");
        }

        // 失敗の記録に付ける入力(ファイルの中身)。
        private readonly Dictionary<string, string> _sidecars = new Dictionary<string, string>();

        private void Sidecar(string name, string text) {
            _sidecars[name] = text;
            var sb = new StringBuilder(_input);
            sb.Append('\n').Append("--- ").Append(name).Append(" (").Append(text.Length).Append(" chars) ---\n");
            sb.Append(text.Length > 400_000 ? text.Substring(0, 400_000) + "\n...(truncated)" : text);
            _input = sb.ToString();
        }

        // 読み込みの後の検査(再着色が落ちない・値が範囲へ丸められる・保存が読めないファイルを消さない・書いたものを読み戻せる)。
        private void AfterLoad(long seed, EditingSession e, string label, bool checkSave) {
            if (e.State == null || e.State.zones == null) {
                _rec.Finding("LOAD:state-or-zones-null", seed, label, ("input.txt", _input));
                return;
            }
            if (FuzzEnv.Break == "check" && seed % 5 == 0) {
                _rec.Finding("BREAK:load-flagged-on-purpose", seed, "わざと壊した検査(IROCA_FUZZ_BREAK=check): 読み込みの後を発見にする",
                    ("input.txt", _input));
            }
            RecolorAfterLoad(seed, e, label);
            if (!checkSave) {
                return;
            }
            bool sessionFailed = e.SessionLoadFailed;
            bool maskFailed = e.MaskLoadFailed;
            bool sessionExisted = File.Exists(SessionPath);
            bool maskExisted = File.Exists(MaskPath);
            int zones = e.State.zones.Count;
            e.Save(saveMasks: true, out _);
            if (sessionFailed && sessionExisted && !File.Exists(SessionPath)) {
                _rec.Finding("PERSIST:unreadable-session-file-deleted-by-save", seed, label, ("input.txt", _input));
            }
            if (maskFailed && maskExisted && !File.Exists(MaskPath)) {
                _rec.Finding("PERSIST:unreadable-mask-file-deleted-by-save", seed, label, ("input.txt", _input));
            }
            if (!sessionFailed && !maskFailed) {
                // 書いた直後のファイルは読み戻せる
                var back = Open();
                back.LoadSessionFromFile();
                back.RestoreMasksFromFile();
                if (back.SessionLoadFailed || back.MaskLoadFailed) {
                    _rec.Finding("PERSIST:file-written-by-save-is-unreadable", seed,
                        $"{label}: session unreadable={back.SessionLoadFailed} mask unreadable={back.MaskLoadFailed}", ("input.txt", _input));
                } else if (back.State.zones.Count != zones) {
                    _rec.Finding("PERSIST:zone-count-changed-by-save-and-load", seed, $"{label}: {zones} -> {back.State.zones.Count}",
                        ("input.txt", _input));
                }
            }
        }

        private void RecolorAfterLoad(long seed, EditingSession e, string label) {
            var saved = e.ToSaveState();
            var input = RecolorInput.FromSaved(saved);
            if (input == null) {
                _rec.Observe(label + ": no enabled zone (recolor not run)");
                return;
            }
            try {
                int w = TexW, h = TexH;
                if (e.Masks.HasLayers && e.Masks.Width > 0 && e.Masks.Height > 0) {
                    w = e.Masks.Width;
                    h = e.Masks.Height;
                }
                if ((long)w * h > 1_000_000) {
                    _rec.Observe(label + ": mask size too big to recolor in the fuzzer (skipped)");
                    return;
                }
                var px = new Color32[w * h];
                for (int i = 0; i < px.Length; i++) {
                    px[i] = new Color32((byte)(i * 7), (byte)(i * 13 + 40), (byte)(i * 29 + 90), 255);
                }
                PixelProcessor.ProcessPixelsArray(px, w, h, input.Masks, input.Zones, input.Settings, default);
                foreach (var z in input.Zones) {
                    if (z != null && RecolorValueRanges.ClampZone(z)) {
                        _rec.Finding("CLAMP:zone-value-out-of-range-after-recolor", seed, $"{label}: zone '{z.name}'", ("input.txt", _input));
                        break;
                    }
                }
                var s = input.Settings;
                var names = RecolorValueRanges.ClampedSettingNames(s.edgeFeather, s.antiAliasCleanup, s.holeFillPasses,
                    s.holeFillMinNeighbors, s.relaxedSatMin, s.relaxedSatRamp, s.decontaminationRadius);
                if (names.Count > 0) {
                    _rec.Finding("CLAMP:setting-out-of-range-after-load", seed, label + ": " + string.Join(",", names), ("input.txt", _input));
                }
            } finally {
                input.ReleaseMasks();
            }
        }

        // ───────────────────────── プリセット ─────────────────────────

        private void CasePreset(Random r, long seed) {
            var preset = new IrocaPresetData { name = "fuzz", schemaVersion = IrocaPresetData.CurrentSchemaVersion };
            int n = Math.Min(ZoneCount(r), 40);
            for (int i = 0; i < n; i++) {
                var z = RandomZone(r, i);
                preset.zones.Add(z);
                if (r.NextDouble() < 0.5) {
                    preset.zoneMasks.Add(new ZoneMaskEntry { zoneId = z.id, maskBase64 = MaskRle.Encode(RandomMask(r, TexW, TexH), TexW, TexH) });
                }
                if (r.NextDouble() < 0.2) {
                    preset.zoneIncludeMasks.Add(new ZoneMaskEntry { zoneId = z.id, maskBase64 = MaskRle.Encode(RandomMask(r, TexW, TexH), TexW, TexH) });
                }
            }
            preset.maskWidth = TexW;
            preset.maskHeight = TexH;
            preset.commonMaskBase64 = MaskRle.Encode(RandomMask(r, TexW, TexH), TexW, TexH);
            preset.sourceTextureGuid = r.NextDouble() < 0.5 ? _guid : "";
            string text = BreakText(JsonUtility.ToJson(preset), r, 0);
            string file = Path.Combine(_tempDir, "p" + (seed % 4) + ".json");
            WriteFile(file, text, r);
            _input = "mode: preset file";
            Sidecar("preset.json", text);

            string probe = PresetStore.ReadSourceTextureGuid(file);
            _rec.Observe(probe == null ? "preset: probe returned null" : "preset: probe ok");
            var loaded = PresetStore.Load(file);
            if (loaded == null) {
                _rec.Observe("preset: not loaded (null)");
                return;
            }
            var e = Open();
            e.ApplyPreset(loaded, applyMasks: r.NextDouble() < 0.8);
            AfterLoad(seed, e, "preset", checkSave: true);
        }

        // ───────────────────────── レシピ ─────────────────────────

        private void CaseRecipe(Random r, long seed) {
            var saved = BuildAndSave(r);
            string json = JsonUtility.ToJson(saved);
            string text = BreakText(json, r, 0);
            var recipe = ScriptableObject.CreateInstance<IrocaRecipe>();
            try {
                recipe.name = "fuzz";
                recipe.sessionJson = text;
                recipe.formatVersion = Pick(r, IrocaRecipe.CurrentFormatVersion, IrocaRecipe.CurrentFormatVersion, IrocaRecipe.CurrentFormatVersion,
                    0, -1, IrocaRecipe.CurrentFormatVersion + 1, int.MaxValue, int.MinValue);
                _input = "mode: recipe (formatVersion " + recipe.formatVersion + ")";
                Sidecar("sessionJson.json", text);
                var zones = RecipeStore.LoadZones(recipe);
                var state = RecipeStore.Load(recipe);
                var viaPersistence = SessionPersistence.LoadFromRecipe(recipe);
                if ((state == null) != (zones == null)) {
                    _rec.Finding("RECIPE:Load-and-LoadZones-disagree", seed, $"Load null={state == null}, LoadZones null={zones == null}",
                        ("input.txt", _input));
                }
                if ((state == null) != (viaPersistence == null)) {
                    _rec.Finding("RECIPE:Load-and-LoadFromRecipe-disagree", seed, $"Load null={state == null}, LoadFromRecipe null={viaPersistence == null}",
                        ("input.txt", _input));
                }
                if (state == null) {
                    _rec.Observe("recipe: not readable (null)");
                    return;
                }
                var e = Open();
                e.Document.session = state;
                e.EnsureAllZoneIds();
                e.RestoreMasksFromRecipeState();
                AfterLoad(seed, e, "recipe", checkSave: false);
            } finally {
                Object.DestroyImmediate(recipe);
            }
        }

        // 結び付いたレシピの GUID のファイル(1 行)。壊れた中身でも、レシピの探索が落ちない。
        private void CaseBoundRecipe(Random r, long seed) {
            string path = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-recipe");
            Directory.CreateDirectory(SessionFileStore.CacheDir);
            string text = Pick(r, "", " ", "\n", "00000000000000000000000000000000", new string('f', 5000), "../../x", "\0", "Assets/x.asset",
                "zz", _guid, "﻿" + _guid);
            WriteFile(path, text, r);
            _input = "mode: bound recipe guid file\n" + text;
            string got = SessionFileStore.LoadBoundRecipeGuid(SessionPersistence.StorageKeyOf(_tex));
            var recipe = SessionPersistence.RecipeFor(_tex, null);
            _rec.Observe("boundrecipe: " + (got == null ? "null" : "string") + "/" + (recipe == null ? "no recipe" : "recipe"));
        }
    }
}
