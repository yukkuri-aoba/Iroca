// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>ウィンドウへのドラッグ＆ドロップ(IrocaWindow.DropTarget)の仕分け:
    /// プロジェクトのテクスチャ・マテリアル(メインテクスチャを開く)・GameObject だけを受け付け、外の画像ファイルは見分けて知らせる。</summary>
    public class DropTargetTests {
        [Test]
        public void ClassifyDrop_PicksProjectTextureAndGameObject() {
            var assets = TestAssets.Create();
            var go = new GameObject("drop-test-mesh");
            var loose = new Texture2D(2, 2);
            var mat = new Material(Shader.Find("Standard"));
            try {
                string path = assets.WritePng("drop-tex", TestAssets.Solid(2, 2, new Color32(10, 20, 30, 255)), 2, 2);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);

                IrocaWindow.ClassifyDrop(new Object[] { go, tex }, out var t, out var m);
                Assert.AreEqual(tex, t, "テクスチャを拾えない");
                Assert.AreEqual(go, m, "メッシュにする物を拾えない");

                IrocaWindow.ClassifyDrop(new Object[] { loose }, out t, out m);
                Assert.IsNull(t, "プロジェクトに無いテクスチャを拾った");
                Assert.IsNull(m);

                IrocaWindow.ClassifyDrop(new Object[] { mat }, out t, out m);
                Assert.IsNull(t, "テクスチャの無いマテリアルから、開くテクスチャを作った");
                Assert.IsNull(m);

                mat.mainTexture = loose;
                IrocaWindow.ClassifyDrop(new Object[] { mat }, out t, out m);
                Assert.IsNull(t, "マテリアルの、プロジェクトに無いテクスチャを拾った");

                mat.mainTexture = tex;
                IrocaWindow.ClassifyDrop(new Object[] { mat }, out t, out m);
                Assert.AreEqual(tex, t, "マテリアルのメインテクスチャを開かない");
                Assert.IsNull(m);

                // メッシュと一緒なら、メッシュの指定だけにする(テクスチャは切り替えない)。
                var mesh = new GameObject("drop-test-mesh");
                IrocaWindow.ClassifyDrop(new Object[] { mat, mesh }, out t, out m);
                Object.DestroyImmediate(mesh);
                Assert.IsNull(t, "メッシュを落としたのに、マテリアルのテクスチャへ切り替えようとした");

                // テクスチャも一緒に落とされたら、順番に関わらずそちらを開く。
                string otherPath = assets.WritePng("drop-other", TestAssets.Solid(2, 2, new Color32(90, 80, 70, 255)), 2, 2);
                var other = AssetDatabase.LoadAssetAtPath<Texture2D>(otherPath);
                IrocaWindow.ClassifyDrop(new Object[] { mat, other }, out t, out m);
                Assert.AreEqual(other, t, "落としたテクスチャより、マテリアルのテクスチャを優先した");

                IrocaWindow.ClassifyDrop(null, out t, out m);
                Assert.IsNull(t);
                Assert.IsNull(m);
            } finally {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(loose);
                Object.DestroyImmediate(mat);
                assets.Dispose();
            }
        }

        // Unity の外から落とした画像ファイルは、アセットの参照が無くパスだけが届く。
        [Test]
        public void ExternalImageFiles_AreRecognized() {
            var none = new Object[0];
            Assert.IsTrue(IrocaWindow.IsExternalImage(none, new[] { "C:/Users/a/Desktop/body.PNG" }), "外の画像ファイルを見分けない");
            Assert.IsTrue(IrocaWindow.IsExternalImage(null, new[] { "C:/a.psd", "C:/b.tga" }));
            Assert.IsFalse(IrocaWindow.IsExternalImage(none, new[] { "C:/a.png", "C:/b.txt" }), "画像でないファイルを横取りした");
            Assert.IsFalse(IrocaWindow.IsExternalImage(none, new[] { "C:/folder" }));
            Assert.IsFalse(IrocaWindow.IsExternalImage(none, new string[0]), "ほかの欄のドラッグを横取りした");
            Assert.IsFalse(IrocaWindow.IsExternalImage(none, null));
            var go = new GameObject("drop-test-asset");
            try {
                Assert.IsFalse(IrocaWindow.IsExternalImage(new Object[] { go }, new[] { "Assets/a.png" }), "アセットのドラッグを外のファイルと見た");
            } finally {
                Object.DestroyImmediate(go);
            }
        }
    }
}
