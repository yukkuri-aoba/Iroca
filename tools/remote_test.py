"""テストを LAN の別 PC（テスト用の PC）で回す。つながらないときは手元で回す。

    python tools/remote_test.py -- -m pytest dev_safe/Tests/regression/ -q
    python tools/remote_test.py status
    python tools/remote_test.py setup

`--` の後ろはそのまま Python に渡す引数（手元なら `.venv` の python、リモートなら向こうの `.venv` の python）。
リモートは作業ツリーの今の中身（未コミットの変更・追跡していない新しいファイルを含む）を測る。
手元の git の索引・ブランチには触らない（索引の写しでスナップショットのコミットを作り、`refs/remote-test/*` にだけ書く）。

相手の決め方:
- ssh の Host 名 `iroca-remote`（主）と `iroca-remote-2`（溢れ先）。IP・ユーザー名・鍵は `~/.ssh/config` に書く。
  公開リポにテスト用の PC の名前やアドレスを書かないため。並びは `IROCA_REMOTE_HOSTS`（カンマ区切り・好む順）で変え、
  `IROCA_REMOTE_HOST` か `--host` で 1 台に固定する。
- 相手が複数あるとき（2026-12-08〜）: 前の実行の結果に頼らない実行（is_stateless）は、前の相手のスロットが全部
  埋まっている（か予約の列に待ちがある）ときだけ、次の相手の空いたスロットへ回る。どこも空いていなければ、使える最初の
  相手の列に並ぶ。スロット 0 に固定する実行は、使える最初の相手で回る（例: 主に Unity が無ければ EditMode は次の相手）。
  視覚レビューは snapshot と compare を同じ所で回すので、主だけを使う（visual_review.py は make_transport(None)）。
- 既定（auto）は、ssh のポートに 1.5 秒以内につながり、鍵で入れて、相手の準備が済んでいればリモート。
  どれかが欠ければ理由を 1 行出して手元で回す。`--remote` はリモート必須（だめなら失敗）、`--local` は常に手元。

送るもの:
- 本体と dev_safe: スナップショットのコミットを git のバンドルで（前回から増えた分だけ）。
- dev_safe の無視されたデータ（DATA_DIRS。テクスチャ・PSD・SAM の埋め込みなど git に入らない入力）:
  大きさと更新時刻が違うものだけ tar で。
- 環境変数: `IROCA_*`・`VACC_*`（手元の絶対パスを指すものと `IROCA_REMOTE_*` は除く）と `--env K=V`。
- 引数・環境変数の中の手元の `.dll`（試作の --dll など）: 来歴のソースのコミットを送り、相手で作り直したパスに置き換える
  （下の rewrite_dlls）。

Unity のエディタが要る実行（tools/editor_tests.py）は、開発機で回す（2026-12-23〜。remote_editor_allowed）。

- `--code-from <コミット>`（EditMode だけ。相手でエディタを起動できるときだけ）: 製品コード・EditMode のテスト・ハーネスを、そのコミットの中身にして送る。

持ち帰るもの: `--fetch <本体からの相対パス>`（複数可）で、実行後のファイル・フォルダを手元の同じ場所へ上書きする。

リモートの準備は `scripts/remote-test/Enable-RemoteTestHost.ps1`（相手の PC で 1 回、管理者で）と、
こちらの `python tools/remote_test.py setup`（Unity の DLL・SAM のモデルを送って .venv を作る）。
詳しくは docs/testing-architecture.md の「テスト用の別 PC で回す」。
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
import uuid
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]


def main_checkout(repo: Path) -> Path:
    """repo が本体の linked worktree なら本体の作業ツリー、そうでなければ repo 自身。"""
    try:
        r = subprocess.run(["git", "-C", str(repo), "rev-parse", "--path-format=absolute", "--git-common-dir"],
                           capture_output=True)
    except OSError:
        return repo
    common = Path(r.stdout.decode("utf-8", "replace").strip())
    return common.parent if r.returncode == 0 and common.name == ".git" else repo


def find_dev_safe(repo: Path) -> Path:
    """送る dev_safe。repo/dev_safe が独立したリポジトリならそれ、無ければ本体の作業ツリーの dev_safe。

    worktree の dev_safe は、無いか、キャッシュだけのフォルダのことがある。そこへ `git -C` すると親の worktree が
    開き、本体のスナップショットを dev_safe として送っていた。相手の dev_safe が本体の中身で checkout され、
    続く clean が実行キャッシュ（_harness_cache）を消そうとして失敗し、手元で回っていた（2026-12-23）。"""
    own = repo / "dev_safe"
    if (own / ".git").exists():
        return own
    shared = main_checkout(repo) / "dev_safe"
    return shared if (shared / ".git").exists() else own


DEV_SAFE = find_dev_safe(REPO)
AGENT_SRC = Path(__file__).resolve().parent / "remote_test_agent.py"
AGENT_REMOTE = "iroca-remote/agent.py"
DEFAULT_HOSTS = ("iroca-remote", "iroca-remote-2")  # 好む順（主・溢れ先）
DEFAULT_HOST = DEFAULT_HOSTS[0]
# git では届かない（無視されている）が、テストが入力として読むデータの置き場（dev_safe からの相対）
DATA_DIRS = ("texture_sample", "Tests/Baselines")
SYNC_FAILED = 97  # remote_test_agent.py と合わせる（相手で同期に失敗し、何も実行していない）
HEARTBEAT_S = 10  # 実行中に相手へ送る生存の合図の間隔。6 回分途絶えると相手は実行を止める
FETCH_FAILED = 96  # 実行は済んだが、結果のファイルを持ち帰れなかった（実行そのものが失敗していれば、その終了コードを返す）
# 相手の実行を、空き容量の監視つきで包む(dev_safe/Tests/regression/cache_gc.py --run。2026-12-18)。始める前に空きを見て、下限を切っていれば
# 掃除し、それでも足りなければ実行せず(93)、実行中に空きが危ない水準を下回れば止める(94)。相手の agent は変えずに済む(dev_safe は毎回送る)。
# IROCA_REMOTE_GUARD=0 で包まない。終了コードは cache_gc.GUARD_REFUSED・GUARD_KILLED と合わせる
GUARD_REFUSED = 93
GUARD_KILLED = 94
GUARD_RUN = ("dev_safe/Tests/regression/cache_gc.py", "--run", "--")
FETCH_STALL_S = 60.0  # 持ち帰りの転送で、この秒数 1 バイトも届かなければ止めてやり直す
FETCH_TRIES = 3
SNAP_REF = "refs/remote-test/snap"
SENT_REF = "refs/remote-test/sent"
# 試作の DLL（--dll・IROCA_HARNESS_DLL）を相手で作り直すためのコミット（remote_test_agent.py と合わせる）
DLL_REF_PREFIX = "refs/remote-test/dll/"
DLL_TOKEN = "@@IROCA_DLL:{}@@"
_ABS_PATH_RE = re.compile(r"^[A-Za-z]:[\\/]|^\\\\")
_FIXED_ID = {
    "GIT_AUTHOR_NAME": "remote-test", "GIT_AUTHOR_EMAIL": "remote-test@localhost",
    "GIT_COMMITTER_NAME": "remote-test", "GIT_COMMITTER_EMAIL": "remote-test@localhost",
    # 同じ中身なら同じコミットになるよう日時を固定する（変わっていなければ送らずに済む）
    "GIT_AUTHOR_DATE": "2000-01-01T00:00:00Z", "GIT_COMMITTER_DATE": "2000-01-01T00:00:00Z",
}


def log(msg: str) -> None:
    print(f"[remote-test] {msg}", file=sys.stderr, flush=True)


class Unavailable(Exception):
    """リモートを使えない理由（auto なら手元へ切り替える）。"""


# ---- 経路 ----

class Transport:
    """ssh で相手の agent.py を呼ぶ。"""

    def __init__(self, host: str, python: str):
        self.host = host
        self.python = python
        self.ssh = ["ssh", "-o", "BatchMode=yes", "-o", "ConnectTimeout=5",
                    "-o", "ServerAliveInterval=30", "-o", "ServerAliveCountMax=6", host]

    def endpoint(self) -> tuple[str, int]:
        # ssh -G は UTF-8 で出す（日本語のユーザー名を cp932 で読むと落ちる）
        r = subprocess.run(["ssh", "-G", self.host], capture_output=True, encoding="utf-8", errors="replace")
        if r.returncode != 0:
            # 例: ~/.ssh/config に余計なアカウントの権限があると ssh は設定ごと読まない
            lines = (r.stderr or "").strip().splitlines()
            raise Unavailable("ssh の設定を読めない: " + (lines[-1] if lines else f"終了コード {r.returncode}"))
        hostname, port = self.host, 22
        for line in r.stdout.splitlines():
            key, _, value = line.partition(" ")
            if key == "hostname":
                hostname = value.strip()
            elif key == "port":
                port = int(value.strip())
        return hostname, port

    def agent_cmd(self, *args: str) -> list[str]:
        # 引数は英数字と決まった記号だけにする（相手の既定シェルが cmd でも PowerShell でも同じに解釈される）
        for a in args:
            if not re.match(r"^[A-Za-z0-9_./=-]+$", a):
                raise ValueError(f"リモートへ渡せない引数: {a!r}")
        return [*self.ssh, *self.python.split(), AGENT_REMOTE.replace("/", "\\"), *args]

    def run_agent(self, *args: str, stdin=None, capture: bool = True, timeout: float | None = None):
        return subprocess.run(self.agent_cmd(*args), stdin=stdin,
                              capture_output=capture, timeout=timeout)

    def popen_agent(self, *args: str, **kw) -> subprocess.Popen:
        return subprocess.Popen(self.agent_cmd(*args), **kw)

    def gc_report(self) -> str | None:
        """相手の空きと大きい物の内訳(掃除が数えた記録。dev_safe/Tests/regression/cache_gc.py --report)。出せなければ None。
        読むだけで、掃除はしない。相手の dev_safe がまだこの入口を持たないバージョンなら None(次の実行で送られる)。"""
        # -X utf8: 相手の既定の文字コード(Windows は cp932)で出ると、ここで読めない
        cmd = [*self.ssh, *self.python.split(), "-X", "utf8",
               r"iroca-remote\Iroca\dev_safe\Tests\regression\cache_gc.py", "--report"]
        try:
            r = subprocess.run(cmd, capture_output=True, timeout=60)
        except (OSError, subprocess.SubprocessError):
            return None
        out = r.stdout.decode("utf-8", "replace").strip()
        return out if r.returncode == 0 and out else None

    def upload_agent(self) -> None:
        subprocess.run([*self.ssh, "mkdir", "iroca-remote"], capture_output=True)
        # 版の違う作業ツリーから同時に回すと、互いの agent.py を上書きし合う。もう一方が開いている一瞬は書けない
        # (scp: dest open ... Failure)ので、少し待ってやり直す。
        for wait in (1, 2, 4, 0):
            r = subprocess.run(["scp", "-q", "-o", "BatchMode=yes", "-o", "ConnectTimeout=5",
                                str(AGENT_SRC), f"{self.host}:{AGENT_REMOTE}"], capture_output=True)
            if r.returncode == 0:
                return
            time.sleep(wait)
        raise Unavailable("agent.py を送れない: " + r.stderr.decode(errors="replace").strip())


class LoopbackTransport(Transport):
    """検証用: ssh を使わず、手元の別フォルダを「リモート」に見立てる（IROCA_REMOTE_LOOPBACK=<フォルダ>）。"""

    def __init__(self, home: Path):
        super().__init__("loopback", sys.executable)
        self.home = home

    def endpoint(self) -> tuple[str, int]:
        return "", 0

    def agent_cmd(self, *args: str) -> list[str]:
        return [self.python, str(self.home / AGENT_REMOTE), *args]

    def gc_report(self) -> str | None:
        gc = self.home / "Iroca" / "dev_safe" / "Tests" / "regression" / "cache_gc.py"
        if not gc.is_file():
            return None
        r = subprocess.run([self.python, "-X", "utf8", str(gc), "--report"], capture_output=True)
        out = r.stdout.decode("utf-8", "replace").strip()
        return out if r.returncode == 0 and out else None

    def upload_agent(self) -> None:
        dst = self.home / AGENT_REMOTE
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(AGENT_SRC, dst)


def remote_hosts(host: str | None = None) -> list[str]:
    """使う相手の ssh の Host 名を好む順に返す。--host・IROCA_REMOTE_HOST は 1 台に固定する。"""
    one = host or os.environ.get("IROCA_REMOTE_HOST")
    if one:
        return [one]
    hosts = [h.strip() for h in os.environ.get("IROCA_REMOTE_HOSTS", "").split(",") if h.strip()]
    return hosts or list(DEFAULT_HOSTS)


def make_transport(host: str | None) -> Transport:
    loop = os.environ.get("IROCA_REMOTE_LOOPBACK")
    if loop:
        return LoopbackTransport(Path(loop))
    return Transport(remote_hosts(host)[0], os.environ.get("IROCA_REMOTE_PYTHON", "py -3.14"))


def reachable(t: Transport, timeout: float = 1.5) -> bool:
    hostname, port = t.endpoint()
    if not hostname:
        return True
    try:
        with socket.create_connection((hostname, port), timeout=timeout):
            return True
    except OSError:
        return False


def remote_info(t: Transport, manifest: bool = False, slot: int = 0) -> dict:
    args = ["info"] + (["--manifest", *DATA_DIRS] if manifest else []) + (["--slot", str(slot)] if slot else [])
    want = hashlib.sha256(AGENT_SRC.read_bytes()).hexdigest()
    for attempt in (0, 1):
        try:
            r = t.run_agent(*args, timeout=600)
        except subprocess.TimeoutExpired:
            raise Unavailable("相手の応答が 10 分無い")
        info = None
        if r.returncode == 0:
            try:
                info = json.loads(r.stdout.decode("utf-8"))
            except ValueError:
                info = None
        if info is not None and info.get("agent") == want:
            return info
        if attempt == 0:
            err = r.stderr.decode(errors="replace").strip()
            if r.returncode == 255:
                raise Unavailable("ssh で入れない: " + (err.splitlines()[-1] if err else "不明"))
            t.upload_agent()
    raise Unavailable("相手の agent.py が動かない: " + r.stderr.decode(errors="replace").strip()[-400:])


def check_ready(info: dict, need_editor: bool = False, need_desktop: bool = False) -> list[str]:
    missing = []
    if need_editor and not info.get("unity_editor"):
        missing.append("Unity 本体か EditMode のホスト（docs/testing-architecture.md の「EditMode もテスト用 PC で」）")
    if need_desktop and not info.get("desktop_sessions"):
        missing.append("サインインしたままのデスクトップ（画面の要る Unity の台本を動かす所）")
    if not info.get("git"):
        missing.append("git")
    if not info.get("dotnet"):
        missing.append(".NET SDK")
    if not info.get("unity"):
        missing.append("Unity の DLL（setup で送る）")
    if info.get("smart_app_control") == 1:
        missing.append("Smart App Control が有効で、ビルドしたハーネスの DLL を読めない（相手の PC で切る）")
    return missing


# ---- 手元のスナップショット ----

def git(repo: Path, *args: str, env: dict | None = None, check: bool = True) -> str:
    r = subprocess.run(["git", "-C", str(repo), *args], capture_output=True, env=env)
    if check and r.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)}: {r.stderr.decode(errors='replace').strip()}")
    return r.stdout.decode("utf-8", "replace").strip()


def _snap_index_path(repo: Path, head: str) -> Path:
    """前回のスナップショットの索引の置き場（.git の中。追跡されない）。

    HEAD と、無視の規則（.gitignore の中身と .git/info/exclude）ごとに別の名前にして、どちらかが動いたら使わない
    （前回は追跡していた項目が今は無視に当たる、といった食い違いを持ち越さない。索引を作り直すのは 1 回だけ）。"""
    base = Path(git(repo, "rev-parse", "--path-format=absolute", "--git-path", "remote-test-snap-index"))
    h = hashlib.sha1()
    ignores = [p for p in git(repo, "ls-files", "-z", "--", ".gitignore", ":(glob)**/.gitignore").split("\0") if p]
    for rel in sorted(ignores):
        h.update(rel.encode("utf-8") + b"\0")
        try:
            h.update((repo / rel).read_bytes())
        except OSError:
            pass
    exclude = Path(git(repo, "rev-parse", "--path-format=absolute", "--git-path", "info/exclude"))
    try:
        h.update(exclude.read_bytes())
    except OSError:
        pass
    return base.with_name(f"{base.name}-{head[:16]}-{h.hexdigest()[:10]}")


def snapshot(repo: Path, tmpdir: Path) -> str:
    """作業ツリーの今の中身（無視されたファイルを除く）を、HEAD を親にしたコミットにする。

    `git add -A` は、索引に無い（追跡していない）ファイルを毎回読み直してハッシュする。dev_safe には追跡していない
    大きなファイル（試作の tar・記録）が約 1.2GB あり、手元の索引の写しから始めると毎回 12〜14 秒かかっていた
    （2 回目以降の add -A は 0.2 秒）。前回のスナップショットの索引（stat の記録つき）を HEAD ごとに残し、
    次回はそれから `add -A` する。`add -A` が作る木は作業ツリーの中身で決まるので、始めの索引が違っても同じ木になる
    （無視の規則が動いたときだけ食い違うので、その名前を変えて使わない）。"""
    # リポジトリの根でないフォルダに git -C すると親のリポジトリが開き、別のものを気づかないうちに送ってしまう
    if not (repo / ".git").exists():
        raise RuntimeError(f"{repo} は git のリポジトリではない")
    index = Path(git(repo, "rev-parse", "--path-format=absolute", "--git-path", "index"))
    tmp_index = tmpdir / f"index-{repo.name}"
    if index.is_file():
        shutil.copyfile(index, tmp_index)
    env = {**os.environ, "GIT_INDEX_FILE": str(tmp_index), **_FIXED_ID}
    head = git(repo, "rev-parse", "-q", "--verify", "HEAD^{commit}", check=False)
    parent = ["-p", head] if head else []
    # 索引の中身（ステージした分）も送り、相手の索引をこれにそろえる（2026-11-19。visual_review.py compare --index を
    # 相手で回して手元で approve するため）。2 番目の親にして、同じバンドルで届くようにする。
    index_tree = git(repo, "write-tree", env=env) if index.is_file() else None
    index_commit = (git(repo, "commit-tree", index_tree, *parent, "-m", "remote-test index", env=env)
                    if index_tree else None)
    snap_index = _snap_index_path(repo, head) if head else None
    if snap_index is not None and snap_index.is_file():
        try:
            shutil.copyfile(snap_index, tmp_index)
        except OSError:
            if index.is_file():   # 残した索引が読めなければ、従来どおり手元の索引の写しから始める
                shutil.copyfile(index, tmp_index)
    for attempt in range(3):
        # 別のセッションが同じ作業ツリーへ書いている最中のファイル（消えた・短く読めた）で落ちることがある。少し置いてやり直す
        try:
            git(repo, "add", "-A", env=env)
            break
        except RuntimeError:
            if attempt == 2:
                raise
            time.sleep(1.0)
    tree = git(repo, "write-tree", env=env)
    parents = parent + (["-p", index_commit] if index_commit and head else [])
    commit = git(repo, "commit-tree", tree, *parents, "-m", "remote-test snapshot", env=env)
    git(repo, "update-ref", SNAP_REF, commit)
    if snap_index is not None:
        try:    # 次回の元にする（途中で落ちても壊れた索引を残さないよう、書いてから置き換える）
            part = snap_index.with_name(f"{snap_index.name}.{os.getpid()}.part")
            shutil.copyfile(tmp_index, part)
            os.replace(part, snap_index)
            for old in snap_index.parent.glob("remote-test-snap-index-*"):   # 前の HEAD の分は要らない
                if old != snap_index and not old.name.endswith(".part"):
                    old.unlink(missing_ok=True)
        except OSError:
            pass
    return commit


# --code-from で、送る木のうち指定したコミットの中身に差し替えるフォルダ（2026-12-20）。製品コード・EditMode のテスト・
# それと突き合わせるハーネス。道具（tools/・Run-EditorTests.ps1）は今の作業ツリーのまま。
CODE_DIRS = ("Code", "scripts/editor-tests", "scripts/headless-run")


def resolve_code_from(argv: list[str], rev: str) -> str:
    """--code-from の値をコミットの id にする。使えない指定は、予約の列に並ぶ前に断る。"""
    if not needs_editor(argv):
        raise SystemExit("[remote-test] --code-from は tools/editor_tests.py だけで使える"
                         "（ほかのテストは --dll で試作の DLL を渡す）")
    sha = git(REPO, "rev-parse", "-q", "--verify", rev + "^{commit}", check=False)
    if not sha:
        raise SystemExit(f"[remote-test] --code-from {rev}: この名前のコミットが無い")
    for d in CODE_DIRS:
        if git(REPO, "cat-file", "-t", f"{sha}:{d}", check=False) != "tree":
            raise SystemExit(f"[remote-test] --code-from {rev}: {d} が無い")
    return sha


def overlay_code(repo: Path, commit: str, code_from: str, tmpdir: Path) -> str:
    """スナップショット commit の CODE_DIRS を code_from の中身に丸ごと替えたコミット（親は同じ）。作業ツリーと索引は触らない。"""
    env = {**os.environ, "GIT_INDEX_FILE": str(tmpdir / f"index-code-{repo.name}"), **_FIXED_ID}
    git(repo, "read-tree", commit, env=env)
    for d in CODE_DIRS:
        git(repo, "rm", "-r", "-q", "-f", "--cached", "--ignore-unmatch", "--", d, env=env)
        git(repo, "read-tree", f"--prefix={d}/", f"{code_from}:{d}", env=env)
    parents = [a for p in git(repo, "rev-parse", commit + "^@").split() for a in ("-p", p)]
    new = git(repo, "commit-tree", git(repo, "write-tree", env=env), *parents,
              "-m", f"remote-test snapshot code-from {code_from}", env=env)
    git(repo, "update-ref", SNAP_REF, new)
    return new


def _present_commits(repo: Path, shas: list[str]) -> list[str]:
    """shas のうち手元のリポジトリにあるコミット(1 回の cat-file --batch-check で調べる)。"""
    if not shas:
        return []
    r = subprocess.run(["git", "-C", str(repo), "cat-file", "--batch-check"], capture_output=True,
                       input="".join(s + "\n" for s in shas).encode())
    return [ln.split()[0] for ln in r.stdout.decode(errors="replace").splitlines() if ln.endswith(" commit")
            or " commit " in ln]


def sender_id(repo: Path) -> str:
    """送り元の印(このマシンのこのリポジトリ)。相手はこの印ごとに、最後に受け取ったスナップショットを残す。"""
    return hashlib.sha256(f"{socket.gethostname()}|{repo.resolve()}".lower().encode("utf-8")).hexdigest()[:12]


def make_bundle(repo: Path, commit: str, remote_has: str | None, out: Path,
                extra_refs: list[str] | tuple = (), remote_bases: list[str] | tuple = (),
                remote_snaps: list[str] | tuple = ()) -> Path | None:
    if remote_has == commit and not extra_refs:
        return None
    # 相手が持つコミットのうち手元にあるものを除外にする。前回のスナップショット(remote_has)が手元に無い(別の複製・
    # worktree から送った)ときも、その祖先の本物のコミット(remote_bases)で差分だけ送る(2026-11-25。無いと履歴を
    # 丸ごと送っていた)。remote_snaps は、相手が送り元ごとに残したスナップショット(2026-12-24)。間にほかの複製が送って
    # いても、この複製が前に送った写しが入っているので、そこからの差分で済む。
    snaps = list(dict.fromkeys(c for c in (remote_has, *remote_snaps) if c))
    present = _present_commits(repo, [*snaps, *remote_bases])
    excl = ["^" + c for c in present]
    # 前回のスナップショットの木も除外に入れる。スナップショットは今回の祖先ではないので、コミットを ^ で渡しただけでは
    # git が木の中身を「相手にある」と数えず、追跡されていない大きなファイル(dev_safe の _spike など)を毎回送り直して
    # いた(2026-11-25、変更 5 ファイルで 160MB → 木を足して 6KB)。
    excl += ["^" + git(repo, "rev-parse", c + "^{tree}") for c in snaps if c in present]
    try:
        git(repo, "bundle", "create", "-q", str(out), SNAP_REF, *extra_refs, *excl)
    except RuntimeError as e:
        # 足したコミットも相手にもうある（送るものが無い）
        if "empty bundle" in str(e):
            return None
        raise
    return out


# ---- 試作の DLL を相手で作り直す（2026-11-20）----
# 試作は変種のコミットから作った DLL を --dll <パス>（や name=<パス>・IROCA_HARNESS_DLL）で渡す。手元のパスは相手に無いので、
# DLL の来歴（同じフォルダの provenance.json。tools/harness_build.py が書く）から元のソースのコミットを決めて一緒に送り、
# 引数のパスを目印 @@IROCA_DLL:<コミット>@@ に置き換える。相手は harness_build.py --source rev:<コミット> で作り直して
# 目印を自分のパスへ戻す。作業ツリーや索引から作った DLL は、来歴の blob がそろっていれば HEAD の木に重ねたコミットにする。

def _local_dll(s: str) -> Path | None:
    if not s.lower().endswith(".dll"):
        return None
    p = Path(s)
    for c in ([p] if p.is_absolute() else [Path.cwd() / p, REPO / p]):
        if c.is_file():
            return c.resolve()
    return None


def _dll_commit(dll: Path) -> str:
    try:
        prov = json.loads((dll.parent / "provenance.json").read_text(encoding="utf-8"))
    except (OSError, ValueError):
        raise Unavailable(f"{dll} の来歴（provenance.json）が無く、相手で同じ DLL を作れない")
    source = str(prov.get("source") or "")
    if source.startswith("rev:"):
        sha = git(REPO, "rev-parse", "-q", "--verify", source[4:] + "^{commit}", check=False)
        if sha:
            return sha
    sources = prov.get("sources") or {}
    if not sources:
        raise Unavailable(f"{dll} の来歴にソースの一覧が無く、相手で作れない")
    r = subprocess.run(["git", "-C", str(REPO), "cat-file", "--batch-check"],
                       input="\n".join(sources.values()).encode(), capture_output=True)
    if r.returncode != 0 or b"missing" in r.stdout:
        raise Unavailable(f"{dll} のソースの一部が git に無く（作業ツリーから作った DLL）、相手で作れない")
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    try:
        from harness_build import EXPORT_DIRS
    finally:
        sys.path.pop(0)
    with tempfile.TemporaryDirectory(prefix=f"iroca-remote-dll-{os.getpid()}-") as td:
        env = {**os.environ, "GIT_INDEX_FILE": str(Path(td) / "index"), **_FIXED_ID}
        git(REPO, "read-tree", "HEAD", env=env)
        git(REPO, "rm", "-r", "-q", "--cached", "--ignore-unmatch", "--", *EXPORT_DIRS, env=env)
        listing = "".join(f"100644 {blob}\t{rel}\n" for rel, blob in sources.items())
        r = subprocess.run(["git", "-C", str(REPO), "update-index", "--index-info"],
                           input=listing.encode("utf-8"), env=env, capture_output=True)
        if r.returncode != 0:
            raise Unavailable(f"{dll} のソースを木にできない: {r.stderr.decode(errors='replace').strip()}")
        tree = git(REPO, "write-tree", env=env)
        return git(REPO, "commit-tree", tree, "-m", f"remote-test dll {source}", env=env)


def rewrite_dlls(argv: list[str], env: dict[str, str]) -> tuple[list[str], dict[str, str], dict[str, str]]:
    """引数と環境変数の中の手元の DLL のパスを目印に置き換える。戻り値の 3 つ目は {コミット: 手元の DLL の sha256}。"""
    commits: dict[str, str] = {}

    def sub(tok: str) -> str:
        cuts = [0] + ([tok.index("=") + 1] if "=" in tok else [])
        for cut in cuts:
            dll = _local_dll(tok[cut:])
            if dll is not None:
                sha = _dll_commit(dll)
                commits[sha] = hashlib.sha256(dll.read_bytes()).hexdigest()
                return tok[:cut] + DLL_TOKEN.format(sha)
        return tok

    new_argv = [sub(a) for a in argv]
    new_env = {k: sub(v) for k, v in env.items()}
    return new_argv, new_env, commits


def local_data_manifest() -> dict[str, tuple[int, int]]:
    out = subprocess.run(["git", "-C", str(DEV_SAFE), "-c", "core.quotepath=false", "ls-files", "-oi",
                          "--exclude-standard", "-z", "--", *DATA_DIRS], capture_output=True).stdout
    result = {}
    for rel in out.decode("utf-8", "replace").split("\0"):
        if not rel:
            continue
        try:
            st = (DEV_SAFE / rel).stat()
        except OSError:
            continue
        result[rel] = (st.st_size, int(st.st_mtime))
    return result


def forwarded_env(extra: list[str]) -> dict[str, str]:
    env = {}
    for k, v in os.environ.items():
        ku = k.upper()
        if not (ku.startswith("IROCA_") or ku.startswith("VACC_")) or ku.startswith("IROCA_REMOTE"):
            continue
        if _ABS_PATH_RE.match(v) and _local_dll(v) is None:   # DLL は rewrite_dlls が相手で作り直す
            continue
        env[k] = v
    for kv in extra:
        k, sep, v = kv.partition("=")
        if not sep:
            raise SystemExit(f"--env は K=V の形で: {kv}")
        env[k] = v
    return env


def git_config_to_mirror(repo: Path) -> dict[str, str]:
    cfg = {}
    # core.hooksPath はテスト（test_hooks_configured）が見る。相手でコミットはしないのでフックは動かない
    for key in ("core.autocrlf", "core.eol", "core.symlinks", "core.hooksPath"):
        v = git(repo, "config", "--get", key, check=False)
        if v:
            cfg[key] = v
    return cfg


# ---- 送る ----

def _upload(t: Transport, run_id: str, name: str, src: Path | bytes) -> None:
    if isinstance(src, bytes):
        p = t.popen_agent("recv", run_id, name, stdin=subprocess.PIPE, stderr=subprocess.PIPE)
        _, err = p.communicate(src)
    else:
        with open(src, "rb") as f:
            p = t.popen_agent("recv", run_id, name, stdin=f, stderr=subprocess.PIPE)
            _, err = p.communicate()
    if p.returncode != 0:
        raise RuntimeError(f"{name} を送れない: {err.decode(errors='replace').strip()}")


def _upload_tar(t: Transport, run_id: str, name: str, root: Path, rels: list[str]) -> None:
    p = t.popen_agent("recv", run_id, name, stdin=subprocess.PIPE, stderr=subprocess.PIPE)
    sent = 0
    next_note = 1 << 30
    started = time.monotonic()
    try:
        with tarfile.open(fileobj=p.stdin, mode="w|") as tf:
            for rel in rels:
                path = root / rel
                tf.add(path, arcname=rel, recursive=False)
                sent += path.stat().st_size
                if sent >= next_note:
                    rate = sent / max(time.monotonic() - started, 1e-3) / 1e6
                    log(f"  データ {sent / 1e9:.1f} GB 送信（{rate:.0f} MB/s）")
                    next_note += 1 << 30
        p.stdin.close()
    except BrokenPipeError:
        pass
    err = p.stderr.read()
    p.wait()
    if p.returncode != 0:
        raise RuntimeError(f"{name} を送れない: {err.decode(errors='replace').strip()}")


def _upload_dir_tar(t: Transport, which: str, src: Path) -> None:
    p = t.popen_agent("extract-to", which, stdin=subprocess.PIPE, stderr=subprocess.PIPE)
    with tarfile.open(fileobj=p.stdin, mode="w|") as tf:
        for f in sorted(src.rglob("*")):
            if f.is_file():
                tf.add(f, arcname=f.relative_to(src.parent if which == "unity" else src).as_posix())
    p.stdin.close()
    err = p.stderr.read()
    p.wait()
    sys.stderr.write(err.decode("utf-8", "replace"))
    if p.returncode != 0:
        raise RuntimeError(f"{which} を送れない")


def _label(argv: list[str]) -> str:
    """status に出す実行のラベル（引数を短く）。"""
    s = " ".join(Path(a).name if i == 0 and not a.startswith("-") else a for i, a in enumerate(argv))
    return s if len(s) <= 120 else s[:117] + "..."


def run_remote(t: Transport, argv: list[str], fetch: list[str], env_extra: list[str], info: dict,
               code_from: str | None = None) -> int:
    """相手の予約の列に並び、割り当てられたスロットに合わせて送ってから実行する（2026-11-22〜）。

    使ってよいスロットは info["candidates"]（resolve が決める。好む順）。並んでいる間も、送る間も、実行中も
    HEARTBEAT_S 秒ごとに 1 行送る。こちらが落ちる・止められると途絶え、相手は予約を取り消すか実行を止める。"""
    run_id = time.strftime("%Y%m%d-%H%M%S-") + uuid.uuid4().hex[:6]
    tmpdir = Path(tempfile.mkdtemp(prefix=f"iroca-remote-test-{os.getpid()}-"))
    p = None
    try:
        slots = info.get("candidates") or [info.get("slot") or 0]
        ticket = {"slots": slots, "label": _label(argv), "heartbeat_s": HEARTBEAT_S}
        p = t.popen_agent("queue", run_id, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        try:
            p.stdin.write(json.dumps(ticket, ensure_ascii=False).encode("utf-8") + b"\n")
            p.stdin.flush()
        except OSError as e:
            raise Unavailable(f"予約を送れない: {e}") from e

        def _beat() -> None:
            while p.poll() is None:
                try:
                    p.stdin.write(b".\n")
                    p.stdin.flush()
                except OSError:
                    return
                time.sleep(HEARTBEAT_S)

        threading.Thread(target=_beat, daemon=True).start()
        busy = {int(s["slot"]) for s in info.get("slots") or [] if s.get("busy")}
        if all(n in busy for n in slots):
            log(f"使えるスロット {'・'.join(map(str, slots))} が使用中なので、予約の列に並びます（空いた所から順に回ります）")
        slot = None
        try:
            for raw in iter(p.stdout.readline, b""):
                m = re.match(rb"@@IROCA_SLOT (\d+)@@", raw.strip())
                if m:
                    slot = int(m.group(1))
                    break
                sys.stdout.buffer.write(raw)
                sys.stdout.buffer.flush()
        except KeyboardInterrupt:
            p.terminate()
            raise
        if slot is None:
            rc = p.wait()
            raise Unavailable(f"相手で予約できなかった（終了コード {rc}）")
        try:
            info = remote_info(t, manifest=True, slot=slot)
            info["slot"] = slot
            _prepare(t, run_id, argv, fetch, env_extra, info, tmpdir, code_from)
        except (RuntimeError, OSError, subprocess.SubprocessError, Unavailable) as e:
            # まだ何も実行していないので、auto なら手元でやり直してよい（相手は合図が途絶えてスロットを返す）
            p.terminate()
            raise Unavailable(f"送る途中で失敗: {e}") from e
        # 出力に出る相手の本体の絶対パスは、手元の本体のパスに読み替えて出す（2026-11-19。visual_review.py compare が
        # 出す「確認するパネル」の一覧を、持ち帰った手元のファイルとしてそのまま Read できるように）
        remote_main = info.get("main")
        rewrite = [(remote_main, str(REPO)), (remote_main.replace("\\", "/"), REPO.as_posix())] if remote_main else []

        def _pump() -> None:
            out = sys.stdout.buffer
            for raw in iter(p.stdout.readline, b""):
                line = raw.decode("utf-8", errors="replace")
                for a, b in rewrite:
                    line = line.replace(a, b)
                out.write(line.encode("utf-8"))
                out.flush()

        pump = threading.Thread(target=_pump, daemon=True)
        pump.start()
        try:
            rc = p.wait()
            pump.join(timeout=30)
        except KeyboardInterrupt:
            p.terminate()
            raise
        if rc == SYNC_FAILED:
            raise Unavailable("相手で作業ツリーをそろえられなかった（テストは走っていない）")
        if rc == GUARD_REFUSED:
            log("相手のドライブの空きが足りず、実行を始めませんでした(上の内訳を見て、大きい物を片付けてから回し直す)")
        elif rc == GUARD_KILLED:
            log("相手のドライブの空きが危ない線を切ったので、実行を止めました(結果は信用せず、空きを作って回し直す)")
        if rc == 255 and not isinstance(t, LoopbackTransport):
            log("ssh の接続が切れた可能性があります（終了コード 255）。結果は信用せず回し直してください")
        if fetch:
            # いったん一時フォルダへ展開し、持ち帰ったパスごとに手元を丸ごと入れ替える(前の実行の残りが混ざらないように。
            # 2026-11-11 に、ワーカー数が違う実行のプロファイルへ前の実行の gw3 が残って混ざった)
            got = tmpdir / "fetched"
            n = _fetch_tar(t, run_id, tmpdir / "fetch.tar", got)
            if n < 0:
                log("持ち帰りに失敗しました。結果のファイルは手元へ写していません（前の実行の物が残っています）")
                return rc if rc != 0 else FETCH_FAILED
            for rel in fetch:
                src = got / rel
                dst = REPO / rel
                if not src.exists():
                    continue
                if dst.is_dir():
                    shutil.rmtree(dst)
                elif dst.exists():
                    dst.unlink()
                dst.parent.mkdir(parents=True, exist_ok=True)
                shutil.move(str(src), str(dst))
            log(f"持ち帰り {n} 個")
        return rc
    finally:
        if p is not None and p.poll() is None:
            p.terminate()
        try:
            t.run_agent("cleanup", run_id, timeout=120)
        except Exception:
            pass
        shutil.rmtree(tmpdir, ignore_errors=True)


def _fetch_tar(t: Transport, run_id: str, tar_path: Path, dest: Path, stall_s: float = FETCH_STALL_S,
               tries: int = FETCH_TRIES) -> int:
    """相手の fetch.tar を手元の一時ファイルへ写してから dest へ展開し、展開した数を返す（持ち帰れなかったら -1）。

    写している間、stall_s 秒 1 バイトも届かなければ、その転送を止めてやり直す（tries 回まで。相手の fetch.tar は
    cleanup まで残る）。2026-12-01 に、ssh の転送が途中（434KB）で止まったまま 7 時間半待ち続けた（接続は生きていて
    ssh は終わらず、待ちに上限が無かった）。パイプから直に展開すると、途中で切れた物を手元へ写してしまうので、
    全部届いて最後まで読めることを確かめてから展開する。
    """
    for attempt in range(1, tries + 1):
        pf = t.popen_agent("cat", run_id, "fetch.tar", stdout=subprocess.PIPE)
        last = [time.monotonic()]
        done = threading.Event()
        errors: list[BaseException] = []

        def _copy(pf=pf, last=last, done=done, errors=errors) -> None:
            try:
                with open(tar_path, "wb") as f:
                    while True:
                        chunk = pf.stdout.read1(1 << 16)   # 届いた分だけ返る（1 バイトも無ければ待つ）
                        if not chunk:
                            break
                        f.write(chunk)
                        last[0] = time.monotonic()
            except BaseException as e:   # noqa: BLE001 — スレッドの中の失敗は呼び出し側へ渡す
                errors.append(e)
            finally:
                done.set()

        threading.Thread(target=_copy, daemon=True).start()
        stalled = False
        while not done.wait(1.0):
            if time.monotonic() - last[0] > stall_s:
                stalled = True
                pf.kill()
                break
        done.wait(10)
        try:
            code = pf.wait(timeout=30)
        except subprocess.TimeoutExpired:
            pf.kill()
            code = None
        if not stalled and not errors and code == 3:
            return 0   # 相手に fetch.tar が無い（持ち帰る物が無かった）
        if not stalled and not errors and code == 0:
            try:
                n = 0
                with tarfile.open(tar_path, mode="r") as tf:
                    for member in tf:
                        tf.extract(member, dest, filter="data")
                        n += 1
                return n
            except (tarfile.TarError, OSError, EOFError) as e:
                errors.append(e)
                shutil.rmtree(dest, ignore_errors=True)
        why = f"{stall_s:.0f} 秒データが届かない" if stalled else (
            f"{type(errors[0]).__name__}: {errors[0]}" if errors else f"終了コード {code}")
        log(f"持ち帰りの転送をやり直します（{attempt}/{tries} 回目が失敗: {why}）")
    return -1


def guard_wrap(argv: list[str]) -> list[str]:
    """相手で実行する引数を、空き容量の監視(cache_gc.py --run)で包む。手元にその入口が無ければ・止められていれば包まない。"""
    if os.environ.get("IROCA_REMOTE_GUARD", "1") == "0" or not (DEV_SAFE.parent / GUARD_RUN[0]).is_file():
        return argv
    return [*GUARD_RUN, *argv]


def _prepare(t: Transport, run_id: str, argv: list[str], fetch: list[str], env_extra: list[str],
             info: dict, tmpdir: Path, code_from: str | None = None) -> None:
    t0 = time.monotonic()
    argv, env, dlls = rewrite_dlls(argv, forwarded_env(env_extra))
    argv = guard_wrap(argv)
    for ref in git(REPO, "for-each-ref", "--format=%(refname)", DLL_REF_PREFIX).splitlines():
        git(REPO, "update-ref", "-d", ref)
    dll_refs = []
    for sha in dlls:
        git(REPO, "update-ref", DLL_REF_PREFIX + sha, sha)
        dll_refs.append(DLL_REF_PREFIX + sha)
    if dlls:
        log(f"試作の DLL {len(dlls)} 個は、元のソースのコミットを送って相手で作り直します")
    if DEV_SAFE != REPO / "dev_safe":
        log(f"この作業ツリーに dev_safe が無いので、本体の {DEV_SAFE} を送ります")
    repos = {}
    for key, repo in (("main", REPO), ("dev_safe", DEV_SAFE)):
        commit = snapshot(repo, tmpdir)
        if key == "main" and code_from:
            commit = overlay_code(repo, commit, code_from, tmpdir)
            log(f"{'・'.join(CODE_DIRS)} は {code_from[:12]} の中身で送ります（次の実行の同期で戻る）")
        bundle = make_bundle(repo, commit, info["repos"].get(key), tmpdir / f"{key}.bundle",
                             dll_refs if key == "main" else (), (info.get("bases") or {}).get(key) or (),
                             (info.get("snaps") or {}).get(key) or ())
        if bundle is not None:
            size = bundle.stat().st_size
            log(f"{key}: {commit[:10]} を送ります（{size / 1e6:.1f} MB）")
            _upload(t, run_id, bundle.name, bundle)
            bundle.unlink()
        repos[key] = {"commit": commit, "bundle": bundle.name if bundle else None, "sender": sender_id(repo)}

    live = _upload_live(t, run_id, tmpdir)
    local = local_data_manifest()
    remote = {k: tuple(v) for k, v in info.get("manifest", {}).items()}
    send = sorted(rel for rel, sig in local.items() if remote.get(rel) != sig)
    # worktree の中の dev_safe の複製は、git に無いデータを一部しか持たないことがある。それを基準に消すと相手の
    # データ（十数 GB）が消えて次の実行で送り直すので、消すのは本体の作業ツリーの dev_safe から送るときだけ
    own_copy = DEV_SAFE != main_checkout(REPO) / "dev_safe"
    delete = [] if own_copy else sorted(rel for rel in remote if rel not in local)
    if send:
        total = sum(local[r][0] for r in send)
        log(f"データ {len(send)} 個（{total / 1e9:.2f} GB）を送ります")
        _upload_tar(t, run_id, "data.tar", DEV_SAFE, send)
    request = {
        "repos": repos,
        "data_tar": "data.tar" if send else None,
        "data_delete": delete,
        "live": live,
        "env": env,
        "argv": argv,
        "dlls": dlls,
        "fetch": fetch,
        "git_config": {"main": git_config_to_mirror(REPO), "dev_safe": git_config_to_mirror(DEV_SAFE)},
        "heartbeat_s": HEARTBEAT_S,
    }
    _upload(t, run_id, "request.json", json.dumps(request, ensure_ascii=False).encode("utf-8"))
    log(f"準備 {time.monotonic() - t0:.1f} 秒。{info.get('computer') or 'リモート'} で実行します")
    # 成功したら「相手に届いた」目印を進める（次回はここからの差分だけ送る）
    for key, repo in (("main", REPO), ("dev_safe", DEV_SAFE)):
        git(repo, "update-ref", SENT_REF, repos[key]["commit"])


def _cache_deps():
    """dev_safe のキャッシュの依存の記録(dev_safe/Tests/regression/cache_deps.py)。無ければ None。"""
    tests = DEV_SAFE / "Tests"
    if not (tests / "regression" / "cache_deps.py").is_file():
        return None
    sys.path.insert(0, str(tests))
    try:
        from regression import cache_deps
    except Exception:
        return None
    finally:
        sys.path.remove(str(tests))
    return cache_deps


LIVE_NAME = "live.json.gz"


def _upload_live(t: Transport, run_id: str, tmpdir: Path) -> str | None:
    """手元の今の状態(作業ツリー・index・ブランチとタグ・最近のコミットに現れる blob の id。cache_deps.compute_live)を
    相手へ送る(2026-12-05)。相手のキャッシュの掃除は、これに無い入力から作ったエントリを消す。相手の作業ツリーには
    手元のブランチや未コミットの変更が無いので、相手だけでは「今も使いうるか」を決められない。
    refs/remote-test/* は入れない(試したスナップショット全部が有効になるため)。数えられなければ送らない
    (相手は git の記録での判定をせず、消さない)。"""
    try:
        cd = _cache_deps()
        if cd is None:
            return None
        t0 = time.monotonic()
        gc = sys.modules.get("regression.cache_gc")     # 手元の掃除(sweep_local_caches)が数えたばかりなら使い回す
        live = gc.live_state()[0] if gc is not None and gc.DEV_SAFE == DEV_SAFE else None
        if live is None:
            live = cd.compute_live(cd.local_repos(DEV_SAFE), DEV_SAFE / "_harness_cache" / cd.DEPS_DIR / "live")
        path = tmpdir / LIVE_NAME
        cd.save_live(live, path)
        _upload(t, run_id, LIVE_NAME, path)
        n = sum(len(v) for v in live.values())
        if time.monotonic() - t0 > 5:
            log(f"今の状態の一覧({n} 件)を作るのに {time.monotonic() - t0:.1f} 秒かかりました")
        return LIVE_NAME
    except Exception as e:      # 送れなくてもテストは回す(そのとき相手はキャッシュの無効な分を消さない)
        log(f"今の状態の一覧を送れませんでした(相手のキャッシュの無効な分は消えません): {e!r}")
        return None


def run_local(argv: list[str]) -> int:
    py = REPO / ".venv" / "Scripts" / "python.exe"
    exe = str(py) if py.is_file() else sys.executable
    return subprocess.run([exe, *argv], cwd=str(REPO)).returncode


def needs_editor(argv: list[str]) -> bool:
    """Unity 本体が要る実行か（EditMode テストの入口 tools/editor_tests.py）。"""
    return bool(argv) and Path(argv[0]).name == "editor_tests.py"


def remote_editor_allowed() -> bool:
    """相手の PC で Unity のエディタを起動してよいか。Unity の規約では同時にエディタを使えるのは 1 台なので、
    既定は起動せず開発機で回す（2026-12-23・ユーザー判断）。相手の分のライセンスがあるときだけ
    IROCA_REMOTE_EDITOR=1 を立てる。"""
    return os.environ.get("IROCA_REMOTE_EDITOR") == "1"


def needs_desktop(argv: list[str]) -> bool:
    """サインインしたデスクトップが要る実行か（画面ありの Unity を起動するシナリオ。editor_tests.GUI_SWITCHES と同じ）。"""
    return needs_editor(argv) and any(a.lower() in ("-undoreload", "-sdkbuild", "-sdkupload") for a in argv[1:])


# ---- スロット（同居。2026-11-20〜）----
# 相手の作業ツリーは 1 つだと実行が 1 本ずつになる。相手にスロット（作業ツリーと排他の組）を持たせ、別のスロットなら
# 同時に回せる。スロット 0 は従来の置き場。1〜 は 0 の写しで、実行キャッシュ（_harness_cache）だけ 0 と共有する。
# 作業ツリーの中に前の実行の結果を残して次の実行が読む道具（visual_review の snapshot→compare・holdout_eval の記録・
# EditMode のホスト）はスロット 0 に固定する。そうでない実行（pytest・abcheck・結果を --fetch で持ち帰る計測）は、
# どのスロットでもよい（1〜 を先に好む）。どれを使うかは相手の予約の列が決める（2026-11-22〜。来た順に、空いた
# スロットを配る。前の実行が使えるスロットが空いていなければ、後ろの実行が使える別のスロットへ先に回る）。
DEFAULT_SLOTS = 2
_STATELESS_SCRIPTS = ("abcheck.py", "generalization_report.py", "highlight_recall.py", "color_report.py", "click_bridge.py",
                      "tolerance_sweep_report.py")
_STATELESS_PREFIXES = ("probe_", "measure_", "sweep_")


def slot_count() -> int:
    try:
        return max(1, int(os.environ.get("IROCA_REMOTE_SLOTS", DEFAULT_SLOTS)))
    except ValueError:
        return DEFAULT_SLOTS


def is_stateless(argv: list[str]) -> bool:
    """作業ツリーの中の前の実行の結果に頼らない実行か（空いている別スロットへ回してよい実行）。"""
    if not argv:
        return False
    if argv[0] == "-m":
        return len(argv) > 1 and argv[1] == "pytest"
    name = Path(argv[0]).name
    return name in _STATELESS_SCRIPTS or name.startswith(_STATELESS_PREFIXES)


def candidate_slots(info: dict, argv: list[str] | None, requested: int | None, need_editor: bool) -> list[int]:
    """使ってよいスロットを好む順に返す（どれを使うかは相手の予約の列が、空いた順に決める。2026-11-22〜）。

    指定があればそれだけ。スロット 0 に固定する実行は 0 だけ。別スロットへ回してよい実行は 1〜 を先に、0 を最後に
    （0 でしか回せない視覚レビュー・EditMode のために 0 を空けておく）。まだ作っていないスロットは、ほかが全部
    使用中のときだけ作って入れる（作るのに数分かかるので、空いていればそちらで回る方が早い）。"""
    if requested is not None:
        return [requested]
    if need_editor or argv is None or not is_stateless(argv):
        return [0]
    slots = {int(s["slot"]): s for s in info.get("slots") or []}
    others = [n for n in range(1, slot_count()) if n in slots]
    ready = [n for n in others if slots[n].get("ready")]
    cands = ready + [0]
    if all(slots.get(n, {}).get("busy") for n in cands):
        cands = [n for n in others if not slots[n].get("ready")][:1] + cands
    return cands


def resolve(t: Transport, mode: str, manifest: bool, need_editor: bool = False,
            need_desktop: bool = False, argv: list[str] | None = None, slot: int | None = None) -> dict | None:
    """使えるならリモートの情報を返す。auto で使えなければ None（理由は log に出す）。

    返す info の "candidates" が使ってよいスロット（好む順）。実際のスロットは run_remote が予約して決まる。
    argv を渡さない呼び手（visual_review など）は常にスロット 0。manifest は互換のために受けるだけ（データの一覧は
    スロットが決まってから、そのスロットの分を取る）。"""
    if mode == "local":
        return None
    try:
        info = probe(t, need_editor, need_desktop)
        return prepare_slots(t, info, argv, slot, need_editor)
    except Unavailable as e:
        if mode == "remote":
            raise SystemExit(f"[remote-test] リモートを使えない: {e}")
        log(f"{e} → 手元で実行します")
        return None


def probe(t: Transport, need_editor: bool = False, need_desktop: bool = False) -> dict:
    """つながって準備が済んでいれば相手の情報を返す。だめなら Unavailable。"""
    if not reachable(t):
        raise Unavailable(f"{t.host} につながらない")
    info = remote_info(t)
    missing = check_ready(info, need_editor, need_desktop)
    if missing:
        raise Unavailable(f"{t.host} の準備が足りない: " + "・".join(missing))
    return info


def has_free_slot(info: dict, cands: list[int]) -> bool:
    """候補のスロットのどれかがすぐ使えるか（予約の列に待ちがあれば空きとみなさない）。"""
    if info.get("queue"):
        return False
    slots = {int(s["slot"]): s for s in info.get("slots") or []}
    return any(n in slots and not (slots[n].get("ready") and slots[n].get("busy")) for n in cands)


def pick_remote(mode: str, host: str | None, need_editor: bool, need_desktop: bool,
                argv: list[str], slot: int | None) -> tuple[Transport | None, dict | None]:
    """相手を選ぶ（2026-12-08〜。モジュールの説明の「相手が複数あるとき」）。使えなければ (None, None)。"""
    hosts = remote_hosts(host)
    if len(hosts) == 1 or os.environ.get("IROCA_REMOTE_LOOPBACK"):
        t = make_transport(hosts[0])
        return t, resolve(t, mode, True, need_editor, need_desktop, argv, slot)
    if mode == "local":
        return None, None
    overflow = slot is None and not need_editor and is_stateless(argv)
    usable: list[tuple[Transport, dict]] = []
    reasons: list[str] = []
    chosen = None
    for h in hosts:
        t = make_transport(h)
        try:
            info = probe(t, need_editor, need_desktop)
        except Unavailable as e:
            reasons.append(str(e))
            continue
        usable.append((t, info))
        if not overflow or has_free_slot(info, candidate_slots(info, argv, slot, need_editor)):
            chosen = (t, info)
            break
    if chosen is None and usable:
        chosen = usable[0]     # どこも埋まっている: 使える最初の相手の列に並ぶ
    if chosen is None:
        msg = "使える相手が無い（" + "／".join(reasons) + "）"
        if mode == "remote":
            raise SystemExit(f"[remote-test] リモートを使えない: {msg}")
        log(f"{msg} → 手元で実行します")
        return None, None
    t, info = chosen
    if t.host != hosts[0]:
        why = "のスロットが埋まっている" if usable and usable[0][0] is not t else "を使えない"
        log(f"{hosts[0]} {why}ので {t.host} で回します")
    try:
        return t, prepare_slots(t, info, argv, slot, need_editor)
    except Unavailable as e:
        if mode == "remote":
            raise SystemExit(f"[remote-test] リモートを使えない: {e}")
        log(f"{e} → 手元で実行します")
        return None, None


def prepare_slots(t: Transport, info: dict, argv: list[str] | None, slot: int | None,
                  need_editor: bool) -> dict:
    """使ってよいスロットを info["candidates"] に入れ、まだ無いスロットは作る。"""
    cands = candidate_slots(info, argv, slot, need_editor)
    slots = info.get("slots") or []
    for n in cands:
        if n >= len(slots):
            raise Unavailable(f"相手にスロット {n} は無い")
        if n > 0 and not slots[n].get("ready"):
            log(f"スロット {n} を作ります（スロット 0 の写し。データを相手の中で写すので数分かかる）")
            r = t.run_agent("slot-init", "--slot", str(n), *DATA_DIRS, capture=False)
            if r.returncode != 0:
                raise Unavailable(f"スロット {n} を作れなかった")
    info["candidates"] = cands
    return info


def sweep_local_caches() -> None:
    """手元のキャッシュを、pytest の開始時と同じ規則で掃除する(dev_safe の cache_gc.maybe_sweep。2026-11-14)。

    pytest の開始時の掃除は、回す機械(相手)の dev_safe しか見ない。テストを相手で回すようになってから手元では
    pytest が始まらず、手元で使った DLL(visual_review・golden など)の分も、日数の切れた作業ファイルも残っていた。
    作ったときの入力がもう使われないキャッシュは毎回、作業ファイルは 6 時間に 1 回(空きが下限を切っていれば毎回)消す。
    有効なキャッシュは空きが足りないときだけ消す(2026-12-05)。ふだんは 1〜2 秒で終わる。失敗してもテストは止めない。"""
    if os.environ.get("IROCA_CACHE_GC", "1") == "0":
        return
    tests = REPO / "dev_safe" / "Tests"
    if not (tests / "regression" / "cache_gc.py").is_file():
        return
    try:
        sys.path.insert(0, str(tests))
        try:
            from regression import cache_gc
        finally:
            sys.path.remove(str(tests))
        note = cache_gc.maybe_sweep()
    except Exception as e:      # 掃除の失敗でテストを止めない
        log(f"手元のキャッシュの掃除に失敗しました: {e!r}")
        return
    for line in (note or "").splitlines():
        log("手元: " + line.removeprefix("[iroca] "))


def cmd_run(ns) -> int:
    argv = ns.argv[1:] if ns.argv and ns.argv[0] == "--" else ns.argv
    if not argv:
        raise SystemExit("`--` の後ろに Python へ渡す引数を書く（例: -- -m pytest scripts/source_checks -q）")
    mode = "local" if ns.local else ("remote" if ns.remote else "auto")
    if needs_editor(argv) and not remote_editor_allowed():
        if ns.remote or ns.code_from:
            raise SystemExit("[remote-test] Unity のエディタは開発機だけで起動する（Unity の規約: 同時に使えるのは 1 台）。"
                             "--remote・--code-from は使えない。試作の版は、手元の別の作業ツリーとホストで回す")
        log("Unity のエディタが要るので開発機で実行します（Unity の規約: 同時に使えるのは 1 台）")
        os.environ.update(kv.split("=", 1) for kv in ns.env)
        return run_local(argv)
    code_from = None
    if ns.code_from:
        if ns.local:
            raise SystemExit("[remote-test] --code-from は手元では使えない（手元のホストは作業ツリーを見る）")
        code_from = resolve_code_from(argv, ns.code_from)
        mode = "remote"     # 手元へ回ると、気づかないうちに作業ツリーのコードを測ってしまう
    t, info = pick_remote(mode, ns.host, needs_editor(argv), needs_desktop(argv), argv, ns.slot)
    if info is None:
        return run_local(argv)
    sweep_local_caches()
    try:
        return run_remote(t, argv, ns.fetch, ns.env, info, code_from)
    except Unavailable as e:
        if mode == "remote":
            raise SystemExit(f"[remote-test] リモートを使えない: {e}")
        log(f"{e} → 手元で実行します")
        return run_local(argv)


def cmd_status(ns) -> int:
    hosts = remote_hosts(ns.host)
    if len(hosts) == 1 or os.environ.get("IROCA_REMOTE_LOOPBACK"):
        return _status_one(make_transport(hosts[0]), ns.json)
    rcs = []
    for i, h in enumerate(hosts):
        if i:
            print()
        print(f"==== {'主' if i == 0 else '溢れ先'}: {h} ====")
        rcs.append(_status_one(make_transport(h), ns.json))
    return 0 if 0 in rcs else 1


def _status_one(t: Transport, as_json: bool) -> int:
    try:
        hostname, port = t.endpoint()
        print(f"相手: {t.host}（{hostname}:{port}）")
        if not reachable(t):
            print("つながらない（テストは手元で回る）")
            return 1
        info = remote_info(t)
    except Unavailable as e:
        print(f"使えない: {e}")
        return 1
    if not as_json:
        info_brief = {k: v for k, v in info.items() if k not in ("slots", "queue")}
        print(json.dumps(info_brief, ensure_ascii=False, indent=2))
        n = slot_count()
        for s in (info.get("slots") or [])[:n]:
            run = s.get("running")
            if not s.get("ready"):
                state = "未作成"
            elif s.get("busy"):
                state = (f"実行中 {run['label']}（{run['running_s'] // 60} 分）" if run else "実行中（従来の入口）")
            else:
                state = "空き"
            print(f"スロット {s['slot']}: {state}")
        queue = info.get("queue") or []
        print(f"予約の列: {len(queue)} 件" if queue else "予約の列: なし")
        for i, q in enumerate(queue, 1):
            print(f"  {i}. {q['label']}（スロット {'・'.join(map(str, q['slots']))}・{q['waited_s'] // 60} 分待ち）")
    else:
        print(json.dumps(info, ensure_ascii=False, indent=2))
    report = t.gc_report()
    print("空きと内訳: " + (report.replace("\n", "\n  ") if report else "(相手の掃除がまだ内訳の控えを出せない。次に実行を送ると使えるようになる)"))
    missing = check_ready(info)
    print("準備: " + ("済み" if not missing else "足りない " + "・".join(missing)))
    return 0 if not missing else 1


def cmd_setup(ns) -> int:
    t = make_transport(ns.host)
    if not reachable(t):
        raise SystemExit(f"{t.host} につながらない")
    info = remote_info(t)
    if not info.get("git") or not info.get("dotnet"):
        raise SystemExit("相手に Git と .NET SDK 8 が要る（Enable-RemoteTestHost.ps1 を相手の PC で管理者で実行）")
    managed = os.environ.get("UnityManaged") or os.environ.get("UNITY_EDITOR_PATH")
    if not managed or not (Path(managed) / "UnityEngine" / "UnityEngine.CoreModule.dll").is_file():
        raise SystemExit("手元の Unity の DLL が見つからない（UnityManaged を設定する）")
    log("Unity の DLL を送ります")
    _upload_dir_tar(t, "unity", Path(managed) / "UnityEngine")
    models = Path(os.environ.get("LOCALAPPDATA", "")) / "Iroca" / "Models"
    if models.is_dir() and any(models.glob("*.onnx")):
        log("SAM のモデルを送ります")
        _upload_dir_tar(t, "models", models)
    else:
        log("手元に SAM のモデルが無いので送らない（AI 提案のテストは skip になる）")
    info = remote_info(t, manifest=True)
    log("本体・dev_safe・データを送って .venv を作ります（初回はデータが十数 GB あるので時間がかかる）")
    return run_remote(t, ["-m", "pytest", "--version"], [], [], info)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd")
    sp_status = sub.add_parser("status", help="相手につながるか・準備が済んでいるか・スロットと予約の列を見る")
    sp_status.add_argument("--json", action="store_true", help="相手の状態を JSON のまま全部出す")
    sp_setup = sub.add_parser("setup", help="相手へ Unity の DLL・モデル・リポジトリ・データを送って .venv を作る")
    rp = sub.add_parser("run", help="（既定）Python を相手か手元で動かす。`--` の後ろが Python の引数")
    for p in (sp_status, sp_setup, rp):
        p.add_argument("--host", help=f"ssh の Host 名で 1 台に固定する（既定は {'→'.join(DEFAULT_HOSTS)} の順・"
                                      "IROCA_REMOTE_HOSTS。setup の既定は先頭）")
    g = rp.add_mutually_exclusive_group()
    g.add_argument("--remote", action="store_true", help="リモート必須（使えなければ失敗）")
    g.add_argument("--local", action="store_true", help="常に手元で回す")
    rp.add_argument("--fetch", action="append", default=[], metavar="PATH",
                    help="実行後に持ち帰る、本体からの相対パス（複数可）")
    rp.add_argument("--slot", type=int, default=None, metavar="N",
                    help="相手のスロットを指定する（既定: 0 が使用中で、前の実行の結果に頼らない実行なら空いている次のスロット）")
    rp.add_argument("--env", action="append", default=[], metavar="K=V", help="相手に渡す環境変数を足す")
    rp.add_argument("--code-from", default=None, metavar="REV",
                    help="EditMode を試作の版で回す: Code・EditMode のテスト・ハーネスだけをこのコミットの中身にして送る"
                         "（ref の無いコミットの id でよい。リモート必須）")
    rp.add_argument("argv", nargs=argparse.REMAINDER)
    args = sys.argv[1:]
    if not args or args[0] not in ("status", "setup", "run", "-h", "--help"):
        args = ["run", *args]
    ns = ap.parse_args(args)
    if ns.cmd == "status":
        return cmd_status(ns)
    if ns.cmd == "setup":
        return cmd_setup(ns)
    return cmd_run(ns)


if __name__ == "__main__":
    sys.exit(main())
