# グラデーションテクスチャの色改変 — 現状の課題と改修計画

グラデーション（色が連続的に変化するテクスチャ）をきれいに色改変するために、何が起きていて、どこをどう直すかの整理。
2026-12-15 に Unity MCP（Iroca_Dev）で実 C# の出力を測った結果をもとに書いた。

- コードの層・依存は `docs/architecture.md`、段の根拠は `docs/pipeline-stages.md`、定数は `docs/algorithm-constants.md` が正。
- この文書は「グラデーション」という 1 つの入力の型に対する現状分析と改修案であり、上の台帳を置き換えない。
- 公開リポなので被写体名は書かない。テストテクスチャは合成の `grad_*` だけを使う。

## 0. 要約

グラデーションがきれいに塗れない原因は 1 つではなく、**選択・再着色・自動調整の 3 つが、どれも「平塗りのパーツ（1 つの地色＋陰影）」を前提にしている**ことにある。

1. **選択が途中で切れる**（`grad_04`・`grad_05`・`grad_06`・`grad_07`）。照合は「クリック色からの距離が許容範囲以内」の球で選ぶので、色が連続的に変わるグラデーションでは必ず途中で切れ、切れ目に元に無い硬い段差（継ぎ目）が出る。実測で継ぎ目 120〜1,338 組。
2. **指定色がクリック位置に来ない**（`grad_01`〜`grad_03`）。再着色の基準色（アンカー）は「領域の明るい側 8 割」で決まる（`AnchorCumulativeFrac = 0.80`）。グラデーションではその 8 割の位置が「地色」とみなされ、クリックした中間色は指定色より暗く写る。実測では指定色 `#1A2B5C` がクリック位置（中央）ではなく明るい端の手前（x≈209）に現れた。
3. **自動調整がグラデーションを「汚染された証拠」と判定する**（`grad_06`）。証拠ドメインは「地色と同じ陰影ランプ」の画素だけを数える。グラデーションでは色相・彩度・明度が全方向に動くのでドメインが縮み、汚染と判定されて（`EvMinMaterialFracChromatic = 0.10`）従来の導出へ戻る。その結果、許容範囲 0.12 で中央の菱形 1.3% しか塗れなかった。
4. **無彩グラデーションは暗い側が黒つぶれする**（`grad_05`）。無彩パスは成分の基準 L からの偏差を `AchromaFormGain = 1.5` 倍する。グラデーションでは基準 L が P80（明るい側）に寄るため、暗い側が 0 に張り付き、明るい側は元のグレーのまま残る。

改修の柱は次の 4 つ（詳細は 3 章）。

- **A. 選択を「色のランプ（線）」に沿って広げる** — クリック色から素材の色の線を推定し、その線に沿って連続変化する画素を選択に含める。
- **B. 再着色を「画素ごとの素材色 → 指定色」の写像にする** — グラデーションの各画素の素材色 F(p) を推定し、F(p) を指定色へ写す（ランプの相対関係は保つ）。
- **C. 自動調整をグラデーション対応にする** — 証拠ドメイン・許容範囲の導出・切り詰め（A10）を「ランプ」基準に変える。
- **D. 計測基盤を足す** — 今回の 7 枚を合成シーン（正解つき）に組み込み、選択の被覆率・継ぎ目・指定色への一致・陰影の保持を測る。

## 1. 対象と計測方法

### 1.1 テストテクスチャ

`dev_safe/test_texture/` と `Iroca_Dev/Assets/1step_rgb_gradient_textures/` にある 7 枚（256×256、`grad_07` だけ 1024×256）。

| ファイル | 内容 | 中央の色 |
|---|---|---|
| `grad_01_red_1step.png` | 左→右で R が 0→255（1 階調ずつ） | `#800000` |
| `grad_02_green_1step.png` | 上→下で G が 0→255 | `#007F00` |
| `grad_03_blue_1step.png` | 左→右で B が 0→255 | `#000080` |
| `grad_04_rg_2d_1step.png` | 2D: 横 R・縦 G が 0→255 | `#808000` |
| `grad_05_rgb_equal_1step.png` | 左→右で R=G=B が 0→255（無彩） | `#808080` |
| `grad_06_rgb_cross_1step.png` | 2D: 横 R↑G↓、縦 B↑（3 チャンネルが同時に動く） | `#807F80` |
| `grad_07_rgb_3d_continuous_1step.png` | 1024×256: R が 4 周期、G が縦、B が 0→3 の連続 3D | `#007F02` |

