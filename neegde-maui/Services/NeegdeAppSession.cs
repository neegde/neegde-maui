using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.ApplicationModel;
using MonoTorrent;
using Neegde.Core;
using Neegde.Core.Rutracker;
using System.Threading;

namespace neegde_maui.Services;

/// <summary>Состояние приложения: активная раздача, очередь, URI для плеера.</summary>
public sealed partial class NeegdeAppSession : ObservableObject
{
    readonly SemaphoreSlim _sessionGate = new(1, 1);
    readonly Dictionary<string, int> _topicIdByTorrentId = new(StringComparer.OrdinalIgnoreCase);
    readonly List<LikedTrackRow> _likedQueue = new();
    int _likedQueueIndex = -1;
    bool _isLikedQueueMode;
    int _isAutoNextInFlight;
    public NeegdeTorrentClient Torrents { get; }

    RutrackerClient _rutracker;
    public RutrackerClient Rutracker => _rutracker;

    [ObservableProperty] NeegdeTorrentHandle? _activeTorrent;
    [ObservableProperty] IReadOnlyList<ITorrentManagerFile>? _torrentFiles;
    [ObservableProperty] ITorrentManagerFile? _currentTrack;
    [ObservableProperty] string? _playbackUrl;
    [ObservableProperty] string _statusMessage = "";
    [ObservableProperty] int _maxCacheMegabytes = 1024;
    [ObservableProperty] string? _currentCoverUrl;
    [ObservableProperty] long _playbackPositionTicks;
    [ObservableProperty] long _playbackDurationTicks;
    [ObservableProperty] bool _isPlaybackPaused;

    public event Func<Task>? PlaybackToggleRequested;
    public event Func<TimeSpan, Task>? PlaybackSeekRequested;

    public ObservableCollection<ITorrentManagerFile> Queue { get; } = new();

    public NeegdeAppSession(NeegdeTorrentClient torrents)
    {
        Torrents = torrents;
        _rutracker = new RutrackerClient();
    }

    public void ReplaceRutracker(RutrackerClient client)
    {
        _rutracker.Dispose();
        _rutracker = client;
    }

    public async Task LoadTorrentFromRutrackerAsync(int topicId, CancellationToken cancellationToken = default)
    {
        await UpdateStateAsync(() => StatusMessage = "Скачивание .torrent…").ConfigureAwait(false);
        var bytes = await Rutracker.DownloadTorrentFileAsync(topicId, cancellationToken).ConfigureAwait(false);
        await UpdateStateAsync(() => StatusMessage = "Добавление в движок…").ConfigureAwait(false);
        var handle = await Torrents.AddTorrentFileStreamingAsync(bytes, cancellationToken).ConfigureAwait(false);
        RememberTopicId(handle, topicId);
        var files = Torrents.ListAudioFiles(handle);
        var cover = ResolveCoverPath(handle);
        var previous = await ReplaceActiveTorrentAsync(handle, files, $"Раздача: {files.Count} аудиофайлов", cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(cover))
            await UpdateStateAsync(() => CurrentCoverUrl = cover).ConfigureAwait(false);
        await RemovePreviousTorrentAsync(previous, handle, cancellationToken).ConfigureAwait(false);
    }

    public async Task LoadTorrentFromMagnetAsync(string magnet, CancellationToken cancellationToken = default)
    {
        await UpdateStateAsync(() => StatusMessage = "Magnet: метаданные…").ConfigureAwait(false);
        var handle = await Torrents.AddMagnetStreamingAsync(magnet, cancellationToken).ConfigureAwait(false);
        var files = Torrents.ListAudioFiles(handle);
        var cover = ResolveCoverPath(handle);
        var previous = await ReplaceActiveTorrentAsync(handle, files, $"Раздача: {files.Count} аудиофайлов", cancellationToken).ConfigureAwait(false);
        await UpdateStateAsync(() =>
        {
            if (!string.IsNullOrWhiteSpace(cover))
                CurrentCoverUrl = cover;
            else
                CurrentCoverUrl = null;
        }).ConfigureAwait(false);
        await RemovePreviousTorrentAsync(previous, handle, cancellationToken).ConfigureAwait(false);
    }

