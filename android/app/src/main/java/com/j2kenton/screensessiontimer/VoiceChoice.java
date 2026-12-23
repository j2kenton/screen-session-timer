package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Which installed text-to-speech voice reads the spoken reminders. The
 * reminders are worded in English, so only English voices are used: one for
 * the device's own region first (en-IL on an Israeli phone set to English, for
 * instance), then US English, then any other English. A voice for another
 * language would read the English text with that language's pronunciation,
 * so with no English voice installed the reminder chimes instead. Pure logic
 * over locales so it can be unit-tested without a speech engine.
 */
final class VoiceChoice {
    private VoiceChoice() { }

    /** Indices into {@code voices} of the English voices, best first. */
    static List<Integer> preferenceOrder(List<Locale> voices, Locale preferred) {
        List<Integer> order = new ArrayList<>();
        for (int rank = 0; rank < 3; rank++) {
            for (int index = 0; index < voices.size(); index++) {
                if (rankOf(voices.get(index), preferred) == rank) order.add(index);
            }
        }
        return order;
    }

    private static int rankOf(Locale voice, Locale preferred) {
        if (voice == null || !Locale.ENGLISH.getLanguage().equals(voice.getLanguage())) return -1;
        if (preferred != null && !preferred.getCountry().isEmpty()
                && voice.getCountry().equalsIgnoreCase(preferred.getCountry())) return 0;
        return Locale.US.getCountry().equalsIgnoreCase(voice.getCountry()) ? 1 : 2;
    }
}
