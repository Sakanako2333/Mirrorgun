// Windows integration fixture. Only Vortex is simulated, the extension and pipe are real.
const { createHandler, listen } = require('./index');
const { EventEmitter } = require('events');
const profile = { id: 'one', name: 'Test', gameId: 'readyornot', modState: {} };
const staging = process.argv[2];
const loadOrder = {};
function staged(installationPath) {
  const dir = require('path').join(staging, installationPath);
  require('fs').mkdirSync(dir);
  require('fs').writeFileSync(require('path').join(dir, 'RoNLogo.mp4'), 'test');
  return { installationPath, type: 'ue4-sortable-modtype', state: 'installed' };
}
const mods = { existing: { ...staged('existing'), attributes: { customFileName: '原有 mod', source: 'nexus', modId: '8812', fileId: 54321, author: 'Example', version: '1.1' } },
  partial: { state: 'installing' } };
const api = {
  getState: () => ({ persistent: { loadOrder, mods: { readyornot: mods } } }),
  store: { dispatch: action => action() },
  events: new EventEmitter()
};
api.events.on('start-install', (file, callback) => {
  mods.new = { ...staged('new'), attributes: { fileName: require('path').basename(file) } };
  callback(null, 'new');
});
api.events.on('remove-mod', (_, id, callback) => {
  delete mods[id];
  callback();
});
const vortex = {
  selectors: { installPathForGame: () => staging, activeProfile: () => profile, activeGameId: () => profile.gameId },
  actions: {
    setFBLoadOrder: (id, order) => () => { loadOrder[id] = order; },
    setDeploymentNecessary: () => () => {},
    setModAttributes: (_, id, attrs) => () => Object.assign(mods[id].attributes, attrs),
    setModsEnabled: async (_, id, [mod], enabled) => {
    if (id !== profile.id) throw new Error('wrong profile');
    profile.modState[mod] = { enabled };
  } }
};
listen(process.argv[2], createHandler(api, vortex));
setTimeout(() => process.exit(1), 120000);
