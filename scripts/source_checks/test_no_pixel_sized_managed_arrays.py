"""画素数に比例する大きさの管理配列（Mono のヒープ）を、新しいコードで作らないことを機械検査する。

0.4.0 の計画（docs/plan-0.4.0.md）の決まり 8。8K の原本は 6,700 万画素あり、`new bool[w * h]` で 67MB、
`new Color32[w * h]` で 268MB が Mono のヒープに載る。Mono の GC は大きな塊を動かせず、ヒープは縮まないので、
1 回の確保がその後ずっとエディタの常駐量になる。画素数の大きさのバッファはヒープの外の部品
（`NativeWorkPool`・`NativePixels`。計画の 3.4）で持つ。

残っている分は PIXEL_SIZED_ALLOWED（`pixel_sized_managed_arrays.json`）に、ファイルごとの理由（`reasons`）つきで
載せてある。製品の通常の経路には残っていない（2026-10-31。テスト・ハーネス用の関数と Unity の API の都合だけ）。
この一覧は**減らすことしかできない**: 一覧に無い確保が現れたら落ち、一覧にあるのに無くなった（または減った）確保も落ちる（一覧を減らすこと）。
ファイルを移したときは、一覧のパスも同じコミットで直す。

画素数の大きさかどうかは、大きさの式の形で見分ける（静的には正確に決められないので、このコードベースの書き方に
合わせた見分け方）:
  - 定数でない 2 つ以上の項の積（`w * h`・`gw * gh * 4`・`(x1 - x0 + 1) * (y1 - y0 + 1)`・`h * wpr`）
  - 画素数を入れる名前 `len`（`int len = w * h;` がこのコードの決まり）・`nWords`（1 画素 1 ビットの語数）と、
    配列の長さ `Length`
  - Unity の API が返す画素の管理配列（`GetPixels32()`・`GetPixels()`・`GetRawTextureData()`・`EncodeToPNG()` など）
この見分け方が検出するのに画素数の大きさでないもの（ヒストグラムの長さ・小さな窓など）は、
NOT_PIXEL_SIZED に理由つきで載せる。名前を変えて大きさを隠せば通ってしまうので、決まり 8 はレビューでも見る。

C# ソースを直接読むだけなのでハーネス不要・常時実行。
"""
from __future__ import annotations

import json
import re
from collections import Counter
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
CODE_DIR = REPO_ROOT / "Code"
ALLOWED_PATH = Path(__file__).with_name("pixel_sized_managed_arrays.json")

# 行コメント / ブロックコメント / 文字列リテラル / 文字リテラル（test_event_subscription_symmetry.py に文字を足したもの）。
_COMMENT = re.compile(r"//[^\n]*|/\*.*?\*/|\"(?:\\.|[^\"\\])*\"|'(?:\\.|[^'\\])'", re.DOTALL)

_ELEMENT_TYPES = ("bool|byte|sbyte|short|ushort|int|uint|long|ulong|float|double|half|"
                  "Color32|Color|Vector2|Vector3|Vector4")
# new T[大きさ]。大きさの中の添字 1 段（`new int[rowOff[h]]`）まで読む。
_NEW_ARRAY = re.compile(r"\bnew\s+(" + _ELEMENT_TYPES + r")\s*\[([^\[\]]*(?:\[[^\[\]]*\][^\[\]]*)*)\]")
# Unity の API が返す画素の管理配列。GetRawTextureData<T>() は NativeArray を返すので数えない。
_UNITY_PIXEL_API = re.compile(r"\.(GetPixels32|GetPixels|GetRawTextureData|EncodeToPNG|EncodeToTGA|EncodeToJPG)\s*\(")

_NUMBER = re.compile(r"^\d+(?:\.\d+)?[fFdDuUlL]*$")
_CAST = re.compile(r"\((?:int|long|uint|ulong)\)")
# len は画素数（`int len = w * h;`）、nWords は 1 画素 1 ビットの語数（`(len + 63) >> 6`）を入れるこのコードの名前。
_PIXEL_NAMES = re.compile(r"\blen\b|\bnWords\b|\bLength\b")

