namespace TranslatorApp.Models;

public sealed record ImageCandidate(long PageId, string Title, string Description, string SourceUrl,
    string ThumbnailUrl, string? License, string? LicenseUrl, string? ConceptId);
