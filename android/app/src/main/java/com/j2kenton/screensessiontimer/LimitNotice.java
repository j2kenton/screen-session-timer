package com.j2kenton.screensessiontimer;

final class LimitNotice {
    enum Kind { SESSION, BEDTIME, DAILY, LANGUAGE }

    final Kind kind;
    final long window;
    final long remaining;
    final boolean grace;
    final long buffer;

    LimitNotice(Kind kind, long window, long untilLimit, long untilCutoff) {
        this(kind, window, untilLimit, untilCutoff, DailyUsage.DEFAULT_BUFFER_MINUTES * TimerSession.MINUTE_MS);
    }

    LimitNotice(Kind kind, long window, long untilLimit, long untilCutoff, long buffer) {
        this.kind = kind;
        this.window = window;
        grace = untilLimit <= 0;
        remaining = Math.max(0, grace ? untilCutoff : untilLimit);
        this.buffer = Math.max(0, buffer);
    }

    static LimitNotice earlier(LimitNotice first, LimitNotice next) {
        if (first == null) return next;
        if (next == null) return first;
        return next.remaining < first.remaining || (next.remaining == first.remaining && next.grace && !first.grace)
                ? next : first;
    }

    int warningStage() {
        if (!grace) return remaining <= 5 * TimerSession.MINUTE_MS ? 2 : remaining <= 10 * TimerSession.MINUTE_MS ? 1 : 0;
        return remaining <= TimerSession.WARNING_MS ? 6 : remaining <= TimerSession.MINUTE_MS ? 5
                : remaining <= 5 * TimerSession.MINUTE_MS ? 4 : 3;
    }

    /** Monotonic across the limit, so the one-minute heads-up cannot suppress buffer warnings. */
    int warningLevel() {
        if (!grace) return remaining <= TimerSession.MINUTE_MS ? 3
                : remaining <= 5 * TimerSession.MINUTE_MS ? 2
                : remaining <= 10 * TimerSession.MINUTE_MS ? 1 : 0;
        return remaining <= TimerSession.WARNING_MS ? 7 : remaining <= TimerSession.MINUTE_MS ? 6
                : remaining <= 5 * TimerSession.MINUTE_MS ? 5 : 4;
    }
}
