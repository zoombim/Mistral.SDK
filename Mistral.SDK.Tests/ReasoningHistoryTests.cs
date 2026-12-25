using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class ReasoningHistoryTests
    {
        private const string Thinking = "I need the age, so I call the tool.";

        [TestMethod]
        public async Task TestThinkingIsSentBackWithToolCall()
        {
            JsonElement[] messages = await GetSentMessages(
                new ChatMessage(ChatRole.User, "How old is Alice?"),
                new ChatMessage(ChatRole.Assistant,
                [
                    new TextReasoningContent(Thinking),
                    new FunctionCallContent("abcdefghi", "GetPersonAge", new Dictionary<string, object?> { ["personName"] = "Alice" })
                ]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("abcdefghi", 47)]));

            Assert.AreEqual(3, messages.Length);
            Assert.AreEqual(1, messages[1].GetProperty("tool_calls").GetArrayLength());
            AssertIsThinking(messages[1].GetProperty("content").EnumerateArray().Single());
        }

        [TestMethod]
        public async Task TestThinkingIsSentBackWithTextAndToolCall()
        {
            JsonElement[] messages = await GetSentMessages(
                new ChatMessage(ChatRole.User, "How old is Alice?"),
                new ChatMessage(ChatRole.Assistant,
                [
                    new TextReasoningContent(Thinking),
                    new TextContent("Let me look that up."),
                    new FunctionCallContent("abcdefghi", "GetPersonAge", new Dictionary<string, object?> { ["personName"] = "Alice" })
                ]),
                new ChatMessage(ChatRole.Tool, [new FunctionResultContent("abcdefghi", 47)]));

            JsonElement[] content = messages[1].GetProperty("content").EnumerateArray().ToArray();
            Assert.AreEqual(2, content.Length);
            AssertIsThinking(content[0]);
            Assert.AreEqual("text", content[1].GetProperty("type").GetString());
            Assert.AreEqual("Let me look that up.", content[1].GetProperty("text").GetString());
        }

        [TestMethod]
        public async Task TestStreamedThinkingIsSentBackAfterFunctionInvocation()
        {
            CapturingHandler handler = new(
                ToEventStream(
                    @"{ ""content"": [{ ""type"": ""thinking"", ""thinking"": [{ ""type"": ""text"", ""text"": ""I need the age, "" }] }] }",
                    @"{ ""content"": [{ ""type"": ""thinking"", ""thinking"": [{ ""type"": ""text"", ""text"": ""so I call the tool."" }] }] }",
                    @"{ ""content"": """", ""tool_calls"": [{ ""id"": ""abcdefghi"", ""function"": { ""name"": ""GetPersonAge"", ""arguments"": ""{\""personName\"": \""Alice\""}"" } }] }"),
                ToEventStream(@"{ ""content"": ""47"" }"));
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions
                .AsBuilder()
                .UseFunctionInvocation()
                .Build();

            ChatResponse response = await client.GetStreamingResponseAsync("How old is Alice?", new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                Tools = [AIFunctionFactory.Create((string personName) => 47, "GetPersonAge")]
            }).ToChatResponseAsync();

            Assert.AreEqual("47", response.Text);
            JsonElement[] messages = GetMessages(handler.RequestBody);
            Assert.AreEqual(3, messages.Length);
            Assert.AreEqual(1, messages[1].GetProperty("tool_calls").GetArrayLength());
            AssertIsThinking(messages[1].GetProperty("content").EnumerateArray().Single());
        }

        [TestMethod]
        public async Task TestThinkingOfEarlierTurnsIsLeftOut()
        {
            JsonElement[] messages = await GetSentMessages(
                new ChatMessage(ChatRole.User, "How old is Alice?"),
                new ChatMessage(ChatRole.Assistant, [new TextReasoningContent(Thinking), new TextContent("47")]),
                new ChatMessage(ChatRole.User, "And Bob?"));

            Assert.AreEqual(3, messages.Length);
            Assert.AreEqual("47", messages[1].GetProperty("content").GetString());
        }

        [TestMethod]
        public async Task TestMessageWithOnlyThinkingIsSkipped()
        {
            JsonElement[] messages = await GetSentMessages(
                new ChatMessage(ChatRole.User, "How old is Alice?"),
                new ChatMessage(ChatRole.Assistant, [new TextReasoningContent(Thinking)]));

            Assert.AreEqual("user", messages.Single().GetProperty("role").GetString());
        }

        /// <summary>
        /// Without its thinking in the history, the model starts over after each tool result and repeats the tool calls.
        /// </summary>
        [TestMethod]
        public async Task TestMistralAnswersAfterChainedToolCalls()
        {
            IChatClient client = new MistralClient().Completions
                .AsBuilder()
                .UseFunctionInvocation(configure: invocation => invocation.MaximumIterationsPerRequest = 5)
                .Build();

            ChatResponse response = await client.GetResponseAsync("How old is Alice?", new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                MaxOutputTokens = 4096,
                RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = "high" },
                Tools =
                [
                    AIFunctionFactory.Create((string personName) => "P-8315", "GetPersonId", "Gets the ID of the person whose name is specified."),
                    AIFunctionFactory.Create((string personId) => "47", "GetPersonAge", "Gets the age of the person whose ID is specified.")
                ]
            });

            StringAssert.Contains(response.Text, "47");
        }

        /// <summary>
        /// The model of a conversation can change, and models without reasoning reject requests with thinking.
        /// </summary>
        [TestMethod]
        [DataRow(ModelDefinitions.MistralSmall)]
        [DataRow(ModelDefinitions.MistralLarge)]
        [DataRow("ministral-8b-latest")]
        public async Task TestMistralContinuesConversationOfReasoningModel(string model)
        {
            IChatClient client = new MistralClient().Completions;

            ChatResponse response = await client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.User, "Alice is 47 years old. Reply with OK."),
                    new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("The user wants me to reply with OK."), new TextContent("OK")]),
                    new ChatMessage(ChatRole.User, "How old is Alice?")
                ],
                new ChatOptions { ModelId = model, MaxOutputTokens = 2048 });

            StringAssert.Contains(response.Text, "47");
        }

        private static void AssertIsThinking(JsonElement chunk)
        {
            Assert.AreEqual("thinking", chunk.GetProperty("type").GetString());
            JsonElement part = chunk.GetProperty("thinking").EnumerateArray().Single();
            Assert.AreEqual("text", part.GetProperty("type").GetString());
            Assert.AreEqual(Thinking, part.GetProperty("text").GetString());
        }

        private static async Task<JsonElement[]> GetSentMessages(params ChatMessage[] messages)
        {
            CapturingHandler handler = new(@"{
                ""id"": ""test123"",
                ""model"": ""mistral-small-latest"",
                ""choices"": [
                    {
                        ""index"": 0,
                        ""message"": { ""role"": ""assistant"", ""content"": ""Hi"" },
                        ""finish_reason"": ""stop""
                    }
                ]
            }");
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

            await client.GetResponseAsync(messages, new ChatOptions { ModelId = ModelDefinitions.MistralSmall });

            return GetMessages(handler.RequestBody);
        }

        private static JsonElement[] GetMessages(string requestBody)
        {
            using JsonDocument document = JsonDocument.Parse(requestBody);
            return document.RootElement.Clone().GetProperty("messages").EnumerateArray().ToArray();
        }

        private static string ToEventStream(params string[] deltas)
        {
            IEnumerable<string> events = deltas.Select(delta =>
                @"data: {""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0,""delta"":" + delta + @",""finish_reason"":null}]}");

            return string.Join("\n\n", events.Append("data: [DONE]")) + "\n\n";
        }

        /// <summary>
        /// Records the last request body and returns canned responses in order, so no API key or network is needed.
        /// </summary>
        private sealed class CapturingHandler(params string[] responses) : HttpMessageHandler
        {
            private readonly Queue<string> responses = new(responses);

            public string RequestBody { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(this.responses.Dequeue(), Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
