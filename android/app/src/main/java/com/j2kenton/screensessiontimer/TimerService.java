package com.j2kenton.screensessiontimer;

import android.accessibilityservice.AccessibilityService;
import android.app.KeyguardManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.graphics.drawable.Icon;
import android.media.MediaMetadata;
import android.media.session.MediaController;
import android.media.session.MediaSessionManager;
import android.media.session.PlaybackState;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.provider.Settings;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityWindowInfo;

import java.time.Instant;
import java.time.LocalDateTime;
import java.time.ZoneId;
import java.time.temporal.ChronoUnit;
import java.util.Collections;
import java.util.EnumMap;
import java.util.HashSet;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;

public final class TimerService extends AccessibilityService {
    public static final class RestoreOverlayReceiver extends BroadcastReceiver {
        @Override public void onReceive(Context context, Intent intent) {
            TimerService service = connected();
            if (service != null && service.preferences.overlay()) {
                service.overlay.restore();
                service.refresh();
            }
        }
    }

    private static final String STATUS_CHANNEL = "timer_status";
    private static final String WARNING_CHANNEL = "timer_warnings";
    // Channel id kept from when it only silenced spoken reminders, so existing
    // per-channel settings on the device carry over.
    private static final String SILENT_WARNING_CHANNEL = "spoken_timer_warnings";
    private static final int STATUS_NOTIFICATION = 1;
    private static final int WARNING_NOTIFICATION = 2;
    private static final long FOREGROUND_POLL_MS = 1_000;
    private static final long SCREEN_OFF_POLL_MS = 12_000;
    private static TimerService connected;
    private static final ExecutorService FAMILY_WORKER = Executors.newSingleThreadExecutor();

