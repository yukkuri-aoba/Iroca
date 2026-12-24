"""複数の複製（本体の dev_safe と worktree の中の複製）が交互に送っても、差分だけで済むか（2026-12-24）。

相手が最後の 1 つのスナップショットしか残していなかった頃は、間にほかの複製が送るたびに基準が手元に無い写しになり、追跡していない
大きなファイルを毎回送り直していた（dev_safe で 1.5GB・1 回に約 100 秒）。
"""
from __future__ import annotations

import os
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import remote_test as rt  # noqa: E402
import remote_test_agent as agent  # noqa: E402

BIG = 300_000


@pytest.fixture
def world(tmp_path, monkeypatch):
    for k, v in rt._FIXED_ID.items():
        monkeypatch.setenv(k, v)
    a = tmp_path / "a"
    subprocess.run(["git", "init", "-q", str(a)], check=True)
    (a / "t.py").write_text("t", encoding="utf-8")
    rt.git(a, "add", "-A")
    rt.git(a, "commit", "-q", "--no-verify", "-m", "base")
    b = tmp_path / "b"
    subprocess.run(["git", "clone", "-q", str(a), str(b)], check=True)
    (a / "big.bin").write_bytes(os.urandom(BIG))       # 追跡していないファイル（a にだけある）
    (b / "own.bin").write_bytes(os.urandom(BIG))
    return a, b, tmp_path / "slot", tmp_path


def _send(repo: Path, slot: Path, tmp: Path) -> int:
    """_prepare → _sync_repo と同じ順で送る。送ったバイト数を返す。"""
    commit = rt.snapshot(repo, tmp)
    out = tmp / "x.bundle"
    out.unlink(missing_ok=True)
    bundle = rt.make_bundle(repo, commit, agent._rev(slot, agent.LAST_REF), out,
                            remote_bases=agent._bases(slot), remote_snaps=[c for _, c in agent._sender_refs(slot)])
    size = bundle.stat().st_size if bundle else 0
    agent._sync_repo(slot, {"commit": commit, "bundle": bundle.name if bundle else None, "sender": rt.sender_id(repo)}, tmp, {})
    return size


def test_alternating_senders_only_send_what_changed(world):
    a, b, slot, tmp = world
    assert _send(a, slot, tmp) > BIG
    assert _send(b, slot, tmp) > BIG
    assert (slot / "own.bin").is_file() and not (slot / "big.bin").exists()
    # 変えていなければ、間にほかの複製が入っていても何も送らない。相手の中身は送り元のものに戻る
    assert _send(a, slot, tmp) == 0
    assert (slot / "big.bin").read_bytes() == (a / "big.bin").read_bytes() and not (slot / "own.bin").exists()
    (b / "t.py").write_text("changed", encoding="utf-8")
    assert 0 < _send(b, slot, tmp) < BIG / 10
    assert (slot / "t.py").read_text(encoding="utf-8") == "changed"
    assert len(agent._sender_refs(slot)) == 2


def test_old_senders_are_forgotten(world, monkeypatch):
    a, _, slot, tmp = world
    _send(a, slot, tmp)
    now = [2_000_000_000]
    monkeypatch.setattr(agent.time, "time", lambda: now[0])
    head = agent._rev(slot, agent.LAST_REF)
    for k in range(agent.MAX_SENDERS + 3):
        now[0] += 1
        agent._remember_sender(slot, f"{k:012x}", head)
    names = [r for r, _ in agent._sender_refs(slot)]
    assert len(names) == agent.MAX_SENDERS
    assert names[-1].endswith(f"-{agent.MAX_SENDERS + 2:012x}") and names[0].endswith(f"-{3:012x}")
    now[0] += 1
    agent._remember_sender(slot, f"{5:012x}", head)          # 同じ送り元は 1 つだけ残り、新しい側へ移る
    names = [r for r, _ in agent._sender_refs(slot)]
    assert len(names) == agent.MAX_SENDERS and names[-1].endswith(f"-{5:012x}")


def test_a_malformed_sender_is_ignored(world):
    a, _, slot, tmp = world
    _send(a, slot, tmp)
    before = agent._sender_refs(slot)
    agent._remember_sender(slot, "../../heads/main", agent._rev(slot, agent.LAST_REF))
    assert agent._sender_refs(slot) == before
