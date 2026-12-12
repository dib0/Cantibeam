'use strict';
// Shows the live slide's text. Updates arrive by long polling /api/state.
const slideEl = document.getElementById('slide');
const titleEl = document.getElementById('title');
const chordsBox = document.getElementById('showChords');
const chordsLabel = chordsBox.closest('label');
const headerEl = document.querySelector('.lyrics header');
chordsBox.checked = localStorage.getItem('cantibeam.chords') === '1';
let last = null;
// Set in Options > Network: show the title, offer the Chords check box, the text for when nothing is live.
let page = { title: true, chords: true, idle: '' };

chordsBox.addEventListener('change', () => {
  localStorage.setItem('cantibeam.chords', chordsBox.checked ? '1' : '0');
  render(last);
});

function div(cls, text) {
  const el = document.createElement('div');
  el.className = cls;
  el.textContent = text;
  el.dir = 'auto'; // Arabic and Hebrew lines read from the right.
  return el;
}

function showIdle() {
  if (!page.idle) return;
  slideEl.classList.add('idle');
  for (const line of (page.idle || '').split('\n')) slideEl.append(div('line', line));
}

function render(state) {
  last = state;
  slideEl.replaceChildren();
  slideEl.classList.remove('idle');
  titleEl.classList.toggle('hidden', page.title === false);
  chordsLabel.classList.toggle('hidden', page.chords === false);
  headerEl.classList.toggle('hidden', page.title === false && page.chords === false);
  const slide = state && state.slides && state.index >= 0 ? state.slides[state.index] : null;
  const shown = slide && !state.isBlack && !state.isTextHidden;
  titleEl.textContent = shown ? state.title || '' : '';
  titleEl.dir = 'auto';
  if (!shown) {
    showIdle();
    return;
  }

  const chords = slide.chords || [];
  // Without the check box (Options) chords are never shown, so the translation always is, line by line.
  const withChords = page.chords !== false && chordsBox.checked && chords.some(c => c && c.trim());
  if (withChords) {
    // Chords sit above their lyric line in columns, so this block uses a fixed-width font.
    const block = document.createElement('div');
    block.className = 'block';
    slide.lines.forEach((line, i) => {
      if (chords[i] && chords[i].trim()) block.append(div('chords', chords[i]));
      block.append(div('mono', line));
    });
    slideEl.append(block);
  } else {
    // Each lyric line with its translated line under it, as on the projector.
    const translation = slide.translation || [];
    const count = Math.max(slide.lines.length, translation.length);
    for (let i = 0; i < count; i++) {
      if (i < slide.lines.length) slideEl.append(div('line', slide.lines[i]));
      if (translation[i] && translation[i].trim()) slideEl.append(div('translation', translation[i]));
    }
    return;
  }
  for (const line of slide.translation || []) slideEl.append(div('translation', line));
}

const sleep = ms => new Promise(r => setTimeout(r, ms));
// The font and colours (Options > Network) are loaded again when they change in Cantibeam.
const lookEl = document.getElementById('look');
let look = null;
function updateLook(next) {
  if (next === undefined || next === look) return;
  if (look !== null) lookEl.href = '/lyrics-look.css?v=' + next;
  look = next;
}

(async function poll() {
  let version = 0;
  for (;;) {
    try {
      const response = await fetch('/api/state?v=' + version, { cache: 'no-store' });
      if (!response.ok) { await sleep(2000); continue; }
      const data = await response.json();
      updateLook(data.look);
      if (data.version !== version) {
        version = data.version;
        if (data.page) page = data.page;
        render(data.state);
      }
    } catch {
      await sleep(2000);
    }
  }
})();
