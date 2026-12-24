"""キー操作（Ctrl+Z など）を書いた UI の文言が、OS に合わせる関数（Localization.Keys）を通っていることを機械検査する。

通し忘れると、Mac で「Ctrl+Z」と案内してしまう（Mac の Unity では Cmd+Z）。Mac で動かさないと気付けない。
C# のソースを読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import re
from pathlib import Path

CODE = Path(__file__).resolve().parents[2] / "Code"
LOCALIZATION = CODE / "Text" / "Localization.cs"
_LITERAL = re.compile(r'"(?:[^"\\\n]|\\.)*"')


def _unwrapped(text: str) -> list[int]:
    bad = []
    for m in _LITERAL.finditer(text):
        if "Ctrl+" not in m.group():
            continue
        body = text[text.rindex("=>", 0, m.start()) + 2:]
        if not body.lstrip().startswith("Keys("):
            bad.append(text.count("\n", 0, m.start()) + 1)
    return bad


def test_shortcut_texts_go_through_keys():
    text = LOCALIZATION.read_text(encoding="utf-8-sig")
    assert text.count("=> Keys(") >= 20, "Keys を通した文言が見つからない（検査の読み方が古い）"
    bad = _unwrapped(text)
    assert not bad, f"Keys(...) で包んでいない、キー操作を書いた文言: Localization.cs の {bad} 行目"


def test_shortcut_texts_live_in_localization():
    # ほかの UI のファイルに直接書くと Keys を通らない（自動化 API の英文は両方の書き方を併記しているので除く）。
    bad = []
    for path in CODE.rglob("*.cs"):
        if path in (LOCALIZATION, CODE / "Text" / "ShortcutText.cs") or "Automation" in path.parts:
            continue
        for n, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
            if not line.lstrip().startswith("//") and any("Ctrl+" in s for s in _LITERAL.findall(line)):
                bad.append(f"{path.relative_to(CODE)}:{n}")
    assert not bad, f"キー操作を書いた文言が Localization.cs の外にある: {bad}"


def test_the_check_finds_an_unwrapped_text():
    assert _unwrapped('string A => Keys(X ? "Ctrl+Z" : "");\nstring B => X ? "a" : "Ctrl+Z";') == [2]
