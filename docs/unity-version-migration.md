# 新しい Unity への対応（将来必要な修正）

Unity 6.5 以降で、いろかはそのままではコンパイルできない。今の利用者には影響しないので**まだ直していない**が、
VRChat の制作環境が 6.5 以降へ進むときには必須になる。その修正の一覧・直し方・確かめ方をここに置く。

コンパイルで確かめた内容は 2026-10-31 時点（`dev-0.4.0` の 5c9adef）。2026-11-13（ebc2504f）に、その後に増えた分を検索で足した
（下の「10-31 の後に増えた箇所」。コンパイルはしていない）。修正を始める前に「4. もう一度調べる手順」で一覧を取り直す。
Unity 6（6000.0）の検証ホストは `docs/development-setup.md`、再読み込みと Undo のバージョンによる違いは `docs/architecture.md`。

## 1. いつ直すか

**2026-11-19 に、Unity 6 版の VRChat SDK がオープンベータになった: SDK 3.11.0-beta.1・Unity 6000.0.67f1・Creator Companion 2.5.0-beta.3**
（2026-11-27 に確認。正式版の日付と、その後に 6.3 以降へ進むかは書かれていない。Built-in Render Pipeline のまま）。
6000.0 なので、下の表では「不要」に当たる。6000.0.67f1 はいろかの Unity 6 の検証ホスト `Iroca_U6` と同じバージョンで、
開発機とテスト用 PC の両方に入っている（`docs/development-setup.md`）。テスト用 PC の 2022.3.22f1・6000.0.67f1 には、Quest 向けに要る
Android Build Support も入れてあり、Quest 向けのビルドのスクリプト `-SdkBuild -BuildTarget Android` は 2026-11-27 に両方のバージョンで通った
（実アバターの Quest 版・テクスチャは ASTC・色替えした面の期待との差 0。`docs/testing-architecture.md`）。安定版の SDK は 3.10.6（2026-10-30）で Unity 2022.3 のまま。
**ベータの SDK を入れたプロジェクトでの動作は 2026-11-27 に確かめた（いろかの修正は不要）**。テスト用 PC のホスト
`Iroca_U6_VRC`（Unity 6000.0.67f1・SDK 3.11.0-beta.1）と、ツールのバージョンをそろえた比較用の `Iroca_U2022_VRC`（2022.3.22f1・SDK 3.10.6）に、
NDMF 1.15.1・Modular Avatar 1.19.1・Avatar Optimizer 1.9.24-rc.1・lilToon 2.4.1・VRCFury 1.1523.0・TexTransTool 1.1.0-beta.9（と 1.0.2）・
lilycalInventory 1.5.2・Avatar Menu Creator for MA 1.39.0・FaceEmo 1.7.0・Poiyomi 10.0.31 ほかを入れて比べた:
- コンパイルエラーは両方 0、いろかの警告も 0。EditMode は両方 869 件で結果が同じ（失敗 2 件は MA 1.19 で出るテスト同士の干渉で、Unity のバージョンと関係しない。単独なら通る）。
- 実際のアバターに MA（衣装の Merge Armature・メニュー・Material Setter・Bone Proxy）・AAO（Trace and Optimize・Merge Skinned Mesh）・
  TexTransTool（AtlasTexture）・lilycalInventory・VRCFury・いろかを付け、アップロードと同じ前処理を通すと、両方のバージョンで全ツールが合格。
  いろかの色替えは AAO でまとめたメッシュ・TexTransTool のアトラスの中にも残る。
- `-SdkBuild`（バンドルを作って読み戻す）も Unity 6 で合格。ただし Unity 6 で初めて開いたとき、Avatar Menu Creator for MA の 1 ファイルについて
  Unity が「Script Updating Consent」（古い API の書き換えの同意）を聞き、押すまで止まる（2022 では出ない。いろかのファイルは対象外）。
- 依存の宣言で SDK 3.11 を外しているもの（入れるときに VCC/ALCOM に断られうる）: AAO 1.9.24-rc.1（`<3.11.0`）・Gesture Manager 3.9.9・Av3Manager 2.1.2。
詳しい手順と数字は dev_safe の `docs/unity6_tool_coexistence_2026-11-27/README.md`。
**正式版の SDK が使うバージョンが 6000.0 から変わったら、次の表で判断し直す。**

