namespace TranslatorApp.Models.Translation;

public record ImagePhraseRequest(string headword, string? PartOfSpeech, ImagePhraseMeaning[] meanings);

public record ImagePhraseMeaning(int id, string? context, string definition, IEnumerable<string> examples);
