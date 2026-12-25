// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// いろかの UI Toolkit の文字のフォント。Windows だけ、日本語の字を Meiryo UI に替える。
    ///
    /// Unity の UI Toolkit は、主のフォント(Inter)に無い日本語の字を OS ごとに決まったフォントから引く。Windows はそれが
    /// Yu Gothic UI の Semilight(細い)で、並ぶ英数字の Inter Regular より細く見える(エディタが中国語なら Microsoft YaHei UI で、
    /// 字形も中国語になる)。Mac(Hiragino Sans W3)と Linux(Noto Sans CJK JP)は普通の太さなので、そのまま使う。
    ///
    /// 英数字は Inter のままにするため、Inter から主のフォントを作り、代替の先頭に Meiryo UI を置く。普通と太字で主のフォントを
    /// 分けるのは、Unity 2022.3 が代替から引いた字を太さを区別せずに主のフォントへ覚えるため(UUM-74353。iroca-window.uss の末尾)。
    /// Unity の内蔵のフォントは書き換えない(エディタ全体の表示が変わる)。
    ///
    /// 作ったフォントは OS のフォントを読むだけで、アセットには保存しない。ウィンドウをまたいで使い回し、スクリプトの再読み込みの前に捨てる。
    /// シーンを開く・作る・再生するときに中身が片付けられないよう、中のテクスチャとマテリアルにも「残す」印を付ける(Protect)。
    /// 使った字は覚えておき、次に作ったときにまとめて画にする(Warm)。Unity は描く字を 1 字ずつ画にするので、作り直すたびに
    /// (再読み込み・起動の後の最初の描画で)約 0.15 秒止まっていた。
    /// </summary>
    internal static class IrocaFonts {
        // 字形を作る大きさ。Unity の内蔵の設定(Inter・Yu Gothic UI とも 90)に合わせる。
        private const int SamplingPointSize = 90;

        // 先頭から順に、入っているものを使う。Meiryo UI は日本語以外の Windows には入っていないことがある。
        private static readonly (string family, string style)[] JapaneseRegular = {
            ("Meiryo UI", "Regular"), ("Yu Gothic UI", "Regular"),
        };
        private static readonly (string family, string style)[] JapaneseBold = {
            ("Meiryo UI", "Bold"), ("Yu Gothic UI", "Bold"),
        };

        // Meiryo UI が無いときだけ、代替のいちばん後ろに足す記号の書体。☰ ▸ ▾ は Inter と Yu Gothic UI に無い。
        private static readonly (string family, string style)[] Symbols = { ("Segoe UI Symbol", "Regular") };

        private static readonly List<FontAsset> s_created = new List<FontAsset>();
        private static FontAsset s_regular, s_bold;
        private static bool s_built;

        // 覚える字の数の上限(フォント 1 つあたり)。ウィンドウの最初の描画で使うのは 200 字あまり。字の画は 1 枚 1MB に約 60 字入る。
        private const int MaxWarmCharacters = 320;

        // フォントの名前ごとの、使った字を覚えておく鍵。言語とフォントの組が同じなら、使う字はほぼ同じ。
        private static string WarmKey(FontAsset asset) => IrocaPrefs.WarmCharactersPrefix + asset.name;

        // 前に使った字をまとめて画にする。1 字ずつだと約 0.6ms、まとめると約 0.08ms(224 字で 145 → 18ms。2022.3 の実測)。
        // 入っていない字や、もう使わない字が混ざっていても害は無い(画が少し増えるだけ)。
        private static void Warm() {
            foreach (var asset in s_created) {
                string characters = EditorPrefs.GetString(WarmKey(asset), "");
                if (characters.Length > 0) {
                    asset.TryAddCharacters(characters);
                    Protect(asset);
                }
            }
        }

        // いまのフォントが持っている字を覚える。捨てる前(再読み込み・Unity の終了)に呼ぶ。
        private static void RememberCharacters() {
            var sb = new System.Text.StringBuilder();
            foreach (var asset in s_created) {
                if (asset == null || asset.characterTable == null) {
                    continue;
                }
                sb.Clear();
                foreach (var character in asset.characterTable) {
                    if (character.unicode > ' ' && character.unicode <= char.MaxValue && sb.Length < MaxWarmCharacters) {
                        sb.Append((char)character.unicode);
                    }
                }
                string characters = sb.ToString();
                if (characters.Length > 0 && EditorPrefs.GetString(WarmKey(asset), "") != characters) {
                    EditorPrefs.SetString(WarmKey(asset), characters);
                }
            }
        }

        /// <summary>ウィンドウ・インスペクターの根に、普通の太さのフォントを付ける(子へ継がれる)。替えない環境では何もしない。</summary>
        public static void ApplyTo(VisualElement root) {
            EnsureBuilt();
            if (s_regular != null) {
                root.style.unityFontDefinition = FontDefinition.FromSDFFont(s_regular);
            }
        }

        /// <summary>
        /// USS で太字にするクラスを付ける。太字の要素は主のフォントを分けるので、太字のクラスは必ずこれで付ける
        /// (AddToClassList だけだと、Windows で日本語の字の太さが取り違う)。
        /// </summary>
        public static void AddBoldClass(this VisualElement element, string className) {
            element.AddToClassList(className);
            EnsureBuilt();
            if (s_bold != null) {
                element.style.unityFontDefinition = FontDefinition.FromSDFFont(s_bold);
                // フォント自体が太字なので、スタイルの太字は外す。USS の bold が残ると、Unity が太字の字形をさらに人工的に太らせ、
                // 画数の多い漢字がつぶれる。
                element.style.unityFontStyleAndWeight = FontStyle.Normal;
            }
        }

        private static void EnsureBuilt() {
            if (s_built) {
                if (s_regular == null || HasAtlas(s_regular)) {
                    return;
                }
                // 守りきれずに文字の画が消えていたら、作り直す(消えたままだと、文字を描くたびに例外になる)。
                Release();
            }
            s_built = true;
            if (Application.platform != RuntimePlatform.WindowsEditor) {
                return;
            }
            AssemblyReloadEvents.beforeAssemblyReload -= Release;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
            EditorApplication.quitting -= RememberCharacters;
            EditorApplication.quitting += RememberCharacters;
            // 文字の画は使う字が増えると後から足されるので、シーンの物が片付けられる前に、そのつど印を付け直す。
            EditorSceneManager.sceneClosing -= OnSceneClosing;
            EditorSceneManager.sceneClosing += OnSceneClosing;
            EditorSceneManager.sceneOpening -= OnSceneOpening;
            EditorSceneManager.sceneOpening += OnSceneOpening;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            try {
                var regular = Build("UIPackageResources/Fonts/Inter/Inter-Regular.ttf", JapaneseRegular);
                var bold = Build("UIPackageResources/Fonts/Inter/Inter-SemiBold.ttf", JapaneseBold);
                // 片方だけ替えると見出しと本文で書体が食い違うので、そろったときだけ使う。
                if (regular != null && bold != null) {
                    s_regular = regular;
                    s_bold = bold;
                    Warm();
                } else {
                    DestroyCreated();
                }
            } catch (Exception e) {
                // フォントは見た目だけなので、作れなくても Unity の標準の表示で動かす。
                DestroyCreated();
                IrocaLog.Detail(LogText.FontsUnavailable, e);
            }
        }

        private static FontAsset Build(string latinPath, (string family, string style)[] japanese) {
            var latin = EditorGUIUtility.Load(latinPath) as Font;
            if (latin == null) {
                return null;
            }
            var fallback = CreateInstalled(japanese);
            if (fallback == null) {
                return null;
            }
            var fallbacks = new List<FontAsset> { fallback };
            // 先頭の候補(Meiryo UI)には ☰ ▸ ▾ がある(無い ⟳ は、見出しでアイコンに替えている)。足すと、どちらの書体にも無い字の出方が変わり、
            // 使わないフォントの分だけメモリも増えるので、2 番目以降の候補になったときだけ足す。
            if (fallback.faceInfo.familyName != japanese[0].family) {
                var symbols = CreateInstalled(Symbols);
                if (symbols != null) {
                    fallbacks.Add(symbols);
                }
            }
            var main = Keep(FontAsset.CreateFontAsset(latin));
            if (main != null) {
                main.fallbackFontAssetTable = fallbacks;
            }
            return main;
        }

        private static FontAsset CreateInstalled((string family, string style)[] candidates) {
            // 入っていないフォントを作ろうとすると Unity が Console に 1 行出すので、先に名前で確かめる。
            string[] installed = Font.GetOSInstalledFontNames();
            foreach (var (family, style) in candidates) {
                if (Array.IndexOf(installed, family) < 0) {
                    continue;
                }
                var asset = Keep(FontAsset.CreateFontAsset(family, style, SamplingPointSize));
                if (asset != null) {
                    return asset;
                }
            }
            return null;
        }

        private static FontAsset Keep(FontAsset asset) {
            if (asset != null) {
                asset.name = "Iroca " + asset.faceInfo.familyName + " " + asset.faceInfo.styleName;
                asset.hideFlags = HideFlags.HideAndDontSave;
                s_created.Add(asset);
                Protect(asset);
            }
            return asset;
        }

        // 文字の画(アトラスのテクスチャ)とマテリアルにも、FontAsset と同じ「残す」印を付ける。FontAsset だけに付けていると、シーンを開く・
        // 新しく作るだけで Unity が中のテクスチャを片付け、いろかのウィンドウの文字が全部消えて例外が続いた(2022.3 で再現。
        // 起動時に開いているウィンドウも、その後にシーンが開くので当たる)。
        private static void Protect(FontAsset asset) {
            if (asset == null) {
                return;
            }
            if (asset.material != null) {
                asset.material.hideFlags = HideFlags.HideAndDontSave;
            }
            if (asset.atlasTextures == null) {
                return;
            }
            foreach (var texture in asset.atlasTextures) {
                if (texture != null) {
                    texture.hideFlags = HideFlags.HideAndDontSave;
                }
            }
        }

        private static void ProtectAll() {
            foreach (var asset in s_created) {
                Protect(asset);
            }
        }

        private static void OnSceneClosing(UnityEngine.SceneManagement.Scene scene, bool removingScene) => ProtectAll();

        private static void OnSceneOpening(string path, OpenSceneMode mode) => ProtectAll();

        private static void OnPlayModeChanged(PlayModeStateChange change) => ProtectAll();

        // 文字の画が残っているか(テストも見る)。
        internal static bool HasAtlas(FontAsset asset) =>
            asset != null && asset.material != null && asset.atlasTextures != null && asset.atlasTextures.Length > 0
            && asset.atlasTextures[0] != null;

        /// <summary>作ったフォント(テストが見る。替えない環境では空)。</summary>
        internal static IReadOnlyList<FontAsset> Created => s_created;

        /// <summary>作ったフォントを捨てる(使った字は覚えておく)。再読み込みの前に呼ばれる。</summary>
        internal static void Release() {
            RememberCharacters();
            AssemblyReloadEvents.beforeAssemblyReload -= Release;
            EditorApplication.quitting -= RememberCharacters;
            EditorSceneManager.sceneClosing -= OnSceneClosing;
            EditorSceneManager.sceneOpening -= OnSceneOpening;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            DestroyCreated();
            s_built = false;
        }

        private static void DestroyCreated() {
            s_regular = null;
            s_bold = null;
            foreach (var asset in s_created) {
                if (asset == null) {
                    continue;
                }
                // テクスチャとマテリアルは FontAsset の持ち物だが、FontAsset を捨てても残る。
                if (asset.atlasTextures != null) {
                    foreach (var texture in asset.atlasTextures) {
                        if (texture != null) {
                            UnityEngine.Object.DestroyImmediate(texture);
                        }
                    }
                }
                if (asset.material != null) {
                    UnityEngine.Object.DestroyImmediate(asset.material);
                }
                UnityEngine.Object.DestroyImmediate(asset);
            }
            s_created.Clear();
        }
    }
}
