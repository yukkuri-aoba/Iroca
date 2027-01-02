# コードの形（層・依存・メモリの持ち主）

いろかのコードの層と依存の向き、メモリの持ち主、寿命の決まりの**正**。計画（`docs/plan-0.4.0.md`）は作り替えの
進め方で、ここは作り替えたあとも残る決まりそのもの。テストの構成は `docs/testing-architecture.md`、アルゴリズムの
定数は `docs/algorithm-constants.md` が正。

決まりを変えるときは、このファイルと検査を同じコミットで直す。

## 1. 層と依存の向き

```
UI           IrocaWindow・各ビュー・インスペクタ・プレビューの描画（表示と入力だけ）
  ↓
Automation   IrocaAutomation（MCP・コマンドラインの窓口。JSON を下の層へつなぐだけ）
  ↓
Application  編集中の文書・色替えの入力の組み立て・プレビューの計算・自動調整・書き出し・登録（操作の流れ。IMGUI を知らない）
  ↓
Infra / Text Unity とファイルとの境目（TextureIO・各 Store・ジョブ・LivePreview・NDMF 用のビルダー・設定のキー）と文言
  ↓
Core         計算だけ（選択・マスクの適用・再着色・自動調整・UV の部位・ヒープの外のメモリ）。UnityEditor も文言も知らない
```

上の層は下の層を使ってよい。**下の層は上の層を知らない。** 上の層へ知らせたいときは、下の層にイベントや
インターフェースを置き、上の層がそれを購読・実装する。

| フォルダ | 層 | 使ってよい層（自分を含む） |
|---|---|---|
| `Code/Core` | Core | Core |
| `Code/MaskSuggest/Ops` | Core（AI 提案の後処理の計算と、1 クリック分の段取り `SamProposalFlow`。モデルを走らせる所は差し替え口 `ISamInference`） | Core |
| `Code/Runtime` | 実行時（アバターに付けるコンポーネント） | Runtime |
| `Code/Infra`・`Code/Text` | Infra | Core・Runtime・Infra・Text |
| `Code/MaskSuggest`（Ops を除く） | Infra と同じ段（AI 提案の準備・窓口。待ち行列の持ち主 `AiSuggestBroker` もここ） | 上に MaskSuggest を足したもの |
| `Code/Application`（`SourcePixelCache`・`EditingSession`・`IrocaEditingDocument`・`SessionPersistence`・`ProposalMaskRegion`・`MaskHistory`・`AutosaveSchedule`・`PresetApplier`・`RegistrationService`・`ExportService`・`AutoTuneService`・`PreviewPipeline`・`EditingWindows`） | Application | 上に Application を足したもの |
| `Code/Automation` | Automation | 上に Automation を足したもの |
| `Code/UI` | UI | 上に UI を足したもの |
| `Code/NdmfIntegration`・`Code/SentisIntegration` | 統合 | Application まで（UI と自動化は使わない） |
| `Code/McpIntegration`・`Code/PipelineIntegration` | 統合 | Automation まで（UI は使わない） |
| `Code/Debug` | 統合（デバッグ表示） | UI まで |

- 統合（NDMF・Sentis・MCP・公式の Unity CLI・Debug）は別の asmdef で、任意のパッケージが入ったときだけコンパイルされる。本体から
  統合を呼ぶことはできない（asmdef が参照しないので、コンパイルが止める）。
- 自動化がウィンドウを開く・表示中の編集を読むときは `EditingWindows.Current`（`IEditingWindows`。実体は UI が
  起動時に登録する）を通す。自動化は `IrocaWindow` の型を知らない。
- 名前空間は `Iroca` のまま変えない（変えても何も縛らず、ハーネス・テスト・Debug の書き換えが増えるだけ）。縛るのは
  フォルダと検査と asmdef。
- 守り方: `scripts/source_checks/test_layer_dependencies.py` が上の表と同じ許可表を持ち、フォルダごとに宣言した型の名前を
  ほかのフォルダのコードが書いていないかを見る。`test_core_no_editor_dependency.py` は Core が UnityEditor を参照しない
  ことを見る。Core・Services・本体の間の向きは asmdef でコンパイルが止める: `Editor.Core`（Core・MaskSuggest/Ops）・
  `Editor.Services`（Infra・Application・Text・MaskSuggest）・`Editor`（UI・Automation）。`scripts/build-check` の csproj も同じ境目で、
  層とアセンブリの対応は同じ検査の `ASSEMBLY_OF_LAYER` が持つ。フォルダを足すときは asmref も足す（忘れると本体の asmdef に吸われて境目が消える）。

## 2. Core

Core は再着色のアルゴリズムと、それを支えるデータと計算の置き場。**製品の C# がアルゴリズムの唯一の正**で、
headless ハーネス（`scripts/headless-run/Harness.csproj`、.NET 8）は Core のファイルを `UnityEngine.CoreModule` だけを
参照してそのままコンパイルし、Unity なしで出力を測る。そのため:

- UnityEditor・文言（`Localization`）・ウィンドウを参照しない。
- UnityEngine は CoreModule の型（`Color32`・`Mathf`・`Vector*` など）だけを使う。`NativeArray` はハーネスに Unity の
  実行環境が無いので使えない（ヒープの外のメモリは `IrocaNativeMemory` が `Marshal.AllocHGlobal` で取る）。
- 作り替え（移す・分ける・名前を変える）で出力を変えない。golden・abcheck（全モードのバイト比較）・Unity の
  `RuntimeParityTests` で一致を示す（`docs/testing-architecture.md`）。

### 2.1 フォルダ

