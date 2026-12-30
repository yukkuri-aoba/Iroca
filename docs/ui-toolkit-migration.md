# UI を UI Toolkit へ移す計画（0.4.0 の後）

いろかの UI（`Code/UI`）は IMGUI（`OnGUI`・`GUILayout`）で書いてある。これを UI Toolkit（UIElements。以下 UITK）へ
段階的に移す。**着手は 0.4.0 を出した後**（2026-11-18 ユーザー決定）。ここは、その時にすぐ始められるように、理由・
今の形・目標の形・進め方・確かめ方・決めておくことをまとめたもの。層と依存の決まりは `docs/architecture.md`、Unity の
バージョンの対応は `docs/unity-version-migration.md` が正。

調べた時点は 2026-11-18（`dev-0.4.0` の 6dfb5383）。着手するときは「7. 着手するときの手順」で数え直す。
下調べの試作と撮影の道具は dev_safe にある（`_spike/uitk_shell/`・`scripts/ui_capture/`）。

**進み具合（2026-12-11）**: 段 0（準備）・段 1（殻）・段 2（上部と書き出し欄）・段 3（小さいウィンドウとインスペクター）・段 4（ゾーンカード）・段 5a（加工設定）・段 5b（マスク欄と AI の帯）・段 5c（プリセットと設定列の IMGUI の欄の片付け）・段 6（プレビューの見出しの行）が済んだ。計画の段はすべて済んだ。段 0 の成果物は dev_safe の `docs/uitk_migration/`
（守る契約 `contracts.md`・数え直し `recount_2026-12-10.md`・手で確かめる操作 `manual_checks.md`・見た目の基準
`capture/stage0_base/`・入力スクリプトの結果 `input/`）と、入力スクリプト `scripts/ui_input_check/`。段 1 で済んだことと残したものは
5 章の表の後ろ。

## 1. なぜ移すか

- **Unity の推奨が UITK に変わっている。** Unity 6 では、エディタの標準のインスペクターも UITK が既定になった。
  VRChat の制作環境も、遠くないうちに Unity 6 が標準になる見込み（`docs/unity-version-migration.md`）。将来への投資として、
  なるべく望ましい形にしておく。
- **IMGUI に特有の回避策が多い**（数は「3. 今の形」）。同じフレームの Layout と Repaint で並ぶ要素を食い違わせない工夫、
  前のフレームで測った高さを次のフレームで使う仕組み、描画と対で保つ高さの見積もりなど。直すたびに見落としが出やすく、
  「書き出し欄が画面外へ押し出される」「スライダーをつまむと列がずれる」「設定列をスクロールするとプレビューが作り直される」
  などを何度も直してきた。UITK は要素を残しておく方式（保持モード）で、配置はフレックスボックスが決めるので、多くが
  そもそも要らなくなる。
- 見た目は利用者に分からない変更なので、0.4.0 の出荷を止めている課題とは並べない。0.4.0 の後、機能を足す前の土台として入れる。

## 2. 前提と制約

- **Unity 2022.3（VRChat の今の標準）と Unity 6 の両方で動かす。** 2022.3 に無い API（Unity 6 のランタイムのデータ
  バインディング、`[UxmlElement]`・`[UxmlAttribute]`）は使わない。Unity 6 で古いとされる API（`UxmlFactory`・`UxmlTraits`）も
  使わない。**独自の UXML 要素は作らず、要素の木は C# で組み、見た目は USS で書く**（UXML を使うなら組み込みの要素だけ）。
- 層の決まりは変えない。UITK を使うのは `Code/UI` だけ。Application 以下は今も IMGUI を知らず、UITK も知らない。
- 新しい操作要素にはツールチップを付ける決まりはそのまま（UITK では `tooltip` プロパティ）。
- 文言は `Localization` が正のまま。言語を切り替えたら、要素の文言を付け直す（木は作り直さない）。
- 守る契約（移行のたびに落ちないよう、先に固定する。「3.4」）: 保存名（`scripts/source_checks/serialized_field_names.json`）、
  テストが使う internal の入口、ソースを読む検査（`test_window_document_mirror`・`test_manual_tolerance_clears_cutoff`・
  `test_autotune_apply_single_source`・`test_no_pixel_sized_managed_arrays` の許可リスト）、`BenchSeams` の反射。

## 3. 今の形（2026-11-18 の棚卸し）

`Code/UI` は 40 ファイル・約 15,400 行（2026-12-10 の数え直しで 44 ファイル・17,029 行。40 は数え損ないで、11-18 の時点でも
43 ファイル。A〜G の数で ±20% を超えて変わったものは無い。詳しくは dev_safe の `docs/uitk_migration/recount_2026-12-10.md`）。
段 0 の時点で UITK の使用は 0。ウィンドウは `IrocaWindow`（partial 9 ファイル）・`IrocaPreviewWindow`・
`MaskBrushWindow`・`Debug/DebugWindow`、インスペクターは `IrocaRecipeEditor`・`IrocaRecolorEditor`、ほかに Preferences の
`SettingsProvider`（`UpdateNotice`）。

### 3.1 IMGUI に特有の回避策（grep と周辺の読みで数えた。±10% ほど）

| 種類 | 数 | 例 | UITK では |
|---|---|---|---|
| A. Layout と Repaint の食い違い対策（Layout のときに決める・次の Layout で行う・delayCall に回す・仮の矩形） | 約 45 | 上部の案内の出し分け、ゾーンの追加・削除・並べ替え、テクスチャの切り替え | ほぼ不要。「ドラッグ中は文面を据え置く」のような意図だけ残る |
| B. 前のフレームの実測を使う・追い再描画 | 14 | `_sideBySideTopHeight`・`_jobOverlayHeight`・`_chromeAboveViewportH`・ゾーンカードの矩形・プリセット欄の高さ | 多くが不要（flex・`GeometryChangedEvent`） |
| C. 高さ・幅の手計算（描画と対で保つ） | 約 25 | `ExportView.GetSectionHeight`・`NoticeBox.Height`・`SettingsLabelWidth`・`PreviewView.HeaderLayout` | ほぼ不要。ラベルの列の幅だけ USS で設計し直す |
| D. `GUI.changed` を戻す・ChangeCheck の範囲 | 12 | 折りたたみ・案内のボタン・スクロールバーで作り直しが走らないように | 不要（要素ごとの変更イベント） |
| E. ScrollView の癖 | 約 13 | 縦バーの幅を手で引く・横スクロールの禁止 | 不要。ただしプレビューのシェーダーの GUI クリップは残る |
| F. 再描画の管理 | 呼び出し約 108・仕組み約 10 | `RequestRepaint`・`TickRepaintWatch`・別ウィンドウの `DrawStamp`/`HostWatch` | 「4.3 更新のきっかけ」に置き換える |
| G. 入力 | `hotControl` 27・`Use` 16 ほか | ゾーンの並べ替え・プレビューのパン・ブラシ・スポイト | プレビュー内は IMGUIContainer に残す。並べ替えは PointerEvent で書き直す |

### 3.2 ファイルの分け方（移し方の見立て）

- 普通のフォーム（UITK で書き直す）: 上部の案内（`IrocaWindow.Layout`・`MaterialColor`・`NoticeBox`・`UpdateNotice`）、
  ゾーンカード（`IrocaWindow.ZoneList`、1,270 行。並べ替えのドラッグは書き直し）、加工設定、マスク欄（`MaskPaintView` の欄・
  `MaskSuggestSection`・`MeshPartSection`）、プリセット（`PresetsView`）、書き出し（`ExportView`）、別ウィンドウ `MaskBrushWindow`、
  インスペクター 2 つ。
- 自前で描いて入力を取る面（IMGUIContainer に残す）: プレビュー一式（`PreviewView`・`.Input`・`.Overlays`・
  `.SceneHighlight`・`.ContextMenu`・`PreviewRenderer`・`PreviewDiffDrawer`＋`PreviewDiff.shader`・`DetailPreviewView`・
  `UvDetailOverlay`）。シェーダーが IMGUI のクリップ（`_GUIClipTexture`）に依存し、`GUI.BeginClip`・`Handles`・`hotControl` が
  一体になっている。プレビューの見出しの行（比較・差分・ズーム）だけは UITK にしてもよい。
- UI でない（手を付けない）: `IrocaWindow.Recipe`・`.AutoTune`・`.SceneClick`・`.Document`・`.Autosave`、
  `MaskPaintView.Overlay`・`.Persistence`、`MaskSuggestController`、`MeshPartController`、`DetailTiles`、`RecipeImportWatcher`。

### 3.3 状態の持ち方

