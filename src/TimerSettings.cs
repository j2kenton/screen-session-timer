using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

// Settings files that exist but can't be read fall back to the stricter choice
// (limits on, timer enabled) and are reported here so the app can log them.
internal static class SettingsProblems
{
    private static readonly List<string> pending = new List<string>();

    public static void Report(string path, string fallback)
    {
        lock (pending) pending.Add(Path.GetFileName(path) + " could not be read, so " + fallback + ".");
    }

    public static List<string> Drain()
    {
        lock (pending)
        {
            var problems = new List<string>(pending);
            pending.Clear();
            return problems;
        }
    }
}

internal sealed class TimerDefaults
{
    public const int MaxMinutes = 1440;
    public int StartingMinutes { get; private set; }
    public int SleepAfterMinutes { get; private set; }
    public bool Enabled { get; private set; }

    public TimerDefaults(int startingMinutes, int sleepAfterMinutes, bool enabled = true)
    {
        if (!Valid(startingMinutes, sleepAfterMinutes)) throw new ArgumentException("Invalid timer limits.");
        StartingMinutes = startingMinutes;
        SleepAfterMinutes = sleepAfterMinutes;
        Enabled = enabled;
    }

    public static bool Valid(int startingMinutes, int sleepAfterMinutes)
    {
        return startingMinutes >= 1 && sleepAfterMinutes >= startingMinutes && sleepAfterMinutes <= MaxMinutes;
    }

    public static TimerDefaults Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                int starting, sleep;
                bool enabled = true;
                if ((lines.Length == 2 || (lines.Length == 3 && Boolean.TryParse(lines[2], out enabled)))
                    && Int32.TryParse(lines[0], out starting)
                    && Int32.TryParse(lines[1], out sleep) && Valid(starting, sleep))
                    return new TimerDefaults(starting, sleep, enabled);
                SettingsProblems.Report(path, "the session limit is on at 60 minutes");
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "the session limit is on at 60 minutes"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "the session limit is on at 60 minutes"); }
        return new TimerDefaults(60, 70);
    }

    public void Save(string path)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, new[] {
            StartingMinutes.ToString(CultureInfo.InvariantCulture), SleepAfterMinutes.ToString(CultureInfo.InvariantCulture),
            Enabled.ToString()
        });
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }
}

internal static class TimerSettingsDialog
{
    private const int DialogWidth = 420;
    private const int ContentWidth = DialogWidth - 32;

