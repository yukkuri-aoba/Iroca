// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウの殻(UI Toolkit。docs/ui-toolkit-migration.md の段 1・2)。
    //
    // ウィンドウ全体の並びを UI Toolkit の要素の木で組む:
    //   上の行(ロゴ・テクスチャ欄・マニュアル・その他)/ 案内 / 設定列と、プレビューの見出し / 下の帯(登録・書き出し。
    //   横並びではプレビューの列の下、縦並びではウィンドウの下)
    //   その上に重ねて、プレビューの面(画像・仕上がりの列・「広げる」の道具。IrocaWindow.FullView)/ 書き出しの設定の板 / ジョブの帯
    // プレビューの枠・設定列の最後の開発用の欄・ジョブの帯は今の描画関数(IMGUI)を呼ぶ IMGUIContainer(計画の 4.4 で残すもの)。各欄の
    // 高さは中身から UI Toolkit が測り、中ほどの領域は残りいっぱいを取る。見た目は USS(Code/UI/Uss/iroca-theme.uss・iroca-window.uss)。
    //
    // 木は CreateGUI で作り直される(再読み込みのたび)。状態はウィンドウのフィールドに持ち、木には持たせない。テストは
    // CreateInstance でウィンドウを作り CreateGUI を呼ばないので、殻が無いときもウィンドウの内部の入口はそのまま動く(_shellBuilt を見る)。
    //
    // 更新のきっかけ: RequestRepaint などが進める UI の版(_uiStateVersion)を、エディタの更新(IrocaWindow.Repaint の
    // TickRepaintWatch)で見て、変わったら殻の形(縦並びか・ジョブの帯)を合わせ、UI Toolkit の欄へ状態を写し(Refresh)、
    // IMGUI の欄を描き直す。UI の版を進めずに変わる状態(読み込みの終わり・マテリアルの色の読み直しなど)のために、UI Toolkit の
    // 欄は一定の間隔でも写す(前と同じなら触らないので軽い)。
    public partial class IrocaWindow {
        [System.NonSerialized] private bool _shellBuilt;
        // 縦並び(狭いウィンドウ)にしているか。殻が並べている形(IsSideBySideLayout はこれを見る)。
        [System.NonSerialized] private bool _stacked;
        [System.NonSerialized] private VisualElement _body;
        [System.NonSerialized] private ScrollView _settingsScroll;
        // 横並びのときに上部を入れるスクロール(縦並びでは空にして隠す)。
        [System.NonSerialized] private ScrollView _topScroll;
        [System.NonSerialized] private VisualElement _exportSection, _exportBoard;
        [System.NonSerialized] private VisualElement _previewColumn;
        // 縦並び(狭いウィンドウ)でも、プレビューを本体に描ける高さがあるか。
        [System.NonSerialized] private bool _stackedPreview;
        [System.NonSerialized] private IMGUIContainer _debugGui, _previewGui, _jobGui;
        // プレビューの見出しの欄(UI Toolkit。題名・比較・ズームとモードの行)と、最後に写したときのプレビューの描画の数。
        [System.NonSerialized] private PreviewHeader _previewHeader;
        [System.NonSerialized] private int _previewHeaderStamp;
        // 前の見回りで、マウスのボタンを押したままだったか(PointerHeld)。離したことを検出して描き直しを頼むためだけに使う。
        [System.NonSerialized] private bool _pointerHeldSeen;
        // 設定列のラベルの文字の幅を測る見えない欄(標準の欄と同じ書体・余白。IrocaWindow.Layout の MeasuredSettingsLabelWidth)。
        [System.NonSerialized] private TextField _labelProbe;
        // 殻が最後に合わせた UI の版とジョブ中か。
        [System.NonSerialized] private int _shellVersion;
        [System.NonSerialized] private bool _shellBlocking;
        // UI Toolkit の欄を次に写す時刻(一定の間隔で写す分)。
        [System.NonSerialized] private double _sectionsPollAt;
        // 設定列の幅(横並びのとき。殻が当てた値)。
        [System.NonSerialized] private float _settingsColumnWidth;
        // 設定列の幅を決めるのに使うプレビューの見出しの高さ(操作の行が出ているときの値)と、それを固定したか。
        // 決め直すのは、ウィンドウの大きさか言語が変わったときだけ(FitSettingsColumnWidth)。
        [System.NonSerialized] private float _fitHeaderH;
        [System.NonSerialized] private bool _fitHeaderFixed;
        [System.NonSerialized] private Vector2 _fitForSize;
        [System.NonSerialized] private LanguageMode _fitForLang = (LanguageMode)(-1);
        [System.NonSerialized] private double _fitOpenedAt;
        // エディタの更新 1 回の間に、配置の中で幅を当てた回数(上限は FitWritesPerUpdate)。
        [System.NonSerialized] private int _fitWrites;
        // 上部(ツールバー＋上部の欄)の高さと、その中で閉じられるお知らせ(まとめた行を含む)が使っている高さ。閉じられるお知らせを
        // まとめるかの判断に使う(IrocaWindow.TopSection が上部の大きさが変わったときに測る)。
        [System.NonSerialized] private float _topMeasuredH;
        [System.NonSerialized] private float _sideBySideClosableNoticesH;

        private void CreateGUI() {
            var root = rootVisualElement;
            root.Clear();
            IrocaStyles.AddThemeSheet(root);
            IrocaStyles.AddWindowSheet(root);
            root.AddToClassList("iroca-window");
            RegisterDropTarget(root);
            WatchInput(root);
            root.RegisterCallback<FocusEvent>(KeepFocusOnSeenParts, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerDownEvent>(e => _exportView.CloseBoardOnOutsidePress(e.target as VisualElement), TrickleDown.TrickleDown);

            // 上の行。言語の切り替え・クレジット(「…」の中)はジョブ中でも押せる。
            root.Add(BuildHead());

            // 上部: 案内の列(横並びのとき。縦並びでは設定列の先頭に移す。ApplyShellMode)。低いウィンドウで案内が重なった
            // ときだけスクロールする(縦バーが出ると本文の折り返しが増えて中身が高くなる向きなので、バーは出入りを繰り返さない)。
            // 上部の高さは、縮んでいても中身の高さのまま読める(_topSection.layout)。
            _topScroll = new ScrollView(ScrollViewMode.Vertical) { name = "iroca-top-scroll" };
            _topScroll.AddToClassList("iroca-window__top-scroll");
            _topScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _topScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _topScroll.Add(BuildTopSection());
            root.Add(_topScroll);

            // 中ほど: 設定列とプレビューの列。残りいっぱいを取る。
            _body = new VisualElement { name = "iroca-body" };
            _body.AddToClassList("iroca-window__body");
            root.Add(_body);

            // 設定列。縦バーは右の余白に重ねて置くので(iroca-theme.uss)、出入りしても列の中の幅は動かない。
            // 横のスクロールはしない(行は列の幅に収める)。
            _settingsScroll = new ScrollView(ScrollViewMode.Vertical) { name = "iroca-settings" };
            _settingsScroll.AddToClassList("iroca-window__settings");
            _settingsScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
            _settingsScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            // ゾーンの列(段 4)・加工設定(段 5a)・マスク(段 5b)・プリセット(段 5c)。
            _zoneSection = new ZoneListSection(this);
            _settingsScroll.Add(_zoneSection);
            // 毎回は触らない欄は、ゾーンの下に折りたたみを並べる。
            _processingSection = new ProcessingSection(this);
            _maskSection = new MaskSection(this);
            _presetsSection = new PresetsSection(this);
            _settingsScroll.Add(IrocaParts.Div("iroca-sections", _processingSection, _maskSection, _presetsSection));
            // ラベルの文字の幅を測る見えない欄(場所を取らない)。列の幅が変わったらラベルの幅を決め直す。
            _labelProbe = new TextField("-") { name = "iroca-label-probe" };
            _labelProbe.AddToClassList("iroca-window__label-probe");
            // 押せない・フォーカスが来ない(見えない欄に Tab で入らない)。書体と余白は有効の欄と同じ。
            _labelProbe.SetEnabled(false);
            _settingsScroll.Add(_labelProbe);
            _settingsScroll.contentContainer.RegisterCallback<GeometryChangedEvent>(_ => {
                if (UpdateSettingsLabelWidth()) {
                    RefreshLabelWidthSections();
                }
                ApplySettingsScrollShift();
            });
            // 縦並び(＝狭幅)で高さも足りないときは、プレビューを本体に描かない(検分に使える大きさにならない)。別ウィンドウへ切り出す導線
            // だけを置く。ウィンドウを広げれば本体内に戻る。
            _previewDetachedStacked = new PreviewDetachedView(this, canReattach: false);
            _settingsScroll.Add(_previewDetachedStacked);
            // パイプライン透明化（Debug View）の描画フック。Code/Debug/ asmdef がない or 未登録なら何も描かない(高さ 0)。
            // 設定列のスクロールの中に置き、書き出し欄と競合せず、スクロールで届くようにする。縦並びのウィンドウでは、設定列に残る
            // IMGUI の欄はこれだけなので、殻の描画の先頭(BeginShellGUI)とプレビューの計算を進めるのもここ(DrawDebugGUI)。
            _debugGui = new IMGUIContainer(DrawDebugGUI) { name = "iroca-settings-debug" };
            _settingsScroll.Add(_debugGui);
            _body.Add(_settingsScroll);

            // プレビューの列。プレビューを別ウィンドウへ切り出している間は、頭に案内の欄を出す。
            _previewColumn = new VisualElement { name = "iroca-preview-column" };
            _previewColumn.AddToClassList("iroca-window__preview");
            _previewDetachedColumn = new PreviewDetachedView(this, canReattach: true);
            _previewColumn.Add(_previewDetachedColumn);
            // プレビューの見出し(見せ方・ズーム・モードの行)。本体にプレビューを描いている間だけ出す。
            _previewHeader = new PreviewHeader("iroca-preview-header", () => this, () => DrawsPreviewInWindow, () => SetPreviewExpanded(true));
            _previewColumn.Add(_previewHeader);
            // プレビューの面(_front)の普段の置き場。面そのものはウィンドウの直下に重ねて置く(IrocaWindow.FullView)。
            _slot = new VisualElement { name = "iroca-preview-slot" };
            _slot.AddToClassList("iroca-window__slot");
            _previewColumn.Add(_slot);
            _body.Add(_previewColumn);
            // プレビューの枠。大きさは欄の contentRect から決める(DrawPreviewColumnGUI)。
            _previewGui = new IMGUIContainer(DrawPreviewColumnGUI) { name = "iroca-preview" };
            _previewGui.AddToClassList("iroca-view__image");
            // スポイトの見本・ブラシのカーソルは、プレビューの欄から出たら消す(外での移動はほかの欄に届くので、出たことで知る)。
            _previewGui.RegisterCallback<MouseLeaveEvent>(_ => _previewView?.OnPointerLeftPreviewElement());

            // 書き出し欄。高さは中身なり。
            _exportSection = _exportView.BuildSection();
            root.Add(_exportSection);
            root.Add(BuildFront());
            _exportBoard = _exportView.BuildBoard();
            root.Add(_exportBoard);

            // ジョブの帯(進捗バーとキャンセル)。下端に重ねる(下の欄を押し上げない。ジョブの始まりと終わりで欄が上下に跳ねない)。
            // 帯より後ろに足すので、重なった所の入力は帯が受ける。ほかの欄は無効にする(UI Toolkit の欄は SetEnabled、IMGUI の欄は
            // 描画の中の DisabledScope)。
            _jobGui = new IMGUIContainer(DrawJobOverlayGUI) { name = "iroca-job" };
            _jobGui.AddToClassList("iroca-window__job");
            root.Add(_jobGui);

            root.RegisterCallback<GeometryChangedEvent>(OnShellGeometryChanged);
            _exportSection.RegisterCallback<GeometryChangedEvent>(OnShellGeometryChanged);
            // 設定列の幅は、幅を決める材料が配置されたその場で決める(次のエディタの更新で当てると、ウィンドウの幅を変えている間、
            // 1 コマ前の幅で描かれ続ける)。
            foreach (var part in new VisualElement[] { _body, _topSection, _previewHeader }) {
                part.RegisterCallback<GeometryChangedEvent>(_ => FitSettingsColumnWidth());
            }
            foreach (var part in new[] { root, _body, _previewColumn, _slot }) {
                part.RegisterCallback<GeometryChangedEvent>(_ => PlaceFront());
            }

            _shellBuilt = true;
            _settingsColumnWidth = 0f;
            _fitForSize = Vector2.zero;
            _stacked = position.width < IrocaUiConsts.Layout.SideBySideMinWidth;
            _stackedPreview = StackedPreviewFits(position.height);
            ApplyShellMode(force: true);
            ApplyExpanded(animate: false);
            RefreshShell();
            RefreshSections();
        }

        /// <summary>縦並びのウィンドウ(高さ <paramref name="windowHeight"/>)で、上にプレビュー、下に設定列を並べても、どちらも使える高さが残るか。</summary>
        internal static bool StackedPreviewFits(float windowHeight) => windowHeight >= IrocaUiConsts.Layout.StackedPreviewMinHeight;

        private void OnShellGeometryChanged(GeometryChangedEvent e) {
            if (!_shellBuilt) {
                return;
            }
            RefreshShell();
            // ウィンドウの大きさが変わったら、「次の手順」の行に空けておいた場所をその場で詰める。
            if (_nextStepSize != ShellSize) {
                RefreshNextStep();
            }
            // 上部と中ほどで分ける高さ(閉じられるお知らせをまとめるかの判断に使う)。変わったら判断し直す。
            float h = rootVisualElement.layout.height - _exportSection.layout.height;
            ReserveExportHeight();
            if (!float.IsNaN(h) && Mathf.Abs(h - _topAndMiddleH) > 0.5f) {
                _topAndMiddleH = h;
                RefreshTopSection();
            }
        }

        /// <summary>
        /// 殻の形を今の状態に合わせる(前と同じなら触らない): 縦並びか横並びか(ウィンドウの幅)・ジョブの帯を出すか。
        /// UI の版が進んだとき・ウィンドウの大きさが変わったときに呼ぶ。
        /// </summary>
        private void RefreshShell() {
            if (!_shellBuilt) {
                return;
            }
            float w = rootVisualElement.layout.width;
            if (float.IsNaN(w) || w <= 1f) {
                w = position.width;
            }
            float h = rootVisualElement.layout.height;
            bool stacked = w < IrocaUiConsts.Layout.SideBySideMinWidth;
            bool stackedPreview = StackedPreviewFits(float.IsNaN(h) || h <= 1f ? position.height : h);
            if (stacked != _stacked || stackedPreview != _stackedPreview) {
                bool turned = stacked != _stacked;
                _stacked = stacked;
                _stackedPreview = stackedPreview;
                if (turned || stacked) {
                    ApplyShellMode(force: false, turned);
                }
            }
            bool blocking = IsJobBlockingUI;
            // 帯と灰色は少し待ってから出す(短いジョブで、ウィンドウ全体が一瞬だけ灰色になって戻らないように。JobBlock)。
            bool pending = JobBlock.Pending(this);
            _jobGui.EnableInClassList("iroca-window__job--shown", JobVisualsShown);
            // ジョブ中は UI Toolkit の欄を止める(ツールバーは止めない。言語の切り替え・クレジットはジョブ中でも安全。リセットは
            // RefreshToolbar が止める)。
            foreach (var section in new VisualElement[] { _headTexture, _topSection, _exportSection, _exportBoard, _zoneSection, _processingSection, _maskSection,
                         _presetsSection, _previewDetachedStacked, _previewDetachedColumn, _tools, _zonePanel, _candidates }) {
                JobBlock.Apply(section, !blocking, pending);
            }
            FitSettingsColumnWidth();
        }

        // turned: 縦並びと横並びが替わったか(替わらず、縦並びのままプレビューの出し入れだけのこともある)。
        private void ApplyShellMode(bool force, bool turned = true) {
            if (!force && turned) {
                ShiftSettingsScrollForTopSection(entering: _stacked);
            }
            NoticeView.SetDisplay(_previewColumn, !_stacked || _stackedPreview);
            NoticeView.SetDisplay(_topScroll, !_stacked);
            rootVisualElement.EnableInClassList("iroca-window--stacked", _stacked);
            if (_stacked) {
                // 縦並び(狭いウィンドウ)では、案内を設定列の先頭に入れる(案内の分だけプレビューが縮まないように)。
                if (_topSection.parent != _settingsScroll.contentContainer) {
                    _settingsScroll.Insert(0, _topSection);
                }
            } else {
                if (_topSection.parent != _topScroll.contentContainer) {
                    _topScroll.Add(_topSection);
                }
                // 幅は FitSettingsColumnWidth が決める。決まるまでは比率で分ける。
                if (force || _settingsColumnWidth <= 0f) {
                    _settingsColumnWidth = SettingsColumnWidthFor(position.width, 0f);
                }
            }
            PutSettingsColumnWidth();
            PlaceExportSection();
            // 案内のどちらを出すかは並びで決まるので、並びを替えたその場で写す(次の写し直しまで古い方が残らないように)。
            RefreshPreviewDetached();
            _debugGui.MarkDirtyRepaint();
            if (force) {
                // 殻を組んでいる途中。欄への写し直しは CreateGUI の最後で行う。
                return;
            }
            // 並びで形の変わる欄も、並びを替えたその場で写す(一定の間隔の写し直しを待つと、前の形のまま描かれてから跳ねる)。
            // ここから呼ぶ写し直しは殻の形(RefreshShell)を触らないので、呼び合いにはならない。
            RefreshTopSection();
            RefreshPreviewHeaders();
            _exportView.RefreshSection();
        }

        // 下の帯の置き場: 横並びではプレビューの列の下だけにして、設定列をウィンドウの下端まで使う。縦並びではウィンドウの下
        // (列の中に置くと、プレビューと設定の間に帯が挟まる)。どちらも、重ねて置く部品(プレビューの面・板・ジョブの帯)より奥。
        private void PlaceExportSection() {
            var root = rootVisualElement;
            var parent = _stacked ? root : _previewColumn;
            if (_exportSection.parent != parent) {
                if (_stacked) {
                    root.Insert(root.IndexOf(_front), _exportSection);
                } else {
                    _previewColumn.Add(_exportSection);
                }
            }
            ReserveExportHeight();
        }

        // 帯がプレビューの列の中にある間は、中ほどの下限に帯の高さを足す(低いウィンドウで、帯の分だけプレビューが潰れないように)。
        private void ReserveExportHeight() {
            float export = _exportSection.layout.height;
            bool inside = _exportSection.parent == _previewColumn && export > 0f;
            var min = inside ? new StyleLength(BodyMinHeight + export) : new StyleLength(StyleKeyword.Null);
            _body.style.minHeight = min;
            _body.style.flexBasis = min;
        }

        // 中ほどの下限(USS の .iroca-window__body と同じ値)。
        private const float BodyMinHeight = 120f;

        // プレビューを本体に描かない間の案内: 縦並びでは設定列の下、横並びで別ウィンドウへ切り出している間はプレビューの列の先頭。
        private void RefreshPreviewDetached() {
            _previewDetachedStacked?.Refresh(_stacked && !DrawsPreviewInWindow);
            _previewDetachedColumn?.Refresh(!_stacked && IrocaPreviewWindow.IsOpen);
        }

        // プレビューの見出しへ写す(本体の列と、プレビューの別ウィンドウ)。
        private void RefreshPreviewHeaders() {
            if (_previewView != null) {
                _previewHeaderStamp = _previewView.HeaderStamp;
            }
            _previewHeader?.Refresh();
            PlaceFront();
            RefreshFront();
            IrocaPreviewWindow.RefreshHeaderIfOpen();
        }

        /// <summary>
        /// プレビューを描いた後なら見出しへ写す(ズームの値・生成中などは描く中で決まり、UI の版を進めない)。描いた Repaint ごとに
        /// 1 回写す(前と同じなら触らないので、変わらなければ描き直しは起きない)。
        /// </summary>
        private void PollPreviewHeader() {
            if (_previewView != null && _previewView.HeaderStamp != _previewHeaderStamp) {
                RefreshPreviewHeaders();
            }
        }

        /// <summary>
        /// UI の版が進んだ・ジョブが始まった／終わったら、殻を合わせ、欄へ状態を写して描き直す(TickRepaintWatch から呼ぶ)。
        /// 版が同じでも、一定の間隔で UI Toolkit の欄へ写す(版を進めずに変わる状態のため)。
        /// </summary>
        private void PollShellVersion() {
            if (!_shellBuilt) {
                return;
            }
            _fitWrites = 0;
            FitSettingsColumnWidth();
            FixPreviewHeaderHeightWhenSettled();
            // 押したまま(UI Toolkit のスライダーのドラッグなど)から離したら、描き直しを頼んで版を進める。押している間に待たせた
            // プレビューの確定段と、欄の読み直し(次の一手の案内・素材の色・書き出し物の数え直し)をすぐ走らせる。UI Toolkit の
            // つまみを離しても値は変わらず、ウィンドウへ描き直しの合図が来ないことがある。
            bool held = PointerHeld;
            if (_pointerHeldSeen && !held) {
                RequestRepaint();
            }
            _pointerHeldSeen = held;
            double now = EditorApplication.timeSinceStartup;
            bool blocking = IsJobBlockingUI;
            if (_shellVersion == _uiStateVersion && _shellBlocking == blocking) {
                if (now >= _sectionsPollAt && !HiddenFromView) {
                    RefreshSections();
                } else {
                    PollPreviewHeader();
                }
                return;
            }
            _shellVersion = _uiStateVersion;
            _shellBlocking = blocking;
            RefreshShell();
            RefreshSections();
            _debugGui.MarkDirtyRepaint();
            _previewGui.MarkDirtyRepaint();
            _jobGui.MarkDirtyRepaint();
        }

        // 裏のタブにあって、プレビューの別ウィンドウも見えていないか。一定の間隔の写し直し(マテリアルとシーンの読み直しを含む)だけを休む。
        // 裏のタブの要素は Unity がパネルから外す。見えている印(_windowShown)は再読み込みで消え、縦並びでは立て直すきっかけが無いので使わない。
        // 休む間は次に写す時刻を進めないので、表に戻った次の更新で写し直す。
        private bool HiddenFromView => rootVisualElement.panel == null && !IrocaPreviewWindow.IsShown;

        // UI Toolkit の欄へ状態を写す(前と同じなら触らない)。internal はテストが呼ぶため。
        internal void RefreshSections() {
            _sectionsPollAt = EditorApplication.timeSinceStartup + TopSectionPollInterval;
            RefreshHead();
            RefreshTopSection();
            UpdateSettingsLabelWidth();
            RefreshLabelWidthSections();
            RefreshPreviewDetached();
            RefreshPreviewHeaders();
            _exportView.RefreshSection();
        }

        // 設定列の欄のうち、ラベルの幅をそろえる欄へ写す(ゾーンの列・加工設定・マスク・プリセット)。
        private void RefreshLabelWidthSections() {
            PutHeadingWidth();
            _zoneSection?.Refresh();
            RefreshProcessingSection();
            RefreshMaskSection();
            RefreshPresetsSection();
        }

        // 上の行の見出しの幅: テクスチャの欄の左端を、カードの中の欄の左端にそろえる(字のほうが長ければ、欄を右へ送る)。
        private void PutHeadingWidth() {
            if (_headHeading == null || _zoneSection == null) {
                return;
            }
            float w = _zoneSection.layout.width;
            float fields = CardInset + ZoneLabelWidth(float.IsNaN(w) ? 0f : w);
            float left = _headHeading.layout.x;
            _headHeading.style.minWidth = float.IsNaN(left) || left <= 0f || _stacked ? 0f : Mathf.Max(0f, fields - left - HeadingGap);
        }

        // ウィンドウの端からカードの中の部品まで(端の余白 12 と、枠の中の余白 12)と、見出しとテクスチャの欄の間(USS と同じ値)。
        private const float CardInset = IrocaUiConsts.Layout.EdgeMargin * 2f, HeadingGap = 8f;
        // 枠の無い欄(加工設定・マスク・プリセット)は、カードの中の部品より 12 左から始まる。欄の左端をそろえるため、ラベルをその分だけ広くする。
        private const float SectionLabelExtra = IrocaUiConsts.Layout.EdgeMargin;

        // 加工設定の欄へ写す(欄の左端はゾーンの列と同じ)。
        private void RefreshProcessingSection() {
            if (_processingSection == null) {
                return;
            }
            float w = _processingSection.layout.width;
            _processingSection.ApplyLabelWidth(ZoneLabelWidth(float.IsNaN(w) ? 0f : w) + SectionLabelExtra);
            _processingSection.Refresh();
        }

        // マスクの欄へ写す(メッシュの欄のラベルの幅は加工設定と同じ)。
        private void RefreshMaskSection() {
            if (_maskSection == null) {
                return;
            }
            float w = _maskSection.layout.width;
            _maskSection.ApplyLabelWidth(ZoneLabelWidth(float.IsNaN(w) ? 0f : w) + SectionLabelExtra);
            _maskSection.Refresh();
        }

        // プリセットの欄へ写す(ラベルの幅は加工設定と同じ)。
        private void RefreshPresetsSection() {
            if (_presetsSection == null) {
                return;
            }
            float w = _presetsSection.layout.width;
            _presetsSection.ApplyLabelWidth(ZoneLabelWidth(float.IsNaN(w) ? 0f : w) + SectionLabelExtra);
            _presetsSection.Refresh();
        }

        // ───────────── 欄(IMGUIContainer)の描画 ─────────────

        // 開発用の欄(Code/Debug の PerfView など。IMGUI で描く。登録が無ければ何も描かない)。プレビューを本体に描かない間(別ウィンドウへ
        // 切り出し中・小さいウィンドウ)も、シーンのアバターの色のために計算は進める。その間に残る IMGUI の欄はこれだけなので、ここで進める。
        private void DrawDebugGUI() {
            BeginShellGUI();
            if (!DrawsPreviewInWindow) {
                _previewView.TickWithoutDrawing();
            }
            EditorGUI.BeginDisabledGroup(IsJobBlockingUI);
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            float w = _debugGui.contentRect.width;
            EditorGUIUtility.labelWidth = ZoneLabelWidth(float.IsNaN(w) ? 0f : w);
            DebugWindowHooks.RaiseDrawFoldout(this);
            EditorGUIUtility.labelWidth = prevLabelWidth;
            EditorGUI.EndDisabledGroup();
        }

        // プレビューの枠。大きさと、ウィンドウの中での位置を PreviewView に渡して描く。
        private void DrawPreviewColumnGUI() {
            BeginShellGUI(previewOnly: true);
            var r = _previewGui.contentRect;
            if (float.IsNaN(r.width) || float.IsNaN(r.height) || r.width <= 1f || r.height <= 1f) {
                return;
            }
            EditorGUI.BeginDisabledGroup(IsJobBlockingUI);
            _previewView.SetFrame(r.size, _previewGui.worldBound.position);
            _previewView.Draw();
            EditorGUI.EndDisabledGroup();
        }

        /// <summary>
        /// 設定列の幅を決めて当てる(エディタの更新ごとと、幅を決める材料が配置されたとき)。
        /// プレビューを本体に描くときは、正方形の画像がカラムの高さいっぱいに収まる幅をプレビューに渡し、残りを
        /// 設定列にする(下限・上限の範囲で)。比率だけで分けると、横に広いウィンドウではプレビューが幅で頭打ちになって
        /// 下が空き、縦に長いウィンドウでは左右が空いた(2026-11-18)。見出しの操作の行が一度も配置されないうちは比率で分ける。
        ///
        /// 高さは、出入りするもの(上部の案内・次の手順・お知らせ、書き出し欄のエラーや折りたたみの中身など)が 1 つも無いときの
        /// 値(<see cref="SteadyBodyHeight"/>)を使う。そのときの高さで決めると、案内が消えるだけで設定列とプレビューが横にも動いた。
        /// 出ている間は、縮んだ分だけプレビューの左右に余白が残る。見出しの高さも、操作の行が出ているときの値を、ウィンドウの大きさと
        /// 言語が同じ間は固定する(テクスチャを替えた直後は題名だけになり、ボタンの増減で折り返しも変わる)。
        ///
        /// 配置の中で当てても行き来しない: 材料のうち設定列の幅で変わるのは見出しの行数だけで、プレビューが広がれば行数は増えず、
        /// 行数が減ればさらに広い幅を求める(狭まるときはその逆)ので、一方向にしか動かない。幅は整数で、同じ入力には同じ答えになる。
        /// UI Toolkit の配置の繰り返しには上限があるので、当てる回数も抑え、残りは次の更新で当てる。
        /// </summary>
        private void FitSettingsColumnWidth() {
            if (!_shellBuilt || _stacked || _previewView == null) {
                return;
            }
            var size = rootVisualElement.layout.size;
            if (float.IsNaN(size.x) || float.IsNaN(size.y) || size.x <= 1f || size.y <= 1f) {
                return;
            }
            var lang = Localization.CurrentLanguage;
            if (_fitForSize != size || _fitForLang != lang) {
                _fitForSize = size;
                _fitForLang = lang;
                _fitHeaderFixed = false;
                _fitOpenedAt = EditorApplication.timeSinceStartup;
                _fitWrites = 0;
            }
            if (!_fitHeaderFixed) {
                float header = PreviewHeaderHeightWithControls;
                if (header > 0f) {
                    _fitHeaderH = header;
                }
            }
            float wantRight = 0f;
            if (!IrocaPreviewWindow.IsOpen && _fitHeaderH > 0f) {
                float h = SteadyBodyHeight(size.y);
                if (h <= 0f) {
                    return;
                }
                // 見出しが 1 行に収まる幅も確保する。設定列を広げて見出しが 2 行になると、その分だけ画像が低くなり、かえって小さくなる。
                wantRight = Mathf.Max(PreviewView.ColumnWidthForSquareFit(h, _fitHeaderH + CandidateHeadHeight), _previewHeader.OneLineColumnWidth);
            }
            float left = SettingsColumnWidthFor(size.x, wantRight);
            // 固定した後は、各行の高さの丸めで出る 1〜2px の違いも動かさない。
            if (Mathf.Abs(left - _settingsColumnWidth) <= (_fitHeaderFixed ? 2f : 0.5f) || _fitWrites >= FitWritesPerUpdate) {
                return;
            }
            _fitWrites++;
            _settingsColumnWidth = left;
            PutSettingsColumnWidth();
        }

        // 設定列の幅を当てる(縦並びでは行いっぱい)。
        private void PutSettingsColumnWidth() =>
            _settingsScroll.style.width = _stacked ? new StyleLength(StyleKeyword.Null) : new StyleLength(_settingsColumnWidth);

        // 配置の中で幅を当てる回数の上限(エディタの更新 1 回・ウィンドウの大きさ 1 つにつき)。1 回目で決まり、見出しの行数が変わったら 2 回目。
        private const int FitWritesPerUpdate = 2;
        // ウィンドウの大きさ・言語が変わってから、見出しの高さを固定するまでの長さ(秒)。文字の書き換えと配置が済むのを待つ。
        private const double FitSettleSeconds = 0.5;

        /// <summary>
        /// 設定列の幅。<paramref name="previewWidth"/> はプレビューの列が欲しい幅(0 以下なら比率で分ける)。整数で返す
        /// (端数があると、設定列の中身が横にあふれる)。internal はテストが見るため。
        /// </summary>
        internal static float SettingsColumnWidthFor(float width, float previewWidth) {
            float left = previewWidth > 0f ? width - previewWidth : width * IrocaUiConsts.Layout.LeftColumnRatio;
            left = Mathf.Clamp(left, IrocaUiConsts.Layout.LeftColumnMin, IrocaUiConsts.Layout.LeftColumnMax);
            // 等倍(100%)プレビューがバー無しで収まる幅(PreviewColumnReserve)を右カラムへ優先確保し、
            // 左カラムは下限(LeftColumnMin)までの範囲で譲る(Preview.MaxSize や比率を変えたときの保険)。
            left = Mathf.Max(IrocaUiConsts.Layout.LeftColumnMin, Mathf.Min(left, width - IrocaUiConsts.Layout.PreviewColumnReserve));
            return Mathf.Floor(left);
        }

        /// <summary>
        /// 操作の途中で出入りするものが 1 つも無いときの、中ほどの領域の高さ(ウィンドウの高さから、いつもある行と、利用者が閉じるまで
        /// 出続けるお知らせだけを引く。まだ配置されていなければ 0)。
        /// 出ているものを足し戻すのと同じ値で、写し直しの途中(出し入れしたが、まだ配置されていない間)に読んでも変わらない。
        /// </summary>
        private float SteadyBodyHeight(float windowHeight) {
            float head = NoticeView.OuterHeight(_head);
            float export = _exportView.SteadyHeight;
            if (head <= 0f || export <= 0f) {
                return 0f;
            }
            float h = windowHeight - head - StandingNoticesHeight() - export;
            return float.IsNaN(h) ? 0f : h;
        }

        // プレビューの見出しの高さ(出ていない・まだ配置されていない間は 0)。
        private float PreviewHeaderHeightWithControls => PreviewHeaderHeight;

        // 「仕上がりから選ぶ」の見出しの高さ(閉じていても出ている分。USS の .iroca-candidates__head と枠線)。
        private const float CandidateHeadHeight = 30f;

        // 見出しの高さが落ち着いたら固定する(エディタの更新ごと。配置の中では固定しない)。
        private void FixPreviewHeaderHeightWhenSettled() {
            if (_fitHeaderFixed || _stacked || PreviewHeaderHeightWithControls <= 0f
                || EditorApplication.timeSinceStartup - _fitOpenedAt < FitSettleSeconds) {
                return;
            }
            // 当てた幅で配置し直した後の高さを固定する。
            _fitHeaderFixed = Mathf.Abs(_settingsScroll.layout.width - _settingsColumnWidth) < 1f;
        }

        // ジョブの帯。無効の範囲の外で描くので、窓全体が無効でもキャンセルだけは押せる。
        private void DrawJobOverlayGUI() {
            BeginShellGUI();
            if (!IsJobBlockingUI) {
                return;
            }
            DrawJobOverlay();
        }
    }
}
