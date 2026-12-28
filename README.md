# Iroca/いろか Ver 0.4.0 (Beta)

Iroca/いろか は Unity Editor 上でテクスチャの色を直感的に変更できる拡張ツールです。VRChat アバターのテクスチャ編集を主な対象としていますが、一般的な Unity プロジェクトでも使用できます。

[![いろかの紹介動画（YouTube）](docs/manual/img/promo/intro-video.webp)](https://youtu.be/ZGSqvnjfgHo)

▶ [紹介動画（1 分 33 秒・YouTube）](https://youtu.be/ZGSqvnjfgHo) / [Intro video (1:33, Japanese captions)](https://youtu.be/ZGSqvnjfgHo)  
<sub>画像と動画のアバター / Avatar: かなリぁ「[ハオラン-HAOLAN](https://booth.pm/ja/items/3818504)」</sub>

[日本語](#日本語) | [English](#english)

> **注：** 日本語版が公式版です。英語版は参考情報としてご利用ください。
> **Note:** The Japanese version is the official version. The English version is for reference only.


---

## 日本語

### 主な特徴

- **無料**: 基本的に無料で利用できます（投げ銭は歓迎しますが、任意です）
- **PSD がないテクスチャ向け**: 1 枚の PNG テクスチャを色改変したい場合に便利です
- **結合されたテクスチャにも対応**: ブラシで保護エリアを描けるため、複数パーツが 1 枚にまとまっていても使用できます
- **高精度な処理**: 陰影や細部も正確に変更できます
- **3D モデルが無くても使える**: テクスチャ単体で使用できます（メッシュが見つかれば、UV の島ごとの選択も使えます）

### 動作環境（検証済み）

- **Unity 2022.3.22f1**（Windows で検証しています。Mac・Linux と Windows on Arm（Snapdragon X など）では確認していません）
- いろか本体は VCC や VRChat SDK が無くても動きます。ただし、インストーラは VRChat のプロジェクト向けです（→ インストール手順の「VRChat SDK の無いプロジェクトに入れる」）
- 非破壊の色替えには NDMF 1.8 以上 2.0 未満を使います。インストーラで入れると一緒に入ります（VCC / ALCOM の場合は[インストール手順](#インストール手順)を参照）。NDMF が無くても、画像の書き出しは使えます（NDMF が無い、または対応していないバージョンのときは、「Iroca Recolor」の付いたアバターのアップロードを止めて直し方を表示します）
- 自動調整と AI マスク提案には AI モデル（約 44 MB）と、Unity 2022 では Unity Sentis 2.1.3（2022.3.11f1 以降）、Unity 6 では Inference Engine（Sentis の後継）2.6.1 が必要です。どちらもウィンドウ上部の案内から、お使いの Unity に合うバージョンが入ります。Sentis（Inference Engine）を入れると、VRChat SDK も使う Burst と Collections、テスト用の Test Framework なども新しい版に上がります（いろかを外しても残ります）
- 8192×8192 までのテクスチャで検証しています。編集も書き出しも元の画像の解像度で行います（8K の画像では数 GB のメモリを使います）。辺が 8192 を超える画像は、編集をインポート設定の Max Size の大きさで行い、書き出し（「適用して保存」）だけ元の解像度で行います

#### 目安のスペック

- **メモリ**: 最低で8GB 以上、16GB 以上を推奨します。いろかが使うメモリは、Unity でアバターのプロジェクトを開いている分に加えて、2K〜4K のテクスチャで 1GB 前後です。8GB の PC でも 2K〜4K なら普段どおり動く見込みです。8K のテクスチャでは Unity 全体で 5〜7GB になり（編集中のまま再生やアップロードをすると、その間だけさらに 2GB ほど増えます）、8GB の PC ではメモリが足りずにディスクへの退避が起き、処理が遅くなったり PC 全体が重くなったりします。8K を扱うなら 16GB 以上を推奨します（8GB の PC は、Unity が使える実メモリを 4GB に制限して再現しました）
- **CPU**: 下限はありません（Unity 2022 が動く PC なら動きます）。複数のコアで並列に処理するので、コア数が多いほど速くなります。処理時間の目安は下の表です
- **GPU**: なくても動きます。AI マスク提案は、GPU が使えるときは GPU で、使えないときは CPU で動きます

処理時間の目安は次の表のとおりです（作者の PC での実測）。

| 操作 | 環境 | 2K | 4K | 8K |
|---|---|---|---|---|
| 色の選択・変更 1 回 | Core Ultra X7 358H（16 スレッド） | 約 0.1 秒 | 0.1〜0.3 秒 | 0.5〜1 秒 |
| | 遅い環境 | 0.2〜0.5 秒 | 0.6〜1.6 秒 | 2〜4.5 秒 |
| 自動調整 | Core Ultra X7 358H（16 スレッド） | 約 2 秒 | 約 2.5 秒 | 約 9 秒 |
| | 遅い環境 | 約 11 秒 | 約 13 秒 | 約 50 秒 |

「遅い環境」は同じ PC でターボを切って 1.9GHz に固定し（1 コアの速さが約 2.5 分の 1）、いろかが使うスレッドを 4 本に制限して再現したものです。

### クイックスタート

1. [Releases](https://github.com/yukkuri-aoba/Iroca/releases) から `Iroca_v<バージョン>.zip` をダウンロードして展開し、中の `Iroca_Installer.unitypackage` を Unity Editor のプロジェクトウィンドウにドラッグ＆ドロップして「Import」をクリックします
2. 確認ダイアログで「Install」をクリックすると、最新版がダウンロードされて入ります（VCC / ALCOM からも導入できます。[インストール手順](#インストール手順)）
3. `Tools > いろか` からウィンドウを開きます
4. テクスチャを選び、「スポイトで変えたい色を選ぶ」を押してプレビュー上の色をクリックし、「変更先」で新しい色を決めます
5. 「アバターに登録」で、アバターに色替えを登録します（元のテクスチャは書き換えず、再生・アップロードのときだけ色替えされます）。画像ファイルとして保存したいときは「テクスチャとして書き出す」を押し、出た設定の「適用して保存」を押します

詳しい使い方は **[オンラインマニュアル](https://yukkuri-aoba.github.io/Iroca/manual/)** にまとめています。
いろかウィンドウ右上の「マニュアル」からも開けます。

### 主な機能

#### 色改変
- テクスチャの特定部分を指定して色を変更します（カラーゾーン）
- 色替え対象はプレビュー上の変えたい色をスポイトでクリックして指定します（カラーピック）
- 仕上がりから選ぶ：画像の下に、いくつかの色で塗った仕上がりを並べて、そこから新しい色を選べます
- 自動調整：スポイトしたパーツを AI 提案で解析し、暗部からハイライトまで覆うように許容範囲などを自動で合わせます
- 複数ゾーンが重なる部分の優先度は、ゾーンリストの並び順（`☰` ハンドルをドラッグ）で制御します

#### 境界処理
- エッジぼかし・縁のドット回収・境界クリーンアップに対応します
（境界をきれいに色替えし、縁に元の色が残らないようにする仕組みです）

#### マスク（除外・含める）
- プレビュー上でブラシを使って、色改変しない領域（除外）と必ず色改変する領域（含める）を指定します
- 除外は全ゾーン共通と各ゾーン専用の 2 種類を使い分けられます
- Unity 標準の Undo（Ctrl+Z）に対応しています
- 右クリックメニュー：プレビューを右クリックして、AI 提案やパーツ（メッシュの UV の島）単位でマスクへ追加します
  - AI マスク提案（実験的）：AI が領域を推定してマスクへ追加します。1 回で取れるのは画像上でつながった 1 領域なので、分かれたパーツは領域ごとに繰り返します（Unity Sentis + MobileSAM）
  - パーツ：テクスチャを使うメッシュが見つかると、UV の島やメッシュ単位で追加できます。色では分けられない同じ色の別パーツを分けられます（メッシュが無ければ色だけで選びます）
  - 使っているメッシュはマスク欄の「メッシュ」に出ます。FBX・Prefab をドラッグして指定でき、UV の島の輪郭をプレビューに重ねて表示できます
- Scene でクリックした場所の表示：Scene でモデルをクリックすると、その部分がテクスチャのどこにあるかをプレビューに示します（テクスチャを開いていなければ、そのテクスチャを開きます）

#### 非破壊で色替え（NDMF）
- 元のテクスチャとマテリアルを書き換えずに色替えできます。「アバターに登録」でアバターや衣装に「Iroca Recolor」が付き、再生・アップロードのときだけ色替え済みのテクスチャに差し替わります。外せば元に戻ります
- 再生しなくても、シーンのアバターに色替えが映ります（NDMF のプレビュー）。いろかで設定を動かすとアバターも追従し、登録前のテクスチャでも試せます

#### その他
- プレビュー：ズーム（Ctrl+スクロール・ピンチ・「リセット」で 100%）・前後比較（線で分けて見比べる）・横並び・差分表示・元を表示・「広げる」（画像をウィンドウいっぱいに表示）
- ゾーンのソロ表示：1 つのゾーンだけをプレビューして、どこを選んでいるか確かめられます
- 操作モードの表示：プレビュー上のクリックが何をするかを 1 行で表示し、Esc で解除できます
- プリセット：設定とマスクの保存・読み込み、JSON での書き出し・読み込み対応
- 日本語・英語の自動切り替え

### 向いているケース

- 陰影がはっきりしたテクスチャ
- 単純なベタ塗りのテクスチャ

### あまり向かないケース

- 色の似た部分が多いテクスチャ
- 色のグラデーションが複雑なテクスチャ
- 反射や光沢の強いテクスチャ

これらのケースでも、マニュアルの「困ったとき」で対策を紹介しています。

### インストール手順

VRChat のプロジェクトには次のどちらかで導入します。どちらも、いろかは Unity の `Packages` に入ります。

**インストーラ（unitypackage）から**

1. [Releases](https://github.com/yukkuri-aoba/Iroca/releases) から `Iroca_v<バージョン>.zip` をダウンロードして展開します（中身はインストーラ `Iroca_Installer.unitypackage`・README.txt・LICENSE.txt です。同じ欄の `com.yukkuri-aoba.iroca-<バージョン>.zip` は VCC / ALCOM が取得するパッケージ本体なので、ダウンロードする必要はありません）
2. `Iroca_Installer.unitypackage` を Unity Editor にドラッグ＆ドロップし、ダイアログで「Import」をクリックします
3. 確認ダイアログで「Install」をクリックすると、最新版がダウンロードされて入ります（インターネット接続が必要です。インストーラ自体は自動で消えます）

**VCC / ALCOM から**

1. VCC（または ALCOM）の設定で、リポジトリ `https://yukkuri-aoba.github.io/Iroca/index.json` を追加します
2. プロジェクトの管理画面で「いろか」と「Non-Destructive Modular Framework」（NDMF）を追加します。NDMF もこのリポジトリに載っています

**VRChat SDK の無いプロジェクトに入れる**

インストーラは NDMF も一緒に入れますが、NDMF は VRChat SDK を前提にしているため、SDK の無いプロジェクトではコンパイルエラーになります。そのときはインストーラを使わず、いろかだけを入れます（画像の書き出しが使えます）。

1. [Releases](https://github.com/yukkuri-aoba/Iroca/releases) から `com.yukkuri-aoba.iroca-<バージョン>.zip` をダウンロードします
2. プロジェクトの `Packages` フォルダの中に `com.yukkuri-aoba.iroca` フォルダを作り、zip の中身をそこへ展開します（そのフォルダのすぐ下に `package.json` があるように）

入ったら `Tools > いろか` からウィンドウを開きます。

**新しい版への更新**

新しい版が出ると、いろかのウィンドウに案内が出ます（0.2.1 から）。VCC / ALCOM でプロジェクトの管理画面から「いろか」を最新版にするか、最新の zip をダウンロードし直して、中のインストーラを読み込みます（前にダウンロードしたインストーラは使わないでください。0.3.0 より前のものは、NDMF 2.0 が出た後に、いろかや Modular Avatar などが対応していない NDMF 2.x を入れてしまうおそれがあります）。zip を展開して入れたときは、フォルダの中身を新しい zip の中身に入れ替えます。

案内のために、いろかのウィンドウを開いたとき（1 日 1 回まで）、VCC / ALCOM が読むのと同じ公開リスト（`https://yukkuri-aoba.github.io/Iroca/index.json`）を読みます。通信の仕組み上 GitHub に届く接続元の情報（IP アドレス・Unity のバージョン）のほかは、何も送りません。`Edit > Preferences` の「いろか」でオフにできます。

### ライセンス

[PolyForm Shield License 1.0.0](LICENSE)

- 個人・商用を問わず自由に使用できます
- 本ツールと競合する製品・サービスの提供に使用することは禁止されています
- 改変および再配布は自由に許可されています（競合製品への使用を除く）
- 各規約・ガイドラインに従った使用は利用者の責任です

本ツールは個人が開発した非公式のツールです。Unity Technologies・VRChat Inc. が提供・承認・後援するものではありません。Unity と VRChat は、それぞれの会社の商標または登録商標です。

---

## English

### Key Features

- **Free**: Free to use at its core (tips welcome, purchase optional)
- **For textures without a PSD**: Great when you just want to recolor a single PNG texture
- **Works with merged textures**: The exclusion mask brush makes it easy to isolate parts even when multiple elements share one texture
- **High-precision algorithm**: Accurate recoloring with fine details preserved
- **Works without 3D models**: Works on textures alone (when a mesh is found, UV island selection is also available)

### Requirements

- **Unity 2022.3.22f1** (tested on Windows; not tested on Mac, Linux, or Windows on Arm, such as Snapdragon X)
- Iroca itself works without VCC or the VRChat SDK. The installer, however, is for VRChat projects (see "Projects without the VRChat SDK" under Installation)
- Non-destructive recoloring uses NDMF 1.8 or later (below 2.0). The installer installs it together with Iroca (for VCC / ALCOM, see [Installation](#installation)). Without NDMF, exporting images still works (if NDMF is missing or an unsupported version, uploading an avatar with "Iroca Recolor" is stopped with instructions)
- Auto-tune and AI Mask Suggestion need the AI models (about 44 MB) and, on Unity 2022, Unity Sentis 2.1.3 (2022.3.11f1 or later), or on Unity 6, Inference Engine (the successor to Sentis) 2.6.1. You can install them from the notice at the top of the window, and the version that matches your Unity is installed. Installing Sentis (Inference Engine) also updates Burst and Collections, which the VRChat SDK uses too, and packages such as the Test Framework (they stay even after you remove Iroca)
- Tested with textures up to 8192×8192. Editing and exporting use the original image resolution (8K images use several GB of memory). For images with a side over 8192, editing uses the import Max Size and only exporting ("Apply & Save") uses the original resolution

#### Recommended specs

- **Memory**: 8 GB or more; 16 GB or more is recommended. On top of what Unity uses for your avatar project, Iroca uses about 1 GB for 2K–4K textures, so 2K–4K textures should work normally even on an 8 GB PC. With 8K textures, Unity as a whole uses about 5–7 GB (and about 2 GB more for a moment if you enter Play mode or upload while still editing), so an 8 GB PC runs short of memory and swaps to disk, which can make processing slow or the whole PC sluggish. For 8K textures, 16 GB or more is recommended (we emulated an 8 GB PC by limiting the physical memory Unity can use to 4 GB)
- **CPU**: No minimum (any PC that runs Unity 2022 works). Iroca processes in parallel on multiple cores, so more cores make it faster. See the table below for typical times
- **GPU**: Not required. AI Mask Suggestion uses the GPU when available and falls back to the CPU otherwise

Typical processing times (measured on the author's PC):

| Operation | Setup | 2K | 4K | 8K |
|---|---|---|---|---|
| One color selection / change | Core Ultra X7 358H (16 threads) | about 0.1 s | 0.1–0.3 s | 0.5–1 s |
| | Slow setup | 0.2–0.5 s | 0.6–1.6 s | 2–4.5 s |
| Auto-tune | Core Ultra X7 358H (16 threads) | about 2 s | about 2.5 s | about 9 s |
| | Slow setup | about 11 s | about 13 s | about 50 s |

"Slow setup" is the same PC with turbo disabled and the clock fixed at 1.9 GHz (about 2.5 times slower per core), with Iroca limited to 4 threads.

### Quick Start

1. Download `Iroca_v<version>.zip` from [Releases](https://github.com/yukkuri-aoba/Iroca/releases), extract it, drag and drop `Iroca_Installer.unitypackage` into the Project window of the Unity Editor, click "Import", and then click "Install" in the confirmation dialog (or add it via VCC / ALCOM; see [Installation](#installation))
2. Open the window: `Tools > いろか`
3. Select a texture, press "Pick the Color to Change" and click that color on the preview, then choose the new color in "Target Color"
4. Click `Register to Avatar (Non-Destructive)` (the original texture is kept; the recoloring happens only when entering Play mode or uploading). To save an image file instead, open `Export as a Texture` and click `Apply & Save`

See the **[online manual](https://yukkuri-aoba.github.io/Iroca/manual/)** for detailed instructions
(the `Manual` button at the top of the Iroca window opens it in your browser).
The manual is in Japanese for now; an English version will follow.

### Main Features

#### Recoloring
- Target specific texture areas and change their color (Color Zones)
- Select the color to replace by picking it directly on the preview (Color Pick)
- Pick from Results: see the result in several colors below the image and choose the new color from them
- Auto-tune: analyzes the picked part with the AI suggestion and sets the tolerance and related settings to cover it from shadows to highlights
- Control priority across overlapping zones by their order in the zone list (drag the `☰` handle to reorder)

#### Boundary Processing
- Edge Feather / AA Edge Cleanup / Edge Decontamination for smooth color transitions

#### Masks (Exclude / Include)
- Paint the areas to protect (Exclude) and the areas to always recolor (Include) directly on the preview
- Exclude supports both a common mask and per-zone masks
- Integrated with Unity's standard Undo (Ctrl+Z)
- Right-click menu: right-click the preview to add an AI-suggested region or a mesh part (UV island) to a mask
  - AI Mask Suggestion (experimental): the AI estimates the region and adds it to the mask. One use picks one connected region of the image, so repeat for each region of a split part (Unity Sentis + MobileSAM)
  - Parts: when a mesh using the texture is found, add whole UV islands or meshes. This separates same-colored parts that color alone cannot split (without a mesh, selection uses color only)
  - The meshes in use are shown in the "Mesh" field of the mask section. Drag an FBX or prefab there to choose one, and overlay the UV island outlines on the preview
- Show the spot you click in the Scene: click the model in the Scene view to see where that part is on the texture (if no texture is open, the texture of that part is opened)

#### Non-destructive recoloring (NDMF)
- Recolor without changing the original texture or materials. "Register to Avatar (Non-Destructive)" adds "Iroca Recolor" to the avatar or outfit, and the recolored texture is swapped in only when entering Play mode or uploading. Remove it to go back
- See the recoloring on the avatar in the Scene without entering Play mode (NDMF preview). The avatar follows as you change settings in Iroca, even for textures not registered yet

#### Other
- Preview: zoom (Ctrl+Scroll, pinch, and Reset), Compare (split line), Side by Side, Diff, Original, and Expand (the image fills the window)
- Solo a zone: preview a single zone to check what it selects
- Current mode row: one line showing what a click on the preview does, with Esc to leave the mode
- Presets: save and load settings with masks, JSON export/import
- Auto language detection (Japanese / English)

### Best Use Cases

- Textures with clear, well-defined shading
- Textures with simple flat colors

### Limitations

- Textures with many similarly colored areas
- Textures with complex color gradients
- Textures with reflections or specular highlights

The manual's troubleshooting chapter covers workarounds and tips.

### Installation

For a VRChat project, use either method. Both install Iroca into your project's `Packages`.

**From the installer (unitypackage)**

1. Download `Iroca_v<version>.zip` from [Releases](https://github.com/yukkuri-aoba/Iroca/releases) and extract it (it contains the installer `Iroca_Installer.unitypackage`, README.txt and LICENSE.txt; the `com.yukkuri-aoba.iroca-<version>.zip` in the same list is the package that VCC / ALCOM download, so you don't need it)
2. Drag and drop `Iroca_Installer.unitypackage` into the Unity Editor and click "Import" in the dialog
3. Click "Install" in the confirmation dialog. The latest version is downloaded and installed (requires an internet connection; the installer removes itself)

**From VCC / ALCOM**

1. In VCC (or ALCOM) settings, add the repository `https://yukkuri-aoba.github.io/Iroca/index.json`
2. Add "いろか" and "Non-Destructive Modular Framework" (NDMF) from your project's management screen. NDMF is also listed in this repository

**Projects without the VRChat SDK**

The installer also installs NDMF, which assumes the VRChat SDK and causes compile errors in projects without it. In that case, install Iroca alone instead of using the installer (image export works).

1. Download `com.yukkuri-aoba.iroca-<version>.zip` from [Releases](https://github.com/yukkuri-aoba/Iroca/releases)
2. Create a `com.yukkuri-aoba.iroca` folder inside your project's `Packages` folder and extract the zip there (so that `package.json` is directly inside that folder)

Then open the window via `Tools > いろか`.

**Updating to a new version**

When a new version is released, the Iroca window shows a notice (from 0.2.1). Update "いろか" to the latest version from your project's management screen in VCC / ALCOM, or download the latest zip again and import the installer inside it (do not reuse an installer you downloaded before: installers older than 0.3.0 may install NDMF 2.x after NDMF 2.0 is released, which Iroca, Modular Avatar and others do not support). If you installed by extracting the zip, replace the folder's contents with the new zip.

For this notice, when you open the Iroca window (at most once a day), Iroca reads the same public listing that VCC / ALCOM reads (`https://yukkuri-aoba.github.io/Iroca/index.json`). Apart from what any connection shows GitHub (your IP address and the Unity version), nothing is sent. You can turn it off in `Edit > Preferences` > Iroca.

### License

[PolyForm Shield License 1.0.0](LICENSE)

- Free to use for personal and commercial purposes.
- Cannot be used to provide a product that competes with this software.
- Modification and redistribution are freely permitted (except for competing products).
- Use in accordance with each license and guideline is the responsibility of the user.

Iroca is an unofficial tool made by an individual developer. It is not provided, endorsed, or sponsored by Unity Technologies or VRChat Inc. Unity and VRChat are trademarks or registered trademarks of their respective owners.

---

## クレジット / Credits

開発者・AI 補助・AI マスク提案のモデル（MobileSAM）・アルゴリズムの開発に使用させていただいたモデルとテクスチャ・サードパーティの一覧は、[CREDITS.md](CREDITS.md) にまとめています。
いろかのウィンドウ右上の「…」の「クレジット」からも開けます。

Developer, AI assistance, the AI mask model (MobileSAM), the avatar and outfit data used to develop the algorithms, and third-party notices are listed in [CREDITS.md](CREDITS.md). You can also open it from "Credits" in the "…" menu of the Iroca window.

Copyright (c) 2026 yukkuri__aoba  
Licensed under [PolyForm Shield License 1.0.0](LICENSE)

### 連絡先 / Contact

- Misskey.io: [@yukkuri__aoba@misskey.io](https://misskey.io/@yukkuri__aoba)
