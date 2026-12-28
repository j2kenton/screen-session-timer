package com.j2kenton.screensessiontimer;

import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;
import java.util.HashSet;
import java.util.Set;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;

public final class FreeLanguageTest {
    private static final String YOUTUBE = "com.google.android.youtube";
    private static final Set<String> HEBREW = Collections.singleton("he");
    private static final Set<String> APPS = Collections.singleton(YOUTUBE);

    private static FreeLanguage.Signal signal(String app, String language,
            FreeLanguage.Source source, long at) {
        return new FreeLanguage.Signal(app, language, source, at);
    }

    @Test public void scriptDetectionMatchesWindows() {
        assertEquals("he", FreeLanguage.languageFromText("סרטון בעברית לילדים", 3));
        assertEquals("ru", FreeLanguage.languageFromText("Мультфильм для детей", 3));
        assertEquals("ar", FreeLanguage.languageFromText("فيديو للأطفال", 3));
        assertEquals("", FreeLanguage.languageFromText("A video for children", 3));
        // Too little evidence, and a stray word in another script, are unknown.
        assertEquals("", FreeLanguage.languageFromText("שלום", 6));
        assertEquals("", FreeLanguage.languageFromText("שלום hello world this is English", 6));
    }

    @Test public void captionWordingDetectsLatinScriptLanguages() {
        assertEquals("es", FreeLanguage.languageFromCaptions(
                "esto es lo que no se puede hacer en la casa"));
        assertEquals("fr", FreeLanguage.languageFromCaptions(
                "ce que nous ne pouvons pas faire dans la maison"));
        assertEquals("", FreeLanguage.languageFromCaptions("hello and welcome back everyone"));
        assertEquals("he", FreeLanguage.languageFromCaptions("אנחנו הולכים הביתה עכשיו"));
    }

    @Test public void codesNormaliseAndRoundTrip() {
        assertEquals("he", FreeLanguage.normalize("iw-IL"));
        assertEquals("he", FreeLanguage.normalize("HE"));
        assertEquals("", FreeLanguage.normalize("not a code!"));
        Set<String> codes = FreeLanguage.parseCodes("he, es,,iw,HE");
        assertEquals(new HashSet<>(Arrays.asList("he", "es")), codes);
        assertEquals("es,he", FreeLanguage.formatCodes(codes));
        // No stored setting (older install) reads as no languages chosen.
        assertEquals(Collections.emptySet(), FreeLanguage.parseCodes(null));
        assertEquals(Collections.emptySet(), FreeLanguage.parseCodes(""));
    }

