import { connect } from './bridge.js';

const $ = s => document.querySelector(s);
const esc = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const icon = d => `<svg class="i" viewBox="0 0 14 14" aria-hidden="true"><path d="${d}"/></svg>`;
const I = { x: icon('M3 3l8 8M11 3l-8 8'), up: icon('M3 8.5l4-4 4 4'), down: icon('M3 5.5l4 4 4-4') };
const list = (a, word = 'and') => a.length < 2 ? a.join('') : a.slice(0, -1).join(', ') + ` ${word} ` + a.at(-1);
const uniq = a => [...new Set(a)];

let S = null, view = { sel: null, shut: false, picker: null }, eventText = '', said = '', force = false;
const engine = connect(receive);
let sent = 0, sentAt = 0;
function send(message) { sentAt = Date.now(); engine.send({ ...message, seq: ++sent }); }

const outDev = id => S.world.outputs.find(d => d.id === id), inDev = id => S.world.inputs.find(d => d.id === id);
const devName = id => S.config.names[id] ?? (outDev(id) ?? inDev(id))?.name ?? 'No device';
const appName = id => S.world.apps.find(a => a.id === id)?.name ?? id;
const refName = (id, flow) => id === 'default' ? `Windows default ${flow}` : devName(id);
const srcName = ref => ref.kind === 'app' ? appName(ref.id) : ref.kind === 'input' ? refName(ref.id, 'input') : `All of ${ref.id === 'default' ? 'the Windows default output' : devName(ref.id)}`;
const routeName = r => r.name || (r.sources.length || r.outputs.length ? `${list(r.sources.map(srcName)) || 'Nothing yet'} to ${list(r.outputs.map(o => refName(o.device, 'output'))) || 'nowhere yet'}` : 'New route');
const routeById = id => S.config.routes.find(r => r.id === id);
const via = id => id === 'windows' ? 'Windows' : routeName(routeById(id));
const wantText = t => t.kind === 'connected' ? `${devName(t.device)} to ${t.is ? 'connect' : 'disconnect'}` : t.is ? `${devName(t.device)} to be the Windows default ${t.flow}` : `the Windows default ${t.flow} to stop being ${devName(t.device)}`;
const holdText = t => t.kind === 'connected' ? `${devName(t.device)} is ${t.is ? '' : 'not '}connected` : `${devName(t.device)} is ${t.is ? '' : 'not '}the Windows default ${t.flow}`;
const failText = c => ({
  missing: c.asked === 'default' ? 'there is no Windows default output' : `${devName(c.dev)} is not connected`,
  held: `another app has exclusive use of ${devName(c.dev)}`,
  loop: `${devName(c.dev)} would feed back into itself`,
  noQuiet: 'there is no quiet device ready',
  refused: `Windows does not let mixr take the sound of ${appName(c.source.id)}`,
}[c.status]);
const isBroken = c => ['missing', 'held', 'loop', 'noQuiet', 'refused'].includes(c.status) || (c.status === 'covered' && isBroken(c.by));

const resolveOutput = id => id === 'default' ? S.world.defaultOut : id;
function resolveSource(ref) {
  const id = ref.id !== 'default' ? ref.id : ref.kind === 'input' ? S.world.defaultIn : S.world.defaultOut;
  return { key: `${ref.kind}:${id ?? ''}`, kind: ref.kind, id };
}
const isPresent = s => s.kind === 'app' ? S.world.apps.some(a => a.id === s.id) : !!(s.kind === 'input' ? inDev(s.id) : outDev(s.id))?.connected;

const brokenIn = (r, s = S) => uniq(s.plan.connections.filter(c => c.route === r.id && isBroken(c)).map(c => failText(c.status === 'covered' ? c.by : c)));

function routeStatus(r) {
  const p = S.plan.routes[r.id], broken = brokenIn(r), word = r.match === 'any' ? 'or' : 'and';
  const names = kind => list(r.sources.filter(s => s.kind === 'app' || kind).map(srcName));
  const met = r.tests.filter((t, i) => p.tests[i]).map(holdText), why = met.length ? ` while ${list(met, 'and')}` : '';
  const except = broken.length ? `, but ${list(broken)}` : '';
  switch (p.state) {
    case 'off': return { t: 'Off' };
    case 'paused': return { t: 'Paused with all routes' };
    case 'waiting': return { t: 'Waiting for ' + list(r.tests.filter((t, i) => !p.tests[i]).map(wantText), word) };
    case 'incomplete': return { t: r.sources.length ? 'Needs an output' : 'Needs a source' };
    case 'stuck': return { t: `Not playing: ${list(broken)}`, bad: true };
    case 'absent': return { t: `Ready. ${names(true)} ${r.sources.length > 1 ? 'are' : 'is'} not ${r.sources.every(s => s.kind === 'app') ? 'open' : 'available'}${except}`, bad: !!except };
    case 'silent': return { t: `Ready${why}. No sound right now${except}`, bad: !!except };
    default: { const echo = p.echo[0] && `, but ${appName(p.echo[0].app)} reaches ${devName(p.echo[0].device)} twice`; return { t: `Playing${except || echo || why}`, bad: !!(except || echo) }; }
  }
}

function morph(a, b) {
  if (a.nodeType === 3) { if (a.data !== b.data) a.data = b.data; return; }
  for (const { name } of [...a.attributes]) if (!b.hasAttribute(name)) a.removeAttribute(name);
  for (const { name, value } of [...b.attributes]) if (a.getAttribute(name) !== value) a.setAttribute(name, value);
  const keyed = new Map([...a.children].filter(c => c.dataset?.k).map(c => [c.dataset.k, c]));
  let cur = a.firstChild;
  for (const n of [...b.childNodes]) {
    const hit = n.dataset?.k ? keyed.get(n.dataset.k) : cur && !cur.dataset?.k && cur.nodeName === n.nodeName ? cur : null;
    if (hit && hit.nodeName === n.nodeName) { if (hit !== cur) a.insertBefore(hit, cur); else cur = cur.nextSibling; morph(hit, n); }
    else a.insertBefore(n, cur);
  }
  while (cur) { const next = cur.nextSibling; cur.remove(); cur = next; }
  if (a.nodeName === 'INPUT' && (force || document.activeElement !== a)) { ['radio', 'checkbox'].includes(a.type) ? a.checked = b.hasAttribute('checked') : a.value = b.getAttribute('value') ?? ''; }
  if (a.nodeName === 'SELECT') { const i = [...a.options].findIndex(o => o.hasAttribute('selected')); a.selectedIndex = Math.max(0, i); }
}
function paint(el, html) { const t = el.cloneNode(false); t.innerHTML = html; morph(el, t); }

