"""Code/Core の中のフォルダどうしの依存の向きを、許可表で機械検査する。

層の検査（test_layer_dependencies.py）は Core を 1 つの層と見るので、Core の中の向きは見えない。再着色のアルゴリズムは
`PixelProcessor` という 1 つの partial クラスで、選択・再着色・ぼかしなどのフォルダに分かれている。型は 1 つなので、
選択の段が再着色の private な定数を読んでも、コンパイラも型の名前で見る検査も気づかない。そこで、フォルダに分かれた
partial の型は、直下のメンバー（定数・メソッド・入れ子の型）を宣言したフォルダを調べ、メンバーの名前を書いた所を依存として数える。

守りたい向き（docs/architecture.md の 2.1）:
  - 選択（Selection）は再着色（Recolor）を知らない。境目は `SelectionResult`。両方が読む境の定数は Pipeline に置く。
  - 選択・再着色は、自動調整（AutoTune）と操作の規則（Editing）を知らない。
  - 新しい選択の中は、領域の地図（Regions）→ 素材の地図（Material）→ 決める段（Decision）の順に積む。旧い選択（Selection の直下）は
    新しい選択を知らない。
  - 値（Settings）・画素の道具（Foundation・Memory・Color）は、処理の段を知らない。

Pipeline は両方向の相手を持つ: 段が共有する入れ物（RunContext・ZoneState など）と定数を置く所で、段を順に呼ぶ所でもある。
なので「段 → Pipeline」と「Pipeline → 段」の両方を許す（Pipeline が呼び出しのどちらの側かまでは見ない）。

見分け方の限り: ドットの後ろの名前は、型の名前が前にあるとき（`PixelProcessor.X`）だけ数える。インスタンスのメンバー（`zone.X`）・
拡張メソッドは見えない。ローカル変数がほかのフォルダのメンバーと同じ名前だと、依存と読み違える。

C# ソースを直接読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import re
from collections import defaultdict
from functools import lru_cache
from pathlib import Path

from test_layer_dependencies import _IDENT, _strip, top_level_types

REPO_ROOT = Path(__file__).resolve().parents[2]
CORE_DIR = REPO_ROOT / "Code" / "Core"

# 中を分けて見る小フォルダ
SPLIT_FOLDERS = {"Selection/Regions", "Selection/Material", "Selection/Decision"}

_BASE = {"Foundation", "Memory"}
_VALUES = _BASE | {"Color", "Diagnostics", "Settings", "Masks", "Filters", "Preview"}
_NEW_SELECTION = {"Selection/Regions", "Selection/Material", "Selection/Decision"}
_SELECTION = _NEW_SELECTION | {"Selection"}
# フォルダ → そのフォルダのコードが使ってよいほかのフォルダ。今使っているかではなく、積む順番で決める
ALLOWED: dict[str, set[str]] = {
    "Foundation": {"Memory"},
    "Memory": {"Foundation"},
    "Diagnostics": _BASE,
    "Color": _BASE | {"Diagnostics", "Pipeline"},
    "Settings": _BASE | {"Color"},
    "Uv": _BASE,
    "Preview": _BASE,
    "Filters": _BASE | {"Pipeline"},
    "Masks": _BASE | {"Color", "Diagnostics", "Settings", "Pipeline"},
    "Selection/Regions": _BASE | {"Color", "Diagnostics"},
    "Selection/Material": _BASE | {"Color", "Diagnostics", "Settings", "Preview", "Selection/Regions"},
    "Selection/Decision": _VALUES | _SELECTION | {"Pipeline"},
    "Selection": _VALUES | {"Pipeline"},          # 色の近さで選ぶ旧い選択とキャッシュ。新しい選択を知らない
    "Recolor": _VALUES | _SELECTION | {"Pipeline"},
    "Pipeline": _VALUES | _SELECTION | {"Recolor"},
    "AutoTune": _VALUES | _SELECTION | {"Pipeline"},
    "Editing": _VALUES | _SELECTION | {"Pipeline", "Recolor", "AutoTune", "Uv"},
    "(root)": set(),
}

# 許可表に無い向きのうち、理由があって残しているもの: (使う側, 名前) → 理由。使わなくなったら消す（残すと落ちる）
EXCEPTIONS: dict[tuple[str, str], str] = {
    ("Foundation", "ClearPaletteCache"): "使っていないメモリを返す窓口（CoreMemory）が、色の表の控えも手放す",
    ("Color", "SelectionCache"): "原本のハッシュを引く・覚える先として受け取る（全画素のハッシュを 1 回で済ませる）",
    ("Masks", "SelectionCache"): "選択の後ろの矩形の型（SelectionCache.PostBox）を受け取る",
    ("Settings", "MaskState"): "セッションの保存形式（IrocaSessionState）が、マスクの保存形式を 1 つの欄に持つ",
    ("Diagnostics", "MaterialTrace"): "診断の差し込み口（IDebugCapture）が、領域ごとの追跡を受け取る",
    ("Recolor", "ZoneAutoTuner"): "自動調整が決める模様保持の式（ValueBlendFor）を 1 つだけ使う。その値を掛けた後の陰影が元と同じ強さになる増幅率を求めるため",
}

# フォルダをまたいで宣言している partial の型 → 型そのものの置き場（メンバーを書かない参照は、ここへの依存と数える）
HOME = {"PixelProcessor": "Pipeline", "ColorZone": "Settings"}

_NOT_NAMES = {
    "public", "internal", "private", "protected", "static", "const", "readonly", "unsafe", "volatile", "sealed", "partial",
    "extern", "new", "async", "ref", "out", "in", "override", "abstract", "virtual", "fixed", "event", "delegate", "where"}


def _balanced(text: str, opening: str, closing: str, keep: str) -> str:
    """対になったかっこの中身を消し、keep に置き換える。"""
    out, depth = [], 0
    for ch in text:
        if ch == opening:
            depth += 1
            if depth == 1:
                out.append(keep)
        elif ch == closing and depth:
            depth -= 1
        elif not depth:
            out.append(ch)
    return "".join(out)


def _declared(head: str) -> set[str]:
    """メンバー 1 つの宣言の頭（`{`・`;` の手前まで）から、宣言している名前。"""
    head = re.sub(r"^\s*#.*$", "", head, flags=re.MULTILINE)
    head = head.split("=>")[0]
    head = _balanced(head, "[", "]", "")                       # 属性・配列
    m = re.search(r"\b(?:class|struct|interface|enum)\s+(\w+)", head)
    if m:
        return {m.group(1)}
    head = _balanced(head, "(", ")", "()")                     # 引数・タプル・式の中のカンマを消す
    parts = [p.split("=")[0] for p in _drop_generics(head).split(",")]
    method = [n for n in re.findall(r"(\w+)\s*\(\)", parts[0]) if n not in _NOT_NAMES]
    if method:
        return {method[0]}
    names = set()
    for i, part in enumerate(parts):
        words = [w for w in re.findall(r"[A-Za-z_]\w*", part) if w not in _NOT_NAMES]
        # 1 つ目は「型 名前」、2 つ目からは「名前」だけ
        if len(words) >= (2 if i == 0 and "()" not in part else 1):
            names.add(words[-1])
    return names


def _drop_generics(text: str) -> str:
    """型引数を消す（`A<B, C>` → `A`）。入れ子は内側から。"""
    while True:
        shorter = re.sub(r"(?<=\w)\s*<[\w\s,.?*()]*>", "", text)
        if shorter == text:
            return text
        text = shorter


def members(code: str, type_name: str) -> set[str]:
    """partial の型 type_name の直下で宣言しているメンバーの名前。code はコメントを除いたもの。"""
    found: set[str] = set()
    for m in re.finditer(r"\b(?:class|struct)\s+" + type_name + r"\b[^{;]*\{", code):
        depth, last, i = 1, m.end(), m.end()
        while depth and i < len(code):
            ch = code[i]
            if ch in "{;" and depth == 1:
                found |= _declared(code[last:i])
            if ch in "{};":
                depth += {"{": 1, "}": -1, ";": 0}[ch]
                last = i + 1
            i += 1
    return found


def folder_of(path: Path) -> str:
    parts = path.relative_to(CORE_DIR).parts[:-1]
    if not parts:
        return "(root)"
    two = "/".join(parts[:2])
    return two if two in SPLIT_FOLDERS else parts[0]


@lru_cache(maxsize=1)
def _analyze():
    """(フォルダをまたぐ partial の型, メンバー → フォルダ, 依存 (使う側, 使われる側, 名前) → ファイル)"""
    sources = {p: _strip(p.read_text(encoding="utf-8-sig")) for p in sorted(CORE_DIR.rglob("*.cs"))}
    types: dict[str, set[str]] = defaultdict(set)
    for p, code in sources.items():
        for name in top_level_types(code):
            types[name].add(folder_of(p))
    split = {name for name, folders in types.items() if len(folders) > 1}
    owner: dict[str, dict[str, set[str]]] = {}
    for t in split:
        owner[t] = defaultdict(set)
        for p, code in sources.items():
            for name in members(code, t):
                owner[t][name].add(folder_of(p))

    uses: dict[tuple[str, str, str], set[str]] = defaultdict(set)

    def use(path: Path, folders: set[str], name: str) -> None:
        user = folder_of(path)
        if user not in folders:
            for f in folders:
                uses[(user, f, name)].add(path.name)

    for p, code in sources.items():
        for name in set(_IDENT.findall(code)) & set(types) - split:
            use(p, types[name], name)
        for t in split:
            inside = re.search(r"\bpartial\s+(?:class|struct)\s+" + t + r"\b", code) is not None
            for m in re.finditer(r"(?<![\w.])" + t + r"\b(?:\s*\.\s*(\w+))?", code):
                folders = owner[t].get(m.group(1) or "")
                if folders:
                    use(p, folders, m.group(1))
                elif not inside:
                    use(p, {HOME.get(t, "?")}, t)
            if inside:
                for name in set(re.findall(r"(?<![\w.])([A-Za-z_]\w*)", code)) & set(owner[t]):
                    use(p, owner[t][name], name)
    return split, owner, dict(uses)


def test_detector():
    """見分け方が壊れて空一致で通ることがないよう、既知の入力で確かめる。"""
    code = _strip(
        "namespace Iroca {\n"
        "  internal static unsafe partial class Pp {\n"
        "    private const float A = 0.5f, B = 2f;   // コメントの C = 3f\n"
        "    [ThreadStatic] private static float[] s_pool;\n"
        "    private static readonly Dictionary<int, List<string>> Map = new Dictionary<int, List<string>> { { 1, null } };\n"
        "    internal static (int x, int y) Pair(int a, float b = 1f) { int local = 0; return (a, local); }\n"
        "    private static T Generic<T>(T v) where T : struct { return v; }\n"
        "    private static bool Short(int v) => v == 0;\n"
        "    internal static int Prop { get; private set; } = 3;\n"
        "    private delegate void Done(int x, int y);\n"
        "    internal sealed class Inner { private int _hidden; internal void Method() { } }\n"
        "    private enum Kind { One, Two }\n"
        "  }\n"
        "  internal static class Other { internal static int NotMine; }\n"
        "}\n")
    assert members(code, "Pp") == {"A", "B", "s_pool", "Map", "Pair", "Generic", "Short", "Prop", "Done", "Inner", "Kind"}


def test_members_are_collected():
    """読み方が壊れてメンバーが集まらないと、空一致で通ってしまう。"""
    split, owner, _ = _analyze()
    assert split == set(HOME), f"フォルダをまたぐ型が HOME と違います: {sorted(split)}"
    assert len(owner["PixelProcessor"]) >= 300, len(owner["PixelProcessor"])
    # それぞれの置き場が分かっている名前（動かしたらここも直す）
    for name, folder in {"RunSelection": "Selection", "ComposeStage": "Recolor", "GaussianBlur": "Filters",
                         "RunContext": "Pipeline", "MaterialScene": "Selection/Decision", "RecolorMinStrength": "Pipeline"}.items():
        assert owner["PixelProcessor"][name] == {folder}, (name, owner["PixelProcessor"][name])


def test_every_folder_is_in_the_table():
    """フォルダを足したら許可表にも足す。"""
    folders = {folder_of(p) for p in CORE_DIR.rglob("*.cs")}
    assert folders == set(ALLOWED), f"許可表と違うフォルダ: {sorted(folders ^ set(ALLOWED))}"


def test_no_new_reverse_dependencies():
    """許可表に無い向きの参照が無いこと（理由を書いた EXCEPTIONS を除く）。"""
    _, _, uses = _analyze()
    bad = {k: v for k, v in uses.items() if k[1] not in ALLOWED[k[0]] and (k[0], k[2]) not in EXCEPTIONS}
    assert not bad, (
        "Core の中で、許可されていない向きの依存があります（使う側 → 使われる側: 名前 [ファイル]）:\n"
        + "\n".join(f"  {a} → {b}: {name} [{', '.join(sorted(files))}]" for (a, b, name), files in sorted(bad.items()))
        + "\n  両方の段が読む定数・型は、先に動く段か Pipeline へ宣言を移す（docs/architecture.md の 2.1）。")


def test_exceptions_are_still_used():
    """例外は、無くなったら一覧からも消す（一覧が増えたまま残らないように）。"""
    _, _, uses = _analyze()
    live = {(a, name) for (a, b, name) in uses if b not in ALLOWED[a]}
    stale = sorted(set(EXCEPTIONS) - live)
    assert not stale, f"もう使っていない例外です。EXCEPTIONS から消してください: {stale}"
