using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Text;
using System.Windows.Forms;

internal enum OverlayCorner { TopRight, TopLeft, BottomRight, BottomLeft }
internal enum Direction { Up, Down, Left, Right }
internal enum AlertSounds { Off, KeyMoments, AllReminders }
internal enum Reminder { None, TenMinutesLeft, FiveMinutesLeft, TimeUp, FiveMinutesOver, OneMinuteLeft, FinalCountdown }

internal sealed class OverlayPreferences
{
    private readonly string path;
    public OverlayCorner Corner = OverlayCorner.TopRight;
    public AlertSounds Sounds = AlertSounds.KeyMoments;
    public bool MoveSound;
    public bool SpeakReminders;
    // The parent's permanent "Show countdown over tracked apps" choice, as
    // on Android. Off hides the countdown entirely (warnings still sound);
    // the temporary hide/minimise is separate and only applies while on.
    public bool ShowCountdown = true;

    public OverlayPreferences(string path)
    {
        this.path = path;
        if (path == null || !File.Exists(path)) return;
        try
        {
            string[] values = File.ReadAllLines(path);
            OverlayCorner corner;
            AlertSounds sounds;
            bool move;
            if (values.Length > 0 && Enum.TryParse(values[0], out corner) && Enum.IsDefined(typeof(OverlayCorner), corner))
                Corner = corner;
            if (values.Length > 1 && Enum.TryParse(values[1], out sounds) && Enum.IsDefined(typeof(AlertSounds), sounds))
                Sounds = sounds;
            if (values.Length > 2 && Boolean.TryParse(values[2], out move)) MoveSound = move;
            if (values.Length > 3) Boolean.TryParse(values[3], out SpeakReminders);
            // Older files have no fifth line; the countdown was always shown,
            // and an unreadable line keeps it shown rather than hiding it.
            bool showCountdown;
            if (values.Length > 4 && Boolean.TryParse(values[4], out showCountdown))
                ShowCountdown = showCountdown;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Save()
    {
        if (path == null) return;
        try
        {
            string pending = path + ".tmp";
            File.WriteAllLines(pending, new[] { Corner.ToString(), Sounds.ToString(), MoveSound.ToString(),
                SpeakReminders.ToString(), ShowCountdown.ToString() });
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed class OverlayVisibility
{
    private double until;
    private bool untilWarning;
    public bool Hidden(double now) { return untilWarning || now < until; }
    public void HideUntilWarning() { until = 0; untilWarning = true; }
    public void HideForFiveMinutes(double now) { untilWarning = false; until = now + 300; }
    public void ShowNow() { untilWarning = false; until = 0; }
    public bool Show(double now, bool warningVisible, bool newWarning)
    {
        if (newWarning) untilWarning = false;
        return !untilWarning && (warningVisible || now >= until);
    }
}

internal static class OverlayPosition
{
    public static OverlayCorner Move(OverlayCorner corner, Direction direction)
    {
        bool left = IsLeft(corner);
        bool top = IsTop(corner);
        if (direction == Direction.Left) left = true;
        if (direction == Direction.Right) left = false;
        if (direction == Direction.Up) top = true;
        if (direction == Direction.Down) top = false;
        if (top) return left ? OverlayCorner.TopLeft : OverlayCorner.TopRight;
        return left ? OverlayCorner.BottomLeft : OverlayCorner.BottomRight;
    }

    public static Point Anchor(OverlayCorner corner, Rectangle area, Size size)
    {
        int xPadding = Math.Max(0, Math.Min(16, (area.Width - size.Width) / 2));
        int yPadding = Math.Max(0, Math.Min(16, (area.Height - size.Height) / 2));
        int x = IsLeft(corner) ? area.Left + xPadding : Math.Max(area.Left, area.Right - size.Width - xPadding);
        int y = IsTop(corner) ? area.Top + yPadding : Math.Max(area.Top, area.Bottom - size.Height - yPadding);
        return new Point(x, y);
    }

    public static Point Slide(Point from, Point to, double fraction)
    {
        double progress = Math.Max(0, Math.Min(1, fraction));
        double eased = 1 - Math.Pow(1 - progress, 3);
        return new Point((int)Math.Round(from.X + (to.X - (double)from.X) * eased),
                         (int)Math.Round(from.Y + (to.Y - (double)from.Y) * eased));
    }

    private static bool IsLeft(OverlayCorner corner) { return corner == OverlayCorner.TopLeft || corner == OverlayCorner.BottomLeft; }
    private static bool IsTop(OverlayCorner corner) { return corner == OverlayCorner.TopLeft || corner == OverlayCorner.TopRight; }
}

internal sealed class TimerOverlay : Form
{
    private const int Edge = 19;
    private const int DetailHeight = 32;
    private const double SlideSeconds = 0.18;
    private const double PulseSeconds = 0.42;
    private static readonly Color Surface = Color.FromArgb(25, 30, 39);
    private static readonly Color Accent = Color.FromArgb(255, 203, 112);
    private readonly Label title, detail;
    private readonly ToolTip tips = new ToolTip();
    private readonly Button minimize;
    private readonly Timer animation = new Timer { Interval = 16 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<Direction, ArrowButton> arrows = new Dictionary<Direction, ArrowButton>();
    private OverlayCorner corner;
    private Rectangle workArea;
    private Rectangle pulseArea;
    private readonly int twoLines;
    private Point slideFrom, target;
    private double slideStart = -1, pulseStart = -1;

    public event Action<OverlayCorner> Moved;
    public event Action HideRequested, EndTurnRequested, PanelRequested;

    // A press that ends near where it started is a click on the countdown
    // itself (open the parent panel); a press that travels is not, so it
    // can never be mistaken for the move arrows or a drag.
    internal static bool IsClick(Point down, Point up)
    {
        return Math.Abs(up.X - down.X) <= 6 && Math.Abs(up.Y - down.Y) <= 6;
    }

    private Point? pressAt;
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { var settings = base.CreateParams; settings.ExStyle |= 0x08000000; return settings; }
    }

    public TimerOverlay(OverlayCorner corner)
    {
        this.corner = corner;
        ClientSize = new Size(325, 108);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Surface;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        title = new Label {
            Bounds = new Rectangle(30, 25, 180, 25), Font = new Font("Segoe UI", 12, FontStyle.Bold), ForeColor = Color.White
        };
        detail = new Label {
            Bounds = new Rectangle(30, 54, 265, DetailHeight), Font = new Font("Segoe UI", 10), ForeColor = Color.FromArgb(211, 219, 231)
        };
        Controls.Add(title);
        Controls.Add(detail);
        detail.Text = "A\nA";
        twoLines = detail.GetPreferredSize(new Size(detail.Width, 0)).Height;
        detail.Text = "";
        // Clicking the countdown (not the arrows or window buttons, which
        // are separate controls) opens the parent control panel. The
        // overlay never takes activation, so this cannot steal the game's
        // keyboard focus; the PIN prompt is what gates the panel.
        AccessibleName = "Countdown. Click to open parent controls (parent PIN required)";
        foreach (Control surface in new Control[] { this, title, detail })
        {
            surface.Cursor = Cursors.Hand;
            surface.MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left)
                    pressAt = ((Control)sender).PointToScreen(e.Location);
            };
            surface.MouseUp += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left || !pressAt.HasValue) return;
                bool click = IsClick(pressAt.Value, ((Control)sender).PointToScreen(e.Location));
                pressAt = null;
                if (click && PanelRequested != null) PanelRequested();
            };
        }
        tips.SetToolTip(title, "Open parent controls (parent PIN required)");
        tips.SetToolTip(detail, "Open parent controls (parent PIN required)");
        minimize = AddWindowButton(222, false, "Hide until next warning", delegate { if (HideRequested != null) HideRequested(); });
        AddWindowButton(263, true, "End turn (parent PIN)", delegate { if (EndTurnRequested != null) EndTurnRequested(); });
        pulseArea = new Rectangle(Edge, Edge, ClientSize.Width - Edge * 2 - 1, ClientSize.Height - Edge * 2 - 1);
        AddArrow(Direction.Left, new Rectangle(0, 0, Edge, ClientSize.Height));
        AddArrow(Direction.Right, new Rectangle(ClientSize.Width - Edge, 0, Edge, ClientSize.Height));
        int horizontalWidth = ClientSize.Width - Edge * 2;
        AddArrow(Direction.Up, new Rectangle(Edge, 0, horizontalWidth, Edge));
        AddArrow(Direction.Down, new Rectangle(Edge, ClientSize.Height - Edge, horizontalWidth, Edge));
        UpdateArrows();
        animation.Tick += delegate { Animate(); };
    }

    private Button AddWindowButton(int left, bool isClose, string name, Action pressed)
    {
        var button = new WindowButton(isClose) {
            Bounds = new Rectangle(left, 23, 38, 28), AccessibleName = name, Cursor = Cursors.Default
        };
        tips.SetToolTip(button, name);
        button.Click += delegate { pressed(); };
        Controls.Add(button);
        return button;
    }

    private void AddArrow(Direction direction, Rectangle bounds)
    {
        var arrow = new ArrowButton(direction) { Bounds = bounds, Cursor = Cursors.Default };
        tips.SetToolTip(arrow, arrow.AccessibleName);
        arrow.Click += delegate {
            OverlayCorner next = OverlayPosition.Move(corner, direction);
            if (next == corner) return;
            corner = next;
            UpdateArrows();
            MoveTo(OverlayPosition.Anchor(corner, workArea, Size), true);
            if (Moved != null) Moved(corner);
        };
        arrows.Add(direction, arrow);
        Controls.Add(arrow);
    }

    private void UpdateArrows()
    {
        foreach (var pair in arrows)
            pair.Value.Enabled = OverlayPosition.Move(corner, pair.Key) != corner;
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0021)
        {
            message.Result = new IntPtr(3);
            return;
        }
        base.WndProc(ref message);
    }

