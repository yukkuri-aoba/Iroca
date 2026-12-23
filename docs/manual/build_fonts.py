"""マニュアルの書体（M PLUS Rounded 1c）を、マニュアルに出る字だけに絞った WOFF2 にする。ロゴの SVG もここで作る。

書体は宣伝画像（dev_safe/promo/booth_iroca、2026-11-27〜）の見出しと同じ M PLUS Rounded 1c（2026-12-05 まで Noto Sans JP、
2026-10-17 まで Zen Maru Gothic）。配布元は太さごとの TTF（1 つ 3 MB 余り）なので、原稿に出る字とかな・英数字・記号だけに
絞り、build_manual.py の FONT_WEIGHTS の太さごとに WOFF2 にする。原稿に新しい漢字を足すと build_manual.py が
「フォントの部分集合にありません」で止まるので、そのときにこれを流す。

    .venv\\Scripts\\python.exe docs/manual/build_fonts.py            # 書体（と、ロゴの書体が手元にあればロゴ）
    .venv\\Scripts\\python.exe docs/manual/build_fonts.py --logo     # ロゴの SVG だけ作り直す

仮名の詰め（palt）は宣伝画像と同じ規則にする（dev_safe/promo の make_plain4.py の tighten・make_video.py の draw_text）:
仮名と約物は字面の幅＋GAP で送り、句読点の後ろは少し空け、漢字は少しだけ詰める。CSS の font-feature-settings: "palt" で有効になる。

ロゴ（小文字の iroca）の書体 OTADESIGN Rounded は、書体そのものの配布が許されていない（同梱の ReadMe）ので、ウェブフォントには
しない。5 字の字形を 1 本のパスにした SVG（img/brand/iroca.svg）だけを作って追跡し、build_manual.py がページに埋め込む。
字間は宣伝画像のロゴと同じ（make_trials.py の logo_layer に渡す track。字の大きさの 0.034 倍）。書体は dev_safe にしか無いので、
dev_safe が無い所ではロゴを作り直さない（追跡している SVG をそのまま使う）。

fontTools と brotli が要る（.venv\\Scripts\\python.exe -m pip install fonttools brotli）。
出力（docs/manual/fonts/ と img/brand/）は追跡する。Pages の CI は標準ライブラリだけで build_manual.py を流し、
ここで作った WOFF2 と SVG をそのまま載せる。元の TTF は Google Fonts のリポジトリから取って一時フォルダに置く。
"""
from __future__ import annotations

import io
import re
import sys
import tempfile
import urllib.parse
import urllib.request
from pathlib import Path

from fontTools import subset
from fontTools.otlLib import builder as otl
from fontTools.pens.boundsPen import BoundsPen
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont
from fontTools.ttLib.tables import otTables as ot

sys.path.insert(0, str(Path(__file__).resolve().parent))
from build_manual import FONT_FILE, FONT_WEIGHTS, FONTS, LOGO_SVG, ROOT, font_chars, manual_chars  # noqa: E402

SOURCE_URL = "https://raw.githubusercontent.com/google/fonts/main/ofl/mplusrounded1c/"
SOURCE_FONT = "MPLUSRounded1c-{}.ttf"          # FONT_WEIGHTS の名前（Medium など）を入れる
# 配布元ごとに分ける（同じ名前のファイルを、前の書体の写しと取り違えないように）
CACHE = Path(tempfile.gettempdir()) / "iroca-manual-fonts" / "mplusrounded1c"

# ロゴの書体（配布できないので dev_safe にだけある）と字間
LOGO_TTF = ROOT / "dev_safe" / "promo" / "new_fonts" / "OTADESIGN_Rounded" / "For_Win" / "TrueType" / "OTADE___.TTF"
LOGO_TEXT, LOGO_TRACK = "iroca", 0.034

# 原稿に無くても入れておく字（かな・英数字・約物）。漢字だけは原稿に出るものに限る。
BASE = "".join(chr(c) for r in ((0x20, 0x7E), (0x3000, 0x30FF), (0xFF01, 0xFF5E)) for c in range(r[0], r[1] + 1))
BASE += "→←↑↓…‥―–—‐・×÷±°✓①②③④⑤⑥⑦⑧⑨⑩"

