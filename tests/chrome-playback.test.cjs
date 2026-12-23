const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const root = path.join(__dirname, "../chrome");
const { watchSite, isAdvancing, normalizeLanguage, languageFromText, languageFromMetadata, currentVideoId } = require("../chrome/playback.js");

assert.equal(watchSite("https://www.youtube.com/watch?v=abc"), "youtube");
assert.equal(watchSite("https://www.youtube.com/shorts/abc"), "youtube");
assert.equal(watchSite("https://www.youtube.com/"), "youtube");
assert.equal(watchSite("https://www.youtube.com/feed/subscriptions"), "youtube");
assert.equal(watchSite("https://www.youtube.com/results?search_query=example"), "youtube");
assert.equal(watchSite("https://studio.youtube.com/"), "");
assert.equal(watchSite("https://music.youtube.com/watch?v=abc"), "youtube");
assert.equal(watchSite("https://tv.youtube.com/watch?v=abc"), "youtube");
assert.equal(watchSite("https://www.youtubekids.com/watch?v=abc"), "youtube-kids");
assert.equal(watchSite("https://www.netflix.com/watch/123"), "netflix");
assert.equal(watchSite("https://www.netflix.com/browse"), "");
assert.equal(watchSite("https://www.disneyplus.com/video/1234abcd-5678-90ab-cdef-1234567890ab"), "disney-plus");
assert.equal(watchSite("https://www.disneyplus.com/play/1234abcd-5678-90ab-cdef-1234567890ab"), "disney-plus");
assert.equal(watchSite("https://www.disneyplus.com/browse/entity-1234"), "", "Disney+ browsing and trailers do not count");
assert.equal(watchSite("https://disneyplus.com.example.com/video/123"), "");
assert.equal(watchSite("https://www.disneyplus.com/en-gb/video/1234abcd"), "disney-plus");
assert.equal(watchSite("https://www.primevideo.com/detail/0ABC123/ref=atv_dp"), "prime-video");
assert.equal(watchSite("https://www.primevideo.com/storefront"), "", "Prime Video browsing does not count");
assert.equal(watchSite("https://www.amazon.com/gp/video/detail/B0123"), "",
  "The amazon.* shops are not matched; Prime Video there is not counted");
