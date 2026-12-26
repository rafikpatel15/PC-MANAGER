// PC Manager browser extension, background worker.
//
// 1. Link to the app: a native-messaging port to PCManagerHost.exe stays open while the
//    browser runs (it also keeps this service worker alive) and reconnects if the app restarts.
// 2. Download takeover: a new browser download is paused at once; if the app answers, the
//    browser's copy is cancelled and erased and the app takes it over (URL, page, cookies, user
//    agent). "Let browser download" (or no app) gives it back to the browser. While the app takes
//    downloads, the browser's own download bubble is turned off, so only the app's dialog opens.
// 3. Video and audio: watches each tab's traffic for media (HLS/DASH manifests and media files,
//    with the headers the page sent), so the Download button on players can offer them when a
//    site isn't one yt-dlp knows. The app lists the formats, downloads the one picked in its
//    queue; its list shows the progress and a notification says when the file is saved.

const HOST = 'com.innovationhub.pcmanager';
const MAX_ITEMS = 80;

// ---- link to the app ----------------------------------------------------------------

let port = null;
let ready = null;             // Promise<boolean> for the current connection's hello
let everConnected = false;
let userExited = false;       // the app said the user chose Exit: check back now and then only
let seq = 0;
const pending = new Map();    // request id -> { resolve, reject }
const handedBack = new Map(); // url -> time: downloads given back to the browser, not to capture again
let capture = true;
let wasLinked = false;         // the app has answered before (kept across restarts of this worker, so its bubble stays hidden from the start)
const inflight = new Set();  // urls being handed over right now: a second event for the same file is dropped

// Settings > Downloads in PC Manager, sent after hello and whenever they change; kept for when the
// app isn't running. capture: take over downloads at all; minSize / exts: only those; skipSites:
// never from these; button / place / hiddenSites: the Download button on players.
let config = { capture: true, minSize: 0, exts: [], skipSites: [], button: true, place: 'top', hiddenSites: [] };

chrome.storage.local.get({ capture: true, config: null, linked: false, exited: false }).then((s) => {
  wasLinked = !!s.linked;
  if (!port) userExited = !!s.exited;
  if (s.config) config = { ...config, ...s.config };
  capture = s.config ? config.capture : s.capture;
  showCapture(); syncBrowserUi();
});

function applyConfig(msg) {
  const { type, id, ...rest } = msg;
  config = { ...config, ...rest };
  capture = config.capture !== false;
  chrome.storage.local.set({ config, capture });
  showCapture();
  syncBrowserUi();
  // Open pages pick up the button's new place or visibility.
  chrome.tabs.query({}).then((tabs) => {
    for (const t of tabs) chrome.tabs.sendMessage(t.id, { type: 'mm-config' }).catch(() => {});
  }).catch(() => {});
}

const hostOf = (u) => { try { return new URL(u).hostname.toLowerCase(); } catch { return ''; } };
function siteIn(list, url) {
  const h = hostOf(url);
  return !!h && (list || []).some((s) => { const t = String(s || '').trim().toLowerCase(); return t && (h === t || h.endsWith('.' + t)); });
}

// Downloads the settings leave with the browser: a skipped site, too small, or a type not listed.
function leaveWithBrowser(d, url) {
  if (siteIn(config.skipSites, url) || siteIn(config.skipSites, d.referrer)) return true;
  const size = d.totalBytes > 0 ? d.totalBytes : d.fileSize > 0 ? d.fileSize : 0;
  if (config.minSize > 0 && size > 0 && size < config.minSize) return true;
  if (config.exts && config.exts.length) {
    let name = baseName(d.filename);
    if (!name) { try { name = decodeURIComponent(new URL(url).pathname.split('/').pop() || ''); } catch { name = ''; } }
    const ext = name.includes('.') ? name.split('.').pop().toLowerCase() : '';
    if (ext && !config.exts.some((e) => String(e).toLowerCase().replace(/^\./, '') === ext)) return true;
  }
  return false;
}

// ---- the browser's own download bubble ---------------------------------------------------

