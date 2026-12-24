"""再着色の段(`Code/Core/Recolor`)が選択の強さを書き換える所と、選択の内部を読む窓口を監視する。

新しい選択は、境の帯・色移りの画素の強さを最終の値として決める。後ろの段がそれを 1 に固めると、なめらかな境が段差に戻る。
書き換えてよいかは `BandPixels.MayAdjust` だけが決める。条件を各段に書き写すと、段を足したときに確かめ忘れる。

見るもの:
  1. 強さの配列へ書くファイルと数が下の一覧(`WRITES`)と同じ。増えたら、`MayAdjust` で確かめてから書いているかを見て一覧を直す。
  2. 一覧のファイルは `MayAdjust` を呼んでいる。
  3. `Active && IsSettled` を書き写していない(`MayAdjust` を使う)。
  4. 領域と素材の地図の持ち主(`MaterialScene`)に触るのは `MixtureBandStage.cs` だけ(ほかの段は `BandPixels` を受け取る)。

配列の名前で探すので、別の名前のポインタへ写して書いたものは見つけられない。C# ソースを読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import re
from pathlib import Path

RECOLOR = Path(__file__).resolve().parents[2] / "Code" / "Core" / "Recolor"

# ファイル → 強さの配列へ書く文の数。
WRITES = {
    "PixelProcessor.Achroma.cs": 2,   # 無彩の内部固め(SolidifyAchromaInterior。その場で書く画素と、全部の行を見終えてから書く弱い画素)
    "PixelProcessor.Decontam.cs": 3,  # 背景の無い弱い画素(まばら・密の 2 経路)と、サンプルを越えた画素(DecomposeAaPixel)
}
SCENE_OWNER = "PixelProcessor.MixtureBandStage.cs"

_COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/|\"(?:\\.|[^\"\\])*\"", re.DOTALL)
_WRITE = re.compile(r"\b(?:strength\w*|\w+\.Strength)\s*\[[^\[\]]+\]\s*[-+*/]?=(?!=)")
_COPIED = re.compile(r"\.Active\s*&&\s*\w+\.IsSettled\b")


def _sources() -> dict[str, str]:
    return {p.name: _COMMENT.sub(" ", p.read_text(encoding="utf-8-sig")) for p in sorted(RECOLOR.glob("*.cs"))}


def test_strength_is_written_only_in_listed_places():
    found = {name: n for name, src in _sources().items() if (n := len(_WRITE.findall(src)))}
    assert found == WRITES, (
        f"再着色の段で強さを書き換える所が一覧と違います: {found}(一覧 {WRITES})\n"
        "→ 書く前に BandPixels.MayAdjust で確かめているかを見て、WRITES を直す。")


def test_writers_ask_before_adjusting():
    src = _sources()
    missing = [name for name in WRITES if ".MayAdjust(" not in src[name]]
    assert not missing, f"強さを書き換えるのに MayAdjust で確かめていません: {missing}"
    copied = [name for name, s in src.items() if _COPIED.search(s)]
    assert not copied, f"MayAdjust の条件を書き写しています: {copied}"


def test_only_one_stage_file_touches_the_material_scene():
    users = [name for name, s in _sources().items() if re.search(r"\bMaterialScene\b", s)]
    assert users == [SCENE_OWNER], (
        f"領域と素材の地図に触る段のファイル: {users}\n→ 地図は {SCENE_OWNER} で開き、ほかの段には BandPixels を渡す。")
