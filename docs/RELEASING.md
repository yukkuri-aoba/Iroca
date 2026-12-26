# リリース手順（Iroca / VPM + VPAI インストーラ）

本書がリリース手順の正。`.claude/instructions/git.md` の「リリース手順」は本書の要約。

## 全体像

```
Build-VpmPackage.ps1（ローカル）                          release.yml（CI）           手動                release-verify.yml（CI）
zip + SHA256 + listing更新 + インストーラ・配布zip生成  →  整合検証 + draft作成  →  資産アップロード+publish  →  公開zipのSHA256照合
```

- 配布資産は 2 つ。
  - **配布 zip**（`Iroca_v<VERSION>.zip`）: 利用者がダウンロードするもの（リリースページ。BOOTH は名前だけ違う同じ中身の zip →「BOOTH の zip」）。中身は VPAI インストーラ・`README.txt`（導入方法・動作環境・利用規約の要約・連絡先。原稿は `scripts/download/README.txt`）・`LICENSE.txt`・`THIRD_PARTY_NOTICES.txt`（インストーラに入れた VPAI の MIT 表示。原稿は `scripts/download/`）。`scripts/Build-DownloadZip.ps1` が作る。インストーラは読み込んだ時点の最新版を入れ、README にもバージョンを書かないので、中身はバージョンに依らない。
  - **VPM zip**（`com.yukkuri-aoba.iroca-<VERSION>.zip`）: git 追跡ファイルだけから作るパッケージ本体。VCC / ALCOM と VPAI インストーラがこれを取得する。VPM の決まりで `package.json` を頂点に置く形なので、利用者が開くものではなく、unitypackage も入れない。
  - VPAI インストーラ（`Iroca_Installer.unitypackage`、後述）は配布 zip に入れて配り、単体ではリリースに添付しない（資産の欄に並ぶものを減らして、利用者がどれを取るか迷わないように。2026-10-15 ユーザー決定）。
- **CI が作るのは draft まで**。資産アップロードと publish は手動。
- publish すると `release-verify.yml` が公開 zip の SHA256 を `docs/index.json`（VPM listing）と照合し、不一致なら fail する。

## 手順

1. **CHANGELOG**: `CHANGELOG.md` に `## [<VERSION>]` 節を書く（空だと CI が fail する）。
   仕上がりのバージョンも確かめる: 前のタグから仕上がりが変わる（`scripts/golden/golden_hashes.json`（新しい選択）か `golden_hashes_old.json`（旧い選択）のハッシュが変わった・Services 側だけで出力が変わった）のに `Code/Infra/RecipeOutputVersion.cs` の `Current` が前のタグと同じなら、リリースを止めて 1 つ上げ、`FirstRelease` にこのバージョンを足し、`golden_hashes.json` の `outputVersion` も同じ数にする（上げないと、前のバージョンで確かめたレシピに「仕上がりが変わることがある」と知らせられない）。golden の作り直し（`golden_lib.py --force`。旧い選択は `--selection classic --force`）は `outputVersion` を保つので、`git diff v<前の版> -- scripts/golden/golden_hashes.json scripts/golden/golden_hashes_old.json` でどちらかの `cases` が変わったのに `outputVersion` が同じなら上げ忘れ（`outputVersion` を持つのは `golden_hashes.json` だけ）。前の版が 0.4.x 以前なら `golden_hashes_old.json` が無く、前の版の `golden_hashes.json` が旧い選択の期待値なので、`git show v<前の版>:scripts/golden/golden_hashes.json` の `cases` を今の `golden_hashes_old.json` と比べる。`Current` と `outputVersion` の一致と `FirstRelease` の長さは `scripts/source_checks/test_recipe_output_version.py` が見る。
