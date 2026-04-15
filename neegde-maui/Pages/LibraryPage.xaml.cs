using System.Threading;

namespace neegde_maui.Pages;

public partial class LibraryPage : ContentPage
{
    int _isSelectingLike;
    IReadOnlyList<LikedTrackRow> _likedRows = Array.Empty<LikedTrackRow>();

    public LibraryPage()
    {
        InitializeComponent();
    }

    LikedTracksStore Store => NeegdeMauiServices.Get<LikedTracksStore>();
    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    async Task LoadAsync()
    {
        _likedRows = await Store.GetAllAsync();
        LikesView.ItemsSource = _likedRows;
    }

    async void OnRefreshing(object? sender, EventArgs e)
    {
        try
        {
            await LoadAsync();
        }
        finally
        {
            RefreshHost.IsRefreshing = false;
        }
    }

    async void OnLikeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (Interlocked.Exchange(ref _isSelectingLike, 1) == 1)
        {
            LikesView.SelectedItem = null;
            return;
        }

        if (e.CurrentSelection.FirstOrDefault() is not LikedTrackRow row)
        {
            LikesView.SelectedItem = null;
            Interlocked.Exchange(ref _isSelectingLike, 0);
            return;
        }

        LikesView.SelectedItem = null;
        try
        {
            await Session.PlayLikedFromActiveQueueAsync(row.InfoHash, row.FilePath, row.TopicId, _likedRows);
            await Shell.Current.GoToAsync("//player");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Лайкнутые", ex.Message, "OK");
        }
        finally
        {
            Interlocked.Exchange(ref _isSelectingLike, 0);
        }
    }
}
