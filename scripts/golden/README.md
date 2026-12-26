# golden — C# 自己ゴールデン回帰テスト

製品の唯一の正である **C# 実装（`Code/Core/Pipeline/PixelProcessor.cs` ほか）の出力が、気づかないうちに変化していないか**
を検出する回帰テスト。かつてアルゴリズム試作に使っていた Python 参照実装（`dev_safe/vacc_python`、
使い捨てのスキャフォールド）は削除済みで、本テストも Python には依存しない。

## なぜ必要か

このプロジェクトはかつて「Python で素早く試作 → C# へ手動移植」という運用だったため、移植時に
**C# 側が段や定数を気づかないうちに失う**事故が実際に起きた（例: `FillSmallHoles` 段が reset で消失、
OkLab ハイライト L キャップが C# に未移植）。アーキテクチャレビュー §4.2(D) が指摘した
「二重実装のドリフト」のうち、**製品である C# の退行**をこのテストで機械的に捕捉する。

Python 再実装はもう存在せず、**C# が唯一の正**である（当時も Python は使い捨てで、グレーモード・
ハイライト等で意図的に乖離していたので「C#≡Python」は強制していなかった）。本テストはあくまで
**C# 自身の出力の固定（スナップショット）** である。

## 構成

| ファイル | 役割 |
|---------|------|
| `synth_textures.py` | 決定論的な合成入力（ベタ/グラデ/AA/ハイライト/無彩背景）。画像バイナリは置かず再現生成 |
| `golden_lib.py` | C# Harness 実行・raw I/O・正準パラメータ・ケース定義・ハッシュ化・ゴールデン再生成 |
| `golden_hashes.json` | コミット済みゴールデン（新しい選択 `material`。各ケースの出力 SHA-256 と shape）と、そのハッシュの仕上がりのバージョン `outputVersion`（`Code/Infra/RecipeOutputVersion.cs` の `Current` と同じ数。`scripts/source_checks/test_recipe_output_version.py` が見る） |
| `expected/*.png` | 各ケースの期待出力そのもの（`material`）。別 toolchain（CI の Linux）での画素比較に使う |
| `golden_hashes_old.json` / `expected_old/*.png` | 同じ入力を旧い選択 `classic` で回したゴールデンと期待出力 |
| `cases/*.png` / `*.zones.json` | 各ケースの入力と zones JSON。Unity 実機のテスト（`scripts/editor-tests/RuntimeParityTests`）が製品経路へ通して `expected/`・`expected_old/` と比べる |
| `test_golden_csharp.py` | pytest ゲート（C# を走らせ golden と照合） |
| `test_selection_key_audit.py` | 選択キャッシュキーの網羅性監査。Harness の `--selkey-audit` で `ColorZone` の public フィールドを 1 つずつ摂動し、`BuildSelectionKey` への反映漏れ（選択キャッシュの誤ヒット）を分類台帳 `SELECTION_IRRELEVANT` と突き合わせる |
| `test_palette_parity.py` | 色の表あり・なしのパリティ。色の表（`PixelProcessor.Palette.cs`）がある経路と画素ごとの経路は同じ式の別実装なので、全ケースと、ハイライト帯の成長が効く合成 2 ケースを、通常の実行と `IROCA_NO_PALETTE=1`（表を作らない）で回してビット単位で比べる。片側だけを変えた変異 5 種（照合・帯成長の候補判定・無彩の領域 L・再着色アンカー・再着色の色ごとの表）をすべて検出することを確かめてある |
| `test_leak_check.py` | 自動調整の後の漏れの確かめ（`Code/Core/AutoTune/ZoneAutoTuner.Leak.cs`）と選択だけを回す入口（`PixelProcessor.SimulateSelection`）を、Harness の `--leak-probe` / `--leak-judge` で合成の小さな画像に当てる。選択だけの入口の選んだ画素 = 平塗りの画像で色替えが変えた画素・塊の取り出し（証拠の周り 8 画素・8 近傍・面積の下限・最大 6 個）と問い合わせ点・判定（同じ部品・一部だけ塗られた部品・細かい提案・見える縁・提案が無い / 背景まで広がった）・外すと判定した部品のうち塗る選択（`--painted`）が下限（400 画素）に満たないものには「塗らない」を書かない |
| `test_leak_lines.py` | 漏れの確かめの線の段（`Code/Core/AutoTune/ZoneAutoTuner.LeakLines.cs`・`LeakLinesGrow.cs` と `AutoTuneFlow` の段取り）を、Harness の `--autotune-script`（製品の流れを AI の代わりにシナリオで指定した提案で回す）で合成の画像に当てる。線の候補 → 線の点で細かい提案 1 回 → 通る（含める範囲は線を含み、外した部品の中と通った提案のうち線のインクの所だけ。提案が部品の外へはみ出た線の続きは含め、隣の別の色の帯は含めない・外す範囲から除かれる）・関門で落ちる 3 例（候補が過半でない・ぼかしの面・部品そのもの）・線の段の途中の AI のエラーは線の段だけ飛ばす・空の提案はその候補だけ落とす・候補や外す部品が無ければ線の段に入らない・外す部品に塗る選択がほとんど入らなければ「塗らない」を書かない（由来の `unwritten`）・書く部品の由来には `unwritten` を足さない |
| `test_harness_selfchecks.py` | Harness の自己検査モードを回す。`--previewselftest`（RecolorPreview の既知の不変量）、`--samops-aainclude-crop`（クロップ実行が全画像の `--samops-aainclude` とビット同一）、`--samops-refineall`（精密化 4 段を外接矩形＋余白で回しても全画像とビット同一）、`--selcache-mask`（マスクだけを変えた再生成が選択キャッシュを持ち越してもフル再計算と同じ。右クリックの宛先が読む値も、除外の画素は 0）ほか |

