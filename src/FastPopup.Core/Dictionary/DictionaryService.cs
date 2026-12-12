using System.Collections.Concurrent;
using System.Diagnostics;
using FastPopup.Core.Settings;
using FastPopup.Core.Storage;
using FastPopup.Core.Text;

namespace FastPopup.Core.Dictionary;

public enum LookupOutcome
{
    Success,
    /// <summary>The provider failed but a cached copy existed, so the user still sees a result.</summary>
    StaleFromCache,
    NotFound,
    Failed,
}

public sealed record LookupResult
{
    public required LookupOutcome Outcome { get; init; }
    public required string Query { get; init; }
    public DictionaryEntry? Entry { get; init; }
    public ProviderException? Error { get; init; }
    public bool FromCache { get; init; }
    public TimeSpan Duration { get; init; }

    public bool HasEntry => Entry is not null;
}

/// <summary>
/// Everything that happens around a provider call: normalisation, the two cache layers, request
/// de-duplication, a conservative request rate, history, and falling back to a stale copy when the
/// provider is unreachable. Providers stay thin because all of this lives here.
/// </summary>
public sealed class DictionaryService
{
    /// <summary>Floor between two outbound provider calls, giving at most two lookups a second.</summary>
    private static readonly TimeSpan MinimumRequestInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>Not-found is remembered in memory only, briefly, so a typo is not re-requested.</summary>
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(10);

    private const int MemoryCacheCapacity = 64;

    private readonly IDictionaryProvider _provider;
    private readonly CacheStore? _cache;
    private readonly HistoryStore? _history;
    private readonly Func<AppSettings> _settings;

    private readonly MemoryCache _memory = new(MemoryCacheCapacity);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _notFound = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<DictionaryEntry>>> _inFlight = new();

    private readonly SemaphoreSlim _rateGate = new(1, 1);
    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;

    public DictionaryService(
        IDictionaryProvider provider,
        Func<AppSettings> settings,
        CacheStore? cache = null,
        HistoryStore? history = null)
    {
        _provider = provider;
        _settings = settings;
        _cache = cache;
        _history = history;
    }

    public string ProviderName => _provider.Name;

    public Uri BuildPublicUrl(string query) => _provider.BuildPublicUrl(query);

    /// <param name="record">False when walking back through history, which must not add to it.</param>
    public async Task<LookupResult> LookupAsync(
        string rawQuery, bool forceRefresh = false, CancellationToken ct = default, bool record = true)
    {
        var stopwatch = Stopwatch.StartNew();
        var normalized = QueryNormalizer.Normalize(rawQuery);

        if (normalized.IsEmpty)
        {
            return new LookupResult
            {
                Outcome = LookupOutcome.Failed,
                Query = string.Empty,
                Error = new ProviderException(ProviderErrorKind.InvalidQuery, "Empty query."),
                Duration = stopwatch.Elapsed,
            };
        }

        var settings = _settings();
        var recordHistory = record && settings.HistoryEnabled;
        var key = normalized.CacheKey;

        if (!forceRefresh)
        {
            if (_memory.TryGet(key) is { } hot)
            {
                RecordHistory(recordHistory, settings, normalized.Display, successful: true);
                return Succeed(hot, normalized.Display, fromCache: true, stopwatch);
            }

            if (_notFound.TryGetValue(key, out var markedAt) && DateTimeOffset.UtcNow - markedAt < NegativeCacheTtl)
            {
                return new LookupResult
                {
                    Outcome = LookupOutcome.NotFound,
                    Query = normalized.Display,
                    Error = new ProviderException(ProviderErrorKind.NotFound, "Cached not-found."),
                    FromCache = true,
                    Duration = stopwatch.Elapsed,
                };
            }

            if (settings.CacheEnabled && _cache?.TryGet(_provider.Name, key) is { IsExpired: false } fresh)
            {
                _memory.Set(key, fresh.Entry);
                RecordHistory(recordHistory, settings, normalized.Display, successful: true);
                return Succeed(fresh.Entry, normalized.Display, fromCache: true, stopwatch);
            }
        }

        try
        {
            var entry = await FetchDeduplicatedAsync(key, normalized.Display, ct).ConfigureAwait(false);

            if (settings.CacheEnabled) _cache?.Put(_provider.Name, key, entry);
            _memory.Set(key, entry);
            _notFound.TryRemove(key, out _);

            RecordHistory(recordHistory, settings, normalized.Display, successful: true);
            return Succeed(entry, normalized.Display, fromCache: false, stopwatch);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // Superseded by a newer query; the caller discards this.
        }
        catch (ProviderException ex)
        {
            if (ex.Kind == ProviderErrorKind.NotFound)
            {
                _notFound[key] = DateTimeOffset.UtcNow;
                RecordHistory(recordHistory, settings, normalized.Display, successful: false);

                return new LookupResult
                {
                    Outcome = LookupOutcome.NotFound,
                    Query = normalized.Display,
                    Error = ex,
                    Duration = stopwatch.Elapsed,
                };
            }

            // The provider is unreachable or broken. A stale copy beats an error screen.
            if (settings.CacheEnabled && _cache?.TryGet(_provider.Name, key) is { } stale)
            {
                RecordHistory(recordHistory, settings, normalized.Display, successful: false);

                return new LookupResult
                {
                    Outcome = LookupOutcome.StaleFromCache,
                    Query = normalized.Display,
                    Entry = stale.Entry,
                    Error = ex,
                    FromCache = true,
                    Duration = stopwatch.Elapsed,
                };
            }

            RecordHistory(recordHistory, settings, normalized.Display, successful: false);

            return new LookupResult
            {
                Outcome = LookupOutcome.Failed,
                Query = normalized.Display,
                Error = ex,
                Duration = stopwatch.Elapsed,
            };
        }
    }

