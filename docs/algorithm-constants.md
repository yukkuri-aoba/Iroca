# アルゴリズムの定数の台帳

選択・再着色・自動調整・AI 提案の後処理で使う、名前の付いた数値定数を、種類と根拠つきで並べた台帳。
`scripts/source_checks/test_algorithm_constants.py` がソースと突き合わせ、次のどれでも落ちる。

- 台帳に無い定数を足した（→ 行を足す）
- 値を変えた（→ 値と根拠を直す。測り直したならその記録を根拠に）
- 定数を消した・改名した（→ 行を消す・直す）
- 名前の無い小数のリテラルが増えた・減った（→ 増えたなら名前を付けて台帳へ、減ったなら数を下げる）
- 名前の無い小数のリテラルの値を変えた・入れ替えた（→ 調整した値なら名前を付けて台帳へ。式の都合の値なら
  `scripts/source_checks/unnamed_float_literals.json` の値を直す）

対象は出力（選択・再着色・自動調整の結果・AI 提案のマスク）に効くファイルだけ: `Code/Core` の `ColorZone*`・
`PixelProcessor*`・`ZoneAutoTuner*`・`HighlightSampleCorrector`・`UvChartMap` と `Code/MaskSuggest/Ops`。UI の寸法・
メモリ管理・保存形式と、利用者が変える設定の既定値（`RecolorSettings`・`ZonesJsonDefaults`・`ColorZone` のフィールド）は外す。

## なぜ台帳にするか

再着色の選択・自動調整には、手元の被写体で試して選んだ閾値が多い。1 つずつは理由があっても、どれが何の根拠で
入ったかが散らばると、減らすことも、新しい被写体で外れたときに疑う先を絞ることもできない（2026-10-24 の外部
レビュー「実測で調整した定数が数百個あり、被写体を増やすたびに再調整の圧力がかかる」）。

- 「実測」の定数は、手元の被写体の塗り方に合わせた仮定。新しい被写体で外れたときに最初に疑う先になる。
- 減らす候補の表にもなる。段ごとに外して測った結果（効いていない段）と組み合わせて使う。
- 足すときに、この表のどの種類になるかを決めさせる。実測の定数を足す前に、既存の定数やテクスチャの
  統計量（ヒストグラム・彩度の分布・領域の大きさの比など）から導けないかを考える（`.claude/instructions/improvement-cycle.md`
  の「汎化能力を最優先する」）。

## 種類

| 種類 | 意味 | 新しい被写体で外れうるか |
|---|---|---|
| 定義 | 数学・色空間・モデルの入力仕様から決まる（1/√3、OkLab の係数、SAM の入力 1024 など） | 外れない |
| 量子化 | 8bit の 1 階調・ゼロ割り防止の ε・浮動小数の誤差の余裕など、数値の性質から決まる | ほぼ外れない |
| 計算 | 速さ・メモリだけに効き、出力を変えない（キャッシュの数・並列の下限・予算など） | 外れない |
| 近似 | 出力に効くが、計算の手間との兼ね合いで選んだ（ビン数・反復の打ち切り・走査の間引きなど） | まれ |
| 設計 | 被写体で測らずに理屈で選んだ（安全側の上限・他の定数と揃える値・仕様の境目など） | ありうる |
| 実測 | 手元の被写体・ケースで試して選んだ | いちばん疑う |
| 不明 | 値の由来がコメントにもコミットにも残っていない（初版からある・機能の効果だけ測った、など） | 実測と同じく疑う。測り直すか、理屈で置き直す |

2026-10-24 の分類は、コメントと各定数を入れたコミットのメッセージ（`git log -S`）を読んで付けた。値そのものを
比べた・観察から置いた記録があるものだけを「実測」、記録が無いものを「不明」にしている。

## 段

「段」の欄は、その定数が選択・自動調整の段の 1 つの中だけで使われるときの記号。段ごとに外して測った結果と
突き合わせるために書く。複数の段や段の外（再着色など）でも使うものは「—」。

| 記号 | 段 | 記号 | 段 |
|---|---|---|---|
| BF | 明部の免除 | EV | 証拠（AI 提案）を使う導出全体 |
| SF | 暗部の免除 | NM | スポイト色の地色への正規化 |
| MS | 複数サンプルの和集合 | AS | 自動トーン抽出 |
| DG | 暗い無彩サンプルの明るさ盲 | FC | 色相の近い隣接部品で tolerance を打ち切る |
| CG | 微 tint の無彩サンプルの彩度整合ゲート | HE | 証拠のツヤ署名でハイライト補助を点ける |
| QS | 量子化のならし | EG | 証拠ドメインからのゲート |
| CC | 彩度天井ゲート | XS | 証拠による補完 |
| EN | 閉領域の中性ツヤ復帰 | TB | tolerance の上限（証拠を覆える最小値の倍） |
| HP | ハイライトの空間伝播 | CV | 閉ループ検証 |
| HB | ハイライト帯の成長 | FF | 連結成分アンカリング全体 |
| EH | 閉領域ハイライト復帰 | CR | 連結成分のコア規則 |
| SG | 包絡ゲート: 陰影の明度下限 | PS | 包絡ゲート: 別部品の彩度上限 |
| PH | 包絡ゲート: 別部品の色相幅 | DT | 離れた半透明を外す |
| FH | 小さな穴埋め | BE | 境界の回復 |
| RN | 無彩の塗り先で中性を外す | SA | 無彩の塗り先で内部を固める |
| TC | tolerance の切り詰め（選択の境目が入力で見える縁に沿う所まで下げる。グレーモードは照合の上限距離に入れる） | LK | 漏れの確かめ（自動調整の後に、別の部品の一部だけが塗られた所を AI の提案で確かめて外す） |

## 足すとき・変えるとき

- 行は `| 定数 | 値 | 種類 | 段 | 根拠 |`。値はソースの初期化式をそのまま（空白は詰めてよい）バッククォートで囲む。
- 根拠には「何の値で、なぜその値か」を短く書く。実測なら何で測ったか（物差し・件数）も。**被写体名・アバター名は
  書かない**（公開リポジトリ）。被写体つきの記録は dev_safe に置き、ここからは素材や性質で書く。
- 計測の段の番号のように意味の無い列挙は、`Ph*` のようなまとめ行にしてよい（種類は 計算 か 定義、値は「N 個」）。

## 集計（2026-10-24 時点）

| 種類 | 数 |
|---|---|
| 実測 | 41 |
| 不明 | 107 |
| 設計 | 62 |
| 近似 | 23 |
| 量子化 | 14 |
| 計算 | 27 |
| 定義 | 14 |

計測の段の番号（`Ph*` 11 個・`Sp*` 29 個）はまとめ行なので数に入れていない。
この表は 2026-10-24 時点の記録で、テストでは突き合わせない（定数を足し引きしても直さなくてよい。今の数は下の行を数える）。

## 名前の無い小数の数（増やさない）

定数の宣言の外にある小数のリテラルのうち、0・1・2・3・4・0.5・255・256 と 1e-4 以下の ε を除いた数。
テストはこの数と一致することを確かめる。調整した値を直書きで足すと増えて落ちる（名前を付けて上の台帳へ）。
値そのものは `scripts/source_checks/unnamed_float_literals.json` にファイルごとの多重集合で記録し、数が同じでも
値を変えると落ちる（2026-11-10〜。この表は数だけ）。
整数（`Mathf.Max(50, …)` のような画素数の床）は添字やループと見分けられないので数えていない。

多いのは 2 つ。`Color/OkLab.cs` の 43 は sRGB・OkLab の変換係数（定義）。`ZoneAutoTuner.cs` の 39 は
ほとんどが `MergeAnalyzed` の段階関数（彩度の厳しさ・グレー判定のしきい値・模様保持・エッジの柔らかさ・影の彩度下限・
ハイライト補助の初期値などを、サンプルの統計から階段状に決める。模様保持は 2026-11-23 に `ValueBlendFor` へ分けた。
塗り先を変えたときの導き直し（`ZoneEdits.SetTarget`）も同じ式を使う）で、由来の記録が無く、そのままゾーンへ出荷される。
名前の付いた定数より、こちらが「由来の分からない調整値」としては大きい（2026-10-24 の分類で確認）。

| ファイル | 数 |
|---|---|
| `Code/Core/AutoTune/AutoTuneFlow.cs` | 0 |
| `Code/Core/AutoTune/AutoTuneTrace.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.Cut.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.Evidence.cs` | 7 |
| `Code/Core/AutoTune/ZoneAutoTuner.Leak.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.LeakLines.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.LeakLinesGrow.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.Material.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.Normalize.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.Tolerance.cs` | 4 |
| `Code/Core/AutoTune/ZoneAutoTuner.Verify.cs` | 0 |
| `Code/Core/AutoTune/ZoneAutoTuner.cs` | 39 |
| `Code/Core/Color/OkLab.cs` | 43 |
| `Code/Core/Color/PixelProcessor.Hsv.cs` | 0 |
| `Code/Core/Color/PixelProcessor.Palette.cs` | 0 |
| `Code/Core/Editing/PaintHereNarrowing.cs` | 0 |
| `Code/Core/Editing/ZoneEdits.cs` | 0 |
| `Code/Core/Filters/PixelProcessor.Blur.cs` | 0 |
| `Code/Core/Foundation/Bits.cs` | 0 |
| `Code/Core/Foundation/CoreLog.cs` | 0 |
| `Code/Core/Foundation/CoreMemory.cs` | 0 |
| `Code/Core/Foundation/CoreParallelism.cs` | 0 |
| `Code/Core/Foundation/FloatOps.cs` | 0 |
| `Code/Core/Foundation/Histogram.cs` | 0 |
| `Code/Core/Foundation/PixelRules.cs` | 0 |
| `Code/Core/Foundation/RowLoop.cs` | 0 |
| `Code/Core/Foundation/RunLabeler.cs` | 0 |
| `Code/Core/Masks/ClothAreaCodec.cs` | 0 |
| `Code/Core/Recolor/HighlightSampleCorrector.cs` | 0 |
| `Code/Core/Masks/PixelProcessor.Masks.cs` | 0 |
| `Code/Core/Pipeline/PixelProcessor.Bounds.cs` | 0 |
| `Code/Core/Pipeline/PixelProcessor.Pipeline.cs` | 0 |
| `Code/Core/Pipeline/PixelProcessor.Run.cs` | 0 |
| `Code/Core/Pipeline/PixelProcessor.ScenePrefetch.cs` | 0 |
| `Code/Core/Pipeline/PixelProcessor.cs` | 1 |
| `Code/Core/Recolor/PixelProcessor.Achroma.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.AchromaFringeStage.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.AchromaSolidifyStage.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.ComponentJoin.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.ComposeStage.cs` | 3 |
| `Code/Core/Recolor/PixelProcessor.Decontam.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.DecontamStage.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.MixtureBand.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.PaleGround.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.MixtureBandStage.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.PaintList.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.Recolor.cs` | 4 |
| `Code/Core/Recolor/PixelProcessor.RecolorBranchRecorder.cs` | 1 |
| `Code/Core/Recolor/PixelProcessor.RecolorStatsStage.cs` | 1 |
| `Code/Core/Recolor/PixelProcessor.SheetPaddingStage.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.StageMemo.cs` | 0 |
| `Code/Core/Recolor/PixelProcessor.TintRefSpread.cs` | 0 |
| `Code/Core/Selection/ColorZone.Match.cs` | 6 |
| `Code/Core/Selection/PixelProcessor.FloodFill.cs` | 0 |
| `Code/Core/Selection/PixelProcessor.Highlight.cs` | 6 |
| `Code/Core/Selection/PixelProcessor.MatchReasonRecorder.cs` | 0 |
| `Code/Core/Selection/PixelProcessor.RunSelection.cs` | 0 |
| `Code/Core/Selection/PixelProcessor.Selection.cs` | 2 |
| `Code/Core/Selection/PixelProcessor.SelectionKey.cs` | 0 |
| `Code/Core/Selection/Decision/PixelProcessor.MaterialSelection.cs` | 0 |
| `Code/Core/Selection/Decision/PixelProcessor.MaterialShrink.cs` | 0 |
| `Code/Core/Selection/Decision/PixelProcessor.MaterialStrength.cs` | 0 |
| `Code/Core/Selection/Decision/PixelProcessor.SampledRegions.cs` | 0 |
| `Code/Core/Selection/Decision/PixelProcessor.TranslucentReach.cs` | 0 |
| `Code/Core/Selection/Material/ColorClusters.cs` | 0 |
| `Code/Core/Selection/Material/FaceMap.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.FlatColors.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Ramps.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Sample.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Select.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Sheet.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Tint.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Tube.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.Tune.cs` | 0 |
| `Code/Core/Selection/Material/MaterialMap.cs` | 0 |
| `Code/Core/Selection/Material/TubeFitter.cs` | 0 |
| `Code/Core/Selection/Regions/BareGround.cs` | 0 |
| `Code/Core/Selection/Regions/BareGround.Around.cs` | 0 |
| `Code/Core/Selection/Regions/ClothArea.cs` | 0 |
| `Code/Core/Selection/Regions/BorderCut.cs` | 0 |
| `Code/Core/Selection/Regions/ImageOrientation.cs` | 0 |
| `Code/Core/Selection/Regions/RegionMap.LineGaps.cs` | 0 |
| `Code/Core/Selection/Regions/RegionMap.Sheet.cs` | 0 |
| `Code/Core/Selection/Regions/RegionMap.cs` | 0 |
| `Code/Core/Settings/ColorZone.cs` | 6 |
| `Code/Core/Uv/UvChartMap.cs` | 0 |
| `Code/Core/Uv/UvIslands.cs` | 0 |
| `Code/MaskSuggest/Ops/MaskSuggestGranularity.cs` | 0 |
| `Code/MaskSuggest/Ops/MaskSuggestUse.cs` | 0 |
| `Code/MaskSuggest/Ops/ProposalMaskTransfer.cs` | 0 |
| `Code/MaskSuggest/Ops/SamCoordMapper.cs` | 0 |
| `Code/MaskSuggest/Ops/SamImageOps.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskPostprocess.ByColor.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskPostprocess.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskRefine.AaTransition.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskRefine.Fringe.cs` | 1 |
| `Code/MaskSuggest/Ops/SamMaskRefine.Foreign.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskRefine.Peel.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskRefine.Snap.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskRefine.Transfer.cs` | 0 |
| `Code/MaskSuggest/Ops/SamMaskRefine.cs` | 2 |
| `Code/MaskSuggest/Ops/SamModelFiles.cs` | 0 |
| `Code/MaskSuggest/Ops/SamProposal.cs` | 0 |
| `Code/MaskSuggest/Ops/SamProposalFlow.cs` | 0 |
| `Code/MaskSuggest/Ops/SamProposalSteps.cs` | 0 |
| `Code/MaskSuggest/Ops/SamZoomOps.cs` | 0 |

## `Code/Core/AutoTune/AutoTuneFlow.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `WordsPerChunk` | `1 << 12` | 計算 | — | 外す範囲から「含める」の画素を外すとき(DropIncluded)、並列に回す区間の語(64 画素)の数。画素ごとに独立なので、どう分けても中身は同じ(自動調整の宿主から移した) |

## `Code/Core/Color/OkLab.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `LinToSrgbLutSize` | `4096` | 近似 | — | 線形→sRGB の表の分割数。Pow 版と 98304 色の往復でバイト差 0 を確認 |
| `s_srgbToLinearLut` | `BuildSrgbToLinearLut()` | 定義 | — | sRGB の 256 段 → 線形の表（sRGB の変換式から作る） |
| `s_linearToSrgbLut` | `BuildLinearToSrgbLut()` | 定義 | — | 線形 → sRGB の表（sRGB の変換式から作る） |
| `GamutEps` | `1e-4f` | 量子化 | — | 線形 RGB の丸め誤差を範囲内とみなす幅。新しい選択では、下の端（0）の幅を明度の 3 乗に比例させる（固定の幅だと、暗い色ほど許容が相対的に広がり、青く塗った暗い濃淡に段や線が出る） |
| `GamutBisectSteps` | `14` | 近似 | — | 彩度を縮める率の二分探索の回数。分解能 1/16384 で 8bit 出力には十分 |

## `Code/Core/Color/PixelProcessor.Palette.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `PaletteCacheSize` | `2` | 計算 | — | 色の表のキャッシュ枠。縮小段とフル解像度段が互いを追い出さない数 |
| `PaletteLargeLen` | `1 << 20` | 計算 | — | 大きい表を 1 枚までにする画素数の境。メモリだけに効く |
| `Chunk` | `1 << 16` | 計算 | — | 画素のハッシュを並列に取る塊。キャッシュの鍵にだけ効く |
| `Chunk` | `256` | 計算 | — | 色番号を並列に分ける塊の大きさ。操作中の小さな画像は色が数千なので、4096 では 1 本に近かった |
| `PaletteMaxColorsDivisor` | `4` | 計算 | — | 色数が画素数の 1/4 を超えたら表を作らない。表の有無で出力は同じ（test_palette_parity） |
| `PaletteMaxColorsCap` | `1 << 20` | 計算 | — | 色の表の色数の上限。表の有無で出力は同じ |

## `Code/Core/Settings/ColorZone.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MatchStrengthFloor` | `0.05f` | 不明 | — | これ以下を未選択とみなす strength 床。局所定数 4 個を一本化したもので、由来の記録なし |
| `ChromaGateActivateSat` | `0.02f` | 実測 | — | 微 tint とみなす彩度の境界。圧縮ノイズは S≈0.01 台、見える tint は S≥0.02 という観察 |

