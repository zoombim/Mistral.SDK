using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mistral.SDK.DTOs;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests for which method a <see cref="Common.Function"/> runs when several functions have the same name.
    /// </summary>
    [TestClass]
    public class FunctionLookupTests
    {
        public class UserTools(string user)
        {
            public string GetWeather(string city) => $"[{user}] {city}";

            public Task<string> GetWeatherAsync(string city) => Task.FromResult($"[{user}] {city}");
        }

        [TestMethod]
        public async Task ToolCallRunsTheToolOfItsOwnRequest()
        {
            const string name = "Lookup_Request";
            MistralClient client = CreateClient(name);
            ChatCompletionRequest aliceRequest = CreateRequest(CreateClosure("alice", name));
            ChatCompletionRequest bobRequest = CreateRequest(CreateClosure("bob", name));

            ChatCompletionResponse aliceResponse = await client.Completions.GetCompletionAsync(aliceRequest);
            ChatCompletionResponse bobResponse = await client.Completions.GetCompletionAsync(bobRequest);

            Assert.AreEqual("[alice] Paris", aliceResponse.ToolCalls[0].Invoke<string>());
            Assert.AreEqual("[bob] Paris", bobResponse.ToolCalls[0].Invoke<string>());
        }

        [TestMethod]
        public async Task ClosuresWithTheSameNameRunTheirOwnCode()
        {
            Common.Tool alice = CreateClosure("alice", "Lookup_Closure");
            Common.Tool bob = CreateClosure("bob", "Lookup_Closure");
            Common.Tool aliceAsync = CreateAsyncClosure("alice", "Lookup_AsyncClosure");
            Common.Tool bobAsync = CreateAsyncClosure("bob", "Lookup_AsyncClosure");

            await AssertRuns("[alice] Paris", alice, aliceAsync);
            await AssertRuns("[bob] Paris", bob, bobAsync);
        }

        [TestMethod]
        public async Task InstancesOfTheSameClassRunOnTheirOwnState()
        {
            UserTools aliceTools = new UserTools("alice");
            UserTools bobTools = new UserTools("bob");

            Common.Tool alice = Common.Tool.GetOrCreateTool(aliceTools, nameof(UserTools.GetWeather));
            Common.Tool bob = Common.Tool.GetOrCreateTool(bobTools, nameof(UserTools.GetWeather));
            Common.Tool aliceAsync = Common.Tool.GetOrCreateTool(aliceTools, nameof(UserTools.GetWeatherAsync));
            Common.Tool bobAsync = Common.Tool.GetOrCreateTool(bobTools, nameof(UserTools.GetWeatherAsync));

            Assert.AreEqual(alice.Function.Name, bob.Function.Name);
            await AssertRuns("[alice] Paris", alice, aliceAsync);
            await AssertRuns("[bob] Paris", bob, bobAsync);
        }

        [TestMethod]
        public async Task FunctionsWithoutMethodUseTheRegisteredOne()
        {
            Common.Tool tool = CreateClosure("alice", "Lookup_Copy");
            Common.Tool asyncTool = CreateAsyncClosure("alice", "Lookup_AsyncCopy");

            Common.Tool copy = new Common.Tool(tool);
            Common.Tool asyncCopy = new Common.Tool(asyncTool);

            Assert.IsNull(copy.Function.MethodInfo);
            Assert.IsNull(asyncCopy.Function.MethodInfo);
            await AssertRuns("[alice] Paris", copy, asyncCopy);
        }

        [TestMethod]
        public void FunctionsWithoutAnyMethodKeepTheirErrors()
        {
            Common.Function definitionOnly = new Common.Function("Lookup_DefinitionOnly");
            Common.Function unregistered = JsonSerializer.Deserialize<Common.Function>("""{"name":"Lookup_Unregistered"}""")!;

            InvalidOperationException noMethod = Assert.ThrowsException<InvalidOperationException>(() => definitionOnly.Invoke<string>());
            InvalidOperationException noFunction = Assert.ThrowsException<InvalidOperationException>(() => unregistered.Invoke<string>());

            Assert.AreEqual("Failed to find a valid method for Lookup_DefinitionOnly", noMethod.Message);
            Assert.AreEqual("Failed to find a valid function for Lookup_Unregistered", noFunction.Message);
        }

        private static Common.Tool CreateClosure(string user, string name) =>
            Common.Tool.FromFunc(name, (string city) => $"[{user}] {city}");

        private static Common.Tool CreateAsyncClosure(string user, string name) =>
            Common.Tool.FromFunc(name, (string city) => Task.FromResult($"[{user}] {city}"));

        private static async Task AssertRuns(string expected, Common.Tool tool, Common.Tool asyncTool)
        {
            tool.Function.Arguments = new JsonObject { ["city"] = "Paris" };
            asyncTool.Function.Arguments = new JsonObject { ["city"] = "Paris" };
            string expectedJson = JsonSerializer.Serialize(new { result = expected });

            Assert.AreEqual(expected, tool.InvokeFunction<string>());
            Assert.AreEqual(expectedJson, tool.InvokeFunction());
            Assert.AreEqual(expected, await asyncTool.InvokeFunctionAsync<string>());
            Assert.AreEqual(expectedJson, await asyncTool.InvokeFunctionAsync());
        }

        private static ChatCompletionRequest CreateRequest(Common.Tool tool) =>
            new(ModelDefinitions.MistralSmall, new List<ChatMessage>
            {
                new(ChatMessage.RoleEnum.User, "What is the weather in Paris?")
            })
            {
                Tools = new List<Common.Tool> { tool }
            };

        /// <summary>
        /// Creates a client that gets a call to the given tool, for Paris, as the answer to every request.
        /// </summary>
        private static MistralClient CreateClient(string toolName) =>
            new(new APIAuthentication("test"), new HttpClient(new StubHandler(JsonSerializer.Serialize(new
            {
                id = "response",
                model = ModelDefinitions.MistralSmall,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        message = new
                        {
                            role = "assistant",
                            content = "",
                            tool_calls = new[]
                            {
                                new { id = "callparis", type = "function", function = new { name = toolName, arguments = """{"city":"Paris"}""" } }
                            }
                        },
                        finish_reason = "tool_calls"
                    }
                }
            }))));

        private sealed class StubHandler(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                });
        }
    }
}
