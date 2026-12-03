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
        try { return Receive(Console.OpenStandardInput(), output); }
        finally { Clear(output); Clear(output + ".tmp"); }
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
                object value;
                if (message == null || !message.TryGetValue("site", out value)) continue;
                string site = value as string;
                if (site == "") Clear(output);
                else if (ChromePlayback.IsSupported(site))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    string pending = output + ".tmp";
                    File.WriteAllText(pending, site);
                    if (File.Exists(output)) File.Replace(pending, output, null);
                    else File.Move(pending, output);
                }
            }
            catch (ArgumentException) { }
            catch (IOException) { }
        }
        return 0;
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
