using System;
using System.IO;

internal static class ChromePlayback
{
    public static string DirectoryPath(string appData) { return Path.Combine(appData, "chrome-playback"); }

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
}
