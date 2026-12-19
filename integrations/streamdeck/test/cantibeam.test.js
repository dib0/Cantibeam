'use strict';
// Run with: node --test "integrations/streamdeck/test/*.test.js"
const test = require('node:test');
const assert = require('node:assert/strict');
const http = require('node:http');
const https = require('node:https');
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const lib = require('../io.github.dib0.cantibeam.sdPlugin/bin/cantibeam.js');

test('action UUIDs map to Cantibeam actions', () => {
  assert.equal(lib.actionOf('io.github.dib0.cantibeam.next-item'), 'next-item');
  assert.equal(lib.actionOf('io.github.dib0.cantibeam.reboot'), null);
  assert.equal(lib.actionOf('com.other.next'), null);
  assert.equal(lib.actionOf(undefined), null);
});

test('the address becomes a base URL with the default port', () => {
  assert.equal(lib.baseUrl({ address: '192.168.1.20' }), 'https://192.168.1.20:1113');
  assert.equal(lib.baseUrl({ address: ' 192.168.1.20:2000 ', https: false }), 'http://192.168.1.20:2000');
  assert.equal(lib.baseUrl({ address: 'http://kerk.local:1113/' }), 'http://kerk.local:1113');
  assert.equal(lib.baseUrl({ address: '' }), null);
  assert.equal(lib.baseUrl({ address: 'http://' }), null);
  assert.equal(lib.baseUrl(undefined), null);
});

test('commands carry what the key needs, or nothing when it is missing', () => {
  assert.deepEqual(lib.commandFor('next', {}), { action: 'next' });
  assert.deepEqual(lib.commandFor('item', { argument: '3' }), { action: 'item', index: 2 });
  assert.equal(lib.commandFor('item', { argument: '0' }), null);
  assert.equal(lib.commandFor('item', { argument: '3a' }), null);
  assert.deepEqual(lib.commandFor('section', { argument: ' C ' }), { action: 'section', text: 'C' });
  assert.equal(lib.commandFor('message', {}), null);
  assert.equal(lib.commandFor('message', { argument: 'x'.repeat(300) }).text.length, 200);
  assert.equal(lib.commandFor('reboot', {}), null);
});

test('keys show the live state', () => {
  const state = { isBlack: true, isTextHidden: false, isLogoShown: true, liveItem: 1,
    schedule: [{ title: 'Welcome' }, { title: 'Psalm 42 verses 1 and 3' }], stage: { message: 'Two minutes' } };
  assert.deepEqual(lib.viewFor('black', {}, state), { state: 1 });
  assert.deepEqual(lib.viewFor('hide', {}, state), { state: 0 });
  assert.deepEqual(lib.viewFor('logo', {}, state), { state: 1 });
  assert.deepEqual(lib.viewFor('background', {}, { isBackgroundHidden: true }), { state: 1 });
  assert.deepEqual(lib.viewFor('notices', {}, state), { state: 0 });
  assert.deepEqual(lib.viewFor('item', { argument: '2' }, state), { state: 1, title: '2\nPsalm 42 …' });
  assert.deepEqual(lib.viewFor('item', { argument: '1' }, state), { state: 0, title: '1\nWelcome' });
  assert.deepEqual(lib.viewFor('item', { argument: '9' }, state), { state: 0, title: '9' });
  assert.deepEqual(lib.viewFor('section', { argument: 'v2' }, state), { state: null, title: 'V2' });
  assert.deepEqual(lib.viewFor('message', { argument: 'Two minutes' }, state), { state: 1, title: 'Two minut…' });
  assert.deepEqual(lib.viewFor('clear-message', {}, state), { state: 1 });
  assert.deepEqual(lib.viewFor('clear-message', {}, null), { state: 0 });
  assert.deepEqual(lib.viewFor('next', {}, state), { state: null });

  // Captions, the stopwatch and the chords.
  const stage = { areCaptionsOn: true, stage: { stopwatch: '12:05', isStopwatchRunning: true, transpose: -2 } };
  assert.deepEqual(lib.viewFor('captions', {}, stage), { state: 1 });
  assert.deepEqual(lib.viewFor('captions', {}, null), { state: 0 });
  assert.deepEqual(lib.viewFor('stopwatch', {}, stage), { state: 1, title: '12:05' });
  assert.deepEqual(lib.viewFor('stopwatch', {}, {}), { state: 0, title: '' });
  assert.deepEqual(lib.viewFor('transpose-reset', {}, stage), { state: 1, title: '-2' });
  assert.deepEqual(lib.viewFor('transpose-reset', {}, { stage: { transpose: 3 } }), { state: 1, title: '+3' });
  assert.deepEqual(lib.viewFor('transpose-reset', {}, { stage: { transpose: 0 } }), { state: 0, title: '' });
  assert.deepEqual(lib.viewFor('transpose-up', {}, stage), { state: null });
  assert.deepEqual(lib.commandFor('signal', { argument: ' Lights dim ' }), { action: 'signal', text: 'Lights dim' });
  assert.equal(lib.commandFor('signal', {}), null);
  assert.deepEqual(lib.commandFor('music-play', { argument: 'Before' }), { action: 'music-play', text: 'Before' });
  assert.deepEqual(lib.viewFor('signal', { argument: 'Lights' }, stage), { state: null, title: 'Lights' });
  for (const action of ['captions', 'stopwatch', 'stopwatch-reset', 'stopwatch-restart', 'music', 'music-stop', 'music-next', 'transpose-up', 'transpose-down', 'transpose-reset']) {
    assert.deepEqual(lib.commandFor(action, {}), { action });
  }
});

