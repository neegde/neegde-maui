using Neegde.Core.Rutracker;
using System.Threading;

namespace neegde_maui.Pages;

public partial class SearchPage : ContentPage
{
    int _isSelectingResult;
    int _isBusy;

    public SearchPage()
    {
        InitializeComponent();
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    async void OnSearchClicked(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _isBusy, 1) == 1)
            return;

        var q = QueryEntry.Text?.Trim();
        if (string.IsNullOrEmpty(q))
        {
            Interlocked.Exchange(ref _isBusy, 0);
            return;
        }

        SetBusy(true);

        try
        {
            Session.StatusMessage = "Поиск…";
            var list = await Session.Rutracker.SearchAsync(q);
            ResultsView.ItemsSource = list;
            Session.StatusMessage = $"Найдено: {list.Count}";
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
        finally
        {
            SetBusy(false);
            Interlocked.Exchange(ref _isBusy, 0);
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
            if (Interlocked.Exchange(ref _isBusy, 1) == 1)
                return;

            ResultsView.IsEnabled = false;
            if (e.CurrentSelection.FirstOrDefault() is not RutrackerSearchResult r)
            {
                ResultsView.SelectedItem = null;
                return;
            }

            ResultsView.SelectedItem = null;
            Session.CurrentCoverUrl = r.CoverUrl;
            await Shell.Current.GoToAsync("//tracks");
            Session.StatusMessage = "Загрузка раздачи…";

            _ = Task.Run(async () =>
            {
                try
                {
                    await Session.Torrents.EnsureInitializedAsync().ConfigureAwait(false);
                    await Session.LoadTorrentFromRutrackerAsync(r.TopicId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await MainThread.InvokeOnMainThreadAsync(async () =>
                        await DisplayAlertAsync("Ошибка", ex.Message, "OK"));
                }
            });
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Ошибка", ex.Message, "OK");
        }
        finally
        {
            ResultsView.IsEnabled = true;
            Interlocked.Exchange(ref _isBusy, 0);
            Interlocked.Exchange(ref _isSelectingResult, 0);
        }
    }

    void SetBusy(bool isBusy)
    {
        BusyOverlay.IsVisible = isBusy;
        QueryEntry.IsEnabled = !isBusy;
        SearchButton.IsEnabled = !isBusy;
        ResultsView.IsEnabled = !isBusy;
    }
}
