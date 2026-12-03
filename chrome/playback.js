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

if (typeof module !== "undefined") module.exports = { watchSite, isAdvancing };
