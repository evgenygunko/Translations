// Ignore Spelling: App

using TranslatorApp.Models;
using TranslatorApp.Models.Translation;

namespace TranslatorApp.Services
{
    public interface ITranslationsService
    {
        Task<WordModel> TranslateAsync(WordModel wordModel, string sourceLanguage, string destinationLanguage, CancellationToken cancellationToken = default);

        Task<IEnumerable<string>> GetAISuggestedWordsAsync(string searchTerm, string destinationLanguage, CancellationToken cancellationToken = default);
    }

    public class TranslationsService : ITranslationsService
    {
        public const string DanishImagePhrasesFlag = "enable-danish-image-phrases";

        private static readonly TimeSpan ImageLookupStageTimeout = TimeSpan.FromSeconds(4);

        private readonly ISpanishDictService _spanishDictService;
        private readonly ILaunchDarklyService _launchDarklyService;
        private readonly IOpenAITranslationService _openAITranslationService;
        private readonly ILogger<TranslationsService> _logger;

        public TranslationsService(
            ISpanishDictService spanishDictService,
            ILaunchDarklyService launchDarklyService,
            IOpenAITranslationService openAITranslationService,
            ILogger<TranslationsService> logger)
        {
            _spanishDictService = spanishDictService;
            _launchDarklyService = launchDarklyService;
            _openAITranslationService = openAITranslationService;
            _logger = logger;
        }

        #region Public Methods

        public async Task<IEnumerable<string>> GetAISuggestedWordsAsync(
            string searchTerm,
            string destinationLanguage,
            CancellationToken cancellationToken = default)
        {
            const string sourceLanguage = "Russian";

            return await _openAITranslationService.GetTranslationSuggestionsAsync(
                searchTerm,
                sourceLanguage,
                destinationLanguage,
                cancellationToken);
        }

        public async Task<WordModel> TranslateAsync(
            WordModel wordModel,
            string sourceLanguage,
            string destinationLanguage,
            CancellationToken cancellationToken = default)
        {
            Models.Translation.TranslationInput translationInput = CreateTranslationInputFromWordModel(wordModel, sourceLanguage, destinationLanguage);

            var translation = _openAITranslationService.TranslateAsync(translationInput, cancellationToken);
            Models.Translation.TranslationOutput? output;
            MeaningImageUrls? imageUrls = null;
            if (wordModel.SourceLanguage == SourceLanguage.Danish)
            {
                using var imageLookupCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                using var articleDeadline = CancellationTokenSource.CreateLinkedTokenSource(imageLookupCancellation.Token);
                var danishImagesTask = GetDanishImagesAsync(translationInput.Definition, articleDeadline.Token, imageLookupCancellation.Token);
                try
                {
                    output = await translation;
                    // Search terms and downloads share the first stage. Matching gets a fresh budget.
                    imageLookupCancellation.CancelAfter(ImageLookupStageTimeout + ImageLookupStageTimeout);
                    articleDeadline.CancelAfter(ImageLookupStageTimeout);
                    imageUrls = await danishImagesTask;
                }
                finally
                {
                    imageLookupCancellation.Cancel();
                }
            }
            else
            {
                output = await translation;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return CreateWordModelFromTranslationOutput(wordModel, output, imageUrls);
        }

        #endregion

        #region Internal Methods
        internal Models.Translation.TranslationInput CreateTranslationInputFromWordModel(WordModel wordModel, string sourceLanguage, string destinationLanguage)
        {
            var definition = wordModel.Definition;
            Meaning? firstMeaning = definition.Contexts.FirstOrDefault()?.Meanings.FirstOrDefault();

            var headwordToTranslate = new Models.Translation.HeadwordInput(
                Text: definition.Headword.Original,
                PartOfSpeech: definition.PartOfSpeech,
                Meaning: firstMeaning?.Original ?? "",
                Examples: firstMeaning?.Examples?.Select(e => e.Original) ?? Enumerable.Empty<string>());

            var contextsToTranslate = new List<Models.Translation.ContextInput>();
            foreach (var context in definition.Contexts)
            {
                var inputMeanings = new List<Models.Translation.MeaningInput>();

                foreach (var meaning in context.Meanings)
                {
                    inputMeanings.Add(new Models.Translation.MeaningInput(
                        id: inputMeanings.Count + 1,
                        Text: meaning.Original,
                        PartOfSpeech: definition.PartOfSpeech,
                        Examples: meaning.Examples.Select(e => e.Original)));
                }

                contextsToTranslate.Add(new Models.Translation.ContextInput(
                    id: contextsToTranslate.Count + 1,
                    ContextString: context.ContextEN,
                    Meanings: inputMeanings));
            }

            var inputDefinition = new Models.Translation.DefinitionInput(
                Headword: headwordToTranslate,
                Contexts: contextsToTranslate);

            var translationInput = new Models.Translation.TranslationInput(
                Version: "2",
                SourceLanguage: sourceLanguage,
                DestinationLanguage: destinationLanguage,
                Definition: inputDefinition);

            return translationInput;
        }

        internal WordModel CreateWordModelFromTranslationOutput(
            WordModel wordModel,
            Models.Translation.TranslationOutput? translationOutput,
            MeaningImageUrls? imageUrls = null)
        {
            if (translationOutput == null && wordModel.SourceLanguage != SourceLanguage.Danish)
            {
                return wordModel;
            }

            var originalDefinition = wordModel.Definition;
            var translationDefinition = translationOutput?.Definition;

            var contextsWithTranslations = new List<Context>();

            foreach (var originalContext in originalDefinition.Contexts)
            {
                int contextId = contextsWithTranslations.Count + 1;
                Models.Translation.ContextOutput? translationContext = translationDefinition?.Contexts.FirstOrDefault(d => d.id == contextId);
                if (translationContext == null && translationDefinition != null)
                {
                    // Sometimes OpenAI returns null context (when the input doesn't have any "meanings" for a Danish word).
                    // It is random, it might return a context or not.
                    translationContext = new Models.Translation.ContextOutput(id: contextId, Meanings: []);

                    string contextIds = string.Join(", ", translationDefinition.Contexts.Select(c => c.id));
                    _logger.LogWarning(new EventId((int)TranslatorAppEventId.OpenAPIDidNotReturnContext),
                        "OpenAPI did not return a context. Trying to find a context with id '{ContextId}', but the returned object has '{AvailableContexts}' contexts with ids '{ReturnedContextIds}'.",
                        contextId,
                        translationDefinition.Contexts.Count(),
                        contextIds);
                }

                var meaningsWithTranslations = new List<Meaning>();

                foreach (var originalMeaning in originalContext.Meanings)
                {
                    int meaningId = meaningsWithTranslations.Count + 1;
                    string? translationRU = translationContext?.Meanings.FirstOrDefault(m => m.id == meaningId)?.MeaningTranslation;

                    string? imageUrl = wordModel.SourceLanguage == SourceLanguage.Danish
                        ? imageUrls?[contextId, meaningId]
                        : originalMeaning.ImageUrl;

                    meaningsWithTranslations.Add(new Meaning(
                        Original: originalMeaning.Original,
                        Translation: translationDefinition == null ? originalMeaning.Translation : translationRU,
                        AlphabeticalPosition: originalMeaning.AlphabeticalPosition,
                        Tag: originalMeaning.Tag,
                        ImageUrl: imageUrl,
                        LookupUrl: originalMeaning.LookupUrl,
                        Examples: originalMeaning.Examples));
                }

                contextsWithTranslations.Add(new Context(
                    ContextEN: originalContext.ContextEN,
                    Position: originalContext.Position,
                    Meanings: meaningsWithTranslations));
            }

            Definition definitionWithTranslations = new Definition(
                Headword: translationDefinition == null ? originalDefinition.Headword : CreateHeadWordWithTranslations(originalDefinition.Headword, translationDefinition),
                PartOfSpeech: originalDefinition.PartOfSpeech,
                Endings: originalDefinition.Endings,
                Contexts: contextsWithTranslations);

            WordModel wordModelWithTranslations = new WordModel(
                Word: wordModel.Word,
                SourceLanguage: wordModel.SourceLanguage,
                SoundUrl: wordModel.SoundUrl,
                SoundFileName: wordModel.SoundFileName,
                Definition: definitionWithTranslations,
                Variants: wordModel.Variants,
                Expressions: wordModel.Expressions);

            return wordModelWithTranslations;
        }

        internal async Task<MeaningImageUrls?> GetDanishImagesAsync(
            Models.Translation.DefinitionInput definition,
            CancellationToken articleDeadline,
            CancellationToken cancellationToken)
        {
            var articles = await GetSpanishDictArticlesForDanishMeaningsAsync(definition, articleDeadline, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !articles.Any(article => article.Candidates.Count > 0))
            {
                return null;
            }

            using var matching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                matching.CancelAfter(ImageLookupStageTimeout);
                return await _openAITranslationService.MatchIllustratedSensesAsync(definition, articles, matching.Token)
                    .WaitAsync(matching.Token);
            }
            catch (OperationCanceledException) when (matching.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not match illustrated SpanishDict senses to Danish meanings");
                return null;
            }
        }