# 詰めの規則（宣伝画像の make_plain4.py・字幕の draw_text と同じ。字の大きさに対する割合）
KANA = re.compile(r"[　-ヿ！-／：-＠]")   # 仮名・約物・全角の記号
KANJI = re.compile(r"[㐀-鿿]")
GAP, PUNCT_AFTER, KANJI_TRIM = 0.10, 0.30, 0.03


def fetch(name: str) -> Path:
    CACHE.mkdir(parents=True, exist_ok=True)
    p = CACHE / name
    if not p.is_file():
        print(f"download {name}")
        p.write_bytes(urllib.request.urlopen(SOURCE_URL + urllib.parse.quote(name), timeout=300).read())
    return p


def palt_values(font) -> dict[str, ot.ValueRecord]:
    """字ごとの詰め（左を詰める量・送りを減らす量）を、書体の字面から測る。"""
    upem = font["head"].unitsPerEm
    glyf, hmtx = font["glyf"], font["hmtx"]
    values = {}
    for code, name in sorted(font.getBestCmap().items()):
        ch = chr(code)
        if KANJI.match(ch):
            left = right = KANJI_TRIM / 2 * upem
        elif KANA.match(ch) and ch != "・":   # 中黒は前後の空白とそろえたいので詰めない
            g = glyf[name]
            g.recalcBounds(glyf)
            adv = hmtx[name][0]
            if g.numberOfContours == 0:       # 全角の空き
                left, right = 0, 0.3 * upem
            else:
                left = g.xMin - GAP * upem / 2
                right = (adv - g.xMax) - GAP * upem / 2
            if ch in "。、":
                right -= PUNCT_AFTER * upem
        else:
            continue
        left, right = round(left), round(right)
        if left or right:
            v = ot.ValueRecord()
            v.XPlacement, v.XAdvance = -left, -(left + right)
            values[name] = v
    return values


def set_palt(font) -> None:
    """GPOS の palt を、この規則の 1 つに置き換える（書体にもとからある palt は外す。kern などはそのまま）。"""
    gpos = font["GPOS"].table
    sub = otl.buildSinglePosSubtable(palt_values(font), font.getReverseGlyphMap())
    gpos.LookupList.Lookup.append(otl.buildLookup([sub]))
    gpos.LookupList.LookupCount = len(gpos.LookupList.Lookup)

    feat = ot.FeatureRecord()
    feat.FeatureTag = "palt"
    feat.Feature = ot.Feature()
    feat.Feature.FeatureParams = None
    feat.Feature.LookupListIndex = [gpos.LookupList.LookupCount - 1]
    feat.Feature.LookupCount = 1
    old = gpos.FeatureList.FeatureRecord
    keep = [r for r in old if r.FeatureTag != "palt"]
    new = sorted(keep + [feat], key=lambda r: r.FeatureTag)     # 機能の並びはタグ順（仕様）
    pos = {id(r): i for i, r in enumerate(new)}
    remap = {i: pos[id(r)] for i, r in enumerate(old) if id(r) in pos}
    gpos.FeatureList.FeatureRecord = new
    gpos.FeatureList.FeatureCount = len(new)
    for rec in gpos.ScriptList.ScriptRecord:
        langs = [rec.Script.DefaultLangSys] + [r.LangSys for r in rec.Script.LangSysRecord]
        for ls in filter(None, langs):
            ls.FeatureIndex = sorted([remap[i] for i in ls.FeatureIndex if i in remap] + [pos[id(feat)]])
            ls.FeatureCount = len(ls.FeatureIndex)


def ofl_text(font) -> str:
    """配布元に OFL.txt が無いので、書体の著作権表示（name ID 0）に OFL 1.1 の本文（いま fonts/OFL.txt にあるもの）を付ける。"""
    copyright_ = font["name"].getDebugName(0).strip()
    body = (FONTS / "OFL.txt").read_text(encoding="utf-8")
    body = body[body.index("This Font Software is licensed"):]
    return f"{copyright_}\n\n{body}"


