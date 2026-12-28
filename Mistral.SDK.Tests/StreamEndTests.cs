using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for the end of a streamed answer: a stream that ends before the answer
    /// is complete throws, and does not look like a shorter answer.
    /// </summary>
    [TestClass]
    public class StreamEndTests
    {
        private const string Message = "The streamed response ended before it was complete.";
        private const string Done = "data: [DONE]\n\n";
        private const string ToolName = "get_weather";

        [TestMethod]
        [DataRow("", DisplayName = "after a chunk")]
        [DataRow("data: {\"id\":\"test123\",\"choi", DisplayName = "in the middle of a chunk")]
        [Timeout(30000)]
        public async Task CutOffStreamThrowsAfterItsChunks(string rest)
        {
            string body = Chunk(Choice(0, "Half an")) + Chunk(Choice(0, " ans")) + rest;

            await AssertCutOff(body, "Half an", " ans");
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task EmptyBodyThrows()
        {
            await AssertCutOff("");
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task StreamThrowsWhenOnlyOneOfTwoChoicesHasFinished()
        {
            string body = Chunk(Choice(0, "One")) + Chunk(Choice(1, "Two")) + Chunk(Choice(0, " end", "stop"));

            await AssertCutOff(body, "One", "Two", " end");
        }

        [TestMethod]
        [DataRow("stop")]
        [DataRow("length")]
        [Timeout(30000)]
        public async Task StreamWithFinishReasonEndsWithoutDone(string finishReason)
        {
            string body = Chunk(Choice(0, "An")) + Chunk(Choice(0, " answer", finishReason));

            await AssertComplete(body, "An", " answer");
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task CutOffEventAfterFinishReasonIsIgnored()
        {
            string body = Chunk(Choice(0, "An answer", "stop")) + "data: {\"id\":\"test123\",\"usa";

            await AssertComplete(body, "An answer");
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task StreamEndsWithoutDoneWhenBothChoicesHaveFinished()
        {
            string body = Chunk(Choice(0, "One"), Choice(1, "")) + Chunk(Choice(1, "", "stop")) + Chunk(Choice(0, " end", "stop"));

            await AssertComplete(body, "One", "", " end");
        }

        [TestMethod]
        [DataRow(Done, DisplayName = "with a blank line")]
        [DataRow("data: [DONE]", DisplayName = "without a blank line")]
        [Timeout(30000)]
        public async Task StreamWithoutFinishReasonEndsWithDone(string done)
        {
            string body = Chunk(Choice(0, "An")) + Chunk(Choice(0, " answer")) + done;

            await AssertComplete(body, "An", " answer");
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task FailedGenerationIsStillRepeatedWithoutDone()
        {
            StubHandler handler = new StubHandler(Chunk(Choice(0, "", "error")), Chunk(Choice(0, "An answer", "stop")));

            List<string> texts = [];
            await ReadChunks(handler, texts);

            CollectionAssert.AreEqual(new[] { "An answer" }, texts);
            Assert.AreEqual(2, handler.Requests);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task FunctionInvocationSendsNoSecondRequestAfterCutOffText()
        {
            StubHandler handler = new StubHandler(Chunk(Choice(0, "Half an")), Chunk(Choice(0, "Second", "stop")) + Done);

            List<string> texts = [];
            IOException exception = await Assert.ThrowsExactlyAsync<IOException>(() => ReadUpdates(CreateInvokingClient(handler), texts, _ => { }));

            Assert.AreEqual(Message, exception.Message);
            CollectionAssert.AreEqual(new[] { "Half an" }, texts);
            Assert.AreEqual(1, handler.Requests);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task FunctionInvocationCallsNoToolOfCutOffStream()
        {
            const string ToolCall =
                "{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[{\"id\":\"callparis\",\"index\":0," +
                "\"function\":{\"name\":\"" + ToolName + "\",\"arguments\":\"{\\\"city\\\":\\\"Paris\\\"}\"}}]},\"finish_reason\":null}";
            StubHandler handler = new StubHandler(Chunk(ToolCall), Chunk(Choice(0, "Second", "stop")) + Done);

            List<string> cities = [];
            await Assert.ThrowsExactlyAsync<IOException>(() => ReadUpdates(CreateInvokingClient(handler), [], cities.Add));

            Assert.IsEmpty(cities);
            Assert.AreEqual(1, handler.Requests);
        }

        /// <summary>
        /// Reads the body as a native caller and as a chat client: both get all texts first, and then the exception.
        /// </summary>
        private static async Task AssertCutOff(string body, params string[] expectedTexts)
        {
            List<string> texts = [];
            IOException exception = await Assert.ThrowsExactlyAsync<IOException>(() => ReadChunks(new StubHandler(body), texts));
            Assert.AreEqual(Message, exception.Message);
            CollectionAssert.AreEqual(expectedTexts, texts);

            texts = [];
            exception = await Assert.ThrowsExactlyAsync<IOException>(() => ReadUpdates(CreateClient(new StubHandler(body)).Completions, texts));
            Assert.AreEqual(Message, exception.Message);
            CollectionAssert.AreEqual(expectedTexts, texts);
        }

        private static async Task AssertComplete(string body, params string[] expectedTexts)
        {
            List<string> texts = [];
            await ReadChunks(new StubHandler(body), texts);
            CollectionAssert.AreEqual(expectedTexts, texts);

            texts = [];
            await ReadUpdates(CreateClient(new StubHandler(body)).Completions, texts);
            Assert.AreEqual(string.Concat(expectedTexts), string.Concat(texts));
        }

        private static async Task ReadChunks(StubHandler handler, List<string> texts)
        {
            ChatCompletionRequest request = new ChatCompletionRequest(
                ModelDefinitions.MistralSmall, [new ChatMessage(ChatMessage.RoleEnum.User, "Hello")]);

            await foreach (ChatCompletionResponse chunk in CreateClient(handler).Completions.StreamCompletionAsync(request))
                texts.Add(string.Concat(chunk.Choices.Select(choice => choice.Delta.Content)));
        }

        private static async Task ReadUpdates(IChatClient client, List<string> texts, Action<string>? onToolCall = null)
        {
            ChatOptions options = new ChatOptions { ModelId = ModelDefinitions.MistralSmall };
            if (onToolCall is not null)
                options.Tools = [AIFunctionFactory.Create((string city) => onToolCall(city), ToolName)];

            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello", options))
                texts.Add(update.Text);
        }

        private static MistralClient CreateClient(StubHandler handler) =>
            new MistralClient(new APIAuthentication("test"), new HttpClient(handler));

        private static IChatClient CreateInvokingClient(StubHandler handler) =>
            ((IChatClient)CreateClient(handler).Completions).AsBuilder().UseFunctionInvocation().Build();

        private static string Chunk(params string[] choices) =>
            "data: {\"id\":\"test123\",\"model\":\"mistral-small-latest\",\"choices\":[" + string.Join(",", choices) + "]}\n\n";

        private static string Choice(int index, string text, string? finishReason = null) =>
            "{\"index\":" + index + ",\"delta\":{\"role\":\"assistant\",\"content\":\"" + text + "\"},\"finish_reason\":" +
            (finishReason is null ? "null" : "\"" + finishReason + "\"") + "}";

        /// <summary>
        /// Counts the requests and returns canned responses in order, so no API key or network is needed.
        /// </summary>
        private sealed class StubHandler(params string[] bodies) : HttpMessageHandler
        {
            public int Requests { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(bodies[Requests++], Encoding.UTF8, "text/event-stream")
                });
        }
    }
}