- 文書・編集の状態は `IrocaEditingDocument`（ScriptableObject。Undo の対象）と `EditingSession`。表示だけの状態（開閉・
  スクロール・待機中のスポイト・ズーム）はウィンドウと各ビューが持つ。**UITK でも状態は今の置き場のまま**にし、要素の木には
  持たせない（木は `CreateGUI` で作り直されるので、持たせると再読み込みで消える）。`viewDataKey`（要素の状態の自動保存）は
  使わない（保存名を固定している検査と二重になる）。
- 文書は `SerializedObject` から全項目を読めることを確かめた（2026-11-18、`session.zones.Array.data[i].*` と加工設定）。
  ただし、値を変えたときに別の値も直す項目がある（許容範囲を手で動かしたら照合の上限を外す `ColorZone.SetToleranceManually`。
  検査あり）。**`Bind` で直接書かせず、今の書き込みの入口（`UndoHelper`・`EditingSession` の関数）を通す。**

### 3.4 テスト・自動化との接点

- EditMode テストは `CreateInstance<IrocaWindow>()` でウィンドウを作り、internal を直接呼ぶ。**`OnGUI` を呼ぶテストは無い**
  （確認済み）。`CreateGUI` も `CreateInstance` では呼ばれないので、UI の作り直しはテストにほぼ響かない。響くのは internal の
  入口: `_win.Preview`・`_maskView`（ストローク・`ApplyRegion`・`ClearMaskAt`）・`_exportView`・`_presetsView.LoadPreset`・
  `ClearModesOnEscape`・`BeginZoneDrag`/`IsDraggingZone`・`RequestNewZoneFromSample`・`DrawStamp`。
- 自動化・MCP は `IEditingWindows` 経由で UI の型を知らない（`IrocaWindow.Recipe` の `AutomationWindows`）。ウィンドウの
  `OnEnable`/`OnDisable` での登録（`EditingSessionRegistry`）は残す。
- Debug の asmdef は `DebugWindowHooks.OnDrawFoldout` で本体の設定列へ IMGUI で描く。本体側に IMGUIContainer を 1 つ置いて
  そこから呼べば足りる。

## 4. 目標の形

### 4.1 窓の殻

2026-12-28 に並びを作り直した（ユーザーが試作で決めた形。4.5）。下の図は移行を始めたときの形で、違うのは次のところ。
ツールバーは無くなり、上の帯（`IrocaWindow.Head`。ロゴ・テクスチャ欄・マニュアル・「…」メニュー）になった。プレビュー列は、見出し
（`PreviewHeader`）・画像・画像の下の見出し「仕上がりから選ぶ」（`CandidateStrip`）の順。高さが足りる縦並びでは、設定の上に画像を出す。
「広げる」（`IrocaWindow.FullView`）の間は、画像がウィンドウいっぱいになり、左に設定の板、右（狭ければ下）に見比べの道具が浮かぶ。

```
IrocaWindow.CreateGUI()
├ Toolbar（言語・リセット・マニュアル・クレジット）
├ 上部: テクスチャ欄・案内の列（HelpBox＋ボタン。出し分けは style.display）
├ 本体（.side-by-side / .stacked を窓の幅で切り替える。境は今の 600）
│ ├ 設定列: ScrollView（縦バーは常に表示して幅を動かさない）
│ │   ゾーンカードの列・加工設定・マスク欄・プリセット・Debug の IMGUIContainer
│ └ プレビュー列: IMGUIContainer（flex-grow: 1。枠の大きさは contentRect から）
├ 書き出し欄（下端。高さは中身なり）
└ ジョブの帯（position: absolute で下端に重ねる。ほかは SetEnabled(false)、帯だけ有効）
```

左右の幅は、今の「正方形のプレビューがカラムの高さいっぱいに収まる幅を右へ、残りを左へ（320〜450）」を、本体の
`GeometryChangedEvent` で決める。これで今の `availableContentH`・`WindowChromeMargin`・`GetSectionHeight`・`horizH`・
`_sideBySideTopHeight`・`_jobOverlayHeight`・`_settingsContentWidth`・`JobOverlayReserve` が要らなくなる。

### 4.2 欄の作り

- 欄ごとに `VisualElement` を組む C# のクラス（`TextureSection`・`ZoneListSection`／`ZoneCard`・`ProcessingSection`・
  `MaskSection`・`PresetsSection`・`ExportSection`）。独自の UXML 要素にはしない。
- 欄は「状態を読んで要素を合わせる」`Refresh()` を持つ（今の「毎フレーム状態を読む」をそのまま、要素へ写す形にする。
  MVVM にはしない）。値を書くのは要素の変更イベントから、今の書き込みの入口を呼ぶ。
  - `Refresh()` は値を `SetValueWithoutNotify` で写す（`value =` で写すと変更のコールバックが走り、写しただけで書き込みの入口が
    呼ばれる）。前と同じ値・文言・ツールチップなら触らない（触るたびに描き直しと配置の計算が走る）。
  - 書くのは `RegisterValueChangedCallback` から今の書き込みの入口（`RequestRepaint` などを含む）へ。`Bind`（SerializedObject への
    結び付け）は使わない（状態はウィンドウのフィールドと `EditingSession` にあり、Undo の入口も別にある）。
  - 標準の部品（`HelpBox`・`Foldout`・`ObjectField`・`Slider`・`Toggle` ほか）を使い、動き（入力・フォーカス・ドラッグ）は標準のままにする。
    見た目も標準のままにする（2026-12-29 のユーザーの決定。12-28 に入れた独自の配色と部品は、薄紫の差し色が既製品のように見えるのでやめた）。
    例外はゾーンのオン・オフだけで、`IrocaParts.AsSwitch` でスイッチの形にする（色は Unity の変数から。同じ日のユーザーの決定）。
    ゾーンごと切る操作だと一目で分かるようにするためなので、ほかの設定には広げない。
  - 並びは 0.4.0 までの形に寄せる（2026-12-30 のユーザーの決定）: ①〜④ の見出し（`IrocaParts.Heading`）、名前と欄を 1 行ずつ、毎回は触らない欄
    （加工設定・マスク・プリセット）は枠を付けず太字の折りたたみ（`IrocaParts.DressSection`）。
  - ボタンの数をむやみに増やさない（同じ日のユーザーの指示）。オン・オフで足りるものは、同じボタンをもう一度押して戻す。元へ戻すためだけのボタンを
    足さない（プレビューの見せ方に「結果」のボタンは無く、どれもオフのときが結果）。
    いろかのウィンドウ（本体・プレビュー・マスク編集）では、並びをそろえるために余白と高さだけを `iroca-theme.uss` で決める。
    インスペクターは Unity の欄に並ぶので、余白も標準のまま。`TwoPaneSplitView` は使わない（設定列の幅は殻が決める）。
  - UI Toolkit の操作要素（スライダー・数値欄のドラッグ・並べ替えなど）は、ドラッグ中に IMGUI の `GUIUtility.hotControl` を立てず、
    パネルのポインタを捕捉する。「マウスを押したまま（ドラッグ中）か」は `hotControl` で見ず、ウィンドウの `PointerHeld`（`hotControl` と
    パネルの捕捉の両方を見る）で見る（スライダーを UI Toolkit にした後、ドラッグ中のプレビューが追従しなくなった。2026-12-11）。
  - IMGUI の欄を移すときに確かめること（IMGUI が暗黙に与えていた動き。2026-12-11 の点検。スクリプトは dev_safe の `scripts/ui_input_check`）:
    - ドラッグ中か: `hotControl` を見ている所は `PointerHeld` に替える（プレビューの追従・重い読み直しの待ち・カードの「使用中」）。
    - 押している途中を「使用中」に数える所（畳む・作り直す判断）にも `PointerHeld` を入れる（`ZoneFieldsInUse`）。
    - ドラッグ 1 回で Undo 1 回（`slider_rounding`・`zone_slider`・`picker_drag_undo`）。
    - 文字の欄の Esc は打ちかけの取り消し（UI Toolkit の TextField も打つ前の値へ戻して書く。`field_escape`）。モードの解除は
      文字の欄にフォーカスが無いときだけ（`ClearModesOnEscape`）。
    - フォーカス: UI Toolkit のボタン・トグルは押すとフォーカスが残り、Enter・Space で押せて、Tab で止まる（IMGUI のボタンは
      取らなかった）。標準の動きとしてそのまま使う（`button_focus`）。プレビューを押すと文字の欄のフォーカスは外れる
      （`preview_click_blurs`）。
    - 設定列のホイールは欄の上でも列をスクロールする（`wheel_over_slider`）。
