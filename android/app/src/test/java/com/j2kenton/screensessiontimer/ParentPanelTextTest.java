package com.j2kenton.screensessiontimer;

import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;

import static org.junit.Assert.assertEquals;

public final class ParentPanelTextTest {
    @Test public void limitsSummaryNamesSessionDailyAndBedtime() {
        assertEquals("Session 60 + 10 min \u00b7 Daily off \u00b7 Bedtime on",
                ParentPanelText.limitsSummary(true, 60, 10, false, true));
        assertEquals("Session off \u00b7 Daily on \u00b7 Bedtime off",
                ParentPanelText.limitsSummary(false, 60, 10, true, false));
        assertEquals("Session 30 + 0 min \u00b7 Daily on \u00b7 Bedtime on",
                ParentPanelText.limitsSummary(true, 30, 0, true, true));
    }

    @Test public void alertsFamilyAndDeviceSummaries() {
        assertEquals("Sounds: All reminders \u00b7 Countdown shown",
                ParentPanelText.alertsSummary("All reminders", true));
        assertEquals("Sounds: Off \u00b7 Countdown hidden",
                ParentPanelText.alertsSummary("Off", false));
        assertEquals("Linked", ParentPanelText.familySummary(true));
        assertEquals("Not linked", ParentPanelText.familySummary(false));
        assertEquals("Timer health OK \u00b7 Updates \u00b7 One-minute test",
                ParentPanelText.deviceSummary(0));
        assertEquals("2 to check \u00b7 Updates \u00b7 One-minute test",
                ParentPanelText.deviceSummary(2));
    }

    @Test public void trackedAppsSaysWhatCountsWithoutATick() {
        assertEquals("On this device: Netflix, Roblox, YouTube",
                ParentPanelText.automaticApps(Arrays.asList("Netflix", "Roblox", "YouTube")));
        assertEquals("None of these are on this device yet.",
                ParentPanelText.automaticApps(Collections.emptyList()));
    }
}
