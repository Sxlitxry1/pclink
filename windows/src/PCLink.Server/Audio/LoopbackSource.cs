using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace PCLink.Server.Audio;

public delegate void FrameHandler(ReadOnlySpan<float> frame);

/// <summary>Produces 10 ms, 48 kHz stereo float frames. The span is valid only during the callback.</summary>
public interface IFrameSource : IDisposable
{
    event FrameHandler? FrameReady;
    void Start();
    void Stop();
}

/// <summary>
/// WASAPI loopback of the default output device, converted by Windows to 48 kHz stereo float.
/// Follows default-device changes and reopens after the device disappears.
/// </summary>
internal sealed class LoopbackSource : IFrameSource
{
    private static readonly WaveFormat CaptureFormat =
        WaveFormat.CreateIeeeFloatWaveFormat(AudioProtocol.SampleRate, AudioProtocol.Channels);

    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notifications;
    private readonly FrameAssembler _assembler;
    private readonly Lock _lock = new();
    private WasapiRecorder? _recorder;
    private WasapiPlayer? _keepAlive;
    private bool _running;

    public event FrameHandler? FrameReady;

    public LoopbackSource()
    {
        _assembler = new FrameAssembler(frame => FrameReady?.Invoke(frame));
        // No synchronization context: events arrive on an audio worker thread and only schedule work.
        _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notifications.DefaultDeviceChanged += (_, e) =>
        {
            if (e.Flow == DataFlow.Render && e.Role == Role.Multimedia) ScheduleReopen(TimeSpan.Zero);
        };
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_running) return;
            _running = true;
            try
            {
                Open();
            }
            catch
            {
                _running = false;
                Close();
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            _running = false;
            Close();
        }
    }

    public void Dispose()
    {
        _notifications.Dispose();
        Stop();
        _enumerator.Dispose();
    }

    private void Open()
    {
        var device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

        // Loopback delivers no data while nothing plays. Rendering silence keeps the device
        // clock running, so the phone gets a steady 100 packets/s and its buffer never drains.
        _keepAlive = new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithLatency(50).Build();
        _keepAlive.Init(new SilenceProvider(_keepAlive.DeviceMixFormat));
        _keepAlive.Play();

        _recorder = new WasapiRecorderBuilder()
            .WithDevice(device)
            .WithLoopbackCapture()
            .WithSharedMode()
            .WithFormat(CaptureFormat)
            .WithBufferLength(20)
            .WithMmcssThreadPriority("Pro Audio")
            .Build();
        _recorder.DataAvailable += OnDataAvailable;
        _recorder.RecordingStopped += OnRecordingStopped;
        _recorder.StartRecording();
    }

    private void Close()
    {
        if (_recorder is not null)
        {
            _recorder.DataAvailable -= OnDataAvailable;
            _recorder.RecordingStopped -= OnRecordingStopped;
            _recorder.Dispose();
            _recorder = null;
        }
        _keepAlive?.Dispose();
        _keepAlive = null;
        _assembler.Reset();
    }

    private void OnDataAvailable(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        var samples = MemoryMarshal.Cast<byte, float>(buffer);
        // With the Silent flag the buffer contents are undefined and must be treated as zeros.
        if (flags.HasFlag(AudioClientBufferFlags.Silent)) _assembler.PushSilence(samples.Length);
        else _assembler.Push(samples);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) ScheduleReopen(TimeSpan.FromSeconds(1));
    }

    /// <summary>Reopens off the notifying thread; audio APIs must not be called from inside these callbacks.</summary>
    private void ScheduleReopen(TimeSpan delay) => _ = Task.Run(async () =>
    {
        await Task.Delay(delay);
        lock (_lock)
        {
            if (!_running) return;
            Close();
            try
            {
                Open();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Loopback reopen failed: {ex.Message}");
                Close();
                ScheduleReopen(TimeSpan.FromSeconds(2));
            }
        }
    });
}