- 見た目は USS（`Code/UI/Uss/*.uss`）。標準の部品の色・枠・印の絵は書かない。いろかだけの部品の色は、
  Unity の変数（`--unity-colors-*`）から取った `iroca-theme.uss` の変数（`--iroca-*`）を使う。ダークとライトは Unity が切り替えるので、2 組を持たない。
  変数は、名前を書き間違えても、その版に無くても、黙って透明になる（`--unity-colors-button-border-accent` は 2022.3 にも Unity 6 にも無く、キーボードの枠が見えなかった）。
  使う前に `resolvedStyle` で値を確かめる（使っている分は EditMode の `ThemeTests` が見る）。IMGUI で描く所（画像の後ろ・線・札）は `IrocaColors` に同じ値を持つ。
  - 読み込みは `IrocaStyles.AddWindowSheet`（インスペクターと共通）と `AddThemeSheet`（ウィンドウだけ）。パッケージの場所は `PackageInfo.FindForAssembly` で引く（Embedded・VPM のどちらでも
    `Packages/com.yukkuri-aoba.iroca/...`）。見つからなければ Console に 1 回だけ知らせ、既定の見た目で動く。
  - 書き方:
    - クラス名は BEM で接頭辞 `iroca-`（`iroca-export__row`・`iroca-window__job--shown`）。`name` は探すためだけに使い、
      USS のセレクタには使わない。
    - セレクタは短く（クラス 1 つか 2 つ）、子孫より子（`>`）。型名・要素名（`Button`・`.unity-button`）は、部品の余白をそろえる
      `iroca-theme.uss` にだけ書く（Unity のバージョンで中の作りが変わると外れるので、1 か所に集め、2022.3 と Unity 6 の両方で見る）。
    - 子の多い要素に `:hover` を付けない（ホバーのたびに子のスタイルを全部解き直す）。
    - 固定の見た目（余白・並び・色）は USS のクラスに、実行時に決まる値（設定列の幅など）だけ C# のインラインに書く。
    - 間は 4・8・12 のどれか。高さは、ボタンと欄が 22、設定の行が 20（標準のスライダーと同じ）、下の帯のボタンが 32。枠線は幅に入るので、枠のある箱の
      中の余白は 11（枠 1＋11 で 12）。
    - 太字（`-unity-font-style: bold`）の規則を足したら、USS の末尾の「太字の要素は主のフォントを分ける」規則にもそのクラスを足し、
      クラスは C# の `AddBoldClass` で付ける（2022.3 の不具合 UUM-74353 で、日本語の字の太さが先に出した方へ寄る。8 章。足し忘れは
      `scripts/source_checks/test_bold_class_fonts.py` が落とす）。C# のインラインで太字にしない。
    - フォントは `IrocaStyles.AddWindowSheet` が根に付ける（`Code/UI/IrocaFonts.cs`。2026-12-17）。Windows だけ日本語の字を Meiryo UI
      （無ければ Yu Gothic UI の Regular）に替える。Unity の既定は Yu Gothic UI の Semilight で、並ぶ英数字より細く見えるため。
      英数字は Inter のまま。Mac（Hiragino Sans W3）と Linux（Noto Sans CJK JP）は Unity の既定のまま（実機では見ていない）。
      `AddBoldClass` は太字のフォントを付けて、スタイルの太字は外す（両方を重ねると Unity がさらに人工的に太らせ、漢字がつぶれる）。
      見出しの太さは、ユーザーが 5 案の画から「Meiryo UI Bold の本来の太さ」を選んだ。

### 4.3 更新のきっかけ（いちばんの分かれ目）

今の `RequestRepaint()`（約 108 か所から呼ばれる）は「表示に効く状態が変わった」という合図でもある（`BumpUiState` でバージョンを
進める）。**これを「UI の版が進んだ」合図として残し、殻がその版を見て、欄の `Refresh()` と IMGUIContainer の
`MarkDirtyRepaint()` を呼ぶ。** 版を進めるのは、今の呼び出しに加えて `EditingSession.Changed`・`Undo.undoRedoPerformed`・
言語の切り替え。別ウィンドウ（`IrocaPreviewWindow`・`MaskBrushWindow`）も同じ版を見る（今の `DrawStamp`/`HostWatch` と同じ発想）。
背景の処理の進み（自動調整・書き出し・AI の準備）は、今どおり値が変わったときだけ合図する。

この形なら、呼び出し側を書き換えずに段ごとに移せる。`Refresh()` が重くならないよう、欄の中で「前と同じなら触らない」を守る。

### 4.4 残すもの

- プレビュー一式は IMGUIContainer の中で今のまま動かす。外から渡すのはカラムの寸法（今の `availableColumnWidth/Height` を
  `contentRect` から）だけ。入力（パン・ブラシ・スポイト・右クリック・Ctrl+スクロール）もそのまま。
- Esc の全体フック（`EditorApplication.globalEventHandler` の反射）と、色の選択ウィンドウの持ち主の判定（`ColorPicker` の反射）は残る。
  ゾーンの色を UITK の `ColorField` に替えると、後者は形が変わる（4 段で確かめる）。

### 4.5 動きと、浮かぶ部品（2026-12-28）

（並びの線のそろえ方は `iroca-theme.uss` の頭の「並びの決まり」が正。崩れは `dev_safe/scripts/ui_window_check/c6.cs` で見つかる。）

- 高さ・位置の動きは `IrocaMotion.cs`（`IrocaTween`・`RevealBox`・`FoldMotion`・`FloatFade`・`SegmentedBar`）を通す。USS の `transition` は、
  押した・乗せたときの色だけ。続けて押されても今の位置から動かし、終わりの状態は動きを飛ばしても同じになるようにする。
- **入力も描き直しも無いと、エディタは次の更新まで約 100ms 眠る**（前面でも、Interaction Mode が No Throttling でも）。マウスを止めていると、
  動きは 1 秒に 10 コマになり、裏の計算の結果に気づくのも段ごとに最大 0.1 秒遅れる（2026-12-29）。動きの間と押した直後は、
  `UiAwake.Keep`（`IrocaMotion.cs`）で描き直し続けて眠らせない。`IrocaTween` を通せば、自分で呼ばなくてよい。計算や AI の結果を待つ所は、
  描き直し続けずに、結果が届いた所で `EditorWake`（`Code/Infra`）を呼んで起こす（`docs/architecture.md` の部品の表）。
- 眠りは、更新を自分で回す台本や EditMode のテストでは見えない。動きを足したら `dev_safe/scripts/ui_window_check/awake.py` で確かめる。
- 位置を動かす時計に `schedule` を使わない。起きている間でも約 10ms ごとなので、60Hz の画面では 1 コマに進む量が行き来する。`IrocaTween` は
  `EditorApplication.update` で 4ms ごとに進める。高さを変えると、Unity は 1 回につき 2 回描く。
- 高さの開け閉めは `IrocaTween.Even`（ほぼ同じ速さ）で進め、切り抜く箱の高さだけを変える。中身の高さを変えると、開き切るまで行がつぶれて
  見える。箱の端を横切る行は `RowFade` で薄くする。
- 動いている間は、重い計算を始めない・結果を画面に当てない（`PreviewPipeline` を待たせる）。1 コマでも止まると、動きが飛んで見える。
- 浮かぶ部品は、出し入れのたびに作らず、消しもしない。画面の外に置いて「しまってある」印（`IrocaParts.Away`）を付ける。作り直しと
  `display` の切り替えは、出す瞬間に全部の配置を解き直すので引っかかる。しまってある間はキーボードのフォーカスも入らないようにする。
- 「広げる」の設定の板は、ゾーンのカードの本文をそのまま移して使う（`ZoneCard.LendBody`）。同じ欄を 2 組作らない。
- 画像は枠の中に矩形で置く（`PreviewView.Place`）。空きより小さければ真ん中、大きければ端が余白より内側へ来ない。画像を枠の外へ
  出してしまえる道を作らない。IMGUI のスクロールビューは使わない。
- 「仕上がりから選ぶ」は概要段と同じ小さい画像（長い辺 384）と同じ選択のキャッシュで塗る（`PreviewPipeline.Candidates`）。開いている間だけ計算し、
  選ぶと変更先の色に入る（Undo 1 回）。

## 5. 進め方

各段は単独で出荷できる形で終える（途中の段でもウィンドウは全部動く）。段ごとに「6. 確かめ方」を通してからコミットする。
段の順は、効果が大きく独立している所から。