```
Code/Core/
  Foundation/  並列度・画素の決まり・使っていないメモリを返す窓口・ヒストグラム・ビット数・連結成分のラベル付け
  Color/       色空間（OkLab）・画素の HSV・色の表
  Settings/    ゾーンと全体設定の値・範囲・既定（ColorZone・RecolorSettings・RecolorValueRanges・SelectionDefaults・ZonesJsonDefaults）・
               セッションとプリセットの形（IrocaSessionState・IrocaPresetData）
  Pipeline/    色替えの入力の組み立て（RecolorInput）と保存済みの状態からの入口（SessionRecolor）・PixelProcessor（入口）・ゾーン 1 つ分の流れ・RunContext / RunBuffers / ZoneState / ZoneBuffers・
               SelectionResult（選択と再着色の境目）・強度の範囲
  Selection/   選択の段（`RunSelection`）・`ColorZone` の照合 `ColorZone.Matcher`・選択キャッシュ（SelectionCache）とその鍵。
               どちらで選ぶかはゾーンが持つ（`ColorZone.selectionMethod`）。下の 3 つは素材の領域で選ぶ新しい選択
    Regions/   テクスチャを色の境目で区切った領域の地図（RegionMap。部品の後ろの台紙を見分ける所は `RegionMap.Sheet.cs`、線で囲まれた中を台紙から切り離す所は `RegionMap.LineGaps.cs`）・メッシュの UV の島の外の背景（BareGround。島の外に描いてある物の扱いは `BareGround.Around.cs`）・向きに依らない結果のための画像の正準の向き（ImageOrientation）・いちばん短い境で 2 つに分ける計算（BorderCut）
    Material/  領域を色の分布の谷で素材に分けた地図（MaterialMap。素材と領域を選ぶ所・境の升・自動調整も同じクラスで、`MaterialMap.*.cs` に分ける）・色移りの升・領域ごとの追跡
    Decision/  2 つの地図の持ち主（MaterialScene）と、選ぶ領域から領域ごとの印・強度までを決める段（`RunMaterialSelection`・`DecideMaterialRegions`）
  Masks/       マスクの形と符号化（MaskSnapshot・MaskState・MaskStateCodec・MaskRle）・編集中のマスク（MaskWorkspace・範囲の操作の規則 MaskRegionEdit・塗った範囲の記録 MaskPatch。
               AI 提案の範囲をマスクの寸法へ写す規則は Ops の ProposalMaskTransfer。窓・自動化・ハーネスの
               --script が同じ部品で編集する）と、除外・含めるの適用（製品の契約）。除外は照合・連結成分の直前・最後の 3 か所で効く
               （連結成分の直前の掛け直しで、除外の線が連結を切る壁になる。閉領域の復帰は除外を通れる。
               除外が変われば、選択キャッシュは使い回さず選択を計算し直す。中身が同じなら使い回す。新しい選択では、除外は壁と、再着色の
               統計の後の 2 か所で効く。統計が除外の前の強さを読むので、外していない所の色は変わらない）
  Recolor/     再着色の段（無彩・デコンタミ・アンカーと明るさ・混色帯・カーネル・合成）
  Filters/     ぼかし
  AutoTune/    自動調整（ZoneAutoTuner）とその段取り（AutoTuneFlow: 証拠の提案を頼む → 解析 → 漏れの確かめ。AI の提案は宿主が渡す）・
               判断の記録（AutoTuneTrace）
  Memory/      ヒープの外のメモリの部品（IrocaNativeMemory・NativeBuffer・NativeWorkPool・NativeBitMask など）
  Editing/     ゾーンの操作の規則のうち、自動調整や選択の結果まで使うもの。スポイト・塗り先・シード（ZoneEdits）と、「ここも塗る」で範囲を
               押した色に近い所へ絞るか（PaintHereNarrowing）。窓・自動化・ハーネスの --script が共有する
  Uv/          メッシュの UV を部位ごとに分けた地図（UvChartMap）
  Preview/     プレビューの寸法（IrocaConsts）・画面と UV と画素の座標変換（PreviewCoords）・自動化の比較パネルと変化量（RecolorPreview）
  Diagnostics/ 開発者向けの診断の差し込み口（IDebugCapture・DebugCaptureHooks）と段ごとの時間（PerfReport）
  （直下）     アセンブリの属性（AssemblyInfo.cs）だけ。新しいファイルは上のどれかへ置く
```

**フォルダの間の向き**（2026-12-27〜）。`PixelProcessor` は 1 つの partial クラスなので、段が別の段の private な宣言を読んでもコンパイラは
止めない。`scripts/source_checks/test_core_folder_directions.py` が、メンバーを宣言したフォルダまで調べて許可表と比べる。主な決まり:

- 選択（`Selection/`）は再着色（`Recolor/`）を知らない。両方が読む境の定数は `Pipeline/PixelProcessor.cs` に置く。
- 旧い選択（`Selection/` の直下）は新しい選択を知らない。新しい選択の中は `Regions/` → `Material/` → `Decision/` の順に積む。
- 選択・再着色は自動調整（`AutoTune/`）と操作の規則（`Editing/`）を知らない。値（`Settings/`）と画素の道具は、処理の段を知らない。
- `Pipeline/` は、段が共有する入れ物と定数の置き場で、段を順に呼ぶ所でもあるので、段との間は両方向を許す。
- 許可表に無い向きで残しているものは、検査の `EXCEPTIONS` に理由を書く（2026-12-27 に 6 個）。

選択の再設計（T5。領域・素材の模型・尤度比の 3 層）は 0.4.0 から外した。枝 `dev-0.4.0-t5` に残っていて、再開するときの
手がかりは dev_safe の `docs/t5_lessons.md`。`Selection/` の選択は、再設計で置き換える前提だったころ `Selection/Legacy/`
（入口は `RunLegacySelection`）と呼んでいたもので、今の選択そのもの（2026-11-14 に今の名前へ改めた）。

**選び方はゾーンの値。** `ColorZone.selectionMethod`（`SelectionMethod`。`Classic` = 色の近さで画素ごとに選ぶ旧い選択、`Material` = 素材の
領域で選ぶ新しい選択）を、ほかの設定と一緒に保存する。決まりは次のとおり。
- フィールドに初期化子を書かない（= `Classic`）。`JsonUtility` は JSON に無い欄を初期値のまま残すので、欄の無い保存データ（レシピ・プリセット・
  編集中のデータ）は、保存したときと同じ旧い選択で塗る。
- 新しく作るゾーンの選び方は `SelectionDefaults.ForNewZones`（製品の既定は `Material`）。読むのは `ZoneEdits.NewZone`（窓の新しいゾーン）と、
  選び方を書いていない zones JSON のゾーン（自動化とハーネスの `BuildZone`）。替えてよいのは開発者向けの設定（`Iroca.Debug.NewZonesClassic`。
  テスト（batchmode）では読まない）・テスト・ハーネスだけ。
- 複製・Undo・プリセット・別のテクスチャへの読み込み・詳細設定のリセットでは変えない。
- 画素を扱う段は `ColorZone.UsesMaterialSelection` で分ける。ゾーンの決まっていない所（スポイトを構えたときの先読み・全ゾーン共通に当てる AI の提案）は
  `SelectionDefaults.Of` で決める。AI の提案は、頼む側のゾーンが新しい選択のときだけ画像の向きをそろえる（`AiSuggestBroker`）。

各フォルダの中身: `Selection/`（選択の段 `RunSelection`（照合 → 彩度の天井・閉領域の中性 → ハイライト → 連結成分 → 穴埋め →
境界回復 → ぼかし → 選択キャッシュへの保存）・`ColorZone` の照合・選択キャッシュの鍵。照合は `ColorZone.Matcher` = 作ったときのゾーンの設定の写しと導いた値を持つ、書き換えないスナップショットで、使う所（選択の段・自動調整の検証）が作る。ゾーンは設定だけを持ち、導いた値のキャッシュは持たない。`test_zone_matcher_snapshot` が見張る）、
`Masks/`（マスクの契約と除外・含めるの判定）、`Filters/`（ぼかし）、`Foundation/`（並列度・画素の決まり・使っていない
メモリを返す窓口・ヒストグラムの集計と分位点 `Histogram`・ビット数 `Bits`・連結成分のラベル付け `RunLabeler`（行の run と union-find。選択・無彩・ハイライトの帯・閉領域・AI 提案の後処理が、どの画素を run にするかだけを渡して使う）。`PixelProcessor` の `OpaqueAlphaMin`・
`ReleaseWorkBuffers` は、ここへの転送役。並列度は `CoreParallelism` を直接呼ぶ。並列のループの設定は `CoreParallelism.Options(ct)` で作り、ほかの所に `new ParallelOptions` を書かない: `test_parallel_options_factory` が見張る。操作中の 1 コマが通る段のループは `RowLoop.For` で回す（`Parallel.For` は 1 回ごとの手間と割り当てが、512 行の画像では仕事そのものに近い大きさになる）。スレッドごとの小さな作業配列は `ThreadArray` から借りる）、`Color/`（色空間の `OkLab`。自動化の手がかりも同じ変換を使う。画素の HSV と色の表は `PixelProcessor` の
partial のまま置いた）、`Pipeline/`（入口の `PixelProcessor.cs`・ゾーン 1 つ分の流れ `RunZone`・`RunContext` /
`RunBuffers` / `ZoneState` / `ZoneBuffers` / `SelectionResult`・強度の範囲）、`Recolor/`（再着色の段 7 つ
`AchromaSolidifyStage` → `DecontamStage` → `RecolorStatsStage` → `MixtureBandStage` → `ComposeStage` →
`AchromaFringeStage` → `SheetPaddingStage` と、その下回り・再着色の核・デバッグの分岐の観察者・スポイト補正の `HighlightSampleCorrector`）。段は `PixelProcessor` の入れ子の static
クラスで、`Run(RunContext, ZoneState)` を持つ（入れ子にしたのは、移した本体が `PixelProcessor` の private の下回りを
そのまま呼べるようにするため）。強度の範囲（`PixelProcessor.Bounds.cs`）は再着色の段も使うので `Pipeline/` に置いた。

