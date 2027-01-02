// Foyer's service worker (docs/adr/0003). Network first, always: a saved copy is only used when Foyer doesn't answer. Home is
// saved, and whatever each part's own rules say (its worker.js, which calls self.part). Each page has a stamp, so only what has
// changed is fetched again.
//
// "Doesn't answer" includes answers that aren't Foyer's: a proxy's own refusal, or a café's Wi-Fi sign-in page. Foyer marks every
// response with X-Foyer, so anything without it counts as offline.
//
// Updates are forced. The server writes the build into VERSION, so every deploy is a different worker, and X-Foyer says which build
// answered: the moment that isn't VERSION, this worker fetches its replacement, which loads every file afresh into a cache of its
// own, takes over without waiting, deletes the old one and tells every open page to reload. To get rid of it altogether, deploy
// one that deletes the caches and unregisters.
//
// htmx's requests and the API are never touched here; changes made offline are kept and sent by js/offline.js.
'use strict';

const VERSION = '__BUILD__';
const PARTS = __PARTS__;
const FILES = __FILES__;
const SHELL = 'foyer-shell-' + VERSION + PARTS.map((part) => '-' + part.files).join('');
const WAITS = 'foyer-waits';
const PAGES = 'foyer-pages-v1';
// Which home was open last in this browser (docs/design/homes-apart/switching.md): "its id, and what goes behind the names of what's kept for it". The first home's pages have PAGES itself.
// The server says it with every page, in X-Foyer-Home.
const OPEN = 'foyer-open';
const SLOW = Number('__SLOW__') || 5000; // as whoever runs Foyer has it
// As long as anything waits for what's kept when Foyer may answer anyway.
const MOMENT = 300;
const after = (time) => new Promise((resolve) => setTimeout(resolve, time, null));
// The Home that's saved is asked for as one to keep, which leaves out the parts that keep nothing on a device. This marks it: one without is from before that.
const HOME = 'to-keep';
const OFFLINE = '/_foyer/offline.html';

// A part's rules: { files, data, told(data), keyOf(url), standIn(url), always(now), asData(url) }
//   files          what its pages need without a connection
//   data           the address listing what to save: { saves: [{ url, stamp }], always: [url] }, the second as always(now) but for the server to say. One without a stamp is kept if it's there, and not asked for
//   told(data)     given what its data last said, before any of the rest is asked
//   keyOf(url)     what its page is saved as, or null when it isn't
//   standIn(url)   the page that stands in for it otherwise
//   always(now)    pages saved every time, with no stamp, and again whenever they're looked at
//   asData(url)    its data, answered from what's saved
const parts = [];
self.part = (rules) => parts.push(rules);
// PARTS says { at, root, files, here } of each: "files" changes with what's in them and "here" says whether it's answering, so this
// script is different, and fetched again, when either is.
const missing = [];
for (const part of PARTS) try { importScripts(part.at); } catch { missing.push(part.root); }

// A part that can't be had just now (its container is being replaced) leaves the last worker in place, which has its rules: the browser
// tries again as pages are opened. After a day without it, or with no worker before this one, Foyer goes on without the part's.
async function waitFor(lost) {
  if (!lost || !self.registration.active) return;
  const cache = await caches.open(WAITS), since = await cache.match('/since');
  if (!since) await cache.put('/since', new Response(String(Date.now())));
  if (!since || Date.now() - Number(await since.text()) < 86400000) throw new Error('a part is not answering');
}

let home = null; // once read: { id, tail }
const readHome = (said) => { const [id = '', tail = ''] = (said ?? '').split(' '); return { id, tail, said: said ?? '' }; };
// What's read is used only if nobody has said a home meanwhile: theirs is the newer.
const homeNow = async () => {
  if (home) return home;
  const kept = readHome(await (await (await caches.open(OPEN)).match('/home'))?.text().catch(() => ''));
  return home ??= kept;
};
async function setHome(said) {
  if (!said || (await homeNow()).said === said) return;
  home = readHome(said);
  told = null;
  const cache = await caches.open(OPEN);
  await cache.put('/home', new Response(said));
  if (!home.tail) await cache.put('/first', new Response(home.id));
}
const pagesOf = ({ tail }) => caches.open(PAGES + tail);
const openPages = async () => pagesOf(await homeNow());
// What this worker asks for by itself is for the home that's open, and says so. If another has been opened since, it's refused. The parts' rules ask the same way, where a page's own home is known with that.
self.asks = async (url, options = {}, whose) => {
  const id = whose ?? (await homeNow()).id;
  return fetch(url, { credentials: 'same-origin', ...options, headers: { ...options.headers, ...(id ? { 'X-Foyer-Home': id } : {}) } });
};
// Homes somebody isn't in any more: their pages go.
async function keepOnly(ids) {
  const cache = await caches.open(OPEN), first = await (await cache.match('/first'))?.text(), now = await homeNow();
  const isTheirs = (tail) => ids.some((id) => tail.startsWith(`.${id.replaceAll('-', '')}.`));
  for (const name of await caches.keys()) {
    if (name.startsWith(PAGES) && (name === PAGES ? first && !ids.includes(first) : !isTheirs(name.slice(PAGES.length)))) await caches.delete(name);
  }
  if (now.id && !ids.includes(now.id)) { home = readHome(''); await cache.delete('/home'); }
}

