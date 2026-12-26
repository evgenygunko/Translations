using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using TranslatorApp.Models;

namespace TranslatorApp.Services;

public interface IWikimediaSearchService
{
    Task<IReadOnlyList<ImageCandidate>> SearchAsync(string? phrase, string languageCode, CancellationToken cancellationToken);
}

public sealed partial class WikimediaSearchService(HttpClient client, IMemoryCache cache, ILogger<WikimediaSearchService> logger)
    : IWikimediaSearchService
{
    internal const string UserAgent = "DanishDictionaryImageLookup/1.0";

    private const string Wikidata = "https://www.wikidata.org/w/api.php?format=json&";
    private const string Commons = "https://commons.wikimedia.org/w/api.php?format=json&formatversion=2&action=query"
        + "&prop=imageinfo|info&inprop=url&iiprop=url|mime|extmetadata&iiurlwidth=500"
        + "&iiextmetadatafilter=License|LicenseShortName|LicenseUrl|ImageDescription";
    private const int CandidateLimit = 3;

    public async Task<IReadOnlyList<ImageCandidate>> SearchAsync(string? phrase, string languageCode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(phrase) || string.IsNullOrWhiteSpace(languageCode))
        {
            return [];
        }

        phrase = phrase.Trim();
        languageCode = languageCode.Trim().ToLowerInvariant();
        var key = (typeof(WikimediaSearchService), languageCode, phrase);
        if (cache.TryGetValue(key, out IReadOnlyList<ImageCandidate>? cached) && cached != null)
        {
            return cached;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(4));
        var candidates = new List<ImageCandidate>(CandidateLimit);
        try
        {
            string query = Uri.EscapeDataString(phrase);
            string language = Uri.EscapeDataString(languageCode);
            string? concept = await ResolveAsync(phrase, query, language, budget.Token);
            if (concept != null)
            {
                string? title = await GetRepresentativeAsync(concept, budget.Token);
                if (title != null)
                {
                    await AddFilesAsync("titles=" + Uri.EscapeDataString("File:" + title), concept, candidates, budget.Token);
                }

                await AddFilesAsync("generator=search&gsrnamespace=6&gsrlimit=10&gsrsearch=haswbstatement:P180=" + concept, concept, candidates, budget.Token);
            }

            if (candidates.Count == 0)
            {
                await AddFilesAsync($"generator=search&gsrnamespace=6&gsrlimit=10&uselang={language}&gsrsearch={query}",
                    null, candidates, budget.Token);
            }

            budget.Token.ThrowIfCancellationRequested();
            cache.Set(key, candidates.AsReadOnly(), TimeSpan.FromMinutes(15));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Wikimedia image search interrupted");
        }

        return candidates.AsReadOnly();
    }

    #region Private Methods

    private async Task<string?> ResolveAsync(string phrase, string query, string language, CancellationToken token)
    {
        var result = await GetAsync<EntitySearch>($"{Wikidata}action=wbsearchentities&type=item&language={language}&uselang={language}&strictlanguage=1&limit=5&search={query}", token);
        var matches = result.Search?.Where(item => phrase.Equals(item.Label, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches is [{ Id: string id }] && ConceptPattern().IsMatch(id) ? id : null;
    }

    private async Task<string?> GetRepresentativeAsync(string concept, CancellationToken token)
    {
        var result = await GetAsync<ClaimResponse>($"{Wikidata}action=wbgetclaims&entity={concept}&property=P18", token);
        return result.Claims?.P18?
            .Where(claim => claim.Rank is "preferred" or "normal")
            .OrderByDescending(claim => claim.Rank == "preferred")
            .Select(claim => claim.MainSnak?.DataValue?.Value)
            .FirstOrDefault(title => !string.IsNullOrWhiteSpace(title) && !title.Contains('|'));
    }

    private async Task AddFilesAsync(string parameters, string? concept, List<ImageCandidate> candidates, CancellationToken token)
    {
        var result = await GetAsync<FileResponse>(Commons + "&" + parameters, token);
        foreach (var page in (result.Query?.Pages ?? []).OrderBy(page => page.Index))
        {
            if (candidates.Count == CandidateLimit)
            {
                break;
            }

            if (candidates.All(item => item.PageId != page.PageId) && ToCandidate(page, concept) is ImageCandidate candidate)
            {
                candidates.Add(candidate);
            }
        }
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken token)
        where T : WikimediaResponse
    {
        using var response = await client.GetAsync(url, token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<T>(token);
        if (result == null || result.Error != null)
        {
            throw new JsonException("Wikimedia returned an empty or unsuccessful response.");
        }

        return result;
    }

    private static ImageCandidate? ToCandidate(FilePage page, string? concept)
    {
        if (page.PageId <= 0 || page.Title == null || !page.Title.StartsWith("File:", StringComparison.Ordinal)
            || page.ImageInfo is not [{ Mime: "image/jpeg" or "image/png" } info]
            || (!IsHttps(info.ThumbUrl, "upload.wikimedia.org") && !IsHttps(info.ThumbUrl, "thumb.wikimedia.org"))
            || !IsHttps(page.FullUrl, "commons.wikimedia.org"))
        {
            return null;
        }

        var metadata = info.ExtMetadata;
        string description = WebUtility.HtmlDecode(HtmlPattern().Replace(metadata?.ImageDescription?.Value ?? string.Empty, "")).Trim();
        return new ImageCandidate(page.PageId, page.Title, description, page.FullUrl!, info.ThumbUrl!,
            metadata?.LicenseShortName?.Value ?? metadata?.License?.Value, metadata?.LicenseUrl?.Value, concept);
    }

    private static bool IsHttps(string? url, string host) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == host;

    [GeneratedRegex(@"^Q[1-9][0-9]*$")]
    private static partial Regex ConceptPattern();

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex HtmlPattern();

    #endregion

    private abstract record WikimediaResponse
    {
        public JsonElement? Error { get; init; }
    }

    private sealed record EntitySearch(Entity[]? Search) : WikimediaResponse;
    private sealed record Entity(string? Id, string? Label);
    private sealed record ClaimResponse(Claims? Claims) : WikimediaResponse;
    private sealed record Claims(Claim[]? P18);
    private sealed record Claim(string? Rank, Snak? MainSnak);
    private sealed record Snak(DataValue? DataValue);
    private sealed record DataValue(string? Value);
    private sealed record FileResponse(Query? Query) : WikimediaResponse;
    private sealed record Query(FilePage[]? Pages);
    private sealed record FilePage(long PageId, string? Title, int Index, string? FullUrl, ImageInfo[]? ImageInfo);
    private sealed record ImageInfo(string? Mime, string? ThumbUrl, Metadata? ExtMetadata);
    private sealed record Metadata(Field? License, Field? LicenseShortName, Field? LicenseUrl,
        Field? ImageDescription);
    private sealed record Field(string? Value);
}
