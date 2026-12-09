"""tools/remote_test.py の、相手が複数あるときの選び方を、偽の相手で確かめる（2026-12-08〜）。

主が使えて空いていれば主。主のスロットが埋まっていれば、前の実行の結果に頼らない実行だけ溢れ先の空きへ。
どこも埋まっていれば主の列。スロット 0 に固定する実行は使える最初の相手。
"""
from __future__ import annotations

import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import remote_test as rt  # noqa: E402

PYTEST = ["-m", "pytest", "x"]
SCRIPT = ["tools/editor_tests.py"]


def _info(busy0=False, busy1=False, queue=(), editor=True):
    return {"slots": [{"slot": 0, "ready": True, "busy": busy0}, {"slot": 1, "ready": True, "busy": busy1}],
            "queue": list(queue), "unity_editor": editor}


class _T:
    def __init__(self, host):
        self.host = host


@pytest.fixture
def world(monkeypatch):
    state: dict[str, dict | None] = {}
    monkeypatch.delenv("IROCA_REMOTE_HOST", raising=False)
    monkeypatch.delenv("IROCA_REMOTE_LOOPBACK", raising=False)
    monkeypatch.setenv("IROCA_REMOTE_HOSTS", "a,b")
    monkeypatch.setattr(rt, "make_transport", lambda h: _T(h))

    def probe(t, need_editor=False, need_desktop=False):
        info = state.get(t.host)
        if info is None:
            raise rt.Unavailable(f"{t.host} につながらない")
        if need_editor and not info.get("unity_editor"):
            raise rt.Unavailable(f"{t.host} の準備が足りない")
        return dict(info)

    monkeypatch.setattr(rt, "probe", probe)
    monkeypatch.setattr(rt, "prepare_slots", lambda t, info, argv, slot, ne: {**info, "host": t.host})
    return state


def _pick(argv, need_editor=False, slot=None, mode="auto"):
    t, info = rt.pick_remote(mode, None, need_editor, False, argv, slot)
    return info and info["host"]


def test_primary_when_free(world):
    world.update(a=_info(), b=_info())
    assert _pick(PYTEST) == "a"


def test_overflow_when_primary_full(world):
    world.update(a=_info(busy0=True, busy1=True), b=_info())
    assert _pick(PYTEST) == "b"


def test_overflow_when_primary_has_queue(world):
    world.update(a=_info(queue=[{"label": "x"}]), b=_info())
    assert _pick(PYTEST) == "b"


def test_queue_on_primary_when_all_full(world):
    world.update(a=_info(busy0=True, busy1=True), b=_info(busy0=True, busy1=True))
    assert _pick(PYTEST) == "a"


def test_slot0_pinned_run_stays_on_primary_even_if_full(world):
    world.update(a=_info(busy0=True, busy1=True), b=_info())
    assert _pick(SCRIPT, need_editor=True) == "a"
    assert _pick(PYTEST, slot=1) == "a"


def test_unready_primary_falls_to_next(world):
    world.update(a=_info(editor=False), b=_info())
    assert _pick(SCRIPT, need_editor=True) == "b"
    world.update(a=None)
    assert _pick(PYTEST) == "b"


def test_none_usable_runs_locally(world):
    world.update(a=None, b=None)
    assert _pick(PYTEST) is None
    with pytest.raises(SystemExit):
        _pick(PYTEST, mode="remote")


def test_single_host_pin(monkeypatch):
    monkeypatch.setenv("IROCA_REMOTE_HOSTS", "a,b")
    monkeypatch.setenv("IROCA_REMOTE_HOST", "b")
    assert rt.remote_hosts() == ["b"]
    assert rt.remote_hosts("c") == ["c"]
    monkeypatch.delenv("IROCA_REMOTE_HOST")
    assert rt.remote_hosts() == ["a", "b"]
