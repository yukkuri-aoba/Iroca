"""tools/remote_test_agent.py の予約の列を、一時フォルダの偽の列で確かめる（2026-12-25〜）。"""
from __future__ import annotations

import json
import os
import sys
import time
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import remote_test_agent as agent  # noqa: E402


@pytest.fixture
def queue(tmp_path, monkeypatch):
    """スロット 1 だけが空いている PC の、空の列。"""
    monkeypatch.setattr(agent, "QUEUE_DIR", tmp_path / "queue")
    monkeypatch.setattr(agent, "_slot_free", lambda n: n == 1)
    monkeypatch.setattr(agent, "slot_paths", lambda n: (tmp_path / f"s{n}", tmp_path / f"s{n}.lock"))
    try:
        import msvcrt  # noqa: F401
    except ImportError:
        # 相手はテスト用の Windows PC だけで、排他は Windows の msvcrt。ここで見るのは列の順番なので、
        # CI の Linux・macOS では、開ければ取れたことにする。
        monkeypatch.setattr(agent, "_try_lock", lambda path: os.open(path, os.O_RDWR | os.O_CREAT))
        monkeypatch.setattr(agent, "_unlock", os.close)
    agent.QUEUE_DIR.mkdir()
    return agent.QUEUE_DIR


def _ticket(queue: Path, order: int) -> tuple[Path, str]:
    me = queue / f"{order:020d}-run{order}.json"
    text = json.dumps({"run_id": f"run{order}", "slots": [1, 0], "label": f"実行 {order}", "since": time.time()})
    agent._write_ticket(me, text)
    return me, text


def test_a_ticket_removed_while_the_pc_was_frozen_comes_back_in_the_same_place(queue):
    """PC が固まっている間に札を消されても、動き出したら元の順番に戻り、スロットが回ってくる。"""
    first, text = _ticket(queue, 1)
    second, _ = _ticket(queue, 2)
    old = time.time() - agent.TICKET_STALE_S - 10
    os.utime(first, (old, old))
    assert [p for p, _ in agent._read_tickets(time.time(), second)] == [second], "更新の止まった札は消える"
    assert agent._try_assign(first)[0] is None, "札が無いままでは、空いたスロットがあっても回ってこない"

    assert agent._keep_ticket(first, text)

    assert [p for p, _ in agent._read_tickets(time.time(), second)] == [first, second]
    assert agent._try_assign(second)[0] is None, "後ろの札は、前の札の分を取らない"
    slot, fd, ahead = agent._try_assign(first)
    try:
        assert (slot, ahead) == (1, 0)
    finally:
        agent._unlock(fd)


def test_keeping_a_ticket_only_renews_its_time(queue):
    me, text = _ticket(queue, 1)
    old = time.time() - 20
    os.utime(me, (old, old))
    assert not agent._keep_ticket(me, text)
    assert me.stat().st_mtime > old + 10 and me.read_text(encoding="utf-8") == text
