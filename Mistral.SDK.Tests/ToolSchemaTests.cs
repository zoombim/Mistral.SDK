using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class ToolSchemaTests
    {
        // The property names of the address are only in $defs, so the model can only know them from there.
        private const string NestedSchema = @"{
            ""type"": ""object"",
            ""required"": [""shipTo""],
            ""properties"": {
                ""shipTo"": { ""$ref"": ""#/$defs/Address"" }
            },
            ""$defs"": {
                ""Address"": {
                    ""type"": ""object"",
                    ""properties"": {
                        ""street_line"": { ""type"": ""string"" },
                        ""town_name"": { ""type"": ""string"" },
                        ""iso_country"": { ""type"": ""string"" }
                    },
                    ""required"": [""street_line"", ""town_name"", ""iso_country""],
                    ""additionalProperties"": false
                }
            }
        }";

        public sealed record Category(string Name, List<Category> Children);

        [TestMethod]
        public async Task TestChatClientSendsDefsOfToolSchema()
        {
            JsonElement parameters = await GetSentParameters(CreateTool(NestedSchema));

            AssertSameJson(NestedSchema, parameters);
        }

        [TestMethod]
        public async Task TestChatClientSendsOtherTopLevelMembersOfToolSchema()
        {
            const string schema = @"{
                ""type"": ""object"",
                ""description"": ""A person."",
                ""required"": [""name""],
                ""properties"": { ""name"": { ""type"": ""string"" } },
                ""additionalProperties"": false
            }";

            JsonElement parameters = await GetSentParameters(CreateTool(schema));

            AssertSameJson(schema, parameters);
        }

        [TestMethod]
        public async Task TestChatClientSendsSchemaOfRecursiveType()
        {
            AIFunction tool = AIFunctionFactory.Create((Category category) => category.Name, "SaveCategoryTree");

            JsonElement parameters = await GetSentParameters(tool);

            AssertSameJson(tool.JsonSchema.GetRawText(), parameters);

            string reference = parameters.GetProperty("properties").GetProperty("category")
                .GetProperty("properties").GetProperty("children")
                .GetProperty("items").GetProperty("$ref").GetString()!;
            JsonElement target = parameters;
            foreach (string segment in reference.TrimStart('#', '/').Split('/'))
            {
                target = target.GetProperty(segment);
            }

            Assert.IsTrue(target.GetProperty("properties").TryGetProperty("name", out _), reference);
        }

        [TestMethod]
        public async Task TestChatClientSendsSimpleToolSchemaAsBefore()
        {
            JsonElement parameters = await GetSentParameters(AIFunctionFactory.Create((string personName) => 47, "GetAgeForSchemaTest"));

            Assert.AreEqual(
                @"{""type"":""object"",""required"":[""personName""],""properties"":{""personName"":{""type"":""string""}}}",
                parameters.GetRawText());
        }

        [TestMethod]
        public async Task TestChatClientSendsDefaultsForToolWithoutParameters()
        {
            const string expected = @"{""type"":""object"",""required"":[],""properties"":{}}";

            JsonElement generated = await GetSentParameters(AIFunctionFactory.Create(() => 47, "GetNumberForSchemaTest"));
            JsonElement empty = await GetSentParameters(CreateTool("{}"));

            Assert.AreEqual(expected, generated.GetRawText());
            Assert.AreEqual(expected, empty.GetRawText());
        }

        [TestMethod]
        public async Task TestChatClientAddsMissingTypeToToolSchema()
        {
            JsonElement parameters = await GetSentParameters(CreateTool(
                @"{ ""properties"": { ""name"": { ""type"": ""string"" } }, ""additionalProperties"": false }"));

            AssertSameJson(
                @"{ ""type"": ""object"", ""required"": [], ""properties"": { ""name"": { ""type"": ""string"" } }, ""additionalProperties"": false }",
                parameters);
        }

        [TestMethod]
        public async Task TestChatClientLeavesOutSchemaKeyword()
        {
            // Only the keyword is left out, a parameter with the same name stays.
            JsonElement parameters = await GetSentParameters(CreateTool(@"{
                ""$schema"": ""https://json-schema.org/draft/2020-12/schema"",
                ""type"": ""object"",
                ""required"": [],
                ""properties"": { ""$schema"": { ""type"": ""string"" } }
            }"));

            AssertSameJson(
                @"{ ""type"": ""object"", ""required"": [], ""properties"": { ""$schema"": { ""type"": ""string"" } } }",
                parameters);
        }

        [TestMethod]
        public async Task TestChatClientDoesNotChangeOriginalToolSchema()
        {
            const string schema = @"{ ""$schema"": ""https://json-schema.org/draft/2020-12/schema"", ""$defs"": { ""A"": { ""type"": ""string"" } } }";
            AIFunctionDeclaration tool = CreateTool(schema);

            await GetSentParameters(tool);

            Assert.AreEqual(schema, tool.JsonSchema.GetRawText());
        }

        [TestMethod]
        public async Task TestMistralCallsToolWithNestedType()
        {
            IChatClient client = new MistralClient().Completions;

            ChatResponse response = await client.GetResponseAsync(
                "Ship the order to Herengracht 10 in Amsterdam, the Netherlands.",
                new ChatOptions
                {
                    ModelId = ModelDefinitions.MistralSmall,
                    MaxOutputTokens = 512,
                    Temperature = 0,
                    ToolMode = ChatToolMode.RequireAny,
                    Tools = [CreateTool(NestedSchema)]
                });

            FunctionCallContent call = response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().First();
            string arguments = JsonSerializer.Serialize(call.Arguments);
            JsonElement address = JsonElement.Parse(arguments).GetProperty("shipTo");

            Assert.AreEqual(JsonValueKind.Object, address.ValueKind, arguments);
            CollectionAssert.AreEquivalent(
                new[] { "street_line", "town_name", "iso_country" },
                address.EnumerateObject().Select(property => property.Name).ToArray(),
                arguments);
            Assert.AreEqual("Amsterdam", address.GetProperty("town_name").GetString(), arguments);
        }

        private static AIFunctionDeclaration CreateTool(string schema) =>
            AIFunctionFactory.CreateDeclaration("ShipOrder", "Ships the order to an address.", JsonElement.Parse(schema));

        private static void AssertSameJson(string expected, JsonElement actual) =>
            Assert.IsTrue(JsonElement.DeepEquals(JsonElement.Parse(expected), actual), actual.GetRawText());

        private static async Task<JsonElement> GetSentParameters(AITool tool)
        {
            CapturingHandler handler = new CapturingHandler();
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

            await client.GetResponseAsync("Hello", new ChatOptions { ModelId = ModelDefinitions.MistralSmall, Tools = [tool] });

            return JsonElement.Parse(handler.RequestBody).GetProperty("tools")[0].GetProperty("function").GetProperty("parameters");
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
                            ""message"": { ""role"": ""assistant"", ""content"": ""Hi"" },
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
