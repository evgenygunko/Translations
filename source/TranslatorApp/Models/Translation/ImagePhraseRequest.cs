namespace TranslatorApp.Models.Translation;

internal record ImagePhraseRequest(string headword, string? PartOfSpeech, ImagePhraseMeaning[] meanings);

internal record ImagePhraseMeaning(int id, string? context, string definition, IEnumerable<string> examples);
