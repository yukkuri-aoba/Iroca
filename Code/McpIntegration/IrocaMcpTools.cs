// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
//
// MCPForUnity（https://github.com/CoplayDev/unity-mcp）のカスタムツールとして Iroca を公開する。
// このアセンブリは MCPForUnity（パッケージ id com.coplaydev.unity-mcp）が導入されているときだけ
// コンパイルされる（asmdef の versionDefines + defineConstraints による IROCA_MCP_PRESENT ゲート）。
// → 配布パッケージ本体は MCPForUnity への依存ゼロを維持する。
// 0.3.0 から配布物に入れる利用者向けの機能（マニュアル「AI エージェントから使う（MCP）」）。MCPForUnity は
// カスタムツールを既定で有効にして AI に出すので、使わせたくない利用者は MCPForUnity の Tools 画面で外す。
//
// 駆動経路: AI エージェントは execute_custom_tool("iroca_recolor", {...}) のように呼ぶ。
// ツールは 3 つ（調べる・色替え・ウィンドウで開く）。各ツールは IrocaAutomation の公開静的 API を薄くラップするだけで、
// 判断は持たない（MCP の無いテストでも IrocaAutomation を直接測れるように）。
// 説明文は AI が読むので英語。文は AutomationToolText にあり、公式の Unity CLI の連携（Code/PipelineIntegration）と同じものを使う。
// MCPForUnity の型はツールの属性（McpForUnityTool・ToolParameter）だけを使い、
// 応答は McpResponses が JObject で組む。
#if IROCA_MCP_PRESENT
using Newtonsoft.Json.Linq;
using MCPForUnity.Editor.Tools;

namespace Iroca.McpIntegration {
    /// <summary>
    /// 引数の JObject を Parameters へ読む。型の合わない欄（target が配列・max_colors が文字列など）は Newtonsoft が
    /// JsonException の仲間を投げるので、MCP の外へ漏らさず、どの欄がどの型かを AI に伝える失敗にする。
    /// 捕まえるのは JsonException の仲間と、整数の桁あふれの OverflowException だけ（それ以外の不具合は捕まえない）。
    /// </summary>
    internal static class McpArgs {
        internal static bool TryRead<T>(JObject @params, string expectedFields, out T value, out string error) where T : new() {
            error = null;
            try {
                value = @params.ToObject<T>();
                if (value == null) {
                    value = new T();
                }
                return true;
            } catch (System.Exception ex) when (ex is Newtonsoft.Json.JsonException || ex is System.OverflowException) {
                // 範囲の外の整数(max_colors:1e30 など)は JsonException でなく OverflowException で来る。
                value = new T();
                string path = (ex as Newtonsoft.Json.JsonReaderException)?.Path ?? (ex as Newtonsoft.Json.JsonSerializationException)?.Path;
                error = "An argument has the wrong type"
                    + (string.IsNullOrEmpty(path) ? "" : $" ('{path}')")
                    + $". Expected: {expectedFields}. ({ex.Message})";
                return false;
            }
        }
    }

    /// <summary>
    /// 色替えの対象を調べるツール（<see cref="IrocaAutomation.Inspect"/>）。シーンのアバター一覧・
    /// オブジェクトが使うテクスチャ・テクスチャの主な色と代表点（印付きの縮小画像つき）を返す。
    /// </summary>
    [McpForUnityTool("iroca_inspect", Description = AutomationToolText.InspectDescription)]
    public static class IrocaInspectTool {
        public class Parameters {
            [ToolParameter(AutomationToolText.InspectTarget, Required = false)]
            public string target { get; set; }

            [ToolParameter(AutomationToolText.InspectMaxColors, Required = false)]
            public int? max_colors { get; set; }

            [ToolParameter(AutomationToolText.InspectPoints, Required = false)]
            public JToken points { get; set; }

            [ToolParameter(AutomationToolText.InspectCoverage, Required = false)]
            public bool? coverage { get; set; }
        }

