// What the shell does once a page is up. Everything here is an improvement: without it, links load pages and menus still open.
// js/offline.js, before it, made window.foyer.
(() => {
  'use strict';
  const foyer = window.foyer;
  const app = () => document.getElementById('app');
  const last = id => 'foyer.last.' + id;
  const within = (path, id) => path === '/' + id || path.startsWith('/' + id + '/');
  document.documentElement.classList.add('js');

  // A line at the bottom of the screen, over an open sheet too.
  const say = foyer.say = words => {
    const p = document.getElementById('said');
    p.textContent = words;
    if (p.matches(':popover-open')) p.hidePopover();
    p.showPopover();
    clearTimeout(say.t);
    say.t = setTimeout(quiet, 8000);
  };
  document.addEventListener('click', event => { if (event.target.id === 'said') quiet(); });
  // What's to be given to another service, copied as it stands.
  document.addEventListener('click', async event => {
    const text = event.target.closest?.('[data-copy]')?.parentElement.querySelector('code');
    if (!text) return;
    try {
      await navigator.clipboard.writeText(text.textContent);
      say('Copied.');
    } catch {
      getSelection().selectAllChildren(text);
    }
  });
  const quiet = () => { const p = document.getElementById('said'); if (p?.matches(':popover-open')) p.hidePopover(); };

  // Each area remembers its last page on this device, so switching away and back loses nothing. A page that would be out of date by then says
  // in data-remember which address to remember instead. Only one of Foyer's own in the same area is; for any other it's the page's own.
  const asked = area => {
    try {
      const url = new URL(document.querySelector('#main [data-remember]').dataset.remember, location.href);
      return url.origin === location.origin && within(url.pathname, area) ? url.pathname + url.search : null;
    } catch { return null; }
  };
  const remember = () => {
    const { area, at, failed } = app().dataset;
    try {
      if (area !== 'home') {
        if (failed !== undefined) localStorage.removeItem(last(area));
        else if (within(at.split('?')[0], area)) localStorage.setItem(last(area), asked(area) ?? at);
      }
      for (const a of document.querySelectorAll('#switcher [data-to]')) {
        const page = localStorage.getItem(last(a.dataset.to));
        if (a.dataset.to !== 'home' && page && within(page.split('?')[0], a.dataset.to)) a.setAttribute('href', page);
      }
    } catch { /* storage may be refused: the switcher goes to each area's first tab */ }
  };

  // Tells Foyer when this device is in a new time zone, once a page load. A browser that hides where it is says UTC: that's no answer.
  let told = false;
  const whereabouts = async () => {
    const zone = Intl.DateTimeFormat().resolvedOptions().timeZone, was = app().dataset.zone;
    const token = document.querySelector('#me input[name=__RequestVerificationToken]')?.value;
    if (told || was === undefined || !zone || !zone.includes('/') || zone.startsWith('Etc/') || zone === was || !token) return;
    told = true;
    try {
      const { response, text } = await foyer.live('/time-zone/device', { method: 'POST', body: new URLSearchParams({ __RequestVerificationToken: token, zone }) });
      if (response.ok && text) say(text);
    } catch { told = false; }
  };

  // Puts away what this phone still shows of things that are off the list: opened or cleared on another screen, withdrawn, or past their time. What it shows is asked first,
  // so one that arrives meanwhile is left. Some iPhones ignore it (WebKit bug 258922), and nothing relies on it.
  const putAway = async () => {
    try {
      const showing = (await (await navigator.serviceWorker?.getRegistration())?.getNotifications?.() ?? []).filter(n => n.data?.key);
      if (!showing.length || foyer.offline()) return;
      const { response, text } = await foyer.live('/attention/listed');
      if (!response.ok) return;
      const listed = new Set(JSON.parse(text));
      for (const n of showing) if (!listed.has(n.data.key)) n.close();
    } catch { /* next time */ }
  };

  let shell = app()?.dataset.shell;
  const arrived = () => {
    // Said once: loading the page again doesn't say it again.
    const here = new URL(location.href);
    if (here.searchParams.has('unsaved')) { here.searchParams.delete('unsaved'); history.replaceState(history.state, '', here); }
    if (app()) {
      // The parts this person can open have changed, or their files have: this page has the wrong ones for it.
      if (app().dataset.shell !== shell) { location.reload(); return; }
      remember();
      whereabouts();
      putAway();
    }
    foyer.arrived();
    aheadSoon();
  };

  // ---- Pages swapped in, and fetched ahead ----
  // Every link in the shell swaps the page in place rather than loading it (on an iPhone a new page waits 150-400 ms before
  // Safari starts reading it). Once a page has been left alone for a moment its tabs and any [data-ahead] links are fetched, and
  // a tap within FRESH shows one at once; any other link is fetched from the moment a finger lands. Any change made here throws
  // them away, so a page from before it is never shown. Forms are htmx's (hx-boost on the body).

  // Where a link goes. One drawn in a picture has an object for its href, and for its target.
  const to = a => new URL(a.getAttribute('href'), location.href).href;
  const NOT_PAGES = /^\/(signout|signin|v1|mcp|health|_foyer)(\/|-|$)|^\/[a-z]+\/(v1|hubs|_assets|_parts|offline)(\/|$)|\.[a-z0-9]+$/i;
  const FRESH = foyer.waits.fresh ?? 30000, AHEAD_AFTER = foyer.waits.ahead ?? 2000, whole = [];
  let ahead = {}, aheadTimer = null, taps = 0;
  foyer.loadsWhole = pattern => { whole.push(pattern); }; // a part's pages that aren't in the shell
  foyer.forgetAhead = () => { ahead = {}; };
  foyer.stay = () => { taps++; unlight(); }; // a part has opened something over this page, or gone to another: a tapped one that's still coming isn't shown

  const swappable = event => {
    const a = event.target.closest?.('a[href]');
    if (!a?.closest('#app') || a.getAttribute('target') || a.hasAttribute('download') || a.hasAttribute('data-panel') || a.hasAttribute('data-day') || a.hasAttribute('hx-get')) return null;
    const url = new URL(to(a));
    if (url.origin !== location.origin || NOT_PAGES.test(url.pathname) || whole.some(w => w.test(url.pathname))) return null;
    return url.hash && url.pathname === location.pathname && url.search === location.search ? null : a;
  };
  const get = href => {
    const entry = { at: Date.now() };
    entry.page = fetch(href, { credentials: 'same-origin', headers: { 'HX-Request': 'true', 'HX-Boosted': 'true', 'X-Foyer-Live': '1' } }).then(async r => {
      const build = r.headers.get('X-Foyer'), html = build && !r.headers.has('HX-Redirect') ? await r.text() : '';
      if (!html.includes('id="app"')) throw new Error('not a page of ours');
      return { html, build, href: r.redirected ? r.url : href, ok: r.ok };
    });
    // One that a part was too slow for isn't kept: the next may have all of it.
    entry.page.then(got => { if ((!got.ok || got.html.includes('class="gone"')) && ahead[href] === entry) delete ahead[href]; }, () => { if (ahead[href] === entry) delete ahead[href]; });
    return ahead[href] = entry;
  };
  const fresh = href => ahead[href] && Date.now() - ahead[href].at < FRESH ? ahead[href] : null;
  const canSwap = () => !foyer.offline() && window.htmx;
  function aheadSoon() {
    clearTimeout(aheadTimer);
    aheadTimer = setTimeout(() => {
      if (!canSwap() || document.hidden) return;
      for (const a of document.querySelectorAll('nav.tabs a:not([data-panel]), [data-ahead] a[href]')) if (a.offsetParent && a.href !== location.href && !fresh(a.href)) get(a.href);
    }, AHEAD_AFTER);
  }

  // The tapped tab is the lit one straight away, and the old one again if this page is come back to.
  let lit = null;
  const light = tab => {
    const old = [...tab.closest('nav').querySelectorAll('[aria-current=page]')];
    if (old.includes(tab)) return;
    lit = { tab, old };
    for (const a of old) a.removeAttribute('aria-current');
    tab.setAttribute('aria-current', 'page');
  };
  const unlight = () => {
    if (!lit) return;
    lit.tab.removeAttribute('aria-current');
    for (const a of lit.old) a.setAttribute('aria-current', 'page');
    lit = null;
  };
  window.addEventListener('pageshow', event => { if (event.persisted) unlight(); });

  document.addEventListener('pointerdown', event => {
    const a = swappable(event);
    if (a && canSwap() && !a.hasAttribute('data-lumen') && !(event.button > 0) && !fresh(to(a))) get(to(a)); // Lumen's opens over the page (js/lumen.js)
  }, { passive: true });
  document.addEventListener('click', event => {
    if (event.defaultPrevented || event.button > 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    const a = swappable(event);
    if (!a) return;
    if (a.matches('nav.tabs a')) light(a);
    // Offline the worker answers, which only an ordinary load asks. htmx would take the link otherwise.
    event.stopPropagation();
    for (const menu of document.querySelectorAll('details.menu[open]')) menu.open = false;
    if (!canSwap()) return;
    event.preventDefault();
    const href = to(a), mine = ++taps;
    (fresh(href) ?? get(href)).page.then(got => {
      if (mine !== taps) return; // another was tapped meanwhile
      delete ahead[href];
      // A choice this device keeps (the calendar's view), now that it's made: fetching a page ahead isn't choosing it. The tabs fetched ahead are from before it.
      if (a.dataset.keeps) {
        document.cookie = a.dataset.keeps + '; path=/; max-age=31536000; samesite=lax; secure';
        foyer.forgetAhead();
      }
      const swap = () => {
        htmx.swap('#app', got.html, { swapStyle: 'outerHTML' }, { select: '#app' });
        // The page a visit began on has no state, and htmx brings back only a page with its own: Back would change the address and nothing else.
        if (!history.state?.htmx) history.replaceState({ htmx: true }, '');
        history.pushState({ htmx: true }, '', got.href);
        arrived();
        document.dispatchEvent(new CustomEvent('foyer:page'));
        // To what the address points at, as a page that's loaded does.
        const at = new URL(got.href, location.href).hash, there = (at && document.getElementById(decodeURIComponent(at.slice(1)))) || document.querySelector('#main [data-land]');
        unfold(there);
        if (there && !there.matches('a, button, input, select, textarea, [tabindex]')) there.tabIndex = -1;
        (there || document.getElementById('main'))?.focus({ preventScroll: true });
        if (there) there.scrollIntoView({ block: 'center' });
      };
      if (document.startViewTransition) document.startViewTransition(swap); else swap();
      foyer.newest(got.build);
    }, () => { if (mine === taps) location.assign(href); });
  }, true);
  document.addEventListener('submit', event => { if (event.target instanceof HTMLFormElement && event.target.method === 'post') foyer.forgetAhead(); });
  document.addEventListener('htmx:afterRequest', event => {
    // What the page asks for by itself says nothing about the change that failed.
    if (event.detail.requestConfig?.verb === 'get') return;
    foyer.forgetAhead();
    if (event.detail.successful) quiet();
  });

  // What somebody is brought to isn't left inside something closed.
  function unfold(e) { for (let d = e?.closest('details:not([open])'); d; d = d.parentElement?.closest('details:not([open])')) d.open = true; }

  // Settings was one page, and a setting's address its row there. Only a browser knows what comes after a #.
  const moved = () => {
    const at = location.pathname === '/settings' && !location.search ? decodeURIComponent(location.hash.slice(1)) : '';
    if (at && !document.getElementById(at)) location.replace('/settings/at/' + encodeURIComponent(at));
  };
  moved();
  addEventListener('hashchange', moved);

  // Where they were in a page that comes back to itself: a list of settings, each saved on its own.
  let stay = null;
  document.addEventListener('submit', e => { if (e.target.closest?.('form.part')) stay = e.submitter?.dataset.stay || e.submitter?.id || stay; });

  // A form that comes back refused: the first thing wrong. What's about a field, or a part of the form (data-about), comes before a line
  // about the whole form, which stands above them all. Never a tick or a button, which a second press of Save with Space would press; nor
  // an alarm going off, which has a name, or a warning that's there whatever was sent (data-standing).
  const MARKED = '#main [aria-invalid]:not([aria-invalid=false],[type=checkbox],[type=radio],button)';
  const NAMED = MARKED + ', #main :is(.wrong:not([role=alert]), .field__error, [data-about]):not([data-standing])';
  const shown = el => el.checkVisibility?.() ?? el.getClientRects().length > 0; // Safari has it from 17.4
  const seen = el => el.closest('details:not([open])') || shown(el);
  const worded = el => el.textContent.trim() !== '';
  const firstOf = all => [...document.querySelectorAll(all)].find(el => (el.matches('[aria-invalid]') || worded(el)) && seen(el));
  const byItself = () => [...document.querySelectorAll('#main [autofocus]')].find(shown);
  // Space opens these.
  const PICKERS = 'select, input:is([type=time],[type=date],[type=datetime-local],[type=month],[type=week],[type=color],[type=file])';
  const firstWrong = (all = NAMED) => {
    const wrong = firstOf(all) || (all === NAMED && firstOf('#main [role=alert]:not([aria-labelledby],[data-standing])')) || null;
    if (!wrong) return null;
    if (wrong.matches(PICKERS)) {
      const its = (wrong.getAttribute('aria-describedby') ?? '').split(/\s+/).map(id => id && document.getElementById(id)), around = wrong.closest('.field, fieldset');
      return [...its, ...(around?.querySelectorAll('.wrong, .field__error') ?? [])].find(el => el?.matches('.wrong, .field__error') && worded(el)) || around || wrong;
    }
    // Some fields only name their message.
    const box = wrong.id && document.querySelector(`#main :is(input:not([type=checkbox],[type=radio]), textarea)[aria-describedby~="${CSS.escape(wrong.id)}"]`);
    return box && !box.matches(PICKERS) && seen(box) ? box : wrong;
  };
  // Where the answer to a form is another page, its address says whether it was refused.
  const says = (url, what) => [...new URL(url, location.href).searchParams.keys()].some(k => what.test(k));
  const NO = /error$|^(problem|wrong|refused|kept|gone|changed|said|unsaid|unfinished)$/i, YES = /^(saved|done|added)$/i;
  const isRefused = ({ requestConfig, xhr }) => {
    if (!requestConfig || requestConfig.verb === 'get') return false;
    if (!xhr?.responseURL) return true;
    if (says(xhr.responseURL, NO)) return true;
    const path = url => new URL(url, location.href).pathname;
    // A form without an action goes to the address it's on, which can still have the last one's "saved".
    return path(xhr.responseURL) === path(requestConfig.path) && (!says(xhr.responseURL, YES) || says(requestConfig.path, YES));
  };
  const land = el => {
    unfold(el);
    if (el.tabIndex < 0) el.tabIndex = -1;
    el.focus({ preventScroll: true });
    // After htmx has gone to the top, which it does for a new page.
    requestAnimationFrame(() => el.scrollIntoView({ block: 'center' }));
  };
  // Where the browser opened the answer itself, and nothing else has the focus. Only the server knows that it's one (data-posted), where the
  // address doesn't say so. Why it was refused comes before the row it was about. Cook mode and the offline pages have no #app.
  if ((!location.hash || /-wrong$/.test(location.hash)) && !byItself() && (document.activeElement ?? document.body) === document.body) {
    const no = says(location.href, NO) || app()?.dataset.posted !== undefined, wrong = no || !document.querySelector('#main [data-land]') ? firstWrong(no ? NAMED : MARKED) : null;
    if (wrong) land(wrong);
  }

  // The same for a form's answer, which htmx swaps in.
  const isPage = e => e.detail.target?.id === 'app' || e.detail.elt?.id === 'app';
  document.addEventListener('htmx:afterSwap', e => { if (e.detail.boosted && isPage(e)) arrived(); });
  document.addEventListener('htmx:afterSettle', e => {
    if (!e.detail.boosted || !isPage(e)) return;
    // Taken first: what hears of the page may send the next form at once (saveEarly), and where that comes back to is for its own answer.
    const were = stay;
    stay = null;
    document.dispatchEvent(new CustomEvent('foyer:page'));
    // Or where the page says to look: htmx is never told what came after an address's #.
    // What's wrong comes before where they were, the button they pressed: that could be a long way from it. Some pages say it without their address doing so.
    const back = (were && ((isRefused(e.detail) && firstWrong()) || document.querySelector('#main .note.wrong[role=alert]') || document.getElementById(were))) || document.querySelector('#main [data-land]')
      || (isRefused(e.detail) && (byItself() || firstWrong()));
    if (back) land(back); else document.getElementById('main')?.focus({ preventScroll: true });
  });

  // ---- What fails ----

  // A page's error is a page. A piece's isn't put inside the piece, and nor is an answer that isn't Foyer's own (a proxy
  // refusing us, a Wi-Fi sign-in page).
  document.addEventListener('htmx:beforeSwap', e => {
    const { xhr, boosted } = e.detail;
    if (xhr.getResponseHeader('X-Foyer') && xhr.status !== 429 && (boosted || xhr.status < 400)) return;
    e.detail.shouldSwap = false;
    e.detail.isError = true;
  });
  // js/offline.js has already kept what can wait.
  for (const lost of ['htmx:responseError', 'htmx:sendError', 'htmx:timeout']) {
    document.addEventListener(lost, e => {
      const { elt, requestConfig, xhr } = e.detail, asked = requestConfig?.verb === 'get';
      if (xhr?.status === 429 && (!asked || e.detail.boosted)) {
        // Foyer says which it turned away: what was sent, or the page after it.
        return say(asked ? 'Too much at once. Wait a moment, then try again.' : xhr.getResponseHeader('X-Foyer-Refused') === 'GET'
          ? 'Saved, but there was too much at once to show it. Wait a moment, then load the page again.' : "That didn't save: too much at once. Wait a moment, then try again.");
      }
      if (xhr?.getResponseHeader('X-Foyer-Refused') === 'LOOKING') return say("That wasn't saved. This home can only be looked at for now.");
      // Not for the numbers on the tabs, a live page asking again, or a link whose own address is followed instead.
      if (asked && (!elt.closest?.('#main') || elt.matches('[data-live], a[data-panel]'))) return;
      say(asked ? "Can't reach Foyer. Check your connection, then try again." : "That didn't save. Check your connection, then try again.");
    });
  }

  // ---- A new build ----

  // Forced: it reloads at once, or the moment whatever is half typed, the open sheet or a live page is finished with. Until
  // then a bar offers it.
  const build = document.querySelector('meta[name=foyer-build]')?.content;
  let wanted = null, looked = Date.now();
  // Forms with something tapped or set and not sent, a time say. An iPhone gives a radio or a tick box no focus, so nothing else shows it. A tick that sends
  // itself is sent at once. On the window: ahead of js/offline.js, which stops a form's submit when it keeps it.
  const chosen = new Set(), sent = form => { if (form) chosen.delete(form); };
  addEventListener('change', e => { if (e.target.form && e.target.matches('main :is(input, select, textarea)')) chosen.add(e.target.form); }, true);
  addEventListener('submit', e => sent(e.target), true);
  addEventListener('reset', e => sent(e.target), true);
  document.addEventListener('htmx:beforeRequest', e => sent(e.detail.elt.form ?? e.detail.elt.closest?.('form')));
  foyer.busy = () => document.querySelector('dialog[open], [data-live]') !== null
    || document.activeElement?.matches('input:not([type=hidden]), textarea, select')
    || [...chosen].some(form => form.isConnected)
    || [...document.querySelectorAll('main input[type=text], main input[type=number], main textarea')].some(el => el.value !== el.defaultValue);
  // Told which is running now. Reloads once for each, whatever happens: never a loop.
  foyer.newest = now => {
    if (!build || !now || now === build || sessionStorage.getItem('foyer.reloaded') === now) return;
    wanted = now;
    navigator.serviceWorker?.getRegistration().then(r => r?.update()).catch(() => { });
    update(false);
  };
  const update = now => {
    if (wanted === null || foyer.offline()) return;
    if (!now && foyer.busy()) { const el = document.getElementById('update-bar'); if (el) el.hidden = false; return; }
    sessionStorage.setItem('foyer.reloaded', wanted);
    foyer.updated();
    wanted = null;
    location.reload();
  };
  const look = async () => {
    if (foyer.offline() || document.hidden || !build) return;
    looked = Date.now();
    try { foyer.newest((await foyer.live('/health/live')).response.headers.get('X-Foyer')); } catch { /* js/offline.js deals with being offline */ }
  };
  setInterval(() => update(false), 2000);
  setInterval(() => { if (Date.now() - looked > (foyer.waits.look ?? 300000)) look(); }, 30000);
  document.addEventListener('visibilitychange', () => { if (!document.hidden) look(); });
  document.addEventListener('click', e => { if (e.target.closest?.('#update-now')) update(true); });

  // ---- Opened from outside: a link the window that's open is given (launch_handler in the manifest), or a notification (js/sw.js) ----

  // Goes there, unless something here is half done or live, as cook mode is: then it's asked, and nothing goes by itself however long that takes.
  let going = null;
  const goBar = Object.assign(document.createElement('div'), { id: 'go-bar', className: 'said asks', popover: 'manual' });
  goBar.setAttribute('role', 'alert');
  goBar.append('You opened another page, and this one isn’t finished. ', ...[['Open it', true], ['Stay here', false]].map(([words, go]) => {
    const button = Object.assign(document.createElement('button'), { type: 'button', className: 'words', textContent: words });
    button.addEventListener('click', () => {
      const to = going;
      going = null;
      goBar.hidePopover();
      if (go && to) location.assign(to);
    });
    return button;
  }));
  const askToGo = () => {
    // What's outside an open sheet can't be pressed.
    (document.querySelector('dialog[open]') ?? document.body).append(goBar);
    if (!goBar.matches(':popover-open')) goBar.showPopover();
  };
  foyer.open = address => {
    let url;
    try { url = new URL(address, location.href); } catch { return 'no'; }
    if (url.origin !== location.origin) return 'no';
    if (url.href === location.href) return 'here';
    going = url.href;
    if (foyer.busy()) { askToGo(); return 'asked'; }
    going = null;
    location.assign(url.href);
    return 'going';
  };
  // The sheet it was put in has gone, or closed over it.
  setInterval(() => { if (going && !goBar.matches(':popover-open')) askToGo(); }, 1000);
  navigator.serviceWorker?.addEventListener('message', e => { if (typeof e.data?.open === 'string') e.ports[0]?.postMessage(foyer.open(e.data.open)); });
  if ('launchQueue' in window) {
    // What's waiting as the page loads is how it came to be loaded.
    let loaded = false;
    setTimeout(() => { loaded = true; }, 0);
    window.launchQueue.setConsumer(launch => {
      // Foyer's own icon brings back what was open, as it was.
      if (loaded && launch.targetURL && new URL(launch.targetURL).href !== location.origin + '/') foyer.open(launch.targetURL);
    });
  }

  // ---- Small things ----

  // A page's address can change under it (a day chosen in the calendar), and a menu's link to send it goes with it.
  document.addEventListener('toggle', e => {
    const link = e.target.id === 'me' && e.target.open && document.getElementById('send-this');
    if (link) link.setAttribute('href', '/send?page=' + encodeURIComponent(location.pathname + location.search));
  }, true);

  // Menus close as menus do.
  const close = except => { for (const m of document.querySelectorAll('details.menu[open]')) if (m !== except) m.open = false; };
  document.addEventListener('click', e => close(e.target.closest?.('details.menu')));
  document.addEventListener('keydown', e => {
    const open = e.key === 'Escape' && document.querySelector('details.menu[open]');
    if (open) { open.open = false; open.querySelector('summary').focus(); }
  });

  // A switch in Settings saves as it's changed.
  document.addEventListener('change', e => { if (e.target.closest?.('form.now')) { stay = e.target.id; e.target.form.requestSubmit(); } });
  // One that was pressed before this was here to hear it is saved now, and the next once its answer is there: each answer draws them all again.
  // Nothing else can have changed them: their forms say autocomplete="off", so no browser puts back what was there before.
  const asDrawn = el => el.matches('select') ? el.selectedIndex === Math.max(0, [...el.options].findIndex(o => o.defaultSelected)) : el.checked === el.defaultChecked;
  const early = [...document.querySelectorAll('form.now')].map(f => [...f.querySelectorAll('select, [type=checkbox]')].filter(el => !asDrawn(el)).map(el => ({ id: el.id, checked: el.checked, value: el.value }))).filter(all => all.length);
  const saveEarly = () => {
    if (document.querySelector('#main .wrong[role=alert], form.now [aria-invalid=true]')) early.length = 0; // refused: that's what's to be read
    const all = early.shift(), its = all?.map(one => document.getElementById(one.id));
    if (!its?.every(Boolean)) { early.length = 0; return; }
    its.forEach((el, i) => { if (el.matches('select')) el.value = all[i].value; else el.checked = all[i].checked; });
    stay = its[0].id;
    its[0].form.requestSubmit();
  };
  if (early.length) {
    document.addEventListener('DOMContentLoaded', saveEarly); // by then htmx sends it
    document.addEventListener('foyer:page', () => { if (early.length) saveEarly(); });
  }

  // ---- The calendar ----

  // Another day chosen: a month fetches only that day's piece, and a week has all seven already.
  const choose = a => {
    const cal = document.getElementById('cal'), day = a.dataset.day, address = new URL(a.href);
    for (const el of cal.querySelectorAll('[data-day]')) {
      if (!el.matches('a') || el.closest('.strip')) el.classList.toggle('chosen', el.dataset.day === day);
      if (el.matches('.pick, .num')) if (el.dataset.day === day) el.setAttribute('aria-current', 'true'); else el.removeAttribute('aria-current');
    }
    cal.querySelector('#day-name').textContent = cal.querySelector('#day-on, .its-on.chosen').dataset.name;
    history.replaceState(history.state, '', address.pathname + address.search);
    for (const to of cal.querySelectorAll('.views a, #hours')) {
      const url = new URL(to.href);
      url.searchParams.set('day', day);
      to.setAttribute('href', url.pathname + url.search);
      if (to.hasAttribute('hx-get')) to.setAttribute('hx-get', url.pathname + url.search);
    }
  };
  document.addEventListener('click', e => {
    const a = e.target.closest?.('#cal a[data-day]:not([hx-get])');
    if (!a || e.button > 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
    // Before htmx, which would take the link as it does any other (hx-boost).
    e.preventDefault();
    e.stopPropagation();
    close();
    choose(a);
  }, true);
  document.addEventListener('htmx:afterRequest', e => { if (e.detail.successful && e.detail.elt.matches('#cal a[data-day]')) choose(e.detail.elt); });

  // On a page that stays open, the line for now moves (a page as tall as its hours are minutes: a pixel is one), and past midnight it's read again, so today is today.
  let turning = false;
  const passing = async () => {
    const cal = document.getElementById('cal');
    if (!cal || document.hidden) return;
    for (const line of cal.querySelectorAll('.now')) {
      const top = Number(line.dataset.now) + Math.max(0, Math.floor((Date.now() - Number(line.dataset.at)) / 60000));
      line.style.top = top + 'px';
      line.hidden = top > line.parentElement.clientHeight;
    }
    if (turning || !cal.dataset.until || Date.now() < Number(cal.dataset.until) || foyer.offline() || cal.querySelector(':popover-open')) return;
    turning = true;
    try {
      const at = location.href, { response, text } = await foyer.live(at);
      if (response.ok && text.includes('id="cal"') && cal.isConnected && location.href === at && !cal.querySelector(':popover-open')) htmx.swap('#cal', text, { swapStyle: 'outerHTML' }, { select: '#cal' });
    } catch { /* the next time round */ }
    turning = false;
  };
  setInterval(passing, 30000);
  document.addEventListener('visibilitychange', passing);

  // ---- The way back ----

  // A page's own link back (data-back, or class back) scrolls away with its top. Scrolling up a little brings it down again, wherever on the page that is.
  // Clamped, as an iPhone's bounce at either end would otherwise read as turning round.
  const wayBack = { bar: null, turn: 0, was: 0 };
  const hideBar = () => { if (wayBack.bar) wayBack.bar.hidden = true; };
  document.addEventListener('foyer:page', () => { wayBack.bar?.remove(); wayBack.bar = null; wayBack.turn = wayBack.was = 0; });
  document.addEventListener('scroll', e => {
    const main = e.target, w = wayBack;
    if (main.id !== 'main' || !app()) return;
    const at = Math.max(0, Math.min(main.scrollTop, main.scrollHeight - main.clientHeight)), down = at > w.was;
    if (at === w.was) return;
    // Where they turned round: the furthest down since last going up, or the furthest up since last going down.
    if (down !== w.down) w.turn = w.was;
    w.down = down; w.was = at;
    const link = [...main.querySelectorAll('[data-back], a.back')].find(a => a.getClientRects().length);
    if (!link || link.getBoundingClientRect().bottom > main.getBoundingClientRect().top) return hideBar();
    if (Math.abs(at - w.turn) < 24) return;
    if (down) return hideBar();
    if (!w.bar?.isConnected) {
      w.bar = document.createElement('nav');
      w.bar.className = 'way-back';
      w.bar.setAttribute('aria-label', 'Back');
      const again = document.createElement('a'), title = document.createElement('span');
      again.href = link.href;
      again.setAttribute('aria-label', link.getAttribute('aria-label') || link.textContent.trim());
      again.innerHTML = '<svg class="i" aria-hidden="true"><path d="M15 6l-6 6 6 6"></path></svg>';
      title.textContent = main.querySelector('h1')?.innerText.trim() || link.textContent.trim();
      again.append(title);
      w.bar.append(again);
      main.after(w.bar);
      htmx.process(w.bar);
    }
    w.bar.hidden = false;
  }, { capture: true, passive: true });

  // After the parts' scripts, which have things to add. A deferred script runs with the page already 'interactive'.
  const start = () => { arrived(); foyer.start(); };
  if (document.readyState === 'complete') start(); else document.addEventListener('DOMContentLoaded', start);
})();
