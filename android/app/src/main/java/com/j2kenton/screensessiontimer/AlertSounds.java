package com.j2kenton.screensessiontimer;

/**
 * Alert-sound setting, mirroring the Windows tray menu (Sounds → Off /
 * Key moments / All reminders, default Key moments). A spoken reminder
 * replaces the chime rather than playing over it, as on Windows.
 */
enum AlertSounds {
    OFF("Off"),
    KEY_MOMENTS("Key moments"),
    ALL_REMINDERS("All reminders");

    final String label;

    AlertSounds(String label) { this.label = label; }

    static AlertSounds parse(String stored) {
        if (stored != null) {
            for (AlertSounds setting : values()) {
                if (setting.name().equals(stored)) return setting;
            }
        }
        return KEY_MOMENTS;
    }

    /**
     * The setting a device starts with. Earlier versions chimed at every
     * reminder, so an upgraded install keeps All reminders rather than
     * quietly losing its ten- and five-minute chimes.
     */
    static AlertSounds initial(boolean existingInstall) {
        return existingInstall ? ALL_REMINDERS : KEY_MOMENTS;
    }

    boolean shouldPlay(ReminderKind alert) {
        if (alert == null || alert == ReminderKind.NONE) return false;
        return this == ALL_REMINDERS
                || (this == KEY_MOMENTS
                        && (alert == ReminderKind.TIME_UP || alert == ReminderKind.FINAL_COUNTDOWN));
    }

    /** Clicks for hiding the overlay follow the master setting, as on Windows. */
    boolean clickOnHide() { return this != OFF; }

    /** Moving only clicks when the separate move-click option is also on. */
    boolean clickOnMove(boolean moveSound) { return this != OFF && moveSound; }
}

/** Which reminder fired, so the sound setting can tell key moments apart. */
enum ReminderKind {
    NONE, TEN_MINUTES_LEFT, FIVE_MINUTES_LEFT, TIME_UP, FIVE_MINUTES_OVER,
    ONE_MINUTE_LEFT, FINAL_COUNTDOWN;

    /**
     * Bedtime/daily-limit warnings, classified the same way Windows classifies
     * them in ShowOtherLimit: heads-ups by time remaining, then buffer stages
     * (3 = limit reached, 4 = five minutes over, 5 = one minute left,
     * 6 = final countdown).
     */
    static ReminderKind forLimit(boolean grace, long remainingMs, int warningStage) {
        if (!grace) {
            return remainingMs > 5 * TimerSession.MINUTE_MS ? TEN_MINUTES_LEFT
                    : remainingMs > TimerSession.MINUTE_MS ? FIVE_MINUTES_LEFT : ONE_MINUTE_LEFT;
        }
        switch (warningStage) {
            case 3: return TIME_UP;
            case 4: return FIVE_MINUTES_OVER;
            case 5: return ONE_MINUTE_LEFT;
            default: return FINAL_COUNTDOWN;
        }
    }
}
