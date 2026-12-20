'use strict';
// Shows the live slide's text. Updates arrive by long polling /api/state.
const slideEl = document.getElementById('slide');
const titleEl = document.getElementById('title');
const chordsBox = document.getElementById('showChords');
const chordsLabel = chordsBox.closest('label');
const headerEl = document.querySelector('.lyrics header');
chordsBox.checked = localStorage.getItem('cantibeam.chords') === '1';
let last = null;

// This phone's own language and reading style, kept in its browser: a translation of the song (or none, or the one
// the projector shows), only the translation, a larger text, high contrast and an easy-to-read font.
const readingButton = document.getElementById('readingButton');
const readingEl = document.getElementById('reading');
const translationChoice = document.getElementById('translationChoice');
const translationRow = document.getElementById('translationRow');
const translationOnlyRow = document.getElementById('translationOnlyRow');
const translationOnlyBox = document.getElementById('translationOnly');
const textSize = document.getElementById('textSize');
const contrastBox = document.getElementById('highContrast');
const easyFontBox = document.getElementById('easyFont');
const prefs = {
  translation: localStorage.getItem('cantibeam.translation') || '',
  translationOnly: localStorage.getItem('cantibeam.translationOnly') === '1',
  size: localStorage.getItem('cantibeam.size') || '1',
  contrast: localStorage.getItem('cantibeam.contrast') === '1',
  easyFont: localStorage.getItem('cantibeam.easyFont') === '1',
};
let translationNames = [];

function applyStyle() {
  translationOnlyBox.checked = prefs.translationOnly;
  textSize.value = ['1', '1.35', '1.75'].includes(prefs.size) ? prefs.size : '1';
  contrastBox.checked = prefs.contrast;
  easyFontBox.checked = prefs.easyFont;
  document.body.style.setProperty('--reader-size', textSize.value);
  document.body.classList.toggle('contrast', prefs.contrast);
  document.body.classList.toggle('easy-read', prefs.easyFont);
}

function save(key, value) {
  prefs[key] = value;
  localStorage.setItem('cantibeam.' + key, value === true ? '1' : value === false ? '0' : value);
  applyStyle();
  render(last);
}

// The translations of the live song to choose from; a choice the song lacks is kept for the next song that has it.
function updateTranslations(names) {
  names = Array.isArray(names) ? names : [];
  if (names.join('\n') !== translationNames.join('\n')) {
    translationNames = names;
    while (translationChoice.options.length > 2) translationChoice.remove(2);
    for (const name of names) translationChoice.add(new Option(name, name));
  }
  translationChoice.value = prefs.translation === '-' || names.includes(prefs.translation) ? prefs.translation : '';
}

readingButton.addEventListener('click', () => {
  const open = readingEl.classList.toggle('hidden') === false;
  readingButton.setAttribute('aria-expanded', open ? 'true' : 'false');
});
translationChoice.addEventListener('change', () => save('translation', translationChoice.value));
translationOnlyBox.addEventListener('change', () => save('translationOnly', translationOnlyBox.checked));
textSize.addEventListener('change', () => save('size', textSize.value));
contrastBox.addEventListener('change', () => save('contrast', contrastBox.checked));
easyFontBox.addEventListener('change', () => save('easyFont', easyFontBox.checked));
applyStyle();

// The translated lines this phone shows under a slide.
function translationOf(slide) {
  if (prefs.translation === '-') return [];
  const chosen = slide.translations && slide.translations[prefs.translation];
  return prefs.translation && chosen ? chosen : slide.translation || [];
}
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

// A live picture or presentation slide. The same element is used again while it stays live, so it does not flicker.
let picture = null;
let pictureId = null;
function pictureOf(id, label) {
  if (id !== pictureId) {
    picture = document.createElement('img');
    picture.className = 'picture';
    const address = '/api/picture?id=' + encodeURIComponent(id);
    const img = picture;
    let tries = 0;
    // The file can be away for a moment, or the network: try again while the picture is live.
    img.onerror = () => setTimeout(() => { if (img === picture) img.src = address + '&try=' + ++tries; }, 3000);
    img.src = address;
    pictureId = id;
  }
  picture.alt = label || '';
  return picture;
}

function render(state) {
  last = state;
  slideEl.replaceChildren();
  slideEl.classList.remove('idle');
  titleEl.classList.toggle('hidden', page.title === false);
  chordsLabel.classList.toggle('hidden', page.chords === false);
  headerEl.classList.toggle('bare', page.title === false && page.chords === false);
  updateTranslations(state && state.translations);
  translationRow.classList.toggle('hidden', translationNames.length === 0);
  const slide = state && state.slides && state.index >= 0 ? state.slides[state.index] : null;
  // Hide text hides words, not pictures: those stay on the projector too.
  const shown = slide && !state.isBlack && (!state.isTextHidden || state.picture);
  titleEl.textContent = shown ? state.title || '' : '';
  titleEl.dir = 'auto';
  if (!shown) {
    showIdle();
    return;
  }

  if (state.picture) slideEl.append(pictureOf(state.picture, slide.label));
  const chords = slide.chords || [];
  const translation = translationOf(slide);
  translationOnlyRow.classList.toggle('hidden', translationNames.length === 0 && !(slide.translation || []).length);
  if (prefs.translationOnly && translation.some(l => l && l.trim())) {
    // Only the language this phone reads, as the main text.
    for (const line of translation) slideEl.append(div('line', line));
    return;
  }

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
    const count = Math.max(slide.lines.length, translation.length);
    for (let i = 0; i < count; i++) {
      if (i < slide.lines.length) slideEl.append(div('line', slide.lines[i]));
      if (translation[i] && translation[i].trim()) slideEl.append(div('translation', translation[i]));
    }
    return;
  }
  for (const line of translation) slideEl.append(div('translation', line));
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