assert.equal(watchSite("https://www.twitch.tv/somechannel"), "twitch");
assert.equal(watchSite("https://www.twitch.tv/videos/123456"), "twitch");
assert.equal(watchSite("https://www.twitch.tv/somechannel/clip/FunnyClipSlug"), "twitch");
assert.equal(watchSite("https://clips.twitch.tv/FunnyClipSlug"), "twitch");
assert.equal(watchSite("https://www.twitch.tv/"), "", "The Twitch home page's featured stream does not count");
assert.equal(watchSite("https://www.twitch.tv/directory"), "", "Twitch directory previews do not count");
assert.equal(watchSite("https://www.twitch.tv/settings/profile"), "");
assert.equal(watchSite("https://twitch.tv.example.com/somechannel"), "");
assert.equal(watchSite("https://meet.google.com/abc"), "");
assert.equal(watchSite("https://youtube.com.example.com/watch?v=abc"), "");
assert.equal(isAdvancing({ paused: false, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 1500), true);
assert.equal(isAdvancing({ paused: true, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 1500), false);
assert.equal(isAdvancing({ paused: false, readyState: 4, videoWidth: 720 }, { advancedAt: 1000 }, 3000), false);

assert.equal(normalizeLanguage("he-IL"), "he");
assert.equal(normalizeLanguage("iw"), "he");
assert.equal(normalizeLanguage("ES_419"), "es");
assert.equal(normalizeLanguage("english"), "");
assert.equal(normalizeLanguage(undefined), "");
assert.equal(languageFromText("סרטון לילדים"), "he");
assert.equal(languageFromText("Видео для детей"), "ru");
assert.equal(languageFromText("Video para niños"), "", "Latin script is not guessed from text");
assert.equal(languageFromText("Fun video אב"), "", "Two characters are not enough");
assert.equal(currentVideoId("https://www.youtube.com/watch?v=abc123DEF_-&t=4"), "abc123DEF_-");
assert.equal(currentVideoId("https://www.youtube.com/shorts/abc123DEF_-"), "abc123DEF_-");
assert.equal(currentVideoId("https://www.youtube-nocookie.com/embed/abc123DEF_-?rel=0"), "abc123DEF_-");
assert.equal(currentVideoId("https://www.youtube.com/"), "");
assert.equal(currentVideoId("https://www.netflix.com/watch/123"), "");

// Mirrors the shape of YouTube's embedded player response.
function playerResponse(id, tracks, audioTracks) {
  const captionTracks = tracks.map(([code, kind]) => Object.assign({
    baseUrl: "https://www.youtube.com/api/timedtext?v=" + id + "&lang=" + code + (kind ? "&kind=" + kind : ""),
    name: { simpleText: code + " [x]" }, vssId: (kind ? "a." : ".") + code, languageCode: code
  }, kind ? { kind } : {}));
  const renderer = { captionTracks };
  if (audioTracks) renderer.audioTracks = audioTracks;
  renderer.translationLanguages = [{ languageCode: "af" }, { languageCode: "he" }];
  return "var ytInitialPlayerResponse = " + JSON.stringify({
    videoDetails: { videoId: id }, captions: { playerCaptionsTracklistRenderer: renderer }
  }).replace(/&/g, "\\u0026") + ";";
}
assert.equal(languageFromMetadata(playerResponse("vid000001", [["he"], ["en", "asr"]]), "vid000001"), "en",
  "The auto-generated track is the spoken language, even when a subtitle track comes first");
assert.equal(languageFromMetadata(playerResponse("vid000001", [["es"], ["en"]],
  [{ captionTrackIndices: [0, 1], defaultCaptionTrackIndex: 0 }]), "vid000001"), "es");
assert.equal(languageFromMetadata(playerResponse("vid000001", [["he"]]), "vid000001"), "he", "A lone caption track");
assert.equal(languageFromMetadata(playerResponse("vid000001", [["he"], ["en"]]), "vid000001"), "",
  "Several tracks with no default are unknown, and translation languages are ignored");
assert.equal(languageFromMetadata(playerResponse("vid000001", [["he", "asr"]]), "vid000002"), "",
  "Another video's data must not label the one playing");
assert.equal(languageFromMetadata(playerResponse("vid000001", [["he", "asr"]])), "", "No video, no metadata");
assert.equal(languageFromMetadata("captionTracks broken [", "vid000001"), "");

async function hiddenContentTest() {
  const listeners = {};
  const sent = [];
  const fetched = [];
  // The page still holds the first video's data (English) after moving on.
  const staleScript = { textContent: playerResponse("vid000001", [["en", "asr"]]) };
  const video = { paused: false, muted: true, readyState: 4, videoWidth: 720, currentTime: 0 };
  let videos = [];
  let now = 1000;
  const context = vm.createContext({
    document: {
      hidden: true,
      title: "Kids video",
      querySelectorAll: selector => selector === "script" ? [staleScript] : videos,
      querySelector: () => null,
      addEventListener: (name, callback) => { listeners[name] = callback; }
    },
    window: { addEventListener() {} },
    chrome: { runtime: { sendMessage: async message => sent.push(message) } },
    location: { href: "https://www.youtube.com/watch?v=vid000002", hostname: "www.youtube.com" },
    fetch: async url => { fetched.push(url); return { ok: true, text: async () => playerResponse("vid000002", [["he", "asr"]]) }; },
    performance: { now: () => now },
    setInterval: callback => { listeners.tick = callback; },
    isAdvancing, normalizeLanguage, languageFromText, languageFromMetadata, currentVideoId
  });
  vm.runInContext(fs.readFileSync(path.join(root, "content.js"), "utf8"), context);
  listeners.tick();
  assert.deepEqual(sent, [], "Browsing thumbnails without a playing video must stay idle");
  videos = [video];
  listeners.tick();
  now += 250;
  video.currentTime = 0.25;
  listeners.timeupdate({ type: "timeupdate" });
  assert.equal(sent.length, 1); assert.equal(sent[0].playing, true, "Advancing playback counts while muted or hidden");
  assert.equal(sent[0].language, "", "The page's data for an earlier video must not label this one");
  assert.deepEqual(fetched, ["/watch?v=vid000002"], "Look up a video the page does not describe, once");
  await new Promise(resolve => setImmediate(resolve));
  now += 750;
  video.currentTime = 1;
  listeners.timeupdate({ type: "timeupdate" });
  assert.equal(sent.length, 2, "Media events should sustain hidden playback without timer ticks");
  assert.equal(sent[1].language, "he", "The fetched watch page gives this video's language");
  assert.equal(fetched.length, 1, "One lookup per video");
  video.paused = true;
  listeners.pause({ type: "pause" });
  assert.equal(sent.at(-1).playing, false, "Pausing should send an immediate stop");
}

async function workerTest() {
  const listeners = {};
  const event = label => ({ addListener(callback) { listeners[label] = callback; } });
  const sent = [];
  const heartbeats = [];
  const alarms = [];
  const youtube = { id: 7, url: "https://www.youtube.com/watch?v=abc", active: false };
  const meet = { id: 8, url: "https://meet.google.com/abc", active: true };
  const kids = { id: 9, url: "https://www.youtubekids.com/watch?v=abc", active: false };
  const netflix = { id: 10, url: "https://www.netflix.com/watch/123", active: false };
  const feed = { id: 11, url: "https://www.youtube.com/", active: true };
  const disney = { id: 12, url: "https://www.disneyplus.com/video/1234abcd", active: false };
  const music = { id: 13, url: "https://music.youtube.com/watch?v=abc", active: false };
  const tabs = new Map([youtube, meet, kids, netflix, feed, disney, music].map(tab => [tab.id, tab]));
  let now = 1000;
  const context = vm.createContext({
    URL,
    Date: { now: () => now },
    chrome: {
      runtime: {
        onMessage: event("message"),
        connectNative: () => ({
          onDisconnect: event("disconnect"),
          postMessage: message => message.type === "heartbeat" ? heartbeats.push(message) : sent.push(message.entries)
        })
      },
      alarms: {
        onAlarm: event("alarm"),
        get: (name, callback) => callback(undefined),
        create: (name, options) => alarms.push({ name, ...options })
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
  const sites = () => Array.from(sent.at(-1), entry => entry.site);
  assert.deepEqual(alarms, [{ name: "heartbeat", periodInMinutes: 0.5 }], "Heartbeat alarm should run every 30 seconds");
  assert.deepEqual(heartbeats.map(message => ({ ...message })), [{ type: "heartbeat" }], "Worker start should send one site-less heartbeat");
  const manifest = JSON.parse(fs.readFileSync(path.join(root, "manifest.json"), "utf8"));
  assert.deepEqual(manifest.permissions, ["nativeMessaging", "alarms"]);
  for (const host of ["disneyplus.com", "primevideo.com", "twitch.tv"]) {
    assert.ok(manifest.host_permissions.includes("https://*." + host + "/*"), host + " host permission");
    assert.ok(manifest.content_scripts[0].matches.includes("https://*." + host + "/*"), host + " content script");
  }
  await update("alarm", { name: "other" });
  assert.equal(heartbeats.length, 1, "Unrelated alarms must not send a heartbeat");
  await update("alarm", { name: "heartbeat" });
  assert.equal(heartbeats.length, 1, "The alarm that wakes the worker must not duplicate the startup heartbeat");
  now += 30000;
  await update("alarm", { name: "heartbeat" });
  assert.deepEqual({ ...heartbeats.at(-1) }, { type: "heartbeat" }, "Heartbeat alarm should report the extension alive while idle");
  await update("tick");
  assert.deepEqual(sent, [], "An idle YouTube feed should not start the timer");
  await update("message", playing, { tab: feed, frameId: 0 });
  assert.deepEqual(sites(), ["youtube"], "Count inline playback while the tab URL stays on YouTube Home");
  await update("message", { type: "playback", playing: false }, { tab: feed, frameId: 0 });
  assert.equal(sent.at(-1).length, 0, "Closing an inline player should stop the timer");
  await update("message", { type: "playback", playing: true, language: "he" }, { tab: youtube, frameId: 0 });
  assert.equal(sent.at(-1)[0].site, "youtube"); assert.equal(sent.at(-1)[0].language, "he", "A background YouTube tab reports its language");
  await update("message", playing, { tab: netflix, frameId: 0 });
  assert.deepEqual(sites(), ["netflix", "youtube"], "Every playing video is reported, so a non-free one still counts");
  await update("message", { type: "playback", playing: false }, { tab: netflix, frameId: 0 });
  await update("message", playing, { tab: meet, frameId: 3 });
  assert.deepEqual(sites(), ["youtube"], "A foreground call does not hide a separate playing video");
  await update("message", { type: "playback", playing: false }, { tab: youtube, frameId: 0 });
  assert.equal(sent.at(-1).length, 0, "A YouTube frame in a video call must not count");
  await update("message", playing, { tab: kids, frameId: 4 });
  assert.deepEqual(sites(), ["youtube-kids"]);
  await update("removed", kids.id);
  assert.equal(sent.at(-1).length, 0);
  await update("message", playing, { tab: netflix, frameId: 0 });
  assert.deepEqual(sites(), ["netflix"]);
  await update("message", { type: "playback", playing: true, language: "he" }, { tab: disney, frameId: 0 });
  assert.deepEqual(sites(), ["disney-plus", "netflix"], "Disney+ playback reports with its language, like YouTube");
  await update("message", { type: "playback", playing: false }, { tab: netflix, frameId: 0 });
  await update("message", playing, { tab: music, frameId: 0 });
  assert.deepEqual(sites(), ["disney-plus", "youtube"], "YouTube Music counts as YouTube");
  await update("message", { type: "playback", playing: false }, { tab: disney, frameId: 0 });
  await update("message", { type: "playback", playing: false }, { tab: music, frameId: 0 });
  await update("message", playing, { tab: netflix, frameId: 0 });
  assert.deepEqual(sites(), ["netflix"]);
  now += 30000;
  await update("alarm", { name: "heartbeat" });
  assert.deepEqual(sites(), ["netflix"], "A heartbeat during playback must not clear the counted site");
  now += 3000;
  await update("tick");
  assert.equal(sent.at(-1).length, 0);
}

hiddenContentTest().then(workerTest).then(() => console.log("PASSED: YouTube (incl. Music/TV) inline playback, idle thumbnails, foreground and background playback, pause, call exclusion, Netflix/Disney+/Prime Video/Twitch sites, expiry, language detection, and extension heartbeat."), error => {
  console.error(error);
  process.exitCode = 1;
});
