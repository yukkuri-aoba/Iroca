"""段の台帳（docs/pipeline-stages.md）をソースと突き合わせる。

再着色アルゴリズムの段（選択 S・マスクの契約 M・再着色 R・自動調整 A）は、0.5.0 でも足す・外す・まとめる
変更が続く。台帳が気づかないうちに古くなると、「どの段がなぜあるか」を読む人が嘘を読むことになる。そこで、機械で
取り出せる範囲だけをソースと突き合わせて、次の食い違いで落とす:
  - コードの DebugStages にある名前が、台帳の 7 章の表に無い（段を足した）  → 表に行を足し、該当の節も書く。
  - 台帳の 7 章の表にある名前が、コードの DebugStages に無い（消した・改名した）→ 表と該当の節を直す。
  - 新しい選択の段（MaterialStage）と、台帳の「領域を選ぶ段の順番と、記録の名前」の表が食い違う → 表を直す。
  - 各段の「名前」の行が名指す関数名・ファイル名が、ソースに無い（消した・改名した・移した）→ 台帳を直す。

見ないもの: 行番号（台帳に「ずれたら関数名で探す」とある）、段の役目・きっかけ・テストの記述（意味の判断は人）。
`DebugStages.X` 以外で「名前」の行に書いたコード片のうち、識別子かファイル名として読めるものだけを抽出する
（`Foo*`・`Foo`＝…のような書き方、日本語まじりの文は抽出しない）。抽出できた数が極端に少ないときは、
抽出の退行として落とす（検査が空振りして通るのを防ぐ）。

C# ソースを直接読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import re
from pathlib import Path

import pytest

REPO_ROOT = Path(__file__).resolve().parents[2]
LEDGER = REPO_ROOT / "docs" / "pipeline-stages.md"
DEBUG_CAPTURE = REPO_ROOT / "Code" / "Core" / "Diagnostics" / "IDebugCapture.cs"
MATERIAL_TRACE = REPO_ROOT / "Code" / "Core" / "Selection" / "Material" / "MaterialTrace.cs"
CODE_ROOT = REPO_ROOT / "Code"

_CONST = re.compile(r"public\s+const\s+string\s+([A-Za-z_]\w*)\s*=")
_TICKED = re.compile(r"`([^`\n]+)`")
_IDENT = re.compile(r"[A-Za-z_]\w*")
_FILE = re.compile(r"((?:[A-Za-z_][\w]*/)*[A-Za-z_][\w.]*\.cs)(?::\d+(?:[〜-]\d+)?)?")
# 「名前」の行から抽出した識別子・ファイル名の数の下限（今は 135。大きく減ったら抽出の退行）。
MIN_REFS = 80


def debug_stage_names() -> list[str]:
    text = DEBUG_CAPTURE.read_text(encoding="utf-8-sig")
    body = text[text.index("class DebugStages"):]
    return _CONST.findall(body)


def material_stage_names() -> list[str]:
    text = MATERIAL_TRACE.read_text(encoding="utf-8-sig")
    body = text[text.index("enum MaterialStage"):]
    return [n for n in re.findall(r"^\s*([A-Z]\w*)\s*=\s*\d+,", body[:body.index("}")], re.M) if n != "None"]


def ledger_material_stages() -> dict[str, list[str]]:
    """「記録の名前」の表の、記録の名前 → 関数の名前。"""
    rows, on = {}, False
    for ln in LEDGER.read_text(encoding="utf-8").splitlines():
        cells = [c.strip() for c in ln.strip().strip("|").split("|")] if ln.strip().startswith("|") else []
        if cells[:2] == ["記録の名前", "関数"]:
            on = True
        elif on and not cells:
            break
        elif on and not set(cells[0]) <= {"-"}:
            rows[cells[0].strip("`")] = _TICKED.findall(cells[1])
    return rows


def _section_lines(title_prefix: str) -> list[str]:
    """`## <title_prefix>...` の節の中の行（次の `## ` まで）。"""
    lines = LEDGER.read_text(encoding="utf-8").splitlines()
    out, on = [], False
    for ln in lines:
        if ln.startswith("## "):
            on = ln[3:].strip().startswith(title_prefix)
            continue
        if on:
            out.append(ln)
    return out


def ledger_debug_stage_names() -> list[str]:
    """7 章の表の 1 列目（`Name`）。"""
    names = []
    for ln in _section_lines("7."):
        if not ln.startswith("|"):
            continue
        cell = ln.strip().strip("|").split("|")[0].strip()
        m = re.fullmatch(r"`([A-Za-z_]\w*)`", cell)
        if m and m.group(1) != "DebugStages":  # 見出し行
            names.append(m.group(1))
    return names


def name_lines() -> list[tuple[str, str]]:
    """(節の見出し, 「名前」の項目の本文)。「名前」の項目は `- **名前**:` から次の `- **` までで、継ぎ足しの行を含む。"""
    out = []
    heading, buf = None, None
    for ln in LEDGER.read_text(encoding="utf-8").splitlines():
        if ln.startswith("### ") or ln.startswith("## "):
            if buf is not None:
                out.append((heading, " ".join(buf)))
            heading, buf = ln.lstrip("# ").strip(), None
            continue
        if ln.startswith("- **名前**"):
            if buf is not None:
                out.append((heading, " ".join(buf)))
            buf = [ln]
        elif buf is not None:
            if ln.startswith("- **") or not ln.strip():
                out.append((heading, " ".join(buf)))
                buf = None
            else:
                buf.append(ln.strip())
    if buf is not None:
        out.append((heading, " ".join(buf)))
    return out


def referenced_names() -> list[tuple[str, str, str]]:
    """(節, 種類 'file'|'ident', 名前)。判定できない書き方は抽出しない。"""
    refs = []
    for heading, text in name_lines():
        for tok in _TICKED.findall(text):
            tok = tok.strip()
            if tok.startswith("DebugStages.") or "*" in tok or " " in tok:
                continue
            fm = _FILE.fullmatch(tok)
            if fm:
                refs.append((heading, "file", fm.group(1)))
                continue
            # `Class.Method` は最後の識別子（メソッド名）を見る。`Foo(` などの呼び出し形・日本語まじりは抽出しない。
            parts = tok.split(".")
            if all(_IDENT.fullmatch(p) for p in parts):
                refs.append((heading, "ident", parts[-1]))
    return refs


@pytest.fixture(scope="module")
def code_text() -> str:
    return "\n".join(p.read_text(encoding="utf-8-sig") for p in sorted(CODE_ROOT.rglob("*.cs")))


@pytest.fixture(scope="module")
def code_files() -> list[str]:
    return [p.relative_to(REPO_ROOT).as_posix() for p in CODE_ROOT.rglob("*.cs")]


def test_ledger_exists():
    assert LEDGER.exists(), f"台帳がありません: {LEDGER}"
    assert DEBUG_CAPTURE.exists(), f"DebugStages の定義がありません: {DEBUG_CAPTURE}"


def test_debug_stages_extracted():
    names = debug_stage_names()
    assert len(names) >= 15, f"DebugStages の名前の抽出が少なすぎます（{len(names)} 個。パーサの退行?）"
    assert len(ledger_debug_stage_names()) >= 15, "台帳 7 章の表の抽出が少なすぎます（表の書き方を変えた?）"


def test_material_stages_match_ledger(code_text):
    code, ledger = material_stage_names(), ledger_material_stages()
    assert len(code) >= 14, f"MaterialStage の名前の抽出が少なすぎます（{code}。パーサの退行?）"
    assert set(code) == set(ledger), (
        f"新しい選択の段と、台帳（docs/pipeline-stages.md の S-T5）の表が食い違います: コードだけ {sorted(set(code) - set(ledger))}・"
        f"台帳だけ {sorted(set(ledger) - set(code))}")
    lost = [f"{stage}: {fn}" for stage, fns in ledger.items() for fn in fns if not re.search(rf"\b{fn}\(", code_text)]
    assert not lost and all(ledger.values()), f"表にある関数がソースにありません: {lost}"


def test_every_material_stage_is_ended():
    """どの段も、終わりに EndStage を呼ぶ（呼ばないと、記録の書き忘れを別の段のせいにする）。"""
    src = "\n".join(p.read_text(encoding="utf-8-sig") for p in sorted((CODE_ROOT / "Core" / "Selection").rglob("*.cs")))
    ended = set(re.findall(r"EndStage\(MaterialStage\.(\w+)", src))
    assert set(material_stage_names()) == ended, f"EndStage を呼んでいない段: {sorted(set(material_stage_names()) - ended)}"


def test_code_debug_stages_are_in_ledger():
    missing = sorted(set(debug_stage_names()) - set(ledger_debug_stage_names()))
    assert not missing, (
        "コードの DebugStages にあるが、台帳（docs/pipeline-stages.md）の 7 章の表に無い名前があります:\n  "
        + "\n  ".join(missing) + "\n"
        "→ 段を足したなら、7 章の表に行を足し、該当の節（名前・何を・なぜ・テスト・定数・前後）も書いてください。")


def test_ledger_debug_stages_are_in_code():
    stale = sorted(set(ledger_debug_stage_names()) - set(debug_stage_names()))
    assert not stale, (
        "台帳の 7 章の表にあるが、コードの DebugStages（Code/Core/Diagnostics/IDebugCapture.cs）に無い名前があります:\n  "
        + "\n  ".join(stale) + "\n"
        "→ 段を消した・改名したなら、7 章の表と該当の節を直してください（コードが正）。")


def test_ledger_debug_stages_have_no_duplicates():
    names = ledger_debug_stage_names()
    dup = sorted({n for n in names if names.count(n) > 1})
    assert not dup, f"台帳 7 章の表に同じ名前の行が重複しています: {dup}"


def test_stage_name_lines_refer_to_existing_source(code_text, code_files):
    refs = referenced_names()
    assert len(refs) >= MIN_REFS, (
        f"台帳の「名前」の行から拾えた関数名・ファイル名が少なすぎます（{len(refs)} 個。下限 {MIN_REFS}）。"
        "抽出の退行か、台帳の書き方を変えた?")
    missing = []
    for heading, kind, name in refs:
        if kind == "file":
            if "/" in name:
                ok = (REPO_ROOT / name).is_file()
            else:
                # 台帳は `ZoneAutoTuner.Tolerance.cs` を `Tolerance.cs` と略すことがある（同じ段の前の行に正式名）。
                ok = any(f.endswith(("/" + name, "." + name)) for f in code_files)
        else:
            ok = re.search(r"\b" + re.escape(name) + r"\b", code_text) is not None
        if not ok:
            missing.append(f"{heading}: {name}")
    assert not missing, (
        "台帳の「名前」の行に書いた関数名・ファイルが、ソース（Code/）に見つかりません:\n  " + "\n  ".join(missing) + "\n"
        "→ 改名した・移した・消したなら、台帳（docs/pipeline-stages.md）の該当の節を直してください（コードが正。\n"
        "  段そのものが無くなったなら、節ごと整理して 7 章の表も直す）。行番号は見ていません。")
