using System.Net;
using FastPopup.Core.Dictionary;
using FastPopup.Core.Dictionary.Providers;

namespace FastPopup.Core.Tests;

public class FastdicProviderTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }

    /// <summary>Sends its headers, then nothing more.</summary>
    private sealed class StalledContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.Delay(Timeout.Infinite);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) =>
            Task.Delay(Timeout.Infinite, ct);

        protected override Task<Stream> CreateContentReadStreamAsync() => new TaskCompletionSource<Stream>().Task;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static async Task<ProviderException> Fails(Handler handler, TimeSpan? timeout = null)
    {
        using var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(5) };
        var lookup = new FastdicProvider(http).LookupAsync("record");
        return await Assert.ThrowsAsync<ProviderException>(() => lookup.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_page_that_stalls_part_way_times_out()
    {
        var error = await Fails(
            new Handler(_ => new HttpResponseMessage { Content = new StalledContent() }),
            TimeSpan.FromMilliseconds(100));

        Assert.Equal(ProviderErrorKind.Timeout, error.Kind);
    }

    [Fact]
    public async Task An_unknown_word_is_not_found_rather_than_an_error()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.Gone));

        Assert.Equal(ProviderErrorKind.NotFound, (await Fails(handler)).Kind);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Being_rate_limited_is_never_retried()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        Assert.Equal(ProviderErrorKind.RateLimited, (await Fails(handler)).Kind);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task A_server_error_is_tried_again()
    {
        var page = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "fastdic", "word_multiple_pos.html"));
        var calls = 0;
        using var http = new HttpClient(new Handler(_ => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : new HttpResponseMessage { Content = new StringContent(page) }));

        var entry = await new FastdicProvider(http).LookupAsync("record");

        Assert.Equal("record", entry.CanonicalWord);
        Assert.Equal(2, calls);
    }
}
