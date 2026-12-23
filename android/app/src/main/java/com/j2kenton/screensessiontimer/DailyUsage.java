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

    /**
     * A grace deadline is at most ten minutes out. Clamping a stored deadline to
     * {@code wall + GRACE_MS} (and saving the clamped value) stops a clock set
     * backwards from stretching the grace period. 0 means no deadline.
     */
    static long clampGraceDeadline(long deadline, long wall) {
        if (deadline <= 0) return 0;
        return Math.min(deadline, wall + GRACE_MS);
    }

    /** Shifts the stored day and grace deadline by a detected device-clock change. */
    void adjustClockChange(long deltaMs, long dayDelta) {
        if (day != Long.MIN_VALUE) day += dayDelta;
        if (deadline > 0) deadline += deltaMs;
        dirty = true;
        saveNow = true;
    }

    LimitNotice update(boolean active, LocalDateTime local, long wall, long now, int limitMinutes) {
        long today = local.toLocalDate().toEpochDay();
        long elapsed = active && wasActive ? Math.min(2_000, Math.max(0, now - previous)) : 0;
        // Only a later date resets the total. A date that moved backwards (clock
        // change or travel) keeps the stored day, usage and deadline, so setting
        // the clock back cannot hand out a fresh daily budget.
        boolean newDay = today > day;
        if (newDay) {
            day = today;
            used = 0;
            deadline = 0;
            elapsed = Math.min(elapsed, local.toLocalTime().toNanoOfDay() / 1_000_000);
        }
        long clamped = clampGraceDeadline(deadline, wall);
        if (clamped != deadline) {
            deadline = clamped;
            dirty = true;
            saveNow = true;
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
        saveNow |= dirty && (newDay || stopped || startedGrace || now - lastSave >= 5_000);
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
