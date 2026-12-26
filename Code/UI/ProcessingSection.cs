// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 設定列の「加工設定」の欄(UI Toolkit。docs/ui-toolkit-migration.md の段 5a)。全部のゾーンに共通の、塗りの縁と隙間の処理
    /// (エッジぼかし・縁のドット回収・境界クリーンアップ)と、「詳細設定」の折りたたみの中の内部パラメータ(穴埋め・境界復元・
    /// 境界クリーンアップの半径)。既定値のまま使う項目なので、既定で畳む(2026-10-04)。
    ///
    /// 状態はウィンドウの文書(IrocaSessionState)とウィンドウの開閉のフィールドにあり、ここは写すだけ(<see cref="Refresh"/>。SetValueWithoutNotify、
    /// 前と同じなら触らない)。書くのは要素のコールバックからウィンドウの入口(<see cref="IrocaWindow.WriteProcessing"/>)へ。
    /// </summary>
    internal sealed class ProcessingSection : VisualElement {
        public const string UssClass = "iroca-processing";

        // 字下げ(IMGUI の EditorGUI.indentLevel 1 段と同じ幅)。
        internal const float IndentWidth = 15f;

        private IrocaWindow Host { get; }

        private readonly Foldout _foldout, _details;
        private readonly Toggle _foldoutToggle, _detailsToggle;

        // 状態から要素へ写す手順(要素ごとに 1 つ。作るときに足す)と、ラベルの幅を合わせる欄(ラベルの要素・字下げ)。
        private readonly List<System.Action<IrocaSessionState>> _refreshers = new List<System.Action<IrocaSessionState>>();
        private readonly List<(VisualElement label, float indent)> _labels = new List<(VisualElement label, float indent)>();
        private float _appliedLabelWidth = -1f;

        // 前の選び方だけが読む欄の名前と、その欄の要素(テストが SelectionDefaults の一覧と突き合わせる)。
        internal IReadOnlyDictionary<string, VisualElement> ClassicOnlyElements => _classicOnly;
        private readonly Dictionary<string, VisualElement> _classicOnly = new Dictionary<string, VisualElement>();

        public ProcessingSection(IrocaWindow host) {
            Host = host;
            name = "iroca-processing";
            AddToClassList(UssClass);

            _foldout = new Foldout { name = "iroca-processing-foldout", value = false };
            _foldout.AddToClassList(UssClass + "__foldout");
            _foldoutToggle = _foldout.Q<Toggle>();
            _foldout.text = "-";   // 見出しのラベルを作らせる(文言は Refresh)
            _foldout.Q<Label>(className: Foldout.textUssClassName)?.AddBoldClass(UssClass + "__title");
            // 中身の左の字下げを外すための目印(USS は自分の名前だけで選ぶ)。
            _foldout.Q(className: Foldout.contentUssClassName)?.AddToClassList(UssClass + "__content");
            _foldout.RegisterValueChangedCallback(e => {
                if (e.target == _foldout) {
                    Host.ProcessingFoldout = e.newValue;
                    Refresh();
                }
            });
            Add(_foldout);
            var body = _foldout.contentContainer;

            // スライダーの範囲は Core が範囲の外の値を丸める範囲と同じ定数(RecolorValueRanges。点検 A-8)。
            AddSlider(body, "iroca-processing-edge-feather", RecolorValueRanges.EdgeFeatherMin, RecolorValueRanges.EdgeFeatherMax,
                s => s.edgeFeather, (s, v) => s.edgeFeather = v,
                () => Localization.EdgeFeather, _ => Localization.EdgeFeatherTooltip);
            var antiAliasCleanup = AddIntSlider(body, "iroca-processing-aa-cleanup",
                RecolorValueRanges.AntiAliasCleanupMin, RecolorValueRanges.AntiAliasCleanupMax,
                s => s.antiAliasCleanup, (s, v) => s.antiAliasCleanup = v,
                () => Localization.AntiAliasCleanup, _ => Localization.AntiAliasCleanupTooltip);
            AddToggle(body, "iroca-processing-decontamination", s => s.useDecontamination, (s, v) => s.useDecontamination = v,
                () => Localization.UseDecontamination, () => Localization.UseDecontaminationTooltip);

            // 内部パラメータ（穴埋め・境界復元・α分解半径）は折りたたみの中へ。
            //
            // 以前はゾーンリスト上部の「通常 / 上級」トグルで出し分けていたが、ゾーン側にも「詳細設定」の折りたたみがあり、同じ
            // 「どこまで見せるか」の軸を 2 つの操作で制御していた（さらにプリセットの「詳細」もあって三重）。モードトグルを廃し、
            // 「畳まれた折りたたみを開く」の一段に統一する（2026-09-11 の UX 見直し）。
            _details = new Foldout { name = "iroca-processing-details", value = false };
            _details.AddToClassList(UssClass + "__details");
            _detailsToggle = _details.Q<Toggle>();
            _details.Q(className: Foldout.contentUssClassName)?.AddToClassList(UssClass + "__content");
            _details.RegisterValueChangedCallback(e => {
                if (e.target == _details) {
                    Host.ProcessingDetailFoldout = e.newValue;
                    Refresh();
                }
            });
            body.Add(_details);
            var details = _details.contentContainer;
            var holeFillPasses = AddIntSlider(details, "iroca-processing-hole-fill-passes",
                RecolorValueRanges.HoleFillPassesMin, RecolorValueRanges.HoleFillPassesMax,
                s => s.holeFillPasses, (s, v) => s.holeFillPasses = v,
                () => Localization.HoleFillPasses, _ => Localization.HoleFillPassesTooltip, indent: true);
            var holeFillMinNeighbors = AddIntSlider(details, "iroca-processing-hole-fill-min-neighbors",
                RecolorValueRanges.HoleFillMinNeighborsMin, RecolorValueRanges.HoleFillMinNeighborsMax,
                s => s.holeFillMinNeighbors, (s, v) => s.holeFillMinNeighbors = v,
                () => Localization.HoleFillMinNeighbors, _ => Localization.HoleFillMinNeighborsTooltip, indent: true);
            var relaxedSatMin = AddSlider(details, "iroca-processing-relaxed-sat-min", RelaxedSatMinMin, RelaxedSatMinMax,
                s => s.relaxedSatMin, (s, v) => s.relaxedSatMin = v,
                () => Localization.RelaxedSatMin, _ => Localization.RelaxedSatMinTooltip, indent: true);
            // relaxedSatRamp は出さない。緩和マッチで使わなくなり、動かしても何も変わらないため。
            // 値はプリセット・セッションの保存形式の互換のためにだけ残している(処理は読まない)。
            // 半径は境界クリーンアップがオンのときだけ使われる(オフでは押せなくして、ツールチップで理由を出す)。
            AddIntSlider(details, "iroca-processing-decontamination-radius",
                RecolorValueRanges.DecontaminationRadiusMin, RecolorValueRanges.DecontaminationRadiusMax,
                s => s.decontaminationRadius, (s, v) => s.decontaminationRadius = v,
                () => Localization.DecontaminationRadius,
                s => s.useDecontamination ? Localization.DecontaminationRadiusTooltip : Localization.DecontaminationRadiusDisabledTooltip,
                indent: true, enabled: s => s.useDecontamination);
            ClassicOnly(nameof(RecolorSettings.antiAliasCleanup), antiAliasCleanup);
            ClassicOnly(nameof(RecolorSettings.holeFillPasses), holeFillPasses);
            ClassicOnly(nameof(RecolorSettings.holeFillMinNeighbors), holeFillMinNeighbors);
            ClassicOnly(nameof(RecolorSettings.relaxedSatMin), relaxedSatMin);
        }

        // 全部のゾーンが新しい選択のとき、動かしても何も起きない欄を隠す(値は変えない。要素も作ったまま)。
        private void ClassicOnly(string field, VisualElement element) {
            _classicOnly.Add(field, element);
            _refreshers.Add(s => NoticeView.SetDisplay(element, SelectionDefaults.ClassicSettingsApply(s.zones)));
        }

        // 境界復元の彩度の下限のスライダーの範囲(変更前の IMGUI と同じ。Core は丸めない値)。
        private const float RelaxedSatMinMin = 0f;
        private const float RelaxedSatMinMax = 0.2f;

        /// <summary>ウィンドウの文書と開閉の状態を写す(前と同じなら触らない)。</summary>
        public void Refresh() {
            bool open = Host.ProcessingFoldout;
            if (_foldout.value != open) {
                _foldout.SetValueWithoutNotify(open);
            }
            // 開いているときだけ下に間を空ける(変更前の IMGUI と同じ。畳んだ見出しの下は詰める)。
            ZoneCard.SetClass(this, UssClass + "--open", open);
            if (_foldout.text != Localization.Processing) {
                _foldout.text = Localization.Processing;
            }
            ZoneCard.SetTooltip(_foldoutToggle, Localization.ProcessingTooltip);
            bool detailsOpen = Host.ProcessingDetailFoldout;
            if (_details.value != detailsOpen) {
                _details.SetValueWithoutNotify(detailsOpen);
            }
            if (_details.text != Localization.ProcessingDetailFoldout) {
                _details.text = Localization.ProcessingDetailFoldout;
            }
            var session = Host.Session;
            ZoneCard.SetTooltip(_detailsToggle, SelectionDefaults.ClassicSettingsApply(session?.zones)
                ? Localization.ProcessingDetailFoldoutTooltip : Localization.ProcessingDetailFoldoutMaterialTooltip);
            if (!open || session == null) {
                return;
            }
            foreach (var r in _refreshers) {
                r(session);
            }
        }

        /// <summary>欄のラベルの幅を合わせる(設定列の幅と言語で決まる。実行時の値なので C# で付ける)。</summary>
        public void ApplyLabelWidth(float labelWidth) {
            if (Mathf.Approximately(labelWidth, _appliedLabelWidth)) {
                return;
            }
            _appliedLabelWidth = labelWidth;
            foreach (var (label, indent) in _labels) {
                float w = labelWidth - indent;
                label.style.width = w;
                label.style.minWidth = w;
                label.style.maxWidth = w;
            }
        }

        private Slider AddSlider(VisualElement parent, string elementName, float min, float max,
            System.Func<IrocaSessionState, float> get, System.Action<IrocaSessionState, float> set,
            System.Func<string> label, System.Func<IrocaSessionState, string> tooltip, bool indent = false) {
            var slider = new Slider("-", min, max) { name = elementName, showInputField = true };
            AddField(parent, slider, indent);
            // ドラッグなどは 3 桁に丸めて書き、打ち込みは打ったまま書く。見せるのは 3 桁(RoundedSliderInput)。
            var input = new RoundedSliderInput(slider, v => Host.WriteProcessing(s => set(s, v)));
            _refreshers.Add(s => {
                SetLabel(slider, label());
                ZoneCard.SetTooltip(slider, tooltip(s));
                input.Show(get(s));
            });
            return slider;
        }

        private SliderInt AddIntSlider(VisualElement parent, string elementName, int min, int max,
            System.Func<IrocaSessionState, int> get, System.Action<IrocaSessionState, int> set,
            System.Func<string> label, System.Func<IrocaSessionState, string> tooltip,
            bool indent = false, System.Func<IrocaSessionState, bool> enabled = null) {
            var slider = new SliderInt("-", min, max) { name = elementName, showInputField = true };
            AddField(parent, slider, indent);
            slider.RegisterValueChangedCallback(e => {
                if (e.target == slider) {
                    Host.WriteProcessing(s => set(s, e.newValue));
                }
            });
            _refreshers.Add(s => {
                SetLabel(slider, label());
                ZoneCard.SetTooltip(slider, tooltip(s));
                int v = Mathf.Clamp(get(s), min, max);
                if (slider.value != v) {
                    slider.SetValueWithoutNotify(v);
                }
                SetEnabled(slider, enabled == null || enabled(s));
            });
            return slider;
        }

        private void AddToggle(VisualElement parent, string elementName,
            System.Func<IrocaSessionState, bool> get, System.Action<IrocaSessionState, bool> set,
            System.Func<string> label, System.Func<string> tooltip) {
            var toggle = new Toggle("-") { name = elementName };
            AddField(parent, toggle, false);
            toggle.RegisterValueChangedCallback(e => {
                if (e.target == toggle) {
                    Host.WriteProcessing(s => set(s, e.newValue));
                }
            });
            _refreshers.Add(s => {
                SetLabel(toggle, label());
                ZoneCard.SetTooltip(toggle, tooltip());
                bool v = get(s);
                if (toggle.value != v) {
                    toggle.SetValueWithoutNotify(v);
                }
            });
        }

        private void AddField<T>(VisualElement parent, BaseField<T> field, bool indent) {
            field.AddToClassList(UssClass + "__field");
            if (indent) {
                field.AddToClassList(UssClass + "__indent");
            }
            // 数値欄の高さを USS で詰めるための目印(標準の部品の中身は Unity の名前の定数で引き、USS は自分の名前だけで選ぶ)。
            field.Q(className: BaseSlider<float>.textFieldClassName)?.AddToClassList(UssClass + "__slider-input");
            parent.Add(field);
            _labels.Add((field.labelElement, indent ? IndentWidth : 0f));
        }

        private static void SetLabel<T>(BaseField<T> field, string text) {
            if (field.label != text) {
                field.label = text;
            }
        }

        private static void SetEnabled(VisualElement e, bool on) {
            if (e.enabledSelf != on) {
                e.SetEnabled(on);
            }
        }
    }
}
