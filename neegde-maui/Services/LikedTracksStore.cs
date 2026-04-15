using Microsoft.Data.Sqlite;
using Microsoft.Maui.Storage;

namespace neegde_maui.Services;

public sealed class LikedTracksStore : IAsyncDisposable
{
    readonly string _dbPath;
    SqliteConnection? _connection;

    public LikedTracksStore()
    {
        _dbPath = Path.Combine(FileSystem.AppDataDirectory, "neegde-likes.db");
    }

    async Task<SqliteConnection> OpenAsync()
    {
        if (_connection is null)
        {
            _connection = new SqliteConnection($"Data Source={_dbPath}");
            await _connection.OpenAsync().ConfigureAwait(false);
            await using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS liked_tracks (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        info_hash TEXT NOT NULL,
                        file_path TEXT NOT NULL,
                        title TEXT NOT NULL,
                        liked_at TEXT NOT NULL,
                        UNIQUE(info_hash, file_path)
                    );
                    """;
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            await EnsureTopicIdColumnAsync(_connection).ConfigureAwait(false);
        }

        return _connection;
    }

    public async Task<IReadOnlyList<LikedTrackRow>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var cx = await OpenAsync().ConfigureAwait(false);
        await using var cmd = cx.CreateCommand();
        cmd.CommandText = "SELECT info_hash, file_path, title, liked_at, topic_id FROM liked_tracks ORDER BY liked_at DESC;";
        var list = new List<LikedTrackRow>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new LikedTrackRow(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3),
                r.IsDBNull(4) ? null : r.GetInt32(4)));
        }

        return list;
    }

    public async Task ToggleAsync(string infoHash, string filePath, string title, int? topicId, CancellationToken cancellationToken = default)
    {
        var cx = await OpenAsync().ConfigureAwait(false);
        await using var exists = cx.CreateCommand();
        exists.CommandText = "SELECT 1 FROM liked_tracks WHERE info_hash = $h AND file_path = $p LIMIT 1;";
        exists.Parameters.AddWithValue("$h", infoHash);
        exists.Parameters.AddWithValue("$p", filePath);
        var has = await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
        if (has)
        {
            await using var del = cx.CreateCommand();
            del.CommandText = "DELETE FROM liked_tracks WHERE info_hash = $h AND file_path = $p;";
            del.Parameters.AddWithValue("$h", infoHash);
            del.Parameters.AddWithValue("$p", filePath);
            await del.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using var ins = cx.CreateCommand();
            ins.CommandText = """
                INSERT INTO liked_tracks (info_hash, file_path, title, liked_at, topic_id)
                VALUES ($h, $p, $t, $d, $topicId);
                """;
            ins.Parameters.AddWithValue("$h", infoHash);
            ins.Parameters.AddWithValue("$p", filePath);
            ins.Parameters.AddWithValue("$t", title);
            ins.Parameters.AddWithValue("$d", DateTimeOffset.UtcNow.ToString("O"));
            ins.Parameters.AddWithValue("$topicId", (object?)topicId ?? DBNull.Value);
            await ins.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<bool> IsLikedAsync(string infoHash, string filePath, CancellationToken cancellationToken = default)
    {
        var cx = await OpenAsync().ConfigureAwait(false);
        await using var cmd = cx.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM liked_tracks WHERE info_hash = $h AND file_path = $p LIMIT 1;";
        cmd.Parameters.AddWithValue("$h", infoHash);
        cmd.Parameters.AddWithValue("$p", filePath);
        return await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is { } c)
        {
            await c.DisposeAsync().ConfigureAwait(false);
            _connection = null;
        }
    }

    static async Task EnsureTopicIdColumnAsync(SqliteConnection connection)
    {
        await using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA table_info(liked_tracks);";
        var hasTopicId = false;
        await using (var reader = await check.ExecuteReaderAsync().ConfigureAwait(false))
        {
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), "topic_id", StringComparison.OrdinalIgnoreCase))
                {
                    hasTopicId = true;
                    break;
                }
            }
        }

        if (hasTopicId)
            return;

        await using var alter = connection.CreateCommand();
        alter.CommandText = "ALTER TABLE liked_tracks ADD COLUMN topic_id INTEGER NULL;";
        await alter.ExecuteNonQueryAsync().ConfigureAwait(false);
    }
}

public sealed record LikedTrackRow(string InfoHash, string FilePath, string Title, string LikedAt, int? TopicId);