# 見分け方が検出するが画素数の大きさでないもの。(ファイル, 式) → 理由。**理由を必ず書くこと。**
NOT_PIXEL_SIZED: dict[tuple[str, str], str] = {
    ("Code/Core/Selection/Material/FaceMap.cs", "new int[groupOfRegion.Length - 1]"):
        "領域の数の大きさ(面ごとの領域の一覧)",
    ("Code/Core/Selection/Material/FaceMap.cs", "new long[_faceOfPair.Length]"):
        "面と色の組の数の大きさ(組ごとの画素の数)",
    ("Code/Core/Selection/Material/FaceMap.cs", "new int[FaceOfRegion.Length]"):
        "領域の数の大きさ(領域ごとの、そろえる単位の番号)",
    ("Code/Core/Selection/Material/MaterialMap.cs", "new double[hist.Length]"):
        "色の平面の升の数の大きさ(定数。余白のそばの領域を決め直すときの、ぼかした分布)",
    ("Code/Core/Selection/Material/MaterialMap.cs", "new int[hist.Length]"):
        "色の平面の升の数の大きさ(定数。同じく、升ごとの山の番号)",
    ("Code/Core/Selection/Material/MaterialMap.cs", "new bool[cellOfRegion.Length]"):
        "領域の数の大きさ(余白のそばで決め直した領域の印)",
    ("Code/Core/Selection/Material/MaterialMap.cs", "new long[planeA.Length]"):
        "領域の数の大きさ(領域ごとの、同じ色とみなす升の番号)",
    ("Code/Core/Selection/Decision/PixelProcessor.MaterialSelection.cs", "new bool[selected.Length]"):
        "領域の数の大きさ(領域ごとの、統計に数えない領域の印)",
    ("Code/Core/Selection/Decision/PixelProcessor.MaterialSelection.cs", "new bool[scene.Materials.MaterialOfRegion.Length]"):
        "領域の数の大きさ(ツヤとして足した領域の印)",
    ("Code/Core/Selection/Material/FaceMap.cs", "new bool[selected.Length]"):
        "領域の数の大きさ(同じ色の選ばれた画素の過半に印がある領域)",
    ("Code/Core/Selection/Material/MaterialMap.Select.cs", "new bool[share.Length]"):
        "面の数の大きさ(面ごとの、塗るか)",
    ("Code/Core/Selection/Material/FaceMap.cs", "new int[face.Length]"):
        "領域の数の大きさ(領域ごとの、面の番号・面の中の部分の番号)",
    ("Code/Core/Selection/Material/MaterialMap.Tube.cs", "new double[selected.Length]"):
        "領域の数(KeepCoreAndSoftlyJoined の、戻すのに足りない接触の長さ)",
    ("Code/Core/Selection/Material/MaterialMap.Tube.cs", "new bool[core.Length]"):
        "領域の数(DropDarkParts が、つながりを 1 度ずつたどる印)",
    ("Code/Core/Selection/Material/MaterialMap.Sheet.cs", "new bool[selected.Length]"):
        "領域の数の大きさ(台紙に載った物をたどるときの、見た領域の印)",
    ("Code/Core/Selection/Material/MaterialMap.Sheet.cs", "new bool[skip.Length]"):
        "領域の数の大きさ(塗らずに残した台紙の印)",
    ("Code/Core/Selection/Material/MaterialMap.Sheet.cs", "new int[selected.Length]"):
        "領域の数の大きさ(領域ごとの、縁の先の部品の番号と、色の順に並べた領域の番号)",
    ("Code/Core/Selection/Material/MaterialMap.Select.cs", "new bool[selected.Length]"):
        "領域の数の長さ(4K で多くて数万)。画素数ではない",
    ("Code/Core/Selection/Material/MaterialMap.Tube.cs", "new int[selected.Length]"):
        "長さは領域の数。ぼけた小さい点を足すときの、塗った続きごとの外接矩形への参照(PatternBounds。候補の点があるときだけ作り、その場で捨てる)",
    ("Code/Core/Selection/Material/MaterialMap.Tube.cs", "new bool[selected.Length]"):
        "領域の数の長さ(4K で多くて数万)。画素数ではない",
    ("Code/Core/Selection/Decision/PixelProcessor.MaterialSelection.cs", "new bool[RowHasWall.Length]"):
        "行の数(画像の高さ)",
    ("Code/Automation/TextureColorSummary.cs", "new int[small.Length]"):
        "長辺 AnalysisMaxSide(256) 以下に縮めた画像の画素数。原本の大きさに依らず 6.6 万以下",
    ("Code/Automation/TextureColorSummary.cs", "new int[label.Length]"):
        "label は上の縮めた画像の塊の番号。同じく 6.6 万以下",
    ("Code/SentisIntegration/SentisMaskSuggestService.cs", "new float[src.Length]"):
        "デコーダの出力(低解像度のロジット 4×256×256 と予測スコア 4)。モデルで決まり、原本の大きさに依らない",
    ("Code/Core/AutoTune/ZoneAutoTuner.Normalize.cs", "new double[SB * VB]"):
        "彩度 × 明度の 2 次元ヒストグラムの bin の数",
    ("Code/Core/AutoTune/ZoneAutoTuner.Normalize.cs", "new int[SB * VB]"):
        "彩度 × 明度の 2 次元ヒストグラムの bin の数",
    ("Code/Automation/IrocaAutomation.Analysis.cs", "new float[indices.Length]"):
        "iroca_inspect の標本の数(CoverageSamples 前後か、聞かれた場所の 1 か所)",
    ("Code/Core/Masks/MaskRegionEdit.cs", "new float[strengths.Length]"):
        "ゾーンの数(strengths はゾーンごとの配列の配列)",
    ("Code/UI/PreviewView.Overlays.cs", "new Vector3[segs.Length]"):
        "重ね表示の線分の数",
    ("Code/UI/PreviewView.SceneHighlight.cs", "new bool[w * h]"):
        "Scene クリックの島の塗りの下絵。プレビューテクスチャの寸法(長辺 MaxSize 384 以下)で、原本の大きさに依らない",
    ("Code/Automation/TextureColorSummary.cs", "new Color32[sw * sh]"):
        "長辺 AnalysisMaxSide(256) か InspectThumbnailMaxSide(512) 以下に縮めた画像の画素数",
    ("Code/Core/Recolor/PixelProcessor.Achroma.cs", "new float[Bins * Steps + 1]"):
        "成分の地図の番号の数の大きさ(約 7,400。2 つ)",
    ("Code/Core/Preview/RecolorPreview.cs", "new Color32[panelW * panelH]"):
        "タイル 3 枚の横並び。比較パネルのタイル。長辺は maxTile 以下に縮めるので、原本の大きさに依らない",
    ("Code/Core/Preview/RecolorPreview.cs", "new Color32[tw * th]"):
        "比較パネルのタイル。長辺は maxTile 以下に縮めるので、原本の大きさに依らない",
    ("Code/Core/Masks/MaskRegionEdit.cs", "new int[(x1 - x0 + 1) * (y1 - y0 + 1)]"):
        "クリック位置の周りの小さな窓(半径 PaintedProbeRadius。5×5)",
    ("Code/Core/Editing/PaintHereNarrowing.cs", "new float[probe.Length]"):
        "右クリックの周りの小さな窓(MaskRegionEdit.PaintedProbeIndices。5×5)の強さ。範囲の強さは ReadChunk 個ずつ区切って読む",
    ("Code/Infra/PngFileDecoder.cs", "new byte[stride * _rowsPerBlock]"):
        "展開した行の束。行数は BlockBytes(64KB) ÷ 1 行のバイト数(1 行より大きくはしない)なので、高さに依らず 64KB か 1 行分",
    ("Code/UI/PresetsView.cs", "new bool[files.Length]"):
        "プリセットの一覧のファイルの数(このテクスチャで作ったかの印)",
    ("Code/UI/PresetsView.cs", "new int[files.Length]"):
        "プリセットの一覧のファイルの数(並べ替えの順番)",
    ("Code/Core/AutoTune/AutoTuneFlow.cs", "new bool[blobs.Length]"):
        "漏れの確かめの塊の数(多くても ZoneAutoTuner.LeakMaxBlobs の 2 倍 = 12)。塊ごとの「背景まで広がった」の印",
    ("Code/Core/AutoTune/AutoTuneFlow.cs", "new bool[props.Length]"):
        "漏れの確かめの塊の数(多くても 12)。塊ごとの「細かい提案が要る」の印",
    ("Code/Core/AutoTune/AutoTuneFlow.cs", "new bool[cands.Length]"):
        "線の段の候補の数(外す部品 1 つにつき多くても ZoneAutoTuner.LeakMaxBlobs = 6、部品は多くても 12)。候補ごとの「背景まで広がった」の印",
    ("Code/Infra/ZoneShareGrid.cs", "new int[gridW * gridH]"):
        "影の色を合わせるための粗い格子の点(ZoneShareGrid.TargetCells = 65536 以下。原本の大きさに依らない)",
    ("Code/Infra/ZoneShareGrid.cs", "new bool[samples.Length]"):
        "同じ粗い格子の点の数(65536 以下)。点ごとの「不透明か」の印",
    ("Code/Infra/ZoneShareGrid.cs", "new byte[(_counted.Length + 7) / 8]"):
        "同じ粗い格子の点の数(65536 以下)の印を 8 点ずつ詰めたもの(ファイルへ書く)",
    ("Code/Infra/ZoneShareGrid.cs", "new byte[zoneIds.Length]"):
        "ゾーンの数(ゾーンごとの取り分の配列の配列)",
    ("Code/Infra/ZoneShareGrid.cs", "new long[_zoneIds.Length]"):
        "ゾーンの数(ゾーンごとの取り分の合計)",
    ("Code/Infra/ShadowArea.cs", "new bool[grid.GridW * grid.GridH]"):
        "影の色を合わせるための粗い格子の点(65536 以下)。マテリアルが映す所の印",
    ("Code/UI/ZoomSteps.cs", "new float[(Stops.Length - 1) * StepsPerStop + 1]"):
        "プレビューのズームの刻みの表(185 個)",
}


