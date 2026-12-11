# Git 操作ルール

## コミットのタイミング
- テストがすべてパスした状態でだけコミットする。
- 改善サイクルでは、採用が確定した変更だけをコミットする。試行中・比較中の変更は stash か作業ツリーに留める。
- 1 コミット = 1 論理変更。独立した変更を 1 コミットにまとめない。

## コミットメッセージ形式（Conventional Commits）
```
<type>(<scope>): <概要（日本語可）>
```

| type | 用途 |
|------|------|
| `feat` | 新機能追加 |
| `fix` | バグ修正 |
| `perf` | パフォーマンス改善（アルゴリズム改善など） |
| `test` | テストの追加・修正 |
| `refactor` | 動作を変えないリファクタリング |
| `chore` | ビルド設定・CI などの雑務 |
| `docs` | ドキュメントだけの変更 |

scope の例: `mask`（マスク生成）・`color`（色抽出・色マッチング）・`ui`（Editor ウィンドウ）・`export`（エクスポート）・`preset`（プリセットデータ）・`test`（テストコード）・`ci`（GitHub Actions）。

```
perf(mask): フラッドフィル後の連結成分フィルタ閾値を動的計算に変更
fix(color): HSV 変換時の Hue 折り返し処理が負値で誤判定する問題を修正
```

## ブランチ運用
ブランチを切らずに **`develop` へ直接コミット**するのが原則（バグ修正・アルゴリズム改善・機能追加・ドキュメント・テストのどれも）。

- `main` — 安定版。直接プッシュは原則禁止（リリース bot のコミットを除く）。リリース時に `develop` からマージする。
  - 例外: GitHub Pages（マニュアル）と README は main から公開されるので、公開中の版に当てはまる文書だけの修正は、develop で直してから main へ cherry-pick してよい。公開中の旧版にだけ当てはまる注意書きは main にだけ入れることがある。そのため main には develop に無いコミットがありうる（マージのときの扱いは `docs/RELEASING.md`）。
- `develop` — メインの開発ブランチ。
- `feature/<短い説明>` — 壊れる可能性が高く、失敗したら丸ごと捨てたい実験のときだけ。数コミット以内で終え、すぐ `develop` へマージして削除する。

### worktree の片付け
`.claude/worktrees/` の worktree は中に dev_safe の複製を持ち、テストを回すと 1 つで 30〜70GB になる。キャッシュは `cache_gc.py` が日数で消すが、worktree そのものは誰も消さない。

- ブランチを取り込み先へ入れ終えたら、その worktree を作ったセッションがその場で消す。消す前に、本体と dev_safe の複製の両方に未コミットの変更が無いこと、複製のコミットが取り込み先にあることを確かめる。終わった作業を未コミットのまま worktree に置いて去らない（消せなくなる）。
- 消す手順: 先に `.venv` のジャンクションを `cmd /c rmdir` で外す（中身ごと消す道具を使うと本体の `.venv` が消える）。dev_safe の複製は `.git` に読み取り専用のファイルがあるので、属性を外しながら消す。最後に `git worktree remove --force`。

## リリース手順
**`docs/RELEASING.md` が正。** リリース作業のときはそちらを読む。ここには忘れやすい前提だけ残す。

- 配布資産は **配布 zip（`Iroca_v<VERSION>.zip`）と VPM zip の 2 つ**で、どちらも `scripts/Build-VpmPackage.ps1` が作る。利用者がダウンロードするのは配布 zip（VPAI インストーラ `Iroca_Installer.unitypackage` + README + LICENSE）で、インストーラ単体は添付しない。VPM zip は VCC が取得するパッケージ本体なので unitypackage を入れない。
- タグは必ず `v` プレフィックス（例: `v0.2.0`）。これが `release.yml` の起動条件。
- CI が作るのは **draft まで**。資産のアップロードと publish は手動。

## dev_safe（検証資産のプライベートリポ）
`dev_safe/` は独立した git リポジトリで、本体と自動では同期しない。

- 本体の変更と対になる dev_safe の変更（テスト・ベースライン・視覚レビューの承認）は、同じタイミングで手動でコミットする。溜めると、どの本体コミットに対応する検証だったのかが失われる。
- dev_safe にも pre-commit フックがある（有効化は `git -C dev_safe config core.hooksPath hooks`）。測定器と基準（fixtures.py・測定スクリプト・ベースライン・`subjects.json` など）をステージしたコミットには、本体と同じ視覚レビューの承認が要る（`docs/testing-architecture.md` の「視覚レビュー」）。

## 確認なしに実行してはいけない git 操作
`git add`・`git commit`（テストがパスしたものに限る）・読み取り系・`git stash` は自動で実行してよい。次はユーザーに確認する（dev_safe でも同じ）。

- `git push`（`--force`・`--force-with-lease` を含む）
- `git tag` の作成・削除
- `git reset --hard`・`git clean -fd`
- `git rebase`・`git merge`
