using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;

namespace Mistral.SDK.Tests
{
    [TestClass]
    public class ReasoningEffortTests
    {
        [TestMethod]
        [DataRow(ReasoningEffort.None, "none", false)]
        [DataRow(ReasoningEffort.None, "none", true)]
        [DataRow(ReasoningEffort.Low, "low", false)]
        [DataRow(ReasoningEffort.Low, "low", true)]
        [DataRow(ReasoningEffort.Medium, "medium", false)]
        [DataRow(ReasoningEffort.Medium, "medium", true)]
        [DataRow(ReasoningEffort.High, "high", false)]
        [DataRow(ReasoningEffort.High, "high", true)]
        [DataRow(ReasoningEffort.ExtraHigh, "xhigh", false)]
        [DataRow(ReasoningEffort.ExtraHigh, "xhigh", true)]
        public async Task TestEffortIsSent(ReasoningEffort effort, string expected, bool streaming)
        {
            JsonElement body = await GetSentBody(new ChatOptions { Reasoning = new ReasoningOptions { Effort = effort } }, streaming);

            Assert.AreEqual(expected, body.GetProperty("reasoning_effort").GetString());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestUnsetEffortIsLeftOut(bool streaming)
        {
            ChatOptions?[] unset =
            [
                null,
                new ChatOptions(),
                new ChatOptions { Reasoning = new ReasoningOptions() },
                new ChatOptions { Reasoning = new ReasoningOptions { Output = ReasoningOutput.Full } }
            ];

            foreach (ChatOptions? options in unset)
            {
                JsonElement body = await GetSentBody(options, streaming);

                Assert.IsFalse(body.TryGetProperty("reasoning_effort", out _));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestEffortOfRawRequestWins(bool streaming)
        {
            JsonElement body = await GetSentBody(new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
                RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = "max" }
            }, streaming);

            Assert.AreEqual("max", body.GetProperty("reasoning_effort").GetString());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task TestEffortIsAddedToRawRequest(bool streaming)
        {
            JsonElement body = await GetSentBody(new ChatOptions
            {
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.Low },
                RawRepresentationFactory = _ => new ChatCompletionRequest { SafePrompt = true }
            }, streaming);

            Assert.IsTrue(body.GetProperty("safe_prompt").GetBoolean());
            Assert.AreEqual("low", body.GetProperty("reasoning_effort").GetString());
        }

        /// <summary>
        /// Temporary: shows in the CI log how the API answers to each level. Replaced by a stable test before the merge.
        /// </summary>
        [TestMethod]
        public async Task ProbeEffortsOnMistral()
        {
            IChatClient client = new MistralClient().Completions;
            StringBuilder report = new();

            foreach ((string model, string? effort) in new (string, string?)[]
            {
                (ModelDefinitions.MistralSmall, null),
                (ModelDefinitions.MistralSmall, "none"),
                (ModelDefinitions.MistralSmall, "low"),
                (ModelDefinitions.MistralSmall, "medium"),
                (ModelDefinitions.MistralSmall, "high"),
                (ModelDefinitions.MistralSmall, "xhigh"),
                (ModelDefinitions.MistralSmall, "not-a-level"),
                ("ministral-8b-latest", "high")
            })
            {
                string outcome;
                try
                {
                    ChatResponse response = await client.GetResponseAsync("What is 17 * 23?", new ChatOptions
                    {
                        ModelId = model,
                        MaxOutputTokens = 2048,
                        RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = effort }
                    });
                    int thinking = response.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().Sum(c => c.Text.Length);
                    outcome = $"accepted by {response.ModelId}, thinking {thinking} chars, output tokens {response.Usage?.OutputTokenCount}";
                }
                catch (HttpRequestException e)
                {
                    outcome = "rejected: " + e.Message.ReplaceLineEndings(" ");
                }

                report.AppendLine($"PROBE {model} {effort ?? "(unset)"}: {outcome}");
                await Task.Delay(1000);
            }

            Assert.Fail(Environment.NewLine + report);
        }

        private static async Task<JsonElement> GetSentBody(ChatOptions? options, bool streaming)
        {
            CapturingHandler handler = new(streaming
                ? @"data: {""id"":""test123"",""model"":""test-model"",""choices"":[{""index"":0,""delta"":{""content"":""Hi""},""finish_reason"":""stop""}]}" + "\n\ndata: [DONE]\n\n"
                : @"{""id"":""test123"",""model"":""test-model"",""choices"":[{""index"":0,""message"":{""role"":""assistant"",""content"":""Hi""},""finish_reason"":""stop""}]}");
            IChatClient client = new MistralClient(new APIAuthentication("test"), new HttpClient(handler)).Completions;

            ChatResponse response = streaming
                ? await client.GetStreamingResponseAsync("Hello", options).ToChatResponseAsync()
                : await client.GetResponseAsync("Hello", options);

            Assert.AreEqual("Hi", response.Text);
            Assert.AreEqual(streaming, handler.Body.TryGetProperty("stream", out JsonElement stream) && stream.GetBoolean());
            return handler.Body;
        }

        /// <summary>
        /// Records the request body and returns a canned response, so no API key or network is needed.
        /// </summary>
        private sealed class CapturingHandler(string response) : HttpMessageHandler
        {
            public JsonElement Body { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(cancellationToken));

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(response, Encoding.UTF8, "application/json")
                };
            }
        }
    }
}
