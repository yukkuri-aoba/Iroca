"""アルゴリズムの定数を台帳（docs/algorithm-constants.md）と突き合わせる。

再着色・選択・自動調整・AI 提案の後処理には、名前の付いた数値定数が 300 近くある。多くは手元の被写体で
試して選んだ値で、足すのは簡単だが、どれが何の根拠で入ったかが散らばると、減らすことも、新しい被写体で
外れたときに疑う先を絞ることもできない（2026-10-24 の外部レビュー「閾値の堆積」）。

そこで台帳を正にし、次の食い違いで落とす:
  - 台帳に無い定数がある（新しく足した）  → 種類と根拠を台帳に書く。
  - 台帳の値とソースの値が違う（値を変えた）→ 台帳の値と根拠（測り直した記録）を更新する。
  - 台帳にあってソースに無い（消した・改名した）→ 台帳から消す。
  - 名前の無い小数のリテラルの数が、ファイルごとの記録と違う → 増えたなら名前を付けて台帳へ、
    減ったなら台帳の数を下げる（増やさないための歯止め）。
  - 名前の無い小数のリテラルの値が、ファイルごとの記録（unnamed_float_literals.json の値の多重集合）と違う
    → 数が同じでも値を変えた・入れ替えたなら落とす（2026-11-10〜。数だけでは値を変えても通った）。

C# ソースを直接読むだけなのでハーネス不要・常時実行。
記録の JSON を作り直すとき（差分を確かめた後）: python scripts/source_checks/test_algorithm_constants.py --write-unnamed
"""
from __future__ import annotations

import fnmatch
import json
import re
import sys
from collections import Counter
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[2]
LEDGER = REPO_ROOT / "docs" / "algorithm-constants.md"
# 名前の無い小数の値の記録。台帳の md とは別のファイルにする（md は人が根拠を書き足す所で、値の並びまで
# 入れると読みにくく、並行して編集するとぶつかる）。
UNNAMED_VALUES = Path(__file__).resolve().parent / "unnamed_float_literals.json"

# 台帳の対象。出力（選択・再着色・自動調整・AI 提案のマスク）に影響するファイルだけ。
# 0.4.0 の作り替えでファイルをサブフォルダへ移したり名前を変えたりしても台帳から気づかないうちに外れないよう、
# 下のフォルダの中（サブフォルダを含む）を既定で対象にし、出力に影響しないファイルだけを理由つきで外す（2026-10-27）。
# 外したファイルを移したり消したりしたら、ここも直す（ここに書いたファイルが無いと落ちる）。
SCOPE_ROOTS = ["Code/Core", "Code/MaskSuggest/Ops"]
SCOPE_EXCLUDE = {
    # 診断（計測・記録だけで出力を変えない）
    "Code/Core/AssemblyInfo.cs": "アセンブリの属性",
    "Code/Core/Diagnostics/DebugCaptureHooks.cs": "診断",
    "Code/Core/Diagnostics/IDebugCapture.cs": "診断",
    "Code/Core/Selection/Material/MaterialTrace.cs": "診断(領域ごとの追跡。出力を変えない)",
    "Code/Core/Diagnostics/PerfReport.cs": "診断",
    # メモリ管理とキャッシュ（出力を変えない）
    "Code/Core/Memory/IrocaNativeMemory.cs": "メモリ管理",
    "Code/Core/Memory/NativeFloatBuffer.cs": "メモリ管理",
    "Code/Core/Memory/NativeRunLengthFloats.cs": "メモリ管理（可逆の入れ物。戻す値はどの定数でも同じ）",
    "Code/Core/Memory/NativeBuffer.cs": "メモリ管理",
    "Code/Core/Memory/NativeBitMask.cs": "メモリ管理",
    "Code/Core/Memory/NativeBools.cs": "メモリ管理",
    "Code/Core/Memory/NativePixels.cs": "メモリ管理",
    "Code/Core/Memory/NativeWorkPool.cs": "メモリ管理",
    "Code/Core/Foundation/ThreadArray.cs": "メモリ管理",
    "Code/Core/Selection/SelectionCache.cs": "キャッシュ",
    # 保存形式と、利用者が変える設定の既定値
    "Code/Core/Settings/IrocaPresetData.cs": "保存形式",
    "Code/Core/Settings/IrocaSessionState.cs": "保存形式",
    "Code/Core/Masks/MaskState.cs": "保存形式",
    "Code/Core/Masks/MaskStateCodec.cs": "保存形式",
    "Code/Core/Masks/MaskRle.cs": "保存形式",
    "Code/Core/Masks/MaskSnapshot.cs": "マスクの詰め方（中身は変えない）",
    # マスクの編集(利用者の操作の規則。Application から移しただけで、台帳の対象外のまま。2026-11-21)
    "Code/Core/Masks/MaskWorkspace.cs": "マスクの編集",
    "Code/Core/Masks/MaskPatch.cs": "マスクの編集(塗った範囲の記録)",
    "Code/Core/Masks/MaskRegionEdit.cs": "マスクの編集",
    "Code/Core/Masks/MaskRegionEdit.ClearAt.cs": "マスクの編集",
    "Code/Core/Masks/MaskRegionEdit.Brush.cs": "マスクの編集",
    "Code/Core/Settings/RecolorSettings.cs": "設定の既定値",
    "Code/Core/Settings/RecolorValueRanges.cs": "設定の範囲（UI のスライダーと同じ。範囲の中の値は丸めで変わらない）",
    "Code/Core/Settings/ZonesJsonDefaults.cs": "設定の既定値",
    "Code/Core/Settings/SelectionDefaults.cs": "設定の既定値（新しく作るゾーンの選び方）",
    # UI・座標・入口
    "Code/Core/Preview/IrocaConsts.cs": "プレビューの表示の上限",
    "Code/Core/Preview/PreviewCoords.cs": "座標の変換（定義どおりの式）",
    "Code/Core/Pipeline/SessionRecolor.cs": "非破壊の入口（設定を写すだけ）",
    "Code/Core/Pipeline/RecolorInput.cs": "色替えの入力の組み立て（設定を写すだけ）",
    "Code/Core/Preview/RecolorPreview.cs": "自動化の比較パネルと指標（出力そのものではない）",
}