// Goes up at sign-out, so a page being saved just then isn't put back.
let signedOut = 0;

self.addEventListener('install', (event) => {
  event.waitUntil((async () => {
    await waitFor(missing.length > 0);
    const cache = await caches.open(SHELL);
    const add = (files) => cache.addAll(files.map((file) => new Request(file, { cache: 'reload' })));
    await add(FILES);
    for (const part of parts) await add(part.files ?? []).catch(() => waitFor(true));
    await self.skipWaiting();
  })());
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    for (const name of await caches.keys()) if (name !== SHELL && name !== OPEN && !name.startsWith(PAGES)) await caches.delete(name);
    // The page is asked for while this worker wakes up, which on a phone can take a while (Safari 15.4+, Chrome).
    await self.registration.navigationPreload?.enable().catch(() => { /* not supported */ });
    await self.clients.claim();
    for (const client of await self.clients.matchAll({ type: 'window' })) client.postMessage({ version: VERSION });
    // Last, so that nothing puts off taking the pages: one that opens meanwhile isn't taken.
    const pages = await openPages(), home = await pages.match('/');
    if (home && home.headers.get('X-Stamp') !== HOME) await pages.delete('/');
  })());
});

// A notification (Web Push): { title, body, url, tag, key, icon }. The icon is the logo of the part it's from. The key is which it is on the list under the bell, when it's there. One with the tag of one still showing replaces it. Every push must show
// something (iOS stops sending otherwise), so one that can't be read still says it's from Foyer.
const ours = (path) => typeof path === 'string' && /^\/(?![/\\])/.test(path);
self.addEventListener('push', (event) => {
  let data = {};
  try { data = event.data?.json() ?? {}; } catch { /* not JSON: shown plainly */ }
  const options = { body: typeof data.body === 'string' ? data.body : '', icon: ours(data.icon) ? data.icon : '/_foyer/icons/icon-192.png', badge: '/_foyer/icons/badge.png', data: { url: ours(data.url) ? data.url : '/', key: typeof data.key === 'string' ? data.key : null, home: typeof data.home?.id === 'string' ? data.home : null } };
  if (typeof data.tag === 'string' && data.tag) { options.tag = data.tag; options.renotify = true; }
  event.waitUntil((async () => {
    const title = typeof data.title === 'string' && data.title ? data.title : 'Foyer', whose = options.data.home;
    // Sent with its home only to somebody in several, and said only when it isn't the one that's open.
    const away = whose && whose.id !== (await homeNow().catch(() => null))?.id;
    await self.registration.showNotification(away ? `${whose.name}: ${title}` : title, options);
  })());
});

// Tapped: to Foyer's open window, taken to the notification's page, else a new one. Foyer is told besides, so it goes from the list; with no connection the page still opens,
// and it stays there until its time is up.
// The page is asked to go there itself (foyer.open), so what's half typed or a cook under way isn't lost: it says whether it has. One that says nothing in a moment (an older build, a phone still waking it,
// a page that isn't Foyer's) is taken there. Whatever fails ends in a new window: an iPhone can refuse to focus or to move one it has put to sleep.
const ANSWERS = 1500;
const asksPage = (client, url) => new Promise((resolve) => {
  const { port1, port2 } = new MessageChannel();
  port1.onmessage = (event) => resolve(event.data);
  setTimeout(resolve, ANSWERS, null);
  client.postMessage({ open: url }, [port2]);
});
async function openAt(url) {
  const open = (await self.clients.matchAll({ type: 'window', includeUncontrolled: true })).find((client) => new URL(client.url).origin === self.location.origin);
  if (!open) return self.clients.openWindow(url);
  try {
    const client = await open.focus() || open;
    if (client.url === url) return client;
    const said = await asksPage(client, url);
    return said && said !== 'no' ? client : await client.navigate(url);
  } catch {
    return self.clients.openWindow(url);
  }
}
self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  // One of another home goes to where it's asked whether to switch. The server knows which is open.
  const whose = event.notification.data?.home?.id, to = event.notification.data?.url || '/';
  const url = new URL(whose ? `/homes/at?home=${encodeURIComponent(whose)}&to=${encodeURIComponent(to)}` : to, self.location.origin).href;
  const key = event.notification.data?.key;
  if (key) event.waitUntil(self.asks('/attention/opened', { method: 'POST', keepalive: true, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ key }) }, whose).catch(() => {}));
  event.waitUntil(openAt(url));
});

