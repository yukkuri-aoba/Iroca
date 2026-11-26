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
// ツールは 3 つ（調べる・色替え・窓で開く）。各ツールは IrocaAutomation の公開静的 API を薄くラップするだけで、
// 判断は持たない（MCP の無いテストでも IrocaAutomation を直接測れるように）。
// 説明文は AI が読むので英語。MCPForUnity の型はツールの印（McpForUnityTool・ToolParameter）だけを使い、
// 応答は McpResponses が JObject で組む。
#if IROCA_MCP_PRESENT
using Newtonsoft.Json.Linq;
using MCPForUnity.Editor.Tools;

namespace Iroca.McpIntegration {
    /// <summary>
    /// 色替えの対象を調べるツール（<see cref="IrocaAutomation.Inspect"/>）。シーンのアバター一覧・
    /// オブジェクトが使うテクスチャ・テクスチャの主な色と代表点（印付きの縮小画像つき）を返す。
    /// </summary>
    [McpForUnityTool("iroca_inspect", Description =
        "Iroca (avatar texture recolor tool), step 1: find what to recolor. No target: lists the scene's avatars (root objects "
        + "with renderers). A scene object ('Avatar/Body', a unique name or '#instanceID'): lists the main textures under it with "
        + "their materials and Iroca recipes. A texture, material or recipe asset path: returns its main colors (hex, coverage), a click "
        + "position 'uv' (bottom-left origin) inside each, 'thumbnail' (a PNG with a ring at each uv), the current zones and masks, and "
        + "the meshes that use it. Open the thumbnail, then pass the uv of the part to change as 'at' to iroca_recolor. Every result also "
        + "reports whether NDMF and the AI can be used, and the preset names. To check a result, pass 'points' ([[u,v],...]): for each spot it "
        + "returns the color before and after, the zone painting it, each zone's selection strength and masks, and its mesh and UV island. "
        + "'points' or coverage=true runs the recolor once, which takes a moment on a large texture. 'outdatedRecipes' lists recipes made "
        + "with an earlier Iroca whose result can look different in this version (recoloring and registering again marks them current).")]
    public static class IrocaInspectTool {
        public class Parameters {
            [ToolParameter("Scene object path/name/'#instanceID', or a texture/material asset path (Assets/...). Omit to list the scene.", Required = false)]
            public string target { get; set; }

            [ToolParameter("Maximum number of main colors to return for a texture (1-16, default 8).", Required = false)]
            public int? max_colors { get; set; }

            [ToolParameter("Spots to examine on a texture: [[u,v],...] (bottom-left origin, up to 32).", Required = false)]
            public JToken points { get; set; }

            [ToolParameter("true = also return each zone's approximate share of the opaque pixels ('approxCoverage').", Required = false)]
            public bool? coverage { get; set; }
        }

        public static object HandleCommand(JObject @params) {
            // 知らない欄は ToObject が黙って捨てる(maxColors と書くと既定の色数のまま通る)。綴りの間違いは断り、ほかは warnings に。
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
            var p = @params != null ? @params.ToObject<Parameters>() : new Parameters();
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
    [McpForUnityTool("iroca_recolor", Description =
        "Iroca step 2: recolor parts of a texture like the Iroca window does. Each 'changes' entry becomes one zone "
        + "{name, at:[u,v] or from:'#RRGGBB', to:'#RRGGBB'} and changes every pixel of that color (with its shading), not only "
        + "the clicked spot; send the same name to redo a zone. Existing zones are kept unless reset=true. To limit a zone like the "
        + "window's right-click menu, add 'masks': {op:'dont_paint' (keep this part unpainted), 'only' (paint only this part), 'paint' "
        + "(also paint this part), at:[u,v], zone:name} applies to the part the AI finds at that spot; "
        + "by:'island' uses the mesh's UV island instead, and size:'fine'/'coarse' picks a smaller or larger AI part. "
        + "op:'clear' removes the mask at that spot exactly as the operation that put it there painted it (no AI; "
        + "by:'ai'/'island' clears only inside that part instead). Masks are applied "
        + "after 'changes' and before auto-tune. apply='avatar' "
        + "(default) registers it on the avatar non-destructively (shows in the Scene view, applied at upload; needs NDMF, not in "
        + "Play mode; this tool cannot unregister it: to take it back, the user presses Ctrl+Z or removes the recipe from the "
        + "Iroca Recolor component, while 'remove'/'reset' only change the zones); 'png' writes a PNG under Assets/ (an existing file is replaced only with overwrite=true); "
        + "'preview' saves nothing. New zones are auto-tuned (uses the AI; the first run on a texture can take a minute). Open the "
        + "returned 'preview' image (left=before, middle=after, right=changed pixels in magenta) to check. Call it one at a time: "
        + "a call made while another is running is refused.",
        RequiresPolling = true, PollAction = "status", MaxPollSeconds = 600)]
    public static class IrocaRecolorTool {
        public class Parameters {
            [ToolParameter("Texture or material asset path (Assets/...).")]
            public string texture { get; set; }

