package com.j2kenton.screensessiontimer;

import android.content.Context;
import android.content.SharedPreferences;

import java.util.Collections;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;

final class TimerPreferences {
    static final long UNTIL_ENABLED = -1;
    static final int MAX_DISABLE_HOURS = 24 * 365;
    private final SharedPreferences preferences;

    TimerPreferences(Context context) {
        preferences = context.getSharedPreferences("timer", Context.MODE_PRIVATE);
        // Before Alert sounds existed every reminder chimed. An install that
        // already has settings keeps that; only a new install starts on Key
        // moments, the Windows default. Decided once and stored.
        if (!preferences.contains("alert_sounds")) {
            setAlertSounds(AlertSounds.initial(!preferences.getAll().isEmpty()));
        }
    }

    int soft() { return preferences.getInt("soft_minutes", TimerSession.DEFAULT_SOFT); }

    /** Older installs stored the absolute lock time (70); migrate to a buffer (+10). */
    static int bufferFromLegacy(int soft, int hard) { return Math.max(0, hard - soft); }

    int sessionBuffer() {
        if (preferences.contains("session_buffer_minutes"))
            return Math.max(0, preferences.getInt("session_buffer_minutes", TimerSession.DEFAULT_BUFFER));
        return bufferFromLegacy(soft(), preferences.getInt("hard_minutes", TimerSession.DEFAULT_HARD));
    }
    boolean watchLimit() { return preferences.getBoolean("watch_limit_enabled", true); }
    boolean spoken() { return preferences.getBoolean("speak_reminders", false); }
    AlertSounds alertSounds() { return AlertSounds.parse(preferences.getString("alert_sounds", null)); }
    boolean moveSound() { return preferences.getBoolean("move_sound", false); }

    void setAlertSounds(AlertSounds sounds) {
        preferences.edit().putString("alert_sounds", sounds.name()).apply();
    }

    void setMoveSound(boolean enabled) {
        preferences.edit().putBoolean("move_sound", enabled).apply();
    }

    /**
     * Set while the accessibility service is connected and cleared on a clean
     * disconnect, so a later start can tell a force-stop, crash or restart
     * from a parent turning the service off. commit(): the marker has to
     * survive the process being killed, which is the case it exists for.
     */
    boolean serviceRunning() { return preferences.getBoolean("service_running", false); }

    void setServiceRunning(boolean running) {
        preferences.edit().putBoolean("service_running", running).commit();
    }

    /** Latest parent-facing health event (permission lost, unclean shutdown). */
    String healthEvent() { return preferences.getString("health_event", null); }
    long healthEventAt() { return preferences.getLong("health_event_at", 0); }

    void recordHealthEvent(String event) {
        preferences.edit().putString("health_event", event)
                .putLong("health_event_at", System.currentTimeMillis()).commit();
    }

    void clearHealthEvent() {
        preferences.edit().remove("health_event").remove("health_event_at").commit();
    }
    boolean overlay() { return preferences.getBoolean("countdown_overlay", true); }

    /** Apart from save(): anyone can change this, so it must not touch a limit or the turn. */
    void setOverlay(boolean enabled) {
        preferences.edit().putBoolean("countdown_overlay", enabled).apply();
    }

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
    int dailyBuffer() {
        return Math.max(0, preferences.getInt("daily_buffer_minutes", DailyUsage.DEFAULT_BUFFER_MINUTES));
    }

    void setDailyLimit(boolean enabled, int minutes, int bufferMinutes) {
        preferences.edit().putBoolean("daily_enabled", enabled).putInt("daily_minutes", minutes)
                .putInt("daily_buffer_minutes", Math.max(0, bufferMinutes)).apply();
    }

    DailyUsage dailyUsage() {
        long deadline = preferences.getLong("daily_deadline", 0);
        long clamped = DailyUsage.clampGraceDeadline(deadline, System.currentTimeMillis(),
                dailyBuffer() * TimerSession.MINUTE_MS);
        // Save the clamped value, or every load would grant a fresh buffer.
        if (clamped != deadline) preferences.edit().putLong("daily_deadline", clamped).commit();
        return new DailyUsage(preferences.getLong("daily_day", Long.MIN_VALUE), preferences.getLong("daily_used", 0),
                clamped);
    }

