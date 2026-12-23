package com.j2kenton.screensessiontimer;

/**
 * A snapshot of the current turn, saved so that force-stopping the app, toggling
 * Accessibility, rebooting or updating cannot hand out a fresh turn. Restoring is
 * conservative: time while the service was down counts against a turn that was
 * running, a paused turn gets no break credit for the downtime (the five-minute
 * break must be observed by the running service), and a pending cutoff restores
 * as a cutoff.
 */
final class PersistedSession {
    // A parent can extend a turn repeatedly, so allow well past the per-edit cap,
    // but never trust a stored value large enough to overflow or last for weeks.
    private static final long MAX_LIMIT_MS = 7 * 24 * 60 * TimerSession.MINUTE_MS;

    final long soft;
    final long hard;
    final long defaultSoft;
    final long defaultHard;
    final long elapsed;
    final boolean running;
    final boolean paused;
    final boolean cutoff;
    final long savedWall;
    final long savedElapsed;
    final int bootCount;

    PersistedSession(long soft, long hard, long defaultSoft, long defaultHard, long elapsed,
            boolean running, boolean paused, boolean cutoff,
            long savedWall, long savedElapsed, int bootCount) {
        this.soft = soft;
        this.hard = hard;
        this.defaultSoft = defaultSoft;
        this.defaultHard = defaultHard;
        this.elapsed = elapsed;
        this.running = running;
        this.paused = paused;
        this.cutoff = cutoff;
        this.savedWall = savedWall;
        this.savedElapsed = savedElapsed;
        this.bootCount = bootCount;
    }

    static PersistedSession of(TimerSession session, boolean cutoff, long now, long wall, int bootCount) {
        return new PersistedSession(session.softLimit(), session.hardLimit(),
                session.defaultSoftLimit(), session.defaultHardLimit(), session.elapsed(now),
                session.isRunning(), session.isPaused(), cutoff, wall, now, bootCount);
    }

    /**
     * How long the service was down. Within one boot the monotonic clock cannot be
     * moved by changing the device time, so it wins; after a reboot it has reset,
     * so fall back to the wall clock and never credit a negative gap.
     */
    long downtime(long wall, long now, int currentBootCount) {
        if (bootCount >= 0 && currentBootCount == bootCount) return Math.max(0, now - savedElapsed);
        return Math.max(0, wall - savedWall);
    }

    /** True when a running turn was interrupted for too long to carry on. */
    boolean freshAfterInterruption(long wall, long now, int currentBootCount) {
        return running && !cutoff && downtime(wall, now, currentBootCount) >= TimerSession.INTERRUPTION_KEEP_MS;
    }

    /** Restores the turn into {@code session}; returns true if it restores as a cutoff. */
    boolean restore(TimerSession session, long wall, long now, int currentBootCount) {
        long restoredSoft = clampLimit(soft);
        long restoredHard = Math.max(restoredSoft, clampLimit(hard));
        long restoredDefaultSoft = clampLimit(defaultSoft);
        long restoredDefaultHard = Math.max(restoredDefaultSoft, clampLimit(defaultHard));
        long restoredElapsed = Math.min(Math.max(0, elapsed), MAX_LIMIT_MS);
        if (running && !cutoff) {
            restoredElapsed += Math.min(downtime(wall, now, currentBootCount), MAX_LIMIT_MS);
        }
        boolean expired = cutoff || restoredElapsed >= restoredHard;
        if (expired) restoredElapsed = Math.max(restoredElapsed, restoredHard);
        session.restore(restoredSoft, restoredHard, restoredDefaultSoft, restoredDefaultHard,
                restoredElapsed, paused || running || expired, now);
        return expired;
    }

    private static long clampLimit(long limit) {
        if (limit <= 0) return TimerSession.MINUTE_MS;
        return Math.min(limit, MAX_LIMIT_MS);
    }
}
