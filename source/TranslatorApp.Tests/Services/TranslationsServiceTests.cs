// Ignore Spelling: Afeitar Coche App Slå

using AutoFixture;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using TranslatorApp.Models;
using TranslatorApp.Services;
using Translation = TranslatorApp.Models.Translation;

namespace TranslatorApp.Tests.Services
{
    [TestClass]
    public class TranslationsServiceTests
    {
        private readonly IFixture _fixture = FixtureFactory.Create();

        #region Tests for GetAISuggestedWordsAsync

        [TestMethod]
        public async Task GetAISuggestedWordsAsync_UsesChatCompletionService()
        {
            var openAITranslationServiceMock = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            openAITranslationServiceMock
                .Setup(x => x.GetTranslationSuggestionsAsync("привет", "Russian", "Danish", It.IsAny<CancellationToken>()))
                .ReturnsAsync(["hej"]);
            var sut = _fixture.Create<TranslationsService>();

            IEnumerable<string> result = await sut.GetAISuggestedWordsAsync("привет", "Danish");

            result.Should().Equal("hej");
            openAITranslationServiceMock.Verify(
                x => x.GetTranslationSuggestionsAsync("привет", "Russian", "Danish", It.IsAny<CancellationToken>()),
                Times.Once);
        }

        #endregion

        #region Tests for TranslateAsync

        [TestMethod]
        public async Task TranslateAsync_WhenSearchTermsStall_WaitsFourSecondsAfterTextIsReady()
        {
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish };
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var output = CreateOutputWithOneDefinition();
            var text = new TaskCompletionSource<Translation.TranslationOutput?>();
            ai.Setup(s => s.TranslateAsync(It.IsAny<Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .Returns(text.Task);
            var terms = new TaskCompletionSource<IReadOnlyList<Translation.EnglishSearchTerm>>();
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .Returns(terms.Task);
            var sut = CreateServiceWithDanishSearchEnabled();

            var pending = sut.TranslateAsync(word, "Danish", "Russian");
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            text.SetResult(output);
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(6));

            elapsed.Elapsed.Should().BeCloseTo(TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(750));
            result.Definition.Headword.Translation.Should().Be(output.Definition.HeadwordTranslation);
            ai.Verify(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(),
                It.IsAny<IReadOnlyList<SpanishDictArticle>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [TestMethod]
        public async Task TranslateAsync_WhenOneArticleStalls_MatchesCompletedArticlesAfterTextIsReady()
        {
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish };
            var output = CreateOutputWithOneDefinition();
            var text = new TaskCompletionSource<Translation.TranslationOutput?>();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            ai.Setup(s => s.TranslateAsync(It.IsAny<Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .Returns(text.Task);
            Translation.EnglishSearchTerm[] terms = [new(1, 1, "treasure"), new(1, 2, "tax")];
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(terms);
            const string url = "https://example.org/treasure.jpg";
            var candidate = new IllustratedTranslation("treasure", "noun", "hoard of wealth", "tesoro", null, [], url);
            SpanishDictArticle[] completed = [new SpanishDictArticle(terms[0], [candidate])];
            var dictionary = _fixture.Freeze<Mock<ISpanishDictService>>();
            dictionary.Setup(s => s.GetArticlesAsync(terms, It.IsAny<CancellationToken>(), It.IsAny<CancellationToken>()))
                .Returns(async (IReadOnlyList<Translation.EnglishSearchTerm> _, CancellationToken token, CancellationToken deadline) =>
                {
                    var cutoff = new TaskCompletionSource();
                    using var registration = deadline.Register(() => cutoff.TrySetResult());
                    await cutoff.Task.WaitAsync(token);
                    return completed;
                });
            var images = new Translation.MeaningImageUrls();
            images.Add(1, 1, url);
            ai.Setup(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(), completed, It.IsAny<CancellationToken>()))
                .Returns(async (Translation.DefinitionInput _, IReadOnlyList<SpanishDictArticle> _, CancellationToken token) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(3.5), token);
                    return images;
                });
            var sut = CreateServiceWithDanishSearchEnabled();

            var pending = sut.TranslateAsync(word, "Danish", "Russian");
            text.SetResult(output);
            var result = await pending.WaitAsync(TimeSpan.FromSeconds(9));

            result.Definition.Headword.Translation.Should().Be(output.Definition.HeadwordTranslation);
            result.Definition.Contexts.First().Meanings.First().ImageUrl.Should().Be(url);
            ai.Verify(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(), completed, It.IsAny<CancellationToken>()), Times.Once);
        }

