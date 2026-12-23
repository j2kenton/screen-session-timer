package com.j2kenton.screensessiontimer;

import java.time.LocalDateTime;
import java.util.Collections;
import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class TimerSessionTest {
    @Test public void manuallyEditedTurnStillLocksAndTheNextTurnUsesDefaults() {
        TimerSession session = new TimerSession();
        session.arm(60, 1);
        session.update(true, 1_000);
        session.update(false, 31_000);
        session.setRemaining(0, 45_000);
        session.update(true, 51_000);
        assertEquals(0, session.remaining(51_000));
        assertEquals(1_000, session.lockRemaining(110_000));
        assertEquals(0, session.lockRemaining(111_000));
        session.update(false, 111_000);
        session.update(true, 111_000 + TimerSession.BREAK_MS);
        assertEquals(60 * TimerSession.MINUTE_MS, session.remaining(111_000 + TimerSession.BREAK_MS));
    }

    @Test public void editedLimitsApplyWhilePlayingAndPaused() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        session.update(true, 1_000);
        session.applyLimits(30, 10, 61_000);
        assertEquals(29 * TimerSession.MINUTE_MS, session.remaining(61_000));
        assertEquals(39 * TimerSession.MINUTE_MS, session.lockRemaining(61_000));
        session.update(false, 121_000);
        session.applyLimits(1, 0, 250_000);
        assertEquals(0, session.lockRemaining(250_000));
        session.applyLimits(3, 1, 251_000);
        assertEquals(TimerSession.MINUTE_MS, session.remaining(251_000));
        assertEquals(2 * TimerSession.MINUTE_MS, session.lockRemaining(251_000));
    }

    @Test public void onlyAnAcceptedSecureLockFollowedByUnlockRenewsTheTurn() {
        SessionCutoff cutoff = new SessionCutoff();
        cutoff.start(1_000);
        cutoff.lockRequested(1_000, false);
        assertFalse(cutoff.observe(2_000, false, true, true));
        assertFalse(cutoff.observe(3_000, true, true, false));
        assertEquals(TimerSession.MINUTE_MS, cutoff.remaining(3_000));
        cutoff.lockRequested(63_000, true);
        assertFalse(cutoff.observe(64_000, false, false, false));
        assertFalse(cutoff.observe(65_000, true, false, false));
        cutoff.lockRequested(125_000, true);
        assertFalse(cutoff.observe(126_000, true, true, false));
        assertFalse(cutoff.observe(127_000, false, true, true));
        assertTrue(cutoff.observe(128_000, true, true, false));
        cutoff.clear();
        assertFalse(cutoff.observe(129_000, true, true, false));
    }

    @Test public void remoteStopExpiresTheTurnIncludingBufferAndPersistsAsCutoff() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        session.update(true, 0);
        session.expire(10 * TimerSession.MINUTE_MS);
        assertEquals(0, session.remaining(10 * TimerSession.MINUTE_MS));
        assertEquals(0, session.lockRemaining(10 * TimerSession.MINUTE_MS));
        assertFalse(session.isRunning());
        PersistedSession saved = PersistedSession.of(session, true,
                10 * TimerSession.MINUTE_MS, 1_000_000, 3);
        TimerSession restored = new TimerSession();
        assertTrue(saved.restore(restored, 2_000_000, 900_000, 3));
        assertEquals(0, restored.lockRemaining(900_000));
    }

    @Test public void parentStopHoldsTheUsedUpTurnForAFullBreak() {
        long until = 1_000 + TimerSession.BREAK_MS;
        assertTrue(SessionCutoff.stopHoldsTurn(until, 1_000));
        assertTrue(SessionCutoff.stopHoldsTurn(until, until - 1));
        assertFalse(SessionCutoff.stopHoldsTurn(until, until));
        assertFalse(SessionCutoff.stopHoldsTurn(0, 1_000));
    }

    @Test public void pauseOfTenMinutesKeepsTheTurnAndHalfAnHourStartsAFreshOne() {
        long minute = TimerSession.MINUTE_MS;
        assertEquals(30 * minute, TimerSession.BREAK_MS);
        // An hour's turn from 1:00, paused at 1:20, back at 1:30: ends at 2:10.
        TimerSession session = new TimerSession();
        session.arm(60, 0);
        session.update(true, 0);
        session.update(false, 20 * minute);
        session.update(true, 30 * minute);
        assertEquals(40 * minute, session.remaining(30 * minute));
        assertEquals(minute, session.remaining(69 * minute));
        assertEquals(0, session.lockRemaining(70 * minute));
        // Away for half an hour or more: a fresh turn.
        TimerSession away = new TimerSession();
        away.arm(60, 0);
        away.update(true, 0);
        away.update(false, 20 * minute);
        away.update(true, 50 * minute);
        assertEquals(60 * minute, away.remaining(50 * minute));
    }

    @Test public void remoteStopCutoffWaitsForItsNotice() {
        SessionCutoff cutoff = new SessionCutoff();
        cutoff.start(1_000, 3_000);
        assertTrue(cutoff.pending());
        assertEquals(3_000, cutoff.remaining(1_000));
        assertEquals(0, cutoff.remaining(4_000));
    }

    @Test public void dailyUsagePersistsGraceAndRollsOverAtMidnight() {
        LocalDateTime evening = LocalDateTime.of(2025, 1, 1, 22, 0);
        long initialWall = 10_000_000;
        DailyUsage usage = new DailyUsage(evening.toLocalDate().toEpochDay(), 59_000, 0);
        assertEquals(1_000, usage.update(true, evening, initialWall, 10_000, 1).remaining);
        LimitNotice reached = usage.update(true, evening.plusSeconds(1), initialWall + 1_000, 11_000, 1);
        assertTrue(reached.grace);
        assertEquals(600_000, reached.remaining);
        assertTrue(usage.shouldSave());
        assertEquals(null, usage.update(false, evening.plusSeconds(2), initialWall + 2_000, 12_000, 1));
        usage = new DailyUsage(usage.day, usage.used, usage.deadline);
        LimitNotice resumed = usage.update(true, evening.plusSeconds(361), initialWall + 361_000, 13_000, 1);
        assertEquals(240_000, resumed.remaining);
        LimitNotice expired = usage.update(true, evening.plusMinutes(12), initialWall + 720_000, 14_000, 1);
        LimitNotice bedtime = new LimitNotice(LimitNotice.Kind.BEDTIME, 1, 0, 20_000);
        LimitNotice session = new LimitNotice(LimitNotice.Kind.SESSION, 1, 30_000, 500_000);
        assertEquals(LimitNotice.Kind.DAILY, LimitNotice.earlier(LimitNotice.earlier(session, bedtime), expired).kind);
        assertEquals(LimitNotice.Kind.BEDTIME, LimitNotice.earlier(session, bedtime).kind);
        assertEquals(LimitNotice.Kind.SESSION, LimitNotice.earlier(session, reached).kind);
        LocalDateTime midnight = evening.toLocalDate().plusDays(1).atStartOfDay();
        assertTrue(usage.update(true, midnight.minusNanos(500_000_000), initialWall + 7_199_500, 19_000, 1).grace);
        LimitNotice next = usage.update(true, midnight.plusNanos(500_000_000), initialWall + 7_200_500, 20_000, 1);
        assertFalse(next.grace);
        assertEquals(500, usage.used);
        assertEquals(59_500, next.remaining);
    }

    @Test public void bedtimeUsesTheStartDateAcrossMidnight() {
        LocalDateTime night = LocalDateTime.of(2025, 1, 1, 22, 0);
        BedtimeSchedule schedule = new BedtimeSchedule(true, 22 * 60, 7 * 60);
        assertEquals(0, new BedtimeSchedule(false, schedule.start, schedule.end).window(night));
        assertEquals(0, schedule.window(night.minusMinutes(1)));
        assertEquals(20250101, schedule.window(night));
        assertEquals(20250101, schedule.window(night.plusHours(2)));
        assertEquals(0, schedule.window(night.plusHours(9)));
        assertEquals(20250102, schedule.window(night.plusDays(1)));
        assertEquals(20250101, new BedtimeSchedule(true, 12 * 60, 15 * 60).window(night.minusHours(9)));
        assertEquals(night, schedule.upcomingStart(night.minusMinutes(10)));
        assertEquals(null, schedule.upcomingStart(night.plusHours(2)));
        assertEquals(night.plusDays(1), schedule.upcomingStart(night.plusHours(9)));
    }

    @Test public void disableUsesAnAbsoluteExpiryOrWaitsForManualEnable() {
        long now = 1_000;
        long until = now + 3_600_000;
        assertFalse(TimerPreferences.isDisabled(0, now));
        assertTrue(TimerPreferences.isDisabled(until, until - 1));
        assertFalse(TimerPreferences.isDisabled(until, until));
        assertTrue(TimerPreferences.isDisabled(TimerPreferences.UNTIL_ENABLED, Long.MAX_VALUE));
    }

    @Test public void pausesAndResumesOneBudgetAcrossApps() {
        TimerSession timer = new TimerSession();
        timer.arm(1, 0);
        timer.update(true, 1_000);
        timer.update(true, 6_000);
        timer.update(false, 21_000);
        assertFalse(timer.isRunning());
        assertEquals(40_000, timer.remaining(31_000));
        timer.update(true, 41_000);
        assertEquals(30_000, timer.remaining(51_000));
    }

    @Test public void warningFiresOnceBeforeCutoff() {
        TimerSession timer = new TimerSession();
        timer.arm(1, 0);
        timer.update(true, 1_000);
        assertEquals(50_000, timer.nextUpdateIn(1_000));
        assertEquals(null, message(timer.takeReminder(50_999)));
        assertEquals("The phone will lock in ten seconds.", message(timer.takeReminder(51_000)));
        timer.update(false, 51_000);
        timer.update(true, 61_000);
        assertEquals(null, message(timer.takeReminder(61_000)));
        assertEquals(10_000, timer.nextUpdateIn(61_000));
        assertEquals(0, timer.remaining(71_000));
    }

    @Test public void fullBreakRefillsTheBudgetEvenWhenTheNextEventIsResume() {
        TimerSession timer = new TimerSession();
        timer.arm(1, 0);
        timer.update(true, 1_000);
        timer.update(false, 51_000);
        assertEquals(TimerSession.BREAK_MS, timer.nextUpdateIn(51_000));
        timer.update(true, 51_000 + TimerSession.BREAK_MS);
        assertTrue(timer.isRunning());
        assertEquals(60_000, timer.remaining(51_000 + TimerSession.BREAK_MS));
    }

    @Test public void stopDisarmsUntilExplicitlyArmedAgain() {
        TimerSession timer = new TimerSession();
        timer.update(true, 1_000);
        assertFalse(timer.isRunning());
        timer.arm(1, 0);
        timer.update(true, 2_000);
        timer.stop();
        timer.update(true, 90_000);
        assertFalse(timer.isArmed());
        assertFalse(timer.isRunning());
        assertEquals(60_000, timer.remaining(90_000));
    }

    @Test public void defaultSessionProvidesEveryReminderAndUsesTheHardLimit() {
        TimerSession timer = new TimerSession();
        timer.arm(60, 10);
        timer.update(true, 0);
        long minute = TimerSession.MINUTE_MS;
        assertEquals("Ten minutes until it’s time to stop. Then a 10 minute buffer.", message(timer.takeReminder(50 * minute)));
        assertEquals("Five minutes until it’s time to stop. Then a 10 minute buffer.", message(timer.takeReminder(55 * minute)));
        assertEquals("Time’s up. Buffer time — the phone will lock in 10 minutes.", message(timer.takeReminder(60 * minute)));
        assertEquals(0, timer.remaining(60 * minute));
        assertEquals(10 * minute, timer.lockRemaining(60 * minute));
        assertEquals("Buffer time. The phone will lock in 5 minutes.", message(timer.takeReminder(65 * minute)));
        assertEquals("Buffer time. The phone will lock in one minute.", message(timer.takeReminder(69 * minute)));
        assertEquals("The phone will lock in ten seconds.", message(timer.takeReminder(70 * minute - 10_000)));
        assertEquals(0, timer.lockRemaining(70 * minute));
    }

    @Test public void changingThisTurnPreservesTheGapAndBreakRestoresTheStartingLimits() {
        TimerSession timer = new TimerSession();
        timer.arm(20, 3);
        timer.update(true, 0);
        long minute = TimerSession.MINUTE_MS;
        timer.setRemaining(2, minute);
        assertEquals(2 * minute, timer.remaining(minute));
        assertEquals(5 * minute, timer.lockRemaining(minute));
        timer.update(false, 2 * minute);
        assertEquals(1 * minute, timer.remaining(3 * minute));
        timer.update(true, 2 * minute + TimerSession.BREAK_MS);
        assertEquals(20 * minute, timer.remaining(2 * minute + TimerSession.BREAK_MS));
        assertEquals(23 * minute, timer.lockRemaining(2 * minute + TimerSession.BREAK_MS));
    }

    @Test public void persistedRunningTurnCountsDowntimeAndIgnoresClockChanges() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        session.update(true, 1_000);
        PersistedSession saved = PersistedSession.of(session, false, 61_000, 1_000_000, 3);
        TimerSession restored = new TimerSession();
        // Same boot, wall clock moved back an hour: monotonic downtime still counts.
        assertFalse(saved.restore(restored, 1_000_000 - 3_600_000, 121_000, 3));
        assertTrue(restored.isArmed());
        assertFalse(restored.isRunning());
        assertEquals(58 * TimerSession.MINUTE_MS, restored.remaining(121_000));
        restored.update(true, 121_000);
        assertEquals(57 * TimerSession.MINUTE_MS, restored.remaining(181_000));
    }

    @Test public void persistedPausedTurnGetsNoBreakCreditForDowntime() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        session.update(true, 0);
        session.update(false, 60_000);
        PersistedSession saved = PersistedSession.of(session, false, 60_000, 1_000_000, 3);
        TimerSession restored = new TimerSession();
        long restoredAt = 60_000 + 10 * TimerSession.MINUTE_MS;
        assertFalse(saved.restore(restored, 1_000_000 + 600_000, restoredAt, 3));
        assertEquals(59 * TimerSession.MINUTE_MS, restored.remaining(restoredAt));
        assertFalse(restored.breakFinished(restoredAt + TimerSession.BREAK_MS - 1));
        assertTrue(restored.breakFinished(restoredAt + TimerSession.BREAK_MS));
    }

    @Test public void persistedCutoffAndOverrunRestoreAsCutoff() {
        TimerSession session = new TimerSession();
        session.arm(1, 0);
        session.update(true, 0);
        PersistedSession cutoff = PersistedSession.of(session, true, 60_000, 1_000_000, 3);
        TimerSession restored = new TimerSession();
        assertTrue(cutoff.restore(restored, 2_000_000, 900_000, 3));
        assertEquals(0, restored.remaining(900_000));
        assertEquals(0, restored.lockRemaining(900_000));

        PersistedSession overrun = PersistedSession.of(session, false, 30_000, 1_000_000, 3);
        // Rebooted (boot count changed) and the wall clock shows an hour down.
        assertTrue(overrun.restore(restored, 1_000_000 + 3_600_000, 5_000, 4));
        assertEquals(0, restored.lockRemaining(5_000));
        // A wall clock moved backwards across a reboot never credits time back.
        assertFalse(overrun.restore(restored, 500_000, 5_000, 4));
        assertEquals(30_000, restored.remaining(5_000));
    }

    @Test public void persistedWaitingTurnStaysWaiting() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        PersistedSession saved = PersistedSession.of(session, false, 0, 1_000_000, 3);
        TimerSession restored = new TimerSession();
        assertFalse(saved.restore(restored, 2_000_000, 900_000, 3));
        assertFalse(restored.isPaused());
        assertEquals(60 * TimerSession.MINUTE_MS, restored.remaining(900_000));
        restored.update(true, 900_000);
        assertTrue(restored.isRunning());
    }

    @Test public void suspendHoldsTheBreakWithoutLosingElapsedTime() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        session.update(true, 0);
        session.suspend(60_000);
        session.suspend(120_000);
        assertFalse(session.isRunning());
        assertEquals(59 * TimerSession.MINUTE_MS, session.remaining(120_000));
        assertFalse(session.breakFinished(120_000 + TimerSession.BREAK_MS - 1));
    }

    @Test public void visibleAppsKeepSplitScreenAndPictureInPicture() {
        VisibleApps visible = new VisibleApps();
        visible.resumed("com.example.game", "GameActivity");
        visible.resumed("com.example.chat", "ChatActivity");
        assertTrue(visible.packages().contains("com.example.game"));
        assertTrue(visible.packages().contains("com.example.chat"));
        visible.paused("com.example.game", "GameActivity");
        assertFalse(visible.packages().contains("com.example.game"));
        assertTrue(visible.packages().contains("com.example.chat"));

        // Picture-in-picture: paused, but its window is still on screen.
        visible.windowShown(7, "com.example.video");
        assertTrue(visible.packages().contains("com.example.video"));
        visible.windowRemoved(7);
        assertFalse(visible.packages().contains("com.example.video"));

        // A missed removal is pruned against the windows Android still reports.
        visible.windowShown(1, "com.example.game");
        visible.windowShown(2, "com.example.video");
        visible.retainWindows(Collections.singleton(2));
        assertFalse(visible.packages().contains("com.example.game"));
        assertTrue(visible.packages().contains("com.example.video"));
        visible.clearWindows();
        assertFalse(visible.packages().contains("com.example.video"));
    }

    @Test public void dailyUsageDoesNotResetWhenTheDateMovesBackwards() {
        LocalDateTime january2 = LocalDateTime.of(2025, 1, 2, 22, 0);
        DailyUsage usage = new DailyUsage(january2.toLocalDate().toEpochDay(), 50 * 60_000, 0);
        LimitNotice notice = usage.update(true, january2.minusDays(1), 1_000_000, 10_000, 60);
        assertEquals(january2.toLocalDate().toEpochDay(), usage.day);
        assertEquals(50 * 60_000, usage.used);
        assertFalse(notice.grace);
        assertEquals(10 * 60_000, notice.remaining);
    }

    @Test public void graceDeadlinesAreClampedAndShiftWithClockChanges() {
        assertEquals(0, DailyUsage.clampGraceDeadline(0, 1_000_000, 600_000));
        assertEquals(900_000, DailyUsage.clampGraceDeadline(900_000, 1_000_000, 600_000));
        assertEquals(1_600_000, DailyUsage.clampGraceDeadline(9_000_000, 1_000_000, 600_000));

        LocalDateTime evening = LocalDateTime.of(2025, 1, 1, 22, 0);
        long wall = 10_000_000;
        DailyUsage usage = new DailyUsage(evening.toLocalDate().toEpochDay(), 60 * 60_000, wall + 3_600_000);
        LimitNotice notice = usage.update(true, evening, wall, 10_000, 60);
        assertTrue(notice.grace);
        assertEquals(600_000, notice.remaining);
        assertEquals(wall + 600_000, usage.deadline);
        assertTrue(usage.shouldSave());

        // A detected clock jump shifts the day and deadline instead of resetting.
        usage.adjustClockChange(86_400_000, 1);
        assertEquals(evening.toLocalDate().toEpochDay() + 1, usage.day);
        assertEquals(wall + 600_000 + 86_400_000, usage.deadline);
        LimitNotice nextDay = usage.update(true, evening.plusDays(1), wall + 86_400_000, 10_000, 60);
        assertTrue(nextDay.grace);
        assertEquals(60 * 60_000, usage.used);
    }

    @Test public void legacyLockTimeMigratesToBufferAndChangingSessionKeepsIt() {
        assertEquals(10, TimerPreferences.bufferFromLegacy(60, 70));
        assertEquals(0, TimerPreferences.bufferFromLegacy(60, 60));
        assertEquals(0, TimerPreferences.bufferFromLegacy(70, 60));
        TimerSession timer = new TimerSession();
        timer.arm(30, TimerPreferences.bufferFromLegacy(60, 70));
        timer.update(true, 0);
        assertEquals(30 * TimerSession.MINUTE_MS, timer.remaining(0));
        assertEquals(40 * TimerSession.MINUTE_MS, timer.lockRemaining(0));
    }

    @Test public void zeroBufferWarningsSayThereIsNoBuffer() {
        TimerSession timer = new TimerSession();
        timer.arm(60, 0);
        timer.update(true, 0);
        long minute = TimerSession.MINUTE_MS;
        assertEquals("Ten minutes until it’s time to stop. No buffer — the phone will lock at zero.",
                message(timer.takeReminder(50 * minute)));
        assertEquals("Five minutes until it’s time to stop. No buffer — the phone will lock at zero.",
                message(timer.takeReminder(55 * minute)));
        assertEquals("One minute until it’s time to stop. No buffer — the phone will lock at zero.",
                message(timer.takeReminder(59 * minute)));
        assertEquals("The phone will lock in ten seconds.", message(timer.takeReminder(60 * minute - 10_000)));
        assertEquals(0, timer.lockRemaining(60 * minute));
    }

    @Test public void dailyAndBedtimeBuffersAreSeparateAndZeroLocksAtTheLimit() {
        LocalDateTime evening = LocalDateTime.of(2025, 1, 1, 22, 0);
        long wall = 10_000_000;
        DailyUsage zero = new DailyUsage(evening.toLocalDate().toEpochDay(), 60_000, 0);
        LimitNotice locked = zero.update(true, evening, wall, 10_000, 1, 0);
        assertTrue(locked.grace);
        assertEquals(0, locked.remaining);
        assertEquals(0, locked.buffer);

        DailyUsage custom = new DailyUsage(evening.toLocalDate().toEpochDay(), 60_000, 0);
        LimitNotice buffered = custom.update(true, evening, wall, 10_000, 1, 3);
        assertEquals(180_000, buffered.remaining);
        assertEquals(180_000, buffered.buffer);
        assertEquals(wall + 180_000, custom.deadline);
        assertEquals(wall + 180_000, DailyUsage.clampGraceDeadline(wall + 3_600_000, wall, 180_000));

        assertEquals(10, new BedtimeSchedule(true, 22 * 60, 7 * 60).bufferMinutes);
        assertEquals(0, new BedtimeSchedule(true, 22 * 60, 7 * 60, 0).bufferMinutes);
        assertEquals(25, new BedtimeSchedule(true, 22 * 60, 7 * 60, 25).bufferMinutes);
    }

    @Test public void overlayAttachRetryBacksOff() {
        assertEquals(1_000, CountdownOverlay.attachRetryDelayMs(1));
        assertEquals(2_000, CountdownOverlay.attachRetryDelayMs(2));
        assertEquals(30_000, CountdownOverlay.attachRetryDelayMs(20));
    }

    @Test public void warningLevelRisesAcrossTheLimit() {
        long minute = TimerSession.MINUTE_MS;
        assertEquals(1, new LimitNotice(LimitNotice.Kind.DAILY, 1, 10 * minute, 0, 0).warningLevel());
        assertEquals(2, new LimitNotice(LimitNotice.Kind.DAILY, 1, 5 * minute, 0, 0).warningLevel());
        assertEquals(3, new LimitNotice(LimitNotice.Kind.DAILY, 1, minute, 0, 0).warningLevel());
        assertEquals(7, new LimitNotice(LimitNotice.Kind.DAILY, 1, 0, 0, 0).warningLevel());
        assertEquals(4, new LimitNotice(LimitNotice.Kind.BEDTIME, 1, 0, 10 * minute, 10 * minute).warningLevel());
    }

    private static String message(TimerSession.Reminder reminder) {
        return reminder == null ? null : reminder.message;
    }
}
