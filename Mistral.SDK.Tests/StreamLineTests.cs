using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for the lines of a streamed response: which ones are read as data and
    /// when an event ends.
    /// </summary>
    [TestClass]
    public class StreamLineTests
    {
        private const string First =
            @"{""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0,""delta"":{""role"":""assistant"",""content"":""Hello""},""finish_reason"":null}]}";

        private const string Last =
            @"{""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0,""delta"":{""content"":"" world""},""finish_reason"":""stop""}]}";

        private const string Done = "data: [DONE]\n\n";

        [TestMethod]
        [DataRow(": ping\n\n")]
        [DataRow(": ping\n")]
        [DataRow(":\n\n")]
        [DataRow(":\n")]
        [DataRow(":data: ping\n\n")]
        public async Task CommentBetweenEventsIsIgnored(string comment)
        {
            await AssertBothChunks($"data: {First}\n\n{comment}data: {Last}\n\n{Done}");
        }

        [TestMethod]
        [DataRow(": ping\n\n")]
        [DataRow(":\n\n")]
        [DataRow("\n")]
        public async Task CommentOrBlankLineBeforeFirstEventIsIgnored(string start)
        {
            await AssertBothChunks($"{start}data: {First}\n\ndata: {Last}\n\n{Done}");
        }

        [TestMethod]
        [DataRow(": ping")]
        [DataRow(":")]
        [DataRow("event: message")]
        [DataRow("id: 1")]
        [DataRow("retry: 3000")]
        [DataRow("id")]
        [DataRow("stray text")]
        [DataRow("database: ping")]
        [DataRow(" ")]
        public async Task OtherLineInsideAnEventIsIgnored(string line)
        {
            await AssertBothChunks($"{line}\ndata: {First}\n\ndata: {Last}\n{line}\n\n{Done}");
        }

        [TestMethod]
        [DataRow("event: ping\n\n")]
        [DataRow("id: 1\n\n")]
        [DataRow("retry: 3000\n\n")]
        [DataRow("stray text\n\n")]
        [DataRow("text\n\n")]
        public async Task EventWithoutDataIsIgnored(string text)
        {
            await AssertBothChunks($"data: {First}\n\n{text}data: {Last}\n\n{Done}");
        }

        [TestMethod]
        [DataRow("data\n\n")]
        [DataRow("data:\n\n")]
        [DataRow("data: \n\n")]
        [DataRow("data:\ndata:\n\n")]
        public async Task EventWithEmptyDataIsIgnored(string text)
        {
            await AssertBothChunks($"data: {First}\n\n{text}data: {Last}\n\n{Done}");
        }

        [TestMethod]
        [DataRow("\n")]
        [DataRow("\n\n")]
        public async Task SeveralBlankLinesInARowEndOneEvent(string blankLines)
        {
            await AssertBothChunks($"data: {First}\n\n{blankLines}data: {Last}\n\n{blankLines}{Done}{blankLines}");
        }

        [TestMethod]
        [Timeout(30000)]
        [DataRow("")]
        [DataRow("\n")]
        [DataRow("\n: ping")]
        [DataRow("\n\n")]
        public async Task LastEventWithoutBlankLineIsDelivered(string end)
        {
            await AssertBothChunks($"data: {First}\n\ndata: {Last}{end}");
        }

        [TestMethod]
        [Timeout(30000)]
        [DataRow("data: [DONE]")]
        [DataRow("data: [DONE]\n")]
        [DataRow("data:[DONE] \n\n")]
        public async Task DoneIsNotAnEvent(string done)
        {
            await AssertBothChunks($"data: {First}\n\ndata: {Last}\n\n{done}");
        }

        [TestMethod]
        [DataRow("\n")]
        [DataRow("\r\n")]
        public async Task LineEndings(string newLine)
        {
            await AssertBothChunks($"data: {First}\n\ndata: {Last}\n\n{Done}".Replace("\n", newLine));
        }

        [TestMethod]
        public async Task DataWithoutSpace()
        {
            await AssertBothChunks($"data:{First}\n\ndata:{Last}\n\ndata:[DONE]\n\n");
        }

        [TestMethod]
        [DataRow("\ndata: ")]
        [DataRow("\ndata:")]
        [DataRow("\n: ping\ndata: ")]
        [DataRow("\r\ndata: ")]
        public async Task DataOverTwoLinesIsJoined(string separator)
        {
            string first = First.Replace(@",""choices""", $@",{separator}""choices""");

            await AssertBothChunks($"data: {first}\n\ndata: {Last}\n\n{Done}");
        }

        /// <summary>
        /// Streams the body through both public paths and expects exactly the two chunks <see cref="First"/> and <see cref="Last"/>.
        /// </summary>
        private static async Task AssertBothChunks(string body)
        {
            string[] expected = ["Hello", " world"];

            List<string> chunks = [];
            ChatCompletionRequest request = new(ModelDefinitions.MistralSmall, [new ChatMessage(ChatMessage.RoleEnum.User, "Hi")]);
            await foreach (ChatCompletionResponse chunk in CreateClient(body).Completions.StreamCompletionAsync(request))
                chunks.Add(chunk.Choices.Single().Delta.Content);

            CollectionAssert.AreEqual(expected, chunks);

            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in ((IChatClient)CreateClient(body).Completions).GetStreamingResponseAsync("Hi"))
                updates.Add(update);

            CollectionAssert.AreEqual(expected, updates.Select(u => u.Text).Where(t => t.Length > 0).ToArray());
            Assert.AreEqual(ChatFinishReason.Stop, updates.Last(u => u.FinishReason is not null).FinishReason);
        }

        private static MistralClient CreateClient(string body) =>
            new(new APIAuthentication("test"), new HttpClient(new StubHandler(body)));

        /// <summary>
        /// Returns a canned response, so no API key or network is needed.
        /// </summary>
        private sealed class StubHandler(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/event-stream")
                });
        }
    }
}
