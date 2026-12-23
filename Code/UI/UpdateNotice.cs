// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;

namespace Iroca {
    /// <summary>
    /// 新しい版のお知らせ(<see cref="UpdateCheck"/>。帯は IrocaWindow.TopSection が描く)と、Preferences の「いろか」の頁(お知らせを止める項目と、
    /// スポイトのクリックで自動調整するかの項目)。
    /// 更新は VCC / ALCOM で行うので、ここでは変更履歴とマニュアルの手順へ案内するだけにする。
    /// </summary>
    internal static class UpdateNotice {
        public const string PreferencesPath = "Preferences/いろか";
        // マニュアルの「入れ方と更新」の節(帯の「更新のしかた」が開く)。
        internal const string ManualAnchor = "#install-update";

        /// <summary>
        /// 帯を出すか(ウィンドウの上の閉じられるお知らせの数に入れる)。頃合いなら確認も始める。
        /// </summary>
        public static bool BannerShown() {
            UpdateCheck.CheckIfDue();
            return UpdateCheck.AvailableVersion != null;
        }

        [SettingsProvider]
        static SettingsProvider CreatePreferences() {
            return new SettingsProvider(PreferencesPath, SettingsScope.User) {
                label = Localization.PreferencesLabel,
                guiHandler = _ => {
                    EditorGUILayout.Space(4);
                    // スポイトでクリックしたら、その場で自動調整までかけてから塗るか(IrocaWindow.AutoTuneOnPick。2026-11-23)。
                    // ウィンドウの縦幅を使わないよう、PC ごとの設定の置き場であるここに置く。
                    bool autoTune = EditorGUILayout.ToggleLeft(
                        TempContent.Of(Localization.AutoTuneOnPickToggle, Localization.AutoTuneOnPickToggleTooltip),
                        IrocaWindow.AutoTuneOnPick);
                    if (autoTune != IrocaWindow.AutoTuneOnPick) {
                        IrocaWindow.AutoTuneOnPick = autoTune;
                    }
                    EditorGUILayout.Space(4);
                    bool enabled = EditorGUILayout.ToggleLeft(
                        TempContent.Of(Localization.UpdateCheckToggle, Localization.UpdateCheckToggleTooltip),
                        UpdateCheck.Enabled);
                    if (enabled != UpdateCheck.Enabled) {
                        UpdateCheck.Enabled = enabled;
                    }
                    EditorGUILayout.LabelField(Localization.UpdateCheckPrivacy, EditorStyles.wordWrappedMiniLabel);
                },
                keywords = new[] { "update", "version", "更新", "版", "auto-tune", "eyedropper", "自動調整", "スポイト" },
            };
        }
    }
}