    void saveDailyUsage(DailyUsage usage) {
        // commit(), as in saveSession: a force-stop must not lose the daily total.
        preferences.edit().putLong("daily_day", usage.day).putLong("daily_used", usage.used)
                .putLong("daily_deadline", usage.deadline).commit();
    }

    BedtimeSchedule bedtime() {
        return new BedtimeSchedule(preferences.getBoolean("bedtime_enabled", false),
                preferences.getInt("bedtime_start", 22 * 60), preferences.getInt("bedtime_end", 7 * 60),
                Math.max(0, preferences.getInt("bedtime_buffer_minutes", DailyUsage.DEFAULT_BUFFER_MINUTES)));
    }

    void setBedtime(BedtimeSchedule schedule) {
        preferences.edit().putBoolean("bedtime_enabled", schedule.enabled)
                .putInt("bedtime_start", schedule.start).putInt("bedtime_end", schedule.end)
                .putInt("bedtime_buffer_minutes", schedule.bufferMinutes).apply();
    }

    long bedtimeDeadline(int window, long wall) {
        if (preferences.getInt("bedtime_window", 0) != window) return 0;
        long stored = preferences.getLong("bedtime_deadline", 0);
        // Deadlines from before the buffer was configurable were five minutes
        // after bedtime; shift by the difference from the configured buffer.
        long deadline = stored > 0 && !preferences.getBoolean("bedtime_ten_minutes", false)
                ? stored + (bedtime().bufferMinutes - 5) * TimerSession.MINUTE_MS : stored;
        long clamped = DailyUsage.clampGraceDeadline(deadline, wall,
                bedtime().bufferMinutes * TimerSession.MINUTE_MS);
        // Save the clamped value, or every read would grant a fresh buffer.
        if (clamped != stored) {
            preferences.edit().putLong("bedtime_deadline", clamped)
                    .putBoolean("bedtime_ten_minutes", true).commit();
        }
        return clamped;
    }

    void startBedtimeGrace(int window, long deadline) {
        preferences.edit().putInt("bedtime_window", window).putLong("bedtime_deadline", deadline)
                .putBoolean("bedtime_ten_minutes", true).commit();
    }

    static boolean isDisabled(long until, long now) { return until == UNTIL_ENABLED || until > now; }

    boolean setDisabledUntil(long until) {
        SharedPreferences.Editor editor = preferences.edit().putLong("tracking_disabled_until", until);
        // A parent disabling the timer ends the turn; the next enable starts fresh,
        // even if the service never ran while disabled.
        if (until != 0) removeSession(editor);
        return editor.commit();
    }

    /** Shifts stored wall-clock deadlines by a detected device-clock change. */
    void adjustClockChange(long deltaMs) {
        SharedPreferences.Editor editor = preferences.edit();
        boolean changed = false;
        long bedtimeDeadline = preferences.getLong("bedtime_deadline", 0);
        if (bedtimeDeadline > 0) {
            editor.putLong("bedtime_deadline", bedtimeDeadline + deltaMs);
            changed = true;
        }
        long disabledUntil = disabledUntil();
        if (disabledUntil > 0) {
            editor.putLong("tracking_disabled_until", disabledUntil + deltaMs);
            changed = true;
        }
        if (changed) editor.commit();
    }

    PersistedSession persistedSession() {
        if (!preferences.getBoolean("session_saved", false)) return null;
        return new PersistedSession(preferences.getLong("session_soft", 0),
                preferences.getLong("session_hard", 0),
                preferences.getLong("session_default_soft", 0),
                preferences.getLong("session_default_hard", 0),
                preferences.getLong("session_elapsed", 0),
                preferences.getBoolean("session_running", false),
                preferences.getBoolean("session_paused", false),
                preferences.getBoolean("session_cutoff", false),
                preferences.getLong("session_saved_wall", 0),
                preferences.getLong("session_saved_elapsed", 0),
                preferences.getInt("session_boot_count", -1));
    }

