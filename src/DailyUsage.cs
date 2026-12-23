using System;
using System.Globalization;
using System.IO;

internal enum LimitKind { Session, Bedtime, Daily }

internal sealed class LimitNotice
{
    public readonly LimitKind Kind;
    public readonly long Window;
    public readonly double Remaining;
    public readonly bool Grace;

    public LimitNotice(LimitKind kind, long window, double untilLimit, double untilCutoff)
    {
        Kind = kind;
        Window = window;
        Grace = untilLimit <= 0;
        Remaining = Math.Max(0, Grace ? untilCutoff : untilLimit);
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
}

internal sealed class DailyUsage
{
    public const int GraceSeconds = 600;
    public const int DefaultMinutes = 120;
    private readonly string path;
    private DateTime date;
    private long deadline;
    private double previous;
    private double lastSave;
    private bool wasActive;
    private bool dirty;

    public double SecondsUsed { get; private set; }

    public DailyUsage(string path)
    {
        this.path = path;
        try
        {
            if (!File.Exists(path)) return;
            string[] lines = File.ReadAllLines(path);
            long usage, savedDeadline;
            if (lines.Length == 3 && DateTime.TryParseExact(lines[0], "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) && date.Year < 9999 && Int64.TryParse(lines[1], out usage) && usage >= 0
                && Int64.TryParse(lines[2], out savedDeadline) && savedDeadline >= 0)
            {
                SecondsUsed = usage / 1000.0;
                // A deadline further out than the grace period can only come from a
                // clock change or tampering while closed; never grant more than grace.
                deadline = Math.Min(savedDeadline, DateTime.UtcNow.AddSeconds(GraceSeconds).Ticks);
            }
            else SettingsProblems.Report(path, "today's usage starts from zero");
        }
        catch (IOException) { SettingsProblems.Report(path, "today's usage starts from zero"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "today's usage starts from zero"); }
    }

    public LimitNotice Update(bool active, DateTimeOffset wall, double monotonic, int limitMinutes)
    {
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
        if (deadline > utc.AddSeconds(GraceSeconds).Ticks)
        {
            deadline = utc.AddSeconds(GraceSeconds).Ticks;
            dirty = true;
        }
        bool startedGrace = active && untilLimit <= 0 && deadline == 0;
        if (startedGrace)
        {
            deadline = utc.AddSeconds(GraceSeconds).Ticks;
            dirty = true;
        }
        else if (deadline > utc.AddSeconds(GraceSeconds).Ticks)
        {
            // Only a moved clock puts the deadline further away than the grace length.
            deadline = utc.AddSeconds(GraceSeconds).Ticks;
            dirty = true;
        }
        if (dirty && (newDay || stopped || startedGrace || monotonic - lastSave >= 5))
            Save(monotonic);

        if (!active) return null;
        double untilCutoff = Math.Min(GraceSeconds, (deadline - utc.Ticks) / (double)TimeSpan.TicksPerSecond);
        var notice = new LimitNotice(LimitKind.Daily, date.Ticks, untilLimit, untilCutoff);
        return notice.Remaining < (date.AddDays(1) - local).TotalSeconds ? notice : null;
    }

    // Move the grace deadline with a backwards clock change so the time left
    // in grace stays the same instead of growing by the size of the jump.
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
