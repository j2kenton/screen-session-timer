package com.j2kenton.screensessiontimer;

import java.util.List;

/**
 * The live one-line summaries under each Parent controls category, kept
 * separate from the views so the wording is unit-tested. The same summaries
 * appear under the Windows control panel's section names.
 */
final class ParentPanelText {
    // Keep these two in step with TrackedApps, which decides what counts.
    static final String AUTOMATIC_APPS_NOTE = "The timer tries to identify games and videos by itself. "
            + "It counts any app Android marks as a game or video app, "
            + "plus YouTube, YouTube Kids, Netflix and Disney+.";
    static final String EXTRA_APPS_NOTE = "You don\u2019t need to tick anything here. To make sure another app "
            + "counts too, such as a game or video app missing from the list above, tick it.";

    private ParentPanelText() { }

    static String automaticApps(List<String> names) {
        return names.isEmpty() ? "None of these are on this device yet."
                : "On this device: " + String.join(", ", names);
    }

    static String limitsSummary(boolean watchLimit, int softMinutes, int bufferMinutes,
            boolean dailyEnabled, boolean bedtimeEnabled) {
        return (watchLimit ? "Session " + softMinutes + " + " + bufferMinutes + " min" : "Session off")
                + " \u00b7 Daily " + (dailyEnabled ? "on" : "off")
                + " \u00b7 Bedtime " + (bedtimeEnabled ? "on" : "off");
    }

    static String alertsSummary(String alertSoundsLabel, boolean countdownShown) {
        return "Sounds: " + alertSoundsLabel + " \u00b7 Countdown " + (countdownShown ? "shown" : "hidden");
    }

    static String familySummary(boolean linked) {
        return linked ? "Linked" : "Not linked";
    }

    static String deviceSummary(int healthIssues) {
        return (healthIssues == 0 ? "Timer health OK" : healthIssues + " to check")
                + " \u00b7 Updates \u00b7 One-minute test";
    }
}
