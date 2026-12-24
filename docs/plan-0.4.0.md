# 0.4.0 の計画

作成 2026-10-26。同日、7.1・7.2 の決めることはユーザーが決めた。同日、dev_safe の `docs/selection_redesign_0.4.0.md`
（選択・自動調整の再設計。10-24 のユーザー決定で 0.4.0 に予定）を読み、T5 として組み込んだ（1.5）。7.3 も同日に決まった。
この文書を正として作業を始める（始める前に 4 章の「作業する場所」の準備をする）。
並行するセッションは、作業前にこの文書の該当フェーズを読むこと。進み具合はフェーズごとのチェックボックスで残す。

## 0. 0.4.0 でやること

| # | やること | ユーザーの言葉 |
|---|---|---|
| T1 | 拡大表示を元の（作業）解像度で見られる設定を戻す | プレビューをフル解像度で表示する設定の復旧 |
| T2 | パン・ズーム・スライダーを激しく動かしても、差分表示が表示中の画像とずれないようにする | 依然としてプレビューを激しく動かすと差分表示の表示追従が怪しい |
| T3 | 画素数に比例する Mono ヒープの確保をなくす | Mono ヒープの使用をほぼ、できる限り廃止したい |
| T4 | 依存が適度に分かれた、保守しやすいひとかたまりのコードにする（出力を変えない作り替え） | アルゴリズムの寄せ集め・束から、保守性の高いひとかたまりへ。技術的負債がなるべくないように |
| T5 | 選択と自動調整の「規則の束」を、3 層の模型（領域・素材の模型・判断）で作り直す | 10-24 の依頼「規則の束を一塊の再設計されたきれいなコードに置き換えたい」（dev_safe `docs/selection_redesign_0.4.0.md`） |

**T3・T4 は出力をビット一致で保つ作り替え**で、改善サイクル（`.claude/instructions/improvement-cycle.md`）とは混ぜない。
わざと振る舞いを変えるもの（4-3 のプリセットの不一致の修正など）は、それだけで 1 コミットにして CHANGELOG に書く。
**T5 は選択の結果をわざと変える作業**で、改善サイクルと汎化の物差し（アバター別・未使用クリック・ホールドアウト）で採否を決める。

> **2026-10-31 ユーザー決定: T5 を 0.4.0 から外す。** 0.4.0 は T1〜T4 とフェーズ 5・6 で出す。実機の評価が「アルゴリズムが進化したと言えるかと言われるとそうではない」で、未知の被写体でも旧に届かなかった（0.652 と 0.665）。捨てたのではなく止めた: コードはブランチ `dev-0.4.0-t5`、**分かったことは dev_safe の `docs/t5_lessons.md`（次に選択を良くするときに最初に読む）**。この文書の T5 の記述は当時の計画として残す。「T5 で消える」としていた旧の選択・旧の自動調整の管理配列は、T3 の作業へ戻した（3-13）。
T4 は、T5 で置き換える部分（旧の選択・旧の自動調整）を作り直さず、境目の向こうへ移すだけにする（1.5）。

## 1. 今の状態（2026-10-26 の調査）

規模: `Code/` は 160 ファイル・46,300 行。Core 14,340 / UI 14,316 / Infra 5,770 / MaskSuggest 4,302 /
Automation 2,709 / Debug 1,974 / Sentis 1,647 / NDMF 916 / MCP 224 / Runtime 96。

### 1.1 T1: フル解像度の表示が消えた経緯

- 465cb3c（0.3.0）で、色替えは元の解像度（辺が 8192 以下なら）で行い、**拡大表示はインポート設定の Max Size まで
  縮めて映す**ようにした。それまでの「元の解像度で編集」（オンなら拡大表示も元の解像度）はこのとき消えた。
- 拡大表示の土台を縮めたものにするか作業解像度のものにするかは、`PreviewView.DetailSource` / `DetailW` / `DetailH` /
  `DetailOutput`（`Code/UI/PreviewView.cs:544-556`）の 1 か所で決まっている。拡大表示・前後比較・「元を表示」・
  マスクの重ね表示・アバターの色は、どれもここを通る。縮めたもの（`_displaySource` / `_displayOutput`）は
  `RememberTrueSourceBasis`（:530）と確定段（`PreviewView.Async.cs:270`）が作る。
- したがって **出力に影響しない「表示だけの設定」として戻せる**。処理の解像度（`WorkingResolution.Size`）は変えない。

### 1.2 T2: 差分表示がずれる原因

1. **全体の差分が別のジョブで遅れて届く。** プレビュー画像を差し替えたあとで `_diffJob` を予約する
   （`PreviewView.Async.cs:413`）。差分の反映は早くて次のフレームなので、画像が新しく差分が古いフレームが必ずある。
   スライダーのドラッグ中はプロキシの結果が次々届くので、差分はいつも 1 つ前の結果のものになる。
2. **拡大中は 2 種類の差分が継ぎ合わさる。** 切り出しの差分は 0.3.1（ca0bc4f）で切り出しと同じジョブにしたが、
   切り出しの外側は 1. の縮小表示用の差分で補っている。解像度の違う 2 つの差分が境目で接し、1. の遅れもそのまま残る。
3. **切り出しの範囲が 1 フレーム古い。** 切り出しは前のフレームの配置（`lastPreviewRect`）とスクロール位置から
   範囲を決め、走っているジョブがあれば終わるまで次を始めない（`PreviewView.cs:816-829`）。続けてパン・ズームすると、
   切り出しはいつも少し後ろを追い、端が縮小表示のまま残る。
4. **パンのたびに管理配列を 3 本作る**（切り出し・変更前・差分。`DetailPreviewView.cs:274-288`）。GC の停止で
   追従がさらに詰まる（T3 とつながる）。
5. ca0bc4f のコミット本文のとおり、0.3.1 の修正は実機の操作では確かめていない。

ユーザーの気づきの一覧（dev_safe `docs/多分バグ.md`）との対応:

| 気づき | 原因 | 直す所 |
|---|---|---|
| 前後比較のあと、直接差分表示を押すと差分の表示が切れる | 2.（切り出しの差分がまだ無い間は、縮小表示の差分で補うだけ） | 1-2 |
| 差分表示中に、端より外へ動かす・スクロールすると差分が荒ぶる | 1.・2.・3. | 1-2 |
| 拡大したとき、一部が概要（プロキシ）のまま表示される | 3. | 1-2（範囲をそのフレームで決め、先読みする）・4-4 |
| 解像度をテクスチャの解像度で表示する設定が消えている | 1.1 | 1-1 |

差分の定義は「変更前と変更後の画素ごとの RGB の差の合計が 10 を超えたら (255,220,0,160) で塗る」だけ
（`PreviewView.BuildDiffPixels`、`PreviewView.Async.cs:484`）。**描いている 2 枚のテクスチャから、同じ描画の中で
GPU（シェーダー）で作れば、ずれは原理的に起きない。** 別ジョブ・差分テクスチャ・管理配列も要らなくなる。

### 1.3 T3: Mono ヒープに残っている大きな確保

0.3.0 までに、Core の作業配列・色の表・選択キャッシュ・プレビューの原本と出力・NDMF の画素はヒープの外へ移した。
残っているもの（N = 画素数。4K で 1,680 万、8K で 6,710 万）:

| 段 | 何 | 主な場所 | 4K / 8K | 寿命 |
|---|---|---|---|---|
| A1 | 編集中のマスク（`bool[N]` を層ごと） | `MaskPaintView.cs:28-37` | 共通 1 + ゾーン 5×2 で 176MB / 704MB | ウィンドウを開いている間 |
| A2 | 重ね表示の作り直しで全層を複製 | `MaskPaintView.Overlay.cs:152` | 層ごと 16 / 64MB（ストロークのたび） | 一時 |
| A3 | 書き出し（読み込み・`GetPixels32`・PNG 化） | `ExportPipeline.cs:71-136`、一括書き出し | 64 / 256MB + ファイル + PNG | 書き出しごと |
| A4 | メッシュの部位（UV チャート） | `UvChartMap.cs:109, 260, 369` | 64 / 256MB ×2 + 右クリックごと 16 / 64MB | 部位を使う間 |
| A5 | 自動調整の HSV グリッドと証拠の配列 | `ZoneAutoTuner.cs:180`、`.Evidence.cs:277, 826`、`.Verify.cs` | 48 / 192MB + 数十 MB | 実行ごと |
| A6 | 自動化 API（MCP）の色替え | `IrocaAutomation.cs:378-390`、`.Recolor.cs:323-616` | 8K で約 900MB + PNG | 呼び出しごと |
| B1 | NDMF のビルド・シーンのプレビューでのマスク展開 | `MaskRle.cs:181`（`MaskStateCodec.ToSnapshot` 経由） | マスクごと 16 / 64MB | ビルドごと（ウィンドウを閉じていても） |
| B2 | Undo・ストロークのたびのマスクの符号化・復号 | `MaskPaintView.Persistence.cs:70-100`、`MaskRle.cs:62-110` | マスクの複雑さ次第 | 操作ごと |
| B3 | プレビューの要求ごとのマスクの詰め直し | `MaskSnapshot.Pack`（`MaskPaintView.cs:894`） | 層ごと 2 / 8MB | 要求ごと（ドラッグ中も） |
| B4 | AI 提案の前処理・後処理と埋め込みのキャッシュ | `SamImageOps.cs:104`、`SamMaskPostprocess.cs`、`SamZoomOps.cs`、`SamMaskRefine.cs`、`SentisMaskSuggestService.cs` | 数十〜100MB | クリックごと・常駐 25MB |
| B5 | 色の表の大きさの配列 | `PixelProcessor.Palette.cs:242, 308`、`PixelProcessor.cs:547-549` ほか | 最大 16MB 前後 | 実行ごと |
| B6 | 選択の残す・強制のビット列 | `PixelProcessor.cs:664, 734` | 2 / 8MB | ゾーンごと |
| C | 拡大表示の切り出し・プロキシ・デバッグの記録・文字列・OnGUI の細かい確保 | `DetailPreviewView.cs`、`PreviewView.Async.cs`、`DebugCaptureContext.cs` ほか | 数 MB 以下 | 頻繁 |

ヒープの外の部品（`IrocaNativeMemory` / `NativeBlock` / `NativeFloatBuffer` / `NativeWorkPool` / `NativePixels` /
`ColorPalette`）にも課題がある:

- 持ち主と後始末（ファイナライザ・スレッド中断時の扱い）の実装が 5 通りあり、少しずつ違う。
- 生の `T*` は長さを持たず、はみ出しは Windows のガードページ（`IROCA_NATIVE_GUARD`）でしか捕まらない。
- プールへの二重返却は、間に貸し出しが挟まると、何も知らせずに他人の塊を返してしまう。
- プールに上限の量と、手を止めたときの縮小が無い（4K で 64MB の塊を最大 24 個まで持ちうる）。
- 量の記録が全体で 1 つの数だけ。用途別・最大値・貸し出し中と空きの区別が無い。

Unity 2022.3 の制約: `LoadImage`・`SetPixels32`・`EncodeToPNG` は管理配列しか受け取らない。
`GetPixelData<T>`・`SetPixelData`・`LoadRawTextureData(IntPtr)`・`ImageConversion.EncodeNativeArrayToPNG` は使える。
headless ハーネス（.NET 8）には Unity の実行環境が無いので、**Core は `NativeArray` を使えない**
（`Marshal.AllocHGlobal` のまま）。`NativeArray` に見せるのは Infra の境目だけにする。

### 1.4 T4: 構造の問題

**Core**

- `PixelProcessor` は 11 ファイルに分けた 1 つの static クラス（7,191 行・静的メソッド約 100）。パイプライン全体が
  `ProcessPixelsArrayCore` の 1 メソッド（`PixelProcessor.cs:283-1521`、約 1,240 行）にあり、16 の段と、
  選択キャッシュ・切り出しの検証・時間計測・デバッグ記録の 4 つの横断的な処理が混ざっている。分けたファイル同士で
  private の定数・型・プールを使い合っていて、分割は見た目だけ。
- 引数が多い: `AnalyzeMixtureBand` 23、`RecoverBoundaryEdges` 22、`GetRelaxedMatchStrength` 20 ほか、15 以上が 9 個。
- 同じ計算の二重実装: 色の表あり・なし（`test_palette_parity` だけが見張る）、連結成分のラベル付け 2 つ
  （FloodFill と Achroma）、マスクの最近傍の対応 2 つ、`PopCount` 2 つ、緩い照合と `ColorZone` の灰色の規則
  （「同期」のコメントで結んでいるだけ）、OkLab（Automation の `TextureColorSummary` が写しを持つ）。
- `ColorZone` が保存されるデータ・UI の開閉状態・照合のキャッシュ・照合そのものを全部持つ。`UpdateCacheIfNeeded`
  を照合の前に呼ぶ決まりがあり、PixelProcessor・自動調整の 7 か所・`ApplyTo`・Automation の 6 か所が呼ぶ。
- `ZoneAutoTuner`（3,038 行）はパイプラインを回さず照合だけを真似る。連結・穴埋め・境界などの段が変わると気づかないうちに
  ずれる。入力は `IrocaSessionState` 丸ごと、出力に UI の文言（`Localization`）を含む。**Core → UI の依存**で、
  ハーネスのスタブ（`scripts/headless-run/Harness.cs:12-33`）が隠している。
- Core にあるが Core でないもの: `TextureSlot`・`PreviewJobProgress`・`MeshRaycast`・`IrocaConsts.Layout/MenuPath`・
  常に true の `ExperimentalFeatures.EnableFloodFill`。

**エディタ側**

- `IrocaWindow` は 8 ファイル・4,023 行、`PreviewView` は 7 ファイル・3,537 行。分けたファイル同士で private の
  状態を使い合う。
- **色替えの経路が 5 本並んでいる**（プレビュー・書き出し・一括書き出し・NDMF・自動化 API）。それぞれが原本の読み込み・
  ゾーンの選び方・マスク・実行のしかたを自前で組み立てる。
- 同じ流れの二重実装: 自動調整（ウィンドウと Automation。待ち時間 180 秒の定数まで 2 つ）、アバターへの登録、
  新しいゾーン、原本の読み込み、PNG の書き込み、プリセットの読み込み。
  **プリセットは実害がある**: UI は古い優先順位を直す `MigrateLegacyLayerPriority`（`PresetsView.cs:194`）を通すが、
  MCP の `IrocaAutomation.SessionFromPreset`（`IrocaAutomation.cs:554`）は通さない。古いプリセットのゾーンの順が
  MCP 経由だけ違う。
- 逆向きの依存: Core → UI（`Localization`）、Infra → UI（`RecipeTextureBuilder` → `ExportPipeline`・`IrocaWindow`、
  `UpdateCheck` → `IrocaWindow`）、MaskSuggest → UI、Automation → UI。`FindObjectsOfTypeAll<IrocaWindow>` などで
  ウィンドウを探す所が 18 か所あり、場当たりの「今の編集」の窓口になっている。
- マスクを 2 か所で持つ（保存用の RLE 文字列とペイント用の `bool[]`）。手で置いた 22 か所の同期で合わせている。
- 「編集が変わった」の通知の手段が実質 `previewDirty` の setter しかない（この setter が入力の時刻・自動保存・UI の版も兼ねる）。
  再計算は `OnGUI` の中から進め、シーンへの反映もその副産物。
- Undo はウィンドウ全体を記録するので、ズームや開閉状態まで巻き戻る（`s_viewState*` で回避している）。
- EditorPrefs / SessionState のキー約 30 個が 15 ファイルに散る。`Localization`（1,483 行・約 520 の文言）は
  全層から使われる。
- `scripts/build-check` は `Code/**` を 1 つのアセンブリとしてコンパイルするので、層の境目を CI が確かめられない。

**安全網**: 強いが、ファイルの場所と名前に結びついている。

- `Harness.csproj` は Core のファイルを名前で取り込む。
- `test_algorithm_constants` は `Code/Core` 直下の決まったファイルだけを見る。
- `test_autotune_apply_single_source` / `test_zone_matcher_snapshot`（旧 `test_zone_cache_invalidation`）/ `test_recolor_settings` /
  `test_zone_dto_mapping` は、ファイルの場所とメソッド名を正規表現で読む。
- `test_selection_key_audit` と一部の EditMode テストは、private メソッドを名前の文字列で反射して呼ぶ。
- `tools/harness_scope.py` の `_glob_to_regex` は `**` を 1 階層として扱う。サブフォルダへ移したファイルは、
  **視覚レビューのゲートから気づかないうちに外れる**。

### 1.5 T5（選択・自動調整の再設計）との関係

dev_safe の `docs/selection_redesign_0.4.0.md`（10-24 の設計の下書き）の要点:

- 今の選択・自動調整は、観察した失敗ごとに段と閾値を足した作り（段 30・定数約 160）。1 段ずつ外して確かめた 10 段のうち
  外せたのは 1 段だけで、規則でロングテールを埋めている。
- 原則（10-24 のユーザー決定）: 選択は「色が同じ・近いか、それ以外か」に尽きる。「近い」はテクスチャの中で相対的に決める。
- 3 層にまとめる: (L1) 領域の層（色の境目で区切った領域と混色の画素）、(L2) 素材の模型（地色・陰影の線・揺れの幅）、
  (L3) 判断（領域ごとの色の尤度比）。
- **置き換えるもの**: 選択（照合 → 強度 → マスクの再適用まで）と自動調整。
  **置き換えないもの**: 再着色（アンカー・無彩・彩度の写し方・混色帯の再着色・デコンタミの再合成）、AI 提案の推論、製品の契約。
- 段取り: P0 下調べ（1 週。領域の純度で続けるかを決める）→ P1 選択（2〜3 週）→ P2 自動調整（2 週）→ P3 置き換え（1〜2 週）。
  旧の経路と新の経路を切り替えて並走させ、物差しのすべてで旧以上になったら置き換える。
- 9 章（10-25 のユーザー決定）: Mono ヒープの残りは再設計のついでに減らす。新しく書く層は、画素数に比例する配列を管理配列で作らない。

**この計画への影響**:

- **T5 で消えるものを、T4 で作り直さない。** 旧の選択の段（照合・彩度天井・閉領域・ハイライト・連結成分・穴埋め・境界・
  ぼかし・緩い照合）、`ColorZone` の照合、`ZoneAutoTuner` の中身は、書き換えずに「旧の選択」の向こうへ移すだけにする。
  T4 が作り直すのは、残る部分（再着色の段・パイプラインの骨組み・土台・エディタ側）。
- **先に選択と再着色の境目を決める（3-7a）。** 選択の出力（強度と混色の被覆率。再着色が読むもの）を型にし、旧の選択と
  新の選択（T5）が同じ形で出す。T5 はこの境目の向こうに新しいファイルで作る。
- **T3 の一部は T5 に任せる（2026-10-31 に改めた: T5 を外したので 3-13 で移した）。** 旧の選択・旧の自動調整にしか無い管理配列（A5 の HSV グリッドと証拠、B6 の残す・強制のビット列、
  穴埋めと境界のリスト）は移さない（消えるので）。新しく書く層は、最初からヒープの外で持つ（2 章の 8）。
  10-25 の「単独の作業にはしない」は、10-26 の依頼で「残る部分も移す」に広げた（T3）。
- **切り出しの一致の作り直しは要らない。** 再設計の 5.1 は「切り出し・縮小プレビューの一致の仕組みを領域単位で作り直す」と
  しているが、3-8 で切り出しの検証経路を消した（製品は使っていなかった）ので、要るのは縮小プレビュー（概要段）との一致だけ。

## 2. 全体を通す決まり

1. **出力を変えない。** T3・T4 のコミットは、golden・abcheck（`dev_safe/scripts/refactor_abcheck/abcheck.py`、
   全モード約 1,400 単位をバイト比較）・Unity の `RuntimeParityTests` で一致を示す。メモリの貸し借りの順が変わる
   ものは `IROCA_POOL_POISON=1` / `IROCA_NATIVE_GUARD=1` でも回す。コミット本文に結果を書き、
   `SKIP_VISUAL_REVIEW=1` は abcheck の不一致 0 を確かめたときだけ使う（今の決まりのまま）。
2. **移すだけのコミットと書き換えるコミットを分ける。** 1 コミット = 1 つの変更。
3. **互換を壊さない。** 次は 0.3.x と同じに保つ。
   - ウィンドウとビューの保存されるフィールド名（`sourceTexture`・`_session`・`_boundRecipe`・各ビュー・
     ビューの public フィールド）。名前を変えたり別の入れ物に包んだりすると利用者の作業状態が消える。
     最悪の場合、空のセッションで保存して結びついたレシピを上書きする。
   - JSON の項目名（`IrocaSessionState`・`ColorZone`・`MaskState`・プリセット・レシピ・zones JSON）。
   - EditorPrefs / SessionState のキー。
   - 自動化 API（`IrocaAutomation`・`-executeMethod` の名前・MCP のツール名と JSON の形）。
   - `Code/Runtime/*.meta` の GUID。
   - ウィンドウの型とアセンブリの名前（レイアウトに保存される）。
