package com.j2kenton.screensessiontimer;

import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.LocalTime;

final class BedtimeSchedule {
    final boolean enabled;
    final int start;
    final int end;
    final int bufferMinutes;

    BedtimeSchedule(boolean enabled, int start, int end) {
        this(enabled, start, end, DailyUsage.DEFAULT_BUFFER_MINUTES);
    }

    BedtimeSchedule(boolean enabled, int start, int end, int bufferMinutes) {
        this.enabled = enabled;
        this.start = start;
        this.end = end;
        this.bufferMinutes = Math.max(0, bufferMinutes);
    }

    boolean includes(LocalTime localTime) {
        if (!enabled || start == end) return false;
        int minute = localTime.getHour() * 60 + localTime.getMinute();
        return start < end ? minute >= start && minute < end : minute >= start || minute < end;
    }

    int window(LocalDateTime localTime) {
        if (!includes(localTime.toLocalTime())) return 0;
        LocalDate date = localTime.toLocalDate();
        if (start > end && localTime.getHour() * 60 + localTime.getMinute() < end) date = date.minusDays(1);
        return date.getYear() * 10000 + date.getMonthValue() * 100 + date.getDayOfMonth();
    }

    LocalDateTime upcomingStart(LocalDateTime localTime) {
        if (!enabled || start == end || includes(localTime.toLocalTime())) return null;
        LocalDateTime next = localTime.toLocalDate().atStartOfDay().plusMinutes(start);
        return next.isAfter(localTime) ? next : next.plusDays(1);
    }
}
