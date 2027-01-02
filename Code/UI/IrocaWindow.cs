// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    // いろか メインウィンドウ。責務別に partial ファイルへ分割している:
    //   IrocaWindow.cs            … 本体(横断フィールド・ライフサイクル・共通ヘルパー)
    //   IrocaWindow.Document.cs   … 編集中の文書の中身(Undo の対象)と、保存の控え
    //   IrocaWindow.Layout.cs     … OnGUI とレイアウト/セクション描画
    //   IrocaWindow.ZoneList.cs   … ゾーンリストの描画・並べ替え・遅延ミューテーション
    //   IrocaWindow.AutoTune.cs   … 自動調整(ZoneAutoTuner)連携
    //   IrocaWindow.Recipe.cs     … 非破壊(NDMF)レシピとの結び付け・アバターへの登録・
    //                               シーンのライブプレビューへの通知
    //   IrocaWindow.SceneClick.cs … Scene でモデルをクリックした場所をプレビューで示す
    //   IrocaWindow.Autosave.cs   … 編集内容の自動保存
    //   IrocaWindow.Repaint.cs    … 再描画の予約と、ジョブの進み具合の監視(毎フレーム描き直さない)
    public partial class IrocaWindow : EditorWindow, IHasCustomMenu, ISerializationCallbackReceiver, IPreviewPipelineHost {
        // パイプライン透明化機能（Code.Debug/ asmdef がある場合のみ実体が入る）。
        // PreviewView が ProcessPixelsArray に渡したインスタンスをここに保管し、
        // DebugView が後から読み出す。Debug 機能未導入なら常に null。
        internal IDebugCapture LatestDebugCapture { get; set; }

        // スポイトモードで武装中のゾーン id（null/空 = 解除）。プレビュー上のクリックで
        // そのゾーンのサンプルカラーを実テクスチャ画素から取得する（一発で自動解除）。
        // index でなく id で保持するのは、武装中にゾーンを並べ替え・削除しても別ゾーンに
        // 色が入らないようにするため（自動調整の GUID 方式と同様、FindZoneById で解決）。
        // 一時状態なのでドメインリロードをまたいで保持しない（NonSerialized）。
        [System.NonSerialized] private string _eyedropperZoneId;
        internal string EyedropperZoneId { get => _eyedropperZoneId; set => _eyedropperZoneId = value; }

        // 「スポイトで変えたい色を選ぶ」（ゾーンがあるときは「スポイトで別の色を追加」）の武装。
        // EyedropperZoneId にこの値を入れると、プレビューのクリックでゾーンを作り、その画素の色を
        // サンプルカラーに入れる（Undo 1 回で戻る）。
        // 以前は「+ ゾーン追加」→「スポイト」→ クリックの 3 手で、最初の 1 手が何のためか分かりにくかった。
        // ゾーン id は GUID なので、制御文字で始まるこの値とは衝突しない。
        internal const string NewZoneEyedropperId = "\u0001new-zone";

        // シード指定モードで武装中のゾーン id（null/空 = 解除）。プレビュー上のクリックで
        // そのゾーンの連続領域シードを置く（一発で自動解除）。スポイトと同じ id 保持なのは
        // 同じ理由（武装中の並べ替え・削除で別ゾーンへ入らないように）。
        //
        // Shift+クリックでもシードは置けるが、その経路は「マスク編集対象のゾーン、無ければ
        // 先頭の該当ゾーン」という暗黙の選び方で、どのゾーンに入るかが画面から分からなかった。
        // ゾーンカードから武装すれば対象が一意に決まる。
        [System.NonSerialized] private string _seedPickZoneId;
        internal string SeedPickZoneId { get => _seedPickZoneId; set => _seedPickZoneId = value; }

        // ソロ表示中のゾーン id（null/空 = 通常表示）。プレビュー（メイン・詳細とも）を
        // このゾーンだけで生成し、「そのゾーンが実際にどこを拾っているか」を確かめられるようにする。
        // ★表示専用★ — エクスポートは常に有効ゾーンすべてを適用する（ExportView が注意を出す）。
        // 一時状態なのでドメインリロードをまたがない（NonSerialized）。
        [System.NonSerialized] private string _soloZoneId;
        internal string SoloZoneId { get => _soloZoneId; set => _soloZoneId = value; }

        /// <summary>
        /// ソロ表示中のゾーン（解除中・対象が消えた場合は null）。
        /// プレビュー生成側がゾーンスナップショットを絞り込むのに使う。
        /// </summary>
        internal ColorZone SoloZone =>
            string.IsNullOrEmpty(_soloZoneId) ? null : FindZoneById(_soloZoneId);

        /// <summary>
        /// ソロ表示の対象を切り替える（null で解除）。
        /// 拡大表示（詳細クロップ）の切り出し元になるフル段の出力は「どのゾーン集合を処理したか」に
        /// 依存するので、必ず捨てる。残すと、切り替え直後にスクロールした箇所だけ切り替え前の色が出る。
        /// </summary>
        internal void SetSoloZone(string zoneId) {
            _soloZoneId = string.IsNullOrEmpty(zoneId) ? null : zoneId;
            _previewView?.InvalidateFullOutput();
            MarkPreviewDirty();
        }

        /// <summary>
        /// スポイトを武装する(null で解除)。プレビューのクリックを取るほかのモードとは排他: シード指定を解除し、ブラシも切る
        /// (ブラシが ON のままだと、カードは武装の色なのにクリックは塗りになる)。
        /// </summary>
        internal void ArmEyedropper(string zoneId) {
            EyedropperZoneId = zoneId;
            if (string.IsNullOrEmpty(zoneId)) {
                return;
            }
            SeedPickZoneId = null;
            _maskView?.DeactivateBrush();
        }

        /// <summary>
        /// プレビューをクリックするモード(スポイト・シード指定・ブラシ)に入ったとき、クリックできるプレビューが画面に無ければ出す。
        /// 狭いウィンドウ(縦並び)では本体にプレビューを描かないので、別ウィンドウを閉じたままだと押した後にクリックする先が無かった。
        /// 広いウィンドウでも、本体が裏のタブなら(パレットから押したとき)本体のプレビューは見えない。本体を前に出す(Focus)と、パレットが
        /// 同じ区画のタブだとパレットが隠れるので、別ウィンドウを開く。別ウィンドウが開いていても裏のタブにあれば前に出す。ボタンの押下から呼ぶ
        /// (<see cref="ArmEyedropper"/> 自体はテストや自動化からも呼ばれるので、そこではウィンドウを開かない)。
        /// </summary>
        internal void EnsureClickablePreview() {
            if (IrocaPreviewWindow.IsOpen) {
                if (!IrocaPreviewWindow.IsShown) {
                    IrocaPreviewWindow.FocusIfOpen();
                }
                return;
            }
            if (!DrawsPreviewInWindow || !_windowShown) {
                IrocaPreviewWindow.Open(this);
            }
        }

        /// <summary>シード指定を武装する(null で解除)。排他は <see cref="ArmEyedropper"/> と同じ。</summary>
        internal void ArmSeedPick(string zoneId) {
            SeedPickZoneId = zoneId;
            if (string.IsNullOrEmpty(zoneId)) {
                return;
            }
            EyedropperZoneId = null;
            _maskView?.DeactivateBrush();
        }

        /// <summary>
        /// Esc キーの受け口。プレビュー上のクリックの意味を変える一時モード（スポイト・シード指定・マスクブラシ）があれば、
        /// それだけを解除する。どれも無いときだけ、自動調整の待ち、それも無ければ AI 提案の推論待ちを取り消す
        /// （<paramref name="cancelAiWait"/> が true のとき。ブラシを抜けるつもりの Esc 1 回で、見えていない待ちまで消さない）。
        /// 自動調整の待ちの間は、まだ何も Undo に記録していないので、Ctrl+Z では 1 つ前の編集まで戻ってしまう。
        /// 戻り値 true = 実際に何かを解除した（呼び出し側がイベントを消費してよい）。
        /// </summary>
        internal bool ClearPreviewInteractionModes(bool cancelAiWait = true) {
            bool any = false;
            if (!string.IsNullOrEmpty(_eyedropperZoneId)) { _eyedropperZoneId = null; any = true; }
            if (!string.IsNullOrEmpty(_seedPickZoneId)) { _seedPickZoneId = null; any = true; }
            if (_maskView != null && _maskView.maskPaintActive) { _maskView.DeactivateBrush(); any = true; }
            if (!any && cancelAiWait && _autoTune != null) {
                // スポイトのクリックの待ちなら、クリックごと無かったことになる(塗らない)。
                CancelAutoTune();
                any = true;
            }
            if (!any && cancelAiWait && _maskView != null) {
                var ctl = _maskView.SuggestControllerIfCreated;
                if (ctl != null && ctl.CancelPending()) {
                    any = true;
                }
            }
            if (any) {
                RequestRepaint();
            }
            return any;
        }

        // 「Esc で解除」はプレビューのウィンドウにフォーカスがあるときしか届かない。武装した後にパレットや Project を触ると効かなかったので、
        // エディタ全体のキー入力を横から見る(消費しない)。公開の API ではないので、見つからない・型が違う(将来の Unity で変わった)
        // なら差し込まず、今までどおりプレビューのウィンドウだけで効く(docs/unity-version-migration.md の「公開されていない API」)。
        private static readonly System.Reflection.FieldInfo s_globalEventHandler = FindGlobalEventHandler();

        internal static bool GlobalEscapeAvailable => s_globalEventHandler != null;

        // このウィンドウがエディタ全体の Esc の受け手を差し込んでいるか。差し込んでいれば、プレビューの受け手は Esc を処理しない
        // (1 回の Esc を 2 か所で受けると、段に分けた解除が 2 段進む)。
        [System.NonSerialized] private bool _globalEscapeInstalled;

        internal bool HandlesEscapeGlobally => _globalEscapeInstalled;

        private static System.Reflection.FieldInfo FindGlobalEventHandler() {
            try {
                var field = typeof(EditorApplication).GetField("globalEventHandler",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                // ほかのツールの受け手も同じ列に並ぶ。型が違うものへ書くと、読んだ値が null になって相手の受け手を消してしまう。
                return field != null && field.FieldType == typeof(EditorApplication.CallbackFunction) ? field : null;
            } catch (System.Exception) {
                return null;
            }
        }

        // ウィンドウの OnEnable・OnDisable から呼ぶ。ここで投げると、後に続く登録・後始末が抜けるので止める。
        private void InstallGlobalEscape() {
            if (s_globalEventHandler == null) {
                return;
            }
            try {
                var current = s_globalEventHandler.GetValue(null) as EditorApplication.CallbackFunction;
                current -= OnGlobalEvent;   // 2 度差し込まない
                s_globalEventHandler.SetValue(null, current + OnGlobalEvent);
                _globalEscapeInstalled = true;
            } catch (System.Exception ex) {
                IrocaLog.Detail(LogText.EscKeyNotInstalled, ex);
            }
        }

        private void UninstallGlobalEscape() {
            if (s_globalEventHandler == null) {
                return;
            }
            try {
                var current = s_globalEventHandler.GetValue(null) as EditorApplication.CallbackFunction;
                s_globalEventHandler.SetValue(null, current - OnGlobalEvent);
                _globalEscapeInstalled = false;
            } catch (System.Exception ex) {
                IrocaLog.Detail(LogText.EscKeyNotRemoved, ex);
            }
        }

        // エディタ全体のキー入力のたびに、ほかのツールの受け手と同じ列で呼ばれる。例外を漏らすと、後ろに並んだ受け手が飛ばされる。
        private void OnGlobalEvent() {
            try {
                var e = Event.current;
                if (e != null) {
                    if (e.keyCode == KeyCode.LeftControl || e.keyCode == KeyCode.RightControl) {
                        NoteCtrlKey(e.rawType);
                    }
                    ClearModesOnEscape(e.rawType, e.keyCode, IrocaWindowFocused(), EditorWindow.focusedWindow == this);
                }
            } catch (System.Exception ex) {
                IrocaLog.Unexpected(ex);
            }
        }

        // Ctrl を押している時間(プレビューのズームが、タッチパッドのピンチを Ctrl+スクロールと見分けるのに使う。ZoomGesture)。
        [System.NonSerialized] private CtrlKeyTime _ctrlKey;

        internal CtrlKeyTime CtrlKey => _ctrlKey;

        /// <summary>
        /// ピンチを Ctrl+スクロールと見分けられるか。ピンチが Ctrl+スクロールとして届くのは Windows で、Ctrl を押したことは、Unity を
        /// 使っている間だけ届く。見分けられない間は、どちらも Ctrl+スクロールの速さで動かす。
        /// </summary>
        internal bool CanTellPinch => Application.platform == RuntimePlatform.WindowsEditor && _globalEscapeInstalled
            && UnityEditorInternal.InternalEditorUtility.isApplicationActive;

        private void NoteCtrlKey(EventType type) {
            if (type == EventType.KeyDown || type == EventType.KeyUp) {
                _ctrlKey.Note(type == EventType.KeyDown, EditorApplication.timeSinceStartup);
            }
        }

        // いろかのウィンドウ(本体・プレビュー・マスク編集)にフォーカスがあるか。AI の待ちの取り消しは、そのときだけにする
        // (Scene ビューなどで押した Esc で、いろかの待ちを消さない)。
        private static bool IrocaWindowFocused() {
            var w = EditorWindow.focusedWindow;
            return w is IrocaWindow || w is IrocaPreviewWindow || w is MaskBrushWindow;
        }

        // internal はテストが直接呼ぶため(テストの中では Event.current を作れない)。irocaFocused = いろかのウィンドウにフォーカスがある
        // (自動調整・AI の待ちを取り消してよい)。mainFocused = そのうち本体にある(書き出しの板と「広げる」は本体の表示なので、別ウィンドウの
        // Esc では動かさない)。1 回の Esc で 1 つだけ、手前にあるものから: 書き出しの板 → 構えている物 → 待ち → 「広げる」。
        internal void ClearModesOnEscape(EventType type, KeyCode key, bool irocaFocused = false, bool mainFocused = false) {
            if (type != EventType.KeyDown || key != KeyCode.Escape) {
                return;
            }
            // 入力欄の Esc は打ちかけの取り消し。IMGUI の欄は editingTextField で分かるが、UI Toolkit の欄(マスク編集のウィンドウの
            // ブラシサイズの数値欄・書き出し欄のファイル名など)はそれに出ないので、フォーカスのあるウィンドウの要素を見る。
            if (EditorGUIUtility.editingTextField || UitkTextInputFocused(EditorWindow.focusedWindow)) {
                return;
            }
            if (mainFocused && _exportView != null && _exportView.BoardOpen) {
                _exportView.CloseBoard();
                return;
            }
            if (ClearPreviewInteractionModes(cancelAiWait: irocaFocused)) {
                return;
            }
            // 何かをつまんでいる途中の Esc はその操作へのもの。書き出しの間は「戻す」のボタンと同じく動かさない。
            if (mainFocused && previewExpanded && !PointerHeld && !IsJobBlockingUI) {
                SetPreviewExpanded(false);
            }
        }

        // 入力のフォーカスの末端(数値欄なら中の文字の要素)。FocusController.focusedElement は欄をまとめた要素(SliderInt など)に
        // 付け替えて返すので、文字を打っている所か、つまみを動かしている所かを見分けられない。公開されていない API なので、
        // 見つからない(将来の Unity で変わった)ときは focusedElement で代える(数値欄の Esc で武装が外れる、前の動きに戻るだけ)。
        private static readonly System.Reflection.MethodInfo s_leafFocusedElement =
            typeof(UnityEngine.UIElements.FocusController).GetMethod("GetLeafFocusedElement",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                null, System.Type.EmptyTypes, null);

        /// <summary>ウィンドウの UI Toolkit の文字の入力欄(TextField・数値欄・スライダーの数値欄)に入力のフォーカスがあるか。</summary>
        internal static bool UitkTextInputFocused(EditorWindow window) {
            if (window == null) {
                return false;
            }
            var controller = window.rootVisualElement?.focusController;
            if (controller == null) {
                return false;
            }
            UnityEngine.UIElements.Focusable focused = null;
            try {
                focused = s_leafFocusedElement?.Invoke(controller, null) as UnityEngine.UIElements.Focusable;
            } catch (System.Exception) {
                focused = null;
            }
            focused ??= controller.focusedElement;
            for (var e = focused as UnityEngine.UIElements.VisualElement; e != null; e = e.hierarchy.parent) {
                for (var t = e.GetType(); t != null; t = t.BaseType) {
                    if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(UnityEngine.UIElements.TextInputBaseField<>)) {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// プレビューを作り直す。編集は <see cref="EditingSession.NotifyChanged"/> で知らせればここへ来る
        /// (OnEditChanged)。直接呼ぶのは、表示だけが変わるとき(ソロ表示・デバッグ表示・原本の読み直し)。
        /// </summary>
        internal void MarkPreviewDirty() {
            if (_previewView != null) {
                _previewView.previewDirty = true;
            }
        }

        /// <summary>
        /// マスクを書き換えたことを知らせ、プレビューはプロキシ段なしで作り直す。確定表示がある前提の差分更新用
        /// (AI 提案・右クリックの範囲。詳細は PreviewView.SkipProxyOnce 参照)。
        /// </summary>
        internal void NotifyMasksEditedFullRefine() {
            _previewView?.SkipProxyOnce();
            Editing.NotifyChanged(EditChange.Masks);
        }
        // プレビューが別ウィンドウ(IrocaPreviewWindow)へ切り出されているときは、そちらも
        // 再描画する。PreviewView は自分の実測値の収束・生成ジョブのポーリング・パン/ズームの
        // 反映をこの要求に頼っているため、描画先のウィンドウに届かないと表示が旧フレームで固まる。
        // プレビューの中だけが変わったときは RequestPreviewRepaint(IrocaWindow.Repaint。描いているウィンドウだけ・版は進めない)。
        internal void RequestRepaint() { BumpUiState(); Repaint(); IrocaPreviewWindow.RepaintIfOpen(); }

        // UI の版。本体の殻(IrocaWindow.Shell。エディタの更新で見て、変わったら欄を描き直す)と、
        // 別ウィンドウ(プレビュー・マスク編集)が「本体の状態が変わったか」を見る版番号。別ウィンドウは
        // OnInspectorUpdate(約 10 回/秒)でこれを見て、変わったときだけ描き直す(以前は操作しなくても毎回
        // 描き直していた)。増やすのは、プレビューの作り直しの要求(PreviewView.previewDirty)・マスクの変更
        // (MaskPaintView.maskDirty)・再描画の要求(RequestRepaint。ジョブの完了・AI の状態の変化・追い
        // 再描画もここを通る)・いろかのウィンドウへの入力(MayChangeState)・編集の合図(OnEditChanged。Undo の書き戻しも
        // ここを通る)・言語の切り替え。書き出し・自動調整の
        // 始まりと終わりは、別ウィンドウが IsJobBlockingUI を直接比べる(DrawStamp)。
        [System.NonSerialized] private int _uiStateVersion;

        internal void BumpUiState() { unchecked { _uiStateVersion++; } }

        /// <summary>
        /// マウスのボタンを押したままか(スライダーのドラッグ中など)。プレビューの作り直しはこの間を概要段で追従させ、
        /// シーンの走査などの重い読み直しはこの間を待つ。IMGUI の操作(プレビューの枠・色のウィンドウなど)は
        /// <see cref="GUIUtility.hotControl"/> を立てるが、UI Toolkit の操作要素(スライダー・数値欄のドラッグ・並べ替えなど)は
        /// 立てず、ウィンドウのパネルのポインタを捕捉する(2022.3・Unity 6 で確かめた。2026-12-11)ので、両方を見る。状態を持たずに
        /// その場で問い合わせるので、ウィンドウの外で離した・要素が外れた・ウィンドウが閉じたときに「押したまま」が残らない
        /// (捕捉は Unity が解く。パネルが無ければ偽)。別ウィンドウで描くプレビューも、ホストのこの値を見る。
        /// 押したままから離したことは、殻の見回り(<c>PollShellVersion</c>)が検出して描き直しを頼む(待たせた処理を走らせる)。
        /// </summary>
        internal bool PointerHeld => IsPointerHeld(rootVisualElement != null ? rootVisualElement.panel : null);

        /// <summary>
        /// <see cref="PointerHeld"/> の中身(テストがウィンドウを使わずに呼ぶ)。<paramref name="panel"/> でマウスのポインタを捕捉している
        /// 要素が、まだそのパネルに付いているかまで見る。捕捉したまま要素が外れると、Unity は次のイベントを配るまで捕捉を解かず、
        /// 外れた要素を返し続ける(2022.3 で確かめた)。そのまま見ると、つまんでいたカードが作り直されたときなどに「押したまま」が残る。
        /// </summary>
        internal static bool IsPointerHeld(UnityEngine.UIElements.IPanel panel) {
            if (GUIUtility.hotControl != 0) {
                return true;
            }
            if (panel == null) {
                return false;
            }
            var capturing = UnityEngine.UIElements.PointerCaptureHelper.GetCapturingElement(panel,
                UnityEngine.UIElements.PointerId.mousePointerId) as UnityEngine.UIElements.VisualElement;
            return capturing != null && capturing.panel == panel;
        }

        /// <summary>状態を変えうる入力か(描画とレイアウト・マウスの移動だけのイベントは除く)。</summary>
        internal static bool MayChangeState(EventType t) =>
            t != EventType.Layout && t != EventType.Repaint && t != EventType.Used && t != EventType.Ignore
            && t != EventType.MouseMove && t != EventType.MouseEnterWindow && t != EventType.MouseLeaveWindow;

        /// <summary>
        /// 別ウィンドウが最後に描いた時点の本体(と版番号・ジョブ中か)の記録。OnGUI の Repaint のときに
        /// 描く前に <see cref="Record"/> し、OnInspectorUpdate で <see cref="Changed"/> なら描き直す。
        /// </summary>
        internal struct DrawStamp {
            private IrocaWindow _host;
            private int _version;
            private bool _blocking;

            public void Record(IrocaWindow host) {
                _host = host;
                _version = host != null ? host._uiStateVersion : 0;
                _blocking = host != null && host.IsJobBlockingUI;
            }

            /// <param name="host">いまの本体(無い・破棄済みなら null を渡す)。</param>
            public bool Changed(IrocaWindow host) {
                // 破棄された本体も別の物として比べる(Unity の == は破棄済みを null と等しく扱う)。
                if (!ReferenceEquals(host, _host)) {
                    return true;
                }
                return host != null && (host._uiStateVersion != _version || host.IsJobBlockingUI != _blocking);
            }
        }

        /// <summary>
        /// 本体に付く別ウィンドウ(切り出したプレビュー・マスク編集)が持つ、本体の監視: 本体を見失ったときの探し直しと、
        /// 本体の様子が変わったときだけ描き直す判断。2 つのウィンドウが同じ手順を持っていたのをまとめた。本体への参照(<c>_host</c>)は
        /// ウィンドウごとにレイアウトへ保存されるので、ウィンドウの側のフィールドのまま ref で受ける。
        /// </summary>
        internal struct HostWatch {
            // 最後に描いた時点の本体の記録(Poll で、変わったときだけ描き直す)。
            private DrawStamp _drawn;
            // 本体を見失っている間に、次に探してよい時刻。
            private double _nextSearchAt;

            /// <summary>保存された参照が切れていたら(ドメインリロード・本体の作り直しなど)、既存の本体へつなぎ直す。</summary>
            public static IrocaWindow Reconnect(ref IrocaWindow host) {
                if (host == null) {
                    host = FindAnyInstance();
                }
                return host;
            }

            /// <summary>
            /// OnGUI の先頭で呼ぶ。いまの本体(無い・破棄済みなら null)を返し、Repaint なら描いた時点の本体の様子を記録する。
            /// ここでは本体を探さない(探すのは <see cref="Poll"/>。同じフレームの Layout と Repaint で見え方を変えない)。
            /// </summary>
            public IrocaWindow BeginGUI(IrocaWindow host) {
                host = host != null ? host : null;
                if (Event.current.type == EventType.Repaint) {
                    _drawn.Record(host);
                }
                return host;
            }

            /// <summary>
            /// UI Toolkit のウィンドウが状態を要素へ写した後に呼ぶ(<see cref="BeginGUI"/> の Repaint の記録と同じ。IMGUI の描画が無いので、
            /// Event.current を見ずに記録する)。いまの本体(無い・破棄済みなら null)を返す。
            /// </summary>
            public IrocaWindow Copied(IrocaWindow host) {
                host = host != null ? host : null;
                _drawn.Record(host);
                return host;
            }

            /// <summary>次の <see cref="Poll"/> で、間隔を待たずに本体を探す(「Iroca を開く」を押した直後)。</summary>
            public void SearchSoon() => _nextSearchAt = 0;

            /// <summary>
            /// OnInspectorUpdate(約 10 回/秒)で呼ぶ。本体を見失っていれば間隔を空けて探し、本体の様子が最後に描いたときから
            /// 変わっていれば true(呼ぶ側が描き直す)。操作していない間は false。
            /// </summary>
            public bool Poll(ref IrocaWindow host) {
                if (host == null && EditorApplication.timeSinceStartup >= _nextSearchAt) {
                    _nextSearchAt = EditorApplication.timeSinceStartup + HostSearchIntervalSeconds;
                    host = FindAnyInstance();
                }
                return _drawn.Changed(host != null ? host : null);
            }
        }

        // 別ウィンドウが本体を見失っているとき、探し直す間隔(探すのはエディタ内の全オブジェクトの走査)。
        internal const double HostSearchIntervalSeconds = 1.0;

        // Play 中のリロード直後に待たせているプレビューを、次の Layout から始めるフラグ(TrackDeferredPreview)。
        [System.NonSerialized] private bool _resumeDeferredPreview;

        /// <summary>
        /// Play を始めたときのドメインリロードの直後に待たせている、原本の読み直しとプレビューの作り直し
        /// (<see cref="PreviewView.SourceLoadDeferred"/>)を、このウィンドウか切り出したプレビューが操作されたら
        /// (マウスが入る・動く・クリック・スクロール・キー)始める。両ウィンドウの OnGUI の先頭で呼ぶ。
        /// 操作されたイベントの途中で描くものを変えると IMGUI がエラーを出すので、始めるのは次の Layout から。
        /// 待っている間はマウスの移動と出入りも受け取る(乗せただけで始まるように)。
        /// </summary>
        internal void TrackDeferredPreview(EditorWindow from) {
            bool deferred = _previewView != null && _previewView.SourceLoadDeferred;
            if (deferred) {
                var type = Event.current.type;
                if (type == EventType.Layout && _resumeDeferredPreview) {
                    _previewView.EndSourceLoadDeferral();
                    deferred = false;
                } else if (!_resumeDeferredPreview && IsDeferredPreviewTrigger(type)) {
                    _resumeDeferredPreview = true;
                    RequestRepaint();
                }
            }
            if (!deferred) {
                _resumeDeferredPreview = false;
            }
            // スポイト・ブラシ・開発者向けの「カーソルの下の島を表示」の間も、マウスの移動と出入りを受け取る(見本・カーソル・
            // 島の情報をマウスに付いて動かす。PreviewView.HandleHoverRepaint)。ほかのときは受け取らない(動かすたびに OnGUI が走るため)。
            // 本体は、プレビューを描いているときだけ(切り出し中・縦並びの本体はプレビューを描かないので、受け取っても動かす物が無い)。
            bool hover = WantsPreviewHover && (!ReferenceEquals(from, this) || DrawsPreviewInWindow);
            bool track = deferred || hover;
            if (from.wantsMouseMove != track) {
                from.wantsMouseMove = track;
            }
            if (from.wantsMouseEnterLeaveWindow != track) {
                from.wantsMouseEnterLeaveWindow = track;
            }
        }

        /// <summary>
        /// プレビューの上でマウスの位置に付いて動くものを出しているか(スポイトの見本・ブラシのカーソル・開発者向けの
        /// 「カーソルの下の島を表示」)。島の情報は、以前はここに入っておらず、マウスを動かしても付いて来なかった
        /// (クリックなど、ほかのきっかけで描き直したときの位置に出たまま)。
        /// </summary>
        private bool WantsPreviewHover =>
            !string.IsNullOrEmpty(_eyedropperZoneId) || (_maskView != null && _maskView.maskPaintActive)
            || UvDetailOverlay.HoverActive;

        private static bool IsDeferredPreviewTrigger(EventType t) =>
            t == EventType.MouseEnterWindow || t == EventType.MouseMove || t == EventType.MouseDown
            || t == EventType.MouseUp || t == EventType.MouseDrag || t == EventType.ScrollWheel
            || t == EventType.ContextClick || t == EventType.KeyDown
            || t == EventType.DragUpdated || t == EventType.DragPerform;

        /// <summary>
        /// ディスク上のソース画素が変わったときに呼ぶ（エクスポートで元ファイルを上書きした等）。
        /// プレビューはディスクの現物を読み直して処理するため、ここで無効化しないと
        /// 「旧画素 × 1 回再着色」を表示したまま実出力だけが「上書き済み画素 × もう 1 回再着色」
        /// ＝二重適用になる。
        /// </summary>
        internal void InvalidateSourceAndRepaint() {
            // 走っている自動調整と AI 提案の要求は、古い画素のもの。AI のサービスが持つ古い原本の参照も手放させる
            // (同じ鍵のまま持ち続けると、原本がもう 1 枚残る。8K で 256MB)。
            AbortAutoTuneForEditChange();
            _maskView?.SuggestControllerIfCreated?.OnSourceChangedOrClosing();
            _previewView?.InvalidateSourceCache();
            MarkPreviewDirty();
            Repaint();
        }

        /// <summary>
        /// テクスチャが無くなった(外した・Undo で「なし」へ戻った・Project で消した)なら、前のテクスチャから作った画素・色の表・UV の地図と、
        /// AI のサービスが持つ原本の参照を手放す。描く側はテクスチャが無いと何もせずに戻るので、ここで手放さないとウィンドウを閉じるまで
        /// 残る(4K で 200MB ほど)。マスクと編集内容には触らない(Undo で戻る)。テクスチャがある間は何もしない
        /// (別のテクスチャへ替えるときに作業配列まで返すと、次の最初のクリックが遅くなる)。
        /// </summary>
        internal void ReleaseSourceIfNone() {
            // Project で消したテクスチャは参照が残るので、Unity の == で見る。
            if (SourceTexture != null) {
                return;
            }
            _maskView?.SuggestControllerIfCreated?.OnSourceChangedOrClosing();
            _previewView?.InvalidateSourceCache();
            _maskView?.MeshParts?.ReleaseMap();
            NativeMemoryLifecycle.ReleaseWhenIdle();
        }

        /// <summary>
        /// Project で何かが消された。開いているテクスチャだったら、持っている画素を手放す。ほかの物の削除でも毎回呼ばれるので、画素を
        /// 持っているときだけ動く。
        /// </summary>
        internal void OnAssetsDeleted() {
            if (SourceTexture == null && Editing.Sources.Pixels != null) {
                ReleaseSourceIfNone();
                RequestRepaint();
            }
        }

        // internal は WindowOutputParityTests が書き出しを直接始めるため(保存される名前は変わらない)。
        [SerializeField] internal ExportView _exportView = new ExportView();
        // internal は OldFormatLoadTests がプリセットを直接読み込むため(保存される名前は変わらない)。
        [SerializeField] internal PresetsView _presetsView = new PresetsView();
        [SerializeField] internal MaskPaintView _maskView = new MaskPaintView();
        [SerializeField] private PreviewView _previewView = new PreviewView();
        // プレビューを別ウィンドウ(IrocaPreviewWindow)へ切り出すときの描画委譲先。
        // 状態の所有はここ(本体)のまま＝どちらのウィンドウで描いてもズーム/比較/マスクは同じ。
        internal PreviewView Preview => _previewView;

        // プレビューの計算(PreviewPipeline)が読む状態と知らせ先。
        Texture2D IPreviewPipelineHost.SourceTexture => SourceTexture;
        EditingSession IPreviewPipelineHost.Editing => Editing;
        ColorZone IPreviewPipelineHost.SoloZone => SoloZone;
        void IPreviewPipelineHost.RetainZoneInputs(ICollection<string> liveZoneIds) => RetainAutoTuneInputs(liveZoneIds);
        void IPreviewPipelineHost.RequestRepaint() => RequestRepaint();
        void IPreviewPipelineHost.PublishDebugCapture(IDebugCapture capture) => LatestDebugCapture = capture;

        // 編集中の文書。原本の画素と編集中のマスクを持ち、ゾーンの操作を文書(Doc)の Undo に記録する。
        [System.NonSerialized] private EditingSession _editing;
        internal EditingSession Editing => _editing ??= new EditingSession(Doc);

        // partial class 内のコードが、集約前と同じフィールド名のまま Session 内のフィールドへ
        // アクセスできるようにするブリッジ。新規コードは Session.xxx を直接参照してよい。
        private List<ColorZone> zones { get => Session.zones; set => Session.zones = value; }
        private EditMode editMode { get => Session.editMode; set => Session.editMode = value; }

        // ShowWindow が確保する既定サイズ（内訳は ShowWindow 内のコメント参照）。
        private const float DefaultWindowWidth = IrocaUiConsts.Layout.LeftColumnMin + IrocaUiConsts.Layout.PreviewColumnReserve; // 320 + 408 = 728
        private const float DefaultWindowHeight = 786f; // 実測値

        [MenuItem(IrocaUiConsts.MenuPath, priority = 100)]
        public static void ShowWindow() {
            // 大きさを決めるのは新しく作ったときだけ。開いているウィンドウの position に代入すると、ドッキング中のウィンドウは
            // Unity がドッキングから外して浮かせる(タブが複数ある区画・分割の中にある場合)。
            bool wasOpen = HasOpenInstances<IrocaWindow>();
            var window = GetWindow<IrocaWindow>(Localization.WindowTitle);
            // アイコン名に "d_" を付けないこと。IconContent は装飾なしの名前を渡すと
            // ダークスキンのとき自動で "d_" 版を探す(無ければ素の名前へフォールバックする)。
            // "d_" を書くとライトスキンでもダーク用アイコンが出る。
            window.titleContent = new GUIContent(
                Localization.WindowTitle,
                EditorGUIUtility.IconContent("Image Icon").image);
            // 英語の「Open Folder」「Show in Project」が、並べて省略なしで入る幅(340 では 4px 足りなかった)。
            window.minSize = new Vector2(350, 500);
            // 中身が要求するぶんだけの既定サイズ。どちらも実ウィンドウのキャプチャで詰めた値で、
            // これ未満にすると設定行の右端が切れるか、プレビューにスクロールバーが出る。
            //   幅 728 = 左カラム 320(Layout.LeftColumnMin=設定行がすべて見える幅)
            //          + プレビュー予約 408(Layout.PreviewColumnReserve)
            //   高さ 786 = 上部テクスチャ欄＋プレビュー章の見出し/操作行＋エクスポート欄
            //          (新規保存 ON のファイル名行込み)を積んでも、等倍(100%)の
            //          MaxSize(384)px プレビューが縦スクロールバーなしで収まる高さ
            //          (実測で数十 px の余裕。設定列を見渡せるぶんとして残す)。
            if (!wasOpen && (window.position.width < DefaultWindowWidth || window.position.height < DefaultWindowHeight)) {
                window.position = new Rect(window.position.x, window.position.y, DefaultWindowWidth, DefaultWindowHeight);
            }
        }

        /// <summary>
        /// 開いている IrocaWindow を 1 つ返す（無ければ null）。別ウィンドウ（プレビュー / マスク編集）が
        /// ドメインリロード後などに本体へ再接続するときの規則で、複数ある場合は先に開いたもの
        /// (<see cref="EditingSessionRegistry"/>)。
        /// </summary>
        internal static IrocaWindow FindAnyInstance() => EditingSessionRegistry.First as IrocaWindow;

        /// <summary>
        /// 別ウィンドウ（プレビュー。IMGUI）で本体が見つからないときの案内と「Iroca を開く」ボタン(マスク編集のウィンドウは UI Toolkit で
        /// 同じものを出す。MaskBrushPalette)。
        /// 押して本体を開いたら true(呼び出し側はすぐ探し直す)。
        /// </summary>
        internal static bool DrawMissingHostNotice() {
            EditorGUILayout.HelpBox(Localization.BrushPaletteNoHost, MessageType.Info);
            if (!GUILayout.Button(TempContent.Of(Localization.OpenIrocaWindow, Localization.OpenIrocaWindowTooltip))) {
                return false;
            }
            ShowWindow();
            return true;
        }

        /// <summary>
        /// 通知を出す。Unity の通知は長い行に合わせて文字を縮める(狭いウィンドウでは読めない)ので、ウィンドウの幅で折り返してから出す。
        /// ウィンドウの中も、ビュー(_host.ShowNotification)からも、通知は全部ここを通す。出しておく長さは文の長さで決める。
        /// </summary>
        internal new void ShowNotification(GUIContent notification) =>
            ShowNotification(notification, NotificationText.ReadSeconds(notification?.text));

        /// <summary>
        /// 出しておく長さ(秒)を決めて通知を出す。プレビューを別ウィンドウで見ているときは、そちらに出す(本体に出すと、右クリックの
        /// 結果などが見ている所に出ず、押しても何も起きないように見える)。同じ文が 2 つ並ばないよう、出すのはどちらか片方。
        /// </summary>
        internal new void ShowNotification(GUIContent notification, double fadeoutWait) {
            var preview = IrocaPreviewWindow.ShownFor(this);
            bool mainInUse = focusedWindow == this || focusedWindow is MaskBrushWindow;
            if (preview != null && NotifiesInPreviewWindow(_windowShown, mainInUse)) {
                preview.Notify(notification, fadeoutWait);
                return;
            }
            base.ShowNotification(NotificationText.Wrap(notification, position.width), fadeoutWait);
        }

        /// <summary>
        /// プレビューの別ウィンドウが見えているとき、通知をそちらに出すか。結果は数秒後に届くことがあり、その間にほかのウィンドウへ
        /// 移っていることもあるので、「プレビューを操作中」ではなく「本体かマスク編集を操作中でない」で決める。本体が裏のタブなら、
        /// 本体に出しても見えない。
        /// </summary>
        internal static bool NotifiesInPreviewWindow(bool mainShown, bool mainInUse) => !mainShown || !mainInUse;

        /// <summary>プレビューの別ウィンドウの下端に、本体の下端と同じジョブの帯を描く(押したときの処理も同じ)。</summary>
        internal void DrawJobOverlayInPreviewWindow() => DrawJobOverlay();

        /// <summary>ジョブの帯に出る進みを表す番号(変わったら描き直す)。ジョブ中でなければ -1。</summary>
        internal int JobProgressStamp {
            get {
                if (_exportView != null && _exportView.IsExporting) {
                    return _exportView.ProgressPercent;
                }
                var run = _autoTune;
                return run == null ? -1
                    : Mathf.RoundToInt(run.Progress * 100f) * 100 + (int)run.Status * 10 + (run.EvidencePreparing ? 1 : 0);
            }
        }

        // internal は WindowRestoreTests が Unity の再起動後の復元を再現するために呼ぶため(Unity からの呼び出しは変わらない)。
        internal void OnEnable() {
            // 開いている編集の一覧に載せる(別ウィンドウ・自動化・非破壊ビルドはここから探す)。OnDisable の最後で外す。
            EditingSessionRegistry.Register(this);
            // ドメインリロードの書き戻しはここで取り込むので、次の Undo の目印として残さない。
            Doc.ConsumeRestored();
            AdoptDocumentAfterEnable();
            _exportView ??= new ExportView();
            _exportView.Initialize(this);
            _presetsView ??= new PresetsView();
            _presetsView.Initialize(this);
            _maskView ??= new MaskPaintView();
            _maskView.Initialize(this);
            _previewView ??= new PreviewView();
            _previewView.Initialize(this);
            _savedAtDisable = false;
            // 保存の失敗のフラグは直列化されて再読み込みを越える。閉じる前の確認もそれに合わせる。
            SyncUnsavedChangesWithSaveFailure();
            // 編集の合図(プレビュー・重ね表示・自動保存)。この後の読み込みも編集として受ける。
            SubscribeEditChanges();
            EnsureAllZoneIds();
            // AssetWatcher の delete フックを取りこぼした場合の保険として、
            // ウィンドウを開いた時に MaskCache / SessionCache の orphan ファイルを掃除する。
            MaskFileStore.CleanupOrphans();
            SessionFileStore.CleanupOrphans();

            // 新しく開いたとき（SourceTexture 未設定）と、Unity を起動して最初の有効化（レイアウトからの復元）では、
            // 前回編集していたテクスチャを自動ロードし、そのテクスチャのセッション（ゾーン/色/処理設定）＋
            // マスクをディスクからまるごと復元する。
            // レイアウト復元では SourceTexture と Session も控えから戻るが、Unity がレイアウトを書くのは
            // 正常終了のときだけなので、落ちた後の起動では最後に正常終了したときの古い編集内容が戻る。それを
            // 使うと、次の保存（ドメインリロード・閉じる）で自動保存済みの新しい編集とレシピを上書きしていた。
            // ディスクは編集のたびの自動保存と終了時の保存があるので、レイアウトより古くならない。
            // ドメインリロードでは直前の OnDisable で保存したメモリ上の状態をそのまま使い、マスクバッファの
            // 再展開だけ行う。
            bool firstSinceEditorStart = MarkEnabledSinceEditorStart();
            RestoreMaskHistoryAfterReload(firstSinceEditorStart);
            if (SourceTexture == null || firstSinceEditorStart) {
                // 結び付き(レシピ)もレイアウトのものを使わず決め直す。落ちる前に別のレシピへ結び替えていると、レイアウトには古い方が
                // 残っていて、そちらを読み・そちらへ保存していた。決め直しは、結び付けるたびにディスクへ覚えたレシピを使う(RecipeFor)。
                if (firstSinceEditorStart) {
                    Doc.boundRecipe = null;
                }
                // 前回のテクスチャを解決できなければ、今のテクスチャ（レイアウトのもの）のまま読む。
                TryAutoLoadLastEditedTexture();
                if (SourceTexture != null) {
                    LoadPersistedSessionForCurrentTexture();
                }
                // 新しく開いたウィンドウの宛先は全ゾーン共通のまま。テクスチャを選び直したときと同じく、先頭のゾーンを直す対象にする
                // (共通のままだと、右クリックにゾーン宛の項目が出ず、ブラシも全ゾーン共通へ塗る)。
                _maskView.ResetActiveTarget();
            } else {
                // 読めなかったフラグは再読み込みで消える(ここではセッションを読み直さない)ので、読めるかを確かめ直す。
                Editing.RecheckSessionFile(adoptMissed: true);
                bool fileHasMasks = _maskView.RestoreFromSession();
                // 再読み込みの前にファイルへ書けなかったら、ファイルのマスクは古い。今の版は履歴にある。履歴も無ければ、保存の失敗でも
                // レシピには書けているので、そちらを読む(古いファイルのマスクで続けると、次の保存でレシピも古くなる)。
                // ただし、マスクのファイルもセッションのファイル(RecheckSessionFile)と同じ規則で、読めないまま空で開いた後に読めるように
                // なったら(ファイルに層がある・今の版は空・レシピが結び付いていない)ファイルの方を採る。履歴の空の版を戻すと、次の保存で
                // ファイルを消す(読めなかったフラグは再読み込みで消えている)。
                if (fileHasMasks && BoundRecipe == null && Editing.CurrentMaskVersionIsEmpty) {
                    Editing.CommitMaskEdit();
                } else if (Editing.RestoreCurrentMasksFromHistory()) {
                    _maskView.maskDirty = true;
                } else if (_lastSaveFailed) {
                    _maskView.RestoreMasksFromBoundRecipe();
                }
            }
            // 今のマスクを Undo の履歴の起点にする。
            Editing.AdoptMasksAfterEnable();
            RememberEditedTarget();
            RefreshUnboundRecipeCount(force: false);

            // Play を始めたときのドメインリロードの直後は、原本の読み直しと色替えの計算し直しを、ウィンドウが
            // 操作されるまで待つ(PreviewView.SourceLoadDeferred)。Play 中以外は今までどおりすぐ読む。
            if (!firstSinceEditorStart && EditorApplication.isPlayingOrWillChangePlaymode) {
                _previewView.DeferSourceLoad();
            }

            // Unity 標準 Undo の戻り/進みに合わせて、編集中のマスクを履歴から戻す。
            // 二重購読を避けるため一度外してから登録する（PreviewJobMainThread.Install と同じ防御）。
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
            AssemblyReloadEvents.beforeAssemblyReload -= SpillMaskHistoryBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload += SpillMaskHistoryBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload -= CancelExportBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload += CancelExportBeforeReload;
            // 非破壊ビルドの直前に、編集中の内容を結び付いたレシピへ書き出す。
            NonDestructiveApplier.BeforeApply -= FlushToBoundRecipe;
            NonDestructiveApplier.BeforeApply += FlushToBoundRecipe;
            // 結び付いたレシピが外(git など)で書き換わっていたら、上書きせずに読み直す。
            CheckRecipeAfterEnable();
            // Scene でモデルをクリックした場所をプレビューで示す(クリックは横から見るだけで消費しない)。
            InstallSceneClick();
            InstallGlobalEscape();
            // ジョブの進み具合と、予約した描き直しの監視(IrocaWindow.Repaint)。
            InstallRepaintWatch();

            // AI(Sentis + 配布モデル)の準備は、ウィンドウ上部の非モーダルな帯で案内する
            // (AiSetupView)。以前はここで delayCall からモーダルを
            // 出していたが、開いた瞬間に Editor 全体がブロックされるうえ、「あとで」を選ぶと
            // 案内ごと消えて「自動調整だけが黙って使えない」状態が残った(2026-09-11 の UX 見直し)。
            // 自動調整を押した時点で AI が無ければ、そのときは従来どおりダイアログで案内する
            // (ユーザーの操作に対する直接の応答なので、そこはモーダルでよい)。
        }

        private void OnDisable() {
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            AssemblyReloadEvents.beforeAssemblyReload -= SpillMaskHistoryBeforeReload;
            AssemblyReloadEvents.beforeAssemblyReload -= CancelExportBeforeReload;
            NonDestructiveApplier.BeforeApply -= FlushToBoundRecipe;
            UnsubscribeEditChanges();   // ここで保存するので自動保存の予定は消す
            UninstallSceneClick();
            UninstallGlobalEscape();
            UninstallRepaintWatch();
            // ウィンドウを閉じたら、シーンのアバターへの編集中の表示もやめる(登録済みならレシピの表示に戻る)。
            LivePreview.SetTarget(null, null);
            // 自動調整は EditorApplication.update に張っているので、ドメインリロード・
            // ウィンドウ無効化で残さない（届いた提案は捨てる）。
            CancelAutoTune();
            _previewView?.Suspend();
            // 閉じたら作業配列(ネイティブメモリ)を OS へ返す。取り消したプレビューなど計算中の分は、走り終わってから返す。
            NativeMemoryLifecycle.ReleaseWhenIdle();
            _maskView?.SuspendTransientState();
            SavePersistedSessionForCurrentTexture();
            _savedAtDisable = true;
            RememberLastEditedTexture();
            // 外すのは最後(閉じる途中の処理からは、まだ開いている編集として見える。型で探していたときと同じ)。
            EditingSessionRegistry.Unregister(this);
        }

        // OnDisable で保存を済ませたか。ウィンドウを閉じると OnDisable の直後に OnDestroy が来るので、同じ保存(全マスクの符号化と
        // 中身の比べ)をもう一度しない。OnEnable で下ろす。
        [System.NonSerialized] private bool _savedAtDisable;

        private void CancelExportBeforeReload() => _exportView?.CancelForReload();

        private void OnUndoRedoPerformed() {
            // 戻った状態への色や印の移り変わりが終わるまで起こしておく(メニューから戻したときは、ウィンドウに入力が来ない)。
            UiAwake.Keep(rootVisualElement, PressMotionSeconds);
            bool restored = Doc.ConsumeRestored();
            bool textureChanged = restored && SourceTexture != _editedTexture;
            if (textureChanged) {
                _maskView?.RememberTargetIdOf(_editedTexture);
            }
            // 登録より前の記録まで戻って同じテクスチャのまま外れると、以後の編集はレシピに入らず、開き直すと古いレシピが正として読まれて、
            // その後の編集が消える(_recipeKeptOverUndo)。
            if (restored && !textureChanged && Doc.boundRecipe == null && _editedRecipe != null && _editedRecipe == _recipeKeptOverUndo) {
                Doc.boundRecipe = _editedRecipe;
            }
            if (restored) {
                RememberEditedTarget();
                SessionPersistence.RememberBoundRecipe(SourceTexture, Doc.boundRecipe);
                RefreshUnboundRecipeCount(force: false);
            }
            // レシピも Undo で前の中身へ戻ったなら、外での書き換えと取り違えない(ウィンドウの状態の書き戻しとは別に見る)。
            AdoptRecipeAfterUndo();
            // 関係ない Undo(シーンのオブジェクトの移動など)で、全マスクの再展開とフル解像度の
            // 再生成を走らせない。
            if (!restored) {
                return;
            }

            // 布の場所は Undo の履歴に載らない。テクスチャが戻ったなら、そのテクスチャの保存から読み直す。
            if (textureChanged) {
                Editing.ReloadClothArea();
            }

            // ☰ で掴んだ番号は、ゾーンの並びが戻ると別のゾーン(か無いゾーン)を指す。
            CancelZoneDrag();
            AbortAutoTuneForEditChange();
            // 文書のマスクの版の番号が Undo で戻ったら、編集中のマスクをその版へ戻してオーバーレイ・プレビューを更新させる。
            if (_maskView != null) {
                bool masksTooOld = !Editing.RestoreMasksAfterUndo();
                if (masksTooOld) {
                    ShowNotification(new GUIContent(Localization.NotifyMaskUndoTooOld));
                    // テクスチャも戻ったのにマスクが残ると、次の保存で別のテクスチャのマスクを書き込む。保存済みのマスクを読む。
                    if (textureChanged) {
                        _maskView.RestoreFromSession();
                    }
                }
                // 戻せない版へ戻ったまま(ゾーンと設定は戻ったのにマスクは新しいまま)なら、今のゾーンに無いゾーンのマスクを外す(残すと、
                // 消えたゾーンのマスクが保存され、同じゾーンが戻ると何の知らせもなくまた適用される)。続く Undo でゾーンだけが減ったとき(版の番号は
                // 変わらない)も外す。知らせはウィンドウの帯(MaskUndoTooOld)。
                if (!textureChanged && Editing.MasksNewerThanDocument && Editing.RetainMasksOfCurrentZones()) {
                    _maskView.maskDirty = true;
                }
                // ゾーンの並びが戻っても、いま直しているゾーンを指し続ける(番号は Undo で巻き戻らない)。
                _maskView.FollowActiveTargetAfterUndo();
                // 保留中の AI 提案は Undo 前の状態に対する提案なので重ねない
                int dropped = _maskView.SuggestControllerIfCreated?.OnUndoRedoPerformed() ?? 0;
                if (dropped > 0 && !masksTooOld) {
                    ShowNotification(new GUIContent(string.Format(Localization.NotifyAiSuggestDroppedFormat, dropped)));
                }
            }
            if (textureChanged) {
                AfterTextureRestoredByUndo();
            }
            // スポイト位置（ColorZone.sampleUV）はシリアライズ対象なので、sampleColor と対で
            // Undo が書き戻す。ここで手当てする必要はない。
            Editing.NotifyChanged(EditChange.Replaced);
            // UI の版も進める(殻と別ウィンドウが描き直す)。
            RequestRepaint();
        }

        // Undo/Redo でテクスチャが戻ったとき、文書の外にあるテクスチャごとの状態を合わせる。
        private void AfterTextureRestoredByUndo() {
            ForgetAutoTuneRecords();
            // 読めなかったフラグは戻す前のテクスチャのもの。残したままだと、読めなかったファイルを空の保存で削除する。
            Editing.RecheckSessionFile(adoptMissed: false);
            _maskView?.RecheckMaskFile();
            // いま直しているゾーンは文書の外。
            _maskView?.RestoreTargetOf(SourceTexture);
            // 書き出しの既定の名前と、前のテクスチャの書き出しのエラー・行き先。
            _exportView?.OnSourceTextureChanged();
            string path = CurrentTexturePath(SourceTexture);
            if (path != null) {
                _exportView?.SetSourceTextureBaseName(Path.GetFileNameWithoutExtension(path));
            }
            // AI 提案の途中の要求は前のテクスチャのもの。
            _maskView?.SuggestControllerIfCreated?.OnSourceChangedOrClosing();
            RememberLastEditedTexture();
            ReleaseSourceIfNone();
        }

        /// <summary>
        /// このテクスチャから処理用の画素を取れるか。Read/Write が無効でも、原本が
        /// PNG/JPG ならファイルを直接読めるので作業できる（プレビュー・自動調整・
        /// 書き出しはいずれも同じ true source 経路を使う）。UI の可否判定はこれを見る。
        /// </summary>
        internal bool CanReadSource(Texture2D tex) =>
            tex != null && (TextureIO.IsReadable(tex)
                || (_previewView != null && _previewView.CanProvideSourcePixels(tex)));

        internal ColorZone FindZoneById(string id) => Editing.FindZoneById(id);

        private void OnDestroy() {
            // PreviewJob 内部の CancellationToken でバックグラウンドタスクを即時中断し、
            // 以降の apply / onError も _disposed フラグで抑止する。
            _previewView?.Dispose();
            _exportView?.Dispose();
            CancelAutoTune();
            if (!_savedAtDisable) {
                SavePersistedSessionForCurrentTexture();
            }
            RememberLastEditedTexture();
            _maskView?.ReleaseOverlayTextures();
            // 編集中のマスク(ヒープの外)も返す。手放すのはここだけで、マスクは直前に保存済み(OnDisable は保存より前に
            // 後片付けを呼ぶので、そこでは手放さない。空のマスクを保存してファイルを消してしまう)。
            _editing?.Masks.Clear();
            _editing?.Masks.DropClothArea();
            _editing?.MaskHistory.Clear();
            ReleaseDocument();
            // 閉じた後も AI の推論のワーカーが GPU のメモリを持ち続けないように(次に開いたら作り直す)。
            // ほかのウィンドウ・自動化の要求が残っていれば、それが終わるまで手放さない。
            AiSuggestBroker.ReleaseGpuIfUnused();
        }

        /// <summary>
        /// 現在の zones に対して id 未設定のものへ GUID を振る。
        /// </summary>
        internal void EnsureAllZoneIds() => Editing.EnsureAllZoneIds();

        // 編集中のマスクをマスクのファイル(MaskCache)へ書く(プリセットでマスクを読み込んだ直後)。
        internal void SaveMasksToFile() => _maskView?.SaveToSession();
        internal void WriteMaskToPreset(IrocaPresetData data) => _maskView?.WriteToPreset(data);
        internal void ResetActiveMaskTarget() => _maskView?.ResetActiveTarget();

        internal MaskSnapshot BuildMaskSnapshot() => _maskView?.BuildSnapshot();

        /// <summary>
        /// 裏で作っている布の場所(モデルの UV の島の中)を、届くまで待って編集内容へ入れる。編集内容を外へ出す前(書き出し・登録・ビルド・自動化が読むとき)に呼ぶ。
        /// </summary>
        internal void FinishClothArea(bool always = false) => _maskView?.MeshParts?.FinishClothArea(always);

        // ─────────────── セッション永続化（テクスチャ GUID 単位） ───────────────
        // マスクは MaskFileStore、ゾーン・色・処理設定は SessionFileStore が、それぞれ
        // テクスチャ GUID 単位でディスク保存する。ウィンドウを閉じても、開き直した
        // テクスチャの編集内容がまるごと復元される。前回編集テクスチャは EditorPrefs に
        // 記憶し、初回オープン時に自動ロードする。どこから読み・どこへ書くかは SessionPersistence。

        // internal は EditMode テストが開発者の値を退避して差し替えるため。
        internal static string LastTextureGuidPrefKey => SessionPersistence.LastTextureGuidPrefKey;

        // このウィンドウが Unity の起動後に有効化されたかのフラグ。SessionState は Unity を閉じると消え、
        // ドメインリロードでは残る。ウィンドウの instanceID はドメインリロードで変わらない。
        // internal は WindowRestoreTests がフラグを消して再起動を再現するため。
        internal string EnabledSinceEditorStartKey => IrocaPrefs.WindowEnabledPrefix + GetInstanceID();

        /// <summary>Unity を起動してからこのウィンドウの最初の有効化なら true（フラグを立てる）。ドメインリロード後は false。</summary>
        private bool MarkEnabledSinceEditorStart() {
            string key = EnabledSinceEditorStartKey;
            bool first = !SessionState.GetBool(key, false);
            SessionState.SetBool(key, true);
            return first;
        }

        // SessionCache ファイルが「存在するのに読めなかった」か(フラグと規則の持ち主は EditingSession。マスクのファイルのフラグも同じ)。
        internal bool SessionLoadFailed => Editing.SessionLoadFailed;

        // 最後の保存でファイルに書けなかったか(直るまでウィンドウに帯を出す)。再読み込みの後にマスクをどこから戻すかにも使うので直列化する。
        [SerializeField] private bool _lastSaveFailed;
        internal bool LastSaveFailed => _lastSaveFailed;

        private static string CurrentTexturePath(Texture2D tex) => SessionPersistence.TexturePathOf(tex);

        /// <summary>
        /// 現在のテクスチャのマスク＋セッション（ゾーン/色/処理設定）をディスクへ保存する(書く順と読めなかったフラグの扱いは
        /// <see cref="EditingSession.Save"/>)。
        /// ファイルに書けなかったら false（呼び出し側でユーザー通知に使う。ウィンドウの帯は <see cref="LastSaveFailed"/>）。
        /// internal は RecipeSyncTests が直接呼ぶため。
        /// </summary>
        internal bool SavePersistedSessionForCurrentTexture() {
            // マスクの画面がまだ無ければ、マスクは読み込んでいない(空のマスクを書くとファイルを消す)。
            bool ok = Editing.Save(saveMasks: _maskView != null, out bool recipeChangedOutside);
            // 外(git など)で書き換わったレシピを、ウィンドウの古い内容で上書きしない。ウィンドウが残るならレシピから読み直す。
            if (recipeChangedOutside) {
                ScheduleRecipeReload();
            }
            OnSaved(ok);
            return ok;
        }

        // 保存の結果(書けなかった間だけ、ウィンドウに帯を出し、閉じる前に確かめる)。
        private void OnSaved(bool ok) {
            if (ok == _lastSaveFailed) {
                RequestRepaintIfAlive();
            }
            _lastSaveFailed = !ok;
            SyncUnsavedChangesWithSaveFailure();
        }

        // 自動保存の結果。「広げる」の間は保存の失敗の帯が隠れているので、失敗し始めたときに 1 回だけ知らせる。
        private void OnSavedInBackground(bool ok) {
            bool startedFailing = !ok && !_lastSaveFailed;
            OnSaved(ok);
            if (startedFailing && this != null && previewExpanded) {
                ShowNotification(new GUIContent(Localization.EditSaveFailed));
            }
        }

        /// <summary>自動保存(<see cref="EditingSession.SaveInBackground"/>)。書けたかは後で <see cref="OnSavedInBackground"/> に届く。</summary>
        internal void SaveSessionInBackground() {
            Editing.SaveInBackground(saveMasks: _maskView != null, OnSavedInBackground, out bool recipeChangedOutside);
            if (recipeChangedOutside) {
                ScheduleRecipeReload();
            }
        }

        /// <summary>
        /// 保存に失敗している間だけ、Unity に「保存していない変更がある」と知らせる(ウィンドウを閉じる前に Unity 標準の確認が出る)。
        /// 確認なしに閉じると、閉じる処理が文書と Undo の記録を手放すので、Ctrl+Z でも戻せない。保存が通っている間は立てない
        /// (タブに「*」が出て、閉じるたびに確認が出るのを避ける)。
        /// </summary>
        private void SyncUnsavedChangesWithSaveFailure() {
            if (this == null || hasUnsavedChanges == _lastSaveFailed) {
                return;
            }
            saveChangesMessage = Localization.EditSaveFailedCloseMessage;
            hasUnsavedChanges = _lastSaveFailed;
        }

        /// <summary>
        /// 閉じる前の確認で「保存」を選んだとき: 保存をもう一度試す。失敗したらフラグを立てたままにして、閉じない
        /// (Unity は、ここから戻った後も <c>hasUnsavedChanges</c> が立っていれば閉じるのをやめる)。
        /// 「破棄」は既定のまま(フラグを下ろして閉じる。選んだ人は保存していない編集を失ってよいと言っている)。
        /// </summary>
        public override void SaveChanges() {
            if (SavePersistedSessionForCurrentTexture()) {
                base.SaveChanges();
            }
        }

        // 閉じる途中(OnDestroy)の保存からも呼ばれる。
        private void RequestRepaintIfAlive() {
            if (this != null) {
                Repaint();
            }
        }

        /// <summary>
        /// 現在のテクスチャに保存済みのセッション（ゾーン/色/処理設定）を読み込んで適用し、
        /// 続けてマスクを復元する。保存が無ければ既定値（空ゾーン）にリセットする。
        /// テクスチャ切替時・初回自動ロード時に呼ぶ。
        /// </summary>
        private void LoadPersistedSessionForCurrentTexture() {
            AbortAutoTuneForEditChange();
            ForgetAutoTuneRecords();
            Editing.ForgetSessionLoadFailure();
            // 非破壊のレシピがあればそれが正(マスクも含めてレシピから読む)。
            if (TryLoadSessionFromRecipe()) {
                return;
            }

            // 読み込めた内容 or 既定値で Session をまるごと置き換える。maskState は空にしておき、
            // 直後の RestoreFromSession がディスクのマスクファイルから読み直して上書きする
            // （マスクが無ければ空のまま＝正しい）。
            Editing.LoadSessionFromFile();

            _maskView?.RestoreFromSession();
            Editing.CommitMaskEdit();
            Editing.NotifyChanged(EditChange.Replaced);
        }

        /// <summary>
        /// 現在のテクスチャ GUID を「前回編集テクスチャ」として記憶する（テクスチャ未設定なら空）。
        /// </summary>
        private void RememberLastEditedTexture() => SessionPersistence.RememberLastEdited(SourceTexture);

        /// <summary>
        /// EditorPrefs に記憶した前回編集テクスチャを解決して SourceTexture へ設定する。
        /// 解決できたら true（呼び出し側でセッション/マスク復元を続ける）。
        /// </summary>
        private bool TryAutoLoadLastEditedTexture() {
            var tex = SessionPersistence.LastEdited();
            if (tex == null) {
                return false;
            }

            SourceTexture = tex;
            _exportView?.SetSourceTextureBaseName(Path.GetFileNameWithoutExtension(CurrentTexturePath(tex)));
            return true;
        }

        /// <summary>
        /// 現在のテクスチャの編集内容（ゾーン・色・処理設定・マスク）をすべて破棄して
        /// 初期状態へ戻す。Undo 登録するので「元に戻す」で復元できる。
        /// ヘッダーの「リセット」ボタンから確認ダイアログを経て呼ばれる。
        /// </summary>
        private void ResetCurrentSession() {
            Editing.RecordMaskEdit(Localization.UndoResetSession);
            ForgetAutoTuneRecords();

            Session = IrocaSessionState.CreateDefault();
            _maskView?.ClearBuffersOnTextureChange();
            Editing.CommitMaskEdit();
            EnsureAllZoneIds();

            // 原本の画素は変わっていないので捨てない(捨てると、読み直す間プレビューの絵が消えて戻る)。作り直しは次の合図で走る
            // (Undo・Redo でゾーンが全部替わるときと同じ)。
            Editing.NotifyChanged(EditChange.Replaced);
            Repaint();
        }
    }
}
