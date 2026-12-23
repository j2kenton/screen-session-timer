package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.List;

/**
 * Parent-facing health checks: the permissions and services the timer needs,
 * plus a previous run that ended without a clean shutdown. Pure logic so the
 * combinations can be unit-tested; MainActivity supplies the live state and
 * the wording.
 */
final class TimerHealth {
    enum Issue {
        USAGE_ACCESS_OFF,
        ACCESSIBILITY_OFF,
        NOTIFICATIONS_OFF,
        UNCLEAN_SHUTDOWN
    }

    private TimerHealth() { }

    static List<Issue> evaluate(boolean usageAccess, boolean accessibilityConnected,
            boolean notificationsEnabled, boolean uncleanShutdown) {
        List<Issue> issues = new ArrayList<>();
        if (!usageAccess) issues.add(Issue.USAGE_ACCESS_OFF);
        if (!accessibilityConnected) issues.add(Issue.ACCESSIBILITY_OFF);
        if (!notificationsEnabled) issues.add(Issue.NOTIFICATIONS_OFF);
        if (uncleanShutdown) issues.add(Issue.UNCLEAN_SHUTDOWN);
        return issues;
    }

    /** A permission that was on and is now off: record it once, at the change. */
    static boolean lost(boolean wasEnabled, boolean isEnabled) {
        return wasEnabled && !isEnabled;
    }
}
