// Draws src/Mixr.App/mixr.ico and the setup wizard images in installer/ from mixr.svg.
// Usage: node scripts/make-icon.mjs (after npm install in tests/ui)
import { readFileSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';

const { chromium } = createRequire(new URL('../tests/ui/package.json', import.meta.url))('playwright-core');
const folder = new URL('../src/Mixr.App/', import.meta.url);
const installer = new URL('../installer/', import.meta.url);
const svg = readFileSync(new URL('mixr.svg', folder), 'utf8');
const browser = await chromium.launch({ executablePath: process.env.CHROME ?? '/usr/bin/google-chrome', args: ['--no-sandbox'] });
const page = await browser.newPage();
const images = [];
for (const size of [16, 20, 24, 32, 48, 256]) {
  await page.setViewportSize({ width: size, height: size });
  await page.setContent(`<style>body{margin:0}svg{display:block;width:${size}px;height:${size}px}</style>${svg}`);
  images.push({ size, png: await page.screenshot({ omitBackground: true }) });
}

// Wizard images. Inno scales them down, so they are drawn above the largest size it asks for (430x824 and 124x124).
const themes = {
  light: { page: '#f3f6f5', text: '#16201d', quiet: '#52615c' },
  dark: { page: '#0d1311', text: '#f3f6f5', quiet: '#9fb0aa' },
};
for (const [name, { page: back, text, quiet }] of Object.entries(themes)) {
  await page.setViewportSize({ width: 430, height: 824 });
  await page.setContent(`<style>
    body{margin:0;width:430px;height:824px;background:${back};font-family:'Segoe UI',system-ui,sans-serif;text-align:center}
    svg{display:block;width:210px;height:210px;margin:230px auto 0;border-radius:48px;box-shadow:0 0 0 2px ${name === 'dark' ? '#2a3a35' : 'transparent'}}
    h1{margin:36px 0 0;font-size:64px;font-weight:600;color:${text}}
    p{margin:14px 40px 0;font-size:21px;line-height:1.35;text-wrap:balance;color:${quiet}}
  </style>${svg}<h1>mixr</h1><p>Sound from your apps and microphones, on the outputs you choose.</p>`);
  writeFileSync(new URL(`wizard-${name}.png`, installer), await page.screenshot());
}

await page.setViewportSize({ width: 124, height: 124 });
await page.setContent(`<style>body{margin:0}svg{display:block;width:100px;height:100px;margin:12px}</style>${svg}`);
writeFileSync(new URL('wizard-small.png', installer), await page.screenshot({ omitBackground: true }));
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
