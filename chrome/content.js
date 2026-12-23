(() => {
  const samples = new WeakMap();
  let previous = false;
  let previousLanguage = "";
  let sampledAt = -Infinity;
  let sentAt = -Infinity;
  let metadataLanguage = "";
  let metadataAt = -Infinity;

  // Best-effort language of what is playing, for the parent's free-language
  // setting. Signals, strongest first: the player's own caption/audio track
  // metadata, a selected text track, on-screen captions, then the title.
  // "" means unknown, and unknown always counts as ordinary playback.
  function detectLanguage(now) {
    if (now - metadataAt >= 5000) {
      metadataAt = now;
      metadataLanguage = "";
      for (const script of document.querySelectorAll("script")) {
        const text = script.textContent || "";
        if (!text.includes("captionTracks")) continue;
        metadataLanguage = languageFromMetadata(text);
        if (metadataLanguage) break;
      }
    }
    if (metadataLanguage) return metadataLanguage;
    for (const track of document.querySelectorAll("track[srclang]")) {
      const language = normalizeLanguage(track.srclang);
      if (language) return language;
    }
    const captions = document.querySelector(".ytp-caption-segment, .player-timedtext");
    const fromCaptions = languageFromText(captions?.textContent || "");
    if (fromCaptions) return fromCaptions;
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
    const language = playing ? detectLanguage(now) : "";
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