| 段 | 中身 | 消えるもの | 主なファイル |
|---|---|---|---|
| 0 | **準備（製品のコードは変えない）**: 守る契約の一覧を固め（2 章の末尾）、撮影の道具で基準を撮る（6 章）。手動で確かめる操作の一覧を作る | — | dev_safe |
| 1 | **殻**: 4.1 の木を作り、中の欄は今の描画関数を呼ぶ IMGUIContainer のまま入れる。4.3 の更新のきっかけを入れる。ジョブの帯を absolute に | B1・B2・B14、C のウィンドウ全体の配置、E の設定列の幅、`WindowChromeMargin`・`GetSectionHeight`（書き出し欄は中身なりの高さの IMGUIContainer になる） | `IrocaWindow.Layout`・`.Repaint`・`ExportView` |
| 2 | **上部と書き出し欄**: 案内（`NoticeBox` の置き換え）・テクスチャ欄・書き出し欄を UITK に | A-1 の上部の案内・`NoticeBox.Height`・D の案内のボタン | `IrocaWindow.Layout`・`.MaterialColor`・`NoticeBox`・`ExportView`・`UpdateNotice`・`MaskSuggestSection` の帯 |
| 3 | **小さいウィンドウとインスペクター**: `MaskBrushWindow`・`IrocaRecipeEditor`・`IrocaRecolorEditor`（`CreateInspectorGUI`） | 別ウィンドウの `HostWatch` の一部・`ExitGUI` | 3 ファイル |
| 4 | **ゾーンカード**: カードを `VisualElement` に。並べ替えは PointerEvent と PointerCapture で書き直す。色は `ColorField`（持ち主の判定の反射が要るかを確かめる） | A-3 の遅延の仕組み・B7・B8（実高の記録）・D・G の並べ替え | `IrocaWindow.ZoneList`（検査 2 つが読むので、検査も同じコミットで直す） |
| 5 | **残りの欄**: 加工設定・マスク欄・プリセット | B10・C の残り・`UndoHelper`（UITK 側では要素のイベントで `Undo.RecordObject`） | `IrocaWindow.Layout`・`MaskPaintView`・`MeshPartSection`・`PresetsView` |
| 6 | **プレビューの見出しの行（任意）**: 比較・差分・元を表示・ズームを UITK に。1 行か 2 行かは flex-wrap に任せる | `PreviewView.HeaderLayout` の手計算・`_chromeAboveViewportH` | `PreviewView` |

**段 1 で済んだこと（2026-12-10）**: 殻は `IrocaWindow.Shell.cs`（`CreateGUI`）。`OnGUI` は無くなり、ツールバー・テクスチャ欄・
設定列（UITK の `ScrollView` の中）・プレビューの列・書き出し欄・ジョブの帯（absolute）がそれぞれ IMGUIContainer。消えたもの:
B1（`_sideBySideTopHeight` と追い再描画）・B2（`_jobOverlayHeight`・`JobOverlayReserve`）・B14（初回の見積もり）・ウィンドウ全体の高さの
手計算（`availableContentH`・`horizH`・`_bottomFitAdjust` と `FitExportToWindowBottom`）・`WindowChromeMargin`・
`ExportView.GetSectionHeight`（と `TextureExportOptionsHeight`・`RegisterDetailsHeight`・`HelpBoxHeight`）・設定列の幅の手計算
（縦バーの幅を引く）・`scrollPos`/`leftScrollPos`。`IrocaPreviewWindow` もウィンドウいっぱいの IMGUIContainer にした（高さは
contentRect から）。更新のきっかけ（4.3）は `TickRepaintWatch` から呼ぶ `PollShellVersion`。
残したもの（段 2 以降で扱う）: ツールバーは UITK の `Toolbar` にせず IMGUIContainer のまま（言語の選択肢の出し分けごと段 2 で）。
`_settingsContentWidth` はゾーンカードと `SettingsLabelWidth` が使うので残し、値は欄の幅（UITK が決める）を入れる。
閉じられるお知らせをまとめる判断は、上部の高さ（`_topMeasuredH`）とお知らせの高さを同じ描画で測る形で残る（段 2 の案内の
置き換えで消える）。左右の幅の分け方（正方形のプレビューが収まる幅）は、GUI の書体を使うのでプレビューの欄の Layout で決め、
当てるのはエディタの更新だった（2026-12-24 に、UI Toolkit の配置の合図の中で決めてその場で当てる `FitSettingsColumnWidth` に替えた。ウィンドウの幅を変えている間、
列が 1 フレーム遅れて付いてきたため。書体の余白だけは描画の中で読んで覚えておく）。`MaskBrushWindow` は段 3 まで IMGUI の `OnGUI` のままだった（段 3 で UI Toolkit にした）。
見た目の違い: 以前の IMGUI は列の最小幅の和がウィンドウより広いと固定幅の設定列も縮めていた（728 のウィンドウで約 300pt）。殻では設定列が
本来の 320pt で出る。設定列の縦バーは UITK の標準のもの。書き出し欄はウィンドウの下端にそろう。
ホバー: 欄に分けた後は、プレビューの外での移動がプレビューの欄に届かないので、スポイトの見本・ブラシのカーソルを消すきっかけを
欄の `MouseLeaveEvent` にした（`PreviewView.OnPointerLeftPreviewElement`。本体の殻と別ウィンドウのプレビューの両方）。

**段 2 で済んだこと（2026-12-10）**: ツールバー（`IrocaWindow.Toolbar`。標準の `Toolbar`・`ToolbarToggle`・`ToolbarButton`、狭いウィンドウでは
言語を `ToolbarMenu` 1 つに）・上部（`IrocaWindow.TopSection`。テクスチャ欄・テクスチャを開く前の案内・上部の帯）・書き出し欄
（`ExportView.Section`。`Foldout`・`HelpBox`）を UITK にした。帯は `NoticeView`（標準の `HelpBox` の右にボタンの列）。見た目は
`Code/UI/Uss/iroca-window.uss`（読み込みは `IrocaStyles`）で、段 1 の殻のインラインの固定の値もクラスへ移した。消えたもの:
`DrawHeader` と言語のボタンの幅の手計算・`DrawTextureField`・`DrawTextureNotice`・`DrawClosableNotices`・`NoticeBox.Height`／
`TextLines`／`HelpBoxHeight`／`ButtonLineHeight`・`UpdateNotice.BannerHeight`／`DrawBanner`・`MaskSuggestSection.SetupBannerHeight`・
`ExportView.DrawExportSection` と NDMF の案内を短くするかの行数の見積もり（縦並びのウィンドウで短くする）・`MiddleAreaMinHeight`（USS の
min-height）。閉じられるお知らせをまとめるかは、全部出したときの高さを、隠している間も場所を取らずに並べて測る形にした。
残したもの: AI の準備の帯と AI の知らせ（`MaskSuggestSection.DrawSetupBanner`／`DrawSetupAlerts`）は段 5 まで上部の中の
IMGUIContainer。ジョブの帯は IMGUIContainer のまま。書き出しに失敗したときのウィンドウの通知は、先頭の「Error:」を外した。
テクスチャを開く前は、ウィンドウが何をするかの一文と手順の枠を上に出す（以前は手順だけの HelpBox）。無効のボタンには、なぜ使えないか・
どうすれば使えるかをツールチップで出す（2022.3 で無効の要素にもツールチップが出ることを確かめた）。

**段 3 で済んだこと（2026-12-10）**: マスク編集のウィンドウ（`MaskBrushWindow`）の中身を UI Toolkit の `MaskBrushPalette` にした（`OnGUI` は
無くなった）。状態は今どおり本体の `MaskPaintView` にあり、要素のコールバックから `MaskPaintView` の書き込みの入口
（`SelectMaskTarget`・`SelectIncludeLayer`・`ToggleBrushTool`・`SetBrushSize`・`ClearActiveMaskWithUndo`）を呼び、その場で写し直す。
写すきっかけは、ウィンドウの `OnInspectorUpdate` での本体の UI の版の監視（`HostWatch.Poll`）と一定の間隔（0.25 秒。AI の推論・モデルの
取得の進みは版を進めないため）。インスペクター 2 つ（`IrocaRecipeEditor`・`IrocaRecolorEditor`）は `CreateInspectorGUI` にした
（写すのは 0.25 秒ごとの `schedule` と `TrackSerializedObjectValue`）。見た目は同じ `iroca-window.uss`（`iroca-brush`・
`iroca-inspector` の節）。
消えたもの: `MaskPaintView.DrawBrushPalette`・`DrawLayerKindSelector`・`DrawMaskTargetSelector` と選択肢の `GUIContent[]` のキャッシュ、
`MaskSuggestSection.DrawToolControls`・`DrawTargetAndWarnings`・`DrawModelRecheck`・`DrawRestartButton` と、Layout のときに推論の
状態を決めて覚える仕組み（`s_drawnPhase`）、マスク編集のウィンドウの `MayChangeState` でのバージョンの進め方（書き込みの入口が `RequestRepaint`
する）、`HostWatch.BeginGUI`・`DrawMissingHostNotice` の使用（マスク編集のウィンドウの分。写した後は `HostWatch.Copied` で記録する。
`IrocaPreviewWindow` は IMGUI なので残る）、`GUIUtility.ExitGUI`（まとめた後は Unity がインスペクターを組み直し、消えた部品への写しは
先頭で打ち切る）、範囲の数え直しの「Layout のときだけ」という条件（`ForgetScopesOnLayout` → `ForgetStaleScopes`）、`RecipeOutputNotice.Draw`
（UI Toolkit の `NoticeView` を返す `Build`/`Refresh` に）。
計画と違えた判断: インスペクターの `SerializedObject` の欄（レシピの元テクスチャ・「Iroca Recolor」のレシピの一覧）は `PropertyField`
をインスペクターが結び付ける形にした（4.2 の「`Bind` を使わない」の例外）。4.2 の理由（状態がウィンドウと `EditingSession` にあり、値を変えると
別の値も直す書き込みの入口がある）はインスペクターに当たらず、以前の IMGUI も同じ `SerializedObject` を書き込みの入口にしていた。
Undo・プレハブの上書きの表示は Unity に任せる。複数選択は以前どおり対応しない（`CanEditMultipleObjects` を付けていない）。
影の色を合わせるチェックは以前どおり `Undo.RecordObject` の入口。
見た目の違い: マスク編集のウィンドウの色付きのボタン（除外・含める・塗る・消す・粒度）は、`GUI.backgroundColor` の掛け算でなく USS の半透明の
色（赤・緑・青）で、以前より少し明るい。ウィンドウの横のスクロールバーが出なくなった。「含める」を押せないとき（共通マスク）は理由を
ツールチップに出す。テクスチャを開いていない・ジョブ中は案内を出す（ジョブ中の案内は新しい）。レシピのインスペクターの「確かめた」は
本文の下の全幅のボタン（`NoticeView` の縦並び）、「いろかで開く」を押せないときは理由をツールチップに出す。
残したもの: 本体のマスク欄（`MaskPaintView.Draw`）・AI の準備の帯（`MaskSuggestSection.DrawSetupBanner` ほか）は段 5。

