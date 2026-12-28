package com.j2kenton.screensessiontimer;

import java.time.Duration;
import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.TreeSet;

/**
 * Turns the raw usage-log transitions into the parent-facing Sessions view:
 * "Roblox 16:02-16:47 - 45 min", grouped by day, most recent first. The raw
 * log stays available beside it. Only app/service names are ever shown, the
 * same names the log already records; never titles, URLs or content.
 * Windows mirrors this in SessionLog.cs; keep the wording in step.
 */
final class SessionLog {
    static final class Entry {
        String app;
        LocalDateTime start;
        LocalDateTime end;      // null while ongoing, or when end is missing
        boolean endMissing;     // timer stopped/crashed before an end was logged
        // The bonus language it was in, which has its own time; null for
        // premium (games and every other video).
        String language;
        LocalDateTime bufferFrom;
        boolean ongoing() { return end == null && !endMissing; }
    }

    private static final int MERGE_GAP_SECONDS = 90;
    private static final int MAX_SESSIONS_SHOWN = 200;
    private static final DateTimeFormatter STAMP =
            DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss");
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("HH:mm");
    private static final DateTimeFormatter DAY =
            DateTimeFormatter.ofPattern("EEE d MMM yyyy", Locale.ENGLISH);

    private SessionLog() { }

    static List<Entry> parse(List<String> lines) {
        List<Entry> done = new ArrayList<>();
        Map<String, Entry> open = new LinkedHashMap<>();
        boolean locked = false;
        for (String line : lines) {
            LocalDateTime when = parseStamp(line);
            if (when == null || line.length() < 20) continue;
            String message = line.substring(20).trim();
            // A video left playing behind the lock screen does not count, so
            // it is not a session; the timer logs it again at the unlock.
            if (message.equals("Windows locked")) locked = true;
            else if (message.equals("Windows unlocked") || message.startsWith("Timer started")) locked = false;
            else if (locked && (message.equals("Roblox state: Playing") || message.startsWith("Chrome playback: ")
                    || message.startsWith(BONUS_STARTED) || message.startsWith(FREE_STARTED))) continue;
            if (message.equals("Roblox state: Playing")) start(open, "Roblox", when, null);
            else if (message.startsWith("Roblox state:")) end(open, done, "Roblox", when);
            else if (message.startsWith("Chrome playback: ")) {
                String app = message.substring("Chrome playback: ".length()).trim();
                endCountedChrome(open, done, when);
                start(open, app, when, null);
            }
            else if (message.equals("Chrome playback stopped")) endCountedChrome(open, done, when);
            else if (message.startsWith(BONUS_STARTED) || message.startsWith(FREE_STARTED)) {
                String rest = message.substring((message.startsWith(BONUS_STARTED)
                        ? BONUS_STARTED : FREE_STARTED).length());
                int bracket = rest.lastIndexOf(" (");
                String app = (bracket > 0 ? rest.substring(0, bracket) : rest).trim();
                endBonus(open, done, when);
                start(open, app, when, languageName(bracket > 0
                        ? rest.substring(bracket + 2).replaceAll("\\)$", "") : ""));
            }
            else if (message.equals("Bonus-language playback stopped")
                    || message.equals("Free-language playback stopped")) endBonus(open, done, when);
            else if (message.startsWith("Tracked app started: "))
                start(open, message.substring("Tracked app started: ".length()).trim(), when, null);
            else if (message.startsWith("Tracked app already open: "))
                start(open, message.substring("Tracked app already open: ".length()).trim(), when, null);
            else if (message.startsWith("Tracked app stopped: "))
                end(open, done, message.substring("Tracked app stopped: ".length()).trim(), when);
            else if (message.startsWith("Session buffer started")) {
                for (Entry entry : open.values())
                    if (entry.language == null && entry.bufferFrom == null) entry.bufferFrom = when;
            }
            else if (message.equals("Windows locked") || message.equals("Screen off")
                    || message.equals("Session sleep cutoff reached")
                    || message.equals("Calling Windows sleep") || message.equals("Windows going to sleep")
                    || message.equals("Windows shutting down")
                    || message.startsWith("Locking the phone")
                    // Nothing is watched while the timer is disabled or stopped,
                    // so what was playing is known only up to that moment.
                    || message.startsWith("Disabled until") || message.equals("Timer disabled by parent")
                    || message.startsWith("Usage access unavailable")
                    || message.equals("Timer stopped") || message.equals("Timer service stopped"))
                endAll(open, done, when, false);
            else if (message.startsWith("Timer started") || message.startsWith("Timer service started")
                    || message.startsWith("Previous run did not shut down cleanly"))
                // Anything still open ended some time before this; say so
                // rather than inventing an end time.
                endAll(open, done, when, true);
        }
        done.addAll(open.values());
        done.sort(Comparator.comparing(entry -> entry.start));
        return merge(done);
    }