2. **zip + インストーラ生成**:
   ```powershell
   .\scripts\Build-VpmPackage.ps1 -Version <VERSION>
   ```
   - package.json（version / url）、README 見出しのバージョン、`docs/index.json`（エントリ + zipSHA256）、VPM zip、`Iroca_Installer.unitypackage`、配布 zip（`Iroca_v<VERSION>.zip`）が更新される。
   - VPM zip のエントリ日時は実行時の HEAD のコミット日時なので、listing を作った後にコミットが増えてから再実行すると SHA256 が変わる。資産だけ作り直したいときは `Build-DownloadZip.ps1` / `Build-Installer.ps1` を単独で実行する。
   - Code/ に未コミットの変更があると止まる（zip を HEAD と 1:1 にするため）。
   - Node.js が要る（`Build-Installer.ps1` が VPAI の `creator.mjs` を node で実行する。無いと止まる）。
3. **コミット**: `package.json` / `README.md` / `docs/index.json` / `CHANGELOG.md` をコミット。続けて `docs/release-smoke-test.md` の Unity 実地確認を通す。MCP for Unity の最新の正式版とベータ版に対する MCP 連携の型チェック（`scripts/build-check/IrocaMcpCheck.csproj`。→「補足」）と、Unity Pipeline の最新版に対する公式の Unity CLI の連携の型チェック（`scripts/build-check/IrocaPipelineCheck.csproj`）もここで回す。
4. **main へマージ + タグ**（要ユーザー確認の操作）: マージの前に `git log develop..origin/main` で main だけにあるコミットを確かめる（→「main と develop」）。
   ```
   git checkout main && git merge develop
   git push origin main
   git tag v<VERSION> && git push origin v<VERSION>
   ```
   → main への push で `pages.yml` が listing とオンラインマニュアルを配信する。手順 5 の publish より前に、
   `https://yukkuri-aoba.github.io/Iroca/index.json` と `https://yukkuri-aoba.github.io/Iroca/manual/` が開くことを確かめる
   （いろかの「マニュアル」ボタン・インストーラ・VCC へのリポジトリ追加は、どれも Pages の配信が前提）。
   → この配信から、0.2.1 以降を使っている人のいろかのウィンドウに新しい版のお知らせが出る（`Code/Infra/UpdateCheck.cs`。
   1 日 1 回まで listing を読む）。publish までは VPM zip の URL が開かないので、その間に VCC / ALCOM で更新しようと
   した人は失敗する。手順 5 まで間を空けない。listing の各バージョンの `unity` 欄はお知らせでも「そのバージョンが入る
   Unity の最低バージョン」として使う（今の Unity で入らないバージョンは知らせない）。
   → `release.yml` が起動し、以下を検証してから draft を作成する（不一致は fail）:
   - tag ↔ package.json の version / url
   - CHANGELOG に非空の `## [<VERSION>]` 節
   - README.md の見出しに `Ver <VERSION>`
   - `docs/index.json` に該当バージョンのエントリ + zipSHA256
5. **資産アップロード + publish**: draft に配布 zip と VPM zip をアップロードし、本文のチェックリスト節を削除して publish。BOOTH の zip は中身を変えていなければ差し替えない（→「BOOTH の zip」）。
6. **検証確認**: `release-verify.yml`（publish/edit で起動）が green になることを確認。fail した場合は zip の差し替え、または `Build-VpmPackage.ps1` 再実行 → listing 再コミットで解消する。

## BOOTH の zip

BOOTH の 3 つのバリエーションには、バージョンを上げても差し替えなくてよい zip を置いている（2026-10-19 ユーザー依頼）。

```powershell
.\scripts\Build-DownloadZip.ps1 -Booth   # → booth/ に 3 つ（booth/ は git 管理外）
```

| バリエーション | zip | 中身 |
|---|---|---|
| 無料版（¥0） | `Iroca.zip` | 配布 zip と同じ（インストーラ・README.txt・LICENSE.txt） |
| 応援パック（¥300） | `Iroca_応援パック.zip` | 上の 3 つ＋応援メッセージ |
| 応援パック+（¥1,000） | `Iroca_応援パック+.zip` | 同上 |

