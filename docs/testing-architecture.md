# テスト構成（testing-architecture）

CLAUDE.md / `.claude/instructions/improvement-cycle.md` が「テスト構成の正」として参照する文書。
**clone から全テスト緑までの手順は `docs/development-setup.md` が正**（本ファイルは構成の説明）。
いつ何を回してどう採否を決めるかは `improvement-cycle.md` が正で、ここは仕組みを書く。
2026-08-03 に環境ごと再構築した際、旧版（ローカルのみ・git 非追跡）が失われていたため書き直した。
**再発防止のため本ファイルは git 追跡する**（テスト構成の説明であり秘匿情報は含まない）。
2026-11-21 に、テストの作り直し（役目の台帳・窓で行き着く状態の入口・基準の一本化）に合わせて構成の説明を書き直した。
経緯と決めたことは dev_safe の `docs/test-validity-audit-2026-11-20/`（README・`c6-plan.md`・`bridge.md`）にある。

## 大原則

- **製品 C#（`Code/Core/Pipeline/PixelProcessor.cs` ほか）が唯一の正。** テスト・計測・視覚レビューは
  必ず実 C# の出力を測る。アルゴリズムの Python 再実装は作らない（過去、Python プロキシが
  製品から IoU 0.26 乖離し、改善サイクルがプロキシを測っていた事故がある）。
- **段取りも製品のコードで動かす。** クリック → 自動調整 → 漏れの確かめ → 右クリックといった順番と分岐（段取り）は、
  ハーネスが製品の `AutoTuneFlow`・`SamProposalFlow`・`ZoneEdits`・`MaskWorkspace` を呼んで再生する。Python は段取りを
  持たない。AI の推論だけを onnxruntime に差し替える（下の「ハーネスの口と推論」）。2026-11-21 までは Python が段取りを
  書き写していて、製品に足した段を写し忘れる事故が段取りの層で残っていた。
- **品質は、利用者が窓で行き着く状態で測る**（下の「入口: 窓で行き着く状態」）。
- **GT（正解データ）は PSD のレイヤー情報が正。** `dev_safe/scripts/` の `build_*_gt.py` /
  `analyze_*_psd.py` で PSD から生成する。見た目の判断（基準色の明るさなど）の正解は、ユーザーが絵で選んだ答え
  （お手本。`dev_safe/Tests/exemplars/`）。

## 構成要素

### テストの役目と台帳（2026-11-20〜）

回帰テスト（`dev_safe/Tests/regression/test_*.py`）は、関数ごとに**役目**と**入口**を台帳
`dev_safe/Tests/regression/roles.json` に書く。落ちたときの意味を 1 つに決めるため。それまでは 1 本のテストに
仕様の契約・その時点の床・前の出力との突き合わせが混ざっていて、製品を変えるたびに「落ちたのは悪化か、凍結の都合か」を
仕分けていた（新しい選択方式を試したとき、落ちた 285 件のうち意味のある失敗は約 2 割だった）。

| 役目 | 正しさの出どころ | 落ちたら | 基準の付け替え |
|---|---|---|---|
| 契約（`contract`） | 仕様から言える不変条件（塗らない所は 1 画素も変わらない・α を保つ・同じ入力は同じ出力 など） | 不具合。直すまでコミットしない | しない（仕様を変えるときだけ） |
| お手本（`exemplar`） | ユーザーが絵で選んだ答えの幅 | 答えに反する。幅を動かさず製品を直す | ユーザーが選び直したときだけ |
| 物差し（`measure`） | 正解（PSD の GT・指定色・元の陰影）に照らした数字。凍結した基準からの退行床か、導入時の実測から決めた片側の上限・下限で見る | 正解に照らした数字の悪化（仕様違反とは限らない）。退行の幅と出力の絵で判断する | 採用したら基準を進める |
| 変化の検知（`change`） | 前の出力 | 「変わった」だけ。良し悪しは目で見る | 視覚レビューの承認 |
| 基盤（`infra`） | 測定器そのもの（ハーネス・キャッシュ・フック・基準ファイル・台帳） | 測定器の不具合。製品とは別に直す | — |
| 到達目標（`target`） | xfail（strict=False）の目標 | 落ちても通る。XPASS したら目標を進めるか、契約へ移す | — |

- 入口の語彙（台帳の `entries` が正）: `window_click`（状態 (a)）・`window_autotune`（(b)）・`window_edit`（(c)(d)）・
  `synthetic`（合成画像にテストが明示した設定）・`ops`（選択・再着色を通らない純計算）・`legacy_autotune`（証拠なしの
  自動調整。窓ではスポイト位置の無いゾーンでだけ通る予備の経路）・`fixed`（固定設定。今これを入口にするテストは無い）・
  `none`（基盤）。
- `dev_safe/Tests/conftest.py` が収集のときに台帳を読み、マーカー `role_<役目>`・`entry_<入口>` を付ける
  （`-m role_contract` などで選べる）。**台帳に無いテストは収集エラーになる**（xdist のワーカーでは setup のエラー）。
  実行の終わりに `[iroca] 回帰テストの役目ごとの結果` として役目ごとの件数を出し、落ちたものがあれば台帳の「落ちた意味」を添える。
- 消したテストは台帳の `retired` に、守っていたこと・最後の結果・行き先を残す（`test_roles_registry.py` が、消した関数が
  残っていないことと記録の形を見る）。
- 台帳には、そのテストが守る段がどちらの選び方で通るかも `selection` に書く（`classic` / `material` / `both` / `none`。空欄は
  収集エラー）。`classic` のテストは、`conftest.py` が実行中だけ `IROCA_MATERIAL_SELECTION=0` に固定する。固定しないと、新しい
  選び方ではその段を通らず、壊れていても通る。
- 前の出力との完全一致（画素数・出力ハッシュ・実測に合わせた上限）は、変化の検知として pytest の合否から外し、
  視覚レビューに一本化した（2026-11-21）。役目ごとの件数は変わりやすいので、台帳と実行の終わりの集計を正とする。
- テストを足すときの決まりは `improvement-cycle.md` の「テストを足す・変えるとき」。

### 入口: 窓で行き着く状態（2026-11-21〜）

品質を測る状態は、利用者が窓で行き着くものだけにする。

| 状態 | 中身 | Python の入口（`dev_safe/scripts/oneshot.py`） | ハーネスの口 |
|---|---|---|---|
| (a) クリックした直後 | 新しいゾーンの既定（許容範囲 0.2、ほかは `ColorZone` の既定）に、クリック位置（sampleUV）とクリックした 1 画素の色。自動調整なし。窓では、AI が使えないとき・設定「スポイトで色を選んだら自動調整する」がオフのときにこの状態になる（2026-11-23〜。既定はクリックで (b) まで進む） | `run(…, state="click")` | 通常の実行 |
| (b) 自動調整の後 | (a) → AI の証拠つき自動調整 → 漏れの確かめ（外す範囲を「ここは塗らない」へ書く）→ 塗る | `run(…)`（既定は `state="autotune"`） | `--oneshot` |
| (c) その後の手直し | (b) の後に許容範囲を動かす・塗り先を変える・項目を書く・シードを置く | `script(rgba, [*click_steps(xy, 塗り先), …])` | `--script` |
| (d) 右クリックの後 | (b) の後に右クリックの範囲の操作（ここも塗る・ここは塗らない・この部分だけ塗る・ここのマスクを消す） | 同上（「ここも塗る」は `measure_evidence_autotune.run_assisted`。右クリックは塗り残しの所 = 正解の中でまだ塗れていない所のいちばん内側。深さ 2 画素未満なら右クリックしない。2026-11-22〜） | `--script` |

- **選び方（新しい選択・旧い選択）の指定。** zones JSON のゾーンに `selectionMethod`（`"material"` / `"classic"`）を書けばそのとおりに選ぶ。
  書いていないゾーンと、`--oneshot`・`--script` が作るゾーンは、環境変数 `IROCA_MATERIAL_SELECTION` で決まる（`1` = material、`0` = classic、
  ほかの値は終了コード 2 で断る）。未設定なら製品の既定（`SelectionDefaults.ForNewZones` = material）。ハーネスが書く zones JSON
  （`--script` の `step<k>_zones.json` など）には、決まった選び方が必ず入る。
- **測定器の側の扱い（dev_safe）。** いまの選び方は `fixtures.selection_method()` が答える。キャッシュの鍵の印
  （`+classic` など）は、測る DLL の既定と違うときだけ付く。計測の JSON は `selection` を持ち、製品の既定でない選び方の結果は
  基準にできない。視覚レビューは、出荷の既定でない指定（IROCA_* の印がある）で測った比較を承認しない。
- **Python 側の入口は `oneshot.py` の 1 つ。** 画像とクリックと塗り先を受け取ってハーネスを呼ぶだけで、段取りは持たない。
  新しいゾーンの既定値は手で写さず、製品のソース（`ColorZone.cs`・`EditingSession.cs`・`ZonesJsonDefaults.cs`）から読み、
  zones JSON に全項目を書く（JSON の既定と窓の既定は違う項目があるため）。被写体のケースを (a)(b) で塗る口は
  `dev_safe/Tests/regression/window_cases.py`。結果のキャッシュの鍵には DLL・onnxruntime・ONNX・テクスチャ・
  **クリックの位置**・塗り先・ゾーンの全文・このファイルが入る（置き場は `_harness_cache/results/oneshot`、
  無効化は `IROCA_RESULT_CACHE=0`。出力は入力との XOR を縮めて置き、使われなくなった DLL の分は掃除で消える。
  「キャッシュの効率」の節）。
- **画像は製品と同じ下原点で渡す。** numpy の配列（上原点）を上下反転してハーネスへ渡し、出力を戻す。クリック (x, y) は
  sampleUV ((x+0.5)/w, 1 − (y+0.5)/h) になる。2026-11-21 までの Python の写しは自動調整・塗りを上下が鏡写しの世界で回していて、
  向きを直すと開発側 198 件のうち 73 件の出力が変わった（dev_safe の `bridge.md`）。
- **クリックは面の内側から選ぶ**（`dev_safe/measure_click_position.py` の `pick_clicks`。正解の範囲の中で、明るさ V が分位に
  近い画素のうち、部品の縁からいちばん遠い画素）。前の選び方（V が分位にいちばん近い画素のうち走査順で最初）は、
  半数以上が部品の縁の 1 画素目（隣の部品との混色）に乗っていた。前の位置は `pick_clicks_edge` と、名前つきの床の台帳
  `dev_safe/Tests/regression/pinned_clicks.json`（`edge-pXX`）に残る。クリックは p05〜p99 の 6 か所で、開発に使うのは
  p25・p50・p95、使わないのは p05・p75・p99（`tools/workflow_contract.py` の `CLICKS`）。
- **固定設定（`fixtures.make_zone`。許容 0.20・明度の保持 0.85・境界のぼかし 0.30・台帳のサンプル色・sampleUV なし）は
  品質の関門に使わない。** 利用者が手でスライダーを合わせない限り窓では行き着かない状態で、2026-11-20 にユーザーが
  「普通に使っていて直っているのならテストが悪いだけ」と判断した。今は合成の契約テストと abcheck の固定のシナリオで使う。
- 証拠なしの従来の自動調整は、窓ではスポイト位置の無いゾーン（色を数値で入れた・プリセット・自動化）でだけ通る予備の経路で、
  `test_fallback_autotune`（基準 1 つ）と `test_autotune_accuracy` の契約が見る。
- 条件の機械定義は `tools/workflow_contract.py` の `WORKFLOWS`（`click`・`oneshot`・`assisted_include`・`oracle_masked`・
  `fallback`。固定設定の `fixed`・`fixed_excluded` は使う所が無くなり 2026-11-23 に外した）。条件を合算して「製品品質」と報告しない。主な条件は `pytest -m oneshot` /
  `-m assisted_include` / `-m oracle_masked` で個別に回せる。`oracle_masked` は PSD の部位レイヤーから合成した除外を与えた
  従来の自動調整で、理想の部位情報を与えた上限性能（実ユーザーや AI のマスクの精度ではない）。
- GT は採点とクリック位置の選び方に使い、処理の入力に GT のマスクを渡さない（除外の契約を見る変種のように、
  明示した検査を除く）。
- **回帰なし・満足基準の達成・未計測（skip）は別の結果。** ワンショットの満足基準は precision_design ≥ 0.98・
  recall ≥ 0.95・残存島 ≤ 0.5% で、到達目標（xfail）として出す。

### 新しい選択の領域ごとの追跡（`--explain`）

新しい選択（素材の地図 `MaterialMap`）の段が、領域ごとに「なぜ塗った・塗らなかったか」を記録する（`Code/Core/Selection/Material/MaterialTrace.cs`）。
- 記録は呼び出し側が渡す。`--explain <dir>`（デバッグの記録がある）ときだけ `PixelProcessor` が作り、無ければ null で段は何もしない（出力・速さ・メモリは変わらない）。選ばれなかった理由は「最初の具体的な断り」を残す（別の素材は、後の具体的な断りに譲る）。色移りの段の断りと後の段の断りは「最後に試した段」の欄へ入り、理由の欄を上書きしない。
- 各段の関数が自分の中で `trace?.Enter / Drop / Reject` を呼ぶので、段を足せば記録も段の関数に書く（段の順序を別の場所へ写さない。`--regiontable` もこの記録から読む）。理由の種類は `MaterialReason`、量としきいの意味は各値のコメント。
  段の名前（`MaterialStage`）は 1 つの段に 1 つ。順番と関数の対応は `docs/pipeline-stages.md` の S-T5 の表。
- 段が終わるたびに `trace?.EndStage` が、記録と実際の選択を突き合わせる。記録せずに選択を変えた段は「記録なし」（`Unrecorded`）として履歴に残り、`--explain` が標準エラーに出す
  （dev_safe の `test_selection_trace.py` が 0 を確かめる）。
- `zone<i>_material_steps.tsv`（履歴。起きた順に、領域・段・足した / 外した / 足さなかった・理由・その後の扱い・量・しきい）。上の表が「最後の答え」、こちらが「そこまでの道のり」。
- `call<n>/zone<i>_material_trace.tsv`（領域ごと: 面積・代表色・素材・入った段・外した段・理由の段・理由・量・しきい・最後に試した段と理由・広げても戻さなかった印（kept_out）・最終・色移り・帯・選択段の強さの平均）と `zone<i>_material_trace.png`（理由ごとの色。最後に選ばれた領域は明るく、選ばれなかった領域は暗く。凡例は同じ call の `legend.json` の `materialTraceLegend`）。
- 面の中でそろえる段が変えた領域には、段 `Face` と理由 `FaceAdded`・`FaceDropped`（量は、そろえる単位の中の選ばれた画素の割合。しきいは過半。押した領域のある単位は、その割合まで下がる）が付く。単位は面で、面ごとそろえるとまだらになる面だけは、中を浅い谷でも分けた部分。先に管の段が外していれば、外した段 `Tube` は履歴に残る。
- 塗った色と同じ色の片を足す段が足した領域には、段 `SameColor` と理由 `SameColorAdded`（量は、片の中の同じ色の画素の割合）が付く。平らに塗った同じ色の部品の扱いを広い方にそろえた領域は、段 `FlatColor` と理由 `FlatColorAdded`・`FlatColorDropped`。細かい模様でそろえた領域は、段 `Pattern` と理由 `PatternAdded`・`PatternDropped`。許容範囲を下げて外した領域は、段 `Narrow` と理由 `NarrowTooFar`。つまみで広げた後のそろえ直しは段 `Widen` で、面の残りを足した領域が `WidenRejoined`、過半に届かず外した領域が `FaceDropped`、模様なら `WidenPatternRejoined`・`PatternDropped`（量はどれも、入った画素の割合。しきいは過半）。
- 選んだ領域からなだらかに続く淡い所を色移りの升にした領域には、段 `Tint` と理由 `TintSoft` が付く。囲まれた淡い島でも、全部塗ると決まった面の中のツヤだけでできていて、
  もっと淡い選んだ領域に接しているので升にしなかった領域は、「最後に試した段」の欄に `Tint` と `TintBetweenPainted` が残る。
- 素材をまとめる判定は `zone<i>_material_merge.tsv` に、素材の組ごと（`P` の行: 距離・白さ・なだらかな接触の割合・影らしいか（shade）・まとめたか（merged））と、領域ごとのまとめる前の素材（`R` の行）で出る。
- 画素の強さは、領域の答えだけでは決まらない（縁・細い線・混色・升）。`zone<i>_pixel_rule.png` が、強さを決めた式（`MaterialPixelRule`）ごとの色で、強さが 0 の画素は暗い。凡例と画素数・強さの平均は `legend.json` の `pixelRules`。
- `zone<i>_data_regions.png`（画素ごとの領域の番号）と `zone<i>_data_pixels.png`（式の番号・選択の段の強さ・最後の強さ）は、比べる道具が読む。
- **2 つの版の答えが最初に分かれた段を出す**: `python dev_safe/scripts/trace_diff.py <前> <後> --texture 絵.png --click X,Y`（前・後は DLL・コミット・`worktree`。`--subject <被写体> --click p50` も可）。
  領域の地図 → 素材の地図 → 自動調整 → 選択の段 → 画素の強さ → 後の段 → 再着色 の順に比べ、変わった画素を、最初に分かれた所へ割り振る。いちばん上が原因の候補で、下は引かれて動いただけのことが多い。
  見ていない素材の変化を全部出す dev_safe の `_spike/ai_model_2026-12-29/unseen_diff.py` は、`--trace` で同じ物を場所ごとに出す。履歴を書き出す版どうしでだけ使える。
- `--regionselftest` に、記録が段の動き（ツヤ・管の明度の端・無彩の守り・面の中でそろえる・広げる・色移り）と合う場面がある。

### ハーネスの口と推論（2026-11-20〜21）

ハーネス（`scripts/headless-run/`）は `Code/Core` 全部と `Code/MaskSuggest/Ops` を同じアセンブリに取り込む
（`HarnessSources.props`）。窓の段取りを再生する口は次のとおり。

| 口 | 中身 | 呼ぶ製品の部品 |
|---|---|---|
| `--sam-propose <in.raw> --u <u> --v <v> --gran auto\|fine\|coarse --use evidence\|region --out <mask.raw>`（`SamPropose.cs`） | AI 提案 1 クリック分。標準出力は `SAMPROPOSE {…}`（ズームの有無・切り出し・背景まで広がった印・選んだチャネル・スコア・推論の来歴）。`--emit-dir` で段ごとの中間を書く | `SamProposalFlow.RunSynchronously`（後処理は Ops の `SamProposalSteps` ほか） |
| `--oneshot <in.raw> <mask.raw> <zones.json> <out.raw> --zone i`（`Harness.Oneshot.cs`） | 状態 (b)。ゾーン i を自動調整し、外す範囲を「ここは塗らない」として書き、全ゾーンを塗る。標準出力は `ONESHOT {…}`（調整後のゾーンの全項目・method・provenance・leak・evidence・failure・evidenceDiag）。`--emit-dir` で証拠・漏れの塊ごとの提案・調整後の zones JSON を書く。スポイト位置が無いゾーンは製品どおり証拠なしで回る | `AutoTuneFlow`（証拠と漏れの提案は `SamProposalFlow`）→ `TuneResult.ApplyTo` → `AutoTuneFlow.DropIncluded` → `MaskWorkspace.ApplyRegion(DontPaintHere)` → `PixelProcessor` |
| `--script <scenario.json> <in.raw> <out-dir>`（`Harness.Oneshot.cs`） | 窓の操作の列を再生する。手ごとに標準出力の `SCRIPT {…}` の 1 行と、出力・zones JSON・マスク（台本の `emit` が all なら手ごと、last なら最後の手だけ） | 下の表 |
| `--cloth-area <mask.raw>`（`--oneshot` と、ふつうの実行に付ける。`--script` では台本の、`--session` では手ごとの `"clothArea": "<mask.raw>"`） | 布の場所（テクスチャを貼るメッシュの UV の島の中。0/255・下原点。製品では `MaskSnapshot.clothArea`）を渡す。渡さなければ、メッシュが見つからないときと同じ。`--viastate` を付けると、保存の形（`MaskState.clothArea`）を通してから塗る。`oneshot.py` では `cloth=`（bool の配列・上原点） | `MaskWorkspace.SetClothArea`・`ClothAreaCodec` |
| `--sam-mirror`（`--oneshot`・`--script` に付ける。**切り分け専用**） | 推論の側だけ画像と UV を上下反転して渡し、返った範囲を戻す。2026-11-21 までの Python の写し（鏡写しの世界）を再現し、向きの差とほかの差を分けるのに使った。製品には無い | — |

`--script` の手（UV は下原点）:

| 手 | 窓の操作 | 呼ぶ部品 |
|---|---|---|
| `eyedropper`（`"new": false` なら今のゾーンの色を取り直す） | スポイト | `ZoneEdits.SampleColorAt`・`NewZone`・`SetNewSample`・`ApplySample` |
| `target` | 塗り先 | `ZoneEdits.SetTarget` |
| `autotune` | 自動調整（`--oneshot` と同じ） | `AutoTuneFlow` ほか（上の表） |
| `region`（`action` は `PaintHere`・`DontPaintHere`・`OnlyThisPart`・`ClearHere`、`common` で全ゾーン共通） | 右クリックの範囲の操作（用途 Region の AI 提案） | `SamProposalFlow`・`ProposalMaskTransfer`・`MaskWorkspace.ApplyRegion` |
| `tolerance` | 許容範囲のスライダー | `ColorZone.SetToleranceManually` |
| `zone` | 操作するゾーンを選ぶ | — |
| `seed`（`"clear": true` で外す） | 連続領域のシード（「指定」+ クリック・Shift+クリック） | `ZoneEdits.SetFloodFillSeed`・`ClearFloodFillSeed` |
| `set` | ゾーンの項目・処理の設定を窓の欄と同じ経路で書く（窓に欄の無い項目・範囲の外はエラー） | `ZoneEdits`・`ColorZone` |

- **推論**: 製品は MobileSAM の ONNX を Sentis で走らせ、ハーネスは同じ ONNX を onnxruntime（CPU）で走らせる
  （`OrtSamInference.cs`。Ops の差し替え口 `ISamInference` の実装で、前処理・座標・後処理・段取りは製品の C#）。
  onnxruntime はハーネスだけが使い、製品・配布物には入らない。版は `Harness.csproj` の `OnnxRuntimeVersion`（1.29.0）で、
  dev_safe の Python の onnxruntime と同じ版にそろえる（変えるときは両方を同時に）。
- **全体の埋め込み**: 既定ではハーネスがその場でエンコードし、`--sam-cache` の控え（`oneshot.py` では
  `_harness_cache/oneshot_samemb/t<スレッド数>`）に置く。控えの鍵はエンコーダの入力の中身・エンコーダの ONNX・
  onnxruntime の版・スレッド数。`--sam-embedding` で凍結した埋め込みを渡すこともできる（推論の実行系の切り分け用）。
- **スレッド数**（`--sam-threads`）: デコーダの出力の最後のビットが onnxruntime のスレッド数で変わる（最大差 7.6e-5）ので、
  `oneshot.py` は PC のコア数に依らないよう 4 に固定する（`SAM_THREADS`）。0 は onnxruntime の既定。
- 切り替えの前に確かめたこと（2026-11-21、開発側 198 件。`bridge.md`）: `--oneshot --sam-mirror` は前の Python の写しと
  採点が 198 件とも一致した（写しの誤りは見つからなかった）。スレッド数を 4 に固定しても出力は変わらなかった。
  ハーネスのエンコードと凍結した埋め込みは 33 被写体でビット一致した。
- 前からある `--autotune`（証拠を先に渡す。漏れの確かめはしない）も、中身は `AutoTuneFlow`。合成の契約テストと予備の経路が使う。

### 製品の推論（Sentis）とハーネスの推論（onnxruntime）の突き合わせ（2026-11-23〜）

上の計測はどれも「onnxruntime の世界の数字」なので、製品の Sentis（GPU・CPU）と同じ結果になるかを別に測る。
Unity は書き出すだけ（EditMode の `scripts/editor-tests/SamParityDumpTests.cs`。カテゴリ `SamParity`。環境変数
`IROCA_SAM_PARITY_OUT` が無ければ Ignore なので、普段の EditMode では 2 件のスキップになる）、比べるのは dev_safe の
`scripts/sam_parity.py`。

```powershell
# テスト用 PC で 1 本（入力を作る → Unity の Sentis 入りのホストで書き出す → 同じ入力をハーネスで回して比べる）。
# --remote を付ける（つながらないとき手元で Unity を起動しない）。結果は dev_safe/_spike/sam_parity/<label>/ の report.md・report.json
.\.venv\Scripts\python.exe tools/remote_test.py --remote --fetch dev_safe/_spike/sam_parity/<label> -- dev_safe/scripts/sam_parity.py run --label <label>
# 試し（先頭の 1 被写体と合成の絵だけ。約 2 分）
.\.venv\Scripts\python.exe tools/remote_test.py --remote --fetch dev_safe/_spike/sam_parity/smoke -- dev_safe/scripts/sam_parity.py run --label smoke --subjects 1
```

- **いつ回すか**: 出荷の前。onnxruntime（`Harness.csproj` の `OnnxRuntimeVersion`・dev_safe の Python）・Sentis（ホストの
  `com.unity.sentis`）・ONNX（モデルのファイル）のどれかの版を変えたとき。AI の前処理・後処理（`Code/MaskSuggest/Ops`・
  `SamNativeOps`）か、推論のサービス（`Code/SentisIntegration`）・自動調整の段取り（`AutoTuneFlow`・`AutoTuneService`）を変えたとき。
- **入力**: 開発側の被写体（`subjects.json` の subjects。ホールドアウトは使わない）の p50 のクリック（用途 証拠・粒度 自動 =
  自動調整が頼む提案）とその自動調整、視覚レビューの状態 (d) の右クリック（`run_assisted` の点。塗り残しの無い被写体は無し）、
  合成の絵（円・小さい円・形。テストの中で作る）。テクスチャは下原点の raw（ハーネスの in.raw と同じバイト）で渡し、
  元の PNG を製品の読み込み（`PngFileDecoder`）で読んだ画素とも比べる。公開リポのテストは素材を持たず、一覧の JSON
  （`IROCA_SAM_PARITY_CASES`）を dev_safe の台本が作る。
