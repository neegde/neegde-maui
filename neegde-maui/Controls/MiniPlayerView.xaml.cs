using neegde_maui.Services;
using System.ComponentModel;

namespace neegde_maui.Controls;

public partial class MiniPlayerView : ContentView
{
    readonly NeegdeAppSession _session = NeegdeMauiServices.Get<NeegdeAppSession>();
    bool _isTimelineDragging;

    public MiniPlayerView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    void OnLoaded(object? sender, EventArgs e)
    {
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.PropertyChanged += OnSessionPropertyChanged;

        if (Shell.Current is Shell shell)
        {
            shell.Navigated -= OnShellNavigated;
            shell.Navigated += OnShellNavigated;
        }

        RefreshState();
    }

    void OnUnloaded(object? sender, EventArgs e)
    {
        _session.PropertyChanged -= OnSessionPropertyChanged;
        if (Shell.Current is Shell shell)
            shell.Navigated -= OnShellNavigated;
    }

    void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NeegdeAppSession.CurrentTrack)
            or nameof(NeegdeAppSession.StatusMessage)
            or nameof(NeegdeAppSession.PlaybackUrl)
            or nameof(NeegdeAppSession.PlaybackPositionTicks)
            or nameof(NeegdeAppSession.PlaybackDurationTicks)
            or nameof(NeegdeAppSession.IsPlaybackPaused))
        {
            MainThread.BeginInvokeOnMainThread(RefreshState);
        }
    }

    void OnShellNavigated(object? sender, ShellNavigatedEventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshState);

    void RefreshState()
    {
        var track = _session.CurrentTrack;
        TrackTitleLabel.Text = track is null ? "Ничего не играет" : Path.GetFileName(track.Path);
        StatusLabel.Text = string.IsNullOrWhiteSpace(_session.StatusMessage)
            ? "Готово к воспроизведению"
            : _session.StatusMessage;
        PlayPauseButton.Text = _session.IsPlaybackPaused ? ">" : "||";
        UpdateTimeline();

        IsVisible = track is not null && !IsPlayerRouteActive();
    }

    void UpdateTimeline()
    {
        var position = TimeSpan.FromTicks(Math.Max(0, _session.PlaybackPositionTicks));
        var durationTicks = Math.Max(0, _session.PlaybackDurationTicks);
        var duration = TimeSpan.FromTicks(durationTicks);

        CurrentTimeLabel.Text = FormatTime(position);
        DurationTimeLabel.Text = duration > TimeSpan.Zero ? FormatTime(duration) : "0:00";
        var maxSeconds = Math.Max(1d, duration.TotalSeconds);
        TimelineSlider.Maximum = maxSeconds;
        if (!_isTimelineDragging)
        {
            var value = Math.Clamp(position.TotalSeconds, 0d, maxSeconds);
            TimelineSlider.Value = value;
        }
    }

    bool IsPlayerRouteActive()
    {
        var location = Shell.Current?.CurrentState?.Location?.ToString() ?? string.Empty;
        if (location.Contains("//player", StringComparison.OrdinalIgnoreCase))
            return true;
        return location.EndsWith("/player", StringComparison.OrdinalIgnoreCase);
    }

    async void OnPrevClicked(object? sender, EventArgs e)
    {
        try
        {
            await _session.PlayPreviousAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync("Плеер", ex.Message);
        }
    }

    async void OnNextClicked(object? sender, EventArgs e)
    {
        try
        {
            await _session.PlayNextAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync("Плеер", ex.Message);
        }
    }

    async void OnOpenPlayerClicked(object? sender, EventArgs e)
    {
        await Shell.Current.GoToAsync("//player");
    }

    async void OnPlayPauseClicked(object? sender, EventArgs e)
    {
        try
        {
            await _session.TogglePlaybackAsync();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync("Плеер", ex.Message);
        }
    }

    async void OnLikeClicked(object? sender, EventArgs e)
    {
        try
        {
            var likes = NeegdeMauiServices.Get<LikedTracksStore>();
            await _session.ToggleLikeCurrentAsync(likes);
            await ShowErrorAsync("Библиотека", "Лайк переключён.");
        }
        catch (Exception ex)
        {
            await ShowErrorAsync("Плеер", ex.Message);
        }
    }

    void OnTimelineDragStarted(object? sender, EventArgs e) => _isTimelineDragging = true;

    async void OnTimelineDragCompleted(object? sender, EventArgs e)
    {
        _isTimelineDragging = false;
        try
        {
            await _session.SeekPlaybackAsync(TimeSpan.FromSeconds(TimelineSlider.Value));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync("Плеер", ex.Message);
        }
    }

    static string FormatTime(TimeSpan value)
    {
        if (value.TotalHours >= 1)
            return value.ToString(@"hh\:mm\:ss");
        if (value < TimeSpan.Zero)
            return "0:00";
        return value.ToString(@"m\:ss");
    }

    static async Task ShowErrorAsync(string title, string message)
    {
        if (Shell.Current?.CurrentPage is Page page)
            await page.DisplayAlertAsync(title, message, "OK");
    }
}
