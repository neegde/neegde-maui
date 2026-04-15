using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;
using System.Reflection;
using System.Threading;

namespace neegde_maui.Pages;

public partial class PlayerPage : ContentPage
{
    readonly SemaphoreSlim _actionGate = new(1, 1);
    static readonly MethodInfo? _seekToMethod = typeof(MediaElement).GetMethod("SeekTo", new[] { typeof(TimeSpan), typeof(CancellationToken) });
    static readonly MethodInfo? _playMethod = typeof(MediaElement).GetMethod("Play", Type.EmptyTypes);
    static readonly MethodInfo? _pauseMethod = typeof(MediaElement).GetMethod("Pause", Type.EmptyTypes);
    static readonly PropertyInfo? _durationProperty = typeof(MediaElement).GetProperty("Duration");

    bool _isActive;
    bool _isSeekDragging;
    bool _isPlaying = true;
    string? _appliedPlaybackUrl;
    TimeSpan _duration = TimeSpan.Zero;

    public PlayerPage()
    {
        InitializeComponent();
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _isActive = true;
        Session.PropertyChanged -= OnSessionPropertyChanged;
        Session.PropertyChanged += OnSessionPropertyChanged;
        Session.PlaybackToggleRequested -= OnPlaybackToggleRequestedAsync;
        Session.PlaybackToggleRequested += OnPlaybackToggleRequestedAsync;
        Session.PlaybackSeekRequested -= OnPlaybackSeekRequestedAsync;
        Session.PlaybackSeekRequested += OnPlaybackSeekRequestedAsync;
        Player.MediaOpened -= OnMediaOpened;
        Player.MediaOpened += OnMediaOpened;
        Player.MediaEnded -= OnMediaEnded;
        Player.MediaEnded += OnMediaEnded;
        ApplyPlayback();
        RefreshLabels();
    }

    protected override void OnDisappearing()
    {
        _isActive = false;
        base.OnDisappearing();
    }

