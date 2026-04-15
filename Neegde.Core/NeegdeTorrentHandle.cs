using MonoTorrent.Client;

namespace Neegde.Core;

/// <summary>Идентификатор добавленной в движок раздачи.</summary>
public sealed class NeegdeTorrentHandle : IEquatable<NeegdeTorrentHandle>
{
    internal NeegdeTorrentHandle(string id, TorrentManager manager)
    {
        Id = id;
        Manager = manager;
    }

    public string Id { get; }

    /// <summary>Менеджер MonoTorrent для этой раздачи.</summary>
    public TorrentManager Manager { get; }

    public bool Equals(NeegdeTorrentHandle? other) => other is not null && Id == other.Id;

    public override bool Equals(object? obj) => obj is NeegdeTorrentHandle h && Equals(h);

    public override int GetHashCode() => Id.GetHashCode(StringComparison.Ordinal);
}
