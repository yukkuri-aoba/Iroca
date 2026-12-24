// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
//
// 公式の Unity CLI（`unity command`・`unity mcp`）のコマンドとして Iroca を公開する。パッケージ com.unity.pipeline
// （Unity 6.0 以降）が入っているときだけコンパイルされる（asmdef の versionDefines + defineConstraints による
// IROCA_PIPELINE_PRESENT ゲート）。配布パッケージ本体は com.unity.pipeline への依存ゼロを保つ。
//
// 駆動経路: `unity mcp` では 1 コマンドが 1 つのツールになり、名前は <group>_<name>（iroca_inspect・iroca_recolor・iroca_open）。
// MCP for Unity の連携（Code/McpIntegration）と同じ名前・同じ引数・同じ説明文（AutomationToolText）にして、AI とマニュアルで
// 書き方を 1 つにする。`unity command iroca recolor --texture ... --changes '[...]'` でも呼べる。
// 各コマンドは IrocaAutomation の公開静的 API を薄く包むだけで、判断は持たない。
// 色替えは終わるまで待って返す（MCP for Unity 版の action=status の問い合わせ直しは要らない）。
#if IROCA_PIPELINE_PRESENT
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Unity.Pipeline.Commands;
using UnityEditor;

namespace Iroca.PipelineIntegration {
    internal static class IrocaPipelineCommands {
        private const string Group = "iroca";

        // 色替えの途中経過を問い合わせ直す間隔（秒）。毎フレームは問い合わせない（MCP for Unity 版の問い合わせと同じ間隔）。
        private const double PollIntervalSeconds = 0.25;

