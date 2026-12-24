package com.j2kenton.screensessiontimer;

import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class TimerHealthTest {
    @Test public void allOnMeansNoIssues() {
        assertEquals(Collections.emptyList(), TimerHealth.evaluate(true, true, true, false));
    }

    @Test public void eachLossIsReported() {
        assertEquals(Arrays.asList(TimerHealth.Issue.USAGE_ACCESS_OFF,
                        TimerHealth.Issue.ACCESSIBILITY_OFF,
                        TimerHealth.Issue.NOTIFICATIONS_OFF,
                        TimerHealth.Issue.UNCLEAN_SHUTDOWN),
                TimerHealth.evaluate(false, false, false, true));
        assertEquals(Collections.singletonList(TimerHealth.Issue.NOTIFICATIONS_OFF),
                TimerHealth.evaluate(true, true, false, false));
    }

    @Test public void freeLanguageSetupOnlyCheckedWhenEnabled() {
        // Off: missing reader/notification access is not an issue.
        assertEquals(Collections.emptyList(),
                TimerHealth.evaluate(true, true, true, false, false, false, false));
        // On: each missing piece is reported, so counted videos are explained.
        assertEquals(Arrays.asList(TimerHealth.Issue.FREE_LANGUAGE_READER_OFF,
                        TimerHealth.Issue.FREE_LANGUAGE_NOTIFICATION_ACCESS_OFF),
                TimerHealth.evaluate(true, true, true, false, true, false, false));
        assertEquals(Collections.emptyList(),
                TimerHealth.evaluate(true, true, true, false, true, true, true));
    }

    @Test public void onlyTurningOffCountsAsLost() {
        assertTrue(TimerHealth.lost(true, false));
        assertFalse(TimerHealth.lost(true, true));
        assertFalse(TimerHealth.lost(false, false));
        assertFalse(TimerHealth.lost(false, true));
    }
}
