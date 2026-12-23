"""視覚レビューゲートの対象範囲（＝ headless ハーネスがコンパイルする製品ソース）を返す。

なぜ範囲を絞るか（レビュー 2026-08-06 §6-14）:
  以前のゲートは `Code/` ほぼ全部（UI/Infra 含む）を対象にしており、UI 文言 1 行の修正でも
  「csharp compare を 30 分以上回す」か「SKIP_VISUAL_REVIEW=1」の二択になっていた。
  これはバイパスを日常動作として学習させ、ゲート自身を弱める。
  そもそも視覚レビューはハーネスの出力を見るものなので、**ハーネスがコンパイルしない
  ファイルの変更は、compare を何回回しても検出できない**（検証にならない）。

なぜ csproj から読むか:
  対象リストをここに書き写すと、csproj 側に Core ファイルが増えたとき書き写した一覧が古くなり、
  出力が変わる変更がゲートをすり抜ける。ハーネスが取り込む一覧（Harness.csproj と、それが Import する
  HarnessSources.props。0.4.0 の 3-13 から製品ソースは props の 1 か所）を唯一の正として読む。

対象外のファイル（UI / Infra / Automation など）が無検査になるわけではない:
  ci.yml の build-check が dotnet 型チェックを回しており、そちらが受け持つ。
"""
from __future__ import annotations

import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
HARNESS_CSPROJ = ROOT / "scripts" / "headless-run" / "Harness.csproj"
HARNESS_SOURCES = ROOT / "scripts" / "headless-run" / "HarnessSources.props"


def harness_source_globs() -> list[str]:
    """Harness.csproj と HarnessSources.props の <Compile Include> のうち Code/ 配下のものを glob 文字列で返す。

    例: '$(MSBuildThisFileDirectory)..\\..\\Code\\Core\\**\\*.cs' -> 'Code/Core/**/*.cs'
    """
    text = "\n".join(f.read_text(encoding="utf-8-sig") for f in (HARNESS_CSPROJ, HARNESS_SOURCES) if f.exists())
    globs: list[str] = []
    for raw in re.findall(r'<Compile\s+Include="([^"]+)"', text):
        norm = raw.replace("\\", "/")
        idx = norm.find("Code/")
        if idx < 0:
            continue  # Harness.cs 自体など、製品ソースでないもの
        globs.append(norm[idx:])
    if not globs:
        raise RuntimeError(
            f"Harness.csproj / HarnessSources.props から Code/ の Compile Include を 1 件も読めません: {HARNESS_CSPROJ}")
    return sorted(set(globs))


def _glob_to_regex(glob: str) -> re.Pattern:
    """csproj の Include（MSBuild の glob）と同じ意味の正規表現にする。

    '*' と '?' はディレクトリ境界を越えない。'**' はディレクトリを 0 個以上またぐ（harness_source_files が使う
    pathlib の glob と同じ）。以前は '**' も 1 階層として扱っていたので、サブフォルダへ移したファイルが
    ゲートから気づかないうちに外れた（2026-10-27 に直した）。
    """
    segs = glob.split("/")
    out = ""
    for i, seg in enumerate(segs):
        last = i == len(segs) - 1
        if seg == "**":
            out += ".*" if last else "(?:[^/]+/)*"
            continue
        out += re.escape(seg).replace(r"\*", "[^/]*").replace(r"\?", "[^/]")
        if not last:
            out += "/"
    return re.compile("^" + out + "$")


def is_harness_source(rel_path: str) -> bool:
    """リポジトリ相対パスがハーネスのコンパイル対象なら True。"""
    norm = rel_path.replace("\\", "/")
    return any(_glob_to_regex(g).match(norm) for g in harness_source_globs())


def harness_source_files() -> list[Path]:
    """ハーネスがコンパイルする製品ソースの実ファイル一覧。"""
    out: list[Path] = []
    for g in harness_source_globs():
        out.extend(sorted(ROOT.glob(g)))
    return out


if __name__ == "__main__":
    files = harness_source_files()
    print(f"視覚レビューゲートの対象: {len(files)} ファイル")
    for p in files:
        print("  " + p.relative_to(ROOT).as_posix())
