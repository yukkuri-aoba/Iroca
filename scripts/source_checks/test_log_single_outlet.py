"""Console へのログの出口が `Code/Infra/IrocaLog.cs` だけであることを機械検査する（docs/architecture.md の 3.2）。

接頭辞 `[Iroca]`・表示言語・詳しさ（ふだんは利用者が読む文だけ）は IrocaLog が決める。ほかの所が `Debug.Log` を直に呼ぶと、
利用者の Console に内部の英文やスタックトレースが出る。Core は IrocaLog を参照できないので、`CoreLog` の差し込み口へ渡す。

コメントと文字列は除いてから見る。C# ソースを直接読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import re
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
CODE_DIR = REPO_ROOT / "Code"
OUTLET = "Code/Infra/IrocaLog.cs"

# 行コメント / ブロックコメント / 文字列・文字リテラル（test_core_no_editor_dependency.py と同じ考え方）。
_COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/|\"(?:\\.|[^\"\\\n])*\"|'(?:\\.|[^'\\\n])'", re.DOTALL)
# Debug.Log・LogWarning・LogError・LogException・LogFormat など（`UnityEngine.Debug.Log` と、引数なしで渡す形も含む）。
_LOG_CALL = re.compile(r"\bDebug\s*\.\s*Log\w*")


def _log_calls(src: str) -> list[tuple[int, str]]:
    """コードとしての Debug.Log 系の参照を (行番号, その行の内容) で返す。"""
    code = _COMMENT.sub(lambda m: "\n" * m.group().count("\n") or " ", src)
    lines = code.splitlines()
    hits = []
    for m in _LOG_CALL.finditer(code):
        line_no = code.count("\n", 0, m.start()) + 1
        hits.append((line_no, lines[line_no - 1].strip()))
    return hits


def test_detector_finds_calls_and_ignores_comments():
    """検出器が壊れて空一致で通ることがないよう、既知の入力で確かめる。"""
    src = (
        "Debug.Log(\"a\");\n"
        "UnityEngine.Debug.LogWarning(x);\n"
        "catch (Exception e) { Debug.LogException(e); }\n"
        "Action<object> log = Debug.Log;\n"
        "// Debug.Log はここでは数えない\n"
        "/// <summary>Debug.LogError</summary>\n"
        "var s = \"Debug.Log(\";\n"
        "IrocaLog.Info(x); MaskSuggestPerf.Log(y);\n"
    )
    assert [line for line, _ in _log_calls(src)] == [1, 2, 3, 4]


def test_only_iroca_log_writes_to_console():
    files = sorted(CODE_DIR.rglob("*.cs"))
    # 回帰の前提。パスが変わると空一致で通ってしまう。出口そのものは検出できるはず。
    assert len(files) >= 100, f"Code の .cs の列挙が異常です({len(files)} 件)"
    assert _log_calls((REPO_ROOT / OUTLET).read_text(encoding="utf-8-sig")), "IrocaLog の呼び出しが見つからない（検査の読み方が古い）"

    offenders = []
    for path in files:
        rel = path.relative_to(REPO_ROOT).as_posix()
        if rel == OUTLET:
            continue
        for line_no, text in _log_calls(path.read_text(encoding="utf-8-sig")):
            offenders.append(f"  {rel}:{line_no}: {text}")
    assert not offenders, (
        "Console へ直に出している所があります:\n"
        + "\n".join(offenders)
        + "\n  IrocaLog（Core は CoreLog）を通し、文は LogText か Localization に置くこと。")
