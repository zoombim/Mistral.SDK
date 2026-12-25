using System.IO.Pipelines;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using Mistral.SDK.DTOs.Conversations;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class WebSearchTests
    {
        private const string Usage = @"""usage"":{""prompt_tokens"":188,""completion_tokens"":55,""total_tokens"":7355,""connector_tokens"":7112,""connectors"":{""web_search"":1}}";

        private const string Source = @"{""type"":""tool_reference"",""tool"":""web_search"",""title"":""Euro winners"",""url"":""https://example.com/euro"",""description"":""All winners""}";

        private const string SearchResult = @"""info"":{""result"":""{\""a1\"": {\""url\"": \""https://example.com/euro\"", \""title\"": \""Euro winners\""}, \""b2\"": {\""url\"": \""https://example.com/news\"", \""title\"": null}}""}";

        private static readonly string Answer = ToResponse(
            @"{""type"":""tool.execution"",""id"":""tool_exec_1"",""name"":""web_search"",""arguments"":""{\""query\"":\""euro 2024 winner\""}""," + SearchResult + "}",
            @"{""type"":""message.output"",""id"":""msg_1"",""model"":""mistral-small-2603"",""content"":[{""type"":""text"",""text"":""Spain won""}," + Source + "," + Source + @",{""type"":""text"",""text"":"".""}]}");

        private static readonly string StreamedAnswer = ToEventStream(
            @"{""type"":""tool.execution.started"",""output_index"":0,""id"":""tool_exec_1"",""name"":""web_search"",""arguments"":""{\""""}",
            @"{""type"":""tool.execution.delta"",""output_index"":0,""id"":""tool_exec_1"",""name"":""web_search"",""arguments"":""query\"":\""euro 2024 ""}",
            @"{""type"":""tool.execution.delta"",""output_index"":0,""id"":""tool_exec_1"",""name"":""web_search"",""arguments"":""winner\""}""}",
            @"{""type"":""tool.execution.done"",""output_index"":0,""id"":""tool_exec_1"",""name"":""web_search""," + SearchResult + "}",
            @"{""type"":""message.output.delta"",""output_index"":1,""id"":""msg_1"",""model"":""mistral-small-2603"",""content"":""Spain""}",
            @"{""type"":""message.output.delta"",""output_index"":1,""id"":""msg_1"",""model"":""mistral-small-2603"",""content"":"" won""}",
            @"{""type"":""message.output.delta"",""output_index"":1,""id"":""msg_1"",""model"":""mistral-small-2603"",""content"":" + Source + "}",
            @"{""type"":""message.output.delta"",""output_index"":1,""id"":""msg_1"",""model"":""mistral-small-2603"",""content"":" + Source + "}",
            @"{""type"":""message.output.delta"",""output_index"":1,""id"":""msg_1"",""model"":""mistral-small-2603"",""content"":{""type"":""text"",""text"":"".""}}");

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestRequestWithoutWebSearchUsesCompletions(bool streaming)
        {
            FakeHandler handler = new(streaming
                ? "data: {\"id\":\"test123\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hi\"},\"finish_reason\":\"stop\"}]}\n\n"
                : @"{""id"":""test123"",""choices"":[{""index"":0,""message"":{""role"":""assistant"",""content"":""Hi""},""finish_reason"":""stop""}]}");

            await GetResponse(handler, streaming, new ChatOptions { ModelId = ModelDefinitions.MistralSmall, Tools = [GetPersonAge()] });

            Assert.AreEqual("https://api.mistral.ai/v1/chat/completions", handler.Urls.Single());
            Assert.IsTrue(handler.Bodies.Single().TryGetProperty("messages", out _));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestRequestWithWebSearchUsesConversations(bool streaming)
        {
            FakeHandler handler = new(streaming ? StreamedAnswer : Answer);

            await GetResponse(handler, streaming, new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                Instructions = "Answer in one sentence.",
                Temperature = 0.5f,
                TopP = 0.75f,
                MaxOutputTokens = 500,
                Seed = 32,
                StopSequences = ["END"],
                PresencePenalty = 0.25f,
                FrequencyPenalty = 0.5f,
                ResponseFormat = ChatResponseFormat.Json,
                RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = "high" },
                Tools = [new HostedWebSearchTool()]
            });

            Assert.AreEqual("https://api.mistral.ai/v1/conversations", handler.Urls.Single());
            Assert.AreEqual(Normalize(@"{
                ""model"": ""mistral-small-latest"",
                ""instructions"": ""Answer in one sentence."",
                ""inputs"": [{ ""type"": ""message.input"", ""role"": ""user"", ""content"": ""Who won Euro 2024?"" }],
                ""tools"": [{ ""type"": ""web_search"" }],
                ""completion_args"": {
                    ""temperature"": 0.5,
                    ""top_p"": 0.75,
                    ""max_tokens"": 500,
                    ""random_seed"": 32,
                    ""stop"": [""END""],
                    ""presence_penalty"": 0.25,
                    ""frequency_penalty"": 0.5,
                    ""response_format"": { ""type"": ""json_object"" },
                    ""tool_choice"": ""auto"",
                    ""reasoning_effort"": ""high""
                },
                ""stream"": " + (streaming ? "true" : "false") + @",
                ""store"": false
            }"), handler.Bodies.Single().GetRawText());
        }

        [TestMethod]
        public async Task TestFullHistoryIsSent()
        {
            FakeHandler handler = new(Answer);
            IChatClient client = CreateClient(handler);

            await client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, "Answer in one sentence."),
                    new ChatMessage(ChatRole.User, "Hi"),
                    new ChatMessage(ChatRole.Assistant, [new WebSearchToolCallContent("tool_exec_1"), new TextContent("Hello"), new WebSearchToolResultContent("tool_exec_1")]),
                    new ChatMessage(ChatRole.User, [new TextContent("How old is she?"), new UriContent("https://example.com/alice.png", "image/png")]),
                    new ChatMessage(ChatRole.Assistant,
                    [
                        new TextReasoningContent("This is Alice."),
                        new FunctionCallContent("abcdefghi", "GetPersonAge", new Dictionary<string, object?> { ["personName"] = "Alice" })
                    ]),
                    new ChatMessage(ChatRole.Tool, [new FunctionResultContent("abcdefghi", 47)])
                ],
                new ChatOptions { ModelId = ModelDefinitions.MistralSmall, Tools = [new HostedWebSearchTool(), GetPersonAge()] });

            JsonElement body = handler.Bodies.Single();
            Assert.AreEqual("Answer in one sentence.", body.GetProperty("instructions").GetString());
            Assert.AreEqual(Normalize(@"[
                { ""type"": ""message.input"", ""role"": ""user"", ""content"": ""Hi"" },
                { ""type"": ""message.input"", ""role"": ""assistant"", ""content"": ""Hello"" },
                { ""type"": ""message.input"", ""role"": ""user"", ""content"": [
                    { ""type"": ""text"", ""text"": ""How old is she?"" },
                    { ""type"": ""image_url"", ""image_url"": ""https://example.com/alice.png"" }] },
                { ""type"": ""message.input"", ""role"": ""assistant"", ""content"": [
                    { ""type"": ""thinking"", ""thinking"": [{ ""type"": ""text"", ""text"": ""This is Alice."" }] }] },
                { ""type"": ""function.call"", ""tool_call_id"": ""abcdefghi"", ""name"": ""GetPersonAge"", ""arguments"": { ""personName"": ""Alice"" } },
                { ""type"": ""function.result"", ""tool_call_id"": ""abcdefghi"", ""result"": ""47"" }
            ]"), body.GetProperty("inputs").GetRawText());

            JsonElement[] tools = body.GetProperty("tools").EnumerateArray().ToArray();
            Assert.AreEqual(2, tools.Length);
            CollectionAssert.AreEquivalent(new[] { "type", "function" }, tools[1].EnumerateObject().Select(p => p.Name).ToArray());
            CollectionAssert.AreEquivalent(
                new[] { "name", "description", "parameters" },
                tools[1].GetProperty("function").EnumerateObject().Select(p => p.Name).ToArray());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestAnswerHasTextSourcesAndUsage(bool streaming)
        {
            ChatResponse response = await GetResponse(new FakeHandler(streaming ? StreamedAnswer : Answer), streaming, WebSearchOptions());

            Assert.AreEqual("Spain won.", response.Text);
            Assert.AreEqual("mistral-small-2603", response.ModelId);
            Assert.AreEqual("conv_1", response.ResponseId);
            Assert.IsNull(response.ConversationId);
            Assert.AreEqual(ChatFinishReason.Stop, response.FinishReason);

            IList<AIContent> contents = response.Messages.Single().Contents;
            WebSearchToolCallContent search = contents.OfType<WebSearchToolCallContent>().Single();
            Assert.AreEqual("euro 2024 winner", search.Queries!.Single());

            WebSearchToolResultContent result = contents.OfType<WebSearchToolResultContent>().Single();
            Assert.AreEqual(search.CallId, result.CallId);
            UriContent[] pages = result.Outputs!.Cast<UriContent>().ToArray();
            CollectionAssert.AreEqual(new[] { "https://example.com/euro", "https://example.com/news" }, pages.Select(p => p.Uri.AbsoluteUri).ToArray());
            Assert.AreEqual("a1", pages[0].AdditionalProperties!["id"]);
            Assert.AreEqual("Euro winners", pages[0].AdditionalProperties!["title"]);
            Assert.IsNull(pages[1].AdditionalProperties!["title"]);

            CitationAnnotation[] citations = contents.SelectMany(c => c.Annotations ?? []).Cast<CitationAnnotation>().ToArray();
            Assert.AreEqual(2, citations.Length);
            Assert.AreEqual("Euro winners", citations[0].Title);
            Assert.AreEqual("https://example.com/euro", citations[0].Url!.AbsoluteUri);
            Assert.AreEqual("All winners", citations[0].Snippet);
            Assert.AreEqual("web_search", citations[0].ToolName);

            Assert.AreEqual(188, response.Usage!.InputTokenCount);
            Assert.AreEqual(55, response.Usage.OutputTokenCount);
            Assert.AreEqual(7355, response.Usage.TotalTokenCount);
            Assert.AreEqual(7112, response.Usage.AdditionalCounts!["connector_tokens"]);
            Assert.AreEqual(1, response.Usage.AdditionalCounts["web_search"]);
        }

        [TestMethod]
        public async Task TestCitationsAreLinkedToTheTextBeforeThem()
        {
            ChatResponse response = await GetResponse(new FakeHandler(Answer), streaming: false, WebSearchOptions());

            TextContent[] texts = response.Messages.Single().Contents.OfType<TextContent>().ToArray();
            Assert.AreEqual("Spain won", texts[0].Text);
            Assert.AreEqual(2, texts[0].Annotations!.Count);
            Assert.IsNull(texts[1].Annotations);
            Assert.IsInstanceOfType<ConversationResponse>(response.RawRepresentation);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestThinkingIsReturned(bool streaming)
        {
            const string content = @"[{""type"":""thinking"",""thinking"":[{""type"":""text"",""text"":""Let me think.""}]},{""type"":""text"",""text"":""Spain""}]";
            FakeHandler handler = new(streaming
                ? ToEventStream(@"{""type"":""message.output.delta"",""output_index"":0,""id"":""msg_1"",""content"":" + content + "}")
                : ToResponse(@"{""type"":""message.output"",""id"":""msg_1"",""content"":" + content + "}"));

            ChatResponse response = await GetResponse(handler, streaming, WebSearchOptions());

            IList<AIContent> contents = response.Messages.Single().Contents;
            Assert.AreEqual("Let me think.", contents.OfType<TextReasoningContent>().Single().Text);
            Assert.AreEqual("Spain", response.Text);
        }

        [TestMethod]
        public async Task TestTextIsStreamedPieceByPiece()
        {
            Pipe pipe = new();
            IChatClient client = CreateClient(new FakeHandler(new StreamContent(pipe.Reader.AsStream())));
            await using IAsyncEnumerator<ChatResponseUpdate> updates = client.GetStreamingResponseAsync("Who won Euro 2024?", WebSearchOptions()).GetAsyncEnumerator();

            foreach (string text in new[] { "Spain", " won" })
            {
                // The next piece is only written after the previous one was returned.
                await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(ToEvent(@"{""type"":""message.output.delta"",""output_index"":0,""id"":""msg_1"",""content"":""" + text + @"""}")));
                Assert.IsTrue(await updates.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.AreEqual(text, updates.Current.Text);
                Assert.IsNull(updates.Current.FinishReason);
            }
        }

        [TestMethod]
        public async Task TestStreamedFunctionArgumentsAreJoined()
        {
            // The second call has a piece that starts with everything before it, so pieces can't be told apart by comparing them.
            FakeHandler handler = new(ToEventStream(
                ToFunctionCallDelta(0, "aaaaaaaaa", @"{\""personName\"": "),
                ToFunctionCallDelta(1, "bbbbbbbbb", @"{\""a\"":"),
                ToFunctionCallDelta(0, "aaaaaaaaa", @"\""Alice\""}"),
                ToFunctionCallDelta(1, "bbbbbbbbb", @"{\""a\"":1}}")));
            IChatClient client = CreateClient(handler);

            List<ChatResponseUpdate> updates = await client.GetStreamingResponseAsync("How old is Alice?", WebSearchOptions()).ToListAsync();

            FunctionCallContent[] calls = updates.Single().Contents.OfType<FunctionCallContent>().ToArray();
            Assert.AreEqual(2, calls.Length);
            Assert.AreEqual("aaaaaaaaa", calls[0].CallId);
            Assert.AreEqual("GetPersonAge", calls[0].Name);
            Assert.AreEqual("Alice", calls[0].Arguments!["personName"]!.ToString());
            Assert.AreEqual("bbbbbbbbb", calls[1].CallId);
            Assert.AreEqual(@"{""a"":1}", calls[1].Arguments!["a"]!.ToString());
            Assert.AreEqual(ChatFinishReason.ToolCalls, updates.Single().FinishReason);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestFunctionResultIsSentBack(bool streaming)
        {
            FakeHandler handler = streaming
                ? new FakeHandler(
                    ToEventStream(ToFunctionCallDelta(0, "abcdefghi", @"{\""personName\"":"), ToFunctionCallDelta(0, "abcdefghi", @"\""Alice\""}")),
                    ToEventStream(@"{""type"":""message.output.delta"",""output_index"":0,""id"":""msg_1"",""content"":""47""}"))
                : new FakeHandler(
                    ToResponse(@"{""type"":""function.call"",""id"":""fc_1"",""tool_call_id"":""abcdefghi"",""name"":""GetPersonAge"",""arguments"":""{\""personName\"":\""Alice\""}""}"),
                    ToResponse(@"{""type"":""message.output"",""id"":""msg_1"",""content"":""47""}"));
            IChatClient client = CreateClient(handler).AsBuilder().UseFunctionInvocation().Build();
            ChatOptions options = WebSearchOptions();
            options.Tools!.Add(GetPersonAge());

            ChatResponse response = await GetResponse(client, streaming, options, [new ChatMessage(ChatRole.User, "How old is Alice?")]);

            Assert.AreEqual("47", response.Text);
            Assert.AreEqual(2, handler.Urls.Count(u => u == "https://api.mistral.ai/v1/conversations"));
            Assert.AreEqual(Normalize(@"[
                { ""type"": ""message.input"", ""role"": ""user"", ""content"": ""How old is Alice?"" },
                { ""type"": ""function.call"", ""tool_call_id"": ""abcdefghi"", ""name"": ""GetPersonAge"", ""arguments"": { ""personName"": ""Alice"" } },
                { ""type"": ""function.result"", ""tool_call_id"": ""abcdefghi"", ""result"": ""47"" }
            ]"), handler.Bodies[1].GetProperty("inputs").GetRawText());
            Assert.AreEqual(2, response.Usage!.AdditionalCounts!["web_search"]);
        }

        [TestMethod]
        [DataRow(@"""info"":null")]
        [DataRow(@"""info"":{""result"":""no json""}")]
        [DataRow(@"""info"":{""result"":[]}")]
        [DataRow(@"""arguments"":""{\""""")]
        public async Task TestUnknownSearchFormatIsIgnored(string property)
        {
            FakeHandler handler = new(ToResponse(
                @"{""type"":""tool.execution"",""id"":""tool_exec_1"",""name"":""web_search""," + property + "}",
                @"{""type"":""message.output"",""id"":""msg_1"",""content"":""Spain""}"));

            ChatResponse response = await GetResponse(handler, streaming: false, WebSearchOptions());

            Assert.AreEqual("Spain", response.Text);
            Assert.AreEqual(0, response.Messages.Single().Contents.OfType<WebSearchToolResultContent>().Single().Outputs!.Count);
        }

        [TestMethod]
        public async Task TestFunctionArgumentsCanBeAnObject()
        {
            FakeHandler handler = new(ToResponse(
                @"{""type"":""function.call"",""id"":""fc_1"",""tool_call_id"":""abcdefghi"",""name"":""GetPersonAge"",""arguments"":{""personName"":""Alice""}}"));

            ChatResponse response = await GetResponse(handler, streaming: false, WebSearchOptions());

            FunctionCallContent call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
            Assert.AreEqual("Alice", call.Arguments!["personName"]!.ToString());
            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
        }

        [TestMethod]
        public async Task TestErrorInStreamIsThrown()
        {
            FakeHandler handler = new(
                ToEvent(@"{""type"":""message.output.delta"",""output_index"":0,""id"":""msg_1"",""content"":""Spain""}") +
                ToEvent(@"{""type"":""conversation.response.error"",""message"":""Search is down"",""code"":3000}"));

            HttpRequestException exception = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => GetResponse(handler, streaming: true, WebSearchOptions()));

            StringAssert.Contains(exception.Message, "Search is down");
            StringAssert.Contains(exception.Message, "3000");
        }

        [TestMethod]
        public async Task TestIncompleteStreamIsThrown()
        {
            FakeHandler handler = new(ToEvent(ToFunctionCallDelta(0, "abcdefghi", @"{\""personName\"":")));

            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => GetResponse(handler, streaming: true, WebSearchOptions()));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestRejectedRequestIsThrown(bool streaming)
        {
            FakeHandler handler = new(@"{""detail"":""Extra inputs are not permitted""}") { StatusCode = HttpStatusCode.UnprocessableEntity };

            HttpRequestException exception = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => GetResponse(handler, streaming, WebSearchOptions()));

            StringAssert.Contains(exception.Message, "Extra inputs are not permitted");
        }

        [TestMethod]
        [DataRow("auto")]
        [DataRow("none")]
        public async Task TestToolModeIsSent(string expected)
        {
            FakeHandler handler = new(Answer);
            ChatOptions options = WebSearchOptions();
            options.ToolMode = expected == "none" ? ChatToolMode.None : ChatToolMode.Auto;

            await GetResponse(handler, streaming: false, options);

            Assert.AreEqual(expected, handler.Bodies.Single().GetProperty("completion_args").GetProperty("tool_choice").GetString());
        }

        [TestMethod]
        public async Task TestNotSupportedOptionsAreThrown()
        {
            Dictionary<string, Action<ChatOptions>> changes = new()
            {
                ["ConversationId"] = options => options.ConversationId = "conv_1",
                ["TopK"] = options => options.TopK = 10,
                ["AllowMultipleToolCalls"] = options => options.AllowMultipleToolCalls = false,
                ["SafePrompt"] = options => options.RawRepresentationFactory = _ => new ChatCompletionRequest { SafePrompt = true, ParallelToolCalls = true },
                ["RequiredChatToolMode"] = options => options.ToolMode = ChatToolMode.RequireAny,
                ["code_interpreter"] = options => options.Tools!.Add(new HostedCodeInterpreterTool()),
                ["AdditionalProperties"] = options => options.Tools = [new HostedWebSearchTool(new Dictionary<string, object?> { ["include"] = "example.com" })]
            };

            foreach (KeyValuePair<string, Action<ChatOptions>> change in changes)
            {
                foreach (bool streaming in new[] { false, true })
                {
                    FakeHandler handler = new(Answer);
                    ChatOptions options = WebSearchOptions();
                    change.Value(options);

                    NotSupportedException exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => GetResponse(handler, streaming, options));

                    StringAssert.Contains(exception.Message, change.Key);
                    Assert.AreEqual(0, handler.Urls.Count);
                }
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestMistralSearchesTheWeb(bool streaming)
        {
            ChatResponse response = await GetResponse(new MistralClient().Completions, streaming, new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                Instructions = "Always search the web before you answer. Answer in one sentence and cite your source.",
                Tools = [new HostedWebSearchTool()],
                // Mistral rejects settings that it does not know, so this also checks the names of all settings.
                Temperature = 0.3f,
                TopP = 0.9f,
                MaxOutputTokens = 1000,
                Seed = 42,
                StopSequences = ["###"],
                PresencePenalty = 0.1f,
                FrequencyPenalty = 0.1f
            });

            StringAssert.Contains(response.Text, "Spain");
            IList<AIContent> contents = response.Messages.Single().Contents;
            Assert.IsTrue(contents.OfType<WebSearchToolCallContent>().Any());
            Assert.IsTrue(contents.OfType<WebSearchToolResultContent>().SelectMany(r => r.Outputs!).Any());
            Assert.IsTrue(response.Usage!.AdditionalCounts!["web_search"] > 0);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestMistralCallsFunctionNextToWebSearch(bool streaming)
        {
            IChatClient client = new MistralClient().Completions.AsBuilder().UseFunctionInvocation().Build();
            ChatOptions options = new()
            {
                ModelId = ModelDefinitions.MistralSmall,
                Tools = [new HostedWebSearchTool(), GetPersonAge()]
            };

            ChatResponse response = await GetResponse(client, streaming, options,
            [
                new ChatMessage(ChatRole.User, "First search the web who won Euro 2024. Then get the age of my colleague Alice with the function. Then answer both.")
            ]);

            StringAssert.Contains(response.Text, "Spain");
            StringAssert.Contains(response.Text, "47");
        }

        private static AIFunction GetPersonAge() =>
            AIFunctionFactory.Create((string personName) => 47, "GetPersonAge", "Gets the age of the person whose name is specified.");

        private static ChatOptions WebSearchOptions() => new() { ModelId = ModelDefinitions.MistralSmall, Tools = [new HostedWebSearchTool()] };

        private static IChatClient CreateClient(HttpMessageHandler handler) =>
            new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

        private static Task<ChatResponse> GetResponse(FakeHandler handler, bool streaming, ChatOptions options) =>
            GetResponse(CreateClient(handler), streaming, options);

        private static Task<ChatResponse> GetResponse(IChatClient client, bool streaming, ChatOptions options) =>
            GetResponse(client, streaming, options, [new ChatMessage(ChatRole.User, "Who won Euro 2024?")]);

        private static Task<ChatResponse> GetResponse(IChatClient client, bool streaming, ChatOptions options, List<ChatMessage> messages) => streaming
            ? client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync()
            : client.GetResponseAsync(messages, options);

        private static string Normalize(string json) => JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(json));

        private static string ToResponse(params string[] outputs) =>
            @"{""object"":""conversation.response"",""conversation_id"":""conv_1"",""outputs"":[" + string.Join(",", outputs) + "]," + Usage + "}";

        /// <summary>
        /// A complete stream: the start, the given events and the end.
        /// </summary>
        private static string ToEventStream(params string[] events) => string.Concat(events
            .Prepend(@"{""type"":""conversation.response.started"",""conversation_id"":""conv_1""}")
            .Append(@"{""type"":""conversation.response.done""," + Usage + "}")
            .Select(ToEvent));

        private static string ToEvent(string data) =>
            "event: " + JsonSerializer.Deserialize<JsonElement>(data).GetProperty("type").GetString() + "\ndata: " + data + "\n\n";

        private static string ToFunctionCallDelta(int index, string callId, string arguments) =>
            @"{""type"":""function.call.delta"",""output_index"":" + index + @",""id"":""fc_" + index + @""",""name"":""GetPersonAge"",""tool_call_id"":""" + callId + @""",""arguments"":""" + arguments + @"""}";

        /// <summary>
        /// Records the requests and returns canned responses in order, so no API key or network is needed.
        /// </summary>
        private sealed class FakeHandler(params HttpContent[] responses) : HttpMessageHandler
        {
            private readonly Queue<HttpContent> responses = new(responses);

            public FakeHandler(params string[] responses) : this(responses.Select(r => new StringContent(r)).ToArray<HttpContent>()) { }

            public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;

            public List<string> Urls { get; } = [];

            public List<JsonElement> Bodies { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Urls.Add(request.RequestUri!.AbsoluteUri);
                Bodies.Add(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancellationToken)));

                return new HttpResponseMessage(StatusCode) { Content = this.responses.Dequeue() };
            }
        }
    }
}
