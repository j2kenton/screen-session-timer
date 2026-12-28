package com.j2kenton.screensessiontimer;

import java.util.Set;

/**
 * What the countdown and the reminders say about a language's own time, or
 * about premium time that has run out after switching away from it. Mirrors
 * LanguageMessage in the Windows app.
 */
final class LanguageMessage {
    static final String PREMIUM = "premium languages";

    /** On the countdown, before the time. */
    final String title;
    /** On the countdown, under it. */
    final String hint;
    final String spoken;

    private LanguageMessage(String title, String hint, String spoken) {
        this.title = title;
        this.hint = hint;
        this.spoken = spoken;
    }

    /**
     * name: the language, or for premium what is playing (PREMIUM or an app).
     * others: the languages that still have time.
     */
    static LanguageMessage of(LimitNotice limit, String name, boolean premium,
            Set<String> others, boolean premiumLeft) {
        String elsewhere = FreeLanguage.either(others, premiumLeft);
        long seconds = (limit.remaining + 999) / 1_000;
        if (!limit.grace) {
            String hint = elsewhere.isEmpty() ? "After that, it’s time to stop."
                    : "After that, switch to a video in " + elsewhere + ".";
            return new LanguageMessage(name, hint, name + " time will be up in " + words(seconds) + ". " + hint);
        }
        String action = elsewhere.isEmpty() ? ""
                : (premium ? "Switch back" : "Switch") + " to a video in " + elsewhere;
        String title = premium && !name.equals(PREMIUM) ? "No time left for " + name
                : "No " + (premium ? "premium" : name) + " time left";
        return new LanguageMessage(title, action.isEmpty() ? "" : action + ".",
                "You don’t have any time left for " + name + ". "
                        + (seconds == 0 ? "The phone will lock now."
                        : (action.isEmpty() ? "The phone will lock" : action + ", or the phone will lock")
                                + " in " + words(seconds) + "."));
    }

    private static String words(long seconds) {
        long minutes = seconds / 60;
        long rest = seconds % 60;
        String text = minutes == 0 ? "" : minutes + (minutes == 1 ? " minute" : " minutes");
        if (rest == 0 && minutes > 0) return text;
        return (text.isEmpty() ? "" : text + " and ") + rest + (rest == 1 ? " second" : " seconds");
    }
}
