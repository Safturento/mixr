// Usage: npm test            (set CHROME to use another browser binary)
//        npm test -- shots/  also saves a screenshot of every scene
import { spawn } from 'node:child_process';
import { mkdirSync } from 'node:fs';
import { homedir } from 'node:os';
import { chromium } from 'playwright-core';

const shots = process.argv[2];
const root = new URL('../../', import.meta.url).pathname;
const dotnet = process.env.DOTNET ?? `${homedir()}/.dotnet/dotnet`;
const sim = spawn(dotnet, ['run', '--project', `${root}tools/Mixr.Sim`, '--no-launch-profile'], { stdio: 'inherit', detached: true });
const browser = await chromium.launch({ executablePath: process.env.CHROME ?? '/usr/bin/google-chrome', args: ['--no-sandbox'] });
const url = 'http://localhost:5180/';
let failures = 0;

function check(what, passed, saw = '') {
  if (!passed) failures++;
  console.log(`${passed ? 'PASS' : 'FAIL'}  ${what}${passed ? '' : `  [${saw}]`}`);
}

async function open(scene, { width = 1100, height = 760, colorScheme = 'light' } = {}) {
  const page = await browser.newPage({ viewport: { width, height }, colorScheme, deviceScaleFactor: shots ? 2 : 1 });
  page.on('pageerror', e => check(`no script error in ${scene}`, false, e.message));
  await page.addInitScript(() => {
    const Native = WebSocket;
    window.WebSocket = class extends Native {
      constructor(...a) {
        super(...a);
        window.simSocket = this;
        window.sentMessages = [];
        const send = this.send.bind(this);
        this.send = m => { window.sentMessages.push(JSON.parse(m)); send(m); };
        this.addEventListener('message', e => { const m = JSON.parse(e.data); if (m.type === 'state') window.lastState = m; });
      }
    };
  });
  await page.goto(`${url}?scene=${scene}`);
  await page.waitForSelector('#board .lane');
  page.lane = name => page.locator('.lane', { hasText: name }).locator('.st').innerText();
  page.sim = async message => { await page.evaluate(m => window.simSocket.send(JSON.stringify(m)), message); await page.waitForTimeout(150); };
  page.shot = async name => { if (shots) { mkdirSync(shots, { recursive: true }); await page.waitForTimeout(200); await page.screenshot({ path: `${shots}/${name}.png` }); } };
  return page;
}

const expectText = async (what, actual, wanted) => check(what, actual.includes(wanted), actual);

