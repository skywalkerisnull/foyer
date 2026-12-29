// Two things for every chart: a tooltip with what each line or column holds at the date under the pointer, finger or arrow keys, and
// under a long one, a map of all of it with a window to move over the part that is drawn (ChartWindow.razor).
// - The server wrote every date and amount into the page already, and this only shows them: no sums and no rounding here. A date's
//   figures are in the <title> of its .hit column, as "Jan 2027: Forecast $15,820; Goal $18,000". A small chart has them in data-dates
//   and data-values instead. Where a line is at each date is read back from its path.
// - The narrow money flow picture (FlowChart.razor) has no dates: what is touched or pointed at says its own name and amounts, from its
//   data-name and data-told.
// - Without this script those <title>s are the browser's own tooltips. Here they are taken away once read, so there is only ever one.
// - Names come from people: they are only ever set as text, or copied from the legend.
(function () {
  'use strict';

  var SVG = 'http://www.w3.org/2000/svg', EDGE = 8, APART = 14, SAY_AFTER = 150, SLOP = 8;
  var CHARTS = '.chart[data-series]';
  var read = new WeakMap(); // what each drawing holds, by its svg
  var maps = new WeakMap(), kept = new Map(); // each chart's window, and where the windows on this page are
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
  // These sit beside #app, which is what a page swap replaces, or in the panel that is open over it with the chart: only what is in
  // that can be seen and read out.
  var tip = make('div', 'chart-tip');
  tip.hidden = true;
  tip.setAttribute('aria-hidden', 'true');
  var spoken = make('div', 'visually-hidden');
  spoken.setAttribute('aria-live', 'polite');
  // There before it says anything, or it isn't read out. Not before there is a page of Prospera's.
  function join() { if (!spoken.isConnected && document.querySelector('main.prospera')) window.prosperaBeside().append(tip, spoken); }
  join();
  document.addEventListener('foyer:page', join);

  // ---- What a drawing holds ----

  // "Jan 2027: Forecast $15,820; Goal $18,000", or with parts, "Money in $100 (Alex $60, Sam $40); Money out $50 (Alex $30, Sam $20)",
  // or a range, "Household $52,000; Likely $41,000 to $63,000", by the names it can have. They are taken in turn, so a name may hold any character.
  function parse(text, names) {
    var colon = text.indexOf(': '), rest = text.slice(colon + 2), values = [];
    names.forEach(function (either, i) {
      // A line that becomes a forecast has another name up to then.
      var name = either.find(function (one) { return rest.indexOf(one + ' ') === 0; });
      var amount = name !== undefined ? /^[^\s\d$]?\$\d[\d,]*(\.\d+)?( to [^\s\d$]?\$\d[\d,]*(\.\d+)?)?(?=$|; |, | \(|\))/.exec(rest.slice(name.length + 1)) : null;
      if (!amount) return; // nothing for it at this date
      values[i] = amount[0];
      rest = rest.slice(name.length + 1 + amount[0].length).replace(/^(\); |; |, | \(|\))/, '');
    });
    return { date: text.slice(0, colon), values: values };
  }

  function amounts(text) { return text.split(';').map(function (one) { return one || undefined; }); }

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
      return { name: one[0], look: one[1], part: !!one[2], past: one[3], places: path && places(path) };
    });
    var names = series.map(function (s) { return s.past ? [s.past, s.name] : [s.name]; });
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
        return { date: dates[i], values: amounts(value), x: x, from: i ? (line.places[i - 1].x + x) / 2 : x, half: 0 };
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
  function nameAt(series, point) { return series.past && !point.ahead ? series.past : series.name; }
  function label(svg, series, point) {
    var name = nameAt(series, point);
    var legend = svg.closest(CHARTS).previousElementSibling;
    var key = legend && legend.matches('.legend') && Array.from(legend.children).find(function (one) { return one.textContent.trim() === (series.past ? series.past + ', then ' + series.name[0].toLowerCase() + series.name.slice(1) : series.name).trim(); });
    if (key) {
      key = key.cloneNode(true);
      if (series.past) key.lastChild.data = name;
      return key;
    }
    var words = make('span', 'key');
    var drawn = series.look !== null && Array.from(svg.querySelectorAll(series.places ? '.line' : 'path, rect')).find(function (el) { return el.matches(series.look ? '.' + series.look.split(' ').map(CSS.escape).join('.') : '.line'); });
    if (drawn && /^col-/.test(series.look)) make('span', 'key-box ' + series.look.replace('col-in', '').replace('col-out', 'hatch'), words);
    else if (drawn) {
      var look = getComputedStyle(drawn), sample = draw('svg', { viewBox: '0 0 26 8' }, words);
      var mark = series.places ? draw('path', { d: 'M1 4H25' }, sample) : draw('rect', { x: 9, width: 8, height: 8, rx: 1 }, sample);
      ['fill', 'stroke', 'strokeWidth', 'strokeDasharray'].forEach(function (part) { mark.style[part] = look[part]; });
    }
    words.append(name);
    return words;
  }

  function show(plot, svg, at, by) {
    var model = modelOf(svg), point = model.points[at];
    if (current && current.svg === svg && current.at === at && !tip.hidden) { current.by = by; return; }
    var home = svg.closest('#over') || window.prosperaBeside();
    if (tip.parentNode !== home) home.append(tip, spoken);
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
      tip.append(label(svg, series, point));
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
    var over = tip.closest('#over') !== null; // in a panel it follows below
    seen = box.top;
    tip.style.left = left + (over ? 0 : window.scrollX) + 'px';
    tip.style.top = down + (over ? 0 : window.scrollY) + 'px';
  }

  // A panel scrolls inside the window, so there it is moved along with its chart.
  var seen = 0;
  document.addEventListener('scroll', function () {
    if (!current || !tip.closest('#over')) return;
    var top = current.svg.getBoundingClientRect().top;
    tip.style.top = parseFloat(tip.style.top) + top - seen + 'px';
    seen = top;
  }, { capture: true, passive: true });

  // The band or box of a money flow picture that is under the pointer or finger, which may have moved off what it first touched.
  function flowAt(svg, event, by) {
    var under = document.elementFromPoint(event.clientX, event.clientY), mark = under && svg.contains(under) ? under.closest('[data-flow]') : null;
    if (!mark) { hide(); return; }
    // What finds a thin band is drawn apart from the band, under everything.
    var both = Array.from(svg.querySelectorAll('[data-flow="' + mark.dataset.flow + '"]')), said = both.find(function (el) { return el.dataset.name; });
    var home = svg.closest('#over') || window.prosperaBeside();
    if (tip.parentNode !== home) home.append(tip, spoken);
    unmark();
    svg.querySelectorAll('title').forEach(function (title) { title.remove(); });
    current = { plot: svg, svg: svg, at: mark.dataset.flow, by: by };
    both.forEach(function (el) { el.classList.add('is-at'); });
    tip.replaceChildren();
    make('p', 'chart-tip-date', tip).textContent = said.dataset.name;
    make('p', 'chart-tip-said', tip).textContent = said.dataset.told;
    // A box is left to be seen. A band can be as long as the picture, so there it is by the finger.
    var box = svg.getBoundingClientRect(), wide = svg.viewBox.baseVal.width, scale = box.width / wide, node = said.querySelector('.flow-box, .flow-reach-box');
    var part = node ? node.getBBox() : { x: (event.clientX - box.left) / scale, y: (event.clientY - box.top) / scale - EDGE, width: 0, height: 2 * EDGE };
    place({ wide: wide, top: part.y, bottom: part.y + part.height }, { x: part.x + part.width / 2, half: part.width / 2 }, []);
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
  function tell(words) { spoken.textContent = words; }
  function say(svg, at) {
    clearTimeout(saying);
    saying = setTimeout(function () {
      var model = modelOf(svg), point = model.points[at];
      spoken.textContent = point.date + (point.ahead ? ', forecast' : '') + '. ' + model.series.map(function (series, i) {
        return point.values[i] === undefined ? '' : nameAt(series, point) + ' ' + point.values[i] + '. ';
      }).join('');
    }, SAY_AFTER);
  }

  // ---- Drawing part of a chart ----
  // The server draws a chart as it opens. This draws it again for another part, as LineChart, ColumnChart and ChartScale do: a test
  // holds the two against each other. Amounts are read from the text of each only to place it. Axis steps are round numbers, and the
  // amount at a line's end is rounded as there; what the tooltip shows is always the server's own text.

  var LETTER = 6.6;
  function cents(text) {
    var size = Number(text.replace(/[^\d.]/g, ''));
    return Math.round(size * 100) * (/^[−-]/.test(text) ? -1 : 1);
  }
  function round(position) { return Math.round(position * 10) / 10; }

  function nice(low, high, ticks) {
    if (low === high) { low -= 10000; high += 10000; }
    for (var size = 100; ; size *= 10) {
      for (var step of [size, 2 * size, 5 * size]) {
        var first = Math.floor(low / step), last = Math.ceil(high / step);
        if (last - first <= ticks) return { min: first * step, max: last * step, step: step };
      }
    }
  }
  function short(amount, step) {
    var size = Math.abs(amount), unit = size >= 1e8 ? 1e8 : size >= 1e5 ? 1e5 : 100, places = 0;
    for (var place = unit; place > step && places < 3; place /= 10) places++;
    var part = places ? String(Math.floor(size % unit * Math.pow(10, places) / unit)).padStart(places, '0').replace(/0+$/, '') : '';
    return (amount < 0 ? '−' : '') + '$' + Math.floor(size / unit) + (part && '.' + part) + (unit === 1e8 ? 'm' : unit === 1e5 ? 'k' : '');
  }
  function rounded(amount) {
    var size = Math.abs(amount), step = 100;
    while (size / step >= 1000) step *= 10;
    return short((amount < 0 ? -1 : 1) * Math.floor((size + step / 2) / step) * step, step);
  }
  function labelEvery(space, letters, daily) {
    var steps = daily ? [1, 2, 7, 14, 28, 56, 91] : [1, 2, 3, 6, 12, 24, 36, 60, 120];
    return steps.find(function (n) { return n * space >= LETTER * letters + 14; }) || steps[steps.length - 1] * 2;
  }
  function word(parent, x, y, anchor, text, className) {
    var g = draw('g', {}, parent), el = draw('text', { x: round(x), y: round(y), 'text-anchor': anchor }, g);
    if (className) el.setAttribute('class', className);
    el.textContent = text;
    return el;
  }

  // What each line is drawn at: a band is on top of those before it, and a line with nothing of its own follows the first.
  // A line that only follows the first one here, as a goal's recent pace does until today, is left out.
  function linesOf(map, from, to) {
    var sums = [], shown = map.points.slice(from, to + 1);
    return map.series.map(function (series, i) { return { series: series, i: i }; }).filter(function (one) { return one.series.look !== null; }).filter(function (one, place) {
      return !place || shown.some(function (point) { return point.values[one.i]; });
    }).map(function (one, place, all) {
      return {
        series: one.series,
        own: shown.map(function (point) { return cents(point.values[one.i] || point.values[all[0].i]); })
      };
    }).map(function (line) {
      line.at = map.how.stacked || map.how.columns ? line.own.map(function (amount, i) { return sums[i] = (sums[i] || 0) + amount; }) : line.own;
      return line;
    });
  }

  function pathOf(map, xs, ys) {
    return xs.map(function (x, i) {
      x = round(x);
      var y = round(ys[i]);
      return i === 0 ? 'M' + x + ' ' + y : map.how.stepped ? 'H' + x + 'V' + y : 'L' + x + ' ' + y;
    }).join('');
  }

  function redraw(map, svg) {
    var plot = map.plots.get(svg), left = plot.left, right = plot.right, top = plot.top, bottom = plot.bottom, how = map.how;
    var from = map.from, to = map.to, points = map.points.slice(from, to + 1), count = points.length, lines = linesOf(map, from, to);
    var all = [].concat.apply([], how.columns ? [lines[lines.length - 1].at] : lines.map(function (line) { return line.at; }));
    var low = Math.min.apply(null, all), high = Math.max.apply(null, all);
    var scale = how.values ? nice(low, high, 5) : nice(Math.min(0, low), Math.max(0, high), 4);
    var slot = (right - left) / count, days = Math.max(1, points[count - 1].day - points[0].day);
    function dayAt(day) { return left + (right - left) * (day - points[0].day) / days; }
    function X(i) { return how.columns ? left + slot * (i + .5) : dayAt(points[i].day); }
    function Y(amount) { return top + (bottom - top) * (scale.max - amount) / (scale.max - scale.min); }

    Array.from(svg.children).forEach(function (el) { if (el.tagName !== 'defs') el.remove(); });
    for (var tick = scale.min; tick <= scale.max; tick += scale.step) {
      draw('line', { 'class': tick === 0 ? 'axis' : 'grid', x1: left, x2: right, y1: round(Y(tick)), y2: round(Y(tick)) }, svg);
      word(svg, left - 6, Y(tick) + 4, 'end', short(tick, scale.step));
    }

    // Dates are counted from the same one wherever the window is, so that their labels move with them.
    var letters = how.columns ? 6 : how.values ? 11 : how.daily ? 6 : 8, anchor = how.end ? map.points.length - 1 : map.start;
    var every = labelEvery(how.columns ? slot : (right - left) / (count - 1), letters, how.daily), last = null, labelled = [];
    points.forEach(function (_, step) {
      var i = how.end ? count - 1 - step : step;
      if ((from + i - anchor) % every !== 0 || (how.columns ? X(i) < left + 8 : last !== null && Math.abs(X(i) - last) < LETTER * letters + 4)) return;
      labelled.push([X(i), axisDate(map, points[i])]);
      last = X(i);
    });

    var model = {
      series: map.series.map(function (series) { return { name: series.name, look: series.look, part: series.part, past: series.past }; }),
      wide: plot.wide, top: top, bottom: bottom
    };
    if (how.columns) drawColumns();
    else drawLines();
    read.set(svg, model);

    function hit(i, start, end) {
      var g = draw('g', {}, svg), rect = draw('rect', { 'class': 'hit', x: round(start), y: top, width: round(Math.max(end - start, 1)), height: round(bottom - top) }, g);
      return { date: points[i].date, values: points[i].values, ahead: points[i].ahead, x: X(i), from: start, half: how.columns ? (end - start) / 2 : 0, hit: rect };
    }

    function drawColumns() {
      var wide = Math.min(24, slot * .68);
      model.points = points.map(function (point, i) {
        var held = hit(i, left + slot * i, left + slot * (i + 1)), g = held.hit.parentNode, x = X(i) - wide / 2, above = 0;
        var parts = lines.filter(function (line) { return line.own[i] > 0; });
        parts.forEach(function (line, place) {
          var foot = Y(above) - (above > 0 ? 2 : 0);
          above += line.own[i];
          var head = Math.min(Y(above), foot), bend = place === parts.length - 1 ? round(Math.min(4, foot - head, wide / 2)) : 0;
          draw('path', { 'class': line.series.look, d: 'M' + round(x) + ' ' + round(foot) + 'V' + round(head + bend) + 'q0-' + bend + ' ' + bend + '-' + bend + 'h' + round(wide - 2 * bend) + 'q' + bend + ' 0 ' + bend + ' ' + bend + 'V' + round(foot) + 'z' }, g);
        });
        if (point.added) draw('path', { 'class': 'marker', d: 'M' + round(X(i)) + ' ' + round(Y(above) - 14) + 'l5 5-5 5-5-5z' }, g);
        return held;
      });
      labelled.forEach(function (one) { word(svg, one[0], plot.high - 6, 'middle', one[1]); });
      if (!how.end) return;
      var sums = lines[lines.length - 1].at, at = Math.min(X(count - 1), right - 22), over = Infinity;
      points.forEach(function (point, i) { if (i === count - 1 || Math.abs(X(i) - at) < 24 + wide / 2) over = Math.min(over, Y(sums[i]) - (point.added ? 14 : 0)); });
      word(svg, at, over - 6, 'middle', rounded(sums[count - 1]), 'value-label');
    }

    function drawLines() {
      var xs = points.map(function (_, i) { return X(i); });
      lines.forEach(function (line) { line.ys = line.at.map(Y); line.path = pathOf(map, xs, line.ys); });
      if (how.stacked) {
        var bands = draw('g', {}, svg);
        lines.forEach(function (line, i) {
          var under = i ? lines[i - 1].ys : xs.map(function () { return Y(0); });
          draw('path', { 'class': 'band ' + line.series.look, d: line.path + xs.map(function (x, at) { return 'L' + round(x) + ' ' + round(under[at]); }).reverse().join('') + 'z' }, bands);
        });
        lines.forEach(function (line) { draw('path', { 'class': 'band-gap', d: line.path }, bands); });
      }
      labelled.forEach(function (one) { word(svg, one[0], plot.high - 8, 'middle', one[1]); });
      drawMarks(xs);
      lines.slice().reverse().forEach(function (line) { draw('path', { 'class': ('line ' + line.series.look).trim(), d: line.path }, svg); });
      points.forEach(function (point, i) {
        if (point.added) draw('path', { 'class': 'marker', d: 'M' + round(xs[i]) + ' ' + round(Math.min.apply(null, lines.map(function (line) { return line.ys[i]; })) - 15) + 'l5 5-5 5-5-5z' }, svg);
        if (how.values && i < count - 1) draw('circle', { 'class': 'dot', cx: round(xs[i]), cy: round(lines[0].ys[i]), r: 5 }, svg);
      });
      drawEnds(xs);
      model.series.forEach(function (series) {
        var line = lines.find(function (one) { return one.series.name === series.name && one.series.look === series.look; });
        if (line) series.places = xs.map(function (x, i) { return { x: x, y: line.ys[i] }; });
      });
      model.points = points.map(function (_, i) {
        var before = i === 0 ? left : how.stepped ? xs[i] : (xs[i - 1] + xs[i]) / 2;
        return hit(i, before, i === count - 1 ? right : how.stepped ? xs[i + 1] : (xs[i] + xs[i + 1]) / 2);
      });
    }

    // A mark's words go where no line or other mark's words cross them, if there is such a place.
    function drawMarks(xs) {
      var isLow = Y(high) < top + 30 && Y(low) < bottom - 40, placed = [];
      map.marks.filter(function (mark) { return mark[0] >= points[0].day && mark[0] <= points[count - 1].day; }).forEach(function (mark, order) {
        var x = dayAt(mark[0]), isLeft = x > (left + right) / 2, wide = 5 + 6.5 * mark[1].length;
        var start = isLeft ? x - wide : x, end = start + wide, usual = isLow ? bottom - 8 - 13 * order : top + 13 * (order + 1), rows = [usual];
        for (var row = top + 13; row <= bottom - 8; row += 13) rows.push(row);
        var at = rows.find(function (y) {
          return !placed.some(function (p) { return p.start < end && p.end > start && Math.abs(p.at - y) < 13; }) && !lines.some(function (line) {
            return line.ys.some(function (one, i) {
              if (i === count - 1 || xs[i + 1] < start || xs[i] > end) return false;
              var next = line.ys[i + 1];
              if (!how.stepped && xs[i + 1] > xs[i]) {
                var slope = (next - one) / (xs[i + 1] - xs[i]), first = one;
                one = first + slope * (Math.max(start, xs[i]) - xs[i]);
                next = first + slope * (Math.min(end, xs[i + 1]) - xs[i]);
              }
              return Math.max(one, next) > y - 11 && Math.min(one, next) < y + 4;
            });
          });
        });
        if (at === undefined) at = usual;
        placed.push({ start: start, end: end, at: at });
        draw('line', { 'class': 'mark-line', x1: round(x), x2: round(x), y1: top, y2: bottom }, svg);
        word(svg, x + (isLeft ? -5 : 5), at, isLeft ? 'end' : 'start', mark[1]);
      });
    }

    // What each line comes to at the right, moved apart so that no two touch.
    function drawEnds(xs) {
      var final = points[count - 1], ends = lines.map(function (line) {
        var own = line.own[count - 1], y = line.ys[count - 1];
        return { line: line, own: own, y: y, label: (how.stacked ? Y(line.at[count - 1] - own / 2) : y) - 1 };
      }).sort(function (a, b) { return a.y - b.y; });
      for (var i = 1; i < ends.length; i++) ends[i].label = Math.max(ends[i].label, ends[i - 1].label + 27);
      for (i = ends.length - 1; i >= 0; i--) ends[i].label = Math.min(ends[i].label, i === ends.length - 1 ? bottom - 11 : ends[i + 1].label - 27);
      ends.forEach(function (end) {
        var series = end.line.series, most = plot.wide > 600 ? 17 : 12, name = nameAt(series, final);
        draw('circle', { 'class': ('dot ' + series.look).trim(), cx: right, cy: round(end.y), r: 4 }, svg);
        if (lines.length === 1 && !how.stacked) { word(svg, right, over(end), 'end', rounded(end.own), 'value-label'); return; }
        var text = word(svg, right + 9, end.label, 'start', '');
        draw('tspan', { 'class': 'value-label' }, text).textContent = rounded(end.own);
        draw('tspan', { x: right + 9, dy: 12 }, text).textContent = name.length <= most ? name : name.slice(0, most - 1).trimEnd() + '…';
      });

      function over(end) {
        var first = Math.max(0, xs.filter(function (x) { return x < right - 48; }).length - 1), beside = end.line.ys.slice(first);
        var highest = Math.min.apply(null, beside);
        if (highest >= end.y - 5) return end.y - 10;
        return Math.max.apply(null, beside) <= end.y + 5 && end.y + 18 < bottom ? end.y + 18 : Math.max(highest - 10, top - 8);
      }
    }
  }

  // Under the chart a date is its month, unless it is a day or a word such as Today.
  function axisDate(map, point) {
    if (map.how.daily || map.how.values) return point.date;
    var month = point.label.replace(/^\d+ (?=\w+ \d{4}$)/, '');
    return map.how.columns ? month.replace(/ \d\d(\d\d)$/, ' $1') : month;
  }

  // ---- The map and its window ----

  var LEAST = 6, MOST_COLUMNS = 97, NEAR = 24;

  function mapOf(el) {
    el.setAttribute('data-ready', '');
    var chart = el.closest(CHARTS), svgs = Array.from(chart.querySelectorAll('[data-plot] > svg')), given = el.dataset;
    if (!svgs.length) return;
    var map = { el: el, strip: el.querySelector('.window-map'), part: el.querySelector('.window-part'), edges: el.querySelectorAll('.window-edge'), svgs: svgs, plots: new Map(), how: {}, marks: JSON.parse(given.marks) };
    given.how.split(' ').forEach(function (word) { map.how[word] = true; });
    var drawn = modelOf(svgs[0]);
    map.series = drawn.series;
    svgs.forEach(function (svg) {
      var first = svg.querySelector('.hit'), across = svg.querySelector('.grid, .axis'), box = svg.viewBox.baseVal;
      map.plots.set(svg, {
        left: across.x1.baseVal.value, right: across.x2.baseVal.value, wide: box.width, high: box.height,
        top: first.y.baseVal.value, bottom: first.y.baseVal.value + first.height.baseVal.value
      });
    });
    var earlier = given.values ? given.values.split('|').map(amounts) : [], dates = given.dates.split('|'), day = 0;
    var gaps = given.gaps.split(',').map(Number), added = given.added.split(',').filter(Boolean).map(Number);
    map.start = earlier.length;
    map.points = earlier.map(function (values, i) { return { date: dates[i], values: values, ahead: false }; }).concat(drawn.points.map(function (point) {
      return { date: point.date, values: point.values, ahead: point.ahead };
    }));
    map.points.forEach(function (point, i) {
      if (i) day += gaps[i - 1];
      point.day = day;
      point.added = added.indexOf(i) >= 0;
      point.label = point.date;
    });
    map.days = day;
    // Under a chart that goes on after today, today is named by its month, which is the next date's.
    var today = map.points.findIndex(function (point) { return point.date === 'Today'; });
    if (today >= 0 && today < map.points.length - 1) map.points[today].label = map.points[today + 1].date;
    maps.set(chart, map);
    drawMap(map);
    listen(map);

    var place = kept.get(el.id);
    if (place && place.count === map.points.length) set(map, place.from, place.to);
    else { map.from = map.start; map.to = map.points.length - 1; mark(map); }
  }

  function placeOf(map, i) { return map.how.columns ? (i + .5) / map.points.length : map.points[i].day / map.days; }
  function nearestTo(map, place) {
    var best = 0;
    map.points.forEach(function (_, i) { if (Math.abs(placeOf(map, i) - place) < Math.abs(placeOf(map, best) - place)) best = i; });
    return best;
  }

  // The shape of it all: a line that never changes, such as the amount wanted, would only flatten the others.
  function drawMap(map) {
    var svg = map.strip.querySelector('svg'), lines = linesOf(map, 0, map.points.length - 1);
    if (map.how.columns || map.how.stacked) lines = lines.slice(-1);
    var moving = lines.filter(function (line) { return line.at.some(function (amount) { return amount !== line.at[0]; }); });
    lines = moving.length ? moving : lines.slice(0, 1);
    var all = [].concat.apply([], lines.map(function (line) { return line.at; })), low = Math.min.apply(null, all), high = Math.max.apply(null, all);
    var xs = map.points.map(function (_, i) { return placeOf(map, i) * 1000; });
    lines.reverse().forEach(function (line) {
      var ys = line.at.map(function (amount) { return high === low ? 20 : 36 - 32 * (amount - low) / (high - low); });
      draw('path', { 'class': map.how.columns || map.how.stacked ? 'line s-base' : ('line ' + line.series.look).trim(), d: pathOf(map, xs, ys) }, svg);
    });
    if (map.el.dataset.today) {
      var x = round(1000 * map.el.dataset.today / map.days);
      draw('line', { 'class': 'mark-line', x1: x, x2: x, y1: 0, y2: 40 }, svg);
    }
  }

  function set(map, from, to) {
    if (from === map.from && to === map.to) return;
    map.from = from;
    map.to = to;
    kept.set(map.el.id, { from: from, to: to, count: map.points.length });
    if (current && current.svg.closest(CHARTS) === map.el.closest(CHARTS)) hide();
    mark(map);
    // Once a frame, and only the drawing that is shown.
    if (!map.waiting) map.waiting = requestAnimationFrame(function () { paint(map); });
  }
  function paint(map) {
    cancelAnimationFrame(map.waiting);
    map.waiting = 0;
    map.svgs.forEach(function (svg) { if (svg.getClientRects().length) redraw(map, svg); });
  }
  function rangeOf(map) { return map.points[map.from].date + ' to ' + map.points[map.to].date; }
  function mark(map) {
    var left = map.how.columns ? map.from / map.points.length : placeOf(map, map.from), right = map.how.columns ? (map.to + 1) / map.points.length : placeOf(map, map.to);
    map.part.style.left = map.edges[0].style.left = left * 100 + '%';
    map.part.style.right = (1 - right) * 100 + '%';
    map.edges[1].style.left = right * 100 + '%';
    [map.from, map.to].forEach(function (at, i) {
      map.edges[i].setAttribute('aria-valuenow', at);
      map.edges[i].setAttribute('aria-valuetext', map.points[at].date);
    });
    map.el.querySelector('.window-shown').textContent = rangeOf(map);
    var last = map.points.length - 1;
    map.el.querySelector('.window-earlier').setAttribute('aria-disabled', map.from === 0);
    map.el.querySelector('.window-later').setAttribute('aria-disabled', map.to === last);
    map.el.querySelector('.window-reset').classList.toggle('is-off', map.from === map.start && map.to === last);
  }

  function clamp(value, low, high) { return Math.max(low, Math.min(high, value)); }
  function move(map, from) {
    var reach = map.to - map.from;
    from = clamp(from, 0, map.points.length - 1 - reach);
    set(map, from, from + reach);
  }
  function edge(map, which, at) {
    var last = map.points.length - 1, most = map.how.columns ? MOST_COLUMNS - 1 : last;
    if (which === 0) set(map, clamp(at, Math.max(0, map.to - most), map.to - LEAST + 1), map.to);
    else set(map, map.from, clamp(at, map.from + LEAST - 1, Math.min(last, map.from + most)));
  }
  // To a place on the map. When all of it is shown, a third of it is from then on.
  function jump(map, at) {
    var count = map.points.length, reach = map.to - map.from;
    if (reach === count - 1) reach = Math.max(LEAST, Math.round(count / 3)) - 1;
    var from = clamp(at - Math.round(reach / 2), 0, count - 1 - reach);
    set(map, from, from + reach);
  }
  function reset(map) { set(map, map.start, map.points.length - 1); }

  function listen(map) {
    var strip = map.strip, held = null;
    function at(clientX) { var box = strip.getBoundingClientRect(); return (clientX - box.left) / box.width; }
    // An edge is taken from a little outside it, and from less inside, so that a narrow window can still be moved.
    function what(clientX) {
      var box = strip.getBoundingClientRect(), ends = Array.from(map.edges).map(function (el) { return parseFloat(el.style.left) / 100 * box.width; });
      var x = clientX - box.left, inside = Math.min(NEAR, (ends[1] - ends[0]) / 4);
      if (x < ends[0]) return ends[0] - x <= NEAR ? 0 : 'out';
      if (x > ends[1]) return x - ends[1] <= NEAR ? 1 : 'out';
      return x - ends[0] <= inside ? 0 : ends[1] - x <= inside ? 1 : 'move';
    }
    function take(event) { held.x = event.clientX; held.from = map.from; held.to = map.to; held.along = true; }
    function drag(event) {
      if (held.what === 'out') { jump(map, nearestTo(map, at(event.clientX))); held.what = 'move'; take(event); }
      var by = at(event.clientX) - at(held.x);
      if (held.what === 'move') move(map, nearestTo(map, placeOf(map, held.from) + by));
      else edge(map, held.what, nearestTo(map, placeOf(map, held.what ? held.to : held.from) + by));
    }
    strip.addEventListener('pointerdown', function (event) {
      if (event.button > 0 || !event.isPrimary) return;
      held = { id: event.pointerId, what: what(event.clientX), x: event.clientX, y: event.clientY, moved: false };
      if (event.pointerType === 'touch') return;
      strip.setPointerCapture(event.pointerId);
      take(event);
      if (held.what === 'out') drag(event);
    });
    strip.addEventListener('pointermove', function (event) {
      if (!held || held.id !== event.pointerId) return;
      var across = Math.abs(event.clientX - held.x), down = Math.abs(event.clientY - held.y);
      if (across > SLOP || down > SLOP) held.moved = true;
      // As on the chart, up and down belongs to the page: a finger has to set off along the map to move anything.
      if (!held.along && across > SLOP && across > down) take(event);
      if (held.along) drag(event);
    });
    strip.addEventListener('pointerup', function (event) {
      if (held && held.id === event.pointerId && !held.moved && (held.what === 'out' || map.to - map.from === map.points.length - 1)) jump(map, nearestTo(map, at(event.clientX)));
      held = null;
    });
    strip.addEventListener('pointercancel', function () { held = null; });

    map.edges.forEach(function (el, which) {
      el.addEventListener('keydown', function (event) {
        if (event.ctrlKey || event.metaKey || event.altKey) return;
        var now = which ? map.to : map.from, to = { ArrowLeft: now - 1, ArrowDown: now - 1, ArrowRight: now + 1, ArrowUp: now + 1, PageDown: now - 12, PageUp: now + 12, Home: 0, End: map.points.length - 1 }[event.key];
        if (to === undefined) return;
        event.preventDefault();
        edge(map, which, to);
      });
    });
    [['.window-earlier', -1], ['.window-later', 1]].forEach(function (one) {
      map.el.querySelector(one[0]).addEventListener('click', function () {
        move(map, map.from + one[1] * Math.max(1, Math.round((map.to - map.from + 1) / 2)));
        tell(rangeOf(map));
      });
    });
    map.el.querySelector('.window-reset').addEventListener('click', function () { reset(map); tell(rangeOf(map)); });
  }

  // ---- Pointer ----

  function plotOf(target) { return target instanceof Element ? target.closest('[data-plot], .flow-narrow > svg') : null; }
  function point(event, by) {
    var plot = plotOf(event.target);
    if (plot && plot.matches('.flow-narrow > svg')) flowAt(plot, event, by);
    else if (plot) show(plot, plot.querySelector('svg'), nearest(plot.querySelector('svg'), event.clientX), by);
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
  // Escape takes a tooltip away. One that the keys brought goes first, and only the next Escape closes the panel the chart is in.
  document.addEventListener('keydown', function (event) {
    if (event.key !== 'Escape' || !current) return;
    if (current.by === 'keys') event.preventDefault();
    hide();
  }, true);
  document.addEventListener('keydown', function (event) {
    if (!event.target.matches('[data-plot]') || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
    var plot = event.target, svg = plot.querySelector('svg'), last = modelOf(svg).points.length - 1;
    var at = current && current.plot === plot ? current.at : null;
    var to = { ArrowLeft: at === null ? last : at - 1, ArrowRight: at === null ? 0 : at + 1, Home: 0, End: last }[event.key];
    if (to === undefined) return;
    event.preventDefault();
    // Past the end of what is drawn, the window comes along.
    if ((to < 0 || to > last) && at !== null) {
      var map = maps.get(svg.closest(CHARTS));
      if (map) { move(map, map.from + to - clamp(to, 0, last)); paint(map); }
    }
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
    document.querySelectorAll('.chart-window:not([data-ready])').forEach(mapOf);
  }
  document.addEventListener('prospera:shown', function (event) {
    if (event.detail && event.detail.same) { prepare(); return; } // the same page, brought up to date
    hide();
    resting = true;
    prepare();
    // Every page opens where it begins. Only a chart that comes again on the same page keeps its place.
    kept.clear();
    document.querySelectorAll('.chart-window').forEach(function (el) { var map = maps.get(el.closest(CHARTS)); if (map) reset(map); });
  });
  document.addEventListener('htmx:load', prepare);
  window.addEventListener('resize', function () {
    // An iPhone's address bar coming and going changes only the height.
    if (width === window.innerWidth) return;
    hide();
    width = window.innerWidth;
    // The other of a chart's two drawings may be the one that shows now.
    document.querySelectorAll('.chart-window').forEach(function (el) { var map = maps.get(el.closest(CHARTS)); if (map && kept.has(el.id)) paint(map); });
  });
  prepare();
})();