**段 4 で済んだこと（2026-12-10）**: 設定列の先頭のゾーンの列を UI Toolkit の `ZoneListSection`（見出しの `Foldout`・カードの列・
「スポイトで別の色を追加」の行）と `ZoneCard`（ゾーン 1 つ分。見出しの行・色の 2 行・自動調整・3 つのスライダー・「詳細設定」の
`Foldout` の中の全項目）にした。加工設定から下は IMGUIContainer のまま、その下に並ぶ。カードはゾーンの id ごとに 1 つで、
並べ替え・Undo でも作り直さず並びだけを合わせる（`ListView` は行の要素を使い回すので、外から並びが変わると、入力中の名前の欄が
別のゾーンを写した。試作と比べた結果は dev_safe の `docs/uitk_migration/stage4_design.md`）。並べ替えは ☰ の `PointerManipulator`
（`CapturePointer`、奪われたら `PointerCaptureOutEvent` で並べ替えずにやめる）。値は `SetValueWithoutNotify` で写し、書くのは要素の
コールバックからウィンドウの入口（`IrocaWindow.ZoneList` の `WriteZone`・`SetZoneTolerance`・`SetZoneSampleFromField`・
`SetZoneTargetFromField`・`RemoveZoneFromCard`・`AddEmptyZoneFromCard`・`EndZoneDrag` ほか）。入口は書く前に `Undo.RecordObject`
し、`NotifyChanged` と `RequestRepaint` をする（IMGUI では設定列の `ChangeCheck` と `UndoHelper` がしていた）。写すきっかけは
`RefreshSections`（版の監視と一定の間隔）・欄の操作の直後・`GeometryChangedEvent`。
消えたもの: A-3 の遅延（`_pendingAddZone`・`_pendingRemoveZoneIndex`・`_pendingReorder*`・`_pendingReset`・`ProcessPendingZoneChanges`。
ツールバーのリセットはその場で行う）・開くカードを Layout のときだけ決める仕組み（`TickZoneExpandWait`）・B7/B8 のカードの実高の記録（`_zoneCardOpenHeights`・`_zoneCardTailBelowDetail`・言語の切り替えで忘れる。
畳んだカードの本文は隠して並べたまま測る）・カードと × の矩形の記録と設定列の画面上の矩形（`_zoneCardRects`・
`_settingsScrollScreenRect`）・D の `GUI.changed` を戻すボタン（`ButtonKeepingChanged`・`ArmedToggleButton`）・G の `hotControl` の
並べ替え（`HandleZoneReorderDrag`）・並びが変わったときに名前の欄と色の選択ウィンドウを手放す仕組み（`ZoneOrderHash`。要素はゾーンに
付いたまま）・`GUIContent` の静的なキャッシュ（`EnsureZoneListCache`）。
残した待ち: 欄の使用中（このウィンドウの色の欄から開いた色の選択ウィンドウが出ている・本文の数値欄に打っている途中）は、畳む/開くを替えない
（`ZoneFieldsInUse`。250ms ごとに空いたかを見る）。畳んだ本文は押せないので、2022.3 では選んでいる色が何も知らせずに捨てられた（色の欄の
中身が IMGUI で、色はウィンドウの表示枠へ送られる）。畳んだカードを押したときは、先に手放す（`ReleaseZoneFields`。色の選択ウィンドウを閉じ、数値欄の
フォーカスを外す）。色の選択ウィンドウの持ち主を読む反射（`ColorPickerMayBelongTo`）は残し、6000.0 のコールバックのフィールド（`m_ColorChangedCallback`）も見る。
決めた経緯は dev_safe の `docs/uitk_migration/stage4_design.md` の 7 章。
計画と違えた判断: ラベルの幅は加工設定（IMGUI）が測った幅を記録して使う（`ZoneLabelWidth`。文字の大きさを測るのは IMGUI の描画の
中だけにする）。スライダーのドラッグは合成の入力で Undo 1 手にまとまったので、`IncrementCurrentGroup`・`CollapseUndoOperations` は
入れていない。カードに右クリックのメニューは以前から無く、足していない。カードの中の欄（スライダー・色・名前・有効の印・ボタン）は
標準の上下の余白 1px ずつを外し、スライダーの数値欄を 18px にした（行の高さを IMGUI の 1 行にそろえ、ゾーンが増えても設定列が
伸びないように。縦の幅を取らない方針）。中の要素は Unity の名前の定数（`BaseSlider<float>.textFieldClassName`・
`Foldout.contentUssClassName`）で引いて自分のクラスを付け、USS は自分のクラスだけで選ぶ。
見た目の違い: 色の欄の下の透明度の帯が出ない（`showAlpha` を切った。透明度は使っていない）。ゾーンの欄の見出しが加工設定の見出しと
同じ太字になった（以前は細かった）。色の見本（元 → 先）が枠つきの 14px の正方形。ラベルの左が数 px 右へ寄る。スライダーの行の高さは
数値欄を 18px にして IMGUI にそろえた。押せないスポイト・「自動へ」・「ハイライト帯の拡張」・「ハイライト自動補正」・
「スポイトで色を選ぶ」に、理由のツールチップを出す（新しい）。
残したもの: スポイトの新しいゾーンを作るのは、エディタの更新での `RequestNewZoneFromSample`（プレビューの IMGUI のクリックの途中なので、
遅らせる理由が残る）。開発者向けの項目を出すか（`ShowDeveloperSettings`・`ShowDevParams`）はウィンドウに残す。`FoldoutKeepingChanged`・
`FitButtonWidth` は加工設定・プリセット・AI の欄が使うので段 5 まで残る。ゾーンの欄の見出し（UI Toolkit の `Foldout`）と加工設定の
見出し（IMGUI の `BeginFoldoutHeaderGroup`）は、段 5 までは地の色が少し違う。

