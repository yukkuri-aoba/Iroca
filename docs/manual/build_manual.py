"""docs/manual/src の原稿から、HTML マニュアル（ページと、そこから読む CSS・JS・書体・画像・動画）を作る。

原稿は章ごとの HTML 断片（src/<言語>/NN-<章ID>.html）。出力はフォルダ 1 つで、index.html と
manual.css・manual.js、原稿が参照する素材の写し（fonts/・img/・clips/）が入る。
配るのは GitHub Pages のオンライン版だけ（scripts/pages/build_site.py が同じものを manual/ に載せる）。

    .venv\\Scripts\\python.exe docs/manual/build_manual.py              # -> docs/manual/dist/（index.html をダブルクリックで確認）
    .venv\\Scripts\\python.exe docs/manual/build_manual.py --out x      # 出力先のフォルダを指定
    .venv\\Scripts\\python.exe docs/manual/build_manual.py --watch      # プレビュー（保存するたびに組み立て直して読み直す）

標準ライブラリだけで動く（Pages の CI でも手元と同じ出力になるように）。
同じ原稿からは毎回同じバイト列を出す（作り直しても差分が出ないように）。CSS・JS・素材の URL には
中身のハッシュを付ける（?v=…）ので、作り直したページを開いたときにブラウザの古いキャッシュが混ざらない。

原稿の書き方は docs/manual/README.md。画像素材は build_assets.py が作る。
"""
from __future__ import annotations

import argparse
import hashlib
import html
import json
import re
import shutil
import struct
import sys
from dataclasses import dataclass, field
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
MANUAL = ROOT / "docs" / "manual"
SRC = MANUAL / "src"
DEFAULT_OUT = MANUAL / "dist"

# 言語の並び。先頭が既定（id を実際に持つ側）。原稿フォルダがある言語だけを載せる。
LANG_ORDER = ("ja", "en")

# 載せてよい素材の形式
ASSET_SUFFIXES = (".webp", ".png", ".jpg", ".jpeg", ".mp4", ".webm", ".woff2")

# 出力のページに入れる目印。出力先にこの目印の無い index.html があれば、別物とみて消さずに止める。
GENERATOR = "Iroca docs/manual/build_manual.py"

# 書体は宣伝画像（dev_safe/promo/booth_iroca）の和文と同じ M PLUS Rounded 1c（2026-12-05 まで Noto Sans JP、
# 2026-10-17 まで Zen Maru Gothic）。原稿に出る字だけに絞った WOFF2 を build_fonts.py が作る。
FONTS = MANUAL / "fonts"
FONT_WEIGHTS = {500: "Medium", 700: "Bold", 800: "ExtraBold"}   # 本文 / 強調と小さな札 / 見出し（配布元の太さごとの TTF の名前）
FONT_FAMILY, FONT_FILE = "M PLUS Rounded 1c", "mplus-rounded-1c"

# ロゴ（小文字の iroca）。書体 OTADESIGN Rounded は配布できないので、build_fonts.py が字形をパスにした SVG を作り、ページに埋め込む。
LOGO_SVG = MANUAL / "img" / "brand" / "iroca.svg"
LOGO_DROP = 26     # 表紙のロゴの墨の落とし（字の大きさ 1000 に対して。宣伝画像の表紙 make_iroca.py の big_logo と同じ割合）


# ── 書体 ─────────────────────────────────────────────────────────

def manual_chars() -> set[str]:
    """マニュアルに出うる字（原稿・外枠・JS の文言・実演の文言）。フォントの部分集合はこれを覆う。"""
    text = "".join(html.unescape(p.read_text(encoding="utf-8"))
                   for p in [*sorted(SRC.glob("*/*.html")), SRC / "page.html", SRC / "manual.js"])
    text += json.dumps(json.loads((SRC / "demos.json").read_text(encoding="utf-8")), ensure_ascii=False)
    return {c for c in text if not c.isspace()}


def font_chars() -> set[str]:
    p = FONTS / "chars.txt"
    return set(p.read_text(encoding="utf-8")) - {"\n"} if p.is_file() else set()


def font_urls() -> list[str]:
    """書体の URL（FONT_WEIGHTS の順）。原稿の字がすべて部分集合にあることを確かめてから載せる。"""
    missing = "".join(sorted(manual_chars() - font_chars()))
    if missing:
        raise SystemExit(f"マニュアルの字がフォントの部分集合にありません: {missing}\n"
                         "  .venv\\Scripts\\python.exe docs/manual/build_fonts.py で作り直してください")
    return [asset_url(f"fonts/{FONT_FILE}-{weight}.woff2") for weight in FONT_WEIGHTS]