## `Code/Core/Selection/ColorZone.Match.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `HighlightValueMin` | `0.80f` | 不明 | — | ハイライト候補の明度下限。導入時の記録は「高明度 V>0.80」だけで、計測なし |
| `HighlightSaturationMax` | `0.20f` | 不明 | — | ハイライト候補の彩度上限の絶対床。導入時に計測記録なし |
| `HighlightSaturationMaxSampleFrac` | `0.5f` | 実測 | — | 高彩度の青い靴のツヤが S0.2〜0.5 に分布した観察から、サンプル彩度の半分を上限にした。明部の免除の色相の幅も、画素の彩度がここ（サンプル彩度の半分）に届くと `ForgivenessHueGate` いっぱいになる（2026-11-27） |
| `HighlightRelaxedSatMin` | `0.02f` | 不明 | — | ハイライト補助の彩度ランプの始点。通常マッチの彩度床 0.02 を写した値 |
| `HighlightRelaxedSatRamp` | `0.08f` | 不明 | — | 同じランプの幅。通常マッチの satRamp 床 0.08 を写した値 |
| `SaturationGuardActiveSourceSat` | `0.40f` | 不明 | — | 彩度ガードが働く源色彩度の下限。ガード量は感度解析したが、この値は未掃引 |
| `SaturationGuardFractionScale` | `0.30f` | 不明 | — | ガードの床＝源色 S×この値×ガード量。値そのものの計測記録なし |
| `ChromaGateFloorFrac` | `0.5f` | 不明 | — | 中性すぎとみなす相対床（サンプル彩度の半分）。効果は測ったが値の根拠なし |
| `ChromaGateFloorCap` | `0.02f` | 実測 | — | 床の絶対上限。白い布の地 S0.02〜0.05、純白背景 S≲0.012 の観察から |
| `ChromaGatePenalty` | `1.0f` | 設計 | — | 加算距離を tolerance 1 個分にし、pS=0 なら確実に選択の外へ落とす |
| `ChromaCeilSampleFrac` | `3.0f` | 不明 | — | 無彩サンプルの彩度天井の倍率。値の根拠も掃引の記録もなし |
| `ChromaCeilAbs` | `0.04f` | 不明 | — | 彩度天井の絶対床（真の無彩サンプル用）。値の根拠の記録なし |
| `ChromaCeilPenalty` | `1.0f` | 設計 | — | 緩和マッチ側の加算距離の上限。彩度整合ゲートと同じ tolerance 1 個分 |
| `AchromaEdgeSoftness` | `0.7f` | 不明 | — | グレーモードの AA 縁ソフトランプ幅（tolerance 比）。効果は測ったが値の根拠なし |
| `CoreMatchDistance` | `0.14f` | 実測 | CR | 連結成分の確信コアの固定半径。複数被写体の掃引で確定と記録あり |
| `InvSqrt3` | `0.57735027f` | 定義 | — | RGB 単位立方体の対角 √3 で距離を [0,1] に正規化する 1/√3 |
| `ForgivenessHueGate` | `0.15f` | 不明 | — | 陰影・ツヤ免除で同色相とみなす色相距離の上限。初期実装からあり、計測記録なし。色のはっきりしたサンプル（`hueTrusted`）の明部の免除では、この幅を許すのは彩度の残った画素だけで、淡い画素の幅は彩度に比例して狭め、ハイライトの色相帯（`HighlightHueCapFloor`）を下限にする（2026-11-27。白へ色が抜けるだけなら色相は変わらない。境の両側を測ると、色相差 18° 以上で免除でだけ選ばれる画素は、正解側がサンプルとの彩度の比 0.3 以上、外側が 0.3 未満に集まった）。自動調整の見積もりは幅を絞らずに数える（`ZoneAutoTuner.SimMatcher`） |
| `ShadowValueThresholdFrac` | `0.75f` | 不明 | SF | 影とみなす明度（サンプル V 比）。初期実装からあり、計測記録なし |
| `HighlightValueHeadroomFrac` | `0.25f` | 設計 | — | 明部免除の始まり。影側 0.75 の鏡像（1−0.75）として決めた |
| `HighlightHueCapFloor` | `0.05f` | 不明 | — | ハイライト経路の同色相帯（色相距離の上限 = 18°）。淡色の隣接布への誤マッチ対策として導入、値の掃引なし。もとは下限で、帯は許容範囲 × 0.3 まで広がっていたが、2026-12-12 に比例をやめて固定にした（許容範囲を上げると、色相の離れた淡い部品が丸ごと塗られたため。自動調整の後の出力は 198 件中 197 件で変わらず、許容範囲の掃引の色の物差しは段ごとに良 61・悪 0） |
| `ChromaConfidenceSpan` | `0.10f` | 不明 | — | 色相の確信度が 0→1 に立ち上がる彩度の幅。由来の記録なし |
| `HueValueConfLo` | `0.05f` | 不明 | — | 暗い色の色相を信用し始めるサンプルの明度。初期実装からあり、記録なし |
| `HueValueConfSpan` | `0.15f` | 不明 | — | 上から色相の確信度が 1 になるまでの明度の幅（V 0.05〜0.20）。初期実装からあり、記録なし |
| `ForgivenessRangeFrac` | `0.6f` | 不明 | — | 陰影・ツヤ免除ランプの幅（使えるレンジに対する比）。初期実装からあり、計測記録なし |
| `HueReliableSatFrac` | `0.35f` | 不明 | — | 色相を信用する彩度の下限比。自動トーン抽出の彩度帯から流用、値の掃引記録なし。2026-12 から塗る照合（`Matcher` の `paleForgivenNotCore`）が、明部の免除でしか選ばれない画素のうち彩度がサンプルのこの倍未満の淡い画素を確信できる芯にしない線にも使う（新しい定数を足さず、色相を信用しない淡い画素の線をそのまま当てた） |
| `BrightDistanceForgivenessMin` | `0.3f` | 不明 | BF | 明部の距離短縮の下限（最大 70%）。廃止した暗部側 0.3 と対称に置いた |
| `AchromaSampleSatMax` | `0.15f` | 不明 | — | 有彩と無彩の境の源色彩度。由来の記録なし。照合はこれ以上の彩度のサンプルをグレーモードにせず（`IsGrayModeSample`）、自動調整はこれ未満を無彩の導出経路へ分ける（`ZoneAutoTuner.IsAchromaSample`・`IsChromaSample`。既定の chromaThreshold 以下も無彩。全段の有彩・無彩の分岐がこの 2 つを通る。`MergeAnalyzed` に直書きしていた同じ 0.15 も寄せた）。2026-12-11 に `ZoneAutoTuner.Tolerance.cs` からここへ移し、照合と自動調整の境を 1 本にした。以前は照合が暗いサンプルでグレーモードの上限を 0.30 − 1.25 × 明度 まで広げていたため、暗い色味（濃い紺など）で自動調整と照合が食い違い、黒・灰色の部分まで塗るか選択がほとんど空になった。開発側の状態 (a) 198 件は出力がバイト一致・状態 (b) の汎化レポートは基準と同じ値 |
| `GrayModeBaseChromaThreshold` | `0.30f` | 不明 | — | 真っ暗なサンプルでグレーモードに入る彩度上限。初期実装からあり、記録なし。2026-12-11 から `AchromaSampleSatMax` 未満の中でだけ効く（境より上へは広げない） |
| `GrayModeChromaConfidenceRamp` | `0.20f` | 不明 | — | グレーモードしきい値が通常値へ戻るサンプル明度。初期実装からあり、記録なし。自動調整の有彩/無彩の分岐はこれを使わない（2026-12-11。明度に依らず `AchromaSampleSatMax` で分ける） |
| `GrayModeDarkSampleValue` | `0.3f` | 不明 | — | 暗いサンプルとみなす明度の上限。初期実装からあり、計測記録なし |
| `GrayHighlightHeadroom` | `0.55f` | 不明 | — | 暗い無彩サンプルで罰しない明るさの余白。合成グラデで確かめただけ |
| `GrayLumExcessWeight` | `1.2f` | 設計 | — | (1−0.55)×重み>0.40（無彩 tol 上限）で白を弾けるよう、式から決めた |

## `Code/Core/Foundation/CoreParallelism.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `s_default` | `ComputeDefault(Environment.ProcessorCount)` | 計算 | — | 既定の並列数（コア数から決める。出力は並列数によらない） |

## `Code/Core/Foundation/PixelRules.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `OpaqueAlphaMin` | `128` | 設計 | — | α の中点（0.5）以上を不透明とみなす仕様の境目 |

## `Code/Core/Foundation/Histogram.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `Chunk` | `1 << 14` | 計算 | — | ワーカーごとの集計を足し込むとき、ビンを並列に分ける区間。整数の和なので出力に効かない |

## `Code/Core/Foundation/RowLoop.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `GrabsPerWorker` | `32` | 計算 | — | 並列ループの 1 スレッドが行を取りに行く回数のめやす。終わりぎわに待つ長さを受け持ちの 1/32 までにする。分け方だけで、出力に効かない |

## `Code/Core/Foundation/RunLabeler.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `BandMinRuns` | `1 << 14` | 計算 | — | 連結成分のラベル付けで、行間の結合を帯に分けて並列にする run の数の下限。これ未満は並列の起動のほうが高い。根は成分でいちばん小さい run 番号に決まるので、結ぶ順(帯の分け方)は出力に効かない |
| `BandMinRows` | `64` | 計算 | — | 同、1 つの帯の行数の下限(帯の数 = 並列度と 行数 ÷ これ の小さい方)。出力に効かない |

## `Code/Core/Recolor/HighlightSampleCorrector.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MinSampleSat` | `0.20f` | 不明 | — | 灰色寄りの源色では補正しない彩度下限。帯成長の 0.20 と同じ趣旨、記録なし |
| `BodySatFrac` | `0.50f` | 不明 | — | 地色とみなす彩度下限（源色比）。既定 OFF の機能で、計測記録なし |
| `HueBand` | `0.15f` | 不明 | — | 地色とみなす色相帯。免除の色相ゲート 0.15 と同じ値、計測記録なし |
| `HighlightGatePct` | `0.75f` | 不明 | — | スポイトの V が地色の P75 より上のときだけ補正。既定 OFF、計測記録なし |
| `TargetPct` | `0.60f` | 不明 | — | 補正後の wash しきい＝地色 V の P60。既定 OFF、計測記録なし |
| `MinBodyPixels` | `PixelProcessor.AnchorMinPixels` | 設計 | — | 地色統計に要る最小画素数。再着色アンカーの AnchorMinPixels を読む（同じ基準） |

## `Code/Core/Recolor/PixelProcessor.Achroma.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `AchromaDeepChromaPercentile` | `0.9f` | 設計 | — | 彩度を一律にする重みの上限に使う「素材の濃い側の彩度」の分位。基準色の明るい面（AnchorLPct）と同じく上位 1 割を外した濃い側。掃引していない（2026-11-09、淡いクリックの件 3） |
| `AchromaDeepSameMaterialRatio` | `2f` | 設計 | — | 濃い側の彩度 ÷ 代表の彩度がこれを超えたら、濃い側は別の色の所とみなして上限を弱め、2 倍の比で外す。白から全色まで一様に抜ける布でも P90 ÷ 中央値は 1.8。手元では白へ抜ける布 1.7、色の所が範囲に入った白い布 5.8（上限を掛けると元に無い線 +69%）、実物の 2 件 4.8・5.7 |
| `AchromaDeepChromaFloorFrac` | `0.5f` | 実測 | — | 濃い側の彩度が AchromaSampleC のこの割合（0.03）以下なら重みに上限を掛けない。手元の白っぽい布 5 件の濃い側は 0.014〜0.031（上限を掛けると元に無い線が +21%）、合成の白へ抜ける色の布は 0.063。dev_safe/_spike/pale_residuals |
| `AchromaTargetC` | `0.06f` | 不明 | — | 塗り先を無彩とみなす OkLab 彩度の境。サンプル側と同値。選んだ記録なし |
| `AchromaNeutralTargetC` | `0.01f` | 設計 | — | 明るい塗り先を純白に近いとみなす彩度。OkLab の見分けの目安 0.02 の半分で、これ以上は色味が見える。純白は濃い布を白へ寄せる従来の扱いを保ち、色味のある淡い色は部品ごとの基準を使わない |
| `OkLabMidL` | `0.5f` | 設計 | — | 明るい塗り先と暗い塗り先の境。塗り先の極端さ 1−4L(1−L) が 0 になる明度なので切り替えに段差が無い |
| `AchromaFormGain` | `1.5f` | 実測 | — | 無彩パスの陰影の増幅率。ノイズ増幅が 2.5 で 1.78 倍・1.5 で 1.41 倍、形は保つと測って下げた。新しい選択では、この増幅を塗り先が白・黒に近い度合いだけに限り、ほかの塗り先では、自動調整が導く模様保持と掛けて 1 倍になるようにする(`FormGainFor`) |
| `AchromaFormOffset` | `0.16f` | 実測 | — | 黒側の余白・白側の余白の上限。基準を P80 にした際、明部の明るさを測って 0.13→0.16 |
| `AchromaRefPercentile` | `0.80f` | 実測 | — | 成分の地色基準の L 分位。中央値では暗い縁が混ざり模様ごとにばらつき、P80 で std 0.074→0.024 |
| `AchromaHeadroomPercentile` | `0.90f` | 実測 | — | 白側の余白を測る明部の分位。P95 では細い文字の縁が入り余白が残ったと実測 |
| `Bins` | `256` | 計算 | — | 成分の地図の番号（`ComponentRef`）で、地色の基準の段の数。基準を求めるヒストグラムのビンの数と同じ。格納の都合だけで、出力に効かない |
| `Steps` | `(int)(AchromaFormOffset / AchromaFormGain * (Bins - 1)) + 2` | 計算 | — | 同じ番号の、基準 1 段あたりの余白の段の数。余白が `AchromaFormOffset` で頭打ちになる段までを区別し、最後の 1 段を「頭打ち」にする。値は式どおりのままなので、出力に効かない |
| `Mid` | `new float[Bins * Steps + 1]` | 計算 | — | 同じ番号から地色の基準を引く表（番号 0 = 成分の外は −1） |
| `Up` | `new float[Bins * Steps + 1]` | 計算 | — | 同じ番号から白側の余白を引く表 |
| `AchromaRegionCoreThr` | `0.5f` | 不明 | — | 領域の L 中央値に使う strength の下限。選んだ記録なし |
| `matchThr` | `ColorZone.MatchStrengthFloor` | 設計 | SA | 同上（内部固め側の別名） |

## `Code/Core/Recolor/PixelProcessor.TintRefSpread.cs`

色移りの升の画素へ、近い成分の地色の基準を配る段。新しい選択のときだけ効く。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `SpreadFirstMargin` | `16` | 計算 | — | 近い地図の画素を探す窓の、最初の余白（画素）。足りなければ倍々に広げる。答えは定義だけで決まり、出力には効かない |
| `SpreadBlock` | `64` | 計算 | — | 1 つのスレッドがまとめて受け持つ、配る先・列の数。分け方だけで、出力に効かない |

## `Code/Core/Recolor/PixelProcessor.Decontam.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `AchromaFringeMatchRadius` | `2` | 実測 | — | フチ消しをマッチ境界の外 2px に限る。tolerance の直外 1〜2px に残る観察から |
| `AchromaFringeMinAlpha` | `0.05f` | 設計 | — | 地色の残りがこれ未満なら触らない。残る色みは最大 13 階調ほどで見えない |
| `AchromaFringeMaxAlpha` | `0.70f` | 不明 | — | これを超える地色寄りの画素は除外して白拒否を保つ。0.70 の記録なし |
| `AchromaFringeBgRadius` | `4` | 不明 | — | 背景色を推定する窓の半径。最初から 4 で、選んだ記録なし |
| `AchromaFringeExclusionMargin` | `AchromaFringeMatchRadius + AchromaFringeBgRadius` | 設計 | — | 無彩フチ消しが除外マスクを読む最大の余白。書く範囲と BG を集める範囲の和 |
| `DecontamDegenEps` | `1f` | 量子化 | — | sample と背景の差の 2 乗の下限（約 1 階調）。これ未満では α が定まらない |
| `DecontamLineDistSqMax` | `3000f` | 不明 | — | 混色の線分からの距離² の上限（各 ch 約 31 階調）。由来の記録なし |
| `DecontamDirectCostRatioFull` | `32` | 計算 | — | 直接足す経路への切り替えの目安。速さの損益分岐 45 の手前。出力は同じ |
| `DecontamDirectCostRatioSolid` | `8` | 計算 | — | 密度だけの経路の切り替えの目安。損益分岐 13 の手前。出力は同じ |
| `DecontamBandRows` | `128` | 計算 | — | 密な経路で窓和を求める行の帯の高さの上限。帯ごとに窓の上下を余分に足す分と並列の粒度の兼ね合い。整数の和で出力に効かない |
| `DecontamBandMinWindows` | `4` | 計算 | — | 同、帯の高さの下限（窓の高さの何倍か）。低い矩形を並列度ぶんに分けるときに、帯ごとの余分が 1/4 を超えないようにする。出力に効かない |
| `FringeBgRadius` | `AchromaFringeBgRadius` | 設計 | — | AchromaFringeBgRadius のローカルな別名 |
| `Band` | `64` | 計算 | — | 累積和の列方向を並列に分ける帯の幅。整数の加算で出力に効かない |
| `MixSegment` | `32` | 計算 | — | 早い打ち切りをまとめて判定する行の区間。出力はビット単位で同じ |

## `Code/Core/Selection/PixelProcessor.FloodFill.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ShadowFloorKeepFrac` | `0.5f` | 実測 | — | 包絡の内側が過半なら成分を残す。57 件で 1/4〜0.75 を試し、崩れる 0.75 から離した |
| `PartHueKeepFrac` | `0.25f` | 実測 | PH | 色相帯は 1/4 で残す。過半にすると茶髪の房が落ちた（再現率 1.000→0.965） |

