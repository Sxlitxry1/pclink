// Console stand-in for the iPhone app, for testing the server before the iOS app exists.
//   pair    <host[:port]> <code> [deviceName]   pair and save the device token
//   connect <host[:port]> [pings]               authenticate and measure round-trip time
//   listen  <host[:port]> <seconds> <out.wav>   receive the audio stream, report loss and gaps, save it
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Concentus;

const int DefaultPort = 47800;
var credentialsPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCLink.TestClient", "device.json");

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: pair <host[:port]> <code> [deviceName] | connect <host[:port]> [pings] | listen <host[:port]> <seconds> <out.wav>");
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

    case "listen" when args.Length >= 4:
    {
        var welcome = await HelloAsync();
        if (welcome?["t"]?.GetValue<string>() != "welcome") return Fail(welcome);
        return await ListenAsync(welcome, TimeSpan.FromSeconds(double.Parse(args[2])), args[3]);
    }

    case "connect":
    {
        var welcome = await HelloAsync();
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

async Task<JsonNode?> HelloAsync()
{
    var saved = JsonNode.Parse(File.ReadAllText(credentialsPath))!;
    await SendAsync(new { t = "hello", v = 1, deviceId = saved["deviceId"]!.GetValue<string>(), token = saved["token"]!.GetValue<string>() });
    return await ReceiveAsync();
}

async Task<int> ListenAsync(JsonNode welcome, TimeSpan duration, string wavPath)
{
    const int rate = 48000, channels = 2, frame = 480;
    var key = Convert.FromBase64String(welcome["sessionKey"]!.GetValue<string>());
    var server = new IPEndPoint((await Dns.GetHostAddressesAsync(uri.Host))[0], welcome["udpPort"]!.GetValue<int>());
    using var udp = new UdpClient(server.AddressFamily);
    var subscribe = new byte[20];
    subscribe[0] = 0x50;
    subscribe[1] = 0x01;
    key.CopyTo(subscribe, 4);

    using var stop = new CancellationTokenSource(duration);
    // Keeps both channels alive: subscribe for audio, ping so the control session does not time out.
    var keepAlive = Task.Run(async () =>
    {
        var id = 0;
        while (!stop.IsCancellationRequested)
        {
            await udp.SendAsync(subscribe, server);
            await SendAsync(new { t = "ping", id = ++id, ts = 0 });
            await ReceiveAsync();
            try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { }
        }
    });

    var decoder = OpusCodecFactory.CreateDecoder(rate, channels);
    var pcm = new float[frame * channels];
    var samples = new List<short>();
    uint? expected = null;
    long received = 0, lost = 0;
    double maxGap = 0, last = 0;
    var clock = Stopwatch.StartNew();
    while (!stop.IsCancellationRequested)
    {
        UdpReceiveResult packet;
        try { packet = await udp.ReceiveAsync(stop.Token); } catch (OperationCanceledException) { break; }
        var data = packet.Buffer;
        if (data.Length <= 12 || data[0] != 0x50 || data[1] != 0x02) continue;
        var seq = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));

        var now = clock.Elapsed.TotalMilliseconds;
        if (received > 0) maxGap = Math.Max(maxGap, now - last);
        last = now;

        for (; expected is not null && expected < seq; expected++, lost++)
            Append(decoder.Decode(ReadOnlySpan<byte>.Empty, pcm, frame, false)); // packet loss concealment
        Append(decoder.Decode(data.AsSpan(12), pcm, frame, false));
        expected = seq + 1;
        received++;
    }
    await keepAlive;

    WriteWav(wavPath, samples, rate, channels);
    Console.WriteLine($"received {received} packets, lost {lost}, max gap {maxGap:0.0} ms, saved {wavPath}");
    return received > 0 ? 0 : 1;

    void Append(int decoded)
    {
        foreach (var v in pcm.AsSpan(0, decoded * channels)) samples.Add((short)Math.Clamp(v * 32767f, -32768f, 32767f));
    }
}

static void WriteWav(string path, List<short> samples, int rate, int channels)
{
    using var w = new BinaryWriter(File.Create(path));
    w.Write("RIFF"u8); w.Write(36 + samples.Count * 2); w.Write("WAVE"u8);
    w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels);
    w.Write(rate); w.Write(rate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
    w.Write("data"u8); w.Write(samples.Count * 2);
    foreach (var s in samples) w.Write(s);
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
