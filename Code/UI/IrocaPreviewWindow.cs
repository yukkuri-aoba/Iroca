// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// プレビュー専用のサブウィンドウ。描画は IrocaWindow が持つ <see cref="PreviewView"/> へ
    /// 委譲する薄い殻で、状態（ズーム・比較/差分・生成ジョブ・詳細プレビュー）は従来どおり
    /// メインウィンドウ側に集約される（<see cref="MaskBrushWindow"/> と同じ方針）。
    ///
    /// 用途: ウィンドウ幅が狭く縦積みレイアウトになるとき、本体にプレビューを描くと設定列の
    /// 下へ押し出されて実用にならない。そのときは本体にプレビューを描かず、このウィンドウへ切り出す。
    /// 同一 PreviewView を 2 つのウィンドウが同フレームでレイアウトすると、実測値
    /// （ビューポート幅・プレビュー枠より上の chrome 高）を互いに奪い合って枠サイズが
    /// 発振するため、このウィンドウが開いている間は本体側は幅に関わらずプレビューを描かない。
    ///
    /// MenuItem は持たない（到達経路は本体の「プレビューを別ウィンドウで開く」ボタンのみ。
    /// ドメインリロード後にレイアウトへ残った場合は ResolveHost で再接続する）。
    /// </summary>
    internal sealed class IrocaPreviewWindow : EditorWindow {
        [SerializeField] private IrocaWindow _host;

        // 縦オーバーフロー用の外側スクロール（本体の右カラムと同じ構成）。
        [System.NonSerialized] private Vector2 _scrollPos;

        // 開閉判定のキャッシュ。IsOpen は本体の欄の描画から毎イベント呼ばれるため、
        // 探索(FindObjectsOfTypeAll=ロード済み全オブジェクト走査)を毎フレーム走らせない。
        // ウィンドウが作られるとき(新規作成・レイアウト復元・ドメインリロード)は必ず OnEnable が
        // 通るのでここが張り直され、閉じたら OnDestroy で外れる。static はドメインリロードで
        // 消えるため、その直後の 1 回だけ保険の探索を行う(OnEnable より先に本体が
        // 描かれた場合に「開いていない」と誤判定しないように)。
        // Unity の Object null 判定は破棄済みインスタンスを null 扱いするので、
        // 破棄済み参照が残っていても IsOpen は false になる。
        [System.NonSerialized] private static IrocaPreviewWindow _instance;
        [System.NonSerialized] private static bool _instanceSearched;

        internal static bool IsOpen => FindInstance() != null;

        // 見えているか(裏のタブでない)。Scene のクリックを見る条件に使う(IrocaWindow.SceneClick)。
        // 本体の _windowShown と同じく、Unity の通知で追い、OnGUI でも立て直す。
        [System.NonSerialized] private bool _shown;

        internal static bool IsShown {
            get {
                var win = FindInstance();
                return win != null && win._shown;
            }
        }

        private void OnBecameVisible() => _shown = true;
        private void OnBecameInvisible() => _shown = false;

        private static IrocaPreviewWindow FindInstance() {
            if (_instance != null) {
                return _instance;
            }
            if (!_instanceSearched) {
                _instanceSearched = true;
                var wins = Resources.FindObjectsOfTypeAll<IrocaPreviewWindow>();
                _instance = wins.Length > 0 ? wins[0] : null;
            }
            return _instance;
        }

        /// <summary>本体 <paramref name="host"/> のプレビューを出していて、見えている(裏のタブでない)ウィンドウ。無ければ null。</summary>
        internal static IrocaPreviewWindow ShownFor(IrocaWindow host) {
            var win = FindInstance();
            return win != null && win._shown && win._host == host ? win : null;
        }

        /// <summary>このウィンドウに知らせを出す(折り返しはこのウィンドウの幅で)。呼ぶのは <see cref="IrocaWindow.ShowNotification(GUIContent, double)"/> だけ。</summary>
        internal void Notify(GUIContent notification, double seconds) =>
            ShowNotification(NotificationText.Wrap(notification, position.width), seconds);

        internal static void Open(IrocaWindow host) {
            var win = GetWindow<IrocaPreviewWindow>(
                utility: false, title: Localization.PreviewWindowTitle, focus: true);
            win._host = host;
            // 全体表示(100%)の画像が小さくなりすぎない下限。プレビューはウィンドウの大きさに合わせて
            // 拡大縮小するので、これより小さくても崩れはしない(枠は MinViewportHeight で止まる)。
            win.minSize = new Vector2(320, 320);
            win.Show();
        }

        internal static void FocusIfOpen() {
            var win = FindInstance();
            if (win != null) {
                win.Focus();
            }
        }

        internal static void CloseIfOpen() {
            var win = FindInstance();
            if (win != null) {
                win.Close();
            }
        }

        /// <summary>
        /// 本体側（PreviewView からの追い再描画要求を含む）から呼ぶ再描画フック。
        /// プレビューの実測値収束・ジョブ完了の反映は、このウィンドウが描画されないと進まない。
        /// </summary>
        internal static void RepaintIfOpen() {
            var win = FindInstance();
            if (win != null) {
                win.Repaint();
            }
        }

        /// <summary>開いていれば、このウィンドウのプレビューの見出しへ写す(本体の殻が、自分の見出しへ写すときに一緒に呼ぶ)。</summary>
        internal static void RefreshHeaderIfOpen() {
            var win = FindInstance();
            if (win != null && win._header != null) {
                win._header.Refresh();
            }
        }

        private void OnEnable() {
            _instance = this;
            _instanceSearched = true;
            titleContent = new GUIContent(Localization.PreviewWindowTitle,
                // "d_" は付けない(ダークスキンでは IconContent が自動で付ける。IrocaWindow 参照)
                EditorGUIUtility.IconContent("Image Icon").image);
            // シリアライズ参照が切れていたら(ドメインリロード・本体の作り直しなど)、既存の本体へつなぎ直す。
            IrocaWindow.HostWatch.Reconnect(ref _host);
            EditorApplication.update -= TickHeader;
            EditorApplication.update += TickHeader;
        }

        private void OnDisable() {
            EditorApplication.update -= TickHeader;
        }

        // 最後に見出しへ写したときの、プレビューの描画の数。
        [System.NonSerialized] private int _headerStamp;

        // 言語を替えたらタブの名前も替える。同じ名前のときに入れ直すとタブの描き直しが続くので、違うときだけ。中の文字だけを書き換えると
        // 描き直されないことがあるので、新しい GUIContent を入れる。
        private void RefreshTitle() {
            string title = Localization.PreviewWindowTitle;
            if (titleContent.text != title) {
                titleContent = new GUIContent(title, titleContent.image);
            }
        }

        // ジョブの帯(本体の下端と同じもの)を出す・隠す。出ている間は、進みが変わったときだけ描き直す。
        private void RefreshJobBar() {
            if (_jobGui == null) {
                return;
            }
            bool shown = _host != null && _host.JobVisualsShown;
            if (_jobGui.ClassListContains(JobShownClass) != shown) {
                _jobGui.EnableInClassList(JobShownClass, shown);
                _jobGui.MarkDirtyRepaint();
            }
            int progress = shown ? _host.JobProgressStamp : -1;
            if (progress != _jobProgress) {
                _jobProgress = progress;
                _jobGui.MarkDirtyRepaint();
            }
        }

        // プレビューを描いた後なら見出しへ写す(ズームの値・生成中などは描く中で決まる。本体のウィンドウが裏のタブで殻を組んでいなくても
        // 写るよう、このウィンドウが自分で見る)。UI の版で変わる分(ジョブ・言語など)は、本体の殻が写すときに RefreshHeaderIfOpen で写す。
        // タブの名前とジョブの帯も、ここで合わせる。
        private void TickHeader() {
            RefreshTitle();
            RefreshJobBar();
            if (_header == null || _host == null) {
                return;
            }
            var preview = _host.Preview;
            if (preview == null || preview.HeaderStamp == _headerStamp) {
                return;
            }
            _headerStamp = preview.HeaderStamp;
            _header.Refresh();
        }

        /// <summary>
        /// ホスト参照を解決する。シリアライズ参照が切れていたら（ドメインリロード・
        /// ウィンドウ再作成など）既存の IrocaWindow を探して再接続する。
        /// </summary>
        private IrocaWindow ResolveHost() => IrocaWindow.HostWatch.Reconnect(ref _host);

        // 本体の監視(見失ったときの探し直しと、本体の様子が変わったときだけ描き直す判断)。
        [System.NonSerialized] private IrocaWindow.HostWatch _watch;

        // プレビューの見出しの欄(UI Toolkit。本体の列と同じ PreviewHeader)と、その下の残りいっぱいの欄(IMGUIContainer。枠だけ)。
        // 枠の大きさは欄の contentRect から決める(本体の殻と同じ。以前はウィンドウの高さからタブバーの見積もりを引いていた)。
        [System.NonSerialized] private PreviewHeader _header;
        [System.NonSerialized] private IMGUIContainer _gui;
        // ジョブの帯と、最後に描いた進み。
        [System.NonSerialized] private IMGUIContainer _jobGui;
        [System.NonSerialized] private int _jobProgress = -1;
        private const string JobShownClass = "iroca-window__job--shown";

        private void CreateGUI() {
            rootVisualElement.Clear();
            IrocaStyles.AddWindowSheet(rootVisualElement);
            _header = new PreviewHeader("iroca-preview-window-header", ResolveHost, () => true);
            rootVisualElement.Add(_header);
            _gui = new IMGUIContainer(DrawGUI) { name = "iroca-preview-window" };
            _gui.style.flexGrow = 1f;
            // マウスがウィンドウから出たら、スポイトの見本・ブラシのカーソルを消す(本体の殻のプレビューの欄と同じ)。
            _gui.RegisterCallback<MouseLeaveEvent>(_ => {
                if (_host != null) {
                    _host.Preview?.OnPointerLeftPreviewElement();
                }
            });
            rootVisualElement.Add(_gui);
            // ジョブの帯。スポイトのクリックで自動調整が始まると、このウィンドウも操作を止めるので、何を待っているかと止め方をここにも出す
            // (本体にだけ出すと、押したのに固まったように見える)。下端に重ねるだけで、プレビューの大きさは変えない。プレビューを無効に
            // する範囲(DrawGUI)の外なので、ボタンは押せる。
            _jobGui = new IMGUIContainer(DrawJobGUI) { name = "iroca-preview-window-job" };
            _jobGui.AddToClassList("iroca-window__job");
            rootVisualElement.Add(_jobGui);
        }

        private void DrawJobGUI() {
            if (_host == null || !_host.IsJobBlockingUI) {
                return;
            }
            _host.DrawJobOverlayInPreviewWindow();
        }

        private void DrawGUI() {
            _shown = true;
            var host = _watch.BeginGUI(_host);
            if (host == null) {
                // 見出しも隠す(本体が見つかれば、本体の殻が写し直す)。
                _header?.Refresh();
                if (IrocaWindow.DrawMissingHostNotice()) {
                    _watch.SearchSoon();
                }
                return;
            }
            // ここでの操作(ペイント・スポイトなど)を、本体ともう 1 つの別ウィンドウ(マスク編集)に知らせる。
            if (IrocaWindow.MayChangeState(Event.current.type)) {
                host.BumpUiState();
            }
            // Play 中のリロード直後に待たせているプレビューは、このウィンドウが操作されても始める。
            host.TrackDeferredPreview(this);

            var preview = host.Preview;
            var r = _gui.contentRect;
            if (preview == null || float.IsNaN(r.width) || float.IsNaN(r.height) || r.width <= 1f || r.height <= 1f) {
                return;
            }

            // エクスポート中・手動の自動調整中は本体と同じく操作を止める。ここを開けておくと
            // 本体が固まっている間にプレビュー上のペイント/スポイトだけ通ってしまう。
            using (new EditorGUI.DisabledScope(host.IsJobBlockingUI)) {
                GUILayout.BeginArea(new Rect(0f, 0f, r.width, r.height));
                // 横バーは描かない(GUIStyle.none)。この外側 ScrollView は縦オーバーフロー専用で、
                // 横スクロールは内側プレビューに任せる（本体の右カラムと同じ理由）。
                _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos,
                    false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                    GUILayout.ExpandHeight(true));

                preview.availableColumnHeight = r.height;
                preview.availableColumnWidth = r.width;
                preview.Draw();

                EditorGUILayout.EndScrollView();
                GUILayout.EndArea();
            }
        }

        // プレビュー状態は本体ウィンドウ側の操作（色・設定・マスク変更）で変わるため、
        // 低頻度ポーリング（OnInspectorUpdate は約 10 回/秒）で、本体の状態が最後に描いたときから
        // 変わっていたら描き直す（IrocaWindow.DrawStamp）。操作していない間は描き直さない。
        // 生成ジョブの進行やパン/ズームの追い再描画は RequestRepaint・RequestPreviewRepaint 経由で即時に届く。
        private void OnInspectorUpdate() {
            if (_watch.Poll(ref _host)) {
                Repaint();
            }
        }

        private void OnDestroy() {
            if (_instance == this) {
                _instance = null;
            }
            // 本体側は「別ウィンドウで表示中」の案内(UI Toolkit の欄)を出しているので、閉じたら通常表示（本体内プレビュー）へ
            // 戻す。UI の版を進めるだけで、欄の写し直しは本体の殻が次のエディタの更新で行う(破棄の途中で要素に触らない)。
            var host = ResolveHost();
            if (host != null) {
                host.RequestRepaint();
            }
        }
    }
}
