// What of Mise can wait to be sent when there's no connection (the shell's js/offline.js keeps, lists and sends it; ADR-0006).
//
// - Ticks on the shopping list ("Have it", "Need to buy" and the rows): each shows at once and is kept in localStorage, the last
//   answer for an item winning, and a week's go together.
// - Votes, notes on recipes, pantry and freezer changes, meals removed, picked, added or cooked, a meal's "pick from these", serve time, meat
//   weight (on the plan or off the pack) and cooks: in order. js/offline-cook.js adds its own.
// - Live cook mode: a step or an ingredient is kept, and the page becomes the offline cook.
(function () {
  'use strict';

  var foyer = window.foyer;
  var QUEUE = 'mise-ticks';
  // A week's list by its middle day, or some days' by the first and the last.
  var CHECK = /^\/mise\/shopping\/(\d{4}-\d\d-\d\d(?:_\d{4}-\d\d-\d\d)?)\/check$/;

  // ---- The ticks waiting to be sent: { "list key": { week, key, checked, seen, at, user } } ----
  // seen is what the item showed, so a tick is for no more than that however late it's sent.

  function read() { try { return JSON.parse(localStorage.getItem(QUEUE)) || {}; } catch (e) { return {}; } }
  function write(queue) { try { localStorage.setItem(QUEUE, JSON.stringify(queue)); return true; } catch (e) { return false; } }
  function waiting() { var q = read(); return Object.keys(q).map(function (id) { return q[id]; }).filter(mine); }
  // Someone else's, made on this phone, wait for them.
  function mine(tick) { return !tick.user || tick.user === foyer.user; }

  // As ShoppingSeen writes a key.
  function escaped(key) { return encodeURIComponent(key).replace(/[!'()*~]/g, function (c) { return '%' + c.charCodeAt(0).toString(16).toUpperCase(); }); }

  function weekOf(form) {
    var match = form instanceof HTMLFormElement && CHECK.exec(form.getAttribute('action') || '');
    return match ? match[1] : null;
  }

  function keep(form) {
    var data = new FormData(form);
    var week = weekOf(form);
    var queue = read();
    var checked = data.get('checked') === 'true';
    var seen = {};
    form.closest('#shopping-list').querySelectorAll('form[action$="/check"] input[name=seen]').forEach(function (input) { seen[input.value.split('~')[0]] = input.value; });
    data.getAll('key').concat(data.getAll('keys')).forEach(function (key) {
      queue[week + ' ' + key] = { week: week, key: key, checked: checked, seen: seen[escaped(key)], at: Date.now() + Math.random(), user: foyer.user };
    });
    if (!write(queue)) return false;
    showTicks();
    foyer.refresh();
    return true;
  }

  // ---- Showing them on the list as it was saved ----

  function showTicks() {
    waiting().forEach(function (tick) {
      var list = document.getElementById('shopping-list');
      if (!list || !list.querySelector('form[action="/mise/shopping/' + tick.week + '/check"]')) return;
      list.querySelectorAll('[data-item-key]').forEach(function (row) { if (row.dataset.itemKey === tick.key) showRow(row, tick.checked); });
      list.querySelectorAll('[data-check-key]').forEach(function (row) { if (row.dataset.checkKey === tick.key) showAnswer(row, tick.checked); });
    });
    count();
  }

  function showRow(row, checked) {
    var button = row.querySelector('[role=checkbox]');
    var name = row.querySelector('.row__title').textContent.trim();
    row.classList.toggle('checked', checked);
    row.querySelector('input[name=checked]').value = String(!checked);
    button.classList.toggle('row--done', checked);
    button.setAttribute('aria-checked', String(checked));
    button.setAttribute('aria-label', checked ? 'Need ' + name + ' after all' : 'Already have ' + name);
    var box = button.querySelector('.check');
    box.className = checked ? 'check check--on' : 'check';
    box.innerHTML = checked
      ? '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M5 12l5 5 9-10"/></svg>'
      : '';
  }

  function showAnswer(row, checked) {
    row.classList.add('shopping-check__item--answered');
    row.querySelectorAll('.shopping-check__answers form').forEach(function (form) {
      var on = form.elements.checked.value === String(checked);
      var button = form.querySelector('button');
      button.classList.toggle('answer--on', on);
      button.setAttribute('aria-pressed', String(on));
    });
  }

  // Everything answered: one line, as Mise draws it.
  function fold(check) {
    var done = document.createElement('details');
    done.id = check.id;
    done.className = 'shopping-check shopping-check--done';
    done.innerHTML = '<summary class="shopping-check__head"><span class="section-title shopping-check__done">All checked ✓</span><span class="shopping-check__edit">Edit</span></summary>';
    check.querySelector('.shopping-check__head').remove();
    done.append(...check.childNodes);
    check.replaceWith(done);
  }

  function count() {
    var list = document.getElementById('shopping-list');
    if (!list || (!foyer.saved && waiting().length === 0)) return;
    var left = {};
    list.querySelectorAll('[data-item-key]:not(.checked)').forEach(function (row) { left[row.dataset.itemKey] = true; });
    var total = list.querySelector('#shopping-to-buy .t-num');
    if (total) total.textContent = '(' + Object.keys(left).length + ')';
    var chip = list.querySelector('.shopping-check__count');
    if (chip) {
      var open = list.querySelectorAll('.shopping-check__item:not(.shopping-check__item--answered)').length;
      chip.textContent = open + ' to check';
      if (open === 0) fold(chip.closest('.shopping-check'));
    }
  }

  // ---- The other changes ----

  function title(form) {
    var place = form.closest('.entry, .tile, .tonight, .row, li');
    var el = place && place.querySelector('h3, .row__title, .tile__title');
    return el ? el.textContent.trim() : 'a meal';
  }
  function said(form) {
    var button = form.querySelector('button');
    return (button && (button.getAttribute('aria-label') || button.textContent.trim())) || 'A change';
  }
  function gone(form) {
    var row = form.closest('.entry, .row');
    if (row) row.style.display = 'none';
  }
  function press(form, text) {
    var button = form.querySelector('button');
    if (button) { button.disabled = true; button.textContent = text; }
  }

  // "1.85" is in kg, as the box says; anything with its own unit, or too much for kg, is as typed.
  function weight(typed) {
    var t = typed.trim();
    return !t || /g$/i.test(t) ? t : Number(t.replace(',', '.')) >= 100 ? t + ' g' : t + ' kg';
  }
  // The weight on the pack, as typed: it can be typed again, and the last one sent is the one that stays.
  function weighed(form, change) {
    var typed = foyer.field(change, 'kg') || '', button = form.querySelector('button'), there = form.closest('[data-pack-weight]').querySelector('[data-weight]');
    form.elements.kg.value = form.elements.kg.defaultValue = typed;
    if (there) there.textContent = weight(typed) || 'No weight';
    button.textContent = 'Saved';
    form.elements.kg.addEventListener('input', function () { button.textContent = 'Save'; }, { once: true });
  }

  // Which forms can wait: their address, what the bar calls it, and how it shows on the page meanwhile.
  foyer.canWait([
    { url: /^\/mise\/plan\/entries\/[^/]+\/vote$/,
      label: function (form) {
        var button = form.querySelector('button'), name = button.firstChild ? button.firstChild.textContent.trim() : '';
        return button.classList.contains('vote-btn') ? 'Vote: ' + name : said(form);
      },
      show: function (form) {
        var button = form.querySelector('button'), mine = button.getAttribute('aria-pressed') !== 'true';
        var group = form.closest('.vote-options, section');
        (group || form).querySelectorAll('form[action$="/vote"] button').forEach(function (b) { vote(b, b === button && mine); });
      } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/delete$/, label: function (form) { return 'Remove ' + title(form); }, show: gone },
    { url: /^\/mise\/plan\/entries\/[^/]+\/choose$/, label: function (form) { return 'Pick ' + title(form); }, show: function (form) { press(form, 'Picked'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/picks$/, label: function (form) { return title(form) + ': picks'; }, show: function (form) { press(form, 'Saved'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/serve-time$/, label: function (form) { return title(form) + ': serve time'; }, show: function (form) { press(form, 'Saved'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/cook-ahead$/, label: function (form) { return title(form) + (form.querySelector('[name=usual]') ? ': cook it on the day' : ': cook ahead'); }, show: function (form) { press(form, 'Saved'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/parts\/\d+\/move$/, label: function (form) { return title(form) + ': when'; }, show: function (form) { press(form, 'Saved'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/parts\/\d+\/done$/, label: function (form) { return title(form) + (form.querySelector('[name=undo]') ? ': not done' : ': done'); }, show: function (form) { press(form, form.querySelector('[name=undo]') ? 'Not done' : 'Done ✓'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/roast$/, label: function (form) { return title(form) + ': meat weight'; }, show: function (form) { press(form, 'Saved'); } },
    { url: /^\/mise\/shopping\/meals\/[^/]+\/weight$/, label: function (form) { return title(form) + ': ' + (weight(form.elements.kg.value) || 'no weight'); }, show: weighed },
    { url: /^\/mise\/plan\/entries\/[^/]+\/cooks$/, label: function (form) { return title(form) + ': who\'s cooking'; }, show: function (form) { press(form, 'Saved'); } },
    { url: /^\/mise\/plan\/entries\/[^/]+\/(cook|had)$/, label: function (form) { return title(form) + ': had it'; }, show: function (form) { press(form, 'Cooked ✓'); } },
    { url: /^\/mise\/plan\/[\d-]+\/entries$/, label: null, added: added },
    { url: /^\/mise\/pantry$/, label: function (form) { return 'Add ' + form.elements.name.value.trim(); }, show: null, reset: true },
    { url: /^\/mise\/pantry\/[^/]+\/delete$/, label: said, show: gone },
    { url: /^\/mise\/pantry\/[^/]+\/season$/, label: said, show: function (form) {
      var b = form.querySelector('button');
      if (b.hasAttribute('aria-checked')) b.setAttribute('aria-checked', String(b.getAttribute('aria-checked') !== 'true'));
    } },
    { url: /^\/mise\/recipes\/[^/]+\/notes$/, label: function (form) { return 'A note on ' + (document.querySelector('.recipe-page h1') || { textContent: 'a recipe' }).textContent.trim() + ': “' + form.elements.text.value.trim() + '”'; }, show: null, reset: true },
    { url: /^\/mise\/freezer$/, label: function (form) { var r = form.querySelector('[name=recipeId]:checked'); return 'Freeze ' + (form.elements.name.value.trim() || (r && r.closest('label') ? r.closest('label').textContent.trim() : 'a meal')); }, show: null, reset: true },
    { url: /^\/mise\/freezer\/[^/]+\/adjust$/, label: said, same: function (form, change) { return foyer.field(change, 'delta') === String(form.elements.delta.value); }, show: function (form, change) {
      var row = form.closest('.row'), value = row && row.querySelector('.stepper__value'), text = row && row.querySelector('.item-amount');
      if (!value) return;
      var n = Math.max(0, Math.min(100, Number(value.textContent) + Number(foyer.field(change, 'delta'))));
      value.textContent = n;
      if (text) text.textContent = n === 1 ? '1 portion' : n + ' portions';
    } },
    { url: /^\/mise\/freezer\/[^/]+\/delete$/, label: said, show: gone },
    { url: /^\/mise\/freezer\/[^/]+$/, label: function (form) { return 'Edit ' + form.elements.name.value.trim(); }, show: null },
  ]);

  // A day's own address opens its panel over the page, and over why something was refused: the week instead, which shows it.
  document.addEventListener('foyer:back', function (event) {
    var day = /^(\/mise\/plan\/[\d-]+)\/day\//.exec(location.pathname);
    if (!day || (document.activeElement && document.activeElement.matches('input:not([type=hidden]), textarea, select')) || !document.querySelector('#sync-bar [role=alert]')) return;
    event.preventDefault();
    location.replace(day[1]);
  });

  function vote(button, on) {
    button.setAttribute('aria-pressed', String(on));
    if (button.classList.contains('vote-btn')) { button.classList.toggle('vote-btn--mine', on); return; }
    button.classList.toggle('btn--primary', on);
    button.classList.toggle('btn--secondary', !on);
    button.textContent = on ? 'Your vote' : 'Vote';
  }

  // Live cook mode without Foyer: keep what was pressed, and load again, which sw.js answers with the offline cook.
  function leaveLive(form, url) {
    // Foyer is there and had too much at once: there's no offline cook to go to, and nothing here would be kept but steps and ticks. It's said that it didn't save.
    if (!foyer.offline()) return false;
    if (!navigator.serviceWorker || !navigator.serviceWorker.controller) return false;
    var step = /\/steps\/(\d+)\/complete$/.exec(url), tick = /\/ingredients\/(\d+)\/tick$/.exec(url);
    if (/\/finish$/.test(url)) return false;
    if (step) foyer.queue(url, form.elements.reopen ? [['reopen', form.elements.reopen.value]] : [], 'Step ' + step[1], { undo: false });
    if (tick) foyer.queue(url, [['ticked', form.elements.ticked.value]], 'An ingredient ticked', { undo: false });
    if (/\/timers\/start$/.test(url) && form.elements.step) sessionStorage.setItem('mise-start-timer', form.elements.step.value);
    var on = new URL(location.href);
    if (step && form.elements.next) on.searchParams.set('step', Number(step[1]) + 1);
    location.replace(on.href);
    if (on.href === location.href) location.reload();
    return true;
  }

  function added(change) {
    var date = foyer.field(change, 'date');
    var on = location.pathname.endsWith('/day/' + date) ? document.getElementById('day-' + foyer.field(change, 'slot')) : document.querySelector('.week-tiles .tile[data-date="' + date + '"] .tile__body');
    if (!on || !date) return;
    var line = document.createElement('span');
    line.className = 't-small';
    line.textContent = change.label + ' · waiting to be sent';
    if (on.id) on.after(line); else on.append(line);
  }

  // ---- Sending the ticks ----

  // Sends a week's ticks: a fresh page for its antiforgery token, then one post per answer. Signed out, they wait.
  async function sendWeek(week, ticks) {
    var session = await foyer.signedIn('/mise/shopping/' + week);
    if (!session || session.who !== foyer.user) throw new Error('not signed in');
    for (var checked of [true, false]) {
      var some = ticks.filter(function (tick) { return tick.checked === checked; });
      if (some.length === 0) continue;
      if (await sendTicks(week, some, checked, session) || some.length === 1) continue;
      // One of them is from before Mise's records were replaced: each by itself, so only those are lost.
      for (var tick of some) await sendTicks(week, [tick], checked, session);
    }
  }

  // False when they were refused. One refused by itself is dropped, and the bar says why.
  async function sendTicks(week, some, checked, session) {
    var body = new URLSearchParams({ __RequestVerificationToken: session.token, checked: String(checked) });
    some.forEach(function (tick) { body.append('keys', tick.key); if (checked && tick.seen) body.append('seen', tick.seen); });
    var sent = await foyer.live('/mise/shopping/' + week + '/check', { method: 'POST', body: body, headers: { 'HX-Request': 'true', 'X-Foyer-Made': String(Math.floor(Math.min.apply(null, some.map(function (tick) { return tick.at; })))) } });
    var why = sent.response.redirected && new URL(sent.response.url).searchParams.get('error');
    if (why && some.length > 1) return false;
    if (why) foyer.couldnt((checked ? 'Have it: ' : 'Need to buy: ') + some[0].key.split('#')[0], why);
    else if (!sent.response.ok || sent.response.redirected) throw new Error(String(sent.response.status));
    // Answered again meanwhile: that answer still has to go.
    var queue = read();
    some.forEach(function (tick) { var id = week + ' ' + tick.key; if (queue[id] && queue[id].at === tick.at) delete queue[id]; });
    write(queue);
    return !why;
  }

  // The recipe search asks Mise; on the saved list it looks through the rows.
  var searching = false;
  function searchOffline() {
    var box = location.pathname === '/mise/recipes' && document.querySelector('main input[name=q]');
    if (!foyer.saved || !box || searching === box) return;
    searching = box;
    box.addEventListener('input', function () {
      var want = box.value.trim().toLowerCase();
      document.querySelectorAll('.recipe-row').forEach(function (row) { row.style.display = row.textContent.toLowerCase().indexOf(want) >= 0 ? '' : 'none'; });
    });
    document.addEventListener('htmx:beforeRequest', function (event) { if (foyer.offline() && event.detail.elt.contains(box)) event.preventDefault(); });
  }

  // ---- To the shell ----

  function ownWay(form) {
    if (weekOf(form)) return keep(form);
    return form.closest('#cook-live') ? leaveLive(form, form.getAttribute('action') || '') : undefined;
  }
  ownWay.mine = weekOf;
  foyer.takes(ownWay);
  foyer.sends({
    waiting: function () { return waiting().length; },
    says: function () { var n = waiting().length; return n === 0 ? '' : ' ' + (n === 1 ? '1 tick' : n + ' ticks') + (foyer.offline() ? " will be sent when you're back." : ' still to send.'); },
    send: async function () {
      var ticks = waiting();
      for (var week of new Set(ticks.map(function (tick) { return tick.week; }))) {
        try { await sendWeek(week, ticks.filter(function (tick) { return tick.week === week; })); } catch (e) { /* they wait for next time */ }
      }
    },
  });
  foyer.loadsWhole(/^\/mise\/cook\/(sessions|offline)(\/|$)/);
  document.addEventListener('htmx:afterSwap', function () { if (waiting().length > 0) showTicks(); });

  window.miseCooks = {
    forget: function (id) {
      try {
        var cooks = JSON.parse(localStorage.getItem('mise-cooks')) || {};
        delete cooks[id];
        localStorage.setItem('mise-cooks', JSON.stringify(cooks));
      } catch (e) { /* none kept */ }
    },
  };

  foyer.onPage(function () {
    showTicks();
    searchOffline();
    // Back in the live session: what this phone kept of it is old.
    var cook = document.getElementById('cook-live');
    if (cook && !foyer.offline()) window.miseCooks.forget('session-' + cook.dataset.session);
  });
})();
