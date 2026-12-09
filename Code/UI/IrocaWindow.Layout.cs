// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    public partial class IrocaWindow {
        // 加工設定（エッジぼかし・AA クリーンアップ・境界クリーンアップ）は既定値のまま使う項目なので、
        // 既定で畳む（2026-10-04）。開いた/閉じた状態はウィンドウごとに保存される。
        [SerializeField] private bool processingFoldout = false;
        // 加工設定の内部パラメータ（穴埋め・境界復元・α分解半径）の折りたたみ。既定は閉。
        // 旧「上級モード」で出し分けていた項目をここへ移した（DrawProcessingSection のコメント参照）。
        [SerializeField] private bool processingDetailFoldout;

        private Vector2 scrollPos;
        private Vector2 leftScrollPos;
        // プレビュー側の縦オーバーフロー用。プレビュー枠はカラム高に収まるよう動的に縮む
        // (PreviewView.availableColumnHeight)が、下限(MinViewportHeight)まで縮んでも
        // 収まらない低ウィンドウではあふれるため、外側にも ScrollView を挟んで逃がす。
        private Vector2 rightScrollPos;

        // 横並びモードのテクスチャフィールド込み上部（toolbar＋テクスチャフィールド）の実高を
        // Repaint 時に実測しキャッシュする。WorkflowHint/ReadWriteError の HelpBox は可変高で
        // 固定見積もりに入らないため、前フレーム Repaint の実測値を今フレームの horizH 算出に使う
        // （Layout/Repaint で同一値→GUILayout 整合）。0（未計測）時は決定論フォールバックを使う。
        // PreviewView._viewportWidth と同方針。
        [System.NonSerialized] private float _sideBySideTopHeight;

        // ジョブオーバーレイ（進捗バー＋キャンセル）の実測高。オーバーレイは DisabledScope の外で
        // ウィンドウ下端に重ねて描くので、この高さぶん上から置かないとキャンセルボタンが下端で切れて
        // 押せなくなる（ジョブ中の唯一の脱出口が消える）。
        // _sideBySideTopHeight と同方針で前フレーム Repaint の実測値を使う（定数で見積もると
        // オーバーレイの中身を変えたときに黙ってずれる）。0（未計測）時は決定論フォールバック。
        [System.NonSerialized] private float _jobOverlayHeight;

        // 書き出し欄の下端をウィンドウの下端にそろえるための補正(2026-11-23)。中ほどの領域の高さは「窓の高さ − 枠の見積もり
        // (WindowChromeMargin)− 書き出し欄の見積もり」で決めるので、見積もりの誤差がそのまま書き出し欄の下の余白になっていた。
        // 書き出し欄の後ろに伸びる空きを置いて Repaint 時に実際の描画領域の下端を測り、ずれの分を次の描画の高さに足す
        // (_sideBySideTopHeight と同じく前フレームの実測を使う)。_clientBottomInset は position.height と描画領域の下端の差。
        [System.NonSerialized] private float _bottomFitAdjust;
        // 浮いた窓では差がほぼ 0(端数で負にもなる)なので、測ったかどうかは別に持つ。
        [System.NonSerialized] private float _clientBottomInset;
        [System.NonSerialized] private bool _clientBottomMeasured;
        // 中ほどの領域が下限(MiddleAreaMinHeight)に張り付いている(補正しても高さが変わらない)か。
        [System.NonSerialized] private bool _middleAreaClamped;
        // この Repaint で上部の高さ(_sideBySideTopHeight)を測り直したか。書き出し欄の下端の補正を、この描画では積まない。
        [System.NonSerialized] private bool _topHeightRemeasured;

        /// <summary>
        /// ジョブ実行中で UI 操作を止めるべきか。エクスポート中と自動調整中（証拠待ちを含む）は
        /// 操作を受け付けない。
        /// 別ウィンドウへ切り出したプレビュー(IrocaPreviewWindow)も同じ条件で無効化し、
        /// 本体が止まっている間にプレビュー上のペイント/スポイトだけ通ってしまうのを防ぐ。
        /// </summary>
        internal bool IsJobBlockingUI =>
            (_exportView != null && _exportView.IsExporting)
            // 証拠（AI 提案）待ちも自動調整の一部（解析はまだ始まっていないが
            // 途中でゾーンを触られると待ち中の入力と食い違う）。
            || _autoTune != null;

        /// <summary>設定とプレビューを横に並べるか(狭い窓は縦に並べ、本体にプレビューを描かない)。</summary>
        private bool IsSideBySideLayout => position.width >= IrocaUiConsts.Layout.SideBySideMinWidth;

        /// <summary>
        /// 本体がプレビューを描くか: 横並びで、別ウィンドウへ切り出していないとき(<see cref="DrawSideBySideLayout"/>)。
        /// 縦並び・切り出し中は案内(DrawPreviewDetachedSection)だけを描く。
        /// </summary>
        private bool DrawsPreviewInWindow => IsSideBySideLayout && !IrocaPreviewWindow.IsOpen;

        private void OnGUI() {
            // 描かれている = 見えている(Scene のクリックを見る条件。IrocaWindow.SceneClick)。
            _windowShown = true;
            _maskView?.RememberActiveTarget();
            // 入力があったら、別ウィンドウ(プレビュー・マスク編集)に描き直しを知らせる(DrawStamp)。
            if (MayChangeState(Event.current.type)) {
                BumpUiState();
            }
            TrackDeferredPreview(this);
            // Ctrl+Z / Ctrl+Y は Unity 標準 Undo に統合済みのため、独自処理は不要。
            ProcessPendingZoneChanges();
            ProcessPendingSourceTextureSwitch();
            PublishLivePreviewTarget();

            // スポイト武装中にテクスチャが外れた／対象ゾーンが消えたら解除（クリックで解けなくなるのを防ぐ）。
            // 「スポイトで変えたい色を選ぶ」の武装（NewZoneEyedropperId）はまだ無いゾーンを指すので、
            // ゾーンの有無では解除しない（解除すると押した次の描画で武装が消え、トグルにならなかった）。
            if (!string.IsNullOrEmpty(_eyedropperZoneId) &&
                (SourceTexture == null
                 || (_eyedropperZoneId != NewZoneEyedropperId && FindZoneById(_eyedropperZoneId) == null))) {
                _eyedropperZoneId = null;
            }
            // シード指定の武装も同じ理由で掃除する（武装したまま対象が消えると、プレビュー上の
            // クリックが行き先の無い状態で待ち続ける）。
            if (!string.IsNullOrEmpty(_seedPickZoneId) &&
                (SourceTexture == null || FindZoneById(_seedPickZoneId) == null)) {
                _seedPickZoneId = null;
            }
            // ソロ表示の対象が消えた／テクスチャが外れたら通常表示へ戻す。残すと「ゾーンを
            // 消したのにプレビューが元に戻らない」ように見える。
            if (!string.IsNullOrEmpty(_soloZoneId) &&
                (SourceTexture == null || FindZoneById(_soloZoneId) == null)) {
                SetSoloZone(null);
            }

            // ジョブ実行中はウィンドウ内 UI を全て無効化する。
            // ただしジョブのオーバーレイ（進捗バー＋キャンセル）は DisabledScope の外で
            // 描画し、キャンセルだけは押せるようにする。
            // 対象のジョブはエクスポートと自動調整（証拠待ちを含む）。
            bool blocking = IsJobBlockingUI;

            // ヘッダーは DisabledScope の外に置く（言語切替・クレジットはジョブ中でも安全）。
            // ただしリセットはセッション状態を破壊的に書き換えるので、ジョブ完了時の apply と
            // 競合しないよう blocking を渡してヘッダー内で個別に無効化する。
            DrawHeader(blocking);

            EditorGUI.BeginDisabledGroup(blocking);

            bool sideBySide = IsSideBySideLayout;

            // position.height はウィンドウ枠（タイトル/タブバー）を含むため、
            // 実描画領域はそれより低い。エクスポートが画面外に押し出されないよう安全マージンを引く。
            // ジョブのオーバーレイの高さはここで引かない。引くとジョブの開始・終了のたびに
            // プレビューが縮んで下の欄が上下に跳ねるので、オーバーレイは下端に重ねて描く。
            float availableContentH = position.height - IrocaUiConsts.Layout.WindowChromeMargin + _bottomFitAdjust;
            float exportH = _exportView.GetSectionHeight();
            // 上部と中ほどの領域で分ける高さ(閉じられるお知らせを 1 行にまとめるかの判断に使う)。
            _topAndMiddleH = availableContentH - exportH;
            _topHeightRemeasured = false;

            if (sideBySide) {
                DrawSideBySideLayout(availableContentH, exportH);
            } else {
                DrawVerticalLayout(availableContentH, exportH);
            }
            // 書き出し欄の下の空き。高さが 0 より大きいとき、その下端が描画領域の下端になる。
            var bottomSlack = GUILayoutUtility.GetRect(0f, 0f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.Repaint) {
                FitExportToWindowBottom(bottomSlack);
            }

            EditorGUI.EndDisabledGroup();

            // DisabledScope の外でジョブオーバーレイ（進捗バー＋キャンセル）を描画。
            // ウィンドウ全体が無効化されていてもキャンセルだけは押せる。
            // 本体レイアウトの後ろに積まず、ウィンドウ下端の固定位置に重ねる（下に隠れる欄はジョブ中は押せない）。
            if (blocking) {
                float overlayH = JobOverlayReserve();
                var area = new Rect(0f, Mathf.Max(0f, position.height - overlayH - 2f), position.width, overlayH + 2f);
                EditorGUI.DrawRect(area, IrocaColors.WindowBackground);
                GUILayout.BeginArea(area);
                var overlayRect = EditorGUILayout.BeginVertical();
                DrawJobOverlay();
                EditorGUILayout.EndVertical();
                GUILayout.EndArea();

                // 実測値を次フレームの高さに使う。値が変わったら追い再描画を 1 回要求する
                // （高さはオーバーレイ自身の中身では変わらないので収束する）。
                if (Event.current.type == EventType.Repaint && overlayRect.height > 1f
                    && Mathf.Abs(overlayRect.height - _jobOverlayHeight) > 0.5f) {
                    _jobOverlayHeight = overlayRect.height;
                    Repaint();
                }
                // 進捗バーの描き直しは、値が変わったとき・ジョブが終わったときだけ(書き出しと始まり・終わりは
                // TickRepaintWatch、自動調整の進みは TickAutoTune)。以前はジョブ中ずっと毎フレーム描き直していた。
            } else {
                _jobOverlayHeight = 0f;
            }
        }

        /// <summary>
        /// 書き出し欄の下端(<paramref name="slack"/> の上端)と描画領域の下端のずれを測り、次の描画の中ほどの高さに足す。
        /// 空きが残っていればその下端が描画領域の下端なので、position.height との差も測り直す(はみ出していて空きが 0 のときは、
        /// 前に測った差で描画領域の下端を求める。まだ測っていなければ見積もりのまま)。
        /// </summary>
        private void FitExportToWindowBottom(Rect slack) {
            if (slack.height > 0.5f) {
                _clientBottomInset = position.height - slack.yMax;
                _clientBottomMeasured = true;
            }
            if (!_clientBottomMeasured) {
                return;
            }
            // 上部の高さをこの描画で測り直したときは、書き出し欄のずれはその分で、次の描画で上部の高さが直す。ここでも足すと
            // 二重に補正し、次の描画で逆向きにずれて戻す(閉じられるお知らせをまとめる判断がその揺れで行き来し、止まらなかった)。
            if (_topHeightRemeasured) {
                return;
            }
            float error = (position.height - _clientBottomInset) - slack.y;
            // 下限に張り付いているときは高さを足しても変わらないので、補正を積み増さない(描き直しが止まらなくなる)。
            // ただし余った分(空き)を返すのはよい。1 未満のずれは整数への丸めなので追わない。
            if (Mathf.Abs(error) < 1f || (_middleAreaClamped && error < 0f)) {
                return;
            }
            _bottomFitAdjust += error;
            Repaint();
        }

        // ジョブオーバーレイ 1 行（DrawJobProgressRow）の進捗バーとキャンセルボタンの高さ。
        internal const float JobProgressBarHeight = 18f;
        internal const float JobCancelButtonHeight = 22f;

        /// <summary>
        /// ジョブオーバーレイの高さ（ウィンドウ下端からこの高さの帯に描く）。
        /// 実測値があればそれを、未計測の初回フレームだけ決定論フォールバックを返す。
        /// </summary>
        private float JobOverlayReserve() {
            if (_jobOverlayHeight > 1f) {
                return _jobOverlayHeight;
            }
            // 初回フレーム用の見積もり: DrawJobProgressRow 1 行ぶん（Space + 進捗バー + キャンセル + Space）＋行間。
            return 2f + JobProgressBarHeight + JobCancelButtonHeight + 2f + EditorGUIUtility.standardVerticalSpacing * 3f;
        }

        // 設定列のプレフィックスラベル幅。既定(150)のままだと狭いカラムでは
        // 「ラベル150＋スライダー最小幅＋数値フィールド」等の行最小幅がカラム幅を超え、
        // 横スクロールバーを無効化している設定列では超過分が右端で切れて
        // プレビューの下に隠れて見える。カラム幅に比例させ、行がカラム内に収まるようにする。
        // 下限 95 はラベルが読める最低限、上限 150 は Unity 既定（広いカラムでは従来どおり）。
        //
        // ただし比率だけで決めると、狭いカラムでは最長ラベルが入りきらず末尾が欠ける
        // （実キャプチャで JA「サンプル自動補正（再着色）」が閉じ括弧ごと切れ、EN は
        // "Shadow Forgiveness Sat Min" など複数が欠けていた）。設定行のラベルを実測し、
        // その幅までは広げる。広げすぎるとスライダーが潰れるので、スライダー＋数値欄に
        // 最低限（SettingsFieldReserve）を残す範囲に限る。
        private static float SettingsLabelWidth(float contentWidth) {
            float byRatio = Mathf.Clamp(contentWidth * 0.45f, 95f, 150f);
            float fit = Mathf.Min(MeasuredSettingsLabelWidth(), contentWidth - SettingsFieldReserve);
            return Mathf.Max(byRatio, fit);
        }

        // ラベルを広げてもスライダー(~60)＋数値欄(50)＋カード余白が残るようにする幅。
        private const float SettingsFieldReserve = 125f;

        // 設定列の実内容幅（カラム幅 − 縦スクロールバー）。行ごとにラベル幅を詰める判断に使う。
        [System.NonSerialized] private float _settingsContentWidth;

        private static LanguageMode s_labelWidthLang = (LanguageMode)(-1);
        private static float s_measuredLabelWidth;

        // 設定列（ゾーンカード・加工設定）のプレフィックスラベルの最大実測幅。
        // 文字列は Localization 由来なので言語切替時だけ測り直す。
        private static float MeasuredSettingsLabelWidth() {
            if (s_labelWidthLang == Localization.CurrentLanguage && s_measuredLabelWidth > 0f) {
                return s_measuredLabelWidth;
            }
            s_labelWidthLang = Localization.CurrentLanguage;

            var style = EditorStyles.label;
            var tmp = new GUIContent();
            float max = 0f;
            void Measure(float indent, params string[] labels) {
                foreach (var s in labels) {
                    tmp.text = s;
                    max = Mathf.Max(max, style.CalcSize(tmp).x + indent);
                }
            }
            Measure(0f,
                Localization.SampleColor, Localization.TargetColor, Localization.Tolerance,
                Localization.UseFloodFill, Localization.PatternPreserve, Localization.OutputSaturation,
                Localization.EdgeSoftness, Localization.SaturationStrictness, Localization.SaturationGuard,
                Localization.HighlightRecovery, Localization.ApplyHighlightWash,
                Localization.ShadowDesaturation, Localization.ShadowForgivenessSatMin,
                Localization.ShadowValueFloor, Localization.PartSatCeiling, Localization.PartHueBand, Localization.ChromaThreshold, Localization.ChromaCeiling,
                Localization.HoleFillMargin,
                Localization.AutoRecolorAnchor, Localization.ValueWeight, Localization.SatDistWeight,
                Localization.SatRampScale, Localization.EdgeFeather, Localization.AntiAliasCleanup,
                Localization.UseDecontamination);
            // IndentLevelScope 内の行は、インデント 1 段（15px）ぶんラベル領域が狭い。
            Measure(15f,
                Localization.FloodFillSeedPoint, Localization.HighlightBandExpand,
                Localization.AutoHighlightSample, Localization.HoleFillPasses,
                Localization.HoleFillMinNeighbors, Localization.RelaxedSatMin,
                Localization.DecontaminationRadius);

            // +4: ラベルとフィールドの間に詰まって見えない程度の余白。
            s_measuredLabelWidth = max + 4f;
            return s_measuredLabelWidth;
        }

        // 左カラム（横並び）/ 上部スクロール（縦並び）共通の設定スタック。
        // 横並び・縦並び双方から呼ぶことで描画の重複を避ける。
        // 呼び出し側の BeginChangeCheck/EndChangeCheck に挟まれて、編集の合図(EditingSession.Changed)に使われる。
        // マスク UI(_maskView.Draw)はここに含めない: ブラシサイズ・ペイントモード切替・foldout 開閉など
        // マスク内容と無関係な操作でも合図が出て 4K フル再生成が走ってしまうため。マスク内容の
        // 変更はストロークの終わりなどに別途 Changed(Masks) を出すので、Draw は呼び出し側が
        // ChangeCheck の外で行う。
        private void DrawLeftColumnSettings() {
            DrawZoneList();
            DrawProcessingSection();
        }

        private void DrawSideBySideLayout(float availableContentH, float exportH) {
            // 変更の検出はテクスチャ欄と設定群だけを囲み、間にある設定列の BeginScrollView は外す。
            // スクロールバーは BeginScrollView の中で描かれ、つまんで動かすと GUI.changed が立つ。
            // 1 つの ChangeCheck で通して囲んでいた頃は、設定列をスクロールするだけでプレビューの
            // 再生成(ドラッグ中はプロキシの追従)が走り続けていた。縦並びレイアウトは
            // BeginScrollView の後で ChangeCheck を始めているので元から起きない。
            EditorGUI.BeginChangeCheck();
            DrawTextureField();
            bool textureFieldChanged = EditorGUI.EndChangeCheck();

            // エクスポートセクションを常にウィンドウ下部に表示するため、
            // 横並び領域の高さを「描画領域高 - ヘッダー/テクスチャフィールド - エクスポート高」に制限する。
            //
            // 上部（toolbar＋テクスチャフィールド）の高さは固定では見積もれない。テクスチャ未設定時の
            // WorkflowHint や ReadWrite 不可時のエラー HelpBox が可変高で挿入され、固定見積もりだと
            // horizH が過大になりエクスポートが画面外へはみ出すため。DrawTextureField 直後の
            // GetLastRect().yMax はウィンドウ最上部(y=0)からの絶対値＝上部全体高そのものなので、
            // それを Repaint 時に実測してキャッシュし、horizH 算出に使う。
            // この描画の horizH は、測る前の値(前の描画の実測)で決める。測った値をこの Repaint で使うと、Layout と Repaint で
            // horizH が違い、そこから決まる列の幅でプレビューの見出しが 1 行か 2 行かが変わって、並ぶ要素の数が食い違っていた
            // (Getting control N's position…)。
            // 未計測の初回フレームのみ決定論フォールバック（テクスチャ設定済み相当の見積もり）。
            float fallbackTopH = EditorStyles.toolbar.fixedHeight
                + 4f + (EditorGUIUtility.singleLineHeight + EditorGUIUtility.standardVerticalSpacing) * 2 + 4f;
            float topOverheadH = _sideBySideTopHeight > 1f ? _sideBySideTopHeight : fallbackTopH;
            if (Event.current.type == EventType.Repaint) {
                float measured = GUILayoutUtility.GetLastRect().yMax;
                // 値が変わったら追い再描画を 1 回要求する。エディタウィンドウは要求が無い限り
                // 再描画されないため、これが無いと HelpBox の出入り等で上部高が変わった操作の
                // 最終フレームが旧値の horizH のまま画面に固定される(PreviewView の chrome
                // 実測と同方針)。上部高は horizH に依存しないため 1 回で収束しループしない。
                if (measured > 1f && Mathf.Abs(measured - _sideBySideTopHeight) > 0.5f) {
                    _sideBySideTopHeight = measured;
                    _topHeightRemeasured = true;
                    Repaint();
                }
                // 上部のうち、閉じられるお知らせ(まとめた行を含む)が使った高さ。同じ描画で測った上部の高さと対で使う。
                _sideBySideClosableNoticesH = _closableNoticesDrawnH;
            }
            float horizWanted = availableContentH - topOverheadH - exportH;
            _middleAreaClamped = horizWanted < IrocaUiConsts.Layout.MiddleAreaMinHeight;
            float horizH = Mathf.Max(IrocaUiConsts.Layout.MiddleAreaMinHeight, horizWanted);

            EditorGUILayout.BeginHorizontal(GUILayout.Height(horizH));

            float leftWidth = Mathf.Clamp(
                position.width * IrocaUiConsts.Layout.LeftColumnRatio,
                IrocaUiConsts.Layout.LeftColumnMin,
                IrocaUiConsts.Layout.LeftColumnMax);
            // プレビューを本体に描くときは、正方形の画像がカラムの高さいっぱいに収まる幅をプレビューに渡し、残りを
            // 設定列にする(下限・上限の範囲で)。比率だけで分けると、横に広い窓ではプレビューが幅で頭打ちになって
            // 下が空き、縦に長い窓では左右が空いた(2026-11-18)。枠より上の UI の高さが測れるまで(最初の描画)は比率で分ける。
            // プレビューの見出しが 1 行か 2 行か(幅で決まる)で枠より上の高さが変わるが、幅が広いほど 1 行になって
            // さらに広い幅を求める向きにしか動かないので、行ったり来たりせずに落ち着く。
            if (!IrocaPreviewWindow.IsOpen && SourceTexture != null) {
                float wantRight = _previewView.ColumnWidthForSquareFit(horizH);
                if (wantRight > 0f) {
                    leftWidth = Mathf.Clamp(position.width - wantRight,
                        IrocaUiConsts.Layout.LeftColumnMin, IrocaUiConsts.Layout.LeftColumnMax);
                }
            }
            // 等倍(100%)プレビューがバー無しで収まる幅(PreviewColumnReserve)を右カラムへ優先確保し、
            // 左カラムは下限(LeftColumnMin)までの範囲で譲る。現行の定数(比率 0.4・下限 320・
            // 上限 450・予約 408)では補正の前後で幅は変わらない(幅 728 未満は下限 320 が勝ち、
            // 728 以上は Clamp 済みの幅のままで予約が残る)。Preview.MaxSize や比率を変えたときの
            // 保険として残す。下限は既に狭いウィンドウで常用される幅なので設定 UI は崩れない。
            leftWidth = Mathf.Max(IrocaUiConsts.Layout.LeftColumnMin,
                Mathf.Min(leftWidth, position.width - IrocaUiConsts.Layout.PreviewColumnReserve));
            EditorGUILayout.BeginVertical(GUILayout.Width(leftWidth));
            // 縦バーを常時確保し、横バーは無効化する。簡易オーバーロードは縦バーが内容高で
            // 出入り(トグル)し、その都度コンテンツ幅が ~13px 変わって設定UIが左右にガクつく
            // (プレビュー生成で上部高/列高がわずかに揺れると境界付近でトグルしやすい)。
            // 常時確保すれば内容の有無に関わらず横位置が一定になる。
            leftScrollPos = EditorGUILayout.BeginScrollView(leftScrollPos,
                false, true, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                GUILayout.ExpandHeight(true));

            // ただし「常時表示」はバーを描くだけで、レイアウト上の幅は確保しない(2022.3 で
            // Layout 中の GUIScrollGroup.needsVerticalScrollbar が false のままなのを実測)。
            // Unity が内容幅からバー幅を引くのは内容が列からあふれたときだけで、収まっている
            // ときは列の全幅で並べ、その右端 13px に縦バーが重なって数値欄・ボタンの文字が
            // 隠れていた。内容をバーの手前までの幅に固定し、あふれの有無に関わらず同じ幅にする。
            // 幅は切り捨てる: 列の矩形は整数に丸められるので、端数ぶん内容が広いと横あふれ扱いになる。
            var vScrollbar = GUI.skin.verticalScrollbar;
            _settingsContentWidth = Mathf.Floor(leftWidth) - vScrollbar.fixedWidth - vScrollbar.margin.left;
            EditorGUILayout.BeginVertical(GUILayout.Width(_settingsContentWidth));

            // 設定列の実内容幅に合わせてラベル幅を縮め、行の右端（数値フィールド・ボタン）が
            // 切れないようにする。
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = SettingsLabelWidth(_settingsContentWidth);

            EditorGUI.BeginChangeCheck();
            DrawLeftColumnSettings();

            // 設定・ゾーンのカードで何かを変えた(値を書いたのは IMGUI。開閉なども含むが、作り直しと保存が 1 回増えるだけ)。
            if (EditorGUI.EndChangeCheck() || textureFieldChanged) {
                Editing.NotifyChanged(EditChange.Content);
            }

            // マスク UI は ChangeCheck の外・スクロール領域内で描画する(DrawLeftColumnSettings のコメント参照)。
            _maskView.Draw();

            _presetsView.Draw();

            // パイプライン透明化（Debug View）の描画フック。
            // Code/Debug/ asmdef がない or 未登録なら subscriber がいないので何も描画されない。
            // 左カラムのスクロール領域内に置くことで、エクスポートのピン留めと
            // 競合せず、スクロールで到達できるようにする。
            DebugWindowHooks.RaiseDrawFoldout(this);
            RecordSettingsContentEnd();

            EditorGUIUtility.labelWidth = prevLabelWidth;
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
            RecordSettingsScrollRect();
            EditorGUILayout.EndVertical();

            // ExpandHeight な ScrollView で囲うことで、プレビューが
            // 横並びセクション高（horizH）を超えても列内でスクロールするようになり、
            // 下部のエクスポートセクションを押し出さない。
            float rightWidth = Mathf.Max(0f, position.width - leftWidth);
            EditorGUILayout.BeginVertical();
            // 横バーは描かない(GUIStyle.none)。この外側 ScrollView は縦オーバーフロー専用で、
            // 横スクロールは内側プレビューに任せる。ただし GUIStyle.none は「描かない・幅0」で
            // あってレイアウト上の横スクロールを禁止はしないので、カラム幅より最小幅の大きい子
            // (狭幅時の操作行など)があると、この ScrollView はカラムより広いクライアント幅を
            // 子へ配る。プレビュー枠が一緒に広がらないよう、枠幅は availableColumnWidth 経由で
            // 明示的に固定する(PreviewView 側 frameW のコメント参照)。
            rightScrollPos = EditorGUILayout.BeginScrollView(rightScrollPos,
                false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                GUILayout.ExpandHeight(true));
            // 別ウィンドウへ切り出している間は本体では描かない(同一 PreviewView の二重
            // レイアウトを避ける。理由は IrocaPreviewWindow のクラスコメント)。
            if (IrocaPreviewWindow.IsOpen) {
                DrawPreviewDetachedSection(canReattach: true);
            } else {
                // プレビュー枠が右カラム高に収まるよう動的に縮むためのカラム高と、
                // 枠幅を固定するためのカラム幅を渡す。
                _previewView.availableColumnHeight = horizH;
                _previewView.availableColumnWidth = rightWidth;
                _previewView.Draw();
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            EditorGUILayout.EndHorizontal();

            _exportView.DrawExportSection();
        }

        private void DrawVerticalLayout(float availableContentH, float exportH) {
            // エクスポートを常にウィンドウ下部に表示するため、上部だけをスクロール領域にする。
            float toolbarH = EditorStyles.toolbar.fixedHeight + 4f;
            float topScrollWanted = availableContentH - toolbarH - exportH;
            _middleAreaClamped = topScrollWanted < IrocaUiConsts.Layout.MiddleAreaMinHeight;
            float topScrollH = Mathf.Max(IrocaUiConsts.Layout.MiddleAreaMinHeight, topScrollWanted);

            // 横バーは無効化(GUIStyle.none)。この外側 ScrollView は縦スクロール専用で、
            // 横スクロールは内側プレビューに任せる（横並びレイアウトと同じ理由）。
            scrollPos = EditorGUILayout.BeginScrollView(scrollPos,
                false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                GUILayout.Height(topScrollH));

            // 縦並び＝狭いウィンドウなので、設定行が右端で切れないよう
            // ラベル幅を内容幅（ウィンドウ幅 − 縦スクロールバー）に追従させる。
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            _settingsContentWidth = position.width - GUI.skin.verticalScrollbar.fixedWidth;
            EditorGUIUtility.labelWidth = SettingsLabelWidth(_settingsContentWidth);

            EditorGUI.BeginChangeCheck();

            DrawTextureField();
            DrawLeftColumnSettings();

            if (EditorGUI.EndChangeCheck()) {
                Editing.NotifyChanged(EditChange.Content);
            }

            // マスク UI は ChangeCheck の外・スクロール領域内で描画する(DrawLeftColumnSettings のコメント参照)。
            _maskView.Draw();

            _presetsView.Draw();

            // 縦並び(＝狭幅)ではプレビューを本体に描かない。設定列の下へ積まれると、
            // プレビューに割ける高さも幅も足りず検分に使えないため、別ウィンドウへ
            // 切り出す導線だけを置く。ウィンドウを広げれば従来どおり本体内に戻る。
            DrawPreviewDetachedSection(canReattach: false);

            // パイプライン透明化（Debug View）の描画フック。
            // Code/Debug/ asmdef がない or 未登録なら subscriber がいないので何も描画されない。
            // メインスクロール領域内に置くことで、エクスポートのピン留めと
            // 競合せず、スクロールで到達できるようにする。
            DebugWindowHooks.RaiseDrawFoldout(this);
            RecordSettingsContentEnd();

            EditorGUIUtility.labelWidth = prevLabelWidth;
            EditorGUILayout.EndScrollView();
            RecordSettingsScrollRect();

            _exportView.DrawExportSection();
        }

        // 縦並び(狭幅)では常にここを描き、横並びでは別ウィンドウが開いている間だけ描く。
        // canReattach=false(縦並び)では「本体に戻す」を出さない。戻しても設定列の下に
        // 押し出されて実用にならず、押した直後にまたこの案内へ戻るだけになるため。
        private void DrawPreviewDetachedSection(bool canReattach) {
            // ここではプレビューを描かないが、シーンのアバターの色のために計算は進める。
            _previewView.TickWithoutDrawing();

            EditorGUILayout.LabelField(
                Localization.StepPrefixPreview + Localization.Preview, EditorStyles.boldLabel);

            bool open = IrocaPreviewWindow.IsOpen;
            EditorGUILayout.HelpBox(
                open ? Localization.PreviewDetachedActive : Localization.PreviewDetachedNarrowHint,
                MessageType.Info);

            if (GUILayout.Button(TempContent.Of(
                    open ? Localization.FocusPreviewWindow : Localization.OpenPreviewWindow,
                    Localization.OpenPreviewWindowTooltip))) {
                if (open) {
                    IrocaPreviewWindow.FocusIfOpen();
                } else {
                    IrocaPreviewWindow.Open(this);
                }
            }

            if (open && canReattach &&
                GUILayout.Button(TempContent.Of(
                    Localization.ReattachPreview, Localization.ReattachPreviewTooltip))) {
                IrocaPreviewWindow.CloseIfOpen();
            }

            EditorGUILayout.Space(4);
        }

        private void DrawJobOverlay() {
            _exportView?.DrawJobOverlay();

            var run = _autoTune;
            if (run != null) {
                float pct = run.Progress;
                // 解析開始前の証拠（AI 提案セグメント）待ちは、無言だと押しても無反応に見えるので、
                // 解析中と同じ場所に何を待っているかを出す。中止は解析を始めない。
                string label = run.Status == AutoTuneService.Status.WaitingForEvidence
                    ? $"{Localization.AutoTune}  {(run.EvidencePreparing ? Localization.AutoTuneEvidencePreparing : Localization.AutoTuneEvidenceFetching)}"
                    : $"{Localization.AutoTune}  {Mathf.RoundToInt(pct * 100f)}%";
                // スポイトのクリックの待ちでは、止めるとクリックごと無くなるので、ボタンは「調整せずに塗る」にする
                // (待てない人は待たずに塗りたい。押し間違いは Ctrl+Z 1 回で消える)。
                bool pick = _pickTune != null;
                var button = pick
                    ? TempContent.Of(Localization.PaintWithoutTune, Localization.PaintWithoutTuneTooltip)
                    : TempContent.Of(Localization.Cancel, Localization.CancelActionTooltip);
                if (DrawJobProgressRow(pct, label, button)) {
                    if (pick) {
                        PaintPickWithoutWaiting();
                    } else {
                        CancelAutoTune();
                    }
                }
            }
        }

        /// <summary>
        /// 固定幅のボタンの幅。文言（状態で切り替わるものは全部）が既定のボタンの書体で入りきる幅と
        /// minWidth の大きい方を返す。言語で長さが変わる文言を固定値の幅に入れると、片方の言語で末尾が欠ける。
        /// OnGUI の中で呼ぶ。カードごと・イベントごとに呼ぶので、文言を配列で受けない(呼ぶたびに配列を作らない)。
        /// </summary>
        internal static float FitButtonWidth(float minWidth, string text) =>
            Mathf.Max(minWidth, Mathf.Ceil(GUI.skin.button.CalcSize(TempContent.Of(text)).x));

        /// <summary>状態で切り替わる 2 つの文言の、どちらも入りきる幅(<see cref="FitButtonWidth(float, string)"/>)。</summary>
        internal static float FitButtonWidth(float minWidth, string text, string otherText) =>
            FitButtonWidth(FitButtonWidth(minWidth, text), otherText);

        /// <summary>
        /// ジョブオーバーレイの 1 行（進捗バー＋キャンセルボタン）を描画し、キャンセルが押されたら true を返す。
        /// button = ボタンの文言とツールチップ(null = 「キャンセル」)。
        /// 書き出し・自動調整の解析中・証拠待ちで共通。キャンセル処理は呼び出し側が行う
        /// （どの処理も GUILayout を呼ばないので、後ろの Space の後で行ってもコントロール列は変わらない）。
        /// </summary>
        internal static bool DrawJobProgressRow(float progress, string label, GUIContent button = null) {
            EditorGUILayout.Space(2);
            var rect = EditorGUILayout.GetControlRect(false, JobProgressBarHeight);
            EditorGUI.ProgressBar(rect, progress, label);
            bool cancel = GUILayout.Button(button ?? TempContent.Of(Localization.Cancel, Localization.CancelActionTooltip),
                GUILayout.Height(JobCancelButtonHeight));
            EditorGUILayout.Space(2);
            return cancel;
        }

        /// <summary>
        /// リセットの確認の文。レシピに結び付いていれば、次の自動保存でレシピも空になり、登録したアバターの色替えも消えることを足す。
        /// internal はテストが確認の画面を出さずに文を見るため。
        /// </summary>
        internal static string ResetConfirmMessage(IrocaRecipe bound) =>
            bound == null
                ? Localization.ResetSessionConfirm
                : Localization.ResetSessionConfirm + "\n\n" + string.Format(Localization.ResetSessionBoundRecipeFormat, bound.name);

        /// <param name="jobBlocking">
        /// ジョブ実行中か。ヘッダー自体は DisabledScope の外に置く（言語切替・クレジットは
        /// ジョブ中でも安全で、むしろ待ち時間に触れて困らない）が、セッション状態を破壊的に
        /// 書き換えるリセットだけはここで無効化する。
        /// </param>
        private void DrawHeader(bool jobBlocking) {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            EnsureZoneListCache();
            int current = (int)Localization.CurrentLanguage;
            // 3 つ並べると右のボタン(リセット・マニュアル・クレジット)が窓の外へ押し出される狭い窓では、言語を 1 つのボタンの
            // 選択肢にする(2026-11-27。340pt の窓で「クレジット」が押せなかった)。
            bool compact = position.width < LanguageToolbarWidth() + HeaderRightButtonsWidth();
            int next = compact
                ? EditorGUILayout.Popup(current, s_languageLabels, EditorStyles.toolbarPopup,
                    GUILayout.Width(LanguagePopupWidth()))
                : GUILayout.Toolbar(current, s_languageLabels, EditorStyles.toolbarButton,
                    GUILayout.Width(LanguageToolbarWidth()));
            if (compact) {
                // 選択肢のボタンにもツールチップを付ける(イベントを取らない透明なラベルを重ねる)。
                GUI.Label(GUILayoutUtility.GetLastRect(), TempContent.Of("", Localization.LanguageToolbarTooltip), GUIStyle.none);
            }
            if (next != current) {
                Localization.CurrentLanguage = (LanguageMode)next;
                Localization.SaveLanguagePreference();
                Repaint();
            }

            GUILayout.FlexibleSpace();

            // 現在のテクスチャの編集内容（ゾーン・色・処理設定・マスク）を初期状態へ戻す逃げ道。
            // 確認ダイアログを挟み、Undo 登録するので誤操作しても「元に戻す」で復元できる。
            // ジョブ実行中は無効化する: エクスポート/自動調整の完了時 apply がリセット後の
            // セッションへ書き戻し、状態不整合を生み得るため。
            using (new EditorGUI.DisabledScope(SourceTexture == null || jobBlocking)) {
                if (GUILayout.Button(TempContent.Of(Localization.ResetSession, Localization.ResetSessionTooltip),
                        EditorStyles.toolbarButton, GUILayout.ExpandWidth(false))) {
                    if (EditorUtility.DisplayDialog(
                            Localization.Confirm, ResetConfirmMessage(BoundRecipe), Localization.ResetSession, Localization.Cancel)) {
                        // ゾーンの数が変わるので、追加・削除と同じく次の Layout で行う(ProcessPendingZoneChanges)。この場で
                        // 行うと、同じイベントの残りが Layout と違う数のカードを描く。
                        _pendingReset = true;
                        Repaint();
                    }
                }
            }
            // 編集内容を消すリセットを、よく押すマニュアルと隣り合わせにしない(押し間違えを減らす。2026-11-18)。
            GUILayout.Space(ResetButtonGap);

            if (GUILayout.Button(TempContent.Of(Localization.Manual, Localization.ManualTooltip), EditorStyles.toolbarButton, GUILayout.ExpandWidth(false))) {
                IrocaManual.Open();
            }

            if (GUILayout.Button(TempContent.Of(Localization.Credit, Localization.CreditTooltip), EditorStyles.toolbarButton, GUILayout.ExpandWidth(false))) {
                if (EditorUtility.DisplayDialog(Localization.CreditTitle, Localization.CreditBody,
                        Localization.CreditOpenList, Localization.CreditClose)) {
                    Application.OpenURL(Localization.CreditsUrl);
                }
            }

            EditorGUILayout.EndHorizontal();
        }

        // ツールバーのリセットと、その右のマニュアルとの間隔。ボタンの間隔(数 px)より十分広く、離れたまとまりに見える幅。
        private const float ResetButtonGap = 16f;

        private static float s_languageToolbarWidth;

        /// <summary>
        /// 言語の切り替えボタン(3 つ)の幅。GUILayout.Toolbar はボタンを「いちばん長い文言」の幅でそろえるので、
        /// 表示中の言語の文言だけで測ると、日本語(「自動 (Auto)」が最長)と英語(「English」が最長)で
        /// ボタンの大きさと右に並ぶボタンの位置が変わっていた。両方の言語の文言のうち最長のものでそろえる。
        /// 書体は変わらないので 1 回だけ測る。OnGUI の中で呼ぶ。
        /// </summary>
        private static float LanguageToolbarWidth() {
            if (s_languageToolbarWidth > 0f) {
                return s_languageToolbarWidth;
            }
            var style = EditorStyles.toolbarButton;
            float button = 0f;
            foreach (var label in new[] {
                         Localization.LangAutoJapanese, Localization.LangAutoEnglish,
                         Localization.LangJapanese, Localization.LangEnglish }) {
                button = Mathf.Max(button, Mathf.Ceil(style.CalcSize(TempContent.Of(label)).x));
            }
            // ボタンの間の余白は GUILayout.Toolbar の測り方と同じ(隣り合う余白の大きい方。最後は右の余白)。
            float margins = Mathf.Max(style.margin.right, style.margin.left) * 2f + style.margin.right;
            s_languageToolbarWidth = button * 3f + margins;
            return s_languageToolbarWidth;
        }

        /// <summary>
        /// 狭い窓で言語を選ぶボタン(選択肢)の幅。両方の言語の文言のうち最長のものと、開く印の分。OnGUI の中で呼ぶ。
        /// </summary>
        private static float LanguagePopupWidth() {
            var style = EditorStyles.toolbarPopup;
            float w = 0f;
            foreach (var label in new[] {
                         Localization.LangAutoJapanese, Localization.LangAutoEnglish,
                         Localization.LangJapanese, Localization.LangEnglish }) {
                w = Mathf.Max(w, Mathf.Ceil(style.CalcSize(TempContent.Of(label)).x));
            }
            return w;
        }

        /// <summary>
        /// ツールバーの右のボタン(リセット・マニュアル・クレジット)と間の空きの幅。表示中の言語の文言で測る。
        /// </summary>
        private static float HeaderRightButtonsWidth() {
            var style = EditorStyles.toolbarButton;
            float w = ResetButtonGap + style.margin.horizontal * 3f + EditorStyles.toolbar.padding.horizontal;
            foreach (var label in new[] { Localization.ResetSession, Localization.Manual, Localization.Credit }) {
                w += Mathf.Ceil(style.CalcSize(TempContent.Of(label)).x);
            }
            return w;
        }

        /// <summary>
        /// 元テクスチャが選ばれ、かつ画素を読める状態か（＝手順①が済んでいるか）。
        /// </summary>
        private bool StepTextureDone => CanReadSource(SourceTexture);

        /// <summary>
        /// 有効なゾーンが 1 つ以上あるか（無ければ「スポイトで変えたい色を選ぶ」から始める）。
        /// シーンへのライブプレビュー（PublishLivePreviewTarget）の可否にも使う。案内の都合で条件を
        /// 変えるときは、そちらへの影響も確認すること。
        /// </summary>
        private bool HasEnabledZone {
            get {
                var list = Session?.zones;
                if (list == null) {
                    return false;
                }
                for (int i = 0; i < list.Count; i++) {
                    if (list[i] != null && list[i].enabled) {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// 色替えの指定が済んでいるか（＝手順②が済んでいるか）。
        /// 有効なゾーンのどれかで、サンプルカラーと変更先カラーの両方が指定済みであること。
        /// 変更先が既定の白のままだと、選んだ所が白っぽくなるだけで色替えは済んでいない
        /// （以前はサンプルカラーだけで ✓ を付け、案内もそこで終わっていた）。
        /// プレビューの右クリックの案内（PreviewView.DrawIdleRow）を出し始める条件にも使う。
        /// </summary>
        internal bool StepZonesDone {
            get {
                var list = Session?.zones;
                if (list == null) {
                    return false;
                }
                for (int i = 0; i < list.Count; i++) {
                    var z = list[i];
                    if (z != null && z.enabled && z.HasSampleColor && z.HasTargetColor) {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// 「次に何をすればよいか」の 1 行案内。色を選ぶ → 変更先カラーを選ぶ → 自動調整（任意）の順に進み、
        /// 済んだら消える（常設の帯でプレビューの高さを奪い続けないため）。
        /// 自動調整は変更先の明るさも入力に取る（模様保持の導出）ので、変更先の後に案内する。
        /// null なら何も描かない。
        /// </summary>
        // DrawTextureField が描いている案内の文面（NextStepHint の結果を Layout ごとに取り直す）。
        [System.NonSerialized] private string _nextStepHint;
        // DrawTextureField がマスクを戻せなかった帯を出しているか（Layout ごとに取り直す）。
        [System.NonSerialized] private bool _showMaskUndoTooOld;
        // Read/Write の案内と、辺が 8192 を超える元画像の案内を出すか(文面)。どちらも原本を読めたかで決まり、読み込みは
        // どのイベントでも進む。Layout のときに決めて覚え、同じフレームのほかのイベントはそれで描く。
        [System.NonSerialized] private bool _showReadWriteError;
        [System.NonSerialized] private string _largeSourceNoticeText;
        // 元ファイルを開けない(ほかのアプリがつかんでいる)案内を出すかと、取り込み済みテクスチャの画素で代えられているか(文面)。
        // これも原本の読み込みで決まるので、Layout のときに決めて覚える。
        [System.NonSerialized] private bool _showSourceLocked;
        [System.NonSerialized] private bool _sourceLockedHasPixels;

        /// <summary>
        /// マスクを戻せない版まで Undo して、ゾーンと設定だけが戻り、マスクは新しいままか(窓の帯で知らせる)。
        /// internal は WindowUndoTests が見るため。
        /// </summary>
        internal bool MaskUndoTooOld => _editing != null && _editing.MasksNewerThanDocument;

        private string NextStepHint() {
            if (!StepTextureDone) {
                return null;               // テクスチャ欄の HelpBox が案内済み
            }
            if (!HasEnabledZone) {
                return Localization.NextStepAddZone;
            }

            // 手順の途中のゾーンを、最後に足したもの（リストの下）から探す。2 色目を足したときに、
            // そのゾーンの次の一手を案内するため。
            var list = Session.zones;
            for (int i = list.Count - 1; i >= 0; i--) {
                var z = list[i];
                if (z == null || !z.enabled) {
                    continue;
                }
                string name = string.IsNullOrEmpty(z.name) ? Localization.UnnamedZone : z.name;
                if (!z.HasSampleColor) {
                    return string.Format(Localization.NextStepPickColorFormat, name);
                }
                if (!z.HasTargetColor) {
                    return string.Format(Localization.NextStepPickTargetFormat, name);
                }
                if (IsUntunedNewZone(z)) {
                    return string.Format(Localization.NextStepAutoTuneFormat, name);
                }
            }
            return null;
        }

        /// <summary>
        /// UI で作ったままの範囲設定か（自動調整も許容範囲の手直しもしていない）。
        /// 自動調整はこのウィンドウで走らせれば由来が残る。ウィンドウを開き直した後は由来が無いので、
        /// 自動調整が書くもの（内部サンプル・初期値以外の許容範囲）で見分ける。
        /// </summary>
        internal bool IsUntunedNewZone(ColorZone z) {
            if (!string.IsNullOrEmpty(AutoTuneProvenance(z.id))) {
                return false;
            }
            if (z.extraSamples != null && z.extraSamples.Count > 0) {
                return false;
            }
            return Mathf.Approximately(z.tolerance, EditingSession.NewZoneInitialTolerance);
        }

        // 英語表示の AI 翻訳のお知らせを出すか。Layout のときに決め、同じフレームの Repaint もそれで描く
        // (ヘッダーで言語を切り替えたフレームに、Layout と Repaint で並ぶ要素が食い違わないように)。
        [System.NonSerialized] private bool _showTranslationNotice;

        // 英語表示の AI 翻訳のお知らせ(閉じるまで出す。Localization.ShowEnglishTranslationNotice)。
        // エディタを止めるダイアログはやめ、ウィンドウの上部に閉じられる帯で出す。出すかどうかは DrawClosableNotices が決める。
        private void DrawTranslationNotice() {
            EditorGUILayout.HelpBox(Localization.EnglishTranslationNotice, MessageType.Info);
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            // テクスチャ欄は変更の検出(プレビューの作り直し)に囲まれているので、閉じるだけでは立てない。
            bool changed = GUI.changed;
            if (GUILayout.Button(TempContent.Of(Localization.EnglishTranslationNoticeClose,
                    Localization.EnglishTranslationNoticeCloseTooltip), GUILayout.ExpandWidth(false))) {
                Localization.CloseEnglishTranslationNotice();
            }
            GUI.changed = changed;
            EditorGUILayout.EndHorizontal();
        }

        // 設定列の開閉だけの折りたたみ。開閉は保存する内容(レシピの JSON)を変えないので、立った GUI.changed を戻す。設定列は
        // ChangeCheck で囲まれていて、立ったままだと開閉のたびにプレビューの作り直しと保存の試み(全マスクの符号化)が走っていた
        // (ArmedToggleButton と同じ)。
        private static bool FoldoutHeaderGroupKeepingChanged(bool open, GUIContent content) {
            bool changed = GUI.changed;
            open = EditorGUILayout.BeginFoldoutHeaderGroup(open, content);
            GUI.changed = changed;
            return open;
        }

        private static bool FoldoutKeepingChanged(bool open, GUIContent content) {
            bool changed = GUI.changed;
            open = EditorGUILayout.Foldout(open, content, true);
            GUI.changed = changed;
            return open;
        }

        // テクスチャ欄で選んだテクスチャ(次の Layout で切り替える)。外す(null)こともあるので、選んだかどうかは別の印で持つ。
        [System.NonSerialized] private bool _pendingSourceTextureSet;
        [System.NonSerialized] private Texture2D _pendingSourceTexture;

        /// <summary>
        /// テクスチャ欄で選んだテクスチャへ、次の Layout で切り替える。欄はドラッグ＆ドロップ・ピッカーの選択のイベントの途中で値を
        /// 返すので、その場で切り替えると、同じイベントの残りを別のテクスチャの編集内容(ゾーンの数など)で並べることになり、Layout で
        /// 並べた要素と食い違って IMGUI がエラーを出す。
        /// </summary>
        private void RequestSourceTextureSwitch(Texture2D tex) {
            _pendingSourceTexture = tex;
            _pendingSourceTextureSet = true;
            Repaint();
        }

        // OnGUI の先頭で呼ぶ。Layout のときだけ切り替える。
        private void ProcessPendingSourceTextureSwitch() {
            if (Event.current.type != EventType.Layout) {
                return;
            }
            if (_pendingRecipeBind != null) {
                var recipe = _pendingRecipeBind;
                _pendingRecipeBind = null;
                BindToRecipe(recipe);
                ReleaseZoneFields();
            }
            if (!_pendingSourceTextureSet) {
                return;
            }
            var tex = _pendingSourceTexture;
            _pendingSourceTextureSet = false;
            _pendingSourceTexture = null;
            if (tex != SourceTexture) {
                SwitchSourceTexture(tex, interactive: true);
                // ゾーンの並びが替わった。名前欄・色の窓の入力先を、描く前に手放す。
                ReleaseZoneFields();
            }
        }

        private void DrawTextureField() {
            EditorGUILayout.Space(4);
            // 見出し「① 元テクスチャ」をテクスチャ欄のラベルにして 1 行にする(2026-11-18。以前は見出しの行と
            // 「テクスチャ」の欄で 2 行使い、設定列とプレビューの高さを 1 行ぶん奪っていた)。
            // 済んだ手順に ✓ を付ける。番号だけでは「どこまで進んだか」が分からず、
            // テクスチャを入れた瞬間に導入ヒントが消えて案内が途切れていた。
            var heading = TempContent.Of(
                Localization.StepPrefixTexture + Localization.SourceTexture
                + (StepTextureDone ? Localization.StepDoneMark : ""),
                Localization.TextureTooltip);
            // 1 行高に固定する。Texture2D の ObjectField は既定で 64px のサムネイル枠になり、
            // 右端の小さな枠のために行の左側が 3 行ぶん空いて、下の設定列とプレビューの
            // 高さを恒常的に奪っていた。絵はプレビューで見えるのでここでは名前だけで足りる。
            var row = EditorGUILayout.GetControlRect(true, EditorGUIUtility.singleLineHeight);
            // ラベルの列は見出しが入りきる幅まで広げる(英語の見出しは既定のラベル幅より長いことがある)。
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Max(prevLabelWidth,
                Mathf.Ceil(EditorStyles.boldLabel.CalcSize(heading).x) + 4f);
            var field = EditorGUI.PrefixLabel(row, heading, EditorStyles.boldLabel);
            EditorGUIUtility.labelWidth = prevLabelWidth;

            // 開いているときは右端に「閉じる」を置く。何も開いていない状態へ戻すと、Scene でモデルをクリックするだけで
            // 次のテクスチャが開く(2026-11-23。以前は欄を選んで Delete を押すか、ピッカーで None を選ぶしかなかった)。
            var shownTex = _pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture;
            var closeRect = default(Rect);
            if (shownTex != null) {
                var closeContent = TempContent.Of(Localization.CloseTexture, Localization.CloseTextureTooltip);
                float closeW = Mathf.Ceil(EditorStyles.miniButton.CalcSize(closeContent).x);
                closeRect = new Rect(field.xMax - closeW, field.y, closeW, field.height);
                field.xMax -= closeW + 2f;
            }

            bool changedBefore = GUI.changed;
            var newTex = (Texture2D)EditorGUI.ObjectField(field, shownTex, typeof(Texture2D), false);
            if (shownTex != null
                && GUI.Button(closeRect, TempContent.Of(Localization.CloseTexture, Localization.CloseTextureTooltip),
                              EditorStyles.miniButton)) {
                newTex = null;
            }

            // 開始点が分かりにくいので、テクスチャ未設定時だけ一連の流れを案内する。
            if (SourceTexture == null) {
                EditorGUILayout.HelpBox(Localization.WorkflowHint, MessageType.Info);
            }
            if (newTex != (_pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture)) {
                RequestSourceTextureSwitch(newTex);
                // 切り替えは次の Layout。今の編集の変更ではないので、プレビューの作り直しと保存の合図を出さない。
                GUI.changed = changedBefore;
            }

            // 保存と読み込みの失敗は Console だけでは気づけないので、直るまで出す。
            if (_lastSaveFailed) {
                EditorGUILayout.HelpBox(Localization.EditSaveFailedBanner, MessageType.Error);
            }
            if (SessionLoadFailed || (_maskView != null && _maskView.MaskLoadFailed)) {
                EditorGUILayout.HelpBox(Localization.EditLoadFailedBanner, MessageType.Warning);
            }
            // マスクを戻せない版まで Undo した(ゾーンと設定だけが戻った)。通知は数秒で消え、その状態が自動保存されるので、マスクを
            // 新しい版にする(塗る・読み込む)か、戻せる版へ Redo するまで出す。出すかどうかは Layout のときに決める(同じフレームの
            // ほかのイベントと高さをそろえる)。
            if (Event.current.type == EventType.Layout) {
                _showMaskUndoTooOld = MaskUndoTooOld;
            }
            if (_showMaskUndoTooOld) {
                EditorGUILayout.HelpBox(Localization.MaskUndoTooOldBanner, MessageType.Warning);
            }

            // どのレシピにも結び付いていないと、編集はレシピ(シーンのプレビューとアップロード)に入らない。
            if (_unboundRecipeCount >= 2) {
                EditorGUILayout.HelpBox(string.Format(Localization.UnboundRecipesFormat, _unboundRecipeCount), MessageType.Warning);
            } else if (_unboundRecipeCount == 1 && _unboundSingleRecipe != null) {
                // 1 つだけなのに結び付いていない = 結び付いていたレシピが消えたなど。ひとりでには結び付けず、選んでもらう。
                if (NoticeBox.Draw(string.Format(Localization.UnboundSingleRecipeFormat, _unboundSingleRecipe.name), MessageType.Warning,
                        TempContent.Of(Localization.BindToRecipe, Localization.BindToRecipeTooltip)) == 0) {
                    _pendingRecipeBind = _unboundSingleRecipe;
                    Repaint();
                }
            }

            // Read/Write を求めるのは、原本ファイルからも画素を取れないときだけ（PSD/TGA 等）。
            // PNG/JPG は原本を直接読めるので、インポート設定を書き換える必要はない。
            // 出すかどうかは Layout のときに決める。読めるかの答えは、別スレッドの読み込みが終わった所で変わる(PSD は
            // 「読み込み中」→「読めない」)。Layout と Repaint の間で変わると、同じフレームでコントロールの数が食い違い、
            // IMGUI のエラー(Getting control N's position…)になる。ほかのイベントで答えが変わっていたら、描き直しを頼む
            // (読み込みの結果をここで受け取ると、読み終えた知らせ(再描画の依頼)は出ない)。
            bool unreadable = SourceTexture != null && !CanReadSource(SourceTexture);
            // 元ファイルを開けずにいる(ほかのアプリがつかんでいるなど)。読めないのは Read/Write のせいではないので、Read/Write の
            // 案内の代わりに、開けないことを知らせる(開けるようになれば自分で読み直す)。読んだ後でないと分からないので、
            // 上の CanReadSource の後で聞く。
            bool sourceLocked = SourceTexture != null && _previewView != null && _previewView.SourceFileLocked(SourceTexture);
            bool readWriteError = unreadable && !sourceLocked;
            if (Event.current.type == EventType.Layout) {
                _showReadWriteError = readWriteError;
                _showSourceLocked = sourceLocked;
                _sourceLockedHasPixels = !unreadable;
            } else if (_showReadWriteError != readWriteError || _showSourceLocked != sourceLocked) {
                Repaint();
            }
            if (_showSourceLocked) {
                if (NoticeBox.Draw(_sourceLockedHasPixels ? Localization.SourceFileLockedUsingImported : Localization.SourceFileLockedNoPixels,
                        MessageType.Warning,
                        TempContent.Of(Localization.SourceFileReload, Localization.SourceFileReloadTooltip)) == 0) {
                    // 読み直しは、描画が終わってから(下の Read/Write のボタンと同じ理由。案内の出入りが Layout と食い違わないように)。
                    var texture = SourceTexture;
                    EditorApplication.delayCall += () => {
                        if (this == null || texture == null || _previewView == null) {
                            return;
                        }
                        if (!_previewView.RetryLockedSource(texture)) {
                            ShowNotification(new GUIContent(Localization.SourceFileStillLocked));
                        }
                        Repaint();
                    };
                }
            }
            if (_showReadWriteError) {
                if (NoticeBox.Draw(Localization.ReadWriteError, MessageType.Error,
                        TempContent.Of(Localization.EnableReadWrite, Localization.EnableReadWriteTooltip)) == 0) {
                    // 確認画面と取り込み直しは、描画が終わってから行う。この場で取り込み直すと、同じイベントの残りの描画が
                    // 取り込みの通知(原本の読み直し)の後の状態で走り、案内の出入りが Layout と食い違う。
                    var texture = SourceTexture;
                    EditorApplication.delayCall += () => {
                        if (texture != null) {
                            TextureIO.EnableReadWrite(texture);
                        }
                    };
                }
            }

            // マテリアルの色の設定(メインカラー・色調補正・重ね描きなど)で、アバター上の色がテクスチャと違うとき。
            DrawMaterialColorNotice();
            DrawShadowColorNotice();

            // 次の一手。HelpBox でなく miniLabel なのは、常設の帯がプレビュー列の
            // 高さを恒常的に奪わないようにするため。手順が済めば消える。
            // 折り返しあり: ゾーン名が入って長くなり、狭いウィンドウや英語表示では 1 行に収まらない
            // （EditorGUILayout.LabelField は 1 行固定高で、折り返した 2 行目が隠れる）。
            // 上部の高さは実測しているので（_sideBySideTopHeight）、行数が変わってもレイアウトは崩れない。
            // ドラッグ中は前の文面のまま据え置く。許容範囲のスライダーを動かした瞬間に案内が消えると、
            // つまんでいるスライダーごと設定列が上へずれる。文面は Layout のときだけ決め、同じフレームの
            // Repaint と行数を揃える。
            if (Event.current.type == EventType.Layout && GUIUtility.hotControl == 0) {
                _nextStepHint = NextStepHint();
            }
            string next = _nextStepHint;
            if (!string.IsNullOrEmpty(next)) {
                GUILayout.Label(next, EditorStyles.wordWrappedMiniLabel);
            }

            // AI(Sentis + モデル)が動かない状態の知らせ。導入の案内(閉じられる)は下のお知らせの方。
            MaskSuggestSection.DrawSetupAlerts();

            DrawClosableNotices();

            EditorGUILayout.Space(4);
        }

        // ───────────── 閉じられるお知らせ(縦が足りなければ 1 行にまとめる) ─────────────
        // 対処の要る帯(保存・読み込みの失敗、レシピ未登録、Read/Write、元ファイルを開けない、マスクを戻せない、マテリアルの色・
        // 影の色)はいつも出す。急がない、閉じられるお知らせ(英語の翻訳・大きい画像・PNG のガンマ・AI の導入・更新)は、
        // 2 つ以上あって全部出すとプレビューの枠が小さくなるときだけ「お知らせ N 件（…）▸」の 1 行にまとめ、押すと全部出す。

        // 上部と中ほどの領域で分ける高さ(窓の描画領域 − 書き出し欄)。OnGUI が毎回入れる。
        [System.NonSerialized] private float _topAndMiddleH;
        // 閉じられるお知らせのどれを出すか。Layout のときに決め、同じフレームのほかのイベントもそれで描く。
        [System.NonSerialized] private bool _showPngGammaNotice;
        [System.NonSerialized] private bool _showAiSetupNotice;
        [System.NonSerialized] private bool _showUpdateNotice;
        // 閉じられるお知らせをまとめるか(Layout のときに決める)と、まとめた行の文言。
        [System.NonSerialized] private bool _closableNoticesFolded;
        [System.NonSerialized] private string _closableNoticesRowText;
        // 閉じられるお知らせを全部出したときの高さの見積もり(Layout のときに決める)。実機で高さを見るときの欄。
        [System.NonSerialized] private float _closableNoticesAllShownH;
        // この描画で閉じられるお知らせ(まとめた行を含む)が使った高さ(Repaint のときに測る)と、上部の高さと同じ描画で測った値。
        [System.NonSerialized] private float _closableNoticesDrawnH;
        [System.NonSerialized] private float _sideBySideClosableNoticesH;
        // 判断に使うプレビューの枠より上の UI の高さ。枠より上の見出しは列の幅で 1 行か 2 行になり、列の幅はお知らせを
        // まとめたかで変わる。そのときの値で決めると、まとめる → 列が広がって見出しが 1 行 → 収まる → 開く…と行き来するので、
        // 窓の幅が同じ間は測った中で高い方を使う。
        [System.NonSerialized] private float _noticeChromeAbove;
        [System.NonSerialized] private float _noticeChromeForWidth;

        // まとめた行のボタンの書体(左寄せ)。
        private static GUIStyle s_noticesRowStyle;
        private static GUIStyle s_noticesRowStyleFor;

        /// <summary>まとめているときに利用者が開いたか(Unity を閉じるまで覚える)。</summary>
        private static bool ClosableNoticesExpanded {
            get => SessionState.GetBool(IrocaPrefs.TopNoticesExpanded, false);
            set => SessionState.SetBool(IrocaPrefs.TopNoticesExpanded, value);
        }

        /// <summary>閉じられるお知らせを 1 行にまとめているか(Layout のときに決めた値)。internal はテストが見るため。</summary>
        internal bool ClosableNoticesFolded => _closableNoticesFolded;

        private void DrawClosableNotices() {
            // 大きい画像の文面は別スレッドの読み込みで変わるので、どのイベントでも見て、出す・出さないが変わったら描き直しを頼む。
            string largeText = LargeSourceNoticeText();
            if (Event.current.type == EventType.Layout) {
                _showTranslationNotice = Localization.ShowEnglishTranslationNotice;
                _largeSourceNoticeText = largeText;
                _showPngGammaNotice = PngGammaNoticeShown();
                _showAiSetupNotice = MaskSuggestSection.SetupBannerShown;
                _showUpdateNotice = UpdateNotice.BannerShown();
                DecideClosableNoticesFold();
            } else if ((largeText == null) != (_largeSourceNoticeText == null)) {
                Repaint();
            }

            bool folded = _closableNoticesFolded;
            bool expanded = !folded || ClosableNoticesExpanded;
            var group = EditorGUILayout.BeginVertical();
            if (folded) {
                var skinButton = GUI.skin.button;
                if (s_noticesRowStyle == null || s_noticesRowStyleFor != skinButton) {
                    s_noticesRowStyle = new GUIStyle(skinButton) { alignment = TextAnchor.MiddleLeft };
                    s_noticesRowStyleFor = skinButton;
                }
                string text = string.Format(_closableNoticesRowText, expanded ? "▾" : "▸");
                // 開閉は編集内容を変えないので、立った GUI.changed を戻す(テクスチャ欄は変更の検出に囲まれている)。
                bool changed = GUI.changed;
                if (GUILayout.Button(TempContent.Of(text, Localization.TopNoticesRowTooltip), s_noticesRowStyle)) {
                    ClosableNoticesExpanded = !expanded;
                    Repaint();
                }
                GUI.changed = changed;
            }
            if (expanded) {
                if (_showTranslationNotice) {
                    DrawTranslationNotice();
                }
                if (_largeSourceNoticeText != null) {
                    DrawTextureNotice(LargeSourceDismissedKeyPrefix, _largeSourceNoticeText, MessageType.Warning,
                        Localization.LargeSourceDismissTooltip);
                }
                if (_showPngGammaNotice) {
                    DrawTextureNotice(IrocaPrefs.PngGammaDismissedPrefix, string.Format(Localization.PngGammaNoticeFormat, _gammaValue),
                        MessageType.Warning, Localization.PngGammaDismissTooltip);
                }
                // AI(Sentis + モデル)の準備状況。未準備のときだけ非モーダルの帯で案内する
                // （起動時モーダルの置き換え。導入・ダウンロードの導線をここへ集約した）。
                if (_showAiSetupNotice) {
                    MaskSuggestSection.DrawSetupBanner();
                }
                // 新しい版のお知らせ。更新は VCC / ALCOM に任せ、ここでは知らせて手順へ案内するだけ。
                if (_showUpdateNotice) {
                    UpdateNotice.DrawBanner();
                }
            }
            EditorGUILayout.EndVertical();
            if (Event.current.type == EventType.Repaint) {
                _closableNoticesDrawnH = group.height;
            }
        }

        /// <summary>
        /// 閉じられるお知らせを 1 行にまとめるかを決める(Layout のときだけ呼ぶ)。全部出したと仮定した高さで、横並びのプレビューの枠が
        /// お知らせ無しのときより小さくなるかを見る(<see cref="NoticeBox.ShouldCollapse"/>)。今まとめているかに依らないよう、
        /// お知らせ無しの上部の高さは「測った上部の高さ − 同じ描画でお知らせが使った高さ」、全部出した高さは見積もりで出す。
        /// プレビューを本体に描かないとき(縦並び・切り出し中・テクスチャ無し)はまとめない。
        /// </summary>
        /// <summary>
        /// 閉じられるお知らせを 1 つも出さないときの、横並びの中ほどの領域(プレビューのカラム)の高さ。
        /// <paramref name="topAndMiddleH"/> = 窓の描画領域 − 書き出し欄、<paramref name="measuredTop"/> = 測った上部の高さ、
        /// <paramref name="measuredNoticesH"/> = 同じ描画でお知らせ(まとめた行を含む)が使った高さ。まとめていても開いていても、
        /// 上部の高さはお知らせの分だけ違うので同じ答えになる(まとめる判断の入力が、まとめたかで変わらない)。
        /// internal はテストが見るため。
        /// </summary>
        internal static float ColumnHeightWithoutClosableNotices(float topAndMiddleH, float measuredTop, float measuredNoticesH)
            => topAndMiddleH - (measuredTop - measuredNoticesH);

        private void DecideClosableNoticesFold() {
            _closableNoticesFolded = false;
            _closableNoticesRowText = null;
            _closableNoticesAllShownH = 0f;
            int count = (_showTranslationNotice ? 1 : 0) + (_largeSourceNoticeText != null ? 1 : 0) + (_showPngGammaNotice ? 1 : 0)
                        + (_showAiSetupNotice ? 1 : 0) + (_showUpdateNotice ? 1 : 0);
            // 1 つだけならまとめない(見積もりも要らない。Layout ごとに通るので、ほとんどの描画はここで終わる)。
            if (count < 2) {
                return;
            }
            float w = position.width;
            float colW = NoticeBox.ColumnWidth();
            float allH = 0f;
            var names = new System.Collections.Generic.List<string>(count);
            if (_showTranslationNotice) {
                names.Add(Localization.TopNoticeNameTranslation);
                allH += NoticeBox.HelpBoxHeight(Localization.EnglishTranslationNotice, MessageType.Info, w) + NoticeBox.ButtonLineHeight();
            }
            if (_largeSourceNoticeText != null) {
                names.Add(Localization.TopNoticeNameLargeSource);
                allH += NoticeBox.Height(_largeSourceNoticeText, MessageType.Warning, colW, 1, w);
            }
            if (_showPngGammaNotice) {
                names.Add(Localization.TopNoticeNamePngGamma);
                allH += NoticeBox.Height(string.Format(Localization.PngGammaNoticeFormat, _gammaValue), MessageType.Warning, colW, 1, w);
            }
            if (_showAiSetupNotice) {
                names.Add(Localization.TopNoticeNameAiSetup);
                allH += MaskSuggestSection.SetupBannerHeight(w);
            }
            if (_showUpdateNotice) {
                names.Add(Localization.TopNoticeNameUpdate);
                allH += UpdateNotice.BannerHeight(w);
            }
            _closableNoticesAllShownH = allH;

            bool fold = false;
            if (DrawsPreviewInWindow && SourceTexture != null && _sideBySideTopHeight > 1f
                && _previewView != null && _previewView.ChromeAboveViewport > 0f) {
                if (!Mathf.Approximately(_noticeChromeForWidth, w)) {
                    _noticeChromeForWidth = w;
                    _noticeChromeAbove = 0f;
                }
                _noticeChromeAbove = Mathf.Max(_noticeChromeAbove, _previewView.ChromeAboveViewport);
                float columnH = ColumnHeightWithoutClosableNotices(_topAndMiddleH, _sideBySideTopHeight, _sideBySideClosableNoticesH);
                PreviewView.SquareFitSides(columnH, w - IrocaUiConsts.Layout.LeftColumnMin, _noticeChromeAbove,
                    out float byHeight, out float byWidth);
                fold = NoticeBox.ShouldCollapse(count, allH, byHeight, byWidth);
            }
            _closableNoticesFolded = fold;
            // {2}(▸ か ▾)は描くときに入れる。
            _closableNoticesRowText = fold
                ? string.Format(Localization.TopNoticesRowFormat, count, string.Join(Localization.TopNoticesNameSeparator, names), "{0}")
                : null;
        }

        // 作業中の Unity が原本 1 画素あたりに使うメモリの目安(バイト)。2026-10-11 の実測で、16K の通し
        // (取り込み〜色替え〜書き出し〜NDMF)のピークが約 25GB、8K のプレビュー相当の繰り返しが約 6GB だった。
        private const double SourceBytesPerPixel = 96.0;
        private const string LargeSourceDismissedKeyPrefix = IrocaPrefs.LargeSourceDismissedPrefix;

        // ───────────── 「閉じる」付きの、テクスチャごとの案内 ─────────────
        // 閉じると、そのテクスチャでは Unity を閉じるまで出さない(上部の高さを奪い続けないため)。覚えは SessionState で、
        // 鍵は案内ごとの接頭辞 + テクスチャのパス。大きな画像・PNG のガンマ・マテリアルの色・影の色の 4 つが使う。

        /// <summary>この案内を、いまのテクスチャで閉じてあるか。</summary>
        private bool TextureNoticeDismissed(string keyPrefix)
            => SessionState.GetBool(keyPrefix + CurrentTexturePath(SourceTexture), false);

        /// <summary>
        /// 「閉じる」付きの案内を描く(閉じてあるかは、呼ぶ側が <see cref="TextureNoticeDismissed"/> で先に見る)。
        /// 「閉じる」を押したら覚える。追加のボタン(<paramref name="extra"/>)は「閉じる」の前に並べ、押されたらその番号を返す
        /// (押されていない・「閉じる」を押したときは -1)。
        /// </summary>
        private int DrawTextureNotice(string keyPrefix, string text, MessageType type, string dismissTooltip,
            params GUIContent[] extra) {
            var buttons = new GUIContent[extra.Length + 1];
            extra.CopyTo(buttons, 0);
            buttons[extra.Length] = TempContent.Of(Localization.LargeSourceDismiss, dismissTooltip);
            int pressed = NoticeBox.Draw(text, type, buttons);
            if (pressed != extra.Length) {
                return pressed;
            }
            SessionState.SetBool(keyPrefix + CurrentTexturePath(SourceTexture), true);
            return -1;
        }

        /// <summary>
        /// 辺が 8192 を超える元画像を開いたときの案内(<see cref="WorkingResolution.ExceedsLimit"/>)の文面(出さないなら null)。
        /// 編集・プレビュー・非破壊の登録は取り込み後の寸法で処理するので、元の解像度で処理する書き出しとは色がわずかに違い得る。
        /// 書き出しは元ファイルの解像度で処理するので、書き出すときはメモリを多く使う。取り込みで小さくならない
        /// (Max Size が元以上)なら編集中から元の解像度で処理する。16K では PC の搭載量を超え得るため、使う量の
        /// 目安と搭載量を並べて開いた時点で知らせる。
        /// 閉じると、そのテクスチャでは Unity を閉じるまで出さない(上部の高さを奪い続けないため)。
        /// 出すかどうかと文面は DrawClosableNotices が Layout のときに決める(別スレッドの読み込みが Layout と Repaint の間に
        /// 終わると、同じフレームでコントロールの数が食い違う)。
        /// </summary>
        private string LargeSourceNoticeText() {
            if (SourceTexture == null || _previewView == null) {
                return null;
            }
            // Play 中のリロード直後で原本の読み直しを待っている間は、案内のために読まない。
            if (_previewView.SourceLoadDeferred) {
                return null;
            }
            // 別スレッドで読んでいる間は待たない(読み終えた後の再描画で出す)。
            if (_previewView.PollSource(SourceTexture) != SourceState.Ready) {
                return null;
            }
            if (!_previewView.TryGetTrueSourcePixels(SourceTexture, out _, out int ww, out int wh)) {
                return null;
            }
            // 元ファイルの寸法。取り込み済みテクスチャから読んでいる(PSD など)ときは、書き出しもその寸法。
            int w = ww, h = wh;
            if (_previewView.TrueSourceFromFile) {
                SourceFileSize(SourceTexture, ref w, ref h);
            }
            if (!WorkingResolution.ExceedsLimit(w, h)) {
                return null;
            }
            if (TextureNoticeDismissed(LargeSourceDismissedKeyPrefix)) {
                return null;
            }

            double needGB = (double)w * h * SourceBytesPerPixel / (1L << 30);
            // 搭載量は切り上げる。systemMemorySize は OS が使える量なので、32GB の PC でも 31.5GB 前後になる。
            double haveGB = System.Math.Ceiling(SystemInfo.systemMemorySize / 1024.0);
            if ((long)ww * wh < (long)w * h) {
                return string.Format(Localization.LargeSourceExportNoticeFormat, w, h, ww, wh, needGB, haveGB);
            }
            return string.Format(Localization.LargeSourceNoticeFormat, w, h, needGB, haveGB);
        }

        // gAMA の案内の覚え(OnGUI ごとにファイルを開かないよう、テクスチャと取り込み結果(imageContentsHash。
        // Ignore PNG file gamma を切り替えて取り込み直すと変わる)が変わったときだけ引き直す)。
        [System.NonSerialized] private Texture2D _gammaFor;
        [System.NonSerialized] private Hash128 _gammaHash;
        [System.NonSerialized] private bool _gammaNotice;
        [System.NonSerialized] private uint _gammaValue;

        /// <summary>
        /// 原本の PNG に gAMA があり(1/2.2 以外)、sRGB の印が無く、取り込みの Ignore PNG file gamma が切れているときの案内。
        /// Unity の取り込みはこのとき gAMA でアバターの色を補正するが、いろかが読むファイルの色(LoadImage も同じ)は補正前なので、
        /// 色替えの結果がアバターで見える色と少し違う。補正そのものは真似しない。
        /// ここは出すかどうかだけを返す(文面は <see cref="_gammaValue"/> から。描くのは DrawClosableNotices)。
        /// </summary>
        private bool PngGammaNoticeShown() {
            if (SourceTexture == null) {
                return false;
            }
            if (_gammaFor != SourceTexture || _gammaHash != SourceTexture.imageContentsHash) {
                _gammaFor = SourceTexture;
                _gammaHash = SourceTexture.imageContentsHash;
                _gammaNotice = false;
                string path = CurrentTexturePath(SourceTexture);
                try {
                    if (!string.IsNullOrEmpty(path) && System.IO.File.Exists(path) && AssetImporter.GetAtPath(path) is TextureImporter ti
                        && PngFileDecoder.TryReadGamma(path, out uint gamma, out bool hasSrgb)) {
                        _gammaNotice = PngFileDecoder.ImporterAppliesGamma(gamma, hasSrgb, ti.ignorePngGamma);
                        _gammaValue = gamma;
                    }
                } catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException) {
                    _gammaNotice = false;   // 読めなければ案内しない(色替えそのものは別の経路で扱う)
                }
            }
            return _gammaNotice && !TextureNoticeDismissed(IrocaPrefs.PngGammaDismissedPrefix);
        }

        // 元ファイルの寸法の覚え(案内は OnGUI ごとに通るので、取り込み設定を引くのはテクスチャか
        // 取り込み後の寸法が変わったときだけにする)。
        [System.NonSerialized] private Texture2D _fileSizeFor;
        [System.NonSerialized] private int _fileSizeImportW, _fileSizeImportH, _fileW, _fileH;

        // 元ファイルの寸法(取れなければ w, h はそのまま)。
        private void SourceFileSize(Texture2D tex, ref int w, ref int h) {
            if (_fileSizeFor != tex || _fileSizeImportW != tex.width || _fileSizeImportH != tex.height) {
                int fw = 0, fh = 0;
                string path = AssetDatabase.GetAssetPath(tex);
                if (!string.IsNullOrEmpty(path) && AssetImporter.GetAtPath(path) is TextureImporter ti) {
                    ti.GetSourceTextureWidthAndHeight(out fw, out fh);
                }
                _fileSizeFor = tex;
                _fileSizeImportW = tex.width;
                _fileSizeImportH = tex.height;
                _fileW = fw;
                _fileH = fh;
            }
            if (_fileW > 0 && _fileH > 0) { w = _fileW; h = _fileH; }
        }

        private void DrawProcessingSection() {
            processingFoldout = FoldoutHeaderGroupKeepingChanged(processingFoldout,
                TempContent.Of(Localization.Processing, Localization.ProcessingTooltip));
            if (!processingFoldout) {
                EditorGUILayout.EndFoldoutHeaderGroup();
                return;
            }

            // スライダーの範囲は Core が範囲の外の値を丸める範囲と同じ定数(RecolorValueRanges。点検 A-8)。
            edgeFeather = UndoHelper.Slider(UndoTarget,
                TempContent.Of(Localization.EdgeFeather, Localization.EdgeFeatherTooltip),
                edgeFeather, RecolorValueRanges.EdgeFeatherMin, RecolorValueRanges.EdgeFeatherMax);

            antiAliasCleanup = UndoHelper.IntSlider(UndoTarget,
                TempContent.Of(Localization.AntiAliasCleanup, Localization.AntiAliasCleanupTooltip),
                antiAliasCleanup, RecolorValueRanges.AntiAliasCleanupMin, RecolorValueRanges.AntiAliasCleanupMax);

            useDecontamination = UndoHelper.Toggle(UndoTarget,
                TempContent.Of(Localization.UseDecontamination, Localization.UseDecontaminationTooltip),
                useDecontamination);

            // 内部パラメータ（穴埋め・境界復元・α分解半径）は折りたたみの中へ。
            //
            // 以前はゾーンリスト上部の「通常 / 上級」トグルで出し分けていたが、ゾーン側にも
            // 「詳細設定」の折りたたみがあり、同じ「どこまで見せるか」の軸を 2 つの操作で
            // 制御していた（さらにプリセットの「詳細」もあって三重）。モードトグルを廃し、
            // 「畳まれた折りたたみを開く」の一段に統一する（2026-09-11 の UX 見直し）。
            EditorGUILayout.Space(2);
            processingDetailFoldout = FoldoutKeepingChanged(processingDetailFoldout,
                TempContent.Of(Localization.ProcessingDetailFoldout, Localization.ProcessingDetailFoldoutTooltip));
            if (processingDetailFoldout) {
                using (new EditorGUI.IndentLevelScope()) {
                    holeFillPasses = UndoHelper.IntSlider(UndoTarget,
                        TempContent.Of(Localization.HoleFillPasses, Localization.HoleFillPassesTooltip),
                        holeFillPasses, RecolorValueRanges.HoleFillPassesMin, RecolorValueRanges.HoleFillPassesMax);
                    holeFillMinNeighbors = UndoHelper.IntSlider(UndoTarget,
                        TempContent.Of(Localization.HoleFillMinNeighbors, Localization.HoleFillMinNeighborsTooltip),
                        holeFillMinNeighbors, RecolorValueRanges.HoleFillMinNeighborsMin, RecolorValueRanges.HoleFillMinNeighborsMax);
                    relaxedSatMin = UndoHelper.Slider(UndoTarget,
                        TempContent.Of(Localization.RelaxedSatMin, Localization.RelaxedSatMinTooltip),
                        relaxedSatMin, 0f, 0.2f);
                    // relaxedSatRamp は出さない。緩和マッチで使わなくなり、動かしても何も変わらないため。
                    // 値はプリセット・セッションの保存形式の互換のためにだけ残している(処理は読まない)。
                    using (new EditorGUI.DisabledScope(!useDecontamination)) {
                        decontaminationRadius = UndoHelper.IntSlider(UndoTarget,
                            TempContent.Of(Localization.DecontaminationRadius, Localization.DecontaminationRadiusTooltip),
                            decontaminationRadius,
                            RecolorValueRanges.DecontaminationRadiusMin, RecolorValueRanges.DecontaminationRadiusMax);
                    }
                }
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
            EditorGUILayout.Space(4);
        }
    }
}