    async Task<NeegdeTorrentHandle?> ReplaceActiveTorrentAsync(
        NeegdeTorrentHandle handle,
        IReadOnlyList<ITorrentManagerFile> files,
        string statusMessage,
        CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            NeegdeTorrentHandle? previous = null;
            await UpdateStateAsync(() =>
            {
                previous = ActiveTorrent;
                if (previous is not null)
                    Torrents.ReleasePlayback(previous);

                ActiveTorrent = handle;
                CurrentTrack = null;
                PlaybackUrl = null;
                TorrentFiles = null;
                Queue.Clear();

                TorrentFiles = files;
                foreach (var f in files)
                    Queue.Add(f);
                StatusMessage = statusMessage;
            }).ConfigureAwait(false);

            return previous;
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public async Task PlayFileAsync(
        ITorrentManagerFile file,
        CancellationToken cancellationToken = default,
        bool keepLikedQueueMode = false)
    {
        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!keepLikedQueueMode)
                ResetLikedQueueMode();

            var activeTorrent = ActiveTorrent ?? throw new InvalidOperationException("Нет активной раздачи.");
            var targetTorrent = activeTorrent;
            if (Torrents.TryFindHandleForFile(file, out var byReference))
            {
                targetTorrent = byReference;
            }
            else if (Torrents.TryFindHandleForTrack(string.Empty, file.Path, out var byPath))
            {
                targetTorrent = byPath;
            }

            if (!ReferenceEquals(activeTorrent, targetTorrent))
            {
                await Torrents.EnsureStartedAsync(targetTorrent, cancellationToken).ConfigureAwait(false);
                var files = Torrents.ListAudioFiles(targetTorrent);
                var previous = activeTorrent;
                await UpdateStateAsync(() =>
                {
                    ActiveTorrent = targetTorrent;
                    CurrentTrack = null;
                    PlaybackUrl = null;
                    TorrentFiles = files;
                    Queue.Clear();
                    foreach (var f in files)
                        Queue.Add(f);
                    StatusMessage = $"Раздача: {files.Count} аудиофайлов";
                }).ConfigureAwait(false);
                await RemovePreviousTorrentAsync(previous, targetTorrent, cancellationToken).ConfigureAwait(false);
                activeTorrent = targetTorrent;
            }
            else
            {
                await Torrents.EnsureStartedAsync(activeTorrent, cancellationToken).ConfigureAwait(false);
            }

            var playbackFile = ResolveFileForActiveTorrent(file, activeTorrent)
                ?? FindTrackForPlayback(activeTorrent, file.Path);

            if (playbackFile is null)
                throw new InvalidOperationException(
                    $"Выбранный трек недоступен в раздаче. Active={activeTorrent.Id}; Path={file.Path}");

            Torrents.ReleasePlayback(activeTorrent);
            await UpdateStateAsync(() =>
            {
                CurrentTrack = playbackFile;
                StatusMessage = "Подготовка HTTP-стрима…";
            }).ConfigureAwait(false);

            var uri = await Torrents.CreatePlaybackUriAsync(activeTorrent, playbackFile, cancellationToken).ConfigureAwait(false);
            var cover = ResolveCoverPath(activeTorrent);
            await UpdateStateAsync(() =>
            {
                PlaybackUrl = uri.ToString();
                StatusMessage = "Воспроизведение";
                IsPlaybackPaused = false;
                if (!string.IsNullOrWhiteSpace(cover))
                    CurrentCoverUrl = cover;
            }).ConfigureAwait(false);

            _ = PrepareNextTrackInBackgroundAsync(activeTorrent, playbackFile, cancellationToken);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    [RelayCommand]
    public async Task PlayNextAsync(CancellationToken cancellationToken = default)
    {
        if (!_isLikedQueueMode)
            await TryActivateLikedQueueModeForCurrentTrackAsync(cancellationToken).ConfigureAwait(false);

        if (_isLikedQueueMode)
        {
            if (await TryPlayLikedByOffsetAsync(+1, cancellationToken).ConfigureAwait(false))
                return;
        }

        if (Queue.Count == 0 || CurrentTrack is null)
            return;
        var idx = Queue.IndexOf(CurrentTrack);
        if (idx < 0 || idx >= Queue.Count - 1)
            return;
        await PlayFileAsync(Queue[idx + 1], cancellationToken).ConfigureAwait(false);
    }

    public async Task PlayNextFromPlaybackAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _isAutoNextInFlight, 1) == 1)
            return;

        try
        {
            await PlayNextAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Exchange(ref _isAutoNextInFlight, 0);
        }
    }

    [RelayCommand]
    public async Task PlayPreviousAsync(CancellationToken cancellationToken = default)
    {
        if (!_isLikedQueueMode)
            await TryActivateLikedQueueModeForCurrentTrackAsync(cancellationToken).ConfigureAwait(false);

        if (_isLikedQueueMode)
        {
            if (await TryPlayLikedByOffsetAsync(-1, cancellationToken).ConfigureAwait(false))
                return;
        }

        if (Queue.Count == 0 || CurrentTrack is null)
            return;
        var idx = Queue.IndexOf(CurrentTrack);
        if (idx <= 0)
            return;
        await PlayFileAsync(Queue[idx - 1], cancellationToken).ConfigureAwait(false);
    }

    public async Task PlayLikedFromActiveQueueAsync(
        string infoHash,
        string filePath,
        int? topicId,
        IReadOnlyList<LikedTrackRow>? likedQueue = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
            throw new InvalidOperationException("Некорректный идентификатор раздачи.");
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidOperationException("Некорректный путь трека.");

        var queueSnapshot = await ResolveLikedQueueAsync(likedQueue, cancellationToken).ConfigureAwait(false);
        if (queueSnapshot.Count == 0)
            throw new InvalidOperationException("Лайкнутые треки отсутствуют.");

        var likedIndex = FindLikedIndex(queueSnapshot, infoHash, filePath);
        if (likedIndex < 0)
            throw new InvalidOperationException("Трек не найден в списке лайков.");

        _likedQueue.Clear();
        _likedQueue.AddRange(queueSnapshot);
        _likedQueueIndex = likedIndex;
        _isLikedQueueMode = true;

        if (!Torrents.TryFindHandleForTrack(infoHash, filePath, out var likedHandle))
        {
            if (topicId is int topic)
            {
                await LoadTorrentFromRutrackerAsync(topic, cancellationToken).ConfigureAwait(false);
                likedHandle = ActiveTorrent ?? throw new InvalidOperationException("Не удалось загрузить раздачу по TopicId.");
            }
            else
            {
                if (!TryBuildMagnetFromInfoHash(infoHash, out var magnet))
                    throw new InvalidOperationException("Не удалось восстановить раздачу из лайка: повреждён идентификатор.");
                likedHandle = await Torrents.AddMagnetStreamingAsync(magnet, cancellationToken).ConfigureAwait(false);
            }
        }

        await Torrents.EnsureStartedAsync(likedHandle, cancellationToken).ConfigureAwait(false);

        var hasDifferentContext = ActiveTorrent is null || !ReferenceEquals(ActiveTorrent, likedHandle);
        if (hasDifferentContext)
            await UpdateStateAsync(() => CurrentCoverUrl = null).ConfigureAwait(false);

        // При выборе из лайков всегда актуализируем очередь от раздачи трека.
        // Это гарантирует, что контекст старой раздачи полностью сброшен.
        var files = Torrents.ListAudioFiles(likedHandle);
        if (hasDifferentContext || Queue.Count == 0 || CurrentTrack is null)
        {
            var previous = await ReplaceActiveTorrentAsync(likedHandle, files, $"Раздача: {files.Count} аудиофайлов", cancellationToken).ConfigureAwait(false);
            await RemovePreviousTorrentAsync(previous, likedHandle, cancellationToken).ConfigureAwait(false);
        }

        var match = FindTrackForPlayback(likedHandle, filePath);

        if (match is null)
            throw new InvalidOperationException("Трек не найден в выбранной раздаче.");

        await PlayFileAsync(match, cancellationToken, keepLikedQueueMode: true).ConfigureAwait(false);
    }

    public void NotifyPlaybackPosition(long positionTicks)
    {
        PlaybackPositionTicks = positionTicks;
    }

    public void NotifyPlaybackDuration(long durationTicks)
    {
        PlaybackDurationTicks = durationTicks;
    }

    public void NotifyPlaybackPaused(bool paused)
    {
        IsPlaybackPaused = paused;
    }

    public async Task TogglePlaybackAsync()
    {
        var handler = PlaybackToggleRequested;
        if (handler is null)
            throw new InvalidOperationException("Управление воспроизведением недоступно до открытия плеера.");

        await handler.Invoke().ConfigureAwait(false);
    }

    public async Task SeekPlaybackAsync(TimeSpan targetPosition)
    {
        if (targetPosition < TimeSpan.Zero)
            targetPosition = TimeSpan.Zero;

        var handler = PlaybackSeekRequested;
        if (handler is null)
            throw new InvalidOperationException("Перемотка недоступна до открытия плеера.");

        await handler.Invoke(targetPosition).ConfigureAwait(false);
    }

    public async Task ToggleLikeCurrentAsync(LikedTracksStore likes, CancellationToken cancellationToken = default)
    {
        if (CurrentTrack is null || ActiveTorrent is null)
            return;
        var hash = ActiveTorrent.Id;
        var title = Path.GetFileName(CurrentTrack.Path);
        var topicId = TryGetTopicId(ActiveTorrent, out var knownTopicId) ? knownTopicId : (int?)null;
        await likes.ToggleAsync(hash, CurrentTrack.Path, title, topicId, cancellationToken).ConfigureAwait(false);
    }

    public Task ExportCurrentViaShareAsync()
    {
        if (CurrentTrack is null)
            throw new InvalidOperationException("Нет текущего трека.");
        if (!File.Exists(CurrentTrack.FullPath))
            throw new InvalidOperationException("Файл ещё не скачан на диск целиком — подождите загрузки.");

        return Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = Path.GetFileName(CurrentTrack.Path),
            File = new ShareFile(CurrentTrack.FullPath),
        });
    }

    static Task UpdateStateAsync(Action update)
    {
        if (MainThread.IsMainThread)
        {
            update();
            return Task.CompletedTask;
        }

        return MainThread.InvokeOnMainThreadAsync(update);
    }

    async Task RemovePreviousTorrentAsync(NeegdeTorrentHandle? previous, NeegdeTorrentHandle current, CancellationToken cancellationToken)
    {
        if (previous is null || ReferenceEquals(previous, current))
            return;

        try
        {
            await Torrents.DeactivateAsync(previous, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Старая раздача уже могла быть остановлена ранее, не блокируем старт новой.
        }
    }

    void RememberTopicId(NeegdeTorrentHandle handle, int topicId)
    {
        if (topicId <= 0 || string.IsNullOrWhiteSpace(handle.Id))
            return;
        _topicIdByTorrentId[handle.Id] = topicId;
    }

    bool TryGetTopicId(NeegdeTorrentHandle handle, out int topicId)
    {
        topicId = 0;
        if (string.IsNullOrWhiteSpace(handle.Id))
            return false;
        return _topicIdByTorrentId.TryGetValue(handle.Id, out topicId);
    }

    static ITorrentManagerFile? ResolveFileForActiveTorrent(ITorrentManagerFile file, NeegdeTorrentHandle activeTorrent)
    {
        foreach (var managerFile in activeTorrent.Manager.Files)
        {
            if (ReferenceEquals(managerFile, file))
                return managerFile;
        }

        return FindTrackByPath(activeTorrent, file.Path);
    }

    static ITorrentManagerFile? FindTrackByPath(NeegdeTorrentHandle activeTorrent, string filePath)
    {
        foreach (var managerFile in activeTorrent.Manager.Files)
        {
            if (PathsEqual(managerFile.Path, filePath))
                return managerFile;
        }

        return null;
    }

    static ITorrentManagerFile? FindTrackForPlayback(NeegdeTorrentHandle handle, string filePath)
    {
        var byPath = FindTrackByPath(handle, filePath);
        if (byPath is not null)
            return byPath;

        var likedName = Path.GetFileName(NormalizePath(filePath));
        if (string.IsNullOrWhiteSpace(likedName))
            return null;

        foreach (var managerFile in handle.Manager.Files)
        {
            var currentName = Path.GetFileName(NormalizePath(managerFile.Path));
            if (string.Equals(currentName, likedName, StringComparison.OrdinalIgnoreCase))
                return managerFile;
        }

        return null;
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

    static bool TryBuildMagnetFromInfoHash(string infoHash, out string magnet)
    {
        magnet = string.Empty;
        if (string.IsNullOrWhiteSpace(infoHash))
            return false;

        var xtParts = new List<string>();
        foreach (var part in infoHash.Split(['|', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = part.Trim();
            if (token.Length == 0)
                continue;

            if (token.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            {
                magnet = token;
                return true;
            }

            if (token.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("urn:btmh:", StringComparison.OrdinalIgnoreCase))
            {
                xtParts.Add(token);
                continue;
            }

            if (token.Length == 40 && token.All(Uri.IsHexDigit))
            {
                xtParts.Add($"urn:btih:{token}");
                continue;
            }

            // Base32 infohash (legacy btih format).
            if (token.Length == 32 && token.All(IsBase32Char))
            {
                xtParts.Add($"urn:btih:{token}");
                continue;
            }
        }

        if (xtParts.Count == 0)
            return false;

        magnet = "magnet:?" + string.Join("&", xtParts.Select(static x => $"xt={Uri.EscapeDataString(x)}"));
        return true;
    }

    static bool IsBase32Char(char c)
    {
        c = char.ToUpperInvariant(c);
        return (c >= 'A' && c <= 'Z') || (c >= '2' && c <= '7');
    }

    static string? ResolveCoverPath(NeegdeTorrentHandle handle)
    {
        foreach (var file in handle.Manager.Files)
        {
            var name = Path.GetFileName(file.Path);
            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (!IsCoverFileName(name))
                continue;

            var fullPath = file.FullPath;
            if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath))
                return fullPath;
        }

        return null;
    }

    static bool IsCoverFileName(string name)
    {
        var normalized = name.Trim().ToLowerInvariant();
        return normalized is "cover.jpg"
            or "cover.jpeg"
            or "cover.png"
            or "cover.webp"
            or "folder.jpg"
            or "folder.jpeg"
            or "folder.png";
    }

    async Task<IReadOnlyList<LikedTrackRow>> ResolveLikedQueueAsync(IReadOnlyList<LikedTrackRow>? likedQueue, CancellationToken cancellationToken)
    {
        if (likedQueue is not null)
            return likedQueue;

        var likesStore = neegde_maui.NeegdeMauiServices.Get<LikedTracksStore>();
        return await likesStore.GetAllAsync(cancellationToken).ConfigureAwait(false);
    }

    static int FindLikedIndex(IReadOnlyList<LikedTrackRow> rows, string infoHash, string filePath)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (string.Equals(row.InfoHash, infoHash, StringComparison.OrdinalIgnoreCase)
                && PathsEqual(row.FilePath, filePath))
            {
                return i;
            }
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (PathsEqual(row.FilePath, filePath))
                return i;
        }

        return -1;
    }

    async Task<bool> TryPlayLikedByOffsetAsync(int step, CancellationToken cancellationToken)
    {
        if (!_isLikedQueueMode)
            return false;

        var queueSnapshot = await ResolveLikedQueueAsync(_likedQueue, cancellationToken).ConfigureAwait(false);
        if (queueSnapshot.Count == 0)
        {
            ResetLikedQueueMode();
            await UpdateStateAsync(() => StatusMessage = "Лайкнутые треки отсутствуют.").ConfigureAwait(false);
            return false;
        }

        _likedQueue.Clear();
        _likedQueue.AddRange(queueSnapshot);

        var currentIndex = _likedQueueIndex;
        if (currentIndex < 0)
        {
            var currentInfoHash = ActiveTorrent?.Id ?? string.Empty;
            var currentFilePath = CurrentTrack?.Path ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(currentFilePath))
                currentIndex = FindLikedIndex(queueSnapshot, currentInfoHash, currentFilePath);
        }
        if (currentIndex < 0)
            currentIndex = step > 0 ? -1 : 0;

        var candidate = currentIndex + step;
        while (candidate >= 0 && candidate < queueSnapshot.Count)
        {
            var row = queueSnapshot[candidate];
            try
            {
                await PlayLikedFromActiveQueueAsync(
                    row.InfoHash,
                    row.FilePath,
                    row.TopicId,
                    queueSnapshot,
                    cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch
            {
                candidate += step;
            }
        }

        await UpdateStateAsync(() => StatusMessage = "Больше лайкнутых треков нет.").ConfigureAwait(false);
        return false;
    }

    async Task TryActivateLikedQueueModeForCurrentTrackAsync(CancellationToken cancellationToken)
    {
        if (_isLikedQueueMode || CurrentTrack is null)
            return;

        var queueSnapshot = await ResolveLikedQueueAsync(null, cancellationToken).ConfigureAwait(false);
        if (queueSnapshot.Count == 0)
            return;

        var currentInfoHash = ActiveTorrent?.Id ?? string.Empty;
        var currentFilePath = CurrentTrack.Path;
        var likedIndex = FindLikedIndex(queueSnapshot, currentInfoHash, currentFilePath);
        if (likedIndex < 0)
            return;

        _likedQueue.Clear();
        _likedQueue.AddRange(queueSnapshot);
        _likedQueueIndex = likedIndex;
        _isLikedQueueMode = true;
    }

    void ResetLikedQueueMode()
    {
        _likedQueue.Clear();
        _likedQueueIndex = -1;
        _isLikedQueueMode = false;
    }

    async Task PrepareNextTrackInBackgroundAsync(NeegdeTorrentHandle activeTorrent, ITorrentManagerFile currentFile, CancellationToken cancellationToken)
    {
        try
        {
            if (_isLikedQueueMode || Queue.Count == 0)
                return;

            var currentIndex = Queue.IndexOf(currentFile);
            if (currentIndex < 0 || currentIndex >= Queue.Count - 1)
                return;

            var next = Queue[currentIndex + 1];
            await Torrents.PreparePlaybackUriAsync(activeTorrent, next, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Prefetch best effort only.
        }
    }
}
