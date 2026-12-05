package com.j2kenton.screensessiontimer;

import java.time.LocalDateTime;
import java.time.temporal.ChronoUnit;

final class DailyUsage {
    static final long GRACE_MS = 10 * TimerSession.MINUTE_MS;
    static final int DEFAULT_MINUTES = 120;

    long day;
    long used;
    long deadline;
    private long previous;
    private long lastSave;
    private boolean wasActive;
    private boolean dirty;
    private boolean saveNow;

    DailyUsage(long day, long used, long deadline) {
        this.day = day;
        this.used = Math.max(0, used);
        this.deadline = Math.max(0, deadline);
    }

    LimitNotice update(boolean active, LocalDateTime local, long wall, long now, int limitMinutes) {
        long today = local.toLocalDate().toEpochDay();
        long elapsed = active && wasActive ? Math.min(2_000, Math.max(0, now - previous)) : 0;
        boolean newDay = day != today;
        if (newDay) {
            day = today;
            used = 0;
            deadline = 0;
            elapsed = Math.min(elapsed, local.toLocalTime().toNanoOfDay() / 1_000_000);
        }
        previous = now;
        boolean stopped = wasActive && !active;
        wasActive = active;
        used += elapsed;
        dirty |= newDay || elapsed > 0;

        long untilLimit = limitMinutes * TimerSession.MINUTE_MS - used;
        if (limitMinutes > 0 && untilLimit > 0 && deadline != 0) {
            deadline = 0;
            dirty = true;
        }
        boolean startedGrace = active && untilLimit <= 0 && deadline == 0;
        if (startedGrace) {
            deadline = wall + GRACE_MS;
            dirty = true;
        }
        saveNow = dirty && (newDay || stopped || startedGrace || now - lastSave >= 5_000);
        if (!active) return null;
        LimitNotice notice = new LimitNotice(LimitNotice.Kind.DAILY, day, untilLimit, Math.min(GRACE_MS, deadline - wall));
        long untilMidnight = ChronoUnit.MILLIS.between(local, local.toLocalDate().plusDays(1).atStartOfDay());
        return notice.remaining < untilMidnight ? notice : null;
    }

    boolean shouldSave() { return saveNow; }
    boolean isDirty() { return dirty; }

    void saved(long now) {
        lastSave = now;
        dirty = false;
        saveNow = false;
    }
}
