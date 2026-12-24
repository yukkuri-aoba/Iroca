"""評価条件の定義。画像処理や pytest に依存せず承認ゲートからも利用する。"""
from __future__ import annotations

import hashlib
import json
import math
from pathlib import Path

# 被写体の名前は評価資産と一緒に非公開の dev_safe に置く。dev_safe の無い環境(公開 CI)では
# 空になり、被写体に依存しない整合検査だけが走る。
SUBJECTS_JSON = Path(__file__).resolve().parents[1] / "dev_safe" / "Tests" / "subjects.json"
_SUBJECT_DOC = (json.loads(SUBJECTS_JSON.read_text(encoding="utf-8"))
                if SUBJECTS_JSON.is_file() else {})
SUBJECTS: tuple[str, ...] = tuple(_SUBJECT_DOC.get("subjects", ()))
# 汎化を測るために調整から外しておく被写体（ホールドアウト）。2026-09-24 に枠を作り
# （ユーザー決定: 既存の被写体は動かさず、次に GT を足すときからここへ入れる）、2026-10-10 から
# subjects.json の holdout_subjects を読む（被写体名は SUBJECTS と同じく非公開側に置く）。
# SUBJECTS（回帰の床・審査ページ・視覚レビュー）とは交わらせない。交わると改善サイクル中に
# 個別の数字や画を見てしまい、ホールドアウトにならない。
# 見てよいのは採否判断のときだけで、dev_safe/scripts/holdout_eval.py が集計値だけを出し、
# 見た回数を dev_safe/Tests/Baselines/holdout_log.jsonl に残す（見るほどホールドアウトとして役に立たなくなるため）。
HOLDOUT_SUBJECTS: tuple[str, ...] = tuple(_SUBJECT_DOC.get("holdout_subjects", ()))
CLICKS = ("p25", "p50", "p95")
# 除外マスク付きの視覚レビューケース(subject_id -> 使うケース数。自動調整の後の状態に除外を与える)。選び方は visual_review.py。
MASKED_REVIEW_CASES: dict[str, int] = dict(_SUBJECT_DOC.get("masked_review_cases", {}))
WORKFLOWS = {
    # ウィンドウでクリックした直後(新しいゾーンの最初のプレビュー。自動調整なし。dev_safe/scripts/oneshot.py の状態 click)。
    # 2026-11-23(本体 b0d5cfec)からクリックは既定で自動調整までかけるので、ウィンドウでこの状態のまま塗られるのは
    # AI が使えないとき・クリックで自動調整する設定がオフのときだけ。label はパネルの絵に出るので変えていない
    "click": {"label": "クリック直後(自動調整なし)", "mask_role": "none", "mask_source": "none",
              "settings_source": "window_new_zone", "additional_action": "none"},
    "oneshot": {"label": "ワンショット", "mask_role": "evidence_only",
                "mask_source": "sam", "settings_source": "autotune",
                "additional_action": "none"},
    # 状態 (d): 自動調整の後に、塗り残しの所(正解の中でまだ塗れていない所のいちばん内側)を右クリック「ここも塗る」。
    # 塗り残しが無ければ右クリックしない。含めるかは製品の右クリックの処理が決める
    # (dev_safe/scripts/measure_evidence_autotune.run_assisted。2026-11-21 まで Python が拒否の規則を写していた。
    # 2026-11-22 まで右クリックは自動調整のクリックと同じ点 = もう塗れている所だった)
    "assisted_include": {"label": "AI提案を含める適用後", "mask_role": "evidence_and_include",
                         "mask_source": "sam", "settings_source": "autotune",
                         "additional_action": "right_click_paint_here"},
    "oracle_masked": {"label": "理想部位マスクによる上限性能", "mask_role": "exclude",
                      "mask_source": "psd_part_simulation", "settings_source": "legacy_autotune"},
    # 固定設定(fixtures.make_zone)の条件 fixed・fixed_excluded は 2026-11-23 に外した。固定設定を入口にした品質のテストと
    # パネルは 2026-11-21(C6)に 0 になり、読む所が無かった。固定設定そのものは合成の契約テストと abcheck の固定のシナリオが使う。
    "fallback": {"label": "従来の自動調整", "mask_role": "none", "mask_source": "none",
                 "settings_source": "legacy_autotune"},
}
# 採点は二本立て(2026-09-05 ユーザー決定「同じ色は部位が違っても一緒に染まる。残りはマスクで」):
#   strict = PSD 部位 GT どおり(iou / precision)。情報として凍結・併記する。
#   design = 対象と色で分離できない非対象画素(GT 許容 = dev_safe/Tests/regression/gt_tolerance.py、
#            尤度比 ≥ 1)を過検出の分母から外した値(iou_design / precision_design)。
# 満足判定と退行床は design 側。見逃し側(recall)に許容はない(ハイライト復帰は製品機能)。
# tolerated_frac = 変更画素のうち許容へ落ちた割合。床は置かず、緩みの監視用に凍結する。
# 基準(dev_safe/Tests/Baselines/generalization_reference.json。generalization_report.load_reference)と比べるときの余裕。
# pytest の床(test_oneshot_floor・test_assisted_include_floor)と視覚レビューの退行の判定(workflow_review)が同じ値を使う。
SELECTION_SLACK = {"iou_design": 0.02, "precision_design": 0.02, "recall": 0.03, "island": 0.005}
STRICT_METRICS = ("iou", "precision")
SELECTION_METRICS = ("iou", "precision", "recall", "island",
                     "iou_design", "precision_design", "tolerated_frac")
# 基準のファイルの表(BASELINES・load_baseline・validate_baseline)は 2026-11-21 の C6 の仕上げで外した。読んでいた
# refactor-pre の 3 つ(evidence_autotune・assisted_include・oneshot_vs_preset)は、1 つの基準と色の物差しへ移って消えた。
# 1 つの基準の節の揃いと有限さは generalization_report.load_reference が確かめる。


def validate_subject_split() -> None:
    """ホールドアウトが調整用の被写体と交わっていないこと。"""
    overlap = set(HOLDOUT_SUBJECTS) & set(SUBJECTS)
    if overlap:
        raise ValueError(f"ホールドアウトが SUBJECTS と重なっています: {sorted(overlap)}")
    if len(set(HOLDOUT_SUBJECTS)) != len(HOLDOUT_SUBJECTS):
        raise ValueError("HOLDOUT_SUBJECTS に重複があります")


def selection_violations(actual: dict, baseline: dict) -> list[str]:
    return [name for name, slack in SELECTION_SLACK.items()
            if not math.isfinite(actual[name]) or
            (actual[name] > baseline[name] + slack if name == "island"
             else actual[name] < baseline[name] - slack)]


def sha256(path: Path) -> str:
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def sha256_many(paths) -> dict[str, str]:
    """パスの並び → {str(パス): sha256}。資産(テクスチャ・GT・ONNX・埋め込み)とパネルを 1 つずつ直列に読んでいたので、
    スレッドで並べる(ハッシュの計算とファイルの読みは GIL を放す)。毎回すべて読む(結果を覚えない)のは同じ。
    読めないファイルがあれば、その例外をそのまま投げる。"""
    from concurrent.futures import ThreadPoolExecutor
    keys = list(dict.fromkeys(str(p) for p in paths))
    if not keys:
        return {}
    with ThreadPoolExecutor(max_workers=min(8, len(keys))) as pool:
        return dict(zip(keys, pool.map(lambda k: sha256(Path(k)), keys)))