    private static LocalDateTime parseStamp(String line) {
        if (line == null || line.length() < 19) return null;
        try { return LocalDateTime.parse(line.substring(0, 19), STAMP); }
        catch (RuntimeException ignored) { return null; }
    }

    private static final String BONUS_STARTED = "Bonus-language playback: ";
    /** Written by earlier versions, when these videos had no limit. */
    private static final String FREE_STARTED = "Free-language playback not counting: ";

    /** "Hebrew" from "Hebrew captions detected" or, on Windows, "Hebrew" or "he". */
    private static String languageName(String reason) {
        for (String ending : new String[] {" captions detected", " on-screen text detected", " title detected"})
            if (reason.endsWith(ending)) return reason.substring(0, reason.length() - ending.length());
        return reason.length() > 3 ? reason : reason.isEmpty() ? "Bonus language" : FreeLanguage.languageName(reason);
    }

    private static String key(String app, String language) {
        return (language == null ? "premium" : language) + ":" + app;
    }

    private static void start(Map<String, Entry> open, String app, LocalDateTime when, String language) {
        if (app.isEmpty() || open.containsKey(key(app, language))) return;
        Entry entry = new Entry();
        entry.app = app; entry.start = when; entry.language = language;
        open.put(key(app, language), entry);
    }

    private static void end(Map<String, Entry> open, List<Entry> done, String app, LocalDateTime when) {
        Entry entry = open.remove(key(app, null));
        if (entry == null) return;
        entry.end = when.isBefore(entry.start) ? entry.start : when; // clock moved back
        done.add(entry);
    }

    private static void endCountedChrome(Map<String, Entry> open, List<Entry> done, LocalDateTime when) {
        List<String> keys = new ArrayList<>();
        for (Map.Entry<String, Entry> pair : open.entrySet())
            if (pair.getValue().language == null && !pair.getValue().app.equals("Roblox")) keys.add(pair.getKey());
        for (String key : keys) {
            Entry entry = open.remove(key);
            entry.end = when.isBefore(entry.start) ? entry.start : when;
            done.add(entry);
        }
    }

    private static void endBonus(Map<String, Entry> open, List<Entry> done, LocalDateTime when) {
        List<String> keys = new ArrayList<>();
        for (Map.Entry<String, Entry> pair : open.entrySet())
            if (pair.getValue().language != null) keys.add(pair.getKey());
        for (String key : keys) {
            Entry entry = open.remove(key);
            entry.end = when.isBefore(entry.start) ? entry.start : when;
            done.add(entry);
        }
    }

    private static void endAll(Map<String, Entry> open, List<Entry> done,
                               LocalDateTime when, boolean missing) {
        for (Entry entry : open.values()) {
            if (missing) entry.endMissing = true;
            else entry.end = when.isBefore(entry.start) ? entry.start : when;
            done.add(entry);
        }
        open.clear();
    }

    /** Brief interruptions are one session to a parent, not three. */
    private static List<Entry> merge(List<Entry> sorted) {
        List<Entry> merged = new ArrayList<>();
        for (Entry entry : sorted) {
            Entry last = null;
            for (int i = merged.size() - 1; i >= 0; i--)
                if (merged.get(i).app.equals(entry.app) && Objects.equals(merged.get(i).language, entry.language)) {
                    last = merged.get(i); break;
                }
            if (last != null && last.end != null && !last.endMissing
                    && !entry.start.isBefore(last.end)
                    && Duration.between(last.end, entry.start).getSeconds() <= MERGE_GAP_SECONDS) {
                last.end = entry.end;
                last.endMissing = entry.endMissing;
                if (last.bufferFrom == null) last.bufferFrom = entry.bufferFrom;
            } else merged.add(entry);
        }
        return merged;
    }