4. **依存の向きは機械で守る。** まず許可表つきの検査（違反の一覧は減らすことしかできない）で縛り、
   最後に asmdef で固める。
5. **測ってから変える。** フェーズの初めと終わりに、メモリ（MemoryBench）・速さ（PerfBench・KernelBench）・
   操作から表示までの時間（PreviewLatency）を記録して比べる。
6. **Mono で遅くしない。** 画素を回すループの中は生の `T*` のローカル変数のまま。インターフェース・仮想呼び出し・
   `Span`・構造体のインデクサは使わない（KernelBench で Mono の Debug 最適化だと 2〜4 倍遅かった）。
   段は static なクラスにし、段の入口で引数の構造体をローカルへ展開する（`RecolorPixel` が既にそうしている）。
7. **Core を作り替えている間（フェーズ 3A）は、旧の選択・再着色のアルゴリズムを変えない**（2026-10-26 決定）。
   T5 は新しいファイルで並走させ、旧の側は変えない。旧の側の改善は、フェーズ 3A の前か後に入れる。
8. **新しく書くコードは、画素数に比例する配列を管理配列で作らない**（`test_no_pixel_sized_managed_arrays` が止める）。
   ヒープの外の部品（3.4）を使う。

## 3. 目標の形

### 3.1 層と依存の向き

```
UI           IrocaWindow・各ビュー・インスペクタ・プレビューの描画（表示と入力だけ）
  ↓
Automation   IrocaAutomation（MCP・コマンドラインの窓口。JSON を下の層へつなぐだけ）
  ↓
Application  EditingSession・SourcePixelCache・PreviewPipeline・AutoTuneService・ExportService・
             RegistrationService・AiSuggestBroker・SessionPersistence（操作の流れ。IMGUI を知らない）
  ↓
Infra        TextureIO・各 Store・WorkingResolution・ジョブ・LivePreview・NDMF 用のビルダー・EditingSessionRegistry・
             Text（文言）・IrocaPrefs（Unity とファイルとの境目）
  ↓
Core         Foundation / Color / Model / Pipeline / Selection（旧と T5）/ Masks / Recolor / Filters / AutoTune / Uv・
             RecolorInput（計算だけ。UnityEditor も文言も知らない）

統合（NDMF・Sentis・MCP・Debug）は、上の層の決まった窓口だけを使う。
```

名前空間は 0.4.0 では `Iroca` のまま（変えても何も縛らず、ハーネス・テスト・Debug の書き換えが増えるだけ）。
依存の向きを守らせるのはフォルダと asmdef と検査。

### 3.2 Core

```
Code/Core/
  Foundation/  並列度・画素の決まり（OpaqueAlphaMin）・ネイティブメモリ・ビット列・ヒストグラム・PixelRect
  Color/       色空間（OkLab を公開して写しをなくす）・PixelHsv・色の表とそのキャッシュ（L1 の領域の層も使う）
  Model/       ColorZone（データだけ）・RecolorSettings・セッション / プリセット / DTO・マスクの形と符号化
  Pipeline/    PixelProcessor（今の入口の形のまま残す窓口）・RecolorPipeline（選択 → マスクの契約 → 再着色の段を順に
               呼ぶだけ。約 200 行でパイプラインの仕様として読める）・RunContext / ZoneState / ZoneBuffers・
               SelectionResult（選択と再着色の境目）・SelectionCache
  Selection/
    Legacy/    旧の選択（今の段・ColorZone の照合・SelectionKey）。書き換えずに移すだけ。T5 の P3 で消す
    Regions/   T5 の L1 領域の層（テクスチャごとに 1 回。色の表と同じくキャッシュ）
    Material/  T5 の L2 素材の模型（地色・陰影の線・揺れの幅・周りの素材）
    Decision/  T5 の L3 判断（領域ごとの尤度比 → SelectionResult）
  Masks/       除外・含めるの適用（製品の契約。旧と新で共通）
  Recolor/     再着色の段: Achroma（無彩の固め・フチ消し）・Decontam・RecolorStats（アンカー・ウォッシュ・領域の明るさ）・
               MixtureBand（混色帯の再着色）・RecolorKernel・Compose
  Filters/     箱・ガウスのぼかし
  AutoTune/
    Legacy/    旧の自動調整（ZoneAutoTuner。入力は専用の記録、出力は項目の列挙にするだけ）。T5 の P3 で消す
               （T5 では自動調整は L2 の推定そのものになる）
               ※ 2026-11-13 追記: T5 を 0.4.0 から外したので、このフォルダは作っていない。ZoneAutoTuner は
               Code/Core の直下にあり、今の自動調整そのもの（docs/architecture.md）。
  Diagnostics/ 時間計測・デバッグ記録（段の境目で呼ぶ観察者。既定は何もしない）
  Preview/     座標変換・縮小・RecolorPreview
  Uv/          UvChartMap
```

- 段は `DecontamStage.Run(RunContext r, ZoneState z)` のような static メソッドにする。段の順と条件分岐は今と同じ
  （ビット一致はこの順に依存する）。ゾーンごとの値は `ZoneParams` として 1 回だけ、今と同じ式で計算する。
- メモリの持ち主を決める: 実行全体（`RunBuffers`）・ゾーンごと（`ZoneBuffers`。8K の最大量を変えないよう、今と同じ
  所で早めに手放す）・段の中の一時（`WorkScratch`）。
- `SelectionResult` は、再着色が選択から読むもの（強度。内部 1・縁は被覆率。混色帯の判定に要るもの）だけを持つ。
  旧の選択から何を渡しているかは 3-7a で洗い出す。旧と新（T5）は同じ形で出し、ハーネスとデバッグの切り替えで比べる。
- 旧の選択の中の二重実装（緩い照合と `ColorZone` の灰色の規則、FloodFill の連結成分のラベル付け、マスクの対応）は、
  T5 で旧ごと消えるので一本化しない。再着色の側に残るもの（Achroma の連結成分のラベル付け、色の表あり・なしの二重実装）は
  フェーズ 3A で扱う。

### 3.3 Application（エディタ側の新しい層）

| 部品 | 役割 | 置き換えるもの |
|---|---|---|
| `EditingSession` | 編集中の文書（原本・結びついたレシピ・ゾーンと設定・マスク・自動調整の入力）。操作（ゾーンの追加・並べ替え・サンプル・プリセットの適用・テクスチャの切り替えなど）は Undo とマスクの同期をしてから `Changed(種類)` を出す | ウィンドウの各 partial に散った操作と `previewDirty` の通知の役 |
| `MaskWorkspace` | 編集中のマスク（1 画素 1 ビットのネイティブのマスク） | `MaskPaintView` の `bool[]` と 22 か所の同期 |
| `SessionPersistence` | 復元の優先順（レシピ → セッションのファイル → 既定）・自動保存・外での書き換えの検出 | ウィンドウと 3 つの Store にまたがる復元の順 |
| `EditingSessionRegistry` | 開いている編集の一覧（ウィンドウが OnEnable で登録・OnDisable で外す） | `FindObjectsOfTypeAll<IrocaWindow>` の 18 か所 |
| `SourcePixelCache` | 作業解像度の原本（参照の数で貸す） | `PreviewView` が持つ原本 |
| `RecolorInput` | 色替えの入力（ゾーン・マスク・設定・原本）を組み立てる唯一の場所 | 5 本の経路の自前の組み立て |
| `PreviewPipeline` | 概要段・確定段・ドラッグの追従の状態と、選択キャッシュ・出力バッファ・シーンへの反映 | `PreviewView.Async` の計算の部分 |
| `AutoTuneService` | 自動調整の流れ 1 本（ウィンドウ用と自動化用の薄い差し込み口を持つ） | `IrocaWindow.AutoTune` と `AutomationAutoTune` |
| `AiSuggestBroker` | AI 提案の待ち行列の唯一の持ち主 | 自動化がウィンドウの窓口（`EvidenceChannel`）を借りる形 |
| `ExportService` / `RegistrationService` | 書き出しと登録。登録は「計画」を返し、ウィンドウは確認画面に、自動化は警告にする | 2 本ずつある実装 |
| `PresetApplier` | プリセット → 編集状態（古い優先順位の移行を含む） | UI と自動化で食い違う 2 本 |

IMGUI のビューは今どおり毎フレーム状態を読む（MVVM にはしない）。`Changed` を購読するのは、非同期に動くもの
（プレビューの再計算・自動保存・UI の版・シーンへの反映・マスクの重ね表示）だけ。

### 3.4 ヒープの外のメモリの層（Core/Foundation と Infra の境目）

- **確保の窓口を 1 つにする**: `IrocaNativeMemory.Alloc(bytes, 用途)`。用途ごとに今の量と最大値を数える。
- **持ち主の型を 1 つにする**: `SafeHandle` から作る `NativeBuffer`。参照の数・ファイナライザ・スレッド中断時の扱いを
  ここだけに書く。`NativePixels`・色の表・キャッシュの塊はこれの上に作り直す（5 通り → 1 通り）。
- **境目では長さつきの `NativeSpan<T>`** を渡す。範囲の検査は検証用のビルド定義（`IROCA_NATIVE_CHECKS`）のときだけ。
  ループの中は `T*` のまま。
- **`NativeBitMask`**: 1 画素 1 ビット、参照の数で持ち、写しは書くときだけ作る。編集中のマスク・`MaskSnapshot`・
  選択の残す / 強制のビット列・`UvChartMap.MaskOf` を置き換える。RLE の符号化・復号はビットへ直接読み書きする。
- **プールに上限と縮小**: 量の上限（直近の最大量の 1.5 倍ほど）と、手を止めて数秒たったら空きを返す縮小を足す。
- **Unity との境目は Infra だけ**: `NativeArray` に見せる薄い変換（安全ハンドルの作成と解放を含む）と、`TextureIO`
  （原本を読んで `NativePixels` にする・PNG にしてファイルへ流す）。
- **記録と検証**: PerfView に用途ごとの量・最大値・プールの空きと貸し出し中・Mono ヒープの伸びを出す。ウィンドウを
  閉じたとき・リロードの前に残っているものを用途ごとにログへ出す。今の毒入れ・ガードに、返したあとに 0xDD で埋める
  モードを足す（返したあとに読む所を見つける）。

#### 3.4.1 今の後始末の違い（2026-10-27 にソースを読んで整理）

1.3 の「5 通り」の中身。どれも確保は `IrocaNativeMemory.Alloc` / `Free` を通るが、持ち方と後始末の決まりがそれぞれ違う。

| 部品 | 持ち方 | 返しすぎ・二重の後始末 | 中断中（ドメインのアンロード）の扱い | ファイナライザ |
|---|---|---|---|---|
| `NativeBlock`（色の表の中身） | 持ち主 1 つ、`Dispose` | 2 回目は何もしない（`Interlocked.Exchange`） | 解放せず static の一覧に入れてアンロードまで持つ | あり |
| `NativeFloatBuffer`（選択キャッシュの強さ） | 持ち主 1 つ、`Dispose` | 2 回目は何もしない | **自分では見ない**（持ち主の `SelectionCache` が見る） | あり |
| `NativeWorkPool<T>` の塊・`WorkScratch` | 貸し出し（`Rent` / `Return`） | 知らない番地は投げる。**返した後に同じ番地が他へ貸されていると、他人の塊を何も知らせずに返す** | 貸し出し中のまま残し、ファイナライザに任せる | 塊ごとにあり |
| `NativePixels`（原本・出力） | 参照の数（`AddRef` / `Release`） | 返しすぎは投げる。解放済みへの `AddRef` も投げる | 解放せず、ファイナライザに任せる（static には持たない） | あり |
| `ColorPalette`（色の表） | 参照の数。中身は `NativeBlock` 2 つ | 返しすぎは**何も知らせずに無視**（`_freed` のフラグ） | `NativeBlock` 任せ | `NativeBlock` 任せ |
| （`SelectionCache` の項目） | 貸し出しの数と「外した」のフラグ（`Leases` / `Detached`） | 最後に返した側が解放 | 返さない（解放しない） | `NativeFloatBuffer` 任せ |

食い違って危ないのは次の 3 つ。

1. **中断中の扱い。** static に持つもの（`NativeBlock`）と、ファイナライザに任せるもの（`NativePixels`・プール）が
   混ざっている。後者は、アンロードより前に GC が回収すると、まだ並列で読み書きしているスレッドがいる塊を解放しうる
   （`NativeBlock` の注釈が書いている危険と同じ）。
2. **返しすぎの扱い。** 投げるもの・何も知らせずに無視するもの・他人の塊を返してしまうものがある。
3. **中断を自分で見ない型がある。** `NativeFloatBuffer` は持ち主が見るのを前提にしていて、単独で使うと守られない。

#### 3.4.2 揃え方（`NativeBuffer` の決まり）

- 持ち方は **「持ち主 1 つ」か「参照の数」の 2 つだけ**にし、どちらも `NativeBuffer`（`SafeHandle` から作る）の上に作る。
  プールの貸し出しも、借りた側に `NativeBuffer`（または貸し出しの札）を渡して、番地だけで返す形をやめる
  （返した後の札は使えなくなるので、他人の塊を返すことが起きない）。
- **返しすぎ・解放後の使用は、いつも投げる**（何も知らせずに無視しない）。製品では投げた先でログに出し、検証用のビルド定義
  （`IROCA_NATIVE_CHECKS`）では確保した場所の呼び出し履歴も出す。
- **中断中は解放しない、を 1 か所に書く。** `NativeBuffer.Release` が `CurrentThreadAborting` を見て、static の一覧に
  入れてアンロードまで持つ（今の `NativeBlock` のやり方に揃える）。持ち主の側では中断を見ない。
- ファイナライザは取りこぼしの最後の守りとしてだけ残し、ファイナライザで解放したら用途つきで記録する
  （取りこぼしを見つけるため。閉じたときの残りの報告と合わせて、0 であることをテストで確かめる）。
- `SelectionCache` の「貸し出し中・外した」は、項目が `NativeBuffer` の参照を 1 つ持ち、写す側が参照を足す形に
  置き換える（独自の数え方をなくす）。
- 移すのは 1 種類ずつ別コミット（2-2）。出力は変わらないので abcheck の一致に加え、`IROCA_POOL_POISON=1`・
  `IROCA_NATIVE_GUARD=1`・返したあとに埋めるモードで回す。

#### 3.4.3 ヒープの外に置くもの・置かないもの

決め方: **大きさがテクスチャの画素数に比例するか**で分ける。比例するものは、短い間しか持たなくても置く
（Mono のヒープはピークの大きさまで広がって戻らないので、1 回の確保でも残る）。比例しないものは置かない
（数を数える・後始末を書く手間に見合わない）。

| 区分 | 例 | どうする |
|---|---|---|
| 置く: 画素数に比例し、長く持つ | 編集中のマスク（A1）・原本と出力（済み）・選択キャッシュ（済み）・UV チャート（A4）・AI の埋め込みのキャッシュ（B4） | `NativeBuffer` / `NativeBitMask` / `NativePixels` |
| 置く: 画素数に比例し、一時的 | 書き出し（A3）・自動化 API の色替え（A6）・NDMF のマスク展開（B1）・重ね表示の作り直し（A2）・マスクの詰め直し（B3）・作業配列（済み） | プールか `NativeBuffer`。写しは書くときだけ作る |
| 置く（新しく書くとき）: 色の表の大きさ | 色の表の大きさの配列（B5、最大 16MB 前後） | 色の表の大きさは画像によっては画素数に近くなるので置く（3-12） |
| T5 に任せる（2026-10-31 に改めた: T3 へ戻した。3-13） | 旧の選択・旧の自動調整の中の配列（A5・B6・穴埋めと境界のリスト） | ~~移さない（P3 で消える）~~ T5 を外したので移す |
| 置かない: 表示の大きさで決まる | 拡大表示の切り出し・プロキシ・パネル（表示用は 384² 以下。`RecolorPreview` のパネル、`DetailPreviewView` の切り出し） | 管理配列のまま。ただし案 A のタイル（3.5）はアップロードの置き場をヒープの外に持つ |
| 置かない: 小さく固定 | ゾーンの設定・色の一覧・ヒストグラム・OnGUI の確保・文字列・デバッグの記録の見出し | 管理配列のまま（減らすのは 4-6、優先度は低い） |
| 置かない: Unity の API が管理配列しか受け取らない | 2022.3 の `LoadImage` に渡す圧縮されたファイルの中身（7.2 の 2） | 別の読み込み方で同じ画素にできなければ、T3 の例外として理由つきで残す |
| 置かない: ハーネスとの境目 | Core が `NativeArray` を使うこと | Core は `Marshal.AllocHGlobal`（`IrocaNativeMemory`）。`NativeArray` に見せるのは Infra だけ |

まだ決めていないこと:

- ~~`Code/Debug`（`DebugImaging`・`ReproDump`・`DebugCaptureContext`）は開発者だけが使う。T3 の例外にするか、ヒープの外へ
  移すかを、2-2 の前に決める。~~ **2026-10-28 に T3 の例外と決めた**（配布の zip に入らず、利用者のエディタでは
  動かないため）。`pixel_sized_managed_arrays.json` の `exempt` に理由を書いた。例外でも一覧で数え、増やさない。
- 表の大きさの数字は式からの見積もり（8 章）。フェーズ 0 の MemoryBench で測った値で、置く順（大きく長く持つものから）を
  確かめる。

### 3.5 プレビューの表示

`PreviewPipeline`（計算）と `PreviewRenderer`（GPU の表示: テクスチャ・差分のシェーダー・拡大表示）に分ける。
差分は描画のときにシェーダーで作る（1-2）。差分のシェーダーは今描いている画像の上に四角を 1 枚描いて
2 枚のテクスチャを読むだけなので、負担は小さい。代わりに、差分のジョブ・差分のテクスチャのアップロード・管理配列がなくなる。

拡大表示の作り方は 2 案あった。最初は「案 B を計測し、目安に収まらなければ案 A を最適化する」と決めたが、内蔵 GPU を
判定に入れると案 B は目安（CPU 側のメモリが増えない）を原理的に満たせないので、**案 B の試作を省いて案 A にする**
（2026-10-26 決定。7.3 の 2）。案 B の検討は記録として残す。

- **案 B（GPU に置いたまま見る）**: 確定段の出力（作業解像度または取り込み後の寸法）をまるごと GPU に置き、パン・ズームは
  描くときの UV だけで行う。縮小はミップマップ。パン・ズームの追従は原理的に遅れず、拡大表示のジョブがなくなる。
  GPU を使うことで増える負担は、描くことよりも次の 3 つ:
  1. **確定のたびのアップロード。** 4K で 64MB、8K で 256MB を CPU から GPU へ送る。メインスレッドの写しと、
     ミップマップを CPU で作るとその時間がかかる。ミップマップは GPU で作る（RenderTexture の自動生成）。
  2. **VRAM。** 変更前と変更後の 2 枚にミップマップを足すと、4K で約 170MB、8K で約 680MB。シーンビューや
     AI 提案（Sentis も GPU を使う）と取り合う。
  3. **CPU 側の写し。** 読み書きできる Texture2D は、同じ大きさの写しを Unity のメモリ（Mono の外）に持つ。
     アップロード後に写しを手放せる形（読み書きできない GPU 専用のテクスチャへ写す）にする。
- **案 A（CPU で切り出す。今の形の最適化）**:
  - 画像をタイル（例: 表示の 256 画素四方）に分けて、作ったタイルを覚えておく。パンでは新しく見えたタイルだけを作る。
  - 見えている範囲より少し外まで先読みする。
  - 範囲はそのフレームのスクロール位置から決める。古い要求は捨て、最新の要求だけを処理する。
  - タイルはヒープの外の置き場から `LoadRawTextureData(IntPtr)` で上げる（管理配列を使わない）。

**計測と判断の目安**（4K と 8K、MemoryBench と PreviewLatency に場面を足して測る）:

| 測るもの | 案 B を採る目安 |
|---|---|
| 確定 1 回のアップロードでメインスレッドが止まる時間 | 4K で 16ms（1 フレーム）以下、8K で 50ms 以下 |
| 増える VRAM | 4K で 200MB 以下、8K で 800MB 以下 |
| 増える CPU 側のメモリ（Unity のメモリを含む） | 増えない（写しを持ち続けない） |
| パン・ズーム中の描画の時間 | 今と同じか短い |
| 操作から表示までの時間（PreviewLatency） | 案 A より短い |

どれかを外したら案 A にする（目安の数字は 2026-10-26 に決定）。