function rows() {
  const { config, world, plan } = S, lanes = config.routes, srcs = new Map(), outs = new Map(), last = lanes.length;
  lanes.forEach((r, i) => {
    r.sources.forEach(ref => { const s = resolveSource(ref); if (!srcs.has(s.key)) srcs.set(s.key, { ...s, rank: i }); });
    r.outputs.forEach(o => { const d = resolveOutput(o.device); if (d && !outs.has(d)) outs.set(d, { id: d, rank: i }); });
  });
  world.apps.forEach(a => { const k = 'app:' + a.id; if (!srcs.has(k)) srcs.set(k, { key: k, kind: 'app', id: a.id, rank: last }); });
  world.outputs.forEach(d => { if (d.connected && !outs.has(d.id) && d.id !== config.quietDevice) outs.set(d.id, { id: d.id, rank: d.id === world.defaultOut ? last : last + 1 }); });
  plan.connections.forEach(c => { if (c.route === 'windows' && c.dev && !outs.has(c.dev)) outs.set(c.dev, { id: c.dev, rank: last + 2 }); });
  const by = (a, b) => a.rank - b.rank;
  return { srcs: [...srcs.values()].sort(by), outs: [...outs.values()].sort(by) };
}

const cable = id => id === 'windows' ? 'var(--quiet-wire)' : `var(--c${routeById(id)?.color ?? 0})`;
const isSel = (kind, id) => view.sel?.kind === kind && view.sel.id === id;

function srcState(s) {
  if (s.kind === 'app') {
    const a = S.world.apps.find(x => x.id === s.id);
    return !a ? { t: 'Not open', off: true } : { t: a.muted ? 'Muted in the Windows mixer' : a.playing ? 'Playing' : 'Open, silent' };
  }
  if (!isPresent(s)) return { t: 'Not connected', off: true };
  const used = S.plan.connections.some(c => c.src === s.key && c.status === 'ok');
  return { t: (s.kind === 'input' ? (inDev(s.id).cableFrom ? 'Virtual cable' : 'Microphone') : 'Copy of the whole device') + (used ? '' : ', not in use') };
}
const srcTitle = s => s.kind === 'app' ? appName(s.id) : s.kind === 'input' ? (s.id ? devName(s.id) : 'No default input') : `All of ${devName(s.id)}`;
function outState(id) {
  const d = outDev(id), def = id === S.world.defaultOut;
  if (!d?.connected) return { t: 'Not connected', off: true };
  if (d.held) return { t: 'In exclusive use by another app', bad: true };
  if (id === S.config.quietDevice) return S.world.quietBlocker ? { t: 'Quiet device, not ready', bad: true } : { t: 'Quiet device, nobody hears it' };
  return { t: def ? 'Windows default' : 'Connected' };
}

function render() {
  if (!S) return;
  const { config, plan } = S, sel = view.sel;
  if (sel?.kind === 'route' && !routeById(sel.id)) view.sel = null;
  const first = config.routes.find(r => plan.routes[r.id].state === 'stuck') ?? config.routes.find(r => plan.routes[r.id].gate === 'active' && brokenIn(r).length) ?? config.routes[0];
  if (!view.sel) view.sel = first ? { kind: 'route', id: first.id } : { kind: 'intro' };
  if (view.sel.kind === 'intro' && config.routes.length) view.sel = { kind: 'route', id: config.routes[0].id };

  paint($('#titlebar'), `<p id="event" role="status">${esc(eventText)}</p>
    <button class="tb" data-act="undo" ${S.canUndo ? '' : 'disabled'}>Undo</button>
    <button class="tb ${config.paused ? 'on' : ''}" data-act="pause">${config.paused ? 'Resume all routes' : 'Pause all routes'}</button>
    <button class="tb" data-act="select" data-kind="settings" ${isSel('settings') ? 'aria-current="true"' : ''}>${S.update?.phase === 'didNotInstall' ? 'Settings (update failed)' : 'Settings'}</button>`);

  const { srcs, outs } = rows();
  const wiresAt = (key, id) => uniq(plan.connections.filter(c => c[key] === id).map(c => c.route)).length;
  paint($('.col.src'), `<h2 class="colhead">Sources</h2>` + srcs.map(s => { const st = srcState(s); return `
    <button class="end ${st.off ? 'absent' : ''}" style="min-height:${Math.max(46, wiresAt('src', s.key) * 12 + 8)}px" data-k="${esc(s.key)}" data-row="src" data-act="select" data-kind="source" data-id="${esc(s.key)}" ${isSel('source', s.key) ? 'aria-current="true"' : ''}>
      <span class="txt"><span class="nm">${esc(srcTitle(s))}</span><span class="st">${esc(st.t)}</span></span><span class="term"><i></i></span></button>`; }).join('')
    + (srcs.length ? '' : '<p class="note" style="text-align:right">No app is making sound.</p>'));

  paint($('.col.lanes'), `<div class="colhead"><h2>Routes</h2><button class="btn main" data-act="new">New route</button></div>` + config.routes.map(r => { const st = routeStatus(r), g = plan.routes[r.id].gate; return `
    <div class="lane ${g === 'off' ? 'off' : ''} ${isSel('route', r.id) ? 'cur' : ''}" data-k="${r.id}" data-lane="${r.id}" style="--cable:${cable(r.id)}">
      <span class="port l"></span><button class="sw" role="switch" aria-checked="${r.enabled}" aria-label="${esc(routeName(r))}" data-act="toggle" data-id="${r.id}"></button>
      <button class="pick" data-row="lane" data-act="select" data-kind="route" data-id="${r.id}" ${isSel('route', r.id) ? 'aria-current="true"' : ''}><span class="nm">${esc(routeName(r))}</span><span class="st ${st.bad ? 'bad' : ''}">${esc(st.t)}</span></button><span class="port r"></span></div>`; }).join('') + `
    <div class="lane windows ${isSel('windows') ? 'cur' : ''}" data-k="windows" data-lane="windows"><span class="port l"></span>
      <button class="pick" data-row="lane" data-act="select" data-kind="windows" ${isSel('windows') ? 'aria-current="true"' : ''}><span class="nm">No route</span><span class="st">Plays where Windows sends it</span></button><span class="port r"></span></div>`);

  paint($('.col.out'), `<h2 class="colhead">Outputs</h2>` + outs.map(o => { const st = outState(o.id), n = wiresAt('dev', o.id); return `
    <button class="end ${st.off ? 'absent' : ''}" style="min-height:${Math.max(46, n * 20 + 4)}px" data-k="${esc(o.id)}" data-row="out" data-act="select" data-kind="output" data-id="${esc(o.id)}" ${isSel('output', o.id) ? 'aria-current="true"' : ''}>
      <span class="term"><i></i></span><span class="txt"><span class="nm">${esc(devName(o.id))}</span><span class="st ${st.bad ? 'bad' : ''}">${esc(st.t)}</span></span></button>`; }).join(''));

  const d = $('#drawer'); d.classList.toggle('shut', view.shut); paint(d, drawer());
  drawPicker(); drawWires();
}

