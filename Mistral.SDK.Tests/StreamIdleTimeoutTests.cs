using System.Net;
using System.Text;
using Microsoft.Extensions.AI;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for the time limit on a streamed response that goes silent.
    /// </summary>
    [TestClass]
    public class StreamIdleTimeoutTests
    {
        private static readonly TimeSpan ShortLimit = TimeSpan.FromMilliseconds(200);

        [TestMethod]
        [DataRow("")]
        [DataRow("data: {\"id\":\"test")] // the limit is measured per line, so half a line is still silence
        [Timeout(30000)]
        public async Task SilentStreamThrowsTimeoutException(string unfinishedLine)
        {
            StubStream stream = new(stall: true, Event("Hello") + unfinishedLine);
            using MistralClient client = CreateClient(stream, ShortLimit);
            List<string> texts = [];

            TimeoutException exception = await Assert.ThrowsExactlyAsync<TimeoutException>(() => ReadAsync(client, texts.Add));

            CollectionAssert.AreEqual(new[] { "Hello" }, texts);
            StringAssert.Contains(exception.Message, ShortLimit.ToString());
            StringAssert.Contains(exception.Message, "MistralClient.StreamIdleTimeout");
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task SilentStreamThrowsTimeoutExceptionThroughFunctionInvocation()
        {
            StubStream stream = new(stall: true, Event("Hello"));
            using MistralClient client = CreateClient(stream, ShortLimit);
            IChatClient chatClient = ((IChatClient)client.Completions).AsBuilder().UseFunctionInvocation().Build();
            List<string> texts = [];

            await Assert.ThrowsExactlyAsync<TimeoutException>(async () =>
            {
                await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync("Hi"))
                    texts.Add(update.Text);
            });

            CollectionAssert.AreEqual(new[] { "Hello" }, texts);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task LimitRestartsForEveryRead()
        {
            StubStream stream = new(stall: false, Event("Hello"), Event("world"), "data: [DONE]\n\n");
            using MistralClient client = CreateClient(stream, ShortLimit);
            List<string> texts = [];

            // The caller is busy for longer than the limit between two reads
            await ReadAsync(client, async text =>
            {
                texts.Add(text);
                await Task.Delay(ShortLimit * 2);
            });

            CollectionAssert.AreEqual(new[] { "Hello", "world" }, texts);
            Assert.IsGreaterThanOrEqualTo(3, stream.Reads.Count);
            Assert.IsTrue(stream.Reads.All(read => read.Token.CanBeCanceled && !read.CancelledAtStart));
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task LimitIsReadOncePerRequest()
        {
            StubStream stream = new(stall: true, Event("Hello"));
            using MistralClient client = CreateClient(stream, ShortLimit);

            await Assert.ThrowsExactlyAsync<TimeoutException>(() =>
                ReadAsync(client, _ => client.StreamIdleTimeout = Timeout.InfiniteTimeSpan));
        }

        [TestMethod]
        [DataRow(-1)] // Timeout.InfiniteTimeSpan
        [DataRow(600000)]
        [Timeout(30000)]
        public async Task CallerCancelsSilentStream(int limitInMilliseconds)
        {
            StubStream stream = new(stall: true, Event("Hello"));
            using MistralClient client = CreateClient(stream, TimeSpan.FromMilliseconds(limitInMilliseconds));
            using CancellationTokenSource source = new();
            List<string> texts = [];

            Task reading = ReadAsync(client, texts.Add, source.Token);
            await stream.Stalled;
            source.Cancel();

            OperationCanceledException exception = await Assert.ThrowsAsync<OperationCanceledException>(() => reading);
            Assert.AreEqual(source.Token, exception.CancellationToken);
            CollectionAssert.AreEqual(new[] { "Hello" }, texts);
        }

        [TestMethod]
        public void DefaultIsTenMinutes()
        {
            using MistralClient client = new(new APIAuthentication("test"));

            Assert.AreEqual(TimeSpan.FromMinutes(10), client.StreamIdleTimeout);
        }

        [TestMethod]
        public void SetterAcceptsInfiniteAndPositiveValues()
        {
            using MistralClient client = new(new APIAuthentication("test"));

            foreach (TimeSpan value in new[] { Timeout.InfiniteTimeSpan, TimeSpan.FromTicks(1), TimeSpan.FromMilliseconds(int.MaxValue) })
            {
                client.StreamIdleTimeout = value;
                Assert.AreEqual(value, client.StreamIdleTimeout);
            }
        }

        [TestMethod]
        public void SetterRejectsOtherValues()
        {
            using MistralClient client = new(new APIAuthentication("test"));

            foreach (TimeSpan value in new[]
                     {
                         TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.MinValue, TimeSpan.MaxValue,
                         TimeSpan.FromMilliseconds(int.MaxValue) + TimeSpan.FromTicks(1)
                     })
            {
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => client.StreamIdleTimeout = value);
            }

            Assert.AreEqual(TimeSpan.FromMinutes(10), client.StreamIdleTimeout);
        }

        private static MistralClient CreateClient(StubStream stream, TimeSpan limit) =>
            new(new APIAuthentication("test"), new HttpClient(new StubHandler(stream))) { StreamIdleTimeout = limit };

        private static Task ReadAsync(MistralClient client, Action<string> onText, CancellationToken cancellationToken = default) =>
            ReadAsync(client, text =>
            {
                onText(text);
                return Task.CompletedTask;
            }, cancellationToken);

        private static async Task ReadAsync(MistralClient client, Func<string, Task> onText, CancellationToken cancellationToken = default)
        {
            await foreach (ChatResponseUpdate update in ((IChatClient)client.Completions).GetStreamingResponseAsync("Hi", cancellationToken: cancellationToken))
                await onText(update.Text);
        }

        private static string Event(string text) =>
            "data: {\"id\":\"test123\",\"model\":\"mistral-small-latest\",\"choices\":[{\"index\":0," +
            $"\"delta\":{{\"role\":\"assistant\",\"content\":\"{text}\"}},\"finish_reason\":null}}]}}\n\n";

        private sealed class StubHandler(Stream stream) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        }

        /// <summary>
        /// Serves every piece in a read of its own. After the last piece the body ends, or, with <paramref name="stall"/>,
        /// the next read only ends when its token is cancelled or the stream is disposed.
        /// </summary>
        private sealed class StubStream(bool stall, params string[] pieces) : Stream
        {
            private readonly Queue<byte[]> _pieces = new(pieces.Select(Encoding.UTF8.GetBytes));
            private readonly TaskCompletionSource<int> _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private byte[] _rest = [];

            public List<(CancellationToken Token, bool CancelledAtStart)> Reads { get; } = [];

            /// <summary>Completes when the read that never returns anything has started.</summary>
            public Task Stalled => _stalled.Task;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Reads.Add((cancellationToken, cancellationToken.IsCancellationRequested));
                cancellationToken.ThrowIfCancellationRequested();

                if (_rest.Length == 0 && !_pieces.TryDequeue(out _rest!))
                {
                    _rest = [];
                    if (!stall) return 0;

                    _stalled.TrySetResult();
                    return await _disposed.Task.WaitAsync(cancellationToken);
                }

                int count = Math.Min(buffer.Length, _rest.Length);
                _rest.AsMemory(0, count).CopyTo(buffer);
                _rest = _rest[count..];
                return count;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            protected override void Dispose(bool disposing)
            {
                _disposed.TrySetException(new ObjectDisposedException(nameof(StubStream)));
                base.Dispose(disposing);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
