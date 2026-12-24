// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウの殻(UI Toolkit)のツリーを組み、ウィンドウの状態が要素へ写ること(docs/ui-toolkit-migration.md の段 2)。
    /// ウィンドウは表示せず、CreateGUI を直に呼んでツリーだけを作る(UI Test Framework は使わない)。見るのは、要素が組まれていることと、
    /// 状態(開いているテクスチャ・書き出しの設定・テクスチャの有無で変わる表示)が写ることだけで、見た目は撮影の比較で見る。
    /// </summary>
    public class WindowShellTreeTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            string tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            _guid = AssetDatabase.AssetPathToGUID(tex);
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            typeof(IrocaWindow).GetMethod("CreateGUI", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_win, null);
        }

        [TearDown]
        public void TearDown() {
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, _guid + "*")) {
                    File.Delete(f);
                }
            }
            _assets.Dispose();
        }

        private T Q<T>(string name) where T : VisualElement {
            var e = _win.rootVisualElement.Q<T>(name);
            Assert.IsNotNull(e, $"要素 {name} が組まれていない");
            return e;
        }

        private static bool Shown(VisualElement e) => e.resolvedStyle.display != DisplayStyle.None
            && e.style.display != DisplayStyle.None;

        [Test]
        public void TreeIsBuiltAndStateIsCopied() {
            // 欄が組まれている。
            Q<Toolbar>("iroca-toolbar");
            Q<VisualElement>("iroca-top");
            Q<VisualElement>("iroca-export");
            Q<ScrollView>("iroca-settings");

            // 開いているテクスチャがテクスチャ欄に写り、テクスチャを開く前の案内は出ていない。
            Assert.AreSame(_win.SourceTexture, Q<ObjectField>("iroca-texture-field").value);
            Assert.IsFalse(Shown(Q<VisualElement>("iroca-empty")), "テクスチャを開いているのに、開く前の案内が出ている");
            Assert.IsTrue(Q<ToolbarButton>("iroca-toolbar-reset").enabledSelf, "テクスチャを開いているのにリセットが押せない");

            // 書き出しの設定が写る(値を書き換えて写し直すと、要素の値も変わる。変更の通知は出さない)。
            var saveAsNew = Q<Toggle>("iroca-export-save-as-new");
            var fileName = Q<TextField>("iroca-export-file-name");
            Assert.AreEqual(_win._exportView.saveAsNewFile, saveAsNew.value);
            _win._exportView.saveAsNewFile = false;
            _win._exportView.newFileName = "shell_test_name";
            _win.RefreshSections();
            Assert.IsFalse(saveAsNew.value);
            Assert.AreEqual("shell_test_name", fileName.value);
            Assert.IsFalse(fileName.enabledSelf, "新規ファイルにしないのに、ファイル名の欄が押せる");
            Assert.AreEqual(Localization.FileNameDisabledTooltip, fileName.tooltip, "無効のファイル名の欄に理由が出ていない");

            // テクスチャを閉じると、開く前の案内が出て、リセットと書き出しは理由つきで止まる。
            _win.SwitchSourceTexture(null);
            _win.RefreshSections();
            Assert.IsNull(Q<ObjectField>("iroca-texture-field").value);
            Assert.IsTrue(Shown(Q<VisualElement>("iroca-empty")), "テクスチャを閉じたのに、開く前の案内が出ない");
            var reset = Q<ToolbarButton>("iroca-toolbar-reset");
            Assert.IsFalse(reset.enabledSelf);
            Assert.AreEqual(Localization.ResetSessionDisabledNoTexture, reset.tooltip);
            Assert.IsFalse(Q<VisualElement>("iroca-export-main").enabledSelf);
            Assert.AreEqual(Localization.ExportDisabledNoTexture, Q<Button>("iroca-export-primary").tooltip);
        }

        // IMGUI の描画の外(UI Toolkit の欄へ写すとき。EditorApplication.update から)でも、テクスチャを使うマテリアルの色の設定を
        // 読み直して、案内が出る。読み直しが「IMGUI の Layout のときだけ」のままだと、描画の外では Event.current が無く、
        // 案内が出なくなる(段 2 で案内を UI Toolkit へ移したときに、ここで落ちた)。
        [Test]
        public void MaterialColorNoticeAppearsWhenRefreshedOutsideGui() {
            var tex = _win.SourceTexture;
            var mat = new Material(Shader.Find("Standard")) { mainTexture = tex, color = new Color(0.5f, 0.6f, 0.7f) };
            var go = new GameObject("iroca_shell_material_color_test");
            try {
                go.transform.position = new Vector3(1000f, 1000f, 1000f);
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                // 開き直して、マテリアルを探し直させる(同じテクスチャのままでは、見つからなかった探し直しを繰り返さない)。
                _win.SwitchSourceTexture(null);
                _win.RefreshSections();
                Assert.IsFalse(Shown(Q<VisualElement>("iroca-notice-material-color")), "テクスチャが無いのに、マテリアルの色の案内が出ている");
                _win.SwitchSourceTexture(tex);
                _win.RefreshSections();
                Assert.IsTrue(Shown(Q<VisualElement>("iroca-notice-material-color")),
                    "メインカラーが白でないマテリアルがテクスチャを使っているのに、マテリアルの色の案内が出ない");
            } finally {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
            }
        }
    }
}
