using Windows.Media.Control;

namespace PCLink.Server.Media;

/// <summary>What the phone shows. Position is as of the moment this was read.</summary>
public sealed record MediaState(
    bool Available,
    string App,
    string Title,
    string Artist,
    bool Playing,
    long PositionMs,
    long DurationMs,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek)
{
    public static readonly MediaState None = new(false, "", "", "", false, 0, 0, false, false, false, false);
}

/// <summary>
/// Controls the current Windows media session (Spotify, browsers, media players) through the
/// Global System Media Transport Controls. Seeking works only where the app supports it.
/// </summary>
public sealed class MediaController
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public async Task<MediaState> GetStateAsync()
    {
        var session = await GetSessionAsync();
        if (session is null) return MediaState.None;

        var playback = session.GetPlaybackInfo();
        var controls = playback.Controls;
        var timeline = session.GetTimelineProperties();
        var properties = await session.TryGetMediaPropertiesAsync();
        var playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        var duration = timeline.EndTime - timeline.StartTime;

        return new MediaState(
            Available: true,
            App: session.SourceAppUserModelId,
            Title: properties?.Title ?? "",
            Artist: properties?.Artist ?? "",
            Playing: playing,
            PositionMs: (long)CurrentPosition(timeline, playing).TotalMilliseconds,
            DurationMs: (long)duration.TotalMilliseconds,
            CanPlayPause: controls.IsPlayPauseToggleEnabled,
            CanNext: controls.IsNextEnabled,
            CanPrevious: controls.IsPreviousEnabled,
            CanSeek: controls.IsPlaybackPositionEnabled && duration > TimeSpan.Zero);
    }

    public async Task PlayPauseAsync() => await RunAsync(s => s.TryTogglePlayPauseAsync().AsTask());

    public async Task NextAsync() => await RunAsync(s => s.TrySkipNextAsync().AsTask());

    public async Task PreviousAsync() => await RunAsync(s => s.TrySkipPreviousAsync().AsTask());

    /// <summary>Seeks to a position from the start of the track, clamped to the track.</summary>
    public async Task SeekAsync(long positionMs)
    {
        await RunAsync(session =>
        {
            var timeline = session.GetTimelineProperties();
            var target = timeline.StartTime + TimeSpan.FromMilliseconds(positionMs);
            if (target > timeline.EndTime) target = timeline.EndTime;
            return session.TryChangePlaybackPositionAsync(target.Ticks).AsTask();
        });
    }

    /// <summary>
    /// Apps report position only occasionally, with the time of the report. While playing,
    /// extrapolate from that report to now.
    /// </summary>
    private static TimeSpan CurrentPosition(GlobalSystemMediaTransportControlsSessionTimelineProperties timeline, bool playing)
    {
        var position = timeline.Position;
        if (playing && timeline.LastUpdatedTime > DateTimeOffset.MinValue)
            position += DateTimeOffset.Now - timeline.LastUpdatedTime;
        var end = timeline.EndTime - timeline.StartTime;
        if (end > TimeSpan.Zero && position > end) position = end;
        return position < TimeSpan.Zero ? TimeSpan.Zero : position;
    }

    private async Task RunAsync(Func<GlobalSystemMediaTransportControlsSession, Task<bool>> command)
    {
        var session = await GetSessionAsync();
        if (session is not null) await command(session);
    }

    private async Task<GlobalSystemMediaTransportControlsSession?> GetSessionAsync()
    {
        _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        return _manager.GetCurrentSession();
    }
}
