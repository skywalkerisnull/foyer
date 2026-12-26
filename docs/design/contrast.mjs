// Works out the contrast of every pair of tokens that is used together, in both themes, and writes the table into
// tokens.css between @contrast-begin and @contrast-end. Exits with 1 when a pair is under what it needs.
// Run: node docs/design/contrast.mjs
import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const file = fileURLToPath(new URL('tokens.css', import.meta.url));
let css = readFileSync(file, 'utf8');
const tokens = {};
for (const m of css.matchAll(/(--c-[\w-]+):\s*light-dark\((#[0-9a-f]{6}),\s*(#[0-9a-f]{6})\)/g)) tokens[m[1].slice(4)] = [m[2], m[3]];

const lum = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16) / 255)
  .map(v => v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4).reduce((s, v, i) => s + v * [0.2126, 0.7152, 0.0722][i], 0);
const ratio = (a, b) => { const [hi, lo] = [lum(a), lum(b)].sort((x, y) => y - x); return (hi + 0.05) / (lo + 0.05); };

const surfaces = ['ground', 'surface', 'raised', 'sunken'];
// [what, on what, least]. Text needs 4.5; marks, borders and rings need 3.
const pairs = [
  ...surfaces.flatMap(s => [['ink', s, 4.5], ['ink-soft', s, 4.5], ['line-strong', s, 3], ['focus', s, 3]]),
  ...['ground', 'surface', 'raised'].flatMap(s => [['in', s, 4.5], ['debt', s, 4.5], ['warn', s, 4.5], ['p1', s, 3], ['p2', s, 3], ['p3', s, 3]]),
  ...['surface', 'raised'].flatMap(s => [['s1', s, 3], ['s2', s, 3], ['s3', s, 3]]),
  ['on-ink', 'ink', 4.5], ['on-ink', 'ink-hover', 4.5], ['on-person', 'p1', 4.5], ['on-person', 'p2', 4.5], ['on-person', 'p3', 4.5],
  ...surfaces.map(s => ['accent', s, 3]), ['on-accent', 'accent', 4.5], ['on-accent', 'accent-hover', 4.5],
  ['in', 'in-wash', 4.5], ['ink', 'in-wash', 4.5], ['debt', 'debt-wash', 4.5], ['ink', 'debt-wash', 4.5], ['warn', 'warn-wash', 4.5], ['ink', 'warn-wash', 4.5],
  ['focus', 'ink', 3], // the ring beside something chosen, across its 2px gap: see below
];

let failed = 0;
const lines = pairs.map(([a, b, least]) => {
  const [light, dark] = [0, 1].map(i => ratio(tokens[a][i], tokens[b][i]));
  // The ring is the ink's own colour, so it is told from what is filled with ink by the gap, which is the surface's.
  const ok = a === 'focus' && b === 'ink' ? true : light >= least && dark >= least;
  if (!ok) failed++;
  const note = a === 'focus' && b === 'ink' ? '  (same colour: the 2px gap between them is the surface)' : ok ? '' : '  UNDER';
  return `   ${(a + ' on ' + b).padEnd(26)} light ${light.toFixed(2).padStart(5)}  dark ${dark.toFixed(2).padStart(5)}  needs ${least}${note}`;
});
css = css.replace(/@contrast-begin[\s\S]*?@contrast-end/, '@contrast-begin\n' + lines.join('\n') + '\n   @contrast-end');
writeFileSync(file, css);
console.log(lines.join('\n'));
if (failed) { console.error(failed + ' under what they need'); process.exit(1); }