KINDS = {"定義", "量子化", "計算", "近似", "設計", "実測", "不明"}
# 選択の段（dev_safe の切除計測で 1 つずつ外して測った単位）。台帳の「段」の欄に使う記号。
STAGES = {
    "BF", "SF", "MS", "DG", "CG", "QS", "CC", "EN", "HP", "HB", "EH", "FF", "CR", "SG", "PS", "PH", "DT",
    "FH", "BE", "RN", "SA", "EV", "NM", "AS", "FC", "HE", "EG", "XS", "TB", "CV", "TC", "LK", "—",
}

_NUM_TYPES = r"(?:float|int|double|long|byte|uint|ulong|short)"
# コメント（/// を含む）・文字列・文字リテラルを空白に置き換える（改行は残して行番号を保つ）。
_STRIP = re.compile(r"//[^\n]*|/\*.*?\*/|@\"(?:\"\"|[^\"])*\"|\$?\"(?:\\.|[^\"\\\n])*\"|'(?:\\.|[^'\\\n])'",
                    re.DOTALL)
_DECL = re.compile(
    r"\b(?:const|static\s+readonly)\s+" + _NUM_TYPES + r"(?:\[\])?\s+([A-Za-z_]\w*\s*=[^;]*);", re.DOTALL)
_FLOAT_LIT = re.compile(r"(?<![\w.])(\d+\.\d+(?:[eE][-+]?\d+)?[fFdDmM]?|\d+[eE][-+]?\d+[fFdDmM]?|\d+[fF])(?![\w.])")
# 名前を付けなくてよい小数: 0・1・2・3・4・0.5・255・256 と、ゼロ割り防止などの ε（1e-4 以下）。
_TRIVIAL = {0.0, 1.0, 2.0, 3.0, 4.0, 0.5, 255.0, 256.0}


def _blank(m: re.Match) -> str:
    return re.sub(r"[^\n]", " ", m.group(0))


def strip_comments(src: str) -> str:
    return _STRIP.sub(_blank, src)


