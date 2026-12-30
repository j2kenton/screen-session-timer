package com.j2kenton.screensessiontimer;

import org.junit.Test;

import java.util.Arrays;
import java.util.Collections;
import java.util.Map;
import java.util.TreeMap;

import static com.j2kenton.screensessiontimer.LanguageTime.PREMIUM;
import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertNotEquals;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;

/** The same cases as TestLanguageTime in the Windows app. */
public final class LanguageTimeTest {
    private static final long MINUTE = TimerSession.MINUTE_MS;
    // Hebrew has half an hour, French ten minutes, Spanish no limit.
    private final Map<String, Integer> languages = new TreeMap<>();
    private LanguageTime time = new LanguageTime();
    private boolean premiumOut;
    private boolean mayRenew = true;
    private long today = 20_000;
    private long now;
    private LimitNotice notice;

    public LanguageTimeTest() {
        languages.put("he", 30);
        languages.put("fr", 10);
        languages.put("es", 0);
    }

    private LimitNotice play(String what, int seconds) {
        for (int second = 0; second < seconds; second++) {
            now += 1_000;
            notice = time.update(what, languages, premiumOut, mayRenew, today, now);
        }
        return notice;
    }

    /** As the timer does: a language whose time is used up counts as premium. */
    private LimitNotice playOn(String code, int seconds) {
        for (int second = 0; second < seconds; second++)
            play(time.usedUp(code, languages) ? PREMIUM : code, 1);
        return notice;
    }

    private long left(String code) { return time.remaining(code, languages); }

    @Test public void eachLanguageHasItsOwnTime() {
        assertNull(play(PREMIUM, 3_600));
        assertEquals(30 * MINUTE, left("he"));
        play("he", 601);
        assertFalse(notice.grace);
        assertEquals(20 * MINUTE, notice.remaining);
        play("fr", 301);
        assertNull(play("es", 5_000));
        assertEquals(20 * MINUTE, left("he"));
        assertEquals(5 * MINUTE, left("fr"));
        assertEquals("fr", time.charged(Arrays.asList("es", "he", "fr"), languages));
        assertEquals("es", time.charged(Collections.singleton("es"), languages));
        assertEquals("", time.charged(Collections.emptyList(), languages));
    }

    @Test public void everyLanguageIsPremiumUntilChosenAndThenWorksTheSame() {
        String app = "com.google.android.youtube";
        for (String code : FreeLanguage.OFFERED_CODES) {
            FreeLanguage.Signal playing = new FreeLanguage.Signal(app, code, FreeLanguage.Source.CAPTIONS, 0);
            java.util.List<FreeLanguage.Signal> signals = Collections.singletonList(playing);
            java.util.Set<String> others = new java.util.TreeSet<>(FreeLanguage.OFFERED_CODES);
            others.remove(code);
            assertNull(code, FreeLanguage.verdict(app, signals, 0, true, others, FreeLanguage.defaultApps()));
            assertEquals(code, FreeLanguage.verdict(app, signals, 0, true,
                    Collections.singleton(code), FreeLanguage.defaultApps()).language);
            time = new LanguageTime();
            languages.clear();
            languages.put(code, 0);
            assertNull(code + " starts with no limit", play(code, 7_200));
            languages.put(code, 30);
            time = new LanguageTime();
            play(PREMIUM, 600);
            assertEquals(code, 30 * MINUTE, left(code));
            play(code, 601);
            assertEquals(code, 20 * MINUTE, left(code));
            assertNull(code + " runs out and carries on", playOn(code, 1_202));
            assertTrue(code, time.usedUp(code, languages));
        }
    }

    @Test public void aLanguageThatRunsOutCarriesOnAsPremium() {
        playOn("he", 1_801);
        assertFalse("Nothing locks", notice.grace);
        assertTrue(time.usedUp("he", languages));
        assertFalse(time.usedUp("fr", languages));
        assertFalse("Unlimited never runs out", time.usedUp("es", languages));
        assertEquals(FreeLanguage.parseCodes("es,fr"), time.withTimeLeft(languages));
        assertNull("There is premium time left", playOn("he", 3_600));
        assertEquals("Premium, so not sheltered by an unlimited one", "he",
                time.charged(Arrays.asList("es", "he"), languages));
        premiumOut = true;
        assertNull("The end of premium time has its own buffer", playOn("he", 60));
        premiumOut = false;
        play("", 290);
        playOn("he", 2);
        assertEquals("A short pause does not give the time back", 0, left("he"));
        play("", 301);
        assertEquals(30 * MINUTE, left("he"));
    }

    @Test public void withPremiumOutTooThereAreTwoMinutesToStop() {
        premiumOut = true;
        playOn("he", 1_801);
        assertFalse("Hebrew keeps going past the end of premium time", notice.grace);
        playOn("he", 1);
        assertTrue(notice.grace);
        assertEquals(LanguageTime.NOTICE_MS, notice.remaining);
        playOn("he", 120);
        assertEquals(0, notice.remaining);
        // Still open after the lock: time enough to switch.
        time.locked();
        play("", 20);
        playOn("he", 1);
        assertEquals(30_000, notice.remaining);
    }