### 1.2 計測手順（Unity MCP）

`IrocaAutomation.Recolor`（`Code/Automation/IrocaAutomation.Recolor.cs`）を Unity MCP の `execute_code` から呼び、製品のワンショット経路（クリック → 自動調整 → PNG 書き出し）で測った。

```json
{
  "texture": "Assets/1step_rgb_gradient_textures/grad_05_rgb_equal_1step.png",
  "reset": true,
  "changes": [{ "name": "g", "at": [0.5, 0.5], "to": "#1A2B5C" }],
  "apply": "png",
  "output": "Assets/1step_rgb_gradient_textures/_out/grad_05_blue.png",
  "overwrite": true
}
```

- クリックは全ケースで中央 `[0.5, 0.5]`、塗り先は `#1A2B5C`（OkLab L=0.305, C=0.090）。
- 自動調整あり（既定）と、`grad_05` だけ `autoTune: false`（許容範囲 0.2 の初期値）も測った。
- 継ぎ目は `dev_safe/Tests/regression/grad_scenes.py` の `seam_pairs` と同じ定義（入力の OkLab ΔE < 0.02 の隣接組のうち、出力の ΔE > 0.05 になった組）で数えた。

## 2. 実測した現状

### 2.1 結果一覧

| ケース | 自動調整の方法 | 許容範囲 | 変化した割合 | 継ぎ目（組） | 最大 ΔE | 指定色が現れた位置 |
|---|---|---:|---:|---:|---:|---|
| `grad_01_red` | conventional（AI 領域が背景へ広がった） | 0.080 | 99.6% | 0 | 0.037 | x≈209（クリックは x=128） |
| `grad_02_green` | conventional（同上） | 0.080 | 99.6% | 0 | 0.042 | y≈211（クリックは y=128） |
| `grad_03_blue` | conventional（同上） | 0.080 | 99.6% | 0 | 0.037 | x≈209（クリックは x=128） |
| `grad_04_rg_2d` | evidence | 0.113 | 72.0% | 533 | 0.636 | (194, 206) |
| `grad_05_rgb_equal` | evidence | 0.325 | 64.8% | 526 | 0.330 | (153, 0) |
| `grad_05`（自動調整なし） | — | 0.200 | 39.5% | — | — | — |
| `grad_06_rgb_cross` | conventional（証拠が汚染） | 0.120 | 1.3% | 120 | 0.310 | (121, 117) |
| `grad_07_rgb_3d` | evidence | 0.128 | 33.3% | 1,338 | 0.580 | (436, 236) |

### 2.2 ケースごとの観察

**`grad_01`〜`grad_03`（1 次元の単色グラデーション）** — 選択は全体（99.6%）に入るが、出力の色が指定色と合わない。
中央（クリック位置）の出力は `(11, 22, 53)` で、指定色 `(26, 43, 92)` より暗い。明るい端の出力は `(36, 57, 116)` で指定色より明るい。
指定色ちょうどになるのは x≈209（全体の 82% の位置）で、これは `TryComputeRecolorAnchor` が選ぶ「明るい側 8 割」の位置と一致する。
つまり**アンカーがグラデーションの明るい端を「地色」とみなし、そこを指定色に合わせた**結果、クリックした中間色は暗く写る。
自動調整は「AI 領域が背景へ広がった」として従来の導出に切り替わり、許容範囲は下限の 0.08 に張り付いている。

**`grad_04_rg_2d`（2D の RG グラデーション）** — 選択が斜めの曲線で切れ、左上の赤・緑の領域が元のまま残る（変化 72%）。
切れ目の両側で入力の差は 1 階調（ΔE < 0.02）なのに、出力は `(1, 3, 44)` と `(42, 128, 0)` のように大きく変わる（継ぎ目 533 組、最大 ΔE 0.636）。
選択の境目は「クリック色 `#191A00` からの距離が 0.113 以内」の等高線で、グラデーションの色の流れとは無関係に決まっている。

**`grad_05_rgb_equal`（無彩グラデーション）** — 選択が x=24〜189 の帯に切れる（変化 64.8%）。
暗い側（x=32〜96）は `(0, 0, 2)` 付近まで黒つぶれし、明るい側（x=190〜255）は元のグレーのまま残る。
切れ目（x=186→190）で `(65, 86, 139)` から `(182, 183, 185)` へ跳ぶ（継ぎ目 526 組、最大 ΔE 0.330）。
自動調整なし（許容範囲 0.2）では x=78〜178 の帯になり、暗い側の黒つぶれは同じ。
無彩パスの `AchromaFormGain = 1.5` が基準 L（P80）からの偏差を増幅するため、暗い側が 0 に張り付く。

