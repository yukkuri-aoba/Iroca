"""C# 自己ゴールデン回帰テスト。

製品の唯一の正である C# 実装（PixelProcessor）の出力が、合成入力に対して気づかないうちに変化していないかを
検出する。Python 参照実装（dev_safe, 使い捨て）には依存しない。必要なのは dotnet + Unity
CoreModule DLL のみで、無ければ skip する。

  実行:        pytest scripts/golden/test_golden_csharp.py -q
  ゴールデン更新: python scripts/golden/golden_lib.py --force   （意図的変更・toolchain 更新時のみ）
                  旧い選択の側は --selection classic を足す

塗る範囲の選び方は、新しい material（golden_hashes.json・expected/）と旧い classic（golden_hashes_old.json・
expected_old/）の両方で回す。

ゴールデンは toolchain（Unity 2022.3.22f1 / dotnet ランタイム）に紐づくため、別環境ではハッシュが
変わりうる。主用途はローカル/開発者環境でのリグレッション検出（C# が改善サイクルの reset 等で
段を気づかないうちに失うのを防ぐ）。別 toolchain（CI の Linux）では IROCA_GOLDEN_TOLERANT=1 を立て、
ハッシュが合わないケースを expected/*.png との画素比較（丸め誤差の許容つき）で判定する。
"""
from __future__ import annotations

import os
import sys
from pathlib import Path

import pytest

# scripts/golden を import パスに（golden_lib / synth_textures は同ディレクトリ）。
sys.path.insert(0, str(Path(__file__).resolve().parent))

import golden_lib as G  # noqa: E402

_GOLDEN = {selection: G.load_golden(selection) for selection in G.SELECTIONS}
_CASES = G.build_cases()


def _regen(selection: str) -> str:
    """その選び方の期待値を作り直すコマンド。"""
    suffix = "" if selection == G.MATERIAL else f" --selection {selection}"
    return f"python scripts/golden/golden_lib.py{suffix}"


@pytest.fixture(scope="module")
def harness():
    # skip は「環境不備」だけに限定する。環境が揃っているのにビルドが失敗するのは
    # Code/ のコンパイルエラー（＝製品退行そのもの）なので fail で顕在化させる。
    G.require_toolchain()
    G.build_harness_or_fail()
    for selection in G.SELECTIONS:
        if not _GOLDEN[selection]:
            G.env_missing(f"{G.golden_file(selection).name} が未生成です。`{_regen(selection)}` で生成してください")
    return True


@pytest.fixture(scope="module")
def outputs(harness, tmp_path_factory):
    """各ケースの C# 出力を 1 回だけ計算して共有する（照合と性質検査で同じ出力を見る）。"""
    cache: dict[str, object] = {}

    def get(selection, label, rgba, zone, settings):
        key = f"{selection}_{label}"
        if key not in cache:
            cache[key] = G.run_csharp(rgba, zone, settings, tmp_path_factory.mktemp(key), selection=selection)
        return cache[key]
    return get


@pytest.mark.parametrize("label,rgba,zone,settings",
                         [pytest.param(*c, id=c[0]) for c in _CASES])
@pytest.mark.parametrize("selection", G.SELECTIONS)
def test_golden_matches(selection, label, rgba, zone, settings, outputs):
    out = outputs(selection, label, rgba, zone, settings)
    cur = G.output_hash(out)
    assert label in _GOLDEN[selection], (
        f"{label}: golden 未登録。新規ケースなら `{_regen(selection)}` で再生成してください")
    g = _GOLDEN[selection][label]
    assert list(out.shape) == g["shape"], (
        f"{label}: 出力 shape が変化 golden={g['shape']} current={list(out.shape)}")
    if cur != g["sha256"] and os.environ.get("IROCA_GOLDEN_TOLERANT") == "1":
        # 別 toolchain（CI の Linux）。ハッシュは libm の最下位ビット差でも変わるので、
        # 期待出力の画素と比べて丸め誤差の範囲なら通す。範囲外は挙動の変化として落とす。
        expected = G.load_expected(label, selection)
        assert expected is not None, (
            f"{label}: 期待出力 PNG がありません（{G.expected_path(label, selection)}）。"
            f"`{_regen(selection)}` で生成してください")
        max_diff, frac = G.compare_tolerant(out, expected)
        print(f"{label}: hash 不一致・許容比較 max_diff={max_diff} diff_frac={frac:.4%}")
        assert max_diff <= G.TOLERANT_MAX_ABS_DIFF and frac <= G.TOLERANT_MAX_DIFF_FRAC, (
            f"{label}: 期待出力との差が丸め誤差の範囲を超えています "
            f"(max_diff={max_diff} > {G.TOLERANT_MAX_ABS_DIFF} または "
            f"diff_frac={frac:.4%} > {G.TOLERANT_MAX_DIFF_FRAC:.2%})。C# の挙動が変化しています。")
        return
    assert cur == g["sha256"], (
        f"{label}: C# 出力が golden と不一致（C# の挙動が変化しています）。\n"
        f"  golden ={g['sha256'][:16]}…\n  current={cur[:16]}… shape={list(out.shape)}\n"
        f"  → 意図的なアルゴリズム変更なら `{_regen(selection)} --force` で再生成、\n"
        f"     想定外なら C# のリグレッション（段の欠落・定数ずれ等）を調査してください。")


