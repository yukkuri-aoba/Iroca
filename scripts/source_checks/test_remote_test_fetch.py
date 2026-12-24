"""tools/remote_test.py の、結果の持ち帰り（fetch.tar の転送）を、偽の相手で確かめる。

転送が途中で止まったら打ち切ってやり直すこと・途中で切れた物を手元へ写さないこと（2026-12-01。ssh の転送が
途中で止まったまま、待ちに上限が無くて 7 時間半待ち続けた）。
"""
from __future__ import annotations

import io
import subprocess
import sys
import tarfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools"))
import remote_test as rt  # noqa: E402

# 子プロセス: argv[1] のファイルを argv[2] バイトまで stdout へ書き、argv[3] が "hang" ならそこで止まる。終了コードは argv[4]。
_CHILD = (
    "import sys, time\n"
    "data = open(sys.argv[1], 'rb').read()[:int(sys.argv[2])]\n"
    "sys.stdout.buffer.write(data); sys.stdout.buffer.flush()\n"
    "if sys.argv[3] == 'hang':\n"
    "    time.sleep(600)\n"
    "sys.exit(int(sys.argv[4]))\n"
)


class _FakeTransport:
    """popen_agent が呼ばれるたびに、`script` の次の振る舞い（書くバイト数・止まるか・終了コード）で fetch.tar を返す。"""

    def __init__(self, tar: Path, script: list[tuple[int, str, int]]):
        self.tar = tar
        self.script = list(script)
        self.calls = 0

    def popen_agent(self, *args: str, **kw) -> subprocess.Popen:
        assert args[0] == "cat" and args[2] == "fetch.tar"
        nbytes, mode, code = self.script[min(self.calls, len(self.script) - 1)]
        self.calls += 1
        return subprocess.Popen([sys.executable, "-c", _CHILD, str(self.tar), str(nbytes), mode, str(code)], **kw)


def _make_tar(path: Path, files: dict[str, bytes]) -> int:
    with tarfile.open(path, "w") as tf:
        for name, data in files.items():
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tf.addfile(info, io.BytesIO(data))
    return path.stat().st_size


FILES = {"a/one.bin": b"\x01" * 300_000, "a/two.txt": b"hello\n" * 1000}


def test_fetch_extracts_everything_when_the_transfer_completes(tmp_path):
    size = _make_tar(tmp_path / "src.tar", FILES)
    t = _FakeTransport(tmp_path / "src.tar", [(size, "exit", 0)])
    n = rt._fetch_tar(t, "run", tmp_path / "got.tar", tmp_path / "out", stall_s=5, tries=2)
    assert n == 2 and t.calls == 1
    assert (tmp_path / "out" / "a" / "one.bin").read_bytes() == FILES["a/one.bin"]
    assert (tmp_path / "out" / "a" / "two.txt").read_bytes() == FILES["a/two.txt"]


def test_stalled_transfer_is_cut_and_retried(tmp_path):
    size = _make_tar(tmp_path / "src.tar", FILES)
    # 1 回目は途中まで書いて止まる（接続は生きたまま何も届かない）。2 回目は全部届く。
    t = _FakeTransport(tmp_path / "src.tar", [(100_000, "hang", 0), (size, "exit", 0)])
    t0 = time.monotonic()
    n = rt._fetch_tar(t, "run", tmp_path / "got.tar", tmp_path / "out", stall_s=2, tries=3)
    assert n == 2 and t.calls == 2
    assert time.monotonic() - t0 < 60, "止まった転送を待ち続けた"
    assert (tmp_path / "out" / "a" / "one.bin").read_bytes() == FILES["a/one.bin"]


def test_transfer_that_never_completes_fails_without_writing_partial_files(tmp_path):
    _make_tar(tmp_path / "src.tar", FILES)
    # 毎回途中で切れて終わる（終了コードは 0 でも、最後まで読めない）。
    t = _FakeTransport(tmp_path / "src.tar", [(100_000, "exit", 0)])
    n = rt._fetch_tar(t, "run", tmp_path / "got.tar", tmp_path / "out", stall_s=5, tries=2)
    assert n == -1 and t.calls == 2
    assert not (tmp_path / "out").exists() or not any((tmp_path / "out").rglob("*.bin")), "途中で切れた物を写した"


def test_missing_archive_means_nothing_to_fetch(tmp_path):
    _make_tar(tmp_path / "src.tar", FILES)
    t = _FakeTransport(tmp_path / "src.tar", [(0, "exit", 3)])   # 相手の cat は、ファイルが無いと 3 で終わる
    assert rt._fetch_tar(t, "run", tmp_path / "got.tar", tmp_path / "out", stall_s=5, tries=2) == 0
    assert t.calls == 1
