// The tooltip of every chart: what each line or column holds at the date under the pointer, finger or arrow keys.
// - The server wrote every date and amount into the page already, and this only shows them: no sums and no rounding here. A date's
//   figures are in the <title> of its .hit column, as "Jan 2027: Forecast $15,820; Goal $18,000". A small chart has them in data-dates
//   and data-values instead. Where a line is at each date is read back from its path.
// - Without this script those <title>s are the browser's own tooltips. Here they are taken away once read, so there is only ever one.
// - Names come from people: they are only ever set as text, or copied from the legend.
(function () {
  'use strict';

  var SVG = 'http://www.w3.org/2000/svg', EDGE = 8, APART = 14, SAY_AFTER = 150, SLOP = 8;
  var CHARTS = '.chart[data-series]';
  var read = new WeakMap(); // what each drawing holds, by its svg
  var current = null;       // { plot, svg, at, by }: by is 'mouse', 'touch' or 'keys'
  var pressed = null, saying = null, mouse = { x: -1, y: -1 }, resting = false, width = window.innerWidth;

  function make(name, className, parent) {
    var el = document.createElement(name);
    el.className = className;
    if (parent) parent.append(el);
    return el;
  }
  function draw(name, attributes, parent) {
    var el = document.createElementNS(SVG, name);
    Object.keys(attributes).forEach(function (key) { el.setAttribute(key, attributes[key]); });
    parent.append(el);
    return el;
  }
  // These sit beside #app, which is what a page swap replaces.
  var tip = make('div', 'chart-tip', document.body);
  tip.hidden = true;
  tip.setAttribute('aria-hidden', 'true');
  var spoken = make('div', 'visually-hidden', document.body);
  spoken.setAttribute('aria-live', 'polite');

  // ---- What a drawing holds ----

  // "Jan 2027: Forecast $15,820; Goal $18,000", or with parts, "Money in $100 (Alex $60, Sam $40); Money out $50 (Alex $30, Sam $20)",
  // by the names it can have. They are taken in turn, so a name may hold any character.
  function parse(text, names) {
    var colon = text.indexOf(': '), rest = text.slice(colon + 2), values = [];
    names.forEach(function (name, i) {
      var amount = rest.indexOf(name + ' ') === 0 ? /^[^\s\d$]?\$\d[\d,]*(\.\d+)?(?=$|; |, | \(|\))/.exec(rest.slice(name.length + 1)) : null;
      if (!amount) return; // nothing for it at this date
      values[i] = amount[0];
      rest = rest.slice(name.length + 1 + amount[0].length).replace(/^(\); |; |, | \(|\))/, '');
    });
    return { date: text.slice(0, colon), values: values };
  }

  // The places on a line, one for each date: M and L give one, and so does each step's H and V. A last H only carries the line on.
  function places(path) {
    var found = [], across = 0;
    (path.getAttribute('d').match(/[MLHV][^MLHV]*/g) || []).forEach(function (part) {
      var numbers = part.slice(1).trim().split(/[\s,]+/).map(Number);
      if (part[0] === 'H') across = numbers[0];
      else if (part[0] === 'V') found.push({ x: across, y: numbers[0] });
      else found.push({ x: numbers[0], y: numbers[1] });
    });
    return found;
  }

  function modelOf(svg) {
    var model = read.get(svg);
    if (model) return model;
    var chart = svg.closest(CHARTS), hits = Array.from(svg.querySelectorAll('.hit'));
    var series = JSON.parse(chart.dataset.series).map(function (one) {
      var path = one[1] === null ? null : svg.querySelector('path.line' + one[1].split(' ').filter(Boolean).map(function (c) { return '.' + CSS.escape(c); }).join(''));
      return { name: one[0], look: one[1], part: !!one[2], places: path && places(path) };
    });
    var names = series.map(function (s) { return s.name; });
    var line = series.find(function (s) { return s.places; });
    var points;
    if (hits.length) {
      points = hits.map(function (hit, i) {
        var from = hit.x.baseVal.value, wide = hit.width.baseVal.value;
        var point = parse(hit.querySelector('title').textContent, names);
        point.x = line ? line.places[i].x : from + wide / 2;
        point.from = from;
        point.half = line ? 0 : wide / 2;
        point.hit = hit;
        return point;
      });
    } else {
      var dates = chart.dataset.dates.split('|');
      points = chart.dataset.values.split('|').map(function (value, i) {
        var x = line.places[i].x;
        return { date: dates[i], values: value.split(';'), x: x, from: i ? (line.places[i - 1].x + x) / 2 : x, half: 0 };
      });
    }

    var ahead = Number(chart.dataset.ahead || points.length);
    points.forEach(function (point, i) { point.ahead = i >= ahead; });
    var box = svg.viewBox.baseVal;
    model = {
      series: series, points: points, wide: box.width,
      top: hits.length ? hits[0].y.baseVal.value : 0,
      bottom: hits.length ? hits[0].y.baseVal.value + hits[0].height.baseVal.value : box.height
    };
    // The browser would show these after a moment, and the chart's own name wherever a column has none.
    var name = svg.querySelector(':scope > title');
    if (name) { svg.setAttribute('aria-label', name.textContent); svg.removeAttribute('aria-labelledby'); }
    svg.querySelectorAll('title').forEach(function (title) { title.remove(); });
    read.set(svg, model);
    return model;
  }

  function nearest(svg, clientX) {
    var model = modelOf(svg), box = svg.getBoundingClientRect(), x = (clientX - box.left) * model.wide / box.width;
    var at = model.points.length - 1;
    while (at > 0 && model.points[at].from > x) at--;
    return at;
  }

  // ---- Showing it ----

  // As the legend has it. A chart with one line has no legend, so its key is drawn as the line or column itself is.
  function label(svg, series) {
    var legend = svg.closest(CHARTS).previousElementSibling;
    var key = legend && legend.matches('.legend') && Array.from(legend.children).find(function (one) { return one.textContent.trim() === series.name.trim(); });
    if (key) return key.cloneNode(true);
    var words = make('span', 'key');
    var drawn = series.look !== null && Array.from(svg.querySelectorAll(series.places ? '.line' : 'path, rect')).find(function (el) { return el.matches(series.look ? '.' + series.look.split(' ').map(CSS.escape).join('.') : '.line'); });
    if (drawn && /^col-/.test(series.look)) make('span', 'key-box ' + series.look.replace('col-in', '').replace('col-out', 'hatch'), words);
    else if (drawn) {
      var look = getComputedStyle(drawn), sample = draw('svg', { viewBox: '0 0 26 8' }, words);
      var mark = series.places ? draw('path', { d: 'M1 4H25' }, sample) : draw('rect', { x: 9, width: 8, height: 8, rx: 1 }, sample);
      ['fill', 'stroke', 'strokeWidth', 'strokeDasharray'].forEach(function (part) { mark.style[part] = look[part]; });
    }
    words.append(series.name);
    return words;
  }

  function show(plot, svg, at, by) {
    var model = modelOf(svg), point = model.points[at];
    if (current && current.svg === svg && current.at === at && !tip.hidden) { current.by = by; return; }
    unmark();
    current = { plot: plot, svg: svg, at: at, by: by };

    tip.replaceChildren();
    var head = make('p', 'chart-tip-date', tip);
    head.append(point.date);
    if (point.ahead) make('span', 'chart-tip-ahead', head).textContent = 'forecast';
    var marks = draw('g', { 'class': 'chart-at' }, svg), ys = [];
    if (point.half) point.hit.parentNode.classList.add('is-at');
    else draw('line', { x1: point.x, x2: point.x, y1: model.top, y2: model.bottom }, marks);
    model.series.forEach(function (series, i) {
      if (point.values[i] === undefined) return;
      tip.append(label(svg, series));
      if (series.part) tip.lastChild.classList.add('chart-tip-part');
      make('span', 'chart-tip-value', tip).textContent = point.values[i];
      if (series.places) ys.push([series, series.places[at].y]);
    });
    // The first line is drawn over the others, and so is its dot.
    ys.reverse().forEach(function (one) { draw('circle', { 'class': ('dot ' + one[0].look).trim(), cx: point.x, cy: one[1], r: 5 }, marks); });
    place(model, point, ys.map(function (one) { return one[1]; }));
  }

  // Beside the point and never over it, or above the drawing when neither side has room. A finger hides what is beside it, so there it
  // goes above first. Everything is kept within the window.
  function place(model, point, ys) {
    tip.style.left = tip.style.top = '0';
    tip.hidden = false;
    var box = current.svg.getBoundingClientRect(), scale = box.width / model.wide;
    var wide = tip.offsetWidth, high = tip.offsetHeight, right = document.documentElement.clientWidth - EDGE, low = window.innerHeight - EDGE;
    var x = box.left + point.x * scale, gap = point.half * scale + APART, top = box.top + model.top * scale;
    var side = x + gap + wide <= right ? x + gap : x - gap - wide >= EDGE ? x - gap - wide : null;
    var above = top - EDGE - high, below = box.top + model.bottom * scale + EDGE, left, down;
    if (side !== null && !(current.by === 'touch' && above >= EDGE)) {
      left = side;
      down = Math.max(EDGE, Math.min(top, low - high));
    } else {
      left = Math.max(EDGE, Math.min(x - wide / 2, right - wide));
      var middle = box.top + scale * (ys.length ? (Math.min.apply(null, ys) + Math.max.apply(null, ys)) / 2 : model.top);
      down = above >= EDGE ? above : below + high <= low ? below : middle > window.innerHeight / 2 ? EDGE : low - high;
    }
    // Within the page, so that it moves with the chart as the page scrolls.
    tip.style.left = left + window.scrollX + 'px';
    tip.style.top = down + window.scrollY + 'px';
  }

  function unmark() {
    if (!current) return;
    current.svg.querySelectorAll('.chart-at').forEach(function (el) { el.remove(); });
    current.svg.querySelectorAll('.is-at').forEach(function (el) { el.classList.remove('is-at'); });
  }
  function hide() {
    unmark();
    current = null;
    tip.hidden = true;
    clearTimeout(saying);
    spoken.textContent = '';
  }

  // Once the keys rest, so that holding one down doesn't read out every month on the way.
  function say(svg, at) {
    clearTimeout(saying);
    saying = setTimeout(function () {
      var model = modelOf(svg), point = model.points[at];
      spoken.textContent = point.date + (point.ahead ? ', forecast' : '') + '. ' + model.series.map(function (series, i) {
        return point.values[i] === undefined ? '' : series.name + ' ' + point.values[i] + '. ';
      }).join('');
    }, SAY_AFTER);
  }

  // ---- Pointer ----

  function plotOf(target) { return target instanceof Element ? target.closest('[data-plot]') : null; }
  function point(event, by) {
    var plot = plotOf(event.target);
    if (plot) show(plot, plot.querySelector('svg'), nearest(plot.querySelector('svg'), event.clientX), by);
    return plot;
  }

  function hover(event) {
    if (event.pointerType === 'touch') return;
    // A new page under a mouse that hasn't moved: nobody is pointing at anything on it yet.
    if (resting && event.clientX === mouse.x && event.clientY === mouse.y) return;
    resting = false;
    mouse = { x: event.clientX, y: event.clientY };
    if (!point(event, 'mouse') && current && current.by === 'mouse') hide();
  }
  document.addEventListener('pointerover', hover, { passive: true });
  document.addEventListener('pointermove', function (event) {
    if (event.pointerType !== 'touch') hover(event);
    else if (pressed && pressed.id === event.pointerId) {
      // CSS leaves up and down to the browser, which cancels the pointer, but only after the first few moves.
      var across = Math.abs(event.clientX - pressed.x), down = Math.abs(event.clientY - pressed.y);
      if (across > SLOP && across > down) pressed.along = true;
      if (across > SLOP || down > SLOP) pressed.moved = true;
      if (pressed.along) point(event, 'touch');
    }
  }, { passive: true });
  document.documentElement.addEventListener('pointerleave', function () { if (current && current.by === 'mouse') hide(); });

  document.addEventListener('pointerdown', function (event) {
    var plot = plotOf(event.target);
    if (current && current.plot !== plot) hide();
    pressed = plot && event.pointerType === 'touch' && event.isPrimary ? { id: event.pointerId, x: event.clientX, y: event.clientY } : null;
  }, { passive: true });
  document.addEventListener('pointerup', function (event) {
    if (pressed && pressed.id === event.pointerId && (pressed.along || !pressed.moved)) point(event, 'touch');
    pressed = null;
  }, { passive: true });
  document.addEventListener('pointercancel', function () { pressed = null; }, { passive: true });

  // ---- Keyboard ----

  document.addEventListener('focusin', function (event) {
    var plot = event.target.matches('[data-plot]') ? event.target : null;
    if (!plot || !plot.matches(':focus-visible') || (current && current.plot === plot)) return;
    show(plot, plot.querySelector('svg'), 0, 'keys');
    say(plot.querySelector('svg'), 0);
  });
  document.addEventListener('focusout', function (event) {
    if (current && current.by === 'keys' && current.plot === event.target) hide();
  });
  document.addEventListener('keydown', function (event) {
    if (event.key === 'Escape') { if (current) hide(); return; }
    if (!event.target.matches('[data-plot]') || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
    var plot = event.target, svg = plot.querySelector('svg'), last = modelOf(svg).points.length - 1;
    var at = current && current.plot === plot ? current.at : null;
    var to = { ArrowLeft: at === null ? last : at - 1, ArrowRight: at === null ? 0 : at + 1, Home: 0, End: last }[event.key];
    if (to === undefined) return;
    event.preventDefault();
    to = Math.max(0, Math.min(last, to));
    show(plot, svg, to, 'keys');
    say(svg, to);
  });

  // ---- Pages ----

  // Each drawing is one tab stop. Of a chart's two, the one that isn't shown can't be reached.
  function prepare() {
    if (current && !current.svg.isConnected) hide();
    document.querySelectorAll(CHARTS + ' svg').forEach(function (svg) {
      var plot = svg.parentElement, name = svg.querySelector(':scope > title');
      if (plot.hasAttribute('data-plot') || !name) return;
      plot.setAttribute('data-plot', '');
      plot.tabIndex = 0;
      plot.setAttribute('role', 'application'); // so that a screen reader passes the arrow keys on
      plot.setAttribute('aria-roledescription', 'chart');
      plot.setAttribute('aria-label', name.textContent.replace(/\.?$/, '.') + ' Left and right arrow keys read each date.');
    });
  }
  document.addEventListener('prospera:shown', function () { hide(); resting = true; prepare(); });
  document.addEventListener('htmx:load', prepare);
  window.addEventListener('resize', function () {
    // An iPhone's address bar coming and going changes only the height.
    if (width !== window.innerWidth) hide();
    width = window.innerWidth;
  });
  prepare();
})();
