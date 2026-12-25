using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.Completions;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class PromptCachingTests
    {
        private const string CacheKey = "conversation-42";
        private const string UsageWithCachedTokens = @"{ ""prompt_tokens"": 1029, ""completion_tokens"": 30, ""total_tokens"": 1059, ""prompt_tokens_details"": { ""cached_tokens"": 1024 } }";

        [TestMethod]
        public async Task TestRequestSendsPromptCacheKey()
        {
            CapturingHandler handler = new CapturingHandler(ToCompletion(UsageWithCachedTokens));

            await CreateClient(handler).Completions.GetCompletionAsync(CreateRequest(CacheKey));

            Assert.AreEqual(CacheKey, GetSentPromptCacheKey(handler));
        }

        [TestMethod]
        public async Task TestRequestLeavesOutPromptCacheKeyByDefault()
        {
            CapturingHandler handler = new CapturingHandler(ToCompletion(UsageWithCachedTokens));

            await CreateClient(handler).Completions.GetCompletionAsync(CreateRequest(null));

            Assert.IsNull(GetSentPromptCacheKey(handler));
        }

        [TestMethod]
        [DataRow(CacheKey, CacheKey)]
        [DataRow(null, null)]
        [DataRow("", null)]
        [DataRow(" ", null)]
        [DataRow(42, null)]
        public async Task TestChatClientSendsPromptCacheKeyOption(object? value, string? expected)
        {
            ChatOptions options = CreateOptions(value);

            Assert.AreEqual(expected, await SendAndGetPromptCacheKeyAsync(options, streaming: false));
            Assert.AreEqual(expected, await SendAndGetPromptCacheKeyAsync(options, streaming: true));
        }

        [TestMethod]
        public async Task TestChatClientLeavesOutPromptCacheKeyByDefault()
        {
            Assert.IsNull(await SendAndGetPromptCacheKeyAsync(new ChatOptions { ModelId = ModelDefinitions.MistralSmall }, streaming: false));
            Assert.IsNull(await SendAndGetPromptCacheKeyAsync(null, streaming: false));
        }

        [TestMethod]
        [DataRow("raw-key", "raw-key")]
        [DataRow(null, CacheKey)]
        public async Task TestPromptCacheKeyOfRawRequestWins(string? rawKey, string expected)
        {
            ChatOptions options = CreateOptions(CacheKey);
            options.RawRepresentationFactory = _ => new ChatCompletionRequest { PromptCacheKey = rawKey };

            Assert.AreEqual(expected, await SendAndGetPromptCacheKeyAsync(options, streaming: false));
        }

        [TestMethod]
        public async Task TestResponseContainsCachedTokens()
        {
            CapturingHandler handler = new CapturingHandler(ToCompletion(UsageWithCachedTokens));

            ChatCompletionResponse response = await CreateClient(handler).Completions.GetCompletionAsync(CreateRequest(CacheKey));

            Assert.AreEqual(1024, response.Usage.PromptTokensDetails.CachedTokens);
        }

        [TestMethod]
        [DataRow(@"{ ""cached_tokens"": 1024 }", 1024)]
        [DataRow(@"{ ""cached_tokens"": 0 }", 0)]
        [DataRow(@"{ }", null)]
        [DataRow("null", null)]
        public async Task TestChatClientReturnsCachedInputTokenCount(string promptTokensDetails, int? expected)
        {
            string usage = @"{ ""prompt_tokens"": 1029, ""completion_tokens"": 30, ""total_tokens"": 1059, ""prompt_tokens_details"": " + promptTokensDetails + " }";

            AssertUsage(await GetUsageAsync(usage, streaming: false), expected);
            AssertUsage(await GetUsageAsync(usage, streaming: true), expected);
        }

        [TestMethod]
        public async Task TestCachedInputTokenCountIsNullWithoutDetails()
        {
            const string usage = @"{ ""prompt_tokens"": 1029, ""completion_tokens"": 30, ""total_tokens"": 1059 }";

            AssertUsage(await GetUsageAsync(usage, streaming: false), null);
            AssertUsage(await GetUsageAsync(usage, streaming: true), null);
        }

        /// <summary>
        /// Only checks that the key is accepted, because Mistral does not guarantee a cache hit.
        /// </summary>
        [TestMethod]
        public async Task TestMistralAcceptsPromptCacheKey()
        {
            IChatClient client = new MistralClient().Completions;
            ChatOptions options = CreateOptions("mistral-sdk-prompt-caching-test");
            options.MaxOutputTokens = 256;

            ChatResponse response = await client.GetResponseAsync("Reply with OK.", options);

            Assert.IsFalse(string.IsNullOrEmpty(response.Text));
            Assert.IsNotNull(response.Usage);
        }

        private static ChatCompletionRequest CreateRequest(string? promptCacheKey) =>
            new ChatCompletionRequest(ModelDefinitions.MistralSmall, [new ChatMessage(ChatMessage.RoleEnum.User, "Hello")])
            {
                PromptCacheKey = promptCacheKey
            };

        private static ChatOptions CreateOptions(object? promptCacheKey) => new ChatOptions
        {
            ModelId = ModelDefinitions.MistralSmall,
            AdditionalProperties = new AdditionalPropertiesDictionary { [CompletionsEndpoint.PromptCacheKeyOption] = promptCacheKey }
        };

        private static MistralClient CreateClient(CapturingHandler handler) =>
            new MistralClient(new APIAuthentication("test"), new HttpClient(handler));

        private static async Task<string?> SendAndGetPromptCacheKeyAsync(ChatOptions? options, bool streaming)
        {
            CapturingHandler handler = new CapturingHandler(ToResponse(UsageWithCachedTokens, streaming));

            await GetResponseAsync(handler, options, streaming);

            return GetSentPromptCacheKey(handler);
        }

        private static async Task<UsageDetails?> GetUsageAsync(string usage, bool streaming)
        {
            CapturingHandler handler = new CapturingHandler(ToResponse(usage, streaming));

            ChatResponse response = await GetResponseAsync(handler, CreateOptions(CacheKey), streaming);

            return response.Usage;
        }

        private static async Task<ChatResponse> GetResponseAsync(CapturingHandler handler, ChatOptions? options, bool streaming)
        {
            IChatClient client = CreateClient(handler).Completions;

            return streaming
                ? await client.GetStreamingResponseAsync("Hello", options).ToChatResponseAsync()
                : await client.GetResponseAsync("Hello", options);
        }

        private static void AssertUsage(UsageDetails? usage, int? expectedCachedTokens)
        {
            Assert.IsNotNull(usage);
            Assert.AreEqual(1029, usage.InputTokenCount);
            Assert.AreEqual(30, usage.OutputTokenCount);
            Assert.AreEqual(1059, usage.TotalTokenCount);
            Assert.AreEqual((long?)expectedCachedTokens, usage.CachedInputTokenCount);
        }

        /// <summary>
        /// Returns null when the key is left out, and fails when it is sent as null.
        /// </summary>
        private static string? GetSentPromptCacheKey(CapturingHandler handler)
        {
            using JsonDocument document = JsonDocument.Parse(handler.RequestBody);
            if (!document.RootElement.TryGetProperty("prompt_cache_key", out JsonElement key))
                return null;

            Assert.AreEqual(JsonValueKind.String, key.ValueKind);
            return key.GetString();
        }

        private static string ToResponse(string usage, bool streaming) => streaming ? ToEventStream(usage) : ToCompletion(usage);

        private static string ToCompletion(string usage) =>
            @"{""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0,""message"":{""role"":""assistant"",""content"":""Hi""},""finish_reason"":""stop""}],""usage"":" + usage + "}";

        private static string ToEventStream(string usage) =>
            @"data: {""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0,""delta"":{""role"":""assistant"",""content"":""Hi""},""finish_reason"":null}]}" + "\n\n" +
            @"data: {""id"":""test123"",""model"":""mistral-small-latest"",""choices"":[{""index"":0,""delta"":{""content"":""""},""finish_reason"":""stop""}],""usage"":" + usage + "}\n\n" +
            "data: [DONE]\n\n";

        /// <summary>
        /// Records the request body and returns a canned response, so no API key or network is needed.
        /// </summary>
        private sealed class CapturingHandler(string response) : HttpMessageHandler
        {
            public string RequestBody { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(response, Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
