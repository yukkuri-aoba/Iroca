"""worktree から tools/remote_test.py を使うときに、送る dev_safe を取り違えないか（2026-12-23）。

worktree の dev_safe は無いか、キャッシュだけのフォルダのことがある。そこへ `git -C` すると worktree の本体リポが開き、
本体のスナップショットが dev_safe として相手へ届いていた（相手の実行キャッシュが clean の対象になる）。
"""
from __future__ import annotations

import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import remote_test as rt  # noqa: E402
import remote_test_agent as agent  # noqa: E402


def _init(repo: Path, files: dict[str, str]) -> None:
    subprocess.run(["git", "init", "-q", str(repo)], check=True)
    for rel, text in files.items():
        p = repo / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8")
    rt.git(repo, "add", "-A")
    rt.git(repo, "commit", "-q", "--no-verify", "-m", "base")


@pytest.fixture
def trees(tmp_path, monkeypatch):
    for k, v in rt._FIXED_ID.items():
        monkeypatch.setenv(k, v)
    main = tmp_path / "main"
    _init(main, {"a.txt": "a", ".gitignore": "/dev_safe\n"})
    _init(main / "dev_safe", {"t.py": "t"})
    wt = tmp_path / "wt"
    rt.git(main, "worktree", "add", "-q", "--detach", str(wt))
    return main, wt


def test_worktree_without_its_own_dev_safe_repo_uses_the_main_one(trees):
    main, wt = trees
    assert rt.find_dev_safe(main) == main / "dev_safe"
    assert rt.find_dev_safe(wt).samefile(main / "dev_safe")
    (wt / "dev_safe" / "_harness_cache").mkdir(parents=True)    # キャッシュだけのフォルダ
    assert rt.find_dev_safe(wt).samefile(main / "dev_safe")
    _init(wt / "dev_safe", {"t.py": "own"})                     # 独立した複製があればそれ
    assert rt.find_dev_safe(wt) == wt / "dev_safe"


def test_snapshot_refuses_a_folder_that_is_not_a_repository_root(trees, tmp_path):
    _, wt = trees
    (wt / "dev_safe").mkdir()
    with pytest.raises(RuntimeError):
        rt.snapshot(wt / "dev_safe", tmp_path)


def test_sync_keeps_the_cache_even_if_the_commit_does_not_ignore_it(tmp_path, monkeypatch):
    for k, v in rt._FIXED_ID.items():
        monkeypatch.setenv(k, v)
    repo = tmp_path / "slot"
    _init(repo, {"a.txt": "a"})
    sha = rt.git(repo, "rev-parse", "HEAD")
    rt.git(repo, "update-ref", agent.LAST_REF, sha)
    for rel in ("_harness_cache/x.raw", "leftover.txt"):
        (repo / rel).parent.mkdir(exist_ok=True)
        (repo / rel).write_text("x", encoding="utf-8")
    agent._sync_repo(repo, {"commit": sha}, tmp_path, {})
    assert (repo / "_harness_cache" / "x.raw").is_file()
    assert not (repo / "leftover.txt").exists()
