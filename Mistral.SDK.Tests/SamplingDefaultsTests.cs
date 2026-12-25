using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests that check the temperature and top_p values in the JSON sent to the API.
    /// </summary>
    [TestClass]
    public class SamplingDefaultsTests
    {
        [TestMethod]
        public async Task UnsetValuesAreOmitted()
        {
            JsonElement body = await SendAsync(new ChatCompletionRequest("test-model", UserMessage()));

            AssertOmitted(body, "temperature");
            AssertOmitted(body, "top_p");
        }

        [TestMethod]
        public async Task ExplicitNullsAreOmitted()
        {
            JsonElement body = await SendAsync(new ChatCompletionRequest("test-model", UserMessage(), temperature: null, topP: null));

            AssertOmitted(body, "temperature");
            AssertOmitted(body, "top_p");
        }

        [TestMethod]
        public async Task ConstructorValuesAreSent()
        {
            JsonElement body = await SendAsync(new ChatCompletionRequest("test-model", UserMessage(), temperature: 0m, topP: 0.5m));

            Assert.AreEqual(0m, body.GetProperty("temperature").GetDecimal());
            Assert.AreEqual(0.5m, body.GetProperty("top_p").GetDecimal());
        }

        [TestMethod]
        public async Task ChatClientOmitsUnsetValues()
        {
            JsonElement body = await SendAsync(new ChatOptions { ModelId = "test-model" });

            AssertOmitted(body, "temperature");
            AssertOmitted(body, "top_p");
        }

        [TestMethod]
        public async Task ChatClientSendsChatOptionsValues()
        {
            JsonElement body = await SendAsync(new ChatOptions { ModelId = "test-model", Temperature = 0f, TopP = 0.5f });

            Assert.AreEqual(0m, body.GetProperty("temperature").GetDecimal());
            Assert.AreEqual(0.5m, body.GetProperty("top_p").GetDecimal());
        }

        [TestMethod]
        public async Task ChatClientSendsChatOptionsValuesWithRawRepresentationFactory()
        {
            JsonElement body = await SendAsync(new ChatOptions
            {
                ModelId = "test-model",
                Temperature = 0f,
                TopP = 0.5f,
                RawRepresentationFactory = static _ => new ChatCompletionRequest { SafePrompt = true },
            });

            Assert.IsTrue(body.GetProperty("safe_prompt").GetBoolean());
            Assert.AreEqual(0m, body.GetProperty("temperature").GetDecimal());
            Assert.AreEqual(0.5m, body.GetProperty("top_p").GetDecimal());
        }

        [TestMethod]
        public async Task RawRepresentationValuesTakePrecedenceOverChatOptions()
        {
            JsonElement body = await SendAsync(new ChatOptions
            {
                ModelId = "test-model",
                Temperature = 0f,
                TopP = 0.5f,
                RawRepresentationFactory = static _ => new ChatCompletionRequest(temperature: 0.3m, topP: 0.9m),
            });

            Assert.AreEqual(0.3m, body.GetProperty("temperature").GetDecimal());
            Assert.AreEqual(0.9m, body.GetProperty("top_p").GetDecimal());
        }

        private static List<ChatMessage> UserMessage() => [new ChatMessage(ChatMessage.RoleEnum.User, "Hello")];

        private static async Task<JsonElement> SendAsync(ChatCompletionRequest request)
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            using MistralClient client = new MistralClient(new APIAuthentication("test-key"), httpClient);

            await client.Completions.GetCompletionAsync(request);

            return handler.Body;
        }

        private static async Task<JsonElement> SendAsync(ChatOptions options)
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            using MistralClient client = new MistralClient(new APIAuthentication("test-key"), httpClient);

            IChatClient chatClient = client.Completions;
            await chatClient.GetResponseAsync("Hello", options);

            return handler.Body;
        }

        private static void AssertOmitted(JsonElement body, string propertyName) =>
            Assert.IsFalse(body.TryGetProperty(propertyName, out JsonElement value), $"Expected {propertyName} to be omitted, but it was {value}.");

        private sealed class CapturingHandler : HttpMessageHandler
        {
            private const string Response = @"{
                ""id"": ""test123"",
                ""object"": ""chat.completion"",
                ""created"": 1234567890,
                ""model"": ""test-model"",
                ""choices"": [
                    {
                        ""index"": 0,
                        ""message"": { ""role"": ""assistant"", ""content"": ""Hi"" },
                        ""finish_reason"": ""stop""
                    }
                ]
            }";

            public JsonElement Body { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancellationToken));

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Response) };
            }
        }
    }
}