function drawWires() {
  const board = $('#board'), box = board.getBoundingClientRect(), svg = $('#wires'), conns = S.plan.connections;
  const mid = (el, side) => { const r = el.getBoundingClientRect(); return { x: (side === 'l' ? r.left : r.right) - box.left, y: r.top + r.height / 2 - box.top }; };
  const order = Object.fromEntries([...S.config.routes.map(r => r.id), 'windows'].map((id, i) => [id, i]));
  const group = (keyOf) => { const m = new Map(); for (const c of conns) { const k = keyOf(c); if (!m.has(k)) m.set(k, []); m.get(k).push(c); } return [...m.values()]; };
  const spread = (groups, endOf) => { const at = new Map(); for (const g of groups) { const k = endOf(g[0]); at.set(k, [...(at.get(k) ?? []), g].sort((a, b) => order[a[0].route] - order[b[0].route])); } return g => { const l = at.get(endOf(g[0])); return l.indexOf(g) - (l.length - 1) / 2; }; };
  const el = (attr, v) => [...board.querySelectorAll(`[${attr}]`)].find(e => e.getAttribute(attr) === v);
  let html = '', labels = '';
  const shown = conns.filter(c => c.status !== 'inactive' || S.plan.routes[c.route].gate === 'waiting' || isSel('route', c.route));
  const seg = (g, a, b, end) => {
    const best = (end ? g.find(isBroken) : null) ?? g.find(c => c.sounding) ?? g.find(c => c.status === 'ok') ?? g[0], c = best;
    const soft = c.status === 'inactive', broken = end && isBroken(c), covered = end && ['covered', 'already'].includes(c.status);
    const run = end ? Math.min(96, (b.x - a.x) * .72) : 0, stop = b.x - (broken ? 26 : 0), k = b.x - run, h = (k - a.x) * .55;
    const cls = soft || covered ? 'soft' : g.some(x => x.sounding || x.by?.sounding) ? '' : 'idle';
    const col = cable(c.route);
    const ends = `data-src="${esc(g.map(x => x.src).join('|'))}" data-via="${c.route}" data-dev="${esc(g.map(x => x.dev).join('|'))}"`;
    let s = `<g ${ends}><path class="${cls}" style="stroke:${col}" d="M${a.x} ${a.y}C${a.x + h} ${a.y} ${k - h} ${b.y} ${k} ${b.y}H${stop}"/>`;
    if (broken) s += `<path style="stroke:var(--bad);stroke-width:2.5" d="M${b.x - 20} ${b.y - 5}l10 10m0 -10l-10 10"/>`;
    else if (end) s += `<rect x="${b.x - 11}" y="${b.y - 4.5}" width="11" height="9" rx="1.5" style="fill:${soft || covered ? 'var(--ground)' : col};stroke:${col};stroke-width:${soft || covered ? 1.75 : 0}"/>`;
    if (end && c.route !== 'windows') {
      const t = c.status === 'loop' ? 'feeds back' : c.status === 'covered' ? 'set above' : c.status === 'already' ? 'already here' : broken ? '' : [c.level !== 100 && c.level + '%', c.delay && c.delay + ' ms'].filter(Boolean).join('  ');
      if (t) labels += `<g ${ends}><text ${broken ? 'style="fill:var(--bad)"' : ''} x="${b.x - (broken ? 30 : 16)}" y="${b.y - 5}" xml:space="preserve">${t}</text></g>`;
    }
    return s + '</g>';
  };
  const live = c => shown.includes(c);
  const left = group(c => c.src + '>' + c.route).map(g => g.filter(live)).filter(g => g.length), right = group(c => c.route + '>' + c.dev).map(g => g.filter(live)).filter(g => g.length);
  const la = spread(left, c => c.src), ra = spread(right, c => c.dev);
  for (const g of left) { const s = el('data-id', g[0].src), l = el('data-lane', g[0].route); if (s && l) { const a = mid(s, 'r'), b = mid(l, 'l'); a.y += la(g) * 12; b.x -= 5; html += seg(g, a, b, false); } }
  for (const g of right) { const l = el('data-lane', g[0].route), o = g[0].dev && [...board.querySelectorAll('.out [data-id]')].find(e => e.dataset.id === g[0].dev); if (l && o) { const a = mid(l, 'r'), b = mid(o, 'l'); a.x += 5; b.y += ra(g) * 20; html += seg(g, a, b, true); } }
  svg.innerHTML = html + labels;
  dimOthers();
}
let hot = null;
function highlight(el) {
  hot = el && { key: el.dataset.lane ?? el.dataset.id, side: el.dataset.lane ? 'via' : el.dataset.row === 'src' ? 'src' : 'dev' };
  dimOthers();
}
function dimOthers() { document.querySelectorAll('#wires g').forEach(g => g.classList.toggle('dim', !!hot && !g.dataset[hot.side].split('|').includes(hot.key))); }

function drawer() {
  const s = view.sel, chev = `<button class="tb hide" data-act="shut" aria-expanded="${!view.shut}" aria-label="${view.shut ? 'Show' : 'Hide'} details">${view.shut ? 'Show' : 'Hide'}</button>`;
  if (view.shut) return `<div class="dhead"><span class="state">${esc(s.kind === 'route' ? routeName(routeById(s.id)) : 'Details')}</span>${chev}</div>`;
  return { route: () => routeEditor(routeById(s.id), chev), source: () => sourceFacts(s.id, chev), output: () => outputFacts(s.id, chev), windows: () => windowsFacts(chev), settings: () => settings(chev), intro: () => intro(chev) }[s.kind]();
}

