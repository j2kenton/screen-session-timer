package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;

final class TimerSession {
    static final long MINUTE_MS = 60_000;
    static final long WARNING_MS = 10_000;
    /** A break this long starts a fresh turn; back sooner, the turn carries on. */
    static final long BREAK_MS = 5 * MINUTE_MS;
    /**
     * A running turn interrupted by a reboot, crash or service restart carries
     * on if the timer is back within this long; after a longer interruption
     * the next turn starts fresh.
     */
    static final long INTERRUPTION_KEEP_MS = 30 * MINUTE_MS;
    static final int DEFAULT_SOFT = 60;
    static final int DEFAULT_BUFFER = 10;
    static final int DEFAULT_HARD = DEFAULT_SOFT + DEFAULT_BUFFER;
    static final int MAX_MINUTES = 1440;

    private static final long NOT_SET = -1;

    static final class Reminder {
        final long at;
        final String message;
        final ReminderKind kind;

        Reminder(long at, String message, ReminderKind kind) {
            this.at = at;
            this.message = message;
            this.kind = kind;
        }
    }

    private final List<Reminder> reminders = new ArrayList<>();
    private boolean armed;
    private long used;
    private long startedAt = NOT_SET;
    private long pausedAt = NOT_SET;
    private long defaultSoft = DEFAULT_SOFT * MINUTE_MS;
    private long defaultHard = DEFAULT_HARD * MINUTE_MS;
    private long soft = defaultSoft;
    private long hard = defaultHard;
    private int nextReminder;

    void arm(int softMinutes, int bufferMinutes) {
        stop();
        defaultSoft = softMinutes * MINUTE_MS;
        defaultHard = (softMinutes + Math.max(0, bufferMinutes)) * MINUTE_MS;
        schedule(defaultSoft, defaultHard, 0, true);
        armed = true;
    }

    void stop() {
        armed = false;
        used = 0;
        startedAt = NOT_SET;
        pausedAt = NOT_SET;
    }

    boolean isArmed() { return armed; }
    boolean isRunning() { return startedAt != NOT_SET; }
    boolean isPaused() { return pausedAt != NOT_SET; }
    long softLimit() { return soft; }
    long hardLimit() { return hard; }
    long buffer() { return Math.max(0, hard - soft); }
    long defaultSoftLimit() { return defaultSoft; }
    long defaultHardLimit() { return defaultHard; }

    /**
     * Restores a persisted turn (see PersistedSession). A turn that was running or
     * paused restarts its break clock at {@code now}: downtime never completes a
     * break. A turn still waiting for its first activity stays waiting.
     */
    void restore(long soft, long hard, long defaultSoft, long defaultHard,
            long elapsed, boolean paused, long now) {
        stop();
        this.defaultSoft = defaultSoft;
        this.defaultHard = defaultHard;
        used = elapsed;
        schedule(soft, hard, elapsed, true);
        armed = true;
        pausedAt = paused ? now : NOT_SET;
    }

    /** Pauses without letting the break finish, e.g. while app detection is revoked. */
    void suspend(long now) {
        if (!armed) return;
        if (isRunning()) {
            used = elapsed(now);
            startedAt = NOT_SET;
        }
        if (used > 0 || pausedAt != NOT_SET) pausedAt = now;
    }

    void update(boolean active, long now) {
        if (!armed) return;
        if (breakFinished(now)) {
            used = 0;
            schedule(defaultSoft, defaultHard, 0, true);
            pausedAt = NOT_SET;
        }
        if (active && !isRunning()) {
            startedAt = now;
            pausedAt = NOT_SET;
        } else if (!active && isRunning()) {
            used = elapsed(now);
            startedAt = NOT_SET;
            pausedAt = now;
        }
    }

    void setRemaining(int minutes, long now) {
        long elapsed = elapsed(now);
        long newSoft = elapsed + minutes * MINUTE_MS;
        schedule(newSoft, newSoft + hard - soft, elapsed, minutes == 0);
        if (pausedAt != NOT_SET) pausedAt = now;
    }

    /**
     * Ends the turn at the hard limit now, buffer included: a parent stopping
     * this device from another family device. Elapsed is kept at or past the
     * limit so a restart restores an expired turn, never a fresh one.
     */
    void expire(long now) {
        used = Math.max(elapsed(now), hard);
        startedAt = NOT_SET;
        pausedAt = now;
        nextReminder = reminders.size();
    }

