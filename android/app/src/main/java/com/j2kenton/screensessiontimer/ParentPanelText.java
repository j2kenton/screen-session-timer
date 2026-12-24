package com.j2kenton.screensessiontimer;

/**
 * The live one-line summaries under each Parent controls category, kept
 * separate from the views so the wording is unit-tested. The same summaries
 * appear under the Windows control panel's section names.
 */
final class ParentPanelText {
    private ParentPanelText() { }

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
