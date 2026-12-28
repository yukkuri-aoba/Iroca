// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.IO;
using UnityEngine;

namespace Iroca {
    public partial class IrocaWindow {
        // 編集状態の持ち主(ゾーン・設定・テクスチャ・レシピ)。Undo の対象もこれ(IrocaEditingDocument の説明)。
        [SerializeField] private IrocaEditingDocument _document;

        // 上の 3 つの、保存の控え。名前を変えると利用者の作業状態がレイアウトから戻らないので残す。ウィンドウのコードは
        // ここを読み書きしない(SourceTexture・Session・Doc を使う。test_window_document_mirror が見る)。保存の直前に文書の
        // 中身を指し直し(写さない)、文書が無いとき(エディタの起動後・0.3.x から入れ替えた直後)はここから文書を作る。
        [SerializeField] private Texture2D sourceTexture;
        [SerializeField] private IrocaSessionState _session = IrocaSessionState.CreateDefault();
        [SerializeField] private IrocaRecipe _boundRecipe;

        // 編集中の文書の中身。閉じた後は作り直さない(閉じた後に走る処理が、読むだけで文書を作らないように)。
        private IrocaEditingDocument Doc {
            get {
                if (_document == null && this != null) {
                    _document = IrocaEditingDocument.Create(_session, sourceTexture, _boundRecipe);
                    if (_editing != null) {
                        _editing.Document = _document;
                    }
                }
                return _document;
            }
        }

        internal Texture2D SourceTexture {
            get => Doc.sourceTexture;
            set {
                Doc.sourceTexture = value;
                _editedTexture = value;
            }
        }
        internal IrocaSessionState Session { get => Doc.session; private set => Doc.session = value; }

        /// <summary>編集を Undo に記録する先。</summary>
        internal Object UndoTarget => Doc;

        // いま編集しているテクスチャとレシピ。Undo は文書を直に書き戻す(ここを通らない)ので、これと比べて何が戻ったかを知る。
        [System.NonSerialized] private Texture2D _editedTexture;
        [System.NonSerialized] private IrocaRecipe _editedRecipe;
        // 登録と自動化が新しく作った結び付き。編集内容ではないので、それより前の記録まで Undo で戻っても外さない(外れると、以後の
        // 編集はレシピに入らない)。「いろかで開く」の結び替えは読み込みと一緒に戻すので、ここには入れない(外さないと、開く前の内容で
        // レシピを上書きする)。開いた後の登録・自動化の読み直しも、既に結び付いていたレシピなら入れない(同じ理由)。
        // ドメインリロードの後の Undo でも見るので直列化する(文書でなくウィンドウにあるので Undo では戻らない)。
        [SerializeField] private IrocaRecipe _recipeKeptOverUndo;

        private void BindRecipe(IrocaRecipe recipe) {
            Doc.boundRecipe = recipe;
            _editedRecipe = recipe;
            if (recipe != null) {
                SessionPersistence.RememberBoundRecipe(SourceTexture, recipe);
                // 登録で新しいレシピのファイルができた時点(まだ結び付いていない)で数えた「結び付いていないレシピ」を取り消す。残すと、
                // 登録した直後のウィンドウに「どのレシピにも結び付いていない」と出続ける。
                SetUnboundRecipeCount(0);
            }
        }

        private void RememberEditedTarget() {
            _editedTexture = Doc.sourceTexture;
            _editedRecipe = Doc.boundRecipe;
        }

        // ドメインリロードで控えに残った複製を手放す(次の保存の直前に指し直す)。0.3.x の控えにはマスクの文字列が入っているが、
        // マスクはこの後ファイルから読むので、文書には持たない。
        private void AdoptDocumentAfterEnable() {
            _session = Doc.session;
            _session.maskState = new MaskState();
        }

        private void ReleaseDocument() {
            if (_document == null) {
                return;
            }
            UnityEditor.Undo.ClearUndo(_document);
            DestroyImmediate(_document);
        }

        // ─────────────── マスクの履歴の退避 ───────────────
        // ヒープの外の履歴は再読み込みで消えるが、Unity 6 では文書の Undo の記録は残るので(2022.3 は捨てる。UndoReloadScenario)、
        // 再読み込みの前にファイルへ退避して読み戻す。読めなければマスクはファイルの最新のままで、前の版へ Undo したときに知らせる。

        private static string MaskHistorySpillDirectory =>
            Path.Combine(Path.GetDirectoryName(Application.dataPath), "Library", "Iroca", "MaskHistory");

        private string MaskHistorySpillPath => Path.Combine(MaskHistorySpillDirectory, GetInstanceID() + ".bin");

        // エディタを起動してから最初に有効になったウィンドウが、前の起動の残りを掃除する。退避のファイルの名前はウィンドウの instanceID で、
        // 起動のたびに変わる。再読み込みの途中でエディタが落ちると、次の起動では自分のファイルとして見つけられず、
        // 誰も消さなかった(1 つ最大 256MB)。
        private static void SweepStaleSpillsOnce() {
            if (UnityEditor.SessionState.GetBool(IrocaPrefs.MaskHistorySwept, false)) {
                return;
            }
            UnityEditor.SessionState.SetBool(IrocaPrefs.MaskHistorySwept, true);
            var editorStartedUtc = System.DateTime.UtcNow.AddSeconds(-UnityEditor.EditorApplication.timeSinceStartup);
            MaskHistory.DeleteSpillsOlderThan(MaskHistorySpillDirectory, editorStartedUtc);
        }

        private void SpillMaskHistoryBeforeReload() {
            if (_editing == null) {
                return;
            }
            string path = MaskHistorySpillPath;
            try { _editing.MaskHistory.SaveTo(path); } catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException) {
                IrocaLog.Warning(LogText.MaskUndoNotKept, e);
                DeleteSpill(path);
            }
        }

        // 退避のファイルは読んだら消す。エディタの起動後の最初の有効化なら、落ちたときの残りなので読まない。
        private void RestoreMaskHistoryAfterReload(bool firstSinceEditorStart) {
            SweepStaleSpillsOnce();
            string path = MaskHistorySpillPath;
            if (!File.Exists(path)) {
                return;
            }
            if (!firstSinceEditorStart && !Editing.MaskHistory.LoadFrom(path)) {
                IrocaLog.Warning(LogText.MaskUndoNotKept);
            }
            DeleteSpill(path);
        }

        private static void DeleteSpill(string path) {
            try { File.Delete(path); } catch (System.Exception e) when (e is IOException || e is System.UnauthorizedAccessException) { }
        }

        // 読み込みスレッドから呼ばれることがあるので Unity の API を使わない(参照を指し直すだけ。文書が破棄された後でも読める)。
        void ISerializationCallbackReceiver.OnBeforeSerialize() {
            var doc = _document;
            if (ReferenceEquals(doc, null)) {
                return;
            }
            sourceTexture = doc.sourceTexture;
            _session = doc.session;
            _boundRecipe = doc.boundRecipe;
        }

        void ISerializationCallbackReceiver.OnAfterDeserialize() { }
    }
}
