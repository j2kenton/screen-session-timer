package com.j2kenton.screensessiontimer;

final class SessionCutoff {
    private boolean pending;
    private boolean lockAccepted;
    private boolean sawSecureLock;
    private boolean sawHiddenScreen;
    private boolean gaveWakeGrace;
    private long retryAt;

    boolean pending() { return pending; }

    void start(long now) { start(now, 0); }

    /** A remote stop gives a few seconds' notice before locking. */
    void start(long now, long delayMs) {
        pending = true;
        lockAccepted = sawSecureLock = sawHiddenScreen = gaveWakeGrace = false;
        retryAt = now + delayMs;
    }

    void clear() {
        pending = false;
    }

    void lockRequested(long now, boolean accepted) {
        lockAccepted = accepted;
        sawSecureLock = sawHiddenScreen = gaveWakeGrace = false;
        retryAt = now + TimerSession.MINUTE_MS;
    }

    boolean observe(long now, boolean visible, boolean secure, boolean deviceLocked) {
        if (!pending) return false;
        if (!visible) sawHiddenScreen = true;
        if (lockAccepted && secure && deviceLocked) sawSecureLock = true;
        if (visible && secure && !deviceLocked && sawSecureLock) return true;
        if (visible && sawHiddenScreen && !gaveWakeGrace) {
            gaveWakeGrace = true;
            retryAt = Math.max(retryAt, now + TimerSession.MINUTE_MS);
        }
        return false;
    }

    /** A parent's Stop now holds the used-up turn until {@code until}. */
    static boolean stopHoldsTurn(long until, long now) {
        return until > 0 && now < until;
    }

    long remaining(long now) {
        return Math.max(0, retryAt - now);
    }
}
