// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    public partial class IrocaWindow {
        // 加工設定（エッジぼかし・AA クリーンアップ・境界クリーンアップ）は既定値のまま使う項目なので、
        // 既定で畳む（2026-10-04）。開いた/閉じた状態はウィンドウごとに保存される。欄は ProcessingSection(UI Toolkit)。
        [SerializeField] private bool processingFoldout = false;
        // 加工設定の内部パラメータ（穴埋め・境界復元・α分解半径）の折りたたみ。既定は閉。
        // 旧「上級モード」で出し分けていた項目をここへ移した（ProcessingSection のコメント参照）。
        [SerializeField] private bool processingDetailFoldout;

        // 加工設定の欄と、プレビューを本体に描かない間の案内の欄(殻を組むときに作る。CreateGUI を呼ばないテストでは null)。
        [System.NonSerialized] private ProcessingSection _processingSection;
        // マスクの欄(段 5b。CreateGUI を呼ばないテストでは null)。
        [System.NonSerialized] private MaskSection _maskSection;
        // プリセットの欄(段 5c。CreateGUI を呼ばないテストでは null)。
        [System.NonSerialized] private PresetsSection _presetsSection;
        [System.NonSerialized] private PreviewDetachedView _previewDetachedStacked, _previewDetachedColumn;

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

        // ジョブが始まってから、見た目(灰色・下端の帯)を出すまでの待ち(秒)。同じ画像の 2 回目からの自動調整は 0.3 秒もかからずに
        // 終わることがあり、すぐ出すとウィンドウ全体が一瞬だけ灰色になって戻る(2026-12-24 に 0.24 秒を実測)。操作は待たずに止める。
        private const double JobVisualDelaySeconds = 0.3;

        // 今のジョブを最初に見た時刻(EditorApplication.timeSinceStartup。ジョブ中でなければ 0。TickRepaintWatch が入れる)。
        [System.NonSerialized] private double _jobSeenAt;

        /// <summary>
        /// ジョブの見た目(欄の灰色・下端の帯)を出すか。<see cref="IsJobBlockingUI"/>(操作を止める判断)より少し遅れて true になる。
        /// 短いジョブでは最後まで false のまま。
        /// </summary>
        internal bool JobVisualsShown =>
            IsJobBlockingUI && _jobSeenAt > 0 && EditorApplication.timeSinceStartup - _jobSeenAt >= JobVisualDelaySeconds;

        /// <summary>
        /// 設定とプレビューを横に並べるか(狭いウィンドウは縦に並べ、本体にプレビューを描かない)。ウィンドウの殻(IrocaWindow.Shell)を
        /// 組んだ後は、殻が実際に並べている形を返す(幅が変わった直後の 1 回も、描く中身と並びを食い違わせない)。
        /// </summary>
        internal bool IsSideBySideLayout =>
            _shellBuilt ? !_stacked : position.width >= IrocaUiConsts.Layout.SideBySideMinWidth;

        /// <summary>
        /// 本体がプレビューを描くか: 別ウィンドウへ切り出しておらず、横並びか、縦並びでも高さが足りるとき
        /// (<see cref="DrawPreviewColumnGUI"/>)。描かない間は案内(PreviewDetachedView)だけを出す。
        /// </summary>
        internal bool DrawsPreviewInWindow => (IsSideBySideLayout || (_shellBuilt ? _stackedPreview : StackedPreviewFits(position.height))) && !IrocaPreviewWindow.IsOpen;

        /// <summary>
        /// プレビューの枠より上の UI の高さ(本体の列の見出しの欄。UI Toolkit が配置した値)。出していない・まだ配置されていなければ 0。
        /// 見出しの行が 1 行か 2 行か(列の幅で flex-wrap が決める)とモードの行を含む。
        /// </summary>
        private float PreviewHeaderHeight {
            get {
                if (_previewHeader == null || _previewHeader.resolvedStyle.display == UnityEngine.UIElements.DisplayStyle.None) {
                    return 0f;
                }
                float h = _previewHeader.layout.height;
                return float.IsNaN(h) ? 0f : h;
            }
        }

        /// <summary>
        /// 殻の欄(IMGUIContainer)の描画の先頭で毎回呼ぶ。以前の OnGUI の先頭で行っていたこと(どの欄の描画が先に来ても同じ結果になる。
        /// テクスチャの切り替えは Layout のときだけ行うので、ある欄の Layout と、同じ欄の続くイベントの間には入らない)。
        /// </summary>
        /// <param name="previewOnly">プレビューの欄か(<see cref="PreviewMayChangeState"/>)。</param>
        private void BeginShellGUI(bool previewOnly = false) {
            // 描かれている = 見えている(Scene のクリックを見る条件。IrocaWindow.SceneClick)。
            _windowShown = true;
            _maskView?.RememberActiveTarget();
            // 入力があったら、UI の版を進める(殻と別ウィンドウが描き直す。DrawStamp)。
            if (previewOnly ? PreviewMayChangeState(Event.current.type) : MayChangeState(Event.current.type)) {
                BumpUiState();
            }
            TrackDeferredPreview(this);
            // Ctrl+Z / Ctrl+Y は Unity 標準 Undo に統合済みのため、独自処理は不要。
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
        }

        /// <summary>
        /// プレビューの上の入力のうち、UI の版を進めるもの。ドラッグとスクロール(画像を動かす・拡大する・見比べの線・塗っている途中)は
        /// 除く: 変わるのは画像の中だけで、それぞれが <see cref="RequestPreviewRepaint"/> で描き直す。版を進めると、1 コマごとに
        /// 全部の欄を写し直していた。離したとき(MouseUp)は進める。
        /// </summary>
        internal static bool PreviewMayChangeState(EventType t) =>
            MayChangeState(t) && t != EventType.MouseDrag && t != EventType.ScrollWheel;

        // ジョブオーバーレイ 1 行（DrawJobProgressRow）の進捗バーとキャンセルボタンの高さ。
        internal const float JobProgressBarHeight = 18f;
        internal const float JobCancelButtonHeight = 22f;

        // 設定列のプレフィックスラベル幅。既定(150)のままだと狭いカラムでは
        // 「ラベル150＋スライダー最小幅＋数値フィールド」等の行最小幅がカラム幅を超え、
        // 横スクロールバーを無効化している設定列では超過分が右端で切れて
        // プレビューの下に隠れて見える。カラム幅に比例させ、行がカラム内に収まるようにする。
        // 下限 95 はラベルが読める最低限、上限 150 は Unity 既定（広いカラムでは従来どおり）。
        //
        // ただし比率だけで決めると、狭いカラムでは最長ラベルが入りきらず末尾が欠ける
        // （実キャプチャで JA「サンプル自動補正（再着色）」が閉じ括弧ごと切れ、EN は
        // "Shadow Forgiveness Sat Min" など複数が欠けていた）。設定行のラベルを実測し、
        // その幅までは広げる。広げすぎるとスライダーが押し縮められるので、スライダー＋数値欄に
        // 最低限（SettingsFieldReserve）を残す範囲に限る。
        private static float SettingsLabelWidth(float contentWidth, float measuredLabelWidth) {
            float byRatio = LabelWidthByRatio(contentWidth);
            float fit = Mathf.Min(measuredLabelWidth, contentWidth - SettingsFieldReserve);
            return Mathf.Max(byRatio, fit);
        }

        // 列の幅の比で決めたラベル幅(測る前の値。ゾーンの列も使う)。
        private static float LabelWidthByRatio(float contentWidth)
            => Mathf.Clamp(contentWidth * LabelWidthRatio, MinLabelWidth, MaxLabelWidth);

        private const float LabelWidthRatio = 0.45f;

        /// <summary>ラベル幅の下限(ラベルが読める最低限)。</summary>
        internal const float MinLabelWidth = 95f;

        // ラベル幅の上限(Unity の既定)。
        private const float MaxLabelWidth = 150f;

        // ラベルを広げてもスライダー(~60)＋数値欄(50)＋カード余白が残るようにする幅。
        private const float SettingsFieldReserve = 125f;

        // 設定列のラベル幅(列の幅と、測ったラベルの文字の幅から決めた値。まだ測れていなければ 0)。
        [System.NonSerialized] private float _settingsLabelWidth;

        /// <summary>
        /// 設定列のラベル幅(ゾーンの列・加工設定・マスク・プリセット・開発用の欄で同じ幅にそろえる)。列の幅と言語が決まって測れた
        /// 幅を使い、まだ測れていなければ列の幅の比で決める。
        /// </summary>
        internal float ZoneLabelWidth(float contentWidth) {
            if (_settingsLabelWidth > 0f) {
                return _settingsLabelWidth;
            }
            return LabelWidthByRatio(contentWidth);
        }

        /// <summary>
        /// 設定列のラベル幅を、列の中の幅と測ったラベルの文字の幅から決め直す(欄へ写す前と、列の大きさが変わったときに呼ぶ)。
        /// 変わったら true。殻を組む前・まだ測れないとき(列が配置される前)は何もしない。
        /// </summary>
        private bool UpdateSettingsLabelWidth() {
            if (_settingsScroll == null) {
                return false;
            }
            float contentWidth = _settingsScroll.contentContainer.layout.width;
            if (float.IsNaN(contentWidth) || contentWidth <= 1f) {
                return false;
            }
            float measured = MeasuredSettingsLabelWidth();
            if (measured <= 0f) {
                return false;
            }
            float labelWidth = SettingsLabelWidth(contentWidth, measured);
            if (Mathf.Approximately(_settingsLabelWidth, labelWidth)) {
                return false;
            }
            _settingsLabelWidth = labelWidth;
            return true;
        }

        // 測った幅の記録(言語ごと。文字列は Localization 由来なので言語を切り替えたときだけ測り直す)。
        [System.NonSerialized] private LanguageMode _labelWidthLang = (LanguageMode)(-1);
        [System.NonSerialized] private float _measuredLabelWidth;

        // 設定列(ゾーンカード・加工設定・マスク・プリセット)のプレフィックスラベルの最大の幅。見えない欄(_labelProbe。標準の欄と
        // 同じ書体・余白)のラベルで文字の幅を測り、ラベルの左右の余白を足す。まだ書体が決まっていない(パネルに付く前)ときは 0。
        private float MeasuredSettingsLabelWidth() {
            if (_labelWidthLang == Localization.CurrentLanguage && _measuredLabelWidth > 0f) {
                return _measuredLabelWidth;
            }
            var label = _labelProbe?.labelElement;
            if (label == null || label.panel == null) {
                return 0f;
            }
            float padding = label.resolvedStyle.paddingLeft + label.resolvedStyle.paddingRight
                + label.resolvedStyle.borderLeftWidth + label.resolvedStyle.borderRightWidth;
            if (float.IsNaN(padding)) {
                return 0f;
            }
            float max = 0f;
            void Measure(float indent, params string[] labels) {
                foreach (var s in labels) {
                    var size = label.MeasureTextSize(s, 0f, UnityEngine.UIElements.VisualElement.MeasureMode.Undefined, 0f, UnityEngine.UIElements.VisualElement.MeasureMode.Undefined);
                    if (!float.IsNaN(size.x)) {
                        max = Mathf.Max(max, Mathf.Ceil(size.x) + indent);
                    }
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
            // 字下げした行(詳細設定の中ほか)は、字下げ 1 段(15px)ぶんラベルの幅が狭い。
            Measure(ProcessingSection.IndentWidth,
                Localization.FloodFillSeedPoint, Localization.HighlightBandExpand,
                Localization.AutoHighlightSample, Localization.HoleFillPasses,
                Localization.HoleFillMinNeighbors, Localization.RelaxedSatMin,
                Localization.DecontaminationRadius);
            if (max <= 0f) {
                return 0f;
            }
            _labelWidthLang = Localization.CurrentLanguage;
            // +4: ラベルとフィールドの間に詰まって見えない程度の余白。
            _measuredLabelWidth = max + padding + 4f;
            return _measuredLabelWidth;
        }

        /// <summary>
        /// 「プレビューを別ウィンドウで開く / 前面に表示」(プレビューを本体に描かない間の案内の欄。PreviewDetachedView)。
        /// </summary>
        internal void OpenOrFocusPreviewWindow() {
            if (IrocaPreviewWindow.IsOpen) {
                IrocaPreviewWindow.FocusIfOpen();
            } else {
                IrocaPreviewWindow.Open(this);
            }
            RequestRepaint();
        }

        /// <summary>「プレビューを本体に戻す」(別ウィンドウを閉じる)。</summary>
        internal void ReattachPreviewToWindow() {
            IrocaPreviewWindow.CloseIfOpen();
            RequestRepaint();
        }

        private void DrawJobOverlay() {
            _exportView?.DrawJobOverlay();

            var run = _autoTune;
            if (run != null) {
                float pct = run.Progress;
                // 解析開始前の証拠（AI 提案セグメント）待ちは、何も表示しないと押しても無反応に見えるので、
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
        /// プレビューの右クリックの案内（PreviewView.CurrentIdleHint）を出し始める条件にも使う。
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
        /// マスクを戻せない版まで Undo して、ゾーンと設定だけが戻り、マスクは新しいままか(ウィンドウの帯で知らせる)。
        /// internal は WindowUndoTests が見るため。
        /// </summary>
        internal bool MaskUndoTooOld => _editing != null && _editing.MasksNewerThanDocument;

        /// <summary>
        /// 「次に何をすればよいか」の 1 行案内。色を選ぶ → 変更先カラーを選ぶ → 自動調整（任意）の順に進み、
        /// 済んだら文は無くなる（null）。文が無くなっても、一度出した行の場所はその場では詰めない（詰めるのはテクスチャや
        /// ウィンドウの大きさが変わったとき。理由は <see cref="RefreshNextStep"/>）。
        /// 自動調整は変更先の明るさも入力に取る（模様保持の導出）ので、変更先の後に案内する。
        /// 文に入れるゾーン名は短く切る（長い名前で何行にも折り返さないように）。切ったときだけ、全文を <paramref name="full"/> に返す。
        /// </summary>
        private string NextStepHint(out string full) {
            string hint = NextStepHintCore(out full);
            // スポイトのクリックの自動調整を待つ間は、まだゾーンが無い。前の案内のままだと、クリックが効かなかったように見える。
            if (hint != null && _pickTune?.newZone != null) {
                full = null;
                return Localization.NextStepTuningPick;
            }
            return hint;
        }

        private string NextStepHintCore(out string full) {
            full = null;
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
                string format = !z.HasSampleColor ? Localization.NextStepPickColorFormat
                    : !z.HasTargetColor ? Localization.NextStepPickTargetFormat
                    // AI が無い間は自動調整を勧めない(押しても導入の案内になるだけで、この行がいつまでも残る)。
                    : !IsUntunedNewZone(z) || !MaskSuggestSection.ToolReady ? null
                    : z.UsesMaterialSelection ? Localization.NextStepAutoTuneMaterialFormat
                    : Localization.NextStepAutoTuneFormat;
                if (format == null) {
                    continue;
                }
                string shown = ShortZoneName(name);
                if (shown != name) {
                    full = string.Format(format, name);
                }
                return string.Format(format, shown);
            }
            return null;
        }

        // 「次の手順」の文に入れるゾーン名の長さの上限(「…」を含む文字数)。
        private const int NextStepNameLength = 16;

        /// <summary>長いゾーン名を「…」で切る。internal はテストが見るため。</summary>
        internal static string ShortZoneName(string name) {
            if (name == null || name.Length <= NextStepNameLength) {
                return name;
            }
            int cut = NextStepNameLength - 1;
            // 絵文字などの 2 文字で 1 字になるものを、途中で切らない。
            if (char.IsHighSurrogate(name[cut - 1])) {
                cut--;
            }
            return name.Substring(0, cut) + "…";
        }

        /// <summary>
        /// UI で作ったままの範囲設定か（自動調整も許容範囲の手直しもしていない）。
        /// 自動調整はこのウィンドウで走らせれば由来が残る。ウィンドウを開き直した後は由来が無いので、
        /// ゾーンと一緒に保存される自動調整の目印（<see cref="ColorZone.autoTunedStamp"/>）で見分ける。目印の無い
        /// ゾーン（目印を書かない版で調整した）は、自動調整が書くもの（内部サンプル・初期値以外の許容範囲）で見分ける。
        /// </summary>
        internal bool IsUntunedNewZone(ColorZone z) {
            if (!string.IsNullOrEmpty(AutoTuneProvenance(z.id))) {
                return false;
            }
            if (!string.IsNullOrEmpty(z.autoTunedStamp)) {
                return false;
            }
            if (z.extraSamples != null && z.extraSamples.Count > 0) {
                return false;
            }
            return Mathf.Approximately(z.tolerance, EditingSession.NewZoneInitialTolerance);
        }

        // テクスチャ欄で選んだテクスチャ(次の Layout で切り替える)。外す(null)こともあるので、選んだかどうかは別のフラグで持つ。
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
            }
            if (!_pendingSourceTextureSet) {
                return;
            }
            var tex = _pendingSourceTexture;
            _pendingSourceTextureSet = false;
            _pendingSourceTexture = null;
            if (tex != SourceTexture) {
                SwitchSourceTexture(tex, interactive: true);
            }
            ApplyPendingDropMesh();
        }

        // ───────────── 閉じられるお知らせ(縦が足りなければ 1 行にまとめる) ─────────────
        // 対処の要る帯(保存・読み込みの失敗、レシピ未登録、Read/Write、元ファイルを開けない、マスクを戻せない、マテリアルの色・
        // 影の色)はいつも出す。急がない、閉じられるお知らせ(英語の翻訳・大きい画像・PNG のガンマ・AI の導入・更新)は、
        // 2 つ以上あって全部出すとプレビューの枠が小さくなるときだけ「お知らせ N 件（…）▸」の 1 行にまとめ、押すと全部出す
        // (描くのは IrocaWindow.TopSection)。

        // 上部と中ほどの領域で分ける高さ(ウィンドウの描画領域 − 書き出し欄)。殻の大きさが変わったときに入れる(IrocaWindow.Shell)。
        [System.NonSerialized] private float _topAndMiddleH;
        // 閉じられるお知らせをまとめるか(写すたびに決める)と、まとめた行の文言。
        [System.NonSerialized] private bool _closableNoticesFolded;
        [System.NonSerialized] private string _closableNoticesRowText;
        // 判断に使うプレビューの枠より上の UI の高さ。枠より上の見出しは列の幅で 1 行か 2 行になり、列の幅はお知らせを
        // まとめたかで変わる。そのときの値で決めると、まとめる → 列が広がって見出しが 1 行 → 収まる → 開く…と行き来するので、
        // ウィンドウの幅が同じ間は測った中で高い方を使う。
        [System.NonSerialized] private float _noticeChromeAbove;
        [System.NonSerialized] private float _noticeChromeForWidth;
        // まとめるかの答えと、それを決めたときの条件。書き出し欄の折りたたみを開くなど、離れた所の高さが変わっただけでお知らせが畳まれたり
        // 開いたりしないよう、条件(ウィンドウの大きさ・お知らせの顔ぶれ・言語・テクスチャ・見出しの高さ)が同じ間は答えを保つ。
        [System.NonSerialized] private bool _noticeFoldAnswer;
        [System.NonSerialized] private Vector2 _noticeFoldSize;
        [System.NonSerialized] private string _noticeFoldNames;
        [System.NonSerialized] private LanguageMode _noticeFoldLang;
        [System.NonSerialized] private Texture2D _noticeFoldTexture;
        [System.NonSerialized] private float _noticeFoldChrome;
        // 条件が変わってから答えを決めるまでの期限と、その間に決め直した回数(文を写した直後は、前の配置の高さしか測れない)。
        [System.NonSerialized] private double _noticeFoldOpenUntil;
        [System.NonSerialized] private int _noticeFoldRuns;
        private const double NoticeFoldSettleSeconds = 0.5;
        private const int NoticeFoldSettleRuns = 4;

        /// <summary>まとめているときに利用者が開いたか(Unity を閉じるまで覚える)。</summary>
        private static bool ClosableNoticesExpanded {
            get => SessionState.GetBool(IrocaPrefs.TopNoticesExpanded, false);
            set => SessionState.SetBool(IrocaPrefs.TopNoticesExpanded, value);
        }

        /// <summary>閉じられるお知らせを 1 行にまとめているか。internal はテストが見るため。</summary>
        internal bool ClosableNoticesFolded => _closableNoticesFolded;

        /// <summary>
        /// 閉じられるお知らせを 1 つも出さないときの、横並びの中ほどの領域(プレビューのカラム)の高さ。
        /// <paramref name="topAndMiddleH"/> = ウィンドウの描画領域 − 書き出し欄、<paramref name="measuredTop"/> = 測った上部の高さ、
        /// <paramref name="measuredNoticesH"/> = 同じ描画でお知らせ(まとめた行を含む)が使った高さ。まとめていても開いていても、
        /// 上部の高さはお知らせの分だけ違うので同じ答えになる(まとめる判断の入力が、まとめたかで変わらない)。
        /// internal はテストが見るため。
        /// </summary>
        internal static float ColumnHeightWithoutClosableNotices(float topAndMiddleH, float measuredTop, float measuredNoticesH)
            => topAndMiddleH - (measuredTop - measuredNoticesH);

        /// <summary>
        /// 閉じられるお知らせを 1 行にまとめるかを決める(上部へ写すたびに呼ぶ。<paramref name="names"/> = 出すお知らせの名前)。
        /// 全部出したときの高さ(まとめて隠している間も、場所を取らずに並べて測っている)で、横並びのプレビューの枠がお知らせ無しの
        /// ときより小さくなるかを見る(<see cref="NoticeBox.ShouldCollapse"/>)。今まとめているかに依らないよう、お知らせ無しの上部の
        /// 高さは「測った上部の高さ − 同じ時に測ったお知らせの高さ」で出す。プレビューを本体に描かないとき(縦並び・切り出し中・
        /// テクスチャ無し)はまとめない。決め直すのは、ウィンドウの大きさ・お知らせの顔ぶれ・言語・テクスチャが変わったときだけ
        /// (配置が落ち着くまでの少しの間は決め直す)。
        /// </summary>
        private void DecideClosableNoticesFold(System.Collections.Generic.List<string> names) {
            _closableNoticesFolded = false;
            _closableNoticesRowText = null;
            int count = names.Count;
            // 1 つだけならまとめない。
            if (count < 2) {
                return;
            }
            float allH = _closableList != null ? _closableList.layout.height : float.NaN;
            bool fold = false;
            if (!float.IsNaN(allH) && allH > 0f && DrawsPreviewInWindow && SourceTexture != null && _topMeasuredH > 1f
                && PreviewHeaderHeight > 0f) {
                float w = position.width;
                if (!Mathf.Approximately(_noticeChromeForWidth, w)) {
                    _noticeChromeForWidth = w;
                    _noticeChromeAbove = 0f;
                }
                _noticeChromeAbove = Mathf.Max(_noticeChromeAbove, PreviewHeaderHeight);
                if (NoticeFoldOpen(string.Join("\n", names))) {
                    float columnH = ColumnHeightWithoutClosableNotices(_topAndMiddleH, _topMeasuredH, _sideBySideClosableNoticesH);
                    PreviewView.SquareFitSides(columnH, w - IrocaUiConsts.Layout.LeftColumnMin, _noticeChromeAbove,
                        out float byHeight, out float byWidth);
                    _noticeFoldAnswer = NoticeBox.ShouldCollapse(count, allH, byHeight, byWidth);
                }
                fold = _noticeFoldAnswer;
            }
            _closableNoticesFolded = fold;
            // {2}(▸ か ▾)は写すときに入れる。
            _closableNoticesRowText = fold
                ? string.Format(Localization.TopNoticesRowFormat, count, string.Join(Localization.TopNoticesNameSeparator, names), "{0}")
                : null;
        }

        // お知らせをまとめるかを決め直すか(条件が変わった・変わってから配置が落ち着くまでの間)。
        private bool NoticeFoldOpen(string names) {
            double now = EditorApplication.timeSinceStartup;
            var size = ShellSize;
            var lang = Localization.CurrentLanguage;
            var tex = SourceTexture;
            if (_noticeFoldSize != size || _noticeFoldNames != names || _noticeFoldLang != lang
                || !ReferenceEquals(_noticeFoldTexture, tex) || Mathf.Abs(_noticeFoldChrome - _noticeChromeAbove) > 0.5f) {
                _noticeFoldSize = size;
                _noticeFoldNames = names;
                _noticeFoldLang = lang;
                _noticeFoldTexture = tex;
                _noticeFoldChrome = _noticeChromeAbove;
                _noticeFoldOpenUntil = now + NoticeFoldSettleSeconds;
                _noticeFoldRuns = 0;
            }
            if (now >= _noticeFoldOpenUntil && _noticeFoldRuns >= NoticeFoldSettleRuns) {
                return false;
            }
            _noticeFoldRuns++;
            return true;
        }

        // 作業中の Unity が原本 1 画素あたりに使うメモリの目安(バイト)。2026-10-11 の実測で、16K の通し
        // (取り込み〜色替え〜書き出し〜NDMF)のピークが約 25GB、8K のプレビュー相当の繰り返しが約 6GB だった。
        private const double SourceBytesPerPixel = 96.0;
        private const string LargeSourceDismissedKeyPrefix = IrocaPrefs.LargeSourceDismissedPrefix;

        // ───────────── 「閉じる」付きの、テクスチャごとの案内 ─────────────
        // 閉じると、そのテクスチャでは Unity を閉じるまで出さない(上部の高さを奪い続けないため)。閉じた記録は SessionState に持ち、
        // 鍵は案内ごとの接頭辞 + テクスチャのパス。大きな画像・PNG のガンマ・マテリアルの色・影の色の 4 つが使う
        // (閉じるのは IrocaWindow.TopSection の DismissTextureNotice)。

        /// <summary>この案内を、いまのテクスチャで閉じてあるか。</summary>
        private bool TextureNoticeDismissed(string keyPrefix)
            => SessionState.GetBool(keyPrefix + CurrentTexturePath(SourceTexture), false);

        /// <summary>
        /// 辺が 8192 を超える元画像を開いたときの案内(<see cref="WorkingResolution.ExceedsLimit"/>)の文面(出さないなら null)。
        /// 編集・プレビュー・非破壊の登録は取り込み後の寸法で処理するので、元の解像度で処理する書き出しとは色がわずかに違い得る。
        /// 書き出しは元ファイルの解像度で処理するので、書き出すときはメモリを多く使う。取り込みで小さくならない
        /// (Max Size が元以上)なら編集中から元の解像度で処理する。16K では PC の搭載量を超え得るため、使う量の
        /// 目安と搭載量を並べて開いた時点で知らせる。
        /// 閉じると、そのテクスチャでは Unity を閉じるまで出さない(上部の高さを奪い続けないため)。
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

        // gAMA の案内を出すかの記録(OnGUI ごとにファイルを開かないよう、テクスチャと取り込み結果(imageContentsHash。
        // Ignore PNG file gamma を切り替えて取り込み直すと変わる)が変わったときだけ引き直す)。
        [System.NonSerialized] private Texture2D _gammaFor;
        [System.NonSerialized] private Hash128 _gammaHash;
        [System.NonSerialized] private bool _gammaNotice;
        [System.NonSerialized] private uint _gammaValue;

        /// <summary>
        /// 原本の PNG に gAMA があり(1/2.2 以外)、sRGB チャンクが無く、取り込みの Ignore PNG file gamma が切れているときの案内。
        /// Unity の取り込みはこのとき gAMA でアバターの色を補正するが、いろかが読むファイルの色(LoadImage も同じ)は補正前なので、
        /// 色替えの結果がアバターで見える色と少し違う。補正そのものは真似しない。
        /// ここは出すかどうかだけを返す(文面は <see cref="_gammaValue"/> から。描くのは IrocaWindow.TopSection)。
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

        // 元ファイルの寸法の記録(案内は OnGUI ごとに通るので、取り込み設定を引くのはテクスチャか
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

        /// <summary>加工設定の欄を開いているか(開閉は保存する内容を変えないので、編集を知らせない)。</summary>
        internal bool ProcessingFoldout {
            get => processingFoldout;
            set {
                if (processingFoldout == value) {
                    return;
                }
                processingFoldout = value;
                RequestRepaint();
            }
        }

        /// <summary>加工設定の「詳細設定」を開いているか(表示だけ)。</summary>
        internal bool ProcessingDetailFoldout {
            get => processingDetailFoldout;
            set {
                if (processingDetailFoldout == value) {
                    return;
                }
                processingDetailFoldout = value;
                RequestRepaint();
            }
        }

        /// <summary>
        /// 加工設定の値を書く(欄の要素のコールバックから)。書く前に文書の Undo を記録し(同じ押下の中の続けた書き込みは 1 手に
        /// まとまる)、編集を知らせて UI の版を進める(ゾーンのカードの「穴埋めの余白」が押せるかも、境界クリーンアップと
        /// エッジぼかしで変わる)。ジョブの間は書かない。
        /// </summary>
        internal void WriteProcessing(System.Action<IrocaSessionState> apply) {
            if (apply == null || IsJobBlockingUI || Session == null) {
                return;
            }
            Undo.RecordObject(UndoTarget, Localization.UndoEdit);
            apply(Session);
            Editing.NotifyChanged(EditChange.Content);
            RequestRepaint();
        }
    }
}
