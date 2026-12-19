'use strict';
// Run with: npm test (in integrations/companion)
const test = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const https = require('node:https');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const api = require('../src/api.js');

// A stand-in for Companion's side of @companion-module/base, so the module runs without Companion.
const recorded = { status: [], variables: [], checked: [], saved: [], logs: [] };
class FakeBase {
  setActionDefinitions(a) { this.actionDefs = a; }
  setFeedbackDefinitions(f) { this.feedbackDefs = f; }
  setVariableDefinitions(v) { this.variableDefs = v; }
  setPresetDefinitions(p) { this.presetDefs = p; }
  setVariableValues(v) { recorded.variables.push(v); }
  checkFeedbacks(...ids) { recorded.checked.push(ids); }
  updateStatus(status, message) { recorded.status.push([status, message]); }
  saveConfig(config) { recorded.saved.push(config); this.config = config; }
  log(level, message) { recorded.logs.push([level, message]); }
}
const basePath = require.resolve('@companion-module/base');
require.cache[basePath] = {
  id: basePath, filename: basePath, loaded: true,
  exports: {
    InstanceBase: FakeBase,
    InstanceStatus: { Ok: 'ok', Connecting: 'connecting', BadConfig: 'bad_config', ConnectionFailure: 'connection_failure' },
    runEntrypoint: () => {},
    combineRgb: (r, g, b) => (r << 16) | (g << 8) | b,
  },
};
const { CantibeamInstance, presets, VARIABLES } = require('../src/main.js');

const STATE = { title: 'Psalm 42', index: 1, isBlack: true, isTextHidden: false, isLogoShown: false, isBackgroundHidden: false, areNoticesHidden: true, liveItem: 0,
  slides: [{ label: 'Verse 1' }, { label: 'Chorus' }], schedule: [{ title: 'Psalm 42' }, { title: 'Notices' }], stage: { message: 'Wrap up' } };

function cantibeam(seen, { secure = false } = {}) {
  const handler = (req, res) => {
    let body = '';
    req.on('data', c => (body += c));
    req.on('end', () => {
      seen.push({ url: req.url, body, auth: req.headers.authorization });
      if (req.headers.authorization !== 'Bearer good') { res.writeHead(401).end(); return; }
      if (req.url === '/api/v1/command') { res.writeHead(204).end(); return; }
      if (req.url.startsWith('/api/v1/state')) {
        const answer = () => res.writeHead(200).end(JSON.stringify({ version: 7, state: STATE }));
        if (req.url.includes('?v=')) setTimeout(answer, 2000); else answer();
        return;
      }
      res.writeHead(404).end();
    });
  };
  let server;
  if (secure) {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'cb-'));
    execFileSync('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-subj', '/CN=Cantibeam', '-days', '1',
      '-keyout', path.join(dir, 'k.pem'), '-out', path.join(dir, 'c.pem')], { stdio: 'ignore' });
    server = https.createServer({ key: fs.readFileSync(path.join(dir, 'k.pem')), cert: fs.readFileSync(path.join(dir, 'c.pem')) }, handler);
  } else {
    server = http.createServer(handler);
  }
  return new Promise(resolve => server.listen(0, '127.0.0.1', () => resolve(server)));
}

const until = async check => {
  for (let i = 0; i < 100 && !check(); i++) await new Promise(r => setTimeout(r, 30));
  assert.ok(check());
};

