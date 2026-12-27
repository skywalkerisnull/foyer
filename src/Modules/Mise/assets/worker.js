// What of Mise is kept for when there's no connection (the shell's sw.js; ADR-0006, ADR-0007): this and next week's plan and
// shopping list, and everything /mise/offline/data lists. Cooking needs sums, not pages: the Cook tab, the start sheet and cook
// mode get offline-cook.html, which works them out on the phone (js/cook-calc.js, js/offline-cook.js).
'use strict';
(() => {
  const js = (name) => `/mise/_assets/js/${name}.js`;
  const ID = '[0-9a-fA-F-]{36}', DAY = '\\d{4}-\\d\\d-\\d\\d';
  const COOKING = new RegExp(`^/mise/(cook(/offline|/sessions/${ID}(/.*)?)?|recipes/${ID}/prep|plan/${DAY}/add)$`);
  const SAVED = new RegExp(`^/mise/(plan/${DAY}/day/${DAY}|recipes(/${ID})?|freezer|pantry|takeaway|people|roasts|more)$`);

  // Weeks run Saturday to Friday; any date in one addresses it, and /mise/plan and /mise/shopping are this week's.
  const weekOf = (date) => {
    const start = new Date(date.getFullYear(), date.getMonth(), date.getDate() - ((date.getDay() + 1) % 7));
    const two = (n) => String(n).padStart(2, '0');
    return `${start.getFullYear()}-${two(start.getMonth() + 1)}-${two(start.getDate())}`;
  };

  self.part({
    files: ['/mise/_assets/offline-cook.html', '/mise/_assets/css/mise.css',
      ...['waits', 'cook-calc', 'offline-cook', 'cook-sound', 'kitchen-timers', 'roast-timer', 'panel', 'search-select', 'board', 'notifications', 'find-product'].map(js)],
    data: '/mise/offline/data',
    asData: (url) => /^\/mise\/offline\/recipes\//.test(url.pathname),
    standIn: (url) => (COOKING.test(url.pathname) ? '/mise/_assets/offline-cook.html' : null),
    keyOf: (url) => {
      if (SAVED.test(url.pathname)) return url.pathname;
      const match = /^\/mise(?:\/(plan|shopping)(?:\/(\d{4})-(\d\d)-(\d\d))?)?\/?$/.exec(url.pathname);
      return match && `/mise/${match[1] ?? 'plan'}/` + weekOf(match[2] ? new Date(+match[2], match[3] - 1, +match[4]) : new Date());
    },
    always: (now) => [now, new Date(now.getFullYear(), now.getMonth(), now.getDate() + 7)].flatMap((day) => [`/mise/shopping/${weekOf(day)}`, `/mise/plan/${weekOf(day)}`]),
  });
})();
