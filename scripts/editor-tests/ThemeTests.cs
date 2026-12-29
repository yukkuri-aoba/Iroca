// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウの USS が使う Unity の変数(--unity-*)が、この版の Unity にあること。無い変数は、知らせも無く透明になる
    /// (2026-12-29: 名前の合わない変数で、キーボードで動かすときの枠が見えなかった)。
    /// </summary>
    public class ThemeTests {
        // IMGUI で描く所は変数を読めないので、IrocaColors に同じ値を持つ。
        private static readonly Dictionary<string, System.Func<Color>> s_sameInImgui = new Dictionary<string, System.Func<Color>> {
            ["--unity-colors-default-background"] = () => IrocaColors.PreviewStage,
            ["--unity-colors-window-background"] = () => IrocaColors.Panel,
            ["--unity-colors-helpbox-border"] = () => IrocaColors.Line,
            ["--unity-colors-default-text"] = () => IrocaColors.Ink,
        };

        [Test]
        public void EveryUnityVariableInTheSheets_Exists_AndImguiUsesTheSameColors() {
            string package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(IrocaWindow).Assembly).assetPath;
            var names = new SortedSet<string>();
            foreach (string sheet in new[] { IrocaStyles.ThemeSheet, IrocaStyles.WindowSheet }) {
                foreach (Match m in Regex.Matches(File.ReadAllText(Path.GetFullPath(package + "/Code/UI/Uss/" + sheet)), @"var\((--unity-[\w-]+)\)")) {
                    names.Add(m.Groups[1].Value);
                }
            }
            foreach (string name in s_sameInImgui.Keys) {
                Assert.IsTrue(names.Contains(name), $"{name} をシートが使っていない。IrocaColors の対応を見直す");
            }

            using var assets = TestAssets.Create();
            string path = assets.Folder + "/probe.uss";
            var uss = new StringBuilder();
            var probes = new List<(string name, VisualElement e)>();
            foreach (string name in names) {
                string cls = "probe" + probes.Count;
                uss.Append($".{cls} {{ {(name.StartsWith("--unity-icons-") ? "background-image" : "background-color")}: var({name}); }}\n");
                var e = new VisualElement();
                e.AddToClassList(cls);
                probes.Add((name, e));
            }
            File.WriteAllText(path, uss.ToString());
            AssetDatabase.ImportAsset(path);

            var w = ScriptableObject.CreateInstance<EditorWindow>();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                LogAssert.ignoreFailingMessages = true;   // 描く先が無いことを、Unity が Console にエラーで出す
            }
            w.Show();
            try {
                var root = w.rootVisualElement;
                root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(path));
                foreach (var (_, e) in probes) {
                    root.Add(e);
                }
                var panel = root.panel;
                panel.GetType().GetMethod("ValidateLayout", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(panel, null);
                var wrong = new List<string>();
                foreach (var (name, e) in probes) {
                    if (name.StartsWith("--unity-icons-")) {
                        var image = e.resolvedStyle.backgroundImage;
                        if (image.texture == null && image.sprite == null && image.vectorImage == null) {
                            wrong.Add(name + " が無い");
                        }
                        continue;
                    }
                    Color32 color = e.resolvedStyle.backgroundColor;
                    if (color.a == 0) {
                        wrong.Add(name + " が無い");
                    } else if (s_sameInImgui.TryGetValue(name, out var imgui) && !((Color32)imgui()).Equals(color)) {
                        wrong.Add($"{name} は {color} だが、IrocaColors は {(Color32)imgui()}");
                    }
                }
                Assert.IsEmpty(wrong, string.Join("\n", wrong));
            } finally {
                w.Close();
            }
        }
    }
}
