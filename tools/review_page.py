#!/usr/bin/env python3
"""視覚レビューの「承認した比較の変わった絵」を、後から見られるページの元にまとめる。

    python tools/review_page.py build [--keep 8] [--max-panels 24]

読むもの(どれも読むだけ):
  dev_safe/Tests/visual_review/approved.json         承認の時刻・note・測った中身
  dev_safe/Tests/visual_review/change_summary.json   状態 (b) の cases[*].changed(変わった画素数)
  dev_safe/Tests/visual_review/compare/*.png         状態 (b) のパネル
  dev_safe/Tests/workflow_review/review.json         状態 (a)(d) の cases[*].changed_from_snapshot / panel / workflow.label
  dev_safe/Tests/workflow_review/compare/*.png       状態 (a)(d) のパネル
  dev_safe/Tests/visual_review/page/artifact.json    あれば {slug, url}(親が書く)

書くもの(dev_safe/Tests/visual_review/page/):
  entries.json / index.html / publish_plan.json / p/<id>_<nn>.jpg

公開はしない(publish_plan.json を親が使う)。変更前が無いパネル(値が無い・null)は「変化あり」として扱う。
"""
from __future__ import annotations

import argparse
import json
import subprocess
import sys
from datetime import datetime, timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEV_SAFE = ROOT / "dev_safe"
VR = DEV_SAFE / "Tests" / "visual_review"
WR = DEV_SAFE / "Tests" / "workflow_review"
PAGE = VR / "page"
MAX_WIDTH = 1600
JPEG_QUALITY = 82


