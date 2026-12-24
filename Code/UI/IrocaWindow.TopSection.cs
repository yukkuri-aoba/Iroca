// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // ウィンドウの上部(UI Toolkit。docs/ui-toolkit-migration.md の段 2): テクスチャ欄・何も開いていないときの案内(空の状態)・
    // テクスチャ欄の下の案内の列(対処の要る帯・次の一手・閉じられるお知らせ)。横並びではウィンドウの上、縦並び(狭いウィンドウ)では設定列の
    // 先頭に置く(IrocaWindow.Shell の ApplyShellMode が付け替える)。
    //
    // 要素は CreateGUI で一度だけ組み、状態は RefreshTopSection で写す(前と同じなら触らない)。値を書くのは要素の変更の
    // コールバックから、今の書き込みの入口へ。出す・出さないの判断は、以前の IMGUI と同じ関数(NextStepHint・
    // LargeSourceNoticeText ほか)を使う。IMGUI では Layout と Repaint で並ぶ要素がそろうよう Layout のときだけ判断していたが、
    // UI Toolkit にはその縛りが無いので、写すたびに判断する。
    //
    // AI(Sentis とモデル)の知らせと導入の案内は AiAlertsView・AiSetupView(段 5b。出す条件と押したときの入口は MaskSuggestSection)。
    public partial class IrocaWindow {
        [System.NonSerialized] private VisualElement _topSection, _textureRow;
        [System.NonSerialized] private ObjectField _textureField;
        [System.NonSerialized] private Button _closeTextureButton;
        [System.NonSerialized] private VisualElement _emptyState;
        [System.NonSerialized] private Label _emptyTitle, _emptySteps, _nextStepLabel;
        [System.NonSerialized] private NoticeView _nSaveFailed, _nLoadFailed, _nMaskUndoTooOld, _nUnbound, _nSourceLocked,
            _nReadWrite, _nMaterialColor, _nShadowColor, _nTranslation, _nLargeSource, _nPngGamma, _nUpdate;
        [System.NonSerialized] private DropdownField _materialChoice;
        [System.NonSerialized] private AiAlertsView _aiAlerts;
        [System.NonSerialized] private AiSetupView _aiSetup;
        [System.NonSerialized] private Button _closableRow;
        [System.NonSerialized] private VisualElement _closableList;
        [System.NonSerialized] private readonly PathTooltip _textureTip = new PathTooltip();
        // 影の色の案内の「影の色も合わせる」で合わせるマテリアル(写したときのもの)。
        [System.NonSerialized] private List<Material> _shadowNoticeMaterials;
        // 上部を写す間隔(秒)。読み込みの終わり・マテリアルの色の読み直しなど、UI の版を進めずに変わる状態を反映する。
        private const double TopSectionPollInterval = 0.25;

        private VisualElement BuildTopSection() {
            _topSection = new VisualElement { name = "iroca-top" };
            _topSection.AddToClassList("iroca-window__top");
            _topSection.AddToClassList("iroca-top");

            // テクスチャ欄。見出し「① 元テクスチャ」を欄のラベルにして 1 行にする。開いているときは右端に「閉じる」を置く。
            var row = new VisualElement { name = "iroca-texture-row" };
            row.AddToClassList("iroca-texture-row");
            _textureField = new ObjectField { name = "iroca-texture-field", objectType = typeof(Texture2D), allowSceneObjects = false };
            _textureField.AddToClassList("iroca-texture-row__field");
            _textureField.labelElement.AddBoldClass("iroca-texture-row__heading");
            _textureField.RegisterValueChangedCallback(e => {
                var tex = e.newValue as Texture2D;
                if (tex != (_pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture)) {
                    // 切り替えは次の Layout(ほかの欄は IMGUI で、描いている途中に編集内容を替えない)。
                    RequestSourceTextureSwitch(tex);
                    RequestRepaint();
                }
            });
            row.Add(_textureField);
            _closeTextureButton = new Button(() => {
                RequestSourceTextureSwitch(null);
                RequestRepaint();
            }) { name = "iroca-texture-close" };
            row.Add(_closeTextureButton);
            _topSection.Add(row);
            _textureRow = row;

            // 空の状態(何も開いていないウィンドウ): 何をするウィンドウかと、最初にすること。
            _emptyState = new VisualElement { name = "iroca-empty" };
            _emptyState.AddToClassList("iroca-empty");
            _emptyTitle = new Label();
            _emptyTitle.AddBoldClass("iroca-empty__title");
            _emptyState.Add(_emptyTitle);
            _emptySteps = new Label();
            _emptySteps.AddToClassList("iroca-empty__steps");
            _emptyState.Add(_emptySteps);
            _topSection.Add(_emptyState);

            // 対処の要る帯(いつも出す)。
            _nSaveFailed = AddTopNotice("iroca-notice-save-failed");
            _nLoadFailed = AddTopNotice("iroca-notice-load-failed");
            _nMaskUndoTooOld = AddTopNotice("iroca-notice-mask-undo");
            _nUnbound = AddTopNotice("iroca-notice-unbound");
            _nUnbound.Pressed += _ => {
                // 結び付けは次の Layout で(ProcessPendingSourceTextureSwitch)。
                _pendingRecipeBind = _unboundSingleRecipe;
                RequestRepaint();
            };
            _nSourceLocked = AddTopNotice("iroca-notice-source-locked");
            _nSourceLocked.Pressed += _ => {
                var texture = SourceTexture;
                EditorApplication.delayCall += () => {
                    if (this == null || texture == null || _previewView == null) {
                        return;
                    }
                    if (!_previewView.RetryLockedSource(texture)) {
                        ShowNotification(new GUIContent(Localization.SourceFileStillLocked));
                    }
                    RequestRepaint();
                };
            };
            _nReadWrite = AddTopNotice("iroca-notice-read-write");
            _nReadWrite.Pressed += _ => {
                // 取り込み直しは、ほかの欄の描画が終わってから。
                var texture = SourceTexture;
                EditorApplication.delayCall += () => {
                    if (texture != null) {
                        TextureIO.EnableReadWrite(texture);
                    }
                };
            };
            _nMaterialColor = AddTopNotice("iroca-notice-material-color");
            _nMaterialColor.Pressed += _ => DismissTextureNotice(MaterialColorDismissedKeyPrefix);
            _materialChoice = new DropdownField { name = "iroca-material-choice" };
            _materialChoice.AddToClassList("iroca-notice__extra");
            _materialChoice.RegisterValueChangedCallback(_ => {
                int choice = _materialChoice.index;
                var groups = _materialColorGroups;
                if (groups == null || choice < 0 || choice >= groups.Count || choice == _materialColorChoice) {
                    return;
                }
                _materialColorChoice = choice;
                AppearanceReport = groups[choice][0];
                RequestRepaint();
            });
            _topSection.Add(_materialChoice);
            _nShadowColor = AddTopNotice("iroca-notice-shadow-color");
            _nShadowColor.Pressed += i => {
                // ボタンは「影の色も合わせる」(合わせられるときだけ)と「閉じる」。
                var materials = _shadowNoticeMaterials;
                if (materials != null && i == 0) {
                    var chosen = new List<Material>(materials);
                    EditorApplication.delayCall += () => {
                        if (this != null) {
                            MatchShadowColors(chosen);
                        }
                    };
                } else {
                    DismissTextureNotice(IrocaPrefs.ShadowColorDismissedPrefix);
                }
            };

            // 次の一手(手順が済めば文が無くなる。RefreshNextStep)。
            _nextStepLabel = new Label { name = "iroca-next-step" };
            _nextStepLabel.AddToClassList("iroca-next-step");
            NoticeView.SetDisplay(_nextStepLabel, false);
            _nextStepBlank = false;
            _nextStepReserve = 0f;
            _topSection.Add(_nextStepLabel);

            // AI が動かない状態の知らせ(導入直後の再起動の勧め・Burst の失敗)。何も無ければ高さ 0。
            _aiAlerts = new AiAlertsView(this);
            _topSection.Add(_aiAlerts);

            // 閉じられるお知らせ。2 つ以上あって全部出すとプレビューの枠が小さくなるときだけ、1 行にまとめる(押すと全部出す)。
            _closableRow = new Button(() => {
                ClosableNoticesExpanded = !ClosableNoticesExpanded;
                RequestRepaint();
            }) { name = "iroca-notices-row" };
            _closableRow.AddToClassList("iroca-notices__row");
            _topSection.Add(_closableRow);
            _closableList = new VisualElement { name = "iroca-notices" };
            _closableList.AddToClassList("iroca-notices__list");
            _topSection.Add(_closableList);
            _nTranslation = AddTopNotice("iroca-notice-translation", _closableList);
            _nTranslation.Pressed += _ => {
                Localization.CloseEnglishTranslationNotice();
                RequestRepaint();
            };
            _nLargeSource = AddTopNotice("iroca-notice-large-source", _closableList);
            _nLargeSource.Pressed += _ => DismissTextureNotice(LargeSourceDismissedKeyPrefix);
            _nPngGamma = AddTopNotice("iroca-notice-png-gamma", _closableList);
            _nPngGamma.Pressed += _ => DismissTextureNotice(IrocaPrefs.PngGammaDismissedPrefix);
            _aiSetup = new AiSetupView(this);
            NoticeView.SetDisplay(_aiSetup, false);
            _closableList.Add(_aiSetup);
            _nUpdate = AddTopNotice("iroca-notice-update", _closableList);
            _nUpdate.Pressed += i => {
                string latest = UpdateCheck.AvailableVersion;
                if (i == 0) {
                    Application.OpenURL(UpdateCheck.ChangelogUrl);
                } else if (i == 1) {
                    Application.OpenURL(IrocaManual.OnlineUrl + UpdateNotice.ManualAnchor);
                } else if (latest != null) {
                    UpdateCheck.Dismiss(latest);
                    RequestRepaint();
                }
            };

            _topSection.RegisterCallback<GeometryChangedEvent>(_ => OnTopSectionGeometryChanged());
            return _topSection;
        }

        private NoticeView AddTopNotice(string name, VisualElement parent = null) {
            var n = new NoticeView(name);
            n.Show(false);
            (parent ?? _topSection).Add(n);
            return n;
        }

        // 「閉じる」付きの、テクスチャごとの案内を閉じる(そのテクスチャでは Unity を閉じるまで出さない)。
        private void DismissTextureNotice(string keyPrefix) {
            SessionState.SetBool(keyPrefix + CurrentTexturePath(SourceTexture), true);
            RequestRepaint();
        }

        private static (string, string) Btn(string label, string tooltip) => (label, tooltip);

        private (string, string) DismissButton(string tooltip) => Btn(Localization.LargeSourceDismiss, tooltip);

        /// <summary>状態を上部へ写す(UI の版が進んだとき・一定の間隔。前と同じなら触らない)。</summary>
        private void RefreshTopSection() {
            if (_topSection == null) {
                return;
            }
            bool noTexture = SourceTexture == null;

            // テクスチャ欄。
            var shownTex = _pendingSourceTextureSet ? _pendingSourceTexture : SourceTexture;
            if (_textureField.value != shownTex) {
                _textureField.SetValueWithoutNotify(shownTex);
            }
            // 済んだ手順に ✓ を付ける。
            string heading = Localization.StepPrefixTexture + Localization.SourceTexture
                             + (StepTextureDone ? Localization.StepDoneMark : "");
            if (_textureField.label != heading) {
                _textureField.label = heading;
            }
            // 狭いウィンドウでは長い名前が欄の中で切れるので、パスの全文をツールチップの 1 行目に出す。
            SetTooltip(_textureField, _textureTip.Text(shownTex, Localization.TextureTooltip));
            NoticeView.SetDisplay(_closeTextureButton, shownTex != null);
            SetText(_closeTextureButton, Localization.CloseTexture);
            SetTooltip(_closeTextureButton, Localization.CloseTextureTooltip);

            NoticeView.SetDisplay(_emptyState, noTexture);
            if (noTexture) {
                SetText(_emptyTitle, Localization.EmptyStateTitle);
                SetText(_emptySteps, JapaneseWrap.Apply(Localization.WorkflowHint));
            }

            // 保存と読み込みの失敗は Console だけでは気づけないので、直るまで出す。
            _nSaveFailed.Show(_lastSaveFailed);
            if (_lastSaveFailed) {
                _nSaveFailed.Set(Localization.EditSaveFailedBanner, MessageType.Error);
            }
            bool loadFailed = SessionLoadFailed || (_maskView != null && _maskView.MaskLoadFailed);
            _nLoadFailed.Show(loadFailed);
            if (loadFailed) {
                _nLoadFailed.Set(Localization.EditLoadFailedBanner, MessageType.Warning);
            }
            // マスクを戻せない版まで Undo した(ゾーンと設定だけが戻った)。
            bool maskTooOld = MaskUndoTooOld;
            _nMaskUndoTooOld.Show(maskTooOld);
            if (maskTooOld) {
                _nMaskUndoTooOld.Set(Localization.MaskUndoTooOldBanner, MessageType.Warning);
            }
            // どのレシピにも結び付いていないと、編集はレシピ(シーンのプレビューとアップロード)に入らない。
            if (_unboundRecipeCount >= 2) {
                _nUnbound.Show(true);
                _nUnbound.Set(string.Format(Localization.UnboundRecipesFormat, _unboundRecipeCount), MessageType.Warning);
            } else if (_unboundRecipeCount == 1 && _unboundSingleRecipe != null) {
                // 1 つだけなのに結び付いていない = 結び付いていたレシピが消えたなど。ひとりでには結び付けず、選んでもらう。
                _nUnbound.Show(true);
                _nUnbound.Set(string.Format(Localization.UnboundSingleRecipeFormat, _unboundSingleRecipe.name), MessageType.Warning,
                    Btn(Localization.BindToRecipe, Localization.BindToRecipeTooltip));
            } else {
                _nUnbound.Show(false);
            }

            // Read/Write を求めるのは、原本ファイルからも画素を取れないときだけ(PSD/TGA 等)。元ファイルを開けずにいる
            // (ほかのアプリがつかんでいる)ときは、Read/Write の案内の代わりに、開けないことを知らせる(上の CanReadSource の後で聞く)。
            bool unreadable = !noTexture && !CanReadSource(SourceTexture);
            bool sourceLocked = !noTexture && _previewView != null && _previewView.SourceFileLocked(SourceTexture);
            _nSourceLocked.Show(sourceLocked);
            if (sourceLocked) {
                _nSourceLocked.Set(!unreadable ? Localization.SourceFileLockedUsingImported : Localization.SourceFileLockedNoPixels,
                    MessageType.Warning, Btn(Localization.SourceFileReload, Localization.SourceFileReloadTooltip));
            }
            bool readWrite = unreadable && !sourceLocked;
            _nReadWrite.Show(readWrite);
            if (readWrite) {
                _nReadWrite.Set(Localization.ReadWriteError, MessageType.Error,
                    Btn(Localization.EnableReadWrite, Localization.EnableReadWriteTooltip));
            }

            // マテリアルの色の設定(メインカラー・色調補正・重ね描きなど)で、アバター上の色がテクスチャと違うとき。
            RefreshMaterialColorNotice();
            RefreshShadowColorNotice();

            RefreshNextStep();

            // AI が動かない状態の知らせ。手で置いたモデルもここで検出する(導入の案内を出すかを決める前)。
            _aiAlerts.Refresh();
            RefreshClosableNotices();
            AlignNoticeButtonColumns();
        }

        // ───────────── 次の一手の行 ─────────────

        // 行を出したときの条件(テクスチャ・言語・並び・ウィンドウの大きさ)。どれかが変わったら、空けておいた場所を詰める。
        [System.NonSerialized] private Texture2D _nextStepTexture;
        [System.NonSerialized] private LanguageMode _nextStepLang = (LanguageMode)(-1);
        [System.NonSerialized] private bool _nextStepStacked;
        [System.NonSerialized] private Vector2 _nextStepSize;
        // 空けておく高さ(同じ条件の間に出した行のうち、いちばん高いもの)と、文が無くて場所だけ空けているか。
        [System.NonSerialized] private float _nextStepReserve;
        [System.NonSerialized] private bool _nextStepBlank;

        /// <summary>
        /// 「次の手順」の行を写す。手順が進む・済むのは、ちょうど設定列の欄を操作しているときなので、文が短くなる・無くなるたびに
        /// 行を詰めると、設定列とプレビュー全体が 1 行分(約 16px)跳ね、続けてつかもうとしたスライダーがカーソルの下から外れた
        /// (利用者の指摘)。そこで、一度出した行の高さは空けたままにし、詰めるのは、どのみち並びが変わるとき(テクスチャを替えた・
        /// 閉じた、ウィンドウの大きさか並びが変わった、言語を替えた)だけにする。まだ一度も出していなければ場所を取らない。
        /// </summary>
        private void RefreshNextStep() {
            if (_nextStepLabel == null) {
                return;
            }
            var tex = SourceTexture;
            var lang = Localization.CurrentLanguage;
            var size = ShellSize;
            bool replaced = !ReferenceEquals(_nextStepTexture, tex) || _nextStepLang != lang;
            bool relaid = replaced || _nextStepStacked != _stacked || _nextStepSize != size;
            if (relaid) {
                _nextStepTexture = tex;
                _nextStepLang = lang;
                _nextStepStacked = _stacked;
                _nextStepSize = size;
                _nextStepReserve = 0f;
                _nextStepLabel.style.minHeight = StyleKeyword.Null;
                if (_nextStepBlank) {
                    HideNextStep();
                }
            }
            // スライダーのドラッグ中・名前や数値を打っている途中は、前の文面のまま据え置く(文が替わって行数が変わると、触っている欄ごと
            // 設定列がずれる)。テクスチャか言語が替わったときは据え置かない(前のゾーン名・前の言語が残る)。
            if (!replaced && (PointerHeld || TypingInWindow)) {
                return;
            }
            string next = JapaneseWrap.Apply(NextStepHint(out string full));
            bool shown = _nextStepLabel.style.display != DisplayStyle.None;
            if (string.IsNullOrEmpty(next)) {
                if (!shown || _nextStepBlank) {
                    return;
                }
                if (relaid) {
                    HideNextStep();
                    return;
                }
                ReserveNextStepHeight();
                _nextStepBlank = true;
                _nextStepLabel.style.visibility = Visibility.Hidden;
                return;
            }
            if (shown && !relaid && _nextStepLabel.text != next) {
                ReserveNextStepHeight();
            }
            _nextStepBlank = false;
            NoticeView.SetDisplay(_nextStepLabel, true);
            if (_nextStepLabel.style.visibility != Visibility.Visible) {
                _nextStepLabel.style.visibility = Visibility.Visible;
            }
            SetText(_nextStepLabel, next);
            // 名前を切ったときだけ、全文をツールチップに出す。
            SetTooltip(_nextStepLabel, full ?? "");
        }

        private void HideNextStep() {
            _nextStepBlank = false;
            NoticeView.SetDisplay(_nextStepLabel, false);
        }

        // 今の行の高さを、この先の下限にする(文が短くなっても詰めない)。まだ配置されていなければ何もしない。
        private void ReserveNextStepHeight() {
            float h = _nextStepLabel.layout.height;
            if (float.IsNaN(h) || h <= _nextStepReserve + 0.5f) {
                return;
            }
            _nextStepReserve = h;
            _nextStepLabel.style.minHeight = h;
        }

        // 殻の大きさ(まだ配置されていなければ 0)。
        private Vector2 ShellSize {
            get {
                var size = rootVisualElement.layout.size;
                return float.IsNaN(size.x) || float.IsNaN(size.y) ? Vector2.zero : size;
            }
        }

        // このウィンドウの文字の欄(ゾーン名・数値・ファイル名など)に打っている途中か。ほかのウィンドウへ移った後は数えない。
        private bool TypingInWindow => focusedWindow == this && UitkTextInputFocused(this);

        /// <summary>
        /// 利用者が閉じるまで出続けるお知らせ(英語の翻訳・AI の導入・更新)が使っている高さ(まとめた行だけのときは、その行)。
        /// 設定列の幅を決めるときに引く: 何日も出たままになりうるので、無いものとして幅を決めると、その間ずっと設定列が狭く、
        /// プレビューの左右に余白が残る。閉じたときだけ幅が変わるが、押した操作の結果なので跳ねには見えない。テクスチャごとの案内
        /// (大きい画像・PNG のガンマ)と失敗の帯は、切り替えや操作の途中で出入りするので引かない。
        /// </summary>
        private float StandingNoticesHeight() {
            if (_closableRow == null || _closableList == null) {
                return 0f;
            }
            float row = _closableRow.style.display != DisplayStyle.None ? NoticeView.OuterHeight(_closableRow) : 0f;
            if (_closableList.ClassListContains("iroca-notices__list--measure")) {
                return row;
            }
            foreach (var e in new VisualElement[] { _nTranslation, _aiSetup, _nUpdate }) {
                if (e != null && e.style.display != DisplayStyle.None) {
                    row += NoticeView.OuterHeight(e);
                }
            }
            return row;
        }

        private void RefreshClosableNotices() {
            bool translation = Localization.ShowEnglishTranslationNotice;
            string largeText = LargeSourceNoticeText();
            bool pngGamma = PngGammaNoticeShown();
            bool aiSetup = MaskSuggestSection.SetupBannerShown;
            string latest = UpdateNotice.BannerShown() ? UpdateCheck.AvailableVersion : null;

            _nTranslation.Show(translation);
            if (translation) {
                _nTranslation.Set(Localization.EnglishTranslationNotice, MessageType.Info,
                    Btn(Localization.EnglishTranslationNoticeClose, Localization.EnglishTranslationNoticeCloseTooltip));
            }
            _nLargeSource.Show(largeText != null);
            if (largeText != null) {
                _nLargeSource.Set(largeText, MessageType.Warning, DismissButton(Localization.LargeSourceDismissTooltip));
            }
            _nPngGamma.Show(pngGamma);
            if (pngGamma) {
                _nPngGamma.Set(string.Format(Localization.PngGammaNoticeFormat, _gammaValue), MessageType.Warning,
                    DismissButton(Localization.PngGammaDismissTooltip));
            }
            NoticeView.SetDisplay(_aiSetup, aiSetup);
            if (aiSetup) {
                _aiSetup.Refresh();
            }
            _nUpdate.Show(latest != null);
            if (latest != null) {
                // 更新は VCC / ALCOM に任せ、ここでは知らせて手順へ案内するだけ。
                _nUpdate.Set(string.Format(Localization.UpdateNoticeFormat, latest, UpdateCheck.CurrentVersion), MessageType.Info,
                    Btn(Localization.UpdateNoticeChanges, Localization.UpdateNoticeChangesTooltip),
                    Btn(Localization.UpdateNoticeHowTo, Localization.UpdateNoticeHowToTooltip),
                    Btn(Localization.UpdateNoticeDismiss, Localization.UpdateNoticeDismissTooltip));
            }

            var names = new List<string>(5);
            if (translation) {
                names.Add(Localization.TopNoticeNameTranslation);
            }
            if (largeText != null) {
                names.Add(Localization.TopNoticeNameLargeSource);
            }
            if (pngGamma) {
                names.Add(Localization.TopNoticeNamePngGamma);
            }
            if (aiSetup) {
                names.Add(Localization.TopNoticeNameAiSetup);
            }
            if (latest != null) {
                names.Add(Localization.TopNoticeNameUpdate);
            }
            DecideClosableNoticesFold(names);

            bool folded = _closableNoticesFolded;
            bool expanded = !folded || ClosableNoticesExpanded;
            NoticeView.SetDisplay(_closableRow, folded);
            if (folded) {
                SetText(_closableRow, string.Format(_closableNoticesRowText, expanded ? "▾" : "▸"));
                SetTooltip(_closableRow, Localization.TopNoticesRowTooltip);
            }
            // まとめて隠している間も、全部出したときの高さを測れるよう、場所を取らずに並べておく。
            _closableList.EnableInClassList("iroca-notices__list--measure", !expanded);
        }

        // 帯の右のボタンの列の幅を、上部の帯どうしでそろえる(いちばん広いボタンに合わせる)。列の配置された幅は、前にそろえた幅を下回らない
        // ので、いちばん広い帯が消えた後も広いままになった。見えているボタンの文字から測り、狭くなる側にもそろえ直す。
        private void AlignNoticeButtonColumns() {
            float max = 0f;
            foreach (var n in TopNotices()) {
                if (!ShownInTop(n) || n.ButtonColumn.style.display == DisplayStyle.None) {
                    continue;
                }
                foreach (var child in n.ButtonColumn.Children()) {
                    if (child is Button b && b.style.display != DisplayStyle.None) {
                        max = Mathf.Max(max, NaturalButtonWidth(b));
                    }
                }
            }
            if (max <= 0f) {
                return;
            }
            // 測った値は文字と余白だけで決まり、そろえた幅に依らない(配置の合図からも呼ばれるが、同じ値を書き続けない)。
            foreach (var n in TopNotices()) {
                var col = n.ButtonColumn;
                var set = col.style.minWidth;
                if (set.keyword != StyleKeyword.Undefined || Mathf.Abs(set.value.value - max) > 0.5f) {
                    col.style.minWidth = max;
                }
            }
        }

        // ボタンの文字が入る幅(左右の余白と枠を含む。端数は切り上げる)。まだ配置されていない(書体が決まっていない)ときは 0。
        private static float NaturalButtonWidth(Button b) {
            if (b.panel == null || float.IsNaN(b.layout.width) || b.layout.width <= 0f) {
                return 0f;
            }
            var text = b.MeasureTextSize(b.text, 0f, VisualElement.MeasureMode.Undefined, 0f, VisualElement.MeasureMode.Undefined);
            var s = b.resolvedStyle;
            float w = text.x + s.paddingLeft + s.paddingRight + s.borderLeftWidth + s.borderRightWidth + s.marginLeft + s.marginRight;
            return float.IsNaN(w) ? 0f : Mathf.Ceil(w);
        }

        // 帯が上部で並べられているか(帯の外側の欄ごと隠れていれば、測った幅は古い)。
        private bool ShownInTop(NoticeView n) {
            for (VisualElement e = n; e != null && e != _topSection; e = e.parent) {
                if (e.style.display == DisplayStyle.None) {
                    return false;
                }
            }
            return true;
        }

        private IEnumerable<NoticeView> TopNotices() {
            yield return _nSaveFailed;
            yield return _nLoadFailed;
            yield return _nMaskUndoTooOld;
            yield return _nUnbound;
            yield return _nSourceLocked;
            yield return _nReadWrite;
            yield return _nMaterialColor;
            yield return _nShadowColor;
            yield return _aiAlerts.RestartNotice;
            yield return _aiAlerts.BurstNotice;
            yield return _nTranslation;
            yield return _nLargeSource;
            yield return _nPngGamma;
            yield return _aiSetup.Notice;
            yield return _nUpdate;
        }

        // 上部の大きさが変わった: 閉じられるお知らせをまとめるかの判断に使う高さを測り直し、変わっていたら判断し直す。
        private void OnTopSectionGeometryChanged() {
            if (!_shellBuilt) {
                return;
            }
            float header = _toolbar != null && !float.IsNaN(_toolbar.layout.height) ? _toolbar.layout.height : 0f;
            float top = _topSection.layout.height;
            if (float.IsNaN(top)) {
                return;
            }
            // 上部の高さ(ツールバーを含む)と、その中で閉じられるお知らせ(まとめた行を含む)が使っている高さを対で測る。
            float notices = 0f;
            if (_closableRow.style.display != DisplayStyle.None) {
                notices += _closableRow.layout.height + _closableRow.resolvedStyle.marginTop + _closableRow.resolvedStyle.marginBottom;
            }
            if (!_closableList.ClassListContains("iroca-notices__list--measure")) {
                notices += _closableList.layout.height;
            }
            float measured = _stacked ? 0f : header + top;
            bool changed = Mathf.Abs(measured - _topMeasuredH) > 0.5f || Mathf.Abs(notices - _sideBySideClosableNoticesH) > 0.5f;
            _topMeasuredH = measured;
            _sideBySideClosableNoticesH = notices;
            if (changed) {
                RefreshTopSection();
            }
            AlignNoticeButtonColumns();
        }

        /// <summary>
        /// オブジェクトの欄のツールチップ: 1 行目に開いている物のパス、続けて欄の説明。文字列を作り直すのは、パス(名前を変えた・動かした
        /// ときも替わる)か説明(言語)が変わったときだけ。
        /// </summary>
        internal sealed class PathTooltip {
            private string _path, _description, _text;

            public string Text(Object target, string description) {
                string path = target != null ? AssetDatabase.GetAssetPath(target) : null;
                if (_text == null || _path != path || _description != description) {
                    _path = path;
                    _description = description;
                    _text = string.IsNullOrEmpty(path) ? description : path + "\n" + description;
                }
                return _text;
            }
        }

        private static void SetText(TextElement e, string text) {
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
