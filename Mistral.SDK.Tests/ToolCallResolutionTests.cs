using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests, using a stubbed HTTP handler, for how the calls returned by the model end up in <see cref="ChatCompletionResponse.ToolCalls"/>.
    /// </summary>
    [TestClass]
    public class ToolCallResolutionTests
    {
        private const string WeatherTool = "Offline_Weather";
        private const string TimeTool = "Offline_Time";

        [TestMethod]
        public async Task RepeatedCallsToSameToolAreKeptApart()
        {
            MistralClient client = CreateClient(Completion(Call("callparis", WeatherTool, "Paris"), Call("callrome1", WeatherTool, "Rome")));

            ChatCompletionResponse response = await client.Completions.GetCompletionAsync(CreateRequest());

            AssertCalls(response.ToolCalls, ("callparis", "weather in Paris"), ("callrome1", "weather in Rome"));
        }

        [TestMethod]
        public async Task RepeatedCallsToSameToolAreKeptApartWhenStreamedInOneChunk()
        {
            MistralClient client = CreateClient(Stream(Chunk(Call("callparis", WeatherTool, "Paris"), Call("callrome1", WeatherTool, "Rome"))));

            List<ChatCompletionResponse> responses = await StreamAsync(client, CreateRequest());

            Assert.AreEqual(1, responses.Count);
            AssertCalls(responses[0].ToolCalls, ("callparis", "weather in Paris"), ("callrome1", "weather in Rome"));
        }

        [TestMethod]
        public async Task RepeatedCallsToSameToolAreKeptApartWhenStreamedInSeparateChunks()
        {
            MistralClient client = CreateClient(Stream(Chunk(Call("callparis", WeatherTool, "Paris")), Chunk(Call("callrome1", WeatherTool, "Rome"))));

            // The chunks are buffered before being read, so a later chunk must not change an earlier one.
            List<ChatCompletionResponse> responses = await StreamAsync(client, CreateRequest());

            AssertCalls(responses.SelectMany(r => r.ToolCalls), ("callparis", "weather in Paris"), ("callrome1", "weather in Rome"));
        }

        [TestMethod]
        public async Task ReusingToolsInLaterRequestKeepsEarlierResponse()
        {
            MistralClient client = CreateClient(
                Completion(Call("callparis", WeatherTool, "Paris")),
                Completion(Call("callrome1", WeatherTool, "Rome")));
            ChatCompletionRequest request = CreateRequest();

            ChatCompletionResponse first = await client.Completions.GetCompletionAsync(request);
            ChatCompletionResponse second = await client.Completions.GetCompletionAsync(request);

            AssertCalls(first.ToolCalls, ("callparis", "weather in Paris"));
            AssertCalls(second.ToolCalls, ("callrome1", "weather in Rome"));
        }

        [TestMethod]
        public async Task ToolCallsKeepTheDefinitionAndLeaveTheRequestUntouched()
        {
            MistralClient client = CreateClient(Completion(Call("callparis", WeatherTool, "Paris"), Call("calltime1", TimeTool, "Rome")));
            ChatCompletionRequest request = CreateRequest();

            ChatCompletionResponse response = await client.Completions.GetCompletionAsync(request);

            AssertCalls(response.ToolCalls, ("callparis", "weather in Paris"), ("calltime1", "time in Rome"));

            for (int i = 0; i < request.Tools.Count; i++)
            {
                Common.Function definition = request.Tools[i].Function;
                Common.Function call = response.ToolCalls[i];

                Assert.AreEqual(definition.Name, call.Name);
                Assert.AreEqual(definition.Description, call.Description);
                Assert.AreEqual(definition.MethodInfo, call.MethodInfo);
                Assert.AreEqual(definition.Parameters.ToJsonString(), call.Parameters.ToJsonString());

                Assert.IsNull(definition.Id);
                Assert.IsNull(definition.Arguments);
            }
        }

        [TestMethod]
        public async Task CallsToUnknownToolsAreSkipped()
        {
            MistralClient client = CreateClient(Completion(Call("callother", "Offline_Unknown", "Paris"), Call("callrome1", WeatherTool, "Rome")));

            ChatCompletionResponse response = await client.Completions.GetCompletionAsync(CreateRequest());

            AssertCalls(response.ToolCalls, ("callrome1", "weather in Rome"));
        }

        [TestMethod]
        public async Task ChatClientKeepsRepeatedCallsToSameToolApart()
        {
            IChatClient client = CreateClient(
                Completion(Call("callparis", WeatherTool, "Paris"), Call("callrome1", WeatherTool, "Rome"))).Completions;

            ChatResponse response = await client.GetResponseAsync("What is the weather in Paris and Rome?", new()
            {
                ModelId = ModelDefinitions.MistralSmall,
                Tools = [AIFunctionFactory.Create((string city) => $"weather in {city}", WeatherTool)]
            });

            (string, string?)[] calls = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>()
                .Select(c => (c.CallId, c.Arguments?["city"]?.ToString())).ToArray();

            CollectionAssert.AreEqual(new (string, string?)[] { ("callparis", "Paris"), ("callrome1", "Rome") }, calls);
        }

        private static void AssertCalls(IEnumerable<Common.Function> actual, params (string Id, string Result)[] expected)
        {
            CollectionAssert.AreEqual(expected, actual.Select(c => (c.Id, c.Invoke<string>())).ToArray());
        }

        private static ChatCompletionRequest CreateRequest() =>
            new(ModelDefinitions.MistralSmall, new List<ChatMessage>
            {
                new(ChatMessage.RoleEnum.User, "What is the weather in Paris and Rome?")
            })
            {
                Tools = new List<Common.Tool>
                {
                    Common.Tool.FromFunc(WeatherTool, (string city) => $"weather in {city}", "Returns the weather for a city"),
                    Common.Tool.FromFunc(TimeTool, (string city) => $"time in {city}", "Returns the time for a city")
                }
            };

        private static async Task<List<ChatCompletionResponse>> StreamAsync(MistralClient client, ChatCompletionRequest request)
        {
            List<ChatCompletionResponse> responses = new List<ChatCompletionResponse>();
            await foreach (ChatCompletionResponse response in client.Completions.StreamCompletionAsync(request))
            {
                responses.Add(response);
            }

            return responses;
        }

        private static object Call(string id, string name, string city) => new
        {
            id,
            type = "function",
            function = new { name, arguments = JsonSerializer.Serialize(new { city }) }
        };

        private static string Completion(params object[] toolCalls) => JsonSerializer.Serialize(new
        {
            id = "response",
            model = ModelDefinitions.MistralSmall,
            choices = new[]
            {
                new { index = 0, message = new { role = "assistant", content = "", tool_calls = toolCalls }, finish_reason = "tool_calls" }
            }
        });

        private static string Chunk(params object[] toolCalls) => JsonSerializer.Serialize(new
        {
            id = "response",
            model = ModelDefinitions.MistralSmall,
            choices = new[]
            {
                new { index = 0, delta = new { role = "assistant", content = "", tool_calls = toolCalls }, finish_reason = "tool_calls" }
            }
        });

        private static string Stream(params string[] chunks) =>
            string.Concat(chunks.Append("[DONE]").Select(chunk => $"data: {chunk}\n\n"));

        private static MistralClient CreateClient(params string[] bodies) =>
            new(new APIAuthentication("test"), new HttpClient(new StubHandler(bodies)));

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
