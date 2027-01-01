// What of Potager can wait to be sent when there's no connection (the shell's js/offline.js keeps, lists and sends it): jobs ticked,
// harvests, something planted, something finished, something sprayed and a wicking box filled or its float read. It also puts the day and the id right on a form that was saved earlier.
(() => {
  'use strict';
  const JOB = /^\/potager\/jobs\/(done|undo)$/, NEW = /^\/potager\/(harvests|plantings)\/new$/, FINISH = /^\/potager\/plantings\/([0-9a-f-]{36})\?finish=1$/;
  const SPRAY = /^\/potager\/spray\/new$/;
  const FILL = /^\/potager\/beds\/[0-9a-f-]{36}\/(fill|float)$/;
  const GARDEN = /^\/potager\/garden(\/[0-9a-f-]{36})?$/, WAITS = 'waiting to send';
  const chosen = select => (select.selectedOptions[0].dataset.name ?? select.selectedOptions[0].textContent).trim();
  const amount = form => {
    const unit = form.querySelector('[name="Form.Unit"]:checked');
    return form.elements['Form.Amount'].value.trim() + (unit.value === 'Each' ? '' : ' ' + unit.closest('label').textContent.trim().toLowerCase());
  };
  // The kept page it belongs on, which shows it from there.
  const goTo = page => () => location.assign(page);

  function line(what, detail) {
    const li = Object.assign(document.createElement('div'), { className: 'li' }), words = Object.assign(document.createElement('span'), { className: 'grow' });
    words.append(Object.assign(document.createElement('strong'), { textContent: what }), Object.assign(document.createElement('small'), { textContent: detail }));
    li.append(words);
    return li;
  }

  const ticked = (change, name) => change.fields.filter(field => field[0] === name).map(field => field[1]);

  // What a spray that's waiting says of picking, by the label's days on the form it was kept with (Rules/Withholding.cs has the rule).
  function held(change) {
    const days = foyer.field(change, 'label-days');
    if (days === null || days === '') return 'Check the label before picking';
    // This phone's days may be older than the home's, so none here isn't none.
    if (+days === 0) return 'Check the label before picking: 0 days, by what this phone has';
    const [year, month, day] = foyer.field(change, 'Form.At').slice(0, 10).split('-').map(Number);
    return 'No picking until at least ' + new Intl.DateTimeFormat('en-AU', { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' }).format(Date.UTC(year, month - 1, day + +days + 1)) + ', by the days this phone has';
  }

  // It was ready when the page was kept, and now it's sprayed: neither its line, its job, its bed nor the map goes on saying so.
  const READY = 'Ready to pick';
  function notReady(its, bed) {
    const [name, about] = [its.querySelector('strong'), its.querySelector('small')];
    if (about) about.textContent = about.textContent.split(' · ').filter(said => said !== READY).join(' · ');
    const held = said => said.replace(/Pick (.)(.*)$/, (_, first, rest) => `${first.toUpperCase()}${rest}: not to be picked yet`);
    if (name) name.textContent = held(name.textContent);
    its.parentElement.querySelectorAll(':scope>.btns [aria-label]').forEach(button => button.setAttribute('aria-label', held(button.getAttribute('aria-label'))));
    const all = its.closest('section');
    if (!all || [...all.querySelectorAll('[data-picks] small')].some(small => small.textContent.split(' · ').includes(READY))) return;
    for (const mark of all.querySelectorAll('.marked')) if (mark.textContent.trim() === READY) mark.remove();
    document.querySelectorAll(`[data-mark="${bed}"]`).forEach(mark => mark.remove());
  }

  foyer.canWait([
    { url: JOB,
      label: form => form.querySelector('button').getAttribute('aria-label'),
      same: (form, change) => form.elements.id.value === foyer.field(change, 'id'),
      show: form => {
        const button = form.querySelector('button');
        button.disabled = true;
        button.textContent = `${form.getAttribute('action').endsWith('undo') ? 'Undone' : 'Done'}, ${WAITS}`;
      } },
    { url: FILL,
      label: form => form.querySelector('button').getAttribute('aria-label'),
      same: (form, change) => form.getAttribute('action') === change.url,
      show: form => {
        // Whichever was pressed, they're all said.
        const all = form.closest('[data-fill]'), says = Object.assign(document.createElement('p'), { role: 'status', textContent: `${form.getAttribute('action').endsWith('float') ? 'Noted' : 'Filled'}, ${WAITS}` });
        if (all) all.replaceChildren(says); else form.replaceWith(says);
      } },
    { url: /^\/potager\/harvests\/new$/,
      label: form => `Picked: ${chosen(form.elements['Form.What'])}, ${amount(form)}`,
      same: () => false,
      show: goTo('/potager/harvests'),
      added: change => {
        if (location.pathname !== '/potager/harvests') return;
        const list = document.createElement('section');
        list.append(line(change.label, WAITS));
        document.querySelector('main section')?.before(list);
      } },
    { url: /^\/potager\/plantings\/new$/,
      label: form => `Planted: ${chosen(form.elements['Form.Plant'])}`,
      same: () => false,
      show: goTo('/potager/garden'),
      added: change => {
        if (!GARDEN.test(location.pathname) || new URLSearchParams(location.search).has('on')) return;
        const its = document.getElementById('bed-' + foyer.field(change, 'Form.Bed').split(':')[0]);
        if (its) { its.append(line(change.label, WAITS)); return; }
        // In an area that isn't the one that's showing.
        const list = document.createElement('section');
        list.append(line(change.label, WAITS));
        document.querySelector('main .wrap>.col')?.prepend(list);
      } },
    { url: FINISH,
      label: form => `Finished: ${form.closest('.wrap').querySelector('h1').textContent}`,
      same: () => false,
      show: goTo('/potager/garden'),
      added: change => {
        const its = document.querySelector(`main a.li[href="/potager/plantings/${FINISH.exec(change.url)[1]}"] small`);
        if (its) its.textContent = `Finished, ${WAITS}`;
      } },
    { url: SPRAY,
      label: form => `Sprayed: ${chosen(form.elements['Form.Product'])}, ${[...form.querySelectorAll('[name=grounds]:checked,[name=beds]:checked,[name=plantings]:checked')].map(box => box.dataset.name).join(', ')}`,
      same: () => false,
      show: goTo('/potager/garden'),
      added: change => {
        const [beds, plantings] = [ticked(change, 'beds'), ticked(change, 'plantings')];
        // Nothing's picked from a lawn or hedge. How long to keep off one is on its product's page, which may not be on this phone.
        const says = beds.length + plantings.length ? held(change) : '', off = ticked(change, 'grounds').length ? 'Check the label for how long to keep children and pets off' : '';
        if (GARDEN.test(location.pathname) && !new URLSearchParams(location.search).has('on')) {
          const list = document.createElement('section');
          list.append(line(change.label, [says, off, WAITS].filter(Boolean).join(', ')));
          document.querySelector('main .wrap>.col')?.prepend(list);
        }
        if (!says) return;
        for (const its of document.querySelectorAll('[data-picks]')) {
          const [planting, bed] = its.dataset.picks.split(' ');
          if (!beds.includes(bed) && !plantings.includes(planting)) continue;
          if (its instanceof HTMLOptionElement) { its.textContent += ` · ${says}`; continue; }
          notReady(its, bed);
          its.append(Object.assign(document.createElement('p'), { className: 'marked', textContent: `${says}. The spray is ${WAITS}.` }));
        }
      } },
  ]);

  // What's growing somewhere, or the tree itself: the last one chosen, as both would be refused.
  document.addEventListener('change', event => {
    const box = event.target, form = box.form;
    if (!form || !/^\/potager\/harvests\/new$/.test(form.getAttribute('action') ?? '')) return;
    const [what, tree] = [form.elements['Form.What'], form.elements['Form.Tree']];
    if (!tree?.value || !what.value.startsWith('planting:')) return;
    if (box === tree) what.value = ''; else if (box === what) tree.value = '';
  });

  const waits = form => [JOB, NEW, FINISH, FILL, SPRAY].some(address => address.test(form.getAttribute('action') ?? ''));

  // Before the shell's own listener, which takes what the form holds. What's missing is asked for now: later is too late to put it right.
  window.addEventListener('submit', event => {
    const form = event.target;
    if (!(form instanceof HTMLFormElement) || !waits(form)) return;
    if (form.elements.at && form.elements.at.type === 'hidden') form.elements.at.value = new Date().toISOString();
    if (SPRAY.test(form.getAttribute('action'))) ready(form);
    if (!foyer.offline() || form.reportValidity()) return;
    event.preventDefault();
    event.stopImmediatePropagation();
  }, true);

  // What only the server would have said, and the days the label gives, which the kept form knows.
  function ready(form) {
    const [first, days, unsaid, option] = [form.querySelector('[name=beds],[name=grounds]'), form.elements['Form.Days'], form.elements['Form.Unsaid'], form.elements['Form.Product'].selectedOptions[0]];
    const its = option.dataset.days, picked = form.querySelector('[name=beds]:checked,[name=plantings]:checked');
    first?.setCustomValidity(picked || form.querySelector('[name=grounds]:checked') ? '' : 'Choose what was sprayed.');
    days?.setCustomValidity(!picked || its !== undefined || option.value === '' || (unsaid.checked ? days.value.trim() === '' : /^\d{1,3}$/.test(days.value.trim())) ? '' : "Give the label's days, or tick that it doesn't say.");
    // Kept with the change, for the phone. The server goes by the product's own.
    let said = form.elements['label-days'];
    if (!said) form.append(said = Object.assign(document.createElement('input'), { type: 'hidden', name: 'label-days' }));
    said.value = its ?? days?.value.trim() ?? '';
  }

  // One that was sent and refused, to be put right: its form as it was filled in, with what there still is to choose.
  const SPRAYS = /^\/potager\/spray(\/new)?$/;
  function putRight() {
    const asked = new URLSearchParams(location.search), one = foyer.waiting().find(c => SPRAY.test(c.url) && c.why && c.id === asked.get('again'));
    // The saved form too, which is what a slow connection shows: it waits again.
    if (one) fill(one);
    // With spraying off its own page isn't in the menu, so the garden's says it.
    if (!(SPRAYS.test(location.pathname) || document.querySelector('[data-put-right]')) || foyer.offline()) return;
    // Saved from its form, under its own id.
    for (const change of foyer.waiting().filter(c => SPRAY.test(c.url) && asked.has('recorded') && foyer.field(c, 'Form.Id') === asked.get('recorded'))) foyer.forget(change.id);
    const wrap = document.querySelector('main .wrap');
    if (!wrap) return;
    wrap.querySelectorAll('[data-again]').forEach(note => note.remove());
    for (const change of foyer.waiting().filter(c => SPRAY.test(c.url) && c.why)) {
      if (change.id === one?.id) continue;
      const note = Object.assign(document.createElement('div'), { className: 'note' }), says = Object.assign(document.createElement('p'), { textContent: `Not saved yet: ${change.label}. ${change.why} ` });
      note.dataset.again = '';
      says.append(Object.assign(document.createElement('a'), { href: '/potager/spray/new?again=' + change.id, textContent: 'Put it right' }));
      note.append(says);
      wrap.querySelector('.head')?.after(note);
    }
  }
  function fill(change) {
    const form = document.querySelector('main form[data-home]');
    if (!form || form.dataset.filled) return;
    form.dataset.filled = '1';
    for (const box of form.querySelectorAll('[name=beds],[name=plantings],[name=grounds]')) box.checked = ticked(change, box.name).includes(box.value);
    form.querySelector('[name=plantings]:checked')?.closest('details')?.setAttribute('open', '');
    for (const name of ['Form.Id', 'Form.Product', 'Form.Days', 'Form.At', 'Form.Note']) {
      const said = foyer.field(change, name), box = form.elements[name];
      if (box && said !== null) box.value = said;
    }
    if (form.elements['Form.Unsaid']) form.elements['Form.Unsaid'].checked = foyer.field(change, 'Form.Unsaid') !== null;
    form.before(Object.assign(document.createElement('p'), { className: 'wrong', role: 'alert', textContent: change.why }));
  }
  // A form kept earlier has the id of whatever was last recorded from it, and so has one come back to.
  function renew() {
    for (const form of document.querySelectorAll('main form')) {
      const box = NEW.test(form.getAttribute('action') ?? '') || SPRAY.test(form.getAttribute('action') ?? '') ? form.elements['Form.Id'] : FILL.test(form.getAttribute('action') ?? '') ? form.elements.id : null;
      if (box) box.value = crypto.randomUUID();
    }
  }
  window.addEventListener('pageshow', event => { if (event.persisted && foyer.offline()) renew(); });

  // Whether to spray goes by the hour, so it's asked again when one has turned, and when the page is come back to. Without a connection an old yes doesn't stand.
  const seen = new WeakMap();
  function again(back) {
    const outlook = document.querySelector('#outlook[data-worked]');
    if (!outlook) return;
    if (!seen.has(outlook)) seen.set(outlook, Date.now());
    if (document.hidden) return;
    // By how long it's been here, as the device's clock may be wrong.
    const [then, been, hour] = [+outlook.dataset.worked, Date.now() - seen.get(outlook), 3600000];
    if (Math.floor(then / hour) === Math.floor((then + been) / hour) && !(back && been > 60000)) return;
    if (!foyer.offline()) return void location.reload();
    outlook.querySelector('.lapsed h2').textContent = "Can't say: this was worked out earlier, and there's no connection.";
    // Its time is up, by the style sheet's own rule.
    for (const its of document.querySelectorAll('.holds, .lapsed')) its.style.animation = 'none';
  }
  document.addEventListener('visibilitychange', () => again(true));
  window.addEventListener('pageshow', event => { if (event.persisted) again(true); });
  foyer.onPage(() => again(false));
  setInterval(() => again(false), 30000);

  foyer.onPage(() => {
    if (!foyer.saved || !location.pathname.startsWith('/potager/')) return;
    renew();
    for (const form of document.querySelectorAll('main form')) {
      if (waits(form)) continue;
      for (const button of form.querySelectorAll('button')) { button.disabled = true; button.textContent = 'Needs a connection'; }
    }
    // The day it was kept is still chosen for them.
    for (const box of document.querySelectorAll('main form[data-home] input[type=date][max]')) {
      const today = new Intl.DateTimeFormat('sv-SE', { timeZone: box.form.dataset.home }).format(new Date());
      if (box.value === box.max) box.value = today;
      box.max = today;
    }
    // And the time, on one that asks for it.
    for (const box of document.querySelectorAll('main form[data-home] input[type=datetime-local]')) {
      const now = new Intl.DateTimeFormat('sv-SE', { timeZone: box.form.dataset.home, dateStyle: 'short', timeStyle: 'short' }).format(new Date()).replace(' ', 'T');
      if (box.value === box.max) box.value = now;
      box.max = now;
    }
    // One copy is kept of each form, whatever its link chose.
    const asked = new URLSearchParams(location.search);
    for (const [name, id, before] of [['for', 'product', ''], ['planting', 'what', 'planting:'], ['packet', 'plant', 'packet:'], ['plant', 'plant', ''], ['bed', 'bed', '']]) {
      const box = document.getElementById(id), value = before + asked.get(name);
      const all = box && asked.has(name) ? [...box.options].filter(option => option.value === value || option.value.startsWith(value + ':')) : [];
      let its = all[0];
      // A spot that was tapped: the clear space it's in, or somewhere in the bed (Web/Places.cs).
      if (its && id === 'bed' && asked.has('x') && !its.value.endsWith(':all')) {
        const [x, y] = [+asked.get('x'), +asked.get('y')];
        its = all.find(option => { const [, left, top, wide, long] = option.value.split(':').map(Number); return x >= left && x <= left + wide && y >= top && y <= top + long; }) ?? all.find(option => option.value === value);
      }
      if (its) box.value = its.value;
    }
  });
  // After a saved form has its new id: one that's put right keeps its own, so it isn't recorded twice.
  foyer.onPage(putRight);
})();
