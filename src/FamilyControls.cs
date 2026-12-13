using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

internal static class FamilyControls
{
    public static DialogResult Configure(FamilyLink current, out FamilyLink selected)
    {
        FamilyLink result = current;
        using (var form = CreateForm("Family network", 282))
        {
            TextBox code, passphrase;
            Button save;
            var status = Label(form, "", 198);
            if (current != null)
            {
                Label(form, "This device appears as Windows " + current.DeviceId + ".", 16);
                code = Field(form, 48, current.Code);
                code.ReadOnly = true;
                Label(form, "Set the passphrase this device accepts", 87);
                passphrase = Passphrase(form, 114);
                var leave = Button(form, "Leave family", 16, 232, delegate {
                    result = null;
                    form.DialogResult = DialogResult.OK;
                });
                leave.Width = 116;
                save = Button(form, "Update passphrase", 168, 232, null);
                save.Width = 146;
            }
            else
            {
                Label(form, "Family code (leave blank to create a new family)", 16);
                code = Field(form, 42, "");
                Label(form, "Family passphrase (use the same on every device)", 89);
                passphrase = Passphrase(form, 115);
                save = Button(form, "Link", 218, 232, null);
            }
            form.CancelButton = Button(form, "Close", 324, 232, delegate { form.DialogResult = DialogResult.Cancel; });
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
        using (var form = CreateForm("Set time remaining on another device", 343))
        {
            Label(form, "Family device", 16);
            var devices = new ComboBox { Left = 16, Top = 42, Width = 406, DropDownStyle = ComboBoxStyle.DropDownList };
            form.Controls.Add(devices);
            Label(form, "Minutes left in the current turn", 84);
            var minutes = new NumericUpDown { Left = 16, Top = 110, Width = 110, Minimum = 0, Maximum = 1440, Value = 15 };
            form.Controls.Add(minutes);
            Label(form, "Family passphrase", 148);
            var passphrase = Passphrase(form, 174);
            var status = Label(form, "Looking for linked devices…", 233);
            status.Height = 51;
            var set = Button(form, "Apply", 218, 295, null);
            set.Enabled = false;
            form.CancelButton = Button(form, "Close", 324, 295, delegate { form.Close(); });
            form.AcceptButton = set;
            form.Shown += delegate {
                ThreadPool.QueueUserWorkItem(delegate {
                    List<FamilyDevice> found;
                    try { found = FamilyNetwork.Find(link); }
                    catch (Exception) { found = new List<FamilyDevice>(); }
                    Post(form, delegate {
                        foreach (var device in found) devices.Items.Add(device);
                        if (devices.Items.Count > 0) devices.SelectedIndex = 0;
                        else status.Text = "No linked devices found on this network.";
                        set.Enabled = devices.Items.Count > 0;
                        if (set.Enabled) status.Text = "";
                    });
                });
            };
            set.Click += delegate {
                var device = (FamilyDevice)devices.SelectedItem;
                var amount = (int)minutes.Value;
                string secret = passphrase.Text;
                passphrase.Clear();
                set.Enabled = false;
                status.Text = "Waiting for " + device.Name + "…";
                ThreadPool.QueueUserWorkItem(delegate {
                    string message;
                    try { message = Status(FamilyNetwork.Set(link, device, amount, secret)); }
                    catch (ArgumentException error) { message = error.Message; }
                    catch (Exception) { message = Status("UNAVAILABLE"); }
                    Post(form, delegate { status.Text = message; set.Enabled = true; });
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

    private static string Status(string reply)
    {
        switch (reply)
        {
            case "APPLIED": return "Applied.";
            case "NO_TURN": return "This device has no current turn to edit.";
            case "DENIED": return "The receiving device rejected the passphrase. Check its Family network settings.";
            case "WAIT": return "Too many attempts. Try again shortly.";
            default: return "Device unavailable. No confirmation received.";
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
