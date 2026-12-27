# 段の台帳（再着色アルゴリズムの処理の 1 ステップごと）

選択・マスクの契約・再着色・自動調整の「段」（処理の 1 ステップ）が、なぜあるのか・外してよいのかを、コードの外から読めるようにする台帳。
定数の台帳（`docs/algorithm-constants.md`）の段版。定数は「値の根拠」、ここは「段の根拠」を書く。

**これは下書き（2026-12-04）。** コードとコミット履歴（`git log -S <関数名>`）、`dev_safe/Tests/regression/roles.json`、
テストのソースを読んで書いた。分からないことは「不明」と書き、推測では埋めていない。段の名前の食い違いは検査
`scripts/source_checks/test_pipeline_stages.py` が見る（7 章の表と `DebugStages`、各段の「名前」の行の関数名・ファイル名。
役目・きっかけ・テストの記述は人が見る。下の「この台帳の保ち方」）。

- コードの層・依存・メモリの決まりは `docs/architecture.md`、定数は `docs/algorithm-constants.md`、テストの構成は
  `docs/testing-architecture.md` が正。ここはそれらを置き換えない。
- 行番号は 2026-12-04 の作業ツリーのもの。ずれたら関数名で探す。
- 公開リポなので被写体名は書かない（素材や性質で書く）。被写体つきの計測は dev_safe の記録（`docs/generalization-2026-10-23.md` など）へ。
- 日付つきのコミットは短縮 SHA（`git show <SHA>` で読める）。「きっかけ」は、その段（またはその段の今の形）を最初に入れた
  コミットのメッセージの要点。段が育った経緯が長いときは主なものだけ。

## 1. 全体の順番

1 ゾーンの処理（`PixelProcessor.Pipeline.cs` の RunZone）は次の順。強さ（strength）の配列を段が順に書き換える。

```
選択（RunSelection。選択キャッシュにヒットすると S1〜S13 の大半を飛ばして復元）
  S1 照合 → S2 彩度の天井 → S3 閉領域の中性 → S4 ハイライトの伝播 → S5 帯成長 → S6 閉領域のハイライト
  → S7 白へ抜ける穴埋め → S8 除外の壁 → S9 連結成分 → S10 穴埋め → S11 境界回復 → S12 ぼかし → S0 キャッシュへ保存
マスクの契約  M1 除外の掛け直し（最後に消す）
  └ 選択だけを回すとき（SimulateSelection）はここで止まり、M2 含めるを足して返す
再着色  R1 無彩の固め → R2 デコンタミ → R3 再着色の統計（途中で M2 含めるを足す）→ R4 混色帯 → R4b 淡い地の被覆率 → R5 合成 → R6 無彩のフチ消し
```

自動調整（A 章）は、この処理の外にある別の流れ（`AutoTuneFlow`）で、ゾーンの設定値（許容範囲・免除・ゲート・「塗らない」）を決める。
決めた値が上の段の挙動を変える（段が走るか・強さ・ゲートの幅）。

## 2. 読み方

各段に次を書く。

1. **名前**: コードの関数（ファイル:行）と、`DebugStages` の名前（あれば）。
2. **何をするか・走る条件**: 強さを上げる／下げる／塗り方を変える、と、走る条件。
3. **なぜあるか**: 足したきっかけ（コミットの日付・要点）。分からなければ「不明」。
4. **守っているテスト**: その段を名指しで見ているもの。`[役目]` は `roles.json` の役目（契約・物差し・お手本・基盤・到達目標）。
   「削除実験」は 2026-10-24 に段を 1 つ外して回帰 FULL を回した記録（`dev_safe/docs/generalization-2026-10-23.md`、
   `dev_safe/docs/stagedel_2026-10-24/`）。**その後に足したテストは表に入っていない。**
5. **主な定数**: `docs/algorithm-constants.md` の名前（種類）。
6. **前後の依存**。

テストの略称:
- 回帰 = `dev_safe/Tests/regression/`（実 C# ハーネスで回る。dev_safe は非公開）
- golden・selfchecks = `scripts/golden/`
- 検査 = `scripts/source_checks/`
- EditMode = `scripts/editor-tests/`

凡例の注意: 選択の段 S2〜S9 は、選択キャッシュにヒットしたときは**走らない**（復元した強さに反映済み）。ヒットしたことは
`DebugStages.SelectionCacheRestore` の 1 段として残る。ハーネスの `--explain` はキャッシュを使わず、段ごとの記録を取る。

---

## 3. 選択（`Code/Core/Selection/PixelProcessor.RunSelection.cs`）

入口は `RunSelection`（RunSelection.cs:26）。マスクを掛ける前の強さと後段の範囲（`SelectionResult`）を返す。
照合の種類（`SelectionMatch`: Paint = 製品が塗る照合、Probe / ProbeWide = 自動調整の漏れの確かめ用の探り針。`PixelProcessor.cs:203`）が
選択キャッシュの鍵に入る。

### S0 選択キャッシュ（復元・保存）
- **名前**: `SelectionCache`（`Code/Core/Selection/SelectionCache.cs`）、鍵 `BuildSelectionKey`（`PixelProcessor.SelectionKey.cs`）、
  復元 RunSelection.cs:76、保存 :509。`DebugStages.SelectionCacheRestore`。
- **何を**: 選択に効く入力（ターゲット色など「再着色だけ」の変更は含めない）が同じなら、マスクを掛ける前の強さと後段の範囲を保存から復元し、
  選択フェーズ全体を省く。出力は計算し直したときとビット一致する（契約）。除外マスクが 1 画素でも変われば使わない
  （中身が同じ別の配列は使い回す）。
- **なぜ**: `c85bf2b3`（2026-06-28）「再着色のみ変更時の選択フェーズ再計算を省略」。4K で再着色だけ変えたプレビューが 27〜67% 短縮。
  性能だけが目的で、出力は変えない。除外の扱いは `06fee4e1`（2026-11-11）で「照合が 0 なら使い回す」近道を外して現在の形
  （除外の壁を足したため）。
- **テスト**: golden `test_selection_key_audit.py`（鍵の網羅。ColorZone の全フィールドを 1 つずつ摂動して、旧い選択と新しい選択の鍵が変わるか。`--selkey-audit`）、
  golden `test_harness_selfchecks.py`（`--selcache`・`--selcache-mask`: ヒットが計算し直しと同じ出力）、`scripts/unit-run`、
  EditMode `SelectionCacheSamplesTests`・`PreviewSelectionCacheTests`、回帰 `test_harness_mask_cache.py` [基盤]、`test_session_recolor_parity.py` [契約]。
- **定数**: 計算だけ（キャッシュの数・圧縮の規模。出力に効かない）。
- **前後**: 鍵に入れ忘れると古い選択が出る（鍵の網羅は上の監査が見張る）。段の走る条件を変えたら、鍵に入れる判定（例: `EnclosedNearWhiteMayRun`）と揃える。

### S1 照合（Match）
- **名前**: ループは RunSelection.cs:80〜190、中身は `ColorZone.Matcher`（`ColorZone.Match.cs:206`。作ってから書き換えないスナップショット）、
  色の表（パレット）ごとの 1 回計算と `TryQuantSmoothedColor`（`PixelProcessor.Selection.cs:24`、早抜け `QuantSmoothMayApply` :71）。
  `DebugStages.Match`。除外マスクの画素は強さ 0。
- **何を**: 画素ごとに、サンプル色（主＋内部サンプルの和集合）からの距離で強さを決める（HSV 距離・彩度ゲート・明部の免除 BF・暗部の免除 SF・
  暗い無彩サンプルの明るさ盲 DG・微 tint の無彩サンプルの彩度整合ゲート CG・量子化のならし QS）。連結成分のコア判定用の
  `matchConf`（確信できる近さ）と、ハイライト候補 `highlightPot` も同時に作る（それぞれ FF 有効・ハイライト補助有効のときだけ）。
  `Paint` の照合は、明部の免除でしか選ばれない淡い画素を芯（matchConf）にしない（`paleForgivenNotCore`）。
- **なぜ**:
  - 照合の骨格は初期から（`8b2a987d` 2026-04-06「アルゴリズムの抜本的な改善により変換漏れが大幅に低減」。メッセージは要点なし）。
  - QS: `2bb99c75`（2026-10-09）暗い画素は 8bit の 1 階調で彩度・色相が大きく動き、同じ布の中で選ぶ・選ばないがばらついて 1px の点が残った。
  - CG（彩度整合ゲート）: `3708a204`（2026-06-15）グレーモードが非クリーム領域へ滲む問題。
  - 芯にしない（Paint）: `79b47a4e`（2026-12-03）明部の免除でしか選ばれない淡い画素が芯になり、離れた白い部品の淡い陰がまだらに塗られた。
  - 明部の免除 BF・暗部の免除 SF・複数サンプル MS・DG: **きっかけは不明**（最古の記録はコメントの付いた前計算化 `3f5dda5d` 2026-08-11 と、
    ColorZone.Match.cs へ移した `e3d88330` 2026-10-28。入れたコミットの理由は未特定）。
  - 削除実験（B-1、2026-10-24。33 被写体 × 6 クリックの設計 IoU）: DG・BE は外しても悪化しないが改善幅はノイズ並み。MS は 1 体でだけ効く
    （過学習の署名）。QS・DG は回帰 FULL で落ちたので外していない。
- **テスト**: 検査 `test_zone_matcher_snapshot.py`（スナップショット性）、golden `test_palette_parity.py`（色の表の経路と直接の経路が同じ値）、
  回帰 `test_mask_boundary_dot_noise.py` [契約]（QS: 暗い布の 1px の点）、`test_gradient_seam.py` [契約]（QS: 黒の光沢のグラデに継ぎ目が出ない。
  削除実験で継ぎ目 67→107）、`test_unpainted_dots.py` [物差し]、`test_graymode_false_positive.py` [契約]（DG: 近黒サンプルの灰のツヤ・純白の巻き込み）、
  `test_achroma_target_lightness.py` [契約]（DG）、`test_bright_forgiveness_neutral.py` [物差し]・`test_bright_forgiveness_pale_other_hue.py` [契約]（BF）。
  MS・SF・CG を名指しで見る専用のテストは**見つからない**（SF は削除実験で proxy_parity だけが落ちた）。
- **定数**: `MatchStrengthFloor`（不明）、`ChromaGateActivateSat`（実測）・`ChromaGateFloorFrac`（不明）・`ChromaGateFloorCap`（実測）、
  `BrightDistanceForgivenessMin`（不明、BF）、`ShadowValueThresholdFrac`（不明、SF）、`QuantSmoothLevels`（量子化、QS）、`CoreMatchDistance`（実測、CR）、
  `HueReliableSatFrac`（不明）、`ForgivenessHueGate`ほか（`ColorZone.Match.cs`）。
- **前後**: 以降のすべての段の入力。`matchConf` は S9 だけが読む。除外画素の 0 は S4・S5・S6 が書き戻しうる（S8 が壁で止める）。

### S2 彩度の天井（ChromaCeiling）
- **名前**: `ApplyChromaCeilingGate`（`PixelProcessor.Selection.cs:287`、呼び出し RunSelection.cs:201）。`DebugStages.ChromaCeiling`。
- **何を**: **グレーモード（無彩〜微 tint のサンプル）だけ**（それ以外は内部で何もしない）。無彩素材の彩度の包絡を超える、独立した高彩度の画素を
  強さから除く。低彩度の芯に近い（`ChromaCeilProtectRadius` 以内）画素は残す。ColorPick モードだけ（Rect モードでは走らない）。
- **なぜ**: `d553823a`（2026-07-29）グレーモードで染めた別素材（クリーム色の別の布）が巻き込まれた。主経路の後ろに置いて、伝播・連結・穴埋めが
  別素材を再び選ばないようにする。同じコミットで緩和マッチ（穴埋め・境界回復側）にも距離加算の版を配線。
- **テスト**: 名指しで守るもの**見つからない**（回帰で `chromaCeiling` の語が出るのは、自動調整が導く値の話 `test_autotune_evidence.py`
  の 2026-09-15 の注記と、設定を全部 0 にする記述のみ）。削除実験の表にも無い（B-1 では「効いていない」側）。
- **定数**: `ChromaCeilSampleFrac`（不明）・`ChromaCeilAbs`（不明）・`ChromaCeilPenalty`（設計）・`ChromaCeilProtectRadius`（実測、段 CC）。ゾーンの
  `chromaCeiling` は自動調整の A6 が導く（グレーモードの `chromaThreshold` とは別）。
- **前後**: S3 の前提（S2 が落とした純白の素材のツヤを S3 が閉領域として戻す）。S4 以降が別素材を再伝播しないよう、伝播より前。

### S3 閉領域の中性（EnclosedNeutral）
- **名前**: `RecoverEnclosedNeutral`（`PixelProcessor.Selection.cs:438`、呼び出し RunSelection.cs:208）。`DebugStages.EnclosedNeutral`
  （走ったときは必ず記録。変化の有無は問わない）。
- **何を**: グレーモードだけ。S2 の彩度整合ゲートが純白の UV 余白と一緒に落とした「素材自身の純白のツヤ」を、選択に囲まれた閉領域という
  空間条件だけで強さ 1 に戻す（画像の端へ続く開領域＝余白は戻さない）。戻した画素は `matchConf` を立てない。
