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
using UnityEngine;
using Debug = UnityEngine.Debug;
using Random = System.Random;

namespace Iroca.EditorTests {
    /// <summary>
    /// Unity の中でしか動かない入口のファザー(FuzzAutomationTests・FuzzPersistenceTests・FuzzPngTests。カテゴリ Fuzz)の共通部分。
    /// 普段の EditMode では回らない: 環境変数 IROCA_FUZZ_SEEDS(例 0:2000)が無ければ各テストが Ignore する。
    /// 入力はシード(<c>new System.Random(seed)</c>)だけで決まり、1 つのテストの中でシードの範囲を回す。失敗しても止めずに全部を回し、
    /// IROCA_FUZZ_OUT のフォルダへ summary.json と findings/&lt;署名&gt;/&lt;シード&gt;/ を書く。テストの合否は「発見が 0 件か」。
    /// </summary>
    internal static class FuzzEnv {
        public const string SeedsVar = "IROCA_FUZZ_SEEDS";
        public const string OutVar = "IROCA_FUZZ_OUT";
        public const string TargetsVar = "IROCA_FUZZ_TARGETS";
        public const string MaxSecondsVar = "IROCA_FUZZ_MAX_SECONDS";
        public const string BreakVar = "IROCA_FUZZ_BREAK";

