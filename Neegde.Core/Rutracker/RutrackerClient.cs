using System.Net;
using System.Text;
using HtmlAgilityPack;

namespace Neegde.Core.Rutracker;

/// <summary>
/// Клиент Rutracker: зеркало, опциональный HTTP-прокси, логин, поиск, скачивание .torrent.
/// Ответы форума декодируются как windows-1251.
/// </summary>
public sealed class RutrackerClient : IDisposable
{
    static readonly Lock EncodingInitLock = new();
    static Encoding? _win1251;

    /// <summary>
    /// Без <see cref="Encoding.RegisterProvider"/> кодировка 1251 на Android/iOS и в части рантаймов недоступна —
    /// статическое поле <c>Encoding.GetEncoding(1251)</c> давало «type initializer threw».
    /// </summary>
    static Encoding Win1251
    {
        get
        {
            if (_win1251 is not null)
                return _win1251;
            lock (EncodingInitLock)
            {
                if (_win1251 is not null)
                    return _win1251;
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _win1251 = Encoding.GetEncoding(1251);
                return _win1251;
            }
        }
    }

    readonly HttpClientHandler _handler;
    readonly HttpClient _http;

    public RutrackerClient(string baseForumUrl = "https://rutracker.org/forum/", IWebProxy? proxy = null, TimeSpan? requestTimeout = null)
    {
        BaseForumUrl = NormalizeBaseUrl(baseForumUrl);
        _handler = new HttpClientHandler
        {
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
        };
        if (proxy is not null)
            _handler.Proxy = proxy;
        _http = new HttpClient(_handler)
        {
            Timeout = requestTimeout ?? TimeSpan.FromMinutes(5),
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    }

    public string BaseForumUrl { get; private set; }

    /// <summary>Сменить зеркало (корень с /forum/).</summary>
    public void SetBaseForumUrl(string baseForumUrl)
    {
        BaseForumUrl = NormalizeBaseUrl(baseForumUrl);
    }

    public void Dispose()
    {
        _http.Dispose();
        _handler.Dispose();
    }

    /// <summary>Загрузить страницу входа и отправить логин/пароль (включая скрытые поля формы).</summary>
    public async Task LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        var loginPageUrl = Combine(BaseForumUrl, "login.php");
        byte[] pageBytes;
        try
        {
            pageBytes = await _http.GetByteArrayAsync(loginPageUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Таймаут или обрыв соединения при загрузке страницы входа (проверьте сеть, зеркало и прокси).", ex);
        }

        var pageHtml = Win1251.GetString(pageBytes);

        var doc = new HtmlDocument();
        doc.LoadHtml(pageHtml);

        var form = doc.GetElementbyId("login-form-login")
            ?? doc.DocumentNode.SelectSingleNode("//form[contains(@action,'login.php')]")
            ?? throw new InvalidOperationException("Не найдена форма входа Rutracker.");

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in form.SelectNodes(".//input[@name]") ?? Enumerable.Empty<HtmlNode>())
        {
            var name = input.GetAttributeValue("name", "");
            if (string.IsNullOrEmpty(name))
                continue;
            var type = input.GetAttributeValue("type", "").ToLowerInvariant();
            if (type == "submit" || type == "button")
                continue;
            fields[name] = input.GetAttributeValue("value", "");
        }

        fields["login_username"] = username;
        fields["login_password"] = password;
        if (!fields.ContainsKey("login"))
            fields["login"] = "Вход";

        using var content = new FormUrlEncodedContent(fields);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded")
        {
            CharSet = "utf-8",
        };

        using var post = new HttpRequestMessage(HttpMethod.Post, loginPageUrl) { Content = content };
        try
        {
            using var resp = await _http.SendAsync(post, cancellationToken).ConfigureAwait(false);
            _ = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Таймаут или обрыв соединения при отправке логина.", ex);
        }

        if (!IsLoggedIn())
            throw new InvalidOperationException("Вход не удался: проверьте логин, пароль или капчу на сайте.");
    }