@pytest.mark.parametrize("selection", G.SELECTIONS)
def test_output_is_deterministic(selection, harness, tmp_path):
    """C# 出力が同一入力で 2 回連続実行してバイト一致する（ゴールデン照合の前提）。"""
    label, rgba, zone, settings = _CASES[0]
    a = G.run_csharp(rgba, zone, settings, tmp_path / "a", selection=selection)
    b = G.run_csharp(rgba, zone, settings, tmp_path / "b", selection=selection)
    assert G.output_hash(a) == G.output_hash(b), f"{label}: C# 出力が非決定的（並列処理の順序依存?）"


@pytest.mark.parametrize("label,rgba,zone,settings",
                         [pytest.param(*c, id=c[0]) for c in _CASES])
@pytest.mark.parametrize("selection", G.SELECTIONS)
def test_alpha_is_preserved(selection, label, rgba, zone, settings, outputs):
    """再着色は色だけを変える。α（透明部・半透明の縁）を書き換えると描画結果そのものが壊れる。"""
    out = outputs(selection, label, rgba, zone, settings)
    changed = int((out[..., 3] != rgba[..., 3]).sum())
    assert changed == 0, f"{label}: α が {changed} 画素で変化しました"


_NEUTRAL = [c for c in _CASES if c[0] == "edge_gray_texture_red_sample"]


@pytest.mark.parametrize("label,rgba,zone,settings", [pytest.param(*c, id=c[0]) for c in _NEUTRAL])
@pytest.mark.parametrize("selection", G.SELECTIONS)
def test_neutral_texture_untouched_by_chromatic_sample(selection, label, rgba, zone, settings, outputs):
    """無彩だけのテクスチャに有彩スポイトを当てても、何も変わらないのが正。

    2026-09-24 に見つけた未達(デコンタミが 222 前後の灰を最大 16 段階暗くし、235 の白も最大 4 段階動かす)は、
    2026-10-03 の混色帯(境界の画素を被覆率で塗る。旧デコンタミは内部の固めだけ)で解消し、xfail を外した。
    同じ時に記録した chroma_on_white_to_blue の白地の動きは、下の
    test_neutral_ground_untouched_around_chromatic_part で固定している。
    """
    out = outputs(selection, label, rgba, zone, settings)
    diff = abs(out[..., :3].astype(int) - rgba[..., :3].astype(int)).max(axis=-1)
    assert int(diff.max()) == 0, (
        f"{label}: 選ばれるはずのない無彩画素が {int((diff > 0).sum())} 画素変化（最大 {int(diff.max())}）")


_ON_NEUTRAL = [c for c in _CASES if c[0] == "chroma_on_white_to_blue"]


@pytest.mark.parametrize("label,rgba,zone,settings", [pytest.param(*c, id=c[0]) for c in _ON_NEUTRAL])
@pytest.mark.parametrize("selection", G.SELECTIONS)
def test_neutral_ground_untouched_around_chromatic_part(selection, label, rgba, zone, settings, outputs):
    """無彩の地(235 の灰白)の上の有彩の部品をスポイトしても、部品から離れた地は変わらないのが正。

    2026-09-24 に見つけた未達(地が最大 5 段階暗くなる)は、彩度ガード OFF で主マッチが地を選んでいたもの。
    明部免除が「サンプルより明るく色相が近い画素」の距離を縮める際、R=G=B の色相は 0(=赤)になるので
    赤いサンプルでは灰白まで通っていた。2026-10-20 に「色のはっきりしたサンプルでは色味の無い画素を
    明部免除しない」(ColorZone.Match.cs)で解消した。部品の縁(2 画素以内)は混色帯の担当なので見ない。
    """
    out = outputs(selection, label, rgba, zone, settings)
    rgb = rgba[..., :3].astype(int)
    neutral = (rgb.max(axis=-1) == rgb.min(axis=-1))
    near_part = ~neutral
    for _ in range(2):  # 2 画素ぶん膨らませる(4 近傍)
        grown = near_part.copy()
        grown[1:] |= near_part[:-1]
        grown[:-1] |= near_part[1:]
        grown[:, 1:] |= near_part[:, :-1]
        grown[:, :-1] |= near_part[:, 1:]
        near_part = grown
    ground = neutral & ~near_part
    diff = abs(out[..., :3].astype(int) - rgb).max(axis=-1)
    assert int(ground.sum()) > 0
    assert int(diff[ground].max()) == 0, (
        f"{label}: 無彩の地が {int((diff[ground] > 0).sum())} 画素変化（最大 {int(diff[ground].max())}）")


def test_no_environment_variable_means_material(harness, tmp_path, monkeypatch):
    """選び方を書いていない zones JSON を、環境変数を何も渡さずに回すと、新しい選択（material）になる。"""
    differing = [c for c in _CASES
                 if _GOLDEN[G.MATERIAL][c[0]]["sha256"] != _GOLDEN[G.CLASSIC][c[0]]["sha256"]]
    assert differing, "2 つの選び方で出力の違うケースが無いので、どちらになったかを見分けられない"
    label, rgba, zone, settings = differing[0]
    # シェルに旧い選択の指定が残っていても、selection=None は変数を外して渡す。
    monkeypatch.setenv(G.SELECTION_ENV, "0")
    assert G.SELECTION_ENV not in G.harness_env(None)
    plain = G.output_hash(G.run_csharp(rgba, zone, settings, tmp_path / "plain", selection=None))
    material = G.output_hash(G.run_csharp(rgba, zone, settings, tmp_path / "material", selection=G.MATERIAL))
    classic = G.output_hash(G.run_csharp(rgba, zone, settings, tmp_path / "classic", selection=G.CLASSIC))
    assert material != classic, f"{label}: 前提が崩れた（2 つの選び方の出力が同じ）"
    assert plain == material, f"{label}: 環境変数なしの出力が material と違う（製品の既定が新しい選択でない）"
