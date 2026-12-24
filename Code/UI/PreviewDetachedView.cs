// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 本体にプレビューを描かない間の案内の欄(UI Toolkit。docs/ui-toolkit-migration.md の段 5a): 見出し「③ プレビュー」・なぜ本体に
    /// 無いかの帯・「別ウィンドウで開く / 前面に表示」・「本体に戻す」。
    ///
    /// 縦並び(狭いウィンドウ)では設定列の下に置く(<paramref name="canReattach"/> = false)。戻しても設定列の下に押し出されて実用に
    /// ならず、押した直後にまたこの案内へ戻るだけなので「本体に戻す」は出さない。横並びではプレビューを別ウィンドウへ切り出している
    /// 間だけプレビューの列の先頭に出す(true)。ウィンドウを広げれば従来どおり本体内に戻る。
    /// 描かない間もシーンのアバターの色のためにプレビューの計算は進める(PreviewView.TickWithoutDrawing。縦並びでは設定列の開発用の欄、切り出している間はプレビューの列の IMGUI の欄が呼ぶ)。
    /// </summary>
    internal sealed class PreviewDetachedView : VisualElement {
        public const string UssClass = "iroca-preview-detached";

        private readonly IrocaWindow _host;
        private readonly bool _canReattach;
        private readonly Label _title;
        private readonly HelpBox _box;
        private readonly Button _open, _reattach;

        public PreviewDetachedView(IrocaWindow host, bool canReattach) {
            _host = host;
            _canReattach = canReattach;
            name = canReattach ? "iroca-preview-detached-column" : "iroca-preview-detached-stacked";
            AddToClassList(UssClass);

            _title = new Label { name = "iroca-preview-detached-title" };
            _title.AddBoldClass(UssClass + "__title");
            Add(_title);
            _box = new HelpBox(string.Empty, HelpBoxMessageType.Info) { name = "iroca-preview-detached-box" };
            Add(_box);
            // 押した後の出す・出さないと文言は、ウィンドウが UI の版を進めて写し直す(RefreshSections)。ここで写すと、列の側では
            // 別ウィンドウを閉じた後も「狭いウィンドウ」向けの文言のまま残る。
            _open = new Button(() => _host.OpenOrFocusPreviewWindow()) { name = "iroca-preview-detached-open" };
            _open.AddToClassList(UssClass + "__button");
            Add(_open);
            _reattach = new Button(() => _host.ReattachPreviewToWindow()) { name = "iroca-preview-detached-reattach" };
            _reattach.AddToClassList(UssClass + "__button");
            Add(_reattach);
            NoticeView.SetDisplay(this, false);
        }

        /// <summary>出すか(<paramref name="shown"/>)と、文言・押せるボタンを写す(前と同じなら触らない)。</summary>
        public void Refresh(bool shown) {
            NoticeView.SetDisplay(this, shown);
            if (!shown) {
                return;
            }
            bool open = IrocaPreviewWindow.IsOpen;
            ZoneCard.SetText(_title, Localization.StepPrefixPreview + Localization.Preview);
            string text = JapaneseWrap.Apply(open ? Localization.PreviewDetachedActive : Localization.PreviewDetachedNarrowHint);
            if (_box.text != text) {
                _box.text = text;
            }
            ZoneCard.SetText(_open, open ? Localization.FocusPreviewWindow : Localization.OpenPreviewWindow);
            ZoneCard.SetTooltip(_open, Localization.OpenPreviewWindowTooltip);
            NoticeView.SetDisplay(_reattach, open && _canReattach);
            ZoneCard.SetText(_reattach, Localization.ReattachPreview);
            ZoneCard.SetTooltip(_reattach, Localization.ReattachPreviewTooltip);
        }
    }
}
