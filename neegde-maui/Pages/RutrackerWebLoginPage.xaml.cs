using System.Net;
using Neegde.Core.Rutracker;

namespace neegde_maui.Pages;

public partial class RutrackerWebLoginPage : ContentPage
{
    string _lastKnownUrl = "";

    public RutrackerWebLoginPage()
    {
        InitializeComponent();
        var loginUrl = BuildLoginUrl();
        _lastKnownUrl = loginUrl;
        StatusLabel.Text = loginUrl;
        LoginWebView.Source = loginUrl;
    }

    NeegdeAppSession Session => NeegdeMauiServices.Get<NeegdeAppSession>();

    void OnRefreshClicked(object? sender, EventArgs e)
    {
        var loginUrl = BuildLoginUrl();
        _lastKnownUrl = loginUrl;
        StatusLabel.Text = loginUrl;
        LoginWebView.Source = loginUrl;
    }

    void OnWebNavigated(object? sender, WebNavigatedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Url))
            return;
        _lastKnownUrl = e.Url;
        StatusLabel.Text = e.Url;
    }

    async void OnApplySessionClicked(object? sender, EventArgs e)
    {
        try
        {
            var cookies = await ExtractWebViewCookiesAsync();
            if (cookies.Count == 0)
            {
                await DisplayAlert("Rutracker", "Cookie не найдены. Сначала выполните вход в WebView.", "OK");
                return;
            }

            var mirror = BuildForumBaseFromUrl(_lastKnownUrl, Preferences.Get("rt_mirror", Session.Rutracker.BaseForumUrl));
            var proxy = BuildProxyFromPreferences();

            var client = new RutrackerClient(mirror, proxy);
            client.ImportCookies(cookies);
            Session.ReplaceRutracker(client);

            if (!await ValidateSessionAsync(client))
            {
                var cookieNames = string.Join(", ", cookies.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase));
                await DisplayAlert("Rutracker", $"Сессия не применена. Cookie: {cookieNames}", "OK");
                return;
            }

            StatusLabel.Text = "Сессия применена.";
            await DisplayAlert("Rutracker", "Вход через WebView успешно применён.", "OK");
            await Shell.Current.GoToAsync("//search");
        }
        catch (Exception ex)
        {
            StatusLabel.Text = ex.Message;
            await DisplayAlert("Ошибка", ex.Message, "OK");
        }
    }

    static string BuildLoginUrl()
    {
        var mirror = Preferences.Get("rt_mirror", "https://rutracker.org/forum/");
        if (!mirror.EndsWith('/'))
            mirror += "/";
        if (!mirror.Contains("/forum/", StringComparison.OrdinalIgnoreCase))
            mirror = mirror.TrimEnd('/') + "/forum/";
        return new Uri(new Uri(mirror), "login.php").ToString();
    }

    static string BuildForumBaseFromUrl(string? anyUrl, string fallback)
    {
        if (Uri.TryCreate(anyUrl, UriKind.Absolute, out var uri))
        {
            var root = $"{uri.Scheme}://{uri.Host}/forum/";
            return root;
        }

        return fallback;
    }

    static IWebProxy? BuildProxyFromPreferences()
    {
        var px = Preferences.Get("rt_proxy", "").Trim();
        if (string.IsNullOrEmpty(px))
            return null;
        if (!px.Contains("://", StringComparison.Ordinal))
            px = "http://" + px;
        if (!Uri.TryCreate(px, UriKind.Absolute, out var proxyUri))
            return null;
        return new WebProxy(proxyUri);
    }

    async Task<IReadOnlyList<Cookie>> ExtractWebViewCookiesAsync()
    {
#if WINDOWS
        if (LoginWebView.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.WebView2 nativeView &&
            nativeView.CoreWebView2 is not null)
        {
            var loginUri = new Uri(BuildLoginUrl());
            var targetUri = Uri.TryCreate(_lastKnownUrl, UriKind.Absolute, out var parsed) ? parsed : loginUri;

            // Важно: запрашиваем cookie не только по host, но и по /forum/,
            // иначе path-scoped cookie (например, bb_session с path=/forum/) не вернутся.
            var candidates = new[]
            {
                $"{targetUri.Scheme}://{targetUri.Host}/forum/",
                $"{targetUri.Scheme}://{targetUri.Host}/forum/login.php",
                targetUri.ToString(),
                loginUri.ToString(),
            }.Distinct(StringComparer.OrdinalIgnoreCase);

            var dedup = new Dictionary<string, Cookie>(StringComparer.OrdinalIgnoreCase);
            foreach (var url in candidates)
            {
                var nativeCookies = await nativeView.CoreWebView2.CookieManager.GetCookiesAsync(url);
                foreach (var c in nativeCookies)
                {
                    if (string.IsNullOrWhiteSpace(c.Name))
                        continue;

                    var cookie = new Cookie(c.Name, c.Value, string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path, c.Domain)
                    {
                        HttpOnly = c.IsHttpOnly,
                        Secure = c.IsSecure,
                    };
                    var key = $"{cookie.Name}|{cookie.Domain}|{cookie.Path}";
                    dedup[key] = cookie;
                }
            }

            return dedup.Values.ToList();
        }

        throw new InvalidOperationException("WebView ещё не инициализирован. Откройте страницу логина и попробуйте снова.");
#elif ANDROID
        await Task.CompletedTask;

        var loginUri = new Uri(BuildLoginUrl());
        var targetUri = Uri.TryCreate(_lastKnownUrl, UriKind.Absolute, out var parsed) ? parsed : loginUri;

        // На Android CookieManager возвращает строку "name=value; name2=value2"
        // для конкретного URL. Проверяем несколько URL, чтобы захватить path-scoped cookie.
        var candidates = new[]
        {
            $"{targetUri.Scheme}://{targetUri.Host}/forum/",
            $"{targetUri.Scheme}://{targetUri.Host}/forum/login.php",
            targetUri.ToString(),
            loginUri.ToString(),
        }.Distinct(StringComparer.OrdinalIgnoreCase);

        var dedup = new Dictionary<string, Cookie>(StringComparer.OrdinalIgnoreCase);
        foreach (var url in candidates)
        {
            var cookieHeader = Android.Webkit.CookieManager.Instance?.GetCookie(url);
            if (string.IsNullOrWhiteSpace(cookieHeader))
                continue;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                continue;

            foreach (var cookie in ParseAndroidCookieHeader(cookieHeader, uri))
            {
                var key = $"{cookie.Name}|{cookie.Domain}|{cookie.Path}";
                dedup[key] = cookie;
            }
        }

        return dedup.Values.ToList();
#else
        await Task.CompletedTask;
        throw new NotSupportedException("Перенос cookie из WebView в этом билде поддерживается только на Windows и Android.");
#endif
    }

    static async Task<bool> ValidateSessionAsync(RutrackerClient client)
    {
        if (client.IsLoggedIn())
            return true;

        try
        {
            _ = await client.SearchAsync("test");
            return true;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Сессия устарела", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
    }

#if ANDROID
    static IEnumerable<Cookie> ParseAndroidCookieHeader(string cookieHeader, Uri sourceUri)
    {
        var host = sourceUri.Host;
        var candidatePaths = new[] { "/forum/", "/" };

        foreach (var rawPart in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equalsIdx = rawPart.IndexOf('=');
            if (equalsIdx <= 0 || equalsIdx == rawPart.Length - 1)
                continue;

            var name = rawPart[..equalsIdx].Trim();
            var value = rawPart[(equalsIdx + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(name))
                continue;

            foreach (var path in candidatePaths)
            {
                yield return new Cookie(name, value, path, host);
            }
        }
    }
#endif
}