- **Unity 側**（`Run-EditorTests.ps1 -SamParity [-SamParityCases <json>] [-SamParityOut <dir>]`、ホスト `Iroca_U2022`・`-Graphics`）:
  GPU と CPU のバックエンドを 1 本ずつ（GPU の失敗の数を上限にして CPU だけを使わせる。`-nographics` では GPU の方は Ignore）。
  書き出すのは (1) 全体の埋め込みとエンコーダの入力、(2) その埋め込みでクリックの点をデコードした logits・スコア（サービスの
  デコーダを直に呼ぶ）、(3) 1 クリックの最終の提案（範囲・flood・ズームの有無・切り出しの矩形・切り出しの埋め込みと logits）、
  (4) 窓の 1 クリック目（`ZoneEdits` のスポイト → 塗り先 → `AutoTuneService` + 本物の推論 → 外す範囲を「ここは塗らない」へ →
  `PixelProcessor`）の調整後のゾーン・漏れの確かめ・外した範囲・塗った出力。サービスの内部は名前で読む（名前を変えたら直す）。
- **選び方**: `--method`（既定は新しく作るゾーンの既定の material。classic は漏れの確かめまで比べる）。material の自動調整は画像を
  正準の向きにそろえてから推論するので、下の「dec」の比べ方は classic の自動調整と提案だけでする。
- **比べ方**: ハーネスを 2 つの世界で回す。「ort」= onnxruntime だけ（今の計測そのもの。`--sam-propose`・`oneshot.script` の
  スポイト → 塗り先 → 自動調整）、「dec」= 全体の埋め込みだけ Sentis のもの（`--sam-embedding`。デコーダ・切り出しは
  onnxruntime）。埋め込みの差（エンコーダ）と logits の差（デコーダ）を分け、前処理は Unity（Mono）が作ったエンコーダの入力を
  Python の onnxruntime に入れてハーネス（.NET）の埋め込みとビットで比べる。塗りの実行系（Mono ↔ .NET）の差は、Unity の調整後の
  ゾーンをハーネスで塗り直して Unity の出力と比べて分ける（対照: ハーネス自身の調整後のゾーンの塗り直しが `--script` の出力と一致）。
- **合否の目安**: 最終の提案の IoU ≥ 0.99・flood とズームの判定と切り出しの矩形の一致・調整後の値の一致（差 ≤ 1e-5）・
  外した範囲の一致・塗った出力の完全一致。外れた件は report.md の表に「外れ」で出て、1 件でもあれば終了コードが 0 でなくなる。
- 作業の置き場（埋め込み・logits・出力。19 テクスチャで数 GB）は相手の `%TEMP%\iroca-sam-parity\<label>` で、`run` の最後に消す。
- 実測（2026-11-23、G83・Iris Xe。開発側 19 テクスチャ・提案 59 件・自動調整 36 件。993 秒のうち Unity 327 秒）: 前処理は 22/22 で
  ビット一致。全体の埋め込みの相対 L2 は中央値 2.6e-6・最大 6.6e-6（GPU・CPU とも）。最終の提案は 56/59 がビット一致・IoU の最小
  0.999988、flood・ズーム（8 件）・矩形の不一致 0。自動調整の調整後の値と外した範囲は 36/36 で一致。塗った出力は 10/36 だけ
  ビット一致だが、違いは全部が塗りの実行系（Mono ↔ .NET）の分で、推論の違いで変わった出力は 0。計測の数字は、この顔ぶれでは製品の
  推論の結果と同じ値になる。記録は dev_safe の `docs/sam-parity-2026-11-23.md`。

### Unity とハーネスの計算を 1 ビットまでそろえる（2026-12-29〜）

テスト・計測・視覚レビューはどれもハーネス（.NET）の出力を見る。製品は Unity（Mono）で動く。ソースは同じだが、Unity 2022.3 の
Mono は float の式の途中を倍精度のまま次の演算へ渡し、.NET は 1 演算ごとに float へ丸める。色は整数なので、理屈の上で同点に
なる比較・しきい値ちょうどの比較が多く、末尾の誤差が答えを決める所では、2 つの実行系が別の答えを出す。領域の地図のような上流で
割れると、後の段の判定が続けて変わり、テストが見ている絵と利用者の絵が目に見えて違う。

- **決まり**: `Code/Core` と `Code/MaskSuggest/Ops` の float の式は、1 演算ごとに `(float)` で丸める（明示の変換は Mono でも丸める。
  .NET の結果は変わらない）。`Mathf.Lerp`・`Color.RGBToHSV`・`Color32.Lerp` のように中で演算を重ねる UnityEngine の関数は使わず、
  `FloatOps` を使う。double の式は両方で同じなので、そのままでよい。
- **見張り**は 4 つ。上ほど速く、いつも回る。

| 見張り | 見る物 | いつ回るか |
|---|---|---|
| `scripts/source_checks/test_float_rounding.py`（`scripts/float-check`） | 丸めていない float の式が 0 件か（コンパイラの解析） | source_checks・CI |
| `RuntimeParityTests`（EditMode） | golden の入力を製品の入口（`IrocaAutomation.RecolorWithZones`）で塗り、ハーネスと**完全一致**か。選び方は両方 | EditMode の全件 |
| dev_safe の `scripts/runtime_parity.py` | 実物の 4K で、自動調整の計算と塗りが 1 ビットも違わないか。違えば、どの段・どの領域の判定で割れたかを出す | 選択・再着色の計算を大きく変えたとき・出荷の前 |
| dev_safe の `scripts/sam_parity.py` | 本物の推論（Sentis）を通した、窓の 1 クリック目の結果が同じか（下の節） | 出荷の前・推論まわりを変えたとき |

- 丸めていない式が見つかったら、`FloatCheck.dll … --fix Code/` が書き足す（`test_float_rounding.py` の冒頭）。
- `runtime_parity.py` の回し方: `prepare --clicks p05,p25,p50,p75,p95,p99`（テスト用 PC。`--work` と `--fetch` で持ち帰る）→
  `net --brief`・`unity --brief`（開発機）→ `compare --brief`。違う件が出たら、`--only <件>` で `--brief` なしに回すと、段ごとの値と
  領域ごとの判定の表を比べる。`unity --core <ソースの置き場>` は、作業ツリーと違う版を Unity の中で回す。`bench` は、前後の版の速さを同じ
  Unity の中で交互に測る（.NET の速さと Mono の速さは同じ向きに動くとは限らない）。
- **新しい既定に替えたら、見張りも新しい既定を見ているかを確かめる。** 2026-12-26 に塗る範囲の選び方の既定を替えたとき、
  `runtime_parity.py`・`sam_parity.py` は旧い選び方に固定したままで、3 日間、出荷する計算を見ていなかった。いまは `--method` の既定が
  新しく作るゾーンの既定になっている。
- **差を許容の中に入れて通さない。** `RuntimeParityTests` は「最大差 2・1% まで」を通していて、4 件が毎回わずかに違っていた。
  値 1 の違いは、判定が割れうる所がある印だった（実物では、同じ原因で約 6,000 画素・最大 143 階調の違いになっていた）。
- 経緯と実測は dev_safe の `docs/runtime-parity-2026-12-29.md`。

### ファジング（2026-11-28〜）

決まった入力では通らない所を探すために、シードから決まる入力を大量に流す道具が dev_safe の `scripts/fuzz/` にある
（普段の回帰・フックには入っていない。回し方・検査の根拠・回したシードの範囲と結果は、そこの `README.md`）。
入力は合成したものだけで、製品のソースは写さずそのままコンパイルに取り込む。実行はテスト用 PC。

| 道具 | 対象 | 検査 |
|---|---|---|
| `pipeline_fuzz.py` | ハーネス経由の再着色（通常実行・`--session`・`--script`） | 例外・ハング、α の保持、除外した画素が変わらない、決定性、保存形式経由・一括・選択キャッシュの使い回しと単発のバイト一致 |
| `native_fuzz.py` | PNG デコーダ、マスクの保存形式の復号 | 決まり以外の例外、解放漏れ、境界の外への書き込み、正しい入力の往復・画素一致 |
| `model_fuzz.py` | ビット詰めのマスクとその編集、UV チャート、切り出しと座標の変換 | 素朴な `bool[]` の参照実装と手ごとに全画素を照合 |
| `editor_fuzz.py` + `scripts/editor-tests/Fuzz*Tests.cs` | Unity の中でしか動かない入口（自動化の依頼・保存ファイルの読み込み・Mono の上の PNG） | 例外を漏らさない、失敗した依頼がファイルを残さない、解放漏れ、`LoadImage` との画素一致 |

入力は、製品の正しい利用で行き着く値（valid）と、範囲外・壊れた入力（hostile）に分ける。valid での失敗はすべて不具合の候補、
hostile は処理されない例外・クラッシュ・ハングだけを数える。入口を足したとき（新しい保存形式・新しい自動化の道具・unsafe な
読み書きを持つ部品）は、該当する道具に対象を足して回す。

### 基準（凍結した物差しの値）

基準は「正しい値」ではなく「採用した時点の値」。付け替えるときは、独立した正解（PSD の GT・お手本・指定色）に照らして
良くなったかをコミットに書く（9 月以降の付け替え 27 件のうち、正解に照らして前へ進めたと言えたのは 5 件だった）。

| 基準（`dev_safe/Tests/Baselines/`） | 中身 | 読むもの | 作り直し |
|---|---|---|---|
| `generalization_reference.json`（1 つの基準） | 節 cases（33 被写体 × 面の内側の 6 クリック = 198 件。位置・縁からの深さ・部品の中での色の割合も）、pinned（名前つきの床の位置）、assisted（状態 (d) の 33 件）、flip（上下反転の 33 件） | 汎化レポートの compare・`test_autotune_evidence`（標準の床・名前つきの床）・`test_assisted_include`・視覚レビューの退行の判定 | `generalization_report.py run --label <名前>` → `freeze <JSON>`（節がそろわなければ凍結しない） |
| `color_reference.json` | 色の物差し（塗り上がりの地色と指定した色の差） | `color_report.py compare` | `color_report.py run` → `freeze` |
| `quality_gate_reference.json` | 品質の物差し（`compute_all_metrics` の値。全件 171 ケース） | `test_recolor_quality_gate` | `quality_report.py --freeze` |
| `phantom_edges_reference.json` | 元に無い線の組と、塗りの足りない点（`dots`。2026-12-29〜） | `test_phantom_edges*` | `phantom_edges_report.py run` → `freeze` |
| `fallback_autotune_baseline.json` | 予備の経路（位置の無いゾーン）の選択 | `test_fallback_autotune` | `measure_fallback_autotune.py --baseline` |
| `refactor-pre/*.json` | 合成・シード・部位マスク・プロキシ表示・AI 提案の E2E・細い描き込みの基準 | それぞれのテスト | それぞれの `measure_*.py --baseline`（細い描き込みは `--freeze`）。コマンドはテストの冒頭 |
| `gt_tolerance_overrides.json` | GT 許容の理由つきの上書き（下の「GT の 3 値と二本立ての採点」） | 採点 | 手で書く |
| `holdout_log.jsonl` | ホールドアウトを見た記録 | `holdout_eval.py` | 追記だけ |

- 1 つの基準は、2026-11-21 にそれまでの `refactor-pre/evidence_autotune_baseline.json`・`assisted_include_baseline.json`
  （`measure_evidence_autotune.py --baseline` / `--assisted-baseline` が書いていた）と汎化レポートの基準をまとめたもの。
  それまでは片方だけ進めると食い違った。今は freeze 1 回で、汎化の比較・pytest の床・視覚レビューの退行の判定が同時に進む。
  比べる余裕は pytest と視覚レビューで同じ `tools/workflow_contract.py` の `SELECTION_SLACK`。
- 品質の物差し（形・コントラスト・ノイズ・境界・範囲の外の変化）は、2026-11-21 に被写体に依らない絶対のしきい値の合否から外し、
  凍結した基準からの退行（片側。余裕は `quality_report.REL_SLACK` の 0.02 で、仮の値）を見る物差しに下げた。新しい入口で絶対のしきい値に 88 件が違反したが、
  パネルを目で読むと大半は問題が無く、指標が目と合っていなかったため。**物差しは確かめてから関門に使う**
  （お手本と同じ向きの答えを出すか・過去にユーザーが見つけた悪化を捕まえるか・ユーザーが良いと言った変更を止めないか）。
- 基準のファイルの有無、1 つの基準の節の揃いと指標値が有限なこと、品質の物差しの基準の全件は `test_baselines_present` が見る
  （欠ければ fail。ONNX などの環境不備による skip とは区別する）。一覧の控えは dev_safe の `Tests/README.md`・
  `Tests/Baselines/README.md`。

### 汎化の物差しとホールドアウト

**汎化の物差し**（2026-10-23〜、`dev_safe/scripts/generalization_report.py`）: ホールドアウトを見る前に、手元の被写体で
過学習しない変更かを確かめる。回帰の被写体は件数より描いた人（アバター）の数が少ない（33 被写体で 9 組）ので、
`subjects.json` の `subject_groups` でアバターごとにまとめる。`run` は状態 (b) を 被写体 × 6 クリック（198 件。cases）で回し、
加えて名前つきの床の位置（pinned）・右クリックの後（assisted）・上下反転（flip）を測る（DLL は `_harness_cache/builds/` へ
写して使い、ハーネスは常駐させる）。`compare` はアバター別の平均・きっかけのアバター（`--motivated-by`）を除いた平均・
ケースごとの退行床・素朴な基準線（クリック画素の色から CIELAB ΔE76 ≤ 16 の球、design IoU で採点）に 0.05 以上負けた数・
位置の幅（被写体ごとの 6 クリックの design IoU の最大 − 最小）のアバター平均・反転で変わった件数を並べて採否の目安を出す。
`sweep` は定数の掃引から台地とアバター単位の交差検証（LOAO）を出す。`--sieve` は 1 件で不合格が決まる違反で途中で止める。
`compare` と `holdout_eval.py` は差の確からしさも出す（2026-11-16〜、`dev_safe/scripts/cluster_stats.py`）。アバター平均の Δ に、
アバターを復元抽出するブートストラップの 95% 区間と、符号反転の並べ替え検定の p を付ける。同じアバターの被写体・クリックは
独立でないので、アバターを単位にする。採否の決まりは `improvement-cycle.md` の「採否の物差し」。
2026-12-12 から、`compare` と summary の判定はユーザーが「同じ色なので塗られて当然」と答えた被写体を除く「部位で採点する被写体」で行い、
受け入れた被写体は別の行に出す（一覧は dev_safe の `Tests/exemplars/extent_judgements.json`、集計は `scripts/verdict_summary.py`）。
退行床は全ケースのまま。pytest の終わりに基準の良し悪しの数（満足・広く塗った）も出る。

**色の物差し**（2026-11-18〜、`dev_safe/scripts/color_report.py`）: 塗り上がりの地色が指定した色にどれだけ合うか。
部分は oneshot（開発側の p50 を 10 色）・gtless（GT の無い素材。ホールドアウトと同じ画像は外す）・sweep（許容範囲を
0.05〜0.40 で動かす）と、合否に入れない参考の preset（作者が手で合わせたプリセットとの差。2026-11-21 まで pytest の
`test_oneshot_vs_preset` だったもの）。

**ホールドアウト**（2026-09-24 に枠、2026-10-10 から運用）: `HOLDOUT_SUBJECTS`（一覧は `dev_safe/Tests/subjects.json` の
`holdout_subjects`）は調整に使わない被写体で、`SUBJECTS` と交わらない（`scripts/source_checks/test_workflow_contract.py` が検査）。
採否判断のときだけ `dev_safe/scripts/holdout_eval.py` が状態 (b) の p50 の集計値を出し、`Tests/Baselines/holdout_log.jsonl` に
見た回数ごと記録する。集計には ΔE の球に負けた被写体の数も出す。次に GT を足すときからここへ入れる（ユーザー決定）。
GT は `dev_safe/scripts/build_holdout_gt.py` が作る。部位レイヤーの無い PSD は、PSD の島（作者の島マスク / UV 線の塗りつぶし）と
同じ塗りの島から作る素材単位、部位レイヤーのある PSD は部位レイヤー ∩ 島。テスト側の定義は `fixtures.HOLDOUT_REGISTRY` で、
`SUBJECT_REGISTRY` には入れない。被写体ごとの延べの回数が 20 回に届いたら holdout_eval.py が入れ替えの時期を知らせる
（次に GT を足すとき、届いた被写体を `SUBJECTS` へ移し、新しい被写体をホールドアウトにする）。2026-10-23 に最初の入れ替えをし、
回帰の被写体は 33 件（9 体）になった。**ホールドアウトと同じ画像は開発側の物差し・お手本に入れない**（2026-11-21 ユーザー判断。
重なっていたお手本 2 例と色の物差しの素材 18 枚を外した）。
2027-01-01 から、集計に**失敗の種類**（下の項）も出る。`--rev <コミット>` はそのコミットの製品を測り、`--plan <計画の md>` は
選び方の改良の計画（dev_safe の `docs/plans/`）を記録に結び付ける（コミットしていない計画は断る）。

**失敗の種類**（2027-01-01〜、`dev_safe/scripts/failure_kinds.py`）: 設計 IoU だけでは分からない「何を間違えたか」を、画素で分けて数える。
合否には使わない。塗り残しと、正解の外で**明らかに違う色**を塗った所を「確かな失敗」とし、色では見分けられない所・決められない所・
細い縁は別に出す。「色では見分けられない所」は、色だけでは分からないという意味で、「塗ってよい」とも「人が見ても分からない」とも読まない（白目のように、人なら形で分かり、ユーザーが退けた例もある。校正と外れた確かめは dev_safe の
`_spike/failure_kinds_2027-01-01/PLAN.md`）。知らない素材での頻度の表は dev_safe の `docs/failure_frequency.md`。

**何手で直せるか**（2027-01-01〜、`dev_safe/scripts/moves_report.py`）: 状態 (b) から、右クリックの「ここも塗る」「ここは塗らない」
「この部分だけ塗る」を何回すれば満足の線に届くかを、製品の手の再生（`oneshot.script`）で数える。合否には使わない。
`run --label <名前>` → `compare <前> <後>`。機械が正解を見ながら押した手数なので、人の手数より少ない。

### GT の 3 値と二本立ての採点（2026-09-05）

製品の契約（ユーザー決定）: **スポイト 1 回は「色」を選ぶ。同じ色は部位が違っても一緒に染まり、
部位の切り分けはマスク（含める / 除外 / シード）の仕事。** GT は PSD レイヤー（部位）で引かれて
いるので、同色の別部位（アトラスの同色きょうだい、柄の同色ストライプ）を塗った画素は従来の
precision で過検出に数えられ、設計どおりの挙動と本当の欠陥（白がクリームを巻き込む）が
同じ赤になっていた。この曖昧性を採点側で吸収する。

- GT に第 3 値 **「許容」** を足す。許容 = 対象部位の外にあるが、対象と色で分離できない
  可視画素。導出は `dev_safe/Tests/regression/gt_tolerance.py` が機械的に行う: OkLab を
  0.01 幅で量子化し、bin の **尤度比 (n_対象/N_対象)/(n_他/N_他) ≥ 1**（その色は対象以外より
  対象に特徴的）なら許容 bin。製品の tolerance にもキャラ固有の定数にも依存しない。
  「対象に存在する色なら許容」は GT 縁の混入 91 px が背景 800 万 px を許容にしたので却下、
  「再現率 r に必要な最小色集合」は同一コピーのきょうだいに (1−r) の残差を必ず残すので却下。
- 採点は **strict と design の二本立て**。strict（`iou` / `precision`）は PSD 部位 GT どおり、
  design（`iou_design` / `precision_design`）は許容画素を過検出の分母から外す。
  `tolerated_frac` は変更画素のうち許容へ落ちた割合（床は置かず、緩みの監視用に凍結）。
  **満足判定と退行床は design 側**（`tools/workflow_contract.py` の `SELECTION_SLACK`）。
  strict は情報として凍結・併記する。
- **見逃し側に許容はない。** ハイライト復帰は製品機能なので、対象内の取りこぼしは欠陥のまま。
- 規則と設計判断が食い違うケースは `dev_safe/Tests/Baselines/gt_tolerance_overrides.json` で
  **理由つき**の上書きができる（`tolerate` で許容に足す / `strict` で外す。理由なしは拒否）。
  適用件数は審査ページと `workflow_review/review.json` に常時出す。上書きマスクの PNG は
  `Tests/Baselines/**/*.png` が gitignore なので `texture_sample/ground_truth/` 配下に置く。
- 審査: `python dev_safe/scripts/build_tolerance_gt.py` が被写体ごとの許容を画（緑=GT、
  濃灰=許容）にする。視覚レビューのパネルの GT 採点タイルは灰=許容を赤と分けて描く。
  規則や定数を変えたら `RULE_VERSION` を上げ、1 つの基準を `generalization_report.py run → freeze` で再凍結する。

### リポジトリの作り

```
Iroca 本体リポジトリ（公開）
├─ Code/                        製品 C#（唯一の正）
│   ├─ Core/                    選択・再着色・自動調整（ZoneAutoTuner）。窓とハーネスが共有する段取り:
│   │                           自動調整の段の機械 AutoTuneFlow.cs・ゾーンの操作の規則 Editing/（ZoneEdits など）・
│   │                           編集中のマスクと範囲の操作 Masks/（MaskWorkspace・MaskRegionEdit・MaskPatch）
│   └─ MaskSuggest/Ops/         AI 提案の純計算と 1 クリック分の段取り SamProposalFlow（推論の差し替え口 ISamInference）
├─ scripts/headless-run/        実 C# を Unity なしで実行するハーネス
│   ├─ Harness.csproj           Code/Core 全部 + MaskSuggest/Ops を同一アセンブリに
│   │                           取り込み（internal アクセス可）、実 UnityEngine.CoreModule.dll を
│   │                           参照して net8.0 でビルド。取り込む一覧は HarnessSources.props
│   │                           （dev_safe の局所プローブも同じものを Import する）。onnxruntime を参照する
│   ├─ Harness.cs               raw 形式 I/O（[int32 w][int32 h][payload]）+ 各種検証モード
│   ├─ Harness.Oneshot.cs       --oneshot・--script（窓の段取りの再生）と --autotune の段取り
│   ├─ SamPropose.cs            --sam-propose（AI 提案 1 クリック分）
│   └─ OrtSamInference.cs       推論の onnxruntime 版（ハーネスだけ）
├─ scripts/build-check/         dotnet 単体での型チェック用 csproj 5 本
│   │                           （IrocaEditor / IrocaEditor.Debug / IrocaNdmfCheck / IrocaVrcsdkCheck / IrocaSentisCheck）
│   │                           ※ UnityEngine.dll + UnityEditor.dll が必要（下記「前提」参照）
│   │                           ※ IrocaNdmfCheck は NDMF 入りのホスト、IrocaVrcsdkCheck は VRChat SDK 入りのホスト
│   │                             （NDMF は参照しない）、IrocaSentisCheck は ML ホストが前提
├─ scripts/golden/              golden（出力ハッシュ固定）テスト。expected/（新しい選択）と expected_old/（旧い選択）に
│                               期待出力 PNG
├─ scripts/source_checks/       C# ソースを読むだけの構造検査（ハーネス・資産不要）
├─ scripts/unit-run/            Unity 不要の部品（Infra のパス・書き込み、Scene クリックの当たり判定等）のユニットテスト
│                               （ハーネスと分けてあるので視覚レビューゲートの対象外）
├─ scripts/editor-tests/        Unity 実機の EditMode テスト（保存/復元・書き出し・Mono とハーネスの一致・メッシュ探索）。
│                               配布物(Code/)の外。scripts/Run-EditorTests.ps1 で batchmode 実行
├─ scripts/hooks/pre-commit     出荷ゲート（下記）
└─ tools/visual_review.py       視覚レビュー（snapshot / compare / approve）
    tools/workflow_review.py      クリック直後・右クリックの後のパネルと承認の検査
    tools/workflow_contract.py    条件の定義・被写体の一覧・クリック・退行の余裕（SELECTION_SLACK）
    tools/review_state.py         承認が結び付く「測った中身」の範囲
    tools/check_visual_review.py  pre-commit から呼ばれる承認の検査
    tools/harness_build.py        ハーネスのビルドの口（ロック・来歴・古い DLL の作り直し・index やコミットからのビルド）
    tools/remote_test.py          テスト用 PC で回す入口

dev_safe/（別リポジトリ・プライベート: yukkuri-aoba/Iroca_dev_safe。本体からは gitignore）
├─ Tests/regression/            pytest 本体（契約・物差し・基盤）
│   ├─ roles.json               役目と入口の台帳
│   ├─ fixtures.py              ハーネスのビルド・実行・被写体の入力の一元化（固定設定の make_zone は合成と abcheck 用）
│   ├─ window_cases.py          被写体のケースを状態 (a)(b) で塗る口
│   └─ pinned_clicks.json       名前つきの床のクリック位置
├─ Tests/exemplars/             お手本集（台帳 exemplars.json・判定 checks.py・台本 scenario.py）
├─ Tests/Baselines/             基準（上の「基準」）
├─ Tests/visual_review/         視覚レビューの成果物（approved.json・change_summary.json・パネル PNG）
├─ Tests/workflow_review/       クリック直後・右クリックの後のパネルと review.json
├─ Tests/repro_cases/           実機から書き出した再現データ
├─ scripts/oneshot.py           窓の状態の入口（ハーネスの --oneshot・--script を呼ぶ）
├─ scripts/generalization_report.py・color_report.py  採否の物差し
├─ measure_click_position.py    クリック位置の選び方（面の内側）
├─ texture_sample/              PSD・テクスチャ素材（GT の源泉）
└─ scripts/                     GT 生成スクリプト（build_*_gt.py / analyze_*_psd.py）ほか測定の道具
```

## 実行の前提

| 要素 | 要件 | 備考 |
|------|------|------|
| Python | `.venv`（リポジトリ直下） | `dev_safe/Tests/requirements.txt` を pip install |
| .NET SDK | 8.0+（`dotnet --version`） | ハーネス・build-check のビルドに必要 |
| Unity CoreModule DLL | ハーネスのビルドに必要 | 既定: `C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Data\Managed`。無い場合は `UnityManaged` 環境変数で上書き（下記） |
| Unity Editor 一式 | build-check のみ必要 | `UnityEngine.dll`+`UnityEditor.dll` を参照。`UNITY_EDITOR_PATH` で上書き可 |
| ホスト Unity プロジェクト | Editor UI の実機確認・`#if UNITY_EDITOR` 内の検証に必要 | `yukkuri-aoba/Iroca_Unity`（private）。`scripts/Link-HostPackage.ps1` でリンクする（下記「ホスト Unity プロジェクト」） |
| ML ホスト（Sentis 入り） | `IrocaSentisCheck` と `Code/SentisIntegration/` の検証に必要 | `yukkuri-aoba/Iroca_MLDev`（下記「ML ホスト」） |

### Unity 導入済み環境（推奨。2026-08-04 に本機で復旧）

