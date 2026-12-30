// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// ゾーン 1 つ分のカード(UI Toolkit。docs/ui-toolkit-migration.md の段 4)。見出しの行(つかむ印・有効・名前・ソロ・×。畳んでいる間は
    /// 名前と色の見本だけ)と、本文(元の色とスポイト・変更先・自動調整・許容範囲・模様保持・出力彩度・「詳細設定」の折りたたみ)。
    ///
    /// カードはゾーンの id ごとに 1 つで、並べ替えても作り直さない(欄の入力のフォーカス・色のウィンドウの行き先・押している途中のスライダーが
    /// そのゾーンに付いたまま残る。ListView の行の使い回しでは、外から並びが変わると別のゾーンを写した。dev_safe の
    /// docs/uitk_migration/stage4_design.md)。状態は持たない: 値は <see cref="Refresh"/> で文書のゾーンから写し(SetValueWithoutNotify。
    /// 前と同じなら触らない)、書くのは要素のコールバックからウィンドウの入口(IrocaWindow.ZoneList)へ。ゾーンは書くたびに id で引き直す
    /// (Undo で文書が書き戻されると、ゾーンの実体が替わる)。
    /// </summary>
    internal sealed class ZoneCard : VisualElement {
        public const string UssClass = "iroca-zone-card";

        // 見出しの行・本文の行の高さの目安(☰ の幅とドラッグの入れ替えのしきい値)。
        internal const float RowHeight = 18f;

        private readonly ZoneListSection _section;
        private IrocaWindow Host => _section.Host;

        /// <summary>このカードが写すゾーンの鍵(ふつうは id)。</summary>
        public string Key { get; }

        private readonly VisualElement _header, _clip, _body, _outline, _handle;
        private readonly Label _nameText;
        private readonly Toggle _enabled;
        private readonly TextField _name;
        private readonly Button _solo, _remove;
        private readonly Foldout _details;

        // 状態から要素へ写す手順(要素ごとに 1 つ。作るときに足す)。
        private readonly List<System.Action<ColorZone>> _refreshers = new List<System.Action<ColorZone>>();
        // 前の選び方だけが読む欄の名前と、その欄の要素(テストが SelectionDefaults の一覧と突き合わせる)。
        internal IReadOnlyDictionary<string, VisualElement> ClassicOnlyElements => _classicOnly;
        private readonly Dictionary<string, VisualElement> _classicOnly = new Dictionary<string, VisualElement>();
        // ラベルの幅を合わせる欄(ラベルの要素・字下げ)。
        private readonly List<(VisualElement label, float indent)> _labels = new List<(VisualElement label, float indent)>();
        private float _appliedLabelWidth = -1f;

        private bool _collapsed;
        private bool _openedByKey;   // キーで開くところ(SetHeaderFocusable)
        private readonly IrocaTween _fold;
        private float _foldK = 1f;   // 本文の開き具合(0 = 畳んだ、1 = 開いた)

        // 本文の入力欄で打っている要素(打っていなければ null)。
        private VisualElement _focusedText;

        public ZoneCard(ZoneListSection section, string key) {
            _section = section;
            Key = key;
            _fold = new IrocaTween(this);
            name = "iroca-zone-card";
            AddToClassList(UssClass);

            // カードのどこかを押したら、そのゾーンを「いま直しているゾーン」にする(TrickleDown: 中の操作より先に見る。イベントは
            // 止めない＝押した操作はそのまま効く)。× は押したゾーンを消すだけで、直す対象を替えない(替えると、消した後に同じ位置の
            // 別のゾーンが直す対象になっていた)。
            RegisterCallback<PointerDownEvent>(OnCardPointerDown, TrickleDown.TrickleDown);

            // ── 見出しの行 ──
            _header = Row(UssClass + "__header");
            _header.name = "iroca-zone-header";
            // 畳んだカードは、見出しに Tab で止まり、Enter・Space でも開ける(「広げる」のゾーンの行と同じ)。
            _header.RegisterCallback<KeyDownEvent>(e => {
                if (KeyPressed(e.target as VisualElement, e.keyCode)) {
                    e.StopPropagation();
                }
            });
            // つかむ印: 掴んでリストを並べ替える＝優先度を変える(マニピュレータは欄が付ける)。
            _handle = new VisualElement { name = "iroca-zone-handle" };
            _handle.Add(new IrocaIcon("hand"));
            _handle.AddToClassList(UssClass + "__handle");
            _header.Add(_handle);
            _enabled = IrocaParts.AsSwitch(new Toggle { name = "iroca-zone-enabled" });
            _enabled.AddToClassList(UssClass + "__enabled");
            _enabled.RegisterValueChangedCallback(e => {
                if (e.target == _enabled) {
                    Host.WriteZone(Zone, z => z.enabled = e.newValue);
                }
            });
            _header.Add(_enabled);
            // 畳んでいる間の名前(押すとカードが開くよう、入力の欄にしない)。
            _nameText = new Label { name = "iroca-zone-name-text", pickingMode = PickingMode.Ignore };
            _nameText.AddToClassList(UssClass + "__name-text");
            _nameText.AddToClassList(UssClass + "__when-collapsed");
            _header.Add(_nameText);
            // 名前欄だけを伸縮させて、行を列の幅に収める。
            _name = new TextField { name = "iroca-zone-name" };
            _name.AddToClassList(UssClass + "__name");
            _name.AddToClassList(UssClass + "__when-open");
            _name.RegisterValueChangedCallback(e => {
                if (e.target == _name) {
                    Host.RenameZone(Zone, e.newValue);
                }
            });
            _header.Add(_name);
            // 元の色と変更先の色の見本。畳んだカードでも、どのゾーンが何色を何色に変えるかが名前を読まずに分かる(表示だけ。開いている間は
            // 本文の色の欄が同じことを見せる)。
            var swatches = new ZoneChip { name = "iroca-zone-swatches" };
            swatches.AddToClassList(UssClass + "__when-collapsed");
            swatches.From.name = "iroca-zone-swatch-from";
            swatches.To.name = "iroca-zone-swatch-to";
            _header.Add(swatches);
            // ソロ表示: このゾーンだけでプレビューを作り直す。ゾーンが実際にどこを選んでいるかを確かめる手段が差分表示(全ゾーン
            // 混在)しか無かったため。表示専用で、保存内容には影響しない。
            _solo = new Button(() => Host.ToggleZoneSolo(Zone)) { name = "iroca-zone-solo" };
            _solo.AddToClassList(UssClass + "__solo");
            _solo.AddToClassList(UssClass + "__when-open");
            _solo.AddToClassList("iroca-button--quiet");
            _header.Add(_solo);
            _remove = new IconButton("x", OnRemoveClicked, "iroca-button--quiet iroca-button--square iroca-button--edge") { name = "iroca-zone-remove" };
            _remove.AddToClassList(UssClass + "__when-open");
            _header.Add(_remove);
            Add(_header);

            _refreshers.Add(z => {
                SetTooltip(_handle, Localization.ZoneDragHandleTooltip);
                if (_enabled.value != z.enabled) {
                    _enabled.SetValueWithoutNotify(z.enabled);
                }
                SetTooltip(_enabled, Localization.ZoneEnabledTooltip);
                if (_name.value != (z.name ?? "")) {
                    _name.SetValueWithoutNotify(z.name ?? "");
                }
                // 欄は狭く、長い名前は後ろが欠けるので、全文を先頭に出す。
                SetTooltip(_name, TooltipWithName(z.name, Localization.ZoneNameTooltip));
                SetText(_nameText, string.IsNullOrEmpty(z.name) ? Localization.UnnamedZone : z.name);
                SetTooltip(swatches, Localization.ZoneHeaderSwatchTooltip);
                swatches.Show(z);
                SetText(_solo, Localization.ZoneSolo);
                SetTooltip(_solo, Localization.ZoneSoloTooltip);
                SetClass(_solo, "iroca-button--on", !string.IsNullOrEmpty(z.id) && Host.SoloZoneId == z.id);
                SetTooltip(_remove, Localization.RemoveZoneTooltip);
            });

            // ── 本文(いま直しているゾーンだけを開くときは、ほかのカードで畳む) ──
            _body = new VisualElement { name = "iroca-zone-body" };
            _body.AddToClassList(UssClass + "__body");
            _body.RegisterCallback<FocusInEvent>(OnBodyFocusIn);
            _body.RegisterCallback<FocusOutEvent>(OnBodyFocusOut);
            // 本文を入れる箱。開閉の間はこの高さを動かして、本文を上から順に見せる。
            _clip = new VisualElement { name = "iroca-zone-body-clip" };
            _clip.AddToClassList(UssClass + "__clip");
            _clip.Add(_body);
            Add(_clip);
            BuildColors();

            // スポイト位置が無いときだけ知らせる。自動調整はこの位置に AI マスク提案をかけて証拠にするため、位置が無いゾーン
            // (カラーフィールドで色を決めた／Undo で無効化された)では導出経路が変わる。押してから通知で知るのでは遅いので、事前に
            // 見えるようにする。位置があるのは普通の状態なので、常時の 1 行は出さない(2026-10-04)。
            var uvMissing = new Label { name = "iroca-zone-uv-missing" };
            uvMissing.AddToClassList(UssClass + "__note");
            _body.Add(uvMissing);
            _refreshers.Add(z => {
                bool shown = z.HasSampleColor && !z.HasSampleUV;
                NoticeView.SetDisplay(uvMissing, shown);
                if (shown) {
                    SetText(uvMissing, JapaneseWrap.Apply(Localization.SampleUvMissing));
                    SetTooltip(uvMissing, Localization.SampleUvTooltip);
                }
            });

            // スポイト1点から、パーツの濃淡(暗部/中間/明部)を内部で自動サンプリングして許容範囲などを最適化する。
            var autoTune = new Button(() => Host.RunAutoTuneFromCard(Zone)) { name = "iroca-zone-autotune" };
            autoTune.AddToClassList(LineClass);
            _body.Add(autoTune);
            _refreshers.Add(z => {
                bool canSource = Host.CanSampleSource;
                bool byColor = z.mode == SelectionMode.ColorPick;
                bool canTune = canSource && byColor && z.HasSampleColor;
                SetText(autoTune, Localization.AutoTune);
                // 矩形で選ぶゾーンの理由はスポイトと同じ順で出し分ける(使えない条件の一覧には当てはまる項目が無い)。
                SetTooltip(autoTune, canTune ? AutoTuneTooltipFor(z)
                    : canSource && !byColor ? Localization.AutoTuneDisabledRectMode : Localization.AutoTuneDisabledTooltip);
                SetEnabled(autoTune, canTune);
            });

            // 手で動かしたら、自動調整が入れた照合の上限距離を外す(IrocaWindow.SetZoneTolerance)。
            AddSlider(_body, "iroca-zone-tolerance", 0f, 1f, z => z.tolerance, (z, v) => Host.SetZoneTolerance(z, v),
                () => Localization.Tolerance, z => z.UsesMaterialSelection ? Localization.ToleranceMaterialTooltip : Localization.ToleranceTooltip);
            // 変更先カラーは自動調整の入力なのでボタンの上(採色の直下)。ここには自動調整が書き換える出力系スライダーだけを残す。
            AddSlider(_body, "iroca-zone-pattern-preserve", 0f, 1f, z => z.valueBlend,
                (z, v) => Host.WriteZone(z, zz => zz.valueBlend = v),
                () => Localization.PatternPreserve, _ => Localization.PatternPreserveTooltip);
            AddSlider(_body, "iroca-zone-output-saturation", 0f, 1f, z => z.outputSaturation,
                (z, v) => Host.WriteZone(z, zz => zz.outputSaturation = v),
                () => Localization.OutputSaturation, _ => Localization.OutputSaturationTooltip);

            // 基本の項目だけを常時見せ、残り(連続領域モードを含む)は「詳細設定」へ畳む(既定で閉じる)。
            _details = IrocaParts.DressFoldout(new Foldout { name = "iroca-zone-details", value = false });
            _details.AddToClassList(LineClass);
            _details.RegisterValueChangedCallback(e => {
                if (e.target == _details) {
                    Host.SetZoneDetailFoldout(Zone, e.newValue);
                }
            });
            _body.Add(_details);
            _refreshers.Add(z => {
                if (_details.value != z.detailFoldout) {
                    _details.SetValueWithoutNotify(z.detailFoldout);
                }
                if (_details.text != Localization.ZoneDetailFoldout) {
                    _details.text = Localization.ZoneDetailFoldout;
                }
                SetTooltip(_details.Q<Toggle>(), z.UsesMaterialSelection
                    ? Localization.ZoneDetailFoldoutMaterialTooltip : Localization.ZoneDetailFoldoutTooltip);
            });
            BuildDetails(_details.contentContainer);

            // いま直しているゾーン(ブラシと、塗られていない所での右クリックの宛先)の枠。ゾーンが 1 つなら自明なので出さない。
            _outline = new VisualElement { name = "iroca-zone-outline", pickingMode = PickingMode.Ignore };
            _outline.AddToClassList(UssClass + "__outline");
            Add(_outline);
        }

        /// <summary>このカードのゾーン(文書から id で引く。消えていれば null)。</summary>
        public ColorZone Zone => _section.ZoneOf(this);

        /// <summary>☰(並べ替えの取っ手)。</summary>
        public VisualElement Handle => _handle;

        /// <summary>見出しの行(開くカードが替わるとき、ここを画面の同じ位置に留める)。</summary>
        public VisualElement Header => _header;

        /// <summary>本文(「広げる」の間は、浮かぶ設定の板へ移して見せる。<see cref="LendBody"/>)。</summary>
        internal VisualElement Body => _body;

        /// <summary>本文を開いている・畳んでいる途中か(途中の高さで、畳むかを決めない)。</summary>
        internal bool Folding => _fold.Running;

        // 行と行の間(上に 8)。
        private const string LineClass = "iroca-line";

        /// <summary>本文を畳んでいるか(畳んだ本文も、全部開いたときの高さを測れるように、隠して並べてある)。</summary>
        public bool Collapsed => _collapsed;

        // 元の色(右に、それを取るスポイト)と変更先の色の行。どちらも入力で、自動調整の上に置く(「元の色 → 変更先の色 → 自動調整」の順に並べ、
        // 入力が全てボタンの上・書き換わる項目が全て下に揃う)。
        private void BuildColors() {
            var sample = new ColorSwatch("iroca-zone-sample-color", c => Host.SetZoneSampleFromField(Zone, c));
            var target = new ColorSwatch("iroca-zone-target-color", c => Host.SetZoneTargetFromField(Zone, c));
            var sampleLabel = AddColorRow(sample, BuildEyedropper());
            var targetLabel = AddColorRow(target, null);
            _refreshers.Add(z => {
                SetText(sampleLabel, Localization.SampleColor);
                sample.Show(z.sampleColor, z.HasSampleColor,
                    z.UsesMaterialSelection ? Localization.SampleColorMaterialTooltip : Localization.SampleColorTooltip);
                SetText(targetLabel, Localization.TargetColor);
                target.Show(z.targetColor, z.HasTargetColor, Localization.TargetColorTooltip);
            });
        }

        // 名前・色の欄・(あれば)ボタンの 1 行。名前の幅は、下のスライダーと同じにそろえる(ApplyLabelWidth)。
        private Label AddColorRow(ColorSwatch swatch, Button button) {
            var row = Row(UssClass + "__row");
            row.AddToClassList(LineClass);
            var label = new Label();
            label.AddToClassList(UssClass + "__field-label");
            _labels.Add((label, 0f));
            row.Add(label);
            row.Add(swatch);
            if (button != null) {
                row.Add(button);
            }
            _body.Add(row);
            return label;
        }

        private Button BuildEyedropper() {
            var eyedropper = new Button(() => Host.ToggleZoneEyedropper(Zone)) { name = "iroca-zone-eyedropper" };
            eyedropper.AddToClassList(UssClass + "__eyedropper");
            _refreshers.Add(z => {
                // 画素を取れないときだけ押せない(理由をツールチップに出す)。
                bool canSource = Host.CanSampleSource;
                bool canSample = canSource && z.mode == SelectionMode.ColorPick;
                bool armed = !string.IsNullOrEmpty(z.id) && Host.EyedropperZoneId == z.id;
                SetText(eyedropper, Localization.Eyedropper);
                SetTooltip(eyedropper, canSample ? Localization.EyedropperTooltip
                    : !canSource ? Localization.EyedropperDisabledNoSource : Localization.EyedropperDisabledRectMode);
                SetClass(eyedropper, "iroca-button--on", armed);
                SetEnabled(eyedropper, canSample);
            });
            return eyedropper;
        }

        // 「詳細設定」を開いたときに出るパラメータ。役割ごとに小見出しで束ねる(どの画素を選ぶか → 明部 → 暗部/無彩色 → 選んだ画素を
        // どう塗るか → 内部の距離重み。処理の流れと一致させている。2026-09-11 の UX 見直し)。
        private void BuildDetails(VisualElement parent) {
            // ── 選択の範囲(どの画素を対象にするか) ──
            AddGroup(parent, "iroca-zone-group-selection", () => Localization.ZoneGroupSelection, null);
            BuildFloodFill(parent);
            var edgeSoftness = AddSlider(parent, "iroca-zone-edge-softness", 0f, 1f, z => z.edgeSoftness, (z, v) => Host.WriteZone(z, zz => zz.edgeSoftness = v),
                () => Localization.EdgeSoftness, _ => Localization.EdgeSoftnessTooltip);
            var saturationStrictness = AddSlider(parent, "iroca-zone-saturation-strictness", 0f, 1f, z => z.saturationStrictness,
                (z, v) => Host.WriteZone(z, zz => zz.saturationStrictness = v),
                () => Localization.SaturationStrictness, _ => Localization.SaturationStrictnessTooltip);
            var saturationGuard = AddSlider(parent, "iroca-zone-saturation-guard", 0f, 1f, z => z.saturationGuard,
                (z, v) => Host.WriteZone(z, zz => zz.saturationGuard = v),
                () => Localization.SaturationGuard, _ => Localization.SaturationGuardTooltip);
            // 縁を混色の割合で塗るゾーン(既定の色のあるゾーン)は穴埋めをしないので、余白は使われない(点検 選-4)。押せなくして、
            // ツールチップで理由を出す。
            var holeFillMargin = AddSlider(parent, "iroca-zone-hole-fill-margin", 0f, 1f, z => z.holeFillMargin,
                (z, v) => Host.WriteZone(z, zz => zz.holeFillMargin = v),
                () => Localization.HoleFillMargin,
                z => IrocaWindow.HoleFillMarginTooltip(IrocaWindow.HoleFillMarginApplies(z, Host.Session)),
                enabled: z => IrocaWindow.HoleFillMarginApplies(z, Host.Session));
            ClassicOnly(nameof(ColorZone.edgeSoftness), edgeSoftness);
            ClassicOnly(nameof(ColorZone.saturationStrictness), saturationStrictness);
            ClassicOnly(nameof(ColorZone.saturationGuard), saturationGuard);
            ClassicOnly(nameof(ColorZone.holeFillMargin), holeFillMargin);
            // 照合の上限距離(matchCutoff)は自動調整が書く値で、欄は無い。

            // ── ハイライト(光沢・明部の選び方と塗り方) ──
            var highlightGroup = AddGroup(parent, "iroca-zone-group-highlight", () => Localization.ZoneGroupHighlight, null);
            var highlightRecovery = AddToggle(parent, "iroca-zone-highlight-recovery", z => z.highlightRecovery, (z, v) => z.highlightRecovery = v,
                () => Localization.HighlightRecovery, _ => Localization.HighlightRecoveryTooltip);
            // ハイライト帯の拡張は「ハイライト補助」が ON のときのみ有効なので、OFF のときはグレーアウトして関係を明示する。
            var highlightBandExpand = AddToggle(parent, "iroca-zone-highlight-band-expand", z => z.highlightBandExpand, (z, v) => z.highlightBandExpand = v,
                () => Localization.HighlightBandExpand,
                z => z.highlightRecovery ? Localization.HighlightBandExpandTooltip : Localization.HighlightBandExpandDisabledTooltip,
                enabled: z => z.highlightRecovery, indent: true);
            // 白寄せ合成とその自動補正は開発者向け(IrocaWindow.ShowDeveloperSettings 参照)。
            var wash = new VisualElement { name = "iroca-zone-dev-wash" };
            parent.Add(wash);
            ClassicOnly(nameof(ColorZone.highlightRecovery), highlightRecovery);
            ClassicOnly(nameof(ColorZone.highlightBandExpand), highlightBandExpand);
            _refreshers.Add(z => {
                bool washShown = Host.ShowDevParams(z, "wash", IrocaWindow.HighlightWashIsDefault(z));
                NoticeView.SetDisplay(wash, washShown);
                // 白寄せ合成は新しい選択でも効く。出すものが 1 つも無いときだけ、小見出しも隠す。
                NoticeView.SetDisplay(highlightGroup, washShown || !z.UsesMaterialSelection);
            });
            AddToggle(wash, "iroca-zone-apply-highlight-wash", z => z.applyHighlightWash, (z, v) => z.applyHighlightWash = v,
                () => Localization.ApplyHighlightWash, _ => Localization.ApplyHighlightWashTooltip);
            // 俯瞰スポイト補正(wash サンプル自動導出)は「ハイライト白寄せ合成」が ON のときのみ意味を持つ。
            AddToggle(wash, "iroca-zone-auto-highlight-sample", z => z.autoHighlightSample, (z, v) => z.autoHighlightSample = v,
                () => Localization.AutoHighlightSample,
                z => z.applyHighlightWash ? Localization.AutoHighlightSampleTooltip : Localization.AutoHighlightSampleDisabledTooltip,
                enabled: z => z.applyHighlightWash, indent: true);

            // ── 暗部・無彩色 ──
            AddGroup(parent, "iroca-zone-group-shadow", () => Localization.ShadowHighlightSection, null);
            AddSlider(parent, "iroca-zone-shadow-desaturation", 0f, 1f, z => z.shadowDesaturation,
                (z, v) => Host.WriteZone(z, zz => zz.shadowDesaturation = v),
                () => Localization.ShadowDesaturation, _ => Localization.ShadowDesaturationTooltip);
            var shadowForgivenessSatMin = AddSlider(parent, "iroca-zone-shadow-forgiveness", 0f, 1f, z => z.shadowForgivenessSatMin,
                (z, v) => Host.WriteZone(z, zz => zz.shadowForgivenessSatMin = v),
                () => Localization.ShadowForgivenessSatMin, _ => Localization.ShadowForgivenessSatMinTooltip);
            var shadowValueFloor = AddSlider(parent, "iroca-zone-shadow-value-floor", 0f, 1f, z => z.shadowValueFloor,
                (z, v) => Host.WriteZone(z, zz => zz.shadowValueFloor = v),
                () => Localization.ShadowValueFloor, _ => Localization.ShadowValueFloorTooltip);
            var partSatCeiling = AddSlider(parent, "iroca-zone-part-sat-ceiling", 0f, 1f, z => z.partSatCeiling,
                (z, v) => Host.WriteZone(z, zz => zz.partSatCeiling = v),
                () => Localization.PartSatCeiling, _ => Localization.PartSatCeilingTooltip);
            var partHueBand = AddSlider(parent, "iroca-zone-part-hue-band", 0f, 0.5f, z => z.partHueBand,
                (z, v) => Host.WriteZone(z, zz => zz.partHueBand = v),
                () => Localization.PartHueBand, _ => Localization.PartHueBandTooltip);
            AddSlider(parent, "iroca-zone-chroma-threshold", 0f, 1f, z => z.chromaThreshold,
                (z, v) => Host.WriteZone(z, zz => zz.chromaThreshold = v),
                () => Localization.ChromaThreshold, z => z.UsesMaterialSelection ? Localization.ChromaThresholdMaterialTooltip : Localization.ChromaThresholdTooltip);
            var chromaCeiling = AddSlider(parent, "iroca-zone-chroma-ceiling", 0f, 1f, z => z.chromaCeiling,
                (z, v) => Host.WriteZone(z, zz => zz.chromaCeiling = v),
                () => Localization.ChromaCeiling, _ => Localization.ChromaCeilingTooltip);
            ClassicOnly(nameof(ColorZone.shadowForgivenessSatMin), shadowForgivenessSatMin);
            ClassicOnly(nameof(ColorZone.shadowValueFloor), shadowValueFloor);
            ClassicOnly(nameof(ColorZone.partSatCeiling), partSatCeiling);
            ClassicOnly(nameof(ColorZone.partHueBand), partHueBand);
            ClassicOnly(nameof(ColorZone.chromaCeiling), chromaCeiling);

            // ── 色の写り方(選んだ画素をどう塗るか。選択範囲は変えない) ──
            AddGroup(parent, "iroca-zone-group-recolor", () => Localization.ZoneGroupRecolor, null);
            AddToggle(parent, "iroca-zone-auto-recolor-anchor", z => z.autoRecolorAnchor, (z, v) => z.autoRecolorAnchor = v,
                () => Localization.AutoRecolorAnchor, _ => Localization.AutoRecolorAnchorTooltip);

            // ── マッチング距離の重み(内部の距離式そのもの。開発者向け) ──
            var weights = new VisualElement { name = "iroca-zone-dev-weights" };
            parent.Add(weights);
            // 距離の重みも照合(ColorZone.Matcher)だけが読むので、新しい選択のゾーンでは組ごと隠す。
            _refreshers.Add(z => {
                bool shown = Host.ShowDevParams(z, "weights", IrocaWindow.MatchingWeightsAreDefault(z));
                NoticeView.SetDisplay(weights, shown && !z.UsesMaterialSelection);
            });
            foreach (var field in SelectionDefaults.ClassicOnlyDeveloperZoneFields) {
                _classicOnly.Add(field, weights);
            }
            AddGroup(weights, "iroca-zone-group-matching", () => Localization.ZoneGroupMatching, null);
            AddSlider(weights, "iroca-zone-value-weight", 0f, 1f, z => z.valueWeight, (z, v) => Host.WriteZone(z, zz => zz.valueWeight = v),
                () => Localization.ValueWeight, _ => Localization.ValueWeightTooltip);
            AddSlider(weights, "iroca-zone-sat-dist-weight", 0f, 1f, z => z.satDistWeight,
                (z, v) => Host.WriteZone(z, zz => zz.satDistWeight = v),
                () => Localization.SatDistWeight, _ => Localization.SatDistWeightTooltip);
            AddSlider(weights, "iroca-zone-sat-ramp-scale", 0.01f, 0.5f, z => z.satRampScale,
                (z, v) => Host.WriteZone(z, zz => zz.satRampScale = v),
                () => Localization.SatRampScale, _ => Localization.SatRampScaleTooltip);

            var reset = new Button(() => Host.ResetZoneTuningFromCard(Zone)) { name = "iroca-zone-reset-tuning" };
            reset.AddToClassList(LineClass);
            parent.Add(reset);
            _refreshers.Add(z => {
                SetText(reset, Localization.ResetZoneTuning);
                SetTooltip(reset, z.UsesMaterialSelection ? Localization.ResetZoneTuningMaterialTooltip : Localization.ResetZoneTuningTooltip);
            });
        }

        // 連続領域モード(つながった塊だけに絞る)とシード。既定(自動アンカリング・シードなし)のまま使う人がほとんどなので、
        // カードの常時表示から詳細設定の「選択の範囲」へ移した(2026-10-04)。シードはプレビューの Shift+クリックでも置ける。
        private void BuildFloodFill(VisualElement parent) {
            AddToggle(parent, "iroca-zone-use-flood-fill", z => z.useFloodFill, (z, v) => z.useFloodFill = v,
                () => Localization.UseFloodFill, z => z.UsesMaterialSelection ? Localization.UseFloodFillMaterialTooltip : Localization.UseFloodFillTooltip);
            var seed = new VisualElement { name = "iroca-zone-seed" };
            seed.AddToClassList(UssClass + "__indent");
            parent.Add(seed);
            // 値とボタンは 2 行に分ける(1 行だと、設定列の下限幅では値が途中で切れて読めなかった)。
            var valueRow = Row(UssClass + "__row");
            valueRow.AddToClassList(LineClass);
            var seedLabel = new Label { name = "iroca-zone-seed-label" };
            seedLabel.AddToClassList(UssClass + "__field-label");
            var seedValue = new Label { name = "iroca-zone-seed-value" };
            seedValue.AddToClassList(UssClass + "__value");
            valueRow.Add(seedLabel);
            valueRow.Add(seedValue);
            seed.Add(valueRow);
            _labels.Add((seedLabel, 15f));
            // ボタン行は値と同じ列(ラベル幅ぶん右)から始め、どの項目の操作かを揃えて示す。
            var buttons = Row(UssClass + "__row");
            buttons.AddToClassList(LineClass);
            buttons.AddToClassList(UssClass + "__seed-buttons");
            // シードを「このゾーンに」置くための武装ボタン(Shift+クリックは対象ゾーンを暗黙に選ぶので、どのゾーンへ入るかが読めない)。
            var pick = new Button(() => Host.ToggleZoneSeedPick(Zone)) { name = "iroca-zone-seed-pick" };
            pick.AddToClassList(UssClass + "__half-button");
            var clear = new Button(() => Host.ClearZoneSeedFromCard(Zone)) { name = "iroca-zone-seed-clear" };
            clear.AddToClassList(UssClass + "__half-button");
            clear.AddToClassList("iroca-gap");
            buttons.Add(pick);
            buttons.Add(clear);
            seed.Add(buttons);
            _labels.Add((buttons, 15f));
            _refreshers.Add(z => {
                NoticeView.SetDisplay(seed, z.useFloodFill);
                if (!z.useFloodFill) {
                    return;
                }
                SetText(seedLabel, Localization.FloodFillSeedPoint);
                SetTooltip(seedLabel, Localization.FloodFillSeedHint);
                SetText(seedValue, z.seedUV.x >= 0f ? $"UV ({z.seedUV.x:F3}, {z.seedUV.y:F3})" 
                    : z.UsesMaterialSelection ? Localization.FloodFillSeedNotSetMaterial : Localization.FloodFillSeedNotSet);
                SetTooltip(seedValue, Localization.FloodFillSeedHint);
                bool armed = !string.IsNullOrEmpty(z.id) && Host.SeedPickZoneId == z.id;
                SetText(pick, armed ? Localization.FloodFillSeedPickActive : Localization.FloodFillSeedPick);
                SetTooltip(pick, Localization.FloodFillSeedPickTooltip);
                SetClass(pick, "iroca-button--on", armed);
                bool hasSeed = ZoneEdits.HasFloodFillSeed(z);
                SetText(clear, Localization.FloodFillClear);
                SetTooltip(clear, hasSeed ? Localization.FloodFillClearTooltip : Localization.FloodFillClearDisabledTooltip);
                SetEnabled(clear, hasSeed);
            });
        }

        internal static string AutoTuneTooltipFor(ColorZone z) => z.UsesMaterialSelection ? Localization.AutoTuneMaterialTooltip : Localization.AutoTuneTooltip;

        // 前の選び方だけが読む欄。新しい選択のゾーンでは動かしても何も起きないので隠す(値は変えない。要素も作ったまま)。
        private void ClassicOnly(string field, VisualElement element) {
            _classicOnly.Add(field, element);
            _refreshers.Add(z => NoticeView.SetDisplay(element, !z.UsesMaterialSelection));
        }

        private Label AddGroup(VisualElement parent, string elementName, System.Func<string> text, string tooltip) {
            var label = new Label { name = elementName };
            label.AddBoldClass(UssClass + "__group");
            parent.Add(label);
            _refreshers.Add(_ => SetText(label, text()));
            return label;
        }

        private Slider AddSlider(VisualElement parent, string elementName, float min, float max,
            System.Func<ColorZone, float> get, System.Action<ColorZone, float> set,
            System.Func<string> label, System.Func<ColorZone, string> tooltip, System.Func<ColorZone, bool> enabled = null) {
            var slider = new Slider("-", min, max) { name = elementName, showInputField = true };
            slider.AddToClassList(LineClass);
            // ドラッグなどは 3 桁に丸めて書き、打ち込みは打ったまま書く。見せるのは 3 桁(自動調整が書く桁の長い値も、利用者が
            // 触らない限り変えない。RoundedSliderInput)。
            var input = new RoundedSliderInput(slider, v => {
                var z = Zone;
                if (z != null) {
                    set(z, v);
                }
            });
            parent.Add(slider);
            _labels.Add((slider.labelElement, 0f));
            _refreshers.Add(z => {
                SetLabel(slider, label());
                SetTooltip(slider, tooltip(z));
                input.Show(get(z));
                SetEnabled(slider, enabled == null || enabled(z));
            });
            return slider;
        }

        private Toggle AddToggle(VisualElement parent, string elementName,
            System.Func<ColorZone, bool> get, System.Action<ColorZone, bool> set,
            System.Func<string> label, System.Func<ColorZone, string> tooltip,
            System.Func<ColorZone, bool> enabled = null, bool indent = false) {
            var toggle = new Toggle { name = elementName };
            toggle.AddToClassList(LineClass);
            if (indent) {
                toggle.AddToClassList(UssClass + "__indent");
            }
            toggle.RegisterValueChangedCallback(e => {
                if (e.target == toggle) {
                    Host.WriteZone(Zone, z => set(z, e.newValue));
                }
            });
            parent.Add(toggle);
            _refreshers.Add(z => {
                IrocaParts.SetText(toggle, label());
                SetTooltip(toggle, tooltip(z));
                bool v = get(z);
                if (toggle.value != v) {
                    toggle.SetValueWithoutNotify(v);
                }
                SetEnabled(toggle, enabled == null || enabled(z));
            });
            return toggle;
        }

        /// <summary>
        /// ゾーンの状態を要素へ写す(前と同じなら触らない)。<paramref name="collapsed"/> = 本文を畳む、<paramref name="current"/> =
        /// いま直しているゾーンの枠を出す。
        /// </summary>
        public void Refresh(ColorZone zone, bool collapsed, bool current, bool animate = false) {
            if (zone == null) {
                return;
            }
            foreach (var r in _refreshers) {
                r(zone);
            }
            if (_collapsed != collapsed) {
                _collapsed = collapsed;
                EnableInClassList(UssClass + "--collapsed", collapsed);
                SetHeaderFocusable(collapsed);
                Fold(animate);
            }
            SetClass(this, UssClass + "--current", current);
        }

        // 見出しに Tab で止まるのは畳んでいる間だけ(開いたカードは中の欄に止まる)。キーで開いたら、フォーカスを見出しから有効の
        // スイッチへ移す(名前の欄へ移すと、続けて打ったキーが名前に入る)。マウスで開いたときは外すだけ。
        private void SetHeaderFocusable(bool on) {
            bool focused = !on && _header.focusController?.focusedElement == _header;
            if (focused && _openedByKey) {
                _enabled.Focus();
            } else if (focused) {
                _header.Blur();
            }
            _openedByKey = false;
            _header.focusable = on;
        }

        // 開閉の長さ。1 枚が開くとき別の 1 枚が畳まれるので、高さに関わらず同じにする(違えると、下の物が行き来する)。
        internal const float FoldMs = 240f;

        // 本文の箱を開く・畳む。畳んだ本文は、全部開いたときの高さを測れるように、隠して並べておく(--folded)。入力のフォーカスが入らない
        // よう、押せなくもする。動いている間は本文を絶対配置にする(普通に置くと、本文の高さまで箱の高さに押さえられて測れない)。
        private void Fold(bool animate) {
            bool open = !_collapsed;
            float from = _foldK;
            if (open) {
                _body.SetEnabled(true);
            }
            RemoveFromClassList(UssClass + "--folded");
            AddToClassList(UssClass + "--folding");
            _fold.Run(FoldMs, k => {
                _foldK = Mathf.Lerp(from, open ? 1f : 0f, k);
                float h = _body.layout.height;
                _clip.style.height = float.IsNaN(h) ? 0f : RevealBox.OnPixel(h * _foldK);
            }, () => {
                RemoveFromClassList(UssClass + "--folding");
                EnableInClassList(UssClass + "--folded", !open);
                _clip.style.height = open ? StyleKeyword.Null : new StyleLength(0f);
                _body.SetEnabled(open);
                _section.Refresh();
            }, IrocaTween.Even);
            if (!animate) {
                _fold.Finish();
            }
        }

        /// <summary>
        /// 本文を <paramref name="host"/> へ移す(「広げる」の設定の板)。null ならカードへ戻す。同じ本文を使うので、入力・ツールチップ・使えない
        /// 理由は、どちらで見ても同じになる。
        /// </summary>
        internal void LendBody(VisualElement host) {
            var to = host ?? _clip;
            if (_body.parent == to) {
                return;
            }
            bool lent = host != null;
            to.Add(_body);
            EnableInClassList(UssClass + "--lent", lent);
            _body.EnableInClassList(UssClass + "__body--lent", lent);
            _body.SetEnabled(lent || !_collapsed);
        }

        /// <summary>
        /// 全部のカードを開いたとき(詳細設定は閉じた高さで数える)に、今の高さより増える分。畳んだカードは本文の高さを足し、
        /// 詳細設定を開いているカードはその中身の高さを引く。詳細設定は開けば中身だけで列を越えやすく、開いたのは使う人なので、
        /// その分は列をスクロールしてもらう(2026-11-12 のユーザーの要望: 詳細設定の開け閉めで畳む/開くが変わらないように)。
        /// </summary>
        public float ExtraHeightIfAllOpen() {
            // 本文の高さのうち、欄の高さにまだ入っていない分。畳んだカードと、本文を「広げる」の板へ貸しているカード(箱が空)で 0 より
            // 大きい。どちらも前の配置の値どうしなので、開閉・貸し借りの直後でも食い違わない。
            float extra = 0f;
            float h = _body.layout.height, held = _clip.layout.height;
            if (!float.IsNaN(h) && !float.IsNaN(held)) {
                extra += Mathf.Max(0f, h + _body.resolvedStyle.marginTop + _body.resolvedStyle.marginBottom - held);
            }
            // 中身そのものでなく、切り抜く箱の高さを引く。開け閉めの途中は箱の方が低く、本文の高さに入っているのは箱の分だけ。
            float d = _details.contentContainer.parent.layout.height;
            if (!float.IsNaN(d)) {
                extra -= d;
            }
            return extra;
        }

        /// <summary>
        /// 欄のラベルの幅を合わせる(設定列の幅と言語で決まる。実行時の値なので C# で付ける)。
        /// </summary>
        public void ApplyLabelWidth(float labelWidth) {
            if (Mathf.Approximately(labelWidth, _appliedLabelWidth)) {
                return;
            }
            _appliedLabelWidth = labelWidth;
            foreach (var (label, indent) in _labels) {
                if (label == null) {
                    continue;
                }
                float w = labelWidth - indent;
                // ボタンの行は、値の列(ラベルの幅ぶん右)から始める。
                if (label.ClassListContains(UssClass + "__seed-buttons")) {
                    label.style.marginLeft = w;
                    continue;
                }
                label.style.width = w;
                label.style.minWidth = w;
                label.style.maxWidth = w;
            }
        }

        private void OnCardPointerDown(PointerDownEvent e) {
            if (Pressed(e.target as VisualElement)) {
                _section.BeginPress();
            }
        }

        /// <summary>
        /// 見出しでキーを押した。畳んだカードの見出しそのものにフォーカスがあるときの Enter・Space だけ、カードを押したのと同じにする
        /// (スイッチの上の Space は、スイッチだけを切り替える)。internal はテストも呼ぶため。戻り値 = 使ったキーか。
        /// </summary>
        internal bool KeyPressed(VisualElement target, KeyCode key) {
            if (target != _header || !_collapsed
                || (key != KeyCode.Return && key != KeyCode.KeypadEnter && key != KeyCode.Space)) {
                return false;
            }
            _openedByKey = Pressed(_header);
            return true;
        }

        /// <summary>
        /// カードのどこかを押した(<paramref name="target"/> = 押した要素。internal はテストも呼ぶため)。押したゾーンを直す対象に
        /// する。× は押したゾーンを消すだけで、直す対象を替えない(替えると、消した後に同じ位置の別のゾーンが直す対象になる)。
        /// 畳んだカードを押したら、ほかのカードの欄(色のウィンドウ・打ちかけの入力)を手放す: 押した人は次へ移った。手放さないと、使用中
        /// として畳む/開くの切り替えを待ち、押したカードが開かない(ZoneListSection.ZoneToExpand)。
        /// 戻り値 = このカードを直す対象にした(× を押した・ゾーンが消えているなら false)。
        /// </summary>
        internal bool Pressed(VisualElement target) {
            if (target != null && (target == _remove || _remove.Contains(target))) {
                return false;
            }
            int index = _section.IndexOf(this);
            if (index < 0) {
                return false;
            }
            if (_collapsed) {
                Host.ReleaseZoneFields();
            }
            _section.NotePressed(this);
            Host.SetCurrentZoneIndex(index);
            return true;
        }

        /// <summary>このカードの本文の入力欄(スライダーの数値欄を含む)に打っている途中か。</summary>
        public bool BodyTextFocused => _focusedText != null;

        /// <summary>本文の入力欄のフォーカスを外す(打ちかけの値はこのカードのゾーンに入る)。</summary>
        public void BlurBodyText() {
            var leaf = _focusedText;
            _focusedText = null;
            if (leaf == null) {
                return;
            }
            leaf.Blur();
            InputFieldOf(leaf)?.Blur();
        }

        // フォーカスの出入りは本文で見る(パネルの focusedElement は、スライダーの数値欄に打っている間もスライダーを返し、
        // 数値欄かどうかが分からない。出入りのイベントは打っている要素そのものを指す。2026-12-10 に両方のバージョンで確かめた)。
        private void OnBodyFocusIn(FocusInEvent e) {
            var target = e.target as VisualElement;
            _focusedText = InputFieldOf(target) != null ? target : null;
        }

        private void OnBodyFocusOut(FocusOutEvent e) {
            if (e.target == _focusedText) {
                _focusedText = null;
            }
        }

        // e を含む本文の入力欄(無ければ null)。
        private VisualElement InputFieldOf(VisualElement e) {
            for (; e != null && e != _body; e = e.parent) {
                if (e.ClassListContains(TextInputBaseField<string>.ussClassName)) {
                    return e;
                }
            }
            return null;
        }

        private void OnRemoveClicked() {
            int index = _section.IndexOf(this);
            if (index >= 0) {
                Host.RemoveZoneFromCard(index);
                _section.Refresh();
            }
        }

        private static VisualElement Row(string className) {
            var row = new VisualElement();
            row.AddToClassList(className);
            return row;
        }

        internal static void SetText(TextElement e, string text) {
            if (e.text != text) {
                e.text = text;
            }
        }

        private static void SetLabel<T>(BaseField<T> field, string text) {
            if (field.label != text) {
                field.label = text;
            }
        }

        /// <summary>欠けうる名前の全文を 1 行目に足したツールチップ(名前が空なら説明だけ)。</summary>
        internal static string TooltipWithName(string fullName, string tooltip)
            => string.IsNullOrEmpty(fullName) ? tooltip : fullName + "\n" + tooltip;

        internal static void SetTooltip(VisualElement e, string tooltip) {
            if (e != null && e.tooltip != tooltip) {
                e.tooltip = tooltip;
            }
        }

        internal static void SetClass(VisualElement e, string className, bool on) {
            if (e.ClassListContains(className) != on) {
                e.EnableInClassList(className, on);
            }
        }

        private static void SetEnabled(VisualElement e, bool on) {
            if (e.enabledSelf != on) {
                e.SetEnabled(on);
            }
        }
    }

    /// <summary>元の色と変更先の色の小さい見本(畳んだカードと、「広げる」のゾーンの一覧)。まだ決めていない色は枠だけ。</summary>
    internal sealed class ZoneChip : VisualElement {
        public const string UssClass = "iroca-zone-chip";

        public readonly VisualElement From, To;

        public ZoneChip() {
            AddToClassList(UssClass);
            From = Half("--from");
            To = Half("--to");
        }

        private VisualElement Half(string side) {
            var e = new VisualElement { pickingMode = PickingMode.Ignore };
            e.AddToClassList(UssClass + "__half");
            e.AddToClassList(UssClass + "__half" + side);
            Add(e);
            return e;
        }

        public void Show(ColorZone z) {
            Paint(From, z.sampleColor, z.HasSampleColor);
            Paint(To, z.targetColor, z.HasTargetColor);
        }

        private static void Paint(VisualElement half, Color color, bool set) {
            StyleColor want = set ? new StyleColor(new Color(color.r, color.g, color.b, 1f)) : new StyleColor(StyleKeyword.Null);
            if (half.style.backgroundColor != want) {
                half.style.backgroundColor = want;
            }
        }
    }
}
