using System.Net;
using Neegde.Core.Rutracker;

namespace neegde_maui.Pages;

public partial class SettingsPage : ContentPage
{
    public SettingsPage()
    {
        InitializeComponent();
        MirrorEntry.Text = Preferences.Get("rt_mirror", "https://rutracker.org/forum/");
        ProxyEntry.Text = Preferences.Get("rt_proxy", "");
        UserEntry.Text = Preferences.Get("rt_user", "");
        CacheStepper.Value = Preferences.Get("cache_mib", 1024);
        CacheLabel.Text = $"{(int)CacheStepper.Value} МиБ";
        DataPathLabel.Text = FileSystem.AppDataDirectory;
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    void OnCacheChanged(object? sender, ValueChangedEventArgs e)
    {
        var v = (int)e.NewValue;
        Preferences.Set("cache_mib", v);
        Session.MaxCacheMegabytes = v;
        CacheLabel.Text = $"{v} МиБ";
    }

    async void OnLoginClicked(object? sender, EventArgs e)
    {
        var mirror = MirrorEntry.Text?.Trim();
        var user = UserEntry.Text?.Trim();
        var pass = PassEntry.Text ?? "";
        if (string.IsNullOrEmpty(mirror) || string.IsNullOrEmpty(user))
        {
            await DisplayAlert("Настройки", "Укажите зеркало и логин.", "OK");
            return;
        }

        Preferences.Set("rt_mirror", mirror);
        Preferences.Set("rt_user", user);
        Preferences.Set("rt_proxy", ProxyEntry.Text?.Trim() ?? "");

        IWebProxy? proxy = null;
        var px = ProxyEntry.Text?.Trim();
        if (!string.IsNullOrEmpty(px))
        {
            if (!px.Contains("://", StringComparison.Ordinal))
                px = "http://" + px;
            if (Uri.TryCreate(px, UriKind.Absolute, out var pu))
                proxy = new WebProxy(pu);
        }

        try
        {
            var newRt = new RutrackerClient(mirror, proxy);
            Session.ReplaceRutracker(newRt);
            await newRt.LoginAsync(user, pass);
            LoginStatus.Text = "Вход выполнен.";
        }
        catch (Exception ex)
        {
            LoginStatus.Text = ex.Message;
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
    }

    async void OnWebLoginClicked(object? sender, EventArgs e)
    {
        await Navigation.PushAsync(new RutrackerWebLoginPage());
    }
}
