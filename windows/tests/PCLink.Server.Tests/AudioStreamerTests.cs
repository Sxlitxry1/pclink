using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Concentus;
using PCLink.Server.Audio;

namespace PCLink.Server.Tests;

public sealed class AudioStreamerTests : IDisposable
{
    private sealed class FakeSource : IFrameSource
    {
        public event FrameHandler? FrameReady;
        public volatile bool Running;
        public void Start() => Running = true;
        public void Stop() => Running = false;
        public void Dispose() { }
        public void Emit(float[] frame) => FrameReady?.Invoke(frame);
    }

    private readonly FakeSource _source = new();
    private readonly AudioStreamer _streamer;
    private readonly Socket _phone = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(AudioProtocol.SessionKeyLength);

    public AudioStreamerTests()
    {
        _streamer = new AudioStreamer(_source, 128_000);
        _streamer.Start(IPAddress.Loopback, 0);
        _phone.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        _phone.ReceiveTimeout = 2000;
    }

    public void Dispose()
    {
        _streamer.Dispose();
        _phone.Dispose();
    }

    [Fact]
    public async Task ValidSubscribeStreamsDecodableOpus()
    {
        _streamer.SetSession(_key);
        Subscribe(_key);
        await WaitUntil(() => _source.Running);

        var tone = new float[AudioProtocol.FrameFloats];
        for (var i = 0; i < AudioProtocol.FrameSamples; i++)
            tone[2 * i] = tone[2 * i + 1] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / AudioProtocol.SampleRate);

        var decoder = OpusCodecFactory.CreateDecoder(AudioProtocol.SampleRate, AudioProtocol.Channels);
        var pcm = new float[AudioProtocol.FrameFloats];
        var buffer = new byte[1500];
        for (uint expected = 0; expected < 3; expected++)
        {
            _source.Emit(tone);
            var n = _phone.Receive(buffer);
            Assert.True(AudioProtocol.TryParseAudio(buffer.AsSpan(0, n), out var seq, out var opus));
            Assert.Equal(expected, seq);
            Assert.Equal(AudioProtocol.FrameSamples, decoder.Decode(opus, pcm, AudioProtocol.FrameSamples, false));
        }
    }

    [Fact]
    public async Task WrongKeyDoesNotStartCapture()
    {
        _streamer.SetSession(_key);
        Subscribe(RandomNumberGenerator.GetBytes(AudioProtocol.SessionKeyLength));
        await Task.Delay(300);
        Assert.False(_source.Running);
    }

    [Fact]
    public async Task EndingSessionStopsCapture()
    {
        _streamer.SetSession(_key);
        Subscribe(_key);
        await WaitUntil(() => _source.Running);
        _streamer.SetSession(null);
        Assert.False(_source.Running);
    }

    private void Subscribe(byte[] key)
    {
        var packet = new byte[AudioProtocol.SubscribeLength];
        AudioProtocol.WriteSubscribe(packet, key);
        _phone.SendTo(packet, _streamer.LocalEndpoint!);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition());
    }
}
