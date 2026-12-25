// Ignore Spelling: App

using TranslatorApp.Exceptions;
using TranslatorApp.Models;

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

        private readonly ILaunchDarklyService _launchDarklyService;
        private readonly IImagePhraseService _imagePhraseService;
        private readonly IOpenAITranslationService _openAITranslationService;
        private readonly ILogger<TranslationsService> _logger;

        public TranslationsService(
            ILaunchDarklyService launchDarklyService,
            IImagePhraseService imagePhraseService,
            IOpenAITranslationService openAITranslationService,
            ILogger<TranslationsService> logger)
        {
            _launchDarklyService = launchDarklyService;
            _imagePhraseService = imagePhraseService;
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
            Task<IReadOnlyDictionary<int, string>>? phrases = null;
            if (wordModel.SourceLanguage == SourceLanguage.Danish && AreImagePhrasesEnabled())
            {
                phrases = GetPhrasesAsync(translationInput.Definition, cancellationToken);
            }

            var output = await translation;
            cancellationToken.ThrowIfCancellationRequested();
            var results = phrases == null ? null : await phrases;
            return CreateWordModelFromTranslationOutput(wordModel, output, results);
        }

        #endregion

        #region Internal Methods
        internal Models.Translation.TranslationInput CreateTranslationInputFromWordModel(WordModel wordModel, string sourceLanguage, string destinationLanguage)
        {
            var definition = wordModel.Definition;
            Meaning? firstMeaning = definition.Contexts.First().Meanings.FirstOrDefault();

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

        internal WordModel CreateWordModelFromTranslationOutput(WordModel wordModel, Models.Translation.TranslationOutput? translationOutput,
            IReadOnlyDictionary<int, string>? phrases = null)
        {
            if (translationOutput == null && wordModel.SourceLanguage != SourceLanguage.Danish)
            {
                return wordModel;
            }

            int phraseId = 0;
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
                    phraseId++;
                    string? translationRU = translationContext?.Meanings.FirstOrDefault(m => m.id == meaningsWithTranslations.Count + 1)?.MeaningTranslation;

                    meaningsWithTranslations.Add(new Meaning(
                        Original: originalMeaning.Original,
                        Translation: translationDefinition == null ? originalMeaning.Translation : translationRU,
                        AlphabeticalPosition: originalMeaning.AlphabeticalPosition,
                        Tag: originalMeaning.Tag,
                        ImageUrl: wordModel.SourceLanguage == SourceLanguage.Danish ? null : originalMeaning.ImageUrl,
                        ImageSearchPhrase: wordModel.SourceLanguage == SourceLanguage.Danish ? phrases?.GetValueOrDefault(phraseId) : originalMeaning.ImageSearchPhrase,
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

        #endregion

        #region Private Methods

        private bool AreImagePhrasesEnabled()
        {
            try
            {
                return _launchDarklyService.GetBooleanFlag(DanishImagePhrasesFlag, defaultValue: false);
            }
            catch (LaunchDarklyGetFlagException ex)
            {
                _logger.LogWarning(ex, "Could not evaluate {Flag}, skipping image phrases", DanishImagePhrasesFlag);
                return false;
            }
        }

        private async Task<IReadOnlyDictionary<int, string>> GetPhrasesAsync(
            Models.Translation.DefinitionInput definition, CancellationToken cancellationToken)
        {
            try
            {
                return await _imagePhraseService.GenerateAsync(definition, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not generate Danish image search phrases");
                return new Dictionary<int, string>();
            }
        }

        private Headword CreateHeadWordWithTranslations(Headword headwordOriginal, Models.Translation.DefinitionOutput outputDefinition)
        {
            return new Headword(
                Original: headwordOriginal.Original,
                English: outputDefinition.HeadwordTranslationEnglish,
                Translation: outputDefinition.HeadwordTranslation);
        }

        #endregion
    }
}