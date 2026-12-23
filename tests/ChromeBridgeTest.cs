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
        try
        {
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
            var free = new HashSet<string> { "he" };
            Send(file, "{\"site\":\"youtube\",\"entries\":[{\"site\":\"youtube\",\"language\":\"he-IL\"}]}");
            var state = ChromePlayback.Read(folder, DateTime.UtcNow, free);
            Assert(state.Counted == "" && state.Free == "youtube" && state.FreeLanguage == "he",
                "Free-language playback does not count");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow, null).Counted == "youtube",
                "Same playback counts while free languages are off");
            Send(file, "{\"entries\":[{\"site\":\"youtube\",\"language\":\"he\"},{\"site\":\"netflix\",\"language\":\"\"}]}");
            Assert(ChromePlayback.Read(folder, DateTime.UtcNow, free).Counted == "netflix",
                "A counted video wins over a free-language one");
            Send(file, "{\"entries\":[]}");
            Assert(!File.Exists(file), "Clear when nothing is playing");
            Console.WriteLine("PASSED: native messaging, allowed sites, pause, heartbeat expiry, and free languages.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        finally { if (File.Exists(file)) File.Delete(file); }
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