    @Test public void verdictNeedsEnabledChosenLanguageAndApp() {
        FreeLanguage.Signal hebrew = signal(YOUTUBE, "he", FreeLanguage.Source.CAPTIONS, 1_000);
        assertNotNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(hebrew),
                2_000, true, HEBREW, APPS));
        assertNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(hebrew),
                2_000, false, HEBREW, APPS));
        assertNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(hebrew),
                2_000, true, Collections.singleton("es"), APPS));
        assertNull(FreeLanguage.verdict("com.roblox.client",
                Collections.singletonList(signal("com.roblox.client", "he",
                        FreeLanguage.Source.CAPTIONS, 1_000)),
                2_000, true, HEBREW, APPS));
        // Unknown counts.
        assertNull(FreeLanguage.verdict(YOUTUBE,
                Collections.singletonList(signal(YOUTUBE, "", FreeLanguage.Source.CAPTIONS, 1_000)),
                2_000, true, HEBREW, APPS));
    }

    @Test public void strongestReasonWinsAndIsAuditable() {
        FreeLanguage.Verdict verdict = FreeLanguage.verdict(YOUTUBE, Arrays.asList(
                signal(YOUTUBE, "he", FreeLanguage.Source.MEDIA_TITLE, 1_000),
                signal(YOUTUBE, "he", FreeLanguage.Source.CAPTIONS, 1_000)),
                2_000, true, HEBREW, APPS);
        assertNotNull(verdict);
        assertEquals("Hebrew captions detected", verdict.reason());
    }

    @Test public void freshUnknownFromSameSourceEndsVerdict() {
        // Title changed to something unrecognised: counted at once, not at expiry.
        assertNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(
                signal(YOUTUBE, "he", FreeLanguage.Source.MEDIA_TITLE, 1_000),
                signal(YOUTUBE, "", FreeLanguage.Source.MEDIA_TITLE, 3_000)),
                3_500, true, HEBREW, APPS));
        // Another language in captions likewise ends it.
        assertNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(
                signal(YOUTUBE, "he", FreeLanguage.Source.CAPTIONS, 1_000),
                signal(YOUTUBE, "ru", FreeLanguage.Source.CAPTIONS, 3_000)),
                3_500, true, HEBREW, APPS));
        // But captions going quiet does not cancel a playing Hebrew title.
        assertNotNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(
                signal(YOUTUBE, "he", FreeLanguage.Source.MEDIA_TITLE, 3_000),
                signal(YOUTUBE, "", FreeLanguage.Source.CAPTIONS, 3_000)),
                3_500, true, HEBREW, APPS));
    }

    @Test public void englishVideoAmongHebrewTextCounts() {
        FreeLanguage.Signal hebrewScreen = signal(YOUTUBE, "he", FreeLanguage.Source.ON_SCREEN_TEXT, 1_000);
        // Hebrew suggestions, comments or phone language around an English title.
        assertNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(hebrewScreen,
                signal(YOUTUBE, FreeLanguage.titleLanguage("Building a castle in Minecraft"),
                        FreeLanguage.Source.MEDIA_TITLE, 1_000)),
                2_000, true, HEBREW, APPS));
        // Browsing or paused, and no notification access to tell what plays.
        assertNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(hebrewScreen,
                signal(YOUTUBE, "", FreeLanguage.Source.MEDIA_TITLE, 1_000)),
                2_000, true, HEBREW, APPS));
        assertNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(hebrewScreen),
                2_000, true, HEBREW, APPS));
        // The app plays something but gives no title: the screen may answer.
        assertNotNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(hebrewScreen,
                signal(YOUTUBE, FreeLanguage.titleLanguage(" "), FreeLanguage.Source.MEDIA_TITLE, 1_000)),
                2_000, true, HEBREW, APPS));
        assertNotNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(
                signal(YOUTUBE, FreeLanguage.titleLanguage("סרטון בעברית"),
                        FreeLanguage.Source.MEDIA_TITLE, 1_000)),
                2_000, true, HEBREW, APPS));
    }

    @Test public void pausedVideoCountsEvenWithCaptionsShowing() {
        assertNull(FreeLanguage.verdict(YOUTUBE, Arrays.asList(
                signal(YOUTUBE, "he", FreeLanguage.Source.CAPTIONS, 1_000),
                signal(YOUTUBE, "", FreeLanguage.Source.MEDIA_TITLE, 1_000)),
                2_000, true, HEBREW, APPS));
    }

    @Test public void gapsBetweenCaptionLinesKeepTheLastAnswer() {
        assertEquals("he", FreeLanguage.captionUpdate("אנחנו הולכים הביתה", ""));
        assertNull(FreeLanguage.captionUpdate("", "he"));
        assertNull(FreeLanguage.captionUpdate("[♪]", "he"));
        // English captions end Hebrew at once.
        assertEquals("", FreeLanguage.captionUpdate("Let's go home now", "he"));
        // A short Spanish line has too few common words to tell.
        assertNull(FreeLanguage.captionUpdate("¡Vamos, amigo!", "es"));
        assertNull(FreeLanguage.captionUpdate("Let's go home now", ""));
    }

    @Test public void verdictsExpireWithoutRefresh() {
        FreeLanguage.Signal title = signal(YOUTUBE, "he", FreeLanguage.Source.MEDIA_TITLE, 0);
        assertNotNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(title),
                FreeLanguage.MEDIA_SIGNAL_MS, true, HEBREW, APPS));
        assertNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(title),
                FreeLanguage.MEDIA_SIGNAL_MS + 1, true, HEBREW, APPS));
        FreeLanguage.Signal captions = signal(YOUTUBE, "he", FreeLanguage.Source.CAPTIONS, 0);
        assertNull(FreeLanguage.verdict(YOUTUBE, Collections.singletonList(captions),
                FreeLanguage.TEXT_SIGNAL_MS + 1, true, HEBREW, APPS));
    }

    @Test public void languagesChosenBeforeLimitsExistedStayUnlimited() {
        Set<String> codes = FreeLanguage.parseCodes("he,es");
        assertEquals("Spanish unlimited, Hebrew unlimited",
                FreeLanguage.describe(FreeLanguage.parseLimits(codes, null)));
        java.util.Map<String, Integer> limits = FreeLanguage.parseLimits(codes, "he=30,fr=10,es=x");
        assertEquals("Spanish unlimited, Hebrew 30 min", FreeLanguage.describe(limits));
        assertEquals("he=30", FreeLanguage.formatLimits(limits));
        assertEquals(limits, FreeLanguage.parseLimits(codes, FreeLanguage.formatLimits(limits)));
    }

    @Test public void warningsNameTheLanguagesToSwitchTo() {
        assertEquals("To keep watching, switch to a video in Hebrew.", FreeLanguage.switchHint(HEBREW));
        assertEquals("To keep watching, switch to a video in Spanish, French or Hebrew.",
                FreeLanguage.switchHint(FreeLanguage.parseCodes("fr,he,es")));
        assertEquals("After that, you can still watch videos in Hebrew.", FreeLanguage.afterLockHint(HEBREW));
        assertEquals("", FreeLanguage.switchHint(Collections.emptySet()));
        assertEquals("", FreeLanguage.afterLockHint(Collections.emptySet()));
    }

    @Test public void warningsLeaveOutLanguagesThatCannotBeDetected() {
        Set<String> codes = FreeLanguage.parseCodes("he,es");
        assertEquals(codes, FreeLanguage.detectable(codes, true, false));
        // Spanish is only told from captions, which needs the reader.
        assertEquals(HEBREW, FreeLanguage.detectable(codes, false, true));
        assertEquals(Collections.emptySet(), FreeLanguage.detectable(codes, false, false));
    }
}
