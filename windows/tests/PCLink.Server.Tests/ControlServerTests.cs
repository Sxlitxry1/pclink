using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PCLink.Server.Config;
using PCLink.Server.Control;

namespace PCLink.Server.Tests;

/// <summary>End-to-end over a real WebSocket on 127.0.0.1.</summary>
public sealed class ControlServerTests : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"pclink-test-{Guid.NewGuid()}.json");
    private readonly PairingWindow _pairing = new(TimeProvider.System);
    private DeviceStore _devices = null!;
    private ControlServer _server = null!;
    private Uri _uri = null!;

    public async Task InitializeAsync()
    {
        _devices = new DeviceStore(_path);
        _server = new ControlServer(new Settings { PcName = "TestPC" }, _devices, _pairing);
        var port = FreePort();
        await _server.StartAsync(IPAddress.Loopback, port);
        _uri = new Uri($"ws://127.0.0.1:{port}/v1/control");
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        File.Delete(_path);
    }

    [Fact]
    public async Task PairThenHelloThenPing()
    {
        var code = _pairing.Open();
        using var ws = await ConnectAsync();
        await SendAsync(ws, new { t = "pair", code, deviceName = "Phone" });
        var paired = await ReceiveAsync(ws);
        Assert.Equal("paired", (string?)paired!["t"]);

        await SendAsync(ws, new { t = "hello", v = 1, deviceId = (string?)paired["deviceId"], token = (string?)paired["token"] });
        var welcome = await ReceiveAsync(ws);
        Assert.Equal("welcome", (string?)welcome!["t"]);
        Assert.Equal(16, Convert.FromBase64String((string)welcome["sessionKey"]!).Length);
        Assert.Equal(47801, (int)welcome["udpPort"]!);

        await SendAsync(ws, new { t = "ping", id = 3, ts = 42 });
        var pong = await ReceiveAsync(ws);
        Assert.Equal("pong", (string?)pong!["t"]);
        Assert.Equal(3, (int)pong["id"]!);
    }

    [Fact]
    public async Task WrongPairingCodeIsRejected()
    {
        var code = _pairing.Open();
        using var ws = await ConnectAsync();
        await SendAsync(ws, new { t = "pair", code = code == "000000" ? "111111" : "000000", deviceName = "Phone" });
        Assert.Equal("pairing_failed", (string?)(await ReceiveAsync(ws))!["code"]);
        Assert.Null(await ReceiveAsync(ws));
        Assert.Empty(_devices.List());
    }

    [Fact]
    public async Task WrongTokenIsRejected()
    {
        var (device, _) = _devices.Add("Phone");
        using var ws = await ConnectAsync();
        await SendAsync(ws, new { t = "hello", v = 1, deviceId = device.DeviceId, token = "wrong" });
        Assert.Equal("unauthorized", (string?)(await ReceiveAsync(ws))!["code"]);
        Assert.Null(await ReceiveAsync(ws));
    }

    [Fact]
    public async Task CommandBeforeHelloIsRejected()
    {
        using var ws = await ConnectAsync();
        await SendAsync(ws, new { t = "ping", id = 1, ts = 0 });
        Assert.Equal("unauthorized", (string?)(await ReceiveAsync(ws))!["code"]);
    }

    [Fact]
    public async Task RevokeDropsLiveSession()
    {
        var (device, token) = _devices.Add("Phone");
        var ended = new TaskCompletionSource();
        _server.SessionChanged += d => { if (d is null) ended.TrySetResult(); };

        using var ws = await ConnectAsync();
        await SendAsync(ws, new { t = "hello", v = 1, deviceId = device.DeviceId, token });
        Assert.Equal("welcome", (string?)(await ReceiveAsync(ws))!["t"]);

        _devices.Revoke(device.DeviceId);
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<WebSocketException>(async () =>
        {
            await SendAsync(ws, new { t = "ping", id = 1, ts = 0 });
            if (await ReceiveAsync(ws) is null) throw new WebSocketException();
        });
    }

    private async Task<ClientWebSocket> ConnectAsync()
    {
        var ws = new ClientWebSocket();
        await ws.ConnectAsync(_uri, CancellationToken.None);
        return ws;
    }

    private static Task SendAsync(ClientWebSocket ws, object message) =>
        ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonNode?> ReceiveAsync(ClientWebSocket ws)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        var result = await ws.ReceiveAsync(buffer, timeout.Token);
        return result.MessageType == WebSocketMessageType.Close ? null : JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
