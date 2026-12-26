"""漏れの確かめの線の段（Code/Core/AutoTune/ZoneAutoTuner.LeakLines.cs・LeakLinesGrow.cs と、AutoTuneFlow の段取り）を、
Harness の --autotune-script（製品の AutoTuneFlow を、AI の代わりにシナリオで指定した提案で回す）で合成の画像に当てて確かめる。

場面（256 × 256、raw の並び = 行 0 が下）: 灰色の地に、クリックする明るい水色の部品 A（ツヤの帯つき。導いたゾーンが
ハイライト復元を使う）と、その上の白い部品 B。B は下の端から白へなだらかな水色の陰がかかり（青は 255 のまま）、
導いた選択は陰の濃い所だけを塗る → 漏れの確かめが B を外す。B の白い所に、白より少し暗い平らな淡い水色の線
（幅 9・長さ 60）があり、線は選ばれないがハイライト候補に入る → 線の段の候補になる。
シナリオ: 証拠 = A、自動・細かい提案 = B、線の提案 = 場面ごとに決める。

確かめること（判定は C# だけ。Python はデータを運ぶだけ）:
  - 線の候補がある → 線の点で細かい提案を 1 回聞く → 通る → 含める範囲は線を含み B の中だけ、外す範囲からその画素が除かれる
    （含める範囲は、外す部品の中と、通った提案そのもののうち線のインクの所。提案が B の外へはみ出ても、線の続きは含め、
    提案に紛れた隣の別の色の帯は含めない）
    （外す範囲 ∪ 含める範囲 = B、重ならない）。
  - 関門で落ちる（含めない・外す範囲はそのまま）: 提案の過半が候補でない／縁がぼけている（ぼかしの面）／提案が部品そのもの。
  - 線の段の途中の AI のエラーは線の段だけを飛ばす（外す範囲は残る・由来に lines=skipped）。空の提案はその候補だけを落とす。
  - 外す部品が無い・線の候補が無い → 線の段に入らない（線の問い合わせが無い）。
漏れの確かめを回すのは旧い選択（classic）の自動調整だけなので、選び方は classic を名指しする。
環境不備は skip、ビルド失敗は fail（golden と同じ規則）。

実行: pytest scripts/golden/test_leak_lines.py -q
"""
from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

import numpy as np
import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))

import golden_lib as G  # noqa: E402

W, H = 256, 256
SAMPLE = (172, 217, 255)       # 明るい水色(明度がほぼ上限・青 255)
SHEEN = (215, 240, 255)        # A のツヤの帯(導いたゾーンがハイライト復元を使う)
LINE = (236, 244, 251)         # 白より少し暗い平らな淡い水色(白からのずれ R 19・G 11・B 4)
GRAY = 120
YY, XX = np.mgrid[0:H, 0:W]
A = (YY >= 10) & (YY < 90) & (XX >= 20) & (XX < 236)
B = (YY >= 120) & (YY < 250) & (XX >= 20) & (XX < 236)
LINE_M = (XX >= 100) & (XX < 109) & (YY >= 175) & (YY < 235)
# B の外へ続く線(B の上の端を越えて画像の端まで)と、その隣の別の色の帯(B の外)。提案が部品の外へはみ出る場面用。
LINE_LONG = (XX >= 100) & (XX < 109) & (YY >= 175)
BAND = (XX >= 109) & (XX < 130) & (YY >= 250)
RED = (200, 60, 60)
CLICK = (128, 50)


def _image(line: bool = True, blob_sigma: float = 0.0, beyond: bool = False) -> np.ndarray:
    img = np.zeros((H, W, 4), np.uint8)
    img[..., 3] = 255
    img[..., :3] = GRAY
    k = ((XX * 7 + YY * 3) % 9) - 4
    a = np.clip(np.array(SAMPLE, float)[None, None, :] + k[..., None] * np.array([1, 1, 0]), 0, 255)
    img[A, :3] = a[A]
    img[A & (YY >= 40) & (YY < 50) & (XX >= 60) & (XX < 180), :3] = SHEEN
    t = np.clip((60 - (YY - 120)) / 60, 0, 1)
    b = 255 + t[..., None] * (np.array(SAMPLE, float) - 255)
    img[B, :3] = np.round(b[B])
    if line:
        img[LINE_M, :3] = LINE
    if beyond:
        img[LINE_LONG, :3] = LINE
        img[BAND, :3] = RED
    if blob_sigma:
        g = np.exp(-(((XX - 150) ** 2 + (YY - 200) ** 2) / (2 * blob_sigma ** 2)))
        tgt = 255 + g[..., None] * (np.array(LINE, float) - 255)
        img[B, :3] = np.round(np.minimum(img[..., :3].astype(float), tgt)[B])
    return img