def scope_files() -> list[Path]:
    out: set[Path] = set()
    for root in SCOPE_ROOTS:
        out.update(p for p in (REPO_ROOT / root).rglob("*.cs")
                   if p.relative_to(REPO_ROOT).as_posix() not in SCOPE_EXCLUDE)
    return sorted(out)


def test_scope_exclusions_exist():
    """外したファイルが今もある（移した・消したのに外す一覧が古いままだと、移した先が気づかないうちに対象に入るか、
    一覧が嘘になる）。"""
    missing = sorted(f for f in SCOPE_EXCLUDE if not (REPO_ROOT / f).is_file())
    assert not missing, f"SCOPE_EXCLUDE に書いたファイルがありません（移したなら一覧を直す）: {missing}"


def _rel(p: Path) -> str:
    return p.relative_to(REPO_ROOT).as_posix()


def _split_top(text: str, sep: str = ",") -> list[str]:
    """括弧・波括弧の外の sep で分ける（宣言子の並び `A = 1, B = Max(2, 3)` 用）。"""
    parts, depth, cur = [], 0, []
    for ch in text:
        if ch in "([{":
            depth += 1
        elif ch in ")]}":
            depth -= 1
        if ch == sep and depth == 0:
            parts.append("".join(cur))
            cur = []
        else:
            cur.append(ch)
    parts.append("".join(cur))
    return parts


def _norm(expr: str) -> str:
    return " ".join(expr.split())


def source_constants() -> dict[tuple[str, str], list[str]]:
    """(ファイル, 定数名) → 初期化式（空白を詰めたもの）の並び。

    メソッドの中の局所定数（`const float matchThr = ...;`）も数える。同じ名前の局所定数が 1 つのファイルに
    いくつもあることがあるので、値は並びで持ち、台帳とは値の多重集合で突き合わせる。
    """
    out: dict[tuple[str, str], list[str]] = {}
    for p in scope_files():
        code = strip_comments(p.read_text(encoding="utf-8-sig"))
        for m in _DECL.finditer(code):
            for part in _split_top(m.group(1)):
                name, _, expr = part.partition("=")
                out.setdefault((_rel(p), name.strip()), []).append(_norm(expr))
    return out


def is_trivial_literal(tok: str) -> bool:
    v = float(tok.rstrip("fFdDmM"))
    return v in _TRIVIAL or abs(v) <= 1e-4


def inline_literals(p: Path) -> list[tuple[int, str]]:
    """定数の宣言の外にある、名前の無い小数のリテラル（自明なものを除く）を (行, 字句) で返す。"""
    code = strip_comments(p.read_text(encoding="utf-8-sig"))
    code = _DECL.sub(_blank, code)
    out = []
    for m in _FLOAT_LIT.finditer(code):
        if not is_trivial_literal(m.group(1)):
            out.append((code.count("\n", 0, m.start()) + 1, m.group(1)))
    return out


# ───────────────────────────── 台帳の読み取り ─────────────────────────────

def _cells(line: str) -> list[str]:
    body = line.strip()[1:-1]
    return [c.strip().replace("\\|", "|") for c in re.split(r"(?<!\\)\|", body)]


def _unquote(cell: str) -> str:
    return cell[1:-1] if len(cell) >= 2 and cell[0] == cell[-1] == "`" else cell


def parse_ledger() -> tuple[dict[str, list[dict]], dict[str, int]]:
    """({ファイル: [行]}, {ファイル: 名前の無い小数の数})。同じ名前の行が複数あってよい（局所定数）。"""
    rows: dict[str, list[dict]] = {}
    counts: dict[str, int] = {}
    section = None
    for ln in LEDGER.read_text(encoding="utf-8").splitlines():
        if ln.startswith("## "):
            title = ln[3:].strip().strip("`")
            section = title if title.startswith("Code/") else ("@counts" if "名前の無い小数" in title else None)
            continue
        if section is None or not ln.startswith("|") or set(ln.replace("|", "").strip()) <= set("-: "):
            continue
        cells = _cells(ln)
        if section == "@counts":
            if cells[0] in ("ファイル",):
                continue
            counts[_unquote(cells[0])] = int(cells[1])
            continue
        if cells[0] == "定数":
            continue
        assert len(cells) == 5, f"{section}: 列の数が 5 ではありません: {ln}"
        name, value, kind, stage, basis = cells
        rows.setdefault(section, []).append({
            "name": _unquote(name), "value": _norm(_unquote(value)), "kind": kind, "stage": stage, "basis": basis})
    return rows, counts