self.addEventListener('message', (event) => {
  // A page says which home it's of as it's loaded, for a worker that hasn't seen one yet. Only one that has just switched is believed over what the server said last.
  if (event.data?.home) event.waitUntil((async () => { if (event.data.now || !(await homeNow()).id) await setHome(event.data.home); })());
  if (event.data?.homes) event.waitUntil(keepOnly(event.data.homes));
});
self.addEventListener('message', (event) => { if (event.data === 'save') event.waitUntil(saveAll().then((all) => { if (!all) event.source?.postMessage({ unsaved: true }); })); });

self.addEventListener('fetch', (event) => {
  const request = event.request, url = new URL(request.url);
  if (url.origin !== self.location.origin) return;
  if (request.method === 'POST' && url.pathname === '/signout') {
    signedOut++;
    // Of every home.
    home = readHome('');
    event.waitUntil((async () => { for (const name of await caches.keys()) if (name === OPEN || name.startsWith(PAGES)) await caches.delete(name); })());
    return;
  }
  if (request.headers.has('X-Foyer-Live')) return;
  if (request.method === 'POST' && request.mode === 'navigate') event.respondWith(post(request));
  if (request.method !== 'GET') return;
  if (request.mode === 'navigate') event.respondWith(page(event, url));
  else if (parts.some((part) => part.data === url.pathname || part.asData?.(url))) event.respondWith(data(request, url.pathname));
  else if (/^\/(_foyer|[a-z]+\/_assets)\/|^\/manifest\.webmanifest$/.test(url.pathname)) event.respondWith(asset(event));
});

// Whether Foyer itself answered; and if it's another build than this worker's, get that build's (asked for once).
let asked = VERSION;
function isOurs(response) {
  const version = response.headers.get('X-Foyer');
  if (version && version !== VERSION && version !== asked) {
    asked = version;
    self.registration.update().catch(() => { asked = VERSION; });
  }
  return version !== null;
}

// A file named by its content (?v=) or a font never changes, so a kept one is used without asking. When it's slow to read, Foyer is asked as well, and whichever has the file first gives it.
async function asset(event) {
  const url = new URL(event.request.url), fixed = url.searchParams.has('v') || url.pathname.startsWith('/_foyer/fonts/');
  const opened = caches.open(SHELL), find = (what) => opened.then((cache) => cache.match(what)).catch(() => undefined);
  const read = fixed ? find(event.request) : Promise.resolve();
  const kept = await Promise.race([read, after(MOMENT)]);
  if (kept) return kept;
  let refused, lost;
  const live = fetch(event.request, { cache: fixed ? 'default' : 'no-cache' }).then((response) => {
    if (!response.ok || !isOurs(response)) {
      refused = response;
      return null;
    }
    // Only what the server says is that content: mid-deploy, the other build answers with its own.
    if (!url.search || /immutable/.test(response.headers.get('Cache-Control'))) {
      const copy = response.clone();
      event.waitUntil(opened.then((cache) => cache.put(event.request, copy)).catch(() => {}));
    }
    return response;
  }).catch((error) => { lost = error; return null; });
  event.waitUntil(live);
  // The first with a file; one with none leaves it to the other.
  const soon = (reading) => Promise.race([reading, after(SLOW)]);
  const file = await Promise.race([live.then((response) => response || soon(read)), read.then((saved) => saved || live)]) || await soon(find(url.pathname)) || refused;
  if (file) return file;
  throw lost;
}

// A form post with nobody to answer it: say so in Foyer's own words.
async function post(request) {
  try {
    const response = await fetch(request);
    if (response.type === 'opaqueredirect' || isOurs(response)) return response;
  } catch { /* offline */ }
  return shell(OFFLINE);
}

async function data(request, key) {
  try {
    const response = await fetch(request);
    if (isOurs(response)) return response;
  } catch { /* offline */ }
  // A page of another home gets nothing of this one's.
  const now = await homeNow(), says = request.headers.get('X-Foyer-Home');
  if (says && now.id && says !== now.id) return Response.error();
  return (await (await pagesOf(now)).match(key)) || Response.error();
}

