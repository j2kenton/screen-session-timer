using System;
using System.Collections.Generic;
using System.IO;

internal sealed class ChromePlaybackState
{
    // A playing site that counts against the timer ("" when none).
    public string Counted = "";
    // A playing site in a parent-chosen free language ("" when none).
    // Only set when nothing counted is playing.
    public string Free = "";
    public string FreeLanguage = "";
}

internal static class ChromePlayback
{
    public static string DirectoryPath(string appData) { return Path.Combine(appData, "chrome-playback"); }

    // The bridge publishes playback in "<pid>.state" and extension heartbeats
    // in the sibling "<pid>.heartbeat", so the two never overwrite each other.
    public static string HeartbeatPath(string statePath) { return Path.ChangeExtension(statePath, ".heartbeat"); }

    public static bool IsSupported(string site)
    {
        return site == "youtube" || site == "youtube-kids" || site == "netflix"
            || site == "disney-plus" || site == "prime-video" || site == "twitch";
    }

    public static string DisplayName(string site)
    {
        if (site == "youtube") return "YouTube";
        if (site == "youtube-kids") return "YouTube Kids";
        if (site == "disney-plus") return "Disney+";
        if (site == "prime-video") return "Prime Video";
        if (site == "twitch") return "Twitch";
        return "Netflix";
    }

    // Primary subtag only ("he-IL" -> "he"); legacy Hebrew code "iw" -> "he".
    public static string NormalizeLanguage(string tag)
    {
        if (String.IsNullOrWhiteSpace(tag)) return "";
        string primary = tag.Trim().ToLowerInvariant().Split('-', '_')[0];
        if (primary.Length < 2 || primary.Length > 3) return "";
        foreach (char c in primary) if (c < 'a' || c > 'z') return "";
        return primary == "iw" ? "he" : primary;
    }

    public static bool IsFreeLanguage(string language, ICollection<string> freeLanguages)
    {
        string normalized = NormalizeLanguage(language);
        return normalized != "" && freeLanguages != null && freeLanguages.Contains(normalized);
    }

    public static string Read(string directory, DateTime utcNow)
    {
        return Read(directory, utcNow, null).Counted;
    }

    // State files hold one "site" or "site|language" line per playing frame.
    // Playback in a free language is reported separately and does not count;
    // unknown language always counts. Any counted playback wins over free.
    public static ChromePlaybackState Read(string directory, DateTime utcNow, ICollection<string> freeLanguages)
    {
        var state = new ChromePlaybackState();
        if (!Directory.Exists(directory)) return state;
        try
        {
            foreach (var path in Directory.GetFiles(directory, "*.state"))
            {
                try
                {
                    TimeSpan age = utcNow - File.GetLastWriteTimeUtc(path);
                    if (age.TotalSeconds < -1 || age.TotalSeconds > 3.5) continue;
                    foreach (string line in File.ReadAllLines(path))
                    {
                        string[] fields = line.Trim().Split('|');
                        string site = fields[0];
                        if (!IsSupported(site)) continue;
                        string language = fields.Length > 1 ? NormalizeLanguage(fields[1]) : "";
                        if (IsFreeLanguage(language, freeLanguages))
                        {
                            if (state.Free == "") { state.Free = site; state.FreeLanguage = language; }
                        }
                        else return new ChromePlaybackState { Counted = site };
                    }
                }
                catch (IOException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return state;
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
