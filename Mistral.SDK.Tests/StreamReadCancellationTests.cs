using System.Runtime.CompilerServices;
using System.Text;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests for the line read of the netstandard2.0 build, which has no ReadLineAsync that takes a token.
    /// </summary>
    [TestClass]
    public class StreamReadCancellationTests
    {
        private const string UnobservedMessage = "Abandoned read of StreamReadCancellationTests";

        [TestMethod]
        [Timeout(30000)]
        public async Task ReadReturnsLinesAndThenNull()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            using StreamReader reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("data: one\r\n\ndata: two")));

            Assert.AreEqual("data: one", await EndpointBase.ReadStreamLineAsync(reader, response, source.Token));
            Assert.AreEqual("", await EndpointBase.ReadStreamLineAsync(reader, response, source.Token));
            Assert.AreEqual("data: two", await EndpointBase.ReadStreamLineAsync(reader, response, CancellationToken.None));
            Assert.IsNull(await EndpointBase.ReadStreamLineAsync(reader, response, source.Token));
            Assert.IsFalse(response.Disposed);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task LineThatArrivesLaterIsReturned()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream();
            using StreamReader reader = new StreamReader(stream);

            Task<string> read = EndpointBase.ReadStreamLineAsync(reader, response, source.Token);
            Assert.IsFalse(read.IsCompleted);
            stream.Pending.SetResult("data: late\n");

            Assert.AreEqual("data: late", await read);
            Assert.IsFalse(response.Disposed);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task CancellingEndsReadThatNeverCompletes()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream();
            using StreamReader reader = new StreamReader(stream);

            Task<string> read = EndpointBase.ReadStreamLineAsync(reader, response, source.Token);
            Assert.IsFalse(read.IsCompleted);
            source.Cancel();

            await AssertCancelled(read, source.Token);
            Assert.IsTrue(response.Disposed);
            Assert.IsFalse(stream.Pending.Task.IsCompleted);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task TokenCancelledBeforeTheCall()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream();
            using StreamReader reader = new StreamReader(stream);
            source.Cancel();

            await AssertCancelled(EndpointBase.ReadStreamLineAsync(reader, response, source.Token), source.Token);
            Assert.IsTrue(response.Disposed);
            Assert.AreEqual(0, stream.Reads);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task ReadThatCompletesTogetherWithCancellationReturnsLine()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream { OnRead = source.Cancel };
            stream.Pending.SetResult("data: one\n");
            using StreamReader reader = new StreamReader(stream);

            Assert.AreEqual("data: one", await EndpointBase.ReadStreamLineAsync(reader, response, source.Token));
            Assert.IsTrue(source.IsCancellationRequested);
            Assert.IsFalse(response.Disposed);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task ReadThatFailsTogetherWithCancellationIsCancelled()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream { OnRead = source.Cancel };
            stream.Pending.SetException(new IOException("connection aborted"));
            using StreamReader reader = new StreamReader(stream);

            await AssertCancelled(EndpointBase.ReadStreamLineAsync(reader, response, source.Token), source.Token);
            Assert.IsTrue(response.Disposed);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task FailedReadKeepsItsException()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream();
            stream.Pending.SetException(new IOException("connection lost"));
            using StreamReader reader = new StreamReader(stream);

            IOException exception = await Assert.ThrowsExactlyAsync<IOException>(
                () => EndpointBase.ReadStreamLineAsync(reader, response, source.Token));
            Assert.AreEqual("connection lost", exception.Message);
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task ExceptionOfAbandonedReadIsObserved()
        {
            bool unobserved = false;
            EventHandler<UnobservedTaskExceptionEventArgs> handler = (sender, args) =>
            {
                if (args.Exception.InnerExceptions.Any(exception => exception.Message == UnobservedMessage))
                {
                    unobserved = true;
                }
            };

            TaskScheduler.UnobservedTaskException += handler;
            try
            {
                await AbandonReadThatFailsLater();

                for (int i = 0; i < 3; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
            }
            finally
            {
                TaskScheduler.UnobservedTaskException -= handler;
            }

            Assert.IsFalse(unobserved);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task AbandonReadThatFailsLater()
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            using TrackedResponse response = new TrackedResponse();
            StubStream stream = new StubStream();
            StreamReader reader = new StreamReader(stream);

            Task<string> read = EndpointBase.ReadStreamLineAsync(reader, response, source.Token);
            source.Cancel();
            await AssertCancelled(read, source.Token);
            stream.Pending.SetException(new IOException(UnobservedMessage));
            await Task.Delay(100); // the abandoned read fails on another thread
        }

        private static async Task AssertCancelled(Task<string> read, CancellationToken token)
        {
            OperationCanceledException exception = await Assert.ThrowsAsync<OperationCanceledException>(() => read);
            Assert.AreEqual(token, exception.CancellationToken);
        }

        private sealed class TrackedResponse : HttpResponseMessage
        {
            public bool Disposed { get; private set; }

            protected override void Dispose(bool disposing)
            {
                Disposed = true;
                base.Dispose(disposing);
            }
        }

        /// <summary>
        /// A body whose read ends only when <see cref="Pending"/> does: it ignores both its token and Dispose.
        /// </summary>
        private sealed class StubStream : Stream
        {
            public TaskCompletionSource<string> Pending { get; } =
                new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Action? OnRead { get; set; }

            public int Reads { get; private set; }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Reads++;
                OnRead?.Invoke();
                byte[] bytes = Encoding.UTF8.GetBytes(await Pending.Task);
                bytes.CopyTo(buffer);
                return bytes.Length;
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