### 2.2 段の書き方

- パイプラインは `PixelProcessor.Pipeline.cs` が段を順に呼ぶだけにする（その 1 ファイルでパイプラインの仕様として読める）。
  段は `RecolorStatsStage.Run(RunContext r, ZoneState z)` のような static メソッド。段の順と条件分岐は出力のビット一致に
  効くので、移すときに変えない。
- 再着色の段は、塗り先を読まない判定（`Analyze`）と塗り先で決まる塗り（`Paint`・`Run`）に分け、判定の結果は段の控え
  `StageMemo` に書く（0.5.0 の E1〜E3。`docs/pipeline-stages.md` の 5 章の初め）。判定が新しい入力を読むようにしたら、控えの鍵
  （`BuildStageMemoKey`）へ足し、ハーネスの `--stagememo-audit` で控えあり・なしが一致することを確かめる。足し忘れは回帰の契約テスト
  `test_stagememo_key_audit.py` が捕まえる。
- **選択と再着色の境目は `SelectionResult`。** 再着色が選択から読むもの（強度。内部は 1、縁は被覆率。混色帯の判定に
  要るもの）だけを持つ。新しい選択（`ColorZone.UsesMaterialSelection` のゾーン）では、ほかに領域ごとの印（色移りの升・統計に数えない領域・塗らずに残した台紙。`PaintPixelsOf` が返す `PaintPixels`）・素材の色
  （`ZoneState.MaterialColor`）・領域の地図が説明しなかった細い画素（`ThinLeftoverOf`）を読む。地図（`MaterialScene`）を開くのは
  `MixtureBandStage.cs` だけにする。
  - 領域の選択から領域ごとの印（`MaterialMap.RegionPaint`）までは `DecideMaterialRegions` だけが決め、選択も、選択キャッシュから戻したゾーンの再着色もここを通る。
    印は領域の数の大きさの表だけで、選択を決めた材料（`MaterialDecisionNote`）と一緒に選択キャッシュの項目が持つ。作った後は書き換えない。
  - 再着色の段が強さを書き換えるときは `PaintPixels.MayAdjust` で確かめる（選択が最終の値を決めた画素を固めない。
    `test_recolor_strength_writes.py` が見張る）。
- 時間計測とデバッグ記録は、段の境目で呼ぶ観察者にする。既定は何もしない。
- 画素を回すループの中は、生の `T*` のローカル変数のまま書く。インターフェース・仮想呼び出し・`Span`・構造体の
  インデクサは使わない（Mono の Debug 最適化で 2〜4 倍遅かった。KernelBench）。float の式は 1 演算ごとに `(float)` で丸める
  （Unity の Mono は途中を倍精度のまま渡すので、丸めないとテストの実行系と判定が割れる。`docs/testing-architecture.md` の
  「Unity とハーネスの計算を 1 ビットまでそろえる」。`scripts/source_checks/test_float_rounding.py` が検査する）。段の入口で引数の構造体をローカルへ
  展開する。
- 定数は `docs/algorithm-constants.md` の台帳に種類と根拠を書く（`test_algorithm_constants.py` が Core と
  `MaskSuggest/Ops` のサブフォルダまで見る）。

## 3. エディタ側

