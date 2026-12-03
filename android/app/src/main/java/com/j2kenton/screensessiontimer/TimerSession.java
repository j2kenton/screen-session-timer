package com.j2kenton.screensessiontimer;

import java.util.Locale;

final class TimerSession {
    static final long LIMIT_MS = 60_000;
    static final long WARNING_MS = 10_000;
    static final long BREAK_MS = 5 * 60_000;

    private static final long NOT_SET = -1;
    private boolean armed;
    private boolean warned;
    private long used;
    private long startedAt = NOT_SET;
    private long pausedAt = NOT_SET;

    void arm() {
        stop();
        armed = true;
    }

    void stop() {
        armed = false;
        warned = false;
        used = 0;
        startedAt = NOT_SET;
        pausedAt = NOT_SET;
    }

    boolean isArmed() {
        return armed;
    }

    boolean isRunning() {
        return startedAt != NOT_SET;
    }

    void update(boolean active, long now) {
        if (!armed) return;
        if (pausedAt != NOT_SET && now - pausedAt >= BREAK_MS) {
            used = 0;
            warned = false;
            pausedAt = NOT_SET;
        }
        if (active && !isRunning()) {
            startedAt = now;
            pausedAt = NOT_SET;
        } else if (!active && isRunning()) {
            used += now - startedAt;
            startedAt = NOT_SET;
            pausedAt = now;
        }
    }

    long remaining(long now) {
        long current = isRunning() ? now - startedAt : 0;
        return Math.max(0, LIMIT_MS - used - current);
    }

    boolean takeWarning(long now) {
        long remaining = remaining(now);
        if (!isRunning() || warned || remaining > WARNING_MS || remaining == 0) return false;
        warned = true;
        return true;
    }

    long nextUpdateIn(long now) {
        if (isRunning()) return remaining(now) - (warned ? 0 : WARNING_MS);
        if (pausedAt != NOT_SET) return BREAK_MS - (now - pausedAt);
        return NOT_SET;
    }

    static String format(long millis) {
        long seconds = (millis + 999) / 1000;
        return String.format(Locale.getDefault(), "%d:%02d", seconds / 60, seconds % 60);
    }
}
