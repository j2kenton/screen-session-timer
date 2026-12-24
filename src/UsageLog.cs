using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// The persistent per-device usage log. On Windows this is the existing
// events.log, upgraded in place: every line now carries the date as well as
// the time, and the file rotates so it cannot grow without bound. The log
// stays on this device; nothing is sent anywhere. Android keeps the same
// format in its own app storage (UsageLog.java).
//
// Retention: the current file plus three rotated ones, each at most
// MaxBytes, and lines older than RetentionDays are dropped when the log
// rotates. A parent can clear the whole log from the control panel.
internal static class UsageLog
{
    public const long MaxBytes = 512 * 1024;
    public const int RotatedFiles = 3;
    public const int RetentionDays = 90;

    private static readonly object Gate = new object();
    private static DateTime lastTrimDay = DateTime.MinValue;

    public static string Format(DateTime when, string message)
    {
        // One event per line: embedded newlines (stack traces) are flattened
        // so the viewer and the retention trim can treat lines as events.
        string flat = (message ?? "").Replace("\r\n", " | ").Replace('\n', ' ').Replace('\r', ' ');
        return when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + flat;
    }

    public static bool ShouldRotate(long currentBytes, int incomingBytes)
    {
        return currentBytes > 0 && currentBytes + incomingBytes > MaxBytes;
    }

    // Keep lines whose leading yyyy-MM-dd date is within retention. Lines
    // without a parseable date (written by older versions, time only) are
    // kept: dropping history we cannot date would lose it silently, and the
    // size cap still bounds the total.
    public static List<string> WithinRetention(IEnumerable<string> lines, DateTime today)
    {
        var kept = new List<string>();
        DateTime cutoff = today.Date.AddDays(-RetentionDays);
        foreach (string line in lines)
        {
            DateTime day;
            if (line != null && line.Length >= 10
                && DateTime.TryParseExact(line.Substring(0, 10), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out day)
                && day < cutoff)
                continue;
            kept.Add(line);
        }
        return kept;
    }

    public static void Append(string path, string message)
    {
        if (String.IsNullOrEmpty(path)) return;
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                // Enforce retention once a day, across every file, so a quiet
                // device that never reaches the size cap still drops old lines.
                DateTime today = DateTime.Now.Date;
                if (today != lastTrimDay) { lastTrimDay = today; TrimExpired(path, today); }
                string line = Format(DateTime.Now, message) + Environment.NewLine;
                var info = new FileInfo(path);
                if (info.Exists && ShouldRotate(info.Length, Encoding.UTF8.GetByteCount(line)))
                    Rotate(path);
                File.AppendAllText(path, line);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Drop lines older than RetentionDays from the current and rotated files.
    // A rotated file left with nothing is deleted. Append calls this under Gate.
    internal static void TrimExpired(string path, DateTime today)
    {
        for (int index = 0; index <= RotatedFiles; index++)
        {
            string file = index == 0 ? path : path + "." + index;
            try
            {
                if (!File.Exists(file)) continue;
                string[] lines = File.ReadAllLines(file);
                var kept = WithinRetention(lines, today);
                if (kept.Count == lines.Length) continue;
                if (kept.Count == 0 && index > 0) File.Delete(file);
                else File.WriteAllLines(file, kept.ToArray());
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Rotate(string path)
    {
        // Drop out-of-retention lines from the file being rotated, then shift
        // events.log.2 -> .3, .1 -> .2, current -> .1, deleting the oldest.
        try
        {
            var kept = WithinRetention(File.ReadAllLines(path), DateTime.Now);
            File.WriteAllLines(path, kept.ToArray());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        for (int index = RotatedFiles; index >= 1; index--)
        {
            string from = index == 1 ? path : path + "." + (index - 1);
            string to = path + "." + index;
            try
            {
                if (File.Exists(to)) File.Delete(to);
                if (File.Exists(from)) File.Move(from, to);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Oldest first, current file last: one chronological text for the viewer.
    public static string ReadAll(string path)
    {
        lock (Gate)
        {
            var text = new StringBuilder();
            for (int index = RotatedFiles; index >= 0; index--)
            {
                string file = index == 0 ? path : path + "." + index;
                try
                {
                    if (!File.Exists(file)) continue;
                    string content = File.ReadAllText(file);
                    text.Append(content);
                    if (content.Length > 0 && !content.EndsWith("\n")) text.AppendLine();
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return text.ToString();
        }
    }

    // Changes whenever the log does, without reading it.
    public static string Stamp(string path)
    {
        lock (Gate)
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length + ":" + info.LastWriteTimeUtc.Ticks : "";
        }
    }

    public static void Clear(string path)
    {
        lock (Gate)
        {
            for (int index = 0; index <= RotatedFiles; index++)
            {
                string file = index == 0 ? path : path + "." + index;
                try { if (File.Exists(file)) File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
