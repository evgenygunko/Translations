using System.ClientModel;
using Moq;
using OpenAI.Chat;

namespace TranslatorApp.Tests.Services;

internal static class ImageChatMock
{
    internal static Mock<ChatClient> CreateClient(string json, ChatFinishReason reason = ChatFinishReason.Stop)
    {
        var chat = new Mock<ChatClient>();
#pragma warning disable OPENAI001
        var completion = OpenAIChatModelFactory.ChatCompletion(content: new ChatMessageContent(json), finishReason: reason);
#pragma warning restore OPENAI001
        chat.Setup(c => c.CompleteChatAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatCompletionOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientResult.FromValue(completion, Mock.Of<System.ClientModel.Primitives.PipelineResponse>()));

        return chat;
    }
}