**内蔵 GPU（iGPU）では VRAM がそのまま CPU 側のメモリになる。** 案 B の増分（4K で約 170MB、8K で約 680MB）は、
T3 で Mono ヒープから減らす量と同じ桁で、ほぼ帳消しになる。そこで:

- 判定は単体 GPU と内蔵 GPU の両方で行う。内蔵 GPU では VRAM の増分を CPU 側のメモリの増分として数える
  （上の表の「増えない」で判定する）。テクスチャの大きさで量は決まるので、内蔵 GPU の機械が無ければ計算で判定し、
  時間だけ単体 GPU で測る。
- 環境で方式を切り替える二本立ては作らない（保守の負担が残るため）。両方で収まらなければ案 A に一本化する。
- 案 B を試すときは、量を減らす工夫も一緒に測る。
  - 変更前のテクスチャは、差分・前後比較・「元を表示」の間だけ置く。
  - T1 がオフの間は、取り込み後の寸法で置く。

## 4. 進め方

ブランチは 0.3.0 と同じ形にする（2026-10-26 決定）: 統合ブランチ `dev-0.4.0`、作業ごとに `dev-0.4.0-<作業>` を
worktree で切る。`develop` は 0.3.x の急ぎの修正用に残し、`dev-0.4.0` へ随時取り込む。T1・T2 も 0.4.0 で出す
（0.3.2 は作らない）。

### 作業する場所（2026-10-26 に確認）

- **クラウドのセッションで回せるもの**（`scripts/cloud/setup.sh` で用意する。手順は `docs/development-setup.md` の 6 章）:
  - ハーネス・build-check・unit-run のビルド
  - golden（53 件のハッシュが Windows と完全一致した）・ソース構造検査・unit-run
  - abcheck
  - dev_safe の回帰（下の dev_safe の同期の後）
  - 視覚レビュー（比較パネルを作って 1 枚ずつ目視する。Linux ではまだ試していない）
  - EditMode テストのコンパイル（`scripts/build-check/IrocaEditorTests.csproj`。2026-10-27 から。実行は手元）

  移すだけの手順と、出力のビット一致の確認（フェーズ 0 の検査づくり・2・3・4 の大半）はクラウドで進められる。
- **手元の Windows の PC でしかできないもの**（Unity が要る）:
  - EditMode テスト・`RuntimeParityTests`・MemoryBench・PerfBench・KernelBench
  - 実機の操作と GPU の計測
  - NDMF・ML（Sentis）・MCP の各ホストでのコンパイル

  クラウドの作業は、区切りごとに手元でこれらをまとめて回す（フェーズの終わりの確認）。
- **手元でやること（フェーズ 0 の残り。2026-10-27 時点）**:
  1. 取り込む: 本体は `git fetch origin` → `git switch dev-0.4.0` → `git pull`、dev_safe は `git -C dev_safe pull`。
  2. 新しいソースの検査と golden を手元でも回す: `python -m pytest scripts/source_checks scripts/golden -q -n 0`
     （改行コードと BOM に依らない作りにしたが、Windows では初めて回す）。
  3. EditMode テスト一式: `.\scripts\Run-EditorTests.ps1`（0.3.0 のときは U2022 で 159 / 166）。2026-10-27 にクラウドで
     書いた次のテストは、コンパイルしか確かめていないので、ここで初めて動く。落ちたら、製品の振る舞いの方が正しいかを
     見てからテストを直す（振る舞いを固定するテストなので、今の製品が正）。
     - `WindowOutputParityTests`（0-2: ウィンドウの確定段 = `SessionRecolor.Apply`、書き出し = 自動化 API の PNG）
     - `OldFormatLoadTests`（0-2: v0.1.0・v0.3.0 のプリセット・セッションのファイル・レシピ）
     - `BenchSeamTests`（計測が名前で探す製品のメンバーがあるか）
     - `RecipeSyncTests`・`WindowRestoreTests`（反射をやめて直接呼ぶ形にした）
  4. 0-4 の残りは無い（2026-10-27 にクラウドで済ませた。MemoryBench・HiResSmoke の名前での反射は、基準のバージョンにも
     当てるための役目なので残し、`BenchSeams` にまとめてふだんのテストで名前を確かめる形にした）。
  5. 0-1 の基準を測る。**2026-10-27 から `.\dev_safe\scripts\run_baseline_0.4.0.ps1` 1 本で、下の全部を順に回して
     dev_safe の `Tests/Baselines/perf-0.4.0-base/` に残せる**（ケースは `make_bench_cases.py` が作る）。以下は中身の説明
     （dev-0.4.0 の今の先頭で。製品のコードは 0.3.x と同じで、変えたのは `BuildSelectionKey` を
     internal にしただけ）。1 回の起動に 1 種類ずつ:
     - PerfBench: `python dev_safe/scripts/perf_bench.py unity-cases` → `.\scripts\Run-EditorTests.ps1 -PerfCases
       $env:TEMP\iroca-perf\unity\unity_cases.json` → `python dev_safe/scripts/perf_bench.py unity-report <出力>\perf.jsonl`。
     - KernelBench: `-KernelBench`。
     - MemoryBench: 0.3.0 のときのケースの JSON（dev_safe `docs/memory-0.3.0-plan.md`）で 4K と 8K を `-MemCases`。
       2026-10-27 に足した場面（ケースに `"scenario"` を書く。`maskPaint`・`recipeBuild`・`autoTune`・`mcpRecolor`）も
       4K と 8K で 1 回ずつ。例: `{"name":"4k-mask","png":"…","zones":"…","scenario":"maskPaint"}`（steps は 3〜4 で足りる）。
     - 8K の 2 手目の遅さ: 各手の `sub`（20ms 以上の段の時間）を基準 7d2bf6f と段ごとに比べて切り分ける。ただし今の
       テストは 7d2bf6f の Code ではコンパイルできない（`WorkingResolution.Size` の引数が 465cb3c で変わった）。
       7d2bf6f の側は、19aa342 の `MemoryBenchTests.cs` だけを置いたテストのフォルダで回す（クラウドでコンパイルを確かめた）。
       今の側は今のテストで回す。同じテストの写しを両側には当てられない。
     - HiResSmoke: 8K を `-HiResCases`。
     - 結果は dev_safe の `Tests/Baselines/perf-0.4.0-base/` に、コミットの番号・PC・Unity のバージョンと一緒に置く。
  6. まだ書いていない計測: MemoryBench のメッシュの部位の右クリック（シーンにテクスチャを使うメッシュが要る）と AI 提案の
     準備とクリック（Sentis とモデルが要る）、PreviewLatency の再生（ウィンドウを表示して OnGUI を回す必要があり、
     batchmode では描かれない）。どれも手元の Unity で動きを見ながら作る。
  7. 交互 A/B の前に、基準の Code で今のテストがコンパイルできるかを `bash scripts/build-check/ab-compile.sh <基準>` で
     確かめられる（クラウドでも回る）。0-2 のテストが internal の窓口を使うので、基準は 567b0a0 以降にする。
- **手元で確かめること（フェーズ 1。2026-10-27〜。2026-10-28 に全部済み）**:
  1. ~~取り込んでから EditMode テスト一式。~~ **2026-10-28 に済み**（下の 3 と同じ回。`-Graphics` で 299 件、成功 294・
     失敗 0・スキップ 5、Unity とハーネスの一致 25 / 25。足したテストは 9 件: `DetailResolutionTests` 6・
     `PreviewDiffShaderTests` 3）。
  2. 1-1 の見た目: Max Size を元の画像より小さくしたテクスチャ（例: 4096 の画像を Max Size 2048）を開き、拡大する。
     - 「なめらか」の右に「元の解像度」が出て、ツールチップが出る。オフ（既定）は今までと同じ見え方。
     - オンにすると拡大表示が細かくなる（4096 の画素）。前後比較・「元を表示」・差分表示・マスクの重ね表示・
       「アバターの色」も同じ細かさで、位置がずれない。オフへ戻すと元の粗さに戻り、色替えはやり直さない
       （生成中の表示が出ない）。
     - 書き出した画像・シーンのプレビューは設定で変わらない。
     - ウィンドウが狭いとき、見出し行のリセットが隠れない（ズーム率の「(Ctrl+スクロール)」が省かれる）。
  3. ~~1-2 のテスト: `.\scripts\Run-EditorTests.ps1 -Graphics`~~ **2026-10-28 に済み**（上の 1。`PreviewDiffShaderTests` は
     GPU が要るので、-nographics のふだんの実行では Ignore になる）。
  4. 1-2 の見た目: `docs/release-smoke-test.md` の 51（4K と 8K で差分表示にして、パン・ズーム・スライダーのドラッグを
     激しく行う。前後比較から直接差分表示へ）。リニアのプロジェクト（VRChat のアバタープロジェクト）で、差分の黄色が
     以前と同じ色に見えること。
- **手元で確かめること（フェーズ 2。2026-10-28〜）**（1 は 2026-10-28 に済み: `-Graphics` で 306 件、成功 301・失敗 0・
  スキップ 5、Unity とハーネスの一致 25 / 25）:
  1. 取り込んでから EditMode テスト一式（`.\scripts\Run-EditorTests.ps1 -Graphics`）。新しいテストは
     `NativeMemoryLifecycleTests`（手を止めたら作業配列の空きが返る）と `TextureIOTests`（ヒープの外のまま読み書きする関数。
     別スレッドでの PNG 化を含む）。`NativePixels`・選択キャッシュ・プールの塊の持ち方を替えたので、プレビューまわりの
     テスト（`WindowOutputParityTests`・`PreviewJobTests`・`DetailResolutionTests`・`NonDestructiveTests`）も通ること。
  2. ふだんの操作で Console に `Native memory blocks were not released by their owner` の警告が出ないこと（出たら
     返し忘れの不具合）。開発者向けの設定をオンにしてウィンドウを閉じると、残りの量が用途ごとにログに出る。
     PerfView（デバッグモード）のメモリの欄に用途ごとの量が出る。
  3. 計測（任意。フェーズ 4 の終わりにまとめて取ってもよい）: `.\dev_safe\scripts\run_baseline_0.4.0.ps1` で 0-1 と同じ
     計測を回し、`Tests/Baselines/perf-0.4.0-base/` と比べる。2-1 で `recipeBuild`（8K で +1,370MB）の残る増えが
     減るはず（マスクの展開が 1/8）。ほかの場面の Mono ヒープはフェーズ 4 で減る。
- **ローカルへ戻すときの引き継ぎ（2026-10-28。クラウドで 3-7a・3-1・3-2・3-3・3-4 まで進めた時点）**:
  - 取り込む: 本体は `git fetch origin` → `git switch dev-0.4.0` → `git pull`（先頭は 3-4 の 82903e2 と、この引き継ぎの
    文書のコミット）、dev_safe は `git -C dev_safe pull`（`main` の先頭 da53edf）。どちらもクラウドに未 push の変更は無い。
  - ファイルを移したので、パッケージのフォルダに古い場所の `.meta` が残り、Unity が「`.meta` はあるがアセットが無い」と
    警告することがある（`.meta` は追跡していない）。害は無く、その `.meta` を消せば止まる。移したもの:
    `Code/Core` の `PixelProcessor.Selection`・`Highlight`・`FloodFill`・`ColorZone.Match`（→ `Selection/Legacy`）、
    `TextureSlot`・`PreviewJobProgress`・`MeshRaycast`（→ `Code/Infra`）、`Code/UI/DebugCaptureHooks.Foldout.cs`
    （→ `DebugWindowHooks.cs`）。どれも保存されるアセットから GUID で参照される型ではない。
  - 各手順の確かめ方（クラウドで回したもの。手元でも同じに回せる）: ハーネスのビルド → `python -m pytest
    scripts/source_checks scripts/golden -q -n 0` → `python dev_safe/scripts/refactor_abcheck/abcheck.py`（全モード
    1397 単位。不一致 0 を確かめてから `SKIP_VISUAL_REVIEW=1` でコミットし、本文に結果を書く）。作業配列の持ち主・返す順を
    変えたときは golden を `IROCA_POOL_POISON=1` でも回す。Unity 側のコンパイルは `scripts/build-check` の 3 つ
    （手元では Unity で開けば足りる）。
  - 次の手順は 3-5（移すだけの切り出し: 色空間・`PixelHsv`・色の表・ヒストグラム・ビット列）→ 3-7b（再着色の側を段に
    分ける）→ 3-8 → 3-12 → 3-13。3-4 では、ヒープの外のメモリの部品（`IrocaNativeMemory`・`NativeBuffer`・
    `NativeBitMask`・`NativePixels`・`NativeWorkPool`）を `Foundation/` へ移すのはしていない（計画の 3-4 の項目に無いので。
    移すならハーネス・局所プローブの取り込みと、台帳の対象外の一覧・画素数の管理配列の記録のパスも直す）。
- **手元で確かめること（フェーズ 3A の途中。2026-10-28〜）**:
  1. 取り込んでから EditMode テスト一式（`.\scripts\Run-EditorTests.ps1 -Graphics`）。3A ではテストを足していないので、
     フェーズ 2 と同じ件数（306 件、成功 301・失敗 0・スキップ 5、Unity とハーネスの一致 25 / 25）になるはず。
  2. 3-1 で自動調整の上書きの確認の文言の組み立て方を替えた。手で詳細の項目を既定から動かしたゾーンで「自動調整」を押し、
     確認のダイアログに前と同じ項目名（許容範囲・模様保持など）が同じ順で並ぶこと。
  3. 3-2 でデバッグの開閉の描画の差し込み口を替えた。デバッグモード（開発者向けの設定）で「パフォーマンス」欄が出て、
     スレッド数の指定が反映されること（`DebugCaptureHooks.ParallelismOverride` は転送役になった）。
  4. フェーズの終わりの確認（`RuntimeParityTests` 以外の MemoryBench・PerfBench・KernelBench）は 3A の残りが済んでから。
- **dev_safe の同期（2026-10-26 に済み）。**
  - dev-0.3.0 の worktree の dev_safe 複製にあった 0.3.0 の作業（基準の作り直し・ホールドアウトの入れ替え・
    `generalization_report.py` ほか）を、本体の dev_safe の `main` へ取り込んだ（d3e3e68）。`abcheck.py` の `CRASH_RC` を
    Linux でも合うように直した（869f572）。開発側へ移した 14 被写体の凍結ロジットを手元の Windows で作って足した（7957d6c）。
    `test_dark_target_brightness` の作業ファイルを追跡から外した（d5f3e72）。
  - クラウドと手元の両方で dev_safe に書くときは、片方で push してから、もう片方で pull する。
- **クラウドだけで 1 被写体のワンショットの床が落ちた件（2026-10-26 に直した）。**
  - 選択の出力は Windows と同じで、違ったのは採点の側の「GT の許容」の画素数（Windows 631,407・クラウド 537,892）。
  - 原因は測定器（dev_safe のテスト側の Python）の OkLab。float32 の `** 2.4` と `np.cbrt` の最下位ビットが OS・CPU で違い、
    0.01 の bin の境目に乗る色の bin が入れ替わっていた。`dev_safe/scripts/diag_gt_tolerance_env.py` で、入力・画素は同じで
    最初に違うのが OkLab の値だと突き止めた。float32 と float64 の違いだけでも 33 被写体のうち 11 で許容の画素数が変わる、
    計算の細かい差に弱い作りだった。
  - 直したこと（ユーザー判断で案 A）:
    - `colorspace.oklab_from_u8_portable` を足した。線形化の 256 値は `decimal` で求め、立方根は四則演算だけの
      ニュートン法で求める。Windows とクラウドで、この計算・bin の割り当て・許容の結果のハッシュがすべて一致した。
    - `gt_tolerance` の bin の割り当てをこれに替え、規則のバージョンを 2 にした。
    - 許容を使う基準（ワンショット・追加操作後・汎化の物差し）は、製品側の値（IoU・precision・recall・島・
      自動調整の値・診断）を Windows で作った版のまま残し、許容から決まる値だけを差し替えた。design IoU が動いたのは
      ワンショット 99 件中 28、追加操作後 33 件中 10、汎化の物差し 198 件中 54。
    - `holdout_eval.py` は記録に規則のバージョンを書き、前回との比較を同じバージョンの記録だけにした。見た回数はバージョンに関係なく数える。
  - **残る環境の違い**: クラウドの AI 提案の埋め込みは Linux で作るので、証拠つき自動調整の結果が Windows と数画素ずれる
    ことがある（ズームしての再推論はモデルをその場で回すため）。床の余裕の中に収まるので、テストは通る。
    ただし、AI 提案の証拠を使う基準をクラウドで作り直すと、そのずれが基準に入る。**作り直しは手元の Windows で行うか、
    今回のように製品側の値を残して差し替える。**

### フェーズ 0: 安全網と基準の計測（製品のコードは変えない）

- [x] 0-1 **基準を測る**（dev_safe に記録する）。2026-10-31 に閉じた: AI 提案は `MemoryBenchTests.Ai.cs` で測った（30 クリックで増えは一定で止まる）。メッシュの部位は 3-12 で管理配列が無くなったので測らない。PreviewLatency の再生は batchmode で描かれないので作らず、実機の手順（smoke 51）で見る。8K の 2 手目の遅さはウィンドウの場面で基準より遅くない（1,181 → 1,124ms。下のフェーズ 7 の結果）。**2026-10-27 に手元の Unity で取った**（dev_safe `Tests/Baselines/perf-0.4.0-base/`、
  まとめは同じ所の README）。手放した後も残る Mono ヒープの増えは、8K でマスクの塗り +1.6GB・自動調整 +1.9GB・
  自動化 API の書き出し +1.5GB・マスクつきのレシピのビルド +1.4GB（ウィンドウのプレビューは +0.1GB）。
  残り: メッシュの部位・AI 提案・PreviewLatency の再生（手元で作る）と、8K の 2 手目の遅さの切り分け:
  - MemoryBench: 4K と 8K で今のケースを測る。さらに次のケースを足す。
    - マスク N 層のペイントと Undo / Redo
    - マスクつきの NDMF のビルドとシーンのプレビュー
    - 自動調整
    - メッシュの部位の右クリック
    - AI 提案の準備とクリック
    - MCP の色替え

    （2026-10-27: マスクの塗りと Undo / Redo・マスクつきのレシピのビルド・自動調整・MCP の色替えは
    `MemoryBenchTests.Scenarios.cs` に書いた。シーンのプレビュー・メッシュの部位・AI 提案は手元で足す。HiResSmoke が
    シーンのプレビューを 1 回通している）
  - PerfBench・KernelBench。
  - PreviewLatency: パン・ズーム・スライダーのドラッグを決まった手順で再生できるようにして測る。
  - 0.3.0 から持ち越した速さの懸念: 8K を元の解像度で編集した 2 手目（選択キャッシュに当たる手）が基準より遅い
    （dev_safe `docs/memory-0.3.0-plan.md` の「速さの懸念」の 3。未着手）。基準を測るついでに段ごとの時間で切り分ける。
- [x] 0-2 **振る舞いを固定する EditMode テスト**（2026-10-27 に全部書き、同じ日に手元の Unity 2022 で 290 件中 274 成功・失敗 0・スキップ 16（計測用と -nographics で見られない描画）。Unity とハーネスの一致 25 / 25）:
  - ウィンドウの確定段の出力 = `SessionRecolor.Apply`（同じセッション・マスクつき）。**（`WindowOutputParityTests`）**
  - ウィンドウの書き出し = 自動化 API の PNG。**（`WindowOutputParityTests`）**
  - EditorPrefs / SessionState のキーの一覧。**（済み 2026-10-27。ソースから決まるので、Unity の要らない
    `scripts/source_checks/test_editor_prefs_keys.py` にした）**
  - ウィンドウとビューの保存されるフィールド名の一覧。`[FormerlySerializedAs]` なしで名前が変わったら落とす。
    **（済み 2026-10-27。同じく `test_serialized_field_names.py`。JSON の項目名・レシピ・コンポーネントも含めた 37 型・284 個）**
  - 古いバージョンで保存したレシピ・セッション・プリセットの読み込み結果。**（`OldFormatLoadTests`。v0.1.0 のプリセットの優先度の
    並べ替え、v0.3.0 のプリセット・セッションのファイル・レシピ、旧 bitpack のマスク。自動化 API がプリセットを並べ替えない
    今の食い違いも、4-3 で直すまで固定した）**
- [x] 0-3 **構造の検査**（`scripts/source_checks/`）（2026-10-27 に済み。今ある違反: 層の向き 25 件・層をまたぐ型 1・
  画素数の大きさの管理配列 106 件。どれも一覧に載せ、一覧は減らすことしかできない）:
  - `test_layer_dependencies.py`: フォルダ間の許可表。今の違反は一覧に載せ、一覧は減らすことしかできない。
  - `test_no_pixel_sized_managed_arrays.py`: `new (bool|byte|int|float|Color32|ulong)[…]` のうち画素数の大きさの
    もの。これも許可の一覧つきで、一覧は減らすことしかできない。
  - `test_event_subscription_symmetry` の長生きのイベントの一覧に、次の 6 つを足す: `duringSceneGui`・
    `TargetChanged`・`BeforeApply`・`OnDrawFoldout`・`OnCaptureComplete`・`OnReport`。