    public bool IsLoggedIn()
    {
        var uri = new Uri(BaseForumUrl);
        return _handler.CookieContainer.GetCookies(uri).Cast<Cookie>().Any(c =>
            c.Name.Equals("bb_session", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Импортировать cookies (например, после ручного входа через WebView).</summary>
    public void ImportCookies(IEnumerable<Cookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        var forumUri = new Uri(BaseForumUrl);
        foreach (var cookie in cookies)
        {
            if (string.IsNullOrWhiteSpace(cookie.Name))
                continue;

            var normalized = new Cookie(cookie.Name, cookie.Value, string.IsNullOrWhiteSpace(cookie.Path) ? "/" : cookie.Path)
            {
                Domain = string.IsNullOrWhiteSpace(cookie.Domain) ? forumUri.Host : cookie.Domain,
                HttpOnly = cookie.HttpOnly,
                Secure = cookie.Secure,
            };

            try
            {
                _handler.CookieContainer.Add(normalized);
            }
            catch (CookieException)
            {
                // Фолбэк для "кривых" доменов (например, с ведущей точкой или без) из внешних источников.
                _handler.CookieContainer.Add(forumUri, normalized);
            }
        }
    }

    public async Task<IReadOnlyList<RutrackerSearchResult>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        var url = Combine(BaseForumUrl, $"tracker.php?nm={Uri.EscapeDataString(query)}");
        byte[] bytes;
        try
        {
            bytes = await _http.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Таймаут или обрыв соединения при поиске.", ex);
        }

        var html = Win1251.GetString(bytes);

        if (html.Contains("name=\"login_username\"", StringComparison.Ordinal))
            throw new InvalidOperationException("Сессия устарела — войдите снова в настройках.");

        if (!html.Contains("tor-tbl", StringComparison.Ordinal))
            return [];

        var doc = new HtmlDocument();
        doc.LoadHtml(html);

        var table = doc.GetElementbyId("tor-tbl")
            ?? doc.DocumentNode.SelectSingleNode("//table[@id='tor-tbl']");
        if (table is null)
            return [];

        var list = new List<RutrackerSearchResult>();
        var seen = new HashSet<int>();

        foreach (var tr in table.SelectNodes(".//tr") ?? Enumerable.Empty<HtmlNode>())
        {
            var rowClass = tr.GetAttributeValue("class", "");
            if (!rowClass.Contains("tCenter", StringComparison.OrdinalIgnoreCase)
                && !rowClass.Contains("hl-tr", StringComparison.OrdinalIgnoreCase))
                continue;

            var link = tr.SelectSingleNode(".//a[contains(@href,'viewtopic.php?t=')]");
            if (link is null)
                continue;

            var href = link.GetAttributeValue("href", "");
            var id = ExtractTopicId(href);
            if (id is null || !seen.Add(id.Value))
                continue;

            var title = WebUtility.HtmlDecode(link.InnerText).Trim();
            if (title.Length < 3)
                continue;

            var category = ExtractCategoryFromRow(tr);
            if (!RutrackerMusicCategoryFilter.IsMusicCategory(category))
                continue;

            var seeders = ExtractSeedersFromRow(tr);
            var sizeText = ExtractTorSizeText(tr);
            var seedsText = seeders > 0 ? seeders.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            var coverUrl = ExtractCoverUrlFromRow(tr, BaseForumUrl);
            list.Add(new RutrackerSearchResult(id.Value, title, category, seeders, sizeText, seedsText, coverUrl));
        }

        list.Sort((a, b) => b.Seeders.CompareTo(a.Seeders));
        return list;
    }

    static string? ExtractCategoryFromRow(HtmlNode tr)
    {
        foreach (var td in tr.SelectNodes("./td") ?? Enumerable.Empty<HtmlNode>())
        {
            var tokens = td.GetAttributeValue("class", "")
                .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var hasGenF = tokens.Any(t => t.Equals("gen-f", StringComparison.OrdinalIgnoreCase));
            var hasGen = tokens.Any(t => t.Equals("gen", StringComparison.OrdinalIgnoreCase));
            var hasF = tokens.Any(t => t.Equals("f", StringComparison.OrdinalIgnoreCase));
            if (hasGenF || (hasGen && hasF))
            {
                var t = WebUtility.HtmlDecode(td.InnerText).Trim();
                if (t.Length > 0)
                    return CollapseWs(t);
            }
        }

        var forumLink = tr.SelectSingleNode(".//a[contains(@href,'viewforum.php')]");
        if (forumLink is not null)
        {
            var t = WebUtility.HtmlDecode(forumLink.InnerText).Trim();
            if (t.Length > 0)
                return CollapseWs(t);
        }

        return null;
    }

    static long ExtractSeedersFromRow(HtmlNode tr)
    {
        foreach (var node in tr.SelectNodes(".//td") ?? Enumerable.Empty<HtmlNode>())
        {
            var c = node.GetAttributeValue("class", "");
            if (!c.Contains("seedmed", StringComparison.OrdinalIgnoreCase))
                continue;
            if (TryParseDigits(WebUtility.HtmlDecode(node.InnerText), out var n))
                return n;
        }

        foreach (var b in tr.SelectNodes(".//b") ?? Enumerable.Empty<HtmlNode>())
        {
            var c = b.GetAttributeValue("class", "");
            if (!c.Contains("seedmed", StringComparison.OrdinalIgnoreCase))
                continue;
            if (TryParseDigits(WebUtility.HtmlDecode(b.InnerText), out var n))
                return n;
        }

        return 0;
    }

    static string? ExtractTorSizeText(HtmlNode tr)
    {
        var node = tr.SelectSingleNode(".//*[contains(@class,'tor-size')]");
        if (node is null)
            return null;
        var t = WebUtility.HtmlDecode(node.InnerText).Trim();
        return t.Length > 0 ? CollapseWs(t) : null;
    }

    static string? ExtractCoverUrlFromRow(HtmlNode tr, string baseUrl)
    {
        var imageNode = tr.SelectSingleNode(".//img[@src]");
        if (imageNode is null)
            return null;

        var src = imageNode.GetAttributeValue("src", "").Trim();
        if (src.Length == 0)
            return null;

        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            return Combine(baseUrl, src);
        }
        catch
        {
            return null;
        }
    }

    static bool TryParseDigits(string? s, out long value)
    {
        value = 0;
        if (string.IsNullOrEmpty(s))
            return false;
        var digits = new string(s.Where(char.IsDigit).ToArray());
        return long.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    static string CollapseWs(string s) =>
        string.Join(' ', s.Split([' ', '\t', '\r', '\n', '\u00a0'], StringSplitOptions.RemoveEmptyEntries));

    public async Task<byte[]> DownloadTorrentFileAsync(int topicId, CancellationToken cancellationToken = default)
    {
        if (!IsLoggedIn())
            throw new InvalidOperationException("Нужна сессия: выполните LoginAsync.");

        var url = Combine(BaseForumUrl, $"dl.php?t={topicId}");
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        byte[] data;
        try
        {
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            data = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Таймаут или обрыв соединения при скачивании .torrent.", ex);
        }
        if (data.Length < 100 || data[0] != 'd')
            throw new InvalidOperationException("Ответ не похож на .torrent (нужна авторизация или другая ошибка).");
        return data;
    }

    static int? ExtractTopicId(string href)
    {
        var idx = href.IndexOf("t=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return null;
        idx += 2;
        var end = idx;
        while (end < href.Length && char.IsDigit(href[end]))
            end++;
        if (end == idx)
            return null;
        return int.Parse(href.AsSpan(idx, end - idx), System.Globalization.CultureInfo.InvariantCulture);
    }

    static string NormalizeBaseUrl(string url)
    {
        url = url.Trim();
        if (!url.EndsWith('/'))
            url += "/";
        if (!url.Contains("/forum/", StringComparison.OrdinalIgnoreCase))
        {
            if (url.EndsWith("forum", StringComparison.OrdinalIgnoreCase))
                url += "/";
            else if (!url.Contains("forum", StringComparison.OrdinalIgnoreCase))
                url = url.TrimEnd('/') + "/forum/";
        }

        return url;
    }

    static string Combine(string root, string relative)
    {
        if (relative.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return relative;
        if (relative.StartsWith('/'))
            return new Uri(new Uri(root), relative).ToString();
        return root + relative.TrimStart('/');
    }
}
