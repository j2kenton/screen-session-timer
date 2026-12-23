importScripts("playback.js");

const host = "com.roblox_session_timer.chrome";
const frames = new Map();
let nativePort;
let retryAfter = 0;
let previousKey;
let generation = 0;

// Every playing frame is reported with its detected language ("" when
// unknown). The desktop app decides which languages are free; if any
// playing video is not in a free language, the timer counts.
function send(entries) {
  const key = entries.map(entry => entry.site + "|" + entry.language).join(",");
  if (!nativePort && !entries.length) return;
  if (!nativePort && Date.now() >= retryAfter) {
    nativePort = chrome.runtime.connectNative(host);
    nativePort.onDisconnect.addListener(() => {
      void chrome.runtime.lastError;
      nativePort = undefined;
      previousKey = undefined;
      retryAfter = Date.now() + 3000;
    });
  }
  if (nativePort && (entries.length || key !== previousKey)) {
    nativePort.postMessage({ site: entries.length ? entries[0].site : "", entries });
    previousKey = key;
  }
}

async function update() {
  const current = ++generation;
  const cutoff = Date.now() - 2500;
  const active = [];
  for (const [id, entry] of frames) {
    if (entry.seen < cutoff) frames.delete(id);
    else active.push(entry);
  }
  const entries = [];
  const seen = new Set();
  await Promise.all(active.map(async entry => {
    let site = "";
    try { site = watchSite((await chrome.tabs.get(entry.tab)).url); }
    catch { site = ""; }
    if (!site) return;
    const language = normalizeLanguage(entry.language);
    const key = site + "|" + language;
    if (seen.has(key)) return;
    seen.add(key);
    entries.push({ site, language });
  }));
  entries.sort((a, b) => (a.site + a.language).localeCompare(b.site + b.language));
  if (generation === current) send(entries);
}

chrome.runtime.onMessage.addListener((message, sender) => {
  if (message.type !== "playback" || typeof message.playing !== "boolean" || !sender.tab) return;
  const key = sender.tab.id + ":" + sender.frameId;
  if (message.playing) frames.set(key, { tab: sender.tab.id, seen: Date.now(), language: message.language || "" });
  else frames.delete(key);
  void update();
});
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
