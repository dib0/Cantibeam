// Talks to Cantibeam's control API (docs/control-api.md in the Cantibeam repository), and turns its live state
// into what Companion shows: feedbacks and variables.
'use strict';

const http = require('node:http');
const tls = require('node:tls');

/** Why Cantibeam could not be reached or refused, with the text the connection status shows. */
class CantibeamError extends Error {
  constructor(reason, detail) {
    super(MESSAGES[reason] + (detail ? ` (${detail})` : ''));
    this.reason = reason;
  }
}

const MESSAGES = {
  address: 'Fill in the address of the Cantibeam computer.',
  token: 'The token is not right. Copy it again in Cantibeam: Options > Network.',
  off: 'Cantibeam answers, but the control API is off. Turn it on in Options > Network.',
  locked: 'Too many wrong tokens: Cantibeam waits five minutes before it listens again.',
  unreachable: 'Cantibeam cannot be reached. Check the address, the port and that Cantibeam is running.',
  certificate: 'Cantibeam has a different certificate than before. If you made a new one, empty the certificate fingerprint.',
  refused: 'Cantibeam refused the command.',
};

/**
 * Sends one request and returns the JSON answer (null when empty). Over HTTPS, Cantibeam uses its own certificate:
 * the first time its SHA-256 fingerprint is passed to onFingerprint to keep, afterwards another one is refused
 * before the token is sent.
 */
function request(config, method, path, body, { onFingerprint, timeoutMs = 30000 } = {}) {
  const host = String(config?.host ?? '').trim();
  const port = Number(config?.port) || 1113;
  if (!host) return Promise.reject(new CantibeamError('address'));
  const payload = body === undefined ? undefined : Buffer.from(JSON.stringify(body));
  const headers = { Authorization: `Bearer ${String(config.token ?? '').trim()}`, Host: `${host}:${port}` };
  if (payload) {
    headers['Content-Type'] = 'application/json';
    headers['Content-Length'] = payload.length;
  }

  const send = socket =>
    new Promise((resolve, reject) => {
      const options = { method, host, port, path, headers, timeout: timeoutMs };
      if (socket) options.createConnection = () => socket;
      else options.agent = false;
      const req = http.request(options, res => {
        const chunks = [];
        res.on('data', chunk => chunks.push(chunk));
        res.on('end', () => {
          const text = Buffer.concat(chunks).toString('utf8');
          if (res.statusCode === 401) reject(new CantibeamError('token'));
          else if (res.statusCode === 404) reject(new CantibeamError('off'));
          else if (res.statusCode === 429) reject(new CantibeamError('locked'));
          else if (res.statusCode >= 400) reject(new CantibeamError('refused', res.statusCode));
          else {
            try {
              resolve(text ? JSON.parse(text) : null);
            } catch {
              reject(new CantibeamError('refused', 'not JSON'));
            }
          }
        });
      });
      req.on('timeout', () => req.destroy(new CantibeamError('unreachable', 'timed out')));
      req.on('error', error => reject(error instanceof CantibeamError ? error : new CantibeamError('unreachable', error.message)));
      req.end(payload);
    });

  if (config.https === false) return send(null);
  return new Promise((resolve, reject) => {
    const pinned = String(config.fingerprint ?? '').trim().toUpperCase();
    const socket = tls.connect({ host, port, rejectUnauthorized: false }, () => {
      const fingerprint = socket.getPeerCertificate()?.fingerprint256;
      if (!fingerprint || (pinned && pinned !== fingerprint)) {
        socket.destroy();
        reject(new CantibeamError('certificate', fingerprint));
        return;
      }
      if (!pinned) onFingerprint?.(fingerprint);
      send(socket).then(resolve, reject);
    });
    socket.setTimeout(timeoutMs, () => socket.destroy(new CantibeamError('unreachable', 'timed out')));
    socket.on('error', error => reject(error instanceof CantibeamError ? error : new CantibeamError('unreachable', error.message)));
  });
}

/** The variables Companion shows, from the live state. */
function variablesFor(state) {
  const live = state ?? {};
  const slides = live.slides ?? [];
  const schedule = live.schedule ?? [];
  const item = Number.isInteger(live.liveItem) && live.liveItem >= 0 ? live.liveItem : -1;
  const next = item + 1 < schedule.length ? schedule[item + 1] : undefined;
  return {
    title: live.title ?? '',
    slide: slides.length ? (live.index ?? 0) + 1 : 0,
    slides: slides.length,
    section: slides[live.index ?? 0]?.label ?? '',
    item: item + 1,
    item_title: item >= 0 ? (schedule[item]?.title ?? '') : '',
    next_item_title: next?.title ?? (item < 0 ? (schedule[0]?.title ?? '') : ''),
    items: schedule.length,
    message: live.stage?.message ?? '',
    black: Boolean(live.isBlack),
    text_hidden: Boolean(live.isTextHidden),
    logo: Boolean(live.isLogoShown),
    background_hidden: Boolean(live.isBackgroundHidden),
    notices_hidden: Boolean(live.areNoticesHidden),
    captions: Boolean(live.areCaptionsOn),
    stopwatch: live.stage?.stopwatch ?? '',
    stopwatch_running: Boolean(live.stage?.isStopwatchRunning),
    transpose: transposeText(live.stage?.transpose),
  };
}

/** How far the chords are moved, as "+2" or "-1"; empty when they are as written. */
function transposeText(steps) {
  const value = Number(steps ?? 0) || 0;
  return value > 0 ? `+${value}` : value < 0 ? `${value}` : '';
}

/** Whether a feedback is on for the live state. */
function feedbackOn(id, options, state) {
  const live = state ?? {};
  switch (id) {
    case 'black':
      return Boolean(live.isBlack);
    case 'hidden':
      return Boolean(live.isTextHidden);
    case 'logo':
      return Boolean(live.isLogoShown);
    case 'background_hidden':
      return Boolean(live.isBackgroundHidden);
    case 'notices_hidden':
      return Boolean(live.areNoticesHidden);
    case 'item_live':
      return Number.isInteger(live.liveItem) && live.liveItem >= 0 && live.liveItem === Number(options?.item) - 1;
    case 'message_shown':
      return Boolean(live.stage?.message);
    case 'captions':
      return Boolean(live.areCaptionsOn);
    case 'stopwatch_running':
      return Boolean(live.stage?.isStopwatchRunning);
    case 'transposed':
      return Boolean(Number(live.stage?.transpose ?? 0));
    default:
      return false;
  }
}

module.exports = { request, variablesFor, feedbackOn, CantibeamError, MESSAGES };