def _load(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


COMMIT_WINDOW_MIN = 90   # 承認からこの分数のうちに入ったコミットを「承認を載せたコミット」とみなす


def _git_head(repo: Path, approved_at: str, path: str | None = None) -> dict:
    """承認の後 COMMIT_WINDOW_MIN 分のうちで最初のコミット(承認を載せたコミット)。無ければ空(まだコミットされていない)。

    path を渡すと、そのファイルを変えたコミットだけを見る(検証側は承認の記録 approved.json を載せたコミット)。
    """
    until = (datetime.fromisoformat(approved_at) + timedelta(minutes=COMMIT_WINDOW_MIN)).isoformat()
    cmd = ["git", "-C", str(repo), "log", "--reverse", "--format=%H%x09%s",
           f"--after={approved_at}", f"--before={until}"] + (["--", path] if path else [])
    try:
        line = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", timeout=30).stdout.strip().splitlines()
    except (OSError, subprocess.SubprocessError):
        line = []
    if not line:
        return {"sha": "", "subject": ""}
    sha, _, subject = line[0].partition("\t")
    return {"sha": sha[:8], "subject": subject}


def collect_panels() -> tuple[list[dict], int]:
    """(変わったパネルの一覧, 変わらなかった数)。一覧は変化の大きい順(変更前なしが先頭)。"""
    changed: list[dict] = []
    unchanged = 0
    cs_path = VR / "change_summary.json"
    if cs_path.exists():
        for case, st in _load(cs_path).get("cases", {}).items():
            px = st.get("changed") if isinstance(st, dict) else None
            f = VR / "compare" / f"{case}_comparison.png"
            if px == 0:
                unchanged += 1
            elif f.exists():
                changed.append({"src": f, "title": case, "group": "自動調整の後(5 色・除外つき)", "changed_px": px})
    rv_path = WR / "review.json"
    if rv_path.exists():
        for case, st in _load(rv_path).get("cases", {}).items():
            px = st.get("changed_from_snapshot")
            name = st.get("panel")
            f = WR / "compare" / name if name else None
            if px == 0:
                unchanged += 1
            elif f is not None and f.exists():
                label = (st.get("workflow") or {}).get("label") or "窓の状態"
                changed.append({"src": f, "title": case, "group": label, "changed_px": px})
    changed.sort(key=lambda p: -(p["changed_px"] if isinstance(p["changed_px"], (int, float)) else float("inf")))
    return changed, unchanged


def entry_id(approved_at: str) -> str:
    return datetime.fromisoformat(approved_at).strftime("%Y%m%d-%H%M%S")


def save_jpeg(src: Path, dst: Path) -> None:
    from PIL import Image
    with Image.open(src) as im:
        im = im.convert("RGB")
        if im.width > MAX_WIDTH:
            im = im.resize((MAX_WIDTH, max(1, round(im.height * MAX_WIDTH / im.width))), Image.LANCZOS)
        dst.parent.mkdir(parents=True, exist_ok=True)
        im.save(dst, "JPEG", quality=JPEG_QUALITY, optimize=True)


def build(keep: int, max_panels: int) -> int:
    approved = _load(VR / "approved.json")
    at = approved["approved_at"]
    eid = entry_id(at)
    panels, unchanged = collect_panels()
    shown, omitted = panels[:max_panels], panels[max_panels:]

    PAGE.mkdir(parents=True, exist_ok=True)
    (PAGE / "p").mkdir(exist_ok=True)
    existing = {f"p/{f.name}" for f in (PAGE / "p").glob("*.jpg")}
    for old in (PAGE / "p").glob(f"{eid}_*.jpg"):
        old.unlink()
    out_panels = []
    for i, p in enumerate(shown, 1):
        rel = f"p/{eid}_{i:02d}.jpg"
        save_jpeg(p["src"], PAGE / rel)
        d = {"file": rel, "title": p["title"], "group": p["group"]}
        if p["changed_px"] is not None:
            d["changed_px"] = p["changed_px"]
        out_panels.append(d)

    entry = {
        "id": eid,
        "approved_at": at,
        "note": approved.get("note", ""),
        "main_head": _git_head(ROOT, at),
        "dev_safe_head": _git_head(DEV_SAFE, at, "Tests/visual_review/approved.json"),
        "counts": {"changed": len(panels), "unchanged": unchanged, "total": len(panels) + unchanged},
        "panels": out_panels,
        "omitted": {"count": len(omitted), "names": [p["title"] for p in omitted]},
    }

    ep = PAGE / "entries.json"
    entries = _load(ep) if ep.exists() else []
    entries = [e for e in entries if e.get("id") != eid] + [entry]
    entries.sort(key=lambda e: e["id"], reverse=True)
    # 残す件数は、絵のある件と無い件で別に数える(変化 0 の承認が続いても、ユーザーがまだ見ていない絵のある件を押し出さない)。
    kept, dropped, count = [], [], {True: 0, False: 0}
    for e in entries:
        has_panels = bool(e.get("panels"))
        count[has_panels] += 1
        (kept if count[has_panels] <= max(1, keep) else dropped).append(e)

    live = {p["file"] for e in kept for p in e["panels"]}
    for f in (PAGE / "p").glob("*.jpg"):  # 外した件・上限で減らした件の絵
        if f"p/{f.name}" not in live:
            f.unlink()
    remove = sorted(existing - live)
    ep.write_text(json.dumps(kept, ensure_ascii=False, indent=1), encoding="utf-8")

    artifact = {}
    ap = PAGE / "artifact.json"
    if ap.exists():
        try:
            artifact = _load(ap)
        except ValueError:
            artifact = {}
    data = json.dumps({"entries": kept, "artifact": artifact}, ensure_ascii=False).replace("</", "<\\/")
    (PAGE / "index.html").write_text(HTML.replace("__DATA__", data), encoding="utf-8")

    files = [{"as": "index.html", "path": str(PAGE / "index.html")}]
    for e in kept:
        for p in e["panels"]:
            if (PAGE / p["file"]).exists():  # 手元に無い絵は、ページに載せてある物をそのまま使う
                files.append({"as": p["file"], "path": str(PAGE / p["file"])})
    plan = {"files": files, "remove": remove}
    (PAGE / "publish_plan.json").write_text(json.dumps(plan, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"[review_page] 件 {len(kept)}(外した {len(dropped)})/ 今回 {eid}: 絵 {len(out_panels)} 枚"
          f"(入らなかった {len(omitted)})/ 変わらず {unchanged} / files {len(files)} remove {len(plan['remove'])}")
    print(f"[review_page] {PAGE / 'publish_plan.json'}")
    return 0


HTML = r"""<!DOCTYPE html>
<html lang="ja">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>視覚レビューの記録</title>
<meta name="claude:search" content="色替えツールの視覚レビューで承認した比較の記録ページ。承認のたびに、前と変わった絵とコメントを新しい順に並べる。各件にボタンで「問題なし」か「だめ(差し戻して)」を答え、一言も添えられる。答えは保存されて後から読める。">
<link rel="preconnect" href="https://fonts.googleapis.com">
<link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
<link href="https://fonts.googleapis.com/css2?family=Zen+Kaku+Gothic+New:wght@400;500;700&display=swap" rel="stylesheet">
<style>
:root {
  --bg: #f2f4f5; --surface: #ffffff; --ink: #172026; --muted: #5a6770; --line: #d3dade;
  --accent: #0b6b7d; --accent-soft: #e2f0f3; --on-accent: #ffffff;
  --ok: #1e7a4c; --bad: #b3412d; --part: #9a6408;
  --font-body: "Zen Kaku Gothic New", "Hiragino Sans", "Yu Gothic UI", "Meiryo", sans-serif;
}
@media (prefers-color-scheme: dark) {
  :root:not([data-theme="light"]) {
    color-scheme: dark;
    --bg: #11161a; --surface: #1a2125; --ink: #e5ebee; --muted: #98a5ac; --line: #2e393f;
    --accent: #5bbace; --accent-soft: #19323a; --on-accent: #06242b;
    --ok: #5fc591; --bad: #ee8b74; --part: #dfb25c;
  }
}
:root[data-theme="dark"] {
  color-scheme: dark;
  --bg: #11161a; --surface: #1a2125; --ink: #e5ebee; --muted: #98a5ac; --line: #2e393f;
  --accent: #5bbace; --accent-soft: #19323a; --on-accent: #06242b;
  --ok: #5fc591; --bad: #ee8b74; --part: #dfb25c;
}
* { box-sizing: border-box; }
html { -webkit-text-size-adjust: 100%; }
body { margin: 0; background: var(--bg); color: var(--ink); font-family: var(--font-body); font-size: 16px; line-height: 1.75; }
.wrap { max-width: 1120px; margin: 0 auto; padding: 0 20px 80px; display: flex; flex-direction: column; gap: 28px; }
h1, h2, h3 { margin: 0; line-height: 1.35; text-wrap: balance; }
h1 { font-size: 28px; } h2 { font-size: 20px; }
p { margin: 0; max-width: 46em; }
.muted { color: var(--muted); }
.num { font-variant-numeric: tabular-nums; }
.bar { position: sticky; top: 0; z-index: 5; background: var(--surface); border-bottom: 1px solid var(--line); }
.bar-in { max-width: 1120px; margin: 0 auto; padding: 10px 20px; display: flex; flex-wrap: wrap; gap: 8px 20px; align-items: center; font-size: 14px; }
.bar strong { font-size: 16px; }
.sync { color: var(--muted); }
.sync[data-s="ok"] { color: var(--ok); }
.sync[data-s="warn"] { color: var(--part); }
header.top { padding-top: 32px; display: flex; flex-direction: column; gap: 12px; }
.card { background: var(--surface); border: 1px solid var(--line); border-radius: 12px; padding: 18px; display: flex; flex-direction: column; gap: 12px; }
.card[data-done="1"] { border-color: var(--accent); }
.card-head { display: flex; gap: 12px; align-items: baseline; flex-wrap: wrap; }
.saved { margin-left: auto; font-size: 13px; color: var(--muted); min-height: 1.4em; }
.saved[data-s="ok"] { color: var(--ok); }
.saved[data-s="err"] { color: var(--bad); }
.facts { font-size: 14px; color: var(--muted); display: flex; flex-wrap: wrap; gap: 4px 18px; }
.facts b { color: var(--ink); font-variant-numeric: tabular-nums; }
.note { white-space: pre-wrap; background: var(--bg); border-radius: 8px; padding: 10px 12px; font-size: 14px; line-height: 1.7; max-width: none; }
.strip { display: flex; gap: 12px; overflow-x: auto; padding-bottom: 8px; }
.strip figure { margin: 0; flex: 0 0 auto; width: min(92vw, 1080px); display: flex; flex-direction: column; gap: 4px; }
.strip img { display: block; width: 100%; height: auto; border-radius: 8px; border: 1px solid var(--line); background: #181818; }
.strip figcaption { font-size: 12px; color: var(--muted); line-height: 1.5; word-break: break-all; }
.opts { display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 10px; }
button.opt { font: inherit; color: var(--ink); text-align: left; cursor: pointer; background: var(--bg); border: 2px solid var(--line); border-radius: 10px; padding: 10px 12px; font-weight: 700; }
button.opt:hover { border-color: var(--accent); }
button.opt[aria-pressed="true"]::before { content: "✓ "; }
button.opt[data-tone="ok"][aria-pressed="true"] { border-color: var(--ok); background: var(--accent-soft); }
button.opt[data-tone="bad"][aria-pressed="true"] { border-color: var(--bad); background: var(--accent-soft); }
button.opt:focus-visible, button.act:focus-visible, textarea:focus-visible { outline: 3px solid var(--accent); outline-offset: 2px; }
button.act { font: inherit; font-weight: 700; cursor: pointer; border-radius: 10px; padding: 8px 16px; border: 2px solid var(--accent); background: transparent; color: var(--accent); }
.row { display: flex; flex-wrap: wrap; gap: 12px; align-items: center; }
textarea { font: inherit; width: 100%; min-height: 64px; border: 1px solid var(--line); border-radius: 10px; padding: 8px 12px; background: var(--surface); color: var(--ink); resize: vertical; }
</style>
</head>
<body>
<div class="bar"><div class="bar-in">
  <span>未回答 <strong class="num" id="count">0</strong> 件 / 全 <span class="num" id="total">0</span> 件</span>
  <span class="sync" id="sync" data-s="">保存先につないでいます</span>
</div></div>
<div class="wrap">
<header class="top">
  <h1>視覚レビューの記録</h1>
  <p>色の塗り方を変えたとき、変わった絵を見て承認した記録です。新しい順に並んでいます。絵を見て、問題がなければ「問題なし」、気になる所があれば「だめ(差し戻して)」を押してください。一言も書けます。押すたびに保存されます。</p>
  <p class="muted" style="font-size:14px">絵は横に並んでいます。枠の中を横へ送ると次の絵が出ます。左上が元、中が変える前、右が変えた後です。</p>
</header>
<main id="entries" style="display:flex;flex-direction:column;gap:24px"></main>
</div>
<script type="application/json" id="data">__DATA__</script>
<script>
(function () {
  "use strict";
  var DATA = JSON.parse(document.getElementById("data").textContent);
  var ENTRIES = DATA.entries || [];
  var LS_KEY = "visual-review-answers-v1";
  var answers = {};   // id -> {choice, text, at, dirty}
  var pending = {};
  var db = null, definitive = false;

  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }
  function $(id) { return document.getElementById(id); }
  function fmtTime(s) { return String(s || "").replace("T", " ").slice(0, 16); }

  function loadLocal() {
    try {
      var raw = JSON.parse(localStorage.getItem(LS_KEY) || "{}");
      Object.keys(raw).forEach(function (id) {
        var a = raw[id];
        if (a && (a.choice === "ok" || a.choice === "ng")) answers[id] = { choice: a.choice, text: String(a.text || ""), at: String(a.at || ""), dirty: !!a.dirty };
      });
    } catch (e) { /* 使えなければ空で始める */ }
  }
  function saveLocal() { try { localStorage.setItem(LS_KEY, JSON.stringify(answers)); } catch (e) { /* 無くても動く */ } }

  function build() {
    var host = $("entries");
    if (!ENTRIES.length) host.appendChild(el("p", "muted", "まだ記録がありません。"));
    ENTRIES.forEach(function (e) {
      var c = el("article", "card"); c.id = "card-" + e.id;
      var h = el("div", "card-head");
      var subj = e.main_head && e.main_head.subject ? e.main_head.subject : (e.dev_safe_head && e.dev_safe_head.subject ? e.dev_safe_head.subject : "");
      h.appendChild(el("h2", "", subj || (fmtTime(e.approved_at) + " の承認")));
      var st = el("span", "saved"); st.id = "saved-" + e.id; h.appendChild(st);
      c.appendChild(h);
      var f = el("div", "facts");
      [["承認", fmtTime(e.approved_at)], ["変わった絵", (e.counts.changed) + " 枚"], ["変わらなかった", e.counts.unchanged + " 枚"]].forEach(function (kv) {
        var sp = el("span"); sp.appendChild(document.createTextNode(kv[0] + " ")); sp.appendChild(el("b", "", kv[1])); f.appendChild(sp);
      });
      [["本体", e.main_head], ["検証側", e.dev_safe_head]].forEach(function (kv) {
        if (kv[1] && kv[1].sha) f.appendChild(el("span", "", kv[0] + " " + kv[1].sha));
      });
      c.appendChild(f);
      if (e.note) c.appendChild(el("p", "note", e.note));
      if (e.panels.length) {
        var strip = el("div", "strip");
        e.panels.forEach(function (p, i) {
          var fig = el("figure");
          var img = el("img"); img.src = p.file; img.alt = p.title; img.loading = i < 2 ? "eager" : "lazy";
          fig.appendChild(img);
          fig.appendChild(el("figcaption", "", p.title + "(" + p.group + ")"));
          strip.appendChild(fig);
        });
        c.appendChild(strip);
      } else {
        c.appendChild(el("p", "muted", "この承認では、絵の変わった所はありませんでした。"));
      }
      if (e.omitted && e.omitted.count) {
        var names = e.omitted.names.slice(0, 40).join("、") + (e.omitted.names.length > 40 ? " ほか" : "");
        c.appendChild(el("p", "muted", "このほか、枚数の上限で載せなかった絵が " + e.omitted.count + " 枚あります: " + names));
      }
      var box = el("div", "opts"); box.setAttribute("role", "group");
      [["ok", "問題なし"], ["ng", "だめ(差し戻して)"]].forEach(function (o) {
        var b = el("button", "opt", o[1]); b.type = "button"; b.id = "opt-" + e.id + "-" + o[0]; b.dataset.tone = o[0];
        b.setAttribute("aria-pressed", "false");
        b.addEventListener("click", function () {
          var a = answers[e.id];
          choose(e.id, a && a.choice === o[0] ? null : o[0]);
        });
        box.appendChild(b);
      });
      c.appendChild(box);
      var ta = el("textarea"); ta.id = "text-" + e.id; ta.maxLength = 2000; ta.placeholder = "一言(書かなくてもよい)";
      ta.setAttribute("aria-label", "一言");
      ta.addEventListener("input", function () {
        var a = answers[e.id]; if (a) { a.text = ta.value; a.dirty = true; saveLocal(); }
      });
      c.appendChild(ta);
      var row = el("div", "row");
      var sv = el("button", "act", "保存"); sv.type = "button";
      sv.addEventListener("click", function () {
        if (!answers[e.id]) { setSaved(e.id, "err", "先に「問題なし」か「だめ」を押してください"); return; }
        answers[e.id].text = ta.value; answers[e.id].at = new Date().toISOString(); answers[e.id].dirty = true;
        saveLocal(); write(e.id);
      });
      row.appendChild(sv); c.appendChild(row);
      host.appendChild(c);
    });
    $("total").textContent = String(ENTRIES.length);
  }

  function render() {
    var done = 0;
    ENTRIES.forEach(function (e) {
      var a = answers[e.id];
      ["ok", "ng"].forEach(function (v) { $("opt-" + e.id + "-" + v).setAttribute("aria-pressed", a && a.choice === v ? "true" : "false"); });
      $("card-" + e.id).dataset.done = a ? "1" : "";
      var ta = $("text-" + e.id);
      if (a && document.activeElement !== ta && ta.value !== a.text) ta.value = a.text;
      if (a) done++;
    });
    $("count").textContent = String(ENTRIES.length - done);
  }
  function setSaved(id, s, text) { var e = $("saved-" + id); if (e) { e.dataset.s = s; e.textContent = text; } }
  function setSync(s, text) { var e = $("sync"); e.dataset.s = s; e.textContent = text; }

  function write(id) {
    if (!db) { setSaved(id, "", "この端末に保存"); return; }
    var prev = pending[id] || Promise.resolve();
    var p = prev.then(function () {
      var a = answers[id];
      var ref = db.doc("reviews/" + id);
      if (!a) return ref.delete();
      return ref.set({ id: id, choice: a.choice, text: a.text, at: a.at });
    }).then(function () {
      if (answers[id]) { answers[id].dirty = false; setSaved(id, "ok", "保存しました"); } else { setSaved(id, "", "取り消しました"); }
      saveLocal();
    }, function () {
      setSaved(id, "err", "保存できませんでした");
      setSync("warn", "保存できません。この端末には残っています");
    }).then(function () { if (pending[id] === p) delete pending[id]; render(); });
    pending[id] = p;
    setSaved(id, "", "保存中…");
  }
  function choose(id, v) {
    if (v == null) { delete answers[id]; $("text-" + id).value = ""; } else {
      answers[id] = { choice: v, text: $("text-" + id).value, at: new Date().toISOString(), dirty: true };
    }
    saveLocal(); render(); write(id);
  }

  function onRemote(snap) {
    var seen = {};
    var known = {}; ENTRIES.forEach(function (e) { known[e.id] = true; });
    snap.docs.forEach(function (d) {
      if (!d.exists) return;
      var v = d.data() || {};
      if (!known[d.id] || (v.choice !== "ok" && v.choice !== "ng")) return;
      seen[d.id] = true;
      if (pending[d.id] || (answers[d.id] && answers[d.id].dirty)) return;
      answers[d.id] = { choice: v.choice, text: String(v.text || ""), at: String(v.at || ""), dirty: false };
    });
    if (!snap.metadata.fromCache) {
      definitive = true;
      ENTRIES.forEach(function (e) { var a = answers[e.id]; if (a && !a.dirty && !seen[e.id] && !pending[e.id]) delete answers[e.id]; });
      setSync("ok", "保存先につながっています");
    }
    saveLocal(); render();
  }

  function waitClaude() {
    return new Promise(function (res) {
      var n = 0;
      (function tick() {
        if (window.claude && typeof window.claude.use === "function") return res(window.claude);
        if (++n > 150) return res(null);
        setTimeout(tick, 100);
      })();
    });
  }
  function connect() {
    waitClaude().then(function (c) { return c ? c.use("db") : null; }).then(function (ns) {
      if (!ns) { setSync("warn", "保存できません。この端末には残ります"); return; }
      db = ns;
      var timer = setTimeout(function () { if (!definitive) setSync("warn", "保存先の返事がありません。答えはこの端末に残っています"); }, 10000);
      db.collection("reviews").onSnapshot(function (snap) {
        if (!snap.metadata.fromCache) clearTimeout(timer);
        onRemote(snap);
      }, function () {
        clearTimeout(timer);
        setSync("warn", "保存できません。この端末には残ります");
      });
    }).catch(function () { setSync("warn", "保存できません。この端末には残ります"); });
  }

  loadLocal();
  build();
  render();
  connect();
})();
</script>
</body>
</html>
"""


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)
    b = sub.add_parser("build", help="承認の記録からページの元を作る")
    b.add_argument("--keep", type=int, default=8, help="残す件数(新しい順。絵のある件と無い件で別に数える)")
    b.add_argument("--max-panels", type=int, default=24, help="1 件に載せる絵の上限")
    args = ap.parse_args()
    if args.cmd == "build":
        return build(args.keep, args.max_panels)
    return 2


if __name__ == "__main__":
    sys.exit(main())
