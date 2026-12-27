// Alpha keeps its plan for when there's no connection.
self.part({
  files: ['/alpha/_assets/alpha.css'],
  keyOf: (url) => (url.pathname === '/alpha/plan' ? url.pathname : null),
  always: () => ['/alpha/plan'],
});
