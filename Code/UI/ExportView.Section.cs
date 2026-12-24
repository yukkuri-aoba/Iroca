// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // 書き出し欄(UI Toolkit。docs/ui-toolkit-migration.md の段 2)。ウィンドウの下端に固定で出続けるので、行を少なくする(2026-11-18):
    // 見出しは主の操作のボタンの行のラベルにし、テクスチャへの書き出しの設定は 2 行にまとめる。
    //
    // 要素は BuildSection で一度だけ組み、状態は RefreshSection で写す(SetValueWithoutNotify。前と同じなら触らない)。
    // 値を書くのは要素の変更のコールバックから、このクラスのフィールド(ウィンドウに保存される)へ。
    internal partial class ExportView {
        [System.NonSerialized] private VisualElement _section;
        [System.NonSerialized] private VisualElement _mainGroup;
        // いつもある行(SteadyHeight)。
        [System.NonSerialized] private readonly System.Collections.Generic.List<VisualElement> _steadyRows =
            new System.Collections.Generic.List<VisualElement>();
        [System.NonSerialized] private Label _heading;
        [System.NonSerialized] private Button _primary;
        [System.NonSerialized] private Foldout _textureFoldout;
        [System.NonSerialized] private Button _applyAndSaveInFoldout;
        [System.NonSerialized] private Toggle _saveAsNewToggle, _inheritToggle, _shadowMatchToggle;
        [System.NonSerialized] private TextField _fileNameField;
        [System.NonSerialized] private Label _savedNameLabel;
        [System.NonSerialized] private Button _openFolderButton, _revealButton;
        [System.NonSerialized] private HelpBox _soloWarning, _boundUnreadable, _exportUsersHint;
        [System.NonSerialized] private ObjectField _boundRecipeField;
        [System.NonSerialized] private NoticeView _ndmfNotice, _errorNotice;

        /// <summary>欄の要素の木を組む(ウィンドウの殻の CreateGUI から)。状態は <see cref="RefreshSection"/> で写す。</summary>
        internal VisualElement BuildSection() {
            _section = new VisualElement { name = "iroca-export" };
            _section.AddToClassList("iroca-window__export");
            _section.AddToClassList("iroca-export");

            // テクスチャが無いときに無効にする範囲(直近のエラーは外に置く。テクスチャを閉じた後も「閉じる」を押せるように)。
            _mainGroup = new VisualElement { name = "iroca-export-main" };
            _section.Add(_mainGroup);

            // 見出しと主の操作(NDMF があれば非破壊の登録、無ければ適用して保存)の行。
            var primaryRow = Row("iroca-export-primary-row");
            primaryRow.AddToClassList("iroca-export__primary-row");
            _heading = new Label();
            _heading.AddBoldClass("iroca-export__heading");
            _heading.AddToClassList("iroca-export__label-column");
            primaryRow.Add(_heading);
            _primary = new Button(OnPrimaryClicked) { name = "iroca-export-primary" };
            _primary.AddToClassList("iroca-export__primary");
            primaryRow.Add(_primary);
            _mainGroup.Add(primaryRow);
            _steadyRows.Clear();
            _steadyRows.Add(primaryRow);

#if IROCA_NDMF_PRESENT
            // 非破壊(NDMF)が主: 元のテクスチャを書き換えず、アバターのビルド時にだけ差し替える。
            // テクスチャへの書き出しは、配布する衣装や NDMF を使わない場面のために畳んで残す。
            AddRegisterDetails(_mainGroup);
            _textureFoldout = new Foldout { name = "iroca-export-texture-foldout" };
            _textureFoldout.RegisterValueChangedCallback(e => {
                if (e.target == _textureFoldout) {
                    textureExportFoldout = e.newValue;
                }
            });
            AddTextureExportOptions(_textureFoldout);
            _applyAndSaveInFoldout = new Button(ApplyRecolor) { name = "iroca-export-apply" };
            _textureFoldout.Add(_applyAndSaveInFoldout);
            _mainGroup.Add(_textureFoldout);
            _steadyRows.Add(_textureFoldout.Q<Toggle>(className: Foldout.toggleUssClassName));
#else
            AddTextureExportOptions(_mainGroup);
            _steadyRows.Add(_mainGroup.Q<VisualElement>("iroca-export-file-row"));
            _steadyRows.Add(_mainGroup.Q<VisualElement>("iroca-export-import-row"));
            // NDMF が無いので非破壊の登録は使えない。理由の案内の右に登録のボタンを置く(押すと、使えない理由と直し方を出す)。
            _ndmfNotice = new NoticeView("iroca-export-ndmf");
            _ndmfNotice.Pressed += _ => _host.RegisterToAvatar();
            _mainGroup.Add(_ndmfNotice);
            _steadyRows.Add(_ndmfNotice);
            AddRegisterDetails(_mainGroup);
#endif

            // 直近のエラー(消えない表示)。
            _errorNotice = new NoticeView("iroca-export-error");
            _errorNotice.Pressed += _ => {
                _lastError = null;
                _host.RequestRepaint();
            };
            _errorNotice.Show(false);
            _section.Add(_errorNotice);
            return _section;
        }

        /// <summary>
        /// 出入りするものが 1 つも無いときの欄の高さ(いつもある行の合計。まだ配置されていなければ 0)。殻が設定列の幅を決めるのに使う。
        /// エラー・保存先のレシピ・影の色のチェック・案内・折りたたみの中身は、出ていても数えない(数えると、出入りのたびに
        /// 設定列の幅まで動く)。
        /// </summary>
        internal float SteadyHeight {
            get {
                if (_section == null) {
                    return 0f;
                }
                float sum = _section.resolvedStyle.paddingTop + _section.resolvedStyle.paddingBottom;
                if (_textureFoldout != null) {
                    sum += _textureFoldout.resolvedStyle.marginTop + _textureFoldout.resolvedStyle.marginBottom;
                }
                foreach (var row in _steadyRows) {
                    float h = NoticeView.OuterHeight(row);
                    if (h <= 0f) {
                        return 0f;
                    }
                    sum += h;
                }
                return float.IsNaN(sum) ? 0f : sum;
            }
        }

        private static VisualElement Row(string name) {
            var row = new VisualElement { name = name };
            row.AddToClassList("iroca-export__row");
            return row;
        }

        private void OnPrimaryClicked() {
#if IROCA_NDMF_PRESENT
            _host.RegisterToAvatar();
#else
            ApplyRecolor();
#endif
        }

        // テクスチャへの書き出しの設定(2 行)。ファイル名の欄は新規ファイルにしないときも消さずに無効にする(出し入れで欄の高さが
        // 変わると、上の設定列とプレビューが上下に跳ねる)。
        private void AddTextureExportOptions(VisualElement parent) {
            var row1 = Row("iroca-export-file-row");
            _saveAsNewToggle = new Toggle { name = "iroca-export-save-as-new" };
            _saveAsNewToggle.AddToClassList("iroca-export__label-column");
            _saveAsNewToggle.RegisterValueChangedCallback(e => {
                saveAsNewFile = e.newValue;
                _host.RequestRepaint();
            });
            row1.Add(_saveAsNewToggle);
            _fileNameField = new TextField { name = "iroca-export-file-name" };
            _fileNameField.AddToClassList("iroca-export__grow");
            _fileNameField.RegisterValueChangedCallback(e => {
                newFileName = e.newValue;
                _host.RequestRepaint();
            });
            row1.Add(_fileNameField);
            parent.Add(row1);

            // 入れた名前を作り替えて保存するときだけ、保存される名前を欄の下に出す。
            _savedNameLabel = new Label { name = "iroca-export-saved-name" };
            _savedNameLabel.AddToClassList("iroca-export__saved-name");
            parent.Add(_savedNameLabel);

            var row2 = Row("iroca-export-import-row");
            _inheritToggle = new Toggle { name = "iroca-export-inherit" };
            _inheritToggle.AddToClassList("iroca-export__label-column");
            _inheritToggle.RegisterValueChangedCallback(e => inheritImportSettings = e.newValue);
            row2.Add(_inheritToggle);
            _openFolderButton = new Button(() => {
                string path = AssetDatabase.GetAssetPath(_host.SourceTexture);
                if (!string.IsNullOrEmpty(path)) {
                    EditorUtility.RevealInFinder(path);
                }
            }) { name = "iroca-export-open-folder" };
            _openFolderButton.AddToClassList("iroca-export__grow");
            row2.Add(_openFolderButton);
            // 保存後に Unity 内で書き出し先へ辿り着く導線(「フォルダを開く」は OS のファイルマネージャを開くだけ)。
            _revealButton = new Button(RevealLastSavedInProject) { name = "iroca-export-reveal" };
            _revealButton.AddToClassList("iroca-export__grow");
            row2.Add(_revealButton);
            parent.Add(row2);

            // ソロ表示はプレビュー専用。保存すると全ゾーンが適用されるので、「見えているもの＝保存されるもの」でないことを明示する。
            _soloWarning = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-export-solo" };
            parent.Add(_soloWarning);
        }

        // 非破壊(NDMF)の登録の付属: 保存先のレシピ・影の色の設定・書き出した画像を使うマテリアルの案内。
        private void AddRegisterDetails(VisualElement parent) {
            // 表示だけ(差し替えは「いろかで開く」で行う。ここでドロップされても結び付けない)。
            _boundRecipeField = new ObjectField { name = "iroca-export-bound-recipe", objectType = typeof(IrocaRecipe),
                allowSceneObjects = false };
            _boundRecipeField.SetEnabled(false);
            parent.Add(_boundRecipeField);
            _boundUnreadable = new HelpBox("", HelpBoxMessageType.Warning) { name = "iroca-export-bound-unreadable" };
            parent.Add(_boundUnreadable);
            // lilToon の影の色を変更先カラーに合わせるか(合わせられるマテリアルがあるときだけ出る)。
            _shadowMatchToggle = new Toggle { name = "iroca-export-shadow-match" };
            _shadowMatchToggle.RegisterValueChangedCallback(e => _host.OnShadowMatchToggled(e.newValue));
            parent.Add(_shadowMatchToggle);
            _exportUsersHint = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-export-users" };
            parent.Add(_exportUsersHint);
        }

        /// <summary>状態を欄へ写す(UI の版が進んだとき・一定の間隔。前と同じなら触らない)。</summary>
        internal void RefreshSection() {
            if (_section == null || _host == null) {
                return;
            }
            bool noTexture = _host.SourceTexture == null;
            if (_mainGroup.enabledSelf == noTexture) {
                _mainGroup.SetEnabled(!noTexture);
            }

#if IROCA_NDMF_PRESENT
            SetText(_heading, Localization.StepPrefixExport + Localization.ApplyToAvatar);
            SetText(_primary, Localization.RegisterNonDestructive);
            SetTooltip(_primary, noTexture ? Localization.ExportDisabledNoTexture : Localization.RegisterNonDestructiveTooltip);
            SetText(_textureFoldout, Localization.ExportAsTexture);
            SetTooltip(_textureFoldout, Localization.ExportAsTextureTooltip);
            if (_textureFoldout.value != textureExportFoldout) {
                _textureFoldout.SetValueWithoutNotify(textureExportFoldout);
            }
            SetText(_applyAndSaveInFoldout, Localization.ApplyAndSave);
            SetTooltip(_applyAndSaveInFoldout, noTexture ? Localization.ExportDisabledNoTexture : Localization.ApplyAndSaveTooltip);
#else
            SetText(_heading, Localization.StepPrefixExport + Localization.Export);
            SetText(_primary, Localization.ApplyAndSave);
            SetTooltip(_primary, noTexture ? Localization.ExportDisabledNoTexture : Localization.ApplyAndSaveTooltip);
            // 狭いウィンドウ(縦並び)では、本文を短い文にしてボタンを下に置く(右に置くと本文が何行にも折り返す)。全文はツールチップと、
            // 「アバターに非破壊で登録」を押したときに出す。
            bool compact = !_host.IsSideBySideLayout;
            _ndmfNotice.Set(compact ? Localization.NdmfUnavailableShort : NdmfUnavailableText, MessageType.Warning,
                (Localization.RegisterNonDestructive, Localization.RegisterNonDestructiveTooltip));
            _ndmfNotice.SetStacked(compact, compact ? NdmfUnavailableText : null);
#endif
            RefreshTextureExportOptions();
            RefreshRegisterDetails();

            bool error = !string.IsNullOrEmpty(_lastError);
            _errorNotice.Show(error);
            if (error) {
                _errorNotice.Set(_lastError, MessageType.Error, (Localization.DismissError, Localization.DismissErrorTooltip));
            }
        }

        private void RefreshTextureExportOptions() {
            SetText(_saveAsNewToggle, Localization.SaveAsNewFile);
            SetTooltip(_saveAsNewToggle, Localization.SaveAsNewFileTooltip);
            if (_saveAsNewToggle.value != saveAsNewFile) {
                _saveAsNewToggle.SetValueWithoutNotify(saveAsNewFile);
            }
            if (_fileNameField.value != newFileName) {
                _fileNameField.SetValueWithoutNotify(newFileName);
            }
            if (_fileNameField.enabledSelf != saveAsNewFile) {
                _fileNameField.SetEnabled(saveAsNewFile);
            }
            // 欄の名前(「ファイル名」)は書かず、説明はツールチップで出す。無効のときは理由と使い方を出す。
            SetTooltip(_fileNameField, saveAsNewFile ? Localization.FileNameTooltip : Localization.FileNameDisabledTooltip);
            string savedName = SavedNameHint();
            NoticeView.SetDisplay(_savedNameLabel, savedName != null);
            if (savedName != null) {
                SetText(_savedNameLabel, Localization.SavedFileName(savedName));
            }

            SetText(_inheritToggle, Localization.InheritImportSettings);
            SetTooltip(_inheritToggle, Localization.InheritImportSettingsTooltip);
            if (_inheritToggle.value != inheritImportSettings) {
                _inheritToggle.SetValueWithoutNotify(inheritImportSettings);
            }
            SetText(_openFolderButton, Localization.OpenFolder);
            SetTooltip(_openFolderButton, Localization.OpenFolderTooltip);
            bool saved = !string.IsNullOrEmpty(_lastSavedAssetPath);
            SetText(_revealButton, Localization.RevealInProject);
            SetTooltip(_revealButton, saved ? Localization.RevealInProjectTooltip : Localization.RevealInProjectDisabledTooltip);
            if (_revealButton.enabledSelf != saved) {
                _revealButton.SetEnabled(saved);
            }

            bool solo = _host.SoloZone != null;
            NoticeView.SetDisplay(_soloWarning, solo);
            if (solo && _soloWarning.text != Localization.ExportSoloWarning) {
                _soloWarning.text = Localization.ExportSoloWarning;
            }
        }

        private void RefreshRegisterDetails() {
            var bound = _host.BoundRecipe;
            NoticeView.SetDisplay(_boundRecipeField, bound != null);
            if (bound != null) {
                if (_boundRecipeField.value != bound) {
                    _boundRecipeField.SetValueWithoutNotify(bound);
                }
                if (_boundRecipeField.label != Localization.BoundRecipe) {
                    _boundRecipeField.label = Localization.BoundRecipe;
                }
                SetTooltip(_boundRecipeField, Localization.BoundRecipeTooltip);
            }
            // 読めないレシピ(新しい版のいろかで作られた・壊れた)には保存も登録もしないので、そう知らせる。
            bool unreadable = bound != null && BoundRecipeUnreadable(bound);
            NoticeView.SetDisplay(_boundUnreadable, unreadable);
            if (unreadable && _boundUnreadable.text != Localization.BoundRecipeUnreadable) {
                _boundUnreadable.text = Localization.BoundRecipeUnreadable;
            }
            _host.RefreshShadowMatchToggle(_shadowMatchToggle);
            // 以前書き出した画像をマテリアルに差していると非破壊が効かないので、登録で戻せることを知らせる。
            int exportUsers = ExportUsersCount();
            NoticeView.SetDisplay(_exportUsersHint, exportUsers > 0);
            if (exportUsers > 0) {
                string text = string.Format(Localization.ExportUsersHintFormat, exportUsers);
                if (_exportUsersHint.text != text) {
                    _exportUsersHint.text = text;
                }
            }
        }

        private static void SetText(TextElement e, string text) {
            if (e.text != text) {
                e.text = text;
            }
        }

        private static void SetText(Foldout e, string text) {
            if (e.text != text) {
                e.text = text;
            }
        }

        private static void SetText(Toggle e, string text) {
            if (e.text != text) {
                e.text = text;
            }
        }

        private static void SetTooltip(VisualElement e, string tooltip) {
            if (e.tooltip != tooltip) {
                e.tooltip = tooltip;
            }
        }
    }
}
