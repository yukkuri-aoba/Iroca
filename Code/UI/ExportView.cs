// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 書き出し(「適用して保存」)の UI 描画と PNG 書き出しを担当する。
    /// プレビュー生成・プリセット管理・マスク編集には関与しない。
    /// </summary>
    [System.Serializable]
    internal class ExportView {
        public bool saveAsNewFile = true;
        public string newFileName = "";
        public bool inheritImportSettings = true;
        // NDMF があるときの「テクスチャとして書き出す」の開閉。主は非破壊の登録なので既定は閉じる。
        public bool textureExportFoldout;

        [System.NonSerialized] private IrocaWindow _host;

        // シーンで「このテクスチャを書き出した画像」を使っているマテリアルの数(非破壊へ移る案内に使う)。
        // 数えるのはシーンの全 Renderer の走査なので、テクスチャ・書き出し物の顔ぶれ・シーンの Renderer が変わったときと、
        // 2 秒ごと(マテリアルの中身の差し替えは通知に出ないため)に数え直す。書き出し物が 1 つも無ければ数えない。
        // 数え直すのは Layout のときだけ(同じ描画の Layout と Repaint で表示が食い違うと GUILayout が崩れる)。
        [System.NonSerialized] private Texture2D _exportUsersFor;
        [System.NonSerialized] private HashSet<Texture> _exportUsersTargets;
        [System.NonSerialized] private int _exportUsersScene;
        [System.NonSerialized] private double _exportUsersAt;
        [System.NonSerialized] private int _exportUsersCount;

        // 直近のエラー。ShowNotification はウィンドウ右下に数秒出て消えるので、席を外していた
        // ユーザーには「押したのに保存されていない」だけが残っていた。消えない表示を欄内に置き、
        // 「閉じる」で明示的に消してもらう（内容は Console にも残る）。
        [SerializeField] private string _lastError;
        // 直近に書き出したファイルのプロジェクト相対パス（Assets/ 配下でないときは null）。
        // 保存後に Project ウィンドウで選択・表示する導線に使う。
        [SerializeField] private string _lastSavedAssetPath;

        // メインスレッドで pixels を取得し、PixelProcessor 計算 + PNG エンコードを
        // Task.Run(バックグラウンド)で実行する。完了後、メインスレッドでは書き込みと AssetDatabase 操作のみ。
        // (旧: エンコード/書き込みもメインスレッドで行い 4K で終了時にフリーズしていた)
        [System.NonSerialized] private readonly PreviewJob<ExportPayload> _exportJob = new PreviewJob<ExportPayload>();
        [System.NonSerialized] private readonly PreviewJobProgress _exportProgress = new PreviewJobProgress();

        private struct ExportPayload {
            public string outputPath;
            public string srcPath;
            public bool inheritImportSettings;
            // エンコード済み PNG(ヒープの外。apply か discard で手放す)。ディスクへの書き込みは apply(メインスレッド)で行う。
            // BG で書くと「ファイルは書けたがキャンセルで apply が走らない」中途半端な状態
            // (ImportAsset も InvalidateSourceAndRepaint も未実行)が作れてしまうため。
            public Unity.Collections.NativeArray<byte> png;
        }

        /// <summary>エクスポート処理中。true の間はウィンドウ全体を Disabled に。</summary>
        public bool IsExporting => _exportJob.IsRunning;

        /// <summary>進捗バーに出している進み(%)。ウィンドウはこれが変わったときだけ描き直す(IrocaWindow.TickRepaintWatch)。</summary>
        internal int ProgressPercent => Mathf.RoundToInt(_exportProgress.Value * 100f);

        public void Initialize(IrocaWindow host) {
            _host = host;
        }

        public void Dispose() {
            // 窓を閉じると書き込みの予定も消える。黙って失わないよう Console に残す。
            if (_exportJob.IsRunning) {
                Debug.LogWarning("[Iroca] " + Localization.ExportDiscardedByClose);
            }
            _exportJob.Dispose();
        }

        /// <summary>直近のエラー(欄に残している文)。無ければ null か空。</summary>
        internal string LastError => _lastError;

        /// <summary>
        /// スクリプトの再読み込みが始まるときに呼ぶ。書き込みはメインスレッドへ戻ってから行うが、戻る予定は再読み込みで消えるので、
        /// 走っている書き出しは止めて知らせる(知らせないと、ファイルが書かれないまま何も出ない)。文は保存されるので再読み込みの後も残る。
        /// </summary>
        internal void CancelForReload() {
            if (!_exportJob.IsRunning) {
                return;
            }
            _exportJob.Cancel();
            _lastError = Localization.ExportInterruptedByReload;
            Debug.LogWarning("[Iroca] " + _lastError);
            // 届いている結果(エンコード済みの PNG)を手放す。
            PreviewJobMainThread.Drain();
        }

        // 並びと高さは GetSectionHeight と対で保つ(食い違うとエクスポート欄が画面外へ押し出される)。
        //
        // この欄はウィンドウの下端に固定で出続けるので、行を少なくする(2026-11-18)。見出しは実行ボタンの行のラベルにし
        // (以前は見出しの行と大きなボタンの行で 2 行)、書き出しの設定は 2 行にまとめる(以前は 4〜5 行)。
        public void DrawExportSection() {
#if IROCA_NDMF_PRESENT
            // 非破壊(NDMF)が主: 元のテクスチャを書き換えず、アバターのビルド時にだけ差し替える。
            // テクスチャへの書き出しは、配布する衣装や NDMF を使わない場面のために畳んで残す。
            EditorGUI.BeginDisabledGroup(_host.SourceTexture == null);
            if (HeadingButtonRow(Localization.StepPrefixExport + Localization.ApplyToAvatar, RegisterContent)) {
                _host.RegisterToAvatar();
            }
            DrawRegisterDetails();
            textureExportFoldout = EditorGUILayout.Foldout(textureExportFoldout,
                TempContent.Of(Localization.ExportAsTexture, Localization.ExportAsTextureTooltip), true);
            if (textureExportFoldout) {
                DrawTextureExportOptions();
                if (GUILayout.Button(ApplyAndSaveContent)) {
                    ApplyRecolor();
                }
            }
#else
            // 外側の DisabledScope（IrocaWindow.OnGUI で囲まれる）を壊さないよう、
            // GUI.enabled の直接代入ではなく BeginDisabledGroup を使う。
            EditorGUI.BeginDisabledGroup(_host.SourceTexture == null);
            if (HeadingButtonRow(Localization.StepPrefixExport + Localization.Export, ApplyAndSaveContent)) {
                ApplyRecolor();
            }
            DrawTextureExportOptions();
            // NDMF が無いので非破壊の登録は使えない。理由の案内の右に登録のボタンを置く(押すと、使えない理由と直し方を出す)。
            if (NdmfNoticeCompact()) {
                // 狭い窓: 全文を横並びで出すと細い欄で何行にも折り返し、窓の半分ほどを取っていた(2026-11-27)。短い文を全幅で
                // 出し、全文はツールチップに回す(枠の上に、イベントを取らない透明なラベルを重ねる)。ボタンは下の行に置く。
                EditorGUILayout.HelpBox(Localization.NdmfUnavailableShort, MessageType.Warning);
                GUI.Label(GUILayoutUtility.GetLastRect(), TempContent.Of("", NdmfUnavailableText), GUIStyle.none);
                if (GUILayout.Button(RegisterContent)) {
                    _host.RegisterToAvatar();
                }
            } else if (NoticeBox.Draw(NdmfUnavailableText, MessageType.Warning, RegisterColumnWidth(), RegisterContent) == 0) {
                _host.RegisterToAvatar();
            }
            DrawRegisterDetails();
#endif
            EditorGUI.EndDisabledGroup();

            // 直近のエラー（消えない表示）。書き出し欄を畳んでも見えるよう外に置く。テクスチャを閉じた後も「閉じる」を押せるよう、
            // テクスチャが無いときの無効の範囲にも入れない。
            if (!string.IsNullOrEmpty(_lastError)) {
                EditorGUILayout.HelpBox(_lastError, MessageType.Error);
                if (GUILayout.Button(TempContent.Of(Localization.DismissError, Localization.DismissErrorTooltip))) {
                    _lastError = null;
                }
            }
        }

        /// <summary>
        /// 編集するテクスチャが替わった(切り替え・閉じる・Undo で戻った)ときに呼ぶ。直近のエラーと「Project で表示」の行き先は
        /// 前のテクスチャの書き出しのものなので捨てる(残すと、別のテクスチャを開いても前のエラーが出続ける)。
        /// </summary>
        internal void OnSourceTextureChanged() {
            _lastError = null;
            _lastSavedAssetPath = null;
        }

        private static GUIContent RegisterContent =>
            TempContent.Of(Localization.RegisterNonDestructive, Localization.RegisterNonDestructiveTooltip);

        private static GUIContent ApplyAndSaveContent =>
            TempContent.Of(Localization.ApplyAndSave, Localization.ApplyAndSaveTooltip);

        [System.NonSerialized] private static GUIStyle s_headingStyle;

        // 見出しの文字(太字)を行の高さの中ほどに置く。
        private static GUIStyle HeadingStyle {
            get {
                if (s_headingStyle == null) {
                    s_headingStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleLeft };
                }
                return s_headingStyle;
            }
        }

        /// <summary>
        /// 「④ …」の見出しを左のラベルの列に、主の操作のボタンを残りの幅に置いた 1 行。ボタンが押されたら true。
        /// ラベルの列は設定行と同じ幅(見出しが入りきらなければ見出しの幅)なので、下の設定行と左右の端がそろう。
        /// </summary>
        private static bool HeadingButtonRow(string heading, GUIContent button) {
            var row = EditorGUILayout.GetControlRect(false, PrimaryButtonHeight);
            var headingContent = TempContent.Of(heading);
            float labelW = HeadingLabelWidth(headingContent);
            GUI.Label(new Rect(row.x, row.y, labelW, row.height), headingContent, HeadingStyle);
            return GUI.Button(new Rect(row.x + labelW, row.y, Mathf.Max(0f, row.width - labelW), row.height), button);
        }

        private static float HeadingLabelWidth(GUIContent heading) =>
            Mathf.Max(EditorGUIUtility.labelWidth, Mathf.Ceil(HeadingStyle.CalcSize(heading).x) + 4f);

        /// <summary>
        /// テクスチャへの書き出しの設定を 2 行で描く。1 行目は「新規ファイルとして保存」とファイル名、2 行目は
        /// 「インポート設定を引き継ぐ」と書き出し先を開くボタン。ファイル名の欄は新規ファイルにしないときも消さずに
        /// 無効にする(出し入れで欄の高さが変わると、上の設定列とプレビューが上下に跳ねる)。
        /// </summary>
        private void DrawTextureExportOptions() {
            var saveAsNewContent = TempContent.Of(Localization.SaveAsNewFile, Localization.SaveAsNewFileTooltip);
            var inheritContent = TempContent.Of(Localization.InheritImportSettings, Localization.InheritImportSettingsTooltip);
            // トグルの列はラベルの列と同じ幅で、文言が入りきらなければ文言の幅まで広げる。
            float toggleW = Mathf.Max(EditorGUIUtility.labelWidth, Mathf.Ceil(Mathf.Max(
                EditorStyles.label.CalcSize(saveAsNewContent).x,
                EditorStyles.label.CalcSize(inheritContent).x)) + ToggleBoxWidth);

            var row = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            saveAsNewFile = EditorGUI.ToggleLeft(new Rect(row.x, row.y, toggleW, row.height), saveAsNewContent, saveAsNewFile);
            var nameRect = new Rect(row.x + toggleW, row.y, Mathf.Max(0f, row.width - toggleW), row.height);
            using (new EditorGUI.DisabledScope(!saveAsNewFile)) {
                newFileName = EditorGUI.TextField(nameRect, newFileName);
            }
            // 欄の名前(「ファイル名」)は書かず、説明はツールチップで出す(欄の上に、イベントを取らない透明なラベルを重ねる)。
            GUI.Label(nameRect, TempContent.Of("", Localization.FileNameTooltip), GUIStyle.none);
            // 入れた名前を作り替えて保存するときだけ、保存される名前を欄の下に出す(高さは TextureExportOptionsHeight と対)。
            string savedName = SavedNameHint();
            if (savedName != null) {
                var hintRow = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
                EditorGUI.LabelField(new Rect(hintRow.x + toggleW, hintRow.y, Mathf.Max(0f, hintRow.width - toggleW), hintRow.height),
                    Localization.SavedFileName(savedName), EditorStyles.miniLabel);
            }

            EditorGUILayout.BeginHorizontal();
            inheritImportSettings = EditorGUILayout.ToggleLeft(inheritContent, inheritImportSettings, GUILayout.Width(toggleW));
            if (GUILayout.Button(TempContent.Of(Localization.OpenFolder, Localization.OpenFolderTooltip))) {
                string path = AssetDatabase.GetAssetPath(_host.SourceTexture);
                if (!string.IsNullOrEmpty(path)) {
                    EditorUtility.RevealInFinder(path);
                }
            }
            // 保存後に Unity 内で書き出し先へ辿り着く導線。「フォルダを開く」は OS の
            // ファイルマネージャを開くだけで、マテリアルへ差し替える作業には使えなかった。
            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_lastSavedAssetPath))) {
                if (GUILayout.Button(TempContent.Of(Localization.RevealInProject, Localization.RevealInProjectTooltip))) {
                    RevealLastSavedInProject();
                }
            }
            EditorGUILayout.EndHorizontal();

            // ソロ表示はプレビュー専用。保存すると全ゾーンが適用されるので、
            // 「見えているもの＝保存されるもの」でないことをここで明示する。
            if (_host.SoloZone != null) {
                EditorGUILayout.HelpBox(Localization.ExportSoloWarning, MessageType.Info);
            }
        }

        // ToggleLeft のチェックの箱と文言の間の分(文言の幅に足す)。
        private const float ToggleBoxWidth = 20f;

        /// <summary>非破壊(NDMF)の登録の付属: 保存先のレシピ・影の色の設定・書き出した画像を使うマテリアルの案内。</summary>
        private void DrawRegisterDetails() {
            var bound = _host.BoundRecipe;
            if (bound != null) {
                // 表示だけ(差し替えは「いろかで開く」で行う。ここでドロップされても結び付けない)。
                using (new EditorGUI.DisabledScope(true)) {
                    EditorGUILayout.ObjectField(TempContent.Of(Localization.BoundRecipe, Localization.BoundRecipeTooltip),
                        bound, typeof(IrocaRecipe), false);
                }
                // 読めないレシピ(新しい版のいろかで作られた・壊れた)には保存も登録もしないので、そう知らせる。
                if (BoundRecipeUnreadable(bound)) {
                    EditorGUILayout.HelpBox(Localization.BoundRecipeUnreadable, MessageType.Warning);
                }
            }
            // lilToon の影の色を変更先カラーに合わせるか(合わせられるマテリアルがあるときだけ出る)。設定は登録先の
            // 「Iroca Recolor」が持つので、登録のボタンの下に置く。
            _host.DrawShadowMatchToggle();
            // 以前書き出した画像をマテリアルに差していると非破壊が効かないので、登録で戻せることを知らせる。
            int exportUsers = ExportUsersCount();
            if (exportUsers > 0) {
                EditorGUILayout.HelpBox(string.Format(Localization.ExportUsersHintFormat, exportUsers), MessageType.Info);
            }
        }

        /// <summary>直近に書き出したテクスチャを Project ウィンドウで選択・表示する。</summary>
        private void RevealLastSavedInProject() {
            if (string.IsNullOrEmpty(_lastSavedAssetPath)) {
                return;
            }
            var asset = AssetDatabase.LoadAssetAtPath<Texture2D>(_lastSavedAssetPath);
            if (asset == null) {
                // 保存後に消された／移動された。導線を残しておくと押しても無反応になるので畳む。
                _lastSavedAssetPath = null;
                return;
            }
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }

        public void SetSourceTextureBaseName(string baseNameWithoutExtension) {
            newFileName = baseNameWithoutExtension + PathUtils.RecoloredSuffix;
        }

        // 主の操作(登録・適用して保存)のボタンの高さ。見出しと同じ行に置くので、ふつうのボタンより少しだけ高くして目立たせる
        // (以前は見出しの下に 32 の高さで置いていた)。
        private const float PrimaryButtonHeight = 24f;

        /// <summary>
        /// エクスポートセクションの描画想定高さを返す。
        /// IrocaWindow の横並びレイアウトで「上部 + プレビュー領域」の高さ計算に使う。
        /// DrawExportSection と同じ並び・同じ条件で足し合わせる。
        /// </summary>
        public float GetSectionHeight() {
            float lineH = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;

            float h = PrimaryButtonHeight + EditorGUIUtility.standardVerticalSpacing;   // 見出しと主の操作の行
#if IROCA_NDMF_PRESENT
            h += RegisterDetailsHeight();
            h += lineH;               // 「テクスチャとして書き出す」の折りたたみ
            if (textureExportFoldout) {
                h += TextureExportOptionsHeight();
                h += lineH;           // 適用して保存
            }
#else
            h += TextureExportOptionsHeight();
            if (NdmfNoticeCompact()) {
                h += NoticeBox.HelpBoxHeight(Localization.NdmfUnavailableShort, MessageType.Warning, EditorGUIUtility.currentViewWidth)
                    + NoticeBox.ButtonLineHeight();
            } else {
                h += NoticeBox.Height(NdmfUnavailableText, MessageType.Warning, RegisterColumnWidth(), 1,
                    EditorGUIUtility.currentViewWidth) + EditorGUIUtility.standardVerticalSpacing;
            }
            h += RegisterDetailsHeight();
#endif
            if (!string.IsNullOrEmpty(_lastError)) {
                // エラー HelpBox +「閉じる」ボタン。エラーの文は長く(パスを含む)、狭い窓では何行にも折り返すので、文で測る
                // (固定の 40 では足りず、「閉じる」が窓の下で切れうる)。
                h += HelpBoxHeight(_lastError) + lineH;
            }
            return h;
        }

        private float TextureExportOptionsHeight() {
            float lineH = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
            float h = lineH * 2f;     // 新規ファイル＋ファイル名 / インポート設定＋フォルダを開く・Project で表示
            if (SavedNameHint() != null) {
                h += lineH;           // 保存される名前
            }
            // HelpBox は内容と幅で高さが変わるので、文で測る(HelpBoxHeight)。
            if (_host != null && _host.SoloZone != null) {
                h += HelpBoxHeight(Localization.ExportSoloWarning);   // ソロ表示中の注意
            }
            return h;
        }

        // 新規ファイルの名前を作り替える(拡張子を外す・使えない文字を直す・空なら既定の名前)ときの、保存される名前。そのままなら null。
        private string SavedNameHint() {
            if (!saveAsNewFile) {
                return null;
            }
            return SavedNameHintFor(newFileName);
        }

        // 入れた名前と保存される名前が違うときだけ、保存される名前を返す。前後の空白は無視する。
        // 拡張子まで入れた名前(foo.png)は、そのまま保存されるので出さない(大小が違う foo.PNG は出す)。
        internal static string SavedNameHintFor(string newFileName) {
            string saved = ExportPipeline.NewFileName(newFileName);
            string typed = (newFileName ?? "").Trim();
            return saved == typed + ".png" || saved == typed ? null : saved;
        }

        private float RegisterDetailsHeight() {
            float lineH = EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing;
            float h = 0f;
            if (_host != null && _host.BoundRecipe != null) {
                h += lineH;           // 保存先のレシピ
                if (BoundRecipeUnreadable(_host.BoundRecipe)) {
                    h += HelpBoxHeight(Localization.BoundRecipeUnreadable);
                }
            }
            if (_host != null && _host.HasShadowMatchToggle()) {
                h += lineH;           // 影の色を変更先カラーに合わせる
            }
            int exportUsers = ExportUsersCount();
            if (exportUsers > 0) {      // 書き出した画像を使うマテリアルの案内
                h += HelpBoxHeight(string.Format(Localization.ExportUsersHintFormat, exportUsers));
            }
            return h;
        }

