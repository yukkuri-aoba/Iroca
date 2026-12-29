"""C# 自己ゴールデン回帰テストの共有ロジック。

実 C# 実装（scripts/headless-run の Harness, AssemblyName=IrocaHeadless）を合成入力で走らせ、
出力ハッシュを golden（コミット済み golden_hashes.json）と照合する。

このプロジェクトでは **C# が製品の唯一の正** であり、Python(dev_safe/vacc_python) はアルゴリズム
試作のための使い捨てスキャフォールドである。よって「C#↔Python 一致」ではなく、
**C# 自身の出力が気づかないうちに変化していないか**（過去に実在した FillSmallHoles 段の消失・OkLab ハイライト
L キャップ欠落のようなリグレッション）を検出するのが本テストの目的。Python には一切依存しない
（必要なのは dotnet + Unity CoreModule DLL のみ）。

ゴールデンは toolchain（Unity 2022.3.22f1 / dotnet ランタイム）に紐づく。意図的にアルゴリズムを
変更したとき、または toolchain を更新したときは `python scripts/golden/golden_lib.py` で再生成する
（既存 golden と差分があるときは内容を列挙して止まる。確認のうえ --force を付ける）。

塗る範囲の選び方は 2 つ（新しい material と旧い classic。ColorZone.selectionMethod）あり、期待値は別々に持つ。
material が golden_hashes.json と expected/、classic が golden_hashes_old.json と expected_old/（作り直しは
`--selection classic`）。ハーネスを呼ぶときは選び方をいつも名指しし、シェルの環境変数を引き継がない（harness_env）。
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import struct
import subprocess
import sys
from pathlib import Path

import numpy as np

import synth_textures as S

# サブプロセスに timeout を渡さないと、ハーネスがハングしたとき pytest / pre-commit が
# 無期限に固まる（レビュー §6-15）。「遅い」と「止まっている」を区別するための上限で、
# 正常系の実測（1 ケース数秒）に対して十分な余裕を取ってある。
BUILD_TIMEOUT_S = int(os.environ.get("VACC_HARNESS_BUILD_TIMEOUT", "600"))
RUN_TIMEOUT_S = int(os.environ.get("VACC_HARNESS_RUN_TIMEOUT", "600"))
PROBE_TIMEOUT_S = int(os.environ.get("VACC_HARNESS_PROBE_TIMEOUT", "60"))

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
# ハーネスのビルドは tools/harness_build.py に一本化する（dev_safe の fixtures と同じロック・同じ規則。
# CoreCompile が飛んだ古い DLL を作り直す・ビルド中の編集で作り直す）。pytest の既定（-n 8）では golden の
# 各モジュールと dev_safe の回帰が別ワーカーで同じ csproj を同時にビルドしうるので、プロセスをまたいで排他する。
sys.path.insert(0, str(REPO / "tools"))
import harness_build as HB  # noqa: E402

HARNESS_CSPROJ = REPO / "scripts" / "headless-run" / "Harness.csproj"
HARNESS_DLL = REPO / "scripts" / "headless-run" / "bin" / "Release" / "IrocaHeadless.dll"
GOLDEN_FILE = HERE / "golden_hashes.json"
# 各ケースの期待出力そのもの（PNG, RGBA）。ハッシュは 1 ビットの差でも一致しないので、
# 別 OS（CI の Linux）では libm の最下位ビット差だけで全滅しうる。そこでは画素で比べて
# 「丸め誤差の範囲か、挙動の変化か」を分ける（compare_tolerant）。
EXPECTED_DIR = HERE / "expected"
# 各ケースの入力（PNG, RGBA）と zones JSON。Unity 実機（scripts/editor-tests の RuntimeParityTests）が
# 同じ入力を製品経路へ通し、expected/ と突き合わせるために使う。
CASES_DIR = HERE / "cases"

# 塗る範囲の選び方。ハーネスは、選び方を書いていないゾーンの既定を環境変数 IROCA_MATERIAL_SELECTION で替える。
MATERIAL = "material"   # 新しい選択（製品の既定）
CLASSIC = "classic"     # 旧い選択
SELECTIONS = (MATERIAL, CLASSIC)
SELECTION_ENV = "IROCA_MATERIAL_SELECTION"
_SELECTION_VALUE = {MATERIAL: "1", CLASSIC: "0"}
# 選び方ごとの (ハッシュのファイル, 期待出力の置き場)。入力と zones JSON（cases/）は共通。
_BASELINES = {
    MATERIAL: (GOLDEN_FILE, EXPECTED_DIR),
    CLASSIC: (HERE / "golden_hashes_old.json", HERE / "expected_old"),
}


def golden_file(selection: str = MATERIAL) -> Path:
    return _BASELINES[selection][0]


def harness_env(selection: str | None = MATERIAL, extra: dict | None = None) -> dict:
    """ハーネスへ渡す環境変数。シェルの IROCA_MATERIAL_SELECTION は引き継がず、selection で決める。

    None は変数を渡さない（製品の既定になる。それを確かめるテストだけが使う）。extra はほかの変数の追加分。
    """
    env = dict(os.environ)
    env.pop(SELECTION_ENV, None)
    if selection is not None:
        env[SELECTION_ENV] = _SELECTION_VALUE[selection]
    env.update(extra or {})
    return env

# 仕上がりのバージョン（Code/Infra/RecipeOutputVersion.cs の Current）。golden のハッシュがどのバージョンの仕上がりかを
# golden_hashes.json の outputVersion に持たせ、scripts/source_checks/test_recipe_output_version.py が Current と
# 一致することを見る（点検 D-1 の上げ忘れの防止）。作り直し（--force）は前の値を保ち、ハッシュが変わっても
# 勝手に上げない。上げるのはリリースの手順（docs/RELEASING.md の手順 1。Current と一緒に上げる）。
OUTPUT_VERSION_KEY = "outputVersion"
OUTPUT_VERSION_CS = REPO / "Code" / "Infra" / "RecipeOutputVersion.cs"
_OUTPUT_VERSION_DECL = re.compile(r"\bconst\s+int\s+Current\s*=\s*(\d+)\s*;")

# 別 toolchain での許容差。libm の ulp 差が uint8 への丸めを跨いだ画素だけが ±1 で動く想定。
# 段の欠落や定数ずれは多数の画素を大きく動かすので、この範囲には収まらない。
TOLERANT_MAX_ABS_DIFF = 2
TOLERANT_MAX_DIFF_FRAC = 0.01

# ── 正準 zone パラメータ（Harness の JSON スキーマ ZoneCfg と同名フィールド） ──
# 全フィールドを明示し、ケースごとに必要分だけ上書きする（既定値依存を避ける）。
CANON_ZONE = dict(
    name="Z",
    sample=(1.0, 1.0, 1.0),
    target=(0.0, 0.0, 0.0),
    tolerance=0.30,
    valueBlend=1.0,
    edgeSoftness=0.0,
    saturationStrictness=0.50,
    saturationGuard=0.0,
    chromaThreshold=0.05,
    shadowDesaturation=0.0,
    shadowForgivenessSatMin=0.05,
    shadowValueFloor=0.0,
    partSatCeiling=0.0,
    partHueBand=0.0,
    chromaCeiling=0.0,
    holeFillMargin=0.0,
    outputSaturation=1.0,
    highlightRecovery=False,
    highlightBandExpand=True,
    applyHighlightWash=False,
    autoRecolorAnchor=False,
    layerIndex=0,
)

# ── 正準 settings パラメータ（Harness の SettingsCfg と同名フィールド） ──
CANON_SETTINGS = dict(
    edgeFeather=0.0,
    antiAliasCleanup=3,
    holeFillPasses=5,
    holeFillMinNeighbors=4,
    relaxedSatMin=0.02,
    relaxedSatRamp=0.08,
    useDecontamination=True,
    decontaminationRadius=4,
)


def zone(**overrides) -> dict:
    z = dict(CANON_ZONE)
    z.update(overrides)
    return z


def settings(**overrides) -> dict:
    s = dict(CANON_SETTINGS)
    s.update(overrides)
    return s


# ─────────────────────────── raw I/O（自己完結） ───────────────────────────
def write_raw(path: Path, arr: np.ndarray) -> None:
    """[int32 w][int32 h][payload] 形式で書き出す。"""
    h, w = arr.shape[:2]
    with open(path, "wb") as f:
        f.write(struct.pack("<ii", w, h))
        f.write(np.ascontiguousarray(arr).tobytes())


def read_raw_rgba(path: Path) -> np.ndarray:
    with open(path, "rb") as f:
        w, h = struct.unpack("<ii", f.read(8))
        b = np.frombuffer(f.read(), np.uint8)
    return b.reshape(h, w, 4)


# ─────────────────────────── C# 経路 ───────────────────────────
def dotnet_available() -> bool:
    try:
        return subprocess.run(["dotnet", "--version"], capture_output=True, text=True,
                              timeout=PROBE_TIMEOUT_S).returncode == 0
    except (FileNotFoundError, OSError, subprocess.TimeoutExpired):
        return False


def _csproj_unity_defaults() -> tuple[str, str, str]:
    """Harness.csproj から (UnityVersion 既定, UnityManaged 既定テンプレート, DLL 相対パス) を読む。

    以前はこの 3 つを Python 側にハードコードして csproj を手書きミラーしていたが、
    csproj を変えたときミラーが陳腐化すると「DLL が無い」と誤判定して実 C# を走らせないまま
    テストが緑に見える（サイレント skip）。csproj を唯一の正として読む。
    """
    text = HARNESS_CSPROJ.read_text(encoding="utf-8")

    def prop(name: str) -> str:
        m = re.search(rf"<{name}\s+Condition=[^>]*>([^<]+)</{name}>", text)
        if not m:
            raise RuntimeError(
                f"Harness.csproj から {name} の既定値を読めません: {HARNESS_CSPROJ}")
        return m.group(1).strip()

    m = re.search(r"<HintPath>\$\(UnityManaged\)[\\/](.+?)</HintPath>", text)
    if not m:
        raise RuntimeError(f"Harness.csproj から Unity DLL の HintPath を読めません: {HARNESS_CSPROJ}")
    return prop("UnityVersion"), prop("UnityManaged"), m.group(1).strip()


def unity_dll() -> Path:
    """Harness が参照する Unity CoreModule DLL の場所（既定値は Harness.csproj。環境変数 UnityVersion / UnityManaged で上書き可）。"""
    default_version, managed_template, dll_rel = _csproj_unity_defaults()
    version = os.environ.get("UnityVersion", default_version)
    managed = os.environ.get("UnityManaged", managed_template.replace("$(UnityVersion)", version))
    return Path(managed) / dll_rel.replace("\\", "/")


def unity_dll_missing() -> str | None:
    """Harness が参照する Unity CoreModule DLL が無ければそのパスを返す（環境不備 = skip 対象）。

    既定値は Harness.csproj から読む（環境変数 UnityVersion / UnityManaged で上書き可）。
    これで「環境不備 (skip してよい)」と「Code/ のコンパイルエラー (fail すべき)」を
    テスト側で区別できる — 過去に DLL 名の陳腐化で実 C# を走らせないまま
    テストが緑に見えるサイレント skip 事故が起きている。
    """
    dll = unity_dll()
    return None if dll.exists() else str(dll)


def env_missing(message: str) -> None:
    """環境不備（dotnet / Unity DLL / golden 未生成）を pytest に伝える。

    ローカルでは skip。CI（IROCA_REQUIRE_HARNESS=1）は環境を揃えてから回すので、ここに来るのは
    設定の破損であり、skip のままだと「実 C# を一度も走らせずに緑」になる。そのため fail にする。
    """
    import pytest
    if os.environ.get("IROCA_REQUIRE_HARNESS") == "1":
        pytest.fail(message)
    pytest.skip(message)


def require_toolchain() -> None:
    """dotnet と Unity CoreModule DLL を確かめ、無ければ env_missing に渡す（環境不備 = skip 対象）。

    ハーネスや UnitRun を pytest から回すテストの共通の前段。確かめる順（dotnet → Unity DLL）と
    文言はテスト間で揃える。
    """
    if not dotnet_available():
        env_missing("dotnet が利用できません")
    missing = unity_dll_missing()
    if missing:
        env_missing(f"Unity CoreModule DLL がありません: {missing}")


def build_harness() -> tuple[bool, subprocess.CompletedProcess]:
    """ハーネスを作業ツリーのソースでビルドする（tools/harness_build.build_worktree。ロックと古い DLL の作り直しはそちら）。

    戻り値の CompletedProcess は失敗の出力を見せるためのもの（成功時は空）。
    """
    try:
        HB.build_worktree(with_samops=False)
    except HB.BuildFailed as e:
        return False, subprocess.CompletedProcess([], 1, stdout=f"{e}\n{e.output}", stderr="")
    return HARNESS_DLL.exists(), subprocess.CompletedProcess([], 0, stdout="", stderr="")


def build_harness_or_fail() -> None:
    """Harness をビルドし、失敗したら pytest を fail させる（require_toolchain の後に呼ぶ）。

    環境が揃っているのにビルドが失敗するのは Code/ のコンパイルエラー（＝製品退行そのもの）なので、
    skip でなく fail で顕在化させる。
    """
    import pytest
    ok, r = build_harness()
    if not ok:
        pytest.fail(
            "Harness ビルド失敗。dotnet と Unity DLL は存在するため、Code/ の"
            "コンパイルエラーの可能性が高い（サイレント skip にしない）:\n"
            f"{((r.stdout or '') + (r.stderr or ''))[-1500:]}")


def _zone_json(z: dict) -> dict:
    out = dict(z)
    out["sample"] = list(z["sample"])
    out["target"] = list(z["target"])
    return out


def run_csharp(rgba: np.ndarray, z: dict, s: dict, work: Path, env: dict | None = None,
               selection: str | None = MATERIAL) -> np.ndarray:
    """C# Harness を 1 ゾーン・除外なしで走らせ、出力 RGBA を返す。env は環境変数の追加分。selection は harness_env。

    rgba と戻り値は上の行から並ぶ配列（PNG と同じ）。製品は画素を下の行から並べて持つので、ハーネスへは上下を入れ替えて渡す。
    2026-12-29 まではそのまま渡していて、上下対称の絵で Unity の出力と 4 画素違っていた（同点を走査の順で決める所が鏡写しになる）。
    """
    work = Path(work)
    work.mkdir(parents=True, exist_ok=True)
    in_raw, mask_raw, out_raw, zj = work / "in.raw", work / "mask.raw", work / "out.raw", work / "z.json"
    write_raw(in_raw, np.flipud(rgba))
    write_raw(mask_raw, np.zeros(rgba.shape[:2], np.uint8))  # 全 0 = 除外なし
    zj.write_text(json.dumps({"zones": [_zone_json(z)], "settings": s}, ensure_ascii=False),
                  encoding="utf-8")
    r = subprocess.run(
        ["dotnet", str(HARNESS_DLL), str(in_raw), str(mask_raw), str(out_raw), "--zones", str(zj)],
        capture_output=True, text=True, encoding="utf-8", errors="replace",
        timeout=RUN_TIMEOUT_S, env=harness_env(selection, env))
    if r.returncode != 0:
        raise RuntimeError(f"Harness 実行失敗: {r.stderr}\n{r.stdout}")
    return np.flipud(read_raw_rgba(out_raw))


def output_hash(arr: np.ndarray) -> str:
    return hashlib.sha256(np.ascontiguousarray(arr).tobytes()).hexdigest()


def expected_path(label: str, selection: str = MATERIAL) -> Path:
    return _BASELINES[selection][1] / f"{label}.png"


def load_expected(label: str, selection: str = MATERIAL) -> np.ndarray | None:
    p = expected_path(label, selection)
    if not p.exists():
        return None
    from PIL import Image
    return np.array(Image.open(p).convert("RGBA"))


def save_case_input(label: str, rgba: np.ndarray, z: dict, s: dict) -> None:
    from PIL import Image
    CASES_DIR.mkdir(parents=True, exist_ok=True)
    Image.fromarray(np.ascontiguousarray(rgba), "RGBA").save(CASES_DIR / f"{label}.png", optimize=True)
    (CASES_DIR / f"{label}.zones.json").write_text(
        json.dumps({"zones": [_zone_json(z)], "settings": s}, ensure_ascii=False, indent=1) + "\n",
        encoding="utf-8")


def save_expected(label: str, arr: np.ndarray, selection: str = MATERIAL) -> None:
    from PIL import Image
    path = expected_path(label, selection)
    path.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(np.ascontiguousarray(arr), "RGBA").save(path, optimize=True)


def compare_tolerant(out: np.ndarray, expected: np.ndarray) -> tuple[int, float]:
    """(最大の画素値差, 差のある画素の割合) を返す。shape 不一致は呼び出し側で先に弾くこと。"""
    diff = np.abs(out.astype(np.int16) - expected.astype(np.int16))
    per_px = diff.max(axis=-1)
    return int(per_px.max()), float((per_px > 0).mean())


# ─────────────────────────── テストケース定義 ───────────────────────────
def build_cases() -> list[tuple[str, np.ndarray, dict, dict]]:
    """(label, rgba, zone, settings) のリスト。C# の主要経路を広く踏ませる。

    各ケースが異なるコード経路（基底再着色 / 無彩ターゲット / グレーモード / L リマップ /
    ハイライト復元 / ハイライト L / AA デコンタミ / 彩度ゲート / 暗部脱彩 / 出力彩度 / wash /
    アンカー正規化 / 彩度ガード）を主に踏むよう選んでいる。
    """
    def n(rgb):
        return tuple(c / 255.0 for c in rgb)

    cases: list[tuple[str, np.ndarray, dict, dict]] = []

    # 基底再着色（有彩→有彩）
    cases.append(("solid_red_to_blue",
                  S.solid((200, 50, 50)),
                  zone(sample=n((200, 50, 50)), target=n((40, 70, 200)), tolerance=0.35), settings()))
    cases.append(("solid_blue_to_orange",
                  S.solid((40, 70, 200)),
                  zone(sample=n((40, 70, 200)), target=n((230, 140, 30)), tolerance=0.35), settings()))

    # 有彩→無彩ターゲット（黒 / 白）
    cases.append(("solid_red_to_black",
                  S.solid((200, 50, 50)),
                  zone(sample=n((200, 50, 50)), target=n((10, 10, 10)), tolerance=0.35), settings()))
    cases.append(("solid_red_to_white",
                  S.solid((200, 50, 50)),
                  zone(sample=n((200, 50, 50)), target=n((240, 240, 240)), tolerance=0.35), settings()))

    # 無彩（グレー）サンプル → 有彩（C# グレーモード = 純 RGB 距離）
    cases.append(("solid_gray_to_red",
                  S.solid((130, 130, 130)),
                  zone(sample=n((130, 130, 130)), target=n((200, 40, 40)), tolerance=0.30), settings()))

    # 明度リマップ（グラデ）
    cases.append(("grad_red_to_green",
                  S.vertical_gradient((230, 60, 60), (70, 20, 20)),
                  zone(sample=n((150, 40, 40)), target=n((40, 160, 60)), tolerance=0.45), settings()))
    cases.append(("grad_blue_to_white",
                  S.vertical_gradient((40, 70, 200), (10, 18, 60)),
                  zone(sample=n((30, 52, 150)), target=n((240, 240, 240)), tolerance=0.50), settings()))

    # ハイライト復元（明部スペキュラ）
    cases.append(("hl_red_to_bright_yellow",
                  S.shaded_with_highlight((200, 40, 40)),
                  zone(sample=n((150, 30, 30)), target=n((230, 210, 40)), tolerance=0.50,
                       highlightRecovery=True), settings()))
    # ハイライト + 暗ターゲット（OkLab ハイライト L キャップ領域）
    cases.append(("hl_red_to_dark_navy",
                  S.shaded_with_highlight((200, 40, 40)),
                  zone(sample=n((150, 30, 30)), target=n((20, 25, 70)), tolerance=0.50,
                       highlightRecovery=True), settings()))
    # ハイライト wash 経路
    cases.append(("hl_red_to_blue_wash",
                  S.shaded_with_highlight((200, 40, 40)),
                  zone(sample=n((150, 30, 30)), target=n((40, 70, 200)), tolerance=0.50,
                       highlightRecovery=True, applyHighlightWash=True), settings()))

    # AA 境界デコンタミ
    cases.append(("aa_red_green_to_blue",
                  S.two_color_aa((210, 50, 50), (50, 180, 70)),
                  zone(sample=n((210, 50, 50)), target=n((40, 70, 200)), tolerance=0.30), settings()))

    # 無彩背景の過検出抑制（彩度整合ゲート）
    cases.append(("chroma_on_white_to_blue",
                  S.chromatic_on_neutral((210, 50, 50), 235),
                  zone(sample=n((210, 50, 50)), target=n((40, 70, 200)), tolerance=0.30), settings()))

    # 暗部脱彩
    cases.append(("solid_red_to_blue_shadowdesat",
                  S.vertical_gradient((230, 60, 60), (60, 16, 16)),
                  zone(sample=n((150, 40, 40)), target=n((40, 70, 200)), tolerance=0.45,
                       shadowDesaturation=0.35), settings()))

    # 出力彩度スケール
    cases.append(("solid_red_to_blue_outsat",
                  S.solid((200, 50, 50)),
                  zone(sample=n((200, 50, 50)), target=n((40, 70, 200)), tolerance=0.35,
                       outputSaturation=0.5), settings()))

    # 再着色アンカー正規化（既定 ON 経路を明示）
    cases.append(("grad_red_to_blue_anchor",
                  S.vertical_gradient((230, 60, 60), (70, 20, 20)),
                  zone(sample=n((90, 24, 24)), target=n((40, 70, 200)), tolerance=0.45,
                       autoRecolorAnchor=True), settings()))

    # 彩度ガード（高彩度サンプルで中性画素を hard reject）
    cases.append(("chroma_on_white_satguard",
                  S.chromatic_on_neutral((210, 50, 50), 235),
                  zone(sample=n((210, 50, 50)), target=n((40, 70, 200)), tolerance=0.40,
                       saturationGuard=0.5), settings()))

    # 非既定 chromaThreshold の出力ロック（W2）。他の全ケースは既定 chromaThreshold=0.05 のため、
    # chromaThreshold の plumbing（主経路 ColorZone と緩和経路 GetRelaxedMatchStrength の双方が
    # zone.chromaThreshold を使う）が壊れても検出できなかった。微かに tint した明るいグレー（sS≈0.10）を
    # 非既定 0.15 でグレーモードに入れる（sS=0.10 は 0.05 なら有彩分岐、0.15 ならグレー分岐）。W2 は
    # 緩和経路の chromaThreshold 焼き込み（0.05）を撤去し zone 値へ追従させた修正で、これはその値を
    # 通した出力を固定する。※このフィクスチャ自体の出力は主に主経路の分岐で決まる（緩和経路の寄与は
    # 小さい）ため、緩和経路専用のロックではなく chromaThreshold 全体の非既定回帰ガードとして機能する。
    cases.append(("nondefault_chromathreshold_graymode",
                  S.two_color_aa((200, 190, 180), (150, 60, 60)),
                  zone(sample=n((200, 190, 180)), target=n((40, 160, 60)), tolerance=0.35,
                       chromaThreshold=0.15), settings()))

    # 境界ぼかし(edgeFeather > 0)。ほかのケースは全部 0 で、ぼかしの段(GaussianBlur と後段の範囲の余白)を
    # 1 画素も踏んでいなかった。無彩の地の上の部品(ぼかしが部品の外へ広がる)と、デコンタミ OFF の 2 色の境界。
    cases.append(("feather_chroma_on_white_to_blue",
                  S.chromatic_on_neutral((210, 50, 50), 235),
                  zone(sample=n((210, 50, 50)), target=n((40, 70, 200)), tolerance=0.30),
                  settings(edgeFeather=1.5)))
    cases.append(("feather_aa_red_green_no_decontam",
                  S.two_color_aa((210, 50, 50), (50, 180, 70)),
                  zone(sample=n((210, 50, 50)), target=n((40, 70, 200)), tolerance=0.30),
                  settings(edgeFeather=2.0, useDecontamination=False)))

    # ─── 実物に近いシナリオ（Unity の Mono とハーネスの .NET の突き合わせ。2026-11-23） ───
    # 上のケースは色の数が少なくゾーンの値もきりがよいので、Mono（float の式を倍精度のまま次へ渡す）と .NET の丸めの
    # 違いが出る境目の値に当たらず、RuntimeParityTests が実物での食い違いを見逃していた（dev_safe/docs/runtime-parity-2026-11-23.md）。
    # 色の立方体を敷き詰めた絵を、自動調整の後のような端数のある値で塗る（有彩のサンプル = 混色帯・基準色の自動補正、
    # 淡い無彩寄りのサンプル = 無彩パス・成分ごとの地図）。値 1 の段差は出てよい（RuntimeParityTests の許容の中）。
    cube = S.color_cube_tiles()
    cases.append(("real_cube_chromatic_tuned", cube,
                  zone(sample=(0.7137255, 0.3058824, 0.2470588), target=(0.2196078, 0.6431373, 0.5490196),
                       tolerance=0.2731, valueBlend=0.9123, saturationStrictness=0.4137,
                       shadowDesaturation=0.2747, shadowForgivenessSatMin=0.0371, holeFillMargin=0.0412,
                       highlightRecovery=True, autoRecolorAnchor=True), settings()))
    cases.append(("real_cube_pale_tuned", cube,
                  zone(sample=(0.8509804, 0.8431373, 0.8352941), target=(0.2392157, 0.4156863, 0.7019608),
                       tolerance=0.2387, valueBlend=0.8961, saturationStrictness=0.3719,
                       shadowDesaturation=0.3113, chromaThreshold=0.0613,
                       highlightRecovery=True, autoRecolorAnchor=True), settings()))
    # 混色帯の「面の一部か」の判定が、しきい値ちょうど（明るさの差 24）に並ぶ絵（S.mixture_band_tie）。
    # 背景の面の明るさの丸めが実行系で割れると、素材の外の 1 列を塗るか塗らないかが変わる（2026-11-23 に Mono で
    # 最大 58 の段差。PixelProcessor.MixtureBand の判定を 1 演算ずつ丸めて揃えた）。
    cases.append(("mixband_tie_lightness", S.mixture_band_tie(),
                  zone(sample=n((20, 33, 56)), target=n((230, 150, 40)), tolerance=0.10), settings()))

    # ─── 端ケース（α・極端な寸法）。落ちない・気づかないうちに変わらないことを固定する ───
    red, blue = n((200, 50, 50)), n((40, 70, 200))
    red_zone = dict(sample=red, target=blue, tolerance=0.35)
    # 1 画素・1 行・1 列。連結成分・近傍処理・縮小の境界条件
    cases.append(("edge_1x1", S.solid((200, 50, 50), 1, 1), zone(**red_zone), settings()))
    cases.append(("edge_row_1x64", S.two_color_aa((200, 50, 50), (50, 180, 70), 1, 64),
                  zone(**red_zone), settings()))
    cases.append(("edge_col_64x1", S.vertical_gradient((230, 60, 60), (70, 20, 20), 64, 1),
                  zone(sample=n((150, 40, 40)), target=blue, tolerance=0.45), settings()))
    # 奇数・非正方の寸法でハイライト復元（中心・半径の丸め）
    cases.append(("edge_odd_23x37_highlight", S.shaded_with_highlight((200, 40, 40), 23, 37),
                  zone(sample=n((150, 30, 30)), target=n((230, 210, 40)), tolerance=0.50,
                       highlightRecovery=True), settings()))
    # α: 全透明 / 列ごとの半透明 / 透明黒背景の円
    cases.append(("edge_alpha_all_transparent", S.transparent(S.solid((200, 50, 50))),
                  zone(**red_zone), settings()))
    cases.append(("edge_alpha_columns", S.with_alpha_columns(S.solid((200, 50, 50))),
                  zone(**red_zone), settings()))
    cases.append(("edge_alpha_disc_on_clear_black", S.disc_on_clear_black((210, 50, 50)),
                  zone(sample=n((210, 50, 50)), target=blue, tolerance=0.30), settings()))
    # 無彩だけのテクスチャに有彩スポイト（何も選ばれないのが正）
    cases.append(("edge_gray_texture_red_sample", S.vertical_gradient((235, 235, 235), (40, 40, 40)),
                  zone(**red_zone), settings()))
    # 同じ空の選択で、基準色の自動補正(既定 ON)を通す。選択が 0 画素だと後段の範囲は空で、色の表が無い経路
    # (IROCA_NO_PALETTE=1・色の種類が多いテクスチャ)では基準色の推定が長さ 0 の作業配列を借りて例外で止まっていた
    # (点検 A-1)。test_palette_parity が表なしでも回すので、その経路もここで踏む。
    cases.append(("edge_gray_texture_red_sample_anchor", S.vertical_gradient((235, 235, 235), (40, 40, 40)),
                  zone(**red_zone, autoRecolorAnchor=True), settings()))

    return cases


# ─────────────────────────── ゴールデン I/O ───────────────────────────
def load_golden(selection: str = MATERIAL) -> dict:
    path = golden_file(selection)
    if not path.exists():
        return {}
    return json.loads(path.read_text(encoding="utf-8")).get("cases", {})


def csharp_output_version() -> int:
    """C# の仕上がりのバージョン（RecipeOutputVersion.Current）。"""
    m = _OUTPUT_VERSION_DECL.search(OUTPUT_VERSION_CS.read_text(encoding="utf-8"))
    if not m:
        raise ValueError(f"{OUTPUT_VERSION_CS} に `const int Current = <数>;` が見つからない")
    return int(m.group(1))