**段 5a で済んだこと（2026-12-10）**: 加工設定を UI Toolkit の `ProcessingSection`（見出しの `Foldout`・エッジぼかし・縁のドット回収・
境界クリーンアップ・「詳細設定」の `Foldout` の中の穴埋め 2 つ・境界復元の彩度の下限・境界クリーンアップの半径）に、プレビューを本体に
描かない間の案内を `PreviewDetachedView` にした。案内は 2 つ置く: 縦並びでは設定列の下（「本体に戻す」なし）、横並びでプレビューを
別ウィンドウへ切り出している間はプレビューの列の先頭（プレビューの IMGUI の欄は列の残りに入り、切り出している間は描かずに計算だけを進める）。
値は `SetValueWithoutNotify` で写し、書くのは要素のコールバックからウィンドウの入口 `WriteProcessing`（`Undo.RecordObject` → 書く →
`NotifyChanged(Content)` → `RequestRepaint`。ジョブ中は書かない）。開閉はウィンドウの `processingFoldout`・`processingDetailFoldout`（保存名は
そのまま）を `ProcessingFoldout`・`ProcessingDetailFoldout` で書く（`RequestRepaint`。保存する内容を変えないので編集を知らせない）。
案内のボタンは `OpenOrFocusPreviewWindow`・`ReattachPreviewToWindow`（押した後の出す・出さないはウィンドウの写し直しに任せ、案内は自分で写さない）。利用者が別ウィンドウを閉じたときは、`IrocaPreviewWindow.OnDestroy` が本体の `RequestRepaint`（UI の版を進める）を呼び、次の殻の定期確認で案内が隠れる（変更前は `Repaint` だけで、UI Toolkit の案内は定期の写し直しまで残った。破棄の途中では要素に触らない）。ジョブ中は殻が両方の欄を `SetEnabled(false)` にする。
消えたもの: `DrawProcessingSection`・`DrawLeftColumnSettings`・`DrawPreviewDetachedSection`・`UndoHelper`（使っているのが加工設定だけだった）・
`FoldoutHeaderGroupKeepingChanged`・`FoldoutKeepingChanged`（D の加工設定の分）・設定列の IMGUI の欄の `ChangeCheck`（加工設定の
編集の合図。入口が知らせる）・`RecordSettingsContentEnd`（設定列の中身の下端は、出している欄のうち最も下の欄の下端を UI Toolkit の
配置から読む）。
残したもの: 開発用の欄（`DebugWindowHooks.RaiseDrawFoldout`。Code/Debug が IMGUI で描く）は設定列の最後の小さい IMGUIContainer に
分けた（計画の 3.4 のとおり、段 5c の後も残る）。ラベルの幅は段 4 と同じく IMGUI の欄（マスク・プリセット）が測った幅を
`ZoneLabelWidth` で使う（測るのを UI Toolkit に移すのは段 5c）。縦並びのときの `TickWithoutDrawing` は設定列の IMGUI の欄が呼ぶ
（段 5c でその欄が無くなるときに置き場を決め直す）。
計画と違えた判断: 押せない「境界クリーンアップの半径」に理由のツールチップを足した（新しい文言 `DecontaminationRadiusDisabledTooltip`）。
変更前の `IntSlider` は範囲の外の保存値を描いただけで丸めて書き戻していた（Undo つき）が、UI Toolkit の欄は丸めた値を見せるだけで
書かない（Core が範囲の外の値を丸める）。
見た目の違い: 加工設定の見出しがゾーンの欄の見出しと同じ UI Toolkit の `Foldout` になり、IMGUI の見出しの帯の地の色が無くなった
（段 4 で残った 2 つの見出しの違いが消えた）。ラベルの色が UI Toolkit の標準（段 4 のカードと同じ）。「詳細設定」の三角が数 px 右。
欄の高さは IMGUI とほぼ同じで、加工設定を開いたとき下の欄が 1〜3px 下がる。案内は標準の `HelpBox` とボタン。

**小数のスライダーの値（2026-12-11）**: ゾーンカードと加工設定の小数のスライダーは、同じ補助 `RoundedSliderInput` を通す。
つまみのドラッグ・溝のクリック・矢印キーで動かした値は小数 3 桁に丸めて書き、数値欄に打ち込んだ値は打ったまま書く（IMGUI の
`EditorGUI.Slider` はドラッグの値を画素の細かさで丸めていて、保存値は 3 桁前後だった。段 4・5a の直後は 0.5123457 のような値が
保存され、数値欄に 7 桁のまま残っていた）。打ち込みかどうかは数値欄のフォーカス（FocusIn〜FocusOut）で見分ける。見せるのは
3 桁で、自動調整などが書いた桁の長い値は利用者が触らない限り変えない。数値欄は 1 文字ごとに値を書くので、打っている間は、保存値が
この欄の最後に見た値（写した値か自分が書いた値）のままなら写さず、外から変わったとき（元に戻す・自動調整・MCP）は打っている間でも数値欄の文字ごと写す
（フォーカスがある間はスライダーが文字を書き換えないため。2022.3・Unity 6 とも）。整数のスライダーは対象外。

**段 5b で済んだこと（2026-12-11）**: 本体のマスク欄を UI Toolkit の `MaskSection`（見出しの `Foldout`・編集対象のまとめ・
「マスクを編集…」）に、その中のメッシュの行を `MeshPartSection`（`ObjectField`・「探し直す」・状態の文・UV の島の表示・開発者向けの
UV の詳しい表示 4 つ）に、ウィンドウの上部の AI の知らせ（導入直後の再起動の勧め・Burst の失敗）を `AiAlertsView`、AI の導入の案内を
`AiSetupView`（帯・Sentis の導入の知らせとボタン・モデルのダウンロードの進み具合と中止・失敗の知らせ・ダウンロードとフォルダを開く）に
した。どれも状態を写すだけで、書くのは入口: 開閉は `MaskPaintView.SetFoldout`（`RequestRepaint`。Undo には載せない）、
「マスクを編集…」は `MaskPaintView.OpenEditor`、メッシュの指定と探し直しは `MeshPartController`、AI の帯のボタンは
`MaskSuggestSection` の入口（`DismissBannerForSession`・`BannerHidden`・`PostponeRestart`・`RestartUnity`）。メッシュを探すのは
マスク欄を開いている間の写し直しだけ（変更前と同じく、畳んでいる間は探さない）。手で置いたモデルを検出する `PickUpPlacedModels` は、
上部を写すたびに導入の案内を出すかを決める前に呼ぶ（変更前は IMGUI の Layout のときだけ）。AI の帯の右のボタンの列は、上部の
ほかの帯と同じ幅にそろえる（`TopNotices`。外側の欄ごと隠れている帯は測らない）。
消えたもの: `MaskPaintView.Draw`・`MeshPartSection.Draw`・`MaskSuggestSection.DrawSetupAlerts`／`DrawSetupBanner` ほか描画の関数・
上部の IMGUIContainer 2 つ・`NoticeBox.Draw`／`ColumnWidth`（IMGUI の帯。使う所が無くなった。`ShouldCollapse` は残る）。
計画と違えた判断: 押せない「UV の島をプレビューに表示」と開発者向けの UV の詳しい表示に、理由のツールチップを足した（新しい文言
`MeshShowIslandsSearchingTooltip`・`MeshShowIslandsNoMeshTooltip`・`UvDetailNeedsIslandsTooltip`）。
見た目の違い: マスクの見出しがほかの欄と同じ `Foldout` になり、IMGUI の見出しの帯の地の色が無くなった。マスク欄の高さが 15px ほど
（開発者向けの表示を出すと 50px ほど）低い（IMGUI の行間より詰まる）。「探し直す」は小さい文字の標準のボタン。AI の帯の右のボタンの
列が上部のほかの帯と同じ幅になった（変更前は AI の帯だけ広かった）。
残したもの: プリセットの欄と、ラベルの幅を測る IMGUI の欄（`DrawSettingsGUI`）は段 5c。`FitButtonWidth` はプリセットだけが使う。

**段 5c で済んだこと（2026-12-11）**: プリセットの欄を UI Toolkit の `PresetsSection`（見出しの `Foldout`・保存名の `TextField` と「保存」・
保存先の 2 つのボタン・「詳細」の `Foldout` の中のマスクの印 2 つと JSON の書き出し／取り込み・保存先ごとの一覧の行（名前・このテクスチャの印・
「読込」・「×」）・プリセットが無いときの `HelpBox`）にし、設定列の IMGUI の欄（`DrawSettingsGUI` と `_settingsGui`）を無くした。状態は
今どおりウィンドウの `PresetsView`（保存名は変えない）にあり、欄は写すだけで、書くのは `PresetsView` の入口（`SetFoldout`・`SetSaveName`・
`SetStorageProject`・`SetAdvancedFoldout`・`SetIncludeMasks`・`SetApplyMasks`・`Save`・`Delete`・`LoadPreset`・`ExportPresetJson`・
`ImportPresetJson`）。どれもウィンドウの表示の設定で文書ではないので、変更前と同じく Undo に載せず、編集も知らせない（`RequestRepaint` で
UI の版を進める）。一覧の行は、一覧の中身か言語が変わったときだけ作り直す。一覧を読み直す時機は、IMGUI の Layout のときだけという条件を外して
「キャッシュを捨てた・テクスチャが替わった・前に読んでから 2 秒」にした。ゾーンが無いときに自動で開いて見せる判断は、欄の高さを
`GeometryChangedEvent` で覚えて（`PresetsView.NoteHeight`）、写すたびに決め直す（`UpdateAutoOpen`）。ジョブ中は殻が欄を止める。
IMGUI の欄でしていたことの置き場:
- ラベルの幅（`SettingsLabelWidth`）: 文字の大きさを IMGUI の `EditorStyles.label.CalcSize` でなく、設定列に置いた見えない
  `TextField`（`_labelProbe`。場所を取らない・押せない）のラベルの `MeasureTextSize` で測り、ラベルの左右の余白を足す（言語ごとに覚えておく）。
  決めるのは欄へ写す前と設定列の中身の大きさが変わったとき（`UpdateSettingsLabelWidth`）。ゾーンの列・加工設定・マスク・プリセット・
  開発用の欄が同じ幅（`ZoneLabelWidth`）を使う。`_settingsContentWidth` は要らなくなった。
