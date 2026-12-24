// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウの上のツールバー(UI Toolkit。docs/ui-toolkit-migration.md の段 2)。
    // 言語の切り替え・リセット・マニュアル・クレジット。Unity の標準のツールバーの部品を、標準の見た目のまま使う。
    // 言語の切り替えとクレジットはジョブ中でも押せる(待ち時間に触れて困らない)。リセットはテクスチャが無いときとジョブ中は無効。
    public partial class IrocaWindow {
        [System.NonSerialized] private Toolbar _toolbar;
        [System.NonSerialized] private VisualElement _langToggles;
        [System.NonSerialized] private ToolbarToggle[] _langToggleList;
        [System.NonSerialized] private ToolbarMenu _langMenu;
        [System.NonSerialized] private ToolbarButton _resetButton, _manualButton, _creditButton;
        // 言語の 3 つのボタンを並べたときの幅(並べて測れたときに覚える。言語が替わったら測り直す)。
        [System.NonSerialized] private float _langTogglesWidth;
        [System.NonSerialized] private bool _toolbarCompact;
        [System.NonSerialized] private LanguageMode _toolbarLang = (LanguageMode)(-1);

        private Toolbar BuildToolbar() {
            _toolbar = new Toolbar { name = "iroca-toolbar" };
            _toolbar.AddToClassList("iroca-window__header");

            _langToggles = new VisualElement { name = "iroca-toolbar-languages" };
            _langToggles.AddToClassList("iroca-toolbar__languages");
            _langToggleList = new ToolbarToggle[3];
            for (int i = 0; i < 3; i++) {
                var mode = (LanguageMode)i;
                var t = new ToolbarToggle();
                t.RegisterValueChangedCallback(e => {
                    // 選んでいる言語を押し直して外すことはしない(どれか 1 つが選ばれている)。
                    if (e.newValue) {
                        SetLanguage(mode);
                    } else {
                        t.SetValueWithoutNotify(Localization.CurrentLanguage == mode);
                    }
                });
                _langToggleList[i] = t;
                _langToggles.Add(t);
            }
            _toolbar.Add(_langToggles);

            // 狭いウィンドウでは言語を 1 つのボタンの選択肢にする(3 つ並べると右のボタンがウィンドウの外へ押し出される。2026-11-27)。
            // 選択肢の文言(「自動」は言語で変わる)は RefreshToolbar が入れる。
            _langMenu = new ToolbarMenu { name = "iroca-toolbar-language-menu" };
            NoticeView.SetDisplay(_langMenu, false);
            _toolbar.Add(_langMenu);

            var spacer = new VisualElement();
            spacer.AddToClassList("iroca-toolbar__spacer");
            _toolbar.Add(spacer);

            // 現在のテクスチャの編集内容(ゾーン・色・加工設定・マスク)を初期状態へ戻す逃げ道。確認の画面を挟み、Undo に載せる。
            _resetButton = new ToolbarButton(OnResetClicked) { name = "iroca-toolbar-reset" };
            _resetButton.AddToClassList("iroca-toolbar__reset");
            _resetButton.AddToClassList("iroca-toolbar__button");
            _toolbar.Add(_resetButton);

            _manualButton = new ToolbarButton(IrocaManual.Open) { name = "iroca-toolbar-manual" };
            _manualButton.AddToClassList("iroca-toolbar__button");
            _toolbar.Add(_manualButton);

            _creditButton = new ToolbarButton(() => {
                if (EditorUtility.DisplayDialog(Localization.CreditTitle, Localization.CreditBody,
                        Localization.CreditOpenList, Localization.CreditClose)) {
                    Application.OpenURL(Localization.CreditsUrl);
                }
            }) { name = "iroca-toolbar-credit" };
            _creditButton.AddToClassList("iroca-toolbar__button");
            _toolbar.Add(_creditButton);

            // まとめるかは、ツールバーの幅が変わったときと、中の字の幅が変わったとき(言語の切り替え。ツールバー自身の大きさは変わらない)に
            // 決め直す。まとめている間は 3 つ並べたときの幅を測らないので、出し入れを繰り返さない。
            foreach (var part in new VisualElement[] { _toolbar, _langToggles, _resetButton, _manualButton, _creditButton }) {
                part.RegisterCallback<GeometryChangedEvent>(_ => UpdateToolbarCompact());
            }
            _toolbarLang = (LanguageMode)(-1);
            return _toolbar;
        }

        private static string LanguageLabel(LanguageMode mode) {
            switch (mode) {
                case LanguageMode.Japanese:
                    return Localization.LangJapanese;
                case LanguageMode.English:
                    return Localization.LangEnglish;
                default:
                    return Localization.LangAuto;
            }
        }

        private void SetLanguage(LanguageMode mode) {
            if (Localization.CurrentLanguage == mode) {
                return;
            }
            Localization.CurrentLanguage = mode;
            Localization.SaveLanguagePreference();
            // 言語の切り替えも UI の版を進める(殻と別ウィンドウが描き直す)。
            RequestRepaint();
        }

        private void OnResetClicked() {
            if (SourceTexture == null || IsJobBlockingUI) {
                return;
            }
            if (EditorUtility.DisplayDialog(
                    Localization.Confirm, ResetConfirmMessage(BoundRecipe), Localization.ResetSession, Localization.Cancel)) {
                // 押したのはツールバー(UI Toolkit)なので、IMGUI の描画の途中ではない。その場で戻す。確認の画面の間にテクスチャが外れた・
                // ジョブが始まったなら、何もしない(ボタンを無効にする条件と同じ)。
                if (SourceTexture != null && !IsJobBlockingUI) {
                    CancelZoneDrag();
                    ResetCurrentSession();
                }
                RequestRepaint();
            }
        }

        /// <summary>状態をツールバーへ写す(UI の版が進んだとき。前と同じなら触らない)。</summary>
        private void RefreshToolbar() {
            if (_toolbar == null) {
                return;
            }
            var lang = Localization.CurrentLanguage;
            if (_toolbarLang != lang) {
                _toolbarLang = lang;
                for (int i = 0; i < 3; i++) {
                    _langToggleList[i].text = LanguageLabel((LanguageMode)i);
                    _langToggleList[i].tooltip = Localization.LanguageToolbarTooltip;
                }
                _langMenu.tooltip = Localization.LanguageToolbarTooltip;
                _langMenu.menu.ClearItems();
                for (int i = 0; i < 3; i++) {
                    var mode = (LanguageMode)i;
                    _langMenu.menu.AppendAction(LanguageLabel(mode), _ => SetLanguage(mode),
                        _ => Localization.CurrentLanguage == mode ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
                }
                _manualButton.text = Localization.Manual;
                _manualButton.tooltip = Localization.ManualTooltip;
                _creditButton.text = Localization.Credit;
                _creditButton.tooltip = Localization.CreditTooltip;
                _resetButton.text = Localization.ResetSession;
                // 文言の長さが変わるので、3 つ並べたときの幅を測り直す。
                _langTogglesWidth = 0f;
                SetToolbarCompact(false);
            }
            for (int i = 0; i < 3; i++) {
                _langToggleList[i].SetValueWithoutNotify((int)lang == i);
            }
            if (_langMenu.text != LanguageLabel(lang)) {
                _langMenu.text = LanguageLabel(lang);
            }

            // リセットが使えないときは、なぜ使えないか・どうすれば使えるかをツールチップで出す(無効の要素にもツールチップは出る)。
            bool noTexture = SourceTexture == null;
            bool job = IsJobBlockingUI;
            JobBlock.Apply(_resetButton, !noTexture && !job, !noTexture && JobBlock.Pending(this));
            string tip = noTexture ? Localization.ResetSessionDisabledNoTexture
                : job ? Localization.DisabledDuringJob
                : Localization.ResetSessionTooltip;
            if (_resetButton.tooltip != tip) {
                _resetButton.tooltip = tip;
            }
        }

        // 言語の 3 つのボタンを並べると、ツールバーに入りきらないか。並べて測れた幅で決める(1 つにまとめた後も、その幅で戻すかを見る)。
        private void UpdateToolbarCompact() {
            if (_toolbar == null) {
                return;
            }
            if (!_toolbarCompact) {
                float w = _langToggles.layout.width;
                if (!float.IsNaN(w) && w > 1f) {
                    _langTogglesWidth = w;
                }
            }
            if (_langTogglesWidth <= 0f) {
                return;
            }
            float right = _resetButton.layout.width + _resetButton.resolvedStyle.marginRight
                + _manualButton.layout.width + _creditButton.layout.width;
            float avail = _toolbar.layout.width;
            if (float.IsNaN(right) || float.IsNaN(avail) || avail <= 1f) {
                return;
            }
            SetToolbarCompact(avail < _langTogglesWidth + right);
        }

        private void SetToolbarCompact(bool compact) {
            _toolbarCompact = compact;
            NoticeView.SetDisplay(_langToggles, !compact);
            NoticeView.SetDisplay(_langMenu, compact);
        }
    }
}
