// Logging with no connection. The shell's js/offline.js keeps the forms and sends them later; this says which can wait, puts the
// time right on a page that was saved earlier, and shows on today and beside the medicines what hasn't been sent yet.
(() => {
  'use strict';
  const LOG = /^\/feeding\/log\/(feed|nappy|sleep|dose|measurement|event|solids|reaction)$/;
  // What isn't shown isn't sent.
  const value = (form, name) => (form.elements[name]?.disabled ? '' : form.elements[name]?.value ?? '');
  const zone = () => document.querySelector('.fd[data-zone]')?.dataset.zone;
  const MEASURES = [['weight_kg', 'kg'], ['length_cm', 'cm'], ['head_cm', 'cm'], ['temperature_c', '°C']];
  // "2026-12-27 03:10" where home is.
  const at = when => new Intl.DateTimeFormat('sv-SE', { timeZone: zone(), dateStyle: 'short', timeStyle: 'short' }).format(when);
  const time = when => at(when).slice(11);

  const news = form => [...form.querySelectorAll('[name^=new_food]')].map(box => box.value.trim()).filter(Boolean);
  // With several children, whose comes first: the bar that lists these is over every child's pages.
  const label = form => {
    const names = [form.elements.baby?.dataset.name, ...[...form.querySelectorAll('[name=also_for_ids]:checked')].map(one => one.dataset.name)].filter(Boolean);
    return (names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}: ` : names.length ? names[0] + ': ' : '') + what(form);
  };
  // The milks ticked on a feed, or on the milk line under the food, each with its amount.
  const milks = form => [['breast', 'Breast', ''], ['ebm', 'EBM', 'ebm_ml'], ['formula', 'Formula', 'formula_ml'], ['other', form.elements.other_milk_food_id?.selectedOptions[0].textContent ?? 'Other milk', 'other_milk_ml']]
    .filter(([name]) => form.elements[name]?.checked)
    .map(([, words, amount]) => { const ml = amount && value(form, amount); return ml ? `${words} ${ml} mL` : words; });

  const what = form => {
    const kind = LOG.exec(form.getAttribute('action'))[1], when = value(form, 'time');
    switch (value(form, '_handler')) {
      case 'log-end': return `Awake at ${time(new Date())}`;
      case 'log-start': return `Asleep from ${when}`;
      case 'log-past': return `Sleep ${value(form, 'start_time')} to ${value(form, 'end_time')}`;
    }
    if (kind === 'dose') return `${form.querySelector('[name=medicine_id]:checked')?.closest('label').querySelector('strong').textContent ?? 'Medicine'} ${when}`;
    if (kind === 'solids') return `${[...form.querySelectorAll('[name=food_ids]:checked, [name=meal_ids]:checked')].map(one => one.closest('label').querySelector('.name').textContent).concat(news(form), milks(form)).join(', ')} ${when}`;
    if (kind === 'reaction') return `Reaction: ${value(form, 'description').trim()} ${when}`;
    if (kind === 'event') return `${value(form, 'title').trim()} ${when}`;
    if (kind === 'measurement') return `${MEASURES.map(([name, unit]) => [value(form, name).replace(unit, '').trim(), unit]).filter(([figure]) => figure).map(measure => measure.join(' ')).join(', ')} ${when}`;
    if (kind === 'nappy') return `Nappy ${when}`;
    const had = milks(form);
    return `Feed ${when}, ${[...had, ...(form.elements.vitamin_d?.checked ? ['Vitamin D'] : [])].join(' and ')}`;
  };

  const shown = box => box.getClientRects().length > 0;

  // With several children, each one's pages are kept apart (worker.js), beside those of no child in particular, which are of whoever was
  // looked at last when they were kept. To the page of this one; else, when it's a form, to nothing rather than another child's.
  const CHILDREN = 'feeding.children';
  const whose = part => (part?.closest('form')?.elements.baby ?? document.querySelector('#main form [name=baby][data-name]'))?.value ?? document.querySelector('#main [data-baby]')?.dataset.baby;
  const several = () => !!(document.querySelector('#main [data-children]') ?? document.querySelector('#main form [name=baby][data-name]'));
  const goTo = async (address, baby) => {
    const to = new URL(address, location.href);
    if (!baby || !several() || to.searchParams.has('baby')) { location.assign(to); return; }
    const plain = to.href, path = to.pathname;
    to.searchParams.set('baby', baby);
    try {
      const pages = await foyer.pages(), its = await pages.match(`${path}?baby=${baby}`), any = its ? '' : await (await pages.match(path))?.text() ?? '';
      if (!its && any && new RegExp(`name="baby" value="${Number(baby)}"|data-baby="${Number(baby)}"`).test(any)) { location.assign(plain); return; }
    } catch { /* said to be offline, by its own address */ }
    location.assign(to);
  };

  // What would certainly be refused. Later is too late to put it right.
  const mistake = form => {
    const ticked = names => names.some(name => form.elements[name]?.checked);
    if (value(form, '_handler') === 'log-feed' && !ticked(['breast', 'ebm', 'formula', 'other'])) return [form.elements.breast, 'Choose what it was.'];
    if (value(form, '_handler') === 'log-nappy') {
      // The basic form has two ticks, the full one a size for each.
      if (form.elements.basic) { if (!ticked(['had_wet', 'had_dirty'])) return [form.elements.had_wet, 'Say whether it was wet or a poo.']; }
      else if (!Number(value(form, 'wet')) && !Number(value(form, 'dirty'))) return [form.elements.wet[0], 'Say whether it was wet or dirty.'];
    }
    if (value(form, '_handler') === 'log-dose' && !value(form, 'medicine_id')) return [form.querySelector('[name=medicine_id]'), 'Choose a medicine.'];
    if (value(form, '_handler') === 'log-solids' && !form.querySelector('[name=food_ids]:checked, [name=meal_ids]:checked') && news(form).length === 0) return [form.elements.new_food, 'Choose what was eaten.'];
    if (value(form, '_handler') === 'log-reaction' && !value(form, 'description').trim()) return [form.elements.description, 'Say what you saw.'];
    if (value(form, '_handler') === 'log-reaction' && !value(form, 'severity')) return [form.querySelector('[name=severity]'), 'Say how bad it was.'];
    if (value(form, '_handler') === 'log-event' && !value(form, 'title').trim()) return [form.elements.title, 'Say what happened.'];
    if (value(form, '_handler') === 'log-measurement') {
      const filled = MEASURES.map(([name]) => name).filter(name => value(form, name).trim());
      if (value(form, 'room_temperature_c').trim() && !filled.includes('temperature_c')) return [form.elements.temperature_c, "Enter the baby's temperature too, or clear the room's."];
      if (filled.length === 0) return [form.elements[MEASURES.map(([name]) => name).find(name => !form.elements[name].disabled)], 'Enter what was measured.'];
      if (filled.length > 1 && filled.includes('temperature_c')) return [form.elements.temperature_c, 'Record a temperature on its own.'];
      for (const [name, unit] of MEASURES) {
        const box = form.elements[name], figure = Number(box.value.trim().replace(/(kg|cm|°c)$/i, '').trim().replace(',', '.'));
        if (filled.includes(name) && !(figure >= Number(box.dataset.least) && figure <= Number(box.dataset.most))) return [box, `Use ${box.dataset.least} to ${box.dataset.most} ${unit}.`];
      }
    }
    if (value(form, 'room_temperature_c').trim() && value(form, 'temperature_c').trim()) {
      const box = form.elements.room_temperature_c, figure = Number(box.value.trim().replace(/°c$/i, '').trim().replace(',', '.'));
      if (!(figure >= Number(box.dataset.least) && figure <= Number(box.dataset.most))) return [box, `Use ${box.dataset.least} to ${box.dataset.most} °C.`];
    }
    for (const box of form.querySelectorAll('input[type=date], input[type=time]')) if (!box.value) return [box, 'Enter a date and a time.'];
    for (const box of form.querySelectorAll('input[inputmode=numeric]')) if (shown(box) && box.value.trim() && !/^\d+$/.test(box.value.trim())) return [box, 'Enter a whole number.'];
    if (value(form, '_handler') === 'log-past' && `${value(form, 'start_date')} ${value(form, 'start_time')}` >= `${value(form, 'end_date')} ${value(form, 'end_time')}`) return [form.elements.end_time, 'It has to end after it started.'];
    return null;
  };

  // Before the shell's own listener, which takes what the form holds.
  let sent = null, then = null;
  // On to the reaction, with what's just been kept. Not by "date": a page asked for with one isn't shown from what was kept (worker.js).
  const reaction = form => {
    const to = new URLSearchParams({ after: 'kept', eaten: `${value(form, 'date')}T${value(form, 'time')}` });
    for (const food of new Set([...form.querySelectorAll('[name=food_ids]:checked, [name=meal_ids]:checked')].flatMap(one => one.name === 'food_ids' ? one.value : one.closest('label').dataset.holds.split(',')))) if (food) to.append('food', food);
    for (const name of news(form)) to.append('new', name);
    return `/feeding/log/reaction?${to}`;
  };
  window.addEventListener('submit', event => {
    const form = event.target;
    if (!(form instanceof HTMLFormElement) || !LOG.test(form.getAttribute('action') ?? '')) return;
    sent = form;
    then = event.submitter?.name === 'then' ? reaction(form) : null;
    for (const name of ['ended', 'pressed']) if (form.elements[name]) form.elements[name].value = new Date().toISOString();
    const wrong = foyer.offline() && mistake(form);
    if (!wrong) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    wrong[0].setCustomValidity(wrong[1]);
    // Folded away, a box can't be pointed at.
    for (let fold = wrong[0].closest('details'); fold; fold = fold.parentElement.closest('details')) fold.open = true;
    wrong[0].reportValidity();
    form.addEventListener('input', () => wrong[0].setCustomValidity(''), { once: true });
  }, true);

  foyer.canWait([{
    url: LOG, label,
    show: form => {
      // Also called for a form on a page just opened, about something kept earlier.
      if (form !== sent) return;
      sent = null;
      if (then) { goTo(then, whose(form)); return; }
      const panel = form.closest('#log');
      if (!panel) { goTo('/feeding/today', whose(form)); return; }
      document.dispatchEvent(new CustomEvent('feeding:kept'));
      // Noted now: the signal may be back before another page is opened.
      setTimeout(() => { waiting(); late(); });
    },
  }]);

  // Doses sent from here once there was a connection. Each is recorded whatever it was, and then said if it was early or over the most.
  // Only their ids are kept, over the reload that follows, until they've been read.
  const SENT = 'feeding.doses';
  const late = async () => {
    const queued = foyer.waiting().filter(change => LOG.exec(change.url)?.[1] === 'dose' || foyer.field(change, 'vitamin_d') === 'true').map(change => foyer.field(change, 'client_id'));
    const ids = [...new Set([...JSON.parse(foyer.session.getItem(SENT) ?? '[]'), ...queued])];
    if (ids.length === 0) return;
    foyer.session.setItem(SENT, JSON.stringify(ids));
    const gone = ids.filter(id => !queued.includes(id));
    if (gone.length === 0 || foyer.offline()) return;
    try {
      const answer = await fetch(`/feeding/doses/late?${gone.map(id => `id=${id}`).join('&')}`, { cache: 'no-store', signal: AbortSignal.timeout(8000), headers: { 'HX-Request': 'true', 'X-Foyer-Live': '1' } });
      if (!answer.ok || answer.redirected || !answer.headers.has('X-Foyer')) return;
      const said = [...new DOMParser().parseFromString(await answer.text(), 'text/html').querySelectorAll('p')].map(p => p.textContent);
      const read = () => foyer.session.setItem(SENT, JSON.stringify(JSON.parse(foyer.session.getItem(SENT) ?? '[]').filter(id => !gone.includes(id))));
      document.getElementById('late-doses')?.remove();
      if (said.length === 0) { read(); return; }
      const box = Object.assign(document.createElement('div'), { id: 'late-doses', className: 'fd late' });
      box.setAttribute('role', 'alert');
      for (const words of said) box.append(Object.assign(document.createElement('p'), { textContent: words }));
      const ok = Object.assign(document.createElement('button'), { type: 'button', className: 'btn', textContent: 'OK' });
      ok.addEventListener('click', () => { read(); box.remove(); });
      box.append(ok);
      document.getElementById('sync-bar')?.after(box);
    } catch { /* asked again on the next page */ }
  };

  // Whether something kept is for the child this part of the page is about. One kept before forms said so is for the only one there was.
  const same = (change, part) => { const its = foyer.field(change, 'baby'), here = part.closest('form')?.elements.baby?.value ?? part.closest('[data-baby]')?.dataset.baby; return !its || !here || its === here || change.fields.some(([name, value]) => name === 'also_for_ids' && value === here); };

  let unanswered = false;
  document.addEventListener('feeding:states', event => { unanswered = !event.detail.asked; waiting(); });

  // Asleep or awake as this phone has it, though the page was kept before that was pressed.
  const formOf = handler => document.querySelector(`.fd form:has(input[name=_handler][value=${handler}])`);
  const slept = () => {
    const last = foyer.waiting().filter(change => LOG.exec(change.url)?.[1] === 'sleep' && /^log-(start|end)$/.test(foyer.field(change, '_handler')) && [...document.querySelectorAll('.fd form [name=baby]')].every(box => same(change, box))).pop();
    if (last) turned(last);
    willWake(last);
  };

  const turned = last => {
    const start = foyer.field(last, '_handler') === 'log-start', want = start ? 'log-end' : 'log-start';
    if (!formOf(want)) {
      const other = document.querySelector(`template[data-sleep="${want}"]`);
      if (!other) return;
      formOf(start ? 'log-start' : 'log-end')?.replaceWith(other.content.cloneNode(true));
    }
    const form = formOf(want);
    if (!start || !form) return;
    form.elements.sleep_id.value = '';
    form.elements.start_client.value = foyer.field(last, 'client_id');
    form.querySelector('.count')?.remove();
    form.querySelector('.btn.p').textContent = 'Awake now';
    form.querySelector('.lead').textContent = `Asleep since ${foyer.field(last, 'time')}, kept on this phone`;
  };

  // A feed or nappy logged as it was had ends the sleep it was in when it's sent, as it does with a signal. The first does, and Awake now has the last word.
  const willWake = last => {
    const form = formOf('log-end'), since = form?.querySelector('[data-clock]')?.dateTime, kept = foyer.waiting();
    if (!form || form.querySelector('.will-wake')) return;
    const began = last ? `${foyer.field(last, 'date')} ${foyer.field(last, 'time')}` : since && at(new Date(since));
    const wakes = began && kept.slice(last ? kept.findIndex(change => foyer.field(change, 'client_id') === foyer.field(last, 'client_id')) + 1 : 0).find(change => {
      const had = `${foyer.field(change, 'date')} ${foyer.field(change, 'time')}`, pressed = foyer.field(change, 'pressed');
      return ['feed', 'nappy'].includes(LOG.exec(change.url)?.[1]) && same(change, form) && pressed && had > began && had >= at(new Date(Date.parse(pressed) - 300_000));
    });
    if (!wakes) return;
    form.querySelector('.going').after(Object.assign(document.createElement('p'), {
      className: 'n will-wake',
      textContent: `The ${LOG.exec(wakes.url)[1]} kept on this phone ends this sleep at ${foyer.field(wakes, 'time')} when it's sent. If they slept on, press Awake now when they wake.`,
    }));
  };

  // Back shows a form as it was when it was sent. What's saved from it now is another record.
  const renew = () => { for (const box of document.querySelectorAll('.fd form [name=client_id]')) if (LOG.test(box.form.getAttribute('action') ?? '')) box.value = crypto.randomUUID(); };
  window.addEventListener('pageshow', event => { if (event.persisted || performance.getEntriesByType('navigation')[0]?.type === 'back_forward') renew(); });
  document.addEventListener('htmx:historyRestore', renew);

  const waiting = () => {
    const mine = foyer.waiting().filter(change => LOG.test(change.url)), today = document.getElementById('today');
    // Only this child's, or a dose the other had would be taken for theirs. The bar has them all.
    const theirs = today ? mine.filter(change => same(change, today)) : [];
    today?.querySelector('.waits')?.remove();
    if (theirs.length > 0) {
      const box = document.createElement('div'), list = document.createElement('ul');
      box.className = 'waits';
      box.setAttribute('role', 'status');
      box.append(Object.assign(document.createElement('p'), { textContent: 'Kept on this phone, not sent yet' }), list);
      for (const change of theirs) list.append(Object.assign(document.createElement('li'), { textContent: change.label }));
      today.querySelector('.head').prepend(box);
    }

    const [date] = at(new Date()).split(' '), vitaminD = document.querySelector('[data-vitamin-d]');
    if (vitaminD && mine.some(change => same(change, vitaminD) && foyer.field(change, 'vitamin_d') === 'true' && foyer.field(change, 'date') === date)) vitaminD.textContent = 'Given, not sent yet';

    for (const state of document.querySelectorAll('[data-medicine]')) {
      const dosed = state.querySelector('.dosed');
      const words = state.querySelector('span'), given = mine.filter(change => same(change, state) && foyer.field(change, 'medicine_id') === state.dataset.medicine).pop();
      if (given) {
        dosed?.remove();
        words.textContent = `Given at ${foyer.field(given, 'time')} on this phone. Check how long to wait before giving more.`;
        // Not a tick beside it.
        state.querySelector('svg')?.remove();
      } else if (((foyer.saved && foyer.offline()) || unanswered) && words && !state.dataset.asOf) {
        state.dataset.asOf = state.dataset.at;
        dosed?.remove();
        words.textContent = `As of ${time(new Date(state.dataset.at))}: ${words.textContent[0].toLowerCase()}${words.textContent.slice(1)}. A dose given since may not show.`;
      }
    }
  };

  // A reaction to a meal that's still on this phone: when that was, and what was in it that the list doesn't have yet.
  const after = () => {
    const asked = new URLSearchParams(location.search), form = formOf('log-reaction'), [date, clock] = (asked.get('eaten') ?? '').split('T');
    if (asked.get('after') !== 'kept' || !form || form.closest('#log') || !clock) return;
    [form.elements.date.value, form.elements.time.value] = [date, clock];
    if (document.querySelector('.fd .kept-meal')) return;
    const added = asked.getAll('new'), says = Object.assign(document.createElement('p'), { className: 'done kept-meal', textContent: `The meal is kept on this phone. Now the reaction to it.${added.length ? ` ${added.join(', ')} can't be chosen until it's sent, so say so in the notes.` : ''}` });
    says.setAttribute('role', 'status');
    form.before(says);
  };

  // A page kept while there was one child says nothing of whose it is, and by now there may be another it could be taken for. Who there are
  // is known from the last page that came from Foyer itself.
  const named = () => {
    const says = document.querySelector('#main [data-children]'), its = document.querySelector('#main > .wrap.fd, #main > .fd-strip .wrap.fd');
    if (!foyer.saved || !foyer.offline()) {
      if (says) foyer.store.setItem(CHILDREN, says.dataset.children);
      else if (its?.matches('[data-baby]')) foyer.store.removeItem(CHILDREN);
      return;
    }
    const known = JSON.parse(foyer.store.getItem(CHILDREN) ?? 'null'), baby = its?.dataset.baby ?? its?.querySelector('form [name=baby]')?.value;
    if (says || !known || !baby) return;
    const name = known[baby], p = Object.assign(document.createElement('p'), { className: name ? 'lead' : 'wrong', textContent: name ?? "This was kept before there was more than one child, and can't say whose it is. Open it again when there's a connection." });
    if (!name) { its.replaceChildren(p); return; }
    p.dataset.children = JSON.stringify(known);
    (its.querySelector('.head') ?? its).append(p);
    for (const box of its.querySelectorAll('form [name=baby]')) if (known[box.value]) box.dataset.name = known[box.value];
  };

  foyer.onPage(() => {
    named();
    waiting();
    late();
    after();
    // A form still open when the signal came back holds what was typed, and its answers are the server's own.
    if (!foyer.saved || !foyer.offline()) return;
    slept();
    const vitaminD = document.getElementById('vitamin-d-now');
    if (vitaminD) {
      const given = foyer.waiting().some(change => LOG.test(change.url) && foyer.field(change, 'vitamin_d') === 'true' && foyer.field(change, 'date') === at(new Date()).slice(0, 10)), kept = at(new Date(foyer.saved));
      vitaminD.textContent = given ? 'Already given today, on this phone' : kept.slice(0, 10) !== at(new Date()).slice(0, 10) ? "With no connection, it can't be said if it's been given today" : vitaminD.dataset.given === undefined ? `Not given by ${kept.slice(11)}. It may have been since` : vitaminD.textContent;
      // What was marked as given may have been yesterday's.
      if (given) vitaminD.dataset.given = ''; else if (kept.slice(0, 10) !== at(new Date()).slice(0, 10)) delete vitaminD.dataset.given;
    }
    // Saved some time ago, and shown each time: a new record and the time now, or two feeds would count as one.
    const [date, now] = at(new Date()).split(' ');
    if (at(new Date(foyer.saved)).slice(0, 10) !== date) for (const title of document.querySelectorAll('.fd .sub')) if (title.textContent === 'Planned for today') title.textContent = 'Planned for the day this page was kept';
    for (const form of document.querySelectorAll('.fd form')) {
      if (!LOG.test(form.getAttribute('action') ?? '')) continue;
      for (const [name, is] of [['client_id', crypto.randomUUID()], ['date', date], ['time', now], ['start_date', date], ['end_date', date], ['end_time', now]]) if (form.elements[name]) form.elements[name].value = is;
      const asked = new URLSearchParams(location.search).get('medicine');
      for (const one of form.querySelectorAll('[name=medicine_id]')) if (one.value === asked) one.checked = true;
    }
    after();
    document.dispatchEvent(new CustomEvent('feeding:timed'));
  });
  for (const changed of ['feeding:fresh', 'htmx:afterSettle']) document.addEventListener(changed, waiting);
  document.addEventListener('foyer:back', () => { waiting(); late(); });

  // A panel has to be fetched; its page is kept.
  const panel = link => link?.matches?.('a[data-panel][hx-get^="/feeding/"]') && link;
  window.addEventListener('click', event => {
    const link = foyer.offline() && panel(event.target.closest?.('a'));
    if (!link || event.button > 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    goTo(link.href, whose());
  }, true);
  // One bar of signal, or a phone just woken: don't wait on it.
  document.addEventListener('htmx:beforeSend', event => { if (panel(event.detail.elt)) event.detail.xhr.timeout = 4000; });
  for (const lost of ['htmx:sendError', 'htmx:timeout', 'htmx:responseError']) document.addEventListener(lost, event => { if (panel(event.detail.elt)) goTo(event.detail.elt.href, whose()); });
})();