def font_css(urls: list[str]) -> str:
    rules = [(f'@font-face {{ font-family: "{FONT_FAMILY}"; font-style: normal; '
              f'font-weight: {weight}; font-display: swap; src: url({url}) format("woff2"); }}')
             for weight, url in zip(FONT_WEIGHTS, urls)]
    return ("/* M PLUS Rounded 1c — Copyright 2016 The Rounded M+ Project Authors."
            " SIL Open Font License 1.1"
            " (https://openfontlicense.org). マニュアルに出る字だけに絞っている。 */\n"
            + "\n".join(rules))


# ── ロゴ ─────────────────────────────────────────────────────────

def logo_parts() -> tuple[str, str]:
    """ロゴの SVG の viewBox とパス。"""
    s = LOGO_SVG.read_text(encoding="utf-8") if LOGO_SVG.is_file() else ""
    vb, d = re.search(r'viewBox="([^"]+)"', s), re.search(r' d="([^"]+)"', s)
    if not (vb and d):
        raise SystemExit(f"ロゴの SVG を読めません: {LOGO_SVG.relative_to(ROOT)}（build_fonts.py --logo で作り直してください）")
    return vb.group(1), d.group(1)


def logo_svg(cls: str) -> str:
    """墨 1 色のロゴ（塗りは文字の色。暗い表示では紙の色になる）。"""
    vb, d = logo_parts()
    return (f'<svg class="{cls}" viewBox="{vb}" aria-hidden="true" focusable="false">'
            f'<path fill="currentColor" d="{d}"/></svg>')


def logo_big() -> str:
    """表紙のロゴ。宣伝画像の表紙と同じ、白い字に右下へ墨の平らな落とし。"""
    vb, d = logo_parts()
    x, y, w, h = (float(v) for v in vb.split())
    return (f'<svg class="logo-big" viewBox="{x:g} {y:g} {w + LOGO_DROP:g} {h + LOGO_DROP:g}"'
            ' aria-hidden="true" focusable="false">'
            f'<path fill="#1d1d1f" transform="translate({LOGO_DROP} {LOGO_DROP})" d="{d}"/>'
            f'<path fill="#fff" d="{d}"/></svg>')


# ── 素材 ─────────────────────────────────────────────────────────

# 参照された素材（docs/manual からの相対パス -> 中身）。出力にはこれだけを写す。
ASSETS: dict[str, bytes] = {}


def asset_path(rel: str) -> Path:
    p = (MANUAL / rel).resolve()
    if MANUAL.resolve() not in p.parents:
        raise SystemExit(f"docs/manual の外は参照できません: {rel}")
    if not p.is_file():
        raise SystemExit(f"素材がありません: {rel}")
    return p


def versioned(rel: str, data: bytes) -> str:
    """中身のハッシュを付けた URL。中身が変われば URL も変わる。"""
    return f"{rel}?v={hashlib.sha256(data).hexdigest()[:10]}"


def asset_url(rel: str) -> str:
    """素材を出力に載せ、ページから参照する URL を返す。"""
    if rel not in ASSETS:
        p = asset_path(rel)
        if p.suffix.lower() not in ASSET_SUFFIXES:
            raise SystemExit(f"載せられない形式です: {rel}")
        ASSETS[rel] = p.read_bytes()
    return versioned(rel, ASSETS[rel])


