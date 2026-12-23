package com.j2kenton.screensessiontimer;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Which installed text-to-speech voice to try first for spoken reminders:
 * the device's own language and region, then the device language, then
 * English (the reminder wording), then anything else installed. Pure logic
 * over locales so it can be unit-tested without a speech engine.
 */
final class VoiceChoice {
    private VoiceChoice() { }

    /** Indices into {@code voices}, best first; every index appears once. */
    static List<Integer> preferenceOrder(List<Locale> voices, Locale preferred) {
        List<Integer> order = new ArrayList<>();
        for (int rank = 0; rank < 5; rank++) {
            for (int index = 0; index < voices.size(); index++) {
                if (rankOf(voices.get(index), preferred) == rank) order.add(index);
            }
        }
        return order;
    }

    private static int rankOf(Locale voice, Locale preferred) {
        if (voice == null) return 4;
        if (preferred != null && sameLanguage(voice, preferred)) {
            return voice.getCountry().equalsIgnoreCase(preferred.getCountry()) ? 0 : 1;
        }
        if (Locale.ENGLISH.getLanguage().equals(voice.getLanguage())) {
            return Locale.US.getCountry().equalsIgnoreCase(voice.getCountry()) ? 2 : 3;
        }
        return 4;
    }

    private static boolean sameLanguage(Locale first, Locale second) {
        return first.getLanguage().equals(second.getLanguage());
    }
}