## `Code/Core/Selection/PixelProcessor.Highlight.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `HlPropTile` | `64` | 計算 | HP | ハイライト伝播を並列にするタイルの一辺。出力はビット不変 |
| `HlBandCoreThreshold` | `0.90f` | 不明 | HB | 帯成長の出発点（本体）とみなす strength の下限。導入時に記録なし |
| `HlBandAxisEps` | `0.10f` | 不明 | — | sample→白 軸からの許容残差（RGB）。導入時に記録なし。塗る選択では、サンプルの明るさの余地（1 − V）がこの値より狭いときに、帯候補の明るさの下限を「1 − この値」まで下げる幅にも使う（`HlBandVFloor`。V が上限に近いサンプルでは「サンプルより明るい」画素が無く、帯成長が動かないため）。幅をこの値にそろえる理由: 軸の残差の条件だけで、候補の V は「サンプルの V − この値」より上に限られる（最大の成分のずれがそのまま残差になる）。幅がこの値のとき、V が上限のサンプルでは明るさの条件が軸の条件に含まれ、これ以上広げても上限のサンプルでは何も変わらない（広げると、明るさの余地があるサンプルへ緩和が及ぶだけ）。掃引（2026-12-03。0.05・0.10・0.15・0.20）: 開発側の成績は 0.7494・0.7500・0.7500・0.7500 でどれも台地の中。0.05 では肌の被写体の 4 クリックの改善（+0.044）が消える。0.15 では GT の無い素材 5 件で塗る範囲が広がる（1 件は白い服の縁に細い線）。外すアバターで選ぶ値が変わる（4 桁目の同点）ので、手元の顔ぶれに敏感 |
| `HlBandMinSampleSat` | `0.20f` | 不明 | — | 帯成長と閉領域復帰を無効にする源色彩度の下限。記録なし |
| `HlBandMinSatFrac` | `0.15f` | 不明 | — | 帯候補の彩度下限（源色比）。「白素材への流入防止」とだけ記録 |
| `EnclosedHlMinPixels` | `64` | 設計 | EH | 8×8 未満は穴埋めが受け持つので外す、最小画素数 |
| `EnclosedHlMaxSelFrac` | `0.05f` | 不明 | EH | 芯は本体の数% という見立てによる成分の上限（選択量比）。掃引なし |
| `EnclosedHlSatFrac` | `0.60f` | 設計 | EH | 芯を脱彩とみなす彩度比。自動調整のツヤ署名 EvSheenSatFrac と同じ値にそろえた |
| `EnclosedHlRingRadius` | `4` | 実測 | EH | 1px 隣は AA 混色で地色を表さないという観察から、2〜4px 外側をリングにした |
| `EnclosedNearWhiteSolidPerBoundary` | `1.25f` | 実測 | EH | 白へ抜ける途中のほぼ白を戻す条件。成分の境界の画素 1 つあたりの周りの密な選択の画素の数。リング幅 3 で全周なら約 3、片側なら約 1.5。淡い布 1 枚で測ると、別の白い部品は 1.03 以下、白へ抜ける途中は 1.6 以上で、その間。手元の 1 体の値なので、外れたら最初に疑う |
| `EnclosedNearWhiteSameValue` | `2f / 255f` | 設計 | EH | サンプルと同じ明るさとみなす幅。明度のヒストグラムのビンの中心とサンプルの丸めの分で 8bit の 2 段。これより明るさの違う白い部品を戻すと、暗い塗り先で 155 階調も変わった |
| `EnclosedNearWhiteMaxChromaGain` | `2f` | 設計 | EH | ほぼ白の彩度(OkLab で 0.006 程度)の増幅の上限。2 倍で 0.012 と、見分けられる色差 0.02 より小さく収まる。超える塗り先では真っ白との境に硬い縁が出た |
| `EnclosedNearWhiteMaxLightnessDrop` | `0.01f` | 設計 | EH | 模様保持を下げたときにほぼ白が下がる明るさの上限 (1 − valueBlend)(1 − tL)。見分けられる色差 0.02 の半分。超えるとほぼ白が暗くなり、真っ白との境に硬い縁が出た |
| `matchThr` | `ColorZone.MatchStrengthFloor` | 設計 | EH | MatchStrengthFloor の局所別名 |
| `hueGate` | `ColorZone.ForgivenessHueGate` | 設計 | EH | ForgivenessHueGate の局所別名 |
| `R` | `EnclosedHlRingRadius` | 設計 | EH | EnclosedHlRingRadius の局所別名 |

## `Code/Core/Recolor/PixelProcessor.PaintList.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `PaintChunkInitial` | `256` | 計算 | — | 塗りの並び(混色帯・デコンタミ・無彩のフチ消しの判定が、スレッドごとに積む塗る画素)の最初の大きさ。足りなければ倍にする。速さだけに効き、出力に効かない(0.5.0 の E2・E3) |

## `Code/Core/Recolor/PixelProcessor.MixtureBand.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MixBandRadius` | `2` | 設計 | — | 混色帯の幅（AA の幅）。透明からこの距離以内も面にしない。確かな選択の画素を「素材と白っぽい別のものの混色の輪」として解析へ回すときの、自分より白い側の選ばれていない画素を探す範囲にも使う（`IsBoundaryBandMixture`。2026-12-04〜） |
| `MixSolidStrength` | `DecontaminationInteriorThreshold` | 設計 | — | 確かな選択の下限。デコンタミの内部判定 0.97 と揃えた |
| `MixMinChroma` | `24f` | 設計 | — | α を色度で測れる素材の最小色度。8bit の 1 階調が α の 4% を超えない境 |
| `MixMinSeparation` | `24f` | 設計 | — | 素材と背景の色度の最小差。MixMinChroma と同じ理屈 |
| `MixResidAbs` | `8f` | 不明 | — | 色度の線分からのずれの絶対許容（量子化と雑音のぶん）。8 の記録なし |
| `MixResidFrac` | `0.25f` | 不明 | — | 有彩の面のときに許す向きのずれの比（約 14°）。値を選んだ記録なし |
| `MixHueFrac` | `0.10f` | 設計 | — | 無彩との混色で許す向きのずれ（約 6°）。無彩と混ぜても色相は変わらない理屈 |
| `MixNoiseK` | `2f` | 設計 | — | 素材の色度のばらつき（標準偏差）に掛ける倍率。2σ の慣例 |
| `MixLightAbs` | `24f` | 実測 | — | 明るさの合成式からのずれの許容。陰影の勾配が数 px で 20 階調前後という観察から。整数の和から作る明るさとの差はちょうど 24 に並びうるので、比べる量は 1 演算ごとに float へ丸める（Unity の Mono と .NET で判定が割れないように。2026-11-23） |
| `MixLightFrac` | `0.25f` | 不明 | — | 素材と面の明るさの差に対する許容比。選んだ記録なし |
| `MixFlatChroma` | `12f` | 実測 | — | 面の色度の揃い方と、ほぼ無彩の境。生成り（色度 10 前後）が色づいた観察から。帯成長の候補の色をした確かな選択の画素が面か（面なら素材の面として残す。面でなければ混色の輪の候補）の判定にも同じ式で使う（`IsBoundaryBandMixture`。面の判定を外すと雑音のある素材の境で縁の誤差が 2.36 → 2.75 に悪くなった。2026-12-04） |
| `MixAlphaMin` | `AchromaFringeMinAlpha` | 設計 | — | 素材がほぼ乗っていない被覆率。無彩フチ消しの下限 5% と揃えた |
| `MixAlphaOver` | `0.15f` | 不明 | — | 被覆率が 1＋これを超えたら F は出所でない。選んだ記録なし |
| `MixCoreRangeMargin` | `0.03f` | 不明 | — | 内側の画素の射影の最小値と比べるときの余白。選んだ記録なし |
| `MixAsMaterial` | `2f` | 定義 | — | 被覆率 0..1 の外に置いた「素材そのもの」の印 |
| `FlatYesB` | `1` | 計算 | — | 「面か」の覚え書きの値（はい。0 = まだ調べていない）。番号だけ |
| `FlatNoB` | `2` | 計算 | — | 「面か」の覚え書きの値（いいえ）。番号だけ |
| `MixPaintKeep` | `0` | 計算 | — | 混色帯の塗りの種類の番号（元の色のまま）。番号だけ |
| `MixPaintLocal` | `1` | 計算 | — | 混色帯の塗りの種類の番号（近くの素材色で塗る）。番号だけ |
| `MixPaintZone` | `2` | 計算 | — | 混色帯の塗りの種類の番号（ゾーンの素材色で塗る）。番号だけ |
| `MixPaintMaterial` | `3` | 計算 | — | 混色帯の塗りの種類の番号（塗らない「素材そのもの」の印。段の控えから被覆率を作り直すため。0.5.0 の E1）。番号だけ |
| `MixOther` | `0` | 計算 | — | 混色の判定の番号（どれでもない）。番号だけ |
| `MixMixture` | `1` | 計算 | — | 混色の判定の番号（混色）。番号だけ |
| `MixMaterial` | `2` | 計算 | — | 混色の判定の番号（素材そのもの）。番号だけ |
| `MixBackground` | `3` | 計算 | — | 混色の判定の番号（背景）。番号だけ |
| `MixOver` | `4` | 計算 | — | 混色の判定の番号（被覆率が 1 を超える）。番号だけ |
| `EnclDx` | `{ 1, -1, 0, 0, 1, 1, -1, -1 }` | 定義 | — | 8 近傍の x の向き |
| `EnclDy` | `{ 0, 0, 1, -1, 1, -1, 1, -1 }` | 定義 | — | 8 近傍の y の向き |
| `R` | `MixBandRadius` | 設計 | — | MixBandRadius のローカルな別名 |

## `Code/Core/Recolor/PixelProcessor.PaleGround.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `PaleTakeBelow` | `0.98f` | 量子化 | — | 弱めた割合 κ' がこれ以上なら元の塗りのまま。塗りとの差が 8bit で 1〜数階調にしかならない画素を触らず、並びを短くする |
| `PaleEdgeSpan` | `0.6f` | 実測 | — | 縁の画素（入力に強い縁があり、段差を許す所）の判定: 3×3 の素材の色みの割合 a = t / t_F の幅。開発側 33 被写体で 0.3〜0.7 を掃引し、0.5〜0.7 は正解の中の減・元に無い線がほぼ同じ（台地）、0.4 以下で白い柄の中の淡い陰に段差が戻る（崖）。台地の中ほどを選んだ（2026-12-11） |
| `PaleTintFloor` | `1f` | 量子化 | — | 淡い地の割合 κ = max(0, t_p − (1−α)·t_B⁺) / max(t_p, これ) の分母の下限（8bit の 1 階調）。色み t が 1 階調に満たない画素は色みが有るとも無いとも言えないので、t_p ≤ 0（地のまま、κ = 0）と t_p ≥ 1 階調（κ = 1 − (1−α)·t_B⁺ / t_p）の間を連続につなぐ。t > 0 で対象を切ると、同じ淡い面の中で塗りが 0 と 1 に分かれた（2026-12-12） |
| `PaleRmaxDiv` | `64` | 設計 | — | 地から元の塗りへ戻す歩数 Rmax = 長辺 / 64（4K で 64、2K で 32）。陰の幅がテクスチャの大きさに比例するとみた。開発側 33 被写体（自動調整の後）で Rmax を 16・32・既定・128 に固定して測ると、長いほど正解の外の減（漏れが薄まる）が 38274・60050・82516・96085、元に無い強い線の減りが 2052・2771・2908・3070 と増え、正解の中の減も 599・786・916・1008 と増える。どこにも崖は無く、効き方はなだらか（台地ではなく、届く距離の兼ね合い）。外の減の大半は淡い肌の 1 体なので、手元の顔ぶれに敏感（その 1 体を外すと外の減は 3093〜4413 に縮み、長さによる差は小さい）。既定は中ほど |
| `PaleRmaxMin` | `8` | 設計 | — | Rmax の下限。小さいテクスチャでも数画素の坂で戻す（段差を作らない） |
| `PaleRmaxMax` | `64` | 計算 | — | Rmax の上限。作業の範囲（選択の矩形 ± Rmax）と歩数（1 バイト）を抑える |
| `PaleTile` | `8` | 計算 | — | 候補のある所の近くだけで種と波を扱うためのタイルの一辺。候補までの歩数の下限をタイルごとに持ち、残りの歩数で候補に届かない所へは波を進めない。届く所の結果は変わらないので出力に効かない |
| `chunkLen` | `1024` | 計算 | — | 波の歩数ごとの並列で、並びを分ける 1 つの仕事の画素数（PaleGround.cs）。仕事の数と、1 つの仕事のあいだ同じ所を読み続ける長さの兼ね合いだけで、取り合いの結果（並びの先に積んだ画素が取る）は仕事の分け方に依らないので出力に効かない |
| `PaleTgt` | `1` | 計算 | — | 画素の印（弱める候補）。番号だけ |
| `PaleEdge` | `2` | 計算 | — | 画素の印（縁の画素）。番号だけ |
| `PaleAtt` | `4` | 計算 | — | 画素の印（A の集合: 素材へ縁を通らずにつながる・縁の葉を含む）。番号だけ |
| `PaleSeed` | `8` | 計算 | — | 画素の印（種）。番号だけ |
| `PaleOk` | `32` | 計算 | — | 画素の印（使える: 不透明・除外でない・含めるでない）。番号だけ |
| `PaleEdgeKnown` | `64` | 計算 | — | 画素の印（縁を求めた。縁は要る画素でだけ求める）。番号だけ |
| `PaleNotA` | `128` | 計算 | — | 画素の印（A に入らないと決まった。同じ連結の成分を 2 度訪ねない）。番号だけ |
| `MixPaintSelf` | `4` | 計算 | — | 混色帯の塗りの種類の番号（自分の色の再着色を、元の強さの代わりに倍率で塗る。合成の段が塗る）。番号だけ |
| `MixSelfBase` | `3f` | 定義 | — | 被覆率 0..1 と「素材そのもの」の印 2 の外に置いた、倍率で塗る画素の印（mixAlpha = 3 + 倍率） |

## `Code/Core/Recolor/PixelProcessor.Recolor.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `OklabRemapFullChromaFrac` | `0.35f` | 不明 | — | L 再マップを全量かける彩度比（サンプル比）。効果の検証はあるが値の比較の記録なし |
| `GateStepsMin` | `8f` | 設計 | — | 明度の彩度ゲートが閉から開へ移る幅の、8 bit の階調の数の下限（新しい選択のときだけ）。移る幅がこれより狭いとき、足りない割合だけゲートを開けておくので、1 階調の色の揺れで動く開き具合は 1/8 以下になる。白い布の影を押したとき、完全な灰色の画素だけが明るい線になるのを防ぐ |
| `HighlightSpanMin` | `0.12f` | 実測 | — | 新しい選択で、明るい側を写すときの、サンプルから白までの明度の幅の下限。.08・.1 では、生成りの布の織り目の明るさの差が元の 2 倍を超える(元は 3.9 倍)。.12 より広げるほど、淡い水色が白へ消える所の移りが急になる(.12 で最大の段 31・上限 36) |
| `ResidualSoftLimitFrac` | `2f` | 実測 | — | 1 倍で写す「残りの揺れ」を、素材の彩度のこの倍（ただし無彩の境 AchromaSampleC より狭くしない）で tanh の頭打ちにする。合成の白へ抜ける布の濃い側の残りは素材の彩度の 0.9 倍、範囲に入った別の鮮やかな所は 4〜6 倍だった。1.5・3 でもほぼ同じ数のケースが同じくらい変わり、2 はその中ほど（2026-11-09、淡いクリックの件 3。dev_safe/_spike/pale_residuals） |
| `AnchorIntentQLo` | `0.5f` | 実測 | — | クリックの彩度 ÷ 素材の混色の予想の彩度（q）がこれ以下なら、クリックした色を塗り先に合わせる。別の地味な色をクリックした実物は q 0.36〜0.40 |
| `AnchorIntentQHi` | `0.75f` | 実測 | — | q がこれ以上なら従来どおり素材の代表の色を塗り先に合わせる。合成の白へ抜ける布の淡いクリックは 0.85 以上、手元の白っぽい布 5 件は 0.77〜3.3 |
| `HlWashResidEps` | `0.035f` | 実測 | — | 模様とみなす OkLab 残差。実測で模様 ≥0.033 と色相をずらした光点 ≤0.01 が分かれる |
| `HlWashTintKeepLo` | `0.012f` | 実測 | — | 白寄せを保つ色相弧の上限。実測で鏡面ハイライトの色相弧は ≤0.007 |
| `HlWashTintKeepHi` | `0.024f` | 実測 | — | 元色の保持へ切り替える色相弧。実測で色相をずらした光点は ≥0.023 |
| `HlWashKeepWhiteLo` | `0.15f` | 実測 | — | 元色を全部残す白からの距離。光点の芯が実測 ΔE≈0.135 |
| `HlWashKeepWhiteHi` | `0.25f` | 実測 | — | 元色の保持を 0 にする白からの距離。周りのにじみが実測 ΔE≥0.26 |
| `AnchorStrengthMin` | `0.9f` | 不明 | — | アンカーの統計に使うコアマッチの strength の下限。値を比べた記録なし |
| `AnchorMinPixels` | `100` | 設計 | — | スポイト補正（`HighlightSampleCorrector`）の地色に要る最少画素数。基準色の推定は使わない |
| `AnchorModeHalfBins` | `2` | 設計 | — | 基準の代表 C（窓の中の、重み m² の中央値。m² は整数で (q·q)>>16 と書き、定数の表に載らない。素材の線から離れた画素を面積の割合より軽く数え、二山に分かれる暗い布でも解像度で値が動かない。指数 3 でもほぼ同じ）を取る明るさの窓（累積が届いた段 pBin の前後）の片側のビン数。窓の幅 5 ビン ≈ L 0.02 は「同じ明るさとみなす幅」（2026-10-29 に地色の山の窓として入れた値を引き継いだ） |
| `AnchorMaterialKappa` | `0.25f` | 実測 | — | 基準色の推定で、サンプルと同じ素材の線（原点とサンプルの色を結ぶ線）からの近さの重み m の幅 σ の比例分（σ = κ·\|qs\|·L + 床）。0.25・0.35・0.5 を測り、0.5 は別の素材の混入の回帰（淡い色と濃い色が並ぶ服）が落ち、0.25 が指定色とのずれ最小（2026-11-18） |
| `AnchorMaterialSigmaFloor` | `0.015f` | 実測 | — | 上の σ の床。暗い所で比例分が 0 に近くなっても、8bit の量子化の揺れを素材の線の近くに入れる。0.002・0.0035・0.005・0.007・0.010・0.015 を測った（2026-11-20）。下げるほど指定色とのずれ（自動調整・GT の無い素材）が一方的に悪くなり、0.005 以下では白い布で元に無い線が 1.1〜3.9 倍に増えるので、試作の値のまま。0.015 より大きい側は未掃引。彩度の低いサンプルではこの床が幅のほとんどを決め、真っ白の面も同じ素材に数える（選択に白い面が大きく混ざると基準を採れず、クリックした色に戻る。既知の弱点） |
| `AnchorSampleLMin` | `1e-3f` | 量子化 | — | サンプルの L の下限。真っ黒のサンプルで qs = (a/L, b/L) がゼロ割りにならないための ε |
| `AnchorDensityHalfBins` | `2` | 不明 | — | 基準色の推定で、明るさの 256 段のヒストグラム H を、重み H·Hs（Hs = H を前後このビン数でならしたもの）にするときのならしの半幅。試作の値のまま、感度は未掃引 |
| `AnchorCumulativeFrac` | `0.80` | 実測 | — | 基準の明るさの段 pBin を決める、重み H·Hs の累積の位置。0.70・0.75・0.80・0.85・0.90 を測り、0.75〜0.85 は「目で選んだ基準の幅に入る例の数」（11 例中 9）も指定色とのずれも変わらない台地で、その中ほど（2026-11-19）。切り替えを持たない 1 本の式にした理由は `PixelProcessor.Recolor.cs` のコメント |
| `AnchorWeightScale` | `65536f` | 量子化 | — | 素材の重み m（0〜1）を整数のヒストグラムに入れる倍率。整数の加算にして、画素を足す順・並列の分け方・2 つの経路（画素・色の表）で結果をビット単位で同じにする |
| `AnchorLScale` | `65536f` | 量子化 | — | 基準の明るさの平均を整数で足すための L の倍率（同上。Σq·Lq は 16K でも 2.7e8×65536×65536 ≈ 1.2e18 で long に収まる） |
| `AnchorChromaHistMax` | `0.5f` | 近似 | — | 彩度ヒストグラムの値域。sRGB の OkLab 彩度（約 0.33 まで）を覆う |
| `AnchorCountBudget` | `1 << 21` | 計算 | — | 色ごとの個数を数える配列の合計の上限（8MB）。人数だけが変わり結果は同じ |
| `RecolorMemoSize` | `8192` | 計算 | — | 無彩パスの再着色メモの枠数（2 のべき）。当たり率だけに効く |

