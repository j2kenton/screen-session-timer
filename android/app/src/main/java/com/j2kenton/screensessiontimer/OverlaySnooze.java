package com.j2kenton.screensessiontimer;

final class OverlaySnooze {
    private static final long DURATION_MS = 5 * TimerSession.MINUTE_MS;
    private long until;

    void start(long now) {
        until = now + DURATION_MS;
    }

    void restore() {
        until = 0;
    }

    boolean isHidden(long now) {
        return now < until;
    }
}
