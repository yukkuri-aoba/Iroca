// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 書き出し(「適用して保存」)の欄と PNG 書き出しを担当する(欄の要素は ExportView.Section)。
    /// プレビュー生成・プリセット管理・マスク編集には関与しない。
    /// </summary>
    [System.Serializable]
    internal partial class ExportView {
        public bool saveAsNewFile = true;
        public string newFileName = "";
        public bool inheritImportSettings = true;

        // 手で変えたファイル名は、テクスチャごとに覚える(切り替えや開き直しで既定に戻ると、書き直したつもりの名前と
        // 別の PNG が増え、アバターの色が変わらない)。ウィンドウに保存される分だけで、ファイルは増やさない。
        [System.Serializable]
        private struct ExportName {
            public string guid;
            public string name;
        }
        [SerializeField] private List<ExportName> _exportNames = new List<ExportName>();
        // newFileName の持ち主と、そのときの既定の名前(元のファイル名が後で変わっても、古い既定を手で付けた名前と取り違えない)。
        [SerializeField] private string _nameGuid;
        [SerializeField] private string _nameDefault;

        [System.NonSerialized] private IrocaWindow _host;

        // シーンで「このテクスチャを書き出した画像」を使っているマテリアルの数(非破壊へ移る案内に使う)。
        // 数えるのはシーンの全 Renderer の走査なので、テクスチャ・書き出し物の組・シーンの Renderer が変わったときと、
        // 2 秒ごと(マテリアルの中身の差し替えは通知に出ないため)に数え直す。書き出し物が 1 つも無ければ数えない。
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
        // Unity の Background Tasks のウィンドウにも出す項目(ウィンドウの中の帯はそのまま。BackgroundProgress)。書き出しが走っている間だけある。
        [System.NonSerialized] private BackgroundProgress _exportTask;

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
            // ウィンドウを閉じると書き込みの予定も消える。気づかないうちに失われないよう Console に残す。
            if (_exportJob.IsRunning) {
                IrocaLog.Warning(Localization.ExportDiscardedByClose);
            }
            _exportJob.Dispose();
            EndExportTask();
        }

        private void EndExportTask() {
            _exportTask?.Dispose();
            _exportTask = null;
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
            EndExportTask();
            _lastError = Localization.ExportInterruptedByReload;
            IrocaLog.Warning(_lastError);
            // 届いている結果(エンコード済みの PNG)を手放す。
            PreviewJobMainThread.Drain();
        }

        /// <summary>
        /// 編集するテクスチャが替わった(切り替え・閉じる・Undo で戻った)ときに呼ぶ。直近のエラーと「Project で表示」の行き先は
        /// 前のテクスチャの書き出しのものなので捨てる(残すと、別のテクスチャを開いても前のエラーが出続ける)。
        /// </summary>
        internal void OnSourceTextureChanged() {
            _lastError = null;
            _lastSavedAssetPath = null;
        }

        /// <summary>直近に書き出したテクスチャを Project ウィンドウで選択・表示する。</summary>
        private void RevealLastSavedInProject() {
            if (string.IsNullOrEmpty(_lastSavedAssetPath)) {
                return;
            }
            var asset = AssetDatabase.LoadAssetAtPath<Texture2D>(_lastSavedAssetPath);
            if (asset == null) {
                // 保存後に消された／移動された。導線を残しておくと押しても無反応になるので消す。
                _lastSavedAssetPath = null;
                _host.ShowNotification(new GUIContent(Localization.RevealInProjectMissing));
                _host.RequestRepaint();
                return;
            }
            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }

        /// <summary>
        /// 編集するテクスチャの書き出しの名前を入れる(呼ぶときは、ウィンドウのテクスチャがもう替わっている)。
        /// そのテクスチャで手で変えた名前があればそれを、無ければ既定の名前にする。
        /// </summary>
        public void SetSourceTextureBaseName(string baseNameWithoutExtension) {
            RememberName();
            var texture = _host != null ? _host.SourceTexture : null;
            _nameGuid = texture != null ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(texture)) : null;
            _nameDefault = baseNameWithoutExtension + PathUtils.RecoloredSuffix;
            int i = NameIndex(_nameGuid);
            newFileName = i >= 0 ? _exportNames[i].name : _nameDefault;
        }

        // いまの名前を持ち主のものとして覚える。既定と同じ名前・空は覚えない。
        private void RememberName() {
            if (string.IsNullOrEmpty(_nameGuid)) {
                return;
            }
            int i = NameIndex(_nameGuid);
            if (i >= 0) {
                _exportNames.RemoveAt(i);
            }
            if (!string.IsNullOrEmpty(newFileName) && newFileName != _nameDefault) {
                _exportNames.Add(new ExportName { guid = _nameGuid, name = newFileName });
            }
        }

        private int NameIndex(string guid) {
            _exportNames ??= new List<ExportName>();
            return string.IsNullOrEmpty(guid) ? -1 : _exportNames.FindIndex(n => n.guid == guid);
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

        private static string NdmfUnavailableText => Localization.NdmfUnavailable(NdmfSupport.State);

        // 保存先のレシピを読めるか。描画のたびに JSON(マスク込み)を読まないよう、中身が変わったときだけ読み直す。
        [System.NonSerialized] private readonly RecipeSummaryCache _boundSummary = new RecipeSummaryCache();

        private bool BoundRecipeUnreadable(IrocaRecipe bound) {
            if (bound == null || string.IsNullOrEmpty(bound.sessionJson)) {
                return false;
            }
            // ウィンドウが自分で読んだ・書いた中身そのものなら読める。保存のたびにレシピの文字列は別物になるので、これを見ないと、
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
                // 書き出し物の組はウィンドウが覚えている(以前はここで 2 秒ごとにアセットを検索していた)。元のテクスチャだけなら
                // 書き出し物は無く、使っているマテリアルも無いので、シーンを探さない。
                var targets = source != null ? _host.SourceTargets() : null;
                bool anyExports = targets != null && targets.Count > 1;
                double now = EditorApplication.timeSinceStartup;
                int scene = SceneRendererChanges.Version;
                // シーンの変化と時間で数え直すのは、マウスを押していない(スライダーのドラッグ中でない)ときだけ。数え直しは
                // シーンの全 Renderer の走査で、ドラッグ中の 1 フレームを止める。テクスチャが替わったときはすぐ数え直す。
                bool due = anyExports && !_host.PointerHeld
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

            // 前回のエラー表示は新しい試行の開始で畳む（成功したのに古い赤い表示が残らないように）。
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
        /// 背景で PNG の画素を読めなかった(ヘッダーは読めたが途中で壊れている)。メインスレッドで読み直して(LoadImage・取り込み済み
        /// テクスチャ)書き出し直すための目印。ウィンドウ・非破壊ビルドと同じ画素から書き出すため(読み直さないと書き出しだけが止まっていた)。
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

            _host.FinishClothArea();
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
            // ソロ表示のまま押したか(見えていたゾーンだけでなく全部を適用したことを、済んだ知らせに添える)。
            bool soloAtStart = _host.SoloZone != null;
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
                        // ヘッダーは読めたが画素の途中で壊れている。メインスレッドで読み直す(onError)。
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
                    // A-2 で塞いだ二重適用経路(プレビューが古い原本画素を持ち続ける)が復活する。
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
                    // PreviewJob は apply で投げた例外を onError へ回さない(onError へ回すのは BG の例外だけ)。
                    // 書き込みは権限不足・ディスクフル等で普通に失敗し得るので、ここで受けて
                    // BG 失敗時と同じ経路へ流す。放置すると失敗が UI に一切出ない。
                    try {
                        // 書く前に出力先が無かったか(同じ名前への書き直しは、もうマテリアルに差してあることがある)。
                        bool isNewFile = !File.Exists(payload.outputPath)
                            && !ExportPipeline.IsSameFile(payload.outputPath, payload.srcPath);
                        // 書き込みはアトミック(上書きする先が元テクスチャそのものであり得るため)。
                        string relativePath = ExportService.WriteAndImport(
                            payload.outputPath, payload.png, payload.srcPath, payload.inheritImportSettings);
                        // 「Project で表示」の対象。Assets/ の外へ書いた場合は null のまま
                        // （Unity のアセットではないので Project ウィンドウに出せない）。
                        _lastSavedAssetPath = relativePath;
                        // 書き出し物が増えた(かもしれない)。「このテクスチャを使うもの」の組を探し直させる。
                        _host?.MarkSourceTargetsStale();

                        // ソース自身を書き換えたなら、プレビューが持っている「ディスク原本の画素」は
                        // もう古い。捨てないと、次のエクスポートが再着色済みファイルを読み直して
                        // 二重適用になる（プレビューは旧画素を表示し続けるので画面では気づけない）。
                        if (ExportPipeline.IsSameFile(payload.outputPath, payload.srcPath)) {
                            _host?.InvalidateSourceAndRepaint();
                        }

                        _exportProgress.Report(1.0f);
                        double seconds = elapsed.Elapsed.TotalSeconds;
                        // Console から書き出したファイルへ飛べるように渡す(Assets/ の外へ書いたときは null)。
                        IrocaLog.Info(LogText.Exported(payload.outputPath, seconds),
                            relativePath != null ? AssetDatabase.LoadMainAssetAtPath(relativePath) : null);
                        // 非モーダル通知: ファイル名とかかった時間だけをウィンドウ右下に短時間表示。詳細パスは Console。
                        // 時間は一般向けの唯一の計測の表示(プレビューの ms は開発用の PerfView にだけ出す)。
                        // 取り込み済みテクスチャは maxTextureSize の縮小・圧縮を受けている。出力が原本と同じ解像度・画質に
                        // なるとは限らないので、書けた後の知らせに残す(始める前に出すと、完了の知らせに消される)。
                        string imported = null;
                        if (source == ExportPipeline.SourceKind.ImportedTexture) {
                            imported = Localization.ExportFromImportedTexture(texW, texH);
                            IrocaLog.Warning(imported, context: sourceTexture);
                        }
                        string done = ExportDoneMessage(Path.GetFileName(payload.outputPath), seconds, imported,
                            isNewFile && relativePath != null, soloAtStart);
                        _host?.ShowNotification(new GUIContent(done));
                    } catch (System.Exception ex) {
                        ReportExportFailure(ex);
                    } finally {
                        EndExportTask();
                        payload.png.Dispose();
                        // 書き出しの解像度の作業配列を OS へ返す(一括書き出しの末尾と同じ理由)。
                        if (ReleaseAfterExport()) {
                            PixelProcessor.ReleaseWorkBuffersInBackground();
                        }
                    }
                },
                onError: ex => {
                    if (ex is ReadSourceOnMainThread) {
                        // ウィンドウ・非破壊ビルドと同じく、LoadImage・取り込み済みテクスチャで読み直して書き出し直す(1 回だけ)。
                        StartExport(sourceTexture, srcPath, outputPath, readInJobAllowed: false);
                        return;
                    }
                    EndExportTask();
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

            // Unity の Background Tasks のウィンドウにも出す(ジョブを積んだ後。積む前は「走っていない」と見て、すぐ消してしまう)。
            // 取り消しはウィンドウの帯の「キャンセル」と同じ入口。終わり・失敗・取り消し・ウィンドウを閉じたのどれでも、書き出しが止まれば
            // 項目は消える(BackgroundProgress が IsExporting を見る。終わりと失敗はここでも消す)。
            // 読み直して書き出し直すとき(ReadSourceOnMainThread)は、前の項目を消して出し直す。
            EndExportTask();
            _exportTask = BackgroundProgress.Track(
                Localization.ProgressExportName, Path.GetFileName(outputPath),
                () => _exportProgress.Value, () => _exportJob.IsRunning, () => _exportJob.Cancel());
        }

        /// <summary>
        /// 書き出しの完了の知らせ。<paramref name="imported"/> は取り込み済みテクスチャから作ったときの注意(無ければ null)、
        /// <paramref name="newAsset"/> は元と別の画像が Assets の中に新しくできたとき(アバターに使うには差し替えが要る)。
        /// internal は ExportRegisterUxTests が確かめるため。
        /// </summary>
        internal static string ExportDoneMessage(string fileName, double seconds, string imported, bool newAsset, bool solo) {
            string done = Localization.ExportCompleteWithTime(fileName, seconds);
            if (imported != null) {
                done += "\n" + imported;
            }
            if (newAsset) {
                done += "\n" + Localization.ExportAssignHint;
            }
            if (solo) {
                done += "\n" + Localization.ExportCompleteSolo;
            }
            return done;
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
        /// (PSD と書き出した PNG を並べて置いている素材は多く、何も知らせずに失っていた)。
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
        // 書き出しのログを Console でクリックしたときに辿る先(開いているテクスチャ)。
        private UnityEngine.Object ExportSource => _host != null ? _host.SourceTexture : null;

        private void ReportExportFailure(System.Exception ex) {
            IrocaLog.Error(LogText.ExportFailed, ex, ExportSource);
            ShowError(ex.Message);
        }

        /// <summary>
        /// エラーを Console に出しつつ Iroca ウィンドウ内に非モーダル通知を表示する。
        /// EditorUtility.DisplayDialog は Editor 全体をブロックするため避ける。
        /// </summary>
        private void NotifyError(string message) {
            IrocaLog.Error(message, context: ExportSource);
            ShowError(message);
        }

        // ウィンドウの通知と欄にだけ出す(Console へは呼び手が出す)。
        private void ShowError(string message) {
            _host?.ShowNotification(new GUIContent(message));
            // 通知は数秒で消えるので、欄内にも残す（「閉じる」まで消えない）。
            _lastError = message;
        }

        /// <summary>
        /// エクスポート実行中の進捗バーとキャンセルボタンを描画する。
        /// ウィンドウの殻のジョブの帯(DisabledScope の外)で呼び出すことで、ウィンドウ全体が
        /// 無効化されている状況でもキャンセルだけは押せるようにする。
        /// </summary>
        public void DrawJobOverlay() {
            if (!_exportJob.IsRunning) {
                return;
            }

            float pct = _exportProgress.Value;
            string label = ProgressLabel(pct);
            if (IrocaWindow.DrawJobProgressRow(pct, label)) {
                _exportJob.Cancel();
            }
        }

        // 色替えの間は途中の進みが分からず割合が止まるので、何をしているかを添える(止まったと思わせない)。
        // 0.10 と 0.80 は、ジョブが色替えの前と後で報告する値。
        internal static string ProgressLabel(float progress) {
            string stage = progress >= 0.10f && progress < 0.80f ? "  " + Localization.ExportStageRecoloring : "";
            return $"{Localization.ApplyAndSave}{stage}  {Mathf.RoundToInt(progress * 100f)}%";
        }
    }
}