// Hidden while the app is there to take downloads, shown again when it isn't (closed, or capture
// switched off) and for a download handed back to the browser.
let uiShown = null;
function setBrowserUi(show) {
  if (uiShown === show) return;
  uiShown = show;
  try { chrome.downloads.setUiOptions({ enabled: show }).catch(() => { uiShown = null; }); } catch { uiShown = null; }
}
// Hidden whenever the app is (or was last time) there to take downloads, even while it is still starting,
// so the browser's bubble and PC Manager's window never show together.
function syncBrowserUi() { setBrowserUi(!(capture && !userExited && (wasLinked || (port && everConnected)))); }
function setLinked(v) { if (wasLinked !== v) { wasLinked = v; chrome.storage.local.set({ linked: v }); } syncBrowserUi(); }
let uiTimer = null;
function showBrowserUiFor(ms) {
  clearTimeout(uiTimer);
  setBrowserUi(true);
  uiTimer = setTimeout(() => { uiTimer = null; syncBrowserUi(); }, ms);
}

// An unpacked extension doesn't pick up new files by itself: when PC Manager has been updated
// (the manifest on disk is newer than the one running), reload to run the new version.
async function reloadIfUpdated() {
  try {
    const onDisk = await (await fetch(chrome.runtime.getURL('manifest.json'), { cache: 'no-store' })).json();
    if (onDisk.version && onDisk.version !== chrome.runtime.getManifest().version) chrome.runtime.reload();
  } catch { /* packed, or unreadable: nothing to do */ }
}

async function browserName() {
  try { if (navigator.brave && await navigator.brave.isBrave()) return 'Brave'; } catch { /* not Brave */ }
  const brands = (navigator.userAgentData?.brands || []).map((b) => b.brand).join(' ');
  if (/Edge/i.test(brands)) return 'Edge';
  if (/Opera/i.test(brands)) return 'Opera';
  if (/Vivaldi/i.test(navigator.userAgent)) return 'Vivaldi';
  return 'Chrome';
}

// Opens the port if needed; resolves true once the app has said hello.
function connect() {
  if (ready) return ready;
  ready = new Promise((resolve) => {
    let p;
    try { p = chrome.runtime.connectNative(HOST); } catch { ready = null; resolve(false); return; }
    port = p;
    const timer = setTimeout(() => resolve(false), 12000); // the app's first start can be slow
    p.onMessage.addListener((msg) => {
      if (msg.type === 'hello') { clearTimeout(timer); everConnected = true; userExited = false; chrome.storage.local.set({ exited: false }); resolve(true); setLinked(true); reloadIfUpdated(); return; }
      if (msg.type === 'exited') { userExited = true; chrome.storage.local.set({ exited: true }); syncBrowserUi(); return; }
      if (msg.type === 'config') { applyConfig(msg); return; }
      const req = pending.get(msg.id);
      if (req) { pending.delete(msg.id); req.resolve(msg); }
    });
    p.onDisconnect.addListener(() => {
      void chrome.runtime.lastError; // "host not found" etc.: downloads stay with the browser
      clearTimeout(timer);
      if (port === p) { port = null; ready = null; }
      if (!uiTimer) syncBrowserUi();
      for (const req of pending.values()) req.reject(new Error('PC Manager closed'));
      pending.clear();
      resolve(false);
      // The app was there and went away (updated, restarted): come back when it does. After the
      // user chose Exit it stays closed, so only look once a minute for it being opened again.
      if (everConnected || userExited) setTimeout(() => { if (!port) connect(); }, userExited ? 60000 : 5000);
    });
    browserName().then((browser) => p.postMessage({ type: 'hello', browser, version: chrome.runtime.getManifest().version }));
  });
  return ready;
}

async function request(msg) {
  if (!(await connect())) throw new Error(userExited ? 'PC Manager is closed - open it to download' : 'PC Manager is not available - is it installed?');
  const id = ++seq;
  const reply = await new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    try { port.postMessage({ ...msg, id }); } catch (e) { pending.delete(id); reject(e); }
  });
  if (reply.error) throw new Error(reply.error);
  return reply;
}

async function cookieHeader(url) {
  try {
    const list = await chrome.cookies.getAll({ url });
    return list.map((c) => `${c.name}=${c.value}`).join('; ');
  } catch { return ''; }
}

