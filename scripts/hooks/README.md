# Git フック（追跡版）

pre-commit フックの実体をここで git 管理する。`.git/hooks/` 直置きは clone や事故で
気づかないうちに消える（実際に 2026-07-02 のレビューで「フック不在のまま数日運用」が発覚した）ため、
追跡ディレクトリを直接フックパスに指定する方式へ移行した。

## 有効化（clone 直後に 1 回）

```
git config core.hooksPath scripts/hooks
```

## フック一覧

| フック | 役割 |
|--------|------|
| `pre-commit` | 視覚レビューの範囲のファイル（ハーネスがコンパイルする製品ソース・`scripts/headless-run`・tools の測定器。`tools/review_state.py`）を含むコミット時に、視覚レビューの承認（自動調整の後のパネルと、クリック直後・右クリックの後のパネルの両方。同じ比較の実行と同じ中身を指す）・**ステージした中身**が「HEAD と同じ」か「承認した比較で測った中身と同じ」か（ファイル単位）・dev_safe の測定器と基準を検査（`tools/check_visual_review.py`）。承認の時刻やファイルの mtime は見ない（2026-11-10〜） |

## バイパス

- `SKIP_VISUAL_REVIEW=1 git commit ...` — 視覚レビューチェックを回避。**出力に影響しない変更（IO・プレビュー・コメントのみ）に限る**。
  ワークフローの承認も含めて、フックの検査を全部飛ばす。
- 2026-11-21 まであった `SKIP_QUALITY_GATE=1`（品質ゲートのしきい値・ラベル・CSV を変えたときの較正検証だけを飛ばす）は、
  較正検証そのものを消したので無くなった（品質ゲートは凍結した基準からの退行を見る物差しになった）。

## dev_safe のフック

dev_safe（別のリポジトリ）にも `dev_safe/hooks/pre-commit` がある（2026-11-10〜）。dev_safe のルートで
`git config core.hooksPath hooks` を 1 回実行して有効化する。測定器と基準（fixtures.py・測定スクリプト・ベースライン・
`subjects.json` など）をステージしたコミットに視覚レビューの承認を求める（本体の `tools/check_visual_review.py --dev-safe`）。

## 注意

- `core.hooksPath` が未設定（または `.git/hooks` を指したまま）だとフックは**一切動かない**。
  `git config core.hooksPath` の出力が `scripts/hooks` であることを確認すること。