Unity 2022.3.22f1 が既定パスに入っていれば、`UnityManaged` / `UNITY_EDITOR_PATH` は
どちらも `...\Editor\Data\Managed` を指す **1 つの値で足りる**。両方をここに向けておくと、
ハーネス・build-check・Sentis チェックが同じ Unity を見る:

```powershell
$real = "C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Data\Managed"
[Environment]::SetEnvironmentVariable("UnityManaged", $real, "User")
[Environment]::SetEnvironmentVariable("UNITY_EDITOR_PATH", $real, "User")
```

下の「Unity 未インストール環境」の 2 DLL シムは、Unity が入ったら**使わない**
（CoreModule 以外のモジュールを参照する変更が入った時に、原因の分かりにくい参照解決エラーになる）。

### Unity 未インストール環境でのハーネス実行（2026-08-03 確立）

ハーネスは `UnityEngine.CoreModule.dll`（+ 依存の `UnityEngine.SharedInternalsModule.dll`）だけ
あればビルド・実行できる。Unity 本体が無いマシンでは、この 2 DLL を以下のレイアウトで置き、
環境変数 `UnityManaged` にディレクトリを指定する:

```
%LOCALAPPDATA%\Iroca\UnityManaged\
└─ UnityEngine\
   ├─ UnityEngine.CoreModule.dll
   └─ UnityEngine.SharedInternalsModule.dll
```

```powershell
[Environment]::SetEnvironmentVariable("UnityManaged", "$env:LOCALAPPDATA\Iroca\UnityManaged", "User")
```

DLL の出所は Unity 2022.3.22f1 の `Editor\Data\Managed\UnityEngine\`（過去ビルドの
`scripts/headless-run/bin/Release/` にもコピーが残る）。**DLL は Unity のライセンス物なので
リポジトリにコミットしない。**

## ホスト Unity プロジェクト

`.meta` はリポジトリで追跡しない（`.gitignore`）。**ホスト Unity プロジェクトから本体を
ローカルパッケージ参照し、そこで `.meta` を生成させる**のが正の構成。headless ハーネスと
build-check は Unity を起動しないので、この構成が無くても pytest は緑になる。だが
Editor UI の実機確認と `#if UNITY_EDITOR` 内のコンパイル検証は Unity 経由でしかできない。

- 実体は **`yukkuri-aoba/Iroca_Unity`（private）** で git 管理する。撮影台シーン
  (`Assets/_Promo/PromoStage.unity`) と Editor スクリプトはここにしか無い自作物。
  有料アバター資産を含むため public にしない。
- 本機のホスト: `C:\Users\k6803\Documents\Avatar_Projects\Iroca_Dev`（2022.3.22f1 / VRC SDK 3.10.4 / lilToon）
- リンクは **`scripts/Link-HostPackage.ps1`** で行う:
  ```powershell
  .\scripts\Link-HostPackage.ps1 -HostProject "C:\...\Avatar_Projects\Iroca_Dev"
  .\scripts\Link-HostPackage.ps1 -HostProject "..." -Unlink   # 解除
  ```
  ホスト側に `Packages/com.yukkuri-aoba.iroca/` を作り、`Code/` だけをディレクトリ
  ジャンクションで繋ぎ、`package.json` などの配布物をコピーする。`Packages/<名前>/` は
  Unity が自動で埋め込みパッケージとして認識するので manifest.json への追記は不要。
  配布時と同じ形なので `PackageInfo.FindForAssembly` も期待どおり解決される。
  **package.json のバージョンを上げたらスクリプトを再実行してコピーを同期すること。**

#### manifest.json に `file:<リポジトリルート>` を書いてはいけない（2026-08-04 に実測で却下）

一見自然だが破綻する。リポジトリルートには dev_safe（約 10GB の PSD/テクスチャ）と
dotnet のビルド成果物が同居しており、Unity がそれらを全部アセットとして取り込む:

- `dev_safe/texture_sample` の PSD/PNG を延々インポートし続けて実用にならない
  （`.venv` や `.git` は先頭が `.` なので Unity が無視するが、`dev_safe` は無視されない）
- `scripts/build-check/bin/com.yukkuri-aoba.iroca.Editor.dll` が **同名アセンブリの
  プラグイン** として読み込まれ、ソースからのコンパイルと型が衝突する
  （`warning CS0436: The type ... conflicts with the imported type ...`）。
  `scripts/headless-run/obj/Release/IrocaHeadless.dll` も
  `Assembly ... will not be loaded due to errors` になる
- Unity 側で生成された `.meta` が dev_safe（別リポジトリ）に大量に流れ込む

- Unity を起動せずコンパイルだけ確認する:
  ```powershell
  & "C:\Program Files\Unity\Hub\Editor\2022.3.22f1\Editor\Unity.exe" `
      -batchmode -nographics -quit -projectPath "<ホスト>" -logFile "<ログ>"
  ```
  Unity.exe は GUI サブシステムなので **PowerShell は待たずに戻る**。終了判定は
  プロセス消滅かログの `Exiting batchmode successfully` で見ること。

### ML ホスト（Sentis 用・IrocaSentisCheck の前提）

`Code/SentisIntegration/` は `IROCA_SENTIS_PRESENT` ゲートの別 asmdef なので、通常のホスト
（VRChat 側）でも `IrocaEditor.csproj` でもコンパイルされない。ここを検査するのが
`scripts/build-check/IrocaSentisCheck.csproj` で、com.unity.sentis 2.x を入れた **別の**
ホストプロジェクトの `Library\ScriptAssemblies`（Unity.Sentis / Burst / Collections /
Mathematics）を要求する。CI（`ci.yml`）は対象外＝ローカル専用のチェック。

そのプロジェクトは **`yukkuri-aoba/Iroca_MLDev`（Sentis 2.1.3 入り）** で、csproj の既定パス
`../../../Avatar_Projects/Iroca_MLDev` に置けば環境変数の上書きは不要:

```powershell
git clone https://github.com/yukkuri-aoba/Iroca_MLDev "$env:USERPROFILE\Documents\Avatar_Projects\Iroca_MLDev"
.\scripts\Link-HostPackage.ps1 -HostProject "$env:USERPROFILE\Documents\Avatar_Projects\Iroca_MLDev"
# Unity で一度開いて Library\ScriptAssemblies を生成させる（batchmode でよい）
dotnet build scripts/build-check/IrocaSentisCheck.csproj
```

別の場所に置くなら `-p:SentisAssembliesPath=` か `IROCA_SENTIS_ASSEMBLIES` で上書きする。
Iroca_MLDev にはテストを繋いでいない。本物の推論を通す EditMode テストは、Sentis とテストを入れた `Iroca_U2022` で回す
（テスト用 PC にも同じ名前で置いてある。下の「EditMode もテスト用 PC で回せる」）。
Unity で開くと `Iroca.SentisIntegration.dll` も `Library\ScriptAssemblies` に出る。
dotnet 側（`scripts/build-check`）も asmdef と同じ境目で分けてある（同じ所の README）が、任意のパッケージのある・無しの
組み合わせまでは再現しない。境界（internal の見え方など）の最終確認はこの Unity 側コンパイルが正。

## 標準の実行コマンド

下の `.\.venv\Scripts\python.exe <引数>` は、`python tools/remote_test.py -- <引数>` と書くと LAN のテスト用 PC に
つながったときだけそこで回る（下の「テスト用の別 PC で回す」）。

```powershell
# 回帰テスト一式（改善サイクルの基本形）
.\.venv\Scripts\python.exe -m pytest dev_safe/Tests/regression/ -q

# 大規模ケース（8K/16K、数 GB のディスク書き込みあり）を除外する場合
.\.venv\Scripts\python.exe -m pytest dev_safe/Tests/regression/ -q -m "not slow"

# 採否判断のときは全件を測る（2026-11-20〜。品質ゲートの全被写体・ワンショットと AI 提案の全クリック・通しの全被写体・
# 細い描き込みの全件がまとめて広がる。dev_safe/Tests/regression/gate_scope.py）。テスト用 PC へは IROCA_* の環境変数がそのまま渡る
$env:IROCA_GATE_FULL = "1"

# 系統ごとに広げる名前も残してある（IROCA_<系統>_FULL。旧名 VACC_<系統>_FULL も効く）。系統は CSHARP_GATE・QUALITY_GATE・
# AUTOTUNE_EVIDENCE・SAM_E2E・JOURNEY・THIN_DETAIL。2026-11-20 までは文書に 2 つしか書いておらず、残りは既定の絞りのままだった
$env:IROCA_QUALITY_GATE_FULL = "1"

# 役目ごとに選んで回す（台帳 roles.json のマーカー。上の「テストの役目と台帳」）
.\.venv\Scripts\python.exe -m pytest dev_safe/Tests/regression/ -q -m role_contract

