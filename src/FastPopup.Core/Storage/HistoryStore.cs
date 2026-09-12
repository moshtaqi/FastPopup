namespace FastPopup.Core.Storage;

public sealed record HistoryItem(long Id, string Query, DateTimeOffset LookedUpAt, string Provider, bool Successful);

/// <summary>
/// Local-only record of what was looked up. Only the query itself is stored: never the surrounding
/// document, the source application, or anything else that passed through the clipboard.
/// </summary>
public sealed class HistoryStore
{
    private readonly AppDatabase _database;

    public HistoryStore(AppDatabase database) => _database = database;

    public void Add(string query, string provider, bool successful, int maxItems)
    {
        if (string.IsNullOrWhiteSpace(query)) return;

        _database.Execute(connection =>
        {
            using var transaction = connection.BeginTransaction();

            // Collapse an immediate repeat of the same word rather than stacking duplicate rows.
            using (var dedupe = connection.CreateCommand())
            {
                dedupe.Transaction = transaction;
                dedupe.CommandText = """
                    DELETE FROM lookup_history
                    WHERE id = (SELECT id FROM lookup_history ORDER BY looked_up_at DESC, id DESC LIMIT 1)
                      AND query = $query COLLATE NOCASE;
                    """;
                dedupe.Parameters.AddWithValue("$query", query);
                dedupe.ExecuteNonQuery();
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO lookup_history (query, looked_up_at, provider, successful)
                    VALUES ($query, $at, $provider, $ok);
                    """;
                insert.Parameters.AddWithValue("$query", query);
                insert.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                insert.Parameters.AddWithValue("$provider", provider);
                insert.Parameters.AddWithValue("$ok", successful ? 1 : 0);
                insert.ExecuteNonQuery();
            }

            // Keep the table bounded: an always-on utility must not grow without limit.
            using (var trim = connection.CreateCommand())
            {
                trim.Transaction = transaction;
                trim.CommandText = """
                    DELETE FROM lookup_history
                    WHERE id NOT IN (
                        SELECT id FROM lookup_history ORDER BY looked_up_at DESC, id DESC LIMIT $keep
                    );
                    """;
                trim.Parameters.AddWithValue("$keep", Math.Max(1, maxItems));
                trim.ExecuteNonQuery();
            }

            transaction.Commit();
        });
    }

    public List<HistoryItem> Recent(int limit = 100) => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, query, looked_up_at, provider, successful
            FROM lookup_history
            ORDER BY looked_up_at DESC, id DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        var items = new List<HistoryItem>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new HistoryItem(
                reader.GetInt64(0),
                reader.GetString(1),
                DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(2)),
                reader.GetString(3),
                reader.GetInt64(4) != 0));
        }

        return items;
    });

    public void Clear() => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM lookup_history;";
        command.ExecuteNonQuery();
    });

    public int Count() => _database.Execute(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM lookup_history;";
        return Convert.ToInt32(command.ExecuteScalar());
    });
}
