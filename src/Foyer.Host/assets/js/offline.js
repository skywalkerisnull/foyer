// Foyer without a connection, and as an installed app (docs/adr/0003). js/sw.js serves the saved pages; this looks after what's
// done on them. js/foyer.js, loaded next, swaps pages and says what failed; the parts' own scripts, after that, add to it here:
//
//   foyer.canWait([{ url, label, show, reset }])   their forms that can wait to be sent: which address, what to call it, how
//                                                  it looks done meanwhile
//   foyer.takes(form => true | false | undefined)  a form that waits in some other way
//   foyer.sends({ waiting, says, send })           what that other way has waiting: how many, in words, and sending it once Foyer answers
//   foyer.onPage(() => …)                          what each of their pages needs, loaded or swapped in
//
// A change waits in this device's storage, in order, with an id, so sending it twice does it once (SentChanges.cs), and
// with when it was made, so it isn't done to records that have since been replaced (BeforeReplaced.cs). The bar
// lists what's waiting, with Undo. One that's refused is dropped and the bar says why, with to= in its address where something can be done about it, but for one refused with keep= beside the
// error= in its address, for something that may yet change (a feature turned off, ADR-0012): it stays, saying why, and is tried
// again from the next page, until it goes or is removed. One that was saved can have something to say too, with said= in its
// address, and to= the page here where that can be put right: the bar shows both until OK. If the answer is lost on the way,
// so are its words: sent again, a change that was done is only answered that it was.
(() => {
  'use strict';
  const OUTBOX = 'foyer.outbox', PROBLEMS = 'foyer.problems', SAID = 'foyer.said';
  const root = document.documentElement;
  const saved = root.dataset.saved;                 // sw.js: this is a copy from then
  const standIn = root.dataset.offline !== undefined; // sw.js: this stands in for another page
  const busy = root.dataset.busy !== undefined;      // sw.js: and it's shown because Foyer was asked for too much at once
  const waits = JSON.parse(root.dataset.waits ?? '{}'); // in ms, where whoever runs Foyer has changed one
  const user = document.querySelector('meta[name=foyer-user]')?.content ?? '';
  const kinds = [], takers = [], senders = [], pages = [], kept = new Set();
  let offline = saved !== undefined || standIn, sending = false, stuck = false;

  const list = name => { try { return JSON.parse(localStorage.getItem(name)) ?? []; } catch { return []; } };
  const setList = (name, value) => { try { localStorage.setItem(name, JSON.stringify(value)); return true; } catch { return false; } };
  const field = (change, name) => change.fields.find(f => f[0] === name)?.[1] ?? null;
  const kindOf = url => kinds.find(k => k.url.test(url));

  // ---- Keeping a change ----

  function queue(url, fields, label, options = {}) {
    const change = { id: options.id ?? crypto.randomUUID(), url, fields, label, user: options.user || user, undo: options.undo !== false, at: Date.now() };
    foyer.forgetAhead?.();
    if (!setList(OUTBOX, [...list(OUTBOX), change])) return null;
    bar();
    return change;
  }

  // The id a form went with when it was tapped. Kept because its answer didn't come, it goes later with the same one: it may have been done.
  const tapped = new WeakMap();

  // A form that can wait: keeps it and shows it done. False when it can't.
  function take(form) {
    if (!(form instanceof HTMLFormElement) || form.method !== 'post') return false;
    for (const taker of takers) {
      const taken = taker(form);
      if (taken !== undefined) { if (taken) bar(); return taken; }
    }
    const url = form.getAttribute('action') ?? '', kind = kindOf(url);
    if (!kind?.label || !form.reportValidity()) return false;
    const fields = [...new FormData(form)].filter(([name, value]) => name !== '__RequestVerificationToken' && typeof value === 'string');
    const change = queue(url, fields, kind.label(form), { id: tapped.get(form) });
    if (!change) return false;
    kind.show?.(form, change);
    if (kind.reset) form.reset();
    return true;
  }

  // On a page as it was saved: everything since, again.
  const showChanges = () => list(OUTBOX).forEach(change => {
    const kind = kindOf(change.url);
    if (kind?.show) for (const form of document.querySelectorAll('form')) {
      if (form.getAttribute('action') === change.url && (!kind.same || kind.same(form, change))) kind.show(form, change);
    }
    kind?.added?.(change);
  });

  // ---- The bar ----

  const button = (text, click, label) => {
    const b = Object.assign(document.createElement('button'), { type: 'button', className: 'words', textContent: text });
    if (label) b.setAttribute('aria-label', label);
    b.addEventListener('click', click);
    return b;
  };

  function bar() {
    waitingList();
    const el = document.getElementById('offline-bar');
    if (!el) return;
    el.hidden = !offline;
    if (!offline) return;
    let text = busy ? 'Foyer has been asked for too much at once.' : "You're offline.";
    if (saved) {
      const at = new Date(saved), time = at.toLocaleTimeString('en-AU', document.documentElement.dataset.clock ? { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' } : { hour: 'numeric', minute: '2-digit' });
      const day = at.toDateString() === new Date().toDateString() ? 'today' : at.toLocaleDateString('en-AU', { weekday: 'short', day: 'numeric', month: 'short' });
      text += ` Saved ${day} at ${time}.`;
    }
    for (const sender of senders) text += sender.says();
    if (el.textContent !== text) el.textContent = text;
  }

  function waitingList() {
    const el = document.getElementById('sync-bar'), changes = list(OUTBOX), problems = list(PROBLEMS), said = list(SAID);
    if (!el) return;
    const open = el.querySelector('details')?.open || changes.some(c => c.why);
    const others = offline ? '' : senders.map(s => s.says()).join('').trim();
    el.hidden = changes.length + problems.length + said.length === 0 && !others;
    el.textContent = '';
    if (others) el.append(Object.assign(document.createElement('p'), { textContent: others }));
    for (const problem of problems) {
      const p = Object.assign(document.createElement('p'), { textContent: `Couldn't save “${problem.label}”. ${problem.why}` });
      p.setAttribute('role', 'alert');
      if (problem.to) p.append(' ', Object.assign(document.createElement('a'), { href: problem.to, textContent: 'See what you can do' }));
      el.append(p);
    }
    for (const { words, to } of said) {
      const p = Object.assign(document.createElement('p'), { textContent: words });
      p.setAttribute('role', 'alert');
      if (to) p.append(' ', Object.assign(document.createElement('a'), { href: to, textContent: 'Change it' }));
      el.append(p);
    }
    if (problems.length + said.length > 0) el.append(button('OK', () => { setList(PROBLEMS, []); setList(SAID, []); bar(); }));
    if (changes.length === 0) return;
    const details = Object.assign(document.createElement('details'), { open }), ul = document.createElement('ul');
    for (const change of changes) {
      const li = document.createElement('li');
      li.append(change.label + ' ');
      const drop = () => { setList(OUTBOX, list(OUTBOX).filter(c => c.id !== change.id)); location.reload(); };
      if (change.why) {
        li.append(change.why + ' Kept here until it can be sent. ');
        li.append(button('Remove', () => { if (confirm(`“${change.label}” hasn't been sent. If you remove it, it's lost. Remove it anyway?`)) drop(); }, 'Remove ' + change.label));
      } else if (change.undo) li.append(button('Undo', drop, 'Undo ' + change.label));
      ul.append(li);
    }
    details.append(Object.assign(document.createElement('summary'), { textContent: `${changes.length === 1 ? '1 change' : changes.length + ' changes'} to send` }), ul);
    el.append(details);
    // Made under another sign-in: someone else's, or one's own from before Foyer was registered afresh. It never goes from this one, and holds up the rest.
    if (!user || !changes.some(c => c.user && c.user !== user)) return;
    el.append(Object.assign(document.createElement('p'), { textContent: "Some of these were made with another sign-in, so they can't be sent from yours. They're kept for whoever made them. If that was you, remove them and do them again." }));
    el.append(button('Remove those', () => {
      if (!confirm("What was made with another sign-in hasn't been sent. If you remove it, it's lost. Remove it anyway?")) return;
      setList(OUTBOX, list(OUTBOX).filter(c => !c.user || c.user === user));
      location.reload();
    }));
  }

  // One that was refused was pressed some time ago, perhaps far down another page: the person is brought to why, once.
  function tell() {
    const problems = list(PROBLEMS);
    if (!problems.some(p => !p.told) || foyer.busy()) return;
    const why = document.querySelector('#sync-bar [role=alert]');
    if (!why) return;
    setList(PROBLEMS, problems.map(p => ({ ...p, told: true })));
    why.tabIndex = -1;
    why.focus({ preventScroll: true });
    requestAnimationFrame(() => why.scrollIntoView({ block: 'center' }));
  }

  // ---- Going offline: a request Foyer itself didn't answer ----

  const wentOffline = () => { offline = true; bar(); };

  // Known to be offline: don't wait for the request to fail.
  document.addEventListener('submit', event => {
    if (!offline || !take(event.target)) return;
    event.preventDefault();
    event.stopImmediatePropagation();
  }, true);

  document.addEventListener('htmx:configRequest', event => {
    const form = event.detail.elt;
    if (!(form instanceof HTMLFormElement) || event.detail.verb !== 'post' || !kindOf(form.getAttribute('action') ?? '')?.label) return;
    tapped.set(form, crypto.randomUUID());
    event.detail.headers['X-Foyer-Tap'] = tapped.get(form);
  });
  document.addEventListener('htmx:beforeSend', event => {
    const form = event.detail.elt;
    if (form instanceof HTMLFormElement && (takers.some(t => t.mine?.(form)) || kindOf(form.getAttribute('action') ?? ''))) event.detail.xhr.timeout = waits.form ?? 8000; // a shop's one bar of signal
  });

  // Here first (js/foyer.js says "That didn't save" about the rest): a change that can wait is kept instead.
  for (const lost of ['htmx:sendError', 'htmx:timeout', 'htmx:responseError']) {
    document.addEventListener(lost, event => {
      const xhr = event.detail.xhr;
      // Too much at once, and it's the form itself that was turned away: nothing was done, so it can go later and only once. Of the page after it Foyer says "GET", and then it's saved.
      const later = xhr?.status === 429 && xhr.getResponseHeader('X-Foyer-Refused') === 'POST';
      if (!later && xhr?.getResponseHeader('X-Foyer')) return; // Foyer answered, with an error
      if (!later) wentOffline();
      if (take(event.detail.elt)) event.stopImmediatePropagation();
      tapped.delete(event.detail.elt);
    });
  }
  // Its answer came: whatever is pressed there next is another.
  document.addEventListener('htmx:afterRequest', event => { if (event.detail.successful) tapped.delete(event.detail.elt); });

  // ---- Coming back ----

  // Asked of Foyer itself, never the worker's copy.
  async function live(url, options = {}, wait = waits.form ?? 8000) {
    const response = await fetch(url, { credentials: 'same-origin', cache: 'no-store', signal: AbortSignal.timeout(wait), ...options, headers: { 'X-Foyer-Live': '1', ...options.headers } });
    if (!response.headers.has('X-Foyer')) throw new Error('not Foyer');
    // Too much at once isn't a no: what waits is kept, and goes later. Nor is that it's still being done, from a page that was left (SentChanges.cs).
    if (response.headers.has('X-Foyer-Not-Yet') || response.status === 429) throw Object.assign(new Error('not now'), { busy: true });
    return { response, text: await response.text() };
  }

  const couldnt = (label, why, to) => setList(PROBLEMS, [...list(PROBLEMS), { label, why, to }]);

  // The whole address, as what's left of one without its origin can point elsewhere. One that can't be read is no link, and never
  // keeps the change from leaving the queue.
  const here = to => { try { const url = new URL(to, location.origin); return to && url.origin === location.origin ? url.href : undefined; } catch { return undefined; } };

  // A page's form token and whose page it is, or null when signed out.
  async function signedIn(url) {
    const { response, text } = await live(url);
    if (!response.ok || response.redirected) return null;
    const page = new DOMParser().parseFromString(text, 'text/html');
    const token = page.querySelector('input[name=__RequestVerificationToken]')?.value, who = page.querySelector('meta[name=foyer-user]')?.content;
    return token && who ? { token, who } : null;
  }

  // One that was refused and stayed, filled in again and kept as well: the later one goes, and the first goes with it once it's saved.
  const replaces = (later, change) => !!change.why && later.at > change.at && later.url === change.url && field(change, 'Form.Id') !== null && field(later, 'Form.Id') === field(change, 'Form.Id');

  // In order, as plain form posts: a refused one comes back to a page with error= in its address. False when they have to wait
  // (signed out, or as somebody else).
  async function sendChanges() {
    if (list(OUTBOX).length === 0) return true;
    const session = await signedIn('/');
    if (!session) return false;
    for (let change; (change = list(OUTBOX).find(c => !kept.has(c.id) && !list(OUTBOX).some(n => replaces(n, c))));) {
      if (change.user && change.user !== session.who) return false;
      const body = new URLSearchParams([['__RequestVerificationToken', session.token], ...change.fields]);
      const { response } = await live(change.url, { method: 'POST', body, headers: { 'X-Foyer-Change': change.id, 'X-Foyer-Made': String(change.at ?? '') } }, waits.send ?? 20000);
      if (response.status >= 500) throw new Error(String(response.status));
      const at = new URL(response.url);
      let why = at.searchParams.get('error');
      if (!why && (!response.ok || at.pathname === '/denied')) why = response.status === 404 ? "It's no longer there." : "You can't do that.";
      if (why && at.searchParams.has('keep')) {
        for (const c of list(OUTBOX)) if (c.id === change.id || replaces(change, c)) kept.add(c.id);
        setList(OUTBOX, list(OUTBOX).map(c => c.id === change.id ? { ...c, why } : c));
        continue;
      }
      if (why) couldnt(change.label, why, here(at.searchParams.get('to')));
      else if (at.searchParams.get('said')) setList(SAID, [...list(SAID), { words: at.searchParams.get('said'), to: here(at.searchParams.get('to')) }]);
      setList(OUTBOX, list(OUTBOX).filter(c => c.id !== change.id && (why || !replaces(change, c))));
    }
    return true;
  }

  // How many the parts have waiting.
  const theirs = () => senders.reduce((n, s) => n + s.waiting(), 0);

  async function reconnect() {
    const left = () => list(OUTBOX).length + theirs(), before = left();
    let some = theirs() > 0 || (list(OUTBOX).some(c => !kept.has(c.id)) && !stuck);
    if (sending || (!offline && !some)) return;
    sending = true;
    try {
      if (!(await live('/health/live')).response.ok) return;
      for (const sender of senders) await sender.send();
      stuck = !(await sendChanges());
      // Nothing went, so the page has no news to load again for: it would only find the same waiting, and load again.
      if (left() === before) some = false;
      offline = false;
      bar();
      // What was sent isn't on the kept pages yet, however lately they were saved.
      if (some) { sessionStorage.removeItem(SAVED_AT); save(false); }
      later();
      // A part's page may have somewhere better to go, or something to finish.
      if (!document.dispatchEvent(new CustomEvent('foyer:back', { cancelable: true }))) return;
      // The saved copy makes way for the real page, but not while someone is typing or has a sheet open.
      if ((saved || standIn || (some && !document.querySelector('[data-live]'))) && !foyer.busy()) location.reload();
      else tell();
    } catch (error) {
      // Foyer is there. What waits goes at the next look.
      if (!error?.busy) wentOffline();
    } finally {
      sending = false;
    }
  }

  window.addEventListener('online', reconnect);
  window.addEventListener('offline', wentOffline);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) reconnect(); });
  setInterval(() => { if (!document.hidden) reconnect(); }, waits.again ?? 15000);

  // ---- Keeping the saved pages fresh ----

  // After a page load only every few minutes, but always after a change or an update. Never while someone is tapping about: on
  // an iPhone the worker's saving holds up the next page, so it waits for the screen to be left alone for a few seconds.
  const SAVED_AT = 'foyer.saved', EVERY = waits.save ?? 300000, QUIET = 4000, AGAIN = 20000;
  let saving = null, pending = false, active = null;
  function save(loaded) {
    if (loaded && Date.now() - Number(sessionStorage.getItem(SAVED_AT) ?? 0) < EVERY) return;
    pending = true;
    later();
  }
  function later() {
    if (!pending) return;
    clearTimeout(saving);
    saving = setTimeout(() => {
      const worker = navigator.serviceWorker?.controller ?? active;
      if (offline || !worker || !user) return;
      pending = false;
      sessionStorage.setItem(SAVED_AT, Date.now());
      worker.postMessage('save');
    }, QUIET);
  }
  for (const name of ['pointerdown', 'keydown', 'scroll']) document.addEventListener(name, later, { passive: true, capture: true });

  document.addEventListener('submit', event => {
    if (event.target.getAttribute?.('action') === '/signout' && (list(OUTBOX).length > 0 || theirs() > 0)
      && !confirm("Something you did offline hasn't been sent yet. Signing out now loses it. Sign out anyway?")) { event.preventDefault(); return; }
    if (event.target instanceof HTMLFormElement && event.target.method === 'post') sessionStorage.removeItem(SAVED_AT);
    // Signing out leaves nothing behind: sw.js drops the pages, this drops the rest.
    if (event.target.getAttribute?.('action') === '/signout') localStorage.clear();
  });
  document.addEventListener('htmx:afterRequest', event => { if (event.detail.successful && event.detail.requestConfig?.verb !== 'get') save(false); });

  if ('serviceWorker' in navigator) {
    navigator.serviceWorker.register('/sw.js', { updateViaCache: 'none' }).catch(() => { /* no offline, nothing else changes */ });
    navigator.serviceWorker.addEventListener('controllerchange', () => save(false));
    // A page that opened just as the first worker took over isn't its own, and hears nothing of it: it asks all the same.
    navigator.serviceWorker.ready.then(r => { active = r.active; if (!navigator.serviceWorker.controller) save(false); });
    navigator.serviceWorker.addEventListener('message', event => {
      if (event.data?.version) foyer.newest(event.data.version);
      // Something was lost on the way: once more in a while, not in five minutes.
      if (event.data?.unsaved) setTimeout(() => save(false), AGAIN);
    });
  }

  // ---- Install ----

  const installed = matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;
  if (installed) navigator.storage?.persist?.();
  // An iPhone never offers it, so the menu says how. An iPad calls itself a Mac, but a Mac has no touch.
  const iPhone = /iPhone|iPad|iPod/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1);
  let prompt = null;
  const offer = () => {
    const button = document.getElementById('install'), steps = document.getElementById('install-iphone');
    if (button) button.hidden = !prompt;
    if (steps) steps.hidden = !iPhone || installed;
    // Setup's page says the same at more length. Without this it has the steps for both kinds of phone.
    const show = (what, on) => document.querySelectorAll(`[data-app=${what}]`).forEach(e => { e.hidden = !on; });
    show('in', installed);
    show('offered', !installed && !!prompt);
    show('iphone', !installed && iPhone);
    show('other', !installed && !iPhone && !prompt);
  };
  window.addEventListener('beforeinstallprompt', event => { event.preventDefault(); prompt = event; offer(); });
  document.addEventListener('click', event => {
    if (!prompt || !event.target.closest?.('#install, [data-app=offered]')) return;
    prompt.prompt();
    prompt = null;
    offer();
  });

  const foyer = window.foyer = {
    waits,
    user, saved, queue, live, signedIn, couldnt, field, save, wentOffline,
    offline: () => offline,
    waiting: () => list(OUTBOX),
    // One that was refused and stayed, once it has been put right and saved.
    forget: id => { setList(OUTBOX, list(OUTBOX).filter(change => change.id !== id)); bar(); },
    canWait: more => { kinds.push(...more); },
    takes: taker => { takers.push(taker); },
    sends: sender => { senders.push(sender); },
    onPage: ready => { pages.push(ready); },
    refresh: bar,
    // Called by js/foyer.js once a page is up, loaded or swapped in.
    arrived() { kept.clear(); bar(); tell(); showChanges(); offer(); for (const ready of pages) ready(); save(true); },
    // Shown because there was too much at once, asking again straight away would only be more: the next look does.
    start() { if (!busy) reconnect(); },
    updated() { sessionStorage.removeItem(SAVED_AT); }, // the new build's pages are saved once things are quiet
  };
})();