def _exact(rows: dict[str, list[dict]], file: str, name: str) -> list[dict]:
    return [r for r in rows.get(file, []) if r["name"] == name]


def _globbed(rows: dict[str, list[dict]], file: str, name: str) -> dict | None:
    for r in rows.get(file, []):
        if "*" in r["name"] and fnmatch.fnmatchcase(name, r["name"]):
            return r
    return None


@pytest.fixture(scope="module")
def ledger():
    assert LEDGER.exists(), f"台帳がありません: {LEDGER}"
    return parse_ledger()


@pytest.fixture(scope="module")
def constants():
    c = source_constants()
    assert sum(len(v) for v in c.values()) > 100, f"定数の抽出が少なすぎます（{len(c)} 個。パーサの退行?）"
    return c


def test_every_constant_is_in_ledger(ledger, constants):
    rows, _ = ledger
    missing = []
    for (f, n), vals in constants.items():
        if _exact(rows, f, n) or _globbed(rows, f, n):
            continue
        missing += [f"{f}: {n} = {v}" for v in vals]
    assert not missing, (
        "台帳（docs/algorithm-constants.md）に無い定数があります:\n  " + "\n  ".join(missing) + "\n"
        "→ そのファイルの節に行を足してください（種類・段・根拠）。手元の被写体で試して選んだ値なら種類は「実測」で、\n"
        "  根拠に何で測ったかを書きます（被写体名は書かない）。足す前に、既存の定数・統計量から導けないかを考えてください。")


def test_ledger_values_match_source(ledger, constants):
    rows, _ = ledger
    wrong = []
    for (f, n), vals in constants.items():
        ex = _exact(rows, f, n)
        if ex and Counter(r["value"] for r in ex) != Counter(vals):
            wrong.append(f"{f}: {n}  台帳 {sorted(r['value'] for r in ex)}  ソース {sorted(vals)}")
    # まとめ行（計測の段の番号など）は値の代わりに「N 個」と書き、当たる定数の数を突き合わせる。
    # 同じ接頭辞の定数を後から足したときに、気づかないうちにまとめ行に含まれないようにするため。
    for f, sec in rows.items():
        for r in sec:
            if "*" not in r["name"]:
                continue
            got = sum(len(v) for (ff, n), v in constants.items()
                      if ff == f and not _exact(rows, f, n) and fnmatch.fnmatchcase(n, r["name"]))
            m = re.fullmatch(r"(\d+) 個", r["value"])
            if not m or int(m.group(1)) != got:
                wrong.append(f"{f}: {r['name']}  台帳 {r['value']!r}  ソース {got} 個（まとめ行の値は「N 個」）")
    assert not wrong, (
        "台帳と値が違う定数があります:\n  " + "\n  ".join(wrong) + "\n"
        "→ 値を変えたなら台帳の値と根拠（測り直した記録）も直してください。")


def test_ledger_has_no_stale_rows(ledger, constants):
    rows, _ = ledger
    stale = []
    for f, sec in rows.items():
        names = [n for (ff, n) in constants if ff == f]
        for r in sec:
            if not any(fnmatch.fnmatchcase(n, r["name"]) for n in names):
                stale.append(f"{f}: {r['name']}")
    assert not stale, (
        "台帳にあってソースに無い定数があります（消した・改名した・ファイルを移した）:\n  " + "\n  ".join(stale))


def test_ledger_kinds_and_stages(ledger):
    rows, _ = ledger
    bad = []
    for f, sec in rows.items():
        for r in sec:
            n = r["name"]
            if r["kind"] not in KINDS:
                bad.append(f"{f}: {n} の種類 {r['kind']!r}（{sorted(KINDS)} のどれか）")
            if r["stage"] not in STAGES:
                bad.append(f"{f}: {n} の段 {r['stage']!r}")
            if not r["basis"]:
                bad.append(f"{f}: {n} の根拠が空")
            if "*" in n and r["kind"] not in ("計算", "定義"):
                bad.append(f"{f}: {n} はまとめ行（*）なので種類は 計算 か 定義 だけ（値を突き合わせないため）")
    assert not bad, "台帳の書き方の誤り:\n  " + "\n  ".join(bad)


