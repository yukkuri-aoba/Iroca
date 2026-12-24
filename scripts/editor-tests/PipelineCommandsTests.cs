// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Iroca.EditorTests {
    /// <summary>
    /// 公式の Unity CLI の連携（Code/PipelineIntegration）のコマンドを、`unity command`・`unity mcp` と同じ入口
    /// （起動中のエディタの Pipeline サーバーの POST /api/exec・GET /api/commands）で呼び、応答を確かめる。
    /// 観点は MCP for Unity 版（McpToolsTests）と同じ: 一覧と schema・調べる・色替えの preview と待ち・引数の誤り・ウィンドウで開く。
    /// com.unity.pipeline が入っていない（Unity 2022.3 を含む）ホストでは連携のアセンブリ自体が無いので飛ばす。
    /// 連携のアセンブリと pipeline はコンパイル時に参照しない（無いホストでもこのテストがコンパイルできるように）。
    /// pipeline のテスト用の道具（CommandRun・PipelineTestServer）は配布されるパッケージに入っていないので、
    /// サーバーの記述子（Library/Pipeline/.unity-pipeline-port）の port と token で、HTTP を直に話す。
    /// </summary>
    public class PipelineCommandsTests {
        private const string AssemblyName = "Iroca.PipelineIntegration";
        private const string CommandsType = "Iroca.PipelineIntegration.IrocaPipelineCommands";

        private Assembly _asm;
        private TestAssets _assets;

        [SetUp]
        public void SetUp() {
            _asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == AssemblyName);
            if (_asm == null) {
                Assert.Ignore("com.unity.pipeline が入っていないホスト（Iroca.PipelineIntegration が無い）");
            }
            _assets = TestAssets.Create();
        }

        [TearDown]
        public void TearDown() {
            IrocaAutomation.CancelRecolorJob();   // 待ちのまま落ちたテストの依頼を、次のテストへ持ち越さない
            _assets?.Dispose();
        }

        // ─── 宣言（サーバーなしで見られること） ───

        [Test]
        public void Commands_AreDeclaredUnderTheMcpToolNames_WithTheirEffects() {
            var declared = Commands()
                .ToDictionary(c => (string)Prop(c.attr, "Group") + "_" + (string)Prop(c.attr, "Name"),
                    c => Prop(c.attr, "Effect").ToString());
            CollectionAssert.AreEquivalent(new[] { "iroca_inspect", "iroca_open", "iroca_recolor" }, declared.Keys,
                "unity mcp の道具名（<group>_<name>）が MCP for Unity 版と同じ");
            Assert.AreEqual("ReadOnly", declared["iroca_inspect"]);
            Assert.AreEqual("Destructive", declared["iroca_recolor"], "上書き・登録を含むので一番強いもの");
            Assert.AreEqual("Idempotent", declared["iroca_open"]);
        }

        [Test]
        public void Commands_UseTheSameDescriptionsAsTheMcpTools() {
            var byName = Commands().ToDictionary(c => (string)Prop(c.attr, "Name"), c => (string)Prop(c.attr, "Description"));
            Assert.AreEqual(AutomationToolText.InspectDescription, byName["inspect"]);
            Assert.AreEqual(AutomationToolText.RecolorDescription, byName["recolor"]);
            Assert.AreEqual(AutomationToolText.OpenDescription, byName["open"]);
        }

        [Test]
        public void Arguments_HaveTheMcpToolNames_AndAvoidTheReservedOnes() {
            var expected = new Dictionary<string, string[]> {
                ["inspect"] = new[] { "target", "max_colors", "points", "coverage" },
                ["recolor"] = new[] { "texture", "changes", "masks", "remove", "reset", "preset", "apply", "avatar", "output", "overwrite", "autoTune", "timeout" },
                ["open"] = new[] { "target" },
            };
            // executor の予約名と、unity CLI の全体・command のオプション（unity --help・unity command --help。1.1.0）。
            // timeout は CLI の --timeout がそのまま届く、パイプラインの決まった引数なので除く。
            var reserved = new[] {
                "format", "json", "fields", "verbose", "omit-nulls", "log-level", "log-format", "token",
                "no-banner", "no-header", "no-pager", "non-interactive", "quiet", "color", "no-color", "proxy", "proxy-disable",
                "log-proxy", "no-log-proxy", "project-path", "runtime", "runtime-path", "port", "pid", "instance", "detach",
                "result-only", "detail", "query", "tags", "tag", "group-by", "sort", "order", "offset", "limit", "help", "version",
            };
            foreach (var (method, attr) in Commands()) {
                string name = (string)Prop(attr, "Name");
                var args = method.GetParameters()
                    .Select(p => p.GetCustomAttributes(false).FirstOrDefault(a => a.GetType().FullName == "Unity.Pipeline.Commands.CliArgAttribute"))
                    .Where(a => a != null)
                    .Select(a => (string)Prop(a, "Name"))
                    .ToArray();
                CollectionAssert.AreEqual(expected[name], args, name + " の引数");
                CollectionAssert.IsEmpty(args.Intersect(reserved), name + " の引数が CLI のオプション名とぶつかる");
            }
        }

        // ─── サーバー経由（unity command・unity mcp と同じ入口） ───

        [UnityTest]
        public IEnumerator Listing_ShowsTheThreeCommandsWithSchemaAndHints() {
            var call = Send(HttpMethod.Get, "/api/commands?group=iroca&detail=full", null);
            yield return Wait(call);
            var listing = call.Result;
            Assert.AreEqual(200, listing.Status, listing.Body);
            var commands = (List<object>)Get(listing.Json, "commands");
            var byName = commands.Cast<Dictionary<string, object>>().ToDictionary(c => (string)c["command"]);
            CollectionAssert.AreEquivalent(new[] { "iroca inspect", "iroca open", "iroca recolor" }, byName.Keys, listing.Body);
            Assert.AreEqual(true, byName["iroca inspect"]["readOnly"], listing.Body);
            Assert.AreEqual(true, byName["iroca recolor"]["destructive"], listing.Body);
            Assert.AreEqual(true, byName["iroca open"]["idempotent"], listing.Body);
            Assert.AreEqual(false, byName["iroca open"]["readOnly"], listing.Body);
            // 構造の引数は入れ子の object の schema で出る（AI が欄を読める）。
            string recolor = ToText(byName["iroca recolor"]);
            StringAssert.Contains("\"at\"", recolor);
            StringAssert.Contains("\"zone\"", recolor);
        }

        [UnityTest]
        public IEnumerator Inspect_ListsTheScene_AndReadsATexture() {
            var scene = Exec("iroca inspect", "{}");
            yield return Wait(scene);
            Assert.AreEqual(true, Get(scene.Result.Json, "success"), scene.Result.Body);
            Assert.AreEqual(true, Get(scene.Result.Json, "result.ok"), scene.Result.Body);

            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var tex = Exec("iroca inspect", "{\"target\":\"" + src + "\",\"points\":[[0.5,0.5]]}");
            yield return Wait(tex);
            Assert.AreEqual(true, Get(tex.Result.Json, "success"), tex.Result.Body);
            Assert.AreEqual("texture", Get(tex.Result.Json, "result.kind"), tex.Result.Body);
            Assert.AreEqual("#C81E1E", Get(tex.Result.Json, "result.textures[0].colors[0].hex"), tex.Result.Body);
            Assert.AreEqual("#C81E1E", Get(tex.Result.Json, "result.textures[0].points[0].hex"), tex.Result.Body);
        }

        [UnityTest]
        public IEnumerator Inspect_BadPoints_IsInvalidUsage() {
            var call = Exec("iroca inspect", "{\"points\":[[0.5]]}");
            yield return Wait(call);
            Assert.AreEqual(false, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.AreEqual("Parameter Validation Failed", Get(call.Result.Json, "error"), call.Result.Body);
            StringAssert.Contains("'points'", (string)Get(call.Result.Json, "errorDetails") ?? "", call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Recolor_Preview_ReturnsTheResult() {
            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var call = Exec("iroca recolor", "{\"texture\":\"" + src + "\",\"apply\":\"preview\",\"autoTune\":false,"
                + "\"changes\":[{\"name\":\"red\",\"at\":[0.5,0.5],\"to\":\"#1A2B5C\"}]}");
            yield return Wait(call);
            Assert.AreEqual(true, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.AreEqual("red", Get(call.Result.Json, "result.zones[0].name"), call.Result.Body);
            Assert.AreEqual(1.0, Get(call.Result.Json, "result.changedFraction"), call.Result.Body);
            Assert.IsTrue(File.Exists((string)Get(call.Result.Json, "result.preview")), call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Recolor_AutoTune_WaitsUntilDone() {
            // 自動調整を待つ間は途中経過を返さず、終わった結果を 1 回で返す（MCP for Unity 版の action=status は要らない）。
            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var call = Exec("iroca recolor", "{\"texture\":\"" + src + "\",\"apply\":\"preview\","
                + "\"changes\":[{\"name\":\"red\",\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]}");
            yield return Wait(call);
            Assert.AreEqual(true, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.IsNull(Get(call.Result.Json, "result.pending"), call.Result.Body);
            Assert.AreEqual("conventional", Get(call.Result.Json, "result.zones[0].autoTune"), call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Recolor_Png_WaitsForTheExport() {
            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var call = Exec("iroca recolor", "{\"texture\":\"" + src + "\",\"apply\":\"png\",\"autoTune\":false,"
                + "\"changes\":[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]}");
            yield return Wait(call);
            Assert.AreEqual(true, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.IsTrue(File.Exists((string)Get(call.Result.Json, "result.output")), call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Recolor_AtThatIsNotTwoNumbers_IsInvalidUsage() {
            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var call = Exec("iroca recolor", "{\"texture\":\"" + src + "\",\"apply\":\"preview\",\"autoTune\":false,"
                + "\"changes\":[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}],\"masks\":[{\"op\":\"only\",\"at\":[0.5]}]}");
            yield return Wait(call);
            Assert.AreEqual(false, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.AreEqual("Parameter Validation Failed", Get(call.Result.Json, "error"), call.Result.Body);
            StringAssert.Contains("masks[0].at", (string)Get(call.Result.Json, "errorDetails") ?? "", call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Recolor_MisspelledField_IsRefusedBeforeRunning() {
            // パイプラインは知らない欄を断る（綴りの近い欄を添えて）。autotune:false が自動調整ありのまま通ることは無い。
            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var call = Exec("iroca recolor", "{\"texture\":\"" + src + "\",\"apply\":\"preview\",\"autotune\":false,"
                + "\"changes\":[{\"from\":\"#C81E1E\",\"to\":\"#1A2B5C\"}]}");
            yield return Wait(call);
            Assert.AreEqual(false, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.AreEqual("INVALID_COMMAND_ARGS", Get(call.Result.Json, "errorCode"), call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Recolor_FailureInIroca_FailsAndKeepsTheResult() {
            // 失敗でも、いろかの中身（warnings など）は結果に残る。
            string src = _assets.WritePng("src", Fill(16, 8, new Color32(200, 30, 30, 255)), 16, 8);
            var call = Exec("iroca recolor", "{\"texture\":\"" + src + "\",\"apply\":\"preview\",\"autoTune\":false,\"remove\":[\"no_such_zone\"]}");
            yield return Wait(call);
            Assert.AreEqual(false, Get(call.Result.Json, "success"), call.Result.Body);
            Assert.AreEqual("Command Execution Failed", Get(call.Result.Json, "error"), call.Result.Body);
            StringAssert.Contains("no enabled zones", (string)Get(call.Result.Json, "errorDetails") ?? "", call.Result.Body);
            StringAssert.Contains("no_such_zone", (string)Get(call.Result.Json, "result.warnings[0]") ?? "", call.Result.Body);
        }

        [UnityTest]
        public IEnumerator Open_UnknownTarget_Fails() {
            var call = Exec("iroca open", "{\"target\":\"NoSuchObject_IrocaTest\"}");
            yield return Wait(call);
            Assert.AreEqual(false, Get(call.Result.Json, "success"), call.Result.Body);
            StringAssert.Contains("not found:", (string)Get(call.Result.Json, "errorDetails") ?? "", call.Result.Body);
        }

        // ─── 呼び出しの道具 ───

        private IEnumerable<(MethodInfo method, object attr)> Commands() {
            var type = _asm.GetType(CommandsType, throwOnError: true);
            foreach (var m in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)) {
                var attr = m.GetCustomAttributes(false).FirstOrDefault(a => a.GetType().FullName == "Unity.Pipeline.Commands.CliCommandAttribute");
                if (attr != null) {
                    yield return (m, attr);
                }
            }
        }

        private static object Prop(object o, string name) => o.GetType().GetProperty(name).GetValue(o);

        private sealed class Reply {
            public int Status;
            public string Body;
            public object Json;
        }

        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };

        private Task<Reply> Exec(string command, string parametersJson)
            => Send(HttpMethod.Post, "/api/exec", "{\"command\":\"" + command + "\",\"parameters\":" + parametersJson + "}");

        /// <summary>
        /// 起動中のエディタの Pipeline サーバーへ送る。立ち上がり直後の取り込み中（503 の busy）は、空くまで送り直す。
        /// 主スレッドのコマンドはエディタの更新で進むので、呼んだ側は <see cref="Wait"/> でフレームを返しながら待つ。
        /// </summary>
        private static async Task<Reply> Send(HttpMethod method, string path, string body) {
            var (port, token) = ReadDescriptor();
            var deadline = DateTime.UtcNow.AddSeconds(120);
            while (true) {
                var req = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
                req.Headers.Add("Authorization", "Bearer " + token);
                if (body != null) {
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                }
                using (var res = await Http.SendAsync(req).ConfigureAwait(false)) {
                    string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if ((int)res.StatusCode == 503 && DateTime.UtcNow < deadline) {
                        await Task.Delay(500).ConfigureAwait(false);
                        continue;
                    }
                    return new Reply { Status = (int)res.StatusCode, Body = text, Json = UpdateCheck.MiniJson.Parse(text) };
                }
            }
        }

        private static (int port, string token) ReadDescriptor() {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "Pipeline", ".unity-pipeline-port"));
            Assert.IsTrue(File.Exists(path), "Pipeline サーバーの記述子が無い（サーバーが立っていない）: " + path);
            var d = (Dictionary<string, object>)UpdateCheck.MiniJson.Parse(File.ReadAllText(path));
            return (Convert.ToInt32(d["port"]), (string)d["evalToken"]);
        }

        private static IEnumerator Wait<T>(Task<T> task) {
            double deadline = EditorApplication.timeSinceStartup + 200;
            while (!task.IsCompleted) {
                Assert.Less(EditorApplication.timeSinceStartup, deadline, "Pipeline サーバーが答えない");
                yield return null;
            }
            if (task.IsFaulted) {
                throw task.Exception.GetBaseException();
            }
        }

        /// <summary>MiniJson で読んだ値の path（"result.zones[0].name" など）。無ければ null。</summary>
        private static object Get(object json, string path) {
            object cur = json;
            foreach (string part in path.Split('.')) {
                string key = part;
                int? index = null;
                int b = part.IndexOf('[');
                if (b >= 0) {
                    key = part.Substring(0, b);
                    index = int.Parse(part.Substring(b + 1, part.Length - b - 2));
                }
                if (!(cur is Dictionary<string, object> obj) || !obj.TryGetValue(key, out cur)) {
                    return null;
                }
                if (index.HasValue) {
                    if (!(cur is List<object> list) || index.Value >= list.Count) {
                        return null;
                    }
                    cur = list[index.Value];
                }
            }
            return cur;
        }

        // 読んだ値を、中身を探すための文字列にする（schema の欄の名前を探すだけ）。
        private static string ToText(object value) {
            var sb = new StringBuilder();
            void Write(object v) {
                if (v is Dictionary<string, object> d) {
                    sb.Append('{');
                    foreach (var kv in d) {
                        sb.Append('"').Append(kv.Key).Append("\":");
                        Write(kv.Value);
                        sb.Append(',');
                    }
                    sb.Append('}');
                } else if (v is List<object> l) {
                    sb.Append('[');
                    foreach (var x in l) {
                        Write(x);
                        sb.Append(',');
                    }
                    sb.Append(']');
                } else {
                    sb.Append(v);
                }
            }
            Write(value);
            return sb.ToString();
        }

        private static Color32[] Fill(int w, int h, Color32 c) => Enumerable.Repeat(c, w * h).ToArray();
    }
}
