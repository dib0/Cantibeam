// The encryption of the chat, done in the browser with the Web Crypto API. The portal only ever receives what these
// functions encrypted. The mobile app does the same in .NET (Cantibeam.Sync/Client/ChatCrypto.cs); the two must stay
// in step, which shared test vectors check (tests/remote-pages/chat-vectors.json).
//
// - Every member has an ECDH P-256 key pair. The private key (PKCS #8) is encrypted with AES-256-GCM under a key made
//   from the chat password with PBKDF2-HMAC-SHA256; only that form goes to the portal.
// - Every chat has an AES-256 key per version. For each member it is encrypted with a key agreed between a one-time
//   key pair and the member's public key (ECDH, then HKDF-SHA256).
// - Messages and files are encrypted with AES-256-GCM; a message is bound to its chat, key version and sender.

const subtle = globalThis.crypto.subtle;
const utf8 = new TextEncoder();
const IV = 12;
const POINT = 65;
const KEY_INFO = utf8.encode('cantibeam-chat-key-v1');
const CURVE = { name: 'ECDH', namedCurve: 'P-256' };

export const DEFAULT_ITERATIONS = 600000;

export function b64(bytes) {
  const view = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  let text = '';
  for (let i = 0; i < view.length; i += 0x8000) {
    text += String.fromCharCode.apply(null, view.subarray(i, i + 0x8000));
  }
  return btoa(text);
}

export function unb64(text) {
  const raw = atob(text);
  const bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) {
    bytes[i] = raw.charCodeAt(i);
  }
  return bytes;
}

function concat(...parts) {
  const all = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const part of parts) {
    all.set(part, at);
    at += part.length;
  }
  return all;
}

const random = (n) => globalThis.crypto.getRandomValues(new Uint8Array(n));

// AES-256-GCM: IV, then ciphertext with the tag.
async function seal(keyBytes, plain, binding) {
  const key = await subtle.importKey('raw', keyBytes, 'AES-GCM', false, ['encrypt']);
  const iv = random(IV);
  const params = binding && binding.length ? { name: 'AES-GCM', iv, additionalData: binding } : { name: 'AES-GCM', iv };
  return concat(iv, new Uint8Array(await subtle.encrypt(params, key, plain)));
}

async function open(keyBytes, sealed, binding) {
  if (sealed.length < IV + 16 || keyBytes.length !== 32) {
    return null;
  }
  try {
    const key = await subtle.importKey('raw', keyBytes, 'AES-GCM', false, ['decrypt']);
    const iv = sealed.subarray(0, IV);
    const params = binding && binding.length ? { name: 'AES-GCM', iv, additionalData: binding } : { name: 'AES-GCM', iv };
    return new Uint8Array(await subtle.decrypt(params, key, sealed.subarray(IV)));
  } catch {
    return null;
  }
}

async function passwordKey(password, salt, iterations) {
  const material = await subtle.importKey('raw', utf8.encode(String(password ?? '').normalize('NFKC')), 'PBKDF2', false, ['deriveBits']);
  return new Uint8Array(await subtle.deriveBits({ name: 'PBKDF2', hash: 'SHA-256', salt, iterations }, material, 256));
}

async function agree(privateKey, publicPoint, salt) {
  const theirs = await subtle.importKey('raw', publicPoint, CURVE, false, []);
  const shared = await subtle.deriveBits({ name: 'ECDH', public: theirs }, privateKey, 256);
  const material = await subtle.importKey('raw', shared, 'HKDF', false, ['deriveBits']);
  return new Uint8Array(await subtle.deriveBits({ name: 'HKDF', hash: 'SHA-256', salt, info: KEY_INFO }, material, 256));
}

const keyBinding = (conversationId, version) => utf8.encode(`${conversationId}:${version}`);
const messageBinding = (conversationId, version, senderId) => utf8.encode(`${conversationId}:${version}:${senderId}`);

// Wraps a private key (PKCS #8 bytes) with a chat password, for the portal to keep.
export async function wrapPrivate(pkcs8, publicKey, password, iterations = DEFAULT_ITERATIONS) {
  const salt = random(16);
  const wrapped = await seal(await passwordKey(password, salt, iterations), pkcs8, null);
  return { publicKey, wrappedPrivateKey: b64(wrapped), salt: b64(salt), iterations };
}

