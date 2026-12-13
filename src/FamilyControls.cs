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
        using (var form = CreateForm("Family network", 238))
        {
            if (current != null)
            {
                Label(form, "This device appears as Windows " + current.DeviceId + ".", 16);
                Label(form, "Enter this code on another device to link it.", 52);
                Field(form, 80, current.Code).ReadOnly = true;
                var leave = Button(form, "Leave family", 16, 179, delegate {
                    result = null;
                    form.DialogResult = DialogResult.OK;
                });
                var close = Button(form, "Close", 324, 179, delegate { form.DialogResult = DialogResult.Cancel; });
                form.CancelButton = close;
                leave.Width = 132;
            }
            else
            {
                Label(form, "Family code (leave blank to create a new family)", 16);
                var code = Field(form, 42, "");
                Label(form, "Family passphrase (use the same on every device)", 89);
                var passphrase = Field(form, 115, "");
                passphrase.UseSystemPasswordChar = true;
                var link = Button(form, "Link", 218, 179, delegate {
                    try
                    {
                        result = FamilyLink.Create(code.Text, passphrase.Text);
                        form.DialogResult = DialogResult.OK;
                    }
                    catch (ArgumentException error) { MessageBox.Show(form, error.Message, "Family network"); }
                });
                form.AcceptButton = link;
                form.CancelButton = Button(form, "Cancel", 324, 179, delegate { form.DialogResult = DialogResult.Cancel; });
            }
            var choice = form.ShowDialog();
            selected = result;
            return choice;
        }
    }

    public static void SetRemote(FamilyLink link)
    {
        using (var form = CreateForm("Set time remaining on another device", 293))
        {
            Label(form, "Family device", 16);
            var devices = new ComboBox { Left = 16, Top = 42, Width = 406, DropDownStyle = ComboBoxStyle.DropDownList };
            form.Controls.Add(devices);
            Label(form, "Minutes left in the current turn", 84);
            var minutes = new NumericUpDown { Left = 16, Top = 110, Width = 110, Minimum = 0, Maximum = 1440, Value = 15 };
            form.Controls.Add(minutes);
            Label(form, "Family passphrase", 148);
            var passphrase = Field(form, 174, "");
            passphrase.UseSystemPasswordChar = true;
            var status = Label(form, "Looking for linked devices…", 211);
            var set = Button(form, "Apply", 218, 246, null);
            set.Enabled = false;
            form.CancelButton = Button(form, "Close", 324, 246, delegate { form.Close(); });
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
            case "DENIED": return "The family passphrase did not match.";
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

    private static Button Button(Form form, string text, int left, int top, Action pressed)
    {
        var button = new Button { Text = text, Left = left, Top = top, Width = 98, Height = 32 };
        if (pressed != null) button.Click += delegate { pressed(); };
        form.Controls.Add(button);
        return button;
    }
}
