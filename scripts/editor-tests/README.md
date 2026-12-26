# EditMode テスト（Unity 実機）

headless ハーネスと golden は net8 で製品 C# を動かすので、Unity 固有の部分は検証できない。
ここは Unity Test Framework の EditMode テストで、その部分を実機（batchmode）で検査する。

| ファイル | 検査すること |
|---|---|
| `PersistenceTests.cs` | セッション・マスク・プリセットの保存と復元。読めないファイルを空保存で消さない、GUID が一時的に引けないだけのファイルを消さない（.orphan 退避と復元） |
| `WindowRestoreTests.cs` | ウィンドウが状態を失わない・古い状態に戻らない。プレビューの一時テクスチャがシーンを開いても破棄されない、Unity が落ちた後の起動ではレイアウトの古い編集内容でなく自動保存を読む（ドメインリロードではメモリ上の内容を使う） |
| `SampleUvUndoTests.cs` | スポイト位置（`ColorZone.sampleUV`）が Undo/Redo・ゾーン削除の Undo で色と対で戻る、プリセットには載らずセッションには残る（Undo の書き戻しは Unity のシリアライザなので実機で検査。対象は `IrocaEditingDocument`） |
| `UndoReloadScenario.cs` | 再読み込み・Play をまたいだときの編集と Undo（編集内容が残る・記録が残るバージョン（Unity 6）では前の編集をマスクごと戻せる・捨てるバージョン（2022.3）では空振りの Ctrl+Z で変わらない・その後の編集は取り消せる）。2022.3 の Undo の履歴はテストランナーの中と batchmode では再読み込みで空になるので、[UnityTest] でなくランナーなし・画面ありのシナリオ（`Run-EditorTests.ps1 -UndoReload`。両方のバージョンのホストで回す） |
| `Sdk/SdkBuildScenario.cs`（`SdkBuildFixture.cs` が合成アバター） | VRChat SDK のビルド（`-SdkBuild`）と Private でのアップロード（`-SdkUpload`）を通し、いろかの色替えがバンドルに入ることを確かめるシナリオ。SDK のパネルが要るのでランナーなし・画面ありで回す。Quest 向けは `-SdkBuild -BuildTarget Android`（モバイルのシェーダー・ASTC/ETC の形式も見る）。SDK が無いホストでは別 asmdef（`IROCA_VRCSDK_PRESENT`）なのでコンパイルされない。ログイン・権利の同意が足りなければ skip（終了コード 90）。詳細は `docs/testing-architecture.md` と `Run-EditorTests.ps1` の説明 |
| `UndoRestoreSignalTests.cs` | ウィンドウが「関係ない Undo では作り直さない」ための前提。文書（`IrocaEditingDocument`）の Undo/Redo では `undoRedoPerformed` より前に `OnAfterDeserialize` が来て、別のオブジェクトの Undo/Redo では来ない |
| `PreviewDownsampleTests.cs` | 拡大表示のクロップをフル解像度の配列から直接縮小する `BoxDownsampleRegion` が、切り出してから `BoxDownsample` したのとビット単位で同じになる |
| `UvChartMapPaddingTests.cs` | メッシュ右クリックの UV チャート地図が、半径の外を落とした持ち主だけを持つ形(`AssignPaddingBaked`)でも、`AssignPadding` してから同じ半径で引いたのとどの画素・マスクも同じになる |
| `ExportPipelineTests.cs` | 書き出しの手順（原本の読み込み・PNG 化・書き込み・import 設定の引き継ぎ・出力先の決定）。単体書き出しと一括書き出しが共有する `ExportPipeline` を直接呼ぶ |
| `MeshUvLocatorTests.cs` | 編集中のテクスチャを使うメッシュの探索（シーン → 同じ素材フォルダの Prefab、書き出し名 `_recolored` の追跡、手動指定、Read/Write 無効のメッシュで落ちない） |
| `MeshPartCacheTests.cs` | メッシュの探索結果を捨てて探し直す条件（使っていた Renderer が消えた・自動の結果でシーンが替わった。手動の指定は残っている限りそのまま）。シーンを替えて同じテクスチャを開くと「メッシュ」欄が None になっていた不具合の再発防止 |
| `MeshIslandOutlineTests.cs` | プレビューに重ねる UV の島の輪郭（内側の対角線を描かない、UV を重ねた左右対称のパーツでも輪郭が残る、Tiling / Offset） |
| `SceneMeshPickerTests.cs` | Scene でクリックした場所を求める（`SceneMeshPicker`）とプレビューに重ねる島の組み立て。手前の Renderer・UV、マテリアルのカリング、非表示のものを除く、スキンメッシュはポーズ込みの形。テスト用の物は開いているシーンの遠く（座標 1000）に置いて片付ける |
| `MaterialAppearanceTests.cs` | 「アバターの色」表示。マテリアルの色の設定の読み取り（標準のメインカラー、lilToon のメインカラー・色調補正・グラデーション・2nd / 3rd と UV0 以外の層、2nd のテクスチャとして開いたとき、シーンからの探索）と、それをプレビューに掛ける描画。lilToon の焼き込みシェーダーで描いたメインカラーが自前の掛け算の表と一致する（色空間の扱いが同じ）、拡大表示の切り出しが重ね描きの層（タイル・デカール）の位置まで全体を描いたものと一致する。lilToon が無いホストでは lilToon の段、`-Graphics` でないときは GPU の段を Ignore |
| `NonDestructiveTests.cs` / `NdmfProcessAvatarTests.cs` | 非破壊の色替え（レシピ → テクスチャ → マテリアル差し替え）。後者は NDMF を通した結合で、NDMF があるホストでだけコンパイルされる |
| `WorkingResolutionTests.cs` | 編集の作業解像度（`WorkingResolution`）。辺が 8192 以下なら元ファイルのまま、超えるときだけ取り込み後の寸法へ縮める。拡大表示に映す寸法は取り込み後の寸法。書き出しは常に元の解像度。縮小をテクスチャの生データから帯ごとに読む経路が、Color32[] の経路と同じ画素になる（RGBA32・ARGB32・BGRA32・RGB24）|
| `NdmfSupportTests.cs` | NDMF が使えないときの扱い。asmdef のバージョンの範囲（2.0 のベータ版も外す）を Unity がそのとおりに読んでいるか（入っているパッケージのバージョンから各 asmdef の define を照らす）。NDMF が入っていない・古い・新しすぎるときに、色替えするものがあれば VRChat へのアップロードを止めて直し方を案内するか。VRChat SDK があれば「Iroca Recolor」が NDMF と関係なく `IEditorOnly` で、アップロードの確認が NDMF より先に走り、NDMF が使えるときは素通しするか |
| `OptionalPackageRangeTests.cs` | 任意の依存（AI の Sentis・Inference Engine、MCP for Unity）の asmdef のバージョンの範囲（上限は次のバージョンのベータ版も外す `-0`）を Unity がそのとおりに読んでいるか。入っているパッケージのバージョンから、連携部分がコンパイルされるはずかを出して照らす |
| `RecipeRegistrationTests.cs` | 登録で `Iroca Recolor` が増えない（同じオブジェクトは 1 つにまとめる・同じテクスチャは置き換え・Undo）、旧保存形式の読み込み |
| `RecipeSyncTests.cs` | 外（Git の pull・バックアップからの復元など）で書き換わったレシピを、いろかのウィンドウが古い内容で上書きせず読み直す。ウィンドウ自身の保存・同じ中身での取り込み直し・Undo でレシピが前の中身へ戻ったときは、外からの変更と取り違えない |
| `LivePreviewTests.cs` / `NdmfPreviewFilterTests.cs` | シーンでのプレビュー（どこに何を映すかの規則、ウィンドウの結果を RenderTexture に書く受け渡し部分、レシピの出来上がりの貸し借り、NDMF のフィルタの呼び出し部分）。後者は NDMF があるホストでだけコンパイルされる |
| `SelectionMethodTests.cs` | 塗る範囲の選び方。欄の無いセッション・レシピ・プリセットは旧い選択、ウィンドウで作るゾーンと欄を省いた zones JSON は新しい選択になり、複製・保存と読み直し・Undo・詳細設定のリセットで選び方が変わらない |
| `RuntimeParityTests.cs` | 製品の実行環境（Unity の Mono）とテストの実行環境（ハーネスの net8）で再着色の出力が一致するか。golden の入力（`scripts/golden/cases/`）を製品経路（`IrocaAutomation.RecolorWithZones`）に通し、ハーネスの出力と比べる。塗る範囲の選び方は両方を回す（新しい選択は `scripts/golden/expected/`、旧い選択は `expected_old/`） |
| `RuntimeParityDumpTests.cs` / `RuntimeParityProbe.cs` | 塗りの実行系の突き合わせの、Unity 側の書き出し（`RuntimeParityDump` カテゴリ。比べない）。実物のテクスチャと自動調整後のゾーンを `PixelProcessor` に通し、段ごとの強度（診断のインターフェースで受け取る）・出力・浮動小数の式と関数の結果を書く。`RuntimeParityProbe.cs` は dev_safe の .NET 側（`_spike/runtime_parity/probe`）も同じソースをコンパイルする。`IROCA_RT_PARITY_OUT` が無ければ Ignore で、dev_safe の `scripts/runtime_parity.py` のときだけ回る |
| `MaskSuggestInferenceTests.cs` | AI マスク提案の実推論（パッケージの読み込み・モデルの変換とロード・推論）が Unity 2022.3（Sentis）と Unity 6（Inference Engine）で通るか。灰地の赤い円の中心をクリックし、円と提案マスクの IoU を測る。パッケージ未導入・モデル未配置なら Ignore。`IROCA_AI_REPORT` にパスがあれば結果を 1 行追記する。いろかのウィンドウを閉じたとき（推論のワーカーを手放す）の後も、作り直して同じように取れるか。モデルの変換で Assets に残った一時フォルダは、いろかのものだけを片付ける |
| `MaskSuggestZoomTests.cs` | AI マスク提案のズームの第 2 段（小さい部品の周りを切り出してもう一度推論する）が実推論で通るか。1024 四方の灰地の小さい赤い円をクリックし、ズームの結果を返すこと（右クリックの自動・細かい、自動調整の証拠）と、切り出しのエンコード・デコードが失敗したら第 1 段の提案を精密化して返すこと（テスト専用のフラグで失敗を起こす）を見る。パッケージ未導入・モデル未配置なら Ignore。`IROCA_AI_REPORT` にパスがあれば、ケースごとに範囲のハッシュを追記する（作り替えの前後で提案が同じかを比べる材料） |
| `MaskSuggestModelFilesTests.cs` | AI モデルのファイルの扱い（モデル置き場は全プロジェクト共有）。ほかの Sentis バージョンの変換済みキャッシュは長く使われていないものだけ消す、保存中に落ちて残った一時ファイルだけ消す、別の Unity が読んでいる最中のキャッシュも変換し直さずに読める。ダウンロードの途中で落ちた Unity の一時ファイルだけ消す（別の Unity がダウンロード中のものは消さない）。ウィンドウを描くときはモデルのファイルがあるかを見るだけで読み込まず、それでも準備済みとして扱う。Sentis の導入前に知らせる「.onnx の取り込みがぶつかるパッケージ」に、差し替えになる同じ名前の Sentis を数えない |
| `PerfBenchTests.cs` | 製品の実行環境（Unity の Mono）での再着色の速さ（`Perf` カテゴリ。品質は見ない）。`IROCA_PERF_CASES` が無ければ Ignore で、`Run-EditorTests.ps1 -PerfCases <json>` のときだけ回る（結果は出力フォルダの `perf.jsonl`） |
| `MemoryBenchTests.cs` | 製品の実行環境（Unity の Mono）でプレビュー相当の処理を繰り返したときの Mono ヒープとプロセスのメモリ（`Memory` カテゴリ）。Mono のヒープは縮まないので、見た目のメモリを決めるのはヒープの最大値。最後にプール・キャッシュを手放して GC し、OS へ返るかも記録する。`IROCA_MEM_CASES` が無ければ Ignore で、`Run-EditorTests.ps1 -MemCases <json>` のときだけ回る（結果は `mem.jsonl`。1 回の起動に 1 ケース） |
| `HiResSmokeTests.cs` | 大きなテクスチャ（8K・16K）を製品の経路に 1 回ずつ通す（`HiRes` カテゴリ。品質は見ない）。取り込み・原本の読み込み・マスクの保存形式・色替え・PNG の書き出しと読み戻し一致・シーンへのプレビュー（`-Graphics` のときだけ）・NDMF の差し替えテクスチャ・MCP の入口の、各段の時間とメモリを記録する。`IROCA_HIRES_CASES` が無ければ Ignore で、`Run-EditorTests.ps1 -HiResCases <json>` のときだけ回る（結果は `hires.jsonl`。16K は 20GB 前後使うので 1 回の起動に 1 ケース） |
| `FuzzAutomationTests.cs` / `FuzzPersistenceTests.cs` / `FuzzPngTests.cs` / `FuzzSupport.cs` | Unity の中でしか動かない入口のファジング（`Fuzz` カテゴリ）。シードから決まる入力（型違い・範囲外・壊れたファイル）を、自動化（MCP・静的 API）の依頼、保存ファイル（セッション・マスク・プリセット・レシピ）の読み込み、PNG の読み込み（`TryDecode` と `LoadImage` の突き合わせ）に流し、例外を外へ漏らさない・失敗した依頼がファイルを残さない・元のテクスチャへ書かない・ヒープの外の確保を漏らさない、を見る。`IROCA_FUZZ_SEEDS`（PNG は `IROCA_FUZZ_PNG_DIR`）が無ければ Ignore で、dev_safe の `scripts/fuzz/editor_fuzz.py` のときだけ回る（結果は `IROCA_FUZZ_OUT` の `summary.json` と `findings/`） |
| `WindowOutputParityTests.cs` | 色替えの経路どうしが同じ画素を出す（0.4.0 の計画の 0-2）。ウィンドウの確定段 = `SessionRecolor.Apply`（非破壊ビルドの入口。選択キャッシュに当たる 2 回目も）、ウィンドウの書き出し = 自動化 API の PNG。マスク（共通・ゾーンの塗らない・ここも塗る）を右クリックと同じメソッドで塗って比べる |
| `OldFormatLoadTests.cs` / `OldFormatFixtures.cs` | 古いバージョン（v0.1.0・v0.3.0）のプリセット・セッションのファイル・レシピを、今のバージョンが同じ中身として読む（0-2）。v0.1.0 のプリセットの優先度（layerIndex）の並べ替え、旧 bitpack のマスク。自動化 API がプリセットを並べ替えない今の食い違いも、4-3 で直すまで固定する |
| `DetailResolutionTests.cs` | 拡大表示の解像度の設定（「元の解像度」。0.4.0 の計画の 1-1）。取り込みで縮むテクスチャで、オフなら取り込み後の寸法、オンなら作業解像度で拡大表示を作り、変更後・変更前（「元を表示」）の切り出しとマスクの重ね表示が同じ格子・同じ範囲になる。切り替えても色替えをやり直さず、オフへ戻して縮めたものが確定段のジョブの縮めたものと同じ画素になる。確定段が走っている間に切り替えても、終わったときに設定どおりになる。差分表示の間の切り出しは、同じ範囲の変更前の切り出し（差分を描く相手。「元を表示」と同じメソッドで作るものと同じ画素）を持ってくる |
| `PreviewDiffShaderTests.cs` | 差分表示のシェーダー（`Hidden/Iroca/PreviewDiff`。0.4.0 の計画の 1-2）が、差分の定義（8 ビットの値で RGB の差の合計が 10 を超えた画素はそのまま見せ、それ以外を変更後の明るさから作った暗い灰色で覆う）どおりに塗るか。定義は製品ではシェーダーにだけあるので、テストに CPU で同じ定義を書いて比べる。しきい値の前後と暗い色（リニアのプロジェクトで 8 ビットの値へ戻すときの誤差が出やすい）を多めに入れる。シェーダーが配布物に入っているかも見る。描画の段は `-Graphics` でないときは Ignore |
| `NativeMemoryLifecycleTests.cs` | 手を止めたときの作業配列の縮小（0.4.0 の計画の 2-2）。計算が全部終わってからしばらく次の計算が無ければ、作業配列のプールの空きを返し、その間に計算が始まれば返さない（待つ時間はテストの間だけ短くする） |
| `TextureIOTests.cs` | Unity との境目でヒープの外のまま画素を読み書きするクラス（`TextureIO`。0.4.0 の計画の 2-4）。原本の読み込み（元の解像度・作業解像度）が `ExportPipeline.ReadSourcePixels` と同じ画素、PNG 化（`EncodeNativeArrayToPNG`）が `ExportPipeline.EncodePng` と同じバイト列になる。PNG 化を別スレッドから呼んでもメインスレッドと同じ。1MB の置き場を通したファイルへの書き込みが同じ中身で、置き換えがアトミック |
| `BenchSeams.cs` | 計測（MemoryBench・HiResSmoke）が名前で探す製品のメンバーの一覧と、それが今の製品にあるかの検査（`BenchSeamTests`）。計測は同じテストを基準のコミット（メンバーが private・まだ無いバージョン）にも当てて比べるので直接は呼ばない。名前を変えたら、計測を回す前にふだんのテストで気づく |