## `Code/Core/Selection/PixelProcessor.Selection.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `QuantSmoothLevels` | `1` | 量子化 | QS | 8bit で 1 階調以内の隣だけ平均する（量子化誤差の幅そのもの） |
| `Chunk` | `4096` | 計算 | FH | 穴埋めと境界回復（段 BE）の 2 パス目以降（共通の WriteAndGrowFrontier）の並列の分割単位。書き込みはパスの最後なので出力は不変 |
| `ChromaCeilProtectRadius` | `12` | 実測 | CC | 素材自身の高彩度の帯を守る半径。実測で GT の高彩度画素の 99%+ を覆う幅 |
| `matchThr` | `ColorZone.MatchStrengthFloor` | 設計 | CC | MatchStrengthFloor の局所別名 |
| `matchThr` | `ColorZone.MatchStrengthFloor` | 設計 | EN | MatchStrengthFloor の局所別名 |
| `R` | `ChromaCeilProtectRadius` | 設計 | CC | ChromaCeilProtectRadius の局所別名 |
| `Inf` | `1 << 28` | 量子化 | CC | 距離変換の「無限大」の番兵。どの距離より大きく、+1 しても桁あふれしない |

## `Code/Core/Pipeline/PixelProcessor.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `Ph*` | 11 個 | 計算 | — | 処理時間の計測の段の番号（PhaseCount を含む）。値は計測の表の位置だけ |
| `Sp*` | 30 個 | 計算 | — | 処理時間の計測の小段の番号。値は計測の表の位置だけ |
| `OpaqueAlphaMin` | `PixelRules.OpaqueAlphaMin` | 設計 | — | Foundation の PixelRules.OpaqueAlphaMin の転送役（0.4.0 の 3-4） |
| `SubPhaseCount` | `30` | 計算 | — | 計測の小段の数（Sp* の数） |
| `DecontaminationInteriorThreshold` | `0.97f` | 不明 | — | デコンタミが α 分解しない「内部」の strength 下限。導入時から記録なし |
| `GaussianRadiusPerSigma` | `2.5f` | 近似 | — | ガウス核の打ち切り半径（σ の 2.5 倍、裾の質量は約 1%） |
| `EdgeFeatherBlurMin` | `0.01f` | 量子化 | — | これ以下の σ では核がほぼ単位元になるので、ぼかし 0 とみなす境目 |
| `RecolorMinStrength` | `0.001f` | 量子化 | — | 8bit で 1 階調未満の変化しか生まない強度を読み飛ばす境目 |
| `AchromaWeightActiveMin` | `1e-4f` | 量子化 | — | 無彩パスの重みを 0 とみなす ε |
| `AchromaSampleC` | `0.06f` | 不明 | — | サンプルを無彩とみなす OkLab 彩度の境。値を選んだ記録なし |
| `DecontamInteriorBgFrac` | `0.08f` | 実測 | — | 背景密度がこれ未満なら内部として固める。観察した偽ドナー約 2% と 1px 隙間の 14% の間 |
| `HighlightLMult` | `2.0f` | 設計 | — | 暗い塗り先の明部の上限 tL×2。tL≥0.5 では従来どおりになる値 |
| `MixAlphaPure` | `0.90f` | 不明 | — | これ以上の被覆率は素材そのもの。0.90 の記録なし |
| `MinBand` | `1 << 20` | 計算 | — | 入力の控えを並列に写すときの帯の最小の画素数。小さい画像は 1 本で写す。写すだけなので出力に効かない |
| `Chunk` | `1 << 18` | 計算 | — | 占有率の作業配列を並列に 0 で埋める区間の要素数。小さい画像は 1 本で埋める。0 を書くだけなので出力に効かない |

## `Code/Core/Recolor/PixelProcessor.RecolorStatsStage.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `DownsampledMemberMin` | `0.5f` | 設計 | — | 操作中のプレビューだけ。元の解像度の強さを平均で縮めた画素を、成分の地図で選ばれた画素と数える下限（過半）。確定の 0.05 のままでは、細い境を挟んだ部品がつながり、無彩の面が確定より暗くなった。0.25・0.5・0.75 で結果はほぼ同じ（2026-12-22） |

## `Code/Core/Recolor/PixelProcessor.ComponentJoin.cs`

布に描いた文字や模様の輪の中を、まわりの布と同じ成分にする所（`docs/pipeline-stages.md` の R3）。過半・色の続き・縁のにじみの幅は、`RegionMap` の値（`DefaultStepMax`・`MixtureWindowRadius`）を使う。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `Block` | `256` | 計算 | — | 縦の走査を分ける帯の列の数。速さだけに効き、結果は変わらない |

## `Code/Core/Recolor/PixelProcessor.ComposeStage.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ClaimedFlagThreshold` | `0.001f` | 量子化 | — | 無彩のフチ消しが「上位ゾーン（と同じゾーンの合成）が占有した」とみなす占有率。もとは CleanAchromaFringe の直書きの 0.001f（2026-11-08 に、ゾーンが 1 つのときの占有の印と共有するため名前を付けた）。RecolorMinStrength と同じく 8bit で 1 階調未満の境目 |
| `TintSlots` | `4096` | 近似 | — | 色移りの升の塗り替えの差の控え(スレッドごと)の大きさ(2 の冪)。衝突したら計算し直して上書きするだけなので、結果には効かない(速さだけ) |

## `Code/Core/Recolor/PixelProcessor.SheetPaddingStage.cs`

塗らずに残した台紙のうち、塗った所のすぐまわりに、同じ塗り方を続ける段（塗り足し。`docs/pipeline-stages.md` の R7）。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `PaddingShare` | `256` | 設計 | — | 塗り足しの幅 = 画像の長い方の辺 / この値（4096 で 16 画素）。絵の全体を 1024 画素ほどに縮めて見るとき、描画はもう 1 段粗い縮小（512）も混ぜて読むので、その段の 2 画素ぶん。島どうしの間隔を辺の 1/128 にする、テクスチャの塗り足しのよくある目安の、片側の分でもある。UV の分かる髪の絵（1024）で、縁の外の色がにじむ画素は、1/2・1/4 に縮めたとき、塗り足し無しで 3.4%・7.3%、1/512 で 0.9%・2.7%、1/256 で 0.1%・0.2%。1/128 では、部品が太って見える |
| `PaddingBandRows` | `128` | 計算 | — | 塗り足しの判定を並列に回すときの、1 つの仕事が受け持つ行の数。出力に効かない |
| `Far` | `byte.MaxValue` | 定義 | — | 縦の相手が、塗り足しの幅の中に無い印（幅は、いちばん大きい 16384 の絵でも 64 なので、ぶつからない） |

## `Code/Core/Recolor/PixelProcessor.AchromaFringeStage.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `fm` | `AchromaFringeExclusionMargin` | 設計 | — | 無彩フチ消しが読む範囲（照合半径＋背景窓）の局所別名 |

## `Code/Core/Editing/PaintHereNarrowing.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `PaintHereNearColor` | `0.16f` | 実測 | — | 右クリック「ここも塗る」(粒度 自動)で範囲を押した所の色に近い画素へ絞るとき(`PaintHereNarrowing`。押した所が塗れていたとき、または押した色が足す画素の少数派のとき。2026-11-23 に `SamMaskRefine.Foreign.cs` から移した)に、範囲のうち押した所(5×5 の中央値)と同じ色とみなす色味の幅(OkLab の a・b 平面の距離。`KeepNearClickColor` の楕円の短い軸。2026-11-22 ユーザー判断: 黒い文字の上で押しても色の違う下地は塗らない)。`ForeignNearColor` とは目的が違う。開発側 33 被写体で自動調整のクリックと同じ点(もう塗れている所)を右クリックする入口で、明るさの幅 0.36 のとき 0.12・0.16・0.24 を掃引: アバター平均の design IoU 0.7624・0.7622・0.7621(差 0.0003 以内の台地。0.16 はその中ほど)、絞らない今の版から床(SELECTION_SLACK)を割る件はどれも 0(dev_safe/_spike/test_validity/paint_here_color/sweep2 の P1・P2) |
| `PaintHereNearLightness` | `0.36f` | 実測 | — | 同じく、同じ色とみなす明るさの幅(OkLab の L の差。楕円の長い軸。判定は (dL/0.36)² + (da²+db²)/0.16² ≤ 1)。陰影は主に明るさで付くので色味より広く、白地の黒い文字(明るさの差約 0.7)は外れる有限の値。同じ入口で色味 0.16 のとき L 0.16・0.24・0.36・0.48・無制限を掃引: アバター平均の design IoU 0.7653・0.7638・0.7622・0.7614・0.7567(絞らない今の版 0.7552)。最良は 0.16 で、台地(最良から 0.003 以内)は 0.16〜0.24 だが、どちらも絞らない今の版から床を 2 件割る(星柄の布の明るい雲 −0.025・白い裏地 −0.071)ので選ばなかった。0.36 は床を割る件 0・今の版より悪くなる件 2(幅は小さい)・合計もアバター平均も今の版より上で、最良からアバター平均で 0.0031 下(台地のすぐ外)。境の両側は混ざる: 明るさの幅を広げると、星柄の布(0.969 → 0.994)・白い裏地(0.297 → 0.368)が良くなり、金属の縁(0.818 → 0.594)・瞳(0.948 → 0.912)・上着(0.935 → 0.895)が悪くなる。アバターを 1 体ずつ外すと(LOAO)、最良は 9 通りのうち 8 通りで 0.16、1 通りで 0.36(手元の顔ぶれに敏感)。塗れている所を押すのは稀な操作で、ここで守りたいのは「色の違う所を足さない」(契約 test_paint_here_near_color)ことなので、今の版より悪くする件を出さない側に置いた。新しい被写体で外れたら最初に疑う先 |
| `ReadChunk` | `1 << 16` | 計算 | — | 範囲の画素の選択の強さを 1 回に読む数(管理配列の大きさを画素数に依らず抑える)。出力は変えない |

## `Code/Core/Selection/Regions/RegionMap.cs`

T5（選択の再設計）の L1。0.5.0 の作り直しで移した（段 A）。新しい選択のゾーン（`ColorZone.UsesMaterialSelection`）だけで効く。値と根拠は T5 の枝（b5ed3711）のまま。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `DefaultStepMax` | `12` | 実測 | — | 隣をつなぐ差の上限。T5 の P0 の掃引（開発 33 被写体）で 3〜20 は領域の上限がほぼ同じ台地。その中ほど。テクスチャの統計から決める案は、台地が広いので要らなかった（dev_safe `docs/t5_p0_regions.md`）。濃さの違う 2 色で塗り分けた背景を、どちらも台紙とみる色の差の上限にも使う（`TonesOnRim`・`ToneAhead`） |
| `DefaultSoftStepMax` | `12` | 実測 | — | 辺を「なだらかな接触」と数える色の差の上限(`StepMax` から役で分けた。値は同じ)。接触の判定は 3〜48 で敏感なので領域の作り方とは別の定数にした。領域を作る側の `DefaultStepMax` は 6〜48 で領域の不純度がほぼ平ら(0.172〜0.173%)で効かない |
| `DefaultWidthMax` | `16` | 実測 | — | 領域の中の色の幅の上限。同じ掃引で 8〜24 が台地（平均 0.988〜0.990）、32 から下がり始め、上限なしは 0.77。分かれすぎは判断の単位が増えるだけで飲み込みは直せないので、台地の低い側 |
| `DefaultMinArea` | `4` | 実測 | — | これより小さい塊を縁や点とみなす。同じ掃引で 2〜16 が台地。1 にすると領域が桁で増える |
| `MixtureWindowRadius` | `2` | 設計 | — | 混色の相手を探す窓の半径。縁のにじみは 1〜3 画素。台紙の色から、くっきり始まるか、なだらかに始まるかを見る幅（`StartsGently`）と、台紙の輪郭の外側を見る幅の下限（`SeenReach`）にも使う |
| `MixtureResidualMax` | `8` | 設計 | — | 2 色を結ぶ線分からのずれの許容（RGB）。量子化と圧縮の揺れの分。ぼけた小さい点を囲む地が、どこも同じ色かの幅にも使う（`IsSameGround`）。掃引していない（P1 で測る） |
| `MixtureEndsMin` | `24` | 設計 | — | 両端の色がこれより近いと、混色と揺れを区別できない。掃引していない（P1 で測る） |
| `MaxMixtureCandidates` | `4` | 近似 | — | 窓の中で見る領域の数の上限。5×5 の窓に 5 つ以上の大きな領域が入ることはまれ |
| `InitialBits` | `12` | 量子化 | — | 隣接の表のハッシュの最初の大きさ（2 の冪）。足りなければ広げるので結果には効かない |
| `BackgroundStep` | `1` | 量子化 | — | 背景(UV の余白)の面を作るとき、隣り合う画素の各チャンネルの差がこの階調以内なら同じ面とする。8 bit の 1 階調で、色のしきいではない(ほかの決め方は 0 画素の差か、量子化の揺れを超える差になり、どちらも根拠が無い)。台紙の色からなだらかに始まるか（`StartsGently`）・1 階調ずつ続いて輪郭が無いか（`HasNoOutline`）・1 色の面がくっきり塗り分けてあるか（`KeepCrisp`）を見る差にも使う |
| `GroundNoise` | `2 * BackgroundStep` | 量子化 | — | 塗りつぶしの地の雑音の幅（各チャンネルの差）。画像の 4 辺に届く面が、余白か、端まで描かれた部品かを分けるとき、いちばん多い色からこの差以内を地とみる。1 階調ずつでつながる雑音は 3 階調にわたり、いちばん多い色がその端のこともあるので 2 階調。測った 51 枚で、地の輪郭のうち同じ面のほかの画素へなだらかに続く割合は、余白で 0〜.13・部品で .48〜.99。±1〜±4 のどれでも分かれ方は同じ。平らに塗った同じ色の部品の扱いをそろえるとき（`AgreeOnFlatColors`）の、同じ色とみなす差も同じ値。平らな面の代表色は、ぼけた縁の画素の分だけ揺れるので、1 階調では同じ色の部品どうしが別の色になった。余白の面のうち、塗らない余白とみる所（`RegionMap.Background`）も同じ幅で決める。その先は、余白へ消える布の端とみる。その面の中の平らな布とみる差の下限（`IsClothOnMargin`。地の雑音と「同じ色」の幅を合わせた 2 倍）と、余白の地との縁で割合が 0 になる所（`EdgeSlope`）にも使う |
| `NoColor` | `-1` | 定義 | — | 透明な塗りつぶしの色が無いことを表す値（色を詰めた整数は 0 以上なので、どの色とも違う） |
| `LabelBandMinRows` | `32` | 計算 | — | 同色の塊のラベル付けを行の帯に分けて並列にするときの、1 つの帯の行数の下限。帯の分け方は出力に効かない（`--regionselftest` で並列度 1 と 6 の地図が一致することを確かめている） |
| `FlatChunk` | `1 << 12` | 計算 | — | 同色の塊と、塊の間の辺を並列に見るときの、1 スレッドが 1 回に受け持つ数。分け方は出力に効かない（背景の面の根は面の中でいちばん小さい番号で、つなぐ順に依らない） |
| `MixInterior` | `0` | 定義 | — | 画素の種類の値（領域の内側） |
| `MixThin` | `1` | 定義 | — | 画素の種類の値（混色でない小さな塊）。128 以上は被覆率 |
| `MixCoverageMin` | `128` | 定義 | — | `Mix` の値の下限: 128 以上は被覆率（値 / 255）、128 未満は `MixInterior`・`MixThin` などの印。値の取り方の規約で、画素の被覆率は 128〜255 に切り上げて持つ |
| `MajorityShare` | `0.5f` | 設計 | — | 過半（半分以上を多数の側と見る）。混色の画素をどちらの領域へ割り当てるか（被覆率が高い側）・領域の半分以上が AI 提案の中か・面（`FaceMap`）をつなぐのに要るなだらかな境の割合・面の中でそろえる側・明度の谷の両側が同じ面で続いているか・同じ色の片を足す段で、その色や片の画素の過半が当てはまるか・4 辺に届く面の地の輪郭が、なだらかに続くか（続くなら余白でなく部品）・透明な画素の塗りつぶしの色（透明な画素の過半を占める色）・押した所の色の過半が塗った色か・色移りの升を伝う接触が、なだらかか・余白の地へ消える所で、面の過半を占める布の地か（`IsMostOfFace`）と、地から色が続くグラデーションか（`FadesFrom`）と、その縁で割合が 1 になる所の下限（`EdgeSlope`。地から平均の色までの半ば）、・ぼけた小さい点の色が、布と地のどちらに近いか・その点のいちばん近い柄が塗られているか・台紙の輪郭の過半が見えるか・台紙が画像のふちの過半を占めるか・台紙ごと塗る絵か（`MayBeGroundOfCloth`）・塗らない部品のぼけや縁か（`SkipBlurOfOthers`・`SkipEdgesOfOthers`）・2 色の台紙の切れ端か（`AddToneEdges`）・台紙へ消える布の端か（`IsEndOfCloth`。領域の差し渡しとの比べ）、で同じ意味に使う（以前は 0.5 の直書きが 4 か所）。掃引していない（過半という意味の値で、動かす対象ではない） |
| `Pending` | `-2` | 定義 | — | 割り当て待ちの画素の印（領域の番号は正、透明は 0） |
| `InFrontier` | `-3` | 定義 | — | 次に割り当てる順番が来ている画素の印 |

## `Code/Core/Selection/Regions/RegionMap.Sheet.cs`

