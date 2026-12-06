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
    OverlayCorner overlayCorner() {
        try { return OverlayCorner.valueOf(preferences.getString("overlay_corner", OverlayCorner.TOP_RIGHT.name())); }
        catch (IllegalArgumentException invalid) { return OverlayCorner.TOP_RIGHT; }
    }

    void setOverlayCorner(OverlayCorner corner) {
        preferences.edit().putString("overlay_corner", corner.name()).apply();
    }
    long disabledUntil() { return preferences.getLong("tracking_disabled_until", 0); }
    boolean dailyEnabled() { return preferences.getBoolean("daily_enabled", false); }
    int dailyMinutes() { return preferences.getInt("daily_minutes", DailyUsage.DEFAULT_MINUTES); }

    void setDailyLimit(boolean enabled, int minutes) {
        preferences.edit().putBoolean("daily_enabled", enabled).putInt("daily_minutes", minutes).apply();
    }

    DailyUsage dailyUsage() {
        return new DailyUsage(preferences.getLong("daily_day", Long.MIN_VALUE), preferences.getLong("daily_used", 0),
                preferences.getLong("daily_deadline", 0));
    }

    void saveDailyUsage(DailyUsage usage) {
        preferences.edit().putLong("daily_day", usage.day).putLong("daily_used", usage.used)
                .putLong("daily_deadline", usage.deadline).apply();
    }

    BedtimeSchedule bedtime() {
        return new BedtimeSchedule(preferences.getBoolean("bedtime_enabled", false),
                preferences.getInt("bedtime_start", 22 * 60), preferences.getInt("bedtime_end", 7 * 60));
    }

    void setBedtime(BedtimeSchedule schedule) {
        preferences.edit().putBoolean("bedtime_enabled", schedule.enabled)
                .putInt("bedtime_start", schedule.start).putInt("bedtime_end", schedule.end).apply();
    }

    long bedtimeDeadline(int window) {
        if (preferences.getInt("bedtime_window", 0) != window) return 0;
        long deadline = preferences.getLong("bedtime_deadline", 0);
        return deadline > 0 && !preferences.getBoolean("bedtime_ten_minutes", false)
                ? deadline + 5 * TimerSession.MINUTE_MS : deadline;
    }

    void startBedtimeGrace(int window, long deadline) {
        preferences.edit().putInt("bedtime_window", window).putLong("bedtime_deadline", deadline)
                .putBoolean("bedtime_ten_minutes", true).apply();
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
