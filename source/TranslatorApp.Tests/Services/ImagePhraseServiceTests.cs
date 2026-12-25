using System.ClientModel;
using System.Text.Json;
using FluentAssertions;
using Moq;
using OpenAI.Chat;
using TranslatorApp.Models.Translation;
using TranslatorApp.Services;

namespace TranslatorApp.Tests.Services;

[TestClass]
public class ImagePhraseServiceTests
{
    #region Tests for GenerateAsync

    [TestMethod]
    public async Task GenerateAsync_SendsOneArticleWithUniqueIdsAcrossContexts()
    {
        var chat = CreateClient("""{"results":[]}""");
        using var caller = new CancellationTokenSource();

        await new ImagePhraseService(chat.Object).GenerateAsync(Article(), caller.Token);

        var call = chat.Invocations.Should().ContainSingle().Which;
        call.Arguments[2].Should().Be(caller.Token);
        var messages = (IEnumerable<ChatMessage>)call.Arguments[0];
        var json = messages.OfType<UserChatMessage>().Single().Content.Single().Text;
        using var document = JsonDocument.Parse(json);
        var article = document.RootElement;
        article.GetProperty("headword").GetString().Should().Be("skat");
        article.GetProperty("PartOfSpeech").GetString().Should().Be("noun");
        var meanings = article.GetProperty("meanings");
        meanings.EnumerateArray().Select(m => m.GetProperty("id").GetInt32()).Should().Equal(1, 2, 3, 4);
        meanings[2].GetProperty("context").GetString().Should().Be("person");
        meanings[2].GetProperty("definition").GetString().Should().Be("elsket person");
        meanings[2].GetProperty("examples")[0].GetString().Should().Be("min skat");
    }

    [TestMethod]
    public async Task GenerateAsync_MapsReorderedIdsAndTrimsPhrases()
    {
        var chat = CreateClient("""
            {"results":[{"id":4,"phrase":"house"},{"id":1,"phrase":" gold coins "},{"id":2,"phrase":null}]}
            """);

        var result = await new ImagePhraseService(chat.Object).GenerateAsync(Article(), CancellationToken.None);

        result.Should().BeEquivalentTo(new Dictionary<int, string> { [1] = "gold coins", [4] = "house" });
    }

    [TestMethod]
    public async Task GenerateAsync_SkipsDuplicatesUnknownIdsAndBlankPhrases()
    {
        var chat = CreateClient("""
            {"results":[{"id":0,"phrase":"bad"},{"id":1,"phrase":"coins"},{"id":1,"phrase":null},
                        {"id":2,"phrase":" "},{"id":5,"phrase":"unknown"},{"id":3,"phrase":"person"}]}
            """);

        var result = await new ImagePhraseService(chat.Object).GenerateAsync(Article(), CancellationToken.None);

        result.Should().ContainSingle().Which.Should().Be(new KeyValuePair<int, string>(3, "person"));
    }

    [TestMethod]
    public async Task GenerateAsync_IncompleteResponse_ReturnsNoPhrases()
    {
        var chat = CreateClient("""{"results":[{"id":1,"phrase":"coins"}]}""", ChatFinishReason.Length);

        var result = await new ImagePhraseService(chat.Object).GenerateAsync(Article(), CancellationToken.None);

        result.Should().BeEmpty();
    }

    #endregion

    #region Private Methods

    private static DefinitionInput Article()
    {
        return new DefinitionInput(new HeadwordInput("skat", "noun", "kostbarheder", []),
            [new ContextInput(1, "money", [new MeaningInput(1, "kostbarheder", "noun", []),
                new MeaningInput(2, "afgift", "noun", [])]),
             new ContextInput(2, "person", [new MeaningInput(1, "elsket person", "noun", ["min skat"]),
                new MeaningInput(2, "andet", "noun", [])])]);
    }

    private static Mock<ChatClient> CreateClient(string json, ChatFinishReason reason = ChatFinishReason.Stop)
    {
        var chat = new Mock<ChatClient>();
#pragma warning disable OPENAI001
        var completion = OpenAIChatModelFactory.ChatCompletion(content: new ChatMessageContent(json), finishReason: reason);
#pragma warning restore OPENAI001
        chat.Setup(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatCompletionOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientResult.FromValue(completion, Mock.Of<System.ClientModel.Primitives.PipelineResponse>()));

        return chat;
    }

    #endregion
}