| 部品 | 役割 |
|---|---|
| `EditingSession` | 編集中の文書。文書の中身（`IrocaEditingDocument`）を包み、原本の画素（`SourcePixelCache`）・編集中のマスク（`MaskWorkspace`）・マスクの履歴（`MaskHistory`）の持ち主、ゾーンの操作（追加・削除・並べ替え・スポイト・起点・調整のリセット）、編集の通知 `Changed`（`Content`・`Masks`・`Replaced`。ウィンドウがプレビューと重ね表示へ回し、自動保存の予定 `AutosaveSchedule` は直接購読する）。保存に渡す編集状態は `ToSaveState()` が作る。新しいゾーンの規則（名前の番号・初期の許容範囲）は自動化もここを使う。保存と復元（`EditingSession.Persistence.cs`）: マスクのファイルとセッションのファイルを読んで文書とマスクへ当てる順、保存の順（マスク → セッション → 結び付いたレシピ）、ファイルを読めなかった印（`MaskLoadFailed`・`SessionLoadFailed`。立っている間は空の保存でファイルを消さない） |
| `IrocaEditingDocument` | 文書の中身（ゾーン・設定・テクスチャ・レシピ・マスクの版の番号）。`HideAndDontSave` の ScriptableObject で、**Undo の対象はこれ**（ウィンドウではないので、ズーム・開閉などの表示の状態は巻き戻らない）。ウィンドウの `sourceTexture`・`_session`・`_boundRecipe` は保存の控えで、保存の直前に文書を指し直すだけ（6 章。`test_window_document_mirror`） |
| `MaskWorkspace` | （Core の `Masks/`。保存形式から読むときの警告は呼び手が出す: エディタの側は `MaskWorkspaceLog`）編集中のマスク（1 画素 1 ビットのヒープの外のマスク）。層は参照の数で共有し（重ね表示のワーカー・処理へ渡すスナップショット `MaskSnapshot`・選択キャッシュ）、書く前に写す。保存形式との変換・スナップショットは bool[] の経路と同じ結果。持ち主は `EditingSession`（4-2 の 7）で、ブラシ・範囲の操作はマスクの編集（`MaskPaintView`）が書く。布の場所（テクスチャを貼るメッシュの UV の島の中。1 画素 1 ビット。`SetClothArea`・`AddClothArea`）も、テクスチャごとにここが持つ。利用者が描く層ではないので、Undo・消去・プリセットの対象にせず、保存形式（版 4 の `clothArea`。`ClothAreaCodec`）でセッションとレシピに残す。作るのは Infra の `MeshClothArea`（メッシュが見つかったときに裏で作る。メッシュの候補が自動なら足し合わせ、手で指定したら置き換える）。届く前に、書き出し・登録・ビルドの直前・自動化が編集内容を読むときは、待って受け取る（`IrocaWindow.FinishClothArea`。待たないと、すぐ後に届いたプレビューと違う絵が出る） |
| `MaskPatch` | （Core の `Masks/`）範囲の操作 1 回（右クリックの「ここも塗る」など）が 1 つの層で新しく立てた画素（ヒープの外の RLE）。`MaskWorkspace` が持ち、マスクと一緒に Undo の履歴と保存形式（`MaskState.patches`）へ載る。「ここのマスクを消す」が、入れたときの範囲をそっくり消すのに使う。色替えの結果には関わらない |
| `MaskHistory` | マスクの履歴。Undo に載るのは文書の版の番号だけで、中身はここがヒープの外に RLE で持つ。マスクを書き換える操作は `EditingSession.RecordMaskEdit` → 書き換え → `CommitMaskEdit` の順にする（記録を飛ばすと Undo で戻らない）。変わっていない層は前の版と共有する。再読み込みで Undo の記録が残るかは Unity の版で違う（2022.3 は捨て、Unity 6 は残す）ので、履歴はファイルへ退避して読み戻す（`UndoReloadScenario` を両方の版で回す） |
| `SaveQueue` | （Infra）自動保存のファイルの書き込みを、メインスレッドの外で順に行う列。書く中身は頼むときに写し取る。同じファイルを読む・書く・消す入口（`SessionFileStore`・`MaskFileStore`）は、先に `Finish` で終わらせる。レシピは Unity のアセットなので載せない（手が止まるのを待って、メインスレッドで保存する） |
| `UiMotion` | （Infra）部品が動いている途中・編集した直後の目印。途中はメインスレッドの重い仕事（AI の準備・計算結果の受け取り・自動保存）を後へ回し、裏の計算のスレッドの数を半分にする。`EditorApplication.update` で重い仕事を足すときは、`UiMotion.Running` の間は譲る |
| `EditorWake` | （Infra）眠っているエディタを起こす。Unity は入力も描き直しも無いと次の `EditorApplication.update` まで約 100ms 眠る（前面でも）。裏の計算の結果を渡す所（`PreviewJobMainThread.Post`）・描き直しの予約（`RequestRepaintAfter`）・AI の推論の段の継ぎ目には入れてある。`EditorApplication.update` で終わりを見に行く処理を足すときは、続きがあるなら `Now()`、タスクを待つなら `When(task)`、見に行くしかないなら `EditorWake.Beat` の `Next(秒)` を呼ぶ（更新のたびに `After(秒)` を呼ぶと、予約が増え続けて休みなく回る。`After` は 1 回きりの予約用）。Unity の内部の関数を使うので、無い版では何もしない（`EditorWakeTests` が両方の版で見る） |
| `UiAwake` | （UI）部品の動きの間と、押した直後・「元に戻す」の直後に、ウィンドウを描き直し続けてエディタを眠らせない。計算の結果を待つためには使わない（`EditorWake`。編集の直後は `EditorWake.KeepTicking` で更新だけを続けて来させる。起こせない版の Unity でだけ `UiAwake` で代える） |
| `SessionPersistence` | 復元の優先順（レシピ → セッションのファイル → 既定）・自動保存・外での書き換えの検出。読み書きと判断だけを持ち、読んだものを文書とマスクへ当てるのは `EditingSession`、Undo の記録・重ね表示の作り直し・知らせはウィンドウ。自動保存の予定は `AutosaveSchedule`（4-2 の 8） |
| `EditingSessionRegistry` | 開いている編集の一覧。ウィンドウを型で探す（`FindObjectsOfTypeAll<IrocaWindow>`）代わり。Infra の非破壊ビルドと更新の確認も使うので Infra に置いた（4-2） |
| `EditingWindows` | 自動化がウィンドウを開く・表示中の編集を読む・読み直させる窓口（`IEditingWindows`）。実体は UI が登録する |
| `SourcePixelCache` | 作業解像度の原本（参照の数で貸す） |
| `RecolorInput` | 色替えの入力を組み立てる唯一の場所。プレビュー・書き出し・一括書き出し・NDMF・自動化が共通で使う。非破壊ビルドの土台と `SessionRecolor` も使うので Core に置いた（4-2） |
| `PreviewPipeline` / `PreviewRenderer` | プレビューの計算（概要段・確定段・ドラッグの追従・選択キャッシュ・拡大表示の土台。`Code/Application/`）と、表示（テクスチャ・拡大表示のタイル・差分のシェーダー・「アバターの色」・画像の矩形への描画。`Code/UI/`）。4-4 で分けた。レイアウト・ズーム・入力は `PreviewView` |
| `AutoTuneService`・`AiSuggestBroker`・`ExportService`・`RegistrationService`・`PresetApplier` | 自動調整・AI 提案の待ち行列・書き出し・登録・プリセットの読み込みを、それぞれ 1 本にする。4-3 で `PresetApplier`（プリセット → 編集状態の規則）と `RegistrationService`（使うレシピの選び方と登録の計画。ウィンドウは確認画面に、自動化は警告にする）、`ExportService`（書き出しの画素と PNG をヒープの外に置く）、`AiSuggestBroker`（サービスを購読する唯一の所。求めた順に受け取り先へ返す。右クリックのコントローラも使うので `Code/MaskSuggest` に置いた）、`AutoTuneService`（1 つのゾーンの証拠の待ち・解析・当て方。ウィンドウは確認・通知・Undo、自動化は警告）を作った。段の順番と分岐（段取り）は 2026-11-20〜21 から Core の `AutoTuneFlow`（AI 提案 1 件分の段取りは Ops の `SamProposalFlow`）にあり、`AutoTuneService` と `SentisMaskSuggestService` は宿主として提案・期限・取り消し・背景の計算を受け持つ。ハーネスの `--oneshot`・`--script` も同じ段取りを回す（`docs/testing-architecture.md` の「ハーネスの口と推論」）。自動調整の最後の段「漏れの確かめ」（証拠の外に塗られた塊ごとに AI の提案を取り直し、別の部品の一部だけが塗られた所を外す範囲にする。判定は Core の `ZoneAutoTuner.Leak.cs`）も `AutoTuneService` が回し、外す範囲はウィンドウ・自動化がゾーンの値と同じ記録（ウィンドウは同じ Undo の 1 回分）で、右クリックの「ここは塗らない」と同じ入口（`MaskWorkspace.ApplyRegion`）から書く |

- いろかウィンドウの殻（窓全体の並び）は UI Toolkit（`IrocaWindow.Shell.cs` の `CreateGUI`）。要素の木は C# で組み、
  上の帯・案内・書き出し欄・設定列の欄（ゾーンの列・加工設定・マスク・プリセット）は UI Toolkit の要素
  （`IrocaWindow.Head`・`.TopSection`・`ExportView.Section`・`ZoneListSection`/`ZoneCard`・`ProcessingSection`・`MaskSection`・
  `PresetsSection`）とプレビューの見出し（見せ方・ズームとモードの行。`PreviewHeader`。本体の列と別ウィンドウの両方）、画像の下の
  「仕上がりから選ぶ」（`CandidateStrip`）、「広げる」の間に浮かぶ道具と設定の板（`IrocaWindow.FullView`）、設定列の最後の
  開発用の欄・プレビューの枠（描画と入力）・ジョブの帯は今の描画関数を呼ぶ IMGUIContainer。見た目は USS
  （`Code/UI/Uss/`。読み込みは `IrocaStyles`、書き方は `docs/ui-toolkit-migration.md` の 4.2）。欄の高さは中身から
  UI Toolkit が決め、中ほどの領域が残りを取る（高さの手計算と前の描画の実測は使わない）。木は `CreateGUI` で作り直されるので、状態は窓とビューのフィールドに持ち、木には持たせない。
  テストは `CreateInstance` で窓を作り `CreateGUI` を呼ばないので、殻が無くても窓の内部の入口は動く。
- 更新のきっかけは「UI の版」（`IrocaWindow.BumpUiState`）。`RequestRepaint`・窓への入力・編集の合図（`Changed`。Undo の
  書き戻しも通る）・言語の切り替えが版を進め、殻はエディタの更新で版を見て、変わったら殻の形（縦並びか・ジョブの帯）を
  合わせ、UI Toolkit の欄へ状態を写し（`Refresh`。値は `SetValueWithoutNotify`、前と同じなら触らない。版を進めずに
  変わる状態のために一定の間隔でも写す）、IMGUI の欄を描き直す。要素の変更のコールバックは今の書き込みの入口を呼ぶ
  （`Bind` は使わない）。別ウィンドウ（`IrocaPreviewWindow`・`MaskBrushWindow`）も同じ版を見る（`DrawStamp`/`HostWatch`）。
  マスク編集の窓（`MaskBrushWindow`）の中身は UI Toolkit の `MaskBrushPalette`（状態は本体の `MaskPaintView`。書くのは
  `MaskPaintView` の入口から）。インスペクター（`IrocaRecipeEditor`・`IrocaRecolorEditor`）も `CreateInspectorGUI` で、
  `SerializedObject` の欄だけは Unity の標準どおり `PropertyField` を結び付ける（Undo・プレハブの上書きを Unity に任せる。
  理由は `docs/ui-toolkit-migration.md` の段 3）。
