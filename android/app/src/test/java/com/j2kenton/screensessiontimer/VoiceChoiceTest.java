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
    private static final Locale ENGLISH_ISRAEL = new Locale("en", "IL");
    private static final Locale ENGLISH_US = Locale.US;
    private static final Locale ENGLISH_GB = Locale.UK;
    private static final Locale FRENCH = Locale.FRANCE;

    @Test public void reminderTextIsEnglishSoOnlyEnglishVoicesReadIt() {
        // A Hebrew phone must not have a Hebrew voice read the English reminders.
        List<Locale> voices = Arrays.asList(ENGLISH_GB, FRENCH, HEBREW, HEBREW_ISRAEL, ENGLISH_US);
        assertEquals(Arrays.asList(4, 0), VoiceChoice.preferenceOrder(voices, HEBREW_ISRAEL));
    }

    @Test public void englishForTheDeviceRegionComesFirst() {
        List<Locale> voices = Arrays.asList(ENGLISH_US, HEBREW_ISRAEL, ENGLISH_GB, ENGLISH_ISRAEL);
        assertEquals(Arrays.asList(3, 0, 2), VoiceChoice.preferenceOrder(voices, HEBREW_ISRAEL));
        assertEquals(Arrays.asList(2, 0, 3), VoiceChoice.preferenceOrder(voices, ENGLISH_GB));
    }

    @Test public void noEnglishVoiceMeansNoSpeech() {
        assertEquals(Collections.emptyList(),
                VoiceChoice.preferenceOrder(Arrays.asList(FRENCH, HEBREW), HEBREW_ISRAEL));
        assertEquals(Collections.emptyList(),
                VoiceChoice.preferenceOrder(Collections.emptyList(), HEBREW_ISRAEL));
    }
}