test('variables and feedbacks follow the live state', () => {
  assert.deepEqual(api.variablesFor(STATE), { title: 'Psalm 42', slide: 2, slides: 2, section: 'Chorus', item: 1, item_title: 'Psalm 42',
    next_item_title: 'Notices', items: 2, message: 'Wrap up', black: true, text_hidden: false, logo: false, background_hidden: false, notices_hidden: true,
    captions: false, stopwatch: '', stopwatch_running: false, transpose: '' });
  assert.deepEqual(api.variablesFor(null), { title: '', slide: 0, slides: 0, section: '', item: 0, item_title: '', next_item_title: '',
    items: 0, message: '', black: false, text_hidden: false, logo: false, background_hidden: false, notices_hidden: false,
    captions: false, stopwatch: '', stopwatch_running: false, transpose: '' });
  const stage = { areCaptionsOn: true, stage: { stopwatch: '3:07', isStopwatchRunning: true, transpose: -1 } };
  assert.deepEqual([api.variablesFor(stage).captions, api.variablesFor(stage).stopwatch, api.variablesFor(stage).transpose], [true, '3:07', '-1']);
  assert.equal(api.variablesFor({ stage: { transpose: 2 } }).transpose, '+2');
  assert.equal(api.feedbackOn('captions', {}, stage), true);
  assert.equal(api.feedbackOn('stopwatch_running', {}, stage), true);
  assert.equal(api.feedbackOn('transposed', {}, stage), true);
  assert.equal(api.feedbackOn('transposed', {}, { stage: { transpose: 0 } }), false);
  assert.equal(api.variablesFor({ liveItem: -1, schedule: [{ title: 'First' }] }).next_item_title, 'First');
  assert.equal(api.feedbackOn('black', {}, STATE), true);
  assert.equal(api.feedbackOn('hidden', {}, STATE), false);
  assert.equal(api.feedbackOn('logo', {}, STATE), false);
  assert.equal(api.feedbackOn('background_hidden', {}, STATE), false);
  assert.equal(api.feedbackOn('notices_hidden', {}, STATE), true);
  assert.equal(api.feedbackOn('item_live', { item: 1 }, STATE), true);
  assert.equal(api.feedbackOn('item_live', { item: 2 }, STATE), false);
  assert.equal(api.feedbackOn('item_live', { item: 0 }, { liveItem: -1 }), false);
  assert.equal(api.feedbackOn('message_shown', {}, STATE), true);
  assert.equal(api.feedbackOn('unknown', {}, STATE), false);
});

test('requests report why they failed', async () => {
  const seen = [];
  const server = await cantibeam(seen);
  const config = { host: '127.0.0.1', port: server.address().port, https: false, token: 'good' };
  try {
    assert.equal((await api.request(config, 'GET', '/api/v1/state')).version, 7);
    await assert.rejects(api.request({ ...config, token: 'bad' }, 'GET', '/api/v1/state'), e => e.reason === 'token');
    await assert.rejects(api.request(config, 'GET', '/other'), e => e.reason === 'off');
    await assert.rejects(api.request({ ...config, host: ' ' }, 'GET', '/'), e => e.reason === 'address');
    await assert.rejects(api.request({ ...config, port: 1 }, 'GET', '/'), e => e.reason === 'unreachable');
  } finally {
    server.closeAllConnections();
    server.close();
  }
});

test('over HTTPS the certificate is pinned the first time', async () => {
  const seen = [];
  const server = await cantibeam(seen, { secure: true });
  const config = { host: '127.0.0.1', port: server.address().port, token: 'good' };
  try {
    let pinned;
    assert.equal((await api.request(config, 'GET', '/api/v1/state', undefined, { onFingerprint: f => (pinned = f) })).version, 7);
    assert.match(pinned, /^([0-9A-F]{2}:){31}[0-9A-F]{2}$/);
    assert.equal((await api.request({ ...config, fingerprint: pinned.toLowerCase() }, 'GET', '/api/v1/state')).version, 7);
    const before = seen.length;
    await assert.rejects(api.request({ ...config, fingerprint: 'AA:BB' }, 'GET', '/api/v1/state'), e => e.reason === 'certificate');
    assert.equal(seen.length, before);
  } finally {
    server.closeAllConnections();
    server.close();
  }
});

