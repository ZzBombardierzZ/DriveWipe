using DriveWipe.Core;
using DriveWipe.Core.Disks;
using DriveWipe.Core.Smart;
using DriveWipe.Core.Wipe;

namespace DriveWipe.App;

/// <summary>Last chance: shows exactly which drive will be erased and requires typing its serial number.</summary>
sealed class ConfirmDialog : Form
{
    readonly string _expected;
    readonly TextBox _input = new() { Dock = DockStyle.Top, Font = new Font("Consolas", 12f) };
    readonly Button _ok = new() { Text = "Erase this drive", Enabled = false, AutoSize = true, BackColor = Color.Firebrick, ForeColor = Color.White, FlatStyle = FlatStyle.Flat };

    readonly bool _offscreen;
    protected override bool ShowWithoutActivation => _offscreen;

    public ConfirmDialog(DiskInfo d, SmartData? s, WipePlan plan, string serial, bool offscreen = false)
    {
        _expected = serial;
        _offscreen = offscreen;
        Text = "Confirm erase";
        StartPosition = FormStartPosition.CenterParent;
        if (offscreen)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new Point(30000, 30000);
        }
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(620, 400);
        Padding = new Padding(16);

        var warn = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 34,
            Text = "⚠  EVERYTHING on this drive will be permanently destroyed.",
            Font = new Font("Segoe UI", 12f, FontStyle.Bold),
            ForeColor = Color.Firebrick,
        };
        var details = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 170,
            Font = new Font("Consolas", 9.5f),
            Text =
                $"Disk:        {d.Number}\r\n" +
                $"Model:       {(s?.Model is { Length: > 0 } m ? m : d.Model)}\r\n" +
                $"Serial:      {serial}\r\n" +
                $"Capacity:    {Format.Bytes(d.SizeBytes)}\r\n" +
                $"Connection:  {d.BusLabel}{(s is { Available: true } && d.IsBridged ? " via " + s.BridgeDescription : "")}\r\n" +
                $"Volumes:     {(d.MountPoints.Count > 0 ? string.Join(", ", d.MountPoints) : "(none)")}\r\n\r\n" +
                $"Plan: {plan.Summary}",
        };
        var prompt = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 26,
            Text = $"Type the serial number  {serial}  to confirm:",
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
        };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 44, Padding = new Padding(0, 8, 0, 0) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        _ok.DialogResult = DialogResult.OK;
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_ok);

        _input.TextChanged += (_, _) =>
            _ok.Enabled = Format.NormalizeSerial(_input.Text) == Format.NormalizeSerial(_expected) && _expected.Length > 0;

        // Dock=Top stacks in reverse order of adding.
        Controls.Add(_input);
        Controls.Add(prompt);
        Controls.Add(details);
        Controls.Add(warn);
        Controls.Add(buttons);
        AcceptButton = _ok;
        CancelButton = cancel;
        Shown += (_, _) => _input.Focus();
    }
}
