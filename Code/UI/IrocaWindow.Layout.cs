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

        // プレビュー側の縦オーバーフロー用。プレビュー枠はカラム高に収まるよう動的に縮む
        // (PreviewView.availableColumnHeight)が、下限(MinViewportHeight)まで縮んでも
        // 収まらない低ウィンドウではあふれるため、プレビューの列の中に ScrollView を挟んで逃がす。
        private Vector2 rightScrollPos;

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

        /// <summary>
        /// 設定とプレビューを横に並べるか(狭い窓は縦に並べ、本体にプレビューを描かない)。窓の殻(IrocaWindow.Shell)を
        /// 組んだ後は、殻が実際に並べている形を返す(幅が変わった直後の 1 回も、描く中身と並びを食い違わせない)。
        /// </summary>
        internal bool IsSideBySideLayout =>
            _shellBuilt ? !_stacked : position.width >= IrocaUiConsts.Layout.SideBySideMinWidth;

        /// <summary>
        /// 本体がプレビューを描くか: 横並びで、別ウィンドウへ切り出していないとき(<see cref="DrawPreviewColumnGUI"/>)。
        /// 縦並び・切り出し中は案内(DrawPreviewDetachedSection)だけを描く。
        /// </summary>
        private bool DrawsPreviewInWindow => IsSideBySideLayout && !IrocaPreviewWindow.IsOpen;

        /// <summary>
        /// 殻の欄(IMGUIContainer)の描画の頭で毎回呼ぶ。以前の OnGUI の頭で行っていたこと(どの欄の描画が先に来ても同じ結果になる。
        /// テクスチャの切り替えは Layout のときだけ行うので、ある欄の Layout と、同じ欄の続くイベントの間には入らない)。
        /// </summary>
        private void BeginShellGUI() {
            // 描かれている = 見えている(Scene のクリックを見る条件。IrocaWindow.SceneClick)。
            _windowShown = true;
            _maskView?.RememberActiveTarget();
            // 入力があったら、UI の版を進める(殻と別ウィンドウが描き直す。DrawStamp)。
            if (MayChangeState(Event.current.type)) {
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
        // その幅までは広げる。広げすぎるとスライダーが潰れるので、スライダー＋数値欄に
        // 最低限（SettingsFieldReserve）を残す範囲に限る。
        private static float SettingsLabelWidth(float contentWidth) {
            float byRatio = LabelWidthByRatio(contentWidth);
            float fit = Mathf.Min(MeasuredSettingsLabelWidth(), contentWidth - SettingsFieldReserve);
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

        // 設定列の実内容幅（設定列の欄の幅。UI Toolkit の ScrollView が縦バーを除いて決める）。行ごとにラベル幅を詰める判断に使う。
        [System.NonSerialized] private float _settingsContentWidth;

        // 設定列の IMGUI の欄が最後に使ったラベル幅(まだ描いていなければ 0)。
        [System.NonSerialized] private float _settingsLabelWidth;

        /// <summary>
        /// 設定列のラベル幅(ゾーンの列も加工設定と同じ幅にそろえる)。IMGUI の欄が描いた幅を使い、まだ描いていなければ列の幅の比で
        /// 決める(文字の大きさを測るのは IMGUI の描画の中だけにする)。
        /// </summary>
        internal float ZoneLabelWidth(float contentWidth) {
            if (_settingsLabelWidth > 0f) {
                return _settingsLabelWidth;
            }
            return LabelWidthByRatio(contentWidth);
        }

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
        // ゾーンの列は UI Toolkit の欄(ZoneListSection。段 4)で、この欄の上に並ぶ。
        private void DrawLeftColumnSettings() {
            DrawProcessingSection();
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

        // 設定列の開閉だけの折りたたみ。開閉は保存する内容(レシピの JSON)を変えないので、立った GUI.changed を戻す。設定列は
        // ChangeCheck で囲まれていて、立ったままだと開閉のたびにプレビューの作り直しと保存の試み(全マスクの符号化)が走っていた
        // (段 4 まであったゾーンのカードの武装ボタンと同じ)。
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
        }

        // ───────────── 閉じられるお知らせ(縦が足りなければ 1 行にまとめる) ─────────────
        // 対処の要る帯(保存・読み込みの失敗、レシピ未登録、Read/Write、元ファイルを開けない、マスクを戻せない、マテリアルの色・
        // 影の色)はいつも出す。急がない、閉じられるお知らせ(英語の翻訳・大きい画像・PNG のガンマ・AI の導入・更新)は、
        // 2 つ以上あって全部出すとプレビューの枠が小さくなるときだけ「お知らせ N 件（…）▸」の 1 行にまとめ、押すと全部出す
        // (描くのは IrocaWindow.TopSection)。

        // 上部と中ほどの領域で分ける高さ(窓の描画領域 − 書き出し欄)。殻の大きさが変わったときに入れる(IrocaWindow.Shell)。
        [System.NonSerialized] private float _topAndMiddleH;
        // 閉じられるお知らせをまとめるか(写すたびに決める)と、まとめた行の文言。
        [System.NonSerialized] private bool _closableNoticesFolded;
        [System.NonSerialized] private string _closableNoticesRowText;
        // 判断に使うプレビューの枠より上の UI の高さ。枠より上の見出しは列の幅で 1 行か 2 行になり、列の幅はお知らせを
        // まとめたかで変わる。そのときの値で決めると、まとめる → 列が広がって見出しが 1 行 → 収まる → 開く…と行き来するので、
        // 窓の幅が同じ間は測った中で高い方を使う。
        [System.NonSerialized] private float _noticeChromeAbove;
        [System.NonSerialized] private float _noticeChromeForWidth;

        /// <summary>まとめているときに利用者が開いたか(Unity を閉じるまで覚える)。</summary>
        private static bool ClosableNoticesExpanded {
            get => SessionState.GetBool(IrocaPrefs.TopNoticesExpanded, false);
            set => SessionState.SetBool(IrocaPrefs.TopNoticesExpanded, value);
        }

        /// <summary>閉じられるお知らせを 1 行にまとめているか。internal はテストが見るため。</summary>
        internal bool ClosableNoticesFolded => _closableNoticesFolded;

        /// <summary>
        /// 閉じられるお知らせを 1 つも出さないときの、横並びの中ほどの領域(プレビューのカラム)の高さ。
        /// <paramref name="topAndMiddleH"/> = 窓の描画領域 − 書き出し欄、<paramref name="measuredTop"/> = 測った上部の高さ、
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
        /// テクスチャ無し)はまとめない。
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
                && _previewView != null && _previewView.ChromeAboveViewport > 0f) {
                float w = position.width;
                if (!Mathf.Approximately(_noticeChromeForWidth, w)) {
                    _noticeChromeForWidth = w;
                    _noticeChromeAbove = 0f;
                }
                _noticeChromeAbove = Mathf.Max(_noticeChromeAbove, _previewView.ChromeAboveViewport);
                float columnH = ColumnHeightWithoutClosableNotices(_topAndMiddleH, _topMeasuredH, _sideBySideClosableNoticesH);
                PreviewView.SquareFitSides(columnH, w - IrocaUiConsts.Layout.LeftColumnMin, _noticeChromeAbove,
                    out float byHeight, out float byWidth);
                fold = NoticeBox.ShouldCollapse(count, allH, byHeight, byWidth);
            }
            _closableNoticesFolded = fold;
            // {2}(▸ か ▾)は写すときに入れる。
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
