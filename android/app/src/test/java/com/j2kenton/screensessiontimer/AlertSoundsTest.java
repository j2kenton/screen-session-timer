package com.j2kenton.screensessiontimer;

import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class AlertSoundsTest {
    @Test public void keyMomentsMatchesWindows() {
        assertFalse(AlertSounds.OFF.shouldPlay(ReminderKind.TIME_UP));
        assertFalse(AlertSounds.KEY_MOMENTS.shouldPlay(ReminderKind.TEN_MINUTES_LEFT));
        assertFalse(AlertSounds.KEY_MOMENTS.shouldPlay(ReminderKind.FIVE_MINUTES_LEFT));
        assertFalse(AlertSounds.KEY_MOMENTS.shouldPlay(ReminderKind.FIVE_MINUTES_OVER));
        assertFalse(AlertSounds.KEY_MOMENTS.shouldPlay(ReminderKind.ONE_MINUTE_LEFT));
        assertTrue(AlertSounds.KEY_MOMENTS.shouldPlay(ReminderKind.TIME_UP));
        assertTrue(AlertSounds.KEY_MOMENTS.shouldPlay(ReminderKind.FINAL_COUNTDOWN));
        assertTrue(AlertSounds.ALL_REMINDERS.shouldPlay(ReminderKind.FIVE_MINUTES_OVER));
        assertFalse(AlertSounds.ALL_REMINDERS.shouldPlay(ReminderKind.NONE));
        assertFalse(AlertSounds.ALL_REMINDERS.shouldPlay(null));
    }

    @Test public void storedSettingDefaultsToKeyMoments() {
        assertEquals(AlertSounds.KEY_MOMENTS, AlertSounds.parse(null));
        assertEquals(AlertSounds.KEY_MOMENTS, AlertSounds.parse("nonsense"));
        assertEquals(AlertSounds.OFF, AlertSounds.parse("OFF"));
        assertEquals(AlertSounds.ALL_REMINDERS, AlertSounds.parse("ALL_REMINDERS"));
    }

    @Test public void upgradedInstallsKeepChimingAtEveryReminder() {
        assertEquals(AlertSounds.KEY_MOMENTS, AlertSounds.initial(false));
        assertEquals(AlertSounds.ALL_REMINDERS, AlertSounds.initial(true));
    }

    @Test public void clicksFollowWindowsRules() {
        assertFalse(AlertSounds.OFF.clickOnHide());
        assertTrue(AlertSounds.KEY_MOMENTS.clickOnHide());
        assertFalse(AlertSounds.ALL_REMINDERS.clickOnMove(false));
        assertTrue(AlertSounds.ALL_REMINDERS.clickOnMove(true));
        assertFalse(AlertSounds.OFF.clickOnMove(true));
    }

    @Test public void limitWarningsClassifyLikeWindows() {
        long minute = TimerSession.MINUTE_MS;
        assertEquals(ReminderKind.TEN_MINUTES_LEFT, ReminderKind.forLimit(false, 10 * minute, 1));
        assertEquals(ReminderKind.FIVE_MINUTES_LEFT, ReminderKind.forLimit(false, 5 * minute, 2));
        assertEquals(ReminderKind.ONE_MINUTE_LEFT, ReminderKind.forLimit(false, minute, 3));
        assertEquals(ReminderKind.TIME_UP, ReminderKind.forLimit(true, 9 * minute, 3));
        assertEquals(ReminderKind.FIVE_MINUTES_OVER, ReminderKind.forLimit(true, 5 * minute, 4));
        assertEquals(ReminderKind.ONE_MINUTE_LEFT, ReminderKind.forLimit(true, minute, 5));
        assertEquals(ReminderKind.FINAL_COUNTDOWN, ReminderKind.forLimit(true, 10_000, 6));
    }

    @Test public void sessionRemindersCarryTheirKind() {
        TimerSession session = new TimerSession();
        session.arm(60, 10);
        session.update(true, 0);
        long minute = TimerSession.MINUTE_MS;
        assertEquals(ReminderKind.TEN_MINUTES_LEFT, session.takeReminder(50 * minute).kind);
        assertEquals(ReminderKind.FIVE_MINUTES_LEFT, session.takeReminder(55 * minute).kind);
        assertEquals(ReminderKind.TIME_UP, session.takeReminder(60 * minute).kind);
        assertEquals(ReminderKind.FIVE_MINUTES_OVER, session.takeReminder(65 * minute).kind);
        assertEquals(ReminderKind.ONE_MINUTE_LEFT, session.takeReminder(69 * minute).kind);
        assertEquals(ReminderKind.FINAL_COUNTDOWN, session.takeReminder(70 * minute - 10_000).kind);
    }
}
