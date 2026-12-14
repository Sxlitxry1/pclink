using System.Buffers.Text;
using System.Security.Cryptography;
using PCLink.Server.Config;

namespace PCLink.Server.Control;

public sealed record PairedDevice(string DeviceId, string Name, string TokenHash, DateTimeOffset PairedAt);

/// <summary>
/// Paired phones. Stores only SHA-256 of each device token, so a copy of the file
/// cannot be used to connect.
/// </summary>
public sealed class DeviceStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private List<PairedDevice> _devices;

    public event Action<PairedDevice>? DeviceAdded;
    public event Action<PairedDevice>? DeviceRevoked;

    public DeviceStore(string path)
    {
        _path = path;
        _devices = AppData.Load<List<PairedDevice>>(path);
    }

    public static string DefaultPath => Path.Combine(AppData.Directory, "devices.json");

    public IReadOnlyList<PairedDevice> List()
    {
        lock (_lock) return _devices.ToArray();
    }

    /// <summary>Registers a new device and returns its token. The token is never stored in plain form.</summary>
    public (PairedDevice Device, string Token) Add(string name)
    {
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var device = new PairedDevice(Guid.NewGuid().ToString(), name, Hash(token), DateTimeOffset.UtcNow);
        lock (_lock)
        {
            _devices = [.. _devices, device];
            AppData.Save(_path, _devices);
        }
        DeviceAdded?.Invoke(device);
        return (device, token);
    }

    public PairedDevice? Verify(string deviceId, string token)
    {
        PairedDevice? device;
        lock (_lock) device = _devices.FirstOrDefault(d => d.DeviceId == deviceId);
        if (device is null) return null;

        var expected = Convert.FromHexString(device.TokenHash);
        var actual = Convert.FromHexString(Hash(token));
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? device : null;
    }

    public bool Revoke(string deviceId)
    {
        PairedDevice? device;
        lock (_lock)
        {
            device = _devices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (device is null) return false;
            _devices = _devices.Where(d => d.DeviceId != deviceId).ToList();
            AppData.Save(_path, _devices);
        }
        DeviceRevoked?.Invoke(device);
        return true;
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
}
