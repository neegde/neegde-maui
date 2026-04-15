using neegde_maui.Services;
using System.ComponentModel;

namespace neegde_maui.Controls;

public partial class MiniPlayerView : ContentView
{
    readonly NeegdeAppSession _session = NeegdeMauiServices.Get<NeegdeAppSession>();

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
            or nameof(NeegdeAppSession.PlaybackUrl))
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

        IsVisible = track is not null && !IsPlayerRouteActive();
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

    static async Task ShowErrorAsync(string title, string message)
    {
        if (Shell.Current?.CurrentPage is Page page)
            await page.DisplayAlertAsync(title, message, "OK");
    }
}
