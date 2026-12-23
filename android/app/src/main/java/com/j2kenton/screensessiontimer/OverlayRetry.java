package com.j2kenton.screensessiontimer;

/** Backoff for a countdown overlay Android refused. Pure logic so it can be unit-tested. */
final class OverlayRetry {
    private OverlayRetry() { }

    static long attachDelayMs(int failures) {
        return Math.min(30_000L, 1_000L << Math.min(5, Math.max(0, failures - 1)));
    }
}