const ownDevice = id => { const own = S.world.apps.find(a => a.id === id)?.ownOutput; return outDev(own)?.connected ? own : S.world.defaultOut; };
const playItself = (r, o) => r.sources.filter(s => s.kind === 'app' && outDev(resolveOutput(o.device)) && ownDevice(s.id) === resolveOutput(o.device)).map(s => appName(s.id));
const isChanged = o => o.level !== 100 || o.delay > 0;
// An app that plays somewhere by itself ignores a level and delay there, so setting one makes the route take the app over.
// `took` is the field that did it. Clearing that field before leaving it gives the app back, so typing 100 over 100 changes nothing.
let took = null;
function takeOver(r, o, field) {
  if (took && took === r.id + field) r.only = isChanged(o);
  else if (!r.only && isChanged(o) && playItself(r, o).length) { r.only = true; took = field ? r.id + field : null; }
}
const isBluetooth = o => !!outDev(resolveOutput(o.device))?.bluetooth;
function routeEditor(r, chev) {
  const st = routeStatus(r), p = S.plan.routes[r.id], i = S.config.routes.indexOf(r), id = `data-route="${r.id}"`;
  const mine = S.plan.connections.filter(c => c.route === r.id);
  const outStatus = o => {
    const here = mine.filter(c => c.asked === o.device), follow = o.device === 'default' ? `Now ${devName(S.world.defaultOut)}` : '';
    const c = here.find(isBroken) ?? here.find(c => c.status === 'covered') ?? (here.length && here.every(c => c.status === 'already') ? here[0] : null);
    const x = c && problem(c); if (x) return { ...x, t: [follow, x.t].filter(Boolean).join('. ') };
    const d = outDev(resolveOutput(o.device)), late = here.find(c => c.status === 'ok' && c.late > c.delay);
    return { t: !d?.connected ? 'Not connected' : [follow, late && `Heard after ${late.late} ms`].filter(Boolean).join('. ') };
  };
  const problem = c => {
    if (c.status === 'covered' && isBroken(c.by)) return problem(c.by);
    if (c.status === 'covered') return { t: c.by.route === r.id ? `Same as ${refName(c.by.asked, 'output')} above, so skipped` : `${srcTitle(c.source)} uses ${c.by.level}% and ${c.by.delay} ms from ${via(c.by.route)}, which is higher in the list` };
    if (c.status === 'already') return { t: 'Already plays here' };
    return { t: { missing: 'Not connected', held: 'In exclusive use by another app. Retrying', loop: 'Left out: this would feed back into itself', noQuiet: 'Needs a quiet device (see Settings), or one output at 100% and 0 ms with the others at 80 ms or more', refused: `Windows does not let mixr take ${appName(c.source.id)}. Retrying` }[c.status], bad: true };
  };
  const apps = r.sources.filter(s => s.kind === 'app');
  const bt = r.outputs.filter(isBluetooth), wired = r.outputs.filter(o => !isBluetooth(o));
  const alreadyOn = o => p.gate === 'active' ? mine.filter(c => c.asked === o.device && c.status === 'already').map(c => appName(c.source.id)) : r.only ? [] : playItself(r, o);
  const ignored = r.outputs.filter(o => isChanged(o) && alreadyOn(o).length);
  const lag = bt.length && wired.length && r.outputs.every(o => !o.delay);
  const slow = lag ? [] : mine.filter(c => c.status === 'ok' && c.late > c.delay), isApp = slow.some(c => c.source.kind === 'app');
  const slowNote = `Copying the sound takes ${Math.min(...slow.map(c => c.late))} ms, so ${isApp && !r.only ? 'it plays at least that long after the app itself' : isApp && slow.length > 1 ? 'these outputs all play later than you set, by the same amount' : 'it plays later than you set'}.`
    + (!isApp || !r.only ? '' : r.outputs.length > 1 ? ' Nothing is late when one output is at 100% and 0 ms and the others at 80 ms or more.' : ' Nothing is late at 100% and 0 ms.');
  const suggest = bt.find(o => o.device !== 'default' && !r.tests.some(t => t.device === o.device));
  const devOpts = (flow, v) => S.world[flow + 's'].filter(d => d.id !== S.config.quietDevice).map(d => `<option value="${d.id}" ${d.id === v ? 'selected' : ''}>${esc(devName(d.id))}</option>`).join('');
  const testRow = (t, n) => { const subj = t.kind === 'default' ? 'def:' + t.flow : 'dev:' + t.flow + ':' + t.device; return `<div class="test" data-k="t${n}"><div>
      <select aria-label="Condition ${n + 1}, what to watch" data-in="testSubject" data-n="${n}" ${id}>
        <optgroup label="Windows default">${['output', 'input'].map(f => `<option value="def:${f}" ${subj === 'def:' + f ? 'selected' : ''}>Windows default ${f}</option>`).join('')}</optgroup>
        ${['output', 'input'].map(f => `<optgroup label="${f === 'output' ? 'Outputs' : 'Inputs'}">${S.world[f + 's'].filter(d => d.id !== S.config.quietDevice).map(d => `<option value="dev:${f}:${d.id}" ${subj === `dev:${f}:${d.id}` ? 'selected' : ''}>${esc(devName(d.id))}</option>`).join('')}</optgroup>`).join('')}</select>
      <select aria-label="Condition ${n + 1}, test" data-in="testIs" data-n="${n}" ${id}>${(t.kind === 'default' ? ['is', 'is not'] : ['is connected', 'is not connected']).map((x, j) => `<option value="${j ? '' : '1'}" ${t.is === !j ? 'selected' : ''}>${x}</option>`).join('')}</select>
      ${t.kind === 'default' ? `<select aria-label="Condition ${n + 1}, device" data-in="testDevice" data-n="${n}" ${id}>${devOpts(t.flow, t.device)}</select>` : ''}</div>
      <button class="icon" data-act="delTest" data-n="${n}" ${id} aria-label="Remove condition ${n + 1}">${I.x}</button>
      <span class="truth ${p.tests[n] ? 'yes' : ''}">${p.tests[n] ? 'True now' : 'Not true now'}</span></div>`; };
  return `<div class="dhead" style="--cable:${cable(r.id)}">
 <h2 class="sr">${esc(routeName(r))}</h2>
      <button class="sw" role="switch" aria-checked="${r.enabled}" aria-label="Route on" data-act="toggle" data-id="${r.id}"></button>
      <input class="title" data-k="title-${r.id}" data-in="name" ${id} value="${esc(r.name)}" placeholder="${esc(routeName({ ...r, name: null }))}" aria-label="Route name">
      <span class="state ${st.bad ? 'bad' : ''}">${esc(st.t)}</span>
      <button class="icon" data-act="move" data-by="-1" ${id} ${i ? '' : 'disabled'} aria-label="Move up" title="Move up. When two routes send the same app to the same device, the higher one sets level and delay">${I.up}</button>
      <button class="icon" data-act="move" data-by="1" ${id} ${i < S.config.routes.length - 1 ? '' : 'disabled'} aria-label="Move down" title="Move down">${I.down}</button>
      <button class="btn" data-act="delete" ${id}>Delete route</button>${chev}</div>
    <div class="dbody" data-k="body-${r.id}">
    <div class="dcol"><h3>Take the sound of</h3>
      ${r.sources.map((s, n) => { const rs = resolveSource(s), x = srcState(rs); return `<div class="item" data-k="s-${esc(s.kind + s.id)}"><span class="t">${esc(srcName(s))}<small>${esc(s.id === 'default' ? `Now ${devName(rs.id)}` : x.t)}</small></span><button class="icon" data-act="delSource" data-n="${n}" ${id} aria-label="Remove ${esc(srcName(s))}">${I.x}</button></div>`; }).join('')}
      <button class="btn" data-k="addsrc" data-act="pick" data-what="source" ${id} style="margin-top:4px">Add source</button>
      ${apps.length ? `<fieldset data-k="only"><legend>While this runs, ${esc(apps.length > 1 ? 'these apps play' : appName(apps[0].id) + ' plays')}</legend>
        <label class="radio"><input type="radio" name="only" data-in="only" value="1" ${id} ${r.only ? 'checked' : ''}>only on the outputs here</label>
        <label class="radio"><input type="radio" name="only" data-in="only" value="" ${id} ${r.only ? '' : 'checked'}>here and on the Windows default</label></fieldset>` : ''}</div>
    <div class="dcol"><div class="while"><h3>While</h3>${r.tests.length > 1 ? `<select aria-label="How conditions combine" data-in="match" ${id}><option value="all" ${r.match === 'all' ? 'selected' : ''}>all of these are true</option><option value="any" ${r.match === 'any' ? 'selected' : ''}>any of these is true</option></select>` : ''}</div>
      ${r.tests.map(testRow).join('') || `<p class="note" style="margin-top:0">No condition. The route runs whenever it is switched on.</p>`}
      <button class="btn" data-k="addtest" data-act="addTest" ${id}>Add condition</button>
      ${suggest ? `<p class="note" data-k="sug">${esc(devName(suggest.device))} comes and goes. Without a condition, the other outputs keep playing when it is away. <button class="btn" data-act="suggestTest" data-dev="${suggest.device}" ${id}>Only while ${esc(devName(suggest.device))} is connected</button></p>` : ''}</div>
    <div class="dcol"><div class="orow h"><h3>And play it on</h3>${r.outputs.length ? '<span class="lv">Level</span><span>Delay</span>' : ''}</div>
      ${r.outputs.map((o, n) => { const x = outStatus(o), nm = esc(refName(o.device, 'output')); return `<div class="orow" data-k="o-${o.device}"><span>${nm}${x.t ? `<small class="${x.bad ? 'bad' : ''}">${esc(x.t)}</small>` : ''}</span>
        <input type="range" min="0" max="100" value="${o.level}" data-in="level" data-n="${n}" ${id} aria-label="Level on ${nm}">
        <span class="unit"><input class="num" type="number" min="0" max="100" value="${o.level}" data-in="level" data-n="${n}" ${id} aria-label="Level on ${nm}, percent"><span>%</span></span>
        <span class="unit"><input class="num" type="number" min="0" max="2000" step="5" value="${o.delay}" data-in="delay" data-n="${n}" ${id} aria-label="Delay on ${nm}, milliseconds"><span>ms</span></span>
        <button class="icon" data-act="delOutput" data-n="${n}" ${id} aria-label="Remove ${nm}">${I.x}</button></div>`; }).join('')}
      <button class="btn" data-k="addout" data-act="pick" data-what="output" ${id} style="margin-top:4px">Add output</button>
      ${ignored.length ? `<p class="note" data-k="ignored">Windows already plays ${esc(list(ignored.map(o => `${list(alreadyOn(o))} on ${devName(resolveOutput(o.device))}`)))}, so that sound ignores the level and delay set there. <button class="btn" data-act="takeOver" ${id}>Play only on the outputs here</button></p>` : ''}
      ${lag ? `<p class="note" data-k="lag">${esc(refName(bt[0].device, 'output'))} is Bluetooth and plays late. Delay the others so they match. <button class="btn" data-act="suggestDelay" ${id}>Delay the others by 150 ms</button></p>` : ''}
      ${slow.length ? `<p class="note" data-k="slow">${esc(slowNote)}</p>` : ''}
      ${p.echo?.length ? `<p class="note bad" data-k="echo">${esc(list(uniq(p.echo.map(e => appName(e.app)))))} reaches ${esc(devName(p.echo[0].device))} twice: directly and inside this copy. You will hear an echo.</p>` : ''}</div></div>`;
}

