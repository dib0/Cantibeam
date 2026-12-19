// The Cantibeam plugin for the Elgato Stream Deck program: each key sends a command to Cantibeam's control API,
// and keys show the live screen's state (black, hidden text, logo, the live item, the stage message).
'use strict';

const { actionOf, commandFor, viewFor, request, MESSAGES } = require('./cantibeam.js');

function argument(name) {
  const index = process.argv.indexOf(`-${name}`);
  return index >= 0 ? process.argv[index + 1] : undefined;
}

const port = argument('port');
const pluginUuid = argument('pluginUUID');
const registerEvent = argument('registerEvent');

/** The keys showing on a Stream Deck: context -> { action, settings }. */
const keys = new Map();
let global = {};
let state = null;
let version = 0;
let status = 'address';
let polling = false;
let socket;

function send(message) {
  if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
}

function saveGlobal(changes) {
  global = { ...global, ...changes };
  send({ event: 'setGlobalSettings', context: pluginUuid, payload: global });
}

function setStatus(next) {
  if (next === status) return;
  status = next;
  for (const [context, key] of keys) {
    send({ event: 'sendToPropertyInspector', action: key.uuid, context, payload: statusPayload() });
  }
}

function statusPayload() {
  return { status, message: MESSAGES[status] ?? MESSAGES.unreachable, fingerprint: global.fingerprint ?? '' };
}

const options = { onFingerprint: fingerprint => saveGlobal({ fingerprint }) };

function show(context) {
  const key = keys.get(context);
  if (!key) return;
  const view = viewFor(key.action, key.settings, state);
  if (view.state !== null && view.state !== key.shownState) {
    key.shownState = view.state;
    send({ event: 'setState', context, payload: { state: view.state } });
  }
  if (view.title !== undefined && view.title !== key.shownTitle) {
    key.shownTitle = view.title;
    send({ event: 'setTitle', context, payload: { title: view.title } });
  }
}

function showAll() {
  for (const context of keys.keys()) show(context);
}

/** Follows the live state for as long as keys are showing: Cantibeam answers when something changes. */
async function poll() {
  if (polling) return;
  polling = true;
  try {
    while (keys.size > 0) {
      try {
        const answer = await request(global, 'GET', `/api/v1/state${version ? `?v=${version}` : ''}`, undefined, options);
        setStatus('ok');
        if (answer && answer.version !== version) {
          version = answer.version;
          state = answer.state;
          showAll();
        }
      } catch (error) {
        setStatus(error.reason ?? 'unreachable');
        version = 0;
        await new Promise(resolve => setTimeout(resolve, 3000));
      }
    }
  } finally {
    polling = false;
  }
}

async function press(context) {
  const key = keys.get(context);
  const command = key && commandFor(key.action, key.settings);
  if (!command) {
    send({ event: 'showAlert', context });
    return;
  }
  try {
    await request(global, 'POST', '/api/v1/command', command, { ...options, timeoutMs: 5000 });
    setStatus('ok');
  } catch (error) {
    setStatus(error.reason ?? 'unreachable');
    send({ event: 'showAlert', context });
  }
}

function onMessage(data) {
  let message;
  try {
    message = JSON.parse(data);
  } catch {
    return;
  }
  const { event, context, payload } = message;
  switch (event) {
    case 'willAppear': {
      const action = actionOf(message.action);
      if (!action) return;
      keys.set(context, { uuid: message.action, action, settings: payload?.settings ?? {} });
      show(context);
      poll();
      break;
    }
    case 'willDisappear':
      keys.delete(context);
      break;
    case 'didReceiveSettings': {
      const key = keys.get(context);
      if (key) {
        key.settings = payload?.settings ?? {};
        key.shownTitle = undefined;
        show(context);
      }
      break;
    }
    case 'didReceiveGlobalSettings': {
      const before = JSON.stringify([global.address, global.https, global.token, global.fingerprint]);
      global = payload?.settings ?? {};
      if (JSON.stringify([global.address, global.https, global.token, global.fingerprint]) !== before) {
        // Another address or token: look again at once.
        version = 0;
        status = '';
        poll();
      }
      break;
    }
    case 'keyDown':
      press(context);
      break;
    case 'propertyInspectorDidAppear':
      send({ event: 'sendToPropertyInspector', action: message.action, context, payload: statusPayload() });
      break;
    case 'sendToPlugin':
      if (payload?.forgetCertificate) {
        saveGlobal({ fingerprint: '' });
        version = 0;
      }
      send({ event: 'sendToPropertyInspector', action: message.action, context, payload: statusPayload() });
      break;
    default:
      break;
  }
}

if (port && pluginUuid && registerEvent) {
  socket = new WebSocket(`ws://127.0.0.1:${port}`);
  socket.addEventListener('open', () => {
    send({ event: registerEvent, uuid: pluginUuid });
    send({ event: 'getGlobalSettings', context: pluginUuid });
  });
  socket.addEventListener('message', event => onMessage(event.data));
  socket.addEventListener('close', () => process.exit(0));
}

module.exports = { onMessage };
