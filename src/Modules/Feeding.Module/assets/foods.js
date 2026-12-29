// Finds a food by name in a long list, on the page and in the panel alike, and in a form shows a few of one sort and what's been chosen. Without this script the list is all there, by kind.
(() => {
  'use strict';
  // Yoghurt is found however it's spelt, and while it's still being typed.
  const plain = words => words.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/yogh/g, 'yog').replace(/yogou/g, 'yogu').replace(/\s+/g, ' ');
  const news = all => [...all.closest('form')?.querySelectorAll('[name^=new_food]') ?? []];
  // In one list, in the order asked for. Each knows where it was, to go back there.
  const order = (all, by) => {
    let flat = all.querySelector('.picks.all');
    if (!by && !flat) return;
    if (!flat) {
      flat = Object.assign(document.createElement('div'), { className: 'picks all' });
      [...all.querySelectorAll('.picks')].forEach((group, at) => { group.dataset.at = at; [...group.children].forEach((one, i) => { one.dataset.from = `${at} ${i}`; }); });
      all.querySelector('.sift').after(flat);
      flat.append(...all.querySelectorAll('.picks:not(.all) > [data-name]'));
    }
    // Meals before foods, by name.
    const food = one => Number(one.dataset.holds === undefined);
    const name = one => one.querySelector('.name').textContent, place = one => one.dataset.from.split(' ').map(Number);
    const sorted = [...flat.children].sort((a, b) => (by === 'last' && b.dataset.last.localeCompare(a.dataset.last)) || (by === 'name' && food(a) - food(b)) || (by ? name(a).localeCompare(name(b)) : place(a)[1] - place(b)[1]));
    if (by) flat.append(...sorted);
    else {
      for (const one of sorted) all.querySelector(`.picks[data-at="${place(one)[0]}"]`).append(one);
      flat.remove();
    }
    all.classList.toggle('flat', !!by);
    all.dataset.order = by;
  };
  // Not in the list: into the first box for a new one that's empty.
  const add = all => {
    const box = all.querySelector('.sift input'), called = box.value.trim(), to = news(all).find(one => !one.value.trim());
    if (!called || !to) return;
    to.value = called;
    box.value = '';
    for (const kind of ['input', 'change']) to.dispatchEvent(new Event(kind, { bubbles: true }));
    find(all);
    all.querySelector('.sift [role=status]').textContent = `${called} is added below. Tick there if it's an allergen`;
    to.closest('.new').querySelector('[type=checkbox]').focus();
  };
  const find = all => {
    const wanted = plain(all.querySelector('.sift input').value.trim()), only = all.querySelector('.sift [data-only][aria-pressed=true]')?.dataset.only ?? '';
    let found = 0;
    for (const one of all.querySelectorAll('[data-name]')) {
      const is = plain(one.dataset.name).includes(wanted) && (!only || one.dataset.is.split(' ').includes(only));
      one.hidden = !is;
      if (is && plain(one.dataset.own ?? '').includes(one.dataset.own === undefined ? '' : wanted)) found++;
    }
    for (const kind of all.querySelectorAll('details')) {
      if (!kind.querySelector('[data-name]')) continue;
      kind.dataset.was ??= kind.open;
      kind.hidden = !kind.querySelector('[data-name]:not([hidden])');
      kind.open = wanted || only ? !kind.hidden : kind.dataset.was === 'true';
      if (!wanted && !only) delete kind.dataset.was;
    }
    for (const one of all.querySelectorAll('.web .node')) one.classList.toggle('no', !plain(one.dataset.find).includes(wanted));
    // A heading with nothing left under it, and a box round nothing.
    for (const some of all.querySelectorAll('.picks')) if (some.previousElementSibling?.matches('.sub')) some.previousElementSibling.hidden = !some.querySelector('[data-name]:not([hidden])');
    for (const some of all.querySelectorAll('.trees > section')) some.hidden = !some.querySelector('[data-name]:not([hidden])');
    all.querySelector('.sift [role=status]').textContent = !wanted && !only ? '' : found ? `${found} found` : !wanted ? 'None' : 'None called that';
    const typed = all.querySelector('.sift input').value.trim(), rows = news(all), there = [...all.querySelectorAll('[data-name] .name')].map(one => one.textContent).concat(rows.map(one => one.value)).some(name => plain(name.trim()) === wanted);
    let press = all.querySelector('.sift .add-new');
    if (!press && rows.length > 0) {
      press = Object.assign(document.createElement('button'), { type: 'button', className: 'btn add-new' });
      press.addEventListener('click', () => add(all));
      all.querySelector('.sift [role=status]').after(press);
    }
    if (!press) return;
    press.hidden = !wanted || there || rows.every(one => one.value.trim());
    press.textContent = `Add \u201c${typed}\u201d`;
  };
  // What's been chosen, wherever it is in the list. Pressed, it's taken out.
  const tray = all => {
    const row = all.querySelector('.tray');
    if (!row) return;
    const on = [...all.querySelectorAll('[data-name] input:checked')], fresh = news(all).filter(one => one.value.trim());
    row.hidden = on.length + fresh.length === 0;
    row.querySelector('strong').textContent = `Chosen: ${on.length + fresh.length}`;
    for (const old of row.querySelectorAll('button')) old.remove();
    for (const box of [...on, ...fresh]) {
      const name = box.type === 'checkbox' ? box.closest('[data-name]').querySelector('.name').textContent : box.value.trim(), press = Object.assign(document.createElement('button'), { type: 'button', className: 'btn', textContent: `${name} \u00d7` });
      press.setAttribute('aria-label', `Take out ${name}`);
      press.addEventListener('click', () => {
        const at = [...row.querySelectorAll('button')].indexOf(press);
        if (box.type === 'checkbox') box.checked = false; else { box.value = ''; box.closest('.new').querySelector('[type=checkbox]').checked = false; }
        for (const kind of ['input', 'change']) box.dispatchEvent(new Event(kind, { bubbles: true }));
        // The next one, so that a keyboard isn't sent back to the top.
        const left = row.querySelectorAll('button');
        (left[Math.min(at, left.length - 1)] ?? all.querySelector('.sift input')).focus();
      });
      row.append(press);
    }
    amounts(all, on);
  };
  // For a meal, a box for how much of each. One taken out and put back has what was typed.
  const amounts = (all, on) => {
    const some = all.closest('form')?.querySelector('[data-amounts]');
    if (!some) return;
    const wrong = some.querySelector('.wrong#amounts-error'), ids = on.map(box => `amount_${box.value}`);
    for (const box of on) {
      const id = `amount_${box.value}`;
      if (some.querySelector(`[name="${id}"]`)) continue;
      const field = Object.assign(document.createElement('div'), { className: 'field' });
      field.append(Object.assign(document.createElement('label'), { htmlFor: id, textContent: box.closest('[data-name]').querySelector('.name').textContent }), Object.assign(document.createElement('input'), { className: 'box', id, name: id, maxLength: 200, autocomplete: 'off' }));
      wrong.before(field);
    }
    for (const box of some.querySelectorAll('input')) box.disabled = box.closest('.field').hidden = !ids.includes(box.name);
    some.hidden = on.length === 0;
  };
  // A form kept on the phone was kept with nothing chosen, so what its address asks for is chosen here, once.
  const asked = all => {
    if (!document.documentElement.dataset.saved || !location.pathname.startsWith('/feeding/log/') || all.dataset.asked) return;
    all.dataset.asked = 'yes';
    for (const [name, id] of new URLSearchParams(location.search)) {
      if (!['food', 'meal'].includes(name) || !/^\d+$/.test(id)) continue;
      const box = all.querySelector(`[name="${name}_ids"][value="${id}"]`);
      if (box) box.checked = true;
      else all.querySelector('.sift [role=status]').textContent = `That ${name} isn't in the list kept on this device. Say what it was in the notes`;
    }
  };
  // Which groups someone has folded away, over a refresh: what comes has them all open.
  const held = new Map();
  document.addEventListener('feeding:swapped', event => { for (const kind of event.detail.old.querySelectorAll('.shelf[id]')) held.set(kind.id, kind.dataset.was ?? String(kind.open)); });
  // What the foods page shows is in its address. Changed here, where it is: the page keeps its place, and the filter what's being chosen.
  let late = null;
  const show = to => {
    if (foyer.offline()) { foyer.say("Can't reach Foyer. Check your connection, then try again."); return; }
    to.searchParams.delete('done');
    to.hash = '';
    history.replaceState(history.state, '', to);
    clearTimeout(late);
    late = setTimeout(() => foyer.say("Can't reach Foyer. Check your connection, then try again."), 8000);
    document.dispatchEvent(new CustomEvent('feeding:look'));
  };
  let pressed = false;
  document.addEventListener('feeding:fresh', () => {
    clearTimeout(late);
    if (!pressed) return;
    pressed = false;
    // Its details have come up from the bottom: not over what was pressed.
    const under = document.querySelector('.fd .web [aria-current] rect')?.getBoundingClientRect().bottom - document.querySelector('.fd #live-of section')?.getBoundingClientRect().top + 14;
    if (under > 0) window.feedingScrolls().scrollBy({ top: under });
  });
  // Logged from here, it comes back to what's shown now, and not what was when the page came.
  document.addEventListener('htmx:configRequest', event => {
    if (location.pathname !== '/feeding/foods') return;
    const path = event.detail.path.split('?')[0];
    if (event.detail.elt.id === 'log-now' || /^\/feeding\/foods\/(food|recipe)\/\d+\/restore$/.test(path)) event.detail.path = path + location.search;
  });
  document.addEventListener('change', event => event.target.closest?.('.fd .sift-by form')?.requestSubmit());
  document.addEventListener('submit', event => {
    if (!event.target.matches?.('.fd .sift-by form')) return;
    event.preventDefault();
    event.stopPropagation();
    const to = new URL(location.href), its = new FormData(event.target);
    for (const name of ['type', 'kind', 'every']) {
      to.searchParams.delete(name);
      for (const value of its.getAll(name)) if (value) to.searchParams.append(name, value);
    }
    show(to);
  }, true);
  document.addEventListener('click', event => {
    const link = event.target.closest?.('.fd .web .node, .fd #live-of .shut');
    if (!link || event.button > 0 || event.ctrlKey || event.metaKey || event.shiftKey) return;
    event.preventDefault();
    pressed = link.matches('.node');
    show(new URL(link.getAttribute('href'), location.href));
  });
  // What was typed to find something stays while the same page shows something else.
  let typed = '';
  const ready = () => {
    const page = document.querySelector('.fd.finds[data-version]'), finder = page?.querySelector('.sift input');
    if (!page) typed = '';
    else if (typed && !finder.value) finder.value = typed;
    const by = page?.querySelector('.sift-by');
    if (by && matchMedia('(min-width:1000px)').matches) by.open = true;
    for (const [id, was] of held) { const kind = document.getElementById(id); if (kind) kind.open = was === 'true'; }
    held.clear();
    for (const all of document.querySelectorAll('.fd.finds, .fd .finds')) {
      const field = all.querySelector('.sift');
      if (!field) continue;
      field.hidden = false;
      // Come back to, it's as it was left, but for the box that says so.
      const by = field.querySelector('select');
      if (by && all.dataset.order !== undefined) by.value = all.dataset.order;
      // Or as whoever it is has it open.
      else if (by?.value) order(all, by.value);
      asked(all);
      tray(all);
      if (field.querySelector('input').value || field.querySelector('[data-only][aria-pressed=true]')?.dataset.only) find(all);
    }
  };
  document.addEventListener('input', event => {
    if (event.target.matches?.('.fd .sift input')) {
      if (event.target.closest('.fd.finds[data-version]')) typed = event.target.value;
      find(event.target.closest('.finds'));
    }
    if (event.target.matches?.('.fd form [name^=new_food]')) for (const all of event.target.form.querySelectorAll('.finds')) tray(all);
  });
  document.addEventListener('change', event => {
    // Left with no name, its tick would be the next one's.
    if (event.target.matches?.('.fd .new input:not([type=checkbox])') && !event.target.value.trim()) event.target.closest('.new').querySelector('[type=checkbox]').checked = false;
    if (event.target.matches?.('.fd .sift select')) order(event.target.closest('.finds'), event.target.value);
    if (event.target.matches?.('.fd .finds .pick input')) tray(event.target.closest('.finds'));
  });
  document.addEventListener('click', event => {
    const press = event.target.closest?.('.fd .sift [data-only]');
    if (!press) return;
    for (const one of press.parentElement.children) one.setAttribute('aria-pressed', String(one === press));
    find(press.closest('.finds'));
  });
  // Enter here is for finding, or adding what isn't there, and never for saving.
  document.addEventListener('keydown', event => {
    if (event.key !== 'Enter' || !event.target.matches?.('.fd .sift input')) return;
    event.preventDefault();
    const all = event.target.closest('.finds'), press = all.querySelector('.add-new');
    if (press && !press.hidden && !all.querySelector('[data-name]:not([hidden])')) add(all);
  });
  for (const changed of ['htmx:afterSettle', 'feeding:fresh']) document.addEventListener(changed, ready);
  foyer.onPage(ready);
})();