    public static DailyLimitSettings DailyLimit(DailyLimitSettings current)
    {
        using (var form = Create("Daily limit", "Total game and video time resets at midnight."))
        {
            var enabled = new CheckBox { Text = "Enable daily limit", Checked = current.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            var hours = Number(form, "Hours per day", 107, 0, 24, 2);
            hours.DecimalPlaces = 2;
            hours.Minimum = 0.02m;
            hours.Increment = 0.25m;
            hours.Value = Math.Round(current.Minutes / 60m, 2);
            hours.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { hours.Enabled = enabled.Checked; };
            form.Controls.Add(enabled);
            DailyLimitSettings result = null;
            AddButtons(form, delegate {
                int minutes = enabled.Checked ? (int)Math.Round(hours.Value * 60m) : current.Minutes;
                result = new DailyLimitSettings(enabled.Checked, minutes);
                form.DialogResult = DialogResult.OK;
            });
            form.ShowDialog();
            return result;
        }
    }

    public static BedtimeSchedule Bedtime(BedtimeSchedule current)
    {
        using (var form = Create("Bedtime schedule", "Use local time in 24-hour format, such as 22:00."))
        {
            var enabled = new CheckBox { Text = "Enable bedtime schedule", Checked = current.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            var start = Time(form, "Start", 101, current.Start);
            var end = Time(form, "End", 140, current.End);
            start.Enabled = end.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { start.Enabled = end.Enabled = enabled.Checked; };
            form.Controls.Add(enabled);
            BedtimeSchedule result = null;
            AddButtons(form, delegate {
                int startAt = current.Start, endAt = current.End;
                if (enabled.Checked && (!ReadTime(start, out startAt) || !ReadTime(end, out endAt)))
                {
                    MessageBox.Show(form, "Enter each time in 24-hour format, such as 22:00 or 07:30.");
                    return;
                }
                if (enabled.Checked && startAt == endAt)
                {
                    MessageBox.Show(form, "Choose different start and end times.");
                    return;
                }
                result = new BedtimeSchedule(enabled.Checked, startAt, endAt);
                form.DialogResult = DialogResult.OK;
            });
            form.ShowDialog();
            return result;
        }
    }

    public static int? DisableTimer()
    {
        using (var form = Create("Disable timer", "Disable for"))
        {
            var hours = new TextBox { Text = "1", TextAlign = HorizontalAlignment.Center, Left = 64,
                Top = 66, Width = 62, AccessibleName = "Hours" };
            var minus = new Button { Text = "−", Left = 16, Top = 62, Width = 40, Height = 32, AccessibleName = "Decrease hours" };
            var plus = new Button { Text = "+", Left = 134, Top = 62, Width = 40, Height = 32, AccessibleName = "Increase hours" };
            var unit = new Label { Text = "hours", Left = 184, Top = 68, Width = 120, Height = 27 };
            var indefinitely = new Button { Text = "Disable until I turn it back on", Left = 16, Top = 116, Width = ContentWidth, Height = 34 };
            int? choice = null;
            Action<int> adjust = delegate(int change) {
                int value;
                if (!Int32.TryParse(hours.Text, out value)) value = 1;
                value = Math.Max(1, Math.Min(TrackingDisable.MaxHours, value));
                hours.Text = Math.Max(1, Math.Min(TrackingDisable.MaxHours, value + change)).ToString();
            };
            minus.Click += delegate { adjust(-1); };
            plus.Click += delegate { adjust(1); };
            indefinitely.Click += delegate { choice = TrackingDisable.UntilEnabled; form.DialogResult = DialogResult.OK; };
            form.Controls.AddRange(new Control[] { minus, hours, plus, unit, indefinitely });
            AddButtons(form, delegate {
                int value;
                if (!Int32.TryParse(hours.Text, out value) || value < 1 || value > TrackingDisable.MaxHours)
                {
                    MessageBox.Show(form, "Enter 1 to " + TrackingDisable.MaxHours + " hours.");
                    return;
                }
                choice = value;
                form.DialogResult = DialogResult.OK;
            }, "Disable");
            form.ShowDialog();
            return choice;
        }
    }

    public static int? Remaining(int seconds)
    {
        using (var form = Create("Set time remaining", "Applies immediately. The current turn keeps its time between Time’s up and sleep."))
        {
            var minutes = Number(form, "Minutes remaining", 78, 0, TimerDefaults.MaxMinutes, seconds / 60);
            var part = Number(form, "Seconds remaining", 119, 0, 59, seconds % 60);
            int? result = null;
            AddButtons(form, delegate {
                int total = (int)minutes.Value * 60 + (int)part.Value;
                if (total > TimerDefaults.MaxMinutes * 60)
                {
                    MessageBox.Show(form, "Enter 24 hours or less.");
                    return;
                }
                result = total;
                form.DialogResult = DialogResult.OK;
            });
            form.ShowDialog();
            return result;
        }
    }

    public static TimerDefaults Defaults(TimerDefaults defaults)
    {
        using (var form = Create("Default limits", "Changes apply now. Time already used still counts. Enter both limits in minutes."))
        {
            form.ClientSize = new Size(DialogWidth, 264);
            var enabled = new CheckBox { Text = "Enable watch and play limit", Checked = defaults.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            form.Controls.Add(enabled);
            var starting = Number(form, "Time’s up after", 103, 1, TimerDefaults.MaxMinutes, defaults.StartingMinutes);
            var sleep = Number(form, "Sleep after (total)", 145, 1, TimerDefaults.MaxMinutes, defaults.SleepAfterMinutes);
            starting.Enabled = sleep.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { starting.Enabled = sleep.Enabled = enabled.Checked; };
            TimerDefaults result = null;
            AddButtons(form, delegate {
                if (enabled.Checked && !TimerDefaults.Valid((int)starting.Value, (int)sleep.Value))
                {
                    MessageBox.Show(form, "Sleep after must be at or after Time’s up.");
                    return;
                }
                result = enabled.Checked ? new TimerDefaults((int)starting.Value, (int)sleep.Value)
                    : new TimerDefaults(defaults.StartingMinutes, defaults.SleepAfterMinutes, false);
                form.DialogResult = DialogResult.OK;
            }, top: 210);
            form.ShowDialog();
            return result;
        }
    }

    public static FreeLanguages FreeLanguagesDialog(FreeLanguages current)
    {
        using (var form = Create("Free languages",
            "Videos in these languages do not count against the session or daily limit, but bedtime still applies. "
            + "Enter language codes separated by commas, such as he for Hebrew or es for Spanish."))
        {
            form.ClientSize = new Size(DialogWidth, 264);
            var enabled = new CheckBox { Text = "Enable free languages", Checked = current.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            form.Controls.Add(enabled);
            form.Controls.Add(new Label { Text = "Language codes", Left = 16, Top = 107, Width = 222, Height = 30 });
            var codes = new TextBox { AccessibleName = "Language codes", Left = 253, Top = 103, Width = 151,
                Text = String.Join(", ", current.Codes.ToArray()) };
            form.Controls.Add(codes);
            var note = new Label { Left = 16, Top = 145, Width = ContentWidth, Height = 58,
                Text = "Applies to Chrome videos where the language can be detected. "
                    + "If the language is unknown, the video counts as usual." };
            form.Controls.Add(note);
            codes.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { codes.Enabled = enabled.Checked; };
            FreeLanguages result = null;
            AddButtons(form, delegate {
                var parsed = FreeLanguages.Parse(codes.Text);
                if (enabled.Checked && parsed.Count == 0)
                {
                    MessageBox.Show(form, "Enter at least one language code, such as he for Hebrew.");
                    return;
                }
                result = new FreeLanguages(enabled.Checked, parsed);
                form.DialogResult = DialogResult.OK;
            }, top: 210);
            form.ShowDialog();
            return result;
        }
    }

    private static Form Create(string title, string description)
    {
        var form = new Form {
            Text = title, ClientSize = new Size(DialogWidth, 236), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, TopMost = true, MaximizeBox = false,
            MinimizeBox = false, Font = new Font("Segoe UI", 10)
        };
        form.Controls.Add(new Label { Text = description, Left = 16, Top = 14, Width = ContentWidth, Height = 44 });
        return form;
    }

    private static NumericUpDown Number(Form form, string label, int top, int min, int max, int value)
    {
        form.Controls.Add(new Label { Text = label, Left = 16, Top = top + 4, Width = 222, Height = 30 });
        var input = new NumericUpDown {
            AccessibleName = label, Left = 253, Top = top, Width = 151,
            Minimum = min, Maximum = max, Value = value
        };
        form.Controls.Add(input);
        return input;
    }

    private static TextBox Time(Form form, string label, int top, int minutes)
    {
        form.Controls.Add(new Label { Text = label, Left = 16, Top = top + 4, Width = 222, Height = 30 });
        var input = new TextBox { AccessibleName = label, Left = 253, Top = top, Width = 151, MaxLength = 5,
            Text = String.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes / 60, minutes % 60),
            TextAlign = HorizontalAlignment.Center };
        form.Controls.Add(input);
        return input;
    }

    private static bool ReadTime(TextBox input, out int minutes)
    {
        DateTime time;
        bool valid = DateTime.TryParseExact(input.Text.Trim(), new[] { "HH':'mm", "H':'mm" }, CultureInfo.InvariantCulture,
            DateTimeStyles.NoCurrentDateDefault, out time);
        minutes = time.Hour * 60 + time.Minute;
        if (!valid) { input.Focus(); input.SelectAll(); }
        return valid;
    }

    private static void AddButtons(Form form, Action apply, string label = "Apply", int top = 182)
    {
        var cancel = new Button { Text = "Cancel", Left = 304, Top = top, Width = 100, Height = 34, DialogResult = DialogResult.Cancel };
        var submit = new Button { Text = label, Left = 194, Top = top, Width = 100, Height = 34 };
        submit.Click += delegate { apply(); };
        form.Controls.AddRange(new Control[] { submit, cancel });
        form.AcceptButton = submit;
        form.CancelButton = cancel;
    }
}

internal sealed class DailyLimitSettings
{
    public readonly bool Enabled;
    public readonly int Minutes;

    public DailyLimitSettings(bool enabled, int minutes)
    {
        Enabled = enabled;
        Minutes = minutes;
    }

    public static DailyLimitSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                bool enabled;
                int minutes;
                if (lines.Length == 2 && Boolean.TryParse(lines[0], out enabled)
                    && Int32.TryParse(lines[1], out minutes) && minutes >= 1 && minutes <= 1440)
                    return new DailyLimitSettings(enabled, minutes);
                return Unreadable(path);
            }
        }
        catch (IOException) { return Unreadable(path); }
        catch (UnauthorizedAccessException) { return Unreadable(path); }
        return new DailyLimitSettings(false, DailyUsage.DefaultMinutes);
    }