`RegionMap.cs` と同じクラスの続き。台紙（部品の後ろに見える、何も描いていない面）を見分ける所。押した布と同じ色の台紙がある絵でだけ、塗る所を変える（`docs/pipeline-stages.md` の「台紙」）。
掃引は、台紙のある絵（開発の被写体と市販の素材。22 枚・押す所 1 か所ずつ）で、塗った所が既定の値からどれだけ動くかを見た（dev_safe `_spike/seen_boundary_2026-12-31/sweep.py`）。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `SheetSeenStep` | `6` | 実測 | — | 目で見て境と分かる色の差（階調）。台紙の輪郭のうち、見える所の割合を数えるのと、台紙から見分けの付かない所を布と台紙に分けるのに使う。掃引で 3〜9 は同じ答え（違いは画像の 0.5% まで）、10 で 1 枚が台紙ごと塗るようになる。その中ほど |
| `SheetSeenReach` | `512` | 設計 | — | 輪郭の外側で色の差を探す幅 = 画像の長い方の辺 / この値（4096 で 8 画素）。絵の全体を画面に収めて見るときの 1〜2 画素に当たる。掃引で 256〜768 は同じ答え（違いは画像の 0.4% まで） |
| `WideFlatShare` | `2e-4` | 実測 | — | 広い 1 色の塊とみる、見える画素に対する割合の下限。台紙の候補と、平塗りの絵かどうかを見るのに使う。掃引で 5e-5〜4e-4 は同じ答え |
| `SheetEnclosedShare` | `0.75f` | 実測 | — | 部品に囲まれた塊を、部品の穴（台紙）とみるのに要る、すぐそばで見える輪郭の割合。すぐそば = 縁のにじみの幅（`MixtureWindowRadius`）と見る幅（`SheetSeenReach`）の真ん中（4096 で 5 画素）。画像のふちに届く塊は過半（`MajorityShare`）でよいが、囲まれた塊は、布の中の、背景と同じくらい明るい所のことがある（陰がなだらかに消えていくので、すぐそばでは見えない）。41 枚の囲まれた塊 409 個で、部品の穴は 0.77 以上、布の中の塊は 0.52 以下（UV の分かる物では 0.25 以下）で、0.53〜0.76 は同じ答え。見る幅の全部で測っていたときは、白い布の袖口（左右に線・上下になだらかな陰）が 0.77〜0.90 になり、真ん中が抜けた |
| `SheetFaceShare` | `128` | 実測 | — | 台紙に載った物を、面とみる太さの下限（画像の長い辺 / この値。塗り足しの幅の 2 倍）。これより細い物は、線（刺しゅう・柄・縫い目）とみる。96〜256 で、28 枚の答えが変わらない。線で囲まれた中を切り離す段（`RegionMap.LineReach`）も同じ値を使う（線の太さと、ふさぐ切れ目の上限） |
| `AllSides` | `15` | 定義 | — | 画像の 4 辺に届いた印（辺ごとに 1 ビット）がそろった値 |

## `Code/Core/Selection/Regions/RegionMap.LineGaps.cs`

`RegionMap.cs` と同じクラスの続き。輪郭の線に開いた切れ目をふさいで、線で囲まれた中を台紙から切り離す所。線の太さと、ふさぐ切れ目の上限は `SheetFaceShare`（上の `RegionMap.Sheet.cs`）。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MostWideFlats` | `(int)(1 / WideFlatShare) + 1` | 定義 | — | 広い塊の数の上限（1 つの広さの下限 `WideFlatShare` から決まる）。離した面の分の配列の余白 |
| `Band` | `64` | 設計 | — | ふくらませる計算を分ける帯の行の数。速さだけに効き、結果は変わらない |

## `Code/Core/Masks/ClothAreaCodec.cs`

布の場所（メッシュの UV の島の中）の、保存の書き方。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MaxSide` | `8192` | 設計 | — | 書ける一辺の上限。いろかが元の解像度で処理する上限と同じ。超える絵では、この寸法へ縮めた布の場所を持つ |
| `Format` | `1` | 定義 | — | 形式の番号 |
| `HeaderBytes` | `5` | 定義 | — | 先頭の、形式の番号・幅・高さの大きさ |
| `MaxMove` | `63` | 定義 | — | 1 バイト（ジグザグ）で書ける、境の動きの最大 |
| `MatchReach` | `8` | 計算 | — | 前の行の境と対応づける距離。大きさだけに効き、読んだ結果は変わらない |
| `MaxBodyBytes` | `256 << 20` | 計算 | — | 展開した後の量の上限。壊れた文字列が大きなメモリを取らないように |

## `Code/Core/Uv/UvIslands.cs`

メッシュの三角形を、布の場所のマスクへ描く所。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MaxTiles` | `64` | 設計 | — | 1 つの三角形が覆ってよい 0〜1 のマスの数。超えるのは壊れた UV か、何十回もくり返して貼る面で、描くと絵の全部が布になる |
| `MinDoubleArea` | `1e-6` | 量子化 | — | これ以下の面積（画素² の 2 倍）の三角形は、つぶれているとみて描かない |
| `CancelCheckInterval` | `1024` | 計算 | — | 取り消しを見る間隔（三角形の数）。結果は変わらない |

## `Code/Core/Selection/Regions/BareGround.cs`

メッシュの UV の島（布の場所）が分かる絵で、島の外の背景を見分ける所（`docs/pipeline-stages.md` の「布の場所」）。背景とみなす色の差・広さの下限・過半は、`RegionMap.Sheet.cs` と `RegionMap.cs` の値（`SheetSeenStep`・`WideFlatShare`・`DefaultStepMax`・`MajorityShare`）を使う。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `GutterShare` | `64` | 実測 | — | 島のまわり（作者の塗り足し・縁のぼけや陰）とみる幅 = 画像の長い辺 / この値（4096 で 64 画素）。塗り足しだけなら 1/256〜1/128 だが、縁のぼけや陰はその外まで続く。掃引（UV の分かる 54 枚、1/128・1/96・1/64・1/48・1/32）では、島の外の「元の絵に無い境」が 43,252〜43,519 組、残る点が 2,821〜3,063 画素で、島の中は変わらない（台地の中ほどを取った。2027-01-02。縁をたどる距離を縮める前の版）。面はまるごと・ぼけはたどって島に合わせる（`BareGround.Around.cs`）ので、幅はほとんど効かない |
| `Block` | `256` | 計算 | — | 縦の走査を分ける帯の列の数。速さだけに効き、結果は変わらない |

## `Code/Core/Selection/Regions/BorderCut.cs`

輪郭の切れ目を、切り口がいちばん短くなる所で閉じる計算（最小カット）。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `WeightMax` | `int.MaxValue / 2` | 量子化 | — | つながりの重みの上限。流し切ると、逆向きに流せる量は両向きの重みの和になるので、その和が int に収まる大きさ（実際の重みは、画素の数の数倍まで） |

## `Code/Core/Selection/Material/MaterialMap.cs`

T5 の L2。新しい選択のゾーン（`ColorZone.UsesMaterialSelection`）だけで効く。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `PlaneChromaScale` | `0.01` | 実測 | — | 色の平面の半径を縮める幅。T5 の P1 の掃引（開発 33 被写体）で 0.0075〜0.015 が台地。アバターを 1 体ずつ外して選び直しても同じ値（dev_safe `docs/t5_p0_regions.md`） |
| `PlaneLightFloor` | `0.1` | 設計 | — | 明度で割るときの下限。黒の近くの量子化で (a, b) / L が暴れないように。0.05〜0.2 で結果はほぼ同じ |
| `PlaneBandwidth` | `0.3` | 実測 | — | 色の平面の分布のぼかしの幅。同じ掃引で 0.2〜0.3 が台地。アバターを外して選び直しても同じ値 |
| `PlaneCell` | `0.05` | 近似 | — | 色の平面のマスの大きさ。ぼかしの幅より十分小さい |
| `PlaneSide` | `(int)(PlaneExtent * 2.0 / PlaneCell) + 1` | 定義 | — | 色の平面の 1 辺のマスの数（181） |
| `PlaneExtent` | `4.5` | 計算 | — | 色の平面の端。半径は log(1 + r / 0.01) で r = 1 でも 4.6 程度 |
| `LightBins` | `128` | 近似 | — | 明度の分布のマスの数 |
| `LightBandwidth` | `0.03` | 実測 | — | 明度の分布のぼかしの幅。同じ掃引で 0.02〜0.05 が台地 |
| `LightValleyRatio` | `0.3` | 実測 | — | 明度の谷で素材と面（`FaceMap.cs`）を分ける深さ。素材は同じ掃引で 0.2〜0.5 が台地。隣り合う山を谷の浅い方から順につなぎ、つながらずに残った谷だけで分ける（つないだ後の山の低い方との比で見るので、大きな 2 つの山の間に小さな山があっても分かれる） |
| `LightGradientShare` | `0.5` | 設計 | — | 面（`FaceMap.cs`）だけの条件。明度の谷が深くても、谷の間（分布の高さが、谷の底から低い方の山までの `LightValleyRatio` に届かない明度）の画素が、両側の少ない方の半分以上あれば、ぼけた輪郭ではなく 1 つの階調とみなして分けない。手元のテクスチャの面の谷 335 か所のうち、小さい側が 25 万画素以上の所はどれも 0.41 以下。0.5 を超えるのは 10 か所で、いちばん大きい所で 20 万画素（移り変わりの広い灰と、髪・スカートの小さな面）。効くのは、両端が平らで中ほどがなだらかに移る絵（合成の布では、移りの長さに比例して 0 から 2 まで増える）。細い部品では、ぼけた輪郭の画素だけで半分を超えて、つながることがある（部品の幅がぼけの 1.5 倍ほどより細いとき） |
| `SoftMergeContact` | `0.25` | 実測 | — | 白・灰・黒に近い素材と、その影をまとめる、なだらかな接触の割合。同じ掃引で 0.2〜0.3 が台地（影らしい組だけに絞る前の掃引）。つまみを上げたときは、この割合と影らしさの敷居がどちらも 1 / 倍率 に下がる。塗る領域と塗らない領域が、元の絵では見えない境（隣との差が `BackgroundStep` 以下の辺。`RegionAdjacency.UnseenContact`）で直接つながっているとみる、接触の割合にも使う（`AddUnseenFade`・`AddRamps`） |
| `SoftMergeNeutralRadius` | `0.75` | 実測 | — | 白・灰・黒に近いとみなす色の平面の半径（C/L で 0.011 くらい）。同じ掃引で 0.3〜1.0 が台地。上限なしだと、灰色の靴と黒い布のような、影ではない明暗の組がまとまる |
| `ShadeLightRatio` | `0.5` | 実測 | — | 色のある素材の明暗を 1 つにまとめる、明度の比（暗い方 / 明るい方）の下限。手元の 253 枚から、色の平面での離れ方が `PlaneBandwidth` 以下の隣り合う組を集め、数字を見せずに絵だけで 2 人が「一緒に塗ってほしいか」を答えた。0.5 以上は 塗って 12・どちらでも 7・だめ 4、0.5 未満は 0・1・18（クリーム色と炭色のズボンなど）。0.6 では 塗って 11・どちらでも 7・だめ 3。白・灰・黒に近い素材とその影をまとめるときは、影の深さの上限（明度の差が 1 − この値まで。白い布の影は、明度で半分まで）に使う。無いと、紺の地と、ぼけて接する白い布が 1 つの素材になる。比で見ると、黒い布のわずかな濃淡まで別の素材に分かれる |
| `KernelTruncate` | `4.0` | 近似 | — | ぼかしの窓の半径（幅の 4 倍で十分小さい） |
| `SoftEdgesMin` | `1` | 設計 | — | なだらかな接触と見るのに要る、なだらかな辺（隣の差が `StepMax` 以下）の本数の下限。1 本でもあればある。芯の段（`KeepCoreAndSoftlyJoined`）・色移りの升のかたまりを分ける所（`SoftPieces`）・残った領域を片にまとめる所（`FaceMap.SameColorLeftovers`）で使う。ほかの段の「なだらかな接触」は割合で決める（`GlintSoftContact`・`SoftMergeContact`）ので定義が違う。掃引していない |

## `Code/Core/Selection/Material/MaterialMap.Sample.cs`

`MaterialMap.cs` と同じクラスの続き。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `AnchorArea` | `64` | 実測 | — | これより小さい領域を縁や点とみなし、地色へ移す。同じ掃引で 16〜1024 で結果はほぼ同じ。平らに塗った同じ色の部品の扱いをそろえるときも、これより小さい領域は縁や点なので数えない |
| `AnchorNear` | `0.05` | 設計 | — | 地色へ移るときの「色の近い隣」の距離 |
| `AnchorHops` | `3` | 近似 | — | 地色へ移る回数の上限 |
| `SampleOnMaterial` | `0.03` | 設計 | — | スポイト色がその素材の色と言える距離（目で近いと見える幅） |

## `Code/Core/Selection/Material/MaterialMap.Select.cs`

`MaterialMap.cs` と同じクラスの続き。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `GlintContact` | `0.3` | 実測 | — | ツヤとして足す領域の、境界のうち選んだ領域との接触の割合。掃引で 0.2〜0.4 が台地（明部の再現率 0.72〜0.74） |
| `GlintArea` | `1e-4` | 実測 | — | ツヤとして足す領域の面積の上限（見える画素に対する割合）。3e-5 で明部 0.68、2e-4 以上で明部は 0.75 で頭打ちのまま別の部品が入り始める（開発 −0.002、巻き込みが増える） |
| `GlintTinyArea` | `3e-5` | 実測 | — | 境目のはっきりした領域でも足す面積の上限。明部の再現率と、小さな白い部品の巻き込みのトレードオフ（1e-5 で明部 0.67・白い部品のある布 0.77、3e-5 で 0.70・0.74、制限なしで 0.735・0.70）。開発クリックが最大になる所を選んだ。ぼけた小さい点とみなす大きさの上限にも使う（`AddBlurredDots`） |
| `GlintSoftContact` | `0.3` | 実測 | — | ツヤと見なす、選んだ領域との接触のうちなだらかな接触の割合。0.1〜0.5 で明部 ±0.01 の台地。素材をまとめる `SoftMergeContact`(0.25)へ揃える案(R13 の V1)は、汎化の数字は動かないが、右クリックで含めた後の金の布が 0.96 → 0.34(塗る画素 3 倍)へ広がるので採らない |
| `GlintChromaMargin` | `0.02` | 実測 | — | 接している選択の領域より彩度が高くてもよい余裕。0.005〜0.04 で開発 ±0.001 の台地（台地の中ほど） |
| `GlintHueMargin` | `0.04` | 実測 | — | ツヤとして足す領域の色みが、接している選択の領域の色みと無彩を結ぶ線（布の色に白い光が混ざった色）から外れてよい余裕（OkLab の a・b）。色のついた光（星空の布の紫の星など）のための幅。市販の素材の印 80 件と実物 315 件の掃引で 0.03〜0.06 が台地（壊れた点 0・正解つきの一致は動かない）。0.02 では色のついた星が点になって残る |
| `GlintPasses` | `3` | 近似 | — | ツヤを足すくり返しの回数。ツヤの外側から白い芯へ届かせる。2 で明部 0.731、6 で 0.738 |
| `ToleranceStandard` | `ZonesJsonDefaults.Tolerance` | 設計 | — | つまみ（許容範囲）の既定。これ以下は狭め、これより上は広げる（広げる量の割合 s = (広さ − 既定) / (1 − 既定)）。利用者の設定の既定値（台帳の対象外の `ZonesJsonDefaults`）と同じ値で、これを動かすと「つまみを上げたとき」の動きが全部動く。以前は 0.2 の参照が名前なしで 2 か所にあった |

## `Code/Core/Selection/Material/MaterialMap.Sheet.cs`

`MaterialMap.cs` と同じクラスの続き。押した布と同じ色の台紙を、塗らない所。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `SheetClothWeight` | `4` | 設計 | — | 台紙から見分けの付かない所を、布と台紙に分けるときの、見える布との境を切る重み（台紙との境は 1）。布の側へ寄せるのは、塗り残した穴は、余分に塗った縁より目立つから。掃引で 2〜12 は同じ答え、1 では塗り残しが出る |
| `SheetGuessShare` | `0.025f` | 実測 | — | 台紙との境のうち、輪郭の切れ目を推測で閉じた所（両側がちょうど同じ色）の割合が、これより多ければ、台紙ごと塗る。画像の上ではきれいに分かれて見えても、メッシュに貼ると、推測の外れた所が穴になる。穴の開いた 3 枚（薄い肌 2 枚・包帯）は 4.0% 以上、きれいに分かれた絵はどれも 1.75% 以下。掃引で 0.0175〜0.04 は同じ答えで、両側（0.015・0.045）で 1 枚ずつ答えが変わる。その中ほど |
| `SheetObjectShare` | `0.2f` | 実測 | — | 台紙に載った物（ひと続きの絵）のうち、塗る色の広さがこの割合より少ない物は、その色の布とみない（ほかの色の物の縁・刺しゅうのすき間）。人が境を言えない絵では 0.02・0.08、言える絵では 0.37 以上（背景を外した 28 枚。言える絵の外れが 1 枚 0.07） |
| `SheetInsideShare` | `0.1f` | 実測 | — | 台紙と同じ色の囲まれた面が、塗る布のこの割合より広ければ、台紙の色は布の地の色でもあるとみる（刺しゅうの輪・格子の目の中に見える地）。人が境を言えない絵では 0.28・1.9、言える絵では 0.08 以下（同じ 28 枚。外れが 1 枚 0.52） |

## `Code/Core/Selection/Material/MaterialMap.Tube.cs`

`MaterialMap.cs` と同じクラスの続き。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `TubeMinEvidence` | `64.0` | 設計 | — | 管を作るのに要る AI 提案の中の面積。`AnchorArea` と揃える |
| `TubeSegments` | `4` | 近似 | — | 管の折れ線の区間の数（地色・影・明部を表せる数） |
| `TubeQuantile` | `0.95` | 設計 | — | 管の幅と明度の範囲を測る分位（提案に見えた分と、管に加えた領域の全部の、どちらでも）。縁に混じる少数の色を入れない |
| `TubeWidthScale` | `1.5` | 実測 | — | 管の幅の倍率。同じ掃引で 1〜5 で開発クリック ±0.002 の台地 |
| `TubeWidthFloor` | `0.02` | 実測 | — | 管の幅の下限。0.04 にすると少し下がる。平塗りの素材で幅が 0 にならないように。管の配列には測った幅のまま持ち、下限は判定のときに掛ける。証拠で足す段の無彩の守り(`AddEvidenceInTube`。管に色があるかの下限)にも使う |
| `TubeHueScale` | `1.25` | 定義 | — | 色相の向きだけで測った外れを、向きを分けずに測った外れと同じ物差しにそろえる倍率。どの向きにも同じだけ揺れる色で、外れの 95% 点（`TubeQuantile`）の比 √(−2 ln 0.05) / 1.96 = 1.249。倍率 `TubeWidthScale` は向きを分けない外れで決めたので、これを掛けないと、色相の揺れが元からある布で芯が細くなる（1.0 では、紺のスカートを押したとき、ほぼ同じ色の 2 つの布の片方だけが塗られなくなった。2026-12-30） |
| `TubeGuard` | `1e-3` | 量子化 | — | ゼロ割りを避ける小さな値 |
| `TubeLightMargin` | `0.15` | 実測 | — | 管の明度の範囲の余白。同じ掃引で 0.13〜0.2 が台地。選んだ素材を絞る段（`ApplyTube`）は明度の範囲を見ないので、効くのは、ほかの素材を提案の証拠で足すとき（`AddEvidenceInTube`）と、つまみで広げるとき |
| `TubeChromaShare` | `0.4` | 実測 | — | 管の幅を線の彩度に比例して広げる割合。彩度の高い素材は (a, b) の揺れも大きい。掃引で 0.35〜0.5 が台地（0.6 から別の部品が入り始める） |
| `TubeSeenLightMargin` | `0.08` | 実測 | — | 管の芯(AI 提案が直接支える範囲)の明度の余白。提案が見た明度(分位)からこの余白の外は、選んだ所からなだらかにつながる分だけ選ぶ。掃引で 0.05〜0.12 が退行床の違反 0 の台地（0.03 は濃い色の素材の影で違反 2）。その中ほど |
| `TubeHueFloor` | `0.01` | 実測 | — | 管の芯の、色相の向き（線の (a, b) に直角）の幅の下限。芯の幅は、提案から測った、同じ向きの外れの幅（2026-12-30 までは、向きを分けない幅）で、平塗りで幅が 0 に近い素材のための下限。掃引で 0.005〜0.015 が違反 0 の台地（0.0025 で違反 2、0 で 18）。その中ほど。等方の幅（`TubeWidthFloor`・`TubeChromaShare`）を狭めると別の素材が下がるので、狭めるのは色相の向きだけ |
| `SpreadMajority` | `0.5` | 設計 | — | 提案の外へ色で広げる条件。管に入る・選んだ素材の外のある色(8bit)の被覆(提案の中の画素 / 管に入るその色の全画素)が、提案が選んだ素材を見た割合のこの倍以上のときだけ、その色を広げてよい色にする。その色の過半がクリックした物に属するときだけ広げる。汎化 198 件の掃引で 0.25〜0.5 は同じ結果・違反 0、1.0 で効きが半分、つながりの条件を外すと別の部品へ漏れる |

## `Code/Core/Selection/Material/MaterialMap.Tint.cs`

`MaterialMap.cs` と同じクラスの続き。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `RegionsPerChunk` | `1024` | 設計 | — | 領域を並列に回すとき、1 つの仕事が受け持つ数。分け方だけで、出力には効かない |
| `TintLengthMin` | `16.0` | 実測 | — | 色移りの島の色みの長さ(F⊥)の下限(RGB の階調)。領域の色の幅の上限 `WidthMax` と同じ値を役ごとに分けた(出力は同じ)。領域の幅の上限 16 が台地 4〜24 なので、その中ほど。島の色みが短い=ほぼ無彩の島は色移りと見ない。選んだ領域からなだらかに続く淡い所（`AddSoftTint`）にも同じ下限を使う |
| `TintHueSlope` | `0.35` | 実測 | — | 色移りの領域の、線からの残差が混色と言える幅（`MixtureResidualMax`）を超えるとき、線に沿った長さに対して許す割合（色みの向きのずれで約 20 度）。淡い色は色みの長さが短く、残差の幅だけで見ると、どの色相でも線の上になる。使っていなかった市販の素材 60 枚の間違いの掃引で 0.25〜0.5 が台地（0.7 でフリルの桃色の線が戻る）。印 80 件・実物 315 件は、どの値でも悪くならない |
| `TintLineWidth` | `16.0` | 実測 | — | 色移りの領域が F⊥ の線の上にあると見る残差の上限(RGB の階調)。`WidthMax` から役で分けた(値は同じ)。残差が領域の色の幅より大きければ別の色なので、領域の幅の上限と同じ尺度 |
| `NoFade` | `-1f` | 定義 | — | 色移りの升のうち、強さが 0 になる地の位置を持たないもの（選んだ領域に囲まれた島）の印。位置は 0〜1 なので負にする |
| `Sloped` | `-2f` | 定義 | — | 割合が色の 1 次式の升（階調の途中。`TintCell.Slope`）の `FadeEnd`。位置ではなく、升の種類の印 |

## `Code/Core/Selection/Material/MaterialMap.Ramps.cs`

`MaterialMap.cs` と同じクラスの続き。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `FadeGrowth` | `3.0` | 実測 | — | 階調の途中の領域とみる厚み（面積 ÷ 境に近い側との接触）の上限（`AddRamps`）。境のところの厚みの何倍までか。超えて厚い領域は、もう面なので薄く染めない。掃引（切れ目の出やすい実物 13 素材・26 押しの、元に無い境の合計）は 2 → 41,970・3 → 38,507・5 → 35,740。5 は正解との一致がわずかに下がる素材があり、前の作りでは 6 で瞳の輪の一部が半端に染まったので、3 にした |
| `BlurThickness` | `6.0` | 実測 | — | 階調の途中とみる境の、薄い方の領域の厚みの上限（`AddRamps`）。境のぼけの幅（色の差 ÷ 1 画素あたりの段）の何倍までか。実物で測ると、階調の途中の境は中央の値が 0.7〜2.4（いちばん大きい素材の上の 4 分の 1 でも 3.3）、色の近い別の部品が隣り合うだけの境は 11〜14 で、間が空いている。同じ掃引で 4 → 40,612・6 → 38,507・9 → 37,794 の台地 |
| `RampLayers` | `6` | 実測 | — | 階調の途中に来た境の、両側それぞれの、割合の升にする領域の層の数と、割合をならす回数（`AddRamps`）。領域 1 つの色の幅は `DefaultWidthMax` まで。実物 315 押しの元に無い境は 5・6・8 でほぼ同じ（正解のある 198 押しで 365,247・364,283・363,231）で、広いほど正解との一致がわずかに下がる。4 では、1 階調ずつのグラデーションに見える段が残る |

## `Code/Core/Selection/Material/MaterialMap.Tune.cs`

`MaterialMap.cs` と同じクラスの続き。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `VoteMinorityShare` | `0.1` | 実測 | — | AI 提案の中でクリックの素材がこの割合より少なければ投票で移す。同じ掃引で 0.05〜0.2 が台地 |

## `Code/Core/Selection/Decision/PixelProcessor.MaterialSelection.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ThinLeftoverMargin` | `(int)Math.Ceiling((1f - MixAlphaPure) * 255f)` | 計算 | — | 細い縁の画素が選ばれた領域の色の箱に入るとみなす余白（各成分 26）。被覆率が「素材そのもの」（`MixAlphaPure` = 0.9。再着色側の定数の流用）とみなせる範囲 = 素材から 1 − 0.9 の割合。`MixAlphaPure` を動かすとここも動く（以前は式が直書きだった） |
| `MaxShrunk` | `24` | 設計 | — | 操作中の縮小後の強さの控えの数の上限（全部のゾーンの合計。1 つ約 1MB。1 つのゾーンだけで使い切ってもよい）。既定より下げると部分が 1 つ外れるごとに選ぶ領域が替わり、ウィンドウのつまみの既定より下は 21 画素分なので、行き来しても作り直さない数。手を離した後の確定で、ゾーンごとに 1 つに減らす。速さと使う量の取り引きで、出力には効かない |
| `MaxChoices` | `24` | 設計 | — | 領域の選び方（領域の選択と色移りの升）の控えの数の上限（1 つは領域の数の大きさ）。行き来して同じ値に戻るコマで選び直さず、許容範囲が違っても選ぶ領域が同じコマで升を探し直さない。出力には効かない |
| `BothOne` | `0x3F8000003F800000L` | 定義 | — | 1f が 2 つ並んだビット。強さの行を 2 画素ずつ読み飛ばすための比較の相手 |

## `Code/Core/Selection/Decision/PixelProcessor.MaterialStrength.cs`

新しい選択の、画素ごとの強さを 1 行ずつ求める段。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ThinEdgeReach` | `8` | 実測 | — | ぼけた縁の画素（1〜2 画素幅の細い領域）が、混ざり合う 2 つの色の相手を探す距離（画素）。明るい髪と茶色の境が 4〜6 画素かけて変わる絵で、元に無い点（周りと明るさが離れた画素）の数は、2・4・6・8・12 で 29,394・19,396・15,617・15,558・15,539。台地は 6〜12。ゆるやかな階調は色移りの升が受け持つ |
| `MaxStackRow` | `16384` | 定義 | — | 操作中に、元の画像の 1 行ぶんの作業（1 画素 4 バイト）をスタックに置く幅の上限。Unity のテクスチャの辺の上限なので、製品では届かない。超えたら強さの配列を作る道へ戻るだけで、出力は変わらない |
| `TileRowShift` | `4` | 設計 | — | 塗る領域の無い所を読み飛ばす印の、升の高さ（16 行）。速さだけの値で、出力は変わらない |

