using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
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

    public void Start(double now) { Start(now, 0.25); }

    // A remote stop gives a few seconds' notice on screen before sleeping,
    // so the child sees why and the confirmation reply gets out first.
    public void Start(double now, double delaySeconds)
    {
        Pending = true;
        attempted = accepted = resumed = unlocked = false;
        sleepAt = now + delaySeconds;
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
    private const int SuspendStarting = 0x04, EndSession = 0x0016;
    private const int SessionLock = 0x07, SessionUnlock = 0x08;
    private readonly Action suspending, resumed, shuttingDown;
    private readonly Action<bool> lockChanged;
    private readonly bool sessionNotification;
    private readonly IntPtr powerNotification;

    public WindowsSessionEvents(Action suspending, Action resumed, Action shuttingDown,
        Action<bool> lockChanged, Action<string> log)
    {
        this.suspending = suspending;
        this.shuttingDown = shuttingDown;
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
        if (message.Msg == PowerBroadcast && message.WParam.ToInt32() == SuspendStarting) suspending();
        if (message.Msg == EndSession && message.WParam != IntPtr.Zero) shuttingDown();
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

    // End the turn at the hard limit now, buffer included: a parent stopping
    // this device from another family device. Elapsed is kept at or past the
    // limit so a restart restores an expired turn, never a fresh one.
    public void Expire(string reason = "Stopped by a parent")
    {
        Elapsed = Math.Max(Elapsed, limit);
        Finished = true;
        SleepRequested = false;
        Countdown = 0;
        Message = reason;
        Alert = Reminder.None;
        Event = "";
        breakStart = null;
        nextWarning = warnings.Count;
        countdownAnnounced = true;
    }

    // Something is playing that this limit does not count, so the turn is
    // paused but the break has not begun.
    public void HoldBreak(double now)
    {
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
        ResetWithLimits(now, alreadyPlaying, robloxAlreadyPlaying, defaultSoft, defaultHard);
    }

    // A fresh turn on a one-off schedule (the parent's one-minute test)
    // without touching the configured defaults, so the next ordinary reset
    // or a restore of the previous turn is unaffected.
    public void ResetWithLimits(double now, bool alreadyPlaying, bool? robloxAlreadyPlaying,
        double soft, double hard)
    {
        Elapsed = 0;
        SetSchedule(soft, hard);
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
            if (breakStart.HasValue && Elapsed > 0 && Event == "") Event = "Session resumed";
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

// "Start with Windows" is the per-user Run value. It defaults on only for a
// genuinely new install (no parent PIN and no settings yet, and no Run
// value already there): an existing install that turned it off has a PIN
// and settings, so its choice is never overridden on upgrade.
internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RobloxTimerMvp";

    public static string Command() { return "\"" + Application.ExecutablePath + "\""; }

    public static bool IsEnabled()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && String.Equals(key.GetValue(ValueName) as string,
                Command(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasValue()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            return key != null && key.GetValue(ValueName) != null;
    }

    public static void Set(bool enabled)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enabled) key.SetValue(ValueName, Command());
            else key.DeleteValue(ValueName, false);
        }
    }

    public static bool ShouldEnableByDefault(bool pinExisted, bool settingsExisted, bool runValueExists)
    {
        return !pinExisted && !settingsExisted && !runValueExists;
    }
}

// The status at a glance: one short line for the tray tooltip (NotifyIcon
// text is limited to 63 characters) and a fuller line for the parent panel,
// built from the same parts. Null parts are simply left out.
internal sealed class TimerStatus
{
    public bool Disabled;
    public string DisabledText;
    public bool TestMode;
    public bool SessionEnabled;
    public bool Waiting;
    public bool Cutoff;
    public bool SessionPaused;
    public int? SessionRemainingSeconds;
    public int? BufferRemainingSeconds;
    public int? DailyRemainingSeconds;
    // One panel line for each bonus language with a limit, such as "Hebrew 24:10 left".
    public List<string> LanguageLines = new List<string>();
    public string BedtimeText;      // tray form, e.g. "Bedtime 22:00" or "Bedtime now"
    public string BedtimePanelText; // panel form, e.g. "Bedtime starts 22:00"

    public string TrayText()
    {
        var parts = Parts(false);
        string text = AppInfo.Name + (TestMode ? " · test" : "");
        if (parts.Count > 0) text += " · " + String.Join(" · ", parts.ToArray());
        if (text.Length <= 63) return text;
        // Drop the app name before dropping any of the status itself.
        text = String.Join(" · ", parts.ToArray());
        if (text.Length <= 63) return text;
        return text.Substring(0, 62) + "…";
    }

    // The panel's Today section shows one status line per limit.
    public string PanelLines()
    {
        var parts = Parts(true);
        return parts.Count == 0 ? "No limits are on." : String.Join("\n", parts.ToArray());
    }

    public string PanelText()
    {
        var parts = Parts(true);
        return parts.Count == 0 ? "No limits are on." : String.Join(" · ", parts.ToArray());
    }

    private List<string> Parts(bool panel)
    {
        var parts = new List<string>();
        if (Disabled)
        {
            parts.Add(panel && !String.IsNullOrEmpty(DisabledText) ? DisabledText : "Disabled");
            return parts;
        }
        if (SessionEnabled)
        {
            if (Cutoff) parts.Add(panel ? "Time’s up — waiting for a parent or a wake and unlock" : "Time’s up");
            else if (Waiting) parts.Add("Waiting for the next turn");
            else if (BufferRemainingSeconds.HasValue)
                parts.Add("Buffer " + Duration(BufferRemainingSeconds.Value, panel) + " left");
            else if (SessionRemainingSeconds.HasValue)
                parts.Add("Session " + Duration(SessionRemainingSeconds.Value, panel) + " left"
                    + (panel && SessionPaused ? " (paused)" : ""));
        }
        if (DailyRemainingSeconds.HasValue)
            parts.Add(DailyRemainingSeconds.Value <= 0 ? "Today’s daily limit used up"
                : "Today " + Duration(DailyRemainingSeconds.Value, panel) + " left");
        if (panel) parts.AddRange(LanguageLines);
        string bedtime = panel ? BedtimePanelText : BedtimeText;
        if (!String.IsNullOrEmpty(bedtime)) parts.Add(bedtime);
        return parts;
    }

