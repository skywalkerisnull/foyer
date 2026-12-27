// Panels: a link with [data-panel] opens its page over this one, in <dialog id="over"> (ProsperaFrame). Without this script it opens as a
// page. PanelPage.razor writes what is in it, app.css shapes it, and docs/design/README.md says how to use it.
// - The address becomes the panel's. Close, Escape, a press beside it and the browser's Back are one thing: going back to the page
//   under it. history.state has { panel, under, trail }: the page under it, and the panels this one took the place of.
// - A form in a panel is sent from here with X-Prospera-Panel. Refused, it comes back as the panel, with what was typed. Saved, the
//   answer is 204 with X-Prospera-Then: where a page's form would have gone (FormEndpoints). Then the page under it is brought up to date.
// - Also here, as they need a script only in browsers that don't place popovers themselves: where a popover stands.
// - The dialog comes with each page of Prospera's, but has to outlast the page under it, which is brought up to date while it is open.
//   So the first one is moved to the end of the body (prosperaBeside, in app.js), and later ones go.
// Loaded before pages.js, so that it hears a click first. Whatever isn't a good panel opens the ordinary way.
(function () {
  'use strict';

  if (!window.htmx || !window.fetch || !window.HTMLDialogElement) return;

  var over = document.createElement('dialog'); // until there is a page of Prospera's
  function adopt() {
    var its = document.querySelector('main.prospera #over');
    if (!its) return;
    if (over.isConnected) { its.remove(); document.querySelectorAll('main.prospera #prospera-said').forEach(function (one) { one.remove(); }); return; }
    window.prosperaBeside().append(its, document.getElementById('prospera-said'));
    over = its;
    listen();
  }

  var SHAPES_AFTER = 150, SAID_FOR = 6000, SAID_AFTER = 1000, LONGEST = 8000;
  var IS_PANEL = /<section id="panel" data-kind="(side|modal)"/;
  var asked = 0, opener = null, title = '', clean = '', refused = false, after = null, saidUntil = null, closing = false;

  function pages() { return window.prosperaPages; }
  function here() { return pages().pathOf(location.href); }
  function state() { return history.state && history.state.panel ? history.state : null; }
  function isPlain(event) { return !event.defaultPrevented && !(event.button > 0) && !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey; }
  function panel() { return over.querySelector('#panel'); }
  function focusOn(el) { if (el) el.focus({ preventScroll: true }); }

  // ---- Showing ----
  function shape(kind) {
    over.className = 'over over--' + (kind === 'modal' ? 'modal' : 'side');
    if (over.open) return;
    document.documentElement.style.setProperty('--bar-w', window.innerWidth - document.documentElement.clientWidth + 'px');
    over.showModal();
  }

  function shapes(kind) {
    quiet();
    over.replaceChildren(document.getElementById('over-waiting').content.cloneNode(true));
    panel().setAttribute('aria-busy', 'true');
    shape(kind);
    refused = false;
    clean = typed();
    focusOn(panel().querySelector('h1'));
  }

  function show(html) {
    quiet();
    window.htmx.swap('#over', html, { swapStyle: 'innerHTML', settleDelay: 0 }, { select: '#panel' }); // sets the title too
    title = document.title;
    pages().title(title);
    shape(panel().dataset.kind);
    settle(false);
    focusOn(panel().querySelector('[autofocus]') || onlyForm() || panel().querySelector('h1'));
  }

  // The first field, when the panel is nothing but a form.
  function onlyForm() {
    var body = panel().querySelector('.over-body');
    if (body.children.length !== 1 || !body.firstElementChild.matches('form')) return null;
    return body.querySelector('input:not([type=hidden], [type=checkbox], [type=radio]), select, textarea');
  }

  // After its content is there, shown or swapped: the way back to the panel before it, and what its fields hold.
  function settle(isRefused) {
    var trail = (state() || {}).trail || [], back = panel().querySelector('[data-panel-back]');
    if (back && trail.length) {
      back.hidden = false;
      back.lastChild.textContent = 'Back to ' + trail[trail.length - 1].title;
    }
    refused = isRefused;
    clean = typed();
  }

  function typed() {
    return Array.prototype.map.call(over.querySelectorAll('form'), function (form) {
      return Array.from(new FormData(form), function (one) { return one[0] + '=' + (one[1] instanceof File ? one[1].name + one[1].size : one[1]); }).join('&');
    }).join('\n');
  }

  // ---- Opening ----
  function open(href, kind) {
    var mine = ++asked, now = state(), url = new URL(href, location.href);
    pages().stay();
    var next = { htmx: true, panel: true, under: now && over.open ? now.under : pages().shown(), trail: [], top: pages().top() };
    if (now && over.open) next.trail = (now.trail || []).concat({ path: here(), title: panel().querySelector('h1').textContent });
    history.pushState(next, '', url.href);
    load(mine, kind);
  }

  function load(mine, kind) {
    var href = location.href;
    var slow = setTimeout(function () { if (mine === asked) shapes(kind); }, SHAPES_AFTER);
    return pages().take(href).then(function (html) {
      if (mine !== asked) return;
      if (!pages().isOurs(html) || !IS_PANEL.test(html)) throw new Error('not a panel');
      clearTimeout(slow);
      show(html);
    }).catch(function () {
      clearTimeout(slow);
      if (mine === asked) location.replace(href); // as a page, or whatever it has become
    });
  }

  // ---- Closing ----
  // The page is the one that was under it. Going back in the browser's history is what closes it, so that Back never opens it again.
  function close(then) {
    if (closing) return; // pressed twice: the browser is on its way
    var now = state();
    after = then || null;
    if (!now) { hide(); return; }
    closing = true;
    history.go(-(1 + (now.trail || []).length));
  }

  function hide() {
    asked++;
    quiet();
    if (over.open) {
      over.close();
      pages().title();
      over.replaceChildren();
      focusOn(found(opener) || document.getElementById('main'));
    }
    var then = after;
    after = null;
    if (then) then();
  }

  // The link that opened it. One in a menu has gone with the menu, so the menu's button.
  function found(it) {
    if (!it) return null;
    var link = it.el.isConnected ? it.el : Array.prototype.find.call(document.querySelectorAll('main.prospera a[data-panel]'), function (a) { return a.getAttribute('href') === it.href; });
    var pop = link && link.closest('[popover]');
    return pop ? document.querySelector('[popovertarget="' + pop.id + '"]') : link;
  }

  function isChanged() { return over.open && (refused || typed() !== clean); }

  function ask(leave) {
    if (!isChanged() || !panel()) { leave(); return; }
    if (panel().classList.contains('is-asking')) return;
    var from = document.activeElement;
    panel().append(document.getElementById('over-discard').content.cloneNode(true));
    panel().classList.add('is-asking');
    var question = panel().querySelector('.over-ask');
    question.querySelector('[data-panel-discard]').onclick = function () { leave(); };
    question.querySelector('[data-panel-keep]').onclick = keep;
    question.keep = from;
    focusOn(question.querySelector('[data-panel-keep]'));
  }
  function keep() {
    var question = over.querySelector('.over-ask');
    if (!question) return false;
    panel().classList.remove('is-asking');
    question.remove();
    focusOn(question.keep && question.keep.isConnected ? question.keep : panel().querySelector('h1'));
    return true;
  }

  // ---- What is pressed ----
  function linkOf(event) {
    var a = event.target instanceof Element ? event.target.closest('a[href]') : null;
    if (!a || a.target || a.hasAttribute('download') || a.hasAttribute('hx-get') || a.getAttribute('hx-boost') === 'false') return null;
    if (over.contains(a)) return a;
    // On a panel's own page there is nothing to open one over.
    return a.hasAttribute('data-panel') && a.closest('main.prospera') && !document.querySelector('main.prospera #panel') ? a : null;
  }

  document.addEventListener('pointerdown', function (event) {
    var link = linkOf(event);
    if (link && link.hasAttribute('data-panel') && isPlain(event)) pages().ask(link.href).catch(function () { /* the click finds out */ });
  }, { passive: true });

  var pressedOn = null;
  function isBeside(event) {
    if (event.target !== over) return false;
    var box = over.getBoundingClientRect();
    return event.clientX < box.left || event.clientX > box.right || event.clientY < box.top || event.clientY > box.bottom;
  }
  document.addEventListener('click', function (event) {
    if (!isPlain(event) || !over.isConnected || pages().isLeaving()) return;
    var out = event.target instanceof Element && over.contains(event.target) ? event.target.closest('[data-panel-close]') : null;
    if (out || (isBeside(event) && pressedOn)) {
      event.preventDefault();
      if (!out && keep()) return;
      ask(close);
      return;
    }
    var link = linkOf(event);
    if (!link) return;
    if (link.hasAttribute('data-panel-back')) {
      event.preventDefault();
      ask(function () { history.back(); });
    } else if (link.hasAttribute('data-panel')) {
      event.preventDefault();
      if (!over.open) opener = { el: link, href: link.getAttribute('href') };
      open(link.href, link.dataset.kind);
      shut(link);
    } else if (link.getAttribute('href').charAt(0) !== '#' && pages().isPage(link.href)) {
      event.preventDefault();
      leaveFor(link.href);
    }
  });

  // To a page from a panel. Back then opens the panel again, over the page it was on.
  function leaveFor(href) {
    record();
    asked++;
    quiet();
    over.close();
    pages().title();
    over.replaceChildren();
    pages().go(new URL(href, location.href).href, 'push');
  }
  function record() { history.replaceState(Object.assign({}, history.state, { htmx: true, top: pages().top() }), ''); }

  document.addEventListener('keydown', function (event) {
    if (event.key !== 'Escape' || !over.open || event.defaultPrevented || popped()) return; // the browser closes a popover itself
    event.preventDefault();
    if (!keep()) ask(close);
  });
  function listen() {
    over.addEventListener('pointerdown', function (event) { pressedOn = isBeside(event); });
    // Another way to close it that the browser has, such as Android's back gesture.
    over.addEventListener('cancel', function (event) {
      if (event.target !== over) return;
      event.preventDefault();
      if (!keep()) ask(close);
    });
    over.addEventListener('close', function () { if (over.childElementCount && !over.open) { pages().title(); over.replaceChildren(); close(); } });
  }

  window.addEventListener('popstate', function (event) {
    var to = state();
    closing = false;
    if (!over.isConnected || !document.querySelector('main.prospera')) return;
    if (to && pages().shown() === here()) return; // it is shown as a page: pages.js's
    if (to) {
      event.stopImmediatePropagation();
      var mine = ++asked, then = after;
      after = null;
      if (pages().shown() === to.under) { pages().stay(); load(mine).then(then); return; }
      if (over.open) { over.close(); over.replaceChildren(); }
      pages().go(new URL(to.under, location.href).href, 'back', to.top || 0, function () { if (mine === asked) load(mine); });
      return;
    }
    if (!over.open && !after) { asked++; return; }
    if (pages().shown() === here()) event.stopImmediatePropagation();
    hide();
  });

  // ---- Forms ----
  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (event.defaultPrevented || !(form instanceof HTMLFormElement) || !over.contains(form) || form.target) return;
    var by = event.submitter, action = new URL((by && by.getAttribute('formaction')) || form.getAttribute('action') || location.href, location.href);
    if (form.method === 'dialog' || !pages().isPage(action.href)) return;
    event.preventDefault();
    if (form.method === 'get') {
      var values = new FormData(form);
      if (by && by.name) values.append(by.name, by.value);
      action.search = new URLSearchParams(values).toString();
      goTo(pages().pathOf(action.href), null, false);
      return;
    }
    if (form.dataset.sending) return;
    form.dataset.sending = 'true';
    var more = {}, buttons = Array.prototype.filter.call(form.querySelectorAll('button'), function (button) { return !button.disabled; });
    if (by && by.name) more[by.name] = by.value;
    window.htmx.ajax('POST', action.pathname + action.search, { source: form, target: '#panel', select: '#panel', swap: 'outerHTML', headers: { 'X-Prospera-Panel': '1' }, values: more })
      .catch(function () { /* app.js says so */ }).then(function () {
        if (form.dataset.saved) return; // it goes as soon as the next page is here, and there is nothing to press again
        delete form.dataset.sending;
        buttons.forEach(function (button) { button.disabled = false; });
      });
    buttons.forEach(function (button) { button.disabled = true; });
  });

  document.addEventListener('htmx:beforeSwap', function (event) {
    var config = event.detail.requestConfig, xhr = event.detail.xhr;
    if (!config || !config.headers || !config.headers['X-Prospera-Panel']) return;
    if (!over.open || !panel()) { event.detail.shouldSwap = false; return; }
    if (xhr.status === 204) {
      config.elt.dataset.saved = 'true';
      var said = xhr.getResponseHeader('X-Prospera-Said');
      goTo(xhr.getResponseHeader('X-Prospera-Then') || '', said ? decodeURIComponent(said) : config.elt.getAttribute('data-said'), true); // detail.elt is the target, config.elt the form
      return;
    }
    if (!event.detail.shouldSwap || IS_PANEL.test(xhr.responseText)) return;
    // What the panel was about has gone, so the page behind it came back. Its message shows here, over what was typed.
    event.detail.shouldSwap = false;
    var notice = new DOMParser().parseFromString(xhr.responseText, 'text/html').querySelector('.notice--error');
    if (!notice) { location.replace(here()); return; }
    var old = panel().querySelector('.over-body > .notice--error');
    if (old) old.remove();
    panel().querySelector('.over-body').prepend(document.adoptNode(notice));
    refused = true;
    focusOn(notice);
  });
  document.addEventListener('htmx:afterSettle', function (event) {
    var config = event.detail.requestConfig;
    if (!config || !config.headers || !config.headers['X-Prospera-Panel'] || !over.open || !panel()) return;
    shape(panel().dataset.kind);
    settle(event.detail.xhr.status >= 400);
    focusOn(panel().querySelector('.notice--error, [autofocus]') || panel().querySelector('h1'));
  });

  // After a save: where a page's form would have gone. Mostly the page under the panel, or the panel itself or one before it, which
  // are then shown again with what is new.
  function goTo(then, said, isSaved) {
    var now = state();
    if (!now) return;
    then = pages().pathOf(then || now.under);
    var trail = now.trail || [], back = panel().querySelector('.over-head [data-panel-close]').getAttribute('href');
    refused = false;
    clean = typed();
    function fresh() { return pages().refresh(); }
    function pathOnly(href) { return href.split('?')[0]; }
    var at = trail.map(function (one) { return one.path; }).lastIndexOf(then);
    if (then === now.under || (at < 0 && then === pages().pathOf(back) && pathOnly(then) !== pathOnly(now.under))) {
      // Opened from a page it doesn't belong to, it still goes back there.
      close(function () { say(said); if (isSaved) fresh(); });
    } else if (at >= 0 || then === here()) {
      var again = function () { under(fresh()); say(said); };
      if (at >= 0) { after = again; history.go(at - trail.length); } else load(++asked).then(again);
    } else {
      // It is saved whatever becomes of the page after it: said here when that is slow to come, and one that never comes isn't waited for.
      var slow = setTimeout(function () { if (over.open) say(said); }, SAID_AFTER), late;
      var longest = new Promise(function (done) { late = setTimeout(function () { done(''); }, LONGEST); });
      Promise.race([pages().askAfter(new URL(then, location.href).href), longest]).then(function (html) { return IS_PANEL.test(html); }, function () { return false; }).then(function (isPanel) {
        clearTimeout(slow);
        clearTimeout(late);
        if (!isPanel) { close(function () { say(said); pages().go(new URL(then, location.href).href, 'push'); }); return; }
        history.replaceState(history.state, '', then);
        load(++asked).then(function () { if (isSaved) under(fresh()); say(said); });
      });
    }
  }
  // The page under it is brought up to date while the panel stays, so the title stays the panel's.
  function under(refreshed) {
    refreshed.then(function () { if (over.open) pages().title(title); });
  }

  // ---- What was done, said once ----
  // In the open panel when there is one: nothing else is then seen or read out.
  function say(words) {
    if (!words) return;
    var said = document.getElementById('prospera-said');
    (over.open ? over : over.parentNode).append(said);
    clearTimeout(saidUntil);
    setTimeout(function () { said.textContent = words; }, 50);
    saidUntil = setTimeout(quiet, SAID_FOR);
  }
  // Its place is after the panel, whose content is about to be replaced.
  function quiet() {
    var said = document.getElementById('prospera-said');
    if (!said) return;
    clearTimeout(saidUntil);
    said.textContent = '';
    if (over.parentNode && said.parentNode !== over.parentNode) over.parentNode.append(said);
  }

  // ---- Popovers ----
  function popped() { try { return document.querySelector(':popover-open'); } catch (e) { return null; } }
  function shut(el) { var pop = el.closest('[popover]'); if (pop && pop.hidePopover && pop.matches(':popover-open')) pop.hidePopover(); }
  document.addEventListener('submit', function (event) { if (event.target instanceof Element) shut(event.target); });

  // Beside its button, under it when there is room. Browsers that place it themselves have done so by now.
  function place(pop) {
    var button = document.querySelector('[popovertarget="' + pop.id + '"]');
    if (!button) return;
    var from = button.getBoundingClientRect(), box = pop.getBoundingClientRect(), gap = 4, edge = 8;
    var isBy = Math.min(Math.abs(box.top - from.bottom), Math.abs(from.top - box.bottom)) < 16 && box.left < from.right + 16 && box.right > from.left - 16;
    if (isBy) return;
    var left = pop.matches('.menu') ? from.right - box.width : from.left;
    var top = from.bottom + gap + box.height > window.innerHeight - edge && from.top - gap - box.height > edge ? from.top - gap - box.height : from.bottom + gap;
    pop.classList.add('is-placed');
    pop.style.left = Math.max(edge, Math.min(left, window.innerWidth - edge - box.width)) + 'px';
    pop.style.top = Math.max(edge, Math.min(top, window.innerHeight - edge - box.height)) + 'px';
  }
  document.addEventListener('toggle', function (event) {
    if (event.target instanceof Element && event.target.matches('.prospera [popover]') && event.newState === 'open') place(event.target);
  }, true);
  document.addEventListener('scroll', function (event) { var pop = popped(); if (pop && !pop.contains(event.target) && pop.classList.contains('is-placed')) pop.hidePopover(); }, { passive: true, capture: true });

  adopt();
  // A page the shell put in place, or pages.js did.
  document.addEventListener('foyer:page', adopt);
  document.addEventListener('prospera:shown', adopt);
  document.addEventListener('htmx:afterSwap', adopt); // the answer to a button in the page is the page again
})();
