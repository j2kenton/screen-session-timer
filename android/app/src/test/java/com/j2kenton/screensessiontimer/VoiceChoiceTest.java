package com.j2kenton.screensessiontimer;

import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

import static org.junit.Assert.assertEquals;

public final class VoiceChoiceTest {
    private static final Locale HEBREW_ISRAEL = new Locale("he", "IL");
    private static final Locale HEBREW = new Locale("he");
    private static final Locale ENGLISH_US = Locale.US;
    private static final Locale ENGLISH_GB = Locale.UK;
    private static final Locale FRENCH = Locale.FRANCE;

    @Test public void deviceLanguageAndRegionComeFirst() {
        List<Locale> voices = Arrays.asList(ENGLISH_US, FRENCH, HEBREW, HEBREW_ISRAEL, ENGLISH_GB);
        assertEquals(Arrays.asList(3, 2, 0, 4, 1),
                VoiceChoice.preferenceOrder(voices, HEBREW_ISRAEL));
    }

    @Test public void englishIsTheFallback() {
        List<Locale> voices = Arrays.asList(FRENCH, ENGLISH_GB, ENGLISH_US);
        assertEquals(Arrays.asList(2, 1, 0),
                VoiceChoice.preferenceOrder(voices, HEBREW_ISRAEL));
    }

    @Test public void englishDevicePrefersItsOwnRegion() {
        List<Locale> voices = Arrays.asList(ENGLISH_US, HEBREW_ISRAEL, ENGLISH_GB);
        assertEquals(Arrays.asList(2, 0, 1),
                VoiceChoice.preferenceOrder(voices, ENGLISH_GB));
    }

    @Test public void anythingInstalledBeatsNothing() {
        assertEquals(Collections.singletonList(0),
                VoiceChoice.preferenceOrder(Collections.singletonList(FRENCH), HEBREW_ISRAEL));
        assertEquals(Collections.emptyList(),
                VoiceChoice.preferenceOrder(Collections.emptyList(), HEBREW_ISRAEL));
    }
}
