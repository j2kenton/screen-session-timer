package com.j2kenton.screensessiontimer;

final class OverlaySnooze {
    private static final long DURATION_MS = 5 * TimerSession.MINUTE_MS;
    private long until;

    void start(long now) {
        until = now + DURATION_MS;
    }

    boolean isHidden(long now, boolean warning) {
        if (warning) until = 0;
        return now < until;
    }
}