- IMGUI の欄は毎フレーム状態を読む（MVVM にはしない）。`Changed` を購読するのは、非同期に動くもの（プレビューの
  再計算・自動保存・UI の版・シーンへの反映・マスクの重ね表示）だけ。欄を UI Toolkit へ移す残りの段は
  `docs/ui-toolkit-migration.md`（欄は「状態を読んで要素を合わせる」`Refresh()` を持つ形へ移す）。
- 登録は「計画」を返し、ウィンドウは確認画面に、自動化は警告にする（同じ判断を 2 か所に書かない）。
- Undo が書き戻すのは文書だけで、文書の外の状態は戻らない。テクスチャが戻ったときに合わせるもの（読めなかった印・書き出しの既定の名前・AI 提案の要求・
  履歴に無い版のマスク）は `IrocaWindow.OnUndoRedoPerformed` が受け持つ。登録・自動化が新しく作ったレシピとの結び付きは編集内容ではないので、同じテクスチャの Undo では外さない
  （「いろかで開く」と、結び付いていない窓からほかのレシピを流用した登録は、その記録まで戻すと結び付きも戻る。流用した登録はレシピの中身も同じ記録で戻す）。
  走っている自動調整は、Undo・テクスチャの切り替え・原本の読み直しで止める（押したときの状態がもう無いので、結果を当てない）。

### 3.1 プレビューの表示

- 差分（変更前と変更後の画素ごとの差）は、描いている 2 枚のテクスチャからシェーダーで同じ描画の中で作る。別の
  ジョブや差分のテクスチャを持たない（持つと画像と差分の世代がずれる）。0.4.0 の 1-2 で `PreviewDiffDrawer` と
  `Code/UI/PreviewDiff.shader`（`Hidden/Iroca/PreviewDiff`）にした。
- エディタで使うシェーダーは `Code/` の下に置き、`Shader.Find` で引く（配布の zip は `Code/` の追跡ファイルを全部入れる）。
  IMGUI の中で描くシェーダーは、スクロールビューの切り抜き（`_GUIClipTexture`・`unity_GUIClipTextureMatrix`）を
  Unity の GUI のシェーダーと同じように受け取る。受け取らないと枠の外へはみ出す。
- 拡大表示は CPU でタイルに切り出す（`Code/UI/DetailTiles.cs`）。格子は倍率と土台の寸法だけで決まり、縮めたタイルは
  ヒープの外の控えに覚えて、パンでは新しく見えたタイルだけを作る（周り 1 枚分は先読みする）。範囲はそのフレームの
  スクロール位置から決める。テクスチャは見えている範囲のタイルを並べた 1 枚にし（差分・「元を表示」・見た目・
  マスクの重ね表示が同じ範囲と寸法で作れる）、並びが変わらなければ作り直さない。`LoadRawTextureData(IntPtr)` で上げる。
- プレビューの計算（概要段・確定段・ドラッグの追従・選択キャッシュ・拡大表示の土台）は `PreviewPipeline`
  （`Code/Application/`）。表示は計算の結果（`PreviewFrame`。ヒープの外）を受け取ってテクスチャへ上げる。
- 拡大表示の解像度（作業解像度で見るか、インポート設定の大きさに縮めて見るか）は表示だけの設定で、出力
  （NDMF・書き出し・自動化）には効かない。縮めて見るときの土台（縮めた原本と確定段の出力）は、拡大表示が要る間
  （`PreviewPipeline.DetailWanted`）だけ作る。確定段のジョブが一緒に縮めるか、無ければ背景のジョブで縮め
  （メインスレッドでは縮めない）、拡大していないまま手を止めたら（`NativeMemoryLifecycle.IdleTrimmed`）手放す。

### 3.2 Console へのログ

Console へのログは `Code/Infra/IrocaLog.cs` だけが出す（`test_log_single_outlet` が守る）。接頭辞・言語・詳しさはそこで決める。

- 文は利用者が読むもの（`Code/Text/LogText.cs` か `Localization`。日本語と英語）。例外は文に埋め込まず原因として渡すと、
  ふだんは原因の 1 行、詳しいログでは例外の全文になる。
- 「開発者向けの設定を表示」かデバッグモードがオンのときだけ詳しいログにする（スタックトレースと内部の記録）。テスト
  （batchmode）はオフ。
- 種類: 利用者がすることがあるものは `Warning`・`Error`、知らせは `Info`、自動で立て直せて利用者がすることが無いものは
  `Detail`（ふだんは出ない）、想定外の例外は `Unexpected`（報告に要るので全文を付ける）。
- Core はログを出さない。利用者に知らせたいことは `CoreLog` の差し込み口へ渡し、Infra が文にして出す（ハーネスでは何もしない）。

## 4. メモリの持ち主

元ファイルを読むのは `TextureIO.DecodeSourceFile` だけ。PNG はヒープの外へ直接デコードする（`PngFileDecoder`。Unity の `LoadImage` は
管理配列しか受け取らない。結果は `LoadImage` と同じ画素で、扱わない形式と壊れたファイルは `LoadImage` へ回す）。JPG は `LoadImage`
（ファイルの大きさの管理配列が残る）。PNG・JPG でなければファイルの中身を読まない。取り込み済みテクスチャの圧縮形式は GPU で展開する
（`WorkingResolution.NativePixelsOf`。DXT は `GetPixels32` と最大 1 段違う。GPU が無いときと対象外の形式は `GetPixels32`）。

PNG は別スレッドで読む（`TextureIO.TryDecodePngOffMainThread`。プレビューは `SourcePixelCache.LoadInBackground`、書き出しと
シーンのプレビューはジョブの中）。描くたびに呼ぶ所は `PreviewPipeline.PollSource` で、待たずに状態だけを受け取る。今すぐ画素が要る操作
（自動調整・AI 提案）の `EnsureSource` は、読み終わるのを待って同じ読み込みを受け取る。読む途中で要らなくなったら、デコーダが行ごとに
取り消しを見て読みかけの画素を手放す（閉じる前に `WaitForCancelledLoads` で抜けるのを待つ）。読み込みは 1 本ずつなので、読みかけが
重ならない。JPG と GPU の展開はメインスレッド専用なので、読み込みの間だけ止まる（4K で約 100ms）。
`PngFileDecoder` は 1 枚の中でも、zlib の展開を自分で立てたスレッドで進め、呼んだスレッドがフィルタ戻しをする（約 64KB の束を
4 つ回す。スレッドプールは使わないので、プールが埋まっていても待たない）。返る前に展開のスレッドが抜けるのを待つ。

**画素数に比例する大きさのバッファは、Mono のヒープに置かない。** Unity の Mono のヒープは一度広がると OS へ返らず、
GC は大きな塊を動かせない。8K の原本は 6,700 万画素あり、`bool[]` 1 本で 67MB、`Color32[]` 1 本で 268MB が、
1 度使っただけでエディタを閉じるまで常駐する。

自前の実装と Unity の実装を並べた実測（2026-11-09、Unity 2022.3 の中、1 ケース 1 プロセス）:

