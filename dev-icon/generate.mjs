// SPDX-License-Identifier: GPL-3.0-only
// Rebuild with node dev-icon/generate.mjs (Node 22+). No browser or npm dependencies.
import { readFileSync, writeFileSync } from 'node:fs';
import { crc32, deflateSync } from 'node:zlib';

const app = new URL('../src/Phonograph.App/', import.meta.url);
const css = readFileSync(new URL('wwwroot/app.css', app), 'utf8');
const icons = readFileSync(new URL('wwwroot/icons.js', app), 'utf8');
const tile = css.match(/\.brand span\s*\{([^}]+)\}/)[1];
const svg = css.match(/\.brand svg\s*\{([^}]+)\}/)[1];
const width = rule => Number(rule.match(/\bwidth:\s*([\d.]+)px/)[1]);
const size = width(tile);
const radius = Number(tile.match(/border-radius:\s*([\d.]+)px/)[1]);
const [, angle, start, end] = tile.match(/linear-gradient\((\d+)deg,\s*#(\w+),\s*#(\w+)\)/);
const a = Buffer.from(start, 'hex'), b = Buffer.from(end, 'hex');
const dx = Math.sin(angle * Math.PI / 180), dy = -Math.cos(angle * Math.PI / 180);
const scale = width(svg) / Number(icons.match(/viewBox="0 0 (\d+) /)[1]);
const inset = (size - width(svg)) / 2;
const pen = Number(svg.match(/stroke-width:\s*([\d.]+)/)[1]) * scale / 2;

// Read the five vertical strokes, preserving relative moves in the sidebar SVG.
const path = icons.match(/wave:\s*'([^']+)'/)[1];
const bars = [];
let x = 0, y = 0;
for (const [, move, u, v, height] of path.matchAll(/([Mm])([\d.]+)[ ,]*(-?[\d.]+)v([\d.]+)/g)) {
  x = (move === 'm' ? x : 0) + Number(u);
  y = (move === 'm' ? y : 0) + Number(v);
  bars.push([inset + x * scale, inset + y * scale, inset + (y + Number(height)) * scale]);
  y += Number(height);
}
if (bars.length !== 5) throw Error('Expected five vertical wave strokes');

function chunk(name, bytes) {
  const part = Buffer.alloc(12 + bytes.length);
  part.writeUInt32BE(bytes.length);
  part.write(name, 4);
  bytes.copy(part, 8);
  part.writeUInt32BE(crc32(part.subarray(4, -4)), part.length - 4);
  return part;
}

// Render each size independently with supersampling and unassociated RGBA.
function render(n) {
  const data = Buffer.alloc(n * (1 + n * 4));
  const samples = 8;
  const step = size / (n * samples);
  for (let row = 0; row < n; row++) {
    for (let col = 0; col < n; col++) {
      let alpha = 0, white = 0, gradient = 0;
      for (let i = 0; i < samples; i++) {
        const py = (row * samples + i + 0.5) * step;
        const cy = Math.max(radius - py, py - size + radius, 0);
        for (let j = 0; j < samples; j++) {
          const px = (col * samples + j + 0.5) * step;
          const cx = Math.max(radius - px, px - size + radius, 0);
          if (cx * cx + cy * cy > radius * radius) continue;
          alpha++;
          if (bars.some(([x, top, bottom]) =>
            (px - x) ** 2 + Math.max(top - py, py - bottom, 0) ** 2 <= pen ** 2)) white++;
          else gradient += (px * dx + py * dy) / (size * (dx + dy));
        }
      }
      if (!alpha) continue;
      const offset = row * (1 + n * 4) + 1 + col * 4;
      for (let k = 0; k < 3; k++)
        data[offset + k] = Math.round((white * 255 + (alpha - white) * a[k] + gradient * (b[k] - a[k])) / alpha);
      data[offset + 3] = Math.round(alpha * 255 / samples ** 2);
    }
  }
  const header = Buffer.alloc(13);
  header.writeUInt32BE(n);
  header.writeUInt32BE(n, 4);
  header[8] = 8;
  header[9] = 6;
  return Buffer.concat([
    Buffer.from('89504e470d0a1a0a', 'hex'), chunk('IHDR', header),
    chunk('IDAT', deflateSync(data, { level: 9 })), chunk('IEND', Buffer.alloc(0))
  ]);
}

const sizes = [16, 20, 24, 28, 32, 40, 48, 64, 96, 128, 256];
const directory = Buffer.alloc(6 + 16 * sizes.length);
directory.writeUInt16LE(1, 2);
directory.writeUInt16LE(sizes.length, 4);
let offset = directory.length;
const frames = sizes.map((n, i) => {
  const png = render(n);
  const at = 6 + 16 * i;
  directory[at] = directory[at + 1] = n === 256 ? 0 : n;
  directory.writeUInt16LE(1, at + 4);
  directory.writeUInt16LE(32, at + 6);
  directory.writeUInt32LE(png.length, at + 8);
  directory.writeUInt32LE(offset, at + 12);
  offset += png.length;
  return png;
});
writeFileSync(new URL('Phonograph.ico', app), Buffer.concat([directory, ...frames]));