// ---- download takeover ----------------------------------------------------------------

const baseName = (p) => (p || '').split(/[\\/]/).pop();

async function handOver(info) {
  const reply = await request({
    type: 'download',
    url: info.url,
    referrer: info.referrer || '',
    filename: info.filename || '',
    mime: info.mime || '',
    size: info.size > 0 ? info.size : -1,
    cookies: await cookieHeader(info.url),
    userAgent: navigator.userAgent,
    browser: await browserName(),
  });
  return reply.result; // started | later | cancelled | browser
}

chrome.downloads.onCreated.addListener(async (d) => {
  if (!capture || d.byExtensionId === chrome.runtime.id || d.state !== 'in_progress') return;
  const url = d.finalUrl || d.url;
  if (!/^https?:/i.test(url)) return; // blob:, data: and the like only exist inside the browser
  // Our own "let the browser download it" (byExtensionId isn't always filled in).
  for (const [u, t] of handedBack) if (Date.now() - t > 60000) handedBack.delete(u);
  if (handedBack.has(d.url) || handedBack.has(url)) { handedBack.delete(d.url); handedBack.delete(url); showBrowserUiFor(4000); return; }
  if (leaveWithBrowser(d, url)) { showBrowserUiFor(4000); return; }

  if (inflight.has(url)) { // the same file announced twice: the first one is being handled
    try { await chrome.downloads.cancel(d.id); } catch { /* gone already */ }
    chrome.downloads.erase({ id: d.id }).catch(() => {});
    return;
  }
  inflight.add(url);
  try {
    await takeOver(d, url);
  } finally {
    setTimeout(() => inflight.delete(url), 3000);
  }
});

async function takeOver(d, url) {
  try { await chrome.downloads.pause(d.id); } catch { /* finished already */ }
  if (!(await connect())) {
    // No app after all: the browser carries on, with its own bubble.
    setLinked(false);
    showBrowserUiFor(60000);
    chrome.downloads.resume(d.id).catch(() => {});
    return;
  }
  try { await chrome.downloads.cancel(d.id); } catch { /* gone already */ }
  chrome.downloads.erase({ id: d.id }).catch(() => {});

  let result;
  try {
    result = await handOver({ url, referrer: d.referrer, filename: baseName(d.filename), mime: d.mime, size: d.totalBytes || d.fileSize });
  } catch {
    result = 'browser';
  }
  if (result === 'browser') {
    handedBack.set(url, Date.now());
    showBrowserUiFor(60000); // until the browser's own copy starts (then a few more seconds)
    chrome.downloads.download({ url }).catch(() => { handedBack.delete(url); syncBrowserUi(); });
  }
}

// ---- media sniffing ---------------------------------------------------------------------

const tabMedia = new Map();   // tabId -> Map(url -> item)
const reqHeaders = new Map(); // requestId -> { Referer, Origin, User-Agent }

const VIDEO_EXT = /\.(mp4|m4v|webm|mkv|mov|flv|ogv|3gp|avi)$/;
const AUDIO_EXT = /\.(mp3|m4a|aac|ogg|oga|opus|flac|wav|weba)$/;
// Pieces of a stream rather than whole files: HLS/DASH segments, ranged chunks, previews.
// Also CDN speed checks (ping.m4v and the like), which aren't anyone's video.
const SEGMENT = /\.(ts|m4s|m4f|cmfv|cmfa|vtt|srt|key)$|\/(seg|segment|frag|fragment|chunk)[-_]?\d|init\.mp4$|\/range\/\d|\/(ping|speedtest|probe)\.(m4v|mp4|bin)$/;
const SEGMENT_QUERY = /[?&](range|bytestart|byteend|bytes)=/i;

function header(headers, name) {
  const h = (headers || []).find((x) => x.name.toLowerCase() === name);
  return h ? h.value : '';
}