#if !IROCA_NDMF_PRESENT
        private static string NdmfUnavailableText => Localization.NdmfUnavailable(NdmfSupport.State);

        // NDMF が無いときの案内の右に置く登録のボタンの列の幅(文言が入りきる幅)。上部の案内の列の幅
        // (NoticeBox.ColumnWidth)には入れない。あちらはテクスチャ欄の下の案内どうしで幅をそろえるためのもの。
        private static float RegisterColumnWidth() => Mathf.Ceil(GUI.skin.button.CalcSize(RegisterContent).x);

        // NDMF の案内を短い文にする境の行数。既定の窓(728pt)では日英とも 3 行で、全文のまま出す。
        private const float NdmfNoticeMaxFullLines = 3.5f;

        // 案内を登録のボタンと横に並べると本文が何行にも折り返す(狭い窓)か。描くときと高さの見積もりで同じ幅を使う。
        private static bool NdmfNoticeCompact() =>
            NoticeBox.TextLines(NdmfUnavailableText, MessageType.Warning, RegisterColumnWidth(),
                EditorGUIUtility.currentViewWidth) > NdmfNoticeMaxFullLines;
#endif

        // 長い HelpBox は縦並び(狭幅)では 3 行以上に折り返すので固定の 40 では足りない。
        // ウィンドウ幅からアイコンと余白ぶんを引いた幅で実測し、40 を下限にする。
        private static float HelpBoxHeight(string text) {
            float textW = Mathf.Max(100f, EditorGUIUtility.currentViewWidth - 60f);
            float measured = EditorStyles.helpBox.CalcHeight(TempContent.Of(text), textW);
            return Mathf.Max(40f, measured) + EditorGUIUtility.standardVerticalSpacing;
        }

        // 保存先のレシピを読めるか。描画のたびに JSON(マスク込み)を読まないよう、中身が変わったときだけ読み直す。
        [System.NonSerialized] private readonly RecipeSummaryCache _boundSummary = new RecipeSummaryCache();

        private bool BoundRecipeUnreadable(IrocaRecipe bound) {
            if (bound == null || string.IsNullOrEmpty(bound.sessionJson)) {
                return false;
            }
            // 窓が自分で読んだ・書いた中身そのものなら読める。保存のたびにレシピの文字列は別物になるので、これを見ないと、
            // 保存のたびに中身を解析し直すことになる。
            if (bound.formatVersion <= IrocaRecipe.CurrentFormatVersion && SessionPersistence.IsSyncedReference(bound)) {
                return false;
            }
            return !_boundSummary.Readable(bound);
        }

        private int ExportUsersCount() {
            var source = _host != null ? _host.SourceTexture : null;
            var e = Event.current;
            bool layout = e == null || e.type == EventType.Layout;
            if (layout) {
                // 書き出し物の組は窓が控えている(以前はここで 2 秒ごとにアセットを検索していた)。元のテクスチャだけなら
                // 書き出し物は無く、使っているマテリアルも無いので、シーンを探さない。
                var targets = source != null ? _host.SourceTargets() : null;
                bool anyExports = targets != null && targets.Count > 1;
                double now = EditorApplication.timeSinceStartup;
                int scene = SceneRendererChanges.Version;
                // シーンの変化と時間で数え直すのは、マウスを押していない(スライダーのドラッグ中でない)ときだけ。数え直しは
                // シーンの全 Renderer の走査で、ドラッグ中の 1 フレームを止める。テクスチャが替わったときはすぐ数え直す。
                bool due = anyExports && GUIUtility.hotControl == 0
                           && (scene != _exportUsersScene || now - _exportUsersAt > 2.0);
                if (source != _exportUsersFor || !ReferenceEquals(targets, _exportUsersTargets) || due) {
                    _exportUsersFor = source;
                    _exportUsersTargets = targets;
                    _exportUsersScene = scene;
                    _exportUsersAt = now;
                    if (anyExports) {
                        var exports = new HashSet<Texture>(targets);
                        exports.Remove(source);
                        _exportUsersCount = RecipeRegistration.CountSceneMaterialsUsing(exports);
                    } else {
                        _exportUsersCount = 0;
                    }
                }
            }
            return _exportUsersFor == source ? _exportUsersCount : 0;
        }

        // internal は WindowOutputParityTests がボタンを押さずに書き出すため。
        internal void ApplyRecolor() {
            if (_exportJob.IsRunning) {
                return;
            }

            // 前回のエラー表示は新しい試行の開始で畳む（成功したのに古い赤が残らないように）。
            _lastError = null;

            // 有効なゾーンが無いと無変更ファイルを書き出して「完了」表示になり誤解を生むため、
            // 処理に入る前に止めてユーザーへ誘導する。
            if (_host.Session == null || !_host.Session.zones.Any(z => z.enabled)) {
                _host?.ShowNotification(new GUIContent(Localization.NoEnabledZones));
                return;
            }

            // Read/Write は事前条件にしない。原本が PNG/JPG なら直接読めるし、読めない形式は
            // 下のフォールバックが取り込み済みテクスチャを使う（そこで初めて Read/Write が要る）。
            var sourceTexture = _host.SourceTexture;
            if (sourceTexture == null) {
                NotifyError(Localization.TextureReadError);
                return;
            }

            string srcPath = AssetDatabase.GetAssetPath(sourceTexture);
            if (string.IsNullOrEmpty(srcPath)) {
                NotifyError(Localization.PathNotFound);
                return;
            }

            // 重い処理のあとでキャンセルされると計算が全て無駄になるので、
            // 確認はユーザー入力の時点（＝処理前）に行う。
            // パッケージの中へは書かない(取り込まれず、パッケージの更新で消える)。
            if (!saveAsNewFile && !ExportPipeline.CanOverwriteInPlace(srcPath)) {
                NotifyError(Localization.ExportCannotOverwritePackage);
                return;
            }
            string outputPath = ExportPipeline.SingleOutputPath(srcPath, saveAsNewFile, newFileName);
            if (saveAsNewFile) {
                // 新規ファイルを選んだ人は元が残ると思っている。名前が元と同じになったら、上書きの確認へ回さずに止める。
                if (ExportPipeline.IsSameFile(outputPath, srcPath)) {
                    NotifyError(Localization.ExportNewFileIsSource(Path.GetFileName(outputPath)));
                    return;
                }
                if (File.Exists(outputPath)) {
                    if (!EditorUtility.DisplayDialog(Localization.Confirm,
                        Localization.FileExistsConfirm(outputPath), Localization.Overwrite, Localization.Cancel)) {
                        return;
                    }
                }
            } else {
                if (InPlaceOverwriteRefused(srcPath, HasRecipe(sourceTexture))) {
                    NotifyError(Localization.OverwriteRefusedRecipe);
                    return;
                }
                var (confirmMessage, confirmOk) = InPlaceSaveConfirm(srcPath, outputPath, File.Exists(outputPath));
                if (!EditorUtility.DisplayDialog(Localization.Confirm, confirmMessage, confirmOk, Localization.Cancel)) {
                    return;
                }
            }
            StartExport(sourceTexture, srcPath, outputPath, readInJobAllowed: true);
        }

        /// <summary>
        /// 背景で PNG の画素を読めなかった(見出しは読めたが途中で壊れている)。メインスレッドで読み直して(LoadImage・取り込み済み
        /// テクスチャ)書き出し直す印。窓・非破壊ビルドと同じ画素から書き出すため(読み直さないと書き出しだけが止まっていた)。
        /// </summary>
        private sealed class ReadSourceOnMainThread : System.Exception { }

        /// <summary>
        /// 原本を読んで、色替え・PNG 化(背景)と書き込み(メインスレッド)を始める。確認の画面は済んでいること。
        /// <paramref name="readInJobAllowed"/> なら、別スレッドで読める PNG は背景で読む。
        /// </summary>
        private void StartExport(Texture2D sourceTexture, string srcPath, string outputPath, bool readInJobAllowed) {
            // Texture2D API はメインスレッド必須なのでここで全て済ませ、計算本体だけ Task.Run へ渡す。
            // 原本を直接デコードできるのは PNG/JPG だけ。PSD/TGA/EXR 等は Unity が取り込み時に
            // 変換しているので LoadImage が読めず、以前はここで停止していた＝プレビューでは
            // 色替えできるのに、作り込んだ後の「適用して保存」だけが失敗していた。
            // プレビューと同じく、読めないときは取り込み済みテクスチャの画素で書き出す。
            // 画素は Mono のヒープの外(ExportService)。ジョブの後始末(cleanup)で手放す。
            // PNG はジョブの中で読む(4K で 150〜320ms、8K で 560ms メインスレッドを止めない。元の解像度のまま)。
            // それ以外と扱わない PNG は LoadImage・GPU の展開が要るのでここで読む。
            // 書き出しにかかった時間(押してから書き込みと取り込みが終わるまで)。完了の知らせに添える。
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            ExportPipeline.SourceKind source = ExportPipeline.SourceKind.File;
            NativePixels pixels = null;
            // プレビューが同じ元ファイルを元の解像度のまま読んで持っていれば、読み直さずにそれを写して使う(ジョブの中で)。
            NativePixels shared = null;
            int texW = 0, texH = 0;
            bool readInJob = false;
            string openError = null;
            try {
                readInJob = readInJobAllowed && PngFileDecoder.CanDecode(srcPath);
                if (readInJob) {
                    shared = ShareFullResolutionSource(sourceTexture, srcPath);
                }
                if (!readInJob) {
                    source = ExportPipeline.ReadSource(srcPath, sourceTexture, workingSize: false, out pixels, out openError);
                }
            } catch (System.Exception e) when (ExportPipeline.IsOpenFailure(e)) {
                // PNG かどうかを確かめる所で開けなかった。
                source = ExportPipeline.SourceKind.Locked;
                openError = e.Message;
            }
            if (source == ExportPipeline.SourceKind.Locked) {
                // ほかのソフトが開いている・オンライン専用のファイルなど。取り込み済みテクスチャ(縮小・圧縮済み)では書き出さず、
                // 理由を欄に出して止める。
                NotifyError(string.Format(Localization.ExportSourceReadFailedFormat, openError));
                return;
            }
            if (!ExportPipeline.HasPixels(source)) {
                // 原本も取り込み側も読めない。Read/Write を有効にすれば後者が使える(原本が壊れた PNG/JPG なら、まず保存し直す)。
                NotifyError(source == ExportPipeline.SourceKind.Undecodable
                    ? Localization.ExportSourceUndecodable : Localization.ExportSourceUnavailable);
                return;
            }
            if (pixels != null) {
                texW = pixels.Width;
                texH = pixels.Height;
            } else if (shared != null) {
                texW = shared.Width;
                texH = shared.Height;
            }

            if (source == ExportPipeline.SourceKind.ImportedTexture) {
                // 取り込み済みテクスチャは maxTextureSize の縮小・圧縮を受けている。出力が原本と
                // 同じ解像度・画質になるとは限らないので、書き出す前に知らせる。
                Debug.LogWarning($"[Iroca] Source file could not be decoded ({Path.GetExtension(srcPath)}); "
                    + $"exporting from the imported texture ({texW}x{texH}).");
                _host?.ShowNotification(new GUIContent(Localization.ExportFromImportedTexture(texW, texH)));
            }

            var session = _host.Session;
            // リスト先頭のゾーンほど先に処理され、重なった領域を占有する。
            // ゾーンは Clone してから BG へ渡す(プレビュー系と同じ防御コピー)。書き出し中も
            // Undo などでゾーンが変異し得るため、生参照だと一部ゾーンだけ新旧混在の出力に
            // なり得る。Clone は値等価コピーで出力ビット不変。
            // 非破壊ビルド(SessionRecolor.Apply)と同じ選び方を通す(RecolorInput)。
            // 計算に必要な値を全てローカル変数に退避（Task.Run の中から session を直接触らない）
            var input = RecolorInput.FromEditing(session,
                RecolorInput.CountEnabled(session.zones) > 0 ? _host.BuildMaskSnapshot() : null);
            bool inheritFlag = inheritImportSettings;
            // 書き出しの寸法が編集の作業解像度と同じなら、書き出しが使う作業配列はプレビューが温めていたものと
            // 同じ大きさなので、終わっても手放さない(次の 1 手が作業配列と色の表を作り直さずに済む)。
            // 違う寸法(取り込み後の寸法で編集して元の解像度で書き出す)なら、その解像度の作業配列
            // (8K で約 3GB)を OS へ返す。
            int workW = 0, workH = 0;
            bool haveWorkSize = _host?.Preview != null && _host.Preview.TryGetWorkingSize(out workW, out workH);
            // ジョブの中で読むときは、読み終えるまで書き出しの寸法が分からないので、終わったときに決める。
            bool ReleaseAfterExport() => !(haveWorkSize && workW == texW && workH == texH);

            _exportProgress.Reset();
            _exportProgress.Report(0.05f);

            _exportJob.Schedule(
                work: ct => {
                    if (shared != null) {
                        // 色替えはその場で書き換えるので、プレビューと共有の画素を写してから使う(デコードより速い)。
                        ct.ThrowIfCancellationRequested();
                        pixels = NativePixels.Allocate(shared.Width, shared.Height);
                        pixels.CopyFrom(shared);
                        shared.Release();
                        shared = null;
                    } else if (readInJob) {
                        try {
                            pixels = TextureIO.TryDecodePngOffMainThread(srcPath, 0, 0, ct);
                        } catch (System.Exception e) when (ExportPipeline.IsOpenFailure(e)) {
                            throw new System.Exception(string.Format(Localization.ExportSourceReadFailedFormat, e.Message), e);
                        }
                        // 見出しは読めたが画素の途中で壊れている。メインスレッドで読み直す(onError)。
                        if (pixels == null) {
                            throw new ReadSourceOnMainThread();
                        }
                        texW = pixels.Width;
                        texH = pixels.Height;
                    }
                    _exportProgress.Report(0.10f);
                    // 取り消しに対応する(処理の中で ThrowIfCancellationRequested を呼ぶ)。
                    ExportService.Recolor(pixels, input, ct);
                    ct.ThrowIfCancellationRequested();
                    _exportProgress.Report(0.80f);

                    // PNG エンコードもバックグラウンドで行う(メインスレッドの終了時フリーズを解消。
                    // 旧版は Texture2D + EncodeToPNG をメインスレッドで実行し 4K で秒単位ブロックしていた)。
                    // スレッド安全性の根拠は ExportPipeline.EncodePng / TextureIO.EncodePng を参照。
                    var png = ExportService.EncodePng(pixels);
                    _exportProgress.Report(0.95f);

                    // ★ここでディスクへ書かない★ — 書いてしまうと、この直後〜apply までの間に
                    // キャンセルされた場合に「PNG は置き換わったのに ImportAsset も
                    // InvalidateSourceAndRepaint も走っていない」状態が残る。上書きモードでは
                    // A-2 で塞いだ二重適用経路(プレビューが古い原本画素を握り続ける)が復活する。
                    // 重いのはエンコードでありファイル書き込みではないので、書き込みは apply で行う。
                    return new ExportPayload {
                        outputPath = outputPath,
                        srcPath = srcPath,
                        inheritImportSettings = inheritFlag,
                        png = png,
                    };
                },
                apply: payload => {
                    // メインスレッド: 書き込み + AssetDatabase 操作(重いエンコードは BG で完了済み)。
                    // ここまで来たらキャンセルされないので、書き込みと取り込みは必ず対で走る。
                    //
                    // PreviewJob は apply で投げた例外を onError へ回さない(BG の例外だけを拾う)。
                    // 書き込みは権限不足・ディスクフル等で普通に失敗し得るので、ここで受けて
                    // BG 失敗時と同じ経路へ流す。放置すると失敗が UI に一切出ない。
                    try {
                        // 書き込みはアトミック(書き潰す相手が元テクスチャそのものであり得るため)。
                        string relativePath = ExportService.WriteAndImport(
                            payload.outputPath, payload.png, payload.srcPath, payload.inheritImportSettings);
                        // 「Project で表示」の対象。Assets/ の外へ書いた場合は null のまま
                        // （Unity のアセットではないので Project ウィンドウに出せない）。
                        _lastSavedAssetPath = relativePath;
                        // 書き出し物が増えた(かもしれない)。「このテクスチャを使うもの」の組を探し直させる。
                        _host?.MarkSourceTargetsStale();

                        // ソース自身を書き換えたなら、プレビューが握っている「ディスク原本の画素」は
                        // もう古い。捨てないと、次のエクスポートが再着色済みファイルを読み直して
                        // 二重適用になる（プレビューは旧画素を表示し続けるので画面では気づけない）。
                        if (ExportPipeline.IsSameFile(payload.outputPath, payload.srcPath)) {
                            _host?.InvalidateSourceAndRepaint();
                        }

                        _exportProgress.Report(1.0f);
                        double seconds = elapsed.Elapsed.TotalSeconds;
                        Debug.Log($"[Iroca] Saved: {payload.outputPath} ({seconds:F1} s)");
                        // 非モーダル通知: ファイル名とかかった時間だけをウィンドウ右下に短時間表示。詳細パスは Debug.Log。
                        // 時間は一般向けの唯一の計測の表示(プレビューの ms は開発用の PerfView にだけ出す)。
                        _host?.ShowNotification(new GUIContent(
                            Localization.ExportCompleteWithTime(Path.GetFileName(payload.outputPath), seconds)));
                    } catch (System.Exception ex) {
                        ReportExportFailure(ex);
                    } finally {
                        payload.png.Dispose();
                        // 書き出しの解像度の作業配列を OS へ返す(一括書き出しの末尾と同じ理由)。
                        if (ReleaseAfterExport()) {
                            PixelProcessor.ReleaseWorkBuffersInBackground();
                        }
                    }
                },
                onError: ex => {
                    if (ex is ReadSourceOnMainThread) {
                        // 窓・非破壊ビルドと同じく、LoadImage・取り込み済みテクスチャで読み直して書き出し直す(1 回だけ)。
                        StartExport(sourceTexture, srcPath, outputPath, readInJobAllowed: false);
                        return;
                    }
                    ReportExportFailure(ex);
                    if (ReleaseAfterExport()) {
                        PixelProcessor.ReleaseWorkBuffersInBackground();
                    }
                },
                // 原本の画素は計算の後で(取り消されて計算しなかったときも)返す。
                cleanup: () => {
                    pixels?.Release();
                    shared?.Release();   // 取り消されて写さなかったとき
                    input.ReleaseMasks();
                },
                // エンコードまで済んだが書き込まなかった(取り消し・破棄)PNG を手放す。
                discard: payload => payload.png.Dispose());
        }

        /// <summary>
        /// プレビューが持つ原本(<see cref="SourcePixelCache"/>)が、書き出しがいま元ファイルを元の解像度で読み直すのと
        /// 同じ画素なら、参照を 1 つ足して返す(呼んだ側が Release する。共有なので書き換えない)。同じと言えるのは、
        /// 同じ元ファイルを読む前と今とでファイルの大きさと更新時刻が同じで(<see cref="SourcePixelCache.ShareIfCurrent"/>)、
        /// 作業解像度が元ファイルの寸法のまま(縮めていない)のとき。PNG はどちらも同じデコーダで読むので同じ画素になる。
        /// 確かめられなければ null(今までどおり読み直す)。
        /// </summary>
        private NativePixels ShareFullResolutionSource(Texture2D tex, string srcPath) {
            var sources = _host?.Editing?.Sources;
            if (sources == null || sources.Texture != tex || sources.Pixels == null) {
                return null;
            }
            int fileW, fileH;
            try {
                if (!PngFileDecoder.TryReadSize(srcPath, out fileW, out fileH)) {
                    return null;
                }
            } catch (System.Exception e) when (ExportPipeline.IsOpenFailure(e)) {
                return null;
            }
            if (sources.Width != fileW || sources.Height != fileH) {
                return null;
            }
            return sources.ShareIfCurrent(tex, srcPath);
        }

        /// <summary>
        /// 「新しいファイルにしない」で保存するときの確認の文と、確定のボタン。
        /// 元が PNG なら真の上書き。非 PNG（.jpg/.tga 等）だと ChangeExtension は元ファイルを上書きせず隣に .png を作るだけで、
        /// マテリアルは旧ファイル参照のまま＝「色が変わらない」ように見える。文言も「上書き」で矛盾するので、新規作成＋非自動切替を
        /// 明示する。ただし隣に同じ名前の PNG があれば、それは元テクスチャとは別のファイルなので、「新規作成」と案内せず置き換えを確かめる
        /// (PSD と書き出した PNG を並べて置いている素材は多く、黙って失っていた)。
        /// internal は ExportPipelineTests が確かめるため(ダイアログはテストで押せない)。
        /// </summary>
        internal static (string message, string ok) InPlaceSaveConfirm(string srcPath, string outputPath, bool outputExists) {
            if (string.Equals(Path.GetExtension(srcPath), ".png", System.StringComparison.OrdinalIgnoreCase)) {
                return (Localization.OverwriteConfirm, Localization.Overwrite);
            }
            if (outputExists) {
                return (Localization.FileExistsConfirm(outputPath), Localization.Overwrite);
            }
            return (Localization.OverwriteNonPngConfirm(Path.GetFileName(outputPath)), Localization.OK);
        }

        /// <summary>
        /// 「新しいファイルにしない」で元を上書きするのを断るか。レシピのある(アバターに非破壊で登録したことがある)テクスチャの
        /// 元の PNG を色替え済みの画像にすると、ビルドのときにレシピがもう一度かかる。PNG 以外は隣に別の .png を作るので断らない。
        /// internal は ExportPipelineTests が確かめるため。
        /// </summary>
        internal static bool InPlaceOverwriteRefused(string srcPath, bool hasRecipe) =>
            hasRecipe && string.Equals(Path.GetExtension(srcPath), ".png", System.StringComparison.OrdinalIgnoreCase);

        // このテクスチャのレシピがあるか(結び付いたもの、またはプロジェクトのどこかにあるもの)。押したときだけ探す。
        private bool HasRecipe(Texture2D texture) =>
            _host.BoundRecipe != null || RecipeStore.FindForTexture(texture).Count > 0;

        /// <summary>エクスポート失敗をログ＋UI 通知へ流す（BG 側と apply 側で共有）。</summary>
        private void ReportExportFailure(System.Exception ex) {
            Debug.LogError($"[Iroca] Export failed: {ex.Message}\n{ex.StackTrace}");
            NotifyError(ex.Message);
        }

        /// <summary>
        /// エラーを Console に出しつつ Iroca ウィンドウ内に非モーダル通知を表示する。
        /// EditorUtility.DisplayDialog は Editor 全体をブロックするため避ける。
        /// </summary>
        private void NotifyError(string message) {
            Debug.LogError($"[Iroca] {message}");
            _host?.ShowNotification(new GUIContent($"{Localization.Error}: {message}"));
            // 通知は数秒で消えるので、欄内にも残す（「閉じる」まで消えない）。
            _lastError = message;
        }

        /// <summary>
        /// エクスポート実行中の進捗バーとキャンセルボタンを描画する。
        /// IrocaWindow.OnGUI の DisabledScope の外で呼び出すことで、ウィンドウ全体が
        /// 無効化されている状況でもキャンセルだけは押せるようにする。
        /// </summary>
        public void DrawJobOverlay() {
            if (!_exportJob.IsRunning) {
                return;
            }

            float pct = _exportProgress.Value;
            string label = $"{Localization.ApplyAndSave}  {Mathf.RoundToInt(pct * 100f)}%";
            if (IrocaWindow.DrawJobProgressRow(pct, label)) {
                _exportJob.Cancel();
            }
        }
    }
}
