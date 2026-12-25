using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using OpenAI.Chat;

namespace TranslatorApp.Services;

internal static class ChatCompletionJson
{
    private static readonly JsonSerializerOptions InputOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions OutputOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions SchemaOptions = new(JsonSerializerOptions.Default)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static string Serialize<T>(T input) => JsonSerializer.Serialize(input, InputOptions);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, OutputOptions);

    public static ChatCompletionOptions CreateChatCompletionOptions<T>(string schemaName)
    {
        var schema = SchemaOptions.GetJsonSchemaAsNode(typeof(T), new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true
        });

        return new ChatCompletionOptions
        {
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(
                schemaName, BinaryData.FromString(schema.ToJsonString()), jsonSchemaIsStrict: true)
        };
    }
}