# golden（C# 出力ハッシュの固定）・ソース構造検査・ユニットテスト — dev_safe を必要としない自己完結テスト
.\.venv\Scripts\python.exe -m pytest scripts/golden scripts/source_checks scripts/unit-run -q
```

**CI（`ci.yml` の build-check）が回すのはこの 3 つだけ**（2026-09-24〜）。テクスチャ資産は
プライベートの dev_safe にあるので、IoU などの回帰は CI では走らない。CI は Linux なので、
golden は `IROCA_GOLDEN_TOLERANT=1` でハッシュ不一致を `scripts/golden/expected/*.png`（旧い選択は `expected_old/*.png`）との
画素比較（最大差 2・差のある画素 1% まで）で判定し、`IROCA_REQUIRE_HARNESS=1` で
「ハーネスが無いので skip」を fail にしている。ソース構造検査（`test_autotune_apply_single_source` /
`test_event_subscription_symmetry` / `test_zone_matcher_snapshot` など）は資産を使わないので
dev_safe から `scripts/source_checks/` へ移した。資産を要らない検査はこちらに置くこと。

**Mac は `ci-mac.yml`**（2026-12-17〜）。手元に Mac が無いので、GitHub の Apple Silicon の Mac で golden と unit-run を回す
（画素比較は上と同じ）。手で起動したときだけ動く（Unity の DLL の扱いを Unity に確かめるまで。DLL はキャッシュに置かず、毎回取る）。
.NET 8 で計算の部分を動かすだけで、Unity の中・ウィンドウ・Metal での AI の推論は確かめていない。
Linux のウィンドウも未確認（VM を用意したら、表示・右クリック・ズーム・書き出しを見る）。

`test_algorithm_constants`（2026-10-24〜）は、出力に効くファイル（`ColorZone*`・`PixelProcessor*`・`ZoneAutoTuner*`・
`HighlightSampleCorrector`・`UvChartMap`・`Code/MaskSuggest/Ops`）の名前付き数値定数を、定数の台帳
`docs/algorithm-constants.md`（種類・段・根拠）と突き合わせる。定数を足した・値を変えた・消したとき、名前の無い小数の
リテラルの数がファイルごとの記録と違うとき、その値がファイルごとの多重集合
（`scripts/source_checks/unnamed_float_literals.json`。2026-11-10〜）と違うときに落ちる。手元の被写体で選んだ値（実測）と由来の記録が無い値（不明）を
区別しておき、減らす候補と、新しい被写体で外れたときに疑う先にするため。

`test_pipeline_stages`（2026-12-10〜）は、段の台帳 `docs/pipeline-stages.md` を `DebugStages`（`Code/Core/Diagnostics/IDebugCapture.cs`）と、
各段の「名前」の行に書いた関数名・ファイル名と突き合わせる。段の記録名を足した・消した・改名したのに台帳が古いとき、台帳が名指す関数・ファイルを
ソースで消した・改名したときに落ちる（行番号と、段の役目・きっかけの記述は見ない）。

- マーカー: `perf`（性能計測・品質検査なし）/ `slow`（メモリ・時間コスト大）/ `mesh_assisted`（メッシュの UV チャートから
  作った除外マスクを足した選択。メッシュが見つかったときの任意機能で、`test_uv_chart_map` の一部）。
  マーカー登録とルート rootdir はリポジトリルートの `pytest.ini` が持つ。
- **`pytest.ini` の `addopts` が既定を決める**（コマンドラインで後から書けば上書きできる）:
  `-m "not perf"`（性能計測テストは既定で走らない。測るときは `-m perf`）と
  `-n 8 --dist loadfile`（8 並列が上限。2026-11-12 に 4 から上げた。dev_safe のテストを含む実行では、論理コア数の半分と
  空きメモリに収まる数まで自動で減る。下の「並列数は…自動的に減る」。`loadfile` はモジュール単位の割り当てで、これを外すと
  module スコープ fixture が各ワーカーで再実行されて逆に遅くなる）。直列に戻すなら `-n 0`。CI は `ci.yml` が `-n 4` を渡す。
  **重いファイルだけ塊に分ける**（2026-11-25〜）: `loadfile` は 1 ファイルを 1 ワーカーに固めるので、1 ファイルが平均より長いと
  そのワーカーだけ最後まで走る（C# を変えた直後の FULL で `test_autotune_evidence.py` 350 秒・`test_recolor_quality_gate.py` 315 秒、
  ほかは 188〜207 秒）。`dev_safe/Tests/conftest.py` の `pytest_xdist_make_scheduler` が `LoadFileScheduling` を継承し、表
  `_SPLIT_FILES` のファイルだけ**被写体ごとの塊**（`パス#被写体`）に分けて配る（ほかは今のファイル単位。台帳・ファイル名は動かさない）。
  2026-11-25 は nodeid の crc32 で 4 塊に割っていたが、同じ被写体の 5 色・同じ被写体のクリックが別のワーカーへ散り、同じ入力で
  使い回せる物（`recolor_quality.py` の控え・ハーネスの中の AI の提案）が効かなかった（2026-12-24 に変更）。被写体は nodeid の
  角かっこの中から、表の式に当たる尻尾（色・クリックの名前）を除いて取り、取れない物だけ crc32 で 4 塊に分ける。表の値は
  `(除く尻尾の正規表現, 取れないときの塊数)` の組。手元の残りが 2 件のうちは次の塊を渡さない（2 件で数分かかる塊の後ろに、
  次の塊が積まれて待つのを防ぐ）。`-p no:xdist`・`-n 0` では何もしない。`IROCA_XDIST_SPLIT=0` で従来のファイル単位に戻る。
  crc32 の 4 塊にしたときの実測は、G83・同じ DLL・実行キャッシュを効かせない FULL で 695 → 555 秒。温まった状態（約 100 秒）では
  もともと釣り合っていて、差は実行ごとの揺れの範囲。

### 変更から回すテストを選ぶ（`tools/test_select.py`。2026-11-23〜）

UI・Infra だけの変更に回帰 FULL を回さないための道具。変更ファイルの一覧（作業ツリー＋index と HEAD の差。本体と dev_safe の両方）から、
回すコマンドを `python tools/remote_test.py -- …` の形で、理由（どのファイルがどの範囲に入ったか）つきで出す。

```powershell
python tools/test_select.py              # 今の変更から選ぶ
python tools/test_select.py --index      # ステージしたものだけ（コミット前）
python tools/test_select.py --rev A..B --dev-rev C..D   # コミット範囲（本体 / dev_safe）
python tools/test_select.py --run        # 出した順に実行する（最初の失敗で止める）
```

- ハーネス範囲の製品ソース・測定器（`review_state.in_main_scope` / `in_dev_safe_scope`。一覧は写さず、そこへ聞く）→ golden・source_checks・unit-run、
  回帰、視覚レビューの compare。pre-commit が承認を求めるファイルなので、ここは省かない。
- 範囲外の `Code/`（UI・Infra・Automation など）→ build-check の型チェック、golden・source_checks・unit-run、EditMode
  （型名を参照している EditMode のクラスへ `-TestFilter` で絞る。絞れなければ全件）。
- `scripts/editor-tests/` → テストのコンパイル（`IrocaEditorTests.csproj`）と、そのクラスだけの EditMode。
- docs だけ → source_checks（定数の台帳など）。マニュアルは組み立ても。
- dev_safe の回帰テストだけの変更 → そのファイルだけ。dev_safe の測定器・基準 → 回帰と視覚レビュー。
- 採否判断なら `IROCA_GATE_FULL=1`、snapshot は変更前に撮る、は出力の注意に出る。EditMode の絞りは推定なので、迷ったら絞りなしで回す。
- 判定の確かめは `scripts/source_checks/test_test_select.py`。

### テスト用の別 PC で回す（2026-11-11〜）

LAN にテスト用の PC があるときは、テストをそちらで回して開発機の CPU・メモリを空ける。
**つながらないときは何もせず手元で回る**ので、普段から次の入口を使ってよい:

```powershell
# `--` の後ろは python に渡す引数そのまま（相手でも手元でも .venv の python が受け取る）
.\.venv\Scripts\python.exe tools/remote_test.py -- -m pytest dev_safe/Tests/regression/ -q
.\.venv\Scripts\python.exe tools/remote_test.py status     # つながるか・準備が済んでいるか
```

- 相手は ssh の Host 名 `iroca-remote`（`IROCA_REMOTE_HOST` で変更）。アドレス・ユーザー名・鍵は開発機の
  `~/.ssh/config` に書き、公開リポには書かない。
- **相手は複数並べられる**（`IROCA_REMOTE_HOSTS` にカンマ区切りで好む順。既定は `iroca-remote` の 1 台。`--host`・
  `IROCA_REMOTE_HOST` は 1 台に固定）。2 台以上のとき、前の実行の結果に頼らない実行（下の「使ってよいスロット」）は、
  主のスロットが全部埋まっているか予約の列に待ちがあるときだけ、溢れ先の空いたスロットへ回る（どれも埋まっていれば主の
  列に並ぶ）。スロット 0 に固定する実行は使える最初の相手で回る（主に Unity やホストが無ければ溢れ先）。視覚レビューの
  snapshot・compare は同じ所で回す必要があるので主だけを使う。`status` は全部を出す。`setup` の既定は主。
  電源プランの切り替えは相手ごとに agent がする。2026-12-08〜25 は G83 を溢れ先 `iroca-remote-2` にしていた
  （消費電力が大きいので外した。以下の G83 の実測はそのころの記録）。
- 既定は auto: ssh のポートに 1.5 秒でつながり、鍵で入れて、相手に git・.NET SDK・Unity の DLL があればリモート。
  欠ければ理由を `[remote-test]` の 1 行で出して手元で回す。`--remote` はリモート必須、`--local` は常に手元。
- 測る中身は**作業ツリーの今の中身**（未コミットの変更と、追跡していない新しいファイルを含む。無視されたものは除く）。
  索引の写しでスナップショットのコミットを作り、本体と dev_safe を git のバンドルで前回からの差分だけ送る。
  除外には、相手の前回のスナップショットとその**木**、相手の HEAD だった祖先（agent の `info` の `bases`）のうち手元にあるものを
  渡す（2026-11-25〜。前回のスナップショットは今回の祖先ではないので、コミットだけを除外に渡すと git が木の中身を相手にあると
  数えず、dev_safe の追跡していない大きなファイルを毎回 160MB 送り直していた）。
  相手は、送り元（作業ツリー・dev_safe の複製）ごとに最後のスナップショットを ref（`refs/remote-test/from/*`、8 つまで）で残す（2026-12-24〜）。
  最後の 1 つだけを残していた頃は、本体と worktree が交互に回すたびに、互いに手元に無い写しが基準になり、1.5GB を送り直していた。
  手元の索引・ブランチは触らない（`refs/remote-test/snap`・`refs/remote-test/sent` だけ書く）。
  相手ではスナップショットを checkout した後、HEAD だけをその親（手元の HEAD）へ戻す（`reset --soft`。2026-11-13〜）。
  手元と同じく「HEAD = 最後のコミット・作業ツリー = 未コミットの変更込み」になるので、`HEAD`・`HEAD~N`・HEAD の
  祖先の SHA は手元と同じコミットを指す。ブランチ名・タグは相手に無い。
- git に入らない入力（dev_safe の `texture_sample`・`Tests/Baselines` の無視されたファイル）は、大きさと更新時刻が
  違うものだけ tar で送る。初回は約 14GB。
- `IROCA_*`・`VACC_*` の環境変数は相手へ渡す（手元の絶対パスを値に持つものは渡さない）。足すなら `--env K=V`。
- 相手には**スロット**（作業ツリーと排他の組。2026-11-20〜）があり、別のスロットなら実行が同居する。既定は 2 つ
  （`IROCA_REMOTE_SLOTS` で変える。1 にすると従来どおり 1 本ずつ）。スロット 0 は従来の置き場 `Iroca\`、1〜 は
  `Iroca_s<N>\` で、初めて使うときに 0 の写しとして相手の中で作る（リポジトリは `git clone --local`、git に入らない
  データは相手の中で写す。Wi-Fi 越しの送り直しは無い）。実行キャッシュ `dev_safe\_harness_cache` だけは 0 へのジャンクションで共有する。
  `texture_sample` の無視されたデータ（約 14GB）は、2026-11-24 から 0 のファイルへの**ハードリンク**で共有する
  （`remote_test_agent._link_shared_data`。中身が 0 と同じ写しは、同期のたびに初回だけ読み比べてリンクに置き換える）。
  フォルダごとのジャンクションにしないのは、`texture_sample` に git が追跡するファイルも混ざり、スロットごとに別のコミットを
  checkout するから。データの展開（tar）はその場で書くので、書く前に共有している名前を外す（`_break_link`）。git の checkout
  と data の削除は名前を外す形なので、相手のスロットの中身は変わらない。`Tests/Baselines` はスロットごとに違いうるので写しのまま。
  - **予約の列**（2026-11-22〜）: 実行は相手の列（`iroca-remote\queue\`）に並び、相手が来た順に空いたスロットを配る。
    スロットは割り当てが決まってから送る物（差分のバンドル・データ）をそのスロットに合わせて送る。前の実行が使える
    スロット（例: 0 固定の視覚レビュー）が空いていないときは、後ろの実行が使える別のスロットへ先に回る（空いた枠を
    埋める追い越しだけ。前の実行が使えるスロットを後ろが取ることは無い）。それまでは呼び手が送る前にスロットを
    決め打ちし、決めたスロットの空きを 5 秒ごとに見るだけだったので、別のスロットが先に空いても使えず、順番も無かった。
    並んでいる間も生存の合図を送り、呼び手が止まると 1 分ほどで札が消える。`remote_test.py status` に各スロットで
    動いている実行と列が出る（`--json` で全部）。
  - 使ってよいスロット: **作業ツリーの中の前の実行の結果に頼らない実行**（pytest・abcheck・
    `generalization_report`・`highlight_recall`・`color_report`・`tolerance_sweep_report`・`click_bridge`・`probe_*`・`measure_*`・`sweep_*`）は
    どれでもよく、1〜 を先に好む（0 でしか回せない実行のために 0 を空けておく）。`--slot N` で指定もできる。
  - スロット 0 に固定する実行: `visual_review`（snapshot の変更前が相手の木に残り、compare が同じ所で読む）・`holdout_eval`
    （見た回数の記録が木に残る）・EditMode（Unity のホストが 0 の木へリンクしてある）・その他の知らない台本。
  - 同居すると CPU・メモリを取り合う（pytest は空きメモリでワーカーを減らす）。電源プランは使っている実行の数を印で数え、
    最後の実行が終わったときだけ省電力へ戻す。
  - 同じスロットでは 1 本ずつ。従来の入口（agent の `run --slot N`）も残してあり、列とは排他のファイルで譲り合う。
- 実行後のファイルが要るときは `--fetch <本体からの相対パス>`（複数可）で手元の同じ場所へ持ち帰る。
- 相手の置き場は `<相手のホーム>\iroca-remote\`（`Iroca\`・`Iroca\dev_safe\`・`Iroca_s<N>\`・`UnityManaged\`・`inbox\`）。
  ハーネスの実行キャッシュは相手の dev_safe の中に溜まり、相手の `cache_gc` が掃除する。
- `core.autocrlf`・`core.hooksPath` などは手元の値を相手のリポジトリへ写す（`test_hooks_configured` が見る）。
- 実測（2026-11-11、相手は i5-1340P・16GB・Wi-Fi 越し）: 初回の setup 19 分（データ 13.7GB を約 21MB/s）。
  以後の準備は数秒。回帰 FULL（当時は `IROCA_CSHARP_GATE_FULL=1`・`IROCA_AUTOTUNE_GATE_FULL=1` の 2 つ）はキャッシュ空で
  15 分 30 秒、温まった後は golden・source_checks・unit-run 込みの 1645 件で 4 分 18 秒（空きメモリで 3 並列に下がる）。
  同日にプロファイル（`tools/pytest_profile.py`）で見つけた無駄を省き、ワーカーの見積もりを 1.0GB にした後（dev_safe 1be270a）:
  温まった状態 3 分 20 秒（4 並列）、C# を変えた直後の状態（実行キャッシュだけ空）14 分 19 秒（2 並列）→ 7 分 15 秒（4 並列）。
  残りの約半分はハーネスの待ち（1 周で約 1000 回起動。1 回の起動の固定費は約 0.14 秒）。
  2026-11-12（常駐がテストをまたいで生きるようにし、並列数の上限を 8 にした後。相手は空き 11.7GB で 7 並列）:
  温まった状態 3 分 20 秒 → 2 分 28 秒（1667 件）。
- **相手で動くプロセスの低 QoS を外す**（2026-11-12〜）: ssh の先のプロセスはウィンドウの無いセッションで動くので、
  Windows 11 は裏の処理とみなして QoS を下げ、ハイブリッド CPU では E コアへ寄せる（優先度は Normal のまま。相手の
  i5-1340P で、P コアが空いたまま E コアだけが張り付いていた）。受け手（`remote_test_agent.py`）が、起動した python と
  その子孫（pytest のワーカー・ハーネス・ビルド）を 0.25 秒ごとに探し、`SetProcessInformation(ProcessPowerThrottling)` で
  「速さを絞らない」と指定する（子へ引き継がれないので 1 つずつ）。出力は変わらない。実行の最後の行に外した数が出る。
  実測: 実行キャッシュを切った重めの 4 ファイルで 54 秒 → 29 秒（交互に 3 回）。温まった回帰一式（1671 件）は 1 分 45 秒。
  比べるときは `IROCA_HIGH_QOS=0` で外さずに回る。
- **電源プラン・電源モードを実行の間だけ上げる**（2026-11-14〜。電源モードは 2026-12-17 に戻した）: 相手は普段「省電力」で置いておく（つけっぱなしの消費電力のため）。
  `run` は排他を取っている間だけ「高パフォーマンス」プランにし、終わり（呼び手が切れて見張りが止めたときも）に「省電力」へ
  戻す。排他の中なので実行は 1 本だけで、参照数は要らない。`powercfg /setactive <GUID>` で切り替える（管理者権限は不要。
  GUID は `remote_test_agent.py` の `POWER_PLANS`。G83 は `powercfg /list` にバランスしか出ないが、標準の GUID への
  /setactive は通る）。Win11 の「電源モード」（オーバーレイ）も一緒に切り替える。`powercfg` では切り替えられないので
  `powrprof.dll` の `PowerSetActiveOverlayScheme` を呼ぶ（GUID は `POWER_MODES`。省電力のときは「最適な電力効率」）。
  2026-11-14 に入れて同日に外していた。2026-12-17 にユーザーの指摘で戻した: 外したままだとアイドルでも電源モードが
  「最適なパフォーマンス」のまま電力を使っていた。
  `python iroca-remote\agent.py power [get | set <saver|balanced|performance>]` で相手の状態を見られる。
  agent が強制終了されたときだけ、次の `run` の終わりまで高いまま残る。
- **主の相手の速さは、メモリでもコア数でもなく熱で決まる**（2026-12-24 に実測。薄いノート PC、Core Ultra 7 155H・16GB）:
  6 並列前後の実行で CPU は 95〜99℃ に届き、そこから先はコアを増やしても 1 コアあたりが遅くなるだけになる。冷ましてから
  同じ抜き取り（回帰の 6 分の 1・実行キャッシュ空）を回すと、4 並列 184 秒・5 並列 172 秒・6 並列 164 秒・7 並列 163 秒・
  8 並列 166 秒で、6 から上はほぼ同じ。
  - **熱がたまると、機体が数分間、全コアの速さを定格の 40〜70% に落とす**（温度は 50〜60℃ まで下がっているのに遅い）。
    重い実行の直後に続けて回すと 8 並列 440 秒・10 並列 420 秒で、所要は 2 倍以上になった。この間は CPU 使用率も 20〜40% と
    低く見えるが、余力ではない。同じ状態でも 6 並列は 190〜209 秒で収まったので、`IROCA_TEST_WORKERS=6` のままにしている。
  - 電源は「高パフォーマンス」が最速（6 並列で 190 秒。バランス 358・435 秒、省電力 478 秒）。熱を避けるために下げても
    速くならない。
  - **速さを比べるときは、冷ましてから（60〜90 秒は何もしない）、前と後を交互に、ほかの実行と同居させずに測る。** 続けて
    回した 2 回の所要の差は、コードの差ではなく熱の差のことがある。台本は dev_safe の
    `_spike/test_parallel_2026-12-23/bench.py`（コアの速さ・温度・空きメモリ・ワーカーごとの終わりも出す）。

**abcheck もこの入口で回せる**（2026-11-13〜）: `python tools/remote_test.py -- dev_safe/scripts/refactor_abcheck/abcheck.py [引数]`。
abcheck は作業ツリーのハーネスを `tools/harness_build.py` でビルドしてから比べ（`--no-build` で旧挙動）、基準は
`--base-rev`（既定 HEAD。相手でも手元の HEAD を指す。ブランチ名は SHA で渡す）を相手の `%TEMP%\iroca-perf\` にビルドする。
Unity 本体は要らない（.NET と Unity の DLL だけ）。実測（2026-11-13、相手は上と同じ・基準のビルド込み）: 全グループ
1451 件で 3 分 29 秒（abcheck 本体 196 秒・3 並列）。手元の結果（一致 1451 / 不一致 0）と同じだった。

**計測スクリプトもこの入口で回せる**（2026-11-18〜）: `--` の後ろは python の引数なら何でもよいので、
`generalization_report.py run`・`highlight_recall.py run`・`probe_*`・`measure_*`・`sweep_*` も相手で回る。
結果は相手の dev_safe に出るので、`--fetch dev_safe/<出力先>` で持ち帰る（本体からの相対パス。dev_safe は本体の下にある）。
`holdout_eval.py` は見た回数の記録（`Tests/Baselines/holdout_log.jsonl`）が相手側に残るので、回したら必ず持ち帰る。
compare・sweep・freeze など軽い集計は手元でよい。

**2026-12-23 から、Unity のエディタが要る実行は開発機で回す**（ユーザー判断。Unity の規約では同時にエディタを使えるのは
1 台・1 台で 3 エディタまで）。`tools/editor_tests.py` は同じ書き方（`remote_test.py -- tools/editor_tests.py …`）のまま
開発機で回り、`--remote`・`--code-from` は断る。相手の分のライセンスがあるときだけ `IROCA_REMOTE_EDITOR=1` で相手へ送れる。
下の「相手で回る」の記述と実測は、その設定のときの話。開発機で回すときは、開いているエディタを分を含めて 3 つまでにする。

**EditMode もテスト用 PC で回せる**（2026-11-19〜）: `tools/editor_tests.py` は `scripts/Run-EditorTests.ps1` を呼ぶ
Python の入口なので、`remote_test.py` の `--` の後ろに置ける。後ろの引数は Run-EditorTests.ps1 へそのまま渡る。

```powershell
.\.venv\Scripts\python.exe tools/remote_test.py -- tools/editor_tests.py
.\.venv\Scripts\python.exe tools/remote_test.py -- tools/editor_tests.py -TestFilter RuntimeParity
# 結果のフォルダ（results.xml・unity.log・parity.tsv）が要るとき
.\.venv\Scripts\python.exe tools/remote_test.py --fetch dev_safe/_editor_tests -- tools/editor_tests.py --save dev_safe/_editor_tests
```

- **試作の版で回す**（2026-12-20〜）: `--code-from <コミット>` を付けると、送る木の `Code/`・`scripts/editor-tests/`・
  `scripts/headless-run/` だけをそのコミットの中身にする（ref の無いコミットの id でよい。道具は今の作業ツリーのもの）。
  ホストのリンクも手元の作業ツリーも触らず、相手のスロット 0 は次の実行の同期で元に戻る。手元には回らない。
  `python tools/remote_test.py run --code-from <コミット> -- tools/editor_tests.py -TestFilter "Preview;Parity"`
- 相手に Unity 2022.3.22f1 とホストが無ければ（`status` の `unity_editor` が false）、1 行出して手元で回る。
  手元のホストは `Documents\Avatar_Projects\Iroca_U2022_ifx`（ユーザーが開いていないホスト）。`--host` か
  `IROCA_EDITOR_HOST` で変えられる。
- 相手のホストは `<相手のホーム>\iroca-remote\hosts\Iroca_U2022_ifx`。開発機の同じホストから Library を除いて写し、
  `Link-HostPackage.ps1 -WithEditorTests` で相手の `iroca-remote\Iroca` へリンクした。ホストの Packages・Assets を
  変えたら写し直す。
- `-Graphics`（batchmode のまま GPU で描く）は ssh の先でも通った（2026-11-19、描画を見る 23 件）。
  `-Graphics` では、窓を開くテスト（`_panelHost.Show()` の 7 ファイル）が batchmode でも本物の窓を作り、出るたびに前面を奪う（ユーザーの全画面のゲームが最小化された。
  2026-12-27）。そのため `Run-EditorTests.ps1` は、`-Graphics` の Unity を見えないデスクトップで起動する（`scripts/Start-OnHiddenDesktop.ps1`）。窓を目で見たいときだけ
  `-OnUserDesktop` を付ける。
- **画面の要る台本（`-UndoReload`・`-SdkBuild`）も相手で回る**（2026-11-20〜）。ssh の先はデスクトップの無い
  session 0 なので、`editor_tests.py` は同じユーザーがサインインしているデスクトップで、タスク スケジューラー
  （ログオンの種類 Interactive。パスワードは預けない）から Run-EditorTests.ps1 を動かし、出力のファイルを写して待つ。
  タスクは `\Iroca\iroca-desktop-<時刻>` で、終われば消す。そのため**テスト用 PC はサインインしたままにしておく**。
  相手にサインインしたデスクトップが無ければ（`status` の `desktop_sessions` が空）、1 行出して手元で回る。
  - RDP で入って切断すると、セッションは画面の無いまま残る。`scripts/remote-test/Enable-DesktopSession.ps1` を相手で
    1 回（管理者で）実行すると、切断したセッションを本体の画面へ移すタスク（`\Iroca\keep-desktop-session`、SYSTEM が
    `tscon <id> /dest:console`）が入る。移すのは切断から 3 分たっても切断のままのときだけ（`-DelaySeconds`。2026-12-04 まで
    5 秒で、相手の Wi-Fi が途切れたときに RDP のクライアントがつなぎ直す前に移し、利用者の RDP を「別の接続」で切っていた）。再起動の後もサインインした状態に戻すには、相手の PC で人が Sysinternals の
    Autologon にパスワードを入れる（このリポジトリの道具はパスワードを扱わない）。
  - 中断（Ctrl+C・制限時間）では、タスクと、そのホストを開いた Unity を止める。ssh が切れて受け手が子を強制終了した
    ときは止められないので、`-SdkBuild` は台本の制限時間で、`-UndoReload` は Unity が自分で終わるのを待つ。
  - `-SdkUpload` も同じ経路を通るが、SDK のログインと権利の同意は相手の画面で人がする（下の EditMode の節のとおり、当面は使わない）。
- 実測（2026-11-19、G83）: 初回（ホストの取り込み込み）で全 783 件・成功 747・失敗 0・スキップ 36・351 秒。
  スキップは `-nographics`・AI パッケージの無いホスト・計測用（既定では回らない）で、手元の同じホストと同じ。
- **本物の AI 推論（Sentis）のテストは、Sentis 入りの別のホスト `Iroca_U2022` で回す**（2026-11-22〜）。
  既定のホスト `Iroca_U2022_ifx` には Sentis を入れない（AI の無い利用者の分岐 ―「AI が無いので自動調整を飛ばして知らせる」
  「AI 連携をコンパイルしない」など ― をそこで見続けるため）。`--host` に名前だけを書くと、相手でも手元でも同じ置き場
  （相手は `iroca-remote\hosts\`、手元は `Documents\Avatar_Projects\`）から探す:
  ```powershell
  # AI のテストだけ（GPU で推論する。-Graphics を外すと CPU に切り替えた経路を通り、GPU のテスト 2 件はスキップ）
  .\.venv\Scripts\python.exe tools/remote_test.py --remote -- tools/editor_tests.py --host Iroca_U2022 -Graphics -TestFilter "MaskSuggest;RealAi;UsesAiEvidence"
  # 全体
  .\.venv\Scripts\python.exe tools/remote_test.py --remote -- tools/editor_tests.py --host Iroca_U2022 -Graphics
  ```
  - 中身は `com.unity.sentis` 2.1.3 と test-framework だけ（VRChat SDK・NDMF・lilToon・MCP for Unity は無い）。開発機の
    `Iroca_U2022` から `ProjectSettings`・`Packages\manifest.json`・`packages-lock.json`・`Assets\IrocaEditorTests.meta` だけを
    写し（Library・UserSettings は写さない。数百 KB）、相手で `Link-HostPackage.ps1 -WithEditorTests` で相手の `iroca-remote\Iroca`
    へリンクした。パッケージは初回の起動で Unity のレジストリから取る。取り込み後の Library は相手で約 0.9GB。
  - モデルは `setup` が送った相手の `%LOCALAPPDATA%\Iroca\Models`（製品と同じ置き場）を使う。変換済みのキャッシュは初回の推論で作られる。
  - GPU: 相手は内蔵 GPU（Iris Xe・D3D11）。ssh の先（session 0）の batchmode でも、`-Graphics` を付ければ Sentis の
    GPUCompute で推論する（`GpuFailures_FallBackToCpu_AndTheGpuIsRetriedOnce` と `GpuKernelPrewarm_*` が通る＝GPU で動いている）。
    `-nographics` では GPUCompute の初期化が失敗して、製品の切り替えどおり CPU で推論する（その 2 件はスキップ）。
  - 実測（2026-11-22、G83）: AI のテスト 16 件（`-TestFilter MaskSuggest`）はパッケージの取得と取り込み込みの初回で 100 秒・失敗 0・
    スキップ 0。上の AI のテストだけの絞り込みは 18 件・21 秒（温まった後。同期の約 30 秒は別）。全体は `-Graphics` で 761 件・成功 698・失敗 0・スキップ 63・112 秒、`-nographics` で成功 693・スキップ 68・107 秒
    （既定のホストより件数が少ないのは、VRChat SDK・NDMF の無いホストではコンパイルされないテストがあるため。スキップの内訳は
    lilToon の無いホスト 27・MCP for Unity の無いホスト 22・VRChat SDK の無いホスト 5・計測用 9）。
  - 本物の AI を通るのは `MaskSuggestInferenceTests`・`MaskSuggestZoomTests`・`MaskSuggestModelFilesTests` の一部・
    `AutomationMaskTests.RealAi_DontPaint_FinishesThroughPolling`・`AutomationTests.Recolor_AutoTune_ClickedZone_UsesAiEvidenceWhenAvailable`
    （後者は AI の無いホストでは「飛ばして知らせる」側の分岐を見る）。突き合わせの書き出し `SamParityDumpTests`（2 件）は
    `-SamParity` のときだけ回り、普段はスキップに加わる（上の「製品の推論（Sentis）とハーネスの推論（onnxruntime）の突き合わせ」）。
- **Unity 6 のホスト `Iroca_U6` も相手にある**（2026-11-27〜。相手に Unity 6000.0.67f1 を入れた。相手に前からある 6000.6 は、
  いろかがまだコンパイルできない版なので使わない。`docs/unity-version-migration.md`）。
  ```powershell
  .\.venv\Scripts\python.exe tools/remote_test.py -- tools/editor_tests.py --host Iroca_U6 -UndoReload   # 再読み込みと Undo の台本
  .\.venv\Scripts\python.exe tools/remote_test.py -- tools/editor_tests.py --host Iroca_U6               # EditMode の全体
  ```
  - Unity の版は Run-EditorTests.ps1 がホストの `ProjectSettings\ProjectVersion.txt` から選ぶので、`-UnityExe` は要らない
    （その版が Unity Hub の既定の場所に入っているとき。別の版で開くと、パッケージの解決で止まって packages-lock.json だけが変わる）。
  - 中身は `com.unity.ai.inference` と test-framework 1.4.6 だけ（開発機は 2026-12-27 に 2.6.1 へ上げた。相手の写しは 2.4.1 の
    まま。エディタは開発機で回すので写し直していない）。作り方は `Iroca_U2022` と同じ（開発機の `Iroca_U6` から
    `ProjectSettings`・`Packages\manifest.json`・`packages-lock.json`・`Assets\IrocaEditorTests.meta` を写して、相手でリンク）。
    Unity は相手の `unity install 6000.0.67f1 -c 78a1c2bbeb6a`（Unity Hub 4 のコマンド。約 4GB）で入れた。
  - 実測（2026-11-27、G83）: `-UndoReload` はパッケージの取得と取り込み込みの初回で 79 秒・失敗 0。EditMode の全体は 845 件・成功 771・
    失敗 0・スキップ 74・135 秒（`-nographics`）。
  - `MemoryBenchTests` の `aiSuggest`（`-MemCases`）もこのホストで回せる。ホストの Packages を変えたら、上と同じく写し直す。
- **VRChat の Unity 6 版 SDK と改変ツールを入れたホスト `Iroca_U6_VRC`、比較用の `Iroca_U2022_VRC` も相手にある**（2026-11-27〜）。
  `Iroca_U6_VRC` は Unity 6000.0.67f1・SDK 3.11.0-beta.1、`Iroca_U2022_VRC` は 2022.3.22f1・SDK 3.10.6 で、どちらも NDMF・Modular Avatar・
  Avatar Optimizer・lilToon・VRCFury・TexTransTool・lilycalInventory など同じ版のツールを入れた（版の一覧は `docs/unity-version-migration.md` の 1 章）。
  `--host Iroca_U6_VRC -Graphics`（EditMode）・`--host Iroca_U6_VRC -SdkBuild` で回る。パッケージは VPM の listing から zip を取って
  `Packages\` に展開した（開発機の `Documents\Avatar_Projects\` に同じものがある。Library を除いて写すときは、`Packages\` の中の
  `Library` という名前のフォルダ ― Gesture Manager にある ― まで除かない）。
  - 実測（2026-11-27、G83）: EditMode は両方 869 件・成功 831・失敗 2・スキップ 36（失敗は MA 1.19 で出るテスト同士の干渉で、単独なら通る）・
    初回 520〜570 秒。`-SdkBuild` は Unity 6 で 32 秒・失敗 0（2 回目以降）。
  - Unity 6 で初めて開くと「Script Updating Consent」の窓（Avatar Menu Creator for MA の 1 ファイル）が出て、画面ありの台本は制限時間まで止まる。
    ホストを作り直したら、一度画面で開いて答えておく（batchmode では出ない）。
  - Quest 向けは `--host Iroca_U6_VRC -SdkBuild -BuildTarget Android`（2022 は `--host Iroca_U2022_VRC`）。その版の Unity に Android Build Support の
    モジュールが要る（OpenJDK・SDK/NDK は要らない）。無ければ skip（終了コード 90）になる。相手の 2022.3.22f1・6000.0.67f1 には 2026-11-27 に入れた。
    入れ方はエディタと同じで、`https://download.unity3d.com/download_unity/<changeset>/TargetSupportInstaller/UnitySetup-Android-Support-for-Editor-<版>.exe`
    （changeset は 2022.3.22f1 が 887be4894c44、6000.0.67f1 が 78a1c2bbeb6a。どちらも約 0.5GB）を `/S /D=C:\Program Files\Unity\Hub\Editor\<版>` で入れる。
    Android で開くとホストのビルド対象が Android になり、次に Windows で開くときにテクスチャを取り込み直す（初回は時間がかかる）。
    初めて Android へ切り替えるときは、先に batchmode で `-buildTarget Android -quit` を 1 回通しておく（テクスチャの取り込み直しに Unity 6 で約 10 分・
    2022 で約 3 分かかり、画面ありの台本の 30 分の中で回すと間に合わないことがある）。
    Unity 6 では、Android で初めてコンパイルするときに「Script Updating Consent」が別にもう一度出た（Windows で答えた後でも出る。batchmode の
    `-accept-apiupdate` では片付かなかった）。出たら一度だけ「Yes, just for these files」を押す。
    VRCFury は Android 向けのビルドで、先に上げた PC 版のパラメーターに揃えようとして、記録が無いと「VRCFury Mobile Sync」の警告で止まる。
    台本はアップロードしない Android のビルドの間だけ、VRCFury の設定 `com.vrcfury.alignMobile` を切り、終わりに戻す。
  - 実測（2026-11-27、G83・実アバターの Quest 版）: Android で両方とも失敗 0。テクスチャは ASTC（Unity 6 は `ASTC_6x6`、2022 は `ASTC_RGB_6x6`）、
    色替えした面の期待との差は 0。ビルドは Unity 6 の初回が 262 秒、2 回目以降は 8 秒。2022 は 21 秒。
- **公式の Unity CLI の連携（`Code/PipelineIntegration`）を見るホスト `Iroca_U6_Pipeline` も相手にある**（2026-11-28〜）。
  `Iroca_U6_VRC` の写しに Unity Pipeline 1.0.1（`unity pipeline install`）と MCP for Unity（Iroca_Lite と同じ版）を足したもの。
  `--host Iroca_U6_Pipeline` で EditMode が回り、`PipelineCommandsTests` が起動中のエディタの Pipeline サーバー（`/api/exec`）を
  直に呼ぶ（ほかのホストでは連携のアセンブリが無いので飛ぶ）。写すときの罠（robocopy の `/XJ` でジャンクションが空になる）と、
  画面ありで開いて `unity mcp` を確かめたやり方は dev_safe の `docs/unity_official_cli_spike_2026-11-28/README.md`。
  - 実測（2026-11-28、G83）: EditMode の全体は 886 件・成功 857・失敗 0・スキップ 29・265 秒（`-nographics`）。
- Unity のライセンスは相手の PC で人が Unity Hub にサインインして取る（Personal。こちらからは取れない）。
  切れると Unity が起動直後に終わり、結果が出ずに失敗する（unity.log にライセンスの行が出る）。
- 相手への Unity の入れ方（2026-11-19）: `winget install Unity.UnityHub`、エディタは Hub の `--headless install` が
  ssh の先で何もしなかったので、`https://download.unity3d.com/download_unity/887be4894c44/Windows64EditorInstaller/UnitySetup64-2022.3.22f1.exe`
  を落として `/S /D=C:\Program Files\Unity\Hub\Editor\2022.3.22f1` で入れた（ssh の先は管理者の権限で動く）。

**視覚レビューの snapshot・compare もテスト用 PC で回る**（2026-11-19〜）: `python tools/visual_review.py snapshot` /
`compare [--index]` は、相手が使えればそちらで回る（使えなければ手元。`--local` で常に手元）。approve・check は手元。
- 送る中身は作業ツリーに加えて**索引と HEAD も**手元と同じにする（スナップショットのコミットの 2 番目の親が手元の索引で、
  相手は `read-tree` で索引をそれにそろえる）。測った中身（state。git の blob の id）は手元で数え直しても同じになるので、
  手元の approve・pre-commit がそのまま通る。`review.json` の入力資産の鍵は、PC で変わらない形（本体からの相対・
  `$models/<名前>`）にした。
- 持ち帰るのは、目視するパネル（`visual_review/compare`・`workflow_review/compare`）と approve が読む JSON
  （`change_summary.json`・`mask_contract.json`・`review.json`）。変更前の画（`snapshot_before`、1GB 超）は相手に置いたまま。
  **snapshot と compare は同じ所で回す**（相手で snapshot したら、手元の古い snapshot の印 `meta.json` は消す）。
- 相手の出力に出る相手の本体のパスは、手元の本体のパスに読み替えて出す（一覧のパネルをそのまま Read できる）。
- `--rev` のブランチ名は手元で SHA にしてから渡す。`--allow-external-dll` のときは手元で回る。
- 実測（2026-11-19、G83。当時の固定設定のパネル）: snapshot 174 ケース 184 秒、compare（ワークフロー 66 ケース込み）132 秒＋持ち帰り。
  2026-11-21 の窓で行き着く状態のパネル（239 枚）では snapshot 177 秒・compare 323 秒（右クリックの後の 3 枚が変わった回）。

**リモートで回さないもの**: 視覚レビューの approve・check（手元の索引と作業ツリーを見る）。
`color_report.py run` も相手で回る（`--fetch dev_safe/_spike/color/<label>.json`。2026-11-19 に G83 で 1237 秒、凍結した基準と
比べて合格・違反と飛びの数も同じ）。

**試作の DLL（`--dll <パス>`・`name=<パス>`・`IROCA_HARNESS_DLL`）も相手で作り直して回る**（2026-11-20〜）。
変種のコミットから作った DLL を手元のパスで渡す試作は、そのままでは相手に DLL が無い。`remote_test.py` は、`--` の後ろの
引数と送る環境変数の中から手元にある `.dll` のパスを見つけ、同じフォルダの来歴（`provenance.json`。`tools/harness_build.py` が
書く）から元のソースのコミットを決めて `refs/remote-test/dll/<コミット>` として一緒に送り、パスを印に置き換える。相手は
`harness_build.py --source rev:<コミット>` で作り直して印を自分のパスへ戻す（作った DLL が手元とバイト一致かを 1 行出す）。
- 来歴が `rev:` ならそのコミット。作業ツリー・索引から作った DLL は、来歴の blob が git にそろっていれば HEAD の木の
  ビルド対象（`EXPORT_DIRS`）を来歴の中身に差し替えたコミットにする（2026-11-20、作り直した DLL が手元とバイト一致）。
- 来歴が無い・blob が欠けている DLL は、1 行出して手元で回る。
- 回帰の pytest に `IROCA_HARNESS_DLL=<パス>` を渡すときも同じ（以前は手元の絶対パスの環境変数を送らず、相手は作業ツリーの
  DLL を黙って測っていた）。

準備（1 回だけ）:
1. 開発機で鍵を作る（`ssh-keygen -t ed25519 -f ~/.ssh/id_ed25519_iroca_remote`）。
2. 相手の PC で `scripts/remote-test/Enable-RemoteTestHost.ps1 -PublicKey "<公開鍵>"` を管理者で実行する。
   Git・Python 3.14・.NET SDK 8・OpenSSH サーバーを入れ、ファイアウォールは同じ LAN からだけ通し、鍵を登録して、
   ユーザー名とアドレスを表示する。
3. 開発機の `~/.ssh/config` に `Host iroca-remote`（HostName・User・IdentityFile）を書く。
4. `python tools/remote_test.py setup`: Unity の DLL（`UnityManaged` の `UnityEngine\`）と SAM のモデルを送り、
   本体・dev_safe・データを送って相手の `.venv` を作る。

### ネイティブメモリのはみ出しを捕まえる（検証用の環境変数）

0.3.0 から作業配列などは Mono のヒープの外（`IrocaNativeMemory`）に置いてポインタで扱うので、寸法の計算違いは
例外ではなくメモリ破壊として出る（後で別の所で落ちたり、エディタごと落ちたりする）。`Code/Core` の寸法まわりを
変えたら、次の 2 つを立てて golden・abcheck・回帰を回す。どちらも出力は変えない（変わったら書く前に読んでいる所がある）。

- `IROCA_NATIVE_GUARD=1`（Windows だけ）: `IrocaNativeMemory.Alloc` が要求長ちょうどで末尾をページ境界にそろえ、
  直後を読み書きできないガードページにする。作業配列のプール（`NativeWorkPool`）の切り上げと使い回しもやめる。
  塊の後ろへのはみ出しと解放後の読み書きが、その場でアクセス違反（ハーネスは異常終了）になる。前へのはみ出しは
  捕まえない。確保のたびに OS から取るので遅く、中身は 0 から始まる。プールへ返した塊はその場で解放する
  （2026-11-10 まで解放されずにファイナライザまで残り、返した後の読み書きも捕まえていなかった）。
  golden の `test_harness_selfchecks.py` は `--nativememselftest` をこのモードでも回す。
- `IROCA_POOL_POISON=1`: プールが貸す領域を 0xFF で埋める（float は NaN、bool は真）。ガードの領域は 0 から
  始まるので、書く前に読む所を探すにはこちらを併用する。返された塊は 0xDD で埋め、プール 1 つあたり 8 個のあいだ
  貸さずに寝かせる（2026-10-28〜。空きの置き場を共有するプールは合わせて 8 × プールの数。2026-11-10 まで共有の後は全部で 8 個に縮んでいた。
  `--nativememselftest` もこのモードで回す）。返したあとに読む所は出力の違いで、返したものをもう一度返す所は「このプールが貸した塊では
  ありません」の例外で見つかる（寝かせないと、同じ番地が別の借り手へ貸された後の 2 回目の返却を見分けられない）。

この 2 つと `IROCA_NO_PALETTE=1`（ハーネスがパレットの近道を使わない）は、立てたときだけ実行キャッシュ・AI 提案の結果・
`rows/` の鍵に `+guard`・`+poison`・`+nopalette` の印として入る（2026-11-10、点検 B-7④。`fixtures._mode_suffix`）。
キャッシュを止めなくても、立てた組み合わせの初回は実際にハーネスが走る（それまでは鍵に入らず、キャッシュを止め忘れると
ハーネスを 1 回も動かさずに「全パス」になった）。golden はキャッシュを使わない。Unity の中で試すときは、環境変数を立ててから Unity を起動する。

2026-12-17 から、環境の `IROCA_*` のうち「出力に関係しない」と `fixtures._ENV_NOT_OUTPUT`（と `_ENV_NOT_OUTPUT_PREFIX`）に理由つきで載せたもの（キャッシュの切替・置き場・並列数・ゲートの範囲・EditMode の入出力など）を除いた全部を、名前=値の並びのハッシュ `+env<8 桁>` として鍵に足す（拒否リスト方式）。同じ DLL のまま試作の変数（`IROCA_TINT_ON=3` と `=2` など）を変えて掃引しても、別の設定の結果に当たらない。載せ忘れは余計に外れる側に倒れる。上の 4 つの印は今の形のまま、立っていない・空の変数は何も足さない。足す先は `_digest_of_dll` と `samops_digest` の `_mode_suffix()` の 1 か所。C# が読む名前が鍵に入るか台帳にあるかは `test_env_key.py` が見る。
**採点だけを変える変数は拒否リストへ載せ、採点の行の鍵に値を直に入れる。** `IROCA_PAINTED_MIN_DE76`（`generalization_report.py --visible` が立てる）が載っていなかったので、12-17〜19 の間、同じ DLL の通常と `--visible` が 2 本とも全部塗り直していた。今は 2 本目は採点だけになる（同時に走らせず順に回すと効く）。

```powershell
$env:IROCA_NATIVE_GUARD = "1"; $env:IROCA_POOL_POISON = "1"
.\.venv\Scripts\python.exe -m pytest scripts/golden -q
```

### 実行時間の作り（2026-08-19 に整理）

同じ計算を何度もしないための主な仕掛けは次のとおり。いずれも **測る対象は実 C# のまま**で、
出力・指標の値は一切変えない（変わったら退行として検出されるべきものなので、
バッチ実行は単発実行との byte 一致を `dev_safe/scripts/verify_harness_batch.py` で検証している）。

| 仕掛け | 何をしているか | 効かせない方法 |
|--------|----------------|----------------|
| 実行キャッシュ | `(DLL の中身, 入力, 除外マスク, zones JSON, 外部マスクの内容, 追加引数)` の SHA-256 をキーに出力 raw を `dev_safe/_harness_cache/` へ保存。同じ入力の再実行を丸ごと省く。zones JSON 内の外部マスク（`includeMask` / `excludeMask` / `evidenceMask`）は**内容**で同定し、パス（ワーカー ID を含む）はキーに入れない | `IROCA_HARNESS_CACHE=0` |
| 指標の結果キャッシュ | 品質指標 `recolor_quality.compute_all_metrics`（4096² で 1 件約 5 秒）の結果を、`(入力, 出力, 評価マスク, 目標色)` の内容と `recolor_quality.py` / `colorspace.py`・numpy / scipy の版の SHA-256 をキーに `_harness_cache/metrics/` へ保存（2026-10-16）。出力が変われば計算し直す。値は型ごと戻すので計算直後と bit 一致（品質ゲート全 21 件で確認） | `IROCA_METRICS_CACHE=0` |
| PNG のデコードキャッシュ | `fixtures._load_rgba`（テクスチャ・GT・評価領域の読み込み口）のデコード結果を、ファイルの中身と Pillow の版の SHA-256 をキーに `_harness_cache/decoded/` へ `.npy` で保存（2026-10-17）。4096² で 1 枚 0.1〜0.4 秒 → 0.02 秒。1 枚 64MB なので被写体の画像 1 組で数 GB 使う | `IROCA_DECODED_CACHE=0` |
| SAM 提案の結果キャッシュ | `sam_proposal.proposal_for_click_full`（提案マスク + 診断）と `measure_sam_e2e.one_case`（e2e の 1 ケース）の結果を、AI 提案の純計算だけのダイジェスト（`fixtures.samops_digest`。下の段落）・ONNX・埋め込み / 凍結 logits・テクスチャ・GT・クリック・粒度と関与する Python ソースの SHA-256 をキーに `_harness_cache/results/` へ保存（2026-10-17）。どちらも 1 回に dotnet を 6〜10 回起動していた。共通部品は `fixtures.result_key / result_load / result_store`。ズーム再推論のクロップの埋め込みは、実 C# が作ったエンコーダ入力の中身・エンコーダ・onnxruntime の版をキーに `_harness_cache/cropemb/` へ置く（2026-10-20。以前は矩形だけをキーに作業ディレクトリへ置き、samops の入力画像 raw も「あれば使う」だったので、テクスチャ・C# の前処理・エンコーダを変えても古い物を使いえた。入力画像 raw はいま内容ハッシュ名） | `IROCA_RESULT_CACHE=0` |
| バッチ実行 | 同じテクスチャの複数ケース（通常 5 色）を Harness `--batch` で 1 プロセスにまとめ、dotnet 起動と 64MB の入力書き出しを 1 回にする。`run_harness_many` は `shareSelection` を立て、選択の結果をケース間で使い回す（2026-11-09。製品のプレビューと同じ規則で、設定の中で同じ位置のゾーンを同じゾーンとみなす。使えるかは選択の鍵の一致で決まる。5 色は変更先とゾーン名だけが違うので選択は 1 回で済む）。単発実行とのビット一致は `test_harness_batch_parity` が見る（2026-11-10 から、全項目を書いたゾーンで塗り先の色が `NearWhiteRecolorIsGentle` の境を越える組も入れる。塗り先の色はそれ自体は鍵に入らず、この bool を通して選択を変える）。性能計測などケースごとに選択から測りたい呼び出しと、出荷ゲート（`share_selection=False`）は立てない | 使い回しだけ止めるなら `IROCA_SHARE_SELECTION=0`（2026-11-10〜。キャッシュの鍵に `noshare` が付き、使い回した側の出力とは混ざらない） |
| ワーカー分離 | `dev_safe/_iou_csharp_work/<worker>-<実行の印>/` に分けて並列実行の書き込み衝突を防ぐ（`fixtures.worker_id`。印は xdist の実行の id、無ければプロセス ID。2026-11-10 までは `gw0` などのワーカー名だけで、同じ作業ツリーで別のセッションが回す pytest と名前が重なった）。通った実行の作業ディレクトリは終わりに消す（`Tests/conftest.py` の `pytest_sessionfinish`。落ちた実行の分は調べるために残し、`cache_gc.py` が 3 日で消す）。ハーネスのビルドはプロセス跨ぎのロックで直列化 | — |

**キャッシュキーには DLL のダイジェストが入っている**ので、`Code/` を変更して再ビルドした
時点で全エントリが自動的に無効化される（古い出力で緑になることはない）。
例外は AI 提案の結果（`sam_proposal`・`measure_sam_e2e`）で、DLL 全体ではなく `fixtures.samops_digest` を鍵にする（2026-11-09）。
`scripts/headless-run/SamOpsFingerprint/SamOpsFingerprint.csproj` が `Code/MaskSuggest/Ops` とそれが使う Core のファイルだけを
コンパイルした DLL（鍵を作るためだけで実行しない）と、`Harness.cs`・`SamOps.Arrays.cs`（Ops の配列を受ける口。製品が呼ばないので
ハーネスだけが partial で足す）のダイジェストで、選択や再着色だけを変えても提案（コールド 1 周で
約 50 件、1 件 1.2〜2.5 秒）を作り直さない。この DLL はハーネスのすぐ後に同じロックの中でビルドし、鍵はその場で計算して
ハーネスの来歴に入れる（2026-11-10、点検 B-6。以前は最初に提案を計算するとき、数分後に別にビルドしていて、その間に Ops を
編集すると、古い Ops で計算した提案が新しい鍵で保存されえた）。一覧から依存が漏れるとこの DLL がコンパイルできず、警告を出して DLL 全体の
ダイジェストに戻る（遅くなるだけで古い結果は使わない）。来歴の無い DLL（`IROCA_HARNESS_DLL`・スクリプトが自分で差し替えた DLL）も
DLL 全体に戻る。容量は、**ドライブの空きが `IROCA_CACHE_GC_MIN_FREE_GB`（下の掃除と同じ下限）を切ったときだけ**、下限の 1 割上まで
古い順に捨てる（2026-12-05〜。それまでは合計 150GB の上限。`IROCA_HARNESS_CACHE_GB` を立てれば合計の上限としても効く。
置き場は `IROCA_HARNESS_CACHE_DIR` で移す）。
**上限は「スイート 1 周分が全部入る」大きさでないと意味が無い。** 2026-09-14 の計測では 1 周の
作業集合が旧上限 8GB を超えており（4096² 出力 64MB × 300 件弱）、毎回古い順に捨てて次の周で
作り直すスラッシングになっていた（全体 8 分 30 秒のうち相当分が再実行）。さらに外部マスクの
パスにワーカー ID が入るせいで、同じ計算が別ワーカーに割り当たるだけでミスし、同一出力の複製が
上限を食い潰していた。いま捨てたものに実行中の DLL の分が入っていると pytest の warning 要約に
「ドライブの空きが下限 …GB を切り」と出るので、出たら worktree・scratchpad などを片付けて空きを作る。
捨てたのが使われなくなった DLL の分や印の無い古い分だけなら、次の周で計算し直さないので警告は出さない（2026-11-09）。
プロセス内メモは `IROCA_HARNESS_MEM_ENTRIES`（pytest では既定 2 件、`Tests/conftest.py` で設定）で件数を絞る
（無制限だとワーカー 1 つが 3GB 近く抱える。ディスクからの読み戻しは 0.04 秒なので少数で足りる）。テストファイルの
境界で、このメモ・入力の指標メモ・AI のセッションを手放す（同じ conftest のフック。AI のエンコーダーは作業領域が大きいのでテストごとに手放す）。

**使われなくなったキャッシュと作業ファイルの掃除**（2026-10-20、`dev_safe/Tests/regression/cache_gc.py`）:

**今の決まり（2026-12-05〜。下の経緯の日数・DLL の印・合計の上限で消す決まりはすべてこれに置き換えた）**:
キャッシュ（`_harness_cache/` の全部。実行キャッシュ・`results/`・`rows/`・`decoded/`・DLL の写し `dllsnap/`・ハーネスのビルド、
abcheck の入力キャッシュ）は**日数でも DLL の印でも消さない**。消すのは、ドライブの空きが `IROCA_CACHE_GC_MIN_FREE_GB`
（開発機 50GB・1TB 未満のテスト用 PC 25GB）を切ったときだけで、最後に使ったのが古い順に、同じ鍵のファイル
（`<key>.raw`・`.aux.json`・`.dllref`、oneshot の `<key>.npz`・`.out.raw`）はまとめて、ビルドの一式は丸ごと消す（6 時間以内に
使ったものは残す）。空けるのは下限ちょうどまででなく、下限の 1.5 倍まで（2026-12-26〜。下限ちょうどだと、始めた実行がすぐにまた下限を切り、
1 件書くたびに途中の掃除が走る）。きっかけはユーザーの「空き容量がまだあるのに有効なキャッシュを消したくない。消すと結果的に電気代などの
計算コストも増える」。それまでテスト用 PC では、空きが 90GB あるのにキャッシュが 6GB しか残っておらず、使われなくなった DLL の
分を 1 時間で消していたので、HEAD と候補を行き来するたびに HEAD の分を計算し直していた。日数で消すのは、使い回さない
作業ディレクトリ（`WORK_DIRS` と `srcbuild/`。開発機 3 日・テスト用 PC 1 日）と、名前に `.tmp` を含む書きかけ（1 日）と、
DLL の使用の印（`dlls/`、0 バイト。30 日）だけ。ドライブを空けておきたいなら下限を上げる。

**入力がもう使われないエントリはすぐ消す（同日の追加。`dev_safe/Tests/regression/cache_deps.py`）**: ユーザーの「無効になった
ものはすぐ消え、有効なものは空き容量が無くならない限り残り続ける」。キャッシュを書くとき（と当たったとき）に、エントリの横へ
**鍵に中身を入れたファイルの記録**を付ける（0 バイトの `<key>.dep-<id>`、ビルドの一式は中に `.dep-<id>`。中身は
`_harness_cache/deps/sets/<id>.json` に 1 回だけ）。追跡されたファイル（本体の `Code/`・`scripts/`、dev_safe の `Tests/`・
`scripts/` など）は （リポジトリ, パス, git の blob の id。CRLF の作業ツリーは LF にした id も）、追跡されていない入力
（`texture_sample` の大半・ONNX のモデルなど）は中身の sha256 で記録する。DLL は鍵にダイジェストしか入らないので、その DLL を
作ったソースの一覧（`tools/harness_build.py` の `BuildInfo.sources`）を `deps/dll/<sha256>/` に、AI 提案の鍵（samops）は鍵用の
DLL の入力を `deps/samops/` に置く（コメントだけの違いで同じ DLL になるので、見つかった一覧を全部置き、どれか 1 つが使えれば有効）。
記録の無い古いエントリも、DLL の印（`<key>.dllref`）と DLL の写しの `provenance.json` から DLL のソースが分かるので判定する。
pytest の開始時（xdist は親）・`generalization_report.py run`・`phantom_edges_report.py run`・`remote_test.py` の手元の掃除で
**毎回**、記録のファイルが**今の状態**のどれにも無いエントリを消す（作業ファイルの日数の掃除は今までどおり 6 時間に 1 回）。
今の状態は、本体と dev_safe それぞれの作業ツリー（index と、index と違うファイルの中身）・各 worktree・全ローカルブランチと
タグの先頭・その上の最近 30 日のコミットに現れる blob の id（`refs/remote-test/*` は入れない。入れると試したもの全部が有効に
なる）。開発機で 1〜2 秒（数え直すのは 0.5 秒。コミットの組が同じなら `deps/live/` のメモを使う）。最後に使ってから 1 時間
以内のものは残す（未コミットの編集を戻す行き来・走っている実行）。記録の無いもの・判定できないもの（DLL のソースの一覧が無い
外の DLL など）は消さない。テスト用 PC には開発機のブランチも作業ツリーも無いので、`remote_test.py` が開発機の今の状態の一覧を
毎回送り（`live.json.gz`。相手の `iroca-remote/live.json.gz` に置き、`IROCA_CACHE_LIVE_FILE` で渡す）、相手は自分の各スロットの
作業ツリーを足して判定する。一覧が無い・1 日より古ければ git の記録では消さない。追跡されていない入力は、キャッシュのある機械の
ファイルの中身で判定する。空きが下限を切ったときは、（1） 無効で猶予中 （2） 記録なし・判定できない （3） 有効 の順に、それぞれ
古い順に消す（`fixtures._cache_evict` も同じ順）。`python dev_safe/Tests/regression/cache_gc.py --dry-run` は、キャッシュの種類
ごとに「無効・猶予中・記録なし・判定できない・有効」の内訳を出す。記録を付けているのは、実行キャッシュ（直下）・`results/`
（oneshot・oneshot_script・sam_proposals・pick_clicks・gtl_*）・`rows/`・`metrics/`・`phantom/`・`ball/`・`decoded/`・
`gt_tolerance/`・`cropemb/`、DLL の写し（`dllsnap/`・`builds/`。provenance.json から）。`oneshot_samemb/`（ハーネスが自分で書く
埋め込みの控え）・`oneshot_masks/`（中身のアドレスのマスク）・作業の置き場の類には記録が無く、空きが足りないときだけ消える。
**鍵に入っていないファイルを記録に入れない**（入れると、そのファイルを変えただけで有効なエントリを消してしまう）。入れ忘れは
「残す」側に倒れるだけ。新しいキャッシュを足すときは、鍵に中身を入れたファイルを `fixtures.cache_deps`（か
`cache_deps.record`）に渡す。

**エントリが残る条件（2026-12-18。「最近使った」を、何の事実で・どれだけ残すかに言い直した）**: 時刻で守るのは競りを避ける分だけで、
それ以外は事実で決める。`cache_gc.py` の冒頭の説明が正（定数の長さの根拠もそこ）。要点:

| 残る理由 | 事実か時刻か | 長さ |
|---|---|---|
| 作ったときの入力が今の状態にある（有効。DLL はソースの一覧のどれかが全部ある） | 事実 | 無効になるまで（空きが下限を切ったときだけ古い順に消す） |
| 入力が今の状態に無い（無効） | 時刻 | 最後に使ってから 1 時間（`GRACE_S`。未コミットの編集を戻す行き来・書いた直後の実行） |
| 結果が揃わない（`.out.raw` だけで `.npz` が無い。読み込みは npz を見るので二度と当たらない） | 時刻 | 10 分（`INCOMPLETE_GRACE_S`） |
| 鍵の DLL がもうどこにも無い（ソースの一覧も写しも無い） | 事実＋時刻 | 最後に使ってから 6 時間（`GONE_GRACE_S`。使用の印は使っている間 30 分ごとに進む） |
| 試作の DLL（`--dll`）の結果で、ソースの一覧が分かる（テスト用 PC の置き場に残る木から掃除が作る。2026-12-20） | 事実＋時刻 | ソースが今の状態（worktree・ブランチ・タグ・`refs/iroca-keep`）にある間。無ければ、その DLL を最後に使ってから 24 時間（`TRIAL_GRACE_S`。DLL の写しも一緒に消す） |
| 試作の DLL の結果で、ソースの一覧が分からず、DLL の写しが `builds/<sha256 の頭 16 桁>/` に残っている | 事実 | 写しがある間（写しは空きが足りないときだけ消える。2026-12-19。それまでは写しがあっても 6 時間で消え、比べる相手の版を翌日に測り直していた） |
| DLL の写し・ビルドのまとまり | 事実 | 動いているプロセスの引数にその置き場の名前が出る間（試作の DLL は `--dll` で渡され、写しの mtime が進まない） |
| 持ち主の居る作業フォルダ（名前の pid のプロセスが居る） | 事実 | 居る間。居ない・別のプログラムに使い回されていれば 10 分の猶予の後に消す |
| 記録が無い・判定できないエントリ | 材料が無い | 消さない（空きが足りないときだけ古い順） |
| 空きのために消すときの守り | 時刻 | 単独のキャッシュ 30 分・ビルドのまとまりと作業ファイル 6 時間 |

HEAD と候補を行き来する使い方で作り直しが増えないのは、ソースの一覧がある DLL は「ソースが今の状態にあるか」で決めるため。試作の DLL は
ソースの一覧が分かればそれで、分からなければ写しが残っているかで決める（上の表）。
**比べる基準として残したい試作の版**は、worktree で開いておくか、`git update-ref refs/iroca-keep/<名前> <コミット>` で残す
（手元だけの ref で、push されない。要らなくなったら `git update-ref -d refs/iroca-keep/<名前>`）。不採用の版は何もしなくてよい。

**中身が同じ出力は 1 つにまとめる**（2026-12-20、`cache_gc._dedupe`）: 鍵が違っても、出力の変わらない版どうしや、許容範囲を動かしても
塗る範囲が変わらない段は、`results/*/<鍵>.out.raw` が同じバイト列になる（UH93 で 50.7GB のうち中身の違うものは 14.6GB）。掃除のときに
中身のハッシュで `_harness_cache/blobs/` へハードリンクする。読み書きの側は変わらない。1 回の掃除で使う時間は 5 秒までで、残りは次の掃除に回す
（`cache_gc.py --dedupe` なら最後まで）。リンクは mtime を共有するので、最後に使った時刻は `.npz` で見る。

**診断の台本でキャッシュと常駐を切らない**（2026-12-20）: `IROCA_RESULT_CACHE=0`・`IROCA_HARNESS_SERVER=`（空）の書き出しが台本から台本へ
写され、直近 44 時間の計測 16.4 時間のうち約 5 時間が、同じ自動調整を何度も計算し直す形だった。DLL も `IROCA_*` も鍵に入るので、切る必要は無い。
`--explain` などファイルを書き出す呼び出しだけ `oneshot.run(..., use_cache=False)` にする（常駐は未設定なら使われる。2026-12-27〜）。同じ画像・クリックで
許容だけを変えるなら、`oneshot.script` に `tolerance` の手を並べて `emit="all"` にする（自動調整が 1 回で済む）。切ったまま 20 回動かすと
標準エラーに知らせが出る。
空きが下限を切ったときの消す順は、持ち主の居ない作業フォルダ → 猶予を過ぎた作業ファイル → 使い終わった置き場（テスト用 PC の
`iroca-remote` 直下で、24 時間どのファイルも書かれず、動いているプロセスの引数にも名前が出ないもの。`inbox` は動いていない実行の分）
→ キャッシュ。置き場は担当が手で作るので印が無い。使い回す物を置き場の直下に置くなら、その中に空のファイル `.keep` を置く（置けば消さない）。
**スロット 1〜は worktree でなく別の clone** なので、`git worktree list` に出ない。掃除はテスト用 PC の各スロットの
`dev_safe`（作業フォルダ・キャッシュ）も見る（スロット 1 の `_iou_csharp_work` に 27GB 残っていたのは、そこで pytest を回さず掃除が
一度も届かなかったため）。

**実行の見張り**（2026-12-18）: `remote_test.py` は相手で動かす引数を `dev_safe/Tests/regression/cache_gc.py --run -- <引数>` で包む
（`IROCA_REMOTE_GUARD=0` で包まない。相手の agent は変えない。dev_safe は毎回送る）。始める前に空きが下限（256GB のドライブで 25GB）を
切っていれば、pytest でなくても掃除を回し、それでも「始めない」線（下限の 5 割）に届かなければ実行せず理由と内訳を返す（終了コード 93。
手元では回し直さない）。実行中は 3 秒ごとに空きを見て、「危ない」線（下限の 2 割。下限 3GB）を切ったら実行を止めて理由と内訳を書く
（終了コード 94。空きが 0.2GB まで尽きると OS も ssh も入れなくなった）。`remote_test.py status` と `cache_gc.py --report` は、空きと大きい物の
内訳（最後の掃除が数えた控え `usage.json`。数え直さない）を出す。`cache_gc.py --dry-run --by-dll` は、キャッシュのエントリを鍵に入った
DLL ごとに集計し、その DLL のソースの一覧・最後に使った時刻・判定ごとの大きさを出す。

**相手に ssh で入れないとき**（2026-12-18）: `Connection closed`・`kex_exchange_identification: Connection reset` が確率で出るなら、
空きより先に、固まった接続の受け手を疑う。空きが尽きている間に認証の前で止まった `sshd.exe`（サービスの sshd の直下にあり、子プロセスを
持たない）が残ると、`MaxStartups` の枠を埋めて新しい接続が落とされる（相手の `OpenSSH/Operational` の記録に `past MaxStartups`）。
実行は ssh の接続の子として動くので、sshd を丸ごと止めず、子を持たない古い受け手だけを止める。

以下は経緯。
キーがハッシュなので、DLL やソースを変えた後の古いエントリは二度と当たらない。容量上限があったのは
実行キャッシュ（`*.raw`）だけで、ほかのキャッシュ（`decoded/` `results/` `rows/` `metrics/`
`gt_tolerance/`）と作業ディレクトリ（`_sam_freeze_work/` `_sam_e2e_work/` `_spike/evidence/`
`_iou_csharp_work/` など）は書きっぱなしだった。この時点で本体の dev_safe は 120GB を超え、
そのうち 77GB は 3 日以上使われていなかった。いまは pytest の開始時（xdist なら親プロセスで 1 回、
6 時間に 1 回まで）に、**キャッシュは 30 日（2026-11-08 に 7 日から）、作業ファイルは 3 日、名前に `.tmp` を含む書きかけは
1 日**使われなかったものを消す。さらに実行キャッシュ（`*.raw`）は、**作った DLL が 1 日使われなくなったら日数を待たず消す**
（`fixtures._mark_dll_used` が DLL を使うたびに `_harness_cache/dlls/<ダイジェスト>` の mtime を進め、
`<key>.dllref` に DLL のダイジェストを書く。`cache_gc._sweep_dead_dll` が、印が `IROCA_CACHE_GC_DLL_DAYS`（既定 1）日
動いていない DLL の `.raw` / `.aux.json` / `.dllref` を消す。ビルドを往復する A/B の間は印が進むので消えない。
`.dllref` の無い古いエントリは日数で消える。2026-11-24 から、鍵に DLL のダイジェストが入る結果キャッシュ
`results/oneshot`・`results/oneshot_script` も同じ印を持つ: `oneshot.run`・`oneshot.script` が置くとき（と、印の無いエントリに
当たったとき）に `<key>.dllref` を書き（`fixtures.result_dllref`）、`_sweep_dead_dll` が同じ鍵のファイル（`<key>.npz`・
`<key>.out.raw`・`<key>.s<k>.out.raw`・`<key>.dllref`）をまとめて消す。テスト用 PC ではこの 2 つが 50GB 近くあり、日数と空きでしか
消えていなかった。ほかの結果キャッシュ `results/` `rows/` は未対応）。「使った」は mtime で見る。キャッシュは当たったときに
`fixtures.touch` で mtime を進め、作業ファイルは使うたびに書き直されるか touch される
（atime はウイルス対策の読み取りでも進むので使えない）。消したものがまた要れば計算し直すだけで、
結果は変わらない。走査はふだん 0.2 秒程度。消すと pytest の要約に 1 行出て、
`_harness_cache/cache_gc.log` に記録が残る。手で回すなら
`python dev_safe/Tests/regression/cache_gc.py [--dry-run]`。止めるなら `IROCA_CACHE_GC=0`、
日数は `IROCA_CACHE_GC_DAYS` / `IROCA_WORK_GC_DAYS`。対象の作業ディレクトリは gitignore 済みで
追跡ファイルを含まないことを `test_cache_gc.py` が git で確かめている。
2026-10-22 から、掃除する範囲を**本体リポジトリの各 worktree に置いた dev_safe の複製**
（`git worktree list` で探す）と abcheck の `%TEMP%/iroca-abcheck`（止められた実行が残した `<pid>/` と
入力キャッシュ）に広げた。以前は自分の dev_safe しか見なかったので、テストを回さなくなった複製は
一度も掃除されず、複製 5 つで 229GB 溜まっていた。
2026-12-18 から `%TEMP%` の自分たちの物も見る: `remote_test.py` の実行ごとのフォルダ(名前に pid。止められた実行の残りは
持ち主が居なければ消す。pid の無い以前の名前は 1 日)と、計測・EditMode テストの置き場(`iroca-perf`・`iroca-edge-bench`・
`iroca-grad-bench`・`iroca-editor-tests`・`iroca-desktop-run`。7 日書かれないファイル)。さらに、ドライブの空きが
`IROCA_CACHE_GC_MIN_FREE_GB`（既定 50GB。冷えた状態から回帰を 1 回回すと複製 1 つのキャッシュが
20〜26GB まで育つので、その 2 回分。1TB 未満のドライブでは 2026-11-24 から 25GB。256GB のテスト用 PC では 50GB を
いつも切っていて、有効なエントリまで空きのために消していた）を切っていたら、6 時間の間隔を待たずに走り、日数に届かないものも
最後に使ったのが古い順に空きが戻るまで消す。守るのは競りを避ける分だけ（上の「エントリが残る条件」。2026-12-18 までは 6 時間以内に使ったもの全部）。
それでも足りなければ pytest の要約に、キャッシュ以外（取り込み済みの worktree・scratchpad・
Unity の確認用ホスト）を見直すよう 1 行出す。これらは掃除の対象にしない。
キャッシュ置き場の中のハーネスのビルド（`stamp.json`・`*.runtimeconfig.json`・書き出した `Harness.csproj` のある
フォルダ。`builds/<sha>/`・`gtless_probe/<名前>/` など）は、ファイル単位でなく 1 つのまとまりとして扱う。中のどれかが
日数以内に更新されていれば丸ごと残し、全部古ければ丸ごと消す（2026-11-09）。dotnet build が写す `UnityEngine.*.dll` は
元の日時のままなので、ファイル単位ではビルドした直後でも消され、ハーネスが起動しなくなっていた。
測るときの DLL の写し（`dllsnap/`）と index・コミットから書き出したビルドの残り（`srcbuild/`）は、キャッシュの 30 日でなく
DLL の印と同じ `IROCA_CACHE_GC_DLL_DAYS`（既定 1 日）使われなければ消す（2026-11-10。ソースを変えるたびに増え、実行の間しか要らない）。
**小さいドライブ**（2026-11-14）: 上の日数は開発機の 2TB 向けの値で、256GB のテスト用 PC では、C# を変えるたびに増える
実行キャッシュ（回帰 FULL 1 周で 1 版 約 37GB）と作業ファイルで、1 日のうちに空きが 6GB まで減った。そこで、dev_safe のある
ドライブが 1TB 未満なら、既定をキャッシュ 7 日・作業ファイル 1 日にする（環境変数で指定すればそちらが勝つ）。さらに、掃除のときに
実行キャッシュ（`*.raw`）の合計を **150GB とドライブの 30% の小さい方**（`IROCA_CACHE_GC_RAW_GB`。256GB で約 70GB、2TB では
150GB で今までどおり）まで、最後に使ったのが古い順に削る（1 時間以内に使ったものは残す）。実行中の上限（fixtures の
`IROCA_HARNESS_CACHE_GB`、150GB）は変えていない。`generalization_report.py run`・`phantom_edges_report.py run` は pytest を
通らないので、run の始めに同じ掃除（`maybe_sweep`）を呼び、通った run の終わりにワーカーごとの作業ディレクトリ（`gen<i>-<pid>`・
`ph<i>-<pid>`。名前が毎回違うので使い回されず、1 回で約 5GB 残っていた）を消す。pytest の後片付け（通った実行だけ）も、
作業の置き場の 1 段下（`_sam_e2e_work/thin_detail/<ワーカー>-<印>`）まで消す。
**今のコードで当たらない実行キャッシュは、実行のたびに消す**（同日）。pytest（親が DLL を固定した直後）と上の 2 つの run は、
始めに今の DLL へ使った印を付け、6 時間の間隔を待たずに `cache_gc.sweep_dead_dll_now` で、印が `IROCA_CACHE_GC_DLL_DAYS`
使われていない DLL の `*.raw` を消す。小さいドライブではこの既定を 1 時間にした（印は使っている間 30 分ごとに進むので、
並行して走る別の実行の DLL は消さない。2TB では 1 日のまま）。キャッシュが有効かどうかを判断できるのは、DLL の印を持つ
実行キャッシュと `results/oneshot`・`results/oneshot_script`（2026-11-24〜）だけ。ほかのキャッシュ（ほかの `results/`・`rows/`・
`decoded/` など）は鍵が入力のハッシュだけで、どの入力から作ったかが残らないので、これまでどおり日数で消す。
テストを相手で回すと、手元では pytest が始まらず、この掃除も走らない。そこで `tools/remote_test.py` は、相手へ送る前に
手元の dev_safe でも pytest の開始時と同じ `maybe_sweep` を呼ぶ（使われなくなった DLL の分は毎回・印の期限は手元の 2TB では
1 日、日数での掃除は 6 時間に 1 回。ふだん 0.1 秒かからない）。
**キャッシュの効率**（同日）: 一度でも当たった実行キャッシュは 1 割強（開発機 362/2842 件・テスト用 PC 209/1458 件）で、
C# を変えるたびに全件を作り直す。そこで実行キャッシュは **zstd（レベル 3）で縮めて置く**（`fixtures._RAWZ_MAGIC` で始まる。
4096² の 64MB が約 8 分の 1、縮める・戻すとも 1 件 約 0.02 秒。縮める前の古いエントリもそのまま読める。戻した配列はビット一致）。
2026-11-24 から、ほかのキャッシュも縮めて置く（どれも読み戻した配列はビット一致で、`test_cache_gc.py` が確かめる）:
- `oneshot.run`・`oneshot.script` の出力（`results/oneshot*/<key>*.out.raw`）は、**入力のテクスチャとの XOR** を zstd で縮める
  （`fixtures.write_cached_out`・`read_cached_out`、先頭が `ZSTXRAW1`）。塗った所しか入力と違わないので XOR はほとんど 0 で、
  zstd だけの約 5 分の 1（4096² で 14.7MB → 2.35MB）。読むときは呼び手が持っている同じ入力で戻す。入力と出力の形が違えば
  XOR せず `ZSTZRAW1` で置く。それまでの形式（`ZSTZRAW1`・無圧縮）もそのまま読める。
- デコード結果（`decoded/`）は `.npy` を zstd で縮めて `<鍵>.npy.zst` に置く（4096² の 64MB が 0.1MB 前後）。縮める前の
  `.npy` は読まず、1 回デコードし直して新しい形で置く（古いものは日数で消える）。
- `results/` の npz は 2026-11-23 から deflate（`np.savez_compressed`）。それより前に無圧縮で置いた分（開発機の
  `results/sam_proposals` 45.8GB の大半）は、`python dev_safe/Tests/regression/cache_gc.py --recompress [--dry-run]` で一度だけ
  置き直す（mtime を保ち、tmp に書いて読み直して確かめてから差し替える。走査の後に使われたもの・読めないもの・開かれていて
  差し替えられないものは飛ばす）。
また、使い回されない中間ファイルを使い終えたら消す: `sam_proposal.proposal_for_click_full` は呼び手が渡した作業ディレクトリ
（logits・post・クロップ。提案は結果キャッシュ、クロップの埋め込みは `cropemb/` に残る）を、`measure_evidence_autotune.run_case`
は自分で書いた証拠・含めるマスクの raw を、ハーネスへ渡し終えたら消す（開発機で `_sam_freeze_work` 133GB・`_spike/evidence` 64GB
が、作った後にほぼ一度も読まれずに残っていた）。
`tools/visual_review.py compare --engine csharp` の再現データの replay（2026-11-21 までは固定設定のケース）も同じ `run_harness_many`
（キャッシュ + `--batch`）を通るが、**選択を使い回さずに**（`share_selection=False`、鍵に `noshare`）測る（2026-11-10、点検 D-3）。
書き出しは選択キャッシュを使わないので、出荷ゲートはその経路を測る。回帰が使い回して測った同じケースの出力がキャッシュにあれば
（`fixtures.cached_outputs`）突き合わせ、1 画素でも違えば「選択キャッシュの鍵の漏れ」として出し、approve を止める
（`change_summary.json` の `selection_share_check`）。状態 (b) のパネルは `oneshot.py` の結果キャッシュ（鍵にクリックの位置と
塗り先が入る）を回帰と共有する。同じ DLL で compare をやり直すときはキャッシュに当たる。

**DLL のバイト列は「ソース + コンパイラ」だけで決まる**（2026-09-14、`Harness.csproj` の
`EnableSourceLink=false`）。それまでは SourceLink が `obj/Harness.sourcelink.json` に git の HEAD
コミット SHA を埋め込み、それが CoreCompile の入力だったので、**ドキュメントだけのコミットでも次の
ビルドで DLL が書き換わり、実行キャッシュが丸ごと無効化されていた**（コミットごとにコールドラン）。
空コミットを挟んで再ビルドしても SHA-256 が変わらないことを確認済み。
2026-11-10 からビルドしたディレクトリにも左右されない（`PathMap`）。
2026-11-15 から PDB を作らない（`DebugType=none`。`SamOpsFingerprint.csproj` も同じ）。PDB は文書ごとのチェックサムを持ち、
DLL はその PDB の id を持つので、それまではコメント・空行・空白・改行の種類だけの違いでも DLL が変わり、実行キャッシュが全部外れていた。
今は DLL が IL とメタデータだけで決まるので、コメントだけの変更、LF の作業ツリーと CRLF で書き出した index・コミットの違いでは
同じ DLL になり、キャッシュに当たる。代わりに、ハーネスが落ちたときのスタックトレースに行番号が出ない。

**ハーネスのビルドと、測る DLL の固定**（2026-11-10、点検 B-7②・B-6・D-5）。ビルドは `tools/harness_build.py` に一本化し、
dev_safe の `fixtures.ensure_harness` と `scripts/golden/golden_lib.build_harness` の両方がそれを使う。
- ビルドはプロセスをまたぐロックの中で行い、前後でコンパイルするソースの中身（git の blob の id。`git hash-object` で
  autocrlf の変換をかけて数える）を取る。食い違ったら作り直し、DLL がどのソースから作られたかを来歴（`sources`）として返す。
- ソースの中身が前回のビルドと違うのに DLL が同じなら、MSBuild が CoreCompile を飛ばした（mtime を保ったままのコピー・unzip）と
  みなして `--no-incremental` で作り直す（記録は `scripts/headless-run/obj/iroca_build_record.json`）。
- **何も変わっていなければ MSBuild を起動しない**（2026-11-12。`harness_build._verified_build`）。ソースを変えていないときの
  `dotnet build` は何もコンパイルしないが、起動と評価に csproj 1 つあたり 1.5〜2 秒かかる。pytest は起動のたびに親で 2 つ
  （ハーネスと鍵用の DLL）、golden はモジュールごとに 1 つビルドしていた（どんなに小さい pytest の実行にも約 3 秒。全回帰 1 周で 5 回・計 10 秒）。
  作業ツリーのビルドでは、コンパイルするソースと csproj・props の中身（上と同じ git の blob の id）・参照する Unity の DLL
  （パス・大きさ・更新時刻）・いまある DLL のバイト列（ハーネスと鍵用の DLL）が、前後でソースが同じと確かめたビルドの記録
  （`scripts/headless-run/obj/iroca_build_verified*.json`）と全部同じときだけ、その来歴を返す。1 つでも違えば今までどおりビルドする。
  .NET SDK を入れ替えただけでは作り直さない（ソースを変えるか `obj` を消せば作り直す）。必ずビルドさせるなら `IROCA_HARNESS_BUILD_ALWAYS=1`。
  dev_safe の小さなテストファイル 1 つの実行が 6.6 秒 → 2.5 秒、`pytest scripts/golden` が 20.6 秒 → 15.2 秒（開発機）。
- dev_safe 側は、作った DLL のフォルダを `_harness_cache/dllsnap/<DLL の sha256 の先頭 16 桁>/` へ写し（約 2MB。xml と exe は
  写さない）、来歴（`provenance.json`）を添えて、**写した DLL を測る**。pytest では親プロセス（`Tests/conftest.py` の
  `pytest_configure`）が 1 回ビルドし、`IROCA_HARNESS_PINNED` に来歴のパスを入れて全ワーカーに同じ DLL を渡す（ヘッダに
  `[iroca] ハーネス <sha16>(…)を全ワーカーで使う` と出る）。それまでは各ワーカーが `bin/Release` の DLL をその場で使っていて、
  同じ作業ツリーで別のセッションが作り直すと、1 回の pytest が複数のコードの結果を混ぜて「全パス」と出しえた。DLL のダイジェストを
  (パス, mtime, 大きさ) でメモしていたので、鍵を計算した後に作り直されると、新しい DLL の出力が古い鍵でキャッシュに入り、残った。
- `IROCA_HARNESS_DLL`（ビルドせずに外の DLL を測る）は、使うたびに RuntimeWarning を出し、pytest のヘッダにも出す。来歴が無いので、
  出荷ゲート（`visual_review.py` の snapshot / compare）は `--allow-external-dll` が無ければ断り、付けても承認はできない。
- 写しはキャッシュと同じく、ドライブの空きが足りないときだけ `cache_gc.py` が丸ごと消す（2026-12-05〜。それまでは使われなくなって
  1 日）。使っている間は fixtures が 30 分ごとに mtime を進める。

**`measure_evidence_autotune.run_case` の結果キャッシュ**（2026-09-14、`_harness_cache/rows/`、
`IROCA_ROW_CACHE=0` で無効化）: 同じ被写体 × クリックを、標準の床・汎化レポート・視覚レビューが別ワーカーで繰り返し
採点する。出力は `oneshot.py` の結果キャッシュが返すが、採点（島・GT 許容）が 4K で数秒かかるので、行（採点の値）を
**関与する Python ソース**（measure_evidence_autotune・oneshot・measure_residual・measure_click_position・gt_tolerance・
fixtures ほか）と DLL・ONNX・テクスチャ・GT・評価領域・GT 許容上書き（JSON + マスク PNG）の内容ダイジェスト、クリックを
キーにして保存する。しきい値や規則を書き換えれば自動で無効化される（DLL ダイジェストと同じ考え）。`return_outputs=True` の
出力配列は保存せず、ヒット時も同じ引数で `oneshot.run` を呼び直す（その結果キャッシュが返す）。
行だけが要るときは、覚えたクリックの位置（`results/pick_xy`。テクスチャ・正解・評価領域の中身と選び方のソースが鍵）で先に行を引き、
当たれば画像を読まずに返す（2026-12-24〜）。

**状態 (b) の計算は、回帰・汎化の行・視覚レビューで分け合う**（2026-12-24〜）: `oneshot.run` の結果キャッシュの鍵には `emit`
（証拠・除外のマスクも作るか）が入る。塗りは同じなのに入口ごとに `emit` が違うと、同じ被写体・クリック・塗り先を別の物として
計算し直す（品質ゲートの 33 被写体 × 5 色を、直後の視覚レビューがもう一度塗っていた）。状態 (b) を頼む入口は、マスクが
要らなくても `emit=True` にそろえる（`window_cases.paint_case`・`measure_evidence_autotune.run_case`・`run_assisted`。守りは
`test_shared_state_b.py`）。

**段の控えの鍵の監査**（`test_stagememo_key_audit.py`）は、全部一致した結果だけを DLL・入力・ゾーンの鍵で使い回す（2026-12-24〜。
食い違い・失敗は控えない。C# を変えれば回り直す）。計算し直すと 1 ワーカーが 100〜140 秒かかり、温まった回帰の終わりを決めていた。
手で回す `stagememo_audit.py` は毎回計算する。

`measure_residual.island_mask` は erode 済 GT 内部の画素だけを集めて HSV を計算する（全画面版と
bit 一致、1.2 秒 → 0.3 秒）。

**ハーネスは常駐させて使う**（2026-11-11 に pytest から始め、2026-12-27 から `headless_io.run` を通る呼び出し全部の既定。
`IROCA_HARNESS_SERVER=0` で毎回起動に戻る）。全回帰は 1 周でハーネスを約 1400 回呼び、起動の固定費（16 画素の入力でも 1 回約 0.14 秒）が積み上がっていた。
`Harness.cs` の `--serve` は標準入力から 1 行 1 件の依頼を読み、同じプロセスで `Main(args)` をそのまま呼んで、
その依頼の標準出力・標準エラー・終了コードを 1 行で返す。依頼ごとに、並列度の上書きと「色の表を使わない」を依頼の前の値へ戻し、
作業配列のプールと色の表のキャッシュを空にする（単発の起動はどちらも空で始まる）。例外で終わった依頼は単発と同じ終了コード
（0xE0434352）を返して、そのプロセスは終わる。自己検査のモード（`--nativememselftest` など、起動からの絶対値を確かめるもの）は
受けず、呼び手が単発で起動する。診断の書き出し（`--explain`・`IROCA_STAGE_DUMP`）と、`--serve` を知らない古い DLL も単発で起動する
（書き出しの番号と記録がプロセスの中で積み重なり、常駐だと前の依頼の分が混ざるため）。呼び手は
`dev_safe/Tests/regression/harness_server.py`（プロセスごとに DLL 1 つにつき 1 本・合わせて 3 本まで。環境変数が
変われば起動し直す。別のスレッドが使っている間は単発で起動する。空きメモリを待つ前に、使っていない分を畳む）。出力に関与しないので、実行キャッシュの鍵と審査の内容ハッシュに入れない。
単発との一致は `test_harness_server.py` が毎回見る。全回帰では、単発と常駐で別々のキャッシュに入れた 2761 件
（実行キャッシュの出力 559・自動調整の導出値 259・行・提案など）がすべてバイト一致した（2026-11-11）。
開発機ではプロセスの起動が 1676 → 739 回、全回帰 5 分 15 秒 → 4 分 49 秒。テスト用 PC（i5-1340P）は起動の固定費が 1 回約 0.27 秒と
大きく、ハーネス 1 回あたり 0.845 → 0.580 秒、テストの合計時間 2217 → 1629 秒（−26%）。常駐は依頼の間に 1 つ約 190MB を持つ
（4K の依頼の後。4 並列で約 0.8GB）。

**試作の台本も常駐にした**（2026-12-27）。直近 7 日のテスト用 PC の時間（約 104 時間）の半分近くは回帰でも計測の道具でもなく、
`_spike` の台本だった。その多くが `IROCA_HARNESS_SERVER=1` を立て忘れ、プロセスプールで 7〜10 本並べて、1 件ごとに dotnet を起動し直し、
1 件ごとに製品の既定（論理コア数 − 2）のスレッドを立てていた。台本ごとに直すと新しい台本でまた漏れるので、共通の部品の既定を変えた:
未設定なら常駐を使い、プロセスプール（`multiprocessing`）の子では `IROCA_HARNESS_THREADS` の既定を 2 にする（`harness_server.POOL_THREADS`）。
テスト用 PC で 7 並列・53 件の CPU 秒は、毎回起動 1024 → 常駐・スレッド 2 で 486（−53%）。メモリの足りない 14 並列（重い台本が 2 本
同居した形）でも 1021 → 676（−34%）で、遅くもならない（どれも 2 巡の平均。出力は全件一致）。空きが足りないときに自分の常駐まで畳む形は、
起動し直しで損をしたので入れていない。
計測と台本は dev_safe の `_spike/test_cost_2026-12-27/`。

**常駐はテストをまたいで生き続ける**（2026-11-12 に直した）。呼び手は「環境変数が変わったら起動し直す」が、pytest がテストの段
（setup・call・teardown）ごとに書き換える `PYTEST_CURRENT_TEST` まで数えていたので、上の数字のとき常駐は実際にはテストごとに
起動し直されていた（1 周 1128 件の依頼に起動 459 回。終了待ちだけで計 123 秒かかり、新しいプロセスは JIT も最初からになる）。
この変数だけは数えない（`harness_server._ENV_IGNORED`。ハーネスも .NET のランタイムも読まない。`test_harness_server.py` の
`test_server_survives_test_boundaries` が見る）。開発機の全回帰（golden・source_checks・unit-run 込み 1653 件、実行キャッシュだけ空 =
C# を変えた直後の状態、4 並列）は、直す前の常駐 5 分 18 秒・毎回起動 4 分 19 秒 → 3 分 05 秒。ハーネスの待ちは 4 ワーカー合計で
513 秒（毎回起動）→ 232 秒（起動の固定費より、JIT が温まったまま使えることが効く。自動調整 1 回が平均 1.1 秒 → 約 0.5 秒）。
テストをまたいで状態を持ち越すようになったので、同じ条件の全回帰を「毎回起動」と「テストをまたぐ常駐」で回し、実行キャッシュの出力 559 件・
自動調整の導出値 259 件・行 86 件がすべてバイト一致することを確かめた（8 並列でも同じ）。常駐の山は変わらない（dotnet の同時合計の最大 2.3GB）。
ハーネスを直に `subprocess` で起動する呼び手は常駐を通らない（`edge_bench.run_dll` は 2026-11-12 に `headless_io.run` へ替えた）。

ハーネスのスレッド数は `IROCA_HARNESS_THREADS` で上書きできる。未設定のとき、xdist 並列中は
fixtures が **論理コア数の半分**（16 コア機で 8）を子プロセスへ渡し、単独実行（`-n 0`）では製品と
同じ `ProcessorCount-2` のままにする（2026-09-14）。製品既定のまま 4 ワーカーが同時に走ると最大
56 スレッドが 16 コアを取り合っていた。コールドラン（キャッシュ空・全回帰）の A/B では所要時間が
7 分 39 秒 → 7 分 35 秒で同等、平均 CPU 使用率が 70% → 62% に下がり、321 件の出力は全て byte
一致した（並列化しているのは整数ヒストグラム・min/max など順序非依存の集約だけなので、
スレッド数は出力に影響しない。単体でも 2/4/8/14 スレッドで一致を確認）。

**並列数はコア数と起動時の空きメモリで自動的に減る**（`dev_safe/Tests/conftest.py`）。既定の上限は `pytest.ini` の 8
（2026-11-12 に 4 から。Python 側は 1 ワーカー 1 コアしか使わないので、16 コアの開発機では 4 並列だとコアが余っていた。
開発機の全回帰 1653 件: キャッシュの温まった状態 1 分 32 秒 → 59〜71 秒、C# を変えた直後の状態 3 分 05 秒 → 2 分 39〜42 秒。
8 並列のときの python + dotnet の同時合計の最大は 6.8〜7.6GB で、1 ワーカー 0.85〜0.95GB。ハーネスのスレッド数を 8 → 4 に
減らすと 3 分 04 秒で、速くならなかった）。まず論理コア数の半分まで下げ、次に
`(空き − IROCA_MIN_FREE_GB) ÷ 1 ワーカーの見積もり` に収まる数まで `-n` を下げる（見積もりは
`IROCA_WORKER_GB`、既定 1.0GB。2026-11-11 に 1.5GB から下げた。根拠は `Tests/conftest.py`。固定は `IROCA_TEST_WORKERS`）。
2026-12-09 から、1 ワーカーの見積もりは**その機械で実際に使った量から覚える**: 親が実行中に空きメモリを 2 秒ごとに測り、
減った量 ÷ ワーカー数を機械ごとの `%LOCALAPPDATA%\IrocaTests\worker_mem.json` に足す（30 秒未満・1 並列・中断した回は残さない）。
次の回は直近 5 回の最大 × 1.2（0.4〜2.0GB に収める）で見積もる。記録が無ければ 1.0GB、`IROCA_WORKER_GB` を立てればそれが勝つ。
15GB のテスト用 PC（空き 7.8GB）で、1 回目は 3 並列・176 秒（実測 0.67GB/ワーカー）、2 回目は 4 並列・134 秒になった。減らしたときは結果の最後に
`[iroca] … ワーカーを 4 → N に減らしました` と出る（2026-10-16 までは `-q` だと何も出ず、
普段使いの空き 10〜13GB で 1 並列に落ちていても気づけなかった）。同日の実測（ウォーム・全回帰）は
1 並列 11 分 47 秒、4 並列 3 分 25 秒。2026-11-01 の実測（4 並列・キャッシュ空・全回帰、dotnet を含む）では
同時合計の最大はコミット 4.82GB・Working Set 4.51GB。重いファイルが同時に当たるかで 1GB 以上ぶれるので、
比べるときはワーカーごとのピーク（最大 1.61GB）も見る。

**pytest では `OPENBLAS_NUM_THREADS=1`**（`Tests/conftest.py`、numpy の読み込みより前に設定。`tools/visual_review.py` も
2026-11-09 から同じ 4 つの設定を先頭で立てる）。numpy と scipy は
それぞれ OpenBLAS を持ち、既定では読み込むだけでスレッド数ぶんの作業領域を確保する（16 コア機で 1 プロセス計 1GB の
コミット。実際に触るのは 60MB 程度）。1 にすると 40MB。キャッシュが効く全回帰の時間は変わらない。
**ハーネスは `DOTNET_gcConcurrent=0`**（同じ conftest、環境変数で子プロセスへ引き継ぐ）。5 色のバッチのピークが 0.91GB → 0.72GB。
**`DOTNET_GCConserveMemory=7`** も同じ conftest で立てる（2026-11-08）。4096² の 5 色のバッチが 0.78GB → 0.71GB、時間は同じ。
ハーネスの残りの山の大半は製品の作業配列（ネイティブ）で、ハーネスの入出力の写し（byte[] ⇔ Color32[]）をやめても山は下がらなかった。
**onnxruntime のセッションはメモリアリーナを切る**（`enable_cpu_mem_arena = False`。`sam_proposal.py`・`measure_sam_e2e.py`・
`freeze_sam_fixtures.py`）。既定のままだと SAM のエンコーダーは 1 回の推論で作業領域を 1.1GB 確保し、セッションを捨てるまで
持ち続ける（切ると山 0.35GB・推論後 0.08GB）。出力はビット一致。メモリを調べるときは、numpy の配列（tracemalloc に出る）と
ネイティブの確保（出ない）を分けて見ること。ワーカーが配列の合計より 0.5GB 以上大きければ、ネイティブのライブラリを疑う。

2026-11-08 の実測（4 並列・キャッシュ空・全回帰、python + dotnet の同時合計。別セッションの作業と重なった回を含む）:
同時合計の最大 4.87GB → 4.12GB、中央値 2.69GB → 1.99GB、90 パーセンタイル 3.72GB → 2.88GB。
1 ワーカーの python の山 1.48〜1.74GB → 0.80〜1.04GB、ファイルをまたいで持ち越す量 0.74〜1.28GB → 0.25〜0.51GB（dev_safe 52feaae）。
効いたのは上のアリーナのほか、品質指標の全画面の一時配列を帯ごとの計算・同じ配列の上の計算にしたこと（`recolor_quality.py`、
指標はビット一致）、`fixtures.iter_subject_cases` が渡し終えた出力を持たないこと、テストが使わない配列を持ち続けないこと。
残る山は「python が入力・出力・GT を持つ（4096² で 0.3〜0.6GB）間にハーネス（0.7〜1.0GB）が走る」形で、これ以上は
製品の作業配列を減らすか、並列数を下げるかになる。
同日に製品の作業配列を減らした（プールの空きを型で共有・ゾーン 1 つのときの占有率・デコンタミのバッファをゾーンごとに。
出力はビット一致）後の同じ計測では、同時合計の最大 4.12GB → 3.34GB、90 パーセンタイル 2.88GB → 2.57GB、テストごとの
ハーネスの山は最大 0.91GB・中央値 0.59GB。

ここでいう「空き」と、ハーネス起動前の空き待ち（`IROCA_MIN_FREE_GB`、既定 4GB。待ちの上限は
`IROCA_MEM_WAIT_S`）は、どちらも `dev_safe/Tests/regression/memory_guard.py` が出す
「空き物理メモリ」と「コミット余裕」の小さい方。**コミット余裕には自動管理のページファイルの伸びしろを足す**
（2026-10-20〜。上限は RAM の 3 倍程度、ディスクの空きから `IROCA_PAGEFILE_DISK_RESERVE_GB`（既定 10GB）を残した分まで）。
Windows がページファイルを広げるのは誰かが今のコミット上限を超えて確保したときだけなので、
「今の上限 − 使用量」だけを見て手前で待つと自分では拡張を起こせない。実際に、物理が 6GB 空いているのに
コミット余裕 1GB でワーカーが 30 分ずつ止まっていた。拡張の最中に確保が断られた分は、OOM の再試行で吸収する。
memory_guard.py は出力に関与しないので、実行キャッシュ・行キャッシュ・審査の内容ハッシュのどれにも入れない
（以前は `headless_io.py` の中にあり、待ちの調整だけでキャッシュと承認が無効になっていた）。

**テストモジュールの大域変数に大きな配列を溜めない。** xdist のワーカーはファイルをまたいで
生き続けるので、モジュール変数の dict に出力画像やテクスチャを入れると、そのファイルが終わっても
解放されない（2026-10-16 に 2 か所・計 3.3GB を確認して修正。1 ワーカーが 6.6GB まで膨らんでいた）。
ファイルの中で使い回すなら module スコープの fixture にするか、直近の 1 件だけ持つ。
- **`scripts/golden` は `dev_safe/Tests/regression/` に含まれない**（別ツリー）。合成入力で
  自己完結しており実行は数十秒なので、`Code/Core` を触ったときは回帰テストと併せて回すこと。
  golden が落ちる＝C# の出力が変わった、の意味。意図した変更なら
  `python scripts/golden/golden_lib.py --force` で再生成する（`--force` 無しだと、
  どのケースがどう変わるかを列挙して止まる）。塗る範囲の選び方ごとに期待値があり、旧い選択の側
  （`golden_hashes_old.json`・`expected_old/`）は `--selection classic` を足して作り直す。golden はハーネスを呼ぶときに
  選び方をいつも名指しするので、シェルの `IROCA_MATERIAL_SELECTION` は効かない。
- **色の表あり・なしのパリティ**（2026-10-24〜）: `PixelProcessor` は元画素の色の種類の表があると、色だけで決まる
  計算（照合・帯成長の候補判定・無彩の領域 L・再着色アンカー・再着色）を色ごとに 1 回だけ行い、表が作れない画像
  （色の種類が画素数の 1/4 を超える写真調など）では画素ごとに計算する。同じ式の 2 通りの実装なので、片方だけ
  直すと色の多いテクスチャでだけ出力が変わる。`scripts/golden/test_palette_parity.py` が golden の全ケースと
  帯成長の合成 2 ケースを、通常の実行とハーネスの `IROCA_NO_PALETTE=1`（表を作らない）で回してビット単位で比べる。
  色ごとの経路を足したら、そこを踏むケースがあるか（片側だけ変えて落ちるか）を確かめること。
- **改善サイクルの採否判断では `IROCA_GATE_FULL=1` を必ず立てる**（品質ゲートの既定は 4 被写体 × 5 色 + 三角の 21 件・ワンショットの既定は p50 だけで、
  残りを測らずに「全パス」と誤認するため。2026-11-20 に 1 つにまとめた。上の「標準の実行コマンド」）。
- **製品の挙動を測るゲートは、ゾーンを `fixtures._zone_to_harness` で全項目書く**（2026-11-10〜）。zones JSON の既定
  （`ZonesJsonDefaults`）には製品の新しいゾーンと意図的に違う値がある（`highlightRecovery` は JSON が false・UI が true、
  変更先の色は JSON が黒・UI が白）。項目を省いた dict は製品と違う設定を測る（C# の品質ゲートはこれでハイライト系の段を
  通さずに測っていた）。JSON の既定のままで測る理由のあるテストは、dev_safe の `zones_json_default_reliance.json` に
  理由つきで載せる。`test_zones_schema_parity` が、載っていない部分的なゾーンの dict を落とし、減ったら一覧も減らさせる。
- **シード・部位マスク・合成の自動調整**（2026-08-21〜。2026-11-21 に入口を窓の状態へ替えた。入口は台帳の entry）:
  アトラスの被写体へ「スポイト → 自動調整」した初回のプレビューは、同じ色の別の部品まで塗った状態を見せることがある
  （通常のクリックはシードを置かない）。利用者は次の 1 手（シード・マスク・AI 提案）で直すのが実際の流れで、それを見るのが
  `test_atlas_journey`（初回 → シード 1 手の遷移）・`test_autotune_seeded`（Shift+クリック相当。precision ≥ 0.98）・
  `test_autotune_masked`（理想の部位マスクを与えた上限性能 `oracle_masked`）。合成のテクスチャでクリック位置を振るのは
  `test_synth_gen2`。opt-out・範囲を変える環境変数（`VACC_JOURNEY` など）はそれぞれのテストの冒頭に書いてある。
- **プロキシ段（操作中の表示）とフル確定段の表示一致ゲートは既定 ON**（2026-08-23〜）:
  ユーザーが操作中に見るのは長辺 ProxyMaxSize(512) の縮小処理表示で、確定表示とは設計上
  一致しない。`test_proxy_parity` が Harness `--stage proxy` / `--stage full-display`
  （PreviewPipeline の段階的リファイン両段を同じ丸め `PixelProcessor.ComputeFitSize` で
  再現し、表示解像度で出力）の乖離（選択 IoU・色差）を degradation-only で凍結する。ゾーンは 2026-11-21 から
  状態 (b) の調整後のゾーン（シードのケースは (b) の後に `--script` の seed の手で置いたもの）で、下原点で塗る。
  opt-out は `VACC_PROXY_PARITY=0`、再凍結は `python dev_safe/measure_proxy_parity.py
  --baseline`（乖離を意図して受け入れる変更のときのみ。理由をコミットに残す）。
- **縁の混色の契約**（2026-10-03〜）: 選択の境目の画素（素材と隣の混色）は、混色帯モード（境界クリーンアップ
  ON・エッジぼかし 0・有彩サンプルのゾーン。`PixelProcessor.AnalyzeMixtureBand`）が p' = p + α·(F'−F) で塗り、
  このモードでは穴埋め・境界回復（緩和マッチ）を行わない。`test_edge_mixture` が正解つきの合成シーン
  （`dev_safe/Tests/regression/edge_scenes.py`: 層をスーパーサンプル合成して縮小し、正解 = 入力 + α·(M'−F)。
  M' は素材だけの参照帯をパイプライン自身が塗った色 = 再着色の設計には依らず、縁の扱いだけを測る）を、ワンショット
  （証拠つき自動調整）の設定・tolerance を上げた設定・0.81 で実 C# に通し、縁の平均誤差の上限・素材の外を変えない
  （輪が出ない）・内側の取りこぼし無しを契約にする。別の DLL と並べるときは
  `python dev_safe/scripts/edge_bench.py --dll <dll> --ref-dll <基準 dll> --hi-tol --tol 0.81`。
- **連続適用セッションの状態持ち越し契約**（2026-08-23〜）: `test_session_state` が
  Harness `--session`（SelectionCache をステップ間で持ち越し、ゾーンは name で同定）で
  マスク塗り→設定変更→ゾーン追加の往復を再現し、各ステップ出力が新規単発実行と
  byte 一致することを検証する（誤ヒット＝「前回の選択が残る」の機械検出）。
- **AI 提案の E2E 品質ゲート**（2026-08-23〜）: `test_sam_e2e` が凍結ロジット + ONNX 推論
  (onnxruntime) + 実 C# 純計算層で「クリック→提案マスク」の IoU / precision を
  degradation-only で凍結する（`measure_sam_e2e.one_case` = 製品と同順・ズームイン再推論込み）。
  既定は granularity auto × クリック p50、採否判断時は `IROCA_GATE_FULL=1`（系統名 SAM_E2E）で
  p25/p95 も回す。ONNX モデル / 凍結ロジット不在は skip。再凍結は
  `python dev_safe/scripts/measure_sam_e2e.py --grans auto`。
- **ワンショット（状態 (b)）のテスト**（`test_autotune_evidence`。2026-08-25〜、2026-11-21 に入口を `--oneshot` へ替えた）:
  `ZoneAutoTuner.AnalyzeWithEvidence` は AI 提案のセグメントを「その場の正解データ」にして、従来導出の当て推量だった
  3 点（地色の正規化母集団・未被覆トーンの補完・ハイライト補助の発火）を補う経路。
  - `test_oneshot_floor`: 1 つの基準の cases（面の内側のクリック）を床に、退行だけを見る（物差し）。既定は p50 の 33 件、
    `IROCA_GATE_FULL=1` で p25・p95 も。
  - 名前つきの床（金の残存島・明部のクリック・暗いスカートの適合率・目の反射・汚染セグメント・白の色付き陰・
    許容の上限・別部品の彩度上限と色相幅 など）: 採用したときの勝ち筋を、名前つきの位置（`pinned_clicks.json` の `edge-pXX`）で
    出力だけから確かめる。2026-11-21 に内部の診断の文字列・導出値・従来とのビット一致を見る assert を外した。
  - 到達目標（xfail strict=False）: `test_oneshot_satisfaction_target`（「満足」= prec ≥ 0.98 ∧ rec ≥ 0.95 ∧ 残存島 ≤ 0.5%。
    到達すると XPASS で浮かぶので `generalization_report.py freeze` で進める）、`test_click_position_spread_target`
    （同じ面の 6 か所の幅）、`test_flip_invariance_target`（上下反転で結果が変わらない）。
  - 「証拠つきが従来の自動調整を下回らない」（`test_evidence_never_worse_than_baseline`）は 2026-11-21 に消した
    （比べる相手の従来は窓では通らない経路で、正解ではない。行き先は台帳の `retired`）。
  - 成分単位のゲート（別部品の彩度上限・色相幅）そのものは合成テクスチャの `test_part_sat_ceiling` / `test_part_hue_band`、
    「スポイト位置を含む連結成分はゲートで落とさない」は `test_envelope_gate_anchor`（zones JSON の `sampleUV`）が見る。
  - プリセットとの差（2026-11-21 まで `test_oneshot_vs_preset`）は、色の物差し `color_report.py` の参考の項目 preset へ移した
    （合否に入れない。作者が手で合わせたプリセットを実 C# に通した出力と、p50 のワンショットの出力の、変化した範囲の
    OkLab 色差と変化した画素の集合の IoU）。PSD 由来の再着色 GT（gt_*.png）はベタ塗りに近く（元との明度相関 0.2）理想には使わない。
  - 導出結果 → ゾーンの適用写像は `ZoneAutoTuner.TuneResult.ApplyTo` が単一の正
    （UI とハーネスの二重実装を解消）。製品の側でそれを呼ぶのは自動調整の流れ（`AutoTuneService` と、それが回す Core の
    `AutoTuneFlow`）だけ。`scripts/source_checks/test_autotune_apply_single_source` が
    C# ソースから「流れとハーネスが ApplyTo だけを使う（ウィンドウと自動化は直接代入しない）」「TuneResult の全フィールドを
    写す」を検査する。
  - 同じ考えで、再着色の全体設定（edgeFeather〜decontaminationRadius）は `RecolorSettings` が単一の正
    （2026-09-24〜）。`PixelProcessor.ProcessPixelsArray` の入口はこれを受け取る 1 つだけで、プレビュー 2 段・
    詳細・単体/一括エクスポート・Automation・ハーネスの全呼び出し元が同じ型を渡す（以前は各所で 8 個の値を
    位置引数に並べ直していた）。セッション・プリセット・zones JSON とのフィールド対応と既定値の参照は
    `scripts/source_checks/test_recolor_settings.py` が検査する。同じテストが、全体設定のそれぞれが選択キャッシュの
    鍵（`BuildSelectionKey`）に入っているか「選択に効かない」と分類されているかも見る（ゾーン側は
    `scripts/golden/test_selection_key_audit.py`）。
  - **画で見る**: 視覚レビューのパネル（状態 (b) の 2 段目に AI 証拠・GT 採点・等倍）で目視する。2026-09-03〜11-21 は
    `build_oneshot_review.py`・`build_oneshot_review_html.py` が別の HTML を組んでいたが、消した基準と固定のクリックを
    前提にしていたので消した。
- **プレビュー座標変換（スポイト/シード/ペイント/AI クリックの v 反転）**（2026-08-23〜）:
  変換は `Code/Core/Preview/PreviewCoords.cs` が単一の正（UI でインライン再実装しない）。
  `test_preview_coords` が Harness `--previewcoords` で実 C# を駆動し、独立リファレンスと
  v 反転の向き（上端クリック→画素行 h-1）を固定する。UI 実行テストを持たない方針の中で、
  「クリックと違う画素を拾う」だけは機械検出できるようにするための切り出し。
- **現場の失敗→回帰ケースの取り込み口**（2026-08-23〜）: Unity メニュー
  `Tools/いろか/再現データを書き出す...`（`Code/Debug/ReproDump.cs`。Debug 衛星 asmdef =
  配布物には含まれない開発者専用機能。書き出しにテクスチャ原本が入るため）が現在のセッション
  （テクスチャ・有効ゾーン・マスク・設定・extraSamples）を 1 フォルダに書き出す。
  それを `dev_safe/Tests/repro_cases/<名前>/` に置くと `test_repro_cases` が実 C# で
  再現実行する（expected 未凍結の間は「調査中」skip、凍結後は byte 一致の恒久回帰）。
  ワークフローの正は `dev_safe/Tests/repro_cases/README.md`。
  - **ワンショットの再現**（2026-09-02〜）: zones.json は自動調整「後」の値なので、それだけでは
    導出そのものを再現できなかった。ReproDump が自動調整の入力（正規化前のサンプル色・変更先色・
    証拠マスク `zone{i}_evidence.png`・除外マスク使用の有無・手で触っていないか）も meta.json に
    書き、`test_repro_case_autotune` が `--autotune` + `evidenceMask` で導出し直して
    「再導出値 = 書き出し値」（製品 UI ⇔ ハーネスのワンショット同一性）と `expected_autotune.png`
    の byte 一致を検査する。見本は `make_sample_repro_case.py --oneshot`。
- **UV チャート地図（メッシュのパーツ操作）**（2026-09-30〜）: `Code/Core/Uv/UvChartMap.cs` は
  テクスチャを使うメッシュの UV からチャート（UV の辺を共有する三角形のまとまり）を求め、
  島の外のにじみ代を L1 最近傍のチャートへ割り当てる。再着色の経路からは呼ばれず、右クリックの
  「パーツ」操作が除外・含めるマスクを作るのにだけ使う。`test_uv_chart_map` が Harness `--uvcharts`
  （UV ダンプ + テクスチャのキー + 寸法。入力画像は不要）で、チャートの分け方・行 0 = 下端の向き・
  にじみ代の割り当てが総当たりの L1 最近傍と一致すること・アトラス被写体の実メッシュで GT がほぼ全部持ち主を
  得ること、クリックしたメッシュの外を除外すると pants / boots が分かれることを検査する。
  UV ダンプは `dev_safe/texture_sample/uv_dumps/`（作り方は `dev_safe/scripts/unity_uv_dump/`）。
  メッシュを探す側（`Code/Infra/MeshUvLocator.cs`）と、プレビューに重ねる島の輪郭は
  Unity 依存なので EditMode テスト（下記）で見る。
- **Scene でクリックした場所の表示**（2026-10-04〜）: 光線と三角形の当たり判定・UV の補間・
  Tiling の畳み込み・カリング（`Code/Infra/MeshRaycast.cs`）は Unity 不要なので `scripts/unit-run` が見る。
  シーンの Renderer を集めて当てる側（`Code/Infra/SceneMeshPicker.cs`。スキンメッシュはポーズ込みの形、
  NDMF のプレビュー用の複製は除く）とプレビューに重ねる島の組み立ては EditMode の `SceneMeshPickerTests`。
  再着色の経路には入らないので、ハーネス・視覚レビューの対象外。
- **保存形式を経由した再着色（非破壊ビルドの入口）**（2026-10-01〜）: 非破壊ビルド（NDMF）は
  編集画面を通さず、保存済みの編集状態（`IrocaSessionState`。マスクは RLE の `MaskState`）から
  `Code/Core/Pipeline/SessionRecolor.Apply` で再着色する。マスクは `MaskStateCodec.ToSnapshot` で作り直す
  （編集画面の `MaskSnapshot.FromBuffers` と同じ組み立て規則）。`test_session_recolor_parity` が
  Harness `--viastate`（入力を保存形式へ詰め直して `SessionRecolor.Apply` に流す）と通常実行の
  byte 一致を、合成 4 種・低解像度マスク・実テクスチャで検査する。全 false マスクの省略や RLE の往復で
  出力が変わると「エディタで見た色とアップロードした色が違う」になるため。
- Harness は未知の引数を拒否する（exit 2）。過去 `--matchDistance` がパーサ無しのまま
  渡され続けた「死にノブ」事故の再発防止。フラグを増やすときは Harness.Main の検証
  switch にも足すこと。

## Unity 実機の EditMode テスト（2026-09-24〜）

ハーネスも golden も Unity を起動しないので、AssetDatabase を使う保存・復元や PNG の読み書き、
Mono 上の出力は検証できない。`scripts/editor-tests/`（`Iroca.EditorTests` アセンブリ）がそこを受け持つ。

| テスト | 検査すること |
|---|---|
| `PersistenceTests` | セッション・マスク・プリセットの往復、読めないファイルを空保存で消さない（.bak 退避）、GUID 未解決ファイルの .orphan 退避・復元・期限切れ削除、プリセット半径の丸め |
| `ExportPipelineTests` | 原本を import 設定（maxTextureSize）に左右されず読む、TGA は取り込み済みで代替・Read/Write 無しは不可、PNG 往復、import 設定の引き継ぎ、上書きで GUID を保つ |
| `WorkingResolutionTests` | 編集の作業解像度（`WorkingResolution`）: 辺が 8192 以下なら元ファイルのまま、超えるときだけ取り込み後の寸法へ縮める（取り込みで大きくなるときは引き伸ばさない）。拡大表示に映す寸法は取り込み後の寸法。書き出しは常に元の解像度。テクスチャの生データから帯ごとに縮める経路が Color32[] の経路と同じ画素になる（RGBA32・ARGB32・BGRA32・RGB24） |
| `SampleUvUndoTests` | スポイト位置が Undo/Redo・ゾーン削除の Undo で色と対で戻る、プリセットには載らずセッションには残る |
| `WindowRestoreTests` | ウィンドウが状態を失わない・古い状態に戻らない: プレビュー・オーバーレイの一時テクスチャがシーンを開いても破棄されない、Unity が落ちた後の起動ではレイアウトに残った古い編集内容でなく自動保存を読む（ドメインリロードではメモリ上の内容を使う） |
| `UndoRestoreSignalTests` | 「関係ない Undo では作り直さない」判定の前提: ウィンドウ自身の Undo/Redo では `undoRedoPerformed` より前に `OnAfterDeserialize` が来て、別のオブジェクトの Undo/Redo では来ない |
| `PreviewDownsampleTests` | 拡大表示のクロップをフル解像度の配列から直接縮小する `BoxDownsampleRegion` が、切り出してから `BoxDownsample` したのとビット単位で同じ。範囲外の指定は拒否する |
| `UvChartMapPaddingTests` | メッシュ右クリックの UV チャート地図で、半径の外を落とした持ち主だけを持つ `AssignPaddingBaked` が、`AssignPadding` してから同じ半径で引いたのとどの画素・マスクも同じ（ランダムな三角形） |
| `MeshUvLocatorTests` | テクスチャを使うメッシュの探索（シーン → 同じ素材フォルダの Prefab、書き出し名 `_recolored` の追跡、手動指定、Read/Write 無効のメッシュで落ちない） |
| `MeshPartCacheTests` | メッシュの探索結果を捨てて探し直す条件（`MeshPartController.IsStale`）: 使っていた Renderer が消えた・自動の結果でシーンが替わった。手動の指定は残っている限りそのまま |
| `MeshIslandOutlineTests` | プレビューに重ねる UV の島の輪郭（内側の対角線を描かない、UV を重ねた左右対称のパーツでも輪郭が残る、Tiling / Offset） |
| `SceneMeshPickerTests` | Scene でクリックした場所: 手前の Renderer・三角形・UV、マテリアルのカリングどおりの面、非表示・無効・保存されない複製に当たらない、スキンメッシュはボーンを動かした直後でも描かれている形に当たる、プレビューに重ねる島はクリックした島だけ・Tiling を繰り返しで畳む |
| `RuntimeParityTests` | 上記「既知の限界」の Mono とハーネスの一致 |
| `NonDestructiveTests` | 非破壊の色替え: レシピ（JSON）を往復しても編集状態の直接適用と画素が一致、取り込み設定（最大サイズ・圧縮形式・ミップ・sRGB）にそろう、キャッシュの再利用、マテリアル差し替えの規則（範囲内で元テクスチャを使うものだけ・複製の共有（同じレシピを別々のオブジェクトに登録しても 1 つ）・範囲外と元アセットは無傷・入れ子は深い方が勝つ・失敗してもコンポーネントを消す・1 つのコンポーネントの複数レシピ・同じテクスチャは先が勝つ・アニメーションで切り替わるマテリアルも範囲内なら同じ複製で差し替え、アニメーションでだけ使うテクスチャは「使っていない」と報告しない・2 段（Transforming と最適化段）に分けたとき間に入った元のマテリアルも同じ複製とテクスチャ 1 枚で差し替え、設定の問題は 1 回だけ・「使っていない」は最後の段で判断）。原本のファイルを開けないときは例外で抜けず「元テクスチャを読めない」と報告する。レシピは作った時点でファイルに書かれている（プロジェクト全体の保存に頼らない） |
| `RecipeRegistrationTests` | 登録でコンポーネントが増えない: 同じオブジェクトへの登録は 1 つの `IrocaRecolor` にレシピを足す、同じテクスチャは置き換え（確認画面用の `Describe` も）、旧版の重複コンポーネントは付いていた順・同じテクスチャは先のものだけ残して 1 つにまとめ 1 回の Undo で戻る、旧保存形式（単一の `recipe`）は一覧の先頭へ移る |
| `NdmfProcessAvatarTests` | NDMF を通した結合（`AvatarProcessor.ProcessAvatar` でプラグインが走り、元のマテリアル・テクスチャのファイルを変えずに差し替わる。Animator のトグルで切り替わるマテリアルも範囲内だけ差し替わり、元のアニメーションは変わらない）。NDMF があるホストでだけコンパイルされる。アニメーターの拡張（AnimatorServicesContext）は要るときだけ開き、自分で開いたものだけを閉じる（前のパスから開いているものは閉じない） |
| `NdmfSupportTests` | NDMF が使えないときの扱い。asmdef の版の範囲（`[1.8.0,2.0.0-0)`。2.0 のベータ版も外す）を Unity がそのとおりに読み、入っている NDMF・VRChat SDK の版から付くはずの define が各 asmdef に付いている。NDMF が入っていない・古い・新しすぎるときは、元テクスチャのあるレシピを持つ「Iroca Recolor」があれば VRChat へのアップロードを止め、3 通りで違う直し方を案内する（空のレシピだけ・再生・NDMF が使えるときは止めない）。VRChat SDK があれば「Iroca Recolor」は NDMF と関係なく `IEditorOnly` で、アップロードの確認（`NdmfUploadGuard`）は NDMF などの前処理より先に走り、NDMF が使えるときは素通しする |
| `LivePreviewTests` | シーンでのプレビューのうち NDMF 非依存の部分: どこに何を映すかの規則（登録前はそのテクスチャを使う全 Renderer にライブ、登録後は範囲内だけ・結び付いたレシピならライブ・それ以外はレシピ、入れ子は深い方）、受け渡し口（編集対象の変化を 1 回だけ知らせる、取り込み済みの寸法の RenderTexture を共有して貸す、編集していないテクスチャの結果は書かない、縮小版も同じ RenderTexture に書く）。画素の読み戻しは `-nographics` では効かないので、GPU があるときだけ見る |
| `RecipePreviewTexturesTests` | 登録済みレシピの出来上がり（ビルドと同じテクスチャ）を同じ中身なら共有し（作りかけも共有）、編集で別物になり、最後の借り手が返したら捨てる。初回は作りかけで返し（色替えの計算でエディタを止めない）、キャッシュがあればその場で貸す。作っている間に返されたら出来上がりは捨てる。壊れたレシピは貸さない。原本のファイルを開けなくても作りかけを終わらせ（貸すものは無し）、開けるようになったら作り直す |
| `NdmfPreviewFilterTests` | `IrocaPreviewFilter` を NDMF の API どおりに呼ぶ: 対象の選び方、プロキシだけの差し替え（元の Renderer・マテリアルは無傷）、毎フレームの差し替え直し（NDMF は描画のたびに描画用プロキシを元のマテリアルへ戻す）、後片付け、編集対象の変化で無効化、初めて映すレシピは出来上がるまでノードを完了させずプロキシにも触らない（ライブは待たせない）。NDMF があるホストでだけコンパイルされる。待っている間に借りたマテリアルが消えてもノードを完了させる（NDMF は全部のノードがそろうまで表示を切り替えないので、終わらないとシーンのプレビュー全体が止まる） |
| `MaskSuggestInferenceTests` | AI マスク提案の実推論（パッケージの読み込み・モデルの変換とロード・推論）が Unity 2022.3（Sentis）と Unity 6（Inference Engine）で通る。灰地の赤い円の中心をクリックし、円と提案マスクの IoU を測る（推論のワーカーを手放した後も作り直して同じように取れる）。モデルの変換で Assets に残った一時フォルダは、いろかのものだけを片付ける。パッケージ未導入・モデル未配置なら Ignore |
| `PerfBenchTests` | Unity の Mono での再着色の速さ（`Perf` カテゴリ。品質は見ない）。`Run-EditorTests.ps1 -PerfCases <json>` のときだけ回り、ふだんは Ignore |
| `MemoryBenchTests` | プレビュー相当の処理や、製品の経路の場面（ケースの `scenario`: `maskPaint`・`recipeBuild`・`autoTune`・`mcpRecolor`・`aiSuggest`）を繰り返したときの Mono ヒープとプロセスのメモリと、最後にプール・キャッシュを手放して OS へ返るか（`Memory` カテゴリ）。`-MemCases <json>` のときだけ回る（1 回の起動に 1 ケース）。`aiSuggest` は Sentis とモデルのあるホストで `-Graphics` をつけて回す。`recipeBuild` のケースに `"windowOpen": true` を書くと、同じテクスチャをいろかのウィンドウで編集している最中にビルドする（開いた時点・ビルドの間の最大・ウィンドウを開いたまま待った後を記録）。基準と結果は dev_safe の `Tests/Baselines/`（ケースは `scripts/make_bench_cases.py`） |
| `HiResSmokeTests` | 8K・16K のテクスチャを製品の経路（取り込み〜色替え〜PNG の書き出しと読み戻し・NDMF の差し替えテクスチャなど）に 1 回ずつ通し、各段の時間とメモリを記録する（`HiRes` カテゴリ。品質は見ない）。`-HiResCases <json>` のときだけ回る（GPU の段は `-Graphics`。16K は 20GB 前後使う） |
| `WindowUndoTests`・`MaskHistoryTests` | Undo/Redo で戻るのが編集内容だけなこと（ズーム・開閉は戻らない）、いま直しているゾーンを指し続けること、文書にマスクの文字列が入らないこと、マスクの履歴（版へ戻す・層の共有・やり直しの分と上限で手放す・退避の往復・壊れたファイルは読まない） |
| `UndoReloadScenario`（テストではなく台本） | 再読み込み・Play をまたいだ編集と Undo。Unity 2022.3 はスクリプトのオブジェクトの Undo を再読み込みで捨て、Unity 6 は残す。テストランナーの中と batchmode の 2022.3 では履歴が全部空になるので、ランナーなし・画面あり（最小化）の台本にした。`-UndoReload` で回す。**Undo や保存の形を変えたら 2022.3 と Unity 6 の両方のホストで回す**（2 分ほど。Unity 6 は `--host Iroca_U6`。どちらもテスト用 PC で回る） |
| `Sdk/SdkBuildScenario`（テストではなく台本。合成アバターは `SdkBuildFixture`） | VRChat SDK のビルド経路（SDK の検証・ビルド前コールバック・NDMF・アセットバンドル化・テクスチャ圧縮）を通して、いろかの色替えがバンドルに入ること。`-SdkBuild`: `IVRCSdkAvatarBuilderApi.Build` でバンドルを作って読み戻し、色替え結果が圧縮の誤差の範囲で入っている・いろかのコンポーネントが残っていない・元のアセットとシーンが変わっていないを見る（アップロードしない）。`-SdkUpload`: Private でアップロードしてサーバー側を確かめる（**2026-11-10 の時点で、アップロードそのものは一度も実行していない**。ログインが無いときに skip で止まるところまでを確かめた。当面は `-SdkBuild` だけを使う。blueprint ID は公開リポの外の `dev_safe\Tests\sdk_upload\state.json` に覚えて使い回す）。SDK のパネルが要るので UndoReload と同じくランナーなし・画面ありの台本。ログインしていない・権利の同意（SDK は Unity を起動するたびに人の OK を求める。偽装しない）が無いときは失敗でなく skip（終了コード 90）。全体の制限時間を超えたら Unity を止める。ホストに VRChat SDK 3.9 以上が要る（無いホストでは asmdef の `IROCA_VRCSDK_PRESENT` でコンパイルされない）。**Quest 向け（2026-11-27〜）**: `-SdkBuild -BuildTarget Android` で Unity を Android で開き、合成アバターのマテリアルをモバイルのシェーダー（VRChat/Mobile/Toon Lit）にして同じことを確かめ、加えてバンドルのテクスチャが Android 向けの圧縮（ASTC・ETC）になっていることを見る。どの対象でも、バンドルのテクスチャが元のテクスチャをその対象で取り込んだ形式と同じことを見る。指定が無ければ StandaloneWindows64 で開く（前に Android で回したホストを黙って Android のまま測らない）。Unity がその対象で開けなかったら失敗、その版の Unity に Android Build Support が無ければ skip。**手元の実アバターでも回せる**: `-SdkAvatarPrefab <ホストの中の prefab>` `-SdkAvatarMaterial <マテリアル名>` `-SdkAvatarPickUv "u,v"` で、合成アバターの代わりにその prefab を置き、そのマテリアルのテクスチャの、クリックした位置の色を緑へ替えるレシピを付けてビルドする。比べる 2 点は色替えの前後の画素から選ぶ（平らで大きく変わる所・平らで変わらない所）。被写体の名前は公開リポに書かないので、使う prefab と位置は dev_safe の `docs/unity6_tool_coexistence_2026-11-27/README.md` に書いてある（Quest 版のアバター） |

```powershell
.\scripts\Link-HostPackage.ps1 -HostProject <ホスト> -WithEditorTests   # 1 回だけ
.\scripts\Run-EditorTests.ps1                                          # ホストを Editor で開いていないこと
```

テストは配布物（`Code/`）の外にあり、`Link-HostPackage.ps1 -WithEditorTests` がホストの
`Assets/IrocaEditorTests` へジャンクションで繋ぐ（ホスト側は .gitignore 済み）。CI では走らない
（Unity のライセンスが要る）。所要は取り込み済みのホストで 1 分弱。`Run-EditorTests.ps1` は Unity を
BelowNormal 優先度で起動する（ゲーム中でも邪魔しないように）。
UI の操作そのもの（OnGUI・ダイアログ）はここでも検証しない。

## skip と fail の区別（fixtures.require_harness）

- dotnet が無い・Unity DLL が無い＝**環境不備 → skip**。
- `Code/Core` のコンパイルエラー＝**製品退行 → fail**。
- skip が出た実行は「全パス」ではない。`-ra` で skip 理由を確認すること。

## 視覚レビュー（出荷ゲート）

```
python tools/visual_review.py snapshot              # 変更前の出力を保存（既定で HEAD のコードをビルドして撮る）
python tools/visual_review.py compare               # 作業ツリーのコードで 3 列比較パネル生成（--index ならステージした中身）
（compare が一覧に出した、変化したケースのパネル PNG を Read で 1 枚ずつ目視確認）
python tools/visual_review.py approve --note "確認した範囲と根拠"   # 承認（測った中身に結び付く）
python tools/visual_review.py check --index         # （任意）今ステージした中身をコミットしたらフックを通るか
```

`--engine csharp` は書いても書かなくてもよい（csharp だけ）。自動調整の後のパネルとクリック直後/追加操作後は、いつも同じ
`compare` の 1 回で測り、2 つの承認は同じ比較の実行（`run_id`）と同じ中身（`state`）を指す
（ワークフローだけを回す口 `workflow_review.py compare / approve` は 2026-11-10 に外した。DLL が同じならキャッシュに
当たるので、両方を回し直しても速い）。

**パネルは窓で行き着く状態だけを塗る**（2026-11-21〜。入口はどれも `dev_safe/scripts/oneshot.py`）。それまでの固定設定の
パネル 174 枚（許容 0.20・明度の保持 0.85・境界のぼかし 0.30・台帳のサンプル色）は、窓で行き着かない状態なので 2026-11-21 に置き換えた。
今は 239 枚:

| 置き場 | 状態 | 名前 | 枚数 |
|---|---|---|---|
| `dev_safe/Tests/visual_review/compare/` | (b) 自動調整の後（p50 のクリック → AI の証拠つき自動調整 → 漏れの確かめ → 塗る）× 塗り先 5 色（fixtures の色） | `autotune__<被写体>__<色>` | 165 |
| 同上 | (b) に除外マスク（GT の左半分）を与えた変種。守った画素が 1 つも変わらないかを機械で数える（マスク契約） | `…+masked`（被写体は `subjects.json` の `masked_review_cases`） | 4 |
| 同上 | 実機から書き出した再現データ `dev_safe/Tests/repro_cases`（組み立ては `test_repro_cases.py` と同じ） | `repro__<名前>__…` | 4 |
| `dev_safe/Tests/workflow_review/compare/` | (a) クリックした直後（自動調整なし。AI が使えないとき・設定オフのとき）。塗り先 1 色 | `click/<被写体>/p50` | 33 |
| 同上 | (d) (b) の後に塗り残しの所を右クリック「ここも塗る」（`measure_evidence_autotune.run_assisted`。塗り残しが無ければ右クリックしない。含めるかは製品の右クリックの手が決める。パネルは右クリックの点を水色の菱形で示す） | `assisted_include/<被写体>/p50` | 33 |

- どのパネルも元画像（クリックの印）・変更前・変更後を並べ、状態 (b) と右クリックの後は AI の証拠・GT の採点・等倍の切り出しを
  分けて表示する。**パネルの下の行に、塗った状態（クリックの位置・自動調整の有無・導いた許容範囲・塗り先・除外）を書く。**
- 状態 (b) の塗り先の 1 色目と (d) は、1 つの基準 `generalization_reference.json` の cases の p50・assisted と、pytest の床と
  同じ節・同じ余裕（`SELECTION_SLACK`）で突き合わせる（`tools/workflow_review.py` の `review_baselines`）。退行があると承認できない。
- **変化の有無は機械の比較で決め、目は中身の良し悪しを見る。** 縮小したパネルは同じ絵を「違う」と読み違えることがある
  （2026-11-21 にパネルを全部読んだとき、まとめ役と読む役の両方で起きた）。
- **塗りの足りない点**（2026-12-29〜。`dev_safe/Tests/regression/underpainted_dots.py`）: 濃淡の途中（ツヤ・ぼかしの縁）で、両隣より
  塗りが足りず、元の色が残って見える画素。全部のパネルで変更前後の数を数え、点のある物には、いちばん密な所（増えたならそこ）を
  8 倍に拡大した段を付ける。数は `change_summary.json` の `dots`（全ケース）と `review.json` の各ケースの `dots`。compare は、増えた
  ケースを一覧の先頭に出し、変化 0 のケースも含めた多い順の上位を表示する。
  ユーザーが窓を拡大して見つけるまで、2 日間気付かなかった。縮めたパネルにも等倍の切り出しにも 1 画素の点は写らず、前から
  ある点は「変化 0」に埋もれ、`test_unpainted_dots` は 1 階調も変わらない画素だけを、`phantom_edges` は同じ色の隣だけを見ていた。
  合成の契約は `test_highlight_rim_dots.py`、被写体ごとの退行の床は `test_phantom_edges*`（基準は同じ JSON の `dots`）。
- 状態 (b) の計算は被写体ごとに子のプロセスへ配って結果キャッシュに置き、描くときはキャッシュから被写体ごとに読む。
  試験用に `IROCA_REVIEW_PERTURB=<case_id>,…` を立てると、そのケースの塗り先をずらして変化の検知を確かめられる（承認はできない）。
- 実行キャッシュの鍵には、共通の除外の配列だけでなく、ゾーン別の `includeMask` / `excludeMask` / `evidenceMask` の raw の
  ヘッダと中身も入る。同じファイル名・mtime・サイズでマスクを更新しても測り直し、欠けたときに古い出力で代用しない。
- このゲートも net8 のハーネスの評価で、Unity Editor の操作の E2E を代わりにはしない。

**承認は時刻ではなく「測った中身」に結び付く**（2026-11-10、点検 B-1・B-4・B-7①・D-4。`tools/review_state.py`）。
- 測るものを決めるファイル（`state`）は 3 つ: コード（ハーネスがコンパイルする製品ソースと `scripts/headless-run` の追跡
  ファイル）、本体の測定器（`tools/visual_review.py` / `workflow_review.py` / `workflow_contract.py` / `harness_build.py` /
  `harness_scope.py` / `review_state.py`）、dev_safe の測定器と基準（`review_state.py` の `DEV_SAFE_FILES`: `oneshot.py`・
  `measure_evidence_autotune.py`・`measure_click_position.py`・fixtures・1 つの基準とそれを読む `generalization_report.py`・
  `pinned_clicks.json`・`subjects.json`・GT 許容の規則と上書き ほか）。
  中身は git の blob の id（`git hash-object` で autocrlf の変換をかけて数える。作業ツリーは CRLF、index は LF なので、
  バイト列のハッシュでは index と比べられない）。
- `compare` は測り始めに、ビルドした DLL の来歴（どのソースから作ったか）と今の中身が一致することを確かめ、
  終わりにもう一度中身を取って、食い違えば（測っている途中の編集）やり直させる。`approve` も、比較の後に中身が
  変わっていれば断る。`review.json` に `run_id`・`state_source`（worktree / index）・`state`・変更前の来歴（`snapshot`）を残す。
- `compare --index` は、ステージした中身のコード（`git checkout-index` で書き出す。測定器と dev_safe は作業ツリーのまま）を
  ビルドして測る。共有の作業ツリーに他のセッションの未コミットの Core の変更があるとき、それを入れずに自分の変更だけを
  測れる。中身が作業ツリーと同じなら作業ツリーでビルドするので速い。違えば書き出したソースのビルドで、改行の違いで DLL が
  変わり、全部のパネルがコールドになる。
- `snapshot` は既定で **HEAD のコード**をビルドして撮る（点検 B-4。`--worktree` で作業ツリーから、`--rev <rev>` でそのコミットから）。
  「変更前」がいつも HEAD になり、他人の未コミットも入らない。`snapshot_before/meta.json`（と `workflow_review/snapshot/meta.json`）に
  何から撮ったか（`state`・HEAD・作業ツリーのコードが撮ったコードと違うか）を残す。測定器（Python）は作業ツリーのまま動くので、
  **測定器や dev_safe の基準を変えるときは、変える前に snapshot を撮る**（変えた後に撮ると、変更前と同じ中身を測ることになる）。
- `approve` は、変更前と同じ中身を測った比較（変化 0 が何も示さない）を断る。測った中身がコミット済みの中身（本体と dev_safe の
  HEAD）と同じなら、HEAD を確かめただけなので通す。来歴の無い古い snapshot は、コードが HEAD と同じ比較だけ通す。
  snapshot が無ければ全パネルが「変更前なし」で目視に回るので通す。
- 変更前の PNG のフォルダには `outputs.json`（PNG ごとの、出力の SHA-256 と PNG の大きさ・時刻・SHA-256）がある（2026-12-24〜）。
  snapshot は同じ出力の PNG を書き直さず、compare は今の出力と同じなら変更前を復号せずに「変化 0」とする。PNG が記録と
  違う・記録が無い・壊れているときは、今までどおり書く・読む。

- 承認は `dev_safe/Tests/visual_review/approved.json` に記録される。`--note` には
  **実際に見た範囲と、それで十分と判断した根拠**を書く（必須。無いか空だと ValueError で止まり、承認されない）。
  部分の実行・回帰・古いコード／測定器／基準／入力資産・欠けたパネルや変わった画像があると承認できない。compare をやり直すと
  前の承認は無効になる。
- `compare` は変更前（snapshot）との差を数え、`dev_safe/Tests/visual_review/change_summary.json` に書く（`visual_review/compare` の
  パネルの分。`workflow_review` の分は下の `review.json`）。
  ケースごとに `changed`（変更前と RGBA のどれかが違う画素数。2026-11-10 までは RGB だけで、α だけの変化は
  「ビット一致」になっていた）・`alpha_changed`（そのうち α が違う画素）・`toward_original`（元テクスチャとの差が縮んだ画素＝
  誤爆の除去）・`away_from_original`（差が広がった画素＝新しい・強まった着色）・`max_delta`（変更前との最大差）。
  あわせて全ケースで「出力の α ＝ 入力の α」を数え（`alpha_contract`。golden の `test_alpha_is_preserved` が合成入力で
  見ている不変条件）、1 画素でも違えば approve できない。ワークフロー側は同じ違反を回帰（`alpha`）として扱う。
  snapshot の無いケースは載らない。同じ表を変化の大きい順にコンソールにも出し、`changed` が 0 でないケースだけ
  パネルに等倍クロップの 2 段目が付く。`changed` が 0 のケースは変更前とビット一致。ワークフロー側は
  `dev_safe/Tests/workflow_review/review.json` の各ケースの `changed_from_snapshot`（変更前と違う画素数。
  snapshot が無ければ null）が同じ役をする。目視するのは変化のあるケースと変更前の無いケースだけで
  （ビット一致のケースは読まなくてよい）、compare はそのパネルだけを一覧に出す。
- 再現データの replay は選択を使い回さずに測り（書き出しと同じ経路）、回帰が使い回して測った出力がキャッシュにあれば突き合わせる。
  食い違い（選択キャッシュの鍵の漏れ）があると approve できない（2026-11-10、点検 D-3。上の「実行時間の作り」）。
  2026-11-21 から状態 (b) は 1 ケース 1 プロセス（`--oneshot`）で、使い回しの経路が無いので突き合わせない。
- `change_summary.json` には、全ケースの塗った状態（`conditions`。approve が一覧の欠けを見る）、基準との突き合わせ
  （`baseline_check`）、試験用に変えたケース（`perturbed`）も載る。欠け・退行・試験用の変更があると approve できない。
- pre-commit フック（`scripts/hooks/pre-commit` → `tools/check_visual_review.py`）は、範囲のファイルがステージされている
  ときに次を見る（2026-11-10 から。それまでは固定設定を承認時刻とファイルの mtime で見ていて、hunk を分けて stage すると
  測っていない「HEAD＋一部の hunk」が通り、承認もコミットのたびに使い切られなかった）:
  1. 自動調整の後のパネルとワークフローの両方の承認があり、同じ比較を指し、回帰・欠けたケース・変わったパネルや入力資産が無いこと。
  2. **ステージしたファイルごとに**、コミットされる中身（index の blob。`git commit -- <パス>` の一時 index も
     `GIT_INDEX_FILE` で読む）が「HEAD と同じ」か「承認した比較で測った中身と同じ」こと（判断 17 の (b) ファイル単位）。
     測った作業ツリーから複数のコミットに分けてよいが、1 つのファイルの hunk を分けたものは落ちる。測っていないファイルを
     足したものも落ちる。共有の作業ツリーで他人の未コミットを入れずに測ったなら `compare --index`。
  3. dev_safe の測定器と基準が、承認した比較のときと同じ中身なこと（作業ツリーで見る）。
  本体のフックは今のコードの品質を測らない（出力にもそう書く）。
- **dev_safe にも pre-commit フックがある**（2026-11-10、点検 D-4。`dev_safe/hooks/pre-commit` → 本体の
  `tools/check_visual_review.py --dev-safe`）。測定器と基準（`tools/review_state.py` の `DEV_SAFE_FILES`: fixtures.py・
  パネルと退行の判定を決める測定スクリプト・1 つの基準 `generalization_reference.json` とそれを読む `generalization_report.py`・
  名前つきの床の台帳 `pinned_clicks.json`・`subjects.json`・GT 許容の上書き・再現データの組み立て `test_repro_cases.py`。
  入れる・入れない理由はファイルの注）を
  ステージしたコミットに、本体と同じ承認を求める
  （ステージした中身がファイルごとに dev_safe の HEAD か承認で測った中身と同じで、本体の測るコードと測定器が承認のときのまま）。
  **ベースラインを凍結するコミットにも承認が要る**。（2026-11-21 まで、品質ゲートのしきい値・ラベル・CSV をステージしたら
  `quality_report.py --validate` を回していた。品質ゲートを凍結した基準 `Baselines/quality_gate_reference.json` からの退行の
  物差しにし、固定設定の頃のラベルと CSV を消したので外した。）承認の成果物（`approved.json`・`review.json` など）だけのコミットは何も求めない。dev_safe だけを clone した所では何もしない。
  `git stash` の往復やチェックアウトは中身が同じなら承認を切らない。`python tools/visual_review.py check [--index]` で、
  承認が有効か・今の中身をコミットしたら通るかを確かめられる（`workflow_review.py check` も同じ）。
- **ゲートの対象は「headless ハーネスがコンパイルする製品ソース」と、測り方を決めるもの**（`tools/review_state.py` の
  `in_main_scope`）。製品ソースは `Harness.csproj` と、それが Import する `HarnessSources.props` から導出（`tools/harness_scope.py`。
  0.4.0 の 3-13 から `Code/Core` 全部（サブフォルダを含む）と `Code/MaskSuggest/Ops`）。2026-11-10 から `scripts/headless-run` の
  追跡ファイル（`Harness.cs` など）と tools の測定器も対象（点検 D-4。2ca22249 は `Harness.cs` だけを変えて承認なしで入った）。
  UI / Infra / Automation は対象外で、`Code/` 全体を対象にしていた頃のように
  「文言 1 行の修正で 30 分の compare か SKIP 変数か」の二択にはならない。
  - 理由: ハーネスがコンパイルしないファイルの変更は、compare を何回回しても検出できない。
    要求しても検証にならず、バイパスを日常動作として学習させるだけだった（レビュー §6-14）。
  - 対象外のファイルは ci.yml の `build-check`（dotnet 型チェック）が受け持つ。
  - Core にファイルを足せば（どのサブフォルダでも）ゲート対象も自動で増える（手書きミラーを置かない）。
- **フックは clone ごとに 1 回の有効化が必要**（忘れるとゲートは一切動かない）。本体と dev_safe の両方:
  ```
  git config core.hooksPath scripts/hooks
  git -C dev_safe config core.hooksPath hooks
  ```
  確認: それぞれの `git config core.hooksPath` の出力が `scripts/hooks`・`hooks` であること（`test_hooks_configured.py` が見る）。
- `SKIP_VISUAL_REVIEW=1` は「出力に影響しない変更（IO・プレビュー・コメントのみ）」に限る。
- **出力を変えないはずのリファクタ**（Core の死んだコードの削除・重複の整理・定数化など）は、
  「影響しない」を思い込みで済ませず `dev_safe/scripts/refactor_abcheck/abcheck.py` で機械的に示す。
  変更前のコミット（`--base-rev`、既定 HEAD）と作業ツリーのハーネスに同じ入力を流し、既定でない設定・
  マスク・自動調整・samops・反射 probe まで含む全モード（約 1,400 単位・約 8 分）の出力をバイト比較する。
  不一致 0 を確かめたうえで SKIP し、コミット本文にその結果を書く（2026-10-07 の保守性リファクタ
  85 コミットはこの手順で通した）。使い方と限界は同フォルダの README。

## 環境の全損からの復旧手順（2026-08-03 実績）

1. Python をインストール（winget: `Python.Python.3.14`）し、`.venv` を作り直す:
   ```powershell
   Remove-Item -Recurse -Force .venv
   & "$env:LOCALAPPDATA\Programs\Python\Python314\python.exe" -m venv .venv
   .\.venv\Scripts\python.exe -m pip install -r dev_safe\Tests\requirements.txt
   ```
2. .NET SDK 8 をインストール（winget: `Microsoft.DotNet.SDK.8`）。
3. Unity 2022.3.22f1 を Unity Hub で入れて `UnityManaged` / `UNITY_EDITOR_PATH` を設定
   （上記「Unity 導入済み環境」）。Unity を入れられない場合のみ 2 DLL シムで代替。
4. `git config core.hooksPath scripts/hooks` と `git -C dev_safe config core.hooksPath hooks` でフックを有効化。
5. `dotnet build scripts/headless-run/Harness.csproj -c Release` → pytest 一式で緑を確認。
6. dev_safe が無いマシンでは `git clone https://github.com/yukkuri-aoba/Iroca_dev_safe dev_safe`。
7. ホスト Unity プロジェクトに本体をリンクする（上記「ホスト Unity プロジェクト」）。
   ここまでやって初めて Editor UI の実機確認まで再開できる。
