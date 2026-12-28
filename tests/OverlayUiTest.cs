using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class OverlayUiTest
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var overlay = new TimerOverlay(OverlayCorner.TopRight))
            {
                overlay.Display(IntPtr.Zero, "Roblox  36:52", "In experience", false);
                Application.DoEvents();
                var buttons = overlay.Controls.OfType<Button>().ToDictionary(control => control.AccessibleName);
                Check(buttons.Count == 6, "Four arrow buttons and two window controls must be present.");
                var left = buttons["Move overlay left"].Bounds;
                var right = buttons["Move overlay right"].Bounds;
                var up = buttons["Move overlay up"].Bounds;
                var down = buttons["Move overlay down"].Bounds;
                Check(left.Top == 0 && left.Bottom == overlay.ClientSize.Height
                      && right.Top == 0 && right.Bottom == overlay.ClientSize.Height,
                    "The left and right buttons must fill the full height.");
                Check(up.Left == left.Right && up.Right == right.Left
                      && down.Left == left.Right && down.Right == right.Left,
                    "The vertical arrows must fit between the full-height side buttons.");
                Check(!buttons["Move overlay up"].Enabled && !buttons["Move overlay right"].Enabled
                      && buttons["Move overlay down"].Enabled && buttons["Move overlay left"].Enabled,
                    "Only left and down are available in the top-right corner.");
                var minimize = buttons["Hide until next warning"];
                var close = buttons["End turn (parent PIN)"];
                Check(minimize.Width >= 32 && minimize.Height >= 26 && close.Width >= 32,
                    "The two window controls should have generous click targets.");
                int hides = 0, ends = 0, panels = 0;
                overlay.HideRequested += delegate { hides++; };
                overlay.EndTurnRequested += delegate { ends++; };
                overlay.PanelRequested += delegate { panels++; };
                minimize.PerformClick();
                close.PerformClick();
                Check(hides == 1 && ends == 1, "Minimize and close should send distinct actions.");
                Check(panels == 0, "The window buttons must not also open the parent panel.");
                Check(buttons.Values.All(button => button.TabStop),
                    "Overlay buttons stay in the tab order for keyboard and screen-reader users.");
                Check(overlay.AccessibleName.Contains("parent controls"),
                    "The countdown itself announces that clicking it opens parent controls.");
                Save(overlay, args[0]);
                var area = Screen.PrimaryScreen.WorkingArea;
                var start = overlay.Location;
                buttons["Move overlay left"].PerformClick();
                Check(overlay.Location == start, "The slide must start from the visible location.");
                WaitForAnimation();
                Check(overlay.Location == OverlayPosition.Anchor(OverlayCorner.TopLeft, area, overlay.Size),
                    "The left arrow must slide to the top-left corner.");
                Check(buttons["Move overlay right"].Enabled && buttons["Move overlay down"].Enabled
                      && !buttons["Move overlay left"].Enabled && !buttons["Move overlay up"].Enabled,
                    "The available arrows must update after a move.");
                buttons["Move overlay down"].PerformClick();
                WaitForAnimation();
                Check(overlay.Location == OverlayPosition.Anchor(OverlayCorner.BottomLeft, area, overlay.Size),
                    "The down arrow must slide to the bottom-left corner.");
                overlay.Display(IntPtr.Zero, "Time’s up", "Computer will sleep in 10s", true, false);
                overlay.Pulse();
                Check(!minimize.Enabled && close.Enabled, "Final countdown keeps minimize disabled and leaves parent close available.");
                Save(overlay, args[1]);
                var usual = overlay.Size;
                overlay.Display(IntPtr.Zero, "Buffer time", "The computer will sleep in 10 minutes\n"
                    + "To keep watching, switch to a video in Hebrew or Spanish.", true);
                var detail = overlay.Controls.OfType<Label>().Single(label => label.Text.Contains("Hebrew"));
                Check(overlay.Height > usual.Height && overlay.Width == usual.Width
                      && detail.Bottom <= buttons["Move overlay down"].Top
                      && buttons["Move overlay down"].Bottom == overlay.ClientSize.Height
                      && buttons["Move overlay left"].Height == overlay.ClientSize.Height,
                    "A longer warning must make the countdown taller, with its arrows still around it.");
                Check(detail.Height >= detail.GetPreferredSize(new Size(detail.Width, 0)).Height,
                    "The names of the bonus languages must not be cut off.");
                Check(overlay.Location == OverlayPosition.Anchor(OverlayCorner.BottomLeft, area, overlay.Size),
                    "A taller countdown must stay in its corner.");
                Save(overlay, Path.Combine(args[2], "overlay-bonus-language.png"));
                overlay.Display(IntPtr.Zero, "Roblox  36:52", "In experience", false);
                Check(overlay.Size == usual
                      && overlay.Location == OverlayPosition.Anchor(OverlayCorner.BottomLeft, area, usual),
                    "The countdown must return to its usual size.");
            }
            TestTimingDialogs(args[2]);
            TestTrackingDisable(args[2]);
            TestBedtime(args[2]);
            TestDailyLimit(args[2]);
            Console.WriteLine("PASSED: overlay controls, parent timing dialogs, timer disable modes, bedtime and daily grace, and limit priority.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void TestTimingDialogs(string previewDirectory)
    {
        var catalogue = new[] {
            new LanguageOption("he", "Hebrew", "עברית"),
            new LanguageOption("es", "Spanish", "español"),
            new LanguageOption("en", "English", "English"),
            new LanguageOption("haw", "Hawaiian", "ʻŌlelo Hawaiʻi")
        };
        Check(LanguageCatalog.Suggest("he", null, catalogue)[0].Code == "he",
            "An exact code should be the first suggestion.");
        Check(LanguageCatalog.Suggest("HEB", null, catalogue).Single().Code == "he",
            "A name prefix should suggest its language, ignoring case.");
        Check(LanguageCatalog.Suggest("espanol", null, catalogue).Single().Code == "es",
            "A native name should match without its accents.");
        Check(LanguageCatalog.Suggest("עבר", null, catalogue).Single().Code == "he",
            "A native-name prefix should suggest its language.");
        Check(LanguageCatalog.Suggest("he", new[] { "he" }, catalogue).All(option => option.Code != "he"),
            "Already-selected languages should not be suggested again.");
        Check(LanguageCatalog.ResolveExact("Spanish", null, catalogue).Code == "es"
            && LanguageCatalog.ResolveExact("es-MX", null, catalogue).Code == "es",
            "A full name or a regional code should resolve exactly.");
        Check(LanguageCatalog.ResolveExact("klingon", null, catalogue) == null
            && LanguageCatalog.ResolveExact("spa", null, catalogue) == null,
            "Unmatched or partial typed text should never resolve silently.");
        Check(LanguageCatalog.ForCode("he").EnglishName == "Hebrew"
            && LanguageCatalog.ForCode("zz").ToString().Contains("zz"),
            "Saved codes should show as languages, and unknown codes should survive.");
        Check(LanguageCatalog.All().All(option => option.Code != "iv" && option.EnglishName.IndexOf("Invariant") < 0),
            "The invariant culture is not a language to pick.");
        Exception failure = null;
        using (var automation = new Timer { Interval = 80 })
        {
            var steps = new System.Collections.Generic.Queue<Action<Form>>();
            steps.Enqueue(form => {
                Check(form.Text == "Set time remaining", "Expected the remaining-time dialog.");
                var fields = form.Controls.OfType<NumericUpDown>().ToArray();
                Check(fields[0].Value == 15 && fields[1].Value == 20, "Display the current countdown first.");
                fields[0].Value = 27;
                fields[1].Value = 15;
                Save(form, Path.Combine(previewDirectory, "set-time-remaining.png"));
            });
            steps.Enqueue(form => {
                Check(form.Text == "Session limit", "Expected the session limit dialog.");
                var fields = form.Controls.OfType<NumericUpDown>().ToArray();
                Check(fields[0].Value == 60 && fields[1].Value == 10, "Show session time plus buffer, not 60/70.");
                fields[0].Value = 35;
                fields[1].Value = 7;
                Save(form, Path.Combine(previewDirectory, "default-limits.png"));
            });
            automation.Tick += delegate {
                var form = Application.OpenForms.Cast<Form>().SingleOrDefault();
                if (form == null) return;
                automation.Stop();
                try { steps.Dequeue()(form); form.AcceptButton.PerformClick(); }
                catch (Exception error) { failure = error; form.Close(); }
            };
            automation.Start();
            int? remaining = TimerSettingsDialog.Remaining(920);
            if (failure != null) throw failure;
            Check(remaining == 1635, "Apply the entered minutes and seconds.");
            automation.Start();
            var defaults = TimerSettingsDialog.Defaults(new TimerDefaults(60, 10));
            if (failure != null) throw failure;
            Check(defaults != null && defaults.StartingMinutes == 35 && defaults.BufferMinutes == 7
                && defaults.SleepAfterMinutes == 42,
                "Apply session time and buffer separately.");
            steps.Enqueue(form => {
                var enabled = form.Controls.OfType<CheckBox>().Single();
                Check(enabled.Checked, "Existing watch limits should remain enabled by default.");
                enabled.Checked = false;
                Check(form.Controls.OfType<NumericUpDown>().All(input => !input.Enabled),
                    "Watch limit fields should be disabled when the limit is off.");
            });
            automation.Start();
            var off = TimerSettingsDialog.Defaults(defaults);
            if (failure != null) throw failure;
            Check(off != null && !off.Enabled && off.StartingMinutes == 35 && off.SleepAfterMinutes == 42,
                "Disabling the watch limit should preserve its configured times.");
            steps.Enqueue(form => {
                Check(form.Text == "Daily limit", "Expected the daily limit dialog.");
                var toggle = form.Controls.OfType<CheckBox>().Single();
                var fields = form.Controls.OfType<NumericUpDown>().ToArray();
                var hours = fields[0];
                Check(!toggle.Checked && !hours.Enabled && !fields[1].Enabled && fields[1].Value == 10,
                    "The daily limit is independently off by default, with a ten-minute buffer.");
                toggle.Checked = true;
                hours.Value = 1.5m;
                fields[1].Value = 0;
                Save(form, Path.Combine(previewDirectory, "daily-limit.png"));
            });
            automation.Start();
            var daily = TimerSettingsDialog.DailyLimit(new DailyLimitSettings(false, 120));
            if (failure != null) throw failure;
            Check(daily != null && daily.Enabled && daily.Minutes == 90 && daily.BufferMinutes == 0,
                "The daily limit should accept fractional hours and a zero buffer.");
            steps.Enqueue(form => {
                Check(form.Text == "Bonus languages", "Expected the bonus languages dialog.");
                foreach (var label in form.Controls.OfType<Label>())
                    Check(TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, Int32.MaxValue),
                        TextFormatFlags.WordBreak).Height <= label.Height, "Dialog text is cut off: " + label.Text);
                form.Controls.OfType<CheckBox>().Single().Checked = true;
                var picker = form.Controls.OfType<ComboBox>().Single();
                picker.Text = "heb";
                Check(picker.Items.Cast<LanguageOption>().Any(option => option.Code == "he"),
                    "Typing a name prefix should suggest Hebrew.");
                picker.Text = "he";
                form.Controls.OfType<Button>().Single(button => button.AccessibleName == "Add language").PerformClick();
                picker.Text = "Spanish";
                form.Controls.OfType<Button>().Single(button => button.AccessibleName == "Add language").PerformClick();
                var selected = form.Controls.OfType<ListBox>().Single();
                var unlimited = form.Controls.OfType<RadioButton>().Single(button => button.Text == "Unlimited");
                var limited = form.Controls.OfType<RadioButton>().Single(button => button.Text == "Limited to");
                var minutes = form.Controls.OfType<NumericUpDown>().Single();
                Check(selected.Items.Cast<object>().Select(row => row.ToString())
                        .SequenceEqual(new[] { "Hebrew: unlimited", "Spanish: unlimited" })
                    && selected.SelectedIndex == 1 && unlimited.Checked && !minutes.Enabled,
                    "Chosen suggestions should become the selected languages, each unlimited until a parent limits it.");
                limited.Checked = true;
                Check(selected.Items[1].ToString() == "Spanish: 30 minutes a turn" && minutes.Enabled,
                    "A language can be limited.");
                unlimited.Checked = true;
                Check(selected.Items[1].ToString() == "Spanish: unlimited" && !minutes.Enabled,
                    "A language can go back to unlimited.");
                selected.SelectedIndex = 0;
                Check(unlimited.Checked, "Each language shows its own time.");
                limited.Checked = true;
                minutes.Value = 45;
                Check(selected.Items[0].ToString() == "Hebrew: 45 minutes a turn" && selected.Items[1].ToString() == "Spanish: unlimited",
                    "Changing one language's time leaves the others alone.");
                Save(form, Path.Combine(previewDirectory, "bonus-languages.png"));
                selected.SelectedIndex = 1;
                form.Controls.OfType<Button>().Single(button => button.AccessibleName == "Remove selected language").PerformClick();
                Check(selected.SelectedIndex == 0 && minutes.Value == 45, "Removing a language selects the next one.");
                picker.Text = "es-MX";
            });
            automation.Start();
            var languages = TimerSettingsDialog.FreeLanguagesDialog(new FreeLanguages(false, null));
            if (failure != null) throw failure;
            Check(languages != null && languages.Enabled && String.Join(",", languages.Codes.ToArray()) == "he,es"
                && languages.Limit("he") == 45 && languages.Limit("es") == 0,
                "The languages picker adds by code and name, removes, and resolves a regional code on Apply.");
            steps.Enqueue(form => {
                Check(form.Controls.OfType<ListBox>().Single().Items[0].ToString() == "Hebrew: unlimited"
                    && form.Controls.OfType<RadioButton>().Single(button => button.Text == "Unlimited").Checked,
                    "A language chosen before limits existed stays unlimited.");
                form.Controls.OfType<RadioButton>().Single(button => button.Text == "Limited to").Checked = true;
                Check(form.Controls.OfType<ListBox>().Single().Items[0].ToString() == "Hebrew: 30 minutes a day",
                    "With the session limit off, the time is for the day.");
            });
            automation.Start();
            languages = TimerSettingsDialog.FreeLanguagesDialog(
                new FreeLanguages(true, new System.Collections.Generic.List<string> { "he" }), false);
            if (failure != null) throw failure;
            Check(languages.Limit("he") == 30, "An unlimited language can be given a limit.");
            steps.Enqueue(form => {
                Check(form.Text == "Bedtime schedule", "Expected the bedtime dialog.");
                var originalFont = form.Font;
                using (var largeFont = new Font(originalFont.FontFamily, 12.5f))
                {
                    form.Font = largeFont;
                    Application.DoEvents();
                    var start = form.Controls.OfType<TextBox>().Single(input => input.AccessibleName == "Start");
                    var end = form.Controls.OfType<TextBox>().Single(input => input.AccessibleName == "End");
                    Check(start.Text == "22:00" && end.Text == "07:00", "Both complete 24-hour times should be visible.");
                    foreach (var field in new[] { start, end })
                    {
                        Check(form.ClientRectangle.Contains(field.Bounds)
                            && TextRenderer.MeasureText(field.Text, field.Font).Width + 16 < field.ClientSize.Width,
                            "The bedtime fields should fit all digits at a larger text size.");
                    }
                    Save(form, Path.Combine(previewDirectory, "bedtime-larger-text.png"));
                    var buffer = form.Controls.OfType<NumericUpDown>().Single();
                    Check(buffer.Value == 10, "Bedtime defaults to a ten-minute buffer.");
                    buffer.Value = 25;
                    start.Text = "23:15";
                    end.Text = "6:30";
                    form.Font = originalFont;
                }
            });
            automation.Start();
            var bedtime = TimerSettingsDialog.Bedtime(new BedtimeSchedule(true, 22 * 60, 7 * 60));
            if (failure != null) throw failure;
            Check(bedtime != null && bedtime.Start == 23 * 60 + 15 && bedtime.End == 6 * 60 + 30
                && bedtime.BufferMinutes == 25,
                "Both bedtime values and its separate buffer should save, including a single-digit hour.");
        }
    }

    private static void TestBedtime(string directory)
    {
        string schedulePath = Path.Combine(directory, Guid.NewGuid() + ".bedtime");
        string gracePath = Path.Combine(directory, Guid.NewGuid() + ".grace");
        string limitsPath = Path.Combine(directory, Guid.NewGuid() + ".limits");
        var night = new DateTime(2025, 1, 1, 22, 0, 0);
        var firstUse = new DateTime(2025, 1, 1, 23, 58, 0, DateTimeKind.Utc);
        try
        {
            Check(BedtimeSchedule.Load(schedulePath).Window(night) == 0, "Bedtime is off by default.");
            new BedtimeSchedule(true, 22 * 60, 7 * 60).Save(schedulePath);
            var schedule = BedtimeSchedule.Load(schedulePath);
            int key = schedule.Window(night);
            Check(key == 20250101 && schedule.Window(night.AddMinutes(-1)) == 0
                && schedule.Window(night.AddHours(3)) == key && schedule.Window(night.AddHours(9)) == 0,
                "Midnight keeps the same window and the end time is excluded.");
            int nextKey = schedule.Window(night.AddDays(1));
            Check(nextKey == 20250102 && new BedtimeSchedule(true, 12 * 60, 15 * 60).Window(night.AddHours(-9)) == key,
                "Next night's window is distinct and same-day schedules work.");
            Check(schedule.UpcomingStart(night.AddMinutes(-10)) == night
                && !schedule.UpcomingStart(night.AddHours(2)).HasValue
                && schedule.UpcomingStart(night.AddHours(9)) == night.AddDays(1),
                "The advance countdown targets the next start only outside bedtime.");
            File.WriteAllLines(limitsPath, new[] { "35", "42" });
            var migrated = TimerDefaults.Load(limitsPath);
            Check(migrated.Enabled && migrated.StartingMinutes == 35 && migrated.BufferMinutes == 7,
                "Existing 35/42 settings migrate to 35 + 7 buffer.");
            File.WriteAllLines(schedulePath, new[] { "True", "1320", "420" });
            Check(BedtimeSchedule.Load(schedulePath).BufferMinutes == 10,
                "An old bedtime file keeps the fixed ten-minute buffer.");
            new BedtimeSchedule(true, 22 * 60, 7 * 60, 0).Save(schedulePath);
            Check(BedtimeSchedule.Load(schedulePath).BufferMinutes == 0, "A zero bedtime buffer persists.");
            new TimerDefaults(35, 7, false).Save(limitsPath);
            Check(!TimerDefaults.Load(limitsPath).Enabled && BedtimeSchedule.Load(schedulePath).Window(night) == key,
                "Disabling the watch limit should preserve bedtime.");
            new BedtimeSchedule(false, schedule.Start, schedule.End, schedule.BufferMinutes).Save(schedulePath);
            new TimerDefaults(35, 7, true).Save(limitsPath);
            Check(TimerDefaults.Load(limitsPath).Enabled && BedtimeSchedule.Load(schedulePath).Window(night) == 0,
                "Disabling bedtime should leave the watch limit usable.");
            var grace = new BedtimeGrace(gracePath);
            grace.Start(key, firstUse);
            Check(grace.SecondsRemaining(firstUse) == 600, "First use starts ten minutes of bedtime grace.");
            grace = new BedtimeGrace(gracePath);
            grace.Start(key, firstUse.AddMinutes(3));
            Check(grace.SecondsRemaining(firstUse.AddMinutes(3)) == 420
                && grace.SecondsRemaining(firstUse.AddMinutes(10)) == 0,
                "Resuming after midnight or restarting the app cannot renew the grace period.");
            grace.Start(nextKey, firstUse.AddDays(1));
            Check(grace.SecondsRemaining(firstUse.AddDays(1)) == 600, "The next night gets ten fresh minutes.");
            File.WriteAllLines(gracePath, new[] { "20250101", firstUse.AddMinutes(5).Ticks.ToString() });
            Check(new BedtimeGrace(gracePath).SecondsRemaining(firstUse.AddMinutes(6)) == 240,
                "An existing bedtime deadline should get the new total grace without restarting it.");
            File.WriteAllLines(gracePath, new[] { "20250101", firstUse.AddYears(1).Ticks.ToString(), "10-minute grace" });
            var moved = new BedtimeGrace(gracePath);
            Check(moved.SecondsRemaining(firstUse) == 600 && moved.SecondsRemaining(firstUse.AddMinutes(4)) == 360
                && new BedtimeGrace(gracePath).SecondsRemaining(firstUse.AddMinutes(10)) == 0,
                "A deadline saved far ahead by a moved clock is pulled back to ten minutes and keeps counting down.");
            File.WriteAllText(schedulePath, "not a schedule");
            File.WriteAllText(limitsPath, "garbage");
            SettingsProblems.Drain();
            var fallback = BedtimeSchedule.Load(schedulePath);
            Check(fallback.Enabled && fallback.Start == 22 * 60 && fallback.End == 7 * 60 && TimerDefaults.Load(limitsPath).Enabled,
                "Unreadable bedtime and limit files fall back to limits that are on.");
            Check(SettingsProblems.Drain().Count == 2, "Unreadable settings files are reported for the log.");
            File.Delete(schedulePath);
            BedtimeSchedule.Load(schedulePath);
            Check(SettingsProblems.Drain().Count == 0, "A missing settings file is not a problem.");
            File.WriteAllLines(gracePath, new[] { key.ToString(CultureInfo.InvariantCulture),
                DateTime.UtcNow.AddHours(1).Ticks.ToString(CultureInfo.InvariantCulture), "10-minute grace" });
            var clampedGrace = new BedtimeGrace(gracePath);
            clampedGrace.Start(key, DateTime.UtcNow);
            Check(clampedGrace.SecondsRemaining(DateTime.UtcNow) <= 600
                && clampedGrace.SecondsRemaining(DateTime.UtcNow) > 590,
                "A bedtime grace deadline further out than ten minutes is clamped on load.");
            var customGrace = new BedtimeGrace(gracePath, 3);
            customGrace.Start(nextKey, firstUse);
            Check(customGrace.SecondsRemaining(firstUse) == 180, "A three-minute bedtime buffer counts three minutes.");
            customGrace.SetBufferMinutes(0);
            Check(customGrace.SecondsRemaining(firstUse) == 0, "Shortening the bedtime buffer to zero ends the buffer.");

            // A file where the settings folder should be makes the first save fail.
            var blocker = Path.Combine(directory, Guid.NewGuid().ToString());
            File.WriteAllText(blocker, "");
            var retryPath = Path.Combine(blocker, "bedtime-grace.settings");
            var retryGrace = new BedtimeGrace(retryPath);
            bool firstSaveFailed = false;
            try { retryGrace.Start(key, firstUse); }
            catch (IOException) { firstSaveFailed = true; }
            File.Delete(blocker);
            retryGrace.Start(key, firstUse.AddMinutes(1));
            Check(firstSaveFailed && File.Exists(retryPath)
                && new BedtimeGrace(retryPath).SecondsRemaining(firstUse.AddMinutes(1)) == 540,
                "A bedtime deadline that failed to save is saved on a later tick, so a restart keeps it.");
            File.Delete(retryPath);
            Directory.Delete(blocker);
        }
        finally
        {
            File.Delete(schedulePath);
            File.Delete(gracePath);
            File.Delete(limitsPath);
        }
    }

    private static void TestDailyLimit(string directory)
    {
        var usagePath = Path.Combine(directory, Guid.NewGuid() + ".usage");
        var settingsPath = Path.Combine(directory, Guid.NewGuid() + ".daily");
        var wall = new DateTimeOffset(2025, 1, 1, 22, 0, 0, TimeSpan.Zero);
        try
        {
            Check(!DailyLimitSettings.Load(settingsPath).Enabled, "Daily limit is off by default.");
            File.WriteAllLines(settingsPath, new[] { "True", "75" });
            Check(DailyLimitSettings.Load(settingsPath).BufferMinutes == 10,
                "An old daily file keeps the fixed ten-minute buffer.");
            new DailyLimitSettings(false, 75, 0).Save(settingsPath);
            Check(!DailyLimitSettings.Load(settingsPath).Enabled && DailyLimitSettings.Load(settingsPath).Minutes == 75
                && DailyLimitSettings.Load(settingsPath).BufferMinutes == 0,
                "Disabling the daily cap should preserve its value and zero buffer.");
            File.WriteAllLines(usagePath, new[] { "20250101", "59000", "0" });
            var usage = new DailyUsage(usagePath);
            Check(usage.Update(true, wall, 10, 1).Remaining == 1, "Persisted usage contributes to the daily total.");
            var reached = usage.Update(true, wall.AddSeconds(1), 11, 1);
            Check(reached.Grace && reached.Remaining == 600, "Crossing the total starts ten minutes of grace.");
            Check(usage.Update(false, wall.AddSeconds(2), 12, 1) == null, "Idle activity should never produce a daily cutoff.");
            usage = new DailyUsage(usagePath);
            Check(usage.Update(true, wall.AddMinutes(6).AddSeconds(1), 13, 1).Remaining == 240,
                "Reopening after several minutes preserves the same grace deadline.");
            var expired = usage.Update(true, wall.AddMinutes(12), 14, 1);
            var bedtime = new LimitNotice(LimitKind.Bedtime, 1, 0, 20);
            var session = new LimitNotice(LimitKind.Session, 1, 30, 500);
            Check(LimitNotice.Earlier(LimitNotice.Earlier(session, bedtime), expired).Kind == LimitKind.Daily,
                "An expired daily cutoff wins over both other timers.");
            Check(LimitNotice.Earlier(session, bedtime).Kind == LimitKind.Bedtime
                && LimitNotice.Earlier(session, reached).Kind == LimitKind.Session, "The next threshold or cutoff takes priority.");
            var nextDay = wall.Date.AddDays(1);
            var before = new DateTimeOffset(nextDay.AddMilliseconds(-500), TimeSpan.Zero);
            Check(usage.Update(true, before, 19, 1).Grace, "The old budget applies before midnight.");
            var reset = usage.Update(true, before.AddSeconds(1), 20, 1);
            Check(!reset.Grace && usage.SecondsUsed == 0.5 && reset.Remaining == 59.5,
                "Only usage after midnight counts toward the new day.");
            usage.Update(true, wall, 21, 1);
            Check(usage.SecondsUsed == 1.5, "Setting the clock back must not reset the daily total.");
            File.WriteAllLines(usagePath, new[] { "20250101", "61000", wall.UtcDateTime.AddYears(1).Ticks.ToString() });
            usage = new DailyUsage(usagePath);
            var pinned = usage.Update(true, wall, 30, 1);
            var later = usage.Update(true, wall.AddMinutes(4), 31, 1);
            Check(pinned.Grace && pinned.Remaining == 600 && later.Grace && later.Remaining == 360,
                "A daily deadline saved far ahead by a moved clock is pulled back to ten minutes.");
            File.WriteAllText(settingsPath, "broken");
            SettingsProblems.Drain();
            var fallback = DailyLimitSettings.Load(settingsPath);
            Check(fallback.Enabled && fallback.Minutes == DailyUsage.DefaultMinutes && SettingsProblems.Drain().Count == 1,
                "An unreadable daily limit file turns the default daily limit on and is reported.");
            var now = DateTimeOffset.Now;
            File.WriteAllLines(usagePath, new[] { now.DateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture), "61000",
                now.UtcDateTime.AddHours(1).Ticks.ToString(CultureInfo.InvariantCulture) });
            var clamped = new DailyUsage(usagePath).Update(true, now, 100, 1);
            Check(clamped.Grace && clamped.Remaining <= 600 && clamped.Remaining > 590,
                "A daily grace deadline further out than ten minutes is clamped on load.");
            var zeroBuffer = new DailyUsage(usagePath, 0).Update(true, now, 101, 1, 0);
            Check(zeroBuffer.Grace && zeroBuffer.Remaining == 0 && zeroBuffer.BufferSeconds == 0,
                "A zero daily buffer locks at the limit.");
            File.WriteAllLines(usagePath, new[] { now.DateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture), "61000", "0" });
            var customBuffer = new DailyUsage(usagePath, 3).Update(true, now, 102, 1, 3);
            Check(customBuffer.Grace && customBuffer.Remaining == 180 && customBuffer.BufferSeconds == 180,
                "A three-minute daily buffer counts three minutes, separately from bedtime.");
            foreach (bool deleted in new[] { true, false })
            {
                if (deleted) File.Delete(usagePath);
                else File.WriteAllText(usagePath, "broken");
                SettingsProblems.Drain();
                var lost = new DailyUsage(usagePath, 10, true);
                Check(SettingsProblems.Drain().Count == 1, "A lost daily usage file is reported for the log.");
                var today = DateTimeOffset.Now;
                var usedUp = lost.Update(true, today, 200, 1440);
                Check(usedUp.Grace && usedUp.Remaining == 0, "Losing the usage file must not grant a new daily budget or buffer.");
                Check(!lost.Update(true, new DateTimeOffset(today.Date.AddDays(1).AddSeconds(5)), 201, 60).Grace,
                    "A lost usage file still resets the next day.");
            }
            File.Delete(usagePath);
            SettingsProblems.Drain();
            Check(!new DailyUsage(usagePath).Update(true, DateTimeOffset.Now, 300, 60).Grace && SettingsProblems.Drain().Count == 0,
                "A first run without a daily limit starts normally.");
        }
        finally
        {
            File.Delete(usagePath);
            File.Delete(settingsPath);
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }

    private static void TestTrackingDisable(string directory)
    {
        var path = Path.Combine(directory, "tracking-disable-test-" + Guid.NewGuid().ToString("N") + ".settings");
        var now = new DateTime(2025, 1, 1, 13, 0, 0, DateTimeKind.Utc);
        try
        {
            var setting = new TrackingDisable(path);
            Check(!setting.IsDisabled(now), "An existing install without this setting should keep tracking.");
            setting.Set(2, now);
            var reopened = new TrackingDisable(path);
            Check(reopened.IsDisabled(now.AddHours(2).AddTicks(-1)), "A timed disable must survive a restart.");
            Check(!reopened.IsDisabled(now.AddHours(2)), "A timed disable must expire at its deadline.");
            reopened.Set(TrackingDisable.UntilEnabled, now);
            Check(new TrackingDisable(path).IsDisabled(now.AddYears(10)), "Indefinite disable must survive a restart without expiring.");
            reopened.Set(0, now);
            Check(!new TrackingDisable(path).IsDisabled(now), "Manual re-enable must survive a restart.");
            reopened.Set(2, now);
            reopened.ShiftDeadline(TimeSpan.FromHours(-1));
            Check(reopened.IsDisabled(now.AddMinutes(59)) && !reopened.IsDisabled(now.AddMinutes(61)),
                "A backwards clock change must not stretch a timed disable.");
            Check(reopened.HasExpiredDisable(now.AddHours(2)) && !reopened.HasExpiredDisable(now),
                "An expired timed disable is recognisable after a restart.");
        }
        finally { File.Delete(path); }

        Exception failure = null;
        using (var automation = new Timer { Interval = 80 })
        {
            bool indefinite = false;
            automation.Tick += delegate {
                var form = Application.OpenForms.Cast<Form>().SingleOrDefault();
                if (form == null) return;
                automation.Stop();
                try
                {
                    Check(form.Text == "Disable timer", "The disable options should open as a dialog.");
                    var buttons = form.Controls.OfType<Button>().ToArray();
                    var hours = form.Controls.OfType<TextBox>().Single();
                    Check(hours.Text == "1", "Disable for should start at one hour.");
                    if (indefinite) buttons.Single(button => button.Text == "Disable until I turn it back on").PerformClick();
                    else
                    {
                        buttons.Single(button => button.AccessibleName == "Decrease hours").PerformClick();
                        Check(hours.Text == "1", "The duration should not fall below one hour.");
                        buttons.Single(button => button.AccessibleName == "Increase hours").PerformClick();
                        form.AcceptButton.PerformClick();
                    }
                }
                catch (Exception error) { failure = error; form.Close(); }
            };
            automation.Start();
            int? selected = TimerSettingsDialog.DisableTimer();
            if (failure != null) throw failure;
            Check(selected == 2, "The duration should use the incremented value.");
            indefinite = true;
            automation.Start();
            selected = TimerSettingsDialog.DisableTimer();
            if (failure != null) throw failure;
            Check(selected == TrackingDisable.UntilEnabled, "Choose indefinite disable separately from the duration.");
        }
    }

    private static void Save(Control control, string path)
    {
        using (var image = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    private static void WaitForAnimation()
    {
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < 350)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(10);
        }
    }
}