- 縦並びのときの `TickWithoutDrawing` と殻の描画の先頭（`BeginShellGUI`。テクスチャの切り替えを IMGUI の Layout で行うなど）: 縦並びの設定列に
  残る IMGUI の欄は開発用の欄（`DrawDebugGUI`。登録が無ければ高さ 0）だけなので、そこで行う。高さ 0 の欄でも描画が回り、テクスチャの切り替えが
  反映されることを 2022.3・Unity 6 の両方で確かめた（入力のシナリオ `stacked_shell`）。
消えたもの: `PresetsView.Draw`・`DrawBody`・`DrawPresetGroup`、`DrawSettingsGUI`・`_settingsGui`、`MeasuredSettingsLabelWidth` の IMGUI の
測り方と静的なキャッシュ、`_settingsContentWidth`、`FitButtonWidth`（2 つ。使う所が 0 になった）。`IrocaUiConsts.Layout.SmallButtonWidth`・
`RemoveButtonWidth` はほかの欄も使うので残る（プリセットの「保存」「×」の幅は USS の同じ値）。
計画と違えた判断: 保存先の行とプリセットが空の保存先の行は、Unity の欄の名前の定数（`BaseField<bool>.ussClassName`・`labelUssClassName`）を
自分の要素に付け、ほかの欄のラベルと同じ並びと余白にした（USS のセレクタには書かない）。保存先の 2 つのボタンは IMGUI の小さいボタンと同じ
10px の文字（標準の大きさでは狭い列で「全プロジェクト共通」が入らない）で、選んでいる側は Unity の押したボタンの色
（`--unity-colors-button-background-pressed`。ダークで変更前と同じ #46607C）。削除の確認は、テストが画面を出さずに答える
`PresetsView.DeleteConfirmForTests` を足した。保存名の欄は、ラベルの文字を付け直したときにも同じ種類の合図（`ChangeEvent<string>`）が
届き、そのまま受けると保存名がラベルの文字で上書きされた（作っている途中に撮影で見つけた）ので、合図の値が欄の値と同じものだけを受ける。
新しい操作要素は無い（どれも変更前の要素の置き換えで、ツールチップは変更前と同じ文言）。押せない要素も無い（ジョブ中を除く）。
見た目の違い（dev_safe の `docs/uitk_migration/capture/stage5c_before`・`stage5c_after`・`stage5c_compare`）: プリセットの見出しがほかの欄と
同じ `Foldout` になり、IMGUI の見出しの帯の地の色が無くなった。「詳細」の三角が数 px 右。保存先のボタンの文字が少し小さい。欄の行の間が
IMGUI より少し詰まり、一覧が数 px 上がる。ラベルの幅は、測った文字の幅が IMGUI より英語で −0.2px・日本語で +2.6px（2022.3。Unity 6 は
英語 +1.8px・日本語 +1.9px）違う。日本語は列の幅の比（上限 150）の方が広いことが多く、撮った 4 つのウィンドウの大きさではラベルの列の幅は変わらなかった
（畳んだ形の比較で変わった画素はプリセットの見出しのほかにほぼ無い）。設定列が 320pt 近くまで狭いときだけ、日本語のラベルの列が 2〜3px 広くなりうる。
残したもの: 開発用の欄（Code/Debug が IMGUI で描く）・プレビューの列・ジョブの帯は IMGUIContainer のまま（4.4）。

**段 6 で済んだこと（2026-12-11）**: プレビューの見出しの行（「③ プレビュー」・前後比較・差分表示・元を表示・ズームの表示・なめらか・
元の解像度・リセット）と、その下のモードの行（スポイト中・ブラシ中などの使い方の案内・シーンで選んだ別のテクスチャと「開く」・
右クリックとシーンのクリックの案内・生成中・ソロ表示）を UI Toolkit の `PreviewHeader` にした。本体のプレビューの列（`_previewGui` の上。
本体に描くときだけ出す）と別ウィンドウ（`IrocaPreviewWindow`。名前 `iroca-preview-window-header`）の両方に同じ組み方で置く。
IMGUIContainer に残るのはプレビューの枠（描画とパン・ブラシ・スポイト・右クリック・Ctrl+スクロールの入力）だけで、入力の道筋は変えていない。
状態は今どおり `PreviewView` にあり、見出しは写すだけ（`Refresh`。値が同じなら触らない）で、書くのは `PreviewView` の入口
（`SetComparisonMode`・`SetDiffMode`・`SetPeekHeld`・`SetAppearanceMode`・`SetSmoothMagnify`・`SetDetailFullResolution`・`ResetZoom`・
`OpenSceneOtherTexture`）。見せ方の設定で文書ではないので、変更前と同じく Undo に載せない。モードの行の文言は
`InteractionModeText`・`CurrentIdleHint`・`CurrentGeneratingLabel` が決める（決め方は変更前の IMGUI と同じ）。
写し直しのきっかけ: `PreviewView.Draw` が Repaint のたびに `HeaderStamp` を進め、本体のウィンドウは殻の定期確認（`PollShellVersion`）で、
別ウィンドウはエディタの更新（`TickHeader`）で印が変わったら写す。欄を写し直すとき（`RefreshSections`。言語の切り替えを含む）にも写す。
遅れは最大で更新 1 回（入力スクリプトで、生成中の表示が描画に遅れたのは最大 1 回）。UI Toolkit の `schedule.Execute` は使わない
（MCP のスクリプトからの更新では回らなかった）。「元を表示」は押している間だけなので、ボタンの `PointerDown`／`PointerUp`（TrickleDown）と
`PointerCaptureOut` で `SetPeekHeld` を呼ぶ。
消えたもの: `PreviewView.HeaderLayout`（文字の幅を測って 1 行か 2 行かを決める手計算）・`DrawTitleRow`・`DrawTitleLabel`・
`DrawViewModeControls`・`DrawZoomControls`・`FitsColumn`・`Measure` と幅のキャッシュ、`DrawInteractionModeRow`・`DrawIdleRow`・
`DrawAppearanceToggle`、前の Repaint で枠より上の高さを測る `_chromeAboveViewportH`（`ChromeAboveViewport`）と追い再描画、
`Localization.ZoomLabel`（括弧書きの付いた長い表記）。枠の高さの予算は列の高さ − 下の余白になり、設定列の幅を決める
`ColumnWidthForSquareFit` とお知らせを畳む判断は、見出しの欄の配置された高さ（`PreviewHeaderHeight`）を使う。
計画と違えた判断: モードの行も UI Toolkit に出した（見出しの行だけ出すと、枠より上の高さの実測が残るため）。1 行か 2 行かは
flex-wrap に任せ、2 行のときの並びは「題名と操作／ズーム（右寄せ）」になった（変更前は「題名とズーム／操作」。コーディネーターが受け入れ）。
ズームの表示は短い表記（「ズーム: 100%」）だけにし、操作方法（Ctrl+スクロール）はツールチップに任せた（長い表記を出すと、その幅で
折り返しが決まり、広いウィンドウでも 2 行になってプレビューが 1 行ぶん低くなった。撮影で見つけた）。生成中の印「⟳」は UI Toolkit の書体（Inter）に
無いので、文言から外して Unity の Refresh のアイコンを前に出す。前後比較の間と元の画像が無いときに押せない「元を表示」には、理由を
ツールチップで出す（`PeekOriginalDisabledInComparison`・`PeekOriginalDisabledNoOriginal`）。「開く」にも今の文言のツールチップがある。
見た目の違い（dev_safe の `docs/uitk_migration/capture/stage6_before`・`stage6_after`・`stage6_compare`。plain・compare・diff・zoom ×
4 つのウィンドウ × 日英と、別ウィンドウの plain・compare × 420×560・900×700 × 日英。スクリプトは `capture/stage6_state.cs.txt`・`stage6_detached.cs.txt`・
`stage6_capture.sh`）: 728×700 は日英とも 2 行（並びの違いは上のとおり）。1024×900 の日本語は変更前の 1 行のまま。ボタンは標準の
大きさ（IMGUI の小さいボタンより文字が 1px ほど大きい）。題名とボタンの間隔が数 px 違う。英語の広いウィンドウでは「(Ctrl+Scroll)」が消えた分、
ズームの表示が短い。画像の位置と大きさは変更前と ±3px 以内（測った）。

