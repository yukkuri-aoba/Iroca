// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// マスク編集ウィンドウ(<see cref="MaskBrushWindow"/>)の中身(UI Toolkit。docs/ui-toolkit-migration.md の段 3)。
    /// **マスク編集の操作と状態はここに全部ある**のが設計上の約束で、メインウィンドウ側には入口と読み取り専用サマリしか置かない。
    ///
    /// 上から「対象(どのゾーンの) → 種類(除外/含める) → ツール(塗る/消す) → ブラシサイズ → AI 提案(プレビューの右クリック
    /// メニューで使う)の粒度と推論の状態 → 取り消し/クリア」の順。ユーザーが決める順序どおりに並べてある。
    ///
    /// 要素は作るときに一度だけ組み、状態は <see cref="Refresh"/> で写す(SetValueWithoutNotify。前と同じなら触らない)。
    /// 状態は本体のウィンドウ(<see cref="IrocaWindow"/>)の <see cref="MaskPaintView"/> にあり、ここには持たない。値を書くのは要素の
    /// 変更のコールバックから、MaskPaintView の書き込みの入口へ(IMGUI の描画の外から呼ばれるので、どれも Event.current に頼らない)。
    /// </summary>
    internal sealed class MaskBrushPalette : VisualElement {
        public const string UssClass = "iroca-brush";

        private readonly System.Func<IrocaWindow> _host;

        private readonly VisualElement _missingHost;
        private readonly HelpBox _noTexture;
        private readonly VisualElement _jobNotice;
        private readonly HelpBox _jobNoticeText;
        private readonly ScrollView _scroll;
        private readonly VisualElement _content;

        private readonly PopupField<int> _target;
        private readonly HelpBox _zoneDisabled;
        private readonly Label _layerKind;
        private readonly Button _exclude, _include, _paint, _erase;
        private readonly SliderInt _brushSize;

        private readonly VisualElement _ai;
        private readonly Label _aiHeader, _granularityLabel;
        private readonly Button[] _granularity = new Button[3];
        private readonly SegmentedBar _segments;
        private readonly HelpBox _aiPhaseBox;
        private readonly VisualElement _aiStatus;
        private readonly ProgressBar _aiProgress;
        private readonly Label _aiDecoding;
        private readonly HelpBox _aiErrorBox, _aiErrorHint;
        private readonly Button _aiRestart;
        private readonly VisualElement _recheck;
        private readonly VisualElement _downloadRow;
        private readonly ProgressBar _downloadProgress;
        private readonly Button _downloadCancel;
        private readonly HelpBox _downloadError, _recheckOk;
        private readonly Button _recheckButton;
        private readonly VisualElement _aiNotes;
        private readonly HelpBox _noZone, _floodWarning, _emptyProposal, _commitNote;
        private readonly Button _emptyProposalRestart;

        private readonly Button _undo, _clear;
        private readonly HelpBox _hint;

        // 編集対象の選択肢(-1 = 共通、0 以上 = ゾーンの番号)と、その表示名。名前は表示の書式を決める関数がここから読む。
        private readonly List<int> _targetChoices = new List<int> { -1 };
        private readonly List<string> _targetNames = new List<string>();
        private string _targetSignature;

        public MaskBrushPalette(System.Func<IrocaWindow> host) {
            _host = host;
            name = "iroca-brush";
            AddToClassList(UssClass);

            // 本体が見つからないとき(案内と「いろかを開く」)。
            _missingHost = new VisualElement { name = "iroca-brush-missing-host" };
            _missingHost.AddToClassList(UssClass + "__missing-host");
            _missingHost.Add(new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-missing-host-text" });
            var open = new Button(() => {
                IrocaWindow.ShowWindow();
                OpenHostPressed?.Invoke();
            }) { name = "iroca-brush-open-iroca" };
            _missingHost.Add(open);
            Add(_missingHost);

            _noTexture = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-no-texture" };
            Add(_noTexture);

            // ウィンドウを小さくしても下端の操作(取り消し・クリア)に届くよう、中身はスクロールできるようにする。
            _scroll = new ScrollView(ScrollViewMode.Vertical) { name = "iroca-brush-scroll" };
            _scroll.AddToClassList(UssClass + "__scroll");
            _scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            Add(_scroll);
            _content = new VisualElement { name = "iroca-brush-content" };
            _content.AddToClassList(UssClass + "__content");
            _scroll.Add(_content);

            // 書き出し・手動の自動調整の間は操作を止める(本体・別ウィンドウのプレビューと同じ条件)。止めている理由は、本体のジョブの帯と
            // 同じく下端に重ねて出す(場所を取ると、始まりと終わりに中身全体が上下に動く。この間は下の操作を押せないので隠れてよい)。
            _jobNotice = new VisualElement { name = "iroca-brush-job" };
            _jobNotice.AddToClassList(UssClass + "__job");
            _jobNoticeText = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-job-text" };
            _jobNotice.Add(_jobNoticeText);
            Add(_jobNotice);

            // 1. 対象ゾーン。ここに無いと「塗る直前にメインウィンドウへ視線を往復する」ことになる
            //    (元はメインの左カラムにあり、スクロールしないと見えなかった)。
            _target = new PopupField<int>("", _targetChoices, 0, FormatTarget, FormatTargetItem) { name = "iroca-brush-target" };
            _target.labelElement.AddToClassList(UssClass + "__field-label");
            _target.RegisterValueChangedCallback(e => Act(mv => mv.SelectMaskTarget(e.newValue)));
            _content.Add(_target);
            // 無効のゾーンへ塗っても合成に入らないので、塗る前に分かるようにする。
            _zoneDisabled = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-brush-zone-disabled" };
            _content.Add(_zoneDisabled);

            // 2. マスクの種類(除外/含める)。
            _layerKind = new Label { name = "iroca-brush-layer-kind" };
            _layerKind.AddToClassList(UssClass + "__caption");
            _content.Add(_layerKind);
            var kindRow = Pair("iroca-brush-kind-row");
            kindRow.AddToClassList(UssClass + "__pair--tight");
            _exclude = PairButton(kindRow, "iroca-brush-exclude", () => Act(mv => mv.SelectIncludeLayer(false)));
            _include = PairButton(kindRow, "iroca-brush-include", () => Act(mv => mv.SelectIncludeLayer(true)));
            _content.Add(kindRow);

            // 3. ツール: 塗る / 消す(上で選んだ対象・種類に対して作用する)。
            //    AI 提案とメッシュのパーツ操作はモードを持たず、プレビューの右クリックメニューからその場で選ぶ(2026-09-30)。
            var toolRow = Pair("iroca-brush-tool-row");
            _paint = PairButton(toolRow, "iroca-brush-paint", () => Act(mv => mv.ToggleBrushTool(erase: false)));
            _erase = PairButton(toolRow, "iroca-brush-erase", () => Act(mv => mv.ToggleBrushTool(erase: true)));
            _content.Add(toolRow);

            // 4. ブラシサイズ。
            _brushSize = new SliderInt("", MaskPaintView.BrushSizeMin, MaskPaintView.BrushSizeMax) {
                name = "iroca-brush-size", showInputField = true,
            };
            IrocaParts.DressSlider(_brushSize);
            _brushSize.AddToClassList("iroca-line");
            _brushSize.labelElement.AddToClassList(UssClass + "__field-label");
            _brushSize.RegisterValueChangedCallback(e => Act(mv => mv.SetBrushSize(e.newValue)));
            _content.Add(_brushSize);

            // 5. AI 提案(右クリックメニューから使う)の粒度と推論の状態。Sentis が載っているときだけ。
            _ai = new VisualElement { name = "iroca-brush-ai" };
            _ai.AddToClassList(UssClass + "__ai");
            _aiHeader = new Label { name = "iroca-brush-ai-header" };
            _aiHeader.AddBoldClass(UssClass + "__heading");
            _ai.Add(_aiHeader);
            var granularityRow = new VisualElement { name = "iroca-brush-granularity" };
            granularityRow.AddToClassList(UssClass + "__row");
            granularityRow.AddToClassList(UssClass + "__granularity");
            _granularityLabel = new Label();
            _granularityLabel.AddToClassList(UssClass + "__field-label");
            granularityRow.Add(_granularityLabel);
            _segments = new SegmentedBar("iroca-seg--fill");
            _segments.AddToClassList(UssClass + "__segments");
            for (int i = 0; i < _granularity.Length; i++) {
                var value = (MaskSuggestGranularity)i;
                var b = new Button(() => SetGranularity(value)) { name = "iroca-brush-granularity-" + i };
                _segments.Item(value.ToString(), b);
                _granularity[i] = b;
            }
            granularityRow.Add(_segments);
            _ai.Add(granularityRow);

            // 推論の状態。待機中も推論中と同じ高さを空けておく(提案を出すたびに下の「元に戻す」などが上下に動かない)。
            _aiPhaseBox = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-ai-phase" };
            _ai.Add(_aiPhaseBox);
            _aiStatus = new VisualElement { name = "iroca-brush-ai-status" };
            _aiStatus.AddToClassList(UssClass + "__status");
            _aiProgress = new ProgressBar { name = "iroca-brush-ai-progress", lowValue = 0f, highValue = 1f };
            _aiProgress.AddToClassList(UssClass + "__progress");
            _aiStatus.Add(_aiProgress);
            _aiDecoding = new Label { name = "iroca-brush-ai-decoding" };
            _aiDecoding.AddToClassList(UssClass + "__caption");
            _aiStatus.Add(_aiDecoding);
            _ai.Add(_aiStatus);

            // エラー。推論の失敗は Burst のコールドスタート失敗が原因のことが多く、その世代では何度クリックしても直らない。
            // 再起動の導線をエラーと同じ場所に出す。モデルのファイルが読めないときは取り直しだけを出す。
            _aiErrorBox = new HelpBox("", HelpBoxMessageType.Error) { name = "iroca-brush-ai-error" };
            _ai.Add(_aiErrorBox);
            _aiErrorHint = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-ai-error-hint" };
            _ai.Add(_aiErrorHint);
            _aiRestart = new Button(MaskSuggestSection.RestartUnity) { name = "iroca-brush-ai-restart" };
            _ai.Add(_aiRestart);
            _recheck = new VisualElement { name = "iroca-brush-recheck" };
            _downloadRow = new VisualElement { name = "iroca-brush-download" };
            _downloadRow.AddToClassList(UssClass + "__row");
            _downloadProgress = new ProgressBar { name = "iroca-brush-download-progress", lowValue = 0f, highValue = 1f };
            _downloadProgress.AddToClassList(UssClass + "__progress");
            _downloadRow.Add(_downloadProgress);
            _downloadCancel = new Button(MaskSuggestModelDownload.Cancel) { name = "iroca-brush-download-cancel" };
            _downloadRow.Add(_downloadCancel);
            _recheck.Add(_downloadRow);
            _downloadError = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-brush-download-error" };
            _recheck.Add(_downloadError);
            _recheckOk = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-recheck-ok" };
            _recheck.Add(_recheckOk);
            _recheckButton = new Button(() => {
                MaskSuggestSection.RecheckModels();
                Refresh();
            }) { name = "iroca-brush-recheck-button" };
            _recheck.Add(_recheckButton);
            _ai.Add(_recheck);

            _content.Add(_ai);

            // 6. 取り消し / クリア。
            // Unity 標準 Undo に統合済みのため、専用ボタンは PerformUndo の薄いショートカットとして残す。
            // ★ラベルは「マスクを元に戻す」にしないこと★ — PerformUndo の対象は直前の操作であり、
            // マスク編集とは限らない(Localization.UndoMask のコメント参照)。
            _undo = new Button(Undo.PerformUndo) { name = "iroca-brush-undo" };
            _undo.AddToClassList(UssClass + "__first-action");
            _content.Add(_undo);
            // クリアは「対象 × 種類」で決まる 1 枚だけを消す操作なので、その 2 つを選ぶ欄と同じウィンドウに置く。
            // 省略したときに Unity がツールチップを文字の全文へ差し替えるのは止める(操作の説明が消え、幅を広げると空になる)。
            _clear = new Button(() => Act(mv => mv.ClearActiveMaskWithUndo())) { name = "iroca-brush-clear", displayTooltipWhenElided = false };
            _clear.AddToClassList(UssClass + "__clear");
            _clear.AddToClassList("iroca-line");
            _content.Add(_clear);
            _hint = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-hint" };
            _hint.AddToClassList(UssClass + "__note");
            _content.Add(_hint);

            // AI 提案の効果が出ない/外した場合の注意書き。クリック 1 回で即マスクへ反映されるため(積み上げ・確定ボタンは無い)、
            // 「反映されない」に先に気づけるよう出す。「追加先」の明示はここには置かない(上に対象と種類が見えている)。
            // 右クリックの結果のたびに出入りするので、いちばん下に置く(操作のボタンの上に置くと、押そうとしたボタンが動く)。
            _aiNotes = new VisualElement { name = "iroca-brush-ai-notes" };
            _aiNotes.AddToClassList(UssClass + "__note");
            _noZone = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-brush-ai-no-zone" };
            _aiNotes.Add(_noZone);
            _floodWarning = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-brush-ai-flood" };
            _aiNotes.Add(_floodWarning);
            _emptyProposal = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-brush-ai-empty-proposal" };
            _aiNotes.Add(_emptyProposal);
            _emptyProposalRestart = new Button(MaskSuggestSection.RestartUnity) { name = "iroca-brush-ai-empty-restart" };
            _aiNotes.Add(_emptyProposalRestart);
            _commitNote = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-brush-ai-commit" };
            _aiNotes.Add(_commitNote);
            _content.Add(_aiNotes);
        }

        /// <summary>「いろかを開く」を押した(ウィンドウは次の監視で、間隔を待たずに本体を探す)。</summary>
        public event System.Action OpenHostPressed;

        private IrocaWindow Host {
            get {
                var h = _host();
                return h != null ? h : null;
            }
        }

        // 要素のコールバックから書き込みの入口を呼び、すぐ写す(本体の UI の版でも次の監視で写るが、それを待つと押した直後の
        // 1 回だけ前の見た目が残る。無効にした要素は押せないので、続けて押す操作が前の状態で止められることもある)。
        private void Act(System.Action<MaskPaintView> write) {
            var mv = Host?._maskView;
            if (mv == null) {
                return;
            }
            write(mv);
            Refresh();
        }

        private static VisualElement Pair(string name) {
            var row = new VisualElement { name = name };
            row.AddToClassList(UssClass + "__row");
            row.AddToClassList(UssClass + "__pair");
            return row;
        }

        private static Button PairButton(VisualElement row, string name, System.Action clicked) {
            var b = new Button(clicked) { name = name };
            b.AddToClassList(UssClass + "__pair-button");
            if (row.childCount > 0) {
                b.AddToClassList("iroca-gap");
            }
            row.Add(b);
            return b;
        }

        private string FormatTarget(int target) {
            if (target < 0) {
                return Localization.MaskTargetCommon;
            }
            return target < _targetNames.Count ? _targetNames[target] : "";
        }

        // 開いた一覧の項目(右クリックの「直すゾーンを変える」と同じ「番号. 名前」)。選んでいる項目の表示は名前だけ。
        private string FormatTargetItem(int target)
            => target < 0 ? Localization.MaskTargetCommon : MenuText.ZoneItem(target, FormatTarget(target));

        private void SetGranularity(MaskSuggestGranularity value) {
            var host = Host;
            var ctl = host?._maskView?.SuggestControllerIfCreated;
            if (ctl == null || ctl.Granularity == value) {
                return;
            }
            ctl.Granularity = value;
            host.RequestRepaint();
            Refresh();
        }

        /// <summary>
        /// 状態を要素へ写す(ウィンドウの監視が本体の様子の変化を見つけたとき・一定の間隔・ここでの操作の後。前と同じなら触らない)。
        /// </summary>
        public void Refresh() {
            var host = Host;
            bool hasHost = host != null && host._maskView != null;
            NoticeView.SetDisplay(_missingHost, !hasHost);
            if (!hasHost) {
                SetHelp(_missingHost.Q<HelpBox>("iroca-brush-missing-host-text"), Localization.BrushPaletteNoHost);
                var open = _missingHost.Q<Button>("iroca-brush-open-iroca");
                SetText(open, Localization.OpenIrocaWindow);
                SetTooltip(open, Localization.OpenIrocaWindowTooltip);
                NoticeView.SetDisplay(_noTexture, false);
                NoticeView.SetDisplay(_jobNotice, false);
                NoticeView.SetDisplay(_scroll, false);
                return;
            }
            bool hasTexture = host.SourceTexture != null;
            NoticeView.SetDisplay(_noTexture, !hasTexture);
            NoticeView.SetDisplay(_scroll, hasTexture);
            if (!hasTexture) {
                SetHelp(_noTexture, Localization.SetTexture);
                NoticeView.SetDisplay(_jobNotice, false);
                return;
            }
            // エクスポート中・手動の自動調整中は本体・別ウィンドウのプレビューと同じく操作を止める(IrocaPreviewWindow と同条件)。
            // ここで操作を止めないと、ジョブの適用待ちの最中に「元に戻す」= Undo.PerformUndo だけが通り、apply と競合する。
            bool blocking = host.IsJobBlockingUI;
            // 案内と灰色は、本体の下端の帯と同じく少し待ってから出す(JobBlock)。
            bool visuals = host.JobVisualsShown;
            NoticeView.SetDisplay(_jobNotice, visuals);
            if (visuals) {
                SetHelp(_jobNoticeText, Localization.BrushPaletteDisabledDuringJob);
            }
            JobBlock.Apply(_content, !blocking, blocking && !visuals);

            var mv = host._maskView;
            mv.EnsureLayerConsistency();
            mv.RememberActiveTarget();
            RefreshTarget(host, mv);
            RefreshTools(mv);
            RefreshAi(host, mv);

            SetText(_undo, Localization.UndoMask);
            SetTooltip(_undo, Localization.UndoMaskTooltip);
            // 長い名前はボタンの中で「…」に省略する(USS)ので、全文はツールチップの 1 行目に出す。共通マスクは短い名前にする。
            string clearLayer = mv.ActiveLayerName(), clearTarget = mv.ActiveTargetName();
            SetText(_clear, string.Format(Localization.ClearMaskTargetFormat,
                mv.ActiveTargetIsCommon ? Localization.MaskTargetCommonShort : clearTarget, clearLayer));
            // 塗った所が無いときは押せない(押しても何も変わらない)。理由と使い方をツールチップに出す。
            bool canClear = mv.ActiveMaskHasPixels;
            SetTooltip(_clear, string.Format(Localization.ClearMaskTargetFormat, clearTarget, clearLayer)
                + "\n" + (canClear ? Localization.ClearMaskTooltip : Localization.ClearMaskDisabledEmpty));
            if (_clear.enabledSelf != canClear) {
                _clear.SetEnabled(canClear);
            }
            SetHelp(_hint, (mv.maskPaintActive ? Localization.MaskHint : Localization.MaskHintPaintOff)
                + "\n" + Localization.MaskHintContextMenu);
        }

        private void RefreshTarget(IrocaWindow host, MaskPaintView mv) {
            host.EnsureAllZoneIds();
            var zones = host.Session?.zones;
            int count = zones != null ? zones.Count : 0;
            // 選択肢はゾーンの数・名前・言語が変わったときだけ作り直す。
            _targetNames.Clear();
            var sig = new System.Text.StringBuilder(Localization.MaskTargetCommon);
            for (int i = 0; i < count; i++) {
                string raw = zones[i]?.name;
                string shown = string.IsNullOrEmpty(raw) ? Localization.UnnamedZone : raw;
                _targetNames.Add(shown);
                sig.Append('\n').Append(shown);
            }
            int value = Mathf.Clamp(mv.activeMaskTarget, -1, count - 1);
            string signature = sig.ToString();
            if (_targetSignature != signature) {
                _targetSignature = signature;
                _targetChoices.Clear();
                for (int i = -1; i < count; i++) {
                    _targetChoices.Add(i);
                }
                _target.choices = _targetChoices;
                // 名前だけ変わったときも、選んでいる項目の表示を書き直す。
                _target.SetValueWithoutNotify(value);
            } else if (_target.value != value) {
                _target.SetValueWithoutNotify(value);
            }
            if (_target.label != Localization.MaskTarget) {
                _target.label = Localization.MaskTarget;
            }
            SetTooltip(_target, Localization.MaskTargetTooltip);

            bool disabledZone = mv.ActiveTargetZoneDisabled;
            NoticeView.SetDisplay(_zoneDisabled, disabledZone);
            if (disabledZone) {
                SetHelp(_zoneDisabled, Localization.NotifyZoneDisabledHint);
            }
        }

        private void RefreshTools(MaskPaintView mv) {
            SetText(_layerKind, Localization.MaskLayerKind);
            SetTooltip(_layerKind, Localization.MaskLayerKindTooltip);
            bool common = mv.ActiveTargetIsCommon;
            SetText(_exclude, Localization.Exclude);
            SetTooltip(_exclude, Localization.ExcludeTooltip);
            SetClass(_exclude, UssClass + "__pair-button--exclude", !mv.editIncludeLayer);
            SetText(_include, Localization.Include);
            // 含めるはゾーン単位のみなので、共通マスクが編集対象のときは無効にして、理由と使い方を出す。
            SetTooltip(_include, common ? Localization.IncludeLayerDisabledCommon : Localization.IncludeLayerTooltip);
            SetClass(_include, UssClass + "__pair-button--include", mv.editIncludeLayer);
            if (_include.enabledSelf == common) {
                _include.SetEnabled(!common);
            }

            // 押している側の色は、ブラシのカーソル(PreviewView.HandlePreviewPaintInput)と同じ意味にそろえる。
            // 塗るは「いま塗るマスクの種類」の色(赤=除外 / 緑=含める)、消すは種類に関係なく取り除く操作なので
            // 種類の色を使わず、武装中のボタンと同じ強調色にする。
            bool paintActive = mv.maskPaintActive && !mv.brushEraseMode;
            bool eraseActive = mv.maskPaintActive && mv.brushEraseMode;
            SetText(_paint, Localization.BrushPaint);
            SetTooltip(_paint, Localization.BrushPaintTooltip);
            SetClass(_paint, UssClass + "__pair-button--exclude", paintActive && !mv.editIncludeLayer);
            SetClass(_paint, UssClass + "__pair-button--include", paintActive && mv.editIncludeLayer);
            SetText(_erase, Localization.BrushErase);
            SetTooltip(_erase, Localization.BrushEraseTooltip);
            SetClass(_erase, "iroca-button--on", eraseActive);

            if (_brushSize.value != mv.brushSize) {
                _brushSize.SetValueWithoutNotify(mv.brushSize);
            }
            if (_brushSize.label != Localization.BrushSize) {
                _brushSize.label = Localization.BrushSize;
            }
            SetTooltip(_brushSize, Localization.BrushSizeTooltip);
        }

        private void RefreshAi(IrocaWindow host, MaskPaintView mv) {
            var ctl = mv.SuggestController;
            var svc = MaskSuggestBridge.Service;
            bool shown = ctl != null && svc != null;
            NoticeView.SetDisplay(_ai, shown);
            NoticeView.SetDisplay(_aiNotes, shown);
            if (!shown) {
                return;
            }
            SetText(_aiHeader, Localization.AiSuggestSectionHeader);
            SetTooltip(_aiHeader, Localization.AiSuggestSectionHeaderTooltip);
            SetText(_granularityLabel, Localization.AiSuggestGranularity);
            SetTooltip(_granularityLabel, Localization.AiSuggestGranularityTooltip);
            for (int i = 0; i < _granularity.Length; i++) {
                var g = (MaskSuggestGranularity)i;
                SetText(_granularity[i], GranularityLabel(g));
                SetTooltip(_granularity[i], GranularityTooltip(g));
            }
            _segments.Select(ctl.Granularity.ToString(), true);

            // 状態はそのときのもの(IMGUI のときは同じフレームの Layout と Repaint で並ぶ要素がそろうよう Layout のときに決めて
            // いたが、UI Toolkit では写した要素がそのまま描かれるので要らない)。
            var phase = svc.Phase;
            string phaseText = null;
            if (phase == MaskSuggestPhase.NoModel) {
                // 取得操作そのものはメインウィンドウ上部のバナーが持つ。ここへ複製すると「同じボタンが 2 か所」になる。
                phaseText = Localization.AiSuggestNoModelInEditor;
            } else if (phase == MaskSuggestPhase.LoadingModel) {
                phaseText = Localization.AiSuggestLoadingModel;
            }
            NoticeView.SetDisplay(_aiPhaseBox, phaseText != null);
            if (phaseText != null) {
                SetHelp(_aiPhaseBox, phaseText);
            }
            bool encoding = phase == MaskSuggestPhase.Encoding;
            bool decoding = phase == MaskSuggestPhase.Decoding;
            // 待機中(未読み込み・受付可)も行を空けておく。NoModel・LoadingModel・Error は案内の枠を出すので空けない(以前と同じ)。
            bool statusRow = phaseText == null && phase != MaskSuggestPhase.Error;
            NoticeView.SetDisplay(_aiStatus, statusRow);
            NoticeView.SetDisplay(_aiProgress, encoding);
            NoticeView.SetDisplay(_aiDecoding, decoding);
            if (encoding) {
                float p = Mathf.Clamp01(svc.Progress);
                if (!Mathf.Approximately(_aiProgress.value, p)) {
                    _aiProgress.value = p;
                }
                string title = MaskSuggestSection.WithPendingClicks(Localization.AiSuggestEncoding, svc, minCount: 1);
                if (_aiProgress.title != title) {
                    _aiProgress.title = title;
                }
                SetTooltip(_aiProgress, Localization.AiSuggestPendingClicksTooltip);
            }
            if (decoding) {
                SetText(_aiDecoding, MaskSuggestSection.WithPendingClicks(Localization.AiSuggestDecoding, svc, minCount: 2));
                SetTooltip(_aiDecoding, Localization.AiSuggestPendingClicksTooltip);
            }

            RefreshAiError(svc, phase == MaskSuggestPhase.Error);
            RefreshAiWarnings(host, ctl);
        }

        private void RefreshAiError(IMaskSuggestService svc, bool error) {
            NoticeView.SetDisplay(_aiErrorBox, error);
            bool onnxConflict = false, modelFile = false;
            IReadOnlyList<string> conflicts = null;
            if (error) {
                SetHelp(_aiErrorBox, svc.ErrorMessage ?? Localization.AiUnknownError);
                modelFile = svc.ErrorIsModelFile;
                if (modelFile) {
                    conflicts = MaskSuggestInstall.OnnxImporterConflicts();
                    onnxConflict = conflicts.Count > 0;
                }
            }
            // .onnx を取り込むパッケージがほかにもあると、モデルの変換(.onnx の取り込み)が失敗する。モデルのファイルは正しいので、
            // 取り直しも再起動も効かない。ぶつかっているパッケージを知らせる(導入欄の警告は、Sentis を入れる前にしか出ない)。
            string hint = null;
            var hintType = HelpBoxMessageType.Info;
            if (error && onnxConflict) {
                hint = string.Format(Localization.AiSuggestOnnxConflictBlocksModel,
                    string.Join(Localization.AiOnnxConflictSeparator, conflicts));
                hintType = HelpBoxMessageType.Warning;
            } else if (error && modelFile) {
                // モデルのファイルを読めなかった(壊れている・欠けている)。再起動では直らないので、取り直しだけを出す。
                hint = Localization.AiSuggestModelFileErrorHint;
            } else if (error) {
                hint = Localization.AiSuggestErrorRestartHint;
            }
            NoticeView.SetDisplay(_aiErrorHint, hint != null);
            if (hint != null) {
                SetHelp(_aiErrorHint, hint);
                if (_aiErrorHint.messageType != hintType) {
                    _aiErrorHint.messageType = hintType;
                }
            }
            bool restart = error && !modelFile;
            NoticeView.SetDisplay(_aiRestart, restart);
            if (restart) {
                SetText(_aiRestart, Localization.AiSuggestRestartNow);
                SetTooltip(_aiRestart, Localization.AiSuggestRestartNowTooltip);
            }

            // 取り直し(モデルのファイルが読めないとき・推論の失敗のとき)。
            bool recheck = error && !onnxConflict;
            NoticeView.SetDisplay(_recheck, recheck);
            if (!recheck) {
                return;
            }
            bool downloading = MaskSuggestModelDownload.InProgress;
            NoticeView.SetDisplay(_downloadRow, downloading);
            if (downloading) {
                float p = MaskSuggestModelDownload.Progress;
                if (!Mathf.Approximately(_downloadProgress.value, p)) {
                    _downloadProgress.value = p;
                }
                if (_downloadProgress.title != Localization.AiSuggestDownloading) {
                    _downloadProgress.title = Localization.AiSuggestDownloading;
                }
                SetText(_downloadCancel, Localization.AiSuggestDownloadCancel);
                SetTooltip(_downloadCancel, Localization.AiSuggestDownloadCancelTooltip);
            }
            string downloadError = !downloading && MaskSuggestModelDownload.Error != null
                ? string.Format(Localization.AiSuggestDownloadFailed, MaskSuggestModelDownload.Error)
                : null;
            NoticeView.SetDisplay(_downloadError, downloadError != null);
            if (downloadError != null) {
                SetHelp(_downloadError, downloadError);
            }
            bool verified = !downloading && MaskSuggestSection.RecheckVerifiedOk;
            NoticeView.SetDisplay(_recheckOk, verified);
            if (verified) {
                SetHelp(_recheckOk, Localization.AiSuggestModelsVerifiedOk);
            }
            NoticeView.SetDisplay(_recheckButton, !downloading);
            SetText(_recheckButton, Localization.AiSuggestRecheckModels);
            SetTooltip(_recheckButton, Localization.AiSuggestRecheckModelsTooltip);
        }

        private void RefreshAiWarnings(IrocaWindow host, MaskSuggestController ctl) {
            // マスクは色ゾーンの色替え範囲を制限する機能。有効な色ゾーンが無いと足しても出力は変わらない。
            var zones = host.Session?.zones;
            bool anyEnabledZone = zones != null && zones.Exists(z => z != null && z.enabled);
            NoticeView.SetDisplay(_noZone, !anyEnabledZone);
            if (!anyEnabledZone) {
                SetHelp(_noZone, Localization.AiSuggestNoZoneWarning);
            }
            // 直近クリックが背景まで広がった可能性があれば、Ctrl+Z で戻す誘導を出す。
            NoticeView.SetDisplay(_floodWarning, ctl.LastClickFloodWarning);
            if (ctl.LastClickFloodWarning) {
                SetHelp(_floodWarning, Localization.AiSuggestAreaWarning);
            }
            // 推論が完走してもマスクが変わらないと、画面上は「何も起きない」としか見えない。「AI が領域を返していない(エンジンの
            // 異常を疑う)」と「すでに追加済みだった(正常)」を区別して出す。
            bool emptyProposal = ctl.LastProposalEmpty;
            NoticeView.SetDisplay(_emptyProposal, emptyProposal);
            NoticeView.SetDisplay(_emptyProposalRestart, emptyProposal);
            if (emptyProposal) {
                SetHelp(_emptyProposal, Localization.AiSuggestEmptyProposal);
                SetText(_emptyProposalRestart, Localization.AiSuggestRestartNow);
                SetTooltip(_emptyProposalRestart, Localization.AiSuggestRestartNowTooltip);
            }
            string note = emptyProposal ? null
                : ctl.LastCommitNearColorDone ? Localization.NotifyPaintHereNearColorDone
                : ctl.LastCommitEmpty ? Localization.AiSuggestEmptyCommit
                : null;
            NoticeView.SetDisplay(_commitNote, note != null);
            if (note != null) {
                SetHelp(_commitNote, note);
            }
        }

        private static string GranularityLabel(MaskSuggestGranularity g) {
            switch (g) {
                case MaskSuggestGranularity.Fine:
                    return Localization.AiSuggestGranularityFine;
                case MaskSuggestGranularity.Coarse:
                    return Localization.AiSuggestGranularityCoarse;
                default:
                    return Localization.AiSuggestGranularityAuto;
            }
        }

        private static string GranularityTooltip(MaskSuggestGranularity g) {
            switch (g) {
                case MaskSuggestGranularity.Fine:
                    return Localization.AiSuggestGranularityFineTooltip;
                case MaskSuggestGranularity.Coarse:
                    return Localization.AiSuggestGranularityCoarseTooltip;
                default:
                    return Localization.AiSuggestGranularityAutoTooltip;
            }
        }

        private static void SetText(TextElement e, string text) {
            if (e.text != text) {
                e.text = text;
            }
        }

        private static void SetHelp(HelpBox e, string text) {
            string wrapped = JapaneseWrap.Apply(text);
            if (e.text != wrapped) {
                e.text = wrapped;
            }
        }

        private static void SetTooltip(VisualElement e, string tooltip) {
            if (e.tooltip != tooltip) {
                e.tooltip = tooltip;
            }
        }

        private static void SetClass(VisualElement e, string className, bool on) {
            if (e.ClassListContains(className) != on) {
                e.EnableInClassList(className, on);
            }
        }
    }
}