    static String duration(Duration span) {
        long minutes = Math.round(span.getSeconds() / 60.0);
        if (minutes < 1) return "under 1 min";
        if (minutes < 60) return minutes + " min";
        long hours = minutes / 60, rest = minutes % 60;
        return rest == 0 ? hours + " h" : hours + " h " + rest + " min";
    }

    private static final class Segment {
        Entry entry; LocalDateTime start; LocalDateTime end; boolean continued;
    }

    /** Split at midnight so each day shows only its own part. */
    private static List<Segment> segments(List<Entry> entries, LocalDateTime now) {
        List<Segment> segments = new ArrayList<>();
        for (Entry entry : entries) {
            LocalDateTime end = entry.end != null ? entry.end
                    : entry.endMissing ? entry.start : now;
            LocalDateTime cursor = entry.start;
            boolean continued = false;
            while (true) {
                LocalDateTime dayEnd = cursor.toLocalDate().plusDays(1).atStartOfDay();
                Segment segment = new Segment();
                segment.entry = entry; segment.start = cursor;
                segment.end = end.isBefore(dayEnd) ? end : dayEnd;
                segment.continued = continued;
                segments.add(segment);
                if (!end.isAfter(dayEnd)) break;
                cursor = dayEnd; continued = true;
            }
        }
        return segments;
    }

    static String renderSessions(String logText, LocalDateTime now) {
        List<Entry> entries = parse(splitLines(logText));
        if (entries.isEmpty())
            return "No sessions recorded yet.\n\nWhen a tracked app or video is used on this device, it will appear here as one line: what was used, from when to when, and for how long. The Raw log tab shows every event.";
        List<Segment> segments = segments(entries, now);
        segments.sort((a, b) -> b.start.compareTo(a.start));
        boolean truncated = segments.size() > MAX_SESSIONS_SHOWN;
        // Day totals still use every session, so the oldest day shown is whole.
        List<Segment> listed = truncated ? segments.subList(0, MAX_SESSIONS_SHOWN) : segments;
        StringBuilder text = new StringBuilder();
        text.append("Most recent first. Updates while this window is open.");
        LocalDate day = null;
        for (Segment segment : listed) {
            if (day == null || !segment.start.toLocalDate().equals(day)) {
                day = segment.start.toLocalDate();
                text.append("\n\n").append(dayHeading(day, now.toLocalDate()));
                text.append('\n').append(daySummary(segments, day));
            }
            text.append('\n').append(sessionLine(segment, now));
        }
        if (truncated)
            text.append("\n\nShowing the most recent ").append(MAX_SESSIONS_SHOWN)
                    .append(" sessions. Older sessions are in the Raw log.");
        return text.toString();
    }

    private static String dayHeading(LocalDate day, LocalDate today) {
        String date = DAY.format(day);
        if (day.equals(today)) return "Today — " + date;
        if (day.equals(today.minusDays(1))) return "Yesterday — " + date;
        return date;
    }

    private static String daySummary(List<Segment> segments, LocalDate day) {
        Duration counted = union(segments, day, null);
        Set<String> languages = new TreeSet<>();
        Map<String, Duration> perApp = new HashMap<>();
        boolean missing = false;
        for (Segment segment : segments) {
            if (segment.start.toLocalDate().equals(day) && segment.entry.endMissing) missing = true;
            if (!segment.start.toLocalDate().equals(day) || segment.entry.endMissing) continue;
            if (segment.entry.language != null) { languages.add(segment.entry.language); continue; }
            perApp.merge(segment.entry.app, Duration.between(segment.start, segment.end),
                    Duration::plus);
        }
        List<Map.Entry<String, Duration>> apps = new ArrayList<>(perApp.entrySet());
        apps.sort((a, b) -> b.getValue().compareTo(a.getValue()));
        StringBuilder summary = new StringBuilder("Counted ")
                .append(counted.isZero() ? "0 min" : duration(counted));
        for (String language : languages)
            summary.append(" · ").append(language).append(' ').append(duration(union(segments, day, language)));
        if (missing) summary.append(" · plus time with no recorded end");
        if (!apps.isEmpty()) {
            summary.append("  (");
            for (int i = 0; i < apps.size(); i++) {
                if (i > 0) summary.append(", ");
                summary.append(apps.get(i).getKey()).append(' ')
                        .append(duration(apps.get(i).getValue()));
            }
            summary.append(')');
        }
        return summary.toString();
    }

