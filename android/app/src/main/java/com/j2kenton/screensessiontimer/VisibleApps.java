package com.j2kenton.screensessiontimer;

import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;

/**
 * The set of packages that may currently be on screen, from two sources:
 * resumed activities (Usage Access) and application windows (Accessibility
 * window events). Split screen can keep two activities resumed, or one resumed
 * and one paused but visible; picture-in-picture is paused but visible. Either
 * source keeping a tracked package in the set counts as tracked activity.
 */
final class VisibleApps {
    private final Map<String, Set<String>> resumed = new HashMap<>();
    private final Map<Integer, String> windows = new HashMap<>();

    void resumed(String app, String activity) {
        if (app == null) return;
        Set<String> activities = resumed.get(app);
        if (activities == null) {
            activities = new HashSet<>();
            resumed.put(app, activities);
        }
        activities.add(activity);
    }

    void paused(String app, String activity) {
        Set<String> activities = app == null ? null : resumed.get(app);
        if (activities == null) return;
        activities.remove(activity);
        if (activities.isEmpty()) resumed.remove(app);
    }

    void windowShown(int windowId, String app) {
        if (windowId < 0 || app == null) return;
        windows.put(windowId, app);
    }

    void windowRemoved(int windowId) {
        windows.remove(windowId);
    }

    /** Drops window entries Android no longer reports, so a missed removal cannot stick. */
    void retainWindows(Set<Integer> windowIds) {
        windows.keySet().retainAll(windowIds);
    }

    void clearWindows() {
        windows.clear();
    }

    void clearResumed() {
        resumed.clear();
    }

    void clear() {
        resumed.clear();
        windows.clear();
    }

    Set<String> packages() {
        Set<String> packages = new HashSet<>(resumed.keySet());
        packages.addAll(windows.values());
        return packages;
    }
}