- [x] 0-4 **移動に弱い道具を先に直す**（2026-10-27 に済み）:
  - `tools/harness_scope.py` の `**` の扱い。**（済み d3e112c）**
  - `test_algorithm_constants` の対象をサブフォルダまで広げる。**（済み de14c1b。Core と `MaskSuggest/Ops` の中を既定にし、
    外すファイルは理由つきの一覧にした）**
  - 名前の文字列で反射して呼んでいるテストを、internal の窓口を通す形に替える（`test_selection_key_audit`・
    RecipeSyncTests・WindowRestoreTests・MemoryBenchTests・HiResSmokeTests）。**`test_selection_key_audit` は済み
    （fcf3a5a。abcheck 1397 / 1397）。RecipeSyncTests・WindowRestoreTests は d8bf8c8 で直接呼ぶ形にした。
    MemoryBench・HiResSmoke は基準のバージョンにも当てる計測なので名前で探すまま残し、`BenchSeams` にまとめて、ふだんのテスト
    （`BenchSeamTests`）で名前が今の製品にあることを確かめる（2f07a60）。**
  - dev_safe 側でハーネスの約束事を一覧にする: コマンドラインの形、`PHASE` / `SUBPHASE` / `AUTOTUNE` / `SELKEY`
    の出力、abcheck が名前で呼ぶ private メソッド。**（済み。dev_safe `docs/harness-contract-2026-10-27.md`）**
- [x] 0-5 **設計の記録** `docs/architecture.md` を書く（2026-10-27 に済み。AGENTS.md から参照する）（3 章の層・依存の決まり・メモリの持ち主の決まり）。以後のセッションはこれを正にする。
- [x] 0-6 **測定器の環境依存を点検する**（2026-10-26 の件の続き）。**2026-10-27 に済み。直す所は無かった**
  （dev_safe `docs/env-dependence-audit-2026-10-27.md`）。素朴な基準線（ΔE の球）は境目から十分離れていて、品質ゲートの
  指標もしきい値から離れている。AI 提案の推論の違いは、低解像度のロジットの符号が変わる画素が 0、汎化の物差しの製品側の
  値で最大 1.2e-5 で、採否の目安より 2 桁以上小さい。埋め込みを Windows とそろえる仕組みは作らず、基準の製品側の値は
  これまでどおり手元の Windows で作る。
  - `colorspace` の他の関数（ΔE・OkLab の L・HSV）も float32 の `np.power` / `np.cbrt` を使う。しきい値で数える所
    （品質ゲート・ΔE の球）は、境目の画素が環境で入れ替わりうる。値がどれだけ変わるかを測り、要る所は環境に依らない計算へ替える。
  - クラウドで AI 提案の埋め込みを Windows と同じにする方法（Windows で作った埋め込みを置く・推論を決定的にする）を検討する。
    T5 の採否は design IoU で決めるので、手元とクラウドで同じ数字が出ることが要る。

### フェーズ 1: 表示の 2 件（T1・T2）。今の構造の上で小さく直す

- [x] 1-1 **T1 拡大表示の解像度の設定**（2026-10-27 にクラウドでコードとテストを書いた。2026-10-28 に手元の Unity で
  EditMode テストが通り、見た目も確かめた（release-smoke-test の 52）。f6b835d）
  - 設定は `PreviewView.DetailFullResolution`（キー `Iroca.PreviewDetailFullResolution`）。各ウィンドウは描く前に
    `SyncDetailResolution` で土台を設定に合わせる。確定段が走っている間に切り替えても、受け取るときに合わせる。
  - テストは `DetailResolutionTests`。見えている範囲から切り出しを決める所は GUI の中でしか動かない
    （`GUI.skin` を読む）ので、切り出しの予約を `DetailPreviewView.ScheduleCrop` に分け、範囲を指定して呼ぶ。
  - プレビューの見出し行の「なめらか」の隣にトグルを置き、既定はオフ（2026-10-26 決定。ツールチップ必須）。この PC のいろか全体の表示の設定として
    EditorPrefs に新しいキーで持つ。表示だけの設定なので、NDMF・書き出し・自動化には効かない（以前の
    「元の解像度で編集」と違う点）。
  - オンなら `DetailSource` / `DetailOutput` は作業解像度のもの。縮めた原本・縮めた出力は作らない（その分メモリが減る）。
    オフは今と同じ。
  - 切り替えたら拡大表示を捨てて作り直す。オフへ戻すときは、色替えをやり直さず、確定段の出力から縮めたものを作る。
  - 文言を直す: `ComparisonModeTooltip` と `PeekOriginalTooltip` は「Max Size の大きさで表示」と書いている。
    マニュアル（08-preview ほか）と CHANGELOG も直す。
  - テスト: 両方の設定で、拡大表示の寸法と、変更前・変更後・マスクの重ね表示の範囲がそろうこと（EditMode）。出力は変わらない。
- [x] 1-2 **T2 差分を GPU で描く**（2026-10-27 にクラウドでコードとテストを書いた。2026-10-28 に手元の Unity で
  `-Graphics` の EditMode テスト（シェーダーと CPU の定義の一致を含む）が通り、見た目も確かめた（release-smoke-test の
  51）。c5923fc）
  - `PreviewDiffDrawer`（`Code/UI/PreviewDiffDrawer.cs`）が `Hidden/Iroca/PreviewDiff`（`Code/UI/PreviewDiff.shader`）で
    描く。IMGUI の切り抜きは Unity の GUI のシェーダーと同じ受け取り方。テクスチャの補間（Point / Bilinear）に合わせて、
    1 画素の四角か、周りの 4 画素の判定を混ぜたものにする。
  - 拡大表示の差分は、変更後の切り出しと「元を表示」と共用の変更前の切り出しから描く。差分表示の間に作り始めた
    切り出しは変更前も一緒に持ってくる。差分表示へ切り替えた直後は、その場で作る（作り直しを待たない）。
  - 切り出しの作り直しは、画像の矩形が決まった後の Repaint で、そのフレームの配置から範囲を決める。見えている範囲の外に
    画面で 96pt の余白を足す（`DetailPreviewView.CropMarginPoints`）。
  - テストは `PreviewDiffShaderTests`（シェーダーと CPU の定義の一致。しきい値の前後と暗い色を多めに）と
    `DetailResolutionTests.DiffMode_CropBringsTheSameBeforeCropAsEnsureDetailRaw`。実機の確認は release-smoke-test の 51。
  - 隠しシェーダー（`Hidden/Iroca/PreviewDiff`）: 変更前と変更後を同じ UV で読み、8 ビットの値で RGB の差の合計が
    10 を超えたら (255,220,0,160)、それ以外は透明。今の `BuildDiffPixels` と同じ定義。テクスチャを sRGB として
    読むと値が変わるので、線形で作るかシェーダーで戻す。
  - 全体は `previewTexture` と `rawPreviewTexture` から、拡大表示は切り出しと同じ範囲の変更前の切り出しから描く。
    変更前の切り出しは、今も差分表示中のジョブが作っている。それを「元を表示」と共用のテクスチャに上げる。
    切り出しの外側は全体の 2 枚から同じシェーダーで描く。
  - 消すもの: `_diffJob`・`BuildDiffPixels`・`diffTexture`・`detailDiffTexture`・`ApplyPendingDiff`・差分のための管理配列。
  - 切り出しの範囲をそのフレームのスクロール位置・倍率から決め、上下左右に少し余白を足す（小さなパンで端が粗く
    ならないように）。
  - 配布: `.shader` を `Code/UI/` に置けば追跡ファイルとして zip に入る（`Build-VpmPackage.ps1` は `Code/` の追跡
    ファイルを全部入れる）。`Shader.Find` で引く。インストーラ（unitypackage）にも入ることを
    release-smoke-test で確かめる。
  - テスト:
    - 合成した画像の組で、シェーダーの出力（RenderTexture に描いて読み戻す）が CPU の定義と一致すること（EditMode）。
      CPU の定義はテストの中にだけ残す。
    - 実機で、4K・8K の画像を差分表示にしてパン・ズーム・スライダーのドラッグを激しく行い、ずれと古い差分が
      出ないこと（release-smoke-test に手順を足す）。

### フェーズ 2: メモリの土台（T3 の基礎）

- [x] 2-1 B1: `MaskRle` に詰めたビットへ直接復号する関数を足し、NDMF のビルドとシーンのプレビューで使う
  （小さな変更で効果が大きい。最初にやる）。
  - 2026-10-28: `MaskRle.DecodePacked` と、それを使う `MaskStateCodec.ToSnapshot`（非破壊ビルド・シーンのプレビュー・
    自動化が `SessionRecolor` から通る）。bool[] を経由しないので、マスクごとの確保が 1/8（8K で 64MB → 8MB）。
    詰めたビットの配列を作る所は `MaskSnapshot.NewBits` の 1 か所にまとめた（2-3 で `NativeBitMask` に替える所。
    画素数の大きさの管理配列の一覧は増やしていない）。abcheck 全一致、`--maskcodecselftest` に古い関数との一致
    （旧 bitpack・語の境目・壊れた入力・スナップショットの組み立て）を足した。
- [x] 2-2 3.4 の `NativeBuffer`・用途つきの確保・プールの上限と縮小・返したあとに埋めるモード・閉じたときの残りの報告。
  既存の 5 通りをこの上へ移す（1 種類ずつ別コミット）。
  - 2026-10-28: 用途つきの確保と `NativeBuffer`・色の表（2e445a7）、選択キャッシュ（dbb23b3）、`NativePixels`（24f3808）、
    プールの塊と量の上限・返したあとに埋めて寝かせるモード（a2c7fc3）。どれも abcheck 全一致。手を止めて 10 秒たったら
    プールの空きを返す縮小と、返し忘れの警告・閉じたときの残りの報告（開発者向けの設定のときだけ）はその次のコミット
    （Infra。EditMode テスト `NativeMemoryLifecycleTests`）。
  - **決めたこと（3.4.2 から変えた所）**: プールへ返すのは番地（`Return(T*)`）のままにした。借りた側に札を渡す形は
    呼び出し 130 か所ほどを書き換えることになり、3-7b で画素の処理を段に分けるときに、その段の持ち物（`ZoneBuffers`）
    として入れ直す方が二度手間にならない。それまでの間の「他人の塊を何も知らせずに返す」誤りは、検証用の
    `IROCA_POOL_POISON=1` で、返した塊を寝かせて同じ番地をすぐ貸さないことで見つける（2 回目の返却が例外になる）。
- [x] 2-3 `NativeBitMask` と、RLE からビットへ・ビットから RLE への直接の符号化。
  - 2026-10-28: `Code/Core/NativeBitMask.cs`（ヒープの外・用途 Mask・参照の数・書く前に写す `Writable`）と、
    `MaskRle.EncodeBits` / `EncodeBitsIfAny` / `DecodeBits`（bool[] を経由しない。同じ値が続く語は 1 回の比較で飛ばす）。
    詰めた形への展開（`DecodePacked`）と同じ読み取りにまとめた。abcheck 全一致、`--bitmaskselftest`（bool[] を使う関数と
    同じ文字列・同じビット、参照の数と書く前の写し）。使う側（編集中のマスク・スナップショット）を移すのは 4-2 の
    `MaskWorkspace`。
- [x] 2-4 Infra の境目: `NativeArray` への変換、`TextureIO`。
  - 読む: `GetPixelData` から `NativePixels`。
  - 書く: `EncodeNativeArrayToPNG` で PNG にし、小さな置き場を通してファイルへ流す。
  - 2026-10-28: `Code/Infra/TextureIO.cs` を足した（`ReadSourceFile`・`EncodePng`・`WriteAllBytes`、ヒープの外の領域を
    `NativeArray` に見せる `NativeView<T>`。安全ハンドルの作成と解放を含む）。元ファイルをデコードできないもの（PSD など）の
    取り込み済みテクスチャからの読み込みは、`GetPixels32` が要るので呼び出し側に残した。EditMode テスト `TextureIOTests`
    （今の経路と同じ画素・同じバイト列、別スレッドでの PNG 化、置き場を通した書き込み）は 2026-10-28 に手元で通った。使う側
    （書き出し・自動化。A3・A6）を移すのは 4-3 の `ExportService`。
- [x] 2-5 PerfView に用途ごとの量を出す。（2026-10-28。用途ごとの今の量・最大・作業配列の貸し出し中と空き・返し忘れの数と、
  最大のリセット。開発者用の `Code/Debug` なのでコンパイルまで確かめた）
- 確かめること:
  - ~~`EncodeNativeArrayToPNG` を別スレッドで呼べるか~~ **呼べる**（2026-10-28。Unity 2022.3 で
    `TextureIOTests.EncodePng_RunsOnABackgroundThreadAndMatchesTheMainThread` が通った。安全ハンドルの作成も別スレッドで動いた）。
  - `LoadImage` の代わりに管理配列を使わない読み込み方があるか（Unity 6 の `ReadOnlySpan` を受け取る API、
    `UnityWebRequestTexture` など）。今と同じ画素になるときだけ替える。出力が変わり、直しても合わせられないなら
    見送り、圧縮されたファイルの中身の分は T3 の例外として残す（2026-10-26 決定）。
    → 2026-11-01: `UnityWebRequestTexture` はメインスレッドで待つと完了しないので使えなかった。PNG は自前の展開（`PngFileDecoder`。
    実物 173 枚で全画素一致）に替えた。JPG は例外のまま。
  - Mono の `FileStream.Write(ReadOnlySpan)` は管理配列へ写すので使わない。

### フェーズ 3A: Core の作り替え（T4 の Core と、Core に残る T3。出力を変えない）

各手順を 1 つ以上のコミットにする。どれもビット一致（abcheck・golden・`test_palette_parity`・`test_selection_key_audit`）。
T5 で消える部分は作り直さない（1.5）。

- [x] 3-1 `ZoneAutoTuner` が文言でなく項目の列挙を返すようにし、ハーネスのスタブを消す（Core → UI の依存をなくす）。
  入力を専用の記録にし、`IrocaSessionState` 丸ごとはやめる（T5 の自動調整と同じ窓口にするため）。中身は変えない。
  - 2026-10-28: 上書きする項目は `ZoneAutoTuner.TunedSetting`（`PreviewOverwrittenSettings`・`TuneResult.overwrittenSettings`）、
    文言は UI の `Localization.TunedSettingLabel` が付ける。入力は `ZoneAutoTuner.SessionInput`（全体設定の 2 つと
    「どのゾーンも基本の項目が既定のままか」）で、呼び出し側のスレッドで `SessionInput.From(IrocaSessionState)` が取る。
    UI と自動化がそれぞれ作っていたセッションの写し（ゾーンを全部写していた）は要らなくなった。ハーネスの `Localization`
    の代用品と、層の依存の検査の許可表の Core → UI の行を消した。結果を書き戻す `TuneResult.ApplyTo(ColorZone,
    IrocaSessionState)` はそのまま。abcheck の probe は旧と新の両方の DLL で同じ行を出すように直した（dev_safe）。
  - 2026-11-14 追記: 11-10 の点検（自-2 案 A）で全体設定を書く提案を消してから `SessionInput` は何も読まない空の型になって
    いたので、型ごと消した。`Analyze`・`AnalyzeWithEvidence` は `session` 引数を取らず、`TuneResult.ApplyTo(ColorZone)` と
    `AutoTuneService.Start`・`Run.ApplyTo` もゾーンだけを受ける（自動調整の入力はゾーンと画素・マスクだけ）。
- [x] 3-2 `DebugCaptureHooks` を Core の部分と UI の部分（開閉の描画）に分ける。
  - 2026-10-28: UI の部分を別の型 `DebugWindowHooks`（`Code/UI/DebugWindowHooks.cs`。`OnDrawFoldout` / `RaiseDrawFoldout`）に
    した（partial のままだと、フェーズ 6 で Core と UI を別の asmdef にしたときに 1 つの型にできない）。層の依存の検査の
    `SPLIT_TYPES` は空になった。
- [x] 3-3 Core でないものを外へ移す: `TextureSlot`・`PreviewJobProgress`・`MeshRaycast` は Infra へ、
  `IrocaConsts.Layout/MenuPath` は UI へ。常に true の `EnableFloodFill` を消す。
  - 2026-10-28: 3 つのファイルを `Code/Infra` へ移した（単体テストの取り込みも）。`IrocaConsts` の `Layout` と `MenuPath` は
    UI の `IrocaUiConsts` へ。Core の `IrocaConsts` にはハーネスとも共有するプレビューの寸法（`Preview`）だけが残る。
    `EnableFloodFill` は定数の true なので、旧の選択の 2 か所の条件から項を外しても出力は同じ（abcheck 全一致）。
- [x] 3-4 Foundation を切り出す: 並列度・`OpaqueAlphaMin`・`CoreMemory.ReleaseIdle`。今の名前は転送役として残す。
  - 2026-10-28: `Code/Core/Foundation/` に `CoreParallelism`（既定の並列度・手動の上書き・`Max()`）・`PixelRules`
    （`OpaqueAlphaMin`）・`CoreMemory`（`ReleaseIdle` / `ReleaseIdleInBackground`）を置いた。`PixelProcessor` の
    `ComputeDefaultParallelism`・`DefaultParallelism`・`GetMaxParallelism`・`OpaqueAlphaMin`・`ReleaseWorkBuffers*` と
    `DebugCaptureHooks.ParallelismOverride`（欄からプロパティへ）は転送役。新しく書くコード（T5 など）は Foundation を使う。
- [x] 3-5 移すだけの切り出し: 色空間（OkLab を公開し、Automation の写しを消す）・`PixelHsv`・色の表・
  ヒストグラム・ビット列・ぼかし。定数の台帳の節も一緒に移す（台帳の行は消さずに移す）。
  - 2026-10-28（手元）: 色空間は `Code/Core/Color/OkLab.cs` の static クラス `OkLab` にし（c43a7d4）、自動化の
    `TextureColorSummary` の写しを消した。写しは sRGB → 線形を `MathF.Pow`、製品の表は `Mathf.Pow`（double の Pow）で
    求めていたが、256 値すべてが .NET 8 と Unity 同梱の Mono 6.13 の両方でビット単位で同じだった（手がかりの値は変わらない）。
  - `PixelHsv`・`HsvSlot` と色の表は `Code/Core/Color/` へ移したが、`PixelProcessor` の partial のままにした（45ecb03）。
    `HsvSlot` は旧の選択の画素ループが毎画素呼ぶので、別の型へ移すと転送役を挟むか旧の選択を書き換えることになる
    （2 章の 6・7）。色の表を T5 の領域の層から使うときは、そのとき `internal` にする。色の表のファイルにあった
    無彩パスの再着色メモは、再着色の側（`PixelProcessor.Recolor.cs`）へ移した。
  - ヒストグラム（`AccumulateHistParallelRows`・`HistValueAtPercentile`）は `Foundation/Histogram.cs` の
    `Histogram.AccumulateParallelRows`・`ValueAtPercentile` に、ビット数（マスクの側の `PopCount` と混色帯の `PopCount64`
    の 2 つの実装）は `Foundation/Bits.cs` の `Bits.PopCount` 1 つにした。旧の選択の中の呼び出し 2 か所（連結成分の
    コアの分位点・選択キャッシュの鍵のビット数）は名前だけ替えた。旧の選択と旧の自動調整だけが使うヒストグラム
    （`HistogramMedian`・`PercentileBin`）は T5 で消えるので移していない。ぼかしは 3-7a で済んでいた。