try {
  for (let i = 0; ; i++) {
    try { await fetch(url); break; } catch (e) { if (i > 100) throw e; await new Promise(r => setTimeout(r, 200)); }
  }

  let page = await open('example');
  await expectText('the example route plays', await page.lane('Music downstairs'), 'Playing while Edifier downstairs is connected');
  await expectText('a route waits for its device', await page.lane('Calls on headphones'), 'Waiting for WH-1000XM4 to connect');
  await expectText('the wire shows level and delay', await page.locator('#wires').innerText().catch(() => page.locator('#wires').textContent()), '80%  150 ms');
  const wires = await page.evaluate(() => Object.fromEntries([...document.querySelectorAll('#wires g[data-src="app:discord.exe"]')].map(g => [g.dataset.via, [g.querySelector('path').style.stroke, g.querySelector('path').getAttribute('class')].join(' ')])));
  check('a waiting route has dashed wires in its own color', wires.calls === 'var(--c1) soft' && wires.windows === 'var(--quiet-wire) idle', JSON.stringify(wires));
  await page.shot('example');
  await page.sim({ sim: 'connect', id: 'edifier', on: false });
  await expectText('the route stops when its device leaves', await page.lane('Music downstairs'), 'Waiting for Edifier downstairs to connect');
  await expectText('the change is announced', await page.locator('#event').innerText(), 'Edifier downstairs disconnected. Stopped Music downstairs.');
  await page.sim({ sim: 'connect', id: 'edifier', on: true });
  await expectText('and starts again when it returns', await page.lane('Music downstairs'), 'Playing');

  await page.locator('[data-lane="downstairs"] .sw').click();
  await page.waitForTimeout(150);
  await expectText('the switch turns the route off', await page.lane('Music downstairs'), 'Off');
  await page.keyboard.press('Control+z');
  await page.waitForTimeout(150);
  await expectText('undo turns it back on', await page.lane('Music downstairs'), 'Playing');

  check('a direct output is not late', await page.locator('[data-k="slow"]').count() === 0);
  const edifier = page.getByLabel('Level on Edifier downstairs, percent');
  await edifier.fill('90');
  await edifier.press('Tab');
  await page.waitForTimeout(150);
  await expectText('an output that needs a copy says how late it is', await page.locator('#drawer').innerText(), 'Copying the sound takes 80 ms');
  await expectText('and every output shows its real delay', await page.locator('#drawer').innerText(), 'Heard after 230 ms');
  await page.shot('late');
  await edifier.fill('100');
  await edifier.press('Tab');
  await page.waitForTimeout(150);
  const delay = page.getByLabel('Delay on Office speakers, milliseconds');
  await delay.fill('175');
  await page.waitForTimeout(150);
  check('typing a delay changes the wire', (await page.locator('#wires').textContent()).includes('175 ms'));
  await delay.press('ArrowUp');
  await page.waitForTimeout(150);
  check('arrow keys step the delay by 5', (await delay.inputValue()) === '180', await delay.inputValue());
  await page.evaluate(() => {
    const older = JSON.stringify(window.lastState);
    const box = document.querySelector('[aria-label="Delay on Office speakers, milliseconds"]');
    box.value = '90';
    box.dispatchEvent(new Event('input', { bubbles: true }));
    window.simSocket.dispatchEvent(new MessageEvent('message', { data: older }));
    const level = document.querySelector('[aria-label="Level on Office speakers, percent"]');
    level.value = '70';
    level.dispatchEvent(new Event('input', { bubbles: true }));
  });
  await page.waitForTimeout(200);
  check('a late answer does not undo a newer edit', (await page.locator('#wires').textContent()).includes('70%  90 ms'), await page.locator('#wires').textContent());

  await page.sim({ sim: 'connect', id: 'cable', on: true });
  await page.locator('.out .end', { hasText: 'VB-Audio Virtual Cable' }).click();
  await page.sim({ sim: 'remove', id: 'cable' });
  await expectText('a selected output that vanishes is not an error', await page.locator('#drawer').innerText(), 'no longer here');
  await page.locator('.lane .pick', { hasText: 'Mic to virtual' }).click();
  await page.getByRole('button', { name: 'Delete route' }).click();
  await page.waitForTimeout(200);
  check('deleting a route keeps the focus on the map', await page.evaluate(() => document.activeElement?.matches('.lane .pick')));
  await page.close();

  page = await open('empty');
  await expectText('first run explains itself', await page.locator('#drawer').innerText(), 'No routes yet');
  await page.shot('empty');
  await page.keyboard.press('Alt+n');
  await page.waitForFunction(() => document.activeElement?.dataset.what === 'source');
  await page.keyboard.press('Enter');
  await page.keyboard.type('spot');
  await page.shot('picker');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(150);
  await page.getByRole('button', { name: 'Add output' }).press('Enter');
  await page.keyboard.type('windows default');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(150);
  await page.getByRole('button', { name: 'Add output' }).press('Enter');
  await page.keyboard.type('edifier');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(150);
  await page.getByRole('button', { name: 'Only while Edifier downstairs is connected' }).click();
  await page.getByRole('button', { name: 'Delay the others by 150 ms' }).click();
  await page.locator('.lane .sw').first().click();
  await page.waitForTimeout(150);
  await expectText('a route built with the keyboard waits for its device', await page.locator('.lane .st').first().innerText(), 'Waiting for Edifier downstairs');
  await page.sim({ sim: 'connect', id: 'edifier', on: true });
  await expectText('and then plays', await page.locator('.lane .st').first().innerText(), 'Playing');
  await page.shot('built');
  await page.close();

  page = await open('missing');
  await expectText('a missing output is named', await page.lane('Music downstairs'), 'Playing, but Edifier downstairs is not connected');
  await page.shot('missing');
  await page.close();

  page = await open('held');
  await expectText('an exclusively held output is named', await page.lane('Music downstairs'), 'another app has exclusive use of Office speakers');
  await page.shot('held');
  await page.close();

  page = await open('refused');
  await expectText('an app Windows will not hand over is named', await page.lane('Music downstairs'), 'Not playing: Windows does not let mixr take the sound of Spotify');
  await page.close();

  page = await open('loop');
  await expectText('a feedback loop is refused', await page.lane('Downstairs copy to office'), 'Not playing: Office speakers would feed back into itself');
  await page.shot('loop');
  await page.close();

  page = await open('overlap');
  await page.locator('.lane .pick', { hasText: 'Late night' }).click();
  await expectText('an overlap says which route wins', await page.locator('#drawer').innerText(), 'Spotify uses 80% and 150 ms from Music downstairs');
  await page.shot('overlap');
  await page.close();

  page = await open('beside');
  const beside = async () => (await page.locator('#drawer [name="only"]:checked').getAttribute('value')) !== '1';
  const ofDefault = what => page.getByLabel(`${what} on Windows default output`);
  check('a route can leave an app on its own output', await beside() && await page.locator('[data-k="ignored"]').count() === 0);
  await ofDefault('Delay').selectText();
  await page.keyboard.type('150', { delay: 60 });
  await page.waitForTimeout(150);
  check('setting a delay there takes the app over', !await beside());
  await expectText('and says so', await page.locator('#event').innerText(), 'House-wide is now set to play Spotify only on its outputs.');
  await expectText('the delay is on the wire', await page.locator('#wires').textContent(), '150 ms');
  check('nothing plays late', await page.locator('[data-k="slow"]').count() === 0);
  await page.shot('taken-over');
  await page.getByLabel('here and on the Windows default').check();
  await page.waitForTimeout(150);
  await expectText('a delay that does not count is pointed out', await page.locator('#drawer').innerText(), 'Windows already plays Spotify on Office speakers, so that sound ignores the level and delay set there.');
  await page.shot('ignored');
  await page.getByRole('button', { name: 'Play only on the outputs here' }).click();
  await page.waitForTimeout(150);
  check('the button leaves the focus on the new choice', await page.evaluate(() => document.activeElement.name === 'only' && document.activeElement.checked));
  check('and can be made to count', !await beside() && await page.locator('[data-k="ignored"]').count() === 0);
  await page.close();

  page = await open('beside');
  await ofDefault('Level').last().fill('60');
  await page.waitForTimeout(150);
  check('setting a level takes the app over too', !await beside());
  await page.getByRole('button', { name: 'Undo' }).click();
  await page.waitForTimeout(150);
  check('undo gives the app back', await beside());
  await expectText('and says so', await page.locator('#event').innerText(), 'on its outputs and on the Windows default');
  await page.getByRole('button', { name: 'Delay the others by 150 ms' }).click();
  await page.waitForTimeout(150);
  check('the suggested delay takes the app over', !await beside());
  check('and shows the delay in the field it moves to', await page.evaluate(() => document.activeElement.dataset.in === 'delay' && document.activeElement.value === '150'));
  await page.close();

  page = await open('beside');
  await page.locator('#drawer').getByRole('switch').first().click();
  await page.waitForTimeout(150);
  await ofDefault('Delay').fill('150');
  await page.waitForTimeout(150);
  check('a route that is off takes the app over too', !await beside());
  await page.getByLabel('here and on the Windows default').check();
  await page.waitForTimeout(150);
  check('and points out a delay that does not count', await page.locator('[data-k="ignored"]').count() === 1);
  await ofDefault('Delay').click();
  for (const key of ['End', 'Backspace', 'Backspace', 'Backspace', '0']) await page.keyboard.press(key, { delay: 60 });
  await page.waitForTimeout(150);
  check('clearing the delay leaves the app where it was', await beside() && await page.locator('[data-k="ignored"]').count() === 0);
  await page.close();

  page = await open('voicemeeter');
  await expectText('a route with a direct output needs no quiet device', await page.lane('Music downstairs'), 'Playing');
  const level = page.getByLabel('Level on Edifier downstairs, percent');
  await level.fill('70');
  await level.press('Tab');
  await page.waitForTimeout(150);
  await expectText('a route without a quiet device says so', await page.lane('Music downstairs'), 'Not playing: there is no quiet device ready');
  await page.getByRole('button', { name: 'Settings' }).click();
  await expectText('settings explain why', await page.locator('#drawer').innerText(), 'Voicemeeter is running');
  await page.shot('settings');
  await page.locator('.src .end', { hasText: 'Spotify' }).click();
  await expectText('an app stuck on the quiet device is pointed out', await page.locator('#drawer').innerText(), 'Once that device is ready, you cannot hear it');
  await page.shot('stuck-app');
  await page.getByRole('button', { name: 'Follow the Windows default instead' }).click();
  await page.waitForTimeout(150);
  await expectText('and can be put back', await page.locator('#drawer').innerText(), 'Playing on Office speakers because of the Windows default output');
  await page.close();

  page = await open('example');
  await page.getByRole('button', { name: 'Settings' }).click();
  await expectText('the running version is shown', await page.locator('#drawer').innerText(), 'mixr 0.1.42');
  await expectText('and that it is up to date', await page.locator('#drawer').innerText(), 'Up to date');
  check('no install button while up to date', await page.getByRole('button', { name: /Install now|Try again/ }).count() === 0);
  for (const [phase, wanted] of [
    ['development', 'A development build. It does not update itself.'],
    ['couldNotCheck', 'Could not check for updates. mixr tries again soon.'],
    ['downloading', 'Downloading 0.1.43'],
    ['installing', 'Installing 0.1.43'],
  ]) {
    await page.sim({ sim: 'update', id: phase });
    await expectText(`${phase} is said plainly`, await page.locator('#drawer').innerText(), wanted);
    check(`no install button while ${phase}`, await page.getByRole('button', { name: /Install now|Try again/ }).count() === 0);
  }
  await page.close();

  page = await open('ready');
  await page.getByRole('button', { name: 'Settings' }).click();
  await expectText('a ready update is named', await page.locator('#drawer').innerText(), '0.1.43 is ready');
  await expectText('and says when mixr installs it', await page.locator('#drawer').innerText(), 'no route has played for 2 minutes');
  await expectText('and that installing interrupts routes', await page.locator('#drawer').innerText(), 'Installing interrupts all routes for a few seconds.');
  await page.shot('update-ready');
  const install = page.getByRole('button', { name: 'Install now' });
  await install.focus();
  await page.sim({ sim: 'connect', id: 'edifier', on: false });
  await page.sim({ sim: 'connect', id: 'edifier', on: true });
  check('a state message keeps the focus on the button', await page.evaluate(() => document.activeElement?.dataset.act === 'install'));
  await install.press('Enter');
  await page.waitForTimeout(150);
  const asked = await page.evaluate(() => window.sentMessages.filter(m => m.type === 'installUpdate'));
  check('Install now asks the app once, without a sequence number', asked.length === 1 && asked[0].seq === undefined, JSON.stringify(asked));
  await page.locator('.lane .sw').first().click();
  await page.waitForTimeout(150);
  check('and later states are not held back', (await page.locator('.lane .st').first().innerText()).includes('Off'), await page.locator('.lane .st').first().innerText());
  await page.close();

  page = await open('didnotinstall');
  await page.getByRole('button', { name: 'Settings (update failed)' }).click();
  await expectText('an update that did not install is named', await page.locator('#drawer').innerText(), '0.1.43 did not install');
  await expectText('and that it will not retry by itself', await page.locator('#drawer').innerText(), 'mixr will not try again by itself.');
  await page.shot('update-failed');
  await page.getByRole('button', { name: 'Try again' }).click();
  await page.waitForTimeout(150);
  check('Try again asks the app', await page.evaluate(() => window.sentMessages.some(m => m.type === 'installUpdate')));
  await page.sim({ sim: 'update', id: 'ready' });
  check('the button says Install now again when it is ready', await page.getByRole('button', { name: 'Install now' }).count() === 1);
  await page.close();

  page = await open('example', { width: 820, height: 600 });
  const overflow = await page.evaluate(() => [...document.querySelectorAll('#map, .dcol, .dhead')].filter(e => e.scrollWidth > e.clientWidth + 1).map(e => e.className || e.id));
  check('nothing overflows sideways at 820x600', overflow.length === 0, overflow.join());
  await page.shot('small');
  await page.close();

  page = await open('example', { colorScheme: 'dark' });
  await page.shot('dark');
  const unfocused = [];
  for (let i = 0; i < 40; i++) {
    await page.keyboard.press('Tab');
    const seen = await page.evaluate(() => { const e = document.activeElement; return e === document.body ? null : [e.outerHTML.slice(0, 60), getComputedStyle(e).outlineStyle]; });
    if (seen && seen[1] === 'none') unfocused.push(seen[0]);
  }
  check('every Tab stop shows its focus', unfocused.length === 0, unfocused.join());
  await page.close();
} finally {
  await browser.close();
  process.kill(-sim.pid);
}

console.log(failures ? `${failures} UI checks failed.` : 'All UI checks passed.');
process.exit(failures ? 1 : 0);
