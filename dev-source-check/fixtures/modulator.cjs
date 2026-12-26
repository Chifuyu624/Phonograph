// SPDX-License-Identifier: GPL-3.0-only
// Test-only second-order error feedback. Input: little-endian float32 mono.
// Output: 1-bit samples in chronological order, LSB first. No device I/O.
const fs = require('node:fs');
const buf = Buffer.alloc(1 << 18);
const packed = Buffer.alloc(buf.length / 32);
let residual = 0, previous = 0, older = 0;
for (;;) {
  const n = fs.readSync(0, buf, residual, buf.length - residual, null);
  if (!n) break;
  const count = (n + residual) >> 5;
  for (let i = 0; i < count; i++) {
    let byte = 0;
    for (let j = 0; j < 8; j++) {
      const x = buf.readFloatLE(i * 32 + j * 4);
      const z = x - 2 * previous + older;
      const y = z >= 0 ? 1 : -1;
      older = previous;
      previous = y - z;
      if (y > 0) byte |= 1 << j;
      if (!(Math.abs(previous) < 8)) throw Error("Unstable modulator");
    }
    packed[i] = byte;
  }
  for (let i = 0; i < count; )
    i += fs.writeSync(1, packed, i, count - i);
  residual = n + residual - count * 32;
  buf.copy(buf, 0, count * 32, residual + count * 32);
}
if (residual) throw Error("Expected multiple of eight samples");
