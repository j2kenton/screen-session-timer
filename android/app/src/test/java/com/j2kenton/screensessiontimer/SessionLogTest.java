package com.j2kenton.screensessiontimer;

import java.time.LocalDateTime;
import java.util.Arrays;
import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class SessionLogTest {
    private static final LocalDateTime NOW = LocalDateTime.of(2026, 12, 24, 17, 0);

    @Test public void trackedAppBecomesOneSessionLine() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 16:02:00 Tracked app started: Roblox\n"
                        + "2026-12-24 16:47:00 Tracked app stopped: Roblox\n", NOW);
        assertTrue(shown.contains("Today — Thu 24 Dec 2026"));
        assertTrue(shown.contains("Roblox  16:02–16:47  ·  45 min"));
        assertTrue(shown.contains("Counted 45 min  (Roblox 45 min)"));
    }

    @Test public void ongoingSessionShowsNowAndElapsed() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 16:30:00 Chrome playback: YouTube\n", NOW);
        assertTrue(shown.contains("YouTube  16:30–now  ·  30 min so far"));
    }

    @Test public void mostRecentFirstWithinTheDay() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 10:00:00 Tracked app started: Roblox\n"
                        + "2026-12-24 10:30:00 Tracked app stopped: Roblox\n"
                        + "2026-12-24 16:02:00 Tracked app started: YouTube\n"
                        + "2026-12-24 16:47:00 Tracked app stopped: YouTube\n", NOW);
        assertTrue(shown.indexOf("YouTube  16:02") < shown.indexOf("Roblox  10:00"));
    }

    @Test public void sessionCrossingMidnightSplitsByDay() {
        String shown = SessionLog.renderSessions(
                "2026-12-23 23:30:00 Tracked app started: Roblox\n"
                        + "2026-12-24 00:30:00 Tracked app stopped: Roblox\n", NOW);
        assertTrue(shown.contains("Today — Thu 24 Dec 2026"));
        assertTrue(shown.contains("Roblox  00:00–00:30  ·  30 min  ·  continued from yesterday"));
        assertTrue(shown.contains("Yesterday — Wed 23 Dec 2026"));
        assertTrue(shown.contains("Roblox  23:30–00:00  ·  30 min"));
    }

    @Test public void missingEndIsSaidPlainlyNotInvented() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 10:00:00 Tracked app started: Roblox\n"
                        + "2026-12-24 12:00:00 Timer service started (version 1)\n", NOW);
        assertTrue(shown.contains("Roblox  10:00–?  ·  end not recorded"));
        assertTrue(shown.contains("Counted 0 min · plus time with no recorded end"));
    }

    @Test public void sleepStopAndDisableEndSessionsAtThatMoment() {
        for (String event : new String[] { "Calling Windows sleep", "Windows going to sleep",
                "Windows shutting down", "Timer stopped", "Timer service stopped",
                "Disabled until you turn it back on", "Timer disabled by parent",
                "Usage access unavailable; tracking suspended" }) {
            String shown = SessionLog.renderSessions(
                    "2026-12-24 10:00:00 Roblox state: Playing\n"
                            + "2026-12-24 10:45:00 " + event + "\n"
                            + "2026-12-24 16:00:00 Windows locked\n"
                            + "2026-12-24 16:01:00 Timer started (version 1)\n", NOW);
            assertTrue(event, shown.contains("Roblox  10:00–10:45  ·  45 min"));
            assertTrue(event, shown.contains("Counted 45 min  ("));
        }
    }

    @Test public void playbackBehindTheLockScreenIsNotASession() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 10:00:00 Chrome playback: YouTube\n"
                        + "2026-12-24 10:20:00 Windows locked\n"
                        + "2026-12-24 10:30:00 Chrome playback stopped\n"
                        + "2026-12-24 10:30:05 Chrome playback: YouTube\n"
                        + "2026-12-24 12:00:00 Windows unlocked\n"
                        + "2026-12-24 12:00:01 Chrome playback: YouTube\n"
                        + "2026-12-24 12:10:00 Chrome playback stopped\n", NOW);
        assertTrue(shown.contains("YouTube  10:00–10:20  ·  20 min"));
        assertTrue(shown.contains("YouTube  12:00–12:10  ·  10 min"));
        assertTrue(shown.contains("Counted 30 min"));
    }

    @Test public void appAlreadyOpenAtRestartIsASession() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 16:00:00 Timer service started (version 1)\n"
                        + "2026-12-24 16:00:01 Tracked app already open: Roblox\n"
                        + "2026-12-24 16:30:01 Tracked app stopped: Roblox\n", NOW);
        assertTrue(shown.contains("Roblox  16:00–16:30  ·  30 min"));
    }

    @Test public void theOldestDayShownKeepsItsWholeTotal() {
        StringBuilder log = new StringBuilder();
        for (int i = 0; i < 230; i++) {
            int minute = i * 5;
            log.append(String.format(java.util.Locale.ROOT,
                    "2026-12-23 %02d:%02d:00 Tracked app started: Roblox\n"
                            + "2026-12-23 %02d:%02d:00 Tracked app stopped: Roblox\n",
                    minute / 60, minute % 60, (minute + 2) / 60, (minute + 2) % 60));
        }
        String shown = SessionLog.renderSessions(log.toString(), NOW);
        assertTrue(shown.contains("Counted 7 h 40 min"));
        assertTrue(shown.contains("Showing the most recent 200 sessions"));
    }

    @Test public void continuedSaysYesterdayOnlyUnderToday() {
        String shown = SessionLog.renderSessions(
                "2026-12-20 23:30:00 Tracked app started: Roblox\n"
                        + "2026-12-21 00:30:00 Tracked app stopped: Roblox\n", NOW);
        assertTrue(shown.contains("continued from the day before"));
        assertFalse(shown.contains("continued from yesterday"));
    }

    @Test public void overlappingCountedActivityCountsOnceInTheTotal() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 16:00:00 Roblox state: Playing\n"
                        + "2026-12-24 16:10:00 Chrome playback: YouTube\n"
                        + "2026-12-24 16:40:00 Chrome playback stopped\n"
                        + "2026-12-24 16:50:00 Roblox state: Home\n", NOW);
        assertTrue(shown.contains("Counted 50 min"));
        assertTrue(shown.contains("Roblox 50 min"));
        assertTrue(shown.contains("YouTube 30 min"));
    }

    @Test public void bonusLanguagesAreSeparateFromCounted() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 15:00:00 Free-language playback not counting: YouTube (he)\n"
                        + "2026-12-24 15:20:00 Free-language playback stopped\n"
                        + "2026-12-24 15:30:00 Bonus-language playback: YouTube (Spanish captions detected)\n"
                        + "2026-12-24 15:40:00 Bonus-language playback: YouTube (Hebrew title detected)\n"
                        + "2026-12-24 15:50:00 Bonus-language playback stopped\n", NOW);
        assertTrue(shown.contains("YouTube  15:00–15:20  ·  20 min  ·  Hebrew"));
        assertTrue(shown.contains("YouTube  15:30–15:40  ·  10 min  ·  Spanish"));
        assertTrue(shown.contains("Counted 0 min · Hebrew 30 min · Spanish 10 min"));
    }

    @Test public void briefInterruptionMergesAndBufferIsShown() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 16:00:00 Tracked app started: Roblox\n"
                        + "2026-12-24 16:30:00 Tracked app stopped: Roblox\n"
                        + "2026-12-24 16:31:00 Tracked app started: Roblox\n"
                        + "2026-12-24 16:45:00 Session buffer started — lock in 10:00\n"
                        + "2026-12-24 16:55:00 Tracked app stopped: Roblox\n", NOW);
        assertTrue(shown.contains("Roblox  16:00–16:55  ·  55 min"));
        assertTrue(shown.contains("buffer from 16:45"));
        assertEquals(1, shown.split("Roblox  16:").length - 1);
    }

    @Test public void lockAndScreenOffEndSessions() {
        String shown = SessionLog.renderSessions(
                "2026-12-24 16:00:00 Roblox state: Playing\n"
                        + "2026-12-24 16:20:00 Windows locked\n"
                        + "2026-12-24 16:25:00 Windows unlocked\n"
                        + "2026-12-24 16:25:00 Roblox state: Playing\n"
                        + "2026-12-24 16:40:00 Screen off\n", NOW);
        assertTrue(shown.contains("Roblox  16:25–16:40  ·  15 min"));
        assertTrue(shown.contains("Roblox  16:00–16:20  ·  20 min"));
    }

    @Test public void emptyLogHasFriendlyEmptyState() {
        assertTrue(SessionLog.renderSessions("", NOW).contains("No sessions recorded yet."));
        assertEquals("No log entries yet.", SessionLog.renderRaw(""));
    }

    @Test public void rawLogIsNewestFirstUnderDateHeadings() {
        String shown = SessionLog.renderRaw(
                "10:00:00 undated old line\n"
                        + "2026-12-23 09:00:00 yesterday event\n"
                        + "2026-12-24 16:02:00 today event\n");
        assertTrue(shown.startsWith("Newest first."));
        assertTrue(shown.indexOf("Thu 24 Dec 2026") < shown.indexOf("16:02:00 today event"));
        assertTrue(shown.indexOf("today event") < shown.indexOf("yesterday event"));
        assertTrue(shown.contains("Earlier entries (no date was recorded"));
        assertTrue(shown.indexOf("yesterday event") < shown.indexOf("undated old line"));
        assertFalse(shown.contains("2026-12-24 16:02"));
    }

    @Test public void clockMovingBackwardsDoesNotMakeNegativeSessions() {
        java.util.List<SessionLog.Entry> entries = SessionLog.parse(Arrays.asList(
                "2026-12-24 16:00:00 Tracked app started: Roblox",
                "2026-12-24 15:00:00 Tracked app stopped: Roblox"));
        assertEquals(1, entries.size());
        assertEquals(entries.get(0).start, entries.get(0).end);
    }
}
