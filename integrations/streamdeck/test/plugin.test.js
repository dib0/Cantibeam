'use strict';
// Starts plugin.js the way the Stream Deck program does, against a small stand-in for that program's WebSocket
// and for Cantibeam, and checks the messages both ways.
const test = require('node:test');
const assert = require('node:assert/strict');
const net = require('node:net');
const http = require('node:http');
const crypto = require('node:crypto');
const path = require('node:path');
const { spawn } = require('node:child_process');

/** A WebSocket server that is just enough for one client: text frames, no fragments. */
function streamDeckProgram() {
  const received = [];
  let client;
  let waiting = [];
  const server = net.createServer(socket => {
    client = socket;
    socket.on('error', () => {});
    let buffer = Buffer.alloc(0);
    let open = false;
    socket.on('data', chunk => {
      buffer = Buffer.concat([buffer, chunk]);
      if (!open) {
        const end = buffer.indexOf('\r\n\r\n');
        if (end < 0) return;
        const key = /Sec-WebSocket-Key: (.+)\r\n/i.exec(buffer.toString('latin1', 0, end))[1].trim();
        const accept = crypto.createHash('sha1').update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
        socket.write(`HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: ${accept}\r\n\r\n`);
        buffer = buffer.subarray(end + 4);
        open = true;
      }
      while (buffer.length >= 2) {
        let length = buffer[1] & 0x7f;
        let offset = 2;
        if (length === 126) { length = buffer.readUInt16BE(2); offset = 4; }
        if (buffer.length < offset + 4 + length) return;
        const mask = buffer.subarray(offset, offset + 4);
        const data = Buffer.from(buffer.subarray(offset + 4, offset + 4 + length).map((b, i) => b ^ mask[i % 4]));
        const opcode = buffer[0] & 0x0f;
        buffer = buffer.subarray(offset + 4 + length);
        if (opcode === 1) {
          received.push(JSON.parse(data.toString('utf8')));
          waiting = waiting.filter(w => !w());
        }
      }
    });
  });
  return {
    server,
    received,
    send(message) {
      const data = Buffer.from(JSON.stringify(message));
      const header = data.length < 126 ? Buffer.from([0x81, data.length]) : Buffer.from([0x81, 126, data.length >> 8, data.length & 0xff]);
      client.write(Buffer.concat([header, data]));
    },
    until(check) {
      return new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error('timed out; got ' + JSON.stringify(received))), 5000);
        const attempt = () => { const hit = received.find(check); if (hit) { clearTimeout(timer); resolve(hit); return true; } return false; };
        if (!attempt()) waiting.push(attempt);
      });
    },
  };
}

test('the plugin registers, runs commands and lights keys', async () => {
  const commands = [];
  let black = false;
  const cantibeam = http.createServer((req, res) => {
    let body = '';
    req.on('data', c => (body += c));
    req.on('end', () => {
      if (req.headers.authorization !== 'Bearer good') { res.writeHead(401).end(); return; }
      if (req.url === '/api/v1/command') {
        commands.push(JSON.parse(body));
        black = !black;
        res.writeHead(204).end();
        return;
      }
      const answer = () => res.writeHead(200).end(JSON.stringify({ version: black ? 2 : 1, state: { isBlack: black, schedule: [{ title: 'Welcome' }], liveItem: 0 } }));
      // Long polling: answer at once the first time, later after a change.
      if (req.url.includes('?v=')) setTimeout(answer, 150); else answer();
    });
  });
  await new Promise(r => cantibeam.listen(0, '127.0.0.1', r));
  const deck = streamDeckProgram();
  await new Promise(r => deck.server.listen(0, '127.0.0.1', r));
  const plugin = spawn(process.execPath, [path.join(__dirname, '..', 'io.github.dib0.cantibeam.sdPlugin', 'bin', 'plugin.js'),
    '-port', String(deck.server.address().port), '-pluginUUID', 'PLUGIN', '-registerEvent', 'registerPlugin', '-info', '{}'], { stdio: 'ignore' });
  try {
    await deck.until(m => m.event === 'registerPlugin' && m.uuid === 'PLUGIN');
    await deck.until(m => m.event === 'getGlobalSettings');
    deck.send({ event: 'didReceiveGlobalSettings', payload: { settings: { address: `127.0.0.1:${cantibeam.address().port}`, https: false, token: 'good' } } });
    deck.send({ event: 'willAppear', action: 'io.github.dib0.cantibeam.black', context: 'K1', payload: { settings: {} } });
    deck.send({ event: 'willAppear', action: 'io.github.dib0.cantibeam.item', context: 'K2', payload: { settings: { argument: '1' } } });
    deck.send({ event: 'willAppear', action: 'io.github.dib0.cantibeam.message', context: 'K3', payload: { settings: {} } });
    await deck.until(m => m.event === 'setTitle' && m.context === 'K2' && m.payload.title === '1\nWelcome');
    await deck.until(m => m.event === 'setState' && m.context === 'K2' && m.payload.state === 1);

    deck.send({ event: 'keyDown', action: 'io.github.dib0.cantibeam.black', context: 'K1', payload: { settings: {} } });
    await deck.until(m => m.event === 'setState' && m.context === 'K1' && m.payload.state === 1);
    assert.deepEqual(commands, [{ action: 'black' }]);

    // A message key without its message warns instead of sending.
    deck.send({ event: 'keyDown', action: 'io.github.dib0.cantibeam.message', context: 'K3', payload: { settings: {} } });
    await deck.until(m => m.event === 'showAlert' && m.context === 'K3');

    deck.send({ event: 'propertyInspectorDidAppear', action: 'io.github.dib0.cantibeam.black', context: 'K1' });
    const status = await deck.until(m => m.event === 'sendToPropertyInspector' && m.context === 'K1');
    assert.equal(status.payload.status, 'ok');

    // A wrong token: the key warns and the settings page says why.
    deck.send({ event: 'didReceiveGlobalSettings', payload: { settings: { address: `127.0.0.1:${cantibeam.address().port}`, https: false, token: 'bad' } } });
    deck.send({ event: 'keyDown', action: 'io.github.dib0.cantibeam.black', context: 'K1', payload: { settings: {} } });
    await deck.until(m => m.event === 'showAlert' && m.context === 'K1');
    await deck.until(m => m.event === 'sendToPropertyInspector' && m.payload.status === 'token');
    assert.equal(commands.length, 1);
  } finally {
    plugin.kill();
    deck.server.close();
    cantibeam.closeAllConnections();
    cantibeam.close();
  }
});