- [x] 3-7a **選択と再着色の境目を決める（T5 の前提。フェーズ 3A でいちばん先に済ませたい手順）。**
  - `ProcessPixelsArrayCore` のうち、選択（照合 → 強度 → ぼかし・選択キャッシュへの保存まで）が後段へ渡している値を洗い出し、
    `SelectionResult` にまとめる。
  - パイプラインを「旧の選択」「マスクの契約（除外・含める）」「再着色の段」の 3 つの呼び出しに分ける。
  - 旧の選択は中身を書き換えずに `Selection/Legacy/` へ移す（段への分割はしない）。`ColorZone` の照合と `SelectionKey` も
    `Legacy` へ移し、ハーネスの反射呼び出しを直接の呼び出しにする。`ColorZone` はデータだけになる（照合のキャッシュは
    `[NonSerialized]` なので、移しても保存の形は変わらない）。
  - `test_zone_cache_invalidation`・`test_recolor_settings`・`test_selection_key_audit` を同じコミットで新しい場所に向ける。
  - 2026-10-28: 洗い出した結果、選択が後段へ渡しているのは**マスクを掛ける前の強度と、後段が走査する範囲（選択の画素に
    余白を足した矩形）の 2 つだけ**だった。含めるマスクの展開（`includedPx`）・スポイト色の HSV・全画像の経路か・
    混色帯モードかは、選択の出力でなくパイプラインの入力（選択も再着色も読む）。これを `SelectionResult` にし、
    `ProcessPixelsArrayCore` を `RunLegacySelection`（旧の選択）→ `ApplyMaskContract`（除外の掛け直しと含める）→
    再着色の段、の順の呼び出しにした（中身は書き換えずに移した。`PixelProcessor.Run.cs` に `RunContext`・`ZoneBuffers`・
    `SelectionResult`）。借りた作業配列は `ZoneBuffers` が持ち、ゾーンの終わりにまとめて返す（返す順は前と同じ）。
    abcheck 全一致・golden 94。
  - 2026-10-28: 旧の選択の段（`PixelProcessor.Selection`・`Highlight`・`FloodFill`・`LegacySelection`）と `ColorZone.Match.cs`、
    選択キャッシュの鍵（`BuildSelectionKey`・`ExclusionChangeKeepsMatch`・保存する「残す」のビット。`PixelProcessor.SelectionKey.cs`）を
    `Code/Core/Selection/Legacy/` へ、マスクの契約（`ApplyMaskContract` と除外・含めるの判定）を `Code/Core/Masks/` へ移した
    （宣言のまとまりを行単位で移しただけ。移す前と後で行の集まりが同じことを確かめた）。旧の選択の外も使う下回りは
    `Legacy` に置かない: ぼかし（箱フィルタの和はデコンタミも使う）は `Filters/` へ（3-5 の「ぼかし」を先に済ませた）、
    強度の範囲は `PixelProcessor.Bounds.cs`、成分別の地色の地図の切り出しは `PixelProcessor.Achroma.cs` へ。
    dev_safe の `ablation_build.py`（段を外して測る）は、差し込む先をファイル名で探すようにし、新しい置き場所へ向けた。
    - Legacy の外から Legacy を呼んでいる所（T5 で旧を消すときに替えるもの）: パイプラインの `RunLegacySelection` と
      ゾーンのループの頭の `zone.UpdateCacheIfNeeded()`、混色帯モードかの判定（`IsMixtureBandZone`）が使う
      `ColorZone.GrayModeEffectiveChromaThreshold`（旧の照合のグレーモードの境目）、旧の自動調整（`ZoneAutoTuner*`。
      照合・帯候補の判定・定数）、自動化の `UpdateCacheIfNeeded`。
  - 2026-10-28: `ColorZone.cs` をゾーンのデータだけにした。照合の定数・キャッシュの欄（`[NonSerialized]`）・`SampleCache`・
    自動調整のシミュレーション用の切り替え（`simDisableBrightForgiveness`）を `Selection/Legacy/ColorZone.Match.cs` へ移した
    （保存されるフィールドは動かしていないので、保存の形と並びは変わらない）。`Clone` のキャッシュの切り離しは部分メソッド
    （`ResetMatchCache`）にした（旧の照合を消すと呼び出しごと消える）。再着色も読む `MatchStrengthFloor`・
    `ChromaGateActivateSat` は `ColorZone.cs` に残した。ハーネスの反射呼び出しは 0-4 で無くしてあったので、この手順で
    直す所は無かった（abcheck の probe の反射は、基準と新の両方の DLL を読むためのもので、残す）。
- [x] 3-7b 再着色の側を段に分ける。
  - 先に `RunContext` / `ZoneState` / `ZoneBuffers` を入れ、段はパイプラインの順に 1 段 1 コミットで分ける
    （無彩の固め・デコンタミ・再着色の統計・混色帯・再着色の核・合成・無彩のフチ消し）。
  - 最後に残る `RecolorPipeline` は約 200 行で読めるようにし、デバッグと時間計測は段の境目の観察者にする。
  - 色の表あり・なしの二重実装は、段ごとに 1 本にできるかを KernelBench で速さを見ながら決める。
  - 2026-10-29（手元。どの手順も abcheck 1397 / 1397 一致・golden を `IROCA_POOL_POISON=1` でも通した）:
    - ゾーンをまたいで使い回す作業配列（占有率・デコンタミの 2 つ・除外フラグ・混色帯の被覆率）の持ち主
      `RunBuffers`（0eebaac。借りる時と返す順は前と同じ）と、段から段へ値を渡す `ZoneState`（0490c7f）。
    - 段 6 つ（`AchromaSolidifyStage`・`DecontamStage`・`RecolorStatsStage`・`MixtureBandStage`・`ComposeStage`・
      `AchromaFringeStage`。0490c7f〜8e1f909）と、デバッグの分岐の記録の観察者 `RecolorBranchRecorder`（f7b1953）。
      ゾーン 1 つ分の流れを `RunZone`（`Pipeline/PixelProcessor.Pipeline.cs`、約 120 行。2782ff9）にし、入口と骨組みを
      `Pipeline/`、再着色の段と下回りを `Recolor/` へ移した。
    - **決めたこと**: 段は別の型でなく `PixelProcessor` の入れ子の static クラスにした。移した本体が `PixelProcessor` の
      private の下回り（`DecontaminateAaBoundary` など 20 余り）をそのまま呼べるので、下回りを `internal` に広げずに
      済み、旧の選択（partial のまま）とも同じ形になる。段の入口で同じ名前のローカルへ展開し、本体の行は字下げ以外
      変えていない（画素ループのラムダもローカルを捕まえる今の形のまま。2 章の 6）。
    - **決めたこと**: 計測の小段の区切り（`Sp*`）は段の中に残した。デコンタミの除外フラグの充填と α 分解のように、
      段より細かい区切りを測っているため、段の境目だけにすると内訳が見えなくなる。段の時間（`Ph*`）の計上も
      今の位置のまま（段の境目と一致しないものがある: 再着色の時間は混色帯・合成・フチ消しの 3 段にまたがる）。
    - **残したこと**: 色の表あり・なしの二重実装の一本化（アンカー・領域 L・照合などの「表あり」と「画素ごと」）は
      していない。速さの確認（KernelBench・PerfBench で 5% 以内）が要り、出力を変えない作り替えの中で 1 つずつ
      試す手順になるので、3-8 以降の別の手順にする。`ProcessPixelsArrayCore` の準備の部分（入力の控え・色の表と画素の
      HSV・作業配列）も段にはしていない。
- [x] 3-8 切り出しの検証経路（`PreviewParityCache` と切り出しの処理。製品は使っていない）を消す（2026-10-26 決定）。
  ハーネスの `--ffcheck` など使う側のモードと、dev_safe のテスト・abcheck のモードも同じ時に消す。
  - 2026-10-29 朝、着手前に止めて聞いた: 消すと、dev_safe の局所プローブ（`scripts/locality_probe/Probe.cs`。拡大中の
    先出し「手順 3」の調査の道具）が動かなくなる。**ユーザー決定（2026-10-29）: 消してよい。手順 3 はやるなら T5 の後に、
    新しい選択の上で考え直す**（旧の選択で測った局所プローブは、選択を作り替えるとどのみち使えない。調べた数字は
    dev_safe の `docs/zoom_roi_study_2026-10-03.md` に残っている）。
  - 2026-10-29（手元。abcheck で HEAD と全モード一致）: Core の入口の引数（`originX`/`originY`/`fullW`/`fullH`/
    `parityCache`）・`RunContext` の原点と全体の寸法・`ZoneState.IsFullImagePath`・旧の選択の部分クロップの分岐（keep と
    閉領域の復帰の転写 `ApplyCachedKeepMask`/`ApplyCachedForcedMask`、閉領域の中性ツヤの復帰の条件）・統計の段の転写・
    `CropFullMidMap`・`PreviewParityCache`（と `ZoneRecolorStats`）・ハーネスの `--ffcheck` を消した。マスクの判定表
    （`BuildMaskIndexMap`）と照合の位置の引数は作業画像の寸法そのものになった。dev_safe は `test_detail_preview_parity.py`・
    局所プローブ・abcheck の `--ffcheck` の項目と probe の `recolor/crop`・abprobe の crop と parity を消した（98f3d62）。
  - 続けて、選択キャッシュが持っていた keep（連結成分で残した画素）と forced（閉領域のハイライトの復帰）のビット列を
    消した。どちらもキャッシュに当たったときに切り出しへ写し直すためだけのもので、3-8 の後は誰も読まない。これで
    画素数の大きさの管理配列が 2 つ（`PackPositiveBits` と復帰のビット列）減り、計測の小段 `FfKeepBits` も無くなった
    （abcheck は前のバージョンと比べられるよう、この小段の行を捨てて比べる）。
- [x] 3-12 Core に残る管理配列のうち、T5 の後も残るものをなくす: `UvChartMap`（A4）、色の表の大きさの配列（B5）。
  旧の選択・旧の自動調整の中の配列（A5・B6・穴埋めと境界のリスト）は移さない（T5 の P3 で消える）。
  - 2026-10-29（手元。どれも abcheck 1397 / 1397 一致）: B5 のうち、色の表を作るときのハッシュ表とスロット → 番号の対応
    （252e8aa）、色の表が持ち続ける色と OkLab の表（367ef40）、合成の段の色ごとの再着色の表と無彩パスの地色の
    色ごとのビン（d0d21e0）、アンカーの色ごとの数え上げ（色の数の配列と、ワーカーごとの集計。ヒストグラムの並列集計に
    ヒープの外に置く版 `Histogram.AccumulateParallelRowsNative` を足した。このコミット）をヒープの外へ移した。
    B5 で旧の選択の外に残る色の表の大きさの管理配列は無い（旧の選択の中のもの 5 つは T5 で消える）。
  - 2026-10-31（acca9b0。abcheck 不一致 0）: `UvChartMap` をヒープの外へ（A4）。地図は `NativeBuffer`、`MaskOf` は `NativeBools` を返す。
    UI はテクスチャの切り替えと閉じるときに地図を手放す。
  - **決めたこと**: `UvChartMap` は 4-2 の `MaskWorkspace` と一緒に移す。`MaskOf()` の結果は編集中のマスク（今は
    `bool[]`）へ入り、`Raster`・`Owner` は UI（メッシュの部位の右クリック・シーンのハイライト）と abcheck の probe が
    管理配列のまま読むので、先に移すと `bool[]` との写し合いが増えるだけになる（3.4 の `NativeBitMask` の置き換え先にも
    `UvChartMap.MaskOf` が入っている）。
- [x] 3-13 `Harness.csproj` の取り込みをフォルダ単位にする。dev_safe の局所プローブ（`locality_probe`）は同じ一覧を
  写して持っていて、フェーズ 2 で足したファイルが抜けたままビルドできなくなっていた（2026-10-28 に写し直した）。
  一覧を 1 か所（共有の .props など）にし、ハーネス・局所プローブ・`tools/harness_scope.py`・abcheck がそこを読む。
  - 2026-10-29（手元）: `scripts/headless-run/HarnessSources.props` に `Code\Core\**\*.cs` と `Code\MaskSuggest\Ops\*.cs` の
    2 行だけを置き、`Harness.csproj` と局所プローブが Import する。`tools/harness_scope.py`（視覚レビューのゲートの範囲）と
    abcheck の古さの判定（`**` をサブフォルダまで見る）はこの props も読み、ワークフローの承認の鮮度もこれを含めて測る。
    Core で今までハーネスに入っていなかったのは `NativePixels.cs` だけ（ハーネスは使わないが、コンパイルできる）。
    3-7b でパイプラインの骨組みを `Pipeline/` へ移したとき、dev_safe の `ablation_build.py` が差し込む
    `Code/Core/PixelProcessor.Ablation.cs` が取り込みから外れていたのも、これで戻った。
- フェーズの終わり: Unity の `RuntimeParityTests`（Mono とハーネスの一致）、MemoryBench、PerfBench、KernelBench。
- [x] 3-13 T5 を外したので、旧の選択・旧の自動調整の中の管理配列（A5・B6・穴埋めと境界のリスト）もヒープの外へ移す（出力は変えない）。
  - 2026-10-31: 自動調整の HSV グリッドと判定・証拠・除外（6080238）、混色帯のビット列（9080690）、残りの経路の読み込み（取り込み済みテクスチャ・AI の確定・MCP の調査。5de8a21）、AI の精密化の粗いグリッド（bb795a5）。どれも abcheck 1380/0。
    `pixel_sized_managed_arrays.json` に残るのはテスト・ハーネス・デバッグ用の関数と Unity の API の都合だけで、ファイルごとに理由を書いた。解像度に依らない確保（表示の大きさなど）は検査の `NOT_PIXEL_SIZED` へ分けた。
  - 穴埋めと境界のリスト（`List<int>` の起点と書き込み）は移さなかった: 件数は穴と縁の画素の数で、全部の場面の Mono の増えが 50MB 以下（フェーズ 7 の結果）に収まるので、手間に見合わない。
- 前の版の計画にあった次の手順は、T5 で旧ごと消えるのでやらない: 照合の作り直し（`ZoneMatcher`）、`ZoneAutoTuner` の
  中身の作り直し（`SelectionSimulator` など）、FloodFill と Achroma の連結成分のラベル付けの一本化。
  - 2026-11-13 追記: T5 を 0.4.0 から外した（10-31）ので、`Selection/Legacy` は今の選択そのもので、消えない。
    上の 3 つのうち、照合の作り直し（`ZoneMatcher`）と連結成分のラベル付けの一本化は、出荷前のレビュー（11-12）の
    後の整理でやる（Core のほかの整理を入れた後）。フォルダとメソッドの名前（`Legacy`・`RunLegacySelection`）の
    付け替えは、その最後に行う。
  - 2026-11-13 に入れた形: 連結成分は `Foundation/RunLabeler`、照合は `ColorZone.Matcher`（作ってから書き換えない
    スナップショット。ゾーンは設定だけを持つ）。`ZoneAutoTuner` の作り直しのうち、Verify と Evidence の数え方は
    `CountOnGrid`（格子の回り方と「不透明・除外マスクの外」の母集団の判定を 1 か所に）にまとめた。`SelectionSimulator` と
    いう別の型は作っていない（照合が `Matcher` になったので、残るのは格子の回り方だけ）。入力の専用の記録
    （`SessionInput`）と HSV グリッドのヒープの外への移動は、それより前に済んでいる（`SessionInput` は何も読まなく
    なっていたので、11-14 に型と `session` 引数ごと消した）。`MergeAnalyzed` の名前の無い数値は
    そのまま（台帳の「名前の無い小数」の表で数を監視している）。
  - 2026-11-14 に改名した（`Selection/Legacy/` → `Selection/`、`RunLegacySelection` → `RunSelection`。ファイルの
    `PixelProcessor.LegacySelection.cs` は `PixelProcessor.RunSelection.cs`）。この文書の上の記述にある旧い名前は当時のもの。

### フェーズ 3B: 選択・自動調整の再設計（T5）

設計は dev_safe の `docs/selection_redesign_0.4.0.md` が正。ここには、この計画の中での置き場所と決まりだけを書く。

- **始める時期**: P0 はフェーズ 2（メモリの土台）の後に始めてよい（新しいファイルだけで、L1 の領域の地図を作って測る）。
  P1 は 3-7a（境目）の後。P3 の UI とレシピの整理は、フェーズ 4 の Application 層（`EditingSession` など）の上に作る。
- **置き場所**: `Code/Core/Selection/Regions`・`Material`・`Decision`（3.2）。旧の段と共有しない。
- **切り替え**: P1・P2 の間は、新旧の切り替えをハーネスの引数と開発者向けの設定（EditorPrefs）にだけ持たせ、ゾーン
  （レシピ）には保存しない（P3 で旧を消すので、保存の形に残さない）。
- **採否**: 改善サイクルと汎化の物差し（`generalization_report.py`・ホールドアウト・回帰 FULL・縮小プレビュー・視覚レビュー）。
  旧の値を床にする。成功の基準は設計の下書きの 5.3。
- **P0 の判断**: 領域の純度（正解の部品が領域の和で表せるか）が低ければ、設計を見直すか、T5 を 0.4.0 から外す（7.3 の 1）。
- **P0 の結果（2026-10-31）**: ブランチ `dev-0.4.0-t5`（04f1b01。記録は dev_safe の `docs/t5_p0_regions.md`）。L1 は測る前に決めた基準を全部満たした。
  領域を単位にした design IoU の上限は開発側 33 被写体で平均 0.991・中央値 0.998・最低 0.895、旧の最良のクリックを下回る被写体は 0、
  ホールドアウト（集計を 1 回だけ見た）は中央値 0.9997。4K で 1.0〜1.6 秒・作業 186〜366MB。鍵になるのは領域の中の色の幅の上限（無いと平均 0.77）で、
  隣をつなぐ差の上限は定数 1 つでよい（統計からの推定は要らなかった）。UV の島・AI のセグメントを足す上限は、足りたので測っていない。
  陰影の線 1 本と幅の模型は、正解を教師にすれば 0.894（旧の実力 0.762）。ただしクリックだけの素朴な試作は 0.55〜0.61 で旧に届かない。
  模型は同じで教師だけが違うので、P1 の本体は「クリックから素材の色の広がりを推定する」こと。回帰テストの仕分けは dev_safe の
  `docs/t5_regression_contract_triage.md`（要判断 8 項目）。**続けるかはユーザーの判断待ち。** 提案: P1 に進み、最初の区切りで開発クリックの平均が
  0.72 に届かなければ T5 を 0.4.0 から外す（7.3 の 1）。
- **P1 の区切り（2026-10-31）**: ユーザーが上の提案で進めると決めた。**本物の経路で開発クリック 0.746（旧 0.762）なので、T5 を 0.4.0 に残す。** 未使用クリック 0.722（旧 0.743）、
  ホールドアウト 0.601（旧 0.665）で、**置き換えの基準はまだ満たしていない。** 形はテクスチャごとの素材の地図（領域の面積の分布の山と明度の谷。調整する値は 5 つ）で、クリックは素材を 1 つ選ぶだけ。
  切り替えは `IROCA_MATERIAL_SELECTION=1`（ハーネス）で、コードは `dev-0.4.0-t5` に留めている。P1 の残りは、広げすぎの改善（ホールドアウトの適合率）・許容スライダーの意味づけ・番兵の受け入れ条件・
  選択キャッシュと縮小プレビュー。同じ機会の判断: シード（Shift+クリック）は残す、地続きの別の色の検査は捨てる、不透明につながらない半透明は領域にしない。記録は dev_safe の `docs/t5_p0_regions.md`。
- **P1 の途中経過（2026-10-31）**: 本物の経路で開発クリック 0.790（旧 0.762）、未使用クリック 0.765（旧 0.743）、ホールドアウト 0.652（旧 0.665。適合率 0.660・再現率 0.965）、ΔE 球への負けは開発 27→26・ホールドアウト 17→11。
  どのアバターも −0.02 より悪くはならない（いちばん下がるアバターで開発 −0.017、未使用 −0.014）。**ホールドアウトの平均が旧に届いていないので、置き換えの基準はまだ満たしていない。** 足したのは AI 提案から作る管（提案に無い色の別部品を落とす。幅は線の彩度に比例）で、
  提案の中の領域が折れ線の区間より少なければ作らない。隣接の表のキーのハッシュ値が `a ^ b` になって衝突し、領域の多い実物のテクスチャで 38 分かかっていたのも直した（4.5 秒。結果は同じ）。
  切り替えをオンにした回帰は 1,217 件中 285 件が落ち、71 モジュール中 43 は全部通る。落ちた分の 8 割は旧の数の凍結と旧との比較で、本当の課題は縁の誤差（全ケース平均 7.03、上限 5.5。原因は未特定）。クリーム色と純白の分離はユーザー判断で仕様にした（3 案とも白い布が崩れる）。AI 提案なしのツヤのクリックは製品の経路でない（自動調整は AI が無ければ中止する）のでテストを移す。内訳は dev_safe の `docs/t5_p0_regions.md`。
  ブランチではさらに: 領域と素材の地図を原本が替わるまで使い回す、隣接の表をヒープの外へ、自動調整につなぐ（デバッグのウィンドウの切り替え。配布物に入らない）、許容のスライダーを「広さ」にする（既定では結果が変わらない）。