**`grad_06_rgb_cross`（3 チャンネルが同時に動く 2D）** — 中央の菱形（111〜144 × 110〜145、全体の 1.3%）しか塗れない。
自動調整は「証拠が汚染された」として従来の導出に切り替わり、許容範囲 0.12 で中央の色に近い菱形だけを選んだ。
菱形の縁で `(104, 138, 126)` から `(28, 45, 94)` へ跳ぶ（継ぎ目 120 組、最大 ΔE 0.310）。

**`grad_07_rgb_3d`（3D 連続グラデーション）** — 選択が三角形の領域に分かれ、全体の 33.3% だけが塗られる。
境界は直線的で、入力の差が 1 階調の所で出力が大きく跳ぶ（継ぎ目 1,338 組、最大 ΔE 0.580）。

### 2.3 共通する原因

1. **選択が「色の球」で決まる**（`ColorZone.Match.cs` の `MatchOneSample` / `CalculateHybridDistance`）。
   照合は「クリック色（または正規化した地色）からの距離 < 許容範囲」で選ぶ。グラデーションでは距離が連続的に増えるので、
   必ずどこかで許容範囲を跨ぎ、跨いだ所に元に無い段差が出る。既存の `test_gradient_seam.py` は
   「素材 → 白・黒・別色への混色」のグラデーションを扱っているが、今回の「色相・彩度・明度が全方向に連続変化する RGB グラデーション」は対象外。
2. **再着色の基準が 1 点（アンカー）**（`PixelProcessor.Recolor.cs` の `TryComputeRecolorAnchor` / `RecolorPixel`）。
   OkLab の 2 区間リマップは「サンプル色（アンカー）を不動点とする相対写像」なので、指定色に写るのはアンカー 1 点だけ。
   グラデーションでは画素ごとに素材色が違うので、1 点の不動点では全体を指定色に寄せられない。
   アンカーは「平らで広い面ほど重く数えた明るい側 8 割」なので、グラデーションでは明るい端が地色とみなされる。
3. **自動調整が「平塗りの地色＋陰影ランプ」を前提にしている**（`ZoneAutoTuner.Evidence.cs` の `BuildEvidenceDomain` / `ApplyEvidenceGates`）。
   証拠ドメインは「地色と同じ陰影ランプ」の画素だけを数える。グラデーションでは色相・彩度・明度が全方向に動くので
   ドメインが縮み、汚染と判定される（`EvMinMaterialFracChromatic = 0.10`、`grad_06`）。
   許容範囲の導出（`ZoneAutoTuner.Tolerance.cs` の `TryDeriveChromaticTolerance` / `FinishChromaticTolerance`）も
   「サンプル近傍クラスタの距離の P95 + 余白」なので、グラデーションでは分布が連続になり P95 が意味を持たない。
   切り詰め（`ZoneAutoTuner.Cut.cs` の `CutToleranceAtVisibleBoundary`）は「入力で見える縁」に沿う所まで許容範囲を下げるが、
   グラデーションには見える縁が無いのに、継ぎ目が輪郭の 1% 以下という条件を満たして切ってしまう（`grad_04`・`grad_05`・`grad_07`）。
4. **混色帯・淡い地の被覆率ではグラデーションの問題を解決できない**。
   混色帯（`PixelProcessor.MixtureBand.cs` の `AnalyzeMixtureBand`）は選択の境から ±2px（`MixBandRadius = 2`）の帯だけを扱う。
   グラデーションの切れ目は幅数十 px の連続変化なので、帯の幅を広げても「なだらかな勾配はどの画素も面に見え、すぐ隣が背景になって端まで辿れない」
   （`dev_safe/docs/next-candidates.md` の G 章で試して不採用）。
   淡い地の被覆率（`PixelProcessor.PaleGround.cs` の `ApplyPaleGround`）は「白に近い地」専用で、有彩のグラデーションには効かない。
5. **無彩パスの増幅**（`PixelProcessor.Achroma.cs` の `AchromaFormGain = 1.5`）。
   無彩グラデーションでは基準 L（P80）からの偏差を 1.5 倍するので、暗い側が 0 に張り付き、明るい側は元のまま残る。

## 3. 改修の方向性

### 3.1 案 A: 選択を「色のランプ（線）」に沿って広げる

