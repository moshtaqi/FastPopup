using System.Text.Json;
using FastPopup.Core.Dictionary;
using Microsoft.Data.Sqlite;

namespace FastPopup.Core.Storage;

/// <summary>A cached entry plus whether its time-to-live has passed.</summary>
public sealed record CachedEntry(DictionaryEntry Entry, bool IsExpired);

/// <summary>
/// Durable lookup cache. Dictionary definitions barely change, so caching them aggressively is
/// both the main latency win and the main way the app avoids repeat traffic to the provider.
/// </summary>
public sealed class CacheStore
{
    /// <summary>
    /// Bumped whenever <see cref="DictionaryEntry"/> changes shape. It is part of the cache key, so
    /// an older payload is simply never read back instead of deserialising into something wrong.
    /// </summary>
    public const int EntrySchemaVersion = 1;

    public static readonly TimeSpan DefaultTtl = TimeSpan.FromDays(14);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly AppDatabase _database;

    public CacheStore(AppDatabase database) => _database = database;

    /// <summary>Composes the cache key from provider, normalised query and payload schema version.</summary>
    public static string BuildKey(string normalizedQuery) => $"{normalizedQuery}|v{EntrySchemaVersion}";

    /// <summary>
    /// Returns the cached entry even when expired, flagged as such. The caller decides whether to
    /// show a stale result, which is what makes offline and provider-outage handling possible.
    /// </summary>
    public CachedEntry? TryGet(string provider, string normalizedQuery)
    {
        var key = BuildKey(normalizedQuery);

        return _database.Execute(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT payload_json, expires_at
                FROM dictionary_cache
                WHERE provider = $provider AND query_key = $key
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$provider", provider);
            command.Parameters.AddWithValue("$key", key);

            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;

            var payload = reader.GetString(0);
            var expiresAt = reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1);

            DictionaryEntry? entry;
            try
            {
                entry = JsonSerializer.Deserialize<DictionaryEntry>(payload, Json);
            }
            catch (JsonException)
            {
                // A payload we cannot read is worse than no payload. Drop it and miss the cache.
                Delete(connection, provider, key);
                return null;
            }

            if (entry is null) return null;

            var expired = expiresAt is { } value && value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return new CachedEntry(entry with { IsCached = true }, expired);
        });
    }

    public void Put(string provider, string normalizedQuery, DictionaryEntry entry, TimeSpan? ttl = null)
    {
        var key = BuildKey(normalizedQuery);
        var now = DateTimeOffset.UtcNow;
        var payload = JsonSerializer.Serialize(entry with { IsCached = false }, Json);

        _database.Execute(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO dictionary_cache (provider, query_key, payload_json, fetched_at, expires_at)
                VALUES ($provider, $key, $payload, $fetched, $expires)
                ON CONFLICT(provider, query_key) DO UPDATE SET
                    payload_json = excluded.payload_json,
                    fetched_at   = excluded.fetched_at,
                    expires_at   = excluded.expires_at;
                """;
            command.Parameters.AddWithValue("$provider", provider);
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$payload", payload);
            command.Parameters.AddWithValue("$fetched", now.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$expires", now.Add(ttl ?? DefaultTtl).ToUnixTimeSeconds());
            command.ExecuteNonQuery();
        });
    }

    public int Count() => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM dictionary_cache;";
        return Convert.ToInt32(command.ExecuteScalar());
    });

    public void Clear() => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM dictionary_cache;";
        command.ExecuteNonQuery();
    });

    /// <summary>Removes entries that expired more than a grace period ago. Called once at startup.</summary>
    public int PruneExpired(TimeSpan grace) => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM dictionary_cache WHERE expires_at IS NOT NULL AND expires_at < $cutoff;";
        command.Parameters.AddWithValue("$cutoff", DateTimeOffset.UtcNow.Subtract(grace).ToUnixTimeSeconds());
        return command.ExecuteNonQuery();
    });

    private static void Delete(SqliteConnection connection, string provider, string key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM dictionary_cache WHERE provider = $provider AND query_key = $key;";
        command.Parameters.AddWithValue("$provider", provider);
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }
}