    public void Display(IntPtr window, string heading, string text, bool alert, bool canHide = true)
    {
        var area = (window == IntPtr.Zero ? Screen.PrimaryScreen : Screen.FromHandle(window)).WorkingArea;
        detail.Text = text;
        bool resized = FitText();
        Point anchor = OverlayPosition.Anchor(corner, area, Size);
        if (!Visible || area != workArea || resized)
        {
            workArea = area;
            MoveTo(anchor, false);
        }
        title.Text = heading;
        title.ForeColor = alert ? Accent : Color.White;
        minimize.Enabled = canHide;
        if (!Visible) Show();
    }

    // The countdown has room for two lines. A longer message, such as a
    // warning that also names the bonus languages, makes it taller while it shows.
    private bool FitText()
    {
        int needed = detail.GetPreferredSize(new Size(detail.Width, 0)).Height;
        int height = needed <= twoLines ? DetailHeight : needed + 4;
        int change = height - detail.Height;
        if (change == 0) return false;
        detail.Height = height;
        ClientSize = new Size(ClientSize.Width, ClientSize.Height + change);
        arrows[Direction.Left].Height += change;
        arrows[Direction.Right].Height += change;
        arrows[Direction.Down].Top += change;
        pulseArea.Height += change;
        Invalidate();
        return true;
    }

