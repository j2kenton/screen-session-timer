package com.j2kenton.screensessiontimer;

import java.time.LocalDate;
import java.time.LocalDateTime;
import java.util.Arrays;
import java.util.List;
import org.junit.Test;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertFalse;
import static org.junit.Assert.assertTrue;

public final class UsageLogTest {
    @Test public void linesCarryDateAndTimeAndStayOnePerEvent() {
        assertEquals("2026-12-23 19:48:05 Session started",
                UsageLog.format(LocalDateTime.of(2026, 12, 23, 19, 48, 5), "Session started"));
        assertFalse(UsageLog.format(LocalDateTime.of(2026, 12, 23, 0, 0), "one\ntwo").contains("\n"));
    }

    @Test public void rotationOnlyPastTheSizeCap() {
        assertFalse(UsageLog.shouldRotate(0, (int) UsageLog.MAX_BYTES + 1));
        assertFalse(UsageLog.shouldRotate(100, 100));
        assertTrue(UsageLog.shouldRotate(UsageLog.MAX_BYTES, 1));
    }

    @Test public void retentionDropsOldDatedLinesAndKeepsUndatedOnes() {
        List<String> kept = UsageLog.withinRetention(Arrays.asList(
                "2026-01-01 10:00:00 old", "2026-12-23 10:00:00 recent", "10:00:00 undated"),
                LocalDate.of(2026, 12, 23));
        assertEquals(2, kept.size());
        assertTrue(kept.get(0).contains("recent"));
        assertTrue(kept.get(1).contains("undated"));
    }

    @Test public void viewerKeepsTheNewestWholeLines() {
        assertEquals("short", UsageLog.recent("short", 100));
        assertEquals("line three\n", UsageLog.recent("line one\nline two\nline three\n", 15));
    }

    @Test public void expiredLinesAreDroppedFromEveryFile() throws java.io.IOException {
        java.io.File dir = java.nio.file.Files.createTempDirectory("usage-log").toFile();
        java.io.File current = new java.io.File(dir, "usage.log");
        java.io.File older = new java.io.File(dir, "usage.log.1");
        java.nio.file.Files.write(older.toPath(), "2026-01-01 10:00:00 old\n".getBytes(java.nio.charset.StandardCharsets.UTF_8));
        java.nio.file.Files.write(current.toPath(),
                "2026-01-02 10:00:00 old too\n2026-12-23 10:00:00 recent\n".getBytes(java.nio.charset.StandardCharsets.UTF_8));
        UsageLog.trimExpired(current, LocalDate.of(2026, 12, 23));
        assertFalse(older.exists());
        assertEquals(Arrays.asList("2026-12-23 10:00:00 recent"), java.nio.file.Files.readAllLines(current.toPath()));
    }
}