**動き・はみ出しの点検と直し（2026-12-24）**: ウィンドウの要素の木を全部たどって、文字の実寸と枠・列からのはみ出し・操作の前後での位置を
測る道具（dev_safe の `scripts/ui_layout_audit/`）で点検し、見つかった分を直した。UI を変えるときに守ること:
- **操作の途中で出入りするもので、ほかの欄を動かさない。** 行・帯を `display` で出し入れすると、その分だけ設定列とプレビューが上下に跳ねる。
  場所を空けておく（「次の手順」の行）・既にある文字に出す（ソロの間の「適用して保存（全ゾーン）」）・下端に重ねる（ジョブの帯）・
  いちばん下に足す（マスク編集の注意書き）のどれかにする。
- 設定列の幅は、ウィンドウの大きさと、いつもある行・閉じるまで出続けるお知らせの高さだけで決める（`SteadyBodyHeight`）。行を足したら、
  「いつもある」か「出入りする」かを決めて、`ExportView.SteadyHeight`・`StandingNoticesHeight` に反映する。
- ジョブの見た目（灰色・帯）は `IrocaWindow.JobVisualsShown` を見る（0.3 秒待ってから出す）。欄を止めるのは `JobBlock.Apply`。操作を止める判断は
  今までどおり `IsJobBlockingUI`。
- 1 行で省略する文字には、ツールチップの 1 行目に全文を入れる。折り返す日本語の文は `JapaneseWrap.Apply` を通す（UI Toolkit は禁則をしない）。
- 直したら `ui_layout_audit` で、幅 350〜1500・日英・縦並びと横並びを振って、はみ出しと位置の動きを見る。

段 1 と 2 で手計算と実測の大半が消える。段 4 が最も重い。プレビュー本体（描画と入力）を UITK で描き直すのは、この計画に
含めない（効果に比べて危ない。必要になったら別に考える）。

## 6. 確かめ方

Code/UI はハーネスにも視覚レビューのゲートにも入らないので、次を段ごとに通す。

1. build-check: `dotnet build scripts/build-check/IrocaEditor.csproj` と `IrocaNdmfCheck.csproj`（NDMF あり・なし）。
   Unity 6 は `-p:UnityVersion=6000.0.67f1` などで同じ csproj を通す（2026-11-18 の試作は両方でエラー・警告 0）。
2. 見た目の前後比較: `python dev_safe/scripts/ui_capture/ui_capture.py run --out <前>`（段の前）→ 変更 →
   `run --out <後>` → `compare <前> <後> --out <比較>`。ウィンドウの大きさ 4 つ（728×700・1024×900・1400×700・520×760）×
   日本語・英語。Iroca_Lite で背面のまま撮れる（UITK のウィンドウも撮れることを試作で確かめた）。変わった画を目視する。
   NDMF ありの書き出し欄は Lite に無いので、Iroca_Dev でウィンドウの大きさも中身も変えずに 1 枚撮って見る。
3. EditMode: `scripts/Run-EditorTests.ps1 -HostProject <Iroca_U2022_ifx>` と Unity 6 のホスト（`Iroca_U6`）。
4. 手で確かめる操作（撮影では見えない入力。段 0 で一覧にする）: スポイト（変えたい色・別の色を追加）・右クリックの
   メニュー・Ctrl+スクロールのズームとパン・ブラシ・Esc でモードの解除・Ctrl+Z/Ctrl+Y・テキスト欄の入力中のショートカット・
   ゾーンの並べ替え（ウィンドウの外で離す）・ジョブ中のキャンセル・別ウィンドウのプレビュー・言語の切り替え・スクリプトの再読み込みの後・
   Play モードの出入り・ライトのスキン・表示倍率 125%。
5. source_checks: `python -m pytest scripts/source_checks`（ソースを読む検査が UI の書き換えで落ちないか）。
6. 入力が届かない・見た目が当たらないとき: Window > UI Toolkit > Debugger で要素の木・当たったクラスと USS の値を見る。
   入力が届かないときは UI Toolkit の Event Debugger（Window のメニュー内の場所はバージョンで違う）で、どの要素がイベントを受けたかを見る（IMGUIContainer の欄は、
   欄の外の移動を受けない。段 1 でホバーを直すことになった原因）。

## 7. 着手するときの手順

1. 3 章の数を取り直す（`Code/UI` の行数、`Layout` で決める・`GetLastRect`・`hotControl`・`RequestRepaint` の grep）。
   この文書の数と大きく違えば、5 章の段の中身を見直す。
2. 段 0 を済ませる（契約の一覧、基準の撮影、手で確かめる操作の一覧）。
3. 段 1 はまず dev_safe の試作（`_spike/uitk_shell/UitkShellSpike.cs`）の形を本体に移すところから始める。
4. 段ごとに `docs/architecture.md` の UI の節（「IMGUI のビューは毎フレーム状態を読む」）を、4.3 の形に合わせて直す。

## 8. 危ないところ

段 1 で確かめたこと（2026-12-10、Iroca_Lite・2022.3.22f1、`ui_input_check.py` の `SendEvent`）: プレビューのクリック（スポイト）・
Ctrl+スクロール・中ボタンのパンとウィンドウの外で離す・ブラシとウィンドウの外で離す・設定列のホイール（IMGUIContainer から UITK の
ScrollView へ届く）・ジョブの帯のボタン・別ウィンドウのプレビュー・ウィンドウへ送った Esc は、変更前と同じ結果。本物の入力（テキスト欄の
入力中の Ctrl+Z、右クリックのメニュー、ホバー）は確かめていない（dev_safe の `docs/uitk_migration/manual_checks.md`）。

- 入力が IMGUIContainer をまたぐ: キーボードのフォーカス（テキスト欄に入力中の Ctrl+Z）、`hotControl` を取ったまま
  別の要素へ出たとき。プレビューの外で離したドラッグ。試作では実際の入力を確かめていない（段 1 で最初に見る）。
- 再読み込みと Undo: 要素の木は再読み込みで作り直される。状態はウィンドウのフィールドにあるので戻るが、`Refresh()` が
  再読み込みの直後に 1 回走ることを確かめる。Undo の後の表示は 4.3 の `Undo.undoRedoPerformed` が頼り。
  Unity のバージョンで Undo の挙動が違う件（`docs/architecture.md`）は UI の作り替えと独立だが、段ごとに両方のバージョンで見る。
- 2022.3 の UITK の癖: ScrollView のスクロールバーの幅・ScrollView の中の IMGUIContainer の幅。試作では問題なかったが、
  ゾーンが多いときの性能（要素の数）と、言語の切り替えでの幅の変化は見ていない。
- 見た目が少し変わる: UITK の標準の余白・フォントの行の高さは IMGUI と少し違う。マニュアルの画面写真の撮り直しが要る。
- 途中の段の混在: IMGUI と UITK がウィンドウの中に混ざる期間がある。各段でウィンドウ全体が動くことを確かめてから次へ。
- 2022.3 の日本語の太字（2026-12-10 に見つけて直した）: 2022.3 の UI Toolkit は、主のフォント（Inter）に無い字を代替の
  フォントから引いた結果を太さを区別せずに覚える（Unity の不具合 UUM-74353。2023.3 で直り、2022.3 へは戻されない）。
  先に太字の見出しに出た字が後の普通の文でも太く、先に普通の文に出た字が後の太字の見出しでも細くなる（ウィンドウをまたぐ。
  段 3 の比較の絵で見つかった。ウィンドウを開く順で変わり、見た範囲で日本語の字の 7〜14% が取り違えていた）。太字の要素だけ主のフォントを
  Inter の SemiBold にして覚える先を分けた（USS の末尾）。直した後は取り違え 0。Unity 6 は元から起きないが、同じ規則で見出しが
  少し太くなり 2022.3 と同じ見た目になる。IMGUI は 2022.3 では別の文字の仕組みなので起きない。Unity 自身の UI Toolkit の太字
  （プレハブの上書きの欄名など）が先に日本語を出すと、いろかの普通の文も同じように太くなりうる（いろかの側では防げない）。

## 9. 決めておくこと（ユーザーの判断）

1. 段ごとに出すか（0.4.x・0.5.0 に分けて入れる）、全部済んでから出すか。おすすめは段ごと（各段でウィンドウ全体が動く形を守るので、
   問題が出たときに戻す範囲が小さい）。
2. 見た目を今の IMGUI にできるだけそろえるか、UITK の標準の見た目に寄せるか。
3. Unity 2022.3 への対応をいつ切るか（切れば Unity 6 のランタイムのデータバインディングと `[UxmlElement]` が使える）。
   VRChat の制作環境が Unity 6 になり、2022.3 の利用者が十分減ってからでよい。