| VRChat の SDK が使うバージョン | 対応 |
|---|---|
| 2022.3・6000.0 | 不要（廃止の診断 0 を確認済み） |
| 6.1〜6.4 | 4 の手順でそのバージョンを確かめてから決める（未確認） |
| 6.5 以上 | 必須 |

`package.json` の `"unity": "2022.3"` は下限だけなので、VRChat 以外の 6.5 以上のプロジェクトには今でも入れられ、
入れるとコンパイルエラーになる。そうした環境を支える必要が出たら、VRChat を待たずに直す。

## 2. 修正が必要な箇所

Unity 6000.7.0b7 と 7000.0.0a12 で実際にコンパイルした結果。どちらも同じだった。Core と Runtime に該当は無い。

### コンパイルエラー（13 箇所）

| ファイル | 場所 | 使っている API | 用途 |
|---|---|---|---|
| `Code/Infra/LivePreview.cs` | `Target.GetHashCode`（2 箇所） | `GetInstanceID` | ハッシュ |
| `Code/Infra/PreviewTargeting.cs` | `Routes.IdOf` | `GetInstanceID` | ハッシュ |
| `Code/UI/MeshPartController.cs` | `SceneStamp` | `Scene.handle` の `int` への変換 | シーンの組を表す値 |
| `Code/Infra/PreviewTargeting.cs` | `Routes` のコンストラクタ（2 箇所） | `GetInstanceID` | 比べるための並べ替え |
| `Code/Application/SessionPersistence.cs` | `MarkRecipeSynced`・`RecipeChangedOutside` | `GetInstanceID` | 辞書のキー |
| `Code/Infra/MeshUvLocator.cs` | `Dedup` | `GetInstanceID` | 重複除去のキー |
| `Code/Infra/MaterialColorSettings.cs` | `Signature` | `GetInstanceID` | 変更検知の文字列 |
| `Code/UI/IrocaWindow.cs` | `EnabledSinceEditorStartKey` | `GetInstanceID` | `SessionState` のキー |
| `Code/UI/IrocaWindow.Document.cs` | `MaskHistorySpillPath` | `GetInstanceID` | 退避ファイルの名前 |
| `Code/Automation/IrocaAutomation.Inspect.cs` | `FindSceneObject` | `EditorUtility.InstanceIDToObject` | MCP の `#123` 指定 |

テストにも同じ API がある（コンパイルは未確認、検索で確認）: `scripts/editor-tests/AutomationTests.cs`・
`scripts/editor-tests/UndoReloadScenario.cs`。

### 10-31 の後に増えた箇所（2026-11-13 に検索で確認。コンパイルは未確認）

同じ API（`GetInstanceID`・`InstanceIDToObject`）なので、エラーになる見込み。上の 13 箇所と合わせて **23 箇所**。

| ファイル | 場所 | 使っている API | 用途 |
|---|---|---|---|
| `Code/UI/MaskPaintView.cs` | `_targetByTexture` の読み書き（3 箇所） | `GetInstanceID` | 辞書のキー |
| `Code/Infra/RecipeRegistration.cs` | 重複を見る `HashSet`（2 箇所） | `GetInstanceID` | 重複除去のキー |
| `Code/Infra/MeshUvLocator.cs` | 読み取った UV のキャッシュ（2 箇所。`Dedup` とは別） | `GetInstanceID` | 辞書のキー |
| `Code/Infra/SceneRendererChanges.cs` | `Affects` | `EditorUtility.InstanceIDToObject` | 変わったものが Renderer かを見る |
| `Code/Automation/IrocaAutomation.Inspect.cs` | `InspectScene`・`Ambiguous`（2 箇所） | `GetInstanceID` | MCP の出力の `instanceId` と、あいまいなときの `#ID` の一覧 |

名前から見て `EntityId` へ置き換わる側の候補（**エラーになるかは未確認**。4 箇所）:

