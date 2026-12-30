using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

// Settings files that exist but can't be read fall back to the stricter choice
// (limits on, timer enabled) and are reported here so the app can log them.
internal static class SettingsProblems
{
    private static readonly List<string> pending = new List<string>();

    public static void Report(string path, string fallback, string problem = "could not be read")
    {
        lock (pending) pending.Add(Path.GetFileName(path) + " " + problem + ", so " + fallback + ".");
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
    public int BufferMinutes { get; private set; }
    public int SleepAfterMinutes { get { return StartingMinutes + BufferMinutes; } }
    public bool Enabled { get; private set; }

    public TimerDefaults(int startingMinutes, int bufferMinutes, bool enabled = true)
    {
        if (!Valid(startingMinutes, bufferMinutes)) throw new ArgumentException("Invalid timer limits.");
        StartingMinutes = startingMinutes;
        BufferMinutes = bufferMinutes;
        Enabled = enabled;
    }

    public static bool Valid(int startingMinutes, int bufferMinutes)
    {
        return startingMinutes >= 1 && bufferMinutes >= 0 && startingMinutes + bufferMinutes <= MaxMinutes;
    }

    public static TimerDefaults Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                int starting, second;
                bool enabled = true;
                // Current format: session minutes, buffer minutes, enabled, marker.
                // Older files stored the absolute sleep cutoff as the second line
                // (60 then 70); migrate losslessly to 60 + 10 buffer.
                bool current = lines.Length == 4 && lines[3] == "buffer-minutes"
                    && Boolean.TryParse(lines[2], out enabled);
                bool legacy = lines.Length == 2 || (lines.Length == 3 && Boolean.TryParse(lines[2], out enabled));
                if ((current || legacy) && Int32.TryParse(lines[0], out starting)
                    && Int32.TryParse(lines[1], out second))
                {
                    int buffer = current ? second : Math.Max(0, second - starting);
                    if (Valid(starting, buffer)) return new TimerDefaults(starting, buffer, enabled);
                }
                SettingsProblems.Report(path, "the session limit is on at 60 minutes");
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "the session limit is on at 60 minutes"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "the session limit is on at 60 minutes"); }
        return new TimerDefaults(60, 10);
    }

    public void Save(string path)
    {
        if (path == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, new[] {
            StartingMinutes.ToString(CultureInfo.InvariantCulture), BufferMinutes.ToString(CultureInfo.InvariantCulture),
            Enabled.ToString(), "buffer-minutes"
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
        using (var form = Create("Daily limit", "Total game and video time resets at midnight. Buffer: extra time before sleep (0 for none)."))
        {
            form.ClientSize = new Size(DialogWidth, 278);
            var enabled = new CheckBox { Text = "Enable daily limit", Checked = current.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            var hours = Number(form, "Hours per day", 107, 0, 24, 2);
            hours.DecimalPlaces = 2;
            hours.Minimum = 0.02m;
            hours.Increment = 0.25m;
            hours.Value = Math.Round(current.Minutes / 60m, 2);
            var buffer = Number(form, "Buffer (minutes)", 148, 0, TimerDefaults.MaxMinutes, current.BufferMinutes);
            hours.Enabled = buffer.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { hours.Enabled = buffer.Enabled = enabled.Checked; };
            form.Controls.Add(enabled);
            DailyLimitSettings result = null;
            AddButtons(form, delegate {
                int minutes = enabled.Checked ? (int)Math.Round(hours.Value * 60m) : current.Minutes;
                result = new DailyLimitSettings(enabled.Checked, minutes,
                    enabled.Checked ? (int)buffer.Value : current.BufferMinutes);
                form.DialogResult = DialogResult.OK;
            }, top: 224);
            form.ShowDialog();
            return result;
        }
    }

    public static BedtimeSchedule Bedtime(BedtimeSchedule current)
    {
        using (var form = Create("Bedtime schedule", "Use 24-hour local time, such as 22:00. Buffer: extra time before sleep (0 for none)."))
        {
            form.ClientSize = new Size(DialogWidth, 320);
            var enabled = new CheckBox { Text = "Enable bedtime schedule", Checked = current.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            var start = Time(form, "Start", 101, current.Start);
            var end = Time(form, "End", 140, current.End);
            var buffer = Number(form, "Buffer (minutes)", 179, 0, TimerDefaults.MaxMinutes, current.BufferMinutes);
            start.Enabled = end.Enabled = buffer.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { start.Enabled = end.Enabled = buffer.Enabled = enabled.Checked; };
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
                result = new BedtimeSchedule(enabled.Checked, startAt, endAt,
                    enabled.Checked ? (int)buffer.Value : current.BufferMinutes);
                form.DialogResult = DialogResult.OK;
            }, top: 266);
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
        using (var form = Create("Set time remaining", "Applies immediately. The current turn keeps its buffer after Time’s up."))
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
        using (var form = Create("Session limit", "Changes apply now. Time used still counts. Buffer: extra time before sleep (0 for none)."))
        {
            form.ClientSize = new Size(DialogWidth, 264);
            var enabled = new CheckBox { Text = "Enable watch and play limit", Checked = defaults.Enabled,
                Left = 16, Top = 62, Width = ContentWidth, Height = 30 };
            form.Controls.Add(enabled);
            var starting = Number(form, "Session time (minutes)", 103, 1, TimerDefaults.MaxMinutes, defaults.StartingMinutes);
            var buffer = Number(form, "Buffer (minutes)", 145, 0, TimerDefaults.MaxMinutes, defaults.BufferMinutes);
            starting.Enabled = buffer.Enabled = enabled.Checked;
            enabled.CheckedChanged += delegate { starting.Enabled = buffer.Enabled = enabled.Checked; };
            TimerDefaults result = null;
            AddButtons(form, delegate {
                if (enabled.Checked && !TimerDefaults.Valid((int)starting.Value, (int)buffer.Value))
                {
                    MessageBox.Show(form, "Session time plus buffer must be 24 hours or less.");
                    return;
                }
                result = enabled.Checked ? new TimerDefaults((int)starting.Value, (int)buffer.Value)
                    : new TimerDefaults(defaults.StartingMinutes, defaults.BufferMinutes, false);
                form.DialogResult = DialogResult.OK;
            }, top: 210);
            form.ShowDialog();
            return result;
        }
    }

    // One chosen language in the dialog, with its minutes (0 for unlimited).
    internal sealed class LanguageRow
    {
        public readonly LanguageOption Option;
        public int Minutes;
        private readonly string period;

        public LanguageRow(LanguageOption option, int minutes, string period)
        {
            Option = option;
            Minutes = minutes;
            this.period = period;
        }

        public string Name { get { return Option.EnglishName == "" ? Option.Code : Option.EnglishName; } }

        public override string ToString()
        {
            return Name + ": " + (Minutes == 0 ? "unlimited"
                : Minutes + (Minutes == 1 ? " minute " : " minutes ") + period);
        }
    }

    // perTurn is false while the session limit is off: there are no turns then,
    // so a language's time is for the day.
    public static FreeLanguages FreeLanguagesDialog(FreeLanguages current, bool perTurn = true, bool premiumLimited = true)
    {
        using (var form = Create("Bonus languages",
            "Each language you add has its own time, or no limit. Games and videos in every other language "
            + "are premium: they share the session and daily limits. When a language\u2019s own time runs out, its "
            + "videos keep playing and use premium time. Bedtime applies to everything.", 120))
        {
            string period = perTurn ? "a turn" : "a day";
            form.ClientSize = new Size(DialogWidth, 576);
            var enabled = new CheckBox { Text = "Enable bonus languages", Checked = current.Enabled,
                Left = 16, Top = 138, Width = ContentWidth, Height = 30 };
            form.Controls.Add(enabled);

            form.Controls.Add(new Label { Text = "Add a language: type its name or code", Left = 16, Top = 174, Width = ContentWidth, Height = 24 });
            var picker = new ComboBox { AccessibleName = "Add a language: type a language name or code and choose a suggestion",
                Left = 16, Top = 198, Width = 292, DropDownStyle = ComboBoxStyle.DropDown,
                AutoCompleteMode = AutoCompleteMode.None, MaxDropDownItems = 12, IntegralHeight = false };
            var add = new Button { Text = "Add", AccessibleName = "Add language",
                Left = 316, Top = 197, Width = 88, Height = 30 };
            form.Controls.AddRange(new Control[] { picker, add });

            form.Controls.Add(new Label { Text = "Your bonus languages", Left = 16, Top = 238, Width = ContentWidth, Height = 24 });
            var selected = new ListBox { AccessibleName = "Selected bonus languages", Left = 16, Top = 262,
                Width = 292, Height = 92, IntegralHeight = false };
            // Codes saved by older versions show as their language; a code the
            // catalogue does not know is kept (and removable), not dropped.
            foreach (string code in current.Codes)
                selected.Items.Add(new LanguageRow(LanguageCatalog.ForCode(code), current.Limit(code), period));
            var remove = new Button { Text = "Remove", AccessibleName = "Remove selected language",
                Left = 316, Top = 262, Width = 88, Height = 34 };
            form.Controls.AddRange(new Control[] { selected, remove });

            var timeLabel = new Label { Left = 16, Top = 364, Width = ContentWidth, Height = 24 };
            var unlimited = new RadioButton { Text = "Unlimited", Left = 16, Top = 390, Width = 110, Height = 28 };
            var limited = new RadioButton { Text = "Limited to", Left = 130, Top = 390, Width = 104, Height = 28 };
            var minutes = new NumericUpDown { AccessibleName = "Minutes " + period, Left = 236, Top = 391, Width = 66,
                Minimum = 1, Maximum = TimerDefaults.MaxMinutes, Value = FreeLanguages.DefaultMinutes };
            var unit = new Label { Text = "minutes " + period, Left = 306, Top = 394, Width = 110, Height = 24 };
            form.Controls.AddRange(new Control[] { timeLabel, unlimited, limited, minutes, unit });

            var note = new Label { Left = 16, Top = 430, Width = ContentWidth, Height = 78,
                Text = (perTurn ? "A new turn or a five-minute break gives the time back, until the daily limit is used up. "
                        : "The time comes back at midnight. ")
                    + (premiumLimited ? "" : "The session and daily limits are both off, so videos do not stop when it runs out. ")
                    + "Works for Chrome videos. A video whose language can\u2019t be detected counts as premium." };
            form.Controls.Add(note);

            bool showingRow = false;
            Action showRow = delegate {
                var row = selected.SelectedItem as LanguageRow;
                bool usable = enabled.Checked && row != null;
                showingRow = true;
                timeLabel.Text = row != null ? "Time for " + row.Name
                    : selected.Items.Count == 0 ? "Time for each language" : "Choose a language above to set its time";
                unlimited.Checked = row != null && row.Minutes == 0;
                limited.Checked = row != null && row.Minutes > 0;
                minutes.Value = row != null && row.Minutes > 0 ? row.Minutes : FreeLanguages.DefaultMinutes;
                unlimited.Enabled = limited.Enabled = usable;
                minutes.Enabled = usable && row.Minutes > 0;
                remove.Enabled = usable;
                showingRow = false;
            };
            Action saveRow = delegate {
                var row = selected.SelectedItem as LanguageRow;
                if (showingRow || row == null) return;
                row.Minutes = limited.Checked ? (int)minutes.Value : 0;
                minutes.Enabled = limited.Checked;
                // Putting the item back is what makes the list show its new text.
                int index = selected.SelectedIndex;
                showingRow = true;
                selected.Items[index] = row;
                selected.SelectedIndex = index;
                showingRow = false;
            };
            limited.CheckedChanged += delegate { saveRow(); };
            minutes.ValueChanged += delegate { saveRow(); };
            selected.SelectedIndexChanged += delegate { if (!showingRow) showRow(); };

            Func<List<string>> selectedCodes = delegate {
                var codes = new List<string>();
                foreach (LanguageRow row in selected.Items) codes.Add(row.Option.Code);
                return codes;
            };
            bool updatingPicker = false;
            Action refreshSuggestions = delegate {
                if (updatingPicker) return;
                foreach (LanguageOption item in picker.Items)
                    if (item.ToString() == picker.Text) return;
                updatingPicker = true;
                try
                {
                    string text = picker.Text;
                    int caret = picker.SelectionStart;
                    picker.BeginUpdate();
                    picker.Items.Clear();
                    foreach (var option in LanguageCatalog.Suggest(text, selectedCodes()))
                        picker.Items.Add(option);
                    picker.EndUpdate();
                    picker.Text = text;
                    picker.SelectionStart = Math.Min(caret, picker.Text.Length);
                    picker.SelectionLength = 0;
                    if (picker.Focused && text.Trim() != "" && picker.Items.Count > 0 && !picker.DroppedDown)
                    {
                        // Opening the list selects the typed text, so the next
                        // keystroke would replace it; put the caret back.
                        picker.DroppedDown = true;
                        picker.SelectionStart = Math.Min(caret, picker.Text.Length);
                        picker.SelectionLength = 0;
                        Cursor.Current = Cursors.Default;
                    }
                    else if (picker.Items.Count == 0 && picker.DroppedDown)
                        picker.DroppedDown = false;
                }
                finally { updatingPicker = false; }
            };
            Action<LanguageOption> addLanguage = delegate(LanguageOption option) {
                if (option == null) return;
                int existing = selectedCodes().IndexOf(option.Code);
                if (existing < 0) existing = selected.Items.Add(
                    new LanguageRow(option, 0, period));
                selected.SelectedIndex = existing;
                updatingPicker = true;
                picker.SelectedItem = null;
                picker.Text = "";
                picker.DroppedDown = false;
                updatingPicker = false;
                refreshSuggestions();
                picker.Focus();
            };
            // Returns false when typed text matches no language, so Apply can
            // stop instead of silently dropping what the parent typed.
            Func<bool> addTyped = delegate {
                string text = picker.Text.Trim();
                if (text == "") return true;
                var option = picker.SelectedItem as LanguageOption
                    ?? LanguageCatalog.ResolveExact(text, null);
                if (option == null)
                {
                    MessageBox.Show(form, "Choose a language from the suggestions, such as Hebrew or he. "
                        + "\"" + text + "\" is not a language name or code we know.");
                    picker.Focus();
                    picker.SelectAll();
                    return false;
                }
                addLanguage(option);
                return true;
            };
            picker.TextChanged += delegate { refreshSuggestions(); };
            picker.SelectionChangeCommitted += delegate { addLanguage(picker.SelectedItem as LanguageOption); };
            picker.KeyDown += delegate(object sender, KeyEventArgs e) {
                // With the list open and nothing highlighted, Enter would only
                // close the list; add what was typed instead.
                if (e.KeyCode == Keys.Enter && (!picker.DroppedDown || picker.SelectedIndex < 0))
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    picker.DroppedDown = false;
                    addTyped();
                }
            };
            // The form's Apply button would take Enter from the picker, saving
            // and closing the dialog, so Enter adds a language while typing.
            // With nothing typed, Enter still applies.
            picker.PreviewKeyDown += delegate(object sender, PreviewKeyDownEventArgs e) {
                if (e.KeyCode == Keys.Enter && (picker.DroppedDown || picker.Text.Trim() != ""))
                    e.IsInputKey = true;
            };
            add.Click += delegate {
                if (picker.Text.Trim() == "")
                {
                    MessageBox.Show(form, "Start typing a language name or code, then choose a suggestion.");
                    picker.Focus();
                    return;
                }
                addTyped();
            };
            Action removeSelected = delegate {
                int index = selected.SelectedIndex;
                if (index < 0) return;
                selected.Items.RemoveAt(index);
                if (selected.Items.Count > 0)
                    selected.SelectedIndex = Math.Min(index, selected.Items.Count - 1);
                showRow();
                refreshSuggestions();
            };
            remove.Click += delegate { removeSelected(); };
            selected.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Delete) { e.Handled = true; removeSelected(); }
            };

            Action syncEnabled = delegate {
                picker.Enabled = add.Enabled = selected.Enabled = enabled.Checked;
                showRow();
            };
            enabled.CheckedChanged += delegate { syncEnabled(); };
            if (selected.Items.Count > 0) selected.SelectedIndex = 0;
            syncEnabled();
            refreshSuggestions();

            FreeLanguages result = null;
            AddButtons(form, delegate {
                saveRow(); // Minutes still being typed.
                if (enabled.Checked && !addTyped()) return;
                var codes = selectedCodes();
                if (enabled.Checked && codes.Count == 0)
                {
                    MessageBox.Show(form, "Add at least one language, such as Hebrew.");
                    picker.Focus();
                    return;
                }
                var limits = new Dictionary<string, int>();
                foreach (LanguageRow row in selected.Items) limits[row.Option.Code] = row.Minutes;
                result = new FreeLanguages(enabled.Checked, codes, limits);
                form.DialogResult = DialogResult.OK;
            }, top: 482);
            form.ShowDialog();
            return result;
        }
    }

    private static Form Create(string title, string description, int descriptionHeight = 44)
    {
        var form = new Form {
            Text = title, ClientSize = new Size(DialogWidth, 236), FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, TopMost = true, MaximizeBox = false,
            MinimizeBox = false, Font = new Font("Segoe UI", 10)
        };
        form.Controls.Add(new Label { Text = description, Left = 16, Top = 14, Width = ContentWidth, Height = descriptionHeight });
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
    public readonly int BufferMinutes;

    public DailyLimitSettings(bool enabled, int minutes, int bufferMinutes = DailyUsage.DefaultBufferMinutes)
    {
        Enabled = enabled;
        Minutes = minutes;
        BufferMinutes = bufferMinutes;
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
                int buffer = DailyUsage.DefaultBufferMinutes;
                // Older files have no buffer line; they used the fixed ten minutes.
                if ((lines.Length == 2 || (lines.Length == 3 && Int32.TryParse(lines[2], out buffer)))
                    && Boolean.TryParse(lines[0], out enabled)
                    && Int32.TryParse(lines[1], out minutes) && minutes >= 1 && minutes <= 1440
                    && buffer >= 0 && buffer <= 1440)
                    return new DailyLimitSettings(enabled, minutes, buffer);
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
        if (path != null) DailyUsage.Write(path, new[] { Enabled.ToString(), Minutes.ToString(CultureInfo.InvariantCulture),
            BufferMinutes.ToString(CultureInfo.InvariantCulture) });
    }
}

