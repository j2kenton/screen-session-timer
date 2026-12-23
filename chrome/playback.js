function watchSite(address) {
  let url;
  try { url = new URL(address); } catch { return ""; }
  if (url.protocol !== "https:") return "";
  const host = url.hostname;
  const path = url.pathname;
  // YouTube's inline player can play a video while the top-level URL stays on a feed or search page.
  // Music and TV are the same service, so they report as plain YouTube.
  if (host === "youtube.com" || host === "www.youtube.com" || host === "m.youtube.com"
    || host === "music.youtube.com" || host === "tv.youtube.com") return "youtube";
  if (host === "youtubekids.com" || host.endsWith(".youtubekids.com")) {
    if (path === "/watch" || path.startsWith("/watch/")) return "youtube-kids";
  }
  if ((host === "netflix.com" || host.endsWith(".netflix.com")) && /^\/watch\/\d+/.test(path)) {
    return "netflix";
  }
  // Like Netflix, only the playback pages count, not browsing or detail
  // pages where a trailer might play.
  if ((host === "disneyplus.com" || host.endsWith(".disneyplus.com"))
    && /^\/(?:[a-z]{2}(?:-[a-z]{2})?\/)?(video|play)\//.test(path)) return "disney-plus";
  // Prime Video plays over its detail page, so that page is the watch page.
  // The amazon.* shops are deliberately not matched: there are many country
  // domains, and a content script on a shopping site is broader than needed.
  if ((host === "primevideo.com" || host.endsWith(".primevideo.com"))
    && /^\/(?:[a-z]{2}(?:-[a-z]{2})?\/)?detail\//.test(path)) return "prime-video";
  if (host === "clips.twitch.tv") {
    if (/^\/[^/]+/.test(path)) return "twitch";
  } else if (host === "twitch.tv" || host === "www.twitch.tv") {
    // A channel page is the watch page; the home page's featured stream and
    // the directory's hover previews do not count.
    if (/^\/videos\/\d+/.test(path)) return "twitch";
    const channel = path.match(/^\/([A-Za-z0-9_]{3,25})(\/clip\/[^/]+)?\/?$/);
    const reserved = ["directory", "settings", "subscriptions", "following", "search",
      "login", "signup", "downloads", "turbo", "prime", "bits", "wallet", "inventory",
      "drops", "friends", "messages", "jobs", "store", "videos", "clips"];
    if (channel && !reserved.includes(channel[1].toLowerCase())) return "twitch";
  }
  return "";
}

function isAdvancing(video, last, now) {
  if (video.paused || video.ended || video.seeking || video.readyState < 2 || !video.videoWidth) return false;
  if (!last) return false;
  return now - last.advancedAt <= 1750;
}

// Normalise a language tag to its primary subtag ("he-IL" -> "he", "iw" -> "he").
// Returns "" for anything that is not a plausible language tag.
function normalizeLanguage(tag) {
  if (typeof tag !== "string") return "";
  const primary = tag.trim().toLowerCase().split(/[-_]/)[0];
  if (!/^[a-z]{2,3}$/.test(primary)) return "";
  return primary === "iw" ? "he" : primary;
}

// Languages whose written form uses a distinctive script can be recognised
// from visible text (titles, captions). Latin-script languages cannot be
// told apart this way, so they return "" here and rely on metadata below.
const scriptLanguages = [
  [/[\u0590-\u05FF]/g, "he"], // Hebrew
  [/[\u0600-\u06FF\u0750-\u077F]/g, "ar"], // Arabic (also Urdu/Persian)
  [/[\u0400-\u04FF]/g, "ru"], // Cyrillic (also Ukrainian/Bulgarian/…)
  [/[\u0370-\u03FF]/g, "el"], // Greek
  [/[\u0530-\u058F]/g, "hy"], // Armenian
  [/[\u10A0-\u10FF]/g, "ka"], // Georgian
  [/[\u0900-\u097F]/g, "hi"], // Devanagari
  [/[\u0980-\u09FF]/g, "bn"], // Bengali
  [/[\u0B80-\u0BFF]/g, "ta"], // Tamil
  [/[\u0E00-\u0E7F]/g, "th"], // Thai
  [/[\uAC00-\uD7AF]/g, "ko"], // Hangul
  [/[\u3040-\u30FF]/g, "ja"], // Hiragana/Katakana
  [/[\u4E00-\u9FFF]/g, "zh"] // Han
];

function languageFromText(text) {
  if (typeof text !== "string" || !text) return "";
  let best = "";
  let bestCount = 2; // require at least 3 characters in the script
  for (const [pattern, language] of scriptLanguages) {
    const count = (text.match(pattern) || []).length;
    if (count > bestCount) { best = language; bestCount = count; }
  }
  return best;
}

// The YouTube video a page is showing, from its address ("" when none, such
// as a feed with an inline preview).
function currentVideoId(address) {
  let url;
  try { url = new URL(address); } catch { return ""; }
  const host = url.hostname;
  if (!(host === "youtube.com" || host.endsWith(".youtube.com") || host === "youtube-nocookie.com"
    || host.endsWith(".youtube-nocookie.com"))) return "";
  let id = "";
  if (url.pathname === "/watch") id = url.searchParams.get("v") || "";
  else {
    const match = url.pathname.match(/^\/(?:shorts|live|embed)\/([^/?#]+)/);
    if (match) id = match[1];
  }
  return /^[A-Za-z0-9_-]{6,20}$/.test(id) ? id : "";
}

// The JSON array that starts at or after `from` in `text`, parsed, with the
// index just past its end; null if it cannot be read.
function jsonArrayAt(text, from) {
  const start = text.indexOf("[", from);
  if (start < 0) return null;
  let depth = 0;
  let inString = false;
  let escaped = false;
  for (let i = start; i < text.length && i < start + 500000; i++) {
    const c = text[i];
    if (inString) {
      if (escaped) escaped = false;
      else if (c === "\\") escaped = true;
      else if (c === '"') inString = false;
    } else if (c === '"') inString = true;
    else if (c === "[" || c === "{") depth++;
    else if ((c === "]" || c === "}") && --depth === 0) {
      try { return { value: JSON.parse(text.slice(start, i + 1)), end: i + 1 }; }
      catch { return null; }
    }
  }
  return null;
}

function trackVideoId(track) {
  try { return new URL(track.baseUrl, "https://www.youtube.com").searchParams.get("v") || ""; }
  catch { return ""; }
}

// YouTube embeds the player's caption tracks in the page as JSON. Only tracks
// that belong to `videoId` are used: after in-page navigation the page still
// holds the first video's data, which must not label a later video. The
// auto-generated (asr) track is in the spoken language, so it wins; otherwise
// the default audio track's first caption track, then a lone caption track.
function languageFromMetadata(text, videoId) {
  if (typeof text !== "string" || !videoId || !text.includes("captionTracks")) return "";
  const pattern = /"captionTracks"\s*:\s*\[/g;
  let match;
  while ((match = pattern.exec(text))) {
    const parsed = jsonArrayAt(text, match.index + match[0].length - 1);
    if (!parsed || !Array.isArray(parsed.value)) continue;
    const tracks = parsed.value.filter(track => track && typeof track === "object");
    if (!tracks.length || !tracks.every(track => trackVideoId(track) === videoId)) continue;
    const asr = tracks.find(track => track.kind === "asr");
    if (asr) return normalizeLanguage(asr.languageCode);
    const codes = tracks.map(track => normalizeLanguage(track.languageCode));
    const after = text.slice(parsed.end, parsed.end + 2000);
    const audioAt = after.search(/"audioTracks"\s*:\s*\[/);
    const audio = audioAt >= 0 ? jsonArrayAt(after, audioAt) : null;
    const defaultAudio = audio && Array.isArray(audio.value) ? audio.value[0] : null;
    if (defaultAudio && typeof defaultAudio === "object") {
      const indices = Array.isArray(defaultAudio.captionTrackIndices) ? defaultAudio.captionTrackIndices : [];
      const index = typeof indices[0] === "number" ? indices[0]
        : typeof defaultAudio.defaultCaptionTrackIndex === "number" ? defaultAudio.defaultCaptionTrackIndex : -1;
      if (index >= 0 && codes[index]) return codes[index];
    }
    return codes.length === 1 ? codes[0] : "";
  }
  return "";
}

if (typeof module !== "undefined") {
  module.exports = { watchSite, isAdvancing, normalizeLanguage, languageFromText, languageFromMetadata, currentVideoId };
}