def _strip(src: str) -> str:
    return _COMMENT.sub(" ", src)


def _split_top(expr: str, seps: str) -> list[str]:
    """括弧の外にある 1 文字の区切り（seps のどれか）で分ける。"""
    parts, depth, cur = [], 0, []
    for ch in expr:
        if ch in "([":
            depth += 1
        elif ch in ")]":
            depth -= 1
        if depth == 0 and ch in seps:
            parts.append("".join(cur))
            cur = []
        else:
            cur.append(ch)
    parts.append("".join(cur))
    return [p.strip() for p in parts if p.strip()]


def _is_product_of_variables(expr: str) -> bool:
    """定数でない 2 つ以上の項の積を含むか。括弧の中もたどる。"""
    expr = _CAST.sub("", expr).replace(">>", "+").replace("<<", "+")
    for term in _split_top(expr, "+-"):
        factors = _split_top(term, "*")
        variables = [f for f in factors if not _NUMBER.match(f.split("/")[0].strip())]
        if len(variables) >= 2:
            return True
        for f in factors:
            if f.startswith("(") and f.endswith(")") and _is_product_of_variables(f[1:-1]):
                return True
    return False


def _is_pixel_sized(size: str) -> bool:
    return _is_product_of_variables(size) or bool(_PIXEL_NAMES.search(size))


