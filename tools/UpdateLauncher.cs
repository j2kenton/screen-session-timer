using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

[assembly: AssemblyTitle("Update Screen Session Timer")]
[assembly: AssemblyProduct("Screen Session Timer")]

internal static class UpdateLauncher
{
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private static int Main(string[] args)
    {
        string token = args.Length == 2 && args[0] == "--automatic" && Regex.IsMatch(args[1], "^[a-f0-9]{32}$") ? args[1] : null;
        if (args.Length != 0 && token == null) return 1;
        string temporary = Path.Combine(Path.GetTempPath(), "ScreenSessionTimer-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temporary);
            string script = Path.Combine(temporary, "RunUpdate.ps1");
            using (Stream resource = typeof(UpdateLauncher).Assembly.GetManifestResourceStream("ScreenSessionTimer.RunUpdate.ps1"))
            using (Stream target = File.Create(script))
                resource.CopyTo(target);

            string folder = Path.GetDirectoryName(typeof(UpdateLauncher).Assembly.Location);
            string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            string arguments = "-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"";
            if (token != null) arguments += " -AutomaticToken " + token;
            var start = new ProcessStartInfo(powershell, arguments) {
                UseShellExecute = false,
                WorkingDirectory = folder,
                CreateNoWindow = token != null
            };
            // Let Windows PowerShell choose its own module paths if the launcher came from PowerShell 7.
            start.EnvironmentVariables.Remove("PSModulePath");
            start.EnvironmentVariables["SST_UPDATE_FOLDER"] = folder;
            start.EnvironmentVariables["SST_UPDATE_LAUNCHER_PID"] = Process.GetCurrentProcess().Id.ToString();
            if (token == null) AllowTimerToActivate(folder);
            using (Process.Start(start)) { }
            return 0;
        }
        catch (Exception error)
        {
            string script = Path.Combine(temporary, "RunUpdate.ps1");
            try { File.Delete(script); if (Directory.Exists(temporary)) Directory.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Console.Error.WriteLine(error.Message);
            if (token == null && !Console.IsInputRedirected) { Console.WriteLine("Press Enter to close."); Console.ReadLine(); }
            return 1;
        }
    }

    private static void AllowTimerToActivate(string folder)
    {
        string application = Path.Combine(folder, "Screen Session Timer.exe");
        int session;
        using (var current = Process.GetCurrentProcess()) session = current.SessionId;
        foreach (var timer in Process.GetProcessesByName("Screen Session Timer"))
        {
            using (timer)
            {
                try
                {
                    if (timer.SessionId == session && String.Equals(timer.MainModule.FileName, application, StringComparison.OrdinalIgnoreCase))
                        AllowSetForegroundWindow(timer.Id);
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
    }
}
