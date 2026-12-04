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
    boolean spoken() { return preferences.getBoolean("speak_reminders", false); }
    boolean overlay() { return preferences.getBoolean("countdown_overlay", true); }
    long disabledUntil() { return preferences.getLong("tracking_disabled_until", 0); }

    static boolean isDisabled(long until, long now) { return until == UNTIL_ENABLED || until > now; }

    boolean setDisabledUntil(long until) {
        return preferences.edit().putLong("tracking_disabled_until", until).commit();
    }

    void setSpoken(boolean enabled) {
        preferences.edit().putBoolean("speak_reminders", enabled).apply();
    }

    void save(int soft, int hard, boolean overlay) {
        preferences.edit().putInt("soft_minutes", soft).putInt("hard_minutes", hard)
                .putBoolean("countdown_overlay", overlay).apply();
    }
}