test('the manifest lists every action with its images', () => {
  const root = path.join(__dirname, '..', 'io.github.dib0.cantibeam.sdPlugin');
  const manifest = JSON.parse(fs.readFileSync(path.join(root, 'manifest.json'), 'utf8'));
  assert.deepEqual(manifest.Actions.map(a => lib.actionOf(a.UUID)), lib.ACTIONS);
  for (const action of manifest.Actions) {
    assert.ok(fs.existsSync(path.join(root, action.Icon + '.svg')), action.Icon);
    for (const state of action.States) assert.ok(fs.existsSync(path.join(root, state.Image + '.svg')), state.Image);
  }
  assert.ok(fs.existsSync(path.join(root, manifest.Icon + '.png')));
  assert.ok(fs.existsSync(path.join(root, manifest.CodePath)));
});

function serve(handler, secure) {
  return new Promise(resolve => {
    let server;
    if (secure) {
      const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'cb-'));
      execFileSync('openssl', ['req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-subj', '/CN=Cantibeam', '-days', '1',
        '-keyout', path.join(dir, 'k.pem'), '-out', path.join(dir, 'c.pem')], { stdio: 'ignore' });
      server = https.createServer({ key: fs.readFileSync(path.join(dir, 'k.pem')), cert: fs.readFileSync(path.join(dir, 'c.pem')) }, handler);
    } else {
      server = http.createServer(handler);
    }
    server.listen(0, '127.0.0.1', () => resolve(server));
  });
}

function cantibeam(seen) {
  return (req, res) => {
    let body = '';
    req.on('data', c => (body += c));
    req.on('end', () => {
      seen.push({ method: req.method, url: req.url, auth: req.headers.authorization, body });
      if (req.headers.authorization !== 'Bearer good') { res.writeHead(401).end(); return; }
      if (req.url.startsWith('/api/v1/state')) { res.writeHead(200, { 'Content-Type': 'application/json' }).end('{"version":4,"state":{"isBlack":true}}'); return; }
      res.writeHead(req.url === '/api/v1/command' ? 204 : 404).end();
    });
  };
}

test('requests send the token and read the answer', async () => {
  const seen = [];
  const server = await serve(cantibeam(seen), false);
  const global = { address: `127.0.0.1:${server.address().port}`, https: false, token: 'good' };
  try {
    assert.equal((await lib.request(global, 'GET', '/api/v1/state')).version, 4);
    assert.equal(await lib.request(global, 'POST', '/api/v1/command', { action: 'next' }), null);
    assert.equal(seen[1].body, '{"action":"next"}');
    await assert.rejects(lib.request({ ...global, token: 'bad' }, 'GET', '/api/v1/state'), e => e.reason === 'token');
    await assert.rejects(lib.request(global, 'GET', '/nothing'), e => e.reason === 'off');
    await assert.rejects(lib.request({ address: '' }, 'GET', '/'), e => e.reason === 'address');
    await assert.rejects(lib.request({ address: '127.0.0.1:1', https: false }, 'GET', '/'), e => e.reason === 'unreachable');
  } finally {
    server.close();
  }
});

test('over HTTPS the first certificate is remembered and another is refused', { skip: !hasOpenssl() }, async () => {
  const seen = [];
  const server = await serve(cantibeam(seen), true);
  const global = { address: `127.0.0.1:${server.address().port}`, token: 'good' };
  try {
    let pinned;
    const answer = await lib.request(global, 'GET', '/api/v1/state', undefined, { onFingerprint: f => (pinned = f) });
    assert.equal(answer.version, 4);
    assert.match(pinned, /^([0-9A-F]{2}:){31}[0-9A-F]{2}$/);
    assert.equal((await lib.request({ ...global, fingerprint: pinned }, 'GET', '/api/v1/state')).version, 4);
    const before = seen.length;
    await assert.rejects(lib.request({ ...global, fingerprint: 'AA:BB' }, 'GET', '/api/v1/state'), e => e.reason === 'certificate');
    assert.equal(seen.length, before, 'the token is not sent to a computer with another certificate');
  } finally {
    server.close();
  }
});

function hasOpenssl() {
  try {
    execFileSync('openssl', ['version'], { stdio: 'ignore' });
    return true;
  } catch {
    return false;
  }
}

test('every action has a message for each problem', () => {
  for (const reason of ['ok', 'address', 'token', 'off', 'locked', 'unreachable', 'certificate', 'refused']) assert.ok(lib.MESSAGES[reason]);
  const error = new lib.CantibeamError('refused', 400);
  assert.equal(error.reason, 'refused');
  assert.equal(error.message, 'refused: 400');
});
