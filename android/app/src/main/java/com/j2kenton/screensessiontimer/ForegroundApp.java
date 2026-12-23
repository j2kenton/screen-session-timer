package com.j2kenton.screensessiontimer;

import android.app.AppOpsManager;
import android.app.usage.UsageEvents;
import android.app.usage.UsageStatsManager;
import android.content.Context;
import android.os.Build;
import android.os.Process;

import java.util.Collections;
import java.util.Set;

final class ForegroundApp {
    private static final long EVENT_OVERLAP_MS = 5_000;
    private static final long STARTUP_LOOKBACK_MS = 24 * 60 * 60 * 1000L;

    private final UsageStatsManager usage;
    private final VisibleApps visible = new VisibleApps();
    private long startedAt;
    private long lastRead;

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

    /** Replays usage events from a bounded lookback after a device-clock change. */
    void resetAfterClockChange() {
        reset(STARTUP_LOOKBACK_MS);
    }

    void reset(long lookBackMillis) {
        startedAt = System.currentTimeMillis() - lookBackMillis;
        lastRead = startedAt;
        // Window entries describe what is on screen now, not the usage-event
        // history being replayed, so they survive a reset.
        visible.clearResumed();
    }

    // Accessibility window events cover what Usage Access cannot: a split-screen
    // pane or picture-in-picture window that is paused but still visible. The
    // service cannot read window content, so entries are keyed by window id and
    // pruned against the windows Android still reports (see TimerService).
    void windowShown(int windowId, String app) {
        if (app == null || app.equals("android") || app.equals("com.android.systemui")) return;
        visible.windowShown(windowId, app);
    }

    void windowRemoved(int windowId) {
        visible.windowRemoved(windowId);
    }

    void retainWindows(Set<Integer> windowIds) {
        visible.retainWindows(windowIds);
    }

    void clearWindows() {
        visible.clearWindows();
    }

    /** Packages with a resumed activity or a visible window; any one may be tracked. */
    Set<String> read() {
        long now = System.currentTimeMillis();
        if (now < lastRead) reset(STARTUP_LOOKBACK_MS);
        if (now <= startedAt) return visible.packages();

        // Re-read recent events so a late report or a shared timestamp does not hide a transition.
        UsageEvents events;
        try {
            events = usage.queryEvents(Math.max(startedAt, lastRead - EVENT_OVERLAP_MS), now);
        } catch (SecurityException revoked) { return Collections.emptySet(); }
        if (events == null) return Collections.emptySet();
        lastRead = now;
        UsageEvents.Event event = new UsageEvents.Event();
        while (events.getNextEvent(event)) {
            if (Build.VERSION.SDK_INT >= 29 && (event.getEventType() == UsageEvents.Event.DEVICE_SHUTDOWN
                    || event.getEventType() == UsageEvents.Event.DEVICE_STARTUP)) {
                visible.clear();
                continue;
            }
            String name = event.getPackageName();
            if (name == null || name.equals("android") || name.equals("com.android.systemui")) continue;

            // These event IDs also cover ACTIVITY_RESUMED and ACTIVITY_PAUSED on Android 10+.
            // Split screen can leave two activities resumed, so track the whole set:
            // pausing one pane must not hide the other.
            if (event.getEventType() == UsageEvents.Event.MOVE_TO_FOREGROUND) {
                visible.resumed(name, event.getClassName());
            } else if (event.getEventType() == UsageEvents.Event.MOVE_TO_BACKGROUND
                    || (Build.VERSION.SDK_INT >= 29
                            && (event.getEventType() == UsageEvents.Event.ACTIVITY_STOPPED
                                    || event.getEventType() == UsageEvents.Event.ACTIVITY_DESTROYED))) {
                // Stopped/destroyed also clears an activity that never reported a
                // pause. A picture-in-picture activity is paused, not stopped,
                // while its window is up, and the window entry keeps it counted.
                visible.paused(name, event.getClassName());
            }
        }
        return visible.packages();
    }
}
