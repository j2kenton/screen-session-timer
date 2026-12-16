package com.j2kenton.screensessiontimer;

import android.app.AppOpsManager;
import android.app.usage.UsageEvents;
import android.app.usage.UsageStatsManager;
import android.content.Context;
import android.os.Build;
import android.os.Process;

import java.util.Objects;

final class ForegroundApp {
    private static final long EVENT_OVERLAP_MS = 5_000;
    private static final long STARTUP_LOOKBACK_MS = 24 * 60 * 60 * 1000L;

    private final UsageStatsManager usage;
    private long startedAt;
    private long lastRead;
    private String app;
    private String activity;

    ForegroundApp(Context context) {
        usage = context.getSystemService(UsageStatsManager.class);
        // The current app might have resumed long before the timer service started.
        reset(STARTUP_LOOKBACK_MS);
    }

    static boolean hasAccess(Context context) {
        AppOpsManager operations = context.getSystemService(AppOpsManager.class);
        return operations.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS,
                Process.myUid(), context.getPackageName()) == AppOpsManager.MODE_ALLOWED;
    }

    void reset(long lookBackMillis) {
        startedAt = System.currentTimeMillis() - lookBackMillis;
        lastRead = startedAt;
        app = null;
        activity = null;
    }

    String read() {
        long now = System.currentTimeMillis();
        if (now < lastRead) reset(STARTUP_LOOKBACK_MS);
        if (now <= startedAt) return null;

        // Re-read recent events so a late report or a shared timestamp does not hide a transition.
        UsageEvents events;
        try {
            events = usage.queryEvents(Math.max(startedAt, lastRead - EVENT_OVERLAP_MS), now);
        } catch (SecurityException revoked) { return null; }
        if (events == null) return null;
        lastRead = now;
        UsageEvents.Event event = new UsageEvents.Event();
        while (events.getNextEvent(event)) {
            if (Build.VERSION.SDK_INT >= 29 && (event.getEventType() == UsageEvents.Event.DEVICE_SHUTDOWN
                    || event.getEventType() == UsageEvents.Event.DEVICE_STARTUP)) {
                app = null;
                activity = null;
                continue;
            }
            String name = event.getPackageName();
            if (name == null || name.equals("android") || name.equals("com.android.systemui")) continue;

            // These event IDs also cover ACTIVITY_RESUMED and ACTIVITY_PAUSED on Android 10+.
            if (event.getEventType() == UsageEvents.Event.MOVE_TO_FOREGROUND) {
                app = name;
                activity = event.getClassName();
            } else if (event.getEventType() == UsageEvents.Event.MOVE_TO_BACKGROUND && name.equals(app)
                    && Objects.equals(event.getClassName(), activity)) {
                app = null;
                activity = null;
            }
        }
        return app;
    }
}
