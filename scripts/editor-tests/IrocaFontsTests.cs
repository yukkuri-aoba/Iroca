// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca.EditorTests {
    /// <summary>
    /// いろかのウィンドウの文字のフォント(<see cref="IrocaFonts"/>)が、シーンの切り替えで壊れないこと。中のテクスチャとマテリアルに
    /// 「残す」印が無いと、シーンを開く・作るだけで Unity に片付けられ、ウィンドウの文字が全部消えた(2026-12-24)。
    /// </summary>
    public sealed class IrocaFontsTests {
        [Test]
        public void GlyphTextures_SurviveOpeningAScene() {
            if (Application.platform != RuntimePlatform.WindowsEditor) {
                Assert.Ignore("フォントを替えるのは Windows だけ");
            }
            IrocaFonts.ApplyTo(new VisualElement());
            if (IrocaFonts.Created.Count == 0) {
                Assert.Ignore("Meiryo UI も Yu Gothic UI も無い環境");
            }
            foreach (var font in IrocaFonts.Created) {
                Assert.IsTrue(IrocaFonts.HasAtlas(font), "作ったばかりのフォントに文字の画が無い: " + font.name);
                // 使う字が増えて画が足された場合も含める。
                font.TryAddCharacters("色替えの範囲を決める許容範囲・模様保持・出力彩度・加工設定・編集対象・書き出し");
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            foreach (var font in IrocaFonts.Created) {
                Assert.IsTrue(font != null && font.material != null, "シーンを替えたらフォントのマテリアルが消えた");
                bool ended = false;
                foreach (var texture in font.atlasTextures) {
                    // 配列は余分に取ってあり、後ろの空きは最初から null。途中が欠けたら、片付けられている。
                    if (texture == null) {
                        ended = true;
                    } else {
                        Assert.IsFalse(ended, "シーンを替えたら文字の画の一部が消えた: " + font.name);
                    }
                }
                Assert.IsTrue(IrocaFonts.HasAtlas(font), "シーンを替えたら文字の画が消えた: " + font.name);
            }
        }
    }
}
