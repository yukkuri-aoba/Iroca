// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Iroca.EditorTests {
    /// <summary>
    /// ウィンドウの Undo/Redo が編集内容だけを戻すこと(0.4.0 のフェーズ 5)。Undo の対象は文書の中身で、ウィンドウではない。
    /// ズーム・前後比較・ブラシの大きさ・開閉などは巻き戻らず、いま直しているゾーンはゾーンの並びが戻っても同じゾーンを指す。
    /// 保存の控え(古いバージョンのレイアウト・ドメインリロードの読み直し)から文書を作り直せること。
    /// </summary>
    public class WindowUndoTests {
        private const int W = 4, H = 4;

        private TestAssets _assets;
        private string _tex;
        private string _guid;
        private string _prefKey;
        private string _prefBefore;
        private IrocaWindow _win;
        // 登録先にしたオブジェクト(TearDown で消す)。
        private readonly List<GameObject> _avatars = new List<GameObject>();

        [SetUp]
        public void SetUp() {
            _assets = TestAssets.Create();
            _tex = _assets.WritePng("tex", TestAssets.Solid(W, H, new Color32(200, 50, 50, 255)), W, H);
            _guid = AssetDatabase.AssetPathToGUID(_tex);
            _prefKey = IrocaWindow.LastTextureGuidPrefKey;
            _prefBefore = EditorPrefs.HasKey(_prefKey) ? EditorPrefs.GetString(_prefKey) : null;
            EditorPrefs.SetString(_prefKey, _guid);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();
            Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "窓がテスト用のテクスチャを開いていない");
            _win.Editing.Masks.Reset(W, H);
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown() {
            Undo.ClearAll();
            if (_win != null) {
                Object.DestroyImmediate(_win);
            }
            foreach (var go in _avatars) {
                if (go != null) {
                    Object.DestroyImmediate(go);
                }
            }
            _avatars.Clear();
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

        private void Stroke(int pixel) {
            Undo.IncrementCurrentGroup();
            _win._maskView.BeginStroke();
            _win.Editing.Masks.WritableCommon().Set(pixel, true);
            _win._maskView.EndStroke();
            _win.Editing.NotifyChanged(EditChange.Masks);
            Undo.IncrementCurrentGroup();
        }

        private void AddZones(params string[] names) {
            foreach (var name in names) {
                Undo.IncrementCurrentGroup();
                int i = _win.Editing.AddZone();
                _win.Session.zones[i].name = name;
                Undo.IncrementCurrentGroup();
            }
        }

        [Test]
        public void Undo_RestoresMasksButNotTheView() {
            var view = _win.Preview;
            var masks = _win._maskView;
            view.previewZoom = 1.5f;
            view.comparisonMode = false;
            masks.brushSize = 3;
            Stroke(5);

            view.previewZoom = 4f;
            view.comparisonMode = true;
            masks.brushSize = 9;
            Undo.PerformUndo();

            Assert.IsFalse(_win.Editing.Masks.Common != null && _win.Editing.Masks.Common.Get(5), "マスクは戻る");
            Assert.AreEqual(4f, view.previewZoom, "ズームは戻らない");
            Assert.IsTrue(view.comparisonMode, "前後比較は戻らない");
            Assert.AreEqual(9, masks.brushSize, "ブラシの大きさは戻らない");

            Undo.PerformRedo();
            Assert.IsTrue(_win.Editing.Masks.Common.Get(5), "やり直すとマスクも戻る");
            Assert.AreEqual(4f, view.previewZoom, "やり直しでもズームは動かない");
        }

        // 塗った所の無いマスクのクリアは、何も戻さない「元に戻す」を積まない。
        [Test]
        public void ClearingAnEmptyMask_AddsNoUndoStep() {
            AddZones("服");
            var masks = _win._maskView;
            Stroke(5);
            masks.activeMaskTarget = 0;
            masks.ClearActiveMaskWithUndo();
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.IsFalse(_win.Editing.Masks.Common != null && _win.Editing.Masks.Common.Get(5), "空のクリアが「元に戻す」の 1 手になった");
            Undo.PerformRedo();
            Undo.IncrementCurrentGroup();

            // 塗った所があるマスクのクリアは、今までどおり 1 手。
            masks.activeMaskTarget = -1;
            masks.ClearActiveMaskWithUndo();
            Undo.IncrementCurrentGroup();
            Assert.IsFalse(masks.ActiveMaskHasPixels, "消えていない");
            Undo.PerformUndo();
            Assert.IsTrue(_win.Editing.Masks.Common.Get(5), "クリアが戻らない");
        }

        // 塗っている途中に Esc でブラシが切れると、マウスを離す処理へ来なくなる。ストロークはそこで閉じる
        // (閉じないと、塗っている途中のままで自動保存が止まり、Undo が次のストロークとまとまる)。
        [Test]
        public void EscapeDuringStroke_FinishesTheStroke() {
            var masks = _win._maskView;
            masks.maskPaintActive = true;
            Undo.IncrementCurrentGroup();
            masks.isPainting = true;
            masks.BeginStroke();
            _win.Editing.Masks.WritableCommon().Set(1, true);

            Assert.IsTrue(_win.ClearPreviewInteractionModes());

            Assert.IsFalse(masks.maskPaintActive);
            Assert.IsFalse(masks.isPainting, "塗っている途中のまま");
            Undo.IncrementCurrentGroup();
            Stroke(2);

            Undo.PerformUndo();
            Assert.IsTrue(_win.Editing.Masks.Common.Get(1), "1 回目の Undo で Esc の前のストロークまで戻った");
            Assert.IsFalse(_win.Editing.Masks.Common.Get(2));
            Undo.PerformUndo();
            Assert.IsFalse(_win.Editing.Masks.Common != null && _win.Editing.Masks.Common.Get(1), "Esc で閉じたストロークが戻らない");
        }

        private bool ZoneExcludes(string zoneId, int pixel) {
            var layer = _win.Editing.Masks.Layer(false, zoneId);
            return layer != null && layer.Get(pixel);
        }

        // 塗っている途中に AI 提案が届いても(推論は待ってから届く)、提案は塗りと別の「元に戻す」1 回分(1 提案 = 1 Undo)。
        [Test]
        public void SuggestionDuringStroke_IsItsOwnUndoStep() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            var masks = _win._maskView;
            Undo.IncrementCurrentGroup();
            masks.isPainting = true;
            masks.BeginStroke();
            _win.Editing.Masks.WritableCommon().Set(1, true);
            // MaskSuggestController と同じく、届いた提案は別の「元に戻す」で当てる。
            SeparateUndo.Record("AI Mask Suggestion", () =>
                Assert.IsTrue(masks.ApplyRegion(Pixels(5), new MaskPaintView.MaskDestination(id, MaskRegionOp.DontPaintHere), out _)));
            masks.BeginStroke();   // 塗りの続き(PreviewView は塗るたびに呼ぶ)
            _win.Editing.Masks.WritableCommon().Set(2, true);
            masks.FinishStroke();
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.IsFalse(_win.Editing.Masks.Common.Get(2), "1 回目で塗りの後半が戻らない");
            Assert.IsTrue(ZoneExcludes(id, 5), "1 回目で提案まで戻った");
            Undo.PerformUndo();
            Assert.IsFalse(ZoneExcludes(id, 5), "2 回目で提案が戻らない");
            Assert.IsTrue(_win.Editing.Masks.Common.Get(1), "提案と塗りの前半が 1 回にまとまっている");
            Undo.PerformUndo();
            Assert.IsFalse(_win.Editing.Masks.Common != null && _win.Editing.Masks.Common.Get(1), "3 回目で塗りの前半が戻らない");
        }

        // 読めなかったセッションのファイルは、新しい中身を書く前に .bak へ退避する。2 回目の保存で .bak を上書きしない。
        [Test]
        public void UnreadableSessionFile_BackupSurvivesTheNextSaves() {
            string other = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            var otherTex = AssetDatabase.LoadAssetAtPath<Texture2D>(other);
            var tex = _win.SourceTexture;
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            _win.SwitchSourceTexture(otherTex);
            Directory.CreateDirectory(SessionFileStore.CacheDir);
            File.WriteAllText(file, "{ broken");
            LogAssert.ignoreFailingMessages = true;
            try {
                _win.SwitchSourceTexture(tex);
                AddZones("a");
                _win.SavePersistedSessionForCurrentTexture();
                AddZones("b");
                _win.SavePersistedSessionForCurrentTexture();
            } finally { LogAssert.ignoreFailingMessages = false; }
            Assert.AreEqual("{ broken", File.ReadAllText(file + ".bak"), "読めなかった元のファイルが残っていない");
            StringAssert.Contains("\"b\"", File.ReadAllText(file), "新しい中身は書く");
            CleanOther(other);
        }

        // Undo で読めないファイルのテクスチャへ戻ったら、読めなかったフラグもそのテクスチャのものになる。残っていないと、空の保存で
        // 読めなかったファイルを削除する。
        [Test]
        public void UndoBackToUnreadableTexture_DoesNotDeleteItsFile() {
            string other = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            var otherTex = AssetDatabase.LoadAssetAtPath<Texture2D>(other);
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            Directory.CreateDirectory(SessionFileStore.CacheDir);
            LogAssert.ignoreFailingMessages = true;
            try {
                // 読めない状態で A を開き直してから B へ切り替える。
                _win.SwitchSourceTexture(otherTex);
                File.WriteAllText(file, "{ broken");
                _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(_tex));
                Undo.IncrementCurrentGroup();
                _win.SwitchSourceTexture(otherTex);
                Undo.IncrementCurrentGroup();

                Undo.PerformUndo();
                Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "テクスチャが戻っていない");
                _win.SavePersistedSessionForCurrentTexture();
            } finally { LogAssert.ignoreFailingMessages = false; }
            Assert.AreEqual("{ broken", File.ReadAllText(file), "読めなかったファイルを消した");
            CleanOther(other);
        }

        // 履歴に無い版へテクスチャごと戻ったとき、前のテクスチャのマスクを残さない(次の保存で別のテクスチャへ書き込む)。
        [Test]
        public void UndoToMissingMaskVersion_WithTextureChange_ReadsTheSavedMasks() {
            string other = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            var otherTex = AssetDatabase.LoadAssetAtPath<Texture2D>(other);
            Stroke(1);
            _win.SwitchSourceTexture(otherTex);   // ここで A のマスクを保存する
            Undo.IncrementCurrentGroup();
            _win.Editing.Masks.Reset(W, H);
            Stroke(2);
            _win.Editing.MaskHistory.Clear();     // 上限で手放した(Unity 6 で退避を読めなかった)のと同じ

            LogAssert.ignoreFailingMessages = true;
            try {
                Undo.PerformUndo();   // B のストローク
                Undo.PerformUndo();   // テクスチャの切り替え
            } finally { LogAssert.ignoreFailingMessages = false; }

            Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "テクスチャが戻っていない");
            var common = _win.Editing.Masks.Common;
            Assert.IsNotNull(common, "A のマスクを読んでいない");
            Assert.IsTrue(common.Get(1), "A のマスクを読んでいない");
            Assert.IsFalse(common.Get(2), "B のマスクが残っている");
            CleanOther(other);
        }

        // テクスチャの切り替えを Undo したら、書き出しの既定の名前も戻す。
        [Test]
        public void UndoOfTextureChange_RestoresTheExportName() {
            string other = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(other));
            StringAssert.StartsWith("other", _win._exportView.newFileName);
            Undo.PerformUndo();
            StringAssert.StartsWith("tex", _win._exportView.newFileName);
            CleanOther(other);
        }

        // レシピとの結び付きは編集内容ではない。登録より前の記録まで戻っても外さない(外れると、以後の編集がレシピに入らず、開き直すと
        // 古いレシピが正として読まれて消える)。
        [Test]
        public void UndoBeforeRegistration_KeepsTheRecipeBinding() {
            AddZones("服");
            var recipe = RecipeStore.Create(_win.SourceTexture, _win.Editing.ToSaveState(), _assets.Folder);
            Undo.IncrementCurrentGroup();
            IrocaWindow.ReloadFromRecipe(recipe, "bind");
            Assert.AreSame(recipe, _win.BoundRecipe, "テストの前提: 結び付いている");
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreSame(recipe, _win.BoundRecipe, "Undo で結び付きが外れた");
        }

        // 「いろかで開く」は読み込みと一緒に Undo で戻る。結び付きだけ残すと、開く前の内容でレシピを上書きする。
        [Test]
        public void UndoOfOpeningRecipe_DoesNotOverwriteTheRecipe() {
            AddZones("開く前");
            var texture = _win.SourceTexture;
            var content = new IrocaSessionState();
            content.zones.Add(new ColorZone { name = "レシピの内容" });
            var a = RecipeStore.Create(texture, content, _assets.Folder);
            var b = RecipeStore.Create(texture, content, _assets.Folder);
            Assert.AreNotSame(a, b);
            Undo.IncrementCurrentGroup();
            _win.SwitchSourceTexture(texture, b);
            Assert.AreSame(b, _win.BoundRecipe, "テストの前提: 結び付いている");
            Assert.AreEqual("レシピの内容", _win.Session.zones[0].name);
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual("開く前", _win.Session.zones[0].name, "テストの前提: 内容が戻っている");
            Assert.IsNull(_win.BoundRecipe, "読み込みを戻したのに結び付きが残っている");
            _win.SavePersistedSessionForCurrentTexture();
            Assert.AreEqual("レシピの内容", RecipeStore.Load(b).zones[0].name, "開く前の内容でレシピを上書きした");
        }

        private GameObject Avatar() {
            var go = new GameObject("avatar");
            _avatars.Add(go);
            return go;
        }

        // 「いろかで開く」で結び付けたレシピ b に、同じウィンドウから登録する(レシピ 2 つ・結び付きは開いたときのもの)。
        private IrocaRecipe OpenSecondRecipe(out Texture2D texture) {
            AddZones("開く前");
            texture = _win.SourceTexture;
            var content = new IrocaSessionState();
            content.zones.Add(new ColorZone { name = "レシピの内容" });
            RecipeStore.Create(texture, content, _assets.Folder);
            var b = RecipeStore.Create(texture, content, _assets.Folder);
            Undo.IncrementCurrentGroup();
            _win.SwitchSourceTexture(texture, b);
            Undo.IncrementCurrentGroup();
            Assert.AreSame(b, _win.BoundRecipe, "テストの前提: 結び付いている");
            return b;
        }

        // 「いろかで開く」の後に登録しても、結び付きは開いたときのもの。開く前まで Undo したら結び付きも戻る(残すと、開く前の内容で
        // レシピを上書きする)。
        [Test]
        public void UndoOfOpeningRecipe_AfterRegistering_DoesNotOverwriteTheRecipe() {
            var b = OpenSecondRecipe(out var texture);
            _win.CommitRegistration(RegistrationService.Describe(Avatar(), texture, b), b, 0);
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();   // 登録
            Undo.PerformUndo();   // 開く
            Assert.AreEqual("開く前", _win.Session.zones[0].name, "テストの前提: 内容が戻っている");
            Assert.IsNull(_win.BoundRecipe, "開く前まで戻したのに結び付きが残っている");
            _win.SavePersistedSessionForCurrentTexture();
            Assert.AreEqual("レシピの内容", RecipeStore.Load(b).zones[0].name, "開く前の内容でレシピを上書きした");
        }

        // 自動化(MCP の色替え)が結び付いたレシピを書き換えてウィンドウを読み直させた後も同じ。
        [Test]
        public void UndoOfOpeningRecipe_AfterAutomationReload_DoesNotOverwriteTheRecipe() {
            var b = OpenSecondRecipe(out _);
            IrocaWindow.ReloadFromRecipe(b, "automation");
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();   // 読み直し
            Undo.PerformUndo();   // 開く
            Assert.AreEqual("開く前", _win.Session.zones[0].name, "テストの前提: 内容が戻っている");
            Assert.IsNull(_win.BoundRecipe, "開く前まで戻したのに結び付きが残っている");
            _win.SavePersistedSessionForCurrentTexture();
            Assert.AreEqual("レシピの内容", RecipeStore.Load(b).zones[0].name, "開く前の内容でレシピを上書きした");
        }

        // 結び付いていないウィンドウから、登録先などのレシピを流用して登録すると、レシピの中身をウィンドウの内容で置き換える。Ctrl+Z 1 回で
        // コンポーネント・レシピの中身・結び付きがそろって戻る(結び付きだけ残すと、戻ったレシピを外での書き換えと取り違えて
        // 読み直し、ウィンドウの内容が消える)。
        [Test]
        public void RegisteringFromUnboundWindow_UndoBringsTheRecipeBack() {
            AddZones("窓の内容");
            var texture = _win.SourceTexture;
            var content = new IrocaSessionState();
            content.zones.Add(new ColorZone { name = "レシピの内容" });
            var recipe = RecipeStore.Create(texture, content, _assets.Folder);
            string before = recipe.sessionJson;
            Assert.IsNull(_win.BoundRecipe, "テストの前提: 結び付いていない");

            // 確認画面で、中身を置き換えることを知らせる(中身がウィンドウと同じなら知らせない)。
            var plan = RegistrationService.Describe(Avatar(), texture, recipe);
            string label = AssetDatabase.GetAssetPath(recipe);
            string overwrite = string.Format(Localization.RegisterRecipeOverwriteFormat, label);
            Assert.IsTrue(_win.RegistrationOverwritesRecipe(recipe));
            StringAssert.Contains(overwrite, IrocaWindow.RegisterMessage(plan, label, overwritesRecipe: true));
            StringAssert.DoesNotContain(overwrite, IrocaWindow.RegisterMessage(plan, label, overwritesRecipe: false));
            var same = RecipeStore.Create(texture, _win.Editing.ToSaveState(), _assets.Folder);
            Assert.IsFalse(_win.RegistrationOverwritesRecipe(same), "中身が同じでも置き換えを知らせた");

            Undo.IncrementCurrentGroup();
            var component = _win.CommitRegistration(plan, recipe, 0);
            Undo.IncrementCurrentGroup();
            Assert.IsFalse(_win.RegistrationOverwritesRecipe(recipe), "結び付いたレシピは置き換えではない");
            Assert.AreEqual("窓の内容", RecipeStore.Load(recipe).zones[0].name, "窓の内容で置き換える");
            Assert.AreSame(recipe, _win.BoundRecipe);

            Undo.PerformUndo();
            Assert.IsTrue(component == null, "コンポーネントが戻っていない");
            Assert.AreEqual(before, recipe.sessionJson, "レシピの中身が戻っていない");
            Assert.IsNull(_win.BoundRecipe, "結び付きが戻っていない");
            Assert.AreEqual("窓の内容", _win.Session.zones[0].name, "窓の内容は変わらない");
            _win.SavePersistedSessionForCurrentTexture();
            Assert.AreEqual(before, recipe.sessionJson, "戻したレシピを保存で書き換えた");
        }

        // 登録前に「影の色を合わせる」を押しても登録は始めず、ウィンドウの保留に入れてシーンのプレビューにだけ当てる。「アバターに非破壊で
        // 登録」したら、保留をコンポーネントの設定へ書いて空にする。
        [Test]
        public void ShadowMatchBeforeRegistering_IsPendingUntilRegistered() {
            AddZones("窓の内容");
            var texture = _win.SourceTexture;
            var avatar = Avatar();
            var mesh = new GameObject("mesh");
            mesh.transform.SetParent(avatar.transform, false);
            var material = new Material(Shader.Find("Standard")) { mainTexture = texture };
            mesh.AddComponent<MeshRenderer>().sharedMaterial = material;
            var chosen = new List<Material> { material };
            // 登録先に選ばれる物を選んでおく(以前は、ここで登録が始まった)。
            var selectedBefore = Selection.activeGameObject;
            Selection.activeGameObject = avatar;
            try {
                _win.MatchShadowColors(chosen);
                Assert.IsNull(avatar.GetComponentInChildren<IrocaRecolor>(true), "登録前に合わせたら、登録が始まった");
                Assert.IsNull(_win.BoundRecipe, "登録前に合わせたら、レシピを作った");
                CollectionAssert.AreEqual(chosen, _win.PendingShadowMatch, "保留に入っていない");
                CollectionAssert.AreEqual(chosen, _win.PendingShadowMatchForPreview(), "シーンのプレビューへ渡す保留に入っていない");

                _win.UnmatchShadowColors(chosen);
                Assert.IsEmpty(_win.PendingShadowMatch, "外したのに保留に残っている");
                Assert.IsNull(_win.PendingShadowMatchForPreview());
                _win.MatchShadowColors(chosen);

                var content = new IrocaSessionState();
                content.zones.Add(new ColorZone { name = "レシピの内容" });
                var recipe = RecipeStore.Create(texture, content, _assets.Folder);
                Undo.IncrementCurrentGroup();
                var component = _win.CommitRegistration(RegistrationService.Describe(avatar, texture, recipe), recipe, 0);
                Undo.IncrementCurrentGroup();
                CollectionAssert.AreEqual(chosen, component.shadowMatchMaterials, "登録で保留が設定に入っていない");
                Assert.IsEmpty(_win.PendingShadowMatch, "登録した後も保留が残っている");
                Assert.IsNull(_win.PendingShadowMatchForPreview());

                // 登録した後は、今までどおりコンポーネントの設定を切り替える(保留には入れない)。
                _win.UnmatchShadowColors(chosen);
                Assert.IsEmpty(component.shadowMatchMaterials);
                _win.MatchShadowColors(chosen);
                CollectionAssert.AreEqual(chosen, component.shadowMatchMaterials);
                Assert.IsEmpty(_win.PendingShadowMatch);
            } finally {
                Selection.activeGameObject = selectedBefore;
                Object.DestroyImmediate(material);
            }
        }

        // 別のアバターが使っているレシピを 2 体目に登録するときだけ、同じ色で共有するか新しいレシピを作るかを聞く(登録先に既に
        // ある・同じアバターの中・新しく作るときは聞かない)。新しく作ると、1 体目のレシピはそのままで、ウィンドウは新しいレシピに結び付く。
        [Test]
        public void RegisteringToASecondAvatar_AsksAndCanMakeANewRecipe() {
            AddZones("窓の内容");
            var texture = _win.SourceTexture;
            var content = new IrocaSessionState();
            content.zones.Add(new ColorZone { name = "レシピの内容" });
            var shared = RecipeStore.Create(texture, content, _assets.Folder);
            var first = Avatar();
            RecipeRegistration.Attach(first, shared);
            var head = new GameObject("head");
            head.transform.SetParent(first.transform, false);
            var second = Avatar();
            int asked = 0;
            IrocaWindow.AnotherAvatarRecipeChoiceForTests = () => { asked++; return 2; };
            // 新しいレシピは既定の置き場所に作る。テストが作ったフォルダは後で消す。
            const string parentFolder = "Assets/Iroca";
            bool parentExisted = AssetDatabase.IsValidFolder(parentFolder);
            bool folderExisted = AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder);
            string made = null;
            try {
                Assert.AreEqual(0, IrocaWindow.AskRecipeForAnotherAvatar(first, shared), "登録先に既にある");
                Assert.AreEqual(0, IrocaWindow.AskRecipeForAnotherAvatar(head, shared), "同じアバターの中");
                Assert.AreEqual(0, IrocaWindow.AskRecipeForAnotherAvatar(second, null), "新しく作る");
                Assert.AreEqual(0, asked, "1 体だけなら聞かない");
                Assert.AreEqual(2, IrocaWindow.AskRecipeForAnotherAvatar(second, shared));
                Assert.AreEqual(1, asked);

                // 「このアバター用に新しいレシピを作る」は、新しく作る登録と同じ経路。
                Undo.IncrementCurrentGroup();
                var component = _win.CommitRegistration(RegistrationService.Describe(second, texture, null), null, 0);
                var recipe = _win.BoundRecipe;
                made = AssetDatabase.GetAssetPath(recipe);
                Assert.AreNotSame(shared, recipe);
                CollectionAssert.AreEqual(new[] { recipe }, component.recipes);
                Assert.AreEqual(0, _win.UnboundRecipeCount, "登録して結び付いたのに、結び付いていないと知らせ続ける");
                CollectionAssert.AreEqual(new[] { shared }, first.GetComponent<IrocaRecolor>().recipes, "1 体目のレシピが変わった");
                Assert.AreEqual("窓の内容", RecipeStore.Load(recipe).zones[0].name, "今の色で作る");
                Assert.AreEqual("レシピの内容", RecipeStore.Load(shared).zones[0].name, "1 体目のレシピの中身が変わった");
            } finally {
                IrocaWindow.AnotherAvatarRecipeChoiceForTests = null;
                if (!string.IsNullOrEmpty(made)) {
                    AssetDatabase.DeleteAsset(made);
                }
                if (!parentExisted && AssetDatabase.IsValidFolder(parentFolder)) {
                    AssetDatabase.DeleteAsset(parentFolder);
                } else if (!folderExisted && AssetDatabase.IsValidFolder(RecipeStore.DefaultFolder)) {
                    AssetDatabase.DeleteAsset(RecipeStore.DefaultFolder);
                }
            }
        }

        // 複数のレシピがあるテクスチャは、最後に結び付いたレシピへ開き直す。Undo で外したら開き直しても結び付けない。
        [Test]
        public void ReopeningTextureWithSeveralRecipes_BindsTheLastOne() {
            var texture = _win.SourceTexture;
            var content = new IrocaSessionState();
            content.zones.Add(new ColorZone { name = "レシピの内容" });
            var a = RecipeStore.Create(texture, content, _assets.Folder);
            var b = RecipeStore.Create(texture, content, _assets.Folder);
            _win.SwitchSourceTexture(texture);
            Assert.IsNull(_win.BoundRecipe, "テストの前提: 選ばれていなければ結び付かない");
            Assert.AreEqual(2, _win.UnboundRecipeCount, "窓が案内を出す数");
            Undo.IncrementCurrentGroup();
            _win.SwitchSourceTexture(texture, b);
            Assert.AreEqual(0, _win.UnboundRecipeCount);
            Undo.IncrementCurrentGroup();

            Assert.AreSame(b, SessionPersistence.RecipeFor(texture, null), "最後に結び付いたレシピを覚えていない");

            Undo.PerformUndo();
            Assert.IsNull(_win.BoundRecipe);
            Assert.IsNull(SessionPersistence.RecipeFor(texture, null), "外したレシピへ開き直してしまう");
            Assert.AreEqual(2, _win.UnboundRecipeCount);
        }

        // 結び付いていないレシピの数は、レシピが増えた・消えたときに数え直す(レシピを Project で消しても、案内が古い数のままだった)。
        [Test]
        public void UnboundRecipeCount_FollowsCreatedAndDeletedRecipes() {
            var texture = _win.SourceTexture;
            var content = new IrocaSessionState();
            content.zones.Add(new ColorZone { name = "レシピの内容" });
            var a = RecipeStore.Create(texture, content, _assets.Folder);
            var b = RecipeStore.Create(texture, content, _assets.Folder);
            _win.SwitchSourceTexture(texture);
            Assert.AreEqual(2, _win.UnboundRecipeCount);

            var c = RecipeStore.Create(texture, content, _assets.Folder);
            Assert.AreEqual(3, _win.UnboundRecipeCount, "増えたレシピを数える(取り込みの知らせ)");

            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(c)));
            Assert.AreEqual(2, _win.UnboundRecipeCount, "消えたレシピを数から外す(削除の知らせ)");
            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(b)));
            Assert.AreEqual(1, _win.UnboundRecipeCount);
            Assert.IsNull(_win.BoundRecipe, "数え直すだけで、残った 1 つに勝手に結び付けない");
            Assert.IsTrue(a != null);
        }

        // 「このテクスチャを使うもの」を探す所が共有する組(元のテクスチャと、いろかで書き出したもの)。ウィンドウが 1 つ覚えていて、
        // 書き出し物が増えた・消えたときだけ中身が変わる。関係の無い取り込みでは同じ組のまま(使う側は参照で見る)。
        [Test]
        public void SourceTargets_FollowsExportsBesideTheTexture() {
            var texture = _win.SourceTexture;
            var first = _win.SourceTargets();
            CollectionAssert.AreEquivalent(new Texture[] { texture }, first, "書き出し物が無ければ元のテクスチャだけ");
            Assert.AreSame(first, _win.SourceTargets(), "読むたびに探し直している");

            _assets.WritePng("unrelated", TestAssets.Solid(W, H, new Color32(0, 0, 255, 255)), W, H);
            Assert.AreSame(first, _win.SourceTargets(), "関係の無い取り込みで組が替わった(案内とメッシュを探し直すことになる)");

            string export = _assets.WritePng("tex_recolored", TestAssets.Solid(W, H, new Color32(0, 255, 0, 255)), W, H);
            var withExport = _win.SourceTargets();
            CollectionAssert.AreEquivalent(
                new Texture[] { texture, AssetDatabase.LoadAssetAtPath<Texture2D>(export) }, withExport,
                "書き出し物が増えたのに組に入らない(取り込みの知らせ)");

            Assert.IsTrue(AssetDatabase.DeleteAsset(export));
            CollectionAssert.AreEquivalent(new Texture[] { texture }, _win.SourceTargets(), "消えた書き出し物が組に残っている");

            _win.SwitchSourceTexture(null);
            Assert.IsNull(_win.SourceTargets(), "テクスチャを開いていないのに組がある");
        }

        // 読めないまま空で開いた後、再読み込みの間に読めるようになっても、空の保存でファイルを消さない。
        [Test]
        public void SessionFileThatBecameReadable_IsNotDeletedByReload() {
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            var state = new IrocaSessionState();
            state.zones.Add(new ColorZone { name = "前の編集" });
            string json = JsonUtility.ToJson(state);
            Directory.CreateDirectory(SessionFileStore.CacheDir);
            _win.SwitchSourceTexture(null);
            File.WriteAllText(file, "{ broken");
            LogAssert.ignoreFailingMessages = true;
            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(_tex));
            Assert.IsTrue(_win.SessionLoadFailed, "テストの前提: 読めない");
            Assert.AreEqual(0, _win.Session.zones.Count);
            LogAssert.ignoreFailingMessages = false;

            File.WriteAllText(file, json);
            _win.OnEnable();   // 再読み込み

            Assert.AreEqual("前の編集", _win.Session.zones[0].name, "読めるようになった内容を読まなかった");
            Assert.IsFalse(_win.SessionLoadFailed);
            _win.SavePersistedSessionForCurrentTexture();
            StringAssert.Contains("前の編集", File.ReadAllText(file));
        }

        // マスクのファイルも同じ。読めないまま空で開いた後、再読み込みの間に読めるようになったら、履歴の空の版でなくファイルを読む
        // (空の版で上書きすると、次の保存でファイルを消す)。
        [Test]
        public void MaskFileThatBecameReadable_IsNotDeletedByReload() {
            string file = Path.Combine(MaskFileStore.CacheDir, _guid + ".iroca-mask.json");
            string json;
            var painted = new MaskWorkspace();
            try {
                painted.Reset(W, H);
                painted.WritableCommon().Set(3, true);
                var ms = new MaskState();
                painted.EncodeTo(ms);
                json = JsonUtility.ToJson(ms);
            } finally { painted.Clear(); }
            Directory.CreateDirectory(MaskFileStore.CacheDir);
            _win.SwitchSourceTexture(null);
            File.WriteAllText(file, "{ broken");
            LogAssert.ignoreFailingMessages = true;
            try {
                _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(_tex));
                Assert.IsTrue(_win._maskView.MaskLoadFailed, "テストの前提: 読めない");
                Assert.IsFalse(_win.Editing.Masks.HasLayers);
            } finally { LogAssert.ignoreFailingMessages = false; }

            File.WriteAllText(file, json);
            _win.OnEnable();   // 再読み込み

            var common = _win.Editing.Masks.Common;
            Assert.IsTrue(common != null && common.Get(3), "読めるようになったマスクを読まなかった");
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());
            Assert.IsTrue(File.Exists(file), "空の保存でマスクのファイルを消した");
            var fromFile = new MaskWorkspace();
            try {
                Assert.IsTrue(fromFile.DecodeFrom(MaskFileStore.LoadMask(_tex, out _)));
                Assert.IsTrue(fromFile.Common.Get(3));
            } finally { fromFile.Clear(); }
        }

        // 再読み込みの前にマスクをファイルへ書けなくても、塗った分は履歴から戻る。
        [Test]
        public void MaskStrokeNotWrittenToFile_ComesBackFromHistoryAfterReload() {
            Stroke(3);
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());
            Stroke(5);   // ファイルにはまだ書いていない = 書けなかったときと同じ
            _win.OnEnable();   // 再読み込み(ファイルのマスクを読み直す)

            var common = _win.Editing.Masks.Common;
            Assert.IsTrue(common.Get(3));
            Assert.IsTrue(common.Get(5), "ファイルより新しい塗りが消えた");
        }

        // 保存に失敗したことをウィンドウに出すフラグ。直れば下りる。
        [Test]
        public void SaveFailure_IsKeptUntilASaveSucceeds() {
            AddZones("服");
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            Directory.CreateDirectory(file);   // 同じ名前のフォルダがあるとファイルを書けない
            try {
                LogAssert.ignoreFailingMessages = true;
                Assert.IsFalse(_win.SavePersistedSessionForCurrentTexture());
                Assert.IsTrue(_win.LastSaveFailed);
            } finally {
                LogAssert.ignoreFailingMessages = false;
                Directory.Delete(file);
            }
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());
            Assert.IsFalse(_win.LastSaveFailed);
        }

        // 自動保存はファイルへ裏で書くので、失敗は後から届く。届いたら同じように知らせる。
        [Test]
        public void AutosaveFailure_IsShownWhenTheResultArrives() {
            AddZones("服");
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            Directory.CreateDirectory(file);
            try {
                LogAssert.ignoreFailingMessages = true;
                _win.SaveSessionInBackground();
                SaveQueue.Finish();
                Assert.IsTrue(_win.LastSaveFailed, "書けなかったことを知らせない");
                Assert.IsTrue(_win.hasUnsavedChanges);
            } finally {
                LogAssert.ignoreFailingMessages = false;
                Directory.Delete(file);
            }
            _win.SaveSessionInBackground();
            SaveQueue.Finish();
            Assert.IsFalse(_win.LastSaveFailed);
            Assert.IsTrue(File.Exists(file));
        }

        // 保存に失敗したままウィンドウの操作でテクスチャを切り替えるときは確かめる(再試行してまだ失敗ならもう一度聞く・やめたら切り替えない)。
        // 自動化・テストの入口(interactive なし)は確かめずに切り替える。
        [Test]
        public void SaveFailure_SwitchFromTheWindowAsksFirst() {
            AddZones("服");
            string other = _assets.WritePng("save-failed-other", TestAssets.Solid(W, H, Color.white), W, H);
            var otherTex = AssetDatabase.LoadAssetAtPath<Texture2D>(other);
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            Directory.CreateDirectory(file);   // 同じ名前のフォルダがあるとファイルを書けない
            var answers = new Queue<int>(new[] { 0, 1 });   // 再試行 → やめる
            int asked = 0;
            IrocaWindow.SaveFailedSwitchChoiceForTests = () => {
                asked++;
                return answers.Dequeue();
            };
            try {
                LogAssert.ignoreFailingMessages = true;
                Assert.IsFalse(_win.SwitchSourceTexture(otherTex, interactive: true), "やめたのに切り替えた");
                Assert.AreEqual(2, asked, "再試行でまだ失敗なら、もう一度聞く");
                Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture));
                Assert.AreEqual(1, _win.Session.zones.Count, "やめたのに編集が替わった");

                IrocaWindow.SaveFailedSwitchChoiceForTests = () => {
                    asked++;
                    return 1;
                };
                Assert.IsTrue(_win.SwitchSourceTexture(otherTex), "自動化の入口は確かめずに切り替える");
                Assert.AreEqual(2, asked, "自動化の入口で確かめた");
                Assert.AreEqual(other, AssetDatabase.GetAssetPath(_win.SourceTexture));
            } finally {
                IrocaWindow.SaveFailedSwitchChoiceForTests = null;
                LogAssert.ignoreFailingMessages = false;
                Directory.Delete(file);
                CleanOther(other);
            }
        }

        // 保存に失敗している間だけ、閉じる前に Unity 標準の確認を出す。「保存」で保存をもう一度試し、失敗なら閉じない(フラグが残る)。
        [Test]
        public void SaveFailure_KeepsTheWindowFromClosingUntilSaved() {
            AddZones("服");
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());
            Assert.IsFalse(_win.hasUnsavedChanges, "保存が通っている間に閉じる前の確認を出す");
            string file = Path.Combine(SessionFileStore.CacheDir, _guid + ".iroca-session.json");
            File.Delete(file);
            Directory.CreateDirectory(file);
            try {
                LogAssert.ignoreFailingMessages = true;
                Assert.IsFalse(_win.SavePersistedSessionForCurrentTexture());
                Assert.IsTrue(_win.hasUnsavedChanges, "保存に失敗したのに、確認なしで閉じる");
                _win.SaveChanges();   // 確認で「保存」(まだ書けない)
                Assert.IsTrue(_win.hasUnsavedChanges, "保存をやり直して失敗したのに、閉じてよいことにした");
            } finally {
                LogAssert.ignoreFailingMessages = false;
                Directory.Delete(file);
            }
            _win.SaveChanges();   // 直った後の「保存」
            Assert.IsFalse(_win.hasUnsavedChanges);
            Assert.IsFalse(_win.LastSaveFailed);
        }

        // 開き直したウィンドウの宛先は先頭のゾーン。全ゾーン共通のままだと、右クリックにゾーン宛の項目が出ず、ブラシも共通へ塗る。
        [Test]
        public void ReopenedWindow_TargetsTheFirstZone() {
            AddZones("服", "靴");
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());
            Object.DestroyImmediate(_win);
            _win = ScriptableObject.CreateInstance<IrocaWindow>();

            Assert.AreEqual(2, _win.Session.zones.Count, "テストの前提: 読み直している");
            Assert.AreEqual(0, _win._maskView.activeMaskTarget, "全ゾーン共通になった");
        }

        // スポイト・シード指定を武装したらブラシを切る(残すと、カードは武装の色なのにクリックは塗りになる)。
        [Test]
        public void ArmingEyedropperOrSeed_TurnsTheBrushOff() {
            AddZones("服");
            var zone = _win.Session.zones[0];
            _win._maskView.ActivateBrush(erase: false);
            _win.ArmEyedropper(zone.id);
            Assert.IsFalse(_win._maskView.maskPaintActive);

            _win._maskView.ActivateBrush(erase: false);
            _win.ArmSeedPick(zone.id);
            Assert.IsFalse(_win._maskView.maskPaintActive);
            Assert.IsNull(_win.EyedropperZoneId, "スポイトと排他でない");
        }

        // 別のウィンドウにフォーカスがあっても Esc で解除できる。
        [Test]
        public void GlobalEscape_ClearsTheModes() {
            AddZones("服");
            _win.ArmEyedropper(_win.Session.zones[0].id);
            _win.ClearModesOnEscape(EventType.KeyUp, KeyCode.Escape);
            Assert.IsNotNull(_win.EyedropperZoneId, "押したときだけ解除する");
            _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape);
            Assert.IsNull(_win.EyedropperZoneId);
        }

        // Esc は段に分ける: ブラシ中で AI の待ちがあれば、1 回目はブラシだけを解除し、2 回目で待ちを取り消す。
        // 待ちの取り消しは、いろかのウィンドウにフォーカスがあるときだけ(Scene ビューなどの Esc では待ちが残る)。
        [Test]
        public void Escape_ClearsTheBrushFirst_ThenTheAiWait() {
            var saved = MaskSuggestBridge.Service;
            var svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = svc;
            AiSuggestBroker.EnsureSubscribed();
            try {
                var ctl = _win._maskView.SuggestController;
                var dest = new MaskPaintView.MaskDestination(null, MaskRegionOp.PaintHere);
                Assert.IsTrue(ctl.RequestProposal(0.5f, 0.5f, dest, null, "k"));
                _win._maskView.ActivateBrush(erase: false);

                _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: true);
                Assert.IsFalse(_win._maskView.maskPaintActive, "1 回目でブラシが切れない");
                Assert.AreEqual(1, ctl.PendingClicks.Count, "1 回目で AI の待ちまで消した");

                _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: false);
                Assert.AreEqual(1, ctl.PendingClicks.Count, "いろかの窓の外の Esc で AI の待ちを消した");

                _win.ClearModesOnEscape(EventType.KeyDown, KeyCode.Escape, irocaFocused: true);
                Assert.AreEqual(0, ctl.PendingClicks.Count, "2 回目で AI の待ちが消えない");
                Assert.IsFalse(AiSuggestBroker.HasLive);
                Assert.IsFalse(ctl.LastProposalFailed, "取り消しを失敗とした");
            } finally {
                MaskSuggestBridge.Service = saved;
                AiSuggestBroker.EnsureSubscribed();
            }
        }

        // ウィンドウに出ている通知の文(空白と折り返しを除く)。
        private string NotificationShown() {
            var field = typeof(EditorWindow).GetField("m_Notification",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assume.That(field, Is.Not.Null, "この Unity では通知の文を読めない");
            return NoSpaces((field.GetValue(_win) as GUIContent)?.text);
        }

        private static string NoSpaces(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", @"\s", "");

        // AI を待っている間の Undo は待ちを捨てる。何も知らせないと、後の右クリックがなぜ塗られないのか分からない。
        [Test]
        public void Undo_WhileWaitingForAi_TellsThatTheWaitWasDropped() {
            var saved = MaskSuggestBridge.Service;
            MaskSuggestBridge.Service = new FakeMaskSuggestService();
            AiSuggestBroker.EnsureSubscribed();
            try {
                AddZones("服");
                var ctl = _win._maskView.SuggestController;
                var dest = new MaskPaintView.MaskDestination(null, MaskRegionOp.DontPaintHere);
                Assert.IsTrue(ctl.RequestProposal(0.2f, 0.2f, dest, null, "k"));
                Assert.IsTrue(ctl.RequestProposal(0.8f, 0.8f, dest, null, "k"));
                Undo.PerformUndo();
                Assert.AreEqual(0, _win.Session.zones.Count, "テストの前提: 編集が戻った");
                Assert.AreEqual(0, ctl.PendingClicks.Count, "待ちが残っている");
                Assert.AreEqual(NoSpaces(string.Format(Localization.NotifyAiSuggestDroppedFormat, 2)), NotificationShown());
            } finally {
                MaskSuggestBridge.Service = saved;
                AiSuggestBroker.EnsureSubscribed();
            }
        }

        // AI の範囲が背景まで広がったかもしれないときは、右クリックの結果の通知にも出す(マスク編集ウィンドウは閉じている)。
        [Test]
        public void SpreadProposal_IsMentionedInTheNotification() {
            var saved = MaskSuggestBridge.Service;
            var svc = new FakeMaskSuggestService();
            MaskSuggestBridge.Service = svc;
            AiSuggestBroker.EnsureSubscribed();
            try {
                var ctl = _win._maskView.SuggestController;
                var dest = new MaskPaintView.MaskDestination(null, MaskRegionOp.DontPaintHere);
                string spread = NoSpaces(Localization.NotifyAiSuggestSpread);
                for (int i = 0; i < 2; i++) {
                    bool flood = i == 1;
                    var px = new bool[W * H];
                    px[i] = true;
                    Assert.IsTrue(ctl.RequestProposal(0.5f, 0.5f, dest, null, "k"));
                    svc.Finish(new MaskSuggestProposal { mask = NativeBools.CopyOf(px, W, H), width = W, height = H, floodWarning = flood });
                    Assert.IsTrue(_win.Editing.Masks.Common.Get(i), "テストの前提: 提案がマスクに入る");
                    Assert.AreEqual(flood, NotificationShown().Contains(spread), flood ? "広がりの案内が出ない" : "広がっていないのに案内が出た");
                }
            } finally {
                MaskSuggestBridge.Service = saved;
                AiSuggestBroker.EnsureSubscribed();
            }
        }

        // 右クリックの「ブラシで直す…」は、メニューの見出しのゾーンを塗り先にする。もう無いゾーンなら塗り先を変えない。
        [Test]
        public void FixWithBrush_TargetsTheZoneOfTheMenu() {
            AddZones("服", "靴");
            var masks = _win._maskView;
            masks.SelectMaskTarget(1);
            _win.Preview.SelectTargetById(masks, _win.Session.zones[0].id);
            Assert.AreEqual(0, masks.activeMaskTarget, "見出しのゾーンが塗り先にならない");
            _win.Preview.SelectTargetById(masks, "no-such-zone");
            Assert.AreEqual(0, masks.activeMaskTarget, "無いゾーンで塗り先が変わった");
            _win.Preview.SelectTargetById(masks, null);
            Assert.AreEqual(-1, masks.activeMaskTarget, "全ゾーン共通にならない");
        }

        // Esc をエディタ全体で受ける差し込み先(公開されていない EditorApplication.globalEventHandler)が、この Unity のバージョンにある。
        // 無くなった・型が変わったバージョンでは差し込まない(プレビューのウィンドウにフォーカスがあるときだけ働く)ので、ここで気づけるようにする。
        [Test]
        public void GlobalEscape_HookIsAvailableOnThisUnity() {
            Assert.IsTrue(IrocaWindow.GlobalEscapeAvailable,
                "EditorApplication.globalEventHandler が見つからないか型が違う(docs/unity-version-migration.md)");
        }

        // 畳んだカードを押したときに閉じる色のウィンドウは、このウィンドウの色の欄から開いたものだけ(ほかのツールの色のウィンドウを閉じない)。
        // 持ち主は公開されていないフィールドで見分けるので、この Unity のバージョンで読めることを確かめる。
        [Test]
        public void ColorPicker_OwnerCanBeReadOnThisUnity() {
            var pickerType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ColorPicker");
            Assert.IsNotNull(pickerType, "UnityEditor.ColorPicker が無い");
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            Assert.IsNotNull(pickerType.GetField("m_DelegateView", flags), "ColorPicker.m_DelegateView が無い(持ち主を見分けられない)");
            Assert.IsNotNull(pickerType.GetField("m_ColorChangedCallback", flags), "ColorPicker.m_ColorChangedCallback が無い(持ち主を見分けられない)");
            Assert.IsNotNull(typeof(EditorWindow).GetField("m_Parent", flags), "EditorWindow.m_Parent が無い(持ち主を見分けられない)");
        }

        [Test]
        public void ColorPicker_BelongsOnlyToTheWindowThatOpenedIt() {
            var view = new object();
            Assert.IsTrue(IrocaWindow.SameView(view, view), "同じ表示枠なのに、この窓のものでないとした");
            Assert.IsFalse(IrocaWindow.SameView(view, new object()), "別の窓から開いた色の窓を、この窓のものとした");
            Assert.IsFalse(IrocaWindow.SameView(null, view), "どこにも結び付いていない色の窓を、この窓のものとした");
            Assert.IsFalse(IrocaWindow.SameView(null, null), "表示されていない窓が、色の窓の持ち主になった");

            Assert.IsFalse(IrocaWindow.ColorPickerMayBelongTo(null, _win));
            // 持ち主を読めないウィンドウ(Unity の中身が変わったときと同じ)は、以前と同じく閉じる方を選ぶ。
            var unknown = ScriptableObject.CreateInstance<EditorWindow>();
            try {
                Assert.IsTrue(IrocaWindow.ColorPickerMayBelongTo(unknown, _win));
            } finally {
                Object.DestroyImmediate(unknown);
            }
        }

        // ☰ でゾーンを掴んでいる途中に Undo でゾーンの並びが変わったら、ドラッグをやめる。続けると、掴んだ番号が別のゾーン(または
        // 無いゾーン)を指し、離しても並べ替えが確定しない・別のゾーンを動かす(欄がポインタを捕捉していれば CancelZoneDrag が放す)。
        [Test]
        public void ZoneDrag_IsCancelledByUndo() {
            AddZones("服", "靴", "帽子");
            _win.BeginZoneDrag(2);
            Assert.IsTrue(_win.IsDraggingZone, "テストの前提: 掴んでいる");
            Undo.PerformUndo();
            Assert.AreEqual(2, _win.Session.zones.Count, "テストの前提: ゾーンが減っている");
            Assert.IsFalse(_win.IsDraggingZone, "Undo の後もドラッグが続いている");
        }

        // 本体が裏のタブ(OnGUI が来ない)でも、別ウィンドウのプレビューで「スポイトで色を追加」したらゾーンができる。
        // CreateInstance のウィンドウは表示されないので、裏のタブと同じ。
        [UnityTest]
        // スポイトのクリックで自動調整する設定はオフにして見る(オンのときの待ちは PickAutoTuneWindowTests。AI の入ったホストでは、
        // オンのままだと本物の AI を待ってからゾーンができる)。
        public IEnumerator NewZoneFromSample_IsMadeWithoutTheWindowDrawing() {
            bool hadKey = EditorPrefs.HasKey(IrocaPrefs.AutoTuneOnPick);
            bool before = IrocaWindow.AutoTuneOnPick;
            IrocaWindow.AutoTuneOnPick = false;
            try {
                AddZones("服");
                _win.ArmEyedropper(IrocaWindow.NewZoneEyedropperId);
                var picked = new Color(0.2f, 0.4f, 0.6f, 1f);
                _win.RequestNewZoneFromSample(picked, new Vector2(0.25f, 0.75f));
                for (int i = 0; i < 5 && _win.Session.zones.Count < 2; i++) {
                    yield return null;
                }
                Assert.AreEqual(2, _win.Session.zones.Count, "ゾーンができない");
                var zone = _win.Session.zones[1];
                Assert.AreEqual(picked, zone.sampleColor, "取った色が入っていない");
                Assert.AreEqual(1, _win._maskView.activeMaskTarget, "作ったゾーンを直す対象にしていない");
                yield return null;
                Assert.AreEqual(2, _win.Session.zones.Count, "二重に作った");
            } finally {
                IrocaWindow.AutoTuneOnPick = before;
                if (!hadKey) {
                    EditorPrefs.DeleteKey(IrocaPrefs.AutoTuneOnPick);
                }
            }
        }

        // テクスチャを選ぶ前に作ったゾーンは、そのテクスチャに編集内容が無ければ引き継ぐ。
        [Test]
        public void ZonesMadeWithoutTexture_AreCarriedToTheTexture() {
            var texture = _win.SourceTexture;
            _win.SwitchSourceTexture(null);
            AddZones("先に作った");
            _win.SwitchSourceTexture(texture);
            Assert.AreEqual(1, _win.Session.zones.Count, "作ったゾーンが消えた");
            Assert.AreEqual("先に作った", _win.Session.zones[0].name);
        }

        // リセットの確認は、レシピに結び付いているときだけ、登録したアバターの色替えも消えることを言う。
        [Test]
        public void ResetConfirm_MentionsTheBoundRecipeOnlyWhenBound() {
            Assert.AreEqual(Localization.ResetSessionConfirm, IrocaWindow.ResetConfirmMessage(null));
            var recipe = ScriptableObject.CreateInstance<IrocaRecipe>();
            try {
                recipe.name = "服のレシピ";
                string message = IrocaWindow.ResetConfirmMessage(recipe);
                StringAssert.StartsWith(Localization.ResetSessionConfirm, message);
                StringAssert.Contains(string.Format(Localization.ResetSessionBoundRecipeFormat, "服のレシピ"), message);
            } finally {
                Object.DestroyImmediate(recipe);
            }
        }

        // 閉じられるお知らせを 1 行にまとめるのは、2 つ以上あり、全部出すとプレビューの枠が小さくなるときだけ。
        // 枠の辺は高さで決まる辺と幅で決まる辺の小さい方(ここでは幅で決まる辺を 480 とする)。
        [Test]
        public void ClosableNotices_FoldOnlyWhenTwoOrMoreWouldShrinkThePreview() {
            // 低いウィンドウ: 高さで決まる辺が 400 で、お知らせ 130 の分だけ枠が縮む → まとめる。
            Assert.IsTrue(NoticeBox.ShouldCollapse(2, 130f, 400f, 480f), "2 つ＋低い窓");
            // 高いウィンドウ: 高さで決まる辺が 700 なら、130 増えても幅で決まる辺(480)のまま → まとめない。
            Assert.IsFalse(NoticeBox.ShouldCollapse(2, 130f, 700f, 480f), "2 つ＋高い窓");
            // 縮み始めの際: 高さで決まる辺が 600 で、130 増えると 470 になって 10 縮む → まとめる。
            Assert.IsTrue(NoticeBox.ShouldCollapse(3, 130f, 600f, 480f), "際を越えて縮む");
            Assert.IsFalse(NoticeBox.ShouldCollapse(3, 120f, 600f, 480f), "際でちょうど収まる");
            // 1 つだけ・無しならまとめない(縦が足りなくても)。
            Assert.IsFalse(NoticeBox.ShouldCollapse(1, 130f, 400f, 480f), "1 つ");
            Assert.IsFalse(NoticeBox.ShouldCollapse(0, 0f, 400f, 480f), "無し");
        }

        // まとめる判断の入力(お知らせ無しのカラムの高さ)は、まとめた描画(上部にまとめた行 22)と開いた描画(上部にお知らせ 138)で
        // 同じになる。違うと、まとめる → 開く → まとめる…と描画ごとに入れ替わる。
        [Test]
        public void ClosableNotices_FoldInputIsTheSameFoldedOrExpanded() {
            const float topAndMiddle = 780f, topWithout = 70f;
            float folded = IrocaWindow.ColumnHeightWithoutClosableNotices(topAndMiddle, topWithout + 22f, 22f);
            float expanded = IrocaWindow.ColumnHeightWithoutClosableNotices(topAndMiddle, topWithout + 138f, 138f);
            Assert.AreEqual(topAndMiddle - topWithout, folded, 1e-4f);
            Assert.AreEqual(folded, expanded, 1e-4f);
            Assert.AreEqual(NoticeBox.ShouldCollapse(2, 138f, folded - 200f, 480f),
                NoticeBox.ShouldCollapse(2, 138f, expanded - 200f, 480f));
        }

        // まとめる判断(上部の写し直し。OnGUI の外)で使う SquareFitSides は、枠以外の高さと画像のまわりの余白だけで決まる。
        [Test]
        public void SquareFitSides_FollowsTheHeightAndDecidesTheFold() {
            PreviewView.SquareFitSides(800f, 600f, 100f, out float byHeight, out float byWidth);
            Assert.AreEqual(700f - PreviewView.FrameMargin * 2f, byHeight, 1e-4f);
            Assert.AreEqual(600f - PreviewView.FrameMargin * 2f, byWidth, 1e-4f);
            // お知らせ 2 つの判断がこの値で決まる(低いウィンドウではまとめ、高いウィンドウではまとめない)。
            PreviewView.SquareFitSides(560f, 600f, 100f, out float lowH, out float lowW);
            Assert.IsTrue(NoticeBox.ShouldCollapse(2, 130f, lowH, lowW), "低い窓ではまとめる");
            PreviewView.SquareFitSides(1200f, 600f, 100f, out float highH, out float highW);
            Assert.IsFalse(NoticeBox.ShouldCollapse(2, 130f, highH, highW), "高い窓ではまとめない");
        }

        // 書き出しのエラーは前のテクスチャのもの。テクスチャを切り替えたら残さない。
        [Test]
        public void ExportError_IsClearedWhenTheTextureChanges() {
            var texture = _win.SourceTexture;
            _win.SwitchSourceTexture(null);
            AddZones("服");
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"^\[Iroca\]"));
            _win._exportView.ApplyRecolor();   // テクスチャが無いので失敗する
            Assert.IsFalse(string.IsNullOrEmpty(_win._exportView.LastError), "テストの前提: エラーが残っている");

            _win.SwitchSourceTexture(texture);
            Assert.IsTrue(string.IsNullOrEmpty(_win._exportView.LastError), "切り替えた後も前のエラーが残っている");
        }

        // 開いているテクスチャを Project で消してから別のテクスチャを選んでも、消したテクスチャのゾーンは持ち込まない
        // (テクスチャを選ぶ前に作ったゾーンとは違う)。
        [Test]
        public void ZonesOfADeletedTexture_AreNotCarriedToTheNextTexture() {
            AddZones("消したテクスチャの服");
            string other = _assets.WritePng("deleted-next", TestAssets.Solid(W, H, Color.white), W, H);
            Assert.IsTrue(AssetDatabase.DeleteAsset(_tex));
            Assert.IsTrue(_win.SourceTexture == null, "テストの前提: 消したテクスチャは == null");
            Assert.IsFalse(ReferenceEquals(_win.SourceTexture, null), "テストの前提: 参照は残っている");

            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(other));
            Assert.AreEqual(0, _win.Session.zones.Count, "消したテクスチャのゾーンを持ち込んだ");
            CleanOther(other);
        }

        // テクスチャの切り替えを Undo したら、そのテクスチャで直していたゾーンへ戻る。
        [Test]
        public void UndoOfTextureSwitch_RestoresTheTargetZone() {
            AddZones("服", "靴");
            _win._maskView.activeMaskTarget = 1;
            string other = _assets.WritePng("target-other", TestAssets.Solid(W, H, Color.white), W, H);
            Undo.IncrementCurrentGroup();
            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(other));
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual(_tex, AssetDatabase.GetAssetPath(_win.SourceTexture), "テストの前提: 戻っている");
            Assert.AreEqual(1, _win._maskView.activeMaskTarget, "直していたゾーンへ戻らなかった");
            CleanOther(other);
        }

        // マスクの重ね表示の画素(ヒープの外で作る)。塗った所だけ色が付き、ほかは透明。
        [Test]
        public void MaskOverlay_ShowsOnlyThePaintedPixels() {
            var view = _win._maskView;
            _win.Editing.Masks.WritableCommon().Set(5, true);
            view.RebuildMaskOverlay(W, H);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (view.maskOverlayTexture == null && watch.Elapsed.TotalSeconds < 10) {
                PreviewJobMainThread.Drain();
                view.ApplyPendingOverlay();
                System.Threading.Thread.Sleep(1);
            }
            Assert.IsNotNull(view.maskOverlayTexture, "重ね表示ができない");
            var pixels = view.maskOverlayTexture.GetPixels32();
            for (int i = 0; i < pixels.Length; i++) {
                if (i == 5) {
                    Assert.Greater(pixels[i].a, 0, "塗った所に色が無い");
                } else {
                    Assert.AreEqual(0, pixels[i].a, $"塗っていない所 {i} に色がある");
                }
            }
        }

        // 自動調整を押した後に Ctrl+Z やテクスチャの切り替えをしたら、結果を当てない(押したときの状態はもう無い)。
        [Test]
        public void AutoTuneRunning_IsStoppedByUndo() {
            AddZones("服");
            AddZones("靴");
            var zone = _win.Session.zones[1];
            _win.RunAutoTune(zone);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 自動調整が走っている");

            Undo.PerformUndo();
            Assert.IsFalse(_win.IsJobBlockingUI, "Undo で止まっていない");
        }

        [Test]
        public void AutoTuneRunning_IsStoppedByTextureChange() {
            string other = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            AddZones("服");
            _win.RunAutoTune(_win.Session.zones[0]);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 自動調整が走っている");

            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(other));
            Assert.IsFalse(_win.IsJobBlockingUI, "テクスチャの切り替えで止まっていない");
            CleanOther(other);
        }

        // 自動調整の入力と由来はテクスチャ固有。テクスチャを切り替えたら捨てる(プリセットやレシピの複製では別のテクスチャも
        // 同じ id のゾーンを持ち、前のテクスチャの入力が「自動調整済み」の判定と再現データに残っていた。点検 2026-11-09 自-8)。
        // プレビューのたびの刈り込みでは、由来も刈る。
        [UnityTest]
        public IEnumerator AutoTuneRecords_AreForgottenOnTextureSwitch_AndPrunedWithTheZones() {
            AddZones("服");
            var zone = _win.Session.zones[0];
            string id = zone.id;
            _win.RunAutoTune(zone);
            Assert.IsTrue(_win.IsJobBlockingUI, "テストの前提: 自動調整が走っている");
            // 更新の回数でなく時間で待つ(結果が届くとエディタを起こすので、更新の来る速さは決まっていない)。
            double limit = EditorApplication.timeSinceStartup + 60;
            while (_win.IsJobBlockingUI && EditorApplication.timeSinceStartup < limit) {
                yield return null;
            }
            Assert.IsFalse(_win.IsJobBlockingUI, "自動調整が終わらない");
            Assert.IsTrue(_win.TryGetAutoTuneInput(id, out _), "テストの前提: 入力が残る");
            Assert.IsNotEmpty(_win.AutoTuneProvenance(id), "テストの前提: 由来が残る");

            // 刈り込み: 生きているゾーンに無い id は、入力も由来も捨てる。
            _win.RetainAutoTuneInputs(new HashSet<string>());
            Assert.IsFalse(_win.TryGetAutoTuneInput(id, out _));
            Assert.IsEmpty(_win.AutoTuneProvenance(id), "刈り込みで由来が残った");

            // 切り替え: 別のテクスチャへ移ったら(同じ id のゾーンがあっても)捨てる。
            // 1 つ目のゾーンは調整済みの値を持ち、入力が無いと上書きの確認(バッチモードでは出せない)が出るので、新しいゾーンで走らせる。
            AddZones("服2");
            var second = _win.Session.zones[1];
            id = second.id;
            _win.RunAutoTune(second);
            limit = EditorApplication.timeSinceStartup + 60;
            while (_win.IsJobBlockingUI && EditorApplication.timeSinceStartup < limit) {
                yield return null;
            }
            Assert.IsTrue(_win.TryGetAutoTuneInput(id, out _), "テストの前提: 入力が残る");
            string other = _assets.WritePng("records-other", TestAssets.Solid(W, H, new Color32(50, 200, 50, 255)), W, H);
            _win.SwitchSourceTexture(AssetDatabase.LoadAssetAtPath<Texture2D>(other));
            Assert.IsFalse(_win.TryGetAutoTuneInput(id, out _), "別のテクスチャへ切り替えても入力が残った");
            Assert.IsEmpty(_win.AutoTuneProvenance(id), "別のテクスチャへ切り替えても由来が残った");
            CleanOther(other);
        }

        private static void CleanOther(string otherTexturePath) {
            string guid = AssetDatabase.AssetPathToGUID(otherTexturePath);
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, guid + "*")) {
                    File.Delete(f);
                }
            }
        }

        [Test]
        public void Undo_OfSliderEdit_RestoresTheValueAndAsksForAPreview() {
            AddZones("服");
            float before = _win.Session.zones[0].tolerance;
            int replaced = 0;
            _win.Editing.Changed += c => {
                if (c == EditChange.Replaced) {
                    replaced++;
                }
            };

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_win.UndoTarget, "Iroca Edit");
            _win.Session.zones[0].tolerance = before + 0.25f;
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual(before, _win.Session.zones[0].tolerance, "ウィンドウから読む値も戻る");
            Assert.AreEqual(1, replaced, "編集が戻ったことを知らせる(プレビューの作り直し・重ね表示・自動保存)");
        }

        private bool[] Pixels(params int[] on) {
            var region = new bool[W * H];
            foreach (var i in on) {
                region[i] = true;
            }
            return region;
        }

        private void ApplyToMask(string zoneId, MaskRegionOp op, params int[] on) {
            Undo.IncrementCurrentGroup();
            Assert.IsTrue(_win._maskView.ApplyRegion(Pixels(on), new MaskPaintView.MaskDestination(zoneId, op), out _), op.ToString());
            Undo.IncrementCurrentGroup();
        }

        [Test]
        public void ClearHere_RemovesOnlyTheRegion_AndUndoBringsItBack() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            // 範囲の外に残す画素は、消す画素と接しない所に置く(接していて範囲のすぐそばに収まる残りは、縁の切れ端として
            // 一緒に消える。ClearHere_ByRegion_TakesTheEdgeLeftoversToo)。
            ApplyToMask(id, MaskRegionOp.PaintHere, 0, 2);
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 8, 10);

            ApplyToMask(id, MaskRegionOp.ClearHere, 2, 10);
            Assert.IsTrue(_win.Editing.Masks.Layer(true, id).Get(0), "範囲の外の含めるは残る");
            Assert.IsFalse(_win.Editing.Masks.Layer(true, id).Get(2), "範囲の中の含めるは消える");
            Assert.IsTrue(_win.Editing.Masks.Layer(false, id).Get(8), "範囲の外の除外は残る");
            Assert.IsFalse(_win.Editing.Masks.Layer(false, id).Get(10), "範囲の中の除外は消える");

            Undo.PerformUndo();
            Assert.IsTrue(_win.Editing.Masks.Layer(true, id).Get(2), "Undo で含めるが戻る");
            Assert.IsTrue(_win.Editing.Masks.Layer(false, id).Get(10), "Undo で除外が戻る");

            Undo.PerformRedo();
            Assert.IsFalse(_win.Editing.Masks.Layer(true, id).Get(2), "やり直すと含めるがまた消える");
            Assert.IsFalse(_win.Editing.Masks.Layer(false, id).Get(10), "やり直すと除外がまた消える");
        }

        [Test]
        public void ClearHere_WithNothingToClear_LeavesNoUndoStep() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0);
            long revision = _win.Editing.Document.maskRevision;

            Assert.IsTrue(_win._maskView.ApplyRegion(Pixels(15),
                new MaskPaintView.MaskDestination(id, MaskRegionOp.ClearHere), out var result));
            Assert.AreEqual(0, result.changed, "消す物が無い");
            Assert.AreEqual(revision, _win.Editing.Document.maskRevision, "マスクの版が進まない");

            Undo.PerformUndo();
            var exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude != null && exclude.Get(0), "次の Ctrl+Z は、その前の操作を戻す");
        }

        [Test]
        public void ClearHere_WhereOnlyTheCommonMaskIs_SaysSo() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(null, MaskRegionOp.DontPaintHere, 3);
            var dest = new MaskPaintView.MaskDestination(id, MaskRegionOp.ClearHere);

            Assert.IsTrue(_win._maskView.ApplyRegion(Pixels(3), dest, out var result));
            Assert.AreEqual(0, result.changed, "ゾーンには消す物が無い");
            Assert.AreEqual(1, result.commonOverlap, "共通の除外の重なりを数える");
            Assert.IsTrue(_win.Editing.Masks.Common.Get(3), "共通の除外は消さない");
            string message = _win._maskView.DescribeRegionEdit(dest, true, result);
            StringAssert.Contains(Localization.NotifyClearHereNothing, message);
            StringAssert.Contains(Localization.NotifyCommonOverlap, message);
        }

        [Test]
        public void ClearHere_ToCommon_ClearsOnlyTheCommonMask() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(null, MaskRegionOp.DontPaintHere, 3, 11);   // (3, 0) と、接しない (3, 2)
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 3);

            ApplyToMask(null, MaskRegionOp.ClearHere, 3);
            Assert.IsFalse(_win.Editing.Masks.Common.Get(3), "範囲の中の共通の除外は消える");
            Assert.IsTrue(_win.Editing.Masks.Common.Get(11), "範囲の外の共通の除外は残る");
            Assert.IsTrue(_win.Editing.Masks.Layer(false, id).Get(3), "ゾーンの除外は触らない");
        }

        // 画素 (x, y) の中心の UV。
        private static Vector2 UvOf(int x, int y) => new Vector2((x + 0.5f) / W, (y + 0.5f) / H);

        // ゾーンの層をブラシで塗ったのと同じ形で書く(範囲の操作でない版になる)。
        private void BrushZone(string zoneId, bool include, params int[] on) {
            Undo.IncrementCurrentGroup();
            _win._maskView.BeginStroke();
            var layer = _win.Editing.Masks.WritableLayer(include, zoneId);
            foreach (int i in on) {
                layer.Set(i, true);
            }
            _win._maskView.EndStroke();
            _win.Editing.NotifyChanged(EditChange.Masks);
            Undo.IncrementCurrentGroup();
        }

        private bool ClearMaskAt(int x, int y, string zoneId, int radius, out MaskRegionEditResult result) {
            Undo.IncrementCurrentGroup();
            bool ok = _win._maskView.ClearMaskAt(UvOf(x, y), zoneId, radius, out result);
            Undo.IncrementCurrentGroup();
            return ok;
        }

        [Test]
        public void ClearMask_RemovesWhatTheOperationPainted_EvenInSeveralPieces_AndUndoBringsItBack() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            // 1 回目の操作: 下の行の (0,0)(1,0) と、離れた (3,3)(AI の範囲は、離れた島や点を含むことが多い)。
            // 2 回目の操作: 隣の部分 (2,0)。1 回目のかたまりとつながる。
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 1, 3 * W + 3);
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 2);

            Assert.AreEqual(2, _win.Editing.Masks.Patches.Count, "右クリックの操作ごとに、塗った画素を覚える");

            Assert.IsTrue(ClearMaskAt(0, 0, id, 0, out var result));
            Assert.AreEqual(3, result.changed, "1 回目の操作が塗った 3 画素");
            var exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude.Get(0) || exclude.Get(1), "クリックしたかたまりが消える");
            Assert.IsFalse(exclude.Get(3 * W + 3), "同じ操作で塗った、離れた所も消える");
            Assert.IsTrue(exclude.Get(2), "別の操作で塗った隣の部分は、つながっていても残る");

            Undo.PerformUndo();
            exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsTrue(exclude.Get(0) && exclude.Get(1) && exclude.Get(3 * W + 3), "Undo で戻る");
            Assert.AreEqual(2, _win.Editing.Masks.Patches.Count, "覚えていた範囲も戻る");

            Undo.PerformRedo();
            exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude.Get(1) || exclude.Get(3 * W + 3), "やり直すとまた消える");
            Assert.IsTrue(exclude.Get(2));

            Undo.PerformUndo();
            Assert.IsTrue(ClearMaskAt(1, 0, id, 0, out result));
            Assert.AreEqual(3, result.changed, "Undo で戻した後も、同じ範囲で消せる");
        }

        [Test]
        public void ClearMask_AfterALaterOperationChangedPartOfIt_RemovesWhatIsLeft() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 1, 2);
            ApplyToMask(id, MaskRegionOp.PaintHere, 2);   // (2,0) の「塗らない」を消して「ここも塗る」にする

            Assert.IsTrue(ClearMaskAt(0, 0, id, 0, out var result));
            Assert.AreEqual(2, result.changed, "残っていた 2 画素");
            Assert.IsFalse(_win.Editing.Masks.Layer(false, id).Any(), "「塗らない」は全部消える");
            Assert.IsTrue(_win.Editing.Masks.Layer(true, id).Get(2), "後から入れた「ここも塗る」は残る");
        }

        [Test]
        public void ClearMask_AfterUndo_FollowsTheOperationThatIsThereNow() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 1, 3 * W + 3);
            Undo.PerformUndo();
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 5);

            Assert.IsTrue(ClearMaskAt(0, 0, id, 0, out var result));
            Assert.AreEqual(2, result.changed, "戻した操作ではなく、いまある操作の 2 画素");
            Assert.IsFalse(_win.Editing.Masks.Layer(false, id).Any());
        }

        [Test]
        public void ClearMask_OfABrushedMask_RemovesTheConnectedPiece() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            // 1 回のストロークで、斜めにつながる 3 画素と、離れた 1 画素を塗る。
            BrushZone(id, false, 0, 1, 1 * W + 2, 3 * W + 3);

            Assert.IsTrue(ClearMaskAt(0, 0, id, 0, out var result));
            Assert.AreEqual(3, result.changed, "つながっている 3 画素");
            var exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude.Get(0) || exclude.Get(1) || exclude.Get(1 * W + 2), "かたまりは全部消える");
            Assert.IsTrue(exclude.Get(3 * W + 3), "離れたかたまりは残る");
        }

        [Test]
        public void ClearMask_WhenTheUndoHistoryIsGone_StillRemovesWhatTheOperationPainted() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 1, 3 * W + 3);
            _win.Editing.MaskHistory.Clear();     // 上限で手放したのと同じ(覚えている範囲は、履歴ではなくマスクと一緒に持つ)

            Assert.IsTrue(ClearMaskAt(0, 0, id, 0, out var result));
            Assert.AreEqual(3, result.changed);
            Assert.IsFalse(_win.Editing.Masks.Layer(false, id).Any());

            Undo.PerformUndo();
            Assert.IsTrue(_win.Editing.Masks.Layer(false, id).Get(3 * W + 3), "Undo で戻る");
        }

        [Test]
        public void ClearMask_AfterSavingAndLoadingTheMasks_StillRemovesWhatTheOperationPainted() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 1, 3 * W + 3);
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 2);

            // 保存形式(レシピ・セッションのファイルに書く形)へ書いて、読み直す(テクスチャを開き直したのと同じ)。
            var saved = new MaskState();
            _win.Editing.Masks.EncodeTo(saved);
            var reloaded = JsonUtility.FromJson<MaskState>(JsonUtility.ToJson(saved));
            Undo.IncrementCurrentGroup();
            _win._maskView.BeginStroke();
            Assert.IsTrue(_win.Editing.Masks.DecodeFrom(reloaded));
            _win._maskView.EndStroke();
            Undo.IncrementCurrentGroup();

            Assert.IsTrue(ClearMaskAt(0, 0, id, 0, out var result));
            Assert.AreEqual(3, result.changed, "開き直した後も、入れたときの範囲(離れた所を含む)で消える");
            var exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude.Get(3 * W + 3));
            Assert.IsTrue(exclude.Get(2), "別の操作の分は残る");
        }

        [Test]
        public void ClearMask_WithNothingHere_LeavesNoUndoStep_AndSaysSo() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0);
            long revision = _win.Editing.Document.maskRevision;

            Assert.IsTrue(_win._maskView.ClearMaskAt(UvOf(3, 3), id, 1, out var result));
            Assert.AreEqual(0, result.changed, "消す物が無い");
            Assert.AreEqual(revision, _win.Editing.Document.maskRevision, "マスクの版が進まない");
            var dest = new MaskPaintView.MaskDestination(id, MaskRegionOp.ClearHere);
            StringAssert.Contains(Localization.NotifyClearHereNothing, _win._maskView.DescribeRegionEdit(dest, true, result));

            Undo.PerformUndo();
            var exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude != null && exclude.Get(0), "次の Ctrl+Z は、その前の操作を戻す");
        }

        [Test]
        public void ClearMask_NearTheClick_TakesTheNearerLayerOnly() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0 * W + 0);   // クリック (1, 0) から距離 1
            ApplyToMask(id, MaskRegionOp.PaintHere, 0 * W + 3);       // 距離 2

            Assert.IsTrue(ClearMaskAt(1, 0, id, 2, out var result));
            Assert.AreEqual(1, result.changed);
            Assert.IsFalse(_win.Editing.Masks.Layer(false, id).Get(0), "近いほう(除外)が消える");
            Assert.IsTrue(_win.Editing.Masks.Layer(true, id).Get(3), "遠いほう(含める)は残る");
        }

        [Test]
        public void ClearMask_ToCommon_ClearsOnlyTheCommonMask() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            ApplyToMask(null, MaskRegionOp.DontPaintHere, 3);
            ApplyToMask(null, MaskRegionOp.DontPaintHere, 2 * W + 0);
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 3);

            Assert.IsTrue(ClearMaskAt(3, 0, null, 0, out var result));
            Assert.AreEqual(1, result.changed);
            Assert.IsFalse(_win.Editing.Masks.Common.Get(3), "クリックした所の共通の除外は消える");
            Assert.IsTrue(_win.Editing.Masks.Common.Get(2 * W + 0), "別の操作で入れた共通の除外は残る");
            Assert.IsTrue(_win.Editing.Masks.Layer(false, id).Get(3), "ゾーンの除外は触らない");
        }

        [Test]
        public void ClearHere_ByRegion_TakesTheEdgeLeftoversToo() {
            AddZones("服");
            string id = _win.Session.zones[0].id;
            // 塗ったときの範囲は下の行の 3 画素。消すときの範囲は 1 画素ずれている(AI が見分け直したときのずれ)。
            ApplyToMask(id, MaskRegionOp.DontPaintHere, 0, 1, 2);
            ApplyToMask(id, MaskRegionOp.ClearHere, 1, 2, 3);
            var exclude = _win.Editing.Masks.Layer(false, id);
            Assert.IsFalse(exclude.Get(0) || exclude.Get(1) || exclude.Get(2), "縁に残る 1 画素も消える");
        }

        [Test]
        public void ClearTarget_IsTheZoneWithAMaskHere_NotThePaintingZone() {
            AddZones("上", "下");
            string upper = _win.Session.zones[0].id, lower = _win.Session.zones[1].id;
            var view = _win._maskView;
            const int Pixel = 3 * W + 3;   // (3, 3)
            var near = new Vector2(3.5f / W, 3.5f / H);
            var far = new Vector2(0.5f / W, 0.5f / H);   // (3, 3) から 3 画素離れている(見る範囲は 2 画素)

            ApplyToMask(upper, MaskRegionOp.DontPaintHere, Pixel);
            Assert.AreEqual(upper, view.ClearTargetZoneIdAt(near, upper, lower), "塗っている下にマスクが無ければ、除外を持つ上");
            Assert.AreEqual(lower, view.ClearTargetZoneIdAt(far, upper, lower), "マスクが無い所は、ほかの操作と同じ宛先");

            ApplyToMask(lower, MaskRegionOp.PaintHere, Pixel);
            Assert.AreEqual(lower, view.ClearTargetZoneIdAt(near, upper, lower), "どちらにもあれば塗っている下");

            _win.Session.zones[1].enabled = false;
            Assert.AreEqual(upper, view.ClearTargetZoneIdAt(near, upper, lower), "無効のゾーンは見ない");
        }

        [Test]
        public void UnrelatedUndo_DoesNotRebuildThePreview() {
            var other = ScriptableObject.CreateInstance<SampleUvUndoHost>();
            try {
                Stroke(1);
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(other, "Unrelated");
                other.session.zones.Add(new ColorZone());
                Undo.IncrementCurrentGroup();
                int changes = 0;
                _win.Editing.Changed += _ => changes++;

                Undo.PerformUndo();
                Assert.AreEqual(1, other.session.zones.Count == 0 ? 1 : 0, "相手の Undo は効いている");
                Assert.AreEqual(0, changes, "関係ない Undo では編集として知らせない(プレビューを作り直さない)");
            } finally { Object.DestroyImmediate(other); }
        }

        [Test]
        public void ActiveTarget_FollowsItsZoneWhenUndoChangesTheOrder() {
            AddZones("a", "b", "c");
            string a = _win.Session.zones[0].id;
            var masks = _win._maskView;

            Undo.IncrementCurrentGroup();
            Assert.IsTrue(_win.Editing.RemoveZoneAt(0));
            Undo.IncrementCurrentGroup();
            masks.activeMaskTarget = 1;   // 消した後の c
            masks.RememberActiveTarget();

            Undo.PerformUndo();
            Assert.AreEqual(a, _win.Session.zones[0].id, "消したゾーンが戻る");
            Assert.AreEqual(2, masks.activeMaskTarget, "c を指したまま");
        }

        [Test]
        public void ActiveTarget_FallsBackWhenUndoRemovesItsZone() {
            AddZones("a", "b");
            var masks = _win._maskView;
            masks.activeMaskTarget = 1;
            masks.RememberActiveTarget();

            Undo.PerformUndo();
            Assert.AreEqual(1, _win.Session.zones.Count);
            Assert.AreEqual(0, masks.activeMaskTarget, "残ったゾーンへ移る");

            masks.RememberActiveTarget();
            Undo.PerformUndo();
            Assert.AreEqual(0, _win.Session.zones.Count);
            Assert.AreEqual(-1, masks.activeMaskTarget, "ゾーンが無ければ全ゾーン共通");
        }

        [Test]
        public void ActiveTarget_CommonStaysCommon() {
            AddZones("a");
            var masks = _win._maskView;
            masks.activeMaskTarget = -1;
            masks.RememberActiveTarget();
            Undo.PerformUndo();
            Assert.AreEqual(-1, masks.activeMaskTarget);
        }

        [Test]
        public void ChangeSourceTexture_UndoBringsBackTextureAndZones() {
            AddZones("服");
            var first = _win.SourceTexture;
            string otherPath = _assets.WritePng("other", TestAssets.Solid(W, H, new Color32(10, 20, 200, 255)), W, H);
            var other = AssetDatabase.LoadAssetAtPath<Texture2D>(otherPath);

            Undo.IncrementCurrentGroup();
            _win.SwitchSourceTexture(other);
            Undo.IncrementCurrentGroup();
            Assert.AreSame(other, _win.SourceTexture);
            Assert.AreEqual(0, _win.Session.zones.Count, "別のテクスチャの編集内容になる");

            Undo.PerformUndo();
            Assert.AreSame(first, _win.SourceTexture, "テクスチャが戻る");
            Assert.AreEqual(1, _win.Session.zones.Count, "ゾーンも戻る");

            string otherGuid = AssetDatabase.AssetPathToGUID(otherPath);
            foreach (var dir in new[] { SessionFileStore.CacheDir, MaskFileStore.CacheDir }) {
                if (!Directory.Exists(dir)) {
                    continue;
                }
                foreach (var f in Directory.GetFiles(dir, otherGuid + "*")) {
                    File.Delete(f);
                }
            }
        }

        [Test]
        public void SavedForm_KeepsTheOldFieldNames() {
            AddZones("控えに残る");
            // 0.3.x に戻したとき・文書を失ったときに読む控えは、今の中身を指している。
            string json = EditorJsonUtility.ToJson(_win);
            StringAssert.Contains("\"_session\"", json);
            StringAssert.Contains("控えに残る", json);
            StringAssert.Contains("\"sourceTexture\"", json);
            StringAssert.Contains("\"_boundRecipe\"", json);
        }

        [Test]
        public void MissingDocument_IsRebuiltFromTheSavedForm() {
            AddZones("控えから戻す");
            string json = EditorJsonUtility.ToJson(_win);
            var texture = _win.SourceTexture;

            // 0.3.x のレイアウト(文書が無く、控えだけがある)を読んだ状態を作る。
            var old = ScriptableObject.CreateInstance<IrocaWindow>();
            try {
                Object.DestroyImmediate(old.UndoTarget);
                EditorJsonUtility.FromJsonOverwrite(json.Replace("\"_document\"", "\"_documentGone\""), old);
                old.OnEnable();
                Assert.AreSame(texture, old.SourceTexture, "テクスチャは控えから");
                Assert.AreEqual(1, old.Session.zones.Count);
                Assert.AreEqual("控えから戻す", old.Session.zones[0].name, "ゾーンは控えから");
                Assert.AreEqual(HideFlags.HideAndDontSave, old.UndoTarget.hideFlags, "新しい文書を作る");
                Assert.AreNotSame(_win.UndoTarget, old.UndoTarget);
            } finally { Object.DestroyImmediate(old); }
        }

        [Test]
        public void Document_NeverHoldsMaskStrings() {
            Stroke(5);
            AddZones("服");
            Stroke(6);
            _win.SavePersistedSessionForCurrentTexture();

            string json = EditorJsonUtility.ToJson(_win.UndoTarget);
            StringAssert.DoesNotContain("R:", json, "Undo に載る文書にマスクの文字列が入った");
            Assert.IsEmpty(_win.Session.maskState.commonMaskBase64 ?? "");
        }

        [Test]
        public void Saving_WritesTheEditingMasks() {
            Stroke(5);
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());

            var saved = MaskFileStore.LoadMask(_tex, out bool unreadable);
            Assert.IsFalse(unreadable);
            Assert.IsNotNull(saved, "マスクがファイルに書かれていない");
            var fromFile = new MaskWorkspace();
            try {
                Assert.IsTrue(fromFile.DecodeFrom(saved));
                Assert.IsTrue(fromFile.Common.Get(5));
            } finally { fromFile.Clear(); }
        }

        [Test]
        public void Undo_OfAnEditWithoutMasks_DoesNotTouchTheMasks() {
            AddZones("服");
            Stroke(5);
            var layer = _win.Editing.Masks.Common;
            float before = _win.Session.zones[0].tolerance;

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(_win.UndoTarget, "Iroca Edit");
            _win.Session.zones[0].tolerance = before + 0.25f;
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();

            Undo.PerformUndo();
            Assert.AreEqual(before, _win.Session.zones[0].tolerance);
            Assert.AreSame(layer, _win.Editing.Masks.Common, "マスクの版は変わらないので触らない");
        }

        [Test]
        public void Undo_OfAVersionNoLongerInHistory_KeepsMasksAndEditingContinues() {
            Stroke(1);
            Stroke(2);
            _win.Editing.MaskHistory.Clear();   // 上限で手放した状態

            Undo.PerformUndo();
            Assert.IsTrue(_win.Editing.Masks.Common.Get(1) && _win.Editing.Masks.Common.Get(2), "戻せなければマスクはそのまま");

            Stroke(3);
            Assert.IsTrue(_win.Editing.Masks.Common.Get(3));
            Undo.PerformUndo();
            Assert.IsFalse(_win.Editing.Masks.Common.Get(3), "その後の編集は取り消せる");
            Assert.IsTrue(_win.Editing.Masks.Common.Get(2));
        }

        // 戻せない版へ同じテクスチャのまま Undo すると、ゾーンは戻るのにマスクは新しいまま。今のゾーンに無いゾーンのマスクは外す
        // (残すと、消えたゾーンのマスクが保存され、同じゾーンが戻ると何も知らせずにまた適用される)。
        [Test]
        public void UndoToMissingMaskVersion_DropsMasksOfZonesThatAreGone() {
            AddZones("a");
            string a = _win.Session.zones[0].id;
            ApplyToMask(a, MaskRegionOp.DontPaintHere, 1);
            AddZones("b");
            string b = _win.Session.zones[1].id;
            ApplyToMask(b, MaskRegionOp.DontPaintHere, 2);
            _win.Editing.MaskHistory.Clear();   // 上限で手放した状態

            Assert.IsFalse(_win.MaskUndoTooOld, "テストの前提: 帯は出ていない");
            Undo.PerformUndo();   // b のマスク(戻せない)
            Assert.IsTrue(_win.MaskUndoTooOld, "戻せなかったことを窓の帯で知らせない");
            Undo.PerformUndo();   // b の追加
            Assert.AreEqual(1, _win.Session.zones.Count, "テストの前提: ゾーンは戻る");
            Assert.IsFalse(ZoneExcludes(b, 2) || _win.Editing.Masks.Layer(false, b) != null, "消えたゾーンのマスクが残っている");
            Assert.IsTrue(ZoneExcludes(a, 1), "残っているゾーンのマスクまで外した");
            Assert.IsTrue(_win.MaskUndoTooOld, "帯が消えた");
            Assert.IsTrue(_win.SavePersistedSessionForCurrentTexture());
            StringAssert.DoesNotContain(b, File.ReadAllText(Path.Combine(MaskFileStore.CacheDir, _guid + ".iroca-mask.json")),
                "消えたゾーンのマスクを保存した");

            ApplyToMask(a, MaskRegionOp.DontPaintHere, 3);
            Assert.IsFalse(_win.MaskUndoTooOld, "マスクを直したら帯は消える");
            Undo.PerformUndo();
            Assert.IsFalse(_win.MaskUndoTooOld, "直した後の Undo は戻せる");
            Assert.IsFalse(ZoneExcludes(a, 3));
            Assert.IsTrue(ZoneExcludes(a, 1));
        }

        [Test]
        public void ClosingTheWindow_ReturnsTheMaskHistory() {
            long before = IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask);
            var win = ScriptableObject.CreateInstance<IrocaWindow>();
            win.Editing.Masks.Reset(W, H);
            Undo.IncrementCurrentGroup();
            win._maskView.BeginStroke();
            win.Editing.Masks.WritableCommon().Set(1, true);
            win._maskView.EndStroke();
            Assert.Greater(IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask), before);
            Object.DestroyImmediate(win);
            Assert.AreEqual(before, IrocaNativeMemory.LiveBytesOf(NativeUsage.Mask), "閉じたら履歴も返す");
        }

        [Test]
        public void ClosingTheWindow_DestroysItsDocument() {
            var win = ScriptableObject.CreateInstance<IrocaWindow>();
            var doc = win.UndoTarget;
            Assert.IsTrue(doc != null);
            Object.DestroyImmediate(win);
            Assert.IsTrue(doc == null, "閉じたら文書も手放す");
        }

        // 通知の 1 行の上限(全角の文字数)。縮んでも読める大きさでウィンドウに収まる長さをウィンドウの幅から決め、
        // 狭すぎ・広すぎのウィンドウでは下限・上限で止める。
        [Test]
        public void NotificationLineUnits_FollowTheWindowWidth() {
            Assert.AreEqual(17f, NotificationText.LineUnits(420f));
            Assert.AreEqual(23f, NotificationText.LineUnits(500f));
            Assert.AreEqual(38f, NotificationText.LineUnits(728f));
            Assert.AreEqual(56f, NotificationText.LineUnits(1000f));
            Assert.AreEqual((float)NotificationText.MinLineUnits, NotificationText.LineUnits(200f));
            Assert.AreEqual((float)NotificationText.MaxLineUnits, NotificationText.LineUnits(3000f));
        }

        // 出しておく長さ: 短い知らせは 4 秒のまま、長い知らせは文の長さで延ばし、上限で止める。英語(半角)は半分に数える。
        [Test]
        public void NotificationSeconds_GrowWithTheText() {
            Assert.AreEqual(NotificationText.MinReadSeconds, NotificationText.ReadSeconds(null));
            Assert.AreEqual(NotificationText.MinReadSeconds, NotificationText.ReadSeconds("塗りました（Ctrl+Z で戻せます）"));
            Assert.AreEqual(6.0, NotificationText.ReadSeconds(new string('あ', 60)), 1e-6);
            Assert.AreEqual(6.0, NotificationText.ReadSeconds(new string('a', 120)), 1e-6);
            Assert.AreEqual(NotificationText.MaxReadSeconds, NotificationText.ReadSeconds(new string('あ', 400)));
        }

        // プレビューの別ウィンドウが見えているとき、知らせは見ている方に 1 つだけ出す: 本体・マスク編集を操作していればこれまでどおり本体、
        // そうでないか本体が裏のタブならプレビュー。
        [Test]
        public void Notification_GoesToTheWindowInUse() {
            Assert.IsFalse(IrocaWindow.NotifiesInPreviewWindow(mainShown: true, mainInUse: true));
            Assert.IsTrue(IrocaWindow.NotifiesInPreviewWindow(mainShown: true, mainInUse: false));
            Assert.IsTrue(IrocaWindow.NotifiesInPreviewWindow(mainShown: false, mainInUse: true), "見えていない本体に出す");
        }

        // 収まる文はそのまま。元の改行は残す。
        [Test]
        public void NotificationWrap_KeepsShortLinesAndNewlines() {
            const string text = "プリセットを読み込みました（Ctrl+Z で戻せます）";
            Assert.AreEqual(text, NotificationText.Wrap(text, 1000f));
            Assert.AreEqual(text, NotificationText.Wrap(text, 728f));
            // 前からある 1 行の知らせは、幅 728 のウィンドウでは折らない(少し縮んで出る、前と同じ見た目)。
            const string onlyThis = "「ゾーン 1」は、この部分だけを塗るようにしました（Ctrl+Z で戻せます）";
            Assert.AreEqual(onlyThis, NotificationText.Wrap(onlyThis, 728f));
            Assert.AreEqual("あいう\nえお", NotificationText.Wrap("あいう\nえお", 420f));
            Assert.AreEqual("", NotificationText.Wrap("", 420f));
            Assert.IsNull(NotificationText.Wrap((string)null, 420f));
        }

        // 長い行は上限で折る。文字は落とさず、行の頭に句読点・閉じかっこ、行の終わりに開きかっこを置かない。
        [Test]
        public void NotificationWrap_BreaksLongJapaneseLinesWithinTheLimit() {
            const string text = "ほかの部分も塗るときは、そこを右クリックして「ここも塗る」を選んでください（もう一度「この部分だけ塗る」を使うと置き換わります）";
            foreach (float width in new[] { 420f, 500f, 728f }) {
                string wrapped = NotificationText.Wrap(text, width);
                var lines = wrapped.Split('\n');
                Assert.Greater(lines.Length, 1, $"幅 {width} で折られていない");
                Assert.AreEqual(text, wrapped.Replace("\n", ""), "折るときに文字を落とした");
                foreach (var line in lines) {
                    Assert.LessOrEqual(line.Length, NotificationText.LineUnits(width), $"幅 {width} で長すぎる行: {line}");
                    Assert.IsFalse("、。）」".IndexOf(line[0]) >= 0, $"行の頭に句読点・閉じかっこ: {line}");
                    Assert.IsFalse("（「".IndexOf(line[line.Length - 1]) >= 0, $"行の終わりに開きかっこ: {line}");
                }
            }
        }

        // 読点・句点の後で折れるなら、そこで折る。
        [Test]
        public void NotificationWrap_PrefersBreakingAfterPunctuation() {
            // 幅 420 の上限は 17 文字。上限で折ると「…さ、しすせそた」だが、読点の後で折る。
            const string text = "あいうえおかきくけこさ、しすせそたちつてとなにぬね";
            Assert.AreEqual("あいうえおかきくけこさ、", NotificationText.Wrap(text, 420f).Split('\n')[0]);
            // 開きかっこの前でも折る。
            Assert.AreEqual("あいうえおかきくけこさ", NotificationText.Wrap("あいうえおかきくけこさ（しすせそたちつ）", 420f).Split('\n')[0]);
        }

        // 英語は空白で折り、単語の途中で折らない。
        [Test]
        public void NotificationWrap_BreaksEnglishAtSpaces() {
            const string text = "To paint another part too, right-click it and choose \"Paint here too\" (using \"Paint only this part\" again replaces the part)";
            string wrapped = NotificationText.Wrap(text, 420f);
            var lines = wrapped.Split('\n');
            Assert.Greater(lines.Length, 1);
            Assert.AreEqual(text, string.Join(" ", lines), "空白の所だけで折る");
            foreach (var line in lines) {
                Assert.AreEqual(line.Trim(), line);
            }
        }
    }
}