        /// <summary>
        /// 回すシードの範囲 [from, to)。<c>IROCA_FUZZ_SEEDS_&lt;TARGET&gt;</c> があればそれ、無ければ <c>IROCA_FUZZ_SEEDS</c>。
        /// どれも無い・読めない・対象が <c>IROCA_FUZZ_TARGETS</c>(カンマ区切り)に無ければ false(呼ぶ側が Ignore する)。
        /// </summary>
        public static bool TryGetSeeds(string target, out long from, out long to) {
            from = to = 0;
            string targets = Environment.GetEnvironmentVariable(TargetsVar);
            if (!string.IsNullOrWhiteSpace(targets)
                && !targets.Split(',').Select(t => t.Trim()).Contains(target, StringComparer.OrdinalIgnoreCase)) {
                return false;
            }
            string v = Environment.GetEnvironmentVariable(SeedsVar + "_" + target.ToUpperInvariant());
            if (string.IsNullOrWhiteSpace(v)) {
                v = Environment.GetEnvironmentVariable(SeedsVar);
            }
            if (string.IsNullOrWhiteSpace(v)) {
                return false;
            }
            var parts = v.Split(':');
            if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out from)
                || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out to) || to <= from) {
                return false;
            }
            return true;
        }

        /// <summary>結果の置き場(<c>IROCA_FUZZ_OUT</c>。相対パスなら IROCA_REPO か作業フォルダから)。無ければ一時フォルダ。</summary>
        public static string OutDir(string target) {
            string root = Environment.GetEnvironmentVariable(OutVar);
            if (string.IsNullOrWhiteSpace(root)) {
                root = Path.Combine(Path.GetTempPath(), "iroca-fuzz-out");
            } else if (!Path.IsPathRooted(root)) {
                string repo = Environment.GetEnvironmentVariable("IROCA_REPO");
                root = Path.Combine(string.IsNullOrEmpty(repo) ? Directory.GetCurrentDirectory() : repo, root);
            }
            return Path.GetFullPath(Path.Combine(root, target));
        }

        /// <summary>入力ファイルの置き場(相対パスは IROCA_REPO から)。</summary>
        public static string ResolvePath(string p) {
            if (Path.IsPathRooted(p)) {
                return p;
            }
            string repo = Environment.GetEnvironmentVariable("IROCA_REPO");
            return Path.GetFullPath(Path.Combine(string.IsNullOrEmpty(repo) ? Directory.GetCurrentDirectory() : repo, p));
        }

        public static double MaxSeconds {
            get {
                string v = Environment.GetEnvironmentVariable(MaxSecondsVar);
                return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && s > 0 ? s : 0;
            }
        }

        /// <summary>わざと壊した検査の指定(発見の記録が働くことの確認用)。無ければ空。</summary>
        public static string Break => Environment.GetEnvironmentVariable(BreakVar) ?? "";
    }

    /// <summary>
    /// 発見の記録。署名ごとのバケット(件数・最初の 5 シード)と、同じ署名の最初の 5 件の入力・応答・スタック。
    /// 署名は「例外の型 + スタックの最初の Iroca. フレームのメソッド名」か「検査の ID」。
    /// </summary>
    internal sealed class FuzzRecorder {
        private const int KeepPerSignature = 5;

        private sealed class Bucket {
            public string Signature;
            public long Count;
            public readonly List<long> Seeds = new List<long>();
            public string FirstDetail = "";
        }

        private readonly string _target;
        private readonly string _outDir;
        private readonly Dictionary<string, Bucket> _buckets = new Dictionary<string, Bucket>();
        private readonly Dictionary<string, long> _observations = new Dictionary<string, long>();
        private readonly Dictionary<string, string> _info = new Dictionary<string, string>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public long Total;
        public long Findings;

        public FuzzRecorder(string target) {
            _target = target;
            _outDir = FuzzEnv.OutDir(target);
            if (Directory.Exists(_outDir)) {
                Directory.Delete(_outDir, true);
            }
            Directory.CreateDirectory(_outDir);
        }

        public double ElapsedSeconds => _clock.Elapsed.TotalSeconds;

        public void Info(string key, string value) => _info[key] = value;

        /// <summary>検査の対象にならなかった・どちらとも言えないもの(件数だけ数える。発見ではない)。</summary>
        public void Observe(string key) {
            if (key.Length > 160) {
                key = key.Substring(0, 160);
            }
            if (!_observations.ContainsKey(key) && _observations.Count >= 400) {
                key = "(other observations)";
            }
            _observations.TryGetValue(key, out long n);
            _observations[key] = n + 1;
        }

        /// <summary>
        /// 発見を記録する。<paramref name="files"/> は (ファイル名, 中身) の並びで、同じ署名の最初の 5 件だけ
        /// <c>findings/&lt;署名&gt;/&lt;シード&gt;/</c> に書く。
        /// </summary>
        public void Finding(string signature, long seed, string detail, params (string name, object content)[] files) {
            Findings++;
            if (!_buckets.TryGetValue(signature, out var b)) {
                b = new Bucket { Signature = signature, FirstDetail = detail ?? "" };
                _buckets[signature] = b;
            }
            b.Count++;
            if (b.Seeds.Count >= KeepPerSignature) {
                return;
            }
            b.Seeds.Add(seed);
            string dir = Path.Combine(_outDir, "findings", Sanitize(signature), seed.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "detail.txt"), detail ?? "", new UTF8Encoding(false));
            foreach (var (name, content) in files) {
                if (content is byte[] bytes) {
                    File.WriteAllBytes(Path.Combine(dir, name), bytes);
                } else if (content is string text0) {
                    // 巨大な入力(長い文字列)も残す(再現に要る)が、1 件 2MB まで
                    string text = text0.Length > 2_000_000 ? text0.Substring(0, 2_000_000) + "\n...(truncated)" : text0;
                    File.WriteAllText(Path.Combine(dir, name), text, new UTF8Encoding(false));
                }
            }
        }

        public void WriteSummary(bool stoppedEarly = false) {
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"target\": ").Append(Q(_target)).Append(",\n");
            sb.Append("  \"total\": ").Append(Total).Append(",\n");
            sb.Append("  \"findings\": ").Append(Findings).Append(",\n");
            sb.Append("  \"stopped_early\": ").Append(stoppedEarly ? "true" : "false").Append(",\n");
            sb.Append("  \"elapsed_seconds\": ").Append(ElapsedSeconds.ToString("F1", CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"ms_per_case\": ").Append(Total > 0 ? (ElapsedSeconds * 1000 / Total).ToString("F1", CultureInfo.InvariantCulture) : "0").Append(",\n");
            sb.Append("  \"info\": {");
            sb.Append(string.Join(", ", _info.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => Q(k.Key) + ": " + Q(k.Value))));
            sb.Append("},\n");
            sb.Append("  \"buckets\": [");
            bool first = true;
            foreach (var b in _buckets.Values.OrderByDescending(x => x.Count).ThenBy(x => x.Signature, StringComparer.Ordinal)) {
                sb.Append(first ? "\n" : ",\n");
                first = false;
                sb.Append("    {\"signature\": ").Append(Q(b.Signature)).Append(", \"count\": ").Append(b.Count)
                    .Append(", \"first_seeds\": [").Append(string.Join(", ", b.Seeds)).Append("], \"first_detail\": ")
                    .Append(Q(b.FirstDetail.Length > 600 ? b.FirstDetail.Substring(0, 600) : b.FirstDetail)).Append("}");
            }
            sb.Append(first ? "],\n" : "\n  ],\n");
            sb.Append("  \"observations\": {");
            sb.Append(string.Join(", ", _observations.OrderByDescending(o => o.Value).ThenBy(o => o.Key, StringComparer.Ordinal)
                .Select(o => Q(o.Key) + ": " + o.Value)));
            sb.Append("}\n}\n");
            File.WriteAllText(Path.Combine(_outDir, "summary.json"), sb.ToString(), new UTF8Encoding(false));
        }

        private static string Sanitize(string s) {
            var sb = new StringBuilder();
            foreach (char c in s) {
                sb.Append(char.IsLetterOrDigit(c) && c < 128 || c == '.' || c == '-' || c == '_' ? c : '_');
            }
            string r = sb.ToString();
            return r.Length > 100 ? r.Substring(0, 100) : r;
        }

        private static string Q(string s) => FuzzJson.Quote(s);
    }

    /// <summary>例外の署名(型 + 最初の Iroca. のフレームのメソッド)。</summary>
    internal static class FuzzSig {
        public static Exception Unwrap(Exception ex) {
            while (ex is TargetInvocationException tie && tie.InnerException != null) {
                ex = tie.InnerException;
            }
            return ex;
        }

        public static string Of(Exception ex, string prefix = "EXC") {
            ex = Unwrap(ex);
            string frame = "(no Iroca frame)";
            try {
                foreach (var f in new StackTrace(ex, false).GetFrames() ?? new StackFrame[0]) {
                    var m = f.GetMethod();
                    var t = m?.DeclaringType;
                    string full = t?.FullName ?? "";
                    if (full.StartsWith("Iroca.", StringComparison.Ordinal) && !full.StartsWith("Iroca.EditorTests", StringComparison.Ordinal)) {
                        // ローカル関数・ラムダは外側の型名と <...> を含む名前になるので、そのまま使う
                        frame = (t.DeclaringType != null ? t.DeclaringType.Name + "." : "") + t.Name + "." + m.Name;
                        break;
                    }
                }
            } catch (Exception) { /* 署名が取れなくても記録は続ける */ }
            return prefix + ":" + ex.GetType().Name + "@" + frame;
        }

        public static string Describe(Exception ex) => Unwrap(ex).ToString();
    }

    /// <summary>
    /// Debug.LogError・LogException を集める(LogAssert の失敗扱いは外す)。LogException(= Unity が捕まえた未処理の例外)と、
    /// 製品が想定外の例外を知らせる LogError(IrocaLog.Unexpected)は発見にし、ほかの LogError は製品が失敗を知らせる決まりの
    /// 所もあるので観察として数える。
    /// </summary>
    internal sealed class FuzzLogCapture : IDisposable {
        private readonly FuzzRecorder _rec;
        private readonly bool _savedIgnore;
        private readonly object _lock = new object();
        public long CurrentSeed;
        public Func<string> CurrentInput;

        public FuzzLogCapture(FuzzRecorder rec) {
            _rec = rec;
            _savedIgnore = UnityEngine.TestTools.LogAssert.ignoreFailingMessages;
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceivedThreaded += OnLog;
        }

        private void OnLog(string condition, string stackTrace, LogType type) {
            if (type != LogType.Exception && type != LogType.Error) {
                return;
            }
            lock (_lock) {
                string[] lines = (condition ?? "").Split('\n');
                string head = lines[0];
                string exceptionType = head.Split(':')[0];
                string frames = stackTrace;
                // IrocaLog.Unexpected は 1 行目が決まった文で、2 行目から例外の全文(型・文・呼び出し元)が続く。
                bool unexpected = type == LogType.Error && lines.Length > 1
                    && head.TrimEnd('\r') == "[Iroca] " + LogText.Unexpected;
                if (unexpected) {
                    head = lines[1].TrimEnd('\r');
                    exceptionType = head.Split(':')[0];
                    exceptionType = exceptionType.Substring(exceptionType.LastIndexOf('.') + 1);   // LogException と同じ短い型名
                    frames = condition;
                }
                if (type == LogType.Exception || unexpected) {
                    string sig = "LOG-EXCEPTION:" + Normalize(exceptionType) + "@" + FirstIrocaFrame(frames);
                    string input = null;
                    try { input = CurrentInput?.Invoke(); } catch (Exception) { /* 入力が取れなくても記録する */ }
                    _rec.Finding(sig, CurrentSeed, head, ("log.txt", condition + "\n" + stackTrace), ("input.txt", input));
                } else {
                    _rec.Observe("LogError: " + Normalize(head));
                }
            }
        }

        private static string FirstIrocaFrame(string stack) {
            foreach (var line in (stack ?? "").Split('\n')) {
                string l = line.Trim();
                if (l.StartsWith("at ", StringComparison.Ordinal)) {
                    l = l.Substring(3);   // 例外の全文の呼び出し元の行
                }
                if (l.StartsWith("Iroca.", StringComparison.Ordinal) && !l.StartsWith("Iroca.EditorTests", StringComparison.Ordinal)) {
                    int p = l.IndexOf('(');
                    return p > 0 ? l.Substring(0, p) : l;
                }
            }
            return "(no Iroca frame)";
        }

        // 数字・パス・GUID を畳んで、同じ種類の文言を 1 つにまとめる
        private static string Normalize(string s) {
            var sb = new StringBuilder();
            bool inDigits = false;
            foreach (char c in s) {
                if (char.IsDigit(c)) {
                    if (!inDigits) {
                        sb.Append('#');
                    }
                    inDigits = true;
                } else {
                    inDigits = false;
                    sb.Append(c);
                }
            }
            string r = sb.ToString();
            return r.Length > 120 ? r.Substring(0, 120) : r;
        }

        public void Dispose() {
            Application.logMessageReceivedThreaded -= OnLog;
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = _savedIgnore;
        }
    }

    /// <summary>JSON の生の字句(NaN・Infinity・桁あふれの数など、そのまま書き出す)。</summary>
    internal sealed class FuzzRaw {
        public readonly string Text;
        public FuzzRaw(string text) { Text = text; }
    }

    /// <summary>
    /// JSON の木(オブジェクト = Dictionary、配列 = List、文字列・double・bool・null・<see cref="FuzzRaw"/>)の書き出しと変異。
    /// 木は製品の最小の JSON 読み(<c>UpdateCheck.MiniJson</c>)で作るので、実際の保存形式・依頼の形から変異できる。
    /// </summary>
    internal static class FuzzJson {
        public static object Parse(string json) => UpdateCheck.MiniJson.Parse(json);

        public static string Quote(string s) {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (c == '"') {
                    sb.Append("\\\"");
                } else if (c == '\\') {
                    sb.Append("\\\\");
                } else if (c < 0x20) {
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                } else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) {
                    sb.Append(c).Append(s[++i]);
                } else if (char.IsSurrogate(c)) {
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                } else {
                    sb.Append(c);
                }
            }
            return sb.Append('"').ToString();
        }

        public static string Write(object v) {
            var sb = new StringBuilder();
            Write(sb, v);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v) {
            switch (v) {
                case null: sb.Append("null"); break;
                case string s: sb.Append(Quote(s)); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case double d:
                    if (double.IsNaN(d)) {
                        sb.Append("NaN");
                    } else if (double.IsInfinity(d)) {
                        sb.Append(d > 0 ? "Infinity" : "-Infinity");
                    } else if (d == Math.Floor(d) && Math.Abs(d) < 1e15) {
                        sb.Append(((long)d).ToString(CultureInfo.InvariantCulture));
                    } else {
                        sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                    }
                    break;
                case FuzzRaw r: sb.Append(r.Text); break;
                case Dictionary<string, object> o:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in o) {
                        if (!first) {
                            sb.Append(',');
                        }
                        first = false;
                        sb.Append(Quote(kv.Key)).Append(':');
                        Write(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
                case List<object> a:
                    sb.Append('[');
                    for (int i = 0; i < a.Count; i++) {
                        if (i > 0) {
                            sb.Append(',');
                        }
                        Write(sb, a[i]);
                    }
                    sb.Append(']');
                    break;
                default: sb.Append(Quote(v.ToString())); break;
            }
        }

        public static object Clone(object v) {
            switch (v) {
                case Dictionary<string, object> o:
                    var d = new Dictionary<string, object>();
                    foreach (var kv in o) {
                        d[kv.Key] = Clone(kv.Value);
                    }
                    return d;
                case List<object> a:
                    return a.Select(Clone).ToList();
                default: return v;
            }
        }

        // 木の中の位置(コンテナ + キー or 添字)。
        private struct Slot {
            public object Container;
            public string Key;
            public int Index;
            public object Get() => Container is Dictionary<string, object> d ? d[Key] : ((List<object>)Container)[Index];
            public void Set(object v) {
                if (Container is Dictionary<string, object> d) {
                    d[Key] = v;
                } else {
                    ((List<object>)Container)[Index] = v;
                }
            }
        }

        private static void Collect(object node, List<Slot> slots, int budget) {
            if (slots.Count >= budget) {
                return;
            }
            if (node is Dictionary<string, object> o) {
                foreach (var kv in o.ToList()) {
                    slots.Add(new Slot { Container = o, Key = kv.Key });
                    Collect(kv.Value, slots, budget);
                }
            } else if (node is List<object> a) {
                // 長い配列は先頭の数個と、ランダムな位置の数個だけ候補にする(候補が配列で埋まらないように)
                int n = Math.Min(a.Count, 6);
                for (int i = 0; i < n; i++) {
                    slots.Add(new Slot { Container = a, Index = i });
                    Collect(a[i], slots, budget);
                }
            }
        }

        public static readonly string[] NastyStrings = {
            "", " ", "x", "#", "#GGGGGG", "#12", "#1A2B5C80", "#1A2B5C", "navy", "red", "NaN", "null", "true", "[1,2]", "{}", "[]",
            "../a.png", "..\\a.png", "Assets/../x.png", "Assets/", "Assets", "/", "\\", "C:\\Windows\\win.ini", "\\\\server\\share\\x.png",
            "Assets/a\0b.png", "ou:t.png", "a*b?.png", "CON", "Assets/CON.png", "Assets/x.png ", "Assets/ x.png", "Assets/.png",
            "Assets/x.PNG", "Assets/x.png.meta", "Assets/x.cs", "Packages/manifest.json", "ProjectSettings/ProjectSettings.asset",
            "\u0000", "\uD800", "\uFFFF", "\u202E", "😀😀😀", "日本語", "\n\r\t", "%s%d{0}", "<script>", "' OR 1=1 --",
        };

        public static object Nasty(Random r) {
            switch (r.Next(0, 28)) {
                case 0: return null;
                case 1: return true;
                case 2: return false;
                case 3: return 0.0;
                case 4: return -1.0;
                case 5: return 1.0;
                case 6: return 2.0;
                case 7: return 0.5;
                case 8: return 1e9;
                case 9: return -1e9;
                case 10: return 4294967296.0;
                case 11: return 1e38;
                case 12: return new FuzzRaw("NaN");
                case 13: return new FuzzRaw("Infinity");
                case 14: return new FuzzRaw("-Infinity");
                case 15: return new FuzzRaw("1e999");
                case 16: return new FuzzRaw("1e-999");
                case 17: return new FuzzRaw("-0");
                case 18: return new FuzzRaw("99999999999999999999999999");
                case 19: return new List<object>();
                case 20: return new Dictionary<string, object>();
                case 21: return new List<object> { 1.0, 2.0, 3.0 };
                case 22: return new List<object> { new List<object>() };
                case 23: return new List<object> { 0.5, 0.5 };
                case 24: return new string('a', r.Next(1000, 40000));
                case 25: return new string('\u3042', r.Next(100, 5000));
                default: return NastyStrings[r.Next(NastyStrings.Length)];
            }
        }

        /// <summary>木を 1 か所変異させる。root 自体は置き換えない。何か変えたら true。</summary>
        public static bool MutateOnce(object root, Random r, int arrayCap = 1500) {
            var slots = new List<Slot>();
            Collect(root, slots, 400);
            if (slots.Count == 0) {
                return false;
            }
            var slot = slots[r.Next(slots.Count)];
            object cur = slot.Get();
            int op = r.Next(100);
            if (op < 28) {
                slot.Set(Nasty(r));
            } else if (op < 40) {
                if (slot.Container is Dictionary<string, object> d) {
                    d.Remove(slot.Key);
                } else {
                    ((List<object>)slot.Container).RemoveAt(slot.Index);
                }
            } else if (op < 48) {
                // 型を入れ替える
                if (cur is double dv) {
                    slot.Set(dv.ToString("R", CultureInfo.InvariantCulture));
                } else if (cur is string sv) {
                    slot.Set(double.TryParse(sv, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? (object)p : 1.0);
                } else if (cur is List<object> lv) {
                    var o = new Dictionary<string, object>();
                    for (int i = 0; i < lv.Count; i++) {
                        o["k" + i] = lv[i];
                    }
                    slot.Set(o);
                } else if (cur is Dictionary<string, object> ov) {
                    slot.Set(ov.Values.ToList());
                } else if (cur is bool bv) {
                    slot.Set(bv ? 1.0 : 0.0);
                } else {
                    slot.Set(new List<object> { cur });
                }
            } else if (op < 58) {
                // 配列を大きくする(巨大な配列・重複)
                if (cur is List<object> list && list.Count > 0) {
                    int n = r.Next(20, arrayCap);
                    object first = list[0];
                    for (int i = 0; i < n; i++) {
                        list.Add(Clone(first));
                    }
                } else if (cur is List<object> empty) {
                    int n = r.Next(20, arrayCap);
                    for (int i = 0; i < n; i++) {
                        empty.Add(r.NextDouble());
                    }
                } else if (cur is string str && str.Length > 0) {
                    slot.Set(string.Concat(Enumerable.Repeat(str, r.Next(50, 3000))));
                } else {
                    slot.Set(Nasty(r));
                }
            } else if (op < 66) {
                // 知らない欄・綴り違いの欄を足す(オブジェクトのとき)
                var target = cur as Dictionary<string, object> ?? slot.Container as Dictionary<string, object>;
                if (target != null) {
                    string[] names = { "autotune", "Apply", "auto_tune", "texture ", "TEXTURE", "unknown", "$schema", "__proto__", "", "changes" };
                    target[names[r.Next(names.Length)]] = Nasty(r);
                } else {
                    slot.Set(Nasty(r));
                }
            } else if (op < 78) {
                if (cur is double dv) {
                    double[] pool = { -dv, dv * 1e6, dv + 1, -1, 2, 1e9, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 0, 1, 0.5, 255, 65536, 2147483648.0 };
                    slot.Set(pool[r.Next(pool.Length)]);
                } else {
                    slot.Set(Nasty(r));
                }
            } else if (op < 90) {
                if (cur is string sv) {
                    switch (r.Next(6)) {
                        case 0: slot.Set(sv.Substring(0, r.Next(sv.Length + 1))); break;
                        case 1: slot.Set(sv + "\0"); break;
                        case 2: slot.Set("../" + sv); break;
                        case 3: slot.Set("Assets/../" + sv); break;
                        case 4: slot.Set(sv.Length > 0 ? sv.Remove(r.Next(sv.Length), 1) : "x"); break;
                        default: slot.Set(sv + new string('x', r.Next(100, 6000))); break;
                    }
                } else {
                    slot.Set(Nasty(r));
                }
            } else if (op < 95) {
                // ほかの場所の部分木をここへ写す(構造の取り違え)
                var other = slots[r.Next(slots.Count)];
                slot.Set(Clone(other.Get()));
            } else {
                slot.Set(null);
            }
            return true;
        }

        /// <summary>文字列の JSON を、文字の単位で壊す(切り詰め・1 文字の削除・紛れ込み・BOM・空)。</summary>
        public static string MutateText(string text, Random r) {
            switch (r.Next(8)) {
                case 0: return text.Substring(0, r.Next(text.Length + 1));
                case 1: return text.Length > 0 ? text.Remove(r.Next(text.Length), 1) : text;
                case 2: {
                    const string junk = "{}[]\",:\\\0 nulltrue";
                    return text.Insert(r.Next(text.Length + 1), junk[r.Next(junk.Length)].ToString());
                }
                case 3: return "\uFEFF" + text;
                case 4: return "";
                case 5: return text + text;
                case 6: return text.Length > 1 ? text.Substring(r.Next(text.Length)) : text;
                default: return text.Replace("\"", "'");
            }
        }
    }

    /// <summary>ファイルの一覧・ハッシュ。</summary>
    internal static class FuzzFiles {
        public static HashSet<string> List(string dir, bool recursive) {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(dir)) {
                return set;
            }
            var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            foreach (var f in Directory.GetFileSystemEntries(dir, "*", opt)) {
                set.Add(Path.GetFullPath(f));
            }
            return set;
        }

        public static string Sha(byte[] bytes) {
            using (var sha = System.Security.Cryptography.SHA1.Create()) {
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
            }
        }
    }
}
