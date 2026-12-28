using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// Turns the raw usage-log transitions into the parent-facing Sessions view:
// "Roblox 16:02-16:47 - 45 min", grouped by day, most recent first. The raw
// log stays available beside it. Only app/service names are ever shown, the
// same names the log already records; never titles, URLs or content.
// Android mirrors this in SessionLog.java; keep the wording in step.
internal static class SessionLog
{
    internal sealed class Entry
    {
        public string App;
        public DateTime Start;
        public DateTime? End;      // null while ongoing, or when end is missing
        public bool EndMissing;    // timer stopped/crashed before an end was logged
        // The bonus language it was in, which has its own time; null for
        // premium (games and every other video).
        public string Language;
        public DateTime? BufferFrom;
        public bool Ongoing { get { return End == null && !EndMissing; } }
    }

    private const int MergeGapSeconds = 90;
    private const int MaxSessionsShown = 200;

    public static List<Entry> Parse(IEnumerable<string> lines)
    {
        var done = new List<Entry>();
        var open = new Dictionary<string, Entry>();
        bool locked = false;
        foreach (string line in lines)
        {
            DateTime when; string message;
            if (!TryParseLine(line, out when, out message)) continue;
            // A video left playing behind the lock screen does not count, so
            // it is not a session; the timer logs it again at the unlock.
            if (message == "Windows locked") locked = true;
            else if (message == "Windows unlocked" || message.StartsWith("Timer started")) locked = false;
            else if (locked && (message == "Roblox state: Playing" || message.StartsWith("Chrome playback: ")
                    || message.StartsWith(BonusStarted) || message.StartsWith(FreeStarted))) continue;
            if (message == "Roblox state: Playing") Start(open, "Roblox", when, null);
            else if (message.StartsWith("Roblox state:")) End(open, done, "Roblox", when);
            else if (message.StartsWith("Chrome playback: "))
            {
                string app = message.Substring("Chrome playback: ".Length).Trim();
                // One counted Chrome service at a time: a switch ends the last.
                EndCountedChrome(open, done, when);
                Start(open, app, when, null);
            }
            else if (message == "Chrome playback stopped") EndCountedChrome(open, done, when);
            else if (message.StartsWith(BonusStarted) || message.StartsWith(FreeStarted))
            {
                string rest = message.Substring((message.StartsWith(BonusStarted) ? BonusStarted : FreeStarted).Length);
                int bracket = rest.LastIndexOf(" (");
                string app = (bracket > 0 ? rest.Substring(0, bracket) : rest).Trim();
                EndBonus(open, done, when);
                Start(open, app, when, LanguageName(bracket > 0 ? rest.Substring(bracket + 2).TrimEnd(')') : ""));
            }
            else if (message == "Bonus-language playback stopped" || message == "Free-language playback stopped")
                EndBonus(open, done, when);
            else if (message.StartsWith("Tracked app started: "))
                Start(open, message.Substring("Tracked app started: ".Length).Trim(), when, null);
            else if (message.StartsWith("Tracked app already open: "))
                Start(open, message.Substring("Tracked app already open: ".Length).Trim(), when, null);
            else if (message.StartsWith("Tracked app stopped: "))
                End(open, done, message.Substring("Tracked app stopped: ".Length).Trim(), when);
            else if (message.StartsWith("Session buffer started"))
            {
                foreach (Entry entry in open.Values)
                    if (entry.Language == null && entry.BufferFrom == null) entry.BufferFrom = when;
            }
            else if (message == "Windows locked" || message == "Screen off"
                    || message == "Session sleep cutoff reached"
                    || message == "Calling Windows sleep" || message == "Windows going to sleep"
                    || message == "Windows shutting down"
                    || message.StartsWith("Locking the phone")
                    // Nothing is watched while the timer is disabled or stopped,
                    // so what was playing is known only up to that moment.
                    || message.StartsWith("Disabled until") || message == "Timer disabled by parent"
                    || message.StartsWith("Usage access unavailable")
                    || message == "Timer stopped" || message == "Timer service stopped")
                EndAll(open, done, when, false);
            else if (message.StartsWith("Timer started") || message.StartsWith("Timer service started")
                    || message.StartsWith("Previous run did not shut down cleanly"))
                // Anything still open ended some time before this; say so
                // rather than inventing an end time.
                EndAll(open, done, when, true);
        }
        foreach (Entry entry in open.Values) done.Add(entry);
        done.Sort(delegate(Entry a, Entry b) { return a.Start.CompareTo(b.Start); });
        return Merge(done);
    }

