// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// マスク編集ウィンドウ。**マスク編集の操作と状態はすべてここにある**:
    /// 対象（共通 / 各ゾーン）× 種類（除外 / 含める）× ツール（塗る / 消す）と、
    /// ブラシサイズ・AI 提案（プレビューの右クリックメニューで使う）の設定・取り消し・クリア。
    ///
    /// メインウィンドウのマスク欄に残るのは、ここを開く入口・読み取り専用サマリ・
    /// 右クリックのパーツ操作に使うメッシュの欄だけ。AI の一度きりの有効化（Sentis 導入と
    /// モデル取得）はメインウィンドウ上部のバナー（AiSetupView）にある。
    /// 編集中に見ているのは「このウィンドウ + プレビュー」なので、編集中に触るものが
    /// 左カラムに残っていると視線と操作がウィンドウ間を往復することになる
    /// （2026-08-22 のユーザー指摘で集約）。
    ///
    /// 中身は UI Toolkit の <see cref="MaskBrushPalette"/>(docs/ui-toolkit-migration.md の段 3)で、このウィンドウは薄い殻。
    /// 状態は従来どおり IrocaWindow 側の MaskPaintView に集約される。塗る/クリックの作業自体はプレビュー上で行う。
    /// MenuItem は持たない（到達経路はメインの「マスクを編集...」ボタンのみ。
    /// ドメインリロード後にレイアウトへ残った場合は ResolveHost で再接続する）。
    /// </summary>
    internal sealed class MaskBrushWindow : EditorWindow {
        [SerializeField] private IrocaWindow _host;

        // このプロジェクトで一度置いたら、あとは Unity が覚えている位置・大きさに任せる。
        private static string PlacedKey => IrocaPrefs.MaskBrushWindowPlacedPrefix + Application.dataPath;
        private const float DefaultWidth = 320f;
        private const float DefaultHeight = 560f;

        // 本体の様子が変わらなくても写す間隔(AI の推論・モデルの取得の進み、言語の切り替えなど、UI の版を進めずに変わる状態のため。
        // 写すのは前と違う所だけなので軽い)。
        private const double PollInterval = 0.25;

        internal static void Open(IrocaWindow host) {
            bool wasOpen = HasOpenInstances<MaskBrushWindow>();
            var win = GetWindow<MaskBrushWindow>(utility: false, title: Localization.MaskEditWindowTitle, focus: true);
            win._host = host;
            // 中身はスクロールできるので、下限は操作の先頭が見える大きさでよい。
            win.minSize = new Vector2(280, 320);
            win.Show();
            win.RefreshPalette();
            // 初めて開いたときは Unity の既定(画面の左上・約 330×320)になり、AI 提案のエラーが出ていると
            // 下端の操作まで届かない。いろかのウィンドウの隣に、中身が収まる大きさで置く。
            // Show の前に入れると、Show が既定の位置で上書きする。2 回目からは Unity が閉じたときの位置を戻す。
            if (!wasOpen && !EditorPrefs.GetBool(PlacedKey, false)) {
                win.position = PlaceBeside(host);
                EditorPrefs.SetBool(PlacedKey, true);
            }
        }

        /// <summary>いろかのウィンドウの右(はみ出すなら左)に並べる位置。Unity のメインウィンドウの中に収める。</summary>
        private static Rect PlaceBeside(IrocaWindow host) {
            Rect screen = EditorGUIUtility.GetMainWindowPosition();
            float h = Mathf.Min(DefaultHeight, screen.height);
            if (host == null) {
                return new Rect(screen.center.x - DefaultWidth / 2, screen.center.y - h / 2, DefaultWidth, h);
            }
            Rect hp = host.position;
            float x = hp.xMax + 4f;
            if (x + DefaultWidth > screen.xMax) {
                x = hp.x - DefaultWidth - 4f;
            }
            x = Mathf.Clamp(x, screen.x, Mathf.Max(screen.x, screen.xMax - DefaultWidth));
            float y = Mathf.Clamp(hp.y, screen.y, Mathf.Max(screen.y, screen.yMax - h));
            return new Rect(x, y, DefaultWidth, h);
        }

        private void OnEnable() {
            titleContent = new GUIContent(Localization.MaskEditWindowTitle,
                // "d_" は付けない(ダークスキンでは IconContent が自動で付ける。IrocaWindow 参照)
                EditorGUIUtility.IconContent("Grid.PaintTool").image);
            // シリアライズ参照が切れていたら(ドメインリロード・本体の作り直しなど)、既存の本体へつなぎ直す。
            IrocaWindow.HostWatch.Reconnect(ref _host);
        }

        // 本体の監視(見失ったときの探し直しと、本体の様子が変わったときだけ写し直す判断)。
        [System.NonSerialized] private IrocaWindow.HostWatch _watch;
        // 中身(UI Toolkit)。木は CreateGUI で作り直されるので、状態は持たせない。
        [System.NonSerialized] private MaskBrushPalette _palette;
        [System.NonSerialized] private double _nextPollAt;

        /// <summary>
        /// ホスト参照を解決する。シリアライズ参照が切れていたら（ドメインリロード・
        /// ウィンドウ再作成など）既存の IrocaWindow を探して再接続する。
        /// </summary>
        private IrocaWindow ResolveHost() => IrocaWindow.HostWatch.Reconnect(ref _host);

        private void CreateGUI() {
            var root = rootVisualElement;
            root.Clear();
            IrocaStyles.AddThemeSheet(root);
            IrocaStyles.AddWindowSheet(root);
            _palette = new MaskBrushPalette(() => _host);
            _palette.OpenHostPressed += () => _watch.SearchSoon();
            root.Add(_palette);
            RefreshPalette();
        }

        /// <summary>状態を中身へ写す(前と同じ所は触らない)。internal はテストが呼ぶため。</summary>
        internal void RefreshPalette() {
            if (_palette == null) {
                return;
            }
            _nextPollAt = EditorApplication.timeSinceStartup + PollInterval;
            _watch.Copied(_host);
            _palette.Refresh();
            RefreshTitle();
        }

        // タブの名前を今の言語に合わせる(OnEnable で入れるだけだと、言語を替えても開き直すまで前の言語のまま)。
        // 同じ GUIContent の字だけを書き換えるとタブが描き直されないことがあるので、替わったときに新しく作って入れる。
        private void RefreshTitle() {
            string title = Localization.MaskEditWindowTitle;
            if (titleContent.text != title) {
                titleContent = new GUIContent(title, titleContent.image);
            }
        }

        // ブラシ/AI の状態はメインウィンドウ側で変わる（Esc＝ClearPreviewInteractionModes による
        // ブラシ解除や、AI 提案の推論状態の変化など）ため、低頻度ポーリング（OnInspectorUpdate は
        // 約 10 回/秒）で、本体の状態が最後に写したときから変わっていたら写し直す（IrocaWindow.DrawStamp）。
        // 変わっていなくても、一定の間隔で写す(PollInterval)。
        private void OnInspectorUpdate() {
            if (_watch.Poll(ref _host) || EditorApplication.timeSinceStartup >= _nextPollAt) {
                RefreshPalette();
            }
        }

        private void OnDestroy() {
            // このウィンドウを閉じる = ブラシでの編集を終える、と一対一にする。
            // AI 提案はモードを持たない(プレビューの右クリックメニューから都度選ぶ)ので触らない。
            var host = ResolveHost();
            if (host != null && host._maskView != null) {
                host._maskView.DeactivateBrush();
                host.RequestRepaint();
            }
        }
    }
}
