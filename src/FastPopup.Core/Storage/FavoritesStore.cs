using System.Text.Json;
using FastPopup.Core.Dictionary;

namespace FastPopup.Core.Storage;

public sealed record SavedWord(
    long Id,
    string Query,
    DictionaryEntry? Entry,
    DateTimeOffset CreatedAt,
    string? Notes,
    IReadOnlyList<string> Tags,
    int Mastery);

/// <summary>
/// Saved vocabulary. The schema already carries tags and a mastery counter so a later study mode
/// can be added without a migration that rewrites existing rows.
/// </summary>
public sealed class FavoritesStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly AppDatabase _database;

    public FavoritesStore(AppDatabase database) => _database = database;

    public bool IsSaved(string query) => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM favorites WHERE query = $query COLLATE NOCASE LIMIT 1;";
        command.Parameters.AddWithValue("$query", query);
        return command.ExecuteScalar() is not null;
    });

    /// <summary>Adds or removes the word. Returns true when it is saved afterwards.</summary>
    public bool Toggle(string query, DictionaryEntry? entry, IEnumerable<string>? tags = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;

        return _database.Execute(connection =>
        {
            using var existing = connection.CreateCommand();
            existing.CommandText = "SELECT id FROM favorites WHERE query = $query COLLATE NOCASE LIMIT 1;";
            existing.Parameters.AddWithValue("$query", query);
            var found = existing.ExecuteScalar();

            if (found is not null)
            {
                using var delete = connection.CreateCommand();
                delete.CommandText = "DELETE FROM favorites WHERE id = $id;";
                delete.Parameters.AddWithValue("$id", Convert.ToInt64(found));
                delete.ExecuteNonQuery();
                return false;
            }

            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO favorites (query, entry_json, created_at, notes, tags, mastery)
                VALUES ($query, $entry, $at, NULL, $tags, 0);
                """;
            insert.Parameters.AddWithValue("$query", query);
            insert.Parameters.AddWithValue("$entry", entry is null ? DBNull.Value : JsonSerializer.Serialize(entry, Json));
            insert.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            insert.Parameters.AddWithValue("$tags", tags is null ? DBNull.Value : string.Join(",", tags));
            insert.ExecuteNonQuery();
            return true;
        });
    }

    public List<SavedWord> All(int limit = 1000) => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, query, entry_json, created_at, notes, tags, mastery
            FROM favorites
            ORDER BY created_at DESC, id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        var items = new List<SavedWord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            DictionaryEntry? entry = null;
            if (!reader.IsDBNull(2))
            {
                try
                {
                    entry = JsonSerializer.Deserialize<DictionaryEntry>(reader.GetString(2), Json);
                }
                catch (JsonException)
                {
                    // Keep the saved word even when its stored payload can no longer be read.
                }
            }

            IReadOnlyList<string> tags = reader.IsDBNull(5)
                ? []
                : reader.GetString(5).Split(",", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            items.Add(new SavedWord(
                reader.GetInt64(0),
                reader.GetString(1),
                entry,
                DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                tags,
                reader.GetInt32(6)));
        }

        return items;
    });

    public int Count() => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM favorites;";
        return Convert.ToInt32(command.ExecuteScalar());
    });
}
