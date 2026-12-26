namespace TranslatorApp.Models.Translation;

public sealed class MeaningImageUrls
{
    // Meaning IDs restart in each context.
    private readonly Dictionary<(int ContextId, int MeaningId), string> _urls = [];

    public int Count => _urls.Count;

    public string? this[int contextId, int meaningId] => _urls.GetValueOrDefault((contextId, meaningId));

    internal void Add(int contextId, int meaningId, string imageUrl)
    {
        _urls.Add((contextId, meaningId), imageUrl);
    }
}
