using System.Buffers.Binary;

namespace PCLink.Server.Audio;

/// <summary>UDP audio channel wire format. See docs/ARCHITECTURE.md section 4.2. Integers are big-endian.</summary>
public static class AudioProtocol
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int FrameSamples = SampleRate / 100; // 10 ms per channel
    public const int FrameFloats = FrameSamples * Channels;

    public const byte Magic = 0x50;
    public const byte TypeSubscribe = 0x01;
    public const byte TypeAudio = 0x02;
    public const int SessionKeyLength = 16;
    public const int SubscribeLength = 4 + SessionKeyLength;
    public const int AudioHeaderLength = 12;

    /// <summary>Returns the session key from a subscribe packet, or empty if the packet is malformed.</summary>
    public static ReadOnlySpan<byte> ParseSubscribe(ReadOnlySpan<byte> packet) =>
        packet.Length == SubscribeLength && packet[0] == Magic && packet[1] == TypeSubscribe
            ? packet.Slice(4, SessionKeyLength)
            : default;

    public static void WriteSubscribe(Span<byte> packet, ReadOnlySpan<byte> sessionKey)
    {
        packet[..4].Clear();
        packet[0] = Magic;
        packet[1] = TypeSubscribe;
        sessionKey.CopyTo(packet[4..]);
    }

    public static void WriteAudioHeader(Span<byte> packet, uint sequence, uint timestamp)
    {
        packet[0] = Magic;
        packet[1] = TypeAudio;
        BinaryPrimitives.WriteUInt16BigEndian(packet[2..], 0);
        BinaryPrimitives.WriteUInt32BigEndian(packet[4..], sequence);
        BinaryPrimitives.WriteUInt32BigEndian(packet[8..], timestamp);
    }

    public static bool TryParseAudio(ReadOnlySpan<byte> packet, out uint sequence, out ReadOnlySpan<byte> opus)
    {
        sequence = 0;
        opus = default;
        if (packet.Length <= AudioHeaderLength || packet[0] != Magic || packet[1] != TypeAudio) return false;
        sequence = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
        opus = packet[AudioHeaderLength..];
        return true;
    }
}
