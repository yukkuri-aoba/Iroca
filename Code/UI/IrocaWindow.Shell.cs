// Copyright 2026 yukkuri__aoba https://github.com/yukkuri-aoba/Iroca
// Licensed under PolyForm Shield License 1.0.0 https://polyformproject.org/licenses/shield/1.0.0
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Iroca {
    // 窓の殻(UI Toolkit。docs/ui-toolkit-migration.md の段 1)。
    //
    // 窓全体の並び(ツールバー・テクスチャ欄・設定列とプレビューの列・書き出し欄・ジョブの帯)を UI Toolkit の要素の木で組み、
    // 中の欄は今の描画関数(IMGUI)を呼ぶ IMGUIContainer のまま入れる。各欄の高さは中身から UI Toolkit が測り、中ほどの領域は
    // 残りいっぱいを取るので、以前の「窓の高さ − 枠の見積もり − 書き出し欄の見積もり」の手計算と、前の描画の実測を使う
    // 追い再描画(上部の高さ・ジョブの帯の高さ・書き出し欄の下端の補正)は要らない。
    //
    // 木は CreateGUI で作り直される(再読み込みのたび)。状態は窓のフィールドに持ち、木には持たせない。テストは
    // CreateInstance で窓を作り CreateGUI を呼ばないので、殻が無いときも窓の内部の入口はそのまま動く(_shellBuilt を見る)。
    //
    // 更新のきっかけ: RequestRepaint などが進める UI の版(_uiStateVersion)を、エディタの更新(IrocaWindow.Repaint の
    // TickRepaintWatch)で見て、変わったら殻の形(縦並びか・ジョブの帯)を合わせ、欄を描き直す(RefreshShell)。
    public partial class IrocaWindow {
        [System.NonSerialized] private bool _shellBuilt;
        // 縦並び(狭い窓)にしているか。殻が並べている形(IsSideBySideLayout はこれを見る)。
        [System.NonSerialized] private bool _stacked;
        [System.NonSerialized] private VisualElement _body;
        [System.NonSerialized] private ScrollView _settingsScroll;
        [System.NonSerialized] private IMGUIContainer _headerGui, _topGui, _settingsGui, _previewGui, _exportGui, _jobGui;
        // 殻が最後に合わせた UI の版とジョブ中か。
        [System.NonSerialized] private int _shellVersion;
        [System.NonSerialized] private bool _shellBlocking;
        // 設定列の幅(横並びのとき。殻が当てた値)。
        [System.NonSerialized] private float _settingsColumnWidth;
        // 上部(ツールバー＋テクスチャ欄)の高さ。閉じられるお知らせをまとめるかの判断に使う。上部の欄の Repaint で、
        // 同じ描画で測ったお知らせの高さ(_sideBySideClosableNoticesH)と対で測る。
        [System.NonSerialized] private float _topMeasuredH;

        private void CreateGUI() {
            var root = rootVisualElement;
            root.Clear();
            root.style.flexDirection = FlexDirection.Column;

            // ツールバー。言語の切り替え・クレジットはジョブ中でも押せる(リセットは DrawHeader の中で無効にする)。
            _headerGui = new IMGUIContainer(DrawHeaderGUI) { name = "iroca-header" };
            _headerGui.style.flexShrink = 0f;
            root.Add(_headerGui);

            // 上部: テクスチャ欄と案内の列(横並びのとき。縦並びでは設定列の先頭に描く)。
            _topGui = new IMGUIContainer(DrawTopGUI) { name = "iroca-top" };
            _topGui.style.flexShrink = 0f;
            root.Add(_topGui);

            // 中ほど: 設定列とプレビューの列。残りいっぱいを取る(低い窓でも MiddleAreaMinHeight は残す)。
            _body = new VisualElement { name = "iroca-body" };
            _body.style.flexDirection = FlexDirection.Row;
            _body.style.flexGrow = 1f;
            _body.style.flexShrink = 1f;
            _body.style.flexBasis = 0f;
            _body.style.minHeight = IrocaUiConsts.Layout.MiddleAreaMinHeight;
            root.Add(_body);

            // 設定列。縦バーは常に出して、内容の量で列の中の幅を動かさない(出入りのたびに設定の行が左右にずれる)。
            // 横のスクロールはしない(行は列の幅に収める)。
            _settingsScroll = new ScrollView(ScrollViewMode.Vertical) { name = "iroca-settings" };
            _settingsScroll.verticalScrollerVisibility = ScrollerVisibility.AlwaysVisible;
            _settingsScroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            _settingsScroll.style.flexShrink = 0f;
            _settingsGui = new IMGUIContainer(DrawSettingsGUI) { name = "iroca-settings-gui" };
            _settingsScroll.Add(_settingsGui);
            _body.Add(_settingsScroll);

            // プレビューの列。大きさは列の contentRect から決める(DrawPreviewColumnGUI)。
            _previewGui = new IMGUIContainer(DrawPreviewColumnGUI) { name = "iroca-preview" };
            _previewGui.style.flexGrow = 1f;
            _previewGui.style.flexShrink = 1f;
            _previewGui.style.flexBasis = 0f;
            // スポイトの見本・ブラシのカーソルは、プレビューの欄から出たら消す(外での移動はほかの欄に届くので、出たことで知る)。
            _previewGui.RegisterCallback<MouseLeaveEvent>(_ => _previewView?.OnPointerLeftPreviewElement());
            _body.Add(_previewGui);

            // 書き出し欄。高さは中身なり。
            _exportGui = new IMGUIContainer(DrawExportGUI) { name = "iroca-export" };
            _exportGui.style.flexShrink = 0f;
            root.Add(_exportGui);

            // ジョブの帯(進捗バーとキャンセル)。下端に重ねる(下の欄を押し上げない。ジョブの始まりと終わりで欄が上下に跳ねない)。
            // 帯より後ろに足すので、重なった所の入力は帯が受ける。ほかの欄は描画の中で無効にする(DisabledScope)。
            _jobGui = new IMGUIContainer(DrawJobOverlayGUI) { name = "iroca-job" };
            _jobGui.style.position = Position.Absolute;
            _jobGui.style.left = 0f;
            _jobGui.style.right = 0f;
            _jobGui.style.bottom = 0f;
            _jobGui.style.paddingBottom = 2f;
            _jobGui.style.display = DisplayStyle.None;
            root.Add(_jobGui);

            root.RegisterCallback<GeometryChangedEvent>(OnShellGeometryChanged);
            _exportGui.RegisterCallback<GeometryChangedEvent>(OnShellGeometryChanged);

            _shellBuilt = true;
            _settingsColumnWidth = 0f;
            _stacked = position.width < IrocaUiConsts.Layout.SideBySideMinWidth;
            ApplyShellMode(force: true);
            RefreshShell();
        }

        private void OnShellGeometryChanged(GeometryChangedEvent e) {
            if (!_shellBuilt) {
                return;
            }
            RefreshShell();
            // 上部と中ほどで分ける高さ(閉じられるお知らせをまとめるかの判断に使う)。変わったら上部の欄で判断し直す。
            float h = rootVisualElement.layout.height - _exportGui.layout.height;
            if (!float.IsNaN(h) && Mathf.Abs(h - _topAndMiddleH) > 0.5f) {
                _topAndMiddleH = h;
                _topGui.MarkDirtyRepaint();
            }
        }

        /// <summary>
        /// 殻の形を今の状態に合わせる(前と同じなら触らない): 縦並びか横並びか(窓の幅)・ジョブの帯を出すか。
        /// UI の版が進んだとき・窓の大きさが変わったときに呼ぶ。
        /// </summary>
        private void RefreshShell() {
            if (!_shellBuilt) {
                return;
            }
            float w = rootVisualElement.layout.width;
            if (float.IsNaN(w) || w <= 1f) {
                w = position.width;
            }
            bool stacked = w < IrocaUiConsts.Layout.SideBySideMinWidth;
            if (stacked != _stacked) {
                _stacked = stacked;
                ApplyShellMode(force: false);
            }
            bool blocking = IsJobBlockingUI;
            var jobDisplay = blocking ? DisplayStyle.Flex : DisplayStyle.None;
            if (_jobGui.style.display != jobDisplay) {
                _jobGui.style.display = jobDisplay;
            }
            ApplySettingsColumnWidth();
            var bg = IrocaColors.WindowBackground;
            if (_jobGui.style.backgroundColor != bg) {
                _jobGui.style.backgroundColor = bg;
            }
        }

        private void ApplyShellMode(bool force) {
            var side = _stacked ? DisplayStyle.None : DisplayStyle.Flex;
            _topGui.style.display = side;
            _previewGui.style.display = side;
            if (_stacked) {
                // 縦並びは窓いっぱいの 1 列なので、縦バーはあふれたときだけ出す(以前の縦並びと同じ)。
                _settingsScroll.verticalScrollerVisibility = ScrollerVisibility.Auto;
                _settingsScroll.style.width = StyleKeyword.Auto;
                _settingsScroll.style.flexGrow = 1f;
            } else {
                _settingsScroll.verticalScrollerVisibility = ScrollerVisibility.AlwaysVisible;
                _settingsScroll.style.flexGrow = 0f;
                // 幅はプレビューの列が決める(DrawPreviewColumnGUI)。決まるまでは比率で分ける。
                if (force || _settingsColumnWidth <= 0f) {
                    _settingsColumnWidth = Mathf.Clamp(position.width * IrocaUiConsts.Layout.LeftColumnRatio,
                        IrocaUiConsts.Layout.LeftColumnMin, IrocaUiConsts.Layout.LeftColumnMax);
                }
                _settingsScroll.style.width = _settingsColumnWidth;
            }
            _settingsGui.MarkDirtyRepaint();
        }

        /// <summary>UI の版が進んだ・ジョブが始まった／終わったら、殻を合わせて欄を描き直す(TickRepaintWatch から呼ぶ)。</summary>
        private void PollShellVersion() {
            if (!_shellBuilt) {
                return;
            }
            ApplySettingsColumnWidth();
            bool blocking = IsJobBlockingUI;
            if (_shellVersion == _uiStateVersion && _shellBlocking == blocking) {
                return;
            }
            _shellVersion = _uiStateVersion;
            _shellBlocking = blocking;
            RefreshShell();
            _headerGui.MarkDirtyRepaint();
            _topGui.MarkDirtyRepaint();
            _settingsGui.MarkDirtyRepaint();
            _previewGui.MarkDirtyRepaint();
            _exportGui.MarkDirtyRepaint();
            _jobGui.MarkDirtyRepaint();
        }

        // ───────────── 欄(IMGUIContainer)の描画 ─────────────

        private void DrawHeaderGUI() {
            BeginShellGUI();
            // ヘッダーは無効の範囲の外に置く(言語切替・クレジットはジョブ中でも安全)。リセットは中で無効にする。
            DrawHeader(IsJobBlockingUI);
        }

        private void DrawTopGUI() {
            BeginShellGUI();
            EditorGUI.BeginDisabledGroup(IsJobBlockingUI);
            EditorGUI.BeginChangeCheck();
            DrawTextureField();
            if (EditorGUI.EndChangeCheck()) {
                Editing.NotifyChanged(EditChange.Content);
            }
            EditorGUI.EndDisabledGroup();
            if (Event.current.type == EventType.Repaint) {
                // 上部の高さ(ツールバーを含む)と、同じ描画でお知らせが使った高さを対で測る。お知らせをまとめるかの判断だけに使う
                // (並びは UI Toolkit が決めるので、ここで描き直しを頼むのは判断の入力が変わったときだけ)。
                float header = _headerGui != null && !float.IsNaN(_headerGui.layout.height) ? _headerGui.layout.height : 0f;
                float measured = header + GUILayoutUtility.GetLastRect().yMax;
                _sideBySideClosableNoticesH = _closableNoticesDrawnH;
                if (measured > 1f && Mathf.Abs(measured - _topMeasuredH) > 0.5f) {
                    _topMeasuredH = measured;
                    _topGui.MarkDirtyRepaint();
                }
            }
        }

        // 設定列。マスク UI(_maskView.Draw)は変更の検出の外で描く(DrawLeftColumnSettings のコメント参照)。
        private void DrawSettingsGUI() {
            BeginShellGUI();
            EditorGUI.BeginDisabledGroup(IsJobBlockingUI);
            float w = _settingsGui.contentRect.width;
            if (!float.IsNaN(w) && w > 1f) {
                _settingsContentWidth = w;
            }
            // 設定列の内容幅に合わせてラベル幅を縮め、行の右端（数値フィールド・ボタン）が切れないようにする。
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = SettingsLabelWidth(_settingsContentWidth);

            EditorGUI.BeginChangeCheck();
            // 縦並び(狭い窓)では、テクスチャ欄も設定列の先頭に入れる(上部の欄は隠している)。
            if (_stacked) {
                DrawTextureField();
            }
            DrawLeftColumnSettings();
            // 設定・ゾーンのカードで何かを変えた(値を書いたのは IMGUI。開閉なども含むが、作り直しと保存が 1 回増えるだけ)。
            if (EditorGUI.EndChangeCheck()) {
                Editing.NotifyChanged(EditChange.Content);
            }

            _maskView.Draw();
            _presetsView.Draw();

            // 縦並び(＝狭幅)ではプレビューを本体に描かない。設定列の下へ積まれると、
            // プレビューに割ける高さも幅も足りず検分に使えないため、別ウィンドウへ
            // 切り出す導線だけを置く。ウィンドウを広げれば従来どおり本体内に戻る。
            if (_stacked) {
                DrawPreviewDetachedSection(canReattach: false);
            }

            // パイプライン透明化（Debug View）の描画フック。Code/Debug/ asmdef がない or 未登録なら何も描画されない。
            // 設定列のスクロールの中に置き、書き出し欄と競合せず、スクロールで届くようにする。
            DebugWindowHooks.RaiseDrawFoldout(this);
            RecordSettingsContentEnd();

            EditorGUIUtility.labelWidth = prevLabelWidth;
            EditorGUI.EndDisabledGroup();
            RecordSettingsScrollRect();
        }

        // プレビューの列(横並びのとき)。列の大きさを PreviewView に渡して描く。
        private void DrawPreviewColumnGUI() {
            BeginShellGUI();
            var r = _previewGui.contentRect;
            if (float.IsNaN(r.width) || float.IsNaN(r.height) || r.width <= 1f || r.height <= 1f) {
                return;
            }
            if (Event.current.type == EventType.Layout) {
                FitSettingsColumnWidth();
            }
            EditorGUI.BeginDisabledGroup(IsJobBlockingUI);
            // 列の中だけを GUILayout で並べる(欄の高さは UI Toolkit が決めるので、中身の高さを殻に返さない)。
            GUILayout.BeginArea(new Rect(0f, 0f, r.width, r.height));
            // 横バーは描かない(GUIStyle.none)。この ScrollView は縦オーバーフロー専用で、横スクロールは内側のプレビューに任せる。
            // GUIStyle.none はレイアウト上の横スクロールを禁止はしないので、枠の幅は availableColumnWidth で固定する
            // (PreviewView 側 frameW のコメント参照)。
            rightScrollPos = EditorGUILayout.BeginScrollView(rightScrollPos,
                false, false, GUIStyle.none, GUI.skin.verticalScrollbar, GUI.skin.scrollView,
                GUILayout.ExpandHeight(true));
            // 別ウィンドウへ切り出している間は本体では描かない(同一 PreviewView の二重
            // レイアウトを避ける。理由は IrocaPreviewWindow のクラスコメント)。
            if (IrocaPreviewWindow.IsOpen) {
                DrawPreviewDetachedSection(canReattach: true);
            } else {
                _previewView.availableColumnHeight = r.height;
                _previewView.availableColumnWidth = r.width;
                _previewView.Draw();
            }
            EditorGUILayout.EndScrollView();
            GUILayout.EndArea();
            EditorGUI.EndDisabledGroup();
        }

        /// <summary>
        /// 設定列の幅を決める(プレビューの列の Layout のとき。GUI の書体を使うので描画の中で決め、当てるのは描画の後)。
        /// プレビューを本体に描くときは、正方形の画像がカラムの高さいっぱいに収まる幅をプレビューに渡し、残りを
        /// 設定列にする(下限・上限の範囲で)。比率だけで分けると、横に広い窓ではプレビューが幅で頭打ちになって
        /// 下が空き、縦に長い窓では左右が空いた(2026-11-18)。枠より上の UI の高さが測れるまで(最初の描画)は比率で分ける。
        /// プレビューの見出しが 1 行か 2 行か(幅で決まる)で枠より上の高さが変わるが、幅が広いほど 1 行になって
        /// さらに広い幅を求める向きにしか動かないので、行ったり来たりせずに落ち着く。
        /// </summary>
        private void FitSettingsColumnWidth() {
            float w = _body.layout.width;
            float h = _body.layout.height;
            if (float.IsNaN(w) || float.IsNaN(h) || w <= 1f) {
                return;
            }
            float left = Mathf.Clamp(w * IrocaUiConsts.Layout.LeftColumnRatio,
                IrocaUiConsts.Layout.LeftColumnMin, IrocaUiConsts.Layout.LeftColumnMax);
            if (!IrocaPreviewWindow.IsOpen && SourceTexture != null) {
                float wantRight = _previewView.ColumnWidthForSquareFit(h);
                if (wantRight > 0f) {
                    left = Mathf.Clamp(w - wantRight, IrocaUiConsts.Layout.LeftColumnMin, IrocaUiConsts.Layout.LeftColumnMax);
                }
            }
            // 等倍(100%)プレビューがバー無しで収まる幅(PreviewColumnReserve)を右カラムへ優先確保し、
            // 左カラムは下限(LeftColumnMin)までの範囲で譲る(Preview.MaxSize や比率を変えたときの保険)。
            left = Mathf.Max(IrocaUiConsts.Layout.LeftColumnMin, Mathf.Min(left, w - IrocaUiConsts.Layout.PreviewColumnReserve));
            // 列の幅は整数にする(端数で設定列の中身が横にあふれない)。
            left = Mathf.Floor(left);
            if (Mathf.Abs(left - _settingsColumnWidth) <= 0.5f) {
                return;
            }
            // 描画の途中で並びを変えない。当てるのは次のエディタの更新(ApplySettingsColumnWidth)。
            _settingsColumnWidth = left;
        }

        /// <summary>決めた設定列の幅を当てる(エディタの更新ごと・殻の大きさが変わったときに呼ぶ。同じなら触らない)。</summary>
        private void ApplySettingsColumnWidth() {
            if (!_shellBuilt || _stacked || _settingsColumnWidth <= 0f) {
                return;
            }
            var width = _settingsScroll.style.width;
            if (width.keyword == StyleKeyword.Undefined && Mathf.Abs(width.value.value - _settingsColumnWidth) <= 0.5f) {
                return;
            }
            _settingsScroll.style.width = _settingsColumnWidth;
        }

        private void DrawExportGUI() {
            BeginShellGUI();
            EditorGUI.BeginDisabledGroup(IsJobBlockingUI);
            _exportView.DrawExportSection();
            EditorGUI.EndDisabledGroup();
        }

        // ジョブの帯。無効の範囲の外で描くので、窓全体が無効でもキャンセルだけは押せる。
        private void DrawJobOverlayGUI() {
            BeginShellGUI();
            if (!IsJobBlockingUI) {
                return;
            }
            DrawJobOverlay();
        }
    }
}