    private static DailyLimitSettings Unreadable(string path)
    {
        SettingsProblems.Report(path, "the daily limit is on at " + DailyUsage.DefaultMinutes + " minutes");
        return new DailyLimitSettings(true, DailyUsage.DefaultMinutes);
    }

    public void Save(string path)
    {
        if (path != null) DailyUsage.Write(path, new[] { Enabled.ToString(), Minutes.ToString(CultureInfo.InvariantCulture) });
    }
}

internal sealed class BedtimeSchedule
{
    public bool Enabled { get; private set; }
    public int Start { get; private set; }
    public int End { get; private set; }

    public BedtimeSchedule(bool enabled, int start, int end)
    {
        Enabled = enabled;
        Start = start;
        End = end;
    }

    public bool Includes(DateTime localTime)
    {
        if (!Enabled || Start == End) return false;
        int minute = (int)localTime.TimeOfDay.TotalMinutes;
        return Start < End ? minute >= Start && minute < End : minute >= Start || minute < End;
    }

    public int Window(DateTime localTime)
    {
        if (!Includes(localTime)) return 0;
        var date = localTime.Date;
        if (Start > End && localTime.TimeOfDay.TotalMinutes < End) date = date.AddDays(-1);
        return date.Year * 10000 + date.Month * 100 + date.Day;
    }

