using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.ApplicationModel;
using MonoTorrent;
using Neegde.Core;
using Neegde.Core.Rutracker;

namespace neegde_maui.Services;

/// <summary>Состояние приложения: активная раздача, очередь, URI для плеера.</summary>
public sealed partial class NeegdeAppSession : ObservableObject
{
    public NeegdeTorrentClient Torrents { get; }

    RutrackerClient _rutracker;
    public RutrackerClient Rutracker => _rutracker;

    [ObservableProperty] NeegdeTorrentHandle? _activeTorrent;
    [ObservableProperty] IReadOnlyList<ITorrentManagerFile>? _torrentFiles;
    [ObservableProperty] ITorrentManagerFile? _currentTrack;
    [ObservableProperty] string? _playbackUrl;
    [ObservableProperty] string _statusMessage = "";
    [ObservableProperty] int _maxCacheMegabytes = 1024;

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
        StatusMessage = "Скачивание .torrent…";
        var bytes = await Rutracker.DownloadTorrentFileAsync(topicId, cancellationToken).ConfigureAwait(false);
        StatusMessage = "Добавление в движок…";
        var handle = await Torrents.AddTorrentFileStreamingAsync(bytes, cancellationToken).ConfigureAwait(false);
        ActiveTorrent = handle;
        TorrentFiles = Torrents.ListAudioFiles(handle);
        Queue.Clear();
        foreach (var f in TorrentFiles)
            Queue.Add(f);
        StatusMessage = $"Раздача: {TorrentFiles.Count} аудиофайлов";
    }

    public async Task LoadTorrentFromMagnetAsync(string magnet, CancellationToken cancellationToken = default)
    {
        StatusMessage = "Magnet: метаданные…";
        var handle = await Torrents.AddMagnetStreamingAsync(magnet, cancellationToken).ConfigureAwait(false);
        ActiveTorrent = handle;
        TorrentFiles = Torrents.ListAudioFiles(handle);
        Queue.Clear();
        foreach (var f in TorrentFiles)
            Queue.Add(f);
        StatusMessage = $"Раздача: {TorrentFiles.Count} аудиофайлов";
    }

    public async Task PlayFileAsync(ITorrentManagerFile file, CancellationToken cancellationToken = default)
    {
        if (ActiveTorrent is null)
            throw new InvalidOperationException("Нет активной раздачи.");

        Torrents.ReleasePlayback(ActiveTorrent);
        CurrentTrack = file;
        StatusMessage = "Подготовка HTTP-стрима…";
        var uri = await Torrents.CreatePlaybackUriAsync(ActiveTorrent, file, cancellationToken).ConfigureAwait(false);
        PlaybackUrl = uri.ToString();
        StatusMessage = "Воспроизведение";
    }

    [RelayCommand]
    public async Task PlayNextAsync(CancellationToken cancellationToken = default)
    {
        if (Queue.Count == 0 || CurrentTrack is null)
            return;
        var idx = Queue.IndexOf(CurrentTrack);
        if (idx < 0 || idx >= Queue.Count - 1)
            return;
        await PlayFileAsync(Queue[idx + 1], cancellationToken).ConfigureAwait(false);
    }

    public void NotifyPlaybackPosition(long positionBytes)
    {
        // Зарезервировано: приоритеты кусков MonoTorrent (аналог vozduxan_notify_position).
        _ = positionBytes;
    }

    public async Task ToggleLikeCurrentAsync(LikedTracksStore likes, CancellationToken cancellationToken = default)
    {
        if (CurrentTrack is null || ActiveTorrent is null)
            return;
        var hash = ActiveTorrent.Manager.InfoHashes.V1OrV2?.ToString() ?? "";
        var title = Path.GetFileName(CurrentTrack.Path);
        await likes.ToggleAsync(hash, CurrentTrack.Path, title, cancellationToken).ConfigureAwait(false);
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
}
