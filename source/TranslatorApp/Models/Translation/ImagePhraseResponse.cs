namespace TranslatorApp.Models.Translation;

internal record ImagePhraseResponse(ImagePhraseResult[] results);

internal record ImagePhraseResult(int id, string? phrase);
