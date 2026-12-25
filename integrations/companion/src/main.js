// Bitfocus Companion module for Cantibeam: actions for the live screen, feedbacks and variables that follow it,
// and ready-made buttons.
'use strict';

const { InstanceBase, InstanceStatus, runEntrypoint, combineRgb } = require('@companion-module/base');
const { request, variablesFor, feedbackOn, CantibeamError } = require('./api.js');

const WHITE = combineRgb(255, 255, 255);
const DARK = combineRgb(40, 44, 52);
const RED = combineRgb(176, 0, 32);
const ORANGE = combineRgb(196, 120, 0);
const BLUE = combineRgb(30, 90, 200);
const GREEN = combineRgb(30, 127, 60);

class CantibeamInstance extends InstanceBase {
  async init(config) {
    this.config = config;
    this.state = null;
    this.version = 0;
    this.running = true;
    this.setActionDefinitions(this.actions());
    this.setFeedbackDefinitions(this.feedbacks());
    this.setVariableDefinitions(VARIABLES);
    this.setPresetDefinitions(presets());
    this.follow();
  }

  async destroy() {
    this.running = false;
    this.generation = (this.generation ?? 0) + 1;
  }

  async configUpdated(config) {
    this.config = config;
    this.version = 0;
    this.follow();
  }

  getConfigFields() {
    return [
      { type: 'static-text', id: 'info', width: 12, label: 'Cantibeam',
        value: 'In Cantibeam, Options > Network: turn on the lyrics page and remote control, tick "Let the Stream Deck plugin, Bitfocus Companion and other tools control the live screen with a token" and press Copy next to the token.' },
      { type: 'textinput', id: 'host', label: 'Address of the Cantibeam computer', width: 8, default: '' },
      { type: 'number', id: 'port', label: 'Remote control port', width: 4, min: 1, max: 65535, default: 1113 },
      { type: 'checkbox', id: 'https', label: 'Encrypted (HTTPS), as in Cantibeam', width: 4, default: true },
      { type: 'textinput', id: 'token', label: 'Control token', width: 8, default: '' },
      { type: 'textinput', id: 'fingerprint', label: 'Certificate fingerprint (SHA-256)', width: 12, default: '',
        tooltip: 'Filled in on the first connection; it should match the fingerprint in Cantibeam, Options > Network. Empty it after making a new certificate in Cantibeam.' },
    ];
  }

  options() {
    return { onFingerprint: fingerprint => this.saveConfig({ ...this.config, fingerprint }) };
  }

  /** Follows the live state: Cantibeam answers a request as soon as something changes. */
  async follow() {
    const generation = (this.generation = (this.generation ?? 0) + 1);
    this.updateStatus(InstanceStatus.Connecting);
    while (this.running && generation === this.generation) {
      try {
        const answer = await request(this.config, 'GET', `/api/v1/state${this.version ? `?v=${this.version}` : ''}`, undefined, this.options());
        if (generation !== this.generation) return;
        this.updateStatus(InstanceStatus.Ok);
        if (answer && answer.version !== this.version) {
          this.version = answer.version;
          this.state = answer.state;
          this.setVariableValues(variablesFor(this.state));
          this.checkFeedbacks('black', 'hidden', 'logo', 'background_hidden', 'notices_hidden', 'item_live', 'message_shown', 'captions', 'stopwatch_running', 'transposed');
        }
      } catch (error) {
        if (generation !== this.generation) return;
        const reason = error instanceof CantibeamError ? error.reason : 'unreachable';
        this.updateStatus(reason === 'address' || reason === 'token' || reason === 'certificate' ? InstanceStatus.BadConfig : InstanceStatus.ConnectionFailure, error.message);
        this.version = 0;
        await new Promise(resolve => setTimeout(resolve, 3000));
      }
    }
  }

  async run(command) {
    try {
      await request(this.config, 'POST', '/api/v1/command', command, { ...this.options(), timeoutMs: 5000 });
    } catch (error) {
      this.log('warn', `${command.action}: ${error.message}`);
    }
  }