## `Code/Core/Selection/Decision/PixelProcessor.TranslucentReach.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MaxPixels` | `1 << 22` | 設計 | — | 半透明の画素の、つながりを前もって求める数の上限（1 画素に作業 3 バイトと、選んだものだけ 16 バイト）。超える画像は強さの配列を作る道へ戻るだけで、出力は変わらない |
| `RowsPerTask` | `64` | 設計 | — | 並列の 1 つの仕事の行の数（仕事の頭で 2 行を余分に求める）。出力は変わらない |
| `HasLeft` | `1` | 定義 | — | 印の bit（左の隣も並びにある） |
| `HasRight` | `2` | 定義 | — | 印の bit（右の隣も並びにある） |

## `Code/Core/Selection/Material/TubeFitter.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `Bins` | `2048` | 近似 | — | 分位を求めるときに、値を振り分ける升の数。順位の入る升の中は並べるので、結果はどの値でも同じ。速さだけに効く |
| `DigitBits` | `11` | 近似 | — | 領域を明度の順に並べるとき（基数整列）に、1 度に見るビットの数。32 ビットを 3 度で見終わる。結果はどの値でも同じ。速さだけに効く |

## `Code/Core/Selection/Material/FaceMap.cs`

面（接する境の過半がなだらかな領域を全部つなぎ、色の平面の分布の山と、明度の分布の深い谷で分けたもの）。塗る・塗らないは、面ごとに選ばれた画素の過半でそろえる。ただし、そろえるとかえってまだらになる面は、中を浅い谷でも分けてから、その部分ごとにそろえる。新しい選択のゾーン（`ColorZone.UsesMaterialSelection`）だけで効く。
色の山は素材を分ける段と同じ平面・同じぼかしの幅（`PlaneBandwidth`・`PlaneCell`・`KernelTruncate`）、明度の谷も素材を分ける段と同じもの（`LightBins`・`LightBandwidth`・`LightValleyRatio`）で見るので、この段のための幅は足していない。まだらを数えるときの「同じ色」も、色の平面と明度を同じぼかしの幅（`PlaneBandwidth`・`LightBandwidth`）で区切った升。過半は `RegionMap.MajorityShare`。
下の数字は、領域の表の上の計算（開発側 198 件と、正解の無い 117 件）。「切れ目」は、選んだ所と選ばない所の境のうち、なだらかな所を通る長さ（この段を入れる前を 1 とした比）。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ColorValleyRatio` | `0.5` | 実測 | — | 色の平面の隣り合う山を、間の鞍がこの割合より低いときだけ別の色と見る。0.4・0.5・0.6・0.7 で、採点の IoU の平均は .9534・.9536・.9536・.9536、切れ目は .29・.29・.29・.34（開発側）と .21・.42・.42・.44（正解の無い側。0.4 と 0.5 の差は、根元が黒く先が青い髪 1 枚を 1 つの面と見るかどうか）。台地 0.5〜0.6 の下の端で、小さいほど分けない |
| `FineValleyRatio` | `0.85` | 実測 | — | そろえるとまだらになる面を、もっと細かく分けるときの、色の山の間の鞍と明度の谷の高さの上限（低い方の山との比）。これより浅いくぼみは、領域の色の刻みで出来るものとみて分けない。0.7・0.8・0.85・0.9・0.95 で、採点の IoU の平均は .9541・.9541・.9542・.9540・.9540、切れ目は 32.5・32.6・32.4・32.9・33.0 万辺、まだらは 2015・2014・2007・2014・2007 万画素（開発側）。正解の無い側は切れ目 20.7・24.8・24.7・24.8・25.0 万辺、まだら 444・352・339・342・336 万画素で、0.7 では質感の粗い絵 2 枚がまだらへ戻る（台地は 0.8〜0.95）。1 にする（どんなに浅いくぼみでも分ける）と、同じ調子で移る階調が途中で切れる（`--regionselftest` に場面がある） |
| `CutWidthShare` | `1.0 / 144.0` | 実測 | — | 面をそろえると減る切れ目と、増えるまだら（同じ色の画素が、塗る所と塗らない所に分かれる量）の釣り合い。切れ目の 1 辺を、画像の長い方の辺のこの割合の幅のまだらと同じ重さに数え、まだらの方が重い面は、細かく分けてからそろえる（押した所のある面は除く）。同じ色の片を足す段（`SameColorLeftovers`）でも、消えるまだらと増える切れ目を同じ釣り合いで比べる。数字は、分け直さずにそろえないまま残したときの物: 1/192・1/144・1/128・1/96・1/64 で、採点の IoU の平均は .9536・.9540・.9543・.9543・.9538、切れ目は 37.7・35.6・33.6・31.7・29.3 万辺、まだらは 1917・1977・1984・2009・2075 万画素（条件なしは .9536・28.7・2133）。正解の無い側は切れ目 27.2・26.6・25.7・24.2・21.5 万辺、まだら 301・310・321・343・390 万画素（条件なしは 20.3・461）。採点はどの値でも台地の中で、値で変わるのは切れ目とまだらの配分だけ。1/192 では肌の 1 被写体が .02 下がり、1/128 では紙の質感のある絵 1 枚がまだらへ戻る |

## `Code/Core/Uv/UvChartMap.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `UvQuant` | `100000f` | 量子化 | — | UV の辺を同じとみなす量子化の刻み 1e-5。float の UV の精度から決まる |
| `UvKeyStride` | `4_000_037L` | 量子化 | — | 量子化した UV (x,y) を long 1 つに詰める素数の係数。\|v\| が約 20 未満なら一意 |
| `PaddingInf` | `int.MaxValue / 2` | 量子化 | — | にじみ代の距離変換で「届かない」を表す番兵。+1 しても桁あふれしない |
| `Inf` | `PaddingInf` | 量子化 | — | PaddingInf を関数の中で別名にしたもの（距離変換の番兵） |
| `Chunk` | `1 << 18` | 計算 | — | 画素ごとに独立なループ（初期化・距離の丸め・半径の外を落とす・マスク作り）を並列に分ける区間。どう分けても出力は同じ |

## `Code/Core/AutoTune/ZoneAutoTuner.Cut.cs`

測ったのは開発側の 33 被写体 × クリック 6 か所 = 198 件の設計 IoU と、「元に無い線」の物差し（2026-11-14）。採った値の組は、
赤い布の 5 件が 0.79 → 0.98、残りの 193 件は出力が変わらない。継ぎ目の割合（切ると境目になる、入力では見分けられない組 ÷
切った後の選択の輪郭の組）は、見える縁で切れる所が 0.0003〜0.005、同じ面の続きを切る所が 0.020 以上だった
（2 色の髪 0.020〜0.032、紺の布 0.049、小さな部品の陰 0.105、肌の色の段 0.129、布のしわの陰 0.19）。
この測定のときは、グレーモードの照合（無彩のサンプル）では切らなかった。後から同じ定数のまま、グレーモードでも境目を探し、
許容範囲の代わりに照合の上限距離（`ColorZone.matchCutoff`）へ入れるようにした（同じ 198 件で改善 5・悪化 0）。
下の台地の幅（`EvCutSeamMaxFrac` など）は、グレーモードを含めて測り直してはいない。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `EvCutGridRatio` | `1.15f` | 近似 | TC | 許容範囲を下へ刻む等比の比。導出した値から目盛りの下端まで 15〜27 段 |
| `EvCutGridMin` | `0.008f` | 設計 | TC | 目盛りの下端。8bit の 2 階調ぶん（2/255）より小さい許容範囲は量子化の幅で、選択が色の点の集まりになる |
| `EvCutEvidenceHold` | `0.90f` | 設計 | TC | 切った後も覆う証拠の芯の割合（いまの許容範囲での被覆に対して）。提案が隣の部品を 1 割まで含んでいても切れる。採った値の組で切れる件は 0.999 を保つので、0.5〜0.99 のどれでも結果は同じ |
| `EvCutMinCoreCoverage` | `0.02f` | 設計 | TC | いまの許容範囲で証拠の芯をこれしか覆えていないなら、証拠と選択が重なっていないので切らない |
| `EvCutMinGain` | `0.10f` | 設計 | TC | 切る得の下限（選択の点が 1.10 分の 1 以下になる）。切れる件は 1.25 倍。得の小さい切り詰めで境目だけ動かさない |
| `EvCutSeamDeltaE` | `0.02f` | 定義 | TC | 隣り合う 2 点が見分けられない色の差（OkLab の ΔE）。元に無い線の物差し・合成シーンの継ぎ目と同じ値。漏れの確かめの判定の継ぎ目と、足す候補の順（塊の縁のうち見分けられない組の割合）にも使う |
| `EvCutSeamMaxFrac` | `0.01f` | 実測 | TC | 継ぎ目が、切った後の選択の輪郭に占めてよい割合。0.0045〜0.020 のどれでも切れる件は同じ（赤い布だけ）。0.020 を超えると 2 色の髪が切れ（設計 IoU +0.087 だが、別の色の髪束が虫食い状に塗られ、元に無い線が 22% 増える）、0.049 で紺の布が切れる（再現率 −0.064）。台地の中ほど（等比で） |
| `EvCutNoStep` | `byte.MaxValue` | 計算 | TC | 格子の点ごとの「最初に選ばれる目盛り」の、選ばれない印 |
| `Chunk` | `4096` | 計算 | TC | 証拠の芯を数える並列区間の長さ。整数の和なので出力は変わらない |

