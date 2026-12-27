// What Prospera's pages need besides the shell's foyer.js, which has the links: filters, going back to a page as it was left, a link
// pressed while something is being saved, and the figures that come after a page. It is loaded with every page of Foyer's, and does nothing
// but on one of Prospera's (main.prospera). Without it they are ordinary links and forms.
// - Each page the shell puts in place is told by its foyer:page. Those this puts in place are told by prospera:shown, and the shell by told().
// - Anything but a good page from this same version of Foyer loads the ordinary way. So a session that has ended
//   signs in again, an error shows its page, and a new version brings its own styles and scripts.
// - Pages are held in memory only, never in the browser's storage, and any change made here throws them away.
// - A link to a panel ([data-panel]) is js/panel.js's, which opens it over the page with window.prosperaPages. The address is then the
//   panel's, so the page shown is known by "shown" here and never by the address.
// - A form with data-changes-nothing posts without any of that: it only asks.
// - X-Prospera-Page tells the server that this asks for a page (FormPage.IsFetchedPage). "whole" is one with every figure in it.
//   Otherwise figures that take a moment have grey shapes in their place (Later), and are fetched here.
// - An entry of the browser's history has { htmx: true }, as the shell's do: going back to it from another part, htmx loads it.
(function () {
  'use strict';

  if (!window.htmx || !window.fetch) return;

  var FRESH = 30000, SLOW = 500, STUCK = 3000, LATE = 30000;
  var OURS = /^\/prospera(\/(?!(whole$|export\/|v1\/|_))|$)/i, FILE = /\.[a-z0-9]+$/i;
  var kept = {}, asked = 0, slow = null, scrolled = null, going = '', leaving = false, held = false;
  var shown = location.pathname + location.search;
  // The part of the shell that scrolls.
  function main() { return document.getElementById('main'); }
  function isHere() { return document.querySelector('main.prospera') !== null; }
  function top() { return main() ? main().scrollTop : 0; }
  function scrollTo(to) { if (main()) main().scrollTo({ top: to, behavior: 'instant' }); }
  function pathOf(href) { var url = new URL(href, location.href); return url.pathname + url.search; }
  if (window.foyer) window.foyer.loadsWhole(/^\/prospera\/(export\/|whole$)/); // files, and the way in for a browser that lost its scripts

  // What js/panel.js keeps with an address stays.
  function record(state) { history.replaceState(Object.assign({}, history.state, { htmx: true }, state), ''); }

  // The server may leave slow figures for later only for a browser that runs this (Later.CookieName).
  document.cookie = 'prospera.script=1; path=/prospera; max-age=31536000; samesite=lax' + (location.protocol === 'https:' ? '; secure' : '');

  function isPage(url) { return url.origin === location.origin && OURS.test(url.pathname) && !FILE.test(url.pathname); }

  // A link that opens a page: one of Prospera's, or one in the shell around it.
  function linkOf(event) {
    var a = event.target instanceof Element && isHere() ? event.target.closest('#app a[href]') : null;
    if (!a || a.target || a.hasAttribute('download') || a.hasAttribute('hx-get') || a.getAttribute('hx-boost') === 'false') return null;
    var url = new URL(a.href);
    // The browser moves within a page by itself.
    return url.origin !== location.origin || (url.hash && url.pathname + url.search === shown) ? null : a;
  }
  // The shell leaves every link to a panel alone, but on a panel's own page there is nothing to open one over. And it shows a page from its
  // start: one with a place in it is asked for whole, so that the place is there.
  function isOwn(link) {
    var url = new URL(link.href);
    return isPage(url) && (link.hasAttribute('data-panel') ? document.querySelector('#app #panel') !== null : url.hash !== '');
  }
  function isPlain(event) { return !event.defaultPrevented && !(event.button > 0) && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey; }

  // ---- Fetching ----
  function keyOf(href) { return href.split('#')[0]; }
  function fresh(href) {
    var page = kept[keyOf(href)];
    return page && Date.now() - page.at < FRESH ? page : null;
  }
  // As htmx asks for a whole page: signed out, that is answered 401 and not with a sign-in on another site, which can't be followed here.
  function asking(how) { return { 'X-Prospera-Page': how, 'HX-Request': 'true', 'HX-Boosted': 'true', 'X-Foyer-Live': '1' }; }

  // Whole when nobody waits for it, and when it is to open at a place in it, which has to be there.
  function ask(href, whole) {
    var key = keyOf(href), page = { at: Date.now() };
    page.html = fetch(key, { credentials: 'same-origin', cache: 'no-store', headers: asking(whole || href !== key ? 'whole' : '1') }).then(function (r) {
      if (!r.ok || r.redirected || !/^text\/html/.test(r.headers.get('Content-Type') || '')) throw new Error('not a page');
      return r.text();
    }).then(function (html) { page.done = true; return html; });
    page.html.catch(function () { if (kept[key] === page) delete kept[key]; });
    kept[key] = page;
    return page;
  }
  function forget() { kept = {}; }

  // ---- Showing ----
  function isOurs(html) {
    return html.indexOf('id="app"') > 0 && Array.prototype.every.call(document.querySelectorAll('head link[rel=stylesheet], head script[src]'), function (file) {
      return html.indexOf('"' + (file.getAttribute('href') || file.getAttribute('src')) + '"') > 0;
    });
  }
  // The pressed tab or choice is the current one straight away, and the old one again if the page stays after all.
  var lit = null;
  function light(link) {
    var group = link.closest('nav.tabs, .subtabs, .segmented, .switch');
    if (!group) return;
    unlight();
    var old = group.querySelector('a[aria-current]'), says = group.matches('nav') ? 'page' : 'true';
    if (old === link) return; // it is, or the shell has lit it and puts it back
    lit = { link: link, old: old, says: says };
    if (old) old.removeAttribute('aria-current');
    link.setAttribute('aria-current', says);
  }
  // Another part's script may write its own words before the title, as Mise's timers do, over the one it found when the shell last put a page
  // in place. So it is told whenever that changes here, and the title without those words is kept.
  var title = document.title;
  function titled() { document.dispatchEvent(new CustomEvent('foyer:page', { detail: { by: 'prospera' } })); }
  function isMine(event) { return !!event.detail && event.detail.by === 'prospera'; }
  window.addEventListener('foyer:page', function (event) { if (!isMine(event)) title = document.title; }, true); // before anyone else
  // A page is in place: for the shell and the other parts, as when the shell does it.
  function told() {
    title = document.title;
    titled();
    document.dispatchEvent(new CustomEvent('htmx:afterSwap', { detail: { boosted: true, target: document.getElementById('app') } }));
  }
  function unlight() {
    if (!lit) return;
    lit.link.removeAttribute('aria-current');
    if (lit.old) lit.old.setAttribute('aria-current', lit.says);
    lit = null;
  }
  function busy(on) {
    clearTimeout(slow);
    document.documentElement.classList.toggle('is-loading', on);
  }
  // The old page fades once the next one is slow to come.
  function wait() {
    clearTimeout(slow);
    slow = setTimeout(function () { busy(true); }, SLOW);
  }
  function focusOn(el) {
    if (el.tabIndex < 0 && !el.hasAttribute('tabindex')) el.setAttribute('tabindex', '-1');
    el.focus({ preventScroll: true });
  }

  // how: 'push' for a link or a form, 'back' for the browser's own back and forward, which keep where the page was scrolled to. Going
  // back to a panel, js/panel.js asks for the page under it: the address is the panel's already.
  function go(href, how, to, then) {
    window.foyer.stay();
    var mine = ++asked, keepsPlace = how === 'push' && going !== 'back', lost = false;
    wait();
    going = how;
    written().then(function (saved) {
      if (mine !== asked) return null;
      if (saved === 'refused' && how === 'push') { stay(); return null; } // what is wrong shows on this page
      if (saved === 'redirected') throw new Error('the answer opens another page');
      lost = saved === 'refused';
      var page = how === 'push' && fresh(href);
      return (page && (page.done || Date.now() - page.at < STUCK) ? page : ask(href, how === 'back' && 'back')).html;
    }).then(function (html) {
      if (html === null || mine !== asked) return; // something else was pressed meanwhile
      if (!isOurs(html)) throw new Error('not a page to swap in');
      delete kept[keyOf(href)]; // coming back to it asks again
      if (keepsPlace) record({ top: top() });
      if (how === 'push') {
        if (href === location.href) history.replaceState({ htmx: true, top: 0 }, '');
        else history.pushState({ htmx: true, top: 0 }, '', href);
      }
      shown = pathOf(href);
      lit = null;
      window.htmx.swap('#app', html, { swapStyle: 'outerHTML', settleDelay: 0 }, { select: '#app' });
      told();
      busy(false);
      var at = place();
      if (how === 'back') scrollTo(to);
      else if (at) at.scrollIntoView({ behavior: 'instant' });
      else scrollTo(0);
      // What a new page does for a keyboard or a screen reader: start at its content, or at the part that was asked for.
      if (!document.querySelector('#app [autofocus]')) focusOn(at || document.getElementById('main'));
      going = '';
      if (lost) document.dispatchEvent(new CustomEvent('htmx:sendError', { detail: { elt: document.getElementById('main'), requestConfig: { verb: 'post' } } })); // app.js says so
      document.dispatchEvent(new CustomEvent('prospera:shown', { detail: { back: how === 'back' } }));
      if (then) then();
    }).catch(function () {
      if (mine === asked) leave(href, how);
    });
  }
  function stay() {
    window.foyer.stay(); // a tab the shell is fetching
    asked++;
    going = '';
    busy(false);
    unlight();
  }
  function leave(href, how) {
    // Never reload(): a page that a form's answer showed would send the form again. Without its #, so that it is a page load.
    if (how === 'back' || keyOf(href) === keyOf(location.href)) location.replace(location.pathname + location.search);
    else location.assign(href);
  }

  // Before the shell hears of it.
  window.addEventListener('click', function (event) {
    var link = linkOf(event);
    if (!link || !isPlain(event) || held) return;
    if (!going) record({ top: top() });
    // A form's answer is on its way as a page. What is pressed has to take its place, as only an ordinary load does.
    if (leaving) { event.stopImmediatePropagation(); return; }
    if (link.hasAttribute('data-panel') && !isOwn(link)) return;
    if (!writes.length && !isOwn(link)) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    light(link);
    if (isOwn(link)) { go(link.href, 'push'); return; }
    // Something is being saved: the page may have figures from before it, and the answer may be that nothing was saved.
    var mine = ++asked;
    written().then(function (saved) {
      if (mine !== asked || saved === 'redirected') return;
      if (saved === 'refused') { stay(); return; }
      unlight();
      if (!link.isConnected) { location.assign(link.href); return; }
      held = true;
      link.click();
      held = false;
    });
  }, true);
  // After the shell, which has taken it: what was pressed shows at once.
  document.addEventListener('click', function (event) {
    var link = event.defaultPrevented && linkOf(event);
    if (!link || link.hasAttribute('data-panel')) return;
    asked++; // what this was fetching is no longer wanted
    going = '';
    light(link);
    wait();
  }, true);

  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (event.defaultPrevented || !(form instanceof HTMLFormElement) || !form.closest('main.prospera')) return;
    if (form.method !== 'get') {
      // The browser opens the answer. Whatever is pressed before then has to take its place, as only an ordinary load does.
      forget();
      stay();
      leaving = true;
      return;
    }
    if (leaving) return;
    var url = new URL(form.getAttribute('action') || location.href, location.href);
    if (!isPage(url)) return;
    var values = new FormData(form), by = event.submitter;
    if (by && by.name) values.append(by.name, by.value);
    url.search = new URLSearchParams(values).toString();
    event.preventDefault();
    go(url.href, 'push');
  });

  // ---- Figures that come after the page ----
  // Parts with [data-later] have grey shapes in them. The same page is fetched whole, and only those parts are put in: what has been
  // opened or typed elsewhere stays.
  var filling = null;
  function waiting() { return Array.prototype.slice.call(document.querySelectorAll('main.prospera [data-later]')); }
  function place() { return location.hash.length > 1 ? document.getElementById(decodeURIComponent(location.hash.slice(1))) : null; }
  function fill() {
    if (filling) filling.abort();
    filling = null;
    var parts = waiting();
    if (!parts.length) return;
    var mine = filling = new AbortController(), here = shown, from = top(), had = place();
    var stuck = setTimeout(function () { failed(); mine.abort(); }, LATE);
    parts.forEach(function (part) {
      part.classList.remove('is-failed');
      part.setAttribute('aria-busy', 'true');
      var notice = part.querySelector(':scope > .notice');
      if (notice) notice.remove();
    });
    // Words put into a region that is there already are read out, once.
    var words = document.getElementById('later-status');
    var say = setTimeout(function () { if (words && filling === mine) words.textContent = words.dataset.says; }, 200);
    function done() { clearTimeout(stuck); clearTimeout(say); if (words) words.textContent = ''; if (filling === mine) filling = null; }
    function failed() {
      if (filling !== mine || leaving) return; // leaving a page ends what it was fetching
      done();
      var template = document.getElementById('later-failed');
      waiting().forEach(function (part, at) {
        part.classList.add('is-failed');
        part.removeAttribute('aria-busy');
        if (at === 0 && template) part.prepend(template.content.cloneNode(true));
      });
    }
    fetch(here, { credentials: 'same-origin', cache: 'no-store', signal: mine.signal, headers: asking('whole') }).then(function (r) {
      if (r.status === 401 || r.redirected) { if (filling === mine) location.replace(here); return null; } // signs in again
      if (!r.ok) throw new Error('no page');
      return r.text();
    }).then(function (html) {
      if (html === null || filling !== mine) return;
      var page = new DOMParser().parseFromString(html, 'text/html');
      var known = parts.every(function (part) { var its = page.getElementById(part.id); return its && !its.hasAttribute('data-later'); });
      if (!page.getElementById('app')) throw new Error('no page');
      done();
      if (known) parts.forEach(function (part) { window.htmx.swap(part, html, { swapStyle: 'outerHTML', settleDelay: 0, ignoreTitle: true }, { select: '#' + part.id }); });
      else {
        window.htmx.swap('#app', html, { swapStyle: 'outerHTML', settleDelay: 0 }, { select: '#app' }); // it has become another page
        told();
      }
      var at = place();
      if (at && !had && Math.abs(top() - from) < 2) { at.scrollIntoView({ behavior: 'instant' }); focusOn(at); }
    }).catch(failed);
  }
  document.addEventListener('click', function (event) {
    if (!(event.target instanceof Element) || !event.target.closest('[data-later-again]')) return;
    fill();
    document.getElementById('main').focus({ preventScroll: true });
  });

  // ---- Changes on their way ----
  // An htmx form stops its own submit event, so its request is what says that something changes. A page asked for meanwhile waits for
  // the answer: it may have figures from before the change, and the answer may be that nothing was saved. The request itself is
  // watched, because htmx tells nobody about one whose form has gone.
  var writes = [];
  function written() { return Promise.all(writes).then(function (all) { return all.find(function (one) { return one !== 'saved'; }) || 'saved'; }); }
  document.addEventListener('htmx:beforeRequest', function (event) {
    var config = event.detail.requestConfig, xhr = event.detail.xhr;
    // Some posts only ask, such as a search as it is typed: they change nothing, so nothing is thrown away and nothing waits.
    var by = event.detail.elt;
    if (!config || String(config.verb).toLowerCase() === 'get' || (by && by.closest('[data-changes-nothing]'))) return;
    forget();
    var write = new Promise(function (done) {
      xhr.addEventListener('loadend', function () {
        forget();
        writes.splice(writes.indexOf(write), 1);
        if (filling) fill(); // the figures may be from before it
        var became = xhr.getResponseHeader('HX-Redirect') ? 'redirected' : xhr.status >= 200 && xhr.status < 400 ? 'saved' : 'refused';
        done(became);
        if (became === 'saved') document.dispatchEvent(new CustomEvent('prospera:written')); // the count on the bell asks again
      });
    });
    writes.push(write);
  });

  // ---- Back and forward ----
  document.addEventListener('scroll', function (event) {
    if (event.target !== main() || !isHere()) return;
    clearTimeout(scrolled);
    scrolled = setTimeout(function () { if (!going && isHere()) record({ top: top() }); }, 200);
  }, { passive: true, capture: true });
  // The browser would do it for a page that scrolls by itself. htmx would load the page again, and what was held for it.
  window.addEventListener('popstate', function (event) {
    clearTimeout(scrolled);
    if (!isHere()) return;
    event.stopImmediatePropagation();
    var url = new URL(location.href);
    if (isPage(url) && location.pathname + location.search === shown && !going) return; // only moved within the page
    if (leaving || !isPage(url)) { leave(location.href, 'back'); return; }
    go(location.href, 'back', event.state && event.state.top || 0);
  });

  // ---- For js/panel.js ----
  // The page under a panel once something in that was saved: the same page again, where it was scrolled to, with the same thing in focus.
  function mark(el) {
    if (!el || !el.closest || !el.closest('#app')) return null;
    if (el.id) return function () { return document.getElementById(el.id); };
    var how = el.getAttribute('href') !== null ? 'href' : el.getAttribute('popovertarget') !== null ? 'popovertarget' : null;
    return how && function () {
      return Array.prototype.find.call(document.querySelectorAll('#app [' + how + ']'), function (one) { return one.getAttribute(how) === el.getAttribute(how) && one.offsetParent !== null; });
    };
  }
  function refresh() {
    var mine = ++asked, page = shown;
    going = 'back';
    return written().then(function () { return mine === asked ? ask(page).html : null; }).then(function (html) {
      if (html === null || mine !== asked) return;
      if (!isOurs(html)) throw new Error('not a page to swap in');
      delete kept[keyOf(page)];
      var to = top(), find = mark(document.activeElement);
      window.htmx.swap('#app', html, { swapStyle: 'outerHTML', settleDelay: 0 }, { select: '#app' });
      told();
      scrollTo(to);
      if (find) focusOn(find() || document.getElementById('main'));
      going = '';
      document.dispatchEvent(new CustomEvent('prospera:shown', { detail: { back: true, same: true } }));
    }).catch(function () { if (mine === asked) location.replace(pathOf(location.href)); });
  }
  window.prosperaPages = {
    shown: function () { return shown; },
    top: top,
    // The page's title goes back once a panel's is over.
    title: function (own) {
      document.title = own || title;
      titled();
    },
    pathOf: pathOf,
    isPage: function (href) { return isPage(new URL(href, location.href)); },
    isOurs: isOurs,
    // A page's own HTML, with every figure in it. Asked for when a finger lands on its link, and then given once.
    ask: function (href) { return (fresh(href) || ask(href, 'whole')).html; },
    // The same once a change on its way is over: what was asked for before that is thrown away.
    askAfter: function (href) { var it = this; return written().then(function () { return it.ask(href); }); },
    take: function (href) { var html = this.ask(href); return html.then(function (it) { delete kept[keyOf(href)]; return it; }); },
    go: go,
    stay: stay,
    refresh: refresh,
    isLeaving: function () { return leaving; }
  };

  window.addEventListener('pageshow', function (event) {
    leaving = false;
    if (event.persisted) fill(); // leaving ended what was still being fetched
  });

  function start() {
    if (!isHere()) return;
    var tab = document.querySelector('.subtabs [aria-current]');
    if (tab) tab.parentNode.scrollLeft = tab.offsetLeft - (tab.parentNode.clientWidth - tab.offsetWidth) / 2;
    fill();
  }
  document.addEventListener('prospera:shown', start);
  // The shell has put a page in place: Prospera's or not, what was held for the one before it is no use now.
  document.addEventListener('foyer:page', function (event) {
    if (isMine(event)) return;
    asked++;
    going = '';
    lit = null;
    leaving = false;
    busy(false);
    forget();
    if (filling) filling.abort();
    filling = null;
    shown = pathOf(location.href);
    if (!isHere()) return;
    document.dispatchEvent(new CustomEvent('prospera:shown', { detail: { back: false } }));
    // The shell is about to put the focus at the start of the page.
    var at = place();
    if (at) Promise.resolve().then(function () { at.scrollIntoView({ behavior: 'instant' }); focusOn(at); });
  });
  // After the shell's, which may take something out of the address. A deferred script runs before this.
  function load() {
    shown = location.pathname + location.search;
    if (!isHere()) return;
    var to = history.state && history.state.top;
    record({});
    start();
    if (to) scrollTo(to);
  }
  if (document.readyState === 'complete') load(); else document.addEventListener('DOMContentLoaded', load);
})();