    void OnSessionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NeegdeAppSession.PlaybackUrl)
            or nameof(NeegdeAppSession.CurrentTrack)
            or nameof(NeegdeAppSession.CurrentCoverUrl))
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ApplyPlayback();
                if (_isActive)
                    RefreshLabels();
            });
    }

    void ApplyPlayback()
    {
        var url = Session.PlaybackUrl;
        if (string.IsNullOrEmpty(url))
        {
            Player.Source = null;
            _duration = TimeSpan.Zero;
            _isPlaying = false;
            UpdatePlayPauseButton();
            UpdateTimeline(TimeSpan.Zero);
            _appliedPlaybackUrl = null;
            return;
        }

        if (string.Equals(_appliedPlaybackUrl, url, StringComparison.Ordinal))
            return;

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            Player.Source = MediaSource.FromUri(uri);
            _duration = TimeSpan.Zero;
            _isPlaying = true;
            UpdatePlayPauseButton();
            UpdateTimeline(TimeSpan.Zero);
            _appliedPlaybackUrl = url;
        }
    }

    void RefreshLabels()
    {
        TrackTitle.Text = Session.CurrentTrack?.Path ?? "—";
        StatusLabel.Text = Session.StatusMessage;
        PlayerCoverImage.Source = Session.CurrentCoverUrl;
    }

    void OnPositionChanged(object? sender, MediaPositionChangedEventArgs e)
    {
        Session.NotifyPlaybackPosition(e.Position.Ticks);
        Session.NotifyPlaybackPaused(false);
        UpdateTimeline(e.Position);
    }

    void OnMediaOpened(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _duration = GetPlayerDuration();
            // На некоторых платформах ShouldAutoPlay не всегда стартует поток сразу.
            // Явно дергаем Play после открытия источника.
            _playMethod?.Invoke(Player, null);
            _isPlaying = true;
            Session.NotifyPlaybackDuration(_duration.Ticks);
            Session.NotifyPlaybackPaused(false);
            UpdatePlayPauseButton();
            if (_isActive)
                UpdateTimeline(Player.Position);
        });
    }

    async void OnMediaEnded(object? sender, EventArgs e)
    {
        try
        {
            await Session.PlayNextFromPlaybackAsync();
        }
        catch (Exception ex)
        {
            if (_isActive)
                await DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
    }

    async void OnPrevClicked(object? sender, EventArgs e)
    {
        await RunPlayerActionAsync(() => Session.PlayPreviousAsync(), "Ошибка");
    }

    async void OnNextClicked(object? sender, EventArgs e)
    {
        await RunPlayerActionAsync(() => Session.PlayNextAsync(), "Ошибка");
    }

    async void OnSeekBackClicked(object? sender, EventArgs e) =>
        await SeekByAsync(TimeSpan.FromSeconds(-10));

    async void OnSeekForwardClicked(object? sender, EventArgs e) =>
        await SeekByAsync(TimeSpan.FromSeconds(10));

    async void OnPlayPauseClicked(object? sender, EventArgs e)
    {
        await TogglePlaybackAsync();
    }

    async Task OnPlaybackToggleRequestedAsync()
    {
        if (MainThread.IsMainThread)
        {
            await TogglePlaybackAsync();
            return;
        }

        await MainThread.InvokeOnMainThreadAsync(TogglePlaybackAsync);
    }

    async Task OnPlaybackSeekRequestedAsync(TimeSpan target)
    {
        if (MainThread.IsMainThread)
        {
            await SeekToAsync(target);
            return;
        }

        await MainThread.InvokeOnMainThreadAsync(() => SeekToAsync(target));
    }

    async Task TogglePlaybackAsync()
    {
        try
        {
            if (_isPlaying)
            {
                _pauseMethod?.Invoke(Player, null);
                _isPlaying = false;
                Session.NotifyPlaybackPaused(true);
            }
            else
            {
                _playMethod?.Invoke(Player, null);
                _isPlaying = true;
                Session.NotifyPlaybackPaused(false);
            }
            UpdatePlayPauseButton();
        }
        catch (Exception ex)
        {
            if (_isActive)
                await DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
    }

    void OnSeekDragStarted(object? sender, EventArgs e) => _isSeekDragging = true;

    async void OnSeekDragCompleted(object? sender, EventArgs e)
    {
        _isSeekDragging = false;
        await SeekToAsync(TimeSpan.FromSeconds(SeekSlider.Value));
    }

    async void OnLikeClicked(object? sender, EventArgs e)
    {
        await RunPlayerActionAsync(async () =>
        {
            var likes = NeegdeMauiServices.Get<LikedTracksStore>();
            await Session.ToggleLikeCurrentAsync(likes);
            await DisplayAlertAsync("Библиотека", "Лайк переключён.", "OK");
        }, "Ошибка");
    }

    async void OnShareClicked(object? sender, EventArgs e)
    {
        await RunPlayerActionAsync(() => Session.ExportCurrentViaShareAsync(), "Экспорт");
    }

    async Task RunPlayerActionAsync(Func<Task> action, string errorTitle)
    {
        if (!await _actionGate.WaitAsync(0))
            return;

        SetButtonsEnabled(false);
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            if (_isActive)
                await DisplayAlertAsync(errorTitle, ex.Message, "OK");
        }
        finally
        {
            SetButtonsEnabled(true);
            _actionGate.Release();
        }
    }

    void SetButtonsEnabled(bool isEnabled)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => SetButtonsEnabled(isEnabled));
            return;
        }

        PrevButton.IsEnabled = isEnabled;
        Back10Button.IsEnabled = isEnabled;
        PlayPauseButton.IsEnabled = isEnabled;
        Forward10Button.IsEnabled = isEnabled;
        LikeButton.IsEnabled = isEnabled;
        ShareButton.IsEnabled = isEnabled;
        NextButton.IsEnabled = isEnabled;
        SeekSlider.IsEnabled = isEnabled;
    }

    async Task SeekByAsync(TimeSpan delta)
    {
        var target = Player.Position + delta;
        await SeekToAsync(target);
    }

    async Task SeekToAsync(TimeSpan target)
    {
        if (_seekToMethod is null)
            return;

        if (target < TimeSpan.Zero)
            target = TimeSpan.Zero;
        if (_duration > TimeSpan.Zero && target > _duration)
            target = _duration;

        try
        {
            if (_seekToMethod.Invoke(Player, new object[] { target, CancellationToken.None }) is Task seekTask)
                await seekTask;
            Session.NotifyPlaybackPosition(target.Ticks);
            UpdateTimeline(target);
        }
        catch (Exception ex)
        {
            if (_isActive)
                await DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
    }

    TimeSpan GetPlayerDuration()
    {
        if (_durationProperty?.GetValue(Player) is TimeSpan duration && duration > TimeSpan.Zero)
            return duration;
        return _duration;
    }

    void UpdateTimeline(TimeSpan position)
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(() => UpdateTimeline(position));
            return;
        }

        var duration = GetPlayerDuration();
        var maxSeconds = duration > TimeSpan.Zero ? duration.TotalSeconds : 1;
        if (maxSeconds < 1)
            maxSeconds = 1;

        SeekSlider.Maximum = maxSeconds;
        if (!_isSeekDragging)
        {
            var value = position.TotalSeconds;
            if (value < 0)
                value = 0;
            if (value > maxSeconds)
                value = maxSeconds;
            SeekSlider.Value = value;
        }

        CurrentTimeLabel.Text = FormatTime(position);
        DurationLabel.Text = duration > TimeSpan.Zero ? FormatTime(duration) : "--:--";
    }

    void UpdatePlayPauseButton()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(UpdatePlayPauseButton);
            return;
        }

        PlayPauseButton.Text = _isPlaying ? "||" : ">";
    }

    static string FormatTime(TimeSpan value)
    {
        if (value.TotalHours >= 1)
            return value.ToString(@"hh\:mm\:ss");
        return value.ToString(@"mm\:ss");
    }
}
