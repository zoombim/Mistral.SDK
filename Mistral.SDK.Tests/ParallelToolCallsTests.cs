using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class ParallelToolCallsTests
    {
        [TestMethod]
        public void TestRequestEnablesParallelToolCallsByDefault()
        {
            ChatCompletionRequest request = new ChatCompletionRequest(ModelDefinitions.MistralSmall, new List<ChatMessage>());

            Assert.IsTrue(request.ParallelToolCalls);
            Assert.IsTrue(GetSerializedParallelToolCalls(JsonSerializer.Serialize(request)));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void TestRequestUsesParallelToolCallsArgument(bool parallelToolCalls)
        {
            ChatCompletionRequest request = new ChatCompletionRequest(ModelDefinitions.MistralSmall, new List<ChatMessage>(),
                parallelToolCalls: parallelToolCalls);

            Assert.AreEqual(parallelToolCalls, request.ParallelToolCalls);
            Assert.AreEqual(parallelToolCalls, GetSerializedParallelToolCalls(JsonSerializer.Serialize(request)));
        }

        [TestMethod]
        [DataRow(null, true)]
        [DataRow(true, true)]
        [DataRow(false, false)]
        public async Task TestChatClientSendsAllowMultipleToolCalls(bool? allowMultipleToolCalls, bool expected)
        {
            CapturingHandler handler = new CapturingHandler();
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

            await client.GetResponseAsync("Hello", new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                AllowMultipleToolCalls = allowMultipleToolCalls
            });

            Assert.AreEqual(expected, GetSerializedParallelToolCalls(handler.RequestBody));
        }

        private static bool GetSerializedParallelToolCalls(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("parallel_tool_calls").GetBoolean();
        }

        /// <summary>
        /// Records the request body and returns a canned completion, so no API key or network is needed.
        /// </summary>
        private sealed class CapturingHandler : HttpMessageHandler
        {
            public string RequestBody { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

                const string response = @"{
                    ""id"": ""test123"",
                    ""model"": ""mistral-small-latest"",
                    ""choices"": [
                        {
                            ""index"": 0,
                            ""message"": { ""role"": ""assistant"", ""content"": ""Hi"" },
                            ""finish_reason"": ""stop""
                        }
                    ]
                }";

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(response, Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
