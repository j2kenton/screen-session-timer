package com.j2kenton.screensessiontimer;

import java.time.LocalDateTime;
import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class TimerSessionTest {
    @Test public void manuallyEditedTurnStillLocksAndTheNextTurnUsesDefaults() {
        TimerSession session = new TimerSession();
        session.arm(60, 61);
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
        session.arm(60, 70);
        session.update(true, 1_000);
        session.applyLimits(30, 40, 61_000);
        assertEquals(29 * TimerSession.MINUTE_MS, session.remaining(61_000));
        assertEquals(39 * TimerSession.MINUTE_MS, session.lockRemaining(61_000));
        session.update(false, 121_000);
        session.applyLimits(1, 1, 250_000);
        assertEquals(0, session.lockRemaining(250_000));
        session.applyLimits(3, 4, 251_000);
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
        timer.arm(1, 1);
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
        timer.arm(1, 1);
        timer.update(true, 1_000);
        assertEquals(50_000, timer.nextUpdateIn(1_000));
        assertEquals(null, timer.takeReminder(50_999));
        assertEquals("The phone will lock in ten seconds.", timer.takeReminder(51_000));
        timer.update(false, 51_000);
        timer.update(true, 61_000);
        assertEquals(null, timer.takeReminder(61_000));
        assertEquals(10_000, timer.nextUpdateIn(61_000));
        assertEquals(0, timer.remaining(71_000));
    }

    @Test public void fiveMinuteBreakRefillsTheBudgetEvenWhenTheNextEventIsResume() {
        TimerSession timer = new TimerSession();
        timer.arm(1, 1);
        timer.update(true, 1_000);
        timer.update(false, 51_000);
        assertEquals(300_000, timer.nextUpdateIn(51_000));
        timer.update(true, 351_000);
        assertTrue(timer.isRunning());
        assertEquals(60_000, timer.remaining(351_000));
    }

    @Test public void stopDisarmsUntilExplicitlyArmedAgain() {
        TimerSession timer = new TimerSession();
        timer.update(true, 1_000);
        assertFalse(timer.isRunning());
        timer.arm(1, 1);
        timer.update(true, 2_000);
        timer.stop();
        timer.update(true, 90_000);
        assertFalse(timer.isArmed());
        assertFalse(timer.isRunning());
        assertEquals(60_000, timer.remaining(90_000));
    }

    @Test public void defaultSessionProvidesEveryReminderAndUsesTheHardLimit() {
        TimerSession timer = new TimerSession();
        timer.arm(60, 70);
        timer.update(true, 0);
        long minute = TimerSession.MINUTE_MS;
        assertEquals("Ten minutes until it’s time to stop.", timer.takeReminder(50 * minute));
        assertEquals("Five minutes until it’s time to stop.", timer.takeReminder(55 * minute));
        assertEquals("Time’s up. Time to stop.", timer.takeReminder(60 * minute));
        assertEquals(0, timer.remaining(60 * minute));
        assertEquals(10 * minute, timer.lockRemaining(60 * minute));
        assertEquals("The phone will lock in 5 minutes.", timer.takeReminder(65 * minute));
        assertEquals("The phone will lock in one minute.", timer.takeReminder(69 * minute));
        assertEquals("The phone will lock in ten seconds.", timer.takeReminder(70 * minute - 10_000));
        assertEquals(0, timer.lockRemaining(70 * minute));
    }

    @Test public void changingThisTurnPreservesTheGapAndBreakRestoresTheStartingLimits() {
        TimerSession timer = new TimerSession();
        timer.arm(20, 23);
        timer.update(true, 0);
        long minute = TimerSession.MINUTE_MS;
        timer.setRemaining(2, minute);
        assertEquals(2 * minute, timer.remaining(minute));
        assertEquals(5 * minute, timer.lockRemaining(minute));
        timer.update(false, 2 * minute);
        assertEquals(1 * minute, timer.remaining(3 * minute));
        timer.update(true, 7 * minute);
        assertEquals(20 * minute, timer.remaining(7 * minute));
        assertEquals(23 * minute, timer.lockRemaining(7 * minute));
    }
}