- **なぜ**: `7aaea5d6`（2026-07-29）生成り・オフホワイトの布の素材のツヤは余白と同じ色（純白）になり、色では分けられない。空間（閉か開か）だけが
  非対称。白い衣装の再現率 0.665→0.867 など。不採用にした代替案も同コミットに記録。コアにしない点は 2026-11-10 の点検（選-3）で足した。
- **テスト**: 回帰 `test_enclosed_neutral_no_core.py` [契約]（戻した画素をコアにしない。記録: 外しても 33 被写体 198 クリックの IoU は動かなかった）。
  削除実験の表にも無い。閉領域探索の共有部分は S6・S7 と同じ（`LabelFreeComponents`）なので、S6・S7 のテストも間接に守る。
- **定数**: `matchThr`（設計、段 EN）ほか。
- **前後**: S2 の後。S6・S7 と同じ「閉領域の復帰」の仲間（下の「気付いたこと」）。

### S4 ハイライトの伝播（HighlightPropagate）
- **名前**: `PropagateHighlights`（`PixelProcessor.Highlight.cs:19`、呼び出し RunSelection.cs:219）。`DebugStages.HighlightPropagate`。
- **何を**: `highlightRecovery`（ハイライト補助）が有効なときだけ（`highlightPot` を借りたとき）。明部の候補（`highlightPot > 強さ` の画素）を、
  隣の強さからタイルごとに広げて強さを上げる。
- **なぜ**: 名前の初出は `2bb7bb0a`（2026-04-28「ハイライトの色変換を調整」。メッセージは要点なし）。きっかけは**不明**。
- **テスト**: 専用のものは**見つからない**。削除実験（B-1）では「効いていない」（±0.001 未満）。ハイライト補助全体は `test_gradient_seam.py`・
  `test_autotune_evidence.py` が間接に守る。
- **定数**: `HlPropTile`（計算）ほか。
- **前後**: S5 の前（帯成長は伝播の後に、伝播後の強さをコアとして伸ばす）。S8（壁）はこの段が除外を通って書き戻すのを止めるため後ろに置いた。

### S5 帯成長（HighlightBandGrow）
- **名前**: `GrowHighlightBand`（`PixelProcessor.Highlight.cs:304`、候補の判定 `IsHighlightBandCandidate` :537、下限 `HlBandVFloor` :563、
  呼び出し RunSelection.cs:230）。`DebugStages.HighlightBandGrow`。
- **何を**: `highlightBandExpand` かつ `highlightRecovery`（かつキャッシュ未ヒット）のとき。選択の芯から、「サンプル→白」の軸の上にある同色相の明部へ、
  強さを空間連結で伸ばす。薄いハイライトのベタ塗り化・取りこぼしを防ぐ。**塗る選択（Paint）だけ**、サンプルに明るさの余地が無いときの
  候補の下限を下げる（`HlBandVFloor`。探り針は今までの条件）。
- **なぜ**: `e44bcd67`（2026-06-03）「outputSaturation / highlightBandExpand の C# 実装と視覚レビュー基盤」（メッセージに理由なし）。自動調整の閉ループ
  検証への組み込みは `c86069c5`（2026-07-02）。下限の引き下げは `8720c3ea`（2026-12-04）最大成分が 255 に近いサンプル（鮮やかな色・肌）で候補がほとんど無く、
  淡い縁取りが塗り残された（再現データで 7,260→421 画素）。
- **テスト**: 削除実験: 外すと **73 件**が落ちた（ワンショットの床・色相のずれたハイライトの芯・ツヤの継ぎ目・同素材の別の島・塗り残しの点。
  proxy_parity も）。名指しの回帰は `test_oneshot_floor`・`test_assisted_include_floor`、`test_gradient_seam.py`、`test_unpainted_dots.py`。
  `HlBandVFloor` を名指しで見るものは**見つからない**（`8720c3ea` は汎化レポートと再現データで確かめた）。
- **定数**: `HlBandCoreThreshold`（不明、HB）・`HlBandAxisEps`（不明）・`HlBandMinSampleSat`（不明）・`HlBandMinSatFrac`（不明）。
- **前後**: S4 の後。自動調整の閉ループ検証 A9（`VerifyHighlightRecoveryGrowth`）が、この段が有害に広がるゾーンでハイライト補助を落とす（`highlightRecovery` を false にする）。
  R4 の `IsBoundaryBandMixture` は、この段の候補の色を「境の混色」とみなす判定で参照する（`448b09bc`）。

### S6 閉領域のハイライト（EnclosedHighlight）
- **名前**: `RecoverEnclosedHighlight`（`PixelProcessor.Highlight.cs:610`、呼び出し RunSelection.cs:241）。`DebugStages.EnclosedHighlight`
  （復帰した画素が 1 つ以上あったときだけ記録）。
- **何を**: ColorPick かつ `highlightRecovery`（かつキャッシュ未ヒット）。選択に囲まれ、グロー（本体より明るい周囲）に縁取られた「色相の回った
  有彩の芯」を、色相帯を広げて成分ごと戻す。戻した画素は `matchConf` を立てない。
- **なぜ**: `dcb1fdc2`（2026-09-01）描き込みのハイライト芯は地色より明るく脱彩し色相が回る（30〜40°）。色相帯 ≈18° の既存経路は届かず、自動調整で許容 0.12
  まで広げてもグローの芯が塗り残った（ユーザー報告: 赤く塗った靴の真ん中に青い楕円）。色だけでは「囲まれた淡色の模様」と区別できず空間条件で決める。
- **テスト**: 回帰 `test_autotune_evidence.py` の「色相のずれたハイライトの芯の回収」系 [物差し]、`test_unpainted_dots.py`。削除実験: 外すと同系の
  2 件と塗り残しの点が落ちた（B-1 の IoU では「効いていない」）。
- **定数**: `EnclosedHlMinPixels`（設計）・`EnclosedHlMaxSelFrac`（不明）・`EnclosedHlSatFrac`（設計）・`EnclosedHlRingRadius`（実測）。
- **前後**: S7 と同じ条件の中に並ぶ。ゾーンごとに「走るか」が S7 と違う。

### S7 白へ抜ける穴埋め（EnclosedNearWhite）
- **名前**: `RecoverEnclosedNearWhite`（`PixelProcessor.Highlight.cs:806`、条件 `EnclosedNearWhiteMayRun` :883・`NearWhiteRecolorIsGentle` :904、
  呼び出し RunSelection.cs:250）。`DebugStages.EnclosedNearWhite`（戻した画素があったときだけ記録）。
- **何を**: ColorPick・`highlightRecovery`・`EnclosedNearWhiteMayRun(zone)` のとき。白へなめらかに抜ける淡いグラデーションの途中で選択が切れた穴を、
  選択に囲まれた閉領域だけ戻す（1 回目）。塗り先がほぼ白を変えない（優しい）ときだけ、純白の余白へ開いた淡いグラデーションにも 2 回目を行う。
- **なぜ**: `1e9bb4eb`（2026-11-01）地色から白へ抜ける布を色替えすると、変換前には無かった白い穴の形が出た（明部免除は彩度 0.02 未満に効かない）。
  `4d5bd978`（2026-11-01）純白の余白へ開いた布では輪郭が残るため 2 回目を足した。試して落とした案（純白だけ外す・色相差を軽く見る等）は両コミットに実測つきで残っている。
- **テスト**: 回帰 `test_pale_gradient_no_white_hole.py` [契約]、`test_near_white_sample_chroma.py` [契約]、`test_pale_gradient_keeps_chroma_ratio.py` [契約]（塗った後の濃淡の比）、
  golden `test_selection_key_audit.py`（走る条件を鍵に入れているか）。
- **定数**: `EnclosedNearWhiteSolidPerBoundary`（実測。**1 枚の実測**と、コミットが自分で書いている）・`EnclosedNearWhiteSameValue`・
  `EnclosedNearWhiteMaxChromaGain`・`EnclosedNearWhiteMaxLightnessDrop`（設計）。
- **前後**: 走る条件が塗り先の色に依るので、選択キャッシュの鍵に入っている（`2493af77` 2026-11-14 で、その段が走るゾーンだけに限った）。

### S8 除外の壁（ExclusionWall）
- **名前**: `ReapplyExclusion`（`PixelProcessor.Masks.cs`）の 2 回目の呼び出し（RunSelection.cs:284）。`DebugStages.ExclusionWall`
  （除外マスクがあるときだけ記録）。
- **何を**: ColorPick かつ連結成分（S9）が有効なとき、S9 の直前に、除外の画素の強さを 0 に掛け直す。S4・S5・S6 は除外を通って強さを書き戻しうる
  （線の向こうの成分をつなぐ橋になる）ので、これで線の向こうにコア（またはシード）が無い成分は S9 が落とす。閉領域の判定は除外を通れるまま
  （除外は選択の外でなく、囲まれた穴として戻す）。
- **なぜ**: `06fee4e1`（2026-11-11）除外の線の上を帯成長・閉領域の復帰がつなぎ、線の向こうの成分が選択に残っていた。穴埋め・境界回復・帯成長・閉領域には
  手を入れていない（効果が数百画素で見合わない、と段 1 の測定を記録）。
- **テスト**: 回帰 `test_exclusion_wall.py` [契約]（合成の橋のシーン）、golden/ハーネス `--selcache-mask` の `wall`・`same`（除外が変わったらキャッシュを使わない）。
- **定数**: 無し。
- **前後**: S9 の直前でなければ意味が無い。除外を効かせる場所は 3 か所ある（S1 の照合で 0、S8 で掛け直し、M1 で最後に消す）。下の「気付いたこと」。

### S9 連結成分（FloodFill）
- **名前**: `ApplyConnectedComponentMask`（`PixelProcessor.FloodFill.cs:66`、呼び出し RunSelection.cs:288）、最後に `DropDetachedTranslucent`（:335）。
  `DebugStages.FloodFill`。
- **何を**: ColorPick かつ `useFloodFill` のとき。強さ > 0 かつ不透明（α ≥ 128）の画素を 4 連結でラベリングし、**確信できるコア
  （`matchConf`）を含む成分だけ**を残す（コア規則 CR）。シード（クリック）があればその成分だけ残す。コアが一つも無ければ絞らない（再現率の保護）。
  続けて 3 つの「包絡ゲート」: 陰影の明度下限（SG）・別パーツの彩度上限（PS）・別パーツの色相幅（PH）。成分の過半（色相幅は 1/4）が包絡の外なら成分ごと落とす。
  スポイト位置を含む成分は包絡ゲートで落とさない。最後に、残った不透明な選択にもシードにも地続きでない半透明の選択画素を外す（DT）。
- **なぜ**:
  - 連結成分: `1177fbd0`（2026-06-24）「選択精度のボトルネックは再着色でなく『どの画素を塗るか』。色マッチには天井があり、次の実利は連結性から出る」。
  - 陰影の明度下限: `02f3b7df`（2026-09-11）自動調整が導く「同色相で暗いだけの離れた別部位を落とす」ための値。
  - 別パーツの彩度上限・色相幅: `3ece2a2d`・`79f7297f`（ともに 2026-10-02）色の近い鮮やかな別パーツ、色相だけがずれた別パーツが成分ごと入っていた。
    スポイト位置の成分は落とさない決まりは同日の点検の穴。
  - 割合の過半化（`ShadowFloorKeepFrac` 1/4→1/2）: 2026-10-20 の実測（ワンショット 57 件で設計 IoU 0.834→0.839）。
  - 離れた半透明: `6d7b36a6`（2026-10-21）半透明の選択画素がコアの規則にも包絡にも掛からず、別の部位の半透明の重ねを丸ごと塗っていた。
    コアが無いゾーンでも走るよう直したのは 2026-11-10 の点検（選-8）。
  - 削除実験（B-1）で、FF は「効く段」側。
- **テスト**: 回帰 `test_part_hue_band.py`・`test_part_sat_ceiling.py`・`test_envelope_gate_anchor.py`・`test_translucent_detached_nocore.py`（いずれも [契約]）、
  `test_translucent_detached.py` [物差し]、`test_autotune_evidence.py` の `test_part_saturation_ceiling_drops_vivid_parts` ・
  `test_part_hue_band_drops_hue_shifted_parts`・`test_envelope_gates_need_majority_inside` [物差し]。
- **定数**: `CoreMatchDistance`（実測、CR）、`ShadowFloorKeepFrac`（実測）、`PartHueKeepFrac`（実測、PH）。ゲートの幅はゾーンの `shadowValueFloor`・
  `partSatCeiling`・`partHueBand`（自動調整 A6 が導く。手動のゾーンでは 0 = ゲート無し）。
- **前後**: S8 の直後。S10 以降は、残った成分だけを見る。ゲートの値は A6 が決めるので、自動調整を使わないゾーンではコア規則と DT だけが働く。

### S10 穴埋め（HoleFill）
- **名前**: `FillSmallHoles`（`PixelProcessor.Selection.cs:86`、呼び出し RunSelection.cs:433）。`DebugStages.HoleFill`（走ったときだけ記録）。
- **何を**: **混色帯モードでなく**、選択がある（後段の範囲 PostBox が空でない）とき。強さ 0 の画素が主に選択された画素に囲まれていれば、緩和マッチを
  通す色の画素に限って強さを足す（薄いロゴなどで「囲まれただけの背景」を塗らないよう、画素自身が緩和マッチを通る色だけを許す）。許可の許容範囲は
  `zone.tolerance × (1 + holeFillMargin)`（余白は自動調整が入れる）。
