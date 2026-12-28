using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for streamed chunks without choices, such as a chunk that only has the usage,
    /// and for choices without a delta.
    /// </summary>
    [TestClass]
    public class ChunksWithoutChoicesTests
    {
        private const string Model = "mistral-offline-model";
        private const string Usage = @"""usage"":{""prompt_tokens"":7,""completion_tokens"":5,""total_tokens"":12}";

        private const string EmptyChoices = @"{""id"":""first"",""model"":""mistral-offline-model"",""choices"":[]," + Usage + "}";
        private const string NoChoices = @"{""id"":""first"",""model"":""mistral-offline-model""," + Usage + "}";
        private const string NullChoices = @"{""id"":""first"",""model"":""mistral-offline-model"",""choices"":null," + Usage + "}";

        private const string FinishWithoutDelta = @"{""id"":""first"",""model"":""mistral-offline-model"",""choices"":[{""index"":0,""finish_reason"":""stop""}]}";
        private const string FinishWithNullDelta = @"{""id"":""first"",""model"":""mistral-offline-model"",""choices"":[{""index"":0,""delta"":null,""finish_reason"":""stop""}]}";

        [TestMethod]
        [DataRow(EmptyChoices)]
        [DataRow(NoChoices)]
        [DataRow(NullChoices)]
        public async Task UsageChunkAfterTheFinishChunkIsReturned(string usageChunk)
        {
            StubHandler handler = new StubHandler(Stream(Chunk("first", "Hello"), Chunk("first", "", "stop"), usageChunk));

            List<ChatCompletionResponse> chunks = await ReadStreamAsync(handler);

            Assert.AreEqual(3, chunks.Count);
            Assert.AreEqual("Hello", chunks[0].Choices.Single().Delta.Content);
            Assert.AreEqual(Choice.FinishReasonEnum.Stop, chunks[1].Choices.Single().FinishReason);
            AssertUsageOnly(chunks[2]);
        }

        [TestMethod]
        [DataRow(EmptyChoices)]
        [DataRow(NoChoices)]
        [DataRow(NullChoices)]
        public async Task ChatClientReturnsTheUsageAfterTheFinishChunk(string usageChunk)
        {
            StubHandler handler = new StubHandler(Stream(Chunk("first", "Hello"), Chunk("first", "", "stop"), usageChunk));

            List<ChatResponseUpdate> updates = await ReadChatClientStreamAsync(handler);

            Assert.AreEqual(3, updates.Count);
            AssertUsage(updates[2]);

            ChatResponse response = updates.ToChatResponse();
            Assert.AreEqual("Hello", response.Text);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);
            Assert.AreEqual(12, response.Usage?.TotalTokenCount);
        }

        [TestMethod]
        [DataRow(EmptyChoices)]
        [DataRow(NoChoices)]
        [DataRow(NullChoices)]
        public async Task UsageChunkBeforeTheContentIsReturned(string usageChunk)
        {
            StubHandler handler = new StubHandler(Stream(usageChunk, Chunk("first", "Hello"), Chunk("first", "", "stop")));

            List<ChatCompletionResponse> chunks = await ReadStreamAsync(handler);

            Assert.AreEqual(3, chunks.Count);
            AssertUsageOnly(chunks[0]);
            Assert.AreEqual("Hello", chunks[1].Choices.Single().Delta.Content);
            Assert.AreEqual(ChatMessage.RoleEnum.Assistant, chunks[1].Choices.Single().Delta.Role);
        }

        [TestMethod]
        public async Task ChatClientReturnsTheUsageBeforeTheContent()
        {
            StubHandler handler = new StubHandler(Stream(EmptyChoices, Chunk("first", "Hello"), Chunk("first", "", "stop")));

            List<ChatResponseUpdate> updates = await ReadChatClientStreamAsync(handler);

            Assert.AreEqual(3, updates.Count);
            AssertUsage(updates[0]);

            ChatResponse response = updates.ToChatResponse();
            Assert.AreEqual("Hello", response.Messages.Single().Text);
            Assert.AreEqual(ChatRole.Assistant, response.Messages.Single().Role);
        }

        [TestMethod]
        [DataRow(FinishWithoutDelta)]
        [DataRow(FinishWithNullDelta)]
        public async Task ChoiceWithoutDeltaGetsAnEmptyDelta(string finishChunk)
        {
            StubHandler handler = new StubHandler(Stream(Chunk("first", "Hello"), finishChunk));

            List<ChatCompletionResponse> chunks = await ReadStreamAsync(handler);

            Assert.AreEqual(2, chunks.Count);
            Choice choice = chunks[1].Choices.Single();
            Assert.AreEqual(Choice.FinishReasonEnum.Stop, choice.FinishReason);
            Assert.AreEqual(ChatMessage.RoleEnum.Assistant, choice.Delta.Role);
            Assert.IsNull(choice.Delta.Content);
            Assert.AreEqual(0, chunks[1].ToolCalls.Count);
        }

        [TestMethod]
        [DataRow(FinishWithoutDelta)]
        [DataRow(FinishWithNullDelta)]
        public async Task ChatClientFinishesOnAChoiceWithoutDelta(string finishChunk)
        {
            StubHandler handler = new StubHandler(Stream(Chunk("first", "Hello"), finishChunk));

            List<ChatResponseUpdate> updates = await ReadChatClientStreamAsync(handler);

            Assert.AreEqual(2, updates.Count);
            Assert.AreEqual(ChatFinishReason.Stop, updates[1].FinishReason);
            Assert.AreEqual(ChatRole.Assistant, updates[1].Role);
            Assert.AreEqual("Hello", updates.ToChatResponse().Text);
        }

        [TestMethod]
        [DataRow(EmptyChoices)]
        [DataRow(NoChoices)]
        [DataRow(NullChoices)]
        public async Task StreamIsStillRepeatedWhenItFailsAfterAChunkWithoutChoices(string usageChunk)
        {
            StubHandler handler = new StubHandler(
                Stream(usageChunk, Chunk("first", "", "error")),
                Stream(Chunk("second", "Hello"), Chunk("second", "", "stop")));

            List<ChatCompletionResponse> chunks = await ReadStreamAsync(handler);

            // The chunk without choices belongs to the first attempt and must not reach the caller.
            CollectionAssert.AreEqual(new[] { "second", "second" }, chunks.Select(c => c.Id).ToArray());
            Assert.AreEqual(2, handler.RequestCount);
        }

        [TestMethod]
        public async Task StreamWithOnlyAChunkWithoutChoicesIsReturned()
        {
            StubHandler handler = new StubHandler(Stream(EmptyChoices));

            List<ChatCompletionResponse> chunks = await ReadStreamAsync(handler);

            AssertUsageOnly(chunks.Single());
            Assert.AreEqual(1, handler.RequestCount);
        }

        private static void AssertUsageOnly(ChatCompletionResponse chunk)
        {
            Assert.IsNotNull(chunk.Choices);
            Assert.AreEqual(0, chunk.Choices.Count);
            Assert.AreEqual(0, chunk.ToolCalls.Count);
            Assert.AreEqual(7, chunk.Usage.PromptTokens);
            Assert.AreEqual(5, chunk.Usage.CompletionTokens);
            Assert.AreEqual(12, chunk.Usage.TotalTokens);
        }

        private static void AssertUsage(ChatResponseUpdate update)
        {
            UsageContent usage = (UsageContent)update.Contents.Single();
            Assert.AreEqual(7, usage.Details.InputTokenCount);
            Assert.AreEqual(5, usage.Details.OutputTokenCount);
            Assert.AreEqual(12, usage.Details.TotalTokenCount);
            Assert.AreEqual("first", update.ResponseId);
            Assert.AreEqual(Model, update.ModelId);
        }

        private static async Task<List<ChatCompletionResponse>> ReadStreamAsync(StubHandler handler)
        {
            ChatCompletionRequest request = new ChatCompletionRequest(Model, new List<ChatMessage> { new(ChatMessage.RoleEnum.User, "Hello") });
            List<ChatCompletionResponse> chunks = new List<ChatCompletionResponse>();
            await foreach (ChatCompletionResponse chunk in CreateClient(handler).Completions.StreamCompletionAsync(request))
            {
                chunks.Add(chunk);
            }

            return chunks;
        }

        private static async Task<List<ChatResponseUpdate>> ReadChatClientStreamAsync(StubHandler handler)
        {
            IChatClient client = CreateClient(handler).Completions;
            List<ChatResponseUpdate> updates = new List<ChatResponseUpdate>();
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello", new ChatOptions { ModelId = Model }))
            {
                updates.Add(update);
            }

            return updates;
        }

        private static string Chunk(string id, string content, string? finishReason = null)
        {
            string finish = finishReason is null ? "null" : $"\"{finishReason}\"";
            return $"{{\"id\":\"{id}\",\"model\":\"{Model}\",\"choices\":[{{\"index\":0,\"delta\":{{\"content\":\"{content}\"}},\"finish_reason\":{finish}}}]}}";
        }

        private static string Stream(params string[] chunks) =>
            string.Concat(chunks.Append("[DONE]").Select(chunk => $"data: {chunk}\n\n"));

        private static MistralClient CreateClient(StubHandler handler) =>
            new(new APIAuthentication("test"), new HttpClient(handler));

        private sealed class StubHandler(params string[] bodies) : HttpMessageHandler
        {
            private readonly Queue<string> _bodies = new(bodies);

            public int RequestCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestCount++;

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_bodies.Dequeue(), Encoding.UTF8, "text/event-stream")
                });
            }
        }
    }
}
