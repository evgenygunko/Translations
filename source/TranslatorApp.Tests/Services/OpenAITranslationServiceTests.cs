// Ignore Spelling: App

using System.ClientModel;
using System.ClientModel.Primitives;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using OpenAI.Chat;
using TranslatorApp.Models.Translation;
using TranslatorApp.Services;

namespace TranslatorApp.Tests.Services
{
    [TestClass]
    public class OpenAITranslationServiceTests
    {
        #region Tests for TranslateAsync

        [TestMethod]
        public async Task TranslateAsync_Should_CallChatClient()
        {
            // Input doesn't matter, but it must have 2 definitions, because we mock 2 responses
            var translationInput = new TranslationInput(
                Version: "2",
                SourceLanguage: "es",
                DestinationLanguage: "de",
                Definition: new DefinitionInput(
                    Headword: new HeadwordInput(Text: "word to translate", PartOfSpeech: "noun", Meaning: "meaning", Examples: ["example 1"]),
                    Contexts: [
                        new ContextInput(
                            id: 1,
                            ContextString: "context 1",
                            Meanings: [ new MeaningInput(id : 1, Text : "meaning 1", PartOfSpeech: "noun", Examples: ["meaning 1, example 1"]) ]
                        )
                    ]
            ));

            var openAIResponse = CreateChatCompletionFromJson("TranslationOutput_ES.json");

            var chatClientMock = new Mock<ChatClient>();
#pragma warning disable OPENAI001 // Verify the experimental reasoning control used by the service.
            chatClientMock
                .Setup(x => x.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.Is<ChatCompletionOptions>(options => options.ResponseFormat != null &&
                    options.ReasoningEffortLevel == new ChatReasoningEffortLevel("none")), It.IsAny<CancellationToken>()))
                .ReturnsAsync(openAIResponse);
#pragma warning restore OPENAI001

            var sut = new OpenAITranslationService(chatClientMock.Object, new Mock<ILogger<OpenAITranslationService>>().Object);

            TranslationOutput? result = await sut.TranslateAsync(translationInput, CancellationToken.None);

            result.Should().NotBeNull();

            DefinitionOutput definition;
            MeaningOutput meaning;

            /***********************************************************************/
            // Afeitar
            /***********************************************************************/
            definition = result.Definition;

            // Check translations for headword
            definition.HeadwordTranslation.Should().Be("брить, сбривать, подстригать");
            definition.HeadwordTranslationEnglish.Should().Be("to shave, to trim, to barber");

            // Check translations for meanings
            definition.Contexts.Should().HaveCount(1);
            definition.Contexts[0].Meanings.Should().HaveCount(1);

            meaning = definition.Contexts[0].Meanings[0];
            meaning.id.Should().Be(1);
            meaning.MeaningTranslation.Should().Be("брить, сбривать, подстригать");
        }

        #endregion

        #region Tests for GenerateEnglishSearchTermsAsync

        [TestMethod]
        public async Task GenerateEnglishSearchTermsAsync_NoMeanings_ReturnsEmptyWithoutCallingOpenAI()
        {
            var definition = new DefinitionInput(new HeadwordInput("skat", "substantiv", "", []),
                [new ContextInput(1, null, [])]);
            var client = new Mock<ChatClient>();
            var sut = new OpenAITranslationService(client.Object, Mock.Of<ILogger<OpenAITranslationService>>());

            var terms = await sut.GenerateEnglishSearchTermsAsync(definition, CancellationToken.None);

            terms.Should().BeEmpty();
            client.Verify(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatCompletionOptions>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [TestMethod]
        public async Task GenerateEnglishSearchTermsAsync_BatchesConcreteAndAbstractMeaningsAcrossContexts()
        {
            var definition = new DefinitionInput(new HeadwordInput("skat", "substantiv", "", []),
            [
                new ContextInput(1, "værdier", [new MeaningInput(1, "samling af kostbarheder", "substantiv", ["en skjult skat"])]),
                new ContextInput(2, "økonomi", [new MeaningInput(1, "betaling til staten", "substantiv", [])])
            ]);
            var client = new Mock<ChatClient>();
            string? prompt = null;
            client.Setup(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(),
                    It.Is<ChatCompletionOptions>(o => o.ResponseFormat != null), It.IsAny<CancellationToken>()))
                .Callback<IEnumerable<ChatMessage>, ChatCompletionOptions, CancellationToken>(
                    (messages, _, _) => prompt = messages.Single().Content.Single().Text)
                .ReturnsAsync(CreateChatCompletionFromString("""
                    {"Terms":[
                        {"ContextId":2,"MeaningId":1,"Term":"tax"},
                        {"ContextId":1,"MeaningId":1,"Term":" treasure "},
                        {"ContextId":1,"MeaningId":1,"Term":"hoard"},
                        {"ContextId":3,"MeaningId":1,"Term":"unknown"}
                    ]}
                    """));
            var sut = new OpenAITranslationService(client.Object, Mock.Of<ILogger<OpenAITranslationService>>());

            var terms = await sut.GenerateEnglishSearchTermsAsync(definition, CancellationToken.None);

            client.Verify(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatCompletionOptions>(), It.IsAny<CancellationToken>()), Times.Once);
            prompt.Should().Contain("abstract");
            using var input = JsonDocument.Parse(prompt![prompt.IndexOf('{')..]);
            input.RootElement.GetProperty("Headword").GetString().Should().Be("skat");
            input.RootElement.GetProperty("PartOfSpeech").GetString().Should().Be("substantiv");
            var meanings = input.RootElement.GetProperty("Meanings").EnumerateArray().ToArray();
            meanings.Should().HaveCount(2);
            meanings.Select(m => m.GetProperty("ContextId").GetInt32()).Should().Equal(1, 2);
            meanings.Select(m => m.GetProperty("MeaningId").GetInt32()).Should().Equal(1, 1);
            meanings.Select(m => m.GetProperty("Definition").GetString()).Should().Equal("samling af kostbarheder", "betaling til staten");
            terms.Should().BeEquivalentTo(new[] { new EnglishSearchTerm(1, 1, "treasure"), new EnglishSearchTerm(2, 1, "tax") });
        }

