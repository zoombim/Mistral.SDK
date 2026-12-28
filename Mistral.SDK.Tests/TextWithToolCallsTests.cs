using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class TextWithToolCallsTests
    {
        private const string ParisCall = @"{""id"":""callparis"",""function"":{""name"":""get_weather"",""arguments"":{""city"":""Paris""}}}";
        private const string RomeCall = @"{""id"":""callrome1"",""function"":{""name"":""get_weather"",""arguments"":{""city"":""Rome""}}}";

        [TestMethod]
        public async Task TestAllTextPartsAreSentWithToolCall()
        {
            string message = await GetSentAssistantMessage(new TextContent("one"), new TextContent("two"), CreateCall("callparis", "Paris"));

            Assert.AreEqual(
                @"{""role"":""assistant"",""tool_calls"":[" + ParisCall + @"],""content"":[{""type"":""text"",""text"":""one""},{""type"":""text"",""text"":""two""}]}",
                message);
        }

        [TestMethod]
        public async Task TestAllTextPartsAreSentWithParallelToolCalls()
        {
            string message = await GetSentAssistantMessage(
                new TextContent("one"),
                CreateCall("callparis", "Paris"),
                new TextContent("two"),
                CreateCall("callrome1", "Rome"));

            Assert.AreEqual(
                @"{""role"":""assistant"",""tool_calls"":[" + ParisCall + "," + RomeCall + @"],""content"":[{""type"":""text"",""text"":""one""},{""type"":""text"",""text"":""two""}]}",
                message);
        }

        [TestMethod]
        public async Task TestImageBeforeTextIsSentWithToolCall()
        {
            string message = await GetSentAssistantMessage(
                new UriContent("https://example.com/map.png", "image/png"),
                new TextContent("one"),
                CreateCall("callparis", "Paris"));

            Assert.AreEqual(
                @"{""role"":""assistant"",""tool_calls"":[" + ParisCall + @"],""content"":[{""type"":""image_url"",""image_url"":""https://example.com/map.png""},{""type"":""text"",""text"":""one""}]}",
                message);
        }

        [TestMethod]
        public async Task TestSingleTextPartIsSentAsStringWithToolCall()
        {
            string message = await GetSentAssistantMessage(new TextContent("one"), CreateCall("callparis", "Paris"));

            Assert.AreEqual(@"{""role"":""assistant"",""tool_calls"":[" + ParisCall + @"],""content"":""one""}", message);
        }

        [TestMethod]
        public async Task TestToolCallWithoutTextIsSentWithEmptyString()
        {
            string message = await GetSentAssistantMessage(CreateCall("callparis", "Paris"));

            Assert.AreEqual(@"{""role"":""assistant"",""tool_calls"":[" + ParisCall + @"],""content"":""""}", message);
        }

        [TestMethod]
        public async Task TestThinkingAndTextAreSentWithToolCall()
        {
            string message = await GetSentAssistantMessage(
                new TextReasoningContent("I need the weather."),
                new TextContent("one"),
                CreateCall("callparis", "Paris"));

            Assert.AreEqual(
                @"{""role"":""assistant"",""tool_calls"":[" + ParisCall + @"],""content"":[{""type"":""thinking"",""thinking"":[{""type"":""text"",""text"":""I need the weather.""}]},{""type"":""text"",""text"":""one""}]}",
                message);
        }

        private static FunctionCallContent CreateCall(string callId, string city) =>
            new(callId, "get_weather", new Dictionary<string, object?> { ["city"] = city });

        /// <summary>
        /// Returns the exact JSON that is sent for an assistant message with the specified contents.
        /// </summary>
        private static async Task<string> GetSentAssistantMessage(params AIContent[] contents)
        {
            CapturingHandler handler = new();
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;
            List<AIContent> results = contents
                .OfType<FunctionCallContent>()
                .Select(call => (AIContent)new FunctionResultContent(call.CallId, "sunny"))
                .ToList();

            await client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.User, "What is the weather?"),
                    new ChatMessage(ChatRole.Assistant, contents),
                    new ChatMessage(ChatRole.Tool, results)
                ],
                new ChatOptions { ModelId = "mistral-small-latest" });

            using JsonDocument document = JsonDocument.Parse(handler.RequestBody);
            JsonElement[] messages = document.RootElement.GetProperty("messages").EnumerateArray().ToArray();
            Assert.AreEqual(2 + results.Count, messages.Length);
            return messages[1].GetRawText();
        }

        /// <summary>
        /// Records the request body and returns a canned response, so no API key or network is needed.
        /// </summary>
        private sealed class CapturingHandler : HttpMessageHandler
        {
            public string RequestBody { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(@"{
                        ""id"": ""test123"",
                        ""model"": ""mistral-small-latest"",
                        ""choices"": [
                            {
                                ""index"": 0,
                                ""message"": { ""role"": ""assistant"", ""content"": ""Hi"" },
                                ""finish_reason"": ""stop""
                            }
                        ]
                    }", Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
