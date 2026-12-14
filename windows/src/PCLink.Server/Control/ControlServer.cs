using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PCLink.Server.Apps;
using PCLink.Server.Audio;
using PCLink.Server.Config;
using PCLink.Server.Media;

namespace PCLink.Server.Control;

/// <summary>An authenticated session. AudioKey authorizes the phone's UDP audio subscribe.</summary>
public sealed record SessionInfo(PairedDevice Device, byte[] AudioKey);

/// <summary>
/// WebSocket control endpoint at /v1/control. One authenticated session at a time;
/// a newer authenticated session replaces the older one.
/// </summary>
public sealed class ControlServer(Settings settings, DeviceStore devices, PairingWindow pairing, MediaController? media = null)
    : IAsyncDisposable
{
    private const int MaxMessageBytes = 4096;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private WebApplication? _app;
    private ActiveSession? _active;

    /// <summary>Raised with the new session, or null when it ends. Raised on a thread-pool thread.</summary>
    public event Action<SessionInfo?>? SessionChanged;

    public IPEndPoint? Endpoint { get; private set; }

    public async Task StartAsync(IPAddress address, int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(address, port));

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Map("/v1/control", HandleAsync);

        await app.StartAsync();
        _app = app;
        Endpoint = new IPEndPoint(address, port);
        devices.DeviceRevoked += OnDeviceRevoked;
    }

    public void Disconnect()
    {
        lock (_lock) _active?.Cancel.Cancel();
    }

    public async ValueTask DisposeAsync()
    {
        devices.DeviceRevoked -= OnDeviceRevoked;
        Disconnect();
        // ConfigureAwait(false): the tray disposes synchronously on the UI thread at exit.
        if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
    }

    private void OnDeviceRevoked(PairedDevice device)
    {
        lock (_lock)
        {
            if (_active?.Info.Device.DeviceId == device.DeviceId) _active.Cancel.Cancel();
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var connection = new Connection();
        try
        {
            await RunAsync(socket, cancel, connection);
        }
        catch (ProtocolException ex)
        {
            await StopMediaPushAsync(cancel, connection); // the error reply must not overlap a push
            await TrySendAsync(socket, new { t = "error", code = ex.Message });
            await TryCloseAsync(socket, WebSocketCloseStatus.PolicyViolation, ex.Message);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // Idle timeout, revoke, replaced session, tray disconnect, or network drop.
        }
        finally
        {
            await StopMediaPushAsync(cancel, connection);
            socket.Abort();
            EndSession(connection.Session);
        }
    }

    private async Task RunAsync(WebSocket socket, CancellationTokenSource cancel, Connection connection)
    {
        var buffer = new byte[MaxMessageBytes];

        while (true)
        {
            var message = await ReceiveAsync(socket, buffer, cancel);
            if (message is null) return;
            var session = connection.Session;

            switch (message)
            {
                case PairRequest pair when session is null:
                    if (!pairing.TryConsume(pair.Code)) throw new ProtocolException("pairing_failed");
                    var (device, token) = devices.Add(pair.DeviceName);
                    await connection.SendAsync(socket, new { t = "paired", deviceId = device.DeviceId, token, pcName = settings.PcName }, cancel.Token);
                    break;

                case Hello hello when session is null:
                    if (hello.Version != ClientMessageParser.ProtocolVersion) throw new ProtocolException("unsupported_version");
                    var verified = devices.Verify(hello.DeviceId, hello.Token) ?? throw new ProtocolException("unauthorized");
                    var started = BeginSession(verified, cancel);
                    connection.Session = started;
                    await connection.SendAsync(socket, new
                    {
                        t = "welcome",
                        v = ClientMessageParser.ProtocolVersion,
                        pcName = settings.PcName,
                        sessionKey = Convert.ToBase64String(started.Info.AudioKey),
                        udpPort = settings.AudioPort,
                        audio = new { bitrate = settings.AudioBitrate, channels = AudioProtocol.Channels, frameMs = 10 },
                    }, cancel.Token);
                    if (media is not null) connection.MediaPush = PushMediaAsync(socket, connection, cancel.Token);
                    break;

                case Ping ping when session is not null:
                    await connection.SendAsync(socket, new { t = "pong", id = ping.Id, ts = ping.Ts }, cancel.Token);
                    break;

                case MediaCommand command when session is not null:
                    await RunMediaAsync(connection, m => command.Action switch
                    {
                        MediaAction.PlayPause => m.PlayPauseAsync(),
                        MediaAction.Next => m.NextAsync(),
                        _ => m.PreviousAsync(),
                    });
                    break;

                case MediaSeek seek when session is not null:
                    await RunMediaAsync(connection, m => m.SeekAsync(seek.PositionMs));
                    break;

                case CloseBrowserAndLock when session is not null:
                    var closed = BrowserWindows.CloseAll();
                    await connection.SendAsync(socket, new { t = "browser.closed", windows = closed }, cancel.Token);
                    // Browsers finish closing in the background; locking does not interrupt them.
                    // The session, audio, and media controls keep working while locked.
                    Workstation.Lock();
                    break;

                default:
                    // Includes any command before hello: nothing runs without an authenticated session.
                    throw new ProtocolException(session is null ? "unauthorized" : "unexpected_message");
            }
        }
    }

    private static async Task StopMediaPushAsync(CancellationTokenSource cancel, Connection connection)
    {
        cancel.Cancel();
        if (connection.MediaPush is { } push) await push;
    }

    /// <summary>Media failures (no session, app refused) never end the control session.</summary>
    private async Task RunMediaAsync(Connection connection, Func<MediaController, Task> command)
    {
        if (media is null) return;
        try
        {
            await command(media);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Media command failed: {ex.Message}");
        }
        connection.KickMediaPush();
    }

    /// <summary>
    /// Sends media.state when it changes, and every second while playing so the phone's
    /// timeline stays in step. A media command triggers an immediate update.
    /// </summary>
    private async Task PushMediaAsync(WebSocket socket, Connection connection, CancellationToken cancel)
    {
        MediaState? last = null;
        try
        {
            while (!cancel.IsCancellationRequested)
            {
                MediaState state;
                try
                {
                    state = await media!.GetStateAsync();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    state = MediaState.None;
                }

                if (state != last || state.Playing)
                {
                    await connection.SendAsync(socket, new
                    {
                        t = "media.state",
                        available = state.Available,
                        app = state.App,
                        title = state.Title,
                        artist = state.Artist,
                        playing = state.Playing,
                        positionMs = state.PositionMs,
                        durationMs = state.DurationMs,
                        canPlayPause = state.CanPlayPause,
                        canNext = state.CanNext,
                        canPrev = state.CanPrevious,
                        canSeek = state.CanSeek,
                    }, cancel);
                    last = state;
                }
                await connection.WaitForKickAsync(TimeSpan.FromSeconds(1), cancel);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // Session ended.
        }
    }

    private ActiveSession BeginSession(PairedDevice device, CancellationTokenSource cancel)
    {
        var info = new SessionInfo(device, RandomNumberGenerator.GetBytes(AudioProtocol.SessionKeyLength));
        var session = new ActiveSession(info, cancel);
        lock (_lock)
        {
            _active?.Cancel.Cancel();
            _active = session;
        }
        SessionChanged?.Invoke(info);
        return session;
    }

    private void EndSession(ActiveSession? session)
    {
        if (session is null) return;
        lock (_lock)
        {
            if (_active != session) return; // already replaced by a newer session
            _active = null;
        }
        SessionChanged?.Invoke(null);
    }

    /// <summary>Returns null when the client closes the socket. Throws on oversized or invalid messages and on idle timeout.</summary>
    private static async Task<ClientMessage?> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationTokenSource cancel)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        idle.CancelAfter(IdleTimeout);

        var count = 0;
        while (true)
        {
            if (count == buffer.Length) throw new ProtocolException("message_too_large");
            var result = await socket.ReceiveAsync(buffer.AsMemory(count), idle.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                await TryCloseAsync(socket, WebSocketCloseStatus.NormalClosure, null);
                return null;
            }
            if (result.MessageType != WebSocketMessageType.Text) throw new ProtocolException("binary_not_allowed");

            count += result.Count;
            if (result.EndOfMessage) return ClientMessageParser.Parse(buffer.AsSpan(0, count));
        }
    }

    internal static Task SendAsync(WebSocket socket, object message, CancellationToken cancel) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, cancel);

    private static async Task TrySendAsync(WebSocket socket, object message)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendAsync(socket, message, timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
    }

    private static async Task TryCloseAsync(WebSocket socket, WebSocketCloseStatus status, string? reason)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            // Full handshake, not CloseOutputAsync: aborting right after our close frame makes
            // Windows send RST, which can discard the error message the client has not read yet.
            await socket.CloseAsync(status, reason, timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException) { }
    }

    private sealed record ActiveSession(SessionInfo Info, CancellationTokenSource Cancel);

    /// <summary>Per-socket state, so cleanup sees the session even when RunAsync throws.</summary>
    private sealed class Connection
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly SemaphoreSlim _kick = new(0, 1);

        public ActiveSession? Session { get; set; }

        public Task? MediaPush { get; set; }

        /// <summary>A WebSocket allows one send at a time; replies and media pushes share it.</summary>
        public async Task SendAsync(WebSocket socket, object message, CancellationToken cancel)
        {
            await _sendLock.WaitAsync(cancel);
            try
            {
                await ControlServer.SendAsync(socket, message, cancel);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void KickMediaPush()
        {
            if (_kick.CurrentCount == 0)
            {
                try { _kick.Release(); } catch (SemaphoreFullException) { }
            }
        }

        public Task WaitForKickAsync(TimeSpan timeout, CancellationToken cancel) => _kick.WaitAsync(timeout, cancel);
    }
}
