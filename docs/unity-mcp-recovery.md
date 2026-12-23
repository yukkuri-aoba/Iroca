# Unity MCP が使えなくなったときの復旧

Claude Code から Unity を操作する MCP（MCP for Unity）が「繋がらない」「操作先が無い」と言ったときの手順。
まず点検を回す。読むだけで、Unity やサーバーは止めない。

```
python tools/unity_mcp_check.py              # 点検（読むだけ）
python tools/unity_mcp_check.py --start      # サーバーが落ちていれば、切り離して起動してから点検
```

| 終了コード | 意味 | 次にすること |
|---|---|---|
| 0 | サーバーが動き、Unity が 1 台以上つながっている | Claude 側で `/mcp` から UnityMCP を再接続（セッションによっては要る） |
| 1 | サーバーが動いていない | `--start` で起動し、Claude 側で `/mcp` の再接続 |
| 2 | サーバーは動いているが、つながっている Unity が無い | Unity を開く（下の「症状 2」） |

## 仕組み（なぜ勝手に使えなくなるか）

- MCP サーバー（`mcpforunityserver`、バージョン 10.1.2、HTTP `http://127.0.0.1:8080/mcp`）は、**Unity が起動したときに子プロセスとして起動される**。
- Unity を閉じると、その子のサーバーも落ちることがある。すると Claude Code 側は `ECONNREFUSED` のまま戻らず、`/mcp` で再接続するまで使えない。
- Unity は 1 台ずつサーバーに登録される（`/api/instances` で見える）。2 台以上つながると、操作先を選んでいないセッションはエラーになる。
- 切り離して起動したサーバー（`--start`）は、Unity を閉じても、点検を終えても残る。Unity が後から起動すると、そのまま自動でつながる。

確認に使うエンドポイント（どちらも読むだけ）:

- `GET http://127.0.0.1:8080/health` … 動いていれば `{"status":"healthy","version":"10.1.2",...}`
- `GET http://127.0.0.1:8080/api/instances` … つながっている Unity の一覧（プロジェクト名・hash・Unity のバージョン）

Claude Code の設定（`~/.claude.json`）では、UnityMCP は `http://127.0.0.1:8080/mcp` を指している。ポートを変えたら、そちらも直す。

## 症状ごとの対処

### 症状 1: 「UnityMCP が繋がらない」「ECONNREFUSED」

1. `python tools/unity_mcp_check.py` → 終了コード 1 なら `--start`。
2. 起動したら、Claude Code で `/mcp` を開いて UnityMCP を再接続する（自動では戻らない）。
3. Unity が開いていなければ、使う環境（Iroca_Lite・Iroca_Try050 など）を開く。

### 症状 2: サーバーは動くが、Unity がつながっていない（終了コード 2）

- Unity が開いていない → 使う環境を開く。
  - 起動は `Start-Process '<Unity.exe>' -ArgumentList '-projectPath "<プロジェクト>"'`。前面化はしない（ユーザーの入力を奪わないため）。
  - Unity.exe のパスは `C:\Program Files\Unity\Hub\Editor\<版>\Editor\Unity.exe`。バージョンはプロジェクトの `ProjectSettings/ProjectVersion.txt` で見る。
- Unity が開いているのにつながらない → MCP の自動開始が切れている可能性。
  - 自動開始の設定は EditorPrefs `MCPForUnity.AutoStartOnLoad`。Iroca の開発用の環境では常時 ON でよい。
  - Unity の `Window > MCP for Unity` で Start Session を押す。
  - 別のポートのサーバーにつながっている場合もあるので、`--port` を付けて点検し直す。

### 症状 3: 「操作先が選ばれていない」「2 台つながっている」

- `mcpforunityserver` は、セッションごとに操作先を覚える。1 台のときは自動で固定される。
- 2 台以上あるときは、そのセッションで `set_active_instance` に `名前@hash` を渡して選ぶ（例: `Iroca_Lite@xxxx`）。`/api/instances` の hash を使う。
- 選んだ先はそのセッションだけで使われる。他のセッションには影響しない。

### 症状 4: Unity を閉じたら、サーバーごと落ちた

- 落ちた後は `--start` で起動し直す。起動したサーバーは切り離されているので、次からは Unity を閉じても残る。
- Unity が起動したサーバー（子）が残っているのに、つながらない場合は、その子のプロセスを確かめる。**既存の Unity やサーバーを、ユーザーの了承なしに強制終了しない。**

### 症状 5: Unity の「Burst Package Update Detected（再起動して）」の後、つながらない

- Sentis を入れた直後などに出る。そのあとの背面の Unity は MCP が再接続しない。
- Unity を閉じて開き直す（`WM_CLOSE`。強制終了はしない）。開き直したら点検する。

### 症状 6: 点検は 0 なのに、ツールがエラーになる

- セッションの操作先が古い可能性。`/mcp` で再接続し、`set_active_instance` で選び直す。
- EditMode のテストや長い `execute_code`（30 秒を超える）は、接続が切れることがある。処理は最後まで走るので、待ち時間を分ける。

## 自分で止める場合（テスト用の起動だけ）

`--start` で起動したサーバーは、pidfile で特定して止める。pidfile は `%LOCALAPPDATA%\Iroca\unity-mcp\mcp_http_<ポート>.pid`。
止めるのは**自分が起動したもの**だけ。`taskkill /PID <pid> /T /F`（子を含めて止める）。

ログは `%LOCALAPPDATA%\Iroca\unity-mcp\server-<ポート>.log`。

## 版を上げるとき

- サーバーのバージョンは `tools/unity_mcp_check.py` の `SERVER_VERSION`（既定 10.1.2）。Unity 側の MCP パッケージ（`com.coplaydev.unity-mcp`）のバージョンに合わせる。
- バージョンがずれると、Unity とサーバーが合わずにつながらないことがある。`/health` の `version` と Packages のバージョンを見比べる。

関連: `docs/development-setup.md` の 5 章（軽いホストの作り方）
