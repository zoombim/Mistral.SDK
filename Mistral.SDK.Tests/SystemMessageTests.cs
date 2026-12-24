using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class SystemMessageTests
    {
        [TestMethod]
        public async Task TestSystemMessageWithSeveralPartsIsKeptNextToInstructions()
        {
            List<JsonElement> messages = await SendAsync("instructions",
                new(ChatRole.System, [new TextContent("part one"), new TextContent("part two")]),
                new(ChatRole.User, "question"));

            Assert.AreEqual(2, messages.Count);
            Assert.AreEqual("system", messages[0].GetProperty("role").GetString());
            CollectionAssert.AreEqual(
                new[] { "instructions", "part one", "part two" },
                messages[0].GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()).ToList());
            Assert.AreEqual("user", messages[1].GetProperty("role").GetString());
        }

        [TestMethod]
        public async Task TestSingleTextSystemMessagesAreJoinedIntoOneString()
        {
            List<JsonElement> messages = await SendAsync("instructions",
                new(ChatRole.User, "question"),
                new(ChatRole.System, "late system message"));

            Assert.AreEqual(2, messages.Count);
            Assert.AreEqual("system", messages[0].GetProperty("role").GetString());
            Assert.AreEqual("instructions\nlate system message", messages[0].GetProperty("content").GetString());
            Assert.AreEqual("user", messages[1].GetProperty("role").GetString());
        }

        private static async Task<List<JsonElement>> SendAsync(string instructions, params ChatMessage[] messages)
        {
            CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            IChatClient client = new MistralClient(new APIAuthentication("test-key"), httpClient).Completions;

            await client.GetResponseAsync(messages, new ChatOptions { ModelId = ModelDefinitions.MistralSmall, Instructions = instructions });

            return JsonDocument.Parse(handler.RequestBody).RootElement.GetProperty("messages").EnumerateArray().ToList();
        }

        private sealed class CapturingHandler : HttpMessageHandler
        {
            public string RequestBody { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(@"{ ""id"": ""test123"", ""choices"": [ { ""index"": 0, ""message"": { ""role"": ""assistant"", ""content"": ""ok"" } } ] }")
                };
            }
        }
    }
}