const reason = c => {
  const where = devName(c.dev), how = [c.level !== 100 && `at ${c.level}%`, c.late && `${c.late} ms late`, c.direct && 'directly through Windows'].filter(Boolean).join(', ');
  const own = c.asked === 'default' ? 'the Windows default output' : 'its own setting in the Windows volume mixer', r = c.route === 'windows' ? own : `the route ${via(c.route)}`;
  if (c.status === 'ok') return `${c.sounding ? 'Playing' : 'Ready to play'} on ${where}${how ? ' ' + how : ''} because of ${r}.`;
  if (c.status === 'inactive') return `Would play on ${where} through ${via(c.route)}, which is ${S.plan.routes[c.route].gate === 'waiting' ? 'waiting' : S.plan.routes[c.route].gate}.`;
  if (c.status === 'covered') return `${via(c.route)} also asks for ${where}. ${via(c.by.route)} is higher in the list, so its level and delay are used.`;
  if (c.status === 'already') return `${via(c.route)} asks for ${where}, where it already plays.`;
  return `Not playing on ${where}: ${failText(c)}.`;
};
const facts = (title, state, chev, body) => `<div class="dhead"><h2>${esc(title)}</h2><span class="state">${esc(state)}</span>${chev}</div><div class="facts" style="border-top:1px solid var(--rule)">${body}</div>`;