    /// <summary>
    /// Shares one outbound call between callers asking for the same word at the same time, which is
    /// common when a debounced keystroke and an Enter press land together.
    /// </summary>
    private Task<DictionaryEntry> FetchDeduplicatedAsync(string key, string display, CancellationToken ct)
    {
        // The shared fetch deliberately runs without any caller's token. If it inherited one, the
        // first caller to abandon its lookup would cancel the request every other caller is waiting
        // on. Its own HTTP timeout still bounds it.
        var shared = _inFlight.GetOrAdd(
            key,
            _ => new Lazy<Task<DictionaryEntry>>(
                () => RunThrottledAsync(display, CancellationToken.None),
                LazyThreadSafetyMode.ExecutionAndPublication));

        var task = shared.Value;

        // Free the slot once finished, whatever the result, so the next lookup is not poisoned.
        // Racing callers may attach this more than once, which is harmless.
        _ = task.ContinueWith(
            finished => _inFlight.TryRemove(key, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        // Each caller abandons its own wait on cancellation; the shared fetch still finishes and
        // populates the cache, so a superseded query is not wasted work.
        return task.WaitAsync(ct);
    }

    private async Task<DictionaryEntry> RunThrottledAsync(string display, CancellationToken ct)
    {
        await _rateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sinceLast = DateTimeOffset.UtcNow - _lastRequestAt;
            if (sinceLast < MinimumRequestInterval)
                await Task.Delay(MinimumRequestInterval - sinceLast, ct).ConfigureAwait(false);

            _lastRequestAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            _rateGate.Release();
        }

        return await _provider.LookupAsync(display, ct).ConfigureAwait(false);
    }

    private void RecordHistory(bool enabled, AppSettings settings, string query, bool successful)
    {
        if (!enabled || _history is null) return;

        try
        {
            _history.Add(query, _provider.Name, successful, settings.MaxHistoryItems);
        }
        catch (Exception)
        {
            // History is a convenience. Never let a storage problem fail a lookup.
        }
    }

    private static LookupResult Succeed(DictionaryEntry entry, string display, bool fromCache, Stopwatch stopwatch) =>
        new()
        {
            Outcome = LookupOutcome.Success,
            Query = display,
            Entry = entry,
            FromCache = fromCache,
            Duration = stopwatch.Elapsed,
        };

    public void ClearMemoryCache()
    {
        _memory.Clear();
        _notFound.Clear();
    }

    /// <summary>Tiny capped most-recently-used cache in front of SQLite, for repeat lookups in a session.</summary>
    private sealed class MemoryCache(int capacity)
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, DictionaryEntry> _items = [];
        private readonly LinkedList<string> _order = [];

        public DictionaryEntry? TryGet(string key)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(key, out var entry)) return null;
                _order.Remove(key);
                _order.AddFirst(key);
                return entry;
            }
        }

        public void Set(string key, DictionaryEntry entry)
        {
            lock (_gate)
            {
                if (_items.ContainsKey(key)) _order.Remove(key);
                _items[key] = entry;
                _order.AddFirst(key);

                while (_order.Count > capacity)
                {
                    var oldest = _order.Last!.Value;
                    _order.RemoveLast();
                    _items.Remove(oldest);
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _items.Clear();
                _order.Clear();
            }
        }
    }
}
