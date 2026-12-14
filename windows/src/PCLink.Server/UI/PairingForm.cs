using PCLink.Server.Control;

namespace PCLink.Server.UI;

/// <summary>Shows the pairing code. Closing the form cancels pairing.</summary>
internal sealed class PairingForm : Form
{
    private readonly PairingWindow _pairing;
    private readonly DeviceStore _devices;
    private readonly System.Windows.Forms.Timer _expiry = new();

    public PairingForm(PairingWindow pairing, DeviceStore devices)
    {
        _pairing = pairing;
        _devices = devices;

        Text = "Pair iPhone";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(320, 150);
        BackColor = Color.FromArgb(24, 24, 24);
        ForeColor = Color.Gainsboro;
        TopMost = true;

        var code = new Label
        {
            Text = FormatCode(pairing.Open()),
            Font = new Font("Consolas", 32, FontStyle.Bold),
            ForeColor = Color.White,
            TextAlign = ContentAlignment.MiddleCenter,
            Dock = DockStyle.Top,
            Height = 80,
        };
        var hint = new Label
        {
            Text = $"Enter this code in the iPhone app.\nExpires in {PairingWindow.Lifetime.TotalMinutes:0} minutes.",
            TextAlign = ContentAlignment.TopCenter,
            Dock = DockStyle.Fill,
        };
        Controls.Add(hint);
        Controls.Add(code);

        _expiry.Interval = (int)PairingWindow.Lifetime.TotalMilliseconds;
        _expiry.Tick += (_, _) => Close();
        _expiry.Start();
        _devices.DeviceAdded += OnDeviceAdded;
    }

    private static string FormatCode(string code) => $"{code[..3]} {code[3..]}";

    private void OnDeviceAdded(PairedDevice device) => BeginInvoke(Close);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _devices.DeviceAdded -= OnDeviceAdded;
        _pairing.Close();
        _expiry.Dispose();
        base.OnFormClosed(e);
    }
}
