(() => {
  const samples = new WeakMap();
  let previous = false;

  function report() {
    const now = performance.now();
    let playing = false;
    if (!document.hidden) {
      for (const video of document.querySelectorAll("video")) {
        const last = samples.get(video);
        const advancedAt = last && video.currentTime > last.time ? now : last?.advancedAt ?? -Infinity;
        const sample = { time: video.currentTime, advancedAt };
        samples.set(video, sample);
        if (isAdvancing(video, sample, now)) playing = true;
      }
    }
    if (playing || previous) {
      chrome.runtime.sendMessage({ type: "playback", playing }).catch(() => {});
    }
    previous = playing;
  }

  for (const event of ["play", "pause", "ended", "seeking", "visibilitychange"]) {
    document.addEventListener(event, report, true);
  }
  window.addEventListener("pagehide", () => {
    if (previous) chrome.runtime.sendMessage({ type: "playback", playing: false }).catch(() => {});
    previous = false;
  });
  setInterval(report, 750);
})();
