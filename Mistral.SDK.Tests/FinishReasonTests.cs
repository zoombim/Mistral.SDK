using System.Net;
using System.Text;
using Microsoft.Extensions.AI;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for the finish reason that <see cref="IChatClient"/> callers see.
    /// </summary>
    [TestClass]
    public class FinishReasonTests
    {
        private const string Text = @"""content"": ""Hello""";
        private const string ToolCall =
            @"""content"": """", ""tool_calls"": [{ ""id"": ""abcdefghi"", ""function"": { ""name"": ""GetPersonAge"", ""arguments"": ""{\""personName\"": \""Alice\""}"" } }]";

        private const string Missing = "";
        private const string Null = @", ""finish_reason"": null";
        private const string Stop = @", ""finish_reason"": ""stop""";
        private const string Length = @", ""finish_reason"": ""length""";
        private const string ModelLength = @", ""finish_reason"": ""model_length""";
        private const string ToolCalls = @", ""finish_reason"": ""tool_calls""";

        [TestMethod]
        [DataRow(Missing, null)]
        [DataRow(Null, null)]
        [DataRow(Stop, "stop")]
        [DataRow(Length, "length")]
        [DataRow(ModelLength, "length")]
        [DataRow(ToolCalls, "tool_calls")]
        public async Task TestFinishReasonOfResponse(string finishReason, string? expected)
        {
            IChatClient client = CreateClient(Response(Choice("message", Text, finishReason)));

            ChatResponse response = await client.GetResponseAsync("Hi");

            Assert.AreEqual(expected, response.FinishReason?.Value);
        }

        [TestMethod]
        [DataRow(Missing, null)]
        [DataRow(Null, null)]
        [DataRow(Stop, "stop")]
        [DataRow(Length, "length")]
        [DataRow(ModelLength, "length")]
        [DataRow(ToolCalls, "tool_calls")]
        public async Task TestFinishReasonOfStreamedUpdate(string finishReason, string? expected)
        {
            IChatClient client = CreateClient(Stream(Choice("delta", Text, finishReason)));

            List<ChatResponseUpdate> updates = await client.GetStreamingResponseAsync("Hi").ToListAsync();

            Assert.AreEqual(expected, updates.Single().FinishReason?.Value);
        }

        [TestMethod]
        public async Task TestFirstChoiceGivesFinishReasonOfResponse()
        {
            IChatClient client = CreateClient(Response(Choice("message", Text, Length), Choice("message", Text, Stop)));

            ChatResponse response = await client.GetResponseAsync("Hi");

            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        }

        [TestMethod]
        public async Task TestOnlyLastTextChunkHasFinishReason()
        {
            IChatClient client = CreateClient(Stream(Choice("delta", Text, Null), Choice("delta", Text, Null), Choice("delta", Text, Length)));

            List<ChatResponseUpdate> updates = await client.GetStreamingResponseAsync("Hi").ToListAsync();

            CollectionAssert.AreEqual(new ChatFinishReason?[] { null, null, ChatFinishReason.Length }, updates.Select(u => u.FinishReason).ToArray());

            ChatResponse response = updates.ToChatResponse();
            Assert.AreEqual("HelloHelloHello", response.Text);
            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
        }

        [TestMethod]
        public async Task TestUsageAfterLastChunkKeepsFinishReason()
        {
            string lastChunk = @$"{{ ""id"": ""response"", ""choices"": [{Choice("delta", Text, Length)}], ""usage"": {{ ""prompt_tokens"": 1, ""completion_tokens"": 2, ""total_tokens"": 3 }} }}";
            IChatClient client = CreateClient($"data: {lastChunk}\n\ndata: [DONE]\n\n");

            ChatResponse response = await client.GetStreamingResponseAsync("Hi").ToChatResponseAsync();

            Assert.AreEqual(ChatFinishReason.Length, response.FinishReason);
            Assert.AreEqual(3, response.Usage?.TotalTokenCount);
        }

        [TestMethod]
        public async Task TestToolCallOfResponse()
        {
            IChatClient client = CreateClient(Response(Choice("message", ToolCall, ToolCalls)));

            ChatResponse response = await client.GetResponseAsync("How old is Alice?");

            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
            Assert.AreEqual("GetPersonAge", response.Messages.Single().Contents.OfType<FunctionCallContent>().Single().Name);
        }

        [TestMethod]
        public async Task TestToolCallOfStream()
        {
            IChatClient client = CreateClient(Stream(Choice("delta", Text, Null), Choice("delta", ToolCall, ToolCalls)));

            List<ChatResponseUpdate> updates = await client.GetStreamingResponseAsync("How old is Alice?").ToListAsync();

            CollectionAssert.AreEqual(new ChatFinishReason?[] { null, ChatFinishReason.ToolCalls }, updates.Select(u => u.FinishReason).ToArray());

            ChatResponse response = updates.ToChatResponse();
            Assert.AreEqual(ChatFinishReason.ToolCalls, response.FinishReason);
            Assert.AreEqual("GetPersonAge", response.Messages.Single().Contents.OfType<FunctionCallContent>().Single().Name);
        }

        [TestMethod]
        [DataRow(Stop, "stop")]
        [DataRow(Length, "length")]
        public async Task TestFunctionInvocationOfResponse(string finishReason, string expected)
        {
            List<string> calls = [];
            IChatClient client = WithFunctionInvocation(CreateClient(
                Response(Choice("message", ToolCall, ToolCalls)),
                Response(Choice("message", Text, finishReason))));

            ChatResponse response = await client.GetResponseAsync("How old is Alice?", CreateOptions(calls));

            CollectionAssert.AreEqual(new[] { "Alice" }, calls);
            Assert.AreEqual("Hello", response.Text);
            Assert.AreEqual(expected, response.FinishReason?.Value);
        }

        [TestMethod]
        [DataRow(Stop, "stop")]
        [DataRow(Length, "length")]
        public async Task TestFunctionInvocationOfStream(string finishReason, string expected)
        {
            List<string> calls = [];
            IChatClient client = WithFunctionInvocation(CreateClient(
                Stream(Choice("delta", ToolCall, ToolCalls)),
                Stream(Choice("delta", Text, Null), Choice("delta", Text, finishReason))));

            ChatResponse response = await client.GetStreamingResponseAsync("How old is Alice?", CreateOptions(calls)).ToChatResponseAsync();

            CollectionAssert.AreEqual(new[] { "Alice" }, calls);
            Assert.AreEqual("HelloHello", response.Text);
            Assert.AreEqual(expected, response.FinishReason?.Value);
        }

        private static IChatClient WithFunctionInvocation(IChatClient client) =>
            client.AsBuilder().UseFunctionInvocation().Build();

        private static ChatOptions CreateOptions(List<string> calls) => new()
        {
            ModelId = ModelDefinitions.MistralSmall,
            Tools =
            [
                AIFunctionFactory.Create((string personName) =>
                {
                    calls.Add(personName);
                    return 47;
                }, "GetPersonAge")
            ]
        };

        private static string Choice(string property, string message, string finishReason) =>
            @$"{{ ""index"": 0, ""{property}"": {{ ""role"": ""assistant"", {message} }}{finishReason} }}";

        private static string Response(params string[] choices) =>
            @$"{{ ""id"": ""response"", ""choices"": [{string.Join(", ", choices)}] }}";

        /// <summary>
        /// Every choice gets its own chunk.
        /// </summary>
        private static string Stream(params string[] choices) =>
            string.Concat(choices.Select(choice => Response(choice)).Append("[DONE]").Select(chunk => $"data: {chunk}\n\n"));

        private static IChatClient CreateClient(params string[] bodies) =>
            new MistralClient(new APIAuthentication("test"), new HttpClient(new StubHandler(bodies))).Completions;

        private sealed class StubHandler(params string[] bodies) : HttpMessageHandler
        {
            private readonly Queue<string> _bodies = new(bodies);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_bodies.Dequeue(), Encoding.UTF8, "application/json")
                });
        }
    }
}