| ファイル | 場所 | 使っている API |
|---|---|---|
| `Code/Infra/NonDestructiveApplier.cs`・`Code/Infra/RecipeRegistration.cs`・`Code/UI/IrocaRecolorEditor.cs` | 消えたレシピ（Missing）の欄の見分け | `SerializedProperty.objectReferenceInstanceIDValue` |
| `Code/Infra/SceneRendererChanges.cs` | `Affects` | `ObjectChangeEvents` の引数の `instanceId` |

### 警告（7 箇所）

| ファイル | 場所 | 使っている API |
|---|---|---|
| `Code/Infra/MaterialColorSettings.cs` | `FindForTexture` | `FindObjectsSortMode` |
| `Code/Infra/MeshUvLocator.cs` | `FindForTexture` | `FindObjectsSortMode` |
| `Code/Infra/RecipeRegistration.cs` | `SuggestTarget`・`OtherUsers`・`UsedOutside`・`CountSceneMaterialsUsing` | `FindObjectsSortMode` |
| `Code/UI/IrocaWindow.MaterialColor.cs` | `RefreshShadowMismatch`（11-13 に検索で確認） | `FindObjectsSortMode` |

## 3. 直し方

**2022.3 を支えたまま直す。** 置き換え先は 2022.3 にも 6000.0 にも無い（`GetEntityId`・`EditorUtility.EntityIdToObject`・
ソート引数の無い `FindObjectsByType`・`AssetPackage.Package.Export` は、どちらのバージョンでもコンパイルできないと確認した）。
バージョンの境目は公式の説明（6.4 で `EntityId` に置き換わり、6.5 でエラー）から `UNITY_6000_4_OR_NEWER` を候補にする。
6.4 の DLL では未確認なので、実装するときに確かめる。

1. **ハッシュとシーンの組を表す値は `GetHashCode()` に替える。** `LivePreview`・`Routes.IdOf` は `Object.GetHashCode()`、`SceneStamp` は
   `handle.GetHashCode()`。4 つのバージョンすべてでコンパイルできるので `#if` が要らない。`Routes.IdOf` は消えたオブジェクトでも
   値が変わらないことを前提にしている。新しいバージョンでも同じかは実行して確かめる（未確認）。
2. **識別に使う箇所はバージョンの違いを 1 か所へ閉じ込める。** `Code/Infra` に小さな型か関数を作り、2022.3 では `int`、
   新しいバージョンでは `EntityId` を持たせる。
   - `int` に詰めない。`EntityId` は 8 バイトで、`GetHashCode()` を識別子の代わりにしないよう公式が注意している。
   - 文字列にするとき（`Signature`・`SessionState` のキー・ファイル名）は `EntityId.ToULong` を使う。`ToString()` の形に頼らない。
   - `CompareTo` は 6.7 と 7.0 にあるので、`Routes` の並べ替えはそのまま書ける（順序に意味は無く、同じ順に揃えば足りる）。
3. **MCP の `#123` は仕様を決めてから直す。** ここだけは機械的に置き換えられない。`FindSceneObject` は `int.TryParse` で読むので、
   64 ビットの ID を受けられない。`ulong` で読んで `EntityId.FromULong` に渡すのが候補。MCP for Unity が新しいバージョンで
   どの形の ID を返すかを先に確かめる。ツールの説明（`Code/McpIntegration/IrocaMcpTools.cs`）とテストも合わせる。
4. **`FindObjectsSortMode` は 1 つの関数にまとめる。** 7 箇所とも `None` で順序に頼っていないので、新しいバージョンではソート引数の
   無い多重定義を呼ぶだけでよい。
5. **`ExportPackage` は無くなった。** 使っていたのは配布物を作る古いヘルパー（`BuildHelper`）だけで、2026-11-13 に消した
   （配布は VPAI インストーラ。`scripts/Build-VpmPackage.ps1`）。

確かめること:

- 2022.3.22f1・6000.0.67f1・対象のバージョンのすべてで廃止の診断が 0。
- 2022.3 で出力が変わらない（ソース構造検査・golden・unit-run。`docs/testing-architecture.md`）。
- **ID が再読み込みをまたいで保たれること。** `EnabledSinceEditorStartKey` と `MaskHistorySpillPath` はこれを前提にしている。
  `WindowRestoreTests` と `UndoReloadScenario` を新しいバージョンで回す。