**目的**: グラデーションの全体を 1 つの素材として選び、途中で切れないようにする。

**考え方**: クリック色から「素材の色の線（ランプ）」を推定し、その線に沿って連続変化する画素を選択に含める。
今の「明部の免除」「暗部の免除」は「サンプル → 白」「サンプル → 黒」の 2 方向だけを許しているが、
これを「サンプルを通る任意の方向の線」に一般化する。

**具体的な変更**:

- `ColorZone.Match.cs` の `MatchOneSample` / `CalculateHybridDistance`:
  - 距離を「ランプ方向の成分」と「ランプからの外れ」に分ける。ランプ方向の成分は許容範囲を広げ（または免除し）、
    ランプからの外れだけを許容範囲で判定する。
  - ランプの向きは、クリック色と領域の色分布（または証拠）から推定する。特定の色・座標に依存しない。
- `PixelProcessor.Highlight.cs` の `GrowHighlightBand`（S5 帯成長）:
  - 今は「サンプル → 白」の軸の上にある同色相の明部へ空間連結で伸ばす。これを「ランプの上にある画素」へ伸ばす形に拡張する。
  - 帯成長は `highlightBandExpand` のときだけ走るので、グラデーション用の別の段（例: S5b ランプ成長）にするか、
    帯成長の条件を広げるかを決める。
- `PixelProcessor.FloodFill.cs` の `ApplyConnectedComponentMask`（S9 連結成分）:
  - 包絡ゲート（`shadowValueFloor`・`partSatCeiling`・`partHueBand`）は「別パーツを落とす」ためのもの。
    ランプに沿った画素は包絡の外に出るので、ランプの内側の画素はゲートで落とさない扱いが要る。
- 既存の `test_gradient_seam.py` の `MEASURED` を壊さないこと。ランプ追従は「素材 → 白・黒・別色」のグラデーションにも効くはずなので、
  既存の継ぎ目が減る方向なら良いが、別素材の巻き込みが増えないかを汎化レポートで確かめる。

**リスク**: 別素材の巻き込み。ランプの幅を広げすぎると、隣の色の部品まで「ランプの上」とみなす。
既存の包絡ゲート・彩度天井・foreign 打ち切り（`FinishChromaticTolerance`）と併用し、汎化レポートの退行床で確認する。

### 3.2 案 B: 再着色を「画素ごとの素材色 → 指定色」の写像にする

**目的**: グラデーションの各画素を、その画素の素材色に応じて指定色へ写し、グラデーションの相対関係（陰影・濃淡）を保つ。

**考え方**: 今の `RecolorPixel` は「サンプル色（アンカー）を不動点とする相対写像」。
グラデーションでは画素ごとに素材色 F(p) が違うので、F(p) を推定して F(p) → target の写像を掛ける。
既存の混色帯の式 `p' = p + α·(F' − F)` を、「素材色そのものが F(p) である画素」に一般化した形。

**具体的な変更**:

- `PixelProcessor.Recolor.cs` の `RecolorPixel` / `TryComputeRecolorAnchor`:
  - 選択領域の色分布から「素材のランプ」（主成分またはクリック色を通る線）を推定し、各画素のランプ上の位置 t を求める。
  - 出力は「target のランプ上の同じ t」にする。ランプの両端（暗い側・明るい側）の相対関係は元のまま保つ。
  - 今の 2 区間リマップ（`remapL`）と彩度の写し方（`okSplitChroma`）は、基準を「アンカー 1 点」から「ランプ」に置き換える形で再利用できる。
  - アンカー推定（`AnchorCumulativeFrac = 0.80`）は、グラデーションでは「明るい端」を地色とみなすので、
    ランプが検出されたときはアンカーをランプの中央（またはクリック位置）に置く。
- `PixelProcessor.Achroma.cs` の `AchromaFormGain`:
  - 無彩グラデーションでは偏差の増幅（1.5 倍）をやめ、ランプ写像（明度の線形写像）にする。
    増幅は「平らな地色＋陰影」のための知覚補償なので、ランプが検出されたときは 1.0 に近づける。
- 混色帯（`PixelProcessor.MixtureBand.cs`）とは別の段にする。混色帯は「選択の境の AA」専用で、
  グラデーションの内側の連続変化は扱わない（`dev_safe/docs/next-candidates.md` の G 章で幅を広げる案は不採用）。

**リスク**: ランプの推定を誤ると、別素材の色までランプに乗せてしまう。ランプの検出は「選択領域の色分布が線形に近いか」で判定し、
線形でない（平塗り＋陰影、複数素材が混ざる）ときは従来のアンカー写像に戻す。