def build_fonts() -> None:
    chars = "".join(sorted(manual_chars() | set(BASE)))
    FONTS.mkdir(parents=True, exist_ok=True)
    opts = subset.Options()
    opts.flavor = "woff2"
    opts.layout_features = ["*"]
    opts.name_IDs = ["*"]          # 著作権表示とライセンスの名前を残す（OFL）
    opts.name_languages = ["*"]
    opts.notdef_outline = True
    ofl = None
    for weight, style in FONT_WEIGHTS.items():
        font = subset.load_font(str(fetch(SOURCE_FONT.format(style))), opts)
        font.recalcTimestamp = False   # 同じ字からは毎回同じバイト列にする
        lacking = "".join(c for c in chars if ord(c) not in font.getBestCmap() and not c.isspace())
        if lacking.strip():
            print(f"  {style}: 書体に無い字（ほかの書体で出る）: {lacking}")
        sub = subset.Subsetter(opts)
        sub.populate(text=chars)
        sub.subset(font)
        set_palt(font)
        ofl = ofl or ofl_text(font)
        out_buf = io.BytesIO()
        subset.save_font(font, out_buf, opts)
        out = FONTS / f"{FONT_FILE}-{weight}.woff2"
        out.write_bytes(out_buf.getvalue())
        print(f"done -> {out.relative_to(ROOT)} ({len(out_buf.getvalue()) / 1024:.0f} KB)")
    # 前の書体の WOFF2 を残さない
    keep = {f"{FONT_FILE}-{w}.woff2" for w in FONT_WEIGHTS}
    for old in FONTS.glob("*.woff2"):
        if old.name not in keep:
            old.unlink()
            print(f"removed {old.relative_to(ROOT)}")
    (FONTS / "OFL.txt").write_text(ofl, encoding="utf-8", newline="\n")
    (FONTS / "chars.txt").write_text(chars, encoding="utf-8", newline="\n")
    assert font_chars() == set(chars)
    print(f"{len(chars)} chars")


def build_logo() -> None:
    """ロゴの字形を 1 本のパスにした SVG を書く（塗りは currentColor。build_manual.py が埋め込んで色を決める）。"""
    if not LOGO_TTF.is_file():
        print(f"ロゴの書体がありません（{LOGO_TTF.relative_to(ROOT)}）。追跡している {LOGO_SVG.relative_to(ROOT)} をそのまま使います")
        return
    font = TTFont(str(LOGO_TTF))
    gs, cmap = font.getGlyphSet(), font.getBestCmap()
    upem = font["head"].unitsPerEm
    track = LOGO_TRACK * upem
    svg, bounds = SVGPathPen(gs, ntos=lambda v: str(round(v))), BoundsPen(gs)
    x = 0.0
    for ch in LOGO_TEXT:
        name = cmap[ord(ch)]
        # 字形は y が上向きなので、SVG（y が下向き）へ裏返す
        for pen in (svg, bounds):
            gs[name].draw(TransformPen(pen, (1, 0, 0, -1, x, 0)))
        x += gs[name].width + track
    x0, y0, x1, y1 = (round(v) for v in bounds.bounds)
    LOGO_SVG.parent.mkdir(parents=True, exist_ok=True)
    LOGO_SVG.write_text(
        "<!-- iroca のロゴ。OTADESIGN Rounded（オタクとデザイン）の字形をパスにしたもの。書体そのものは載せない。"
        " docs/manual/build_fonts.py が作る -->\n"
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{x0} {y0} {x1 - x0} {y1 - y0}">'
        f'<path fill="currentColor" d="{svg.getCommands()}"/></svg>\n', encoding="utf-8", newline="\n")
    print(f"done -> {LOGO_SVG.relative_to(ROOT)} ({LOGO_SVG.stat().st_size / 1024:.1f} KB)")


def main() -> int:
    sys.stdout.reconfigure(errors="replace")   # 書体に無い字の一覧に、コンソールの文字コードで出せない字がある
    if "--logo" not in sys.argv[1:]:
        build_fonts()
    build_logo()
    return 0


if __name__ == "__main__":
    sys.exit(main())
