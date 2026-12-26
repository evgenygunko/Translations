using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenAI.Chat;
using TranslatorApp.Models;
using TranslatorApp.Models.Translation;
using TranslatorApp.Services;

namespace TranslatorApp.Tests.Services;

[TestClass]
public class DanishImageMatcherTests
{
    private readonly Mock<IWikimediaSearchService> _search = new(MockBehavior.Strict);
    private readonly Mock<IImagePhraseService> _generator = new();

    #region Tests for MatchAsync

    [TestMethod]
    public async Task MatchAsync_SelectsByPageIdAcrossContextsAndSkipsTax()
    {
        var chat = ImageChatMock.CreateClient("""{"pageId":42}""");
        var matcher = CreateMatcher(chat.Object, "gold coins");
        ImageCandidate[] candidates = [Candidate(17), Candidate(42)];
        _search.Setup(s => s.SearchAsync("gold coins", "en", It.IsAny<CancellationToken>())).ReturnsAsync(candidates);

        var results = await matcher.MatchAsync(Article(), CancellationToken.None);

        results[0].Selected.Should().BeNull();
        results[1].Selected.Should().BeSameAs(candidates[1]);
        results[1].Candidates.Should().Equal(candidates);
        results[1].Phrase.Should().Be("gold coins");
        var messages = (IEnumerable<ChatMessage>)chat.Invocations.Should().ContainSingle().Which.Arguments[0]!;
        var parts = messages.OfType<UserChatMessage>().Single().Content;
        parts[0].Text.Should().Contain("kostbarheder").And.Contain("skat").And.NotContain("afgift");
        parts[1].Text.Should().Contain("description 17");
        parts[2].ImageUri.AbsoluteUri.Should().Be(candidates[0].ThumbnailUrl);
        parts[3].Text.Should().Contain("description 42");
        parts[4].ImageUri.AbsoluteUri.Should().Be(candidates[1].ThumbnailUrl);
    }

    [TestMethod]
    [DataRow("""{"pageId":null}""")]
    [DataRow("""{"pageId":99}""")]
    [DataRow("""{"pageId":"https://example.org"}""")]
    [DataRow("invalid")]
    public async Task MatchAsync_RejectsEmptyUnknownOrInvalidSelection(string json)
    {
        var matcher = CreateMatcher(ImageChatMock.CreateClient(json).Object, "coins");
        _search.Setup(s => s.SearchAsync("coins", "en", It.IsAny<CancellationToken>())).ReturnsAsync([Candidate(42)]);

        var results = await matcher.MatchAsync(Article(), CancellationToken.None);

        results[1].Selected.Should().BeNull();
    }

    [TestMethod]
    public async Task MatchAsync_BlankPhrasesSkipSearchAndVision()
    {
        var chat = new Mock<ChatClient>();
        var results = await CreateMatcher(chat.Object, "  ").MatchAsync(Article(), CancellationToken.None);

        results.Should().OnlyContain(match => match.Selected == null);
        _search.VerifyNoOtherCalls();
        chat.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task MatchAsync_SearchFailureLeavesBlank()
    {
        var chat = new Mock<ChatClient>();
        _search.Setup(s => s.SearchAsync("coins", "en", It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());

        var results = await CreateMatcher(chat.Object, "coins").MatchAsync(Article(), CancellationToken.None);

        results[1].Selected.Should().BeNull();
        results[1].Decision.Should().Be("failed");
        chat.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task MatchAsync_CallerCancellationDuringSearchPropagates()
    {
        using var caller = new CancellationTokenSource();
        var matcher = CreateMatcher(new Mock<ChatClient>().Object, "coins");
        _search.Setup(s => s.SearchAsync("coins", "en", caller.Token))
            .Callback(caller.Cancel).ReturnsAsync([]);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => matcher.MatchAsync(Article(), caller.Token));
    }

    [TestMethod]
    public async Task MatchAsync_NoCandidatesSkipsVision()
    {
        var chat = new Mock<ChatClient>();
        _search.Setup(s => s.SearchAsync("coins", "en", It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var results = await CreateMatcher(chat.Object, "coins").MatchAsync(Article(), CancellationToken.None);

        results[1].Selected.Should().BeNull();
        chat.VerifyNoOtherCalls();
    }

    #endregion

    #region Private Methods

    private DanishImageMatcher CreateMatcher(ChatClient chat, string phrase)
    {
        _generator.Setup(g => g.GenerateAsync(It.IsAny<DefinitionInput>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, string> { [2] = phrase });
        return new DanishImageMatcher(_generator.Object, _search.Object, chat, NullLogger<DanishImageMatcher>.Instance);
    }

    private static DefinitionInput Article() =>
        new(new HeadwordInput("skat", "noun", "afgift", []),
            [new ContextInput(1, "money", [new MeaningInput(1, "afgift", "noun", [])]),
             new ContextInput(2, "treasure", [new MeaningInput(1, "kostbarheder", "noun", ["en skat"])])]);

    private static ImageCandidate Candidate(long id) =>
        new(id, $"File:{id}", $"description {id}", $"https://example.org/{id}", $"https://example.org/{id}.jpg", null, null, null);

    #endregion
}
