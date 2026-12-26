using System.Net;
using System.Text.Json;

namespace TranslatorApp.Services;

public sealed record SpanishDictExample(string? TextEn, string? TextEs);

public sealed record IllustratedTranslation(
    string Headword,
    string PartOfSpeech,
    string? SenseContext,
    string Spanish,
    string? TranslationContext,
    IReadOnlyList<SpanishDictExample> Examples,
    string ImageUrl);

internal static class SpanishDictPageParser
{
    private const string ImageBaseUrl = "https://sd-hegemone-production.sdcdns.com/dictionary-images/300/";
    private const string ComponentData = "window.SD_COMPONENT_DATA";

    #region Public Methods

    public static IReadOnlyList<IllustratedTranslation> Parse(string html) => ParseEnglishArticle(html) ?? [];

    public static IReadOnlyList<IllustratedTranslation>? ParseEnglishArticle(string html)
    {
        int start = html.IndexOf(ComponentData, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var assignment = html.AsSpan(start + ComponentData.Length).TrimStart();
        int end = assignment.IndexOf("</script>", StringComparison.OrdinalIgnoreCase);
        if (end < 0 || !assignment.StartsWith('='))
        {
            return null;
        }

        return ReadArticle(assignment[1..end].Trim().TrimEnd(';'));
    }

    public static IReadOnlyList<IllustratedTranslation> ParseArticle(ReadOnlySpan<char> json) => ReadArticle(json) ?? [];

    #endregion

    #region Private Methods

    private static IReadOnlyList<IllustratedTranslation>? ReadArticle(ReadOnlySpan<char> json)
    {
        var article = JsonSerializer.Deserialize<ComponentDataModel>(json, JsonSerializerOptions.Web)?.SdDictionaryResultsProps;
        if (article?.EntryLang != "en" || article.Entry?.Neodict == null)
        {
            return null;
        }

        var results = new List<IllustratedTranslation>();
        foreach (var entry in article.Entry.Neodict)
        {
            foreach (var group in entry.PosGroups ?? [])
            {
                foreach (var sense in group.Senses ?? [])
                {
                    foreach (var translation in sense.Translations ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(translation.ImagePath))
                        {
                            continue;
                        }

                        string fileName = translation.ImagePath.Split('/')[^1];
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            continue;
                        }

                        results.Add(new IllustratedTranslation(
                            entry.Subheadword,
                            group.Pos.NameEn,
                            sense.ContextEn ?? sense.Context,
                            translation.Translation,
                            translation.ContextEn,
                            translation.Examples ?? [],
                            ImageBaseUrl + EncodeImageName(fileName)));
                    }
                }
            }
        }

        return results;
    }

    private static string EncodeImageName(string fileName)
    {
        // SpanishDict's CDN expects the percent signs in these escapes to be encoded again.
        return WebUtility.UrlDecode(fileName)
            .Replace(",", "%2C")
            .Replace(";", "%3B")
            .Replace("'", "%27")
            .Replace("(", "%28")
            .Replace(")", "%29")
            .Replace(" ", "%20")
            .Replace("%", "%25");
    }

    #endregion

    private sealed record ComponentDataModel(DictionaryResults? SdDictionaryResultsProps);
    private sealed record DictionaryResults(string? EntryLang, Entry? Entry);
    private sealed record Entry(ArticleEntry[]? Neodict);
    private sealed record ArticleEntry(string Subheadword, PosGroup[]? PosGroups);
    private sealed record PosGroup(PartOfSpeech Pos, Sense[]? Senses);
    private sealed record PartOfSpeech(string NameEn);
    private sealed record Sense(string? ContextEn, string? Context, SpanishTranslation[]? Translations);
    private sealed record SpanishTranslation(string Translation, string? ContextEn, string? ImagePath, SpanishDictExample[]? Examples);
}
