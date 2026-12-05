package com.j2kenton.screensessiontimer;

final class LimitNotice {
    enum Kind { SESSION, BEDTIME, DAILY }

    final Kind kind;
    final long window;
    final long remaining;
    final boolean grace;

    LimitNotice(Kind kind, long window, long untilLimit, long untilCutoff) {
        this.kind = kind;
        this.window = window;
        grace = untilLimit <= 0;
        remaining = Math.max(0, grace ? untilCutoff : untilLimit);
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
}