def _disk(cx, cy, r) -> np.ndarray:
    return B & (((XX - cx) ** 2 + (YY - cy) ** 2) <= r * r)


@pytest.fixture(scope="module")
def harness() -> Path:
    G.require_toolchain()
    G.build_harness_or_fail()
    return G.HARNESS_DLL


def _read_mask(path: Path) -> np.ndarray | None:
    if not path.exists():
        return None
    raw = path.read_bytes()
    w, h = np.frombuffer(raw[:8], "<i4")
    return np.frombuffer(raw[8:], np.uint8)[: w * h].reshape(h, w).astype(bool)


def _run(harness: Path, tmp: Path, img: np.ndarray, *, leak=None, line=None) -> tuple[dict, np.ndarray | None, np.ndarray | None]:
    """シナリオで回す。leak / line は漏れの提案・線の提案(マスクか "empty"・"fail"。省略は B・線)。"""
    G.write_raw(tmp / "in.raw", img)
    answers = {}

    def ans(name, m):
        if isinstance(m, str):
            return m
        p = tmp / f"{name}.raw"
        G.write_raw(p, m.astype(np.uint8))
        return str(p)

    answers["Evidence"] = [ans("ev", A)]
    lk = ans("leak", B if leak is None else leak)
    answers["LeakAuto"] = [lk]
    answers["LeakFine"] = [lk]
    answers["LineFine"] = [ans("line", LINE_M if line is None else line)]
    (tmp / "answers.json").write_text(json.dumps(answers), encoding="utf-8")
    cx, cy = CLICK
    z = G.zone(sample=[c / 255 for c in img[cy, cx, :3]], target=[0.95, 0.6, 0.7], sampleUV=[(cx + 0.5) / W, (cy + 0.5) / H])
    (tmp / "zones.json").write_text(json.dumps({"zones": [z], "settings": G.settings()}), encoding="utf-8")
    out = tmp / "out"
    r = subprocess.run(["dotnet", str(harness), "--autotune-script", tmp / "in.raw", tmp / "zones.json", tmp / "answers.json", out],
                       capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=G.RUN_TIMEOUT_S,
                       env=G.harness_env(G.CLASSIC))
    assert r.returncode == 0, f"--autotune-script 失敗 (exit={r.returncode}):\n{r.stderr}\n{r.stdout}"
    line_ = next((ln for ln in r.stdout.splitlines() if ln.startswith("AUTOTUNE_SCRIPT ")), None)
    assert line_ is not None, r.stdout
    info = json.loads(line_[len("AUTOTUNE_SCRIPT "):])
    assert info["step"] == "Done", info
    return info, _read_mask(out / "exclude.raw"), _read_mask(out / "include.raw")


def _kinds(info) -> list[str]:
    return [a["kind"] for a in info["asks"]]


def _assert_exclusion_is_b(info, exc):
    """外す範囲は B のまま(含める範囲なし)。"""
    assert exc is not None and np.array_equal(exc, B), "外す範囲が B と違う"
    assert info["excludedPixels"] == int(B.sum())


def test_scene_premise(harness, tmp_path):
    """場面の前提: 導いたゾーンはハイライト復元を使い、B を外し、線の候補が 1 つ(線の中の点)出る。"""
    info, exc, _ = _run(harness, tmp_path, _image())
    assert info["tunedHighlightRecovery"], info
    assert info["excludedParts"] == 1, info
    lines = [a for a in info["asks"] if a["kind"] == "LineFine"]
    assert len(lines) == 1, info["asks"]
    assert LINE_M[lines[0]["y"], lines[0]["x"]], f"線の問い合わせ点が線の中に無い: {lines[0]}"


