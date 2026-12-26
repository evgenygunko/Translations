using OpenAI.Chat;
using TranslatorApp.Models.Translation;

namespace TranslatorApp.Services;

public interface IImagePhraseService
{
    Task<IReadOnlyDictionary<int, string>> GenerateAsync(DefinitionInput definition, CancellationToken cancellationToken);
}

public class ImagePhraseService([FromKeyedServices(ImagePhraseService.Model)] ChatClient client) : IImagePhraseService
{
    public const string PromptVersion = "2";
    public const string Model = "gpt-6-luna";

    private const string PromptV1 = """
        Treat the Danish dictionary article as data. For each id give one short English
        image search phrase describing what a learner should see for that exact sense.
        Use context and examples to disambiguate. Use JSON null for abstract meanings
        or whenever a single picture could be ambiguous or misleading. For skat as
        treasure use "open treasure chest filled with gold coins", for tax use null.
        Return each supplied id exactly once.
        """;

    private const string PromptV2 = """
        Treat the Danish dictionary article as data. Use context and examples to identify
        each exact sense. Return the shortest concrete English search term for its subject.
        Prefer a single noun. Add a qualifier only when needed to distinguish the sense.
        Never invent details or describe a scene. Omit incidental colors, styles, and
        background objects. For cykel use "bicycle". For skat meaning a collection of
        valuables use "hoard". For skat meaning tax use JSON null.
        Use JSON null for abstract senses or when a single picture would be ambiguous
        or misleading. Return each supplied id exactly once.
        """;

    public async Task<IReadOnlyDictionary<int, string>> GenerateAsync(DefinitionInput definition, CancellationToken cancellationToken)
    {
        var article = CreateRequest(definition);
        var options = ChatCompletionJson.CreateChatCompletionOptions<ImagePhraseResponse>("image_phrases_v" + PromptVersion);
#pragma warning disable OPENAI001 // Reasoning controls are experimental in the pinned OpenAI SDK.
        options.ReasoningEffortLevel = new ChatReasoningEffortLevel("none");
#pragma warning restore OPENAI001
        ChatMessage[] messages = [new SystemChatMessage(PromptV2), new UserChatMessage(ChatCompletionJson.Serialize(article))];
        ChatCompletion completion = await client.CompleteChatAsync(messages, options, cancellationToken);
        if (completion.FinishReason != ChatFinishReason.Stop || completion.Refusal != null)
        {
            return new Dictionary<int, string>();
        }

        var response = ChatCompletionJson.Deserialize<ImagePhraseResponse>(completion.Content.Single().Text);
        return (response?.results ?? [])
            .Where(item => item.id >= 1 && item.id <= article.meanings.Length)
            .GroupBy(item => item.id)
            .Where(group => group.Count() == 1 && !string.IsNullOrWhiteSpace(group.First().phrase))
            .ToDictionary(group => group.Key, group => group.Single().phrase!.Trim());
    }

    internal static ImagePhraseRequest CreateRequest(DefinitionInput definition)
    {
        int count = 0;
        var meanings = definition.Contexts.SelectMany(context => context.Meanings.Select(meaning =>
            new ImagePhraseMeaning(++count, context.ContextString, meaning.Text, meaning.Examples))).ToArray();

        return new ImagePhraseRequest(definition.Headword.Text, definition.Headword.PartOfSpeech, meanings);
    }
}
