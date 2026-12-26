"""塗る範囲の選び方の製品の既定が、C# と開発用の測定器(dev_safe)で同じことを確かめる。

C# の正は SelectionDefaults.ForNewZones の初期値。測定器は Python の定数 1 つ(dev_safe の fixtures.DEFAULT_SELECTION)で
持ち、キャッシュの鍵・基準の凍結・承認がそれと比べる。食い違うと、既定と違う選び方の結果が基準になる。
dev_safe は公開リポに無いので、無い環境では飛ばす(import せず、ファイルを読むだけ)。
"""
from __future__ import annotations

import re
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
CSHARP = ROOT / "Code" / "Core" / "Settings" / "SelectionDefaults.cs"
FIXTURES = ROOT / "dev_safe" / "Tests" / "regression" / "fixtures.py"


def _product_default() -> str:
    text = CSHARP.read_text(encoding="utf-8-sig")
    m = re.search(r"\bSelectionMethod\s+ForNewZones\s*=\s*SelectionMethod\.(\w+)\s*;", text)
    assert m, "SelectionDefaults.ForNewZones の初期値が読めない"
    return m.group(1).lower()


def test_measuring_tools_use_the_product_default():
    product = _product_default()
    if not FIXTURES.is_file():
        pytest.skip("dev_safe が無い")
    text = FIXTURES.read_text(encoding="utf-8")
    m = re.search(r'^DEFAULT_SELECTION\s*=\s*"(\w+)"', text, re.M)
    assert m, "dev_safe の fixtures に DEFAULT_SELECTION が無い"
    assert m.group(1) == product, f"製品の既定は {product}、測定器の定数は {m.group(1)}"
    marker = re.search(r'^_SELECTION_TYPE\s*=\s*b"(\w+)"', text, re.M)
    assert marker and re.search(rf"\bclass {marker.group(1)}\b", CSHARP.read_text(encoding="utf-8-sig")), \
        "測定器が DLL を見分ける型の名前が、C# に無い"
