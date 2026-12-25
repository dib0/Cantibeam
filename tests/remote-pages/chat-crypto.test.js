'use strict';
// The chat's encryption in the browser (src/Cantibeam.Portal/wwwroot/js/chat/crypto.js): it must read what the
// mobile app's .NET code encrypted and the other way round. chat-vectors.json holds one set made by each; the
// portal's .NET tests check the same file (ChatCryptoTests).
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { pathToFileURL } = require('node:url');

const vectors = JSON.parse(fs.readFileSync(path.join(__dirname, 'chat-vectors.json'), 'utf8'));
const load = () => import(pathToFileURL(path.join(__dirname, '..', '..', 'src', 'Cantibeam.Portal', 'wwwroot', 'js', 'chat', 'crypto.js')).href);

for (const made of ['dotnet', 'browser']) {
  test(`reads what ${made} encrypted`, async () => {
    const c = await load();
    const v = vectors[made];

    const pkcs8 = await c.unlock(v.identity, v.password);
    assert.equal(c.b64(pkcs8), v.privateKey);
    assert.equal(await c.unlock(v.identity, 'wrong'), null);
    assert.equal(await c.securityCode(v.identity.publicKey), v.securityCode);

    const privateKey = await c.importPrivate(pkcs8);
    const key = await c.unwrapKey(v.envelope, privateKey, v.identity.publicKey, v.conversationId, v.version);
    assert.equal(c.b64(key), v.conversationKey);
    assert.equal(await c.unwrapKey(v.envelope, privateKey, v.identity.publicKey, v.conversationId, v.version + 1), null);
    assert.equal(await c.unwrapKey('AAAA', privateKey, v.identity.publicKey, v.conversationId, v.version), null);

    const message = { senderId: v.senderId, keyVersion: v.version, body: v.body };
    const content = await c.decrypt(key, v.conversationId, message);
    assert.equal(content.t, v.text);
    assert.equal(content.f.n, 'grace.txt');
    assert.equal(await c.decrypt(key, v.conversationId, { ...message, senderId: v.conversationId }), null);
    assert.equal(await c.decrypt(key, v.conversationId, { ...message, body: '' }), null);
    assert.equal(await c.decrypt(c.newConversationKey(), v.conversationId, message), null);

    const file = await c.decryptFile(c.unb64(v.fileCipher), content.f.k, content.f.i);
    assert.equal(c.b64(file), v.filePlain);
    assert.equal(await c.decryptFile(c.unb64(v.fileCipher), c.b64(c.newConversationKey()), content.f.i), null);
  });
}

test('a new chat password wraps the same key again', async () => {
  const c = await load();
  const made = await c.createIdentity('first', 100000);
  const again = await c.wrapPrivate(made.pkcs8, made.identity.publicKey, 'second', 100000);
  assert.equal(again.publicKey, made.identity.publicKey);
  assert.equal(await c.unlock(again, 'first'), null);
  assert.deepEqual(await c.unlock(again, 'second'), made.pkcs8);
});

test('a large file survives the round trip', async () => {
  const c = await load();
  const data = new Uint8Array(300000).map((_, i) => i % 251);
  const sealed = await c.encryptFile(data);
  assert.deepEqual(await c.decryptFile(sealed.cipher, sealed.key, sealed.iv), data);
  assert.deepEqual(c.unb64(c.b64(data)), data);
});
