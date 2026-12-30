// Someone has come to Mise's old address. First, whatever this phone still had to send, in words, so it can be done again in Foyer: it's
// in this address's own storage, where Foyer can't look. Then Mise's worker and saved pages go, and /go/ leads to the same page there.
(() => {
  'use strict';
  const read = (name, none) => { try { return JSON.parse(localStorage.getItem(name)) ?? none; } catch { return none; } };
  const KEPT = ['mise-ticks', 'mise-outbox', 'mise-problems', 'mise-cooks'];
  const SLOTS = { 1: 'breakfast', 2: 'lunch', 3: 'dinner', 4: 'snacks', 5: 'supper' };
  const PLACES = { 1: 'pantry', 2: 'fridge', 3: 'garden', 4: 'freezer' };
  const DONE = { 1: 'rare', 2: 'medium rare', 3: 'medium', 4: 'medium well', 5: 'well done' };

  const day = text => {
    const m = /^(\d{4})-(\d\d)-(\d\d)$/.exec(text);
    return m ? new Date(+m[1], m[2] - 1, +m[3]).toLocaleDateString('en-AU', { weekday: 'long', day: 'numeric', month: 'long' }) : String(text);
  };
  const yes = value => /^(true|on|1)$/i.test(value);

  // What each box of a form was called. Null for one that says nothing to a person: an id, or what its label says already.
  const SAYS = {
    date: v => day(v), slot: v => SLOTS[v] ?? null,
    serve: v => 'Serve at ' + v, kg: v => 'Weighs ' + v + ' kg', doneness: v => 'Cooked ' + (DONE[v] ?? v.replace(/(?!^)[A-Z]/g, c => ' ' + c).toLowerCase()),
    name: v => 'Name: ' + v, part: v => 'Only ' + v, note: v => 'Note: ' + v, location: v => PLACES[v] ? 'In the ' + PLACES[v] : null, inSeason: v => yes(v) ? 'Ready to pick' : null,
    containers: v => 'Containers: ' + v, portions: v => 'Portions: ' + v, perContainer: v => 'In each container: ' + v, frozenOn: v => 'Frozen on ' + day(v),
    extra: v => +v > 0 ? 'Extra to freeze: ' + v : null, freeze: v => +v > 0 ? 'Freeze: ' + v : null, cooked: v => yes(v) ? 'Marked cooked' : null,
    ticked: v => yes(v) ? 'Ticked' : 'Unticked', reopen: v => yes(v) ? 'Not done after all' : null, clear: () => 'Cleared', reset: () => "Back to the recipe's own",
    pick: () => null, cook: () => null, recipeId: () => null, finishRecipeId: () => null, meal: () => null, with: () => null, mode: () => null, delta: () => null,
  };

  function change(c, cooks) {
    const fields = (Array.isArray(c.fields) ? c.fields : []).filter(f => Array.isArray(f) && String(f[1] ?? '') !== '').map(f => [String(f[0]), String(f[1])]);
    const url = String(c.url ?? ''), more = [];
    for (const [name, value] of fields) {
      const said = Object.hasOwn(SAYS, name) ? SAYS[name](value) : name + ': ' + value;
      if (said) more.push(said);
    }
    const picks = fields.filter(f => f[0] === 'pick').map(f => f[1]), cooking = fields.filter(f => f[0] === 'cook').length;
    if (picks.length > 0) more.push('Picked: ' + picks.join(', '));
    if (cooking > 0) more.push(cooking === 1 ? '1 person cooking' : cooking + ' people cooking');
    const session = /^\/cook\/sessions\/([^/]+)/.exec(url), title = session && cooks['session-' + session[1]]?.title;
    if (title) more.unshift(title);
    const label = String(c.label || 'A change');
    return [/^\/plan\/[\d-]+\/entries$/.test(url) ? 'Add to the plan: ' + label : label, more.join(' · ')];
  }

  function waiting() {
    const said = [], cooks = read('mise-cooks', {}), lists = new Map();
    for (const tick of Object.values(read('mise-ticks', {})).filter(t => t?.key).sort((a, b) => a.at - b.at)) {
      const list = (tick.checked ? 'Already have, or bought: ' : 'Need to buy: ') + '|' + tick.week;
      lists.set(list, [...lists.get(list) ?? [], String(tick.key).split('#')[0]]);
    }
    for (const [list, names] of lists) {
      const [what, week] = list.split('|');
      said.push([what + names.join(', '), 'Shopping list for the week of ' + day(week)]);
    }
    for (const c of read('mise-outbox', [])) if (c) said.push(change(c, cooks));
    for (const p of read('mise-problems', [])) if (p?.label) said.push([p.label, "Mise couldn't save this. " + (p.why ?? '')]);
    // Started without a connection, so nobody else knows of it. Older ones were left behind.
    for (const cook of Object.values(cooks)) {
      if (!cook?.title || !/^phone-/.test(cook.id) || Date.now() - parseInt(String(cook.id).slice(6), 36) > 86400000) continue;
      const steps = Object.keys(cook.done ?? {}).length;
      said.push(['You were cooking ' + cook.title, 'Start it again in Foyer' + (steps > 0 ? ': ' + (steps === 1 ? '1 step was' : steps + ' steps were') + ' done.' : '.')]);
    }
    return said;
  }

  // The worker does this too. Whichever is first: nothing saved here may be shown again.
  const clearUp = async () => {
    if ('caches' in window) for (const name of await caches.keys()) await caches.delete(name);
    for (const worker of await navigator.serviceWorker?.getRegistrations() ?? []) await worker.unregister();
  };
  const going = document.getElementById('going');
  const goOn = () => location.replace('/go' + location.pathname + location.search);

  const show = document.getElementById('waiting');
  let said;
  try { said = waiting(); } catch { said = [["Something was waiting to be sent, and it can't be read.", 'Check the shopping list and the plan in Foyer.']]; }
  const cleared = Promise.race([clearUp().catch(() => { }), new Promise(done => setTimeout(done, 3000))]);
  if (said.length === 0) { going.hidden = false; cleared.then(goOn); return; }

  document.getElementById('changes').append(...said.map(([what, more]) => {
    const li = document.createElement('li'), strong = document.createElement('strong');
    strong.textContent = what;
    li.append(strong);
    if (more) { const span = document.createElement('span'); span.textContent = more; li.append(span); }
    return li;
  }));
  document.getElementById('open').hidden = true;
  show.hidden = false;
  document.getElementById('done').addEventListener('click', () => {
    for (const name of KEPT) localStorage.removeItem(name);
    cleared.then(goOn);
  });
})();
