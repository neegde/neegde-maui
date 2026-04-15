using MonoTorrent;

namespace neegde_maui.Pages;

public partial class TorrentTracksPage : ContentPage
{
    public TorrentTracksPage()
    {
        InitializeComponent();
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
        Session.PropertyChanged += OnSessionPropertyChanged;
    }

    protected override void OnDisappearing()
    {
        Session.PropertyChanged -= OnSessionPropertyChanged;
        base.OnDisappearing();
    }

    void OnSessionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NeegdeAppSession.TorrentFiles) or nameof(NeegdeAppSession.StatusMessage))
            MainThread.BeginInvokeOnMainThread(Refresh);
    }

    void Refresh()
    {
        HeaderLabel.Text = Session.StatusMessage;
        FilesView.ItemsSource = Session.TorrentFiles;
    }

    async void OnFileSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.CurrentSelection.FirstOrDefault() is not ITorrentManagerFile file)
            return;
        FilesView.SelectedItem = null;
        try
        {
            await Session.PlayFileAsync(file);
            await Shell.Current.GoToAsync("//player");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
    }
}
