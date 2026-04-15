using MonoTorrent;
using System.Threading;

namespace neegde_maui.Pages;

public partial class TorrentTracksPage : ContentPage
{
    int _isSelectingFile;

    public TorrentTracksPage()
    {
        InitializeComponent();
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
        Session.PropertyChanged -= OnSessionPropertyChanged;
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
        if (Interlocked.Exchange(ref _isSelectingFile, 1) == 1)
        {
            FilesView.SelectedItem = null;
            return;
        }

        try
        {
            FilesView.IsEnabled = false;
            if (e.CurrentSelection.FirstOrDefault() is not ITorrentManagerFile file)
            {
                FilesView.SelectedItem = null;
                return;
            }

            FilesView.SelectedItem = null;
            await Session.PlayFileAsync(file);
            await Shell.Current.GoToAsync("//player");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
        finally
        {
            FilesView.IsEnabled = true;
            Interlocked.Exchange(ref _isSelectingFile, 0);
        }
    }
}