const first = (ask) => { for (const part of parts) { const answer = ask(part); if (answer) return answer; } return null; };
const keyOf = (url) => (url.pathname === '/' ? '/' : first((part) => part.keyOf?.(url)));
const always = (now) => ['/', ...parts.flatMap((part) => part.always?.(now) ?? [])];

// Each part hears what its data said when it was saved: once as this worker wakes, and again when it's fetched. If it can't be read, the parts go by what's usual, and it's
// tried again next time; nothing waits long for it.
let told = null;
const tell = () => Promise.race([after(MOMENT), told ??= (async () => {
  const cache = await openPages();
  await Promise.all(parts.map(async (part) => { const saved = part.told && await cache.match(part.data); if (saved) part.told(await saved.json()); }));
})().catch(() => { told = null; })]);

// One a part's data says to keep whatever happens (its "always"), as it's saved: with no stamp.
const changing = async (key) => (await (await openPages()).match(key))?.headers.get('X-Stamp') === '';

// When the page that last said a home was asked for: one that was slow doesn't bring back the home that was left.
let homeAsked = 0;
async function page(event, url) {
  const started = Date.now(), generation = signedOut;
  // Asked for by the browser while this worker woke up, where it can (navigation preload).
  const preloaded = event.preloadResponse ? event.preloadResponse.catch(() => undefined) : Promise.resolve(undefined);
  const asked = preloaded.then((response) => response || fetch(event.request));
  asked.catch(() => {}); // it's answered below
  await tell();
  const key = keyOf(url);
  const network = asked.then((response) => {
    // A redirect (to sign in) can't be read here: the browser follows it.
    if (response.type === 'opaqueredirect') return response;
    if (!isOurs(response)) return null;
    const whose = response.headers.get('X-Foyer-Home');
    if (whose && started >= homeAsked) { homeAsked = started; event.waitUntil(setHome(whose)); }
    if (key === '/' && plain(url)) event.waitUntil(keepHome(response, generation));
    else if (key && plain(url)) {
      const copy = response.clone();
      event.waitUntil((async () => { if (always(new Date()).includes(key) || await changing(key)) await store(key, copy, generation, started); })());
    }
    return response;
  }, () => null);

  const instead = first((part) => part.standIn?.(url));
  // What's saved is no reason to keep Foyer's own answer waiting, or to go without it.
  const kept = (async () => (key && await load(key)) || (instead ? await shell(instead) : null))().catch(() => null);
  event.waitUntil(network);
  const answer = await Promise.race([network, kept.then((saved) => (saved ? after(SLOW) : network))]);
  // Asked for too much at once: the copy, if there's one, says so and looks again in a while.
  if (answer?.status === 429) return (key && await load(key, ' data-busy').catch(() => null)) || answer;
  return answer || await kept || shell(OFFLINE);
}

// The Home on the screen isn't the one to keep.
const ask = (key) => self.asks(key, { headers: key === '/' ? { 'X-Foyer-Kept': '1' } : {} });
async function keepHome(shown, generation) {
  if (!shown.ok || shown.redirected) return;
  const started = Date.now(), response = await ask('/').catch(() => null);
  if (response && isOurs(response)) await store('/', response, generation, started, HOME);
}

// A page with no data of its own, told that it stands in for another.
async function shell(file) {
  const saved = await caches.match(file);
  if (!saved) return Response.error();
  return new Response((await saved.text()).replace('<html ', `<html data-offline data-home="${(await homeNow()).said}" `), { headers: { 'Content-Type': 'text/html; charset=utf-8' } });
}

// Not a page with an error or a search on it.
const plain = (url) => [...url.searchParams.keys()].every((name) => name === 'view');

const lacks = (page) => page.includes('class="gone"'), mayOf = (page) => /data-may="(\w+)"/.exec(page)?.[1];