        internal async Task<IReadOnlyList<SpanishDictArticle>> GetSpanishDictArticlesForDanishMeaningsAsync(
            Models.Translation.DefinitionInput definition,
            CancellationToken articleDeadline,
            CancellationToken cancellationToken)
        {
            var terms = await GetDanishSearchTermsAsync(definition, articleDeadline);
            if (terms.Count == 0 || articleDeadline.IsCancellationRequested)
            {
                return [];
            }

            try
            {
                return await _spanishDictService.GetArticlesAsync(terms, cancellationToken, articleDeadline)
                    .WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return [];
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not retrieve SpanishDict articles");
                return [];
            }
        }

        internal async Task<IReadOnlyList<Models.Translation.EnglishSearchTerm>> GetDanishSearchTermsAsync(Models.Translation.DefinitionInput definition, CancellationToken cancellationToken)
        {
            try
            {
                if (!_launchDarklyService.GetBooleanFlag(DanishImagePhrasesFlag) ||
                    !definition.Contexts.Any(context => context.Meanings.Any()))
                {
                    return [];
                }

                var terms = await _openAITranslationService.GenerateEnglishSearchTermsAsync(definition, cancellationToken)
                    .WaitAsync(cancellationToken);
                _logger.LogInformation("Generated English image search terms for {Count} Danish meanings", terms.Count);
                return terms;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller cancelled or the time allowed for image lookup elapsed.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not generate English search terms for Danish meanings");
            }

            return [];
        }

        #endregion

        #region Private Methods

        private static Headword CreateHeadWordWithTranslations(Headword headwordOriginal, Models.Translation.DefinitionOutput outputDefinition)
        {
            return new Headword(
                Original: headwordOriginal.Original,
                English: outputDefinition.HeadwordTranslationEnglish,
                Translation: outputDefinition.HeadwordTranslation);
        }

        #endregion
    }
}