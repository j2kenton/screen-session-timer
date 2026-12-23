using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Screen Session Timer")]
[assembly: System.Reflection.AssemblyProduct("Screen Session Timer")]
[assembly: System.Reflection.AssemblyVersion("0.3.5.0")]

internal enum PlayerState { Closed, Home, Playing, Unknown }

internal static class AppInfo
{
    public const string Name = "Screen Session Timer";
}

internal sealed class NextTurn
{
    private bool needsHome;
    public bool Waiting { get; private set; }
    public bool NeedsHome { get { return needsHome; } }

    public void End(PlayerState state)
    {
        Waiting = true;
        needsHome = state != PlayerState.Home && state != PlayerState.Closed;
    }

    public void StartNow() { Waiting = false; }

    public void Restore(bool waiting, bool needsHome)
    {
        Waiting = waiting;
        this.needsHome = needsHome;
    }

    public bool CanTrack(PlayerState state)
    {
        if (!Waiting) return true;
        if (state == PlayerState.Home || state == PlayerState.Closed) needsHome = false;
        if (needsHome || state != PlayerState.Playing) return false;
        Waiting = false;
        return true;
    }
}

internal sealed class SessionCutoff
{
    private const double RetrySeconds = 60;
    private double sleepAt, noticeUntil;
    private bool attempted, accepted, resumed, unlocked;

    public bool Pending { get; private set; }
    public bool CanRestart { get { return Pending && accepted && resumed && unlocked; } }
    public bool SleepFailed { get { return attempted && !accepted; } }

    public void Start(double now)
    {
        Pending = true;
        attempted = accepted = resumed = unlocked = false;
        sleepAt = now + 0.25;
        noticeUntil = now + 10;
    }

    public void Clear() { Pending = false; }
    public double UntilSleep(double now) { return Math.Max(0, sleepAt - now); }
    public bool ShowNotice(double now) { return now < noticeUntil; }

    public bool ShouldSleep(double now, bool active, bool locked)
    {
        return Pending && !CanRestart && active && !locked && now >= sleepAt;
    }

    public void BeginSleep()
    {
        attempted = true;
        accepted = resumed = unlocked = false;
    }

    public void CompleteSleep(double now, bool success)
    {
        accepted = success;
        sleepAt = now + RetrySeconds;
        noticeUntil = now + 10;
    }

    public void Resume(double now)
    {
        if (!Pending || !attempted || resumed) return;
        resumed = true;
        sleepAt = Math.Max(sleepAt, now + RetrySeconds);
        noticeUntil = now + 10;
    }

    public void Unlock(double now)
    {
        if (!Pending) return;
        if (attempted && !unlocked)
        {
            unlocked = true;
            sleepAt = Math.Max(sleepAt, now + RetrySeconds);
        }
        noticeUntil = now + 10;
    }
}

// The current turn on disk, so restarting or killing the timer resumes the
// turn instead of granting a fresh one. Time while the app was closed never
// counts as a break and never reduces Elapsed: a mid-turn restore keeps the
// saved elapsed time exactly, a paused turn restarts its break clock at
// startup, and a pending cutoff is restored as a cutoff.
internal sealed class SessionState
{
    private const long MaxMilliseconds = 7L * 24 * 3600 * 1000;
    public double Elapsed, StopAt, Limit;
    public bool Waiting, NeedsHome, Cutoff, Paused, Playing, RobloxPlaying;

    public string[] Lines()
    {
        return new[] {
            Milliseconds(Elapsed), Milliseconds(StopAt), Milliseconds(Limit),
            Waiting.ToString(), NeedsHome.ToString(), Cutoff.ToString(),
            Paused.ToString(), Playing.ToString(), RobloxPlaying.ToString()
        };
    }

    public void Save(string path) { DailyUsage.Write(path, Lines()); }

    public static void Clear(string path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Null with invalid false means no saved turn. Null with invalid true
    // means a file was there but unreadable, which the caller treats as an
    // expired turn rather than a fresh one.
    public static SessionState Load(string path, out bool invalid)
    {
        invalid = false;
        if (path == null || !File.Exists(path)) return null;
        try
        {
            string[] lines = File.ReadAllLines(path);
            long elapsed, stopAt, limit;
            var state = new SessionState();
            if (lines.Length != 9
                || !ReadMilliseconds(lines[0], out elapsed) || !ReadMilliseconds(lines[1], out stopAt)
                || !ReadMilliseconds(lines[2], out limit) || limit < stopAt
                || !Boolean.TryParse(lines[3], out state.Waiting) || !Boolean.TryParse(lines[4], out state.NeedsHome)
                || !Boolean.TryParse(lines[5], out state.Cutoff) || !Boolean.TryParse(lines[6], out state.Paused)
                || !Boolean.TryParse(lines[7], out state.Playing) || !Boolean.TryParse(lines[8], out state.RobloxPlaying))
            {
                invalid = true;
                return null;
            }
            state.Elapsed = elapsed / 1000.0;
            state.StopAt = stopAt / 1000.0;
            state.Limit = limit / 1000.0;
            return state;
        }
        catch (IOException) { invalid = true; return null; }
        catch (UnauthorizedAccessException) { invalid = true; return null; }
    }

    private static string Milliseconds(double seconds)
    {
        return ((long)Math.Round(seconds * 1000)).ToString(CultureInfo.InvariantCulture);
    }

    private static bool ReadMilliseconds(string text, out long value)
    {
        return Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)
            && value >= 0 && value <= MaxMilliseconds;
    }
}

internal sealed class WindowsSessionEvents : NativeWindow, IDisposable
{
    private const int PowerBroadcast = 0x0218, SessionChange = 0x02B1;
    private const int ResumeAutomatic = 0x12, ResumeFromSuspend = 0x07;
    private const int SessionLock = 0x07, SessionUnlock = 0x08;
    private readonly Action resumed;
    private readonly Action<bool> lockChanged;
    private readonly bool sessionNotification;
    private readonly IntPtr powerNotification;

    public WindowsSessionEvents(Action resumed, Action<bool> lockChanged, Action<string> log)
    {
        this.resumed = resumed;
        this.lockChanged = lockChanged;
        CreateHandle(new CreateParams { Caption = "Screen Session Timer system events" });
        sessionNotification = WTSRegisterSessionNotification(Handle, 0);
        if (!sessionNotification) log("Could not register for Windows session unlock notifications.");
        try { powerNotification = RegisterSuspendResumeNotification(Handle, 0); }
        catch (EntryPointNotFoundException) { }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == PowerBroadcast && (message.WParam.ToInt32() == ResumeAutomatic || message.WParam.ToInt32() == ResumeFromSuspend))
        {
            resumed();
            message.Result = new IntPtr(1);
            return;
        }
        if (message.Msg == SessionChange && (message.WParam.ToInt32() == SessionLock || message.WParam.ToInt32() == SessionUnlock))
            lockChanged(message.WParam.ToInt32() == SessionLock);
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (powerNotification != IntPtr.Zero) UnregisterSuspendResumeNotification(powerNotification);
        if (sessionNotification) WTSUnRegisterSessionNotification(Handle);
        DestroyHandle();
    }

    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr window, int flags);
    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr RegisterSuspendResumeNotification(IntPtr window, int flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterSuspendResumeNotification(IntPtr notification);
}

internal sealed class SessionTimer
{
    private sealed class Warning
    {
        public double At;
        public Reminder Alert;
        public string Message;
    }

    private readonly double grace, breakLength;
    private readonly bool replay;
    private readonly List<Warning> warnings = new List<Warning>();
    private double previous, graceEnd, messageEnd, stopAt, limit;
    private double defaultSoft, defaultHard;
    private double? breakStart;
    private PlayerState lastState;
    private bool inExperience, inRoblox, countdownAnnounced;
    private int nextWarning;

    public double Elapsed { get; private set; }
    public bool TimeUp { get { return Elapsed >= stopAt; } }
    public int SecondsRemaining { get { return (int)Math.Ceiling(Math.Max(0, stopAt - Elapsed)); } }
    public double UntilTimeUp { get { return Math.Max(0, stopAt - Elapsed); } }
    public double SecondsUntilSleep { get { return Math.Max(0, limit - Elapsed); } }
    public double StopAt { get { return stopAt; } }
    public double Limit { get { return limit; } }
    public double BufferSeconds { get { return Math.Max(0, limit - stopAt); } }
    public bool Finished { get; private set; }
    public bool SleepRequested { get; private set; }
    public int Countdown { get; private set; }
    public bool Loading { get; private set; }
    public string Message { get; private set; }
    public string Event { get; private set; }
    public Reminder Alert { get; private set; }

    public SessionTimer(double grace, double breakLength, double stopAt, double limit, bool replay = false)
    {
        this.grace = grace;
        this.breakLength = breakLength;
        this.replay = replay;
        Message = "";
        SetDefaults(stopAt, limit);
        Reset(0, false);
    }

    public void SetDefaults(double soft, double hard)
    {
        if (soft <= 0 || hard < soft) throw new ArgumentException("Invalid timer limits.");
        defaultSoft = soft;
        defaultHard = hard;
    }

    public void ApplyLimits(double soft, double hard)
    {
        SetDefaults(soft, hard);
        SetSchedule(soft, hard);
        if (!Finished || Elapsed < hard) ClearAlerts();
    }

    public void SetRemaining(double now, int seconds)
    {
        if (seconds < 0) throw new ArgumentOutOfRangeException("seconds");
        double extra = limit - stopAt;
        SetSchedule(Elapsed + seconds, Elapsed + seconds + extra);
        ClearAlerts();
        previous = now;
        if (breakStart.HasValue) breakStart = now;
    }

    private void SetSchedule(double soft, double hard)
    {
        stopAt = soft;
        limit = hard;
        warnings.Clear();
        double nearSleep = replay ? 12 : 60;
        double buffer = hard - soft;
        string bufferNote = buffer <= 0 ? ". No buffer — the computer will sleep at zero"
            : ", then a " + Duration(buffer).TrimEnd('s') + " buffer";
        AddWarning(soft - (replay ? 8 : 600), Reminder.TenMinutesLeft,
            "10 minutes until it’s time to stop" + bufferNote);
        AddWarning(soft - (replay ? 4 : 300), Reminder.FiveMinutesLeft,
            "5 minutes until it’s time to stop" + bufferNote);
        AddWarning(soft, Reminder.TimeUp, buffer <= 0 ? "Time to stop"
            : "Time to stop. Buffer time — " + SleepWarning(buffer).ToLowerInvariant());
        double overtimeNotice = soft + (replay ? 5 : 300);
        if (overtimeNotice < hard - nearSleep)
            AddWarning(overtimeNotice, Reminder.FiveMinutesOver, "Buffer time. " + SleepWarning(hard - overtimeNotice));
        if (Math.Abs(hard - nearSleep - soft) > 0.01)
            AddWarning(hard - nearSleep, Reminder.OneMinuteLeft,
                (buffer <= 0 ? "No buffer. " : "Buffer time. ") + SleepWarning(nearSleep));
        warnings.Sort((left, right) => left.At.CompareTo(right.At));
    }

    private void AddWarning(double at, Reminder alert, string message)
    {
        if (at < Elapsed || (at == Elapsed && alert != Reminder.TimeUp) || at >= limit - 10) return;
        warnings.Add(new Warning { At = at, Alert = alert, Message = message });
    }

    private static string Duration(double remaining)
    {
        int seconds = (int)Math.Round(remaining);
        return seconds % 60 == 0
            ? (seconds / 60) + (seconds == 60 ? " minute" : " minutes")
            : seconds + (seconds == 1 ? " second" : " seconds");
    }

    private static string SleepWarning(double remaining)
    {
        return "The computer will sleep in " + Duration(remaining);
    }

    public void Reset(double now, bool alreadyPlaying, bool? robloxAlreadyPlaying = null)
    {
        Elapsed = 0;
        SetSchedule(defaultSoft, defaultHard);
        ClearAlerts();
        Loading = false;
        Event = "Timer reset";
        breakStart = null;
        inExperience = alreadyPlaying;
        inRoblox = robloxAlreadyPlaying ?? alreadyPlaying;
        graceEnd = now;
        previous = now;
        lastState = alreadyPlaying ? PlayerState.Playing : PlayerState.Closed;
    }

    // Resume a saved turn without granting anything: elapsed and schedule are
    // restored as saved, warnings already passed stay passed, a paused turn
    // must still take its full break from now, and activity that was running
    // gets no new loading grace.
    public void Restore(SessionState state, double now)
    {
        Elapsed = state.Elapsed;
        SetSchedule(state.StopAt, state.Limit);
        ClearAlerts();
        Finished = Elapsed >= limit;
        Message = Finished ? "Time is up" : "";
        Event = "";
        Loading = false;
        breakStart = state.Paused ? (double?)now : null;
        inExperience = state.Playing;
        inRoblox = state.RobloxPlaying;
        graceEnd = now;
        previous = now;
        lastState = state.Playing ? PlayerState.Playing : PlayerState.Closed;
    }

    private void ClearAlerts()
    {
        Finished = false;
        SleepRequested = false;
        Countdown = 0;
        Message = "";
        Alert = Reminder.None;
        nextWarning = 0;
        countdownAnnounced = false;
    }

    public void Update(PlayerState state, double now)
    {
        Update(state, now, state, false);
    }

    public void Update(PlayerState state, double now, PlayerState robloxState, bool chromePlaying)
    {
        Event = "";
        Alert = Reminder.None;
        SleepRequested = false;
        Countdown = 0;
        Loading = false;
        if (breakStart.HasValue && now - breakStart.Value >= breakLength)
        {
            Reset(now, false);
        }

        if (robloxState == PlayerState.Closed || robloxState == PlayerState.Home) inRoblox = false;
        if (robloxState == PlayerState.Playing && !inRoblox)
        {
            inRoblox = true;
            graceEnd = now + grace;
            Event = "Loading grace started";
        }

        if (state == PlayerState.Home || state == PlayerState.Closed)
        {
            if (inExperience || lastState == PlayerState.Playing)
            {
                breakStart = now;
                Event = "Session paused";
            }
            inExperience = false;
            Message = "";
        }
        else if (state == PlayerState.Playing)
        {
            inExperience = true;
            breakStart = null;
            Loading = !Finished && !chromePlaying && inRoblox && now < graceEnd;
            if (!Finished && Elapsed < limit && lastState == PlayerState.Playing)
            {
                // A sleeping PC or a stalled UI cannot add a large block of play time.
                double counted = now - Math.Max(previous, chromePlaying ? previous : graceEnd);
                Elapsed = Math.Min(limit, Elapsed + Math.Max(0, Math.Min(2, counted)));
            }

            if (!Finished && Elapsed >= limit)
            {
                Finished = true;
                SleepRequested = true;
                Message = "Time is up";
                Event = "Sleep cutoff reached";
            }
            else if (!Finished && !Loading && limit - Elapsed <= 10)
            {
                Countdown = (int)Math.Ceiling(limit - Elapsed);
                if (!countdownAnnounced)
                {
                    Event = "Final 10-second countdown";
                    Alert = Reminder.FinalCountdown;
                    countdownAnnounced = true;
                }
                Message = "Computer will sleep in " + Countdown + "s";
            }
            else if (!Finished && !Loading && nextWarning < warnings.Count && Elapsed >= warnings[nextWarning].At)
            {
                var warning = warnings[nextWarning++];
                Alert = warning.Alert;
                Message = warning.Message;
                Event = "Warning: " + Message;
                messageEnd = now + 10;
            }
            else if (!Finished && now >= messageEnd)
            {
                Message = "";
            }
        }
        else
        {
            Message = "";
        }

        previous = now;
        lastState = state;
    }
}

