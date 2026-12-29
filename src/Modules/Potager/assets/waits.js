// What of Potager can wait to be sent when there's no connection (the shell's js/offline.js keeps, lists and sends it): jobs ticked,
// harvests, something planted, something finished and a wicking box filled or its float read. It also puts the day and the id right on a form that was saved earlier.
(() => {
  'use strict';
  const JOB = /^\/potager\/jobs\/(done|undo)$/, NEW = /^\/potager\/(harvests|plantings)\/new$/, FINISH = /^\/potager\/plantings\/([0-9a-f-]{36})\?finish=1$/;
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
        document.querySelector('.garden>.col')?.prepend(list);
      } },
    { url: FINISH,
      label: form => `Finished: ${form.closest('.wrap').querySelector('h1').textContent}`,
      same: () => false,
      show: goTo('/potager/garden'),
      added: change => {
        const its = document.querySelector(`main a.li[href="/potager/plantings/${FINISH.exec(change.url)[1]}"] small`);
        if (its) its.textContent = `Finished, ${WAITS}`;
      } },
  ]);

  const waits = form => [JOB, NEW, FINISH, FILL].some(address => address.test(form.getAttribute('action') ?? ''));

  // Before the shell's own listener, which takes what the form holds. What's missing is asked for now: later is too late to put it right.
  window.addEventListener('submit', event => {
    const form = event.target;
    if (!(form instanceof HTMLFormElement) || !waits(form)) return;
    if (form.elements.at) form.elements.at.value = new Date().toISOString();
    if (!foyer.offline() || form.reportValidity()) return;
    event.preventDefault();
    event.stopImmediatePropagation();
  }, true);

  // A form kept earlier has the id of whatever was last recorded from it, and so has one come back to.
  function renew() {
    for (const form of document.querySelectorAll('main form')) {
      const box = NEW.test(form.getAttribute('action') ?? '') ? form.elements['Form.Id'] : FILL.test(form.getAttribute('action') ?? '') ? form.elements.id : null;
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
    outlook.querySelector('h2').textContent = "Can't say: this was worked out earlier, and there's no connection.";
    outlook.querySelector('ul')?.remove();
    document.getElementById('next')?.remove();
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
    // One copy is kept of each form, whatever its link chose.
    const asked = new URLSearchParams(location.search);
    for (const [name, id, before] of [['planting', 'what', 'planting:'], ['packet', 'plant', 'packet:'], ['plant', 'plant', ''], ['bed', 'bed', '']]) {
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
})();
