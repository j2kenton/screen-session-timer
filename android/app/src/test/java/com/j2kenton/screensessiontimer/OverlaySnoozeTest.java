package com.j2kenton.screensessiontimer;

import org.junit.Test;

import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class OverlaySnoozeTest {
    @Test public void countdownReturnsAfterFiveMinutes() {
        OverlaySnooze snooze = new OverlaySnooze();
        snooze.start(1_000);
        assertTrue(snooze.isHidden(300_999));
        assertFalse(snooze.isHidden(301_000));
    }

    @Test public void restoringEndsSnoozeUntilAnotherSwipe() {
        OverlaySnooze snooze = new OverlaySnooze();
        snooze.start(1_000);
        snooze.restore();
        assertFalse(snooze.isHidden(2_000));
        snooze.start(3_000);
        assertTrue(snooze.isHidden(4_000));
    }
}