8. Sentis 統合を触るなら ML ホスト（`Iroca_MLDev`）も用意する（上記「ML ホスト」）。

## 既知の限界・注意

- build-check は `#if UNITY_EDITOR` 内を検査できない（Define 未解決のため常に除外）。
- ハーネスは net8.0 + JIT で、製品の Unity 2022.3（Mono）と実行環境が異なる。
  golden ハッシュは toolchain 固定であり環境間比較には使えない。
  出力が 1 ビットも違わないことは、上の「Unity とハーネスの計算を 1 ビットまでそろえる」の決まりと検査で保つ。
- **本物の推論（Sentis）とハーネスの推論（onnxruntime）は、別の実行系**。数値の差は 1e-4 ほどで、提案と自動調整の結果が同じに
  なるかは「製品の推論（Sentis）とハーネスの推論（onnxruntime）の突き合わせ」で測る（普段の EditMode では回らない）。
  EditMode の自動調整のテストは偽の AI（`FakeMaskSuggestService`）で段の遷移を見るので、Sentis の後処理と数値は通らない。
- **合成の契約テストが使う `fixtures.run_harness`（と `run_harness_many`・`run_harness_autotune`）は、上原点の配列をそのまま
  渡す**（製品から見て上下が鏡写し。座標を持つ入力も呼び手の配列の向きのまま）。合成の画像の性質を見る契約には効かないが、
  窓の流れの品質はこの経路で測らない（`oneshot.py` は下原点で渡す）。
