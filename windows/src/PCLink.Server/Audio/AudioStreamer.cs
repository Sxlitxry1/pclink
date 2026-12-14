using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Concentus;
using Concentus.Enums;

namespace PCLink.Server.Audio;

/// <summary>
/// Encodes frames to Opus and sends them over UDP to the phone that last sent a valid
/// subscribe. Capture runs only while a phone is subscribed.
/// </summary>
public sealed class AudioStreamer : IDisposable
{
    private static readonly TimeSpan SubscribeTimeout = TimeSpan.FromSeconds(5);
    private const int SioUdpConnReset = -1744830452;

    private readonly IFrameSource _source;
    private readonly IOpusEncoder _encoder;
    private readonly Lock _lock = new();
    private readonly byte[] _packet = new byte[1500];
    private readonly CancellationTokenSource _stop = new();
    private Socket? _socket;
    private System.Threading.Timer? _watchdog;
    private byte[]? _sessionKey;
    private IPEndPoint? _target;
    private long _lastSubscribe;
    private bool _streaming;
    private uint _sequence;
    private uint _timestamp;

    /// <summary>Raised when streaming starts or stops, on a background thread.</summary>
    public event Action<bool>? StreamingChanged;

    public AudioStreamer(IFrameSource source, int bitrate)
    {
        _source = source;
        _source.FrameReady += OnFrame;
        _encoder = OpusCodecFactory.CreateEncoder(
            AudioProtocol.SampleRate, AudioProtocol.Channels, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
        _encoder.Bitrate = Math.Clamp(bitrate, 32_000, 256_000);
        _encoder.SignalType = OpusSignal.OPUS_SIGNAL_MUSIC;
    }

    public IPEndPoint? LocalEndpoint => (IPEndPoint?)_socket?.LocalEndPoint;

    public void Start(IPAddress address, int port)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        // Without this, an ICMP "port unreachable" from a phone that went away makes the next
        // receive throw ConnectionReset on Windows.
        socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
        socket.Bind(new IPEndPoint(address, port));
        _socket = socket;
        _watchdog = new System.Threading.Timer(_ => CheckSubscription(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        _ = ReceiveLoopAsync(socket);
    }

    /// <summary>Sets the key of the authenticated control session; null ends streaming.</summary>
    public void SetSession(byte[]? sessionKey)
    {
        lock (_lock)
        {
            _sessionKey = sessionKey;
            if (sessionKey is null) StopStreaming();
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _watchdog?.Dispose();
        _socket?.Dispose();
        lock (_lock) StopStreaming();
        _source.FrameReady -= OnFrame;
    }

    private async Task ReceiveLoopAsync(Socket socket)
    {
        var buffer = new byte[64];
        while (!_stop.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try
            {
                result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            var key = AudioProtocol.ParseSubscribe(buffer.AsSpan(0, result.ReceivedBytes));
            if (key.IsEmpty) continue;
            lock (_lock)
            {
                if (_sessionKey is null || !CryptographicOperations.FixedTimeEquals(key, _sessionKey)) continue;
                _target = (IPEndPoint)result.RemoteEndPoint;
                _lastSubscribe = Environment.TickCount64;
                StartStreaming();
            }
        }
    }

    private void CheckSubscription()
    {
        lock (_lock)
        {
            if (_streaming && Environment.TickCount64 - _lastSubscribe > SubscribeTimeout.TotalMilliseconds) StopStreaming();
        }
    }

    // Callers hold _lock.
    private void StartStreaming()
    {
        if (_streaming) return;
        try
        {
            _source.Start();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Audio capture failed to start: {ex.Message}");
            _source.Stop();
            return; // the phone's next subscribe retries
        }
        _streaming = true;
        StreamingChanged?.Invoke(true);
    }

    // Callers hold _lock.
    private void StopStreaming()
    {
        _target = null;
        if (!_streaming) return;
        _source.Stop();
        _streaming = false;
        StreamingChanged?.Invoke(false);
    }

    /// <summary>Runs on the capture thread.</summary>
    private void OnFrame(ReadOnlySpan<float> frame)
    {
        IPEndPoint? target;
        lock (_lock) target = _target;
        if (target is null || _socket is null) return;

        AudioProtocol.WriteAudioHeader(_packet, _sequence++, _timestamp);
        _timestamp += AudioProtocol.FrameSamples;
        var length = _encoder.Encode(frame, AudioProtocol.FrameSamples,
            _packet.AsSpan(AudioProtocol.AudioHeaderLength), _packet.Length - AudioProtocol.AudioHeaderLength);
        try
        {
            _socket.SendTo(_packet.AsSpan(0, AudioProtocol.AudioHeaderLength + length), SocketFlags.None, target);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Transient network error; the next frame tries again.
        }
    }
}
