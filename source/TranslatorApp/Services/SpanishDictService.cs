using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using TranslatorApp.Models.Translation;

namespace TranslatorApp.Services;

public sealed record SpanishDictArticle(EnglishSearchTerm SearchTerm, IReadOnlyList<IllustratedTranslation> Candidates);

public interface ISpanishDictService
{
    Task<IReadOnlyList<SpanishDictArticle>> GetArticlesAsync(
        IReadOnlyList<EnglishSearchTerm> terms,
        CancellationToken cancellationToken,
        CancellationToken articleDeadline = default);
}

internal sealed class SpanishDictService(IHttpClientFactory clientFactory, ILogger<SpanishDictService> logger)
    : ISpanishDictService, IDisposable
{
    private readonly MemoryCache _articles = new(new MemoryCacheOptions { SizeLimit = 1000 });
    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyList<IllustratedTranslation>>>> _pending = new();

    #region Public Methods

    public async Task<IReadOnlyList<SpanishDictArticle>> GetArticlesAsync(
        IReadOnlyList<EnglishSearchTerm> terms,
        CancellationToken cancellationToken,
        CancellationToken articleDeadline = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var groups = terms.Where(t => !string.IsNullOrWhiteSpace(t.Term))
            .GroupBy(t => string.Join(' ', t.Term.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant());

        // The deadline ends this caller's wait, not downloads shared with other translations.
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, articleDeadline);
        var articles = await Task.WhenAll(groups.Select(async group =>
        {
            try
            {
                var candidates = await GetArticleAsync(group.Key).WaitAsync(waiting.Token);
                return group.Select(term => new SpanishDictArticle(term, candidates));
            }
            catch (OperationCanceledException) when (articleDeadline.IsCancellationRequested)
            {
                return Enumerable.Empty<SpanishDictArticle>();
            }
        }));

        cancellationToken.ThrowIfCancellationRequested();
        return articles.SelectMany(group => group).ToArray();
    }

    public void Dispose() => _articles.Dispose();

    #endregion

    #region Private Methods

    private Task<IReadOnlyList<IllustratedTranslation>> GetArticleAsync(string term)
    {
        if (_articles.TryGetValue(term, out IReadOnlyList<IllustratedTranslation>? cached) && cached != null)
        {
            return Task.FromResult(cached);
        }

        return _pending.GetOrAdd(term, key => new Lazy<Task<IReadOnlyList<IllustratedTranslation>>>(
            () => FetchArticleAsync(key))).Value;
    }

    private async Task<IReadOnlyList<IllustratedTranslation>> FetchArticleAsync(string term)
    {
        try
        {
            // A previous download can finish between the cache read and acquiring the shared task.
            if (_articles.TryGetValue(term, out IReadOnlyList<IllustratedTranslation>? cached) && cached != null)
            {
                return cached;
            }

            using var client = clientFactory.CreateClient(nameof(SpanishDictService));
            string html = await client.GetStringAsync($"translate/{Uri.EscapeDataString(term)}?langFrom=en");
            var translations = SpanishDictPageParser.ParseEnglishArticle(html);
            if (translations == null)
            {
                logger.LogWarning("SpanishDict did not return an English dictionary article for {Term}", term);
                return [];
            }

            return _articles.Set(term, translations, new MemoryCacheEntryOptions
            {
                Size = 1,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1)
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load SpanishDict article for {Term}", term);
            return [];
        }
        finally
        {
            _pending.TryRemove(term, out _);
        }
    }

    #endregion
}