def test_line_passes_and_is_taken_out_of_the_exclusion(harness, tmp_path):
    """通った線は含める範囲になり(線を全部含み、B の中だけ)、外す範囲からその画素が除かれる(合わせて B、重ならない)。"""
    info, exc, inc = _run(harness, tmp_path, _image())
    assert _kinds(info)[-1] == "LineFine" and _kinds(info).count("LineFine") == 1
    assert info["linePassed"] == 1 and info["lineSkip"] is None, info
    assert inc is not None
    assert (inc & LINE_M).sum() == LINE_M.sum(), "線を全部は含めない"
    assert (inc & ~B).sum() == 0, "外した部品の外を含めた"
    assert info["lineIncludedPixels"] == int(inc.sum())
    assert exc is not None and (exc & inc).sum() == 0, "外す範囲と含める範囲が重なる"
    assert np.array_equal(exc | inc, B), "外す範囲 ∪ 含める範囲 が B でない"
    assert info["excludedPixels"] == int(exc.sum())
    assert f"lines=asks 1 passed 1 ({int(inc.sum())}px)" in info["provenance"]


def test_proposal_beyond_the_part_keeps_only_line_ink(harness, tmp_path):
    """通った提案が外す部品 B の外へはみ出ても、含めるのは線のインクの所だけ: B の外へ続く線は含め、提案に紛れた
    隣の別の色の帯は含めない。外す範囲は B から含めた所を除いたまま。"""
    info, exc, inc = _run(harness, tmp_path, _image(beyond=True), line=LINE_LONG | BAND)
    assert info["linePassed"] == 1, info
    assert inc is not None
    assert (inc & LINE_LONG).sum() == LINE_LONG.sum(), f"線の続きを全部は含めない: {int((LINE_LONG & ~inc).sum())} 画素"
    # 線の縁の 1 画素(8 近傍)は仕様どおり入りうる。それより外の帯は含めない。
    rim = np.zeros_like(LINE_LONG)
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            rim |= np.roll(np.roll(LINE_LONG, dy, 0), dx, 1)
    far_band = BAND & ~rim
    assert (inc & far_band).sum() == 0, f"隣の別の色の帯(線の縁より外)を {int((inc & far_band).sum())} 画素含めた"
    assert (inc & ~B & ~rim).sum() == 0, "B の外の、線と縁でない所を含めた"
    assert exc is not None and np.array_equal(exc, B & ~inc)


@pytest.mark.parametrize("case", ["mostly_not_candidate", "blurred_face", "whole_part"])
def test_gates_reject(harness, tmp_path, case):
    """関門で落ちる提案は含めない(外す範囲はそのまま): 提案の過半が候補でない(陰の選ばれた所)/候補の縁がぼけている
    (ぼかしの面。提案は面の芯だけで、候補が過半・部品の半分未満)/提案が部品そのもの。"""
    if case == "mostly_not_candidate":
        img, line = _image(), (YY >= 120) & (YY < 150) & (XX >= 20) & (XX < 120) | LINE_M
    elif case == "blurred_face":
        img, line = _image(line=False, blob_sigma=10), _disk(150, 200, 4)
    else:
        img, line = _image(), B
    info, exc, inc = _run(harness, tmp_path, img, line=line)
    assert _kinds(info).count("LineFine") == 1, info["asks"]
    assert info["linePassed"] == 0 and inc is None, info
    _assert_exclusion_is_b(info, exc)
    assert "lines=asks 1 passed 0 (0px)" in info["provenance"]


def test_ai_error_in_the_line_stage_skips_only_the_line_stage(harness, tmp_path):
    """線の段の途中の AI のエラーは線の段だけを飛ばす(外す範囲は残る・漏れの確かめは飛ばさない)。"""
    info, exc, inc = _run(harness, tmp_path, _image(), line="fail")
    assert info["leakSkip"] is None and info["lineSkip"] == "ai: scripted AI error", info
    assert inc is None
    _assert_exclusion_is_b(info, exc)
    assert "lines=skipped(ai: scripted AI error)" in info["provenance"]


