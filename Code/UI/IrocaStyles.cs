// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// UI Toolkit の見た目(USS。Code/UI/Uss/)を読み込んで要素に付ける。書き方の決まりは docs/ui-toolkit-migration.md の 4.2。
    ///
    /// USS はパッケージの中のアセットなので、置き場に依らない引き方をする。パッケージとして入っていれば(VPM・Packages/ への
    /// 埋め込み・開発のホストのジャンクション)、本体のアセンブリから PackageInfo でパッケージの根を引き、そこからの相対で読む。
    /// パッケージとして見つからない(Assets/ の下へ写した)ときは、ファイル名で探す。.meta は git に入れていないので、GUID では
    /// 引かない(取り込むたびに GUID が変わる)。
    /// </summary>
    internal static class IrocaStyles {
        public const string WindowSheet = "iroca-window.uss";

        // パッケージの根からの USS の置き場。
        private const string UssFolder = "Code/UI/Uss/";

        private static StyleSheet s_window;
        private static bool s_warned;

        /// <summary>
        /// ウィンドウの USS とフォントを <paramref name="root"/> に付ける(付いていれば何もしない)。見つからなければ 1 回だけ Console に出す。
        /// いろかのウィンドウ・マスク編集のウィンドウ・インスペクター(段 3)が同じ 1 枚を使う。
        /// </summary>
        public static void AddWindowSheet(VisualElement root) {
            // フォントは USS が見つからなくても付ける(OS で替わるので C# で決める)。
            IrocaFonts.ApplyTo(root);
            var sheet = Window;
            if (sheet == null) {
                if (!s_warned) {
                    s_warned = true;
                    Debug.LogWarning(Localization.StyleSheetMissing(WindowSheet));
                }
                return;
            }
            if (!root.styleSheets.Contains(sheet)) {
                root.styleSheets.Add(sheet);
            }
        }

        private static StyleSheet Window {
            get {
                // 取り込み直しでアセットが作り直されると、前のものは破棄されて null と等しくなる。
                if (s_window == null) {
                    s_window = Load(WindowSheet);
                }
                return s_window;
            }
        }

        private static StyleSheet Load(string fileName) {
            string root = PackageRoot();
            if (root != null) {
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(root + "/" + UssFolder + fileName);
                if (sheet != null) {
                    return sheet;
                }
            }
            // パッケージとして入っていない。名前で探し、ファイル名が同じものだけを使う。
            string stem = Path.GetFileNameWithoutExtension(fileName);
            foreach (string guid in AssetDatabase.FindAssets(stem + " t:StyleSheet")) {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileName(path) == fileName && path.Replace('\\', '/').Contains("/" + UssFolder)) {
                    return AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                }
            }
            return null;
        }

        private static string PackageRoot() {
            try {
                var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(IrocaStyles).Assembly);
                return info != null && !string.IsNullOrEmpty(info.assetPath) ? info.assetPath : null;
            } catch (System.Exception) {
                return null;
            }
        }
    }
}
