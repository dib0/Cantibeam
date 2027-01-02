// The portal's chat page. It is drawn here in the browser rather than by the server, because messages are decrypted
// here and must never pass through the server on their way to the screen. The page (Components/Pages/Chat.razor)
// hands over an empty element, the address of the chat API, the antiforgery token and the translated texts.
// Everything shown is put into the page as text, never as HTML.
import * as cx from './crypto.js';

const POLL_MS = 4000;
const PREVIEW_TYPES = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'];
const PREVIEW_BYTES = 5 * 1024 * 1024;
const memoryKeys = new Map(); // user id -> { version, key }: for those who do not keep their key on this computer.
let active = null;

export async function start(root, config) {
  stop();
  active = new Chat(root, config);
  await active.begin();
}

export function stop() {
  active?.end();
  active = null;
}

function el(tag, attrs, ...kids) {
  const node = document.createElement(tag);
  for (const [name, value] of Object.entries(attrs || {})) {
    if (value === null || value === undefined || value === false) {
      continue;
    }
    if (name === 'class') {
      node.className = value;
    } else if (name.startsWith('on')) {
      node.addEventListener(name.slice(2), value);
    } else {
      node.setAttribute(name, value === true ? '' : value);
    }
  }
  for (const kid of kids.flat()) {
    if (kid !== null && kid !== undefined && kid !== false) {
      node.append(kid.nodeType ? kid : document.createTextNode(String(kid)));
    }
  }
  return node;
}

const fmt = (text, ...args) => text.replace(/\{(\d+)\}/g, (_, i) => args[Number(i)] ?? '');

// The chat key kept on this computer: a key the browser can use but never hands out again.
const keyStore = {
  open() {
    return new Promise((resolve, reject) => {
      const request = indexedDB.open('cantibeam-chat', 1);
      request.onupgradeneeded = () => request.result.createObjectStore('keys');
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
    });
  },
  async run(mode, work) {
    try {
      const db = await this.open();
      return await new Promise((resolve, reject) => {
        const request = work(db.transaction('keys', mode).objectStore('keys'));
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
      }).finally(() => db.close());
    } catch {
      return undefined; // No storage (a private window): the key lives as long as the page.
    }
  },
  get: (id) => keyStore.run('readonly', (s) => s.get(id)),
  put: (id, value) => keyStore.run('readwrite', (s) => s.put(value, id)),
  remove: (id) => keyStore.run('readwrite', (s) => s.delete(id)),
};

class Chat {
  constructor(root, config) {
    this.root = root;
    this.cfg = config;
    this.t = config.texts;
    this.me = config.me;
    this.conversations = [];
    this.people = [];
    this.services = [];
    this.current = null;
    this.urls = [];
    this.stopped = false;
  }

  end() {
    this.stopped = true;
    clearTimeout(this.timer);
    this.urls.forEach((u) => URL.revokeObjectURL(u));
  }

  async api(method, path, body, bytes) {
    const headers = { RequestVerificationToken: this.cfg.token };
    let payload;
    if (bytes) {
      payload = bytes;
      headers['Content-Type'] = 'application/octet-stream';
    } else if (body !== undefined) {
      payload = JSON.stringify(body);
      headers['Content-Type'] = 'application/json';
    }
    const answer = await fetch(this.cfg.api + path, { method, headers, body: payload, credentials: 'same-origin', redirect: 'manual' });
    if (answer.type === 'opaqueredirect' || answer.status === 401) {
      location.reload(); // Signed out meanwhile: the page leads to signing in.
      throw new Error(this.t.failed);
    }
    if (!answer.ok) {
      let message = this.t.failed;
      try {
        message = (await answer.json()).message || message;
      } catch {
        // No reason given.
      }
      const error = new Error(message);
      error.status = answer.status;
      throw error;
    }
    return answer;
  }

  async json(method, path, body, bytes) {
    const answer = await this.api(method, path, body, bytes);
    return answer.status === 204 ? null : answer.json();
  }

  show(...nodes) {
    this.root.replaceChildren(...nodes);
  }

  alert(error) {
    return el('p', { class: 'alert alert-error', role: 'alert' }, error?.message || this.t.failed);
  }

  async begin() {
    try {
      this.account = await this.json('GET', '/me');
      this.blocked = new Set(this.account.blocked || []);
      const identity = this.account.identity;
      if (!identity) {
        this.showPassword('setup');
        return;
      }
      const kept = memoryKeys.get(this.me) || await keyStore.get(this.me);
      if (kept && kept.version === identity.version) {
        this.privateKey = kept.key;
        await this.showMain();
      } else {
        this.showUnlock();
      }
    } catch (error) {
      this.show(this.alert(error));
    }
  }

  async keep(pkcs8, remember) {
    this.privateKey = await cx.importPrivate(pkcs8);
    const kept = { version: this.account.identity.version, key: this.privateKey };
    memoryKeys.set(this.me, kept);
    if (remember) {
      await keyStore.put(this.me, kept);
    } else {
      await keyStore.remove(this.me);
    }
  }