    void saveSession(PersistedSession session) {
        // commit(), not apply(): a force-stop right after saving must not lose it.
        preferences.edit().putBoolean("session_saved", true)
                .putLong("session_soft", session.soft).putLong("session_hard", session.hard)
                .putLong("session_default_soft", session.defaultSoft)
                .putLong("session_default_hard", session.defaultHard)
                .putLong("session_elapsed", session.elapsed)
                .putBoolean("session_running", session.running)
                .putBoolean("session_paused", session.paused)
                .putBoolean("session_cutoff", session.cutoff)
                .putLong("session_saved_wall", session.savedWall)
                .putLong("session_saved_elapsed", session.savedElapsed)
                .putInt("session_boot_count", session.bootCount).commit();
    }

    void clearSession() {
        removeSession(preferences.edit()).commit();
    }

    private SharedPreferences.Editor removeSession(SharedPreferences.Editor editor) {
        return editor.remove("session_saved").remove("session_soft").remove("session_hard")
                .remove("session_default_soft").remove("session_default_hard")
                .remove("session_elapsed").remove("session_running").remove("session_paused")
                .remove("session_cutoff").remove("session_saved_wall")
                .remove("session_saved_elapsed").remove("session_boot_count");
    }

    // Bonus languages, saved under their old name: off until a parent enables them and picks
    // at least one language. Older installs have no keys, which reads as
    // off with the default video apps preselected in the picker.
    boolean freeLanguagesEnabled() { return preferences.getBoolean("free_languages_enabled", false); }

    Set<String> freeLanguageCodes() {
        return FreeLanguage.parseCodes(preferences.getString("free_language_codes", ""));
    }

    Set<String> freeLanguageApps() {
        Set<String> stored = preferences.getStringSet("free_language_apps", null);
        return stored == null ? FreeLanguage.defaultApps() : new HashSet<>(stored);
    }

    /** Minutes for each chosen language, 0 for no limit; empty while the feature is off. */
    Map<String, Integer> bonusLanguages() {
        return freeLanguagesEnabled() ? languageLimits() : Collections.emptyMap();
    }

    Map<String, Integer> languageLimits() {
        return FreeLanguage.parseLimits(freeLanguageCodes(), preferences.getString("language_limits", ""));
    }

    LanguageTime languageTime() {
        return LanguageTime.restore(preferences.getString("language_time", null), System.currentTimeMillis());
    }

    void saveLanguageTime(LanguageTime time, long now) {
        // commit(), as in saveDailyUsage: a force-stop must not lose the time used.
        preferences.edit().putString("language_time", time.save(now, System.currentTimeMillis())).commit();
    }

    void saveFreeLanguages(boolean enabled, Map<String, Integer> languages, Set<String> apps) {
        preferences.edit().putBoolean("free_languages_enabled", enabled)
                .putString("free_language_codes", FreeLanguage.formatCodes(languages.keySet()))
                .putString("language_limits", FreeLanguage.formatLimits(languages))
                .putStringSet("free_language_apps", new HashSet<>(apps)).apply();
    }

    void setSpoken(boolean enabled) {
        preferences.edit().putBoolean("speak_reminders", enabled).apply();
    }

    void save(int soft, int buffer, boolean overlay, boolean watchLimit) {
        SharedPreferences.Editor editor = preferences.edit().putInt("soft_minutes", soft)
                .putInt("session_buffer_minutes", Math.max(0, buffer))
                // Kept in step so an older build still reads the same cutoff.
                .putInt("hard_minutes", soft + Math.max(0, buffer)).putBoolean("countdown_overlay", overlay)
                .putBoolean("watch_limit_enabled", watchLimit);
        // A parent switching the watch limit off ends the turn, as disabling does.
        if (!watchLimit) removeSession(editor);
        editor.apply();
    }
}
