using System.Diagnostics;
using System.Net;
using PCLink.Server.Audio;
using PCLink.Server.Config;
using PCLink.Server.Control;
using PCLink.Server.Media;
using PCLink.Server.Net;

namespace PCLink.Server.UI;

/// <summary>Tray icon and menu. Owns the server lifetime and retries startup until the bind address exists.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);

    private readonly Settings _settings = Settings.LoadOrCreate();
    private readonly DeviceStore _devices = new(DeviceStore.DefaultPath);
    private readonly PairingWindow _pairing = new(TimeProvider.System);
    private readonly ControlServer _server;
    private readonly AudioStreamer _audio;
    private bool _audioStarted;
    private bool _streaming;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status = new() { Enabled = false };
    private readonly ToolStripMenuItem _devicesMenu = new("Paired devices");
    private readonly ToolStripMenuItem _disconnect = new("Disconnect") { Enabled = false };
    private readonly System.Windows.Forms.Timer _retry = new() { Interval = (int)RetryInterval.TotalMilliseconds };
    private readonly System.Windows.Forms.Control _ui = new();
    private PairingForm? _pairingForm;
    private string _listenText = "Starting…";
    private PairedDevice? _connected;

    public TrayApp()
    {
        _ui.CreateControl(); // handle for marshalling server events onto the UI thread
        _server = new ControlServer(_settings, _devices, _pairing, new MediaController());
        _audio = new AudioStreamer(new LoopbackSource(), _settings.AudioBitrate);
        _server.SessionChanged += session =>
        {
            _audio.SetSession(session?.AudioKey);
            _ui.BeginInvoke(() =>
            {
                _connected = session?.Device;
                _disconnect.Enabled = session is not null;
                UpdateStatus();
            });
        };
        _audio.StreamingChanged += streaming => _ui.BeginInvoke(() =>
        {
            _streaming = streaming;
            UpdateStatus();
        });

        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Pair new device…", null, (_, _) => ShowPairing());
        menu.Items.Add(_devicesMenu);
        menu.Items.Add(_disconnect);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open settings folder", null, (_, _) =>
            Process.Start(new ProcessStartInfo(AppData.Directory) { UseShellExecute = true }));
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => RebuildDevicesMenu();

        _icon = new NotifyIcon { Icon = SystemIcons.Application, ContextMenuStrip = menu, Visible = true };
        _icon.DoubleClick += (_, _) => ShowPairing();

        _retry.Tick += async (_, _) => await TryStartAsync();
        UpdateStatus();
        _ = TryStartAsync();
    }

    private async Task TryStartAsync()
    {
        _retry.Stop();
        var address = ResolveBindAddress();
        if (address is null)
        {
            _listenText = "Waiting for Tailscale…";
            UpdateStatus();
            _retry.Start();
            return;
        }

        try
        {
            if (!_audioStarted)
            {
                _audio.Start(address, _settings.AudioPort);
                _audioStarted = true;
            }
            await _server.StartAsync(address, _settings.ControlPort);
            _listenText = $"Listening on {address}:{_settings.ControlPort}";
        }
        catch (Exception ex)
        {
            _listenText = $"Cannot listen on {address}:{_settings.ControlPort}: {ex.Message}";
            _retry.Start();
        }
        UpdateStatus();
    }

    private IPAddress? ResolveBindAddress() =>
        _settings.BindAddress.Equals(Settings.TailscaleBinding, StringComparison.OrdinalIgnoreCase)
            ? TailscaleAddress.Find()
            : IPAddress.Parse(_settings.BindAddress);

    private void UpdateStatus()
    {
        var session = _connected is null ? "No device connected" : $"Connected: {_connected.Name}";
        var audio = _streaming ? "Streaming audio" : "Audio idle";
        _status.Text = $"{_listenText}\n{session}\n{audio}";
        // NotifyIcon tooltip is limited to 127 characters.
        var tip = $"PCLink — {session}";
        _icon.Text = tip.Length > 127 ? tip[..127] : tip;
    }

    private void ShowPairing()
    {
        if (_pairingForm is { IsDisposed: false })
        {
            _pairingForm.Activate();
            return;
        }
        _pairingForm = new PairingForm(_pairing, _devices);
        _pairingForm.Show();
    }

    private void RebuildDevicesMenu()
    {
        _devicesMenu.DropDownItems.Clear();
        var list = _devices.List();
        if (list.Count == 0)
        {
            _devicesMenu.DropDownItems.Add(new ToolStripMenuItem("None") { Enabled = false });
            return;
        }
        foreach (var device in list)
        {
            var item = new ToolStripMenuItem($"{device.Name} (paired {device.PairedAt.LocalDateTime:d})");
            item.DropDownItems.Add("Revoke access", null, (_, _) => ConfirmRevoke(device));
            _devicesMenu.DropDownItems.Add(item);
        }
    }

    private void ConfirmRevoke(PairedDevice device)
    {
        var answer = MessageBox.Show(
            $"Revoke access for \"{device.Name}\"? It will need to pair again.",
            "PCLink", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer == DialogResult.Yes) _devices.Revoke(device.DeviceId);
    }

    protected override void ExitThreadCore()
    {
        _retry.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _audio.Dispose();
        base.ExitThreadCore();
    }
}