    public void Pulse()
    {
        pulseStart = clock.Elapsed.TotalSeconds;
        Invalidate(pulseArea);
        animation.Start();
    }

    private void MoveTo(Point point, bool slide)
    {
        target = point;
        if (slide && Visible && Location != target)
        {
            slideFrom = Location;
            slideStart = clock.Elapsed.TotalSeconds;
            animation.Start();
        }
        else
        {
            slideStart = -1;
            if (Location != target) Location = target;
        }
    }

    private void Animate()
    {
        double now = clock.Elapsed.TotalSeconds;
        if (slideStart >= 0)
        {
            double fraction = (now - slideStart) / SlideSeconds;
            Location = OverlayPosition.Slide(slideFrom, target, fraction);
            if (fraction >= 1) slideStart = -1;
        }
        if (pulseStart >= 0)
        {
            if (now - pulseStart >= PulseSeconds) pulseStart = -1;
            Invalidate(pulseArea);
        }
        if (slideStart < 0 && pulseStart < 0) animation.Stop();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        double fraction = pulseStart >= 0 ? (clock.Elapsed.TotalSeconds - pulseStart) / PulseSeconds : 1;
        int alpha = Math.Max(0, (int)(190 * (1 - fraction)));
        if (alpha > 0)
            using (var pen = new Pen(Color.FromArgb(alpha, Accent), 2))
                e.Graphics.DrawRectangle(pen, Rectangle.Inflate(pulseArea, -1, -1));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            animation.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }

    // The buttons stay in the tab order and paint a focus rectangle, and
    // Enter/Space press them as usual if focus ever reaches them. The
    // overlay itself still never activates (WS_EX_NOACTIVATE above), so it
    // cannot take the keyboard away from a game; the tray menu and parent
    // panel remain the keyboard route to these actions.
    private static void PaintFocus(Graphics graphics, int width, int height, bool focused)
    {
        if (focused)
            ControlPaint.DrawFocusRectangle(graphics, new Rectangle(1, 1, width - 2, height - 2),
                Color.White, Surface);
    }

