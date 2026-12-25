using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for the tool call ids that the chat client sends.
    /// Mistral only accepts ids of exactly nine letters or digits.
    /// </summary>
    [TestClass]
    public class ToolCallIdTests
    {
        private const string ValidId = "abcDEF123";
        private const string LongId = "call_abcdefghijk123";
        private const string OtherLongId = "call_abcdefghijk124";

        [TestMethod]
        public async Task ValidIdIsUnchanged()
        {
            JsonElement[] messages = await GetSentMessages(CreateHistory(ValidId));

            AssertRoles(messages, "user", "assistant", "tool");
            CollectionAssert.AreEqual(new[] { ValidId }, GetCallIds(messages));
            CollectionAssert.AreEqual(new[] { ValidId }, GetResultIds(messages));
        }

        [TestMethod]
        [DataRow(LongId)]
        [DataRow("abc")]
        [DataRow("abc-DEF_1")]
        [DataRow("abcDEF123\n")]
        [DataRow("")]
        public async Task InvalidIdIsConvertedInCallAndResult(string id)
        {
            JsonElement[] messages = await GetSentMessages(CreateHistory(id));

            AssertRoles(messages, "user", "assistant", "tool");
            AssertValidAndPaired(messages, 1);
            Assert.AreEqual("get_weather", messages[1].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("name").GetString());
            Assert.AreEqual("result 0", messages[2].GetProperty("content").GetString());
            Assert.AreEqual(GetResultIds(messages)[0], messages[2].GetProperty("name").GetString());
        }

        [TestMethod]
        [DataRow(LongId, OtherLongId)]
        [DataRow(ValidId, LongId)]
        [DataRow("", "")]
        [DataRow("", LongId, "", ValidId)]
        public async Task ParallelCallsKeepDifferentIds(params string[] ids)
        {
            JsonElement[] messages = await GetSentMessages(CreateHistory(ids));

            AssertValidAndPaired(messages, ids.Length);

            string[] callIds = GetCallIds(messages);
            for (int i = 0; i < ids.Length; i++)
            {
                Assert.AreEqual(ids[i] == ValidId, callIds[i] == ValidId);
            }
        }

        [TestMethod]
        public async Task SameHistoryGivesSameIds()
        {
            List<ChatMessage> history = CreateHistory(LongId, ValidId, "").ToList();
            string[] first = GetCallIds(await GetSentMessages(history));

            history.Add(new ChatMessage(ChatRole.Assistant, "It is sunny."));
            history.AddRange(CreateHistory(OtherLongId, ""));
            JsonElement[] messages = await GetSentMessages(history);
            string[] second = GetCallIds(messages);

            Assert.AreEqual(3, first.Length);
            Assert.AreEqual(5, second.Length);
            CollectionAssert.AreEqual(first, second.Take(3).ToArray());
            CollectionAssert.AreEqual(second, GetResultIds(messages));
        }

        [TestMethod]
        [DataRow(LongId)]
        [DataRow(null)]
        public async Task MessagesOfCallerAreNotChanged(string? id)
        {
            DTOs.ChatMessage call = new(DTOs.ChatMessage.RoleEnum.Assistant, "")
            {
                ToolCalls = [new ToolCall { Id = id, Function = new ToolCallParameter { Name = "get_weather" } }]
            };
            DTOs.ChatMessage result = new(id, "get_weather", "sunny");

            JsonElement[] messages = await GetSentMessages(
                [new ChatMessage(ChatRole.User, "Thanks")],
                new ChatCompletionRequest { Messages = [new(DTOs.ChatMessage.RoleEnum.User, "What is the weather?"), call, result] });

            AssertRoles(messages, "user", "assistant", "tool", "assistant", "user");
            AssertValidAndPaired(messages, 1);
            Assert.AreEqual("get_weather", messages[2].GetProperty("name").GetString());

            Assert.AreEqual(id, call.ToolCalls.Single().Id);
            Assert.AreEqual(id, result.ToolCallId);
        }

        private static IEnumerable<ChatMessage> CreateHistory(params string[] ids) =>
        [
            new ChatMessage(ChatRole.User, "What is the weather?"),
            new ChatMessage(ChatRole.Assistant, ids
                .Select(id => (AIContent)new FunctionCallContent(id, "get_weather", new Dictionary<string, object?> { ["city"] = "Paris" }))
                .ToList()),
            new ChatMessage(ChatRole.Tool, ids
                .Select((id, index) => (AIContent)new FunctionResultContent(id, $"result {index}"))
                .ToList())
        ];

        private static void AssertRoles(JsonElement[] messages, params string[] expected) =>
            CollectionAssert.AreEqual(expected, messages.Select(m => m.GetProperty("role").GetString()).ToArray());

        private static void AssertValidAndPaired(JsonElement[] messages, int count)
        {
            string[] callIds = GetCallIds(messages);

            Assert.AreEqual(count, callIds.Distinct().Count());
            CollectionAssert.AreEqual(callIds, GetResultIds(messages));
            foreach (string id in callIds)
            {
                Assert.IsTrue(id.Length == 9 && id.All(char.IsAsciiLetterOrDigit), $"'{id}' is not valid.");
            }
        }

        private static string[] GetCallIds(JsonElement[] messages) => messages
            .Where(m => m.TryGetProperty("tool_calls", out _))
            .SelectMany(m => m.GetProperty("tool_calls").EnumerateArray())
            .Select(c => c.GetProperty("id").GetString()!)
            .ToArray();

        private static string[] GetResultIds(JsonElement[] messages) => messages
            .Where(m => m.GetProperty("role").GetString() == "tool")
            .Select(m => m.GetProperty("tool_call_id").GetString()!)
            .ToArray();

        private static async Task<JsonElement[]> GetSentMessages(IEnumerable<ChatMessage> messages, ChatCompletionRequest? rawRequest = null)
        {
            CapturingHandler handler = new();
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

            await client.GetResponseAsync(messages, new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                RawRepresentationFactory = _ => rawRequest
            });

            using JsonDocument document = JsonDocument.Parse(handler.RequestBody);
            return document.RootElement.Clone().GetProperty("messages").EnumerateArray().ToArray();
        }

        private sealed class CapturingHandler : HttpMessageHandler
        {
            public string RequestBody { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        @"{ ""id"": ""test123"", ""choices"": [{ ""index"": 0, ""message"": { ""role"": ""assistant"", ""content"": ""Hi"" }, ""finish_reason"": ""stop"" }] }",
                        Encoding.UTF8,
                        "application/json")
                };
            }
        }
    }
}