    public DateTime? UpcomingStart(DateTime localTime)
    {
        if (!Enabled || Start == End || Includes(localTime)) return null;
        DateTime start = localTime.Date.AddMinutes(Start);
        return start > localTime ? start : start.AddDays(1);
    }

    public static BedtimeSchedule Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var lines = File.ReadAllLines(path);
                bool enabled;
                int start, end;
                if (lines.Length == 3 && Boolean.TryParse(lines[0], out enabled)
                    && Int32.TryParse(lines[1], out start) && Int32.TryParse(lines[2], out end)
                    && start >= 0 && end >= 0 && start < 1440 && end < 1440 && start != end)
                    return new BedtimeSchedule(enabled, start, end);
                return Unreadable(path);
            }
        }
        catch (IOException) { return Unreadable(path); }
        catch (UnauthorizedAccessException) { return Unreadable(path); }
        return new BedtimeSchedule(false, 22 * 60, 7 * 60);
    }

    private static BedtimeSchedule Unreadable(string path)
    {
        SettingsProblems.Report(path, "bedtime is on from 22:00 to 07:00");
        return new BedtimeSchedule(true, 22 * 60, 7 * 60);
    }

    public void Save(string path)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, new[] { Enabled.ToString(), Start.ToString(CultureInfo.InvariantCulture),
            End.ToString(CultureInfo.InvariantCulture) });
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }
}

internal sealed class BedtimeGrace
{
    private readonly string path;
    private int window;
    private long deadline;

