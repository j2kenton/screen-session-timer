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

public final class TimerService extends AccessibilityService {
    private static final String STATUS_CHANNEL = "timer_status";
    private static final String WARNING_CHANNEL = "timer_warnings";
    private static final String SPOKEN_WARNING_CHANNEL = "spoken_timer_warnings";
    private static final int STATUS_NOTIFICATION = 1;
    private static final int WARNING_NOTIFICATION = 2;
    private static final long FOREGROUND_POLL_MS = 1_000;
    private static final long SCREEN_OFF_POLL_MS = 12_000;
    private static TimerService connected;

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
    private long notifiedDeadline = -1;
    private long notifiedRemaining = -1;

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
        if (!setupComplete() || TimerPreferences.isDisabled(preferences.disabledUntil(), System.currentTimeMillis())) return;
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
            if (session.isArmed()) clearSession();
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
            if (session.isArmed()) clearSession();
            foreground.reset(0);
            schedulePoll(interactive, -1);
            return;
        }

        long now = SystemClock.elapsedRealtime();
        String app = visible ? foreground.read() : null;
        boolean active = tracked.contains(app);
        if (waitForExit && app != null && !active) {
            result = null;
            waitForExit = false;
        }

        if (session.breakFinished(now)) clearSession();
        if (!session.isArmed() && active && !waitForExit) beginSession(false);
        if (!session.isArmed()) {
            schedulePoll(interactive, -1);
            return;
        }

        session.update(active, now);
        long remaining = session.remaining(now);
        long lockRemaining = session.lockRemaining(now);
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
        if (reminder != null) {
            boolean said = preferences.spoken() && spoken.speak(reminder);
            notifications.notify(WARNING_NOTIFICATION, notification(said ? SPOKEN_WARNING_CHANNEL : WARNING_CHANNEL)
                    .setContentTitle("Screen Session Timer")
                    .setContentText(reminder)
                    .setStyle(new Notification.BigTextStyle().bigText(reminder))
                    .setTimeoutAfter(TimerSession.WARNING_MS)
                    .setVisibility(Notification.VISIBILITY_PUBLIC)
                    .build());
        }
        if (!session.isRunning()) notifications.cancel(WARNING_NOTIFICATION);
        boolean overdue = remaining == 0;
        if (session.isRunning() && preferences.overlay()) {
            overlay.show(overdue ? "Time’s up · " + TimerSession.format(lockRemaining) + " to lock"
                    : TimerSession.format(remaining) + " left", overdue);
        } else overlay.hide();
        showCountdown(now, overdue ? lockRemaining : remaining, overdue);
        schedulePoll(interactive, session.nextUpdateIn(now));
    }

    private void schedulePoll(boolean interactive, long delay) {
        // A slow fallback covers boot and wake transitions before broadcasts reach the service.
        long poll = interactive ? FOREGROUND_POLL_MS : SCREEN_OFF_POLL_MS;
        handler.postDelayed(updateTimer, delay < 0 ? poll : Math.max(1, Math.min(delay, poll)));
    }

    private void showCountdown(long now, long remaining, boolean overdue) {
        long deadline = session.isRunning() ? now + remaining : -1;
        long pausedRemaining = session.isRunning() ? -1 : remaining;
        if (deadline == notifiedDeadline && pausedRemaining == notifiedRemaining) return;
        notifiedDeadline = deadline;
        notifiedRemaining = pausedRemaining;

        Notification.Builder notification = notification(STATUS_CHANNEL).setOngoing(true).setOnlyAlertOnce(true);
        if (session.isRunning()) {
            notification.setContentTitle(overdue ? "Time’s up · time until lock" : "Screen time remaining")
                    .setContentText(overdue ? "Your phone locks at zero." : "Time until it’s time to stop.")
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