- **ユーザーの実機確認（2026-10-31）**: Iroca_Dev の `Code` をブランチへ向けて見てもらった。巻き込みが減った感じがする一方、ハイライトが入りにくく、許容 0 でも一部が塗られた。ハイライトの抜けは design IoU に出ないので、明部・中間・暗部の再現率を測る道具を足した（dev_safe `scripts/highlight_recall.py`。**選択を変えたらこれも見る**）。囲まれた小さなツヤを足す規則で明部 0.819 → 0.852（旧 0.832）、開発クリック 0.793、未使用 0.768、ホールドアウトは 0.652 のまま。中間（0.949、旧 0.984）と暗部（0.857、旧 0.884）は旧より低いまま。許容は画素単位で絞るようにした。その後のユーザーの評価は「アルゴリズムが進化したと言えるかと言われるとそうではない」。許容 0 は旧と同じく何も塗らないようにし、上げる側は選択につながる領域を陰影の線に近い順に足す形にした。**ユーザーの決定で T5 は 0.4.0 から外した（この文書の冒頭）。**
- **新しいコードの決まり**: 画素数に比例する配列は管理配列で作らない（2 章の 8）。定数は台帳に書き、選択・自動調整で
  調整する値は 10 個以下（設計の下書き 4.4）。
- **P3 で消すもの**: `Selection/Legacy`・`AutoTune/Legacy`・関係する定数と台帳の行・詳細設定の項目・番兵のテスト
  （仕様の文に書き直したものを除く）。レシピを開いたときの移行（戻せるものは戻し、戻せないものはダイアログ）を足す。

### フェーズ 4: エディタ側の層（T4 のエディタ側と、エディタ側に残る T3）

- [x] 4-1 移すだけ:
  - `ExportPipeline` を Infra へ移す（`TextureIO` の土台にする）。
  - `Localization` を Text フォルダへ移し、機能ごとの partial に分ける（呼び出し側は変えない）。
  - キーの一覧 `IrocaPrefs` を作る（文字列は同じ）。
  - `IrocaWindow` にある static の道具（`IsReadable`・`RecordAsSeparateUndo` など）を外へ出す。
  - `UnitRun.csproj` のパスを同じコミットで直す。
  - 2026-10-29（手元）: `Localization` を `Code/Text/` へ移した（fa5fbbd。partial に分けるのはまだ）。`ExportPipeline` を
    `Code/Infra/` へ移し、それが使っていた `IrocaWindow.IsReadable` を `TextureIO.IsReadable` にした（718c5c2）。
    層の依存の検査の既知の違反は 24 → 10 件。キーの一覧 `Code/Infra/IrocaPrefs.cs` を作り、23 ファイルの 33 か所の
    定義をそこへ向けた（文字列は同じ。`test_editor_prefs_keys.py` は一覧のファイルも読む。次のコミット）。
    `UnitRun.csproj` は移したファイルを取り込んでいないので直す所は無かった。
  - 2026-10-29（手元）: `IrocaWindow` の残りの static の道具を外へ出した。`RecordAsSeparateUndo` は
    `Code/Infra/SeparateUndo.cs` の `SeparateUndo.Record`（AI 提案のコントローラ・自動調整・レシピの読み直しが使う）、
    `EnableReadWrite` は `TextureIO.EnableReadWrite`。`MayChangeState` は UI のウィンドウだけが使うので残した。
    AI 提案のコントローラはウィンドウ（`_host`）も持っているので、層の違反の数は変わらない（4-3 の `AiSuggestBroker` で消える）。
  - 残り: `Localization` を機能ごとの partial に分ける（2026-10-29 に見送り: static の初期化子がファイルをまたぐと
    初期化の順が決まらない。分けるなら初期化子を持つ表を 1 つのファイルに残す）。
- [x] 4-2 部品を切り出す。ウィンドウは当面、切り出した部品へ転送する。順は次のとおり:
  1. `SourcePixelCache`
  2. `RecolorInput`
  3. `EditingSessionRegistry`
  4. `EditingSession`: 今の保存される `_session` を包むだけで、フィールド名は変えない。
  5. `SessionPersistence` と自動保存
  6. `MaskWorkspace`: マスクを `NativeBitMask` に替える（A1・A2・B3）。
  7. ゾーンの操作
  8. `Changed` が `previewDirty` の通知の役を引き継ぐ
  - 2026-10-29（手元）: 1 の `SourcePixelCache` を `Code/Application/` に作った（Application の層の最初のファイル）。
    `PreviewView` が持っていた原本の読み込み（元ファイルのデコード → 取り込み済みテクスチャへのフォールバック）・
    原本の画素と参照・読めなかったテクスチャの覚え・取り込み後の寸法を移した。読み直すかどうかの判断と、原本から
    導いた状態（ジョブ・キャッシュ・拡大表示の寸法の原本）を捨てるのは `PreviewView` に残した（`EnsureTrueSource`）。
    今は `PreviewView` が 1 つ持つ（ウィンドウごと）。自動調整・AI 提案・書き出しから直接使う形にするのは、
    `EditingSession`（4）が原本の持ち主になってから。
  - 2026-10-29（手元）: 2 の `RecolorInput` を作った。適用するゾーン（有効なものを並び順のまま複製）・マスク・全体設定を
    組み立てる。編集中の状態から（`FromEditing`。プレビュー・書き出し・一括書き出し）と、保存済みの状態から
    （`FromSaved`。`SessionRecolor` を通る非破壊ビルドと自動化）の 2 つの入口。一括書き出しだけゾーンを複製して
    いなかったのも同じ組み立てになった（出力は同じ）。`SessionRecolor.EnabledZoneCopies`・`CountEnabled` は
    `RecolorInput` へ移した。
    - **決めたこと**: 置き場所は計画の Application ではなく Core（`Code/Core/RecolorInput.cs`）。非破壊ビルドの土台
      （Infra の `RecipeTextureBuilder`）とその下の `SessionRecolor`（Core）からも使うので、Application に置くと層の
      向きに逆らう。組み立ては Core の型（ゾーン・`MaskSnapshot`・`RecolorSettings`・`IrocaSessionState`）だけで書ける。
    - **残したこと**: 原本の画素は入れていない。読み方が経路ごとに違う（プレビューは `SourcePixelCache`、書き出しは
      `ExportPipeline.ReadSourcePixels`（2026-10-31 に製品から無くなった）、非破壊ビルドは `TextureIO.ReadSourceFile`、自動化は自前）ので、そろえるのは
      `EditingSession`（4）と `ExportService`（4-3）のとき。
  - 2026-10-29（手元）: 3 の `EditingSessionRegistry` を作った。いろかのウィンドウが OnEnable の最初で登録し、OnDisable の
    最後で外す（閉じる途中の処理からは、まだ開いている編集として見える。型で探していたときと同じ）。ウィンドウを型で
    探していた所（`Resources.FindObjectsOfTypeAll<IrocaWindow>`。本体 8 か所・Debug 3 か所）をこれに替えた。
    非破壊ビルドの作業配列の手放し・更新の確認の再描画・自動化の AI の手放しは、UI の型を知らずに済むようになり、
    層の依存の既知の違反が 10 → 8 件になった。並びは登録した順（前は Unity が返す順）。
    - **決めたこと**: 置き場所は計画の Application ではなく Infra（`Code/Infra/EditingSessionRegistry.cs`）。Infra の
      `RecipeTextureBuilder`（ウィンドウが開いていれば作業配列を返さない）と `UpdateCheck`（ウィンドウを描き直す）が使う。
      持つのはウィンドウそのもの（Infra は UI の型を知らないので `EditorWindow` として持つ）。`EditingSession`（4）が
      できたらそれに替える。
  - 2026-10-29（手元）: 4 の `EditingSession` を `Code/Application/` に作った。ウィンドウが保存する編集状態（`_session`）を
    包むものと、原本の画素（`SourcePixelCache`）の持ち主。`SourcePixelCache` は `PreviewView` からここへ移した（読み直すか
    どうかの判断と、原本から導いた状態を捨てるのは `PreviewView` のまま）。ゾーンを id で探す・id を振るのもここへ移し、
    ウィンドウは転送する。
    - **決めたこと**: 編集状態は覚えずに、毎回ウィンドウから受け取る（`Func<IrocaSessionState>`）。ウィンドウは読み込み・
      リセット・レシピの読み直しで `_session` をまるごと差し替え、Unity は Undo とドメインリロードで書き戻すので、
      参照を覚えると古いものを指す。保存されるフィールド（`_session`・`sourceTexture`・`_boundRecipe`）はウィンドウに残す。
    - **決めたこと**: `EditingSessionRegistry` はウィンドウのまま持つ。`EditingSession` は Application の層で、Infra の
      一覧からは見えない。
    - 原本のテクスチャ・結び付いたレシピは、使う所を移すとき（5 の永続化）に足す。今は使う所が無いので入れていない。
  - 2026-10-29（手元）: 5 の `SessionPersistence` を `Code/Application/` に作った。復元の優先順（結び付いたレシピ →
    セッションのファイル → 既定）のうちレシピを決める・読む・書く所、セッションのファイルの読み書き、前回編集していた
    テクスチャの記憶、外（git など）でのレシピの書き換えの検出（同期した中身の覚え）をウィンドウから移した。
    - **決めたこと**: 編集状態の差し替え・Undo への記録・マスクの作業用バッファとの同期・利用者への通知・読み直しの予定
      （`delayCall`）はウィンドウに残す。マスクのファイルはマスクの編集（`MaskPaintView`）が読み書きしているので、
      6 の `MaskWorkspace` と一緒に動かす。
    - **決めたこと**: 自動保存の予定（編集が止まって 2 秒）はウィンドウに残す。きっかけが `previewDirty` なので、
      8 で `Changed` に替えるときに一緒に移す。
  - 2026-10-29（手元）: 6 の `MaskWorkspace` を `Code/Application/` に作り、編集中のマスクを `bool[]`（層ごと、8K で 1 枚
    64MB）から `NativeBitMask`（1 画素 1 ビット、ヒープの外、8K で 8MB）へ替えた（A1）。ブラシ・右クリックの範囲
    （`MaskRegionEdit`）は語の並び（`ulong*`）へ直接書く。重ね表示（全体・拡大）は層を複製・切り出しせず、参照を足して
    ワーカーへ渡し（`PreviewJob` の cleanup で返す）、編集側は書く前に写す（A2）。保存形式との変換・スナップショット・
    プリセット・旧形式の移行・自動調整の除外の合成もここを通る。`bool[]` の確保が 5 か所減った。
    - 2026-10-31: 下の決めたことを改めた。`MaskSnapshot` は層（`NativeBitMask`）を参照で共有し、写さない（B3 の残り）。Core の処理は語のポインタを読み、
      選択キャッシュは層の参照を持ち、編集側は書く前に写す。スナップショットは参照の数で持つ（作った側が 1 つ、ジョブは予約するときに足して後始末で返す。
      概要段から確定段へ続くときは、概要段の参照を続きへ引き渡す）。abcheck 不一致 0。メモリは 4-2 の記録の次の行。
    - **決めたこと（2026-10-29。上で改めた）**: スナップショット（`MaskSnapshot`）は `ulong[]` のまま、層から語ごとに写す（B3 の残り。Core の
      処理と非破壊ビルド・ハーネスが読む形なので、参照の共有へ替えるのは別の手順）。AI 提案・メッシュの島が作る
      「足す範囲」は一時的な `bool[]` のまま受け取る。
    - **決めたこと**: マスクを手放すのはウィンドウを破棄するときだけ（`ReleaseOverlayTextures`）。`OnDisable` は保存より
      前に後片付けを呼ぶので、そこで手放すと空のマスクを保存してファイルを消す。ドメインリロードでは `NativeBuffer` の
      後始末に任せる。
    - Core と同じ規則になっていることは EditMode の `MaskWorkspaceTests`（bool[] の変換との一致・使い回しと解放・
      書く前の写し・寸法の変更・スナップショット）で見る。unit-run の `MaskRegionEdit` のテストは語の並びを受け取る関数へ移した。
  - 2026-10-30（手元）: 7 のゾーンの操作を `EditingSession` へ移した。ゾーンの追加（空・スポイトの色から）・削除・並べ替え・
    スポイトの色の取り込み・連続領域の起点を置く・外す・詳細の調整のリセット。どれも Undo への記録と書き換えをまとめて行い、
    削除・並べ替えは記録の前後で編集中のマスクを保存形式へ書く（Undo 1 ステップでゾーンとマスクがそろって戻る）。
    編集中のマスク（`MaskWorkspace`）の持ち主も `MaskPaintView` からここへ移した（手放すのはウィンドウの破棄のとき）。
    新しいゾーンの名前の番号と初期の許容範囲は、自動化（MCP の色替え）が写して持っていたので、同じ `EditingSession.NewZone`
    を使うようにした（出力は同じ）。
    - **決めたこと**: Undo の記録先はウィンドウのまま（作るときに渡す）。テストはウィンドウの代わりに入れ物
      （`SampleUvUndoHost`）を渡して、Undo の書き戻しまで EditMode で見る（`EditingSessionZoneTests`）。
    - **決めたこと**: 画面の追従（いま直しているゾーン・ゾーン一覧の開閉）とプレビューの作り直しの合図は、呼ぶ側
      （ウィンドウ・プレビュー）に残した。合図は 8 で `Changed` に替える。
    - **残したこと**: スライダーなどの値の書き換え（`UndoHelper`）は IMGUI がその場で書くのでそのまま。プリセットの
      読み込み（4-3 の `PresetApplier`）・自動調整の適用（`AutoTuneService`）・テクスチャの切り替えとリセット（編集状態を
      まるごと差し替えるので、ウィンドウが持つ `_session` と一緒に動かす）は、それぞれの手順で移す。マスクのブラシと
      「マスクを消す」の Undo は `MaskPaintView` のまま。
  - 2026-10-30（手元）: 8 の `Changed` を作った。編集は `EditingSession.Changed(種類)` で知らせる（種類は `Content`＝ゾーンと
    設定・`Masks`＝マスクの層・`Replaced`＝読み込み・リセット・Undo/Redo・プリセット・レシピの読み直し）。ゾーンの操作は
    自分で出し、IMGUI がその場で書いた値（設定の列の変更・ゾーンのカード）・ブラシの終わり・右クリックの範囲・AI 提案・
    マスクを消す・自動調整の適用は、書いた側が出す。ウィンドウが購読してプレビューの作り直し（`previewDirty`）とマスクの
    重ね表示（`Masks`・`Replaced` のとき）へ回し、自動保存の予定（`Code/Application/AutosaveSchedule.cs`。編集が止まって
    2 秒）は直接購読する。
    - **決めたこと**: `previewDirty` の setter は体感速度の起点の記録と別ウィンドウの描き直しの合図だけにした（自動保存の合図を
      外した）。表示だけの作り直し（ソロ表示・デバッグ表示・原本の読み直し・取り込み設定の変更）は編集ではないので
      `Changed` を通さず、自動保存の予定も立てない（前は空振りの保存が走っていた）。
    - **決めたこと**: 購読するのはウィンドウ（Unity のオブジェクトで、Undo やドメインリロードで差し替わらない）。プレビュー
      （`PreviewView`）は保存される入れ物なので、自分では購読しない。
    - スポイトで位置だけを取り直して出力が変わらないとき（`ApplySample` が false）は、前と同じく知らせない（位置は次の保存で
      一緒に書かれる）。
- [x] 4-3 並んだ経路を 1 本にする（2026-10-30 に済み。AI を使う所は Sentis の無いホストで偽の AI を差して確かめた。実機の確認はユーザー待ち）:
  - `AutoTuneService`: `test_autotune_apply_single_source` を同じコミットで直す。Core の自動調整の中身は T5 で替わるが、
    流れ（証拠の待ち・適用・Undo・自動化からの呼び出し）は残るので、先に 1 本にしておく。
  - 2026-10-30（手元）: `AutoTuneService` を `Code/Application/` に作った。1 つのゾーンの流れ（位置の無いゾーンは証拠なし・
    位置があれば AI の提案を待つ・背景まで広がった提案は証拠なし・AI が無ければ中止・背景のスレッドで解析・`TuneResult.ApplyTo`
    で当てる）を `AutoTuneService.Run` にまとめ、ウィンドウ（上書きの確認・進み具合・通知・Undo・由来の記録）と自動化
    （ゾーンを順に・警告）はそれを呼ぶだけにした。手調整の判定（`ValuesIntact`・`ParamsIntact`・`UntouchedByUser`）と再現データ
    用の入力（`AutoTuneService.Input`）もここへ移した。`test_autotune_apply_single_source` は、写像を呼ぶ側をこのファイルと
    ハーネスにし、ウィンドウと自動化に直接の代入が無いことも見るようにした。
    - **決めたこと**: 解析はウィンドウの `PreviewJob` ではなく、自分で 1 本ずつつなぐ Task にした（自動化はエディタが背面だと
      `EditorApplication.update` が回らず、MCP の問い合わせで進めるので、終わりを `Advance` で見られる形が要る）。計算中の数え方
      （`NativeMemoryLifecycle.WorkStarted/WorkEnded`）と、前の解析が抜けてから次を始めるのは PreviewJob と同じ。
    - **決めたこと**: AI の有無は、モデルのファイルを直接見ずに最初の要求（`TryEnsureModels`）で決める（ウィンドウの前の
      判定は Sentis とモデルのファイル、自動化は読み込み。どちらも、無ければ同じ案内）。
    - 前と変わったこと: 自動化の除外マスクは、ゾーンごとに保存形式を展開し直さず、1 回だけ展開した `MaskWorkspace` から作る
      （ウィンドウと同じ関数。ゾーンの数だけ画素数の `bool[]` を作り直していた）。証拠の待ちで AI がエラーになったとき、
      ウィンドウは「取り消した」ではなくエラーの文言を出す。ウィンドウの進み具合は、% が変わったときだけ描き直す。
      自動化は、まだ管理配列の原本を写してから渡す（次の A6 でなくなる）。
    - 偽の AI で見るテスト（`AutoTuneServiceTests`）: 位置の無いゾーン・証拠つき（Core の解析を直接呼んだ結果と同じ）・
      背景まで広がった提案・準備中の待ち・AI が使えないとき・取り消しと届かなかった提案・手調整の判定。
  - `AiSuggestBroker`
  - 2026-10-30（手元）: `AiSuggestBroker` を作った。サービスの状態の変化を購読するのはここだけで、求めた順に受け取り先を
    積み、届いた提案をその受け取り先へ返す。右クリックの提案（コントローラ）・ウィンドウの自動調整の証拠・自動化の証拠が
    同じ列に並ぶ。自動化がウィンドウの窓口（`IrocaWindow.EvidenceChannel`）を借りる形は消した（自動化 → UI の違反が 1 つ減った）。
    元のキーはウィンドウのプレビューと同じ形なので、ウィンドウが同じテクスチャを表示していれば埋め込みは使い回す。
    - **決めたこと**: 置き場所は `Code/MaskSuggest/`（計画では Application）。右クリックのコントローラ（MaskSuggest の段）からも
      使うので、サービスの窓口（`MaskSuggestBridge`）と同じ段にした。コントローラがウィンドウとマスクの編集を知っている違反は、
      コントローラを UI 側へ分けるとき（フェーズ 6 の前）に消える。
    - **決めたこと**: 取り消し（Esc・Undo・期限切れ）では、受け取り先へ「来ない」（null）を返す。サービスの待ち行列からは選んで
      抜けないので、ほかの持ち主の要求が混ざっているときは、届いた分を捨てる（並んでいるのが自分だけなら待ち行列ごと捨てる）。
      元を切り替えるとサービスは待ち行列を何も知らせずに捨てるので、そのときも並んでいる受け取り先へ null を返してそろえる。
      右クリックは並んでいる要求を取り消して切り替え、証拠はほかの元の要求が終わるまで待つ。
    - 前と変わったこと（どれも自動化とウィンドウが同時に AI を使うときだけ）: ウィンドウのテクスチャの切り替え・ウィンドウを閉じるときに、ほかの
      持ち主の要求があればサービスを止めない（GPU も手放さない）。購読は 1 つなので、閉じたウィンドウの購読が残って提案を取って捨てる
      ことも起きない。ウィンドウの自動調整の証拠の待ちは、右クリックの提案の取り消し（Esc・Undo）と一緒には
      消えない（テクスチャの切り替え・レシピの読み直しでは前と同じく消える）。
    - 偽のサービスで見るテスト（`AiSuggestBrokerTests`）: 順番・取り消し・元の切り替え・待機中だけの要求・エラー・手放し方・
      サービスの差し替え。Sentis の無いホストでも走る。
  - `ExportService`: ヒープの外の書き出し（A3・A6）。一括書き出しをメインスレッドの外へ出すかも検討する。
  - 2026-10-30（手元）: `ExportService` を `Code/Application/` に作り、ウィンドウの「適用して保存」と一括書き出しを
    ヒープの外にした（A3）。原本（`TextureIO.ReadSourceFile`。PSD などは取り込み済みテクスチャを
    `WorkingResolution.NativePixelsOf` で）・色替え（`ProcessPixelsNative`）・PNG（`TextureIO.EncodePng`）・書き込み
    （`TextureIO.WriteAllBytes`）。単体の書き出しは、原本の画素をジョブの cleanup で、書き込まなかった PNG を discard で
    返す。管理配列の書き込み（`ExportPipeline.WriteAndImport`）は使う所が無くなったので消し、そのテストは
    `ExportService.WriteAndImport` へ向けた。出力のバイト列は同じ（`WindowOutputParityTests`・`TextureIOTests`）。
    - **残したこと**: 自動化（MCP の色替え・静的 API）の A6 は、比較画像と変化の数え方（`RecolorPreview`）が管理配列を
      読むので、まだ管理配列のまま。一括書き出しはメインスレッドのまま（進み具合のダイアログで止められる）。
      メモリの実測（MemoryBench の書き出しの山）はまだ。
  - 2026-10-30（手元）: 自動化（MCP の色替え・静的 API）もヒープの外にした（A6）。作業解像度の原本
    （`ExportPipeline.ReadWorkingPixelsNative`）・色替えした写し・元の解像度の画素（`ExportService.ReadSource`）・PNG
    （`TextureIO.EncodePng`・`TextureIO.WriteAllBytes`）。比較画像と変化の数え方（`RecolorPreview`）にポインタ版を足し、
    画素数の大きさの作業（変化のフラグ・連結成分のスタック）も `NativeBitMask`・`NativeBuffer` に置いた（配列版はポインタ版へ
    転送する。出力は同じ。ハーネスの `--previewselftest` が見る）。自動調整にも同じ原本を渡すので、写しが要らなくなった。
    - **決めたこと**: 依頼の原本は依頼が参照を 1 つ持ち、待たずに終わった依頼は `Recolor` の最後、待った依頼は仕上げと
      取り消しで返す。背景の仕上げは自分の参照を足して読み、終わったら返す（取り消しのトークンは `Task.Run` に渡さない。
      始まる前に取り消されると中身が走らず、参照を返せない）。受け取らなかった PNG はメインスレッドで手放す。
    - EditMode の `Recolor_ReturnsItsPixelsOffTheHeap_InEveryMode` が、preview・png・断った依頼・静的 API のどれでも
      画素（`NativeUsage.Pixels`）が元の量へ戻ることを見る。
    - **残したこと**: `iroca_inspect`（色の一覧と縮小画像）は、作業解像度の原本を管理配列で 1 枚読むまま（色を数えて
      縮小画像を作るだけで、写しは作らない。色替えの 3 枚より小さい）。
  - `RegistrationService`
  - 2026-10-30（手元）: `RegistrationService` を `Code/Application/` に作った。使うレシピの選び方（結び付き → 登録先のもの →
    プロジェクトにちょうど 1 つ。自動化はほかのアバターが使うレシピを流用しない）・読めないレシピの判定・登録の計画
    （`Plan`: 置き換え・コンポーネントの数・書き出した画像を差すマテリアル・共有のマテリアル・レシピのほかの使い手）・
    マテリアルを戻してコンポーネントへ足す所を 1 か所にした。ウィンドウは計画を確認画面に、自動化は警告にする。
    「ほかのアバターで使っている」の数え方が 2 通り（ウィンドウは登録先以外の部品、自動化はルートの違う部品）だったのを、
    1 つの走査（`RecipeRegistration.OtherUsers`）から導くようにした（出力・振る舞いは同じ）。
    - **残したこと**: レシピを作る・書く・Undo のまとめ方は、ウィンドウ（ウィンドウの Undo に任せる）と自動化（レシピの中身も Undo に
      記録し、ウィンドウを読み直す）で違うので、それぞれに残した。外でのレシピの書き換えの確認はウィンドウだけ（結び付きがあるのはウィンドウ）。
  - `PresetApplier`: 自動化の古い優先順位の扱いを UI に合わせる。わざと振る舞いを変えるので、別コミットにして
    CHANGELOG に書く。
  - 2026-10-30（手元）: `PresetApplier` を `Code/Application/` に作った。プリセット → 編集状態の規則（古い優先順位の移行・
    id・処理設定・マスクの写し方）を 1 か所にし、UI は `EditingSession.ApplyPreset`（Undo 1 ステップ・マスクは
    `MaskWorkspace.DecodeFrom`・`Changed(Replaced)`）で読む（出力同一、f7eed4f）。続くコミットで自動化（MCP）の
    プリセットも同じ規則にし、0.1.x の古いプリセットのゾーンの順が UI と同じになった（わざと変えた。CHANGELOG の修正）。
    - **残したこと**: 自動化でインライン JSON として渡したプリセットは、スポイト位置を外さない（ファイルから読むときは
      `PresetStore.Load` が外す）。同じテクスチャのために書いた位置かもしれないので、そのままにした。
