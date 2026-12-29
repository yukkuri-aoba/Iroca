// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// プレビューの計算が読む、持ち主(いろかのウィンドウ)の状態と知らせ先。<see cref="PreviewPipeline"/> は
    /// ウィンドウを型で知らない(Application は UI を使わない)。
    /// </summary>
    internal interface IPreviewPipelineHost {
        Texture2D SourceTexture { get; }
        EditingSession Editing { get; }
        /// <summary>ソロ表示中のゾーン(表示だけ。無ければ null)。</summary>
        ColorZone SoloZone { get; }
        /// <summary>今あるゾーンの id(削除されたゾーンの、自動調整の入力を刈る)。</summary>
        void RetainZoneInputs(ICollection<string> liveZoneIds);
        void RequestRepaint();
        /// <summary>
        /// seconds 秒後に描き直す(0 以下なら次の更新で)。続けて呼んだときは早い方の時刻で 1 回描く。毎フレーム描き直さずに
        /// 待ちの明け(ドラッグの手を止めたときの待ち)や、計算の様子を見に来るためのもの。
        /// </summary>
        void RequestRepaintAfter(double seconds);
        /// <summary>確定段の色替えで記録したデバッグの記録(記録していなければ null)。</summary>
        void PublishDebugCapture(IDebugCapture capture);
    }

    /// <summary>
    /// 概要段・確定段の結果を表示へ渡すもの。表示はこれを受け取ってテクスチャへ上げ、上げ終えたら
    /// <see cref="Release"/> する(<see cref="PreviewPipeline.TakePendingFrame"/>)。
    /// </summary>
    internal struct PreviewFrame {
        // 表示寸法の変更後・変更前(Mono のヒープの外。このフレームが参照を 1 つずつ持つ)。縮小しないテクスチャでは
        // 確定段の出力・原本そのもの(写さない)。
        public NativePixels Processed;
        public NativePixels Raw;
        public int Width, Height;
        // 確定(フル段)か。確定なら拡大表示をすぐ作り直す。
        public bool IsFinal;
        // ドラッグの追従(プロキシだけ)か。
        public bool IsDrag;
        // どの再生成のどの段か(体感速度の計測用。転送が済んだ時刻を打つ)。
        public PreviewLatencyCycle Latency;
        public LatencyStageMarks Stage;

        /// <summary>持っている画素の参照を返す(上げ終えた・上げずに捨てた)。</summary>
        public void Release() {
            Processed?.Release();
            Raw?.Release();
            Processed = Raw = null;
        }
    }

    /// <summary>
    /// プレビューの計算(0.4.0 の計画の 4-4)。概要段(プロキシ)・確定段(フル段)・ドラッグの追従の状態と、
    /// 選択キャッシュ・出力バッファ・拡大表示の土台・シーンへの反映を持つ。表示(テクスチャ・差分・拡大表示)は
    /// <c>PreviewView</c> が受け取った結果から作る。
    /// 再計算はウィンドウの描画から進める(<see cref="Tick"/>。EditorApplication.update へ移すと、隠れている間の
    /// CPU の使い方とシーンへの反映が変わる)。メインスレッド専用(ジョブの中身はワーカー)。
    /// </summary>
    internal sealed unsafe partial class PreviewPipeline : IDisposable {
        private readonly IPreviewPipelineHost _host;

        internal PreviewPipeline(IPreviewPipelineHost host) {
            _host = host;
            Resume();
        }

        /// <summary>
        /// 閉じた後(<see cref="Suspend"/>)に開き直したとき、手放した選択キャッシュ・出力バッファを作り直す
        /// (ウィンドウの OnEnable。作ってあれば何もしない)。
        /// </summary>
        internal void Resume() {
            _selectionCache ??= new SelectionCache();
            _proxySelectionCache ??= new SelectionCache();
            _outputBuffers ??= new PreviewOutputBuffers();
            _displayBuffers ??= new PreviewOutputBuffers();
            if (!_idleTrimHooked) {
                NativeMemoryLifecycle.IdleTrimmed += OnIdleTrimmed;
                _idleTrimHooked = true;
            }
        }

        /// <summary>
        /// 原本から導いた状態(ジョブ・確定段の出力・キャッシュ)を捨てた。表示も原本から導いたもの(拡大表示・見た目)を
        /// 捨てる。
        /// </summary>
        internal event Action SourceInvalidated;

        // ── 作り直しの要求 ─────────────────────────────────────────

        // 立てた時刻を体感速度の起点(操作の時刻)として記録する(PreviewLatency)。初期値の true は操作ではない。
        private bool _dirty = true;
        private PreviewInputClock _inputClock;
        private PreviewInputClock InputClock => _inputClock ??= new PreviewInputClock();

        /// <summary>作り直しを頼まれている(次の <see cref="Tick"/> で受け取る)。</summary>
        internal bool Dirty => _dirty;

        /// <summary>作り直しを頼む。今の時刻を操作の時刻として記録する。</summary>
        internal void MarkDirty() {
            _dirty = true;
            InputClock.NoteInput(PreviewLatencyCycle.Now);
        }

        // 次回の再生成でプロキシ段(低解像度の概要表示)を使わない 1 回限りのフラグ。GeneratePreviewAsync が消費する。
        private bool _skipProxyOnce;

        /// <summary>
        /// 次のプレビュー再生成では、段階的リファインのプロキシ段を使わない(作り直しの要求は別に立てる。
        /// IrocaWindow.NotifyMasksEditedFullRefine)。
        /// 確定表示が既にある状態での差分的な更新(AI 提案のマスク反映など)でプロキシを挟むと、
        /// 鮮明な表示が一瞬低解像度へ戻る「ちらつき」になる(クリックキュー化でコミットが
        /// 連続すると特に目立つ)。フル段のみで、旧表示を保ったまま、ちらつかせずに差し替える。
        /// 通常の作り直しの要求が直後に重なった場合もフラグは 1 回で消費され、
        /// その再生成のプロキシが 1 度飛ぶだけ(結果は同じ・フィードバックが少し遅れるのみ)。
        /// </summary>
        internal void SkipProxyOnce() => _skipProxyOnce = true;

        // ── ジョブ ─────────────────────────────────────────────

        // 戻り値は (processed, raw) のタプル。raw(ダウンサンプル済み元表示)もジョブ側で
        // 生成することで、テクスチャ切替直後のキャッシュミス時にメインスレッドで走っていた
        // BoxDownsample のヒッチをバックグラウンドへ追い出す。
        // full はフル解像度の出力。シーンのアバターへのプレビュー LivePreview へも渡す。
        // display はフル段の出力を拡大表示の寸法(取り込み後の寸法)へ縮めたもの(その寸法で映さないとき・予約したときに
        // 拡大表示が要らなかったときは null)。
        // どれも Mono のヒープの外で、結果が参照を 1 つずつ持つ(受け取った側が引き取り、受け取らなければ discard で返す)。
        private readonly PreviewJob<FullResult> _previewJob = new PreviewJob<FullResult>();
        private struct FullResult {
            public NativePixels processed, raw, full, display;
            // どのゾーンがどこを塗るか(影の色をマテリアルごとに合わせるのに、シーンのプレビューへ知らせる)。
            public ZoneShareGrid shares;
        }
        // 段階的リファインの第1段。ソースが大きい(scale<1)とき、まず縮小プロキシで概要を即表示する
        // 専用ジョブ。完了 apply で _previewJob(フル解像度)を同一スナップショットでスケジュールする。
        // proxy はソースをプロキシ寸法へ縮小した処理前の画素(_proxySource へ確定する)。
        private readonly PreviewJob<ProxyResult> _proxyJob = new PreviewJob<ProxyResult>();
        private struct ProxyResult {
            public NativePixels processed, raw, proxy;
            public NativePixels stats;   // 統計を数える色(ProxySourceCache.stats)。縮小しないソースでは null

            public void Release() {
                processed?.Release();
                raw?.Release();
                proxy?.Release();
                stats?.Release();
            }
        }

        // 表示へまだ渡していない結果(TakePendingFrame で渡す)。
        private PreviewFrame _pending;

        /// <summary>概要段・確定段のどちらかが走っている(テストが終わりを待つのにも使う)。</summary>
        internal bool IsGenerating => _proxyJob.IsRunning || _previewJob.IsRunning;

        /// <summary>
        /// 概要段か確定段の計算が失敗したまま、絵が新しくなっていない(メモリ不足など)。確定段が成功するか、原本を替えるまで立てておく
        /// (次の計算を始めたときに下ろすと、ドラッグ中は失敗のたびに文が点滅する)。
        /// </summary>
        internal bool GenerationFailed { get; private set; }

        // 計算が例外で終わった。Console に出すのは、続けて失敗しても 1 回だけ。
        private void NoteGenerationFailed(Exception e) {
            if (!GenerationFailed) {
                GenerationFailed = true;
                IrocaLog.Error(LogText.PreviewFailed, e);
            }
            _host.RequestRepaint();
        }

        // 拡大表示に映す寸法の原本・出力を縮めるジョブ(EnsureDetailBases)。縮めるだけで作業配列のプールは借りない。
        // 結果が参照を 1 つずつ持つ(受け取った側が引き取り、受け取らなければ discard で返す)。
        private readonly PreviewJob<DetailBasesResult> _detailBasesJob = new PreviewJob<DetailBasesResult>();
        private struct DetailBasesResult {
            public NativePixels source, output;
        }
        // 走っている縮小ジョブが何から何を作っているか(同じものを頼み直さない。参照は持たない)。
        private NativePixels _detailBasesJobSource, _detailBasesJobOutput;
        private int _detailBasesJobW, _detailBasesJobH, _detailBasesJobFullVersion;
        // 走っている確定段のジョブが、拡大表示に映す寸法の出力も作るか(作るなら縮小ジョブで頼まない)。
        private bool _fullJobBuildsDisplay;

        /// <summary>拡大表示に映す寸法の原本・出力を背景で縮めている(表示の「生成中」・テストの待ち)。</summary>
        internal bool BuildingDetailBases => _detailBasesJob.IsRunning;

        /// <summary>
        /// 拡大表示に映す寸法の原本・出力を縮めて受け取った(拡大表示の土台ができた)。表示は拡大表示を作り直す
        /// (土台が無い間の作り直しは何もせずに終わっているので、ここで頼み直す)。
        /// </summary>
        internal event Action DetailBasesReady;

        // 直近に確定したフル段のフル解像度の出力(参照を 1 つ持つ)と、その元画素(同じ元画素から作ったかを
        // 見るためだけに覚える。参照は持たない)。拡大表示(詳細クロップ)はここから切り出す。元画素が変わったら
        // 使わない(InvalidateSourceCache / InvalidateFullOutput)。
        private NativePixels _fullOutput;
        private NativePixels _fullOutputSource;

        /// <summary>今の原本で作った確定段の出力(フル解像度)。まだ無ければ null。</summary>
        internal NativePixels FullOutput => ReferenceEquals(_fullOutputSource, TrueSource) ? _fullOutput : null;

        /// <summary>確定段の出力を差し替えるたびに進む番号(表示が「隠した後に新しくなったか」を見る)。</summary>
        internal int FullOutputVersion { get; private set; }

        /// <summary>
        /// 拡大表示の土台(<see cref="DetailOutput"/> / <see cref="DetailSource"/>)の中身が変わり得るたびに進む番号。
        /// 拡大表示は、縮めたタイルのコピーがどの土台のものかをこれで見る(出力のバッファは使い回すので、
        /// 同じものかどうかでは見分けられない)。
        /// </summary>
        internal int DetailOutputVersion { get; private set; }
        internal int DetailSourceVersion { get; private set; }

        private void BumpDetailOutput() { unchecked { DetailOutputVersion++; } }
        private void BumpDetailSource() { unchecked { DetailSourceVersion++; } BumpDetailOutput(); }

        // フル段の出力バッファの使い回し(PreviewOutputBuffers)。置き換えられた前の出力を次のフル段で再利用する。
        private PreviewOutputBuffers _outputBuffers;

        private double _lastDirtyTime;
        // 手を止めてからフル解像度で確定するまでの待ち。ドラッグ中はこの間、プロキシだけを回して
        // 追従する(大きいテクスチャのフル段は数百 ms かかり、毎フレーム回すと取り消しの繰り返しになる)。
        private const double PreviewDebounceSeconds = 0.2;
        // ドラッグ中の追従プレビュー。_dragReq は直近の追従の入力、_dragReqStale はそれより後に
        // 操作があったか。_dragRunning は走っているジョブが追従のもの(新しい操作で取り消さない)か。
        private PreviewRequest _dragReq;
        private bool _dragReqStale = true;
        private bool _dragRunning;
        private bool IsDragPreviewRunning => _dragRunning && (_proxyJob.IsRunning || _previewJob.IsRunning);

        private Texture2D _cachedSourceTexture;
        // TrueSource と同じものを指す(どの元画素で作ったキャッシュかを見るためだけ。参照は持たない)。
        private NativePixels _cachedSrcPixels;
        // 表示寸法の変更前(参照を 1 つ持つ。縮小しないテクスチャでは原本そのもの)。
        private NativePixels _cachedRawDisplay;
        private int _cachedSrcW, _cachedSrcH;
        private int _cachedPrevW, _cachedPrevH;

        // プロキシ段の入力(ソースをプロキシ寸法へ縮小したもの)と、その表示寸法の before。ソース画素と寸法だけで
        // 決まるので、同じソースの間は使い回す(操作のたびに 4K から縮小し直さない)。ジョブは読むだけで、
        // このフィールドを触るのはメインスレッド(スケジュール時に読み、apply で確定)だけ。
        private sealed class ProxySourceCache {
            public NativePixels src;     // 縮小元のソース画素(同じものかを照合するだけ。参照は持たない)
            public int w, h, prevW, prevH;
            // 以下は参照を 1 つずつ持つ(寸法が同じなら display は proxy と同じもので、参照を 2 つ持つ)。
            public NativePixels proxy;   // プロキシ寸法(処理前)
            public NativePixels display; // proxy を表示寸法へ縮小したもの
            public NativePixels stats;   // 統計を数える色(PixelProcessor.PointSampleInto)。縮小しないソースでは null

            public void Release() {
                proxy?.Release();
                display?.Release();
                stats?.Release();
                proxy = display = stats = null;
            }
        }
        private ProxySourceCache _proxySource;

        // 縮小したコピーを差し替える(前のものの参照を返す)。
        private void SetProxySource(ProxySourceCache next) {
            _proxySource?.Release();
            _proxySource = next;
        }

        // 表示寸法の変更前のコピーを差し替える(前のものの参照を返す。渡したものの参照は引き取る)。
        private void SetCachedRawDisplay(NativePixels next) {
            _cachedRawDisplay?.Release();
            _cachedRawDisplay = next;
        }

        // 選択結果キャッシュ: 「ターゲット色など再着色のみ」を変えたプレビュー再生成で、選択フェーズ
        // (Match/FloodFill/穴埋め/境界/ブラー/マスク再適用)を再計算せず復元して高速化する。
        // 出力はフル再計算と byte 一致(ProcessPixelsArray が選択パラメータのキーで管理)。テクスチャ/
        // 寸法が変わると画素前提が崩れるので Clear する。
        private SelectionCache _selectionCache;

        // 段階的リファインのプロキシ専用選択キャッシュ。プロキシはフルと寸法が異なり、SelectionCache は
        // zoneId 単位で (W,H) 一致を見て上書きするため、フルと共有するとスラッシュする。別インスタンスに
        // 分けてプロキシの再着色のみ変更も高速化する。テクスチャ/寸法変更時は _selectionCache と同時に Clear。
        private SelectionCache _proxySelectionCache;

        /// <summary>表示中のプレビューを作った選択(右クリックの「いま塗っているゾーン」が読む)。閉じた後は null。</summary>
        internal SelectionCache Selection => _selectionCache;

        /// <summary>
        /// スポイトを構えた時点で、新しい選択(<see cref="ColorZone.UsesMaterialSelection"/>)の領域と素材の地図を背景で
        /// 作り始める(<see cref="PixelProcessor.PrefetchMaterialScene"/>)。原本(<see cref="TrueSource"/>)を読んだ後に呼ぶ。
        /// 出来た地図は塗る側の選択キャッシュが持つ。原本が替われば <see cref="InvalidateSourceCache"/> の Clear が世代を進めるので、
        /// 古い画素の地図は置かれない。塗る相手が新しい選択のゾーンのときだけ呼ぶ。原本なし・既に持つか作っている途中なら何もしない。作ったら true。
        /// </summary>
        internal bool PrefetchMaterialScene() {
            var source = TrueSource;
            return source != null && PixelProcessor.PrefetchMaterialScene(_selectionCache, source, TrueSourceW, TrueSourceH);
        }

        // ── 原本 ─────────────────────────────────────────────

        // プレビュー処理に使う原本の画素(作業解像度。SourcePixelCache)。持ち主は編集中の文書(EditingSession)で、
        // テクスチャ単位で持つ。読み直すかどうか(取り込み後の寸法が変わった)と、原本から導いた状態を捨てるのは
        // ここが決める(EnsureSource)。
        internal SourcePixelCache Sources => _host?.Editing?.Sources;
        internal NativePixels TrueSource => Sources?.Pixels;
        internal int TrueSourceW => Sources?.Width ?? 0;
        internal int TrueSourceH => Sources?.Height ?? 0;

        // 拡大表示に映す寸法(取り込み後の寸法。ゲームに出る大きさ。WorkingResolution.DisplaySize)の原本と、
        // フル段の出力をその寸法へ縮めたもの(面平均。非破壊ビルドがテクスチャを作るときと同じ縮小)。
        // 作業解像度のままでよいとき(取り込みで小さくならない・「元の解像度」の設定がオン)は _displaySized が偽で、
        // 作業解像度のものをそのまま映す(WantsDisplaySize)。
        // 寸法(_displayW/H)は原本を読んだときに決める(軽い。拡大表示の座標の土台と、拡大表示が要るかの判定に使う)。
        // 縮めた 2 本は、拡大表示が要るとき(DetailWanted)だけ作る: 確定段のジョブが一緒に縮めるか、無ければ背景のジョブで
        // 縮める(EnsureDetailBases。メインスレッドでは縮めない)。要らない間は作らず、出力は古くなったら手放し、
        // 手を止めたとき(NativeMemoryLifecycle.IdleTrimmed)に 2 本とも手放す。
        private bool _displaySized;
        private NativePixels _displaySource, _displayOutput;
        private int _displayW, _displayH;
        // 縮めた出力の使い回し(寸法が同じで、ほかに持ち主のいないものだけを渡す)。手を止めたら手放す。
        private PreviewOutputBuffers _displayBuffers;
        // 拡大表示が要るか(表示が描くたびに伝える。PreviewView.Draw)。
        private bool _detailWanted;
        // 手を止めたときの縮小(NativeMemoryLifecycle.IdleTrimmed)を購読しているか(閉じた後は届いても何もしない)。
        private bool _idleTrimHooked;

        /// <summary>
        /// 拡大表示を出している・出そうとしているか(表示が、倍率が拡大表示の閾値を超えている間 true にする)。true の間は、
        /// 拡大表示に映す寸法の原本・出力が無ければ背景で縮める。false の間は確定段で縮めず、手を止めたら手放す。
        /// </summary>
        internal bool DetailWanted {
            get => _detailWanted;
            set {
                bool stopped = _detailWanted && !value;
                _detailWanted = value;
                if (value) {
                    EnsureDetailBases();
                } else if (stopped && (_displaySource != null || _displayOutput != null)) {
                    // 拡大をやめた。手放す時期(手を止めて 10 秒)をここから数える(計算が終わったときだけ数えると、
                    // 拡大したまま手を止めて時期を過ぎた後に縮小表示へ戻したとき、次の計算まで手放さない)。
                    NativeMemoryLifecycle.RearmIdleTrim();
                }
            }
        }

        // Play を始めたときのドメインリロードの直後は、原本の読み直し(デコード)と色替えの計算し直しを、
        // ウィンドウが操作されるまで待つ(Play を始めてすぐの動作確認と重なって、エディタが止まらないように)。
        // 待つのは Play 中だけで、どこかで原本を読んだら(自動調整・AI・書き出しなど画素が要る操作)終わる。
        // 操作の検出と解除は IrocaWindow.TrackDeferredPreview。
        private bool _deferSourceLoad;

        internal bool SourceLoadDeferred => _deferSourceLoad && EditorApplication.isPlayingOrWillChangePlaymode;
        internal void DeferSourceLoad() => _deferSourceLoad = true;
        internal void EndSourceLoadDeferral() => _deferSourceLoad = false;

        // ── 拡大表示の解像度(表示だけの設定) ─────────────────────────
        // オフ(既定): 取り込み後の寸法(インポート設定の Max Size。ゲームに出る大きさ)へ縮めて映す。
        // オン: 作業解像度(色替えを計算している解像度。元の画像の辺が 8192 以下なら元の解像度)のまま映す。
        // 縮めた原本・出力を持たないので、その分メモリが減る。処理の解像度(WorkingResolution.Size)は変えないので、
        // 色替えの結果・書き出し・非破壊ビルド・自動化には効かない(0.3.0 で消えた「元の解像度で編集」と違う点)。
        // 表示の設定だが、確定段が縮めたものを作るかを決めるので、計算の側に置く。
        internal const string DetailFullResolutionPrefKey = IrocaPrefs.PreviewDetailFullResolution;
        private static bool? s_detailFullResolution;

        /// <summary>拡大表示を作業解像度のまま映すか。この PC のいろか全体の表示の設定。</summary>
        internal static bool DetailFullResolution {
            get => s_detailFullResolution ??= EditorPrefs.GetBool(DetailFullResolutionPrefKey, false);
            set {
                s_detailFullResolution = value;
                EditorPrefs.SetBool(DetailFullResolutionPrefKey, value);
            }
        }

        /// <summary>
        /// 保持しているフル段の出力を捨てる(拡大表示の切り出し元にしない)。処理したゾーンの集合が
        /// 変わったとき(ソロ表示の切り替え)に呼ぶ。次のフル段の確定までは拡大表示を作り直さない。
        /// </summary>
        internal void InvalidateFullOutput() {
            RetireFullOutput();
            _fullOutputSource = null;
        }

        // いまのフル段の出力を使い回しへ回し(持っていた参照を渡す)、_fullOutput を空にする。拡大表示のジョブが
        // 切り出し中・シーンへの反映が保持中なら、それぞれ参照を持っているので、手放されるまでは使い回されない。
        private void RetireFullOutput() {
            BumpDetailOutput();
            // 縮めた出力も古くなる。拡大表示が要る間は次の縮小に使い回し、要らなければ手放す。
            DropDisplayOutput(keepForReuse: _detailWanted);
            var old = _fullOutput;
            _fullOutput = null;
            if (old == null) {
                return;
            }
            // 塗るゾーンが無いときの出力は原本そのもの(書き込む先に使い回してはいけない)。
            if (_outputBuffers != null && !ReferenceEquals(old, _fullOutputSource)) {
                _outputBuffers.Retire(old);
            } else {
                old.Release();
            }
        }

        /// <summary>
        /// ソース画素が変わったとき（テクスチャ差し替え・エクスポートで元ファイルを上書き）に、
        /// その画素から導かれた状態を漏れなく捨てる。画素の変わらないリセットでは呼ばない（絵が一瞬消える）。
        /// ここで捨て損ねた状態は「プレビュー＝実出力」の一致を破る:
        /// 走行中ジョブは旧画素の結果を新テクスチャの表示へ apply し、保持しているフル段の出力を
        /// 残すと、拡大表示(詳細クロップ)が旧テクスチャの色替え結果を切り出して見せる。
        /// 表示が原本から導いたもの(拡大表示・見た目)は <see cref="SourceInvalidated"/> を受けて捨てる。
        /// </summary>
        internal void InvalidateSourceCache() {
            // 走行中のジョブは旧画素を処理中。世代を進めて apply ごと無効化する。
            CancelJobsAndDropPending();
            // 追従プレビューの入力とフル段の出力も旧画素のもの。使い回さない。
            InvalidateFullOutput();
            // 寸法の違うテクスチャへ移ると使えないので、置いてある出力バッファも手放す。
            _outputBuffers?.Clear();
            _displayBuffers?.Clear();
            SetDragRequest(null);
            _dragReqStale = true;
            _dragRunning = false;

            _cachedSourceTexture = null;
            _cachedSrcPixels = null;
            SetCachedRawDisplay(null);
            SetProxySource(null);
            _cachedSrcW = _cachedSrcH = 0;
            _cachedPrevW = _cachedPrevH = 0;
            DropTrueSource();

            // ソース画素が変わる = キャッシュ済み選択の前提が変わるので選択キャッシュも破棄する。
            _selectionCache?.Clear();
            _proxySelectionCache?.Clear();

            SourceInvalidated?.Invoke();
        }

        /// <summary>
        /// プレビュー処理用のソース画素(<see cref="SourcePixelCache"/>)を確保する。別のテクスチャの画素や、取り込み後の
        /// 寸法が変わる前の画素を持っていたら、そこから導いた状態ごと捨ててから読む。
        /// 成功すると <see cref="TrueSource"/> / <see cref="TrueSourceW"/> /
        /// <see cref="TrueSourceH"/> が有効になる。
        /// </summary>
        internal bool EnsureSource(Texture2D tex) {
            var sources = Sources;
            if (tex == null || sources == null) {
                return false;
            }
            var held = CheckHeldSource(tex, sources);
            if (held != SourceState.Loading) {
                return held == SourceState.Ready;
            }
            if (!sources.Load(tex)) {
                return false;
            }
            OnSourceLoaded();
            return true;
        }

        /// <summary>
        /// <see cref="EnsureSource"/> の止まらない版。描くたびに呼ぶ所(プレビューの表示・可否判定)はこちらを使う。
        /// 読み終えていなければ別スレッドで読み(<see cref="SourcePixelCache.LoadInBackground"/>)、
        /// <see cref="SourceState.Loading"/> を返す。読み終えたら再描画を求める。
        /// </summary>
        internal SourceState PollSource(Texture2D tex) {
            var sources = Sources;
            if (tex == null || sources == null) {
                return SourceState.Unavailable;
            }
            var held = CheckHeldSource(tex, sources);
            if (held != SourceState.Loading) {
                return held;
            }
            var state = sources.LoadInBackground(tex, OnSourceFileRead);
            if (state == SourceState.Ready) {
                OnSourceLoaded();
            }
            return state;
        }

        // 持っている画素で足りるか(Ready)、取れないと分かっているか(Unavailable)、読む必要があるか(Loading)。
        private SourceState CheckHeldSource(Texture2D tex, SourcePixelCache sources) {
            // 元ファイルを開けずに取り込み済みテクスチャの画素で代えていた(か、画素を取れていなかった)なら、開けるように
            // なった所で読み直す(描くたびにここを通る。確かめるのは数秒ごと)。
            if (sources.LockedFileIsOpenableNow(tex)) {
                InvalidateSourceCache();
                MarkDirty();
            } else if (sources.IsFileLocked(tex)) {
                // まだ開けない。確かめるのは描くときなので、手を止めて見ている間(描き直しが来ない間)も確かめに来られるよう、
                // 次の確かめの頃に描き直しを頼む(描くたびに頼み直すので、開けるようになるまで続く)。
                _host.RequestRepaintAfter(SourcePixelCache.LockedFileRetrySeconds);
            }
            if (sources.Texture == tex && sources.Pixels != null) {
                if (sources.BasisWidth == tex.width && sources.BasisHeight == tex.height) {
                    return SourceState.Ready;
                }
                // 取り込み設定(Max Size)が変わって、作業解像度か拡大表示の寸法が変わり得る。
                // 旧画素から導いた状態ごと捨てて読み直し、表示も作り直す。
                InvalidateSourceCache();
                MarkDirty();
            }
            // 失敗もテクスチャ単位で覚える(SourcePixelCache.IsKnownUnreadable)。
            if (sources.IsKnownUnreadable(tex)) {
                return SourceState.Unavailable;
            }
            // 別のテクスチャの画素を持ったまま読み直す(SwitchSourceTexture を通らない切り替え)ときは、古い画素を
            // 指したままのジョブ・キャッシュ・ドラッグの追従の入力も捨てる(手放した画素へ参照を足しに行かないように)。
            if (sources.Pixels != null && sources.Texture != tex) {
                InvalidateSourceCache();
            }
            return SourceState.Loading;
        }

        // 別スレッドの読み込みが終わった(メインスレッドの tick)。描かれていなくても受け取るので、読み終えた画素が
        // 受け取り手のいないまま残らない。読めなかったとき(PNG でないなど)は、次に描くときメインスレッドで読む。
        private void OnSourceFileRead() {
            var sources = Sources;
            if (sources == null) {
                return;
            }
            if (sources.TryAdoptFinished(_host.SourceTexture)) {
                OnSourceLoaded();
            }
            _host.RequestRepaint();
        }

        private void OnSourceLoaded() {
            BumpDetailSource();
            // 拡大表示に映す寸法(取り込みで小さくなり、「元の解像度」の設定がオフのときだけ)をここで決める。
            // 縮めた原本は、拡大表示が要るときに背景で作る(以前はここでメインスレッドで縮めていた。4K→2K で数十 ms)。
            ReleaseDisplayBases();
            if (WantsDisplaySize(out int dw, out int dh)) {
                SetDisplaySize(dw, dh);
            }
            _deferSourceLoad = false;
            EnsureDetailBases();
        }

        // 処理用の画素を手放し、どのテクスチャを読んだか・読めなかったかも忘れる。拡大表示に映す寸法の原本も手放す。
        // 読んでいる途中のジョブは自分の参照を持っているので、ここで返しても消えない。
        private void DropTrueSource() {
            BumpDetailSource();
            Sources?.Clear();
            ReleaseDisplayBases();
        }

        // 拡大表示を取り込み後の寸法へ縮めて映すか(取り込みで小さくなり、「元の解像度」の設定がオフ)と、その寸法。
        private bool WantsDisplaySize(out int w, out int h) {
            WorkingResolution.DisplaySize(TrueSourceW, TrueSourceH, Sources.BasisWidth, Sources.BasisHeight, out w, out h);
            return !DetailFullResolution && (w != TrueSourceW || h != TrueSourceH);
        }

        // 拡大表示を取り込み後の寸法で映すことにする(縮めた原本・出力はまだ作らない。EnsureDetailBases)。
        private void SetDisplaySize(int w, int h) {
            BumpDetailSource();
            _displaySized = true;
            _displayW = w;
            _displayH = h;
        }

        // 縮めた原本・出力を手放し、拡大表示を作業解像度のもので映す(設定をオンにした・原本を手放した)。走っている縮小は取り消す。
        private void ReleaseDisplayBases() {
            BumpDetailSource();
            _detailBasesJob.Cancel();
            _displaySource?.Release();
            _displaySource = null;
            DropDisplayOutput(keepForReuse: false);
            _displaySized = false;
            _displayW = _displayH = 0;
        }

        // 縮めた出力を外す。使い回すなら置き場へ渡し(ほかに持ち主がいる間は渡されない)、そうでなければ参照を返す。
        private void DropDisplayOutput(bool keepForReuse) {
            var old = _displayOutput;
            _displayOutput = null;
            RetireDisplay(keepForReuse ? _displayBuffers : null, old);
        }

        // もう書かない縮めた出力を、置き場があれば置き(参照を渡す)、無ければ返す。どのスレッドからでもよい。
        private static void RetireDisplay(PreviewOutputBuffers buffers, NativePixels b) {
            if (b == null) {
                return;
            }
            if (buffers != null) {
                buffers.Retire(b);
            } else {
                b.Release();
            }
        }

        /// <summary>
        /// 拡大表示が要る(<see cref="DetailWanted"/>)のに、拡大表示に映す寸法の原本・出力が無ければ、背景のジョブで縮める
        /// (届いたら <see cref="DetailBasesReady"/>)。原本を縮めるのは読み直したとき・手放した後に 1 回、出力を縮めるのは
        /// 確定段のジョブが縮めなかったとき(拡大していない間に確定した・走っている間に拡大した・設定をオフへ戻した)だけ。
        /// 縮め方は確定段のジョブと同じ(同じ入力から同じ <see cref="WorkingResolution.ResizeArea"/>)なので同じ画素になる。
        /// 何度呼んでもよい(要るものが同じジョブが走っていれば何もしない)。
        /// </summary>
        private void EnsureDetailBases() {
            var source = TrueSource;
            if (!_detailWanted || !_displaySized || source == null) {
                return;
            }
            var sourceFor = _displaySource == null ? source : null;
            // 確定段のジョブが縮めたものを持ってくるなら、今の出力からは縮めない(すぐ古くなる)。
            var full = FullOutput;
            var outputFor = _displayOutput == null && full != null && !(_previewJob.IsRunning && _fullJobBuildsDisplay)
                ? full : null;
            if (sourceFor == null && outputFor == null) {
                return;
            }
            int w = _displayW, h = _displayH, fullVersion = FullOutputVersion;
            if (_detailBasesJob.IsRunning && ReferenceEquals(_detailBasesJobSource, sourceFor)
                && ReferenceEquals(_detailBasesJobOutput, outputFor) && _detailBasesJobFullVersion == fullVersion
                && _detailBasesJobW == w && _detailBasesJobH == h) {
                return;
            }
            _detailBasesJobSource = sourceFor;
            _detailBasesJobOutput = outputFor;
            _detailBasesJobFullVersion = fullVersion;
            _detailBasesJobW = w;
            _detailBasesJobH = h;

            // 読む間の参照を足し、後始末で返す。縮めた出力の置き場は、寸法が同じで誰も読んでいないものだけを渡す。
            var buffers = _displayBuffers;
            var src = sourceFor?.AddRef();
            var fullForTask = outputFor?.AddRef();
            var reused = outputFor != null ? buffers?.Take(w, h) : null;
            bool workStarted = false;
            _detailBasesJob.Schedule(
                work: token => {
                    workStarted = true;
                    NativePixels shrunkSource = null, shrunkOutput = reused;
                    bool handedOff = false;
                    try {
                        if (src != null) {
                            shrunkSource = NativePixels.Allocate(w, h);
                            WorkingResolution.ResizeArea(src.Ptr, src.Width, src.Height, w, h, shrunkSource.Ptr);
                            token.ThrowIfCancellationRequested();
                        }
                        if (fullForTask != null) {
                            shrunkOutput ??= NativePixels.Allocate(w, h);
                            WorkingResolution.ResizeArea(fullForTask.Ptr, fullForTask.Width, fullForTask.Height, w, h,
                                shrunkOutput.Ptr);
                        }
                        handedOff = true;
                        return new DetailBasesResult { source = shrunkSource, output = shrunkOutput };
                    } finally {
                        if (!handedOff) {
                            shrunkSource?.Release();
                            RetireDisplay(buffers, shrunkOutput);
                        }
                    }
                },
                apply: result => AdoptDetailBases(result, sourceFor, outputFor, w, h, fullVersion),
                cleanup: () => {
                    src?.Release();
                    fullForTask?.Release();
                    // 取り消されて計算しなかったときは、取り出した置き場のものを戻す。
                    if (!workStarted) {
                        RetireDisplay(buffers, reused);
                    }
                },
                discard: result => {
                    result.source?.Release();
                    RetireDisplay(buffers, result.output);
                });
        }

        // 縮めた原本・出力を受け取る。縮めている間に原本・確定段の出力・寸法が変わっていたら、そのものは使わない
        // (古い結果を新しい状態に当てない)。まだ足りないものがあれば頼み直す。
        private void AdoptDetailBases(DetailBasesResult result, NativePixels sourceFor, NativePixels outputFor,
            int w, int h, int fullVersion) {
            bool sameSize = _displaySized && _displayW == w && _displayH == h;
            bool adopted = false;
            if (result.source != null && sameSize && _displaySource == null && ReferenceEquals(TrueSource, sourceFor)) {
                _displaySource = result.source;
                result.source = null;
                BumpDetailSource();
                adopted = true;
            }
            if (result.output != null && sameSize && _displayOutput == null && FullOutputVersion == fullVersion
                && ReferenceEquals(_fullOutput, outputFor) && ReferenceEquals(_fullOutputSource, TrueSource)) {
                _displayOutput = result.output;
                result.output = null;
                BumpDetailOutput();
                adopted = true;
            }
            result.source?.Release();
            RetireDisplay(_detailWanted ? _displayBuffers : null, result.output);
            if (adopted) {
                DetailBasesReady?.Invoke();
                _host.RequestRepaint();
            }
            EnsureDetailBases();
        }

        // 手を止めて作業配列を返した(タイマーのスレッド)。拡大表示の土台を手放すのはメインスレッドで。
        private void OnIdleTrimmed() => PreviewJobMainThread.Post(TrimDetailBases);

        // 拡大表示していなければ、縮めた原本・出力を手放す(4K→2K で 16MB ずつ、8K→4K で 64MB ずつ)。拡大したら
        // 背景で作り直す(EnsureDetailBases)。閉じた後に届いたものは何もしない。
        private void TrimDetailBases() {
            if (!_idleTrimHooked || _detailWanted || (_displaySource == null && _displayOutput == null)) {
                return;
            }
            BumpDetailSource();
            _detailBasesJob.Cancel();
            _displaySource?.Release();
            _displaySource = null;
            DropDisplayOutput(keepForReuse: false);
        }

        /// <summary>
        /// 拡大表示の土台を「元の解像度」の設定(<see cref="DetailFullResolution"/>)に合わせる。合っていれば何もしない
        /// (設定はこの PC のいろか全体のもので、どのウィンドウも次に描くときに合わせる)。土台を替えたら true
        /// (表示は今の拡大表示を捨てて作り直す)。色替えの結果には効かない(表示の寸法だけ)。オフへ戻したときの縮めた
        /// 原本・出力は、拡大表示が要れば背景で縮める(色替えはやり直さない)。
        /// </summary>
        internal bool SyncDetailResolution() {
            if (TrueSource == null) {
                return false;
            }
            bool want = WantsDisplaySize(out int dw, out int dh);
            if (want == _displaySized) {
                return false;
            }
            if (want) {
                SetDisplaySize(dw, dh);
                EnsureDetailBases();
            } else {
                ReleaseDisplayBases();
            }
            return true;
        }

        // 拡大表示(詳細クロップ)の座標の土台。取り込み後の寸法で映すときはその寸法の原本(まだ縮めていなければ null)、
        // そうでなければ作業解像度の原本。
        internal NativePixels DetailSource => _displaySized ? _displaySource : TrueSource;
        internal int DetailW => _displaySized ? _displayW : TrueSourceW;
        internal int DetailH => _displaySized ? _displayH : TrueSourceH;

        // 拡大表示の切り出し元(いまの原本で作ったフル段の出力。DetailSource と同じ寸法)。まだ無ければ null。
        internal NativePixels DetailOutput {
            get {
                if (!ReferenceEquals(_fullOutputSource, TrueSource)) {
                    return null;
                }
                return _displaySized ? _displayOutput : _fullOutput;
            }
        }

        /// <summary>
        /// いま持っている処理用の画素(作業解像度)の寸法。まだ読んでいない・読めなかったときは false。
        /// 書き出しが、終わった後に作業配列を手放すか(寸法が違うときだけ)を決めるのに使う。
        /// </summary>
        internal bool TryGetWorkingSize(out int w, out int h) {
            w = TrueSourceW;
            h = TrueSourceH;
            return TrueSource != null && w > 0 && h > 0;
        }

        /// <summary>直近に確保した処理用の画素が、元ファイルをデコードしたものか(取り込み済みテクスチャではなく)。</summary>
        internal bool TrueSourceFromFile => TrueSource != null && Sources.FromFile;

        /// <summary>
        /// <paramref name="tex"/> の元ファイルを開けずにいるか(ほかのアプリがつかんでいるなど。<see cref="SourcePixelCache.IsFileLocked"/>)。
        /// その間は、取り込み済みテクスチャ(縮小・圧縮済み)の画素で代えているか、画素を取れていない。ウィンドウが案内を出す。
        /// </summary>
        internal bool SourceFileLocked(Texture2D tex) {
            var sources = Sources;
            return tex != null && sources != null && sources.IsFileLocked(tex);
        }

        /// <summary>
        /// 開けなかった元ファイルをいま確かめ直す(案内の「再読み込み」)。開ければ、持っている画素とそこから導いた状態を捨てて
        /// 読み直させ、true。まだ開けなければ false(数秒ごとの確認は続く)。
        /// </summary>
        internal bool RetryLockedSource(Texture2D tex) {
            var sources = Sources;
            if (tex == null || sources == null) {
                return false;
            }
            sources.RetryLockedFileSoon();
            if (!sources.LockedFileIsOpenableNow(tex)) {
                return false;
            }
            InvalidateSourceCache();
            MarkDirty();
            return true;
        }

        /// <summary>
        /// このテクスチャから処理用の画素を取れるか（原本ファイルのデコード、または
        /// インポート済みテクスチャの GetPixels32）。UI の可否判定が「Read/Write が
        /// 有効か」だけを見ていると、PNG/JPG のように原本を直接読める場合でも
        /// 不要にインポート設定の変更を要求してしまうため、実際に取れるかで判定する。
        /// 成否はテクスチャ単位でキャッシュする。
        /// Play 中のリロード直後で原本の読み直しを待っている間(<see cref="SourceLoadDeferred"/>)は、読まずに
        /// 取れるものとして答える(UI の可否判定のために読むと、待たせている意味が無くなる)。
        /// </summary>
        /// 別スレッドで読んでいる間も、取れるものとして答える(読めなかったら読み終えた後の再描画で答えが変わる)。
        internal bool CanProvideSourcePixels(Texture2D tex) =>
            tex != null && (SourceLoadDeferred || PollSource(tex) != SourceState.Unavailable);

        /// <summary>
        /// 自動調整など他ビューが、プレビューと同一の true source 画素(作業解像度)で解析する
        /// ための読み取り専用アクセサ。返すのは内部キャッシュの共有インスタンス(参照は足さない)なので、
        /// 呼び出し側は書き換えないこと。メインスレッドの外や後で読むなら、呼び出し側が
        /// <see cref="NativePixels.AddRef"/> して持ち、読み終えたら Release すること(テクスチャの切り替え・
        /// ウィンドウを閉じたときに、ここが持つ参照は手放される)。
        /// 取得不能（元ファイル読込失敗 かつ 非 Readable）なら false。
        /// </summary>
        internal bool TryGetTrueSourcePixels(Texture2D tex, out NativePixels pixels, out int w, out int h) {
            if (EnsureSource(tex)) {
                pixels = TrueSource;
                w = TrueSourceW;
                h = TrueSourceH;
                return true;
            }
            pixels = null;
            w = h = 0;
            return false;
        }

        /// <summary>
        /// 埋め込みキャッシュのキー(式は <see cref="AiSuggestBroker.SourceKey"/>。自動化と同じ)。
        /// 自動調整の証拠要求も AI 提案と同じキーで SetSource するために使う(別キーだとソース切替扱いになり埋め込みを捨てる)。
        /// </summary>
        internal string SourceCacheKey() => AiSuggestBroker.SourceKey(Sources?.Texture, TrueSourceW, TrueSourceH);

        // ── 寿命 ─────────────────────────────────────────────

        // 閉じるときに、取り消した原本の読み込みが抜けるのを待つ上限。デコードは行ごとに止まるので普通は数 ms で、
        // 待つのが長くなるのは、8K より大きい画像を縮めている途中で取り消したときだけ。
        private const int CancelledLoadWaitMilliseconds = 1000;

        public void Dispose() {
            Suspend();
            _proxyJob.Dispose();
            _candidateJob.Dispose();
            _previewJob.Dispose();
            _detailBasesJob.Dispose();
        }

        /// <summary>
        /// ジョブを止め、プレビューの原本・確定段の出力・使い回しのバッファ(Mono のヒープの外。4K で 1 本 64MB)・
        /// 選択キャッシュを手放す。閉じる・リロードの前に呼ばれるので、ここで返せば OS へ戻る。この後は使わない
        /// (開き直したら作り直す)。
        /// </summary>
        internal void Suspend() {
            InvalidateSourceCache();
            // 読みかけの原本は取り消した。抜けるのを待てば、ここを出るときには OS へ戻っている(リロードの前にも効く)。
            Sources?.WaitForCancelledLoads(CancelledLoadWaitMilliseconds);
            // 止めたジョブが後から返してくる出力も、置かずにすぐ手放す。
            _outputBuffers?.Close();
            _outputBuffers = null;
            _displayBuffers?.Close();
            _displayBuffers = null;
            NativeMemoryLifecycle.IdleTrimmed -= OnIdleTrimmed;
            _idleTrimHooked = false;
            // 選択キャッシュ(ゾーンごとに畳んだ選択。最悪は 4K で 64MB・8K で 256MB 余り)はネイティブメモリなので、閉じる・リロードの前に
            // ここで解放すれば OS へ戻る。取り消した計算が後から Store しても残らない(Dispose 済みは保存しない)。
            _selectionCache?.Dispose();
            _selectionCache = null;
            _proxySelectionCache?.Dispose();
            _proxySelectionCache = null;
            _lastDirtyTime = 0;
        }

        /// <summary>
        /// 2 つのジョブ(追従・確定)を止め、まだ表示へ渡していない結果を捨てる。
        /// ソースの差し替え(<see cref="InvalidateSourceCache"/>)と停止(<see cref="Suspend"/>)の共通部分。
        /// </summary>
        private void CancelJobsAndDropPending() {
            GenerationFailed = false;
            _proxyJob.Cancel();
            _previewJob.Cancel();
            DropCandidates();
            _detailBasesJob.Cancel();
            SetPending(default);
        }

        // 表示へ渡す結果を差し替える(まだ受け取られていない前の結果は捨てて参照を返す)。
        private void SetPending(PreviewFrame next) {
            _pending.Release();
            _pending = next;
        }

        // ── 再生成の状態機械 ─────────────────────────────────────

        /// <summary>
        /// プレビュー再生成の状態機械。作り直しの要求を受けて打刻し、ドラッグ中はプロキシだけで追従、
        /// 手を止めて PreviewDebounceSeconds 経つか離したらフル段で確定する。
        /// 表示が毎フレーム(描画のたびに)呼ぶ。<paramref name="pointerHeld"/> はマウスのボタンを押したまま
        /// (スライダーのドラッグ中など。IrocaWindow.PointerHeld)か。
        /// </summary>
        internal void Tick(bool pointerHeld) {
            if (_dirty) {
                _lastDirtyTime = EditorApplication.timeSinceStartup;
                _dragReqStale = true;
                // プロキシ・フル両段をキャンセル。プロキシ進行中の再ダーティでは、プロキシの
                // キャンセル(世代を進める)で apply が抑止されフルが起動しない。
                // ただしドラッグ中の追従プレビューは取り消さない。ドラッグ中は値がほぼ毎フレーム
                // 変わるので、取り消すと一度も画面に出ない。終わってから最新の値で回し直す。
                if (!IsDragPreviewRunning) {
                    _proxyJob.Cancel();
                    _previewJob.Cancel();
                }
                DropCandidates();
                _host.RequestRepaint();
                _dirty = false;
            } else if (!_proxyJob.IsRunning && !_previewJob.IsRunning &&
                       _lastDirtyTime > 0 &&
                       (!pointerHeld ||
                        (EditorApplication.timeSinceStartup - _lastDirtyTime)
                            >= PreviewDebounceSeconds)) {
                _lastDirtyTime = 0;
                // 最後の追従プレビュー以降に操作が無ければ、その入力のままフル段だけで確定する
                // (同じ入力のプロキシをやり直すと、確定がその分遅れるだけ)。
                if (_dragReq != null && !_dragReqStale) {
                    FinishDragPreview();
                } else {
                    GeneratePreviewAsync(dragOnly: false);
                }
            } else if (!_proxyJob.IsRunning && !_previewJob.IsRunning &&
                       _lastDirtyTime > 0 && _dragReqStale) {
                // ドラッグ中(手を止めて PreviewDebounceSeconds 経つまで): プロキシだけを回して
                // 絵を操作に追従させる。フル段は手を止めるか離してから。
                GeneratePreviewAsync(dragOnly: true);
            } else if (_proxyJob.IsRunning || _previewJob.IsRunning) {
                // 計算の終わり(apply)は RequestRepaint で知らせるので、走っている間は毎フレーム描き直さない。
                // 結果を当てずに終わる経路(計算の例外)の「生成中」の表示が残らないよう、間をあけて見に来るだけにする。
                _host.RequestRepaintAfter(BackgroundPollSeconds);
            } else if (_lastDirtyTime > 0) {
                // ボタンを押したまま手を止めている: 待ちが明ける時刻に描き直して確定段を始める
                // (離したときは、その入力の描き直しで上の分岐へ入る)。
                double waited = EditorApplication.timeSinceStartup - _lastDirtyTime;
                _host.RequestRepaintAfter(PreviewDebounceSeconds - waited);
            }
        }

        /// <summary>
        /// 計算が走っている間に見に来る間隔。計算の終わりは apply が描き直しを頼むので、これは結果を当てずに
        /// 終わった計算(例外)の表示を戻すための保険。
        /// </summary>
        internal const double BackgroundPollSeconds = 0.25;

        /// <summary>
        /// 表示へまだ渡していない結果を取り出す(無ければ false)。表示はこれをテクスチャへ上げ、上げ終えたら
        /// <see cref="NoteShown"/> を呼ぶ。
        /// </summary>
        internal bool TakePendingFrame(out PreviewFrame frame) {
            frame = _pending;
            _pending = default;
            if (frame.Processed != null && frame.Raw != null) {
                return true;
            }
            frame.Release();
            return false;
        }

        /// <summary>
        /// 直近の再生成の結果が画面に出た(<see cref="TakePendingFrame"/> の結果を上げ終えた)。それより後の操作は、
        /// まだ画面に出ていない操作として体感速度の計測へ持ち越す。
        /// </summary>
        internal void NoteShown() => InputClock.NoteShown();

        // dragOnly: ドラッグ中の追従。プロキシ段だけを回し(縮小しないテクスチャはフル段がそのまま
        // 軽いのでフル段)、入力を _dragReq に記録する。確定は FinishDragPreview が同じ入力で行う。
        // internal は WindowOutputParityTests が OnGUI を回さずに作り直すため。
        internal void GeneratePreviewAsync(bool dragOnly = false) {
            long prepStart = PreviewLatencyCycle.Now;
            var sourceTexture = _host.SourceTexture;
            if (sourceTexture == null || !EnsureSource(sourceTexture)) {
                return;
            }

            int srcW = TrueSourceW;
            int srcH = TrueSourceH;

            // 表示寸法の丸めは ComputeFitSize が単一の正(ハーネスのプレビュー段検証と共有)。
            PixelProcessor.ComputeFitSize(srcW, srcH, IrocaConsts.Preview.MaxSize,
                out int prevW, out int prevH, out float scale);

            NativePixels srcPixels;
            // rawDisplay: 既に確定しているもの(キャッシュヒット or scale>=1 で原本そのもの)は非 null(参照はキャッシュが持つ)。
            // キャッシュミス かつ scale<1 のときのみ null にし、ジョブ側で BoxDownsample してから
            // apply でキャッシュへ確定する(メインスレッドのダウンサンプルヒッチを回避)。
            NativePixels rawDisplay;
            if (_cachedSourceTexture == sourceTexture &&
                _cachedSrcPixels != null &&
                ReferenceEquals(_cachedSrcPixels, TrueSource) &&
                _cachedSrcW == srcW && _cachedSrcH == srcH &&
                _cachedPrevW == prevW && _cachedPrevH == prevH) {
                // 同じ原本。縮めたコピー(scale<1)がまだ無い(前のジョブが apply の前に次の操作で古くなった)ときは null のまま
                // 渡し、ジョブが作って apply で確定する。選択キャッシュは原本が同じなので捨てない(以前は「コピーがある」も
                // 一致の条件に入っていて、縮める段のテクスチャではコピーが確定するまで、操作のたびに選択を捨てていた)。
                srcPixels = _cachedSrcPixels;
                rawDisplay = _cachedRawDisplay;
            } else {
                srcPixels = TrueSource;
                // scale>=1 は縮小不要で raw は原本そのもの(写さない。参照をキャッシュが持つ)。
                // scale<1 はジョブ側で生成するため null。
                SetCachedRawDisplay(scale < 1f ? null : srcPixels.AddRef());
                rawDisplay = _cachedRawDisplay;

                // テクスチャ/寸法が変わった = キャッシュ済み選択(strength)の前提画素が変わる。
                // 選択キャッシュはキーに画素内容を含まないので、ここで必ず破棄する(寸法不一致は
                // TryGet で自動ミスするが、同寸法の別テクスチャを取り違えないよう明示的に Clear)。
                _selectionCache?.Clear();
                _proxySelectionCache?.Clear();

                _cachedSourceTexture = sourceTexture;
                _cachedSrcPixels = srcPixels;    // _cachedRawDisplay は scale<1 のときは一旦 null、apply で確定
                _cachedSrcW = srcW;
                _cachedSrcH = srcH;
                _cachedPrevW = prevW;
                _cachedPrevH = prevH;
            }

            unchecked { _generationStamp++; }
            var editing = _host.Editing;
            var maskSnap = editing.Masks.ToSnapshot();

            var session = editing.State;
            // 削除されたゾーンの選択キャッシュ(4K で 67MB/ゾーン)が恒久残留しないよう、セッションに
            // 現存するゾーン id 以外のエントリを毎回刈る(無効ゾーンは残す=再有効化で再計算を避ける)。
            var liveZoneIds = new HashSet<string>();
            foreach (ColorZone zone in session.zones) {
                liveZoneIds.Add(zone.id);
            }
            // 自動調整の入力(証拠マスク)も同じ集合で刈る。
            _host.RetainZoneInputs(liveZoneIds);
            _selectionCache?.RetainOnly(liveZoneIds);
            _proxySelectionCache?.RetainOnly(liveZoneIds);
            // リストの並び順が優先度。先頭(上)ほど優先で先に処理し、重なりを占有する。
            // ソロ表示中はそのゾーンだけを処理する（★表示専用★。エクスポートは
            // 常に有効ゾーン全部を適用し、ExportView がソロ中である旨を注意表示する）。
            var input = RecolorInput.FromEditing(session, maskSnap, _host.SoloZone);

            // Debug capture: Code.Debug/ asmdef があり、かつ DebugView でトグル ON のときだけ
            // Factory が非 null インスタンスを返す。それ以外は null で、本体は何もキャプチャしない。
            IDebugCapture debugCap = DebugCaptureHooks.Factory?.Invoke();

            // 体感速度の計測(値・分岐は変えない)。起点はこの再生成が反映する最後の操作。
            var latency = new PreviewLatencyCycle { PrepStart = prepStart, SourceW = srcW, SourceH = srcH };
            InputClock.Snapshot(latency);

            // 入力スナップショットを 1 回だけ構築し、プロキシ(概要)とフル(確定)の両段へ渡す。
            // 両段が同一入力を処理することを保証する(プロキシとフルで選択がズレないように)。
            var req = new PreviewRequest {
                source = sourceTexture,
                srcW = srcW,
                srcH = srcH,
                srcPixels = srcPixels,
                rawDisplay = rawDisplay,
                scale = scale,
                prevW = prevW,
                prevH = prevH,
                maskSnap = input.Masks,
                zonesSnapshot = input.Zones,
                settings = input.Settings,
                debugCap = debugCap,
                latency = latency,
            };

            // 段階的リファイン: ソースが縮小される(scale<1)ときだけ、まず低解像度プロキシで概要を
            // 即表示し、続けてフル解像度で確定する。scale>=1(ソースが既に小さい)ではプロキシの利得が
            // 無いので従来どおりフルのみ走らせる。
            // SkipProxyOnce 経由(AI 提案コミット等)はプロキシを飛ばし、確定表示を保った
            // ままフルで差し替える(プロキシへ一瞬戻る「ちらつき」の防止)。
            latency.PrepEnd = PreviewLatencyCycle.Now;
            _dragRunning = dragOnly;
            if (dragOnly) {
                // _skipProxyOnce はここでは消費しない(確定側で消える)。
                SetDragRequest(req);
                _dragReqStale = false;
                if (scale < 1f) {
                    ScheduleProxyPreview(req, chainFull: false);
                } else {
                    ScheduleFullPreview(req);
                }
                return;
            }
            SetDragRequest(null);
            bool skipProxy = _skipProxyOnce;
            _skipProxyOnce = false;
            if (scale < 1f && !skipProxy) {
                ScheduleProxyPreview(req, chainFull: true);
            } else {
                ScheduleFullPreview(req);
            }
            req.ReleaseMasks();   // ジョブは予約するときに参照を足している
        }

        // 追従の入力を差し替える。入力が持つマスクの参照は、_dragReq から外すときに返す(持ったままだと編集側が毎回写す)。
        private void SetDragRequest(PreviewRequest req) {
            if (!ReferenceEquals(_dragReq, req)) {
                _dragReq?.ReleaseMasks();
            }
            _dragReq = req;
        }

        /// <summary>
        /// ドラッグの追従を確定する。最後の追従と同じ入力(スナップショット)でフル段だけを走らせるので、
        /// 体感の計測も同じ周期のまま続く(初回表示 = 追従のプロキシ、確定 = このフル段)。
        /// 呼び出し側は、その追従より後に操作が無いことを確かめてから呼ぶ。
        /// </summary>
        private void FinishDragPreview() {
            var req = _dragReq;
            _dragReq = null;
            _dragRunning = false;
            _skipProxyOnce = false;
            // 縮小しないテクスチャは、追従のときにフル段まで済んでいる。
            if (req == null) {
                return;
            }
            if (req.latency.Full.Scheduled == 0) {
                ScheduleFullPreview(req);
            }
            req.ReleaseMasks();
        }

        /// <summary>
        /// 概要段の画像を表示の寸法へ縮める率。長い辺で求める(細長いと短い辺は丸めで同じ値になり、4×1024 では比 1.0 で
        /// 下の一部だけが映って絵が崩れた)。
        /// </summary>
        internal static float ProxyToDisplayScale(int proxyW, int proxyH, int prevW, int prevH)
            => proxyW >= proxyH ? prevW / (float)proxyW : prevH / (float)proxyH;

        // 段階的リファインの入力スナップショット。GeneratePreviewAsync が 1 回構築し、プロキシ段と
        // フル段が同一の値を処理する。フィールドはバックグラウンドジョブからの読み取り専用(不変)。
        private sealed class PreviewRequest {
            public Texture2D source;           // 結果をシーンのアバターへ渡すときの宛先(LivePreview)
            public int srcW, srcH;
            // 原本(参照は持たない。ジョブを予約するときに足し、ジョブの後始末で返す)。
            public NativePixels srcPixels;
            // 表示寸法の変更前(参照は持たない。キャッシュが持つ。ジョブは予約するときに足す)。null=ジョブ側で BoxDownsample して確定
            public NativePixels rawDisplay;
            public float scale;
            public int prevW, prevH;
            // マスク。入力が参照を 1 つ持ち(ReleaseMasks で返す)、ジョブは予約するときに足して後始末で返す。
            public MaskSnapshot maskSnap;
            private bool _masksReleased;
            public void ReleaseMasks() {
                if (_masksReleased) {
                    return;
                }
                _masksReleased = true;
                maskSnap?.Release();
            }
            public List<ColorZone> zonesSnapshot;
            public RecolorSettings settings;
            public IDebugCapture debugCap;
            public PreviewLatencyCycle latency;
        }

        // 段階的リファイン第1段。ソースを ProxyMaxSize へ縮小してから処理し、概要を即表示する。
        // chainFull なら完了 apply でフル段(ScheduleFullPreview)を同一スナップショットでスケジュールする(直列)。
        // ドラッグ中の追従(chainFull=false)はプロキシで止め、確定は FinishDragPreview に任せる。
        // 出力は保持しない(詳細プレビューの切り出し元はフル段の出力だけ)。
        private void ScheduleProxyPreview(PreviewRequest req, bool chainFull) {
            // プロキシ寸法の丸めは ComputeFitSize が単一の正(ハーネスのプレビュー段検証と共有)。
            PixelProcessor.ComputeFitSize(req.srcW, req.srcH, IrocaConsts.Preview.ProxyMaxSize,
                out int proxyW, out int proxyH, out float proxyScale);
            var proxySelCache = _proxySelectionCache;
            var marks = req.latency.Proxy;
            marks.Scheduled = PreviewLatencyCycle.Now;
            // 同じソース・同じ寸法で縮小済みなら使い回す(ジョブは読むだけ)。
            var cached = _proxySource;
            if (cached != null && !(ReferenceEquals(cached.src, req.srcPixels) && cached.w == proxyW
                    && cached.h == proxyH && cached.prevW == req.prevW && cached.prevH == req.prevH)) {
                cached = null;
            }

            var jobMasks = req.maskSnap?.AddRef();
            // 新しい選択で、元の解像度の領域・素材の地図が既にあるときは、選択を元の解像度で決めて縮小の画素へ写す(確定との食い違いを
            // 避ける。ProxyFromFull)。地図が無い最初の 1 回は今の縮小の経路で出す(地図を作る間、操作を止めない)。確定の処理と同じ
            // _selectionCache を使う(地図と選択を確定が使い回せる。キャッシュは lock で守られ、地図は参照を数える)。
            // 原本の参照はジョブが返るまで持つ(元の解像度の画素を読むので、縮小したコピーがあっても要る)。
            var fullSrc = PixelProcessor.TryCreateProxyFromFull(req.srcPixels.Ptr, req.srcW, req.srcH, in req.settings,
                jobMasks, _selectionCache, req.zonesSnapshot);
            // 縮小したコピーが無いか元の解像度で選ぶときだけ、ジョブが原本を読む。読む間の参照を足し、後始末で返す。
            var src = cached == null || fullSrc != null ? req.srcPixels.AddRef() : null;
            // 確定段へ続くときは、計算が終わったらマスクの参照を続き(メインスレッドの apply か discard)へ引き渡す。
            // 後始末(cleanup)は計算スレッドで apply より先に走るので、そこで返すと確定段が足す参照が無くなる。
            bool masksHandedOver = false;
            var cachedProxy = cached?.proxy.AddRef();
            var cachedDisplay = cached?.display.AddRef();
            var cachedStats = cached?.stats?.AddRef();
            _proxyJob.Schedule(
                work: token => {
                    marks.WorkStart = PreviewLatencyCycle.Now;
                    NativePixels proxyRaw = null, proxyPixels = null, processedDisplay = null, rawForJob = null, stats = null;
                    bool handedOff = false;
                    try {
                        // ソースをプロキシ解像度へ縮小してから処理する(全フェーズが画素数に比例して軽くなる)。
                        // raw(比較/差分表示の before)は processed と同じリサンプル鎖を通す。
                        // src→表示 の 1 段縮小と src→proxy→表示 の 2 段縮小では箱平均の境界が
                        // 揃わず、再着色していない画素まで差分閾値を超えて誤点灯するため
                        // (実テクスチャで表示画素の ~17%)。処理前のプロキシを残しておいて同じ鎖へ流す。
                        // 残したもの(proxyRaw)はソースと寸法だけで決まるので、前の回のものがあればそれを使う。
                        // 処理はその場で書き換えるので、その写しに対して行う。
                        if (cachedProxy != null) {
                            proxyRaw = cachedProxy.AddRef();
                        } else {
                            proxyRaw = NativePixels.Allocate(proxyW, proxyH);
                            PixelProcessor.BoxDownsampleInto(src.Ptr, req.srcW, req.srcH,
                                proxyRaw.Ptr, proxyW, proxyH, proxyScale);
                        }
                        // 基準色などの統計は、平均していない色で数える(平均した色で数えると、確定より淡く塗られる)。
                        if (cachedStats != null) {
                            stats = cachedStats.AddRef();
                        } else if (cachedProxy == null && proxyScale < 1f) {
                            stats = NativePixels.Allocate(proxyW, proxyH);
                            PixelProcessor.PointSampleInto(src.Ptr, req.srcW, req.srcH, stats.Ptr, proxyW, proxyH, proxyScale);
                        }
                        proxyPixels = NativePixels.Allocate(proxyW, proxyH);
                        proxyPixels.CopyFrom(proxyRaw);
                        marks.CoreStart = PreviewLatencyCycle.Now;
                        // 残しておいた proxyRaw は処理前と同じ中身なので、Core の入力スナップショットにも使う(複製しない)。
                        PixelProcessor.ProcessPixelsNative(proxyPixels.Ptr, proxyW, proxyH, jobMasks, req.zonesSnapshot,
                            req.settings, token,
                            debug: null, selectionCache: proxySelCache,
                            sourcePixels: proxyRaw.Ptr, proxyFrom: fullSrc,
                            statsPixels: stats != null ? stats.Ptr : null);
                        marks.CoreEnd = PreviewLatencyCycle.Now;
                        marks.CoreReport = DebugCaptureHooks.TakeThreadPerfReport();

                        // 表示寸法へ。ProxyMaxSize==MaxSize なら proxy==表示で再縮小なし(最頻ケース)。
                        bool needsResample = proxyW != req.prevW || proxyH != req.prevH;
                        float toDisplay = ProxyToDisplayScale(proxyW, proxyH, req.prevW, req.prevH);
                        if (needsResample) {
                            processedDisplay = NativePixels.Allocate(req.prevW, req.prevH);
                            PixelProcessor.BoxDownsampleInto(proxyPixels.Ptr, proxyW, proxyH,
                                processedDisplay.Ptr, req.prevW, req.prevH, toDisplay);
                        } else {
                            processedDisplay = proxyPixels.AddRef();
                        }
                        if (cachedDisplay != null) {
                            rawForJob = cachedDisplay.AddRef();
                        } else if (needsResample) {
                            rawForJob = NativePixels.Allocate(req.prevW, req.prevH);
                            PixelProcessor.BoxDownsampleInto(proxyRaw.Ptr, proxyW, proxyH,
                                rawForJob.Ptr, req.prevW, req.prevH, toDisplay);
                        } else {
                            rawForJob = proxyRaw.AddRef();
                        }
                        marks.WorkEnd = PreviewLatencyCycle.Now;
                        handedOff = true;
                        masksHandedOver = chainFull;
                        return new ProxyResult { processed = processedDisplay, raw = rawForJob, proxy = proxyRaw, stats = stats };
                    } finally {
                        // 処理の写しは結果に渡した分(参照を足した分)を除いて返す。取り消し・例外で結果を渡さなかったときは全部返す。
                        proxyPixels?.Release();
                        if (!handedOff) {
                            proxyRaw?.Release();
                            stats?.Release();
                            processedDisplay?.Release();
                            rawForJob?.Release();
                        }
                    }
                },
                apply: result => {
                    marks.Applied = PreviewLatencyCycle.Now;
                    // 縮小したコピーを確定する(ソースが替わっていなければ。表示側も before を読むだけ)。
                    if (cached == null && ReferenceEquals(req.srcPixels, _cachedSrcPixels)) {
                        SetProxySource(new ProxySourceCache {
                            src = req.srcPixels,
                            w = proxyW,
                            h = proxyH,
                            prevW = req.prevW,
                            prevH = req.prevH,
                            proxy = result.proxy.AddRef(),
                            display = result.raw.AddRef(),
                            stats = result.stats?.AddRef(),
                        });
                    }
                    result.proxy.Release();
                    result.stats?.Release();
                    // 表示寸法の 2 枚の参照は、表示へ渡すフレームが引き取る。
                    SetPending(new PreviewFrame {
                        Processed = result.processed,
                        Raw = result.raw,
                        Width = req.prevW,
                        Height = req.prevH,
                        IsFinal = false,
                        IsDrag = !chainFull,
                        Latency = req.latency,
                        Stage = marks,
                    });
                    // プロキシは近似。フル解像度出力の保持(詳細プレビューの切り出し元)・raw キャッシュ確定・
                    // debug 公開はフル段に委ねる(詳細プレビューの正確さを崩さず、二重管理を避ける)。
                    // シーンのアバターに概要を映すのはドラッグ中の追従だけ(手を止めるとフル段が置き換える)。
                    // 続けてフル段が来るとき(ブラシのストローク・Ctrl+Z などの 1 回きりの操作)は映さない:
                    // 概要は表示解像度なので、アバターのテクスチャ寸法へ引き伸ばすとフル段が届くまでの
                    // 一瞬だけ粗く崩れて見える。アバターは前の確定表示のまま、フル段で一度に差し替える。
                    // (映している間は LivePreview が自分の参照を持つ)
                    if (!chainFull) {
                        LivePreview.Push(req.source, result.processed, TrueSourceFromFile);
                    }
                    _host.RequestRepaint();
                    marks.ApplyEnd = PreviewLatencyCycle.Now;
                    // 続けてフル解像度で確定(同一スナップショット)。
                    if (chainFull) {
                        ScheduleFullPreview(req);
                    }
                    if (masksHandedOver) {
                        jobMasks?.Release();
                    }
                },
                onError: NoteGenerationFailed,
                cleanup: () => {
                    src?.Release();
                    cachedProxy?.Release();
                    cachedDisplay?.Release();
                    cachedStats?.Release();
                    if (!masksHandedOver) {
                        jobMasks?.Release();
                    }
                },
                discard: result => {
                    result.Release();
                    if (masksHandedOver) {
                        jobMasks?.Release();
                    }
                });
        }

        // 段階的リファイン第2段(=従来のフル解像度処理)。フル解像度で処理→表示解像度へ縮小し、
        // プロキシ表示を確定結果へ差し替える。フル解像度の出力を保持し、詳細プレビューはそこから切り出す。
        // この経路はフル解像度処理そのままなので出力は段階的リファイン導入前とバイト不変。
        private void ScheduleFullPreview(PreviewRequest req) {
            var selCache = _selectionCache;
            var marks = req.latency.Full;
            marks.Scheduled = PreviewLatencyCycle.Now;
            // 出力バッファ(フル解像度)は前のフル段から使い回す(取り出したものの参照はこのジョブが持つ)。
            var buffers = _outputBuffers;
            // 塗るゾーンが無ければ、出力は原本と同じ画素。色替えを通さず、原本をそのまま出力にする(写しの分、4K で 64MB・8K で
            // 256MB を持たない)。色の表だけは今までどおり先に作る(最初の色を選んだときに待たせない)。
            bool unchanged = req.zonesSnapshot.Count == 0 && req.debugCap == null;
            NativePixels reused = unchanged ? null : buffers?.Take(req.srcW, req.srcH);
            // 原本と表示寸法の変更前のコピーは、ジョブが読む間の参照を足し、後始末で返す。
            var src = req.srcPixels.AddRef();
            var rawCached = req.rawDisplay?.AddRef();
            var jobMasks = req.maskSnap?.AddRef();
            // 拡大表示を取り込み後の寸法で映し、いま拡大表示が要るなら、その寸法(非破壊ビルドと同じ面平均で縮める)。
            // 要らなければ縮めない(拡大したときに背景で縮める。EnsureDetailBases)。縮める先は、寸法が同じで誰も
            // 読んでいない前の縮小を使い回す(取り出したものの参照はこのジョブが持つ)。
            bool buildDisplay = _detailWanted && _displaySized;
            int dispW = buildDisplay ? _displayW : 0, dispH = buildDisplay ? _displayH : 0;
            var displayBuffers = _displayBuffers;
            NativePixels reusedDisplay = buildDisplay ? displayBuffers?.Take(dispW, dispH) : null;
            _fullJobBuildsDisplay = buildDisplay;
            bool workStarted = false;
            // もう書かない出力バッファを使い回しへ戻す(参照を渡す。使い回しが無ければ返す)。
            void RetireOutput(NativePixels b) {
                if (b == null) {
                    return;
                }
                if (buffers != null && !ReferenceEquals(b, req.srcPixels)) {
                    buffers.Retire(b);
                } else {
                    b.Release();
                }
            }
            _previewJob.Schedule(
                work: token => {
                    workStarted = true;
                    marks.WorkStart = PreviewLatencyCycle.Now;
                    NativePixels pixels = unchanged ? src.AddRef() : reused ?? NativePixels.Allocate(req.srcW, req.srcH);
                    bool handedOff = false;
                    NativePixels display = reusedDisplay, processedDisplay = null, rawForJob = null;
                    try {
                        if (!unchanged) {
                            pixels.CopyFrom(src);
                        }
                        marks.CoreStart = PreviewLatencyCycle.Now;
                        if (unchanged) {
                            PixelProcessor.PreparePalette(src.Ptr, req.srcW, req.srcH, selCache, token);
                        } else {
                            // 写し元のソース画素は誰も書き換えない(テクスチャが変われば別の画素になる)ので、
                            // Core の入力スナップショットにそのまま使う(4K で 64MB の複製を作らない)。
                            PixelProcessor.ProcessPixelsNative(pixels.Ptr, req.srcW, req.srcH, jobMasks, req.zonesSnapshot,
                                req.settings, token,
                                debug: req.debugCap, selectionCache: selCache,
                                sourcePixels: src.Ptr);
                        }
                        marks.CoreEnd = PreviewLatencyCycle.Now;
                        // 色替えを通さなかったときは、同じスレッドで前に走った処理の計測が残っていることがあるので使わない。
                        var coreReport = DebugCaptureHooks.TakeThreadPerfReport();
                        marks.CoreReport = unchanged ? null : coreReport;
                        // いま記録した選択から、どのゾーンがどこを塗るかを粗い格子で読む(影の色をマテリアルごとに合わせる。
                        // 格子は約 6.5 万点なので、確定段 1 回に数 ms)。
                        ZoneShareGrid shares = null;
                        if (selCache != null && req.source != null) {
                            int[] samples = ZoneShareGrid.Samples(req.srcW, req.srcH, out _, out _);
                            shares = ZoneShareGrid.Capture(selCache, false, samples, req.srcW, req.srcH, req.zonesSnapshot,
                                jobMasks, ZoneShareGrid.Opaque(src.Ptr, samples));
                        }

                        // raw が未確定(キャッシュミス & scale<1)ならバックグラウンドで生成する。
                        // それ以外(キャッシュヒット or scale>=1)は確定済みをそのまま使う。
                        if (rawCached != null) {
                            rawForJob = rawCached.AddRef();
                        } else {
                            rawForJob = NativePixels.Allocate(req.prevW, req.prevH);
                            PixelProcessor.BoxDownsampleInto(src.Ptr, req.srcW, req.srcH,
                                rawForJob.Ptr, req.prevW, req.prevH, req.scale);
                        }
                        // 表示用(縮小しないテクスチャは表示の上限 IrocaConsts.Preview.MaxSize 以下なので、出力そのものを上げる)。
                        if (unchanged) {
                            processedDisplay = rawForJob.AddRef();
                        } else if (req.scale < 1f) {
                            processedDisplay = NativePixels.Allocate(req.prevW, req.prevH);
                            PixelProcessor.BoxDownsampleInto(pixels.Ptr, req.srcW, req.srcH,
                                processedDisplay.Ptr, req.prevW, req.prevH, req.scale);
                        } else {
                            processedDisplay = pixels.AddRef();
                        }
                        if (dispW > 0) {
                            display ??= NativePixels.Allocate(dispW, dispH);
                            WorkingResolution.ResizeArea(pixels.Ptr, req.srcW, req.srcH, dispW, dispH, display.Ptr);
                        }
                        marks.WorkEnd = PreviewLatencyCycle.Now;
                        handedOff = true;
                        return new FullResult {
                            processed = processedDisplay, raw = rawForJob, full = pixels, display = display, shares = shares,
                        };
                    } finally {
                        // 取り消し・例外で結果を渡さなかった作業バッファは、もう書かないので使い回しへ戻す。
                        if (!handedOff) {
                            processedDisplay?.Release();
                            rawForJob?.Release();
                            RetireOutput(pixels);
                            RetireDisplay(displayBuffers, display);
                        }
                    }
                },
                apply: result => {
                    GenerationFailed = false;
                    marks.Applied = PreviewLatencyCycle.Now;
                    // AI 提案コミットの E2E 計測(アーム中のみ 1 回ログ)。実際の画面反映は
                    // 次フレームの表示の反映だが、差は 1 フレームなので近似で計上。
                    MaskSuggestPerf.NotifyFullPreviewApplied();
                    // 表示寸法の 2 枚の参照は、表示へ渡すフレームが引き取る。
                    SetPending(new PreviewFrame {
                        Processed = result.processed,
                        Raw = result.raw,
                        Width = req.prevW,
                        Height = req.prevH,
                        IsFinal = true,
                        IsDrag = false,
                        Latency = req.latency,
                        Stage = marks,
                    });
                    // フル解像度の結果を保持する(ジョブが持っていた参照を引き取る)。拡大表示(詳細クロップ)は
                    // ここから切り出すだけなので、書き出しと同じ計算結果そのものになる(切り出しを計算し直さない)。
                    RetireFullOutput();
                    _fullOutput = result.full;
                    _fullOutputSource = req.srcPixels;
                    // 拡大表示の寸法が変わっていたら(原本を読み直した・「元の解像度」をオンにした)使わない
                    // (原本を読み直したなら _fullOutputSource も別の原本になる)。
                    var display = result.display;
                    if (display != null && (!_displaySized || display.Width != _displayW || display.Height != _displayH)) {
                        RetireDisplay(_detailWanted ? _displayBuffers : null, display);
                        display = null;
                    }
                    _displayOutput = display;
                    unchecked { FullOutputVersion++; }
                    BumpDetailOutput();
                    // ジョブ側で生成した raw をキャッシュへ確定する(まだ未確定で、対象テクスチャと
                    // 寸法が変わっていない場合のみ。新しいミスで上書きされていれば触らない)。
                    if (_cachedRawDisplay == null && _cachedSrcPixels == req.srcPixels &&
                        _cachedSrcW == req.srcW && _cachedSrcH == req.srcH &&
                        _cachedPrevW == req.prevW && _cachedPrevH == req.prevH) {
                        SetCachedRawDisplay(result.raw.AddRef());
                    }
                    // シーンのアバターにはフル解像度の結果を映す(取り込み済みテクスチャの寸法へは LivePreview が合わせる。
                    // 映している間は LivePreview が参照を持つ)。
                    LivePreview.Push(req.source, result.full, TrueSourceFromFile);
                    LivePreview.SetShadowShares(req.source, result.shares);
                    _host.PublishDebugCapture(req.debugCap);
                    // 充填完了したキャプチャを（メインスレッドの）ここで初めて公開する。
                    // 生成時に公開すると、DebugWindow が Add 中のリストを foreach して競合する。
                    if (req.debugCap != null) {
                        DebugCaptureHooks.RaiseCaptureComplete(req.debugCap);
                    }
                    _host.RequestRepaint();
                    // 拡大表示が要るのに縮めた出力が無い(走っている間に拡大した・「元の解像度」をオフへ戻した)なら、
                    // 背景で縮める(届くまでの拡大表示は全体の縮小表示の引き伸ばし)。
                    EnsureDetailBases();
                    // ここまでが受け取りのメインスレッドの処理(シーンへの反映・デバッグの記録の公開)。
                    marks.ApplyEnd = PreviewLatencyCycle.Now;
                },
                onError: NoteGenerationFailed,
                cleanup: () => {
                    src.Release();
                    rawCached?.Release();
                    jobMasks?.Release();
                    // 取り消されて計算しなかったときは、取り出した出力バッファを戻す。
                    if (!workStarted) {
                        RetireOutput(reused);
                        RetireDisplay(displayBuffers, reusedDisplay);
                    }
                },
                // 計算は済んだが apply しなかった(後から来た操作で古くなった)出力も戻す。
                discard: result => {
                    result.processed?.Release();
                    result.raw?.Release();
                    RetireOutput(result.full);
                    RetireDisplay(displayBuffers, result.display);
                });
        }
    }
}
