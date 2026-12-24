// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>ウィンドウへのドラッグ＆ドロップ(IrocaWindow.DropTarget)の仕分け:
    /// プロジェクトのテクスチャと GameObject だけを受け付ける。</summary>
    public class DropTargetTests {
        [Test]
        public void ClassifyDrop_PicksProjectTextureAndGameObject() {
            var assets = TestAssets.Create();
            var go = new GameObject("drop-test-mesh");
            var loose = new Texture2D(2, 2);
            try {
                string path = assets.WritePng("drop-tex", TestAssets.Solid(2, 2, new Color32(10, 20, 30, 255)), 2, 2);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);

                IrocaWindow.ClassifyDrop(new Object[] { go, tex }, out var t, out var m);
                Assert.AreEqual(tex, t, "テクスチャを拾えない");
                Assert.AreEqual(go, m, "メッシュにする物を拾えない");

                IrocaWindow.ClassifyDrop(new Object[] { loose }, out t, out m);
                Assert.IsNull(t, "プロジェクトに無いテクスチャを拾った");
                Assert.IsNull(m);

                IrocaWindow.ClassifyDrop(new Object[] { new Material(Shader.Find("Standard")) }, out t, out m);
                Assert.IsNull(t, "マテリアルをテクスチャとして拾った");
                Assert.IsNull(m);

                IrocaWindow.ClassifyDrop(null, out t, out m);
                Assert.IsNull(t);
                Assert.IsNull(m);
            } finally {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(loose);
                assets.Dispose();
            }
        }
    }
}