- [x] 4-4 プレビューを `PreviewPipeline` と `PreviewRenderer` に分ける。
  - 3.5 の案 A（CPU のタイル・先読み・最新の要求だけ・管理配列を使わないアップロード）で作る。パン・ズームの追従を
    PreviewLatency で、今の作りと比べる。
  - 残る管理配列（概要段・表示用・切り出し）をなくす。
  - 再計算は当面ウィンドウの描画から進める（`EditorApplication.update` へ移すと、隠れている間の CPU の使い方と
    シーンへの反映が変わる）。
  - 2026-10-30（手元）: 計算の部分を `PreviewPipeline`（`Code/Application/`）へ移した（出力・振る舞いは同じ）。
    概要段・確定段のジョブ、ドラッグの追従と確定の待ち、選択キャッシュ・出力バッファ・確定段の出力、拡大表示の土台
    （取り込み後の寸法へ縮めた原本と出力。「元の解像度」の設定も計算の側に置いた）、原本の確保と読み直しの判断、
    Play 中の読み込みの待ち、埋め込みキャッシュのキー。ウィンドウは `IPreviewPipelineHost`（原本のテクスチャ・
    編集中の文書・ソロ表示・自動調整の入力を刈る口・再描画・デバッグの記録）を明示的に実装して渡す（Application は
    UI を使わない）。表示は `TakePendingFrame` で結果を受け取ってテクスチャへ上げ、`NoteShown` で体感速度の計測へ
    返す。原本から導いた状態を捨てたら `SourceInvalidated` で拡大表示と見た目を捨てる。拡大表示を隠した後に確定段が
    新しくなったかは、確定段の出力の番号（`FullOutputVersion`）で見る。`PreviewLatency`・`PreviewOutputBuffers` も
    `Code/Application/` へ移した。計測（MemoryBench）の名前探し（`BenchSeams`）は、`_pipeline` があればそちらの
    ジョブと出力を読む（基準の古いバージョンでは今までどおり `PreviewView`）。
  - 2026-10-30（手元）: 概要段と表示用の画素をヒープの外へ移した（C の一部）。概要段の縮小・処理の写し・表示寸法の
    変更後と変更前・縮小した入力のキャッシュ（`ProxySourceCache`）・変更前のキャッシュを `NativePixels` にし、表示へは `PreviewFrame` が
    参照を 1 つずつ持って渡す（受け取られなかった結果は次の結果が置き換えるときに返す）。縮小しないテクスチャでは、
    確定段の出力と原本をそのまま上げる（写さない）。テクスチャへは `LoadRawTextureData(IntPtr)` で上げる
    （`PreviewView.UploadPixels`。`SetPixels32` と同じ中身）。Core の縮小に書き先を渡す版
    （`BoxDownsampleInto`・`BoxDownsampleRegionInto`）を足し、配列を返す版はそこへ転送する（出力は同じ。視覚レビューの
    固定設定 174 件・ワークフロー 66 枚とも変化 0）。EditMode の `PreviewFrameTests` が、表示用の 2 枚が確定段の出力と
    原本の縮小に一致すること・縮小しないときは写さないこと・上げたものが `SetPixels32` と同じこと・閉じた後に画素が
    残らないことを見る。
  - 2026-10-30（手元）: 拡大表示を案 A のタイルにした（`Code/UI/DetailTiles.cs`・`DetailPreviewView`）。
    - 格子（`DetailTileGrid`）は倍率と土台の寸法だけで決まる。縮めて見る倍率では、元の画素 S 四方を表示の 256 画素四方
      （T。S ≒ 256 ÷ 倍率）へ面平均で縮めたものを 1 枚にし、等倍以上は元の 256 画素四方をそのまま 1 枚にする。
      見えている範囲（余白 96pt を足したもの）を覆うタイルの並び（`DetailTileRange`）を作る。
    - 縮めたタイルはキャッシュ（`DetailTileCache`。ヒープの外。変更後と変更前で 1 つずつ。1 つの格子・1 つの土台の版の分だけ
      持ち、上限 64 枚を超えたら長く使っていないものから手放す）に覚え、パンでは新しく見えたタイルだけを作る。
      出したら、周り 1 枚分を先読みする（次の切り出しを始めるときに取り消す）。等倍以上は元の画素を写すだけなのでキャッシュしない。
    - **決めたこと**: テクスチャは、タイルを 1 枚ずつ上げるのではなく、見えている範囲のタイルを並べた 1 枚にする。差分
      （変更前と変更後を同じ範囲・同じ寸法で並べる）・「元を表示」・見た目（`AppearanceRenderer.RenderRegion`）・
      マスクの重ね表示が、今までの 1 枚の切り出しのまま使えるため。タイルの並びが表示中と同じ（同じ格子・同じ範囲・
      同じ土台の版）なら作り直さず、上げ直しもしない。並べた 1 枚は `LoadRawTextureData(IntPtr)` で上げる
      （切り出しの管理配列は無くなった）。
    - 土台が替わったかは、計算の側の版の番号（`PreviewPipeline.DetailOutputVersion` / `DetailSourceVersion`）で見る
      （出力のバッファは使い回すので、同じものかどうかでは見分けられない）。
    - 格子が見えている位置に依らなくなったので、パンのたびに縮める区切りがずれて細かい模様がちらつくことも無くなった。
    - **計測**（`DetailBenchTests`。`Run-EditorTests.ps1 -DetailBench`。4K の土台、枠 650pt、60fps のコマで 24pt ずつ
      パンし、往復する。作り直しを頼んでから画面用のテクスチャへ上げ終わるまでを、体感速度の計測の拡大表示の段で測る。
      1 つ前のバージョン b0cb426 の 1 枚の切り出しと比べた。記録は dev_safe `Tests/Baselines/detail-bench-0.4.0`）:

      | 倍率（元の 1 画素が何 pt） | 前（平均 / p95 / 最大） | タイル（平均 / p95 / 最大） | 作り直したコマ |
      |---|---|---|---|
      | 0.32 | 12.7 / 18.4 / 27.9 ms | 1.0 / 5.9 / 7.2 ms | 54 → 10 |
      | 0.64 | 9.0 / 14.6 / 22.8 ms | 0.8 / 5.1 / 5.8 ms | 80 → 14 |
      | 1.28 | 1.8 / 2.5 / 17.4 ms | 0.6 / 5.6 / 5.9 ms | 80 → 10 |
      | 2.56 | 1.1 / 6.2 / 15.7 ms | 0.1 / 1.5 / 2.6 ms | 80 → 4 |
      | ズーム（段ごと） | 14.8 / 31.5 ms | 16.6 / 29.0 ms | 20 → 19 |

      パンは平均が 3〜12 分の 1、最悪のコマが 16〜28ms から 6〜7ms になった。1 回の作り直しはタイルの境目まで広がる分
      重い（倍率 1.28 で 1.5 → 5.6ms）が、ほとんどのコマで要らない。ズームは段が変わるたびに全部作り直すので変わらない。
    - **残したこと**: 拡大表示の作り直しはウィンドウの描画から進める（今までどおり）。マスクの重ね表示（等倍）は、並べた
      範囲の全体を作り直す（タイルにしていない）。
  - 2026-10-30（手元）: 表示の側を `PreviewRenderer`（`Code/UI/`）にまとめた（振る舞いは同じ）。全体の変更後・変更前の
    テクスチャと上げる処理（`UploadFrame`）、拡大表示（`DetailPreviewView`）、差分（`PreviewDiffDrawer`）、「アバターの色」の
    見た目の画像、拡大したときの補間、画像の矩形への描画（`DrawSingle` / `DrawComparison`。拡大表示・差分・「元を表示」・
    マスクの重ね表示の重ね方）を持つ。`PreviewView` はレイアウト・ズーム・スクロール・入力・目印の重ね表示と、作り直しの
    状態機械の呼び出し（`PreviewPipeline.Tick`・拡大表示の作り直し）を受け持ち、どこに描くか（`DetailPlacement`）を渡す。
    見た目のボタンと、使うかどうか（マテリアルに色の設定があるか）の判定はビューに残した。
- [x] 4-5 AI 提案の前処理・後処理・埋め込みのキャッシュをヒープの外へ移す（B4）。
  - Sentis 2.x の `Tensor<float>(TensorShape, NativeArray<float>)` と `DownloadToNativeArray` を使う。
  - Inference Engine 2.2 でも使えるか確かめる。
  - Sentis の asmdef は unsafe を許していないので、ポインタは今どおり `SamNativeOps` に置く。
  - 2026-10-30（手元）: 4-5a として、エンコーダの入力と埋め込みをヒープの外へ移した。
    - 前処理（`SamImageOps.BuildEncoderInputInto`）は書き先（CHW の float の並び）を呼び出し側が持ち、途中のリサイズの
      作業（4K の原本で横だけ縮めた 1024×4096×3 の float、約 48MB）も `NativeBuffer` に置く。配列版（ハーネスの
      `--samops-encinput`）は書き先版へ転送する（出力は同じ。視覚レビュー 174 件・ワークフロー 66 枚とも変化 0、
      `test_mask_suggest_ops` 85 件）。
    - 推論のサービスは、エンコーダの入力と埋め込み（4.2MB。全体 2 件・ズーム 4 件のキャッシュ）を `NativeBuffer`
      （参照の数）で持ち、テンソルへ渡すときだけ `NativeArray` に見せる（`SamNativeOps.FloatView`。`TextureIO.NativeView`
      の上）。読み出しは `DownloadToNativeArray` の中身（CPU では Temp、GPU では読み出しの持ち物で、次のフレームまで）を
      すぐ写す（`SamNativeOps.CopyFloats`）。キャッシュは押し出したもの・スクリプトの再読み込みの前に返す。
    - **確かめたこと**: Sentis 2.1.3（`IrocaSentisCheck`）と Inference Engine 2.4.1（Unity 6 のホストの
      ScriptAssemblies を借りた一時のビルド）の両方で型が通る。`Tensor<float>(TensorShape, NativeArray<float>)` と
      `DownloadToNativeArray` は両方にあるので、間の 2.2 にもある。推論そのものは Sentis の入った Iroca_Dev での実機確認待ち
      （EditMode のホストには Sentis が無い）。
    - **残したこと（4-5b）**: 提案のマスク（元の解像度の `bool[]`。`MaskSuggestProposal.maskBottomUp`）と後処理・精密化・
      ズームの切り出しの配列。マスクは右クリックの反映（`MaskPaintView.ApplyRegion`）と自動調整の証拠まで渡るので、
      `NativeBitMask` に替えるときはそこまで一緒に直す。デコーダの出力（低解像度のロジット 1MB）は配列のまま。
  - 2026-10-30（手元）: 4-5b として、提案のマスクと後処理の作業をヒープの外へ移した。4-5 は済み。
    - 提案のマスク・後処理の結果は `NativeBools`（`Code/Core/`。1 画素 1 バイトの真偽、参照の数）。塗りつぶし・距離変換を
      画素ごとに読み書きする後処理が速く書けるよう、ビットには詰めない（長く持つ編集中のマスクは `NativeBitMask` のまま）。
    - `SamMaskRefine`・`SamMaskPostprocess`・`SamZoomOps` はポインタ版を本体にし、配列版（ハーネスと MemoryBench）は
      転送する。中の作業（精密化の切り出しのマスク・1024² の拡大の中間・クリックの成分を探す窓）は作業配列のプールから
      借り、切り出した画素（ズーム）は `NativePixels`。出力は同じ（視覚レビュー 174 件・ワークフロー 66 枚とも変化 0、
      AI 提案の後処理の回帰 99 件）。
    - **決めたこと（持ち主）**: 提案（`MaskSuggestProposal.mask`）の範囲は、受け取り先が受け取りの間だけ使い、
      `AiSuggestBroker` が受け取り先を呼んだ後に返す。サービスは、受け取られなかった提案・ズームの第 2 段を回す間の
      第 1 段の結果（粗マスクと切り出し）を自分で持ち、配信・退避・取り消しで返す。読むジョブは自分の参照を足す。
    - 右クリック・AI 提案の反映は `MaskPaintView.ApplyRegion(NativeBools)`・`MaskRegionEdit.Apply(bool*)`。マスクの
      解像度が提案と違うときの転写（`TransferCoverage`）も書き先を渡す版にした。
    - **残したこと**: 自動調整の証拠は、旧の解析（`ZoneAutoTuner`）が配列で受け取って持つので、境目で写す（T5 の新しい層で
      置き換える。3.4.3）。マスクの解像度が原本と違うときの AA の掛け直しは `GetPixels32` のまま（今は原本の解像度で
      マスクを持つので、ほとんど通らない）。推論の実機確認は Iroca_Dev で行う。
- [x] 4-6 OnGUI の細かい確保（毎フレームの `new GUIContent`・プレビューの要求ごとの LINQ）を減らす。優先度は低い。
  - 2026-10-31: コントロールへ渡してその場で読ませる `new GUIContent` 約 130 か所を、使い回しの `TempContent.Of`（`Code/Infra/TempContent.cs`）へ替えた。持ち続ける相手
    （GenericMenu・ShowNotification・titleContent・配列）は替えない。言語の切り替えと AI 提案の粒度の `GUILayout.Toolbar` の配列は言語ごとに 1 回だけ作る。プレビューの要求ごとの LINQ も外した。
    起動中の Iroca_Dev で実際に描いてエラー 0（`RepaintImmediately`）。**確保の減りは小さい**: 替えた後でウィンドウの 1 回の描画（Layout と Repaint）は約 39KB の確保が残る（ゾーン 1 つ）。
    替える前の値は測っていない。GUIContent 1 個は 48 バイト前後と見込むので、確保が減ったとしても 1 割に届かない。残りの内訳は調べていない（`GUILayout.Width` の配列や Unity のレイアウトの項目が考えられる）。これ以上は優先度が低いのでやらない。

### フェーズ 5: Undo の作り直し（0.4.0 に入れる。2026-10-26 決定。2026-10-31 に済み）

- [x] 文書を `HideAndDontSave` の ScriptableObject に移し、Undo の対象にする。ズームなど表示の状態が巻き戻らなくなり、
  `s_viewState*` の回避が要らなくなる（`UndoRestoreSignalTests` が ScriptableObject を対象に使っているので確かめられる）。
  - 2026-10-30（12281b1）: `IrocaEditingDocument`（`Code/Application/`）。ウィンドウの `sourceTexture`・`_session`・`_boundRecipe` は
    保存される名前を保つためのミラーとして残し、保存の直前に文書の中身を指し直す（写さない）。文書が無いとき（起動後・0.3.x から
    入れ替えた直後）はミラーから作る。ウィンドウのコードがミラーを使っていないことは `test_window_document_mirror` が見る。
  - **決めたこと**: いま直しているゾーン（`activeMaskTarget`）は表示の状態として巻き戻さない。番号で持つので、描く前に id を覚え、
    ゾーンの並びが戻ったら同じゾーンを指し直す（消えたら、ゾーンを消したときと同じ規則）。
  - ウィンドウを閉じたら文書の Undo も消して破棄する（押しても何も起きない Ctrl+Z が残らない）。
