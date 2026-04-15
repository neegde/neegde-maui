using Neegde.Core.Rutracker;
using System.Threading;

namespace neegde_maui.Pages;

public partial class SearchPage : ContentPage
{
    int _isSelectingResult;

    public SearchPage()
    {
        InitializeComponent();
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    async void OnSearchClicked(object? sender, EventArgs e)
    {
        var q = QueryEntry.Text?.Trim();
        if (string.IsNullOrEmpty(q))
            return;
        try
        {
            Session.StatusMessage = "Поиск…";
            var list = await Session.Rutracker.SearchAsync(q);
            ResultsView.ItemsSource = list;
            Session.StatusMessage = $"Найдено: {list.Count}";
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
    }

    async void OnResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (Interlocked.Exchange(ref _isSelectingResult, 1) == 1)
        {
            ResultsView.SelectedItem = null;
            return;
        }

        try
        {
            ResultsView.IsEnabled = false;
            if (e.CurrentSelection.FirstOrDefault() is not RutrackerSearchResult r)
            {
                ResultsView.SelectedItem = null;
                return;
            }

            ResultsView.SelectedItem = null;
            await Session.Torrents.EnsureInitializedAsync();
            await Session.LoadTorrentFromRutrackerAsync(r.TopicId);
            await Shell.Current.GoToAsync("//tracks");
        }
        catch (Exception ex)
        {
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
        finally
        {
            ResultsView.IsEnabled = true;
            Interlocked.Exchange(ref _isSelectingResult, 0);
        }
    }
}
