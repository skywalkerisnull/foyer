// Keeps "2h 10m ago" true while a page is open, and shows the latest part of today first. Everything else works without this.
(() => {
  'use strict';
  let ahead = 0; // how far this device's clock is ahead of the server's
  const span = m => m < 60 ? `${m}m` : m % 60 ? `${Math.floor(m / 60)}h ${m % 60}m` : `${m / 60}h`;
  const tick = () => {
    for (const t of document.querySelectorAll('.fd time[data-since]')) {
      const words = span(Math.max(0, Math.floor((Date.now() - ahead - Date.parse(t.dateTime)) / 60000)));
      if (t.textContent !== words) t.textContent = words;
    }
    // After three hours it was only never timed, as Household.StillGoing has it.
    for (const link of document.querySelectorAll('.fd [data-going]')) link.hidden = Date.now() - ahead - Date.parse(link.querySelector('time').dateTime) >= 3 * 3600000;
    for (const one of document.querySelectorAll('.fd [data-of]')) {
      const hours = (Date.now() - ahead - Date.parse(one.dataset.of)) / 3600000, band = hours >= one.dataset.red ? 'red' : hours >= one.dataset.amber ? 'amber' : '';
      if ((one.dataset.band ?? '') === band) continue;
      if (band) one.dataset.band = band; else delete one.dataset.band;
      one.querySelector('span').textContent = band ? `Over ${one.dataset[band]}h` : '';
    }
  };
  // A feed under way counts its seconds, where someone's watching it.
  setInterval(() => {
    for (const t of document.querySelectorAll('.fd time[data-clock]')) {
      const s = Math.max(0, Math.floor((Date.now() - ahead - Date.parse(t.dateTime)) / 1000)), two = n => String(n).padStart(2, '0');
      t.textContent = `${s >= 3600 ? Math.floor(s / 3600) + ':' : ''}${two(Math.floor(s / 60) % 60)}:${two(s % 60)}`;
    }
  }, 1000);
  let known = '';
  const arrived = () => {
    const now = document.querySelector('.fd[data-now]')?.dataset.now;
    if (now && now !== known) {
      known = now;
      // On a page kept earlier (the shell's sw.js says when), the time since then has passed as well: it isn't the clock that's wrong.
      const kept = window.foyer?.offline?.() && document.documentElement.dataset.saved;
      ahead = (kept ? Date.parse(kept) : Date.now()) - Date.parse(now);
    }
    tick();
    // Today's strip opens at now. Only once each: after that it's where it was scrolled to.
    for (const now of document.querySelectorAll('.fd .now')) {
      const strip = now.closest('.over');
      if (strip.dataset.at) continue;
      strip.dataset.at = 'now';
      strip.scrollLeft += now.getBoundingClientRect().left - strip.getBoundingClientRect().left - strip.clientWidth * 0.8;
    }
  };

  // The sheet a form opens in, over any page: from the plus, or a tile. First in the page, so its boxes are found before any of the
  // page's own with the same names, and emptied when it closes.
  let typed = false;
  const sheet = () => document.querySelector('dialog.fd-sheet');
  // Emptied at once: htmx says afterSwap even when nothing is to be swapped, and would open it again.
  const close = () => { sheet()?.querySelector('#log').replaceChildren(); sheet()?.close(); };
  const ready = () => {
    const main = document.getElementById('main');
    if (!main || !document.querySelector('a[data-panel][href^="/feeding/log"]')) return;
    if (!sheet()) {
      const box = Object.assign(document.createElement('dialog'), { className: 'fd fd-sheet' });
      box.setAttribute('aria-label', 'Log');
      box.innerHTML = '<button type="button" class="ib" data-close aria-label="Close"><svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18" /></svg></button><div id="log"></div>';
      box.addEventListener('close', () => { typed = false; box.querySelector('#log').replaceChildren(); });
      box.addEventListener('input', () => { typed = true; });
      // Beside it: only when nothing would be lost.
      box.addEventListener('click', event => { if (event.target === box && !typed) close(); });
      // Nor by Escape or a phone's back. The key is stopped as well, as a browser lets only one cancel in a row be refused.
      box.addEventListener('cancel', event => { if (typed) event.preventDefault(); });
      box.addEventListener('keydown', event => { if (typed && event.key === 'Escape') event.preventDefault(); });
      main.prepend(box);
    }
    const plus = document.querySelector('nav.tabs a.plus[href="/feeding/log"]:not([hx-get])');
    if (!plus) return;
    for (const [name, value] of [['hx-get', '/feeding/log/panel'], ['hx-target', '#log'], ['hx-select', 'unset'], ['hx-swap', 'innerHTML']]) plus.setAttribute(name, value);
    window.htmx?.process(plus);
  };
  document.addEventListener('click', event => {
    if (!event.target.closest?.('dialog.fd-sheet [data-close]') || event.ctrlKey || event.metaKey || event.shiftKey) return;
    event.preventDefault();
    event.stopPropagation();
    close();
  }, true);
  document.addEventListener('htmx:afterSwap', event => {
    if (event.detail.target?.id !== 'log' || !sheet() || !event.detail.target.firstElementChild) return;
    typed = event.detail.requestConfig?.verb === 'post';
    if (!sheet().open) sheet().showModal();
    sheet().scrollTop = 0;
  });
  document.addEventListener('feeding:logged', event => {
    close();
    // After the shell has cleared what was said before.
    setTimeout(() => window.foyer?.say(event.detail.said));
  });
  document.addEventListener('feeding:kept', close);

  // Less and more beside each amount: a thumb is quicker than a keyboard. Made here, as without this they'd do nothing.
  const number = box => Number(box.value.trim().replace(/[^\d.,-]+$/, '').replace(',', '.'));
  const places = box => (box.dataset.step.split('.')[1] ?? '').length;
  const steps = () => {
    for (const box of document.querySelectorAll('.fd input[data-step]')) {
      if (box.parentElement.matches('.steps')) continue;
      const row = Object.assign(document.createElement('div'), { className: 'steps' }), named = box.labels[0]?.textContent ?? '';
      box.replaceWith(row);
      row.append(box);
      for (const [by, sign, word] of [[-1, '\u2212', 'Less'], [1, '+', 'More']]) {
        const press = Object.assign(document.createElement('button'), { type: 'button', className: 'btn', textContent: sign });
        press.dataset.by = by;
        press.setAttribute('aria-label', `${word}: ${named}`);
        row[by < 0 ? 'prepend' : 'append'](press);
      }
      const says = Object.assign(document.createElement('p'), { className: 'n says' });
      says.setAttribute('role', 'status');
      row.after(says);
      say(box);
    }
  };
  // A tap on a figure chooses all of it, so what's typed takes its place: 5 after 60 would be 605 mL. A second tap is to change a part.
  // Taking a figure off still takes off the last one: an amount left empty is saved as not known.
  let held = null, tapped = null;
  document.addEventListener('pointerdown', () => { held = document.activeElement; }, true);
  document.addEventListener('click', event => {
    const box = event.target;
    tapped = null;
    if (box !== held && box.matches?.('.fd input:is([inputmode=numeric], [inputmode=decimal], [data-step])') && box.selectionStart === box.selectionEnd) { box.setSelectionRange(0, box.value.length); tapped = box; }
  });
  document.addEventListener('keydown', event => { if (event.key !== 'Backspace') tapped = null; });
  document.addEventListener('input', () => { tapped = null; });
  document.addEventListener('beforeinput', event => {
    const box = event.target;
    if (box !== tapped || event.inputType !== 'deleteContentBackward' || !event.cancelable || box.selectionEnd - box.selectionStart !== box.value.length) return;
    event.preventDefault();
    box.value = box.value.slice(0, -1);
    box.dispatchEvent(new Event('input', { bubbles: true }));
  });
  // The time in a few taps, on the clock where home is. As a plain date and time, moved as if it were UTC, so no zone of the phone's gets in.
  const nowAtHome = box => { const at = new Intl.DateTimeFormat('sv-SE', { timeZone: box.closest('[data-zone]').dataset.zone, dateStyle: 'short', timeStyle: 'short' }).format(Date.now() - ahead); return Date.parse(at.replace(' ', 'T') + 'Z'); };
  const moves = () => {
    for (const when of document.querySelectorAll('.fd .when[data-zone]')) {
      if (when.nextElementSibling?.matches('.moves')) continue;
      const row = Object.assign(document.createElement('div'), { className: 'moves' });
      for (const [by, says, named] of [[-15, '\u221215m', '15 minutes earlier'], [-5, '\u22125m', '5 minutes earlier'], [0, 'Now', 'Now'], [5, '+5m', '5 minutes later'], [15, '+15m', '15 minutes later']]) {
        const press = Object.assign(document.createElement('button'), { type: 'button', className: 'btn', textContent: says });
        press.dataset.move = by;
        press.setAttribute('aria-label', named);
        row.append(press);
      }
      when.after(row);
      still(when);
    }
  };
  // With no time yet there's nothing to move, and moving from now would change the day chosen.
  const still = when => {
    const [day, time] = when.querySelectorAll('input');
    for (const press of when.nextElementSibling.querySelectorAll('button')) press.disabled = press.dataset.move !== '0' && !(day.value && time.value);
  };
  document.addEventListener('input', event => {
    const when = event.target.closest?.('.fd .when[data-zone]');
    if (when?.nextElementSibling?.matches('.moves')) still(when);
  });
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd .moves button');
    if (!press) return;
    const when = press.parentElement.previousElementSibling, [day, time] = when.querySelectorAll('input'), now = nowAtHome(when), by = Number(press.dataset.move);
    const said = Date.parse(`${day.value}T${time.value.slice(0, 5)}Z`), next = new Date(by && Number.isFinite(said) ? Math.min(now, said + by * 60000) : now).toISOString();
    [day.value, time.value] = [next.slice(0, 10), next.slice(11, 16)];
    for (const box of [day, time]) for (const kind of ['input', 'change']) box.dispatchEvent(new Event(kind, { bubbles: true }));
  });
  // How it has changed, or that it's a fever, from where the chart draws it.
  const say = box => {
    const says = box.closest('.field')?.querySelector('.says'), now = number(box);
    if (!says) return;
    let words = '';
    if (box.value.trim() && Number.isFinite(now)) {
      if (box.name === 'temperature_c') {
        if (now >= 30 && now <= 45) words = now >= 38 ? 'Fever. Under 3 months old, see a doctor straight away.' : '';
      } else if (box.dataset.last && now >= box.dataset.least && now <= box.dataset.most) {
        // Without the clothes, as the last one is.
        const worn = box.name === 'weight_kg' ? Number(box.form.querySelector('[name=clothing_grams]:checked')?.value ?? 0) / 1000 : 0;
        const by = now - worn - box.dataset.last, amount = box.name === 'weight_kg' ? Math.round(Math.abs(by) * 1000) : Math.round(Math.abs(by) * 10) / 10;
        words = amount === 0 ? 'The same as last time' : `${amount} ${box.name === 'weight_kg' ? 'g' : 'cm'} ${by > 0 ? 'more' : 'less'} than last time`;
      }
    }
    if (says.textContent !== words) says.textContent = words;
  };
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd .steps button');
    if (!press) return;
    const box = press.parentElement.querySelector('input'), empty = !box.value.trim(), now = number(box);
    if (!empty && !Number.isFinite(now)) return;
    // An empty one starts from what it was, and moves from there.
    const next = empty && box.dataset.from ? Number(box.dataset.from) : (empty ? 0 : now) + press.dataset.by * box.dataset.step;
    box.value = Math.min(Number(box.dataset.most || 9999), Math.max(Number(box.dataset.least || 0), next)).toFixed(places(box));
    box.dispatchEvent(new Event('input', { bubbles: true }));
    box.dispatchEvent(new Event('change', { bubbles: true }));
  });
  for (const kind of ['input', 'change']) document.addEventListener(kind, event => {
    if (event.target.matches?.('.fd input[data-step]')) say(event.target);
    if (event.target.name === 'clothing_grams') { const box = event.target.form.elements.weight_kg; if (box) say(box); }
  });

  const came = () => { ready(); steps(); moves(); arrived(); };
  came();
  document.addEventListener('foyer:page', came);
  // Kept with the page it was in, where it can't be open as it was.
  document.addEventListener('htmx:historyRestore', () => { sheet()?.remove(); came(); });
  document.addEventListener('htmx:afterSettle', e => {
    came();
    // What's just opened, or come back with a mistake, is where to read on from.
    // Unless they're already in it.
    if (e.detail.target?.id === 'log' && !e.detail.target.contains(document.activeElement)) {
      const wrong = e.detail.target.querySelector('[aria-invalid]');
      (wrong ?? e.detail.target.querySelector('h2'))?.focus({ preventScroll: !wrong });
    }
  });
  document.addEventListener('visibilitychange', tick);
  setInterval(tick, 15000);
})();
