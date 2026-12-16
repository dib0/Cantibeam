'use strict';
// The remote control: signs in with the password, then sends commands and follows the live state.
const $ = id => document.getElementById(id);
const headers = { 'Content-Type': 'application/json', 'X-Cantibeam': '1' };
let polling = false;

async function command(action, index = -1) {
  const response = await fetch('/api/command', { method: 'POST', headers, body: JSON.stringify({ action, index }) });
  if (response.status === 403) showLogin();
}

function showLogin(noPassword) {
  $('controls').classList.add('hidden');
  $('login').classList.remove('hidden');
  $('noPassword').classList.toggle('hidden', !noPassword);
  $('password').disabled = !!noPassword;
  if (!noPassword) $('password').focus();
}

function showControls() {
  $('login').classList.add('hidden');
  $('controls').classList.remove('hidden');
  if (!polling) { polling = true; poll(); }
}

function entry(label, text, live, onClick) {
  const button = document.createElement('button');
  if (live) button.className = 'live';
  const l = document.createElement('span');
  l.className = 'label';
  l.textContent = label;
  const t = document.createElement('span');
  t.className = 'text';
  t.textContent = text;
  t.dir = 'auto';
  button.append(l, t);
  button.addEventListener('click', onClick);
  return button;
}

function render(state) {
  $('black').classList.toggle('on', !!state.isBlack);
  $('hide').classList.toggle('on', !!state.isTextHidden);
  $('logo').classList.toggle('on', !!state.isLogoShown);
  $('background').classList.toggle('on', !!state.isBackgroundHidden);
  $('notices').classList.toggle('on', !!state.areNoticesHidden);
  $('liveTitle').textContent = state.title ? document.body.dataset.live.replace('{0}', state.title) : document.body.dataset.nothingLive;
  $('slides').replaceChildren(...(state.slides || []).map((slide, i) =>
    entry(slide.label, slide.lines.join('\n'), i === state.index, () => command('slide', i))));
  $('schedule').replaceChildren(...(state.schedule || []).map((item, i) =>
    entry(item.kind, item.title, i === state.liveItem, () => command('item', i))));
  const live = $('slides').querySelector('.live');
  if (live && document.activeElement?.closest?.('#slides') == null) live.scrollIntoView({ block: 'nearest' });
}

const sleep = ms => new Promise(r => setTimeout(r, ms));
async function poll() {
  let version = 0;
  for (;;) {
    try {
      const response = await fetch('/api/state?v=' + version, { cache: 'no-store' });
      if (!response.ok) { await sleep(2000); continue; }
      const data = await response.json();
      if (data.version !== version) { version = data.version; render(data.state); }
    } catch {
      await sleep(2000);
    }
  }
}

$('previous').addEventListener('click', () => command('previous'));
$('next').addEventListener('click', () => command('next'));
$('black').addEventListener('click', () => command('black'));
$('hide').addEventListener('click', () => command('hide'));
$('logo').addEventListener('click', () => command('logo'));
$('background').addEventListener('click', () => command('background'));
$('notices').addEventListener('click', () => command('notices'));
$('clear').addEventListener('click', () => command('clear'));
document.addEventListener('keydown', e => {
  if (e.target instanceof HTMLInputElement) return;
  if (e.key === 'ArrowRight' || e.key === 'PageDown' || e.key === ' ') { e.preventDefault(); command('next'); }
  if (e.key === 'ArrowLeft' || e.key === 'PageUp') { e.preventDefault(); command('previous'); }
});

$('login').addEventListener('submit', async e => {
  e.preventDefault();
  $('loginError').textContent = '';
  const response = await fetch('/api/login', { method: 'POST', headers, body: JSON.stringify({ password: $('password').value }) });
  if (response.ok) { $('password').value = ''; showControls(); return; }
  const body = await response.json().catch(() => ({}));
  $('loginError').textContent = body.error || document.body.dataset.signInFailed;
});

(async () => {
  const session = await (await fetch('/api/session', { cache: 'no-store' })).json();
  if (session.signedIn) showControls(); else showLogin(!session.passwordSet);
})();
