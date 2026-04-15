using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Views;

namespace neegde_maui.Pages;

public partial class PlayerPage : ContentPage
{
    public PlayerPage()
    {
        InitializeComponent();
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Session.PropertyChanged += OnSessionPropertyChanged;
        ApplyPlayback();
        RefreshLabels();
    }

    protected override void OnDisappearing()
    {
        Session.PropertyChanged -= OnSessionPropertyChanged;
        base.OnDisappearing();
    }

    void OnSessionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NeegdeAppSession.PlaybackUrl) or nameof(NeegdeAppSession.CurrentTrack))
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ApplyPlayback();
                RefreshLabels();
            });
    }

    void ApplyPlayback()
    {
        var url = Session.PlaybackUrl;
        if (string.IsNullOrEmpty(url))
        {
            Player.Source = null;
            return;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            Player.Source = MediaSource.FromUri(uri);
    }

    void RefreshLabels()
    {
        TrackTitle.Text = Session.CurrentTrack?.Path ?? "—";
        StatusLabel.Text = Session.StatusMessage;
    }

    void OnPositionChanged(object? sender, MediaPositionChangedEventArgs e) =>
        Session.NotifyPlaybackPosition(e.Position.Ticks);

    async void OnNextClicked(object? sender, EventArgs e)
    {
        try
        {
            await Session.PlayNextAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
    }

    async void OnLikeClicked(object? sender, EventArgs e)
    {
        try
        {
            var likes = NeegdeMauiServices.Get<LikedTracksStore>();
            await Session.ToggleLikeCurrentAsync(likes);
            await DisplayAlert("Библиотека", "Лайк переключён.", "OK");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
    }

    async void OnShareClicked(object? sender, EventArgs e)
    {
        try
        {
            await Session.ExportCurrentViaShareAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlert("Экспорт", ex.Message, "OK");
        }
    }
}
