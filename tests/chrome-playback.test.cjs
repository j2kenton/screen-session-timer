const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const root = path.join(__dirname, "../chrome");
const { watchSite, isAdvancing } = require("../chrome/playback.js");

assert.equal(watchSite("https://www.youtube.com/watch?v=abc"), "youtube");
assert.equal(watchSite("https://www.youtube.com/shorts/abc"), "youtube");
assert.equal(watchSite("https://www.youtube.com/"), "");
assert.equal(watchSite("https://www.youtubekids.com/watch?v=abc"), "youtube-kids");
assert.equal(watchSite("https://www.netflix.com/watch/123"), "netflix");
assert.equal(watchSite("https://www.netflix.com/browse"), "");
assert.equal(watchSite("https://meet.google.com/abc"), "");
assert.equal(watchSite("https://youtube.com.example.com/watch?v=abc"), "");
assert.equal(isAdvancing({ paused: false, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 1500), true);
assert.equal(isAdvancing({ paused: true, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 1500), false);
assert.equal(isAdvancing({ paused: false, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 3000), false);

async function workerTest() {
  const listeners = {};
  const event = label => ({ addListener(callback) { listeners[label] = callback; } });
  const sent = [];
  let focused = true;
  let tab = { id: 7, url: "https://www.youtube.com/watch?v=abc" };
  let now = 1000;
  const context = vm.createContext({
    URL,
    Date: { now: () => now },
    chrome: {
      runtime: {
        onMessage: event("message"),
        connectNative: () => ({ onDisconnect: event("disconnect"), postMessage: message => sent.push(message.site) })
      },
      windows: {
        getLastFocused: async () => ({ id: 1, focused }),
        onFocusChanged: event("focus")
      },
      tabs: {
        query: async () => [tab],
        onActivated: event("activated"), onUpdated: event("updated"), onRemoved: event("removed")
      }
    },
    importScripts: () => vm.runInContext(fs.readFileSync(path.join(root, "playback.js"), "utf8"), context),
    setInterval: callback => { listeners.tick = callback; }
  });
  vm.runInContext(fs.readFileSync(path.join(root, "worker.js"), "utf8"), context);
  const settled = () => new Promise(resolve => setImmediate(resolve));
  const update = async (label, ...args) => { listeners[label](...args); await settled(); };
  const playing = { type: "playback", playing: true };
  await update("message", playing, { tab, frameId: 0 });
  assert.equal(sent.at(-1), "youtube");
  tab = { id: 8, url: "https://meet.google.com/abc" };
  await update("activated");
  assert.equal(sent.at(-1), "");
  await update("message", playing, { tab, frameId: 3 });
  assert.equal(sent.at(-1), "", "A YouTube frame in a video call must not count");
  tab = { id: 9, url: "https://www.youtubekids.com/watch?v=abc" };
  await update("message", playing, { tab, frameId: 4 });
  assert.equal(sent.at(-1), "youtube-kids");
  focused = false;
  await update("focus");
  assert.equal(sent.at(-1), "");
  focused = true;
  await update("focus");
  assert.equal(sent.at(-1), "youtube-kids");
  await update("message", { type: "playback", playing: false }, { tab, frameId: 4 });
  assert.equal(sent.at(-1), "");
  tab = { id: 10, url: "https://www.netflix.com/watch/123" };
  await update("message", playing, { tab, frameId: 0 });
  assert.equal(sent.at(-1), "netflix");
  now += 3000;
  await update("tick");
  assert.equal(sent.at(-1), "");
}

workerTest().then(() => console.log("PASSED: Chrome playback, focus, pause, video-call exclusion, and expiry."), error => {
  console.error(error);
  process.exitCode = 1;
});