// Two saves can overlap: the one asked for last is kept.
async function store(key, response, generation, started, stamp) {
  if (!response.ok || response.redirected) return null;
  const body = await response.text();
  if (generation !== signedOut) return null;
  // In the home it's from, whichever is open by now.
  const cache = await pagesOf(response.headers.has('X-Foyer-Home') ? readHome(response.headers.get('X-Foyer-Home')) : await homeNow()), saved = await cache.match(key);
  if (saved && Date.parse(saved.headers.get('X-Saved')) > started) return null;
  // A Home that a part was too slow for doesn't take the place of a whole one, for a day. It does if whose it is, or what they may open, isn't what it was.
  if (stamp === HOME && lacks(body) && saved?.headers.get('X-Stamp') === HOME && started - Date.parse(saved.headers.get('X-Saved')) < 86400000) {
    const was = await saved.clone().text();
    if (!lacks(was) && mayOf(was) && mayOf(was) === mayOf(body)) return null;
  }
  await cache.put(key, new Response(body, { headers: { 'Content-Type': response.headers.get('Content-Type'), 'X-Saved': new Date(started).toISOString(), 'X-Stamp': stamp || '' } }));
  return body;
}

// A saved page says so on <html>, which js/offline.js turns into the "You're offline" bar.
async function load(key, also = '') {
  const saved = await (await openPages()).match(key);
  if (!saved || (key === '/' && saved.headers.get('X-Stamp') !== HOME)) return null;
  return new Response((await saved.text()).replace('<html ', `<html data-saved="${saved.headers.get('X-Saved')}"${also} `), { headers: { 'Content-Type': 'text/html; charset=utf-8' } });
}

// One at a time; asked again meanwhile, it goes once more at the end.
let saving = null, again = false;
function saveAll() {
  if (saving) {
    again = true;
    return saving;
  }
  // Says whether it got everything. Offline, or signed out, it keeps what's saved.
  saving = (async () => {
    let all;
    do {
      again = false;
      all = await saveOnce().then(() => true, () => false);
    } while (again);
    return all;
  })().finally(() => { saving = null; });
  return saving;
}

async function saveOnce() {
  await tell();
  const generation = signedOut, cache = await openPages(), queue = [], keep = new Set(always(new Date()));
  const get = async (key, stamp) => {
    const started = Date.now(), response = await ask(key);
    // Asked for too much at once: what's saved stays, and it's asked for again.
    // Nor is anything saved once another home is open.
    if (!isOurs(response) || response.status === 429 || response.headers.has('X-Foyer-Other-Home')) throw new Error('not now');
    // Not there, or not theirs to open any more: one permission taken away sends its pages to /denied (and so does a sign-in that didn't finish).
    const to = new URL(response.url), denied = response.redirected && to.pathname === '/denied' && !to.searchParams.has('unfinished');
    if (denied || response.status === 403 || response.status === 404) keep.delete(key);
    return store(key, response, generation, started, stamp);
  };

  await Promise.all([...keep].map((key) => get(key, key === '/' ? HOME : '')));
  for (const part of parts) {
    if (!part.data) continue;
    const text = await get(part.data);
    // Its container isn't answering: leave what's saved of it. Not open to this person any more: that goes.
    if (!text) {
      const { status } = await self.asks(part.data);
      if (status < 500 && status !== 429) continue;
      const root = part.data.slice(0, part.data.indexOf('/', 1) + 1);
      for (const request of await cache.keys()) { const path = new URL(request.url).pathname; if (path.startsWith(root)) keep.add(path); }
      continue;
    }
    keep.add(part.data);
    const listed = JSON.parse(text);
    part.told?.(listed);
    // Data from before it said (its container is a build behind): what was kept that way stays, and is asked for again.
    const root = part.data.slice(0, part.data.indexOf('/', 1) + 1);
    if (!listed.always) for (const request of await cache.keys()) {
      const path = new URL(request.url).pathname;
      if (path.startsWith(root) && !keep.has(path) && await changing(path)) { keep.add(path); queue.push([path, '']); }
    }
    for (const url of listed.always ?? []) {
      keep.add(url);
      queue.push([url, '']);
    }
    for (const { url, stamp } of listed.saves) {
      keep.add(url);
      // With no stamp it's only left as it is: a page that isn't there for the one last looked at may be for another, whose is kept under the same address and a query.
      if (stamp === undefined) continue;
      if ((await cache.match(url))?.headers.get('X-Stamp') !== stamp) queue.push([url, stamp]);
    }
  }

  // A few at a time, in order. One lost on the way (a phone moving between Wi-Fi and mobile data) is asked for once more.
  await Promise.all([1, 2, 3].map(async () => {
    while (queue.length > 0 && generation === signedOut) {
      const next = queue.shift();
      try { await get(...next); } catch { await new Promise((resolve) => setTimeout(resolve, 1000)); await get(...next); }
    }
  }));
  // What belongs to a part whose rules aren't here is left alone.
  for (const request of await cache.keys()) {
    const path = new URL(request.url).pathname;
    if (!keep.has(path) && !missing.some((root) => path.startsWith(root))) await cache.delete(request);
  }
}