    public BedtimeGrace(string path)
    {
        this.path = path;
        try
        {
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                int savedWindow;
                long savedDeadline;
                if ((lines.Length == 2 || lines.Length == 3) && Int32.TryParse(lines[0], out savedWindow)
                    && Int64.TryParse(lines[1], out savedDeadline) && savedDeadline > 0 && savedDeadline <= DateTime.MaxValue.Ticks)
                {
                    window = savedWindow;
                    deadline = lines.Length == 2
                        ? Math.Min(DateTime.MaxValue.Ticks, savedDeadline + TimeSpan.FromMinutes(5).Ticks) : savedDeadline;
                    // Never restore more than the grace period, however the clock
                    // or the file was changed while the timer was closed.
                    deadline = Math.Min(deadline, DateTime.UtcNow.AddSeconds(DailyUsage.GraceSeconds).Ticks);
                }
                else SettingsProblems.Report(path, "tonight's bedtime countdown starts again");
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "tonight's bedtime countdown starts again"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "tonight's bedtime countdown starts again"); }
    }

    public bool Started(int key) { return key == window; }

    public void Start(int key, DateTime utcNow)
    {
        if (Started(key))
        {
            long latest = utcNow.AddSeconds(DailyUsage.GraceSeconds).Ticks;
            if (deadline > latest) { deadline = latest; Save(); }
            return;
        }
        window = key;
        deadline = utcNow.AddSeconds(DailyUsage.GraceSeconds).Ticks;
        Save();
    }

    // Move the deadline with a backwards clock change so the grace left
    // stays the same instead of growing by the size of the jump.
    public void ShiftDeadline(TimeSpan shift)
    {
        if (deadline == 0) return;
        deadline = Math.Max(0, deadline + shift.Ticks);
        Save();
    }

    private void Save()
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, new[] { window.ToString(CultureInfo.InvariantCulture),
            deadline.ToString(CultureInfo.InvariantCulture), "10-minute grace" });
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }

    public int SecondsRemaining(DateTime utcNow)
    {
        // A deadline more than the grace length away can only come from the clock
        // being moved. Pull it back, or the countdown would sit at 10:00.
        long latest = utcNow.AddSeconds(DailyUsage.GraceSeconds).Ticks;
        if (deadline > latest)
        {
            deadline = latest;
            try { Save(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return (int)Math.Min(DailyUsage.GraceSeconds, Math.Ceiling(Math.Max(0, deadline - utcNow.Ticks) / (double)TimeSpan.TicksPerSecond));
    }
}

internal sealed class TrackingDisable
{
    public const int UntilEnabled = -1;
    public const int MaxHours = 24 * 365;
    private readonly string path;
    private long until;

    public TrackingDisable(string path)
    {
        this.path = path;
        try
        {
            long saved;
            if (!File.Exists(path)) return;
            if (Int64.TryParse(File.ReadAllText(path), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out saved) && saved >= UntilEnabled && saved <= DateTime.MaxValue.Ticks)
                until = saved;
            else SettingsProblems.Report(path, "the timer is enabled");
        }
        catch (IOException) { SettingsProblems.Report(path, "the timer is enabled"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "the timer is enabled"); }
    }

    public bool IsDisabled(DateTime utcNow) { return until == UntilEnabled || until > utcNow.Ticks; }

    public bool HasExpiredDisable(DateTime utcNow) { return until > 0 && until <= utcNow.Ticks; }

    // Move a timed disable with a backwards clock change so setting the
    // clock back cannot stretch the pause a parent chose.
    public void ShiftDeadline(TimeSpan shift)
    {
        if (until <= 0) return;
        Save(Math.Max(0, until + shift.Ticks));
    }

    public string Description()
    {
        return until == UntilEnabled ? "Disabled until you turn it back on"
            : "Disabled until " + new DateTime(until, DateTimeKind.Utc).ToLocalTime().ToString("g");
    }

    public void Set(int hours, DateTime utcNow)
    {
        if (hours < UntilEnabled || hours > MaxHours) throw new ArgumentOutOfRangeException("hours");
        Save(hours > 0 ? utcNow.AddHours(hours).Ticks : hours);
    }

    private void Save(long value)
    {
        if (path != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string pending = path + ".tmp";
            File.WriteAllText(pending, value.ToString(CultureInfo.InvariantCulture));
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        until = value;
    }
}

internal sealed class FreeLanguages
{
    public readonly bool Enabled;
    public readonly List<string> Codes;

    public FreeLanguages(bool enabled, List<string> codes)
    {
        Enabled = enabled;
        Codes = codes ?? new List<string>();
    }

    // The set the playback reader checks; empty while the feature is off.
    public HashSet<string> ActiveCodes()
    {
        return Enabled ? new HashSet<string>(Codes) : new HashSet<string>();
    }

    public static List<string> Parse(string text)
    {
        var codes = new List<string>();
        if (text == null) return codes;
        foreach (string part in text.Split(',', ';', ' ', '\t'))
        {
            string code = ChromePlayback.NormalizeLanguage(part);
            if (code != "" && !codes.Contains(code)) codes.Add(code);
        }
        return codes;
    }

    public static FreeLanguages Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                bool enabled;
                if (lines.Length >= 1 && Boolean.TryParse(lines[0], out enabled))
                    return new FreeLanguages(enabled, Parse(lines.Length > 1 ? lines[1] : ""));
                SettingsProblems.Report(path, "free languages are off");
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "free languages are off"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "free languages are off"); }
        return new FreeLanguages(false, new List<string>());
    }

    public void Save(string path)
    {
        if (path != null) DailyUsage.Write(path, new[] {
            Enabled.ToString(), String.Join(",", Codes.ToArray()) });
    }
}