    private sealed class WindowButton : Button
    {
        private readonly bool isClose;
        private bool hovered;

        public WindowButton(bool isClose)
        {
            this.isClose = isClose;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(hovered && Enabled
                ? (isClose ? Color.FromArgb(123, 52, 61) : Color.FromArgb(63, 79, 103))
                : Color.FromArgb(36, 45, 59));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float x = Width / 2f, y = Height / 2f;
            using (var pen = new Pen(Enabled ? Color.FromArgb(228, 237, 250) : Color.FromArgb(108, 120, 140), 2))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (isClose)
                {
                    e.Graphics.DrawLine(pen, x - 5, y - 5, x + 5, y + 5);
                    e.Graphics.DrawLine(pen, x - 5, y + 5, x + 5, y - 5);
                }
                else e.Graphics.DrawLine(pen, x - 6, y + 3, x + 6, y + 3);
            }
            PaintFocus(e.Graphics, Width, Height, Focused);
        }
    }

    private sealed class ArrowButton : Button
    {
        private readonly Direction direction;
        private bool hovered;

        public ArrowButton(Direction direction)
        {
            this.direction = direction;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            AccessibleName = "Move overlay " + direction.ToString().ToLowerInvariant();
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool side = direction == Direction.Left || direction == Direction.Right;
            Color surface = side ? Color.FromArgb(39, 49, 64) : Color.FromArgb(34, 42, 55);
            e.Graphics.Clear(Enabled && hovered ? Color.FromArgb(66, 83, 108) : surface);
            var center = new Point(Width / 2, Height / 2);
            int x = direction == Direction.Left ? -1 : direction == Direction.Right ? 1 : 0;
            int y = direction == Direction.Up ? -1 : direction == Direction.Down ? 1 : 0;
            Point[] points = {
                new Point(center.X + x * 4, center.Y + y * 4),
                new Point(center.X - x * 3 - y * 4, center.Y - y * 3 + x * 4),
                new Point(center.X - x * 3 + y * 4, center.Y - y * 3 - x * 4)
            };
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Enabled ? Color.FromArgb(216, 229, 250) : Color.FromArgb(98, 111, 132)))
                e.Graphics.FillPolygon(brush, points);
            PaintFocus(e.Graphics, Width, Height, Focused);
        }
    }
}

internal sealed class TimerSounds : IDisposable
{
    private readonly SoundPlayer click = MakeTone(0.065, 480);
    private readonly SoundPlayer reminder = MakeTone(0.13, 530);
    private readonly SoundPlayer timeUp = MakeTone(0.12, 530, 660);
    private readonly SoundPlayer final = MakeTone(0.14, 660, 530);

    public static bool ShouldPlay(AlertSounds setting, Reminder alert)
    {
        if (alert == Reminder.None) return false;
        return setting == AlertSounds.AllReminders
            || (setting == AlertSounds.KeyMoments && (alert == Reminder.TimeUp || alert == Reminder.FinalCountdown));
    }

    public void Click() { Play(click); }

    public void Alert(AlertSounds setting, Reminder alert)
    {
        if (!ShouldPlay(setting, alert)) return;
        Play(alert == Reminder.TimeUp ? timeUp : alert == Reminder.FinalCountdown ? final : reminder);
    }

    private static void Play(SoundPlayer player)
    {
        try { player.Play(); }
        catch (InvalidOperationException) { }
        catch (TimeoutException) { }
    }

    private static SoundPlayer MakeTone(double seconds, params double[] frequencies)
    {
        const int sampleRate = 16000;
        int samplesPerNote = (int)(sampleRate * seconds);
        int size = samplesPerNote * frequencies.Length * 2;
        var stream = new MemoryStream(44 + size);
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + size);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(size);
            foreach (double frequency in frequencies)
                for (int i = 0; i < samplesPerNote; i++)
                {
                    double phase = (double)i / samplesPerNote;
                    double envelope = Math.Min(1, phase * 12) * Math.Pow(1 - phase, 2);
                    writer.Write((short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * envelope * 3200));
                }
        }
        stream.Position = 0;
        return new SoundPlayer(stream);
    }

    public void Dispose()
    {
        foreach (SoundPlayer player in new[] { click, reminder, timeUp, final })
        {
            player.Stop();
            player.Stream.Dispose();
            player.Dispose();
        }
    }
}