## 4. もう一度調べる手順

Unity を入れなくても、DLL だけで確かめられる。

1. バージョンと revision を `https://services.api.unity.com/unity/editor/release/v1/releases?version=<major.minor>` で調べる。
2. `https://download.unity3d.com/download_unity/<revision>/LinuxEditorInstaller/Unity-<版>.tar.xz` から `Editor/Data/Managed` だけ
   取り出す（`scripts/cloud/setup.sh` と同じ方法。全体で約 4GB、取り出すのは 1 バージョンあたり 80MB ほど）。Python の `tarfile` の `r|xz` で
   流しながら読めば、書庫をディスクに置かずに済む。Windows のインストーラは 7-Zip では開けない。
3. 動いている作業ツリーと分けるため、`git archive HEAD Code scripts/build-check` を一時フォルダへ展開し、そこでコンパイルする:
   ```
   dotnet build scripts/build-check/IrocaEditor.csproj -p:UnityEditorPath=<取り出した Managed>
   dotnet build scripts/build-check/IrocaEditor.Debug.csproj -p:UnityEditorPath=<取り出した Managed>
   ```
4. 下の層にエラーがあると、上の層はコンパイルされない。**一時フォルダのコピーを機械的に直して、エラーが消えるまで繰り返す。**
   1 回の結果だけでは全部出ない（今回は 2 周目で UI と Automation の 4 箇所が出た）。`CS0612`・`CS0618`・`CS0619` を集める。
5. 検索だけでは足りない。`Scene.handle` の暗黙の変換のように、API の名前がコードに現れないものがある。

## 5. 今は直さないが、知っておくこと

| 項目 | 今の状況 | いつ考えるか |
|---|---|---|
| Mono の廃止（CoreCLR） | 7.0 で Editor が CoreCLR になり、再読み込みで static がリセットされなくなる。書き換え可能な static は約 71 個（正規表現での概数）。`BinaryFormatter`・`AppDomain`・`Assembly.Location` は使っていない。`[AutoStaticsCleanup]` などの新しい属性で後始末を書く | 7.0 に対応するとき。上の修正より大きい |
| Built-in Render Pipeline の削除 | 7.0 で削除予定。`Code/UI/PreviewDiff.shader` は `UnityCG.cginc` に依存している（7000.0.0a12 にファイルは残っている）。`AppearanceRenderer` は `Hidden/BlitCopy` と lilToon のベイカーを使う | VRChat の方針が出たら |
| IMGUI | 廃止予定は見つからず、7.0 でも警告なし。UI Toolkit が推奨されているだけ | 移行しない |
| Inference Engine | Unity 6 では 2.6.1 に固定（`MaskSuggestInstall`。2026-12-27 に 2.4.1 から上げた。2.5 以降に CoreCLR 対応が入っている）。2022.3 の Sentis 2.1.3 は最新のまま | Unity のバージョンを上げるとき。モデルの動作も確かめ直す |
| NDMF の `WithData` | 1.13 で非推奨だが、下限の 1.8.0 にはこれしか無いので警告を抑止している（`IrocaPreviewFilter`） | 下限を 1.13 以上に上げるとき |
| 作ったテクスチャの mipmap limit（2026-11-10 に対処済み） | 6000.0 では `new Texture2D(w, h, format, mipChain, linear)` が既定の `MipmapLimitDescriptor`（useMipmapLimit = false）を渡すので、作ったテクスチャが `ignoreMipmapLimit = true`（画質設定の上限を無視する）になる。2022.3 は false。いろかは非破壊ビルドとシーンのプレビューのテクスチャを `RecipeTextureBuilder.NewLike` で作り、元の取り込みの「Ignore Mipmap Limit」と Mipmap Limit Group を写す（6000 は Descriptor を受け取る多重定義、2022.3 は 8 引数の多重定義。8 引数の多重定義は 6000 で `[Obsolete]`）。2022.3 では形式を変える `Reinitialize` と `CompressTexture` が「Ignore Mipmap Limit」を既定へ戻す（グループは残る）ので写し直している。`NonDestructiveTests.Build_CopiesTheMipmapLimitSettingsFromTheSource` を両方のバージョンで回す | テクスチャを作るコードを足すとき（`NewLike` を使う） |
| CI | `ci.yml` は 2022.3.22f1 だけを見ていて、新しいバージョンでの退行に気づけない | 新しいバージョンに対応した後 |
| 公開されていない API（リフレクション） | 2 か所で Unity の非公開のフィールドを読む。どちらも、見つからない・型が違うときは使わずに動く（コンパイルは通るので、気づけるのはテストだけ）。**Esc の解除**: `EditorApplication.globalEventHandler`（`IrocaWindow.InstallGlobalEscape`）。無ければ、Esc はプレビューのウィンドウにフォーカスがあるときだけ使える。同じ所で Ctrl を押した時刻も受け、タッチパッドのピンチと Ctrl+スクロールを見分ける（`ZoomGesture`）。無ければ、ピンチも Ctrl+スクロールの速さで動く。**色のウィンドウの持ち主**: `ColorPicker.m_ColorChangedCallback`・`ColorPicker.m_DelegateView` と `EditorWindow.m_Parent`（`IrocaWindow.ColorPickerMayBelongTo`。2022.3 の色の欄は表示枠へ、6000.0 の色の欄は欄のコールバックへ色を送る）。読めなければ、このウィンドウから開いた色のウィンドウが出ているとみなす（ゾーンのカードの畳む/開くを、色のウィンドウが閉じるまで待つ。畳んだカードを押すと、ほかのツールの色のウィンドウも閉じる）。2022.3.22f1・6000.0.67f1 にはどちらもある | Unity のバージョンを上げるとき、`WindowUndoTests` の `GlobalEscape_HookIsAvailableOnThisUnity`・`ColorPicker_OwnerCanBeReadOnThisUnity` が落ちたら |

