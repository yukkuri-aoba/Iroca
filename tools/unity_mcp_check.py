"""Unity MCP（MCP for Unity）の点検と、落ちたサーバーの復旧。

既定は読むだけの点検。サーバーが落ちていて `--start` を付けたときだけ、
切り離した状態（この Python が終わっても、Unity を閉じても落ちない）でサーバーを起動する。

    python tools/unity_mcp_check.py              # 点検（終了コード 0/1/2 で結果を返す）
    python tools/unity_mcp_check.py --start      # サーバーが落ちていれば起動してから点検

終了コード:
    0  サーバーが動き、Unity が 1 台以上つながっている
    1  サーバーが動いていない（--start で起動できる）
    2  サーバーは動いているが、つながっている Unity が無い（Unity を開く）

復旧の手順と、症状ごとの対処は docs/unity-mcp-recovery.md。
"""

import argparse
import json
import os
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

# サーバーのバージョン。Iroca_Try050 の Packages/manifest.json が指す com.coplaydev.unity-mcp の
# バージョン（health が返す 10.1.2）に合わせる。Unity 側のパッケージを上げたら、ここも合わせる。
SERVER_VERSION = "10.1.2"
DEFAULT_PORT = 8080

# Windows でサーバーを親から切り離す（Unity を閉じても、この点検を終えても落ちないように）
DETACHED_PROCESS = 0x00000008
CREATE_NEW_PROCESS_GROUP = 0x00000200
CREATE_NO_WINDOW = 0x08000000


def state_dir() -> Path:
    base = os.environ.get("LOCALAPPDATA") or str(Path.home())
    path = Path(base) / "Iroca" / "unity-mcp"
    path.mkdir(parents=True, exist_ok=True)
    return path


def get_json(url: str, timeout: float = 4.0):
    try:
        with urllib.request.urlopen(url, timeout=timeout) as res:
            return json.loads(res.read().decode("utf-8"))
    except (urllib.error.URLError, OSError, ValueError):
        return None


def server_health(base: str):
    return get_json(f"{base}/health")


def server_instances(base: str):
    data = get_json(f"{base}/api/instances")
    if not data or not data.get("success"):
        return []
    return data.get("instances", [])


def unity_running() -> bool:
    if os.name != "nt":
        return False
    out = subprocess.run(
        ["tasklist", "/FI", "IMAGENAME eq Unity.exe", "/NH"],
        capture_output=True, text=True, encoding="cp932", errors="replace",
    ).stdout
    return "Unity.exe" in out


def start_server(port: int) -> bool:
    uvx = shutil.which("uvx") or str(Path.home() / ".local" / "bin" / "uvx.exe")
    if not Path(uvx).exists():
        print(f"uvx が見つかりません（{uvx}）。uv を入れてから再実行してください。")
        return False

    d = state_dir()
    log = open(d / f"server-{port}.log", "ab")
    pidfile = d / f"mcp_http_{port}.pid"
    cmd = [
        uvx, "--from", f"mcpforunityserver=={SERVER_VERSION}", "mcp-for-unity",
        "--transport", "http", "--http-url", f"http://127.0.0.1:{port}",
        "--project-scoped-tools", "--pidfile", str(pidfile),
    ]
    subprocess.Popen(
        cmd,
        stdin=subprocess.DEVNULL, stdout=log, stderr=log,
        creationflags=DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW,
        close_fds=True,
    )
    print(f"サーバーを切り離して起動しました（版 {SERVER_VERSION}・ログ {d / f'server-{port}.log'}）。")

    base = f"http://127.0.0.1:{port}"
    deadline = time.time() + 90  # 初回は uv が取りに行くので待つ
    while time.time() < deadline:
        if server_health(base):
            print("起動を確認しました（/health が応答）。")
            return True
        time.sleep(2)
    print("90 秒待っても /health が応答しません。ログを見てください。")
    return False


def main() -> int:
    parser = argparse.ArgumentParser(description="Unity MCP の点検と復旧")
    parser.add_argument("--start", action="store_true", help="サーバーが落ちていれば切り離して起動する")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT)
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")

    base = f"http://127.0.0.1:{args.port}"
    health = server_health(base)
    if not health and args.start:
        print(f"ポート {args.port} のサーバーは応答していません。")
        if start_server(args.port):
            health = server_health(base)

    if not health:
        print(f"[NG] サーバーが応答しません（{base}）。")
        print("     復旧: python tools/unity_mcp_check.py --start")
        print("     （Unity を開くだけでは直らないことがあります。手順は docs/unity-mcp-recovery.md）")
        return 1

    print(f"[OK] サーバーが応答します（版 {health.get('version', '?')}・{base}）。")
    instances = server_instances(base)
    if not instances:
        print("[NG] つながっている Unity がありません。")
        if unity_running():
            print("     Unity.exe は動いています。MCP の自動開始が切れているか、接続前か、")
            print("     別のポート（--port）のサーバーにつながっている可能性があります。")
            print("     Unity の Window > MCP for Unity で Start Session を押す（自動開始が常時 ON なら数秒待つ）。")
        else:
            print("     Unity.exe が動いていません。Iroca_Lite・Iroca_Try050 などを開く（docs/development-setup.md 5 章）。")
        return 2

    print(f"[OK] つながっている Unity: {len(instances)} 台")
    for inst in instances:
        name = inst.get("project", "?")
        hash_ = inst.get("hash", "?")
        print(f"     - {name}@{hash_}  Unity {inst.get('unity_version', '?')}")
    if len(instances) > 1:
        print("     2 台以上つながっています。操作先を選んでいないセッションはエラーになります。")
        print("     セッションで set_active_instance に「名前@hash」を渡して選ぶ（例: Iroca_Lite@xxxx）。")
    return 0


if __name__ == "__main__":
    sys.exit(main())
