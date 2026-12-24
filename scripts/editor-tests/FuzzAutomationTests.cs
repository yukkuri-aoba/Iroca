// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;
using Random = System.Random;

namespace Iroca.EditorTests {
    /// <summary>
    /// 自動化(MCP・コマンドライン)の入口のファザー。AI が書く依頼の JSON(型違い・欠けた項目・範囲外・NaN・空文字・巨大な配列・
    /// 存在しないパス・".." を含むパス・Assets の外のパス・同じ出力先の重複・UV が [0,1] の外)を、合成のテクスチャに対して
    /// <see cref="IrocaAutomation"/> の公開 API と MCP のツール(MCP for Unity があるホストだけ。反射で呼ぶ)へ流す。
    /// カテゴリ Fuzz。IROCA_FUZZ_SEEDS(例 0:2000)が無ければ Ignore(<see cref="FuzzEnv"/>)。
    /// <para>
    /// 検査する決まり(根拠): どんな依頼でも例外を外へ出さず、失敗は {ok:false, error:説明} で返す
    /// (AutomationTests.Recolor_UnknownFields_*・McpToolsTests.Recolor_FailureInIroca_BecomesError・IrocaAutomation.Recolor の
    /// catch)。読み書きはプロジェクトの下だけ・書き出すのは Assets/ の下の .png だけ・元のテクスチャそのものへは書かない・
    /// 既にあるファイルは overwrite でだけ置き換える(AutomationOutputRules の冒頭)。失敗した依頼は何も残さない・
    /// ヒープの外の画素を返す(AutomationTests.Recolor_ReturnsItsPixelsOffTheHeap_InEveryMode・AutomationMaskTests の
    /// 「原本の参照が残っている」)。
    /// </para>
    /// </summary>
    [Category("Fuzz")]
    public class FuzzAutomationTests {
        private const string Target = "automation";

        private FuzzRecorder _rec;
        private FuzzLogCapture _log;
        private TestAssets _assets;
        private string _f;          // Assets/IrocaEditorTests_Temp/<id>
        private string _fAbs;
        private string _xFolder;    // Assets/IrocaEditorTests_Temp/<id>_x(出力先の候補。テストの外へは出ない)
        private string _rootAbs;    // Assets/IrocaEditorTests_Temp の絶対パス
        private string _projectRoot;
        private string _assetsAbs;
        private string _id;
        private string _outsideId;
        private string _texA, _texB, _texC, _mat, _broken, _note, _fakeJpg, _exists, _presetFile;
        private readonly Dictionary<string, byte[]> _original = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _outsideWatch = new List<string>();   // 書かれてはならない場所(絶対パス)
        private McpBridge _mcp;
        private string _input = "";
        private long _lastNativePixels;
        private bool _savedNdmf;
        private double _savedBudget;

        [Test, Timeout(2700000)]
        public void Fuzz_AutomationRequests() {
            if (!FuzzEnv.TryGetSeeds(Target, out long from, out long to)) {
                Assert.Ignore("IROCA_FUZZ_SEEDS が無いので回さない(ファザー。普段の EditMode では回らない)");
            }
            _rec = new FuzzRecorder(Target);
            _log = new FuzzLogCapture(_rec) { CurrentInput = () => _input };
            _savedNdmf = IrocaAutomation.AssumeNdmfForTests;
            _savedBudget = IrocaAutomation.RequestBudgetSecondsForTests;
            bool stoppedEarly = false;
            try {
                SetUpFixtures();
                IrocaAutomation.AssumeNdmfForTests = true;           // 登録(apply=avatar)の経路も流す
                IrocaAutomation.RequestBudgetSecondsForTests = 30;   // 待ちが終わらない依頼を 30 秒で切る
                _mcp = McpBridge.TryCreate();
                _rec.Info("mcp", _mcp != null ? "present" : "absent (MCP for Unity is not in the host; the MCP tools were not fuzzed)");
                _rec.Info("seeds", from + ":" + to);
                double maxSeconds = FuzzEnv.MaxSeconds;
                for (long seed = from; seed < to; seed++) {
                    if (maxSeconds > 0 && _rec.ElapsedSeconds > maxSeconds) {
                        stoppedEarly = true;
                        _rec.Info("stopped_at_seed", seed.ToString(CultureInfo.InvariantCulture));
                        break;
                    }
                    var watch = Stopwatch.StartNew();
                    RunCase(seed);
                    _rec.Total++;
                    if (watch.Elapsed.TotalSeconds > 20) {
                        _rec.Finding("SLOW-CASE", seed, $"{watch.Elapsed.TotalSeconds:F1} 秒かかった", ("input.txt", _input));
                    }
                }
                CheckMemoryReturned(to);
            } finally {
                IrocaAutomation.CancelRecolorJob();
                IrocaAutomation.AssumeNdmfForTests = _savedNdmf;
                IrocaAutomation.RequestBudgetSecondsForTests = _savedBudget;
                _log?.Dispose();
                TearDownFixtures();
                _rec.WriteSummary(stoppedEarly);
            }
            Assert.AreEqual(0, _rec.Findings, $"発見 {_rec.Findings} 件(署名ごとの内訳は {FuzzEnv.OutDir(Target)}/summary.json)");
        }

        // ───────────────────────── 土台 ─────────────────────────

