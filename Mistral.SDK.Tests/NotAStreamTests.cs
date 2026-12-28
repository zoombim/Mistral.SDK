using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Mistral.SDK.Completions;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for a streaming request that is answered with HTTP 200 and something else than an event stream.
    /// </summary>
    [TestClass]
    public class NotAStreamTests
    {
        private const string Url = "https://api.mistral.ai/v1/chat/completions";
        private const int MaxTextLength = 2000;

        private const string FirstEvent =
            "data: {\"id\":\"test123\",\"model\":\"mistral-small-latest\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"Hello\"},\"finish_reason\":null}]}\n";

        private const string LastEvent =
            "data: {\"id\":\"test123\",\"model\":\"mistral-small-latest\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\" world\"},\"finish_reason\":\"stop\"}]}\n";

        private const string Done = "data: [DONE]\n\n";

        [TestMethod]
        [Timeout(30000)]
        [DataRow("{\"object\":\"error\",\"message\":\"Service overloaded\"}", "Service overloaded", DisplayName = "JSON error on one line")]
        [DataRow("{\n  \"object\": \"error\",\n  \"message\": \"Service overloaded\"\n}\n", "{\n  \"object\": \"error\",\n  \"message\": \"Service overloaded\"\n}", DisplayName = "JSON error over several lines")]
        [DataRow("{\r\n  \"object\": \"error\",\r\n  \"message\": \"Service overloaded\"\r\n}\r\n", "{\n  \"object\": \"error\",\n  \"message\": \"Service overloaded\"\n}", DisplayName = "JSON error over several lines, CRLF")]
        [DataRow("<html><body>502 Bad Gateway</body></html>", "<html><body>502 Bad Gateway</body></html>", DisplayName = "HTML page on one line")]
        [DataRow("<html>\n\n<body>\n\n502 Bad Gateway\n\n</body>\n</html>\n\n", "<html>\n<body>\n502 Bad Gateway\n</body>\n</html>", DisplayName = "HTML page with blank lines")]
        [DataRow("\n\n<html>502 Bad Gateway</html>", "<html>502 Bad Gateway</html>", DisplayName = "HTML page after blank lines")]
        [DataRow("{\"id\":\"test123\",\"object\":\"chat.completion\",\"model\":\"mistral-small-latest\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"Hello\"},\"finish_reason\":\"stop\"}]}", "\"object\":\"chat.completion\"", DisplayName = "Answer that is not streamed")]
        public async Task BodyIsShownInTheException(string body, string expectedText)
        {
            foreach (HttpRequestException exception in await GetExceptions(body))
            {
                StringAssert.Contains(exception.Message, "not an event stream");
                StringAssert.Contains(exception.Message, Url);
                StringAssert.Contains(exception.Message, expectedText);
            }
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task LongLineIsCut()
        {
            foreach (HttpRequestException exception in await GetExceptions(new string('#', MaxTextLength + 1)))
                Assert.AreEqual(MaxTextLength, exception.Message.Count(c => c == '#'));
        }

        [TestMethod]
        [Timeout(30000)]
        public async Task LongTextOverSeveralLinesIsCut()
        {
            string body = string.Concat(Enumerable.Repeat(new string('#', 99) + "\n", 50));

            // Every line takes 100 characters, together with its line break
            foreach (HttpRequestException exception in await GetExceptions(body))
                Assert.AreEqual(MaxTextLength / 100 * 99, exception.Message.Count(c => c == '#'));
        }

        [TestMethod]
        [Timeout(30000)]
        [DataRow(FirstEvent + "\n" + LastEvent + "\n" + Done, DisplayName = "Stream sent as application/json")]
        [DataRow(FirstEvent + "\nstray text\n" + LastEvent + "\n" + Done, DisplayName = "Stray line before an event")]
        [DataRow(FirstEvent + "stray text\n\n" + LastEvent + "\n" + Done, DisplayName = "Stray line after the data of an event")]
        [DataRow(FirstEvent + "\nstray text\n\n" + LastEvent + "\n" + Done, DisplayName = "Stray line between blank lines")]
        [DataRow("stray text\n\n" + FirstEvent + "\n" + LastEvent + "\n" + Done, DisplayName = "Stray line before the first event")]
        [DataRow(FirstEvent + "\n" + LastEvent + "\n" + Done + "stray text\n", DisplayName = "Stray line after the last event")]
        public async Task StreamIsStillRead(string body)
        {
            Assert.AreEqual("Hello world", await ReadWithEndpoint(body));
            Assert.AreEqual("Hello world", await ReadWithChatClient(body));
        }

        private static async Task<HttpRequestException[]> GetExceptions(string body) =>
        [
            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => ReadWithEndpoint(body)),
            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => ReadWithChatClient(body))
        ];

        private static async Task<string> ReadWithEndpoint(string body)
        {
            ChatCompletionRequest request = new(ModelDefinitions.MistralSmall, [new ChatMessage(ChatMessage.RoleEnum.User, "Hello?")]);
            StringBuilder text = new();
            await foreach (ChatCompletionResponse chunk in CreateEndpoint(body).StreamCompletionAsync(request))
                text.Append(chunk.Choices[0].Delta.Content);

            return text.ToString();
        }

        private static async Task<string> ReadWithChatClient(string body)
        {
            IChatClient client = CreateEndpoint(body);
            StringBuilder text = new();
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("Hello?"))
                text.Append(update.Text);

            return text.ToString();
        }

        private static CompletionsEndpoint CreateEndpoint(string body) =>
            new MistralClient(new APIAuthentication("test"), new HttpClient(new StubHandler(body))).Completions;

        /// <summary>
        /// Returns a canned response with HTTP status 200, so no API key or network is needed.
        /// </summary>
        private sealed class StubHandler(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                });
        }
    }
}
