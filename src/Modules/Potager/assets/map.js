// The garden's map (docs/adr/0016). Looking: one finger pans, two pinch, and a tap follows the link that's there. Changing (/potager/garden/edit): what's chosen is
// dragged, sized and turned as well, and each of those fills in the sheet's own form and sends it, so the server hears nothing a form without this couldn't say.
// Rules/MapGeometry.cs has the same snapping.
(() => {
  'use strict';
  const LEAST = 10, TAP = 6, PAD = 26, CLOSEST = 0.12, SMALL = 40, TINY = 24, WHY = 'Changing the garden needs a connection.';
  const views = {}; // where each map was, for when its page is drawn again
  let map = null, STEP = 5, TURN = 15; // The home's own steps are on each map.

  const $ = (what, within = document) => within.querySelector(what);
  const snap = cm => Math.round(cm / STEP) * STEP;
  const clamp = (n, least, most) => Math.min(Math.max(n, least), most);
  const round = n => Math.round(n * 1000) / 1000;
  const turned = ([x, y], degrees) => { const a = degrees * Math.PI / 180, s = Math.sin(a), c = Math.cos(a); return [x * c - y * s, x * s + y * c]; };

  // ---- Looking ----

  function setup() {
    const el = $('[data-map]');
    if (el && map?.el === el) return;
    // A finger that was on the last one may never be heard to lift.
    down.clear();
    act = null;
    if (!el) { map = null; return; }
    [STEP, TURN] = [+el.dataset.step, +el.dataset.turn];
    const frame = $('.frame', el), svg = $('svg', frame), ground = $('.ground rect', svg);
    map = { el, frame, svg, edit: el.dataset.map === 'edit', line: el.dataset.map === 'line', key: el.dataset.map + el.dataset.area, w: +ground.getAttribute('width'), l: +ground.getAttribute('height') };
    const names = svg.querySelectorAll('.names');
    map.beds = [...svg.querySelectorAll('.b')].map((b, i) => { const { x, y, wide, high } = b.dataset, words = $('.words', names[i]); return { el: b, words, names: names[i], x: +x, y: +y, wide: +wide, high: +high, long: words.dataset.letters * 7.5, over: Boolean($('.over', names[i])) }; });
    el.classList.add('live');
    frame.scrollTo(0, 0);
    frame.addEventListener('dragstart', event => event.preventDefault());
    frame.addEventListener('wheel', wheel, { passive: false });
    new ResizeObserver(() => { if (map?.el === el) fit(); }).observe(frame);
    const was = views[map.key];
    Object.assign(map, was ?? { x: map.w / 2, y: map.l / 2, u: Infinity });
    fit();
    if (map.line) noted();
    if (!map.edit) return;
    const bed = place();
    if (bed && !seen(bed)) { [map.x, map.y] = [bed.x, bed.y]; show(); }
    drawNew();
  }

  const size = () => [map.frame.clientWidth || 1, map.frame.clientHeight || 1];
  const whole = () => { const [w, h] = size(); return Math.max(map.w / Math.max(w - 2 * PAD, 40), map.l / Math.max(h - 2 * PAD, 40)); };
  // All of it stays all of it when the frame changes.
  function fit() { map.u = map.near ? clamp(map.u, Math.min(CLOSEST, whole()), whole()) : whole(); show(); }

  // map.x and map.y are what's in the middle of the frame, and map.u the centimetres to a point.
  function show() {
    grips();
    const [w, h] = size(), u = map.u;
    const keep = (at, frame, garden) => frame * u >= garden + 2 * PAD * u - 0.01 ? garden / 2 : clamp(at, frame * u / 2 - PAD * u, garden + PAD * u - frame * u / 2);
    map.x = keep(map.x, w, map.w);
    map.y = keep(map.y, h, map.l);
    map.svg.setAttribute('viewBox', [map.x - w * u / 2, map.y - h * u / 2, w * u, h * u].map(round).join(' '));
    map.svg.style.setProperty('--u', u);
    // All of it's showing, so there's nothing to pan and a finger scrolls the page. While changing, the page stays still.
    map.el.classList.toggle('whole', !map.edit && !map.line && !map.near);
    // A name that would lie over its neighbours waits until it's looked at closer, and its number is there meanwhile. How small a bed looks decides how much is drawn in it.
    for (const bed of map.beds) {
      const { style } = bed.names, least = Math.min(bed.wide, bed.high) / u;
      bed.words.classList.toggle('tight', bed.long * u > bed.wide * 1.5 || piled(bed, u));
      bed.words.classList.toggle('low', 56 * u > bed.high);
      for (const { classList } of [bed.el, bed.names]) {
        classList.toggle('small', least < SMALL);
        classList.toggle('tiny', least < TINY);
      }
      style.setProperty('--hw', bed.wide / 2 / u);
      style.setProperty('--hh', bed.high / 2 / u);
    }
    for (const { classList, dataset } of map.svg.querySelectorAll('.of')) classList.toggle('tight', dataset.letters * 6.8 * u > +dataset.wide || 15 * u > +dataset.high);
    views[map.key] = { x: map.x, y: map.y, u, near: map.near };
  }

  // Its name would cover another's, or, above it, lie on another bed.
  function piled(bed, u) {
    const top = b => b.over && Math.min(b.wide, b.high) >= SMALL * u ? b.y - b.high / 2 - 12 * u : b.y, y = top(bed);
    return map.beds.some(b => b !== bed && ((bed.long * u > bed.wide && Math.abs(b.x - bed.x) < (b.long + bed.long + 12) * u / 2 && Math.abs(top(b) - y) < 18 * u)
      || (y !== bed.y && Math.abs(b.x - bed.x) < (b.wide + bed.long * u) / 2 && Math.abs(b.y - y) < b.high / 2 + 8 * u)));
  }

  // Small ones so near each other that a finger is on more than one: looked at closer first, and then it's one of them that's tapped.
  function closer(event) {
    const [x, y] = at(event), least = map.beds.filter(b => Math.min(b.wide, b.high) < 44 * map.u && Math.abs(b.x - x) < Math.max(22 * map.u, b.wide / 2) && Math.abs(b.y - y) < Math.max(22 * map.u, b.high / 2)).map(b => Math.min(b.wide, b.high));
    const u = Math.min(...least) / 60;
    if (least.length < 2 || Math.max(u, CLOSEST) > map.u * 0.95) return false;
    zoom(map.u / u, [x, y]);
    [map.x, map.y] = [x, y];
    show();
    return true;
  }

  function seen(bed) { const [w, h] = size(); return Math.abs(bed.x - map.x) < w * map.u / 2 && Math.abs(bed.y - map.y) < h * map.u / 2; }
  function at(event) { const box = map.frame.getBoundingClientRect(), [w, h] = size(); return [map.x + (event.x - box.left - w / 2) * map.u, map.y + (event.y - box.top - h / 2) * map.u]; }
  function zoom(times, point) {
    const u = clamp(map.u / times, Math.min(CLOSEST, whole()), whole()), [x, y] = point ?? [map.x, map.y];
    [map.x, map.y] = [x + (map.x - x) * u / map.u, y + (map.y - y) * u / map.u];
    map.u = u;
    map.near = u < whole() * 0.999;
    show();
  }
  function wheel(event) {
    // A trackpad's pinch comes with ctrl. A wheel by itself over a page that scrolls is for the page.
    if (!map || (!event.ctrlKey && !map.edit)) return;
    event.preventDefault();
    zoom(Math.exp(-event.deltaY * (event.ctrlKey ? 0.01 : 0.002)), at(event));
  }

  // ---- Fingers ----

  const down = new Map();
  let act = null, swallow = false, forget = 0;

  const pan = finger => ({ x: finger.x, y: finger.y, from: [map.x, map.y], move(f) { [map.x, map.y] = [this.from[0] - (f.x - this.x) * map.u, this.from[1] - (f.y - this.y) * map.u]; show(); } });
  function pinch() {
    const [a, b] = [...down.values()], apart = () => Math.hypot(a.x - b.x, a.y - b.y) || 1, middle = () => ({ x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 });
    let was = apart(), last = middle();
    return { move() {
      const now = middle(), d = apart();
      [map.x, map.y] = [map.x - (now.x - last.x) * map.u, map.y - (now.y - last.y) * map.u];
      zoom(d / was, at(now));
      [was, last] = [d, now];
    } };
  }

  addEventListener('pointerdown', event => {
    if (!map?.frame.contains(event.target) || event.button > 0) return;
    if (down.size === 0) { clearTimeout(forget); swallow = false; }
    down.set(event.pointerId, { x: event.x, y: event.y, x0: event.x, y0: event.y, moved: false });
    if (down.size === 2) { act?.stop?.(); act = pinch(); swallow = true; return; }
    if (down.size > 2) return;
    act = (map.edit && changing(event)) || (map.line && lining(event)) || pan(event);
  }, true);
  addEventListener('pointermove', event => {
    const finger = down.get(event.pointerId);
    if (!finger || !map) return;
    [finger.x, finger.y] = [event.x, event.y];
    if (!finger.moved) {
      if (Math.hypot(event.x - finger.x0, event.y - finger.y0) < TAP && down.size === 1) return;
      finger.moved = swallow = true;
      try { map.frame.setPointerCapture(event.pointerId); } catch { /* it has just been let go */ }
    }
    act?.move(finger);
  });
  function up(event) {
    const finger = down.get(event.pointerId);
    if (!down.delete(event.pointerId)) return;
    const was = act;
    act = down.size === 1 && map ? pan([...down.values()][0]) : null;
    if (event.type === 'pointercancel' && was?.stop) was.stop();
    else if (finger.moved && was?.done) was.done();
    // What's under it isn't opened: the new one goes there.
    else if (event.type === 'pointerup' && !finger.moved && was?.tap) { was.tap(); swallow = true; }
    // An answer that came meanwhile wasn't drawn, so as not to take the map from under the finger.
    else if (skipped && !down.size) soon();
    // The click comes a moment later, or not at all.
    clearTimeout(forget);
    forget = setTimeout(() => { swallow = false; }, 400);
  }
  addEventListener('pointerup', up);
  addEventListener('pointercancel', up);

  // Before the shell's own, which follows links: the end of a drag isn't a tap.
  addEventListener('click', event => {
    const target = event.target;
    if (!(target instanceof Element)) return;
    const stop = () => { event.preventDefault(); event.stopImmediatePropagation(); };
    if (swallow && map?.frame.contains(target)) { swallow = false; stop(); return; }
    const grey = target.closest('[data-online]');
    if (grey && foyer.offline()) { stop(); foyer.say(WHY); return; }
    if (!map) return;
    const larger = map.el.contains(target) && target.closest('[data-zoom]');
    if (larger) { stop(); zoom(larger.dataset.zoom === 'in' ? 1.6 : 1 / 1.6); return; }
    if (event.detail > 0 && event.pointerType !== 'mouse' && target.closest('.b, .names, .near') && closer(event)) { stop(); return; }
    // Bare ground: the form is told which spot. A key has none, and the form offers what's clear.
    const bare = !map.edit && event.detail > 0 && target.closest('a.bare');
    if (bare) {
      const spot = new DOMPoint(event.clientX, event.clientY).matrixTransform(bare.closest('.body').getScreenCTM().inverse()), { across, down } = bare.dataset;
      bare.setAttribute('href', `${bare.getAttribute('href').split('&')[0]}&x=${clamp(Math.round(spot.x + across / 2), 0, +across)}&y=${clamp(Math.round(spot.y + down / 2), 0, +down)}`);
      return;
    }
    if (!map.edit || event.button > 0) return;
    const press = target.closest('form[data-place] button, form[data-add] button');
    if (press && STEPS[press.value]) { stop(); step(...STEPS[press.value]); return; }
    // Saved while the last is on its way, it's sent after that: the form would be gone by then.
    if (sending && target.closest('#save')) { stop(); clearTimeout(timer); timer = 0; again = true; return; }
    // Anything else waits for what's still being sent, so it isn't lost and Undo is of that.
    const other = target.closest('#garden-edit a[href], header a[href], nav a[href], #undo, #off, #garden-edit .more button, #garden-edit .to button, form[data-add] button');
    if (other && (timer || sending)) {
      stop();
      if (timer && other.id === 'undo') { putBack(); return; }
      const href = other.getAttribute('href');
      after = () => (other.id ? document.getElementById(other.id) : [...document.querySelectorAll('a[href]')].find(a => a.getAttribute('href') === href))?.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true }));
      if (timer) send();
    }
  }, true);

  // The bed and its line in the list, each lit by the other.
  for (const [on, lit] of [['pointerover', true], ['pointerout', false]]) addEventListener(on, event => {
    const id = !map?.edit && event.pointerType === 'mouse' && event.target.closest?.('[data-bed]')?.dataset.bed;
    if (id) for (const el of document.querySelectorAll(`section[data-bed="${id}"], .b[data-bed="${id}"]`)) el.classList.toggle('lit', lit);
  });

  // ---- Changing ----

  const STEPS = { left: [-1, 0, 0], right: [1, 0, 0], up: [0, -1, 0], down: [0, 1, 0], back: [0, 0, -1], on: [0, 0, 1], quarter: [0, 0, 90] };
  let sending = false, again = false, timer = 0, resend = false, skipped = false, after = null;

  // The chosen one's form, which is sent as it's changed, or a new one's, which waits to be put on the map.
  const form = () => $('#garden-edit form[data-place]'), adding = () => $('#garden-edit form[data-add]'), sheet = () => form() ?? adding();
  const box = name => sheet().elements[(form() ? 'Form.' : 'New.') + name];
  const cm = box => { const n = parseFloat(box?.value.trim().replace(',', '.')); return Number.isFinite(n) ? Math.round(n * 100) : null; };
  // A bed's side may be in centimetres or millimetres: Web/Numbers.Size.
  const side = box => {
    const said = box?.value.trim().replace(',', '.') ?? '', n = parseFloat(said), unit = { mm: 1000, cm: 100, m: 1 }[/[mc]?m$/i.exec(said)?.[0].toLowerCase()];
    return Number.isFinite(n) ? Math.round(n * 100 / (unit ?? (n >= 1000 ? 1000 : n >= 20 ? 100 : 1))) : null;
  };
  const metres = n => (n / 100).toFixed(2);

  // The bed that's chosen or new, as its form has it. Null when it isn't on the map or a box doesn't hold a number.
  function place() {
    if (!sheet() || !$('.hold', map.svg)) return null;
    const isRound = box('Shape').value === 'Round', w = side(box('Wide'));
    const bed = { x: cm(box('X')), y: cm(box('Y')), w, l: isRound ? w : side(box('Long')), t: isRound && adding() ? 0 : +box('Turn').value, round: isRound };
    return [bed.x, bed.y].includes(null) || !(bed.w > 0 && bed.l > 0) ? null : bed;
  }
  function fill(bed) {
    delete sheet().dataset.free;
    for (const [name, n] of [['X', bed.x], ['Y', bed.y], ['Wide', bed.w], ['Long', bed.l]]) if (box(name)) box(name).value = metres(n);
    box('Turn').value = bed.t;
    if (adding()) guess();
    const says = $('[data-turned]', sheet());
    if (says) says.textContent = bed.t || form() ? `Turned ${bed.t}°.` : '';
    draw(bed);
  }
  const scaled = (x, y) => `translate(${round(x)}px,${round(y)}px) scale(var(--u))`;
  function outline(shape, bed) {
    for (const [name, n] of [['x', -bed.w / 2], ['y', -bed.l / 2], ['width', bed.w], ['height', bed.l], ['rx', bed.round ? bed.w / 2 : 0]]) shape.setAttribute(name, n);
  }
  function draw(bed) {
    const its = $(form() ? 'a.b.chosen' : '.ghost', map.svg), hold = $('.hold', map.svg);
    if (!bed || !its) return;
    const transform = `translate(${bed.x} ${bed.y}) rotate(${bed.t})`;
    $('.body', its).setAttribute('transform', transform);
    hold.setAttribute('transform', transform);
    outline($('.shape', its), bed);
    $('.plots', its)?.setAttribute('transform', `translate(${-bed.w / 2} ${-bed.l / 2})`);
    const name = map.beds.find(b => b.el === its)?.names;
    if (name) $('.at', name).style.transform = scaled(bed.x, bed.y);
    hold.classList.toggle('round', bed.round);
    $('.turn', hold).style.transform = scaled(0, -bed.l / 2);
    $('.size', hold).style.transform = scaled(bed.w / 2, bed.l / 2);
    grips();
  }
  // Off a small one, or its middle would be under the handle.
  function grips() {
    const bed = map.edit && place();
    if (bed) $('.hold .size', map.svg).style.setProperty('--away', Math.max(0, 16 - Math.min(bed.w, bed.l) / 2 / map.u));
  }
  const inside = bed => { bed.x = clamp(Math.round(bed.x), 0, map.w); bed.y = clamp(Math.round(bed.y), 0, map.l); return bed; };

  // What a finger put down here would do, other than pan: nothing that isn't chosen is ever moved.
  function changing(event) {
    const grip = event.target.closest('[data-grip]')?.dataset.grip, bed = place(), isNew = Boolean(adding());
    if (isNew && !bed) return drawing(adding(), event);
    // A finger put down anywhere else moves the map, unless it's a new one's to go there.
    if (!bed || !(grip || isNew || event.target.closest('a[data-bed]')?.dataset.bed === $('a.b.chosen', map.svg)?.dataset.bed)) return null;
    if (foyer.offline()) { foyer.say(WHY); return null; }
    const [px, py] = at(event);
    let unsent = false;
    const moves = {
      bed: (dx, dy) => ({ ...bed, x: snap(bed.x + dx), y: snap(bed.y + dy) }),
      // The corner across from the handle stays where it is.
      size(dx, dy) {
        const [across, along] = turned([dx, dy], -bed.t);
        let w = clamp(snap(bed.w + across), LEAST, 5000), l = clamp(snap(bed.l + along), LEAST, 5000);
        if (bed.round) w = l = Math.max(w, l);
        const [mx, my] = turned([(w - bed.w) / 2, (l - bed.l) / 2], bed.t);
        return { ...bed, w, l, x: bed.x + mx, y: bed.y + my };
      },
      turn(dx, dy) {
        const degrees = Math.atan2(py + dy - bed.y, px + dx - bed.x) * 180 / Math.PI + 90;
        return { ...bed, t: (Math.round(degrees / TURN) * TURN % 360 + 360) % 360 };
      },
    };
    return {
      moved: false,
      move(finger) { const [x, y] = at(finger);
        // What the arrows did goes with it.
        if (!this.moved) { unsent = timer !== 0; clearTimeout(timer); timer = 0; }
        this.moved = true;
        fill(inside(moves[grip ?? 'bed'](x - px, y - py))); },
      done: isNew ? null : send,
      tap: isNew && !grip ? () => fill(inside({ ...bed, x: snap(px), y: snap(py) })) : null,
      stop() { fill(bed); if (!isNew && (unsent || skipped)) soon(); },
    };
  }

  // A new one's outline, drawn with a finger.
  function drawing(its, event) {
    const boxes = its.elements, isRound = () => boxes['New.Shape'].value === 'Round', [x0, y0] = at(event).map(snap);
    const names = ['X', 'Y', 'Wide', 'Long'].filter(name => boxes['New.' + name]), were = names.map(name => boxes['New.' + name].value);
    // A second finger makes it a pinch, and then nothing was drawn or moved.
    const stop = () => { names.forEach((name, i) => { boxes['New.' + name].value = were[i]; }); drawNew(); guess(); };
    return { stop, move(finger) {
      const [x1, y1] = at(finger).map(snap);
      let w = clamp(Math.abs(x1 - x0), LEAST, 5000), l = clamp(Math.abs(y1 - y0), LEAST, 5000);
      if (isRound()) w = l = Math.max(w, l);
      const middle = inside({ x: x0 + (x1 < x0 ? -w : w) / 2, y: y0 + (y1 < y0 ? -l : l) / 2 });
      for (const [name, n] of [['X', middle.x], ['Y', middle.y], ['Wide', w], ['Long', l]]) if (its.elements['New.' + name]) its.elements['New.' + name].value = metres(n);
      drawNew();
      guess();
    } };
  }
  function drawNew() {
    if (!adding()) return;
    const isRound = box('Shape').value === 'Round', w = side(box('Wide')), l = isRound ? w : side(box('Long')), known = w > 0 && l > 0;
    // Until someone has put it somewhere, it's wherever there's room for it.
    if (known && (!box('X').value || adding().dataset.free)) {
      const [x, y] = clear(w, l, isRound ? 0 : +box('Turn').value);
      [box('X').value, box('Y').value, adding().dataset.free] = [metres(x), metres(y), 'yes'];
    }
    for (const el of map.svg.querySelectorAll('.ghost, .hold')) el.toggleAttribute('hidden', !known);
    adding().classList.toggle('sized', known);
    draw(place());
  }
  // As near the middle of what's showing as nothing is, as Rules/Copies.Clear has it for the whole map.
  function clear(w, l, t) {
    const [a, b] = turned([w, l], t).map(Math.abs), [c, d] = turned([w, -l], t).map(Math.abs), [wide, high] = [Math.max(a, c) + 20, Math.max(b, d) + 20];
    const [x0, y0] = map.near ? [snap(map.x), snap(map.y)] : [snap(map.w / 2), snap(map.l / 2)], by = Math.max(20, snap(Math.max(map.w, map.l) / 40));
    let best = [x0, y0], least = Infinity;
    for (let i = -40; i <= 40; i++) for (let j = -40; j <= 40; j++) {
      const [x, y, far] = [x0 + i * by, y0 + j * by, i * i + j * j];
      if (far >= least || x < wide / 2 || y < high / 2 || x > map.w - wide / 2 || y > map.l - high / 2) continue;
      if (map.beds.every(o => Math.abs(o.x - x) >= (o.wide + wide) / 2 || Math.abs(o.y - y) >= (o.high + high) / 2)) [best, least] = [[x, y], far];
    }
    return best;
  }

  // Something to climb, from one end to the other. Once it's drawn, a finger on one of its ends moves that, and anywhere else moves the map.
  const line = () => $('form[data-line]')?.elements, ENDS = ['X1', 'Y1', 'X2', 'Y2'], ends = () => ENDS.map(name => cm(line()['Form.' + name]));
  function lining(event) {
    if (!line()) return null;
    const were = ENDS.map(name => line()['Form.' + name].value), said = line()['Form.Where'].value, now = ends(), spot = at(event);
    const known = !now.includes(null) && said === 'area:' + map.el.dataset.area, far = [0, 2].map(i => known ? Math.hypot(now[i] - spot[0], now[i + 1] - spot[1]) : Infinity), end = Math.min(...far) < 24 * map.u ? far.indexOf(Math.min(...far)) : -1;
    if (known && end < 0) return null;
    // What's been typed since the last drag is a step of its own.
    noted();
    const held = end < 0 ? null : now.slice(2 - 2 * end, 4 - 2 * end), put = ([x, y]) => [clamp(snap(x), 0, map.w), clamp(snap(y), 0, map.l)];
    const fillIn = values => { ENDS.forEach((name, i) => { line()['Form.' + name].value = values[i]; }); lined(); };
    return {
      stop() { line()['Form.Where'].value = said; fillIn(were); },
      done: noted,
      move(finger) {
        const to = put(at(finger)), from = held ?? put(spot);
        line()['Form.Where'].value = 'area:' + map.el.dataset.area;
        fillIn((end === 0 ? [...to, ...from] : [...from, ...to]).map(metres));
      },
    };
  }
  /** Where the line is now, and where it was before, if that's changed: for Undo. */
  function noted() {
    if (!line()) return;
    const now = [line()['Form.Where'].value, ...ENDS.map(name => line()['Form.' + name].value)];
    if (map.lineIs && String(map.lineIs.slice(1)) !== String(now.slice(1))) (map.lines ??= []).push(map.lineIs);
    map.lineIs = now;
    undoing();
  }
  const undoing = () => { const undo = $('[data-unlines]'); if (undo) undo.hidden = !map?.lines?.length; };
  addEventListener('change', event => { if (map?.line && event.target.form === $('form[data-line]')) noted(); });
  addEventListener('click', event => {
    if (!event.target.closest?.('[data-unline]') || !map?.line || !line()) return;
    noted();
    if (!map.lines?.length) return;
    const [said, ...were] = map.lineIs = map.lines.pop();
    line()['Form.Where'].value = said;
    ENDS.forEach((name, i) => { line()['Form.' + name].value = were[i]; });
    lined();
    undoing();
  });
  function lined() {
    const its = map?.line && $('[data-drawn]', map.svg), [x1, y1, x2, y2] = its ? ends() : [];
    if (!its) return;
    its.style.display = [x1, y1, x2, y2].includes(null) ? 'none' : '';
    if (its.style.display) return;
    // Its room stays, or the map would move under the finger.
    const said = $('[data-no-line]');
    if (said) said.style.visibility = 'hidden';
    // As Web/Parts/GardenMap.Drawn has it.
    if (its.dataset.drawn === 'box') {
      const box = $('.shape', its), [wide, high] = [Math.abs(x2 - x1), Math.abs(y2 - y1)], round = Boolean(line()['Form.Round']?.checked);
      for (const [name, value] of Object.entries({ x: Math.min(x1, x2), y: Math.min(y1, y2), width: wide, height: high, rx: round ? wide / 2 : 0, ry: round ? high / 2 : 0 })) box.setAttribute(name, value);
      its.querySelectorAll('.end').forEach((el, i) => { el.style.transform = i === 0 ? scaled(x1, y1) : scaled(x2, y2); });
      return;
    }
    const first = its.firstElementChild, tent = x1 === x2 && y1 === y2, d = `M${x1} ${y1}L${x2} ${y2}`;
    first.setAttribute('class', tent ? 'tent' : '');
    first.style.transform = tent ? scaled(x1, y1) : '';
    first.innerHTML = tent ? '<path d="M0 -11L10 8H-10z"/>' : `<path class="edge" d="${d}"/><path class="ln" d="${d}"/>`;
    its.querySelectorAll('.end').forEach((el, i) => { el.style.transform = i === 0 ? scaled(x1, y1) : scaled(x2, y2); });
  }

  // Presses run together: one change is sent once they stop.
  function step(x, y, t, by = STEP) {
    const bed = place();
    if (!bed) return;
    if (foyer.offline()) { foyer.say(WHY); return; }
    // On to the next step, that way.
    const on = (n, way, size) => way === 0 ? n : way > 0 ? (Math.floor(n / size) + 1) * size : (Math.ceil(n / size) - 1) * size;
    const next = (n, way) => by !== STEP ? n + way * by : on(n, way, STEP);
    fill(inside({ ...bed, x: next(bed.x, x), y: next(bed.y, y), t: ((Math.abs(t) === 1 ? on(bed.t, t, TURN) : bed.t + t) % 360 + 360) % 360 }));
    if (form()) soon();
  }
  function soon() { clearTimeout(timer); timer = setTimeout(send, 600); }
  function send() {
    clearTimeout(timer);
    timer = 0;
    const its = form();
    if (!its) return;
    if (sending) { again = true; return; }
    saving = true;
    its.requestSubmit($('[data-save]', its));
    saving = false;
  }
  // htmx names the button that last had the focus: an arrow, whose step would be taken twice.
  let saving = false;
  document.addEventListener('htmx:configRequest', event => {
    const save = saving && event.detail.elt === form() && $('[data-save]', form());
    if (save) event.detail.parameters[save.name] = save.value;
  });
  // Left before it was sent, it's sent all the same, from the revision this page has. With one still on its way that's an old one by the time it's heard, and it's refused: better lost than over someone else's, and said (unsaved).
  function leaving() {
    const its = form();
    if (!its || !(timer || again)) return;
    clearTimeout(timer);
    [timer, again] = [0, false];
    const said = new FormData(its), save = $('[data-save]', its);
    said.set(save.name, save.value);
    try { foyer.session.setItem(LEFT, JSON.stringify({ url: its.getAttribute('action'), was: placed(its) })); } catch { /* it just isn't said */ }
    const url = its.getAttribute('action'), worker = navigator.serviceWorker?.controller;
    if (worker) worker.postMessage({ move: { url, home: foyer.home, said: [...said].map(([name, value]) => [name, String(value)]) } });
    else fetch(url, { method: 'POST', body: said, keepalive: true, redirect: 'manual' }).catch(() => { });
  }
  // On the next page, whether what was sent on leaving is there. The page that sent it may never have heard.
  const LEFT = 'potager.left', placed = its => ['X', 'Y', 'Wide', 'Long', 'Turn'].map(name => +its.elements['Form.' + name]?.value).join(' ');
  let asking = false;
  async function unsaved() {
    let left = null;
    try { left = JSON.parse(foyer.session.getItem(LEFT)); } catch { /* as if there were none */ }
    if (asking) return;
    if (!left || foyer.offline()) { back(); return; }
    asking = true;
    let html = null, page = null;
    try {
      await new Promise(done => setTimeout(done, 1500));
      const answer = await fetch(left.url, { cache: 'no-store', headers: { Accept: 'text/html' } });
      if (!answer.ok) return;
      html = await answer.text();
      page = new DOMParser().parseFromString(html, 'text/html');
      const its = $('form[data-place]', page);
      foyer.session.removeItem(LEFT);
      if (its && placed(its) !== left.was) foyer.say("Your last move wasn't saved.");
    } catch { /* asked again on the next page */ } finally { asking = false; back(html, page); }
  }
  // Put away straight after a move, a phone stops what the page was sending, and may never come back to it: the worker sends it. Nothing else goes until it's known what became of that, or it
  // would be from an old revision; then the map is had again as it is.
  let away = false;
  function back(html, page) {
    if (!away) return;
    away = sending = false;
    const mine = form(), theirs = page && $('form[data-place]', page), same = theirs && mine && theirs.elements['Form.Id'].value === mine.elements['Form.Id'].value;
    if (same && !again && !timer && !down.size) { htmx.swap('#garden-edit', html, { swapStyle: 'outerHTML' }, { select: '#garden-edit' }); return; }
    if (same) heard(theirs, mine);
    if (again) { again = false; send(); } else go();
  }
  addEventListener('pagehide', leaving);
  addEventListener('popstate', leaving, true);
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) unsaved();
    else if (timer && !sending && form()) { leaving(); away = sending = true; }
  });
  // As it was when it was last heard from.
  function putBack() {
    clearTimeout(timer);
    timer = 0;
    [again, resend, after] = [false, false, null];
    const its = form();
    if (!its || !map) return;
    its.reset();
    its.elements['Form.Turn'].value = its.elements['Form.Turn'].dataset.was;
    const bed = place();
    if (bed) fill(bed);
  }
  // By its request: once it's answered, the form isn't on the page any more.
  let asked = null;
  const ours = event => asked !== null && event.detail.xhr === asked;

  // What the server has now, under what's been moved since.
  function heard(theirs, mine) {
    mine.elements['Form.Revision'].value = theirs.elements['Form.Revision'].value;
    for (const name of ['X', 'Y', 'Wide', 'Long']) mine.elements['Form.' + name].defaultValue = theirs.elements['Form.' + name].defaultValue;
    mine.elements['Form.Turn'].dataset.was = theirs.elements['Form.Turn'].value;
  }

  document.addEventListener('htmx:beforeRequest', event => { if (event.detail.elt?.matches?.('#garden-edit form')) { [sending, asked] = [true, event.detail.xhr]; typed.clear(); } });
  // After the shell's, which says whether it's an answer at all.
  document.addEventListener('htmx:beforeSwap', event => {
    const { detail } = event;
    if (!ours(event) || !detail.shouldSwap) return;
    sending = false;
    if (!detail.serverResponse.includes('id="garden-edit"')) { detail.shouldSwap = false; location.assign('/potager/garden/edit'); return; }
    skipped = Boolean(again || timer || down.size);
    if (!skipped) return;
    // Something has been moved since this was sent, or is about to be. It stays under the finger, and goes next, from what the server has now.
    const page = new DOMParser().parseFromString(detail.serverResponse, 'text/html'), theirs = $('form[data-place]', page), mine = form();
    if (theirs && mine && !$('[data-wrong]', page) && theirs.elements['Form.Id'].value === mine.elements['Form.Id'].value) {
      heard(theirs, mine);
      detail.shouldSwap = false;
      resend = again;
      again = false;
      return;
    }
    clearTimeout(timer);
    [timer, again, skipped, act] = [0, false, false, null];
  });
  document.addEventListener('htmx:afterRequest', event => {
    if (!ours(event)) return;
    sending = false;
    if (!event.detail.successful) { putBack(); retype(); }
    else if (resend) { resend = false; setTimeout(send); }
  });
  // What was ticked or typed while the form was being drawn again goes in the one that came, or in the same one when none did.
  const typed = new Map();
  function retype() {
    if (sending || !typed.size) return;
    for (const [name, now] of typed) {
      const its = sheet()?.elements[name];
      if (its) its[typeof now === 'boolean' ? 'checked' : 'value'] = now;
    }
    typed.clear();
    guess();
    if (form()) draw(place()); else if (adding()) drawNew();
  }
  document.addEventListener('htmx:afterSettle', () => { retype(); setup(); go(); });
  // What was tapped while something was still being sent.
  function go() {
    if (!after || sending || timer || again) return;
    const then = after;
    after = null;
    setTimeout(then);
  }

  // What one this size would hold, in the words the server has: Rules/Planters.About.
  function guess() {
    for (const says of document.querySelectorAll('[data-guess]')) {
      const { guess: name, per, round: isRound } = says.dataset, its = says.closest('form').elements, w = side(its[name + '.Wide']), l = isRound ? w : side(its[name + '.Long']);
      const litres = (isRound ? Math.PI / 4 : 1) * w * l / 10000 * per, to = litres < 50 ? 5 : 10;
      says.textContent = w > 0 && l > 0 ? `Not sure: use about ${clamp(Math.round(litres / to) * to, 5, 2000)} litres, an estimate for this size` : 'Not sure: use an estimate for its size';
    }
  }
  document.addEventListener('input', event => {
    if (/\.(Wide|Long)$/.test(event.target.name)) guess();
    if (event.target.form?.matches('[data-line]')) lined();
    if (!map?.edit) return;
    if (sending && event.target.form === sheet()) typed.set(event.target.name, event.target.type === 'checkbox' ? event.target.checked : event.target.value);
    if (event.target.form === form()) draw(place()); else if (event.target.form === adding()) drawNew();
  });
  addEventListener('submit', event => {
    const its = event.target;
    // Another size may not have room where the last one did.
    if (map?.edit && its.dataset?.free && event.submitter?.id.startsWith('is-')) box('X').value = box('Y').value = '';
    // Pressing Save sends what the arrows did too.
    if (its === form()) { clearTimeout(timer); timer = 0; }
  }, true);
  const KEYS = { ArrowLeft: [-1, 0, 0], ArrowRight: [1, 0, 0], ArrowUp: [0, -1, 0], ArrowDown: [0, 1, 0] };
  document.addEventListener('keydown', event => {
    if (!map?.edit || event.ctrlKey || event.metaKey || event.altKey || !KEYS[event.key] || event.target.closest?.('input, select, textarea, details, dialog') || !place()) return;
    event.preventDefault();
    step(...KEYS[event.key], event.shiftKey ? 100 : STEP);
  });

  // ---- Without a connection ----

  function grey() {
    for (const link of document.querySelectorAll('[data-online]')) {
      const off = foyer.offline(), why = link.nextElementSibling?.matches('.why') ? link.nextElementSibling : null;
      link.classList.toggle('greyed', off);
      if (off) link.setAttribute('aria-disabled', 'true'); else link.removeAttribute('aria-disabled');
      // Said once, beside the first.
      if (off && !why && !document.querySelector('.why')) link.after(Object.assign(document.createElement('span'), { className: 'why', textContent: link.dataset.online }));
      if (!off) why?.remove();
    }
  }
  addEventListener('offline', () => setTimeout(grey));
  document.addEventListener('foyer:back', () => { setTimeout(grey); unsaved(); });

  foyer.onPage(() => { setup(); grey(); unsaved(); });
})();
