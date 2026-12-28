using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, that every HTTP response is disposed when the SDK is done with it.
    /// The response itself is observed, not its content stream.
    /// </summary>
    [TestClass]
    public class ResponseDisposalTests
    {
        private const string Model = "mistral-offline-model";
        private const string Completion = "{\"id\":\"1\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"Hello\"},\"finish_reason\":\"stop\"}]}";
        private const string HalfAnswer = "data: {\"id\":\"1\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hel\"}}]}\n\n";
        private const string Answer = HalfAnswer +
            "data: {\"id\":\"1\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"lo\"},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: [DONE]\n\n";
        private const string FailedAnswer =
            "data: {\"id\":\"1\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"\"},\"finish_reason\":\"error\"}]}\n\n" +
            "data: [DONE]\n\n";

        [TestMethod]
        public async Task DisposedAfterStreamWasReadToItsEnd()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, Answer);

            List<string> texts = await ReadStreamAsync(new StubHandler(response));

            CollectionAssert.AreEqual(new[] { "Hel", "lo" }, texts);
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterCallerStoppedReadingTheStream()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, Answer);
            bool disposedWhileReading = true;

            await foreach (ChatCompletionResponse chunk in CreateClient(new StubHandler(response)).Completions.StreamCompletionAsync(CreateRequest()))
            {
                disposedWhileReading = response.IsDisposed;
                break;
            }

            Assert.IsFalse(disposedWhileReading);
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterCallerStoppedReadingTheChatClientStream()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, Answer);
            IChatClient client = CreateClient(new StubHandler(response)).Completions;
            bool disposedWhileReading = true;

            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello", new ChatOptions { ModelId = Model }))
            {
                disposedWhileReading = response.IsDisposed;
                break;
            }

            Assert.IsFalse(disposedWhileReading);
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterExceptionInTheMiddleOfTheStream()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, HalfAnswer + "data: {\"id\":\n\n" + Answer);

            await Assert.ThrowsAsync<JsonException>(() => ReadStreamAsync(new StubHandler(response)));

            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task FirstStreamDisposedBeforeTheRequestIsRepeated()
        {
            TrackedResponse first = new TrackedResponse(HttpStatusCode.OK, FailedAnswer);
            TrackedResponse second = new TrackedResponse(HttpStatusCode.OK, Answer);
            StubHandler handler = new StubHandler(first, second);
            bool firstDisposedBeforeSecondRequest = false;
            handler.BeforeSend = () => firstDisposedBeforeSecondRequest = first.IsDisposed;

            List<string> texts = await ReadStreamAsync(handler);

            CollectionAssert.AreEqual(new[] { "Hel", "lo" }, texts);
            Assert.IsTrue(firstDisposedBeforeSecondRequest);
            Assert.IsTrue(second.IsDisposed);
        }

        [TestMethod]
        [DataRow(HttpStatusCode.BadRequest)]
        [DataRow(HttpStatusCode.Unauthorized)]
        [DataRow(HttpStatusCode.InternalServerError)]
        public async Task DisposedAfterErrorAnswerToStreamingCall(HttpStatusCode statusCode)
        {
            TrackedResponse response = new TrackedResponse(statusCode, "the reason");

            Exception exception = await Assert.ThrowsAsync<Exception>(() => ReadStreamAsync(new StubHandler(response)));

            // The body must have been read before the response was disposed.
            StringAssert.Contains(exception.Message, "the reason");
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        [DataRow(HttpStatusCode.BadRequest)]
        [DataRow(HttpStatusCode.Unauthorized)]
        [DataRow(HttpStatusCode.InternalServerError)]
        public async Task DisposedAfterErrorAnswerToNonStreamingCall(HttpStatusCode statusCode)
        {
            TrackedResponse response = new TrackedResponse(statusCode, "the reason");

            Exception exception = await Assert.ThrowsAsync<Exception>(
                () => CreateClient(new StubHandler(response)).Completions.GetCompletionAsync(CreateRequest()));

            StringAssert.Contains(exception.Message, "the reason");
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterErrorAnswerWhoseBodyCannotBeRead()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.BadRequest, "") { Content = new BrokenContent() };

            HttpRequestException exception = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => ReadStreamAsync(new StubHandler(response)));

            StringAssert.Contains(exception.Message, "the connection broke");
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterNonStreamingCall()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, Completion);

            ChatCompletionResponse result = await CreateClient(new StubHandler(response)).Completions.GetCompletionAsync(CreateRequest());

            Assert.AreEqual("Hello", result.Choices.Single().Message.Content);
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterEmbeddingsCall()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, "{\"id\":\"1\",\"data\":[]}");

            EmbeddingResponse result = await CreateClient(new StubHandler(response)).Embeddings.GetEmbeddingsAsync(
                new EmbeddingRequest(Model, new List<string> { "Hello" }, EmbeddingRequest.EncodingFormatEnum.Float));

            Assert.AreEqual("1", result.Id);
            Assert.IsTrue(response.IsDisposed);
        }

        [TestMethod]
        public async Task DisposedAfterModelsCall()
        {
            TrackedResponse response = new TrackedResponse(HttpStatusCode.OK, "{\"object\":\"list\",\"data\":[]}");

            ModelList result = await CreateClient(new StubHandler(response)).Models.GetModelsAsync();

            Assert.AreEqual(0, result.Data.Count);
            Assert.IsTrue(response.IsDisposed);
        }

        private static async Task<List<string>> ReadStreamAsync(StubHandler handler)
        {
            List<string> texts = new List<string>();
            await foreach (ChatCompletionResponse chunk in CreateClient(handler).Completions.StreamCompletionAsync(CreateRequest()))
            {
                texts.Add(chunk.Choices.Single().Delta.Content);
            }

            return texts;
        }

        private static ChatCompletionRequest CreateRequest() =>
            new(Model, new List<ChatMessage> { new(ChatMessage.RoleEnum.User, "Hello") });

        private static MistralClient CreateClient(StubHandler handler) =>
            new(new APIAuthentication("test"), new HttpClient(handler));

        private sealed class TrackedResponse : HttpResponseMessage
        {
            public TrackedResponse(HttpStatusCode statusCode, string body) : base(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            public bool IsDisposed { get; private set; }

            protected override void Dispose(bool disposing)
            {
                IsDisposed = true;
                base.Dispose(disposing);
            }
        }

        private sealed class BrokenContent : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
                throw new IOException("the connection broke");

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }

        private sealed class StubHandler(params TrackedResponse[] responses) : HttpMessageHandler
        {
            private readonly Queue<TrackedResponse> _responses = new(responses);

            public Action? BeforeSend { get; set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                BeforeSend?.Invoke();
                return Task.FromResult<HttpResponseMessage>(_responses.Dequeue());
            }
        }
    }
}
