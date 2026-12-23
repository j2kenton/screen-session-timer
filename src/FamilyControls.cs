using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

internal static class FamilyControls
{
    public static DialogResult Configure(FamilyLink current, out FamilyLink selected)
    {
        FamilyLink result = current;
        using (var form = CreateForm("Family network", current == null ? 282 : 354))
        {
            TextBox code, passphrase;
            Button save;
            int buttonsAt = current == null ? 232 : 304;
            var status = Label(form, "", buttonsAt - 34);
            if (current != null)
            {
                Label(form, "Device name (leave blank to use the default)", 16);
                var name = Field(form, 43, current.DisplayName);
                name.Width = 292;
                name.MaxLength = 48;
                var rename = Button(form, "Rename", 324, 39, delegate {
                    try
                    {
                        var named = current.WithName(name.Text);
                        if (named.DisplayName == current.DisplayName) { form.DialogResult = DialogResult.Cancel; return; }
                        result = named;
                        form.DialogResult = DialogResult.OK;
                    }
                    catch (ArgumentException invalid) { MessageBox.Show(form, invalid.Message, "Family network"); }
                });
                name.KeyDown += delegate(object sender, KeyEventArgs key) {
                    if (key.KeyCode == Keys.Enter) { key.SuppressKeyPress = true; rename.PerformClick(); }
                };
                Label(form, "Family code", 84);
                code = Field(form, 111, current.Code);
                code.ReadOnly = true;
                Label(form, "Use the same family passphrase on all linked devices", 152);
                passphrase = Passphrase(form, 179);
                var devices = Button(form, "Family devices…", 262, 232, delegate { SetRemote(current); });
                devices.Width = 160;
                var leave = Button(form, "Leave family", 16, buttonsAt, delegate {
                    result = null;
                    form.DialogResult = DialogResult.OK;
                });
                leave.Width = 116;
                save = Button(form, "Update passphrase", 168, buttonsAt, null);
                save.Width = 146;
            }
            else
            {
                Label(form, "Family code (leave blank to create a new family)", 16);
                code = Field(form, 42, "");
                Label(form, "Family passphrase (use the same on every device)", 89);
                passphrase = Passphrase(form, 115);
                save = Button(form, "Link", 218, buttonsAt, null);
            }
            form.CancelButton = Button(form, "Close", 324, buttonsAt, delegate { form.DialogResult = DialogResult.Cancel; });
            form.AcceptButton = save;
            save.Click += delegate {
                string invitation = code.Text, secret = passphrase.Text;
                save.Enabled = false;
                status.Text = "Checking the family passphrase…";
                ThreadPool.QueueUserWorkItem(delegate {
                    FamilyLink candidate = null;
                    string check = "", error = null;
                    try
                    {
                        candidate = current == null ? FamilyLink.Create(invitation, secret) : current.WithPassphrase(secret);
                        if (current == null && !String.IsNullOrWhiteSpace(invitation)) check = FamilyNetwork.CheckNearby(candidate);
                    }
                    catch (ArgumentException invalid) { error = invalid.Message; }
                    catch (Exception) { error = "Could not prepare the family link. Try again."; }
                    Post(form, delegate {
                        save.Enabled = true;
                        status.Text = "";
                        if (error == null && check == "DENIED") error = "A linked device rejected this passphrase. Check the passphrase set on that device.";
                        if (error == null && check == "WAIT") error = "Wait a few seconds and try the passphrase again.";
                        if (error != null) { MessageBox.Show(form, error, "Family network"); return; }
                        if (check == "UNAVAILABLE" && MessageBox.Show(form,
                            "No linked device could confirm the passphrase. Save the link anyway?", "Family network",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        result = candidate;
                        form.DialogResult = DialogResult.OK;
                    });
                });
            };
            var choice = form.ShowDialog();
            selected = result;
            return choice;
        }
    }

    public static void SetRemote(FamilyLink link)
    {
        using (var form = CreateForm("Family devices", 379))
        using (var refresh = new System.Windows.Forms.Timer { Interval = 5000 })
        {
            form.ClientSize = new Size(540, form.ClientSize.Height);
            var count = Label(form, "Looking for linked devices…", 16);
            var devices = new ListView { Left = 16, Top = 42, Width = 508, Height = 164, View = View.Details,
                FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            devices.Columns.Add("Device", 254);
            devices.Columns.Add("Status", 140);
            devices.Columns.Add("Time left", 92);
            form.Controls.Add(devices);
            Label(form, "Minutes left in the current turn", 222);
            var minutes = new NumericUpDown { Left = 16, Top = 248, Width = 110, Minimum = 0, Maximum = 1440, Value = 15 };
            form.Controls.Add(minutes);
            var status = Label(form, "Select a device to change its remaining time, or stop it now.", 282);
            status.Width = 508;
            status.Height = 47;
            var stop = Button(form, "Stop now", 206, 331, null);
            stop.Width = 108;
            stop.AccessibleName = "Stop selected device now";
            stop.AccessibleDescription = "Sleep or lock the selected device immediately, ending its current turn";
            stop.Enabled = false;
            var set = Button(form, "Apply", 322, 331, null);
            set.Enabled = false;
            form.CancelButton = Button(form, "Close", 426, 331, delegate { form.Close(); });
            form.AcceptButton = set;
            bool sending = false;
            Func<FamilyDevice> selected = () => devices.SelectedItems.Count == 0 ? null : (FamilyDevice)devices.SelectedItems[0].Tag;
            Action enableApply = delegate {
                var device = selected();
                set.Enabled = !sending && device != null && device.Status.CanEdit;
                // Stopping is not limited to a current turn: an idle or
                // disabled device can still be slept or locked once.
                stop.Enabled = !sending && device != null;
            };
            devices.SelectedIndexChanged += delegate { enableApply(); };
            Action scan = delegate {
                refresh.Stop();
                ThreadPool.QueueUserWorkItem(delegate {
                    List<FamilyDevice> found;
                    try { found = FamilyNetwork.FindWithStatus(link); }
                    catch (Exception) { found = new List<FamilyDevice>(); }
                    Post(form, delegate {
                        var previous = selected();
                        var duplicateNames = new HashSet<string>(found.GroupBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                            .Where(group => group.Count() > 1).Select(group => group.Key), StringComparer.CurrentCultureIgnoreCase);
                        devices.BeginUpdate();
                        devices.Items.Clear();
                        foreach (var device in found)
                        {
                            string name = duplicateNames.Contains(device.Name) ? device.Name + " (" + device.Identity + ")" : device.Name;
                            var row = new ListViewItem(new[] { name, device.Status.Label, device.Status.TimeLeft }) { Tag = device };
                            if (device.Status.Active) row.BackColor = Color.FromArgb(222, 243, 235);
                            devices.Items.Add(row);
                            if (previous != null && previous.Identity == device.Identity) row.Selected = true;
                        }
                        devices.EndUpdate();
                        count.Text = found.Count == 0 ? "No linked devices found on this network."
                            : found.Count(device => device.Status.Active) + " of " + found.Count + " active";
                        enableApply();
                        refresh.Start();
                    });
                });
            };
            refresh.Tick += delegate { scan(); };
            form.Shown += delegate { scan(); };
            set.Click += delegate {
                var device = selected();
                if (device == null || !device.Status.CanEdit) return;
                var amount = (int)minutes.Value;
                sending = true;
                enableApply();
                status.Text = "Waiting for " + device.Name + "…";
                ThreadPool.QueueUserWorkItem(delegate {
                    string message;
                    try { message = Status(FamilyNetwork.Set(link, device, amount), false); }
                    catch (Exception) { message = Status("UNAVAILABLE", false); }
                    Post(form, delegate { status.Text = message; sending = false; enableApply(); });
                });
            };
            stop.Click += delegate {
                var device = selected();
                if (device == null) return;
                if (MessageBox.Show(form,
                    "Stop " + device.Name + " now?\n\nIt will sleep or lock in a few seconds. Its time remaining goes to zero, "
                    + "with no buffer, and a new turn can only start after a 30-minute break or when a parent starts one.",
                    "Stop device now", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                sending = true;
                enableApply();
                status.Text = "Waiting for " + device.Name + "…";
                ThreadPool.QueueUserWorkItem(delegate {
                    string message;
                    try { message = Status(FamilyNetwork.Stop(link, device), true); }
                    catch (Exception) { message = Status("UNAVAILABLE", true); }
                    Post(form, delegate { status.Text = message; sending = false; enableApply(); });
                });
            };
            form.ShowDialog();
        }
    }

    private static void Post(Form form, Action action)
    {
        try { if (!form.IsDisposed) form.BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    private static string Status(string reply, bool stopping)
    {
        switch (reply)
        {
            case "APPLIED": return stopping
                ? "Stopped. The device confirmed it is sleeping or locking now."
                : "Applied.";
            case "NO_TURN": return "This device has no current turn to edit.";
            case "BUSY": return "That device is in parent settings right now. Nothing was queued; try again in a moment.";
            case "DENIED": return "The saved family credentials differ. Set the same passphrase on both devices in Family network.";
            case "WAIT": return "Too many attempts. Try again shortly.";
            default: return "Device unavailable or needs an update. No confirmation received; nothing was queued.";
        }
    }

    private static Form CreateForm(string title, int height)
    {
        return new Form { Text = title, ClientSize = new Size(438, height),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            Font = new Font("Segoe UI", 10), TopMost = true, MaximizeBox = false, MinimizeBox = false };
    }

    private static Label Label(Form form, string text, int top)
    {
        var label = new Label { Text = text, Left = 16, Top = top, Width = 406, Height = 27 };
        form.Controls.Add(label);
        return label;
    }

    private static TextBox Field(Form form, int top, string text)
    {
        var box = new TextBox { Left = 16, Top = top, Width = 406, Text = text, MaxLength = 128 };
        form.Controls.Add(box);
        return box;
    }

    private static TextBox Passphrase(Form form, int top)
    {
        var box = Field(form, top, "");
        box.UseSystemPasswordChar = true;
        var show = new CheckBox { Left = 16, Top = top + 30, AutoSize = true, Text = "Show passphrase" };
        show.CheckedChanged += delegate { box.UseSystemPasswordChar = !show.Checked; };
        form.Controls.Add(show);
        return box;
    }

    private static Button Button(Form form, string text, int left, int top, Action pressed)
    {
        var button = new Button { Text = text, Left = left, Top = top, Width = 98, Height = 32 };
        if (pressed != null) button.Click += delegate { pressed(); };
        form.Controls.Add(button);
        return button;
    }
}
