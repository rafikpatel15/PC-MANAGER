// PC Manager page script (runs in every frame, including embedded players). Ported from
// MEDIA-DOWNLOADER; the downloads themselves now run in the PC Manager app.
//
// - Shows a Download button at the top of any <video>/<audio> the pointer is over.
// - Shows a small pill for audio playing without a visible player (hidden or `new Audio()`).
// - No progress card: PC Manager shows the download in its list and a notification when done.
// Everything lives in one shadow root so page CSS can't touch it and ours can't leak out.
// The DOM is built with createElement only: some sites enforce Trusted Types.

(function () {
  'use strict';
  if (window.__mmContent) return;
  window.__mmContent = true;

  const TOP = window === window.top;
  const ACCENT = '#4C9EFF';

  // The menu lists the formats the site offers (downloaded as-is); these are the extras.
  const CONVERT_OPTIONS = [
    { preset: 'mp3-320', label: 'MP3 · 320 kbps', note: 'best' },
    { preset: 'mp3-192', label: 'MP3 · 192 kbps', note: '' },
    { preset: 'mp3-128', label: 'MP3 · 128 kbps', note: 'smaller' },
    { preset: 'mp4-best', label: 'MP4 · Best quality', note: 'highest res', video: true },
    { preset: 'mp4-1080', label: 'MP4 · 1080p', note: 'plays everywhere', video: true },
    { preset: 'mp4-720', label: 'MP4 · 720p', note: 'smaller', video: true },
  ];
  // Used when the format list can't be fetched.
  const FALLBACK_OPTIONS = [
    { preset: 'video-best', label: 'Best quality', note: 'as offered', video: true },
    { preset: 'audio-original', label: 'Best audio', note: 'as offered' },
  ];

  function fmtSize(n) {
    if (!n) return '';
    return n >= 1e9 ? `${(n / 1e9).toFixed(1)} GB` : n >= 1e6 ? `${Math.round(n / 1e6)} MB` : `${Math.max(1, Math.round(n / 1e3))} KB`;
  }

  // --- talking to the background worker ----------------------------------------------
  async function api(cmd, args) {
    let res;
    try {
      // The frame's address now: sites like YouTube change video without loading a new page, and
      // the browser keeps reporting the address the page was first loaded with.
      // The frame's own title too: a player frame often names the film when the page around it doesn't.
      res = await chrome.runtime.sendMessage({ cmd, args: { ...args, frameUrl: location.href, frameTitle: TOP ? '' : document.title } });
    } catch {
      throw new Error('Extension was updated - reload this page');
    }
    if (!res) throw new Error('Extension restarted - try again');
    if (!res.ok) throw new Error(res.error);
    return res.data;
  }

  // --- DOM helpers ---------------------------------------------------------------------
  function el(tag, cls, text) {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }

  const ICONS = {
    download: 'M5 20h14v-2H5v2zM19 9h-4V3H9v6H5l7 7 7-7z',
    close: 'M19 6.4 17.6 5 12 10.6 6.4 5 5 6.4 10.6 12 5 17.6 6.4 19 12 13.4 17.6 19 19 17.6 13.4 12z',
    video: 'M17 10.5V7a1 1 0 0 0-1-1H4a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-3.5l4 4v-11l-4 4z',
    audio: 'M12 3v10.6A4 4 0 1 0 14 17V7h4V3h-6z',
    folder: 'M10 4H4a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-8l-2-2z',
    subs: 'M20 4H4a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2zM4 12h4v2H4v-2zm10 6H4v-2h10v2zm6 0h-4v-2h4v2zm0-4H10v-2h10v2z',
  };
  function icon(name, size = 16) {
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('width', size);
    svg.setAttribute('height', size);
    svg.setAttribute('aria-hidden', 'true');
    const p = document.createElementNS(ns, 'path');
    p.setAttribute('d', ICONS[name]);
    p.setAttribute('fill', 'currentColor');
    svg.appendChild(p);
    return svg;
  }

  const CSS = `
    .layer { position: fixed; inset: 0; pointer-events: none; z-index: 2147483647;
      font: 13px/1.35 system-ui, -apple-system, "Segoe UI", Roboto, Arial, sans-serif; color: #f2f2f7;
      -webkit-font-smoothing: antialiased; }
    .layer * { box-sizing: border-box; }
    button { font: inherit; color: inherit; }
    .btn { position: fixed; pointer-events: auto; display: flex; align-items: center; gap: 6px; height: 30px;
      padding: 0 13px 0 10px; border: 1px solid rgba(255,255,255,.16); border-radius: 15px; cursor: pointer;
      background: rgba(20,20,28,.80); backdrop-filter: blur(10px); -webkit-backdrop-filter: blur(10px);
      font-weight: 600; font-size: 12.5px; letter-spacing: .01em; white-space: nowrap;
      box-shadow: 0 2px 12px rgba(0,0,0,.35); opacity: 0; transform: translateY(-4px); visibility: hidden;
      transition: opacity .14s, transform .14s, background .14s, visibility 0s .14s; }
    .btn.show { opacity: 1; transform: none; visibility: visible; transition: opacity .14s, transform .14s, background .14s; }
    .btn:hover, .btn.open { background: ${ACCENT}; border-color: ${ACCENT}; color: #0B1A2E; }
    .btn.ok { background: #1f8f4e; border-color: #1f8f4e; }
    .btn.bad { background: #b3261e; border-color: #b3261e; }
    .btn:focus-visible, .item:focus-visible, .act:focus-visible, .x:focus-visible { outline: 2px solid #9CC8FF; outline-offset: 2px; }

    .menu { position: fixed; pointer-events: auto; width: 248px; overflow: auto; padding: 6px;
      background: #1b1b23; border: 1px solid #2f2f3c; border-radius: 12px; box-shadow: 0 14px 44px rgba(0,0,0,.55);
      animation: pop .12s ease-out; }
    .head { padding: 7px 10px 8px; display: flex; flex-direction: column; gap: 2px; }
    .head b { font-size: 12.5px; }
    .head span { font-size: 11.5px; color: #a0a0b4; }
    .group { display: flex; align-items: center; gap: 6px; padding: 8px 10px 4px; font-size: 10.5px; font-weight: 700;
      letter-spacing: .07em; text-transform: uppercase; color: #8b8ba0; }
    .item { display: flex; width: 100%; align-items: center; justify-content: space-between; gap: 10px; padding: 8px 10px;
      border: 0; border-radius: 8px; background: none; cursor: pointer; text-align: left; }
    .item:hover, .item:focus-visible { background: #2c2b3b; }
    .item small { color: #8e8ea4; font-size: 11.5px; }
    .item.folder { justify-content: flex-start; color: #c9c9d6; }
    .sep { height: 1px; background: #2f2f3c; margin: 5px 4px; }
    .note-row { padding: 8px 10px; font-size: 12px; color: #8e8ea4; word-break: break-word; }
    .subs .group span:last-child { margin-left: auto; text-transform: none; letter-spacing: 0; font-weight: 500; color: #6f6f86; }
    .subs .item.done small { color: #5fd38d; }
    .more { display: flex; width: 100%; align-items: center; gap: 6px; padding: 7px 10px; border: 0; border-radius: 8px;
      background: none; cursor: pointer; text-align: left; color: #b8b8c8; font-size: 12px; }
    .more:hover, .more:focus-visible { background: #2c2b3b; }
    .menu { width: 268px; }
    .menu.wide { width: 450px; }
    .menu.wide .cols { display: grid; grid-template-columns: 1fr 1fr; gap: 0 6px; }
    .menu.wide .item { padding: 6px 10px; }
    .menu.wide .head { padding: 5px 10px 4px; }
    .menu.wide .group { padding: 6px 10px 3px; }

    .pill { position: fixed; right: 16px; bottom: 16px; pointer-events: auto; display: flex; align-items: center;
      border-radius: 18px; background: rgba(20,20,28,.88); border: 1px solid rgba(255,255,255,.16);
      box-shadow: 0 4px 18px rgba(0,0,0,.4); backdrop-filter: blur(10px); animation: slide .2s ease-out; }
    .pill .btn { position: static; opacity: 1; transform: none; visibility: visible; box-shadow: none; border: 0;
      background: transparent; height: 34px; border-radius: 18px 0 0 18px; }
    .pill .btn:hover { background: ${ACCENT}; color: #0B1A2E; }
    .x { border: 0; background: none; color: #a0a0b4; cursor: pointer; padding: 0 10px 0 6px; height: 34px; display: flex; align-items: center; }
    .x:hover { color: #fff; }

    @keyframes pop { from { opacity: 0; transform: translateY(-4px) } }
    @keyframes slide { from { opacity: 0; transform: translateY(14px) } }
    @media (prefers-reduced-motion: reduce) { * { animation: none !important; transition: none !important; } }
  `;

  // --- shadow root ---------------------------------------------------------------------
  let hostEl = null;
  let layer = null;

  function ui() {
    if (!hostEl) {
      hostEl = document.createElement('mm-ui');
      for (const [k, v] of [['all', 'initial'], ['position', 'fixed'], ['top', '0'], ['left', '0'], ['width', '0'], ['height', '0'],
        ['z-index', '2147483647'], ['display', 'block'], ['overflow', 'visible']]) hostEl.style.setProperty(k, v, 'important');
      const root = hostEl.attachShadow({ mode: 'open' });
      try {
        const sheet = new CSSStyleSheet();
        sheet.replaceSync(CSS);
        root.adoptedStyleSheets = [sheet];
      } catch {
        root.appendChild(el('style', null, CSS));
      }
      layer = el('div', 'layer');
      root.appendChild(layer);
      // Keep the page's player from reacting to clicks and keys aimed at our UI.
      for (const type of ['click', 'dblclick', 'mousedown', 'mouseup', 'pointerdown', 'pointerup', 'contextmenu',
        'touchstart', 'touchend', 'keydown', 'keyup', 'keypress', 'wheel']) {
        hostEl.addEventListener(type, (e) => e.stopPropagation());
      }
    }
    // Fullscreen players only show their own subtree, so move into it (a bare <video> can't hold children).
    const fs = document.fullscreenElement;
    const parent = fs && !/^(VIDEO|AUDIO|IFRAME|IMG|CANVAS)$/.test(fs.tagName) ? fs : document.documentElement;
    if (parent && hostEl.parentNode !== parent) parent.appendChild(hostEl);
    return layer;
  }

  const isOurs = (e) => hostEl && e.composedPath().includes(hostEl);

  // --- finding media ---------------------------------------------------------------------
  const media = new Set();

  function track(m) {
    if (m && !media.has(m) && (m.tagName === 'VIDEO' || m.tagName === 'AUDIO')) media.add(m);
  }

  function scanLight() {
    for (const m of document.querySelectorAll('video, audio')) track(m);
    for (const m of media) if (!m.isConnected) media.delete(m);
  }

  // Players built as web components keep <video> inside (open) shadow roots.
  function scanDeep(root = document, depth = 0) {
    if (depth > 4) return;
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT);
    let n = 0;
    for (let node = walker.currentNode; node && n < 20000; node = walker.nextNode(), n++) {
      if (node.shadowRoot && node !== hostEl) {
        for (const m of node.shadowRoot.querySelectorAll('video, audio')) track(m);
        scanDeep(node.shadowRoot, depth + 1);
      }
    }
  }

  function visibleRect(m) {
    if (!m.isConnected) return null;
    const r = m.getBoundingClientRect();
    const audio = m.tagName === 'AUDIO';
    if (r.width < (audio ? 120 : 100) || r.height < (audio ? 20 : 56)) return null;
    if (r.bottom < 0 || r.right < 0 || r.top > innerHeight || r.left > innerWidth) return null;
    const cs = getComputedStyle(m);
    if (cs.visibility === 'hidden' || cs.display === 'none' || Number(cs.opacity) < 0.05) return null;
    return r;
  }

  // An embedded player frame counts as one big player: before the first play, embeds
  // (YouTube, Vimeo, ...) show a thumbnail and keep their <video> hidden or not created yet.
  // The download then starts from the frame's own URL.
  const FRAME = { frame: true };
  const EMBED_URL = /\/(embed|player|videoembed)\b|\/video\/\w/i;
  function framePlayer() {
    if (TOP || innerWidth < 200 || innerHeight < 110) return false;
    return media.size > 0 || EMBED_URL.test(location.pathname) || /^(player|embed)\./i.test(location.hostname);
  }
  function rectOf(m) {
    if (m !== FRAME) return visibleRect(m);
    return framePlayer() ? { left: 0, top: 0, right: innerWidth, bottom: innerHeight, width: innerWidth, height: innerHeight } : null;
  }
  // The frame's main element, if it has one: the largest tracked media.
  function frameMedia() {
    let best = null;
    for (const m of media) if (!best || (m.videoWidth || 0) > (best.videoWidth || 0) || (isVideo(m) && !isVideo(best))) best = m;
    return best;
  }

  const isVideo = (m) => (m === FRAME ? !frameMedia() || isVideo(frameMedia()) : m.tagName === 'VIDEO');
  const srcOf = (m) => m.currentSrc || m.src || m.querySelector?.('source[src]')?.src || '';

  // --- the button's settings (PC Manager > Settings > Downloads) ----------------------------
  // buttonOn: shown on this site at all; place: top, right, bottom or corner (pop-out).
  let buttonOn = true;
  let place = 'top';
  async function loadConfig() {
    try {
      const c = await api('config');
      buttonOn = c.show !== false;
      place = c.place || 'top';
    } catch { /* the extension is updating: keep the defaults */ }
    if (!buttonOn) { hideButton(true); if (typeof hidePill === 'function') hidePill(true); }
    else placeButton();
  }
  chrome.runtime.onMessage.addListener((msg) => { if (msg && msg.type === 'mm-config') loadConfig(); });
  loadConfig();

  // --- the Download button over players ---------------------------------------------------
  let btn = null;
  let current = null; // media element the button belongs to
  let menu = null;
  let hideTimer = 0;
  let pointer = { x: -1, y: -1 };
  let btnBusy = false;

  function ensureButton() {
    ui();
    if (btn && btn.isConnected) return btn;
    btn = el('button', 'btn');
    btn.type = 'button';
    btn.title = 'Download this video or audio';
    btn.setAttribute('aria-haspopup', 'menu');
    btn.append(icon('download'), el('span', null, 'Download'));
    btn.addEventListener('click', () => (menu ? closeMenu() : openMenu(btn, current ? mediaInfo(current) : null)));
    btn.addEventListener('pointerenter', () => clearTimeout(hideTimer));
    btn.addEventListener('pointerleave', scheduleHide);
    layer.appendChild(btn);
    return btn;
  }

  function setLabel(text, state) {
    btn.lastChild.textContent = text;
    btn.classList.toggle('ok', state === 'ok');
    btn.classList.toggle('bad', state === 'bad');
  }

  function placeButton() {
    if (!btn || !current) return;
    const r = rectOf(current);
    if (!r) return hideButton(true);
    const w = btn.offsetWidth || 110;
    const h = btn.offsetHeight || 30;
    let x;
    let y;
    if (place === 'corner') {
      // Pop-out: the page's bottom-right corner, away from the player's own controls.
      x = innerWidth - w - 18;
      y = innerHeight - h - 18;
    } else if (isVideo(current)) {
      // Settings > Downloads > Position. Top centre by default: player titles sit top-left and
      // share/menu buttons top-right.
      const top = Math.max(r.top, 0);
      const bottom = Math.min(r.bottom, innerHeight);
      if (place === 'right') { x = r.right - w - 12; y = top + 10; }
      else if (place === 'bottom') { x = r.left + (r.width - w) / 2; y = bottom - h - 56; if (y < top + 4) y = bottom - h - 6; }
      else { x = r.left + (r.width - w) / 2; y = top + 10; }
      if (y + h > r.bottom - 8 && place !== 'bottom') y = r.top + 4;
    } else {
      // Audio bars are short; sit just above the right end, or below if there's no room.
      x = r.right - w;
      y = r.top - h - 6 >= 4 ? r.top - h - 6 : r.bottom + 6;
    }
    btn.style.left = Math.round(Math.min(Math.max(x, 4), innerWidth - w - 4)) + 'px';
    btn.style.top = Math.round(Math.min(Math.max(y, 4), innerHeight - h - 4)) + 'px';
  }

  function showButton(m) {
    clearTimeout(hideTimer);
    if (current !== m && menu) closeMenu();
    current = m;
    ensureButton();
    placeButton();
    btn.classList.add('show');
  }

  function hideButton(now) {
    clearTimeout(hideTimer);
    if (!btn || menu || btnBusy) return;
    const hide = () => { btn.classList.remove('show'); current = null; };
    now === true ? hide() : (hideTimer = setTimeout(hide, place === 'corner' ? 4000 : 1200)); // the corner is further to reach
  }
  const scheduleHide = () => hideButton(false);

  // Smallest visible player under the pointer (nested players: the inner one wins).
  function mediaAt(x, y) {
    let best = null;
    let bestArea = Infinity;
    for (const m of media) {
      const r = visibleRect(m);
      if (!r) continue;
      const pad = m.tagName === 'AUDIO' ? 40 : 0; // reach the button that sits above an audio bar
      if (x < r.left || x > r.right || y < r.top - pad || y > r.bottom) continue;
      const area = r.width * r.height;
      if (area < bestArea) { best = m; bestArea = area; }
    }
    return best || (framePlayer() ? FRAME : null);
  }

  let rafPending = false;
  function onPointerMove(e) {
    pointer = { x: e.clientX, y: e.clientY };
    if (!buttonOn) return;
    if (rafPending) return;
    rafPending = true;
    requestAnimationFrame(() => {
      rafPending = false;
      if (!media.size && !framePlayer()) return;
      const m = mediaAt(pointer.x, pointer.y);
      if (m) showButton(m);
      else if (btn && btn.classList.contains('show') && !btn.matches(':hover')) scheduleHide();
    });
  }

  // --- menu ----------------------------------------------------------------------------
  function mediaInfo(m) {
    if (m === FRAME) {
      const inner = frameMedia();
      return inner ? { ...mediaInfo(inner), video: isVideo(FRAME) } : { src: '', video: true, poster: '' };
    }
    return { src: srcOf(m), video: isVideo(m), poster: (isVideo(m) && m.poster) || '' };
  }

  function closeMenu() {
    if (!menu) return;
    menu.remove();
    menu = null;
    btn?.classList.remove('open');
    pill?.querySelector('.btn')?.classList.remove('open');
    if (btn && current && !mediaAt(pointer.x, pointer.y)) scheduleHide();
  }

  function openMenu(anchor, info) {
    closeMenu();
    if (!info) return;
    ui();
    anchor.classList.add('open');
    menu = el('div', 'menu');
    menu.setAttribute('role', 'menu');
    const head = el('div', 'head');
    const hint = el('span', null, 'Checking…');
    head.append(el('b', null, 'PC Manager'), hint);
    menu.appendChild(head);

    // "From the site" (formats kept as-is) and "Convert"; side by side when the frame is short.
    const cols = el('div', 'cols');
    const column = (name, ic) => {
      const col = el('div', 'col');
      const g = el('div', 'group');
      g.append(icon(ic, 13), el('span', null, name));
      col.appendChild(g);
      cols.appendChild(col);
      return col;
    };
    const item = (col, label, note, choice) => {
      const b = el('button', 'item');
      b.type = 'button';
      b.setAttribute('role', 'menuitem');
      b.append(el('span', null, label), el('small', null, note));
      b.addEventListener('click', () => { closeMenu(); download(choice, info); });
      col.appendChild(b);
      return b;
    };
    const site = column('From the site', info.video ? 'video' : 'audio');
    const loading = el('div', 'note-row', 'Getting qualities…');
    site.appendChild(loading);
    const convert = column('Convert', 'audio');
    for (const o of CONVERT_OPTIONS) if (info.video || !o.video) item(convert, o.label, o.note, { preset: o.preset, label: o.label });
    // On a video that is part of a playlist (or a YouTube Mix): every video of it, as MP3.
    if (playlistUrl()) {
      const g = el('div', 'group');
      g.append(icon('audio', 13), el('span', null, 'Whole playlist'));
      convert.appendChild(g);
      for (const o of CONVERT_OPTIONS.filter((x) => /^mp3/.test(x.preset)))
        item(convert, o.label, 'every song', { playlist: true, preset: o.preset, label: 'Playlist · ' + o.label });
    }
    menu.appendChild(cols);
    // Subtitles (videos only): filled in once the probe says which the video has.
    const subs = el('div', 'subs');
    menu.appendChild(subs);
    menu.appendChild(el('div', 'sep'));
    const folder = el('button', 'item folder');
    folder.type = 'button';
    folder.setAttribute('role', 'menuitem');
    folder.append(icon('folder', 14), el('span', null, 'Open PC Manager'));
    folder.addEventListener('click', () => { closeMenu(); api('openFolder').catch(showError); });
    menu.appendChild(folder);
    menu.addEventListener('pointerenter', () => clearTimeout(hideTimer));
    layer.appendChild(menu);

    // Below the anchor if it fits, otherwise above; scroll inside small frames.
    // Runs again once the format list has arrived and the menu has grown.
    const place = () => {
      const a = anchor.getBoundingClientRect();
      const below = innerHeight - a.bottom - 10;
      const above = a.top - 10;
      menu.style.maxHeight = '';
      menu.classList.remove('wide');
      if (menu.offsetHeight > Math.max(below, above) && innerWidth >= 460) menu.classList.add('wide');
      const w = menu.offsetWidth;
      const h = Math.min(menu.offsetHeight, Math.max(below, above)); // offsetHeight includes the border
      menu.style.maxHeight = h + 'px';
      menu.style.left = Math.round(Math.min(Math.max(a.left + a.width / 2 - w / 2, 4), innerWidth - w - 4)) + 'px';
      menu.style.top = Math.round(below >= h || below >= above ? a.bottom + 6 : a.top - 6 - h) + 'px';
    };
    place();
    menu.querySelector('.item')?.focus({ preventScroll: true });

    const mine = menu;
    api('probe', { src: info.src, video: info.video }).then((p) => {
      if (menu !== mine) return;
      hint.textContent = p.hint;
      let shown = 0;
      for (const f of p.formats) {
        if (f.type === 'video' && !info.video) continue;
        const label = f.type === 'video' ? f.label : `Audio · ${f.ext}`;
        const note = (f.type === 'video' ? [f.ext, f.codec, fmtSize(f.size)] : [f.kbps && `${f.kbps}k`, fmtSize(f.size)]).filter(Boolean).join(' · ');
        item(site, label, note, { probeId: p.probeId, formatId: f.id, label: [label, f.type === 'video' ? f.ext : '', f.codec].filter(Boolean).join(' · ') });
        shown++;
      }
      if (!shown) for (const o of FALLBACK_OPTIONS) if (info.video || !o.video) item(site, o.label, o.note, { preset: o.preset, label: o.label });
      if (info.video && Array.isArray(p.subtitles)) fillSubtitles(subs, p, place);
      loading.remove();
      place();
    }).catch((err) => {
      if (menu !== mine) return;
      hint.textContent = 'Couldn\'t list qualities';
      loading.textContent = err.message;
      for (const o of FALLBACK_OPTIONS) if (info.video || !o.video) item(site, o.label, o.note, { preset: o.preset, label: o.label });
      place();
    });
  }

  // The Subtitles section: the creator's own, then automatic captions, then YouTube's translations folded
  // under one line. A pick saves only an .srt beside the videos, named after the video.
  function fillSubtitles(box, p, place) {
    box.appendChild(el('div', 'sep'));
    const g = el('div', 'group');
    g.append(icon('subs', 13), el('span', null, 'Subtitles'), el('span', null, 'saved as .srt'));
    box.appendChild(g);
    const list = p.subtitles;
    if (!list.length) { box.appendChild(el('div', 'note-row', 'This video has no subtitles.')); return; }
    const row = (s, parent) => {
      const b = el('button', 'item');
      b.type = 'button';
      b.setAttribute('role', 'menuitem');
      const note = el('small', null, s.translated ? 'translated · SRT' : s.auto ? 'automatic captions · SRT' : 'by the creator · SRT');
      b.append(el('span', null, s.name), note);
      b.addEventListener('click', async () => {
        if (b.disabled) return;
        b.disabled = true;
        note.textContent = 'Saving…';
        try {
          const r = await api('subtitles', { probeId: p.probeId, lang: s.lang, auto: !!s.auto });
          b.classList.add('done');
          note.textContent = 'Saved ✓';
          if (btn) { btnBusy = true; setLabel('Subtitles saved ✓', 'ok'); setTimeout(() => { btnBusy = false; setLabel('Download'); scheduleHide(); }, 1800); }
          console.info('[PC Manager] subtitles saved:', r.name);
        } catch (err) {
          note.textContent = 'Failed';
          b.disabled = false;
          showError(err);
        }
      });
      parent.appendChild(b);
    };
    const own = list.filter((s) => !s.translated);
    const translated = list.filter((s) => s.translated);
    for (const s of own) row(s, box);
    if (!own.length) box.appendChild(el('div', 'note-row', 'No subtitles in the video’s own language.'));
    if (translated.length) {
      const more = el('button', 'more');
      more.type = 'button';
      more.textContent = `▸ Translated by YouTube (${translated.length} language${translated.length === 1 ? '' : 's'})`;
      const fold = el('div');
      fold.hidden = true;
      more.addEventListener('click', () => {
        if (!fold.childElementCount) for (const s of translated) row(s, fold);
        fold.hidden = !fold.hidden;
        more.textContent = (fold.hidden ? '▸ ' : '▾ ') + more.textContent.slice(2);
        place();
      });
      box.append(more, fold);
    }
  }

  function showError(err) {
    console.info('[PC Manager]', err.message); // not warn: Chrome lists those as extension "Errors"
    if (!btn) return;
    btnBusy = true;
    setLabel(err.message.length > 46 ? err.message.slice(0, 44) + '…' : err.message, 'bad');
    setTimeout(() => { btnBusy = false; setLabel('Download'); scheduleHide(); }, 4500);
  }

  // choice: { formatId, probeId, label } for a site format, or { preset, label }.
  // A YouTube page that plays a playlist or Mix: watch?v=…&list=… (or the playlist page itself).
  function playlistUrl() {
    try {
      const u = new URL(location.href);
      return /(^|\.)youtube\.com$/.test(u.hostname) && u.searchParams.get('list') ? u.href : '';
    } catch { return ''; }
  }

  async function download(choice, info) {
    const target = pill && !current ? null : btn;
    if (choice.playlist) return downloadPlaylist(choice, target);
    try {
      await api('download', { ...choice, src: info.src, video: info.video, poster: info.poster });
      if (target) {
        btnBusy = true;
        setLabel('Sent to PC Manager ✓', 'ok');
        setTimeout(() => { btnBusy = false; setLabel('Download'); scheduleHide(); }, 1800);
      }
    } catch (err) {
      showError(err);
    }
  }

  // The songs listed in YouTube's playlist panel beside the video. yt-dlp can't read YouTube Mixes
  // (YouTube calls them "unviewable"), so for those this list is what gets downloaded.
  function pagePlaylist() {
    const panel = document.querySelector('ytd-playlist-panel-renderer#playlist') || document.querySelector('ytd-playlist-panel-renderer');
    if (!panel) return null;
    const entries = [];
    for (const row of panel.querySelectorAll('ytd-playlist-panel-video-renderer')) {
      const a = row.querySelector('a#wc-endpoint') || row.querySelector('a[href*="watch?v="]');
      const id = a && new URL(a.href, location.href).searchParams.get('v');
      if (!id || entries.some((e) => e.id === id)) continue;
      entries.push({ id, url: 'https://www.youtube.com/watch?v=' + id, title: (row.querySelector('#video-title')?.textContent || '').trim() });
    }
    const title = (panel.querySelector('.title')?.textContent || panel.querySelector('h3')?.textContent || '').trim();
    return entries.length ? { title, entries: entries.map(({ url, title: t }) => ({ url, title: t })) } : null;
  }

  async function downloadPlaylist(choice, target) {
    if (target) { btnBusy = true; setLabel('Getting playlist…'); }
    try {
      const r = await api('playlist', { preset: choice.preset, label: choice.label, page: pagePlaylist() });
      if (target) {
        const n = r.count;
        setLabel(n ? `${n} song${n === 1 ? '' : 's'} sent to PC Manager ✓` : 'Already in PC Manager ✓', 'ok');
        setTimeout(() => { btnBusy = false; setLabel('Download'); scheduleHide(); }, 2600);
      }
    } catch (err) {
      showError(err);
    }
  }

  // --- pill for audio playing with no visible player -------------------------------------
  let pill = null;
  let pillInfo = null;
  let pillTimer = 0;

  function showPill(info) {
    if (!buttonOn) return; // hidden on this site, or turned off
    if (innerWidth < 220 || innerHeight < 120) return; // tiny/hidden frames: nobody would see it
    clearTimeout(pillTimer);
    pillInfo = info;
    if (pill && pill.isConnected) return;
    ui();
    pill = el('div', 'pill');
    const b = el('button', 'btn');
    b.type = 'button';
    b.title = 'Download the audio playing on this page';
    b.append(icon('download'), el('span', null, info.video ? 'Download media' : 'Download audio'));
    b.addEventListener('click', () => (menu ? closeMenu() : openMenu(b, pillInfo)));
    const x = el('button', 'x');
    x.type = 'button';
    x.title = 'Hide';
    x.setAttribute('aria-label', 'Hide');
    x.appendChild(icon('close', 14));
    x.addEventListener('click', () => hidePill(true));
    pill.append(b, x);
    layer.appendChild(pill);
  }

  function hidePill(now) {
    clearTimeout(pillTimer);
    const hide = () => { closeMenu(); pill?.remove(); pill = null; pillInfo = null; };
    now ? hide() : (pillTimer = setTimeout(hide, 10000));
  }

  function onPlaying(m) {
    track(m);
    // Only audible, invisible playback gets the pill; muted hidden videos are previews/ads.
    if (m.muted || visibleRect(m)) return;
    if (isVideo(m) && m.videoWidth && m.getBoundingClientRect().width > 0) return;
    showPill(mediaInfo(m));
    const stop = () => { if (m.paused || m.ended) hidePill(false); };
    m.addEventListener('pause', stop, { once: true });
    m.addEventListener('ended', stop, { once: true });
  }

  // Media fetched by this frame although it has no <video>/<audio> at all: the player is
  // Web Audio or lives in another realm, so offer the pill. Frames with real media elements
  // are covered by the button and onPlaying.
  let sniffTimer = 0;
  function onSniffed(kind) {
    clearTimeout(sniffTimer);
    sniffTimer = setTimeout(() => {
      scanLight();
      scanDeep();
      if (!media.size && !framePlayer()) showPill({ src: '', video: kind !== 'audio', poster: '' });
    }, 1000);
  }

  chrome.runtime.onMessage.addListener((msg) => {
    if (msg?.type === 'mm-sniffed') onSniffed(msg.kind);
  });

  // --- wiring ----------------------------------------------------------------------------
  addEventListener('pointermove', onPointerMove, { capture: true, passive: true });
  // Pointer left this frame / window entirely.
  document.documentElement.addEventListener('mouseleave', scheduleHide);
  addEventListener('scroll', () => { closeMenu(); placeButton(); }, { capture: true, passive: true });
  addEventListener('resize', () => { closeMenu(); placeButton(); });
  addEventListener('pointerdown', (e) => { if (menu && !isOurs(e)) closeMenu(); }, true);
  addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && menu) { closeMenu(); e.stopPropagation(); }
  }, true);
  document.addEventListener('fullscreenchange', () => { closeMenu(); if (hostEl) ui(); placeButton(); });
  // Media events don't bubble, but the capture phase still sees them.
  document.addEventListener('playing', (e) => onPlaying(e.target), true);
  document.addEventListener('loadedmetadata', (e) => track(e.target), true);
  // From hook.js (page world): players inside shadow DOM, and audio never added to the page.
  document.addEventListener('__mm_play', (e) => {
    const m = e.composedPath()[0];
    // Closed shadow roots retarget the path to their host element; only real media counts.
    if (m && (m.tagName === 'VIDEO' || m.tagName === 'AUDIO')) { track(m); setTimeout(() => !m.paused && onPlaying(m), 300); }
  }, true);
  addEventListener('__mm_detached', (e) => {
    try {
      const d = JSON.parse(e.detail);
      if (d.src) showPill({ src: d.src, video: !!d.video, poster: '' });
    } catch { /* ignore */ }
  });

  function start() {
    scanLight();
    scanDeep();
    setInterval(scanLight, 1500);
    setInterval(scanDeep, 6000);
  }
  document.readyState === 'loading' ? document.addEventListener('DOMContentLoaded', start, { once: true }) : start();
})();
