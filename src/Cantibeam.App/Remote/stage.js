'use strict';
// The stage view on a phone or tablet: the live slide, what comes next, the clock, the timers and the
// message from the operator. Updates arrive by long polling /api/state; the timers count here, on the
// server's time (from the Date header), so the phone's own clock being off does not matter.
const $ = id => document.getElementById(id);
const chordsBox = $('showChords');
chordsBox.checked = localStorage.getItem('cantibeam.stage.chords') === '1';
let last = null;
let offset = 0; // server time minus this device's time, in ms

chordsBox.addEventListener('change', () => {
  localStorage.setItem('cantibeam.stage.chords', chordsBox.checked ? '1' : '0');
  render(last);
});

function div(cls, text) {
  const el = document.createElement('div');
  el.className = cls;
  el.textContent = text;
  el.dir = 'auto';
  return el;
}

function lines(target, slide) {
  target.replaceChildren();
  if (!slide) return;
  const chords = slide.chords || [];
  const withChords = chordsBox.checked && chords.some(c => c && c.trim());
  if (withChords) {
    const block = div('block', '');
    slide.lines.forEach((line, i) => {
      if (chords[i] && chords[i].trim()) block.append(div('chords', chords[i]));
      block.append(div('mono', line));
    });
    target.append(block);
  } else {
    // Each lyric line with its translated line under it, as on the projector.
    const translation = slide.translation || [];
    const count = Math.max(slide.lines.length, translation.length);
    for (let i = 0; i < count; i++) {
      if (i < slide.lines.length) target.append(div('line', slide.lines[i]));
      if (translation[i] && translation[i].trim()) target.append(div('translation', translation[i]));
    }
    return;
  }
  for (const line of slide.translation || []) target.append(div('translation', line));
}

function render(state) {
  last = state;
  const stage = (state && state.stage) || {};
  // The layout and text size chosen in Cantibeam (Options > Display).
  const layout = stage.layout || 'lyrics';
  document.body.dataset.layout = layout;
  document.body.style.setProperty('--stage-scale', String((stage.textPercent || 100) / 100));
  const message = $('message');
  message.textContent = stage.message || '';
  message.dir = 'auto';
  message.classList.toggle('hidden', !stage.message);

  const slides = (state && state.slides) || [];
  const index = state ? state.index : -1;
  const slide = index >= 0 ? slides[index] : null;
  $('title').textContent = (state && state.title) || '';
  $('title').dir = 'auto';
  lines($('slide'), slide);

  // Next: the next slide, or on the last slide the next item in the schedule.
  const nextEl = $('next');
  let next = null;
  if (slide && index + 1 < slides.length) {
    const following = slides[index + 1];
    // Only the next slide's first line, unless the layout shows the whole slide.
    lines(nextEl, layout === 'next' ? following : { ...following, lines: following.lines.slice(0, 1), chords: (following.chords || []).slice(0, 1), translation: [] });
    next = true;
  } else {
    nextEl.replaceChildren();
    const schedule = (state && state.schedule) || [];
    const following = state && state.liveItem >= 0 ? schedule[state.liveItem + 1] : null;
    if (following) { nextEl.append(div('line', following.title)); next = true; }
  }
  $('nextLabel').classList.toggle('hidden', !next);
  tick();
}

function duration(ms) {
  let s = Math.max(0, Math.floor(ms / 1000));
  const h = Math.floor(s / 3600); s -= h * 3600;
  const m = Math.floor(s / 60); s -= m * 60;
  const two = n => String(n).padStart(2, '0');
  return h > 0 ? `${h}:${two(m)}:${two(s)}` : `${m}:${two(s)}`;
}

function tick() {
  const stage = (last && last.stage) || {};
  const now = new Date(Date.now() + offset);
  const clock = $('clock');
  clock.textContent = stage.showClock === false ? '' : now.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  const timers = stage.showTimers !== false;
  $('item').textContent = timers && stage.itemStartedAt ? duration(now - new Date(stage.itemStartedAt)) : '';
  $('service').textContent = timers && stage.serviceStartedAt ? duration(now - new Date(stage.serviceStartedAt)) : '';
}
setInterval(tick, 1000);

// Keep the screen on while the page is open, where the browser allows it.
async function stayAwake() {
  try { if (navigator.wakeLock && document.visibilityState === 'visible') await navigator.wakeLock.request('screen'); } catch { /* not allowed */ }
}
document.addEventListener('visibilitychange', stayAwake);
stayAwake();

const sleep = ms => new Promise(r => setTimeout(r, ms));
(async function poll() {
  let version = 0;
  for (;;) {
    try {
      const response = await fetch('/api/state?v=' + version, { cache: 'no-store' });
      if (!response.ok) { $('offline').classList.remove('hidden'); await sleep(2000); continue; }
      const date = Date.parse(response.headers.get('Date') || '');
      if (!Number.isNaN(date)) offset = date - Date.now();
      const data = await response.json();
      $('offline').classList.add('hidden');
      if (data.version !== version) { version = data.version; render(data.state); }
    } catch {
      $('offline').classList.remove('hidden');
      await sleep(2000);
    }
  }
})();
