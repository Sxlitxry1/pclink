using PCLink.Server.Control;

namespace PCLink.Server.Tests;

public sealed class DeviceStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"pclink-test-{Guid.NewGuid()}.json");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void VerifiesTokenAndPersistsOnlyHash()
    {
        var store = new DeviceStore(_path);
        var (device, token) = store.Add("Phone");

        Assert.Equal(device, store.Verify(device.DeviceId, token));
        Assert.Null(store.Verify(device.DeviceId, token + "x"));
        Assert.DoesNotContain(token, File.ReadAllText(_path));

        var reloaded = new DeviceStore(_path);
        Assert.NotNull(reloaded.Verify(device.DeviceId, token));
    }

    [Fact]
    public void RevokedDeviceFailsVerification()
    {
        var store = new DeviceStore(_path);
        var (device, token) = store.Add("Phone");
        PairedDevice? revoked = null;
        store.DeviceRevoked += d => revoked = d;

        Assert.True(store.Revoke(device.DeviceId));
        Assert.Equal(device, revoked);
        Assert.Null(store.Verify(device.DeviceId, token));
        Assert.Null(new DeviceStore(_path).Verify(device.DeviceId, token));
    }
}