        #endregion

        #region Tests for MatchIllustratedSensesAsync

        [TestMethod]
        public async Task MatchIllustratedSensesAsync_WhenMeaningIdsRepeatAcrossContexts_MatchesInOneCallByBothIds()
        {
            var definition = new DefinitionInput(new HeadwordInput("skat", "substantiv", "", []),
            [
                new ContextInput(1, "værdier", [new MeaningInput(1, "samling af kostbarheder", "substantiv", ["en skjult skat"])]),
                new ContextInput(2, "økonomi", [new MeaningInput(1, "betaling til staten", "substantiv", [])])
            ]);
            var treasure = SpanishDictPageParser.Parse(ReadSpanishDictPage("treasure"));
            var tax = SpanishDictPageParser.Parse(ReadSpanishDictPage("tax"));
            SpanishDictArticle[] articles =
            [
                new(new EnglishSearchTerm(2, 1, "tax"), tax),
                new(new EnglishSearchTerm(1, 1, "treasure"), treasure)
            ];
            var client = new Mock<ChatClient>();
            string? prompt = null;
            client.Setup(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(),
                    It.Is<ChatCompletionOptions>(o => o.ResponseFormat != null), It.IsAny<CancellationToken>()))
                .Callback<IEnumerable<ChatMessage>, ChatCompletionOptions, CancellationToken>(
                    (messages, _, _) => prompt = messages.Single().Content.Single().Text)
                .ReturnsAsync(CreateChatCompletionFromString("""
                    {"Matches":[
                        {"ContextId":2,"MeaningId":1,"CandidateId":2},
                        {"ContextId":1,"MeaningId":1,"CandidateId":1}
                    ]}
                    """));
            var sut = new OpenAITranslationService(client.Object, Mock.Of<ILogger<OpenAITranslationService>>());

            var images = await sut.MatchIllustratedSensesAsync(definition, articles, CancellationToken.None);