## `Code/Core/AutoTune/ZoneAutoTuner.Evidence.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `EvErodeR` | `2` | 設計 | EV | 証拠の芯の収縮量。残存島の計測の「境界 2px は無害」に揃えた |
| `EvMinMaterialFrac` | `0.65f` | 実測 | EV | 無彩地色の汚染門(色味の乗ったグレーのクリックを有彩で寄せ直す入口も兼ねる)。寄せ直しで良くなる例の 1 周目 0.349・0.453 と、証拠を使った方が良い 0.82 以上の間の中ほど(2026-12-10、開発側 33 被写体 × 6 クリック。間の 0.485・0.797 はどちらでも同じ)。以前の 0.80 は同じ部品のクリックを 0.797 と 0.82 に分ける際にいた |
| `EvMinMaterialFracChromatic` | `0.10f` | 設計 | EV | 有彩地色の汚染門（地色の素材がセグメントの何割か）。実測で裾 0.002 と通常 0.28 以上の間にあると確認。値は正規化の外れ値判定 NormOutlierFrac と同じ 1/10 だが意味が違うので、2026-11-10 に名前の連動を外した（点検 D-17 段 2。片方を動かしてももう片方は動かない） |
| `EvMinDomainPixels` | `MinNearSampleCount` | 設計 | EV | ドメインの最小標本数。MinNearSampleCount に揃えた |
| `EvCoverTarget` | `0.98f` | 実測 | XS | 補完を始める被覆率。0.2% の取り残しを埋めると別素材と衝突し、8% 未被覆では効いた |
| `EvCoverGainMin` | `0.002f` | 不明 | EV | 1 色足しても被覆が増えないときの打ち切り幅（TB の被覆許容にも流用）。由来の記録なし |
| `EvMaxExtraSamples` | `3` | 近似 | XS | 補完で足す色の上限数（試す候補の数）。由来の記録なし |
| `EvUncoveredBinMinFrac` | `0.002f` | 実測 | XS | 未被覆の V 帯の最小画素数（ドメイン比）。絶対数 64 では小さな縁取り島を拾えなかった |
| `EvBleedK` | `3f` | 実測 | XS | 補完色の溢れ判定の倍率。縁取りで比 2〜5、柄の色で比≈50 を見て間に置いた |
| `EvDupSep` | `0.03f` | 実測 | XS | 補完候補の重複距離。0.10 では脱彩した明端が 0.08 で棄却されたので細かくした |
| `EvSheenSatFrac` | `0.60f` | 不明 | EV | ツヤ署名の彩度条件（地色 S×0.6 未満）。由来の記録なし |
| `EvSheenValMargin` | `0.05f` | 不明 | EV | ツヤ署名の明度条件（地色 V+0.05 超）。由来の記録なし |
| `EvSheenMinCount` | `50` | 設計 | HE | ツヤ署名でハイライト補助を点ける最小画素数。従来判定の絶対床 50 と同じ値 |
| `EvShadowFloorMarginFrac` | `0.25f` | 設計 | EG | 陰影の明度下限の余白（連結域の幅比）。免除の 25% デッドマージンに揃えた |
| `ShadowValueFloorMin` | `1f / AutoToneValueBins` | 量子化 | EG | 明度下限の最小有効値 = V ヒストグラムの 1 bin 幅。導出の分解能未満は無効にする |
| `EvChromaCeilPercentile` | `0.95f` | 設計 | EG | 証拠の彩度・色相包絡のパーセンタイル。tolerance 導出の P95 に揃えた |
| `EvChromaCeilHeadroomFrac` | `0.25f` | 設計 | EG | 包絡の余白（÷0.75）。免除の 25% に揃えた。57 ケースの試算で 0.20〜0.40 は悪化 0 |
| `EvHoleFillMarginFrac` | `0.25f` | 設計 | EG | 穴埋め判定の余白。免除と同じ 25%。実測で 50% は正解の外の塗りが 1.4 倍 |
| `EvTolHeadroom` | `2f` | 実測 | TB | tolerance 上限の余白倍率。57 ケースで 1.5 倍は同素材の島が削れ、2 倍では削れない |
| `EvTolBisectSteps` | `6` | 近似 | TB | 上限探索の二分の回数。6 回で導出値の 1/64 の分解能 |
| `VB` | `AutoToneValueBins` | 近似 | EV | ドメインの V ヒストグラムの分割（AutoToneValueBins の別名） |
| `VB` | `AutoToneValueBins` | 近似 | XS | 未被覆代表の V 帯の分割（AutoToneValueBins の別名） |
| `R` | `EvErodeR + 1` | 定義 | EV | 縁クリックで最寄りの芯を探す半径 = 収縮量 + 1（境界帯の幅から決まる） |
| `SB` | `256` | 近似 | EG | 彩度パーセンタイルのビン数（≈8bit 相当）。結果は bin の上端に丸まる |
| `HB` | `512` | 近似 | EG | 色相のずれのビン数（1 bin≈0.35°）。結果は bin の上端に丸まる |
| `Chunk` | `4096` | 計算 | EV | 被覆を数える並列区間の長さ。整数の和なので出力は変わらない |

## `Code/Core/AutoTune/ZoneAutoTuner.Leak.cs`

測ったのは試作（dev_safe の `_spike/autotune_gap/leak_check.py`、記録は `docs/autotune_gap_2026-11-14.md` の 9.20）で、
開発側の 33 被写体 × クリック 6 か所 = 198 件の設計 IoU（実 C# の再生。外す範囲をゾーンの除外マスクにした）。
外す条件を 1 つずつ足したときの比較（198 件の平均・開発クリック・未使用クリック、良くなった / 悪くなった = ±0.01 を超えた件数、退行床の違反）:

- 提案の塗られた割合 < 0.5: −0.004・−0.002・−0.006、43 / 15、金の縁取り 6 件ほか
- 上 + 継ぎ目 ≥ 0.05: +0.006・+0.009・+0.003、29 / 5、金の縁取り 2・白い服 1
- 上 + 細かい提案の塗られた割合 < 0.7: +0.006・+0.006・+0.005、28 / 3、金の縁取り 1
- 上 + 細かい提案の塗られた割合 < 0.5（採った組）: +0.003・+0.003・+0.004、24 / 2、なし

採った組は、どのアバターも平均が下がらない（最小 −0.0005）。悪くなった 2 件は肌の明るい端（−0.011。耳が丸ごと元の色に戻る）。
製品の実装は試作と、選択の作り方（試作は色替えの出力の「変わった画素」、製品は選択だけを回す入口の「選ばれた画素」）と
問い合わせ点の求め方（距離変換の範囲）が少し違う。198 件を実装で測り直すまでは、上の数字は試作のもの。

確かめる塊の足し方（2026-11-29）: 面積の大きい順の `LeakMaxBlobs` 個だけでは、同じ色の別の部品（縁が見える大きな塊。
判定は外さない）で枠が埋まり、別の部品の陰だけが細かく塗られた塊（下限は超えている）が確かめられなかった（水色の服を
クリックすると、白い服の淡い陰が資格のある 54 個のうち 50 位で落ち、まだらに塗られた）。サンプルが有彩のときだけ、残りから
縁の見分けられない割合の大きい順にもう `LeakMaxBlobs` 個を足す。判定の閾値・下限・縁の扱いは変えない。無彩のサンプルにも
足すと、白い素材の部品を外して退行床を割った（明るさの帯で選ぶので、同じ素材の部品が一部の明るさだけ塗られるのが普通）。
198 件（製品の流れ）: 設計 IoU の平均 +0.0029（開発 +0.0025・未使用 +0.0033）、良くなった 10・悪くなった 0、退行床の違反 0。
アバター平均の差は 95% [+0.0000, +0.0047]・p=0.25 で、改善は確かめられない。漏れの確かめの AI への問い合わせは平均 3.98 → 5.58 回、
最大 10 → 22 回（増えたのは有彩の 51 件）。色の物差し・ハイライトの再現は変わらない。記録は dev_safe の
`_spike/pale_part_blotch_2026-11-29/`。

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `LeakEvidenceMargin` | `8` | 設計 | LK | 最初の提案の縁の混色・ぼけ（数画素）を、外の塊に数えない幅（L1 距離）。この幅まで広げた所に接する塊（最初の提案から選択のまま続く所）は確かめない。AI の提案の境目が部品の境目とずれた所（部品が地の色へ溶けるぼかし）で、別の部品への漏れではない。白い地へ溶ける青い部品のぼかしを外して塗り残しの島が退行床を割ったのを、この条件で止めた（2026-11-16。198 件で外して良かった塊は、どれも接していなかった）。掃引はしていない |
| `LeakMaxBlobs` | `6` | 設計 | LK | 確かめる塊の数の上限（面積の大きい順）。サンプルが有彩のとき（照合がグレーモードで扱わないとき）は、残りの塊から縁の見分けられない割合（`EvCutSeamDeltaE`）の大きい順にもう同じ数を足す（2026-11-29。表の前の段落）。塊ごとに AI の提案を最大 2 回取るので、提案の回数の上限は 12 回（足すときは 24 回）。掃引はしていない |
| `LeakMinBlobArea` | `400` | 設計 | LK | 確かめる塊の面積の下限（20 × 20 画素）。それより小さい塊は、外しても見た目と IoU にほとんど効かず、提案の待ちだけが増える。2026-12 から、外すと判定した部品に「塗らない」を書くかの下限にも使う: 部品の中に塗る選択がこの画素数まで入らなければ、書いても見た目が変わらず、マスクの見栄えと操作の順の不安定さだけが増える（こちらは画素数だけ。`LeakMinBlobFrac` の割合は使わない） |
| `LeakMinBlobFrac` | `0.002` | 設計 | LK | 面積の下限の、選択の画素数に対する割合（大きな選択では小さな塊を確かめない）。掃引はしていない。AI の問い合わせを減らすための下限なので、「塗らない」を書くかの判定には使わない（使うと、塗る選択が数百画素入る部品を書かなくなり、目の陰の帯の 1 例で IoU が 0.9447 → 0.9441 に下がった。2026-12-02） |
| `LeakSamePartMin` | `0.5` | 設計 | LK | 取り直した提案の半分以上が最初の提案と重なれば、クリックした部品の続きとみなす（多数決） |
| `LeakCoverMax` | `0.5` | 実測 | LK | 取り直した提案のうち塗られている割合がこれ未満なら「部品の一部だけ」。クリックした部品（最初の提案）の塗られた割合がこれ未満なら、確かめそのものをしない（ゾーンが部品の一部の明るさだけを選んでいるので、ほかの部品の一部だけが塗られるのも同じ選び方の続き。198 件で外して良かったケースの最初の提案は 0.57 以上、目の陰の帯だけを選んだクリックは 0.31 で、同じ目の別の部品の帯を外して塗り残しの島が退行床を割っていた。2026-11-16）。半分以上塗られた部品は同じ色の別の部品（同じ色は全部塗る方針）。この条件だけでは上の表の 1 行目（悪くなった 15）。製品の選択を入力にした掃引（2026-11-16、198 件、細かい提案の上限も同じ値、継ぎ目 0.10）で 0.40 +0.0014・0.45 +0.0024・0.50 +0.0030・0.55 +0.0033、どれも退行床の違反 0。試作で 0.7 にすると細い金の縁取りが割れた。測った幅の中ほど |
| `LeakSeamMin` | `0.10` | 実測 | LK | 塗りの境目のうち入力で見分けられない組の割合の下限（境目が面の途中を通る）。表の 2 行目で、足すと悪くなった件が 15 → 5。製品の選択を入力にした掃引（2026-11-16、198 件、被覆の上限 0.50）: 0.05 は黒いレースに白い花の 2 色の部品（塗られた割合が自然に半分前後・継ぎ目 0.06）を外して 3 件が退行床を割る崖、0.08・0.10・0.12 は同じ結果（+0.0030・良 22・悪 2）、0.15 は +0.0026。台地の中ほど |
| `LeakFineCoverMax` | `0.5` | 実測 | LK | 同じ点の細かい提案のうち塗られている割合がこれ未満のときだけ外す。0.7 は平均が高い（+0.006）が、細い金の縁取りで退行床を割った（「自動」の提案が服全体になる形）。0.5 で違反 0。製品の掃引では `LeakCoverMax` と同じ値で動かした |
| `LeakColumnBlock` | `64` | 計算 | LK | 距離変換の列の処理を並列に分ける幅。どう分けても結果は同じ |
| `LeakScanUncheckedMax` | `64` | 計算 | LK | 判断の記録（`LeakBlobScan.Unchecked`。ハーネスの autotuneTrace）に並べる、確かめなかった塊の数の上限。記録の大きさを抑えるだけで、選ぶ塊・判定には効かない（総数は `UncheckedCount` に別に残る） |

## `Code/Core/AutoTune/ZoneAutoTuner.LeakLines.cs`・`Code/Core/AutoTune/ZoneAutoTuner.LeakLinesGrow.cs`

漏れの確かめの線の段（外すと決めた部品の中の、サンプルと同じ色相の淡い線を「ここも塗る」で戻す。2026-12-01）。**新しい定数は無い。**
使う値と根拠（記録は dev_safe の `_spike/pale_part_blotch_2026-11-29/` の `lines2_notes.md`・`lines3_notes.md`）:

- 候補の成分: 面積の下限は `LeakMinBlobArea`、1 部品の問い合わせの上限は `LeakMaxBlobs`、合計の上限は 2 × `LeakMaxBlobs`（漏れの確かめが確かめる塊の上限と同じ。外す部品ごとに確かめる順の候補を 1 つずつ順に取る）。並べる順の
  「縁の見分けられない割合」は `EvCutSeamDeltaE`（判定の継ぎ目と同じ物差し）。面積の順だと、白い服の脇の線が枠の外へ落ちた（段 4）。
- 3 つの関門はどれも「半分」（多数決）: 提案の半分以上が候補の画素 T'（`LeakSamePartMin` と同じ考え）、縁をまたいで見分けられない
  組が半分未満（くっきり）、提案が部品 D の半分未満（小ささ）。片方だけでは足りなかった（段 10。くっきりだけでは部品そのものの
  淡い面、小ささだけでは小さなぼかしが通る。両方で、知っている悪い例 4 つが余裕 0.35〜0.50 で止まり、線 4 本は余裕 0.28 以上で通る）。
  悪い例・線とも再現データと GT の無い素材の数例だけで、境の確かめはそれだけ。
- 線のインクの模型（`GrowLineInk`）: 地 = D の最頻の色、芯 = 種のうち外までの距離が最大の半分以上、λ = 芯の t の中央値、w = 種の
  太さ（最大の距離 × 2）。どれも種と部品から測る量で、掃引した値ではない。λ の分位は 0.25〜0.75 で再現データの値が変わらない台地
  （段 11。中央値はその中ほど）。ガード G2（ハイライト候補）・G3（半径 w の opening）・G4（長い辺が w より短い成分を落とす）は
  形の決まり（定数なし）。既知の弱点（むらのある線・線と同じ濃さの陰の上を通る線・縫い目に接して深まる陰）は直していない。
- 開発側の 198 件では関門を通る提案が無く、出力は変わらない（段 13）。良さは再現データ 1 枚（ホールドアウトの被写体）でしか示せない。

## `Code/Core/AutoTune/ZoneAutoTuner.Normalize.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `NormSatBins` | `16` | 近似 | NM | 正規化の彩度の分割。bin 内は実色の平均を取るので粗くてよい |
| `NormValBins` | `32` | 近似 | NM | 正規化の明度の分割。粗いほど連結が切れにくい |
| `NormSatFloorFrac` | `0.95f` | 量子化 | NM | 候補の彩度下限 = クリック S×0.95（8bit 量子化ぶんの緩み。1 階調より広め） |
| `NormMinShift` | `0.02f` | 不明 | — | 実質同色とみなす RGB 距離（これ未満は寄せない）。縁クリックの判定にも流用。由来の記録なし |
| `NormOutlierFrac` | `0.10f` | 設計 | — | クリック帯が最頻帯のこの割合未満なら裾。ツヤ・柄 1% 前後と陰影「数分の 1」の間。証拠つき導出では、元のクリックの素材がセグメントに占める割合がこれ未満なら、色味の乗ったグレーの寄せ直し（`NormTintedChromaticPopFrac`）をしない（2026-11-23。別の色の大きな面に乗った小さな柄をクリックして、見本が面の色へ替わり周りの地を塗っていた）。境の両側（開発側の被写体の 108 クリック、うち寄せ直しを試した 79 件・見本が替わった 37 件。寄せ直す前の割合）: 赤い布の上のクリームの三角 7 クリックは 0.011（寄せ直すと地が塗られる）、格子の明るい筋・肌のツヤなど寄せ直しが救う側は 0.22〜0.80。0.011 と 0.19（寄せ直しが出力を変えない件）の間は空いていて、0.02〜0.19 のどこに置いても結果は同じ。境の下に混ざるのは格子のごく明るい細い線 1 クリック（0.009。正解は布の全体なので寄せ直す方が IoU は高いが、寄せ直さないとクリックした線の色が塗られる）。この線にも「クリックした色を塗る」を当てはめた（2026-11-23 ユーザー判断）: 線だけ塗られても地をクリックし直せば直せるが、逆（小さな柄で地が塗られる）はスポイトで取り直しても柄を塗る手が無いので、直せる方の外れ方を選ぶ。**右クリックの「ここも塗る」（粒度 自動）でも同じ線を使う**（`PaintHereNarrowing`。2026-11-23 ユーザー決定）: 塗り残しを押したとき、足すことになる画素（AI の範囲のうち、まだそのゾーンで塗れていない＝選択の強さが半分未満の画素）に占める、押した色に近い画素の割合がこれ未満なら、押した色に近い所だけを足す。境の両側（開発側の被写体で、自動調整の後の塗り残しのいちばん内側を押す 58 点。クリック 6 か所から。割合は製品の値。絞る版と絞らない版の design IoU の差）: 0.009 赤い布の上の白い三角（+0.194。絞らないと布 48 万画素を足す）・0.065 白い布に囲まれた金の小さな部品（+0.142。絞らないと白い布が灰色になる）・0.066 黒い布の縁（±0.000。布の上の金の紋章が、絞らないと全部・絞ると内側の暗い所と囲まれた細い線だけ塗られる）は絞る側。0.10 以上: 0.134 黒い布（+0.001。絞れば正解の外 5.6 万画素を足さずに済み、正解の中は失わない＝空きの中にある、絞る方が良い例）・0.195（差なし）の後、0.31〜0.43 で良い件と悪い件が混ざる（衣装の文字の帯 +0.006・瞳 +0.129 は数字では良いが目では塗りむら・髪 +0.002・靴 −0.003）。0.75〜0.89 の星柄の布の雲（クリックごとに 5 点）は −0.003〜−0.006（絞ると雲の芯が落ちる）。0.88 以上の同じ素材の塗り残し 38 点は −0.003〜+0.015。0.066 と 0.31 の間に悪い件は無く、0.10 はその中（ここに置いた根拠は「足す画素の 1 割に満たない色は、その部分の地ではなく上の柄」という正規化の門と同じ考え。空きの中の 0.134 の件を拾うなら 0.14〜0.30 でもよいが、外れたときに悪い件が混ざる 0.31 に近づく） |
| `NormEdgeFrac` | `0.10f` | 不明 | NM | トーン連結域の端とみなす外側の割合。機能の実測（悪化 0）のみで、10% の由来は記録なし |
| `NormTintedChromaticPopFrac` | `0.5f` | 設計 | NM | 寄せ直しの母集団の下限 = 過半。実測で採用 0.59〜0.81、不採用 0.18・0 の間 |
| `NormAchromaSatBins` | `16` | 近似 | NM | 無彩クリックの彩度の分割（帯幅で正規化）。tint の有無を分けられる分解能 |
| `NormAchromaValBins` | `128` | 近似 | NM | 無彩クリックの明度の分割。V 0.95 と 1.00 を別の bin にできる分解能 |

