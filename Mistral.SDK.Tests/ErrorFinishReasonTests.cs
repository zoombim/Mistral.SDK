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
    /// </summary>
    [TestClass]
    public class ErrorFinishReasonTests
    {
        private const string Model = "mistral-offline-model";
        private const string ResponseId = "offline-response-id";

        [TestMethod]
        public async Task CompletionThrows()
        {
            StubHandler handler = new StubHandler(Completion("Half an ans", "error"));

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(
                () => CreateClient(handler).Completions.GetCompletionAsync(CreateRequest()));

            AssertError(exception, handler);
        }

        [TestMethod]
        public async Task ChatClientThrows()
        {
            StubHandler handler = new StubHandler(Completion("Half an ans", "error"));
            IChatClient client = CreateClient(handler).Completions;

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(
                () => client.GetResponseAsync("Hello", new ChatOptions { ModelId = Model }));

            AssertError(exception, handler);
        }

        [TestMethod]
        public async Task StreamReturnsTextBeforeTheErrorAndThenThrows()
        {
            StubHandler handler = new StubHandler(Stream(Chunk("Half an", null), Chunk(" ans", null), Chunk("", "error")));
            MistralClient client = CreateClient(handler);
            List<string> texts = new List<string>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(async () =>
            {
                await foreach (ChatCompletionResponse response in client.Completions.StreamCompletionAsync(CreateRequest()))
                {
                    texts.Add(response.Choices.Single().Delta.Content);
                }
            });

            CollectionAssert.AreEqual(new[] { "Half an", " ans" }, texts);
            AssertError(exception, handler);
        }

        [TestMethod]
        public async Task ChatClientStreamReturnsTextBeforeTheErrorAndThenThrows()
        {
            StubHandler handler = new StubHandler(Stream(Chunk("Half an", null), Chunk(" ans", null), Chunk("", "error")));
            IChatClient client = CreateClient(handler).Completions;
            List<string> texts = new List<string>();

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(async () =>
            {
                await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello", new ChatOptions { ModelId = Model }))
                {
                    texts.Add(update.Text);
                }
            });

            CollectionAssert.AreEqual(new[] { "Half an", " ans" }, texts);
            AssertError(exception, handler);
        }

        [TestMethod]
        public async Task StreamThrowsWhenTheFirstChunkIsTheError()
        {
            StubHandler handler = new StubHandler(Stream(Chunk("", "error")));
            MistralClient client = CreateClient(handler);
            int received = 0;

            GenerationFailedException exception = await Assert.ThrowsExactlyAsync<GenerationFailedException>(async () =>
            {
                await foreach (ChatCompletionResponse response in client.Completions.StreamCompletionAsync(CreateRequest()))
                {
                    received++;
                }
            });

            Assert.AreEqual(0, received);
            AssertError(exception, handler);
        }

        private static void AssertError(GenerationFailedException exception, StubHandler handler)
        {
            StringAssert.Contains(exception.Message, "Mistral ended the generation with an error");
            StringAssert.Contains(exception.Message, Model);
            StringAssert.Contains(exception.Message, ResponseId);
            StringAssert.Contains(exception.Message, "Please retry your request");

            // Callers that catch the exception of a failed request must still get this one.
            Assert.IsInstanceOfType<HttpRequestException>(exception);

            // The caller decides whether to retry, so the SDK must not repeat the request itself.
            Assert.AreEqual(1, handler.RequestCount);
        }

        private static ChatCompletionRequest CreateRequest() =>
            new(Model, new List<ChatMessage> { new(ChatMessage.RoleEnum.User, "Hello") });

        private static string Completion(string content, string? finishReason) => JsonSerializer.Serialize(new
        {
            id = ResponseId,
            model = Model,
            choices = new[]
            {
                new { index = 0, message = new { role = "assistant", content }, finish_reason = finishReason }
            }
        });

        private static string Chunk(string content, string? finishReason) => JsonSerializer.Serialize(new
        {
            id = ResponseId,
            model = Model,
            choices = new[]
            {
                new { index = 0, delta = new { content }, finish_reason = finishReason }
            }
        });

        private static string Stream(params string[] chunks) =>
            string.Concat(chunks.Append("[DONE]").Select(chunk => $"data: {chunk}\n\n"));

        private static MistralClient CreateClient(StubHandler handler) =>
            new(new APIAuthentication("test"), new HttpClient(handler));

        private sealed class StubHandler(string body) : HttpMessageHandler
        {
            public int RequestCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestCount++;

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
