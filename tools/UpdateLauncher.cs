using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

[assembly: AssemblyTitle("Update Screen Session Timer")]
[assembly: AssemblyProduct("Screen Session Timer")]

internal static class UpdateLauncher
{
    private static int Main()
    {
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
            var start = new ProcessStartInfo(powershell, "-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"") {
                UseShellExecute = false,
                WorkingDirectory = folder
            };
            // Let Windows PowerShell choose its own module paths if the launcher came from PowerShell 7.
            start.EnvironmentVariables.Remove("PSModulePath");
            start.EnvironmentVariables["SST_UPDATE_FOLDER"] = folder;
            start.EnvironmentVariables["SST_UPDATE_LAUNCHER_PID"] = Process.GetCurrentProcess().Id.ToString();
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
            if (!Console.IsInputRedirected) { Console.WriteLine("Press Enter to close."); Console.ReadLine(); }
            return 1;
        }
    }
}
