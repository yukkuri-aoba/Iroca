// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// ウィンドウの上部の、AI の導入の案内(UI Toolkit。docs/ui-toolkit-migration.md の段 5b)。閉じられるお知らせの 1 つ(ほかのお知らせと
    /// 一緒に、縦が足りなければ 1 行にまとめられる)。出すかはウィンドウが <see cref="MaskSuggestSection.SetupBannerShown"/> で決める。
    ///
    /// 帯(「閉じる」「今後表示しない」は帯の右)の下に、一度きりの有効化の操作を全幅で置く: Sentis が無ければ導入(導入中・失敗・
    /// バージョンの差し替え・.onnx を取り込む別のパッケージの知らせとボタン)、モデルが無ければダウンロード(進み具合と中止、または失敗の
    /// 知らせとダウンロード・フォルダを開く)。状態は導入・ダウンロードの側にあり、ここは写すだけ(<see cref="Refresh"/>)。
    /// </summary>
    internal sealed class AiSetupView : VisualElement {
        public const string UssClass = "iroca-ai-setup";

        private readonly IrocaWindow _host;
        private readonly NoticeView _notice;
        // Sentis の導入。
        private readonly HelpBox _installing, _installError, _versionReplace, _onnxConflict;
        private readonly Button _install;
        // モデルのダウンロード。
        private readonly VisualElement _progressRow, _downloadRow;
        private readonly ProgressBar _progress;
        private readonly Button _cancel, _download, _openFolder;
        private readonly HelpBox _downloadError;

        public AiSetupView(IrocaWindow host) {
            _host = host;
            name = "iroca-ai-setup";
            AddToClassList(UssClass);

            _notice = new NoticeView("iroca-notice-ai-setup");
            _notice.Pressed += i => {
                if (i == 0) {
                    MaskSuggestSection.DismissBannerForSession();
                } else {
                    MaskSuggestSection.BannerHidden = true;
                }
                _host.RequestRepaint();
            };
            Add(_notice);

            _installing = AddBox("iroca-ai-setup-installing", HelpBoxMessageType.Info);
            _installError = AddBox("iroca-ai-setup-install-error", HelpBoxMessageType.Warning);
            _versionReplace = AddBox("iroca-ai-setup-version-replace", HelpBoxMessageType.Warning);
            _onnxConflict = AddBox("iroca-ai-setup-onnx-conflict", HelpBoxMessageType.Warning);
            _install = new Button(() => {
                // .onnx を取り込む別のパッケージがあれば、確認画面で止める(既定は導入しない)。
                if (MaskSuggestInstall.ConfirmDespiteOnnxConflicts()) {
                    MaskSuggestInstall.StartInstall();
                }
                _host.RequestRepaint();
            }) { name = "iroca-ai-setup-install" };
            _install.AddToClassList(UssClass + "__wide-button");
            Add(_install);

            _progressRow = AddRow("iroca-ai-setup-progress-row");
            _progress = new ProgressBar { name = "iroca-ai-setup-progress", lowValue = 0f, highValue = 1f };
            _progress.AddToClassList(UssClass + "__progress");
            _progressRow.Add(_progress);
            _cancel = new Button(() => {
                MaskSuggestModelDownload.Cancel();
                _host.RequestRepaint();
            }) { name = "iroca-ai-setup-cancel" };
            _cancel.AddToClassList(UssClass + "__cancel");
            _progressRow.Add(_cancel);

            _downloadError = AddBox("iroca-ai-setup-download-error", HelpBoxMessageType.Warning);
            _downloadRow = AddRow("iroca-ai-setup-download-row");
            _download = new Button(() => {
                MaskSuggestModelDownload.Start();
                _host.RequestRepaint();
            }) { name = "iroca-ai-setup-download" };
            _download.AddToClassList(UssClass + "__half-button");
            _downloadRow.Add(_download);
            _openFolder = new Button(() => {
                System.IO.Directory.CreateDirectory(MaskSuggestBridge.ModelsDirectory);
                EditorUtility.RevealInFinder(MaskSuggestBridge.ModelsDirectory);
            }) { name = "iroca-ai-setup-open-folder" };
            _openFolder.AddToClassList(UssClass + "__half-button");
            _downloadRow.Add(_openFolder);
        }

        /// <summary>帯(右のボタンの列の幅を上部のほかの帯とそろえる)。</summary>
        public NoticeView Notice => _notice;

        private HelpBox AddBox(string elementName, HelpBoxMessageType type) {
            var box = new HelpBox { name = elementName, messageType = type };
            box.AddToClassList(UssClass + "__box");
            NoticeView.SetDisplay(box, false);
            Add(box);
            return box;
        }

        private VisualElement AddRow(string elementName) {
            var row = new VisualElement { name = elementName };
            row.AddToClassList(UssClass + "__row");
            NoticeView.SetDisplay(row, false);
            Add(row);
            return row;
        }

        /// <summary>状態を写す(出ているときだけ呼ぶ。前と同じなら触らない)。</summary>
        public void Refresh() {
            bool needsSentis = MaskSuggestBridge.Service == null;
            _notice.Set(needsSentis ? Localization.AiBannerSentis : Localization.AiBannerModel, MessageType.Info,
                (Localization.AiBannerDismiss, Localization.AiBannerDismissTooltip),
                (Localization.AiBannerHide, Localization.AiBannerHideTooltip));
            RefreshSentisSetup(needsSentis);
            RefreshModelDownload(!needsSentis);
        }

        // Sentis が無いときの導線(何が足りないかの説明は帯が出す。ここは操作だけ)。
        private void RefreshSentisSetup(bool shown) {
            bool installing = shown && MaskSuggestInstall.InProgress;
            ShowBox(_installing, installing, installing ? Localization.AiSuggestInstalling : null);
            bool idle = shown && !installing;

            string error = idle ? MaskSuggestInstall.Error : null;
            ShowBox(_installError, error != null,
                error != null ? string.Format(Localization.AiSuggestInstallFailed, error) : null);

            // この導線は「Sentis 統合アセンブリが不在」で出るため、対応範囲外のバージョンが既に入っている場合も含む。押すと他ツールが
            // 入れた Sentis を差し替えることになるので、知らせないまま実行せず、先に伝える。
            string replaced = idle ? MaskSuggestInstall.VersionThatWouldBeReplaced() : null;
            ShowBox(_versionReplace, replaced != null,
                replaced != null
                    ? string.Format(Localization.AiSuggestSentisVersionReplace, replaced, MaskSuggestInstall.SentisPackageVersion)
                    : null);

            // Barracuda など .onnx を取り込む別のパッケージがあると、Sentis を足した時点で両方の AI が動かなくなる。押す前から見える
            // ように知らせ、押したときは確認画面で止める。
            var conflicts = idle ? MaskSuggestInstall.OnnxImporterConflicts() : null;
            bool conflict = conflicts != null && conflicts.Count > 0;
            ShowBox(_onnxConflict, conflict,
                conflict
                    ? string.Format(Localization.AiSuggestOnnxConflict, string.Join(Localization.AiOnnxConflictSeparator, conflicts))
                    : null);

            NoticeView.SetDisplay(_install, idle);
            if (idle) {
                ZoneCard.SetText(_install, replaced != null
                    ? string.Format(Localization.AiSuggestReplaceSentis, MaskSuggestInstall.SentisPackageVersion)
                    : Localization.AiSuggestInstallSentis);
                ZoneCard.SetTooltip(_install, string.Format(Localization.AiSuggestInstallSentisTooltip,
                    MaskSuggestInstall.SentisPackageId, MaskSuggestInstall.SentisPackageVersion));
            }
        }

        // モデル(2 ファイル・約 45MB)の取得の導線。ユーザー共通フォルダへ 1 か所だけ置くので、プロジェクトごとの再取得は要らない。
        private void RefreshModelDownload(bool shown) {
            bool downloading = shown && MaskSuggestModelDownload.InProgress;
            NoticeView.SetDisplay(_progressRow, downloading);
            if (downloading) {
                float p = MaskSuggestModelDownload.Progress;
                if (_progress.value != p) {
                    _progress.value = p;
                }
                if (_progress.title != Localization.AiSuggestDownloading) {
                    _progress.title = Localization.AiSuggestDownloading;
                }
                ZoneCard.SetText(_cancel, Localization.AiSuggestDownloadCancel);
                ZoneCard.SetTooltip(_cancel, Localization.AiSuggestDownloadCancelTooltip);
            }
            bool idle = shown && !downloading;
            string error = idle ? MaskSuggestModelDownload.Error : null;
            ShowBox(_downloadError, error != null,
                error != null ? string.Format(Localization.AiSuggestDownloadFailed, error) : null);
            NoticeView.SetDisplay(_downloadRow, idle);
            if (idle) {
                ZoneCard.SetText(_download, Localization.AiSuggestDownload);
                ZoneCard.SetTooltip(_download, string.Format(Localization.AiSuggestDownloadTooltip, MaskSuggestModelDownload.BaseUrl));
                ZoneCard.SetText(_openFolder, Localization.AiSuggestOpenModelFolder);
                ZoneCard.SetTooltip(_openFolder, Localization.AiSuggestOpenModelFolderTooltip);
            }
        }

        private static void ShowBox(HelpBox box, bool shown, string text) {
            NoticeView.SetDisplay(box, shown);
            text = JapaneseWrap.Apply(text);
            if (shown && box.text != text) {
                box.text = text;
            }
        }
    }
}