合成入力は C# の主要経路（基底再着色 / 無彩ターゲット / グレーモード / OkLab L リマップ /
ハイライト復元・wash / AA 境界デコンタミ / 彩度整合ゲート / 暗部脱彩 / 出力彩度 / アンカー正規化 /
彩度ガード）を個別に踏ませるよう選んである。

実物に近いシナリオ（`real_cube_*`・`mixband_tie_lightness`。2026-11-23）は、Unity の Mono とハーネスの .NET の
丸めの違いが出る境目の値（色の数の多い絵と端数のあるゾーンの値・混色帯の判定がしきい値ちょうどに並ぶ絵）を `RuntimeParityTests` に
踏ませるためのもの。

加えて端ケース（`edge_*`: 1×1・1 行・1 列・奇数寸法、全透明・列ごとの半透明・透明黒背景、
無彩だけのテクスチャ）を持つ。ハッシュ固定のほかに、全ケースで次の性質を検査する:

- `test_alpha_is_preserved`: 出力の α が入力と一致する（再着色は色だけを変える）
- `test_neutral_texture_untouched_by_chromatic_sample`: 無彩だけのテクスチャに有彩スポイトを
  当てても何も変わらない。2026-09-24 に見つけた未達（デコンタミが 222 前後の灰を最大 16 段階暗くし、
  235 の白も最大 4 段階動かす）は、2026-10-03 の混色帯（境界の画素を被覆率で塗る）で解消し、
  xfail を外して通常の assert で固定している
- `test_neutral_ground_untouched_around_chromatic_part`: 無彩の地の上の有彩の部品をスポイトしても、部品から
  離れた地は変わらない。同じ時に記録した `chroma_on_white_to_blue` の白地の動き（最大 5 段階）は、明部免除が
  灰白を赤の明部として通していたもので、2026-10-20 に「色のはっきりしたサンプルでは色味の無い画素を明部免除
  しない」で解消した

## 塗る範囲の選び方

ゾーンの `selectionMethod` は、新しい選択 `material`（新しく作るゾーンの既定）と旧い選択 `classic` の 2 つ。ハーネスは、
選び方を書いていないゾーンの既定を環境変数 `IROCA_MATERIAL_SELECTION`（`1` = material、`0` = classic）で替える。
golden はハーネスを呼ぶときに選び方をいつも名指しし、シェルの値を引き継がない（`golden_lib.harness_env`）。

- 両方で回すもの: 出力の固定と性質の検査（`test_golden_csharp.py`）・色の表のパリティ・範囲外の値の丸め・
  選択だけの入口と色替えの一致・プレビュー/ネイティブメモリ/領域の地図の自己検査
- `classic` だけで回すもの: 旧い選択だけが読む項目や段を見るもの（`test_match_cutoff.py`・`test_leak_lines.py`・
  `test_leak_check.py` の漏れの確かめ）
- 環境変数を何も渡さないと `material` になることは `test_no_environment_variable_means_material` が見る

## 実行

```bash
pytest scripts/golden/test_golden_csharp.py -q
```

- `dotnet` と Unity CoreModule DLL（`Harness.csproj` がビルドできる環境）が必要。無ければ **skip**。
- C# の出力がゴールデンと 1 バイトでも異なれば **FAIL**（= C# の挙動が変わった）。

## ゴールデンの再生成

意図的にアルゴリズムを変更した、または toolchain（Unity / dotnet）を更新したときのみ:

```bash
python scripts/golden/golden_lib.py --force
python scripts/golden/golden_lib.py --selection classic --force   # 旧い選択の側
```

`golden_hashes.json` が上書きされる（`outputVersion` は前の値を保つ。上げるのはリリースの手順で、`Current` と一緒に上げる。`docs/RELEASING.md` の手順 1）。**再生成前に、その出力変化が意図通りかを必ず確認すること**
（このテストの存在意義は「意図しない変化を止める」ことなので、安易に再生成するとテストが意味を失う）。

## 注意

- ゴールデンは toolchain（Unity 2022.3.22f1 / dotnet ランタイム）に紐づく。別環境では浮動小数の
  最下位ビット差でハッシュが変わりうる。CI（Linux）は `IROCA_GOLDEN_TOLERANT=1` を立て、
  ハッシュが合わないケースだけ `expected/*.png` と画素で比べる（最大差 2・差のある画素 1% まで許容。
  段の欠落や定数ずれは多数の画素を大きく動かすので、この範囲には収まらない）。
- `IROCA_REQUIRE_HARNESS=1` のときは dotnet / Unity DLL / golden 不在を skip ではなく fail にする
  （CI で「実 C# を一度も走らせずに緑」になるのを防ぐ）。
- 出力は決定論的（同一入力で 2 回走らせてバイト一致することを `test_output_is_deterministic` で確認）。
- 作業用の一時ファイルは pytest の `tmp_path` に出すので、リポジトリは汚さない。
