using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class ChromeSetup
{
    private const string Host = "com.roblox_session_timer.chrome";
    private const string Origin = "chrome-extension://hodnfpdhjggjdcpfghhjljpjgkkegoen/";
    private static readonly string Folder = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string Extension = Path.Combine(Folder, "chrome");
    private static readonly string Bridge = Path.Combine(Folder, "bin", "ChromeTimerBridge.exe");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--test-manifest")
        {
            WriteManifest(args[1]);
            return 0;
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var form = new Form())
        {
            form.Text = "Set Up Chrome for Screen Session Timer";
            form.Font = new Font("Segoe UI", 10);
            form.ClientSize = new Size(515, 220);
            form.StartPosition = FormStartPosition.CenterScreen;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.Controls.Add(new Label {
                Left = 18, Top = 14, Width = 480, Height = 45,
                Text = "Set up the local connection, then load the extension in the Chrome profile the kids use."
            });
            var path = new TextBox { Left = 18, Top = 64, Width = 479, Text = Extension, ReadOnly = true };
            path.AccessibleName = "Chrome extension folder";
            var setup = new Button { Left = 18, Top = 103, Width = 213, Height = 33, Text = "Register and open Chrome" };
            var copy = new Button { Left = 245, Top = 103, Width = 150, Height = 33, Text = "Copy folder path" };
            var status = new Label { Left = 18, Top = 151, Width = 479, Height = 58 };
            setup.Click += delegate {
                try
                {
                    string settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxTimerMvp");
                    Directory.CreateDirectory(settings);
                    string manifest = Path.Combine(settings, Host + ".json");
                    WriteManifest(manifest);
                    using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Google\Chrome\NativeMessagingHosts\" + Host))
                        key.SetValue("", manifest, RegistryValueKind.String);

                    bool opened = OpenChrome();
                    status.Text = (opened ? "" : "Open chrome://extensions. ")
                        + "Turn on Developer mode, choose Load unpacked, and select the folder above.";
                }
                catch (Exception error) { status.Text = error.Message; }
            };
            copy.Click += delegate {
                try { Clipboard.SetText(Extension); }
                catch (System.Runtime.InteropServices.ExternalException) { path.Focus(); path.SelectAll(); }
            };
            form.Controls.AddRange(new Control[] { path, setup, copy, status });
            form.AcceptButton = setup;
            Application.Run(form);
        }
        return 0;
    }

    private static void WriteManifest(string destination)
    {
        if (!File.Exists(Bridge) || !File.Exists(Path.Combine(Extension, "manifest.json")))
            throw new FileNotFoundException("Extract the full ZIP and run setup from the extracted folder.");
        var manifest = new {
            name = Host, description = "Connects Chrome playback to Screen Session Timer.",
            path = Bridge, type = "stdio", allowed_origins = new[] { Origin }
        };
        File.WriteAllText(destination, new JavaScriptSerializer().Serialize(manifest), new UTF8Encoding(false));
    }

    private static bool OpenChrome()
    {
        const string appPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using (var key = root.OpenSubKey(appPaths))
            {
                var chrome = key == null ? null : key.GetValue("") as string;
                if (StartChrome(chrome)) return true;
            }
        }
        foreach (string root in new[] {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        })
        {
            if (!String.IsNullOrEmpty(root) && StartChrome(Path.Combine(root, "Google", "Chrome", "Application", "chrome.exe")))
                return true;
        }
        return false;
    }

    private static bool StartChrome(string path)
    {
        if (!File.Exists(path)) return false;
        try { Process.Start(new ProcessStartInfo(path, "chrome://extensions") { UseShellExecute = false }); return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