### 3.3 案 C: 自動調整のグラデーション対応

**目的**: グラデーションでも自動調整が適切な許容範囲・ゲートを導き、切り詰めで途中で切らないようにする。

**具体的な変更**:

- `ZoneAutoTuner.Evidence.cs` の `BuildEvidenceDomain` / `ApplyEvidenceGates`:
  - 証拠ドメインの「地色と同じ陰影ランプ」の判定を、ランプ推定（案 A/B と同じもの）に置き換える。
  - 汚染判定（`EvMinMaterialFracChromatic = 0.10`）は、グラデーションでは「ランプに沿った画素」を素材と数えるようにする。
- `ZoneAutoTuner.Tolerance.cs` の `TryDeriveChromaticTolerance` / `FinishChromaticTolerance`:
  - グラデーションでは距離分布が連続なので P95 が意味を持たない。ランプが検出されたときは、
    許容範囲を「ランプからの外れの許容」として導く（ランプ方向の距離は許容範囲に含めない）。
- `ZoneAutoTuner.Cut.cs` の `CutToleranceAtVisibleBoundary`:
  - 切り詰めは「入力で見える縁」に沿う所まで許容範囲を下げる。グラデーションには見える縁が無いので切らない。
  - 今の条件「継ぎ目が輪郭の `EvCutSeamMaxFrac = 0.01` 以下」は、グラデーションでは輪郭全体が「入力の差が小さい組」になるため、
    切ってしまう。ランプ方向の差を「見える縁」とみなさない判定を足す。
- `AutoTuneFlow.cs` の `Method`（`conventional (AI region spread to the background)`）:
  - グラデーションで証拠が使えない理由を区別して記録する（診断の文字列は内部用。出力の契約には使わない）。

### 3.4 案 D: 無彩グラデーションの扱い

**目的**: グレーのグラデーションを黒つぶれさせず、指定色の明度ランプへ写す。

**具体的な変更**:

- `PixelProcessor.Achroma.cs` の `AchromaFormGain` / `AchromaFormOffset` / `AchromaRefPercentile`:
  - 無彩グラデーションでは、成分の基準 L（P80）からの偏差を増幅せず、入力の明度をそのまま target の明度ランプへ写す。
  - 今の `AchromaFormGain = 1.5` は「平らな地色＋陰影」の知覚補償なので、ランプが検出されたときは 1.0 にする。
- `ColorZone.Match.cs` のグレーモード（`IsGrayModeSample`）と `matchCutoff`:
  - グレーモードの照合は純 RGB 距離で、`matchCutoff` で切られる。グラデーションでは `matchCutoff` を入れない（ランプ追従を優先）。

### 3.5 案 E: 計測基盤（合成シーンと指標）

**目的**: 改修の良し悪しを実 C# の出力で測れるようにする。

**具体的な変更**:

- `dev_safe/Tests/regression/grad_scenes.py` に、今回の 7 枚に対応する合成シーンを追加する。
  - 正解の定義: 「入力の各画素の素材色 F(p) を target へ写した色」。ランプ写像の正解は、
    入力のランプ上の位置 t を target のランプ上の同じ t に写したもの。
  - 既存の `grad_scenes.py` は「素材 + 別の色の混色」の正解（`入力 + α·(M' − F)`）なので、RGB グラデーションの正解は別の関数にする。
- 指標:
  - **選択の被覆率**: グラデーション全体のうち選択された割合（`grad_06` の 1.3% を 100% に近づける）。
  - **継ぎ目**: 既存の `seam_pairs`（入力 ΔE < 0.02 の組で出力 ΔE > 0.05）をそのまま使う。
  - **指定色への一致**: クリック位置の出力と target の OkLab 距離。
  - **陰影の保持**: 出力のランプの相対関係（暗い側と明るい側の比）が入力と一致するか。
- `dev_safe/scripts/grad_bench.py` で DLL を並べて比べられるようにする（既存の仕組みをそのまま使う）。

## 4. 改修箇所の対応表