    private const string BonusStarted = "Bonus-language playback: ";
    // Written by earlier versions, when these videos had no limit.
    private const string FreeStarted = "Free-language playback not counting: ";

    // "Hebrew" or, from Android and older versions, "Hebrew captions detected" or "he".
    private static string LanguageName(string reason)
    {
        foreach (string ending in new[] { " captions detected", " on-screen text detected", " title detected" })
            if (reason.EndsWith(ending)) return reason.Substring(0, reason.Length - ending.Length);
        return reason.Length > 3 ? reason : reason.Length > 0 ? FreeLanguages.Name(reason) : "Bonus language";
    }

    private static string Key(string app, string language) { return (language ?? "premium") + ":" + app; }

    private static void Start(Dictionary<string, Entry> open, string app, DateTime when, string language)
    {
        if (app.Length == 0 || open.ContainsKey(Key(app, language))) return;
        open[Key(app, language)] = new Entry { App = app, Start = when, Language = language };
    }

    private static void End(Dictionary<string, Entry> open, List<Entry> done, string app, DateTime when)
    {
        Entry entry;
        if (!open.TryGetValue(Key(app, null), out entry)) return;
        open.Remove(Key(app, null));
        entry.End = when < entry.Start ? entry.Start : when; // clock moved back
        done.Add(entry);
    }

    private static void EndCountedChrome(Dictionary<string, Entry> open, List<Entry> done, DateTime when)
    {
        var keys = new List<string>();
        foreach (KeyValuePair<string, Entry> pair in open)
            if (pair.Value.Language == null && pair.Value.App != "Roblox") keys.Add(pair.Key);
        foreach (string key in keys)
        {
            Entry entry = open[key]; open.Remove(key);
            entry.End = when < entry.Start ? entry.Start : when;
            done.Add(entry);
        }
    }

    private static void EndBonus(Dictionary<string, Entry> open, List<Entry> done, DateTime when)
    {
        var keys = new List<string>();
        foreach (KeyValuePair<string, Entry> pair in open)
            if (pair.Value.Language != null) keys.Add(pair.Key);
        foreach (string key in keys)
        {
            Entry entry = open[key]; open.Remove(key);
            entry.End = when < entry.Start ? entry.Start : when;
            done.Add(entry);
        }
    }

    private static void EndAll(Dictionary<string, Entry> open, List<Entry> done, DateTime when, bool missing)
    {
        foreach (Entry entry in open.Values)
        {
            if (missing) entry.EndMissing = true;
            else entry.End = when < entry.Start ? entry.Start : when;
            done.Add(entry);
        }
        open.Clear();
    }

    // Brief interruptions (Home for a moment, a video buffering) are one
    // session to a parent, not three.
    private static List<Entry> Merge(List<Entry> sorted)
    {
        var merged = new List<Entry>();
        foreach (Entry entry in sorted)
        {
            Entry last = null;
            for (int i = merged.Count - 1; i >= 0; i--)
                if (merged[i].App == entry.App && merged[i].Language == entry.Language) { last = merged[i]; break; }
            if (last != null && last.End.HasValue && !last.EndMissing
                    && entry.Start >= last.End.Value
                    && (entry.Start - last.End.Value).TotalSeconds <= MergeGapSeconds)
            {
                last.End = entry.End;
                last.EndMissing = entry.EndMissing;
                if (last.BufferFrom == null) last.BufferFrom = entry.BufferFrom;
            }
            else merged.Add(entry);
        }
        return merged;
    }