        /// <summary>色替えの対象を調べる（<see cref="IrocaAutomation.Inspect(string, int, float[], bool)"/>）。</summary>
        [CliCommand(Group, "inspect", AutomationToolText.InspectDescription, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Inspect(
            CommandContext cmd,
            [CliArg("target", AutomationToolText.InspectTarget)] string target = null,
            [CliArg("max_colors", AutomationToolText.InspectMaxColors)] int? maxColors = null,
            [CliArg("points", AutomationToolText.InspectPoints)] float[][] points = null,
            [CliArg("coverage", AutomationToolText.InspectCoverage)] bool? coverage = null) {
            // [[u,v],...] を u, v の並びにする(いろかが数と範囲を確かめる。最大 32 か所)。
            List<float> flat = null;
            if (points != null) {
                flat = new List<float>();
                foreach (var pair in points) {
                    if (pair == null || pair.Length != 2) {
                        cmd.Log.Error("'points' must be an array of [u, v] pairs, like [[0.5,0.25],[0.1,0.9]].");
                        return ExitCode.InvalidUsage;
                    }
                    flat.Add(pair[0]);
                    flat.Add(pair[1]);
                }
            }
            return WriteAutomationResult(cmd, IrocaAutomation.Inspect(target, maxColors ?? 0, flat?.ToArray(), coverage ?? false),
                "inspect failed");
        }

        /// <summary>
        /// 色替え（<see cref="IrocaAutomation.Recolor"/>）。自動調整・書き出しを待つ途中経過が返ったら、フレームを返しながら
        /// <see cref="IrocaAutomation.RecolorStatus(string)"/> を問い合わせ直し、終わった結果を返す。
        /// </summary>
        [CliCommand(Group, "recolor", AutomationToolText.RecolorDescription, Effect = CommandEffect.Destructive)]
        internal static async Task<ExitCode> Recolor(
            CommandContext cmd,
            [CliArg("texture", AutomationToolText.RecolorTexture, Required = true)] string texture,
            [CliArg("changes", AutomationToolText.RecolorChanges)] PipelineChangeArgs[] changes = null,
            [CliArg("masks", AutomationToolText.RecolorMasks)] PipelineMaskArgs[] masks = null,
            [CliArg("remove", AutomationToolText.RecolorRemove)] string[] remove = null,
            [CliArg("reset", AutomationToolText.RecolorReset)] bool? reset = null,
            [CliArg("preset", AutomationToolText.RecolorPreset)] string preset = null,
            [CliArg("apply", AutomationToolText.RecolorApply)] string apply = null,
            [CliArg("avatar", AutomationToolText.RecolorAvatar)] string avatar = null,
            [CliArg("output", AutomationToolText.RecolorOutput)] string output = null,
            [CliArg("overwrite", AutomationToolText.RecolorOverwrite)] bool? overwrite = null,
            [CliArg("autoTune", AutomationToolText.RecolorAutoTune)] bool? autoTune = null,
            // 名前と型はパイプラインの決まり(timeout・double・timeoutInSeconds)。サーバーが残り時間を書き込み、尽きたら取り消す。
            // 既定は MCP for Unity 版が問い合わせをやめる時間と同じ(いろかは 1 回の依頼をその前の RequestBudgetSeconds で終える)。
            [CliArg("timeout", "Timeout in seconds (default 600). Iroca ends a call within about 540 seconds by itself.")] double timeoutInSeconds = 600) {
            string error = BuildRecolorRequest(texture, changes, masks, remove, reset, preset, apply, avatar, output, overwrite, autoTune,
                out string requestJson);
            if (error != null) {
                cmd.Log.Error(error);
                return ExitCode.InvalidUsage;
            }

            var token = cmd.CancellationToken;
            token.ThrowIfCancellationRequested();
            string json = IrocaAutomation.Recolor(requestJson);
            double nextPoll = EditorApplication.timeSinceStartup + PollIntervalSeconds;
            while (IsPending(json)) {
                await Task.Yield();
                if (token.IsCancellationRequested) {
                    // 期限切れ・Ctrl-C。待っている依頼(この呼び出しのもの)を捨て、背景の計算も止める。
                    IrocaAutomation.CancelRecolorJob();
                    token.ThrowIfCancellationRequested();
                }
                double now = EditorApplication.timeSinceStartup;
                if (now < nextPoll) {
                    continue;
                }
                nextPoll = now + PollIntervalSeconds;
                json = IrocaAutomation.RecolorStatus(requestJson);
            }
            return WriteAutomationResult(cmd, json, "recolor failed");
        }

        /// <summary>いろかのウィンドウで開く（<see cref="IrocaAutomation.Open"/>）。人が手直しする入口。</summary>
        [CliCommand(Group, "open", AutomationToolText.OpenDescription, Effect = CommandEffect.Idempotent)]
        internal static ExitCode Open(
            CommandContext cmd,
            [CliArg("target", AutomationToolText.OpenTarget, Required = true)] string target) {
            return WriteAutomationResult(cmd, IrocaAutomation.Open(target), "open failed");
        }

        /// <summary>
        /// 引数を色替えの依頼の JSON にする。省いた引数・欄は入れない(いろかの既定のまま)。形の誤りならその文言、よければ null。
        /// JsonUtility は数の欄の "NaN" を 0 と読むので、at は有限の数 2 つのときだけ通す(MCP for Unity 版と同じ断り方)。
        /// </summary>
        internal static string BuildRecolorRequest(string texture, PipelineChangeArgs[] changes, PipelineMaskArgs[] masks, string[] remove,
            bool? reset, string preset, string apply, string avatar, string output, bool? overwrite, bool? autoTune, out string requestJson) {
            requestJson = null;
            var request = new JObject { ["texture"] = texture ?? "" };
            if (changes != null) {
                var list = new JArray();
                for (int i = 0; i < changes.Length; i++) {
                    var c = changes[i];
                    if (c == null) {
                        return $"changes[{i}] must be an object like {{\"name\":\"skirt\",\"at\":[u,v],\"to\":\"#1A2B5C\"}}.";
                    }
                    if (c.At != null && !IsUvPair(c.At)) {
                        return $"changes[{i}].at must be [u, v]: two numbers within 0..1 (bottom-left origin).";
                    }
                    var entry = new JObject();
                    AddIfSet(entry, "name", c.Name);
                    if (c.At != null) {
                        entry["at"] = new JArray(c.At[0], c.At[1]);
                    }
                    AddIfSet(entry, "from", c.From);
                    AddIfSet(entry, "to", c.To);
                    list.Add(entry);
                }
                request["changes"] = list;
            }
            if (masks != null) {
                var list = new JArray();
                for (int i = 0; i < masks.Length; i++) {
                    var m = masks[i];
                    if (m == null) {
                        return $"masks[{i}] must be an object like {{\"op\":\"dont_paint\",\"at\":[u,v],\"zone\":\"skirt\"}}.";
                    }
                    if (m.At != null && !IsUvPair(m.At)) {
                        return $"masks[{i}].at must be [u, v]: two numbers within 0..1 (bottom-left origin).";
                    }
                    var entry = new JObject();
                    AddIfSet(entry, "op", m.Op);
                    if (m.At != null) {
                        entry["at"] = new JArray(m.At[0], m.At[1]);
                    }
                    AddIfSet(entry, "zone", m.Zone);
                    if (m.Common.HasValue) {
                        entry["common"] = m.Common.Value;
                    }
                    AddIfSet(entry, "by", m.By);
                    AddIfSet(entry, "size", m.Size);
                    list.Add(entry);
                }
                request["masks"] = list;
            }
            if (remove != null) {
                request["remove"] = new JArray(remove);
            }
            if (reset.HasValue) {
                request["reset"] = reset.Value;
            }
            AddIfSet(request, "preset", preset);
            AddIfSet(request, "apply", apply);
            AddIfSet(request, "avatar", avatar);
            AddIfSet(request, "output", output);
            if (overwrite.HasValue) {
                request["overwrite"] = overwrite.Value;
            }
            if (autoTune.HasValue) {
                request["autoTune"] = autoTune.Value;
            }
            requestJson = request.ToString(Newtonsoft.Json.Formatting.None);
            return null;
        }

        private static void AddIfSet(JObject o, string key, string value) {
            if (value != null) {
                o[key] = value;
            }
        }

        // 有限の数 2 つか(範囲は Iroca が確かめる)。
        private static bool IsUvPair(float[] at) {
            if (at.Length != 2) {
                return false;
            }
            foreach (float c in at) {
                if (float.IsNaN(c) || float.IsInfinity(c)) {
                    return false;
                }
            }
            return true;
        }

        private static bool IsPending(string json) {
            try {
                return JObject.Parse(json).Value<bool?>("pending") == true;
            } catch (Exception) {
                return false;
            }
        }

        /// <summary>
        /// IrocaAutomation の JSON({"ok":...,"error":...})を結果として書く。ok が true でなければ、中身(warnings など)も
        /// 結果に残したうえで error を記録し、Failed で終える(受け取られなかった前の依頼の結末・値を丸めた知らせは warnings に入る)。
        /// </summary>
        private static ExitCode WriteAutomationResult(CommandContext cmd, string json, string fallbackError) {
            JObject data;
            try {
                data = JObject.Parse(json);
            } catch (Exception) {
                cmd.Log.Error($"{fallbackError}: invalid JSON from Iroca: {json}");
                return ExitCode.Failed;
            }
            cmd.Result.Write(data);
            bool ok = data.TryGetValue("ok", out var okToken) && okToken.Type == JTokenType.Boolean && okToken.Value<bool>();
            if (ok) {
                return ExitCode.Success;
            }
            string err = data.TryGetValue("error", out var errToken) ? errToken.ToString() : null;
            if (string.IsNullOrEmpty(err)) {
                err = fallbackError;
            }
            // unity mcp は失敗したコマンドの結果を AI へ渡さず、記録したエラーの文だけを返す(CLI 1.1.0 で確かめた)。
            // warnings(受け取られなかった前の依頼の結末・値を丸めた知らせ)が失敗のときも AI に届くよう、文に足す。
            if (data["warnings"] is JArray warnings && warnings.Count > 0) {
                var lines = new List<string>();
                foreach (var w in warnings) {
                    lines.Add(w.ToString());
                }
                err += " Warnings: " + string.Join(" / ", lines);
            }
            cmd.Log.Error(err);
            return ExitCode.Failed;
        }
    }
}
#endif