def _allocations(src: str) -> list[tuple[str, bool]]:
    """(正規化した確保の式, 画素数の大きさか) を出てきた順に返す。"""
    code = _strip(src)
    out = []
    for m in _NEW_ARRAY.finditer(code):
        size = " ".join(m.group(2).split())
        out.append((f"new {m.group(1)}[{size}]", _is_pixel_sized(size)))
    for m in _UNITY_PIXEL_API.finditer(code):
        out.append((f".{m.group(1)}()", True))
    return out


def _pixel_sized_in_code() -> Counter:
    found: Counter = Counter()
    for path in sorted(CODE_DIR.rglob("*.cs")):
        rel = path.relative_to(REPO_ROOT).as_posix()
        for expr, pixel in _allocations(path.read_text(encoding="utf-8")):
            if pixel and (rel, expr) not in NOT_PIXEL_SIZED:
                found[(rel, expr)] += 1
    return found


def _allowed() -> Counter:
    doc = json.loads(ALLOWED_PATH.read_text(encoding="utf-8"))
    return Counter({(rel, expr): n for rel, exprs in doc["allowed"].items() for expr, n in exprs.items()})


def test_detector():
    """見分け方が壊れて空一致で通ることがないよう、既知の入力で確かめる。"""
    src = (
        "var a = new bool[w * h];\n"              # 積
        "var b = new long[gw * gh * 4];\n"        # 定数を掛けた積
        "var c = new int[(x1 - x0 + 1) * (y1 - y0 + 1)];\n"
        "var d = new ulong[(len + 63) >> 6];\n"   # 画素数の名前（1 画素 1 ビット）
        "var e = new Color32[src.Length];\n"
        "var f = tex.GetPixels32();\n"
        "var g = new int[256];\n"                 # 定数
        "var h2 = new float[n * 3];\n"            # 定数を掛けただけ
        "var i = new int[h + 1];\n"               # 1 辺
        "var j = new int[rowOff[h]];\n"
        "var k = tex.GetRawTextureData<Color32>();\n"  # NativeArray
        "// new bool[w * h] はコメントなので数えない\n"
        "var s = \"new bool[w * h]\";\n"
    )
    got = _allocations(src)
    assert [e for e, p in got if p] == [
        "new bool[w * h]", "new long[gw * gh * 4]", "new int[(x1 - x0 + 1) * (y1 - y0 + 1)]",
        "new ulong[(len + 63) >> 6]", "new Color32[src.Length]", ".GetPixels32()"]
    assert [e for e, p in got if not p] == [
        "new int[256]", "new float[n * 3]", "new int[h + 1]", "new int[rowOff[h]]"]


