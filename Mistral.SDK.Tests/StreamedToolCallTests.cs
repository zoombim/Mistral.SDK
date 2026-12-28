using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for tool calls that a model streams whole or split over several chunks.
    /// </summary>
    [TestClass]
    public class StreamedToolCallTests
    {
        private const string Weather = "get_weather";
        private const string Time = "get_time";

        [TestMethod]
        public async Task WholeCallInOneChunk()
        {
            await AssertCalls(
                [Chunk("tool_calls", Call("callparis", Weather, @"{""city"":""Paris""}", index: 0))],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(0, 0)] // different ids are different calls, even with the same index
        [DataRow(null, null)]
        public async Task TwoWholeCallsInOneChunk(int? firstIndex, int? secondIndex)
        {
            await AssertCalls(
                [Chunk("tool_calls",
                    Call("callparis", Weather, @"{""city"":""Paris""}", firstIndex),
                    Call("callrome1", Weather, @"{""city"":""Rome""}", secondIndex))],
                ("callparis", Weather, "Paris"), ("callrome1", Weather, "Rome"));
        }

        [TestMethod]
        [DataRow(null, 0)]
        [DataRow("", 0)]
        [DataRow(" ", 0)]
        [DataRow("null", 0)]
        [DataRow("callparis", 0)]
        [DataRow(null, null)]
        [DataRow("", null)]
        [DataRow(" ", null)]
        [DataRow("null", null)]
        [DataRow("callparis", null)]
        [DataRow(null, 0, "")] // GLM sends an empty name in later fragments
        [DataRow(null, null, "")]
        public async Task CallSplitInTwo(string? laterId, int? index, string? laterName = null)
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"": """, index)),
                    Chunk(null, Call(laterId, laterName, @"Paris""}", index)),
                    Chunk("tool_calls")
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        [DataRow(0, null)]
        [DataRow(null, null)]
        [DataRow(0, "")]
        [DataRow(null, "")]
        public async Task CallSplitInManyPieces(int? index, string? laterName)
        {
            const string Arguments = @"{ ""city"": ""Paris"" }";

            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, "", index)),
                    .. Arguments.Take(Arguments.Length - 1).Select(c => Chunk(null, Call(null, laterName, c.ToString(), index))),
                    Chunk("tool_calls", Call(null, laterName, "}", index))
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(0, 0)]
        [DataRow(null, null)]
        public async Task TwoSplitCallsOneAfterTheOther(int? firstIndex, int? secondIndex)
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"":", firstIndex)),
                    Chunk(null, Call(null, null, @"""Paris""}", firstIndex)),
                    Chunk(null, Call("callrome1", Time, @"{""city"":", secondIndex)),
                    Chunk(null, Call(null, null, @"""Rome""}", secondIndex)),
                    Chunk("tool_calls")
                ],
                ("callparis", Weather, "Paris"), ("callrome1", Time, "Rome"));
        }

        [TestMethod]
        public async Task TwoSplitCallsMixedAreMatchedByIndex()
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"":", 0), Call("callrome1", Time, @"{""city"":", 1)),
                    Chunk(null, Call(null, null, @"""Ro", 1)),
                    Chunk(null, Call(null, null, @"""Pa", 0)),
                    Chunk(null, Call(null, null, @"ris""}", 0), Call(null, null, @"me""}", 1)),
                    Chunk("tool_calls")
                ],
                ("callparis", Weather, "Paris"), ("callrome1", Time, "Rome"));
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow(0)] // the id is more reliable than the index
        public async Task TwoSplitCallsMixedAreMatchedById(int? index)
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"":", index), Call("callrome1", Time, @"{""city"":", index)),
                    Chunk(null, Call("callparis", null, @"""Paris""}", index)),
                    Chunk(null, Call("callrome1", null, @"""Rome""}", index)),
                    Chunk("tool_calls")
                ],
                ("callparis", Weather, "Paris"), ("callrome1", Time, "Rome"));
        }

        [TestMethod]
        [DataRow(null, 0)]
        [DataRow(0, null)]
        public async Task IndexInOnlyOneOfTheFragments(int? firstIndex, int? laterIndex)
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, "", firstIndex)),
                    Chunk("tool_calls", Call(null, null, @"{""city"":""Paris""}", laterIndex))
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        public async Task SameIndexWinsOverLaterCallWithoutIndex()
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"":", 0), Call("callrome1", Time, @"{""city"":""Rome""}")),
                    Chunk("tool_calls", Call(null, null, @"""Paris""}", 0))
                ],
                ("callparis", Weather, "Paris"), ("callrome1", Time, "Rome"));
        }

        [TestMethod]
        public async Task IdAndNameRepeatedInEveryChunk()
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"":", 0)),
                    Chunk("tool_calls", Call("callparis", Weather, @"""Paris""}", 0))
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        public async Task IdAndNameArriveAfterTheFirstFragment()
        {
            await AssertCalls(
                [
                    Chunk(null, Call(null, null, @"{""city"":", 0)),
                    Chunk("tool_calls", Call("callparis", Weather, @"""Paris""}", 0))
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        public async Task ObjectReplacesCollectedArgumentsAndNullAddsNothing()
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""ci", 0)),
                    Chunk(null, Call(null, null, new { city = "Paris" }, 0)),
                    Chunk("tool_calls", @"{ ""index"": 0, ""function"": { ""arguments"": null } }")
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        [DataRow(0, 1)]
        [DataRow(null, null)]
        public async Task CallsWithoutIdGetNewId(int? firstIndex, int? secondIndex)
        {
            List<ChatResponseUpdate> updates = await StreamAsync(
                Chunk(null, Call("null", Weather, @"{""city"":", firstIndex)),
                Chunk(null, Call("null", null, @"""Paris""}", firstIndex)),
                Chunk("tool_calls", Call("", Weather, @"{""city"":""Rome""}", secondIndex)));

            FunctionCallContent[] calls = GetCalls(updates);
            CollectionAssert.AreEqual(new[] { "Paris", "Rome" }, calls.Select(GetCity).ToArray());
            Assert.AreNotEqual(calls[0].CallId, calls[1].CallId);
            foreach (FunctionCallContent call in calls)
                StringAssert.Matches(call.CallId, new("^[a-zA-Z0-9]{9}$"));
        }

        [TestMethod]
        public async Task OtherIdsAreKept()
        {
            await AssertCalls(
                [Chunk("tool_calls", Call("chatcmpl-tool-0123456789", Weather, @"{""city"":""Paris""}"))],
                ("chatcmpl-tool-0123456789", Weather, "Paris"));
        }

        [TestMethod]
        [DataRow(@"{ ""name"": ""get_weather"", ""arguments"": """" }")]
        [DataRow(@"{ ""name"": ""get_weather"", ""arguments"": "" "" }")]
        [DataRow(@"{ ""name"": ""get_weather"", ""arguments"": ""null"" }")]
        [DataRow(@"{ ""name"": ""get_weather"", ""arguments"": ""{}"" }")]
        [DataRow(@"{ ""name"": ""get_weather"", ""arguments"": {} }")]
        [DataRow(@"{ ""name"": ""get_weather"", ""arguments"": null }")]
        [DataRow(@"{ ""name"": ""get_weather"" }")]
        public async Task EmptyArgumentsGiveEmptyDictionary(string function)
        {
            string toolCall = @"{ ""id"": ""callparis"", ""function"": " + function + " }";

            foreach (ChatResponse response in new[]
            {
                (await StreamAsync(Chunk("tool_calls", toolCall))).ToChatResponse(),
                await GetResponseAsync("tool_calls", toolCall)
            })
            {
                FunctionCallContent call = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
                Assert.IsNotNull(call.Arguments);
                Assert.AreEqual(0, call.Arguments.Count);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task CallWithoutArgumentsIsSentBackWithEmptyObject(bool isNull)
        {
            StubHandler handler = new(Completion("stop"));

            await CreateClient(handler).GetResponseAsync(
                [
                    new ChatMessage(ChatRole.User, "What time is it?"),
                    new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("calltime1", Time, isNull ? null : new Dictionary<string, object?>())]),
                    new ChatMessage(ChatRole.Tool, [new FunctionResultContent("calltime1", "12:00")])
                ],
                new ChatOptions { ModelId = ModelDefinitions.MistralSmall });

            JsonElement function = GetMessages(handler.RequestBodies.Single())[1].GetProperty("tool_calls")[0].GetProperty("function");
            Assert.AreEqual("{}", function.GetProperty("arguments").GetRawText());
        }

        [TestMethod]
        [DataRow("length", @"{""city"": ""Ro")]
        [DataRow("model_length", @"{""city"": ""Ro")]
        [DataRow(null, @"{""city"": ""Ro")]
        [DataRow("length", "")]
        [DataRow(null, "")]
        public async Task CutOffCallIsLeftOut(string? finishReason, string arguments)
        {
            await AssertCalls(
                [
                    Chunk(null, Call("callparis", Weather, @"{""city"":""Paris""}", 0)),
                    Chunk(null, Call("callrome1", Weather, arguments, 1)),
                    Chunk(finishReason)
                ],
                ("callparis", Weather, "Paris"));
        }

        [TestMethod]
        public async Task CutOffCallIsLeftOutWithoutStreaming()
        {
            ChatResponse response = await GetResponseAsync("length",
                Call("callparis", Weather, @"{""city"":""Paris""}"),
                Call("callrome1", Weather, @"{""city"": ""Ro"));

            Assert.AreEqual("callparis", response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single().CallId);
        }

        [TestMethod]
        public async Task CutOffCallDoesNotRun()
        {
            int runs = 0;
            StubHandler handler = new(Stream(
                Chunk(null, Call("callparis", Weather, @"{""city"": ""Pa", 0)),
                Chunk("length")));

            await CreateInvokingClient(handler)
                .GetStreamingResponseAsync("How is the weather?", CreateOptions(_ => { runs++; return ""; }))
                .ToChatResponseAsync();

            Assert.AreEqual(0, runs);
            Assert.AreEqual(1, handler.RequestBodies.Count);
        }

        /// <summary>
        /// A reply that is not streamed arrives as a whole, so a missing finish reason does not mean that it was cut off.
        /// </summary>
        [TestMethod]
        public async Task MissingFinishReasonWithoutStreamingIsNotCutOff()
        {
            ChatResponse response = await GetResponseAsync(null, Call("calltime1", Time, ""));
            Assert.AreEqual("calltime1", response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single().CallId);

            await Assert.ThrowsExactlyAsync<JsonException>(() => GetResponseAsync(null, Call("callparis", Weather, @"{""city"": ""Pa")));
        }

        [TestMethod]
        public async Task CallsPendingAtTheEndOfTheStreamAreReturnedInLastUpdate()
        {
            List<ChatResponseUpdate> updates = await StreamAsync(
                TextChunk("Let me look that up."),
                Chunk(null, Call("callparis", Weather, @"{""city"":", 0)),
                Chunk(null, Call(null, null, @"""Paris""}", 0)));

            Assert.AreEqual(4, updates.Count);
            Assert.AreEqual(ChatRole.Assistant, updates[3].Role);
            Assert.AreEqual("Paris", GetCity((FunctionCallContent)updates[3].Contents.Single()));
            Assert.AreEqual(1, GetCalls(updates).Length);

            // It belongs to the same message as the text.
            Assert.AreEqual(2, updates.ToChatResponse().Messages.Single().Contents.Count);
        }

        [TestMethod]
        [DataRow(@"{""city"": ""Paris")]
        [DataRow(@"[""Paris""]")]
        public async Task InvalidArgumentsInCompleteReplyThrow(string arguments)
        {
            int runs = 0;
            ChatOptions options = CreateOptions(_ => { runs++; return ""; });
            string[] toolCalls = [Call("callrome1", Weather, @"{""city"":""Rome""}", 0), Call("callparis", Weather, arguments, 1)];

            IChatClient streaming = CreateInvokingClient(new StubHandler(Stream(Chunk("tool_calls", toolCalls))));
            JsonException streamed = await Assert.ThrowsExactlyAsync<JsonException>(() =>
                streaming.GetStreamingResponseAsync("How is the weather?", options).ToChatResponseAsync());

            IChatClient nonStreaming = CreateInvokingClient(new StubHandler(Completion("tool_calls", toolCalls)));
            JsonException whole = await Assert.ThrowsExactlyAsync<JsonException>(() =>
                nonStreaming.GetResponseAsync("How is the weather?", options));

            StringAssert.Contains(streamed.Message, Weather);
            StringAssert.Contains(streamed.Message, arguments);
            Assert.AreEqual(streamed.Message, whole.Message);
            Assert.AreEqual(0, runs);
        }

        [TestMethod]
        public async Task ErrorShowsFirst2000CharactersOfInvalidArguments()
        {
            string start = @"{""city"": """.PadRight(2000, 'a');

            JsonException exception = await Assert.ThrowsExactlyAsync<JsonException>(() =>
                StreamAsync(Chunk("stop", Call("callparis", Weather, start + "bbb"))));

            StringAssert.Contains(exception.Message, start);
            Assert.IsFalse(exception.Message.Contains("ab"));
        }

        [TestMethod]
        public async Task TextAndThinkingArriveBeforeTheCall()
        {
            List<ChatResponseUpdate> updates = await StreamAsync(
                Chunk(null, @"[{ ""type"": ""thinking"", ""thinking"": [{ ""type"": ""text"", ""text"": ""I need the weather."" }] }]", []),
                TextChunk("Let me "),
                TextChunk("look."),
                Chunk(null, Call("callparis", Weather, @"{""city"":", 0)),
                Chunk(null, @""" One moment.""", [Call(null, null, @"""Paris""}", 0)]),
                Chunk("tool_calls"));

            Assert.AreEqual(6, updates.Count);
            Assert.AreEqual("I need the weather.", ((TextReasoningContent)updates[0].Contents.Single()).Text);
            CollectionAssert.AreEqual(new[] { "Let me ", "look.", "", " One moment.", "" }, updates.Skip(1).Select(u => u.Text).ToArray());
            Assert.AreEqual(0, GetCalls(updates.Take(5)).Length);
            Assert.AreEqual("Paris", GetCity((FunctionCallContent)updates[5].Contents.Single()));
        }

        [TestMethod]
        public async Task CallsWithoutFunctionOrNameAreSkipped()
        {
            string[] toolCalls =
            [
                "null",
                @"{ ""id"": ""nofunctio"" }",
                @"{ ""id"": ""emptyname"", ""function"": { ""name"": """", ""arguments"": ""{"" } }",
                @"{ ""id"": ""noname123"", ""function"": { ""arguments"": ""{}"" } }",
                Call("callparis", Weather, @"{""city"":""Paris""}")
            ];

            await AssertCalls([Chunk("tool_calls", toolCalls)], ("callparis", Weather, "Paris"));

            ChatResponse response = await GetResponseAsync("tool_calls", toolCalls);
            Assert.AreEqual("callparis", response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single().CallId);
        }

        [TestMethod]
        public async Task CallsOfDifferentChoicesAreKeptApart()
        {
            List<ChatResponseUpdate> updates = await StreamAsync(
                Chunk(null, Call("callparis", Weather, @"{""city"":", 0)),
                Chunk(null, Call("callrome1", Weather, @"{""city"":", 0)).Replace(@"""choices"":[{""index"":0", @"""choices"":[{""index"":1"),
                Chunk("tool_calls", Call(null, null, @"""Paris""}", 0)),
                Chunk("tool_calls", Call(null, null, @"""Rome""}", 0)).Replace(@"""choices"":[{""index"":0", @"""choices"":[{""index"":1"));

            Assert.AreEqual("Paris", GetCity((FunctionCallContent)updates[2].Contents.Single()));
            Assert.AreEqual("Rome", GetCity((FunctionCallContent)updates[3].Contents.Single()));
            Assert.AreEqual(2, GetCalls(updates).Length);
        }

        [TestMethod]
        public async Task SplitCallIsInvokedOnceAndSentBack()
        {
            List<string> cities = [];
            StubHandler handler = new(
                Stream(
                    TextChunk("Let me look."),
                    Chunk(null, Call("callparis", Weather, @"{""city"": """, 0)),
                    Chunk(null, Call(null, null, @"Paris""}", 0)),
                    Chunk("tool_calls")),
                Stream(TextChunk("It is sunny."), Chunk("stop")));

            ChatResponse response = await CreateInvokingClient(handler)
                .GetStreamingResponseAsync("How is the weather in Paris?", CreateOptions(city => { cities.Add(city); return "sunny"; }))
                .ToChatResponseAsync();

            CollectionAssert.AreEqual(new[] { "Paris" }, cities);
            Assert.AreEqual("It is sunny.", response.Messages.Last().Text);
            Assert.AreEqual(2, handler.RequestBodies.Count);

            JsonElement[] messages = GetMessages(handler.RequestBodies[1]);
            Assert.AreEqual(3, messages.Length);
            JsonElement toolCall = messages[1].GetProperty("tool_calls").EnumerateArray().Single();
            Assert.AreEqual("callparis", toolCall.GetProperty("id").GetString());
            Assert.AreEqual(@"{""city"":""Paris""}", toolCall.GetProperty("function").GetProperty("arguments").GetRawText());
            Assert.IsFalse(toolCall.TryGetProperty("index", out JsonElement _));
            Assert.AreEqual("callparis", messages[2].GetProperty("tool_call_id").GetString());
            Assert.AreEqual("sunny", messages[2].GetProperty("content").GetString());
        }

        [TestMethod]
        public async Task CallWithoutArgumentsIsInvokedOnceAndSentBack()
        {
            int runs = 0;
            StubHandler handler = new(
                Stream(Chunk("tool_calls", Call("calltime1", Time, "", 0))),
                Stream(TextChunk("It is noon."), Chunk("stop")));

            await CreateInvokingClient(handler).GetStreamingResponseAsync("What time is it?", new ChatOptions
            {
                ModelId = ModelDefinitions.MistralSmall,
                Tools = [AIFunctionFactory.Create(() => { runs++; return "12:00"; }, Time)]
            }).ToChatResponseAsync();

            Assert.AreEqual(1, runs);
            Assert.AreEqual(2, handler.RequestBodies.Count);
            JsonElement function = GetMessages(handler.RequestBodies[1])[1].GetProperty("tool_calls")[0].GetProperty("function");
            Assert.AreEqual("{}", function.GetProperty("arguments").GetRawText());
        }

        [TestMethod]
        public void IndexIsLeftOutWhenNull()
        {
            Assert.IsFalse(JsonSerializer.Serialize(new ToolCall()).Contains(@"""index"""));
            StringAssert.Contains(JsonSerializer.Serialize(new ToolCall { Index = 1 }), @"""index"":1");
        }

        [TestMethod]
        public async Task RawStreamAcceptsFragmentsWithoutFunctionOrName()
        {
            MistralClient client = new(new APIAuthentication("test"), new HttpClient(new StubHandler(Stream(
                Chunk(null, Call("callparis", Weather, @"{""city"":", 0)),
                Chunk(null, @"{ ""index"": 0 }", "null"),
                Chunk("tool_calls", Call(null, null, @"""Paris""}", 0))))));
            ChatCompletionRequest request = new(ModelDefinitions.MistralSmall, [new(DTOs.ChatMessage.RoleEnum.User, "How is the weather?")])
            {
                Tools = [new Common.Tool(new Common.Function(Weather, "Returns the weather for a city"))]
            };

            List<ChatCompletionResponse> responses = [];
            await foreach (ChatCompletionResponse response in client.Completions.StreamCompletionAsync(request))
                responses.Add(response);

            CollectionAssert.AreEqual(new[] { 1, 0, 0 }, responses.Select(r => r.ToolCalls.Count).ToArray());
            Assert.AreEqual(0, responses[1].Choices[0].Delta.ToolCalls[0].Index);
        }

        private static async Task AssertCalls(string[] chunks, params (string Id, string Name, string City)[] expected)
        {
            FunctionCallContent[] calls = GetCalls(await StreamAsync(chunks));

            CollectionAssert.AreEqual(expected, calls.Select(c => (c.CallId, c.Name, GetCity(c))).ToArray());
        }

        private static FunctionCallContent[] GetCalls(IEnumerable<ChatResponseUpdate> updates) =>
            updates.SelectMany(u => u.Contents).OfType<FunctionCallContent>().ToArray();

        private static string GetCity(FunctionCallContent call) => call.Arguments!["city"]!.ToString()!;

        private static async Task<List<ChatResponseUpdate>> StreamAsync(params string[] chunks)
        {
            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in CreateClient(new StubHandler(Stream(chunks))).GetStreamingResponseAsync("How is the weather?"))
                updates.Add(update);

            return updates;
        }

        private static Task<ChatResponse> GetResponseAsync(string? finishReason, params string[] toolCalls) =>
            CreateClient(new StubHandler(Completion(finishReason, toolCalls))).GetResponseAsync("How is the weather?");

        private static ChatOptions CreateOptions(Func<string, string> getWeather) => new()
        {
            ModelId = ModelDefinitions.MistralSmall,
            Tools = [AIFunctionFactory.Create((string city) => getWeather(city), Weather)]
        };

        private static IChatClient CreateClient(StubHandler handler) =>
            new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

        private static IChatClient CreateInvokingClient(StubHandler handler) =>
            CreateClient(handler).AsBuilder().UseFunctionInvocation().Build();

        private static JsonElement[] GetMessages(string requestBody)
        {
            using JsonDocument document = JsonDocument.Parse(requestBody);
            return document.RootElement.Clone().GetProperty("messages").EnumerateArray().ToArray();
        }

        /// <summary>
        /// A tool call, or a fragment of one. Properties without a value are left out.
        /// </summary>
        private static string Call(string? id, string? name, object arguments, int? index = null)
        {
            Dictionary<string, object> function = new() { ["arguments"] = arguments };
            if (name is not null) function["name"] = name;

            Dictionary<string, object> call = new() { ["function"] = function };
            if (id is not null) call["id"] = id;
            if (index is not null) call["index"] = index;

            return JsonSerializer.Serialize(call);
        }

        private static string TextChunk(string text) => Chunk(null, JsonSerializer.Serialize(text), []);

        private static string Chunk(string? finishReason, params string[] toolCalls) => Chunk(finishReason, @"""""", toolCalls);

        private static string Chunk(string? finishReason, string content, string[] toolCalls) => Reply("delta", finishReason, content, toolCalls);

        private static string Completion(string? finishReason, params string[] toolCalls) => Reply("message", finishReason, @"""""", toolCalls);

        private static string Reply(string message, string? finishReason, string content, string[] toolCalls) =>
            @"{""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0," +
            $@"""{message}"":{{""role"":""assistant"",""content"":{content},""tool_calls"":[{string.Join(",", toolCalls)}]}}," +
            $@"""finish_reason"":{JsonSerializer.Serialize(finishReason)}}}]}}";

        private static string Stream(params string[] chunks) =>
            string.Concat(chunks.Append("[DONE]").Select(chunk => $"data: {chunk}\n\n"));

        /// <summary>
        /// Records the request bodies and returns canned responses in order, so no API key or network is needed.
        /// </summary>
        private sealed class StubHandler(params string[] bodies) : HttpMessageHandler
        {
            private readonly Queue<string> _bodies = new(bodies);

            public List<string> RequestBodies { get; } = [];

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_bodies.Dequeue(), Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
