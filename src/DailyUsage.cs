using System;
using System.Globalization;
using System.IO;

internal enum LimitKind { Session, Bedtime, Daily, Language }

internal sealed class LimitNotice
{
    public readonly LimitKind Kind;
    public readonly long Window;
    public readonly double Remaining;
    public readonly bool Grace;
    public readonly double BufferSeconds;

    public LimitNotice(LimitKind kind, long window, double untilLimit, double untilCutoff,
        double bufferSeconds = DailyUsage.DefaultBufferMinutes * 60)
    {
        Kind = kind;
        Window = window;
        Grace = untilLimit <= 0;
        Remaining = Math.Max(0, Grace ? untilCutoff : untilLimit);
        BufferSeconds = Math.Max(0, bufferSeconds);
    }

    public static LimitNotice Earlier(LimitNotice first, LimitNotice next)
    {
        if (first == null) return next;
        if (next == null) return first;
        return next.Remaining < first.Remaining || (next.Remaining == first.Remaining && next.Grace && !first.Grace)
            ? next : first;
    }

    public int WarningStage
    {
        get {
            if (!Grace) return Remaining <= 300 ? 2 : Remaining <= 600 ? 1 : 0;
            return Remaining <= 10 ? 6 : Remaining <= 60 ? 5 : Remaining <= 300 ? 4 : 3;
        }
    }

    // Monotonic across the limit itself, so the one-minute heads-up before
    // the limit does not suppress the buffer warnings after it.
    public int WarningLevel
    {
        get {
            if (!Grace) return Remaining <= 60 ? 3 : Remaining <= 300 ? 2 : Remaining <= 600 ? 1 : 0;
            return Remaining <= 10 ? 7 : Remaining <= 60 ? 6 : Remaining <= 300 ? 5 : 4;
        }
    }
}

internal sealed class DailyUsage
{
    public const int DefaultBufferMinutes = 10;
    public const int DefaultMinutes = 120;
    private readonly string path;
    private DateTime date;
    private long deadline;
    private double previous;
    private double lastSave;
    private bool wasActive;
    private bool dirty;

    public double SecondsUsed { get; private set; }

    // The timer writes this file as soon as it runs, so when a daily limit is
    // on, a missing file means it was deleted. A missing or unreadable file
    // must not hand out a fresh daily budget.
    public DailyUsage(string path, int bufferMinutes = DefaultBufferMinutes, bool limitEnabled = false)
    {
        this.path = path;
        try
        {
            if (!File.Exists(path))
            {
                if (path != null && limitEnabled) Lost("is missing", true);
                return;
            }
            string[] lines = File.ReadAllLines(path);
            long usage, savedDeadline;
            if (lines.Length == 3 && DateTime.TryParseExact(lines[0], "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) && date.Year < 9999 && Int64.TryParse(lines[1], out usage) && usage >= 0
                && Int64.TryParse(lines[2], out savedDeadline) && savedDeadline >= 0)
            {
                SecondsUsed = usage / 1000.0;
                // A deadline further out than the buffer can only come from a
                // clock change or tampering while closed; never grant more than the buffer.
                deadline = Math.Min(savedDeadline, DateTime.UtcNow.AddSeconds(Math.Max(0, bufferMinutes) * 60).Ticks);
            }
            else Lost("could not be read", limitEnabled);
        }
        catch (IOException) { Lost("could not be read", limitEnabled); }
        catch (UnauthorizedAccessException) { Lost("could not be read", limitEnabled); }
    }

    // With a limit on, count today as fully used, buffer included, so losing
    // the file again cannot earn another buffer. It resets at midnight.
    private void Lost(string problem, bool limitEnabled)
    {
        SettingsProblems.Report(path, limitEnabled ? "today's daily limit counts as used up" : "today's usage starts from zero", problem);
        if (!limitEnabled) { date = default(DateTime); return; }
        date = DateTime.Today;
        SecondsUsed = TimeSpan.FromDays(1).TotalSeconds;
        deadline = DateTime.UtcNow.Ticks;
        dirty = true;
    }

    public LimitNotice Update(bool active, DateTimeOffset wall, double monotonic, int limitMinutes,
        int bufferMinutes = DefaultBufferMinutes)
    {
        int bufferSeconds = Math.Max(0, bufferMinutes) * 60;
        var local = wall.DateTime;
        var utc = wall.UtcDateTime;
        double elapsed = active && wasActive ? Math.Min(2, Math.Max(0, monotonic - previous)) : 0;
        // Only a later day resets the total. Setting the clock back keeps the
        // stored day and its usage, so it cannot earn a fresh daily budget.
        bool newDay = local.Date > date;
        if (newDay)
        {
            date = local.Date;
            SecondsUsed = 0;
            deadline = 0;
            elapsed = Math.Min(elapsed, local.TimeOfDay.TotalSeconds);
        }
        previous = monotonic;
        bool stopped = wasActive && !active;
        wasActive = active;
        SecondsUsed += elapsed;
        dirty |= newDay || elapsed > 0;

        double untilLimit = limitMinutes * 60 - SecondsUsed;
        if (limitMinutes > 0 && untilLimit > 0 && deadline != 0)
        {
            deadline = 0;
            dirty = true;
        }
        if (deadline > utc.AddSeconds(bufferSeconds).Ticks)
        {
            deadline = utc.AddSeconds(bufferSeconds).Ticks;
            dirty = true;
        }
        bool startedGrace = active && untilLimit <= 0 && deadline == 0;
        if (startedGrace)
        {
            deadline = utc.AddSeconds(bufferSeconds).Ticks;
            dirty = true;
        }
        else if (deadline > utc.AddSeconds(bufferSeconds).Ticks)
        {
            // Only a moved clock puts the deadline further away than the buffer length.
            deadline = utc.AddSeconds(bufferSeconds).Ticks;
            dirty = true;
        }
        if (dirty && (newDay || stopped || startedGrace || monotonic - lastSave >= 5))
            Save(monotonic);

        if (!active) return null;
        double untilCutoff = Math.Min(bufferSeconds, (deadline - utc.Ticks) / (double)TimeSpan.TicksPerSecond);
        var notice = new LimitNotice(LimitKind.Daily, date.Ticks, untilLimit, untilCutoff, bufferSeconds);
        return notice.Remaining < (date.AddDays(1) - local).TotalSeconds ? notice : null;
    }

    // Move the buffer deadline with a backwards clock change so the time left
    // in the buffer stays the same instead of growing by the size of the jump.
    public void ShiftDeadline(TimeSpan shift, double monotonic)
    {
        if (deadline == 0) return;
        deadline = Math.Max(0, deadline + shift.Ticks);
        dirty = true;
        Save(monotonic);
    }

    public void Save(double monotonic)
    {
        if (!dirty) return;
        lastSave = monotonic;
        if (path != null) Write(path, new[] { date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            ((long)(SecondsUsed * 1000)).ToString(CultureInfo.InvariantCulture),
            deadline.ToString(CultureInfo.InvariantCulture) });
        dirty = false;
    }

    internal static void Write(string path, string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, lines);
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }
}
