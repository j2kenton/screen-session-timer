using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal static class ChromeTimerBridge
{
    private const string ExtensionOrigin = "chrome-extension://hodnfpdhjggjdcpfghhjljpjgkkegoen/";

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] != ExtensionOrigin) return 1;
        string directory = ChromePlayback.DirectoryPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxTimerMvp"));
        string output = Path.Combine(directory, Process.GetCurrentProcess().Id + ".state");
        string heartbeat = ChromePlayback.HeartbeatPath(output);
        try { return Receive(Console.OpenStandardInput(), output); }
        finally { Clear(output); Clear(output + ".tmp"); Clear(heartbeat); Clear(heartbeat + ".tmp"); }
    }

    internal static int Receive(Stream input, string output)
    {
        var json = new JavaScriptSerializer();
        var header = new byte[4];
        while (ReadFully(input, header))
        {
            int length = BitConverter.ToInt32(header, 0);
            if (length <= 0 || length > 1024) return 1;
            var bytes = new byte[length];
            if (!ReadFully(input, bytes)) return 1;

            try
            {
                var message = json.DeserializeObject(Encoding.UTF8.GetString(bytes)) as Dictionary<string, object>;
                if (message == null) continue;
                var lines = new List<string>();
                object value;
                // {"type":"heartbeat"} proves the extension is alive even when
                // nothing is playing; it neither starts nor clears playback.
                if (message.TryGetValue("type", out value) && (value as string) == "heartbeat")
                {
                    Publish(ChromePlayback.HeartbeatPath(output), "heartbeat");
                    continue;
                }
                // JavaScriptSerializer returns JSON arrays as object[], so accept any list.
                if (message.TryGetValue("entries", out value) && value is System.Collections.IList)
                {
                    foreach (object item in (System.Collections.IList)value)
                    {
                        var entry = item as Dictionary<string, object>;
                        object siteValue, languageValue;
                        if (entry == null || !entry.TryGetValue("site", out siteValue)) continue;
                        string entrySite = siteValue as string;
                        if (!ChromePlayback.IsSupported(entrySite)) continue;
                        string language = entry.TryGetValue("language", out languageValue)
                            ? ChromePlayback.NormalizeLanguage(languageValue as string) : "";
                        lines.Add(language == "" ? entrySite : entrySite + "|" + language);
                    }
                }
                else if (message.TryGetValue("site", out value))
                {
                    // Older extensions send one site; "" means stopped, and an
                    // unfamiliar site is ignored rather than clearing playback.
                    string site = value as string;
                    if (ChromePlayback.IsSupported(site)) lines.Add(site);
                    else if (site != "") continue;
                }
                else continue;
                if (lines.Count == 0) Clear(output);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    string pending = output + ".tmp";
                    File.WriteAllLines(pending, lines.ToArray());
                    if (File.Exists(output)) File.Replace(pending, output, null);
                    else File.Move(pending, output);
                }
            }
            catch (ArgumentException) { }
            catch (IOException) { }
        }
        return 0;
    }

    private static void Publish(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string pending = path + ".tmp";
        File.WriteAllText(pending, content);
        if (File.Exists(path)) File.Replace(pending, path, null);
        else File.Move(pending, path);
    }

    private static bool ReadFully(Stream stream, byte[] buffer)
    {
        int count = 0;
        while (count < buffer.Length)
        {
            int read = stream.Read(buffer, count, buffer.Length - count);
            if (read == 0) return false;
            count += read;
        }
        return true;
    }

    private static void Clear(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
