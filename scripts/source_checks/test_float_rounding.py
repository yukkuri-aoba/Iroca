"""Code/Core の float の式が、1 演算ごとに (float) で丸めてあることを機械検査する。

Unity 2022.3 の Mono は float の式の途中を倍精度のまま次の演算へ渡し、.NET（テストのハーネス）は 1 演算ごとに float へ
丸める。同じソースでも、同点やしきい値ちょうどの判定が割れて、テストで確かめた絵と利用者の絵が変わる（2026-12-29 に、
4K の白い布で約 6,000 画素・最大 143 階調の違いが見つかった。色が整数なので、同点は珍しくない）。明示の (float) は
Mono でも丸めるので、どの演算にも書いてあれば、計算は両方で 1 ビットも違わない。

解析は scripts/float-check（.NET SDK に入っている Roslyn）。直すには:
    dotnet <FloatCheck.dll> <UnityEngine.CoreModule.dll> Code/Core Code/MaskSuggest/Ops --fix Code/
"""
from __future__ import annotations

import subprocess
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "scripts" / "golden"))
import golden_lib as G  # noqa: E402

PROJECT = REPO / "scripts" / "float-check" / "FloatCheck.csproj"
# ハーネスとテストが測る計算の置き場（scripts/headless-run/HarnessSources.props と同じ範囲）
TARGETS = (REPO / "Code" / "Core", REPO / "Code" / "MaskSuggest" / "Ops")

SAMPLE = """
using UnityEngine;
static class Sample {
    static float s_field;
    static float Product(float a, float b) => a * b;                       // return
    static float Local(float a, float b) { float c = a - b; return c; }    // local
    static bool Compare(float a, float b) => a * b > 1f;                   // compare
    static float Nested(float a, float b, float c) => (float)(a * b + c);  // operand
    static double Widen(float a, float b) => (double)(a / b);              // cast
    static float Call(float a, float b) => Mathf.Abs(a - b);               // argument
    static float Sum(float[] v) { float s = 0f; foreach (float x in v) { s += x; } return s; }  // compound
    static float Outside(float a, float b, float t) => Mathf.Lerp(a, b, t);                     // external
    static void Fine(float a, float b, float[] v) {
        v[0] = a * b;
        s_field = a + b;
        float c = (float)((float)(a * b) + 1f);
        int i = (int)c + 2 * 3;
        const float k = 2f * 3f;
        v[1] = Mathf.Max(c, k) + i;
    }
}
"""


@pytest.fixture(scope="module")
def check(tmp_path_factory):
    G.require_toolchain()
    scratch = tmp_path_factory.mktemp("float-check")
    b = subprocess.run(["dotnet", "build", str(PROJECT), "-nologo", "-v", "quiet", f"-p:CheckScratch={scratch}"],
                       capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=G.BUILD_TIMEOUT_S)
    dll = scratch / "bin" / "FloatCheck.dll"
    if b.returncode != 0 or not dll.exists():
        pytest.fail("FloatCheck のビルドに失敗:\n" + ((b.stdout or "") + (b.stderr or ""))[-1500:])

    def run(*dirs: Path) -> list[list[str]]:
        r = subprocess.run(["dotnet", str(dll), str(G.unity_dll()), *map(str, dirs)],
                           capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=G.RUN_TIMEOUT_S)
        assert r.returncode in (0, 1), f"FloatCheck が解析できない:\n{r.stderr[-1500:]}"
        return [ln.split("\t") for ln in r.stdout.splitlines()]
    return run


def test_detector_finds_each_kind(check, tmp_path):
    """見つける側が壊れて「0 件」で通ることがないよう、丸めていない式を種類ごとに 1 つずつ見つけられるか確かめる。"""
    (tmp_path / "Sample.cs").write_text(SAMPLE, encoding="utf-8")
    assert sorted(h[2] for h in check(tmp_path)) == sorted(
        ["return", "local", "compare", "operand", "cast", "argument", "compound", "external"])


def test_core_rounds_every_float_operation(check):
    hits = check(*TARGETS)
    shown = "\n".join(f"  {h[0]} {h[1]} [{h[2]}] {h[3]}" for h in hits[:30])
    assert not hits, (
        f"丸めずに次へ渡している float の式が {len(hits)} 件あります。Unity（Mono）とテスト（.NET）で結果が変わりうるので、"
        f"1 演算ごとに (float) を書いてください（直し方はこのファイルの冒頭）:\n{shown}")