internal sealed class BedtimeSchedule
{
    public bool Enabled { get; private set; }
    public int Start { get; private set; }
    public int End { get; private set; }
    public int BufferMinutes { get; private set; }

    public BedtimeSchedule(bool enabled, int start, int end, int bufferMinutes = DailyUsage.DefaultBufferMinutes)
    {
        Enabled = enabled;
        Start = start;
        End = end;
        BufferMinutes = bufferMinutes;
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
                int buffer = DailyUsage.DefaultBufferMinutes;
                // Older files have no buffer line; they used the fixed ten minutes.
                if ((lines.Length == 3 || (lines.Length == 4 && Int32.TryParse(lines[3], out buffer)))
                    && Boolean.TryParse(lines[0], out enabled)
                    && Int32.TryParse(lines[1], out start) && Int32.TryParse(lines[2], out end)
                    && start >= 0 && end >= 0 && start < 1440 && end < 1440 && start != end
                    && buffer >= 0 && buffer <= 1440)
                    return new BedtimeSchedule(enabled, start, end, buffer);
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
            End.ToString(CultureInfo.InvariantCulture), BufferMinutes.ToString(CultureInfo.InvariantCulture) });
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }
}

internal sealed class BedtimeGrace
{
    private readonly string path;
    private int window;
    private long deadline;
    private int bufferSeconds;
    private bool unsaved;

