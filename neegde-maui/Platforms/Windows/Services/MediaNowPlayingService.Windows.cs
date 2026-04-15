#if WINDOWS
using Windows.Media;
using Windows.Media.MediaProperties;
namespace neegde_maui.Services;

public sealed partial class MediaNowPlayingService
{
    SystemMediaTransportControls? _controls;

    partial void InitializePlatform()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                _controls = SystemMediaTransportControls.GetForCurrentView();
                _controls.ButtonPressed -= OnSmtcButtonPressed;
                _controls.ButtonPressed += OnSmtcButtonPressed;
                _controls.IsEnabled = true;
                _controls.IsPlayEnabled = true;
                _controls.IsPauseEnabled = true;
                _controls.IsNextEnabled = true;
                _controls.IsPreviousEnabled = true;
            }
            catch
            {
                _controls = null;
            }
        });
    }

    partial void PublishPlatform(NowPlayingState state)
    {
        if (_controls is null)
            return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_controls is null)
                return;

            _controls.PlaybackStatus = state.IsVisible
                ? (state.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused)
                : MediaPlaybackStatus.Closed;

            if (!state.IsVisible)
                return;

            var updater = _controls.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = state.Title;
            updater.MusicProperties.Artist = state.Artist;
            updater.Update();
        });
    }

    partial void DisposePlatform()
    {
        if (_controls is null)
            return;

        _controls.ButtonPressed -= OnSmtcButtonPressed;
        _controls = null;
    }

    void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                switch (args.Button)
                {
                    case SystemMediaTransportControlsButton.Play:
                    case SystemMediaTransportControlsButton.Pause:
                        await _session.TogglePlaybackAsync().ConfigureAwait(false);
                        break;
                    case SystemMediaTransportControlsButton.Next:
                        await _session.PlayNextAsync().ConfigureAwait(false);
                        break;
                    case SystemMediaTransportControlsButton.Previous:
                        await _session.PlayPreviousAsync().ConfigureAwait(false);
                        break;
                }
            }
            catch
            {
                // Ignore unsupported control surface errors.
            }
        });
    }
}
#endif