    // Tray durations are rounded up to whole minutes ("42m", "1h05m") so the
    // tooltip changes at most once a minute; the panel shows the clock.
    internal static string Duration(int seconds, bool panel)
    {
        seconds = Math.Max(0, seconds);
        if (panel)
            return seconds >= 3600
                ? String.Format("{0}:{1:00}:{2:00}", seconds / 3600, seconds / 60 % 60, seconds % 60)
                : String.Format("{0:00}:{1:00}", seconds / 60, seconds % 60);
        if (seconds < 60) return seconds + "s";
        int minutes = (seconds + 59) / 60;
        return minutes >= 60
            ? String.Format("{0}h{1:00}m", minutes / 60, minutes % 60)
            : minutes + "m";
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
    private readonly HashSet<string> loggedLimitBuffers = new HashSet<string>();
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
    // The bonus-language video being charged: its language, and how the log names it.
    private string bonusLanguage = "", bonusPlayback = "";
    // The bonus language in Chrome whose own time ran out, so it is counted as
    // premium ("" when none), and the ones the child has been told about.
    private string usedUpLanguage = "";
    private readonly HashSet<string> toldUsedUp = new HashSet<string>();
    private LanguageMessage usedUpNote;
    private double usedUpNoteUntil;
    private bool usedUpNoteAlone;
    private readonly string freeLanguagesPath;
    private FreeLanguages freeLanguages;
    private readonly LanguageTime languageTime;
    private double limitHintUntil;
    // True while the parent control panel is open: the PIN is asked once,
    // when the panel opens, and not again until it is closed.
    private bool adminSession;
    private Form controlPanel;
    private Form logViewer;
    private Action refreshLogViewer;
    private bool loggedBuffer;
    // Sleep, lock and disabling the timer end the logged sessions. Whatever is
    // still playing afterwards is logged again, so the Sessions view shows it
    // resuming. The short wait lets a lock that Windows reports only after
    // waking arrive first.
    private const double RelogDelaySeconds = 5;
    private bool relogActivity, windowsSuspended;
    private double relogAfter;
    private Label panelStatus, panelLimitsStatus, panelFreeStatus, panelFamilyStatus, panelHealth;
    private Label panelUpdateStatus;
    private readonly string updateStatusPath;
    private Button panelDisable, panelRemaining, panelNewTurn, panelEndTurn, panelFamilyRemaining, panelFamilyQuick;
    private ListBox panelSections;
    private PanelRowButton[] panelCategoryRows;
    private string[] panelSummaries = new string[PanelSectionNames.Length];
    // The alerts window, open to anyone from the tray, and its one button.
    private Form alertsWindow;
    private Button alertsHide;
    private Button panelTest;
    // The parent's one-minute test: the turn it replaced, kept so it can be
    // restored exactly afterwards. Null while no test is running. While a
    // test runs, the saved session state on disk is this snapshot, so even
    // killing the timer mid-test restores the previous turn, not the test.
    private SessionState testSnapshot;
    private double testStartedAt;
    private bool lastActivityWasChrome;
    private bool screenLocked;
    // A parent stopped this device from another family device: sleep even
    // though no tracked activity is running, and say so on the overlay.
    private bool remoteStop;
    internal const double BreakSeconds = TimerRules.BreakSeconds;
    internal const double InterruptionKeepSeconds = TimerRules.InterruptionKeepSeconds;
    // Set on the first tick after waking when a turn was playing as the PC
    // went to sleep for at least InterruptionKeepSeconds.
    private bool longInterruption;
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
        updateStatusPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "update-status.txt");
        familyPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "family-network.settings");
        bedtimePath = settingsFolder == null ? null : Path.Combine(settingsFolder, "bedtime.settings");
        bedtime = BedtimeSchedule.Load(bedtimePath);
        bedtimeGrace = new BedtimeGrace(settingsFolder == null ? null : Path.Combine(settingsFolder, "bedtime-grace.settings"), bedtime.BufferMinutes);
        dailyLimitPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "daily-limit.settings");
        freeLanguagesPath = settingsFolder == null ? null : Path.Combine(settingsFolder, "free-languages.settings");
        freeLanguages = FreeLanguages.Load(freeLanguagesPath);
        languageTime = new LanguageTime(settingsFolder == null ? null : Path.Combine(settingsFolder, "language-time.settings"));
        dailyLimit = DailyLimitSettings.Load(dailyLimitPath);
        dailyUsage = new DailyUsage(settingsFolder == null ? null : Path.Combine(settingsFolder, "daily-usage.settings"),
            dailyLimit.BufferMinutes, dailyLimit.Enabled);
        tamperWatch = settingsFolder == null ? null : new TamperWatch(
            Path.Combine(settingsFolder, "tamper-baseline.settings"),
            new[] { "parent PIN file", "timer limits", "bedtime schedule", "daily limit",
                "tracking disable setting", "family network settings", "automatic updates setting", "bonus languages setting",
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
        overlay.PanelRequested += OpenControlPanel;
        overlay.Moved += delegate(OverlayCorner corner) {
            preferences.Corner = corner;
            preferences.Save();
            if (preferences.Sounds != AlertSounds.Off && preferences.MoveSound) sounds.Click();
            if (preview) Log("Overlay moved to " + corner);
        };
        defaults = TimerDefaults.Load(defaultsPath);
        session = replay ? new SessionTimer(3, 5, 12, 36, true)
                         : new SessionTimer(30, BreakSeconds, defaults.StartingMinutes * 60, defaults.SleepAfterMinutes * 60);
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
        tray.Text = AppInfo.Name;
        tray.ContextMenuStrip = menu;
        tray.MouseUp += delegate(object sender, MouseEventArgs click) {
            if (click.Button == MouseButtons.Left) ShowTrayMenu();
        };
        menu.ShowCheckMargin = true;
        var hideOverlay = new ToolStripMenuItem(HideOverlayText, null, delegate { HideOverlayForFiveMinutes(); });
        var showOverlay = new ToolStripMenuItem(ShowOverlayText, null, delegate { ShowOverlayNow(); });
        // Sounds, speech and the countdown change no limit, so their window
        // needs no PIN and has no padlock.
        var alertsItem = new ToolStripMenuItem(AlertsWindowName.Replace("&", "&&") + "…", null,
            delegate { OpenAlertsWindow(); });
        var disabledStatus = new ToolStripMenuItem { Enabled = false };
        var controlPanelItem = new ToolStripMenuItem("Parent control panel…", null,
            delegate { OpenControlPanel(); });
        controlPanelItem.Image = parentLockIcon;
        controlPanelItem.AccessibleDescription = "Parent PIN required";
        menu.Opening += delegate {
            bool disabled = trackingDisable.IsDisabled(DateTime.UtcNow);
            bool overlayActive = OverlayActive();
            hideOverlay.Enabled = overlayActive;
            showOverlay.Enabled = overlayActive && visibility.Hidden(clock.Elapsed.TotalSeconds);
            disabledStatus.Visible = disabled;
            if (disabled) disabledStatus.Text = trackingDisable.Description();
        };
        menu.Items.Add(disabledStatus);
        menu.Items.Add(hideOverlay);
        menu.Items.Add(showOverlay);
        menu.Items.Add(alertsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(controlPanelItem);
        if (familyPath != null)
        {
            try { StartFamily(FamilyLink.Load(familyPath)); }
            catch (Exception error) { Log("Family network settings unavailable: " + error.Message); }
        }
        windowsEvents = new WindowsSessionEvents(
            delegate {
                if (!windowsSuspended) Log("Windows going to sleep");
                windowsSuspended = relogActivity = true;
            },
            delegate {
                resumedSinceLastTick = true;
                windowsSuspended = false;
                relogAfter = clock.Elapsed.TotalSeconds + RelogDelaySeconds;
                sessionCutoff.Resume(clock.Elapsed.TotalSeconds);
            },
            delegate { Log("Windows shutting down"); },
            delegate(bool locked) {
                if (locked != screenLocked)
                {
                    Log(locked ? "Windows locked" : "Windows unlocked");
                    relogActivity = true;
                }
                screenLocked = locked;
                if (locked) overlay.Hide();
                else sessionCutoff.Unlock(clock.Elapsed.TotalSeconds);
            }, Log);
        tray.Visible = true;
        UpdateStatus();
        polling.Tick += delegate { GuardedTick(); };
        polling.Start();
        Log("Timer started (version " + typeof(TimerApp).Assembly.GetName().Version + ")" + (preview ? " in preview mode" : ""));
        foreach (string problem in SettingsProblems.Drain()) Log("Settings problem: " + problem);
    }

    // One parent control panel behind one PIN prompt. While it is open,
    // Authorize() succeeds without asking again; closing it ends the session.
    // The panel is a list of sections on the left with one section page at a
    // time on the right (a left-aligned TabControl would draw its tab text
    // sideways). The arrow keys move through the list, and Ctrl+Tab or
    // Ctrl+Shift+Tab switches section from anywhere in the panel.
    internal static readonly string[] PanelSectionNames = {
        "Today", "Limits", "Family", "This device"
    };

    private sealed class ControlPanelForm : Form
    {
        public Action<bool> StepSection;

        // Ctrl+Tab reaches ProcessCmdKey before the form's own Tab
        // navigation, which would otherwise just move between buttons.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData & Keys.KeyCode) == Keys.Tab && (keyData & Keys.Control) != 0 && StepSection != null)
            {
                StepSection((keyData & Keys.Shift) != 0);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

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
        var form = new ControlPanelForm {
            Text = "Parent control panel",
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            TopMost = true, MaximizeBox = false, MinimizeBox = false, Font = font,
            BackColor = SystemColors.Window
        };
        controlPanel = form;
        // Size from the text itself, so a larger system font or display
        // scaling widens the panel instead of clipping labels.
        int width = 382;
        foreach (string text in new[] { "Stop one-minute test (restore previous turn)…",
                "Set time or stop another device…" })
            width = Math.Max(width, TextRenderer.MeasureText(text, font).Width + 40);
        // The list is wide enough for the longest usual summary, so the
        // values under each name can be read instead of ending in "…".
        int listWidth = 210;
        using (var bold = new Font(font, FontStyle.Bold))
            foreach (string name in PanelSectionNames)
                listWidth = Math.Max(listWidth, TextRenderer.MeasureText(name, bold).Width + 70);
        using (var small = new Font(font.FontFamily, font.Size - 1.5f))
            foreach (string text in new[] { LimitsSummaryText(true, 120, 10, false, false),
                    DeviceSummaryText(0) })
                listWidth = Math.Max(listWidth, TextRenderer.MeasureText(text, small).Width + 70);
        var sections = new ListBox {
            Width = listWidth, IntegralHeight = false, TabIndex = 0,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Math.Max(52, font.Height * 2 + 18),
            BackColor = SystemColors.Window,
            AccessibleName = "Parent control panel sections",
            AccessibleDescription = "Choose a section with the arrow keys. Control Tab switches section from anywhere."
        };
        panelSections = sections;
        // A new panel has new rows, so every summary must be filled in again.
        panelSummaries = new string[PanelSectionNames.Length];
        // Categories, not buttons: an icon in a tinted tile, the section
        // name, and its live one-line summary underneath.
        sections.DrawItem += delegate(object sender, DrawItemEventArgs item) {
            if (item.Index < 0) return;
            bool selected = (item.State & DrawItemState.Selected) != 0;
            Color background = selected ? SystemColors.Highlight : SystemColors.Window;
            Color ink = selected ? SystemColors.HighlightText : SystemColors.WindowText;
            Color muted = selected ? SystemColors.HighlightText : SystemColors.GrayText;
            using (var brush = new SolidBrush(background)) item.Graphics.FillRectangle(brush, item.Bounds);
            var tile = new Rectangle(item.Bounds.X + 10, item.Bounds.Y + (item.Bounds.Height - 36) / 2, 36, 36);
            if (!SystemInformation.HighContrast)
                using (var path = RoundedRectangle(tile, 10))
                using (var brush = new SolidBrush(selected ? Color.FromArgb(38, 255, 255, 255)
                        : Color.FromArgb(221, 239, 235)))
                    item.Graphics.FillPath(brush, path);
            DrawPanelGlyph(item.Graphics, item.Index,
                new Rectangle(tile.X + 7, tile.Y + 7, 22, 22),
                selected || SystemInformation.HighContrast ? ink : PanelAccent);
            int textLeft = tile.Right + 10;
            var nameBounds = new Rectangle(textLeft, item.Bounds.Y + 7,
                item.Bounds.Right - textLeft - 6, item.Font.Height + 2);
            using (var bold = new Font(item.Font, FontStyle.Bold))
                TextRenderer.DrawText(item.Graphics, PanelSectionNames[item.Index], bold, nameBounds, ink,
                    TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            string summary = panelSummaries[item.Index];
            if (!String.IsNullOrEmpty(summary))
                using (var small = new Font(item.Font.FontFamily, item.Font.Size - 1.5f))
                    TextRenderer.DrawText(item.Graphics, summary, small,
                        new Rectangle(textLeft, nameBounds.Bottom, nameBounds.Width, small.Height + 2), muted,
                        TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            item.DrawFocusRectangle();
        };
        var host = new Panel { TabIndex = 1, BackColor = SystemColors.Window };
        // Parent the list and host first, so section pages inherit the form
        // font while they are built and measured.
        form.Controls.Add(sections);
        form.Controls.Add(host);
        var pages = new List<FlowLayoutPanel>();
        Action<FlowLayoutPanel, int>[] builders = {
            BuildTodaySection, BuildLimitsSection, BuildFamilySection, BuildDeviceSection
        };
        for (int index = 0; index < PanelSectionNames.Length; index++)
        {
            var page = new FlowLayoutPanel {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, Padding = new Padding(16, 10, 16, 0), Visible = false,
                BackColor = SystemColors.Window,
                AccessibleName = PanelSectionNames[index], AccessibleRole = AccessibleRole.Grouping
            };
            host.Controls.Add(page);
            sections.Items.Add(PanelSectionNames[index]);
            pages.Add(page);
            PanelTitle(page, PanelSectionNames[index], width);
            builders[index](page, width);
        }
        var close = new Button {
            Text = "Close control panel", AccessibleName = "Close control panel", TabIndex = 2,
            Width = TextRenderer.MeasureText("Close control panel", font).Width + 40, Height = 36
        };
        close.Click += delegate { form.Close(); };
        form.Controls.Add(close);
        // No AcceptButton: Enter in the section list must not close the
        // panel. Enter still presses a focused button, and Esc closes.
        form.CancelButton = close;
        sections.SelectedIndexChanged += delegate {
            for (int index = 0; index < pages.Count; index++)
                pages[index].Visible = index == sections.SelectedIndex;
        };
        sections.SelectedIndex = 0;
        form.StepSection = delegate(bool back) {
            sections.SelectedIndex = (sections.SelectedIndex + (back ? pages.Count - 1 : 1)) % pages.Count;
            sections.Focus();
        };
        // Which buttons apply changes with time (a disable running out, the next
        // turn starting), so the panel checks every second while it is open.
        var refresh = new Timer { Interval = 1000 };
        refresh.Tick += delegate { UpdateControlPanel(); };
        form.FormClosed += delegate { refresh.Dispose(); };
        form.FormClosed += ControlPanelClosed;
        UpdateControlPanel();
        FitControlPanel(form, sections, host, pages, close, Screen.FromPoint(Control.MousePosition).WorkingArea.Size);
        refresh.Start();
        form.Show();
        form.Activate();
        sections.Focus();
    }

    private void BuildTodaySection(FlowLayoutPanel page, int width)
    {
        panelStatus = PanelStatusLabel(page, width, "Status", 3);
        panelStatus.Font = new Font(page.Font.FontFamily, 13, FontStyle.Bold);
        if (!SystemInformation.HighContrast) panelStatus.ForeColor = PanelAccent;
        PanelHeading(page, "Quick actions", width);
        var chips = new FlowLayoutPanel {
            Width = width, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
            Margin = new Padding(0, 2, 0, 2), AccessibleName = "Quick actions",
            AccessibleRole = AccessibleRole.Grouping
        };
        page.Controls.Add(chips);
        panelRemaining = PanelChip(chips, "Set time remaining…", delegate { EditRemaining(); UpdateControlPanel(); }, false);
        panelNewTurn = PanelChip(chips, "Start new turn…", delegate { StartNewTurn(); UpdateControlPanel(); }, false);
        panelEndTurn = PanelChip(chips, "End turn…", delegate { EndTurn(); UpdateControlPanel(); }, false);
        panelDisable = PanelChip(chips, "Disable timer…", delegate { ChangeTrackingDisable(); UpdateControlPanel(); }, false);
        // The same action as in Family, kept here because it is an everyday one.
        panelFamilyQuick = familyPath == null ? null
            : PanelChip(chips, "Set time or stop another device…", delegate { SetFamilyRemote(); }, true);
        PanelChip(chips, "View usage log…", delegate { ShowLogs(); }, false);
        PanelHeading(page, "Settings", width);
        panelCategoryRows = new PanelRowButton[PanelSectionNames.Length - 1];
        for (int index = 1; index < PanelSectionNames.Length; index++)
        {
            int section = index;
            var row = PanelButton(page, PanelSectionNames[index], delegate {
                if (panelSections != null) { panelSections.SelectedIndex = section; panelSections.Focus(); }
            }, width) as PanelRowButton;
            row.Glyph = index;
            row.AccessibleName = PanelSectionNames[index];
            panelCategoryRows[index - 1] = row;
        }
    }

    private void BuildLimitsSection(FlowLayoutPanel page, int width)
    {
        panelLimitsStatus = PanelStatusLabel(page, width, "Current limits", 3);
        PanelButton(page, "Session limit…", delegate { EditDefaults(); UpdateControlPanel(); }, width);
        PanelButton(page, "Daily limit…", delegate { EditDailyLimit(); UpdateControlPanel(); }, width);
        PanelButton(page, "Bedtime schedule…", delegate { EditBedtime(); UpdateControlPanel(); }, width);
        PanelLabel(page, BreakNote(), width);
        PanelHeading(page, "What counts", width);
        PanelLabel(page, "Roblox experiences, and videos in Chrome on YouTube, YouTube Kids, Netflix, "
            + "Disney+, Prime Video and Twitch.", width);
        panelFreeStatus = PanelStatusLabel(page, width, "Bonus languages", 1);
        PanelButton(page, "Bonus languages…", delegate { EditFreeLanguages(); UpdateControlPanel(); }, width);
    }

    internal const string AlertsWindowName = "Alerts & countdown";
    internal const string HideOverlayText = "Hide overlay for 5 minutes", ShowOverlayText = "Show overlay now";

    // True while there is a countdown that could be hidden or shown.
    private bool OverlayActive()
    {
        return preferences.ShowCountdown && !trackingDisable.IsDisabled(DateTime.UtcNow)
            && ((defaults.Enabled && !nextTurn.Waiting) || bedtime.Enabled || dailyLimit.Enabled);
    }

    private void HideOverlayForFiveMinutes()
    {
        visibility.HideForFiveMinutes(clock.Elapsed.TotalSeconds);
        if (String.IsNullOrEmpty(session.Message) && !sessionCutoff.Pending) overlay.Hide();
        if (preferences.Sounds != AlertSounds.Off) sounds.Click();
        if (preview) Log("Overlay hidden for 5 minutes");
    }

    private void ShowOverlayNow()
    {
        visibility.ShowNow();
        if (preview) Log("Overlay shown early");
    }

    // How the timer sounds and looks, in a small window of its own that
    // anyone can open. It never asks for the PIN and never starts a parent
    // session, so nothing that changes time or limits belongs here.
    private void OpenAlertsWindow()
    {
        if (alertsWindow != null && !alertsWindow.IsDisposed)
        {
            alertsWindow.Activate();
            return;
        }
        var font = new Font("Segoe UI", 10);
        var form = new Form {
            Text = AlertsWindowName,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            TopMost = true, MaximizeBox = false, MinimizeBox = false, Font = font,
            BackColor = SystemColors.Window
        };
        int width = Math.Max(382, TextRenderer.MeasureText("Show countdown over tracked apps", font).Width + 40);
        var page = new FlowLayoutPanel {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
            Padding = new Padding(16, 10, 16, 0), BackColor = SystemColors.Window, TabIndex = 0,
            AccessibleName = AlertsWindowName, AccessibleRole = AccessibleRole.Grouping
        };
        form.Controls.Add(page);
        BuildAlerts(page, width);
        var close = new Button {
            Text = "Close", AccessibleName = "Close", TabIndex = 1,
            Width = TextRenderer.MeasureText("Close", font).Width + 60, Height = 36
        };
        close.Click += delegate { form.Close(); };
        form.Controls.Add(close);
        form.CancelButton = close;
        FitPages(form, 0, page, new[] { page }, close, Screen.FromPoint(Control.MousePosition).WorkingArea.Size);
        // Hiding ends after five minutes or from the tray, so the button follows.
        var refresh = new Timer { Interval = 1000 };
        refresh.Tick += delegate { UpdateAlertsWindow(); };
        form.FormClosed += delegate {
            refresh.Dispose();
            if (alertsWindow == form) { alertsWindow = null; alertsHide = null; }
            form.Dispose();
        };
        alertsWindow = form;
        UpdateAlertsWindow();
        refresh.Start();
        form.Show();
        form.Activate();
    }

    private void UpdateAlertsWindow()
    {
        SetPanelButton(alertsHide, visibility.Hidden(clock.Elapsed.TotalSeconds) ? ShowOverlayText : HideOverlayText,
            OverlayActive());
    }

    private void BuildAlerts(FlowLayoutPanel page, int width)
    {
        int row = Math.Max(26, page.Font.Height + 8);
        var sounds = new GroupBox {
            Text = "Alert sounds", AccessibleName = "Alert sounds",
            Width = width, Height = page.Font.Height + 14 + row * 3, Margin = new Padding(0, 3, 0, 3)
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
                Left = 12, Top = page.Font.Height + 8 + index * row, Width = width - 24, Height = row,
                Checked = preferences.Sounds == mode
            };
            choice.CheckedChanged += delegate {
                if (!choice.Checked || preferences.Sounds == mode) return;
                preferences.Sounds = mode;
                preferences.Save();
                Log("Alert sounds set to " + choice.Text);
                if (moveSound != null) moveSound.Enabled = mode != AlertSounds.Off;
            };
            sounds.Controls.Add(choice);
        }
        moveSound = PanelCheckBox(page, "Play a click on move", width, preferences.MoveSound, delegate(bool on) {
            preferences.MoveSound = on;
            preferences.Save();
        });
        moveSound.Enabled = preferences.Sounds != AlertSounds.Off;
        PanelCheckBox(page, "Speak reminders", width, preferences.SpeakReminders, delegate(bool on) {
            preferences.SpeakReminders = on;
            if (!on && speech != null) speech.SpeakAsyncCancelAll();
            preferences.Save();
        });
        PanelCheckBox(page, "Show countdown over tracked apps", width, preferences.ShowCountdown, delegate(bool on) {
            SetCountdownShown(on);
            UpdateAlertsWindow();
        });
        alertsHide = PanelChip(page, HideOverlayText, delegate {
            if (visibility.Hidden(clock.Elapsed.TotalSeconds)) ShowOverlayNow();
            else HideOverlayForFiveMinutes();
            UpdateAlertsWindow();
        }, false);
        PanelLabel(page, "Time limits still apply, whatever you choose here.", width);
    }

    private void BuildFamilySection(FlowLayoutPanel page, int width)
    {
        panelFamilyStatus = PanelStatusLabel(page, width, "Family network status", 2);
        panelFamilyRemaining = null;
        if (familyPath == null) return;
        panelFamilyRemaining = PanelButton(page, "Set time or stop another device…", delegate { SetFamilyRemote(); }, width);
        PanelButton(page, "Family network…", delegate { ConfigureFamily(); UpdateControlPanel(); }, width);
    }

    private void BuildDeviceSection(FlowLayoutPanel page, int width)
    {
        panelHealth = PanelStatusLabel(page, width, "Timer health", 3);
        panelTest = PanelButton(page, "Run one-minute test…", delegate { ToggleOneMinuteTest(); UpdateControlPanel(); }, width);
        if (!preview)
        {
            Button startup = null;
            startup = PanelButton(page, StartupLabel(), delegate { ToggleStartup(); startup.Text = StartupLabel(); }, width);
            Button automatic = null;
            automatic = PanelButton(page, AutomaticLabel(), delegate {
                ToggleAutomaticUpdates();
                automatic.Text = AutomaticLabel();
            }, width);
            PanelButton(page, "Check for updates now…", delegate { LaunchUpdater(); }, width);
            panelUpdateStatus = PanelStatusLabel(page, width, "Installed version and last update check", 2);
            PanelButton(page, "Change parent PIN…", delegate { ChangePin(); }, width);
        }
        PanelButton(page, "Exit timer…", delegate {
            if (MessageBox.Show(controlPanel, "Exit the timer? Time will not be tracked until it starts again.", AppInfo.Name,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                { Log("Parent exited the timer"); ExitThread(); }
        }, width);
    }

    private void SetFamilyRemote()
    {
        if (familyLink != null) FamilyControls.SetRemote(familyLink);
    }

    internal static string BreakNote()
    {
        int minutes = (int)Math.Round(BreakSeconds / 60);
        return "A break of " + PanelMinutes(minutes) + " away from tracked apps starts a fresh turn.";
    }

    // Size the panel to show the tallest section without scrolling. Only a
    // screen too short for it scrolls, per section, and the window then
    // widens so the scroll bar does not take space from the controls.
    private static void FitControlPanel(Form form, ListBox sections, Panel host,
        List<FlowLayoutPanel> pages, Button close, Size workingArea)
    {
        FitPages(form, sections.Width, host, pages, close, workingArea);
        sections.Bounds = new Rectangle(0, 0, sections.Width, form.ClientSize.Height);
    }

    // The same sizing for a window with or without a list on the left.
    private static void FitPages(Form form, int left, Control host,
        IEnumerable<FlowLayoutPanel> pages, Button close, Size workingArea)
    {
        int closeBar = close.Height + 20;
        int pageWidth = 0, content = 0;
        foreach (var page in pages)
        {
            // The bottom spacing is on the last control because the page's
            // own padding is left out of the scroll range.
            var last = page.Controls[page.Controls.Count - 1];
            last.Margin = new Padding(last.Margin.Left, last.Margin.Top, last.Margin.Right, 16);
            int height = page.Padding.Vertical;
            foreach (Control control in page.Controls)
            {
                pageWidth = Math.Max(pageWidth, page.Padding.Horizontal + control.Width);
                height += PanelControlHeight(control) + control.Margin.Vertical;
            }
            content = Math.Max(content, height);
        }
        int borderWidth = form.Width - form.ClientSize.Width;
        int borderHeight = form.Height - form.ClientSize.Height;
        int pageHeight = Math.Min(content, Math.Max(200, workingArea.Height - borderHeight - closeBar));
        bool scrolls = content > pageHeight;
        int clientWidth = left + pageWidth + (scrolls ? SystemInformation.VerticalScrollBarWidth : 0);
        clientWidth = Math.Min(clientWidth, Math.Max(left + 240, workingArea.Width - borderWidth));
        form.ClientSize = new Size(clientWidth, pageHeight + closeBar);
        host.Bounds = new Rectangle(left, 0, clientWidth - left, pageHeight);
        close.Bounds = new Rectangle(clientWidth - close.Width - 16, pageHeight + 10, close.Width, close.Height);
    }

    private static int PanelControlHeight(Control control)
    {
        var label = control as Label;
        if (label != null)
            return Math.Max(control.Height, label.GetPreferredSize(new Size(control.Width, 0)).Height);
        var flow = control as FlowLayoutPanel;
        return flow == null ? control.Height
            : Math.Max(control.Height, flow.GetPreferredSize(new Size(control.Width, 0)).Height);
    }

    // The usage log viewer, inside the PIN-protected control panel. Two
    // views of the same log: Sessions (what was used, from when to when,
    // most recent first, grouped by day) and the Raw log (every event,
    // newest first, under date headings). The viewer refreshes itself
    // while open and whenever it is brought back to the front, so it can
    // never sit showing a stale snapshot.
    private void ShowLogs()
    {
        if (!Authorize("Enter the parent PIN to view the usage log.")) return;
        if (logViewer != null && !logViewer.IsDisposed)
        {
            if (refreshLogViewer != null) refreshLogViewer();
            logViewer.Activate();
            return;
        }
        var form = new Form {
            Text = "Usage log",
            FormBorderStyle = FormBorderStyle.Sizable, StartPosition = FormStartPosition.CenterScreen,
            TopMost = true, MinimizeBox = false, Font = new Font("Segoe UI", 10),
            ClientSize = new Size(760, 520), MinimumSize = new Size(420, 300)
        };
        var tabs = new TabControl { Dock = DockStyle.Fill, AccessibleName = "Usage log views" };
        Func<string, string, TextBox> page = delegate(string title, string accessible)
        {
            var text = new TextBox {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true,
                ScrollBars = ScrollBars.Vertical, Font = new Font("Segoe UI", 10),
                AccessibleName = accessible
            };
            var tab = new TabPage(title) { AccessibleName = title };
            tab.Controls.Add(text);
            tabs.TabPages.Add(tab);
            return text;
        };
        TextBox sessions = page("Sessions", "Sessions, most recent first, grouped by day");
        TextBox raw = page("Raw log", "Raw log entries, newest first, grouped by day");
        raw.Font = new Font("Consolas", 9);
        raw.WordWrap = false;
        raw.ScrollBars = ScrollBars.Both;
        // The log can reach 2 MB, so read and lay it out again only when it
        // changed, or once a minute for the time so far of a running session.
        string log = "", stamp = null;
        long minute = -1;
        Action refresh = delegate
        {
            string currentStamp = UsageLog.Stamp(logPath);
            DateTime now = DateTime.Now;
            long currentMinute = now.Ticks / TimeSpan.TicksPerMinute;
            if (currentStamp == stamp && currentMinute == minute) return;
            minute = currentMinute;
            if (currentStamp != stamp)
            {
                stamp = currentStamp;
                log = UsageLog.ReadAll(logPath);
                SetLogText(raw, SessionLog.RenderRaw(log));
            }
            SetLogText(sessions, SessionLog.RenderSessions(log, now));
        };
        refresh();
        var timer = new Timer { Interval = 2000 };
        timer.Tick += delegate { refresh(); };
        timer.Start();
        form.Activated += delegate { refresh(); };
        var buttons = new FlowLayoutPanel {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Height = 48, Padding = new Padding(8)
        };
        var close = new Button { Text = "Close", Width = 100, Height = 32, AccessibleName = "Close usage log" };
        close.Click += delegate { form.Close(); };
        var copy = new Button { Text = "Copy", Width = 100, Height = 32, AccessibleName = "Copy the view shown" };
        copy.Click += delegate {
            Clipboard.SetText(tabs.SelectedIndex == 0 ? sessions.Text : raw.Text);
        };
        var clear = new Button { Text = "Clear log…", Width = 100, Height = 32, AccessibleName = "Clear usage log" };
        clear.Click += delegate {
            if (MessageBox.Show(form, "Clear the whole usage log on this device?", AppInfo.Name,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            UsageLog.Clear(logPath);
            Log("Parent cleared the usage log");
            refresh();
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(copy);
        buttons.Controls.Add(clear);
        form.Controls.Add(tabs);
        form.Controls.Add(buttons);
        form.AcceptButton = close;
        form.CancelButton = close;
        form.Shown += delegate { sessions.Focus(); };
        logViewer = form;
        refreshLogViewer = refresh;
        form.FormClosed += delegate {
            timer.Stop(); timer.Dispose();
            if (logViewer == form) { logViewer = null; refreshLogViewer = null; }
        };
        form.Show(controlPanel);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendEditMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    private const int EditLineScroll = 0x00B6, EditLineCount = 0x00BA, EditFirstVisibleLine = 0x00CE;

    internal static int FirstVisibleLine(TextBox text)
    {
        return SendEditMessage(text.Handle, EditFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32();
    }

    // Replace a log view only when it changed. New lines arrive at the top,
    // so a reader who has scrolled down stays on the same lines; scrolling
    // does not move the caret, so the caret can't be used for that.
    internal static void SetLogText(TextBox text, string value)
    {
        if (text.Text == value) return;
        int first = 0, lines = 0;
        if (text.IsHandleCreated)
        {
            first = FirstVisibleLine(text);
            lines = SendEditMessage(text.Handle, EditLineCount, IntPtr.Zero, IntPtr.Zero).ToInt32();
        }
        text.Text = value;
        text.SelectionStart = 0; // Stops the first focus from selecting everything.
        if (first <= 0) return;
        int added = SendEditMessage(text.Handle, EditLineCount, IntPtr.Zero, IntPtr.Zero).ToInt32() - lines;
        ScrollLines(text, Math.Max(0, first + added));
    }

    internal static void ScrollLines(TextBox text, int lines)
    {
        SendEditMessage(text.Handle, EditLineScroll, IntPtr.Zero, new IntPtr(lines));
    }

    private void UpdateControlPanel()
    {
        if (controlPanel == null || controlPanel.IsDisposed) return;
        bool disabled = trackingDisable.IsDisabled(DateTime.UtcNow);
        bool limitActive = !disabled && defaults.Enabled;
        SetPanelLabel(panelStatus, CurrentStatus().PanelLines());
        SetPanelLabel(panelLimitsStatus, LimitsStatusText());
        SetPanelLabel(panelFreeStatus, freeLanguages.Enabled && freeLanguages.Codes.Count > 0
            ? "Bonus languages: " + freeLanguages.Describe() + (defaults.Enabled ? " (a turn)." : " (a day).")
            : "Bonus languages: off.");
        SetPanelLabel(panelFamilyStatus, FamilyStatusText());
        SetPanelLabel(panelHealth, HealthStatusText());
        SetPanelButton(panelDisable, disabled ? "Enable timer now…" : "Disable timer…", true);
        SetPanelButton(panelRemaining, null, limitActive);
        SetPanelButton(panelNewTurn, null, limitActive);
        SetPanelButton(panelEndTurn, null, limitActive && !nextTurn.Waiting);
        SetPanelButton(panelTest, testSnapshot != null
            ? "Stop one-minute test (restore previous turn)…" : "Run one-minute test…",
            testSnapshot != null || limitActive);
        SetPanelButton(panelFamilyRemaining, null, familyLink != null);
        SetPanelButton(panelFamilyQuick, null, familyLink != null);
        SetPanelLabel(panelUpdateStatus, UpdateStatusText());
        string[] summaries = SectionSummaries();
        for (int index = 0; index < summaries.Length; index++)
        {
            if (panelSummaries[index] == summaries[index]) continue;
            panelSummaries[index] = summaries[index];
            if (panelSections != null && !panelSections.IsDisposed && index < panelSections.Items.Count)
            {
                // Changing an item's text removes and reselects it. Today's
                // line counts down every second, so it is only redrawn.
                if (index > 0) panelSections.Items[index] = PanelSectionNames[index] + " \u2014 " + summaries[index];
                panelSections.Invalidate(panelSections.GetItemRectangle(index));
            }
            if (index > 0 && panelCategoryRows != null && panelCategoryRows[index - 1] != null
                    && !panelCategoryRows[index - 1].IsDisposed)
            {
                panelCategoryRows[index - 1].Summary = summaries[index];
                panelCategoryRows[index - 1].AccessibleDescription = summaries[index];
                panelCategoryRows[index - 1].Invalidate();
            }
        }
    }

    // The live one-line summary under each section name, in the list on
    // the left and under the category rows on Today. The wording matches
    // Android's Parent controls summaries.
    private string[] SectionSummaries()
    {
        int healthIssues = (heartbeatWarned ? 1 : 0) + (!preview && !pin.Exists ? 1 : 0);
        return new[] {
            CurrentStatus().PanelLines().Split('\n')[0],
            LimitsSummaryText(defaults.Enabled, defaults.StartingMinutes, defaults.BufferMinutes,
                dailyLimit.Enabled, bedtime.Enabled),
            familyPath == null ? "Not available in preview" : familyLink != null ? "Linked" : "Not linked",
            DeviceSummaryText(healthIssues)
        };
    }

    internal static string LimitsSummaryText(bool sessionOn, int softMinutes, int bufferMinutes,
            bool dailyOn, bool bedtimeOn)
    {
        return (sessionOn ? "Session " + softMinutes + " + " + bufferMinutes + " min" : "Session off")
            + " \u00b7 Daily " + (dailyOn ? "on" : "off")
            + " \u00b7 Bedtime " + (bedtimeOn ? "on" : "off");
    }

    internal static string DeviceSummaryText(int healthIssues)
    {
        return (healthIssues == 0 ? "Timer health OK" : healthIssues + " to check")
            + " \u00b7 Updates \u00b7 One-minute test";
    }

    private string LimitsStatusText()
    {
        return "Session: " + (defaults.Enabled ? PanelMinutes(defaults.StartingMinutes) + " + "
                + PanelBuffer(defaults.BufferMinutes) : "off") + "\n"
            + "Daily: " + (dailyLimit.Enabled ? PanelMinutes(dailyLimit.Minutes) + " a day + "
                + PanelBuffer(dailyLimit.BufferMinutes) : "off") + "\n"
            + "Bedtime: " + (bedtime.Enabled ? ClockTime(bedtime.Start) + " to " + ClockTime(bedtime.End)
                + " + " + PanelBuffer(bedtime.BufferMinutes) : "off");
    }

    private string FamilyStatusText()
    {
        if (familyPath == null) return "The family network is not available in preview.";
        if (familyLink == null) return "Not linked to a family network.";
        return "Linked as " + familyLink.DisplayName + ". "
            + (familyNetwork != null ? "Other family devices can reach this one."
                : "Other family devices cannot reach this one yet; the timer keeps trying.");
    }

    // Read-only: the heartbeat file check is cached so the once-a-second
    // panel refresh does not read the folder every time.
    private string HealthStatusText()
    {
        string pinLine = preview ? "Parent PIN: not asked in preview."
            : pin.Exists ? "Parent PIN: set." : "Parent PIN: not set.";
        return pinLine + "\n" + ExtensionStatusText() + "\n"
            + "Keep Windows date and time set automatically: bedtime and the daily limit follow the clock.";
    }

    private string panelExtensionText;
    private double panelExtensionCheckedAt = -100;

    private string ExtensionStatusText()
    {
        if (preview) return "Chrome extension: not checked in preview.";
        if (heartbeatWarned) return "Chrome extension: not reporting. Videos in Chrome may not be counted.";
        if (chromeSite != "" || bonusLanguage != "") return "Chrome extension: reporting.";
        double now = clock.Elapsed.TotalSeconds;
        if (panelExtensionText != null && now - panelExtensionCheckedAt < 5) return panelExtensionText;
        panelExtensionCheckedAt = now;
        DateTime utcNow = DateTime.UtcNow;
        DateTime? beat = ChromePlayback.LastHeartbeat(chromeDirectory, utcNow);
        panelExtensionText = !beat.HasValue ? "Chrome extension: not seen yet. Open Chrome with the extension on."
            : (utcNow - beat.Value).TotalSeconds <= 90 ? "Chrome extension: reporting."
            : "Chrome extension: last reported " + TimerStatus.Duration((int)(utcNow - beat.Value).TotalSeconds, false)
                + " ago" + (ChromeRunning() ? ", though Chrome is running." : " (Chrome is closed).");
        return panelExtensionText;
    }

    internal static string PanelBuffer(int minutes)
    {
        return minutes <= 0 ? "no buffer" : PanelMinutes(minutes) + " buffer";
    }

    internal static string PanelMinutes(int minutes)
    {
        return minutes >= 60 && minutes % 60 == 0
            ? minutes / 60 + (minutes == 60 ? " hour" : " hours")
            : minutes + (minutes == 1 ? " minute" : " minutes");
    }

    private static void SetPanelLabel(Label label, string text)
    {
        if (label != null && !label.IsDisposed && label.Text != text) label.Text = text;
    }

    // The status at a glance, from the same state the tick enforces. Daily
    // remaining is today's budget minus today's counted use; bedtime is the
    // next start, or that it is bedtime now and when it ends.
    private TimerStatus CurrentStatus()
    {
        var status = new TimerStatus {
            Disabled = trackingDisable.IsDisabled(DateTime.UtcNow),
            TestMode = preview,
            SessionEnabled = defaults.Enabled,
            Waiting = nextTurn.Waiting,
            Cutoff = sessionCutoff.Pending,
            SessionPaused = state != PlayerState.Playing
        };
        if (status.Disabled) status.DisabledText = trackingDisable.Description();
        if (defaults.Enabled && !nextTurn.Waiting && !sessionCutoff.Pending)
        {
            if (session.TimeUp && !session.Finished)
                status.BufferRemainingSeconds = (int)Math.Ceiling(session.SecondsUntilSleep);
            else status.SessionRemainingSeconds = session.SecondsRemaining;
        }
        if (dailyLimit.Enabled)
            status.DailyRemainingSeconds = Math.Max(0,
                (int)Math.Ceiling(dailyLimit.Minutes * 60 - dailyUsage.SecondsUsed));
        if (bedtime.Enabled)
        {
            var now = DateTime.Now;
            if (bedtime.Includes(now))
            {
                status.BedtimeText = "Bedtime now";
                status.BedtimePanelText = "Bedtime now (until " + ClockTime(bedtime.End) + ")";
            }
            else
            {
                var start = bedtime.UpcomingStart(now);
                if (start.HasValue)
                {
                    status.BedtimeText = "Bedtime " + start.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
                    status.BedtimePanelText = "Bedtime starts " + status.BedtimeText.Substring("Bedtime ".Length);
                }
            }
        }
        if (freeLanguages.Enabled)
            foreach (string code in freeLanguages.Codes)
            {
                double? left = languageTime.Remaining(code, freeLanguages);
                if (left.HasValue) status.LanguageLines.Add(FreeLanguages.Name(code) + (left.Value <= 0 ? " time used up"
                    : " " + TimerStatus.Duration((int)Math.Ceiling(left.Value), true) + " left"));
            }
        return status;
    }

    private static string ClockTime(int minutes)
    {
        return String.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes / 60, minutes % 60);
    }

    private bool exited;

    // Refresh the tray tooltip, but only when the text actually changes:
    // durations are minute-granular, so this is not a per-tick update.
    private void UpdateStatus()
    {
        if (exited) return;
        // Runs after every tick (from GuardedTick's finally), so a failure
        // here must not escape the tick's own error handling.
        try
        {
            string text = CurrentStatus().TrayText();
            if (tray.Text != text) tray.Text = text;
            lastStatusError = null;
        }
        catch (Exception error)
        {
            if (error.Message != lastStatusError) Log("Could not update the tray status: " + error.Message);
            lastStatusError = error.Message;
        }
    }

    private string lastStatusError;

    private void SetCountdownShown(bool shown)
    {
        if (preferences.ShowCountdown == shown) return;
        preferences.ShowCountdown = shown;
        preferences.Save();
        if (preferences.ShowCountdown) visibility.ShowNow();
        else overlay.Hide();
        Log("Countdown over tracked apps " + (preferences.ShowCountdown ? "shown" : "hidden permanently"));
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

    private static readonly Color PanelAccent = Color.FromArgb(23, 88, 85);

    // A plain list row with a chevron, not a grey button slab: white
    // space, a hairline underneath and type size do the grouping.
    private Button PanelButton(FlowLayoutPanel page, string text, EventHandler click, int width)
    {
        var button = new PanelRowButton {
            Text = text, Width = width, Height = Math.Max(44, page.Font.Height + 24),
            Margin = new Padding(0, 0, 0, 0), AccessibleName = text.TrimEnd('\u2026')
        };
        if (click != null) button.Click += click;
        page.Controls.Add(button);
        return button;
    }

    // An everyday action as a compact outlined chip.
    private Button PanelChip(FlowLayoutPanel chips, string text, EventHandler click, bool accent)
    {
        var chip = new PanelChipButton {
            Text = text, AutoSize = true, MinimumSize = new Size(0, 36),
            Padding = new Padding(12, 6, 12, 6), Margin = new Padding(0, 0, 8, 8),
            AccessibleName = text.TrimEnd('\u2026'), Accent = accent
        };
        if (click != null) chip.Click += click;
        chips.Controls.Add(chip);
        return chip;
    }

    private sealed class PanelChipButton : Button
    {
        public bool Accent;
        private bool hovering, pressing;

        public PanelChipButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = SystemColors.Window;
            UseVisualStyleBackColor = false;
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; pressing = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressing = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressing = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? SystemColors.Window : Parent.BackColor);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            bool highContrast = SystemInformation.HighContrast;
            Color border = !Enabled ? SystemColors.GrayText
                : Accent && !highContrast ? PanelAccent : SystemColors.ControlDark;
            Color fill = highContrast ? SystemColors.Control
                : pressing ? Color.FromArgb(204, 228, 223)
                : hovering ? Color.FromArgb(230, 242, 240) : SystemColors.Window;
            using (var path = RoundedRectangle(bounds, Height / 2))
            {
                using (var brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                using (var pen = new Pen(border)) e.Graphics.DrawPath(pen, path);
            }
            Color ink = !Enabled ? SystemColors.GrayText
                : Accent && !highContrast ? PanelAccent : SystemColors.WindowText;
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4));
        }
    }

    private sealed class PanelRowButton : Button
    {
        public string Summary;
        public int Glyph = -1;
        private bool hovering, pressing;

        public PanelRowButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = SystemColors.Window;
            UseVisualStyleBackColor = false;
            TextAlign = ContentAlignment.MiddleLeft;
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; pressing = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressing = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressing = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool highContrast = SystemInformation.HighContrast;
            Color fill = highContrast ? SystemColors.Control
                : pressing ? Color.FromArgb(219, 236, 232)
                : hovering ? Color.FromArgb(238, 246, 244) : SystemColors.Window;
            e.Graphics.Clear(fill);
            int textLeft = 2;
            if (Glyph >= 0)
            {
                var tile = new Rectangle(0, (Height - 36) / 2, 36, 36);
                if (!highContrast)
                    using (var path = RoundedRectangle(tile, 10))
                    using (var brush = new SolidBrush(Color.FromArgb(221, 239, 235)))
                        e.Graphics.FillPath(brush, path);
                DrawPanelGlyph(e.Graphics, Glyph, new Rectangle(tile.X + 7, tile.Y + 7, 22, 22),
                    Enabled && !highContrast ? PanelAccent : SystemColors.GrayText);
                textLeft = tile.Right + 12;
            }
            Color ink = Enabled ? SystemColors.WindowText : SystemColors.GrayText;
            int chevronWidth = 18;
            if (String.IsNullOrEmpty(Summary))
            {
                TextRenderer.DrawText(e.Graphics, Text, Font,
                    new Rectangle(textLeft, 0, Width - textLeft - chevronWidth, Height), ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            else
            {
                using (var bold = new Font(Font, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, Text, bold,
                        new Rectangle(textLeft, Height / 2 - Font.Height - 2,
                            Width - textLeft - chevronWidth, Font.Height + 2), ink,
                        TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                using (var small = new Font(Font.FontFamily, Font.Size - 1.5f))
                    TextRenderer.DrawText(e.Graphics, Summary, small,
                        new Rectangle(textLeft, Height / 2 + 1,
                            Width - textLeft - chevronWidth, small.Height + 2),
                        Enabled ? SystemColors.GrayText : SystemColors.GrayText,
                        TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            using (var chevronFont = new Font(Font.FontFamily, Font.Size + 4))
                TextRenderer.DrawText(e.Graphics, "\u203a", chevronFont,
                    new Rectangle(Width - chevronWidth, 0, chevronWidth, Height), SystemColors.GrayText,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            using (var pen = new Pen(highContrast ? SystemColors.ControlDark : Color.FromArgb(206, 220, 217)))
                e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -2, -2));
        }
    }

    private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
    {
        int diameter = Math.Max(2, radius * 2);
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    // Simple line glyphs for the four sections, drawn rather than shipped
    // as assets: list, clock, people, device.
    private static void DrawPanelGlyph(Graphics graphics, int section, Rectangle bounds, Color color)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float x = bounds.X, y = bounds.Y, w = bounds.Width, h = bounds.Height;
        using (var pen = new Pen(color, 1.8f))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            switch (section)
            {
                case 0:
                    for (int line = 0; line < 3; line++)
                    {
                        float lineY = y + h * (0.28f + line * 0.24f);
                        graphics.DrawEllipse(pen, x + w * 0.08f, lineY - 1.5f, 3, 3);
                        graphics.DrawLine(pen, x + w * 0.32f, lineY, x + w * 0.92f, lineY);
                    }
                    break;
                case 1:
                    graphics.DrawEllipse(pen, x + w * 0.08f, y + h * 0.08f, w * 0.84f, h * 0.84f);
                    graphics.DrawLine(pen, x + w / 2, y + h / 2, x + w / 2, y + h * 0.28f);
                    graphics.DrawLine(pen, x + w / 2, y + h / 2, x + w * 0.68f, y + h * 0.62f);
                    break;
                case 2:
                    graphics.DrawEllipse(pen, x + w * 0.16f, y + h * 0.14f, w * 0.3f, h * 0.3f);
                    graphics.DrawArc(pen, x + w * 0.02f, y + h * 0.52f, w * 0.58f, h * 0.44f, 180, 180);
                    graphics.DrawEllipse(pen, x + w * 0.58f, y + h * 0.2f, w * 0.26f, h * 0.26f);
                    graphics.DrawArc(pen, x + w * 0.48f, y + h * 0.56f, w * 0.5f, h * 0.4f, 180, 180);
                    break;
                default:
                    using (var path = RoundedRectangle(new Rectangle(
                            (int)(x + w * 0.28f), (int)(y + h * 0.06f), (int)(w * 0.44f), (int)(h * 0.88f)), 4))
                        graphics.DrawPath(pen, path);
                    graphics.DrawLine(pen, x + w * 0.44f, y + h * 0.84f, x + w * 0.56f, y + h * 0.84f);
                    break;
            }
        }
    }

    private CheckBox PanelCheckBox(FlowLayoutPanel page, string text, int width, bool on, Action<bool> changed)
    {
        var box = new CheckBox {
            Text = text, AccessibleName = text, Width = width, Checked = on,
            Height = Math.Max(30, page.Font.Height + 10), Margin = new Padding(0, 3, 0, 3)
        };
        box.CheckedChanged += delegate { changed(box.Checked); };
        page.Controls.Add(box);
        return box;
    }

    private static Label PanelLabel(FlowLayoutPanel page, string text, int width)
    {
        var label = new Label {
            Text = text, Width = width, Margin = new Padding(0, 3, 0, 3), UseMnemonic = false,
            Height = TextRenderer.MeasureText(text, page.Font, new Size(width, Int32.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 4
        };
        page.Controls.Add(label);
        return label;
    }

    private static void PanelTitle(FlowLayoutPanel page, string text, int width)
    {
        var title = PanelLabel(page, text, width);
        title.Font = new Font(page.Font.FontFamily, 16, FontStyle.Bold);
        title.Height = TextRenderer.MeasureText(text, title.Font, Size.Empty, TextFormatFlags.NoPrefix).Height + 4;
        title.Margin = new Padding(0, 6, 0, 8);
        title.AccessibleRole = AccessibleRole.StaticText;
    }

    // A small-caps section label; white space and type size do the
    // grouping, so categories read as categories, not buttons.
    private static void PanelHeading(FlowLayoutPanel page, string text, int width)
    {
        var heading = PanelLabel(page, text.ToUpperInvariant(), width);
        heading.AccessibleName = text;
        heading.Font = new Font(page.Font.FontFamily, page.Font.Size - 1.5f, FontStyle.Bold);
        if (!SystemInformation.HighContrast) heading.ForeColor = Color.FromArgb(65, 90, 87);
        heading.Height = TextRenderer.MeasureText(heading.Text, heading.Font, Size.Empty, TextFormatFlags.NoPrefix).Height + 4;
        heading.Margin = new Padding(0, 18, 0, 6);
        heading.AccessibleRole = AccessibleRole.StaticText;
    }

    // A status label that wraps and grows with its text, reserving a few
    // lines so the section does not jump as the numbers change.
    private static Label PanelStatusLabel(FlowLayoutPanel page, int width, string name, int lines)
    {
        var label = new Label {
            AccessibleName = name, AutoSize = true, Margin = new Padding(0, 3, 0, 6), UseMnemonic = false,
            MaximumSize = new Size(width, 0), MinimumSize = new Size(width, page.Font.Height * lines + 4)
        };
        page.Controls.Add(label);
        return label;
    }

    private void ControlPanelClosed(object sender, FormClosedEventArgs e)
    {
        adminSession = false;
        if (logViewer != null && !logViewer.IsDisposed) logViewer.Close();
        if (controlPanel == sender) controlPanel = null;
        ((Form)sender).Dispose();
    }

    private void StartNewTurn()
    {
        if (!Authorize()) return;
        nextTurn.StartNow();
        ResetTurn(state == PlayerState.Playing, true);
        Log("Parent started a new turn");
    }

    // Android's one-minute test arms a one-minute session with no buffer and
    // simply replaces whatever turn was running. Here the previous turn is
    // snapshotted first and restored afterwards, so testing the cutoff
    // costs the child nothing: restore happens when the computer wakes and
    // is unlocked after the test cutoff (instead of a new turn), when the
    // parent stops the test from this panel, or after ten minutes if the
    // test never reaches its cutoff because nothing is playing. A parent
    // action that replaces the turn anyway (new turn, end turn, set time
    // remaining, changed limits, disabling the timer) cancels the test and
    // its snapshot. Settings and the daily total are untouched, apart from
    // the test minute itself counting as ordinary use, as on Android.
    private void ToggleOneMinuteTest()
    {
        if (!Authorize("Enter the parent PIN to run the one-minute test.")) return;
        if (testSnapshot != null) { RestoreAfterTest("Parent stopped the one-minute test"); return; }
        if (!defaults.Enabled || trackingDisable.IsDisabled(DateTime.UtcNow)) return;
        string current = nextTurn.Waiting ? "the wait for the next turn"
            : sessionCutoff.Pending ? "the current time’s-up state"
            : "the current turn (" + FormatClock(session.SecondsRemaining) + " left)";
        if (MessageBox.Show(controlPanel,
                "Run a one-minute test?\n\nThis starts a temporary one-minute session with no buffer. "
                + "If a game or video is still playing when it ends, the computer will sleep, "
                + "just like a real cutoff. Afterwards " + current + " is restored exactly as it is now.",
                AppInfo.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        double now = clock.Elapsed.TotalSeconds;
        testSnapshot = new SessionState {
            Elapsed = session.Elapsed, StopAt = session.StopAt, Limit = session.Limit,
            Waiting = nextTurn.Waiting, NeedsHome = nextTurn.NeedsHome,
            Cutoff = sessionCutoff.Pending,
            Playing = state == PlayerState.Playing && !nextTurn.Waiting && !sessionCutoff.Pending,
            RobloxPlaying = robloxState == PlayerState.Playing && !nextTurn.Waiting && !sessionCutoff.Pending
        };
        testSnapshot.Paused = !testSnapshot.Playing && !testSnapshot.Waiting
            && !testSnapshot.Cutoff && session.Elapsed > 0;
        testStartedAt = now;
        if (speech != null) speech.SpeakAsyncCancelAll();
        nextTurn.StartNow();
        sessionCutoff.Clear();
        session.ResetWithLimits(now, state == PlayerState.Playing,
            state == PlayerState.Playing && robloxState == PlayerState.Playing, 60, 60);
        lastActivityWasChrome = state == PlayerState.Playing && chromeSite != "";
        visibility.ShowNow();
        // Persist the snapshot, not the test, so a restart mid-test also
        // restores the previous turn.
        PersistSession(now, true);
        Log("Parent started the one-minute test");
    }

    private void RestoreAfterTest(string reason)
    {
        var snapshot = testSnapshot;
        if (snapshot == null) return;
        testSnapshot = null;
        double now = clock.Elapsed.TotalSeconds;
        if (speech != null) speech.SpeakAsyncCancelAll();
        session.Restore(snapshot, now);
        nextTurn.Restore(snapshot.Waiting, snapshot.NeedsHome);
        sessionCutoff.Clear();
        if (snapshot.Cutoff || session.Finished) sessionCutoff.Start(now);
        visibility.ShowNow();
        PersistSession(now, true);
        Log(reason + ". Previous turn restored: " + FormatClock(session.SecondsRemaining) + " remaining.");
    }

    // A parent action that replaces the turn anyway supersedes the test;
    // restoring the snapshot afterwards would undo that action.
    private void CancelTest(string reason)
    {
        if (testSnapshot == null) return;
        testSnapshot = null;
        Log("One-minute test cancelled (" + reason + "); the previous turn will not be restored.");
    }

    private void ChangePin()
    {
        if (!Authorize()) return;
        string replacement = ParentPin.Prompt("Change parent PIN", "Enter and confirm a PIN with 4 to 12 digits.", true);
        if (replacement != null) { pin.Save(replacement); RefreshTamperBaseline("parent PIN file"); Log("Parent changed the parent PIN"); }
    }

    private string StartupLabel()
    {
        return "Start with Windows: " + (StartsWithWindows() ? "on" : "off");
    }

    private void ToggleStartup()
    {
        if (!Authorize()) return;
        WindowsStartup.Set(!StartsWithWindows());
        RefreshTamperBaseline("Start with Windows setting");
        Log("Parent set Start with Windows " + (StartsWithWindows() ? "on" : "off"));
    }

    private string AutomaticLabel()
    {
        return "Automatic updates: " + (AutomaticUpdatesEnabled() ? "on" : "off");
    }

    // Installed version and the last update-check outcome, written by the
    // updater (tools/RunUpdate.ps1) to update-status.txt and the usage
    // log, so a check that found nothing newer, waited, or failed is
    // visible instead of looking like nothing happened.
    private string UpdateStatusText()
    {
        string version = typeof(TimerApp).Assembly.GetName().Version.ToString(3);
        string last = "Last check: never";
        try
        {
            if (updateStatusPath != null && File.Exists(updateStatusPath))
            {
                string text = File.ReadAllText(updateStatusPath).Trim();
                if (text.Length > 0) last = "Last check: " + text;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "Installed version: " + version + Environment.NewLine + last;
    }

    private void ToggleAutomaticUpdates()
    {
        if (!Authorize("Enter the parent PIN to change automatic updates.")) return;
        try
        {
            if (AutomaticUpdatesEnabled()) File.Delete(automaticUpdatePath);
            else File.WriteAllText(automaticUpdatePath, "enabled");
            RefreshTamperBaseline("automatic updates setting");
            Log("Parent set automatic updates " + (AutomaticUpdatesEnabled() ? "on" : "off"));
            nextAutomaticCheck = 0;
        }
        catch (IOException error) { MessageBox.Show(error.Message, AppInfo.Name); }
        catch (UnauthorizedAccessException error) { MessageBox.Show(error.Message, AppInfo.Name); }
    }

    private void EditFreeLanguages()
    {
        if (!Authorize("Enter the parent PIN to change bonus languages.")) return;
        editingTime = true;
        try
        {
            var choice = TimerSettingsDialog.FreeLanguagesDialog(freeLanguages, defaults.Enabled,
                defaults.Enabled || dailyLimit.Enabled);
            if (choice == null) return;
            choice.Save(freeLanguagesPath);
            freeLanguages = choice;
            limitWarnings.Remove(LimitKind.Language);
            RefreshTamperBaseline("bonus languages setting");
            Log(freeLanguages.Enabled ? "Parent set bonus languages: " + freeLanguages.Describe()
                : "Parent turned bonus languages off");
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
            Log(automaticToken == null ? "Parent opened the updater" : "Automatic update check started");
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
        if (!defaults.Enabled || nextTurn.Waiting)
        {
            // The overlay × is also shown for bedtime/daily limits, where there
            // is no session turn to end; say so instead of doing nothing.
            MessageBox.Show(!defaults.Enabled
                ? "The session limit is off, so there is no turn to end. Bedtime and the daily limit still apply; a parent can pause them with Disable timer in the control panel."
                : "No turn is running, so there is nothing to end. Bedtime and the daily limit still apply.",
                AppInfo.Name);
            return;
        }
        if (!Authorize("Enter the parent PIN to end this turn.")) return;
        nextTurn.End(state);
        ResetTurn(false, true);
        overlay.Hide();
        Log("Parent ended the turn. Waiting for the next Roblox experience.");
    }

    private void ResetTurn(bool alreadyPlaying, bool byParent = false)
    {
        CancelTest("the turn was replaced");
        if (speech != null) speech.SpeakAsyncCancelAll();
        session.Reset(clock.Elapsed.TotalSeconds, alreadyPlaying, alreadyPlaying && robloxState == PlayerState.Playing);
        if (byParent || !DailyLimitUsedUp()) languageTime.Renew();
        lastActivityWasChrome = alreadyPlaying && chromeSite != "";
        visibility.ShowNow();
        sessionCutoff.Clear();
        remoteStop = false;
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
        chromeSite = bonusLanguage = bonusPlayback = "";
        displayedLimit = null;
        cutoffRetryAt = 0;
        UpdateDaily(false, DateTimeOffset.Now, clock.Elapsed.TotalSeconds);
        nextTurn.StartNow();
        ResetTurn(false);
        overlay.Hide();
        UpdateStatus();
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
        CancelTest("the time remaining was set");
        if (speech != null) speech.SpeakAsyncCancelAll();
        session.SetRemaining(clock.Elapsed.TotalSeconds, seconds);
        sessionCutoff.Clear();
        remoteStop = false;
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
            Log(selected == null ? "Parent left the family network" : renamed ? "Parent renamed this device on the family network" : linked ? "Parent updated the family passphrase" : "Parent linked this device to the family network");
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
        familyNetwork = new FamilyNetwork(link, minutes => ApplyFamilyTime(link, minutes), Log,
            () => ReadFamilyStatus(link), () => ApplyFamilyStop(link));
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

    // Immediate cutoff from another family device, authorised by the same
    // family passphrase proof as setting time. The current turn (if any)
    // expires at once, buffer included, and the PC sleeps after a few
    // seconds' notice even if nothing tracked is running. An idle, waiting
    // or disabled device simply sleeps once; a waiting turn stays waiting
    // after wake, and a disabled timer stays disabled. Nothing is queued:
    // if this device cannot act now it says so and the sender can retry.
    private string ApplyFamilyStop(FamilyLink link)
    {
        var applied = new System.Threading.Tasks.TaskCompletionSource<string>();
        try
        {
            overlay.BeginInvoke((Action)delegate {
                if (applied.Task.IsCanceled) return;
                if (familyLink != link) { applied.TrySetResult("UNAVAILABLE"); return; }
                if (editingTime) { applied.TrySetResult("BUSY"); return; }
                double now = clock.Elapsed.TotalSeconds;
                // A parent's stop ends the turn for real, so a one-minute test
                // running now must not bring the previous turn back on wake.
                CancelTest("a parent stopped this device from another family device");
                bool hadTurn = defaults.Enabled && !nextTurn.Waiting
                    && (session.Elapsed > 0 || state == PlayerState.Playing || sessionCutoff.Pending);
                // Time remaining goes to zero, buffer included. Once the PC has
                // slept, waking and unlocking start the next turn as after any
                // turn that ran out.
                if (hadTurn) session.Expire();
                if (speech != null) speech.SpeakAsyncCancelAll();
                if (preferences.SpeakReminders) SpeakReminder("Stopped by a parent. The computer will go to sleep now.");
                sessionCutoff.Start(now, 3);
                remoteStop = true;
                visibility.ShowNow();
                PersistSession(now, true);
                Log(hadTurn ? "Parent stopped this device from another family device. Turn expired; sleeping now."
                    : "Parent stopped this device from another family device. Sleeping now.");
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
                CancelTest("the default limits changed");
                session.ApplyLimits(defaults.StartingMinutes * 60, defaults.SleepAfterMinutes * 60);
                if (!session.Finished) { sessionCutoff.Clear(); remoteStop = false; }
                PersistSession(clock.Elapsed.TotalSeconds, true);
                if (speech != null) speech.SpeakAsyncCancelAll();
                visibility.ShowNow();
            }
            Log(defaults.Enabled ? "Session limit set to " + defaults.StartingMinutes + " minutes + "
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
            Log(bedtime.Enabled ? "Parent set bedtime " + String.Format("{0:00}:{1:00}-{2:00}:{3:00}", bedtime.Start / 60, bedtime.Start % 60, bedtime.End / 60, bedtime.End % 60) + " + " + bedtime.BufferMinutes + " buffer" : "Parent disabled bedtime");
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
            Log(dailyLimit.Enabled ? "Parent set daily limit " + dailyLimit.Minutes + " minutes + " + dailyLimit.BufferMinutes + " buffer" : "Parent disabled the daily limit");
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

    private static bool StartsWithWindows() { return WindowsStartup.IsEnabled(); }

    // The dashboard session covers everything inside it, updates included:
    // the PIN is asked when the panel opens and not again until it closes.
    // Entry points outside the panel (tray, overlay, an updater asking a
    // closed-panel timer to restart) still prompt.
    internal static bool NeedsPinPrompt(bool preview, bool adminSession)
    {
        return !preview && !adminSession;
    }

    private bool Authorize(string instruction = "Enter the parent PIN.", bool update = false)
    {
        if (!NeedsPinPrompt(preview, adminSession)) return true;
        string value = ParentPin.Prompt(AppInfo.Name, instruction, false, update);
        if (value == null) { Log("Parent PIN prompt cancelled"); return false; }
        if (pin.Matches(value)) { Log("Parent PIN accepted"); return true; }
        Log("Incorrect parent PIN entered");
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
            usedUpLanguage = "";
            Tick();
            TellUsedUp();
            lastTickError = null;
        }
        catch (Exception error)
        {
            string text = error.GetType().Name + ": " + error.Message;
            if (text != lastTickError) Log("Unexpected error in the timer loop: " + error);
            lastTickError = text;
        }
        finally { UpdateStatus(); }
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
            if (!DailyLimitUsedUp()) languageTime.Renew();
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
        if (!invalid && saved.Playing && !saved.Cutoff && !saved.Waiting)
        {
            double downSeconds = -1;
            try { downSeconds = (DateTime.UtcNow - File.GetLastWriteTimeUtc(sessionStatePath)).TotalSeconds; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (FreshAfterInterruption(true, downSeconds))
            {
                // The timer was down for more than half an hour mid-turn.
                SessionState.Clear(sessionStatePath);
                if (!DailyLimitUsedUp()) languageTime.Renew();
                Log("The timer was closed for more than half an hour during a turn. Starting a fresh turn.");
                return;
            }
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
        // During the one-minute test the snapshot is what is saved, so a
        // restart mid-test restores the previous turn rather than the test.
        var saved = testSnapshot ?? new SessionState {
            Elapsed = session.Elapsed, StopAt = session.StopAt, Limit = session.Limit,
            Waiting = nextTurn.Waiting, NeedsHome = nextTurn.NeedsHome,
            Cutoff = sessionCutoff.Pending,
            Playing = state == PlayerState.Playing && !nextTurn.Waiting && !sessionCutoff.Pending,
            RobloxPlaying = robloxState == PlayerState.Playing && !nextTurn.Waiting && !sessionCutoff.Pending
        };
        if (testSnapshot == null)
            saved.Paused = !saved.Playing && !saved.Waiting && !saved.Cutoff && session.Elapsed > 0;
        bool worthSaving = saved.Waiting || saved.Cutoff || saved.Elapsed > 0
            || saved.StopAt != defaults.StartingMinutes * 60
            || saved.Limit != defaults.SleepAfterMinutes * 60;
        if (!worthSaving)
        {
            if (savedSessionSignature != "")
            {
                SessionState.Clear(sessionStatePath);
                savedSessionSignature = "";
            }
            return;
        }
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
        if (lastTickMonotonic >= 0 && resumedSinceLastTick
            && FreshAfterInterruption(state == PlayerState.Playing, (wallUtc - lastTickWallUtc).TotalSeconds))
            longInterruption = true;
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
                        Log("Closing the timer for an update");
                        ExitThread();
                        return;
                    }
                }
                Log("Update close declined or no updater waiting");
                declineUpdate.Set();
            }
            finally { updatePromptOpen = false; }
        }
        double now = clock.Elapsed.TotalSeconds;
        if ((replay && now > 45) || (preview && !replay && now > 180)) { ExitThread(); return; }
        DetectClockJump(now);
        if (longInterruption)
        {
            longInterruption = false;
            if (defaults.Enabled && !sessionCutoff.Pending && !nextTurn.Waiting && testSnapshot == null
                && session.Elapsed > 0 && !session.Finished)
            {
                nextTurn.StartNow();
                ResetTurn(false);
                Log("Windows slept for more than half an hour during a turn. Started a new turn.");
            }
        }
        PersistSession(now, false);
        RetryFamilyNetwork(now);
        if (tamperWatch != null && now >= nextTamperCheck)
        {
            nextTamperCheck = now + 60;
            tamperWatch.CheckWhileRunning(Log);
        }
        // While the timer is disabled nothing is being enforced, so restarting it
        // for an update can't cut into a turn: let automatic updates run. A
        // remote stop still sleeps the PC once, disabled or not.
        if (RefreshTrackingDisable())
        {
            if (remoteStop && sessionCutoff.CanRestart)
            {
                // The one-off sleep happened; the timer stays disabled.
                sessionCutoff.Clear();
                remoteStop = false;
                overlay.Hide();
                Log("Windows woke and was unlocked after a remote stop. Timer remains disabled.");
            }
            else if (remoteStop && sessionCutoff.Pending) ShowSessionCutoff(IntPtr.Zero, now, false);
            else CheckAutomaticUpdate(now, false);
            return;
        }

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
        bonusLanguage = languageTime.Charged(playback.Bonus.Keys, freeLanguages);
        if (bonusLanguage != "" && languageTime.UsedUp(bonusLanguage, freeLanguages))
        {
            // Its own time ran out: the video carries on, counted as premium.
            usedUpLanguage = bonusLanguage;
            site = playback.Bonus[bonusLanguage];
            bonusLanguage = "";
        }
        if (site != chromeSite)
        {
            chromeSite = site;
            Log(site == "" ? "Chrome playback stopped" : "Chrome playback: " + ChromePlayback.DisplayName(site));
        }
        string playingBonus = bonusLanguage == "" ? ""
            : ChromePlayback.DisplayName(playback.Bonus[bonusLanguage]) + " (" + FreeLanguages.Name(bonusLanguage) + ")";
        if (playingBonus != bonusPlayback)
        {
            bonusPlayback = playingBonus;
            Log(bonusPlayback == "" ? "Bonus-language playback stopped" : "Bonus-language playback: " + bonusPlayback);
        }
        if (relogActivity && !screenLocked && !windowsSuspended && now >= relogAfter)
        {
            relogActivity = false;
            if (robloxState == PlayerState.Playing) Log("Roblox state: Playing");
            if (chromeSite != "") Log("Chrome playback: " + ChromePlayback.DisplayName(chromeSite));
            if (bonusPlayback != "") Log("Bonus-language playback: " + bonusPlayback);
        }
        bool chromePlaying = site != "" && !screenLocked;
        state = screenLocked ? PlayerState.Closed : chromePlaying ? PlayerState.Playing : robloxState;
        CheckChromeHeartbeat(now, site);
        if (CheckAutomaticUpdate(now, site != "" || bonusLanguage != "" || observed == PlayerState.Playing || observed == PlayerState.Unknown)) return;
        if (sessionCutoff.CanRestart)
        {
            if (testSnapshot != null)
                RestoreAfterTest("Windows woke and was unlocked after the one-minute test");
            else if (nextTurn.Waiting)
            {
                // Stopped while waiting for the next turn: wake and unlock do
                // not grant the turn the parent had already ended.
                sessionCutoff.Clear();
                remoteStop = false;
                overlay.Hide();
                PersistSession(now, true);
                Log("Windows woke and was unlocked after a remote stop. Still waiting for the next turn.");
            }
            else
            {
                nextTurn.StartNow();
                ResetTurn(state == PlayerState.Playing);
                Log("Windows woke and was unlocked after the session cutoff. Started a new turn.");
            }
        }
        // A test that never reaches its cutoff (nothing playing) restores
        // the previous turn by itself rather than replacing it for good.
        if (testSnapshot != null && !sessionCutoff.Pending && now - testStartedAt >= 600)
            RestoreAfterTest("The one-minute test did not reach its cutoff within ten minutes");
        var wall = DateTimeOffset.Now;
        bool active = state == PlayerState.Playing;
        // Roblox running in a state the timer can't read pauses the session count,
        // but still counts for bedtime and the daily limit.
        bool limitActive = CountsForDayLimits(state);
        // Bonus-language videos use their own time instead of the session and
        // daily limits until it runs out, but bedtime applies to them too.
        bool bonusActive = !limitActive && !screenLocked && bonusLanguage != "";
        bool bedtimeActive = limitActive || bonusActive;
        var daily = UpdateDaily(limitActive, wall, now);
        var bedtimeNotice = GetBedtimeNotice(bedtimeActive, wall);
        bool trackingWatchLimit = defaults.Enabled && nextTurn.CanTrack(state);
        var language = UpdateLanguageTime(limitActive ? LanguageTime.Premium : bonusActive ? bonusLanguage : "", wall, now);
        // Back on premium after switching away because its time ran out: the
        // short notice to switch again replaces what was left of the buffer.
        bool premiumOver = limitActive && language != null;
        if (premiumOver) daily = null;
        if (trackingWatchLimit && !sessionCutoff.Pending)
        {
            if (state == PlayerState.Playing) lastActivityWasChrome = chromePlaying;
            session.Update(premiumOver ? PlayerState.Closed : state, now,
                screenLocked ? PlayerState.Closed : robloxState, chromePlaying);
            // Watching in a bonus language pauses the turn; it is not a break.
            if (premiumOver || bonusActive) session.HoldBreak(now);
            if (session.SleepRequested)
            {
                sessionCutoff.Start(now);
                PersistSession(now, true);
                Log("Session sleep cutoff reached");
            }
            // Log here, before the bedtime/daily early returns below can drop it.
            else if (!String.IsNullOrEmpty(session.Event))
                Log(session.Event + " at " + FormatClock((int)session.Elapsed));
            // Match Android's buffer line so the Sessions view can show
            // when buffer time began.
            bool inBuffer = session.TimeUp && !session.Finished && session.BufferSeconds > 0;
            if (inBuffer && !loggedBuffer)
            {
                loggedBuffer = true;
                Log("Session buffer started — sleep in " + FormatClock((int)Math.Ceiling(session.SecondsUntilSleep)));
            }
            else if (!inBuffer && !session.TimeUp) loggedBuffer = false;
        }
        if (!bedtimeActive) cutoffRetryAt = 0;
        var watch = active && trackingWatchLimit && !premiumOver
            ? new LimitNotice(LimitKind.Session, 0, session.UntilTimeUp,
                sessionCutoff.Pending ? sessionCutoff.UntilSleep(now) : session.SecondsUntilSleep,
                sessionCutoff.Pending ? 0 : session.BufferSeconds) : null;
        if (watch == null && daily == null && bedtimeNotice != null && !bedtimeNotice.Grace && bedtimeNotice.Remaining > 600)
            bedtimeNotice = null;
        var selected = LimitNotice.Earlier(LimitNotice.Earlier(LimitNotice.Earlier(watch, language), bedtimeNotice), daily);
        // Nothing has time left: the turn is over, as at the end of its buffer,
        // so a wake and unlock starts the next one.
        bool languageOver = premiumOver && language.Remaining == 0;
        if (languageOver && selected.Kind == LimitKind.Language && defaults.Enabled && !nextTurn.Waiting && session.TimeUp)
        {
            if (!sessionCutoff.Pending)
            {
                session.Expire("Time is up");
                sessionCutoff.Start(now);
                PersistSession(now, true);
                Log("Session sleep cutoff reached");
            }
            selected = null;
        }
        if (selected != null && selected.Kind != LimitKind.Session && !(remoteStop && sessionCutoff.Pending))
        {
            ShowOtherLimit(window, now, selected);
            return;
        }
        if (displayedLimit != null) overlay.Hide();
        displayedLimit = null;
        if (!trackingWatchLimit)
        {
            if (remoteStop && sessionCutoff.Pending) ShowSessionCutoff(window, now, active);
            // No limit is on, so there is no countdown to carry the note.
            else if (ShowingUsedUp(now) && preferences.ShowCountdown && visibility.Show(now, true, false))
            {
                usedUpNoteAlone = true;
                overlay.Display(window, usedUpNote.Heading, usedUpNote.Message, true, true);
            }
            else if (usedUpNoteAlone)
            {
                usedUpNoteAlone = false;
                overlay.Hide();
            }
            return;
        }
        usedUpNoteAlone = false;
        if (sessionCutoff.Pending)
        {
            ShowSessionCutoff(window, now, active);
            return;
        }

        string warning = session.Message;
        bool note = String.IsNullOrEmpty(warning) && ShowingUsedUp(now);
        if (note) warning = usedUpNote.Message;
        bool alert = !String.IsNullOrEmpty(warning);
        bool critical = session.Countdown > 0 || session.Finished;
        bool overdue = session.TimeUp && !session.Finished && state == PlayerState.Playing;
        if (!preferences.ShowCountdown
            || (state == PlayerState.Closed && !session.Finished) || !visibility.Show(now, alert, critical || session.Alert != Reminder.None))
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
                    : chromePlaying ? usedUpLanguage != "" ? "Premium time · " + FreeLanguages.Name(usedUpLanguage) + " used up"
                        : "Watching in Chrome" : "In experience";
            string heading = realSleepTest ? "Sleep test"
                : session.TimeUp && !session.Finished && state == PlayerState.Playing ? "Buffer time"
                : session.TimeUp && (state == PlayerState.Playing || session.Finished) ? "Time’s up"
                : (chromePlaying ? ChromePlayback.DisplayName(site)
                    : state != PlayerState.Playing && lastActivityWasChrome ? "Session" : "Roblox") + "  " + FormatClock(session.SecondsRemaining);
            if ((alert && !note) || overdue) message = FreeLanguages.Show(message, SwitchHint());
            overlay.Display(window, heading, message, alert || overdue, !critical);
            if (session.Alert != Reminder.None || (overdue && now >= nextOverduePulse))
            {
                overlay.Pulse();
                if (overdue) nextOverduePulse = now + 3;
            }
        }

        if (session.Alert != Reminder.None)
        {
            bool spoken = preferences.SpeakReminders && SpeakReminder(FreeLanguages.Say(
                session.Alert == Reminder.FinalCountdown ? "The computer will go to sleep in a few seconds."
                    : session.Message, SwitchHint()));
            if (!spoken) sounds.Alert(preferences.Sounds, session.Alert);
            Log("Warning shown: " + session.Alert + (spoken ? " with speech" : TimerSounds.ShouldPlay(preferences.Sounds, session.Alert) ? " with sound" : ""));
        }

    }

    private void ShowSessionCutoff(IntPtr window, double now, bool active)
    {
        bool force = remoteStop;
        if (screenLocked || (!active && !force && !sessionCutoff.ShowNotice(now)))
        {
            overlay.Hide();
            return;
        }
        int remaining = (int)Math.Ceiling(sessionCutoff.UntilSleep(now));
        bool test = testSnapshot != null;
        string message = (active || force) && remaining > 0
            ? (test ? "One-minute test complete" : "Parent: Start new turn") + " · Sleep in " + remaining + "s"
            : test ? "One-minute test complete · Parent: stop the test from the tray to restore the previous turn"
            : "Parent: Start new turn from the tray";
        if (sessionCutoff.SleepFailed)
            message = preview && !realSleepTest ? "Test complete · Sleep simulated"
                : test ? "Sleep failed. Parent: stop the test from the tray to restore the previous turn"
                : FreeLanguages.Show("Sleep failed. Parent: Start new turn", force ? "" : SwitchHint());
        // Hiding the countdown permanently hides this too, but the sleep
        // below still happens. A parent's remote stop is not the countdown,
        // so its short notice still shows.
        if (preferences.ShowCountdown || force)
            overlay.Display(window, force ? "Stopped by a parent" : "Time’s up", message, true, false);
        else overlay.Hide();
        if (!editingTime && sessionCutoff.ShouldSleep(now, active || force, screenLocked))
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

    // A turn interrupted mid-play carries on if it comes back within half an
    // hour; a longer interruption starts the next turn fresh.
    internal static bool FreshAfterInterruption(bool wasPlaying, double gapSeconds)
    {
        return wasPlaying && gapSeconds >= InterruptionKeepSeconds;
    }

    internal static bool CountsForDayLimits(PlayerState state)
    {
        return state == PlayerState.Playing || state == PlayerState.Unknown;
    }

    // A bonus language ran out while playing: the video carries on, so say once
    // that it now uses premium time. Said again only after its time has come
    // back. With premium time out as well, the ordinary warnings say so. Waits
    // for another warning to finish, since only one can show or be read at once.
    private void TellUsedUp()
    {
        toldUsedUp.RemoveWhere(code => !languageTime.UsedUp(code, freeLanguages));
        double now = clock.Elapsed.TotalSeconds;
        if (usedUpLanguage == "" || toldUsedUp.Contains(usedUpLanguage) || now < limitHintUntil || screenLocked
            || sessionCutoff.Pending || PremiumUsedUp()
            || (defaults.Enabled && session.Message != "")) return;
        toldUsedUp.Add(usedUpLanguage);
        double left = Math.Min(defaults.Enabled ? session.UntilTimeUp : Double.MaxValue,
            dailyLimit.Enabled ? dailyLimit.Minutes * 60 - dailyUsage.SecondsUsed : Double.MaxValue);
        usedUpNote = LanguageMessage.Continues(FreeLanguages.Name(usedUpLanguage),
            left == Double.MaxValue ? (double?)null : left);
        usedUpNoteUntil = now + 10;
        // As after any new warning, a countdown hidden until the next one comes back.
        visibility.Show(now, true, true);
        overlay.Pulse();
        if (!preferences.SpeakReminders || !SpeakReminder(usedUpNote.Spoken)) sounds.Alert(preferences.Sounds, Reminder.TimeUp);
        Log(usedUpNote.Spoken);
    }

    private bool ShowingUsedUp(double now) { return now < usedUpNoteUntil && usedUpLanguage != ""; }

    // Bonus languages with time left, for the end of a premium warning.
    private string SwitchHint() { return FreeLanguages.SwitchHint(languageTime.WithTimeLeft(freeLanguages)); }

    private bool DailyLimitUsedUp()
    {
        return dailyLimit.Enabled && dailyUsage.SecondsUsed >= dailyLimit.Minutes * 60;
    }

    private bool PremiumUsedUp()
    {
        return DailyLimitUsedUp() || (defaults.Enabled && !nextTurn.Waiting && session.TimeUp);
    }

    private LimitNotice UpdateLanguageTime(string playing, DateTimeOffset wall, double now)
    {
        LimitNotice notice = null;
        try
        {
            notice = languageTime.Update(playing, freeLanguages, PremiumUsedUp(),
                defaults.Enabled && !DailyLimitUsedUp(), wall.DateTime, now);
        }
        catch (IOException error) { Log("Could not save language time: " + error.Message); }
        catch (UnauthorizedAccessException error) { Log("Could not save language time: " + error.Message); }
        if (languageTime.Renewed) Log("Bonus languages have their full time again");
        // A turn already waiting for its sleep has its own notice.
        return sessionCutoff.Pending && playing == LanguageTime.Premium ? null : notice;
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

        if (limit.Kind != LimitKind.Language && limit.Grace && loggedLimitBuffers.Add(limit.Kind + ":" + limit.Window))
            Log(name + (hasBuffer ? " buffer started — sleep in " + FormatClock((int)Math.Ceiling(limit.Remaining))
                : " reached with no buffer — sleep now"));
        bool languageLimit = limit.Kind == LimitKind.Language;
        LanguageMessage own = null;
        if (languageLimit)
        {
            bool premium = state == PlayerState.Playing || state == PlayerState.Unknown;
            var others = languageTime.WithTimeLeft(freeLanguages);
            others.Remove(bonusLanguage);
            own = LanguageMessage.For(limit, premium ? chromeSite != "" ? "premium languages" : "Roblox"
                : FreeLanguages.Name(bonusLanguage), usedUpLanguage == "" ? "" : FreeLanguages.Name(usedUpLanguage),
                others, !PremiumUsedUp());
            heading = own.Heading;
            message = own.Message;
        }
        LimitNotice previous;
        int stage = limit.WarningStage;
        bool warn = limit.WarningLevel > 0 && (!limitWarnings.TryGetValue(limit.Kind, out previous)
            || previous.Window != limit.Window || previous.WarningLevel < limit.WarningLevel);
        // Bonus languages keep going past the daily limit, but not past bedtime.
        string hint = bedtimeLimit || languageLimit ? ""
            : limit.Grace && limit.Remaining == 0
                ? FreeLanguages.AfterSleepHint(languageTime.WithTimeLeft(freeLanguages)) : SwitchHint();
        if (warn) limitHintUntil = now + 10;
        bool note = !limit.Grace && !warn && ShowingUsedUp(now);
        if (preferences.ShowCountdown && visibility.Show(now, warn || critical || note, warn || critical))
        {
            if (limit.Grace || now < limitHintUntil)
                message = languageLimit ? FreeLanguages.Show(message, own.Hint) : FreeLanguages.Show(message, hint);
            if (note) message = usedUpNote.Message;
            overlay.Display(window, heading, message, warn || note || limit.Grace, !critical);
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
            if (languageLimit) warning = own.Spoken;
            Reminder sound = languageLimit && limit.Grace && limit.Remaining > 60 ? Reminder.TimeUp
                : !limit.Grace && limit.Remaining > 300 ? Reminder.TenMinutesLeft
                : !limit.Grace && limit.Remaining > 60 ? Reminder.FiveMinutesLeft
                : !limit.Grace ? Reminder.OneMinuteLeft
                : stage == 3 ? Reminder.TimeUp : stage == 4 ? Reminder.FiveMinutesOver
                : stage == 5 ? Reminder.OneMinuteLeft : Reminder.FinalCountdown;
            if (!preferences.SpeakReminders || !SpeakReminder(FreeLanguages.Say(warning, hint))) sounds.Alert(preferences.Sounds, sound);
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
        languageTime.Slept();
        if (preview && !realSleepTest)
        {
            Log("Sleep simulated");
            return false;
        }
        try
        {
            Log("Calling Windows sleep");
            relogActivity = true;
            relogAfter = clock.Elapsed.TotalSeconds + RelogDelaySeconds;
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
        exited = true;
        polling.Stop();
        familyLink = null;
        if (familyNetwork != null) familyNetwork.Dispose();
        UpdateDaily(false, DateTimeOffset.Now, clock.Elapsed.TotalSeconds);
        try { languageTime.Save(clock.Elapsed.TotalSeconds); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
                // A genuinely new install has neither a PIN nor any settings
                // yet. Only then does Start with Windows default on; an
                // existing install (PIN or settings present, including one
                // whose PIN file was deleted) keeps whatever it chose.
                bool settingsExisted = Directory.Exists(directory)
                    && Directory.GetFiles(directory).Length > 0;
                bool newInstall = !preview && WindowsStartup.ShouldEnableByDefault(
                    pin.Exists, settingsExisted, SafeHasStartupValue(log));
                if (!preview && !pin.Exists)
                {
                    if (settingsExisted)
                        Log(log, "Tamper check: the parent PIN file was missing although timer data already existed. A new PIN was requested.");
                    string initial = ParentPin.Prompt("Set parent PIN", "Enter and confirm a PIN with 4 to 12 digits.", true);
                    if (initial == null) return 0;
                    Directory.CreateDirectory(directory);
                    pin.Save(initial);
                }
                if (newInstall)
                {
                    try
                    {
                        WindowsStartup.Set(true);
                        Log(log, "New install: Start with Windows turned on. It can be turned off in the parent control panel.");
                    }
                    catch (Exception error) { Log(log, "Could not turn on Start with Windows: " + error.Message); }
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

    // If the Run value cannot be read, assume one exists so a new-install
    // default can never override a choice it could not see.
    private static bool SafeHasStartupValue(string log)
    {
        try { return WindowsStartup.HasValue(); }
        catch (Exception error)
        {
            Log(log, "Could not read the Start with Windows setting: " + error.Message);
            return true;
        }
    }

    public static void Log(string path, string message)
    {
        UsageLog.Append(path, message);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Drives one language clock a second at a time.
    private sealed class LanguageRun
    {
        public readonly LanguageTime Time;
        public readonly FreeLanguages Languages;
        public DateTime Today = new DateTime(2026, 12, 28);
        public bool PremiumOut, MayRenew = true;
        public double Now;
        public LimitNotice Notice;

        public LanguageRun(LanguageTime time, FreeLanguages languages) { Time = time; Languages = languages; }

        public LimitNotice Play(string what, int seconds)
        {
            for (int second = 0; second < seconds; second++)
                Notice = Time.Update(what, Languages, PremiumOut, MayRenew, Today, Now += 1);
            return Notice;
        }

        // As the timer does: a language whose time is used up counts as premium.
        public LimitNotice PlayOn(string code, int seconds)
        {
            for (int second = 0; second < seconds; second++)
                Play(Time.UsedUp(code, Languages) ? LanguageTime.Premium : code, 1);
            return Notice;
        }

        public int Left(string code) { return (int)Math.Round(Time.Remaining(code, Languages).Value); }
    }

    private static void TestLanguageTime()
    {
        // Hebrew has half an hour, French ten minutes, Spanish no limit.
        var languages = new FreeLanguages(true, new List<string> { "he", "fr", "es" },
            new Dictionary<string, int> { { "he", 30 }, { "fr", 10 }, { "es", 0 } });
        var run = new LanguageRun(new LanguageTime(null), languages);
        // An hour of premium leaves Hebrew alone, and starting in Hebrew uses only Hebrew.
        run.Play(LanguageTime.Premium, 3600);
        Assert(run.Notice == null && run.Left("he") == 1800, "Premium time does not use a language's time");
        run.Play("he", 601);
        Assert(run.Left("he") == 1200 && run.Left("fr") == 600 && run.Notice.Kind == LimitKind.Language
            && !run.Notice.Grace && Math.Round(run.Notice.Remaining) == 1200, "Hebrew uses only the Hebrew time");
        run.Play("fr", 301);
        run.Play("es", 5000);
        Assert(run.Notice == null && run.Left("he") == 1200 && run.Left("fr") == 300, "Each language has its own time");
        Assert(run.Time.Charged(new[] { "es", "he", "fr" }, languages) == "fr"
            && run.Time.Charged(new[] { "es" }, languages) == "es" && run.Time.Charged(new string[0], languages) == "",
            "Of videos playing together, the one with the least time left is charged");
        // Hebrew runs out: nothing stops, and it is premium from then on.
        run.PlayOn("he", 1201);
        Assert(run.Notice != null && !run.Notice.Grace && run.Time.UsedUp("he", languages)
            && !run.Time.UsedUp("fr", languages) && !run.Time.UsedUp("es", languages)
            && String.Join(",", run.Time.WithTimeLeft(languages).ToArray()) == "fr,es",
            "At the end nothing locks, and only languages with time left are suggested");
        Assert(run.PlayOn("he", 3600) == null, "With premium time left there is no notice to stop");
        Assert(run.Time.Charged(new[] { "es", "he" }, languages) == "he",
            "A used-up language is premium, so it is not sheltered by an unlimited one");
        // Premium time runs out in the same video: the ordinary buffer applies.
        run.PremiumOut = true;
        Assert(run.PlayOn("he", 60) == null, "The end of premium time has its own buffer");
        run.PremiumOut = false;
        // A break gives everything back; less than a break does not.
        run.Play("", 290);
        run.PlayOn("he", 2);
        Assert(run.Left("he") == 0, "A short pause does not give the time back");
        run.Play("", 301);
        Assert(run.Left("he") == 1800 && run.Left("fr") == 600, "A five-minute break gives every language its time back");

        // No language is special: unlimited until limited, then its own time.
        foreach (string code in new[] { "en", "he", "ar", "ru", "fr", "ja" })
        {
            var codes = new List<string> { code };
            run = new LanguageRun(new LanguageTime(null), new FreeLanguages(true, codes));
            Assert(run.Play(code, 7200) == null, code + " starts with no limit");
            run = new LanguageRun(new LanguageTime(null),
                new FreeLanguages(true, codes, new Dictionary<string, int> { { code, 30 } }));
            run.Play(LanguageTime.Premium, 600);
            Assert(run.Left(code) == 1800, code + " time is not used by premium");
            run.Play(code, 601);
            Assert(run.Left(code) == 1200, code + " uses its own time");
            run.PlayOn(code, 1202);
            Assert(run.Time.UsedUp(code, run.Languages) && run.Notice == null, code + " runs out and carries on");
        }

        // Premium runs out, the child switches, then lands on a premium video.
        run = new LanguageRun(new LanguageTime(null), languages) { PremiumOut = true };
        run.Play(LanguageTime.Premium, 60);
        Assert(run.Notice == null, "Until the child switches, the ordinary buffer applies");
        run.Play("he", 5);
        run.Play(LanguageTime.Premium, 3);
        Assert(run.Notice == null, "A moment on another video is not switching");
        run.Play("he", 60);
        run.Play(LanguageTime.Premium, 1);
        long first = run.Notice.Window;
        Assert(run.Notice.Grace && run.Notice.Remaining == 120, "Back on premium: two minutes to switch back");
        run.Play(LanguageTime.Premium, 50);
        run.Play("he", 6);
        run.Play(LanguageTime.Premium, 1);
        Assert(Math.Round(run.Notice.Remaining) == 71 && run.Notice.Window != first,
            "Going back and forth warns again but does not start a new two minutes");
        run.Play("es", 300);
        run.Play(LanguageTime.Premium, 1);
        Assert(run.Notice.Remaining == 120, "The notice comes back with time on a language that has some");
        // Still open after the PC slept: time enough to switch.
        run.Play(LanguageTime.Premium, 125);
        Assert(run.Notice.Grace && run.Notice.Remaining == 0, "The notice runs out");
        run.Time.Slept();
        run.Now += 90;
        run.Play(LanguageTime.Premium, 1);
        Assert(run.Notice.Grace && run.Notice.Remaining == 30, "After a sleep there is half a minute to switch");
        run.PremiumOut = false; // The parent added time.
        run.Play(LanguageTime.Premium, 1);
        Assert(run.Notice == null, "No notice once there is premium time again");
        // Premium was already out when Hebrew ran out: nothing is left to use.
        run = new LanguageRun(new LanguageTime(null), languages) { PremiumOut = true };
        run.PlayOn("he", 1801);
        Assert(!run.Notice.Grace, "Hebrew keeps going past the end of premium time");
        run.PlayOn("he", 1);
        Assert(run.Notice.Grace && run.Notice.Remaining == 120, "With both out there are two minutes to stop or switch");

        // Once the daily limit is used up a break gives nothing back; the next day does.
        run = new LanguageRun(new LanguageTime(null), languages) { MayRenew = false };
        run.PlayOn("he", 1900);
        run.Play("", 400);
        run.PlayOn("he", 1);
        run.MayRenew = true;
        run.PlayOn("he", 5);
        Assert(run.Left("he") == 0, "A break after the daily limit does not give the time back");
        run.MayRenew = false;
        run.Today = run.Today.AddDays(-1);
        run.PlayOn("he", 1);
        Assert(run.Left("he") == 0, "Setting the clock back does not give the time back");
        run.Today = run.Today.AddDays(2);
        run.PlayOn("he", 2);
        Assert(run.Left("he") >= 1799 && !run.Notice.Grace, "The next day does");

        string path = Path.Combine(Path.GetTempPath(), "sst-language-" + Guid.NewGuid().ToString("N"));
        string settings = path + ".languages";
        try
        {
            var utc = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
            var time = new LanguageTime(path, utc);
            for (int second = 0; second <= 600; second++)
                time.Update("he", languages, false, true, run.Today, second, utc);
            time.Save(600, utc);
            string[] saved = File.ReadAllLines(path);
            time = new LanguageTime(path, utc.AddMinutes(10));
            time.Update("he", languages, false, true, run.Today, 1, utc);
            Assert(Math.Round(time.Remaining("he", languages).Value) == 1200, "A restart keeps the time used");
            File.WriteAllLines(path, saved);
            time = new LanguageTime(path, utc.AddMinutes(31));
            time.Update("he", languages, false, true, run.Today, 1, utc);
            Assert(time.Remaining("he", languages) == 1800 && time.Renewed,
                "Interrupted for more than half an hour, the next turn starts fresh");
            File.WriteAllLines(path, saved);
            time = new LanguageTime(path, utc.AddMinutes(31));
            time.Update("he", languages, false, false, run.Today, 1, utc);
            Assert(Math.Round(time.Remaining("he", languages).Value) == 1200, "But not once the daily limit is used up");
            File.WriteAllLines(path, saved);
            time = new LanguageTime(path, utc.AddMinutes(1));
            time.Update("he", languages, false, true, run.Today.AddDays(1), 1, utc);
            Assert(time.Remaining("he", languages) == 1800, "A new day after a restart starts fresh");
            // Forty minutes of premium after Hebrew, then a crash: the restart
            // a minute later is not half an hour away.
            File.WriteAllLines(path, saved);
            time = new LanguageTime(path, utc);
            for (int second = 0; second <= 2400; second++)
                time.Update(LanguageTime.Premium, languages, false, true, run.Today, second, utc.AddSeconds(second));
            time = new LanguageTime(path, utc.AddMinutes(41));
            time.Update(LanguageTime.Premium, languages, false, true, run.Today, 1, utc);
            Assert(Math.Round(time.Remaining("he", languages).Value) == 1200,
                "Premium time after a language is not time away from it");

            File.WriteAllLines(settings, new[] { "True", "he,es" });
            var old = FreeLanguages.Load(settings);
            Assert(old.Enabled && old.Limit("he") == 0 && old.Limit("es") == 0, "Languages chosen before stay unlimited");
            languages.Save(settings);
            var loaded = FreeLanguages.Load(settings);
            Assert(loaded.Limit("he") == 30 && loaded.Limit("fr") == 10 && loaded.Limit("es") == 0
                && loaded.Describe() == "Hebrew 30 min, French 10 min, Spanish unlimited", "Limits are saved by language");
        }
        finally { File.Delete(path); File.Delete(settings); }

        var others = new List<string> { "he", "es" };
        var text = LanguageMessage.For(new LimitNotice(LimitKind.Language, 1, 0, 120, 120), "premium languages", "", others, false);
        Assert(text.Spoken == "You don’t have any time left for premium languages. Switch back to a video in "
            + "Hebrew or Spanish, or the computer will sleep in 2 minutes." && text.Heading == "No premium time left", text.Spoken);
        text = LanguageMessage.For(new LimitNotice(LimitKind.Language, 1, 0, 45, 120), "premium languages", "Hebrew", new[] { "es" }, false);
        Assert(text.Heading == "No time left" && text.Message == "Switch to a video in Spanish, or the computer will sleep in 00:45"
            && text.Spoken.StartsWith("You don’t have any time left for Hebrew or premium languages. "), text.Spoken);
        text = LanguageMessage.For(new LimitNotice(LimitKind.Language, 1, 300, 0, 120), "Hebrew", "", others, true);
        Assert(text.Spoken == "Hebrew time will be up in 5 minutes. After that, it will use premium time.", text.Spoken);
        text = LanguageMessage.Continues("Hebrew", 1441);
        Assert(text.Spoken == "Hebrew time is used up. You can keep watching, but it now uses your premium time. "
            + "You have 25 minutes of premium time left."
            && text.Message == "Hebrew used up. Now on premium time", text.Spoken);
        text = LanguageMessage.Continues("Hebrew", null);
        Assert(text.Spoken == "Hebrew time is used up. You can keep watching. It counts as premium time now.", text.Spoken);
        text = LanguageMessage.For(new LimitNotice(LimitKind.Language, 1, 300, 0, 120), "Hebrew", "", new string[0], false);
        Assert(text.Spoken == "Hebrew time will be up in 5 minutes. After that, it’s time to stop.", text.Spoken);
        text = LanguageMessage.For(new LimitNotice(LimitKind.Language, 1, 0, 0, 120), "Roblox", "", others, false);
        Assert(text.Heading == "No time left for Roblox" && text.Spoken.EndsWith("The computer will go to sleep now."), text.Spoken);

        // While a bonus language plays, the turn is paused but no break begins.
        var turn = new SessionTimer(0, 300, 3600, 4200);
        for (int second = 0; second <= 100; second++) turn.Update(PlayerState.Playing, second, PlayerState.Closed, true);
        for (int second = 101; second <= 600; second++)
        {
            turn.Update(PlayerState.Closed, second);
            turn.HoldBreak(second);
        }
        Assert(Math.Round(turn.Elapsed) == 100, "A bonus-language video does not refresh the turn");
        for (int second = 601; second <= 901; second++) turn.Update(PlayerState.Closed, second);
        Assert(turn.Elapsed == 0, "A real break still does");
    }

    private static void Test(string log)
    {
        var timer = new SessionTimer(30, 300, 3600, 4200);
        timer.Update(PlayerState.Home, 0);
        Assert(timer.SecondsRemaining == 3600 && !timer.TimeUp, "The countdown begins at 60:00");
        string oneLanguage = FreeLanguages.SwitchHint(new List<string> { "he" });
        Assert(oneLanguage == "To keep watching, switch to a video in Hebrew.", "Name the bonus language: " + oneLanguage);
        Assert(FreeLanguages.SwitchHint(new List<string> { "he", "es" }).EndsWith(" in Hebrew or Spanish.")
            && FreeLanguages.AfterSleepHint(new List<string> { "he", "es" })
                == "After that, you can still watch videos in Hebrew or Spanish.", "Name every bonus language");
        Assert(FreeLanguages.SwitchHint(new List<string>()) == "" && FreeLanguages.AfterSleepHint(new List<string>()) == "",
            "No hint when no language has time left");
        Assert(FreeLanguages.Say("Time to stop", oneLanguage) == "Time to stop. " + oneLanguage
            && FreeLanguages.Say("Buffer time.", oneLanguage) == "Buffer time. " + oneLanguage
            && FreeLanguages.Say("Buffer time.", "") == "Buffer time.", "A spoken hint is its own sentence");
        TestLanguageTime();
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
        var remote = new SessionTimer(0, 300, 3600, 4200);
        remote.Reset(0, true);
        for (int tick = 1; tick <= 600; tick++) remote.Update(PlayerState.Playing, tick);
        remote.Expire();
        Assert(remote.Finished && remote.Elapsed == 4200 && remote.SecondsRemaining == 0
            && remote.SecondsUntilSleep == 0, "A remote stop expires the turn including its buffer");
        Assert(TimerApp.BreakSeconds == 300, "A five-minute break starts a fresh turn");
        Assert(!TimerApp.FreshAfterInterruption(true, 10 * 60)
            && !TimerApp.FreshAfterInterruption(true, 30 * 60 - 1)
            && TimerApp.FreshAfterInterruption(true, 30 * 60)
            && !TimerApp.FreshAfterInterruption(false, 3600)
            && !TimerApp.FreshAfterInterruption(true, -1),
            "A turn interrupted mid-play carries on within half an hour and starts fresh after it");
        // Jonathan's example: an hour's turn from 1:00, the PC sleeps at 1:20
        // mid-turn and is back at 1:30. It carries on and ends at 2:10.
        var example = new SessionTimer(0, TimerApp.BreakSeconds, 3600, 3600);
        example.Reset(0, true);
        for (int tick = 1; tick <= 1200; tick++) example.Update(PlayerState.Playing, tick);
        example.Update(PlayerState.Playing, 1800);
        // The wake tick counts at most two seconds, never the time asleep.
        Assert(!example.Finished && example.SecondsRemaining == 2398,
            "Back within half an hour of a mid-turn sleep, the turn carries on with the time it had left");
        for (int tick = 1801; tick <= 4197; tick++) example.Update(PlayerState.Playing, tick);
        Assert(!example.Finished, "The carried-on turn keeps counting down");
        example.Update(PlayerState.Playing, 4198);
        Assert(example.Finished, "Asleep 1:20 to 1:30, an hour's turn from 1:00 runs out at about 2:10");
        var remoteCutoff = new SessionCutoff();
        remoteCutoff.Start(1000, 3);
        Assert(remoteCutoff.Pending && !remoteCutoff.ShouldSleep(1002.9, true, false)
            && remoteCutoff.ShouldSleep(1003, true, false),
            "A remote stop gives a few seconds' notice before sleeping");
        byte[] parentKey = FamilyWire.RandomBytes(32);
        string stopProof = FamilyWire.Sign(parentKey, "SST1 STOP challenge");
        Assert(FamilyWire.Matches(stopProof, FamilyWire.Sign(parentKey, "SST1 STOP challenge"))
            && !FamilyWire.Matches(stopProof, FamilyWire.Sign(parentKey, "SST1 SET challenge 0"))
            && !FamilyWire.Matches(stopProof, FamilyWire.Sign(parentKey, "SST1 CHECK challenge")),
            "A stop proof cannot be replayed as a set-time or check proof");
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
                Corner = OverlayCorner.BottomLeft, Sounds = AlertSounds.AllReminders, MoveSound = true,
                SpeakReminders = true, ShowCountdown = false
            }.Save();
            var settings = new OverlayPreferences(settingsPath);
            Assert(settings.Corner == OverlayCorner.BottomLeft && settings.Sounds == AlertSounds.AllReminders
                && settings.MoveSound && settings.SpeakReminders && !settings.ShowCountdown,
                "Overlay preferences, including a permanently hidden countdown, must survive a restart");
            settings.Corner = OverlayCorner.TopRight;
            settings.Save();
            Assert(new OverlayPreferences(settingsPath).Corner == OverlayCorner.TopRight, "A second move must update the saved corner");
            File.WriteAllLines(settingsPath, new[] { "TopRight", "KeyMoments", "False", "False" });
            Assert(new OverlayPreferences(settingsPath).ShowCountdown,
                "An older preferences file without the countdown line keeps the countdown shown");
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

        var sessionNow = new DateTime(2026, 12, 24, 17, 0, 0);
        string sessionsShown = SessionLog.RenderSessions(
            "2026-12-24 16:02:00 Roblox state: Playing\n"
                + "2026-12-24 16:47:00 Roblox state: Home\n"
                + "2026-12-24 15:00:00 Free-language playback not counting: YouTube (he)\n"
                + "2026-12-24 15:20:00 Free-language playback stopped\n"
                + "2026-12-24 15:30:00 Bonus-language playback: YouTube (Spanish)\n"
                + "2026-12-24 15:40:00 Bonus-language playback: YouTube (Hebrew)\n"
                + "2026-12-24 15:50:00 Bonus-language playback stopped\n", sessionNow);
        Assert(sessionsShown.Contains("Today — Thu 24 Dec 2026")
                && sessionsShown.Contains("Roblox  16:02–16:47  ·  45 min")
                && sessionsShown.Contains("Counted 45 min")
                && sessionsShown.Contains(" · Hebrew 30 min · Spanish 10 min")
                && sessionsShown.Contains("YouTube  15:30–15:40  ·  10 min  ·  Spanish")
                && sessionsShown.IndexOf("Roblox  16:02") < sessionsShown.IndexOf("YouTube  15:00"),
            "Sessions view lists what was used, most recent first, with day totals");
        Assert(SessionLog.RenderSessions(
                "2026-12-24 16:30:00 Chrome playback: YouTube\n", sessionNow)
                .Contains("YouTube  16:30–now  ·  30 min so far"),
            "An ongoing session shows now and the elapsed time");
        string midnight = SessionLog.RenderSessions(
            "2026-12-23 23:30:00 Tracked app started: Roblox\n"
                + "2026-12-24 00:30:00 Tracked app stopped: Roblox\n", sessionNow);
        Assert(midnight.Contains("Roblox  00:00–00:30  ·  30 min  ·  continued from yesterday")
                && midnight.Contains("Yesterday — Wed 23 Dec 2026")
                && midnight.Contains("Roblox  23:30–00:00  ·  30 min"),
            "A session crossing midnight splits across the two days");
        Assert(SessionLog.RenderSessions(
                "2026-12-24 10:00:00 Roblox state: Playing\n"
                    + "2026-12-24 12:00:00 Timer started (version 1)\n", sessionNow)
                .Contains("end not recorded"),
            "A session whose end was never logged says so instead of inventing one");
        foreach (string ending in new[] { "Calling Windows sleep", "Windows going to sleep",
            "Windows shutting down", "Timer stopped", "Disabled until you turn it back on" })
            Assert(SessionLog.RenderSessions(
                    "2026-12-24 10:00:00 Roblox state: Playing\n"
                        + "2026-12-24 10:45:00 " + ending + "\n"
                        + "2026-12-24 16:00:00 Windows locked\n", sessionNow)
                    .Contains("Roblox  10:00–10:45  ·  45 min"),
                "A session ends at the moment of: " + ending);
        string behindLock = SessionLog.RenderSessions(
            "2026-12-24 10:00:00 Chrome playback: YouTube\n"
                + "2026-12-24 10:20:00 Windows locked\n"
                + "2026-12-24 10:30:00 Chrome playback stopped\n"
                + "2026-12-24 10:30:05 Chrome playback: YouTube\n"
                + "2026-12-24 12:00:00 Windows unlocked\n"
                + "2026-12-24 12:00:01 Chrome playback: YouTube\n"
                + "2026-12-24 12:10:00 Chrome playback stopped\n", sessionNow);
        Assert(behindLock.Contains("YouTube  10:00–10:20  ·  20 min")
                && behindLock.Contains("YouTube  12:00–12:10  ·  10 min")
                && behindLock.Contains("Counted 30 min"),
            "A video left playing behind the lock screen is not a session");
        using (var logForm = new Form { ClientSize = new Size(300, 200) })
        using (var logText = new TextBox { Multiline = true, WordWrap = false, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Both })
        {
            logForm.Controls.Add(logText);
            logForm.CreateControl();
            IntPtr created = logText.Handle;
            var numbered = new List<string>();
            for (int i = 0; i < 100; i++) numbered.Add("line " + i);
            TimerApp.SetLogText(logText, String.Join("\r\n", numbered.ToArray()));
            Assert(TimerApp.FirstVisibleLine(logText) == 0, "The log opens at the newest entry");
            TimerApp.ScrollLines(logText, 40);
            TimerApp.SetLogText(logText, "new 1\r\nnew 2\r\n" + String.Join("\r\n", numbered.ToArray()));
            Assert(TimerApp.FirstVisibleLine(logText) == 42,
                "New entries at the top leave a scrolled reader on the same lines");
        }
        Assert(SessionLog.RenderSessions(
                "2026-12-24 16:00:00 Roblox state: Playing\n"
                    + "2026-12-24 16:10:00 Chrome playback: YouTube\n"
                    + "2026-12-24 16:40:00 Chrome playback stopped\n"
                    + "2026-12-24 16:50:00 Roblox state: Home\n", sessionNow)
                .Contains("Counted 50 min"),
            "Overlapping counted activity counts once in the day total");
        string rawShown = SessionLog.RenderRaw(
            "10:00:00 undated old line\n2026-12-23 09:00:00 yesterday event\n"
                + "2026-12-24 16:02:00 today event\n");
        Assert(rawShown.StartsWith("Newest first.")
                && rawShown.IndexOf("today event") < rawShown.IndexOf("yesterday event")
                && rawShown.Contains("Earlier entries (no date was recorded"),
            "Raw log is newest first under date headings, undated lines last");
        Assert(SessionLog.RenderSessions("", sessionNow).Contains("No sessions recorded yet."),
            "Sessions view has a friendly empty state");
        Assert(UsageLog.Format(new DateTime(2026, 12, 23, 19, 48, 5), "Session started")
                == "2026-12-23 19:48:05 Session started",
            "Usage log lines carry the date and time");
        Assert(UsageLog.Format(new DateTime(2026, 12, 23), "one\ntwo").IndexOf('\n') < 0,
            "Usage log keeps one event per line");
        Assert(!UsageLog.ShouldRotate(0, (int)UsageLog.MaxBytes + 1)
                && UsageLog.ShouldRotate(UsageLog.MaxBytes, 1)
                && !UsageLog.ShouldRotate(100, 100),
            "Usage log rotates only past its size cap");
        var retained = UsageLog.WithinRetention(new[] {
                "2026-01-01 10:00:00 old", "2026-12-23 10:00:00 recent", "10:00:00 undated" },
            new DateTime(2026, 12, 23));
        Assert(retained.Count == 2 && retained[0].Contains("recent") && retained[1].Contains("undated"),
            "Usage log retention drops old dated lines and keeps undated ones");
        string usagePath = log + ".test-usage";
        try
        {
            UsageLog.Clear(usagePath);
            UsageLog.Append(usagePath, "first");
            Assert(UsageLog.ReadAll(usagePath).Contains(" first"), "Usage log appends and reads back");
            UsageLog.Clear(usagePath);
            Assert(UsageLog.ReadAll(usagePath) == "", "Usage log clears");
            File.WriteAllText(usagePath + ".1", "2026-01-01 10:00:00 old\n");
            File.WriteAllText(usagePath, "2026-01-02 10:00:00 old too\n2026-12-23 10:00:00 recent\n");
            UsageLog.TrimExpired(usagePath, new DateTime(2026, 12, 23));
            Assert(!File.Exists(usagePath + ".1") && UsageLog.ReadAll(usagePath) == "2026-12-23 10:00:00 recent" + Environment.NewLine,
                "Usage log drops expired lines from every file, even below the size cap");
        }
        finally { UsageLog.Clear(usagePath); }

        // The one-minute test runs on a one-off 60/60 schedule and restoring
        // the snapshot brings the previous turn back exactly.
        var testTimer = new SessionTimer(30, 300, 3600, 4200);
        testTimer.Update(PlayerState.Playing, 0);
        for (int second = 1; second <= 600; second++) testTimer.Update(PlayerState.Playing, second);
        var snapshot = new SessionState {
            Elapsed = testTimer.Elapsed, StopAt = testTimer.StopAt, Limit = testTimer.Limit, Playing = true
        };
        testTimer.ResetWithLimits(600, true, true, 60, 60);
        Assert(testTimer.SecondsRemaining == 60 && testTimer.BufferSeconds == 0,
            "The one-minute test is one minute with no buffer");
        for (int second = 601; second <= 660; second++) testTimer.Update(PlayerState.Playing, second);
        Assert(testTimer.Finished && testTimer.SleepRequested, "The test reaches its cutoff at one minute");
        testTimer.Restore(snapshot, 700);
        Assert(testTimer.Elapsed == snapshot.Elapsed
            && testTimer.SecondsRemaining == 3600 - (int)snapshot.Elapsed && !testTimer.Finished,
            "Restoring after the test brings the previous turn back");
        testTimer.Reset(700, false);
        Assert(testTimer.StopAt == 3600 && testTimer.Limit == 4200,
            "The test schedule does not change the configured defaults");

        Assert(TimerOverlay.IsClick(new Point(100, 100), new Point(104, 97))
            && !TimerOverlay.IsClick(new Point(100, 100), new Point(140, 100)),
            "A click on the countdown is told apart from a drag");

        Assert(WindowsStartup.ShouldEnableByDefault(false, false, false)
            && !WindowsStartup.ShouldEnableByDefault(true, false, false)
            && !WindowsStartup.ShouldEnableByDefault(false, true, false)
            && !WindowsStartup.ShouldEnableByDefault(false, false, true),
            "Start with Windows defaults on only for a genuinely new install");

        var status = new TimerStatus {
            SessionEnabled = true, SessionRemainingSeconds = 42 * 60 + 10,
            DailyRemainingSeconds = 65 * 60, BedtimeText = "Bedtime 22:00",
            BedtimePanelText = "Bedtime starts 22:00"
        };
        Assert(status.TrayText().Length <= 63 && status.TrayText().Contains("Session 43m left")
            && status.TrayText().Contains("Today 1h05m left") && status.TrayText().Contains("Bedtime 22:00"),
            "The tray tooltip shows session, daily and bedtime within its length limit: " + status.TrayText());
        Assert(status.PanelText().Contains("Session 42:10 left")
            && status.PanelText().Contains("Today 1:05:00 left")
            && status.PanelText().Contains("Bedtime starts 22:00"),
            "The panel status shows the same times as a clock: " + status.PanelText());
        var worst = new TimerStatus {
            TestMode = true, SessionEnabled = true, BufferRemainingSeconds = 23 * 3600,
            DailyRemainingSeconds = 23 * 3600, BedtimeText = "Bedtime 22:00"
        };
        Assert(worst.TrayText().Length <= 63, "Even the longest status fits the tray tooltip");
        Assert(new TimerStatus { Disabled = true, DisabledText = "Disabled until you turn it back on" }
                .PanelText() == "Disabled until you turn it back on"
            && new TimerStatus().PanelText() == "No limits are on.",
            "Disabled and no-limits statuses read plainly");
        Assert(status.PanelLines() == status.PanelText().Replace(" · ", "\n"),
            "The panel's Today section shows one status line per limit: " + status.PanelLines());
        Assert(String.Join(",", TimerApp.PanelSectionNames) == "Today,Limits,Family,This device",
            "The parent control panel has its four sections in order, Today first, and leaves alerts to their own window");
        Assert(TimerApp.PanelBuffer(0) == "no buffer" && TimerApp.PanelBuffer(1) == "1 minute buffer"
                && TimerApp.PanelBuffer(10) == "10 minutes buffer" && TimerApp.PanelMinutes(120) == "2 hours"
                && TimerApp.PanelMinutes(90) == "90 minutes",
            "Panel limit summaries name each buffer, including none");
        Assert(TimerApp.LimitsSummaryText(true, 60, 10, false, true)
                == "Session 60 + 10 min \u00b7 Daily off \u00b7 Bedtime on"
            && TimerApp.LimitsSummaryText(false, 60, 10, true, false)
                == "Session off \u00b7 Daily on \u00b7 Bedtime off"
            && TimerApp.DeviceSummaryText(0) == "Timer health OK \u00b7 Updates \u00b7 One-minute test"
            && TimerApp.DeviceSummaryText(2) == "2 to check \u00b7 Updates \u00b7 One-minute test",
            "Section summaries name the current values, matching Android's category rows");
        Assert(TimerApp.BreakNote().Contains(TimerApp.PanelMinutes((int)Math.Round(TimerApp.BreakSeconds / 60))),
            "The Limits note states the break length the timer uses: " + TimerApp.BreakNote());
        Assert(!TimerApp.NeedsPinPrompt(false, true) && TimerApp.NeedsPinPrompt(false, false)
                && !TimerApp.NeedsPinPrompt(true, false),
            "An open control panel covers every inner action, updates included; outside it the PIN is asked");

        Log(log, "PASSED: shared activity, configurable limits, manual extensions, warning schedules, grace, break, PIN, sleep request, overlay, preferences, session restore, one-minute test, status text, startup default, tamper checks, usage log, and parent panel sections.");
    }
}
