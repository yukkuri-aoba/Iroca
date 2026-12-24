"""決定論的な合成テクスチャ群（C# 自己ゴールデン回帰テスト用）。

画像バイナリはリポジトリに置かず、ここで再現生成する。すべて座標式（乱数なし）で
生成するので実行ごとに同一（Date/乱数の非決定性なし）。各関数は (H,W,4) uint8 RGBA を返す
（α は常に 255 = 不透明）。

狙い: 再着色パイプラインの各経路（ベタ塗り再着色 / 明度リマップ / AA 境界デコンタミ /
ハイライト帯 / 無彩背景の過検出 / グレーモード）を小さな入力で個別に踏ませ、C# 実装の
挙動変化（リグレッション）をゴールデンで捕捉する。
"""
from __future__ import annotations

import numpy as np


def _rgba(h: int, w: int) -> np.ndarray:
    img = np.zeros((h, w, 4), np.uint8)
    img[..., 3] = 255
    return img


def solid(rgb, h: int = 40, w: int = 40) -> np.ndarray:
    """単色ベタ。再着色（色相/彩度/明度写像）のみを踏む最小ケース。"""
    img = _rgba(h, w)
    img[..., 0], img[..., 1], img[..., 2] = rgb
    return img


def vertical_gradient(rgb_top, rgb_bottom, h: int = 48, w: int = 48) -> np.ndarray:
    """縦方向の線形グラデ。OkLab の 2 区間 L リマップ（陰影保持）を踏む。"""
    img = _rgba(h, w)
    t = np.linspace(0.0, 1.0, h)[:, None]
    for c in range(3):
        img[..., c] = np.clip(rgb_top[c] * (1.0 - t) + rgb_bottom[c] * t, 0, 255).astype(np.uint8)
    return img


def shaded_with_highlight(base_rgb, h: int = 48, w: int = 48) -> np.ndarray:
    """中央に明部スペキュラ（白寄り）を持つ球状の陰影。

    暗いターゲットでの明部の白暴走（OkLab ハイライト L キャップ）や、ハイライト帯/復元の
    経路を踏ませる。周辺=暗いシャドウ、中央=明るいハイライト、中心付近はさらに白へ寄る。
    """
    img = _rgba(h, w)
    yy, xx = np.mgrid[0:h, 0:w]
    cy, cx = (h - 1) / 2.0, (w - 1) / 2.0
    d = np.sqrt(((yy - cy) / (h / 2.0)) ** 2 + ((xx - cx) / (w / 2.0)) ** 2)
    v = np.clip(1.0 - d, 0.15, 1.0)                  # 明度プロファイル 0.15..1.0
    spec = np.clip(1.0 - d * 2.5, 0.0, 1.0) ** 2     # 中心付近だけ白へ
    for c in range(3):
        base = base_rgb[c] / 255.0 * v
        val = base * (1.0 - spec) + spec
        img[..., c] = np.clip(val * 255.0, 0, 255).astype(np.uint8)
    return img


def two_color_aa(rgb_a, rgb_b, h: int = 48, w: int = 48, ramp: int = 3) -> np.ndarray:
    """左 rgb_a / 右 rgb_b、境界に線形ブレンドの AA 帯。AA 境界デコンタミ経路を踏む。"""
    img = _rgba(h, w)
    edge = w // 2
    for x in range(w):
        if x < edge - ramp:
            t = 0.0
        elif x > edge + ramp:
            t = 1.0
        else:
            t = (x - (edge - ramp)) / float(2 * ramp)
        for c in range(3):
            img[:, x, c] = int(round(rgb_a[c] * (1.0 - t) + rgb_b[c] * t))
    return img


def chromatic_on_neutral(fg_rgb, bg_gray: int = 235, h: int = 48, w: int = 48) -> np.ndarray:
    """無彩（白っぽい）背景に有彩の円。白背景巻き込み（彩度整合ゲート）の検証用。"""
    img = _rgba(h, w)
    img[..., 0] = img[..., 1] = img[..., 2] = bg_gray
    yy, xx = np.mgrid[0:h, 0:w]
    cy, cx = (h - 1) / 2.0, (w - 1) / 2.0
    r = min(h, w) / 3.0
    inside = ((yy - cy) ** 2 + (xx - cx) ** 2) <= r * r
    for c in range(3):
        ch = img[..., c]
        ch[inside] = fg_rgb[c]
    return img