| 部品 | 自前 / Unity の実装 | 自前にした理由 |
|---|---|---|
| PNG の読み込み（`PngFileDecoder` / `LoadImage`） | 4K で 155 / 298ms、私用メモリの山 183 / 338MB。8K で 420 / 645ms・342 / 757MB。全画素一致 | メモリ（LoadImage は開くたびにファイルの大きさの配列を Mono のヒープに作る）。速さは結果として上回った |
| 画素のバッファ（`NativePixels` / `Color32[]`・`NativeArray`） | 速さは 3 つとも同じ。10 回使って広がる Mono のヒープは管理配列が 4K で 480MB・8K で 1.4GB、ほかの 2 つは雑音の内 | メモリ。`NativeArray` との差は無く、使わないのはハーネス（.NET 8）で動かないため |
| sRGB の換算（`ColorTintLut` / `Mathf`） | 1 呼び出し 53 / 40ns。byte の表 256 段は全部一致 | Unity なしのテスト。表を作るときにしか呼ばないので、差は体感に出ない |
| クリック位置（`MeshRaycast` / `MeshCollider` + `Physics.Raycast`） | 7 万三角形で 1 クリック 4.1ms / 焼き直し + 1 本 16ms（形が動かなければ焼いた後の 1 本は 0.001ms） | 機能（コライダーの無いアバター）。ポーズのたびに焼き直す条件では自前の方が速い |

測り方と全表は dev_safe の `docs/builtin_vs_custom_bench_2026-11-09/`（`run_unity.ps1` で測り直せる）。

- 画素数の大きさの配列を管理配列で作らない。`test_no_pixel_sized_managed_arrays.py` が `new T[w * h]` の形と Unity の
  API が返す画素の管理配列（`GetPixels32()` など）を数え、一覧（`scripts/source_checks/pixel_sized_managed_arrays.json`）
  から増えたら落とす。一覧に残るのはテスト・ハーネス・デバッグの口と Unity の API の都合だけで、ファイルごとに理由を
  書く（`reasons`）。製品の通常の経路には残っていない（0.4.0 の T3）。解像度に依らない大きさ（粗いグリッド・表示の
  大きさ）は検査の `NOT_PIXEL_SIZED` に理由つきで載せる。
- ヒープの外の部品（今）: 確保の窓口 `IrocaNativeMemory.Alloc(bytes, 用途)` / `Free`（用途 `NativeUsage` ごとに今の量・
  最大値・ファイナライザで解放した数を数える）、持ち主の型 `NativeBuffer`、作業配列のプール `NativeWorkPool<T>`
  （`Rent` / `Return`。中身は前の持ち主の値が残るので、借りた側が書いてから読む）、原本と出力の `NativePixels`、
  色の表、選択キャッシュの `NativeRunLengthFloats`（全画素の強さを行ごとのランレングスで畳む。可逆）と
  `NativeFloatBuffer`（標本だけを控える作り）。どれも中身は `NativeBuffer` で持つ（0.4.0 の 2-2）。
- 操作中（縮小した画像）の処理は、新しい選択のとき、元の解像度の領域・素材の地図が確定側の選択キャッシュ（`_selectionCache`）に
  あれば、選択を元の解像度で決めて縮小の画素へ写す（`PixelProcessor.ProxyFromFull`。作るのは `TryCreateProxyFromFull`）。
  元の画素・マスク・キャッシュは持ち主（`PreviewPipeline`）が参照を足してジョブが返るまで保つ（`ProxyFromFull` 自身は持たない・足さない）。
  元の解像度の強さの作業配列（4K で 64MB・8K で 256MB）は作らず、元の画像を行ごとに読みながら縮小先へ足し込む（`MaterialStrengthRows.ShrinkInto`。
  1 行ぶんの作業はスタックに置く）。配列を `s_floatPool` から借りるのは、連続領域のシードがあって除外で切り離すとき・半透明の画素が
  400 万を超えるときだけ。確定側の選択キャッシュの項目を取り出すときも、畳んだ強さを 1 行ずつ広げてそのまま縮める（`SelectionCache.TryRead`）。強さの式は確定と同じ `MaterialStrengthRows.Row` を通る。
  行をまたぐ「つながらない半透明を外す段」（`DropDetachedTranslucent`）は、選んだ半透明の画素ごとの「残るかどうか」（`TranslucentReach`。1 画素 3 バイト）を 1 度だけ求め、行ごとに引いて済ませる
  （不透明な選択かスポイト位置から、選んだ半透明を伝って広げる）。画像の半透明の画素の行ごとの端（`TranslucentRows`）は地図が持つ。
  縮小後の強さは、控え（`ShrunkStrength`。512² で約 1MB。合わせて 24 個まで。持ち主は元の解像度の地図 `MaterialScene`。境 `TranslucentReach` も一緒に持つ）にも残す。決めた材料が前のコマと同じなら、
  控えをそのまま使う。許容範囲を動かして選ぶ領域が変わったコマは、前のコマの控えの写しの、変わった領域の周りだけを求め直す（`ShrinkMoved`。値は全部を求めたときと同じ）。
  使う間は一覧から外して 1 つの処理だけが書き、途中で取り消された控えは戻さずに手放す。同じ理由で、領域の選び方（領域の選択と色移りの升。`MaterialScene.ChooseRegions`）も直近の数個を地図が持つ。標準の許容範囲より下げると、部分ごとに、平均の色がスポイト色から遠い順に外す（`NarrowByParts`）。地図が無い最初の 1 回は縮小の道で出す
  （作ると 4K で 0.4〜1.1 秒、操作が止まる）。地図があっても、元の解像度の選択キャッシュにまだ項目が無いゾーン（そのゾーンの最初の 1 回）は、
  そのゾーンだけ縮小の道で選ぶ（元の解像度の選択を終えるまで、大きな面では数秒なにも出ないため。確定が項目を控えた次の操作から元の解像度で選ぶ）。キャッシュは lock で守られ、地図は参照を数えるので、確定のジョブと同時に使っても取り合わない。
- 操作中の処理が再着色の統計（基準色・彩度の分位・領域 L。`RecolorStatsStage.Analyze`）を数える色は、箱平均で縮めた色ではなく、
  元の画像から 1 画素ずつ抜いた色（`PixelProcessor.PointSampleInto`。`RunContext.StatsPixels`）にする。平均した色で数えると、輪郭線・縁・柄が
  地色と混ざって基準色が暗く淡くなり、プレビューが確定より淡く塗られる。塗る画素の色と選択は平均した画像のまま。持ち主は縮小した画像と同じ
  `PreviewPipeline` の `ProxySourceCache`（512² で 1MB。原本と寸法が同じ間は使い回す）。確定・書き出しは渡さない（null = 処理する画像の色で数える）。
- 操作中に元の解像度で選んだゾーンの領域ごとの印（色移りの升など）は、元の解像度の地図（`RunContext.FullMaterials`。確定側の選択キャッシュから参照を借り、処理の終わりに返す）の
  領域の物をそのまま使い、画素の領域番号と種類だけを、縮小の画素ごとに 1 画素ずつ抜いて写す（`PaintPixelsFromFull`）。
  写し（`SampledRegions`。縮小の画素あたり 5 バイト）は元の解像度の地図（`MaterialScene`）が 1 つだけ持ち、全部のゾーンで使い回して、地図と一緒に手放す。
  段の控え（`StageMemo`）も参照を持つので、塗り先の色だけ変えたコマは地図を引かない。
  素材の色（`MaterialColorOf`）も元の解像度の地図から引く。元の解像度で選んだコマは、縮小した画像の地図を作らない。
  印を渡さないと、升の塗り方と統計の数え方が確定と変わる。