  actions() {
    const simple = (name, action, description) => ({ name, description, options: [], callback: () => this.run({ action }) });
    return {
      next: simple('Next slide', 'next', 'The next slide of the live item.'),
      previous: simple('Previous slide', 'previous', 'The previous slide of the live item.'),
      next_item: simple('Next item', 'next-item', 'Puts the item after the live one live.'),
      previous_item: simple('Previous item', 'previous-item', 'Puts the item before the live one live.'),
      black: simple('Black screen on or off', 'black'),
      hide: simple('Hide content on or off', 'hide', 'Only the background shows.'),
      background: simple('Hide background on or off', 'background', 'The text stays, on black.'),
      notices: simple('Hide notices on or off', 'notices', 'The scrolling notices leave the projector but stay in the list.'),
      logo: simple('Logo on or off', 'logo'),
      clear: simple('Clear the live screen', 'clear'),
      clear_message: simple('Clear stage message', 'clear-message'),
      captions: simple('Live captions on or off', 'captions', 'Cantibeam needs a speech recognition service for this (Options, AI).'),
      stopwatch: simple('Start or pause the stopwatch', 'stopwatch', 'The count-up stopwatch on the stage view.'),
      stopwatch_reset: simple('Reset the stopwatch', 'stopwatch-reset', 'Back to 0:00.'),
      stopwatch_restart: simple('Start the stopwatch from 0:00', 'stopwatch-restart'),
      music: simple('Background music on or off', 'music'),
      music_stop: simple('Stop the background music', 'music-stop'),
      music_next: simple('Next file of the background music', 'music-next'),
      transpose_up: simple('Chords a semitone up', 'transpose-up', 'On the stage view and the phone pages; the song is not changed.'),
      transpose_down: simple('Chords a semitone down', 'transpose-down', 'On the stage view and the phone pages; the song is not changed.'),
      transpose_reset: simple('Chords as written', 'transpose-reset'),
      slide: {
        name: 'Go to slide',
        options: [{ type: 'number', id: 'slide', label: 'Slide (from 1)', default: 1, min: 1, max: 999 }],
        callback: action => this.run({ action: 'slide', index: Number(action.options.slide) - 1 }),
      },
      item: {
        name: 'Go to item',
        options: [{ type: 'number', id: 'item', label: 'Item in the schedule (from 1)', default: 1, min: 1, max: 999 }],
        callback: action => this.run({ action: 'item', index: Number(action.options.item) - 1 }),
      },
      section: {
        name: 'Go to section of the live song',
        options: [{ type: 'textinput', id: 'section', label: 'Section, such as C, V2 or B', default: 'C' }],
        callback: action => {
          const text = String(action.options.section ?? '').trim();
          if (text) return this.run({ action: 'section', text });
        },
      },
      music_play: {
        name: 'Play a music list',
        options: [{ type: 'textinput', id: 'list', label: 'Name of the list of background music', default: '' }],
        callback: action => {
          const text = String(action.options.list ?? '').trim();
          if (text) return this.run({ action: 'music-play', text });
        },
      },
      signal: {
        name: 'Send a signal',
        options: [{ type: 'textinput', id: 'signal', label: 'Name of the signal, as in Cantibeam under Options, Signals', default: '' }],
        callback: action => {
          const text = String(action.options.signal ?? '').trim();
          if (text) return this.run({ action: 'signal', text });
        },
      },
      message: {
        name: 'Stage message',
        options: [{ type: 'textinput', id: 'message', label: 'Message for the stage view', default: '', useVariables: true }],
        callback: async (action, context) => {
          const text = (await context.parseVariablesInString(String(action.options.message ?? ''))).trim().slice(0, 200);
          if (text) await this.run({ action: 'message', text });
        },
      },
    };
  }

  feedbacks() {
    const boolean = (name, bgcolor, options = []) => ({
      type: 'boolean', name, defaultStyle: { bgcolor, color: WHITE }, options,
    });
    const on = id => feedback => feedbackOn(id, feedback.options, this.state);
    return {
      black: { ...boolean('Black screen is on', RED), callback: on('black') },
      hidden: { ...boolean('Content is hidden', ORANGE), callback: on('hidden') },
      logo: { ...boolean('Logo is showing', BLUE), callback: on('logo') },
      background_hidden: { ...boolean('Background is hidden', ORANGE), callback: on('background_hidden') },
      notices_hidden: { ...boolean('Notices are hidden', ORANGE), callback: on('notices_hidden') },
      item_live: {
        ...boolean('Item is live', GREEN, [{ type: 'number', id: 'item', label: 'Item in the schedule (from 1)', default: 1, min: 1, max: 999 }]),
        callback: on('item_live'),
      },
      message_shown: { ...boolean('A stage message is showing', ORANGE), callback: on('message_shown') },
      captions: { ...boolean('Live captions are on', GREEN), callback: on('captions') },
      stopwatch_running: { ...boolean('The stopwatch is running', GREEN), callback: on('stopwatch_running') },
      transposed: { ...boolean('The chords are moved', ORANGE), callback: on('transposed') },
    };
  }
}

