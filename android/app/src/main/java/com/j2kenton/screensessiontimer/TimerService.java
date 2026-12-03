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
        if (Build.VERSION.SDK_INT >= 33) {
            registerReceiver(display, filter, Context.RECEIVER_NOT_EXPORTED);
        } else {
            registerReceiver(display, filter);
        }
        connected = this;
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
        stop();
        spoken.release();
        connected = null;
        unregisterReceiver(display);
    }

    void arm(boolean test) {
        if (!ForegroundApp.hasAccess(this)) return;
        stop();
        if (preferences.spoken()) spoken.prepare();
        session.arm(test ? 1 : preferences.soft(), test ? 1 : preferences.hard());
        refresh();
    }

    void settingsChanged() {
        if (preferences.spoken()) spoken.prepare();
        else spoken.stop();
        refresh();
    }

    void setRemaining(int minutes) {
        if (!session.isArmed()) return;
        spoken.stop();
        session.setRemaining(minutes, SystemClock.elapsedRealtime());
        refresh();
    }

    void stop() {
        result = null;
        foreground.reset();
        session.stop();
        spoken.stop();
        overlay.hide();
        handler.removeCallbacks(updateTimer);
        notifications.cancel(STATUS_NOTIFICATION);
        notifications.cancel(WARNING_NOTIFICATION);
        notifiedDeadline = -1;
        notifiedRemaining = -1;
    }

    boolean isArmed() { return session.isArmed(); }

    String status() {
        if (result != null) return result;
        if (!session.isArmed()) return "Ready to start";
        if (session.isRunning() && remaining() == 0) return "Time’s up. Time to stop.";
        if (session.isRunning()) return "Counting tracked app time";
        return "Paused. Open a tracked app to count down.";
    }

    long remaining() {
        if (result == null && !session.isArmed()) return preferences.soft() * TimerSession.MINUTE_MS;
        return result == null ? session.remaining(SystemClock.elapsedRealtime()) : 0;
    }

    long timeToLock() { return session.lockRemaining(SystemClock.elapsedRealtime()); }

    private void refresh() {
        handler.removeCallbacks(updateTimer);
        if (!session.isArmed()) return;
        if (!ForegroundApp.hasAccess(this)) {
            stop();
            return;
        }

        long now = SystemClock.elapsedRealtime();
        boolean visible = power.isInteractive() && !keyguard.isKeyguardLocked();
        session.update(visible && tracked.contains(foreground.read()), now);
        long remaining = session.remaining(now);
        long lockRemaining = session.lockRemaining(now);
        if (session.isRunning() && lockRemaining == 0) {
            stop();
            result = performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN)
                    ? "Session ended. Screen lock requested."
                    : "Session ended. Android did not accept the lock request.";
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
        long delay = session.nextUpdateIn(now);
        if (visible) delay = delay < 0 ? FOREGROUND_POLL_MS : Math.min(delay, FOREGROUND_POLL_MS);
        if (delay >= 0) handler.postDelayed(updateTimer, Math.max(1, delay));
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