def test_no_new_pixel_sized_managed_arrays():
    """一覧に無い（または一覧より多い）画素数の大きさの管理配列が無いこと。"""
    found, allowed = _pixel_sized_in_code(), _allowed()
    # 回帰の前提。パスや見分け方が壊れて 0 件になると、一覧の陳腐化の検査だけが落ちて原因が分かりにくい。
    assert sum(found.values()) >= 20, f"画素数の大きさの確保の列挙が異常です({sum(found.values())} 件)"
    over = sorted((k, n, allowed.get(k, 0)) for k, n in found.items() if n > allowed.get(k, 0))
    assert not over, (
        "画素数に比例する大きさの管理配列が増えました(ファイル, 式: 今の数 / 一覧の数):\n"
        + "\n".join(f"  {rel}: {expr}: {n} / {m}" for (rel, expr), n, m in over)
        + "\n  画素数の大きさのバッファは NativeWorkPool・NativePixels などヒープの外で持つ(計画の決まり 8)。"
        "\n  画素数の大きさでないのに拾われたなら、NOT_PIXEL_SIZED に理由つきで載せること。")


def test_allowed_list_only_shrinks():
    """一覧にあるのに無くなった・減った確保があれば、一覧も減らす（一覧が実際より大きいと、また増やせてしまう）。"""
    found, allowed = _pixel_sized_in_code(), _allowed()
    stale = sorted((k, m, found.get(k, 0)) for k, m in allowed.items() if found.get(k, 0) < m)
    assert not stale, (
        f"{ALLOWED_PATH.name} の数が実際より多い項目があります(ファイル, 式: 一覧の数 / 今の数):\n"
        + "\n".join(f"  {rel}: {expr}: {m} / {n}" for (rel, expr), m, n in stale)
        + "\n  減らした・移したなら、一覧の数を今の数へ下げる(0 なら項目ごと消す)。")


def test_allowed_files_have_reasons():
    """一覧のファイルごとに、なぜ残っているかが書いてあること(無くなったファイルの理由も残さない)。"""
    doc = json.loads(ALLOWED_PATH.read_text(encoding="utf-8"))
    allowed, reasons = set(doc["allowed"]), doc.get("reasons", {})
    assert allowed == set(reasons), f"理由が足りない・余っている: {sorted(allowed ^ set(reasons))}"
    assert all(r.strip() for r in reasons.values())


def test_exempt_folders():
    """T3 の対象外にしたフォルダ(exempt)が実在し、理由が書いてあること。対象外でも allowed で数え、増やさない。"""
    doc = json.loads(ALLOWED_PATH.read_text(encoding="utf-8"))
    for prefix, reason in doc.get("exempt", {}).items():
        assert prefix.endswith("/") and (REPO_ROOT / prefix).is_dir(), f"exempt のフォルダがありません: {prefix}"
        assert reason.strip(), f"exempt に理由がありません: {prefix}"


def test_not_pixel_sized_entries_still_exist():
    """NOT_PIXEL_SIZED の陳腐化を検出する（該当の確保が消えたら外す）。"""
    present = set()
    for path in sorted(CODE_DIR.rglob("*.cs")):
        rel = path.relative_to(REPO_ROOT).as_posix()
        present |= {(rel, e) for e, p in _allocations(path.read_text(encoding="utf-8")) if p}
    stale = sorted(set(NOT_PIXEL_SIZED) - present)
    assert not stale, f"NOT_PIXEL_SIZED に実在しない項目があります: {stale}"