// Makes a key pair. Answers the private key as PKCS #8 bytes and what the portal keeps.
export async function createIdentity(password, iterations = DEFAULT_ITERATIONS) {
  const pair = await subtle.generateKey(CURVE, true, ['deriveBits']);
  const pkcs8 = new Uint8Array(await subtle.exportKey('pkcs8', pair.privateKey));
  const publicKey = b64(await subtle.exportKey('raw', pair.publicKey));
  return { pkcs8, identity: await wrapPrivate(pkcs8, publicKey, password, iterations) };
}

// The private key (PKCS #8 bytes) of an identity; null when the password is not the chat password.
export async function unlock(identity, password) {
  try {
    return await open(await passwordKey(password, unb64(identity.salt), identity.iterations), unb64(identity.wrappedPrivateKey), null);
  } catch {
    return null;
  }
}

// The private key as a key the browser can use but never hands out again, so it can be kept on this computer.
export function importPrivate(pkcs8) {
  return subtle.importKey('pkcs8', pkcs8, CURVE, false, ['deriveBits']);
}

export const newConversationKey = () => random(32);

// Encrypts a chat's key for the member with this public key.
export async function wrapKey(conversationKey, recipientPublicKey, conversationId, version) {
  const recipient = unb64(recipientPublicKey);
  const oneTime = await subtle.generateKey(CURVE, true, ['deriveBits']);
  const point = new Uint8Array(await subtle.exportKey('raw', oneTime.publicKey));
  const kek = await agree(oneTime.privateKey, recipient, concat(point, recipient));
  return b64(concat(point, await seal(kek, conversationKey, keyBinding(conversationId, version))));
}

// wrapKey for a public key that came from somewhere else: null when that key cannot be used, so one member's
// unusable key never stops a chat for the others.
export async function tryWrapKey(conversationKey, recipientPublicKey, conversationId, version) {
  try {
    return await wrapKey(conversationKey, recipientPublicKey, conversationId, version);
  } catch {
    return null;
  }
}

// A chat's key from its envelope; null when it was not made for this private key, chat and version.
export async function unwrapKey(envelope, privateKey, myPublicKey, conversationId, version) {
  try {
    const bytes = unb64(envelope);
    if (bytes.length <= POINT) {
      return null;
    }
    const point = bytes.subarray(0, POINT);
    const kek = await agree(privateKey, point, concat(point, unb64(myPublicKey)));
    return await open(kek, bytes.subarray(POINT), keyBinding(conversationId, version));
  } catch {
    return null;
  }
}

// Encrypts what a member wrote ({ t: text, f: file }) as the body of a message.
export async function encrypt(conversationKey, conversationId, version, senderId, content) {
  return b64(await seal(conversationKey, utf8.encode(JSON.stringify(content)), messageBinding(conversationId, version, senderId)));
}

// What a message says; null when it cannot be opened with this key (or was changed on the way).
export async function decrypt(conversationKey, conversationId, message) {
  if (!message.senderId || !message.body) {
    return null;
  }
  try {
    const plain = await open(conversationKey, unb64(message.body), messageBinding(conversationId, message.keyVersion, message.senderId));
    return plain ? JSON.parse(new TextDecoder().decode(plain)) : null;
  } catch {
    return null;
  }
}

// Encrypts a file with a key of its own, which goes into the message.
export async function encryptFile(data) {
  const key = random(32);
  const sealed = await seal(key, new Uint8Array(data), null);
  return { cipher: sealed.subarray(IV), key: b64(key), iv: b64(sealed.subarray(0, IV)) };
}

// A shared file's content; null when it does not open with the key in its message.
export async function decryptFile(cipher, key, iv) {
  try {
    return await open(unb64(key), concat(unb64(iv), new Uint8Array(cipher)), null);
  } catch {
    return null;
  }
}

// The security code of a public key: thirty digits two members can compare to be sure nobody put another key in between.
export async function securityCode(publicKey) {
  const hash = new Uint8Array(await subtle.digest('SHA-256', unb64(publicKey)));
  const groups = [];
  for (let i = 0; i < 6; i++) {
    let value = 0;
    for (let b = 0; b < 5; b++) {
      value = value * 256 + hash[i * 5 + b];
    }
    groups.push(String(value % 100000).padStart(5, '0'));
  }
  return groups.join(' ');
}
