// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウの下の帯(登録と書き出し。UI Toolkit。docs/ui-toolkit-migration.md の段 2)。いつも出続けるので、ふだんは 1 行だけにする:
    // 主の操作のボタンと、押すと設定の板を浮かべる「テクスチャとして書き出す」。
    //
    // 要素は BuildSection で一度だけ組み、状態は RefreshSection で写す(SetValueWithoutNotify。前と同じなら触らない)。
    // 値を書くのは要素の変更のコールバックから、このクラスのフィールド(ウィンドウに保存される)へ。
    internal partial class ExportView {
        [System.NonSerialized] private VisualElement _section;
        [System.NonSerialized] private VisualElement _mainGroup;
        // いつもある行(SteadyHeight)。
        [System.NonSerialized] private readonly System.Collections.Generic.List<VisualElement> _steadyRows =
            new System.Collections.Generic.List<VisualElement>();
        [System.NonSerialized] private Label _heading, _note;
        [System.NonSerialized] private Button _register, _export, _applyAndSave;
        [System.NonSerialized] private VisualElement _footRow;
        // 書き出しの設定の板(画像の右下に浮かべる)と、その出し入れ。
        [System.NonSerialized] private VisualElement _board;
        [System.NonSerialized] private FloatFade _boardFade;
        [System.NonSerialized] private bool _boardOpen;
        [System.NonSerialized] private Toggle _saveAsNewToggle, _inheritToggle, _shadowMatchToggle;
        [System.NonSerialized] private TextField _fileNameField;
        [System.NonSerialized] private Label _savedNameLabel;
        [System.NonSerialized] private Button _openFolderButton, _revealButton;
        [System.NonSerialized] private HelpBox _boundUnreadable, _exportUsersHint;
        [System.NonSerialized] private ObjectField _boundRecipeField;
        [System.NonSerialized] private NoticeView _errorNotice;
        // 欄ごと押せない理由(テクスチャが無い・ジョブ中)。押せるときは null。写すときに入れ、どの要素のツールチップにもこれを出す。
        [System.NonSerialized] private string _blockedReason;
        [System.NonSerialized] private readonly IrocaWindow.PathTooltip _boundRecipeTip = new IrocaWindow.PathTooltip();

        /// <summary>下の帯の要素の木を組む(ウィンドウの殻の CreateGUI から)。状態は <see cref="RefreshSection"/> で写す。</summary>
        internal VisualElement BuildSection() {
            _section = new VisualElement { name = "iroca-export" };
            _section.AddToClassList("iroca-window__export");
            _section.AddToClassList("iroca-export");

            // 直近のエラー(消えない表示)。テクスチャを閉じた後も「閉じる」を押せるように、無効にする範囲の外に置く。
            _errorNotice = new NoticeView("iroca-export-error");
            _errorNotice.Pressed += _ => {
                _lastError = null;
                _host.RequestRepaint();
            };
            _errorNotice.Show(false);
            _section.Add(_errorNotice);

            // テクスチャが無いときに無効にする範囲。
            _mainGroup = new VisualElement { name = "iroca-export-main" };
            _section.Add(_mainGroup);
            AddRegisterDetails(_mainGroup);

            // 書き出しと登録の行。登録(非破壊)が主: 元のテクスチャを書き換えず、アバターのビルド時にだけ差し替える。テクスチャへの
            // 書き出しは、配布する衣装や NDMF を使わない場面のためのもので、設定は押したときに浮かべる。NDMF が無ければ書き出しが主になる。
            _footRow = Row("iroca-export-row");
            _footRow.AddToClassList("iroca-export__foot");
            _heading = IrocaParts.Heading("iroca-export-heading");
            _footRow.Add(_heading);
            _note = new Label { name = "iroca-export-note" };
            _note.AddToClassList("iroca-small");
            _note.AddToClassList("iroca-elide");
            _note.AddToClassList("iroca-export__note");
            _footRow.Add(_note);
            _export = new Button(() => SetBoardOpen(!_boardOpen)) { name = "iroca-export-texture" };
            _register = new Button(() => _host.RegisterToAvatar()) { name = "iroca-export-register" };
            // 主のボタンを左に置き、残りの幅を全部使う。
            foreach (var b in RegisterFirst ? new[] { _register, _export } : new[] { _export, _register }) {
                b.AddToClassList("iroca-export__foot-button");
                ElideText(b);
                _footRow.Add(b);
            }
            (RegisterFirst ? _register : _export).AddToClassList("iroca-export__foot-button--main");
            _mainGroup.Add(_footRow);
            _section.RegisterCallback<GeometryChangedEvent>(_ => {
                PlaceBoard();
                // 帯の幅でボタンの字の長さを決める(RefreshSection)。幅が変わったその場で写す。
                RefreshSection();
            });
            return _section;
        }

        /// <summary>書き出しの設定の板を組む(殻が、プレビューの面より手前に置く)。</summary>
        internal VisualElement BuildBoard() {
            _board = IrocaParts.Div("iroca-float iroca-export__board");
            _board.name = "iroca-export-board";
            AddTextureExportOptions(_board);
            _boardFade = new FloatFade(_board, new Vector2(0f, 8f));
            _boardOpen = false;
            PlaceBoard();
            return _board;
        }

        // NDMF があり、アバターへの登録が使えるか。
#if IROCA_NDMF_PRESENT
        private const bool RegisterFirst = true;
#else
        private const bool RegisterFirst = false;
#endif

        private void SetBoardOpen(bool open) {
            if (_board == null || _boardOpen == open) {
                return;
            }
            _boardOpen = open;
            RefreshSection();
            _boardFade.Set(open, animate: true);
        }

        /// <summary>書き出しの設定を開いているか。</summary>
        internal bool BoardOpen => _boardOpen;

        /// <summary>書き出しの設定を閉じる。</summary>
        internal void CloseBoard() => SetBoardOpen(false);

        /// <summary>板の外を押したら閉じる(<paramref name="target"/> = 押した要素。板を開くボタンは自分で開閉する)。</summary>
        internal void CloseBoardOnOutsidePress(VisualElement target) {
            if (_boardOpen && target != null && target != _board && !_board.Contains(target) && target != _export && !_export.Contains(target)) {
                CloseBoard();
            }
        }

        // 板を下の帯のすぐ上に置く(帯の高さは、保存先のレシピなどの行の出入りで変わる)。
        private void PlaceBoard() {
            float h = _section.layout.height;
            if (_board != null && h > 0f) {
                _board.style.bottom = h + BoardGap;
            }
        }

        private const float BoardGap = 8f;
        // 帯の幅の境: 見出しも置ける幅・ボタン 2 つを長い字(英語の Register to Avatar (Non-Destructive) と Export as a Texture)で並べられる幅・
        // 注記も置ける幅。
        private const float HeadingMinWidth = 400f, LongLabelMinWidth = 590f, NoteMinWidth = 780f;

        /// <summary>
        /// 出入りするものが 1 つも無いときの欄の高さ(いつもある行だけ。まだ配置されていなければ 0)。殻が設定列の幅を決めるのに使う。
        /// エラー・保存先のレシピ・影の色の設定・案内は、出ていても数えない(数えると、出入りのたびに設定列の幅まで動く)。
        /// </summary>
        internal float SteadyHeight {
            get {
                float row = NoticeView.OuterHeight(_footRow);
                var s = _section?.resolvedStyle;
                float h = row <= 0f ? 0f : row + s.paddingTop + s.paddingBottom + s.borderTopWidth;
                return float.IsNaN(h) ? 0f : h;
            }
        }

        private static VisualElement Row(string name) {
            var row = new VisualElement { name = name };
            row.AddToClassList("iroca-export__row");
            return row;
        }

        // 入りきらない字を省略にする。省略したときに Unity がツールチップを文字の全文へ差し替えるのは止める(操作の説明や、無効の理由が消える)。
        private static void ElideText(Button b) {
            b.AddToClassList("iroca-export__elided-button");
            b.displayTooltipWhenElided = false;
        }

        // テクスチャへの書き出しの設定。「適用して保存」を押すまで効かない。
        // ファイル名の欄は、新規ファイルにしないときも消さずに無効にする(出し入れすると、下のボタンが動いて押し間違える)。
        private void AddTextureExportOptions(VisualElement parent) {
            _saveAsNewToggle = AddCheck(parent, "iroca-export-save-as-new", v => {
                saveAsNewFile = v;
                _host.RequestRepaint();
            });
            _inheritToggle = AddCheck(parent, "iroca-export-inherit", v => inheritImportSettings = v);
            _fileNameField = new TextField { name = "iroca-export-file-name" };
            _fileNameField.AddToClassList("iroca-line");
            _fileNameField.RegisterValueChangedCallback(e => {
                newFileName = e.newValue;
                _host.RequestRepaint();
            });
            parent.Add(_fileNameField);

            // 入れた名前を作り替えて保存するときだけ、保存される名前を欄の下に出す(RefreshSavedName)。
            _savedNameLabel = new Label { name = "iroca-export-saved-name", displayTooltipWhenElided = false };
            NoticeView.SetDisplay(_savedNameLabel, false);
            _savedNameLabel.AddToClassList("iroca-small");
            _savedNameLabel.AddToClassList("iroca-elide");
            _savedNameLabel.AddToClassList("iroca-export__saved-name");
            parent.Add(_savedNameLabel);

            _applyAndSave = new Button(ApplyRecolor) { name = "iroca-export-apply" };
            _applyAndSave.AddToClassList("iroca-line");
            ElideText(_applyAndSave);
            parent.Add(_applyAndSave);

            var row = Row("iroca-export-open-row");
            row.AddToClassList("iroca-line");
            _openFolderButton = new Button(() => {
                string path = AssetDatabase.GetAssetPath(_host.SourceTexture);
                if (!string.IsNullOrEmpty(path)) {
                    EditorUtility.RevealInFinder(path);
                }
            }) { name = "iroca-export-open-folder" };
            // 保存後に Unity 内で書き出し先へ辿り着く導線(「フォルダを開く」は OS のファイルマネージャを開くだけ)。
            _revealButton = new Button(RevealLastSavedInProject) { name = "iroca-export-reveal" };
            foreach (var b in new[] { _openFolderButton, _revealButton }) {
                b.AddToClassList("iroca-export__half-button");
                ElideText(b);
                row.Add(b);
            }
            _revealButton.AddToClassList("iroca-gap");
            parent.Add(row);
        }

        private static Toggle AddCheck(VisualElement parent, string name, System.Action<bool> write) {
            var toggle = new Toggle { name = name };
            toggle.AddToClassList("iroca-line");
            toggle.RegisterValueChangedCallback(e => {
                if (e.target == toggle) {
                    write(e.newValue);
                }
            });
            parent.Add(toggle);
            return toggle;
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
            // lilToon の影の色を変更先カラーに合わせるか(合わせられるマテリアルが見つかったら出し、同じテクスチャの間は残す)。
            _shadowMatchToggle = new Toggle { name = "iroca-export-shadow-match" };
            _shadowMatchToggle.RegisterValueChangedCallback(e => _host.OnShadowMatchToggled(e.newValue));
            parent.Add(_shadowMatchToggle);
            _exportUsersHint = new HelpBox("", HelpBoxMessageType.Info) { name = "iroca-export-users" };
            parent.Add(_exportUsersHint);
            foreach (var e in new VisualElement[] { _boundRecipeField, _boundUnreadable, _shadowMatchToggle, _exportUsersHint }) {
                e.AddToClassList("iroca-export__detail");
            }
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
            if (noTexture) {
                CloseBoard();
            }
            _blockedReason = noTexture ? Localization.ExportDisabledNoTexture
                : _host.IsJobBlockingUI ? Localization.DisabledDuringJob
                : null;
            // 縦並び(狭いウィンドウ)と、プレビューの列が狭いときは、長い字のボタンを短い字にする(英語の全文が入らない)。
            float width = _section.layout.width;
            bool compact = !_host.IsSideBySideLayout || (width > 0f && width < LongLabelMinWidth);
            string register = compact ? Localization.RegisterNonDestructiveShort : Localization.RegisterNonDestructive;
            // NDMF が無いときも押せる: 使えない理由と直し方を出す(RegisterToAvatar)。
            string registerTip = RegisterFirst ? Localization.RegisterNonDestructiveTooltip : NdmfUnavailableText;
            if (register != Localization.RegisterNonDestructive) {
                registerTip = Localization.RegisterNonDestructive + "\n" + registerTip;
            }
            // ソロ表示はプレビュー専用で、保存すると全ゾーンが適用される。「見えているもの＝保存されるもの」でないことを、保存のボタンの
            // 字とツールチップで示す(案内の枠を出し入れすると、ソロを押すたびに欄の高さとプレビューの倍率が変わり、前後を見比べられない)。
            bool solo = _host.SoloZone != null;
            string apply = solo ? Localization.ApplyAndSaveAllZones : Localization.ApplyAndSave;
            string applyTip = solo
                ? Localization.ExportSoloWarning + "\n" + Localization.ApplyAndSaveTooltip
                : Localization.ApplyAndSaveTooltip;

            // 狭い帯では、注記と見出しがボタンの場所を取らないように隠す(注記は、登録・書き出しのツールチップにも同じことが書いてある)。
            SetText(_heading, Localization.StepExport);
            NoticeView.SetDisplay(_heading, _host.IsSideBySideLayout && (width <= 0f || width >= HeadingMinWidth));
            NoticeView.SetDisplay(_note, _host.IsSideBySideLayout && width >= NoteMinWidth);
            _section.EnableInClassList("iroca-export--narrow", compact);
            SetText(_register, register);
            SetTooltip(_register, Tip(registerTip));
            SetText(_export, Localization.ExportAsTexture);
            SetTooltip(_export, Tip(Localization.ExportAsTextureTooltip));
            _export.EnableInClassList("iroca-button--on", _boardOpen);
            string note = RegisterFirst ? Localization.RegisterKeepsOriginalNote
                : saveAsNewFile ? Localization.ExportKeepsOriginalNote : Localization.ExportOverwritesOriginalNote;
            SetText(_note, noTexture ? "" : note);
            SetText(_applyAndSave, apply);
            SetTooltip(_applyAndSave, Tip(applyTip));
            RefreshTextureExportOptions();
            RefreshRegisterDetails();

            bool error = !string.IsNullOrEmpty(_lastError);
            _errorNotice.Show(error);
            if (error) {
                _errorNotice.Set(_lastError, MessageType.Error, (Localization.DismissError, Localization.DismissErrorTooltip));
            }
        }

        // 押せる間は normal、欄ごと押せない間はその理由。
        private string Tip(string normal) => _blockedReason ?? normal;

        // 字を省略することがあるボタンのツールチップ。狭いウィンドウ(縦並び)でだけ、ボタンの字の全文を 1 行目に出す。
        private string TipWithLabel(string label, string normal) =>
            _blockedReason ?? (_host.IsSideBySideLayout ? normal : label + "\n" + normal);

        // 「保存される名前」の行。ファイル名を打っている途中・マウスを押している間は、出し入れしない(出ていれば文だけ替える)。1 文字ごとに
        // 出し入れすると、打っている欄・設定列・プレビューがそのたびに上下し、欄を抜けて主のボタンを押した瞬間に出し入れすると、
        // ボタンが動いてクリックが外れる。欄を抜けて指を離した後の写し直し(PollShellVersion)で合わせる。
        private void RefreshSavedName() {
            string savedName = SavedNameHint();
            bool shown = _savedNameLabel.style.display != DisplayStyle.None;
            if (shown != (savedName != null)) {
                if (!_host.PointerHeld && !HasFocus(_fileNameField)) {
                    shown = savedName != null;
                    NoticeView.SetDisplay(_savedNameLabel, shown);
                } else if (shown && saveAsNewFile) {
                    // 行を残している間は、打った名前のとおりでも、保存される名前を書いておく。
                    savedName = ExportPipeline.NewFileName(newFileName);
                }
            }
            if (shown && savedName != null) {
                string text = Localization.SavedFileName(savedName);
                SetText(_savedNameLabel, text);
                // 長い名前は末尾が省略になる(替わった拡張子など、見せたい所が隠れる)ので、全文を出す。
                SetTooltip(_savedNameLabel, text);
            }
        }

        private static bool HasFocus(VisualElement field) {
            var focused = field.focusController?.focusedElement as VisualElement;
            return focused != null && (focused == field || field.Contains(focused));
        }

        private void RefreshTextureExportOptions() {
            SetText(_saveAsNewToggle, Localization.SaveAsNewFile);
            SetTooltip(_saveAsNewToggle, Tip(Localization.SaveAsNewFileTooltip));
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
            SetTooltip(_fileNameField, Tip(saveAsNewFile ? Localization.FileNameTooltip : Localization.FileNameDisabledTooltip));
            RefreshSavedName();

            SetText(_inheritToggle, Localization.InheritImportSettings);
            SetTooltip(_inheritToggle, Tip(Localization.InheritImportSettingsTooltip));
            if (_inheritToggle.value != inheritImportSettings) {
                _inheritToggle.SetValueWithoutNotify(inheritImportSettings);
            }
            SetText(_openFolderButton, Localization.OpenFolder);
            SetTooltip(_openFolderButton, TipWithLabel(Localization.OpenFolder, Localization.OpenFolderTooltip));
            bool saved = !string.IsNullOrEmpty(_lastSavedAssetPath);
            SetText(_revealButton, Localization.RevealInProject);
            SetTooltip(_revealButton, TipWithLabel(Localization.RevealInProject,
                saved ? Localization.RevealInProjectTooltip : Localization.RevealInProjectDisabledTooltip));
            if (_revealButton.enabledSelf != saved) {
                _revealButton.SetEnabled(saved);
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
                // 欄は表示だけで押せないので、どのレシピかの全文(パス)はツールチップの 1 行目で見せる。
                SetTooltip(_boundRecipeField, _boundRecipeTip.Text(bound, Localization.BoundRecipeTooltip));
            }
            // 読めないレシピ(新しい版のいろかで作られた・壊れた)には保存も登録もしないので、そう知らせる。
            bool unreadable = bound != null && BoundRecipeUnreadable(bound);
            NoticeView.SetDisplay(_boundUnreadable, unreadable);
            if (unreadable) {
                string unreadableText = JapaneseWrap.Apply(Localization.BoundRecipeUnreadable);
                if (_boundUnreadable.text != unreadableText) {
                    _boundUnreadable.text = unreadableText;
                }
            }
            _host.RefreshShadowMatchToggle(_shadowMatchToggle, _blockedReason);
            // 以前書き出した画像をマテリアルに差していると非破壊が効かないので、登録で戻せることを知らせる。
            // NDMF が無ければ登録できないので、勧めない。
            int exportUsers = RegisterFirst ? ExportUsersCount() : 0;
            NoticeView.SetDisplay(_exportUsersHint, exportUsers > 0);
            if (exportUsers > 0) {
                string text = JapaneseWrap.Apply(string.Format(Localization.ExportUsersHintFormat, exportUsers));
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