def image_size(rel: str) -> tuple[int, int] | None:
    """WebP / PNG の実寸を読む（Pillow に頼らない）。"""
    b = asset_path(rel).read_bytes()[:64]
    if b[:4] == b"RIFF" and b[8:12] == b"WEBP":
        kind = b[12:16]
        if kind == b"VP8 ":
            w, h = struct.unpack("<HH", b[26:30])
            return w & 0x3FFF, h & 0x3FFF
        if kind == b"VP8L":
            bits = int.from_bytes(b[21:25], "little")
            return (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1
        if kind == b"VP8X":
            return int.from_bytes(b[24:27], "little") + 1, int.from_bytes(b[27:30], "little") + 1
    if b[:8] == b"\x89PNG\r\n\x1a\n":
        return struct.unpack(">II", b[16:24])
    return None


def video_size(rel: str) -> tuple[int, int] | None:
    """MP4 の映像トラックの表示寸法（tkhd の width / height）を読む。"""
    data = asset_path(rel).read_bytes()
    pos = 0
    while True:
        i = data.find(b"tkhd", pos)
        if i < 0:
            return None
        ver = data[i + 4]
        off = i + 4 + (88 if ver == 1 else 76)
        w, h = struct.unpack(">II", data[off:off + 8])
        if w and h:
            return w >> 16, h >> 16
        pos = i + 4


# ── 紹介動画 ─────────────────────────────────────────────────────

# 表紙に置く紹介動画（YouTube、BOOTH の商品ページと同じもの。docs/YouTube_description.md）。
# 押すまでは手元のサムネイルだけを出し、YouTube には繋がない。押すと manual.js が埋め込みに差し替える。
INTRO_VIDEO_ID = "ZGSqvnjfgHo"
INTRO_VIDEO_POSTER = "img/promo/intro-video.webp"


def intro_video() -> str:
    wh = image_size(INTRO_VIDEO_POSTER)
    size = f' width="{wh[0]}" height="{wh[1]}"' if wh else ""
    return ('    <figure class="yt"><div class="yt-stage">'
            f'<a href="https://youtu.be/{INTRO_VIDEO_ID}" target="_blank" rel="noopener"'
            f' data-yt="{INTRO_VIDEO_ID}" aria-labelledby="intro-video-cap">'
            f'<img src="{asset_url(INTRO_VIDEO_POSTER)}" alt=""{size}>'
            '<span class="yt-play" aria-hidden="true"></span></a></div>'
            '<figcaption id="intro-video-cap" data-t="video">紹介動画（1 分 33 秒・YouTube）</figcaption></figure>')


# ── 原稿の読み込み ───────────────────────────────────────────────

@dataclass
class Chapter:
    cid: str
    title: str
    body: str                       # h2 を除いた本文（カスタムタグのまま）
    subs: list[tuple[str, str]] = field(default_factory=list)  # (id, 見出し) … h3 だけ
    ids: set[str] = field(default_factory=set)
    text: str = ""                  # 検索用


H2_RE = re.compile(r"^\s*<h2>(.*?)</h2>\s*", re.S)
ID_RE = re.compile(r'(?<![\w-])id="([^"]+)"')
H3_RE = re.compile(r'<h3 id="([^"]+)"[^>]*>(.*?)</h3>', re.S)
TAG_RE = re.compile(r"<[^>]+>")
XREF_RE = re.compile(r'href="#([^"]+)"')


def strip_tags(s: str) -> str:
    return html.unescape(TAG_RE.sub(" ", s))


def load_language(lang: str) -> list[Chapter]:
    folder = SRC / lang
    files = sorted(folder.glob("*.html"))
    chapters = []
    for f in files:
        m = re.match(r"^\d+-([a-z0-9-]+)\.html$", f.name)
        if not m:
            raise SystemExit(f"章のファイル名は NN-<章ID>.html にしてください: {f.relative_to(ROOT)}")
        src = f.read_text(encoding="utf-8")
        h = H2_RE.match(src)
        if not h:
            raise SystemExit(f"章の先頭に <h2>見出し</h2> がありません: {f.relative_to(ROOT)}")
        body = src[h.end():]
        ch = Chapter(cid=m.group(1), title=strip_tags(h.group(1)).strip(), body=body)
        ch.subs = [(a, strip_tags(t).strip()) for a, t in H3_RE.findall(body)]
        ch.ids = set(ID_RE.findall(body))
        # 実演・動画の中身（JSON や base64）は検索に入れない。キャプションは入れる。
        ch.text = re.sub(r"\s+", " ", strip_tags(ch.title + " " + body)).strip()
        chapters.append(ch)
    return chapters


def check(langs: dict[str, list[Chapter]]) -> None:
    base_lang = next(iter(langs))
    base = langs[base_lang]
    for lang, chs in langs.items():
        cids = [c.cid for c in chs]
        if len(set(cids)) != len(cids):
            raise SystemExit(f"{lang}: 章 ID が重複しています: {cids}")
        all_ids: dict[str, str] = {}
        for c in chs:
            for i in c.ids | {c.cid}:
                if i in all_ids and not (i == c.cid and all_ids[i] == c.cid):
                    raise SystemExit(f"{lang}: id が重複しています: {i}（{all_ids[i]} と {c.cid}）")
                all_ids[i] = c.cid
        for c in chs:
            for target in XREF_RE.findall(c.body):
                if target not in all_ids:
                    raise SystemExit(f"{lang}/{c.cid}: リンク先 #{target} がありません")
        if lang != base_lang:
            if cids != [c.cid for c in base]:
                raise SystemExit(f"{lang}: 章の並びが {base_lang} と違います（翻訳は章 ID と順番を揃える）\n"
                                 f"  {base_lang}: {[c.cid for c in base]}\n  {lang}: {cids}")
            for c, b in zip(chs, base):
                if c.ids != b.ids:
                    raise SystemExit(f"{lang}/{c.cid}: 見出しの id が {base_lang} と違います: "
                                     f"{sorted(c.ids ^ b.ids)}")


# ── カスタムタグの展開 ───────────────────────────────────────────

ATTR_RE = re.compile(r'([\w-]+)(?:="([^"]*)")?')


def attrs(s: str) -> dict[str, str]:
    return {k: (v if v is not None else "") for k, v in ATTR_RE.findall(s)}


def esc(s: str) -> str:
    return html.escape(s, quote=True)


class Renderer:
    def __init__(self, demos: dict, lang: str):
        self.demos = demos
        self.lang = lang

    def shot(self, a: dict[str, str], caption: str) -> str:
        src = a["src"]
        wh = image_size(src)
        size = f' width="{wh[0]}" height="{wh[1]}"' if wh else ""
        # 原板を引き伸ばさない（Unity のスクリーンショットは pixelsPerPoint 1.25 の実ピクセル）
        cap_w = f' style="max-width:{wh[0]}px"' if wh else ""
        cls = "figure wide" if "wide" in a else "figure"
        alt = esc(strip_tags(caption).strip())
        cap = f"<figcaption>{caption.strip()}</figcaption>" if caption.strip() else ""
        return (f'<figure class="{cls}"{cap_w}><button class="shot" type="button">'
                f'<img src="{asset_url(src)}" alt="{alt}"{size} loading="lazy"></button>{cap}</figure>')

    def demo(self, a: dict[str, str], _inner: str) -> str:
        demo_id = a["id"]
        if demo_id not in self.demos:
            raise SystemExit(f"実演 {demo_id} が src/demos.json にありません")
        d = self.demos[demo_id]
        t = d.get(self.lang) or d[LANG_ORDER[0]]
        frames = d["frames"]
        start = d["start"]
        srcs = [asset_url(f'img/demo/{f["img"]}.webp') for f in frames]
        wh = image_size(f'img/demo/{frames[start]["img"]}.webp')
        size = f' width="{wh[0]}" height="{wh[1]}"' if wh else ""

        def on(i: int) -> str:
            return " on" if i == start else ""

        def label(f: dict) -> str:
            return f.get(self.lang, f.get(LANG_ORDER[0], ""))

        if d["control"] == "swatch":
            ctl = '<div class="swatches" role="radiogroup">' + "".join(
                f'<button type="button" class="sw{on(i)}" data-i="{i}"'
                f' style="--sw:{f["hex"]}" title="{esc(label(f))}">'
                f"<span>{esc(label(f))}</span></button>"
                for i, f in enumerate(frames)) + "</div>"
        else:
            ctl = (f'<div class="slider"><span class="lab">{esc(t["label"])}</span>'
                   f'<input type="range" min="0" max="{len(frames) - 1}" step="1"'
                   f' value="{start}" aria-label="{esc(t["label"])}">'
                   f'<output>{frames[start]["v"]}</output></div>')
        tags = "".join(f'<span class="tag{on(i)}" data-i="{i}">{esc(label(f))}</span>'
                       for i, f in enumerate(frames) if label(f))
        values = esc(json.dumps([f["v"] for f in frames], ensure_ascii=False))
        return (f'<figure class="demo" data-demo="{demo_id}" data-values="{values}"'
                f' data-frames="{esc(json.dumps(srcs))}" data-start="{start}">'
                f'<figcaption class="demo-head"><span class="demo-title">{esc(t["title"])}</span></figcaption>'
                f'<div class="stage"><img class="fr on" src="{srcs[start]}" alt=""{size} loading="lazy"></div>'
                f"{ctl}"
                f'<p class="demo-note"><span class="frame-tag">{tags}</span>{esc(t["note"])}</p>'
                f"</figure>")

    def before_after(self, a: dict[str, str], hint: str) -> str:
        left, right = ("変更前", "変更後") if self.lang == "ja" else ("Before", "After")
        return ('<figure class="ba"><div class="ba-stage">'
                f'<img class="ba-after" src="{asset_url(a["after"])}" alt="" loading="lazy">'
                f'<img class="ba-before" src="{asset_url(a["before"])}" alt="" loading="lazy">'
                '<div class="ba-handle" role="slider" aria-valuemin="0" aria-valuemax="100"'
                ' aria-valuenow="50" tabindex="0"><span></span></div>'
                f'<span class="ba-tag left">{left}</span><span class="ba-tag right">{right}</span>'
                f"</div><figcaption>{hint.strip()}</figcaption></figure>")

    def clip(self, a: dict[str, str], caption: str) -> str:
        src = a["src"]
        wh = video_size(src)
        if not wh:
            raise SystemExit(f"動画の寸法を読めません（MP4 の映像トラックが要ります）: {src}")
        poster = f' poster="{asset_url(a["poster"])}"' if a.get("poster") else ""
        cap = f"<figcaption>{caption.strip()}</figcaption>" if caption.strip() else ""
        # wide は本文の幅を越えて元の大きさまで広げる（UI の文字が縮んでつぶれないように。CSS の .clip.wide）
        if "wide" in a:
            cls, style = "clip wide", f"--clip-w:{wh[0]}px"
        else:
            cls, style = "clip", f"max-width:{wh[0]}px"
        return (f'<figure class="{cls}" style="{style}">'
                f'<div class="clip-stage" style="aspect-ratio:{wh[0]}/{wh[1]}">'
                # 画面に入るまで読み込まない（再生は manual.js が画面に入ったときに始める）
                f'<video src="{asset_url(src)}" muted loop playsinline controls preload="none"'
                f' width="{wh[0]}" height="{wh[1]}"{poster}></video>'
                f"</div>{cap}</figure>")

    TAGS = {"x-shot": "shot", "x-demo": "demo", "x-before-after": "before_after", "x-clip": "clip"}

    def render(self, body: str) -> str:
        def sub(m: re.Match) -> str:
            name, attr_s, inner = m.group(1), m.group(2), m.group(3)
            return getattr(self, self.TAGS[name])(attrs(attr_s), inner)

        out = re.sub(r"<(x-shot|x-demo|x-before-after|x-clip)\b([^>]*)>(.*?)</\1>", sub, body, flags=re.S)
        if "<x-" in out:
            raise SystemExit("閉じていないカスタムタグがあります: " + out[out.index("<x-"):][:80])
        # 表は横に送れる箱に入れる（狭い画面で、表がページごと横にはみ出さないように）
        out = re.sub(r"<table\b.*?</table>", lambda m: f'<div class="table-wrap">{m.group(0)}</div>', out, flags=re.S)
        # 「1. テクスチャを開く」のような手順の見出しは、番号を宣伝画像の手順と同じ大きな色の数字にする（文字はそのまま）
        out = re.sub(r'(<h3 id="[^"]+"[^>]*>)(\d+)\. ',
                     lambda m: f'{m.group(1)}<span class="step-n" data-n="{(int(m.group(2)) - 1) % 3}">'
                               f'{m.group(2)}<span class="step-dot">.</span></span> ', out)
        return out


def ids_for_lang(body: str, lang: str, default: str) -> str:
    """id は表示中の言語にだけ置く（日英で同じアンカーを共有するため）。

    既定言語には実 id と data-id、ほかの言語は data-id だけを出し、言語を切り替えたときに
    JS が付け替える。こうすると URL のハッシュが言語に依らず同じまま使える。
    """
    if lang == default:
        return ID_RE.sub(lambda m: f'id="{m.group(1)}" data-id="{m.group(1)}"', body)
    return ID_RE.sub(lambda m: f'data-id="{m.group(1)}"', body)


# ── 和文の改行の位置 ───────────────────────────────────────────────
# 本文は CSS の word-break: keep-all で和文の字の間では改行させず、文節の切れ目に置いた <wbr> でだけ改行させる
# （「確｜認画面」のように語の途中で切れないように）。組み立てるときに入れるので、どのブラウザでも同じ結果になる
# （CSS の word-break: auto-phrase は 2026 年の時点で Chrome 系だけ）。文節の切れ目は字の種類の変わり目から決める:
# 句読点・閉じ括弧の後、開き括弧の前、ひらがなの後に漢字・カタカナ・英数字が来る所（「画像を｜使う」）。
# 入らないほど長い語は CSS の overflow-wrap: anywhere で途中で切る。
_HIRA = "ぁ-ゟ"
_KATA = "゠-ヿㇰ-ㇿｦ-ﾟ"
_KANJI = "㐀-䶿一-鿿豈-﫿々〆〇"
_OPEN = "「『（【〔［〈《“‘(["
_CLOSE = "」』）】〕］〉》”’)]、。，．！？：；…‥・"
_RE_HIRA = re.compile(f"[{_HIRA}]")
_RE_WORD = re.compile(f"[{_KATA}{_KANJI}A-Za-z0-9]")
_RE_CJK = re.compile(f"[{_HIRA}{_KATA}{_KANJI}]")
# 中では改行の目印を入れない要素（コードと、文でない中身）
_NO_BREAK_TAGS = {"code", "pre", "kbd", "samp", "script", "style", "svg", "textarea", "title", "math"}
_VOID_TAGS = {"area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"}


def _break_between(prev2: str, a: str, b: str) -> bool:
    """字 a と字 b の間で改行してよいか（prev2 は a の前の字）。"""
    if not (_RE_CJK.match(a) or _RE_CJK.match(b) or a in _CLOSE or b in _OPEN):
        return False   # 英数字どうし・記号どうしはブラウザに任せる（空白で改行する）
    if b in _CLOSE or b in "ーゝゞヽヾっゃゅょッャュョ":
        return False
    if a in _OPEN:
        return False
    if a in _CLOSE:
        return True
    if b in _OPEN:
        return True
    if _RE_HIRA.match(a) and _RE_WORD.match(b):
        # 「ご確認」「お使い」の接頭の「お」「ご」の後では切らない
        return not (a in "おご" and not _RE_HIRA.match(prev2 or " "))
    return False


def phrase_breaks(text: str) -> str:
    """地の文（タグ・文字参照を含まない、エスケープ済みの文字列）の文節の切れ目に <wbr> を入れる。"""
    out = []
    prev2 = ""
    for i, ch in enumerate(text):
        if i and _break_between(prev2, text[i - 1], ch):
            out.append("<wbr>")
        out.append(ch)
        prev2 = text[i - 1] if i else ""
    return "".join(out)


def zw_breaks(text: str) -> str:
    """phrase_breaks の目印を幅の無い空白（U+200B）にしたもの（タグを入れられない所の文字列用）。"""
    return phrase_breaks(text).replace("<wbr>", "​")


def add_phrase_breaks(body: str) -> str:
    """HTML の地の文に phrase_breaks を当てる（タグの中・文字参照・コードの中には入れない）。"""
    out = []
    stack: list[str] = []
    for tok in re.split(r"(<[^>]*>)", body):
        if not tok:
            continue
        if tok.startswith("<"):
            m = re.match(r"<(/?)([a-zA-Z][\w-]*)", tok)
            if m:
                name = m.group(2).lower()
                if m.group(1):
                    if name in stack:
                        del stack[len(stack) - 1 - stack[::-1].index(name):]
                elif name not in _VOID_TAGS and not tok.endswith("/>"):
                    stack.append(name)
            out.append(tok)
        elif _NO_BREAK_TAGS.intersection(stack):
            out.append(tok)
        else:
            # 文字参照（&amp; など）は 1 字として扱い、間に目印を入れない
            parts = re.split(r"(&#?\w+;)", tok)
            out.append("".join(p if p.startswith("&") and p.endswith(";") else phrase_breaks(p) for p in parts))
    return "".join(out)


def script_safe(s: str) -> str:
    """<script> の中に置く文字列から、要素を閉じてしまう並びを消す。"""
    return s.replace("</", "<\\/")


def build() -> dict[str, bytes]:
    """出力するファイル（出力フォルダからの相対パス -> 中身）。"""
    langs ={lang: load_language(lang) for lang in LANG_ORDER if any((SRC / lang).glob("*.html"))}
    if not langs:
        raise SystemExit("原稿がありません: docs/manual/src/<言語>/*.html")
    check(langs)
    default = next(iter(langs))
    demos = json.loads((SRC / "demos.json").read_text(encoding="utf-8"))
    version = json.loads((ROOT / "package.json").read_text(encoding="utf-8-sig"))["version"]

    ASSETS.clear()
    articles = []
    for lang, chs in langs.items():
        r = Renderer(demos, lang)
        secs = []
        for n, c in enumerate(chs, 1):
            body = add_phrase_breaks(ids_for_lang(r.render(c.body), lang, default))
            sid = (f'id="{c.cid}" data-id="{c.cid}"' if lang == default else f'data-id="{c.cid}"')
            # 章番号は目次と同じ 2 桁（検索で章が隠れても番号が詰まらないよう、CSS の counter にしない）
            secs.append(f'<section {sid} class="sec" data-sid="{c.cid}">'
                        f'<h2 data-num="{n:02d}">{add_phrase_breaks(esc(c.title))}</h2>\n{body}</section>')
        hidden = "" if lang == default else " hidden"
        articles.append(f'<article class="doc" data-lang="{lang}" lang="{lang}"{hidden}>\n'
                        + "\n".join(secs) + "\n</article>")

    data = {
        "langs": list(langs),
        "version": version,
        # 目次の名前は JS が文字として入れるので、文節の切れ目の目印は <wbr> でなく幅の無い空白にする
        "nav": {lang: [{"id": c.cid, "title": zw_breaks(c.title), "subs": [{"a": a, "t": zw_breaks(t)} for a, t in c.subs]}
                       for c in chs] for lang, chs in langs.items()},
        "index": {lang: [{"id": c.cid, "title": c.title, "text": c.text} for c in chs]
                  for lang, chs in langs.items()},
    }
    def text_file(s: str) -> bytes:
        return (s.strip().replace("\r\n", "\n") + "\n").encode("utf-8")

    css = text_file(font_css(font_urls()) + "\n\n" + (SRC / "manual.css").read_text(encoding="utf-8"))
    js = text_file((SRC / "manual.js").read_text(encoding="utf-8"))
    page = (SRC / "page.html").read_text(encoding="utf-8")
    parts = {
        "generator": esc(GENERATOR),
        "css": esc(versioned("manual.css", css)),
        "js": esc(versioned("manual.js", js)),
        "data": script_safe(json.dumps(data, ensure_ascii=False, separators=(",", ":"))),
        "articles": "\n".join(articles),
        "intro_video": intro_video(),
        "logo": logo_svg("logo"),
        "logo_big": logo_big(),
        "version": esc(version),
        "lang_hidden": "" if len(langs) > 1 else " hidden",
    }
    # 差し込む中身に {{…}} が含まれても再置換しないよう、テンプレートを 1 回だけ走査する
    page = re.sub(r"\{\{(\w+)\}\}", lambda m: parts[m.group(1)], page)
    return {"index.html": page.replace("\r\n", "\n").encode("utf-8"),
            "manual.css": css, "manual.js": js, **dict(sorted(ASSETS.items()))}


def write(files: dict[str, bytes], out: Path) -> None:
    """出力フォルダを作り直す（前に出力した素材が残らないよう、中身を消してから書く）。"""
    out = out.resolve()
    src = SRC.resolve()
    if out == src or out in src.parents:
        raise SystemExit(f"原稿を含むフォルダには出力できません: {out}")
    if out.exists() and any(out.iterdir()):
        page = out / "index.html"
        if not (page.is_file() and GENERATOR in page.read_text(encoding="utf-8", errors="replace")):
            raise SystemExit(f"{out} はこのスクリプトの出力ではないので消せません"
                             "（空のフォルダか、前に出力したフォルダを指定してください）")
        shutil.rmtree(out)
    for rel, data in files.items():
        p = out / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(data)


# ── プレビュー（--watch） ─────────────────────────────────────────
# 組み立てた中身をメモリに持ったまま手元のサーバーで配り、原稿や素材が変わるたびに組み立て直す。
# ページには配るときだけ小さな JS を足し、組み立て直したら読み直す（スクロールの位置は保つ）。
# 組み立てに失敗したら前の中身を配ったまま、ページの上に理由を出す。dist/ には書かない。

PREVIEW_MIME = {".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8",
                ".js": "text/javascript; charset=utf-8", ".webp": "image/webp", ".png": "image/png",
                ".jpg": "image/jpeg", ".jpeg": "image/jpeg", ".mp4": "video/mp4", ".webm": "video/webm",
                ".woff2": "font/woff2"}

PREVIEW_SCRIPT = """<script>
(function () {
  var KEY = "iroca-preview-scroll", id = null, box = null;
  var y = sessionStorage.getItem(KEY);
  if (y !== null) {
    sessionStorage.removeItem(KEY);
    addEventListener("load", function () { scrollTo(0, +y); });
  }
  function show(err) {
    if (!err) { if (box) { box.remove(); box = null; } return; }
    if (!box) {
      box = document.createElement("pre");
      box.style.cssText = "position:fixed;left:12px;right:12px;bottom:12px;z-index:99999;margin:0;padding:12px 16px;"
        + "background:#5c1010;color:#fff;font:13px/1.5 monospace;white-space:pre-wrap;border-radius:6px;max-height:40vh;overflow:auto";
      document.body.appendChild(box);
    }
    box.textContent = "build failed (showing the last good build)\\n\\n" + err;
  }
  function poll() {
    fetch("/__preview", { cache: "no-store" }).then(function (r) { return r.json(); }).then(function (s) {
      if (id === null) { id = s.id; }
      if (s.id !== id) { sessionStorage.setItem(KEY, String(scrollY)); location.reload(); return; }
      show(s.error);
      setTimeout(poll, 500);
    }, function () { setTimeout(poll, 1000); });
  }
  poll();
})();
</script>
"""


def watched_signature() -> tuple:
    """組み立てに使うファイル（dist/ と生成物を除く docs/manual の中と package.json、このファイル自身）の更新時刻と大きさ。"""
    items = []
    for p in [*MANUAL.rglob("*"), ROOT / "package.json"]:
        if not p.is_file() or p.suffix == ".pyc" or (p.suffix == ".py" and p.name != Path(__file__).name):
            continue
        rel = p.relative_to(ROOT).parts
        if rel[:3] == ("docs", "manual", "dist") or "__pycache__" in rel:
            continue
        st = p.stat()
        items.append((str(p), st.st_mtime_ns, st.st_size))
    return tuple(sorted(items))


def serve_preview(port: int, open_browser: bool) -> int:
    import threading
    import time
    import webbrowser
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    from urllib.parse import unquote, urlsplit

    state = {"files": {}, "id": 0, "error": None}
    lock = threading.Lock()

    def fresh_build() -> dict[str, bytes]:
        """このファイル（組み立ての規則）が起動した後に書き換わっていたら、読み直した内容で組み立てる。
        起動した時点の古い規則のまま組み立て続けると、消えた書体を探して止まるなどの食い違いが出るため。"""
        st = Path(__file__).stat().st_mtime_ns
        if st != state.get("self_mtime"):
            if "self_mtime" in state:
                import importlib.util
                spec = importlib.util.spec_from_file_location("_build_manual_live", __file__)
                mod = importlib.util.module_from_spec(spec)
                spec.loader.exec_module(mod)
                state["build"] = mod.build
                print("組み立ての規則（build_manual.py）が変わったので読み直しました", flush=True)
            state["self_mtime"] = st
        return state.get("build", build)()

    def rebuild() -> None:
        started = time.perf_counter()
        try:
            files = fresh_build()
        except SystemExit as e:
            err = str(e.code if e.code is not None else e)
        except Exception as e:  # 原稿の書き間違いで止めず、理由を出して次の変更を待つ
            err = f"{type(e).__name__}: {e}"
        else:
            page = files["index.html"].decode("utf-8")
            page = page.replace("</body>", PREVIEW_SCRIPT + "</body>", 1)
            files["index.html"] = page.encode("utf-8")
            with lock:
                state["files"], state["id"], state["error"] = files, state["id"] + 1, None
            print(f"[{time.strftime('%H:%M:%S')}] 組み立て直しました（{time.perf_counter() - started:.1f} 秒）", flush=True)
            return
        with lock:
            state["error"] = err
        print(f"[{time.strftime('%H:%M:%S')}] 組み立てに失敗しました（前の中身を配ったまま）:\n{err}", flush=True)

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args) -> None:  # 1 リクエストごとの行は出さない
            pass

        def do_GET(self) -> None:
            path = unquote(urlsplit(self.path).path)
            if path == "/__preview":
                with lock:
                    body = json.dumps({"id": state["id"], "error": state["error"]}).encode("utf-8")
                self.send(200, "application/json", body)
                return
            rel = path.lstrip("/") or "index.html"
            with lock:
                data = state["files"].get(rel)
            if data is None:
                self.send(404, "text/plain; charset=utf-8", f"ありません: {rel}".encode("utf-8"))
                return
            ctype = PREVIEW_MIME.get(Path(rel).suffix.lower(), "application/octet-stream")
            # 動画はブラウザが範囲を指定して読む（応えないとループや再生位置の移動ができないことがある）
            m = re.fullmatch(r"bytes=(\d*)-(\d*)", self.headers.get("Range", ""))
            if m and (m.group(1) or m.group(2)):
                size = len(data)
                if m.group(1):
                    start, end = int(m.group(1)), int(m.group(2) or size - 1)
                else:
                    start, end = max(0, size - int(m.group(2))), size - 1
                end = min(end, size - 1)
                if start > end:
                    self.send(416, "text/plain", b"", {"Content-Range": f"bytes */{size}"})
                    return
                self.send(206, ctype, data[start:end + 1], {"Content-Range": f"bytes {start}-{end}/{size}"})
                return
            self.send(200, ctype, data)

        def send(self, code: int, ctype: str, body: bytes, extra: dict | None = None) -> None:
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("Accept-Ranges", "bytes")
            for k, v in (extra or {}).items():
                self.send_header(k, v)
            self.end_headers()
            try:
                self.wfile.write(body)
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                pass

    rebuild()
    try:
        server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    except OSError as e:
        raise SystemExit(f"ポート {port} を使えません（{e}）。--port で別の番号を指定してください")
    server.daemon_threads = True
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = f"http://127.0.0.1:{port}/"
    print(f"プレビュー: {url}  （原稿を保存すると組み立て直してページを読み直します。Ctrl+C で終わり）", flush=True)
    if open_browser:
        webbrowser.open(url)
    sig = watched_signature()
    try:
        while True:
            time.sleep(0.4)
            now = watched_signature()
            if now != sig:
                time.sleep(0.15)  # エディタが書き終えるのを待つ
                sig = watched_signature()
                rebuild()
    except KeyboardInterrupt:
        print("プレビューを終えました", flush=True)
    finally:
        server.shutdown()
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT, help="出力するフォルダ（中身は作り直す）")
    ap.add_argument("--watch", action="store_true",
                    help="プレビュー: 手元のサーバーで配り、原稿や素材を保存するたびに組み立て直してページを読み直す（dist/ には書かない）")
    ap.add_argument("--port", type=int, default=8765, help="--watch のサーバーのポート（既定 8765）")
    ap.add_argument("--no-open", action="store_true", help="--watch でブラウザを自動で開かない")
    a = ap.parse_args()
    if a.watch:
        return serve_preview(a.port, not a.no_open)
    files = build()
    write(files, a.out)
    total = sum(len(d) for d in files.values()) / 1048576
    try:
        shown = a.out.resolve().relative_to(ROOT)
    except ValueError:
        shown = a.out
    print(f"done -> {shown} ({len(files)} files, {total:.2f} MB; index.html {len(files['index.html']) / 1024:.0f} KB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