テストは配布パッケージ（`Code/`）の外に置いてあるので、ユーザーのプロジェクトには入らない。

## 実行

```powershell
# 1 回だけ: ホストに本体とテストをリンクする
.\scripts\Link-HostPackage.ps1 -HostProject "$env:USERPROFILE\Documents\Avatar_Projects\Iroca_Dev" -WithEditorTests

# 実行（ホストを Unity Editor で開いていないこと）
.\scripts\Run-EditorTests.ps1
```

`Run-EditorTests.ps1` は Unity を batchmode・BelowNormal 優先度で起動し、結果の要約と、
Unity とハーネスの出力が完全一致した件数を表示する。終了コードは失敗件数。
Editor を開いたまま回したいときは、Unity の Test Runner ウィンドウから `Iroca.EditorTests` を実行してもよい
（その場合 `RuntimeParityTests` は `IROCA_REPO` が無いので Ignore になる）。

テストは `Assets/IrocaEditorTests_Temp/` に一時アセットを作り、終わったら消す。

### コンパイルだけ確かめる（Unity を起動しない）

テストを書いたら、Unity を開く前に型の誤りを見つけられる。クラウドのセッションと CI でもこれは回る。

```powershell
dotnet build scripts/build-check/IrocaEditorTests.csproj
```

参照はテストの asmdef と同じ（本体・Unity Test Framework・Unity の NUnit）。Unity Test Framework は Unity と同じく
パッケージのソースから作る。パッケージはホストの `Library/PackageCache` から借りる（ホストを持たない環境は
`scripts/build-check/fetch-unity-test-framework.sh` で取る）。NDMF を使うテスト（`#if IROCA_NDMF_PRESENT`）は
NDMF が無いので外れる。詳しくは `scripts/build-check/README.md`。
