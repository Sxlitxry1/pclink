using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PCLink.Server.Config;
using PCLink.Server.Control;
using PCLink.Server.Media;

namespace PCLink.Server.Tests;

/// <summary>Talks to this PC's real Windows media sessions.</summary>
[Trait("Category", "Device")]
public class MediaControllerTests
{
    [Fact]
    public async Task ReadsCurrentSessionWithoutThrowing()
    {
        var state = await new MediaController().GetStateAsync();
        Assert.True(state.PositionMs >= 0);
        if (state.Available) Assert.False(string.IsNullOrEmpty(state.App));
    }

    [Fact]
    public async Task ConnectedPhoneReceivesMediaStateAndPongsStillWork()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pclink-test-{Guid.NewGuid()}.json");
        var devices = new DeviceStore(path);
        await using var server = new ControlServer(new Settings(), devices, new PairingWindow(TimeProvider.System), new MediaController());
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await server.StartAsync(IPAddress.Loopback, port);
        try
        {
            var (device, token) = devices.Add("Phone");
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/v1/control"), CancellationToken.None);
            await Send(ws, new { t = "hello", v = 1, deviceId = device.DeviceId, token });
            await Send(ws, new { t = "ping", id = 1, ts = 0 });

            var seen = new HashSet<string>();
            while (!(seen.Contains("media.state") && seen.Contains("pong")))
                seen.Add((string)(await Receive(ws))["t"]!);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Task Send(ClientWebSocket ws, object message) =>
        ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonNode> Receive(ClientWebSocket ws)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        var result = await ws.ReceiveAsync(buffer, timeout.Token);
        return JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count))!;
    }
}