- **なぜ**: 初期から。最古の名前の登場は `f1780df1`（2026-04-12）、設定として出たのは `06b10637`（2026-04-17）だが、**理由はメッセージに無く不明**。
  穴埋め許可の余白は `fd2a01cd`（2026-10-10）素材の色が許容範囲の境目をまたぐ所でノイズにより選ぶ・選ばないが交互になり、元の色の点が残った。
- **テスト**: 回帰 `test_unpainted_dots.py` [物差し]。削除実験: 外すと 18 件落ちた（塗り残しの点・鮮やかな別パーツを落とすテスト）ので残した。
- **定数**: `EvHoleFillMarginFrac`（設計、A6 が導く余白の割合）。ゾーンの `holeFillPasses`・`holeFillMinNeighbors`（利用者の設定。台帳の対象外）。
- **前後**: S9 の後。S11 と同じ緩和マッチの表を使い回す（`RelaxedPalette`。RunSelection.cs 内の同じ式を 2 経路で書いている — 気付いたこと）。
  混色帯モード（R4）のゾーンでは走らない（縁の混色は R4 が被覆率で塗るため）。

### S11 境界回復（BoundaryRecover）
- **名前**: `RecoverBoundaryEdges`（`PixelProcessor.Selection.cs:676`、呼び出し RunSelection.cs:452）。`DebugStages.BoundaryRecover`。
- **何を**: 混色帯モードでなく、`antiAliasCleanup > 0` のとき。選択された画素に隣り合う未選択の画素を緩和マッチ（`GetRelaxedMatchStrength*`。照合の上限距離を守る）
  で再評価し、縁の段階的な強さを与える（最大 `antiAliasCleanup` 画素外側まで）。
- **なぜ**: 初期から。名前の初出 `f1780df1`（2026-04-12）は、メッセージに理由なし。**きっかけは不明**。
- **テスト**: 専用の契約は**見つからない**。削除実験: 外すと固定設定の IoU は上がるが、プレビュー（縮小）と本番の選択の一致 `test_proxy_parity.py`
  が 0.912→0.787 に下がる。「縮小した画像ほど効く段」と分かって残した。golden `test_match_cutoff.py`（照合の上限距離を境界回復も守る）が一部を守る。
- **定数**: ゾーン設定の `antiAliasCleanup`・`relaxedSatMin`。台帳の対象外。
- **前後**: S10 の後、S12 の前。S12 のぼかしの範囲（余白）を計算に入れて PostBox を決める。

### S12 ぼかし（Blur）
- **名前**: `GaussianBlur`（`PixelProcessor.Blur.cs:18`、呼び出し RunSelection.cs:478）。`DebugStages.Blur`。
- **何を**: `edgeFeather > EdgeFeatherBlurMin`（利用者が境界ぼかしを選んだ）ときだけ、強さをガウシアンでぼかす。ぼかしを選ぶと混色帯モードにならない
  （R4 は縁ぼかしと両立しない）。
- **なぜ**: 初期から（`8b2a987d` 2026-04-06 に名前が登場。理由なし）。「ぼかしの外への流出止め（ConstrainBlur）」は、同じ半径の窓で数えて 0 に戻す段が
  何も変えていないと分かって、点検（選-5。日付は不明）で外した。
- **テスト**: 名指しの契約は**見つからない**。golden `test_harness_selfchecks.py`・回帰 `test_perf_extreme.py` が edgeFeather を使う。
  ぼかしが除外画素へはみ出した分は M1 で消す（`test_mask_contract_achroma_fringe.py` は R6 側のテスト）。
- **定数**: `EdgeFeatherBlurMin`（量子化）・`GaussianRadiusPerSigma`。
- **前後**: 最後の選択の段。この後に M1。

### S-T5 新しい選択（`ColorZone.UsesMaterialSelection` のゾーン）
- **名前**: `RunMaterialSelection`（`PixelProcessor.MaterialSelection.cs`。下回りは `RegionMap.cs`・`MaterialMap.cs`（と `MaterialMap.*.cs`）・`FaceMap.cs`・`ColorClusters.cs`）。
  どちらで選ぶかはゾーンの `selectionMethod`（`Material` / `Classic`）で決まる。新しく作るゾーンの既定は `SelectionDefaults.ForNewZones`
  （`Material`）で、欄の無い古い保存データは `Classic`（`docs/architecture.md` の 2.1）。
- **何を**: 色で選ぶゾーン（`SelectionMode.ColorPick`）のうち `selectionMethod` が `Material` のもので、S0〜S12 の代わりに走る。テクスチャを色の境目と色の幅で領域に区切り（L1）、
  領域を色の分布の山で素材にまとめ（L2）、ゾーンの素材の領域（管 `materialTube` で絞ったもの・ツヤ・シード）を 1、2 つの領域の混色の画素は
  選んだ側の被覆率にする。同じ形（`SelectionResult`）で返し、M1 以降は旧と同じ。領域と素材の地図は原本が替わるまで
  `SelectionCache.AcquireScene` で使い回し（自動調整の流れも `AutoTuneFlow.ShareSceneFrom` で借りて、終わった後に塗る側へ返す）、
  選択そのものも旧と同じく選択キャッシュへ保存する（鍵は `BuildSelectionKey(material: true)`。管 `materialTube` を含む。除外が変わらなければ
  写して使い、段の控えも使える）。
- **なぜ**: 0.5.0 の作り直し（2026-12-11 ユーザー決定。1 つの中心の色と対称の幅で選ぶ作りから、素材に属するかで選ぶ作りへ）。
  土台は 10 月に止めた試作 T5（枝 `dev-0.4.0-t5`・b5ed3711。知見は dev_safe の `docs/t5_lessons.md`）。
- **テスト**: golden `test_harness_selfchecks.py`（`--regionselftest`）。品質は dev_safe の `generalization_report.py`。
- **画像の向き**: 領域の地図の辺をつなぐ順・小さな塊の割り当ての同点は画素の走査順で決まるので、上下・左右を反転した画像では結果が変わる。
  `RegionMap.Build` は、そのまま・上下反転・左右反転・180 度回転の 4 通りのうち画素の列が辞書順で最小の向きで作り、元の向きへ戻す
  （どの向きの画像からでも同じ地図になる。90 度回転は画像の形が変わるので含めない。反転が要るときは画素の複製 4 バイト/画素の作業メモリが一時的に増える）。
- **ツヤ**（`MaterialMap.AddGlints`）: 囲まれた小さな明るい領域のうち、彩度が布より高くなく、色みが布の色みと無彩を結ぶ線から外れていないもの（布の色に白い光が混ざった色）だけを足す。
  彩度の低さだけで見ると、青紫の布の黄色い縫い目もツヤになる。
- **面の中でそろえる段**（`MaterialMap.AlignWithinFaces`・`FaceMap.cs`）: ツヤを足した直後、つまみで広げる前に走る。管や素材の境で選ぶと、輪郭の無い布の途中で
  塗りが切れたり、2 つの色の移り変わりの途中だけが塗られたりする。元の絵に無い境を作らないよう、面ごとに、選ばれた画素の過半の側へ全部そろえる。
  面は、接する境の過半がなだらかな領域を全部つなぎ、色の平面の分布の山と、明度の分布の深い谷で分けたもの（素材を分ける段と同じ見方を、輪郭の無い一続きの中だけで行う）。
  輪郭がぼけて隣の部品までつながっても、色みの違う部品は山で、白と黒のように色みが同じで明度の離れた部品は谷で、別の面になるので、巻き込まない。
  谷の間の画素が多い所（両端が平らで、中ほどがなだらかに移る布）は 1 つの階調なので、面も素材も谷で分けない。押した領域のある面は、過半でなくても塗る側にそろえる（ここまでの段で選ばれた押した所を、この段で外さない。場所を持たないスポイト色と追加の色は、色のいちばん近い領域の全部を押した物とみなす）。
  質感の粗い絵では、広い面の一部だけが選ばれていて、面ごと外すと、ほかの面にある同じ色と食い違ってまだらになることがある。そろえて減る切れ目より増えるまだらの方が重い面は
  （`FaceMap.CausesMottle`）、中を色と明度の浅い谷でも分け、なだらかにつながっていない所どうしも別にした部分ごとにそろえる（`FaceMap.RefineFaces`。離れた所にある、色の少し違う部品を巻き込まない）。谷の無い階調は分かれないので、途中では切れない。
  押した領域のある面で、画素の過半が押した素材なら、押した素材の所は部分ごとの過半に依らず全部塗る（押した布の明るい所と暗い所の間に切れ目を残さない）。ほかの素材の所は部分ごとに決める
  （押したことを理由に面を丸ごと塗ると、質感や縁取りでつながった別の色の部品まで塗る。茶色の革を押すと赤い縁取りまで塗る）。
  つまみで広げた後は、同じ単位でそろえ直す（`MaterialMap.AlignWidened`）。広げて入った画素と、この段の前に選ばれていた画素を合わせて過半になった面を丸ごと塗り、届かない面には広げた分も塗らない。
  どの広さでも布の途中に切れ目ができず、つまみをわずかに上げただけで、この段が外した所が一度に戻ることも無い。
  管の幅や上端の外も、同じ面なら選ばれる（硬い輪郭で離れた所は、管と芯の段が決めたとおり）。
- **細かい模様をそろえる段**（`MaterialMap.AlignWithinPatterns`）: 管と芯の直後に走る。刺しゅうの糸や織り目は、1 本ごとの色が照り返しで大きく揺れて管の幅をまたぎ、
  片どうしの境がはっきりしているので、なだらかな接触でつなぐ面の段でもそろわず、金糸が金と塗り先のまだらになる。押した素材の小さな領域（ツヤとみる大きさ `GlintArea` まで）が
  隣り合う続きを 1 つの模様とみて、塗る・塗らないを過半でそろえる。ほかの素材の片は伝わない（伝うと、絵じゅうの細かい柄が 1 つの模様になり、離れた所の過半に引かれて無関係な柄まで塗る）。
  つまみで広げた後も、模様ごとにそろえ直す（`AlignWidened`）。
- **管を作る**（`MaterialMap.FitTube`・`TubeFitter.cs`。自動調整で 1 回だけ）: 管は、同じ素材の中の、色の離れた別の部品を分ける。AI の提案に見えた領域の色から作り、管の芯（測った幅と、材料の明度の近く）に入る同じ素材の領域を加えて作り直すことを、増えなくなるまで繰り返す（多くて 16 回ほど）。芯の外の広い幅（彩度の 4 割）で加えると、すぐ隣の色相の近い別の素材まで材料になる。加えるのは、提案に見えた所のある島（余白で区切られたひとつながり）の中の領域だけ。できた管は、島の外の同じ素材にも当てる。
  押した部品から色がすき間なく続く所（糸ごとに色の違う刺しゅう・縫い目・陰影の端）へは伸び、色のすき間で止まる。提案に見えた分だけで決めると、同じ部品でも、押す所（提案の覆い方）しだいで端の色が管を外れ、粒や線になって残る。
  色の揺れは押した部品の中から学ぶ: 素材の全体から作ると、生成りの布を押したときに、色みの近い鮮やかな黄色の髪まで入り、離れた島の色へも伸ばすと、赤い布を押したときに、少し橙寄りの刺しゅうの赤まで入る。作り直すと線は広い面の色へ寄るので、提案に見えた分がこぼれないように、幅と明度の上下端は、加えた全部と、提案に見えた分の、広い方にする。
- **管と影**（`MaterialMap.ApplyTube`・`KeepCoreAndSoftlyJoined`）: 管は、選んだ素材のうち、色が陰影の線の幅から外れる領域と、提案が見た明度よりずっと明るい領域を外す。暗い側では外さない。影は色の比を保ったまま暗くなるので、同じ素材の暗い所は同じ布の影で、
  AI の提案がそこを見ていなくても（編み目の影・布の縁の暗い線）、元の色で残すと粒や線になる。提案が見た明度から離れた領域は、芯の段が、なだらかにつながる分だけ残す（離れた所の、明るさの違う同じ素材の色は選ばない）。
  管の幅をわずかに超えた領域も、管の明度の上端までなら、芯の段がなだらかにつながる分だけ戻す（網目の明るい糸のように、幅も明度も少しずつ外れた画素だけが元の色で残るのを防ぐ）。芯の上端より明るく、縁や点でない広さ（`AnchorArea` 以上）の領域は、同じ素材の領域と接する長さのうち、選んだ側となだらかに接する割合が `SoftMergeContact` 以上のときだけ戻す（硬い輪郭のすき間から、同じ色相の鮮やかな別の布へ漏れない）。
  暗い領域は、つながった一続きの過半が管の下端より明るい所だけ戻す（`DropDarkParts`）。影は明るい地のある布の一部だが、離れた灰色の部品は、中の小さな明るい所だけが芯に入り、そこを足がかりに丸ごと戻ると真っ黒に塗られる。
- **同じ色の片を足す段**（`MaterialMap.AddSameColorLeftovers`・`FaceMap.SameColorLeftovers`）: 面の中でそろえた直後に走る。柄の線に囲まれて布から切り離された地の色のように、塗った色と同じ色なのに残った片を足す。
  片は、同じ面の中でなだらかにつながった、選ばれていない領域。同じ島（余白で区切られたひとつながり）の中で、片の画素の過半が「その色の画素の過半が塗られている色」で、足して消えるまだらが増える切れ目より重いときだけ、丸ごと足す。
  島をまたがないので、余白で離れた同じ色の別の部品へは広がらない。
