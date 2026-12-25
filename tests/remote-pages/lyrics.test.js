'use strict';
// The phone lyrics page (src/Cantibeam.App/Remote/lyrics.js) on a small stand-in for the browser: each phone picks
// its own translation and reading style, kept in its own storage.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const source = fs.readFileSync(path.join(__dirname, '..', '..', 'src', 'Cantibeam.App', 'Remote', 'lyrics.js'), 'utf8');

class ClassList {
  constructor() { this.set = new Set(); }
  add(c) { this.set.add(c); }
  remove(c) { this.set.delete(c); }
  contains(c) { return this.set.has(c); }
  toggle(c, force) {
    const on = force === undefined ? !this.set.has(c) : !!force;
    if (on) this.set.add(c); else this.set.delete(c);
    return on;
  }
}

class Element {
  constructor(id, tag = 'div') {
    this.id = id;
    this.tagName = tag;
    this.classList = new ClassList();
    this.children = [];
    this.listeners = {};
    this.attributes = {};
    this.style = { props: {}, setProperty(k, v) { this.props[k] = v; } };
    this.textContent = '';
    this.className = '';
    this.value = '';
    this.checked = false;
    this.options = [];
  }
  append(child) { this.children.push(child); }
  replaceChildren() { this.children = []; }
  addEventListener(type, fn) { (this.listeners[type] ||= []).push(fn); }
  fire(type) { for (const fn of this.listeners[type] || []) fn(); }
  setAttribute(k, v) { this.attributes[k] = v; }
  closest() { return this.parent || this; }
  add(option) { this.options.push(option); }
  remove(i) { this.options.splice(i, 1); }
}

function page(stored = {}, states = []) {
  const ids = ['slide', 'title', 'showChords', 'look', 'readingButton', 'reading', 'translationChoice', 'translationRow',
    'translationOnlyRow', 'translationOnly', 'textSize', 'highContrast', 'easyFont'];
  const els = Object.fromEntries(ids.map(id => [id, new Element(id)]));
  els.showChords.parent = new Element('chordsLabel');
  els.translationChoice.options = [{ value: '' }, { value: '-' }];
  els.reading.classList.add('hidden');
  const header = new Element('header');
  const body = new Element('body');
  const storage = new Map(Object.entries(stored));
  let pending = [...states];
  const context = {
    document: {
      body,
      getElementById: id => els[id],
      querySelector: () => header,
      createElement: tag => new Element(null, tag),
    },
    localStorage: { getItem: k => storage.has(k) ? storage.get(k) : null, setItem: (k, v) => storage.set(k, String(v)) },
    Option: function Option(text, value) { return { text, value }; },
    setTimeout: (fn) => fn,
    fetch: async () => {
      if (pending.length === 0) return new Promise(() => { }); // Waits for a change that never comes.
      const state = pending.shift();
      return { ok: true, json: async () => ({ version: 1 + states.length - pending.length, state }) };
    },
    console,
  };
  vm.createContext(context);
  vm.runInContext(source, context);
  const lines = () => els.slide.children.map(c => `${c.className}:${c.textContent}`);
  return { els, body, storage, lines, header };
}

const flush = () => new Promise(r => setImmediate(r));

const song = {
  title: 'Psalm 42', index: 0, isBlack: false, isTextHidden: false,
  translations: ['Deutsch', 'English'],
  slides: [{
    label: 'Verse 1', lines: ['Zoals het hert'], chords: [],
    translation: ['As the deer'],
    translations: { Deutsch: ['Wie der Hirsch'], English: ['As the deer'] },
  }],
};

