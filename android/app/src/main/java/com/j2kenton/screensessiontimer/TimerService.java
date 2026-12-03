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
    private static final int STATUS_NOTIFICATION = 1;
    private static final int WARNING_NOTIFICATION = 2;
    private static TimerService connected;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Runnable updateTimer = this::refresh;
    private final TimerSession session = new TimerSession();
    private final BroadcastReceiver display = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            if (Intent.ACTION_SCREEN_OFF.equals(intent.getAction())) foregroundApp = null;
            refresh();
        }
    };

    private TrackedApps tracked;
    private NotificationManager notifications;
    private PowerManager power;
    private KeyguardManager keyguard;
    private String foregroundApp;
    private String result;
    private long notifiedDeadline = -1;
    private long notifiedRemaining = -1;

    static TimerService connected() {
        return connected;
    }

    @Override protected void onServiceConnected() {
        if (connected == this) return;
        tracked = new TrackedApps(this);
        notifications = getSystemService(NotificationManager.class);
        power = getSystemService(PowerManager.class);
        keyguard = getSystemService(KeyguardManager.class);
        notifications.createNotificationChannel(new NotificationChannel(STATUS_CHANNEL,
                "Countdown", NotificationManager.IMPORTANCE_LOW));
        notifications.createNotificationChannel(new NotificationChannel(WARNING_CHANNEL,
                "Time warnings", NotificationManager.IMPORTANCE_HIGH));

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

    @Override public void onAccessibilityEvent(AccessibilityEvent event) {
        if (connected != this || !session.isArmed()
                || event.getEventType() != AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED) return;
        CharSequence packageName = event.getPackageName();
        if (packageName == null) return;
        String app = packageName.toString();
        if (app.equals("com.android.systemui") || app.equals("android")) return;
        if (app.equals(foregroundApp)) return;
        foregroundApp = app;
        refresh();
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
        stop();
        connected = null;
        unregisterReceiver(display);
    }

    void arm() {
        result = null;
        foregroundApp = getPackageName();
        session.arm();
        refresh();
    }

    void stop() {
        result = null;
        foregroundApp = null;
        session.stop();
        handler.removeCallbacks(updateTimer);
        notifications.cancel(STATUS_NOTIFICATION);
        notifications.cancel(WARNING_NOTIFICATION);
        notifiedDeadline = -1;
        notifiedRemaining = -1;
    }

    boolean isArmed() { return session.isArmed(); }

    String status() {
        if (result != null) return result;
        if (!session.isArmed()) return "Ready to test";
        if (session.isRunning()) return "Counting tracked app time";
        return "Paused. Open a tracked app to count down.";
    }

    long remaining() {
        return result == null ? session.remaining(SystemClock.elapsedRealtime()) : 0;
    }

    private void refresh() {
        handler.removeCallbacks(updateTimer);
        if (!session.isArmed()) return;

        long now = SystemClock.elapsedRealtime();
        boolean active = power.isInteractive() && !keyguard.isKeyguardLocked() && tracked.contains(foregroundApp);
        session.update(active, now);
        long remaining = session.remaining(now);
        if (session.isRunning() && remaining == 0) {
            stop();
            result = performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN)
                    ? "Test complete. Screen lock requested."
                    : "Test complete. Android did not accept the lock request.";
            return;
        }

        if (session.takeWarning(now)) {
            notifications.notify(WARNING_NOTIFICATION, notification(WARNING_CHANNEL)
                    .setContentTitle("Screen Session Timer")
                    .setContentText("Your phone will lock in a few seconds.")
                    .setTimeoutAfter(TimerSession.WARNING_MS)
                    .setVisibility(Notification.VISIBILITY_PUBLIC)
                    .build());
        }
        if (!session.isRunning()) notifications.cancel(WARNING_NOTIFICATION);
        showCountdown(now, remaining);
        long delay = session.nextUpdateIn(now);
        if (delay >= 0) handler.postDelayed(updateTimer, Math.max(1, delay));
    }

    private void showCountdown(long now, long remaining) {
        long deadline = session.isRunning() ? now + remaining : -1;
        long pausedRemaining = session.isRunning() ? -1 : remaining;
        if (deadline == notifiedDeadline && pausedRemaining == notifiedRemaining) return;
        notifiedDeadline = deadline;
        notifiedRemaining = pausedRemaining;

        Notification.Builder notification = notification(STATUS_CHANNEL).setOngoing(true).setOnlyAlertOnce(true);
        if (session.isRunning()) {
            notification.setContentTitle("Screen time remaining").setContentText("Your phone locks at zero.")
                    .setWhen(System.currentTimeMillis() + remaining).setShowWhen(true)
                    .setUsesChronometer(true).setChronometerCountDown(true);
        } else {
            notification.setContentTitle("Screen time paused").setContentText(TimerSession.format(remaining) + " remaining");
        }
        notifications.notify(STATUS_NOTIFICATION, notification.build());
    }

    private Notification.Builder notification(String channel) {
        Intent open = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP);
        PendingIntent content = PendingIntent.getActivity(this, 0, open, PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Builder(this, channel).setSmallIcon(R.drawable.ic_timer).setContentIntent(content);
    }
}
