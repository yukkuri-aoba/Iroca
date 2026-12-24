// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Iroca.EditorTests {
    /// <summary>
    /// いろかのウィンドウが Unity の都合で状態を失ったり、古い状態に戻ったりしないこと。
    /// <list type="bullet">
    /// <item>プレビュー・オーバーレイの一時テクスチャがシーンを開いても破棄されない
    /// (破棄されると、次に編集するまでプレビューが空になっていた)。</item>
    /// <item>Unity が落ちた後の起動では、レイアウトから戻った古い編集内容ではなく、自動保存したディスクの
    /// 内容を読む(Unity はレイアウトを正常終了のときにしか書かないので、レイアウトには最後に正常終了した
    /// ときの内容が入っている)。ドメインリロードではメモリ上の内容をそのまま使う。</item>
    /// </list>
    /// Unity の再起動はテストの中ではできないので、「起動後の最初の有効化か」のフラグ(SessionState)を消してから
    /// OnEnable を呼び直して、レイアウトからの復元を再現する。
    /// </summary>
    public class WindowRestoreTests {
        private TestAssets _assets;
        private string _tex;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;   // null = キーが無かった
        private IrocaWindow _win;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _tex = _assets.WritePng("tex", TestAssets.Solid(4, 4, new Color32(200, 50, 50, 255)), 4, 4);
            _guid = AssetDatabase.AssetPathToGUID(_tex);
            Assert.IsNotEmpty(_guid);

            // ウィンドウは開いたときに「前回のテクスチャ」を読むので、テスト用のテクスチャを指しておく。
            // 開発者の実際の値は TearDown で戻す。
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
        }

        // Project でテクスチャを消しても編集内容のファイルをすぐには消さない(同じ GUID で戻せば読める)。
        [Test]
        public void DeletingTheTexture_KeepsEditsAsOrphan() {
            var state = new IrocaSessionState();
            state.zones.Add(new ColorZone { name = "残す" });
            Assert.IsTrue(SessionFileStore.SaveSession(_tex, state));
            string sessionFile = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            Assert.IsTrue(File.Exists(sessionFile));
            string bytes = File.ReadAllText(_tex + ".meta");
            byte[] png = File.ReadAllBytes(_tex);

            Assert.IsTrue(AssetDatabase.DeleteAsset(_tex));
            Assert.IsFalse(File.Exists(sessionFile));
            Assert.IsTrue(File.Exists(sessionFile + ".orphan"), "編集内容のファイルを消してしまった");

            // 同じ GUID で戻す(Git やごみ箱から戻したとき)。
            File.WriteAllBytes(_tex, png);
            File.WriteAllText(_tex + ".meta", bytes);
            AssetDatabase.ImportAsset(_tex, ImportAssetOptions.ForceSynchronousImport);
            var loaded = SessionFileStore.LoadSession(_tex, out bool unreadable);
            Assert.IsFalse(unreadable);
            Assert.AreEqual("残す", loaded.zones[0].name);
        }

        [TearDown]
        public void TearDown() {
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
            _win = null;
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

        [Test]
        public void PreviewTexture_SurvivesOpeningAScene() {
            Texture2D tex = null;
            try {
                TextureSlot.Resize(ref tex, 4, 4);
                // 開いているシーンはテストランナーが実行後に開き直す。
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Assert.IsTrue(tex != null, "シーンを開いたら一時テクスチャが破棄された");
            } finally { TextureSlot.Release(ref tex); }
            Assert.IsTrue(ReferenceEquals(tex, null), "Release で手放していない");
        }

        [Test]
        public void FirstEnableAfterEditorStart_ReadsSavedSessionNotLayout() {
            SaveSessionWithZoneName("自動保存した内容");
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual("自動保存した内容", ZoneName(), "新しく開いたウィンドウが保存内容を読んでいない");

            // 落ちた後の起動: レイアウトから最後に正常終了したときの古い内容が戻り、起動後のフラグは無い。
            SetZoneName("最後に正常終了したときの内容");
            SessionState.EraseBool(EnabledKey());
            CallOnEnable();

            Assert.AreEqual("自動保存した内容", ZoneName(), "レイアウトの古い内容を使っている");
        }

        // 落ちた後の起動では、結び付き(レシピ)もレイアウトの古いものを使わない。落ちる前に別のレシピへ結び替えていたら、そちらを読む。
        [Test]
        public void FirstEnableAfterEditorStart_UsesTheLastBoundRecipeNotLayout() {
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(_tex);
            var a = RecipeStore.Create(texture, StateWithZoneName("A の内容"), _assets.Folder);
            var b = RecipeStore.Create(texture, StateWithZoneName("B の内容"), _assets.Folder);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            _win.SwitchSourceTexture(texture, a);
            Assert.AreSame(a, _win.BoundRecipe, "テストの前提: A に結び付いている");

            // 落ちる前に B へ結び替えた(ディスクには B を覚え、レイアウトには最後に正常終了したときの A が残る)。
            SessionPersistence.RememberBoundRecipe(texture, b);
            SessionState.EraseBool(EnabledKey());
            CallOnEnable();

            Assert.AreSame(b, _win.BoundRecipe, "レイアウトの古い結び付きを使っている");
            Assert.AreEqual("B の内容", ZoneName());
        }

        [Test]
        public void DomainReload_KeepsInMemorySession() {
            SaveSessionWithZoneName("ディスクの内容");
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            SetZoneName("メモリ上の内容");

            // ドメインリロード: 起動後のフラグは残っている。
            CallOnEnable();

            Assert.AreEqual("メモリ上の内容", ZoneName(), "ドメインリロードでディスクから読み直した");
        }

        private void SaveSessionWithZoneName(string name) {
            Assert.IsTrue(SessionFileStore.SaveSession(_tex, StateWithZoneName(name)));
        }

        private static IrocaSessionState StateWithZoneName(string name) {
            var s = IrocaSessionState.CreateDefault();
            s.zones.Add(new ColorZone { name = name });
            return s;
        }

        private string ZoneName() {
            var zones = _win.Session.zones;
            Assert.AreEqual(1, zones.Count);
            return zones[0].name;
        }

        private void SetZoneName(string name) => _win.Session.zones[0].name = name;

        private string EnabledKey() => _win.EnabledSinceEditorStartKey;

        private void CallOnEnable() => _win.OnEnable();
    }
}
