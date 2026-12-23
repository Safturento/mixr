// Draws src/Mixr.App/mixr.svg at every icon size and packs the pictures into mixr.ico.
// Usage: node scripts/make-icon.mjs (after npm install in tests/ui)
import { readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';

const { chromium } = createRequire(new URL('../tests/ui/package.json', import.meta.url))('playwright-core');
const folder = new URL('../src/Mixr.App/', import.meta.url);
const svg = readFileSync(new URL('mixr.svg', folder), 'utf8');
const browser = await chromium.launch({ executablePath: process.env.CHROME ?? '/usr/bin/google-chrome', args: ['--no-sandbox'] });
const page = await browser.newPage();
const images = [];
for (const size of [16, 20, 24, 32, 48, 256]) {
  await page.setViewportSize({ width: size, height: size });
  await page.setContent(`<style>body{margin:0}svg{display:block;width:${size}px;height:${size}px}</style>${svg}`);
  images.push({ size, png: await page.screenshot({ omitBackground: true }) });
}
await browser.close();

const header = Buffer.alloc(6 + 16 * images.length);
header.writeUInt16LE(1, 2);
header.writeUInt16LE(images.length, 4);
let offset = header.length;
images.forEach(({ size, png }, i) => {
  const at = 6 + 16 * i;
  header.writeUInt8(size % 256, at);
  header.writeUInt8(size % 256, at + 1);
  header.writeUInt16LE(1, at + 4);
  header.writeUInt16LE(32, at + 6);
  header.writeUInt32LE(png.length, at + 8);
  header.writeUInt32LE(offset, at + 12);
  offset += png.length;
});
writeFileSync(new URL('mixr.ico', folder), Buffer.concat([header, ...images.map(i => i.png)]));
