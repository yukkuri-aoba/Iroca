"""C# 自己ゴールデン回帰テスト。

製品の唯一の正である C# 実装（PixelProcessor）の出力が、合成入力に対して気づかないうちに変化していないかを
検出する。Python 参照実装（dev_safe, 使い捨て）には依存しない。必要なのは dotnet + Unity
CoreModule DLL のみで、無ければ skip する。

  実行:        pytest scripts/golden/test_golden_csharp.py -q
  ゴールデン更新: python scripts/golden/golden_lib.py --force   （意図的変更・toolchain 更新時のみ）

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

_GOLDEN = G.load_golden()
_CASES = G.build_cases()


@pytest.fixture(scope="module")
def harness():
    # skip は「環境不備」だけに限定する。環境が揃っているのにビルドが失敗するのは
    # Code/ のコンパイルエラー（＝製品退行そのもの）なので fail で顕在化させる。
    G.require_toolchain()
    G.build_harness_or_fail()
    if not _GOLDEN:
        G.env_missing("golden_hashes.json が未生成です。`python scripts/golden/golden_lib.py` で生成してください")
    return True


@pytest.fixture(scope="module")
def outputs(harness, tmp_path_factory):
    """各ケースの C# 出力を 1 回だけ計算して共有する（照合と性質検査で同じ出力を見る）。"""
    cache: dict[str, object] = {}

    def get(label, rgba, zone, settings):
        if label not in cache:
            cache[label] = G.run_csharp(rgba, zone, settings, tmp_path_factory.mktemp(label))
        return cache[label]
    return get


@pytest.mark.parametrize("label,rgba,zone,settings",
                         [pytest.param(*c, id=c[0]) for c in _CASES])
def test_golden_matches(label, rgba, zone, settings, outputs):
    out = outputs(label, rgba, zone, settings)
    cur = G.output_hash(out)
    assert label in _GOLDEN, (
        f"{label}: golden 未登録。新規ケースなら `python scripts/golden/golden_lib.py` で再生成してください")
    g = _GOLDEN[label]
    assert list(out.shape) == g["shape"], (
        f"{label}: 出力 shape が変化 golden={g['shape']} current={list(out.shape)}")
    if cur != g["sha256"] and os.environ.get("IROCA_GOLDEN_TOLERANT") == "1":
        # 別 toolchain（CI の Linux）。ハッシュは libm の最下位ビット差でも変わるので、
        # 期待出力の画素と比べて丸め誤差の範囲なら通す。範囲外は挙動の変化として落とす。
        expected = G.load_expected(label)
        assert expected is not None, (
            f"{label}: 期待出力 PNG がありません（{G.expected_path(label)}）。"
            "`python scripts/golden/golden_lib.py` で生成してください")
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
        f"  → 意図的なアルゴリズム変更なら `python scripts/golden/golden_lib.py --force` で再生成、\n"
        f"     想定外なら C# のリグレッション（段の欠落・定数ずれ等）を調査してください。")


def test_output_is_deterministic(harness, tmp_path):
    """C# 出力が同一入力で 2 回連続実行してバイト一致する（ゴールデン照合の前提）。"""
    label, rgba, zone, settings = _CASES[0]
    a = G.run_csharp(rgba, zone, settings, tmp_path / "a")
    b = G.run_csharp(rgba, zone, settings, tmp_path / "b")
    assert G.output_hash(a) == G.output_hash(b), f"{label}: C# 出力が非決定的（並列処理の順序依存?）"


@pytest.mark.parametrize("label,rgba,zone,settings",
                         [pytest.param(*c, id=c[0]) for c in _CASES])
def test_alpha_is_preserved(label, rgba, zone, settings, outputs):
    """再着色は色だけを変える。α（透明部・半透明の縁）を書き換えると描画結果そのものが壊れる。"""
    out = outputs(label, rgba, zone, settings)
    changed = int((out[..., 3] != rgba[..., 3]).sum())
    assert changed == 0, f"{label}: α が {changed} 画素で変化しました"


_NEUTRAL = [c for c in _CASES if c[0] == "edge_gray_texture_red_sample"]


@pytest.mark.parametrize("label,rgba,zone,settings", [pytest.param(*c, id=c[0]) for c in _NEUTRAL])
def test_neutral_texture_untouched_by_chromatic_sample(label, rgba, zone, settings, outputs):
    """無彩だけのテクスチャに有彩スポイトを当てても、何も変わらないのが正。

    2026-09-24 に見つけた未達(デコンタミが 222 前後の灰を最大 16 段階暗くし、235 の白も最大 4 段階動かす)は、
    2026-10-03 の混色帯(境界の画素を被覆率で塗る。旧デコンタミは内部の固めだけ)で解消し、xfail を外した。
    同じ時に記録した chroma_on_white_to_blue の白地の動きは、下の
    test_neutral_ground_untouched_around_chromatic_part で固定している。
    """
    out = outputs(label, rgba, zone, settings)
    diff = abs(out[..., :3].astype(int) - rgba[..., :3].astype(int)).max(axis=-1)
    assert int(diff.max()) == 0, (
        f"{label}: 選ばれるはずのない無彩画素が {int((diff > 0).sum())} 画素変化（最大 {int(diff.max())}）")


_ON_NEUTRAL = [c for c in _CASES if c[0] == "chroma_on_white_to_blue"]


@pytest.mark.parametrize("label,rgba,zone,settings", [pytest.param(*c, id=c[0]) for c in _ON_NEUTRAL])
def test_neutral_ground_untouched_around_chromatic_part(label, rgba, zone, settings, outputs):
    """無彩の地(235 の灰白)の上の有彩の部品をスポイトしても、部品から離れた地は変わらないのが正。

    2026-09-24 に見つけた未達(地が最大 5 段階暗くなる)は、彩度ガード OFF で主マッチが地を選んでいたもの。
    明部免除が「サンプルより明るく色相が近い画素」の距離を縮める際、R=G=B の色相は 0(=赤)になるので
    赤いサンプルでは灰白まで通っていた。2026-10-20 に「色のはっきりしたサンプルでは色味の無い画素を
    明部免除しない」(ColorZone.Match.cs)で解消した。部品の縁(2 画素以内)は混色帯の担当なので見ない。
    """
    out = outputs(label, rgba, zone, settings)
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