            [ToolParameter("[{\"name\":\"skirt\",\"at\":[u,v],\"to\":\"#1A2B5C\"}]. 'from':'#RRGGBB' instead of 'at' picks by color. Unity color names like \"navy\" also work.", Required = false)]
            public JToken changes { get; set; }

            [ToolParameter("[{\"op\":\"dont_paint\",\"at\":[u,v],\"zone\":\"skirt\"}]. op: dont_paint, only, paint or clear. zone can be omitted if there is one zone; common:true targets all zones (dont_paint, clear). by: ai (default), island, other_meshes (dont_paint only) or mask (clear only, its default: what the earlier operation painted there, no AI). size (ai): auto, fine or coarse.", Required = false)]
            public JToken masks { get; set; }

            [ToolParameter("Zone names to remove.", Required = false)]
            public JToken remove { get; set; }

            [ToolParameter("true = discard the existing zones and masks first.", Required = false)]
            public bool? reset { get; set; }

            [ToolParameter("Start from this Iroca preset (file path, name or JSON) instead of the existing zones.", Required = false)]
            public string preset { get; set; }

            [ToolParameter("'avatar' (default): register on the avatar (needs NDMF; not in Play mode); 'png': write a PNG; 'preview': save nothing.", Required = false)]
            public string apply { get; set; }

            [ToolParameter("Scene object to register on (default: the one that uses the texture).", Required = false)]
            public string avatar { get; set; }

            [ToolParameter("PNG path under Assets/ for apply='png' (default: <texture>_recolored.png next to it).", Required = false)]
            public string output { get; set; }

            [ToolParameter("true = replace an existing file at the PNG path (default: refuse). Ask the user first.", Required = false)]
            public bool? overwrite { get; set; }

            [ToolParameter("false = skip auto-tune (default true).", Required = false)]
            public bool? autoTune { get; set; }
        }

        // 自動調整・PNG の書き出しを待つ間の問い合わせ間隔。背面の Unity は問い合わせが来たときにしか処理が進まないことが
        // あるので短めにする。
        private const double PollIntervalSeconds = 0.25;

        public static object HandleCommand(JObject @params) {
            // サーバーは途中経過(pending)を受けると、同じ引数に action="status" を足して問い合わせ直してくる。その引数を
            // 依頼として渡し、今の依頼の問い合わせかを確かめてもらう(読み直しで消えた依頼の問い合わせが、別の依頼の結果を
            // 取らないように)。
            if (@params != null && (string)@params["action"] == "status") {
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
        /// JsonUtility は、配列の欄に配列でないもの(1 個のオブジェクト・数など)が来ると黙って空にし、数の欄の文字列は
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
                double d = c.Value<double>();
                if (double.IsNaN(d) || double.IsInfinity(d)) {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>いろかの窓で開くツール（<see cref="IrocaAutomation.Open"/>）。人が手直しする入口。</summary>
    [McpForUnityTool("iroca_open", Description =
        "Iroca step 3 (optional): open a texture in the Iroca window so the user can fine-tune it by hand. "
        + "Target: a recipe, texture or material asset path, or a scene object that has one Iroca recipe.")]
    public static class IrocaOpenTool {
        public class Parameters {
            [ToolParameter("Recipe/texture/material asset path, or a scene object with an Iroca recipe.")]
            public string target { get; set; }
        }

        public static object HandleCommand(JObject @params) {
            var p = @params != null ? @params.ToObject<Parameters>() : new Parameters();
            return McpResponses.FromAutomationResult(IrocaAutomation.Open(p.target), "open failed");
        }
    }
}
#endif