## 6. 確かめていないこと

- 6.7 と 7.0 はコンパイルだけ。ウィンドウの動作もシェーダーのコンパイルも試していない。
- 6.1〜6.6 は公式文書だけで、DLL では確かめていない。`Scene.handle` がどのバージョンからエラーかは分からない。
- 6.7 と 7.0 のアップグレードガイドは未公開（2026-10-31 時点）。
- DLL は Linux 版を使った。
- Sentis・NDMF・MCP の統合は 7.0 に対してコンパイルしたが、組み合わせた DLL は手元のホストにある古いバージョンで、各パッケージの最新版ではない。

## 出典

- [InstanceID から EntityId への移行](https://docs.unity.com/en-us/engine/current/manual/scripting/get-started/instanceid-to-entityid-migration)
- アップグレードガイド: [6.3](https://docs.unity.com/en-us/engine/6000.6/manual/upgrade-guides/upgrade-guide-unity63.md)・[6.5](https://docs.unity.com/en-us/engine/6000.5/manual/upgrade-guides/upgrade-guide-unity65.md)・[6.6](https://docs.unity.com/en-us/engine/6000.6/manual/upgrade-guides/upgrade-guide-unity66.md)
- [Path to CoreCLR, 2026: Upgrade Guide](https://discussions.unity.com/t/path-to-coreclr-2026-upgrade-guide/1714279)
- [The path to a single Render Pipeline in Unity 7](https://unity.com/topics/the-path-to-a-single-render-pipeline-in-unity-7)
- [Inference Engine の変更履歴](https://docs.unity3d.com/Packages/com.unity.ai.inference@2.6/changelog/CHANGELOG.html)
- [Developer Update 2026-11-19（Unity 6 の SDK のオープンベータ）](https://ask.vrchat.com/t/developer-update-19-november-2026/49409)・[Creator Companion 2.5.0-beta.3](https://vcc.docs.vrchat.com/news/release-2.5.0/)
- [VRChat SDK 3.10.6](https://creators.vrchat.com/releases/release-3-10-6/)・[VRChat 2026.3.3](https://docs.vrchat.com/docs/vrchat-202633)・[Developer Update 2026-08-27](https://ask.vrchat.com/t/developer-update-27-august-2026/48877)
