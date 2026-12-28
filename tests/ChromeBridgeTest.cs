using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

internal static class ChromeBridgeTest
{
    public static int Main(string[] args)
    {
        string folder = Path.Combine(args[0], "chrome-bridge-test");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "test.state");
        string heartbeat = ChromePlayback.HeartbeatPath(file);
        if (File.Exists(file)) File.Delete(file);
        if (File.Exists(heartbeat)) File.Delete(heartbeat);
        try
        {
            Assert(ChromePlayback.LastHeartbeat(folder, DateTime.UtcNow) == null,
                "No heartbeat before the extension reports in");
            Send(file, "{\"type\":\"heartbeat\"}");
            Assert(ChromePlayback.LastHeartbeat(folder, DateTime.UtcNow).HasValue && !File.Exists(file),
                "A heartbeat proves the extension is alive without claiming playback");
            Send(file, "{\"type\":\"something-else\"}");
            Assert(!File.Exists(file), "Ignore unknown message types");
            Send(file, "{\"site\":\"youtube-kids\"}");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow) == "youtube-kids", "Publish supported playback");
            Send(file, "{\"site\":\"meet\"}");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow) == "youtube-kids", "Ignore unfamiliar input");
            Send(file, "{\"site\":\"netflix\"}");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow) == "netflix", "Replace prior playback");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-5));
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow) == "", "Expire an abandoned heartbeat");
            Send(file, "{\"site\":\"\"}");
            Assert(!File.Exists(file), "Clear paused playback");
            var bonus = new HashSet<string> { "he", "es" };
            Send(file, "{\"site\":\"youtube\",\"entries\":[{\"site\":\"youtube\",\"language\":\"he-IL\"}]}");
            var state = ChromePlayback.Read(folder, DateTime.UtcNow, bonus);
            Assert(state.Counted == "" && state.Bonus.Count == 1 && state.Bonus["he"] == "youtube",
                "Bonus-language playback is reported with its language");
            Send(file, "{\"entries\":[{\"site\":\"youtube\",\"language\":\"he\"},{\"site\":\"netflix\",\"language\":\"es\"}]}");
            state = ChromePlayback.Read(folder, DateTime.UtcNow, bonus);
            Assert(state.Counted == "" && state.Bonus["he"] == "youtube" && state.Bonus["es"] == "netflix",
                "Two bonus languages playing at once are both reported");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow, null).Counted == "youtube",
                "Same playback counts while bonus languages are off");
            Send(file, "{\"entries\":[{\"site\":\"youtube\",\"language\":\"he\"},{\"site\":\"netflix\",\"language\":\"\"}]}");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow, bonus).Counted == "netflix",
                "A counted video wins over a bonus-language one");
            Send(file, "{\"entries\":[{\"site\":\"disney-plus\",\"language\":\"he\"}]}");
            state = ChromePlayback.Read(folder, DateTime.UtcNow, bonus);
            Assert(state.Counted == "" && state.Bonus["he"] == "disney-plus"
                && ChromePlayback.DisplayName("disney-plus") == "Disney+",
                "Bonus-language Disney+ playback does not count");
            Send(file, "{\"site\":\"twitch\"}");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow, bonus).Counted == "twitch"
                && ChromePlayback.DisplayName("prime-video") == "Prime Video"
                && ChromePlayback.DisplayName("twitch") == "Twitch",
                "Twitch and Prime Video are supported sites");
            Send(file, "{\"entries\":[]}");
            Assert(!File.Exists(file), "Clear when nothing is playing");
            Assert(ChromePlayback.LastHeartbeat(folder, DateTime.UtcNow).HasValue,
                "Stopping playback does not erase the extension heartbeat");
            File.SetLastWriteTimeUtc(heartbeat, DateTime.UtcNow.AddSeconds(-120));
            var last = ChromePlayback.LastHeartbeat(folder, DateTime.UtcNow);
            Assert(last.HasValue && (DateTime.UtcNow - last.Value).TotalSeconds > 90,
                "A stale heartbeat is visible as stale");
            File.SetLastWriteTimeUtc(heartbeat, DateTime.UtcNow.AddHours(1));
            Assert(ChromePlayback.LastHeartbeat(folder, DateTime.UtcNow) == null,
                "A heartbeat timestamp from the future is ignored");
            Console.WriteLine("PASSED: native messaging, allowed sites, pause, playback and heartbeat expiry, and bonus languages.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
            if (File.Exists(heartbeat)) File.Delete(heartbeat);
        }
    }

    private static void Send(string file, string message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        using (var input = new MemoryStream())
        {
            byte[] header = BitConverter.GetBytes(bytes.Length);
            input.Write(header, 0, header.Length);
            input.Write(bytes, 0, bytes.Length);
            input.Position = 0;
            Assert(ChromeTimerBridge.Receive(input, file) == 0, "Read valid Chrome framing");
        }
    }

    private static void Assert(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
