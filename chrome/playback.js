function watchSite(address) {
  let url;
  try { url = new URL(address); } catch { return ""; }
  if (url.protocol !== "https:") return "";
  const host = url.hostname;
  const path = url.pathname;
  // YouTube's inline player can play a video while the top-level URL stays on a feed or search page.
  if (host === "youtube.com" || host === "www.youtube.com" || host === "m.youtube.com") return "youtube";
  if (host === "youtubekids.com" || host.endsWith(".youtubekids.com")) {
    if (path === "/watch" || path.startsWith("/watch/")) return "youtube-kids";
  }
  if ((host === "netflix.com" || host.endsWith(".netflix.com")) && /^\/watch\/\d+/.test(path)) {
    return "netflix";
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

// YouTube embeds the player's caption/audio track languages in the page as
// JSON. The default audio track's first caption track is the closest signal
// to the spoken language; a lone caption track is the next best.
function languageFromMetadata(text) {
  if (typeof text !== "string" || !text.includes("captionTracks")) return "";
  const tracksAt = text.indexOf("captionTracks");
  const slice = text.slice(tracksAt, tracksAt + 20000);
  const codes = Array.from(slice.matchAll(/"languageCode"\s*:\s*"([A-Za-z-]{2,10})"/g),
    match => normalizeLanguage(match[1])).filter(Boolean);
  if (!codes.length) return "";
  const audioAt = slice.indexOf("audioTracks");
  if (audioAt >= 0) {
    const audio = slice.slice(audioAt, audioAt + 4000);
    const indices = audio.match(/"captionTrackIndices"\s*:\s*\[\s*(\d+)/);
    const fallback = audio.match(/"defaultCaptionTrackIndex"\s*:\s*(\d+)/);
    const index = indices ? Number(indices[1]) : fallback ? Number(fallback[1]) : -1;
    if (index >= 0 && codes[index]) return codes[index];
  }
  return codes.length === 1 ? codes[0] : "";
}

if (typeof module !== "undefined") {
  module.exports = { watchSite, isAdvancing, normalizeLanguage, languageFromText, languageFromMetadata };
}