    void applyLimits(int softMinutes, int bufferMinutes, long now) {
        defaultSoft = softMinutes * MINUTE_MS;
        defaultHard = (softMinutes + Math.max(0, bufferMinutes)) * MINUTE_MS;
        schedule(defaultSoft, defaultHard, elapsed(now), false);
    }

    long remaining(long now) { return Math.max(0, soft - elapsed(now)); }
    long lockRemaining(long now) { return Math.max(0, hard - elapsed(now)); }
    boolean breakFinished(long now) { return pausedAt != NOT_SET && now - pausedAt >= BREAK_MS; }

    long elapsed(long now) { return used + (isRunning() ? now - startedAt : 0); }

    Reminder takeReminder(long now) {
        if (!isRunning() || nextReminder >= reminders.size()) return null;
        long elapsed = elapsed(now);
        Reminder latest = null;
        while (nextReminder < reminders.size() && reminders.get(nextReminder).at <= elapsed) {
            latest = reminders.get(nextReminder++);
        }
        return latest;
    }

    long nextUpdateIn(long now) {
        if (isRunning()) {
            long next = nextReminder < reminders.size() ? reminders.get(nextReminder).at : hard;
            return Math.max(0, next - elapsed(now));
        }
        if (pausedAt != NOT_SET) return BREAK_MS - (now - pausedAt);
        return NOT_SET;
    }

    private void schedule(long newSoft, long newHard, long elapsed, boolean includeTimeUpNow) {
        soft = newSoft;
        hard = newHard;
        reminders.clear();
        nextReminder = 0;
        long lastMinute = hard - MINUTE_MS;
        long finalWarning = hard - WARNING_MS;

        long buffer = hard - soft;
        String bufferNote = buffer <= 0 ? " No buffer — the phone will lock at zero."
            : " Then a " + buffer / MINUTE_MS + " minute buffer.";
        add(soft - 10 * MINUTE_MS, elapsed, finalWarning, ReminderKind.TEN_MINUTES_LEFT, "Ten minutes until it’s time to stop." + bufferNote);
        add(soft - 5 * MINUTE_MS, elapsed, finalWarning, ReminderKind.FIVE_MINUTES_LEFT, "Five minutes until it’s time to stop." + bufferNote);
        if (buffer <= 0 && soft - MINUTE_MS > elapsed) {
            add(soft - MINUTE_MS, elapsed, finalWarning, ReminderKind.ONE_MINUTE_LEFT,
                    "One minute until it’s time to stop. No buffer — the phone will lock at zero.");
        }
        if (soft < finalWarning && (soft > elapsed || (includeTimeUpNow && soft == elapsed))) {
            String timeUp = buffer <= 0 ? "Time’s up. Time to stop."
                : "Time’s up. Buffer time — the phone will lock in " + buffer / MINUTE_MS
                    + (buffer == MINUTE_MS ? " minute." : " minutes.");
            reminders.add(new Reminder(soft, timeUp, ReminderKind.TIME_UP));
        }
        if (soft + 5 * MINUTE_MS < lastMinute) {
            add(soft + 5 * MINUTE_MS, elapsed, finalWarning, ReminderKind.FIVE_MINUTES_OVER,
                    "Buffer time. The phone will lock in " + (hard - soft - 5 * MINUTE_MS) / MINUTE_MS + " minutes.");
        }
        if (lastMinute > soft) add(lastMinute, elapsed, finalWarning, ReminderKind.ONE_MINUTE_LEFT,
                "Buffer time. The phone will lock in one minute.");
        if (finalWarning >= elapsed) reminders.add(new Reminder(finalWarning,
                "The phone will lock in ten seconds.", ReminderKind.FINAL_COUNTDOWN));
        reminders.sort(Comparator.comparingLong(reminder -> reminder.at));
    }

    private void add(long at, long elapsed, long finalWarning, ReminderKind kind, String message) {
        if (at > elapsed && at < finalWarning) reminders.add(new Reminder(at, message, kind));
    }

    static String format(long millis) {
        long seconds = (millis + 999) / 1000;
        return String.format(Locale.getDefault(), "%d:%02d", seconds / 60, seconds % 60);
    }
}
