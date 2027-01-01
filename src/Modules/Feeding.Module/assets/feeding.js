// Keeps "2h 10m ago" true while a page is open, and shows the latest part of today first. Everything else works without this.
(() => {
  'use strict';
  let ahead = 0; // how far this device's clock is ahead of the server's
  const span = m => m < 60 ? `${m}m` : m % 60 ? `${Math.floor(m / 60)}h ${m % 60}m` : `${m / 60}h`;
  // What someone has moved a feed's start by, in seconds, until it's saved.
  const shifted = clock => Number(clock.closest('[data-shifts]')?.dataset.shift ?? 0);
  const tick = () => {
    for (const t of document.querySelectorAll('.fd time[data-since]')) {
      const typed = t.closest('[data-shifts]') && t.closest('form').elements.breast_minutes?.value.trim();
      const words = span(/^\d+$/.test(typed) ? Number(typed) : Math.max(0, Math.floor(((Date.now() - ahead - Date.parse(t.dateTime)) / 1000 + shifted(t)) / 60)));
      if (t.textContent !== words) t.textContent = words;
    }
    // To the end of the minute, as Household.MinutesUntil has it. At none left it still says to wait, until the server says otherwise (live.js).
    for (const t of document.querySelectorAll('.fd time[data-until]')) {
      const words = span(Math.max(0, Math.ceil((Date.parse(t.dateTime) - Date.now() + ahead) / 60000)));
      if (t.textContent !== words) t.textContent = words;
    }
    lengths();
    // After a while it was only never timed, as Household.StillGoing has it. The link says how many minutes.
    for (const link of document.querySelectorAll('.fd [data-going]')) link.hidden = Date.now() - ahead - Date.parse(link.querySelector('time').dateTime) >= (link.dataset.going || 180) * 60000;
    for (const one of document.querySelectorAll('.fd [data-of]')) {
      const hours = (Date.now() - ahead - Date.parse(one.dataset.of)) / 3600000, band = hours >= one.dataset.red ? 'red' : hours >= one.dataset.amber ? 'amber' : '';
      if ((one.dataset.band ?? '') === band) continue;
      if (band) one.dataset.band = band; else delete one.dataset.band;
      // The time itself is only coloured; its words are the line beside it.
      const words = one.querySelector(':scope > span');
      if (words) words.textContent = band ? `Over ${one.dataset[band]}h` : '';
    }
  };
  // A feed under way counts its seconds, where someone's watching it.
  const clocks = () => {
    for (const t of document.querySelectorAll('.fd time[data-clock]')) {
      const s = Math.max(0, Math.floor((Date.now() - ahead - Date.parse(t.dateTime)) / 1000) + shifted(t)), two = n => String(n).padStart(2, '0');
      t.textContent = `${s >= 3600 ? Math.floor(s / 3600) + ':' : ''}${two(Math.floor(s / 60) % 60)}:${two(s % 60)}`;
    }
    for (const row of document.querySelectorAll('.fd .shifts')) able(row);
  };
  setInterval(clocks, 1000);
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
  };

  // The sheet a form opens in, over any page: from the plus, or a tile. First in the page, so its boxes are found before any of the
  // page's own with the same names, and emptied when it closes.
  let typed = false;
  const sheet = () => document.querySelector('dialog.fd-sheet');
  // Emptied at once: htmx says afterSwap even when nothing is to be swapped, and would open it again.
  const close = () => { sheet()?.querySelector('#log').replaceChildren(); sheet()?.close(); };
  // What's recorded opens in it too, from a list that keeps itself up to date and so shows what was changed. The link stays its page's:
  // that is where it goes in another tab, with no connection, or if the sheet can't be had (waits.js).
  const RECORDED = /^\/feeding\/(timeline\/[a-z]+\/\d+|solids\/sitting\/(food|meal)-\d+)$/;
  const panelled = (link, panel) => { for (const [name, value] of [['hx-get', panel], ['hx-target', '#log'], ['hx-select', 'unset'], ['hx-swap', 'innerHTML']]) link.setAttribute(name, value); };
  const changes = within => {
    for (const link of within.querySelectorAll('.fd[data-version] [data-fresh] a[href^="/feeding/timeline/"], .fd[data-version] [data-fresh] a[href^="/feeding/solids/sitting/"], .fd-sheet a[href^="/feeding/timeline/"], .fd-sheet a[href^="/feeding/solids/sitting/"]')) {
      const to = new URL(link.href);
      if (link.dataset.panel !== undefined || !RECORDED.test(to.pathname)) continue;
      link.dataset.panel = '';
      panelled(link, `${to.pathname}/panel${to.search}`);
      window.htmx?.process(link);
    }
  };
  // A link in the sheet puts something else in it. The first to hear of the press, so that nothing's fetched meanwhile.
  window.addEventListener('click', event => {
    const link = event.target.closest?.('dialog.fd-sheet #log a[href]');
    if (!link || !typed || event.ctrlKey || event.metaKey || event.shiftKey) return;
    if (confirm("Leave this without saving what you've changed?")) { typed = false; return; }
    event.preventDefault();
    event.stopImmediatePropagation();
  }, true);
  const ready = () => {
    const main = document.getElementById('main');
    changes(document);
    if (!main || !document.querySelector('a[data-panel]:is([href^="/feeding/log"], [hx-get])')) return;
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
    panelled(plus, '/feeding/log/panel');
    window.htmx?.process(plus);
  };
  document.addEventListener('click', event => {
    if (!event.target.closest?.('dialog.fd-sheet [data-close]') || event.ctrlKey || event.metaKey || event.shiftKey) return;
    event.preventDefault();
    event.stopPropagation();
    close();
  }, true);
  // What opens over a page is for the child the page is about, whoever another tab has gone on to.
  document.addEventListener('htmx:configRequest', event => {
    const baby = document.querySelector('.fd[data-baby]')?.dataset.baby, { path, verb, parameters } = event.detail;
    if (baby && verb === 'get' && /^\/feeding\/log\/(\w+\/)?panel/.test(path) && !/[?&]baby=/.test(path)) parameters.baby = baby;
  });
  document.addEventListener('htmx:afterSwap', event => {
    if (event.detail.target?.id !== 'log' || !sheet() || !event.detail.target.firstElementChild) return;
    typed = event.detail.requestConfig?.verb === 'post';
    sheet().setAttribute('aria-label', event.detail.target.querySelector('h2')?.textContent ?? 'Log');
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
      const steps = (when.dataset.moves ?? '5,15').split(',').map(Number), long = by => by === 1 ? '1 minute' : `${by} minutes`;
      for (const [by, says, named] of [...steps.map(by => [-by, `\u2212${by}m`, `${long(by)} earlier`]).reverse(), [0, 'Now', 'Now'], ...steps.map(by => [by, `+${by}m`, `${long(by)} later`])]) {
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
        words = amount === 0 ? 'The same as last time' : box.name === 'weight_kg' && amount < 10 ? 'No change' : `${amount} ${box.name === 'weight_kg' ? 'g' : 'cm'} ${by > 0 ? 'more' : 'less'} than last time`;
      }
    }
    if (says.textContent !== words) says.textContent = words;
    says.classList.toggle('lost', / less than last time$/.test(words));
  };
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd .steps button');
    if (!press) return;
    const box = press.parentElement.querySelector('input'), empty = !box.value.trim(), now = number(box);
    if (!empty && !Number.isFinite(now)) return;
    // Of something measured there's no usual figure: nothing is filled in that nobody measured.
    if (empty && !box.dataset.from && box.inputMode === 'decimal') { box.focus(); return; }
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

  // A feed that was started late or left running: its length moved, before it's saved.
  const elapsed = row => (Date.now() - ahead - Date.parse(row.parentElement.querySelector('time[data-clock]').dateTime)) / 1000;
  const able = row => {
    const by = shifted(row), now = elapsed(row) + by;
    for (const press of row.children) {
      const off = press.dataset.shift === 'reset' ? by === 0 : press.dataset.shift === 'zero' ? now < 1 : Number(press.dataset.shift) < 0 && now < 60;
      if (press.getAttribute('aria-disabled') !== String(off)) press.setAttribute('aria-disabled', String(off));
    }
  };
  const shifts = () => {
    for (const going of document.querySelectorAll('.fd [data-shifts]')) {
      if (going.querySelector('.shifts')) continue;
      const row = Object.assign(document.createElement('div'), { className: 'shifts' });
      row.setAttribute('role', 'group');
      row.setAttribute('aria-label', 'Change how long');
      for (const [by, says, named] of [['zero', 'Zero', 'Start again from nothing'], [-5, '\u22125m', '5 minutes less'], [-1, '\u22121m', '1 minute less'], ['reset', 'Reset', 'Back to when it began'], [1, '+1m', '1 minute more'], [5, '+5m', '5 minutes more']]) {
        const press = Object.assign(document.createElement('button'), { type: 'button', className: 'btn', textContent: says });
        press.dataset.shift = by;
        press.setAttribute('aria-label', named);
        row.append(press);
      }
      going.querySelector('.count').after(row);
      able(row);
    }
  };
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd .shifts button');
    if (!press || press.getAttribute('aria-disabled') === 'true') return;
    const row = press.parentElement, going = row.parentElement, box = going.closest('form').elements.breast_minutes, was = Math.max(0, elapsed(row)), by = press.dataset.shift;
    going.dataset.shift = by === 'zero' ? -was : by === 'reset' ? 0 : Math.max(-was, shifted(row) + by * 60);
    // The last thing said is what counts.
    if (box?.value) { box.value = ''; box.dispatchEvent(new Event('input', { bubbles: true })); }
    going.closest('dialog')?.dispatchEvent(new Event('input'));
    clocks();
    tick();
  });
  window.addEventListener('submit', event => {
    // With either button, as minutes typed there would be. None is less than a minute, as on the server.
    const going = event.target.querySelector?.('.fd [data-shifts]'), box = going && event.target.elements.breast_minutes;
    if (box && Number(going.dataset.shift ?? 0) && !box.value.trim()) box.value = Math.max(1, Math.floor((elapsed(going.querySelector('.shifts')) + Number(going.dataset.shift)) / 60));
  }, true);

  // A time on the family's clock, as an instant. Twice, for the nights the clocks change.
  const instant = (zone, local) => {
    const said = Date.parse(local + 'Z'), off = when => Date.parse(new Intl.DateTimeFormat('sv-SE', { timeZone: zone, dateStyle: 'short', timeStyle: 'medium' }).format(when).replace(' ', 'T') + 'Z') - when;
    return Number.isFinite(said) ? said - off(said - off(said)) : NaN;
  };
  const timeOf = when => { const [day, time] = when.querySelectorAll('input'); return day.value && time.value ? instant(when.dataset.zone, `${day.value}T${time.value.slice(0, 5)}:00`) : NaN; };
  const put = (says, words, wrong) => { if (says.textContent !== words) says.textContent = words; says.classList.toggle('wrong', wrong); };
  // How long ago a sleep is said to have begun, and how long one that's over was.
  const lengths = () => {
    // The phone shows a date its own way, which doesn't say that it's today.
    for (const when of document.querySelectorAll('.fd .when[data-zone]')) {
      const on = when.closest('fieldset').querySelector('[data-on]'), day = when.querySelector('input[type=date]')?.value;
      const was = back => new Intl.DateTimeFormat('sv-SE', { timeZone: 'UTC' }).format(Date.parse(new Intl.DateTimeFormat('sv-SE', { timeZone: when.dataset.zone }).format(Date.now() - ahead) + 'T12:00Z') - back * 864e5);
      if (on) put(on, day && day === was(0) ? 'Today' : day && day === was(1) ? 'Yesterday' : '', false);
      // Folded away, it's still said.
      const at = when.closest('details')?.querySelector('summary [data-at]'), time = when.querySelector('input[type=time]')?.value;
      if (at && time) put(at, time, false);
    }
    for (const says of document.querySelectorAll('.fd [data-ago]')) {
      const ago = Math.floor((Date.now() - ahead - timeOf(says.closest('fieldset').querySelector('.when'))) / 60000);
      put(says, Number.isNaN(ago) ? '' : ago < -1 ? 'That is later than now.' : ago < 1 ? 'Starting now' : `Back-timed ${span(ago)}`, ago < -1);
    }
    for (const says of document.querySelectorAll('.fd [data-length]')) {
      const [from, to] = [...says.closest('form').querySelectorAll('.when')].map(timeOf), long = Math.round((to - from) / 60000);
      put(says, Number.isNaN(long) ? '' : long > 0 ? `Length ${span(long)}` : 'It ends before it starts. Change either time before saving.', long <= 0);
    }
  };
  // Which meal it is by the time, lit as the time is moved, until someone says otherwise. The server goes by the same hours.
  const mealtime = () => {
    for (const auto of document.querySelectorAll('.fd form [name=meal_by_time]')) {
      const meals = [...auto.form.querySelectorAll('[name=meal_of_day]')], none = meals.find(one => one.value === '0'), [hours, minutes] = (auto.form.elements.time?.value || 'none').split(':').map(Number), at = hours * 60 + minutes;
      if (none.checked) auto.value = 'true';
      if (auto.value !== 'true' || Number.isNaN(at)) continue;
      // Breakfast, lunch, a snack, or else dinner.
      const [breakfast, lunch, snack] = (auto.dataset.ends ?? '600,840,1020').split(',').map(Number), by = at < breakfast ? '1' : at < lunch ? '2' : at < snack ? '4' : '3';
      none.closest('label').hidden = true;
      for (const one of meals) one.checked = one.value === by;
    }
  };
  document.addEventListener('change', event => { if (event.target.matches?.('.fd [name=meal_of_day]')) { const auto = event.target.form.elements.meal_by_time; if (auto) auto.value = ''; } });
  for (const kind of ['input', 'change']) document.addEventListener(kind, event => {
    if (event.target.name === 'breast_minutes') tick();
    if (!event.target.matches?.('.fd .when input')) return;
    lengths();
    mealtime();
  });
  document.addEventListener('feeding:timed', () => { lengths(); mealtime(); });

  // The guide's own amount, in a press. It's for one feed, so what's in the other bottle is taken off, and nothing's offered once that's all of it.
  const suggests = () => {
    for (const guide of document.querySelectorAll('.fd [data-suggest]')) {
      const box = guide.closest('.field').querySelector('input'), other = box.form.elements[box.name === 'ebm_ml' ? 'formula' : 'ebm'];
      const left = guide.dataset.suggest - (other?.checked ? Number(box.form.elements[`${other.name}_ml`].value) || 0 : 0);
      let press = guide.querySelector('.suggest');
      if (!press) guide.append(press = Object.assign(document.createElement('button'), { type: 'button', className: 'btn suggest' }));
      press.dataset.ml = left;
      press.textContent = `Suggest ${left} mL`;
      press.hidden = left <= 0;
    }
  };
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd .suggest');
    if (!press) return;
    const box = press.closest('.field').querySelector('input');
    box.value = press.dataset.ml;
    for (const kind of ['input', 'change']) box.dispatchEvent(new Event(kind, { bubbles: true }));
  });
  for (const kind of ['input', 'change']) document.addEventListener(kind, event => { if (['ebm', 'formula', 'ebm_ml', 'formula_ml'].includes(event.target.name)) suggests(); });

  // How many kinds one feed is of. Only more than one needs saying on the button.
  const kinds = () => {
    for (const first of document.querySelectorAll('.fd form [name=breast]')) {
      const on = ['breast', 'ebm', 'formula', 'other'].filter(name => first.form.elements[name]?.checked).length, legend = first.closest('fieldset').querySelector('legend'), save = first.form.querySelector('.btns .btn.p');
      // The food form's milk line keeps its own words.
      if (first.form.elements._handler?.value !== 'log-feed' && !first.form.elements.breast_minutes && first.form.elements.food_ids) continue;
      legend.textContent = on ? `What \u00b7 ${on} selected` : 'What';
      // One that's changed still says so, and one that names the child goes on naming them.
      if (save) { save.dataset.was ??= save.textContent; save.textContent = on > 1 && !/changes| for /.test(save.dataset.was) ? 'Save combo feed' : save.dataset.was; }
    }
  };
  document.addEventListener('change', event => { if (['breast', 'ebm', 'formula', 'other'].includes(event.target.name)) kinds(); });

  // Where others are offered, Save says everyone it saves for, as they're ticked: by name to three, as long as that's one line, and then how many.
  const everyone = () => {
    for (const save of document.querySelectorAll('button[data-everyone]')) {
      const form = save.form;
      // Milk is only the form's own child's: by itself, it's saved for nobody else, whoever's ticked.
      const eaten = form.querySelector('[name=food_ids]:checked, [name=meal_ids]:checked') || [...form.querySelectorAll('[name^=new_food]')].some(box => box.value.trim());
      const milk = ['breast', 'ebm', 'formula', 'other'].some(name => form.elements[name]?.checked);
      const also = !eaten && milk ? [] : [...form.querySelectorAll('[name=also_for_ids]:checked')];
      const names = [form.elements.baby?.dataset.name, ...also.map(one => one.dataset.name)].filter(Boolean);
      if (!names.length) continue;
      const say = words => { save.textContent = `${save.dataset.everyone} ${words}`; };
      say(names.length > 3 ? `${names.length} children` : names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}` : names[0]);
      const text = document.createRange();
      text.selectNodeContents(save);
      if (names.length > 1 && (new Set([...text.getClientRects()].map(line => Math.round(line.top))).size > 1 || save.scrollWidth > save.clientWidth)) say(`${names.length} children`);
    }
  };
  // After whatever else the press does: a food is taken out by a button of its own.
  for (const kind of ['input', 'change', 'click']) document.addEventListener(kind, event => { if (event.target.closest?.('form')?.querySelector('button[data-everyone]')) setTimeout(everyone); });
  window.addEventListener('resize', everyone);

  // What's being measured is chosen first, so that Save is in sight. What isn't shown isn't sent. A temperature goes by itself.
  const only = (form, on) => {
    for (const one of form.querySelectorAll('[data-measure]')) {
      const box = one.querySelector('input'), is = on.includes(box.name);
      one.hidden = !is;
      for (const each of one.querySelectorAll('input')) each.disabled = !is;
      form.querySelector(`[data-pick="${box.name}"]`).setAttribute('aria-pressed', String(is));
    }
    // What Save saves.
    const save = form.querySelector('.saves');
    // Where it names the child, it goes on naming them.
    if (save && !/ for /.test(save.textContent)) save.textContent = on.length > 1 ? 'Save measurements' : { weight_kg: 'Save weight', length_cm: 'Save length', head_cm: 'Save head', temperature_c: 'Save temperature' }[on[0]];
  };
  // A figure in any box of it, such as the room's beside a temperature.
  const holds = one => [...one.querySelectorAll('input[inputmode]')].some(box => box.value.trim());
  const measures = () => {
    for (const hint of document.querySelectorAll('.fd form [data-measures]')) {
      const form = hint.closest('form'), all = [...form.querySelectorAll('[data-measure]')], row = Object.assign(document.createElement('div'), { className: 'seg tight measures' });
      row.setAttribute('role', 'group');
      row.setAttribute('aria-label', 'What was measured');
      for (const one of all) {
        const press = Object.assign(document.createElement('button'), { type: 'button', innerHTML: '<svg class="i" viewBox="0 0 24 24" aria-hidden="true"><path d="m5 12.5 4.5 4.5L19 7.5" /></svg>' });
        press.append(one.dataset.measure);
        if (one.dataset.measure === 'Temp') press.setAttribute('aria-label', 'Temperature');
        press.dataset.pick = one.querySelector('input').name;
        row.append(press);
      }
      hint.replaceWith(row);
      const say = Object.assign(document.createElement('p'), { className: 'n measures-say' });
      say.setAttribute('role', 'status');
      row.after(say);
      const filled = all.filter(one => holds(one) || one.querySelector('input').getAttribute('aria-invalid')).map(one => one.querySelector('input').name);
      only(form, filled.length ? filled : ['weight_kg']);
    }
  };
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd [data-pick]');
    if (!press) return;
    const form = press.closest('form'), name = press.dataset.pick, was = [...form.querySelectorAll('[data-pick][aria-pressed=true]')].map(one => one.dataset.pick);
    const say = form.querySelector('.measures-say'), filled = was.filter(one => holds(form.elements[one].closest('[data-measure]')));
    say.textContent = '';
    if (was.includes(name) && was.length > 1 && filled.includes(name)) { say.textContent = "Clear the figure first, or it wouldn't be recorded."; return; }
    if (was.includes(name)) { if (was.length > 1) only(form, was.filter(one => one !== name)); return; }
    // Nothing typed is put away where it wouldn't be sent.
    if (name === 'temperature_c' ? filled.length : filled.includes('temperature_c')) { say.textContent = `A temperature is recorded by itself. Save or clear ${name === 'temperature_c' ? 'the rest' : 'it'} first.`; return; }
    only(form, name === 'temperature_c' ? [name] : [...was.filter(one => one !== 'temperature_c'), name]);
  });

  // The other parent may press Awake first: what's offered here then isn't what's so. What's being filled in is only told.
  document.addEventListener('input', event => { const now = event.target.closest?.('.fd [data-sleeping]'); if (now) now.dataset.typed = 'yes'; });
  // What was sent from here may have been saved though its answer was lost, so whoever did it isn't said to be someone else.
  document.addEventListener('submit', event => { const now = event.target.closest?.('.fd [data-sleeping]'); if (now) now.dataset.sent = 'yes'; }, true);
  const slept = async () => {
    const now = document.querySelector('.fd [data-sleeping]'), quiet = () => now.isConnected && !now.querySelector('.htmx-request') && !window.foyer?.waiting().some(change => change.url.includes('/log/sleep'));
    if (now && window.foyer?.waiting().some(change => change.url.includes('/log/sleep'))) now.dataset.sent = 'yes';
    if (!now || !quiet()) return;
    try {
      // For the child this form is about: another tab may have gone on to another since.
      const theirs = part => part.querySelector('[name=baby]')?.value ?? '', baby = theirs(now);
      const answer = await fetch(`/feeding/log/sleep/panel${baby && `?baby=${baby}`}`, { cache: 'no-store', headers: { 'HX-Request': 'true', 'X-Foyer-Live': '1' } });
      if (!answer.ok || answer.redirected) return;
      const fresh = new DOMParser().parseFromString(await answer.text(), 'text/html').querySelector('[data-sleeping]');
      if (!fresh || theirs(fresh) !== baby || !quiet()) return;
      const says = now.parentElement.querySelector('.sleep-says');
      if (fresh.dataset.sleeping === now.dataset.sleeping) {
        // It was told of something that's since been put back.
        if (now.dataset.told) { says.textContent = ''; delete now.dataset.told; }
        return;
      }
      const ended = fresh.dataset.sleeping === '0', next = document.importNode(fresh, true);
      says.textContent = now.dataset.sent ? (ended ? 'The sleep has ended.' : 'A sleep is under way.') : ended ? 'The sleep was ended elsewhere.' : 'A sleep was started elsewhere.';
      now.dataset.told = 'yes';
      // A phone's picker closes when the box it was opened from goes. It's looked at again once they leave it.
      if (now.dataset.typed || now.contains(document.activeElement) && document.activeElement.matches('input, select, textarea')) return;
      now.replaceWith(next);
      // Its button isn't the one a finger on its way down was for.
      for (const press of next.querySelectorAll('.btn.p')) { press.setAttribute('aria-disabled', 'true'); setTimeout(() => press.removeAttribute('aria-disabled'), window.feedingWait('rest')); }
      window.htmx?.process(next);
      came();
      clocks();
    } catch { /* no connection: Save says so */ }
  };
  document.addEventListener('feeding:heard', slept);
  document.addEventListener('focusout', event => { if (event.target.closest?.('.fd [data-sleeping][data-told]:not([data-typed])')) setTimeout(slept); });

  // "Record it anyway" comes up by Save, or under it. A second tap, or a key still down from the first, was for Save and is no yes.
  const seen = new WeakMap(), asks = el => el.matches?.('[data-asks]');
  let pressed = null;
  const asked = () => {
    for (const box of document.querySelectorAll('[data-asks]')) {
      if (seen.has(box)) continue;
      seen.set(box, performance.now());
      // Once the reason has been put in the middle: in large text it can push its box under the tabs.
      requestAnimationFrame(() => setTimeout(() => (box.closest('label') ?? box).scrollIntoView({ block: 'nearest' })));
    }
  };
  document.addEventListener('click', event => {
    if (!asks(event.target) || performance.now() - seen.get(event.target) > window.feedingWait('rest')) return;
    event.preventDefault();
    // It took the focus all the same, and the next Space with it.
    event.target.form?.querySelector('[data-land]')?.focus({ preventScroll: true });
  }, true);
  for (const kind of ['keydown', 'keyup']) document.addEventListener(kind, event => {
    if (kind === 'keydown' && !event.repeat) pressed = event.target;
    if (event.key === ' ' && asks(event.target) && pressed !== event.target) event.preventDefault();
  }, true);

  // Where someone was in a list, for when what they opened from it has been saved or deleted, or that undone: the address then says what was done.
  // What was typed to find one is as it was, too. Without this script it's the same list, from its top.
  const LISTS = /^\/feeding\/(foods|timeline|today|solids|sleep|observations|events|medicines)$/;
  const range = () => { const says = new URLSearchParams(location.search); return `${says.get('from') ?? ''} ${says.get('day') ?? ''}`; };
  document.addEventListener('click', () => {
    if (!LISTS.test(location.pathname)) return;
    const place = { path: location.pathname, range: range(), top: window.feedingScrolls()?.scrollTop ?? 0, find: document.querySelector('.fd.finds > .sift input')?.value ?? '' };
    try { sessionStorage.setItem('feeding-place', JSON.stringify(place)); } catch { /* Then it begins at the top. */ }
  }, true);
  const back = () => {
    if (!LISTS.test(location.pathname) || !new URLSearchParams(location.search).has('done') || document.querySelector('#main [data-land]')) return;
    let was = null;
    try { was = JSON.parse(sessionStorage.getItem('feeding-place')); } catch { /* As above. */ }
    if (was?.path !== location.pathname || was.range !== range()) return;
    // After the shell has gone to the top.
    requestAnimationFrame(() => {
      const find = document.querySelector('.fd.finds > .sift input');
      if (find && was.find) { find.value = was.find; find.dispatchEvent(new Event('input', { bubbles: true })); }
      if (!was.top) return;
      window.feedingScrolls().scrollTop = was.top;
      // What was done, and its Undo, are at the top of the page: they come along until someone reads on.
      const done = document.querySelector('.wrap.fd > div.done'), box = window.feedingScrolls(), from = box.scrollTop;
      if (!done) return;
      done.classList.add('stays');
      const on = () => { if (Math.abs(box.scrollTop - from) < 300) return; done.classList.remove('stays'); box.removeEventListener('scroll', on); };
      box.addEventListener('scroll', on, { passive: true });
    });
  };

  const came = () => { asked(); ready(); measures(); steps(); moves(); shifts(); suggests(); mealtime(); kinds(); everyone(); arrived(); };
  came();
  back();
  document.addEventListener('foyer:page', () => { came(); back(); });
  document.addEventListener('feeding:fresh', () => changes(document));
  // Kept with the page it was in, where it can't be open as it was.
  document.addEventListener('htmx:historyRestore', () => { sheet()?.remove(); came(); });
  document.addEventListener('htmx:afterSettle', e => {
    came();
    // The question and its box both: focus alone goes no further than the first of them.
    if (e.detail.target?.id === 'log') e.detail.target.querySelector('[data-land]')?.scrollIntoView({ block: 'center' });
    // What's just opened, or come back with a mistake, is where to read on from.
    // Unless they're already in it.
    if (e.detail.target?.id === 'log' && !e.detail.target.contains(document.activeElement)) {
      const wrong = e.detail.target.querySelector('[aria-invalid]');
      (wrong ?? e.detail.target.querySelector('h2'))?.focus({ preventScroll: !wrong });
    }
  });
  document.addEventListener('visibilitychange', tick);
  const again = () => setTimeout(() => { again(); tick(); }, window.feedingWait('ages'));
  again();
})();
