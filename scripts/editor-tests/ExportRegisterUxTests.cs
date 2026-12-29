// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Iroca.EditorTests {
    /// <summary>
    /// 登録と書き出しの知らせ・覚え: 完了の知らせの続き、色替え中の帯の文言、登録し直しの確認の文、NDMF が無いときの登録、
    /// テクスチャごとに手で変えた書き出しの名前と直していたゾーン。
    /// </summary>
    public class ExportRegisterUxTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _tex;
        private string _other;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        private GameObject _avatar;

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _other = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, AssetDatabase.AssetPathToGUID(_tex));
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearAll();
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
            if (_avatar != null) {
                Object.DestroyImmediate(_avatar);
            }
            if (_prefBefore == null) {
                EditorPrefs.DeleteKey(_prefKey);
            } else {
                EditorPrefs.SetString(_prefKey, _prefBefore);
            }
            foreach (var path in new[] { _tex, _other }) {
                string guid = AssetDatabase.AssetPathToGUID(path);
                foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                    if (!Directory.Exists(dir)) {
                        continue;
                    }
                    foreach (var f in Directory.GetFiles(dir, guid + "*")) {
                        File.Delete(f);
                    }
                }
            }
            _assets.Dispose();
        }

        private Texture2D Load(string path) => AssetDatabase.LoadAssetAtPath<Texture2D>(path);

        private void AddZones(params string[] names) {
            foreach (var name in names) {
                int i = _win.Editing.AddZone();
                _win.Session.zones[i].name = name;
            }
        }

        [Test]
        public void ExportDoneMessage_SaysToAssignOnlyForANewImage() {
            StringAssert.Contains(Localization.ExportAssignHint,
                ExportView.ExportDoneMessage("a_recolored.png", 1.0, null, newAsset: true, solo: false));
            Assert.AreEqual(Localization.ExportCompleteWithTime("a.png", 1.0),
                ExportView.ExportDoneMessage("a.png", 1.0, null, newAsset: false, solo: false));
        }

        // 取り込み済みテクスチャから作った注意は、完了の知らせに残す(始める前に出すと、完了の知らせに消される)。
        [Test]
        public void ExportDoneMessage_KeepsTheImportedTextureNote() {
            string imported = Localization.ExportFromImportedTexture(2048, 2048);
            string done = ExportView.ExportDoneMessage("a.png", 1.0, imported, newAsset: true, solo: true);
            StringAssert.Contains(imported, done);
            StringAssert.Contains(Localization.ExportCompleteSolo, done);
        }

        [Test]
        public void ProgressLabel_NamesTheStageWhileRecoloring() {
            StringAssert.Contains(Localization.ExportStageRecoloring, ExportView.ProgressLabel(0.10f));
            StringAssert.DoesNotContain(Localization.ExportStageRecoloring, ExportView.ProgressLabel(0.05f));
            StringAssert.DoesNotContain(Localization.ExportStageRecoloring, ExportView.ProgressLabel(0.80f));
        }

        [Test]
        public void ExportName_TypedNameSurvivesSwitchingAndReopening() {
            _win._exportView.newFileName = "body_red";
            _win.SwitchSourceTexture(Load(_other));
            StringAssert.StartsWith("other", _win._exportView.newFileName, "別のテクスチャに名前を持ち越した");
            _win.SwitchSourceTexture(Load(_tex));
            Assert.AreEqual("body_red", _win._exportView.newFileName);
            // 起動後に前回のテクスチャを読み直すときも、同じ入口を通る。
            _win._exportView.SetSourceTextureBaseName("tex");
            Assert.AreEqual("body_red", _win._exportView.newFileName);
        }

        [Test]
        public void TextureSwitch_ReturnsToTheZoneThatWasBeingEdited() {
            AddZones("服", "靴");
            _win._maskView.activeMaskTarget = 1;
            _win.SwitchSourceTexture(Load(_other));
            _win.SwitchSourceTexture(Load(_tex));
            Assert.AreEqual(1, _win._maskView.activeMaskTarget, "直していたゾーンへ戻らなかった");
        }

        [Test]
        public void RegisterMessage_ForAnAttachedRecipe_DoesNotSayItIsAdded() {
            AddZones("服");
            var recipe = RecipeStore.Create(_win.SourceTexture, _win.Editing.ToSaveState(), _assets.Folder);
            _avatar = new GameObject("avatar");
            RecipeRegistration.Attach(_avatar, recipe);
            var plan = RegistrationService.Describe(_avatar, _win.SourceTexture, recipe);

            string bound = IrocaWindow.RegisterMessage(plan, "recipe", overwritesRecipe: false, boundToWindow: true);
            StringAssert.DoesNotContain(Localization.RegisterAddToExisting, bound);
            StringAssert.Contains(Localization.RegisterAlreadyAttached, bound);
            StringAssert.Contains(Localization.RegisterEditsAlreadyApply, bound);

            // 結び付いていないレシピは、ウィンドウの編集が勝手には入らない。
            string unbound = IrocaWindow.RegisterMessage(plan, "recipe", overwritesRecipe: true);
            StringAssert.Contains(Localization.RegisterAlreadyAttached, unbound);
            StringAssert.DoesNotContain(Localization.RegisterEditsAlreadyApply, unbound);
        }

        [Test]
        public void Register_WithoutNdmf_DoesNothing() {
            if (!Application.isBatchMode) {
                Assert.Ignore("確認の画面が出るので、画面ありでは回さない");
            }
            AddZones("服");
            _avatar = new GameObject("avatar");
            foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) {
                var descriptor = a.GetType("VRC.SDK3.Avatars.Components.VRCAvatarDescriptor", false);
                if (descriptor != null) {
                    _avatar.AddComponent(descriptor);
                    break;
                }
            }
            var selected = Selection.activeGameObject;
            Selection.activeGameObject = _avatar;
            IrocaWindow.NdmfStateForTests = NdmfSupportState.Missing;
            try {
                // 画面なしでは、確認の画面は出ずに取り消し扱いになり、その旨の記録が出る。理由を見せようとしたことの確かめにもなる。
                LogAssert.Expect(LogType.Assert, new System.Text.RegularExpressions.Regex("Cancelling DisplayDialog"));
                _win.RegisterToAvatar();
                Assert.IsNull(_avatar.GetComponent<IrocaRecolor>(), "NDMF が無いのに登録した");
                Assert.IsNull(_win.BoundRecipe, "NDMF が無いのにレシピを作った");
            } finally {
                IrocaWindow.NdmfStateForTests = null;
                Selection.activeGameObject = selected;
                // 直す前の作りで登録まで進んだときは、作ったレシピを残さない。
                if (_win.BoundRecipe != null) {
                    AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(_win.BoundRecipe));
                }
            }
        }
    }
}
