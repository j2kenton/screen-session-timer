package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.content.SharedPreferences;

final class TimerPreferences {
    static final long UNTIL_ENABLED = -1;
    static final int MAX_DISABLE_HOURS = 24 * 365;
    private final SharedPreferences preferences;

    TimerPreferences(Context context) {
        preferences = context.getSharedPreferences("timer", Context.MODE_PRIVATE);
    }

    int soft() { return preferences.getInt("soft_minutes", TimerSession.DEFAULT_SOFT); }
    int hard() { return preferences.getInt("hard_minutes", TimerSession.DEFAULT_HARD); }
    boolean watchLimit() { return preferences.getBoolean("watch_limit_enabled", true); }
    boolean spoken() { return preferences.getBoolean("speak_reminders", false); }
    boolean overlay() { return preferences.getBoolean("countdown_overlay", true); }
    long disabledUntil() { return preferences.getLong("tracking_disabled_until", 0); }

    BedtimeSchedule bedtime() {
        return new BedtimeSchedule(preferences.getBoolean("bedtime_enabled", false),
                preferences.getInt("bedtime_start", 22 * 60), preferences.getInt("bedtime_end", 7 * 60));
    }

    void setBedtime(BedtimeSchedule schedule) {
        preferences.edit().putBoolean("bedtime_enabled", schedule.enabled)
                .putInt("bedtime_start", schedule.start).putInt("bedtime_end", schedule.end).apply();
    }

    long bedtimeDeadline(int window) {
        return preferences.getInt("bedtime_window", 0) == window ? preferences.getLong("bedtime_deadline", 0) : 0;
    }

    void startBedtimeGrace(int window, long deadline) {
        preferences.edit().putInt("bedtime_window", window).putLong("bedtime_deadline", deadline).apply();
    }

    static boolean isDisabled(long until, long now) { return until == UNTIL_ENABLED || until > now; }

    boolean setDisabledUntil(long until) {
        return preferences.edit().putLong("tracking_disabled_until", until).commit();
    }

    void setSpoken(boolean enabled) {
        preferences.edit().putBoolean("speak_reminders", enabled).apply();
    }

    void save(int soft, int hard, boolean overlay, boolean watchLimit) {
        preferences.edit().putInt("soft_minutes", soft).putInt("hard_minutes", hard)
                .putBoolean("countdown_overlay", overlay).putBoolean("watch_limit_enabled", watchLimit).apply();
    }
}
