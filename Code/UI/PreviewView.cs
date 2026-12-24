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

        private const float MinPreviewZoom = 0.25f;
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

        // 表示倍率が 104% のような半端な値にならないよう、ズームは「きれいな数字」の
        // 固定ストップにスナップさせる。1 ノッチ＝隣のストップ。25%〜12800% を網羅
        // (全体表示が小さい狭いウィンドウでは、同じ表示倍率に届くのにズームの数字が大きくなる)。
        private static readonly float[] ZoomStops = {
            0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f, 5f, 6f,
            8f, 10f, 12f, 16f, 20f, 24f, 32f, 40f, 48f, 64f, 80f, 96f, 128f
        };

        // ── 全体表示(100%)の倍率 ──────────────────────────────────
        // ズーム 100% は「画像全体がプレビュー枠にちょうど収まる大きさ」。以前は 100% =
        // プレビューテクスチャ(長辺 MaxSize=384)1 画素 = 1pt の固定で、ウィンドウを広げると
        // 画像が左上に小さく残って右と下が大きく空き、狭めると 100% でも画像の一部しか
        // 見えずにスクロールバーが出ていた。枠の大きさから倍率を決め、previewZoom はそれに
        // 掛ける相対値にする(100%/リセットで常に全体が見える)。
        // 画面上の大きさ(プレビューテクスチャ 1 画素あたりの pt)は EffectiveZoom が正。
        // テクスチャより大きく引き伸ばす分は、詳細プレビュー(フル解像度の切り出し)がくっきり描き直す。
        [System.NonSerialized] private float _fitScale = 1f;
        // 全体表示の倍率の下限(枠が異常に小さい実測値で 0 や負にならないための保険)。
        private const float MinFitScale = 0.05f;
        // 全体表示の画像と枠の間に残す、丸め誤差のための余裕(px)。これが無いと浮動小数の端数で
        // 100% でもスクロールバーが出ることがある。
        private const float FitSlack = 2f;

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

        private int PanelCount => (comparisonMode && rawPreviewTexture != null) ? 2 : 1;

        // 比較モードの Before/After 見出し行の高さ。
        private static float ComparisonLabelHeight =>
            EditorGUIUtility.singleLineHeight + EditorStyles.label.margin.vertical;

        // プレビュー枠に使える高さが分かっているか(ホストが欄の高さを渡す。渡さない初回フレームは従来の 1:1 表示)。
        private bool HasFrameHeightBudget => availableColumnHeight > 0f;

        // プレビュー枠に使える高さ(欄の高さ − 枠下の余白)。見出しの行とモードの行は欄の外(UI Toolkit の PreviewHeader)に
        // あるので、欄の高さはそのまま枠に使える(段 6 までは、枠より上の UI の高さを前の描画で測って引いていた)。
        // 低いウィンドウでも下限(MinViewportHeight)は確保し、あふれた分は外側の ScrollView のスクロールに任せる。
        private float FrameHeightBudget => Mathf.Max(IrocaConsts.Preview.MinViewportHeight,
            availableColumnHeight - ViewportBottomPadding);

        /// <summary>
        /// 高さ <paramref name="columnHeight"/> のカラムで、正方形の画像を枠の高さいっぱいに全体表示するのに要るカラムの幅
        /// (<see cref="ComputeFitScale"/> の幅と高さの制約がちょうど釣り合う幅)。ホストはこれを目安に左右の列を分け、
        /// 横に広いウィンドウでプレビューが幅で頭打ちになって下が空くのを防ぐ(2026-11-18)。<paramref name="chromeAbove"/> は
        /// 枠より上の UI(プレビューの見出しの欄。UI Toolkit が配置した高さ)。まだ配置されていなければ(0 以下)0 を返す。
        /// テクスチャの縦横比は見ない(切り替えるたびに設定列の幅が動かないように)。UI Toolkit の配置の合図の中(OnGUI の外)から
        /// 呼ばれるので、余白と縦バーの幅は描画の中で覚えた値を使う。まだ覚えていなければ 0 を返す。
        /// </summary>
        internal float ColumnWidthForSquareFit(float columnHeight, float chromeAbove) {
            if (columnHeight <= 0f || chromeAbove <= 0f || !s_scrollMetrics.HasValue) {
                return 0f;
            }
            float budget = Mathf.Max(IrocaConsts.Preview.MinViewportHeight,
                columnHeight - chromeAbove - ViewportBottomPadding);
            var m = s_scrollMetrics.Value;
            float side = budget - m.PadVertical - FitSlack;
            return side + m.PadHorizontal + FitSlack + m.VBarWidth + m.VBarMarginLeft;
        }

        /// <summary>
        /// 正方形の全体表示の計算に使う、スクロールビューの余白と縦バーの幅(<see cref="GUI.skin"/> の値)。
        /// <see cref="GUI.skin"/> は OnGUI の外で読むと例外になるので、OnGUI の外からも呼ばれる
        /// <see cref="SquareFitSides"/>(上部の写し直しから)は、描画の中で覚えたこの値を使う(2026-12-11)。
        /// </summary>
        internal readonly struct ScrollMetrics {
            public readonly float PadHorizontal;
            public readonly float PadVertical;
            public readonly float VBarWidth;
            public readonly float VBarMarginLeft;

            public ScrollMetrics(float padHorizontal, float padVertical, float vBarWidth, float vBarMarginLeft) {
                PadHorizontal = padHorizontal;
                PadVertical = padVertical;
                VBarWidth = vBarWidth;
                VBarMarginLeft = vBarMarginLeft;
            }

            public static ScrollMetrics FromSkin(GUISkin skin) {
                var pad = skin.scrollView.padding;
                var vBar = skin.verticalScrollbar;
                return new ScrollMetrics(pad.horizontal, pad.vertical, vBar.fixedWidth, vBar.margin.left);
            }
        }

        // 描画の中(RememberScrollMetrics)で覚えた値。まだ描いていなければ null。
        private static ScrollMetrics? s_scrollMetrics;

        /// <summary>今のスキンの余白と縦バーの幅を覚える(プレビューの列の描画の中から呼ぶ)。</summary>
        internal static void RememberScrollMetrics() {
            s_scrollMetrics = ScrollMetrics.FromSkin(GUI.skin);
        }

        /// <summary>OnGUI の外でも読める <see cref="ScrollMetrics"/>。描画の中で覚えた値、無ければ組み込みのスキンの値。</summary>
        internal static ScrollMetrics CurrentScrollMetrics {
            get {
                if (s_scrollMetrics.HasValue) {
                    return s_scrollMetrics.Value;
                }
                var skin = EditorGUIUtility.GetBuiltinSkin(EditorGUIUtility.isProSkin ? EditorSkin.Scene : EditorSkin.Inspector);
                return ScrollMetrics.FromSkin(skin);
            }
        }

        /// <summary>テスト用: 覚えた値を置き換える(null で未記録の状態へ戻す)。</summary>
        internal static void SetScrollMetricsForTest(ScrollMetrics? metrics) {
            s_scrollMetrics = metrics;
        }

        /// <summary>
        /// 高さ <paramref name="columnHeight"/>・幅 <paramref name="columnWidth"/> のカラムで、正方形の画像を全体表示したときの
        /// 枠の内側の辺を、高さで決まる辺と幅で決まる辺に分けて返す(<see cref="ColumnWidthForSquareFit"/> と同じ決め方。
        /// 下限で丸めない)。<paramref name="chromeAbove"/> は枠より上の UI の高さ。OnGUI の外からも呼べる。
        /// </summary>
        internal static void SquareFitSides(float columnHeight, float columnWidth, float chromeAbove,
            out float byHeight, out float byWidth) {
            // 上部の写し直し(OnGUI の外)からも呼ばれるので GUI.skin を読まない。
            var m = CurrentScrollMetrics;
            byHeight = columnHeight - chromeAbove - ViewportBottomPadding - m.PadVertical - FitSlack;
            byWidth = columnWidth - m.VBarWidth - m.VBarMarginLeft - m.PadHorizontal - FitSlack;
        }

        /// <summary>
        /// 全体表示(ズーム 100%)の倍率。枠の内側(スクロールビューの余白と比較モードの見出し・
        /// パネル間隔を除く)に、画像全体がスクロールバー無しで収まる最大の倍率。
        /// </summary>
        private float ComputeFitScale(int texW, int texH, int panelCount, float frameW) {
            if (texW <= 0 || texH <= 0 || frameW <= 1f || !HasFrameHeightBudget) {
                return 1f;
            }
            var pad = GUI.skin.scrollView.padding;
            float innerW = frameW - pad.horizontal - (panelCount - 1) * IrocaConsts.Preview.PanelSpacing - FitSlack;
            float innerH = FrameHeightBudget - pad.vertical - FitSlack
                           - (panelCount == 2 ? ComparisonLabelHeight : 0f);
            float fit = Mathf.Min(innerW / (texW * (float)panelCount), innerH / texH);
            return Mathf.Max(MinFitScale, fit);
        }

        /// <summary>
        /// 全体表示の倍率を枠の大きさに合わせて更新する。倍率が変わったとき(ウィンドウのリサイズ・
        /// 比較モードの切替・枠より上の UI の増減)は、見ていた位置を保つようにスクロール量
        /// (表示 pt 単位)を同じ比で伸縮し、拡大表示を新しい倍率で作り直させる。
        /// </summary>
        private void UpdateFitScale(int panelCount, float frameW) {
            if (previewTexture == null) {
                return;
            }
            float fit = ComputeFitScale(previewTexture.width, previewTexture.height, panelCount, frameW);
            if (Mathf.Abs(fit - _fitScale) <= 1e-4f) {
                return;
            }
            _previewScrollPos *= fit / _fitScale;
            _fitScale = fit;
            DetailView.MarkViewChanged();
        }
        private const float ZoomEpsilon = 1e-4f;

        // Ctrl+スクロールズームの感度。マウスホイールやトラックパッドは機種によって
        // 1 回のスクロール操作で複数の ScrollWheel イベントを発生させたり、1 イベント
        // あたりの delta.y が大きかったりする。1 イベント = 1 ストップで処理すると、
        // こうしたデバイスではズームが一気に飛んで「感度が高すぎる」と感じる。
        // delta.y を蓄積し、この閾値ぶんたまるごとに 1 ストップだけ動かすことで、
        // デバイス差を吸収して操作感を一定（かつ控えめ）に保つ。値を大きくするほど
        // 1 ストップ進めるのに必要なスクロール量が増える＝感度が下がる。
        // 一般的なマウスのノッチ 1 段は delta.y≈3 なので、4.0 にすると概ね
        // 「1.5 ノッチで 1 ストップ」程度の落ち着いた感度になる。
        private const float ZoomScrollStepThreshold = 4.0f;

        // 現在のズームから、指定方向(zoomIn=拡大)へ 1 ストップ動いた値を返す。
        // 上限(maxZoom)・下限(MinPreviewZoom)を超えるストップは選ばない。
        private static float StepZoom(float current, bool zoomIn, float maxZoom) {
            if (zoomIn) {
                for (int i = 0; i < ZoomStops.Length; i++) {
                    if (ZoomStops[i] > current + ZoomEpsilon && ZoomStops[i] <= maxZoom + ZoomEpsilon) {
                        return ZoomStops[i];
                    }
                }
                return SnapToStop(maxZoom, maxZoom); // これ以上拡大できない
            }
            for (int i = ZoomStops.Length - 1; i >= 0; i--) {
                if (ZoomStops[i] < current - ZoomEpsilon && ZoomStops[i] >= MinPreviewZoom - ZoomEpsilon) {
                    return ZoomStops[i];
                }
            }
            return MinPreviewZoom;
        }

        // 任意のズーム値を、有効範囲内で最も近いストップに丸める。
        // シリアライズで残った半端な値(例 1.04)を毎フレームここで整える。
        private static float SnapToStop(float zoom, float maxZoom) {
            float best = Mathf.Clamp(zoom, MinPreviewZoom, maxZoom);
            float bestDist = float.MaxValue;
            foreach (float s in ZoomStops) {
                if (s < MinPreviewZoom - ZoomEpsilon || s > maxZoom + ZoomEpsilon) {
                    continue;
                }
                float d = Mathf.Abs(zoom - s);
                if (d < bestDist) { bestDist = d; best = s; }
            }
            return best;
        }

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
        [System.NonSerialized] private Vector2 _previewScrollPos;
        // スクロールの上限(Draw が枠と内容の大きさから求める。パンがこの先へ書かないように)。
        [System.NonSerialized] private Vector2 _previewScrollMax = new Vector2(float.MaxValue, float.MaxValue);
        // 前の描画で測ったプレビューの枠の大きさ(スクロールの上限を、レイアウトが丸めた実際の枠で求めるため)。
        [System.NonSerialized] private Vector2 _previewFrameSize;

        /// <summary>
        /// スクロールビューのスクロールの上限(内容の幅と高さ − 見えている幅と高さ。0 未満にしない)。見えている幅と高さは
        /// IMGUI のスクロールビュー(GUI.BeginScrollView)と同じ決め方で、内容が枠からはみ出す向きのバーの分だけ減らす
        /// (縦のバーが出て幅が減ると、横もはみ出すことがある)。
        /// </summary>
        internal static Vector2 MaxScroll(Vector2 content, Vector2 frame, float vBarWidth, float hBarHeight) {
            float clipW = frame.x, clipH = frame.y;
            bool hBar = content.x > clipW;
            if (hBar) {
                clipH -= hBarHeight;
            }
            if (content.y > clipH) {
                clipW -= vBarWidth;
                if (!hBar && content.x > clipW) {
                    clipH -= hBarHeight;
                }
            }
            return new Vector2(Mathf.Max(0f, content.x - clipW), Mathf.Max(0f, content.y - clipH));
        }

        /// <summary>
        /// スクロールの上限に使う枠の大きさ。前の描画で測った枠(<paramref name="measured"/>)が、いま指定した大きさ
        /// (<paramref name="requested"/>)とレイアウトの丸めの分(1 未満)しか違わなければ測った方を、違えば(ウィンドウの大きさが
        /// 変わった・まだ測っていないなど)指定した方を使う。向きごとに決める。
        /// </summary>
        internal static Vector2 MeasuredFrameSize(Vector2 requested, Vector2 measured) {
            return new Vector2(
                Mathf.Abs(measured.x - requested.x) < 1f ? measured.x : requested.x,
                Mathf.Abs(measured.y - requested.y) < 1f ? measured.y : requested.y);
        }

        // ── Undo/Redo で巻き戻さないビュー状態 ───────────────────────
        // Unity の Undo はウィンドウのシリアライズ状態を丸ごと記録・書き戻すため、
        // Ctrl+スクロールズームで未消化のスクロール量。ZoomScrollStepThreshold を
        // 超えたぶんだけストップを進め、端数は次イベントへ繰り越す（感度を下げるため）。
        [System.NonSerialized] private float _zoomScrollAccum;
        // プレビュー用 ScrollView の実測ビューポート幅。詳細クロップの可視範囲算出に使う。
        // テクスチャ実寸基準ではカラム/ウィンドウ幅と食い違うため、毎フレーム実測する。
        [System.NonSerialized] private float _viewportWidth;
        // プレビューカラム(外側 ScrollView)の高さ。ホストがレイアウト確定値を毎フレーム渡す。
        // プレビュー枠をこの中に収める動的高さ調整に使う。0 は未設定＝調整なし(固定高)。
        [System.NonSerialized] public float availableColumnHeight;
        // プレビューカラム(外側 ScrollView)の幅。ホストがレイアウト確定値を毎フレーム渡す。
        // プレビュー枠の幅をここへ固定するために使う(理由は Draw の frameW 算出コメント)。
        // 0 は未設定＝従来どおり ExpandWidth で親のクライアント幅いっぱいに伸ばす。
        [System.NonSerialized] public float availableColumnWidth;
        // プレビュー枠の下の Space(4) と丸め誤差の余裕。動的高さの計算で差し引く。
        private const float ViewportBottomPadding = 8f;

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
            DrawFrame();
            if (Event.current.type == EventType.Repaint) {
                unchecked { _headerStamp++; }
            }
        }

        private void DrawFrame() {
            // プレビューが確立していない経路は、見出しを題名だけにして(_headerShowsControls)、案内だけを描く。
            var sourceTexture = _host.SourceTexture;
            if (sourceTexture == null) {
                _headerShowsControls = false;
                EditorGUILayout.HelpBox(Localization.SetTexture, MessageType.Info);
                return;
            }

            // Play 中のリロード直後は、ウィンドウが操作されるまで原本を読まない(_deferSourceLoad)。
            // 決めるのは Layout のとき(ボタンの処理で途中から原本を読んでも、同じフレームの描くものを変えない)。
            if (Event.current.type == EventType.Layout) {
                _deferredAtLayout = SourceLoadDeferred;
            }
            if (_deferredAtLayout) {
                _headerShowsControls = false;
                EditorGUILayout.HelpBox(Localization.PreviewDeferredInPlayMode, MessageType.Info);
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
                    EditorGUILayout.LabelField(Localization.PreviewLoadingSource);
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
                if (!_headerShowsControls) {
                    EditorGUILayout.LabelField(CurrentGeneratingLabel());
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

            // プレビュー枠の幅は「カラムの見えている幅」に固定する。ExpandWidth(true) だと
            // GUILayout は外側 ScrollView の clientWidth をそのまま配るが、GUIScrollGroup は
            // 「子の最小幅がカラム幅を超えたら clientWidth をその最小幅まで広げ、子をその幅で
            // 並べる」仕様で、横バーの style を GUIStyle.none にしてもレイアウト上の横スクロールは
            // 有効なまま(none は"描かない・幅0"であって"許可しない"ではない)。
            // その結果、(段 6 までこの中にあった)操作行(比較/差分・ズーム率・生成状態)の最小幅がカラム幅を超えるほど
            // 狭い横並びでは、生成状態ラベルが出入りするだけで枠幅が数十 px 動き、
            //   ・枠幅がカラム可視幅を超えた分、画像右端がカラムのクリップ外に出る
            //     (内側の横スクロールでも届かない＝右端が外側スクロールバーの位置で隠れる)
            //   ・横スクロールの可動域(内容幅 − 枠幅)が縮み、右端まで送った表示が左へ戻る
            // が同時に起きていた。カラム幅から外側縦バー分を引いた固定値にすれば、枠は常に
            // カラムの可視範囲へ収まり、周りの UI の都合で幅が動かない。縦バーは出入りするので
            // 常に引いておく(左カラムで縦バーを常時確保しているのと同じ「幅を動かさない」方針)。
            var vBarStyle = GUI.skin.verticalScrollbar;
            float vBarReserve = vBarStyle.fixedWidth + vBarStyle.margin.left;
            float frameW = availableColumnWidth > 1f
                ? Mathf.Max(IrocaConsts.Preview.MinViewportWidth, availableColumnWidth - vBarReserve)
                : 0f;

            // 全体表示(100%)の倍率は枠の大きさで決まり、ズームの上限はそれに依存する
            // (上限は画面上の表示倍率で決まっているので、全体表示が大きいほどズームの数字は小さく済む)。
            UpdateFitScale(PanelCount, frameW);
            // 極小のテクスチャ(ランプ・パレット)は全体表示の倍率だけで上限を超えるが、100%(全体表示)には必ず届かせる
            // (届かないと「リセット」が 50% になり、全体が見えない)。
            float maxZoom = Mathf.Max(1f, ComputeMaxZoom(scale) / _fitScale);

            // テクスチャ切り替えやデシリアライズで残った半端な/上限超過のズーム値を、
            // 毎フレーム最も近い「きれいな数字」のストップへ丸める（表示倍率の見映え対策）。
            // 見出しのズームの表示はここで確定した値を写す。
            previewZoom = SnapToStop(previewZoom, maxZoom);

            // 見出し(題名・比較/差分・元を表示・ズーム)とモードの行は PreviewHeader が描く(ここで決めた値を写す)。
            _headerShowsControls = true;
            // 「元を表示」は押している間だけ(比較モード中は両方が並んでいるので効かない)。
            bool peekOriginal = _peekHeld && !comparisonMode && rawPreviewTexture != null;

            int panelCount = PanelCount;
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

            float displayW = previewTexture.width * effZoom;
            float displayH = previewTexture.height * effZoom;
            // 枠内に並べる画像の総幅(比較モードは 2 枚＋間隔)。
            float imagesW = displayW * panelCount + (panelCount - 1) * IrocaConsts.Preview.PanelSpacing;

            // 横スクロールバーが出たときに IMGUI がクライアント高から差し引く高さ。固定 16px
            // (ViewportMargin)では足りる保証がないので skin の実寸から導出する(+2 は丸めの保険)。
            // 不足すると画像が枠より横に広いとき、縦も収まるはずなのに縦バーが消えない。
            var hBarStyle = GUI.skin.horizontalScrollbar;
            float hBarReserve = hBarStyle.fixedHeight + hBarStyle.margin.vertical + 2f;
            var scrollPad = GUI.skin.scrollView.padding;
            // 枠の内容高。比較モードは Before/After の見出し行も含める(含めないと縦バーが残る)。
            float contentH = displayH + scrollPad.vertical + (panelCount == 2 ? ComparisonLabelHeight : 0f);

            // 詳細クロップの「見えている範囲」は上で確定させた枠幅(frameW)を使う。テクスチャ
            // 実寸基準だと、広いウィンドウで可視幅を過小評価して右側が高解像度クロップに
            // 含まれなくなる。カラム幅が未設定のホストでは実測値(_viewportWidth)、それも未計測の
            // 初回フレームだけテクスチャ基準を暫定値にする(過大評価＝安全側)。
            float fallbackViewW = Mathf.Min(imagesW,
                previewTexture.width * panelCount + (panelCount - 1) * IrocaConsts.Preview.PanelSpacing)
                + IrocaConsts.Preview.ViewportMargin;
            DetailView.lastViewportW = frameW > 1f
                ? frameW
                : (_viewportWidth > 1f ? _viewportWidth : fallbackViewW);

            // プレビュー枠の高さ。
            float maxViewH;
            // 画像が枠からはみ出してスクロール(パン)が要るか。
            bool overflowsFrame;
            if (frameW > 1f && HasFrameHeightBudget) {
                // 枠はカラムの残り(FrameHeightBudget)を上限に、内容の高さまで縮める。全体表示(100%)では
                // 画像がちょうど収まるので枠＝画像で、スクロールバーは出ない。拡大中は残りいっぱいまで
                // 使い、縮小中は画像の高さまで縮む(枠の下に余白を作らない)。
                // 横バーの分の高さは、画像が枠より横に広いときだけ足す。縦にもはみ出すときは縦バーの分だけ
                // 幅が減るので、その分を引いた幅で横のはみ出しを判定する。
                float budget = FrameHeightBudget;
                bool vOverflow = contentH + FitSlack > budget;
                float clientW = frameW - (vOverflow ? vBarReserve : 0f);
                bool hOverflow = imagesW + scrollPad.horizontal > clientW + 0.5f;
                maxViewH = Mathf.Min(contentH + (hOverflow ? hBarReserve : FitSlack), budget);
                overflowsFrame = hOverflow || contentH > maxViewH - (hOverflow ? hBarReserve : 0f) + 0.5f;
                // 枠の大きさは、前の描画で測った実際の枠の大きさがあればそれで比べる。レイアウトは枠の大きさを丸めるので、
                // 指定した値では上限が実際と 1 未満ずれ、端の先を書いて戻されるたびに拡大表示を作り直していた(逆向きにずれると
                // 端まで届かなかった)。丸め方はウィンドウの大きさや画面の拡大率で変わるので、決め方を写さずに測った値を使う。
                _previewScrollMax = MaxScroll(new Vector2(imagesW + scrollPad.horizontal, contentH),
                    MeasuredFrameSize(new Vector2(frameW, maxViewH), _previewFrameSize), vBarReserve, hBarStyle.fixedHeight + hBarStyle.margin.top);
            } else {
                // 枠の大きさが分からない初回フレーム・カラム寸法を渡さないホスト: 等倍の自然サイズ。
                contentH = Mathf.Min(displayH, previewTexture.height) + scrollPad.vertical
                           + (panelCount == 2 ? ComparisonLabelHeight : 0f);
                maxViewH = contentH + Mathf.Max(IrocaConsts.Preview.ViewportMargin, hBarReserve);
                overflowsFrame = displayH > maxViewH - hBarReserve
                                 || imagesW > DetailView.lastViewportW - vBarReserve;
                _previewScrollMax = new Vector2(float.MaxValue, float.MaxValue);
            }
            // 高さは GUILayout.Height で固定なので maxViewH が実値。
            DetailView.lastViewportH = maxViewH;

            // Scene でモデルをクリックした直後は、拡大中ならその場所が見えるところまでスクロールする。
            ApplyPendingSceneFocus(overflowsFrame, frameW > 1f ? frameW : DetailView.lastViewportW, maxViewH);

            Vector2 prevScroll = _previewScrollPos;
            _previewScrollPos = EditorGUILayout.BeginScrollView(
                _previewScrollPos,
                GUILayout.Height(maxViewH),
                frameW > 1f ? GUILayout.Width(frameW) : GUILayout.ExpandWidth(true));
            if (_previewScrollPos != prevScroll) {
                // 見えている範囲が動いたので拡大表示を作り直させる(できるまでは前の切り出しを描き続ける)。
                DetailView.OnViewMoved();
            }

            Rect activePreviewRect;
            // Ctrl+スクロールズームの判定領域。比較モードでは Before/After 両パネルを
            // またぐ矩形にし、どちらのパネル上でもズームできるようにする。
            Rect zoomHitRect;
            // 前後比較の変更前の画像の矩形。ツールは載らないので、どのモードでも左ドラッグでパンできる。
            Rect beforePanRect = default;

            // 画像を枠の左右中央に置く。全体表示は枠の縦横比と画像の縦横比が合わないと片方に余白が
            // 残り、左寄せだと広いウィンドウで右側だけが大きく空く。画像が枠より広いときは
            // 両側の FlexibleSpace が 0 になり、従来どおり左端からスクロールする。
            // 座標を使う側(スポイト・ペイント・目印・詳細クロップ)はどれも画像の矩形
            // (activePreviewRect)基準なので、置き場所が動いても食い違わない。
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            // 拡大表示を重ねてよいか(倍率が足りていて、ドラッグの追従で隠していない)と、重ねる位置を求めるもの。
            var detail = new DetailPlacement(detailActive && !_detailHiddenForDrag, detW, detH);
            if (comparisonMode && rawPreviewTexture != null) {
                // 見出しの幅はラベルの左右マージンぶん詰める。画像と同じ幅にすると、マージンが
                // パネル幅へ上乗せされて 2 枚で枠をわずかに超え、全体表示でもスクロールバーが出る。
                float captionW = Mathf.Max(1f, displayW - EditorStyles.label.margin.horizontal);
                EditorGUILayout.BeginVertical(GUILayout.Width(displayW));
                EditorGUILayout.LabelField(Localization.Before, GUILayout.Width(captionW));
                var rawRect = GUILayoutUtility.GetRect(displayW, displayH,
                    GUILayout.Width(displayW), GUILayout.Height(displayH));
                EditorGUILayout.EndVertical();

                GUILayout.Space(IrocaConsts.Preview.PanelSpacing);

                EditorGUILayout.BeginVertical(GUILayout.Width(displayW));
                EditorGUILayout.LabelField(Localization.After, GUILayout.Width(captionW));
                activePreviewRect = GUILayoutUtility.GetRect(displayW, displayH,
                    GUILayout.Width(displayW), GUILayout.Height(displayH));
                EditorGUILayout.EndVertical();

                // 変更前・変更後と、拡大中はそれぞれの切り出しを描く。
                _renderer.DrawComparison(rawRect, activePreviewRect, detail, maskView);

                if (Event.current.type == EventType.Repaint) {
                    DetailView.lastBeforeRect = rawRect;
                }
                beforePanRect = rawRect;

                zoomHitRect = Rect.MinMaxRect(
                    Mathf.Min(rawRect.x, activePreviewRect.x),
                    Mathf.Min(rawRect.y, activePreviewRect.y),
                    Mathf.Max(rawRect.xMax, activePreviewRect.xMax),
                    Mathf.Max(rawRect.yMax, activePreviewRect.yMax));
            } else {
                activePreviewRect = GUILayoutUtility.GetRect(displayW, displayH,
                    GUILayout.Width(displayW), GUILayout.Height(displayH));
                zoomHitRect = activePreviewRect;
                _renderer.DrawSingle(activePreviewRect, peekOriginal, diffMode, detail, maskView);
                // 詳細プレビュー生成中の表示は、枠内のラベルを廃止し
                // 枠外の単一行に統合する（c107e85）。
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            // 連続領域モードのシード(任意上書き)を十字オーバーレイで描画。
            if (Event.current.type == EventType.Repaint && activePreviewRect.width > 0) {
                // 開発者向けの UV の詳しい表示(塗り分け・三角形の線・重なり)。島の輪郭より下に敷く。
                DrawUvDetailOverlay(activePreviewRect);
                // メッシュの UV の島の輪郭(表示を ON にしているときだけ)。目印より下に敷く。
                DrawMeshIslandOverlay(activePreviewRect);
                // Scene でモデルをクリックした場所(その UV の島とクリック位置)
                DrawSceneHighlightOverlay(activePreviewRect);
                DrawFloodFillSeedOverlay(activePreviewRect);
                // スポイトで色を取った位置(自動調整が AI 提案をかける位置)の目印
                DrawSampleUvOverlay(activePreviewRect);
                // AI 提案の反映待ちクリック位置(受理済み・未反映)の目印
                DrawAiSuggestPendingOverlay(activePreviewRect);
                // 開発者向けの、カーソルの下の島の情報(いちばん上)
                DrawUvDetailHover(activePreviewRect);
            }

            // 画像の矩形を記録する(拡大表示の切り出しの範囲と、描く位置の計算に使う)。
            if (Event.current.type == EventType.Repaint && activePreviewRect.width > 0) {
                DetailView.lastPreviewRect = activePreviewRect;
            }

            // 拡大表示の切り出しを作り直す。範囲はこのフレームの配置(画像の矩形・スクロール位置・倍率)で決める
            // (以前は描く前に前のフレームの矩形で決めていたので、ズームした直後は 1 コマ古い範囲を切り出していた)。
            if (detailActive) {
                TickDetailGeneration(detScale, effZoom, panelCount, srcW, srcH);
            } else if (!held) {
                ReleaseDetailWhileNotZoomed();
            }

            if (!held) {
                HandleFrameInput(activePreviewRect, zoomHitRect, beforePanRect, maxZoom, overflowsFrame, srcW, srcH);
            }

            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint) {
                var frame = GUILayoutUtility.GetLastRect();
                _previewFrameScreenRect = new Rect(GUIUtility.GUIToScreenPoint(frame.position), frame.size);
                _previewFrameSize = frame.size;
            }
            if (!held) {
                HandleZoomOutsideFrame(zoomHitRect, maxZoom);
            }

            // スクロールビューの実幅を測り、次フレームの詳細クロップ可視範囲に使う。
            // Repaint 時のみ有効値が返るため、そのときだけ更新する。値が変わったら追い再描画を
            // 1 回要求し、旧幅ベースの表示が画面に固定されないようにする(
            // 幅はレイアウト高に影響しないため追い再描画がループすることはない)。
            if (Event.current.type == EventType.Repaint) {
                float vw = GUILayoutUtility.GetLastRect().width;
                if (vw > 1f && Mathf.Abs(vw - _viewportWidth) > 0.5f) {
                    _viewportWidth = vw;
                    _host.RequestPreviewRepaint();
                }
            }

            EditorGUILayout.Space(4);
        }

        /// <summary>
        /// 枠の中の入力(ズーム・スポイト・シード・ブラシ・右クリック・パン)。<see cref="DrawFrame"/> が枠のスクロールビューの中で呼ぶ
        /// (読み直しの間の前の絵には呼ばない)。
        /// </summary>
        /// <param name="activePreviewRect">変更後の画像の矩形。</param>
        /// <param name="zoomHitRect">画像の矩形(前後比較では 2 枚をまたぐ)。</param>
        /// <param name="beforePanRect">前後比較の変更前の画像の矩形(無ければ幅 0)。</param>
        private void HandleFrameInput(Rect activePreviewRect, Rect zoomHitRect, Rect beforePanRect, float maxZoom,
            bool overflowsFrame, int srcW, int srcH) {
            var maskView = _host._maskView;
            HandlePreviewGlobalInput(zoomHitRect, maxZoom);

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

            // スポイトの見本・ブラシのカーソルをマウスに付いて動かす(押していないときも)。
            // スポイトは前後比較の変更前(左)でも取れるので、見本は両方の画像の上で付いて動かす。
            if (eyedropperArmed || maskView.maskPaintActive || UvDetailOverlay.HoverActive) {
                HandleHoverRepaint(eyedropperArmed && beforePanRect.width > 0f ? zoomHitRect : activePreviewRect);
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

            // パンはズーム>1 に限らず「画像がビューポートに収まっていない」とき常に許可する
            // (枠の下限高で止まる低いウィンドウでは、全体表示でも縦がはみ出すことがある。
            // ズーム率だけで判定するとスクロールバー以外に位置を動かす手段がなくなる)。
            // はみ出しの判定(overflowsFrame)は枠の高さを決めたところで、縦バーで幅が減る分も
            // 含めて済ませてある。
            //
            // 呼ぶのはツール群より後: 同じ枠にカーソル矩形を出すものがあっても、後勝ちの
            // AddCursorRect でパンのカーソルが見える。
            //
            // 中ボタンドラッグと Alt+左ドラッグはどのツールとも衝突しないので、**どのモードでも**
            // パンできる。以前は塗る/消す中に左ドラッグがブラシへ取られ、拡大して塗っていると
            // スクロールバー以外に表示を動かす手段が無かった（2026-09-11 の UX 見直し）。
            // 素の左ドラッグは、ブラシ・スポイト・シード指定が使っていないときだけパンに充てる。
            if (previewZoom > 1f || overflowsFrame) {
                bool leftDragPans = !maskView.maskPaintActive && !eyedropperArmed && !seedPickArmed;
                HandlePreviewPanInput(activePreviewRect, leftDragPans, beforePanRect, beforeLeftDragPans: !eyedropperArmed);
            }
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
                    // (比較・差分のモードは見方の好みなので残す)。
                    previewZoom = 1f;
                    _previewScrollPos = Vector2.zero;
                    _zoomScrollAccum = 0f;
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
            // ブラシが直接書いたオーバーレイを、描く直前に 1 回だけ GPU へ上げる(ドラッグのイベントごとには上げない)。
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
                immediate: !HasFrameForCurrentTexture, EditorApplication.timeSinceStartup, out double wait);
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
        /// 画像の矩形(lastPreviewRect・lastBeforeRect)とスクロール位置から決めるので、Repaint の、画像の矩形が
        /// 決まった後で呼ぶ。作り直し待ち・走っている間は再描画を頼み続ける(終わったらすぐ最新の範囲で作り直す)。
        /// </summary>
        private void TickDetailGeneration(float detScale, float effZoom, int panelCount, int srcW, int srcH) {
            var dv = DetailView;
            if (Event.current.type == EventType.Repaint &&
                !dv.detailJob.IsRunning &&
                (!_detailHiddenForDrag || FullOutputFreshSinceHide) &&
                dv.lastDetailDirtyTime > 0 &&
                dv.lastPreviewRect.width > 0) {
                var latency = dv.TakeLatencyFor(dv.lastDetailDirtyTime, srcW, srcH);
                dv.lastDetailDirtyTime = 0;
                var beforeRect = panelCount == 2 ? dv.lastBeforeRect : default;
                dv.GenerateDetailPreviewAsync(detScale, effZoom, _pixelsPerPoint, _previewScrollPos,
                    dv.lastViewportW, dv.lastViewportH, dv.lastPreviewRect, beforeRect, latency);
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
        // 「元を表示」を押しているか(見出しのボタンを押している間だけ)。
        [System.NonSerialized] private bool _peekHeld;
        // 描いた Repaint の数。ホストはこれが進んだら見出しへ写し直す(ズームの値・生成中などは描く中で決まる)。
        [System.NonSerialized] private int _headerStamp;

        /// <summary>描いた Repaint の数(進んだら見出しへ写し直す)。</summary>
        internal int HeaderStamp => _headerStamp;

        /// <summary>見出しに操作とモードの行を出すか(最後に描いたときの値)。</summary>
        internal bool HeaderShowsControls => _headerShowsControls;

        /// <summary>「元を表示」を押しているか。</summary>
        internal bool PeekHeld => _peekHeld;

        /// <summary>変更前の画像があるか(無ければ「元を表示」は押せない)。</summary>
        internal bool HasRawPreview => rawPreviewTexture != null;

        /// <summary>「アバターの色」ボタンを出すか(最後の Layout で決めた値)。</summary>
        internal bool AppearanceAvailable => _appearanceAvailableAtLayout;

        /// <summary>見出しに出すズームの値の最大(%)。見出しは、この値の文字が入る幅をいつも取る。</summary>
        internal static int MaxZoomPercent => Mathf.RoundToInt(ZoomStops[ZoomStops.Length - 1] * 100f);

        /// <summary>見出しに出すズームの値(%)。</summary>
        internal int ZoomPercent => Mathf.RoundToInt(previewZoom * 100f);

        /// <summary>ソロ表示しているゾーン(無ければ null)。</summary>
        internal ColorZone SoloZone => _host != null ? _host.SoloZone : null;

        /// <summary>前後比較を切り替える(入れたら差分表示は切る)。</summary>
        internal void SetComparisonMode(bool on) {
            if (on == comparisonMode) {
                return;
            }
            comparisonMode = on;
            if (on) {
                diffMode = false;
            }
            // 画像の並び(位置)が変わるので、拡大表示の切り出しを新しい並びで作り直す。
            DetailView.OnViewMoved();
            _host.RequestRepaint();
        }

        /// <summary>差分表示を切り替える(入れたら前後比較は切る)。</summary>
        internal void SetDiffMode(bool on) {
            if (on == diffMode) {
                return;
            }
            diffMode = on;
            // 拡大表示の差分は、変更後の切り出しと同じ範囲の変更前の切り出しから描く。今の切り出しの分は
            // 描くときにその場で作る(ShownDetailRawForDiff)ので、作り直しは待たない。
            if (on && comparisonMode) {
                comparisonMode = false;
                DetailView.OnViewMoved();
            }
            _host.RequestRepaint();
        }

        /// <summary>
        /// 「元を表示」を押した・離した。押している間だけ変更前を表示する。前後比較(横並び)は高ズームで使えず、差分表示は
        /// 「変わった画素」しか示さないため、拡大して細部を見ているときに「元はどうだったか」を確かめる手段として置いた。
        /// </summary>
        internal void SetPeekHeld(bool held) {
            if (held == _peekHeld) {
                return;
            }
            _peekHeld = held;
            _host.RequestPreviewRepaint();
        }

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
        /// スクロールを戻し切ることしか無かったので、リセットボタンだけ置く(−／＋／全体の段階ボタンは見た目が煩雑になったため
        /// 2026-09-14 に撤去)。100% は上限(1 以上)と下限(MinPreviewZoom)の間に必ずある。
        /// </summary>
        internal void ResetZoom() {
            previewZoom = 1f;
            _previewScrollPos = Vector2.zero;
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
                mode = Localization.PreviewModeAi;
            }
            return mode != null ? mode + Localization.PreviewModeEscHint : null;
        }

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
