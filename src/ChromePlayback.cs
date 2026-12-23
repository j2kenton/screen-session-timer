using System;
using System.IO;

internal static class ChromePlayback
{
    public static string DirectoryPath(string appData) { return Path.Combine(appData, "chrome-playback"); }

    // The bridge publishes playback in "<pid>.state" and extension heartbeats
    // in the sibling "<pid>.heartbeat", so the two never overwrite each other.
    public static string HeartbeatPath(string statePath) { return Path.ChangeExtension(statePath, ".heartbeat"); }

    public static bool IsSupported(string site)
    {
        return site == "youtube" || site == "youtube-kids" || site == "netflix";
    }

    public static string DisplayName(string site)
    {
        if (site == "youtube") return "YouTube";
        if (site == "youtube-kids") return "YouTube Kids";
        return "Netflix";
    }

    public static string Read(string directory, DateTime utcNow)
    {
        if (!Directory.Exists(directory)) return "";
        try
        {
            foreach (var path in Directory.GetFiles(directory, "*.state"))
            {
                try
                {
                    TimeSpan age = utcNow - File.GetLastWriteTimeUtc(path);
                    if (age.TotalSeconds < -1 || age.TotalSeconds > 3.5) continue;
                    string site = File.ReadAllText(path);
                    if (IsSupported(site)) return site;
                }
                catch (IOException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "";
    }

    // When the extension last proved it is alive, whether or not a video is
    // playing. Null means no heartbeat has ever been seen in this folder.
    public static DateTime? LastHeartbeat(string directory, DateTime utcNow)
    {
        if (!Directory.Exists(directory)) return null;
        DateTime? latest = null;
        try
        {
            foreach (var path in Directory.GetFiles(directory, "*.heartbeat"))
            {
                try
                {
                    DateTime written = File.GetLastWriteTimeUtc(path);
                    // Ignore timestamps from the future: a clock set backwards
                    // must not make a dead extension look alive.
                    if ((written - utcNow).TotalSeconds > 5) continue;
                    if (!latest.HasValue || written > latest.Value) latest = written;
                }
                catch (IOException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return latest;
    }
}
