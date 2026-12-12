using System.Net;
using FastPopup.Core.Text;

namespace FastPopup.Core.Dictionary.Providers;

/// <summary>
/// Reads ordinary free dictionary pages from fastdic.com.
///
/// Integration tier: public HTML. Fastdic publishes no documented JSON API, its word pages are
/// fully server rendered and declare <c>isAccessibleForFree: true</c> in their own structured
/// data, and <c>robots.txt</c> places no restriction on <c>/word/</c>. So this issues one plain
/// HTTPS GET per user-initiated lookup, sends no cookies or credentials, and leans on the cache
/// and rate limiter above it. See docs/FASTDic_INTEGRATION.md for the full research record.
/// </summary>
public sealed class FastdicProvider : IDictionaryProvider
{
    public const string ProviderName = "fastdic";

    private const string Host = "https://fastdic.com";

    /// <summary>Fastdic sends unknown words here, which is how a true not-found is recognised.</summary>
    private const string SpellcheckPath = "/spellcheck";

    private static readonly TimeSpan[] RetryBackoff =
    [
        TimeSpan.FromMilliseconds(400),
        TimeSpan.FromMilliseconds(1200),
    ];

    private readonly HttpClient _http;

    public FastdicProvider(HttpClient http) => _http = http;

    public string Name => ProviderName;

    public Uri BuildPublicUrl(string query)
    {
        var trimmed = (query ?? string.Empty).Trim();
        return trimmed.Length == 0
            ? new Uri(Host)
            : new Uri($"{Host}/word/{Uri.EscapeDataString(trimmed)}");
    }

    public async Task<DictionaryEntry> LookupAsync(string query, CancellationToken ct = default)
    {
        var normalized = QueryNormalizer.Normalize(query);
        if (normalized.IsEmpty)
            throw new ProviderException(ProviderErrorKind.InvalidQuery, "Query is empty after normalisation.");

        var url = BuildPublicUrl(normalized.Display);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await FetchOnceAsync(url, normalized.Display, ct).ConfigureAwait(false);
            }
            catch (ProviderException ex) when (IsTransient(ex) && attempt < RetryBackoff.Length)
            {
                // Only clearly transient conditions are retried, and never 4xx or 429.
                await Task.Delay(RetryBackoff[attempt], ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransient(ProviderException ex) =>
        ex.Kind is ProviderErrorKind.Timeout or ProviderErrorKind.Server or ProviderErrorKind.Network;

    private async Task<DictionaryEntry> FetchOnceAsync(Uri url, string display, CancellationToken ct)
    {
        HttpResponseMessage response;

        try
        {
            // The whole page is read here, not just the headers, because HttpClient's timeout and
            // size limit only cover the part of the download that happens inside this call.
            response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // A newer query superseded this one. Not an error.
        }
        catch (OperationCanceledException ex)
        {
            throw new ProviderException(ProviderErrorKind.Timeout, $"Request to {url} timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderException(ProviderErrorKind.Network, $"Request to {url} failed: {ex.Message}", ex);
        }

        using (response)
        {
            // Fastdic answers an unknown word by redirecting to the spellcheck page and returning
            // 410 Gone. Treating that as not-found keeps it distinct from a real transport failure.
            var finalPath = response.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;
            var redirectedToSpellcheck = finalPath.StartsWith(SpellcheckPath, StringComparison.OrdinalIgnoreCase);

            if (response.StatusCode == HttpStatusCode.Gone || redirectedToSpellcheck)
                throw new ProviderException(ProviderErrorKind.NotFound, $"Fastdic has no entry for '{display}'.");

            switch ((int)response.StatusCode)
            {
                case 404:
                    throw new ProviderException(ProviderErrorKind.NotFound, $"Fastdic returned 404 for '{display}'.");

                case 429:
                    throw new ProviderException(ProviderErrorKind.RateLimited, "Fastdic returned 429.")
                    {
                        RetryAfter = ReadRetryAfter(response),
                    };

                case >= 500:
                    throw new ProviderException(ProviderErrorKind.Server, $"Fastdic returned {(int)response.StatusCode}.");

                case >= 400:
                    throw new ProviderException(ProviderErrorKind.Unknown, $"Fastdic returned {(int)response.StatusCode}.");
            }

            string html;
            try
            {
                html = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ProviderException(ProviderErrorKind.Network, $"Could not read the response body: {ex.Message}", ex);
            }

            var sourceUrl = response.RequestMessage?.RequestUri ?? url;
            return FastdicHtmlParser.Parse(html, display, sourceUrl);
        }
    }

    private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header is null) return null;
        if (header.Delta is { } delta) return delta;
        if (header.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }
}