- 操作中の縮小後の強さ（`RunMaterialSelectionFromFull`）は、縮小用の選択キャッシュ（`_proxySelectionCache`）の項目として控える。
  持ち主は縮小用の選択キャッシュ（項目 = ゾーンごとに 1 つ。縮小した画像で選ぶ道の項目と同じ入れ物なので、同じゾーンの次の控えが来る・`Clear`・`RetainOnly`・`Dispose` で手放す）。
  鍵は「地図の番号（`MaterialScene.Id`。地図を作るたびに進む通し番号なので、原本が替われば別になる） + 元の解像度の選択の鍵（許容範囲を含む） + 縮小側の選択の鍵」
  （先頭 `ff|`。縮小した画像で選ぶ道の鍵は数字で始まるので取り違えない）。縮小前の強さを決める残りの 1 つ（除外マスクの中身）は取り出しが比べ、縮小の寸法は項目の寸法が見る。
  元の解像度の選択は差し込み口（`FullSelectionProbe`）を通して控えを引き、あれば元の解像度の画素を読まずに止まる。引くのは 2 回で、領域の決定の前（鍵が同じ = 色だけ変えたコマ）と
  後（許容範囲が動いても決めた領域が前のコマと同じなら、項目の鍵を付け替えて使う。`SelectionCache.TryRekey`）。
  項目の番号を返すので、縮小側の段の控え（`StageMemo`）も縮小した画像で選ぶ道と同じに添えられる（寿命は同じ項目）。控えはゾーン 1 つにつき縮小後の強さ 1 枚
  （`NativeRunLengthFloats` で畳むので 1024² で多くて 4MB）。控えるのは、除外を掛ける前・含める前の強さ。どちらのマスクも、
  縮小の画素の再着色が、確定と同じ順（統計の後）で掛けるので、鍵に入れなくてよい。
  操作中のコマは確定側の選択キャッシュへ項目を置かない（強さの配列を作らないので。作ったときだけ置く）。離した後の確定は、許容範囲が変わっていれば選び直す。
  その確定が終わるまでの間は、右クリックの宛先（`TryReadLatest`）が前の確定の選択で決まる（項目を置かないので。0.4.0 までの、縮小した画像で選ぶ道と同じ）。
- 押した布と同じ色の台紙がある絵では、台紙を分けて作った地図をもう 1 つ持つ（画素あたり 5 バイト。`docs/pipeline-stages.md` の「台紙」）。作るのは、それを使うゾーンが初めて来たときに 1 度だけで、
  持ち主はふつうの地図（`MaterialScene`）。一緒に手放す。作っても使わない絵（台紙ごと塗る絵）では、その場で手放す。どちらを使うかは `MaterialScene.For` だけが決め、ゾーンの選び方の鍵ごとに控える（許容範囲には依らない）。選択・再着色・自動調整は、地図をじかに読まず、必ず `For` を通す。
- 布の場所（メッシュの UV の島の中）が分かる絵では、地図を分けずに、島の外の背景（`BareGround`。画素あたり 3 ビットと、背景からなだらかに続く描き込みのひと続きごとに 8 バイト、領域と領域の組ごとの表）を持つ。地図と布の場所だけで決まり、ゾーンには依らない。
  持ち主はふつうの地図（`MaterialScene`。布の場所ごとに 1 つ。一緒に手放す）。領域ごとの印（`RegionPaint.Ground`）はそれを指すだけなので、地図より長く持つ控え（`StageMemo`）には、縮小の画素へ写した自分の分を持たせる（`SampledPaint`）。
  鍵には布の場所の中身の見分け（`ClothArea.Key`）を入れる。メッシュが見つかった・替わったときは、選択からやり直す。
- 選択の項目に添える「選択を決めた材料」（`MaterialDecisionNote`）は、領域の番号で書くので、どの地図の番号か（`MaterialScene.Id`）も持って比べる。
  縮小用の選択キャッシュには、縮小した画像の地図で選んだ項目（最初の 1 回）と元の解像度の地図で選んで縮めた項目の両方が入り、領域の少ない絵では番号の並びまで同じになる。
- 作りかけの地図（スポイトを構えた時点の先読み。`PixelProcessor.PrefetchMaterialScene` → `SelectionCache.BeginSceneBuild`）の
  持ち主は、それを作る背景のタスクと、その寸法の `PendingScene` を持つ選択キャッシュ（出来たら地図をキャッシュへ置き、作った側の参照 1 つがそのままキャッシュの持ち分）。
  元の画素は作り終えるまで `NativePixels` に参照を足して保つ。`Clear`・`Dispose` は作りかけを外し、世代が進んだ後に出来た地図は置かずに手放す
  （作る処理の取り消しは無い。出来た後で捨てる）。`AcquireScene` と自動調整の `ShareSceneFrom` は作りかけを待って使い（待つのはワーカーのスレッド。メインでは待たない）、重複して作らない。
- 選択キャッシュの項目には、再着色の段の控え（`StageMemo`。`SelectionCache.Attachment` の子。0.5.0 の E1）を 1 つ添える。
  中身は判定の後の強さ（`NativeRunLengthFloats`）と塗りの並び（`PaintList<T>`。用途は `NativeUsage.Selection`）と少しの値で、
  成分の地図のような画素数の大きさの配列は持たない。持ち主は 1 つ: 処理中はゾーン（`ZoneState.Memo`）、終わったら選択の項目。
  項目を外す・差し替える（選択の鍵が変わった・`Clear`・`RetainOnly`・`Dispose`）ときに一緒に手放し、鍵が外れた控えは
  使おうとしたその場で手放す（上限や時機を待たない）。取り出し・戻しは `TakeAttachment` / `PutAttachment`（項目の番号で、
  作った時の項目にだけ戻す）。
- 許容範囲を動かしている間は、1 つのゾーンの縮小後の強さの控えを、つまみの既定より下の全部が収まる数（`MaxShrunk`）まで残す。行き来して前の選び方へ戻ったコマは作り直さない。
  手を離した後の確定は、ゾーンの一番新しい 1 つだけを残して手放す（`MaterialScene.KeepNewest`。確定が選択の項目から終わるときは `SelectionCache.SettleZone` が伝える）。
- 色移りの升の画素の強さと塗る色は、升ごとの式（`MaterialMap.TintCell`）と画素の色だけから、その場で求める。式は升の分だけを詰めて持ち、領域ごとには番号だけを持つ（`MaterialMap.Tint`。許容範囲を動かす間、選び方の控えが 24 組まで持ち続けるため）。画素や色ごとの控えは持たない。
- 作業配列のプールは、手元に持つ量（貸し出し中 + 空き）を直近の貸し出し中の最大量の 1.5 倍までにする（新しい塊を作る
  ときに、空きを大きい順に手放す）。`WorkPools` の 5 つのプール（float・bool・byte・Color32・int）は、空きの塊の置き場
  `NativeBlockStore` を共有し、区分はバイト数で切る。int のプールが返した 64MB の塊を float のプールがそのまま借りられ、
  1.5 倍の上限も 5 つの合計で数える（2026-11-08。型ごとに別だった頃は、4096² の 1 回の処理の山で int の空きが 130MB
  残ったまま float の塊を新しく作っていた）。区分ごとに残す空きの数も置き場で 1 つ（5 つのうち最大の上限）。返したプールの上限で
  数えていた頃（〜2026-12-24）は、float の空きが並ぶところへ同じ大きさの Color32 を返すたびに捨て、許容範囲を 1 段動かすごとに
  64MB の塊を作り直していた（初めて書くときのページの用意に、塊 1 つで数 ms）。中身は不定のままなので、借りた側は前の持ち主が別の型でも書いてから読む。返すのは番地（`Return(T*)`）のまま。返したものをもう一度返す誤りは、検証用の
  `IROCA_POOL_POISON=1` で見つける（返した塊を寝かせ、同じ番地をすぐ別の借り手へ貸さない）。借りた側が札を持つ形は、
  画素の処理を段に分けるとき（3-7b の `ZoneBuffers`）に、段の持ち物として入れる。