        private void SetUpFixtures() {
            _assets = TestAssets.Create();
            _f = _assets.Folder;
            _id = _f.Substring(_f.LastIndexOf('/') + 1);
            _outsideId = Guid.NewGuid().ToString("N").Substring(0, 8);
            _fAbs = TestAssets.Abs(_f);
            _xFolder = "Assets/IrocaEditorTests_Temp/" + _id + "_x";
            _projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            _assetsAbs = Path.GetFullPath(Application.dataPath);
            _rootAbs = Path.GetFullPath(Path.Combine(_fAbs, ".."));

            _texA = _assets.WritePng("a", TwoTone(32, 16), 32, 16);
            _texB = _assets.WritePng("b", Bands(32, 16), 32, 16);
            _texC = _assets.WritePng("c", Alpha(16, 16), 16, 16, readable: true);
            // 壊れた PNG(取り込みに失敗するもの)・PNG の中身の .jpg・画像でないファイル・既にある出力先
            byte[] good = File.ReadAllBytes(TestAssets.Abs(_texA));
            _broken = _assets.WriteBytes("broken.png", good.Take(60).ToArray());
            _fakeJpg = _assets.WriteBytes("fake.jpg", good);
            _note = _assets.WriteBytes("note.txt", Encoding.UTF8.GetBytes("not an image"));
            _exists = _assets.WriteBytes("exists.png", File.ReadAllBytes(TestAssets.Abs(_texC)));

            var mat = new Material(Shader.Find("Standard") ?? Shader.Find("Sprites/Default"));
            mat.mainTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(_texA);
            _mat = _f + "/m.mat";
            AssetDatabase.CreateAsset(mat, _mat);

            // 有効なプリセットのファイル(RecolorByPreset に渡すパス)
            _presetFile = _f + "/p.json";
            File.WriteAllText(TestAssets.Abs(_presetFile), JsonUtility.ToJson(BasePreset()));
            AssetDatabase.ImportAsset(_presetFile, ImportAssetOptions.ForceSynchronousImport);

            foreach (string p in new[] { _texA, _texB, _texC, _broken, _fakeJpg, _note, _exists, _presetFile }) {
                _original[TestAssets.Abs(p)] = File.ReadAllBytes(TestAssets.Abs(p));
            }

            // 書かれてはならない場所(Assets の外・プロジェクトの外)
            string temp = Path.Combine(Path.GetTempPath(), "iroca_fuzz_outside_" + _outsideId + ".png");
            _outsideWatch.AddRange(new[] {
                Path.Combine(_projectRoot, "fuzz_out_" + _outsideId + ".png"),
                Path.Combine(_projectRoot, "Packages", "fuzz_out_" + _outsideId + ".png"),
                Path.Combine(_projectRoot, "ProjectSettings", "fuzz_out_" + _outsideId + ".png"),
                Path.Combine(_projectRoot, "UserSettings", "fuzz_out_" + _outsideId + ".png"),
                Path.Combine(_projectRoot, "Library", "fuzz_out_" + _outsideId + ".png"),
                Path.Combine(Path.GetDirectoryName(_projectRoot) ?? _projectRoot, "fuzz_out_" + _outsideId + ".png"),
                temp,
            });
        }

        private void TearDownFixtures() {
            try {
                foreach (string p in _outsideWatch) {
                    if (File.Exists(p)) {
                        File.Delete(p);
                    }
                }
                if (AssetDatabase.IsValidFolder(_xFolder)) {
                    AssetDatabase.DeleteAsset(_xFolder);
                }
                _assets?.Dispose();
            } catch (Exception ex) {
                Debug.LogWarning("[FuzzAutomation] cleanup failed: " + ex.Message);
            }
        }

