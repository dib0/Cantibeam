// Talks to Cantibeam's control API (docs/control-api.md): commands, the live state, and what each key shows.
'use strict';

const http = require('node:http');
const https = require('node:https');
const tls = require('node:tls');

const PREFIX = 'io.github.dib0.cantibeam.';

/** The actions, as Cantibeam names them; the action UUID is the prefix plus this name. */
const ACTIONS = [
  'previous', 'next', 'previous-item', 'next-item', 'black', 'hide', 'background', 'notices', 'captions', 'logo', 'clear', 'section', 'item', 'message',
  'clear-message', 'stopwatch', 'stopwatch-reset', 'stopwatch-restart', 'music', 'music-play', 'music-stop', 'music-next', 'signal', 'transpose-up', 'transpose-down', 'transpose-reset',
];

/** The Cantibeam action of a Stream Deck action UUID, or null for one this plugin does not know. */
function actionOf(uuid) {
  if (typeof uuid !== 'string' || !uuid.startsWith(PREFIX)) return null;
  const name = uuid.slice(PREFIX.length);
  return ACTIONS.includes(name) ? name : null;
}

/** The address to connect to, from what the user typed: "192.168.1.20", "192.168.1.20:1113" or a full URL. */
function baseUrl(global) {
  let address = String(global?.address ?? '').trim();
  if (!address) return null;
  const secure = global?.https !== false;
  if (!/^https?:\/\//i.test(address)) address = `${secure ? 'https' : 'http'}://${address}`;
  let url;
  try {
    url = new URL(address);
  } catch {
    return null;
  }
  if (!url.port) url.port = '1113';
  return `${url.protocol}//${url.host}`;
}

/**
 * The command body for a key, or null when the key lacks what it needs (an item number, a section, a message, a signal).
 * Item numbers count from 1 on the key, from 0 in the API.
 */
function commandFor(action, settings) {
  const argument = String(settings?.argument ?? '').trim();
  switch (action) {
    case 'item': {
      const number = Number.parseInt(argument, 10);
      return Number.isInteger(number) && number >= 1 && number <= 999 && String(number) === argument ? { action, index: number - 1 } : null;
    }
    case 'section':
    case 'message':
    case 'signal':
    case 'music-play':
      return argument ? { action, text: argument.slice(0, 200) } : null;
    default:
      return ACTIONS.includes(action) ? { action } : null;
  }
}

/** What a key shows for the live state: its state (0 or 1) and, for some keys, a title. Null state leaves it. */
function viewFor(action, settings, state) {
  const live = state ?? {};
  const argument = String(settings?.argument ?? '').trim();
  switch (action) {
    case 'black':
      return { state: live.isBlack ? 1 : 0 };
    case 'hide':
      return { state: live.isTextHidden ? 1 : 0 };
    case 'logo':
      return { state: live.isLogoShown ? 1 : 0 };
    case 'background':
      return { state: live.isBackgroundHidden ? 1 : 0 };
    case 'notices':
      return { state: live.areNoticesHidden ? 1 : 0 };
    case 'captions':
      return { state: live.areCaptionsOn ? 1 : 0 };
    case 'stopwatch':
      return { state: live.stage?.isStopwatchRunning ? 1 : 0, title: String(live.stage?.stopwatch ?? '') };
    case 'transpose-reset': {
      const steps = Number(live.stage?.transpose ?? 0) || 0;
      return { state: steps ? 1 : 0, title: steps > 0 ? `+${steps}` : steps < 0 ? `${steps}` : '' };
    }
    case 'item': {
      const number = Number.parseInt(argument, 10);
      const item = Number.isInteger(number) ? live.schedule?.[number - 1] : undefined;
      const title = item ? `${number}\n${shorten(item.title, 10)}` : argument;
      return { state: item && live.liveItem === number - 1 ? 1 : 0, title };
    }
    case 'section':
      return { state: null, title: argument.toUpperCase() };
    case 'message':
      return { state: live.stage?.message && live.stage.message === argument ? 1 : 0, title: shorten(argument, 10) };
    case 'signal':
    case 'music-play':
      return { state: null, title: shorten(argument, 10) };
    case 'clear-message':
      return { state: live.stage?.message ? 1 : 0 };
    default:
      return { state: null };
  }
}

function shorten(text, length) {
  const value = String(text ?? '');
  return value.length <= length ? value : `${value.slice(0, length - 1)}…`;
}

/**
 * Sends one request. Over HTTPS, Cantibeam uses its own certificate, which no authority signed: the first time,
 * its fingerprint is remembered (onFingerprint), and afterwards a different certificate is refused, so the token
 * is never sent to another computer pretending to be Cantibeam.
 */
function request(global, method, path, body, { onFingerprint, timeoutMs = 30000 } = {}) {
  const base = baseUrl(global);
  if (!base) return Promise.reject(new CantibeamError('address'));
  const url = new URL(path, base);
  const payload = body === undefined ? undefined : Buffer.from(JSON.stringify(body));
  const headers = { Authorization: `Bearer ${String(global.token ?? '').trim()}` };
  if (payload) {
    headers['Content-Type'] = 'application/json';
    headers['Content-Length'] = payload.length;
  }

  const send = socket =>
    new Promise((resolve, reject) => {
      const options = { method, host: url.hostname, port: url.port, path: url.pathname + url.search, headers, timeout: timeoutMs };
      if (socket) options.createConnection = () => socket;
      const req = (socket ? http : url.protocol === 'https:' ? https : http).request(options, res => {
        const chunks = [];
        res.on('data', chunk => chunks.push(chunk));
        res.on('end', () => {
          const text = Buffer.concat(chunks).toString('utf8');
          if (res.statusCode === 401) reject(new CantibeamError('token'));
          else if (res.statusCode === 404) reject(new CantibeamError('off'));
          else if (res.statusCode === 429) reject(new CantibeamError('locked'));
          else if (res.statusCode >= 400) reject(new CantibeamError('refused', res.statusCode));
          else resolve(text ? JSON.parse(text) : null);
        });
      });
      req.on('timeout', () => req.destroy(new CantibeamError('unreachable')));
      req.on('error', error => reject(error instanceof CantibeamError ? error : new CantibeamError('unreachable', error.message)));
      req.end(payload);
    });

  if (url.protocol !== 'https:') return send(null);
  return new Promise((resolve, reject) => {
    const socket = tls.connect({ host: url.hostname, port: Number(url.port), rejectUnauthorized: false }, () => {
      const fingerprint = socket.getPeerCertificate()?.fingerprint256;
      if (!fingerprint) {
        socket.destroy();
        reject(new CantibeamError('certificate'));
        return;
      }
      if (global.fingerprint && global.fingerprint !== fingerprint) {
        socket.destroy();
        reject(new CantibeamError('certificate', fingerprint));
        return;
      }
      if (!global.fingerprint) onFingerprint?.(fingerprint);
      send(socket).then(resolve, reject);
    });
    socket.setTimeout(timeoutMs, () => socket.destroy(new CantibeamError('unreachable')));
    socket.on('error', error => reject(error instanceof CantibeamError ? error : new CantibeamError('unreachable', error.message)));
  });
}

/** Why Cantibeam could not be reached or refused, as the settings page explains it. */
class CantibeamError extends Error {
  constructor(reason, detail) {
    super(detail ? `${reason}: ${detail}` : reason);
    this.reason = reason;
  }
}

/** The texts the settings page shows for each reason. */
const MESSAGES = {
  ok: 'Connected to Cantibeam.',
  address: 'Fill in the address of the Cantibeam computer.',
  token: 'The token is not right. Copy it again in Cantibeam: Options > Network.',
  off: 'Cantibeam answers, but the control API is off. Turn it on in Options > Network.',
  locked: 'Too many wrong tokens: Cantibeam waits five minutes before it listens again.',
  unreachable: 'Cantibeam cannot be reached. Check the address, the port and that Cantibeam is running.',
  certificate: 'Cantibeam has a different certificate than before. If you made a new one, press Forget certificate.',
  refused: 'Cantibeam refused the command.',
};

module.exports = { ACTIONS, PREFIX, actionOf, baseUrl, commandFor, viewFor, request, CantibeamError, MESSAGES };
