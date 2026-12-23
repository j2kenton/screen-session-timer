(() => {
  const samples = new WeakMap();
  let previous = false;
  let previousLanguage = "";
  let sampledAt = -Infinity;
  let sentAt = -Infinity;
  // Video id -> language from YouTube's caption metadata ("" when unknown).
  const metadata = new Map();

  function pageMetadata(id) {
    for (const script of document.querySelectorAll("script")) {
      const text = script.textContent || "";
      if (!text.includes("captionTracks")) continue;
      const language = languageFromMetadata(text, id);
      if (language) return language;
    }
    return "";
  }

  // Looked up once per video. YouTube does not refresh the page's embedded
  // data when you click from one video to the next, so for a video it does not
  // describe, the watch page is fetched (same site) and read instead. Until
  // that answers, the language is unknown and the video counts.
  function metadataLanguage(id) {
    if (!id) return "";
    if (metadata.has(id)) return metadata.get(id);
    const inPage = pageMetadata(id);
    metadata.set(id, inPage);
    if (metadata.size > 50) metadata.delete(metadata.keys().next().value);
    const host = location.hostname;
    if (!inPage && (host === "www.youtube.com" || host === "m.youtube.com" || host === "youtube.com"
      || host === "music.youtube.com" || host === "tv.youtube.com")) {
      fetch("/watch?v=" + encodeURIComponent(id), { credentials: "same-origin" })
        .then(response => response.ok ? response.text() : "")
        .then(text => { if (metadata.has(id)) metadata.set(id, languageFromMetadata(text, id)); })
        .catch(() => {});
    }
    return inPage;
  }

  // Best-effort spoken language of what is playing, for the parent's
  // free-language setting: the player's caption metadata for this video, then
  // the title for languages with a distinctive script. Subtitles and on-screen
  // captions are not used, since they can be switched to another language
  // (or auto-translated) without the video being in it. "" means unknown, and
  // unknown always counts as ordinary playback.
  function detectLanguage() {
    const fromMetadata = metadataLanguage(currentVideoId(location.href));
    if (fromMetadata) return fromMetadata;
    const title = document.querySelector("h1")?.textContent || document.title || "";
    return languageFromText(title);
  }

  function report(event) {
    const now = performance.now();
    if (event?.type === "timeupdate" && now - sampledAt < 250) return;
    sampledAt = now;
    let playing = false;
    for (const video of document.querySelectorAll("video")) {
      const last = samples.get(video);
      const advancedAt = last && video.currentTime > last.time ? now : last?.advancedAt ?? -Infinity;
      const sample = { time: video.currentTime, advancedAt };
      samples.set(video, sample);
      if (isAdvancing(video, sample, now)) playing = true;
    }
    const language = playing ? detectLanguage() : "";
    if (playing !== previous || language !== previousLanguage || (playing && now - sentAt >= 750)) {
      sentAt = now;
      chrome.runtime.sendMessage({ type: "playback", playing, language }).catch(() => {});
    }
    previous = playing;
    previousLanguage = language;
  }

  // Media events keep the heartbeat current when Chrome slows hidden-page timers.
  for (const event of ["play", "pause", "ended", "seeking", "timeupdate"]) {
    document.addEventListener(event, report, true);
  }
  window.addEventListener("pagehide", () => {
    if (previous) chrome.runtime.sendMessage({ type: "playback", playing: false, language: "" }).catch(() => {});
    previous = false;
    previousLanguage = "";
  });
  setInterval(report, 750);
})();
