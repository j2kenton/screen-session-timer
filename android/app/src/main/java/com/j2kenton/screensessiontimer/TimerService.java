package com.j2kenton.screensessiontimer;

import android.accessibilityservice.AccessibilityService;
import android.app.KeyguardManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.view.accessibility.AccessibilityEvent;

import java.time.LocalDateTime;
import java.time.temporal.ChronoUnit;

public final class TimerService extends AccessibilityService {
    private static final String STATUS_CHANNEL = "timer_status";
    private static final String WARNING_CHANNEL = "timer_warnings";
    private static final String SPOKEN_WARNING_CHANNEL = "spoken_timer_warnings";
    private static final int STATUS_NOTIFICATION = 1;
    private static final int WARNING_NOTIFICATION = 2;
    private static final long FOREGROUND_POLL_MS = 1_000;
    private static final long SCREEN_OFF_POLL_MS = 12_000;
    private static TimerService connected;

    private enum Countdown { WATCH_LIMIT, BEDTIME_START, BEDTIME_LOCK }

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable updateTimer = this::refresh;
    private final TimerSession session = new TimerSession();
    private final BroadcastReceiver display = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            refresh();
        }
    };

    private TrackedApps tracked;
    private TimerPreferences preferences;
    private CountdownOverlay overlay;
    private SpokenReminders spoken;
    private NotificationManager notifications;
    private PowerManager power;
    private KeyguardManager keyguard;
    private ForegroundApp foreground;
    private String result;
    private boolean waitForExit;
    private boolean bedtimeRunning;
    private boolean showingUpcomingBedtime;
    private LocalDateTime bedtimeNoticeStart;
    private int bedtimeNoticeLevel;
    private long bedtimeRetryAt;
    private long notifiedDeadline = -1;
    private long notifiedRemaining = -1;
    private Countdown notifiedCountdown;

    static TimerService connected() {
        return connected;
    }

    @Override protected void onServiceConnected() {
        if (connected == this) return;
        tracked = new TrackedApps(this);
        preferences = new TimerPreferences(this);
        overlay = new CountdownOverlay(this);
        spoken = new SpokenReminders(this);
        foreground = new ForegroundApp(this);
        notifications = getSystemService(NotificationManager.class);
        power = getSystemService(PowerManager.class);
        keyguard = getSystemService(KeyguardManager.class);
        notifications.createNotificationChannel(new NotificationChannel(STATUS_CHANNEL,
                "Countdown", NotificationManager.IMPORTANCE_LOW));
        notifications.createNotificationChannel(new NotificationChannel(WARNING_CHANNEL,
                "Time warnings", NotificationManager.IMPORTANCE_HIGH));
        NotificationChannel spokenChannel = new NotificationChannel(SPOKEN_WARNING_CHANNEL,
                "Spoken time warnings", NotificationManager.IMPORTANCE_HIGH);
        spokenChannel.setSound(null, null);
        notifications.createNotificationChannel(spokenChannel);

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
        connected = this;
        refresh();
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) { }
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
        connected = null;
        handler.removeCallbacks(updateTimer);
        clearSession();
        spoken.release();
        unregisterReceiver(display);
    }

    void arm(boolean test) {
        if (!setupComplete() || !preferences.watchLimit()
                || TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis())) return;
        resetForNextApp();
        beginSession(test);
        refresh();
    }

    private void beginSession(boolean test) {
        if (preferences.spoken()) spoken.prepare();
        session.arm(test ? 1 : preferences.soft(), test ? 1 : preferences.hard());
    }

    void settingsChanged() {
        if (!preferences.spoken()) spoken.stop();
        else if (session.isArmed()) spoken.prepare();
        refresh();
    }

    void setRemaining(int minutes) {
        if (!session.isArmed()) return;
        spoken.stop();
        session.setRemaining(minutes, SystemClock.elapsedRealtime());
        refresh();
    }

    void stop() {
        resetForNextApp();
        refresh();
    }

    private void resetForNextApp() {
        result = null;
        waitForExit = false;
        foreground.reset(0);
        clearSession();
    }

    private void clearSession() {
        session.stop();
        spoken.stop();
        overlay.hide();
        notifications.cancel(STATUS_NOTIFICATION);
        notifications.cancel(WARNING_NOTIFICATION);
        notifiedDeadline = -1;
        notifiedRemaining = -1;
        showingUpcomingBedtime = false;
    }

    boolean isArmed() { return session.isArmed(); }

    String status() {
        if (result != null) return result;
        if (!session.isArmed()) return "Starts automatically in tracked apps";
        if (session.isRunning() && remaining() == 0) return "Time’s up. Time to stop.";
        if (session.isRunning()) return "Counting tracked app time";
        return "Paused. Open a tracked app to count down.";
    }

    long remaining() {
        if (result == null && !session.isArmed()) return preferences.soft() * TimerSession.MINUTE_MS;
        return result == null ? session.remaining(SystemClock.elapsedRealtime()) : 0;
    }

    long timeToLock() { return session.lockRemaining(SystemClock.elapsedRealtime()); }

    private boolean setupComplete() {
        return ForegroundApp.hasAccess(this) && notifications.areNotificationsEnabled();
    }

    private void refresh() {
        handler.removeCallbacks(updateTimer);
        if (connected != this) return;
        long wallTime = System.currentTimeMillis();
        long disabledUntil = preferences.disabledUntil();
        if (TimerPreferences.isDisabled(disabledUntil, wallTime)) {
            if (session.isArmed() || bedtimeRunning || showingUpcomingBedtime) clearSession();
            bedtimeRunning = false;
            bedtimeRetryAt = 0;
            waitForExit = false;
            result = null;
            if (disabledUntil != TimerPreferences.UNTIL_ENABLED) {
                handler.postDelayed(updateTimer, Math.min(disabledUntil - wallTime, SCREEN_OFF_POLL_MS));
            }
            return;
        }
        boolean interactive = power.isInteractive();
        boolean visible = interactive && !keyguard.isKeyguardLocked();
        if (!setupComplete()) {
            if (session.isArmed() || bedtimeRunning || showingUpcomingBedtime) clearSession();
            bedtimeRunning = false;
            bedtimeRetryAt = 0;
            foreground.reset(0);
            schedulePoll(interactive, -1);
            return;
        }

        long now = SystemClock.elapsedRealtime();
        boolean watchLimit = preferences.watchLimit();
        if (!watchLimit) {
            if (session.isArmed()) clearSession();
            waitForExit = false;
            result = null;
        }
        String app = visible ? foreground.read() : null;
        boolean active = tracked.contains(app);
        BedtimeSchedule bedtime = preferences.bedtime();
        LocalDateTime localNow = LocalDateTime.now();
        if (checkBedtime(now, wallTime, interactive, visible, app, active, bedtime.window(localNow))) return;
        if (waitForExit && app != null && !active) {
            result = null;
            waitForExit = false;
        }

        if (session.breakFinished(now)) clearSession();
        if (watchLimit && !session.isArmed() && active && !waitForExit) beginSession(false);
        session.update(active, now);
        long lockRemaining = session.lockRemaining(now);
        long latestBedtime = session.isArmed() ? lockRemaining : 10 * TimerSession.MINUTE_MS;
        if (showUpcomingBedtime(now, interactive, localNow, active ? bedtime.upcomingStart(localNow) : null, latestBedtime)) {
            session.takeReminder(now);
            return;
        }
        if (!session.isArmed()) {
            schedulePoll(interactive, -1);
            return;
        }

        long remaining = session.remaining(now);
        if (session.isRunning() && lockRemaining == 0) {
            clearSession();
            waitForExit = true;
            result = performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN)
                    ? "Session ended. Screen lock requested."
                    : "Session ended. Android did not accept the lock request.";
            schedulePoll(interactive, -1);
            return;
        }

        String reminder = session.takeReminder(now);
        if (reminder != null) postReminder(reminder);
        if (!session.isRunning()) notifications.cancel(WARNING_NOTIFICATION);
        boolean overdue = remaining == 0;
        if (session.isRunning() && preferences.overlay()) {
            overlay.show(overdue ? "Time’s up · " + TimerSession.format(lockRemaining) + " to lock"
                    : TimerSession.format(remaining) + " left", overdue);
        } else overlay.hide();
        showCountdown(now, overdue ? lockRemaining : remaining, overdue, Countdown.WATCH_LIMIT);
        schedulePoll(interactive, session.nextUpdateIn(now));
    }

    private boolean showUpcomingBedtime(long now, boolean interactive, LocalDateTime localNow,
                                        LocalDateTime start, long latest) {
        long remaining = start == null ? 0 : Math.max(1, ChronoUnit.MILLIS.between(localNow, start));
        if (start == null || remaining > latest) {
            if (showingUpcomingBedtime) {
                overlay.hide();
                notifications.cancel(STATUS_NOTIFICATION);
                notifications.cancel(WARNING_NOTIFICATION);
                notifiedDeadline = notifiedRemaining = -1;
                showingUpcomingBedtime = false;
            }
            return false;
        }

        if (!showingUpcomingBedtime) notifications.cancel(WARNING_NOTIFICATION);
        showingUpcomingBedtime = true;
        if (!start.equals(bedtimeNoticeStart)) {
            bedtimeNoticeStart = start;
            bedtimeNoticeLevel = 0;
        }
        int level = remaining <= 5 * TimerSession.MINUTE_MS ? 2 : remaining <= 10 * TimerSession.MINUTE_MS ? 1 : 0;
        if (level > bedtimeNoticeLevel) {
            bedtimeNoticeLevel = level;
            long minutes = (remaining + TimerSession.MINUTE_MS - 1) / TimerSession.MINUTE_MS;
            if (preferences.spoken()) spoken.prepare();
            postReminder("Bedtime starts in " + minutes + (minutes == 1 ? " minute." : " minutes."));
        }
        if (preferences.overlay()) overlay.show("Bedtime in " + TimerSession.format(remaining), false);
        else overlay.hide();
        showCountdown(now, remaining, false, Countdown.BEDTIME_START);
        schedulePoll(interactive, remaining);
        return true;
    }

    private boolean checkBedtime(long now, long wallTime, boolean interactive, boolean visible, String app, boolean active, int window) {
        if (!active || window == 0) {
            if (bedtimeRunning) {
                overlay.hide();
                notifications.cancel(STATUS_NOTIFICATION);
                notifications.cancel(WARNING_NOTIFICATION);
                notifiedDeadline = notifiedRemaining = -1;
                bedtimeRunning = false;
            }
            if (window == 0 || (visible && app != null)) bedtimeRetryAt = 0;
            else if (!visible && bedtimeRetryAt > 0) bedtimeRetryAt = -1;
            return false;
        }

        if (!bedtimeRunning) {
            notifiedDeadline = notifiedRemaining = -1;
            notifications.cancel(WARNING_NOTIFICATION);
        }
        showingUpcomingBedtime = false;
        bedtimeRunning = true;
        session.update(false, now);
        long deadline = preferences.bedtimeDeadline(window);
        if (deadline == 0) {
            deadline = wallTime + 5 * TimerSession.MINUTE_MS;
            preferences.startBedtimeGrace(window, deadline);
            if (preferences.spoken()) spoken.prepare();
            postReminder("It's bedtime. The phone will lock in five minutes if you keep playing or watching.");
        }
        long remaining = Math.max(0, deadline - wallTime);
        if (remaining == 0 && bedtimeRetryAt < 0) bedtimeRetryAt = now + TimerSession.WARNING_MS;
        long displayed = Math.max(remaining, bedtimeRetryAt - now);
        if (preferences.overlay()) {
            overlay.show(displayed > 0 ? "Bedtime · " + TimerSession.format(displayed) + " to lock" : "Bedtime · locking", true);
        } else overlay.hide();
        showCountdown(now, displayed, true, Countdown.BEDTIME_LOCK);
        if (displayed == 0) {
            bedtimeRetryAt = now + TimerSession.WARNING_MS;
            performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN);
        }
        schedulePoll(interactive, displayed > 0 ? displayed : -1);
        return true;
    }

    private void postReminder(String reminder) {
        boolean said = preferences.spoken() && spoken.speak(reminder);
        notifications.notify(WARNING_NOTIFICATION, notification(said ? SPOKEN_WARNING_CHANNEL : WARNING_CHANNEL)
                .setContentTitle("Screen Session Timer")
                .setContentText(reminder)
                .setStyle(new Notification.BigTextStyle().bigText(reminder))
                .setTimeoutAfter(TimerSession.WARNING_MS)
                .setVisibility(Notification.VISIBILITY_PUBLIC)
                .build());
    }

    private void schedulePoll(boolean interactive, long delay) {
        // A slow fallback covers boot and wake transitions before broadcasts reach the service.
        long poll = interactive ? FOREGROUND_POLL_MS : SCREEN_OFF_POLL_MS;
        handler.postDelayed(updateTimer, delay < 0 ? poll : Math.max(1, Math.min(delay, poll)));
    }

    private void showCountdown(long now, long remaining, boolean overdue, Countdown kind) {
        boolean counting = kind != Countdown.WATCH_LIMIT || session.isRunning();
        long deadline = counting ? now + remaining : -1;
        long pausedRemaining = counting ? -1 : remaining;
        if (deadline == notifiedDeadline && pausedRemaining == notifiedRemaining && kind == notifiedCountdown) return;
        notifiedDeadline = deadline;
        notifiedRemaining = pausedRemaining;
        notifiedCountdown = kind;

        Notification.Builder notification = notification(STATUS_CHANNEL).setOngoing(true).setOnlyAlertOnce(true);
        if (counting) {
            String title = kind == Countdown.BEDTIME_START ? "Time until bedtime"
                    : kind == Countdown.BEDTIME_LOCK ? "Bedtime · time until lock"
                    : overdue ? "Time’s up · time until lock" : "Screen time remaining";
            String description = kind == Countdown.BEDTIME_START ? "A five-minute grace period starts at bedtime."
                    : overdue ? "Your phone locks at zero." : "Time until it’s time to stop.";
            notification.setContentTitle(title).setContentText(description)
                    .setWhen(System.currentTimeMillis() + remaining).setShowWhen(true)
                    .setUsesChronometer(true).setChronometerCountDown(true);
        } else {
            notification.setContentTitle("Screen time paused")
                    .setContentText(TimerSession.format(remaining) + (overdue ? " until lock" : " remaining"));
        }
        notifications.notify(STATUS_NOTIFICATION, notification.build());
    }

    private Notification.Builder notification(String channel) {
        Intent open = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP);
        PendingIntent content = PendingIntent.getActivity(this, 0, open, PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, channel).setSmallIcon(R.drawable.ic_timer).setContentIntent(content);
    }
}