const VARIABLES = [
  { variableId: 'title', name: 'Title of the live item' },
  { variableId: 'slide', name: 'Live slide number' },
  { variableId: 'slides', name: 'Number of slides in the live item' },
  { variableId: 'section', name: 'Section of the live slide' },
  { variableId: 'item', name: 'Number of the live item in the schedule (0 when nothing is live)' },
  { variableId: 'item_title', name: 'Title of the live item in the schedule' },
  { variableId: 'next_item_title', name: 'Title of the next item' },
  { variableId: 'items', name: 'Number of items in the schedule' },
  { variableId: 'message', name: 'Stage message' },
  { variableId: 'black', name: 'Black screen is on' },
  { variableId: 'text_hidden', name: 'Content is hidden' },
  { variableId: 'logo', name: 'Logo is showing' },
  { variableId: 'background_hidden', name: 'Background is hidden' },
  { variableId: 'notices_hidden', name: 'Notices are hidden' },
  { variableId: 'captions', name: 'Live captions are on' },
  { variableId: 'stopwatch', name: 'Stopwatch time' },
  { variableId: 'stopwatch_running', name: 'The stopwatch is running' },
  { variableId: 'transpose', name: 'How far the chords are moved (+2, -1; empty as written)' },
];

function presets() {
  const button = (category, name, text, actionId, options = {}, feedbacks = []) => ({
    type: 'button', category, name,
    style: { text, size: 'auto', color: WHITE, bgcolor: DARK },
    steps: [{ down: [{ actionId, options }], up: [] }],
    feedbacks,
  });
  const result = {
    previous: button('Slides', 'Previous slide', '◀\\nPrevious', 'previous'),
    next: button('Slides', 'Next slide', '▶\\nNext', 'next'),
    previous_item: button('Items', 'Previous item', '⏮\\nPrevious item', 'previous_item'),
    next_item: button('Items', 'Next item', '⏭\\nNext item', 'next_item'),
    black: button('Screen', 'Black screen', 'Black', 'black', {}, [{ feedbackId: 'black', options: {}, style: { bgcolor: RED, color: WHITE } }]),
    hide: button('Screen', 'Hide content', 'Hide content', 'hide', {}, [{ feedbackId: 'hidden', options: {}, style: { bgcolor: ORANGE, color: WHITE } }]),
    logo: button('Screen', 'Logo', 'Logo', 'logo', {}, [{ feedbackId: 'logo', options: {}, style: { bgcolor: BLUE, color: WHITE } }]),
    background: button('Screen', 'Hide background', 'Hide back-ground', 'background', {}, [{ feedbackId: 'background_hidden', options: {}, style: { bgcolor: ORANGE, color: WHITE } }]),
    notices: button('Screen', 'Hide notices', 'Hide notices', 'notices', {}, [{ feedbackId: 'notices_hidden', options: {}, style: { bgcolor: ORANGE, color: WHITE } }]),
    clear: button('Screen', 'Clear', 'Clear', 'clear'),
    live_title: { type: 'button', category: 'Screen', name: 'Live title and slide',
      style: { text: '$(cantibeam:title)\\n$(cantibeam:slide)/$(cantibeam:slides)', size: 'auto', color: WHITE, bgcolor: combineRgb(0, 0, 0) },
      steps: [{ down: [], up: [] }], feedbacks: [] },
    message: button('Stage', 'Stage message', 'Message', 'message', { message: 'Please wrap up' },
      [{ feedbackId: 'message_shown', options: {}, style: { bgcolor: ORANGE, color: WHITE } }]),
    clear_message: button('Stage', 'Clear stage message', 'Clear message', 'clear_message'),
    captions: button('Screen', 'Live captions', 'Captions', 'captions', {}, [{ feedbackId: 'captions', options: {}, style: { bgcolor: GREEN, color: WHITE } }]),
    stopwatch: button('Stage', 'Stopwatch', 'Stopwatch\\n$(cantibeam:stopwatch)', 'stopwatch', {},
      [{ feedbackId: 'stopwatch_running', options: {}, style: { bgcolor: GREEN, color: WHITE } }]),
    stopwatch_reset: button('Stage', 'Reset the stopwatch', 'Reset stopwatch', 'stopwatch_reset'),
    transpose_down: button('Chords', 'Chords a semitone down', '♭ −1', 'transpose_down'),
    transpose_up: button('Chords', 'Chords a semitone up', '♯ +1', 'transpose_up'),
    transpose_reset: button('Chords', 'Chords as written', 'As written\\n$(cantibeam:transpose)', 'transpose_reset', {},
      [{ feedbackId: 'transposed', options: {}, style: { bgcolor: ORANGE, color: WHITE } }]),
  };
  for (const section of ['V1', 'V2', 'V3', 'C', 'B']) {
    result[`section_${section}`] = button('Sections', `Section ${section}`, section, 'section', { section });
  }
  for (let item = 1; item <= 8; item++) {
    result[`item_${item}`] = button('Items', `Item ${item}`, `${item}`, 'item', { item },
      [{ feedbackId: 'item_live', options: { item }, style: { bgcolor: GREEN, color: WHITE } }]);
  }
  return result;
}

runEntrypoint(CantibeamInstance, []);

module.exports = { CantibeamInstance, presets, VARIABLES };