def load_output_version(path: Path | None = None) -> int | None:
    """golden_hashes.json の outputVersion（ファイルか欄が無ければ None）。"""
    path = path or GOLDEN_FILE
    if not path.exists():
        return None
    return json.loads(path.read_text(encoding="utf-8")).get(OUTPUT_VERSION_KEY)


def golden_doc(out_cases: dict, path: Path | None = None, selection: str = MATERIAL) -> dict:
    """ハッシュのファイルに書く中身。outputVersion は golden_hashes.json（新しい選択）だけが持ち、
    今のファイルの値を保つ（無ければ C# の Current）。"""
    if selection == CLASSIC:
        return {
            "_meta": {
                "note": "旧い選択（classic）の C# 自己ゴールデン。意図的変更・toolchain 更新時は "
                        "`python scripts/golden/golden_lib.py --selection classic --force` で再生成。"
                        "仕上がりの版（outputVersion）は golden_hashes.json が持つ。",
                "unity": "2022.3.22f1",
                "assembly": "IrocaHeadless",
            },
            "cases": dict(sorted(out_cases.items())),
        }
    kept = load_output_version(path)
    return {
        "_meta": {
            "note": "C# 自己ゴールデン（製品 C# の出力ハッシュ）。Python 非依存の回帰検出。"
                    "意図的変更・toolchain 更新時は `python scripts/golden/golden_lib.py --force` で再生成。"
                    "outputVersion はこのハッシュの仕上がりの版（Code/Infra/RecipeOutputVersion.cs の Current と同じ数。"
                    "再生成では保ち、上げるのはリリースの手順。docs/RELEASING.md）。",
            "unity": "2022.3.22f1",
            "assembly": "IrocaHeadless",
        },
        OUTPUT_VERSION_KEY: kept if kept is not None else csharp_output_version(),
        "cases": dict(sorted(out_cases.items())),
    }


