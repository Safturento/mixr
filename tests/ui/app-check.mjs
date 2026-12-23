// Drives the installed Windows app through WebView2's debugging port, with its own empty config folder.
// It adds a route for an app that is not running, so no sound on the PC changes.
// Usage: node app-check.mjs /mnt/c/path/to/mixr.exe 'C:\\path\\to\\data' [screenshot.png]
import { spawn } from 'node:child_process';
import { chromium } from 'playwright-core';

const [exe, data, shot] = process.argv.slice(2);
const port = 9333;
const env = { ...process.env, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}`, WSLENV: `${process.env.WSLENV ?? ''}:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` };
let failures = 0;
const check = (what, passed, saw = '') => { if (!passed) failures++; console.log(`${passed ? 'PASS' : 'FAIL'}  ${what}${passed ? '' : `  [${saw}]`}`); };
const run = (...args) => spawn(exe, ['--data', data, ...args], { env, stdio: 'ignore' });
const sleep = ms => new Promise(r => setTimeout(r, ms));

async function attach() {
  for (let i = 0; ; i++) {
    try {
      const browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
      const page = browser.contexts()[0].pages()[0];
      await page.waitForSelector('#board .lanes', { timeout: 5000 });
      return { browser, page };
    } catch (e) { if (i > 30) throw e; await sleep(300); }
  }
}

const app = run();
let { browser, page } = await attach();
check('the window draws the real devices', await page.locator('.col.out .end').count() > 0);
check('it is served from the app folder only', page.url() === 'https://mixr.example/index.html', page.url());
if (shot) await page.screenshot({ path: shot });
await page.keyboard.press('Alt+n');
await sleep(700);
check('a new route comes back from the engine', await page.locator('.lane .sw').count() === 1);
await page.locator('.lane .sw').click();
await sleep(700);
check('the switch reaches the engine', await page.locator('.lane .sw').getAttribute('aria-checked') === 'true');
await page.keyboard.press('Control+z');
await sleep(700);
check('undo reaches the engine', await page.locator('.lane .sw').getAttribute('aria-checked') === 'false');
await browser.close();

const second = run();
check('a second start hands over to the first and exits', await Promise.race([new Promise(r => second.on('exit', () => r(true))), sleep(8000)]) === true);
check('the first keeps running', app.exitCode === null);
console.log(failures ? `${failures} app checks failed.` : 'All app checks passed.');
process.exit(failures ? 1 : 0);
