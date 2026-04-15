using System.ComponentModel;

namespace neegde_maui.Services;

public interface IMediaNowPlayingService
{
    Task HandleNotificationActionAsync(string action);
}

public sealed partial class MediaNowPlayingService : IMediaNowPlayingService, IDisposable
{
    public const string ActionPrevious = "com.neegde.neegdemaui.action.PREVIOUS";
    public const string ActionToggle = "com.neegde.neegdemaui.action.TOGGLE";
    public const string ActionNext = "com.neegde.neegdemaui.action.NEXT";
    public const string ActionSeekBack = "com.neegde.neegdemaui.action.SEEK_BACK";
    public const string ActionSeekForward = "com.neegde.neegdemaui.action.SEEK_FORWARD";

    readonly NeegdeAppSession _session;
    readonly SemaphoreSlim _actionGate = new(1, 1);

    public MediaNowPlayingService(NeegdeAppSession session)
    {
        _session = session;
        _session.PropertyChanged += OnSessionPropertyChanged;
        InitializePlatform();
        PublishNowPlaying();
    }

    public async Task HandleNotificationActionAsync(string action)
    {
        if (!await _actionGate.WaitAsync(0).ConfigureAwait(false))
            return;

        try
        {
            switch (action)
            {
                case ActionPrevious:
                    await _session.PlayPreviousAsync().ConfigureAwait(false);
                    break;
                case ActionToggle:
                    await _session.TogglePlaybackAsync().ConfigureAwait(false);
                    break;
                case ActionNext:
                    await _session.PlayNextAsync().ConfigureAwait(false);
                    break;
                case ActionSeekBack:
                    await SeekByAsync(TimeSpan.FromSeconds(-10)).ConfigureAwait(false);
                    break;
                case ActionSeekForward:
                    await SeekByAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    break;
            }
        }
        catch
        {
            // Notification actions must not crash app-level service.
        }
        finally
        {
            _actionGate.Release();
        }
    }

    void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NeegdeAppSession.CurrentTrack)
            or nameof(NeegdeAppSession.PlaybackUrl)
            or nameof(NeegdeAppSession.IsPlaybackPaused)
            or nameof(NeegdeAppSession.StatusMessage)
            or nameof(NeegdeAppSession.CurrentCoverUrl)
            or nameof(NeegdeAppSession.PlaybackPositionTicks)
            or nameof(NeegdeAppSession.PlaybackDurationTicks))
        {
            PublishNowPlaying();
        }
    }

    void PublishNowPlaying()
    {
        var track = _session.CurrentTrack;
        var hasTrack = track is not null && !string.IsNullOrWhiteSpace(_session.PlaybackUrl);
        var title = track is null
            ? "Ничего не играет"
            : Path.GetFileNameWithoutExtension(track.Path);

        PublishPlatform(new NowPlayingState(
            IsVisible: hasTrack,
            Title: string.IsNullOrWhiteSpace(title) ? "Нигде" : title,
            Artist: "Нигде",
            IsPlaying: hasTrack && !_session.IsPlaybackPaused,
            CoverPathOrUrl: _session.CurrentCoverUrl,
            StatusText: _session.StatusMessage,
            PositionTicks: Math.Max(0, _session.PlaybackPositionTicks),
            DurationTicks: Math.Max(0, _session.PlaybackDurationTicks)));
    }

    async Task SeekByAsync(TimeSpan delta)
    {
        var currentTicks = Math.Max(0, _session.PlaybackPositionTicks);
        var target = TimeSpan.FromTicks(currentTicks) + delta;
        if (target < TimeSpan.Zero)
            target = TimeSpan.Zero;

        var durationTicks = Math.Max(0, _session.PlaybackDurationTicks);
        if (durationTicks > 0 && target > TimeSpan.FromTicks(durationTicks))
            target = TimeSpan.FromTicks(durationTicks);

        await _session.SeekPlaybackAsync(target).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _session.PropertyChanged -= OnSessionPropertyChanged;
        DisposePlatform();
        _actionGate.Dispose();
    }

    partial void InitializePlatform();
    partial void PublishPlatform(NowPlayingState state);
    partial void DisposePlatform();

    readonly record struct NowPlayingState(
        bool IsVisible,
        string Title,
        string Artist,
        bool IsPlaying,
        string? CoverPathOrUrl,
        string? StatusText,
        long PositionTicks,
        long DurationTicks);
}