function sourceFacts(key, chev) {
  const s = rows().srcs.find(x => x.key === key); if (!s) { view.sel = null; return facts('Gone', 'This source is no longer here.', chev, ''); }
  const mine = S.plan.connections.filter(c => c.src === key), home = s.kind === 'app' && S.plan.homes[s.id];
  return facts(srcTitle(s), srcState(s).t, chev, `<ul>${mine.map(c => `<li class="${isBroken(c) ? 'bad' : ''}">${esc(reason(c))}</li>`).join('') || '<li>Not sent anywhere right now.</li>'}</ul>
    ${home ? `<p class="note">${home === S.config.quietDevice ? `Its own sound is parked on ${esc(devName(home))}, which nobody hears. mixr plays it on the outputs above.` : `mixr told Windows to play it on ${esc(devName(home))} directly.`} It goes back when the route stops.</p>` : ''}
    ${ownOutputNote(s)}
    <div class="row"><button class="btn main" data-act="new" data-src="${esc(key)}">New route from ${esc(srcTitle(s))}</button></div>`);
}
function ownOutputNote(s) {
  const own = s.kind === 'app' && S.world.apps.find(a => a.id === s.id)?.ownOutput;
  if (!own) return '';
  const lost = own === S.config.quietDevice;
  return `<p class="note ${lost ? 'bad' : ''}">The Windows volume mixer sends ${esc(srcTitle(s))} to ${esc(devName(own))}${!lost ? '' : S.world.quietBlocker ? ', which is the quiet device. Once that device is ready, you cannot hear it when no route plays it' : ', which is the quiet device, so you cannot hear it when no route plays it'}. ${S.plan.homes[s.id] ? 'Switch the route off to change this.' : `<button class="btn" data-act="followWindows" data-app="${esc(s.id)}">Follow the Windows default instead</button>`}</p>`;
}
function outputFacts(id, chev) {
  const d = outDev(id); if (!d) return facts('Gone', 'This output is no longer here.', chev, '');
  const st = outState(id), mine = S.plan.connections.filter(c => c.dev === id && c.status !== 'inactive');
  return facts(devName(id), st.t, chev, `<div class="row"><label for="rn">Call it</label><input id="rn" data-k="rn-${id}" class="txtin" data-in="rename" data-id="${id}" value="${esc(S.config.names[id])}" placeholder="${esc(d.name)}"><span class="note" style="margin:0">Windows calls it ${esc(d.sysName)}</span></div>
    ${d.held ? `<p class="bad">Another app has exclusive use of this device, so nothing else can play here. mixr retries every two seconds. To stop it happening, turn off exclusive control for this device in Windows sound settings.</p>` : ''}
    ${!d.connected ? '<p>Routes keep this device in place and use it as soon as it connects.</p>' : ''}
    <ul>${mine.map(c => `<li>${esc((c.source.kind === 'app' ? appName(c.source.id) : srcTitle(c.source)) + '. ' + reason(c))}</li>`).join('') || (d.connected ? '<li>Nothing is sent here.</li>' : '')}</ul>
    <div class="row"><button class="btn main" data-act="new" data-out="${id}">New route to ${esc(devName(id))}</button></div>`);
}
function windowsFacts(chev) {
  const mine = S.plan.connections.filter(c => c.route === 'windows');
  return facts('No route', 'Always last', chev, `<p>Apps that no route replaces play where Windows sends them, which is the default output (now ${esc(devName(S.world.defaultOut))}) unless you picked another one in the Windows volume mixer. mixr does not touch these apps. When Windows changes its default, they move with it.</p><p>${mine.length ? 'Right now: ' + esc(list(mine.map(c => appName(c.source.id)))) + '.' : 'No app is here right now.'}</p>`);
}
function updateRow() {
  const u = S.update;
  if (!u) return '';
  const [text, tone] = {
    development: ['A development build. It does not update itself.', ''],
    current: ['Up to date', 'yes'],
    couldNotCheck: ['Could not check for updates. mixr tries again soon.', 'bad'],
    downloading: [`Downloading ${u.available}`, ''],
    ready: [`Update ${u.available} is ready`, ''],
    installing: [`Installing ${u.available}. mixr restarts in a moment.`, ''],
    didNotInstall: [`Update ${u.available} did not install`, 'bad'],
  }[u.phase];
  const when = u.phase === 'ready' ? 'mixr installs it by itself when this window is closed and no route has played for 2 minutes, or the next time mixr starts. ' : u.phase === 'didNotInstall' ? 'mixr will not try again by itself. ' : '';
  return `<div class="row"><span>mixr ${esc(u.running)}</span><span class="truth ${tone}">${esc(text)}</span>${u.canInstall ? `<button class="btn" data-act="install">${u.phase === 'ready' ? 'Install now' : 'Try again'}</button>` : ''}</div>
    ${u.canInstall ? `<p class="note">${when}Installing interrupts all routes for a few seconds.</p>` : ''}`;
}
function settings(chev) {
  const opts = S.world.outputs.filter(d => d.virtual || d.id === S.config.quietDevice), why = S.world.quietBlocker ?? (S.config.quietDevice ? 'It is disconnected, is the Windows default, or is used in a route.' : 'Without one, only routes that let Windows play the app directly can run.'), parked = Object.keys(S.plan.homes).filter(a => S.plan.homes[a] === S.config.quietDevice);
  return facts('Settings', '', chev, `<div class="row"><label for="qd">Quiet device</label><select id="qd" data-in="quiet"><option value="" ${S.config.quietDevice ? '' : 'selected'}>None</option>${opts.map(d => `<option value="${d.id}" ${d.id === S.config.quietDevice ? 'selected' : ''}>${esc(d.name)}${d.connected ? '' : ' (not available)'}</option>`).join('')}</select>${S.plan.quietReady ? '<span class="truth yes">Ready</span>' : `<span class="truth bad">Not ready. ${esc(why)}</span>`}</div>
    <p class="note">Windows can play an app directly on one output, at 100% and 0 ms, while the others are at 80 ms or more. For anything else, mixr points the app at a device nobody hears and plays copies where you want them. Pick a virtual device you do not listen to. Routes cannot use it as an output.</p>
    <p>${parked.length ? `Parked there now: ${esc(list(parked.map(appName)))}.` : 'No app is parked there now.'}</p>
    <div class="row"><button class="btn" data-act="pause">${S.config.paused ? 'Resume all routes' : 'Pause all routes and put every app back'}</button>
      <label class="radio"><input type="checkbox" data-in="autostart" ${S.autostart ? 'checked' : ''}>Start mixr with Windows</label></div>
    ${updateRow()}
    <p class="note">Keys: Alt+N makes a route. Arrow keys move around the map. Space switches a route on or off. Alt+Up and Alt+Down reorder the chosen route. Ctrl+Z undoes. Esc hides this panel.</p>`);
}
function intro(chev) {
  const playing = S.world.apps, extra = S.world.outputs.filter(d => d.connected && d.id !== S.world.defaultOut && d.id !== S.config.quietDevice);
  const a = playing.find(x => x.playing) ?? playing[0], mic = S.world.defaultIn;
  return facts('No routes yet', '', chev, `<p>The map above is live. Every app plays where Windows sends it, and mixr is not changing anything.</p>
    <p>Make a route to send an app or a microphone to other outputs, to several at once, or only while a certain device is connected.</p>
    <div class="row"><button class="btn" data-act="new">New route</button>
    ${a ? `<button class="btn" data-act="new" data-src="app:${esc(a.id)}" data-out="default">Play ${esc(a.name)} on the default output and one more</button>` : ''}
    ${mic ? `<button class="btn" data-act="new" data-src="input:default" ${extra[0] ? `data-out="${extra[0].id}"` : ''}>Send the microphone ${extra[0] ? `to ${esc(devName(extra[0].id))}` : 'somewhere'}</button>` : ''}</div>
    <p class="note">New routes start switched off, so nothing changes until you turn one on.</p>`);
}

function pickerGroups() {
  const { what, route: rid, q } = view.picker, r = routeById(rid), w = S.world, hit = t => t.toLowerCase().includes(q.toLowerCase());
  const dev = (d, kind) => ({ v: { kind, id: d.id }, t: kind === 'playback' ? `All of ${devName(d.id)}` : devName(d.id), s: d.sysName, on: d.connected });
  let g;
  if (what === 'output') {
    const all = w.outputs.filter(d => d.id !== S.config.quietDevice).map(d => dev(d, 'output'));
    g = [['Follows Windows', [{ v: { kind: 'output', id: 'default' }, t: 'Windows default output', s: `Now ${devName(w.defaultOut)}. Moves when the default changes` }]], ['Connected', all.filter(x => x.on)], ['Not connected', all.filter(x => !x.on)]];
  } else {
    const apps = playing => w.apps.filter(a => a.playing === playing).map(a => ({ v: { kind: 'app', id: a.id }, t: a.name, s: a.id }));
    g = [['Playing now', apps(true)], ['Other open apps', apps(false)],
      ['Microphones and inputs', [{ v: { kind: 'input', id: 'default' }, t: 'Windows default input', s: `Now ${devName(w.defaultIn)}` }, ...w.inputs.map(d => dev(d, 'input'))]],
      ['Everything playing on an output', [{ v: { kind: 'playback', id: 'default' }, t: 'All of the Windows default output', s: `Now ${devName(w.defaultOut)}` }, ...w.outputs.filter(d => d.id !== S.config.quietDevice).map(d => dev(d, 'playback'))]]];
  }
  const used = x => what === 'output' ? r.outputs.some(o => o.device === x.v.id) : r.sources.some(s => s.kind === x.v.kind && s.id === x.v.id);
  g = g.map(([n, xs]) => [n, xs.filter(x => !used(x) && hit(x.t + ' ' + (x.s ?? '')))]).filter(x => x[1].length);
  if (what === 'source' && /^[\w .-]+\.exe$/i.test(q) && !g.length) g = [['By program name', [{ v: { kind: 'app', id: q.toLowerCase() }, t: q, s: 'Used whenever this program runs' }]]];
  return g;
}
function drawPicker() {
  const el = $('#picker'), p = view.picker; el.hidden = !p; if (!p) { el.innerHTML = ''; return; }
  const groups = pickerGroups(), flat = groups.flatMap(g => g[1]); p.i = Math.max(0, Math.min(p.i, flat.length - 1)); p.flat = flat;
  let n = 0;
  paint(el, `<input data-k="q" id="pq" role="combobox" aria-expanded="true" aria-controls="plist" aria-autocomplete="list" ${flat.length ? `aria-activedescendant="po${p.i}"` : ''} data-in="pq" value="${esc(p.q)}" placeholder="${p.what === 'output' ? 'Find an output' : 'Find an app or input, or type name.exe'}" aria-label="Find" autocomplete="off">
    <div role="listbox" id="plist" data-k="l" aria-label="${p.what === 'output' ? 'Outputs' : 'Sources'}">${groups.map(([name, xs]) => `<div role="group" aria-label="${esc(name)}"><div class="g">${esc(name)}</div>${xs.map(x => { const k = n++; return `<div role="option" id="po${k}" data-act="choose" data-n="${k}" aria-selected="${k === p.i}">${esc(x.t)}<small>${esc(x.s)}</small></div>`; }).join('')}</div>`).join('') || `<div class="g">Nothing matches.</div>`}</div>`);
  const a = $('#app').getBoundingClientRect(), b = p.anchor.isConnected ? p.anchor.getBoundingClientRect() : a;
  el.style.left = Math.max(8, Math.min(b.left - a.left, a.width - 338)) + 'px';
  el.setAttribute('aria-label', p.what === 'output' ? 'Add output' : 'Add source');
  const below = a.bottom - b.bottom - 12, above = b.top - a.top - 42, down = below >= 240 || below > above;
  el.style.top = down ? b.bottom - a.top + 4 + 'px' : '';
  el.style.bottom = down ? '' : a.bottom - b.top + 4 + 'px';
  el.style.maxHeight = Math.min(400, down ? below : above) + 'px';
}
function closePicker(refocus = true) { if (!view.picker) return; const { what, route } = view.picker; view.picker = null; render(); if (refocus) document.querySelector(`#drawer [data-act="pick"][data-what="${what}"][data-route="${route}"]`)?.focus(); }