def test_unnamed_float_literals_do_not_grow(ledger):
    _, counts = ledger
    diffs = []
    for p in scope_files():
        f = _rel(p)
        lits = inline_literals(p)
        rec = counts.get(f)
        if rec is None:
            diffs.append(f"{f}: 台帳の「名前の無い小数」の表に行がありません（いま {len(lits)} 個）")
        elif len(lits) > rec:
            diffs.append(f"{f}: {rec} → {len(lits)} 個に増えました（例: "
                         + ", ".join(f"{ln} 行 {t}" for ln, t in lits[-5:]) + "）。"
                         "調整した値なら名前を付けて台帳へ載せてください")
        elif len(lits) < rec:
            diffs.append(f"{f}: {rec} → {len(lits)} 個に減りました。台帳の数を {len(lits)} に下げてください")
    stale = sorted(set(counts) - {_rel(p) for p in scope_files()})
    diffs += [f"{f}: 台帳の「名前の無い小数」の表にあるが対象のファイルではありません" for f in stale]
    assert not diffs, "名前の無い小数のリテラルの数が台帳と違います:\n  " + "\n  ".join(diffs)


def _literal_sort_key(tok: str) -> tuple[float, str]:
    return float(tok.rstrip("fFdDmM")), tok


def current_unnamed_values() -> dict[str, list[str]]:
    """{ファイル: 名前の無い小数の字句（書いたとおり。f などの接尾辞も含む）を値の順に並べたもの}。0 個のファイルは載せない。"""
    out = {}
    for p in scope_files():
        toks = sorted((t for _, t in inline_literals(p)), key=_literal_sort_key)
        if toks:
            out[_rel(p)] = toks
    return out


def test_unnamed_float_literal_values_match_record():
    """名前の無い小数の値をファイルごとの多重集合で記録と比べる（数が同じでも、値を変えた・入れ替えたら落ちる）。"""
    assert UNNAMED_VALUES.exists(), f"記録がありません: {UNNAMED_VALUES}"
    recorded = json.loads(UNNAMED_VALUES.read_text(encoding="utf-8"))["files"]
    now = current_unnamed_values()
    assert sum(len(v) for v in now.values()) > 50, "名前の無い小数の抽出が少なすぎます（パーサの退行?）"
    diffs = []
    for f in sorted(set(recorded) | set(now)):
        rec, cur = Counter(recorded.get(f, [])), Counter(now.get(f, []))
        if rec == cur:
            continue
        added = sorted((cur - rec).elements(), key=_literal_sort_key)
        removed = sorted((rec - cur).elements(), key=_literal_sort_key)
        where = [f"{ln} 行 {t}" for ln, t in inline_literals(REPO_ROOT / f)
                 if t in set(added)] if (REPO_ROOT / f).is_file() else []
        diffs.append(f"{f}: 増えた {added or '-'} / 消えた {removed or '-'}"
                     + (f"（{', '.join(where[:5])}）" if where else ""))
    assert not diffs, (
        f"名前の無い小数の値が {UNNAMED_VALUES.name} の記録と違います:\n  " + "\n  ".join(diffs) + "\n"
        "→ 調整した値なら名前を付けて台帳（docs/algorithm-constants.md）へ載せてください。式の都合の値を変えた・\n"
        f"  消しただけなら、{UNNAMED_VALUES.name} の値を直してください（数が変わったなら台帳の数の表も）。")


def write_unnamed_values() -> None:
    doc = {
        "_note": ("名前の無い小数のリテラル(自明なものを除く)の、ファイルごとの値の多重集合。"
                  "test_algorithm_constants.py の test_unnamed_float_literal_values_match_record が"
                  "今のソースと比べる。数は台帳(docs/algorithm-constants.md)の表と同じ。"),
        "files": current_unnamed_values(),
    }
    UNNAMED_VALUES.write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    if "--write-unnamed" in sys.argv[1:]:
        write_unnamed_values()
        print(f"書きました: {UNNAMED_VALUES}")
    else:
        print("使い方: python scripts/source_checks/test_algorithm_constants.py --write-unnamed")