## `Code/Core/AutoTune/ZoneAutoTuner.Tolerance.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `DistBins` | `600` | 近似 | — | 距離ヒストグラムの分割数（分解能 0.0025） |
| `DistMax` | `1.5f` | 設計 | — | 距離ヒストグラムの値域の上限。無彩の RGB 距離（≤1）と近傍窓内の HSV 距離を覆う |
| `AchromaClusterSatMax` | `0.20f` | 不明 | — | 無彩クラスタに入れる画素の彩度上限（有彩を除く）。由来の記録なし |
| `AchromaVWindow` | `0.30f` | 設計 | — | 無彩クラスタの明度窓（想定シェーディング幅）。NearValDist と同じ 0.30 |
| `AchromaPercentile` | `0.95f` | 設計 | — | 無彩 tolerance の距離パーセンタイル（P95）。有彩経路と同じ |
| `AchromaMargin` | `0.04f` | 不明 | — | 無彩 tolerance の P95 への上乗せ。由来の記録なし |
| `AchromaTolMin` | `0.12f` | 不明 | — | 無彩 tolerance の床。旧マスク認識経路・従来式の 0.12 を継いだ。由来の記録なし |
| `AchromaTolMax` | `0.40f` | 不明 | — | 無彩 tolerance の上限。旧マスク認識経路の 0.40 を継いだ。由来の記録なし |
| `ChromaPercentile` | `0.95f` | 設計 | — | 有彩 tolerance の距離パーセンタイル（P95）。無彩経路に揃えた |
| `ChromaMargin` | `0.03f` | 不明 | — | 有彩 tolerance の P95 への上乗せ。旧マスク認識経路と同じ 0.03。由来の記録なし |
| `ChromaTolMin` | `0.08f` | 実測 | — | 有彩 tolerance の床。暗く鮮やかな青の素材で導出 0.13・最適≈0.08 の実測から 0.12 を 0.08 に |
| `ChromaTolMax` | `0.22f` | 設計 | — | 有彩の上限（色相≈79°）。0.40 で暖色の低彩度が張り付いた観察から、理屈で下げた |
| `ChromaClusterSatFrac` | `0.35f` | 設計 | — | 有彩クラスタの相対彩度床（S×0.35 未満は無彩寄り）。HueReliableSatFrac と同じ値・同じ意味 |
| `ForeignHueBins` | `200` | 近似 | — | core の色相ずれのヒストグラム分割（[0,0.10] を 200 分割） |
| `CoreHueWindow` | `0.03f` | 不明 | — | core 抽出の色相窓。由来の記録なし |
| `CoreSatWindow` | `0.15f` | 不明 | — | core 抽出の彩度窓。由来の記録なし |
| `CoreValWindow` | `0.20f` | 不明 | — | core 抽出の明度窓。由来の記録なし |
| `ForeignGateK` | `2.5f` | 不明 | — | 同パーツの色相ゲート = K×core の広がり + 床、の係数。合成 1 ケースで機能を確認しただけ |
| `ForeignGateFloor` | `0.015f` | 不明 | — | 色相ゲートの式の加算床。由来の記録なし |
| `ForeignGateMin` | `0.03f` | 不明 | — | 色相ゲートの下限。色相幅の下限にも流用（0.02〜なしでも悪化 0）。元の由来は記録なし |
| `ForeignRatioThresh` | `0.25f` | 不明 | FC | foreign/core 比がこれを超えたら隣接の別パーツと判定。由来の記録なし |
| `ForeignLowFloor` | `0.04f` | 不明 | — | 打ち切ったときの tolerance の床（通常の床より低い）。CV の縮小の床にも流用。由来の記録なし |
| `ForeignCapEps` | `0.005f` | 不明 | FC | foreign 距離の P10 の手前に取る余白。由来の記録なし |
| `CoreSpreadDefault` | `0.02f` | 不明 | — | core が少なく P90 を取れないときの色相の広がり。由来の記録なし |
| `AutoToneHueBand` | `0.06f` | 不明 | — | 同パーツとみなす色相帯。トーン抽出・正規化・証拠ドメインで共有。由来の記録なし |
| `AutoToneSatFrac` | `ColorZone.HueReliableSatFrac` | 設計 | — | トーン抽出の相対彩度床。色相が信用できる線（HueReliableSatFrac）に揃えた |
| `AutoTonePartSatRelax` | `0.85f` | 不明 | — | 彩度バンドの下限 = 近傍の彩度 P10×0.85。バンドが要ることは実測済み、0.85 の由来は記録なし |
| `AutoToneDarkPct` | `0.12f` | 不明 | AS | 暗部の代表色を取る明度パーセンタイル。由来の記録なし |
| `AutoToneMidPct` | `0.50f` | 設計 | AS | 中間の代表色を取る明度パーセンタイル（中央値） |
| `AutoToneLightPct` | `0.85f` | 不明 | AS | 明部の代表色を取る明度パーセンタイル。由来の記録なし |
| `AutoToneMinSep` | `0.10f` | 不明 | AS | 代表色どうし・クリック色との重複判定距離。由来の記録なし |
| `AutoToneValueBins` | `64` | 近似 | — | トーン抽出の V 分割。連結域・明度下限・ツヤ救済の bin の単位にもなる |
| `AutoToneSatBins` | `64` | 近似 | — | 近傍の彩度 P10 を取るヒストグラムの分割 |
| `AutoToneGapFloorFrac` | `0.0005f` | 不明 | — | V ヒストグラムの「空の谷」を判定する床（総数比）。由来の記録なし |

## `Code/Core/AutoTune/ZoneAutoTuner.Verify.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `HighlightGrowthMaxFrac` | `0.15f` | 実測 | CV | ハイライト系だけで増える画素の上限比。本物のツヤ +1〜3%、肌の巻き込み +80% の間 |
| `BrightForgiveMaxFrac` | `0.15f` | 設計 | CV | 明部の免除だけで増える画素の上限比。成長テストと同じ 15% |
| `EvidenceKeepFrac` | `0.97f` | 不明 | CV | tolerance を縮めるときに保つ近傍の被覆率（導出時比）。由来の記録なし |
| `TolShrinkSteps` | `{ 0.8f, 0.65f, 0.5f }` | 近似 | CV | 明部の免除が多すぎるとき tolerance を下げて試す倍率の候補（3 段） |
| `SheenGrowMaxAddedFrac` | `0.05f` | 不明 | CV | ツヤ救済で許す追加画素の上限比。「ツヤは数%」という理屈だけで、測定の記録なし |
| `SheenSigMinFrac` | `0.90f` | 不明 | CV | 追加画素のうちツヤ署名が占めるべき割合。由来の記録なし |
| `SheenMinAddedCount` | `24` | 不明 | CV | これ未満の追加は証拠不足として採らない。由来の記録なし |
| `SheenVConnMarginBins` | `2` | 設計 | CV | 連結域の上端から許す V の余白。連結歩行の橋渡し幅（2 bin）に揃えた |
| `SheenTolGrowSteps` | `{ 1.15f, 1.3f, 1.5f }` | 近似 | CV | 明部のツヤの取りこぼしを救うとき tolerance を上げて試す倍率の候補（3 段） |

## `Code/Core/AutoTune/ZoneAutoTuner.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `SaturationGuardActivateSS` | `0.95f` | 実測 | — | 彩度ガードの自動提案を始める源色彩度。S0.96・0.50 の素材で悪化、S1.0 で改善を見て絞った |
| `SaturationGuardMinAtActivate` | `0.5f` | 不明 | — | 発動境界でのガード値（補間の始点）。感度解析は発動条件の方で、この値の由来は記録なし |
| `SaturationGuardMaxAtHighSS` | `0.8f` | 不明 | — | 源色 S=1.0 でのガード値（補間の終点）。由来の記録なし |
| `HistogramBins` | `32` | 近似 | — | 従来統計（H・S・V）のヒストグラム分割。P10・P90 の分解能は 1/32 |
| `NearHueDist` | `0.10f` | 不明 | — | 近傍窓の色相の半幅。ほぼ全導出の母集団を決める。初版の値で由来の記録なし |
| `NearSatDist` | `0.20f` | 不明 | — | 近傍窓の彩度の半幅。初版の値で由来の記録なし。暗部の免除の彩度下限（MergeAnalyzed の shadowForgivenessSatMin）は窓の中の暗部からしか取らないので、下限は常に 0.95 ×（サンプル彩度 − この値）以上（2026-11-10 点検 自-4。コメントの「暗部が脱彩する素材なら下がる」は窓の幅までしか効かない） |
| `NearValDist` | `0.30f` | 不明 | — | 近傍窓の明度の半幅（想定シェーディング幅）。初版の値で由来の記録なし。サンプルの明度が 0.4 + この値（0.7）以上だと窓に暗部（V < 0.4）が入らず、暗部の免除の彩度下限が既定の 0.05 に落ちる（明度 0.69 と 0.71 の間の崖。2026-11-10 点検 自-4） |
| `MinTextureDim` | `32` | 不明 | — | これ未満の寸法は解析せずヒューリスティック既定を返す。由来の記録なし |
| `MinNearSampleCount` | `64` | 不明 | — | 統計を信用する最小画素数。近傍・クラスタ・ドメインの床に広く流用。由来の記録なし |
| `NoProgress` | `-1f` | 定義 | — | 進捗を報告しない印（進捗は 0〜1 なので負値）。出力に関係しない |

## `Code/MaskSuggest/Ops/SamImageOps.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `InputSize` | `1024` | 定義 | — | SAM エンコーダの入力正方形の一辺（モデル仕様） |
| `EncoderInputLength` | `3 * InputSize * InputSize` | 定義 | — | エンコーダ入力（CHW の 3 チャンネル × InputSize²）の要素数。書き先の大きさで、出力に関係しない |
| `Mean` | `{ 123.675f, 116.28f, 103.53f }` | 定義 | — | SAM の前処理の画素平均（参照実装の pixel_mean） |
| `Std` | `{ 58.395f, 57.12f, 57.375f }` | 定義 | — | SAM の前処理の画素標準偏差（参照実装の pixel_std） |

## `Code/MaskSuggest/Ops/SamMaskPostprocess.ByColor.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ByColorBinStep` | `0.03f` | 近似 | — | 右クリックの自動の候補選びで、色の分布を数える OkLab の升の幅。重なりは隣の升まで見るので、陰影で少しずれた同じ素材の色が同じか隣の升に入る幅。精密化前の候補の試算(開発側 33 被写体 × 6 クリック)で 0.03 と 0.05 が同じ結果(2026-11-17) |
| `ByColorGrowOverlap` | `0.3f` | 実測 | — | 大きい候補へ広げてよい、増える部分と今の候補の色の分布の重なりの下限。色の違う隣の部品はほぼ 0、陰の付き方が違う同じ素材の別の島は 0.4 前後(凍結クリックのパンツで 0.39)。実 C# の全経路(開発側 33 被写体 × 6 クリック)で 0.3〜0.5 が同じ最良、0.2・0.1 は効きが減るだけで悪化 0。0.4 以上は凍結クリックのパンツが崩れるので、0.3 を選んだ(2026-11-17) |
| `ByColorStabilityTie` | `0.02f` | 実測 | — | 起点を選ぶとき安定度が「ほぼ同じ」とみなす差。隣の部品を巻き込んだ大きい候補は安定度が 0.03〜0.10 下がり、ツヤと部品全体のようにどちらもはっきりした候補の差は 0.005〜0.014 だった。実 C# の全経路で 0.02〜0.03 が同じ結果、0.01 で目のツヤの 1 件が崩れる(2026-11-17) |
| `ByColorShapeless` | `0.2f` | 実測 | — | 右クリックの自動で、安定な候補が 1 つも無いときに選ばれた候補を、形が定まっていないとみなす安定度の上限。これより低ければ、いちばん安定な候補（絵の 4 割を超えるものも含む。注意を付ける）に替える。開発側 33 被写体 × 24 クリックの試算で、選ばれた候補の安定度が 0.2 未満の 7 件は全部が外れ（黒い布が点々にちぎれるなど）、0.2〜0.4 は良い 13・外れ 7、0.4〜0.8 は良い 17・外れ 3。しきい 0.1〜0.3 で替えると直 1〜4・悪化 0、0.5 で悪化 4（2026-12-30） |
| `ByColorAbRange` | `0.4f` | 定義 | — | OkLab の a・b を数える範囲。sRGB の色域は a −0.234〜0.276・b −0.312〜0.199 に収まる |
| `ByColorMinAlpha` | `128` | 設計 | — | 色を数える画素の不透明度の下限。透明な所の RGB は意味を持たないので外す(半分より不透明なら数える) |

## `Code/MaskSuggest/Ops/SamMaskPostprocess.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `LowRes` | `256` | 定義 | — | SAM デコーダが出す低解像度ロジットの一辺（モデルの出力仕様） |
| `DefaultFloodRejectFrac` | `0.40f` | 設計 | — | 背景に流れた候補を捨てる面積比。試作で仮に置いた値で、掃引の記録は無い |
| `StabilityOffset` | `1.0f` | 定義 | — | SAM 標準の stability score のオフセット（参照実装の既定値） |
| `StabilityThreshold` | `0.80f` | 実測 | — | 安定とみなす下限。15 被写体×3 クリックで 0.70〜0.90 の結果が同じだったので、その中央 |
| `S` | `SamImageOps.InputSize` | 定義 | — | InputSize を関数の中で別名にしたもの（256→1024 に拡大するときの格子） |

## `Code/MaskSuggest/Ops/SamMaskRefine.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MinSamples` | `16` | 設計 | — | 確信領域の平均色を信用する最小画素数。統計の下限として置いた値で、計測の記録は無い |
| `MinCellSamples` | `4` | 不明 | — | 1 セルを色モードとして扱う最小画素数。4 という値の根拠は書かれていない |
| `MaxWindowRadius` | `8` | 不明 | — | 統計が足りないときに窓を 2→8 セルまで広げる上限。確かめたのは合成図形だけ |
| `MinWindowRadius` | `2` | 不明 | — | 近傍グリッドの窓の最初の半径（5×5 セル）。ここから 2 セルずつ広げる。2 を選んだ記録は無い |
| `FringeWindowRadius` | `2` | 不明 | — | 房の成長で背景・生地の色を集める窓の半径（5×5 セル）。選んだ記録は無い |
| `AaBlendMin` | `0.10f` | 設計 | — | 混色としてマスクに含める混合率の下限。10% 未満は再着色しても見分けられない |
| `AaResidFracSq` | `0.35f * 0.35f` | 不明 | — | 混色の線分から外れてよい量の上限（線分長の 0.35 倍）。0.35 の根拠は書かれていない |
| `AaMinContrastSq` | `24f * 24f` | 不明 | — | 混合軸を作れる最小のコントラスト（RGBA 距離 24）。「継ぎ目が見えない」線 |
| `AaMaxPasses` | `3` | 実測 | — | AA 包含の反復の上限。ぼかし縁が実測で 2d 前後なので 3 回で収束する |
| `FringeColorThresh` | `26f` | 実測 | — | 房を「背景から遠い」とみなす色距離。房のある被写体を横断する試作で決めた |
| `ThinBandFracMin` | `0.5f` | 設計 | — | 「細い成分」の判定。画素の半分以上が帯にあれば幅はおよそ 4d 以下 |
| `PeelSameColorSq` | `AaMinContrastSq` | 設計 | — | 地色と見分けが付かない色の差。AaMinContrastSq に揃えた |
| `PeelDistinctSq` | `4.0 * PeelSameColorSq` | 設計 | — | 地色とはっきり違う色の差。「見分けが付かない」線の 2 倍の距離 |
| `PeelMinDetailFrac` | `0.25f` | 実測 | — | 剥がす門の細部の割合 1/4。門が要ることは部位提案で実測、値の掃引記録は無い |
| `PeelStepSq` | `PeelSameColorSq / 4.0` | 実測 | — | 地を辿る隣同士の差（距離 12）。落ち影 2〜4 階調と描き込みの縁 60 階調の間 |
| `PeelLocalSameSq` | `2.0 * PeelStepSq` | 実測 | — | 近くの地と同じ色とみなす差（距離約 17）。布の粒の差 11 以内と歯の 22〜26 の間 |
| `GrowReachCells` | `6` | 実測 | — | 描き込みの続きを足す範囲。SAM が端で切る長さの実測（約 5.5d）から 6d |
| `GrowGap` | `2` | 設計 | — | 続きとして連ねる隙間 2px。縁取り 1px と AA 1px を挟む構造から |
| `Inf` | `ushort.MaxValue` | 量子化 | — | L1 距離変換で「反対側が無い」を表す番兵。距離は ushort で持ち、本当の距離(辺の和 ≤ 32766)と混ざらない。+1 は int で計算するので桁あふれしない |

## `Code/MaskSuggest/Ops/SamMaskRefine.Foreign.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `ForeignNearColor` | `0.08f` | 実測 | — | 提案の成分ごとに「クリック色に近い画素の割合」を数える OkLab の距離。割合はクリックした成分との比で比べるので、陰影の付いた同じ素材を近いと数えられる幅であればよい。開発側 33 被写体 × 6 クリックの右クリックの提案(自動)で 0.04〜0.15 のどれでも結果が同じ台地の中ほど(2026-11-14)。当てるのは自動・大きいの提案だけで、細かい(細部を狙う)には当てない |
| `ForeignNearFracRatio` | `0.5f` | 実測 | — | 外す成分の、クリック色の割合の上限(クリックした成分の割合との比)。同じ物差しで 0.3〜0.7 のどれでも結果が同じ台地の中ほど(2026-11-14) |
| `ForeignRefRadius` | `2` | 設計 | — | クリック色を取る窓の半径(5×5 の中央値)。縁取り・ノイズの 1 画素に当たっても地色を取る |

## `Code/MaskSuggest/Ops/SamProposalFlow.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `EmbeddingFloatCount` | `1 * 256 * 64 * 64` | 定義 | — | MobileSAM のエンコーダの出力 [1,256,64,64] の要素数（モデルの出力仕様）。切り出しの埋め込みの寸法の検査に使う |

## `Code/MaskSuggest/Ops/SamZoomOps.cs`

| 定数 | 値 | 種類 | 段 | 根拠 |
|---|---|---|---|---|
| `MinCropSide` | `256` | 設計 | — | ズームで切り出す辺の下限。辺 256〜1024 で結果がほぼ変わらないことは小さい部品で計測済み |
| `ZoomFactor` | `4` | 不明 | — | クリックした成分の長辺に対する切り出し辺の倍率（周りの文脈を含める）。掃引記録は無い |
| `PositionGridDenom` | `8` | 近似 | — | 切り出し位置を辺の 1/8 の格子に寄せる。近いクリックで埋め込みのキャッシュを当てる |
