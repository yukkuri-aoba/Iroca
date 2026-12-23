// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// ウィンドウの上部の、AI が動かない状態の知らせ(UI Toolkit。docs/ui-toolkit-migration.md の段 5b): 導入直後の再起動の勧めと、Burst の
    /// 失敗。閉じられるお知らせ(<see cref="AiSetupView"/>)と違い、まとめずにいつも出す(隠すと原因の分からない不調として残る)。
    /// 何も無ければ高さ 0。状態は SessionState・サービスにあり、ここは写すだけ(<see cref="Refresh"/>)。押したボタンは
    /// <see cref="MaskSuggestSection"/> の入口へ。
    /// </summary>
    internal sealed class AiAlertsView : VisualElement {
        public const string UssClass = "iroca-ai-alerts";

        private readonly IrocaWindow _host;
        private readonly NoticeView _restart, _burst;

        public AiAlertsView(IrocaWindow host) {
            _host = host;
            name = "iroca-ai-alerts";
            AddToClassList(UssClass);
            _restart = AddNotice("iroca-notice-ai-restart");
            _restart.Pressed += i => {
                if (i == 0) {
                    MaskSuggestSection.RestartUnity();
                } else {
                    MaskSuggestSection.PostponeRestart();
                    _host.RequestRepaint();
                }
            };
            _burst = AddNotice("iroca-notice-ai-burst");
            _burst.Pressed += _ => MaskSuggestSection.RestartUnity();
        }

        private NoticeView AddNotice(string elementName) {
            var n = new NoticeView(elementName);
            n.AddToClassList(UssClass + "__notice");
            n.Show(false);
            Add(n);
            return n;
        }

        /// <summary>帯(右のボタンの列の幅を上部のほかの帯とそろえる)。</summary>
        public NoticeView RestartNotice => _restart;
        public NoticeView BurstNotice => _burst;

        /// <summary>状態を写す(前と同じなら触らない)。手で置いたモデルもここで検出する(導入の案内を出すかを決める前に呼ぶ)。</summary>
        public void Refresh() {
            // 導入直後の「Unity 再起動」案内は、サービスが登録されたか(Burst 失敗で登録されない場合も含む)にかかわらず出す。
            bool restart = MaskSuggestSection.RestartRecommended;
            _restart.Show(restart);
            if (restart) {
                _restart.Set(Localization.AiSuggestRestartRecommended, MessageType.Info,
                    (Localization.AiSuggestRestartNow, Localization.AiSuggestRestartNowTooltip),
                    (Localization.AiSuggestRestartLater, Localization.AiSuggestRestartLaterTooltip));
            }

            // Burst が失敗した世代では推論が空を返すだけで、エラーも出ずに「動かない」ように見える。クリックを試す前に気づけるよう、
            // 右クリックメニューを使う前から知らせる。
            bool burst = MaskSuggestSection.BurstFailureShown;
            _burst.Show(burst);
            if (burst) {
                _burst.Set(Localization.AiSuggestBurstFailed, MessageType.Warning,
                    (Localization.AiSuggestRestartNow, Localization.AiSuggestRestartNowTooltip));
            }

            MaskSuggestSection.PickUpPlacedModels();
        }
    }
}
