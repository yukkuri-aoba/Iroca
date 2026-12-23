/* いろか マニュアルの目次・検索・言語切替・実演デモ・動画 */
(() => {
  'use strict';

  const DATA = JSON.parse(document.getElementById('manual-data').textContent);
  // 原稿がある言語だけが載る（docs/manual/build_manual.py）。先頭が既定。
  const LANGS = DATA.langs;

  const T = {
    ja: {
      manual: 'マニュアル', search: '検索', toc: '目次', other: 'EN',
      noHit: '「%s」に当てはまる項目はありません',
      footNote: 'いろか %s のマニュアルです。いつも最新の版の説明なので、古い版では画面や項目が違うことがあります。',
      changelog: '変更履歴', fontNote: '書体: M PLUS Rounded 1c（SIL Open Font License 1.1）',
      lead: 'はじめて使うときは<a class="cta" href="#quickstart">はじめての色替え</a>',
      video: '紹介動画（1 分 33 秒・YouTube）', onpage: 'この章',
    },
    en: {
      manual: 'User Manual', search: 'Search', toc: 'Contents', other: '日本語',
      noHit: 'Nothing matches “%s”',
      footNote: 'Manual for Iroca %s. It always describes the latest version, so older versions may look different.',
      changelog: 'Changelog', fontNote: 'Typeface: M PLUS Rounded 1c (SIL Open Font License 1.1)',
      lead: 'New to Iroca?<a class="cta" href="#quickstart">Quick start</a>',
      video: 'Intro video (1:33, YouTube, Japanese captions)', onpage: 'On this page',
    },
  };

  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const store = {
    get(k, d) { try { return localStorage.getItem(k) ?? d; } catch { return d; } },
    set(k, v) { try { localStorage.setItem(k, v); } catch { /* private mode */ } },
    remove(k) { try { localStorage.removeItem(k); } catch { /* private mode */ } },
  };

  const root = document.documentElement;
  const toc = $('#toc');
  const rail = $('#onpage');   // 広い画面の右の列: 今の章の小見出し
  const qInput = $('#q');
  const qClear = $('#q-clear');
  const noHit = $('#no-hit');
  const zoom = $('#zoom');

  let lang = pickLang();
  let query = '';
  const pristine = new Map();   // section element -> 元 HTML（ハイライト復元用）

  function pickLang() {
    const saved = store.get('iroca.manual.lang', null);
    if (LANGS.includes(saved)) return saved;
    const nav = (navigator.language || 'ja').toLowerCase().startsWith('ja') ? 'ja' : 'en';
    return LANGS.includes(nav) ? nav : LANGS[0];
  }

  /* ── テーマ ─────────────────────────────── */
  // 既定は OS の明暗の設定に従い、途中で変わっても追従する。切り替えボタンで OS と逆にしたときだけ
  // 覚え、OS と同じ側へ戻したら消す（また OS に従う）。最初の明暗は、ちらつかないよう page.html の
  // <head> で先に当てている。
  const THEME_KEY = 'iroca.manual.theme';
  const darkOs = matchMedia('(prefers-color-scheme: dark)');
  const osTheme = () => (darkOs.matches ? 'dark' : 'light');
  darkOs.addEventListener('change', () => {
    if (!['light', 'dark'].includes(store.get(THEME_KEY, null))) root.dataset.theme = osTheme();
  });
  $('#theme').addEventListener('click', () => {
    const t = root.dataset.theme === 'dark' ? 'light' : 'dark';
    root.dataset.theme = t;
    if (t === osTheme()) store.remove(THEME_KEY);
    else store.set(THEME_KEY, t);
  });

  /* ── 言語 ───────────────────────────────── */
  function applyLang(next) {
    lang = next;
    store.set('iroca.manual.lang', next);
    root.lang = next;
    $$('.doc').forEach(a => {
      const on = a.dataset.lang === next;
      a.hidden = !on;
      // id は表示中の言語にだけ置く（同じアンカーを日英で共有するため）
      $$('[data-id]', a).forEach(el => {
        if (on) el.id = el.dataset.id;
        else el.removeAttribute('id');
      });
    });
    $$('[data-t]').forEach(el => {
      const t = T[next][el.dataset.t];
      if (t != null) el.textContent = t.replace('%s', DATA.version);
    });
    $$('[data-t-html]').forEach(el => {
      const t = T[next][el.dataset.tHtml];
      if (t != null) el.innerHTML = t;
    });
    $('#lang').textContent = T[next].other;
    qInput.placeholder = T[next].search;
    toc.setAttribute('aria-label', T[next].toc);
    rail.setAttribute('aria-label', T[next].onpage);
    buildToc();
    applyFilter();
    observeHeadings();
  }
  $('#lang').addEventListener('click', () => applyLang(LANGS[(LANGS.indexOf(lang) + 1) % LANGS.length]));

  /* ── 目次 ───────────────────────────────── */
  // 小見出しは今いる章の分だけ開く（li.open）。1400px 以上では目次は章名だけにし、今の章の小見出しは右の列に出す（CSS）。
  function buildToc() {
    const ol = document.createElement('ol');
    DATA.nav[lang].forEach((sec, i) => {
      const li = document.createElement('li');
      const a = document.createElement('a');
      a.href = '#' + sec.id;
      a.dataset.sid = sec.id;
      a.innerHTML = `<span class="num">${String(i + 1).padStart(2, '0')}</span>${esc(sec.title)}`;
      li.append(a);
      if (sec.subs.length) {
        const subs = document.createElement('ol');
        subs.className = 'subs';
        sec.subs.forEach(s => {
          const sli = document.createElement('li');
          const sa = document.createElement('a');
          sa.href = '#' + s.a;
          sa.dataset.anchor = s.a;
          sa.textContent = s.t;
          sli.append(sa);
          subs.append(sli);
        });
        li.append(subs);
      }
      ol.append(li);
    });
    toc.replaceChildren(ol);
    railSid = null;
  }

  let railSid = null;
  function buildRail(sid) {
    if (sid === railSid) return;
    railSid = sid;
    const sec = DATA.nav[lang].find(s => s.id === sid);
    if (!sec) { rail.replaceChildren(); return; }
    const head = document.createElement('p');
    head.className = 'op-label';
    head.textContent = T[lang].onpage;
    const title = document.createElement('a');
    title.className = 'op-title';
    title.href = '#' + sec.id;
    title.textContent = sec.title;
    const ol = document.createElement('ol');
    sec.subs.forEach(s => {
      const li = document.createElement('li');
      const a = document.createElement('a');
      a.href = '#' + s.a;
      a.dataset.anchor = s.a;
      a.textContent = s.t;
      li.append(a);
      ol.append(li);
    });
    rail.replaceChildren(head, title, ...(sec.subs.length ? [ol] : []));
  }

  const esc = s => s.replace(/[&<>]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;' }[c]));

  /* ── 現在地 ─────────────────────────────── */
  // スクロール位置より上にある最後の見出しを「現在地」とする。デモや図版が大きくても
  // 追従が途切れない（帯に入った見出しを検出する方式は、見出し間が長いと外れる）。
  let heads = [];
  let lastCur = null;

  function observeHeadings() {
    const doc = $(`.doc[data-lang="${lang}"]`);
    heads = doc ? $$('.sec:not([hidden]) h2, .sec:not([hidden]) h3', doc) : [];
    lastCur = null;
    syncCurrent();
  }

  function syncCurrent() {
    if (!heads.length) return;
    const y = scrollY + ($('.top')?.offsetHeight || 56) + 72;
    let cur = heads[0];
    for (const h of heads) {
      if (h.getBoundingClientRect().top + scrollY <= y) cur = h; else break;
    }
    if (cur === lastCur) return;
    lastCur = cur;
    const sid = cur.closest('.sec').dataset.sid;
    buildRail(sid);
    $$('.toc a, .onpage a').forEach(a => a.classList.remove('cur'));
    $$('.toc li.open').forEach(li => li.classList.remove('open'));
    const main = toc.querySelector(`a[data-sid="${sid}"]`);
    main?.classList.add('cur');
    main?.closest('li').classList.add('open');
    let sub = null;
    if (cur.tagName === 'H3' && cur.dataset.id) {
      const sel = `a[data-anchor="${CSS.escape(cur.dataset.id)}"]`;
      sub = toc.querySelector(sel);
      sub?.classList.add('cur');
      rail.querySelector(sel)?.classList.add('cur');
    }
    // 目次の中だけをスクロールする。scrollIntoView は祖先（＝ページ本体）も動かしてしまう。
    const shown = sub && sub.offsetParent ? sub : main;
    if (shown && toc.clientHeight) {
      const r = shown.getBoundingClientRect();
      const box = toc.getBoundingClientRect();
      if (r.top < box.top + 24 || r.bottom > box.bottom - 24) {
        toc.scrollTop += r.top - box.top - toc.clientHeight / 2;
      }
    }
  }

  let ticking = false;
  addEventListener('scroll', () => {
    if (ticking) return;
    ticking = true;
    requestAnimationFrame(() => { ticking = false; syncCurrent(); });
  }, { passive: true });

  /* ── 検索 ───────────────────────────────── */
  function clearMarks(el) {
    $$('mark', el).forEach(m => {
      m.replaceWith(document.createTextNode(m.textContent));
    });
    el.normalize();
  }

  function highlight(el, needle) {
    // 語の切れ目の <wbr> は文字の列を分けてしまうので、改行してよい所の目印のまま幅の無い空白に置き換え、
    // 語がその空白をまたいでも当たるようにする
    $$('wbr', el).forEach(w => w.replaceWith('\u200b'));
    el.normalize();
    const re = new RegExp([...needle].map(c => c.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('\u200b?'), 'gi');
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT, {
      acceptNode(n) {
        if (!n.nodeValue.trim()) return NodeFilter.FILTER_REJECT;
        if (n.parentElement.closest('script,style,mark,input,output')) return NodeFilter.FILTER_REJECT;
        return re.test(n.nodeValue) ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
      },
    });
    const hits = [];
    while (walker.nextNode()) hits.push(walker.currentNode);
    hits.forEach(node => {
      const frag = document.createDocumentFragment();
      let last = 0;
      node.nodeValue.replace(re, (m, idx) => {
        if (idx > last) frag.append(node.nodeValue.slice(last, idx));
        const mk = document.createElement('mark');
        mk.textContent = m;
        frag.append(mk);
        last = idx + m.length;
        return m;
      });
      if (last < node.nodeValue.length) frag.append(node.nodeValue.slice(last));
      node.replaceWith(frag);
    });
  }

  function applyFilter() {
    const doc = $(`.doc[data-lang="${lang}"]`);
    if (!doc) return;
    const needle = query.trim().toLowerCase();
    const idx = DATA.index[lang];
    let shown = 0;

    $$('.sec', doc).forEach(sec => {
      if (!pristine.has(sec)) pristine.set(sec, sec.innerHTML);
      const rec = idx.find(r => r.id === sec.dataset.sid);
      const hit = !needle || (rec && rec.text.toLowerCase().includes(needle));
      sec.hidden = !hit;
      if (hit) shown++;
    });

    $$('.sec', doc).forEach(sec => {
      if (sec.hidden) return;
      clearMarks(sec);
      if (needle) highlight(sec, query.trim());
    });

    $$('.toc a[data-sid]').forEach(a => {
      const rec = idx.find(r => r.id === a.dataset.sid);
      const hit = !needle || (rec && rec.text.toLowerCase().includes(needle));
      a.closest('li').hidden = !hit;
    });

    $('#cover').hidden = !!needle;
    noHit.hidden = shown > 0;
    if (!noHit.hidden) noHit.textContent = T[lang].noHit.replace('%s', query.trim());
    qClear.hidden = !query;
    bindDemos();
  }

  let qTimer = null;
  qInput.addEventListener('input', () => {
    query = qInput.value;
    clearTimeout(qTimer);
    qTimer = setTimeout(() => { applyFilter(); observeHeadings(); }, 140);
  });
  qClear.addEventListener('click', () => {
    qInput.value = ''; query = ''; applyFilter(); observeHeadings(); qInput.focus();
  });
  addEventListener('keydown', e => {
    if (e.key === '/' && !/^(INPUT|TEXTAREA)$/.test(document.activeElement.tagName)) {
      e.preventDefault(); qInput.focus(); qInput.select();
    }
    if (e.key === 'Escape') {
      if (!zoom.hidden) { zoom.hidden = true; return; }
      if (document.activeElement === qInput && query) {
        qInput.value = ''; query = ''; applyFilter();
      }
      toc.classList.remove('open');
    }
  });

  /* ── 実演デモ ───────────────────────────── */
  const json = (fig, key) => { try { return JSON.parse(fig.dataset[key] || 'null'); } catch { return null; } };

  function framesOf(fig) {
    const full = fig.dataset.view === 'full' ? json(fig, 'framesFull') : null;
    return full || json(fig, 'frames') || [];
  }

  function setFrame(fig, i) {
    const list = framesOf(fig);
    const img = $('.stage .fr', fig);
    if (img && list[i]) img.src = list[i];
    fig.dataset.cur = i;
    $$('.frame-tag .tag', fig).forEach(t => t.classList.toggle('on', +t.dataset.i === i));
    $$('.sw', fig).forEach(b => b.classList.toggle('on', +b.dataset.i === i));
    const range = $('input[type="range"]', fig);
    const out = $('output', fig);
    if (range) range.value = i;
    if (out) out.textContent = (json(fig, 'values') || [])[i] ?? i;
  }

  // デモが近づいたらコマ画像を先読みする（切り替えたときに白く飛ばないように）
  const preloadSeen = new WeakSet();
  const preloader = new IntersectionObserver(entries => {
    entries.forEach(e => {
      if (!e.isIntersecting || preloadSeen.has(e.target)) return;
      preloadSeen.add(e.target);
      [...(json(e.target, 'frames') || []), ...(json(e.target, 'framesFull') || [])]
        .forEach(src => { const im = new Image(); im.src = src; });
    });
  }, { rootMargin: '400px 0px' });

  function bindDemos() {
    $$('.demo').forEach(fig => {
      if (fig.dataset.bound) return;
      fig.dataset.bound = '1';
      preloader.observe(fig);

      const range = $('input[type="range"]', fig);
      if (range) range.addEventListener('input', () => setFrame(fig, +range.value));

      $$('.sw', fig).forEach(btn => {
        btn.addEventListener('click', () => setFrame(fig, +btn.dataset.i));
      });

      $$('.viewtog button', fig).forEach(btn => {
        btn.addEventListener('click', () => {
          $$('.viewtog button', fig).forEach(b => b.classList.toggle('on', b === btn));
          fig.dataset.view = btn.dataset.view;
          setFrame(fig, +(fig.dataset.cur ?? fig.dataset.start ?? 0));
        });
      });
    });
  }

  /* ── 変更前 / 変更後 ─────────────────────── */
  function bindBeforeAfter() {
    $$('.ba-stage').forEach(stage => {
      if (stage.dataset.bound) return;
      stage.dataset.bound = '1';
      const handle = $('.ba-handle', stage);
      const set = pct => {
        const p = Math.max(0, Math.min(100, pct));
        stage.style.setProperty('--p', p + '%');
        handle.setAttribute('aria-valuenow', Math.round(p));
      };
      const fromEvent = e => {
        const r = stage.getBoundingClientRect();
        set(((e.clientX - r.left) / r.width) * 100);
      };
      let dragging = false;
      stage.addEventListener('pointerdown', e => {
        dragging = true; stage.setPointerCapture(e.pointerId); fromEvent(e); e.preventDefault();
      });
      stage.addEventListener('pointermove', e => { if (dragging) fromEvent(e); });
      stage.addEventListener('pointerup', () => { dragging = false; });
      stage.addEventListener('pointercancel', () => { dragging = false; });
      handle.addEventListener('keydown', e => {
        const cur = parseFloat(handle.getAttribute('aria-valuenow')) || 50;
        if (e.key === 'ArrowLeft') { set(cur - 4); e.preventDefault(); }
        if (e.key === 'ArrowRight') { set(cur + 4); e.preventDefault(); }
      });
    });
  }

  /* ── 動画 ───────────────────────────────── */
  // 画面に入ったときだけ再生し、外れたら止める。<video preload="none"> なので、再生するまで読み込まない。
  const reduceMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;

  const clipWatcher = new IntersectionObserver(entries => {
    entries.forEach(e => {
      const v = e.target;
      if (e.isIntersecting) {
        if (!reduceMotion && !v.dataset.userPaused) v.play().catch(() => {});
      } else if (!v.paused) {
        v.dataset.autoPaused = '1';
        v.pause();
      }
    });
  }, { threshold: 0.35 });

  function bindClips() {
    $$('.clip video').forEach(v => {
      if (v.dataset.bound) return;
      v.dataset.bound = '1';
      // 自分で止めた動画は、スクロールで戻ってきても勝手に再生しない
      v.addEventListener('pause', () => {
        if (v.dataset.autoPaused) delete v.dataset.autoPaused;
        else v.dataset.userPaused = '1';
      });
      v.addEventListener('play', () => { delete v.dataset.userPaused; });
      clipWatcher.observe(v);
    });
  }

  /* ── 紹介動画（YouTube） ─────────────────── */
  // 押すまでは手元のサムネイルだけを出し、YouTube には繋がない。押したら同じ場所で再生する
  // （Ctrl などを押しながらのクリックは、ふつうのリンクとして YouTube を開く）。
  document.addEventListener('click', e => {
    const a = e.target.closest('a[data-yt]');
    if (!a || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    e.preventDefault();
    const f = document.createElement('iframe');
    f.src = `https://www.youtube-nocookie.com/embed/${encodeURIComponent(a.dataset.yt)}?autoplay=1&rel=0`;
    f.title = $('figcaption', a.closest('figure'))?.textContent || 'YouTube';
    f.allow = 'autoplay; encrypted-media; picture-in-picture; fullscreen';
    f.allowFullscreen = true;
    f.referrerPolicy = 'strict-origin-when-cross-origin';
    a.replaceWith(f);
    f.focus();
  });

  /* ── 画像ズーム ─────────────────────────── */
  document.addEventListener('click', e => {
    const shot = e.target.closest('.shot');
    if (shot) {
      const img = $('img', zoom);
      const src = $('img', shot);
      img.src = src?.currentSrc || src?.src || '';
      img.alt = src?.alt || '';
      zoom.hidden = false;
      return;
    }
    if (e.target.closest('.zoom')) zoom.hidden = true;
  });

  /* ── 狭い画面の目次 ─────────────────────── */
  $('#menu').addEventListener('click', () => toc.classList.toggle('open'));
  toc.addEventListener('click', e => {
    if (e.target.closest('a')) toc.classList.remove('open');
  });

  /* ── 起動 ───────────────────────────────── */
  applyLang(lang);
  bindDemos();
  bindBeforeAfter();
  bindClips();
  if (location.hash) {
    const id = decodeURIComponent(location.hash.slice(1));
    const go = () => {
      const el = document.getElementById(id);
      if (!el) return;
      const y = el.getBoundingClientRect().top + scrollY - ($('.top')?.offsetHeight || 56) - 12;
      scrollTo({ top: y, behavior: 'instant' });
      syncCurrent();
    };
    requestAnimationFrame(go);
    addEventListener('load', go, { once: true });
  }
})();