  // The first chat password (setup) or a new one over a forgotten one (reset).
  showPassword(mode) {
    const t = this.t;
    const first = el('input', { id: 'chat-pw', type: 'password', autocomplete: 'new-password', required: true, minlength: 8 });
    const second = el('input', { id: 'chat-pw2', type: 'password', autocomplete: 'new-password', required: true, minlength: 8 });
    const note = el('div');
    const button = el('button', { type: 'submit', class: 'btn btn-primary' }, mode === 'setup' ? t.start : t.resetTitle);
    const form = el('form', {
      class: 'card narrow chat-gate',
      onsubmit: async (event) => {
        event.preventDefault();
        if (first.value.length < 8) {
          note.replaceChildren(this.alert(new Error(t.passwordShort)));
          return;
        }
        if (first.value !== second.value) {
          note.replaceChildren(this.alert(new Error(t.passwordDiffer)));
          return;
        }
        button.disabled = true;
        try {
          const made = await cx.createIdentity(first.value);
          this.account = await this.json('PUT', '/identity', { ...made.identity, replace: mode === 'reset' });
          await this.keep(made.pkcs8, true);
          await this.showMain();
        } catch (error) {
          button.disabled = false;
          note.replaceChildren(this.alert(error));
        }
      },
    },
      el('h2', null, mode === 'setup' ? t.setupTitle : t.resetTitle),
      el('p', { class: 'hint' }, mode === 'setup' ? t.setupIntro : t.resetIntro),
      note,
      el('div', { class: 'field' }, el('label', { for: 'chat-pw' }, mode === 'setup' ? t.password : t.newPassword), first),
      el('div', { class: 'field' }, el('label', { for: 'chat-pw2' }, t.passwordAgain), second),
      el('div', { class: 'actions' }, button, mode === 'reset' && el('button', { type: 'button', class: 'btn', onclick: () => this.showUnlock() }, t.cancel)));
    this.show(form);
    first.focus();
  }

  showUnlock() {
    const t = this.t;
    const password = el('input', { id: 'chat-pw', type: 'password', autocomplete: 'current-password', required: true });
    const remember = el('input', { type: 'checkbox', checked: true });
    const note = el('div');
    const button = el('button', { type: 'submit', class: 'btn btn-primary' }, t.unlock);
    this.show(el('form', {
      class: 'card narrow chat-gate',
      onsubmit: async (event) => {
        event.preventDefault();
        button.disabled = true;
        const pkcs8 = await cx.unlock(this.account.identity, password.value);
        if (!pkcs8) {
          button.disabled = false;
          note.replaceChildren(this.alert(new Error(t.wrongPassword)));
          password.select();
          return;
        }
        await this.keep(pkcs8, remember.checked);
        await this.showMain();
      },
    },
      el('h2', null, t.unlockTitle),
      el('p', { class: 'hint' }, t.unlockIntro),
      note,
      el('div', { class: 'field' }, el('label', { for: 'chat-pw' }, t.password), password),
      el('div', { class: 'field' }, el('label', { class: 'check' }, remember, ' ', t.remember)),
      el('div', { class: 'actions' }, button, el('button', { type: 'button', class: 'link-button', onclick: () => this.showPassword('reset') }, t.forgot))));
    password.focus();
  }

