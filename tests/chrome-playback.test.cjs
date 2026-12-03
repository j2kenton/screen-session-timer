const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const root = path.join(__dirname, "../chrome");
const { watchSite, isAdvancing } = require("../chrome/playback.js");

assert.equal(watchSite("https://www.youtube.com/watch?v=abc"), "youtube");
assert.equal(watchSite("https://www.youtube.com/shorts/abc"), "youtube");
assert.equal(watchSite("https://www.youtube.com/"), "youtube");
assert.equal(watchSite("https://www.youtube.com/feed/subscriptions"), "youtube");
assert.equal(watchSite("https://www.youtube.com/results?search_query=example"), "youtube");
assert.equal(watchSite("https://studio.youtube.com/"), "");
assert.equal(watchSite("https://www.youtubekids.com/watch?v=abc"), "youtube-kids");
assert.equal(watchSite("https://www.netflix.com/watch/123"), "netflix");
assert.equal(watchSite("https://www.netflix.com/browse"), "");
assert.equal(watchSite("https://meet.google.com/abc"), "");
assert.equal(watchSite("https://youtube.com.example.com/watch?v=abc"), "");
assert.equal(isAdvancing({ paused: false, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 1500), true);
assert.equal(isAdvancing({ paused: true, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 1500), false);
assert.equal(isAdvancing({ paused: false, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 3000), false);

function hiddenContentTest() {
  const listeners = {};
  const sent = [];
  const video = { paused: false, muted: true, readyState: 4, videoWidth: 720, currentTime: 0 };
  let videos = [];
  let now = 1000;
  const context = vm.createContext({
    document: {
      hidden: true,
      querySelectorAll: () => videos,
      addEventListener: (name, callback) => { listeners[name] = callback; }
    },
    window: { addEventListener() {} },
    chrome: { runtime: { sendMessage: async message => sent.push(message.playing) } },
    performance: { now: () => now },
    setInterval: callback => { listeners.tick = callback; },
    isAdvancing
  });
  vm.runInContext(fs.readFileSync(path.join(root, "content.js"), "utf8"), context);
  listeners.tick();
  assert.deepEqual(sent, [], "Browsing thumbnails without a playing video must stay idle");
  videos = [video];
  listeners.tick();
  now += 250;
  video.currentTime = 0.25;
  listeners.timeupdate({ type: "timeupdate" });
  assert.deepEqual(sent, [true], "Advancing playback counts while muted or hidden");
  now += 750;
  video.currentTime = 1;
  listeners.timeupdate({ type: "timeupdate" });
  assert.deepEqual(sent, [true, true], "Media events should sustain hidden playback without timer ticks");
  video.paused = true;
  listeners.pause({ type: "pause" });
  assert.deepEqual(sent, [true, true, false], "Pausing should send an immediate stop");
}

async function workerTest() {
  const listeners = {};
  const event = label => ({ addListener(callback) { listeners[label] = callback; } });
  const sent = [];
  const youtube = { id: 7, url: "https://www.youtube.com/watch?v=abc", active: false };
  const meet = { id: 8, url: "https://meet.google.com/abc", active: true };
  const kids = { id: 9, url: "https://www.youtubekids.com/watch?v=abc", active: false };
  const netflix = { id: 10, url: "https://www.netflix.com/watch/123", active: false };
  const feed = { id: 11, url: "https://www.youtube.com/", active: true };
  const tabs = new Map([youtube, meet, kids, netflix, feed].map(tab => [tab.id, tab]));
  let now = 1000;
  const context = vm.createContext({
    URL,
    Date: { now: () => now },
    chrome: {
      runtime: {
        onMessage: event("message"),
        connectNative: () => ({ onDisconnect: event("disconnect"), postMessage: message => sent.push(message.site) })
      },
      tabs: {
        get: async id => tabs.get(id),
        onUpdated: event("updated"), onRemoved: event("removed")
      }
    },
    importScripts: () => vm.runInContext(fs.readFileSync(path.join(root, "playback.js"), "utf8"), context),
    setInterval: callback => { listeners.tick = callback; }
  });
  vm.runInContext(fs.readFileSync(path.join(root, "worker.js"), "utf8"), context);
  const settled = () => new Promise(resolve => setImmediate(resolve));
  const update = async (label, ...args) => { listeners[label](...args); await settled(); };
  const playing = { type: "playback", playing: true };
  await update("tick");
  assert.deepEqual(sent, [], "An idle YouTube feed should not start the timer");
  await update("message", playing, { tab: feed, frameId: 0 });
  assert.equal(sent.at(-1), "youtube", "Count inline playback while the tab URL stays on YouTube Home");
  await update("message", { type: "playback", playing: false }, { tab: feed, frameId: 0 });
  assert.equal(sent.at(-1), "", "Closing an inline player should stop the timer");
  await update("message", playing, { tab: youtube, frameId: 0 });
  assert.equal(sent.at(-1), "youtube", "A background YouTube tab should count");
  await update("message", playing, { tab: meet, frameId: 3 });
  assert.equal(sent.at(-1), "youtube", "A foreground call does not hide a separate playing video");
  await update("message", { type: "playback", playing: false }, { tab: youtube, frameId: 0 });
  assert.equal(sent.at(-1), "", "A YouTube frame in a video call must not count");
  await update("message", playing, { tab: kids, frameId: 4 });
  assert.equal(sent.at(-1), "youtube-kids");
  await update("removed", kids.id);
  assert.equal(sent.at(-1), "");
  await update("message", playing, { tab: netflix, frameId: 0 });
  assert.equal(sent.at(-1), "netflix");
  now += 3000;
  await update("tick");
  assert.equal(sent.at(-1), "");
}

hiddenContentTest();
workerTest().then(() => console.log("PASSED: YouTube inline playback, idle thumbnails, foreground and background playback, pause, call exclusion, and expiry."), error => {
  console.error(error);
  process.exitCode = 1;
});