    private enum Countdown { WATCH_LIMIT, SESSION_CUTOFF, BEDTIME_START, BEDTIME_LOCK, DAILY_REMAINING, DAILY_LOCK, LANGUAGE_REMAINING, LANGUAGE_LOCK }

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable updateTimer = this::refresh;
    private final TimerSession session = new TimerSession();
    private final SessionCutoff sessionCutoff = new SessionCutoff();
    private final BroadcastReceiver display = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            String action = intent.getAction();
            if (Intent.ACTION_SCREEN_OFF.equals(action)) log("Screen off");
            else if (Intent.ACTION_SCREEN_ON.equals(action)) log("Screen on");
            else if (Intent.ACTION_USER_PRESENT.equals(action)) log("Phone unlocked");
            refresh();
        }
    };

    private TrackedApps tracked;
    private TimerPreferences preferences;
    private DailyUsage dailyUsage;
    private CountdownOverlay overlay;
    private SpokenReminders spoken;
    private NotificationManager notifications;
    private PowerManager power;
    private KeyguardManager keyguard;
    private ForegroundApp foreground;
    private boolean cutoffWarningShown;
    // A parent stopped this device from another family device: lock even
    // though no tracked app is in the foreground, and say so.
    private boolean remoteStop;
    private final EnumMap<LimitNotice.Kind, LimitNotice> limitWarnings = new EnumMap<>(LimitNotice.Kind.class);
    private boolean showingOtherLimit;
    private long hintUntil;
    private long cutoffRetryAt;
    private boolean previousActive;
    private LimitNotice.Kind reentryGraceKind;
    private long reentryGraceWindow;
    private long notifiedDeadline = -1;
    private long notifiedRemaining = -1;
    private Countdown notifiedCountdown;
    private boolean notifiedCanRestore;
    private long lastSessionSaveAt = -5_000;
    private boolean persistedCutoff;
    private long lastSampleWall;
    private long lastSampleElapsed;
    private Boolean lastUsageAccess;
    private Boolean lastNotificationsEnabled;
    private volatile FamilyNetwork.Link familyLink;
    private FamilyNetwork familyNetwork;
    private final Runnable retryFamily = () -> configureFamily(familyLink);
    // Usage-log transition state: log changes, never per-second ticks.
    private final Set<String> loggedTrackedApps = new HashSet<>();
    private final Set<String> loggedLimitBuffers = new HashSet<>();
    private boolean loggedRunning;
    private boolean loggedBuffer;
    private boolean loggedDisabled;
    private boolean loggedUsageAccessLost;
    private boolean trackedAppsSeeded;
    private LanguageTime languageTime;
    private long languageLockRetryAt;
    // Current bonus-language verdict (null when only premium plays) and the
    // log transition key for it, so start/stop log once each.
    private FreeLanguage.Verdict freeVerdict;
    private String loggedFreeKey = "";
    // The bonus language on screen whose own time ran out, so it is counted as
    // premium ("" when none), and the ones the child has been told about.
    private String usedUpLanguage = "";
    private final Set<String> toldUsedUp = new HashSet<>();
    private LanguageMessage usedUpNote;
    private long usedUpNoteUntil;
    private long lastMediaPollAt = -10_000;
    private final Map<String, Integer> mediaTitleHashes = new HashMap<>();

    private void log(String message) { UsageLog.append(this, message); }

    static TimerService connected() {
        return connected;
    }

    @Override protected void onServiceConnected() {
        if (connected == this) return;
        tracked = new TrackedApps(this);
        preferences = new TimerPreferences(this);
        dailyUsage = preferences.dailyUsage();
        languageTime = preferences.languageTime();
        overlay = new CountdownOverlay(this, preferences);
        spoken = new SpokenReminders(this);
        foreground = new ForegroundApp(this);
        notifications = getSystemService(NotificationManager.class);
        power = getSystemService(PowerManager.class);
        keyguard = getSystemService(KeyguardManager.class);
        notifications.createNotificationChannel(new NotificationChannel(STATUS_CHANNEL,
                "Countdown", NotificationManager.IMPORTANCE_LOW));
        notifications.createNotificationChannel(new NotificationChannel(WARNING_CHANNEL,
                "Time warnings", NotificationManager.IMPORTANCE_HIGH));
        // Reminders that are spoken, or that the alert-sound setting keeps
        // quiet, still show as a heads-up warning, just without a chime. The
        // sounding channel keeps the system notification sound, so silent
        // mode, Do Not Disturb and the channel's own settings all apply.
        NotificationChannel silentChannel = new NotificationChannel(SILENT_WARNING_CHANNEL,
                "Silent time warnings", NotificationManager.IMPORTANCE_HIGH);
        silentChannel.setSound(null, null);
        notifications.createNotificationChannel(silentChannel);

        IntentFilter filter = new IntentFilter(Intent.ACTION_SCREEN_OFF);
        filter.addAction(Intent.ACTION_SCREEN_ON);
        filter.addAction(Intent.ACTION_USER_PRESENT);
        filter.addAction(Intent.ACTION_TIME_CHANGED);
        filter.addAction(Intent.ACTION_TIMEZONE_CHANGED);
        if (Build.VERSION.SDK_INT >= 33) {
            registerReceiver(display, filter, Context.RECEIVER_NOT_EXPORTED);
        } else {
            registerReceiver(display, filter);
        }
        if (preferences.serviceRunning()) {
            preferences.recordHealthEvent("The timer service last stopped without a clean "
                    + "shutdown (device restart, app update, force-stop or crash).");
        }
        preferences.setServiceRunning(true);
        lastUsageAccess = ForegroundApp.hasAccess(this);
        lastNotificationsEnabled = notifications.areNotificationsEnabled();
        connected = this;
        try {
            log("Timer service started (version "
                    + getPackageManager().getPackageInfo(getPackageName(), 0).versionName + ")");
        } catch (android.content.pm.PackageManager.NameNotFoundException ignored) {
            log("Timer service started");
        }
        restoreSession();
        familySettingsChanged();
        refresh();
    }

    /**
     * Window events only: which packages have a window on screen. This is what
     * lets a paused-but-visible split-screen pane or picture-in-picture window
     * keep counting; Usage Access alone only reports resumed activities. Window
     * content is never read (canRetrieveWindowContent stays off), so a window is
     * identified by the package on its event and pruned by window id against the
     * application windows Android still reports. Limits: a window that appears
     * while the service is off is only picked up on its next window change, and
     * some devices may not report every removal, in which case pruning is the
     * backstop and a stale entry can keep counting until the screen turns off.
     */
    @Override public void onAccessibilityEvent(AccessibilityEvent event) {
        if (foreground == null || connected != this) return;
        CharSequence packageName = event.getPackageName();
        String app = packageName == null ? null : packageName.toString();
        if (app != null && app.equals(getPackageName())) app = null;
        boolean changed = false;
        if (event.getEventType() == AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED) {
            foreground.windowShown(event.getWindowId(), app);
            changed = true;
        } else if (event.getEventType() == AccessibilityEvent.TYPE_WINDOWS_CHANGED) {
            int changes = event.getWindowChanges();
            if ((changes & AccessibilityEvent.WINDOWS_CHANGE_REMOVED) != 0) {
                foreground.windowRemoved(event.getWindowId());
            } else if ((changes & (AccessibilityEvent.WINDOWS_CHANGE_ADDED
                    | AccessibilityEvent.WINDOWS_CHANGE_PIP
                    | AccessibilityEvent.WINDOWS_CHANGE_ACTIVE
                    | AccessibilityEvent.WINDOWS_CHANGE_FOCUSED)) != 0) {
                foreground.windowShown(event.getWindowId(), app);
            }
            pruneWindows();
            changed = (changes & (AccessibilityEvent.WINDOWS_CHANGE_REMOVED
                    | AccessibilityEvent.WINDOWS_CHANGE_ADDED
                    | AccessibilityEvent.WINDOWS_CHANGE_PIP)) != 0;
        }
        if (changed) refresh();
    }

    private void pruneWindows() {
        List<AccessibilityWindowInfo> windows = getWindows();
        if (windows == null) return;
        Set<Integer> applicationWindows = new HashSet<>();
        for (AccessibilityWindowInfo window : windows) {
            if (window.getType() == AccessibilityWindowInfo.TYPE_APPLICATION) {
                applicationWindows.add(window.getId());
            }
        }
        foreground.retainWindows(applicationWindows);
    }

    @Override public void onInterrupt() { }

    @Override public boolean onUnbind(Intent intent) {
        disconnect();
        return super.onUnbind(intent);
    }

    @Override public void onDestroy() {
        disconnect();
        super.onDestroy();
    }

    private void disconnect() {
        if (connected != this) return;
        log("Timer service stopped");
        connected = null;
        FreeLanguageSignals.clear();
        // A clean disconnect (parent turning Accessibility off) clears the
        // marker; a kill or force-stop never reaches here, which is exactly
        // what the next start reports in Parent controls → Timer health.
        preferences.setServiceRunning(false);
        lastUsageAccess = null;
        lastNotificationsEnabled = null;
        configureFamily(null);
        handler.removeCallbacks(updateTimer);
        if (dailyUsage.isDirty()) preferences.saveDailyUsage(dailyUsage);
        if (languageTime.isDirty()) preferences.saveLanguageTime(languageTime, SystemClock.elapsedRealtime());
        // Persist, do not clear: toggling Accessibility or force-stopping the app
        // must not hand out a fresh turn when the service comes back.
        persistSession(true);
        session.stop();
        sessionCutoff.clear();
        cutoffWarningShown = false;
        clearCountdown();
        spoken.release();
        unregisterReceiver(display);
    }

    void arm(boolean test) {
        if (!ForegroundApp.hasAccess(this) || !preferences.watchLimit()
                || TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis())) return;
        resetForNextApp();
        beginSession(test);
        refresh();
    }

    private void beginSession(boolean test) {
        if (preferences.spoken()) spoken.prepare();
        session.arm(test ? 1 : preferences.soft(), test ? 0 : preferences.sessionBuffer());
        loggedBuffer = false;
        log(test ? "One-minute test session started"
                : "Session started: " + preferences.soft() + " minutes + " + preferences.sessionBuffer() + " buffer");
        persistSession(true);
    }

    private void restoreSession() {
        PersistedSession saved = preferences.persistedSession();
        if (saved == null) return;
        long now = SystemClock.elapsedRealtime();
        if (saved.freshAfterInterruption(System.currentTimeMillis(), now, bootCount())) {
            preferences.clearSession();
            if (!dailyLimitUsedUp()) languageTime.renew();
            log("The timer was off for more than half an hour during a turn. Starting a fresh turn.");
            return;
        }
        if (saved.restore(session, System.currentTimeMillis(), now, bootCount())) {
            sessionCutoff.start(now);
            cutoffWarningShown = false;
        }
        persistedCutoff = sessionCutoff.pending();
        if (session.isArmed()) log(sessionCutoff.pending()
                ? "Restored an expired turn after restart"
                : "Restored the current turn after restart: " + TimerSession.format(session.remaining(now)) + " remaining");
        // The first refresh re-saves with fresh timestamps, so a second restart
        // measures downtime from here, not from before this restore.
        lastSessionSaveAt = -5_000;
    }

    /** Saves the turn about every five seconds, and immediately on cutoff changes. */
    private void persistSession(boolean force) {
        if (preferences == null || (!session.isArmed() && !sessionCutoff.pending())) return;
        long now = SystemClock.elapsedRealtime();
        if (!force && sessionCutoff.pending() == persistedCutoff && now - lastSessionSaveAt < 5_000) return;
        preferences.saveSession(PersistedSession.of(session, sessionCutoff.pending(), now,
                System.currentTimeMillis(), bootCount()));
        lastSessionSaveAt = now;
        persistedCutoff = sessionCutoff.pending();
    }

    private int bootCount() {
        try {
            return Settings.Global.getInt(getContentResolver(), Settings.Global.BOOT_COUNT);
        } catch (Settings.SettingNotFoundException unavailable) {
            return -1;
        }
    }

    /** A detection service reported a new verdict; re-evaluate promptly. */
    void freeLanguageSignalChanged() {
        handler.post(updateTimer);
    }

    /**
     * Media-session titles for bonus-language detection, polled while bonus
     * languages are on. Needs the parent-granted notification access;
     * without it this quietly does nothing and videos count as usual. Only
     * a playing session counts as evidence, and only the verdict is kept:
     * the title text is examined in memory and discarded. A new title also
     * drops what was read off the previous video's screen.
     */
    private void pollMediaSessions(long now) {
        if (!preferences.freeLanguagesEnabled() || now - lastMediaPollAt < 2_000) return;
        lastMediaPollAt = now;
        MediaSessionManager sessions = getSystemService(MediaSessionManager.class);
        if (sessions == null) return;
        List<MediaController> controllers;
        try {
            controllers = sessions.getActiveSessions(MediaNotificationListener.component(this));
        } catch (SecurityException noAccess) {
            return;
        }
        java.util.Set<String> apps = preferences.freeLanguageApps();
        for (MediaController controller : controllers) {
            String app = controller.getPackageName();
            if (app == null || !apps.contains(app)) continue;
            PlaybackState state = controller.getPlaybackState();
            boolean playing = state != null && (state.getState() == PlaybackState.STATE_PLAYING
                    || state.getState() == PlaybackState.STATE_BUFFERING);
            String language = "";
            if (playing) {
                MediaMetadata metadata = controller.getMetadata();
                String title = metadata == null ? null : metadata.getString(MediaMetadata.METADATA_KEY_TITLE);
                String artist = metadata == null ? null : metadata.getString(MediaMetadata.METADATA_KEY_ARTIST);
                String text = ((title == null ? "" : title) + " " + (artist == null ? "" : artist)).trim();
                Integer previous = mediaTitleHashes.put(app, text.hashCode());
                if (previous != null && previous != text.hashCode()) FreeLanguageSignals.clearText(app);
                language = FreeLanguage.titleLanguage(text);
            }
            FreeLanguageSignals.report(new FreeLanguage.Signal(app, language,
                    FreeLanguage.Source.MEDIA_TITLE, now));
        }
    }

    void settingsChanged() {
        limitWarnings.remove(LimitNotice.Kind.BEDTIME);
        limitWarnings.remove(LimitNotice.Kind.LANGUAGE);
        if (!preferences.spoken()) spoken.stop();
        else if (session.isArmed()) spoken.prepare();
        refresh();
    }

    // The next few come from the Alerts window, which anyone can open, so
    // unlike settingsChanged() they start no limit or warning over.
    void speechChanged() {
        if (!preferences.spoken()) spoken.stop();
        else if (session.isArmed()) spoken.prepare();
        refresh();
    }

    void countdownChanged() {
        overlay.restore();
        refresh();
    }

    boolean overlayHidden() { return overlay.isSnoozed(SystemClock.elapsedRealtime()); }

    void toggleOverlayHidden() {
        if (overlayHidden()) overlay.restore();
        else overlay.hideForFiveMinutes();
        refresh();
    }

    void dailySettingsChanged() {
        limitWarnings.remove(LimitNotice.Kind.DAILY);
        settingsChanged();
    }

    void familySettingsChanged() {
        configureFamily(FamilyNetwork.Link.load(this));
    }

    private void configureFamily(FamilyNetwork.Link link) {
        handler.removeCallbacks(retryFamily);
        familyLink = link;
        FAMILY_WORKER.execute(() -> {
            if (familyLink != link) return;
            if (familyNetwork != null) familyNetwork.close();
            familyNetwork = null;
            if (link == null) return;
            try {
                familyNetwork = new FamilyNetwork(link, minutes -> applyFamilyTime(link, minutes),
                        () -> readFamilyStatus(link), () -> applyFamilyStop(link));
            } catch (Exception error) {
                android.util.Log.w("ScreenSessionTimer", "Family network unavailable", error);
                handler.post(() -> {
                    if (connected == this && familyLink == link) handler.postDelayed(retryFamily, 10_000);
                });
            }
        });
    }

    private FamilyNetwork.Status readFamilyStatus(FamilyNetwork.Link link) {
        FutureTask<FamilyNetwork.Status> task = new FutureTask<>(() -> {
            if (connected != this || familyLink != link) return FamilyNetwork.Status.UNKNOWN;
            if (!preferences.watchLimit() || TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis()))
                return new FamilyNetwork.Status("DISABLED", -1);
            if (!session.isArmed()) return new FamilyNetwork.Status("IDLE", -1);
            long remaining = session.remaining(SystemClock.elapsedRealtime());
            boolean active = session.isRunning() && power.isInteractive() && !keyguard.isKeyguardLocked();
            return new FamilyNetwork.Status(active ? "ACTIVE" : "PAUSED", (int)((remaining + 999) / 1000));
        });
        handler.post(task);
        try { return task.get(700, TimeUnit.MILLISECONDS); }
        catch (InterruptedException stopped) {
            Thread.currentThread().interrupt();
            return FamilyNetwork.Status.UNKNOWN;
        } catch (java.util.concurrent.ExecutionException | java.util.concurrent.TimeoutException unavailable) {
            return FamilyNetwork.Status.UNKNOWN;
        } finally { task.cancel(false); }
    }

    private String applyFamilyTime(FamilyNetwork.Link link, int minutes) {
        FutureTask<String> task = new FutureTask<>(() -> {
            if (connected != this || familyLink != link || !session.isArmed() || !preferences.watchLimit()
                    || TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis())) return "NO_TURN";
            updateRemaining(minutes);
            log("Time remaining set from another device to " + minutes + " minutes");
            handler.post(updateTimer);
            return "APPLIED";
        });
        handler.post(task);
        try { return task.get(2200, TimeUnit.MILLISECONDS); }
        catch (InterruptedException stopped) {
            task.cancel(false);
            Thread.currentThread().interrupt();
            return "UNAVAILABLE";
        } catch (java.util.concurrent.ExecutionException | java.util.concurrent.TimeoutException unavailable) {
            task.cancel(false);
            return "UNAVAILABLE";
        }
    }

    /**
     * Immediate cutoff from another family device, authorised by the same
     * family passphrase proof as setting time. The current turn (if any)
     * expires at once, buffer included, and the phone locks after a few
     * seconds' notice even if no tracked app is in the foreground. An idle
     * or disabled device simply locks once and stays idle or disabled.
     * Nothing is queued: an unreachable device never receives a stale stop.
     */
    private String applyFamilyStop(FamilyNetwork.Link link) {
        FutureTask<String> task = new FutureTask<>(() -> {
            if (connected != this || familyLink != link) return "UNAVAILABLE";
            long now = SystemClock.elapsedRealtime();
            boolean hadTurn = session.isArmed() && preferences.watchLimit()
                    && !TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis());
            // Time remaining goes to zero, buffer included. Once the phone has
            // locked, unlocking it starts the next turn as after any turn
            // that ran out.
            if (hadTurn) session.expire(now);
            sessionCutoff.start(now, 3_000);
            remoteStop = true;
            cutoffWarningShown = true;
            if (preferences.spoken()) spoken.prepare();
            postReminder("Stopped by a parent. The phone will lock now.", ReminderKind.TIME_UP, "");
            persistSession(true);
            log(hadTurn
                    ? "Parent stopped this device from another family device. Turn expired; locking now."
                    : "Parent stopped this device from another family device. Locking now.");
            handler.post(updateTimer);
            return "APPLIED";
        });
        handler.post(task);
        try { return task.get(2200, TimeUnit.MILLISECONDS); }
        catch (InterruptedException stopped) {
            task.cancel(false);
            Thread.currentThread().interrupt();
            return "UNAVAILABLE";
        } catch (java.util.concurrent.ExecutionException | java.util.concurrent.TimeoutException unavailable) {
            task.cancel(false);
            return "UNAVAILABLE";
        }
    }

    void sessionLimitsChanged() {
        if (session.isArmed()) {
            long now = SystemClock.elapsedRealtime();
            spoken.stop();
            session.applyLimits(preferences.soft(), preferences.sessionBuffer(), now);
            if (session.lockRemaining(now) > 0) { sessionCutoff.clear(); remoteStop = false; }
            persistSession(true);
        }
        settingsChanged();
    }

    void setRemaining(int minutes) {
        if (!session.isArmed()) return;
        updateRemaining(minutes);
        log("Parent set remaining time to " + minutes + " minutes");
        refresh();
    }

    private void updateRemaining(int minutes) {
        spoken.stop();
        long now = SystemClock.elapsedRealtime();
        session.setRemaining(minutes, now);
        if (session.lockRemaining(now) > 0) { sessionCutoff.clear(); remoteStop = false; }
        persistSession(true);
        overlay.restore();
    }

    void stop() {
        log("Parent ended the session");
        resetForNextApp();
        refresh();
    }

    private void resetForNextApp() {
        foreground.reset(0);
        languageTime.renew();
        clearSession();
    }

    /** A legitimate turn end or parent reset: the persisted turn goes too. */
    private void clearSession() {
        // The languages' time belongs to the turn. Once today's daily limit is
        // used up it stays used until tomorrow, unless a parent starts a turn.
        if (!dailyLimitUsedUp()) languageTime.renew();
        session.stop();
        sessionCutoff.clear();
        remoteStop = false;
        cutoffWarningShown = false;
        if (preferences != null) preferences.clearSession();
        lastSessionSaveAt = -5_000;
        persistedCutoff = false;
        clearCountdown();
    }

    private void clearCountdown() {
        spoken.stop();
        overlay.hide();
        notifications.cancel(STATUS_NOTIFICATION);
        notifications.cancel(WARNING_NOTIFICATION);
        notifiedDeadline = -1;
        notifiedRemaining = -1;
        showingOtherLimit = false;
    }

    boolean isArmed() { return session.isArmed(); }
    boolean sessionExpired() { return sessionCutoff.pending(); }
    boolean bonusLanguagePlaying() { return freeVerdict != null; }

    String status() {
        if (freeVerdict != null)
            return bonusStatus() + " (" + freeVerdict.reason() + ")";
        if (sessionExpired()) return "Time’s up. Use Parent controls to start a new turn.";
        if (!session.isArmed()) return "Starts automatically in tracked apps";
        if (session.isRunning() && remaining() == 0) return "Buffer time. Time to stop.";
        if (session.isRunning() && !usedUpLanguage.isEmpty())
            return FreeLanguage.languageName(usedUpLanguage) + " time is used up. Counting premium time.";
        if (session.isRunning()) return "Counting tracked app time";
        return "Paused. Open a tracked app to count down.";
    }

    /** "Hebrew · 24:10 left" or "Hebrew · unlimited". */
    private String bonusStatus() {
        long left = languageTime.remaining(freeVerdict.language, preferences.bonusLanguages());
        return FreeLanguage.languageName(freeVerdict.language)
                + (left < 0 ? " · unlimited" : " · " + TimerSession.format(left) + " left");
    }

    /** One line for each bonus language with a limit, for Parent controls. */
    String languageLines() {
        StringBuilder lines = new StringBuilder();
        Map<String, Integer> languages = preferences.bonusLanguages();
        for (String code : languages.keySet()) {
            long left = languageTime.remaining(code, languages);
            if (left < 0) continue;
            if (lines.length() > 0) lines.append('\n');
            lines.append(FreeLanguage.languageName(code))
                    .append(left == 0 ? " time used up" : " " + TimerSession.format(left) + " left");
        }
        return lines.toString();
    }

    private boolean dailyLimitUsedUp() {
        return preferences.dailyEnabled() && dailyUsage.used >= preferences.dailyMinutes() * TimerSession.MINUTE_MS;
    }

    private boolean premiumUsedUp(long now) {
        return dailyLimitUsedUp() || (preferences.watchLimit() && session.isArmed() && session.remaining(now) == 0);
    }

    long remaining() {
        if (!session.isArmed()) return preferences.soft() * TimerSession.MINUTE_MS;
        return session.remaining(SystemClock.elapsedRealtime());
    }

    long timeToLock() {
        long now = SystemClock.elapsedRealtime();
        return sessionExpired() ? sessionCutoff.remaining(now) : session.lockRemaining(now);
    }

    private void refresh() {
        usedUpLanguage = "";
        refreshInternal();
        tellUsedUp();
        persistSession(false);
    }

    /**
     * A bonus language ran out while playing: the video carries on, so say once
     * that it now uses premium time. Said again only after its time has come
     * back. With premium time out as well, the ordinary warnings say so. Waits
     * for another warning to finish, since only one can show or be read at once.
     */
    private void tellUsedUp() {
        if (connected != this) return;
        Map<String, Integer> languages = preferences.bonusLanguages();
        toldUsedUp.removeIf(code -> !languageTime.usedUp(code, languages));
        long now = SystemClock.elapsedRealtime();
        if (usedUpLanguage.isEmpty() || toldUsedUp.contains(usedUpLanguage) || now < hintUntil
                || sessionExpired() || premiumUsedUp(now)) return;
        toldUsedUp.add(usedUpLanguage);
        long left = Math.min(preferences.watchLimit() ? remaining() : Long.MAX_VALUE, preferences.dailyEnabled()
                ? preferences.dailyMinutes() * TimerSession.MINUTE_MS - dailyUsage.used : Long.MAX_VALUE);
        usedUpNote = LanguageMessage.continues(FreeLanguage.languageName(usedUpLanguage),
                left == Long.MAX_VALUE ? -1 : left);
        if (preferences.spoken()) spoken.prepare();
        postReminder(usedUpNote.spoken, ReminderKind.TIME_UP, "");
        usedUpNoteUntil = hintUntil;
        overlay.restore();
        handler.post(updateTimer);
    }

    private boolean showingUsedUp(long now) { return now < usedUpNoteUntil && !usedUpLanguage.isEmpty(); }

    private void refreshInternal() {
        handler.removeCallbacks(updateTimer);
        if (connected != this) return;
        checkHealthTransitions();
        long wallTime = System.currentTimeMillis();
        long now = SystemClock.elapsedRealtime();
        LocalDateTime localNow = LocalDateTime.now();
        adjustClockChange(wallTime, now, localNow);
        if (remoteStop && sessionCutoff.pending()) {
            freeVerdict = null;
            loggedFreeKey = "";
            boolean visible = power.isInteractive() && !keyguard.isKeyguardLocked();
            if (sessionCutoff.observe(now, visible, keyguard.isDeviceSecure(), keyguard.isDeviceLocked())) {
                clearSession();
                schedulePoll(power.isInteractive(), -1);
                return;
            }
            if (!visible) {
                foreground.clearWindows();
                // The lock ended the logged session; an app still in front
                // after the unlock is logged as a new start.
                loggedTrackedApps.clear();
            }
            boolean active = false;
            if (visible) {
                for (String app : foreground.read()) {
                    if (tracked.contains(app)) { active = true; break; }
                }
            }
            updateDaily(active, localNow, wallTime, now);
            showSessionCutoff(now, power.isInteractive(), false);
            return;
        }
        long disabledUntil = preferences.disabledUntil();
        boolean disabled = TimerPreferences.isDisabled(disabledUntil, wallTime);
        if (disabled != loggedDisabled) {
            loggedDisabled = disabled;
            log(disabled ? "Timer disabled by parent" : "Timer enabled");
            // Disabling ends the turn; the next enable starts fresh.
            if (disabled && !dailyLimitUsedUp()) languageTime.renew();
        }
        if (disabled) {
            freeVerdict = null;
            loggedFreeKey = "";
            previousActive = false;
            updateDaily(false, localNow, wallTime, now);
            languageTime.suspend(now);
            if (session.isArmed() || showingOtherLimit) clearSession();
            cutoffRetryAt = 0;
            if (disabledUntil != TimerPreferences.UNTIL_ENABLED) {
                handler.postDelayed(updateTimer, Math.min(disabledUntil - wallTime, SCREEN_OFF_POLL_MS));
            }
            return;
        }
        boolean interactive = power.isInteractive();
        boolean visible = interactive && !keyguard.isKeyguardLocked();
        if (!ForegroundApp.hasAccess(this)) {
            freeVerdict = null;
            loggedFreeKey = "";
            previousActive = false;
            if (!loggedUsageAccessLost) {
                loggedUsageAccessLost = true;
                log("Usage access unavailable; tracking suspended");
            }
            updateDaily(false, localNow, wallTime, now);
            // Revoking Usage Access suspends the turn; it must not clear it, or
            // toggling the permission would hand out a fresh turn.
            if (session.isArmed()) session.suspend(now);
            languageTime.suspend(now);
            if (sessionExpired() || session.isArmed() || showingOtherLimit) clearCountdown();
            cutoffRetryAt = 0;
            schedulePoll(interactive, -1);
            return;
        }

        if (loggedUsageAccessLost) {
            loggedUsageAccessLost = false;
            log("Usage access available again");
        }
        boolean watchLimit = preferences.watchLimit();
        if (!watchLimit) {
            if (session.isArmed()) clearSession();
        }
        if (sessionExpired() && sessionCutoff.observe(now, visible, keyguard.isDeviceSecure(), keyguard.isDeviceLocked())) {
            clearSession();
        }
        if (!visible) foreground.clearWindows();
        Set<String> apps = visible ? foreground.read() : Collections.emptySet();
        Set<String> trackedNow = new HashSet<>();
        if (visible) for (String app : apps) if (tracked.contains(app)) trackedNow.add(app);
        // Bonus language: a tracked app with a current verdict uses that
        // language's own time instead of the session and daily limits. Once
        // that is used up it counts as usual, like any other tracked app.
        // Bedtime applies either way.
        freeVerdict = null;
        Map<String, Integer> languages = preferences.bonusLanguages();
        Map<String, FreeLanguage.Verdict> verdicts = new HashMap<>();
        Set<String> bonusApps = new HashSet<>();
        if (!languages.isEmpty() && !trackedNow.isEmpty()) {
            pollMediaSessions(now);
            FreeLanguageAccessibilityService reader = FreeLanguageAccessibilityService.connected();
            if (reader != null) reader.scanNow();
            List<FreeLanguage.Signal> signals = FreeLanguageSignals.snapshot();
            for (String app : trackedNow) {
                FreeLanguage.Verdict verdict = FreeLanguage.verdict(app, signals, now, true,
                        languages.keySet(), preferences.freeLanguageApps());
                if (verdict == null) continue;
                if (languageTime.usedUp(verdict.language, languages)) {
                    usedUpLanguage = verdict.language;
                    continue;
                }
                verdicts.put(verdict.language, verdict);
                bonusApps.add(app);
            }
            freeVerdict = verdicts.get(languageTime.charged(verdicts.keySet(), languages));
        }
        boolean freeActive = freeVerdict != null;
        String freeKey = freeActive ? freeVerdict.app + ":" + freeVerdict.reason() : "";
        if (!freeKey.equals(loggedFreeKey)) {
            if (freeActive) log("Bonus-language playback: " + tracked.label(freeVerdict.app)
                    + " (" + freeVerdict.reason() + ")");
            else if (!loggedFreeKey.isEmpty()) log("Bonus-language playback stopped");
            loggedFreeKey = freeKey;
        }
        // From here on only what counts: the log would otherwise show the same
        // minutes both as counted and as bonus-language time.
        trackedNow.removeAll(bonusApps);
        boolean active = !trackedNow.isEmpty();
        // On the first refresh the usage-event lookback reports whatever is
        // already open, so say that rather than calling it just started.
        for (String app : trackedNow)
            if (!loggedTrackedApps.contains(app))
                log((trackedAppsSeeded ? "Tracked app started: " : "Tracked app already open: ")
                        + tracked.label(app));
        if (trackedAppsSeeded) {
            for (String app : loggedTrackedApps)
                if (!trackedNow.contains(app)) log("Tracked app stopped: " + tracked.label(app));
        }
        trackedAppsSeeded = true;
        loggedTrackedApps.clear();
        loggedTrackedApps.addAll(trackedNow);
        LimitNotice daily = updateDaily(active, localNow, wallTime, now);
        LimitNotice bedtime = active || freeActive ? bedtimeNotice(localNow, wallTime) : null;
        LimitNotice language = updateLanguageTime(active ? LanguageTime.PREMIUM : freeActive ? freeVerdict.language : "",
                languages, watchLimit, localNow, now);
        // Back on premium after switching away because its time ran out: the
        // short notice to switch again replaces what was left of the buffer.
        boolean premiumOver = active && language != null;
        if (premiumOver) daily = null;
        if (!active && !freeActive) {
            if (visible && !apps.isEmpty()) cutoffRetryAt = 0;
            else if (!visible && cutoffRetryAt > 0) cutoffRetryAt = -1;
        }
        if (!sessionExpired()) {
            if (!freeActive && session.breakFinished(now)) {
                log("Break finished; session reset");
                clearSession();
            }
            if (watchLimit && !session.isArmed() && active) beginSession(false);
            // A bonus language pauses the turn without completing a break:
            // watching in one neither uses the turn nor refreshes it.
            if (premiumOver || (freeActive && !active)) session.suspend(now);
            else session.update(active, now);
        }
        if (session.isArmed() && session.isRunning() != loggedRunning) {
            loggedRunning = session.isRunning();
            log(loggedRunning ? "Session counting" : "Session paused: "
                    + TimerSession.format(session.remaining(now)) + " remaining");
        }
        boolean inBuffer = session.isArmed() && session.remaining(now) == 0 && session.lockRemaining(now) > 0;
        if (inBuffer && !loggedBuffer) {
            loggedBuffer = true;
            log("Session buffer started — lock in " + TimerSession.format(session.lockRemaining(now)));
        } else if (!inBuffer && session.remaining(now) > 0) loggedBuffer = false;
        long remaining = session.remaining(now);
        long lockRemaining = session.lockRemaining(now);
        LimitNotice watch = active && sessionExpired()
                ? new LimitNotice(LimitNotice.Kind.SESSION, 0, 0, sessionCutoff.remaining(now), 0)
                : session.isRunning() ? new LimitNotice(LimitNotice.Kind.SESSION, 0, remaining, lockRemaining,
                        session.buffer()) : null;
        if (watch == null && daily == null && bedtime != null && !bedtime.grace
                && bedtime.remaining > 10 * TimerSession.MINUTE_MS) bedtime = null;
        LimitNotice selected = LimitNotice.earlier(LimitNotice.earlier(
                LimitNotice.earlier(watch, language), bedtime), daily);
        // Premium time is out too, so the turn is over, as at the end of its
        // buffer: unlocking the phone starts the next one.
        boolean languageOver = premiumOver && language.remaining == 0;
        if (languageOver && selected.kind == LimitNotice.Kind.LANGUAGE
                && watchLimit && session.isArmed() && session.remaining(now) == 0) {
            if (!sessionExpired()) {
                session.expire(now);
                cutoffWarningShown = false;
                sessionCutoff.start(now);
                log("Session cutoff reached");
            }
            selected = null;
        }
        boolean reentered = (active || freeActive) && !previousActive;
        previousActive = active || freeActive;
        if (selected != null && selected.kind != LimitNotice.Kind.SESSION) {
            session.takeReminder(now);
            if (selected.kind == LimitNotice.Kind.LANGUAGE) showLanguageLimit(now, interactive, selected, active);
            else showOtherLimit(now, interactive, selected, reentered);
            return;
        }
        if (showingOtherLimit) {
            overlay.hide();
            notifications.cancel(STATUS_NOTIFICATION);
            notifications.cancel(WARNING_NOTIFICATION);
            notifiedDeadline = notifiedRemaining = -1;
            showingOtherLimit = false;
        }
        if (freeActive && !active) {
            // Nothing is running out right now. Say so on the overlay, keep any
            // paused turn's remaining time in the notification, and keep
            // polling so a language/title change counts again promptly.
            if (preferences.overlay()) overlay.show(bonusStatus(), "", false, false, false);
            else overlay.hide();
            notifications.cancel(WARNING_NOTIFICATION);
            if (session.isArmed())
                showCountdown(now, session.remaining(now), false, Countdown.WATCH_LIMIT);
            schedulePoll(interactive, -1);
            return;
        }
        if (!session.isArmed()) {
            // No limit is on, so there is no countdown to carry the note.
            if (preferences.overlay() && showingUsedUp(now))
                overlay.show(usedUpNote.title, usedUpNote.hint, false, false, false);
            else overlay.hide();
            schedulePoll(interactive, -1);
            return;
        }

        if (session.isRunning() && lockRemaining == 0) {
            session.update(false, now);
            cutoffWarningShown = false;
            sessionCutoff.start(now);
            log("Session cutoff reached");
        }
        if (sessionExpired()) {
            showSessionCutoff(now, interactive, active);
            return;
        }

        TimerSession.Reminder reminder = session.takeReminder(now);
        if (reminder != null) postReminder(reminder.message, reminder.kind, switchHint());
        if (!session.isRunning()) notifications.cancel(WARNING_NOTIFICATION);
        boolean overdue = remaining == 0;
        if (session.isRunning() && preferences.overlay()) {
            overlay.show(overdue ? "Buffer time · " + TimerSession.format(lockRemaining) + " to lock"
                    : (usedUpLanguage.isEmpty() ? "" : "Premium · ") + TimerSession.format(remaining) + " left",
                    overlayHint(now, overdue, switchHint()),
                    overdue, reminder != null,
                    lockRemaining <= TimerSession.WARNING_MS);
        } else overlay.hide();
        showCountdown(now, overdue ? lockRemaining : remaining, overdue, Countdown.WATCH_LIMIT);
        schedulePoll(interactive, session.nextUpdateIn(now));
    }

    /**
     * Records a permission being turned off while the service runs, once at
     * the change, for Parent controls → Timer health. Current state is also
     * shown live there and on the main screen, so a loss while the service
     * was off is still visible; this only adds the "it changed" signal.
     */
    private void checkHealthTransitions() {
        boolean usageAccess = ForegroundApp.hasAccess(this);
        boolean notificationsEnabled = notifications.areNotificationsEnabled();
        boolean usageLost = lastUsageAccess != null && TimerHealth.lost(lastUsageAccess, usageAccess);
        boolean notificationsLost = lastNotificationsEnabled != null
                && TimerHealth.lost(lastNotificationsEnabled, notificationsEnabled);
        lastUsageAccess = usageAccess;
        lastNotificationsEnabled = notificationsEnabled;
        if (usageLost && notificationsLost)
            preferences.recordHealthEvent("Usage access and timer notifications were turned off.");
        else if (usageLost)
            preferences.recordHealthEvent("Usage access was turned off.");
        else if (notificationsLost)
            preferences.recordHealthEvent("Timer notifications were turned off.");
    }

    private void showSessionCutoff(long now, boolean interactive, boolean active) {
        boolean visible = interactive && !keyguard.isKeyguardLocked();
        boolean force = remoteStop && visible;
        boolean effective = active || force;
        long remaining = effective ? sessionCutoff.remaining(now) : 0;
        boolean reminder = effective && remaining > 0 && !cutoffWarningShown;
        // A parent's stop locks the phone whatever is playing.
        String hint = remoteStop ? "" : switchHint();
        if (reminder) {
            cutoffWarningShown = true;
            postReminder(remoteStop ? "Stopped by a parent. The phone will lock now."
                    : "Time’s up. Use Parent controls to start a new turn. The phone will lock if you keep watching or playing.",
                    ReminderKind.TIME_UP, hint);
        }
        if (effective && preferences.overlay()) {
            overlay.show((remoteStop ? "Stopped by a parent · " : "Time’s up · ")
                    + TimerSession.format(remaining) + " to lock", remaining > 0 ? hint : "", true,
                    reminder, remaining <= TimerSession.WARNING_MS);
        } else overlay.hide();
        showCountdown(now, remaining, true, Countdown.SESSION_CUTOFF);
        if (effective && remaining == 0) {
            log(remoteStop ? "Locking the phone (stopped by a parent)" : "Locking the phone (session cutoff)");
            sessionCutoff.lockRequested(now, lockPhone());
            cutoffWarningShown = false;
        }
        schedulePoll(interactive, remaining > 0 ? remaining : -1);
    }

    /**
     * The display receiver already wakes the service on ACTION_TIME_CHANGED and
     * ACTION_TIMEZONE_CHANGED; comparing wall time with the monotonic clock here
     * also catches a change the broadcast missed. A jump shifts the stored daily
     * day, grace deadlines and any parent disable by the same amount, so moving
     * the clock neither resets the daily total nor stretches a deadline. A pure
     * timezone change does not move wall time and is left to DailyUsage, which
     * only resets on a later local date. Grace deadlines are also clamped on
     * load (TimerPreferences/DailyUsage) for changes made while the service was
     * down. The session itself runs on the monotonic clock and needs no shift.
     */
    private void adjustClockChange(long wall, long now, LocalDateTime local) {
        if (lastSampleWall != 0) {
            long expectedWall = lastSampleWall + (now - lastSampleElapsed);
            long delta = wall - expectedWall;
            if (Math.abs(delta) > 2_000) {
                long dayDelta = local.toLocalDate().toEpochDay() - LocalDateTime
                        .ofInstant(Instant.ofEpochMilli(expectedWall), ZoneId.systemDefault())
                        .toLocalDate().toEpochDay();
                log("System clock changed by " + Math.round(delta / 1000.0) + " seconds; deadlines adjusted");
                dailyUsage.adjustClockChange(delta, dayDelta);
                languageTime.adjustClockChange(dayDelta);
                preferences.adjustClockChange(delta);
                foreground.resetAfterClockChange();
            }
        }
        lastSampleWall = wall;
        lastSampleElapsed = now;
    }

    private LimitNotice updateDaily(boolean active, LocalDateTime local, long wall, long now) {
        boolean enabled = preferences.dailyEnabled();
        LimitNotice notice = dailyUsage.update(active && enabled, local, wall, now, enabled ? preferences.dailyMinutes() : 0, preferences.dailyBuffer());
        if (dailyUsage.shouldSave()) {
            preferences.saveDailyUsage(dailyUsage);
            dailyUsage.saved(now);
        }
        return notice;
    }

    private LimitNotice updateLanguageTime(String playing, Map<String, Integer> languages, boolean watchLimit,
            LocalDateTime local, long now) {
        LimitNotice notice = languageTime.update(playing, languages, premiumUsedUp(now),
                watchLimit && !dailyLimitUsedUp(), local.toLocalDate().toEpochDay(), now);
        if (languageTime.renewed()) log("Bonus languages have their full time again");
        if (languageTime.shouldSave()) preferences.saveLanguageTime(languageTime, now);
        // A turn already waiting for its lock has its own notice.
        return sessionExpired() && playing.equals(LanguageTime.PREMIUM) ? null : notice;
    }

    private void showLanguageLimit(long now, boolean interactive, LimitNotice limit, boolean premium) {
        Countdown kind = limit.grace ? Countdown.LANGUAGE_LOCK : Countdown.LANGUAGE_REMAINING;
        if (!showingOtherLimit || notifiedCountdown != kind) notifications.cancel(WARNING_NOTIFICATION);
        showingOtherLimit = true;
        Set<String> others = freeLanguagesNow();
        if (!premium) others.remove(freeVerdict.language);
        LanguageMessage message = LanguageMessage.of(limit,
                premium ? premiumName() : FreeLanguage.languageName(freeVerdict.language),
                premium && !usedUpLanguage.isEmpty() ? FreeLanguage.languageName(usedUpLanguage) : "",
                others, !premiumUsedUp(now));
        LimitNotice previous = limitWarnings.get(limit.kind);
        boolean newWarning = limit.warningLevel() > 0 && (previous == null || previous.window != limit.window
                || previous.warningLevel() < limit.warningLevel());
        if (newWarning) {
            limitWarnings.put(limit.kind, limit);
            if (preferences.spoken()) spoken.prepare();
            postReminder(message.spoken, limit.grace && limit.remaining > TimerSession.MINUTE_MS ? ReminderKind.TIME_UP
                    : ReminderKind.forLimit(limit.grace, limit.remaining, limit.warningStage()), "");
        }
        if (preferences.overlay()) {
            overlay.show(message.title + " · " + (limit.remaining == 0 ? "locking"
                            : TimerSession.format(limit.remaining) + (limit.grace ? " to lock" : " left")),
                    overlayHint(now, limit.grace, message.hint), limit.grace, newWarning,
                    limit.grace && limit.remaining <= TimerSession.WARNING_MS);
        } else overlay.hide();
        showCountdown(now, limit.remaining, limit.grace, kind);
        if (limit.grace && limit.remaining == 0 && now >= languageLockRetryAt) {
            languageLockRetryAt = now + TimerSession.WARNING_MS;
            log("Locking the phone (no time left for " + premiumName() + ")");
            lockPhone();
        }
        schedulePoll(interactive, limit.remaining > 0 ? limit.remaining : -1);
    }

    private boolean lockPhone() {
        languageTime.locked();
        return performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN);
    }

    /** What premium is right now: videos, or the game or app on screen. */
    private String premiumName() {
        String name = LanguageMessage.PREMIUM;
        for (String app : loggedTrackedApps) {
            if (preferences.freeLanguageApps().contains(app)) return LanguageMessage.PREMIUM;
            name = tracked.label(app);
        }
        return name;
    }

    private LimitNotice bedtimeNotice(LocalDateTime local, long wall) {
        BedtimeSchedule schedule = preferences.bedtime();
        int window = schedule.window(local);
        if (window == 0) {
            LocalDateTime start = schedule.upcomingStart(local);
            return start == null ? null : new LimitNotice(LimitNotice.Kind.BEDTIME, schedule.window(start),
                    Math.max(1, ChronoUnit.MILLIS.between(local, start)), 0,
                    schedule.bufferMinutes * TimerSession.MINUTE_MS);
        }

        long bufferMs = schedule.bufferMinutes * TimerSession.MINUTE_MS;
        long deadline = preferences.bedtimeDeadline(window, wall);
        if (deadline == 0) {
            deadline = wall + bufferMs;
            preferences.startBedtimeGrace(window, deadline);
        }
        return new LimitNotice(LimitNotice.Kind.BEDTIME, window, 0, Math.min(bufferMs, deadline - wall), bufferMs);
    }

    private void showOtherLimit(long now, boolean interactive, LimitNotice limit, boolean reentered) {
        boolean bedtime = limit.kind == LimitNotice.Kind.BEDTIME;
        Countdown kind = bedtime ? limit.grace ? Countdown.BEDTIME_LOCK : Countdown.BEDTIME_START
                : limit.grace ? Countdown.DAILY_LOCK : Countdown.DAILY_REMAINING;
        if (!showingOtherLimit || notifiedCountdown != kind) notifications.cancel(WARNING_NOTIFICATION);
        showingOtherLimit = true;
        if (limit.grace && loggedLimitBuffers.add(limit.kind + ":" + limit.window))
            log((bedtime ? "Bedtime" : "Daily limit") + (limit.buffer > 0
                    ? " buffer started — lock in " + TimerSession.format(limit.remaining)
                    : " reached with no buffer — lock now"));
        LimitNotice previous = limitWarnings.get(limit.kind);
        // A bedtime/daily deadline that passed in an untracked app must not
        // lock instantly on return: grant the usual ten-second warning once
        // per limit window, as after screen-off.
        boolean reentryGrace = limit.grace && limit.remaining == 0 && reentered
                && (reentryGraceKind != limit.kind || reentryGraceWindow != limit.window);
        if (reentryGrace) {
            reentryGraceKind = limit.kind;
            reentryGraceWindow = limit.window;
            cutoffRetryAt = now + TimerSession.WARNING_MS;
        }
        boolean newWarning = reentryGrace || (limit.warningLevel() > 0 && (previous == null || previous.window != limit.window
                || previous.warningLevel() < limit.warningLevel()));
        // Bonus languages keep going past the daily limit, but not past bedtime.
        boolean locksNow = limit.grace && limit.remaining == 0 && !reentryGrace;
        String hint = bedtime ? "" : switchHint();
        if (newWarning) {
            limitWarnings.put(limit.kind, limit);
            long minutes = (limit.remaining + TimerSession.MINUTE_MS - 1) / TimerSession.MINUTE_MS;
            String duration = minutes + (minutes == 1 ? " minute" : " minutes");
            String reason = bedtime ? "It's bedtime." : "The daily limit has been reached.";
            boolean hasBuffer = limit.buffer > 0;
            String reminder = reentryGrace ? reason + " The phone will lock in ten seconds if you keep playing or watching."
                    : !limit.grace ? (bedtime ? "Bedtime starts in " : "Daily limit will be reached in ") + duration
                    + (hasBuffer ? ", then a " + limit.buffer / TimerSession.MINUTE_MS + " minute buffer."
                        : ". No buffer — the phone will lock at zero.")
                    : reason + (limit.remaining == 0 ? (hasBuffer ? " Buffer time is over." : " No buffer.")
                            + " The phone will lock now."
                    : limit.remaining <= TimerSession.WARNING_MS ? " Buffer time. The phone will lock in ten seconds."
                    : " Buffer time. The phone will lock in " + duration + " if you keep playing or watching.");
            if (preferences.spoken()) spoken.prepare();
            postReminder(reminder, ReminderKind.forLimit(limit.grace, limit.remaining, limit.warningStage()),
                    bedtime || !locksNow ? hint : FreeLanguage.afterLockHint(freeLanguagesNow()));
        }

        if (limit.grace && limit.remaining == 0 && cutoffRetryAt < 0) cutoffRetryAt = now + TimerSession.WARNING_MS;
        long displayed = limit.grace && limit.remaining == 0 ? Math.max(0, cutoffRetryAt - now) : limit.remaining;
        String name = bedtime ? "Bedtime" : "Daily limit";
        if (preferences.overlay()) {
            String title = limit.grace ? name + (limit.buffer > 0 ? " buffer" : "")
                    + (displayed > 0 ? " · " + TimerSession.format(displayed) + " to lock" : " · locking")
                    : bedtime ? "Bedtime in " + TimerSession.format(displayed) : "Daily limit · " + TimerSession.format(displayed) + " left";
            overlay.show(title, displayed > 0 ? overlayHint(now, limit.grace, hint) : "", limit.grace, newWarning, limit.grace && displayed <= TimerSession.WARNING_MS);
        } else overlay.hide();
        showCountdown(now, displayed, limit.grace, kind);
        if (limit.grace && displayed == 0) {
            cutoffRetryAt = now + TimerSession.WARNING_MS;
            log("Locking the phone (" + (bedtime ? "bedtime" : "daily limit") + ")");
            lockPhone();
        }
        schedulePoll(interactive, displayed > 0 ? displayed : -1);
    }

    /** The bonus languages with time left that a video would be recognised in right now. */
    private Set<String> freeLanguagesNow() {
        Set<String> left = languageTime.withTimeLeft(preferences.bonusLanguages());
        if (preferences.freeLanguageApps().isEmpty()) left.clear();
        return FreeLanguage.detectable(left,
                FreeLanguageAccessibilityService.connected() != null, MediaNotificationListener.hasAccess(this));
    }

    private String switchHint() { return FreeLanguage.switchHint(freeLanguagesNow()); }

    /** The countdown carries the hint while a warning shows and all through the buffer. */
    private String overlayHint(long now, boolean buffer, String hint) {
        if (!buffer && showingUsedUp(now)) return usedUpNote.hint;
        return buffer || now < hintUntil ? hint : "";
    }

    private void postReminder(String warning, ReminderKind kind, String hint) {
        log("Warning shown: " + warning);
        hintUntil = SystemClock.elapsedRealtime() + TimerSession.WARNING_MS;
        String reminder = hint.isEmpty() ? warning : warning + " " + hint;
        // As on Windows, a spoken reminder replaces the chime; if speech is
        // unavailable the alert-sound setting decides whether it chimes.
        boolean said = preferences.spoken() && spoken.speak(reminder);
        boolean chime = !said && preferences.alertSounds().shouldPlay(kind);
        if (!notifications.areNotificationsEnabled()) return;
        try {
            notifications.notify(WARNING_NOTIFICATION, notification(chime ? WARNING_CHANNEL : SILENT_WARNING_CHANNEL)
                    .setContentTitle("Screen Session Timer")
                    .setContentText(reminder)
                    .setStyle(new Notification.BigTextStyle().bigText(reminder))
                    .setTimeoutAfter(TimerSession.WARNING_MS)
                    .setVisibility(Notification.VISIBILITY_PUBLIC)
                    .build());
        } catch (SecurityException revoked) { }
    }

    private void schedulePoll(boolean interactive, long delay) {
        // A slow fallback covers boot and wake transitions before broadcasts reach the service.
        long poll = interactive ? FOREGROUND_POLL_MS : SCREEN_OFF_POLL_MS;
        handler.postDelayed(updateTimer, delay < 0 ? poll : Math.max(1, Math.min(delay, poll)));
    }

    private void showCountdown(long now, long remaining, boolean overdue, Countdown kind) {
        if (!notifications.areNotificationsEnabled()) {
            notifiedCountdown = null;
            return;
        }
        boolean counting = kind == Countdown.WATCH_LIMIT ? session.isRunning()
                : kind != Countdown.SESSION_CUTOFF || remaining > 0;
        long deadline = counting ? now + remaining : -1;
        long pausedRemaining = counting ? -1 : remaining;
        boolean canRestore = preferences.overlay() && overlay.isSnoozed(now);
        if (deadline == notifiedDeadline && pausedRemaining == notifiedRemaining && kind == notifiedCountdown
                && canRestore == notifiedCanRestore) return;
        notifiedDeadline = deadline;
        notifiedRemaining = pausedRemaining;
        notifiedCountdown = kind;
        notifiedCanRestore = canRestore;

        Notification.Builder notification = notification(STATUS_CHANNEL).setOngoing(true).setOnlyAlertOnce(true);
        if (canRestore) {
            Intent restore = new Intent(this, RestoreOverlayReceiver.class);
            PendingIntent action = PendingIntent.getBroadcast(this, 0, restore, PendingIntent.FLAG_IMMUTABLE);
            notification.addAction(new Notification.Action.Builder(
                    Icon.createWithResource(this, R.drawable.ic_timer), "Show overlay now", action).build());
        }
        if (counting) {
            String title;
            switch (kind) {
                case SESSION_CUTOFF: title = "Session ended · time until lock"; break;
                case BEDTIME_START: title = "Time until bedtime"; break;
                case BEDTIME_LOCK: title = preferences.bedtime().bufferMinutes > 0 ? "Bedtime buffer · time until lock" : "Bedtime · locking"; break;
                case DAILY_REMAINING: title = "Daily screen time remaining"; break;
                case DAILY_LOCK: title = preferences.dailyBuffer() > 0 ? "Daily limit buffer · time until lock" : "Daily limit · locking"; break;
                case LANGUAGE_REMAINING: title = "Bonus language time remaining"; break;
                case LANGUAGE_LOCK: title = "No time left for this video · time until lock"; break;
                default: title = overdue ? "Buffer time · time until lock" : "Screen time remaining";
            }
            String description = kind == Countdown.SESSION_CUTOFF ? "Use Parent controls to start a new turn."
                    : kind == Countdown.BEDTIME_START ? (preferences.bedtime().bufferMinutes > 0
                        ? "A " + preferences.bedtime().bufferMinutes + " minute buffer starts at bedtime."
                        : "No buffer — the phone locks at bedtime.")
                    : kind == Countdown.DAILY_REMAINING ? (preferences.dailyBuffer() > 0
                        ? "Shared game and video time left today, then a " + preferences.dailyBuffer() + " minute buffer."
                        : "Shared game and video time left today. No buffer — the phone locks at zero.")
                    : kind == Countdown.LANGUAGE_REMAINING ? "This language has its own time, apart from other videos and games."
                    : kind == Countdown.LANGUAGE_LOCK ? "Switch to something that still has time. Your phone locks at zero."
                    : overdue ? "Buffer time. Your phone locks at zero." : session.buffer() > 0
                        ? "Time until it’s time to stop, then buffer time." : "No buffer — your phone locks at zero.";
            notification.setContentTitle(title).setContentText(description)
                    .setWhen(System.currentTimeMillis() + remaining).setShowWhen(true)
                    .setUsesChronometer(true).setChronometerCountDown(true);
        } else if (kind == Countdown.SESSION_CUTOFF) {
            notification.setContentTitle("Session ended").setContentText("Use Parent controls to start a new turn.");
        } else {
            notification.setContentTitle("Screen time paused")
                    .setContentText(TimerSession.format(remaining) + (overdue ? " until lock" : " remaining"));
        }
        try {
            notifications.notify(STATUS_NOTIFICATION, notification.build());
        } catch (SecurityException revoked) { notifiedCountdown = null; }
    }

    private Notification.Builder notification(String channel) {
        Intent open = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP);
        PendingIntent content = PendingIntent.getActivity(this, 0, open, PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, channel).setSmallIcon(R.drawable.ic_timer).setContentIntent(content);
    }
}