function edit(id, fn, key) {
  const was = routeById(id), r = structuredClone(was);
  if (id + key !== took) took = null;
  fn(r);
  said = whereNow(was, r) || said;
  S.config.routes = S.config.routes.map(x => x.id === id ? r : x);
  send({ type: 'putRoute', route: r, gesture: key });
}
let waiting = null;
function afterAnswer(fn) { waiting = { fn, until: Date.now() + 1000 }; }
function answerArrived() { if (waiting && (Date.now() > waiting.until || waiting.fn() !== false)) waiting = null; }

function newRoute({ src, out }) {
  const used = S.config.routes.map(r => r.color), color = [0, 1, 2, 3, 4].find(c => !used.includes(c)) ?? S.config.routes.length % 5;
  const cut = src?.indexOf(':'), id = 'n' + Date.now().toString(36);
  const r = { id, color, name: null, enabled: false, only: true, match: 'all', tests: [], sources: src ? [{ kind: src.slice(0, cut), id: src.slice(cut + 1) }] : [], outputs: out ? [{ device: out, level: 100, delay: 0 }] : [] };
  send({ type: 'putRoute', route: r });
  afterAnswer(() => {
    if (!routeById(id)) return false;
    view.sel = { kind: 'route', id }; view.shut = false; render();
    document.querySelector(`#drawer [data-act="pick"][data-what="${src ? 'output' : 'source'}"]`)?.focus();
    $(`[data-lane="${id}"]`)?.scrollIntoView({ block: 'nearest' }); drawWires();
  });
}
const actions = {
  select(d) { view.sel = { kind: d.kind, id: d.id }; view.shut = false; render(); },
  toggle(d) { edit(d.id, r => r.enabled = !r.enabled); },
  new(d) { newRoute({ src: d.src, out: d.out }); },
  delete(d) { send({ type: 'deleteRoute', id: d.route }); afterAnswer(() => { if (routeById(d.route)) return false; $('.lane .pick')?.focus(); }); },
  move(d) { send({ type: 'moveRoute', id: d.route, by: +d.by }); },
  undo() { send({ type: 'undo' }); afterAnswer(() => { force = true; render(); force = false; }); },
  install() { engine.send({ type: 'installUpdate' }); },
  pause() { send({ type: 'setPaused', paused: !S.config.paused }); },
  shut() { view.shut = !view.shut; render(); },
  pick(d, el) { view.picker = { what: d.what, route: d.route, q: '', i: 0, anchor: el }; render(); $('#pq').focus(); },
  choose(d) { const p = view.picker, x = p.flat[+d.n]; if (!x) return; edit(p.route, r => p.what === 'output' ? r.outputs.push({ device: x.v.id, level: 100, delay: 0 }) : r.sources.push(x.v)); closePicker(); },
  delSource(d) { edit(d.route, r => r.sources.splice(+d.n, 1)); $('#drawer [data-what="source"]')?.focus(); },
  delOutput(d) { edit(d.route, r => r.outputs.splice(+d.n, 1)); $('#drawer [data-what="output"]')?.focus(); },
  delTest(d) { edit(d.route, r => r.tests.splice(+d.n, 1)); $('#drawer [data-act="addTest"]')?.focus(); },
  addTest(d) { edit(d.route, r => { const o = r.outputs.find(o => o.device !== 'default' && !r.tests.some(t => t.device === o.device)); r.tests.push(o ? { kind: 'connected', flow: 'output', device: o.device, is: true } : { kind: 'default', flow: 'output', device: S.world.defaultOut, is: true }); }); afterAnswer(() => { const all = [...document.querySelectorAll('#drawer [data-in="testSubject"]')]; if (all.length < routeById(d.route)?.tests.length) return false; all.at(-1)?.focus(); }); },
  suggestTest(d) { edit(d.route, r => r.tests.push({ kind: 'connected', flow: 'output', device: d.dev, is: true })); $('#drawer [data-act="addTest"]')?.focus(); },
  suggestDelay(d) { edit(d.route, r => r.outputs.forEach(o => { if (!isBluetooth(o)) { o.delay = 150; takeOver(r, o); } })); afterAnswer(() => { const n = routeById(d.route)?.outputs.findIndex(o => !isBluetooth(o)); $(`#drawer [data-in="delay"][data-n="${n}"]`)?.focus(); }); },
  takeOver(d) { edit(d.route, r => r.only = true); afterAnswer(() => { $('#drawer [name="only"]:checked')?.focus(); }); },
  followWindows(d) { send({ type: 'followWindows', app: d.app }); },
};
const clampNum = el => Math.round(Math.min(+el.max, Math.max(+el.min, +el.value || 0)));
const inputs = {
  name(el, d) { edit(d.route, r => r.name = el.value.trim() || null, 'name'); },
  level(el, d) { if (el.value !== '') edit(d.route, r => { r.outputs[d.n].level = clampNum(el); takeOver(r, r.outputs[d.n], 'level' + d.n); }, 'level' + d.n); },
  delay(el, d) { if (el.value !== '') edit(d.route, r => { r.outputs[d.n].delay = clampNum(el); takeOver(r, r.outputs[d.n], 'delay' + d.n); }, 'delay' + d.n); },
  only(el, d) { edit(d.route, r => r.only = !!el.value); }, match(el, d) { edit(d.route, r => r.match = el.value); },
  testSubject(el, d) { const [k, flow, device] = el.value.split(':'); edit(d.route, r => r.tests[d.n] = k === 'def' ? { kind: 'default', flow, device: S.world[flow === 'output' ? 'defaultOut' : 'defaultIn'] ?? S.world[flow + 's'][0]?.id ?? 'default', is: true } : { kind: 'connected', flow, device, is: true }); },
  testIs(el, d) { edit(d.route, r => r.tests[d.n].is = !!el.value); }, testDevice(el, d) { edit(d.route, r => r.tests[d.n].device = el.value); },
  rename(el, d) { send({ type: 'renameDevice', id: d.id, name: el.value.trim() }); }, quiet(el) { send({ type: 'setQuietDevice', id: el.value || null }); },
  autostart(el) { send({ type: 'setAutostart', on: el.checked }); },
  pq(el) { view.picker.q = el.value; view.picker.i = 0; drawPicker(); },
};

