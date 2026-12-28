using System.Collections.Concurrent;
using System.Net;
using System.Security.Authentication;
using Mistral.SDK.DTOs;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Offline tests that check the Authorization and User-Agent headers when clients share one <see cref="HttpClient"/>.
    /// </summary>
    [TestClass]
    public class RequestHeadersTests
    {
        private const string SdkUserAgent = "tghamm/mistral_sdk";

        [TestMethod]
        [DataRow("completions")]
        [DataRow("streaming")]
        [DataRow("embeddings")]
        [DataRow("models")]
        public async Task EachClientSendsItsOwnKey(string endpoint)
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            using MistralClient first = CreateClient("first", httpClient);
            using MistralClient second = CreateClient("second", httpClient);

            await CallAsync(first, endpoint);
            await CallAsync(second, endpoint);
            await CallAsync(first, endpoint);

            CollectionAssert.AreEqual(new[] { "first", "second", "first" }, handler.Requests.Select(request => request.Host).ToArray());
            AssertOwnKeys(handler);
            Assert.AreEqual(0, httpClient.DefaultRequestHeaders.Count(), "The shared HttpClient was changed.");
        }

        [TestMethod]
        public async Task ParallelRequestsSendTheirOwnKey()
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            using MistralClient first = CreateClient("first", httpClient);
            using MistralClient second = CreateClient("second", httpClient);
            string[] endpoints = ["completions", "streaming", "embeddings", "models"];

            List<Task> calls = new List<Task>();
            for (int i = 0; i < 200; i++)
            {
                MistralClient client = i % 2 == 0 ? first : second;
                string endpoint = endpoints[i / 2 % endpoints.Length];
                calls.Add(Task.Run(() => CallAsync(client, endpoint)));
            }

            await Task.WhenAll(calls);

            Assert.AreEqual(100, handler.Requests.Count(request => request.Host == "first"));
            Assert.AreEqual(100, handler.Requests.Count(request => request.Host == "second"));
            AssertOwnKeys(handler);
            Assert.AreEqual(0, httpClient.DefaultRequestHeaders.Count(), "The shared HttpClient was changed.");
        }

        [TestMethod]
        public async Task KeyReplacesDefaultAuthorizationHeader()
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            httpClient.DefaultRequestHeaders.Add("Authorization", "Bearer key-of-httpclient");
            using MistralClient client = CreateClient("first", httpClient);

            await CallAsync(client, "completions");

            AssertOwnKeys(handler);
            Assert.AreEqual("Bearer key-of-httpclient", httpClient.DefaultRequestHeaders.GetValues("Authorization").Single());
        }

        [TestMethod]
        public async Task DefaultUserAgentHeaderIsKept()
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            httpClient.DefaultRequestHeaders.Add("User-Agent", "my-app/1.0");
            using MistralClient client = CreateClient("first", httpClient);

            await CallAsync(client, "completions");

            CollectionAssert.AreEqual(new[] { "my-app/1.0" }, handler.Requests.Single().UserAgent);
        }

        [TestMethod]
        public async Task ChangedAuthIsUsedByNextRequest()
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            using MistralClient client = CreateClient("first", httpClient);

            await CallAsync(client, "completions");
            client.Auth = new APIAuthentication("new-auth");
            await CallAsync(client, "completions");
            client.Auth.ApiKey = "new-key";
            await CallAsync(client, "completions");

            CollectionAssert.AreEqual(
                new[] { "Bearer key-first", "Bearer new-auth", "Bearer new-key" },
                handler.Requests.Select(request => request.Authorization.Single()).ToArray());
        }

        [TestMethod]
        [DataRow("completions")]
        [DataRow("streaming")]
        [DataRow("embeddings")]
        [DataRow("models")]
        public async Task MissingKeyThrowsUntilKeyIsSet(string endpoint)
        {
            using CapturingHandler handler = new CapturingHandler();
            using HttpClient httpClient = new HttpClient(handler);
            using MistralClient client = CreateClient("first", httpClient);

            client.Auth = null;
            await Assert.ThrowsExactlyAsync<AuthenticationException>(() => CallAsync(client, endpoint));
            client.Auth = new APIAuthentication(null);
            await Assert.ThrowsExactlyAsync<AuthenticationException>(() => CallAsync(client, endpoint));
            Assert.AreEqual(0, handler.Requests.Count, "A request was sent without a key.");

            client.Auth = new APIAuthentication("key-first");
            await CallAsync(client, endpoint);
            AssertOwnKeys(handler);
        }

        /// <summary>
        /// Creates a client with the key "key-{name}". The name is also the host of its requests, so the handler can tell the clients apart.
        /// </summary>
        private static MistralClient CreateClient(string name, HttpClient httpClient) =>
            new MistralClient(new APIAuthentication($"key-{name}"), httpClient) { ApiUrlFormat = $"https://{name}/{{0}}/{{1}}" };

        private static async Task CallAsync(MistralClient client, string endpoint)
        {
            ChatCompletionRequest request = new ChatCompletionRequest("test-model", [new ChatMessage(ChatMessage.RoleEnum.User, "Hello")]);

            switch (endpoint)
            {
                case "completions":
                    await client.Completions.GetCompletionAsync(request);
                    break;
                case "streaming":
                    await foreach (ChatCompletionResponse _ in client.Completions.StreamCompletionAsync(request))
                    {
                    }
                    break;
                case "embeddings":
                    await client.Embeddings.GetEmbeddingsAsync(new EmbeddingRequest("test-model", ["Hello"], EmbeddingRequest.EncodingFormatEnum.Float));
                    break;
                case "models":
                    await client.Models.GetModelsAsync();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(endpoint), endpoint, null);
            }
        }

        private static void AssertOwnKeys(CapturingHandler handler)
        {
            Assert.IsTrue(handler.Requests.Count > 0, "No request was sent.");

            foreach (CapturedRequest request in handler.Requests)
            {
                CollectionAssert.AreEqual(new[] { $"Bearer key-{request.Host}" }, request.Authorization);
                CollectionAssert.AreEqual(new[] { SdkUserAgent }, request.UserAgent);
            }
        }

        private sealed record CapturedRequest(string Host, string[] Authorization, string[] UserAgent);

        private sealed class CapturingHandler : HttpMessageHandler
        {
            private const string Response = @"{ ""choices"": [ { ""message"": { ""role"": ""assistant"" }, ""delta"": { ""role"": ""assistant"" } } ] }";

            public ConcurrentQueue<CapturedRequest> Requests { get; } = new ConcurrentQueue<CapturedRequest>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                await Task.Yield();

                Requests.Enqueue(new CapturedRequest(
                    request.RequestUri!.Host,
                    request.Headers.GetValues("Authorization").ToArray(),
                    request.Headers.GetValues("User-Agent").ToArray()));

                string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
                string response = body.Contains("\"stream\":true") ? $"data: {Response}\n\ndata: [DONE]\n\n" : Response;

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
            }
        }
    }
}