- **品質の物差しの指標（形・コントラスト・ノイズ・範囲の外の変化）は、新しい入口では目と合っていない**。指標が「GT の範囲だけが
  塗られる」を前提にしていて、同じ色の別の部品も塗る今の入口では大きく出る。そのため絶対のしきい値の合否から外し、凍結した基準からの
  退行を見る物差しに下げてある（余裕の 0.02 は仮の値で、指標ごとの根拠はまだ無い。超えて悪い側へ動いたら絵を見て、問題が無ければ基準を進める）。
  パネルを目で読んだ判定（`dev_safe/Tests/visual_review/c6_reading/`）との下調べでは、ノイズとコントラストの指標は目の印と同じ向きに動いたが、
  印の付いた被写体が少なく、しきい値を決め直せるほどの根拠はまだ無い。
- **位置への敏感さ（同じ面のどこを押してもほぼ同じ）と、上下反転で結果が変わらないことは、今の製品では満たさない**ので、
  契約ではなく到達目標（`test_click_position_spread_target`・`test_flip_invariance_target`。落ちても通る）と、汎化レポートの
  物差し（位置の幅・反転で変わった件数）にしてある。満たした被写体から契約へ移す。
- 前の出力との完全一致は視覚レビューに一本化したので、pytest は「前と同じか」をほとんど見ない。凍結した基準を読むテストは
  物差しで、正当な改善でも基準の外へ動けば落ちる（良くなる方向は通る片側の床が多い）。基準を進めるときは理由をコミットに残す。
- `Tests/visual_review/` の approve は compare パネルの存在と鮮度しか機械検証できない。
  「Read で 1 枚ずつ目視」は運用規律として守る。
