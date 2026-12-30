// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウの上の行(UI Toolkit): ロゴ・元テクスチャの欄と「閉じる」・マニュアル・「…」(言語・編集内容のリセット・クレジット)。
    // 毎回は使わないものは「…」にまとめる(前は言語の 3 つのボタンとリセットを並べていて、狭いウィンドウで右のボタンが押し出された)。
    public partial class IrocaWindow {
        [System.NonSerialized] private VisualElement _head, _headTexture;
        [System.NonSerialized] private Label _headHeading;
        [System.NonSerialized] private ObjectField _textureField;
        [System.NonSerialized] private Button _closeTextureButton, _manualButton, _moreButton;

        [System.NonSerialized] private IrocaLogo _logo;

        private VisualElement BuildHead() {
            _textureField = new ObjectField { name = "iroca-texture-field", objectType = typeof(Texture2D), allowSceneObjects = false };
            _textureField.AddToClassList("iroca-head__texture-field");
            _textureField.RegisterValueChangedCallback(e => {
                var tex = e.newValue as Texture2D;
                if (tex != (_pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture)) {
                    // 切り替えは次の Layout(ほかの欄は IMGUI で、描いている途中に編集内容を替えない)。
                    RequestSourceTextureSwitch(tex);
                    RequestRepaint();
                }
            });
            _closeTextureButton = new IconButton("x", () => {
                RequestSourceTextureSwitch(null);
                RequestRepaint();
            }, "iroca-button--quiet iroca-button--square iroca-button--edge") { name = "iroca-texture-close" };
            // ジョブ中に止める範囲(「…」は止めない)。
            _headTexture = IrocaParts.Div("iroca-head__texture", _textureField, _closeTextureButton);
            _headTexture.name = "iroca-texture-row";

            _manualButton = new Button(IrocaManual.Open) { name = "iroca-head-manual" };
            _manualButton.AddToClassList("iroca-button--quiet");
            _manualButton.AddToClassList("iroca-head__manual");
            _moreButton = new IconButton("more", OpenMoreMenu, "iroca-button--quiet iroca-button--square iroca-button--edge") { name = "iroca-head-more" };

            _logo = new IrocaLogo { name = "iroca-head-logo" };
            _logo.DyeingChanged += RefreshLogo;

            _headHeading = IrocaParts.Heading("iroca-head-heading");
            _headHeading.AddToClassList("iroca-head__heading");
            _head = IrocaParts.Div("iroca-head", _logo, _headHeading, _headTexture, _manualButton, _moreButton);
            _head.name = "iroca-head";
            return _head;
        }

        private void RefreshHead() {
            if (_head == null) {
                return;
            }
            var shownTex = _pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture;
            if (_textureField.value != shownTex) {
                _textureField.SetValueWithoutNotify(shownTex);
            }
            // 狭いウィンドウでは長い名前が欄の中で切れるので、パスの全文をツールチップの 1 行目に出す。
            SetTooltip(_textureField, _textureTip.Text(shownTex, Localization.TextureTooltip));
            // 場所は空けておく(テクスチャを開くたびに、欄の幅が変わらないように)。
            _closeTextureButton.style.visibility = shownTex != null ? Visibility.Visible : Visibility.Hidden;
            SetTooltip(_closeTextureButton, Localization.CloseTextureTooltip);
            SetText(_headHeading, Localization.StepTexture);
            SetText(_manualButton, Localization.Manual);
            SetTooltip(_manualButton, Localization.ManualTooltip);
            SetTooltip(_moreButton, Localization.MoreMenuTooltip);
            RefreshLogo();
        }

        // 染めている間は、直すゾーンや色を替えるたびに付いていく。ゾーンが無い・色が未指定なら元の色。
        private void RefreshLogo() {
            var zones = Session?.zones;
            int i = CurrentZoneIndex;
            Color? color = null;
            if (_logo.Dyeing && zones != null && i >= 0 && i < zones.Count && zones[i].HasTargetColor) {
                Color c = zones[i].targetColor;
                c.a = 1f;
                color = c;
            }
            _logo.Dye(color);
        }

        private void OpenMoreMenu() {
            var menu = new GenericMenu();
            foreach (var mode in new[] { LanguageMode.Auto, LanguageMode.Japanese, LanguageMode.English }) {
                menu.AddItem(new GUIContent(Localization.MenuLanguage + "/" + LanguageLabel(mode)), Localization.CurrentLanguage == mode,
                    () => SetLanguage(mode));
            }
            menu.AddSeparator("");
            // メニューの項目にはツールチップが出ないので、押せないときは理由を項目の字に書く。
            string blocked = SourceTexture == null ? Localization.MenuResetNeedsTexture : IsJobBlockingUI ? Localization.MenuResetDuringJob : null;
            if (blocked == null) {
                menu.AddItem(new GUIContent(Localization.MenuReset), false, OnResetClicked);
            } else {
                menu.AddDisabledItem(new GUIContent(blocked));
            }
            menu.AddSeparator("");
            // 狭いウィンドウでは、上の行に「マニュアル」のボタンを出さない。
            if (_manualButton.resolvedStyle.display == DisplayStyle.None) {
                menu.AddItem(new GUIContent(Localization.Manual), false, IrocaManual.Open);
            }
            menu.AddItem(new GUIContent(Localization.Credit), false, ShowCredit);
            menu.DropDown(_moreButton.worldBound);
        }

        private static void ShowCredit() {
            if (EditorUtility.DisplayDialog(Localization.CreditTitle, Localization.CreditBody, Localization.CreditOpenList, Localization.CreditClose)) {
                Application.OpenURL(Localization.CreditsUrl);
            }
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
                // 確認の画面の間にテクスチャが外れた・ジョブが始まったなら、何もしない(項目を無効にする条件と同じ)。
                if (SourceTexture != null && !IsJobBlockingUI) {
                    CancelZoneDrag();
                    ResetCurrentSession();
                }
                RequestRepaint();
            }
        }
    }
}