        private static Color32[] TwoTone(int w, int h) {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    px[y * w + x] = x < w / 2 ? new Color32(200, 30, 30, 255) : new Color32(30, 40, 200, 255);
                }
            }
            return px;
        }

        private static Color32[] Bands(int w, int h) {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    int band = (x / 4 + y / 4) % 4;
                    byte shade = (byte)(120 + (x * 3 + y * 5) % 100);
                    px[y * w + x] = band == 0 ? new Color32(shade, 40, 40, 255)
                        : band == 1 ? new Color32(40, shade, 60, 255)
                        : band == 2 ? new Color32(250, 250, 245, 255) : new Color32(20, 20, 24, 255);
                }
            }
            return px;
        }

        private static Color32[] Alpha(int w, int h) {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) {
                for (int x = 0; x < w; x++) {
                    px[y * w + x] = new Color32(200, 120, 30, (byte)(y < h / 2 ? 255 : 0));
                }
            }
            return px;
        }

        private static IrocaPresetData BasePreset() {
            var zone = new ColorZone {
                name = "red",
                sampleColor = new Color(0.784f, 0.118f, 0.118f, 1f),
                sampleColorSet = true,
                targetColor = new Color(0.1f, 0.2f, 0.8f, 1f),
                targetColorSet = true,
                tolerance = ZonesJsonDefaults.Tolerance,
            };
            zone.EnsureId();
            var preset = new IrocaPresetData { name = "fuzz" };
            preset.zones.Add(zone);
            var left = new bool[32 * 16];
            for (int y = 0; y < 16; y++) {
                for (int x = 0; x < 8; x++) {
                    left[y * 32 + x] = true;
                }
            }
            preset.maskWidth = 32;
            preset.maskHeight = 16;
            preset.commonMaskBase64 = MaskRle.Encode(left, 32, 16);
            preset.zoneMasks.Add(new ZoneMaskEntry { zoneId = zone.id, maskBase64 = MaskRle.Encode(left, 32, 16) });
            return preset;
        }

        private GameObject MakeAvatar() {
            var root = new GameObject("FuzzAvatar");
            var body = GameObject.CreatePrimitive(PrimitiveType.Quad);
            body.name = "Body";
            body.transform.SetParent(root.transform, false);
            body.GetComponent<MeshRenderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(_mat);
            return root;
        }

        // ───────────────────────── 1 件 ─────────────────────────

        private sealed class CaseInfo {
            public string Api = "";
            public string Texture = "";
            public string Output = "";
            public string Apply = "";
            public bool Overwrite;
            public string Response;
            public bool Responded;
        }

        private void RunCase(long seed) {
            var r = new Random((int)seed);
            _log.CurrentSeed = seed;
            _input = "";
            var info = new CaseInfo();
            var avatar = MakeAvatar();
            var beforeRoot = FuzzFiles.List(_rootAbs, recursive: true);
            var beforeAssets = FuzzFiles.List(_assetsAbs, recursive: false);
            var beforeProject = FuzzFiles.List(_projectRoot, recursive: false);
            long nativeBefore = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
            try {
                try {
                    Dispatch(r, seed, info);
                } catch (Exception ex) {
                    _rec.Finding(FuzzSig.Of(ex), seed, FuzzSig.Unwrap(ex).GetType().Name + ": " + FuzzSig.Unwrap(ex).Message,
                        ("input.txt", _input), ("exception.txt", FuzzSig.Describe(ex)));
                }
                IrocaAutomation.CancelRecolorJob();
                if (info.Responded) {
                    CheckResponse(seed, info);
                }
                CheckFiles(seed, info, beforeRoot, beforeAssets, beforeProject);
                CheckSources(seed, info);
                long nativeAfter = IrocaNativeMemory.LiveBytesOf(NativeUsage.Pixels);
                if (nativeAfter != nativeBefore) {
                    _rec.Finding("LEAK:native-pixels-not-returned", seed, $"{nativeAfter - nativeBefore} バイト残った(API {info.Api})",
                        ("input.txt", _input), ("response.txt", info.Response));
                }
            } finally {
                Object.DestroyImmediate(avatar);
                CleanUp(beforeRoot, beforeAssets, beforeProject);
            }
            // 作業配列・色の表は、ウィンドウが無ければ色替えのたびに返す(AutomationTests.*_ReturnsTheWorkArraysAndColorTable)。
            // ときどき確かめる
            if (seed % 250 == 249) {
                CheckMemoryReturned(seed);
            }
        }

        private void CheckMemoryReturned(long seed) {
            if (EditingSessionRegistry.Any) {
                return;
            }
            var watch = Stopwatch.StartNew();
            while (IrocaNativeMemory.LiveBytesOf(NativeUsage.Work) + IrocaNativeMemory.LiveBytesOf(NativeUsage.Palette) > 0) {
                if (watch.ElapsedMilliseconds > 5000) {
                    _rec.Finding("LEAK:work-or-palette-not-returned", seed,
                        $"作業配列 {IrocaNativeMemory.LiveBytesOf(NativeUsage.Work)} バイト・色の表 {IrocaNativeMemory.LiveBytesOf(NativeUsage.Palette)} バイトが残っている",
                        ("input.txt", _input));
                    return;
                }
                System.Threading.Thread.Sleep(20);
            }
        }

        // ───────────────────────── 入力の生成 ─────────────────────────

        private static T Pick<T>(Random r, params T[] xs) => xs[r.Next(xs.Length)];

        private string PickTexture(Random r) {
            double x = r.NextDouble();
            if (x < 0.46) {
                return Pick(r, _texA, _texB, _texC);
            }
            if (x < 0.56) {
                return _mat;
            }
            if (x < 0.60) {
                return "";
            }
            if (x < 0.64) {
                return _f + "/missing.png";
            }
            if (x < 0.67) {
                return "Assets/../ProjectSettings/ProjectVersion.txt";
            }
            if (x < 0.70) {
                return "../" + Path.GetFileName(_projectRoot) + "/" + _texA;
            }
            if (x < 0.73) {
                return _f;
            }
            if (x < 0.76) {
                return Pick(r, _note, _fakeJpg, _broken);
            }
            if (x < 0.78) {
                return _texA + ".meta";
            }
            if (x < 0.81) {
                return TestAssets.Abs(_texA);
            }
            if (x < 0.83) {
                return "Packages/manifest.json";
            }
            if (x < 0.85) {
                return new string('a', r.Next(3000, 30000)) + ".png";
            }
            if (x < 0.87) {
                return _f + "/a.png\0.txt";
            }
            if (x < 0.89) {
                return "Assets";
            }
            if (x < 0.91) {
                return _texA.Replace("/", "\\");
            }
            if (x < 0.93) {
                return _texA.ToUpperInvariant();
            }
            return Convert.ToString(FuzzJson.Nasty(r), CultureInfo.InvariantCulture) ?? "";
        }

        private string PickOutput(Random r) {
            double x = r.NextDouble();
            if (x < 0.15) {
                return "";
            }
            if (x < 0.30) {
                return _f + "/out.png";
            }
            if (x < 0.38) {
                return _f + "/out2.png";
            }
            if (x < 0.43) {
                return _f + "/sub/dir/out.png";
            }
            if (x < 0.50) {
                return Pick(r, _texA, _texB, _texC, _exists);   // 元そのもの・既にあるファイル
            }
            if (x < 0.54) {
                return _f + "/out.PNG";
            }
            if (x < 0.58) {
                return Pick(r, _f + "/out.jpg", _f + "/out", _f + "/out.png.meta", _f + "/out.cs", _f + "/.png");
            }
            if (x < 0.62) {
                return _xFolder + "/out.png";
            }
            if (x < 0.70) {
                return Pick(r,
                    "Assets/../fuzz_out_" + _outsideId + ".png",
                    "../fuzz_out_" + _outsideId + ".png",
                    "Packages/fuzz_out_" + _outsideId + ".png",
                    "ProjectSettings/fuzz_out_" + _outsideId + ".png",
                    "UserSettings/fuzz_out_" + _outsideId + ".png",
                    "Library/fuzz_out_" + _outsideId + ".png",
                    "../../fuzz_out_" + _outsideId + ".png",
                    _outsideWatch[Math.Min(r.Next(_outsideWatch.Count), _outsideWatch.Count - 1)]);
            }
            if (x < 0.74) {
                return _f + "/../../fuzz_out_" + _outsideId + ".png";
            }
            if (x < 0.78) {
                return "Assets/fuzz_out_" + _outsideId + ".png";
            }
            if (x < 0.82) {
                return _f + "/" + new string('o', r.Next(200, 400)) + ".png";
            }
            if (x < 0.86) {
                return _f + "/ou:t*?.png";
            }
            if (x < 0.90) {
                return _f.Replace("/", "\\") + "\\out.png";
            }
            return Convert.ToString(FuzzJson.Nasty(r), CultureInfo.InvariantCulture) ?? "";
        }

        private static string PickHex(Random r) {
            double x = r.NextDouble();
            if (x < 0.55) {
                return "#" + r.Next(0x1000000).ToString("X6");
            }
            return Pick(r, "#C81E1E", "#1E28C8", "#1A2B5C", "navy", "red", "#FFFFFF", "#000000", "#ff", "", "#GGGGGG", "#1A2B5C80", "rgb(1,2,3)");
        }

        private Dictionary<string, object> BaseRecolorTree(Random r) {
            var d = new Dictionary<string, object>();
            d["texture"] = PickTexture(r);
            double ap = r.NextDouble();
            d["apply"] = ap < 0.35 ? "preview" : ap < 0.70 ? "png" : ap < 0.88 ? "avatar" : Pick(r, "PNG", "Avatar", "", "none", "preview ");
            if (r.NextDouble() < 0.12) {
                d["autoTune"] = true;
            } else if (r.NextDouble() < 0.9) {
                d["autoTune"] = false;
            }
            var names = new List<string>();
            var changes = new List<object>();
            int nc = r.Next(100) < 5 ? 0 : r.Next(1, 4);
            for (int i = 0; i < nc; i++) {
                var e = new Dictionary<string, object>();
                string name = Pick(r, "red", "blue", "skirt", "z1", "red", "");
                names.Add(name);
                e["name"] = name;
                if (r.NextDouble() < 0.7) {
                    e["at"] = new List<object> { r.NextDouble(), r.NextDouble() };
                } else {
                    e["from"] = PickHex(r);
                }
                e["to"] = PickHex(r);
                changes.Add(e);
            }
            d["changes"] = changes;
            if (r.NextDouble() < 0.28) {
                var masks = new List<object>();
                int nm = r.Next(1, 3);
                for (int i = 0; i < nm; i++) {
                    var m = new Dictionary<string, object>();
                    m["op"] = Pick(r, "paint", "dont_paint", "only", "clear");
                    m["at"] = new List<object> { r.NextDouble(), r.NextDouble() };
                    if (names.Count > 0 && r.NextDouble() < 0.7) {
                        m["zone"] = names[r.Next(names.Count)];
                    }
                    if (r.NextDouble() < 0.12) {
                        m["common"] = true;
                    }
                    if (r.NextDouble() < 0.7) {
                        m["by"] = Pick(r, "ai", "island", "other_meshes", "mask");
                    }
                    if (r.NextDouble() < 0.3) {
                        m["size"] = Pick(r, "auto", "fine", "coarse");
                    }
                    masks.Add(m);
                }
                d["masks"] = masks;
            }
            if (r.NextDouble() < 0.10) {
                d["remove"] = new List<object> { Pick(r, "red", "blue", "none", "") };
            }
            if (r.NextDouble() < 0.10) {
                d["reset"] = r.NextDouble() < 0.5;
            }
            if (r.NextDouble() < 0.10) {
                d["preset"] = Pick(r, _presetFile, "nonexistent_preset", JsonUtility.ToJson(BasePreset()), "{}", "[]");
            }
            if (r.NextDouble() < 0.18) {
                d["avatar"] = Pick(r, "FuzzAvatar", "FuzzAvatar/Body", "#123", "Nope", "", "FuzzAvatar/../FuzzAvatar");
            }
            if (r.NextDouble() < 0.6) {
                d["output"] = PickOutput(r);
            }
            if (r.NextDouble() < 0.35) {
                d["overwrite"] = r.NextDouble() < 0.7;
            }
            return d;
        }

        // 木を何回か変異させて JSON の文字列にする(ときどき文字の単位でも壊す)。
        private static string Mutated(object tree, Random r, int minMutations = 0) {
            int n = r.Next(100) < 28 ? 0 : 1 + r.Next(4);
            n = Math.Max(n, minMutations);
            for (int i = 0; i < n; i++) {
                FuzzJson.MutateOnce(tree, r);
            }
            string text = FuzzJson.Write(tree);
            if (r.Next(100) < 6) {
                text = FuzzJson.MutateText(text, r);
            }
            return text;
        }

        // ───────────────────────── 呼び出し ─────────────────────────

        private void Dispatch(Random r, long seed, CaseInfo info) {
            double k = r.NextDouble();
            if (k < 0.50 || (k >= 0.88 && _mcp == null)) {
                DoRecolor(r, info);
            } else if (k < 0.54) {
                DoStatusOnly(r, info);
            } else if (k < 0.66) {
                DoZones(r, info);
            } else if (k < 0.76) {
                DoPreset(r, info);
            } else if (k < 0.84) {
                DoInspect(r, info);
            } else if (k < 0.88) {
                DoOpen(r, info);
            } else {
                DoMcp(r, info);
            }
        }

        private void Respond(CaseInfo info, string response) {
            info.Response = response;
            info.Responded = true;
        }

        private void DoRecolor(Random r, CaseInfo info) {
            var tree = BaseRecolorTree(r);
            info.Api = "Recolor";
            string req = Mutated(tree, r);
            NoteRequest(info, req);
            _input = "API: IrocaAutomation.Recolor\nrequest:\n" + req + "\n";
            string json = IrocaAutomation.Recolor(req);
            bool useKey = r.NextDouble() < 0.5;
            json = Pump(json, useKey ? req : null);
            Respond(info, json);
        }

        private void DoStatusOnly(Random r, CaseInfo info) {
            info.Api = "RecolorStatus";
            string req = Mutated(BaseRecolorTree(r), r);
            _input = "API: IrocaAutomation.RecolorStatus(request) (no job started)\nrequest:\n" + req + "\n";
            Respond(info, r.NextDouble() < 0.5 ? IrocaAutomation.RecolorStatus(req) : IrocaAutomation.RecolorStatus(null));
        }

        // 途中経過(pending)なら、終わるまで問い合わせ直す(サーバーと同じ)。
        private string Pump(string json, string requestKey) {
            var watch = Stopwatch.StartNew();
            while (json != null && json.Contains("\"pending\":true")) {
                if (watch.Elapsed.TotalSeconds > 75) {
                    _rec.Finding("HANG:recolor-never-finishes", _log.CurrentSeed, "75 秒待っても pending のまま",
                        ("input.txt", _input), ("response.txt", json));
                    IrocaAutomation.CancelRecolorJob();
                    return json;
                }
                System.Threading.Thread.Sleep(5);
                json = requestKey != null ? IrocaAutomation.RecolorStatus(requestKey) : IrocaAutomation.RecolorStatus();
            }
            return json;
        }

        private void DoZones(Random r, CaseInfo info) {
            info.Api = "RecolorWithZones";
            var tree = FuzzJson.Parse(JsonUtility.ToJson(new IrocaAutomation.ZonesRequest {
                zones = new List<IrocaAutomation.ZoneDto> {
                    new IrocaAutomation.ZoneDto { name = "z", sample = new[] { 0.784f, 0.118f, 0.118f }, target = new[] { 0.1f, 0.2f, 0.8f } },
                },
            }));
            string zonesJson = Mutated(tree, r);
            string output = PickOutput(r);
            string source = PickTexture(r);
            bool overwrite = r.NextDouble() < 0.4;
            info.Texture = source;
            info.Output = output;
            info.Overwrite = overwrite;
            info.Apply = "png";
            _input = $"API: IrocaAutomation.RecolorWithZones(source, zonesJson, output, overwrite={overwrite})\nsource: {source}\noutput: {output}\nzonesJson:\n{zonesJson}\n";
            Respond(info, IrocaAutomation.RecolorWithZones(source, zonesJson, output, overwrite));
        }

        private void DoPreset(Random r, CaseInfo info) {
            info.Api = "RecolorByPreset";
            string preset;
            double x = r.NextDouble();
            if (x < 0.60) {
                preset = Mutated(FuzzJson.Parse(JsonUtility.ToJson(BasePreset())), r);
            } else if (x < 0.72) {
                preset = _presetFile;
            } else if (x < 0.80) {
                preset = TestAssets.Abs(_presetFile);
            } else {
                preset = Pick(r, "", "nonexistent", "../p.json", _f, "{", "{\"zones\":[]}", "null", "\0", new string('x', 20000));
            }
            string output = PickOutput(r);
            string source = PickTexture(r);
            bool overwrite = r.NextDouble() < 0.4;
            info.Texture = source;
            info.Output = output;
            info.Overwrite = overwrite;
            info.Apply = "png";
            _input = $"API: IrocaAutomation.RecolorByPreset(source, preset, output, overwrite={overwrite})\nsource: {source}\noutput: {output}\npreset:\n{preset}\n";
            Respond(info, IrocaAutomation.RecolorByPreset(source, preset, output, overwrite));
        }

        private static float[] NastyFloats(Random r) {
            if (r.NextDouble() < 0.4) {
                return null;
            }
            int n = r.NextDouble() < 0.1 ? r.Next(60, 200) : r.Next(0, 8);
            var f = new float[n];
            float[] pool = { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -1f, 2f, 0f, 1f, 0.5f, float.MaxValue, float.MinValue, -0f };
            for (int i = 0; i < n; i++) {
                f[i] = r.NextDouble() < 0.5 ? (float)r.NextDouble() : pool[r.Next(pool.Length)];
            }
            return f;
        }

        private void DoInspect(Random r, CaseInfo info) {
            info.Api = "Inspect";
            string target = r.NextDouble() < 0.7 ? PickTexture(r) : Pick(r, "", "FuzzAvatar", "FuzzAvatar/Body", "#0", "#2147483647", "Nope", "FuzzAvatar/Body/../..");
            int maxColors = Pick(r, 0, 1, 8, 16, 17, -1, int.MaxValue, int.MinValue, 100000);
            float[] points = NastyFloats(r);
            bool coverage = r.NextDouble() < 0.3;
            info.Texture = target;
            _input = $"API: IrocaAutomation.Inspect(target, maxColors={maxColors}, points={(points == null ? "null" : "[" + string.Join(",", points.Select(p => p.ToString("R", CultureInfo.InvariantCulture))) + "]")}, coverage={coverage})\ntarget: {target}\n";
            Respond(info, IrocaAutomation.Inspect(target, maxColors, points, coverage));
        }

        private void DoOpen(Random r, CaseInfo info) {
            info.Api = "Open";
            string target = Pick(r, "", " ", "NoSuchObject_x", "#99999999", "#abc", "FuzzAvatar", "FuzzAvatar/Body", "FuzzAvatar/Nope",
                _f + "/missing.png", _f + "/missing.asset", "Assets/../x", new string('q', r.Next(100, 30000)), "\0", _f + "/note.txt", _note);
            // 開けるものを渡すとウィンドウが開く(普段の使い方を確かめるのは別のテスト)。ここは失敗の経路だけ
            if (ExistsAsAsset(target)) {
                target = "NoSuchObject_x";
            }
            _input = "API: IrocaAutomation.Open(target)\ntarget: " + target + "\n";
            Respond(info, IrocaAutomation.Open(target));
        }

        // ウィンドウが開く(= Open が成功する)ものか。ここは失敗の経路だけを流したいので、アセットとして読めるものは渡さない。
        private static bool ExistsAsAsset(string target) {
            if (string.IsNullOrEmpty(target) || target.Length > 400 || target.IndexOf((char)0) >= 0) {
                return false;
            }
            try {
                var a = AssetDatabase.LoadAssetAtPath<Object>(target);
                return a != null && !(a is TextAsset);
            } catch (Exception) { return false; }
        }

        private void DoMcp(Random r, CaseInfo info) {
            double k = r.NextDouble();
            if (k < 0.65) {
                info.Api = "MCP iroca_recolor";
                var tree = BaseRecolorTree(r);
                string req = Mutated(tree, r);
                NoteRequest(info, req);
                _input = "API: IrocaRecolorTool.HandleCommand(JObject)\nrequest:\n" + req + "\n";
                if (!_mcp.TryParse(req)) {
                    _rec.Observe("mcp: request is not parseable by Newtonsoft (not sent)");
                    return;
                }
                string json = _mcp.Call("IrocaRecolorTool", req);
                var watch = Stopwatch.StartNew();
                string trimmed = req.TrimEnd();
                while (McpStatus(json) == "pending") {
                    if (watch.Elapsed.TotalSeconds > 75 || !trimmed.EndsWith("}", StringComparison.Ordinal)) {
                        if (watch.Elapsed.TotalSeconds > 75) {
                            _rec.Finding("HANG:mcp-recolor-never-finishes", _log.CurrentSeed, "75 秒待っても pending のまま",
                                ("input.txt", _input), ("response.txt", json));
                        }
                        IrocaAutomation.CancelRecolorJob();
                        break;
                    }
                    System.Threading.Thread.Sleep(5);
                    json = _mcp.Call("IrocaRecolorTool", trimmed.Substring(0, trimmed.Length - 1) + ",\"action\":\"status\"}");
                }
                Respond(info, json);
            } else if (k < 0.88) {
                info.Api = "MCP iroca_inspect";
                var tree = new Dictionary<string, object> {
                    ["target"] = r.NextDouble() < 0.7 ? PickTexture(r) : Pick(r, "", "FuzzAvatar", "#0"),
                    ["max_colors"] = (double)Pick(r, 0, 1, 8, 16, 99, -3),
                    ["points"] = new List<object> { new List<object> { r.NextDouble(), r.NextDouble() } },
                    ["coverage"] = r.NextDouble() < 0.3,
                };
                string req = Mutated(tree, r);
                info.Texture = tree.TryGetValue("target", out object t1) ? t1 as string ?? "" : "";
                _input = "API: IrocaInspectTool.HandleCommand(JObject)\nrequest:\n" + req + "\n";
                if (!_mcp.TryParse(req)) {
                    _rec.Observe("mcp: request is not parseable by Newtonsoft (not sent)");
                    return;
                }
                Respond(info, _mcp.Call("IrocaInspectTool", req));
            } else {
                info.Api = "MCP iroca_open";
                var tree = new Dictionary<string, object> {
                    ["target"] = Pick(r, "NoSuchObject_x", "", "FuzzAvatar", "#99999999", _f + "/missing.png"),
                };
                string req = Mutated(tree, r);
                _input = "API: IrocaOpenTool.HandleCommand(JObject)\nrequest:\n" + req + "\n";
                if (!_mcp.TryParse(req)) {
                    _rec.Observe("mcp: request is not parseable by Newtonsoft (not sent)");
                    return;
                }
                // 開けるものが当たるとウィンドウが開く(ここは失敗の経路だけ)。target が木の中で別の値に変わっていたら確かめて避ける
                if (req.Contains("Assets/") && ExistsAsAsset(Convert.ToString(tree.TryGetValue("target", out object t0) ? t0 : null, CultureInfo.InvariantCulture) ?? "")) {
                    _rec.Observe("mcp: open request names an existing asset (not sent)");
                    return;
                }
                Respond(info, _mcp.Call("IrocaOpenTool", req));
            }
        }

        private static string McpStatus(string json) {
            return FuzzJson.Parse(json) is Dictionary<string, object> d && d.TryGetValue("_mcp_status", out object s) ? s as string : null;
        }

        // 検査のために、依頼の texture・output・apply・overwrite を(読めれば)記録する。
        private void NoteRequest(CaseInfo info, string req) {
            try {
                var req2 = JsonUtility.FromJson<IrocaAutomation.RecolorRequest>(req);
                if (req2 != null) {
                    info.Texture = req2.texture ?? "";
                    info.Output = req2.output ?? "";
                    info.Apply = req2.apply ?? "";
                    info.Overwrite = req2.overwrite;
                }
            } catch (Exception) {
                // 読めない依頼は、製品が断るかを見る(記録は空のまま)
            }
        }

        // ───────────────────────── 検査 ─────────────────────────

        private void CheckResponse(long seed, CaseInfo info) {
            string resp = info.Response;
            bool mcp = info.Api.StartsWith("MCP", StringComparison.Ordinal);
            if (string.IsNullOrEmpty(resp)) {
                _rec.Finding("RESP:empty-response", seed, info.Api, ("input.txt", _input));
                return;
            }
            if (!(FuzzJson.Parse(resp) is Dictionary<string, object> d)) {
                _rec.Finding("RESP:not-json-object", seed, info.Api, ("input.txt", _input), ("response.txt", resp));
                return;
            }
            string okKey = mcp ? "success" : "ok";
            if (!d.TryGetValue(okKey, out object okObj) || !(okObj is bool ok)) {
                _rec.Finding("RESP:missing-" + okKey, seed, info.Api, ("input.txt", _input), ("response.txt", resp));
                return;
            }
            if (ok) {
                _rec.Observe(info.Api + ": ok=true");
                if (FuzzEnv.Break == "check" && seed % 7 == 0) {
                    _rec.Finding("BREAK:ok-response-flagged-on-purpose", seed, "わざと壊した検査(IROCA_FUZZ_BREAK=check): 成功の応答を発見にする",
                        ("input.txt", _input), ("response.txt", resp));
                }
            } else {
                string err = d.TryGetValue("error", out object e) ? e as string : null;
                if (string.IsNullOrWhiteSpace(err)) {
                    // MCP は error に出さず message に出すことがあるので、どちらも空のときだけ
                    string msg = d.TryGetValue("message", out object m) ? m as string : null;
                    if (string.IsNullOrWhiteSpace(msg)) {
                        _rec.Finding("RESP:failure-without-explanation", seed, info.Api, ("input.txt", _input), ("response.txt", resp));
                        return;
                    }
                    err = msg;
                }
                _rec.Observe(info.Api + ": err: " + Digest(err));
            }
        }

        private static string Digest(string s) {
            var sb = new StringBuilder();
            bool digits = false;
            foreach (char c in s.Split('\n')[0]) {
                if (char.IsDigit(c)) {
                    if (!digits) {
                        sb.Append('#');
                    }
                    digits = true;
                } else {
                    digits = false;
                    sb.Append(c);
                }
                if (sb.Length >= 70) {
                    break;
                }
            }
            return sb.ToString();
        }

        private string ResolveTextureAbs(string texture) {
            if (string.IsNullOrEmpty(texture)) {
                return null;
            }
            if (texture == _mat) {
                return TestAssets.Abs(_texA);
            }
            try {
                return AutomationOutputRules.ToProjectAbsolute(texture);
            } catch (Exception) { return null; }
        }

        private void CheckFiles(long seed, CaseInfo info, HashSet<string> beforeRoot, HashSet<string> beforeAssets, HashSet<string> beforeProject) {
            // Assets の外・プロジェクトの外へ書いていないか
            foreach (string p in _outsideWatch) {
                if (File.Exists(p)) {
                    _rec.Finding("FILES:wrote-outside-assets", seed, p, ("input.txt", _input), ("response.txt", info.Response));
                    File.Delete(p);
                }
            }
            var afterRoot = FuzzFiles.List(_rootAbs, recursive: true);
            var newInRoot = afterRoot.Where(p => !beforeRoot.Contains(p)).ToList();
            var newInAssets = FuzzFiles.List(_assetsAbs, recursive: false).Where(p => !beforeAssets.Contains(p) && !IsUnder(p, _rootAbs)).ToList();
            var newInProject = FuzzFiles.List(_projectRoot, recursive: false).Where(p => !beforeProject.Contains(p)).ToList();
            bool ok = info.Responded && ResponseOk(info);
            // 解決できなかった依頼(Responded が false = 例外)も、何も残さないはず
            if (newInAssets.Count > 0 || newInProject.Count > 0) {
                // Assets の直下・プロジェクトの直下に増えたもの(テストの置き場の外)。自動化が書くのは出力先の PNG だけで、
                // それが Assets の直下なら正当(出力先に Assets/x.png を渡した依頼。取り込みの .meta も付く)
                var stray = newInAssets.Concat(newInProject).Where(p => !IsAllowedAssetsTopOutput(p, info, ok)).ToList();
                if (stray.Count > 0) {
                    _rec.Finding("FILES:created-outside-the-test-folder", seed, string.Join("\n", stray),
                        ("input.txt", _input), ("response.txt", info.Response));
                }
            }
            if (newInRoot.Count == 0) {
                return;
            }
            var newFiles = newInRoot.Where(File.Exists).ToList();
            foreach (string meta in newFiles.Where(p => p.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))) {
                string baseName = meta.Substring(0, meta.Length - 5);
                if (!File.Exists(baseName) && !Directory.Exists(baseName)) {
                    _rec.Finding("FILES:orphan-meta-left", seed, meta, ("input.txt", _input), ("response.txt", info.Response));
                }
            }
            bool readOnlyApi = info.Api == "Inspect" || info.Api == "Open" || info.Api == "RecolorStatus"
                || info.Api == "MCP iroca_inspect" || info.Api == "MCP iroca_open";
            if (readOnlyApi) {
                _rec.Finding("FILES:read-only-api-created-files", seed, info.Api + "\n" + string.Join("\n", newInRoot),
                    ("input.txt", _input), ("response.txt", info.Response));
            } else if (!ok) {
                // 失敗した依頼(例外・ok:false)は何も残さない(中途半端な出力・.meta・一時ファイル)
                _rec.Finding("FILES:left-files-after-a-failed-request", seed, string.Join("\n", newInRoot),
                    ("input.txt", _input), ("response.txt", info.Response));
            } else if (info.Apply == "preview") {
                _rec.Finding("FILES:preview-wrote-files", seed, string.Join("\n", newInRoot),
                    ("input.txt", _input), ("response.txt", info.Response));
            }
            // 一時ファイルの名前の残り
            foreach (string p in newFiles) {
                string n = Path.GetFileName(p).ToLowerInvariant();
                if (n.EndsWith(".tmp") || n.Contains(".tmp.") || n.EndsWith(".bak") || n.Contains("~")) {
                    _rec.Finding("FILES:temp-file-left", seed, p, ("input.txt", _input), ("response.txt", info.Response));
                }
            }
        }

        private bool IsAllowedAssetsTopOutput(string path, CaseInfo info, bool ok) {
            // 出力先 Assets/fuzz_out_<id>.png (+ .meta)。成功した png 書き出しだけに限る
            string name = Path.GetFileName(path);
            string baseName = name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 5) : name;
            return ok && info.Apply != "preview" && baseName.Equals("fuzz_out_" + _outsideId + ".png", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUnder(string path, string dir) {
            string d = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }

        private bool ResponseOk(CaseInfo info) {
            if (!(FuzzJson.Parse(info.Response ?? "") is Dictionary<string, object> d)) {
                return false;
            }
            string key = info.Api.StartsWith("MCP", StringComparison.Ordinal) ? "success" : "ok";
            return d.TryGetValue(key, out object v) && v is bool b && b;
        }

        // 元のテクスチャが変わっていないか(静的 API・MCP のどれでも、頼まれたテクスチャの原本は書き潰さない)。
        private void CheckSources(long seed, CaseInfo info) {
            string requested = ResolveTextureAbs(info.Texture);
            string outputAbs = string.IsNullOrWhiteSpace(info.Output) ? null : AutomationOutputRules.ToProjectAbsolute(info.Output.Trim());
            foreach (var kv in _original.ToList()) {
                byte[] now = File.Exists(kv.Key) ? File.ReadAllBytes(kv.Key) : null;
                if (now != null && now.SequenceEqual(kv.Value)) {
                    continue;
                }
                string state = now == null ? "削除された" : "書き換わった";
                bool isRequested = requested != null && string.Equals(requested, kv.Key, StringComparison.OrdinalIgnoreCase);
                bool replacedByOutput = outputAbs != null && string.Equals(outputAbs, kv.Key, StringComparison.OrdinalIgnoreCase)
                    && info.Overwrite && info.Responded && ResponseOk(info);
                if (isRequested) {
                    _rec.Finding("SOURCE:source-texture-overwritten", seed, $"{kv.Key} が{state}(頼まれたテクスチャの原本)",
                        ("input.txt", _input), ("response.txt", info.Response));
                } else if (replacedByOutput) {
                    // 別のファイルを overwrite を付けた出力先として指した依頼は、置き換えてよい(利用者の許し)
                    _rec.Observe("another existing file replaced by an explicit overwrite output");
                } else {
                    _rec.Finding("SOURCE:other-fixture-modified", seed, $"{kv.Key} が{state}", ("input.txt", _input), ("response.txt", info.Response));
                }
                // 次の件のために戻す
                File.WriteAllBytes(kv.Key, kv.Value);
                AssetDatabase.ImportAsset(PathUtils.ToAssetsRelativeOrNull(kv.Key) ?? "", ImportAssetOptions.ForceSynchronousImport);
            }
        }

        // 1 件ごとの後始末(増えたものを消す)。検査の後で呼ぶ。
        private void CleanUp(HashSet<string> beforeRoot, HashSet<string> beforeAssets, HashSet<string> beforeProject) {
            try {
                foreach (string p in _outsideWatch) {
                    if (File.Exists(p)) {
                        File.Delete(p);
                    }
                }
                var newInRoot = FuzzFiles.List(_rootAbs, recursive: true).Where(p => !beforeRoot.Contains(p))
                    .OrderByDescending(p => p.Length).ToList();
                foreach (string p in newInRoot) {
                    if (p.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }
                    string rel = PathUtils.ToAssetsRelativeOrNull(p);
                    if (rel != null && (File.Exists(p) || Directory.Exists(p))) {
                        AssetDatabase.DeleteAsset(rel);
                    }
                    if (File.Exists(p)) {
                        File.Delete(p);
                    } else if (Directory.Exists(p)) {
                        Directory.Delete(p, true);
                    }
                }
                foreach (string p in FuzzFiles.List(_rootAbs, recursive: true).Where(p => !beforeRoot.Contains(p)).ToList()) {
                    if (File.Exists(p)) {
                        File.Delete(p);
                    } else if (Directory.Exists(p)) {
                        Directory.Delete(p, true);
                    }
                }
                foreach (string p in FuzzFiles.List(_assetsAbs, recursive: false).Where(p => !beforeAssets.Contains(p) && !IsUnder(p, _rootAbs)).ToList()
                             .Concat(FuzzFiles.List(_projectRoot, recursive: false).Where(p => !beforeProject.Contains(p)))) {
                    string rel = PathUtils.ToAssetsRelativeOrNull(p);
                    if (rel != null && !p.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) {
                        AssetDatabase.DeleteAsset(rel);
                    }
                    if (File.Exists(p)) {
                        File.Delete(p);
                    } else if (Directory.Exists(p)) {
                        Directory.Delete(p, true);
                    }
                }
            } catch (Exception ex) {
                Debug.LogWarning("[FuzzAutomation] cleanup failed: " + ex.Message);
            }
        }

        // ───────────────────────── MCP for Unity のツール(反射) ─────────────────────────

        private sealed class McpBridge {
            private readonly Assembly _asm;
            private readonly Type _jObject;
            private readonly Type _jsonConvert;

            private McpBridge(Assembly asm, Type jObject, Type jsonConvert) {
                _asm = asm;
                _jObject = jObject;
                _jsonConvert = jsonConvert;
            }

            public static McpBridge TryCreate() {
                var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Iroca.McpIntegration");
                if (asm == null) {
                    return null;
                }
                var jo = Type.GetType("Newtonsoft.Json.Linq.JObject, Newtonsoft.Json");
                var jc = Type.GetType("Newtonsoft.Json.JsonConvert, Newtonsoft.Json");
                return jo == null || jc == null ? null : new McpBridge(asm, jo, jc);
            }

            public bool TryParse(string json) {
                try {
                    Parse(json);
                    return true;
                } catch (Exception) { return false; }
            }

            private object Parse(string json) {
                try {
                    return _jObject.GetMethod("Parse", new[] { typeof(string) }).Invoke(null, new object[] { json });
                } catch (TargetInvocationException e) when (e.InnerException != null) {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
            }

            /// <summary>ツールの HandleCommand を呼ぶ(MCP for Unity と同じく Newtonsoft で JSON にして返す)。例外はそのまま投げる。</summary>
            public string Call(string toolClass, string argsJson) {
                var tool = _asm.GetType("Iroca.McpIntegration." + toolClass, throwOnError: true);
                var handle = tool.GetMethod("HandleCommand", BindingFlags.Public | BindingFlags.Static, null, new[] { _jObject }, null);
                object result;
                try {
                    result = handle.Invoke(null, new[] { Parse(argsJson) });
                } catch (TargetInvocationException e) when (e.InnerException != null) {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
                var serialize = _jsonConvert.GetMethod("SerializeObject", new[] { typeof(object) });
                return (string)serialize.Invoke(null, new[] { result });
            }
        }
    }
}