        [TestMethod]
        public async Task TranslateAsync_WhenMatchingIgnoresCancellation_ReturnsTextAfterFourSeconds()
        {
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish };
            var output = CreateOutputWithOneDefinition();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            ai.Setup(s => s.TranslateAsync(It.IsAny<Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(output);
            Translation.EnglishSearchTerm[] terms = [new(1, 1, "tax")];
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(terms);
            var dictionary = _fixture.Freeze<Mock<ISpanishDictService>>();
            var candidate = new IllustratedTranslation("tax", "noun", "finance", "impuesto", null, [], "https://example.org/tax.jpg");
            dictionary.Setup(s => s.GetArticlesAsync(terms, It.IsAny<CancellationToken>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([new SpanishDictArticle(terms[0], [candidate])]);
            var matcher = new TaskCompletionSource<Translation.MeaningImageUrls>();
            ai.Setup(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(),
                It.IsAny<IReadOnlyList<SpanishDictArticle>>(), It.IsAny<CancellationToken>())).Returns(matcher.Task);
            var sut = CreateServiceWithDanishSearchEnabled();

            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var result = await sut.TranslateAsync(word, "Danish", "Russian").WaitAsync(TimeSpan.FromSeconds(7));

            elapsed.Elapsed.Should().BeCloseTo(TimeSpan.FromSeconds(4), TimeSpan.FromMilliseconds(750));
            result.Definition.Headword.Translation.Should().Be(output.Definition.HeadwordTranslation);
            result.Definition.Contexts.SelectMany(c => c.Meanings).Should().OnlyContain(m => m.ImageUrl == null);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TranslateAsync_WhenMatchingEnds_ReturnsTextAndOnlyConfirmedImages(bool matchingFails)
        {
            var definition = _fixture.Create<Definition>() with
            {
                Contexts =
                [
                    new Context("first", "1", [_fixture.Create<Meaning>(), _fixture.Create<Meaning>()]),
                    new Context("second", "2", [_fixture.Create<Meaning>()])
                ]
            };
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish, Definition = definition };
            var output = CreateOutputWithOneDefinition();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            ai.Setup(s => s.TranslateAsync(It.IsAny<Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(output);
            IReadOnlyList<Translation.EnglishSearchTerm> terms = [new Translation.EnglishSearchTerm(2, 1, "treasure")];
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(terms);
            const string url = "https://example.org/treasure.jpg";
            var candidate = new IllustratedTranslation("treasure", "noun", "hoard of wealth", "tesoro", null, [], url);
            IReadOnlyList<SpanishDictArticle> articles = [new SpanishDictArticle(terms[0], [candidate])];
            var dictionary = _fixture.Freeze<Mock<ISpanishDictService>>();
            dictionary.Setup(s => s.GetArticlesAsync(terms, It.IsAny<CancellationToken>(), It.IsAny<CancellationToken>())).ReturnsAsync(articles);
            var match = ai.Setup(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(), articles, It.IsAny<CancellationToken>()));
            if (matchingFails)
            {
                match.ThrowsAsync(new InvalidOperationException("Matcher unavailable"));
            }
            else
            {
                var images = new Translation.MeaningImageUrls();
                images.Add(2, 1, url);
                match.ReturnsAsync(images);
            }
            var sut = CreateServiceWithDanishSearchEnabled();

            var result = await sut.TranslateAsync(word, "Danish", "Russian");

            ai.Verify(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(), articles, It.IsAny<CancellationToken>()), Times.Once);
            result.Definition.Headword.Translation.Should().Be(output.Definition.HeadwordTranslation);
            var contexts = result.Definition.Contexts.ToArray();
            contexts[0].Meanings.Should().OnlyContain(m => m.ImageUrl == null);
            contexts[1].Meanings.Single().ImageUrl.Should().Be(matchingFails ? null : url);
        }

        [TestMethod]
        public async Task TranslateAsync_WhenSpanishDictTimesOut_ReturnsTheTextTranslation()
        {
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish };
            var output = CreateOutputWithOneDefinition();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            ai.Setup(s => s.TranslateAsync(It.IsAny<Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(output);
            IReadOnlyList<Translation.EnglishSearchTerm> terms = [new Translation.EnglishSearchTerm(1, 1, "treasure")];
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(terms);
            var dictionary = _fixture.Freeze<Mock<ISpanishDictService>>();
            dictionary.Setup(s => s.GetArticlesAsync(terms, It.IsAny<CancellationToken>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException());
            var sut = CreateServiceWithDanishSearchEnabled();

            var result = await sut.TranslateAsync(word, "Danish", "Russian");

            dictionary.Verify(s => s.GetArticlesAsync(terms, It.IsAny<CancellationToken>(), It.IsAny<CancellationToken>()), Times.Once);
            result.Definition.Headword.Translation.Should().Be(output.Definition.HeadwordTranslation);
        }

        [TestMethod]
        public async Task TranslateAsync_EnabledDanishLookupStartsBeforeTranslationFinishesAndCanFailIndependently()
        {
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish };
            var flags = _fixture.Freeze<Mock<ILaunchDarklyService>>();
            flags.Setup(f => f.GetBooleanFlag(TranslationsService.DanishImagePhrasesFlag, false)).Returns(true);
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var translation = new TaskCompletionSource<TranslatorApp.Models.Translation.TranslationOutput?>(TaskCreationOptions.RunContinuationsAsynchronously);
            ai.Setup(s => s.TranslateAsync(It.IsAny<TranslatorApp.Models.Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .Returns(translation.Task);
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<TranslatorApp.Models.Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Search unavailable"));
            var sut = _fixture.Create<TranslationsService>();

            var pending = sut.TranslateAsync(word, "Danish", "Russian");

            ai.Verify(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<TranslatorApp.Models.Translation.DefinitionInput>(), It.IsAny<CancellationToken>()), Times.Once);
            translation.SetResult(null);
            (await pending).Word.Should().Be(word.Word);
        }

        [TestMethod]
        public async Task TranslateAsync_TranslationFailureCancelsPendingDanishSearch()
        {
            var word = _fixture.Create<WordModel>() with { SourceLanguage = SourceLanguage.Danish };
            var flags = _fixture.Freeze<Mock<ILaunchDarklyService>>();
            flags.Setup(f => f.GetBooleanFlag(TranslationsService.DanishImagePhrasesFlag, false)).Returns(true);
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var translation = new TaskCompletionSource<TranslatorApp.Models.Translation.TranslationOutput?>(TaskCreationOptions.RunContinuationsAsynchronously);
            ai.Setup(s => s.TranslateAsync(It.IsAny<TranslatorApp.Models.Translation.TranslationInput>(), It.IsAny<CancellationToken>()))
                .Returns(translation.Task);
            CancellationToken lookupToken = default;
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<TranslatorApp.Models.Translation.DefinitionInput>(), It.IsAny<CancellationToken>()))
                .Returns(async (Translation.DefinitionInput _, CancellationToken token) =>
                {
                    lookupToken = token;
                    await Task.Delay(Timeout.Infinite, token);
                    return Array.Empty<TranslatorApp.Models.Translation.EnglishSearchTerm>();
                });
            var sut = _fixture.Create<TranslationsService>();

            var pending = sut.TranslateAsync(word, "Danish", "Russian");
            translation.SetException(new InvalidOperationException("Translation failed"));

            Func<Task> action = () => pending;
            await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("Translation failed");
            lookupToken.IsCancellationRequested.Should().BeTrue();
        }

        [TestMethod]
        [DataRow(SourceLanguage.Spanish, true)]
        [DataRow(SourceLanguage.Danish, false)]
        public async Task TranslateAsync_WhenDanishImagePhrasesFlagDisabledOrLanguageIsSpanish_TranslatesTextAndSkipsImageLookup(
            SourceLanguage language,
            bool enabled)
        {
            var flags = _fixture.Freeze<Mock<ILaunchDarklyService>>();
            flags.Setup(f => f.GetBooleanFlag(TranslationsService.DanishImagePhrasesFlag, false)).Returns(enabled);
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var dictionary = _fixture.Freeze<Mock<ISpanishDictService>>();
            var word = _fixture.Create<WordModel>() with { SourceLanguage = language };
            var sut = _fixture.Create<TranslationsService>();

            await sut.TranslateAsync(word, language.ToString(), "Russian");

            ai.Verify(s => s.TranslateAsync(It.IsAny<Translation.TranslationInput>(), It.IsAny<CancellationToken>()), Times.Once);
            ai.Verify(s => s.GenerateEnglishSearchTermsAsync(It.IsAny<Translation.DefinitionInput>(), It.IsAny<CancellationToken>()), Times.Never);
            dictionary.Verify(s => s.GetArticlesAsync(It.IsAny<IReadOnlyList<Translation.EnglishSearchTerm>>(),
                It.IsAny<CancellationToken>(), It.IsAny<CancellationToken>()), Times.Never);
            ai.Verify(s => s.MatchIllustratedSensesAsync(It.IsAny<Translation.DefinitionInput>(),
                It.IsAny<IReadOnlyList<SpanishDictArticle>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [TestMethod]
        public async Task TranslateAsync_CallsOpenAITranslationService()
        {
            WordModel wordModel = _fixture.Create<WordModel>();
            string sourceLanguage = _fixture.Create<string>();
            string destinationLanguage = _fixture.Create<string>();

            var openAITranslationServiceMock = _fixture.Freeze<Mock<IOpenAITranslationService>>();

            var sut = _fixture.Create<TranslationsService>();
            await sut.TranslateAsync(wordModel, sourceLanguage, destinationLanguage);

            openAITranslationServiceMock.Verify(
                x => x.TranslateAsync(It.IsAny<TranslatorApp.Models.Translation.TranslationInput>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        #endregion

        #region Tests for GetDanishSearchTermsAsync

        [TestMethod]
        public async Task GetDanishSearchTermsAsync_WhenDanishImagePhrasesFlagEnabled_SendsTheWholeDefinitionOnceWithCallerToken()
        {
            var definition = _fixture.Create<Translation.DefinitionInput>();
            using var caller = new CancellationTokenSource();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(definition, caller.Token))
                .ReturnsAsync([new Translation.EnglishSearchTerm(1, 1, "treasure")]);
            var sut = CreateServiceWithDanishSearchEnabled();

            await sut.GetDanishSearchTermsAsync(definition, caller.Token);

            ai.Verify(s => s.GenerateEnglishSearchTermsAsync(definition, caller.Token), Times.Once);
            ai.VerifyNoOtherCalls();
        }

        [TestMethod]
        public async Task GetDanishSearchTermsAsync_NoMeanings_SkipsOpenAI()
        {
            var definition = new Translation.DefinitionInput(
                new Translation.HeadwordInput("skat", "substantiv", "", []),
                [new Translation.ContextInput(1, null, [])]);
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var sut = CreateServiceWithDanishSearchEnabled();

            await sut.GetDanishSearchTermsAsync(definition, CancellationToken.None);

            ai.VerifyNoOtherCalls();
        }

        [TestMethod]
        public async Task GetDanishSearchTermsAsync_WhenDanishImagePhrasesFlagDisabled_SkipsOpenAI()
        {
            var flags = _fixture.Freeze<Mock<ILaunchDarklyService>>();
            flags.Setup(f => f.GetBooleanFlag(TranslationsService.DanishImagePhrasesFlag, false)).Returns(false);
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var sut = _fixture.Create<TranslationsService>();

            await sut.GetDanishSearchTermsAsync(_fixture.Create<Translation.DefinitionInput>(), CancellationToken.None);

            ai.VerifyNoOtherCalls();
        }

        [TestMethod]
        public async Task GetDanishSearchTermsAsync_SearchFails_LogsWarningAndReturns()
        {
            var definition = _fixture.Create<Translation.DefinitionInput>();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var logger = _fixture.Freeze<Mock<ILogger<TranslationsService>>>();
            var failure = new InvalidOperationException("Search unavailable");
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(definition, CancellationToken.None)).ThrowsAsync(failure);
            var sut = CreateServiceWithDanishSearchEnabled();

            await sut.GetDanishSearchTermsAsync(definition, CancellationToken.None);

            logger.Verify(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(),
                failure, It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
        }

        [TestMethod]
        public async Task GetDanishSearchTermsAsync_CancellationStopsWaitingForPendingSearch()
        {
            var definition = _fixture.Create<Translation.DefinitionInput>();
            using var caller = new CancellationTokenSource();
            var ai = _fixture.Freeze<Mock<IOpenAITranslationService>>();
            var pending = new TaskCompletionSource<IReadOnlyList<Translation.EnglishSearchTerm>>();
            ai.Setup(s => s.GenerateEnglishSearchTermsAsync(definition, caller.Token)).Returns(pending.Task);
            var sut = CreateServiceWithDanishSearchEnabled();

            var search = sut.GetDanishSearchTermsAsync(definition, caller.Token);
            search.IsCompleted.Should().BeFalse();
            caller.Cancel();

            await search.WaitAsync(TimeSpan.FromSeconds(1));
        }

        #endregion

        #region Tests for CreateTranslationInputFromWordModel

        [TestMethod]
        public void CreateTranslationInputFromWordModel_Should_ReturnTranslationInput()
        {
            SourceLanguage sourceLanguage = SourceLanguage.Danish;
            string destinationLanguage = _fixture.Create<string>();
            WordModel wordModel = _fixture.Create<WordModel>() with { SourceLanguage = sourceLanguage };

            var sut = _fixture.Create<TranslationsService>();
            TranslatorApp.Models.Translation.TranslationInput result = sut.CreateTranslationInputFromWordModel(wordModel, sourceLanguage.ToString(), destinationLanguage);

            result.Should().NotBeNull();
            result.Version.Should().Be("2");
            result.SourceLanguage.Should().Be(sourceLanguage.ToString());
            result.DestinationLanguage.Should().Be(destinationLanguage);

            Definition definition = wordModel.Definition;

            // Headword is taken from the first meaning
            Meaning firstMeaning = definition.Contexts.First().Meanings.First();

            TranslatorApp.Models.Translation.DefinitionInput inputDefinition = result.Definition;

            inputDefinition.Headword.Text.Should().Be(definition.Headword.Original);
            inputDefinition.Headword.PartOfSpeech.Should().Be(definition.PartOfSpeech);
            inputDefinition.Headword.Meaning.Should().Be(firstMeaning.Original);
            inputDefinition.Headword.Examples.Should().HaveCount(firstMeaning.Examples.Count());

            inputDefinition.Contexts.Should().HaveCount(definition.Contexts.Count());

            int contextIndex = 1;
            foreach (Context context in definition.Contexts)
            {
                TranslatorApp.Models.Translation.ContextInput inputContext = inputDefinition.Contexts.First(x => x.id == contextIndex);
                inputContext.Meanings.Should().HaveCount(context.Meanings.Count());

                TranslatorApp.Models.Translation.MeaningInput firstInputMeaning = inputContext.Meanings.First();
                Meaning firstMeaningInContext = context.Meanings.First();

                firstInputMeaning.Text.Should().Be(firstMeaningInContext.Original);
                firstInputMeaning.Examples.Should().HaveCount(firstMeaningInContext.Examples.Count());
                firstInputMeaning.id.Should().Be(1);

                inputContext.Meanings.Last().id.Should().Be(inputContext.Meanings.Count());

                contextIndex++;
            }
        }

        [TestMethod]
        public void CreateTranslationInputFromWordModel_ForSlå_AddsDefinitionToTranslationInput()
        {
            SourceLanguage sourceLanguage = SourceLanguage.Danish;
            string destinationLanguage = _fixture.Create<string>();
            WordModel wordModel = CreateWordModelForSlå();

            var sut = _fixture.Create<TranslationsService>();
            TranslatorApp.Models.Translation.TranslationInput result = sut.CreateTranslationInputFromWordModel(wordModel, sourceLanguage.ToString(), destinationLanguage);

            result.Should().NotBeNull();
            result.Version.Should().Be("2");
            result.SourceLanguage.Should().Be(sourceLanguage.ToString());
            result.DestinationLanguage.Should().Be(destinationLanguage);

            TranslatorApp.Models.Translation.DefinitionInput inputDefinition;
            TranslatorApp.Models.Translation.ContextInput inputContext;

            /***********************************************************************/
            // Afeitar
            /***********************************************************************/
            inputDefinition = result.Definition;
            inputDefinition.Headword.Text.Should().Be("slå om-nederdel");
            inputDefinition.Headword.PartOfSpeech.Should().Be("transitive verb");
            inputDefinition.Headword.Meaning.Should().Be("");
            inputDefinition.Headword.Examples.Should().HaveCount(0);

            inputContext = inputDefinition.Contexts.First();
            inputContext.Meanings.Should().HaveCount(0);
        }

        [TestMethod]
        public void CreateTranslationInputFromWordModel_ForAfeitar_AddsDefinitionToTranslationInput()
        {
            SourceLanguage sourceLanguage = SourceLanguage.Spanish;
            string destinationLanguage = _fixture.Create<string>();
            WordModel wordModel = CreateWordModelForAefitar();

            var sut = _fixture.Create<TranslationsService>();
            TranslatorApp.Models.Translation.TranslationInput result = sut.CreateTranslationInputFromWordModel(wordModel, sourceLanguage.ToString(), destinationLanguage);

            result.Should().NotBeNull();
            result.Version.Should().Be("2");
            result.SourceLanguage.Should().Be(sourceLanguage.ToString());
            result.DestinationLanguage.Should().Be(destinationLanguage);

            TranslatorApp.Models.Translation.DefinitionInput inputDefinition;
            TranslatorApp.Models.Translation.ContextInput inputContext;
            TranslatorApp.Models.Translation.MeaningInput inputMeaning;

            /***********************************************************************/
            // Afeitar
            /***********************************************************************/
            inputDefinition = result.Definition;
            inputDefinition.Headword.Text.Should().Be("afeitar");
            inputDefinition.Headword.PartOfSpeech.Should().Be("transitive verb");
            inputDefinition.Headword.Meaning.Should().Be("to shave");
            inputDefinition.Headword.Examples.Should().HaveCount(1);

            inputContext = inputDefinition.Contexts.First();
            inputContext.Meanings.Should().HaveCount(1);
            inputMeaning = inputContext.Meanings.First();
            inputMeaning.id.Should().Be(1);
            inputMeaning.Text.Should().Be("to shave");
            inputMeaning.Examples.Should().HaveCount(1);
            inputMeaning.Examples.First().Should().Be("Para el verano, papá decidió afeitar al perro.");
        }

        [TestMethod]
        public void CreateTranslationInputFromWordModel_ForToShave_AddsDefinitionToTranslationInput()
        {
            const string sourceLanguage = "English";
            string destinationLanguage = _fixture.Create<string>();
            WordModel wordModel = CreateWordModelForToShave();

            var sut = _fixture.Create<TranslationsService>();
            TranslatorApp.Models.Translation.TranslationInput result = sut.CreateTranslationInputFromWordModel(wordModel, sourceLanguage, destinationLanguage);

            result.Should().NotBeNull();
            result.Version.Should().Be("2");
            result.SourceLanguage.Should().Be(sourceLanguage);
            result.DestinationLanguage.Should().Be(destinationLanguage);

            TranslatorApp.Models.Translation.DefinitionInput inputDefinition;
            TranslatorApp.Models.Translation.ContextInput inputContext;
            TranslatorApp.Models.Translation.MeaningInput inputMeaning;

            /***********************************************************************/
            // Shave
            /***********************************************************************/
            inputDefinition = result.Definition;
            inputDefinition.Headword.Text.Should().Be("shave");
            inputDefinition.Headword.PartOfSpeech.Should().Be("transitive verb");
            inputDefinition.Headword.Meaning.Should().Be("afeitarse");
            inputDefinition.Headword.Examples.Should().HaveCount(1);

            inputContext = inputDefinition.Contexts.First();
            inputContext.Meanings.Should().HaveCount(1);
            inputMeaning = inputContext.Meanings.First();
            inputMeaning.id.Should().Be(1);
            inputMeaning.Text.Should().Be("afeitarse");
            inputMeaning.Examples.Should().HaveCount(1);
            inputMeaning.Examples.First().Should().Be("How often do you shave your beard?");
        }

        [TestMethod]
        public void CreateTranslationInputFromWordModel_ForCoche_Adds4ContextsToTranslationInput()
        {
            SourceLanguage sourceLanguage = SourceLanguage.Spanish;
            string destinationLanguage = _fixture.Create<string>();
            WordModel wordModel = CreateWordModelForCoche();

            var sut = _fixture.Create<TranslationsService>();
            TranslatorApp.Models.Translation.TranslationInput result = sut.CreateTranslationInputFromWordModel(wordModel, sourceLanguage.ToString(), destinationLanguage);

            result.Should().NotBeNull();
            result.Version.Should().Be("2");
            result.SourceLanguage.Should().Be(sourceLanguage.ToString());
            result.DestinationLanguage.Should().Be(destinationLanguage);

            TranslatorApp.Models.Translation.DefinitionInput inputDefinition = result.Definition;
            inputDefinition.Headword.Text.Should().Be("el coche");
            inputDefinition.Headword.PartOfSpeech.Should().Be("masculine noun");
            inputDefinition.Headword.Meaning.Should().Be("car");
            inputDefinition.Headword.Examples.Should().HaveCount(1);

            TranslatorApp.Models.Translation.ContextInput inputContext;
            TranslatorApp.Models.Translation.MeaningInput inputMeaning;

            /***********************************************************************/
            // Context 1
            /***********************************************************************/
            inputContext = inputDefinition.Contexts.First();
            inputContext.ContextString.Should().Be("(vehicle)");
            inputContext.Meanings.Should().HaveCount(1);
            inputMeaning = inputContext.Meanings.First();
            inputMeaning.id.Should().Be(1);
            inputMeaning.Text.Should().Be("car");
            inputMeaning.Examples.Should().HaveCount(1);
            inputMeaning.Examples.First().Should().Be("Mi coche no prende porque tiene una falla en el motor.");

            /***********************************************************************/
            // Context 2
            /***********************************************************************/
            inputContext = inputDefinition.Contexts.Skip(1).First();
            inputContext.ContextString.Should().Be("(vehicle led by horses)");
            inputContext.Meanings.Should().HaveCount(1);
            inputMeaning = inputContext.Meanings.First();
            inputMeaning.id.Should().Be(1);
            inputMeaning.Text.Should().Be("carriage");
            inputMeaning.Examples.Should().HaveCount(1);
            inputMeaning.Examples.First().Should().Be("Los monarcas llegaron en un coche elegante.");

            /***********************************************************************/
            // Context 3
            /***********************************************************************/
            inputContext = inputDefinition.Contexts.Skip(2).First();
            inputContext.ContextString.Should().Be("(train car)");
            inputContext.Meanings.Should().HaveCount(1);
            inputMeaning = inputContext.Meanings.First();
            inputMeaning.id.Should().Be(1);
            inputMeaning.Text.Should().Be("car");
            inputMeaning.Examples.Should().HaveCount(1);
            inputMeaning.Examples.First().Should().Be("Tu mamá y yo vamos a pasar al coche comedor para almorzar.");

            /***********************************************************************/
            // Context 4
            /***********************************************************************/
            inputContext = inputDefinition.Contexts.Skip(3).First();
            inputContext.ContextString.Should().Be("(for babies)");
            inputContext.Meanings.Should().HaveCount(1);
            inputMeaning = inputContext.Meanings.First();
            inputMeaning.id.Should().Be(1);
            inputMeaning.Text.Should().Be("stroller");
            inputMeaning.Examples.Should().HaveCount(1);
            inputMeaning.Examples.First().Should().Be("La niñita no se quería subir al coche. Quería ir caminando.");
        }

        #endregion

        #region Tests for CreateWordModelFromTranslationOutput

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_WhenContextIsNotReturned_UsesContextFromOriginalModel()
        {
            var originalWordModel = CreateWordModelForSlå();

            var translationOutput = new TranslatorApp.Models.Translation.TranslationOutput(
                Definition: new TranslatorApp.Models.Translation.DefinitionOutput(
                    HeadwordTranslation: _fixture.Create<string>(),
                    HeadwordTranslationEnglish: _fixture.Create<string>(),
                    Contexts: []
                )
            );

            var loggerMock = _fixture.Freeze<Mock<ILogger<TranslationsService>>>();

            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            result.SourceLanguage.Should().Be(originalWordModel.SourceLanguage);
            result.Word.Should().Be(originalWordModel.Word);

            Context originalContext = originalWordModel.Definition.Contexts.First();
            Context translatedContext = result.Definition.Contexts.First();
            translatedContext.ContextEN.Should().Be(originalContext.ContextEN);
            translatedContext.Position.Should().Be(originalContext.Position);
            translatedContext.Meanings.Should().HaveCount(originalContext.Meanings.Count());

            loggerMock.Verify(
                x => x.Log(
                    LogLevel.Warning,
                    It.Is<EventId>(e => e.Id == (int)TranslatorAppEventId.OpenAPIDidNotReturnContext),
                    It.Is<It.IsAnyType>((v, t) => v.ToString()!.Contains("OpenAPI did not return a context. Trying to find a context with id '1', but the returned object has '0' contexts with ids ''.")),
                    It.IsAny<Exception>(),
                    It.IsAny<Func<It.IsAnyType, Exception, string>>()!),
                Times.Once);
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_Should_KeepWord()
        {
            var definition = new Definition(
                Headword: new Headword(Original: _fixture.Create<string>(), English: null, Translation: null),
                PartOfSpeech: _fixture.Create<string>(),
                Endings: _fixture.Create<string>(),
                Contexts: [new Context(ContextEN: _fixture.Create<string>(), Position: _fixture.Create<string>(), Meanings: [_fixture.Create<Meaning>()])]
            );

            var originalWordModel = new WordModel(
                Word: _fixture.Create<string>(),
                SourceLanguage: _fixture.Create<SourceLanguage>(),
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: _fixture.CreateMany<Variant>().ToArray(),
                Expressions: []
            );

            var translationOutput = CreateOutputWithOneDefinition();

            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            result.Word.Should().Be(originalWordModel.Word);
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_Should_KeepSoundUrl()
        {
            var definition = new Definition(
                    Headword: new Headword(Original: _fixture.Create<string>(), English: null, Translation: null),
                    PartOfSpeech: _fixture.Create<string>(),
                    Endings: _fixture.Create<string>(),
                    Contexts: [new Context(ContextEN: _fixture.Create<string>(), Position: _fixture.Create<string>(), Meanings: [_fixture.Create<Meaning>()])]
            );

            var originalWordModel = new WordModel(
                Word: _fixture.Create<string>(),
                SourceLanguage: _fixture.Create<SourceLanguage>(),
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: _fixture.CreateMany<Variant>().ToArray(),
                Expressions: []
            );

            var translationOutput = CreateOutputWithOneDefinition();

            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            result.SoundUrl.Should().Be(originalWordModel.SoundUrl);
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_Should_KeepSoundFileName()
        {
            var definition = new Definition(
                Headword: new Headword(Original: _fixture.Create<string>(), English: null, Translation: null),
                PartOfSpeech: _fixture.Create<string>(),
                Endings: _fixture.Create<string>(),
                Contexts: [new Context(ContextEN: _fixture.Create<string>(), Position: _fixture.Create<string>(), Meanings: [_fixture.Create<Meaning>()])]
            );

            var originalWordModel = new WordModel(
                Word: _fixture.Create<string>(),
                SourceLanguage: _fixture.Create<SourceLanguage>(),
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: _fixture.CreateMany<Variant>().ToArray(),
                Expressions: []
            );

            var translationOutput = CreateOutputWithOneDefinition();

            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            result.SoundFileName.Should().Be(originalWordModel.SoundFileName);
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_Should_KeepVariants()
        {
            var definition = new Definition(
                Headword: new Headword(Original: _fixture.Create<string>(), English: null, Translation: null),
                PartOfSpeech: _fixture.Create<string>(),
                Endings: _fixture.Create<string>(),
                Contexts: [new Context(ContextEN: _fixture.Create<string>(), Position: _fixture.Create<string>(), Meanings: [_fixture.Create<Meaning>()])]
            );

            var originalWordModel = new WordModel(
                Word: _fixture.Create<string>(),
                SourceLanguage: _fixture.Create<SourceLanguage>(),
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: _fixture.CreateMany<Variant>().ToArray(),
                Expressions: []
            );

            var translationOutput = CreateOutputWithOneDefinition();

            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            result.Variants.Should().BeEquivalentTo(originalWordModel.Variants);
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_Should_KeepExpression()
        {
            var definition = new Definition(
                Headword: new Headword(Original: _fixture.Create<string>(), English: null, Translation: null),
                PartOfSpeech: _fixture.Create<string>(),
                Endings: _fixture.Create<string>(),
                Contexts: [new Context(ContextEN: _fixture.Create<string>(), Position: _fixture.Create<string>(), Meanings: [_fixture.Create<Meaning>()])]
            );

            var originalWordModel = new WordModel(
                Word: _fixture.Create<string>(),
                SourceLanguage: _fixture.Create<SourceLanguage>(),
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: _fixture.CreateMany<Variant>().ToArray(),
                Expressions: _fixture.CreateMany<Variant>().ToArray()
            );

            var translationOutput = CreateOutputWithOneDefinition();

            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            result.Expressions.Should().BeEquivalentTo(originalWordModel.Expressions);
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_Should_SetTranslations()
        {
            // Arrange
            var originalDefinition = new Definition(
                Headword: new Headword(Original: _fixture.Create<string>(), English: null, Translation: null),
                PartOfSpeech: _fixture.Create<string>(),
                Endings: _fixture.Create<string>(),
                Contexts: [new Context(ContextEN: _fixture.Create<string>(), Position: _fixture.Create<string>(), Meanings: [_fixture.Create<Meaning>()])]
            );

            var originalWordModel = new WordModel(
                Word: _fixture.Create<string>(),
                SourceLanguage: _fixture.Create<SourceLanguage>(),
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: originalDefinition,
                Variants: _fixture.CreateMany<Variant>().ToArray(),
                Expressions: []
            );

            var translationOutput = CreateOutputWithOneDefinition();

            // Act
            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            Definition definition = result.Definition;

            definition.PartOfSpeech.Should().Be(originalDefinition.PartOfSpeech);
            definition.Endings.Should().Be(originalDefinition.Endings);

            // Check headword
            definition.Headword.Original.Should().Be(originalDefinition.Headword.Original);
            definition.Headword.Translation.Should().NotBeEmpty(); // <-- should be translated
            definition.Headword.English.Should().NotBeEmpty(); // <-- should be translated

            // Check contexts
            definition.Contexts.Should().HaveCount(originalDefinition.Contexts.Count());
            IEnumerator<Context> originalContextsEnumerator = originalDefinition.Contexts.GetEnumerator();
            foreach (Context context in definition.Contexts)
            {
                originalContextsEnumerator.MoveNext();
                Context originalContext = originalContextsEnumerator.Current;

                context.ContextEN.Should().Be(originalContext.ContextEN);
                context.Position.Should().Be(originalContext.Position);

                // Check meanings
                context.Meanings.Should().HaveCount(originalContext.Meanings.Count());
                IEnumerator<Meaning> originalMeaningsEnumerator = originalContext.Meanings.GetEnumerator();

                foreach (Meaning meaning in context.Meanings)
                {
                    originalMeaningsEnumerator.MoveNext();
                    Meaning originalMeaning = originalMeaningsEnumerator.Current;

                    meaning.Original.Should().Be(originalMeaning.Original);

                    meaning.Translation.Should().NotBeEmpty(); // <-- should be translated
                    meaning.AlphabeticalPosition.Should().Be(originalMeaning.AlphabeticalPosition);
                    meaning.Tag.Should().Be(originalMeaning.Tag);
                    meaning.ImageUrl.Should().Be(originalWordModel.SourceLanguage == SourceLanguage.Danish ? null : originalMeaning.ImageUrl);

                    // Check examples
                    meaning.Examples.Should().BeEquivalentTo(originalMeaning.Examples);
                    IEnumerator<Example> originalExamplesEnumerator = originalMeaning.Examples.GetEnumerator();
                    foreach (Example example in meaning.Examples)
                    {
                        originalExamplesEnumerator.MoveNext();
                        Example originalExample = originalExamplesEnumerator.Current;

                        example.Original.Should().Be(originalExample.Original);
                        example.Translation.Should().Be(originalExample.Translation);
                    }
                }
            }
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_ForAfeitar_SetsDefinition()
        {
            // Arrange
            WordModel originalWordModel = CreateWordModelForAefitar();

            var translationOutput = new TranslatorApp.Models.Translation.TranslationOutput(
                new TranslatorApp.Models.Translation.DefinitionOutput(
                    HeadwordTranslation: "брить",
                    HeadwordTranslationEnglish: "to shave",
                    Contexts: [
                        new TranslatorApp.Models.Translation.ContextOutput(
                            id: 1,
                            Meanings: [
                                new TranslatorApp.Models.Translation.MeaningOutput(
                                    id: 1,
                                    MeaningTranslation: "брить"
                                )
                            ]
                        )
                    ]
                )
            );

            // Act
            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            // Assert
            Definition definition = result.Definition;
            definition.PartOfSpeech.Should().Be("transitive verb");
            definition.Endings.Should().BeEmpty();

            // Check headword
            definition.Headword.Original.Should().Be("afeitar");
            definition.Headword.Translation.Should().Be("брить");
            definition.Headword.English.Should().Be("to shave");

            // Check contexts
            definition.Contexts.Should().HaveCount(1);
            Context context = definition.Contexts.First();
            context.ContextEN.Should().Be("(to remove hair)");
            context.Position.Should().Be("1");

            // Check meanings
            context.Meanings.Should().HaveCount(1);
            Meaning meaning = context.Meanings.First();
            meaning.Original.Should().Be("to shave");
            meaning.Translation.Should().Be("брить");
            meaning.AlphabeticalPosition.Should().Be("a.");
            meaning.Tag.Should().BeNull();
            meaning.ImageUrl.Should().BeNull();
            meaning.Examples.Should().HaveCount(1);
            meaning.Examples.First().Original.Should().Be("Para el verano, papá decidió afeitar al perro.");
            meaning.Examples.First().Translation.Should().BeNull();
        }

        [TestMethod]
        public void CreateWordModelFromTranslationOutput_ForCoche_Returns4Contexts()
        {
            // Arrange
            WordModel originalWordModel = CreateWordModelForCoche();

            var translationOutput = new TranslatorApp.Models.Translation.TranslationOutput(
                new TranslatorApp.Models.Translation.DefinitionOutput(
                    HeadwordTranslation: "автомобиль",
                    HeadwordTranslationEnglish: "car",
                    Contexts: [
                        new TranslatorApp.Models.Translation.ContextOutput(
                            id: 1,
                            Meanings: [
                                new TranslatorApp.Models.Translation.MeaningOutput(
                                    id: 1,
                                    MeaningTranslation: "автомобиль"
                                )
                            ]
                        ),
                        new TranslatorApp.Models.Translation.ContextOutput(
                            id: 2,
                            Meanings: [
                                new TranslatorApp.Models.Translation.MeaningOutput(
                                    id: 1,
                                    MeaningTranslation: "повозка"
                                )
                            ]
                        ),
                        new TranslatorApp.Models.Translation.ContextOutput(
                            id: 3,
                            Meanings: [
                                new TranslatorApp.Models.Translation.MeaningOutput(
                                    id: 1,
                                    MeaningTranslation: "вагон"
                                )
                            ]
                        ),
                        new TranslatorApp.Models.Translation.ContextOutput(
                            id: 4,
                            Meanings: [
                                new TranslatorApp.Models.Translation.MeaningOutput(
                                    id: 1,
                                    MeaningTranslation: "коляска"
                                )
                            ]
                        )
                    ]
                )
            );

            // Act
            var sut = _fixture.Create<TranslationsService>();
            WordModel result = sut.CreateWordModelFromTranslationOutput(originalWordModel, translationOutput);

            // Assert
            Definition definition = result.Definition;
            definition.PartOfSpeech.Should().Be("masculine noun");
            definition.Endings.Should().BeEmpty();

            // Check headword
            definition.Headword.Original.Should().Be("el coche");
            definition.Headword.Translation.Should().Be("автомобиль");
            definition.Headword.English.Should().Be("car");

            // Check contexts
            definition.Contexts.Should().HaveCount(4);

            /***********************************************************************/
            // Context 1
            /***********************************************************************/
            Context context = definition.Contexts.First();
            context.Position.Should().Be("1");
            context.ContextEN.Should().Be("(vehicle)");
            context.Meanings.Should().HaveCount(1);
            Meaning meaning = context.Meanings.First();
            meaning.Original.Should().Be("car");
            meaning.Translation.Should().Be("автомобиль");
            meaning.AlphabeticalPosition.Should().Be("a.");
            meaning.Examples.Should().HaveCount(1);
            meaning.Examples.First().Original.Should().Be("Mi coche no prende porque tiene una falla en el motor.");
            meaning.Examples.First().Translation.Should().BeNull();

            /***********************************************************************/
            // Context 2
            /***********************************************************************/
            context = definition.Contexts.Skip(1).First();
            context.Position.Should().Be("2");
            context.ContextEN.Should().Be("(vehicle led by horses)");
            context.Meanings.Should().HaveCount(1);
            meaning = context.Meanings.First();
            meaning.Original.Should().Be("carriage");
            meaning.Translation.Should().Be("повозка");
            meaning.AlphabeticalPosition.Should().Be("a.");
            meaning.Examples.Should().HaveCount(1);
            meaning.Examples.First().Original.Should().Be("Los monarcas llegaron en un coche elegante.");
            meaning.Examples.First().Translation.Should().BeNull();

            /***********************************************************************/
            // Context 3
            /***********************************************************************/
            context = definition.Contexts.Skip(2).First();
            context.Position.Should().Be("3");
            context.ContextEN.Should().Be("(train car)");
            context.Meanings.Should().HaveCount(1);
            meaning = context.Meanings.First();
            meaning.Original.Should().Be("car");
            meaning.Translation.Should().Be("вагон");
            meaning.AlphabeticalPosition.Should().Be("a.");
            meaning.Examples.Should().HaveCount(1);
            meaning.Examples.First().Original.Should().Be("Tu mamá y yo vamos a pasar al coche comedor para almorzar.");
            meaning.Examples.First().Translation.Should().BeNull();

            /***********************************************************************/
            // Context 4
            /***********************************************************************/
            context = definition.Contexts.Skip(3).First();
            context.Position.Should().Be("4");
            context.ContextEN.Should().Be("(for babies)");
            context.Meanings.Should().HaveCount(1);
            meaning = context.Meanings.First();
            meaning.Original.Should().Be("stroller");
            meaning.Translation.Should().Be("коляска");
            meaning.AlphabeticalPosition.Should().Be("a.");
            meaning.Examples.Should().HaveCount(1);
            meaning.Examples.First().Original.Should().Be("La niñita no se quería subir al coche. Quería ir caminando.");
            meaning.Examples.First().Translation.Should().BeNull();
        }

        #endregion

        #region Private Methods

        private TranslationsService CreateServiceWithDanishSearchEnabled()
        {
            var flags = _fixture.Freeze<Mock<ILaunchDarklyService>>();
            flags.Setup(f => f.GetBooleanFlag(TranslationsService.DanishImagePhrasesFlag, false)).Returns(true);
            return _fixture.Create<TranslationsService>();
        }

        private WordModel CreateWordModelForSlå()
        {
            var definition = new Definition(
                Headword: new Headword(Original: "slå om-nederdel", English: null, Translation: null),
                PartOfSpeech: "transitive verb",
                Endings: "",
                Contexts: new[]
                {
                    new Context(
                        ContextEN: "",
                        Position: "1",
                        Meanings: Enumerable.Empty<Meaning>())
                });

            WordModel wordModel = new WordModel(
                Word: "afeitar",
                SourceLanguage: SourceLanguage.Danish,
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: Enumerable.Empty<Variant>(),
                Expressions: []);

            return wordModel;
        }

        private WordModel CreateWordModelForAefitar()
        {
            var definition = new Definition(
                Headword: new Headword(Original: "afeitar", English: null, Translation: null),
                PartOfSpeech: "transitive verb",
                Endings: "",
                Contexts: new[]
                {
                    new Context(
                        ContextEN: "(to remove hair)",
                        Position: "1",
                        Meanings: new[]
                        {
                            new Meaning(
                                Original: "to shave",
                                Translation: null,
                                AlphabeticalPosition: "a.",
                                Tag: null,
                                ImageUrl: null,
                                LookupUrl: "https://www.spanishdict.com/translate/to%20shave?langFrom=en",
                                Examples: [ new Example(Original: "Para el verano, papá decidió afeitar al perro.", Translation: null) ]
                            )
                        })
                });

            WordModel wordModel = new WordModel(
                Word: "afeitar",
                SourceLanguage: SourceLanguage.Spanish,
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: Enumerable.Empty<Variant>(),
                Expressions: []);

            return wordModel;
        }

        private WordModel CreateWordModelForToShave()
        {
            var definition = new Definition(
                Headword: new Headword(Original: "shave", English: null, Translation: null),
                PartOfSpeech: "transitive verb",
                Endings: "",
                Contexts: new[]
                {
                    new Context(
                        ContextEN: "(to remove the hair from)",
                        Position: "1",
                        Meanings: new[]
                        {
                            new Meaning(
                                Original: "afeitarse",
                                Translation: null,
                                AlphabeticalPosition: "a.",
                                Tag: null,
                                ImageUrl: null,
                                LookupUrl: "https://www.spanishdict.com/translate/afeitarse?langFrom=es",
                                Examples: [ new Example(Original: "How often do you shave your beard?", Translation: null) ]
                            )
                        })
                });

            WordModel wordModel = new WordModel(
                Word: "shave",
                SourceLanguage: SourceLanguage.Spanish,
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: Enumerable.Empty<Variant>(),
                Expressions: []);

            return wordModel;
        }

        private WordModel CreateWordModelForCoche()
        {
            var definition = new Definition(
                Headword: new Headword(Original: "el coche", English: null, Translation: null),
                PartOfSpeech: "masculine noun",
                Endings: "",
                Contexts: [
                    new Context(
                        ContextEN: "(vehicle)",
                        Position: "1",
                        Meanings: [
                            new Meaning(
                                Original: "car",
                                Translation: null,
                                AlphabeticalPosition: "a.",
                                Tag: null,
                                ImageUrl: null,
                                LookupUrl: "https://www.spanishdict.com/translate/car?langFrom=en",
                                Examples: [ new Example(Original: "Mi coche no prende porque tiene una falla en el motor.", Translation: null) ]
                            )
                        ]),
                    new Context(
                        ContextEN: "(vehicle led by horses)",
                        Position: "2",
                        Meanings: [
                            new Meaning(
                                Original: "carriage",
                                Translation: null,
                                AlphabeticalPosition: "a.",
                                Tag: null,
                                ImageUrl: null,
                                LookupUrl: "https://www.spanishdict.com/translate/carriage?langFrom=en",
                                Examples: [ new Example(Original: "Los monarcas llegaron en un coche elegante.", Translation: null) ]
                            )
                        ]),
                    new Context(
                        ContextEN: "(train car)",
                        Position: "3",
                        Meanings: [
                            new Meaning(
                                Original: "car",
                                Translation: null,
                                AlphabeticalPosition: "a.",
                                Tag: null,
                                ImageUrl: null,
                                LookupUrl: "https://www.spanishdict.com/translate/car?langFrom=en",
                                Examples: [ new Example(Original: "Tu mamá y yo vamos a pasar al coche comedor para almorzar.", Translation: null) ]
                            )
                        ]),
                    new Context(
                        ContextEN: "(for babies)",
                        Position: "4",
                        Meanings: [
                            new Meaning(
                                Original: "stroller",
                                Translation: null,
                                AlphabeticalPosition: "a.",
                                Tag: null,
                                ImageUrl: null,
                                LookupUrl: "https://www.spanishdict.com/translate/stroller?langFrom=en",
                                Examples: [ new Example(Original: "La niñita no se quería subir al coche. Quería ir caminando.", Translation: null) ]
                            )
                        ])
                ]
            );

            WordModel wordModel = new WordModel(
                Word: "el coche",
                SourceLanguage: SourceLanguage.Spanish,
                SoundUrl: _fixture.Create<Uri>().ToString(),
                SoundFileName: _fixture.Create<string>(),
                Definition: definition,
                Variants: Enumerable.Empty<Variant>(),
                Expressions: []);

            return wordModel;
        }

        private TranslatorApp.Models.Translation.TranslationOutput CreateOutputWithOneDefinition()
        {
            var translationOutput = new TranslatorApp.Models.Translation.TranslationOutput(
                Definition: new TranslatorApp.Models.Translation.DefinitionOutput(
                    HeadwordTranslation: _fixture.Create<string>(),
                    HeadwordTranslationEnglish: _fixture.Create<string>(),
                    Contexts: [
                        new TranslatorApp.Models.Translation.ContextOutput(
                            id: 1,
                            Meanings: [
                                new TranslatorApp.Models.Translation.MeaningOutput(
                                    id: 0,
                                    MeaningTranslation: _fixture.Create<string>())
                            ]
                        )
                    ]
                )
            );

            return translationOutput;
        }

        #endregion
    }
}