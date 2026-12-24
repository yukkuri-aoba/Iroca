// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    /// <summary>
    /// 設定列の「プリセット」の欄(UI Toolkit。docs/ui-toolkit-migration.md の段 5c)。見出しの Foldout・保存名と「保存」・保存先・
    /// 「詳細」の Foldout(マスクを保存する／読み込む・JSON の書き出しと取り込み)・保存先ごとの一覧(名前・このテクスチャの印・
    /// 「読込」・「×」)。
    ///
    /// 状態はウィンドウの <see cref="PresetsView"/> にあり、ここは写すだけ(<see cref="Refresh"/>。SetValueWithoutNotify、前と同じなら
    /// 触らない)。書くのは要素のコールバックから PresetsView の入口へ。一覧の行は、一覧の中身か言語が変わったときだけ作り直す。
    /// </summary>
    internal sealed class PresetsSection : VisualElement {
        public const string UssClass = "iroca-presets";

        private IrocaWindow Host { get; }
        private PresetsView View => Host._presetsView;

        private readonly Foldout _foldout, _advanced;
        private readonly Toggle _foldoutToggle, _advancedToggle;
        private readonly TextField _name;
        private readonly Button _save;
        private readonly Label _destinationLabel;
        private readonly Button _storageProject, _storageUser;
        private readonly Toggle _includeMasks, _applyMasks;
        private readonly Button _exportJson, _importJson;
        private readonly HelpBox _noPresets;
        private readonly Group _projectGroup, _userGroup;

        // ラベルの幅を合わせる要素(設定列のほかの欄と同じ幅)。
        private readonly List<VisualElement> _labels = new List<VisualElement>();
        private float _appliedLabelWidth = -1f;

        public PresetsSection(IrocaWindow host) {
            Host = host;
            name = "iroca-presets";
            AddToClassList(UssClass);

            _foldout = new Foldout { name = "iroca-presets-foldout", value = false };
            _foldout.AddToClassList(UssClass + "__foldout");
            _foldoutToggle = _foldout.Q<Toggle>();
            _foldout.text = "-";   // 見出しのラベルを作らせる(文言は Refresh)
            _foldout.Q<Label>(className: Foldout.textUssClassName)?.AddBoldClass(UssClass + "__title");
            _foldout.Q(className: Foldout.contentUssClassName)?.AddToClassList(UssClass + "__content");
            _foldout.RegisterValueChangedCallback(e => {
                if (e.target == _foldout) {
                    View.SetFoldout(e.newValue);
                    Refresh();
                }
            });
            Add(_foldout);
            var body = _foldout.contentContainer;

            // 使い方の説明は各要素のツールチップに委ね、常時表示の HelpBox は置かない。
            // 保存名と「保存」。
            var nameRow = MakeRow("iroca-presets-name-row", UssClass + "__row");
            _name = new TextField("-") { name = "iroca-presets-name" };
            _name.AddToClassList(UssClass + "__name-field");
            // 欄の値が変わったときだけ書く。ラベルの文字を付け直したときも同じ種類のイベント(ChangeEvent<string>)が届くので、
            // イベントの値が欄の値と同じものだけを受ける(受けると保存名がラベルの文字や空で上書きされた)。
            _name.RegisterValueChangedCallback(e => {
                if (e.target == _name && e.newValue == _name.value) {
                    View.SetSaveName(e.newValue);
                }
            });
            _labels.Add(_name.labelElement);
            nameRow.Add(_name);
            _save = new Button(() => View.Save()) { name = "iroca-presets-save" };
            _save.AddToClassList(UssClass + "__save");
            nameRow.Add(_save);
            body.Add(nameRow);

            // 保存先は保存の行のすぐ下に置く(一覧は保存先ごとに分けて両方出すので、これは保存だけに効く)。2 つのボタンで
            // どちらか 1 つを選ぶ。行とラベルは標準の欄と同じクラスを付けて、ほかの行のラベルとそろえる。
            var destinationRow = MakeRow("iroca-presets-destination", UssClass + "__row");
            destinationRow.AddToClassList(BaseField<bool>.ussClassName);
            _destinationLabel = new Label { name = "iroca-presets-destination-label" };
            _destinationLabel.AddToClassList(BaseField<bool>.labelUssClassName);
            _labels.Add(_destinationLabel);
            destinationRow.Add(_destinationLabel);
            var storage = new VisualElement();
            storage.AddToClassList(UssClass + "__storage");
            _storageProject = new Button(() => View.SetStorageProject(true)) { name = "iroca-presets-storage-project" };
            _storageUser = new Button(() => View.SetStorageProject(false)) { name = "iroca-presets-storage-user" };
            foreach (var b in new[] { _storageProject, _storageUser }) {
                b.AddToClassList(UssClass + "__segment");
                storage.Add(b);
            }
            destinationRow.Add(storage);
            body.Add(destinationRow);

            // 低頻度のオプション(マスクの同梱と適用・JSON の書き出しと取り込み)は折りたたみへ。
            _advanced = new Foldout { name = "iroca-presets-advanced", value = false };
            _advanced.AddToClassList(UssClass + "__advanced");
            _advancedToggle = _advanced.Q<Toggle>();
            _advanced.Q(className: Foldout.contentUssClassName)?.AddToClassList(UssClass + "__content");
            _advanced.RegisterValueChangedCallback(e => {
                if (e.target == _advanced) {
                    View.SetAdvancedFoldout(e.newValue);
                    Refresh();
                }
            });
            body.Add(_advanced);
            _includeMasks = AddCheck(_advanced.contentContainer, "iroca-presets-include-masks", v => View.SetIncludeMasks(v));
            _applyMasks = AddCheck(_advanced.contentContainer, "iroca-presets-apply-masks", v => View.SetApplyMasks(v));
            var jsonRow = MakeRow("iroca-presets-json", UssClass + "__row");
            _exportJson = new Button(() => View.ExportPresetJson()) { name = "iroca-presets-export-json" };
            _importJson = new Button(() => View.ImportPresetJson()) { name = "iroca-presets-import-json" };
            foreach (var b in new[] { _exportJson, _importJson }) {
                b.AddToClassList(UssClass + "__half-button");
                jsonRow.Add(b);
            }
            _advanced.contentContainer.Add(jsonRow);

            // 一覧(保存先ごと)。どちらにも無ければ「ありません」の枠だけ。
            _noPresets = new HelpBox("", HelpBoxMessageType.None) { name = "iroca-presets-none" };
            _noPresets.AddToClassList(UssClass + "__none");
            body.Add(_noPresets);
            _projectGroup = new Group(this, "iroca-presets-project");
            body.Add(_projectGroup);
            _userGroup = new Group(this, "iroca-presets-user");
            body.Add(_userGroup);

            // 欄の高さが変わったら覚え(ゾーンが無いときに自動で開いて見せるかの判断に使う)、判断し直す。下の余白は開いている間だけ
            // 付くので(--open)、高さに含める。含めないと、設定列の中身の下端から引いた残りが開閉で余白の分だけ食い違い、境の
            // 高さで「収まる」「収まらない」の答えが開閉のたびに逆になって、開閉を繰り返した。
            RegisterCallback<GeometryChangedEvent>(_ => {
                View?.NoteHeight(layout.height + resolvedStyle.marginBottom, _foldout.value);
                Refresh();
            });
        }

        /// <summary>ウィンドウの状態を写す(前と同じなら触らない)。</summary>
        public void Refresh() {
            var view = View;
            if (view == null) {
                return;
            }
            view.UpdateAutoOpen();
            bool open = view.ShownOpen;
            if (_foldout.value != open) {
                _foldout.SetValueWithoutNotify(open);
            }
            // 開いているときだけ下に間を空ける(変更前の IMGUI と同じ。畳んだ見出しの下は詰める)。
            ZoneCard.SetClass(this, UssClass + "--open", open);
            if (_foldout.text != Localization.Presets) {
                _foldout.text = Localization.Presets;
            }
            ZoneCard.SetTooltip(_foldoutToggle, Localization.PresetsTooltip);
            if (!open) {
                return;
            }

            SetLabel(_name, Localization.PresetName);
            ZoneCard.SetTooltip(_name, Localization.PresetNameTooltip);
            if (_name.value != view.presetSaveName) {
                _name.SetValueWithoutNotify(view.presetSaveName);
            }
            ZoneCard.SetText(_save, Localization.SavePreset);
            ZoneCard.SetTooltip(_save, Localization.SavePresetTooltip);

            ZoneCard.SetText(_destinationLabel, Localization.PresetSaveDestination);
            ZoneCard.SetTooltip(_destinationLabel, Localization.PresetSaveDestinationTooltip);
            ZoneCard.SetText(_storageProject, Localization.PresetStorageProject);
            ZoneCard.SetTooltip(_storageProject, Localization.PresetStorageProjectTooltip);
            ZoneCard.SetClass(_storageProject, UssClass + "__segment--on", view.presetStorageProject);
            ZoneCard.SetText(_storageUser, Localization.PresetStorageUser);
            ZoneCard.SetTooltip(_storageUser, Localization.PresetStorageUserTooltip);
            ZoneCard.SetClass(_storageUser, UssClass + "__segment--on", !view.presetStorageProject);

            if (_advanced.value != view.presetAdvancedFoldout) {
                _advanced.SetValueWithoutNotify(view.presetAdvancedFoldout);
            }
            if (_advanced.text != Localization.PresetAdvanced) {
                _advanced.text = Localization.PresetAdvanced;
            }
            ZoneCard.SetTooltip(_advancedToggle, Localization.PresetAdvancedTooltip);
            if (view.presetAdvancedFoldout) {
                SetCheck(_includeMasks, view.presetIncludeMasks, Localization.PresetIncludeMasks, Localization.PresetIncludeMasksTooltip);
                SetCheck(_applyMasks, view.presetApplyMasks, Localization.PresetApplyMasks, Localization.PresetApplyMasksTooltip);
                ZoneCard.SetText(_exportJson, Localization.ExportJson);
                ZoneCard.SetTooltip(_exportJson, Localization.ExportJsonTooltip);
                ZoneCard.SetText(_importJson, Localization.ImportJson);
                ZoneCard.SetTooltip(_importJson, Localization.ImportJsonTooltip);
            }

            view.GetLists(out var projectFiles, out var projectForTexture, out var userFiles, out var userForTexture);
            bool none = projectFiles.Length == 0 && userFiles.Length == 0;
            NoticeView.SetDisplay(_noPresets, none);
            if (none) {
                string noneText = JapaneseWrap.Apply(Localization.NoPresets);
                if (_noPresets.text != noneText) {
                    _noPresets.text = noneText;
                }
            }
            NoticeView.SetDisplay(_projectGroup, !none);
            NoticeView.SetDisplay(_userGroup, !none);
            // 隠しているときも写す(最後の 1 つを消したとき、隠した一覧に消した行を残さない)。
            _projectGroup.Refresh(Localization.PresetGroupProject, Localization.PresetGroupProjectTooltip,
                projectFiles, projectForTexture);
            _userGroup.Refresh(Localization.PresetGroupUser, Localization.PresetGroupUserTooltip,
                userFiles, userForTexture);
        }

        /// <summary>欄のラベルの幅を合わせる(設定列の幅と言語で決まる。実行時の値なので C# で付ける)。</summary>
        public void ApplyLabelWidth(float labelWidth) {
            if (Mathf.Approximately(labelWidth, _appliedLabelWidth)) {
                return;
            }
            _appliedLabelWidth = labelWidth;
            foreach (var label in _labels) {
                SetWidth(label, labelWidth);
            }
            _projectGroup.ApplyLabelWidth(labelWidth);
            _userGroup.ApplyLabelWidth(labelWidth);
        }

        private static void SetWidth(VisualElement e, float w) {
            e.style.width = w;
            e.style.minWidth = w;
            e.style.maxWidth = w;
        }

        private static VisualElement MakeRow(string elementName, string className) {
            var row = new VisualElement { name = elementName };
            row.AddToClassList(className);
            return row;
        }

        // 印の左にチェック(IMGUI の ToggleLeft と同じ並び)。字下げは「詳細」の中の 1 段。
        private Toggle AddCheck(VisualElement parent, string elementName, System.Action<bool> write) {
            var toggle = new Toggle { name = elementName };
            toggle.AddToClassList(UssClass + "__check");
            toggle.RegisterValueChangedCallback(e => {
                if (e.target == toggle) {
                    write(e.newValue);
                }
            });
            parent.Add(toggle);
            return toggle;
        }

        private static void SetCheck(Toggle toggle, bool value, string text, string tooltip) {
            if (toggle.value != value) {
                toggle.SetValueWithoutNotify(value);
            }
            if (toggle.text != text) {
                toggle.text = text;
            }
            ZoneCard.SetTooltip(toggle, tooltip);
        }

        private static void SetLabel<T>(BaseField<T> field, string text) {
            if (field.label != text) {
                field.label = text;
            }
        }

        /// <summary>
        /// 保存先 1 つ分の一覧(見出しと行)。空なら見出しの行に「なし」とだけ出す。行は一覧の中身が変わったときだけ作り直す。
        /// </summary>
        private sealed class Group : VisualElement {
            private readonly PresetsSection _owner;
            private readonly Label _title;
            private readonly VisualElement _emptyRow;
            private readonly Label _emptyTitle, _emptyText;
            private readonly VisualElement _rows;
            private readonly List<Row> _rowList = new List<Row>();
            private string[] _shownFiles = new string[0];
            private bool[] _shownForTexture = new bool[0];

            internal Group(PresetsSection owner, string elementName) {
                _owner = owner;
                name = elementName;
                AddToClassList(UssClass + "__group");
                _title = new Label { name = elementName + "-title" };
                _title.AddBoldClass(UssClass + "__group-title");
                Add(_title);
                _emptyRow = new VisualElement { name = elementName + "-empty" };
                _emptyRow.AddToClassList(UssClass + "__row");
                _emptyRow.AddToClassList(BaseField<bool>.ussClassName);
                _emptyTitle = new Label();
                _emptyTitle.AddToClassList(BaseField<bool>.labelUssClassName);
                _emptyRow.Add(_emptyTitle);
                _emptyText = new Label();
                _emptyText.AddToClassList(UssClass + "__mini");
                _emptyRow.Add(_emptyText);
                Add(_emptyRow);
                _rows = new VisualElement();
                Add(_rows);
            }

            internal void ApplyLabelWidth(float w) => SetWidth(_emptyTitle, w);

            internal void Refresh(string title, string tooltip, string[] files, bool[] forTexture) {
                bool empty = files.Length == 0;
                NoticeView.SetDisplay(_title, !empty);
                NoticeView.SetDisplay(_emptyRow, empty);
                if (empty) {
                    ZoneCard.SetText(_emptyTitle, title);
                    ZoneCard.SetTooltip(_emptyTitle, tooltip);
                    ZoneCard.SetText(_emptyText, Localization.PresetGroupEmpty);
                    ZoneCard.SetTooltip(_emptyText, tooltip);
                } else {
                    ZoneCard.SetText(_title, title);
                    ZoneCard.SetTooltip(_title, tooltip);
                }
                if (!Same(files, forTexture)) {
                    _shownFiles = (string[])files.Clone();
                    _shownForTexture = (bool[])forTexture.Clone();
                    _rows.Clear();
                    _rowList.Clear();
                    for (int i = 0; i < files.Length; i++) {
                        var row = new Row(_owner, files[i], forTexture[i]);
                        _rowList.Add(row);
                        _rows.Add(row);
                    }
                }
                foreach (var row in _rowList) {
                    row.Refresh();
                }
            }

            private bool Same(string[] files, bool[] forTexture) {
                if (files.Length != _shownFiles.Length) {
                    return false;
                }
                for (int i = 0; i < files.Length; i++) {
                    if (files[i] != _shownFiles[i] || forTexture[i] != _shownForTexture[i]) {
                        return false;
                    }
                }
                return true;
            }
        }

        /// <summary>一覧の 1 行(名前・このテクスチャで作った印・「読込」・「×」)。</summary>
        private sealed class Row : VisualElement {
            private readonly Label _mark;
            private readonly Button _load, _delete;

            internal Row(PresetsSection owner, string file, bool forTexture) {
                AddToClassList(UssClass + "__row");
                AddToClassList(UssClass + "__item");
                string pname = Path.GetFileNameWithoutExtension(file);
                // 長い名前は名前のほうを欠けさせる(行が設定列より広くなって、列の右端が切れないように)。
                var nameLabel = new Label(pname) { name = "iroca-presets-item-name", tooltip = pname };
                nameLabel.AddToClassList(UssClass + "__item-name");
                Add(nameLabel);
                if (forTexture) {
                    _mark = new Label { name = "iroca-presets-item-mark" };
                    _mark.AddToClassList(UssClass + "__mini");
                    _mark.AddToClassList(UssClass + "__mark");
                    Add(_mark);
                }
                _load = new Button(() => owner.View.LoadPreset(file)) { name = "iroca-presets-item-load" };
                _load.AddToClassList(UssClass + "__load");
                Add(_load);
                _delete = new Button(() => owner.View.Delete(file)) { name = "iroca-presets-item-delete", text = "×" };
                _delete.AddToClassList(UssClass + "__delete");
                Add(_delete);
            }

            internal void Refresh() {
                if (_mark != null) {
                    ZoneCard.SetText(_mark, Localization.PresetForThisTexture);
                    ZoneCard.SetTooltip(_mark, Localization.PresetForThisTextureTooltip);
                }
                ZoneCard.SetText(_load, Localization.LoadPreset);
                ZoneCard.SetTooltip(_load, Localization.LoadPresetTooltip);
                ZoneCard.SetTooltip(_delete, Localization.DeletePresetTooltip);
            }
        }
    }
}