internal static class RobloxPlayer
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, int reserved);

    public static PlayerState Observe(out IntPtr window)
    {
        window = IntPtr.Zero;
        foreach (var process in Process.GetProcessesByName("RobloxPlayerBeta"))
        {
            using (process)
            {
                try
                {
                    string path = process.MainModule.FileName;
                    if (path.IndexOf(@"\WindowsApps\ROBLOXCorporation.RobloxGDK_", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    window = process.MainWindowHandle;
                    var ports = new HashSet<int>();
                    if (!ReadPorts(ports, process.Id, 2, 4) || !ReadPorts(ports, process.Id, 23, 20))
                        return PlayerState.Unknown;
                    return ports.Count >= 5 ? PlayerState.Playing : PlayerState.Home;
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { return PlayerState.Unknown; }
            }
        }
        return PlayerState.Closed;
    }

    private static bool ReadPorts(HashSet<int> ports, int processId, int family, int portOffset)
    {
        const int ownerPidTable = 1;
        const int insufficientBuffer = 122;
        int size = 0;
        if (GetExtendedUdpTable(IntPtr.Zero, ref size, false, family, ownerPidTable, 0) != insufficientBuffer)
            return false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr table = Marshal.AllocHGlobal(size);
            try
            {
                uint result = GetExtendedUdpTable(table, ref size, false, family, ownerPidTable, 0);
                if (result == insufficientBuffer) continue;
                if (result != 0) return false;
                int rowSize = portOffset + 8;
                int rows = Marshal.ReadInt32(table);
                for (int row = 0; row < rows; row++)
                {
                    int offset = 4 + row * rowSize + portOffset;
                    if (Marshal.ReadInt32(table, offset + 4) == processId)
                        ports.Add((Marshal.ReadByte(table, offset) << 8) + Marshal.ReadByte(table, offset + 1));
                }
                return true;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        return false;
    }
}

internal static class WindowsSleep
{
    // TOKEN_PRIVILEGES aligns the LUID to four bytes, including on 64-bit Windows.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TokenPrivilege { public int Count; public long Luid; public int Attributes; }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string system, string name, out long luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivilege state, int length, IntPtr previous, IntPtr returned);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
        [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvents);

    public static void EnablePrivilege()
    {
        using (var process = Process.GetCurrentProcess())
        {
            IntPtr token;
            if (!OpenProcessToken(process.Handle, 0x28, out token))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var state = new TokenPrivilege { Count = 1, Attributes = 2 };
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out state.Luid))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                bool ok = AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
                int error = Marshal.GetLastWin32Error();
                if (!ok || error != 0) throw new Win32Exception(error);
            }
            finally { CloseHandle(token); }
        }
    }

    public static void Suspend()
    {
        EnablePrivilege();
        if (!SetSuspendState(false, false, false))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}

internal sealed class ParentPin
{
    private readonly string file;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    public ParentPin(string file) { this.file = file; }
    public string FilePath { get { return file; } }
    public bool Exists { get { return File.Exists(file); } }

    public void Save(string pin)
    {
        byte[] salt = new byte[16];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(salt);
        string data = Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(Hash(pin, salt));
        string pending = file + ".tmp";
        File.WriteAllText(pending, data);
        if (File.Exists(file)) File.Replace(pending, file, null);
        else File.Move(pending, file);
    }

    public bool Matches(string pin)
    {
        var fields = File.ReadAllText(file).Split(':');
        if (fields.Length != 2) return false;
        byte[] expected = Convert.FromBase64String(fields[1]);
        byte[] supplied = Hash(pin, Convert.FromBase64String(fields[0]));
        if (expected.Length != supplied.Length) return false;
        int difference = 0;
        for (int index = 0; index < expected.Length; index++) difference |= expected[index] ^ supplied[index];
        return difference == 0;
    }

    private static byte[] Hash(string pin, byte[] salt)
    {
        using (var derive = new Rfc2898DeriveBytes(pin, salt, 120000)) return derive.GetBytes(32);
    }

    public static string Prompt(string title, string instruction, bool confirm, bool update = false)
    {
        using (var form = new Form())
        {
            form.Text = title;
            form.ClientSize = new Size(420, confirm ? 190 : 148);
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.TopMost = true;
            form.Font = new Font("Segoe UI", 10);
            var label = new Label { Text = instruction, Left = 16, Top = 14, Width = 388, Height = 42 };
            form.Controls.Add(label);
            var first = new TextBox { Left = 16, Top = 59, Width = 388, MaxLength = 12, UseSystemPasswordChar = true };
            var second = new TextBox {
                Left = 16, Top = 98, Width = 388, MaxLength = 12, UseSystemPasswordChar = true,
                Visible = confirm, AccessibleName = "Confirm parent PIN"
            };
            first.AccessibleName = "Parent PIN";
            var cancel = new Button { Text = "Cancel", Left = 304, Top = confirm ? 139 : 98, Width = 100, Height = 34, DialogResult = DialogResult.Cancel };
            var submit = new Button { Text = confirm ? "Set PIN" : "Continue", Left = 194, Top = cancel.Top, Width = 100, Height = 34 };
            submit.Click += delegate {
                if (!System.Text.RegularExpressions.Regex.IsMatch(first.Text, @"^[0-9]{4,12}$"))
                    MessageBox.Show(form, "Enter a PIN with 4 to 12 digits.");
                else if (confirm && first.Text != second.Text)
                    MessageBox.Show(form, "Enter the same PIN in both fields.");
                else
                    form.DialogResult = DialogResult.OK;
            };
            form.Controls.AddRange(new Control[] { first, second, submit, cancel });
            form.AcceptButton = submit;
            form.CancelButton = cancel;
            if (update) SetUpUpdateFocus(form, label, first, submit, instruction);
            return form.ShowDialog() == DialogResult.OK ? first.Text : null;
        }
    }

    private static void SetUpUpdateFocus(Form form, Label label, TextBox pin, Button submit, string instruction)
    {
        const string activate = "Click this window to enter your parent PIN.";
        Action waitForFocus = delegate {
            pin.Enabled = submit.Enabled = false;
            label.Text = activate;
        };
        Action checkFocus = delegate {
            if (GetForegroundWindow() != form.Handle) { waitForFocus(); return; }
            bool gainedFocus = !pin.Enabled;
            pin.Enabled = submit.Enabled = true;
            label.Text = instruction;
            if (gainedFocus) pin.Focus();
        };
        waitForFocus();
        form.Shown += delegate {
            if (GetForegroundWindow() != form.Handle) SetForegroundWindow(form.Handle);
            form.BeginInvoke(checkFocus);
        };
        form.Activated += delegate { form.BeginInvoke(checkFocus); };
        form.Deactivate += delegate { waitForFocus(); };
    }
}

// Tamper evidence, not prevention: fingerprints of the settings a parent
// controls (a null path means the Start with Windows registry value) are kept
// in a baseline file. Changes made while the timer was closed, or outside it
// while it runs, are written to the events log. The timer's own changes call
// Refresh so they are not reported.
internal sealed class TamperWatch
{
    private readonly string baselinePath;
    private readonly string[] names, paths;
    private Dictionary<string, string> baseline;

    public TamperWatch(string baselinePath, string[] names, string[] paths)
    {
        this.baselinePath = baselinePath;
        this.names = names;
        this.paths = paths;
    }

    public void CheckAtStartup(Action<string> log)
    {
        baseline = ReadBaseline();
        if (baseline == null)
            log("Tamper check: no settings fingerprint found (first run of this version, or it was deleted). Recording one now.");
        else Compare(Current(), "changed while the timer was not running", log);
        Refresh(log);
    }

    public void CheckWhileRunning(Action<string> log)
    {
        if (baseline == null) return;
        var current = Current();
        if (Compare(current, "changed outside the timer while it was running", log))
        {
            baseline = current;
            WriteBaseline(log);
        }
    }

    public void Refresh(Action<string> log)
    {
        baseline = Current();
        WriteBaseline(log);
    }

    // Accept the timer's own change to one entry without absorbing any
    // unrelated change made at the same moment.
    public void RefreshOne(string name, Action<string> log)
    {
        if (baseline == null) { Refresh(log); return; }
        baseline[name] = Current()[name];
        WriteBaseline(log);
    }

    private bool Compare(Dictionary<string, string> current, string when, Action<string> log)
    {
        bool changed = false;
        foreach (string name in names)
        {
            string before, after;
            if (!baseline.TryGetValue(name, out before)) before = "missing";
            if (!current.TryGetValue(name, out after)) after = "missing";
            if (before == after) continue;
            changed = true;
            string detail = after == "missing" ? "is now missing"
                : before == "missing" ? "appeared" : "changed";
            log("Tamper check: " + name + " " + detail + " (" + when + ").");
        }
        return changed;
    }

    private Dictionary<string, string> Current()
    {
        var current = new Dictionary<string, string>();
        for (int index = 0; index < names.Length; index++)
            current[names[index]] = paths[index] == null ? StartupFingerprint() : FileFingerprint(paths[index]);
        return current;
    }

    private static string FileFingerprint(string path)
    {
        try
        {
            if (!File.Exists(path)) return "missing";
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "");
        }
        catch (IOException) { return "unreadable"; }
        catch (UnauthorizedAccessException) { return "unreadable"; }
    }

    private static string StartupFingerprint()
    {
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                string value = key == null ? null : key.GetValue("RobloxTimerMvp") as string;
                return value ?? "missing";
            }
        }
        catch (System.Security.SecurityException) { return "unreadable"; }
        catch (IOException) { return "unreadable"; }
        catch (UnauthorizedAccessException) { return "unreadable"; }
    }

    private Dictionary<string, string> ReadBaseline()
    {
        try
        {
            if (!File.Exists(baselinePath)) return null;
            var saved = new Dictionary<string, string>();
            foreach (string line in File.ReadAllLines(baselinePath))
            {
                int split = line.IndexOf('=');
                if (split > 0) saved[line.Substring(0, split)] = line.Substring(split + 1);
            }
            return saved.Count == 0 ? null : saved;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private void WriteBaseline(Action<string> log)
    {
        try
        {
            var lines = new List<string>();
            foreach (string name in names) lines.Add(name + "=" + baseline[name]);
            DailyUsage.Write(baselinePath, lines.ToArray());
        }
        catch (IOException error) { log("Tamper check: could not save the settings fingerprint: " + error.Message); }
        catch (UnauthorizedAccessException error) { log("Tamper check: could not save the settings fingerprint: " + error.Message); }
    }
}

internal sealed class TimerApp : ApplicationContext
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Timer polling = new Timer { Interval = 400 };
    private readonly TimerOverlay overlay;
    private readonly OverlayPreferences preferences;
    private readonly OverlayVisibility visibility = new OverlayVisibility();
    private readonly NextTurn nextTurn = new NextTurn();
    private readonly TimerSounds sounds = new TimerSounds();
    private System.Speech.Synthesis.SpeechSynthesizer speech;
    private readonly NotifyIcon tray = new NotifyIcon();
    private readonly Icon trayIcon = LoadTrayIcon();
    private readonly Bitmap parentLockIcon = CreateParentLockIcon();
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly SessionTimer session;
    private readonly SessionCutoff sessionCutoff = new SessionCutoff();
    private readonly WindowsSessionEvents windowsEvents;
    private readonly ParentPin pin;
    private readonly string logPath;
    private readonly string chromeDirectory;
    private readonly string defaultsPath;
    private readonly TrackingDisable trackingDisable;
    private readonly string bedtimePath;
    private readonly BedtimeGrace bedtimeGrace;
    private readonly string dailyLimitPath;
    private readonly DailyUsage dailyUsage;
    private readonly Dictionary<LimitKind, LimitNotice> limitWarnings = new Dictionary<LimitKind, LimitNotice>();
    private BedtimeSchedule bedtime;
    private DailyLimitSettings dailyLimit;
    private LimitNotice displayedLimit;
    private double cutoffRetryAt;
    private readonly bool preview, replay, realSleepTest;
    private readonly string familyPath;
    private FamilyLink familyLink;
    private FamilyNetwork familyNetwork;
    private double familyRetryAt;
    private PlayerState state, robloxState, candidate;
    private string chromeSite = "";
    private string freeChromeSite = "";
    private readonly string freeLanguagesPath;
    private FreeLanguages freeLanguages;
    // True while the parent control panel is open: the PIN is asked once,
    // when the panel opens, and not again until it is closed.
    private bool adminSession;
    private Form controlPanel;
    private Button panelDisable, panelRemaining, panelNewTurn, panelEndTurn;
    private Button panelFamilyRemaining, panelFamilyQuick;
    private Label panelTodayStatus, panelLimitsStatus, panelCountsStatus;
    private Label panelFamilyStatus, panelSetupStatus;
    private string panelExtensionCache;
    private double panelExtensionCheckedAt = -100;

    // The parent control panel sections, in order. Today is the landing
    // section; the rest group the settings that used to be one flat list.
    internal static readonly string[] PanelSectionNames = {
        "Today", "Limits", "What counts", "Warnings & display", "Family", "Setup & health", "Admin"
    };
    private bool lastActivityWasChrome;
    private bool screenLocked;
    private double nextOverduePulse;
    private TimerDefaults defaults;
    private bool editingTime;
    private bool wasDisabled;
    private readonly System.Threading.EventWaitHandle requestUpdate;
    private readonly System.Threading.EventWaitHandle declineUpdate;
    private bool updatePromptOpen;
    private readonly string automaticUpdatePath;
    private System.Threading.EventWaitHandle automaticRequest, automaticDecline;
    private double? updateIdleSince;
    private double nextAutomaticCheck, automaticRequestExpires;
    private readonly string sessionStatePath;
    private readonly TamperWatch tamperWatch;
    private readonly string runningMarkerPath;
    private string savedSessionSignature;
    private double lastSessionSave = -5;
    private bool sessionSaveFailed;
    private double nextTamperCheck = 60;
    private double lastTickMonotonic = -1;
    private DateTime lastTickWallUtc;
    private bool resumedSinceLastTick;
    private double nextHeartbeatCheck;
    private double? chromeSeenSince;
    private bool heartbeatWarned;

    public TimerApp(ParentPin pin, string logPath, string preferencesPath, string defaultsPath, string chromeDirectory, bool preview, bool replay, bool realSleepTest)
    {
        string requestName = @"Local\ScreenSessionTimer.Update." + Process.GetCurrentProcess().Id;
        requestUpdate = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, requestName);
        declineUpdate = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, requestName + ".Declined");
        this.pin = pin;
        this.logPath = logPath;
        this.defaultsPath = defaultsPath;
        this.chromeDirectory = chromeDirectory;
        this.preview = preview;
        this.replay = replay;
        this.realSleepTest = realSleepTest;
        string settingsFolder = defaultsPath == null ? null : Path.GetDirectoryName(defaultsPath);
        string trackingPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "tracking-disabled.settings");
        trackingDisable = new TrackingDisable(trackingPath);
        sessionStatePath = settingsFolder == null ? null : Path.Combine(settingsFolder, "session-state.settings");
        runningMarkerPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "running.marker");
        automaticUpdatePath = settingsFolder == null ? null : Path.Combine(settingsFolder, "automatic-updates.enabled");
        familyPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "family-network.settings");
        bedtimePath = settingsFolder == null ? null : Path.Combine(settingsFolder, "bedtime.settings");
        bedtime = BedtimeSchedule.Load(bedtimePath);
        bedtimeGrace = new BedtimeGrace(settingsFolder == null ? null : Path.Combine(settingsFolder, "bedtime-grace.settings"), bedtime.BufferMinutes);
        dailyLimitPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "daily-limit.settings");
        freeLanguagesPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "free-languages.settings");
        freeLanguages = FreeLanguages.Load(freeLanguagesPath);
        dailyLimit = DailyLimitSettings.Load(dailyLimitPath);
        dailyUsage = new DailyUsage(settingsFolder == null ? null : Path.Combine(settingsFolder, "daily-usage.settings"),
            dailyLimit.BufferMinutes, dailyLimit.Enabled);
        tamperWatch = settingsFolder == null ? null : new TamperWatch(
            Path.Combine(settingsFolder, "tamper-baseline.settings"),
            new[] { "parent PIN file", "timer limits", "bedtime schedule", "daily limit",
                "tracking disable setting", "family network settings", "automatic updates setting", "free languages setting",
                "Start with Windows setting" },
            new[] { pin.FilePath, defaultsPath, bedtimePath, dailyLimitPath, trackingPath,
                familyPath, automaticUpdatePath, freeLanguagesPath, null });
        preferences = new OverlayPreferences(preferencesPath);
        overlay = new TimerOverlay(preferences.Corner);
        overlay.HideRequested += delegate {
            if (displayedLimit != null ? displayedLimit.Grace && displayedLimit.Remaining <= 10
                : session.Countdown > 0 || session.Finished) return;
            visibility.HideUntilWarning();
            overlay.Hide();
            if (preferences.Sounds != AlertSounds.Off) sounds.Click();
            if (preview) Log("Overlay hidden until the next warning");
        };
        overlay.EndTurnRequested += EndTurn;
        overlay.Moved += delegate(OverlayCorner corner) {
            preferences.Corner = corner;
            preferences.Save();
            if (preferences.Sounds != AlertSounds.Off && preferences.MoveSound) sounds.Click();
            if (preview) Log("Overlay moved to " + corner);
        };
        defaults = TimerDefaults.Load(defaultsPath);
        session = replay ? new SessionTimer(3, 5, 12, 36, true)
                         : new SessionTimer(30, 300, defaults.StartingMinutes * 60, defaults.SleepAfterMinutes * 60);
        if (tamperWatch != null)
        {
            if (File.Exists(runningMarkerPath))
                Log("Previous run did not shut down cleanly (crash, kill, or power loss).");
            tamperWatch.CheckAtStartup(Log);
            try { File.WriteAllText(runningMarkerPath,
                Process.GetCurrentProcess().Id + " " + DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)); }
            catch (IOException error) { Log("Could not write the running marker: " + error.Message); }
            catch (UnauthorizedAccessException error) { Log("Could not write the running marker: " + error.Message); }
        }
        RestoreSession();
        tray.Icon = trayIcon;
        tray.Text = preview ? AppInfo.Name + " · test" : AppInfo.Name;
        tray.ContextMenuStrip = menu;
        tray.MouseUp += delegate(object sender, MouseEventArgs click) {
            if (click.Button == MouseButtons.Left) ShowTrayMenu();
        };
        menu.ShowCheckMargin = true;
        var hideOverlay = new ToolStripMenuItem("Hide overlay for 5 minutes", null, delegate {
            visibility.HideForFiveMinutes(clock.Elapsed.TotalSeconds);
            if (String.IsNullOrEmpty(session.Message) && !sessionCutoff.Pending) overlay.Hide();
            if (preferences.Sounds != AlertSounds.Off) sounds.Click();
            if (preview) Log("Overlay hidden for 5 minutes");
        });
        var showOverlay = new ToolStripMenuItem("Show overlay now", null, delegate {
            visibility.ShowNow();
            if (preview) Log("Overlay shown early");
        });
        var disabledStatus = new ToolStripMenuItem { Enabled = false };
        var controlPanelItem = new ToolStripMenuItem("Parent control panel…", null,
            delegate { OpenControlPanel(); });
        controlPanelItem.Image = parentLockIcon;
        controlPanelItem.AccessibleDescription = "Parent PIN required";
        menu.Opening += delegate {
            bool disabled = trackingDisable.IsDisabled(DateTime.UtcNow);
            bool limitActive = !disabled && defaults.Enabled;
            bool active = limitActive && !nextTurn.Waiting;
            bool overlayActive = active || (!disabled && (bedtime.Enabled || dailyLimit.Enabled));
            hideOverlay.Enabled = overlayActive;
            showOverlay.Enabled = overlayActive && visibility.Hidden(clock.Elapsed.TotalSeconds);
            disabledStatus.Visible = disabled;
            if (disabled) disabledStatus.Text = trackingDisable.Description();
        };
        menu.Items.Add(disabledStatus);
        menu.Items.Add(hideOverlay);
        menu.Items.Add(showOverlay);
        // Alert sounds and spoken reminders are parent settings, so they live
        // in the control panel's Warnings & display section behind the PIN,
        // not here. Hiding or showing the overlay stays in the tray: it is a
        // momentary action, not a setting.
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(controlPanelItem);
        if (familyPath != null)
        {
            try { StartFamily(FamilyLink.Load(familyPath)); }
            catch (Exception error) { Log("Family network settings unavailable: " + error.Message); }
        }
        windowsEvents = new WindowsSessionEvents(
            delegate { resumedSinceLastTick = true; sessionCutoff.Resume(clock.Elapsed.TotalSeconds); },
            delegate(bool locked) {
                screenLocked = locked;
                if (locked) overlay.Hide();
                else sessionCutoff.Unlock(clock.Elapsed.TotalSeconds);
            }, Log);
        tray.Visible = true;
        polling.Tick += delegate { GuardedTick(); };
        polling.Start();
        Log("Timer started" + (preview ? " in preview mode" : ""));
        foreach (string problem in SettingsProblems.Drain()) Log("Settings problem: " + problem);
    }

    // One parent control panel behind one PIN prompt. While it is open,
    // Authorize() succeeds without asking again; closing it ends the session.
    // The panel is a list of sections on the left with one section page at a
    // time on the right. A left-aligned TabControl would render its tab text
    // vertically, so the list gives the same keyboard navigation (arrow keys,
    // or Ctrl+Tab from anywhere in the panel) with readable labels. Every
    // control from the old flat panel is in exactly one section, except the
    // family set-time quick action, which is also on Today.
    private void OpenControlPanel()
    {
        if (controlPanel != null && !controlPanel.IsDisposed)
        {
            controlPanel.Activate();
            return;
        }
        if (!Authorize("Enter the parent PIN to open the control panel.")) return;
        adminSession = true;
        var font = new Font("Segoe UI", 10);
        var form = new Form {
            Text = "Parent control panel",
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            TopMost = true, MaximizeBox = false, MinimizeBox = false, Font = font, KeyPreview = true
        };
        controlPanel = form;
        // Size from the text itself, so a larger system font or display
        // scaling widens the panel instead of clipping labels.
        int contentWidth = 360;
        foreach (string text in new[] { "Set time remaining on another device…", "Start with Windows: off",
                "Automatic updates: off", "Close control panel" })
            contentWidth = Math.Max(contentWidth, TextRenderer.MeasureText(text, font).Width + 36);
        int listWidth = 160;
        foreach (string name in PanelSectionNames)
            listWidth = Math.Max(listWidth, TextRenderer.MeasureText(name, font).Width + 40);
        var sections = new ListBox {
            Width = listWidth, IntegralHeight = false, TabIndex = 0,
            ItemHeight = Math.Max(28, font.Height + 10),
            AccessibleName = "Parent control panel sections", AccessibleRole = AccessibleRole.List,
            AccessibleDescription = "Choose a section with the up and down arrow keys, "
                + "or press Control Tab to move between sections."
        };
        var host = new Panel();
        // Parent the list and host first, so section pages inherit the form
        // font while they are built and measured.
        form.Controls.AddRange(new Control[] { sections, host });
        var pages = new List<FlowLayoutPanel>();
        BuildTodaySection(PanelSection(host, sections, pages, PanelSectionNames[0], contentWidth), contentWidth);
        BuildLimitsSection(PanelSection(host, sections, pages, PanelSectionNames[1], contentWidth), contentWidth);
        BuildCountsSection(PanelSection(host, sections, pages, PanelSectionNames[2], contentWidth), contentWidth);
        BuildWarningsSection(PanelSection(host, sections, pages, PanelSectionNames[3], contentWidth), contentWidth);
        BuildFamilySection(PanelSection(host, sections, pages, PanelSectionNames[4], contentWidth), contentWidth);
        BuildSetupSection(PanelSection(host, sections, pages, PanelSectionNames[5], contentWidth), contentWidth);
        BuildAdminSection(PanelSection(host, sections, pages, PanelSectionNames[6], contentWidth), contentWidth);
        var close = new Button {
            Text = "Close control panel", AccessibleName = "Close control panel",
            Width = Math.Max(180, TextRenderer.MeasureText("Close control panel", font).Width + 36),
            Height = PanelButtonHeight(font), TabIndex = 2
        };
        close.Click += delegate { form.Close(); };
        form.Controls.Add(close);
        // No AcceptButton: Enter in the section list must not close the panel.
        // Enter still presses a focused button, and Esc closes as before.
        form.CancelButton = close;
        sections.SelectedIndexChanged += delegate {
            for (int index = 0; index < pages.Count; index++)
                pages[index].Visible = index == sections.SelectedIndex;
        };
        sections.SelectedIndex = 0;
        form.KeyDown += delegate(object sender, KeyEventArgs key) {
            if (!key.Control || key.KeyCode != Keys.Tab) return;
            int step = key.Shift ? pages.Count - 1 : 1;
            sections.SelectedIndex = (sections.SelectedIndex + step) % pages.Count;
            sections.Focus();
            key.Handled = true;
            key.SuppressKeyPress = true;
        };
        // Which buttons apply changes with time (a disable running out, the next
        // turn starting), so the panel checks every second while it is open.
        var refresh = new Timer { Interval = 1000 };
        refresh.Tick += delegate { UpdateControlPanel(); };
        form.FormClosed += delegate { refresh.Dispose(); };
        form.FormClosed += ControlPanelClosed;
        FitControlPanel(form, sections, host, pages, close,
            Screen.FromPoint(Control.MousePosition).WorkingArea.Size);
        UpdateControlPanel();
        refresh.Start();
        form.Show();
        form.Activate();
        sections.Focus();
    }

    private FlowLayoutPanel PanelSection(Panel host, ListBox sections, List<FlowLayoutPanel> pages,
        string name, int contentWidth)
    {
        var page = new FlowLayoutPanel {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Padding = new Padding(16, 10, 16, 10), Visible = false, TabIndex = 1,
            AccessibleName = name, AccessibleRole = AccessibleRole.Grouping
        };
        host.Controls.Add(page);
        sections.Items.Add(name);
        pages.Add(page);
        var heading = PanelLabel(page, name, contentWidth);
        heading.Font = new Font(page.Font, FontStyle.Bold);
        heading.Margin = new Padding(0, 4, 0, 8);
        return page;
    }

    private void BuildTodaySection(FlowLayoutPanel page, int width)
    {
        panelTodayStatus = PanelStatusLabel(page, width, "Today status", 5);
        panelTodayStatus.Text = TodayStatusText();
        panelRemaining = PanelButton(page, "Set time remaining…", delegate { EditRemaining(); UpdateControlPanel(); }, width);
        panelNewTurn = PanelButton(page, "Start new turn…", delegate { StartNewTurn(); UpdateControlPanel(); }, width);
        panelEndTurn = PanelButton(page, "End turn…", delegate { EndTurn(); UpdateControlPanel(); }, width);
        panelDisable = PanelButton(page, "Disable timer…", delegate { ChangeTrackingDisable(); UpdateControlPanel(); }, width);
        panelFamilyQuick = null;
        if (familyPath != null)
        {
            // The same action as in the Family section, as a Today quick
            // action. A family "Stop now" quick action belongs beside it
            // when that exists on master; it is not invented here.
            panelFamilyQuick = PanelButton(page, "Set time remaining on another device…",
                delegate { SetFamilyRemaining(); }, width);
            panelFamilyQuick.AccessibleName = "Set time remaining on another device (quick action)";
        }
    }

    private void BuildLimitsSection(FlowLayoutPanel page, int width)
    {
        panelLimitsStatus = PanelStatusLabel(page, width, "Current limits", 3);
        panelLimitsStatus.Text = LimitsStatusText();
        PanelButton(page, "Default limits…", delegate { EditDefaults(); UpdateControlPanel(); }, width);
        PanelButton(page, "Daily limit…", delegate { EditDailyLimit(); UpdateControlPanel(); }, width);
        PanelButton(page, "Bedtime schedule…", delegate { EditBedtime(); UpdateControlPanel(); }, width);
        PanelLabel(page, "Break: 5 minutes away from play starts a fresh turn. "
            + "Loading grace: the first 30 seconds in a Roblox experience do not count.", width);
    }

    private void BuildCountsSection(FlowLayoutPanel page, int width)
    {
        PanelLabel(page, "Counts against the timer: Roblox experiences and Chrome videos on "
            + "YouTube, YouTube Kids and Netflix. A video whose language cannot be detected counts as usual.", width);
        panelCountsStatus = PanelStatusLabel(page, width, "Free languages and extension status", 4);
        panelCountsStatus.Text = CountsStatusText();
        PanelButton(page, "Free languages…", delegate { EditFreeLanguages(); UpdateControlPanel(); }, width);
    }

    private void BuildWarningsSection(FlowLayoutPanel page, int width)
    {
        int rowHeight = Math.Max(30, page.Font.Height + 10);
        var sounds = new GroupBox {
            Text = "Alert sounds", AccessibleName = "Alert sounds",
            Width = width, Height = rowHeight * 3 + page.Font.Height + 18,
            Margin = new Padding(0, 3, 0, 3)
        };
        page.Controls.Add(sounds);
        CheckBox moveSound = null;
        var choices = new[] {
            new KeyValuePair<AlertSounds, string>(AlertSounds.Off, "Off"),
            new KeyValuePair<AlertSounds, string>(AlertSounds.KeyMoments, "Key moments"),
            new KeyValuePair<AlertSounds, string>(AlertSounds.AllReminders, "All reminders")
        };
        for (int index = 0; index < choices.Length; index++)
        {
            AlertSounds mode = choices[index].Key;
            var choice = new RadioButton {
                Text = choices[index].Value, AccessibleName = "Alert sounds: " + choices[index].Value,
                Left = 12, Top = page.Font.Height + 12 + index * rowHeight,
                Width = width - 24, Height = rowHeight, Checked = preferences.Sounds == mode
            };
            choice.CheckedChanged += delegate {
                if (!choice.Checked) return;
                preferences.Sounds = mode;
                preferences.Save();
                if (moveSound != null) moveSound.Enabled = mode != AlertSounds.Off;
            };
            sounds.Controls.Add(choice);
        }
        moveSound = PanelCheckBox(page, "Play a click on move", width, preferences.MoveSound, delegate {
            preferences.MoveSound = moveSound.Checked;
            preferences.Save();
        });
        moveSound.Enabled = preferences.Sounds != AlertSounds.Off;
        CheckBox spoken = null;
        spoken = PanelCheckBox(page, "Speak reminders", width, preferences.SpeakReminders, delegate {
            preferences.SpeakReminders = spoken.Checked;
            if (!preferences.SpeakReminders && speech != null) speech.SpeakAsyncCancelAll();
            preferences.Save();
        });
        PanelLabel(page, "The countdown overlay shows the time left while playing. "
            + "Hide or show it from the tray icon menu; it reappears at warnings. "
            + "Move it with the arrow buttons on the overlay itself.", width);
    }

    private void BuildFamilySection(FlowLayoutPanel page, int width)
    {
        panelFamilyStatus = PanelStatusLabel(page, width, "Family network status", 3);
        panelFamilyStatus.Text = FamilyStatusText();
        panelFamilyRemaining = null;
        if (familyPath == null) return;
        panelFamilyRemaining = PanelButton(page, "Set time remaining on another device…",
            delegate { SetFamilyRemaining(); }, width);
        // A family "Stop now" control belongs here, next to set-time, when
        // that exists on master; it is not invented here.
        PanelButton(page, "Family network…", delegate { ConfigureFamily(); UpdateControlPanel(); }, width);
    }

    private void BuildSetupSection(FlowLayoutPanel page, int width)
    {
        if (!preview)
        {
            Button startup = null;
            startup = PanelButton(page, StartupLabel(), delegate {
                ToggleStartup();
                SetPanelButton(startup, StartupLabel(), true);
                UpdateControlPanel();
            }, width);
        }
        panelSetupStatus = PanelStatusLabel(page, width, "Setup and health status", 5);
        panelSetupStatus.Text = SetupStatusText();
        PanelLabel(page, "Keep Windows date and time set automatically: bedtime, the daily limit "
            + "and timed pauses use the clock. Moving the clock back does not grant extra time.", width);
    }

    private void BuildAdminSection(FlowLayoutPanel page, int width)
    {
        if (!preview)
        {
            Button automatic = null;
            automatic = PanelButton(page, AutomaticLabel(), delegate {
                ToggleAutomaticUpdates();
                SetPanelButton(automatic, AutomaticLabel(), true);
            }, width);
            PanelButton(page, "Update…", delegate { LaunchUpdater(); }, width);
            // A one-minute test control belongs here when one exists on
            // master; there is none yet, so none is invented.
            PanelButton(page, "Change parent PIN…", delegate { ChangePin(); UpdateControlPanel(); }, width);
            // A view-logs control belongs here when one exists on master;
            // there is none yet, so none is invented.
        }
        else PanelLabel(page, "Preview mode: parent PIN, startup and update controls are hidden.", width);
        PanelButton(page, "Exit timer…", delegate {
            if (MessageBox.Show(controlPanel, "Exit the timer? Time will not be tracked until it starts again.", AppInfo.Name,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                ExitThread();
        }, width);
    }

    private void SetFamilyRemaining()
    {
        if (familyLink != null) FamilyControls.SetRemote(familyLink);
    }

    // Size the panel to show the tallest section without scrolling. Only a
    // screen too short for it scrolls, per section, and the window then
    // widens so the scroll bar does not take space from the controls.
    private static void FitControlPanel(Form form, ListBox sections, Panel host,
        List<FlowLayoutPanel> pages, Button close, Size workingArea)
    {
        int closeBar = close.Height + 20;
        int pageWidth = 0, contentHeight = 0;
        foreach (var page in pages)
        {
            // The bottom edge spacing is on the last control because the
            // panel's own padding is left out of the scroll range, which
            // would cut the last control off when scrolling.
            if (page.Controls.Count > 0)
            {
                var last = page.Controls[page.Controls.Count - 1];
                last.Margin = new Padding(last.Margin.Left, last.Margin.Top, last.Margin.Right,
                    Math.Max(16, last.Margin.Bottom));
            }
            int height = page.Padding.Vertical;
            foreach (Control control in page.Controls)
            {
                pageWidth = Math.Max(pageWidth, page.Padding.Horizontal + control.Width);
                height += PanelControlHeight(control) + control.Margin.Vertical;
            }
            contentHeight = Math.Max(contentHeight, height);
        }
        int borderWidth = form.Width - form.ClientSize.Width;
        int borderHeight = form.Height - form.ClientSize.Height;
        int pageHeight = Math.Min(contentHeight, Math.Max(160, workingArea.Height - borderHeight - closeBar));
        bool scrolls = contentHeight > pageHeight;
        int width = sections.Width + pageWidth + (scrolls ? SystemInformation.VerticalScrollBarWidth : 0);
        width = Math.Min(width, Math.Max(sections.Width + 200, workingArea.Width - borderWidth));
        form.ClientSize = new Size(width, pageHeight + closeBar);
        sections.Bounds = new Rectangle(0, 0, sections.Width, pageHeight);
        host.Bounds = new Rectangle(sections.Width, 0, form.ClientSize.Width - sections.Width, pageHeight);
        close.Bounds = new Rectangle(form.ClientSize.Width - close.Width - 16, pageHeight + 10,
            close.Width, close.Height);
    }

    private static int PanelControlHeight(Control control)
    {
        var label = control as Label;
        return label == null ? control.Height
            : Math.Max(control.Height, label.GetPreferredSize(new Size(control.Width, 0)).Height);
    }

    private void UpdateControlPanel()
    {
        if (controlPanel == null || controlPanel.IsDisposed) return;
        bool disabled = trackingDisable.IsDisabled(DateTime.UtcNow);
        bool limitActive = !disabled && defaults.Enabled;
        SetPanelButton(panelDisable, disabled ? "Enable timer now…" : "Disable timer…", true);
        SetPanelButton(panelRemaining, null, limitActive);
        SetPanelButton(panelNewTurn, null, limitActive);
        SetPanelButton(panelEndTurn, null, limitActive && !nextTurn.Waiting);
        SetPanelButton(panelFamilyRemaining, null, familyLink != null);
        SetPanelButton(panelFamilyQuick, null, familyLink != null);
        SetPanelLabel(panelTodayStatus, TodayStatusText());
        SetPanelLabel(panelLimitsStatus, LimitsStatusText());
        SetPanelLabel(panelCountsStatus, CountsStatusText());
        SetPanelLabel(panelFamilyStatus, FamilyStatusText());
        SetPanelLabel(panelSetupStatus, SetupStatusText());
    }

    private static void SetPanelButton(Button button, string text, bool enabled)
    {
        if (button == null || button.IsDisposed) return;
        if (text != null && button.Text != text)
        {
            button.Text = text;
            button.AccessibleName = text.TrimEnd('…');
        }
        if (button.Enabled != enabled) button.Enabled = enabled;
    }

    private static void SetPanelLabel(Label label, string text)
    {
        if (label != null && !label.IsDisposed && label.Text != text) label.Text = text;
    }

    private static int PanelButtonHeight(Font font) { return Math.Max(36, font.Height + 16); }

    private Button PanelButton(FlowLayoutPanel page, string text, EventHandler click, int width)
    {
        var button = new Button {
            Text = text, Width = width, Height = PanelButtonHeight(page.Font),
            Margin = new Padding(0, 3, 0, 3),
            TextAlign = ContentAlignment.MiddleLeft, AccessibleName = text.TrimEnd('…')
        };
        if (click != null) button.Click += click;
        page.Controls.Add(button);
        return button;
    }

    private CheckBox PanelCheckBox(FlowLayoutPanel page, string text, int width, bool isChecked,
        EventHandler changed)
    {
        var box = new CheckBox {
            Text = text, AccessibleName = text, Width = width, Checked = isChecked,
            Height = Math.Max(30, page.Font.Height + 10), Margin = new Padding(0, 3, 0, 3)
        };
        box.CheckedChanged += changed;
        page.Controls.Add(box);
        return box;
    }

    private Label PanelLabel(FlowLayoutPanel page, string text, int width)
    {
        var label = new Label {
            Text = text, AccessibleName = text, Width = width, Margin = new Padding(0, 3, 0, 3),
            Height = TextRenderer.MeasureText(text, page.Font, new Size(width, Int32.MaxValue),
                TextFormatFlags.WordBreak).Height
        };
        page.Controls.Add(label);
        return label;
    }

    // A status label that wraps and grows with its text, reserving a few
    // lines so the section does not jump as the numbers change.
    private Label PanelStatusLabel(FlowLayoutPanel page, int width, string accessibleName, int lines)
    {
        var label = new Label {
            AccessibleName = accessibleName, AutoSize = true, Width = width, Margin = new Padding(0, 3, 0, 3),
            MaximumSize = new Size(width, 0), MinimumSize = new Size(width, page.Font.Height * lines)
        };
        page.Controls.Add(label);
        return label;
    }

    private string TodayStatusText()
    {
        if (trackingDisable.IsDisabled(DateTime.UtcNow))
            return trackingDisable.Description() + ".\n"
                + "Session, daily and bedtime limits are not enforced while the timer is disabled.";
        var lines = new List<string>();
        if (!defaults.Enabled) lines.Add("Session limit off.");
        else if (nextTurn.Waiting) lines.Add("Session: waiting for the next turn to start.");
        else if (session.TimeUp)
            lines.Add(session.SecondsUntilSleep > 0
                ? "Session: time’s up — buffer time, sleep in "
                    + FormatDuration((int)Math.Ceiling(session.SecondsUntilSleep)) + " if play continues."
                : "Session: time’s up.");
        else lines.Add("Session: " + FormatDuration(session.SecondsRemaining) + " left ("
            + (state == PlayerState.Playing ? "counting now"
                : freeChromeSite != "" ? "free-language video, not counting"
                : session.Elapsed > 0 ? "paused" : "not started yet") + ").");
        if (!dailyLimit.Enabled) lines.Add("Daily limit off.");
        else
        {
            int limit = dailyLimit.Minutes * 60;
            int used = (int)Math.Min(limit, dailyUsage.SecondsUsed);
            lines.Add(used >= limit
                ? "Today: daily limit reached (" + BufferNote(dailyLimit.BufferMinutes) + ")."
                : "Today: " + FormatDuration(used) + " used, " + FormatDuration(limit - used)
                    + " left of " + FormatDuration(limit) + " (" + BufferNote(dailyLimit.BufferMinutes) + ").");
        }
        if (!bedtime.Enabled) lines.Add("Bedtime off.");
        else if (bedtime.Includes(DateTime.Now))
            lines.Add("Bedtime now: " + ClockTime(bedtime.Start) + "–" + ClockTime(bedtime.End)
                + " (" + BufferNote(bedtime.BufferMinutes) + ").");
        else
        {
            DateTime? start = bedtime.UpcomingStart(DateTime.Now);
            lines.Add("Bedtime starts " + ClockTime(bedtime.Start)
                + (start.HasValue ? " (in " + FormatDuration((int)(start.Value - DateTime.Now).TotalSeconds) + ")" : "")
                + " (" + BufferNote(bedtime.BufferMinutes) + ").");
        }
        return String.Join("\n", lines.ToArray());
    }

    private string LimitsStatusText()
    {
        return "Session: " + (defaults.Enabled ? "" : "off — ")
            + MinutesText(defaults.StartingMinutes) + " + " + BufferNote(defaults.BufferMinutes) + ".\n"
            + "Daily: " + (dailyLimit.Enabled ? MinutesText(dailyLimit.Minutes) + " a day + "
                + BufferNote(dailyLimit.BufferMinutes) + "." : "off.") + "\n"
            + "Bedtime: " + (bedtime.Enabled ? ClockTime(bedtime.Start) + "–" + ClockTime(bedtime.End)
                + " + " + BufferNote(bedtime.BufferMinutes) + "." : "off.");
    }

    private string CountsStatusText()
    {
        string free = freeLanguages.Enabled
            ? "Free languages on: " + String.Join(", ", freeLanguages.Codes.ToArray())
                + " — those Chrome videos do not count against the session or daily limit, "
                + "but bedtime still applies."
            : "Free languages off.";
        return free + "\n" + ExtensionStatusText();
    }

    private string FamilyStatusText()
    {
        if (familyPath == null) return "Family network is unavailable in preview.";
        if (familyLink == null) return "Not linked to a family network.";
        return "Linked as " + familyLink.DisplayName + ". "
            + (familyNetwork != null ? "Other devices can reach this device."
                : "Other devices cannot reach this device yet; the timer keeps trying to connect.");
    }

    private string SetupStatusText()
    {
        string pinStatus = preview ? "Parent PIN: not asked in preview."
            : pin.Exists ? "Parent PIN: set. It is asked once, when this panel opens."
            : "Parent PIN: not set.";
        string tamper = tamperWatch != null
            ? "Tamper check: the settings fingerprint is checked at startup and every minute; "
                + "changes made outside the timer are written to the events log."
            : "Tamper check: unavailable in preview.";
        return pinStatus + "\n" + tamper + "\n" + ExtensionStatusText();
    }

    // Read-only: this never starts a grace period or saves anything, and the
    // heartbeat file check is cached so the once-a-second panel refresh does
    // not scan the folder every time.
    private string ExtensionStatusText()
    {
        if (preview) return "Chrome extension: not checked in preview.";
        if (heartbeatWarned)
            return "Chrome extension: not reporting — videos in Chrome may not be counted. "
                + "Check it at chrome://extensions.";
        if (chromeSite != "" || freeChromeSite != "")
            return "Chrome extension: reporting (a video is playing now).";
        double now = clock.Elapsed.TotalSeconds;
        if (panelExtensionCache != null && now - panelExtensionCheckedAt < 5) return panelExtensionCache;
        panelExtensionCheckedAt = now;
        DateTime utcNow = DateTime.UtcNow;
        DateTime? beat = ChromePlayback.LastHeartbeat(chromeDirectory, utcNow);
        if (!beat.HasValue)
            panelExtensionCache = "Chrome extension: no heartbeat seen yet — open Chrome "
                + "with the extension enabled so videos are counted.";
        else
        {
            int age = Math.Max(0, (int)(utcNow - beat.Value).TotalSeconds);
            panelExtensionCache = age <= 90 ? "Chrome extension: reporting."
                : ChromeRunning()
                    ? "Chrome extension: not reporting for " + FormatDuration(age)
                        + " — videos in Chrome may not be counted. Check it at chrome://extensions."
                    : "Chrome extension: last reported " + FormatDuration(age) + " ago (Chrome is not running).";
        }
        return panelExtensionCache;
    }

    internal static string FormatDuration(int seconds)
    {
        seconds = Math.Max(0, seconds);
        return seconds >= 3600
            ? String.Format("{0}:{1:00}:{2:00}", seconds / 3600, seconds / 60 % 60, seconds % 60)
            : String.Format("{0:00}:{1:00}", seconds / 60, seconds % 60);
    }

    internal static string BufferNote(int minutes)
    {
        return minutes <= 0 ? "no buffer"
            : minutes + (minutes == 1 ? " minute buffer" : " minutes buffer");
    }

    private static string MinutesText(int minutes)
    {
        return minutes >= 60 && minutes % 60 == 0
            ? minutes / 60 + (minutes == 60 ? " hour" : " hours")
            : minutes + (minutes == 1 ? " minute" : " minutes");
    }

    private static string ClockTime(int minutes)
    {
        return String.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes / 60, minutes % 60);
    }

    private void ControlPanelClosed(object sender, FormClosedEventArgs e)
    {
        adminSession = false;
        if (controlPanel == sender) controlPanel = null;
        ((Form)sender).Dispose();
    }

    private void StartNewTurn()
    {
        if (!Authorize()) return;
        nextTurn.StartNow();
        ResetTurn(state == PlayerState.Playing);
        Log("Parent started a new turn");
    }

    private void ChangePin()
    {
        if (!Authorize()) return;
        string replacement = ParentPin.Prompt("Change parent PIN", "Enter and confirm a PIN with 4 to 12 digits.", true);
        if (replacement != null) { pin.Save(replacement); RefreshTamperBaseline("parent PIN file"); }
    }

    private string StartupLabel()
    {
        return "Start with Windows: " + (StartsWithWindows() ? "on" : "off");
    }

    private void ToggleStartup()
    {
        if (!Authorize()) return;
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
        {
            if (StartsWithWindows()) key.DeleteValue("RobloxTimerMvp", false);
            else key.SetValue("RobloxTimerMvp", StartupCommand());
        }
        RefreshTamperBaseline("Start with Windows setting");
    }

    private string AutomaticLabel()
    {
        return "Automatic updates: " + (AutomaticUpdatesEnabled() ? "on" : "off");
    }

    private void ToggleAutomaticUpdates()
    {
        if (!Authorize("Enter the parent PIN to change automatic updates.")) return;
        try
        {
            if (AutomaticUpdatesEnabled()) File.Delete(automaticUpdatePath);
            else File.WriteAllText(automaticUpdatePath, "enabled");
            RefreshTamperBaseline("automatic updates setting");
            nextAutomaticCheck = 0;
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
    }

    private void EditFreeLanguages()
    {
        if (!Authorize("Enter the parent PIN to change free languages.")) return;
        editingTime = true;
        try
        {
            var choice = TimerSettingsDialog.FreeLanguagesDialog(freeLanguages);
            if (choice == null) return;
            choice.Save(freeLanguagesPath);
            freeLanguages = choice;
            RefreshTamperBaseline("free languages setting");
            Log(freeLanguages.Enabled
                ? "Free languages: " + String.Join(", ", freeLanguages.Codes.ToArray())
                : "Free languages off");
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        finally { editingTime = false; }
    }

    private void LaunchUpdater(string automaticToken = null)
    {
        string folder = Path.GetDirectoryName(Application.ExecutablePath);
        string updater = Path.Combine(folder, "Update Screen Session Timer.exe");
        if (!File.Exists(updater))
        {
            if (automaticToken != null) { Log("Automatic updater executable is missing"); return; }
            MessageBox.Show("Update Screen Session Timer.exe is missing. The updater belongs next to Screen Session Timer.exe. "
                + "Re-extract the Windows ZIP or rebuild your Git checkout to restore it.", AppInfo.Name);
            return;
        }

        try
        {
            var start = new ProcessStartInfo(updater, automaticToken == null ? "" : "--automatic " + automaticToken) {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = automaticToken != null
            };
            using (Process.Start(start)) { }
        }
        catch (Win32Exception error)
        {
            if (automaticToken != null) Log("Could not open the automatic updater. " + error.Message);
            else MessageBox.Show("Could not open the updater. " + error.Message, AppInfo.Name);
        }
    }

    private bool AutomaticUpdatesEnabled()
    {
        return automaticUpdatePath != null && File.Exists(automaticUpdatePath);
    }

    private bool CheckAutomaticUpdate(double now, bool activeOrUnknown)
    {
        if (preview) return false;
        if (activeOrUnknown || sessionCutoff.Pending) updateIdleSince = null;
        else if (!updateIdleSince.HasValue) updateIdleSince = now;

        bool idle = updateIdleSince.HasValue && now - updateIdleSince.Value >= 300;
        bool ready = idle && AutomaticUpdatesEnabled() && !updatePromptOpen && !editingTime && !menu.Visible && Form.ActiveForm == null;
        if (automaticRequest != null && automaticRequest.WaitOne(0))
        {
            if (ready && now < automaticRequestExpires)
            {
                ExitThread();
                return true;
            }
            automaticDecline.Set();
            nextAutomaticCheck = now + 300;
        }
        if (!ready || now < nextAutomaticCheck) return false;

        if (automaticRequest != null) automaticRequest.Dispose();
        if (automaticDecline != null) automaticDecline.Dispose();
        string token = Guid.NewGuid().ToString("N");
        string request = @"Local\ScreenSessionTimer.AutoUpdate." + token;
        automaticRequest = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, request);
        automaticDecline = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, request + ".Declined");
        automaticRequestExpires = now + 900;
        nextAutomaticCheck = now + 6 * 3600;
        LaunchUpdater(token);
        return false;
    }

    private static Bitmap CreateParentLockIcon()
    {
        var icon = new Bitmap(16, 16);
        using (var graphics = Graphics.FromImage(icon))
        using (var outline = new Pen(SystemColors.MenuText, 1.5f))
        using (var body = new SolidBrush(SystemColors.MenuText))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.DrawArc(outline, 4.5f, 2, 7, 9, 180, 180);
            graphics.FillRectangle(body, 3, 6, 10, 8);
        }
        return icon;
    }

    internal static Icon LoadTrayIcon()
    {
        using (var stream = typeof(TimerApp).Assembly.GetManifestResourceStream("ScreenSessionTimer.Tray.ico"))
        using (var icon = new Icon(stream, SystemInformation.SmallIconSize))
            return (Icon)icon.Clone();
    }

    private void EndTurn()
    {
        if (!defaults.Enabled || nextTurn.Waiting || !Authorize("Enter the parent PIN to end this turn.")) return;
        nextTurn.End(state);
        ResetTurn(false);
        overlay.Hide();
        Log("Parent ended the turn. Waiting for the next Roblox experience.");
    }

    private void ResetTurn(bool alreadyPlaying)
    {
        if (speech != null) speech.SpeakAsyncCancelAll();
        session.Reset(clock.Elapsed.TotalSeconds, alreadyPlaying, alreadyPlaying && robloxState == PlayerState.Playing);
        lastActivityWasChrome = alreadyPlaying && chromeSite != "";
        visibility.ShowNow();
        sessionCutoff.Clear();
        // A legitimately ended or restarted turn clears the saved state at
        // once; EndTurn saves its waiting state through here too.
        PersistSession(clock.Elapsed.TotalSeconds, true);
    }

    private void ChangeTrackingDisable()
    {
        if (!Authorize("Enter the parent PIN to change whether the timer runs.")) return;
        int? hours = trackingDisable.IsDisabled(DateTime.UtcNow) ? 0 : TimerSettingsDialog.DisableTimer();
        if (!hours.HasValue) return;
        try
        {
            trackingDisable.Set(hours.Value, DateTime.UtcNow);
            RefreshTamperBaseline("tracking disable setting");
            RefreshTrackingDisable();
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
    }

    private bool RefreshTrackingDisable()
    {
        bool disabled = trackingDisable.IsDisabled(DateTime.UtcNow);
        if (disabled == wasDisabled) return disabled;
        wasDisabled = disabled;
        if (!disabled && trackingDisable.HasExpiredDisable(DateTime.UtcNow))
        {
            // Clear the expired deadline so it is only honoured once, even
            // across restarts.
            try { trackingDisable.Set(0, DateTime.UtcNow); RefreshTamperBaseline("tracking disable setting"); }
            catch (IOException error) { Log("Could not clear the expired timer pause: " + error.Message); }
            catch (UnauthorizedAccessException error) { Log("Could not clear the expired timer pause: " + error.Message); }
        }
        state = robloxState = candidate = PlayerState.Closed;
        chromeSite = "";
        displayedLimit = null;
        cutoffRetryAt = 0;
        UpdateDaily(false, DateTimeOffset.Now, clock.Elapsed.TotalSeconds);
        nextTurn.StartNow();
        ResetTurn(false);
        overlay.Hide();
        tray.Text = disabled ? AppInfo.Name + " · Disabled" : preview ? AppInfo.Name + " · test" : AppInfo.Name;
        Log(disabled ? trackingDisable.Description() : "Timer enabled");
        return disabled;
    }

    private void EditRemaining()
    {
        if (!Authorize("Enter the parent PIN to change this turn.")) return;
        editingTime = true;
        try
        {
            int? remaining = TimerSettingsDialog.Remaining(session.SecondsRemaining);
            if (!remaining.HasValue) return;
            SetTurnRemaining(remaining.Value);
        }
        finally { editingTime = false; }
    }

    private void SetTurnRemaining(int seconds)
    {
        if (speech != null) speech.SpeakAsyncCancelAll();
        session.SetRemaining(clock.Elapsed.TotalSeconds, seconds);
        sessionCutoff.Clear();
        PersistSession(clock.Elapsed.TotalSeconds, true);
        Log("Parent set remaining time to " + FormatClock(seconds));
    }

    private void ConfigureFamily()
    {
        if (!Authorize("Enter the parent PIN to manage the family network.")) return;
        bool linked = familyLink != null;
        FamilyLink selected;
        if (FamilyControls.Configure(familyLink, out selected) != DialogResult.OK) return;
        bool renamed = linked && selected != null && selected.Name != familyLink.Name;
        try
        {
            if (selected == null) File.Delete(familyPath);
            else selected.Save(familyPath);
            RefreshTamperBaseline("family network settings");
            StartFamily(selected);
            if (selected != null) MessageBox.Show((renamed ? "This device now appears as " + selected.DisplayName + "." : linked ? "The family passphrase on this device was updated."
                : "This device is linked. Open Family network to copy its code.")
                + (familyNetwork == null ? " Other devices cannot reach it yet. The timer will keep trying to connect." : ""), "Family network");
        }
        catch (Exception error) { MessageBox.Show(error.Message, "Family network"); }
    }

    private void StartFamily(FamilyLink link)
    {
        if (familyNetwork != null) familyNetwork.Dispose();
        familyNetwork = null;
        familyLink = link;
        if (link == null) return;
        var handle = overlay.Handle;
        try { OpenFamilyNetwork(); }
        catch (System.Net.Sockets.SocketException error)
        {
            Log("Family network could not start. Trying again every 30 seconds: " + error.Message);
            familyRetryAt = clock.Elapsed.TotalSeconds + 30;
        }
    }

    private void OpenFamilyNetwork()
    {
        var link = familyLink;
        familyNetwork = new FamilyNetwork(link, minutes => ApplyFamilyTime(link, minutes), Log, () => ReadFamilyStatus(link));
    }

    // The network ports can be busy for a moment, such as when the timer has
    // just restarted. Without a retry this device stays unreachable until the
    // next restart.
    private void RetryFamilyNetwork(double now)
    {
        if (familyLink == null || familyNetwork != null || now < familyRetryAt) return;
        familyRetryAt = now + 30;
        try { OpenFamilyNetwork(); }
        catch (System.Net.Sockets.SocketException) { return; }
        Log("Family network started");
    }

    private FamilyStatus ReadFamilyStatus(FamilyLink link)
    {
        var status = new System.Threading.Tasks.TaskCompletionSource<FamilyStatus>();
        try
        {
            overlay.BeginInvoke((Action)delegate {
                if (status.Task.IsCanceled) return;
                if (familyLink != link) { status.TrySetResult(FamilyStatus.Unknown); return; }
                if (trackingDisable.IsDisabled(DateTime.UtcNow) || !defaults.Enabled)
                    status.TrySetResult(new FamilyStatus("DISABLED"));
                else if (nextTurn.Waiting || (session.Elapsed == 0 && state != PlayerState.Playing))
                    status.TrySetResult(new FamilyStatus("IDLE"));
                else status.TrySetResult(new FamilyStatus(!screenLocked && state == PlayerState.Playing ? "ACTIVE" : "PAUSED", session.SecondsRemaining));
            });
        }
        catch (InvalidOperationException) { return FamilyStatus.Unknown; }
        if (status.Task.Wait(700)) return status.Task.Result;
        status.TrySetCanceled();
        return FamilyStatus.Unknown;
    }

    private string ApplyFamilyTime(FamilyLink link, int minutes)
    {
        var applied = new System.Threading.Tasks.TaskCompletionSource<string>();
        try
        {
            overlay.BeginInvoke((Action)delegate {
                if (applied.Task.IsCanceled) return;
                if (familyLink != link || trackingDisable.IsDisabled(DateTime.UtcNow)
                    || !defaults.Enabled || nextTurn.Waiting || editingTime || (session.Elapsed == 0 && state != PlayerState.Playing))
                {
                    applied.TrySetResult("NO_TURN");
                    return;
                }
                SetTurnRemaining(minutes * 60);
                visibility.ShowNow();
                applied.TrySetResult("APPLIED");
            });
        }
        catch (InvalidOperationException) { return "UNAVAILABLE"; }
        if (applied.Task.Wait(2200)) return applied.Task.Result;
        applied.TrySetCanceled();
        return "UNAVAILABLE";
    }

    private void EditDefaults()
    {
        if (!Authorize("Enter the parent PIN to change the default limits.")) return;
        editingTime = true;
        try
        {
            TimerDefaults newDefaults = TimerSettingsDialog.Defaults(defaults);
            if (newDefaults == null) return;
            newDefaults.Save(defaultsPath);
            RefreshTamperBaseline("timer limits");
            bool enabledChanged = defaults.Enabled != newDefaults.Enabled;
            bool limitsChanged = defaults.StartingMinutes != newDefaults.StartingMinutes
                || defaults.BufferMinutes != newDefaults.BufferMinutes;
            defaults = newDefaults;
            if (enabledChanged)
            {
                session.SetDefaults(defaults.StartingMinutes * 60, defaults.SleepAfterMinutes * 60);
                nextTurn.StartNow();
                ResetTurn(false);
                if (displayedLimit == null) overlay.Hide();
            }
            else if (limitsChanged)
            {
                session.ApplyLimits(defaults.StartingMinutes * 60, defaults.SleepAfterMinutes * 60);
                if (!session.Finished) sessionCutoff.Clear();
                PersistSession(clock.Elapsed.TotalSeconds, true);
                if (speech != null) speech.SpeakAsyncCancelAll();
                visibility.ShowNow();
            }
            Log(defaults.Enabled ? "Default limits set to " + defaults.StartingMinutes + " minutes + "
                + defaults.BufferMinutes + " buffer"
                : "Watch and play limit disabled");
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        finally { editingTime = false; }
    }

    private void EditBedtime()
    {
        if (!Authorize("Enter the parent PIN to change the bedtime schedule.")) return;
        editingTime = true;
        try
        {
            var choice = TimerSettingsDialog.Bedtime(bedtime);
            if (choice == null) return;
            choice.Save(bedtimePath);
            RefreshTamperBaseline("bedtime schedule");
            bedtime = choice;
            bedtimeGrace.SetBufferMinutes(bedtime.BufferMinutes);
            limitWarnings.Remove(LimitKind.Bedtime);
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        finally { editingTime = false; }
    }

    private void EditDailyLimit()
    {
        if (!Authorize("Enter the parent PIN to change the daily limit.")) return;
        editingTime = true;
        try
        {
            var choice = TimerSettingsDialog.DailyLimit(dailyLimit);
            if (choice == null) return;
            choice.Save(dailyLimitPath);
            RefreshTamperBaseline("daily limit");
            dailyLimit = choice;
            limitWarnings.Remove(LimitKind.Daily);
            UpdateDaily(false, DateTimeOffset.Now, clock.Elapsed.TotalSeconds);
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        finally { editingTime = false; }
    }

    private bool SpeakReminder(string message)
    {
        try
        {
            if (speech == null) speech = new System.Speech.Synthesis.SpeechSynthesizer();
            speech.SpeakAsyncCancelAll();
            speech.SpeakAsync(message);
            return true;
        }
        catch (InvalidOperationException error) { Log("Speech unavailable: " + error.Message); }
        catch (System.Runtime.InteropServices.COMException error) { Log("Speech unavailable: " + error.Message); }
        return false;
    }

    private static bool StartsWithWindows()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            return key != null && String.Equals(key.GetValue("RobloxTimerMvp") as string,
                StartupCommand(), StringComparison.OrdinalIgnoreCase);
    }

    private static string StartupCommand() { return "\"" + Application.ExecutablePath + "\""; }

    private bool Authorize(string instruction = "Enter the parent PIN.", bool update = false)
    {
        if (preview) return true;
        if (adminSession && !update) return true;
        string value = ParentPin.Prompt(AppInfo.Name, instruction, false, update);
        if (value == null) return false;
        if (pin.Matches(value)) return true;
        MessageBox.Show("Incorrect parent PIN.", AppInfo.Name);
        return false;
    }

    // Windows Forms opens the tray menu only for a right-click. This is the method it uses, so a left-click
    // places, focuses and closes the menu in exactly the same way.
    private void ShowTrayMenu()
    {
        typeof(NotifyIcon).GetMethod("ShowContextMenu",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(tray, null);
    }

    // An unexpected error in one tick must not reach Windows Forms' crash dialog,
    // whose Quit button would close the timer. Log it once and keep polling.
    private string lastTickError;

    private void GuardedTick()
    {
        try
        {
            Tick();
            lastTickError = null;
        }
        catch (Exception error)
        {
            string text = error.GetType().Name + ": " + error.Message;
            if (text != lastTickError) Log("Unexpected error in the timer loop: " + error);
            lastTickError = text;
        }
    }

    private void RefreshTamperBaseline(string name)
    {
        if (tamperWatch != null) tamperWatch.RefreshOne(name, Log);
    }

    private void RestoreSession()
    {
        if (sessionStatePath == null) return;
        if (trackingDisable.HasExpiredDisable(DateTime.UtcNow))
        {
            // The pause ended while the timer was closed, which starts a
            // fresh turn just as it does while running.
            try { trackingDisable.Set(0, DateTime.UtcNow); RefreshTamperBaseline("tracking disable setting"); }
            catch (IOException error) { Log("Could not clear the expired timer pause: " + error.Message); }
            catch (UnauthorizedAccessException error) { Log("Could not clear the expired timer pause: " + error.Message); }
            SessionState.Clear(sessionStatePath);
            Log("Timer pause ended while the timer was closed. Starting a fresh turn.");
            return;
        }
        if (!defaults.Enabled || trackingDisable.IsDisabled(DateTime.UtcNow)) return;
        bool invalid;
        var saved = SessionState.Load(sessionStatePath, out invalid);
        if (saved == null && !invalid) return;
        double now = clock.Elapsed.TotalSeconds;
        if (invalid)
        {
            // An unreadable saved turn must not become a fresh turn.
            saved = new SessionState {
                Elapsed = defaults.SleepAfterMinutes * 60, StopAt = defaults.StartingMinutes * 60,
                Limit = defaults.SleepAfterMinutes * 60, Cutoff = true
            };
            Log("Tamper check: the saved session state was unreadable. Treating the turn as expired.");
        }
        session.Restore(saved, now);
        nextTurn.Restore(saved.Waiting, saved.NeedsHome);
        state = saved.Playing ? PlayerState.Playing : PlayerState.Closed;
        robloxState = candidate = saved.RobloxPlaying ? PlayerState.Playing : PlayerState.Closed;
        lastActivityWasChrome = saved.Playing && !saved.RobloxPlaying;
        if (saved.Cutoff || session.Finished)
        {
            // A fresh cutoff state: only a sleep followed by wake and unlock,
            // or a parent starting a new turn, can renew this turn.
            sessionCutoff.Start(now);
            Log("Restored an expired turn after restart. Waiting for a parent or a confirmed wake and unlock.");
        }
        else if (saved.Waiting)
            Log("Restored the wait for the next turn after restart.");
        else
            Log("Restored the current turn after restart: " + FormatClock((int)session.Elapsed)
                + " used, " + FormatClock(session.SecondsRemaining) + " remaining.");
    }

    private void PersistSession(double now, bool force)
    {
        if (sessionStatePath == null || !defaults.Enabled
            || trackingDisable.IsDisabled(DateTime.UtcNow)) return;
        bool worthSaving = nextTurn.Waiting || sessionCutoff.Pending || session.Elapsed > 0
            || session.StopAt != defaults.StartingMinutes * 60
            || session.Limit != defaults.SleepAfterMinutes * 60;
        if (!worthSaving)
        {
            if (savedSessionSignature != "")
            {
                SessionState.Clear(sessionStatePath);
                savedSessionSignature = "";
            }
            return;
        }
        var saved = new SessionState {
            Elapsed = session.Elapsed, StopAt = session.StopAt, Limit = session.Limit,
            Waiting = nextTurn.Waiting, NeedsHome = nextTurn.NeedsHome,
            Cutoff = sessionCutoff.Pending,
            Playing = state == PlayerState.Playing && !nextTurn.Waiting && !sessionCutoff.Pending,
            RobloxPlaying = robloxState == PlayerState.Playing && !nextTurn.Waiting && !sessionCutoff.Pending
        };
        saved.Paused = !saved.Playing && !saved.Waiting && !saved.Cutoff && session.Elapsed > 0;
        string signature = String.Join("\n", saved.Lines());
        if (signature == savedSessionSignature) return;
        if (!force && now - lastSessionSave < 5) return;
        try
        {
            saved.Save(sessionStatePath);
            savedSessionSignature = signature;
            lastSessionSave = now;
            sessionSaveFailed = false;
        }
        catch (IOException error) { ReportSessionSaveFailure(error); }
        catch (UnauthorizedAccessException error) { ReportSessionSaveFailure(error); }
    }

    private void ReportSessionSaveFailure(Exception error)
    {
        if (sessionSaveFailed) return;
        sessionSaveFailed = true;
        Log("Could not save the current turn: " + error.Message);
    }

    // The session clock is monotonic, but grace and pause deadlines are wall
    // clock. If the clock jumps backwards while running, move those deadlines
    // with it so no extra time appears. Forward jumps only bring deadlines
    // closer, and a jump reported with a wake from sleep is left alone (the
    // grace clamps still bound it).
    private void DetectClockJump(double now)
    {
        DateTime wallUtc = DateTime.UtcNow;
        if (lastTickMonotonic >= 0 && !resumedSinceLastTick)
        {
            double drift = (wallUtc - lastTickWallUtc).TotalSeconds - (now - lastTickMonotonic);
            if (drift < -10)
            {
                var shift = TimeSpan.FromSeconds(drift);
                try
                {
                    dailyUsage.ShiftDeadline(shift, now);
                    bedtimeGrace.ShiftDeadline(shift);
                    trackingDisable.ShiftDeadline(shift);
                    RefreshTamperBaseline("tracking disable setting");
                }
                catch (IOException error) { Log("Could not adjust deadlines after a clock change: " + error.Message); }
                catch (UnauthorizedAccessException error) { Log("Could not adjust deadlines after a clock change: " + error.Message); }
                Log("System clock moved backwards by " + (int)Math.Round(-drift)
                    + " seconds. Stored deadlines were adjusted so no extra time is granted.");
            }
        }
        lastTickMonotonic = now;
        lastTickWallUtc = wallUtc;
        resumedSinceLastTick = false;
    }

    // Warn once per episode when Chrome is running but the extension has not
    // reported a heartbeat (or playback) for over 90 seconds, allowing the
    // same 90 seconds after Chrome or the timer starts for it to appear.
    private void CheckChromeHeartbeat(double now, string site)
    {
        if (preview || screenLocked || now < nextHeartbeatCheck) return;
        nextHeartbeatCheck = now + 5;
        bool relevant = !trackingDisable.IsDisabled(DateTime.UtcNow)
            && (defaults.Enabled || bedtime.Enabled || dailyLimit.Enabled);
        if (!relevant || !ChromeRunning())
        {
            chromeSeenSince = null;
            heartbeatWarned = false;
            return;
        }
        if (!chromeSeenSince.HasValue) chromeSeenSince = now;
        DateTime utcNow = DateTime.UtcNow;
        DateTime? beat = site != "" ? utcNow : ChromePlayback.LastHeartbeat(chromeDirectory, utcNow);
        if (beat.HasValue && (utcNow - beat.Value).TotalSeconds <= 90)
        {
            heartbeatWarned = false;
            return;
        }
        if (heartbeatWarned || now - chromeSeenSince.Value < 90) return;
        heartbeatWarned = true;
        Log("Chrome is running but the extension has not reported in for over 90 seconds. It may be disabled.");
        tray.ShowBalloonTip(10000, "Chrome extension not reporting",
            "Chrome is running, but the Screen Session Timer extension has not reported in. "
            + "It may be disabled or need reloading at chrome://extensions. Videos in Chrome may not be counted.",
            ToolTipIcon.Warning);
    }

    private static bool ChromeRunning()
    {
        bool found = false;
        try
        {
            foreach (var process in Process.GetProcessesByName("chrome"))
                using (process) found = true;
        }
        catch (Win32Exception) { }
        return found;
    }

    private void Tick()
    {
        if (!updatePromptOpen && requestUpdate.WaitOne(0))
        {
            updatePromptOpen = true;
            try
            {
                if (Authorize("Enter the parent PIN to close the timer for an update.", update: true))
                {
                    System.Threading.Mutex updater;
                    if (System.Threading.Mutex.TryOpenExisting(@"Local\ScreenSessionTimer.Updater", out updater))
                    {
                        updater.Dispose();
                        ExitThread();
                        return;
                    }
                }
                declineUpdate.Set();
            }
            finally { updatePromptOpen = false; }
        }
        double now = clock.Elapsed.TotalSeconds;
        if ((replay && now > 45) || (preview && !replay && now > 180)) { ExitThread(); return; }
        DetectClockJump(now);
        PersistSession(now, false);
        RetryFamilyNetwork(now);
        if (tamperWatch != null && now >= nextTamperCheck)
        {
            nextTamperCheck = now + 60;
            tamperWatch.CheckWhileRunning(Log);
        }
        // While the timer is disabled nothing is being enforced, so restarting it
        // for an update can't cut into a turn: let automatic updates run.
        if (RefreshTrackingDisable()) { CheckAutomaticUpdate(now, false); return; }

        IntPtr window = IntPtr.Zero;
        PlayerState observed = replay ? (now < 1 ? PlayerState.Home : PlayerState.Playing) : RobloxPlayer.Observe(out window);
        if (observed != robloxState && observed == candidate)
        {
            robloxState = observed;
            Log("Roblox state: " + robloxState);
        }
        candidate = observed;
        var playback = replay ? new ChromePlaybackState()
            : ChromePlayback.Read(chromeDirectory, DateTime.UtcNow, freeLanguages.ActiveCodes());
        string site = playback.Counted;
        if (site != chromeSite)
        {
            chromeSite = site;
            Log(site == "" ? "Chrome playback stopped" : "Chrome playback: " + ChromePlayback.DisplayName(site));
        }
        if (playback.Free != freeChromeSite)
        {
            freeChromeSite = playback.Free;
            if (freeChromeSite != "")
                Log("Free-language playback not counting: " + ChromePlayback.DisplayName(freeChromeSite)
                    + " (" + playback.FreeLanguage + ")");
        }
        bool chromePlaying = site != "" && !screenLocked;
        state = screenLocked ? PlayerState.Closed : chromePlaying ? PlayerState.Playing : robloxState;
        CheckChromeHeartbeat(now, site);
        if (CheckAutomaticUpdate(now, site != "" || observed == PlayerState.Playing || observed == PlayerState.Unknown)) return;
        if (sessionCutoff.CanRestart)
        {
            nextTurn.StartNow();
            ResetTurn(state == PlayerState.Playing);
            Log("Windows woke and was unlocked after the session cutoff. Started a new turn.");
        }
        var wall = DateTimeOffset.Now;
        bool active = state == PlayerState.Playing;
        // Roblox running in a state the timer can't read pauses the session count,
        // but still counts for bedtime and the daily limit.
        bool limitActive = CountsForDayLimits(state);
        // Free-language videos do not count against the session or daily limit,
        // but bedtime still applies to them.
        bool bedtimeActive = BedtimeApplies(limitActive, playback, screenLocked);
        var daily = UpdateDaily(limitActive, wall, now);
        var bedtimeNotice = GetBedtimeNotice(bedtimeActive, wall);
        bool trackingWatchLimit = defaults.Enabled && nextTurn.CanTrack(state);
        if (trackingWatchLimit && !sessionCutoff.Pending)
        {
            if (state == PlayerState.Playing) lastActivityWasChrome = chromePlaying;
            session.Update(state, now, screenLocked ? PlayerState.Closed : robloxState, chromePlaying);
            if (session.SleepRequested)
            {
                sessionCutoff.Start(now);
                PersistSession(now, true);
                Log("Session sleep cutoff reached");
            }
        }
        if (!bedtimeActive) cutoffRetryAt = 0;
        var watch = active && trackingWatchLimit
            ? new LimitNotice(LimitKind.Session, 0, session.UntilTimeUp,
                sessionCutoff.Pending ? sessionCutoff.UntilSleep(now) : session.SecondsUntilSleep,
                sessionCutoff.Pending ? 0 : session.BufferSeconds) : null;
        if (watch == null && daily == null && bedtimeNotice != null && !bedtimeNotice.Grace && bedtimeNotice.Remaining > 600)
            bedtimeNotice = null;
        var selected = LimitNotice.Earlier(LimitNotice.Earlier(watch, bedtimeNotice), daily);
        if (selected != null && selected.Kind != LimitKind.Session)
        {
            ShowOtherLimit(window, now, selected);
            return;
        }
        if (displayedLimit != null) overlay.Hide();
        displayedLimit = null;
        if (!trackingWatchLimit) return;
        if (sessionCutoff.Pending)
        {
            ShowSessionCutoff(window, now, active);
            return;
        }

        string elapsed = FormatClock((int)session.Elapsed);
        if (!String.IsNullOrEmpty(session.Event)) Log(session.Event + " at " + elapsed);
        string warning = session.Message;
        bool alert = !String.IsNullOrEmpty(warning);
        bool critical = session.Countdown > 0 || session.Finished;
        bool overdue = session.TimeUp && !session.Finished && state == PlayerState.Playing;
        if ((state == PlayerState.Closed && !session.Finished) || !visibility.Show(now, alert, critical || session.Alert != Reminder.None))
        {
            nextOverduePulse = 0;
            overlay.Hide();
        }
        else
        {
            if (!overdue) nextOverduePulse = 0;
            string message = warning;
            if (!alert)
                message = session.Finished ? "Time is up"
                    : state == PlayerState.Home ? (lastActivityWasChrome ? "Paused" : "Paused on Home")
                    : state == PlayerState.Unknown ? "Checking Roblox"
                    : session.Loading ? "Loading"
                    : session.TimeUp ? (session.Finished || session.BufferSeconds <= 0 ? "Time to stop"
                        : "Buffer time — sleep in " + FormatClock((int)Math.Ceiling(session.SecondsUntilSleep)))
                    : chromePlaying ? "Watching in Chrome"
                    : freeChromeSite != "" ? "Free language — not counting" : "In experience";
            string heading = realSleepTest ? "Sleep test"
                : session.TimeUp && !session.Finished && state == PlayerState.Playing ? "Buffer time"
                : session.TimeUp && (state == PlayerState.Playing || session.Finished) ? "Time’s up"
                : (chromePlaying ? ChromePlayback.DisplayName(site)
                    : state != PlayerState.Playing && lastActivityWasChrome ? "Session" : "Roblox") + "  " + FormatClock(session.SecondsRemaining);
            overlay.Display(window, heading, message, alert || overdue, !critical);
            if (session.Alert != Reminder.None || (overdue && now >= nextOverduePulse))
            {
                overlay.Pulse();
                if (overdue) nextOverduePulse = now + 3;
            }
        }

        if (session.Alert != Reminder.None)
        {
            bool spoken = preferences.SpeakReminders && SpeakReminder(session.Alert == Reminder.FinalCountdown
                ? "The computer will go to sleep in a few seconds."
                : session.Message);
            if (!spoken) sounds.Alert(preferences.Sounds, session.Alert);
            if (preview) Log("Visual alert: " + session.Alert + (spoken ? " with speech" : TimerSounds.ShouldPlay(preferences.Sounds, session.Alert) ? " with sound" : ""));
        }

    }

    private void ShowSessionCutoff(IntPtr window, double now, bool active)
    {
        if (screenLocked || (!active && !sessionCutoff.ShowNotice(now)))
        {
            overlay.Hide();
            return;
        }
        int remaining = (int)Math.Ceiling(sessionCutoff.UntilSleep(now));
        string message = active && remaining > 0 ? "Parent: Start new turn · Sleep in " + remaining + "s"
            : "Parent: Start new turn from the tray";
        if (sessionCutoff.SleepFailed)
            message = preview && !realSleepTest ? "Test complete · Sleep simulated" : "Sleep failed. Parent: Start new turn";
        overlay.Display(window, "Time’s up", message, true, false);
        if (!editingTime && sessionCutoff.ShouldSleep(now, active, screenLocked))
        {
            sessionCutoff.BeginSleep();
            bool accepted = RequestSleep();
            sessionCutoff.CompleteSleep(clock.Elapsed.TotalSeconds, accepted);
        }
    }

    private LimitNotice UpdateDaily(bool active, DateTimeOffset wall, double now)
    {
        try { return dailyUsage.Update(active && dailyLimit.Enabled, wall, now, dailyLimit.Enabled ? dailyLimit.Minutes : 0, dailyLimit.BufferMinutes); }
        catch (IOException error) { Log("Could not save daily usage: " + error.Message); }
        catch (UnauthorizedAccessException error) { Log("Could not save daily usage: " + error.Message); }
        return null;
    }

    internal static bool CountsForDayLimits(PlayerState state)
    {
        return state == PlayerState.Playing || state == PlayerState.Unknown;
    }

    internal static bool BedtimeApplies(bool active, ChromePlaybackState playback, bool screenLocked)
    {
        return active || (!screenLocked && playback != null && playback.Free != "");
    }

    private LimitNotice GetBedtimeNotice(bool active, DateTimeOffset wall)
    {
        if (!active) return null;
        int period = bedtime.Window(wall.DateTime);
        if (period == 0)
        {
            var start = bedtime.UpcomingStart(wall.DateTime);
            return start.HasValue ? new LimitNotice(LimitKind.Bedtime, bedtime.Window(start.Value),
                (start.Value - wall.DateTime).TotalSeconds, 0, bedtime.BufferMinutes * 60) : null;
        }

        try { bedtimeGrace.Start(period, wall.UtcDateTime); }
        catch (IOException error) { Log("Could not save bedtime deadline: " + error.Message); }
        catch (UnauthorizedAccessException error) { Log("Could not save bedtime deadline: " + error.Message); }
        return new LimitNotice(LimitKind.Bedtime, period, 0, bedtimeGrace.SecondsRemaining(wall.UtcDateTime), bedtime.BufferMinutes * 60);
    }

    private void ShowOtherLimit(IntPtr window, double now, LimitNotice limit)
    {
        displayedLimit = limit;
        bool bedtimeLimit = limit.Kind == LimitKind.Bedtime;
        string name = bedtimeLimit ? "Bedtime" : "Daily limit";
        bool hasBuffer = limit.BufferSeconds > 0;
        string bufferNote = hasBuffer
            ? "then a " + (int)Math.Round(limit.BufferSeconds / 60) + " minute buffer"
            : "no buffer — sleep at zero";
        string heading = limit.Grace && hasBuffer ? name + " buffer"
            : limit.Grace ? bedtimeLimit ? "It’s bedtime" : "Daily limit reached"
            : name + "  " + FormatClock((int)Math.Ceiling(limit.Remaining));
        bool critical = limit.Grace && limit.Remaining <= 10;
        string message = limit.Grace ? limit.Remaining == 0 ? "Computer is going to sleep"
            : "Buffer time — computer will sleep in " + FormatClock((int)Math.Ceiling(limit.Remaining))
            : (bedtimeLimit ? "Until bedtime starts · " : "Game and video time left today · ") + bufferNote;

        LimitNotice previous;
        int stage = limit.WarningStage;
        bool warn = limit.WarningLevel > 0 && (!limitWarnings.TryGetValue(limit.Kind, out previous)
            || previous.Window != limit.Window || previous.WarningLevel < limit.WarningLevel);
        if (visibility.Show(now, warn || critical, warn || critical))
        {
            overlay.Display(window, heading, message, warn || limit.Grace, !critical);
            if (warn || (limit.Grace && now >= nextOverduePulse))
            {
                overlay.Pulse();
                nextOverduePulse = now + 3;
            }
        }
        else overlay.Hide();

        if (warn)
        {
            limitWarnings[limit.Kind] = limit;
            int minutes = (int)Math.Ceiling(limit.Remaining / 60);
            string duration = minutes + (minutes == 1 ? " minute" : " minutes");
            string reason = bedtimeLimit ? "It’s bedtime." : "The daily limit has been reached.";
            string warning = !limit.Grace ? name + (bedtimeLimit ? " starts in " : " will be reached in ") + duration
                    + (hasBuffer ? ", then a " + (int)Math.Round(limit.BufferSeconds / 60) + " minute buffer."
                        : ". No buffer — the computer will sleep at zero.")
                : reason + (limit.Remaining == 0 ? (hasBuffer ? " Buffer time is over." : " No buffer.")
                        + " The computer will go to sleep now."
                    : limit.Remaining <= 10 ? " Buffer time. The computer will go to sleep in ten seconds."
                    : " Buffer time. The computer will sleep in " + duration + " if you keep playing or watching.");
            Reminder sound = !limit.Grace && limit.Remaining > 300 ? Reminder.TenMinutesLeft
                : !limit.Grace && limit.Remaining > 60 ? Reminder.FiveMinutesLeft
                : !limit.Grace ? Reminder.OneMinuteLeft
                : stage == 3 ? Reminder.TimeUp : stage == 4 ? Reminder.FiveMinutesOver
                : stage == 5 ? Reminder.OneMinuteLeft : Reminder.FinalCountdown;
            if (!preferences.SpeakReminders || !SpeakReminder(warning)) sounds.Alert(preferences.Sounds, sound);
            Log(warning);
        }
        if (limit.Grace && limit.Remaining == 0 && now >= cutoffRetryAt && !editingTime)
        {
            RequestSleep();
            cutoffRetryAt = clock.Elapsed.TotalSeconds + 10;
        }
    }
    private bool RequestSleep()
    {
        if (preview && !realSleepTest)
        {
            Log("Sleep simulated");
            return false;
        }
        try
        {
            Log("Calling Windows sleep");
            WindowsSleep.Suspend();
            Log("Windows accepted the sleep request");
            return true;
        }
        catch (Win32Exception error)
        {
            Log("Sleep failed: " + error.Message);
            return false;
        }
    }

    private static string FormatClock(int seconds)
    {
        return String.Format("{0:00}:{1:00}", seconds / 60, seconds % 60);
    }

    private void Log(string message) { Program.Log(logPath, message); }

    protected override void ExitThreadCore()
    {
        polling.Stop();
        familyLink = null;
        if (familyNetwork != null) familyNetwork.Dispose();
        UpdateDaily(false, DateTimeOffset.Now, clock.Elapsed.TotalSeconds);
        // Clean shutdown keeps the current turn for the next start and
        // removes the running marker. The fingerprint is deliberately not
        // refreshed here, so a change made outside the timer shortly before
        // exit is still reported at the next start.
        PersistSession(clock.Elapsed.TotalSeconds, true);
        if (runningMarkerPath != null)
        {
            try { File.Delete(runningMarkerPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        polling.Dispose();
        windowsEvents.Dispose();
        requestUpdate.Dispose();
        declineUpdate.Dispose();
        if (automaticRequest != null) automaticRequest.Dispose();
        if (automaticDecline != null) automaticDecline.Dispose();
        tray.Visible = false;
        tray.Dispose();
        trayIcon.Dispose();
        menu.Dispose();
        parentLockIcon.Dispose();
        overlay.Dispose();
        sounds.Dispose();
        if (speech != null) speech.Dispose();
        Log("Timer stopped");
        base.ExitThreadCore();
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool realSleepTest = Array.IndexOf(args, "--real-sleep-test") >= 0;
        bool replay = realSleepTest || Array.IndexOf(args, "--replay") >= 0;
        bool preview = replay || Array.IndexOf(args, "--preview") >= 0;
        bool selfTest = Array.IndexOf(args, "--self-test") >= 0;
        bool sleepCheck = Array.IndexOf(args, "--check-sleep") >= 0;
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxTimerMvp");
        int logIndex = Array.IndexOf(args, "--log");
        string log = logIndex >= 0 && logIndex + 1 < args.Length ? args[logIndex + 1] : Path.Combine(directory, "events.log");
        try
        {
            if (selfTest) { Test(log); return 0; }
            if (sleepCheck) { WindowsSleep.EnablePrivilege(); Log(log, "Windows sleep privilege available"); return 0; }

            // Any other unexpected error on the UI thread is logged instead of
            // showing the Windows Forms dialog with its Quit button.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e) {
                Log(log, "Unexpected error: " + e.Exception);
            };
            bool owner;
            using (var mutex = new System.Threading.Mutex(true, @"Local\RobloxTimerMvp" + (preview ? "-Preview" : ""), out owner))
            {
                if (!owner) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var pin = new ParentPin(Path.Combine(directory, "parent.pin"));
                if (!preview && !pin.Exists)
                {
                    if (Directory.Exists(directory) && Directory.GetFiles(directory).Length > 0)
                        Log(log, "Tamper check: the parent PIN file was missing although timer data already existed. A new PIN was requested.");
                    string initial = ParentPin.Prompt("Set parent PIN", "Enter and confirm a PIN with 4 to 12 digits.", true);
                    if (initial == null) return 0;
                    Directory.CreateDirectory(directory);
                    pin.Save(initial);
                }
                string preferencesPath = preview ? null : Path.Combine(directory, "overlay.settings");
                string defaultsPath = preview ? null : Path.Combine(directory, "timer-limits.settings");
                Application.Run(new TimerApp(pin, log, preferencesPath, defaultsPath, ChromePlayback.DirectoryPath(directory), preview, replay, realSleepTest));
            }
            return 0;
        }
        catch (Exception error)
        {
            Log(log, error.ToString());
            if (!selfTest && !sleepCheck) MessageBox.Show(error.Message, AppInfo.Name);
            return 1;
        }
    }

    public static void Log(string path, string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Test(string log)
    {
        var timer = new SessionTimer(30, 300, 3600, 4200);
        timer.Update(PlayerState.Home, 0);
        Assert(timer.SecondsRemaining == 3600 && !timer.TimeUp, "The countdown begins at 60:00");
        var freeVideo = new ChromePlaybackState { Free = "youtube", FreeLanguage = "he" };
        Assert(TimerApp.BedtimeApplies(false, freeVideo, false), "Bedtime still applies to a free-language video");
        Assert(!TimerApp.BedtimeApplies(false, freeVideo, true), "A locked screen stops bedtime tracking");
        Assert(!TimerApp.BedtimeApplies(false, new ChromePlaybackState(), false), "Nothing playing, no bedtime");
        Assert(TimerApp.BedtimeApplies(true, new ChromePlaybackState(), false), "Counted activity keeps bedtime");
        Assert(TimerApp.CountsForDayLimits(PlayerState.Unknown) && TimerApp.CountsForDayLimits(PlayerState.Playing)
            && !TimerApp.CountsForDayLimits(PlayerState.Home) && !TimerApp.CountsForDayLimits(PlayerState.Closed),
            "An unreadable Roblox state still counts for bedtime and the daily limit");
        timer.Update(PlayerState.Playing, 1);
        for (int second = 2; second <= 30; second++) timer.Update(PlayerState.Playing, second);
        Assert(timer.Loading && timer.Elapsed == 0 && timer.SecondsRemaining == 3600, "Loading must be free");
        timer.Update(PlayerState.Playing, 32);
        Assert(!timer.Loading && timer.Elapsed == 1 && timer.SecondsRemaining == 3599, "Count after loading");
        timer.Update(PlayerState.Home, 33);
        timer.Update(PlayerState.Playing, 36);
        Assert(timer.Loading && timer.Elapsed == 1, "A short break gets a new grace while preserving play time");
        timer.Update(PlayerState.Unknown, 37);
        timer.Update(PlayerState.Playing, 66);
        Assert(!timer.Loading, "A missed sample should not grant a new grace");
        timer.Update(PlayerState.Home, 70);
        timer.Update(PlayerState.Home, 370);
        Assert(timer.Elapsed == 0, "Five minutes away resets time");
        timer.Update(PlayerState.Playing, 371);
        timer.Reset(372, true);
        timer.Update(PlayerState.Playing, 373);
        Assert(timer.Elapsed == 1, "Parent reset starts a new turn immediately inside a game");
        var warnings = new List<double>();
        int firstCountdown = 0;
        int sleeps = 0;
        bool zeroAtTarget = false;
        var alerts = new List<Reminder>();
        for (int second = 374; second <= 4580; second++)
        {
            timer.Update(PlayerState.Playing, second);
            if (timer.Alert != Reminder.None) alerts.Add(timer.Alert);
            if (timer.Event.StartsWith("Warning:")) warnings.Add(timer.Elapsed);
            if (timer.Elapsed == 3600) zeroAtTarget = timer.SecondsRemaining == 0 && timer.TimeUp && timer.Message.StartsWith("Time to stop. Buffer time");
            if (firstCountdown == 0 && timer.Countdown > 0) firstCountdown = timer.Countdown;
            if (timer.SleepRequested) sleeps++;
        }
        Assert(zeroAtTarget, "Zero and the time-to-stop message must coincide at 60 minutes");
        Assert(String.Join(",", warnings) == "3000,3300,3600,3900,4140", "Warning thresholds must include one minute to sleep");
        Assert(String.Join(",", alerts) == "TenMinutesLeft,FiveMinutesLeft,TimeUp,FiveMinutesOver,OneMinuteLeft,FinalCountdown",
            "Each alert should fire once in order");
        Assert(timer.Finished && timer.Elapsed == 4200 && firstCountdown == 10 && sleeps == 1,
            "The 10-second countdown must end in one sleep request at 70 minutes");
        var cutoff = new SessionCutoff();
        cutoff.Start(4200);
        cutoff.Resume(4200);
        cutoff.Unlock(4200);
        Assert(!cutoff.CanRestart && !cutoff.ShouldSleep(4200.1, true, false), "Earlier Windows events cannot renew an expired turn");
        Assert(cutoff.ShouldSleep(4201, true, false) && !cutoff.ShouldSleep(4201, false, false),
            "The app requests sleep only when a tracked activity is still running");
        cutoff.BeginSleep();
        cutoff.CompleteSleep(4201, true);
        cutoff.Resume(4250);
        cutoff.Resume(4251);
        Assert(!cutoff.CanRestart && !cutoff.ShouldSleep(4309, true, false)
            && cutoff.ShouldSleep(4310, true, false) && !cutoff.ShouldSleep(4310, true, true),
            "A wake alone does not renew the turn, and an unlocked desktop gets a one-minute reminder window");
        cutoff.Unlock(4265);
        Assert(cutoff.CanRestart && !cutoff.ShouldSleep(4310, true, false), "An unlock after waking can start a new turn");
        timer.Reset(4265, true);
        timer.Update(PlayerState.Playing, 4266);
        Assert(!timer.Finished && timer.SecondsRemaining == 3599, "Playback after a confirmed wake counts against a fresh session");
        cutoff.Clear();
        Assert(!cutoff.Pending && !cutoff.CanRestart, "A parent reset or fresh turn clears the cutoff state");
        cutoff.Start(5000);
        cutoff.BeginSleep();
        cutoff.Unlock(5002);
        Assert(!cutoff.CanRestart && !cutoff.ShouldSleep(5061, true, false),
            "An unlock alone does not renew the turn and gives time to read the fallback notice");
        cutoff.Resume(5003);
        Assert(!cutoff.CanRestart, "Events can arrive before Windows returns from the sleep request");
        cutoff.CompleteSleep(5003, false);
        Assert(cutoff.SleepFailed && !cutoff.CanRestart && cutoff.ShowNotice(5006), "A failed sleep keeps the turn expired");
        cutoff.BeginSleep();
        cutoff.Unlock(5064);
        cutoff.Resume(5065);
        cutoff.CompleteSleep(5065, true);
        Assert(cutoff.CanRestart, "Wake and unlock can be delivered in either order during a successful attempt");
        string pinPath = log + ".test-pin";
        try
        {
            var pin = new ParentPin(pinPath);
            pin.Save("1730");
            Assert(pin.Matches("1730") && !pin.Matches("1731"), "Parent PIN verification");
            pin.Save("9262");
            Assert(pin.Matches("9262") && !pin.Matches("1730"), "Parent PIN replacement");
        }
        finally { if (File.Exists(pinPath)) File.Delete(pinPath); }

        Assert(OverlayPosition.Move(OverlayCorner.TopRight, Direction.Left) == OverlayCorner.TopLeft
            && OverlayPosition.Move(OverlayCorner.TopRight, Direction.Down) == OverlayCorner.BottomRight
            && OverlayPosition.Move(OverlayCorner.TopRight, Direction.Up) == OverlayCorner.TopRight
            && OverlayPosition.Move(OverlayCorner.TopRight, Direction.Right) == OverlayCorner.TopRight,
            "Top-right arrows must offer only left and down");
        var area = new Rectangle(-1920, 0, 1920, 1040);
        var size = new Size(325, 108);
        Point left = OverlayPosition.Anchor(OverlayCorner.TopLeft, area, size);
        Point right = OverlayPosition.Anchor(OverlayCorner.TopRight, area, size);
        Assert(OverlayPosition.Slide(right, left, 0) == right && OverlayPosition.Slide(right, left, 1) == left
            && OverlayPosition.Slide(right, left, 0.5).Y == right.Y
            && area.Contains(new Rectangle(left, size)), "Slides and anchors must work on a monitor left of the primary");
        var visibility = new OverlayVisibility();
        visibility.HideForFiveMinutes(10);
        Assert(!visibility.Show(309, false, false) && visibility.Show(309, true, true)
            && !visibility.Show(309.5, false, false) && visibility.Show(310, false, false),
            "The five-minute hide allows warnings without restoring the regular overlay early");
        visibility.HideForFiveMinutes(350);
        visibility.ShowNow();
        Assert(visibility.Show(351, false, false), "The tray can restore the overlay early");
        visibility.HideUntilWarning();
        Assert(!visibility.Show(360, true, false) && !visibility.Show(720, false, false)
            && visibility.Show(721, true, true) && visibility.Show(722, false, false),
            "Minimize waits for the next warning and then restores the regular overlay");

        var next = new NextTurn();
        next.End(PlayerState.Playing);
        Assert(!next.CanTrack(PlayerState.Playing) && !next.CanTrack(PlayerState.Unknown)
            && !next.CanTrack(PlayerState.Playing), "Ending a live turn must wait for the old experience to end");
        Assert(!next.CanTrack(PlayerState.Home) && next.CanTrack(PlayerState.Playing) && !next.Waiting,
            "The next experience can start after returning to Home");
        next.End(PlayerState.Home);
        Assert(!next.CanTrack(PlayerState.Home) && next.CanTrack(PlayerState.Playing),
            "Ending on Home arms the very next experience");
        next.End(PlayerState.Playing);
        Assert(!next.CanTrack(PlayerState.Closed) && next.CanTrack(PlayerState.Playing),
            "Closing Roblox also ends the old experience");
        var newTurn = new SessionTimer(30, 300, 3600, 4200);
        newTurn.Reset(500, false);
        newTurn.Update(PlayerState.Playing, 920);
        Assert(newTurn.Loading && newTurn.SecondsRemaining == 3600, "A fresh turn should begin at 60:00 with loading grace");

        var shared = new SessionTimer(30, 300, 3600, 4200);
        shared.Update(PlayerState.Playing, 1, PlayerState.Closed, true);
        shared.Update(PlayerState.Playing, 2, PlayerState.Closed, true);
        Assert(!shared.Loading && shared.Elapsed == 1, "Chrome playback should count immediately");
        shared.Update(PlayerState.Playing, 3, PlayerState.Playing, true);
        shared.Update(PlayerState.Playing, 4, PlayerState.Playing, false);
        Assert(shared.Loading && shared.Elapsed == 2, "Roblox grace should pause the shared clock when Chrome stops");
        for (int tick = 5; tick <= 34; tick++) shared.Update(PlayerState.Playing, tick, PlayerState.Playing, false);
        Assert(shared.Elapsed == 3, "Roblox should resume the same shared clock after grace");
        shared.Update(PlayerState.Closed, 35, PlayerState.Closed, false);
        shared.Update(PlayerState.Playing, 60, PlayerState.Closed, true);
        shared.Update(PlayerState.Playing, 61, PlayerState.Closed, true);
        Assert(shared.Elapsed == 4 && !shared.Loading, "Stopping playback should preserve the elapsed time through a short break");
        shared.Update(PlayerState.Playing, 62, PlayerState.Playing, true);
        shared.Update(PlayerState.Playing, 63, PlayerState.Playing, true);
        Assert(shared.Elapsed == 6, "Overlapping playback and Roblox should count just once");

        var adjusted = new SessionTimer(0, 300, 600, 900);
        adjusted.Reset(0, true);
        for (int tick = 1; tick <= 100; tick++) adjusted.Update(PlayerState.Playing, tick);
        Assert(adjusted.SecondsRemaining == 500, "Use the configured starting time");
        adjusted.SetRemaining(100, 60);
        Assert(adjusted.SecondsRemaining == 60 && adjusted.Elapsed == 100, "Manual time adjusts only the current countdown");
        adjusted.SetDefaults(180, 240);
        var manualAlerts = new List<Reminder>();
        for (int tick = 101; tick <= 460; tick++)
        {
            adjusted.Update(PlayerState.Playing, tick);
            if (adjusted.Alert != Reminder.None) manualAlerts.Add(adjusted.Alert);
            if (tick == 160) Assert(adjusted.TimeUp && adjusted.Alert == Reminder.TimeUp, "Use the new soft deadline");
        }
        Assert(adjusted.SleepRequested && adjusted.Elapsed == 460, "Manual time preserves this turn’s overtime gap");
        Assert(String.Join(",", manualAlerts) == "TimeUp,OneMinuteLeft,FinalCountdown", "Skip reminders already passed when setting time");
        adjusted.Reset(461, true);
        Assert(adjusted.SecondsRemaining == 180, "New defaults apply on the next turn");
        for (int tick = 462; tick <= 641; tick++) adjusted.Update(PlayerState.Playing, tick);
        Assert(adjusted.Alert == Reminder.TimeUp && adjusted.Message.Contains("1 minute"), "Combine coincident soft and sleep reminders");

        var longOvertime = new SessionTimer(0, 300, 120, 840);
        longOvertime.Reset(0, true);
        for (int tick = 1; tick <= 420; tick++) longOvertime.Update(PlayerState.Playing, tick);
        Assert(longOvertime.Alert == Reminder.FiveMinutesOver && longOvertime.Message.Contains("7 minutes"),
            "The overtime warning must describe the configured sleep cutoff");

        var strict = new SessionTimer(0, 300, 60, 60);
        strict.Reset(0, true);
        for (int tick = 1; tick <= 50; tick++) strict.Update(PlayerState.Playing, tick);
        Assert(strict.Alert == Reminder.FinalCountdown && strict.Countdown == 10, "A strict limit still has a final countdown");
        for (int tick = 51; tick <= 60; tick++) strict.Update(PlayerState.Playing, tick);
        Assert(strict.SleepRequested, "A strict limit can sleep at the soft deadline");
        var noBuffer = new SessionTimer(0, 300, 3600, 3600);
        noBuffer.Reset(0, true);
        var noBufferMessages = new List<string>();
        for (int tick = 1; tick <= 3600; tick++)
        {
            noBuffer.Update(PlayerState.Playing, tick);
            if (noBuffer.Alert != Reminder.None && noBuffer.Alert != Reminder.FinalCountdown)
                noBufferMessages.Add(noBuffer.Message);
        }
        Assert(noBufferMessages.Count == 3 && noBufferMessages.TrueForAll(m => m.Contains("No buffer")),
            "Zero-buffer warnings must say there is no buffer at ten, five and one minute");
        var bufferNote = new SessionTimer(0, 300, 3600, 4200);
        bufferNote.Reset(0, true);
        for (int tick = 1; tick <= 3000; tick++) bufferNote.Update(PlayerState.Playing, tick);
        Assert(bufferNote.Message.EndsWith(", then a 10 minute buffer"), "Warnings must name the buffer as a 10 minute buffer");
        Assert(noBuffer.SleepRequested && noBuffer.BufferSeconds == 0,
            "A zero buffer sleeps at the session limit");
        var changed = new SessionTimer(0, 300, 3600, 4200);
        changed.Reset(0, true);
        for (int tick = 1; tick <= 60; tick++) changed.Update(PlayerState.Playing, tick);
        changed.ApplyLimits(1800, 2400);
        Assert(changed.Elapsed == 60 && changed.SecondsRemaining == 1740 && changed.SecondsUntilSleep == 2340,
            "New limits take effect immediately and keep the used minute");
        changed.Update(PlayerState.Home, 61);
        changed.ApplyLimits(60, 60);
        Assert(changed.TimeUp && changed.SecondsUntilSleep == 0 && changed.Elapsed == 60,
            "Lowering the hard limit while paused keeps the elapsed turn expired");
        changed.Update(PlayerState.Playing, 62);
        Assert(changed.SleepRequested, "The lower hard limit should enforce on the next active tick");
        changed.ApplyLimits(120, 180);
        Assert(!changed.Finished && changed.Elapsed == 60 && changed.SecondsRemaining == 60,
            "Raising the hard limit makes room without giving back time already used");

        var overHardLimit = new SessionTimer(0, 300, 3600, 4200);
        overHardLimit.Reset(0, true);
        for (int tick = 1; tick <= 120; tick++) overHardLimit.Update(PlayerState.Playing, tick);
        overHardLimit.ApplyLimits(60, 60);
        overHardLimit.Update(PlayerState.Playing, 121);
        Assert(overHardLimit.SleepRequested && overHardLimit.Elapsed == 120,
            "Shortening the cutoff cannot discard used time above the new limit");

        string limitsPath = log + ".test-limits";
        try
        {
            File.WriteAllLines(limitsPath, new[] { "60", "70", "True" });
            var migrated = TimerDefaults.Load(limitsPath);
            Assert(migrated.StartingMinutes == 60 && migrated.BufferMinutes == 10 && migrated.SleepAfterMinutes == 70,
                "An old 60/70 settings file migrates to 60 + 10 buffer");
            new TimerDefaults(35, 7).Save(limitsPath);
            var loaded = TimerDefaults.Load(limitsPath);
            Assert(loaded.StartingMinutes == 35 && loaded.BufferMinutes == 7 && loaded.SleepAfterMinutes == 42
                && TimerDefaults.Valid(30, 10) && !TimerDefaults.Valid(30, -1),
                "Persist session time and buffer separately; changing session time keeps the buffer");
        }
        finally { if (File.Exists(limitsPath)) File.Delete(limitsPath); }

        using (var icon = TimerApp.LoadTrayIcon())
            Assert(icon.Width >= 16 && icon.Height >= 16, "The custom tray icon should load");
        Assert(!TimerSounds.ShouldPlay(AlertSounds.Off, Reminder.TimeUp)
            && !TimerSounds.ShouldPlay(AlertSounds.KeyMoments, Reminder.TenMinutesLeft)
            && TimerSounds.ShouldPlay(AlertSounds.KeyMoments, Reminder.TimeUp)
            && TimerSounds.ShouldPlay(AlertSounds.KeyMoments, Reminder.FinalCountdown)
            && TimerSounds.ShouldPlay(AlertSounds.AllReminders, Reminder.FiveMinutesOver),
            "Sound settings must select the expected chimes");

        string settingsPath = log + ".test-settings";
        try
        {
            new OverlayPreferences(settingsPath) {
                Corner = OverlayCorner.BottomLeft, Sounds = AlertSounds.AllReminders, MoveSound = true, SpeakReminders = true
            }.Save();
            var settings = new OverlayPreferences(settingsPath);
            Assert(settings.Corner == OverlayCorner.BottomLeft && settings.Sounds == AlertSounds.AllReminders
                && settings.MoveSound && settings.SpeakReminders, "Overlay preferences must survive a restart");
            settings.Corner = OverlayCorner.TopRight;
            settings.Save();
            Assert(new OverlayPreferences(settingsPath).Corner == OverlayCorner.TopRight, "A second move must update the saved corner");
        }
        finally { if (File.Exists(settingsPath)) File.Delete(settingsPath); }

        string sessionPath = log + ".test-session";
        string baselinePath = log + ".test-baseline";
        try
        {
            if (File.Exists(sessionPath)) File.Delete(sessionPath);
            if (File.Exists(baselinePath)) File.Delete(baselinePath);
            bool invalid;
            Assert(SessionState.Load(sessionPath, out invalid) == null && !invalid,
                "No saved turn is a fresh start, not tampering");
            new SessionState { Elapsed = 3500, StopAt = 3600, Limit = 4200, Paused = true }.Save(sessionPath);
            var saved = SessionState.Load(sessionPath, out invalid);
            Assert(!invalid && saved.Elapsed == 3500 && saved.Paused, "A saved turn must survive a restart");
            var restored = new SessionTimer(30, 300, 3600, 4200);
            restored.Restore(saved, 1000);
            Assert(restored.Elapsed == 3500 && restored.SecondsRemaining == 100,
                "Restarting must resume the turn, not grant a fresh one");
            restored.Update(PlayerState.Closed, 1299);
            Assert(restored.Elapsed == 3500, "Time closed does not count as a break");
            restored.Update(PlayerState.Closed, 1300);
            Assert(restored.Elapsed == 0, "A full break after restarting still resets the turn");
            restored.Restore(new SessionState { Elapsed = 4200, StopAt = 3600, Limit = 4200, Cutoff = true }, 2000);
            Assert(restored.Finished && restored.SecondsRemaining == 0, "A saved cutoff restores as expired");
            var waiting = new NextTurn();
            waiting.Restore(true, true);
            Assert(!waiting.CanTrack(PlayerState.Playing) && !waiting.CanTrack(PlayerState.Home)
                && waiting.CanTrack(PlayerState.Playing), "A saved wait for the next turn must survive a restart");
            File.WriteAllText(sessionPath, "tampered");
            Assert(SessionState.Load(sessionPath, out invalid) == null && invalid,
                "An unreadable saved turn is reported, not treated as fresh");
            SessionState.Clear(sessionPath);
            Assert(!File.Exists(sessionPath), "Ending a turn clears its saved state");

            var tamperLog = new List<string>();
            File.WriteAllText(sessionPath, "original");
            var watch = new TamperWatch(baselinePath, new[] { "test setting" }, new[] { sessionPath });
            watch.CheckAtStartup(tamperLog.Add);
            Assert(tamperLog.Count == 1, "A missing fingerprint is recorded once");
            watch.CheckWhileRunning(tamperLog.Add);
            Assert(tamperLog.Count == 1, "Unchanged settings are not reported");
            File.WriteAllText(sessionPath, "changed");
            watch.CheckWhileRunning(tamperLog.Add);
            Assert(tamperLog.Count == 2 && tamperLog[1].Contains("test setting"),
                "A settings change outside the timer is logged");
            File.Delete(sessionPath);
            watch.CheckWhileRunning(tamperLog.Add);
            Assert(tamperLog.Count == 3 && tamperLog[2].Contains("missing"),
                "A deleted settings file is logged");
        }
        finally
        {
            if (File.Exists(sessionPath)) File.Delete(sessionPath);
            if (File.Exists(baselinePath)) File.Delete(baselinePath);
        }
        Assert(String.Join(",", TimerApp.PanelSectionNames)
                == "Today,Limits,What counts,Warnings & display,Family,Setup & health,Admin",
            "The parent control panel sections stay in their approved order, Today first");
        Assert(TimerApp.FormatDuration(0) == "00:00" && TimerApp.FormatDuration(3599) == "59:59"
                && TimerApp.FormatDuration(3661) == "1:01:01" && TimerApp.FormatDuration(-5) == "00:00",
            "Panel status durations format minutes and hours");
        Assert(TimerApp.BufferNote(0) == "no buffer" && TimerApp.BufferNote(1) == "1 minute buffer"
                && TimerApp.BufferNote(10) == "10 minutes buffer",
            "Panel status names each timer's buffer, including none");

        Log(log, "PASSED: shared activity, configurable limits, manual extensions, warning schedules, grace, break, PIN, sleep request, overlay, preferences, session restore, tamper checks, and parent panel sections.");
    }
}
