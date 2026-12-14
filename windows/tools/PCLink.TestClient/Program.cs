// Console stand-in for the iPhone app, for testing the server before the iOS app exists.
//   pair    <host[:port]> <code> [deviceName]   pair and save the device token
//   connect <host[:port]> [pings]               authenticate and measure round-trip time
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

const int DefaultPort = 47800;
var credentialsPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCLink.TestClient", "device.json");

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: pair <host[:port]> <code> [deviceName] | connect <host[:port]> [pings]");
    return 2;
}

var uri = new Uri($"ws://{(args[1].Contains(':') ? args[1] : $"{args[1]}:{DefaultPort}")}/v1/control");
using var socket = new ClientWebSocket();
await socket.ConnectAsync(uri, CancellationToken.None);

switch (args[0])
{
    case "pair" when args.Length >= 3:
    {
        await SendAsync(new { t = "pair", code = args[2], deviceName = args.Length > 3 ? args[3] : "TestClient" });
        var reply = await ReceiveAsync();
        if (reply?["t"]?.GetValue<string>() != "paired") return Fail(reply);

        Directory.CreateDirectory(Path.GetDirectoryName(credentialsPath)!);
        File.WriteAllText(credentialsPath, reply.ToJsonString());
        Console.WriteLine($"Paired with {reply["pcName"]}. Token saved to {credentialsPath}");
        return 0;
    }

    case "connect":
    {
        var saved = JsonNode.Parse(File.ReadAllText(credentialsPath))!;
        await SendAsync(new { t = "hello", v = 1, deviceId = saved["deviceId"]!.GetValue<string>(), token = saved["token"]!.GetValue<string>() });
        var welcome = await ReceiveAsync();
        if (welcome?["t"]?.GetValue<string>() != "welcome") return Fail(welcome);
        Console.WriteLine($"Connected to {welcome["pcName"]}");

        var pings = args.Length > 2 ? int.Parse(args[2]) : 5;
        var clock = Stopwatch.StartNew();
        for (var id = 1; id <= pings; id++)
        {
            var sent = clock.Elapsed;
            await SendAsync(new { t = "ping", id, ts = (long)sent.TotalMilliseconds });
            var pong = await ReceiveAsync();
            if (pong?["t"]?.GetValue<string>() != "pong") return Fail(pong);
            Console.WriteLine($"pong {id}: {(clock.Elapsed - sent).TotalMilliseconds:0.0} ms");
            await Task.Delay(1000);
        }
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        return 0;
    }

    default:
        Console.Error.WriteLine("unknown command");
        return 2;
}

Task SendAsync(object message) =>
    socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

async Task<JsonNode?> ReceiveAsync()
{
    var buffer = new byte[4096];
    var text = new StringBuilder();
    while (true)
    {
        var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        if (result.MessageType == WebSocketMessageType.Close) return null;
        text.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
        if (result.EndOfMessage) return JsonNode.Parse(text.ToString());
    }
}

int Fail(JsonNode? reply)
{
    Console.Error.WriteLine($"Failed: {reply?.ToJsonString() ?? $"connection closed ({socket.CloseStatusDescription})"}");
    return 1;
}
