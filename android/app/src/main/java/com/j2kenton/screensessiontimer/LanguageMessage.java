package com.j2kenton.screensessiontimer;

import java.util.Set;

/**
 * What the countdown and the reminders say about a language's own time, about
 * carrying on with premium time after it, or about premium time that has run
 * out after switching away from it. Mirrors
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
     * name: the bonus language playing, or for premium what is playing (PREMIUM
     * or an app). usedUp: the bonus language that is premium because its own
     * time ran out, or "". others: the languages that still have time.
     */
    static LanguageMessage of(LimitNotice limit, String name, String usedUp,
            Set<String> others, boolean premiumLeft) {
        String elsewhere = FreeLanguage.either(others);
        long seconds = (limit.remaining + 999) / 1_000;
        if (!limit.grace) {
            String hint = premiumLeft ? "After that, it will use premium time."
                    : elsewhere.isEmpty() ? "After that, it’s time to stop."
                    : "After that, switch to a video in " + elsewhere + ".";
            return new LanguageMessage(name, hint, name + " time will be up in " + words(seconds) + ". " + hint);
        }
        String action = elsewhere.isEmpty() ? ""
                : (usedUp.isEmpty() ? "Switch back" : "Switch") + " to a video in " + elsewhere;
        String title = !usedUp.isEmpty() ? "No " + usedUp + " or premium time left"
                : name.equals(PREMIUM) ? "No premium time left" : "No time left for " + name;
        return new LanguageMessage(title, action.isEmpty() ? "" : action + ".",
                "You don’t have any time left for " + (usedUp.isEmpty() ? "" : usedUp + " or ") + name + ". "
                        + (seconds == 0 ? "The phone will lock now."
                        : (action.isEmpty() ? "The phone will lock" : action + ", or the phone will lock")
                                + " in " + words(seconds) + "."));
    }

    /**
     * A bonus language's own time ran out and the video carries on. premium:
     * what is left of the session or daily limit, whichever ends first, or -1
     * when neither is on.
     */
    static LanguageMessage continues(String name, long premium) {
        String title = name + " time is used up";
        if (premium < 0) return new LanguageMessage(title, "You can keep watching.",
                title + ". You can keep watching. It counts as premium time now.");
        long minutes = (premium + TimerSession.MINUTE_MS - 1) / TimerSession.MINUTE_MS;
        return new LanguageMessage(title, title + ". Now using premium time.",
                title + ". You can keep watching, but it now uses your premium time. You have "
                        + words(minutes * 60) + " of premium time left.");
    }

    private static String words(long seconds) {
        long minutes = seconds / 60;
        long rest = seconds % 60;
        String text = minutes == 0 ? "" : minutes + (minutes == 1 ? " minute" : " minutes");
        if (rest == 0 && minutes > 0) return text;
        return (text.isEmpty() ? "" : text + " and ") + rest + (rest == 1 ? " second" : " seconds");
    }
}
