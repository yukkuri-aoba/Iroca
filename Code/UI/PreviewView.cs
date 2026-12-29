// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// メインプレビュー描画、比較 / 差分モード、ズーム、プレビュー生成ジョブの起動、
    /// 表示用 Texture の所有を担当する。詳細プレビューは DetailPreviewView を保持する補助形式。
    /// </summary>
    [System.Serializable]
    internal partial class PreviewView {
        public float previewZoom = 1f;
        public bool comparisonMode;
        public bool diffMode;

        // ピクセル単位で確認できるよう、最大ズーム時に「ソース 1px が画面上で最低
        // PixelInspectTargetPx ピクセルになる」ところまで拡大を許可する。高解像度
        // プレビューが映すのはソース画素で、画面倍率は scale*表示倍率なので 表示倍率 = target/scale。
        // 大きいテクスチャ(scale 小)ほど高ズームを許す。小さいテクスチャでも最低 16x。
        private const float PixelInspectTargetPx = 16f;
        // 表示倍率そのものの上限。プレビュー枠(内側 ScrollView)の内容幅は
        // previewTexture.width * 表示倍率 まで広がり、ここでは最大 MaxSize(384) * 128 ≒ 49k px。
        // これ以上は IMGUI のレイアウト/スクロール可動域とパン操作量が現実的でなくなるため
        // 頭打ちにする(4K テクスチャなら 128x でソース 1px ≒ 画面 12px、8K なら 6px 相当)。
        // 以前は 64(4K で 6px・8K で 3px)で、ピクセル単位の確認には足りなかった。
        private const float AbsoluteMaxPreviewZoom = 128f;

        // テクスチャの縮小率 scale に応じた表示倍率(EffectiveZoom)の上限。
        // ズーム(previewZoom)の上限はこれを全体表示の倍率で割ったもの(Draw 参照)。
        private static float ComputeMaxZoom(float scale) {
            if (scale <= 0f) {
                return AbsoluteMaxPreviewZoom;
            }
            return Mathf.Clamp(PixelInspectTargetPx / scale, PixelInspectTargetPx, AbsoluteMaxPreviewZoom);
        }

        // ── 全体表示(100%)の倍率 ──────────────────────────────────
        // ズーム 100% は「画像全体がプレビュー枠にちょうど収まる大きさ」。以前は 100% =
        // プレビューテクスチャ(長辺 MaxSize=384)1 画素 = 1pt の固定で、ウィンドウを広げると
        // 画像が左上に小さく残って右と下が大きく空き、狭めると 100% でも画像の一部しか
        // 見えずにスクロールバーが出ていた。枠の大きさから倍率を決め、previewZoom はそれに
        // 掛ける相対値にする(100% で常に全体が見える)。
        // 画面上の大きさ(プレビューテクスチャ 1 画素あたりの pt)は EffectiveZoom が正。
        // テクスチャより大きく引き伸ばす分は、詳細プレビュー(フル解像度の切り出し)がくっきり描き直す。
        [System.NonSerialized] private float _fitScale = 1f;
        // 全体表示の倍率の下限(枠が異常に小さい実測値で 0 や負にならないための保険)。
        private const float MinFitScale = 0.05f;
        /// <summary>画面上の表示倍率(プレビューテクスチャ 1 画素が何 pt か)。全体表示の倍率 × ズーム。</summary>
        internal float EffectiveZoom => previewZoom * _fitScale;

        // 画面の拡大率(1pt が何画素か。Mac の Retina は 2、Windows の表示倍率 150% なら 1.5)。描くたびに写す
        // (ウィンドウを拡大率の違う画面へ動かすと変わる)。
        [System.NonSerialized] private float _pixelsPerPoint = 1f;

        /// <summary>プレビューテクスチャ 1 画素が画面の何画素か。大きさ・位置は pt(EffectiveZoom)、描く細かさはこちらで決める。</summary>
        private float DeviceZoom => EffectiveZoom * _pixelsPerPoint;

        private void UpdatePixelsPerPoint() {
            float ppp = Mathf.Max(1f, EditorGUIUtility.pixelsPerPoint);
            if (Mathf.Approximately(ppp, _pixelsPerPoint)) {
                return;
            }
            _pixelsPerPoint = ppp;
            DetailView.MarkViewChanged();
        }

        private const float ZoomEpsilon = 1e-4f;

        // プレビューの表示(テクスチャ・拡大表示・差分・見た目。PreviewRenderer)。どこに描くかと入力はこのビューが決める。
        [System.NonSerialized] private PreviewRenderer _renderer;
        // 全体の変更後・変更前のテクスチャ(表示寸法)。
        internal Texture2D previewTexture => _renderer?.Preview;
        internal Texture2D rawPreviewTexture => _renderer?.Raw;

        // 表示中の結果(previewTexture)を作ったテクスチャ。別のテクスチャへ切り替えた直後は前のテクスチャの絵が残っていて、
        // そのまま出すと、その上のクリック(スポイト・ブラシ・右クリック)が新しいテクスチャに効く。
        [System.NonSerialized] private Texture2D _shownFor;

        /// <summary>今のテクスチャで作った結果を表示できるか(切り替えた直後、新しい結果が届くまでは false)。</summary>
        internal bool HasFrameForCurrentTexture => previewTexture != null && ReferenceEquals(_shownFor, _host.SourceTexture);

        // プレビューの計算(概要段・確定段・ドラッグの追従・選択キャッシュ・拡大表示の土台。PreviewPipeline)。
        // このビューは受け取った結果をテクスチャへ上げて描く。
        [System.NonSerialized] private PreviewPipeline _pipeline;
        internal PreviewPipeline Pipeline => _pipeline;

        // マウスのボタンを押したままか(ホストのウィンドウの PointerHeld。IMGUI の hotControl と UI Toolkit の捕捉の両方を見る)。
        private bool PointerHeld => _host != null ? _host.PointerHeld : GUIUtility.hotControl != 0;

        /// <summary>
        /// プレビューの作り直しの要求。立てた時刻を体感速度の起点(操作の時刻)として記録する(PreviewLatency)。
        /// 編集はウィンドウが EditingSession.Changed を受けて立てる(IrocaWindow.OnEditChanged)。
        /// 自動保存は Changed を直接見る(AutosaveSchedule)。下ろすのは計算の側(受け取ったとき)だけ。
        /// </summary>
        public bool previewDirty {
            get => _pipeline == null || _pipeline.Dirty;
            set {
                if (!value || _pipeline == null) {
                    return;
                }
                _pipeline.MarkDirty();
                // 別ウィンドウ(プレビュー・マスク編集)の描き直しの合図にもする(IrocaWindow.DrawStamp)。
                _host?.BumpUiState();
            }
        }
        // ── Undo/Redo で巻き戻さないビュー状態 ───────────────────────
        // Unity の Undo はウィンドウのシリアライズ状態を丸ごと記録・書き戻すため、
        // Ctrl+スクロールのズームで、刻みに満たず次へ持ち越すスクロールの量(ZoomSteps.Scroll)。
        [System.NonSerialized] private float _zoomScrollPending;
        // 続いているズームの操作が、タッチパッドのピンチか。
        [System.NonSerialized] private ZoomGesture _zoomGesture;
        // 拡大中のドラッグでは、古い拡大表示(前の確定から切り出したもの)を隠して、追従しているプロキシを
        // 見せる(古いくっきりした絵の下に新しい絵が隠れて、ドラッグ中に画面が止まって見えないように)。
        // 隠している間は古いフル段の出力から切り出し直さない(古い色の拡大表示が戻ってしまう)。隠したときの
        // 確定段の出力の番号(_hiddenAtFullVersion)から進んでいれば、切り出し元が新しくなっている。
        [System.NonSerialized] private bool _detailHiddenForDrag;
        [System.NonSerialized] private int _hiddenAtFullVersion;
        private bool FullOutputFreshSinceHide => _pipeline != null && _pipeline.FullOutputVersion != _hiddenAtFullVersion;
        // ペイント中のオーバーレイ再構築の最小間隔（10Hz）。
        // bool[] の clone とジョブ再スケジュールがメインスレッドで頻発すると
        // GC でフレームが詰まるため、ペイント中だけ意図的に間引く。
        private const double PaintOverlayThrottleSeconds = 0.1;

        // 原本の画素(作業解像度)。読み直すかどうかと、原本から導いた状態を捨てるのは計算の側が決める。
        private SourcePixelCache Sources => _pipeline?.Sources;
        private NativePixels TrueSource => _pipeline?.TrueSource;
        private int TrueSourceW => _pipeline?.TrueSourceW ?? 0;
        private int TrueSourceH => _pipeline?.TrueSourceH ?? 0;
        private bool EnsureTrueSource(Texture2D tex) => _pipeline != null && _pipeline.EnsureSource(tex);

        // Play を始めたときのドメインリロードの直後は、原本の読み直しと色替えの計算し直しを、ウィンドウが
        // 操作されるまで待つ(PreviewPipeline.SourceLoadDeferred)。
        internal bool SourceLoadDeferred => _pipeline != null && _pipeline.SourceLoadDeferred;
        // Draw が Layout のときに見た SourceLoadDeferred(同じフレームの他のイベントもそれで描く)。
        [System.NonSerialized] private bool _deferredAtLayout;
        // Draw が Layout のときに見た、原本を別スレッドで読んでいる途中か(同じフレームの他のイベントもそれで描く)。
        [System.NonSerialized] private bool _loadingAtLayout;
        // 最後に描いたときの原本と拡大表示の土台の寸法。原本を読み直している間は今の寸法が 0 なので、前の絵をこれで並べる。
        [System.NonSerialized] private Vector2Int _drawnSource, _drawnDetail;
        internal void DeferSourceLoad() => _pipeline?.DeferSourceLoad();
        internal void EndSourceLoadDeferral() => _pipeline?.EndSourceLoadDeferral();

        [System.NonSerialized] private IrocaWindow _host;

        public void Initialize(IrocaWindow host) {
            _host = host;
            if (_pipeline == null) {
                _pipeline = new PreviewPipeline(host);
                _pipeline.SourceInvalidated += OnSourceInvalidated;
                _pipeline.DetailBasesReady += OnDetailBasesReady;
            }
            _pipeline.Resume();
            _renderer ??= new PreviewRenderer();
            _renderer.Initialize(host);
        }

        /// <summary>
        /// 保持しているフル段の出力を捨てる(拡大表示の切り出し元にしない)。処理したゾーンの集合が
        /// 変わったとき(ソロ表示の切り替え)に呼ぶ。次のフル段の確定までは拡大表示を作り直さない。
        /// </summary>
        public void InvalidateFullOutput() => _pipeline?.InvalidateFullOutput();

        /// <summary>次のプレビュー再生成では、段階的リファインのプロキシ段を使わない(<see cref="PreviewPipeline.SkipProxyOnce"/>)。</summary>
        public void SkipProxyOnce() => _pipeline?.SkipProxyOnce();

        /// <summary>
        /// ソース画素が変わったとき（テクスチャ差し替え・取り込み直し・エクスポートで
        /// 元ファイルを上書き）に、その画素から導かれた状態を漏れなく捨てる(<see cref="PreviewPipeline.InvalidateSourceCache"/>)。
        /// 表示の側は <see cref="OnSourceInvalidated"/> で捨てる。
        /// </summary>
        public void InvalidateSourceCache() => _pipeline?.InvalidateSourceCache();

        // 計算の側が原本から導いた状態を捨てた。表示も旧テクスチャのものを捨てる。
        private void OnSourceInvalidated() {
            _detailHiddenForDrag = false;
            _renderer?.OnSourceInvalidated();
        }

        // 拡大表示の土台(取り込み後の寸法へ縮めた原本・出力)が背景で届いた。土台が無い間の作り直しは何もせずに
        // 終わっているので、作り直させる(作り直し待ちが既にあれば、その打刻のまま。体感速度の計測の引き渡しを崩さない)。
        private void OnDetailBasesReady() {
            var dv = DetailView;
            if (dv != null && dv.lastDetailDirtyTime <= 0) {
                dv.lastDetailDirtyTime = System.Math.Max(double.Epsilon, EditorApplication.timeSinceStartup);
            }
        }

        /// <summary>
        /// 拡大表示の土台を「元の解像度」の設定(<see cref="DetailFullResolution"/>)に合わせる。Draw が毎回呼び、
        /// 合っていれば何もしない。切り替わったら、今の拡大表示を捨てて作り直させる。
        /// </summary>
        internal void SyncDetailResolution() {
            if (_pipeline == null || !_pipeline.SyncDetailResolution()) {
                return;
            }
            DetailView.InvalidateDisplay();
            DetailView.lastDetailDirtyTime = EditorApplication.timeSinceStartup;
            _host?.RequestRepaint();
        }

        // 拡大表示(詳細クロップ)の座標の土台。取り込み後の寸法で映すときはその寸法の原本、そうでなければ作業解像度の原本。
        internal NativePixels DetailSource => _pipeline?.DetailSource;
        internal int DetailW => _pipeline?.DetailW ?? 0;
        internal int DetailH => _pipeline?.DetailH ?? 0;
        internal DetailPreviewView DetailView => _renderer?.Detail;

        // 拡大表示の切り出し元(いまの原本で作ったフル段の出力。DetailSource と同じ寸法)。まだ無ければ null。
        internal NativePixels DetailOutput => _pipeline?.DetailOutput;

        // テスト・計測(WindowOutputParityTests・MemoryBench)が、OnGUI を回さずに作り直し、概要段・確定段の
        // 終わりを待って確定段の出力を読むためのメンバー。
        internal void GeneratePreviewAsync(bool dragOnly = false) => _pipeline?.GeneratePreviewAsync(dragOnly);
        internal bool IsGenerating => _pipeline != null && _pipeline.IsGenerating;
        internal NativePixels FullOutput => _pipeline?.FullOutput;

        /// <summary>いま持っている処理用の画素(作業解像度)の寸法(<see cref="PreviewPipeline.TryGetWorkingSize"/>)。</summary>
        internal bool TryGetWorkingSize(out int w, out int h) {
            if (_pipeline != null) {
                return _pipeline.TryGetWorkingSize(out w, out h);
            }
            w = h = 0;
            return false;
        }

        /// <summary>直近に確保した処理用の画素が、元ファイルをデコードしたものか(取り込み済みテクスチャではなく)。</summary>
        public bool TrueSourceFromFile => _pipeline != null && _pipeline.TrueSourceFromFile;

        /// <summary>このテクスチャの元ファイルを開けずにいるか(<see cref="PreviewPipeline.SourceFileLocked"/>)。</summary>
        internal bool SourceFileLocked(Texture2D tex) => _pipeline != null && _pipeline.SourceFileLocked(tex);

        /// <summary>開けなかった元ファイルをいま確かめ直す。開ければ読み直して true(<see cref="PreviewPipeline.RetryLockedSource"/>)。</summary>
        internal bool RetryLockedSource(Texture2D tex) => _pipeline != null && _pipeline.RetryLockedSource(tex);

        /// <summary>このテクスチャから処理用の画素を取れるか(<see cref="PreviewPipeline.CanProvideSourcePixels"/>)。</summary>
        public bool CanProvideSourcePixels(Texture2D tex) => _pipeline != null && _pipeline.CanProvideSourcePixels(tex);

        /// <summary>原本の今の状態。読み終えていなければ別スレッドで読み始める(<see cref="PreviewPipeline.PollSource"/>。止まらない)。</summary>
        internal SourceState PollSource(Texture2D tex) => _pipeline != null ? _pipeline.PollSource(tex) : SourceState.Unavailable;

        /// <summary>
        /// 自動調整など他ビューが、プレビューと同一の true source 画素(作業解像度)で解析するための読み取り専用アクセサ
        /// (<see cref="PreviewPipeline.TryGetTrueSourcePixels"/>。参照は足さない)。
        /// </summary>
        public bool TryGetTrueSourcePixels(Texture2D tex, out NativePixels pixels, out int w, out int h) {
            if (_pipeline != null) {
                return _pipeline.TryGetTrueSourcePixels(tex, out pixels, out w, out h);
            }
            pixels = null;
            w = h = 0;
            return false;
        }

        public void Dispose() {
            Suspend();
            _pipeline?.Dispose();
            _renderer?.Dispose();
        }

        public void Suspend() {
            // ジョブを止め、プレビューの原本・確定段の出力・使い回しのバッファ・選択キャッシュ(Mono のヒープの外)を
            // 手放す。閉じる・リロードの前に呼ばれるので、ここで返せば OS へ戻る。開き直したら Initialize が作り直し、
            // Draw が読み直す。
            _pipeline?.Suspend();
            EndPick();
            // テクスチャ・拡大表示・差分のマテリアル・見た目も手放す。次に描くときに作り直す。
            _renderer?.Release();
            ClearSceneHighlight();
            ReleaseUvDetail();
        }

        /// <summary>
        /// 本体にプレビューを描かないとき(幅の狭いウィンドウ・別ウィンドウへ切り出している間)も、計算だけは進める。作り直しは
        /// <see cref="Draw"/> の中から進むので、描かないと止まり、シーンのアバターの色(結果で変わる)が追従しなかった。
        /// 届いた結果は表示の前の 1 枚だけが残る(<see cref="PreviewPipeline.TakePendingFrame"/>)。
        /// </summary>
        internal void TickWithoutDrawing() {
            // どこにもプレビューを描いていない(切り出したウィンドウも無いか裏のタブ)間は、拡大表示も要らない。
            if (_pipeline != null && !IrocaPreviewWindow.IsShown) {
                _pipeline.DetailWanted = false;
            }
            var sourceTexture = _host.SourceTexture;
            if (sourceTexture == null || SourceLoadDeferred || PollSource(sourceTexture) != SourceState.Ready) {
                return;
            }
            _pipeline.Tick(pointerHeld: PointerHeld);
        }

        /// <summary>
        /// プレビューを描く(IMGUIContainer の中。見出しの行とモードの行は欄の外の <see cref="PreviewHeader"/>)。
        /// 描き終えた Repaint ごとに <see cref="HeaderStamp"/> を進め、ホストが見出しへ写し直す(ズーム・生成中などは
        /// ここで決まる)。
        /// </summary>
        public void Draw() {
            if (_frameSize.x <= FrameMargin * 2f || _frameSize.y <= FrameMargin * 2f) {
                return;
            }
            TickGlide();
            GUI.BeginClip(Frame);
            DrawFrame();
            GUI.EndClip();
            // 離した知らせを受ける所が無かった(読み直しの間・ジョブで操作を止めている間は、枠の入力を受けない)。
            if (_pick.Active && Event.current.rawType == EventType.MouseUp && Event.current.button == 0) {
                EndPick();
            }
            if (Event.current.type == EventType.Repaint) {
                unchecked { _headerStamp++; }
            }
        }

        // 画像の代わりに出す文(枠の真ん中)。
        private void DrawMessage(string text) => GUI.Label(new Rect(FrameMargin, FrameMargin, _frameSize.x - FrameMargin * 2f,
            _frameSize.y - FrameMargin * 2f), text, MessageStyle);

        private void DrawFrame() {
            // プレビューが確立していない経路は、見出しを題名だけにして(_headerShowsControls)、案内だけを描く。
            var sourceTexture = _host.SourceTexture;
            if (sourceTexture == null) {
                _headerShowsControls = false;
                DrawMessage(Localization.SetTexture);
                return;
            }

            // Play 中のリロード直後は、ウィンドウが操作されるまで原本を読まない(_deferSourceLoad)。
            // 決めるのは Layout のとき(ボタンの処理で途中から原本を読んでも、同じフレームの描くものを変えない)。
            if (Event.current.type == EventType.Layout) {
                _deferredAtLayout = SourceLoadDeferred;
            }
            if (_deferredAtLayout) {
                _headerShowsControls = false;
                DrawMessage(Localization.PreviewDeferredInPlayMode);
                return;
            }

            // エクスポートと同じフル解像度ソースを確保（プレビュー＝実結果の一致のため）。
            // 原本が読めなければインポート済みテクスチャに切り替わるので、
            // ここで Read/Write を別途要求しない（PNG/JPG は Read/Write なしで表示できる）。
            // PNG は別スレッドで読み、読み終えるまでは案内だけを出す(エディタを止めない)。読んでいるかは Layout のときに
            // 決める(同じフレームの他のイベントも同じものを描く)。
            // 同じテクスチャの読み直し(上書き保存・取り込み直し)なら、前の絵を描き続ける(held。絵が消えて戻らないように)。その間は
            // 入力を受けず、計算と拡大表示も進めない(原本の画素がまだ無い。寸法は最後に描いたときのもので並べる)。
            var sourceState = PollSource(sourceTexture);
            if (Event.current.type == EventType.Layout) {
                _loadingAtLayout = sourceState == SourceState.Loading;
            }
            bool held = _loadingAtLayout || sourceState == SourceState.Loading;
            if (held && (!HasFrameForCurrentTexture || _drawnSource.x <= 0)) {
                // 見出しは消さない(一度プレビューを出した後は、切り替えのたびに見出しの高さが変わり、枠と設定列が動いて戻った)。
                // 見出しを出しているなら、文はそのモードの行に出る(CurrentGeneratingLabel)。
                if (!_headerShowsControls) {
                    DrawMessage(Localization.PreviewLoadingSource);
                }
                return;
            }
            if (!held && sourceState == SourceState.Unavailable) {
                _headerShowsControls = false;
                return;
            }

            if (!held) {
                ApplyPendingResults();
                // 「元の解像度」を切り替えた直後なら、拡大表示の土台を合わせる(このフレームの拡大表示の寸法を決める前に)。
                SyncDetailResolution();
                // 作り直しの状態機械(ドラッグ中はプロキシで追従し、手を止めるか離したら確定する)。
                _pipeline.Tick(pointerHeld: PointerHeld);
            }

            UpdatePixelsPerPoint();
            var maskView = _host._maskView;
            if (!held) {
                TickMaskOverlay(maskView);
            }
            TickAppearance();

            if (!HasFrameForCurrentTexture) {
                // 初回生成中(開いた直後)はまだ見出しに操作とモードの行が無いので、生成状態だけ単独の 1 行で表示する。別のテクスチャへ
                // 切り替えたときは見出しを出したままで、文はそのモードの行に出る(2 か所に出さない)。
                // 作れなかったときは、絵の代わりに対処まで出す(枠が空のままだと、待てば出るのか分からない)。
                if (_pipeline != null && _pipeline.GenerationFailed) {
                    DrawMessage(Localization.PreviewFailed + "\n" + Localization.PreviewFailedHelp);
                } else if (!_headerShowsControls) {
                    DrawMessage(CurrentGeneratingLabel());
                }
                return;
            }

            // 右クリックの「メッシュの形で」に使う UV の地図を先に作り始める(探索は次の更新で 1 回・地図は背景。
            // MeshPartController.FoundForDrawing)。始めるのがマスク欄の「メッシュ」行と島の表示だけだと、欄を畳み島の表示も
            // 切っていれば、最初の右クリックが探索と地図作りの全部をメインスレッドで待つ(2026-11-12 からは、開発者向けの
            // 島の情報が描くたびに探索の結果を読んでいて、その副作用で始まっていた)。右クリックのメニューは
            // メッシュの項目を毎回出す(ShowPreviewContextMenu)ので、条件はプレビューを描いていること。読むのは Layout のときだけ
            // (探し終えた後は、作り始めたかを比べるだけ)。最初のプレビューが出てから始めて、その計算と取り合わない。
            if (Event.current.type == EventType.Layout) {
                _ = maskView.MeshParts?.FoundForDrawing;
            }

            if (!held) {
                _drawnSource = new Vector2Int(TrueSourceW, TrueSourceH);
                _drawnDetail = new Vector2Int(DetailW, DetailH);
            }
            int srcW = _drawnSource.x;
            int srcH = _drawnSource.y;
            float scale = (srcW > IrocaConsts.Preview.MaxSize || srcH > IrocaConsts.Preview.MaxSize)
                ? IrocaConsts.Preview.MaxSize / (float)Mathf.Max(srcW, srcH)
                : 1f;
            // 拡大表示の座標の土台(取り込み後の寸法で映すときはその寸法)と、その 1 画素あたりのプレビューテクスチャの画素数。
            // 取り込みで縦横比が変わると縦と横で違うので、細かい方で拡大表示の要否を決める。
            int detW = _drawnDetail.x, detH = _drawnDetail.y;
            float detScale = detW > 0 && detH > 0 ? scale * Mathf.Min((float)srcW / detW, (float)srcH / detH) : scale;

            // 全体表示(100%)の倍率は枠の大きさで決まり、ズームの上限はそれに依存する
            // (上限は画面上の表示倍率で決まっているので、全体表示が大きいほどズームの数字は小さく済む)。
            UpdateFitScale();
            // 極小のテクスチャ(ランプ・パレット)は全体表示の倍率だけで上限を超えるが、100%(全体表示)には必ず届かせる
            // (届かないと「リセット」で 50% になり、全体が見えない)。
            float maxZoom = Mathf.Max(1f, ComputeMaxZoom(scale) / _fitScale);

            // 保存されていた半端なズームの値や、枠の大きさが変わって上限を超えた値を、毎フレームいちばん近い刻みへ整える。
            // 見出しのズームの表示はここで確定した値を写す。
            previewZoom = ZoomSteps.Snap(previewZoom, maxZoom);

            // 見出し(題名・比較/差分・元を表示・ズーム)とモードの行は PreviewHeader が描く(ここで決めた値を写す)。
            _headerShowsControls = true;
            // 元の画像を見せるか(見せ方の「元を表示」)。
            bool peekOriginal = originalMode && rawPreviewTexture != null;

            float effZoom = EffectiveZoom;
            _renderer.SyncMagnifyFilters(scale, DeviceZoom);

            // 詳細モード: ソースが縮小されて表示されている(scale<1)テクスチャを、プレビューテクスチャより
            // 大きく表示しているとき(拡大したとき・広いウィンドウの全体表示)、低解像度プレビューの
            // 引き伸ばしではなくソース解像度から作り直したクロップを出す。前後比較では同じ切り出しを
            // 変更前・変更後の両方に重ねる。
            bool detailActive = !held && detScale < 1f &&
                                DetailPreviewView.NeedsDetail(effZoom, _pixelsPerPoint);
            // 計算の側へ、拡大表示が要るかを伝える(要る間だけ、取り込み後の寸法へ縮めた原本・出力を作る)。
            if (!held) {
                _pipeline.DetailWanted = detailActive;
            }

            // Scene でモデルをクリックした直後は、拡大中ならその場所が見えるところまで動かす。
            ApplyPendingSceneFocus();

            // 画像の矩形(枠の座標)。横並びでは、同じ大きさの 2 枚を左右の半分に 1 枚ずつ置く。
            var before = ImageRect(previewZoom, ref _pan);
            var after = Shift(before, new Vector2(LeftPaneWidth, 0f));
            bool overflowsFrame = Overflows(before);
            // 描く矩形(「広げる」や横並びに替えた直後は、前の場所から滑らせる)。入力と拡大表示の範囲は、行き先の矩形で決める。
            Rect drawnAfter = after, drawnBefore = before;
            float drawnPane = LeftPaneWidth;
            GlideRects(ref drawnAfter, ref drawnBefore, ref drawnPane);

            // 拡大表示を重ねてよいか(倍率が足りていて、ドラッグの追従で隠していない)と、重ねる位置を求めるもの。
            var detail = new DetailPlacement(detailActive && !_detailHiddenForDrag, detW, detH);
            bool needsBefore = SideNow || SplitNow;
            _renderer.DrawSingle(drawnAfter, peekOriginal, diffMode, detail, maskView, keepRaw: needsBefore);
            if (SplitNow) {
                // 線の左に変更前を重ねる(切り抜きの端は線と同じ画素)。
                GUI.BeginClip(new Rect(0f, 0f, SplitX(drawnAfter), _frameSize.y));
                _renderer.DrawBefore(drawnAfter, detail);
                if (maskView.maskPaintActive) {
                    // 線の左でも塗れるので、塗った所を見せる(DrawSingle と同じ理由)。
                    _renderer.DrawMasks(drawnAfter, detail, maskView);
                }
                GUI.EndClip();
            }

            // 連続領域モードのシード(任意上書き)を十字オーバーレイで描画。
            if (Event.current.type == EventType.Repaint && drawnAfter.width > 0) {
                // 開発者向けの UV の詳しい表示(塗り分け・三角形の線・重なり)。島の輪郭より下に敷く。
                DrawUvDetailOverlay(drawnAfter);
                // メッシュの UV の島の輪郭(表示を ON にしているときだけ)。目印より下に敷く。
                DrawMeshIslandOverlay(drawnAfter);
                // Scene でモデルをクリックした場所(その UV の島とクリック位置)
                DrawSceneHighlightOverlay(drawnAfter);
                DrawFloodFillSeedOverlay(drawnAfter);
                // スポイトで色を取った位置(自動調整が AI 提案をかける位置)の目印
                DrawSampleUvOverlay(drawnAfter);
                // AI 提案の反映待ちクリック位置(受理済み・未反映)の目印
                DrawAiSuggestPendingOverlay(drawnAfter);
                // 開発者向けの、カーソルの下の島の情報(いちばん上)
                DrawUvDetailHover(drawnAfter);
            }

            if (drawnPane > 0.5f && rawPreviewTexture != null) {
                // 横並びの左の半分。右の画像のはみ出しを地で隠してから、変更前を描く。
                var pane = new Rect(0f, 0f, drawnPane, _frameSize.y);
                GUI.BeginClip(pane);
                EditorGUI.DrawRect(pane, IrocaColors.PreviewStage);
                _renderer.DrawBefore(drawnBefore, detail);
                GUI.EndClip();
            }
            if (Event.current.type == EventType.Repaint) {
                if (SideNow) {
                    DrawCaption(drawnBefore, new Rect(0f, 0f, drawnPane, _frameSize.y), Localization.Before);
                    DrawCaption(drawnAfter, MainPane, Localization.After);
                } else if (SplitNow) {
                    DrawSplitLine(drawnAfter);
                }
                // 見えている範囲と画像の矩形を記録する(拡大表示の切り出しの範囲と、描く位置の計算に使う)。横並びの 2 枚は同じ所を
                // 見せているので、1 枚分だけでよい。
                DetailView.lastViewportW = PaneWidth;
                DetailView.lastViewportH = _frameSize.y;
                DetailView.lastPreviewRect = before;
            }

            // 拡大表示の切り出しを作り直す。範囲はこのフレームの配置(画像の矩形・倍率)で決める
            // (以前は描く前に前のフレームの矩形で決めていたので、ズームした直後は 1 コマ古い範囲を切り出していた)。
            if (detailActive) {
                TickDetailGeneration(detScale, effZoom, srcW, srcH);
            } else if (!held) {
                ReleaseDetailWhileNotZoomed();
            }

            if (!held) {
                HandleFrameInput(after, SideNow ? before : default, maxZoom, overflowsFrame, srcW, srcH);
            }
        }

        /// <summary>
        /// 枠の中の入力(ズーム・スポイト・シード・ブラシ・右クリック・パン)。<see cref="DrawFrame"/> が枠のスクロールビューの中で呼ぶ
        /// (読み直しの間の前の絵には呼ばない)。
        /// </summary>
        /// <param name="activePreviewRect">変更後の画像の矩形。</param>
        /// <param name="beforePanRect">横並びの変更前の画像の矩形(無ければ幅 0)。</param>
        private void HandleFrameInput(Rect activePreviewRect, Rect beforePanRect, float maxZoom, bool overflowsFrame, int srcW, int srcH) {
            var maskView = _host._maskView;
            if (Event.current.type == EventType.MouseDown) {
                StopGlide();
            }
            HandlePreviewGlobalInput(maxZoom);

            // スポイト・シード指定とマスクペイントは排他。ペイントに入ったら解除する(武装は IrocaWindow.ArmEyedropper がブラシを切る)。
            if (maskView.maskPaintActive) {
                if (!string.IsNullOrEmpty(_host.EyedropperZoneId)) {
                    _host.EyedropperZoneId = null;
                }
                if (!string.IsNullOrEmpty(_host.SeedPickZoneId)) {
                    _host.SeedPickZoneId = null;
                }
            }

            bool eyedropperArmed = !string.IsNullOrEmpty(_host.EyedropperZoneId) && !maskView.maskPaintActive;
            // シード指定の武装（ゾーンカードの「指定」ボタン）。スポイトと同じ one-shot で、
            // 素のクリックを横取りする。両方が武装することはない（互いに解除し合う）が、
            // 念のためスポイトを優先する。
            bool seedPickArmed = !string.IsNullOrEmpty(_host.SeedPickZoneId)
                                 && !maskView.maskPaintActive && !eyedropperArmed;

            HandleSplitInput(activePreviewRect, picking: eyedropperArmed || seedPickArmed, painting: maskView.maskPaintActive);
            // スポイト・シード指定で押してから離すまで(離したときに決める)。ID は武装の有無に依らず発行する。
            _pickControlId = GUIUtility.GetControlID(FocusType.Passive);
            HandlePressedPick(overflowsFrame, srcW, srcH);

            // スポイトの見本・ブラシのカーソルをマウスに付いて動かす(押していないときも)。
            // スポイトは前後比較の変更前(左)でも取れるので、見本は両方の画像の上で付いて動かす。
            if (eyedropperArmed || maskView.maskPaintActive || UvDetailOverlay.HoverActive) {
                HandleHoverRepaint(activePreviewRect, eyedropperArmed ? beforePanRect : default);
            }

            // スポイト武装中はプレビュークリックを横取りして実画素からサンプル取得に充てる
            // （シード設定・パンより優先。取得すると one-shot で自動解除）。
            if (eyedropperArmed) {
                HandleEyedropperInput(activePreviewRect, srcW, srcH, beforePanRect);
            }

            // 連続領域モードのシード入力。ゾーンカードの「指定」で武装しているときは素のクリックを、
            // それ以外は従来どおり Shift+クリックを受ける。マスクペイント中・スポイト中は無効。
            if (!maskView.maskPaintActive && !eyedropperArmed) {
                HandleFloodFillSeedInput(activePreviewRect, seedPickArmed);
            }

            // ブラシ操作 UI は MaskBrushWindow パレットに分離されたため、メインの
            // マスク foldout の開閉とペイント可否は連動させない（閉じても塗れる）。
            if (maskView.maskPaintActive) {
                HandlePreviewPaintInput(activePreviewRect);
            }

            // 右クリックメニュー(AI 提案・メッシュのパーツ操作)。どのモードでも左ボタンしか使わないので、
            // ブラシ中でも開ける。スポイト・シード指定は one-shot の左クリック待ちなので、その間は出さない
            // (待ちの最中に別の操作が割り込むと、どちらが効いたのか分からなくなる)。
            if (!eyedropperArmed && !seedPickArmed) {
                HandlePreviewContextMenu(activePreviewRect);
            }

            // パンは「画像が枠に収まっていない」とき常に許可する(はみ出しの判定は枠の大きさを決めたところで済ませてある)。
            // 収まっているときも呼ぶ(掴んだまま縮めたときに、離した知らせを受けるため)。
            //
            // 中ボタンドラッグと Alt+左ドラッグはどのツールとも衝突しないので、**どのモードでも**
            // パンできる。以前は塗る/消す中に左ドラッグがブラシへ取られ、拡大して塗っていると
            // 表示を動かす手段が無かった（2026-09-11 の UX 見直し）。
            // 素の左ドラッグは、ブラシ・スポイト・シード指定が使っていないときだけここで受ける
            // (スポイト・シード指定の間のドラッグは DragPick が動かす)。
            bool leftDragPans = !maskView.maskPaintActive && !eyedropperArmed && !seedPickArmed;
            HandlePreviewPanInput(activePreviewRect, leftDragPans, beforePanRect, beforeLeftDragPans: !eyedropperArmed,
                canPan: overflowsFrame);
        }

        /// <summary>
        /// 拡大表示をやめている間の後始末。縮めたタイルのキャッシュは持たない。表示中の切り出しは、次に拡大したときに
        /// 作り直しが届くまでの間に描くので残すが、その間に色替えの結果が変わって古くなっていたら捨てる
        /// (残すと、拡大した瞬間に前の色の四角が重なる)。
        /// </summary>
        internal void ReleaseDetailWhileNotZoomed() {
            if (DetailView.ShownStale) {
                DetailView.InvalidateDisplay();
            } else {
                DetailView.ReleaseTiles();
            }
        }

        /// <summary>
        /// バックグラウンドのジョブ(プレビュー・差分・詳細)が仕上げた結果をテクスチャへ反映する。
        /// <see cref="Draw"/> が毎フレーム、再生成の判断より前に呼ぶ。GUILayout は呼ばない。
        /// </summary>
        internal void ApplyPendingResults() {
            // バックグラウンドプレビュータスクからの結果を適用（Texture2D API: メインスレッドのみ）
            if (_pipeline.TakePendingFrame(out var frame)) {
                ApplyPendingPreview(frame);
            }

            // バックグラウンド詳細プレビュータスクからの結果を適用
            if (_renderer.ApplyPendingDetail()) {
                // 拡大表示用のマスクの重ね表示も、新しい範囲で作り直す(MaskPaintView.RebuildDetailOverlay)。
                RebuildDetailMaskOverlay();
                // 隠している間は新しい切り出ししか作らない(Draw の詳細生成の条件)ので、届いたら見せてよい。
                _detailHiddenForDrag = false;
            }
        }

        /// <summary>
        /// 計算の側から受け取った結果(表示寸法の変更後・変更前)をテクスチャへ上げ、拡大表示を追従させる
        /// (マスクの重ね表示は <see cref="TickMaskOverlay"/>)。
        /// </summary>
        private void ApplyPendingPreview(PreviewFrame frame) {
            var stage = frame.Stage;
            if (stage != null) {
                stage.UploadStart = PreviewLatencyCycle.Now;
            }

            _renderer.UploadFrame(frame);
            var shownFor = _host.SourceTexture;
            if (!ReferenceEquals(_shownFor, shownFor)) {
                if (!ReferenceEquals(_shownFor, null)) {
                    // 別のテクスチャへ切り替えた後の最初の結果。前のテクスチャで拡大していた倍率と位置は引き継がない
                    // (比較・差分のモードは見方の好みなので残す。「元を表示」は、残すと色替えが効いていないように見えるので戻す)。
                    if (originalMode) {
                        SetMode(PreviewMode.Result);
                    }
                    previewZoom = 1f;
                    _pan = Vector2.zero;
                    _zoomScrollPending = 0f;
                    DetailView.OnViewMoved();
                }
                _shownFor = shownFor;
            }

            // マスクの重ね表示の作り直しは、同じ Draw の後ろで呼ばれる TickMaskOverlay だけが決める(表示寸法が変わったことも
            // そこで検出する)。以前はここでも全体用だけを作り直して maskDirty を下ろしていたので、マスクの変更と結果が同じ
            // 描画に重なると、拡大表示用の重ね表示が作り直されず、次の切り出しが届くまで古いマスクのままだった
            // (AI 提案の反映やゾーンの切り替えの直後)。塗っている間の間引きも素通りしていた。

            // 拡大表示(詳細クロップ)は確定(フル段)の出力から切り出すので、確定を出したときだけ
            // 作り直させる。プロキシの直後は何もしない(切り出し元のフル段の出力がまだ前の状態のまま)。
            if (frame.IsDrag) {
                // ドラッグの追従: 古い拡大表示を隠してこのプロキシを見せる。走っている拡大表示のジョブは
                // 古い切り出し元のものなので取り消す(確定の後で作り直す)。届き済みでまだ貼っていない切り出しも
                // 同じく古い(貼ると隠すフラグも下ろして、プロキシの上に前の色が出る)。
                _detailHiddenForDrag = true;
                _hiddenAtFullVersion = _pipeline.FullOutputVersion;
                DetailView.detailJob.Cancel();
                DetailView.DiscardPending();
            }
            if (frame.IsFinal) {
                // 走っている切り出しと、届き済みでまだ貼っていない切り出しは古いフル段の出力のものなので捨てる(色が古い)。
                DetailView.lastDetailDirtyTime = System.Math.Max(double.Epsilon, EditorApplication.timeSinceStartup);
                DetailView.detailJob.Cancel();
                DetailView.DiscardPending();
            }

            // 体感速度: ここで描いたものがこの OnGUI の終わりに画面へ出る。画面に出るたびに
            // (ドラッグの追従のプロキシも含めて)ここまでのレポートを出す。確定表示(フル)なら
            // 続く拡大表示の再生成も同じ起点で測れるよう引き渡す。
            if (stage != null) {
                stage.UploadEnd = PreviewLatencyCycle.Now;
                _pipeline.NoteShown();
                var latency = frame.Latency;
                if (latency != null) {
                    if (ReferenceEquals(stage, latency.Full)) {
                        DetailView.AttachLatency(latency);
                    }
                    if (PreviewLatency.Publish(latency)) {
                        _host.RequestRepaint();
                    }
                }
            }
        }

        /// <summary>
        /// マスクオーバーレイの反映と、再構築のスケジュール(ペイント中は間引く)。
        /// <see cref="Draw"/> が毎フレーム、再生成の判断の後に呼ぶ。GUILayout は呼ばない。
        /// </summary>
        private void TickMaskOverlay(MaskPaintView maskView) {
            // バックグラウンドで完了したオーバーレイ Color32[] を先に Texture2D へ適用する。
            maskView.ApplyPendingOverlay();
            maskView.ApplyPendingDetailOverlay();
            // ブラシが直接書いた拡大表示用のオーバーレイを、描く直前に 1 回だけ GPU へ上げる(ドラッグのイベントごとには上げない)。
            // 全体用は、画面に出るときに描く側(PreviewRenderer)が上げる。
            if (Event.current.type == EventType.Repaint) {
                maskView.FlushOverlayDirect();
            }

            // マスクオーバーレイ再構築をスケジュール（バックグラウンド計算）。
            // ペイント中は MouseDrag が毎フレーム maskDirty を立てるため、
            // 毎回フル解像度 bool[] を clone してジョブを Cancel→再 Schedule すると
            // GC 圧と CPU 浪費だけが積み上がってジョブが完了しない。
            // ペイント中だけは PaintOverlayThrottleSeconds 間隔に絞り、
            // 進行中のジョブが Apply まで届くようにする。
            // オーバーレイの目標寸法。表示倍率が上がると Point 補間でも粗く見えないよう
            // プレビュー寸法の整数倍へ引き上げる(MaskPaintView.OverlayScale が正)。倍率変更でも
            // 目標が変わるため、maskDirty と同じ経路で再構築する。実寸ではなく最後に構築した
            // 寸法(overlayBuilt*)と比べるのは、マスクが空でテクスチャが無いときに毎フレーム
            // 再構築を起こさないため。倍率は画面上の表示倍率(全体表示の倍率込み。値は前フレームで
            // 確定したもの)。
            if (previewTexture != null) {
                int ovScale = maskView.OverlayScale(previewTexture.width, previewTexture.height, DeviceZoom);
                int ovW = previewTexture.width * ovScale;
                int ovH = previewTexture.height * ovScale;
                bool sizeStale = maskView.overlayBuiltW != ovW || maskView.overlayBuiltH != ovH;
                if (maskView.maskDirty || sizeStale) {
                    bool throttle = maskView.isPainting &&
                        (EditorApplication.timeSinceStartup - maskView.lastOverlayRebuildTime)
                            < PaintOverlayThrottleSeconds;
                    if (!throttle) {
                        maskView.lastOverlayRebuildTime = EditorApplication.timeSinceStartup;
                        maskView.RebuildMaskOverlay(ovW, ovH);
                        // マスクが変わったら拡大表示用も作り直す(寸法の変化だけなら範囲は同じなので要らない)。
                        if (maskView.maskDirty) {
                            RebuildDetailMaskOverlay();
                        }
                        maskView.maskDirty = false;
                    }
                    // throttle 時は maskDirty を残し、次フレームで再評価する。
                    // ペイント中は MouseDrag が継続的に Repaint を呼ぶので追加の RequestRepaint は不要。
                }
                maskView.SyncOverlayFilter(DeviceZoom);
            }
        }

        /// <summary>
        /// 生成状態の文言。プレビュー確立後は見出しのモードの行(PreviewHeader)の右端(<see cref="HeaderStatusText"/> が少し遅らせる)、
        /// 初回生成中は欄の中の単独の 1 行に出す。
        /// GUILayout は呼ばない。
        /// </summary>
        internal string CurrentGeneratingLabel() {
            // 非生成時は空白 " "(初回生成中の 1 行の高さを保つ)。詳細プレビュー生成も同じ表示に統一する（c107e85）。
            string generatingLabel;
            if (_loadingAtLayout) {
                generatingLabel = Localization.PreviewLoadingSource;
            } else if (_pipeline != null && _pipeline.GenerationFailed) {
                // 作り直している間も、成功するまで出しておく(ドラッグ中に「生成中」と入れ替わって点滅しないように)。
                generatingLabel = Localization.PreviewFailed;
            } else if (IsGenerating) {
                generatingLabel = Localization.GeneratingPreview;
            } else if (DetailView.detailJob.IsRunning || (_pipeline != null && _pipeline.BuildingDetailBases)) {
                generatingLabel = Localization.GeneratingDetailPreview;
            } else {
                generatingLabel = " ";
            }
            return generatingLabel;
        }

        // 見出しの生成状態の文を遅らせる記録。
        [System.NonSerialized] private StatusDelay _statusDelay;

        /// <summary>
        /// 見出しのモードの行に出す生成状態の文(出さないなら null)。短い計算(拡大中のパンの切り出し・スライダーの追従)のたびに出入り
        /// して点滅しないよう、しばらく続いてから出す(<see cref="StatusDelay"/>)。まだ絵が無い間はすぐ出す。
        /// </summary>
        internal string HeaderStatusText() {
            string label = CurrentGeneratingLabel();
            string shown = _statusDelay.Update(string.IsNullOrWhiteSpace(label) ? null : label,
                immediate: !HasFrameForCurrentTexture || label == Localization.PreviewFailed, EditorApplication.timeSinceStartup, out double wait);
            if (wait > 0) {
                // 見出しへ写すのはプレビューを描いた後なので、出す(消す)時刻に描き直しを頼む(走っている間の見回りは 0.25 秒ごとで、
                // 任せると出るのが遅れる)。
                _host.RequestRepaintAfter(wait);
            }
            return shown;
        }

        /// <summary>
        /// 状態の文を、始まってから <see cref="ShowAfterSeconds"/> たつまで出さない。終わってから <see cref="JoinGapSeconds"/> の間に
        /// 次が始まれば続きとみなす(始まりの時刻を引き継ぎ、出していた文もその間は消さない)。引き継がないと、短い計算が続く間は
        /// いつまでも出ないか、出入りを繰り返す。
        /// </summary>
        internal struct StatusDelay {
            internal const double ShowAfterSeconds = 0.3;
            internal const double JoinGapSeconds = 0.1;

            private bool _busy;
            private double _since, _endedAt;
            private string _shown;

            /// <param name="label">今の状態の文(何も走っていなければ null)。</param>
            /// <param name="immediate">待たずに出すか(出した後は、待った後と同じに扱う)。</param>
            /// <param name="wait">この秒数の後に出す・消すものが変わる(0 = 変わらない)。</param>
            /// <returns>出す文(出さないなら null)。</returns>
            public string Update(string label, bool immediate, double now, out double wait) {
                wait = 0;
                if (label != null) {
                    if (!_busy) {
                        _busy = true;
                        if (_endedAt <= 0 || now - _endedAt > JoinGapSeconds) {
                            _since = now;
                        }
                    }
                    if (immediate) {
                        _since = System.Math.Min(_since, now - ShowAfterSeconds);
                    }
                    wait = System.Math.Max(0, _since + ShowAfterSeconds - now);
                    _shown = wait > 0 ? null : label;
                    return _shown;
                }
                if (_busy) {
                    _busy = false;
                    _endedAt = now;
                }
                if (_shown != null) {
                    wait = System.Math.Max(0, _endedAt + JoinGapSeconds - now);
                    if (wait <= 0) {
                        _shown = null;
                    }
                }
                return _shown;
            }
        }

        /// <summary>
        /// 拡大表示の切り出しの作り直しを始める(作り直しが要り、走っているものが無いとき)。範囲はこのフレームの
        /// 画像の矩形(lastPreviewRect)から決めるので、Repaint の、画像の矩形が
        /// 決まった後で呼ぶ。作り直し待ち・走っている間は再描画を頼み続ける(終わったらすぐ最新の範囲で作り直す)。
        /// </summary>
        private void TickDetailGeneration(float detScale, float effZoom, int srcW, int srcH) {
            var dv = DetailView;
            if (Event.current.type == EventType.Repaint &&
                !dv.detailJob.IsRunning &&
                (!_detailHiddenForDrag || FullOutputFreshSinceHide) &&
                dv.lastDetailDirtyTime > 0 &&
                dv.lastPreviewRect.width > 0) {
                var latency = dv.TakeLatencyFor(dv.lastDetailDirtyTime, srcW, srcH);
                dv.lastDetailDirtyTime = 0;
                dv.GenerateDetailPreviewAsync(detScale, effZoom, _pixelsPerPoint, dv.lastViewportW, dv.lastViewportH, dv.lastPreviewRect, latency);
            } else if (dv.lastDetailDirtyTime > 0 || dv.detailJob.IsRunning) {
                // 作り直しは Repaint のときにしか始めないので、それ以外の入力のイベント(スクロール・ドラッグ)なら
                // 次の Repaint を頼む。Layout は後に続くイベントがあるので頼まない(Layout は毎回の描き直しの最初にも来るので、
                // ここで頼むと描き直しが途切れなくなる)。保険の定期確認だけ予約する。
                // 走っている間・Repaint でも始められない間(確定段の出力待ち)は、終わり(切り出し・確定段の apply)が
                // 描き直しを頼むので、毎フレームは描き直さずに間をあけて見に来るだけにする。
                var type = Event.current.type;
                if (!dv.detailJob.IsRunning && type != EventType.Repaint && type != EventType.Layout) {
                    _host.RequestPreviewRepaint();
                } else {
                    _host.RequestRepaintAfter(PreviewPipeline.BackgroundPollSeconds);
                }
            }
        }

        /// <summary>
        /// 拡大表示用のマスクの重ね表示を、詳細プレビューのいまの範囲で作り直す(詳細が無ければ何もしない)。
        /// </summary>
        internal void RebuildDetailMaskOverlay() {
            var mv = _host._maskView;
            var t = DetailView.detailPreviewTexture;
            if (mv == null || t == null || DetailW <= 0 || DetailH <= 0) {
                return;
            }
            if (DetailView.detailCropW <= 0 || DetailView.detailCropH <= 0) {
                return;
            }
            mv.RebuildDetailOverlay(DetailW, DetailH, DetailView.detailOriginX, DetailView.detailOriginY,
                                    DetailView.detailCropW, DetailView.detailCropH, t.width, t.height);
        }

        // ── 見出しの行とモードの行(UI Toolkit の PreviewHeader が写す。書くのはここの入口) ──────────
        // 段 6 までは Draw の頭で IMGUI として描き、1 行に収まるかを文字の幅の手計算で決め(HeaderLayout)、枠より上の高さを
        // 前の描画で測っていた(_chromeAboveViewportH)。今は欄の外に UI Toolkit で並べ、並びは flex-wrap、高さは配置が決める。

        // 見出しに操作(比較・差分・元を表示・ズーム)とモードの行を出すか。プレビューを描けたら出し(それまでは題名だけ)、読み込み中・
        // 計算中は前のまま。消すのは、テクスチャが無い・読めない・Play 中の待ちのときだけ。
        [System.NonSerialized] private bool _headerShowsControls;
        // 描いた Repaint の数。ホストはこれが進んだら見出しへ写し直す(ズームの値・生成中などは描く中で決まる)。
        [System.NonSerialized] private int _headerStamp;

        /// <summary>描いた Repaint の数(進んだら見出しへ写し直す)。</summary>
        internal int HeaderStamp => _headerStamp;

        /// <summary>見出しに操作とモードの行を出すか(最後に描いたときの値)。</summary>
        internal bool HeaderShowsControls => _headerShowsControls;

        /// <summary>変更前の画像があるか(無ければ、元と見比べる見せ方は選べない)。</summary>
        internal bool HasRawPreview => rawPreviewTexture != null;

        /// <summary>「アバターの色」ボタンを出すか(最後の Layout で決めた値)。</summary>
        internal bool AppearanceAvailable => _appearanceAvailableAtLayout;

        /// <summary>見出しに出すズームの値の最大(%)。見出しは、この値の文字が入る幅をいつも取る。</summary>
        internal static int MaxZoomPercent => Mathf.RoundToInt(ZoomSteps.Max * 100f);

        /// <summary>見出しに出すズームの値(%)。</summary>
        internal int ZoomPercent => Mathf.RoundToInt(previewZoom * 100f);

        /// <summary>ソロ表示しているゾーン(無ければ null)。</summary>
        internal ColorZone SoloZone => _host != null ? _host.SoloZone : null;

        /// <summary>「アバターの色」(マテリアルの色の設定を当てた見え方)を切り替える。</summary>
        internal void SetAppearanceMode(bool on) {
            if (on == appearanceMode) {
                return;
            }
            appearanceMode = on;
            _host.RequestRepaint();
        }

        /// <summary>「なめらか」を切り替える。</summary>
        internal void SetSmoothMagnify(bool on) {
            if (on == SmoothMagnify) {
                return;
            }
            SmoothMagnify = on;
            _host.RequestRepaint();
        }

        /// <summary>「元の解像度」を切り替える。土台の作り直しは次の Draw の始め(SyncDetailResolution)。</summary>
        internal void SetDetailFullResolution(bool on) {
            if (on == DetailFullResolution) {
                return;
            }
            DetailFullResolution = on;
            _host.RequestRepaint();
        }

        /// <summary>
        /// ズームを初期表示(100%)へ戻し、表示位置も先頭へ戻す。ズームは Ctrl+スクロールのみで、拡大したあと初期表示へ戻す手段が
        /// スクロールを戻し切ることしか無かったので、「100%」のボタンだけ置く(−／＋／全体の段階ボタンは見た目が煩雑になったため
        /// 2026-09-14 に撤去)。100% は上限(1 以上)と下限の間に必ずある。
        /// </summary>
        internal void ResetZoom() {
            Glide();
            previewZoom = 1f;
            _pan = Vector2.zero;
            // 見えている範囲が変わるので拡大表示を作り直させる(Ctrl+スクロール経路と同じ)。
            DetailView.OnViewMoved();
            _host.RequestRepaint();
        }

        /// <summary>
        /// プレビュー上のクリックがいま何をするか(スポイト／シード指定／マスクのブラシ／AI 提案)。モードが無ければ null。
        /// 末尾に Esc の案内を付ける。見出しのモードの行(PreviewHeader)が、ソロ表示・生成状態と並べて出す。
        ///
        /// これらのモードは「クリックの意味」を丸ごと変えるのに、状態はゾーンカードや
        /// マスク編集ウィンドウのボタンの色にしか出ていなかった。設定列をスクロールしていたり、
        /// プレビューを別ウィンドウへ切り出していると手掛かりが画面の外にあり、
        /// 「押したのに何も起きない」「意図せず塗ってしまった」の原因になっていた。
        /// </summary>
        internal string InteractionModeText() {
            var maskView = _host._maskView;

            // ★実際にクリックを取る側の優先順位をそのまま写す★（PreviewView.Draw 末尾の
            // 横取り順）。ここだけ別の順に書くと、表示と実際に働くモードが食い違い、
            // 「表示どおりに操作したのに違うことが起きる」という最悪の食い違いになる。
            //   ブラシ中は シード指定 が止まる（maskPaintActive のガード。右クリックメニューは開ける）
            //   スポイト中は シード指定・右クリックメニュー が止まる
            //   シード指定中は 右クリックメニュー が止まる
            //   AI 提案はモードではなく、推論待ちの間だけ状態として出す
            bool paintActive = maskView != null && maskView.maskPaintActive;
            bool eyedropper = !paintActive && !string.IsNullOrEmpty(_host.EyedropperZoneId);
            bool seed = !paintActive && !eyedropper && !string.IsNullOrEmpty(_host.SeedPickZoneId);
            // AI 提案はモードを持たないので、推論待ちがある間だけ状態として出す。
            var aiCtl = maskView != null ? maskView.SuggestControllerIfCreated : null;
            bool ai = !paintActive && !eyedropper && !seed
                      && aiCtl != null && aiCtl.PendingClicks.Count > 0;

            string mode = null;
            if (eyedropper) {
                mode = Localization.PreviewModeEyedropper;
            } else if (paintActive) {
                mode = string.Format(
                    maskView.brushEraseMode ? Localization.PreviewModeEraseFormat
                                            : Localization.PreviewModePaintFormat,
                    maskView.ActiveTargetName(), maskView.ActiveLayerName());
                // ブラシ中も AI の待ちは進む(Esc は先にブラシを解除し、待ちの取り消しは 2 回目)。待ちがあることを添える。
                int aiPending = aiCtl != null ? aiCtl.PendingClicks.Count : 0;
                if (aiPending > 0) {
                    mode += string.Format(Localization.PreviewModeAiPendingFormat, aiPending);
                }
            } else if (seed) {
                mode = Localization.PreviewModeSeed;
            } else if (ai) {
                mode = AiWaitText(MaskSuggestBridge.Service);
            }
            return mode != null ? mode + Localization.PreviewModeEscHint : null;
        }

        /// <summary>
        /// AI 提案の待ちの文。画像の解析の間(Unity を起動した後の最初は長い)は、進みを添える。進みは 5% 刻み(文が変わるたびに
        /// 見出しを並べ直すので、細かく変えない)。進みがまだ分からない間は添えない。
        /// </summary>
        internal static string AiWaitText(IMaskSuggestService svc) {
            int percent = svc != null && svc.Phase == MaskSuggestPhase.Encoding ? AiProgressPercent(svc.Progress) : 0;
            return percent > 0 ? string.Format(Localization.PreviewModeAiProgressFormat, percent) : Localization.PreviewModeAi;
        }

        /// <summary>進み(0〜1)を 5% 刻みの % へ切り捨てる。</summary>
        internal static int AiProgressPercent(float progress) => Mathf.FloorToInt(Mathf.Clamp01(progress) * 20f + 1e-3f) * 5;

        // ── 拡大したときの補間(表示だけの設定) ─────────────────────────
        // オフ(既定): 等倍以上に拡大したら 1 画素ずつ四角く見せる(画素単位で確かめる)。
        // オン: 画素の間をなめらかにつなぐ(ゲームの中でテクスチャを近くから見たときの見え方に近い)。
        // 縮小表示は面平均で作った画像を描くので、どちらでも変わらない。マスクの重ね表示は
        // 「入っている / いない」を見せるものなので、ここでは変えない(MaskPaintView.SyncOverlayFilter)。
        private const string SmoothMagnifyPrefKey = IrocaPrefs.PreviewSmoothMagnify;
        private static bool? s_smoothMagnify;

        /// <summary>拡大したときに画素の間をなめらかにつなぐか。この PC のいろか全体の表示の設定。</summary>
        internal static bool SmoothMagnify {
            get => s_smoothMagnify ??= EditorPrefs.GetBool(SmoothMagnifyPrefKey, false);
            set {
                s_smoothMagnify = value;
                EditorPrefs.SetBool(SmoothMagnifyPrefKey, value);
            }
        }

        // ── 拡大表示の解像度(表示だけの設定。確定段が縮めたものを作るかを決めるので、PreviewPipeline が持つ) ──
        internal const string DetailFullResolutionPrefKey = PreviewPipeline.DetailFullResolutionPrefKey;

        /// <summary>拡大表示を作業解像度のまま映すか(<see cref="PreviewPipeline.DetailFullResolution"/>)。</summary>
        internal static bool DetailFullResolution {
            get => PreviewPipeline.DetailFullResolution;
            set => PreviewPipeline.DetailFullResolution = value;
        }
    }
}