| 案 | ファイル | 関数・定数 | 変更の内容 |
|---|---|---|---|
| A | `Code/Core/Selection/ColorZone.Match.cs` | `MatchOneSample`・`CalculateHybridDistance` | 距離をランプ方向とランプからの外れに分ける |
| A | `Code/Core/Selection/PixelProcessor.Highlight.cs` | `GrowHighlightBand` | 帯成長をランプに沿って伸ばす（または S5b を新設） |
| A | `Code/Core/Selection/PixelProcessor.FloodFill.cs` | `ApplyConnectedComponentMask` | ランプ内の画素を包絡ゲートで落とさない |
| B | `Code/Core/Recolor/PixelProcessor.Recolor.cs` | `RecolorPixel`・`TryComputeRecolorAnchor` | ランプ写像。アンカーをランプの中央に置く |
| B | `Code/Core/Recolor/PixelProcessor.Achroma.cs` | `AchromaFormGain`・`AchromaFormOffset` | 無彩グラデーションでは増幅をやめランプ写像にする |
| C | `Code/Core/AutoTune/ZoneAutoTuner.Evidence.cs` | `BuildEvidenceDomain`・`ApplyEvidenceGates` | 証拠ドメインをランプ基準にする |
| C | `Code/Core/AutoTune/ZoneAutoTuner.Tolerance.cs` | `TryDeriveChromaticTolerance`・`FinishChromaticTolerance` | 許容範囲を「ランプからの外れ」で導く |
| C | `Code/Core/AutoTune/ZoneAutoTuner.Cut.cs` | `CutToleranceAtVisibleBoundary` | グラデーションでは切り詰めない |
| D | `Code/Core/Selection/ColorZone.Match.cs` | `IsGrayModeSample`・`matchCutoff` | 無彩グラデーションでは `matchCutoff` を入れない |
| E | `dev_safe/Tests/regression/grad_scenes.py` | 新規シーン・正解・指標 | RGB グラデーションの合成シーンを追加 |

## 5. 実装順序と検証

改善サイクル（`.claude/instructions/improvement-cycle.md`）に沿って、1 変更ずつ回す。

1. **計測基盤（案 E）** — 合成シーンと指標を先に足し、現状の数字を固定する。
2. **選択のランプ追従（案 A）** — まず選択だけを直し、継ぎ目と被覆率を測る。
   - 回帰: `python tools/remote_test.py -- -m pytest dev_safe/Tests/regression/ -q`（`IROCA_GATE_FULL=1`）
   - 汎化: `python dev_safe/scripts/generalization_report.py run --label <名前> --sieve` → `compare`
   - 既存の `test_gradient_seam.py` の `MEASURED` を壊さないこと。
3. **再着色のランプ写像（案 B・D）** — 選択の数字を動かさないことを確かめてから、指定色への一致と陰影の保持を測る。
   - 色の物差し: `python dev_safe/scripts/color_report.py run --label <名前>` → `compare`
   - 品質ゲート: `test_recolor_quality_gate`
4. **自動調整（案 C）** — 証拠ドメイン・許容範囲・切り詰めをランプ基準にし、`grad_06` の被覆率を上げる。
5. **視覚レビュー** — `python tools/visual_review.py snapshot` → `compare` → 変化したパネルを目で確認 → `approve`。
6. **ホールドアウト** — 採否判断のときだけ `python dev_safe/scripts/holdout_eval.py` を 1 回見る。

## 6. リスクと注意点

- **過学習を避ける**: ランプの検出・幅・許容範囲は、テクスチャの統計量（色分布の線形性・ランプの長さ・外れの分布）から導く。
  特定のグラデーションテクスチャの色値・座標・ファイル名で分岐しない。
- **既存のグラデーション処理を壊さない**: `test_gradient_seam.py` は「素材 → 白・黒・別色への混色」の継ぎ目を見ている。
  ランプ追従はこのケースにも効くはずだが、`MEASURED` の退行床（実測 × 1.3 + 余白）を超えないことを確かめる。
- **別素材の巻き込み**: ランプの幅を広げると隣の色の部品まで入る。包絡ゲート・彩度天井・foreign 打ち切りと併用し、
  汎化レポートの退行床（`SELECTION_SLACK`）の違反が 0 であることを確認する。
- **定数は台帳へ**: 新しい定数を足す・既存の値を変えるときは `docs/algorithm-constants.md` に種類と根拠を書く
  （`scripts/source_checks/test_algorithm_constants.py` が突き合わせる）。
- **段を足すときは台帳へ**: `docs/pipeline-stages.md` の該当節と `DebugStages` を同じコミットで直す
  （`scripts/source_checks/test_pipeline_stages.py` が突き合わせる）。
- **公開リポに被写体名を書かない**: テストテクスチャは合成の `grad_*` だけを使い、実アバターの名前は書かない。