- [x] マスクの履歴は版の番号だけを保存し、中身はヒープの外の RLE の履歴に持つ（B2 の、Undo のたびの base64 文字列の
  読み直しがなくなる）。
  - 2026-10-31: `MaskHistory`（`Code/Application/`）と `IrocaEditingDocument.maskRevision`。操作は
    `EditingSession.RecordMaskEdit`（Undo に記録）→ 書き換え → `CommitMaskEdit`（新しい版）。Undo の後は `RestoreMasksAfterUndo` が
    番号の変わったときだけマスクを戻す（スライダーの Undo でマスクに触らない）。文書の `session.maskState` はいつも空で、保存のときだけ
    `EditingSession.ToSaveState()` が文字列を作る（ゾーンは写さない）。RLE は `MaskRle.EncodeBitsNative` / `DecodeBitsNative` /
    `MatchesBits`（`--bitmaskselftest` が保存形式のバイト列と同じことを見る）。
  - **決めたこと**: 変わっていない層は前の版と同じ塊を共有する。どの層が変わったかのフラグは持たず、全層を符号化してバイト列を比べる
    （10-21 に「変わったマスクだけ変換」をやめたのと同じ理由で、フラグの立て忘れが履歴の食い違いになるため。符号化は十分速い）。
  - **決めたこと**: 履歴の上限は 256MB。超えたら古い版から手放し、そこへ Undo したらマスクを変えずに知らせる（`NotifyMaskUndoTooOld`）。
    版の番号は時刻から作る（再読み込みで履歴が空になっても前の番号と重ならない）。新しい編集で、やり直しの分の版を手放す。
  - **計測**（`-UndoBench`。4K、ゾーン 4 つ。左が 10-21 の 0.3.0 の作り、右が今。単位 ms。マスクは「ふつう 3.2 万字 / 多い 269 万字」）:

    | 場面 | 前 | 今 |
    |---|---|---|
    | スライダーを離したとき | 0.15〜0.4 / 12〜24 | 0.04 / 0.06 |
    | ブラシの押し始め | 同上 | 0.03 / 0.07 |
    | ブラシを離したとき（履歴へ記録） | 測っていない（全層の文字列化） | 1.0 / 20 |
    | Undo・Redo（マスクが変わるとき） | 同上 | 1.0 / 8.7 |
    | Undo（スライダー） | 同上 | 文書の書き戻しだけ |

    前の 0.15〜24ms は「押し始め・離したとき・Undo」をまとめて測った値（10-21 の記録）。15 ストロークの履歴の量は、ふつうで 193KB、
    多いで 9.7MB。Mono のヒープの文字列はストロークのたびに作らなくなった（残るのは自動保存のときだけ）。
  - **残したこと**: 保存のたびの文字列（自動保存・閉じるとき。`ToSaveState`）は Mono のヒープに一時的に作る。保存形式が文字列だから。
    大きさは RLE の量で、画素数に比例しない。
  - **メモリの実測**（2026-10-31。基準 10-27 と同じケース。記録は dev_safe `Tests/Baselines/perf-0.4.0-phase5`。ホストは ifx で基準と違う）。
    手放した後も残る Mono ヒープの増え（4K / 8K、MB）: マスクの塗り +553 / +1,558 → +112 / +383、レシピのビルド +257 / +1,370 → +25 / +175、
    自動化の書き出し +456 / +1,451 → +49 / +95、自動調整 +730 / +1,851 → +337 / +977（残りは旧の自動調整の配列 A5。T5 で消える）、
    ウィンドウ +80 / +112 → +0 / +31。T3 の条件（4K と 8K でほぼ同じ）にはまだ届いていない。マスクの塗りの残りは切り分けていない
    （候補は `MaskSnapshot` の `ulong[]`。B3 の残り）。AI 提案の場面は MemoryBench にまだ無い（0-1 の残り）。
    - 2026-10-31、B3 を直した後（dev_safe `Tests/Baselines/perf-0.4.0-b3/`）: 残る増え（4K / 8K、MB）はマスクの塗り +25 / +175、レシピのビルド +25 / +63、
      自動化の書き出し +49 / +47、ウィンドウ +0 / +31、自動調整 +377 / +1,160（旧の自動調整の配列 A5。T5 で消える）。Mono の最大は塗り 819 / 1,013、ビルド 875 / 805、書き出し 866 / 912、
      ウィンドウ 806 / 829 で、**自動調整を除いて T3 の条件（4K と 8K でほぼ同じ）にほぼ届いた。**
      訂正: `window` の場面は `24f3808` 以降ベンチの中で 1 回目に落ちていて、フェーズ 5 の +0 / +31 は 1 回分の数字だった（ベンチを直して 6 回分で測り直し、同じ値）。
- [x] **スクリプトの再読み込みをまたいだ Undo は今と同じに保つ。** 再読み込みの前に一時ファイル（`Library/Iroca/MaskHistory/`）へ退避して
  読み戻す。退避できなかったときは `MaskFileStore` の最新の状態のままで、前の版へ Undo したときに知らせる。
  - **2026-10-30 に実験で確かめた今の振る舞い（Unity のバージョンで違う）**: Unity 2022.3.22 は、再読み込みのときにスクリプトのオブジェクト（ウィンドウ・
    ScriptableObject）を対象にした Undo を捨てて、シーンの物の Undo だけを残す（0.3.x でも、再読み込みの前のいろかの編集は Ctrl+Z で
    戻せない）。**Unity 6000.0.67 は残す**（0.3.x でもマスクごと戻せるはず）。Play の前後も同じ。最初に 2022.3 だけを見て「退避は要らない」と
    判断して計画を直したが（c116389）、Unity 6 でシナリオを回して誤りと分かり、退避を作った。
  - `MaskHistory.SaveTo` / `LoadFrom`（共有の塊は 1 回だけ書く。読むときはラン列の形を確かめる）。ウィンドウが `beforeAssemblyReload` で書き、
    `OnEnable` で読んで消す（起動後の最初の有効化なら、落ちたときの残りなので読まない）。2022.3 では読み戻しても使わないが、Unity のバージョンで分けない
    （ふつうは数百 KB で、経路を 1 本にする方が確かめやすい）。
  - 守ることは `scripts/editor-tests/UndoReloadScenario.cs`（`Run-EditorTests.ps1 -UndoReload`）で固定した: 編集内容が失われない、記録が残るバージョンでは
    前の編集をマスクごと戻せる、捨てるバージョンでは空振りの Ctrl+Z で何も変わらない、その後の編集は取り消せる。テストランナーの中と batchmode の 2022.3 では
    シーンの物の Undo も含めて履歴が空になるので、ランナーなし・画面ありで回す。**2022.3 と Unity 6 の両方のホストで回す。**
- [x] 利用者の作業状態の保存と復元に直接かかわるので、他のフェーズより確かめることが多い。PersistenceTests・
  WindowRestoreTests・SampleUvUndoTests・SeparateUndoTests・UndoRestoreSignalTests・UndoBenchTests に、
  再読み込みと Play をまたぐ場面を足す。
  - 2026-10-31: 再読み込みと Play をまたぐ場面は `UndoReloadScenario`（`-UndoReload`）。ふだんの Undo は `WindowUndoTests`・`MaskHistoryTests`。
    実機の確認は `docs/release-smoke-test.md` の 53。

### フェーズ 6: asmdef で固める（0.4.0 に入れる。2026-10-26 決定）

- `com.yukkuri-aoba.iroca.Editor.Core`（Core と MaskSuggest/Ops。unsafe 可）と
  `com.yukkuri-aoba.iroca.Editor.Services`（Infra・Application・Text と MaskSuggest の UI でない部分）を足す。
- `com.yukkuri-aoba.iroca.Editor` は UI と Automation のまま残す。ウィンドウの型の識別子（利用者のレイアウトに保存される）・
  `-executeMethod`・MCP / Debug の asmdef の参照を変えないため。NDMF と Sentis は Services を参照する。
- `InternalsVisibleTo` を足す。`DebugCaptureHooks` の分割は 3-2 で済ませておく。EditorTests の asmdef にも参照を足す。
- **`scripts/build-check` を asmdef ごとの csproj（ProjectReference つき）にする。** これをしないと CI は境目を見ない。
- NDMF・ML（Sentis）・MCP の各ホストで、Unity の batchmode でコンパイルを確かめる。
- 2026-10-31（手元）: 上のとおりに分けた。Core の asmdef は `Code/Core`（`Code/MaskSuggest/Ops` は asmref）、Services の asmdef は `Code/Application`（`Infra`・`Text`・`MaskSuggest` は asmref）。
  AI 提案のウィンドウに描く部分（`MaskSuggestController`・`MaskSuggestSection`）は UI へ移した。層の検査の既知の違反は 7 → 2 件（残りは `IrocaAutomation` がウィンドウを読む所で、同じアセンブリの中）。
  層とアセンブリの対応も検査する（`test_every_source_is_in_the_assembly_of_its_layer`。asmref を忘れると本体のアセンブリに入って境目が消えるので）。
  `scripts/build-check` は同じ境目で分け、参照を推移させない（`IrocaAssembly.props`）。`IROCA_NDMF_PRESENT` 以外の define は Services だけに置いた。
  検証: abcheck 1,380 件一致。Iroca_Dev（NDMF・Sentis・MCP・Debug が入っている）で実際にコンパイルしてウィンドウの描画エラー 0。2022.3 の EditMode は GPU あり 389 中 377 成功・失敗 0、GPU なし 364 成功・失敗 0。
  Unity 6（Inference Engine）は 373 中 339 成功・失敗 1 で、失敗の `IsFullResolution_PngOver8192ShrunkOnImport_IsFalse` は GPU なしのときだけ（GPU ありは通る。8192 を超えるテクスチャを作れない）。分割の前から落ちていたかは確かめていない。

### フェーズ 7: 仕上げとリリース

- [x] 許可の一覧が 0 になった検査は、一覧なしの決まりにする。2026-10-31: 層の検査の例外を無くした（8bf470b。自動化はウィンドウを `EditingWindows` 経由で使う）。`KNOWN_VIOLATIONS`・`SPLIT_TYPES` を消した。画素数の配列の一覧は 0 にならないので、理由つきで残る。
- [x] （2026-10-31。実地確認は 51・52・55）文書を直す: `docs/testing-architecture.md`（パス）・`docs/algorithm-constants.md`（ファイルの節）・
  `docs/development-setup.md`・`docs/architecture.md`、マニュアル、CHANGELOG、`docs/release-smoke-test.md`
  （差分の追従・解像度の設定・メモリの確認を足す）。
- [x] 0.3.1（`v0.3.1` タグ）と abcheck で比べる。わざと変えたもの以外は一致すること。T5 は出力を変えるので、
  この比較は T5 の P1 を `dev-0.4.0` へ入れる前（フェーズ 3A・4 の区切り）に行い、結果を残す。
  - 2026-10-31（b30c3a6、フェーズ 6 の後）: 0.3.1 と今で 1,380 件中 226 件が不一致。切り分けると、0.3.1 → `d53c660` の直前は 1,380 件一致、`82f6788` → 今も 1,380 件一致。
    **不一致は全部「基準色の自動補正」の 2 コミット（`d53c660`・`82f6788`。CHANGELOG に書いた、わざとの変更）によるもので、フェーズ 3〜6 の作り替えは出力を変えていない。**
    T5 を `dev-0.4.0` へ入れた後は、この比較は使えなくなる（出力がわざと変わるので）。
- [x] フェーズ 0 の基準と、メモリ・速さ・表示までの時間を比べて CHANGELOG に書く。2026-10-31: 結果は dev_safe `Tests/Baselines/perf-0.4.0-t3/README.md`。
  残る Mono の増えは 8K で +1,370〜1,851MB → +31〜32MB（どの場面も 4K と 8K でほぼ同じ。T3 の条件を満たす）、8K の一番高い所は約 15〜20% 減。AI の 30 クリックは +129〜131MB で止まる。
  PerfBench は 5% を超えて遅くなった所が無い（既定の並列度で 2〜15% 速い）。KernelBench は基準のバージョンと交互に回して差が無い。
- [x] リリース前の点検で見つけた不具合を直す。2026-10-31（ad6ad05 の後の 21 コミット）: コードを読んで洗い出し、AI の CPU 落ち・MCP の後の作業配列・狭いウィンドウのシーンの色・
  外での上書きの読み直し・同名 PNG の確認・アバターの外の登録・塗っている途中の Esc・プリセットでない JSON・縦横比の変わる拡大表示・AI エラーの後の自動調整、編集内容が消える経路（読めなかったことを示すフラグ・
  履歴に無い版・`.orphan`・レシピの結び付き）、Undo と自動調整、MCP の頼み直しと `.meta`、書き出し中の再読み込みなど。Core は変えていないので出力は同じ。
  検証: 2022.3 EditMode 418 件中 390 成功・失敗 0、Unity 6 402 件中 365 成功・失敗 0、シナリオ -UndoReload は両方で失敗 0、Sentis のホストの推論（GPU あり）成功、golden・source_checks・unit-run 280 件成功。
  実機で見るものは `docs/release-smoke-test.md` の 56〜61。MemoryBench は最後に強制的に返す（`ReleasePools`）ので、製品の経路で返らない分は見えない。

## 5. 終わったと言える条件

| # | 条件 |
|---|---|
| T1 | トグルがあり、ツールチップがある。オンにすると、元が 4096・Max Size が 2048 のテクスチャを拡大したとき 4096 の画素で見える。オフは今と同じ。出力は変わらない |
| T2 | 差分は表示中の 2 枚から描画のときに作る（別のジョブで作る差分が残っていない）。4K・8K で、激しいパン・ズーム・スライダーのドラッグの間も、古い差分や位置のずれた差分が出ない（実機の手順で確認） |
| T3 | `Code/**` に、画素数に比例する管理配列の確保が無い。例外は一覧に理由つきで書いたものだけ（7.2 の 2 で残すと決めた場合の、2022.3 の `LoadImage` に渡す圧縮されたファイルの中身など）。MemoryBench で、Mono ヒープの最大値が 4K と 8K でほぼ同じ（テクスチャの大きさに比例しない）。ウィンドウを閉じたら、ヒープの外の量が開く前に戻る |
| T4 | 依存の向きが検査（または asmdef）で守られ、違反の一覧が 0。パイプラインが段を順に呼ぶ約 200 行で読める。色替えの入力の組み立て・自動調整・登録・書き出し・プリセットの読み込みがそれぞれ 1 本。Core に UI と UnityEditor の参照が無い |
| T5（0.4.0 から外した。再開するときの基準） | dev_safe の設計の下書きの 5.3: 汎化の物差しで旧以上（アバター別で −0.02 を超える悪化なし）、ホールドアウトで旧以上、2 トーンの髪の別色が塗り分けられ同じ色の別部品は一緒に塗られる（画で確認）、製品の契約のテストは全部通る、選択・自動調整の定数が約 160 → 40 以下で調整する値は 10 個以下、4K のプレビュー・自動調整が旧と同程度以下。旧の選択・旧の自動調整のコードが残っていない |
| 共通 | T3・T4 のコミットでは、わざと変えたもの以外の出力が 0.3.1 とビット一致（T5 を入れる前に確かめる）。PerfBench・KernelBench で 5% を超えて遅くならない。表示までの時間は同じか短い |

## 6. 危ないところと手当て

| 危ないところ | 手当て |
|---|---|
| 保存されるフィールド名を変えて、利用者の作業状態が消える・レシピを空で上書きする | 0-2 のフィールド名の固定テスト。`EditingSession` は今の `_session` を包むだけにし、中身の名前は変えない |
| Mono と .NET 8 で浮動小数の結果が違う（式を別のメソッドや入れ物へ移したとき） | `RuntimeParityTests` をフェーズ 3 の手順ごとに回す（ハーネスの一致だけでは足りない） |
| 作り替えで Mono の Debug 最適化のときに遅くなる | 2 章 6。KernelBench・PerfBench をフェーズの終わりに回す |
| 早めに手放していたメモリを手放さなくなり、8K の最大量が増える | `ZoneBuffers` の手放す所を今と同じにする。MemoryBench の 8K で確かめる |
| プールの貸す順が変わって、書く前に読む所が表に出る | 毒入れ・ガード・返したあとに埋めるモードで回す |
| 色の表あり・なしの片方だけを移して食い違う | 段ごとに両方を同じコミットで移す。`test_palette_parity` |
| dev_safe の約束事（ハーネスの出力の形・private メソッドの名前）を知らずに壊す | 0-4 で一覧にしてから動かす |
| 手順ごとにハーネスの DLL が変わり、キャッシュが冷えて回帰（約 7 分半）と abcheck（約 8 分）が毎回かかる | 移すだけの小さな手順はまとめて検証してよい（コミットは分けたまま、検証は数コミットごと）。ただし段の分割（3-7）は 1 段ごとに検証する |
| asmdef の境目は、任意のパッケージ（NDMF・Sentis・MCP）が入ったホストでしか確かめられない | フェーズ 6 で 3 つのホストの batchmode コンパイルを手順にする |
| 定数を移して台帳の由来の記録が消える | 台帳の行は消さずに移す。`test_algorithm_constants` の対象をサブフォルダまで広げる（0-4） |
| 長い作業の間に 0.3.x の修正が必要になる | `develop` で直して `dev-0.4.0` へ取り込む |
| T5 の P0 で領域の純度が足りず、設計が成り立たない | P0 の数字で続けるかを決める（7.3 の 1）。続けない場合も、T1〜T4 は単独で出せるように、T5 の変更は `dev-0.4.0-t5` のブランチに留め、P1 の採用が決まるまで `dev-0.4.0` へ入れない |
| T5 と 3A が同じファイル（パイプライン）を同時に触ってぶつかる | 3-7a（境目）を先に `dev-0.4.0` へ入れてから T5 の P1 を始める。T5 は新しいフォルダだけを触る |
| 旧の選択の段が守っていた細部（縮小プレビューでの効き・継ぎ目・灰のツヤ・塗り残しの点）を新方式が落とす | 設計の下書きの 5.2: 番兵のテストを「何を守っていたか」の仕様の文に書き直し、新方式の受け入れ条件にする（P0 で仕分ける） |
| 旧レシピの見た目が変わる・詳細設定が消える | 設計の下書きの 4.5: 戻せるものは戻し、戻せないものはゾーンごとの一覧のダイアログで知らせる。CHANGELOG とマニュアルに書く |

## 7. 決めること

### 7.1 決まったこと（2026-10-26）

1. T1 の設定は、見出し行の「なめらか」の隣のトグル。既定はオフ（ゲームに出る大きさ）。
2. ブランチは `dev-0.4.0` を統合ブランチにする（0.3.0 と同じ形）。
3. T1・T2 も 0.4.0 で出す（0.3.2 は作らない）。
4. フェーズ 3 の間は、アルゴリズムの改善を止める。
5. Undo の作り直し（フェーズ 5）を 0.4.0 に入れる。
6. asmdef の分割（フェーズ 6）を 0.4.0 に入れる。
7. 切り出しの検証経路（`PreviewParityCache`）を消す。
8. 拡大表示は案 B（GPU に置いたまま見る）を計測し、目安に収まらなければ案 A（CPU の切り出し）を最適化する。

### 7.2 続けて決まったこと（2026-10-26）

1. 案 B を採る目安の数字は 3.5 の表のとおり。内蔵 GPU では VRAM が CPU 側のメモリになることを判定に入れる（3.5）。
2. 書き出しの読み込みの管理配列は、別の読み込み方で今と同じ画素になるときだけ替える。出力が変わり、直しても
   合わせられないなら見送る。
3. 並べ方: 0 → 1 と 2 を並行 → 3 と 4（4-1〜4-3）を並行 → 4-4・4-5 → 5 → 6 → 7。3 と 4 は触るフォルダが違うが、
   ハーネス・テスト・台帳は両方が触るので、そこを触る手順の前に互いに連絡する（`ListAgents`）。
4. わざと変わる振る舞いは次の 2 つだけ（作り替えの範囲では、これ以外は変えない）。
   - MCP で古いプリセットを読み込んだときのゾーンの順を UI に合わせる（不具合の修正）。
   - Undo / Redo でズーム・スクロール・開閉の状態が巻き戻らなくなる（フェーズ 5）。
5. この文書は公開リポの `docs/` に置いたままにする。

### 7.3 T5 を組み込んで決まったこと（2026-10-26）

1. T5 を 0.4.0 に含める。P0 の結果で続けるかを決め、続けない・長引く場合は、T1〜T4 とフェーズ 5・6 だけで 0.4.0 を出す。
   T5 は P1 の採用が決まるまで別のブランチ（`dev-0.4.0-t5`）に留める。
2. 拡大表示は、案 B（GPU）の試作を省いて案 A（CPU のタイル）にする。
3. 並べ方（7.2 の 3 を改める）: 0 → 1 と 2 を並行 → 3-7a（境目）を最初に → 3A の残り・4-1〜4-3・T5 の P0〜P2 を並行 →
   4-4・4-5 → 5 → T5 の P3 → 6 → 7。T5 の P0 はフェーズ 2 の後ならいつ始めてもよい（新しいファイルだけを触る）。

## 8. まだ確かめていないこと

- この計画の最初の版は、dev_safe と Unity の無い環境でソースを読んで作った。その後クラウドに検証の環境を作り、
  golden・abcheck・dev_safe の回帰は回した（4 章の「作業する場所」）。実機の挙動（Unity が要るもの）は確かめていない。
- 調査の数字（行数・引数の数・確保の大きさ）は 2026-10-26 の develop（6f93f0e）のもの。確保の大きさは式から
  見積もったもので、測ったものではない（フェーズ 0 で測る）。
- Unity の API で確かめること:
  - `EncodeNativeArrayToPNG` を別スレッドで呼べるか。
  - `LoadImage` の代わりになる読み込み方。
  - Inference Engine 2.2 の `NativeArray` の API。
  - パッケージに入れたシェーダーを `Shader.Find` で引けるか。