            client.Verify(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatCompletionOptions>(), It.IsAny<CancellationToken>()), Times.Once);
            prompt.Should().Contain("samling af kostbarheder").And.Contain("betaling til staten")
                .And.Contain("hoard of wealth").And.Contain("impuesto").And.Contain("gravar")
                .And.Contain(treasure.Single().Examples.Single().TextEn!).And.NotContain("ImageUrl");
            images[1, 1].Should().Be(treasure.Single().ImageUrl);
            images[2, 1].Should().Be(tax.Single(t => t.PartOfSpeech == "noun").ImageUrl);
        }

        [TestMethod]
        public async Task MatchIllustratedSensesAsync_WhenSelectionsAreUnclearOrInvalid_KeepsOnlyValidMatches()
        {
            var definition = new DefinitionInput(new HeadwordInput("skat", "substantiv", "", []),
                [new ContextInput(1, null, Enumerable.Range(1, 6).Select(id => new MeaningInput(id, "betydning", null, [])))]);
            var candidates = SpanishDictPageParser.Parse(ReadSpanishDictPage("treasure"));
            var articles = Enumerable.Range(1, 6).Select(id =>
                new SpanishDictArticle(new EnglishSearchTerm(1, id, "treasure"), candidates)).ToArray();
            var client = new Mock<ChatClient>();
            client.Setup(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(),
                    It.IsAny<ChatCompletionOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateChatCompletionFromString("""
                    {"Matches":[
                        {"ContextId":1,"MeaningId":1,"CandidateId":null},
                        {"ContextId":1,"MeaningId":2,"CandidateId":1},
                        {"ContextId":1,"MeaningId":3,"CandidateId":99},
                        {"ContextId":1,"MeaningId":4,"CandidateId":4},
                        {"ContextId":1,"MeaningId":4,"CandidateId":null},
                        {"ContextId":9,"MeaningId":1,"CandidateId":1},
                        {"ContextId":1,"MeaningId":6,"CandidateId":6}
                    ]}
                    """));
            var sut = new OpenAITranslationService(client.Object, Mock.Of<ILogger<OpenAITranslationService>>());

            var images = await sut.MatchIllustratedSensesAsync(definition, articles, CancellationToken.None);

            images.Count.Should().Be(1);
            images[1, 6].Should().Be(candidates.Single().ImageUrl);
        }

        [TestMethod]
        public async Task MatchIllustratedSensesAsync_WhenNoEligibleImages_SkipsOpenAI()
        {
            var definition = new DefinitionInput(new HeadwordInput("skat", "substantiv", "", []),
                [new ContextInput(1, null, [new MeaningInput(1, "betaling til staten", null, [])])]);
            var client = new Mock<ChatClient>();
            var sut = new OpenAITranslationService(client.Object, Mock.Of<ILogger<OpenAITranslationService>>());

            var images = await sut.MatchIllustratedSensesAsync(definition,
                [new SpanishDictArticle(new EnglishSearchTerm(1, 1, "tax"), [])], CancellationToken.None);

            images.Count.Should().Be(0);
            client.VerifyNoOtherCalls();
        }

        #endregion

        #region Tests for GetTranslationSuggestionsAsync

        [TestMethod]
        public async Task GetTranslationSuggestionsAsync_Should_ReturnResultsFromResponse()
        {
            const string jsonResponse = """
                {
                  "results": [
                    " at spise ",
                    "et måltid",
                    "at spise",
                    "",
                    "en ret",
                    "et måltid",
                    "at indtage",
                    "at fortære",
                    "en portion",
                    "et indtag",
                    "en middag",
                    "at æde"
                  ]
                }
                """;

            var openAIResponse = CreateChatCompletionFromString(jsonResponse);

            var chatClientMock = new Mock<ChatClient>();
#pragma warning disable OPENAI001 // Verify the experimental reasoning control used by the service.
            chatClientMock
                .Setup(x => x.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.Is<ChatCompletionOptions>(options => options.ResponseFormat != null &&
                    options.ReasoningEffortLevel == new ChatReasoningEffortLevel("none")), It.IsAny<CancellationToken>()))
                .ReturnsAsync(openAIResponse);
#pragma warning restore OPENAI001

            var sut = new OpenAITranslationService(chatClientMock.Object, new Mock<ILogger<OpenAITranslationService>>().Object);

            IReadOnlyList<string> result = await sut.GetTranslationSuggestionsAsync("есть", "Russian", "Danish", CancellationToken.None);

            result.Should().Equal(
                " at spise ",
                "et måltid",
                "at spise",
                "",
                "en ret",
                "et måltid",
                "at indtage",
                "at fortære",
                "en portion",
                "et indtag",
                "en middag",
                "at æde");
        }

        #endregion

        #region Private Methods

        private static string ReadSpanishDictPage(string word)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "TestData", "SpanishDict", word + ".json");
            return $"<script>window.SD_COMPONENT_DATA = {File.ReadAllText(path)};</script>";
        }

        private static ClientResult<ChatCompletion> CreateChatCompletionFromJson(string jsonFileName)
        {
            string currentDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
            string testDataFolderPath = Path.Combine(currentDir, "TestData");
            string jsonResponse = File.ReadAllText(Path.Combine(testDataFolderPath, jsonFileName));

            return CreateChatCompletionFromString(jsonResponse);
        }

        private static ClientResult<ChatCompletion> CreateChatCompletionFromString(string jsonResponse)
        {
            ChatMessageContent content = [
                ChatMessageContentPart.CreateTextPart(jsonResponse)
            ];

#pragma warning disable OPENAI001 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.
            ChatCompletion chatCompletion = OpenAIChatModelFactory.ChatCompletion(content: content);
#pragma warning restore OPENAI001 // Type is for evaluation purposes only and is subject to change or removal in future updates. Suppress this diagnostic to proceed.

            ClientResult<ChatCompletion> clientResult = ClientResult.FromValue(chatCompletion, new Mock<PipelineResponse>().Object);
            return clientResult;
        }

        #endregion
    }
}