    public BedtimeGrace(string path, int bufferMinutes = DailyUsage.DefaultBufferMinutes)
    {
        this.path = path;
        bufferSeconds = Math.Max(0, bufferMinutes) * 60;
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
                    // Two-line files predate the ten-minute buffer: their deadline
                    // was five minutes after bedtime, so shift it by the difference.
                    deadline = lines.Length == 2
                        ? Math.Max(0, Math.Min(DateTime.MaxValue.Ticks,
                            savedDeadline + TimeSpan.FromSeconds(bufferSeconds - 300).Ticks)) : savedDeadline;
                    // Never restore more than the buffer, however the clock
                    // or the file was changed while the timer was closed.
                    deadline = Math.Min(deadline, DateTime.UtcNow.AddSeconds(bufferSeconds).Ticks);
                }
                else SettingsProblems.Report(path, "tonight's bedtime countdown starts again");
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "tonight's bedtime countdown starts again"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "tonight's bedtime countdown starts again"); }
    }

    public bool Started(int key) { return key == window; }

    public void SetBufferMinutes(int bufferMinutes)
    {
        bufferSeconds = Math.Max(0, bufferMinutes) * 60;
    }

    public void Start(int key, DateTime utcNow)
    {
        if (Started(key))
        {
            long latest = utcNow.AddSeconds(bufferSeconds).Ticks;
            if (deadline > latest) { deadline = latest; unsaved = true; }
            // Retry a failed save on every tick, quietly (the first failure
            // was already logged): if the deadline never reached disk, a
            // restart would otherwise renew the whole buffer.
            if (unsaved)
            {
                try { Save(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return;
        }
        window = key;
        deadline = utcNow.AddSeconds(bufferSeconds).Ticks;
        unsaved = true;
        Save();
    }

    // Move the deadline with a backwards clock change so the grace left
    // stays the same instead of growing by the size of the jump.
    public void ShiftDeadline(TimeSpan shift)
    {
        if (deadline == 0) return;
        deadline = Math.Max(0, deadline + shift.Ticks);
        unsaved = true;
        Save();
    }

    private void Save()
    {
        if (path == null) { unsaved = false; return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllLines(pending, new[] { window.ToString(CultureInfo.InvariantCulture),
            deadline.ToString(CultureInfo.InvariantCulture), "buffer deadline" });
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
        unsaved = false;
    }

    public int SecondsRemaining(DateTime utcNow)
    {
        // A deadline more than the buffer length away can only come from the clock
        // being moved (or the buffer being shortened). Pull it back.
        long latest = utcNow.AddSeconds(bufferSeconds).Ticks;
        if (deadline > latest) { deadline = latest; unsaved = true; }
        if (unsaved)
        {
            try { Save(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return (int)Math.Min(bufferSeconds, Math.Ceiling(Math.Max(0, deadline - utcNow.Ticks) / (double)TimeSpan.TicksPerSecond));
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

internal sealed class LanguageOption
{
    public readonly string Code;
    public readonly string EnglishName;
    public readonly string NativeName;

    public LanguageOption(string code, string englishName, string nativeName)
    {
        Code = code;
        EnglishName = englishName;
        NativeName = nativeName ?? "";
    }

    public override string ToString()
    {
        if (EnglishName == "") return Code + " (unknown language code)";
        return NativeName != "" && NativeName != EnglishName
            ? EnglishName + " (" + NativeName + ") — " + Code
            : EnglishName + " — " + Code;
    }
}

// The languages a parent can pick, from the platform's own culture
// data so the repo carries no hand-maintained language table.
internal static class LanguageCatalog
{
    private static List<LanguageOption> all;

    public static List<LanguageOption> All()
    {
        if (all != null) return all;
        var byCode = new Dictionary<string, LanguageOption>();
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.Name == "") continue; // the invariant culture, not a language
            string code = ChromePlayback.NormalizeLanguage(culture.TwoLetterISOLanguageName);
            if (code == "" || byCode.ContainsKey(code)) continue;
            byCode[code] = new LanguageOption(code, culture.EnglishName, culture.NativeName);
        }
        // Legacy Hebrew code "iw" is normalised to "he" everywhere else.
        if (!byCode.ContainsKey("he")) byCode["he"] = new LanguageOption("he", "Hebrew", "עברית");
        all = new List<LanguageOption>(byCode.Values);
        all.Sort(delegate(LanguageOption a, LanguageOption b) {
            return String.Compare(a.EnglishName, b.EnglishName, StringComparison.CurrentCultureIgnoreCase);
        });
        return all;
    }

    // A saved code as a selectable row; unknown codes survive migration.
    public static LanguageOption ForCode(string code)
    {
        string normalized = ChromePlayback.NormalizeLanguage(code);
        foreach (var option in All()) if (option.Code == normalized) return option;
        return new LanguageOption(normalized == "" ? code : normalized, "", "");
    }

    public static List<LanguageOption> Suggest(string query, ICollection<string> excluded)
    {
        return Suggest(query, excluded, All());
    }

    // Matches a code, an English name or a native name, best matches first:
    // exact code, then prefixes, then names containing the text. Accents and
    // case are ignored, so "espanol" finds Spanish.
    public static List<LanguageOption> Suggest(string query, ICollection<string> excluded,
        IEnumerable<LanguageOption> options)
    {
        string text = Fold(query);
        var ranked = new List<KeyValuePair<int, LanguageOption>>();
        foreach (var option in options)
        {
            if (excluded != null && excluded.Contains(option.Code)) continue;
            int rank;
            if (text == "") rank = 5;
            else if (option.Code == text) rank = 0;
            else if (option.Code.StartsWith(text)) rank = 1;
            else if (Fold(option.EnglishName).StartsWith(text)) rank = 2;
            else if (Fold(option.NativeName).StartsWith(text)) rank = 3;
            else if (Fold(option.EnglishName).Contains(text) || Fold(option.NativeName).Contains(text)) rank = 4;
            else continue;
            ranked.Add(new KeyValuePair<int, LanguageOption>(rank, option));
        }
        ranked.Sort(delegate(KeyValuePair<int, LanguageOption> a, KeyValuePair<int, LanguageOption> b) {
            int byRank = a.Key.CompareTo(b.Key);
            return byRank != 0 ? byRank
                : String.Compare(a.Value.EnglishName, b.Value.EnglishName, StringComparison.CurrentCultureIgnoreCase);
        });
        var suggestions = new List<LanguageOption>();
        foreach (var entry in ranked) suggestions.Add(entry.Value);
        return suggestions;
    }

    // Typed text that is exactly a code or a full language name, so pressing
    // Enter or Apply after typing "he" or "Hebrew" works without the mouse.
    // Anything else returns null and is never saved silently.
    public static LanguageOption ResolveExact(string query, ICollection<string> excluded)
    {
        return ResolveExact(query, excluded, All());
    }

    public static LanguageOption ResolveExact(string query, ICollection<string> excluded,
        IEnumerable<LanguageOption> options)
    {
        string text = Fold(query);
        if (text == "") return null;
        string code = ChromePlayback.NormalizeLanguage(query == null ? "" : query.Trim());
        foreach (var option in options)
        {
            if (excluded != null && excluded.Contains(option.Code)) continue;
            if (option.Code == code || Fold(option.EnglishName) == text || Fold(option.NativeName) == text)
                return option;
        }
        return null;
    }

    private static string Fold(string text)
    {
        if (String.IsNullOrWhiteSpace(text)) return "";
        string decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder();
        foreach (char c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) folded.Append(c);
        return folded.ToString();
    }
}

// The parent's bonus languages: each has its own time, or no limit, apart from
// the premium time (the session and daily limits) that every other language and
// all games share. Called free languages before they could have a limit; the
// saved file and the class keep that name.
internal sealed class FreeLanguages
{
    // Where the minutes start once a parent chooses to limit a language. Until
    // then every bonus language is unlimited.
    public const int DefaultMinutes = 30;
    public readonly bool Enabled;
    public readonly List<string> Codes;
    // Minutes by code. A language that is not here is unlimited, which is what
    // every language chosen before limits existed was, and stays.
    private readonly Dictionary<string, int> limits;

    public FreeLanguages(bool enabled, List<string> codes, IDictionary<string, int> limits = null)
    {
        Enabled = enabled;
        Codes = codes ?? new List<string>();
        this.limits = new Dictionary<string, int>();
        if (limits == null) return;
        foreach (var limit in limits)
            if (Codes.Contains(limit.Key) && limit.Value > 0)
                this.limits[limit.Key] = Math.Min(TimerDefaults.MaxMinutes, limit.Value);
    }

    // Minutes, or 0 for no limit.
    public int Limit(string code)
    {
        int minutes;
        return limits.TryGetValue(code, out minutes) ? minutes : 0;
    }

    // The set the playback reader checks; empty while the feature is off.
    public HashSet<string> ActiveCodes()
    {
        return Enabled ? new HashSet<string>(Codes) : new HashSet<string>();
    }

    // The ending for a warning that premium time is running out. The caller
    // passes the languages that still have time left. Bedtime and a parent's
    // stop apply to every video, so their warnings never carry it.
    public static string SwitchHint(ICollection<string> codes)
    {
        return codes.Count == 0 ? "" : "To keep watching, switch to a video in " + Either(codes) + ".";
    }

    // The same, for a warning that comes too late to switch before the PC sleeps.
    public static string AfterSleepHint(ICollection<string> codes)
    {
        return codes.Count == 0 ? "" : "After that, you can still watch videos in " + Either(codes) + ".";
    }

    public static string Name(string code)
    {
        string name = LanguageCatalog.ForCode(code).EnglishName;
        return name == "" ? code : name;
    }

    // "Hebrew", "Hebrew or Spanish", "Hebrew, Spanish or Russian".
    public static string Either(ICollection<string> codes)
    {
        var names = new List<string>();
        foreach (string code in codes) names.Add(Name(code));
        if (names.Count == 0) return "";
        string last = names[names.Count - 1];
        names.RemoveAt(names.Count - 1);
        return names.Count == 0 ? last : String.Join(", ", names.ToArray()) + " or " + last;
    }

    // "Hebrew 30 min, Spanish unlimited", for the panel and the usage log.
    public string Describe()
    {
        var parts = new List<string>();
        foreach (string code in Codes)
            parts.Add(Name(code) + (Limit(code) == 0 ? " unlimited" : " " + Limit(code) + " min"));
        return String.Join(", ", parts.ToArray());
    }

    // A hint as the next sentence of a spoken warning.
    public static string Say(string warning, string hint)
    {
        return hint == "" ? warning : warning.TrimEnd('.') + ". " + hint;
    }

    // A hint on its own line under the countdown's message.
    public static string Show(string message, string hint)
    {
        return hint == "" ? message : message + "\n" + hint;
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

    private static Dictionary<string, int> ParseLimits(string text)
    {
        var minutes = new Dictionary<string, int>();
        foreach (string part in text.Split(','))
        {
            string[] fields = part.Split('=');
            int value;
            if (fields.Length == 2 && Int32.TryParse(fields[1], out value) && value > 0)
                minutes[ChromePlayback.NormalizeLanguage(fields[0])] = value;
        }
        return minutes;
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
                    return new FreeLanguages(enabled, Parse(lines.Length > 1 ? lines[1] : ""),
                        ParseLimits(lines.Length > 2 ? lines[2] : ""));
                SettingsProblems.Report(path, "bonus languages are off");
            }
        }
        catch (IOException) { SettingsProblems.Report(path, "bonus languages are off"); }
        catch (UnauthorizedAccessException) { SettingsProblems.Report(path, "bonus languages are off"); }
        return new FreeLanguages(false, new List<string>());
    }

    public void Save(string path)
    {
        // The limits have their own line, so an older version still reads the rest.
        var minutes = new List<string>();
        foreach (var limit in limits) minutes.Add(limit.Key + "=" + limit.Value.ToString(CultureInfo.InvariantCulture));
        if (path != null) DailyUsage.Write(path, new[] {
            Enabled.ToString(), String.Join(",", Codes.ToArray()), String.Join(",", minutes.ToArray()) });
    }
}
