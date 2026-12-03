importScripts("playback.js");

const host = "com.roblox_session_timer.chrome";
const frames = new Map();
let nativePort;
let retryAfter = 0;
let previousSite;
let generation = 0;

function send(site) {
  if (!nativePort && !site) return;
  if (!nativePort && Date.now() >= retryAfter) {
    nativePort = chrome.runtime.connectNative(host);
    nativePort.onDisconnect.addListener(() => {
      void chrome.runtime.lastError;
      nativePort = undefined;
      previousSite = undefined;
      retryAfter = Date.now() + 3000;
    });
  }
  if (nativePort && (site || site !== previousSite)) {
    nativePort.postMessage({ site });
    previousSite = site;
  }
}

async function update() {
  const current = ++generation;
  const cutoff = Date.now() - 2500;
  let site = "";
  for (const [id, entry] of frames) {
    if (entry.seen < cutoff) frames.delete(id);
  }
  try {
    if (frames.size) {
      const window = await chrome.windows.getLastFocused();
      if (window.focused) {
        const [tab] = await chrome.tabs.query({ active: true, windowId: window.id });
        const allowed = tab && watchSite(tab.url);
        if (allowed && Array.from(frames.values()).some(entry => entry.tab === tab.id)) site = allowed;
      }
    }
  } catch { /* Chrome can close a tab or window during the query. */ }
  if (generation === current) send(site);
}

chrome.runtime.onMessage.addListener((message, sender) => {
  if (message.type !== "playback" || typeof message.playing !== "boolean" || !sender.tab) return;
  const key = sender.tab.id + ":" + sender.frameId;
  if (message.playing) frames.set(key, { tab: sender.tab.id, seen: Date.now() });
  else frames.delete(key);
  void update();
});
chrome.windows.onFocusChanged.addListener(() => { void update(); });
chrome.tabs.onActivated.addListener(() => { void update(); });
chrome.tabs.onUpdated.addListener((tab, change) => {
  if (change.url || change.status === "loading") {
    for (const [id, entry] of frames) if (entry.tab === tab) frames.delete(id);
    void update();
  }
});
chrome.tabs.onRemoved.addListener(tab => {
  for (const [id, entry] of frames) if (entry.tab === tab) frames.delete(id);
  void update();
});
setInterval(update, 1000);
