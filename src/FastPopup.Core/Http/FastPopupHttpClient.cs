using System.Net;
using System.Net.Http.Headers;

namespace FastPopup.Core.Http;

/// <summary>
/// Builds the single <see cref="HttpClient"/> the app uses for provider traffic.
/// Centralised so timeouts, compression and the user agent cannot drift per call site.
/// </summary>
public static class FastPopupHttpClient
{
    /// <summary>Identifies the app honestly rather than impersonating a browser.</summary>
    public const string ProductName = "FastPopup";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    public static HttpClient Create(string version)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = ConnectTimeout,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 4,
            // Certificate validation is left at the .NET default on purpose. Never relax it.
        };

        var client = new HttpClient(handler) { Timeout = RequestTimeout };

        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(ProductName, version));
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("(+https://github.com/fastpopup; independent dictionary utility)"));
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("fa,en;q=0.8");

        return client;
    }
}