document.addEventListener('click', e => {
  const el = e.target.closest('[data-act]');
  if (view.picker && !e.target.closest('#picker') && el?.dataset.act !== 'pick') closePicker(false);
  if (el?.isConnected && !el.disabled) actions[el.dataset.act](el.dataset, el);
});
document.addEventListener('input', e => { const f = inputs[e.target.dataset.in]; if (f) f(e.target, e.target.dataset); });
document.addEventListener('focusout', e => { took = null; if (e.target.matches?.('.num')) setTimeout(render); });
for (const [on, off] of [['mouseover', 'mouseout'], ['focusin', 'focusout']]) {
  $('#board').addEventListener(on, e => { const el = e.target.closest('[data-lane],.end'); if (el && (on === 'mouseover' || e.target.matches(':focus-visible'))) highlight(el); });
  $('#board').addEventListener(off, () => highlight(null));
}
document.addEventListener('keydown', e => {
  const t = e.target, typing = t.matches('input:not([type=range]):not([type=radio]):not([type=checkbox])');
  if (view.picker) {
    const step = { ArrowDown: 1, ArrowUp: -1 }[e.key];
    if (step) { view.picker.i += step; drawPicker(); $(`#po${view.picker.i}`)?.scrollIntoView({ block: 'nearest' }); e.preventDefault(); }
    else if (e.key === 'Enter') { actions.choose({ n: view.picker.i }); e.preventDefault(); }
    else if (e.key === 'Escape') { closePicker(); e.preventDefault(); }
    else if (e.key === 'Tab') { closePicker(); e.preventDefault(); }
    return;
  }
  if (e.key === 'Escape' && typing) { t.blur(); return; }
  if (e.key === 'Escape') { if (!view.shut) { view.shut = true; render(); (document.querySelector('#board [aria-current="true"], #titlebar [aria-current="true"]') ?? $('#drawer button'))?.focus(); } return; }
  if (e.altKey && e.key.toLowerCase() === 'n') { newRoute({}); e.preventDefault(); return; }
  if (e.ctrlKey && !e.shiftKey && e.key.toLowerCase() === 'z' && (!typing || t.matches('.num'))) { if (S?.canUndo) actions.undo(); e.preventDefault(); return; }
  if (e.altKey && ['ArrowUp', 'ArrowDown'].includes(e.key) && view.sel?.kind === 'route' && !t.matches('select')) { actions.move({ route: view.sel.id, by: e.key === 'ArrowUp' ? -1 : 1 }); e.preventDefault(); return; }
  if (t.matches('.num') && ['ArrowUp', 'ArrowDown'].includes(e.key)) { const s = +(t.step || 1) * (e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 10 : 1); t.value = +t.value + s; t.value = clampNum(t); t.dispatchEvent(new Event('input', { bubbles: true })); e.preventDefault(); return; }
  if (t.matches('[data-row]') && !typing) {
    const cols = ['src', 'lane', 'out'].map(k => [...document.querySelectorAll(`#board [data-row="${k}"]`)]), c = cols.findIndex(x => x.includes(t)), i = cols[c].indexOf(t);
    const go = { ArrowUp: [c, i - 1], ArrowDown: [c, i + 1], ArrowLeft: [c - 1, i], ArrowRight: [c + 1, i] }[e.key];
    if (go) { const col = cols[go[0]]; col?.[Math.max(0, Math.min(col.length - 1, go[1]))]?.focus(); e.preventDefault(); }
    if (e.key === ' ' && t.dataset.kind === 'route') { actions.toggle({ id: t.dataset.id }); e.preventDefault(); }
  }
});

function whereNow(was, r) {
  const apps = list(r.sources.filter(s => s.kind === 'app').map(s => appName(s.id)));
  return was && was.only !== r.only && apps && `${routeName(r)} is now set to play ${apps} ${r.only ? 'only on its outputs' : 'on its outputs and on the Windows default'}.`;
}
function narrate(was, now) {
  if (!was) return;
  const names = f => now.config.routes.filter(f).map(routeName), active = (s, r) => s.plan.routes[r.id]?.gate === 'active';
  const moved = kind => now.world[kind].filter(d => (was.world[kind].find(x => x.id === d.id)?.connected ?? false) !== d.connected);
  const lines = [
    said,
    ...uniq([...moved('outputs'), ...moved('inputs')].map(d => `${devName(d.id)} ${d.connected ? 'connected' : 'disconnected'}.`)),
    was.world.defaultOut !== now.world.defaultOut && `Windows default output is now ${devName(now.world.defaultOut)}.`,
    was.world.defaultIn !== now.world.defaultIn && `Windows default input is now ${devName(now.world.defaultIn)}.`,
    ...now.config.routes.map(r => whereNow(was.config.routes.find(x => x.id === r.id), r)),
    was.config.routes.length > now.config.routes.length && 'Route deleted. Undo brings it back.',
  ].filter(Boolean);
  const started = names(r => was.plan.routes[r.id] && !active(was, r) && active(now, r)), stopped = names(r => active(was, r) && !active(now, r));
  if (started.length) lines.push(`Started ${list(started)}.`);
  if (stopped.length) lines.push(`Stopped ${list(stopped)}.`);
  for (const r of now.config.routes) {
    const old = was.plan.routes[r.id] && active(was, r) ? brokenIn(r, was) : [], news = active(now, r) ? brokenIn(r).filter(x => !old.includes(x)) : [];
    if (news.length) lines.push(`${routeName(r)}: ${list(news)}.`);
  }
  said = '';
  if (lines.length) eventText = lines.join(' ');
}

function receive(msg) {
  if (msg.type === 'state') {
    if (msg.seq < sent && Date.now() - sentAt < 10000) return;
    for (const c of msg.plan.connections) Object.assign(c, { src: c.source.key, dev: c.device, by: msg.plan.connections[c.coveredBy] });
    const was = S;
    S = msg;
    narrate(was, msg);
    render();
    answerArrived();
    return;
  }
  document.querySelectorAll('.src .end').forEach(e => e.querySelector('i').style.transform = `scaleY(${loudness(msg.sources[e.dataset.id])})`);
  document.querySelectorAll('.out .end').forEach(e => e.querySelector('i').style.transform = `scaleY(${loudness(msg.outputs[e.dataset.id])})`);
}
const loudness = peak => peak > 0 ? Math.max(0, 1 + 20 * Math.log10(peak) / 54).toFixed(2) : 0;

new ResizeObserver(() => { if (S) { drawWires(); drawPicker(); } }).observe($('#board'));
send({ type: 'ready' });
