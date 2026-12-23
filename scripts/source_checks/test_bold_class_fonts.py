"""太字のクラスが、太字用のフォントと一緒に付けられていることを機械検査する。

Unity 2022.3 の UI Toolkit は、代替のフォントから引いた日本語の字を、太さを区別せずに主のフォントへ覚える(UUM-74353)。
そのため太字の要素は主のフォントを分ける。Windows では IrocaFonts.AddBoldClass がインラインで、Mac・Linux では
iroca-window.uss の末尾の規則が分ける。片方に足し忘れると、ウィンドウを開く順によって日本語の字の太さが取り違う
(撮影で見ないと気付けない)。

C# と USS のソースを読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import re
from pathlib import Path

UI_DIR = Path(__file__).resolve().parents[2] / "Code" / "UI"
USS = UI_DIR / "Uss" / "iroca-window.uss"


def _rules() -> list[tuple[set[str], str]]:
    text = re.sub(r"/\*.*?\*/", "", USS.read_text(encoding="utf-8"), flags=re.S)
    rules = []
    for selectors, body in re.findall(r"([^{}]+)\{([^}]*)\}", text):
        # 「.block.element」のように重ねた選択子は、最後のクラスが対象。
        rules.append(({s.strip().split(".")[-1] for s in selectors.split(",")}, body))
    return rules


def _added_classes(method: str) -> set[str]:
    added = set()
    for path in UI_DIR.rglob("*.cs"):
        text = path.read_text(encoding="utf-8-sig")
        prefix = re.search(r'const string UssClass\s*=\s*"([^"]+)"', text)
        for ref, literal in re.findall(method + r'\((UssClass \+ )?"([^"]+)"\)', text):
            if ref:
                assert prefix, f"{path.name}: UssClass の定義が見つからない"
                literal = prefix.group(1) + literal
            added.add(literal)
    return added


def _bold() -> set[str]:
    return set().union(*(s for s, body in _rules() if re.search(r"-unity-font-style:\s*bold", body)))


def test_bold_classes_are_listed_in_the_font_rule():
    fonts = set().union(*(s for s, body in _rules() if "-unity-font-definition" in body))
    assert fonts, "太字のフォントを分ける規則が USS に見つからない"
    assert _bold() == fonts, "太字の規則と、末尾の「主のフォントを分ける」規則のクラスが食い違う"


def test_bold_classes_are_added_with_bold_font():
    bold = _bold()
    with_font = _added_classes("AddBoldClass")
    assert bold - with_font == set(), "AddBoldClass で付けていない太字のクラス"
    assert bold & _added_classes("AddToClassList") == set(), "AddToClassList で付けている太字のクラス"
