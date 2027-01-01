// What of Mise is kept for when there's no connection (the shell's sw.js; ADR-0006, ADR-0007): this week's plan and
// shopping list, and everything (the weeks after it too, as many as the home keeps) /mise/offline/data lists. Cooking needs sums, not pages: the Cook tab, the start sheet and cook
// mode get offline-cook.html, which works them out on the phone (js/cook-calc.js, js/offline-cook.js).
'use strict';
(() => {
  const js = (name) => `/mise/_assets/js/${name}.js`;
  const ID = '[0-9a-fA-F-]{36}', DAY = '\\d{4}-\\d\\d-\\d\\d';
  const COOKING = new RegExp(`^/mise/(cook(/offline|/sessions/${ID}(/.*)?)?|recipes/${ID}/prep|plan/${DAY}/add)$`);
  const SAVED = new RegExp(`^/mise/(recipes(/${ID})?|freezer|pantry|takeaway|people|roasts|more)$`);

  // Any date in a week addresses it, and /mise/plan and /mise/shopping are this week's. Weeks start on the home's day, which the data says: Saturday until it has.
  let first = 6;
  const weekOf = (date) => {
    const start = new Date(date.getFullYear(), date.getMonth(), date.getDate() - ((date.getDay() - first + 7) % 7));
    const two = (n) => String(n).padStart(2, '0');
    return `${start.getFullYear()}-${two(start.getMonth() + 1)}-${two(start.getDate())}`;
  };

  const on = (day) => { const [year, month, date] = day.split('-').map(Number); return new Date(year, month - 1, date); };

  self.part({
    files: ['/mise/_assets/offline-cook.html', '/mise/_assets/css/mise.css',
      ...['waits', 'cook-calc', 'offline-cook', 'cook-sound', 'kitchen-timers', 'roast-timer', 'panel', 'search-select', 'photos', 'board', 'find-product'].map(js)],
    data: '/mise/offline/data',
    told: (data) => { first = data.ways?.weekStarts ?? 6; },
    asData: (url) => /^\/mise\/offline\/recipes\//.test(url.pathname),
    standIn: (url) => (COOKING.test(url.pathname) ? '/mise/_assets/offline-cook.html' : null),
    keyOf: (url) => {
      if (SAVED.test(url.pathname)) return url.pathname;
      const day = new RegExp(`^/mise/plan/${DAY}/day/(${DAY})$`).exec(url.pathname);
      if (day) return `/mise/plan/${weekOf(on(day[1]))}/day/${day[1]}`;
      // Shop today is kept once, whichever days it was last opened for.
      if (new RegExp(`^/mise/shopping/(today|${DAY}_${DAY})$`).test(url.pathname)) return '/mise/shopping/today';
      const match = new RegExp(`^/mise(?:/(plan|shopping)(?:/(${DAY}))?)?/?$`).exec(url.pathname);
      return match && `/mise/${match[1] ?? 'plan'}/` + weekOf(match[2] ? on(match[2]) : new Date());
    },
    always: (now) => ['/mise/shopping/today', `/mise/shopping/${weekOf(now)}`, `/mise/plan/${weekOf(now)}`],
  });
})();
