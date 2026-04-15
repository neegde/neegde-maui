using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Streaming;

namespace Neegde.Core;

/// <summary>
/// Клиент MonoTorrent: streaming piece picker, HTTP с Range через встроенный <see cref="HttpListener"/> в <see cref="IHttpStream"/>.
/// </summary>
public sealed class NeegdeTorrentClient : IAsyncDisposable
{
    readonly string _downloadsRoot;
    readonly ConcurrentDictionary<string, NeegdeTorrentHandle> _handles = new();
    readonly Dictionary<NeegdeTorrentHandle, IHttpStream?> _activeHttp = new();
    readonly Dictionary<string, IHttpStream?> _preparedHttp = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock _httpLock = new();

    ClientEngine? _engine;
    bool _disposed;

    public NeegdeTorrentClient(string downloadsRoot)
    {
        _downloadsRoot = string.IsNullOrWhiteSpace(downloadsRoot)
            ? throw new ArgumentException("Downloads root required.", nameof(downloadsRoot))
            : Path.GetFullPath(downloadsRoot);
    }

    public ClientEngine? Engine => _engine;

    public async Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_engine is not null)
            return;

        Directory.CreateDirectory(_downloadsRoot);
        var cacheRoot = Path.Combine(_downloadsRoot, ".cache");
        Directory.CreateDirectory(cacheRoot);

        var port = GetFreeTcpPort();
        var settings = new EngineSettingsBuilder
        {
            // На Android дефолтный CacheDirectory может резолвиться в "/cache".
            // Явно направляем все internal cache-файлы в app-private директорию.
            CacheDirectory = cacheRoot,
            HttpStreamingPrefix = $"http://127.0.0.1:{port}/",
        }.ToSettings();

        _engine = new ClientEngine(settings);
        await _engine.StartAllAsync();
    }

    /// <summary>Добавить раздачу по magnet URI (включая magnet:?xt=urn:btih:...).</summary>
    public async Task<NeegdeTorrentHandle> AddMagnetStreamingAsync(string magnetUri, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        var engine = _engine ?? throw new InvalidOperationException("Engine not initialized.");

        var magnet = MagnetLink.Parse(magnetUri);
        var knownId = GetCanonicalId(magnet.InfoHashes.V1OrV2?.ToString(), magnetUri);
        if (!string.IsNullOrWhiteSpace(knownId) && _handles.TryGetValue(knownId, out var existing))
        {
            await EnsureStartedAsync(existing, cancellationToken).ConfigureAwait(false);
            return existing;
        }
        if (!string.IsNullOrWhiteSpace(knownId))
        {
            foreach (var candidate in _handles.Values)
            {
                if (HandleMatchesInfoHash(candidate, knownId))
                {
                    await EnsureStartedAsync(candidate, cancellationToken).ConfigureAwait(false);
                    return candidate;
                }
            }
        }

        var manager = await engine.AddStreamingAsync(magnet, _downloadsRoot).ConfigureAwait(false);

        await manager.WaitForMetadataAsync(cancellationToken).ConfigureAwait(false);
        await manager.StartAsync().ConfigureAwait(false);

        var id = GetCanonicalId(manager.InfoHashes.V1OrV2?.ToString(), magnetUri) ?? Guid.NewGuid().ToString("N");
        var handle = new NeegdeTorrentHandle(id, manager);
        _handles[id] = handle;
        return handle;
    }

    /// <summary>Добавить раздачу из содержимого .torrent файла.</summary>
    public async Task<NeegdeTorrentHandle> AddTorrentFileStreamingAsync(byte[] torrentFile, CancellationToken cancellationToken = default)
    {
        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        var engine = _engine ?? throw new InvalidOperationException("Engine not initialized.");

        var torrent = Torrent.Load(torrentFile);
        var knownId = GetCanonicalId(torrent.InfoHashes.V1OrV2?.ToString());
        if (!string.IsNullOrWhiteSpace(knownId) && _handles.TryGetValue(knownId, out var existingById))
        {
            await EnsureStartedAsync(existingById, cancellationToken).ConfigureAwait(false);
            return existingById;
        }
        if (!string.IsNullOrWhiteSpace(knownId))
        {
            foreach (var candidate in _handles.Values)
            {
                if (HandleMatchesInfoHash(candidate, knownId))
                {
                    await EnsureStartedAsync(candidate, cancellationToken).ConfigureAwait(false);
                    return candidate;
                }
            }
        }

        TorrentManager manager;
        try
        {
            manager = await engine.AddStreamingAsync(torrent, _downloadsRoot).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (
            !string.IsNullOrWhiteSpace(knownId) &&
            ex.Message.Contains("already been registered", StringComparison.OrdinalIgnoreCase))
        {
            if (_handles.TryGetValue(knownId, out var existing))
            {
                await EnsureStartedAsync(existing, cancellationToken).ConfigureAwait(false);
                return existing;
            }
            foreach (var candidate in _handles.Values)
            {
                if (HandleMatchesInfoHash(candidate, knownId))
                {
                    await EnsureStartedAsync(candidate, cancellationToken).ConfigureAwait(false);
                    return candidate;
                }
            }
            throw;
        }

        await manager.StartAsync().ConfigureAwait(false);

        var id = GetCanonicalId(manager.InfoHashes.V1OrV2?.ToString()) ?? Guid.NewGuid().ToString("N");
        var handle = new NeegdeTorrentHandle(id, manager);
        _handles[id] = handle;
        return handle;
    }

    public IReadOnlyList<ITorrentManagerFile> ListAudioFiles(NeegdeTorrentHandle handle)
    {
        ThrowIfDisposed();
        var mgr = handle.Manager;
        var files = mgr.Files;
        return files
            .Where(f => IsAudioExtension(Path.GetExtension(f.Path)))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<ITorrentManagerFile> ListAllFiles(NeegdeTorrentHandle handle)
    {
        ThrowIfDisposed();
        return handle.Manager.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Открывает HTTP-стрим для файла. Предыдущий стрим для этой раздачи освобождается.
    /// Возвращаемый URI передать в MediaElement.
    /// </summary>
    public async Task<Uri> CreatePlaybackUriAsync(NeegdeTorrentHandle handle, ITorrentManagerFile file, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var provider = handle.Manager.StreamProvider
            ?? throw new InvalidOperationException("StreamProvider is null; use Add*StreamingAsync.");
        var playbackFile = ResolveManagerFile(handle, file)
            ?? throw new InvalidOperationException("Выбранный трек не принадлежит активной раздаче.");
        var preparedKey = BuildPreparedKey(handle, playbackFile);
        IHttpStream? prepared = null;

        lock (_httpLock)
        {
            if (_preparedHttp.TryGetValue(preparedKey, out prepared))
                _preparedHttp.Remove(preparedKey);
        }

        lock (_httpLock)
        {
            if (_activeHttp.TryGetValue(handle, out var prev))
            {
                prev?.Dispose();
                _activeHttp.Remove(handle);
            }
        }

        var http = prepared ?? await provider.CreateHttpStreamAsync(playbackFile, prebuffer: false, cancellationToken).ConfigureAwait(false);
        lock (_httpLock)
            _activeHttp[handle] = http;

        if (!Uri.TryCreate(http.FullUri, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("Invalid FullUri from MonoTorrent: " + http.FullUri);
        return uri;
    }

    public async Task PreparePlaybackUriAsync(NeegdeTorrentHandle handle, ITorrentManagerFile file, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var provider = handle.Manager.StreamProvider
            ?? throw new InvalidOperationException("StreamProvider is null; use Add*StreamingAsync.");
        var playbackFile = ResolveManagerFile(handle, file)
            ?? throw new InvalidOperationException("Выбранный трек не принадлежит активной раздаче.");
        var key = BuildPreparedKey(handle, playbackFile);

        lock (_httpLock)
        {
            if (_preparedHttp.ContainsKey(key))
                return;
        }

        var prepared = await provider.CreateHttpStreamAsync(playbackFile, prebuffer: true, cancellationToken).ConfigureAwait(false);
        lock (_httpLock)
        {
            if (_preparedHttp.TryGetValue(key, out var prev))
                prev?.Dispose();
            _preparedHttp[key] = prepared;
        }
    }

    public void ReleasePlayback(NeegdeTorrentHandle handle)
    {
        lock (_httpLock)
        {
            if (_activeHttp.TryGetValue(handle, out var prev))
            {
                prev?.Dispose();
                _activeHttp.Remove(handle);
            }

            var prefix = handle.Id + "|";
            var keys = _preparedHttp.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var key in keys)
            {
                if (_preparedHttp.TryGetValue(key, out var prepared))
                    prepared?.Dispose();
                _preparedHttp.Remove(key);
            }
        }
    }

    public bool TryGetHandle(string infoHash, out NeegdeTorrentHandle handle)
        => _handles.TryGetValue(infoHash, out handle!);

    public bool TryFindHandleForFile(ITorrentManagerFile file, out NeegdeTorrentHandle handle)
    {
        handle = default!;
        foreach (var candidate in _handles.Values)
        {
            foreach (var managerFile in candidate.Manager.Files)
            {
                if (ReferenceEquals(managerFile, file))
                {
                    handle = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    public bool TryFindHandleForTrack(string infoHash, string filePath, out NeegdeTorrentHandle handle)
    {
        handle = default!;

        if (!string.IsNullOrWhiteSpace(infoHash) && _handles.TryGetValue(infoHash, out var byHash))
        {
            handle = byHash;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(infoHash))
        {
            foreach (var candidate in _handles.Values)
            {
                if (HandleMatchesInfoHash(candidate, infoHash))
                {
                    handle = candidate;
                    return true;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(filePath))
            return false;

        foreach (var candidate in _handles.Values)
        {
            foreach (var file in candidate.Manager.Files)
            {
                if (PathsEqual(file.Path, filePath))
                {
                    handle = candidate;
                    return true;
                }
            }
        }

        return false;
    }

    public bool HandleMatchesInfoHash(NeegdeTorrentHandle handle, string infoHash)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
            return false;

        if (string.Equals(handle.Id, infoHash, StringComparison.OrdinalIgnoreCase))
            return true;

        var left = ExtractHashTokens(handle.Id);
        var right = ExtractHashTokens(infoHash);
        if (right.Count == 0)
            return false;

        foreach (var token in left)
        {
            if (right.Contains(token))
                return true;
        }

        return false;
    }

    static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        var l = NormalizePath(left);
        var r = NormalizePath(right);
        if (string.Equals(l, r, StringComparison.OrdinalIgnoreCase))
            return true;

        return l.EndsWith("/" + r, StringComparison.OrdinalIgnoreCase)
            || r.EndsWith("/" + l, StringComparison.OrdinalIgnoreCase);
    }

    static string NormalizePath(string value)
        => value.Replace('\\', '/').Trim('/');

    static HashSet<string> ExtractHashTokens(string value)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(value))
            return tokens;

        foreach (var part in value.Split(['|', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = part.Trim();
            if (token.Length == 0)
                continue;

            if (token.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                var queryStart = token.IndexOf('?');
                if (queryStart >= 0 && queryStart < token.Length - 1)
                {
                    foreach (var queryPart in token[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!queryPart.StartsWith("xt=", StringComparison.OrdinalIgnoreCase))
                            continue;
                        var xtValue = Uri.UnescapeDataString(queryPart[3..]);
                        AddHashToken(xtValue, tokens);
                    }
                }
                continue;
            }

            AddHashToken(token, tokens);
        }

        return tokens;
    }

    static void AddHashToken(string token, HashSet<string> tokens)
    {
        if (string.IsNullOrWhiteSpace(token))
            return;

        token = token.Trim();
        if (token.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
        {
            token = token["urn:btih:".Length..];
            if (IsHexHash(token) || IsBase32Hash(token))
                tokens.Add(token.ToLowerInvariant());
            return;
        }

        if (token.StartsWith("urn:btmh:", StringComparison.OrdinalIgnoreCase))
        {
            token = token["urn:btmh:".Length..];
            if (IsHexMultihash(token))
                tokens.Add(token.ToLowerInvariant());
            return;
        }

        if (IsHexHash(token) || IsBase32Hash(token) || IsHexMultihash(token))
            tokens.Add(token.ToLowerInvariant());
    }

    static string? GetCanonicalId(params string?[] rawValues)
    {
        foreach (var raw in rawValues)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var tokens = ExtractHashTokens(raw);
            if (tokens.Count > 0)
            {
                return tokens
                    .OrderBy(GetHashPriority)
                    .ThenBy(static t => t, StringComparer.OrdinalIgnoreCase)
                    .First();
            }
        }

        return null;
    }

    static int GetHashPriority(string token)
    {
        if (IsHexHash(token) || IsBase32Hash(token))
            return 0;
        if (IsHexMultihash(token))
            return 1;
        return 2;
    }

    static bool IsHexHash(string token)
        => token.Length == 40 && token.All(Uri.IsHexDigit);

    static bool IsBase32Hash(string token)
    {
        if (token.Length != 32)
            return false;
        foreach (var ch in token)
        {
            var c = char.ToUpperInvariant(ch);
            if (!((c >= 'A' && c <= 'Z') || (c >= '2' && c <= '7')))
                return false;
        }

        return true;
    }

    static bool IsHexMultihash(string token)
    {
        if (token.Length < 8 || token.Length % 2 != 0)
            return false;
        return token.All(Uri.IsHexDigit);
    }

    static ITorrentManagerFile? ResolveManagerFile(NeegdeTorrentHandle handle, ITorrentManagerFile file)
    {
        foreach (var managerFile in handle.Manager.Files)
        {
            if (ReferenceEquals(managerFile, file))
                return managerFile;
        }

        foreach (var managerFile in handle.Manager.Files)
        {
            if (PathsEqual(managerFile.Path, file.Path))
                return managerFile;
        }

        return null;
    }

    static string BuildPreparedKey(NeegdeTorrentHandle handle, ITorrentManagerFile file)
        => $"{handle.Id}|{NormalizePath(file.Path)}";

    public async Task EnsureStartedAsync(NeegdeTorrentHandle handle, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        if (handle.Manager.State != TorrentState.Seeding && handle.Manager.State != TorrentState.Downloading)
            await handle.Manager.StartAsync().ConfigureAwait(false);
    }

    public async Task DeactivateAsync(NeegdeTorrentHandle handle, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ReleasePlayback(handle);
        cancellationToken.ThrowIfCancellationRequested();
        if (handle.Manager.State != TorrentState.Stopped && handle.Manager.State != TorrentState.Stopping)
            await handle.Manager.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    public async Task StopAndRemoveAsync(NeegdeTorrentHandle handle, bool deleteFiles = false, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ReleasePlayback(handle);

        var engine = _engine;
        if (engine is null)
            return;

        var mgr = handle.Manager;
        await mgr.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        var mode = deleteFiles ? RemoveMode.CacheDataOnly | RemoveMode.DownloadedDataOnly : RemoveMode.CacheDataOnly;
        await engine.RemoveAsync(mgr, mode).ConfigureAwait(false);

        _handles.TryRemove(handle.Id, out _);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        lock (_httpLock)
        {
            foreach (var s in _activeHttp.Values)
                s?.Dispose();
            _activeHttp.Clear();
            foreach (var s in _preparedHttp.Values)
                s?.Dispose();
            _preparedHttp.Clear();
        }

        if (_engine is { } engine)
        {
            try
            {
                await engine.StopAllAsync().ConfigureAwait(false);
                engine.Dispose();
            }
            catch
            {
                // ignored
            }

            _engine = null;
        }
    }

    void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(NeegdeTorrentClient));
    }

    static int GetFreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    static bool IsAudioExtension(string ext) =>
        ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".flac", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".opus", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".aac", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".wma", StringComparison.OrdinalIgnoreCase);
}
