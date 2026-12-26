using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TranslatorApp.Models.Translation;
using TranslatorApp.Services;

namespace TranslatorApp.Tests.Services;

[TestClass]
public class SpanishDictServiceTests
{
    #region Tests for GetArticlesAsync

    [TestMethod]
    public async Task GetArticlesAsync_WhenDeadlineExpires_ReturnsCompletedArticlesAndKeepsSharedDownloadAlive()
    {
        var slow = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ArticleHandler(request => request.RequestUri!.Segments.Last() switch
        {
            "tax" => slow.Task,
            "treasure" => Task.FromResult(Page("treasure")),
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))
        });
        using var sut = CreateService(handler);
        using var deadline = new CancellationTokenSource();
        EnglishSearchTerm[] terms = [new(1, 1, "tax"), new(1, 2, "treasure"), new(2, 1, "Treasure"), new(2, 2, "missing")];

        var lookup = sut.GetArticlesAsync(terms, CancellationToken.None, deadline.Token);
        var otherCaller = sut.GetArticlesAsync([terms[0]], CancellationToken.None);
        deadline.Cancel();
        var articles = await lookup.WaitAsync(TimeSpan.FromSeconds(1));

        articles.Where(a => a.Candidates.Count > 0).Select(a => a.SearchTerm).Should().Equal(terms[1], terms[2]);
        articles.Should().NotContain(a => a.SearchTerm == terms[0]);
        otherCaller.IsCompleted.Should().BeFalse();
        slow.SetResult(Page("tax"));
        (await otherCaller).Single().Candidates.Should().HaveCount(2);
        handler.Requests.Should().HaveCount(3);
    }

    [TestMethod]
    public async Task GetArticlesAsync_WhenTermsRepeatAcrossMeaningsAndCalls_ReusesParsedArticles()
    {
        var handler = new ArticleHandler(request => Task.FromResult(Page(request.RequestUri!.Segments.Last())));
        using var sut = CreateService(handler);
        EnglishSearchTerm[] terms = [new(1, 1, " Treasure "), new(1, 2, "tax"), new(2, 1, "TREASURE")];

        var articles = await sut.GetArticlesAsync(terms, CancellationToken.None);
        var cached = await sut.GetArticlesAsync([new EnglishSearchTerm(3, 1, "treasure")], CancellationToken.None);

        handler.Requests.Should().BeEquivalentTo(new[]
        {
            "https://www.spanishdict.com/translate/treasure?langFrom=en",
            "https://www.spanishdict.com/translate/tax?langFrom=en"
        });
        articles.Should().HaveCount(3);
        var treasure = articles.Single(a => a.SearchTerm == terms[0]).Candidates;
        treasure.Should().ContainSingle().Which.Spanish.Should().Be("tesoro");
        articles.Single(a => a.SearchTerm == terms[2]).Candidates.Should().BeSameAs(treasure);
        articles.Single(a => a.SearchTerm == terms[1]).Candidates.Should().HaveCount(2);
        cached.Single().Candidates.Should().BeSameAs(treasure);
    }

    [TestMethod]
    public async Task GetArticlesAsync_WhenTermContainsSpacesAndReservedCharacters_EncodesOnePathSegment()
    {
        var handler = new ArticleHandler(_ => Task.FromResult(Page("tax")));
        using var sut = CreateService(handler);

        await sut.GetArticlesAsync([new EnglishSearchTerm(1, 1, " Income  tax/fee? ")], CancellationToken.None);

        handler.Requests.Should().Equal("https://www.spanishdict.com/translate/income%20tax%2Ffee%3F?langFrom=en");
    }

    [TestMethod]
    public async Task GetArticlesAsync_WhenOneCallerCancels_OtherCallerSharesThePendingDownload()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ArticleHandler(_ => response.Task);
        using var sut = CreateService(handler);
        using var caller = new CancellationTokenSource();

        var first = sut.GetArticlesAsync([new EnglishSearchTerm(1, 1, "tax")], caller.Token);
        var second = sut.GetArticlesAsync([new EnglishSearchTerm(2, 1, "Tax")], CancellationToken.None);
        caller.Cancel();
        Func<Task> wait = () => first;
        await wait.Should().ThrowAsync<OperationCanceledException>();
        response.SetResult(Page("tax"));

        (await second).Single().Candidates.Should().HaveCount(2);
        handler.Requests.Should().ContainSingle();
    }

    [TestMethod]
    public async Task GetArticlesAsync_WhenEnglishArticleHasNoImages_CachesEmptyCandidates()
    {
        const string html = """
            <script>window.SD_COMPONENT_DATA = {
                "sdDictionaryResultsProps": { "entryLang": "en", "entry": { "neodict": [] } }
            };</script>
            """;
        var handler = new ArticleHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(html)
        }));
        using var sut = CreateService(handler);
        EnglishSearchTerm[] terms = [new(1, 1, "hope")];

        await sut.GetArticlesAsync(terms, CancellationToken.None);
        var cached = await sut.GetArticlesAsync(terms, CancellationToken.None);

        cached.Single().Candidates.Should().BeEmpty();
        handler.Requests.Should().ContainSingle();
    }

    [TestMethod]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    [DataRow(HttpStatusCode.OK)]
    public async Task GetArticlesAsync_WhenOneArticleFails_KeepsOtherResultsAndRetriesFailedTerm(HttpStatusCode status)
    {
        int attempts = 0;
        var handler = new ArticleHandler(request =>
        {
            string word = request.RequestUri!.Segments.Last();
            if (word == "tax" && ++attempts == 1)
            {
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("<html>Unavailable</html>") });
            }

            return Task.FromResult(Page(word));
        });
        using var sut = CreateService(handler);
        EnglishSearchTerm[] terms = [new(1, 1, "tax"), new(1, 2, "treasure")];

        var first = await sut.GetArticlesAsync(terms, CancellationToken.None);
        var retry = await sut.GetArticlesAsync(terms, CancellationToken.None);

        first.Single(a => a.SearchTerm == terms[0]).Candidates.Should().BeEmpty();
        first.Single(a => a.SearchTerm == terms[1]).Candidates.Should().ContainSingle();
        retry.Single(a => a.SearchTerm == terms[0]).Candidates.Should().HaveCount(2);
        handler.Requests.Should().HaveCount(3);
    }

    #endregion

    #region Private Methods

    private static SpanishDictService CreateService(ArticleHandler handler)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(nameof(SpanishDictService)))
            .Returns(() => new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri("https://www.spanishdict.com/") });
        return new SpanishDictService(factory.Object, NullLogger<SpanishDictService>.Instance);
    }

    private static HttpResponseMessage Page(string word)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "SpanishDict", word + ".json");
        string html = $"<script>window.SD_COMPONENT_DATA = {File.ReadAllText(path)};</script>";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) };
    }

    #endregion

    private sealed class ArticleHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return respond(request);
        }
    }
}
