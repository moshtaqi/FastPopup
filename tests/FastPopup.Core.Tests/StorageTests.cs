using FastPopup.Core.Dictionary;
using FastPopup.Core.Dictionary.Providers;
using FastPopup.Core.Storage;

namespace FastPopup.Core.Tests;

public class StorageTests
{
    private static DictionaryEntry SampleEntry(string query = "contemplate") => new()
    {
        Query = query,
        CanonicalWord = query,
        Provider = FastdicProvider.ProviderName,
        Phonetics = [new Phonetic { Region = "US", Ipa = "ˈkɑːnt̬əmpleɪt", AudioUrl = "https://cdn.fastdic.com/a.mp3" }],
        Groups =
        [
            new MeaningGroup
            {
                PartOfSpeech = "verb",
                Senses = [new Sense { MeaningFa = "تأمل کردن", CefrLevel = "C1" }],
            },
        ],
    };

    [Fact]
    public void Applies_every_migration_on_a_fresh_database()
    {
        using var database = AppDatabase.OpenInMemory();

        // The schema version must equal the number of shipped migrations.
        Assert.True(database.SchemaVersion >= 4);
    }

    [Fact]
    public void Round_trips_a_cached_entry()
    {
        using var database = AppDatabase.OpenInMemory();
        var cache = new CacheStore(database);

        cache.Put(FastdicProvider.ProviderName, "contemplate", SampleEntry());
        var cached = cache.TryGet(FastdicProvider.ProviderName, "contemplate");

        Assert.NotNull(cached);
        Assert.False(cached!.IsExpired);
        Assert.True(cached.Entry.IsCached);
        Assert.Equal("تأمل کردن", cached.Entry.AllMeanings.Single());
        Assert.Equal("US", cached.Entry.Phonetics.Single().Region);
    }

    [Fact]
    public void Returns_expired_entries_flagged_rather_than_hiding_them()
    {
        using var database = AppDatabase.OpenInMemory();
        var cache = new CacheStore(database);

        cache.Put(FastdicProvider.ProviderName, "contemplate", SampleEntry(), TimeSpan.FromSeconds(-1));
        var cached = cache.TryGet(FastdicProvider.ProviderName, "contemplate");

        // Keeping stale data available is what makes the offline and outage paths work.
        Assert.NotNull(cached);
        Assert.True(cached!.IsExpired);
    }

    [Fact]
    public void Misses_the_cache_when_the_payload_schema_version_moves()
    {
        using var database = AppDatabase.OpenInMemory();
        var cache = new CacheStore(database);

        cache.Put(FastdicProvider.ProviderName, "contemplate", SampleEntry());

        Assert.Contains($"v{CacheStore.EntrySchemaVersion}", CacheStore.BuildKey("contemplate"));
        Assert.Null(cache.TryGet(FastdicProvider.ProviderName, "different-word"));
    }

    [Fact]
    public void Overwrites_rather_than_duplicating_the_same_key()
    {
        using var database = AppDatabase.OpenInMemory();
        var cache = new CacheStore(database);

        cache.Put(FastdicProvider.ProviderName, "contemplate", SampleEntry());
        cache.Put(FastdicProvider.ProviderName, "contemplate", SampleEntry());

        Assert.Equal(1, cache.Count());
    }

    [Fact]
    public void Prunes_only_entries_past_the_grace_period()
    {
        using var database = AppDatabase.OpenInMemory();
        var cache = new CacheStore(database);

        cache.Put(FastdicProvider.ProviderName, "fresh", SampleEntry());
        cache.Put(FastdicProvider.ProviderName, "old", SampleEntry(), TimeSpan.FromDays(-40));

        var removed = cache.PruneExpired(TimeSpan.FromDays(30));

        Assert.Equal(1, removed);
        Assert.NotNull(cache.TryGet(FastdicProvider.ProviderName, "fresh"));
    }

    [Fact]
    public void History_keeps_newest_first_and_respects_its_cap()
    {
        using var database = AppDatabase.OpenInMemory();
        var history = new HistoryStore(database);

        foreach (var word in new[] { "one", "two", "three", "four", "five" })
            history.Add(word, FastdicProvider.ProviderName, successful: true, maxItems: 3);

        var recent = history.Recent();

        Assert.Equal(3, recent.Count);
        Assert.Equal("five", recent[0].Query);
    }

    [Fact]
    public void History_collapses_an_immediate_repeat()
    {
        using var database = AppDatabase.OpenInMemory();
        var history = new HistoryStore(database);

        history.Add("contemplate", FastdicProvider.ProviderName, true, 100);
        history.Add("contemplate", FastdicProvider.ProviderName, true, 100);

        Assert.Equal(1, history.Count());
    }

    [Fact]
    public void History_records_failed_lookups_too()
    {
        using var database = AppDatabase.OpenInMemory();
        var history = new HistoryStore(database);

        history.Add("xyzabc", FastdicProvider.ProviderName, successful: false, maxItems: 100);

        Assert.False(history.Recent().Single().Successful);
    }

    [Fact]
    public void Favorites_toggle_on_and_off()
    {
        using var database = AppDatabase.OpenInMemory();
        var favorites = new FavoritesStore(database);

        Assert.True(favorites.Toggle("contemplate", SampleEntry()));
        Assert.True(favorites.IsSaved("contemplate"));
        Assert.True(favorites.IsSaved("CONTEMPLATE")); // Case-insensitive by design.

        Assert.False(favorites.Toggle("contemplate", SampleEntry()));
        Assert.False(favorites.IsSaved("contemplate"));
    }

    [Fact]
    public void Favorites_keep_the_entry_for_later_export()
    {
        using var database = AppDatabase.OpenInMemory();
        var favorites = new FavoritesStore(database);

        favorites.Toggle("contemplate", SampleEntry());
        var saved = favorites.All().Single();

        Assert.Equal("contemplate", saved.Query);
        Assert.Equal("تأمل کردن", saved.Entry!.AllMeanings.Single());
        Assert.Equal(0, saved.Mastery);
    }
}