- **余白（背景）の決め方**（`RegionMap.Background`）: 隣との差が 1 階調以内でつながり、画像の 4 辺すべてに届く面を余白とする。余白の面は、色が近くてもほかの塊と 1 つの領域にしない
  （白い布の裾が白い余白と 1 つになると、裾の素材が余白の色で決まる）。下地を塗りつぶした上に陰影をぼかして描いた部品も 4 辺に届くので、塗りつぶしの地の輪郭の過半がなだらかに続く面は、部品とみて余白にしない（`RegionMap.IsDrawnSurface`）。
- **余白のそばの布の素材**（`MaterialMap.SettleBesideMargin`）: 素材は、画像の色の分布の山で分ける。余白は布ではないが広いので、色の近い淡い布を自分の山へ引き寄せ、1 枚の布（生成りの身頃と、もっと淡い生成りの裾）を 2 つの素材に割る。
  余白と同じ素材に入った布と、余白が無ければその素材に入る布だけを、余白の画素を除いた分布の山で決め直す。ほかの布は動かさない（余白を分布から全部外すと、灰色や黒の部品の山まで消えて、白い布の仲間になる）。
  余白そのものを押したときは、余白と地続きの布かもしれないので、余白の素材に入っていた布も一緒に選ぶ（`MaterialMap.IsWanted`）。
- **余白の塗り方**: 選んだ素材と同じ色の余白は、外さずに塗る。白い余白に描いた白い布のように、布と余白が地続きだと画素からは見分けられず、余白を外すと布も一緒に塗り残す。余白は塗っても画面に出ないので、塗る側に倒す。
  ただし余白は布の何倍も広いことがあるので、基準色と部品ごとの明るさの集計には数えない（`RegionPaint.Uncounted`。明るさの基準を決める部品のつながりには入る）。違う色の余白は、つまみで広げても選ばず、色移りの升も載せない（クリックが余白の上なら、ふつうの素材として扱う）。
- **余白へにじんだ縁を押したとき**（`MaterialMap.HomeRegionOfSample`）: 部品の縁の、余白の色へほとんどにじんだ画素は、領域の地図では余白か、余白に近い色の細い領域に入る。そのまま読むと、縁を押しただけで余白を丸ごと塗る。
  押した色が余白の色と違い（`RegionMap.BackgroundStep` を超える）、`RegionMap.MixtureWindowRadius` 以内に余白でない領域があれば、そのうちいちばん大きい領域を押したとみなす。余白の色そのものを押したときは寄せない（余白と地続きの布かもしれない）。
- **許容範囲を既定より下げたとき**（`MaterialMap.NarrowByParts`）: 既定で選んだ部分（面の段でそろえた単位。細かい模様は模様ごと）を、平均の色がスポイト色から遠い順に外す。離れてよい差は、いちばん遠い部分の差に、つまみの割合を掛けた値。
  画素の色の差で切ると、なだらかな濃淡に粒状の境ができ、ツヤに穴が開くので、部分ごとに外す。押した所のある部分は、どこまで下げても外さない。ツヤは、いちばん長く接する部分と一緒に外す。
- **真っ黒の画素の数え方**: 真っ黒（0, 0, 0）は塗るが、基準色の集計には数えない（`IsAnchorCore`）。色みの向きが無く、基準を何にしても黒のまま塗られる。暗い布と一緒に選ばれた黒い地が広いと、
  基準がほぼ黒になり、布の濃淡が明るく平らに持ち上がる。
- **ツヤの数え方**: ツヤとして足した領域（`AddGlints`）と、その色と同じなので足した片は、塗るが、余白と同じく基準色と部品ごとの明るさの集計には数えない。灰色の地に白い小さな花が並ぶ柄では、花びらの数が多く、
  数えると基準が花の白になって、押した地が真っ黒につぶれる。
- **素材と影のまとめ**（`MaterialMap.MergeMaterials`）: 白い布の影は色づくので、白と影が色の平面の別の山に分かれる。白・灰・黒に近い素材と、なだらかにつながる別の山の素材のうち、影らしい組だけをまとめる。
  影らしい = 暗い方はどの色成分も下がっていて、暗くなった分（いちばん下がらない成分）が、色づいた分（成分の下がり方の差）以上（`IsShade`）。肌と青みがかった白い水着、白い体と薄紫のぼかしのように、どれかの成分がほとんど下がらない組は、
  ぼけて接していても別の素材。明度の谷で分けた白・灰・黒の組も、ここではつなぎ直さない。
  もう 1 つ、色のある素材の明暗もまとめる。影は色の比を保ったまま暗くするので、同じ色の山を明度の谷で分けた隣どうしは、色の平面での離れ方がぼかしの幅（見分けられる限り。`PlaneBandwidth`）以内で、
  暗い方の明度が明るい方の半分以上（`ShadeLightRatio`）なら、同じ布の明るい面と暗い面とみる。境のはっきりした影（重なり・面の向き・ひだの上端）もここで入る。白・灰・黒は、違う布どうしでも色の比が同じなので対象にしない。
  つまみを既定より上げると、影らしさと、なだらかな接触の割合の敷居がどちらも倍率の逆数に下がり、条件から遠い組ほど大きな倍率で入る（`LadderExtra`）。クリーム色と純白は 2 倍ほどで入り、どれかの成分が下がらない組は最大でも入らない。
- **色移りの色の条件**（`MaterialMap.OnLine`）: 升にするのは、色みが、布の色みと無彩を結ぶ線の上にある領域。線からのずれの幅だけでなく、淡い色では向きも見る（`TintHueSlope`）。
  見ないと、茶色の布に囲まれた灰桃色の別の布や、白いフリルの桃色の線まで、布の色の写った白とみて染める。
- **白へ消える色**（`MaterialMap.AddSoftTint`）: 色のある布が白へなだらかに消える所（ぼかした模様・先が白くなる脚）は、選んだ領域からなだらかな接触を伝って、色が「選んだ色と白の混色」の線に乗る領域を色移りの升にし、画素ごとの色の濃さだけ塗る。
  白はそのまま残り、途中に元の絵に無い段ができない。伝う先は白・灰に近い素材（色の平面の半径が `SoftMergeNeutralRadius` 以内）だけで、色のある淡い部品がぼけて接していても広げない。
  選んだ部品とはっきりした輪郭で接する別の面へも広げない（伝わったかたまり全体で、選んだ領域との境の過半がなだらかなときだけ升にする）。JPEG は色を間引いて保存するので、輪郭のどこか 1 辺がなだらかになり、そこから淡い面の全体が薄く染まるため。
- **見えない差で白へ消える所**（`MaterialMap.AddUnseenFade`）: 布の色が、白・灰の面（余白を含む）へ 1 階調ずつ消えると、勾配の終わりはその面と 1 つの領域になる。面のほかの辺が布とはっきりした輪郭で接していると、上の段の「境の過半がなだらか」には
  届かず、勾配の途中で塗りが切れて、その先に元の色が残る。元の絵では見えない境（`RegionAdjacency.UnseenContact`）を接触の `SoftMergeContact` 以上持って布と接する面は、色移りの升にして、残った色の濃さだけ塗る。面の色そのものは割合 0 なので変わらない。面は行き止まりで、面の先の部品へは伝わらない。
- **階調の途中に来た境**（`MaterialMap.AddRamps`）: 塗る面と塗らない面の境が、なだらかに続く色の途中に来た所（毛先だけ色の付いた髪・2 色の間で変わる布・刷毛のぼかしなど）は、境の両側それぞれ `RampLayers` 層までの領域を色移りの升にする。どこで塗り終えても、階調の途中に元に無い境ができるため。
  割合は、塗る側の領域 1・塗らない側の領域 0 から始めて、なだらかに接する隣との平均を `RampLayers` 回取って決める。画素の割合は、領域ごとに、隣の割合に合わせた色の 1 次式（`TintCell.Slope`）で決め、その割合だけ、画素自身の塗り替えを混ぜる。
  両側の面の色を結ぶ線は引かないので、広い面が無く、色が 2 方向以上に変わるグラデーションでも、領域の形の階段ができない。
  階調の途中とみるのは、面の組（`FaceMap`）の境の過半がなだらかで、しかも薄い方の領域の厚み（面積 ÷ 接触）が、境のぼけの幅（色の差 ÷ 1 画素あたりの段。`RegionAdjacency.StepSum`）の `BlurThickness` 倍までの所だけ。
  淡い桃色の布と白い布のように、色の近い 2 つの部品が隣り合うだけの所は、数画素で変わり切って両側とも厚いので入らない（入れると、隣の部品が薄く染まる）。
  押した領域（位置の無いゾーンでは、スポイト色にいちばん近い領域）の割合は 1 のまま動かさない（`MaterialMap.PressedRegion`）。境のすぐそばや、塗る領域が 1 つしか無い所を押しても、押した所は指定した色になる。
  境から離れる向きには、厚みが境のところの `FadeGrowth` 倍を超えたら止める。急に厚くなったら、そこはもう面なので薄く染めない。
  元の絵では見えない境（`RegionAdjacency.UnseenContact`。隣との差が 1 階調以内の辺）を、接触の `SoftMergeContact` 以上持って直接つながる 2 つの広い面は、割合は動かさず、境の色のところだけを移り変わりにする。
  回帰 `test_gradient_ramps.py` [契約]（1 階調ずつのグラデーション 7 種類に、見える段ができない）、自己検査 `CheckTwoWayRamp`・`CheckCloseColoredParts`。
- **ぼけた縁**（`MaterialStrengthRows.TryThinCoverage`）: 色の違う 2 つの部品の境が数画素かけてぼけている所は、途中の画素が 1〜2 画素幅の細い領域になる。上下左右に、細い領域を飛び越えて芯のある領域を探し（`ThinEdgeReach` 画素まで。`MixtureWindowRadius` より遠くの相手は、画素をはさんで向かい合い、間の画素の色が片方からもう片方へ順に移る組だけ）、選んだ色と
  選んでいない色の混ざりの線に乗れば、選んだ色の割合を強さにする。塗る・塗らないの二択にすると、元の色の細い縁が残る。階調の途中の升（`AddRamps`）になった細い領域でも、両側の面が見つかれば、こちらの割合を使う。
  混ざりとみなすのは、画素から両側へ色が順に変わっていくときだけ（`IsRamp`）。白い筋をまたいだ先の灰色のように、間で色が戻る相手とは混ぜない。
