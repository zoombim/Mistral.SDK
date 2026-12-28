using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for an error that Mistral or a gateway sends as an event of a stream that has already started.
    /// </summary>
    [TestClass]
    public class StreamErrorObjectTests
    {
        private const string Model = "mistral-offline-model";
        private const string Prefix = "Error in the streamed response: ";
        private const string FlatError = @"{""object"":""error"",""message"":""Service tier capacity exceeded"",""type"":""service_tier_capacity_exceeded"",""param"":null,""code"":""3505""}";

        [TestMethod]
        [DataRow(FlatError, "Service tier capacity exceeded")]
        [DataRow(@"{""object"":""error"",""message"":""Rate limit exceeded"",""code"":1300}", "Rate limit exceeded")]
        [DataRow(@"{""message"":""No object member"",""code"":null}", "No object member")]
        [DataRow(@"{""object"":""error"",""message"":{""detail"":[{""msg"":""Field required""}]}}", @"{""detail"":[{""msg"":""Field required""}]}")]
        [DataRow(@"{""error"":{""message"":""Upstream timed out"",""code"":504}}", "Upstream timed out")]
        [DataRow(@"{""error"":""Upstream failed""}", "Upstream failed")]
        [DataRow(@"{""error"":{""code"":504},""detail"":""Gateway detail""}", "Gateway detail")]
        [DataRow(@"{""error"":""Second"",""message"":""First"",""detail"":""Third""}", "First")]
        [DataRow(@"{""detail"":""Invalid API Key""}", "Invalid API Key")]
        [DataRow(@"{""detail"":[{""loc"":[""body""],""msg"":""Field required""}]}", @"[{""loc"":[""body""],""msg"":""Field required""}]")]
        [DataRow(@"{""choices"":null,""message"":""Null choices""}", "Null choices")]
        [DataRow(@"{""choices"":[],""error"":{""message"":""Empty choices""}}", "Empty choices")]
        [DataRow(@"{""choices"":[{""index"":0,""delta"":{""content"":""Hi""},""finish_reason"":null}],""error"":{""message"":""Next to a choice""}}", "Next to a choice")]
        public async Task ErrorObjectIsThrownWithItsMessage(string payload, string message)
        {
            await AssertThrows(Stream(payload), $"{Prefix}{message}. Content: {payload}");
        }

        [TestMethod]
        [DataRow(@"{""object"":""error"",""code"":""3505""}")]
        [DataRow(@"{""error"":{""code"":504}}")]
        public async Task ErrorObjectWithoutMessageIsThrownWithItsPayload(string payload)
        {
            await AssertThrows(Stream(payload), Prefix + payload);
        }

        [TestMethod]
        public async Task ErrorObjectAfterTextIsThrownAfterTheText()
        {
            await AssertThrows(
                Stream(Chunk("Half an"), Chunk(" ans"), FlatError),
                $"{Prefix}Service tier capacity exceeded. Content: {FlatError}",
                "Half an", " ans");
        }

        [TestMethod]
        [DataRow(FlatError, "Service tier capacity exceeded. Content: " + FlatError)]
        [DataRow(@"{""reason"":""overloaded""}", @"{""reason"":""overloaded""}")]
        [DataRow("Service unavailable", "Service unavailable")]
        [DataRow(@"""Service unavailable""", @"""Service unavailable""")]
        public async Task ErrorEventIsThrownWithItsData(string data, string expected)
        {
            await AssertThrows($"data: {Chunk("Half an")}\n\nevent: error\ndata: {data}\n\n", Prefix + expected, "Half an");
        }

        [TestMethod]
        public async Task ErrorEventIsRecognisedWhenItsTypeComesAfterTheData()
        {
            await AssertThrows("data: Service unavailable\nevent: error\n\n", Prefix + "Service unavailable");
        }

        [TestMethod]
        public async Task LongPayloadIsCut()
        {
            string payload = @"{""object"":""error"",""message"":""Too long"",""trace"":""" + new string('x', 5000) + @"""}";

            await AssertThrows(Stream(payload), $"{Prefix}Too long. Content: {payload.Substring(0, 2000)}");
        }

        [TestMethod]
        public async Task LongMessageAndPayloadAreCut()
        {
            string message = new string('x', 5000);
            string payload = $@"{{""message"":""{message}""}}";

            await AssertThrows(Stream(payload), $"{Prefix}{message.Substring(0, 2000)}. Content: {payload.Substring(0, 2000)}");
        }

        [TestMethod]
        public async Task ChunksWithChoicesAreNotErrors()
        {
            const string Members = @"""error"":null,""message"":""A message"",""detail"":""A detail"",";
            string body =
                $"data: {Chunk("The error")}\n\n" +
                $"event: message\ndata: {Chunk(@" is ""error"": {}")}\n\n" +
                $"data: {Chunk("!", "stop").Insert(1, Members)}\n\n" +
                "data: [DONE]\n\n";
            List<string> chunks = [];
            List<string> updates = [];

            await ReadChunksAsync(body, chunks);
            await ReadUpdatesAsync(body, updates);

            string[] expected = ["The error", @" is ""error"": {}", "!"];
            CollectionAssert.AreEqual(expected, chunks);
            CollectionAssert.AreEqual(expected, updates);
        }

        [TestMethod]
        [DataRow(@"""choices"":[],")]
        [DataRow("")]
        public async Task UsageOnlyChunkIsNotAnError(string choices)
        {
            string usage = $@"{{{choices}""id"":""test123"",""object"":""chat.completion.chunk"",""usage"":{{""prompt_tokens"":1,""total_tokens"":2,""completion_tokens"":1}}}}";
            Exception? exception = null;

            try
            {
                await ReadChunksAsync(Stream(Chunk("An answer", "stop"), usage), []);
            }
            catch (Exception e)
            {
                exception = e;
            }

            // Whether such a chunk can be read is not the subject of this test, only that it is not reported as an error of the server.
            Assert.IsNotInstanceOfType<HttpRequestException>(exception);
        }

        [TestMethod]
        public async Task MalformedChunkIsStillAJsonException()
        {
            await Assert.ThrowsAsync<JsonException>(() => ReadChunksAsync(Stream("{\"message\":"), []));
        }

        /// <summary>
        /// Reads the stream through both clients, which must return the same texts and then throw the same exception.
        /// </summary>
        private static async Task AssertThrows(string body, string expectedMessage, params string[] expectedTexts)
        {
            foreach (Func<string, List<string>, Task> readAsync in new Func<string, List<string>, Task>[] { ReadChunksAsync, ReadUpdatesAsync })
            {
                List<string> texts = [];

                HttpRequestException exception = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => readAsync(body, texts));

                Assert.AreEqual(expectedMessage, exception.Message);
                CollectionAssert.AreEqual(expectedTexts, texts);
            }
        }

        private static async Task ReadChunksAsync(string body, List<string> texts)
        {
            ChatCompletionRequest request = new(Model, new List<ChatMessage> { new(ChatMessage.RoleEnum.User, "Hello") });

            await foreach (ChatCompletionResponse chunk in CreateClient(body).Completions.StreamCompletionAsync(request))
                texts.Add(chunk.Choices.Single().Delta.Content);
        }

        private static async Task ReadUpdatesAsync(string body, List<string> texts)
        {
            IChatClient client = CreateClient(body).Completions;

            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello", new ChatOptions { ModelId = Model }))
                texts.Add(update.Text);
        }

        private static string Chunk(string content, string? finishReason = null) => JsonSerializer.Serialize(new
        {
            id = "test123",
            model = Model,
            choices = new[] { new { index = 0, delta = new { content }, finish_reason = finishReason } }
        });

        private static string Stream(params string[] events) =>
            string.Concat(events.Append("[DONE]").Select(data => $"data: {data}\n\n"));

        private static MistralClient CreateClient(string body) =>
            new(new APIAuthentication("test"), new HttpClient(new StubHandler(body)));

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