  async showMain() {
    const t = this.t;
    this.listNode = el('ul', { class: 'chat-rows' });
    this.pane = el('section', { class: 'chat-pane', 'aria-live': 'off' });
    this.show(el('div', { class: 'chat' },
      el('aside', { class: 'chat-list', 'aria-label': t.chats },
        el('div', { class: 'chat-list-head' },
          el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.showNewChat() }, t.newChat),
          el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.showNewGroup(null) }, t.newGroup)),
        this.listNode,
        el('button', { type: 'button', class: 'link-button chat-settings', onclick: () => this.showSettings() }, t.settings)),
      this.pane));
    this.showEmptyPane();
    try {
      await Promise.all([this.loadChoices(), this.refreshList()]);
      if (this.cfg.service) {
        const service = this.services.find((s) => s.id === this.cfg.service);
        if (service?.conversationId) {
          await this.openConversation(service.conversationId);
        } else if (service) {
          this.showNewGroup(service);
        }
      }
    } catch (error) {
      this.pane.replaceChildren(this.alert(error));
    }
    this.schedule();
  }

  schedule() {
    clearTimeout(this.timer);
    if (!this.stopped) {
      this.timer = setTimeout(() => this.poll(), POLL_MS);
    }
  }

  async poll() {
    try {
      if (!document.hidden) {
        await this.refreshList();
        const cur = this.current;
        const row = cur && this.conversations.find((c) => c.id === cur.id);
        if (cur && !row) {
          this.current = null; // Removed from it, or it was deleted.
          this.showEmptyPane();
        } else if (cur && row.lastSeq > cur.lastSeq) {
          await this.fetchNew();
        }
        await this.shareKeys();
        await this.awaitKey();
      }
    } catch {
      // The next round tries again.
    }
    this.schedule();
  }

  async loadChoices() {
    const choices = await this.json('GET', '/choices');
    this.people = choices.people;
    this.services = choices.services;
  }

  async refreshList() {
    this.conversations = await this.json('GET', '/conversations');
    this.renderList();
  }

  avatar(name, userId, photoVersion) {
    if (userId && photoVersion > 0) {
      return el('img', { class: 'chat-avatar', alt: '', src: `${this.cfg.api}/photo/${userId}?v=${photoVersion}` });
    }
    const letters = (name || '?').trim().split(/\s+/).slice(0, 2).map((w) => w[0]?.toUpperCase() ?? '').join('');
    return el('span', { class: 'chat-avatar', 'aria-hidden': 'true' }, letters || '?');
  }

  day(date) {
    return new Intl.DateTimeFormat(this.cfg.locale, { weekday: 'short', day: 'numeric', month: 'short' }).format(new Date(date));
  }

  renderList() {
    const t = this.t;
    if (this.conversations.length === 0) {
      this.listNode.replaceChildren(el('li', { class: 'empty' }, t.noChats));
      return;
    }
    this.listNode.replaceChildren(...this.conversations.map((c) => {
      const open = this.current?.id === c.id;
      const unread = open ? 0 : c.unread;
      return el('li', null, el('button', {
        type: 'button', class: 'chat-row' + (open ? ' is-open' : ''), 'aria-current': open ? 'true' : null,
        onclick: () => this.openConversation(c.id),
      },
        this.avatar(c.name, c.otherUserId, c.photoVersion),
        el('span', { class: 'chat-row-main' },
          el('span', { class: 'chat-row-name' }, c.name),
          c.expiresOn && el('span', { class: 'chat-row-sub' }, fmt(t.expiresShort, this.day(c.expiresOn)))),
        unread > 0 && el('span', { class: 'badge' }, unread, el('span', { class: 'visually-hidden' }, ' ' + t.unread))));
    }));
  }

  showEmptyPane() {
    this.pane.replaceChildren(el('div', { class: 'chat-empty' }, el('p', null, this.t.choose), el('p', { class: 'hint' }, this.t.encrypted)));
    this.renderList();
  }

  panel(title, ...body) {
    this.current = null;
    this.renderList();
    this.pane.replaceChildren(
      el('header', { class: 'chat-head' }, el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.showEmptyPane() }, this.t.back), el('h2', null, title)),
      el('div', { class: 'chat-panel' }, ...body));
  }

  // --- Keys of a chat -------------------------------------------------------------------------------------------

  async loadDetail(cur) {
    cur.detail = await this.json('GET', `/conversations/${cur.id}`);
    await this.readKeys(cur);
    // Members who have chat keys but not this chat's key yet (new here, or with a new chat password): give it.
    const key = cur.keys.get(cur.detail.keyVersion);
    const waiting = cur.detail.members.filter((m) => !m.hasKey && m.publicKey);
    if (key && waiting.length > 0 && !cur.detail.needsRekey) {
      try {
        const envelopes = {};
        for (const member of waiting) {
          const envelope = await cx.tryWrapKey(key, member.publicKey, cur.id, cur.detail.keyVersion);
          if (envelope) envelopes[member.userId] = envelope;
        }
        if (Object.keys(envelopes).length > 0) {
          cur.detail = await this.json('POST', `/conversations/${cur.id}/keys`, { version: cur.detail.keyVersion, envelopes });
        }
      } catch {
        // Someone else's device did it, or will.
      }
    }
  }

  // Someone in one of my chats has chat keys but not that chat's key yet: this device gives it, when it has it.
  // Tried once a minute for each chat, since a chat can also be waiting for a key this device lacks itself.
  async shareKeys() {
    this.shared = this.shared || new Map();
    for (const row of this.conversations.filter((c) => c.waitingForKeys)) {
      if (Date.now() - (this.shared.get(row.id) || 0) < 60000) {
        continue;
      }
      this.shared.set(row.id, Date.now());
      await this.loadDetail(this.current?.id === row.id ? this.current : { id: row.id, keys: new Map() });
    }
  }

  // The open chat is waiting for its key from another member's device: look whether it came.
  async awaitKey() {
    const cur = this.current;
    if (cur?.detail && !cur.keys.has(cur.detail.keyVersion) && !cur.detail.needsRekey) {
      await this.loadDetail(cur);
      if (this.current === cur && cur.keys.has(cur.detail.keyVersion)) {
        await this.openConversation(cur.id);
      }
    }
  }

  async readKeys(cur) {
    for (const key of cur.detail.keys) {
      if (!cur.keys.has(key.version)) {
        const bytes = await cx.unwrapKey(key.envelope, this.privateKey, this.account.identity.publicKey, cur.id, key.version);
        if (bytes) {
          cur.keys.set(key.version, bytes);
        }
      }
    }
  }

  // After someone left: a new key for everyone who is still in.
  async rekey(cur) {
    const key = cx.newConversationKey();
    const version = cur.detail.keyVersion + 1;
    const envelopes = {};
    for (const member of cur.detail.members.filter((m) => m.publicKey)) {
      const envelope = await cx.tryWrapKey(key, member.publicKey, cur.id, version);
      if (envelope) envelopes[member.userId] = envelope;
    }
    cur.detail = await this.json('POST', `/conversations/${cur.id}/keys`, { version, envelopes });
    await this.readKeys(cur);
  }

  async create(kind, name, memberIds, scheduleId) {
    const id = crypto.randomUUID();
    const key = cx.newConversationKey();
    const keys = { [this.me]: await cx.wrapKey(key, this.account.identity.publicKey, id, 1) };
    for (const person of this.people.filter((p) => memberIds.includes(p.id) && p.publicKey && p.id !== this.me)) {
      const envelope = await cx.tryWrapKey(key, person.publicKey, id, 1);
      if (envelope) keys[person.id] = envelope;
    }
    const detail = await this.json('POST', '/conversations', { id, kind, name, memberIds, keys, scheduleId: scheduleId || null });
    await Promise.all([this.refreshList(), this.loadChoices()]);
    await this.openConversation(detail.summary.id);
  }

  // --- A chat ---------------------------------------------------------------------------------------------------

  async openConversation(id) {
    const cur = { id, keys: new Map(), messages: [], contents: new Map(), lastSeq: 0, hasEarlier: false };
    this.current = cur;
    this.renderList();
    this.pane.replaceChildren(el('p', { class: 'hint chat-empty' }, this.t.loading));
    try {
      await this.loadDetail(cur);
      const page = await this.json('GET', `/conversations/${id}/messages`);
      if (this.current !== cur) {
        return;
      }
      await this.take(cur, page.messages);
      cur.hasEarlier = page.hasEarlier;
      cur.lastSeq = page.lastSeq;
      await this.noteCodes(cur);
      this.renderChat(cur);
      this.markRead(cur);
    } catch (error) {
      if (this.current === cur) {
        this.pane.replaceChildren(this.alert(error));
      }
    }
  }

  // Compares each member's security code with the one this browser saw in this chat before. The chat's key is given
  // to a member with new chat keys without asking; this tells the member that it happened, also when the portal's own
  // line about it is missing. Nothing is asked: a small notice, as other chat apps give.
  async noteCodes(cur) {
    const name = 'cantibeam-chat-codes-' + this.me;
    let seen = {};
    try {
      seen = JSON.parse(localStorage.getItem(name) || '{}') || {};
    } catch {
      seen = {}; // No storage (a private window), or not ours: as if nothing was seen.
    }
    cur.codeChanges = cur.codeChanges || [];
    let changed = false;
    for (const member of cur.detail.members.filter((m) => m.userId !== this.me && m.publicKey)) {
      let code;
      try {
        code = (await cx.securityCode(member.publicKey)).replaceAll(' ', '');
      } catch {
        continue; // No key that can be read: nothing to compare.
      }
      const key = cur.id + member.userId;
      const before = seen[key];
      if (before && before.code === code) {
        continue;
      }
      if (before) {
        // The chat's own line about the new chat password already says it; only a change without one is news.
        const told = cur.messages.some((m) => m.event === 'newkeys' && m.senderId === member.userId && m.seq > before.seq);
        if (!told && !cur.codeChanges.includes(member.name)) {
          cur.codeChanges.push(member.name);
        }
      }
      delete seen[key];
      seen[key] = { code, seq: cur.lastSeq };
      changed = true;
    }
    if (changed) {
      const keys = Object.keys(seen);
      keys.slice(0, Math.max(0, keys.length - 1000)).forEach((k) => delete seen[k]);
      try {
        localStorage.setItem(name, JSON.stringify(seen));
      } catch {
        // No storage: the notice then comes again next time, which does no harm.
      }
    }
  }

  async take(cur, messages) {
    for (const message of messages) {
      if (cur.messages.some((m) => m.id === message.id)) {
        continue;
      }
      if (message.kind === 'text' && !message.deleted) {
        const key = cur.keys.get(message.keyVersion);
        cur.contents.set(message.id, key ? await cx.decrypt(key, cur.id, message) : null);
      }
      cur.messages.push(message);
    }
    cur.messages.sort((a, b) => a.seq - b.seq);
  }

  async fetchNew() {
    const cur = this.current;
    let page;
    let system = false;
    do {
      page = await this.json('GET', `/conversations/${cur.id}/messages?after=${cur.lastSeq}`);
      if (this.current !== cur) {
        return;
      }
      system = system || page.messages.some((m) => m.kind === 'system');
      if (page.messages.some((m) => !cur.keys.has(m.keyVersion))) {
        await this.loadDetail(cur);
      }
      await this.take(cur, page.messages);
      cur.lastSeq = page.messages.length > 0 ? page.messages[page.messages.length - 1].seq : page.lastSeq;
      for (const id of page.deleted) {
        const gone = cur.messages.find((m) => m.id === id);
        if (gone) {
          gone.deleted = true;
        }
      }
    } while (page.messages.length > 0 && cur.lastSeq < page.lastSeq);
    if (system) {
      await this.loadDetail(cur); // Members or the name changed.
    }
    await this.noteCodes(cur);
    const list = this.messagesNode;
    const atEnd = list && list.scrollHeight - list.scrollTop - list.clientHeight < 80;
    this.renderChat(cur, !atEnd);
    this.markRead(cur);
  }

  markRead(cur) {
    const row = this.conversations.find((c) => c.id === cur.id);
    if (row && (row.unread > 0 || row.lastSeq < cur.lastSeq)) {
      row.unread = 0;
      this.json('POST', `/conversations/${cur.id}/read`, { seq: cur.lastSeq }).catch(() => {});
      this.renderList();
    }
  }

  renderChat(cur, keepScroll) {
    const t = this.t;
    const summary = cur.detail.summary;
    const canWrite = cur.keys.has(cur.detail.keyVersion) || cur.detail.needsRekey;
    const before = this.messagesNode?.scrollTop;
    const draft = this.pane.querySelector('#chat-text')?.value ?? '';
    this.messagesNode = el('ol', { class: 'chat-messages', 'aria-live': 'polite' },
      cur.hasEarlier && el('li', { class: 'chat-msg system' }, el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.loadEarlier(cur) }, t.earlier)),
      ...this.messageNodes(cur));
    const text = el('textarea', { id: 'chat-text', rows: 1, maxlength: 4000, 'aria-label': t.message, placeholder: t.message, disabled: !canWrite });
    text.value = draft;
    const file = el('input', { type: 'file', class: 'visually-hidden', id: 'chat-file', onchange: () => this.sendFile(cur, file, text) });
    const note = el('div', { class: 'chat-note' }, !canWrite && el('p', { class: 'hint' }, t.waitingKey));
    this.noteNode = note;
    const submit = async (event) => {
      event?.preventDefault();
      const words = text.value.trim();
      if (words.length === 0) {
        return;
      }
      text.value = '';
      await this.send(cur, { t: words }, null, () => { text.value = words; });
    };
    text.addEventListener('keydown', (event) => {
      if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
        submit(event);
      }
    });
    this.pane.replaceChildren(
      el('header', { class: 'chat-head' },
        this.avatar(summary.name, summary.otherUserId, summary.photoVersion),
        el('div', { class: 'chat-head-main' },
          el('h2', null, summary.name),
          el('p', { class: 'hint' }, summary.expiresOn ? fmt(t.expires, this.day(summary.expiresOn)) : t.encrypted)),
        el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.showInfo(cur) }, t.info)),
      this.messagesNode,
      note,
      el('form', { class: 'chat-compose', onsubmit: submit },
        el('label', { class: 'btn btn-small' + (canWrite ? '' : ' is-disabled'), for: canWrite ? 'chat-file' : null }, t.attach), file,
        text,
        el('button', { type: 'submit', class: 'btn btn-primary', disabled: !canWrite }, t.send)));
    this.messagesNode.scrollTop = keepScroll ? before : this.messagesNode.scrollHeight;
    if (canWrite && !keepScroll) {
      text.focus();
    }
  }

  messageNodes(cur) {
    const t = this.t;
    const group = cur.detail.summary.kind === 'group';
    const time = new Intl.DateTimeFormat(this.cfg.locale, { hour: '2-digit', minute: '2-digit' });
    const nodes = [];
    let lastDay = '';
    for (const m of cur.messages) {
      const sent = new Date(m.sentAt);
      const day = sent.toDateString();
      if (day !== lastDay) {
        lastDay = day;
        nodes.push(el('li', { class: 'chat-msg system chat-day' }, new Intl.DateTimeFormat(this.cfg.locale, { weekday: 'long', day: 'numeric', month: 'long' }).format(sent)));
      }
      if (m.kind === 'system') {
        const who = m.senderId === this.me ? t.you : m.senderName;
        const line = { created: t.sysCreated, added: t.sysAdded, removed: t.sysRemoved, left: t.sysLeft, renamed: t.sysRenamed, newkeys: t.sysNewKeys }[m.event];
        if (line) {
          nodes.push(el('li', { class: 'chat-msg system' }, m.event === 'left' || m.event === 'newkeys' ? fmt(line, m.subject) : fmt(line, who, m.subject)));
        }
        continue;
      }
      const mine = m.senderId === this.me;
      if (!mine && this.blocked.has(m.senderId)) {
        // Someone this member blocked: the message is left out, only its place shows.
        nodes.push(el('li', { class: 'chat-msg theirs' }, el('div', { class: 'chat-bubble' }, el('p', { class: 'chat-text hint' }, t.blockedMessage))));
        continue;
      }
      const content = cur.contents.get(m.id);
      const bubble = el('div', { class: 'chat-bubble' }, group && !mine && el('span', { class: 'chat-sender' }, m.senderName));
      if (m.deleted) {
        bubble.append(el('p', { class: 'chat-text hint' }, t.deleted));
      } else if (!content) {
        bubble.append(el('p', { class: 'chat-text hint' }, cur.keys.has(m.keyVersion) ? t.unreadable : t.waitingKey));
      } else {
        if (content.f) {
          bubble.append(this.fileNode(content.f));
        }
        if (content.t) {
          bubble.append(el('p', { class: 'chat-text' }, content.t));
        }
      }
      const foot = el('span', { class: 'chat-time' }, time.format(sent));
      if (!m.deleted && (mine || cur.detail.isAdmin)) {
        const remove = el('button', { type: 'button', class: 'link-button', onclick: () => {
          if (remove.dataset.sure) {
            this.deleteMessage(cur, m);
          } else {
            remove.dataset.sure = '1';
            remove.textContent = t.confirmDelete;
          }
        } }, t.delete);
        foot.append(' · ', remove);
      }
      if (!m.deleted && !mine && m.senderId) {
        foot.append(' · ', el('button', { type: 'button', class: 'link-button', onclick: () =>
          this.showReport(cur, { userId: m.senderId, name: m.senderName, messageId: m.id, text: content ? content.t || (content.f ? content.f.n : '') : '' }) }, t.report));
      }
      bubble.append(foot);
      nodes.push(el('li', { class: 'chat-msg ' + (mine ? 'mine' : 'theirs') }, bubble));
    }
    for (const name of cur.codeChanges || []) {
      nodes.push(el('li', { class: 'chat-msg system chat-code-changed' }, fmt(t.codeChanged, name)));
    }
    return nodes;
  }

  fileNode(file) {
    const t = this.t;
    const size = file.s >= 1048576 ? (file.s / 1048576).toFixed(1) + ' MB' : Math.max(1, Math.round(file.s / 1024)) + ' kB';
    const status = el('span', { class: 'hint' });
    const card = el('div', { class: 'chat-file' });
    const fetchPlain = async () => {
      const answer = await this.api('GET', `/files/${file.id}`).catch(() => null);
      const plain = answer && await cx.decryptFile(await answer.arrayBuffer(), file.k, file.i);
      if (!plain) {
        status.textContent = t.fileGone;
      }
      return plain;
    };
    const preview = PREVIEW_TYPES.includes(file.m) && file.s <= PREVIEW_BYTES;
    if (preview) {
      // Decrypted here and shown from memory; the type is one of the plain picture types above.
      const picture = el('img', { class: 'chat-picture', alt: file.n });
      fetchPlain().then((plain) => {
        if (plain && !this.stopped) {
          const url = URL.createObjectURL(new Blob([plain], { type: file.m }));
          this.urls.push(url);
          picture.src = url;
        }
      });
      card.append(picture);
    }
    card.append(
      el('span', { class: 'chat-file-name' }, file.n), ' ', el('span', { class: 'hint' }, size), ' ',
      el('button', { type: 'button', class: 'btn btn-small', onclick: async () => {
        const plain = await fetchPlain();
        if (plain) {
          // Always saved as a file, never opened by the browser as a page.
          const url = URL.createObjectURL(new Blob([plain], { type: 'application/octet-stream' }));
          const link = el('a', { href: url, download: file.n });
          link.click();
          setTimeout(() => URL.revokeObjectURL(url), 60000);
        }
      } }, t.download), ' ', status);
    return card;
  }

  async loadEarlier(cur) {
    const first = cur.messages[0];
    const page = await this.json('GET', `/conversations/${cur.id}/messages?before=${first ? first.seq : 1}`);
    await this.take(cur, page.messages);
    cur.hasEarlier = page.hasEarlier;
    const list = this.messagesNode;
    const fromEnd = list.scrollHeight - list.scrollTop;
    this.renderChat(cur, true);
    this.messagesNode.scrollTop = this.messagesNode.scrollHeight - fromEnd;
  }

  async send(cur, content, fileId, undo) {
    const id = crypto.randomUUID();
    try {
      for (let attempt = 0; ; attempt++) {
        if (cur.detail.needsRekey) {
          await this.rekey(cur).catch(() => this.loadDetail(cur));
        }
        const version = cur.detail.keyVersion;
        const key = cur.keys.get(version);
        if (!key) {
          throw new Error(this.t.waitingKey);
        }
        const body = await cx.encrypt(key, cur.id, version, this.me, content);
        try {
          const message = await this.json('POST', `/conversations/${cur.id}/messages`, { id, keyVersion: version, body, fileId });
          await this.take(cur, [message]); // The next round reads on from where it was, so nothing written in between is skipped.
          break;
        } catch (error) {
          if (error.status !== 409 || attempt >= 2) {
            throw error;
          }
          await this.loadDetail(cur); // The chat's key changed: encrypt again with the new one.
        }
      }
      if (this.current === cur) {
        this.renderChat(cur);
      }
      // What others wrote in between comes with the next round.
      const row = this.conversations.find((c) => c.id === cur.id);
      if (row) {
        row.lastMessageAt = new Date().toISOString();
      }
    } catch (error) {
      undo?.();
      this.noteNode?.replaceChildren(this.alert(error));
    }
  }

  async sendFile(cur, input, text) {
    const file = input.files?.[0];
    input.value = '';
    if (!file) {
      return;
    }
    const max = this.account.maxFileBytes - 64;
    if (file.size > max) {
      this.noteNode.replaceChildren(this.alert(new Error(fmt(this.t.fileTooLarge, Math.floor(max / 1048576)))));
      return;
    }
    this.noteNode.replaceChildren(el('p', { class: 'hint', role: 'status' }, fmt(this.t.sending, file.name)));
    try {
      const sealed = await cx.encryptFile(await file.arrayBuffer());
      const stored = await this.json('POST', `/conversations/${cur.id}/files`, undefined, sealed.cipher);
      const words = text.value.trim();
      text.value = '';
      await this.send(cur, { t: words, f: { id: stored.id, n: file.name, m: file.type || 'application/octet-stream', s: file.size, k: sealed.key, i: sealed.iv } }, stored.id,
        () => { text.value = words; });
    } catch (error) {
      this.noteNode.replaceChildren(this.alert(error));
    }
  }

  async deleteMessage(cur, message) {
    try {
      await this.json('DELETE', `/messages/${message.id}`);
      message.deleted = true;
      this.renderChat(cur, true);
    } catch (error) {
      this.noteNode.replaceChildren(this.alert(error));
    }
  }

  // --- Starting chats -------------------------------------------------------------------------------------------

  showNewChat() {
    const t = this.t;
    const note = el('div');
    const others = this.people.filter((p) => p.id !== this.me);
    this.panel(t.newChat, note, el('p', { class: 'hint' }, t.pickPerson),
      el('ul', { class: 'chat-rows' }, others.map((p) => el('li', null, el('button', {
        type: 'button', class: 'chat-row',
        onclick: () => this.create('direct', null, [p.id]).catch((error) => note.replaceChildren(this.alert(error))),
      }, this.avatar(p.name, p.id, p.photoVersion), el('span', { class: 'chat-row-main' },
        el('span', { class: 'chat-row-name' }, p.name), !p.publicKey && el('span', { class: 'chat-row-sub' }, t.noKeyYet)))))));
  }

  showNewGroup(service) {
    const t = this.t;
    const note = el('div');
    const name = el('input', { id: 'chat-group-name', type: 'text', maxlength: 100, required: true });
    const boxes = this.people.filter((p) => p.id !== this.me).map((p) => ({ person: p, box: el('input', { type: 'checkbox', value: p.id }) }));
    const pick = el('select', { id: 'chat-group-service' },
      el('option', { value: '' }, t.noService),
      this.services.map((s) => el('option', { value: s.id }, `${this.day(s.date)} · ${s.title}`)));
    const apply = () => {
      const chosen = this.services.find((s) => s.id === pick.value);
      if (chosen) {
        name.value = name.value || chosen.title;
        boxes.forEach((b) => { b.box.checked = b.box.checked || chosen.memberIds.includes(b.person.id); });
      }
    };
    pick.addEventListener('change', apply);
    if (service) {
      pick.value = service.id;
      apply();
    }
    const button = el('button', { type: 'submit', class: 'btn btn-primary' }, t.create);
    this.panel(t.newGroup, el('form', {
      onsubmit: async (event) => {
        event.preventDefault();
        button.disabled = true;
        try {
          await this.create('group', name.value, boxes.filter((b) => b.box.checked).map((b) => b.person.id), pick.value);
        } catch (error) {
          button.disabled = false;
          note.replaceChildren(this.alert(error));
        }
      },
    },
      note,
      el('div', { class: 'field' }, el('label', { for: 'chat-group-name' }, t.groupName), name),
      el('div', { class: 'field' }, el('label', { for: 'chat-group-service' }, t.forService), pick, el('p', { class: 'hint' }, t.serviceHint)),
      el('fieldset', { class: 'field' }, el('legend', null, t.members),
        boxes.map((b) => el('label', { class: 'check' }, b.box, ' ', b.person.name))),
      el('div', { class: 'actions' }, button)));
    name.focus();
  }

  // --- About a chat ---------------------------------------------------------------------------------------------

  async showInfo(cur) {
    const t = this.t;
    const detail = cur.detail;
    const group = detail.summary.kind === 'group';
    const note = el('div');
    const act = async (work) => {
      try {
        await work();
        await this.loadDetail(cur);
        await this.refreshList();
        this.showInfo(cur);
      } catch (error) {
        note.replaceChildren(this.alert(error));
      }
    };
    const gone = async (work) => {
      try {
        await work();
        this.current = null;
        await Promise.all([this.refreshList(), this.loadChoices()]);
        this.showEmptyPane();
      } catch (error) {
        note.replaceChildren(this.alert(error));
      }
    };
    const sure = (label, work, danger) => {
      const button = el('button', { type: 'button', class: 'btn btn-small' + (danger ? ' btn-danger' : ''), onclick: () => {
        if (button.dataset.sure) {
          work();
        } else {
          button.dataset.sure = '1';
          button.textContent = t.confirm;
        }
      } }, label);
      return button;
    };
    const rows = [];
    for (const m of detail.members) {
      const code = m.publicKey ? await cx.securityCode(m.publicKey) : null;
      rows.push(el('li', { class: 'chat-member' },
        this.avatar(m.name, m.userId, m.photoVersion),
        el('span', { class: 'chat-row-main' },
          el('span', { class: 'chat-row-name' }, m.userId === this.me ? fmt(t.youNamed, m.name) : m.name, m.isAdmin && el('span', { class: 'pill' }, t.admin)),
          el('span', { class: 'chat-row-sub' }, code ? `${t.securityCode}: ${code}` : t.noKeyYet)),
        m.userId !== this.me && el('span', { class: 'actions' },
          group && detail.isAdmin && el('button', { type: 'button', class: 'btn btn-small', onclick: () => act(() => this.json('PATCH', `/conversations/${cur.id}/members/${m.userId}`, { isAdmin: !m.isAdmin })) },
            m.isAdmin ? t.removeAdmin : t.makeAdmin),
          group && detail.isAdmin && sure(t.remove, () => act(() => this.json('DELETE', `/conversations/${cur.id}/members/${m.userId}`))),
          el('button', { type: 'button', class: 'btn btn-small', onclick: () => act(() => this.setBlocked(m.userId, !this.blocked.has(m.userId))) },
            this.blocked.has(m.userId) ? t.unblock : t.block),
          el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.showReport(cur, { userId: m.userId, name: m.name }) }, t.report))));
    }
    const body = [note];
    if (detail.summary.expiresOn) {
      body.push(el('p', { class: 'hint' }, fmt(t.expires, this.day(detail.summary.expiresOn))));
    }
    if (group && detail.isAdmin) {
      const name = el('input', { id: 'chat-rename', type: 'text', maxlength: 100, required: true, value: detail.summary.name });
      body.push(el('form', { class: 'field chat-inline', onsubmit: (event) => { event.preventDefault(); act(() => this.json('PATCH', `/conversations/${cur.id}`, { name: name.value })); } },
        el('label', { for: 'chat-rename' }, t.groupName), name, el('button', { type: 'submit', class: 'btn btn-small' }, t.rename)));
    }
    body.push(el('h3', null, t.members), el('ul', { class: 'chat-rows' }, rows), el('p', { class: 'hint' }, t.securityHint), el('p', { class: 'hint' }, t.blockHint));
    if (group && detail.isAdmin) {
      const inside = detail.members.map((m) => m.userId);
      const outside = this.people.filter((p) => !inside.includes(p.id));
      if (outside.length > 0) {
        const pick = el('select', { id: 'chat-add' }, outside.map((p) => el('option', { value: p.id }, p.name)));
        body.push(el('form', { class: 'field chat-inline', onsubmit: (event) => {
          event.preventDefault();
          act(async () => {
            const person = outside.find((p) => p.id === pick.value);
            const key = cur.keys.get(detail.keyVersion);
            const envelope = key && person.publicKey && !detail.needsRekey ? await cx.tryWrapKey(key, person.publicKey, cur.id, detail.keyVersion) : null;
            await this.json('POST', `/conversations/${cur.id}/members`, { userId: person.id, envelope });
          });
        } }, el('label', { for: 'chat-add' }, t.addMember), pick, el('button', { type: 'submit', class: 'btn btn-small' }, t.add)));
      }
    }
    if (group) {
      body.push(el('div', { class: 'actions' },
        sure(t.leave, () => gone(() => this.json('DELETE', `/conversations/${cur.id}/members/${this.me}`))),
        detail.isAdmin && sure(t.deleteGroup, () => gone(() => this.json('DELETE', `/conversations/${cur.id}`)), true)));
    }
    this.pane.replaceChildren(
      el('header', { class: 'chat-head' }, el('button', { type: 'button', class: 'btn btn-small', onclick: () => this.renderChat(cur) }, t.back), el('h2', null, detail.summary.name)),
      el('div', { class: 'chat-panel' }, ...body));
  }

  // --- Blocking and reporting -----------------------------------------------------------------------------------

  async setBlocked(userId, blocked) {
    await this.json(blocked ? 'PUT' : 'DELETE', `/blocks/${userId}`);
    if (blocked) {
      this.blocked.add(userId);
    } else {
      this.blocked.delete(userId);
    }
  }

  // Reports a member, or one message of theirs, to the people who run the portal. The portal cannot read a
  // message, so its text only goes along when the person leaves that ticked.
  showReport(cur, target) {
    const t = this.t;
    const note = el('div');
    const reason = el('select', { id: 'chat-report-reason' },
      [['spam', t.reasonSpam], ['harassment', t.reasonHarassment], ['inappropriate', t.reasonInappropriate], ['other', t.reasonOther]]
        .map(([value, text]) => el('option', { value }, text)));
    const details = el('textarea', { id: 'chat-report-details', rows: 3, maxlength: 1000 });
    const withText = el('input', { id: 'chat-report-text', type: 'checkbox', checked: true });
    const send = el('button', { type: 'submit', class: 'btn btn-primary' }, t.sendReport);
    const back = () => this.renderChat(cur);
    const form = el('form', { class: 'chat-form', onsubmit: async (event) => {
      event.preventDefault();
      send.disabled = true;
      try {
        await this.json('POST', '/reports', {
          conversationId: cur.id, userId: target.userId, messageId: target.messageId || null, reason: reason.value, details: details.value,
          quote: target.messageId && target.text && withText.checked ? target.text : null });
        const done = [el('p', { class: 'alert alert-ok', role: 'status' }, t.reportSent)];
        if (!this.blocked.has(target.userId)) {
          const block = el('button', { type: 'button', class: 'btn', onclick: async () => {
            try {
              await this.setBlocked(target.userId, true);
              back();
            } catch (error) {
              note.replaceChildren(this.alert(error));
            }
          } }, fmt(t.blockNamed, target.name));
          done.push(el('p', { class: 'hint' }, t.blockHint), el('div', { class: 'actions' }, block));
        }
        form.replaceWith(note, ...done);
      } catch (error) {
        send.disabled = false;
        note.replaceChildren(this.alert(error));
      }
    } },
      el('p', { class: 'hint' }, t.reportIntro),
      el('div', { class: 'field' }, el('label', { for: 'chat-report-reason' }, t.reportReason), reason),
      el('div', { class: 'field' }, el('label', { for: 'chat-report-details' }, t.reportDetails), details),
      target.messageId && target.text && el('div', { class: 'field' },
        el('blockquote', { class: 'chat-quote' }, target.text),
        el('label', { class: 'check' }, withText, ' ', t.reportWithText)),
      el('div', { class: 'actions' }, send));
    this.pane.replaceChildren(
      el('header', { class: 'chat-head' }, el('button', { type: 'button', class: 'btn btn-small', onclick: back }, t.back), el('h2', null, fmt(t.reportTitle, target.name))),
      el('div', { class: 'chat-panel' }, note, form));
  }

  // --- Settings -------------------------------------------------------------------------------------------------

  async showSettings() {
    const t = this.t;
    const note = el('div');
    const old = el('input', { id: 'chat-old', type: 'password', autocomplete: 'current-password', required: true });
    const next = el('input', { id: 'chat-new', type: 'password', autocomplete: 'new-password', required: true, minlength: 8 });
    const again = el('input', { id: 'chat-new2', type: 'password', autocomplete: 'new-password', required: true, minlength: 8 });
    const code = await cx.securityCode(this.account.identity.publicKey);
    this.panel(t.settings, note,
      el('p', null, el('a', { href: '/account/profile' }, t.profile)),
      el('h3', null, t.securityCode), el('p', { class: 'chat-code' }, code), el('p', { class: 'hint' }, t.securityHint),
      el('h3', null, t.changePassword),
      el('form', {
        onsubmit: async (event) => {
          event.preventDefault();
          try {
            if (next.value.length < 8) {
              throw new Error(t.passwordShort);
            }
            if (next.value !== again.value) {
              throw new Error(t.passwordDiffer);
            }
            const pkcs8 = await cx.unlock(this.account.identity, old.value);
            if (!pkcs8) {
              throw new Error(t.wrongPassword);
            }
            const wrapped = await cx.wrapPrivate(pkcs8, this.account.identity.publicKey, next.value);
            this.account = await this.json('PUT', '/identity', { ...wrapped, replace: false });
            old.value = next.value = again.value = '';
            note.replaceChildren(el('p', { class: 'alert alert-ok', role: 'status' }, t.passwordChanged));
          } catch (error) {
            note.replaceChildren(this.alert(error));
          }
        },
      },
        el('div', { class: 'field' }, el('label', { for: 'chat-old' }, t.currentPassword), old),
        el('div', { class: 'field' }, el('label', { for: 'chat-new' }, t.newPassword), next),
        el('div', { class: 'field' }, el('label', { for: 'chat-new2' }, t.passwordAgain), again),
        el('div', { class: 'actions' }, el('button', { type: 'submit', class: 'btn' }, t.changePassword))),
      el('h3', null, t.lock), el('p', { class: 'hint' }, t.lockHint),
      el('button', { type: 'button', class: 'btn', onclick: async () => {
        memoryKeys.delete(this.me);
        await keyStore.remove(this.me);
        this.privateKey = null;
        clearTimeout(this.timer);
        this.showUnlock();
      } }, t.lock));
  }
}