- **細い輪郭線**（`MaterialStrengthRows.TryEdgeShare`）: 1〜2 画素の線は、4 画素続くと 1 つの細い領域になり、続かないと隣の領域に入るので、領域の選択のままだと 1 本の線の中で塗る・塗らないが
  交互に替わる。どちらの画素も、上下左右の塗る面と塗らない面の色から同じ式で割合を決める。線を布の物とするのは、2 つの面の混ざりか、布の影と言える色のときだけ（別の色の縁取りは塗らない）。
  再着色の側も、ぼけた縁の途中の画素を強さ 1 に固めない（無彩の固め `SolidifyAchromaInterior` と、縁の置き換え `DecontaminateAaBoundary` の「近くに塗らない画素が無ければ内部」）。固めると、数画素かけてぼけた縁の内側の列だけが全部塗られて、縁の途中に線ができる。縁の途中 = 強さが下がっていく画素だけを伝って、広い塗らない所に着く画素（`IsEdgeShare`）。着かない画素は、
  細かい線や質感の間で割合を読み違えた点なので、今までどおり固める。
  縁の画素の色は、近くの「全部塗る画素」の色 F と塗らない画素の色 B の混ざりとみて、p + α·(F' − F) で塗る（F' は F を素材の内側と同じに再着色した色）。色のある素材は、
  まず混色帯の解析（`AnalyzeMixtureBand`）が調べ、そこで決まらない画素のうち選択が混ざりの割合を決めた物（0 < 強さ < 1）と、色度で割合を測れない白・灰・黒の素材は、`AnalyzeShareEdges` が受け持つ（p が F と B を結ぶ線の上にあればその位置を、なければ
  選択の割合を α とする）。混色帯の解析は、近くの塗らない面が分かっていれば、色みより先に、明るさも含めた色の線の上の位置で割合を測る（色みの似た 2 つの布の境では、色みだけで測ると割合を大きく読み違えて、境に濃い線が出る）。選択が塗らないと決めた画素で、面の色との差が色の線からのずれの許し以内の物は、その面そのものとみる（圧縮やノイズでわずかに色づいた画素まで混ざりと読むと、面に薄い点が散る）。選択が塗らないと決めた
  画素も調べるのは、布の中の細い淡い線や部品のふちの淡い帯のように、どの画素も混色で芯の無い所があるため（調べないと元の色が細く残る）。近くに素材の内側が無い所で、塗らない 2 つの面の間の色と言える画素は、その 2 つの面の境なので塗らない
  （`BetweenGrounds`。紫と桃色の布の境の途中は、肌色との混ざりに見える）。淡い地の段（R4b）は、色移りの升が強さを連続に決めているので、新しい選択では回さない。素材の色と塗り先の色を絵全体で 1 つにすると、部品ごとに明るさの違う布の縁が、ほとんど塗られなかったり暗い線になったりする。選ばれた領域の中で、近くに塗らない画素が 1 つも無い所の、素材の影らしい色（`IsShade`）の画素も、混色として解かない
  （混ざる相手が居ない。織り目の暗い糸を布と灰色の混色と読むと、暗い糸の多い所だけ元の色が混ざって、まだらになる）。
- **細い輪郭線の縁**（`MaterialStrengthRows.TryRimShare`）: 1〜2 画素の輪郭線には芯が無いので、線と地の間の画素は、塗らない地の領域に入る。どの領域とも決まらなかった小さな塊の画素（`MixThin`）が、上下左右の隣の塗る画素の色と
  地の色の混ざりなら、塗る側の割合だけ塗る。混ざりと言えなくても、塗る隣との差が地との差の半分に満たなければ全部塗る（線の芯や、縮小のときのシャープ処理で周りより濃くなった縁）。塗らないと、輪郭に点々と元の色が残る。
- **連続領域**（`MaterialMap.KeepConnected`）: シードから領域の隣り合わせをたどる。選んだ素材と同じ色の余白は、伝わらず、残しもしない（余白を伝うと、離れた部品が全部つながる）。透明な所の色は残すが、その先へは伝わらない。
  除外の線（壁）で切る段（`CutBehindExclusion`）も、透明な所を回り道にしない。シードを余白や透明な所に置いたときは、ふつうの領域として伝う。
- **透明な所**（`RegionMap.ClearFill`）: 透明（α = 0）な画素のうち、過半を占める 1 つの色だけを塗りつぶしとして領域に入れない。ほかの色は見える画素と同じに扱う。縁のにじみ止めに外へ延ばした色や、α を透明度に使わないテクスチャで、
  透明な所の手前で塗りが切れて元の色が残るのを防ぐ。透明な画素は、見える画素とは同じ色でも別の領域にする（`RegionMap.Clear`）。つながらない半透明を外す段は、透明な画素を伝うが、外さない。
- **定数**: 台帳の `RegionMap.cs`・`MaterialMap.cs`（と `MaterialMap.*.cs`）・`FaceMap.cs` の節。
- **前後**: 自動調整は A0 の解析の代わりに `ZoneAutoTuner.AnalyzeByMaterial`（素材を決め、スポイト色を地色へ、管を作る。漏れの確かめは回さない）。
  縁や点を押したら隣の大きな面の素材へ寄せるが、寄せた先を塗っても押した所が塗られない（塗る色が過半の混色でもない）なら、それ自身の色の細い線や点なので、押した領域の素材に戻す。
  スポイト位置を移す先は、地色の領域の中で、代表色にいちばん近い色の画素（走査で最初の画素にすると、画像の向きで変わる）。

---

## 4. マスクの契約（`Code/Core/Masks/PixelProcessor.Masks.cs`）

選択の作りを替えても変えない、製品の約束。除外は 3 か所（S1 照合・S8 壁・M1 最後）、含めるは 1 か所（M2）で効く。
新しい選択（`RunMaterialSelection`）では、除外は 2 か所: シードから先を切る壁（`CutBehindExclusion`）と M1。画素ごとの強さは除外を読まない。

### M1 除外の掛け直し（MaskReapply）
- **名前**: `ApplyMaskContract`（`PixelProcessor.Masks.cs`、呼び出し Pipeline.cs:138）→ `ReapplyExclusion`。`DebugStages.MaskReapply`
  （除外マスクがあるときだけ）。
- **何を**: 選択の強さに、除外（共通 ∪ ゾーン）を掛け直して除外の画素を 0 にする。ぼかしが除外の画素へはみ出すのを消す。
- **なぜ**: 除外マスクの導入は `ff1fb0cf`（2026-04-21）「カラーゾーンごとの除外マスクをサポート」。切り出した形は `570c7abb`（2026-10-28、出力不変の作り替え）。
- **テスト**: 回帰 `test_mask_contract_achroma_fringe.py` [契約]、`test_mask_resolution_mismatch.py` [契約]（マスクとテクスチャの解像度が違う場合）、
  `test_exclusion_wall.py` [契約]、`test_multi_zone.py` [契約]。
- **定数**: 無し。
- **前後**: S12 の直後。R1 以降は除外の画素の強さが 0 であることを前提に、それぞれ除外フラグを読み直す（`FillExcludedRect`）。
  新しい選択のゾーンの再着色だけは、M2 の後（R3 の中。統計と成分の地図を作り、色移りの升へ配り終えた所）で掛ける。R1〜R3 は除外を掛ける前の強さを読むので、
  「ここは塗らない」で一部を外しても、残した所の色が変わらない（「ここも塗る」と同じ約束。`--regionselftest` の `CheckExcludeKeepsColors`）。
  残した所でも、除外のすぐ脇の縁の画素は変わる（R4・R4b は除外の画素を塗らない画素として読む）。段の控えが持つ強さは、掛ける前のもの。

### M2 含める（Include）
- **名前**: `ApplyInclude` → `ForceIncluded`（`PixelProcessor.Masks.cs`）。呼び出しは 2 か所: 選択だけを回すとき Pipeline.cs:142、
  再着色では `RecolorStatsStage` の中（RecolorStatsStage.cs:225）。`DebugStages.Include`。
- **何を**: 含めるマスク（右クリック「ここも塗る」など）の画素を強さ 1 にする。除外が勝つ（`includedPx` に除外優先が焼き込んである）。ぼかしの後に足すので
  マスク解像度のハードエッジ。デコンタミが AA 縁として分解した含める画素は、その印（aaMask）を下ろす。
- **なぜ**: `19985c68`（2026-08-21）「ゾーン別『含めるマスク』を追加（色マッチ外の領域を強制的に選択へ含める）」。足す時点を R1〜R3 の統計の**後**へ移したのは
  `1b05925c`（2026-11-22。ユーザーが絵で選んだ答え「先に塗れていた所の色は変えない」）。
- **テスト**: 回帰 `test_include_mask.py` [契約]、`test_paint_here_near_color.py` [契約]、`test_assisted_include.py` [物差し]。
- **定数**: 無し。
- **前後**: 含める前の強さを読む段（R1・R2・R3 の基準色・彩度の分位・領域 L）の後でなければならない（上の `1b05925c`）。`Scan` の範囲は
  含める画素の外接矩形を足したもの（`UnionBox`）。

---

## 5. 再着色（`Code/Core/Recolor/`、`Pipeline.cs:160〜165`）

`ZoneState` で値を受け渡す 6 つの段。**混色帯モード（`IsMixtureBandZone`: 境界クリーンアップ ON・境界ぼかし無し・有彩サンプル）**かどうかで、
縁の混色の扱いが 3 系統に分かれる（下の「気付いたこと」）。

### 判定と塗り・段の控え（StageMemo。0.5.0 の E1〜E3）
- R2・R3・R4・R6 は、塗り先を読まない**判定**と、塗り先で決まる最後の式の**塗り**に分けてある。判定の結果は段の控え
  `StageMemo`（`PixelProcessor.StageMemo.cs`）にまとまり、塗りはそこから読む:
  R1 と R2 の判定の後（含める前）の強さ・R2 の縁の並び（`DecontamStage.Analyze` → `PaintDecontamination`）・R3 の基準色と領域 L
  （`RecolorStatsStage.Analyze` → `StatsAnalysis`）・R4 の混色帯の並びと範囲（`AnalyzeMixtureBand` → `PaintMixtureBand`）・
  R6 のフチ消しの並び（`AnalyzeAchromaFringe` → `PaintAchromaFringe`）。並びは `PaintList<T>`（`PixelProcessor.PaintList.cs`）。
  成分の地図（R3 の `BuildComponentMedianLMap`）は、画素ごとに地色の基準と白側の余白の組の番号（2 バイト。`ComponentRef`）を持つ。4K で 32MB あるので控えには入れず、
  色だけを続けて動かすときだけ畳んで持つ（`StageMemo.RegRef`）。
- 選択キャッシュの項目があるゾーン（復元したか、計算し直して保存した）では、控えをその項目に添えて持つ（寿命は選択と同じ）。次の手で鍵が合えば
  R1〜R3 と R4・R6 の判定を飛ばし、塗りだけを回す（色だけ変えた手）。鍵は「無彩の重み（効かない小さな重みは 0）・境界クリーンアップと
  その半径・基準色の自動補正・混色帯モードか・占有率の持ち方」の文字列と、含めるマスクの中身と、上のゾーンの控えの番号の並び
  （上のゾーンの占有率が判定に入るので）。選択の鍵と除外マスクは選択キャッシュの側で合っている。鍵が外れた控えはその場で手放す。
  新しい選択のゾーンで、除外・含めるマスクだけが変わった手（「ここは塗らない」・「ここも塗る」でなぞる）は、マスクを読まない判定（R1〜R3 の強さ・基準色・
  領域 L・成分の地図）を前の控えから引き取り、R4 と R6 の判定だけを回す（`StageMemo.TakeStats`。元に戻す手も同じ）。R1〜R3 にマスクを読む処理を足すと、
  古い判定で塗ることになる（`--regionselftest` の `CheckMaskOnlySteps` が、控えの無い状態から求めた出力と比べる）。選択も、連続領域のシードが無ければ
  除外を読まないので、前の手のものを使う（`CutsBehindExclusion`）。
  選択キャッシュの項目が無い手（標本だけを控える作り・操作中に元の解像度の選択を計算し直したコマ）・デバッグの記録中（`--explain`）は控えを添えない。
- 鍵の漏れの検査: ハーネスの `--stagememo-audit`（dev_safe の `scripts/refactor_abcheck/stagememo_audit.py`）が、控えあり・なしの
  出力を塗り先・ゾーンと全体設定の全項目・マスク・上のゾーン・元に戻すの手ごとにバイトで比べる。ゾーンか全体設定に項目を足したら、
  検査の一覧（`Harness.StageMemoAudit.cs`）へ足して回す。`IROCA_STAGE_MEMO=0` で控えを持たない（出力は同じ）。

### R1 無彩の固め（AchromaSolidify）
- **名前**: `AchromaSolidifyStage`（`PixelProcessor.AchromaSolidifyStage.cs`）→ `SolidifyAchromaInterior`（`PixelProcessor.Achroma.cs:81`）。
  重みは `ComputeAchromaWeight`（:177）。`DebugStages.AchromaSolidify`（重みが効くときだけ）。
- **何を**: サンプルまたは塗り先が極端に無彩（白↔黒など）のとき（`AchromaWeight > AchromaWeightActiveMin`）、選択の内部を強さ 1 に固め、
  AA 縁（侵食で除いた帯）の強さの勾配だけ残す。有彩の塗り先では何もしない（ビット不変）。
- **なぜ**: `1b0fcb9b`（2026-06-15）白い三角を黒に再着色すると、色のばらつきで内部の強さが 1 にならず、明るい画素ほど弱く塗られて中央に段差が出た。
  重みの導入は `dc32bbe1`（2026-06-14）・`adb6eafe`（2026-06-17）。
- **テスト**: 回帰 `test_triangle_recolor_quality.py` [物差し]、`test_decontam_beyond_sample.py` [物差し]。削除実験（SA）: 外すと白→黒の三角の品質ゲートと
  「縁を平らに塗らない」3 件が落ちた。
- **定数**: `AchromaWeightActiveMin`（量子化）、`matchThr`（設計、段 SA）。
- **前後**: R2 の前（R2 のデコンタミは固めた後の内部を背景色で再合成しない前提）。M2 の含めるはこの後。
- **操作中のコマ**: 元の解像度の選択を縮めた強さ（`ZoneBuffers.BandFromFull`）には、R1 も R2 も掛けない。1 でない強さは、縮めた 1 画素の中で塗る画素が占める割合なので、
  固めると細かい柄の塗らない色まで塗りつぶされ、離した後の確定と違う色になる（`--regionselftest` の `CheckDragMatchesConfirm`）。

### R2 デコンタミ（Decontaminate）
- **名前**: `DecontamStage`（`PixelProcessor.DecontamStage.cs`）→ `DecontaminateAaBoundary`（`PixelProcessor.Decontam.cs:47`。密な経路 `DecontaminateAaDirect` :182・
  帯状の経路 `DecontaminateAaBanded` :316）。`DebugStages.Decontaminate`。
- **何を**: `useDecontamination`（境界クリーンアップ）が有効なとき、0 < 強さ < `DecontaminationInteriorThreshold` の AA 縁の画素を、
  `α × 前景 + (1−α) × 背景` と見て元の合成を逆算し、塗り先で再合成した色（`Decontaminated`）と印（`AaMask`）を作る。背景がほぼ無い画素は強さを 1 にする
  （選択の内部とみなす）。**混色帯モードでは α 分解をせず**、内部を固めるだけ（`solidifyOnly`）。除外の画素は背景のドナーに数えない。
- **なぜ**: `39515ffa`（2026-04-28）AA 境界の画素は合成の式で作られているので、HSV 転送を直接掛けると薄汚れた halo が出る。構造的に除去する。
  内部固めの追加は `d3ab0b21`（2026-06-28、背景皆無の弱 AA 画素を固めて高許容の縁の元色残りを解消）。
- **テスト**: 回帰 `test_decontam_edge_follows_interior.py` [契約]（縁の色が内側と同じ写し方に従う）、`test_decontam_beyond_sample.py` [物差し]、
  `test_mask_contract_achroma_fringe.py` [契約]（除外画素を背景に数えない）。
- **定数**: `DecontaminationInteriorThreshold`（不明）、`DecontamInteriorBgFrac`（実測）、`DecontamLineDistSqMax`（不明）、`DecontamDegenEps`（量子化）。
- **前後**: R1 の後、R3 の前。R5 の合成が `AaMask`・`Decontaminated` を読む。

### R3 再着色の統計（RecolorStats）
- **名前**: `RecolorStatsStage`（`PixelProcessor.RecolorStatsStage.cs`）。中身は `HighlightSampleCorrector.ComputeWashSample`（ハイライト合成の実効サンプル）、
  `TryComputeRecolorAnchor`（`PixelProcessor.Recolor.cs:153`、地色の基準色）、`TryComputeRegionLRange`（`PixelProcessor.Achroma.cs:480`）・
  `BuildComponentMedianLMap`（:207）（無彩パスの領域 L）。**`DebugStages` に記録は無い**（途中で M2 を呼ぶので `Include` だけが記録される）。
- **何を**: 再着色のゾーン不変のパラメータ（OkLab のゾーン定数・基準色・彩度の分位・領域 L・成分ごとの L の地図）を、含める前の強さから求める。途中で M2 を足し、
  足した画素の地図の値は後から書き足す。
- **なぜ**: 基準色（`autoRecolorAnchor`）は `241d156f`（2026-06-11）暗い画素をスポイトして明るい塗り先を指定すると、OkLab の明度リマップの不動点がクリック画素の
  L そのものになり、領域の大半が [塗り先 L, 1] に圧縮されて白飛びした。領域 L は `286fcca9`（2026-06-13）・`9b74dfb9`（2026-06-15）
  （ゆるいマスクで白背景を巻き込み三角がベタ黒に潰れた問題の成分別中央値）。ハイライトの wash は `8956ab90`（2026-06-03、既定 OFF から）。
- **テスト**: 回帰 `test_recolor_anchor_brightness.py` [契約]、`test_recolor_anchor_contamination.py` [契約]、`test_anchor_ignores_claimed_pixels.py` [契約]、
  `test_dark_target_brightness.py`、`test_specular_wash.py` [物差し]、`test_pale_target_parts_same_lightness.py` [契約]。
- **定数**: `AnchorIntentQLo/Hi`・`AnchorMaterialKappa`・`AnchorMaterialSigmaFloor`・`AnchorCumulativeFrac`（実測）、`AnchorStrengthMin`（不明）、`AchromaRegionCoreThr`（不明）ほか。
- **前後**: R1・R2 の後（含める前の強さを読む）。R4・R5 がこの値を読む。

### R4 混色帯（MixtureBand）
- **名前**: `MixtureBandStage`（`PixelProcessor.MixtureBandStage.cs`）→ `AnalyzeMixtureBand`（`PixelProcessor.MixtureBand.cs:402`）。判定は
  `IsMixtureBandZone`（:130）・`ClassifyMixture`（:175）・`IsBoundaryBandMixture`（:326）。`DebugStages.MixtureBand`（合成が使う実効の重みを記録）。
- **何を**: 再着色する範囲（強さが `RecolorMinStrength` を超える矩形）を決め、**混色帯モードのゾーンでは**境界の画素を、素材の被覆率 α の分だけ
  `p' = p + α·(F' − F)`（F = その場の素材色、F' = F を再着色した色）で塗る。α は色度平面への射影で、近くの面になっている未選択画素（または無彩）を背景として求める。
  説明できない画素は従来どおり強さで塗る。素材そのものと判定した弱い選択の画素は全強度（`MixAsMaterial`）。
  白い文字・細い白線の縁（素材と白の混色がハイライト帯の候補色になり、確かな選択に入っていた画素）は、確かな選択から外して被覆率で塗る（`IsBoundaryBandMixture`）。
- **なぜ**: `a6d6536a`（2026-10-03）「変えたい部分が全部対象になるよう許容範囲を上げると、パーツの周りに輪（ゴースト）が出る」。主マッチが落とす・
  緩和マッチが数 px 外へ広げる・旧デコンタミが生の塗り先で再合成する、の 3 通りがあった。細い白線の追加は `448b09bc`（2026-12-04）全強度の再着色がハイライトを
  強く圧縮して、暗い塗り先で輪が黒に沈み細い線が消えた。
- **テスト**: 回帰 `test_edge_mixture.py` [契約]（合成の式どおりに塗る。正解つきの合成）、EditMode `EditingSessionZoneTests`・`RuntimeParityProbe`。
  `IsBoundaryBandMixture` を名指しで見るテストは**見つからない**（`448b09bc` は数値の確かめと視覚レビュー）。
- **定数**: `MixBandRadius`（設計）・`MixMinChroma`（設計）・`MixMinSeparation`（設計）・`MixResidAbs`・`MixResidFrac`（不明）・`MixLightAbs`（実測）・
  `MixLightFrac`（不明）・`MixFlatChroma`（実測）・`MixAlphaPure`（不明）・`MixAlphaMin`（= `AchromaFringeMinAlpha`）ほか 22 個。
- **前後**: R3 の後（領域の範囲を決めてから）、R5 の前。混色帯モードの縁は R4 が塗り終えるので、S10・S11・R6 は走らない。

### R4b 淡い地の被覆率（PaleGround）
- **名前**: `MixtureBandStage` の中で `AnalyzeMixtureBand` の後に回る `AnalyzePaleGround` → `ApplyPaleGround`（`PixelProcessor.PaleGround.cs`）。
  計測の小段は `PaleGround`。混色帯モードのゾーンだけ。
- **新しい選択では回さない**（色移りの升が、淡い勾配の途中の強さを連続に決める）。
- **何を**: 選択が淡い勾配の途中で切れている所で、選ばれた側の淡い画素（素材より明るく、素材そのものより色みが薄い）の塗りを、すぐ隣の
  塗られていない明るい面（地）の色みを超える分だけに弱める。地の値 (t_B, e_B) は、塗られていない明るい画素（種）から 8 近傍の幅優先の
  波で運ぶ（最初に着いた種の値）。割合 κ = max(0, t_p − (1−α)·t_B⁺) / max(t_p, `PaleTintFloor`)（t = 素材の色度の向きの成分、
  e = 明るさ − ρ·t、1−α = e_p / e_B、B = 地）で、t_p ≥ 1 階調では 1 − (1−α)·t_B⁺ / t_p、t_p ≤ 0 は地のまま（κ = 0）、その間は連続につなぐ。
  地から離れるほど元の塗りに戻す（κ' = κ + (1−κ)·d / Rmax）。弱めた画素は mixAlpha = `MixSelfBase` + 倍率として R5 がふつうの経路で塗り、
  混色帯が混色として書いた画素は被覆率を κ' 倍にする。
  - 素材そのものへ縁を通らずにつながる画素（A の集合）は弱めない。入力に強い縁がある画素（縁の画素: 3×3 の t の幅が `PaleEdgeSpan`·t_F 以上）は、
    8 近傍に A に入っている縁でない画素があれば A の葉として弱めない（細い明るい線が破線になるのを防ぐ。葉からは A を広げない）。
    混色帯が書いた縁の画素は混色帯の塗りのまま。
  - 波は縁の画素へは入るが、種でない縁の画素から先へは進まない（地は強い縁を越えない範囲でだけ同じとみなす）。縁には、t の幅の縁に加えて、
    3×3 の e の幅がその波の e_B の `PaleEdgeSpan` 倍以上の所（色みの薄いものどうしの明るさの縁）も数える。
  - 計算の順: 波は A に依らないので先に回し、A に入るかは波が着いた弱める候補についてだけ調べる。波は歩数ごとの並列で、同じ歩数の取り合い（並びの先に積んだ画素が取る）は直列の先入れ先出しと同じ結果になる。種と波は、弱める候補まで残りの歩数で届きうる所（`PaleTile` 四方のタイルごとに候補までの歩数の下限を持って見分ける）でだけ扱う。作業の範囲の画素あたり 10 B（A の探索は、波が着いた候補だけを小さな並びへ写し、波の並びを作業の並びに使い回す）。
  - 選ばれていない画素は塗らない（塗りが増える画素は作りの上で無い）。
  - 残る形: 種どうしの地の値の違いが、波の取り合いの境で κ の段になることがある（淡い面の中の斜めの辺）。淡い素材では、素材より明るい
    という条件の境で塗りが分かれる局所の線が残る。
- **なぜ**: 0.5.0（2026-12-11〜12）白い柄の中の淡い陰で、選択の切れ目に元に無い硬い段（線）が出た。選択を広げると関係ない部品まで塗れる。
- **テスト**: `test_pale_ground_no_new_seam`（物差し: きっかけの切り出しの元に無い線の数）。採否は回帰・汎化レポート・色の物差し・視覚レビューで見た。
- **定数**: `PaleTakeBelow`・`PaleTintFloor`（量子化）・`PaleEdgeSpan`（実測）・`PaleRmaxDiv`・`PaleRmaxMin`（設計）・`PaleRmaxMax`・`PaleTile`・`chunkLen`（計算）・`MixSelfBase`（定義）。
- **前後**: R4 の解析の後（混色帯の被覆率を読む）、R5 の前。段の控えから作り直すときは、混色帯の並びに入れた結果を使い、回さない。

### R5 合成（Recolor）
- **名前**: `ComposeStage`（`PixelProcessor.ComposeStage.cs`）→ `RecolorPixel`（`PixelProcessor.Recolor.cs:593`。色の表があれば `RecolorPixelMemo` :855 で使い回す）。
  `DebugStages.Recolor`（合成に入ったときの強さをそのまま記録。強さは変えない）。分岐の記録 `RecolorBranchRecorder`（Base・Highlight・Shadow・Decontaminate）。
- **何を**: 再着色の範囲の画素ごとに、再着色の核（OkLab の明度・彩度・色相の写し）の出した色を、強さ・占有率（上位ゾーンが占有した分は差し引く）・
  デコンタミ・混色帯に従って出力へ重ねる。
- **なぜ**: `RecolorPixel` は初期コミット（`6092cbf8` 2026-04-05）からある。現在の形（OkLab・基準色・アンカー・混色帯・デコンタミの重ね）は段階的に育った。
  個別のきっかけは R1〜R4 の各節と、`docs/` の再着色の設計文書。
- **テスト**: 回帰 `test_recolor_quality_gate.py` [物差し]（凍結した基準からの退行を見る。2026-11-21 に絶対しきい値の合否から外した）、
  `test_session_recolor_parity.py` [契約]、`test_multi_zone.py` [契約]、`test_specular_wash.py`・`test_pale_gradient_keeps_chroma_ratio.py`。golden（ハッシュの突き合わせ）。
- **定数**: 多数（`OkLab.cs` の係数は定義、`ColorZone` の再着色の設定は利用者の設定）。
- **前後**: R1〜R4 の結果を全部読む。R6 が最後に外側を掃除する。

### R6 無彩のフチ消し（AchromaFringe）
- **名前**: `AchromaFringeStage`（`PixelProcessor.AchromaFringeStage.cs`）→ 判定 `AnalyzeAchromaFringe`・塗り `PaintAchromaFringe`（`PixelProcessor.Decontam.cs`）。走るかの判定は
  `AchromaFringeMayRun`。**`DebugStages` に記録は無い**。
- **何を**: 無彩（白↔黒）の再着色で（`AchromaWeight > AchromaWeightActiveMin` かつ混色帯モードでない）、マッチ境界の外側 `AchromaFringeMatchRadius`（2px）に残る
  「地色と背景の混色」の画素を、局所の背景→サンプルの線へ射影して背景寄りへ戻す。背景優勢（α < 0.70）の画素だけ。除外画素は触らない。
- **なぜ**: `ff2597eb`（2026-06-16）白↔黒の再着色で、許容の直外に残る混色が暗い塗り先に対して明るいフチとして見えた（ユーザー指摘「境目に白いピクセル」）。
  除外マスクの画素を上書きしていた穴は 2026-08-06 のレビュー（N-1）で塞いだ。
- **テスト**: 回帰 `test_mask_contract_achroma_fringe.py` [契約]（除外画素を上書きしない）。フチ消し自体の効果を見るテストは**見つからない**
  （`test_recolor_quality_gate.py` が白→黒を通る）。
- **定数**: `AchromaFringeMatchRadius`（実測）・`AchromaFringeMinAlpha`（設計）・`AchromaFringeMaxAlpha`（不明）・`AchromaFringeBgRadius`（不明）・
  `AchromaFringeExclusionMargin`（設計）・`ClaimedFlagThreshold`。
- **前後**: 最後の段。占有率（`ClaimedFlag`）を読むので、ゾーンが 1 つのときも「占有の印」を借りる条件は R6 の走る条件と一致させる。

---

## 6. 自動調整（`Code/Core/AutoTune/AutoTuneFlow.cs`・`Code/Core/AutoTune/ZoneAutoTuner*.cs`）

自動調整は、スポイトのクリックから、許容範囲・サンプルの補正・免除・ゲート・「塗らない」を導く。選択（3 章）の外の別の流れで、導いた値を
ゾーンへ書く。入口は窓の状態 (b)（クリック直後に自動調整）。テストの入口 `dev_safe/scripts/oneshot.py` が製品の段取り
（`AutoTuneFlow`）をそのまま回す。

### A0 段取り（AutoTuneFlow）
- **名前**: `AutoTuneFlow`（`AutoTuneFlow.cs`）。宿主は `AutoTuneService`（Application）とハーネスの `RunSynchronously`・`Drive`。
- **何を**: 「(1) スポイト位置が無ければ証拠なしで解析、あれば証拠（AI 提案）を頼む → (2) 証拠が来なければ失敗（従来の導出へ落とさない）、背景まで広がった提案なら
  証拠なしで解析 → (3) 解析 → (4) 塊があれば塊ごとに自動の提案 → 測る → 外す側だけ細かい提案 → 判定して外す範囲 → (5) 外す部品の中の淡い線の候補があれば線の段」。
  時計・スレッド・AI の窓口は持たず、「提案が要る・計算が 1 つ・終わり・失敗」を返すだけの状態機械。
- **なぜ**: `367949ed`（2026-11-21）段取りがウィンドウ（Application）とハーネスで別々に書かれていた。Core へ 1 つにまとめた（「Python に段取りを書き写さない」の実装）。
- **テスト**: EditMode `AutoTuneServiceTests`・`AutoTuneSelectionHandoffTests`・`AutoTuneEvidenceMaskTests`、golden `test_leak_check.py`・`test_leak_lines.py`
  （`--autotune-script`）、回帰の `test_autotune_evidence.py`（`test_oneshot_floor`）、`test_synth_autotune.py`・`test_autotune_masked.py`（[物差し]）、
  `test_fallback_autotune.py`（位置の無いゾーンの予備の経路）。
- **定数**: 台帳の段 EV・CV・LK など。
- **前後**: A1〜A12 を順に呼ぶ。決めた値は 3 章の段のゲートの幅と走る条件になる。

### A1 スポイト位置の正規化（NM）
- **名前**: `TryNormalizeSample`（`ZoneAutoTuner.Normalize.cs:96`）・`TryNormalizeFromPopulation`（:161）。
- **何を**: クリック色を、パーツの代表地色（同色相帯・クリック以上の彩度・クリックの V を含むトーン連結域の最頻の (S,V) bin の平均）へ寄せてから導出に使う。
  クリックが既に地色帯なら動かさない（外れ値でないと動かさない）。無彩クリックは別の分解能で行う。
- **なぜ**: `db3b99b8`（2026-08-16）導出がクリック 1 画素の HSV 起点で、クリック位置で結果が大きく変わった（許容が位置で最大 3.4 倍ぶれる）。
  無彩は `f6260695`（2026-08-19）。「当たっているクリックまで動かして precision が落ちる」ため外れ値の門を付けた。2026-11-23 に、元のクリックの素材が
  セグメントの裾なら寄せ直さない条件を足した（小さな柄をクリックして周りの地の色へ替えていたため）。
- **テスト**: 回帰 `test_autotone_position.py` [契約]（位置非依存）、`test_autotune_evidence.py` の `test_bright_band_click_normalizes_to_base`。
  削除実験（B-1）に「NM」の行は無い。
- **定数**: `NormSatBins`・`NormValBins`・`NormAchromaSatBins`・`NormAchromaValBins`（近似）、`NormSatFloorFrac`（量子化）、`NormEdgeFrac`（不明）、
  `NormOutlierFrac`・`NormTintedChromaticPopFrac`（設計）。
- **前後**: 以降の A2〜A12 がこの地色を基準にする。右クリックの「ここも塗る」の絞り込みも同じ線（`PaintHereNarrowing`）を共有。

### A2 証拠ドメインと汚染判定（EV）
- **名前**: `AnalyzeWithEvidenceCore`（`ZoneAutoTuner.Evidence.cs:267`）・`TryAnalyzeWithEvidenceInner`（:324）・`BuildEvidenceDomain`（:752）。
- **何を**: AI 提案のセグメント（クリックした島）を教師にして、地色の母集団・ドメイン（芯のうち地色と同じ陰影ランプ）を作る。セグメントが複数素材にまたがる
  （汚染）、または標本が足りないときは従来の導出（`AnalyzeCore`）へ落とす。
- **なぜ**: `96603eae`（2026-08-25）従来はクリック近傍の対称窓を証拠にするため、ツヤ（V が上がり S が下がる非対称な逸脱）が統計に入る前に除外されていた。
  汚染の門の限定は 2026-09-15。
- **テスト**: 回帰 `test_autotune_evidence.py`（`test_contaminated_segment_falls_back`・`test_chromatic_contaminated_segment_uses_domain`）[物差し]。
  削除実験（B-1）で EV 全体は **1 体でだけ効く側**（効いたり悪化したりが被写体で割れた）。「外せない（機能の中核）が、効き方は被写体依存」。
- **定数**: `EvErodeR`・`EvMinMaterialFracChromatic`・`EvMinDomainPixels`（設計）、`EvMinMaterialFrac`（実測）。
- **前後**: A1 → A2 → A3。証拠が使えない経路は A4 以降が従来の導出として動く。

### A3 境界クリックの吸着
- **名前**: `TrySnapBoundaryClick`（`ZoneAutoTuner.Evidence.cs:812`）。
- **何を**: 証拠が使えず、クリックの素材がセグメントの 1/10 未満で、クリック色が「最寄りの芯の画素と無彩色の混色」で説明できるときだけ、最寄りの芯の画素を
  クリックとして 1 回だけやり直す。
- **なぜ**: `9ef3cb14`（2026-10-10）クリックが AI 提案の縁に乗ると、その色は外側（UV の余白の白・輪郭線の黒）との混色で、証拠が汚染判定になり、
  従来導出も同じ混色を起点にして別の部位を塗っていた。
- **テスト**: 回帰 `test_autotune_evidence.py` の `test_boundary_mixture_click_snaps_to_core`・`test_boundary_click_of_other_color_still_falls_back`。
- **定数**: 無し（A2 の定数を使う）。
- **前後**: A1 で寄せた後、汚染判定の失敗を受けたときだけ。

### A4 許容範囲とトーンの導出（AS・FC）
- **名前**: `DeriveToleranceAndTones`（`ZoneAutoTuner.cs:559`）→ `TryDeriveAchromaticTolerance`（`Tolerance.cs:111`）・`TryDeriveChromaticTolerance`（:331）・
  `DeriveAutoTonalSamples`（:440）・`TryDeriveChromaticToleranceMulti`（:638）。初期値の階段関数は `MergeAnalyzed`（`ZoneAutoTuner.cs:813`）。
- **何を**: 許容範囲を、サンプル近傍クラスタの**実マッチ距離の分布**（P95 + 余白）から導く。有彩のサンプルは、同色相のパーツの濃淡（暗・中・明）の代表色を内部サンプルとして
  自動で足し、和集合の許容を導く（AS）。隣接する同色相パーツを検出して打ち切る（FC）。無彩は RGB 距離。
- **なぜ**:
  - 無彩: `786bfcba`（2026-06-18）近傍窓の V 広がりから許容を過大評価して、黒や近い有彩色を巻き込んだ。
  - 有彩: `eb125006`（2026-06-19）hSpread + 0.10 の平坦な余白が実際の距離から切り離され、暗い高彩度パーツではみ出した。
  - 自動トーン: `1f14e517`（2026-06-27）明部をクリックしても暗部を取りこぼさない（位置非依存）。
  - FC（隣接同色相パーツで打ち切り）: `64fb64a2`（2026-06-19）。
  - `MergeAnalyzed` の階段関数（彩度の厳しさ・グレー判定・模様保持・エッジの柔らかさ・ハイライト補助の初期値）: 初版 `4e69dfc4`（2026-05-15）から。
    **由来の記録が無い**（`algorithm-constants.md` の「名前の無い小数」の最大の塊）。
- **テスト**: 回帰 `test_autotone_position.py` [契約]、`test_autotune_accuracy.py` [契約]（予備の経路）、`test_synth_autotune.py` [物差し]。削除実験: AS は B-1 の
  行に無い。MS（複数サンプルの和集合の照合側）は 1 体でだけ効く側。
- **定数**: `ChromaTolMin`（実測）・`ChromaTolMax`（設計）・`AchromaTolMin`・`AchromaTolMax`（不明）、`AutoToneDarkPct`・`AutoToneLightPct`・`AutoToneMinSep`（不明）、
  `ForeignRatioThresh`・`ForeignCapEps`（不明）。
- **前後**: A1〜A3 の地色が入力。A5〜A8 が上書き・補完する。

### A5 ハイライト補助の発火（HE）
- **名前**: `TryAnalyzeWithEvidenceInner` の「3. highlightRecovery = 従来判定 OR 証拠署名」（`Evidence.cs` 内、`EvSheenMinCount` を使う）。
- **何を**: 証拠のセグメントの中にツヤの署名（淡く明るい画素）があれば `highlightRecovery` を点ける（従来の判定と OR）。
- **なぜ**: `96603eae`（2026-08-25）証拠つき導出の 3 つの変更のうちの 1 つ。
- **テスト**: 回帰 `test_gradient_seam.py` [契約]（白へ抜けるツヤのグラデに継ぎ目が出ない）。削除実験: 外すと同テストの 5 件で継ぎ目 0→37〜91。
- **定数**: `EvSheenMinCount`（設計）・`EvSheenSatFrac`・`EvSheenValMargin`（不明）。
- **前後**: A9 の閉ループ検証が、この発火を（有害なら）落とす。

### A6 証拠ゲート（EG）
- **名前**: `ApplyEvidenceGates`（`ZoneAutoTuner.Evidence.cs:633`）。
- **何を**: 証拠ドメインから、`shadowValueFloor`（陰影の明度下限）・`chromaCeiling`（彩度天井）・`partSatCeiling`・`partHueBand`・`holeFillMargin`（穴埋めの余白）を導く。
  3 章の S2・S9・S10 のゲートの幅になる。
- **なぜ**: 陰影の明度下限 `02f3b7df`（2026-09-11）、別パーツの彩度上限・色相幅 `3ece2a2d`・`79f7297f`（2026-10-02）、穴埋めの余白 `fd2a01cd`（2026-10-10）。
  関数としての抽出は `92cd1e0a`（2026-10-07、出力不変）。
- **テスト**: 回帰 `test_autotune_evidence.py` の `test_part_saturation_ceiling_*`・`test_part_hue_band_*`・`test_envelope_gates_need_majority_inside`・
  `test_hue_band_keeps_hue_shifted_strands` [物差し]。S9 のテスト群。
- **定数**: `EvShadowFloorMarginFrac`・`EvChromaCeilPercentile`・`EvChromaCeilHeadroomFrac`・`EvHoleFillMarginFrac`（設計）、`ShadowValueFloorMin`（量子化）。
- **前後**: A4 の後、A7・A8 の前。

### A7 証拠による補完（XS）
- **名前**: `TryUncoveredRepresentative`（`ZoneAutoTuner.Evidence.cs:966`）。
- **何を**: 導いたパラメータでセグメントの芯（ドメイン）を覆えないとき、覆えていない部分の代表色をサンプルに足す（明度レンジの広い素材の明端まで届かせる）。
- **なぜ**: `96603eae`（2026-08-25）従来のトーン代表色が届かない素材の明端。
- **テスト**: 専用のものは**見つからない**。削除実験（B-1）で XS は **1 体でだけ効く側**（外すと +0.052 と −0.032 に割れた）。過学習の疑いの段。
- **定数**: `EvCoverTarget`・`EvUncoveredBinMinFrac`・`EvBleedK`・`EvDupSep`（実測）、`EvMaxExtraSamples`（近似）。
- **前後**: A6 の後、A8 の前。

### A8 許容範囲の上限（TB）
- **名前**: `BoundToleranceByEvidence`（`ZoneAutoTuner.Evidence.cs:941`）。
- **何を**: 許容範囲を「クリックした島（ドメイン）を覆える最小値」の `EvTolHeadroom` 倍で頭打ちにする（導出値は上げない）。
- **なぜ**: `269f3798`（2026-10-02）全画面の距離分布に、窓に入る色の近い別パーツが混じり、許容が押し広げられていた。ブーツに対して濃い灰の別パーツが入り 0.197 など。
- **テスト**: 回帰 `test_autotune_evidence.py` の `test_tolerance_bounded_by_evidence`・`test_tolerance_bound_keeps_other_islands`。削除実験（B-1）では
  外しても +0.0006 / −0.0040 で**ほとんど効いていなかった**。
- **定数**: `EvTolHeadroom`（実測）・`EvTolBisectSteps`（近似）。
- **前後**: A7 の後、A9 の前。

### A9 閉ループ検証（CV）
- **名前**: `RunClosedLoopVerification`（`ZoneAutoTuner.cs:619`）→ `VerifyHighlightRecoveryGrowth`（`Verify.cs:201`）・`VerifyBrightForgivenessOvershoot`（:289）・
  `VerifyBrightSheenRecall`（:402）。
- **何を**: 導いたパラメータを実マッチャー（`ColorZone.Matcher`）に通して選択を試算し、有害な設定を安全側へ倒す。ハイライト補助が選択を広げすぎるなら落とす・
  明部の免除が広がりすぎるなら許容を縮める・ツヤの取りこぼしが多いなら許容を段階的に広げる（`SheenTolGrowSteps`）。
- **なぜ**: `c86069c5`（2026-07-02）導出が免除経路（ハイライト復元・帯拡張・明部距離免除）を再現しておらず、「導出値では拾わないはずの明るい同色相の別素材
  （服の隣の肌）」が本番で丸ごと選択されていた。ツヤの許容拡張は `b41bcaa6`（2026-07-18）。
- **テスト**: 専用のものは**見つからない**（効果は `test_oneshot_floor` と `test_gradient_seam.py` を通して）。
- **定数**: `HighlightGrowthMaxFrac`（実測）、`BrightForgiveMaxFrac`（設計）、`TolShrinkSteps`・`SheenTolGrowSteps`（近似）、`SheenGrowMaxAddedFrac`・
  `SheenSigMinFrac`・`SheenMinAddedCount`（不明）。
- **前後**: A8 の後、A10 の前。**S1 の免除・S5 の帯成長を実マッチャーで再現している**ので、それらの変更は A9 の判断に影響する（`HlBandVFloor` の引き下げが
  A9 の試算に入る件は `8720c3ea` に記載）。

### A10 許容範囲の切り詰め（TC）と照合の上限距離
- **名前**: `CutToleranceAtVisibleBoundary`（`ZoneAutoTuner.Cut.cs:70`）。有彩では許容範囲と穴埋めの余白を下げ、グレーモードでは `matchCutoff`（照合の上限距離）へ入れる。
- **何を**: 許容範囲を等比の目盛りで下げ、選択の境目が「入力で見える縁」に沿う所があれば、その最小値まで下げる。条件: 証拠の芯を現在の許容の 90% 以上覆う・
  選択が 1.10 分の 1 以下に減る・切ると境目になる隣どうしのうち入力で見分けられない組（OkLab ΔE < 0.02）が輪郭の 1% 以下。
- **なぜ**: `5a622d1b`（2026-11-15）許容を広げる側へ倒してあり、近い色の別の部品（赤い布に対する白い服の赤い刺繍糸）が丸ごと入った。グレーモードは許容範囲が縁の
  ぼかしの幅を兼ねるため、`8b173ea0`（2026-11-15）で `matchCutoff` を足して対応した（照合の上限は S1・S10・S11 が守る）。
- **テスト**: golden `test_match_cutoff.py`（`matchCutoff` が選択を切り、穴埋め・境界回復も守る）。許容の切り詰めそのものの専用のテストは**見つからない**
  （`test_oneshot_floor` を通して）。
- **定数**: `EvCutGridRatio`（近似）、`EvCutGridMin`・`EvCutEvidenceHold`・`EvCutMinCoreCoverage`・`EvCutMinGain`（設計）、`EvCutSeamDeltaE`（定義）、
  `EvCutSeamMaxFrac`（実測）。
- **前後**: A8（上限）と A9（検証）の後。A11 は切り詰めた後の値で選択を回す。

### A11 漏れの確かめ（LK）
- **名前**: `FindLeakBlobs`（`ZoneAutoTuner.Leak.cs:178`）・`MeasureLeakProposal`（:398）・`JudgeLeaks`（:425）、書き込みは `AutoTuneFlow.DropIncluded` 周辺。
- **何を**: 導いた値で選択だけを回し（`SimulateSelection`、探り針の照合）、最初の AI 提案（証拠）の外に塗られた塊ごとに AI の提案を取り直して、「別の部品の一部だけ
  （陰・ツヤ）が見えない境目で塗られている」塊の部品を、ゾーンの「塗らない」にする。塗る選択がほとんど入らない部品には書かない（`LeakMinBlobArea`）。
- **なぜ**: `357485d1`（2026-11-16）照合の幅は色だけで決まるので、似た色の陰・ツヤを持つ別の部品がその陰・ツヤだけ塗られた。色の物差しでは
  「同じ素材の陰の塗り残し」と「別素材のツヤだけの巻き込み」を分けられなかった。書かない条件は `79b47a4e`（2026-12-03）の後続（2026-12-02 の記録）。
- **テスト**: golden `test_leak_check.py`（塊・問い合わせ点・判定を合成の画像で。`--leak-probe`・`--leak-judge`）、EditMode `AutoTuneLeakCheckTests`・
  `AutoTuneLeakUnwrittenTests`、`test_oneshot_floor`。
- **定数**: `LeakEvidenceMargin`・`LeakMaxBlobs`・`LeakMinBlobArea`・`LeakMinBlobFrac`・`LeakSamePartMin`（設計）、`LeakCoverMax`・`LeakSeamMin`・`LeakFineCoverMax`（実測）。
- **前後**: A10 の後。AI の提案が要るので、AI が使えない環境では**飛ばす**（飛ばした理由が `AutoTuneFlow.LeakSkip*`）。A12 は A11 が外すと決めた部品だけを読む。

### A12 線の段（LeakLines）
- **名前**: `FindLeakLineCandidates`（`ZoneAutoTuner.LeakLines.cs:52`）・`JudgeLeakLines`（:286）・`GrowLineInk`（`LeakLinesGrow.cs:38`）。
- **何を**: A11 が「塗らない」にした部品の中の、サンプルと同じ色相の淡い線を、細かい AI 提案で確かめ、通った提案を「ここも塗る」（含める範囲）にし、
  線のインクの模型で広げる。通った所を「塗らない」から除く。
- **なぜ**: `c9fa2ec8`（2026-12-01）A11 が部品を丸ごと外すと、その中の同色相の淡い線（白い布の脇の線・裾の縫い目）まで元の色で残った。
- **テスト**: 回帰 `test_leak_lines_grow.py` [契約]（`GrowLineInk` の仕様）、golden `test_leak_lines.py`（`--autotune-script`）、EditMode `AutoTuneLeakLinesTests`。
- **定数**: 新しい定数は無い（A11 の `LeakMinBlobArea`・`LeakMaxBlobs` と A10 の `EvCutSeamDeltaE` を使う）。
- **前後**: A11 の後（A11 の外す範囲を縮める）。

---

## 7. `DebugStages` の名前と段の対応

`Code/Core/Diagnostics/IDebugCapture.cs` の `DebugStages`。ハーネスの `--explain`（`scripts/headless-run/Harness.Explain.cs`）が、段ごとに「強さを最後に変えた段」
「最初に選んだ段」を集め、ゾーンごとの理由の画像を出す。記録するのは**その段が走ったときだけ**。

| `DebugStages` | 段 | 記録の条件 |
|---|---|---|
| `SelectionCacheRestore` | S0 | キャッシュから復元したとき（`--explain` は使わない） |
| `Match` | S1 | 常に |
| `ChromaCeiling` | S2 | ColorPick のとき（グレーモード以外では強さは変わらないが記録は出る） |
| `EnclosedNeutral` | S3 | ColorPick のとき（同上） |
| `HighlightPropagate` | S4 | ハイライト補助が有効なとき |
| `HighlightBandGrow` | S5 | 帯成長が有効なとき |
| `EnclosedHighlight` | S6 | 復帰した画素があったとき |
| `EnclosedNearWhite` | S7 | 戻した画素があったとき |
| `ExclusionWall` | S8 | 除外マスクがあるとき |
| `FloodFill` | S9 | 連結成分が有効なとき |
| `HoleFill` | S10 | 走ったとき |
| `BoundaryRecover` | S11 | 走ったとき |
| `Blur` | S12 | 走ったとき |
| `MaskReapply` | M1 | 除外マスクがあるとき |
| `AchromaSolidify` | R1 | 無彩の重みが効くとき |
| `Decontaminate` | R2 | 境界クリーンアップが有効なとき |
| `Include` | M2 | 含めるマスクがあるとき |
| `MixtureBand` | R4 | 混色帯モードのとき（合成が使う実効の重みで、強さそのものではない） |
| `Recolor` | R5 | 常に（強さは変えない） |

記録が**無い**段: R3 再着色の統計（強さを変えない。含める M2 だけ別に記録）、R6 無彩のフチ消し（出力の色を書き換えるが強さの記録に出ない）、
S1 の下位（BF・SF・MS・DG・CG・QS は S1 の中）、自動調整 A0〜A12（選択ではないので `--explain` の対象外。結果は `ZoneAutoTuner.TuneResult` の診断文字列）。

## 8. 段の削除実験の記録（2026-10-24）

`dev_safe/scripts/ablation_build.py`（段を 1 つずつ外した DLL を作る）と `dev_safe/docs/generalization-2026-10-23.md`・`dev_safe/docs/stagedel_2026-10-24/`。
**これは選択の段だけで、再着色（R1〜R6）の段を外した実験の記録は無い。**

- 外した 30 段（33 被写体 × 6 クリック、設計 IoU。正 = 外すと良くなる）: 効いていない（±0.001 未満）: EH・HE・QS・HP・HB・FH・SF・RN・SA。
  外しても悪化しない（改善幅はノイズ並み）: DG・BE。1 体でだけ効く（過学習の署名）: XS・MS・EV。TB はほぼ効かない。
- ただし**物差し（ワンショットの IoU）が見ない役目がある**。回帰 FULL で段を 1 つずつ外すと、QS・DG・HE・SA・EH・HB（73 件）・FH（18 件）が落ちた。
  SF・BE・HB は proxy_parity も落ちる（縮小した画像ほど効く）。結局、外せたのは RN（無彩の塗り先で中性を外す段。`7e3787d9`）だけ。
- 教訓（記録のまま）: 段を外すときは回帰 FULL を先に回す。

## 9. 気付いたこと（この台帳を書いて見えた、コード側の論点）

「きっかけが不明」の段: S1 の免除・複数サンプル（BF・SF・MS・DG。最古の記録はキャッシュ化・移動の作り替え）、S4 ハイライトの伝播、S10 穴埋め、S11 境界回復、
S12 ぼかし（以上は初期の実装）、A4 の `MergeAnalyzed` の階段関数、R5 合成の核（段階的に育った）。

専用のテストが**見つからない**段（間接にだけ守られる）: S2 彩度の天井、S4 伝播、S11 境界回復（proxy_parity が一部）、S12 ぼかし、S1 の MS・SF・CG、
A7 証拠による補完、A9 閉ループ検証、A10 切り詰めの本体、R6 フチ消しの効果（除外の契約だけ見ている）、R4 の `IsBoundaryBandMixture`。

同じことを複数の所でやっている・近い段:
- **縁の混色の扱いが 3 系統**ある。(a) デコンタミの α 分解（R2）＋緩和マッチの穴埋め・境界回復（S10・S11）＋無彩フチ消し（R6）、(b) 混色帯の被覆率（R4）、
  (c) ぼかし（S12）。`IsMixtureBandZone` で (a) と (b) は排他、ぼかしを選ぶと (b) に入らない。同じ「縁の AA」を別の理屈で 3 通りに塗っているので、
  設定の組み合わせで見た目が変わる。
- **閉領域の復帰が 3 つ**（S3 中性・S6 ハイライト・S7 白へ抜ける穴埋め）。同じ閉領域のラベリング（`LabelFreeComponents`）を共有するが、条件は別々で、
  S3 だけ最初の実装で `matchConf` を立てていた（2026-11-10 に外した）。
- **除外が効く所が 3 か所**（S1・S8・M1）と選択キャッシュの鍵。除外の扱いを変えるときは 4 か所を揃える。
- **緩和マッチの同じ式が RunSelection.cs の中に 2 経路**（色の表の `RelaxedPalette` と、画素ごとの直接評価）。出力が一致することは設計上の前提で、
  コメントにも「1 ulp 違う」という注意が残っている。
- **A8 許容の上限と A10 切り詰め**は、どちらも「導いた許容が広すぎる」を後から絞る段（向きが同じ）。A8 は削除実験でほとんど効いていなかった。
  重なっているかは未確認。
- **自動調整が S5・S1 の免除を実マッチャーで再現している**（A9）。選択側の段を変えると A9 の試算と食い違う（`8720c3ea` の「探り針まで下げると漏れの確かめが
  淡い別の部品を外さなくなる例があった」はこの事情）。
- **もう走らない段**: 無し（外した段は `RejectNeutralForAchromaTarget`＝RN と、ぼかしの流出止め `ConstrainBlur` が履歴にあるだけ）。
- 台帳に無い段: `RunSelection` 内の「後段の範囲（PostBox）」の計算（出力ビット不変の最適化。`TryComputeStrengthBBox`）、`UvChartMap`（UV の部位。選択の段ではなく
  AI 提案の後処理）、AI 提案の後処理（`Code/MaskSuggest/Ops`）、`PaintHereNarrowing`（右クリックの絞り込み）。範囲外として書いていない。

## 10. この台帳の保ち方

- 段を足す・外す・走る条件を変えるときは、このファイルの該当節と `DebugStages`（記録の条件）を同じコミットで直す。
- 段の「きっかけ」は、コミットメッセージに書いた理由の要点をそのまま移す。理由が分からないときは「不明」と書き、推測しない。
- 守るテストは、roles.json の役目が変わったら（契約↔物差し）ここも直す。段の名前の突き合わせは検査 `scripts/source_checks/test_pipeline_stages.py`
  （`algorithm-constants.md` の `test_algorithm_constants.py` の段版）が見る。落ちたらコードを正として台帳を直す。見るのは次の 3 つだけ:
  `DebugStages` の名前と 7 章の表が一致すること、各段の「名前」の行にバッククォートで書いた関数名・ファイル名がソース（`Code/`）にあること
  （`Foo*`・空白を含む書き方・`DebugStages.X` は拾わない。拾えた数が極端に減ったら落ちる）。行番号・段の役目・きっかけ・守るテストは見ない。
  「名前」の行は、関数名・ファイル名をバッククォートで 1 つずつ書く形を保つ。
