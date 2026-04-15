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

        var port = GetFreeTcpPort();
        var settings = new EngineSettingsBuilder
        {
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
        var manager = await engine.AddStreamingAsync(magnet, _downloadsRoot).ConfigureAwait(false);

        await manager.WaitForMetadataAsync(cancellationToken).ConfigureAwait(false);
        await manager.StartAsync().ConfigureAwait(false);

        var id = manager.InfoHashes.V1OrV2?.ToString() ?? Guid.NewGuid().ToString("N");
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
        var manager = await engine.AddStreamingAsync(torrent, _downloadsRoot).ConfigureAwait(false);

        await manager.StartAsync().ConfigureAwait(false);

        var id = manager.InfoHashes.V1OrV2?.ToString() ?? Guid.NewGuid().ToString("N");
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

        lock (_httpLock)
        {
            if (_activeHttp.TryGetValue(handle, out var prev))
            {
                prev?.Dispose();
                _activeHttp.Remove(handle);
            }
        }

        // prebuffer:true заставляет MonoTorrent скачать первый и последний кусок файла до открытия HTTP
        // (seek к концу + read) — для больших lossless это минуты ожидания. Для воспроизведения с начала
        // достаточно prebuffer:false: плеер начнёт, как только подтянется начало файла.
        var http = await provider.CreateHttpStreamAsync(file, prebuffer: false, cancellationToken).ConfigureAwait(false);
        lock (_httpLock)
            _activeHttp[handle] = http;

        if (!Uri.TryCreate(http.FullUri, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("Invalid FullUri from MonoTorrent: " + http.FullUri);
        return uri;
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
        }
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
