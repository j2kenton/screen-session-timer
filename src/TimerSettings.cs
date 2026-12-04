using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

internal sealed class TimerDefaults
{
    public const int MaxMinutes = 1440;
    public int StartingMinutes { get; private set; }
    public int SleepAfterMinutes { get; private set; }

    public TimerDefaults(int startingMinutes, int sleepAfterMinutes)
    {
        if (!Valid(startingMinutes, sleepAfterMinutes)) throw new ArgumentException("Invalid timer limits.");
        StartingMinutes = startingMinutes;
        SleepAfterMinutes = sleepAfterMinutes;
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
                if (lines.Length == 2 && Int32.TryParse(lines[0], out starting)
                    && Int32.TryParse(lines[1], out sleep) && Valid(starting, sleep))
                    return new TimerDefaults(starting, sleep);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new TimerDefaults(60, 70);
    }

    public void Save(string path)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, new[] {
            StartingMinutes.ToString(CultureInfo.InvariantCulture), SleepAfterMinutes.ToString(CultureInfo.InvariantCulture)
        });
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }
}

internal static class TimerSettingsDialog
{
    public static int? DisableTimer()
    {
        using (var form = Create("Disable timer", "Disable for"))
        {
            var hours = new TextBox { Text = "1", TextAlign = HorizontalAlignment.Center, Left = 64,
                Top = 57, Width = 62, AccessibleName = "Hours" };
            var minus = new Button { Text = "−", Left = 16, Top = 55, Width = 40, Height = 28, AccessibleName = "Decrease hours" };
            var plus = new Button { Text = "+", Left = 134, Top = 55, Width = 40, Height = 28, AccessibleName = "Increase hours" };
            var unit = new Label { Text = "hours", Left = 184, Top = 59, Width = 120, Height = 24 };
            var indefinitely = new Button { Text = "Disable until I turn it back on", Left = 16, Top = 101, Width = 333, Height = 31 };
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
            var minutes = Number(form, "Minutes remaining", 70, 0, TimerDefaults.MaxMinutes, seconds / 60);
            var part = Number(form, "Seconds remaining", 108, 0, 59, seconds % 60);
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
        using (var form = Create("Default limits", "These limits apply when a new turn starts. Enter both times in minutes."))
        {
            var starting = Number(form, "Time’s up after", 70, 1, TimerDefaults.MaxMinutes, defaults.StartingMinutes);
            var sleep = Number(form, "Sleep after (total)", 108, 1, TimerDefaults.MaxMinutes, defaults.SleepAfterMinutes);
            TimerDefaults result = null;
            AddButtons(form, delegate {
                if (!TimerDefaults.Valid((int)starting.Value, (int)sleep.Value))
                {
                    MessageBox.Show(form, "Sleep after must be at or after Time’s up.");
                    return;
                }
                result = new TimerDefaults((int)starting.Value, (int)sleep.Value);
                form.DialogResult = DialogResult.OK;
            });
            form.ShowDialog();
            return result;
        }
    }

    private static Form Create(string title, string description)
    {
        var form = new Form {
            Text = title, ClientSize = new Size(365, 200), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, TopMost = true, MaximizeBox = false,
            MinimizeBox = false, Font = new Font("Segoe UI", 10)
        };
        form.Controls.Add(new Label { Text = description, Left = 16, Top = 14, Width = 333, Height = 44 });
        return form;
    }

    private static NumericUpDown Number(Form form, string label, int top, int min, int max, int value)
    {
        form.Controls.Add(new Label { Text = label, Left = 16, Top = top + 4, Width = 205, Height = 25 });
        var input = new NumericUpDown {
            AccessibleName = label, Left = 238, Top = top, Width = 111, Height = 28,
            Minimum = min, Maximum = max, Value = value
        };
        form.Controls.Add(input);
        return input;
    }

    private static void AddButtons(Form form, Action apply, string label = "Apply")
    {
        var cancel = new Button { Text = "Cancel", Left = 259, Top = 153, Width = 90, Height = 29, DialogResult = DialogResult.Cancel };
        var submit = new Button { Text = label, Left = 161, Top = 153, Width = 90, Height = 29 };
        submit.Click += delegate { apply(); };
        form.Controls.AddRange(new Control[] { submit, cancel });
        form.AcceptButton = submit;
        form.CancelButton = cancel;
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
            if (File.Exists(path) && Int64.TryParse(File.ReadAllText(path), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out saved) && saved >= UntilEnabled && saved <= DateTime.MaxValue.Ticks)
                until = saved;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public bool IsDisabled(DateTime utcNow) { return until == UntilEnabled || until > utcNow.Ticks; }

    public string Description()
    {
        return until == UntilEnabled ? "Disabled until you turn it back on"
            : "Disabled until " + new DateTime(until, DateTimeKind.Utc).ToLocalTime().ToString("g");
    }

    public void Set(int hours, DateTime utcNow)
    {
        if (hours < UntilEnabled || hours > MaxHours) throw new ArgumentOutOfRangeException("hours");
        long value = hours > 0 ? utcNow.AddHours(hours).Ticks : hours;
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