# ─── 実物に近い色の数（製品の Mono と ハーネスの .NET の突き合わせ用。2026-11-23） ───
# 上の絵は色の数がごく少なく、浮動小数の丸めの境目（× 255 が .5 の境目・しきい値ちょうど）に当たる色がほぼ無い。
# 実物のテクスチャは 1 枚に数千〜数百万の色があり、Unity の Mono（float の式を倍精度のまま次へ渡す）と .NET 8 で
# 値 1 の段差が出る（dev_safe/docs/runtime-parity-2026-11-23.md）。

def color_cube_tiles(tiles: int = 4, tile: int = 32) -> np.ndarray:
    """色の立方体を敷き詰めた絵。tiles×tiles 枚のタイルが青の段（0..255 を tiles² 段）で、タイルの中は
    赤を横・緑を縦に 0..255 で並べる（隣どうしは近い色なので、選択は塊になる）。128² で 16,384 色。"""
    h = w = tiles * tile
    img = _rgba(h, w)
    levels = tiles * tiles
    ramp = np.round(np.arange(tile) * (255.0 / (tile - 1))).astype(np.uint8)
    for ty in range(tiles):
        for tx in range(tiles):
            b = int(round((ty * tiles + tx) * 255.0 / (levels - 1)))
            ys, xs = ty * tile, tx * tile
            img[ys:ys + tile, xs:xs + tile, 0] = ramp[None, :]
            img[ys:ys + tile, xs:xs + tile, 1] = ramp[:, None]
            img[ys:ys + tile, xs:xs + tile, 2] = b
    return img


def mixture_band_tie(h: int = 24, w: int = 20, x0: int = 8) -> np.ndarray:
    """混色帯の「面の一部か」の判定（画素と背景の面の明るさの差 ≤ 24）が、ちょうど 24 に並ぶ絵。
    左は素材（列 x0 より左）、列 x0 は素材の外の 1 列、右は背景の面（行ごとに 3 色を繰り返す）。列 x0 の画素から
    見て、隣の背景の面の 3 画素の色の和が (224, 211, 312)（明るさ 83）、画素の明るさが 59 で、差がちょうど 24。
    背景の明るさを float の 1 演算ずつで求めると 83.0 になり、倍精度のまま足すと 1 ulp ずれる（Mono が 2026-11-23 に
    50 以上の段差で塗った並び）。"""
    img = _rgba(h, w)
    img[:, :x0, 0], img[:, :x0, 1], img[:, :x0, 2] = 20, 33, 56
    img[:, x0, 0], img[:, x0, 1], img[:, x0, 2] = 50, 51, 76
    bg = np.array([(74, 70, 104), (75, 70, 104), (75, 71, 104)], np.uint8)
    for y in range(h):
        img[y, x0 + 1:, :3] = bg[y % 3]
    return img


# ─── 端ケース（α・極端な寸法） ───
# 上の関数は α=255 固定・40〜48 px の正方形しか作らない。実テクスチャには透明部（UV の隙間）や
# 半透明の縁があり、ハーネスには 1 px 幅や奇数寸法も来うる。ここではそれらを作る。

def with_alpha_columns(img: np.ndarray) -> np.ndarray:
    """左端 α=0 から右端 α=255 まで、列ごとに α を線形に上げる（半透明の縁の代わり）。"""
    out = img.copy()
    w = out.shape[1]
    out[..., 3] = np.round(np.linspace(0, 255, w))[None, :].astype(np.uint8)
    return out


def transparent(img: np.ndarray) -> np.ndarray:
    """RGB はそのままで全画素 α=0（UV の隙間を色付きで塗ったテクスチャ相当）。"""
    out = img.copy()
    out[..., 3] = 0
    return out


def disc_on_clear_black(fg_rgb, h: int = 48, w: int = 48) -> np.ndarray:
    """(0,0,0,0) の透明背景に有彩の不透明円（背景を透明で抜いたテクスチャの典型）。"""
    img = chromatic_on_neutral(fg_rgb, 0, h, w)
    inside = (img[..., 0] == fg_rgb[0]) & (img[..., 1] == fg_rgb[1]) & (img[..., 2] == fg_rgb[2])
    img[..., 3] = np.where(inside, 255, 0).astype(np.uint8)
    return img