def regenerate(force: bool = False, selection: str = MATERIAL) -> int:
    """全ケースを selection の選び方で C# に走らせ、その選び方のハッシュと期待出力を書き出す。toolchain 変更/意図的変更時に実行。

    既存 golden と差分があるときは、何が変わるのかを列挙したうえで --force を要求する。
    golden は「C# の出力が気づかないうちに変わっていないか」を見る唯一の基準なので、無警告の一括上書きを
    許すと、退行を焼き付けたことに誰も気づけない（レビュー 2026-08-06 §6-19）。
    """
    import tempfile

    if not dotnet_available():
        print("dotnet が見つかりません。中止。")
        return 1
    ok, r = build_harness()
    if not ok:
        print("Harness ビルド失敗（Unity DLL 不在?）:\n" + (r.stdout or "")[-800:])
        return 1

    out_cases: dict = {}
    out_arrays: dict[str, np.ndarray] = {}
    inputs: list[tuple[str, np.ndarray, dict, dict]] = []
    with tempfile.TemporaryDirectory() as td:
        work = Path(td)
        for label, rgba, z, s in build_cases():
            inputs.append((label, rgba, z, s))
            arr = run_csharp(rgba, z, s, work, selection=selection)
            out_arrays[label] = arr
            out_cases[label] = {"sha256": output_hash(arr), "shape": list(arr.shape)}
            print(f"  {label:32s} {out_cases[label]['sha256'][:16]} shape={out_cases[label]['shape']}")

    prev = load_golden(selection)
    changed = sorted(l for l in out_cases if l in prev
                     and prev[l].get("sha256") != out_cases[l]["sha256"])
    added = sorted(l for l in out_cases if l not in prev)
    removed = sorted(l for l in prev if l not in out_cases)

    if changed or removed:
        print("\n=== 既存 golden との差分 ===")
        for l in changed:
            print(f"  変化 {l:32s} {prev[l].get('sha256','?')[:16]} -> {out_cases[l]['sha256'][:16]}")
        for l in removed:
            print(f"  消滅 {l:32s} (ケース定義から無くなりました)")
        if not force:
            print(f"\n変化 {len(changed)} 件 / 消滅 {len(removed)} 件。"
                  "\nこれは『C# の出力が変わった』ことを意味する。意図した変更（アルゴリズム改善・"
                  "toolchain 更新）であることを確認したうえで、--force を付けて再実行すること。")
            return 2
        print("\n--force 指定のため上書きします。")
    if added:
        print(f"\n新規ケース {len(added)} 件: {', '.join(added)}")

    target = golden_file(selection)
    doc = golden_doc(out_cases, selection=selection)
    if changed:
        # 仕上がりの版は選び方で分けない(どちらの選び方のゾーンも利用者のレシピにある)。数は material 側の JSON だけが持つ。
        print(f"\n仕上がりの版 {OUTPUT_VERSION_KEY} は {load_output_version()} のまま保ちます。前のリリースのタグから"
              f"この版を上げていなければ、リリースの前に Code/Infra/RecipeOutputVersion.cs の Current と、{GOLDEN_FILE.name} の "
              f"{OUTPUT_VERSION_KEY} を一緒に 1 つ上げること（docs/RELEASING.md の手順 1）。")
    target.write_text(json.dumps(doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    expected_dir = _BASELINES[selection][1]
    for d in (expected_dir, CASES_DIR):
        for old in d.glob("*") if d.exists() else []:
            if old.name.split(".")[0] not in out_arrays:
                old.unlink()
    for label, arr in out_arrays.items():
        save_expected(label, arr, selection)
    for label, rgba, z, s in inputs:
        save_case_input(label, rgba, z, s)
    print(f"\n{len(out_cases)} 件を {target}・{expected_dir}・{CASES_DIR} に書き出しました。")
    return 0


if __name__ == "__main__":
    import argparse
    ap = argparse.ArgumentParser(description="golden の作り直し")
    ap.add_argument("--force", action="store_true", help="既存の golden と違っていても上書きする")
    ap.add_argument("--selection", choices=SELECTIONS, default=MATERIAL,
                    help="どちらの選び方の期待値を作り直すか（既定は material）")
    args = ap.parse_args()
    sys.exit(regenerate(force=args.force, selection=args.selection))