- 手を止めたら返す: 計算（`NativeMemoryLifecycle.WorkStarted` 〜 `WorkEnded`。作業配列を借りる処理は必ずこの間で走らせる）が
  10 秒のあいだ無ければ、作業配列のプールの空きを返す（色の表と選択キャッシュは残す）。窓が無い自動化は、依頼の終わりに全部返す。
  ウィンドウを閉じたとき・リロードの前は全部返し、持ち主が
  返し忘れてファイナライザが解放した塊があれば警告する。開発者向けの設定を表示しているときは、閉じた後に残っている
  量も用途ごとにログへ出す。
- `NativeBuffer` の決まり（新しくヒープの外に持つものは、この上に作る）:
  - 持ち方は参照の数。作った側が 1 つ目を持ち、ほかの持ち主・別スレッドの読み手は `AddRef` して持ち、使い終わったら
    `Release` する。返しすぎ・解放後の `AddRef` はいつも投げる。
  - 中断中（ドメインのアンロード）の最後の `Release` は解放せず、アンロードまで持つ（並列で使っている途中のスレッドが
    残っていることがある）。持ち主の側では中断を見ない。
  - 作業配列のプールの `Return` も中断を見て、中断中は貸し出し中のまま残す（同じ理由。解放はアンロードの後の
    ファイナライザ）。借りた側（`WorkScratch`・`finally` で返す所）は中断を見ずに返す。中断を見てよいのは
    `IrocaNativeMemory`（定義）・`NativeBuffer`・`NativeWorkPool.Return` だけ
    （`scripts/source_checks/test_current_thread_aborting_owners.py`）。
  - 返し忘れはファイナライザ（`SafeHandle`）が解放し、用途つきで数える（`IrocaNativeMemory.FinalizedCount`。
    `--nativememselftest` が 0 であることを確かめる）。
- マスクとビット列は `NativeBitMask`（1 画素 1 ビット、参照の数で持ち、書くときだけ写す）。
- 持ち主の範囲を決めて書く: 実行全体（`RunBuffers`）・ゾーンごと（`ZoneBuffers`。8K の最大量を増やさないよう、使い
  終わった所で早めに手放す）・段の中の一時（`WorkScratch`）。借りたものは同じ範囲の `finally` で返す。
- **Unity との境目は Infra だけ。** `NativeArray` に見せる薄い変換（`TextureIO.NativeView<T>`）と、`TextureIO`（原本を読んで
  `NativePixels` にする・PNG にしてファイルへ流す。`Code/Infra/TextureIO.cs`）。Unity 2022.3 では `LoadImage`・`SetPixels32`・`EncodeToPNG` が管理配列しか受け取らない
  ので、`GetPixelData<T>`・`SetPixelData`・`LoadRawTextureData(IntPtr)`・`ImageConversion.EncodeNativeArrayToPNG` を使う。
- 検証: 貸し借りの順が変わる変更は `IROCA_POOL_POISON=1`（貸す塊を 0xFF で埋め、書く前に読む所を出力の違いで
  見つける。返した塊は 0xDD で埋めて寝かせ、返したあとに読む所と二重の返却も見つける）と `IROCA_NATIVE_GUARD=1`
  （ガードページではみ出しを捕まえる。Windows）でも回す。

## 5. 寿命とイベント

- 発行側が static（ドメインと同じだけ生きる）のイベントを購読したら、同じファイルで解除する。解除しないと、捨てた
  購読者がイベント経由で生き残り、再オープン後に新旧の購読者が並んで旧い方が先に処理する。Unity の破棄済みの
  オブジェクトは `?.` をすり抜けるので、null 条件演算子では防げない。
- 書き方: `OnEnable` で `-=` してから `+=`（二重にならない）、`OnDisable` で `-=`。
- 対象のイベントの一覧と、解除が要らない例外（理由つき）は `test_event_subscription_symmetry.py` が持つ。新しく static の
  イベントを作ったら一覧に足す。

## 6. 互換の約束（変えると利用者の状態が壊れるもの）

次の名前は、移すときも変えない。変えるなら移行を書いて、テストで古い版の読み込みを確かめる。保存されるフィールドの
名前とキーは、ソースの検査が今の一覧と比べる（7 章）。

- ウィンドウとビューの保存されるフィールド名（`sourceTexture`・`_session`・`_boundRecipe`・各ビューとその public
  フィールド）。名前を変えたり別の入れ物に包んだりすると作業状態が消え、最悪、空のセッションで結びついたレシピを
  上書きする。変えるなら `[FormerlySerializedAs]` を付ける。
- JSON の項目名（`IrocaSessionState`・`ColorZone`・`MaskState`・プリセット・レシピ・zones JSON）。
- EditorPrefs / SessionState のキー。
- 自動化 API（`IrocaAutomation`・`-executeMethod` の名前・MCP のツール名と JSON の形）。
- `Code/Runtime/*.meta` の GUID。
- ウィンドウの型とアセンブリの名前（利用者のレイアウトに保存される）。
- ハーネスのコマンドラインと出力の行（dev_safe の検証が読む。一覧は dev_safe の `docs/harness-contract-2026-10-27.md`）。

## 7. 機械の検査

| 検査 | 守るもの |
|---|---|
| `scripts/source_checks/test_layer_dependencies.py` | 1 章の依存の向き（許可表。違反は 0 で、例外の一覧は持たない） |
| `scripts/source_checks/test_core_folder_directions.py` | 2.1 の、Core の中のフォルダの間の向き（許可表と、理由つきの例外） |
| `scripts/source_checks/test_core_no_editor_dependency.py` | Core が UnityEditor を参照しない |
| `scripts/source_checks/test_no_pixel_sized_managed_arrays.py` | 4 章の、画素数の大きさの管理配列を増やさない |
| `scripts/source_checks/test_event_subscription_symmetry.py` | 5 章の、static のイベントの購読と解除の対 |
| `scripts/source_checks/test_serialized_field_names.py` | 6 章の、Unity が保存するフィールドの名前（一覧は `serialized_field_names.json`） |
| `scripts/source_checks/test_window_document_mirror.py` | ウィンドウのコードが保存の控え（`sourceTexture`・`_session`・`_boundRecipe`）を読み書きしない（編集状態は文書から読む） |
| `scripts/source_checks/test_editor_prefs_keys.py` | 6 章の、EditorPrefs / SessionState のキー |
| `scripts/source_checks/test_algorithm_constants.py` | 定数の台帳と、直書きの小数を増やさない |
| `scripts/source_checks/test_harness_scope.py` | 視覚レビューのゲートの範囲が、ハーネスのコンパイルする製品ソースと一致する |
| `scripts/source_checks/test_log_single_outlet.py` | 3.2 の、Console へのログの出口は `IrocaLog` だけ |
| `scripts/source_checks/test_current_thread_aborting_owners.py` | 4 章の、中断中かを見るのはヒープの外のメモリの持ち主（`NativeBuffer`・プールの `Return`）だけ |
| golden・abcheck・`RuntimeParityTests` | 作り替えで出力が変わらない（`docs/testing-architecture.md`） |

`scripts/source_checks` は C# のソースを読むだけで、ハーネスも Unity も要らない。CI（`.github/workflows/ci.yml`）で
毎回回る。例外の一覧を持つ検査は、直したら同じコミットで減らす（減ったのに一覧がそのままだと落ちる）。
