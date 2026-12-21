# -*- coding: utf-8 -*-
"""新しい選択(IROCA_MATERIAL_SELECTION=1)で回した C# ハーネスの出力を expected_material/ へ書く。

Unity 実機の RuntimeParityMaterialTests が、新しい選択をテストの中で立てて製品経路へ通し、この出力(net8)と比べる。
旧い選択の expected/ とは別の置き場(選択が違えば出力が違うので混ぜない)。置き場は scripts/headless-run/expected_material/:
EditMode を試作のコミットで回す入口(remote_test.py の --code-from)が、製品コード・EditMode のテスト・ハーネスの 3 か所だけをそのコミットの
中身にして送るので、期待値もハーネスの隣に置く(scripts/golden は送られず、今の作業ツリーのまま)。意図した変更のときだけ作り直す。

  python scripts/golden/make_material_expected.py            # ハーネスを作ってあるとき。expected_material/ へ書く
  python scripts/golden/make_material_expected.py <dll> <出力先>   # 別の dll・別の出力先(テスト用 PC の実行用)
"""
from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import golden_lib as G  # noqa: E402

# 代表のケース: 実物に近い 2 枚(色の数の多い絵・淡い絵)・混色帯・縁の混色・なだらかな傾き。
LABELS = ["real_cube_chromatic_tuned", "real_cube_pale_tuned", "mixband_tie_lightness",
          "aa_red_green_to_blue", "grad_blue_to_white"]


def main(argv: list[str]) -> int:
    out_dir = G.REPO / "scripts" / "headless-run" / "expected_material"
    if len(argv) >= 2:
        G.HARNESS_DLL = Path(argv[0])
        out_dir = Path(argv[1])
    out_dir.mkdir(parents=True, exist_ok=True)
    work = out_dir / "_work"
    from PIL import Image
    import numpy as np
    done = 0
    for label, rgba, z, s in G.build_cases():
        if label not in LABELS:
            continue
        arr = G.run_csharp(rgba, z, s, work / label, env={"IROCA_MATERIAL_SELECTION": "1"})
        Image.fromarray(np.ascontiguousarray(arr), "RGBA").save(out_dir / f"{label}.png", optimize=True)
        done += 1
        print(label, "ok", flush=True)
    import shutil
    shutil.rmtree(work, ignore_errors=True)
    return 0 if done == len(LABELS) else 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
