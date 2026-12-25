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
        [DataRow(" ")]
        [DataRow("null")]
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
        [DataRow(" ", " ")]
        [DataRow("null", "null")]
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
            Assert.AreEqual(5, second.Distinct().Count());
            CollectionAssert.AreEqual(first, second.Take(3).ToArray());
            CollectionAssert.AreEqual(second, GetResultIds(messages));
        }

        /// <summary>
        /// Stored histories are sent again by later versions, so the converted ids must never change.
        /// </summary>
        [TestMethod]
        [DataRow(LongId, "JvXsCNlqB")]
        [DataRow("", "BkLZeygWv")]
        public async Task ConvertedIdStaysTheSameBetweenReleases(string id, string expected)
        {
            JsonElement[] messages = await GetSentMessages(CreateHistory(id));

            CollectionAssert.AreEqual(new[] { expected }, GetCallIds(messages));
            CollectionAssert.AreEqual(new[] { expected }, GetResultIds(messages));
        }

        [TestMethod]
        public async Task ResultsInOtherOrderKeepTheIdOfTheirCall()
        {
            JsonElement[] messages = await GetSentMessages(
            [
                new ChatMessage(ChatRole.User, "What is the weather in Paris and Rome?"),
                new ChatMessage(ChatRole.Assistant, [CreateCall(LongId, "Paris"), CreateCall(OtherLongId, "Rome")]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent(OtherLongId, "Rome"), new FunctionResultContent(LongId, "Paris")])
            ]);

            AssertRoles(messages, "user", "assistant", "tool", "tool");
            JsonElement[] calls = messages[1].GetProperty("tool_calls").EnumerateArray().ToArray();
            StringAssert.Contains(calls[0].GetProperty("function").GetProperty("arguments").ToString(), "Paris");
            StringAssert.Contains(calls[1].GetProperty("function").GetProperty("arguments").ToString(), "Rome");

            string[] callIds = GetCallIds(messages);
            Assert.AreNotEqual(callIds[0], callIds[1]);
            Assert.AreEqual("Rome", messages[2].GetProperty("content").GetString());
            Assert.AreEqual(callIds[1], messages[2].GetProperty("tool_call_id").GetString());
            Assert.AreEqual("Paris", messages[3].GetProperty("content").GetString());
            Assert.AreEqual(callIds[0], messages[3].GetProperty("tool_call_id").GetString());
        }

        [TestMethod]
        public async Task CallWithoutResultIsSent()
        {
            JsonElement[] messages = await GetSentMessages(
            [
                new ChatMessage(ChatRole.User, "What is the weather?"),
                new ChatMessage(ChatRole.Assistant, [CreateCall(LongId, "Paris")]),
                new ChatMessage(ChatRole.User, "Never mind.")
            ]);

            AssertRoles(messages, "user", "assistant", "user");
        }

        [TestMethod]
        public async Task LongIdOfReplyIsConvertedInNextRequest()
        {
            const string ReplyId = "chatcmpl-tool-9f149c74c42f265b";
            CapturingHandler handler = new(
                CreateReply(@"""content"": """", ""tool_calls"": [{ ""id"": """ + ReplyId + @""", ""function"": { ""name"": ""get_weather"", ""arguments"": ""{\""city\"": \""Paris\""}"" } }]"),
                CreateReply(@"""content"": ""It is sunny."""));
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions
                .AsBuilder()
                .UseFunctionInvocation()
                .Build();
            int invocations = 0;

            ChatResponse response = await client.GetResponseAsync("What is the weather?", new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                Tools = [AIFunctionFactory.Create((string city) => { invocations++; return "sunny"; }, "get_weather")]
            });

            Assert.AreEqual("It is sunny.", response.Text);
            Assert.AreEqual(1, invocations);
            Assert.AreEqual(2, handler.RequestBodies.Count);

            JsonElement[] messages = GetMessages(handler.RequestBodies[1]);
            AssertRoles(messages, "user", "assistant", "tool");
            AssertValidAndPaired(messages, 1);

            FunctionCallContent call = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
            Assert.AreEqual(ReplyId, call.CallId);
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
                .Select(id => (AIContent)CreateCall(id, "Paris"))
                .ToList()),
            new ChatMessage(ChatRole.Tool, ids
                .Select((id, index) => (AIContent)new FunctionResultContent(id, $"result {index}"))
                .ToList())
        ];

        private static FunctionCallContent CreateCall(string id, string city) =>
            new(id, "get_weather", new Dictionary<string, object?> { ["city"] = city });

        private static string CreateReply(string message) =>
            @"{ ""id"": ""test123"", ""choices"": [{ ""index"": 0, ""message"": { ""role"": ""assistant"", " + message + @" }, ""finish_reason"": ""stop"" }] }";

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
            CapturingHandler handler = new(CreateReply(@"""content"": ""Hi"""));
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

            await client.GetResponseAsync(messages, new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                RawRepresentationFactory = _ => rawRequest
            });

            return GetMessages(handler.RequestBodies.Single());
        }

        private static JsonElement[] GetMessages(string requestBody)
        {
            using JsonDocument document = JsonDocument.Parse(requestBody);
            return document.RootElement.Clone().GetProperty("messages").EnumerateArray().ToArray();
        }

        private sealed class CapturingHandler(params string[] replies) : HttpMessageHandler
        {
            public List<string> RequestBodies { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(replies[RequestBodies.Count - 1], Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