- 応援メッセージの原稿はプライベート側の `dev_safe/promo/応援パックを購入してくださった方へ.txt`（購入した人だけが読むものなので公開リポに置かない）。テキストは README と同じく BOM 付き UTF-8・CRLF にして入れる。
- **作り直して差し替えるのは、中身の元（`scripts/download/README.txt`・`LICENSE`・`scripts/installer/vpai-config.json`・`scripts/Build-Installer.ps1` の creator のバージョン・応援メッセージ）を変えたときだけ。** zip のエントリ日時はこれらの最後のコミット日時なので、中身が同じなら zip はバイト単位で同じになる。作り直した SHA256 が `docs/BOOTH_description.md` の「配布ファイル」に記録した値と同じなら、差し替えは要らない。
- 中身の元にコミットしていない変更があると止まる（同じ日時で中身の違う zip ができないように）。応援メッセージは dev_safe 側でコミットしておく。
- README.txt の動作環境はバージョンで変わりうる。変えたら BOOTH の zip も差し替える（毎回ではない）。

## main と develop

main は develop の祖先とは限らない。2026-10-18 時点で main には develop に無いコミットがある（develop を取り込んだマージコミット、公開中の文書だけの修正を develop から cherry-pick したもの、GitHub 上で直した `CREDITS.md`）。公開中のバージョン向けの注意書きを main だけに入れることもある（develop の同じ行は次のバージョンの挙動で書く）。そのため develop → main のマージは早送りにならず、衝突することがある。

- Pages で配る文書（マニュアル・README）だけの修正で公開中のバージョンに当てはまるものは、develop で直してから main へ cherry-pick してよい。
- リリースで develop を main へマージする前に、`git log develop..origin/main` で main だけのコミットを確かめる。
- `docs/manual/src` で衝突したら、main だけにある注意書きは旧バージョン向けなので develop 側を採る。ただし採る前に両方の内容を確かめる（main 側にしか無い直しが混じっていないか）。

## 初回公開の後に確認すること

- [ ] いろかウィンドウの「マニュアル」でオンラインマニュアルが開く。
- [ ] VCC / ALCOM にリポジトリ URL を追加してインストールできる。いろかのリポジトリだけで NDMF も選べる。
- [ ] 公開版の配布 zip（`Iroca_v<VERSION>.zip`）をダウンロードして展開し、中の `Iroca_Installer.unitypackage` を素の Unity 2022.3 プロジェクトと VRChat プロジェクトへインポートして導入できる（NDMF も入る）。
- [ ] 済んだらこの節を削除する。

> 0.1.0 は listing から削除済み（公開資産が旧名 `vrc-avatar-color-changer` のみで、zip 内 package.json も旧 ID のため現行 URL では修復不能）。復活させたい場合は旧 zip を新 ID で作り直して v0.1.0 リリースへ追加アップロードする必要があるが、旧バージョンを配布し直す価値は乏しい。

## インストーラ unitypackage（VPAI）

