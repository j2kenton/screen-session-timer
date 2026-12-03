(() => {
  const samples = new WeakMap();
  let previous = false;
  let sampledAt = -Infinity;
  let sentAt = -Infinity;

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
    if (playing !== previous || (playing && now - sentAt >= 750)) {
      sentAt = now;
      chrome.runtime.sendMessage({ type: "playback", playing }).catch(() => {});
    }
    previous = playing;
  }

  // Media events keep the heartbeat current when Chrome slows hidden-page timers.
  for (const event of ["play", "pause", "ended", "seeking", "timeupdate"]) {
    document.addEventListener(event, report, true);
  }
  window.addEventListener("pagehide", () => {
    if (previous) chrome.runtime.sendMessage({ type: "playback", playing: false }).catch(() => {});
    previous = false;
  });
  setInterval(report, 750);
})();
