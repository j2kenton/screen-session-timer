package com.j2kenton.screensessiontimer;

import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class TimerSessionTest {
    @Test public void pausesAndResumesOneBudgetAcrossApps() {
        TimerSession timer = new TimerSession();
        timer.arm();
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
        timer.arm();
        timer.update(true, 1_000);
        assertEquals(50_000, timer.nextUpdateIn(1_000));
        assertFalse(timer.takeWarning(50_999));
        assertTrue(timer.takeWarning(51_000));
        timer.update(false, 51_000);
        timer.update(true, 61_000);
        assertFalse(timer.takeWarning(61_000));
        assertEquals(10_000, timer.nextUpdateIn(61_000));
        assertEquals(0, timer.remaining(71_000));
    }

    @Test public void fiveMinuteBreakRefillsTheBudgetEvenWhenTheNextEventIsResume() {
        TimerSession timer = new TimerSession();
        timer.arm();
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
        timer.arm();
        timer.update(true, 2_000);
        timer.stop();
        timer.update(true, 90_000);
        assertFalse(timer.isArmed());
        assertFalse(timer.isRunning());
        assertEquals(60_000, timer.remaining(90_000));
    }
}
