package com.j2kenton.screensessiontimer;

import java.time.LocalDateTime;
import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class TimerSessionTest {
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
