'use strict';

const fs = require('fs');
const net = require('net');
const path = require('path');
const crypto = require('crypto');
const game = 'readyornot';

function createHandler(api, { selectors, actions }) {
  const positive = value => Number.isSafeInteger(Number(value)) && Number(value) > 0 ? Number(value) : undefined;
  function snapshot() {
    const state = api.getState();
    const profile = selectors.activeProfile(state);
    if (profile?.gameId !== game || selectors.activeGameId(state) !== game)
      throw new Error('Select Ready or Not in Vortex.');
    const order = state.persistent.loadOrder?.[profile.id] ?? [];
    const rank = new Map(Array.isArray(order) ? order.map((entry, index) => [entry.id, index]) : []);
    const staging = selectors.installPathForGame(state, game);
    const mods = Object.entries(state.persistent.mods[game] || {})
      .filter(([, mod]) => mod?.state === 'installed' && mod.type !== 'collection')
      .map(([id, mod]) => {
        const a = mod.attributes || {};
        const nexus = a.source === 'nexus' || a.source === undefined;
        const sortable = mod.type === 'ue4-sortable-modtype';
        const folder = mod.installationPath;
        return { id, sortable, rank: sortable ? rank.get(id) : undefined,
          folder: typeof folder === 'string' && path.basename(folder) === folder ? folder : undefined,
          notes: typeof a.notes === 'string' ? a.notes : undefined,
          unlinked: a.mirrorgunUnlinked === true && !a.modId,
          nexusModId: nexus ? positive(a.modId) : undefined,
          nexusFileId: nexus ? positive(a.fileId) : undefined,
          version: a.version != null ? String(a.version) : undefined,
          author: typeof a.author === 'string' ? a.author : undefined,
          fileName: typeof a.fileName === 'string' ? a.fileName : undefined,
          size: positive(a.modSize), name: a.customFileName || a.logicalFileName || a.name || a.fileName || id,
          enabled: profile.modState?.[id]?.enabled === true };
      });
    const position = m => m.rank ?? (m.sortable ? Number.MAX_SAFE_INTEGER : Infinity);
    mods.sort((a, b) => position(a) - position(b));
    return { protocol: 3, profile: profile.id, name: profile.name, mods, staging };
  }

  function reorder(current, request) {
    const sortable = current.mods.filter(m => m.sortable);
    const ids = new Set(sortable.map(m => m.id));
    const wanted = request.ids;
    if (!Array.isArray(wanted) || wanted.length !== ids.size || new Set(wanted).size !== ids.size ||
        !wanted.every(id => ids.has(id)) || !sortable.every((m, i) => m.id === request.previous?.[i]))
      throw new Error('Load order changed. Refresh first.');
    const old = api.getState().persistent.loadOrder?.[current.profile] ?? [];
    if (!Array.isArray(old)) throw new Error('Unsupported load order.');
    const entries = new Map(old.map(e => [e.id, e]));
    const queue = wanted.map(id => entries.get(id) ??
      { id, modId: id, enabled: true, name: sortable.find(m => m.id === id).name });
    // Keep unrelated entries and any extra fields provided by the game extension.
    const next = old.map(e => ids.has(e.id) ? queue.shift() : e).concat(queue);
    if (next.some(e => !e)) throw new Error('Duplicate load order entry.');
    api.store.dispatch(actions.setFBLoadOrder(current.profile, next));
    api.store.dispatch(actions.setDeploymentNecessary(game, true));
  }

  function metadata(request) {
    if (request.op === 'rename' && typeof request.value === 'string' &&
        request.value.trim() && request.value.length <= 80)
      return { customFileName: request.value.trim() };
    if (request.op === 'notes' && typeof request.value === 'string')
      return { notes: request.value };
    if (request.op === 'link') {
      const value = request.value;
      if (value === null) return { source: 'other', modId: undefined, fileId: undefined, mirrorgunUnlinked: true };
      if (positive(value?.modId) && (value.fileId == null || positive(value.fileId)))
        return { source: 'nexus', modId: positive(value.modId), fileId: positive(value.fileId),
          downloadGame: game, mirrorgunUnlinked: false };
    }
    throw new Error('Invalid metadata.');

  }

  let busy = false;
  return async request => {
    const current = snapshot();
    if (request.op === 'list') return current;
    if (request.profile !== current.profile) throw new Error('Profile changed. Refresh first.');
    if (busy) throw new Error('Another operation is in progress.');
    busy = true;
    let installed;
    try {
      if (request.op === 'install') {
        const file = request.file;
        if (typeof file !== 'string' || !/^[a-z]:[\\/]/i.test(file) ||
            !/\.(zip|rar|7z)$/i.test(file) || !fs.statSync(file).isFile())
          throw new Error('Expected a local mod archive.');
        installed = await new Promise((resolve, reject) => {
          if (!api.events.emit('start-install', file, (error, id) => error ? reject(error) : resolve(id)))
            reject(new Error('No Vortex installer.'));
        });
      } else if (request.op === 'toggle' && typeof request.enabled === 'boolean'
          && current.mods.some(m => m.id === request.id)) {
        await actions.setModsEnabled(api, current.profile, [request.id], request.enabled);
      } else if (request.op === 'order') {
        reorder(current, request);
      } else if (current.mods.some(m => m.id === request.id)) {
        if (request.op === 'remove') {
          await new Promise((resolve, reject) => {
            if (!api.events.emit('remove-mod', game, request.id, err => err ? reject(err) : resolve()))
              reject(new Error('No Vortex uninstaller.'));
          });
        } else {
          api.store.dispatch(actions.setModAttributes(game, request.id, metadata(request)));
        }
      } else throw new Error('Invalid request or mod removed.');
      const result = snapshot();
      if (current.profile !== result.profile) throw new Error('Profile changed. Check Vortex.');
      return { ...result, installed };
    } finally {
      busy = false;
    }
  };
}

// One newline-delimited JSON request per connection. Publish a fresh, unguessable
// pipe name only inside the current user's local application data.
function listen(directory, handle) {
  const token = crypto.randomBytes(48).toString('hex');
  const server = net.createServer(socket => {
    socket.on('error', () => {});
    socket.setTimeout(5000, () => socket.destroy());
    socket.setEncoding('utf8');
    let input = '';
    socket.on('data', function receive(chunk) {
      input += chunk;
      if (input.length > 65536) return socket.destroy();
      if (!input.includes('\n')) return;
      socket.off('data', receive);
      socket.pause();
      socket.setTimeout(0);
      Promise.resolve().then(() => {
        const { secret, request } = JSON.parse(input);
        if (secret !== token.slice(32)) throw new Error('Invalid session.');
        return handle(request);
      })
        .catch(error => ({ error: error.message || String(error) }))
        .then(reply => socket.end(JSON.stringify(reply) + '\n', () => socket.destroy()));
    });
  });
  server.on('error', error => console.error('Mirrorgun', error));
  server.listen('\\\\.\\pipe\\Mirrorgun-' + token.slice(0, 32), () => {
    try {
      fs.mkdirSync(directory, { recursive: true });
      fs.writeFileSync(path.join(directory, 'vortex.pipe'), token);
    } catch (error) {
      server.close();
      console.error('Mirrorgun', error);
    }
  });
  return server;
}

function main(context) {
  context.once(() => {
    listen(path.join(process.env.LOCALAPPDATA, 'Mirrorgun'),
      createHandler(context.api, require('vortex-api')));
  });
  return true;
}
module.exports = { default: main, createHandler, listen };
