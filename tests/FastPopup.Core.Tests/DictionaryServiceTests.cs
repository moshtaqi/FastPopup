using FastPopup.Core.Dictionary;
using FastPopup.Core.Settings;
using FastPopup.Core.Storage;

namespace FastPopup.Core.Tests;

public class DictionaryServiceTests
{
    /// <summary>A provider whose behaviour each test dictates outright.</summary>
    private sealed class FakeProvider : IDictionaryProvider
    {
        public int Calls;
        public ProviderException? Throw;
        public TimeSpan Delay = TimeSpan.Zero;

        public string Name => "fake";

        public Uri BuildPublicUrl(string query) => new($"https://fastdic.com/word/{Uri.EscapeDataString(query)}");

        public async Task<DictionaryEntry> LookupAsync(string query, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);

            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
            if (Throw is not null) throw Throw;

            return Entry(query);
        }
    }

    private static DictionaryEntry Entry(string query, string meaning = "تأمل کردن") => new()
    {
        Query = query,
        CanonicalWord = query,
        Provider = "fake",
        Groups = [new MeaningGroup { PartOfSpeech = "verb", Senses = [new Sense { MeaningFa = meaning }] }],
    };

    private static (DictionaryService Service, FakeProvider Provider, AppDatabase Database) Build(
        AppSettings? settings = null)
    {
        var database = AppDatabase.OpenInMemory();
        var provider = new FakeProvider();
        var resolved = settings ?? new AppSettings();

        var service = new DictionaryService(
            provider,
            () => resolved,
            new CacheStore(database),
            new HistoryStore(database));

        return (service, provider, database);
    }

    [Fact]
    public async Task Returns_a_parsed_entry_on_the_happy_path()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        var result = await service.LookupAsync("contemplate");

        Assert.Equal(LookupOutcome.Success, result.Outcome);
        Assert.False(result.FromCache);
        Assert.Equal("تأمل کردن", result.Entry!.AllMeanings.Single());
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Serves_a_repeat_lookup_from_cache_without_calling_the_provider_again()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        await service.LookupAsync("contemplate");
        var second = await service.LookupAsync("contemplate");

        Assert.True(second.FromCache);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Normalises_before_keying_the_cache()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        await service.LookupAsync("Contemplate");
        await service.LookupAsync("  contemplate  ");

        // Different spellings of the same query must not cost two requests.
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Falls_back_to_a_stale_cached_entry_when_the_provider_fails()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        await service.LookupAsync("contemplate");

        service.ClearMemoryCache();
        provider.Throw = new ProviderException(ProviderErrorKind.Server, "down");

        var result = await service.LookupAsync("contemplate", forceRefresh: true);

        Assert.Equal(LookupOutcome.StaleFromCache, result.Outcome);
        Assert.True(result.HasEntry);
        Assert.Equal(ProviderErrorKind.Server, result.Error!.Kind);
    }

    [Fact]
    public async Task Reports_a_failure_when_nothing_is_cached()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        provider.Throw = new ProviderException(ProviderErrorKind.Network, "offline");

        var result = await service.LookupAsync("contemplate");

        Assert.Equal(LookupOutcome.Failed, result.Outcome);
        Assert.False(result.HasEntry);
        Assert.Equal("No internet connection.", result.Error!.UserMessage);
    }

    [Fact]
    public async Task Keeps_not_found_distinct_from_an_error()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        provider.Throw = new ProviderException(ProviderErrorKind.NotFound, "no entry");

        var result = await service.LookupAsync("xyzabcqqq");

        Assert.Equal(LookupOutcome.NotFound, result.Outcome);
    }

    [Fact]
    public async Task Remembers_not_found_briefly_so_a_typo_is_not_re_requested()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        provider.Throw = new ProviderException(ProviderErrorKind.NotFound, "no entry");

        await service.LookupAsync("xyzabcqqq");
        var second = await service.LookupAsync("xyzabcqqq");

        Assert.Equal(LookupOutcome.NotFound, second.Outcome);
        Assert.True(second.FromCache);
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task Shares_one_request_between_concurrent_identical_lookups()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        provider.Delay = TimeSpan.FromMilliseconds(150);

        var results = await Task.WhenAll(
            service.LookupAsync("contemplate"),
            service.LookupAsync("contemplate"),
            service.LookupAsync("contemplate"));

        Assert.All(results, r => Assert.Equal(LookupOutcome.Success, r.Outcome));
        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task One_caller_cancelling_does_not_cancel_the_shared_request()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        provider.Delay = TimeSpan.FromMilliseconds(250);

        using var abandoned = new CancellationTokenSource();
        var first = service.LookupAsync("contemplate", ct: abandoned.Token);
        var second = service.LookupAsync("contemplate");

        await abandoned.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        // The second caller must still get its answer from the shared fetch.
        var result = await second;
        Assert.Equal(LookupOutcome.Success, result.Outcome);
    }

    [Fact]
    public async Task Skips_the_cache_when_caching_is_disabled()
    {
        var settings = new AppSettings { CacheEnabled = false };
        var (service, provider, database) = Build(settings);
        using var _ = database;

        await service.LookupAsync("contemplate");
        service.ClearMemoryCache();
        await service.LookupAsync("contemplate");

        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task Writes_history_only_when_history_is_enabled()
    {
        var database = AppDatabase.OpenInMemory();
        using var _ = database;

        var history = new HistoryStore(database);
        var provider = new FakeProvider();
        var settings = new AppSettings { HistoryEnabled = false };

        var service = new DictionaryService(provider, () => settings, new CacheStore(database), history);
        await service.LookupAsync("contemplate");

        Assert.Equal(0, history.Count());
    }

    [Fact]
    public async Task Rejects_an_empty_query_without_touching_the_provider()
    {
        var (service, provider, database) = Build();
        using var _ = database;

        var result = await service.LookupAsync("   ");

        Assert.Equal(LookupOutcome.Failed, result.Outcome);
        Assert.Equal(ProviderErrorKind.InvalidQuery, result.Error!.Kind);
        Assert.Equal(0, provider.Calls);
    }

    [Fact]
    public async Task A_word_answered_from_the_cache_still_goes_into_history()
    {
        var (service, _, database) = Build();
        using var _db = database;

        await service.LookupAsync("record");
        await service.LookupAsync("lake");
        await service.LookupAsync("record");

        Assert.Equal(["record", "lake", "record"], new HistoryStore(database).Recent().Select(h => h.Query));
    }

    [Fact]
    public async Task Stepping_through_history_does_not_add_to_it()
    {
        var (service, _, database) = Build();
        using var _db = database;

        await service.LookupAsync("record");
        await service.LookupAsync("lake");
        await service.LookupAsync("record", record: false);

        Assert.Equal(["lake", "record"], new HistoryStore(database).Recent().Select(h => h.Query));
    }
}