function classify(url, status, headers) {
  if (status >= 300) return null;
  let u;
  try { u = new URL(url); } catch { return null; }
  if (u.protocol !== 'https:' && u.protocol !== 'http:') return null;
  const p = u.pathname.toLowerCase();
  const ct = (header(headers, 'content-type') || '').split(';')[0].trim().toLowerCase();

  if (/\.m3u8$/.test(p) || /mpegurl/.test(ct)) return { kind: 'hls' };
  if (/\.mpd$/.test(p) || ct === 'application/dash+xml') return { kind: 'dash' };
  // YouTube's own chunks; yt-dlp handles YouTube from the page URL instead.
  if (/googlevideo\.com$/.test(u.hostname) || SEGMENT.test(p) || SEGMENT_QUERY.test(u.search) || ct === 'video/mp2t') return null;

  let kind = VIDEO_EXT.test(p) ? 'video' : AUDIO_EXT.test(p) ? 'audio' : null;
  if (!kind && /^video\//.test(ct)) kind = 'video';
  if (!kind && /^audio\//.test(ct) && !/^audio\/(aac|mpegurl)/.test(ct)) kind = 'audio';
  if (!kind) return null;
  // Only real media responses (a .mp4 link answered with HTML is a page, not a file).
  if (ct && !/^(video|audio)\/|octet-stream|binary/.test(ct)) return null;
  // 206 replies carry the full size after the slash: "bytes 0-1023/52428800".
  const range = header(headers, 'content-range');
  const size = range && /\/(\d+)$/.test(range) ? Number(range.match(/\/(\d+)$/)[1])
    : status === 200 ? Number(header(headers, 'content-length')) || 0 : 0;
  // Tiny files are UI sounds, previews and segments, not what someone wants to save.
  if (size && size < 150 * 1024) return null;
  return { kind, size };
}

const FILTER = { urls: ['<all_urls>'], types: ['media', 'xmlhttprequest', 'object', 'other'] };

chrome.webRequest.onSendHeaders.addListener((d) => {
  if (d.tabId < 0) return;
  const h = {};
  for (const name of ['Referer', 'Origin', 'User-Agent']) {
    const v = header(d.requestHeaders, name.toLowerCase());
    if (v) h[name] = v;
  }
  reqHeaders.set(d.requestId, h);
}, FILTER, ['requestHeaders', 'extraHeaders']);

chrome.webRequest.onHeadersReceived.addListener((d) => {
  if (d.tabId < 0) return;
  const found = classify(d.url, d.statusCode, d.responseHeaders);
  if (!found) return;
  let items = tabMedia.get(d.tabId);
  if (!items) tabMedia.set(d.tabId, (items = new Map()));
  const old = items.get(d.url);
  items.delete(d.url); // re-insert so the newest stays last
  items.set(d.url, {
    url: d.url, kind: found.kind, size: found.size || old?.size || 0, frameId: d.frameId,
    headers: reqHeaders.get(d.requestId) || old?.headers || {}, time: old?.time || Date.now(), seen: Date.now(),
  });
  while (items.size > MAX_ITEMS) items.delete(items.keys().next().value);
  persistSoon();
  // Players without a media element the page script can see (Web Audio, other realms) still
  // fetch their stream; tell that frame so it can offer the download pill.
  if (!old && d.frameId >= 0) {
    chrome.tabs.sendMessage(d.tabId, { type: 'mm-sniffed', kind: found.kind }, { frameId: d.frameId }).catch(() => {});
  }
}, FILTER, ['responseHeaders', 'extraHeaders']);

const forget = (d) => reqHeaders.delete(d.requestId);
chrome.webRequest.onCompleted.addListener(forget, FILTER);
chrome.webRequest.onErrorOccurred.addListener(forget, FILTER);

// Media seen before a page (or one player frame) moved on belongs to what was there before, and
// must never be offered for what is there now. Runs after the restore below, so a list saved by an
// earlier run of this worker can't bring an old page's media back.
const lastSeen = (i) => i.seen || i.time || 0;
function dropBefore(tabId, before, frameId) {
  restored.then(() => {
    const items = tabMedia.get(tabId);
    if (!items) return;
    let changed = false;
    for (const [url, i] of items) {
      if ((frameId === undefined || i.frameId === frameId) && lastSeen(i) < before) { items.delete(url); changed = true; }
    }
    if (!items.size) tabMedia.delete(tabId);
    if (changed) persistSoon();
  });
}

// A new page in the tab starts a fresh list; a player frame loading another address (sites that open
// each film in the same embedded player) starts that frame's list afresh.
chrome.webRequest.onBeforeRequest.addListener((d) => {
  if (d.tabId < 0) return;
  if (d.type === 'main_frame') dropBefore(d.tabId, Date.now());
  else dropBefore(d.tabId, Date.now(), d.frameId);
}, { urls: ['<all_urls>'], types: ['main_frame', 'sub_frame'] });

// Sites that change page without loading one (the address changes in place): what was seen more
// than a moment before the change was the previous page's.
const tabUrls = new Map(); // tabId -> address without #
chrome.tabs.onUpdated.addListener((tabId, change) => {
  if (!change.url) return;
  const url = change.url.split('#')[0];
  const prev = tabUrls.get(tabId);
  tabUrls.set(tabId, url);
  if (prev && prev !== url) dropBefore(tabId, Date.now() - 1000);
});
chrome.tabs.onRemoved.addListener((tabId) => { tabUrls.delete(tabId); if (tabMedia.delete(tabId)) persistSoon(); });

// The worker can be restarted, so keep the sniffed lists in session storage too.
let persistTimer = 0;
function persistSoon() {
  clearTimeout(persistTimer);
  persistTimer = setTimeout(() => {
    const data = {};
    for (const [tabId, items] of tabMedia) data[tabId] = [...items.values()];
    chrome.storage.session.set({ tabMedia: data }).catch(() => {});
  }, 1000);
}
const restored = chrome.storage.session.get('tabMedia').then(({ tabMedia: data }) => {
  for (const [tabId, list] of Object.entries(data || {})) {
    const items = tabMedia.get(Number(tabId)) || new Map();
    for (const item of list) if (!items.has(item.url)) items.set(item.url, item);
    tabMedia.set(Number(tabId), items);
  }
}).catch(() => {});

// ---- where a video/audio download can come from ----------------------------------------

const isHttp = (u) => /^https?:\/\//i.test(u || '');

// Ordered most precise first; the app tries each until one works.
async function buildTargets(req, sender) {
  await restored;
  const pageUrl = sender.tab?.url || '';
  // sender.url can be the address the frame first loaded (YouTube switches videos in place), so
  // the frame's own current address wins, and the top frame is simply the tab.
  const frameUrl = sender.frameId === 0 ? pageUrl : isHttp(req.frameUrl) ? req.frameUrl : sender.url || pageUrl;
  const ua = navigator.userAgent;
  const all = [...(tabMedia.get(sender.tab?.id)?.values() || [])];
  // When the clicked frame fetched media of its own, other frames' media (ads, other players, a
  // closed player) is left out: the app would fall back to it and save the wrong video.
  const own = all.filter((i) => i.frameId === sender.frameId);
  const items = own.length ? own : all;
  const targets = [];
  const add = (url, mode, headers) => {
    if (!isHttp(url) || targets.some((t) => t.url === url && t.mode === mode)) return;
    targets.push({ url, mode, headers: { 'User-Agent': ua, ...headers } });
  };
  const sniffedHeaders = (url) => items.find((i) => i.url === url)?.headers || {};

  // 1. The element's own file, when it plays a plain URL: exactly the media that was clicked.
  if (isHttp(req.src) && !/\.m3u8|\.mpd/i.test(req.src)) add(req.src, 'direct', { Referer: frameUrl, ...sniffedHeaders(req.src) });
  // 2. Site support (YouTube, Vimeo, X, Reddit, Dailymotion, ~1800 more). An embedded player's
  //    own URL first; private embeds check the embedding page as Referer.
  if (frameUrl !== pageUrl) add(frameUrl, 'site', { Referer: pageUrl });
  add(pageUrl, 'site', {});
  // 3. Manifests / files seen on the network: the clicked frame's first, then the tab's.
  const audioOnly = /^(mp3|audio)/.test(req.preset || '');
  const rank = (i) => (i.frameId === sender.frameId ? 0 : 10)
    + ({ hls: 0, dash: 1 }[i.kind] ?? (audioOnly ? (i.kind === 'audio' ? 2 : 3) : (i.kind === 'video' ? 2 : 3)));
  // Same kind: streams newest first (the one playing now); files biggest first (the whole file, not a preview).
  const newer = (a, b) => lastSeen(b) - lastSeen(a);
  const sorted = items.slice().sort((a, b) => rank(a) - rank(b)
    || (a.kind === 'hls' || a.kind === 'dash' ? newer(a, b) : (b.size - a.size) || newer(a, b)));
  let manifests = 0;
  let files = 0;
  for (const i of sorted) {
    const manifest = i.kind === 'hls' || i.kind === 'dash';
    if (manifest ? manifests++ >= 3 : files++ >= 2) continue;
    add(i.url, 'direct', { Referer: frameUrl, ...i.headers });
  }
  // 4. A manifest URL set directly on the element (rare outside Safari-style players).
  if (isHttp(req.src)) add(req.src, 'direct', { Referer: frameUrl });
  return targets;
}

// Cookies for every site involved, so signed-in-only media and cookie-checking CDNs work.
// Google/YouTube cookies are never passed: yt-dlp handles YouTube without them, and it keeps
// the person's Google account out of it.
async function collectCookies(urls) {
  const seen = new Map();
  for (const url of new Set(urls.filter(isHttp))) {
    let list = [];
    try { list = await chrome.cookies.getAll({ url }); } catch { /* bad url */ }
    for (const c of list) {
      if (/(^|\.)(youtube|google|googlevideo|youtube-nocookie)\.com$/.test(c.domain.replace(/^\./, ''))) continue;
      seen.set(`${c.domain}|${c.path}|${c.name}`, {
        domain: c.domain, path: c.path, name: c.name, value: c.value, secure: c.secure,
        hostOnly: c.hostOnly, session: c.session, expirationDate: c.expirationDate,
      });
    }
  }
  return [...seen.values()];
}

function fmtSize(n) {
  return n >= 1e9 ? `${(n / 1e9).toFixed(1)} GB` : n >= 1e6 ? `${Math.round(n / 1e6)} MB` : `${Math.round(n / 1e3)} KB`;
}

// Short hint for the menu header: what a download would start from.
async function describe(req, sender) {
  const targets = await buildTargets(req, sender);
  const first = targets.find((t) => t.mode === 'direct');
  const items = tabMedia.get(sender.tab?.id);
  const item = first && items?.get(first.url);
  if (first && first.url === req.src) return item?.size ? `Media file · ${fmtSize(item.size)}` : 'Media file';
  const embedded = sender.frameId !== 0 && isHttp(sender.url);
  if (embedded && (!item || item.frameId !== sender.frameId)) return `Player from ${new URL(sender.url).hostname.replace(/^www\./, '')}`;
  if (item?.kind === 'hls' || item?.kind === 'dash') return `Stream found (${item.kind.toUpperCase()})`;
  if (item) return item.size ? `Media found · ${fmtSize(item.size)}` : 'Media found';
  return targets.length ? 'Will look up this page' : 'Nothing found yet - play it first';
}

// The name a download gets: the player frame's own title when it says something (sites that play
// every film in one embedded player over the same page), else the tab's title.
function titleFor(req, sender) {
  const t = String(req.frameTitle || '').trim();
  const useful = sender.frameId !== 0 && t.length > 3 && !/^(player|video|embed|watch|loading|untitled)\b/i.test(t) && !/^https?:/i.test(t);
  return useful ? t : sender.tab.title;
}

// The formats the site offers. The app keeps what it found for 10 minutes, so picking one
// starts at once; menus reopened on the same media reuse the result.
const probeCache = new Map(); // `${tabId}|${frameId}|${address}|${src}` -> { promise, at }
async function probe(req, sender) {
  // The address is part of the key: on YouTube the same player plays the next video.
  const key = `${sender.tab?.id}|${sender.frameId}|${sender.frameId === 0 ? sender.tab?.url : req.frameUrl || sender.url}|${req.src || ''}`;
  const hit = probeCache.get(key);
  if (hit && Date.now() - hit.at < 5 * 60 * 1000) return hit.promise;
  const promise = (async () => {
    const targets = await buildTargets(req, sender);
    const cookies = await collectCookies([sender.tab.url, req.frameUrl, ...targets.map((t) => t.url)]);
    const [p, hint] = await Promise.all([
      request({ type: 'media-probe', targets, title: titleFor(req, sender), cookies }),
      describe(req, sender).catch(() => ''),
    ]);
    const n = p.formats.length;
    return { ...p, hint: p.site ? `From ${p.site} · ${n} format${n === 1 ? '' : 's'}` : hint || `${n} format${n === 1 ? '' : 's'} found` };
  })();
  probeCache.set(key, { promise, at: Date.now() });
  promise.catch(() => probeCache.delete(key));
  for (const [k, v] of probeCache) if (Date.now() - v.at > 10 * 60 * 1000) probeCache.delete(k);
  return promise;
}

// ---- video/audio downloads ------------------------------------------------------------------

// Hands the pick to the app; the page only learns whether the app took it.
async function startDownload(req, sender) {
  const targets = await buildTargets(req, sender);
  const cookies = await collectCookies([sender.tab.url, req.frameUrl, ...targets.map((t) => t.url)]);
  const audio = /^(mp3|audio)/.test(req.preset || '') || /^Audio/.test(req.label || '');
  const r = await request({
    type: 'media-download', targets, title: titleFor(req, sender), cookies, pageUrl: sender.tab.url,
    probeId: req.probeId, formatId: req.formatId, preset: req.preset, label: req.label,
    kind: audio ? 'audio' : 'video', poster: req.poster || '',
  });
  return { itemId: r.itemId };
}

// Requests from the page script: { cmd, args } -> { ok, data | error }
const COMMANDS = {
  download: (args, sender) => startDownload(args, sender),
  playlist: (args, sender) => request({
    type: 'media-playlist', url: sender.frameId === 0 ? sender.tab?.url : args.frameUrl, preset: args.preset, label: args.label,
    pageTitle: args.page?.title || '', pageEntries: args.page?.entries || [],
  }),
  probe: (args, sender) => probe(args, sender),
  subtitles: (args) => request({ type: 'media-subtitles', probeId: args.probeId, lang: args.lang, auto: !!args.auto }),
  openFolder: async () => { await request({ type: 'show' }); return { ok: true }; },
  // The Download button's settings for this page: shown at all here, and where.
  config: async (args, sender) => ({
    show: config.button !== false && !siteIn(config.hiddenSites, sender.tab?.url),
    place: config.place || 'top',
  }),
};

chrome.runtime.onMessage.addListener((msg, sender, sendResponse) => {
  const fn = COMMANDS[msg?.cmd];
  if (!fn || !sender.tab) return false;
  Promise.resolve().then(() => fn(msg.args || {}, sender)).then(
    (data) => sendResponse({ ok: true, data }),
    (err) => sendResponse({ ok: false, error: err.message || String(err) }),
  );
  return true;
});

// ---- menus and the toolbar button -------------------------------------------------------

// Menus outlive the service worker, so they are made once, on install or update. (Making them on
// every start as well raced with this and failed with "duplicate id".)
chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: 'mm-link', title: 'Download with PC Manager', contexts: ['link', 'image', 'video', 'audio'] });
    chrome.contextMenus.create({ id: 'mm-capture', title: 'Send browser downloads to PC Manager', type: 'checkbox', checked: capture, contexts: ['action'] });
  });
});

// The saved on/off setting is read after the menus may already exist: just tick or untick the box.
function showCapture() {
  chrome.contextMenus.update('mm-capture', { checked: capture }, () => void chrome.runtime.lastError);
}

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  if (info.menuItemId === 'mm-capture') {
    capture = info.checked;
    config.capture = capture;
    chrome.storage.local.set({ capture, config });
    syncBrowserUi();
    request({ type: 'set-capture', on: capture }).catch(() => {}); // keep PC Manager's setting the same
    return;
  }
  if (info.menuItemId === 'mm-link') {
    const url = info.linkUrl || info.srcUrl;
    if (!/^https?:/i.test(url || '')) return;
    try { await handOver({ url, referrer: tab?.url || info.pageUrl || '' }); } catch { /* app not available */ }
  }
});

// The toolbar button opens PC Manager (starting it if needed).
chrome.action.onClicked.addListener(() => { request({ type: 'show' }).catch(() => {}); });

connect();
