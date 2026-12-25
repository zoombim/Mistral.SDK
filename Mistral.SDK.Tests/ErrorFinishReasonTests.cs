using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for a generation that Mistral ends with <c>finish_reason: "error"</c> in a response with HTTP status 200.
    /// The request is repeated once, as long as nothing was returned to the caller.
    /// </summary>
    [TestClass]
    public class ErrorFinishReasonTests
    {
        private const string Model = "mistral-offline-model";
        private const string FirstId = "first-response-id";
        private const string SecondId = "second-response-id";

        [TestMethod]
        public async Task CompletionIsRepeatedOnce()
        {
            StubHandler handler = new StubHandler(Completion(FirstId, "Half an ans", "error"), Completion(SecondId, "An answer", "stop"));

            ChatCompletionResponse response = await CreateClient(handler).Completions.GetCompletionAsync(CreateRequest());

            Assert.AreEqual(SecondId, response.Id);
            Assert.AreEqual("An answer", response.Choices.Single().Message.Content);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task CompletionThrowsWhenItFailsTwice()
        {
            StubHandler handler = new StubHandler(Completion(FirstId, "Half an ans", "error"), Completion(SecondId, "Half an ans", "error"));

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(
                () => CreateClient(handler).Completions.GetCompletionAsync(CreateRequest()));

            AssertError(exception, SecondId);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task ChatClientIsRepeatedOnce()
        {
            StubHandler handler = new StubHandler(Completion(FirstId, "Half an ans", "error"), Completion(SecondId, "An answer", "stop"));
            IChatClient client = CreateClient(handler).Completions;

            ChatResponse response = await client.GetResponseAsync("Hello", CreateOptions());

            Assert.AreEqual("An answer", response.Text);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task ChatClientThrowsWhenItFailsTwice()
        {
            StubHandler handler = new StubHandler(Completion(FirstId, "Half an ans", "error"), Completion(SecondId, "Half an ans", "error"));
            IChatClient client = CreateClient(handler).Completions;

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(
                () => client.GetResponseAsync("Hello", CreateOptions()));

            AssertError(exception, SecondId);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task StreamIsRepeatedOnceWhenItFailsBeforeAnyContent()
        {
            StubHandler handler = new StubHandler(
                Stream(Chunk(FirstId, ""), Chunk(FirstId, "", "error")),
                Stream(Chunk(SecondId, ""), Chunk(SecondId, "An"), Chunk(SecondId, " answer"), Chunk(SecondId, "", "stop")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            await ReadStreamAsync(handler, chunks);

            // The empty chunk of the first attempt must not reach the caller.
            Assert.IsTrue(chunks.All(c => c.Id == SecondId));
            CollectionAssert.AreEqual(new[] { "", "An", " answer", "" }, GetTexts(chunks));
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task ChatClientStreamIsRepeatedOnceAsOneMessage()
        {
            StubHandler handler = new StubHandler(
                Stream(Chunk(FirstId, ""), Chunk(FirstId, "", "error")),
                Stream(Chunk(SecondId, ""), Chunk(SecondId, "An"), Chunk(SecondId, " answer"), Chunk(SecondId, "", "stop")));
            IChatClient client = CreateClient(handler).Completions;

            ChatResponse response = await client.GetStreamingResponseAsync("Hello", CreateOptions()).ToChatResponseAsync();

            Assert.AreEqual(1, response.Messages.Count);
            Assert.AreEqual("An answer", response.Text);
            Assert.AreEqual(SecondId, response.ResponseId);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task StreamThrowsWhenItFailsTwice()
        {
            StubHandler handler = new StubHandler(
                Stream(Chunk(FirstId, ""), Chunk(FirstId, "", "error")),
                Stream(Chunk(SecondId, ""), Chunk(SecondId, "", "error")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(() => ReadStreamAsync(handler, chunks));

            Assert.AreEqual(0, chunks.Count);
            AssertError(exception, SecondId);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task StreamReturnsTextOfTheSecondAttemptBeforeItThrows()
        {
            StubHandler handler = new StubHandler(
                Stream(Chunk(FirstId, "", "error")),
                Stream(Chunk(SecondId, "Half an"), Chunk(SecondId, "", "error")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(() => ReadStreamAsync(handler, chunks));

            CollectionAssert.AreEqual(new[] { "Half an" }, GetTexts(chunks));
            AssertError(exception, SecondId);
            AssertSameRequests(handler, 2);
        }

        [TestMethod]
        public async Task StreamWithTextIsNotRepeated()
        {
            StubHandler handler = new StubHandler(
                Stream(Chunk(FirstId, ""), Chunk(FirstId, "Half an"), Chunk(FirstId, " ans"), Chunk(FirstId, "", "error")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(() => ReadStreamAsync(handler, chunks));

            CollectionAssert.AreEqual(new[] { "", "Half an", " ans" }, GetTexts(chunks));
            AssertError(exception, FirstId);
            AssertSameRequests(handler, 1);
        }

        [TestMethod]
        public async Task ChatClientStreamWithTextIsNotRepeated()
        {
            StubHandler handler = new StubHandler(Stream(Chunk(FirstId, "Half an"), Chunk(FirstId, " ans"), Chunk(FirstId, "", "error")));
            IChatClient client = CreateClient(handler).Completions;
            List<string> texts = new List<string>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(async () =>
            {
                await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello", CreateOptions()))
                {
                    texts.Add(update.Text);
                }
            });

            CollectionAssert.AreEqual(new[] { "Half an", " ans" }, texts);
            AssertError(exception, FirstId);
            AssertSameRequests(handler, 1);
        }

        [TestMethod]
        public async Task StreamWithThinkingIsNotRepeated()
        {
            object[] thinking = [new { type = "thinking", thinking = new[] { new { type = "text", text = "Hmm" } } }];
            StubHandler handler = new StubHandler(Stream(Chunk(FirstId, thinking), Chunk(FirstId, "", "error")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(() => ReadStreamAsync(handler, chunks));

            Assert.AreEqual("Hmm", chunks.Single().Choices.Single().Delta.ContentChunks.Single().Thinking.Single().Text);
            AssertError(exception, FirstId);
            AssertSameRequests(handler, 1);
        }

        [TestMethod]
        public async Task StreamWithToolCallIsNotRepeated()
        {
            object toolCall = new { id = "callparis", type = "function", function = new { name = "Weather", arguments = "{}" } };
            StubHandler handler = new StubHandler(Stream(Chunk(FirstId, "", null, toolCall), Chunk(FirstId, "", "error")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(() => ReadStreamAsync(handler, chunks));

            Assert.AreEqual("callparis", chunks.Single().Choices.Single().Delta.ToolCalls.Single().Id);
            AssertError(exception, FirstId);
            AssertSameRequests(handler, 1);
        }

        [TestMethod]
        public async Task StreamWithoutAnyContentIsStillReturned()
        {
            StubHandler handler = new StubHandler(Stream(Chunk(FirstId, ""), Chunk(FirstId, "", "stop")));
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();

            await ReadStreamAsync(handler, chunks);

            Assert.AreEqual(2, chunks.Count);
            Assert.AreEqual(Choice.FinishReasonEnum.Stop, chunks[1].Choices.Single().FinishReason);
            AssertSameRequests(handler, 1);
        }

        private static async Task ReadStreamAsync(StubHandler handler, List<ChatCompletionResponse> chunks)
        {
            await foreach (ChatCompletionResponse chunk in CreateClient(handler).Completions.StreamCompletionAsync(CreateRequest()))
            {
                chunks.Add(chunk);
            }
        }

        private static string[] GetTexts(List<ChatCompletionResponse> chunks) =>
            chunks.Select(c => c.Choices.Single().Delta.Content).ToArray();

        private static void AssertError(GenerationFailedException exception, string responseId)
        {
            StringAssert.Contains(exception.Message, "Mistral ended the generation with an error");
            StringAssert.Contains(exception.Message, Model);
            StringAssert.Contains(exception.Message, responseId);
            StringAssert.Contains(exception.Message, "Please retry your request");

            // Callers that catch the exception of a failed request must still get this one.
            Assert.IsInstanceOfType<HttpRequestException>(exception);
        }

        private static void AssertSameRequests(StubHandler handler, int count)
        {
            Assert.AreEqual(count, handler.Requests.Count);
            Assert.AreEqual(1, handler.Requests.Distinct().Count());
        }

        private static ChatOptions CreateOptions() => new() { ModelId = Model };

        private static ChatCompletionRequest CreateRequest() =>
            new(Model, new List<ChatMessage> { new(ChatMessage.RoleEnum.User, "Hello") });

        private static string Completion(string id, string content, string finishReason) => JsonSerializer.Serialize(new
        {
            id,
            model = Model,
            choices = new[]
            {
                new { index = 0, message = new { role = "assistant", content }, finish_reason = finishReason }
            }
        });

        private static string Chunk(string id, object content, string? finishReason = null, params object[] toolCalls) => JsonSerializer.Serialize(new
        {
            id,
            model = Model,
            choices = new[]
            {
                new { index = 0, delta = new { content, tool_calls = toolCalls.Length > 0 ? toolCalls : null }, finish_reason = finishReason }
            }
        });

        private static string Stream(params string[] chunks) =>
            string.Concat(chunks.Append("[DONE]").Select(chunk => $"data: {chunk}\n\n"));

        private static MistralClient CreateClient(StubHandler handler) =>
            new(new APIAuthentication("test"), new HttpClient(handler));

        private sealed class StubHandler(params string[] bodies) : HttpMessageHandler
        {
            private readonly Queue<string> _bodies = new(bodies);

            public List<string> Requests { get; } = new List<string>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_bodies.Dequeue(), Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