        public static object HandleCommand(JObject @params) {
            // 知らない欄は ToObject が何も知らせずに捨てる(maxColors と書くと既定の色数のまま通る)。
            // 綴りの間違いは断り、ほかは warnings に。
            // 大文字小文字だけが違う欄は ToObject が読むので、そのまま通す。
            var unknownWarnings = new System.Collections.Generic.List<string>();
            if (@params != null) {
                var known = new System.Collections.Generic.List<string>();
                foreach (var prop in typeof(Parameters).GetProperties()) {
                    known.Add(prop.Name);
                }
                var keys = new System.Collections.Generic.List<string>();
                foreach (var pair in @params) {
                    if (!known.Exists(k => string.Equals(k, pair.Key, System.StringComparison.OrdinalIgnoreCase))) {
                        keys.Add(pair.Key);
                    }
                }
                string fieldError = AutomationRequestFields.Compare(keys, known, "", unknownWarnings);
                if (fieldError != null) {
                    return McpResponses.Error(fieldError);
                }
            }
            var p = new Parameters();
            if (@params != null && !McpArgs.TryRead(@params, "'target' (string), 'max_colors' (integer), 'points' (array of [u, v]), 'coverage' (boolean)", out p, out string typeError)) {
                return McpResponses.Error(typeError);
            }
            if (!TryReadPoints(p.points, out float[] points)) {
                return McpResponses.Error("'points' must be an array of [u, v] pairs, like [[0.5,0.25],[0.1,0.9]].");
            }
            var response = McpResponses.FromAutomationResult(
                IrocaAutomation.Inspect(p.target, p.max_colors ?? 0, points, p.coverage ?? false), "inspect failed");
            if (unknownWarnings.Count > 0 && response["data"] is JObject data) {
                if (!(data["warnings"] is JArray warnings)) {
                    warnings = new JArray();
                    data["warnings"] = warnings;
                }
                foreach (var w in unknownWarnings) {
                    warnings.Add(w);
                }
            }
            return response;
        }

        // [[u,v],...](文字列で送ってくるクライアントもある)を u, v の並びにする。
        private static bool TryReadPoints(JToken token, out float[] points) {
            points = null;
            if (token == null || token.Type == JTokenType.Null) {
                return true;
            }
            try {
                if (token.Type == JTokenType.String) {
                    token = JToken.Parse((string)token);
                }
                if (!(token is JArray list)) {
                    return false;
                }
                var flat = new System.Collections.Generic.List<float>();
                foreach (var item in list) {
                    if (!(item is JArray pair) || pair.Count != 2) {
                        return false;
                    }
                    flat.Add((float)pair[0]);
                    flat.Add((float)pair[1]);
                }
                points = flat.ToArray();
                return true;
            } catch (System.Exception) { return false; }
        }
    }

    /// <summary>
    /// 色替えのツール（<see cref="IrocaAutomation.Recolor"/>）。引数の名前は依頼 JSON の欄と同じなので、
    /// そのまま渡す（配列を文字列で送ってくるクライアントのために文字列なら配列へ読み直し、1 個のオブジェクトは配列に包む）。
    /// </summary>
    [McpForUnityTool("iroca_recolor", Description = AutomationToolText.RecolorDescription,
        RequiresPolling = true, PollAction = "status", MaxPollSeconds = 600)]
    public static class IrocaRecolorTool {
        public class Parameters {
            [ToolParameter(AutomationToolText.RecolorTexture)]
            public string texture { get; set; }

            [ToolParameter(AutomationToolText.RecolorChanges, Required = false)]
            public JToken changes { get; set; }

            [ToolParameter(AutomationToolText.RecolorMasks, Required = false)]
            public JToken masks { get; set; }

            [ToolParameter(AutomationToolText.RecolorRemove, Required = false)]
            public JToken remove { get; set; }

            [ToolParameter(AutomationToolText.RecolorReset, Required = false)]
            public bool? reset { get; set; }

            [ToolParameter(AutomationToolText.RecolorPreset, Required = false)]
            public string preset { get; set; }

            [ToolParameter(AutomationToolText.RecolorApply, Required = false)]
            public string apply { get; set; }

            [ToolParameter(AutomationToolText.RecolorAvatar, Required = false)]
            public string avatar { get; set; }

            [ToolParameter(AutomationToolText.RecolorOutput, Required = false)]
            public string output { get; set; }

            [ToolParameter(AutomationToolText.RecolorOverwrite, Required = false)]
            public bool? overwrite { get; set; }

            [ToolParameter(AutomationToolText.RecolorAutoTune, Required = false)]
            public bool? autoTune { get; set; }
        }

        // 自動調整・PNG の書き出しを待つ間の問い合わせ間隔。背面の Unity は問い合わせが来たときにしか処理が進まないことが
        // あるので短めにする。
        private const double PollIntervalSeconds = 0.25;

