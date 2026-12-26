#!/usr/bin/env node
// Makes the tab's and the home screen's icons, and the manifest's colours, from the one drawing of the logo (BrandMark.razor) and
// its colours (--c-mark-* in tokens.css). Run it after changing either: node scripts/brand-icons.mjs. It needs nothing but Node.
import { readFileSync, writeFileSync } from 'node:fs';
import { deflateSync, crc32 } from 'node:zlib';

const server = new URL('../src/Prospera.Server/', import.meta.url);
const read = path => readFileSync(new URL(path, server), 'utf8');
const mark = read('Web/Components/Shared/BrandMark.razor'), tokens = read('wwwroot/css/tokens.css');

const [x0, y0, side] = mark.match(/viewBox="([^"]+)"/)[1].split(' ').map(Number);
const leaves = [1, 2].map(n => mark.match(new RegExp(`class="leaf-${n}" d="([^"]+)"`))[1]);
// The icons stand on a dark ground of their own in both themes, so they take the dark values.
const colour = name => tokens.match(new RegExp(`--c-mark-${name}:\\s*light-dark\\(#\\w{6}, (#\\w{6})\\)`))[1];
const [ground, ...fills] = ['ground', '1', '2'].map(colour);
const rgb = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));

// A path of M, C and Z in absolute numbers, which is all the drawing uses, as the corners of a polygon.
function outline(d) {
  if (/[^MCZ\d\s.,-]/.test(d)) throw new Error(`Only M, C and Z can be drawn: ${d}`);
  const n = d.match(/-?[\d.]+/g).map(Number), points = [[n[0], n[1]]];
  for (let i = 2; i < n.length; i += 6) {
    const [a, b, c, e] = [points.at(-1), [n[i], n[i + 1]], [n[i + 2], n[i + 3]], [n[i + 4], n[i + 5]]];
    for (let s = 1; s <= 40; s++) {
      const t = s / 40, u = 1 - t;
      points.push([0, 1].map(k => u ** 3 * a[k] + 3 * u * u * t * b[k] + 3 * u * t * t * c[k] + t ** 3 * e[k]));
    }
  }
  return points;
}
function isIn(points, x, y) {
  let inside = false;
  for (let i = 0, j = points.length - 1; i < points.length; j = i++) {
    const [[xi, yi], [xj, yj]] = [points[i], points[j]];
    if ((yi > y) !== (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
  }
  return inside;
}

// size in pixels; how much of the side the drawing takes; the ground's corner radius as a part of the side.
function png(size, takes, radius) {
  const shapes = leaves.map(outline), paints = fills.map(rgb), under = rgb(ground), fine = size > 256 ? 3 : 6, rows = [];
  for (let py = 0; py < size; py++) {
    const row = Buffer.alloc(1 + size * 4);
    for (let px = 0; px < size; px++) {
      const sum = [0, 0, 0];
      let covered = 0;
      for (let s = 0; s < fine * fine; s++) {
        const x = (px + (s % fine + 0.5) / fine) / size, y = (py + (Math.floor(s / fine) + 0.5) / fine) / size;
        const dx = Math.max(radius - x, x - 1 + radius, 0), dy = Math.max(radius - y, y - 1 + radius, 0);
        if (dx * dx + dy * dy > radius * radius) continue;
        const [mx, my] = [x0 + side * ((x - 0.5) / takes + 0.5), y0 + side * ((y - 0.5) / takes + 0.5)];
        const leaf = shapes.findLastIndex(points => isIn(points, mx, my));
        (leaf < 0 ? under : paints[leaf]).forEach((v, k) => { sum[k] += v; });
        covered++;
      }
      if (covered) row.set([...sum.map(v => Math.round(v / covered)), Math.round(255 * covered / fine ** 2)], 1 + px * 4);
    }
    rows.push(row);
  }
  const chunk = (type, data) => {
    const body = Buffer.concat([Buffer.from(type), data]), length = Buffer.alloc(4), check = Buffer.alloc(4);
    length.writeUInt32BE(data.length);
    check.writeUInt32BE(crc32(body));
    return Buffer.concat([length, body, check]);
  };
  const head = Buffer.alloc(13);
  head.writeUInt32BE(size, 0);
  head.writeUInt32BE(size, 4);
  head.set([8, 6], 8); // 8 bits each of red, green, blue and alpha
  return Buffer.concat([Buffer.from('89504e470d0a1a0a', 'hex'), chunk('IHDR', head), chunk('IDAT', deflateSync(Buffer.concat(rows), { level: 9 })), chunk('IEND', Buffer.alloc(0))]);
}

const write = (path, content) => { writeFileSync(new URL(`wwwroot/${path}`, server), content); console.log(path); };
// iOS and Android cut the corners themselves, so those two fill the square; a maskable icon may lose everything outside a circle of 80%.
write('icons/apple-touch-icon.png', png(180, 0.72, 0));
write('icons/maskable-512.png', png(512, 0.6, 0));
write('icons/icon-192.png', png(192, 0.72, 0.2));
write('icons/icon-512.png', png(512, 0.72, 0.2));
write('icons/favicon-32.png', png(32, 0.84, 0.2));
const wide = side / 0.84, edge = (wide - side) / 2;
write('favicon.svg', `<svg xmlns="http://www.w3.org/2000/svg" viewBox="${[x0 - edge, y0 - edge, wide, wide].map(v => +v.toFixed(2)).join(' ')}"><rect x="${+(x0 - edge).toFixed(2)}" y="${+(y0 - edge).toFixed(2)}" width="100%" height="100%" rx="${+(wide / 5).toFixed(2)}" fill="${ground}"/>${leaves.map((d, i) => `<path fill="${fills[i]}" d="${d}"/>`).join('')}</svg>\n`);
write('manifest.webmanifest', read('wwwroot/manifest.webmanifest').replace(/("(?:background|theme)_color": )"[^"]*"/g, `$1"${ground}"`));