test('a phone shows the translation the projector shows, until it picks another', async () => {
  const p = page({}, [song]);
  await flush();
  assert.deepEqual(p.lines(), ['line:Zoals het hert', 'translation:As the deer']);
  assert.deepEqual(p.els.translationChoice.options.map(o => o.value), ['', '-', 'Deutsch', 'English']);
  assert.equal(p.els.translationRow.classList.contains('hidden'), false);

  p.els.translationChoice.value = 'Deutsch';
  p.els.translationChoice.fire('change');
  assert.deepEqual(p.lines(), ['line:Zoals het hert', 'translation:Wie der Hirsch']);
  assert.equal(p.storage.get('cantibeam.translation'), 'Deutsch');

  p.els.translationOnly.checked = true;
  p.els.translationOnly.fire('change');
  assert.deepEqual(p.lines(), ['line:Wie der Hirsch']);

  p.els.translationChoice.value = '-';
  p.els.translationChoice.fire('change');
  assert.deepEqual(p.lines(), ['line:Zoals het hert']);
});

test('the choice is kept on the phone and waits for a song that has it', async () => {
  const other = { ...song, translations: ['English'], slides: [{ ...song.slides[0], translations: { English: ['As the deer'] } }] };
  const p = page({ 'cantibeam.translation': 'Deutsch', 'cantibeam.size': '1.75', 'cantibeam.contrast': '1', 'cantibeam.easyFont': '1' }, [other]);
  await flush();
  assert.deepEqual(p.lines(), ['line:Zoals het hert', 'translation:As the deer']);
  assert.equal(p.els.translationChoice.value, '');
  assert.equal(p.storage.get('cantibeam.translation'), 'Deutsch');
  assert.equal(p.body.style.props['--reader-size'], '1.75');
  assert.equal(p.body.classList.contains('contrast'), true);
  assert.equal(p.body.classList.contains('easy-read'), true);

  p.els.highContrast.checked = false;
  p.els.highContrast.fire('change');
  assert.equal(p.body.classList.contains('contrast'), false);
  assert.equal(p.storage.get('cantibeam.contrast'), '0');
  p.els.textSize.value = '9';
  p.els.textSize.fire('change');
  assert.equal(p.body.style.props['--reader-size'], '1');
});

test('a live picture is shown, with its label for screen readers, and goes when it is no longer live', async () => {
  const deck = { title: 'news.pptx', index: 0, isBlack: false, isTextHidden: false, picture: 'ab12', slides: [{ label: 'Slide 1', lines: [], chords: [], translation: [] }] };
  const p = page({}, [deck]);
  await flush();
  const shown = p.els.slide.children;
  assert.equal(shown.length, 1);
  assert.equal(shown[0].tagName, 'img');
  assert.equal(shown[0].src, '/api/picture?id=ab12');
  assert.equal(shown[0].alt, 'Slide 1');

  // Drawn again for another reason: the same element, so the picture is not fetched twice.
  p.els.textSize.value = '1.35';
  p.els.textSize.fire('change');
  assert.equal(p.els.slide.children[0], shown[0]);

  // Hide content takes a picture off the projector, so off the phones too.
  const hidden = page({}, [{ ...deck, isTextHidden: true, picture: null }]);
  await flush();
  assert.ok(!hidden.els.slide.children.some(c => c.tagName === 'img'));

  // A picture that could not be read is asked for again.
  shown[0].onerror()();
  assert.equal(shown[0].src, '/api/picture?id=ab12&try=1');

  const black = page({}, [{ ...deck, isBlack: true, picture: null }]);
  await flush();
  assert.equal(black.els.slide.children.length, 0);
});

test('the reading panel opens and closes; without translations it offers none', async () => {
  const plain = { ...song, translations: [], slides: [{ label: 'Verse 1', lines: ['One'], chords: [], translation: [] }] };
  const p = page({}, [plain]);
  await flush();
  assert.equal(p.els.translationRow.classList.contains('hidden'), true);
  assert.equal(p.els.translationOnlyRow.classList.contains('hidden'), true);
  p.els.readingButton.fire('click');
  assert.equal(p.els.reading.classList.contains('hidden'), false);
  assert.equal(p.els.readingButton.attributes['aria-expanded'], 'true');
  p.els.readingButton.fire('click');
  assert.equal(p.els.readingButton.attributes['aria-expanded'], 'false');
});
