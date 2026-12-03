package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.content.SharedPreferences;

final class TimerPreferences {
    private final SharedPreferences preferences;

    TimerPreferences(Context context) {
        preferences = context.getSharedPreferences("timer", Context.MODE_PRIVATE);
    }

    int soft() { return preferences.getInt("soft_minutes", TimerSession.DEFAULT_SOFT); }
    int hard() { return preferences.getInt("hard_minutes", TimerSession.DEFAULT_HARD); }
    boolean spoken() { return preferences.getBoolean("speak_reminders", false); }
    boolean overlay() { return preferences.getBoolean("countdown_overlay", true); }

    void setSpoken(boolean enabled) {
        preferences.edit().putBoolean("speak_reminders", enabled).apply();
    }

    void save(int soft, int hard, boolean overlay) {
        preferences.edit().putInt("soft_minutes", soft).putInt("hard_minutes", hard)
                .putBoolean("countdown_overlay", overlay).apply();
    }
}