[VPMPackageAutoInstaller](https://github.com/anatawa12/VPMPackageAutoInstaller)（MIT）で、インポートすると VPM listing から Iroca の最新版を `Packages/` へ導入する unitypackage を作る。unitypackage 配布でも実体は VPM 管理になるので、`Assets/` と `Packages/` への二重導入を避けられ、以後の更新は VCC / ALCOM から行える。

```powershell
.\scripts\Build-Installer.ps1   # → Iroca_Installer.unitypackage（Build-VpmPackage.ps1 からも呼ばれる）
```

- 設定は `scripts/installer/vpai-config.json`（listing URL と、入れるパッケージの範囲。コメント不可）。いろか（`com.yukkuri-aoba.iroca: >=0.2.0`）と一緒に NDMF（`nadena.dev.ndmf: >=1.8.0 <2.0.0-0`）も入れる。いろかのパッケージは NDMF を必須の依存にしていない（無ければ書き出しだけで動く）ので、インストーラで入れた人には非破壊の色替えまで届くようにするため。NDMF の listing（`https://vpm.nadena.dev/vpm.json`）も並べている。中身は設定と VPAI 本体 DLL だけで Iroca のコードを含まないため、**範囲指定を変えない限り出力は毎回同じ**（リリースごとに中身が変わるのは zip の方）。
- NDMF の範囲には上限（`<2.0.0-0`）を付ける。付けないと、NDMF 2.0 の正式版が出た後にインストーラで NDMF が 2.x に上がる。いろかも、Modular Avatar（依存は `>=1.14.7 <2.0.0-a`）・Avatar Optimizer（`>=1.8.0 <2.0.0`）も 2.x には対応していないので、それらが動かなくなり、アップロードもできなくなる。すでに配った 0.2.0・0.2.1 の zip のインストーラには上限が無いので、マニュアルでは最新の zip を使うよう案内している。
  - 書き方は VPM の範囲（空白区切りは「かつ」）。VPAI はこれを semver.net の `Range` で読む。上限を `-0` にするのは asmdef と同じ考えで、2.0 のどのプレリリースより前のバージョンだから。Modular Avatar の `<2.0.0-a` だと、semver.net の比べ方（英字は文字コード順・数字は英字より前）では `2.0.0-RC.1` や `2.0.0-1` のような名前のプレリリースが `2.0.0-a` より前になり、範囲に入ってしまう（`includePrerelease: false` でも、上限と同じ `2.0.0` のプレリリースは範囲の判定に回る）。
  - 上限を付けても、ほかのツールのために新しい NDMF（2.x）が入っているプロジェクトでバージョンを下げにいくことはない（以前はこれを心配して上限を付けていなかったが、VPAI のソースでは成り立たない）。VPAI 1.1.6（`Build-Installer.ps1` の creator のバージョン）のソースで確かめた。範囲から選ぶのは範囲内の最新の安定版（`Assets/InstallerSource/VPMPackageAutoInstaller.cs` 190-191 行）で、入れ替えるかどうかは `VrcGetCs/Mod.cs` の `add_package_request` が決める。`vpm-manifest.json` の dependencies に書かれた最小バージョンが選んだバージョンより新しいときは対象から外し（742-747 行の retain）、そうでなくても、入れるのは locked（入っているバージョン）より新しいバージョンのときだけ（757 行 `update`）。下げるのはバージョンを 1 つに決めた指定（`"1.14.8"` のような exact）のときだけ（759 行 `downgrade`）。見た目の副作用が 1 つだけあり、2.x が入っているプロジェクトにいろかを新しく入れると、確認ダイアログに `nadena.dev.ndmf version 1.14.x` と出て、`vpm-manifest.json` の dependencies に 1.x の最小バージョンが書かれる（VPM の最小バージョンの意味なので、入っている 2.x はそのまま）。
  - NDMF 2.0 に対応して範囲を広げるときは、asmdef の範囲（下の「GitHub Pages の配信」）と同時にここも変え、インストーラ・配布 zip・BOOTH の zip を作り直す。
- creator はバージョンと SHA256 をスクリプト内で固定。同じ設定なら出力はバイト単位で同一。
- **listing（GitHub Pages）が公開されていないと動かない。** 取得先は `https://yukkuri-aoba.github.io/Iroca/index.json`。利用者側はネット接続が必要。
- インポートすると「Confirm」ダイアログに導入するパッケージと追加されるリポジトリが出て、**Install** で導入、Cancel で何もせずインストーラだけ消える。
- AI マスク提案用の Unity Sentis は Unity 公式レジストリのパッケージで任意機能のため、VPAI では入らない（従来どおりマニュアルの手順）。
- 2026-09-23 検証: 素の Unity 2022.3.22f1 プロジェクト（VRChat SDK・VCC なし）で、ローカル配信した listing から取得 → `Packages/com.yukkuri-aoba.iroca` 導入・`vpm-manifest.json` 生成・コンパイル成功・インストーラ自己削除まで確認。導入済み（0.2.0）のプロジェクトへ再インポートすると、listing 上の新しいバージョン（架空の 0.2.1）への更新を提案することも確認。バッチモードでは確認ダイアログが自動キャンセルされて何も入らないので、実際の導入の検証は GUI で行う（DLL 内の `VPM_PACKAGE_AUTO_INSTALLER_NO_PROMPT` は環境変数としては効かなかった）。

## GitHub Pages の配信

`.github/workflows/pages.yml` が main から配信する（Pages の Source は GitHub Actions）。載せるのは `docs/index.json` と、`docs/manual/build_manual.py` が原稿から作ったマニュアル（`manual/` にページと CSS・JS・書体・画像・動画）。マニュアルはパッケージには入れず、ここだけで配る。

- 配信のたびに `scripts/pages/build_site.py` が、NDMF の公式 listing（`https://vpm.nadena.dev/vpm.json`）から、いろかが対応する範囲の安定版を index.json に写す。VCC / ALCOM で、いろかのリポジトリだけを追加した人でも NDMF を選べるようにするため。写す項目は公式とまったく同じ（URL・zipSHA256 とも）なので、NDMF の公式リポジトリも追加している環境でもぶつからない（Avatar Optimizer の listing も同じやり方で NDMF を載せている）。
- 対応する範囲は `Code/NdmfIntegration/Iroca.NdmfIntegration.asmdef` の versionDefines（`nadena.dev.ndmf` の式）から読む。NDMF 2.0 が出て対応を広げるときは、asmdef の範囲を変えれば写す範囲も変わる。
- 範囲の上限は `2.0.0` でなく `2.0.0-0` と書く（`[1.8.0,2.0.0-0)`）。Unity はバージョンを SemVer の順で比べるので、`2.0.0)` だと 2.0 のベータ版（`2.0.0-beta.1` など。`2.0.0` より前と数える）が範囲に入り、未確認の API に対して NDMF 連携がコンパイルされてしまう。`2.0.0-0` は 2.0 のどのプレリリースよりも前のバージョンなので、2.0 系をすべて外せる（Modular Avatar の `<2.0.0-a` と同じ考え）。範囲を変えるときは、この式を使う asmdef（Runtime・本体・NDMF 連携・EditMode テスト）と、インストーラの設定 `scripts/installer/vpai-config.json` の NDMF の範囲（VPM の書き方で `>=1.8.0 <2.0.0-0`。上の「インストーラ unitypackage」）をそろえる。任意の依存の asmdef（AI の Sentis・Inference Engine、MCP for Unity）も上限を同じく `-0` で書く（下の「補足」）。
- いろかのリリースは頻繁でないので、写した項目はリポジトリへ書き戻さず、毎日配信し直して新しい NDMF を反映する（main への push と手動実行でも配信する）。公式 listing を読めなかった日は組み立てが失敗して配信されず、前回の配信が残る。
- release-verify.yml は `docs/index.json` の、いろかの項目だけを照合するので、写した項目の影響を受けない。
- 手元で確かめるときは `python scripts/pages/build_site.py --out _site`（`_site/` は git 管理外）。

## 補足

- 配布 zip は `Code/` を収集するが、**`Code/Debug/`（開発専用の Debug ウィンドウ）は同梱しない**（`Build-VpmPackage.ps1` が明示的に除外）。IrocaEditor.Debug.asmdef は defineConstraints 無しなので、同梱すると全ユーザーで常時コンパイルされ Debug ウィンドウが見えてしまうのを避けるため。
- `Code/McpIntegration/`（MCP for Unity から AI に出すツール）は 0.3.0 から同梱する（マニュアル「AI エージェントから使う（MCP）」）。0.2.1 では、説明の無い開発用のツールが利用者の AI に並ぶのを避けるため外していた。MCP for Unity 10 が入っているときだけコンパイルされ、MCP for Unity の型はツールを示す属性だけを使う。MCP for Unity が新しいバージョンを出したら、実地確認 38 で確かめてから asmdef のバージョンの範囲を広げる。
- `Code/PipelineIntegration/`（公式の Unity CLI の `unity mcp`・`unity command` に出すコマンド）は 0.4.0 から同梱する（マニュアル「AI エージェントから使う（MCP）」の Unity CLI の節）。Unity Pipeline（`com.unity.pipeline`。Unity 6.0 以降にしか入らない）の 1.x が入っているときだけコンパイルされ、ツールの名前・引数・説明文は MCP 連携と同じ（説明文は `Code/Automation/AutomationToolText.cs` を両方が引く）。Unity Pipeline が新しいバージョンを出したら、実地確認 120 で確かめてから asmdef のバージョンの範囲を広げる。
- 任意の依存の asmdef のバージョンの範囲も、上限は NDMF と同じく `-0` で書き、次のメジャーのベータ版を外す（`Code/SentisIntegration/Iroca.SentisIntegration.asmdef` の Sentis `[2.0.0,2.2.0-0)`・Inference Engine `[2.2.0,3.0.0-0)`、`Code/McpIntegration/Iroca.McpIntegration.asmdef` の MCP for Unity `[10.0.0,11.0.0-0)`、`Code/PipelineIntegration/Iroca.PipelineIntegration.asmdef` の Unity Pipeline `[1.0.1,2.0.0-0)`）。確かめていないバージョンに対してコンパイルされると、型が合わないときにプロジェクト全体のコンパイルが止まり、Play もアップロードもできなくなる。Unity がこの範囲のとおりに読んでいるかは EditMode テスト `OptionalPackageRangeTests` が見る。Sentis の範囲を変えるときは `Code/MaskSuggest/MaskSuggestInstall.cs` の導入するバージョンとマニュアル（AI の章）もそろえる。
- ただし MCP for Unity は、次のメジャーの中身を、今の系列の次のパッチ番号を付けたベータ版として出したことがある（10.0.0 の前は `9.7.4-beta.3`）。そういうベータ版は範囲の内側なので、上限だけでは防げない。**リリース前**と、**MCP for Unity の新しい minor・ベータ版が出たとき**に、そのバージョンを入れた Unity プロジェクト（一度開いて `Library/ScriptAssemblies` を作っておく）に対して MCP 連携の型チェックを回す。最新の正式版とベータ版の両方で確かめる:

  ```powershell
  $env:IROCA_MCP_HOST = "<確かめたい版の MCP for Unity を入れた Unity プロジェクト>"
  dotnet build scripts/build-check/IrocaMcpCheck.csproj
  ```

  通らなければ、直すまで asmdef の上限をそのバージョンより前に下げる（例: `[10.0.0,10.4.0-0)`）。直したら、実地確認 38 を回してから上限を戻す。
- Unity Pipeline も、パッケージの文書（creating-commands.md）に「コマンドの API はまだ変わりうる」とある。**リリース前**と、**Unity Pipeline の新しいバージョンが出たとき**に、そのバージョンを入れた Unity 6 のプロジェクト（テスト用 PC の `Iroca_U6_Pipeline` など。一度開いて `Library/ScriptAssemblies` を作っておく）に対して型チェックを回し、EditMode（`--host Iroca_U6_Pipeline`）も回す:

  ```powershell
  $env:IROCA_PIPELINE_HOST = "<確かめたい版の Unity Pipeline を入れた Unity 6 のプロジェクト>"
  dotnet build scripts/build-check/IrocaPipelineCheck.csproj
  ```

  通らなければ、MCP 連携と同じく asmdef の上限をそのバージョンより前に下げ、直したら実地確認 120 を回してから戻す。
- `Code/Infra/BuildHelper.cs`（`Assets/Iroca` を unitypackage へ書き出すヘルパー）は、VPAI インストーラへ切り替えた 2026-09-23 以降のリリース手順では使わないので、2026-11-13 に消した。
