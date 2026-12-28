// Says what's under a finger, the pointer, or the arrow keys, above a plot. Every figure is in the page's table as well.
(() => {
  'use strict';
  const marks = plot => [...plot.querySelectorAll('[data-say]')];
  const show = (plot, mark) => {
    if (!mark || mark.classList.contains('on')) return;
    plot.querySelector('.on')?.classList.remove('on');
    mark.classList.add('on');
    plot.querySelector('.readout').textContent = mark.dataset.say;
  };
  const nearest = (plot, x, y) => {
    const dots = !plot.querySelector('.slot'), even = plot.classList.contains('rows'), quiet = plot.querySelector('.quiet');
    let best, least = Infinity;
    for (const mark of marks(plot)) {
      const r = mark.getBoundingClientRect(), far = Math.hypot(x - (r.left + r.width / 2), dots && !quiet ? (y - (r.top + r.height / 2)) / (even ? 1 : 4) : 0);
      if (far < least) [best, least] = [mark, far];
    }
    return best;
  };
  const at = event => {
    const area = event.target.closest?.('.fd .plot .area');
    if (area) show(area.closest('.plot'), nearest(area, event.clientX, event.clientY));
  };
  for (const moved of ['pointerdown', 'pointermove']) document.addEventListener(moved, at, { passive: true });
  document.addEventListener('keydown', event => {
    const step = { ArrowLeft: -1, ArrowRight: 1 }[event.key], area = event.target;
    if (!step || !area.matches?.('.fd .plot .area')) return;
    const all = marks(area), now = all.findIndex(m => m.classList.contains('on'));
    show(area.closest('.plot'), all[now < 0 ? all.length - 1 : Math.min(all.length - 1, Math.max(0, now + step))]);
    event.preventDefault();
  });
  const ready = () => { for (const area of document.querySelectorAll('.fd .plot .area:not([tabindex])')) { area.tabIndex = 0; area.removeAttribute('aria-hidden'); area.setAttribute('role', 'group'); area.setAttribute('aria-label', 'Chart: the arrow keys read each mark'); } };
  // Drawn again while someone's reading it: the same mark, and the keys still in the same plot.
  document.addEventListener('feeding:swapped', ({ detail: { old, fresh, focused } }) => {
    ready();
    const now = [...fresh.querySelectorAll('.plot')];
    [...old.querySelectorAll('.plot')].forEach((plot, n) => {
      if (!now[n]) return;
      const on = marks(plot).findIndex(m => m.classList.contains('on'));
      if (on >= 0) show(now[n], marks(now[n])[on]);
      if (focused && plot.contains(focused)) now[n].querySelector('.area')?.focus({ preventScroll: true });
    });
  });
  // Turning something on or off is a new page: the place on it is kept, and the focus on what was pressed.
  let pressed = null;
  document.addEventListener('click', event => {
    const chip = event.target.closest?.('.fd .chips a');
    pressed = chip && { id: chip.id, top: window.feedingScrolls().scrollTop };
  }, true);
  document.addEventListener('foyer:page', () => {
    const was = pressed;
    pressed = null;
    // After the shell has gone to the top.
    if (was) requestAnimationFrame(() => {
      document.getElementById(was.id)?.focus({ preventScroll: true });
      window.feedingScrolls().scrollTop = was.top;
    });
  });
  // A picture of the chart to keep or send, as it looks now. It's drawn from what's on the page box by box and word by word: a page can't
  // be photographed by its own script, and a browser that draws HTML inside an SVG won't always give the picture back.
  const corner = (said, box) => Math.min(...(said.match(/[\d.]+(px|%)/g) ?? ['0px']).map(n => n.endsWith('%') ? parseFloat(n) / 100 * box.width : parseFloat(n)), box.width / 2, box.height / 2);
  const clear = colour => /^transparent$|^rgba\(.*,\s*0\)$|\/\s*0\)$/.test(colour);
  const shape = (to, style, box, more = 0) => {
    to.beginPath();
    const cut = style.clipPath.match(/^polygon\((.*)\)$/);
    if (cut) for (const [x, y] of cut[1].split(',').map(at => at.trim().split(/\s+/).map(n => parseFloat(n) / 100))) to.lineTo(box.left + x * box.width, box.top + y * box.height);
    else to.roundRect(box.left - more, box.top - more, box.width + 2 * more, box.height + 2 * more,
      [style.borderTopLeftRadius, style.borderTopRightRadius, style.borderBottomRightRadius, style.borderBottomLeftRadius].map(r => { const round = corner(r, box); return round && round + more; }));
    to.closePath();
  };
  const line = (to, colour, width, dashes, points) => {
    to.strokeStyle = colour;
    to.lineWidth = width;
    to.setLineDash(dashes);
    to.beginPath();
    for (const [x, y] of points) to.lineTo(x, y);
    to.stroke();
    to.setLineDash([]);
  };
  const words = (to, text, style) => {
    to.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
    to.fillStyle = style.color;
    const range = document.createRange();
    for (const word of text.data.matchAll(/\S+/g)) {
      range.setStart(text, word.index);
      range.setEnd(text, word.index + word[0].length);
      const box = range.getClientRects()[0];
      if (!box) continue;
      // Figures all as wide as each other aren't a thing here, so a word is spaced out to the width it has on the page.
      to.letterSpacing = '0px';
      const its = to.measureText(word[0]);
      to.letterSpacing = `${(box.width - its.width) / word[0].length}px`;
      to.fillText(word[0], box.left, box.top + (box.height + its.fontBoundingBoxAscent - its.fontBoundingBoxDescent) / 2);
      if (style.textDecorationLine.includes('line-through')) to.fillRect(box.left, box.top + box.height / 2, box.width, 1);
    }
  };
  const draw = (to, element, strength) => {
    const style = getComputedStyle(element), box = element.getBoundingClientRect();
    if (style.display === 'none' || style.visibility === 'hidden' || element.matches('.unseen, .span') || !(strength *= +style.opacity)) return;
    to.globalAlpha = strength;
    const ring = style.clipPath === 'none' && style.boxShadow.match(/^(.*\)) 0px 0px 0px ([\d.]+)px$/);
    if (ring) { shape(to, style, box, parseFloat(ring[2])); to.fillStyle = ring[1]; to.fill(); }
    if (!clear(style.backgroundColor)) { shape(to, style, box); to.fillStyle = style.backgroundColor; to.fill(); }
    // The hours down a chart with a row for each day.
    if (element.matches('.area.rows')) {
      const colour = getComputedStyle(element.querySelector('.tick') ?? element).borderTopColor;
      for (const part of [0, .25, .5, .75]) line(to, colour, 1, [], [[box.left + part * box.width + .5, box.top], [box.left + part * box.width + .5, box.bottom]]);
    }
    const edges = ['Top', 'Right', 'Bottom', 'Left'].map(side => ({ width: style[`border${side}Style`] === 'none' ? 0 : parseFloat(style[`border${side}Width`]), colour: style[`border${side}Color`], dashes: style[`border${side}Style`] === 'dashed' ? [4, 3] : [] }));
    const [top, right, bottom, left] = edges;
    if (edges.every(e => e.width > 0)) {
      const half = top.width / 2;
      shape(to, style, { left: box.left + half, top: box.top + half, width: box.width - top.width, height: box.height - top.width });
      to.strokeStyle = top.colour; to.lineWidth = top.width; to.setLineDash(top.dashes); to.stroke(); to.setLineDash([]);
    } else {
      const sides = [[top, 0, 0, 1, 0, 0, 1], [right, 1, 0, 1, 1, -1, 0], [bottom, 0, 1, 1, 1, 0, -1], [left, 0, 0, 0, 1, 1, 0]];
      for (const [edge, x1, y1, x2, y2, dx, dy] of sides) if (edge.width > 0) {
        const at = (x, y) => [box.left + x * box.width + dx * edge.width / 2, box.top + y * box.height + dy * edge.width / 2];
        line(to, edge.colour, edge.width, edge.dashes, [at(x1, y1), at(x2, y2)]);
      }
    }
    for (const child of element.childNodes) {
      to.globalAlpha = strength;
      if (child.nodeType === Node.TEXT_NODE) words(to, child, style);
      else if (child.localName === 'svg') {
        const whole = child.getBoundingClientRect();
        for (const drawn of child.querySelectorAll('polyline')) {
          const its = getComputedStyle(drawn);
          to.globalAlpha = strength * its.opacity;
          to.lineJoin = 'round';
          line(to, its.stroke, parseFloat(its.strokeWidth), its.strokeDasharray === 'none' ? [] : its.strokeDasharray.split(/[ ,]+/).map(parseFloat),
            drawn.getAttribute('points').trim().split(/\s+/).map(p => p.split(',').map(n => n / 100)).map(([x, y]) => [whole.left + x * whole.width, whole.top + y * whole.height]));
        }
      } else if (child.nodeType === Node.ELEMENT_NODE) draw(to, child, strength);
    }
  };
  const picture = button => {
    const page = document.getElementById('chart'), section = page.querySelector('#live-chart > section'), heading = page.querySelector('h1');
    // The days are said under the name, in place of the row for going to others.
    const span = section.querySelector('.span'), when = span?.querySelector('.n'), whole = section.getBoundingClientRect(), edge = parseFloat(getComputedStyle(section).paddingLeft);
    const cut = span ? span.getBoundingClientRect().bottom - whole.top - edge / 2 : 0, box = { left: whole.left, top: whole.top + cut, width: whole.width, height: whole.height - cut };
    const name = getComputedStyle(heading), size = parseFloat(name.fontSize), above = Math.ceil(size * 1.6 + (when ? 14 : 0));
    // Twice its size, unless that's more than a phone will hold.
    const scale = Math.min(2, Math.sqrt(16e6 / (box.width * (box.height + above))));
    const canvas = document.createElement('canvas');
    [canvas.width, canvas.height] = [Math.round(box.width * scale), Math.round((box.height + above) * scale)];
    const to = canvas.getContext('2d');
    to.scale(scale, scale);
    for (let e = section; e; e = e.parentElement) if (!clear(getComputedStyle(e).backgroundColor)) { to.fillStyle = getComputedStyle(e).backgroundColor; break; }
    to.fillRect(0, 0, box.width, box.height + above);
    to.fillStyle = name.color;
    to.font = `${name.fontWeight} ${name.fontSize} ${name.fontFamily}`;
    to.textBaseline = 'alphabetic';
    // And whose, when there are several: a picture is looked at away from its page.
    to.fillText(page.dataset.whose ? `${heading.textContent}, ${page.dataset.whose}` : heading.textContent, edge, size * 1.2, box.width - 2 * edge);
    if (when) {
      const its = getComputedStyle(when);
      to.fillStyle = its.color;
      to.font = `${its.fontWeight} ${its.fontSize} ${its.fontFamily}`;
      to.fillText(when.textContent, edge, size * 1.2 + 22);
    }
    // Not the part of the row that's left out.
    to.beginPath();
    to.rect(0, above, box.width, box.height);
    to.clip();
    to.translate(-box.left, above - box.top);
    draw(to, section, 1);
    // Not toBlob: now and then Chromium never answers it on a page only just opened, and the press did nothing.
    const [kind, said] = canvas.toDataURL('image/png').split(';base64,');
    if (!said) throw new Error('no picture');
    const file = new Blob([Uint8Array.from(atob(said), c => c.charCodeAt(0))], { type: kind.slice(5) });
    const link = Object.assign(document.createElement('a'), { href: URL.createObjectURL(file), download: `${page.dataset.picture}.png` });
    link.click();
    // Some browsers are still reading it after the click.
    setTimeout(() => URL.revokeObjectURL(link.href), 60000);
    button.textContent = 'Download picture';
  };
  // The button is made here, as it can't work without this, and only when there's something drawn.
  const offered = () => {
    const there = document.getElementById('chart-picture'), drawn = document.querySelector('#chart .plot');
    if (!drawn) there?.remove();
    else if (!there) document.querySelector('#chart > .btns')?.append(Object.assign(document.createElement('button'), { id: 'chart-picture', type: 'button', className: 'btn', textContent: 'Download picture' }));
  };
  document.addEventListener('click', event => {
    const button = event.target.closest?.('#chart-picture');
    if (!button) return;
    try { picture(button); } catch { button.textContent = 'No picture could be made. Try again'; }
  });
  const set = () => { ready(); offered(); };
  set();
  for (const came of ['htmx:afterSettle', 'htmx:historyRestore', 'feeding:fresh']) document.addEventListener(came, set);
})();