test('the module runs actions, sets variables and checks feedbacks', async () => {
  const seen = [];
  const server = await cantibeam(seen);
  const instance = new CantibeamInstance();
  try {
    assert.equal(instance.getConfigFields().find(f => f.id === 'port').default, 1113);
    await instance.init({ host: '127.0.0.1', port: server.address().port, https: false, token: 'good' });
    await until(() => recorded.variables.length > 0);
    assert.equal(recorded.variables[0].title, 'Psalm 42');
    assert.deepEqual(recorded.checked[0], ['black', 'hidden', 'logo', 'background_hidden', 'notices_hidden', 'item_live', 'message_shown', 'captions', 'stopwatch_running', 'transposed']);
    assert.equal(recorded.status.at(-1)[0], 'ok');
    assert.equal(instance.feedbackDefs.black.callback({ options: {} }), true);
    assert.equal(instance.feedbackDefs.item_live.callback({ options: { item: 2 } }), false);
    assert.equal(instance.variableDefs, VARIABLES);

    const context = { parseVariablesInString: async text => text.replace('$(x)', 'two') };
    await instance.actionDefs.next.callback({ options: {} }, context);
    await instance.actionDefs.item.callback({ options: { item: 3 } }, context);
    await instance.actionDefs.slide.callback({ options: { slide: 2 } }, context);
    await instance.actionDefs.section.callback({ options: { section: ' C ' } }, context);
    await instance.actionDefs.section.callback({ options: { section: '' } }, context);
    await instance.actionDefs.music_play.callback({ options: { list: ' Before ' } }, context);
    await instance.actionDefs.signal.callback({ options: { signal: ' Lights ' } }, context);
    await instance.actionDefs.signal.callback({ options: { signal: ' ' } }, context);
    await instance.actionDefs.message.callback({ options: { message: 'Wrap up in $(x) minutes' } }, context);
    await instance.actionDefs.message.callback({ options: { message: '  ' } }, context);
    for (const id of ['captions', 'stopwatch', 'stopwatch_reset', 'stopwatch_restart', 'music', 'music_stop', 'music_next', 'transpose_up', 'transpose_down', 'transpose_reset']) {
      await instance.actionDefs[id].callback({ options: {} }, context);
    }
    const commands = seen.filter(s => s.url === '/api/v1/command').map(s => JSON.parse(s.body));
    assert.deepEqual(commands, [{ action: 'next' }, { action: 'item', index: 2 }, { action: 'slide', index: 1 }, { action: 'section', text: 'C' },
      { action: 'music-play', text: 'Before' }, { action: 'signal', text: 'Lights' }, { action: 'message', text: 'Wrap up in two minutes' }, { action: 'captions' }, { action: 'stopwatch' }, { action: 'stopwatch-reset' },
      { action: 'stopwatch-restart' }, { action: 'music' }, { action: 'music-stop' }, { action: 'music-next' },
      { action: 'transpose-up' }, { action: 'transpose-down' }, { action: 'transpose-reset' }]);

    // A wrong token: the connection shows a configuration problem and commands are logged.
    await instance.configUpdated({ host: '127.0.0.1', port: server.address().port, https: false, token: 'bad' });
    await until(() => recorded.status.at(-1)[0] === 'bad_config');
    await instance.actionDefs.black.callback({ options: {} }, context);
    assert.match(recorded.logs.at(-1)[1], /^black: The token is not right/);
  } finally {
    await instance.destroy();
    server.closeAllConnections();
    server.close();
  }
});

test('presets use known actions and feedbacks', () => {
  const instance = new CantibeamInstance();
  const actions = instance.actions();
  const feedbacks = instance.feedbacks();
  for (const preset of Object.values(presets())) {
    for (const step of preset.steps) for (const action of step.down) assert.ok(actions[action.actionId], action.actionId);
    for (const feedback of preset.feedbacks) assert.ok(feedbacks[feedback.feedbackId], feedback.feedbackId);
  }
  const manifest = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'companion', 'manifest.json'), 'utf8'));
  assert.equal(path.join('companion', manifest.runtime.entrypoint), path.join('src', 'main.js'));
});