    @Test public void landingOnPremiumAfterItRanOutGivesTwoMinutesToSwitchBack() {
        premiumOut = true;
        assertNull("The ordinary buffer applies until the child switches", play(PREMIUM, 60));
        play("he", 5);
        assertNull("A moment on another video is not switching", play(PREMIUM, 3));
        play("he", 60);
        play(PREMIUM, 1);
        assertTrue(notice.grace);
        assertEquals(LanguageTime.NOTICE_MS, notice.remaining);
        long first = notice.window;
        // Back and forth warns again but does not start a new two minutes.
        play(PREMIUM, 50);
        play("he", 6);
        play(PREMIUM, 1);
        assertEquals(71_000, notice.remaining);
        assertNotEquals(first, notice.window);
        play("es", 300);
        play(PREMIUM, 1);
        assertEquals(LanguageTime.NOTICE_MS, notice.remaining);
        premiumOut = false; // The parent added time.
        assertNull(play(PREMIUM, 1));
    }

    @Test public void usedUpDailyLimitHoldsTheTimeUntilTomorrow() {
        mayRenew = false;
        playOn("he", 1_900);
        play("", 400);
        playOn("he", 1);
        mayRenew = true;
        playOn("he", 5);
        assertEquals(0, left("he"));
        mayRenew = false;
        today--;
        playOn("he", 1);
        assertEquals("Setting the clock back earns nothing", 0, left("he"));
        today += 2;
        playOn("he", 2);
        assertTrue(left("he") > 29 * MINUTE);
    }

    @Test public void restartKeepsTheTimeUsed() {
        play("he", 601);
        String saved = time.save(now, 1_000_000);
        time = LanguageTime.restore(saved, 1_000_000 + 10 * MINUTE);
        now = 0;
        play("he", 1);
        assertEquals(20 * MINUTE, left("he"));
        // Interrupted for more than half an hour, the next turn starts fresh.
        time = LanguageTime.restore(saved, 1_000_000 + 31 * MINUTE);
        play("he", 1);
        assertEquals(30 * MINUTE, left("he"));
        // Not once the daily limit is used up, but tomorrow does.
        mayRenew = false;
        time = LanguageTime.restore(saved, 1_000_000 + 31 * MINUTE);
        play("he", 1);
        assertEquals(20 * MINUTE, left("he"));
        today++;
        play("he", 1);
        assertTrue(left("he") > 29 * MINUTE);
        assertEquals(30 * MINUTE, LanguageTime.restore("nonsense", 0).remaining("he", languages));
    }

    @Test public void premiumTimeAfterALanguageIsNotTimeAway() {
        play("he", 601);
        long wall = 1_000_000;
        String saved = "";
        for (int second = 0; second < 2_400; second++) {
            play(PREMIUM, 1);
            wall += 1_000;
            if (time.shouldSave()) saved = time.save(now, wall);
        }
        time = LanguageTime.restore(saved, wall + MINUTE);
        now = 0;
        play(PREMIUM, 1);
        assertEquals(20 * MINUTE, left("he"));
    }

    @Test public void turningOffAppDetectionIsNotABreak() {
        play("he", 601);
        for (int second = 0; second < 600; second++) time.suspend(now += 1_000);
        play("he", 1);
        assertEquals(20 * MINUTE, left("he"));
    }

    @Test public void messagesSayWhereThereIsTimeLeft() {
        LanguageMessage message = LanguageMessage.of(new LimitNotice(LimitNotice.Kind.LANGUAGE, 1, 0, 2 * MINUTE, 2 * MINUTE),
                LanguageMessage.PREMIUM, "", FreeLanguage.parseCodes("he,es"), false);
        assertEquals("You don’t have any time left for premium languages. Switch back to a video in Spanish or Hebrew, "
                + "or the phone will lock in 2 minutes.", message.spoken);
        assertEquals("No premium time left", message.title);
        message = LanguageMessage.of(new LimitNotice(LimitNotice.Kind.LANGUAGE, 1, 0, 45_000, 2 * MINUTE),
                LanguageMessage.PREMIUM, "Hebrew", FreeLanguage.parseCodes("es"), false);
        assertEquals("No Hebrew or premium time left", message.title);
        assertEquals("Switch to a video in Spanish.", message.hint);
        message = LanguageMessage.of(new LimitNotice(LimitNotice.Kind.LANGUAGE, 1, 0, 45_000, 2 * MINUTE),
                LanguageMessage.PREMIUM, "Hebrew", Collections.emptySet(), false);
        assertEquals("You don’t have any time left for Hebrew or premium languages. The phone will lock in 45 seconds.",
                message.spoken);
        message = LanguageMessage.of(new LimitNotice(LimitNotice.Kind.LANGUAGE, 1, 5 * MINUTE, 0, 2 * MINUTE),
                "Hebrew", "", FreeLanguage.parseCodes("es"), true);
        assertEquals("Hebrew time will be up in 5 minutes. After that, it will use premium time.", message.spoken);
        message = LanguageMessage.continues("Hebrew", 24 * MINUTE + 1_000);
        assertEquals("Hebrew time is used up. You can keep watching, but it now uses your premium time. "
                + "You have 25 minutes of premium time left.", message.spoken);
        assertEquals("Hebrew time is used up. Now using premium time.", message.hint);
        message = LanguageMessage.continues("Hebrew", -1);
        assertEquals("Hebrew time is used up. You can keep watching. It counts as premium time now.", message.spoken);
        message = LanguageMessage.of(new LimitNotice(LimitNotice.Kind.LANGUAGE, 1, 5 * MINUTE, 0, 2 * MINUTE),
                "Hebrew", "", Collections.emptySet(), false);
        assertEquals("Hebrew time will be up in 5 minutes. After that, it’s time to stop.", message.spoken);
    }
}
