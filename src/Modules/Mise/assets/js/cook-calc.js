// The cook's calculators on the phone, for cooking without a connection (ADR-0007): window.miseCalc. A line for line port
// of the server's rules, taking and giving the API's own JSON:
//   plan, needsWeight, donenessError  Cooking/CookPlanner      roast            Cooking/RoastCalculator
//   stepIngredients                   Cooking/StepIngredients  quantity         Recipes/QuantityFormatter
//   amount, second, inWords, scaled   Recipes/AmountText       stepText         Recipes/StepText
//   doughScale, sizeText, pizza       Plans/PizzaAmounts, Cooking/PizzaCook
//   rows, scaleText, summary …        Web/CookPlanText         clause …         Web/CookText
// The server's is the rule: change both together. CookCalculatorTests asks both the same questions and compares.
(function () {
  'use strict';

  var MINUTE = 60000;
  // The home's own (settings), from /mise/offline/data. These are for a copy saved before it had them.
  var ways = { clock: 12, eatAt: '18:30', earlyStepsAt: '18:00', ovenHeats: 20, airFryerHeats: 3, liked: 'DONENESS_UNSPECIFIED', inches: false, finishAsks: 30, timerMore: 5, askNextTime: true };
  var DONENESS = {
    DONENESS_RARE: 'Rare', DONENESS_MEDIUM_RARE: 'Medium rare', DONENESS_MEDIUM: 'Medium', DONENESS_MEDIUM_WELL: 'Medium well',
    DONENESS_WELL_DONE: 'Well done',
  };
  // The order the server lists roast steps that start together in.
  var KINDS = ['BENCH', 'PREHEAT', 'INITIAL', 'ROAST', 'REST', 'SERVE'].map(function (k) { return 'ROAST_STEP_KIND_' + k; });

  // ---- Numbers, as .NET rounds and prints them ----

  function digits(n) { return Number(n.toPrecision(15)); }
  // Positive numbers only: half goes up, which is away from zero.
  function round(n) { return Math.round(n); }
  function evenly(n) {
    var floor = Math.floor(n);
    if (n - floor !== 0.5) return Math.round(n);
    return floor % 2 === 0 ? floor : floor + 1;
  }
  // ToString("0.##"): at most that many decimals.
  function text(n, decimals) {
    var power = Math.pow(10, decimals);
    return String(Math.round(digits(digits(n) * power)) / power);
  }

  function kg(grams) { return text(grams / 1000, 3); }

  var FRACTIONS = [[0.125, '⅛'], [0.25, '¼'], [1 / 3, '⅓'], [0.375, '⅜'], [0.5, '½'], [0.625, '⅝'], [2 / 3, '⅔'], [0.75, '¾'], [0.875, '⅞']];
  function near(q, parts) { return evenly(digits(q * parts)) / parts; }
  function quantity(value) {
    var q = digits(value);
    if (value <= 0) return '';
    if (q >= 10) return String(evenly(q));
    if (q < 0.01) return String(Math.max(0.0001, near(q, q < 0.001 ? 10000 : 1000)));
    var whole = Math.trunc(q);
    var part = Number((q - whole).toFixed(10));
    if (whole > 0 && part < 0.02) return String(whole);
    if (part > 0.98) return String(whole + 1);
    for (var i = 0; i < FRACTIONS.length; i++) {
      if (digits(Math.abs(part - FRACTIONS[i][0])) < 0.02) return (whole === 0 ? '' : whole) + FRACTIONS[i][1];
    }
    return String(near(q, 100));
  }

  // One of it → several. Measures written short (g, ml, tsp …) never change.
  var SEVERAL = { cup: 'cups', clove: 'cloves', can: 'cans', tin: 'tins', pinch: 'pinches', bunch: 'bunches', slice: 'slices', sprig: 'sprigs', handful: 'handfuls',
    packet: 'packets', sachet: 'sachets', stalk: 'stalks', sheet: 'sheets', piece: 'pieces', stick: 'sticks', head: 'heads', bulb: 'bulbs', fillet:
    'fillets', rasher: 'rashers', knob: 'knobs', dash: 'dashes', drop: 'drops', jar: 'jars', bottle: 'bottles', box: 'boxes', bag: 'bags', leaf:
    'leaves', loaf: 'loaves', punnet: 'punnets', scoop: 'scoops' };
  var ONE = {};
  Object.keys(SEVERAL).forEach(function (u) { ONE[SEVERAL[u]] = u; });
  function unitFor(value, unit) {
    var names = value < 1 || quantity(value) === '1' ? ONE : SEVERAL, key = unit.toLowerCase();
    return Object.prototype.hasOwnProperty.call(names, key) ? names[key] : unit;
  }
  function amountOf(value, unit) {
    var u = (unit || '').trim(), q;
    if (u === 'g' && value >= 1000) return text(value / 1000, 2) + ' kg';
    if (u === 'ml' && value >= 1000) return text(value / 1000, 2) + ' L';
    q = quantity(value);
    return u && q ? q + ' ' + unitFor(value, u) : q;
  }
  function hasQuantity(line) { return typeof line.quantity === 'number'; }
  function hasSecond(line) { return hasQuantity(line) && typeof line.secondQuantity === 'number'; }
  function amount(line) { return hasQuantity(line) ? amountOf(line.quantity, line.unit) : ''; }
  // The same measured the other way, when the recipe says.
  function second(line) { return hasSecond(line) ? amountOf(line.secondQuantity, line.secondUnit) : ''; }
  function both(line) { return amount(line) + (second(line) ? ' · ' + second(line) : ''); }
  function inWords(line) { return amount(line) + (second(line) ? ' (' + second(line) + ')' : ''); }
  // What's stored keeps four decimals, and an amount never scales away to nothing.
  function times(value, scale) { return value > 0 && scale > 0 ? Math.max(0.0001, round(digits(digits(value * scale) * 10000)) / 10000) : value; }
  function scaled(line, scale) {
    if (!hasQuantity(line)) return line;
    var more = { quantity: times(line.quantity, scale) };
    if (hasSecond(line)) more.secondQuantity = times(line.secondQuantity, scale);
    return Object.assign({}, line, more);
  }
  function scaledFrom(line, scale) {
    return !hasQuantity(line) || scale <= 0 || Math.abs(scale - 1) < 0.0001 ? '' : '×' + text(scale, 2) + ' of ' + both(scaled(line, 1 / scale));
  }

  // ---- Which step uses which ingredient ----

  var JOINING = { and: 1, the: 1, for: 1, with: 1, plus: 1 };
  function singular(word) {
    if (word.length <= 3 || /sses$/.test(word)) return word;
    if (/ies$/.test(word)) return word.slice(0, -3) + 'y';
    if (/(oes|ches|shes)$/.test(word)) return word.slice(0, -2);
    return /s$/.test(word) && !/(ss|us)$/.test(word) ? word.slice(0, -1) : word;
  }
  function words(name) { return name.toLowerCase().split(/[ \t,()\/\-.;:]+/).filter(Boolean).map(singular); }

  function stepIngredients(ingredients, steps) {
    var stepWords = steps.map(function (step) { return new Set(words(step)); });
    var result = steps.map(function () { return []; });
    ingredients.forEach(function (line, i) {
      var mine = words(line.name).filter(function (w) { return w.length >= 3 && !Object.prototype.hasOwnProperty.call(JOINING, w); });
      var step = stepWords.findIndex(function (set) { return mine.some(function (w) { return set.has(w); }); });
      if (step >= 0) result[step].push(i);
    });
    return result;
  }

  // ---- Amounts in a step's words: "Whisk in the {flour}." ----

  function named(step, how) { return /[{}]/.test(step) ? step.replace(/\{([^{}]*)\}/g, function (all, name) { return how(name); }).replace(/[{}]/g, '') : step; }
  function said(name) { return name.split(',')[0].trim(); }
  function whole(a, b) { return a.length === b.length && within(a, b); }
  function within(few, all) {
    for (var at = 0; at + few.length <= all.length; at++) if (few.every(function (w, i) { return all[at + i] === w; })) return true;
    return false;
  }
  // The line a name means, or none when it's no ingredient or could be several.
  function find(name, lines, picks) {
    var mine = words(name);
    if (!mine.length) return null;
    var noted = function (l) { return words(l.name + ' ' + (l.note || '')); };
    var fits = [function (l) { return whole(mine, noted(l)); }, function (l) { return whole(mine, words(l.name)); },
      function (l) { return within(mine, words(l.name)); }, function (l) { return within(mine, noted(l)); }];
    for (var i = 0; i < fits.length; i++) {
      var could = lines.filter(fits[i]);
      if (could.length === 0) continue;
      if (could.length === 1) return could[0];
      // Of one thing or another it's whichever is used.
      return could.every(function (l) { return l.pickOne && l.pickGroup && l.pickGroup.toLowerCase() === could[0].pickGroup.toLowerCase(); })
        ? could.find(function (l) { return usesLine(l, lines, picks); }) || could[0] : null;
    }
    return null;
  }
  function called(name, lines) { return lines.some(function (l) { return whole(words(name), words(l.name)); }); }
  function stepText(step, lines, scale, picks, size, count) {
    return named(step, function (name) {
      var dough = { size: size, count: count > 0 && String(count) }, asked = said(name).toLowerCase();
      if ((asked === 'size' || asked === 'count') && dough[asked] && !called(asked, lines)) return dough[asked];
      var line = find(name, lines, picks);
      return line && hasQuantity(line) && usesLine(line, lines, picks) ? inWords(scaled(line, scale)) + ' ' + said(name) : said(name);
    });
  }

  // ---- A roast ----

  function timingFor(profile, doneness) {
    if (!doneness || doneness === 'DONENESS_UNSPECIFIED') return profile.timings[0];
    return profile.timings.find(function (t) { return t.doneness === doneness; });
  }

  function roast(profile, grams, doneness, serve) {
    var timing = timingFor(profile, doneness);
    var minutes = round(timing.minutesPerKg * grams / 1000);
    var oven = profile.initialMinutes + minutes;
    var main = profile.ovenC + '°C';
    var first = /\d{2,3}\s*°C/.exec(profile.initialNote);
    var steps = [];
    function step(kind, label, length, offset) { steps.push({ kind: 'ROAST_STEP_KIND_' + kind, label: label, minutes: length, offsetMinutes: offset }); }
    if (profile.benchMinutes > 0) step('BENCH', 'Out of the fridge onto the bench', profile.benchMinutes, -profile.benchMinutes);
    step('PREHEAT', 'Turn the oven on to ' + (profile.initialMinutes > 0 && first ? first[0].replace(/ /g, '') : main), ways.ovenHeats, -ways.ovenHeats);
    if (profile.initialMinutes > 0) step('INITIAL', profile.initialNote ? 'Into the oven: ' + profile.initialNote : 'Into the oven', profile.initialMinutes, 0);
    step('ROAST', (profile.initialMinutes > 0 ? 'Turn the oven down to ' : 'Into the oven at ') + main, minutes, profile.initialMinutes);
    step('REST', 'Out of the oven when the probe reads ' + timing.targetCoreC + '°C; rest it, loosely covered', profile.restMinutes, oven);
    step('SERVE', 'Carve and serve', 0, oven + profile.restMinutes);
    steps.sort(function (a, b) { return a.offsetMinutes - b.offsetMinutes || KINDS.indexOf(a.kind) - KINDS.indexOf(b.kind); });
    var ovenIn = serve - (oven + profile.restMinutes) * MINUTE;
    steps.forEach(function (s) { s.startTime = iso(ovenIn + s.offsetMinutes * MINUTE); });
    return { profileId: profile.id, weightGrams: grams, doneness: timing.doneness, targetCoreC: timing.targetCoreC, ovenMinutes: oven, steps: steps };
  }

  // ---- The cook plan ----

  function iso(ms) { return new Date(ms).toISOString(); }

  function needsWeight(recipe) {
    return recipe.roastProfileId !== '' || recipe.method.some(function (s) { return s.timing && s.timing.kind === 'STEP_TIMING_KIND_PER_KG'; });
  }

  // input: { recipe, profile, servings (0: the recipe's), grams, doneness, serve or start (ms; neither: now) }; over days also
  // { from (the part being started), known: [{ number, doneAt, movedTo }], earlyAt }, and now.
  function plan(input) {
    var servings = input.servings > 0 ? input.servings : input.recipe.servings;
    var scale = several(input) ? doughScale(pizzasMade(input.pizza.pizzas), input.pizza.sizeMm, input.recipe.bases, input.recipe.baseMm, input.recipe.servings)
      : input.recipe.servings > 0 && servings > 0 ? servings / input.recipe.servings : 1;
    var grams = needsWeight(input.recipe) ? input.grams || 0 : 0;
    var p;
    input = weigh(input, scale, grams);
    if (splits(input.recipe)) return overDaysPlan(input, servings, scale, grams);
    if (input.serve) p = build(input, servings, scale, grams, input.serve);
    else {
      var start = input.start || input.now || Date.now();
      var trial = build(input, servings, scale, grams, start);
      var serve = start + Date.parse(trial.serveTime) - Date.parse(trial.startTime);
      p = alone(build(input, servings, scale, grams, serve));
      var heating = heatsFor(p, start);
      if (heating <= 0) return p;
      p = build(input, servings, scale, grams, serve + heating);
      beginAt(p, start, heating);
    }
    return alone(p);
    function alone(p) { return heat(p, p.roast && input.recipe.roastProfileId !== '' && input.profile ? [{ roast: p.roast, profile: input.profile, dish: input.recipe.title, announced: true }] : [], input.recipe.title); }
  }
  // Nothing is turned on before cooking starts: what needs the oven waits for it, and what comes before is done while it heats (CookPlanner.HeatsFor, BeginAt).
  function heatsFor(p, start) {
    return Math.max.apply(null, [0].concat(p.heat.filter(function (h) {
      return h.fromCelsius === 0 && h.celsius > 0 && Date.parse(h.time) < start && Date.parse(h.time) + h.heatMinutes * MINUTE >= start;
    }).map(function (h) { return start - Date.parse(h.time); })));
  }
  function beginAt(p, start, heating) {
    var first = p.steps.findIndex(function (s) { return (s.appliance !== 'APPLIANCE_UNSPECIFIED' && s.minutes > 0) || (s.timing && s.timing.kind === 'STEP_TIMING_KIND_ROAST_GUIDE'); });
    p.steps.slice(0, first < 0 ? p.steps.length : first).forEach(function (s) { s.startTime = iso(Date.parse(s.startTime) - heating); });
    p.startTime = iso(start);
    p.totalMinutes = round((Date.parse(p.serveTime) - start) / MINUTE);
  }

  // ---- What was weighed (WeighedMeat) ----
  var NO_HELP = { roast: 1, and: 1, the: 1, for: 1, with: 1, plus: 1 };
  function telling(name) { return words(name).filter(function (w) { return w.length >= 3 && !Object.prototype.hasOwnProperty.call(NO_HELP, w); }); }
  function weigh(input, scale, grams) {
    if (grams <= 0 || scale <= 0) return input;
    var lines = input.recipe.ingredients, title = telling(input.recipe.title);
    var meats = used(lines, input.picks).filter(function (l) { return hasQuantity(l) && l.quantity * (l.unit === 'kg' ? 1000 : l.unit === 'g' ? 1 : 0) >= 400; });
    var meat = meats.find(function (l) { return telling(l.name).some(function (w) { return title.indexOf(w) >= 0; }); }) || (meats.length === 1 ? meats[0] : null);
    if (!meat) return input;
    var line = Object.assign({}, meat, grams >= 1000 ? { quantity: grams / 1000 / scale, unit: 'kg' } : { quantity: grams / scale, unit: 'g' });
    delete line.secondQuantity;
    line.secondUnit = '';
    return Object.assign({}, input, { weighed: line, recipe: Object.assign({}, input.recipe, { ingredients: lines.map(function (l) { return l === meat ? line : l; }) }) });
  }

  // ---- Pick from these (IngredientPicking) ----
  function same(a, b) { return a.trim().toLowerCase() === b.trim().toLowerCase(); }
  function usesLine(line, lines, picks) {
    if (line.pickGroup && line.pickOne) {
      var group = lines.filter(function (l) { return l.pickGroup && same(l.pickGroup, line.pickGroup); });
      var usual = group.find(function (l) { return l.pickedByDefault; }) || group[0];
      var other = picks && group.find(function (l) { return !same(l.name, usual.name) && picks.names.some(function (n) { return same(n, l.name); }); });
      return line === (other || usual);
    }
    return !line.pickGroup || (picks ? picks.names.some(function (n) { return same(n, line.name); }) : !!line.pickedByDefault);
  }
  function used(lines, picks) { return lines.filter(function (l) { return usesLine(l, lines, picks); }); }

  // ---- The oven and the air fryer (CookPlanner.Heat) ----
  var APPLIANCES = ['APPLIANCE_OVEN', 'APPLIANCE_AIR_FRYER'];
  function heatUp(appliance) { return appliance === 'APPLIANCE_AIR_FRYER' ? ways.airFryerHeats : ways.ovenHeats; }
  function initialCelsius(profile) { var m = /(\d{2,3})\s*°C/.exec(profile.initialNote); return m ? Number(m[1]) : profile.ovenC; }
  // roasts: [{ roast, profile, dish, announced }]: each roast in the plan; announced is the plan's own, whose timeline says it all.
  function heat(p, roasts, title) {
    var uses = [], changes = [], clashes = [];
    roasts.forEach(function (r) {
      r.roast.steps.forEach(function (s) {
        if ((s.kind !== 'ROAST_STEP_KIND_INITIAL' && s.kind !== 'ROAST_STEP_KIND_ROAST') || !s.startTime) return;
        var from = Date.parse(s.startTime);
        uses.push({ appliance: 'APPLIANCE_OVEN', celsius: s.kind === 'ROAST_STEP_KIND_INITIAL' ? initialCelsius(r.profile) : r.profile.ovenC, from: from, to: from + s.minutes * MINUTE, dish: r.dish, announced: r.announced });
      });
    });
    p.steps.forEach(function (s) {
      if (s.appliance === 'APPLIANCE_UNSPECIFIED' || s.minutes <= 0) return;
      var dish = s.dish || title;
      if (s.timing && s.timing.kind === 'STEP_TIMING_KIND_ROAST_GUIDE' && roasts.some(function (r) { return r.dish === dish; })) return;
      var from = Date.parse(s.startTime);
      uses.push({ appliance: s.appliance, celsius: s.celsius, from: from, to: from + s.minutes * MINUTE, dish: dish, announced: false });
    });
    APPLIANCES.forEach(function (appliance) {
      var all = uses.map(function (u, i) { return [u, i]; }).filter(function (x) { return x[0].appliance === appliance; })
        .sort(function (a, b) { return a[0].from - b[0].from || a[1] - b[1]; }).map(function (x) { return x[0]; });
      // Between one day's cooking and the next the oven is off (CookPlanner.Stretches).
      stretches(all, !!(p.parts && p.parts.length)).forEach(function (mine) {
      var setting = 0, setBy = '', started = [];
      mine.forEach(function (u) {
        if (u.celsius > 0 && u.celsius !== setting) {
          var other = started.find(function (o) { return o.to > u.from && o.celsius > 0 && o.celsius !== u.celsius; });
          if (other) clashes.push({ appliance: appliance, dish: u.dish, celsius: u.celsius, withDish: other.dish, withCelsius: other.celsius, time: iso(u.from) });
          else {
            var heating = setting === 0 ? heatUp(appliance) : 0;
            if (!u.announced) changes.push({ appliance: appliance, celsius: u.celsius, fromCelsius: setting, time: iso(u.from - heating * MINUTE), dish: u.dish, heatMinutes: heating });
            setting = u.celsius;
            setBy = u.dish;
          }
        }
        started.push(u);
      });
      if (setting > 0 && mine.some(function (u) { return !u.announced; })) changes.push({ appliance: appliance, celsius: 0, fromCelsius: setting, time: iso(Math.max.apply(null, mine.map(function (u) { return u.to; }))), dish: setBy });
      });
    });
    p.heat = changes.map(function (h, i) { return [h, i]; }).sort(function (a, b) { return Date.parse(a[0].time) - Date.parse(b[0].time) || a[1] - b[1]; }).map(function (x) { return x[0]; });
    p.clashes = clashes;
    return p;
  }
  function stretches(uses, overDays) {
    var out = [], end = 0;
    uses.forEach(function (u) {
      if (!out.length || (overDays && u.from - end > 240 * MINUTE)) { out.push([]); end = 0; }
      out[out.length - 1].push(u);
      end = Math.max(end, u.to);
    });
    return out;
  }
  function heatTitle(h) {
    var name = h.appliance === 'APPLIANCE_AIR_FRYER' ? 'air fryer' : 'oven';
    if (h.celsius === 0) return 'Turn the ' + name + ' off';
    if (h.fromCelsius === 0) return 'Turn the ' + name + ' on to ' + h.celsius + ' °C';
    return 'Turn the ' + name + ' ' + (h.celsius > h.fromCelsius ? 'up' : 'down') + ' to ' + h.celsius + ' °C';
  }
  // A cook started before this was kept with the change has none: it was as it is now.
  function heatMinutes(h) { return h.fromCelsius !== 0 ? 0 : h.heatMinutes === undefined ? heatUp(h.appliance) : h.heatMinutes; }
  function heatSub(h) { return h.celsius === 0 ? '' : heatMinutes(h) > 0 ? h.dish + ' · ' + heatMinutes(h) + ' min to heat' : h.dish; }
  function clashText(c) {
    return c.dish + ' wants the ' + (c.appliance === 'APPLIANCE_AIR_FRYER' ? 'air fryer' : 'oven') + ' at ' + c.celsius + ' °C at ' + clock(Date.parse(c.time)) + ', while ' + c.withDish + ' has it at ' + c.withCelsius + ' °C.';
  }

  // A meal of several recipes ready together (CookPlanner.Together): the main's input and each dish's.
  function together(main, dishes) {
    if (dishes.length === 0) return plan(main);
    var inputs = [main].concat(dishes), start = main.start || main.now || Date.now();
    function with_(input, serve, from) { return Object.assign({}, input, { serve: serve, start: from }); }
    var forward = main.serve ? [] : inputs.map(function (i) { return plan(with_(i, null, start)); });
    var serve = main.serve || Math.max.apply(null, forward.map(function (p) { return Date.parse(p.serveTime); }));
    var overDays = inputs.some(function (i) { return splits(i.recipe); });
    var plans = inputs.map(function (i, d) { return !main.serve && !splits(i.recipe) && Date.parse(forward[d].serveTime) === serve ? forward[d] : plan(with_(i, serve, !splits(i.recipe) ? null : main.serve ? i.start : start)); });
    var firsts = [], weighed = [], ingredients = [], steps = [], next = plans.map(function () { return 0; });
    plans.forEach(function (p) { firsts.push(ingredients.length); weighed = weighed.concat(p.weighedIngredients.map(function (i) { return i + ingredients.length; })); ingredients = ingredients.concat(p.ingredients); });
    // Over days, what's done moves the times but never the numbers: the order is that of the waits as the recipes like them.
    order(overDays ? inputs.map(function (i) { return nominal(i, serve); }) : plans).forEach(function (d) {
      var step = plans[d].steps[next[d]++], first = firsts[d];
      steps.push(Object.assign({}, step, { number: steps.length + 1, dish: inputs[d].recipe.title, ingredientIndexes: step.ingredientIndexes.map(function (x) { return x + first; }) }));
    });
    var joined = overDays ? joinParts(steps, plans, inputs, serve) : { parts: [], readyTime: null };
    var begins = Math.min.apply(null, plans.map(function (p) { return Date.parse(p.startTime); }));
    // The main's roast has its own timeline; a dish's roast says so through heat changes.
    var roasts = [];
    plans.forEach(function (p, i) { if (p.roast && inputs[i].recipe.roastProfileId !== '' && inputs[i].profile) roasts.push({ roast: p.roast, profile: inputs[i].profile, dish: inputs[i].recipe.title, announced: i === 0 }); });
    return heat(Object.assign({}, plans[0], {
      steps: steps, parts: joined.parts, readyTime: joined.readyTime, ingredients: ingredients, weighedIngredients: weighed, startTime: iso(begins), totalMinutes: round((serve - begins) / MINUTE),
      dishes: plans.map(function (p, i) { return { recipeId: p.recipeId, title: inputs[i].recipe.title, servings: p.servings, scale: p.scale, ingredientCount: p.ingredients.length }; }),
    }), roasts, main.recipe.title);
  }
  // Whose step comes next: the earliest to start, the earlier recipe on a tie.
  function order(plans) {
    var out = [], next = plans.map(function () { return 0; });
    for (;;) {
      var d = -1;
      plans.forEach(function (p, i) {
        if (next[i] < p.steps.length && (d < 0 || Date.parse(p.steps[next[i]].startTime) < Date.parse(plans[d].steps[next[d]].startTime))) d = i;
      });
      if (d < 0) return out;
      out.push(d);
      next[d]++;
    }
  }
  function scaleOf(p, index) {
    if ((p.weighedIngredients || []).indexOf(index) >= 0) return 1;
    // Toppings are worked out from their own size, not the dough's amounts.
    if (isMealLine(p, index) || (p.pizzas || []).some(function (z) { return index >= z.firstIngredient && index < z.firstIngredient + z.ingredientCount; })) return 1;
    var dish = (p.dishes || []).find(function (d) { index -= d.ingredientCount; return index < 0; });
    return dish ? dish.scale : p.scale;
  }

  // ---- Pizza (PizzaAmounts, PizzaSize, PizzaCook) ----

  var READY = 'Get the toppings ready.', GARNISH = 'Out of the oven, put on what goes on last.', REST = 'Get the rest ready.', FINISH = 'Finish it with what goes on last.',
    SET_OUT = 'Put everything on the table, and everyone makes their own.', BAKES = /\b(?:bake|baked|baking|cook|cooked|grill|oven|barbecue)\b/i,
    BAKE_IT = /\b(?:bake|grill|barbecue|cook)\b/i, IN_THE_OVEN = /\b(?:in|into|to) (?:the|a|your) (?:\w+ )?oven\b/i,
    TOPS = /\b(?:toppings?|topped|top (?:it|them|each|the|with|your|and))\b/i;
  function doughScale(made, sizeMm, bases, baseMm, servings) {
    if (sizeMm === 0 && made > 0 && (bases > 0 ? bases : servings) > 0) return made / (bases > 0 ? bases : servings);
    return !(made > 0 && sizeMm > 0 && bases > 0 && baseMm > 0) ? 1 : (made * sizeMm * sizeMm) / (bases * baseMm * baseMm);
  }
  function toppingScale(sizeMm, writtenMm) { return !(sizeMm > 0 && writtenMm > 0) ? 1 : (sizeMm * sizeMm) / (writtenMm * writtenMm); }
  function pizzasMade(kinds) { return kinds.reduce(function (n, k) { return n + k.count; }, 0); }
  function sizeNumber(mm, inches) { return text(Math.round(mm / (inches ? 25.4 : 10) * 2) / 2, 1); }
  function sizeText(mm, inches) { return inches ? sizeNumber(mm, true) + '"' : sizeNumber(mm, false) + ' cm'; }
  function sizeBoth(mm, inches) { return sizeText(mm, inches) + ' (' + sizeText(mm, !inches) + ')'; }
  // For a dough, how big each pizza is, as the home says it.
  function sizeOf(input) { var mm = input.pizza && input.pizza.sizeMm !== null ? input.pizza.sizeMm : input.recipe.baseMm; return mm > 0 ? sizeText(mm, ways.inches) : null; }
  function basesAt(bases, scale) { return !(bases > 0) ? 0 : Math.max(1, Math.floor(bases * (scale > 0 ? scale : 1) + 0.5)); }
  function basesOf(input, scale) { return several(input) ? pizzasMade(input.pizza.pizzas) : basesAt(input.recipe.bases, scale); }
  function topOf(method) {
    var first = 0, bake = -1, i;
    method.forEach(function (s, n) { if (waitOf(s.timing)) first = n + 1; });
    var says = function (s) { return s.written || s.text; };
    for (i = first; i < method.length; i++) if (method[i].appliance && method[i].appliance !== 'APPLIANCE_UNSPECIFIED' || (bake >= 0 && bakesNow(method[i]))) bake = i;
    for (i = method.length - 1; bake < 0 && i >= first; i--) if (BAKES.test(says(method[i]))) bake = i;
    if (bake < 0) bake = Math.max(first, method.length - 1);
    for (i = Math.min(bake, method.length - 1); i >= first; i--) if (TOPS.test(says(method[i]))) return { top: i, bake: bake };
    return { top: bake, bake: bake };
  }
  // As PizzaCook.BakesNow: a bake that doesn't name the oven a step before it heated.
  function bakesNow(s) {
    var t = s.timing || {}, says = s.written || s.text;
    return (t.kind === 'STEP_TIMING_KIND_ROAST_GUIDE' && t.roastStage === 'ROAST_STAGE_OVEN') || BAKE_IT.test(says) || (t.minutes > 0 && IN_THE_OVEN.test(says));
  }
  // As CookedFor: what a meal is cooked for. asked: the servings said; own: the dish it's cooked from, when the meal is only a name ({ servings, null for the meal's; extra, later });
  // byBatch: made only in whole batches; eaters: who the meal feeds; later: its leftovers.
  function cookedFor(m) {
    function within(n) { return Math.min(100, Math.max(1, n)); }
    return { servings: m.own ? within((m.own.servings === null ? m.asked : m.own.servings) + m.own.extra + m.own.later) : m.asked + m.extra + m.later, lines: within((m.asked > 0 && !m.byBatch ? m.asked : m.eaters) + m.later) };
  }
  function part(line) { return line.meal || {}; }
  function isDish(line) { var m = part(line); return !!m.freezerBatchId || !!(m.make && m.recipeId); }
  function isGarnish(line) { return part(line).part === 'MEAL_PART_KIND_GARNISH'; }
  function isMealLine(p, index) { return index >= (p.mealLinesFirst || 0) && index < (p.mealLinesFirst || 0) + (p.mealLinesCount || 0); }
  // Made for how many there are, rather than for who's eating.
  function several(input) { return !!input.pizza && input.pizza.sizeMm !== null && input.pizza.own; }
  // As PizzaRules.Many: "burgers", "sandwiches", "potatoes".
  function many(one) { return /(s|x|ch|sh|ato)$/i.test(one) ? one + 'es' : /y$/i.test(one) && !/[aeou]y$/i.test(one) ? one.slice(0, -1) + 'ies' : one + 's'; }
  // As MealChoiceText.On: "Mozzarella, ham; then basil leaves".
  function onText(lines) {
    function names(after) { return lines.filter(function (l) { return isGarnish(l) === after; }).map(function (l) { return l.name; }).join(', '); }
    var on = names(false), after = names(true), all = on + (after ? (on ? '; ' : '') + 'then ' + after : '');
    return all.charAt(0).toUpperCase() + all.slice(1);
  }
  // As MealToCook.Of: a planned meal as pizzaCook takes it, eating: how many it's cooked for.
  function mealOf(entry, eating) {
    return { sizeMm: entry.pizza ? entry.pizza.sizeMm || 0 : null, pizzas: entry.pizza ? entry.pizza.pizzas || [] : [], lines: entry.lines || [], title: entry.recipeTitle, each: entry.pizza ? entry.pizza.each || '' : '',
      own: !!entry.recipeId, eating: eating };
  }
  // A meal's recipe as it's cooked. meal: { sizeMm (0: several of no size; null: an ordinary meal), pizzas: [{ name, count, writtenMm, toppings }], lines, title, each,
  // own (false: the recipe is one of its dishes), eating }.
  function pizzaCook(input, meal) {
    var size = meal.sizeMm === undefined ? null : meal.sizeMm, kinds = size === null ? [] : meal.pizzas || [], lines = (meal.lines || []).filter(function (l) { return !isDish(l); }), own = meal.own !== false;
    if (size === null && !lines.length) return input;
    var method = input.recipe.method.slice(), at = { ready: -1, top: -1, garnish: -1, setOut: -1 }, added = [];
    function put(i, text) { method.splice(i, 0, { text: text, timing: { kind: 'STEP_TIMING_KIND_NONE' }, appliance: 'APPLIANCE_UNSPECIFIED', celsius: 0 }); added.push(i); return i; }
    if (size > 0) {
      var of = topOf(method);
      at.ready = put(of.top, READY);
      at.top = of.top + 1 < method.length ? of.top + 1 : -1;
      if (lines.some(isGarnish) || kinds.some(function (k) { return (k.toppings || []).some(isGarnish); })) at.garnish = put(Math.min(of.bake + 2, method.length), GARNISH);
    } else {
      if (size !== null || lines.some(function (l) { return !isGarnish(l) && !part(l).atTable; }))
        at.ready = put(method.length && !waitOf(method[method.length - 1].timing) ? method.length - 1 : method.length, REST);
      if (size !== null) at.top = put(method.length, 'Put each ' + (meal.each || 'pizza') + ' together.');
      if (lines.some(function (l) { return isGarnish(l) && !part(l).atTable; })) at.garnish = put(method.length, FINISH);
    }
    if (lines.some(function (l) { return part(l).atTable; })) at.setOut = put(method.length, SET_OUT);
    return Object.assign({}, input, {
      recipe: Object.assign({}, input.recipe, { title: size !== null && own ? meal.title || 'Pizza' : input.recipe.title, method: method }),
      pizza: { sizeMm: size, pizzas: kinds, lines: lines, own: own, each: meal.each || '', eating: meal.eating || 0, added: added, at: at },
    });
  }
  // The recipe's own number for a step; 0 for one put in.
  function ownStep(pizza, number) {
    if (!pizza) return number;
    return pizza.added.indexOf(number - 1) >= 0 ? 0 : number - pizza.added.filter(function (a) { return a < number - 1; }).length;
  }
  function withPizzas(pizza, p, servings) {
    if (!pizza) return p;
    var size = pizza.sizeMm, at = pizza.at;
    function goes(step, first, count) { for (var i = 0; i < count; i++) p.steps[step].ingredientIndexes = p.steps[step].ingredientIndexes.concat([first + i]); }
    function out(l) { return !isDish(l); }
    if (size !== null) {
      p.pizzaMm = size;
      p.pizzaSize = size > 0 ? sizeBoth(size, ways.inches) : '';
      p.pizzaWord = !pizza.each ? '' : pizzasMade(pizza.pizzas) === 1 ? pizza.each : many(pizza.each);
      p.pizzas = pizza.pizzas.map(function (k) {
        var by = toppingScale(size, k.writtenMm), first = p.ingredients.length, toppings = k.toppings || [];
        function last(t) { return size > 0 && isGarnish(t); }
        var on = toppings.filter(function (t) { return !last(t); }), after = toppings.filter(last), got = on.filter(out), put = after.filter(out);
        p.ingredients = p.ingredients.concat(got.concat(put).map(function (t) { return scaled(t, k.count * by); }));
        goes(at.ready, first, got.length);
        if (put.length) goes(at.garnish, first + got.length, put.length);
        return { name: k.name, count: k.count, firstIngredient: first, ingredientCount: got.length + put.length, garnishCount: put.length,
          each: on.map(function (t) { return scaled(t, by); }), garnish: after.map(function (t) { return scaled(t, by); }) };
      });
    }
    var times = size !== null ? Math.max(1, pizzasMade(pizza.pizzas)) : pizza.eating > 0 ? pizza.eating : Math.max(1, servings);
    p.mealLinesFirst = pizza.lines.length ? p.ingredients.length : 0;
    p.mealLinesCount = pizza.lines.length;
    pizza.lines.forEach(function (l) {
      goes(part(l).atTable ? at.setOut : isGarnish(l) && at.garnish >= 0 ? at.garnish : at.ready, p.ingredients.length, 1);
      p.ingredients = p.ingredients.concat([scaled(l, times)]);
    });
    function is(step, kind) { if (step >= 0) p.steps[step].pizzaStep = 'PIZZA_STEP_' + kind; }
    is(at.ready, 'GET_READY');
    is(at.top, 'TOP');
    is(at.garnish, 'GARNISH');
    is(at.setOut, 'SET_OUT');
    return p;
  }
  function madeText(p) { var n = pizzasMade(p.pizzas); return (p.pizzaWord ? n + ' ' + p.pizzaWord : n === 1 ? '1 pizza' : n + ' pizzas') + (p.pizzaSize ? ', ' + p.pizzaSize : ''); }

  // ---- Over days (CookPlannerOverDays, PartSchedule) ----

  var DAY = 1440, NEVER = 1e14, LONG_WAIT = 'STEP_TIMING_KIND_LONG_WAIT';
  function waitOf(timing) {
    return timing && timing.kind === LONG_WAIT ? { minutes: timing.waitMinutes, shortest: timing.shortestMinutes || timing.waitMinutes, longest: timing.longestMinutes || timing.waitMinutes } : null;
  }
  // As CookedAhead.Of (ADR-0019): cooked ahead of the day it's eaten, a long wait after all the cooking is the wait for that day, not one of its own.
  function cookedAhead(recipe) {
    if (!splits(recipe)) return recipe;
    var kind = function (s) { return (s.timing && s.timing.kind) || ''; }, last = -1;
    recipe.method.forEach(function (s, i) { if ((s.appliance && s.appliance !== 'APPLIANCE_UNSPECIFIED') || kind(s) === 'STEP_TIMING_KIND_ROAST_GUIDE') last = i; });
    if (last < 0) recipe.method.forEach(function (s, i) { if (kind(s) === 'STEP_TIMING_KIND_FIXED' || kind(s) === 'STEP_TIMING_KIND_PER_KG') last = i; });
    if (last < 0) return recipe;
    return Object.assign({}, recipe, { method: recipe.method.map(function (s, i) { return i > last && kind(s) === LONG_WAIT ? Object.assign({}, s, { timing: { kind: 'STEP_TIMING_KIND_NONE' } }) : s; }) });
  }
  function splits(recipe) { return recipe.method.some(function (s) { return !!waitOf(s.timing); }); }
  function split(recipe) {
    var parts = [], from = 0;
    recipe.method.forEach(function (s, i) {
      if (!waitOf(s.timing)) return;
      parts.push({ from: from, to: i + 1, wait: waitOf(s.timing), name: s.timing.partName || '' });
      from = i + 1;
    });
    parts.push({ from: from, to: recipe.method.length, wait: null, name: '' });
    return parts;
  }
  function minutesSaid(minutes) { return minutes > 0 && minutes <= 720 ? minutes : 0; }
  function layOut(input, grams, parts, p, roastPart, end) {
    var recipe = input.recipe, part = parts[p], profile = recipe.roastProfileId ? input.profile : null;
    var meat = profile && p === roastPart ? roast(profile, grams, input.doneness, end) : null;
    var steps = recipe.method.slice(part.from, part.to).map(function (s, i) { return time(part.from + i + 1, s, s.written || s.text, input, profile, meat, grams); });
    var starts = [], cursor = end, begins = end, firstTimed = -1, i;
    for (i = steps.length - 1; i >= 0; i--) {
      if (steps[i].pinned !== null) { starts[i] = steps[i].pinned; cursor = Math.min(cursor, starts[i]); }
      else { cursor -= steps[i].step.minutes * MINUTE; starts[i] = cursor; }
      if (steps[i].pinned !== null || steps[i].step.minutes > 0) { firstTimed = i; begins = Math.min(begins, starts[i]); }
    }
    if (meat) meat.steps.forEach(function (s) { begins = Math.min(begins, Date.parse(s.startTime)); });
    var work = (p === 0 ? minutesSaid(recipe.prepMinutes) : 0) + (p === parts.length - 1 ? minutesSaid(recipe.cookMinutes) : 0);
    if (work * MINUTE > end - begins) begins = end - work * MINUTE;
    var handsOn = steps.length - (part.wait ? 1 : 0);
    for (i = 0; i < (firstTimed < 0 ? handsOn : firstTimed); i++) starts[i] = begins;
    return { begins: begins, roast: meat, steps: steps, starts: starts };
  }
  function measure(input, grams) {
    var parts = split(input.recipe), roastPart = parts.length - 1, i;
    for (i = parts.length - 1; i >= 0; i--) {
      if (input.recipe.method.slice(parts[i].from, parts[i].to).some(function (s) { return s.timing && s.timing.kind === 'STEP_TIMING_KIND_ROAST_GUIDE'; })) { roastPart = i; break; }
    }
    var end = Date.UTC(2020, 0, 1);
    return {
      parts: parts, roastPart: roastPart, lengths: parts.map(function (_, p) { return round((end - layOut(input, grams, parts, p, roastPart, end).begins) / MINUTE); }),
      waits: parts.filter(function (p) { return p.wait; }).map(function (p) { return p.wait; }),
    };
  }

  // Whole minutes on the household's clock, and back.
  function wall(ms) { return Math.floor((ms + ahead(ms)) / MINUTE); }
  function unwall(w) { var text = new Date(w * MINUTE).toISOString(); return at(text.slice(0, 10), text.slice(11, 16)); }
  function minutesOf(hhmm) { return Number(hhmm.slice(0, 2)) * 60 + Number(hhmm.slice(3, 5)); }
  function awayFromDay(w) { var t = w % DAY; return t < 420 ? 420 - t : Math.max(0, t - 1260); }
  function nearest(a, b, preferred, usual, otherwise) {
    if (a >= b) return a;
    var best = null, w, day;
    for (w = Math.floor(a / DAY) * DAY + usual; w <= b; w += DAY) if (w >= a && (best === null || Math.abs(w - preferred) < Math.abs(best - preferred))) best = w;
    if (best !== null) return best;
    for (day = Math.floor(a / DAY) * DAY; day <= b; day += DAY) {
      var from = Math.max(a, day + 420), to = Math.min(b, day + 1260);
      if (from > to) continue;
      w = Math.min(Math.max(otherwise, from), to);
      if (best === null || Math.abs(w - otherwise) < Math.abs(best - otherwise)) best = w;
    }
    return best !== null ? best : awayFromDay(a) < awayFromDay(b) ? a : b;
  }
  function earlyAt(input) { return minutesOf(input.earlyAt || ways.earlyStepsAt); }
  function clamp(n, a, b) { return Math.min(Math.max(n, a), b); }

  function partTimes(lengths, waits, serve, now, input, started) {
    var last = lengths.length - 1, finalStart = serve - lengths[last] * MINUTE, known = {}, ends = [], pins = [], i;
    (input.known || []).forEach(function (k) { if (k.number >= 1 && k.number <= last && !known[k.number - 1]) known[k.number - 1] = k; });
    var from = clamp((input.from || 1) - 1, 0, last), over = -1;
    for (i = 0; i <= last; i++) { ends[i] = known[i] && known[i].doneAt ? known[i].doneAt : null; pins[i] = null; }
    if (started && from < last && ends[from] === null) ends[from] = started + lengths[from] * MINUTE;
    for (i = 0; i < last; i++) if (ends[i] !== null) over = i;
    var first = Math.max(over + 1, from), after = first === over + 1 && over >= 0 ? wall(ends[over]) : null;
    var today = Math.floor(wall(now) / DAY) * DAY, final = wall(finalStart);
    var low = [], high = [], soonest = [], latest = [];
    function bound() {
      var i;
      low[last] = high[last] = final;
      for (i = last - 1; i >= 0; i--) {
        low[i] = pins[i] !== null ? pins[i] : low[i + 1] - waits[i].longest - lengths[i];
        high[i] = pins[i] !== null ? pins[i] : high[i + 1] - waits[i].shortest - lengths[i];
      }
      for (i = first; i <= last; i++) {
        soonest[i] = i > first ? soonest[i - 1] + lengths[i - 1] + waits[i - 1].shortest : after !== null ? after + waits[over].shortest : -NEVER;
        latest[i] = i > first ? latest[i - 1] + lengths[i - 1] + waits[i - 1].longest : after !== null ? after + waits[over].longest : NEVER;
        if (i === first) soonest[i] = Math.max(soonest[i], today);
        if (pins[i] !== null) soonest[i] = latest[i] = pins[i];
      }
    }
    bound();
    for (i = first; i < last; i++) {
      if (!known[i] || !known[i].movedTo || wall(known[i].movedTo) < today) continue;
      var a = Math.max(low[i], soonest[i]), b = Math.min(high[i], latest[i]);
      if (a > b) continue;
      pins[i] = clamp(wall(known[i].movedTo), a, b);
      bound();
    }
    var ready = null;
    if (first < last || after !== null) {
      var could = after !== null ? after + waits[over].shortest : -NEVER;
      if (first < last) could = Math.max(could, wall(now));
      for (i = first; i < last; i++) could += lengths[i] + waits[i].shortest;
      if (could > final + 1) {
        var served = wall(serve);
        ready = unwall(served + Math.floor((could + lengths[last] - served + DAY - 1) / DAY) * DAY);
      }
    }
    var starts = [], usual = earlyAt(input);
    starts[last] = final;
    if (ready === null) {
      for (i = last - 1; i >= first; i--) {
        var lo = Math.max(starts[i + 1] - waits[i].longest - lengths[i], soonest[i]), hi = Math.min(starts[i + 1] - waits[i].shortest - lengths[i], latest[i]);
        var preferred = i === first && after !== null ? after + waits[over].minutes : starts[i + 1] - waits[i].minutes - lengths[i];
        starts[i] = lo >= hi ? Math.max(hi, soonest[i]) : pins[i] !== null ? pins[i] : nearest(lo, hi, preferred, usual, preferred < today ? hi : preferred);
      }
    } else {
      for (i = first; i < last; i++) starts[i] = i > first ? starts[i - 1] + lengths[i - 1] + waits[i - 1].shortest : Math.max(soonest[i], today + usual);
    }
    for (i = first - 1; i >= 0; i--) starts[i] = ends[i] !== null ? wall(ends[i]) - lengths[i] : Math.min(high[i], starts[i + 1] - waits[i].shortest - lengths[i]);
    return {
      serve: serve, ready: ready,
      parts: starts.map(function (w, i) {
        var start = i === last ? finalStart : ends[i] !== null ? ends[i] - lengths[i] * MINUTE : unwall(w);
        return { start: start, end: start + lengths[i] * MINUTE, doneAt: i < last && known[i] && known[i].doneAt ? known[i].doneAt : null };
      }),
    };
  }

  function serveFrom(lengths, waits, start, input) {
    var last = lengths.length - 1, from = clamp((input.from || 1) - 1, 0, last), i;
    if (from === last) return start + lengths[last] * MINUTE;
    var end = wall(start + lengths[from] * MINUTE);
    for (i = from + 1; i < last; i++) {
      var w = waits[i - 1];
      end = nearest(end + w.shortest, end + w.longest, end + w.minutes, earlyAt(input), end + w.minutes) + lengths[i];
    }
    var rest = waits[last - 1], served = end + rest.minutes + lengths[last];
    return unwall(nearest(end + rest.shortest + lengths[last], end + rest.longest + lengths[last], served, minutesOf(ways.eatAt), served));
  }

  function overDaysPlan(input, servings, scale, grams) {
    var m = measure(input, grams), from = clamp(input.from || 1, 1, m.parts.length), now = input.now || Date.now();
    function at(begins) {
      var serve = input.serve || serveFrom(m.lengths, m.waits, begins || now, input);
      var started = from < m.parts.length ? begins || (input.serve ? null : now) : null;
      var p = placed(input, servings, scale, grams, m, partTimes(m.lengths, m.waits, serve, now, input, started), from);
      return heat(p, p.roast && input.profile ? [{ roast: p.roast, profile: input.profile, dish: input.recipe.title, announced: true }] : [], input.recipe.title);
    }
    var p = at(input.start), mine = function (p) { return p.parts.find(function (x) { return x.number === from; }); };
    if (input.serve && (!input.start || from === m.parts.length)) return p;
    if (!mine(p) || mine(p).doneTime) return p;
    var began = input.start || now, heating = heatsFor(p, began);
    if (heating <= 0) return p;
    p = at(began + heating);
    p.startTime = mine(p).startTime = iso(began);
    return p;
  }

  // Every wait as the recipe likes it and nothing done: only its steps' order is used.
  function nominal(input, serve) {
    input = Object.assign({}, input, { serve: serve, start: null });
    if (!splits(input.recipe)) return plan(input);
    var grams = needsWeight(input.recipe) ? input.grams || 0 : 0, m = measure(input, grams), times = [], end = serve, p;
    for (p = m.parts.length - 1; p >= 0; p--) {
      var start = end - m.lengths[p] * MINUTE;
      times[p] = { start: start, end: end, doneAt: null };
      if (p > 0) end = start - m.waits[p - 1].minutes * MINUTE;
    }
    return placed(input, 1, 1, grams, m, { serve: serve, ready: null, parts: times }, 1);
  }

  function placed(input, servings, scale, grams, m, times, from) {
    var steps = [], starts = [], meat = null;
    m.parts.forEach(function (part, p) {
      var laid = layOut(input, grams, m.parts, p, m.roastPart, times.parts[p].end);
      meat = meat || laid.roast;
      laid.steps.forEach(function (s, i) { s.step.part = p + 1; s.step.text = stepText(s.step.text, input.recipe.ingredients, scale, input.picks, sizeOf(input), basesOf(input, scale)); steps.push(s); starts.push(laid.starts[i]); });
      if (part.wait) {
        starts[starts.length - 1] = times.parts[p].doneAt || times.parts[p].end;
        steps[steps.length - 1].step.waitEndTime = iso(times.parts[p + 1].start);
      }
    });
    var next = times.parts.slice(from - 1).find(function (p) { return !p.doneAt; }) || times.parts[times.parts.length - 1];
    var made_ = made(input, servings, scale, grams, meat, next.start, times.serve, steps, starts);
    made_.parts = m.parts.map(function (part, p) {
      var t = times.parts[p];
      return { number: p + 1, name: part.name, dish: '', startTime: iso(t.start), endTime: iso(t.end), doneTime: t.doneAt ? iso(t.doneAt) : null, waitEndTime: part.wait ? iso(times.parts[p + 1].start) : null };
    }).filter(function (_, p) { return m.parts[p].from !== m.parts[p].to; });
    made_.readyTime = times.ready === null ? null : iso(times.ready);
    return made_;
  }

  function joinParts(steps, plans, inputs, serve) {
    var parts = [], numbers = {}, readies = plans.map(function (p) { return p.readyTime ? Date.parse(p.readyTime) : 0; });
    steps.forEach(function (s) {
      var d = inputs.findIndex(function (i) { return i.recipe.title === s.dish; });
      var part = (plans[d].parts || []).find(function (p) { return p.number === s.part && p.waitEndTime; }), key = s.dish + '\n' + s.part;
      if (!part || numbers[key]) return;
      numbers[key] = parts.length + 1;
      parts.push(Object.assign({}, part, { number: numbers[key], dish: s.dish }));
    });
    var last = parts.length + 1;
    steps.forEach(function (s) { s.part = numbers[s.dish + '\n' + s.part] || last; });
    if (steps.some(function (s) { return s.part === last; })) {
      var begins = [];
      plans.forEach(function (p) {
        var final = p.parts && p.parts.length ? p.parts.find(function (x) { return !x.waitEndTime; }) : p;
        if (final) begins.push(Date.parse(final.startTime));
      });
      parts.push({ number: last, name: '', dish: '', startTime: iso(Math.min.apply(null, begins)), endTime: iso(serve), doneTime: null, waitEndTime: null });
    }
    var ready = Math.max.apply(null, readies);
    return { parts: parts, readyTime: ready > 0 ? iso(ready) : null };
  }

  // CookPlanner.Together with some of it done. sofar: { startPart, waitsDone: { step: ms }, startedAt }.
  function carryOn(main, dishes, sofar) {
    var inputs = [main].concat(dishes);
    if (!inputs.some(function (i) { return splits(i.recipe); })) return together(main, dishes);
    var any = main.serve || main.now || Date.now();
    var numbered = together(Object.assign({}, main, { serve: any, start: null }), dishes.map(function (d) { return Object.assign({}, d, { serve: any, start: null }); }));
    var waits = numbered.steps.filter(function (s) { return s.timing.kind === LONG_WAIT; });
    var last = waits.reduce(function (most, s) { return Math.max(most, s.part); }, 0) + 1;
    var worked = inputs.map(function (input) {
      if (!splits(input.recipe)) return Object.assign({}, input, { start: sofar.startPart < last ? null : input.start });
      var mine = waits.filter(function (s) { return dishes.length === 0 || s.dish === input.recipe.title; });
      var known = (input.known || []).filter(function (k) { return !mine[k.number - 1] || !sofar.waitsDone[mine[k.number - 1].number]; });
      mine.forEach(function (s, i) { if (sofar.waitsDone[s.number]) known.push({ number: i + 1, doneAt: sofar.waitsDone[s.number] }); });
      return Object.assign({}, input, {
        start: sofar.startPart >= last ? input.start : mine.some(function (w) { return w.part === sofar.startPart; }) ? sofar.startedAt : null,
        from: 1 + mine.filter(function (w) { return w.part < sofar.startPart; }).length, known: known,
      });
    });
    return together(worked[0], worked.slice(1));
  }

  function build(input, servings, scale, grams, serve) {
    var recipe = input.recipe;
    var profile = recipe.roastProfileId ? input.profile : null;
    var meat = profile ? roast(profile, grams, input.doneness, serve) : null;
    // What's saved for offline has a step as it's written beside its words (/offline/recipes).
    var written = recipe.method.map(function (s) { return s.written || s.text; });
    var steps = recipe.method.map(function (s, i) { return time(i + 1, s, stepText(written[i], recipe.ingredients, scale, input.picks, sizeOf(input), basesOf(input, scale)), input, profile, meat, grams); });

    var cursor = serve, starts = [], i;
    for (i = steps.length - 1; i >= 0; i--) {
      if (steps[i].pinned !== null) {
        starts[i] = steps[i].pinned;
        if (starts[i] < cursor) cursor = starts[i];
      } else {
        cursor -= steps[i].step.minutes * MINUTE;
        starts[i] = cursor;
      }
    }

    var begins = serve, firstTimed = steps.length;
    for (i = steps.length - 1; i >= 0; i--) {
      if (steps[i].pinned === null && steps[i].step.minutes <= 0) continue;
      firstTimed = i;
      begins = Math.min(begins, starts[i]);
    }
    if (meat) meat.steps.forEach(function (s) { begins = Math.min(begins, Date.parse(s.startTime)); });
    var work = Math.max(0, recipe.prepMinutes) + Math.max(0, recipe.cookMinutes);
    if (work * MINUTE > serve - begins) begins = serve - work * MINUTE;
    for (i = 0; i < firstTimed; i++) starts[i] = begins;
    return made(input, servings, scale, grams, meat, begins, serve, steps, starts);
  }

  function made(input, servings, scale, grams, meat, begins, serve, steps, starts) {
    var recipe = input.recipe;
    var lines = used(recipe.ingredients, input.picks);
    var uses = stepIngredients(lines, recipe.method.map(function (s, i) { return input.pizza && input.pizza.added.indexOf(i) >= 0 ? '' : named(s.written || s.text, said); }));
    return withPizzas(input.pizza, {
      recipeId: recipe.id, servings: servings, scale: scale,
      ingredients: lines.map(function (line) { return scaled(line, scale); }), weighedIngredients: input.weighed && lines.indexOf(input.weighed) >= 0 ? [lines.indexOf(input.weighed)] : [],
      steps: steps.map(function (s, n) { return Object.assign(s.step, { startTime: iso(starts[n]), ingredientIndexes: uses[n] }); }),
      roast: meat, startTime: iso(begins), serveTime: iso(serve), totalMinutes: round((serve - begins) / MINUTE),
      weightGrams: grams, doneness: meat ? meat.doneness : 'DONENESS_UNSPECIFIED', parts: [], readyTime: null, pizzas: [], pizzaMm: 0, pizzaSize: '', pizzaWord: '', mealLinesFirst: 0, mealLinesCount: 0,
    }, servings);
  }

  function time(number, source, words, input, profile, meat, grams) {
    // The recipe's own number for it: none for a step its meal puts in.
    var recipe = input.recipe, own = ownStep(input.pizza, number);
    var timing = source.timing || { kind: 'STEP_TIMING_KIND_NONE', minutes: 0, minutesPerKg: 0, plusMinutes: 0, roastStage: 'ROAST_STAGE_UNSPECIFIED' };
    var step = { number: number, text: words, timing: timing, minutes: 0, timingNote: '', appliance: source.appliance || 'APPLIANCE_UNSPECIFIED', celsius: source.celsius || 0, part: 0, waitEndTime: null,
      recipeId: own ? recipe.id || '' : '', recipeStepNumber: own, photos: (recipe.photos || []).filter(function (p) { return own && p.stepNumber === own; }) };
    var pinned = null;
    function at() {
      for (var k = 0; k < arguments.length; k++) {
        var kind = 'ROAST_STEP_KIND_' + arguments[k];
        var found = meat.steps.find(function (s) { return s.kind === kind; });
        if (found) return Date.parse(found.startTime);
      }
      return null;
    }
    if (timing.kind === 'STEP_TIMING_KIND_FIXED') {
      step.minutes = timing.minutes;
    } else if (timing.kind === 'STEP_TIMING_KIND_PER_KG') {
      step.minutes = round(timing.minutesPerKg * grams / 1000 + timing.plusMinutes);
      step.timingNote = perKgNote(timing.minutesPerKg, grams, timing.plusMinutes);
    } else if (timing.kind === 'STEP_TIMING_KIND_ROAST_GUIDE' && profile && meat) {
      if (timing.roastStage === 'ROAST_STAGE_BENCH') {
        step.minutes = profile.benchMinutes;
        pinned = at('BENCH', 'INITIAL', 'ROAST');
      } else if (timing.roastStage === 'ROAST_STAGE_REST') {
        step.minutes = profile.restMinutes;
        pinned = at('REST');
      } else {
        step.minutes = meat.ovenMinutes;
        pinned = at('INITIAL', 'ROAST');
        step.timingNote = perKgNote(timingFor(profile, meat.doneness).minutesPerKg, grams, profile.initialMinutes);
      }
    }
    return { step: step, pinned: pinned };
  }

  function perKgNote(perKg, grams, plus) {
    return text(perKg, 2) + ' min per kg × ' + kg(grams) + ' kg' + (plus > 0 ? ' + ' + plus + ' min' : '');
  }

  // ---- The words ----

  function duration(minutes) {
    if (minutes <= 0) return '';
    if (minutes < 60) return minutes + ' min';
    return Math.floor(minutes / 60) + ' h' + (minutes % 60 === 0 ? '' : ' ' + (minutes % 60) + ' min');
  }

  var zone = 'Australia/Brisbane';
  function local(ms) {
    var parts = {};
    new Intl.DateTimeFormat('en-AU', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
      .formatToParts(new Date(ms)).forEach(function (p) { parts[p.type] = p.value; });
    return { date: parts.year + '-' + parts.month + '-' + parts.day, hour: +parts.hour, minute: +parts.minute };
  }
  function clock(ms) {
    var t = local(ms);
    if (ways.clock === 24) return String(t.hour).padStart(2, '0') + ':' + String(t.minute).padStart(2, '0');
    return (t.hour % 12 || 12) + ':' + String(t.minute).padStart(2, '0') + (t.hour < 12 ? ' am' : ' pm');
  }
  // As CookSessionModel.Early.
  function early(plan, now) { return ways.finishAsks > 0 && !!plan.serveTime && Date.parse(plan.serveTime) - now >= ways.finishAsks * 60000; }
  function addDays(date, days) { return new Date(Date.parse(date + 'T00:00:00Z') + days * 86400000).toISOString().slice(0, 10); }
  function dayName(date, short) {
    return new Intl.DateTimeFormat('en-AU', { timeZone: 'UTC', weekday: short ? 'short' : 'long', day: 'numeric' }).format(new Date(date + 'T00:00:00Z')).replace(',', '');
  }
  function ahead(ms) {
    var seen = local(ms);
    return Date.parse(seen.date + 'T' + String(seen.hour).padStart(2, '0') + ':' + String(seen.minute).padStart(2, '0') + ':00Z') - ms;
  }
  // That clock time on that date, in the household's zone, as ServeTimes.At has it. The clocks may change that day, so it's looked at from the day before and the day after.
  // One that comes twice is the second, and one that doesn't come is moved forward: the later of the two either way.
  function at(date, hhmm) {
    var asked = Date.parse(date + 'T' + hhmm + ':00Z');
    var both = [asked - ahead(asked - 86400000), asked - ahead(asked + 86400000)];
    var real = both.filter(function (ms) { return ms + ahead(ms) === asked; });
    return Math.max.apply(null, real.length ? real : both);
  }

  function scaleText(p) { return p.pizzas && p.pizzas.length ? madeText(p) : p.dishes && p.dishes.length ? p.dishes.length + ' dishes, ready together' : Math.abs(p.scale - 1) < 0.0001 || p.scale <= 0 ? 'Ingredients as written' : 'Ingredients scaled ×' + text(p.scale, 2); }

  // ahead: cooked before the day it's eaten (ADR-0019), so it's ready then.
  function summary(p, now, ahead) {
    var serve = Date.parse(p.serveTime), date = local(serve).date, today = local(now).date;
    var day = date === today ? '' : date === addDays(today, 1) ? ' tomorrow' : ' ' + dayName(date);
    var from = p.parts && p.parts.length ? local(Date.parse(p.startTime)).date : today;
    return 'Start ' + clock(Date.parse(p.startTime)) + (from === today ? '' : from === addDays(today, 1) ? ' tomorrow' : ' ' + dayName(from)) + (ahead ? ' · ready ' : ' · eat ') + clock(serve) + day;
  }

  // ---- Waits (WaitText) ----
  function dated(ms) { return dayName(local(ms).date); }
  function oneWait(m) { return m % DAY === 0 ? (m === DAY ? '1 day' : m / DAY + ' days') : m % 60 === 0 ? (m === 60 ? '1 hour' : m / 60 + ' hours') : duration(m); }
  function waitRange(a, b) {
    if (a === b) return oneWait(a);
    if (a % DAY === 0 && b % DAY === 0) return a / DAY + ' to ' + oneWait(b);
    return a % 60 === 0 && b % 60 === 0 && b <= 4320 ? a / 60 + ' to ' + b / 60 + ' hours' : oneWait(a) + ' to ' + oneWait(b);
  }
  function waitText(timing) {
    var w = waitOf(timing);
    return waitRange(w.shortest, w.longest) + (timing.waitPlace === 'WAIT_PLACE_FRIDGE' ? ' in the fridge' : timing.waitPlace === 'WAIT_PLACE_BENCH' ? ' on the bench' : timing.waitPlace === 'WAIT_PLACE_FREEZER' ? ' in the freezer' : '');
  }
  function partName(part) { return part.name || (!part.waitEndTime ? 'The last part' : part.number === 1 ? 'Start' : 'Next part'); }

  function lateWarning(p, now, ahead) {
    if (p.readyTime) return 'Too late for ' + dated(Date.parse(p.serveTime)) + '. With its waits, the earliest is ' + dated(Date.parse(p.readyTime)) + '.';
    if (p.parts && p.parts.length > 1 && Date.parse(p.startTime) < Date.parse(p.parts[p.parts.length - 1].startTime)) return null;
    return Date.parse(p.startTime) < now - MINUTE ? 'Too late to ' + (ahead ? 'be ready' : 'eat') + ' at ' + clock(Date.parse(p.serveTime)) + ': it needs ' + duration(p.totalMinutes) + '.' : null;
  }

  function firstHeat(profile) {
    var m = /(\d{2,3})\s*°\s*C/.exec(profile.initialNote);
    return (m ? m[1] : profile.ovenC) + ' °C';
  }
  function firstSub(profile, minutes) {
    var note = profile.initialNote.trim(), lead = /^\s*(\d{2,3})\s*°\s*C\s*/.exec(note);
    if (!note) return duration(minutes);
    if (!lead) return duration(minutes) + ' · ' + note;
    var rest = note.slice(lead[0].length).trim();
    return duration(minutes) + (rest ? ' ' + rest : '');
  }

  // The timeline: [{ start (ms), minutes, time, title, sub }]
  function rows(p, profile, ahead) {
    var out = [], guide = p.roast && profile, overDays = !!(p.parts && p.parts.length);
    function row(start, title, sub, minutes) { out.push({ start: start, minutes: minutes, time: clock(start), title: title, sub: sub, day: overDays ? dated(start) : '' }); }
    (p.parts || []).forEach(function (part) {
      var steps = p.steps.filter(function (s) { return s.part === part.number; }), wait = steps.filter(function (s) { return s.waitEndTime; }).pop();
      row(Date.parse(part.startTime), partName(part), (part.dish ? part.dish + ' · ' : '') + (steps.length ? steps[0].text : ''), 0);
      if (wait) row(Date.parse(wait.startTime), wait.text, waitText(wait.timing), 0);
    });
    if (guide) {
      var perKg = text(timingFor(profile, p.roast.doneness).minutesPerKg, 2);
      p.roast.steps.forEach(function (s) {
        var start = Date.parse(s.startTime), two = profile.initialMinutes > 0, oven = profile.ovenC + ' °C';
        switch (s.kind) {
          case 'ROAST_STEP_KIND_BENCH': row(start, 'Out of the fridge', 'Bench ' + s.minutes + ' min, covered', s.minutes); break;
          case 'ROAST_STEP_KIND_PREHEAT': row(start, 'Turn the oven on to ' + (two ? firstHeat(profile) : oven), s.minutes + ' min to heat', s.minutes); break;
          case 'ROAST_STEP_KIND_INITIAL': row(start, 'Into the oven at ' + firstHeat(profile), firstSub(profile, s.minutes), s.minutes); break;
          case 'ROAST_STEP_KIND_ROAST': row(start, (two ? 'Turn down to ' : 'Into the oven at ') + oven, duration(s.minutes) + ' (' + perKg + ' min per kg × ' + kg(p.weightGrams) + ' kg)', s.minutes); break;
          case 'ROAST_STEP_KIND_REST': row(start, 'Out to rest', 'Probe ' + p.roast.targetCoreC + ' °C in the centre', s.minutes); break;
          case 'ROAST_STEP_KIND_SERVE': row(start, 'Carve and serve', profile.restMinutes > 0 ? 'Rest ' + profile.restMinutes + ' min under foil' : '', 0); break;
        }
      });
    } else if (!overDays) {
      row(Date.parse(p.startTime), 'Start', p.steps.length ? p.steps[0].text : '', 0);
    }
    (p.heat || []).forEach(function (h) { row(Date.parse(h.time), heatTitle(h), heatSub(h), 0); });
    p.steps.forEach(function (s) {
      if (s.minutes <= 0 || (guide && s.timing && s.timing.kind === 'STEP_TIMING_KIND_ROAST_GUIDE')) return;
      row(Date.parse(s.startTime), s.text, (s.dish ? s.dish + ' · ' : '') + (s.timingNote || duration(s.minutes)), s.minutes);
    });
    if (!guide) row(Date.parse(p.serveTime), ahead ? 'Ready' : 'Serve', '', 0);
    return out.map(function (r, i) { return [r, i]; }).sort(function (a, b) { return a[0].start - b[0].start || a[1] - b[1]; }).map(function (x) { return x[0]; });
  }

  function donenessHint(profile, doneness) {
    var t = timingFor(profile, doneness) || profile.timings[0];
    return t ? 'Probe ' + t.targetCoreC + ' °C in the centre for ' + DONENESS[t.doneness].toLowerCase() : '';
  }
  // As RoastCalculator.DonenessOr: how roasts are liked (a meal's own, MealEntry.likedDoneness, else whoever is asking), or the guide's next that's more done.
  // DONENESS_UNSPECIFIED: nobody has chosen.
  var RAREST_FIRST = ['DONENESS_RARE', 'DONENESS_MEDIUM_RARE', 'DONENESS_MEDIUM', 'DONENESS_MEDIUM_WELL', 'DONENESS_WELL_DONE'];
  function defaultDoneness(profile, meals) {
    var liked = meals || ways.liked;
    var has = function (d) { return profile.timings.some(function (t) { return t.doneness === d; }); };
    if (RAREST_FIRST.indexOf(liked) >= 0) {
      var offered = RAREST_FIRST.filter(has);
      if (offered.length > 0) return offered.find(function (d) { return RAREST_FIRST.indexOf(d) >= RAREST_FIRST.indexOf(liked); }) || offered[offered.length - 1];
    }
    return ['DONENESS_MEDIUM_RARE', 'DONENESS_MEDIUM'].find(has) || (profile.timings[0] || {}).doneness || 'DONENESS_UNSPECIFIED';
  }

  // As MealRoasts.ParseKg: "2.6", "2,6 kg", "2600 g", "2600" → 2600; null outside 100 g to 15 kg.
  function grams(typed) {
    var t = typed.trim(), kilos = /kg$/i.test(t), inGrams = !kilos && /g$/i.test(t);
    t = t.replace(/k?g$/i, '').trim();
    if (inGrams) t = t.replace(/,(\d{3})$/, '$1');
    t = t.replace(',', '.');
    var g = /^[\d.]+$/.test(t) ? round(Number(t) * (inGrams || (!kilos && Number(t) >= 100) ? 1 : 1000)) : NaN;
    return g >= 100 && g <= 15000 ? g : null;
  }

  // What these people's portions add up to; the recipe's own with nobody.
  function servingsFor(people, recipeServings) {
    var total = people.reduce(function (sum, p) { return digits(sum + p.portion); }, 0);
    return total > 0 ? Math.ceil(total) : Math.max(recipeServings, 1);
  }

  // As Batches.cs: a recipe made only in whole batches, the fewest that serve this many, and the servings that comes to.
  function byBatch(recipe) { return recipe.shownAmounts === 'RECIPE_AMOUNTS_BATCHES'; }
  function batches(servings, recipe) {
    var one = Math.max(recipe.servings, 1);
    return Math.min(Math.max(1, Math.ceil(servings / one)), Math.max(1, Math.floor(100 / one)));
  }
  // As Batches.Asked: the servings in the batches chosen or typed ("½", "1 1/2", "0.75"); 0 for what isn't an amount.
  function batchServings(text, recipe) {
    var one = Math.max(recipe.servings, 1), most = Math.max(1, Math.floor(100 / one));
    var parts = String(text || '').trim().replace(/,/g, '.').replace(/(\d)([^\d\s./])/g, '$1 $2').split(/\s+/), total = 0;
    for (var i = 0; i < parts.length; i++) {
      var ratio = /^(\d+(?:\.\d+)?)\/(\d+(?:\.\d+)?)$/.exec(parts[i]), vulgar = FRACTIONS.filter(function (f) { return f[1] === parts[i]; })[0];
      var n = vulgar ? vulgar[0] : ratio ? Number(ratio[1]) / Number(ratio[2]) : /^(\d+\.?\d*|\.\d+)$/.test(parts[i]) ? Number(parts[i]) : NaN;
      if (!isFinite(n)) return 0;
      total += n;
    }
    return total > 0 ? Math.min(Math.max(Math.round(digits(Math.min(total, most) * one)), 1), most * one) : 0;
  }
  function wholeBatches(recipe, servings) { return byBatch(recipe) && servings > 0 ? batches(servings, recipe) * Math.max(recipe.servings, 1) : servings; }

  function clause(step) {
    var t = (step || '').trim(), cut = t.length;
    [',', ' and ', '.'].forEach(function (mark) { 
      var i = t.indexOf(mark);
      while (mark === '.' && i >= 0 && /[0-9]/.test(t.charAt(i + 1))) i = t.indexOf(mark, i + 1); // the dot in "1.1 kg" ends nothing
      if (i > 0 && i < cut) cut = i;
    });
    t = t.slice(0, cut).trim();
    if (t.length <= 32) return t;
    var head = t.slice(0, 31), space = head.lastIndexOf(' ');
    return (space > 0 ? head.slice(0, space) : head).trimEnd() + '…';
  }

  function countdown(seconds) {
    var s = Math.max(0, seconds), two = function (n) { return String(n).padStart(2, '0'); };
    return s >= 3600 ? Math.floor(s / 3600) + ':' + two(Math.floor(s / 60) % 60) + ':' + two(s % 60) : Math.floor(s / 60) + ':' + two(s % 60);
  }

  window.miseCalc = {
    plan: plan, cookedAhead: cookedAhead, pizza: pizzaCook, mealOf: mealOf, cookedFor: cookedFor, early: early, many: many, onText: onText, isMealLine: isMealLine, doughScale: doughScale, toppingScale: toppingScale, sizeText: sizeText, sizeBoth: sizeBoth, madeText: madeText, together: together, carryOn: carryOn, splits: splits, waitText: waitText, partName: partName, dated: dated, clashText: clashText, usesLine: usesLine, scaleOf: scaleOf, roast: roast, needsWeight: needsWeight, stepIngredients: stepIngredients, quantity: quantity, amount: amount, second: second, amountOf: amountOf, stepText: stepText, scaledFrom: scaledFrom,
    duration: duration, clock: clock, local: local, addDays: addDays, dayName: dayName, at: at, scaleText: scaleText, summary: summary,
    lateWarning: lateWarning, rows: rows, donenessHint: donenessHint, defaultDoneness: defaultDoneness, donenessName: function (d) { return DONENESS[d] || ''; },
    grams: grams, kg: kg, servingsFor: servingsFor, byBatch: byBatch, batches: batches, batchServings: batchServings, wholeBatches: wholeBatches, quantity: quantity, clause: clause, countdown: countdown, setZone: function (z) { zone = z; },
    ways: ways, use: function (w) { Object.assign(ways, w); },
  };
})();