    internal static bool TryParseLine(string line, out DateTime when, out string message)
    {
        when = DateTime.MinValue; message = "";
        if (line == null || line.Length < 20) return false;
        if (!DateTime.TryParseExact(line.Substring(0, 19), "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) return false;
        message = line.Substring(20).Trim();
        return message.Length > 0;
    }

    public static string Duration(TimeSpan span)
    {
        int minutes = (int)Math.Round(span.TotalMinutes);
        if (minutes < 1) return "under 1 min";
        if (minutes < 60) return minutes + " min";
        int hours = minutes / 60, rest = minutes % 60;
        return rest == 0 ? hours + " h" : hours + " h " + rest + " min";
    }

    private sealed class Segment
    {
        public Entry Entry; public DateTime Start; public DateTime End; public bool Continued;
    }

    // Split at midnight so each day shows only its own part.
    private static List<Segment> Segments(List<Entry> entries, DateTime now)
    {
        var segments = new List<Segment>();
        foreach (Entry entry in entries)
        {
            DateTime end = entry.End.HasValue ? entry.End.Value : entry.EndMissing ? entry.Start : now;
            DateTime cursor = entry.Start;
            bool continued = false;
            while (true)
            {
                DateTime dayEnd = cursor.Date.AddDays(1);
                DateTime segmentEnd = end < dayEnd ? end : dayEnd;
                segments.Add(new Segment { Entry = entry, Start = cursor, End = segmentEnd, Continued = continued });
                if (end <= dayEnd) break;
                cursor = dayEnd; continued = true;
            }
        }
        return segments;
    }

    public static string RenderSessions(string logText, DateTime now)
    {
        var entries = Parse(SplitLines(logText));
        if (entries.Count == 0)
            return "No sessions recorded yet.\r\n\r\nWhen a tracked app or video is used on this device, it will appear here as one line: what was used, from when to when, and for how long. The Raw log tab shows every event.";
        var segments = Segments(entries, now);
        segments.Sort(delegate(Segment a, Segment b) { return b.Start.CompareTo(a.Start); });
        bool truncated = segments.Count > MaxSessionsShown;
        // Day totals still use every session, so the oldest day shown is whole.
        var listed = truncated ? segments.GetRange(0, MaxSessionsShown) : segments;
        var text = new StringBuilder();
        text.AppendLine("Most recent first. Updates while this window is open.");
        DateTime? day = null;
        foreach (Segment segment in listed)
        {
            if (day == null || segment.Start.Date != day.Value)
            {
                day = segment.Start.Date;
                text.AppendLine();
                text.AppendLine(DayHeading(day.Value, now.Date));
                text.AppendLine(DaySummary(segments, day.Value));
            }
            text.AppendLine(SessionLine(segment, now));
        }
        if (truncated)
        {
            text.AppendLine();
            text.AppendLine("Showing the most recent " + MaxSessionsShown + " sessions. Older sessions are in the Raw log.");
        }
        return text.ToString().TrimEnd();
    }

    private static string DayHeading(DateTime day, DateTime today)
    {
        string date = day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture);
        if (day == today) return "Today — " + date;
        if (day == today.AddDays(-1)) return "Yesterday — " + date;
        return date;
    }

    private static string DaySummary(List<Segment> segments, DateTime day)
    {
        TimeSpan counted = Union(segments, day, null);
        var languages = new SortedSet<string>();
        var perApp = new Dictionary<string, TimeSpan>();
        bool missing = false;
        foreach (Segment segment in segments)
        {
            if (segment.Start.Date == day && segment.Entry.EndMissing) missing = true;
            if (segment.Start.Date != day || segment.Entry.EndMissing) continue;
            if (segment.Entry.Language != null) { languages.Add(segment.Entry.Language); continue; }
            TimeSpan soFar;
            perApp.TryGetValue(segment.Entry.App, out soFar);
            perApp[segment.Entry.App] = soFar + (segment.End - segment.Start);
        }
        var apps = new List<KeyValuePair<string, TimeSpan>>(perApp);
        apps.Sort(delegate(KeyValuePair<string, TimeSpan> a, KeyValuePair<string, TimeSpan> b)
            { return b.Value.CompareTo(a.Value); });
        var parts = new List<string>();
        parts.Add("Counted " + (counted == TimeSpan.Zero ? "0 min" : Duration(counted)));
        foreach (string language in languages) parts.Add(language + " " + Duration(Union(segments, day, language)));
        if (missing) parts.Add("plus time with no recorded end");
        var names = new List<string>();
        foreach (KeyValuePair<string, TimeSpan> app in apps) names.Add(app.Key + " " + Duration(app.Value));
        string summary = String.Join(" · ", parts.ToArray());
        return names.Count == 0 ? summary : summary + "  (" + String.Join(", ", names.ToArray()) + ")";
    }

    // Overlapping counted activity (Roblox and a video at once) counts once
    // in the day total, matching how the timer counts it.
    private static TimeSpan Union(List<Segment> segments, DateTime day, string language)
    {
        var spans = new List<Segment>();
        foreach (Segment segment in segments)
            if (segment.Start.Date == day && segment.Entry.Language == language && !segment.Entry.EndMissing)
                spans.Add(segment);
        spans.Sort(delegate(Segment a, Segment b) { return a.Start.CompareTo(b.Start); });
        TimeSpan total = TimeSpan.Zero;
        DateTime? cursorEnd = null;
        foreach (Segment span in spans)
        {
            DateTime start = cursorEnd.HasValue && span.Start < cursorEnd.Value ? cursorEnd.Value : span.Start;
            if (span.End > start) total += span.End - start;
            if (!cursorEnd.HasValue || span.End > cursorEnd.Value) cursorEnd = span.End;
        }
        return total;
    }

    private static string SessionLine(Segment segment, DateTime now)
    {
        Entry entry = segment.Entry;
        string start = segment.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
        var line = new StringBuilder();
        line.Append(entry.App).Append("  ").Append(start).Append("–");
        if (entry.EndMissing && segment.End == entry.Start)
            line.Append("?  ·  end not recorded (the timer stopped before it was logged)");
        else if (entry.Ongoing && segment.End >= now.AddSeconds(-1))
            line.Append("now  ·  ").Append(Duration(segment.End - segment.Start)).Append(" so far");
        else
            line.Append(segment.End.ToString("HH:mm", CultureInfo.InvariantCulture))
                .Append("  ·  ").Append(Duration(segment.End - segment.Start));
        if (segment.Continued)
            line.Append(segment.Start.Date == now.Date ? "  ·  continued from yesterday"
                : "  ·  continued from the day before");
        if (entry.Language != null) line.Append("  ·  ").Append(entry.Language);
        if (entry.BufferFrom.HasValue && entry.BufferFrom.Value.Date == segment.Start.Date
                && entry.BufferFrom.Value >= segment.Start && entry.BufferFrom.Value <= segment.End)
            line.Append("  ·  buffer from ")
                .Append(entry.BufferFrom.Value.ToString("HH:mm", CultureInfo.InvariantCulture));
        return line.ToString();
    }

    // The raw log, newest first, with a date heading whenever the day
    // changes, so the order and the dates are never in doubt. Lines written
    // by older versions without a date sit at the end under their own heading.
    public static string RenderRaw(string logText)
    {
        var lines = SplitLines(logText);
        var dated = new List<string>();
        var undated = new List<string>();
        foreach (string line in lines)
        {
            DateTime when; string message;
            if (TryParseLine(line, out when, out message)) dated.Add(line);
            else if (line.Trim().Length > 0) undated.Add(line);
        }
        if (dated.Count == 0 && undated.Count == 0) return "No log entries yet.";
        var text = new StringBuilder();
        text.AppendLine("Newest first. Updates while this window is open.");
        string day = null;
        for (int i = dated.Count - 1; i >= 0; i--)
        {
            string lineDay = dated[i].Substring(0, 10);
            if (lineDay != day)
            {
                day = lineDay;
                DateTime parsed = DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                text.AppendLine();
                text.AppendLine(parsed.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture));
            }
            text.AppendLine(dated[i].Substring(11));
        }
        if (undated.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Earlier entries (no date was recorded by that version)");
            for (int i = undated.Count - 1; i >= 0; i--) text.AppendLine(undated[i]);
        }
        return text.ToString().TrimEnd();
    }

    internal static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        if (String.IsNullOrEmpty(text)) return lines;
        foreach (string line in text.Split('\n')) lines.Add(line.TrimEnd('\r'));
        return lines;
    }
}