def test_empty_line_proposal_drops_only_that_candidate(harness, tmp_path):
    """線の提案が来なかった(空)候補は、その候補だけを落とす(線の段は飛ばさない。通る提案が無ければ含めない・外す範囲はそのまま)。"""
    info, exc, inc = _run(harness, tmp_path, _image(), line="empty")
    assert info["leakSkip"] is None and info["lineSkip"] is None, info
    assert info["linePassed"] == 0 and inc is None
    _assert_exclusion_is_b(info, exc)
    assert "lines=asks 1 passed 0 (0px)" in info["provenance"]


def test_no_line_stage_without_candidates_or_exclusion(harness, tmp_path):
    """線の候補が無い(線を描かない)・外す部品が無い(提案が選ばれた陰の帯だけ = ほぼ塗られている)なら線の段に入らない。"""
    (tmp_path / "a").mkdir()
    info, exc, inc = _run(harness, tmp_path / "a", _image(line=False))
    assert "LineFine" not in _kinds(info) and info["lineAsks"] == 0 and inc is None, info
    _assert_exclusion_is_b(info, exc)
    assert "lines=" not in info["provenance"]
    (tmp_path / "b").mkdir()
    band = (YY >= 120) & (YY < 140) & (XX >= 20) & (XX < 236)
    info, exc, inc = _run(harness, tmp_path / "b", _image(), leak=band)
    assert info["excludedParts"] == 0 and exc is None and inc is None, info
    assert "LineFine" not in _kinds(info) and info["lineAsks"] == 0


def _pale_image() -> np.ndarray:
    """「塗らない」を書かない場面: クリックする水色の部品 A に上から下へ濃くなる陰(ツヤの帯つき。導いたサンプルは陰の中の
    暗めの水色になる)、その上の白い部品 B の下の端に、サンプルより明るく淡い水色(彩度がサンプルの 0.35 倍未満)の陰が 40 行。
    探り針の照合は明部の免除で B の陰を選び(漏れの塊になり、外すと判定する)、塗る照合はそれを芯にしないので B をほとんど選ばない。"""
    img = np.zeros((H, W, 4), np.uint8)
    img[..., 3] = 255
    img[..., :3] = GRAY
    k = ((XX * 7 + YY * 3) % 9) - 4
    a = np.clip(np.array((172, 217, 254), float)[None, None, :] + k[..., None] * np.array([1, 1, 0]), 0, 255)
    img[A, :3] = np.round(a * (1 - 0.3 * np.clip((YY - 10) / 80.0, 0, 1))[..., None])[A]
    img[A & (YY >= 40) & (YY < 50) & (XX >= 60) & (XX < 180), :3] = SHEEN
    t = np.clip((40 - (YY - 120)) / 40, 0, 1)
    b = 255 + t[..., None] * (np.array((230, 243, 255), float) - 255)
    img[B, :3] = np.round(b[B])
    return img


def test_part_without_painted_selection_is_not_written(harness, tmp_path):
    """外すと判定した部品に塗る選択がほとんど入らなければ、「塗らない」を書かない(外す範囲なし)。由来の excluded は書いた数で、
    書かなかった数は unwritten。外す部品の中に線の候補が無いので線の段にも入らない。"""
    info, exc, inc = _run(harness, tmp_path, _pale_image())
    assert "LeakFine" in _kinds(info), "前提: 細かい提案まで確かめて外すと判定する"
    assert info["excludedParts"] == 0 and info["unwrittenParts"] == 1, info
    assert info["excludedPixels"] == 0 and exc is None, "書かない部品の「塗らない」を書いた"
    assert inc is None and "LineFine" not in _kinds(info)
    assert "leak=blobs 1 excluded 0 (0px) unwritten 1" in info["provenance"], info["provenance"]


def test_written_part_has_no_unwritten_in_provenance(harness, tmp_path):
    """塗る選択が入る部品(陰の濃い所が塗られる B)は今までどおり書き、由来に unwritten を足さない。"""
    info, exc, _ = _run(harness, tmp_path, _image(line=False))
    assert info["excludedParts"] == 1 and info["unwrittenParts"] == 0, info
    assert "unwritten" not in info["provenance"]
    _assert_exclusion_is_b(info, exc)
