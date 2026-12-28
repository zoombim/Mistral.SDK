using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for the end of a streamed answer at [DONE].
    /// The server holds the response open, so a reader that waits for the end of the body never returns.
    /// </summary>
    [TestClass]
    public class StreamDoneTests
    {
        [TestMethod]
        [Timeout(30000)]
        [DataRow("data: [DONE]\n\n")]
        [DataRow("data: [DONE]\r\n\r\n")]
        [DataRow("data:[DONE]\n\n")]
        [DataRow("data: [DONE] \n\n")]
        [DataRow("data: [DONE]\n")] // the blank line never comes
        public async Task StreamCompletionEndsAtDone(string done)
        {
            OpenStream body = new(Event("Hello", null) + Event(" world", "stop") + done);

            CollectionAssert.AreEqual(new[] { "Hello", " world" }, await StreamCompletionAsync(body));
            Assert.IsTrue(body.IsDisposed);
        }

        [TestMethod]
        [Timeout(30000)]
        [DataRow("data: [DONE]\n\n")]
        [DataRow("data: [DONE]\r\n\r\n")]
        [DataRow("data:[DONE]\n\n")]
        [DataRow("data: [DONE] \n\n")]
        [DataRow("data: [DONE]\n")]
        public async Task ChatClientStreamEndsAtDone(string done)
        {
            OpenStream body = new(Event("Hello", null) + Event(" world", "stop") + done);

            CollectionAssert.AreEqual(new[] { "Hello", " world" }, await GetStreamingResponseAsync(body));
            Assert.IsTrue(body.IsDisposed);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task NothingAfterDoneIsDelivered()
        {
            string body = Event("Hello", "stop") + "data: [DONE]\n\n" + Event("too late", "stop");

            // The late event is there to be read, also when the body ends after it.
            CollectionAssert.AreEqual(new[] { "Hello" }, await StreamCompletionAsync(new MemoryStream(Encoding.UTF8.GetBytes(body))));
            CollectionAssert.AreEqual(new[] { "Hello" }, await GetStreamingResponseAsync(new MemoryStream(Encoding.UTF8.GetBytes(body))));

            CollectionAssert.AreEqual(new[] { "Hello" }, await StreamCompletionAsync(new OpenStream(body)));
            CollectionAssert.AreEqual(new[] { "Hello" }, await GetStreamingResponseAsync(new OpenStream(body)));
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task DoneInsideTheAnswerDoesNotEndTheStream()
        {
            OpenStream body = new(Event("[DONE]", null) + Event(" world", "stop") + "data: [DONE]\n\n");

            CollectionAssert.AreEqual(new[] { "[DONE]", " world" }, await StreamCompletionAsync(body));
        }

        private static async Task<List<string>> StreamCompletionAsync(Stream body)
        {
            ChatCompletionRequest request = new(ModelDefinitions.MistralSmall, [new(DTOs.ChatMessage.RoleEnum.User, "Hi")]);

            List<string> texts = [];
            await foreach (ChatCompletionResponse response in CreateClient(body).Completions.StreamCompletionAsync(request))
                texts.Add(response.Choices.Single().Delta.Content);

            return texts;
        }

        private static async Task<List<string>> GetStreamingResponseAsync(Stream body)
        {
            IChatClient client = CreateClient(body).Completions;

            List<string> texts = [];
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hi", new ChatOptions { ModelId = ModelDefinitions.MistralSmall }))
                texts.Add(update.Text);

            return texts;
        }

        private static MistralClient CreateClient(Stream body) =>
            new(new APIAuthentication("test"), new HttpClient(new StubHandler(body)));

        private static string Event(string text, string? finishReason) =>
            @"data: {""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0," +
            $@"""delta"":{{""role"":""assistant"",""content"":""{text}""}}," +
            $@"""finish_reason"":{(finishReason is null ? "null" : $@"""{finishReason}""")}}}]}}" + "\n\n";

        private sealed class StubHandler(Stream body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        }

        /// <summary>
        /// A response body that the server holds open: after the text, a read only ends when it is cancelled or the stream is disposed.
        /// </summary>
        private sealed class OpenStream(string text) : Stream
        {
            private readonly MemoryStream _text = new(Encoding.UTF8.GetBytes(text));
            private readonly CancellationTokenSource _disposed = new();

            public bool IsDisposed => _disposed.IsCancellationRequested;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                int count = _text.Read(buffer.Span);

                if (count == 0)
                {
                    using CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
                    await Task.Delay(Timeout.Infinite, ended.Token);
                }

                return count;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                _disposed.Cancel();
                base.Dispose(disposing);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