        public static object HandleCommand(JObject @params) {
            // サーバーは途中経過(pending)を受けると、同じ引数に action="status" を足して問い合わせ直してくる。その引数を
            // 依頼として渡し、今の依頼の問い合わせかを確かめてもらう(読み直しで消えた依頼の問い合わせが、別の依頼の結果を
            // 取らないように)。
            // (string) のキャストは、action が配列・オブジェクトで来ると例外になるので、文字列のときだけ読む。
            if (@params != null && @params["action"] is JValue actionValue && actionValue.Type == JTokenType.String
                && (string)actionValue == "status") {
                var asked = (JObject)@params.DeepClone();
                asked.Remove("action");
                string status = NormalizeRequest(asked) == null
                    ? IrocaAutomation.RecolorStatus(asked.ToString())
                    : IrocaAutomation.RecolorStatus();
                return McpResponses.FromAutomationPendingOrResult(status, PollIntervalSeconds, "recolor failed");
            }

            var request = @params != null ? (JObject)@params.DeepClone() : new JObject();
            string error = NormalizeRequest(request);
            if (error != null) {
                return McpResponses.Error(error);
            }
            return McpResponses.FromAutomationPendingOrResult(IrocaAutomation.Recolor(request.ToString()), PollIntervalSeconds, "recolor failed");
        }

        /// <summary>
        /// 依頼を Iroca の JsonUtility が読める形にそろえる。読めない形ならその文言、よければ null。
        /// JsonUtility は、配列の欄に配列でないもの(1 個のオブジェクト・数など)が来ると何も知らせずに空にし、数の欄の文字列は
        /// 数として読む("NaN" は 0)。Newtonsoft は素の NaN・Infinity を読むが、書き戻すと "NaN" の文字列になる
        /// (2022.3・6000.0 で確かめた)。そのままだと、masks を 1 個で渡すとマスク無しで成功し、at の NaN は [0, v] として
        /// 色替えしてしまうので、ここで直すか断る。
        /// </summary>
        private static string NormalizeRequest(JObject request) {
            foreach (var key in new[] { "changes", "masks", "remove" }) {
                var token = request[key];
                if (token == null || token.Type == JTokenType.Null) {
                    continue;
                }
                // 配列を JSON の文字列で送ってくるクライアントもある。
                if (token is JValue v && v.Type == JTokenType.String) {
                    try { token = JToken.Parse((string)v); } catch { return $"'{key}' must be a JSON array."; }
                }
                // 1 件だけをオブジェクトで渡されたら、配列に包む。
                if (token is JObject single) {
                    token = new JArray(single);
                }
                if (!(token is JArray list)) {
                    return $"'{key}' must be a JSON array.";
                }
                request[key] = list;
                if (key == "remove") {
                    continue;
                }
                for (int i = 0; i < list.Count; i++) {
                    if (list[i] is JObject entry && entry["at"] != null && entry["at"].Type != JTokenType.Null
                        && !IsUvPair(entry["at"])) {
                        return $"{key}[{i}].at must be [u, v]: two numbers within 0..1 (bottom-left origin).";
                    }
                }
            }
            return null;
        }

        // 有限の数 2 つの配列か(範囲は Iroca が確かめる)。
        private static bool IsUvPair(JToken at) {
            if (!(at is JArray pair) || pair.Count != 2) {
                return false;
            }
            foreach (var c in pair) {
                if (c.Type != JTokenType.Integer && c.Type != JTokenType.Float) {
                    return false;
                }
                // 桁あふれする整数は BigInteger で来て、double への変換が InvalidCastException になる。範囲の外なので false。
                double d;
                try {
                    d = c.Value<double>();
                } catch (System.Exception ex) when (ex is System.InvalidCastException || ex is System.OverflowException) {
                    return false;
                }
                if (double.IsNaN(d) || double.IsInfinity(d)) {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>いろかのウィンドウで開くツール（<see cref="IrocaAutomation.Open"/>）。人が手直しする入口。</summary>
    [McpForUnityTool("iroca_open", Description = AutomationToolText.OpenDescription)]
    public static class IrocaOpenTool {
        public class Parameters {
            [ToolParameter(AutomationToolText.OpenTarget)]
            public string target { get; set; }
        }

        public static object HandleCommand(JObject @params) {
            var p = new Parameters();
            if (@params != null && !McpArgs.TryRead(@params, "'target' (string)", out p, out string typeError)) {
                return McpResponses.Error(typeError);
            }
            return McpResponses.FromAutomationResult(IrocaAutomation.Open(p.target), "open failed");
        }
    }
}
#endif
