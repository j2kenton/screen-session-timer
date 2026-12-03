using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal static class OverlayUiTest
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var overlay = new TimerOverlay(OverlayCorner.TopRight))
            {
                overlay.Display(IntPtr.Zero, "Roblox  36:52", "In experience", false);
                Application.DoEvents();
                var buttons = overlay.Controls.OfType<Button>().ToDictionary(control => control.AccessibleName);
                Check(buttons.Count == 6, "Four arrow buttons and two window controls must be present.");
                var left = buttons["Move overlay left"].Bounds;
                var right = buttons["Move overlay right"].Bounds;
                var up = buttons["Move overlay up"].Bounds;
                var down = buttons["Move overlay down"].Bounds;
                Check(left.Top == 0 && left.Bottom == overlay.ClientSize.Height
                      && right.Top == 0 && right.Bottom == overlay.ClientSize.Height,
                    "The left and right buttons must fill the full height.");
                Check(up.Left == left.Right && up.Right == right.Left
                      && down.Left == left.Right && down.Right == right.Left,
                    "The vertical arrows must fit between the full-height side buttons.");
                Check(!buttons["Move overlay up"].Enabled && !buttons["Move overlay right"].Enabled
                      && buttons["Move overlay down"].Enabled && buttons["Move overlay left"].Enabled,
                    "Only left and down are available in the top-right corner.");
                var minimize = buttons["Hide until next warning"];
                var close = buttons["End turn (parent PIN)"];
                Check(minimize.Width >= 32 && minimize.Height >= 26 && close.Width >= 32,
                    "The two window controls should have generous click targets.");
                int hides = 0, ends = 0;
                overlay.HideRequested += delegate { hides++; };
                overlay.EndTurnRequested += delegate { ends++; };
                minimize.PerformClick();
                close.PerformClick();
                Check(hides == 1 && ends == 1, "Minimize and close should send distinct actions.");
                Save(overlay, args[0]);
                var area = Screen.PrimaryScreen.WorkingArea;
                var start = overlay.Location;
                buttons["Move overlay left"].PerformClick();
                Check(overlay.Location == start, "The slide must start from the visible location.");
                WaitForAnimation();
                Check(overlay.Location == OverlayPosition.Anchor(OverlayCorner.TopLeft, area, overlay.Size),
                    "The left arrow must slide to the top-left corner.");
                Check(buttons["Move overlay right"].Enabled && buttons["Move overlay down"].Enabled
                      && !buttons["Move overlay left"].Enabled && !buttons["Move overlay up"].Enabled,
                    "The available arrows must update after a move.");
                buttons["Move overlay down"].PerformClick();
                WaitForAnimation();
                Check(overlay.Location == OverlayPosition.Anchor(OverlayCorner.BottomLeft, area, overlay.Size),
                    "The down arrow must slide to the bottom-left corner.");
                overlay.Display(IntPtr.Zero, "Time’s up", "Computer will sleep in 10s", true, false);
                overlay.Pulse();
                Check(!minimize.Enabled && close.Enabled, "Final countdown keeps minimize disabled and leaves parent close available.");
                Save(overlay, args[1]);
            }
            Console.WriteLine("PASSED: arrow and window controls, enabled states, slides, hide/end actions, and warning render.");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }

    private static void Save(Control control, string path)
    {
        using (var image = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    private static void WaitForAnimation()
    {
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < 350)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(10);
        }
    }
}
