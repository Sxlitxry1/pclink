using System.Text.Json;

namespace PCLink.Server.Control;

/// <summary>Messages a phone may send. Anything else is a protocol error. See docs/ARCHITECTURE.md section 4.1.</summary>
public abstract record ClientMessage;

public sealed record PairRequest(string Code, string DeviceName) : ClientMessage;

public sealed record Hello(int Version, string DeviceId, string Token) : ClientMessage;

public sealed record Ping(long Id, long Ts) : ClientMessage;

public enum MediaAction { PlayPause, Next, Previous }

public sealed record MediaCommand(MediaAction Action) : ClientMessage;

/// <summary>Close all browser windows, then lock the PC. The phone confirms with the user first.</summary>
public sealed record CloseBrowserAndLock : ClientMessage;

/// <summary>Seek to a position from the start of the current track.</summary>
public sealed record MediaSeek(long PositionMs) : ClientMessage;

public sealed class ProtocolException(string message) : Exception(message);

public static class ClientMessageParser
{
    public const int ProtocolVersion = 1;

    public static ClientMessage Parse(ReadOnlySpan<byte> utf8Json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
        }
        catch (JsonException)
        {
            throw new ProtocolException("invalid_json");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ProtocolException("invalid_message");

            return GetString(root, "t", 32) switch
            {
                "pair" => ParsePair(root),
                "hello" => new Hello(
                    GetInt(root, "v"),
                    GetDeviceId(root),
                    GetString(root, "token", 64)),
                "ping" => new Ping(GetLong(root, "id"), GetLong(root, "ts")),
                "media" => new MediaCommand(GetString(root, "action", 16) switch
                {
                    "playpause" => MediaAction.PlayPause,
                    "next" => MediaAction.Next,
                    "prev" => MediaAction.Previous,
                    _ => throw new ProtocolException("invalid_action"),
                }),
                "media.seek" => ParseSeek(root),
                "browser.closeAndLock" => new CloseBrowserAndLock(),
                _ => throw new ProtocolException("unknown_type"),
            };
        }
    }

    private static PairRequest ParsePair(JsonElement root)
    {
        var code = GetString(root, "code", 6);
        if (code.Length != 6 || !code.All(char.IsAsciiDigit)) throw new ProtocolException("invalid_code");

        var name = GetString(root, "deviceName", 64).Trim();
        if (name.Length == 0) throw new ProtocolException("invalid_deviceName");
        return new PairRequest(code, name);
    }

    private static MediaSeek ParseSeek(JsonElement root)
    {
        var position = GetLong(root, "positionMs");
        if (position < 0 || position > TimeSpan.FromDays(1).TotalMilliseconds) throw new ProtocolException("invalid_positionMs");
        return new MediaSeek(position);
    }

    private static string GetDeviceId(JsonElement root)
    {
        var id = GetString(root, "deviceId", 36);
        if (!Guid.TryParse(id, out _)) throw new ProtocolException("invalid_deviceId");
        return id;
    }

    private static string GetString(JsonElement root, string name, int maxLength)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ProtocolException($"missing_{name}");
        var s = value.GetString()!;
        if (s.Length > maxLength) throw new ProtocolException($"invalid_{name}");
        return s;
    }

    private static long GetLong(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var n))
            throw new ProtocolException($"missing_{name}");
        return n;
    }

    private static int GetInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n))
            throw new ProtocolException($"missing_{name}");
        return n;
    }
}
