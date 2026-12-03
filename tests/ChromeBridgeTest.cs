using System;
using System.IO;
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
            Console.WriteLine("PASSED: native messaging, allowed sites, pause, and heartbeat expiry.");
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
