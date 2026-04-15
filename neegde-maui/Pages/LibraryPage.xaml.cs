namespace neegde_maui.Pages;

public partial class LibraryPage : ContentPage
{
    public LibraryPage()
    {
        InitializeComponent();
    }

    LikedTracksStore Store => NeegdeMauiServices.Get<LikedTracksStore>();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    async Task LoadAsync()
    {
        var rows = await Store.GetAllAsync();
        LikesView.ItemsSource = rows;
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
}
