using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using TranslatorApp.Services;

namespace TranslatorApp.Tests.Services;

[TestClass]
public class WikimediaSearchServiceTests
{
    #region Tests for SearchAsync

    [TestMethod]
    public async Task SearchAsync_PrioritizesRepresentativeDeduplicatesAndCaches()
    {
        using var handler = new RecordedHandler(Read("entities"), Read("claims"), Read("representative"), Read("files"));
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new WikimediaSearchService(client, cache, NullLogger<WikimediaSearchService>.Instance);

        var results = await service.SearchAsync("bicycle", "en", CancellationToken.None);
        results.Select(item => item.PageId).Should().Equal(63964332L, 925243L, 7805481L);
        results.Should().OnlyContain(item => item.ConceptId == "Q11442");
        results[0].License.Should().Be("CC BY-SA 4.0");
        results[0].LicenseUrl.Should().Be("https://creativecommons.org/licenses/by-sa/4.0");
        results[1].Description.Should().Be("Albert Einstein");
        results[1].SourceUrl.Should().StartWith("https://commons.wikimedia.org/wiki/File:");
        results[1].ThumbnailUrl.Should().StartWith("https://thumb.wikimedia.org/");
        handler.Requests[2].Should().Contain("titles=File:00 8327 Historisches Fahrrad.jpg");
        handler.Requests[3].Should().Contain("haswbstatement:P180=Q11442");

        var repeated = await service.SearchAsync(" bicycle ", "en", CancellationToken.None);
        repeated.Should().Equal(results);
        handler.Requests.Should().HaveCount(4);
    }

    [TestMethod]
    public async Task SearchAsync_AmbiguousEntitySearchesDirectlyAndAllowsMissingLicense()
    {
        string files = Read("files").Replace("extmetadata", "omitted", StringComparison.Ordinal);
        using var handler = new RecordedHandler(Read("ambiguous"), files);
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new WikimediaSearchService(client, cache, NullLogger<WikimediaSearchService>.Instance);

        var results = await service.SearchAsync("Mercury", "en", CancellationToken.None);
        handler.Requests[1].Should().Contain("gsrsearch=Mercury");
        results.Should().HaveCount(3).And.OnlyContain(item => item.ConceptId == null && item.License == null);
    }

    [TestMethod]
    public async Task SearchAsync_MissingRepresentativeAndUnsupportedFilesFallBackToPhrase()
    {
        string unsupported = Read("files").Replace("image/jpeg", "image/tiff", StringComparison.Ordinal);
        using var handler = new RecordedHandler(Read("entities"), """{"claims":{}}""", unsupported, Read("files"));
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new WikimediaSearchService(client, cache, NullLogger<WikimediaSearchService>.Instance);

        var results = await service.SearchAsync("bicycle", "en", CancellationToken.None);
        handler.Requests[2].Should().Contain("haswbstatement:P180=Q11442");
        handler.Requests[3].Should().Contain("gsrsearch=bicycle");
        results.Should().HaveCount(3).And.OnlyContain(item => item.ConceptId == null);
    }

    [TestMethod]
    public async Task SearchAsync_SkipsBlanksAndDoesNotCacheFailures()
    {
        using var handler = new RecordedHandler(Read("busy"), null, """{"search":[]}""", """{"query":{"pages":[]}}""");
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new WikimediaSearchService(client, cache, NullLogger<WikimediaSearchService>.Instance);

        (await service.SearchAsync(" ", "en", CancellationToken.None)).Should().BeEmpty();
        handler.Requests.Should().BeEmpty();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            (await service.SearchAsync("red & blue", "en", CancellationToken.None)).Should().BeEmpty();
        }

        handler.Requests.Should().HaveCount(4);
    }

    [TestMethod]
    public async Task SearchAsync_PropagatesCallerCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new RecordedHandler(Read("entities")) { Cancel = cancellation };
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new WikimediaSearchService(client, cache, NullLogger<WikimediaSearchService>.Instance);

        Func<Task> search = () => service.SearchAsync("bicycle", "en", cancellation.Token);
        await search.Should().ThrowAsync<OperationCanceledException>();
    }

    #endregion

    private static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Wikimedia", name + ".json"));

    private sealed class RecordedHandler(params string?[] responses) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public CancellationTokenSource? Cancel { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Cancel?.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            string? body = responses[Requests.Count];
            Requests.Add(Uri.UnescapeDataString(request.RequestUri!.Query));
            if (body == null)
            {
                throw new HttpRequestException("Service unavailable");
            }

            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }
}