    /** Overlapping counted activity counts once in the day total. */
    private static Duration union(List<Segment> segments, LocalDate day, String language) {
        List<Segment> spans = new ArrayList<>();
        for (Segment segment : segments)
            if (segment.start.toLocalDate().equals(day) && Objects.equals(segment.entry.language, language)
                    && !segment.entry.endMissing)
                spans.add(segment);
        spans.sort(Comparator.comparing(span -> span.start));
        Duration total = Duration.ZERO;
        LocalDateTime cursorEnd = null;
        for (Segment span : spans) {
            LocalDateTime start = cursorEnd != null && span.start.isBefore(cursorEnd)
                    ? cursorEnd : span.start;
            if (span.end.isAfter(start)) total = total.plus(Duration.between(start, span.end));
            if (cursorEnd == null || span.end.isAfter(cursorEnd)) cursorEnd = span.end;
        }
        return total;
    }

    private static String sessionLine(Segment segment, LocalDateTime now) {
        Entry entry = segment.entry;
        StringBuilder line = new StringBuilder();
        line.append(entry.app).append("  ").append(TIME.format(segment.start)).append('–');
        if (entry.endMissing && segment.end.equals(entry.start))
            line.append("?  ·  end not recorded (the timer stopped before it was logged)");
        else if (entry.ongoing() && !segment.end.isBefore(now.minusSeconds(1)))
            line.append("now  ·  ").append(duration(Duration.between(segment.start, segment.end)))
                    .append(" so far");
        else
            line.append(TIME.format(segment.end)).append("  ·  ")
                    .append(duration(Duration.between(segment.start, segment.end)));
        if (segment.continued)
            line.append(segment.start.toLocalDate().equals(now.toLocalDate())
                    ? "  ·  continued from yesterday" : "  ·  continued from the day before");
        if (entry.language != null) line.append("  ·  ").append(entry.language);
        if (entry.bufferFrom != null && entry.bufferFrom.toLocalDate().equals(segment.start.toLocalDate())
                && !entry.bufferFrom.isBefore(segment.start)
                && !entry.bufferFrom.isAfter(segment.end))
            line.append("  ·  buffer from ").append(TIME.format(entry.bufferFrom));
        return line.toString();
    }

    /**
     * The raw log, newest first, with a date heading whenever the day
     * changes. Lines from older versions without a date sit at the end
     * under their own heading.
     */
    static String renderRaw(String logText) {
        List<String> dated = new ArrayList<>();
        List<String> undated = new ArrayList<>();
        for (String line : splitLines(logText)) {
            if (parseStamp(line) != null && line.length() >= 20) dated.add(line);
            else if (!line.trim().isEmpty()) undated.add(line);
        }
        if (dated.isEmpty() && undated.isEmpty()) return "No log entries yet.";
        StringBuilder text = new StringBuilder("Newest first. Updates while this window is open.");
        String day = null;
        for (int i = dated.size() - 1; i >= 0; i--) {
            String lineDay = dated.get(i).substring(0, 10);
            if (!lineDay.equals(day)) {
                day = lineDay;
                text.append("\n\n").append(DAY.format(LocalDate.parse(day)));
            }
            text.append('\n').append(dated.get(i).substring(11));
        }
        if (!undated.isEmpty()) {
            text.append("\n\nEarlier entries (no date was recorded by that version)");
            for (int i = undated.size() - 1; i >= 0; i--) text.append('\n').append(undated.get(i));
        }
        return text.toString();
    }

    static List<String> splitLines(String text) {
        List<String> lines = new ArrayList<>();
        if (text == null || text.isEmpty()) return lines;
        for (String line : text.split("\n", -1)) lines.add(line.replaceAll("\r$", ""));
        return lines;
    }
}
