"""tools/remote_test.py の --code-from（EditMode を試作のバージョンで回す）が、送る木の決まった置き場だけを替えるか（2026-12-20〜）。"""
from __future__ import annotations

import io
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import remote_test as rt  # noqa: E402

EDITOR = ["tools/editor_tests.py"]


def _write(repo: Path, files: dict[str, str]) -> None:
    for rel, text in files.items():
        p = repo / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8")


@pytest.fixture
def repo(tmp_path, monkeypatch):
    for k, v in rt._FIXED_ID.items():
        monkeypatch.setenv(k, v)
    r = tmp_path / "repo"
    r.mkdir()
    subprocess.run(["git", "init", "-q", str(r)], check=True)
    _write(r, {"Code/a.cs": "old", "Code/gone.cs": "x", "scripts/editor-tests/T.cs": "old",
               "scripts/headless-run/H.cs": "old", "tools/t.py": "old"})
    rt.git(r, "add", "-A")
    rt.git(r, "commit", "-q", "--no-verify", "-m", "base")
    monkeypatch.setattr(rt, "REPO", r)
    return r


def test_only_the_code_dirs_come_from_the_commit(repo, tmp_path):
    base = rt.git(repo, "rev-parse", "HEAD")
    (repo / "Code/gone.cs").unlink()
    _write(repo, {"Code/a.cs": "trial", "Code/new.cs": "trial", "tools/t.py": "trial"})
    trial = rt.snapshot(repo, tmp_path)         # どのブランチにも無いコミット
    rt.git(repo, "checkout", "-q", "-f", base)
    rt.git(repo, "clean", "-q", "-f", "-d")
    _write(repo, {"Code/a.cs": "mine", "Code/untracked.cs": "mine", "tools/t.py": "mine"})
    status = rt.git(repo, "status", "--short")

    snap = rt.snapshot(repo, tmp_path)
    got = rt.overlay_code(repo, snap, rt.resolve_code_from(EDITOR, trial), tmp_path)

    def show(rel):
        return rt.git(repo, "show", f"{got}:{rel}")
    assert rt.git(repo, "ls-tree", "-r", "--name-only", got, "Code").split() == ["Code/a.cs", "Code/new.cs"]
    assert show("Code/a.cs") == "trial"
    assert show("tools/t.py") == "mine"         # 道具は作業ツリーのまま
    assert rt.git(repo, "rev-parse", got + "^@") == rt.git(repo, "rev-parse", snap + "^@")   # 相手は親を HEAD・索引に使う
    assert rt.git(repo, "rev-parse", rt.SNAP_REF) == got
    assert rt.git(repo, "status", "--short") == status
    assert (repo / "Code/a.cs").read_text(encoding="utf-8") == "mine"


class _Sent(Exception):
    pass


def test_the_commit_reaches_the_bundle_that_is_sent(repo, tmp_path, monkeypatch):
    """指定が途中で落ちると、何も知らせずに作業ツリーのコードを測って合格する（最初のバージョンで起きた）。入口から送る束まで通す。"""
    _write(repo, {"dev_safe/x": "x"})
    _write(repo, {"Code/a.cs": "trial"})
    trial = rt.snapshot(repo, tmp_path)
    _write(repo, {"Code/a.cs": "mine"})

    class Proc:
        stdin = io.BytesIO()
        stdout = io.BytesIO(b"@@IROCA_SLOT 0@@\n")

        def poll(self):
            return 0

        def wait(self):
            return 0

        terminate = wait

    class T:
        host = "a"

        def popen_agent(self, *a, **k):
            return Proc()

    def bundle(_repo, commit, *_):
        raise _Sent(rt.git(repo, "show", f"{commit}:Code/a.cs"))
    info = {"slots": [], "repos": {}, "candidates": [0]}
    monkeypatch.setattr(rt, "pick_remote", lambda *a: (T(), dict(info)))
    monkeypatch.setattr(rt, "sweep_local_caches", lambda: None)
    monkeypatch.setattr(rt, "remote_info", lambda *a, **k: dict(info))
    monkeypatch.setattr(rt, "make_bundle", bundle)
    monkeypatch.setenv("IROCA_REMOTE_EDITOR", "1")
    monkeypatch.setattr(sys, "argv", ["remote_test.py", "run", "--code-from", trial, "--", *EDITOR])
    with pytest.raises(_Sent, match="^trial$"):
        rt.main()


def test_wrong_use_is_refused(repo):
    with pytest.raises(SystemExit, match="editor_tests"):
        rt.resolve_code_from(["-m", "pytest", "x"], "HEAD")
    with pytest.raises(SystemExit, match="コミットが無い"):
        rt.resolve_code_from(EDITOR, "0123456789ab")


def test_never_falls_back_to_the_local_host(repo, monkeypatch):
    seen = []

    def pick(mode, *a):
        seen.append(mode)
        raise SystemExit("使えない")
    monkeypatch.setattr(rt, "pick_remote", pick)
    monkeypatch.setenv("IROCA_REMOTE_EDITOR", "1")
    monkeypatch.setattr(rt, "run_local", lambda argv: pytest.fail("手元で回った"))
    monkeypatch.setattr(sys, "argv", ["remote_test.py", "run", "--code-from", "HEAD", "--", *EDITOR])
    with pytest.raises(SystemExit):
        rt.main()
    assert seen == ["remote"]


def test_editor_runs_stay_on_this_machine_by_default(monkeypatch):
    ran = []
    monkeypatch.delenv("IROCA_REMOTE_EDITOR", raising=False)
    monkeypatch.setattr(rt, "pick_remote", lambda *a: pytest.fail("相手を探した"))
    monkeypatch.setattr(rt, "run_local", lambda argv: ran.append(argv) or 0)
    monkeypatch.setattr(sys, "argv", ["remote_test.py", "run", "--", *EDITOR])
    assert rt.main() == 0
    assert ran == [EDITOR]
    for flag in (["--remote"], ["--code-from", "HEAD"]):
        monkeypatch.setattr(sys, "argv", ["remote_test.py", "run", *flag, "--", *EDITOR])
        with pytest.raises(SystemExit, match="開発機だけ"):
            rt.main()
