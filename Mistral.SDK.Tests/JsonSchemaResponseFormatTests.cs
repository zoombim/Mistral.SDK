using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class JsonSchemaResponseFormatTests
    {
        private const string Ministral = "ministral-8b-latest";

        private const string ToolsBeforeJsonInstruction = "If you need information that you do not have, call the tools to get it first. Only then output your final answer, as the raw JSON object without any text or code fences around it.";

        // Reasoning models also spend these tokens on thinking.
        private const int MaxOutputTokens = 4096;

        private const string PersonSchema = @"{
            ""type"": ""object"",
            ""properties"": {
                ""name"": { ""type"": ""string"" },
                ""age"": { ""type"": ""integer"" }
            },
            ""required"": [""name"", ""age""],
            ""additionalProperties"": false
        }";

        private const string NullableAndFormattedSchema = @"{
            ""type"": ""object"",
            ""properties"": {
                ""name"": { ""type"": [""string"", ""null""] },
                ""height"": { ""type"": [""number"", ""null""], ""format"": ""double"" },
                ""bornAt"": { ""type"": [""string"", ""null""], ""format"": ""date-time"" },
                ""callDuration"": { ""type"": [""string"", ""null""], ""format"": ""duration"" },
                ""status"": { ""type"": ""string"", ""enum"": [""Active"", ""Inactive"", """"] },
                ""tags"": { ""type"": [""array"", ""null""], ""items"": { ""type"": [""string"", ""null""] } }
            },
            ""required"": [""name"", ""height"", ""bornAt"", ""callDuration"", ""status"", ""tags""],
            ""additionalProperties"": false
        }";

        [TestMethod]
        public async Task TestChatClientSendsJsonSchema()
        {
            JsonElement request = await GetSentRequest(new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema), "person", "A person and their age.")
            });

            JsonElement responseFormat = request.GetProperty("response_format");
            Assert.AreEqual("json_schema", responseFormat.GetProperty("type").GetString());

            JsonElement jsonSchema = responseFormat.GetProperty("json_schema");
            Assert.AreEqual("person", jsonSchema.GetProperty("name").GetString());
            Assert.AreEqual("A person and their age.", jsonSchema.GetProperty("description").GetString());
            Assert.IsTrue(jsonSchema.GetProperty("strict").GetBoolean());
            Assert.IsTrue(JsonElement.DeepEquals(ParseSchema(PersonSchema), jsonSchema.GetProperty("schema")));
        }

        [TestMethod]
        public async Task TestChatClientSendsDefaultNameForUnnamedJsonSchema()
        {
            JsonElement request = await GetSentRequest(new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema))
            });

            JsonElement jsonSchema = request.GetProperty("response_format").GetProperty("json_schema");
            Assert.AreEqual("response_schema", jsonSchema.GetProperty("name").GetString());
            Assert.IsFalse(jsonSchema.TryGetProperty("description", out _));
        }

        [TestMethod]
        public async Task TestChatClientSendsJsonObjectWithoutSchema()
        {
            JsonElement request = await GetSentRequest(new ChatOptions { ResponseFormat = ChatResponseFormat.Json });

            Assert.AreEqual(@"{""type"":""json_object""}", request.GetProperty("response_format").GetRawText());
        }

        [TestMethod]
        public async Task TestChatClientSendsToolsTogetherWithJsonSchema()
        {
            JsonElement request = await GetSentRequest(new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema)),
                Tools = [AIFunctionFactory.Create((string personName) => 47, "GetPersonAge")]
            });

            Assert.AreEqual("json_schema", request.GetProperty("response_format").GetProperty("type").GetString());
            Assert.AreEqual(1, request.GetProperty("tools").GetArrayLength());
            Assert.AreEqual("auto", request.GetProperty("tool_choice").GetString());
        }

        [TestMethod]
        [DataRow(null, ToolsBeforeJsonInstruction)]
        [DataRow("You are a helpful assistant.", "You are a helpful assistant.\n" + ToolsBeforeJsonInstruction)]
        public async Task TestChatClientAsksForToolsBeforeJsonWhenToolsAreCombinedWithJsonSchema(string? instructions, string expected)
        {
            JsonElement request = await GetSentRequest(new ChatOptions
            {
                Instructions = instructions,
                ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema)),
                Tools = [AIFunctionFactory.Create((string personName) => 47, "GetPersonAge")]
            });

            JsonElement[] messages = request.GetProperty("messages").EnumerateArray().ToArray();
            Assert.AreEqual(2, messages.Length);
            Assert.AreEqual("system", messages[0].GetProperty("role").GetString());
            Assert.AreEqual(expected, messages[0].GetProperty("content").GetString());
            Assert.AreEqual("Hello", messages[1].GetProperty("content").GetString());
        }

        [TestMethod]
        [DataRow(true, false, false)]
        [DataRow(false, true, false)]
        [DataRow(true, true, true)]
        public async Task TestChatClientDoesNotAskForToolsBeforeJsonOtherwise(bool useSchema, bool useTools, bool disableTools)
        {
            JsonElement request = await GetSentRequest(new ChatOptions
            {
                ResponseFormat = useSchema ? ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema)) : null,
                Tools = useTools ? [AIFunctionFactory.Create((string personName) => 47, "GetPersonAge")] : null,
                ToolMode = disableTools ? ChatToolMode.None : null
            });

            JsonElement message = request.GetProperty("messages").EnumerateArray().Single();
            Assert.AreEqual("Hello", message.GetProperty("content").GetString());
        }

        [TestMethod]
        public async Task TestChatClientKeepsResponseFormatOfRawRequest()
        {
            JsonElement request = await GetSentRequest(new ChatOptions
            {
                ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema)),
                RawRepresentationFactory = _ => new ChatCompletionRequest
                {
                    ResponseFormat = new ResponseFormat
                    {
                        Type = ResponseFormat.ResponseFormatEnum.JSON_SCHEMA,
                        JsonSchema = new ResponseFormatJsonSchema { Name = "raw", Schema = ParseSchema(PersonSchema), Strict = false }
                    }
                }
            });

            JsonElement jsonSchema = request.GetProperty("response_format").GetProperty("json_schema");
            Assert.AreEqual("raw", jsonSchema.GetProperty("name").GetString());
            Assert.IsFalse(jsonSchema.GetProperty("strict").GetBoolean());
        }

        [TestMethod]
        [DataRow(ModelDefinitions.MistralSmall)]
        [DataRow(ModelDefinitions.MistralLarge)]
        [DataRow(Ministral)]
        public async Task TestMistralFollowsJsonSchema(string model)
        {
            IChatClient client = new MistralClient().Completions;

            // The prompt does not mention JSON or the property names, so they can only come from the schema.
            ChatResponse response = await client.GetResponseAsync(
                "Alice is 1.75 meters tall and was born on 2 March 1979 at noon UTC. She is an active customer who called for 5 minutes. She likes tennis and chess.",
                new ChatOptions
                {
                    ModelId = model,
                    MaxOutputTokens = MaxOutputTokens,
                    ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(NullableAndFormattedSchema))
                });

            JsonElement result = ParseSchema(response.Text);
            CollectionAssert.AreEquivalent(
                new[] { "name", "height", "bornAt", "callDuration", "status", "tags" },
                result.EnumerateObject().Select(property => property.Name).ToArray(),
                response.Text);
            Assert.AreEqual("Alice", result.GetProperty("name").GetString(), response.Text);
            Assert.AreEqual("Active", result.GetProperty("status").GetString(), response.Text);
        }

        [TestMethod]
        [DataRow(ModelDefinitions.MistralSmall)]
        [DataRow(ModelDefinitions.MistralLarge)]
        [DataRow(Ministral)]
        [DataRow(ModelDefinitions.MistralSmall, "high")]
        public async Task TestMistralCallsToolAndFollowsJsonSchema(string model, string? reasoningEffort = null)
        {
            int calls = 0;

            IChatClient client = new MistralClient().Completions
                .AsBuilder()
                .UseFunctionInvocation(configure: invocation => invocation.MaximumIterationsPerRequest = 5)
                .Build();

            ChatOptions options = new()
            {
                ModelId = model,
                MaxOutputTokens = MaxOutputTokens,
                Instructions = "You are a friendly assistant that answers questions about people.",
                RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = reasoningEffort },
                ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(PersonSchema)),
                Tools = [AIFunctionFactory.Create((string personName) =>
                {
                    calls++;
                    return 47;
                }, "GetPersonAge", "Gets the age of the person whose name is specified.")]
            };

            List<ChatResponseUpdate> updates = [];
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync("How old is Alice? Call GetPersonAge to find out.", options))
            {
                updates.Add(update);
            }

            ChatMessage answer = updates.ToChatResponse().Messages.Last();
            Assert.IsTrue(calls > 0, answer.Text);
            Assert.AreEqual(47, ParseSchema(answer.Text).GetProperty("age").GetInt32(), answer.Text);
        }

        /// <summary>
        /// The schema allows null and nothing tells the model to call the tool, so it can also answer right away with nulls.
        /// </summary>
        [TestMethod]
        [DataRow(ModelDefinitions.MistralSmall)]
        [DataRow(ModelDefinitions.MistralLarge)]
        [DataRow(Ministral)]
        [DataRow(ModelDefinitions.MistralSmall, "high")]
        public async Task TestMistralCallsToolWhenSchemaAllowsNull(string model, string? reasoningEffort = null)
        {
            IChatClient client = new MistralClient().Completions
                .AsBuilder()
                .UseFunctionInvocation(configure: invocation => invocation.MaximumIterationsPerRequest = 5)
                .Build();

            ChatResponse response = await client.GetResponseAsync(
                "Process this e-mail: Hi, this is Mark. I am still waiting for order 10-553. Can you tell me what I paid?",
                new ChatOptions
                {
                    ModelId = model,
                    MaxOutputTokens = MaxOutputTokens,
                    RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = reasoningEffort },
                    ResponseFormat = ChatResponseFormat.ForJsonSchema(ParseSchema(@"{
                        ""type"": ""object"",
                        ""properties"": {
                            ""customer"": { ""type"": [""string"", ""null""] },
                            ""total"": { ""type"": [""number"", ""null""], ""format"": ""double"" }
                        },
                        ""required"": [""customer"", ""total""],
                        ""additionalProperties"": false
                    }")),
                    Tools = [AIFunctionFactory.Create((string number) => "Total: 129.95", "Order")]
                });

            JsonElement total = ParseSchema(response.Messages.Last().Text).GetProperty("total");
            Assert.AreEqual(JsonValueKind.Number, total.ValueKind, response.Text);
            Assert.AreEqual(129.95, total.GetDouble(), response.Text);
        }

        private sealed record Person(string Name, int Age);

        [TestMethod]
        public async Task TestMistralReturnsTypedResponse()
        {
            IChatClient client = new MistralClient().Completions;

            ChatResponse<Person> response = await client.GetResponseAsync<Person>("Alice is 47 years old.",
                new ChatOptions { ModelId = ModelDefinitions.MistralSmall, MaxOutputTokens = MaxOutputTokens });

            Assert.AreEqual(new Person("Alice", 47), response.Result);
        }

        private static JsonElement ParseSchema(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        private static async Task<JsonElement> GetSentRequest(ChatOptions options)
        {
            CapturingHandler handler = new();
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;
            options.ModelId = ModelDefinitions.MistralSmall;

            await client.GetResponseAsync("Hello", options);

            return ParseSchema(handler.RequestBody);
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
                            ""message"": { ""role"": ""assistant"", ""content"": ""{}"" },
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
