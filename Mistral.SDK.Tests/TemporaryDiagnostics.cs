using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Mistral.SDK.Tests
{
    /// <summary>
    /// Temporary: compares ways to combine tools with a schema. Always fails, so that CI prints the report.
    /// </summary>
    [TestClass]
    public class TemporaryDiagnostics
    {
        private const string Schema = @"{""type"":""object"",""properties"":{""name"":{""type"":""string""},""age"":{""type"":""integer""}},""required"":[""name"",""age""],""additionalProperties"":false}";
        private const string Instruction = "Output only the raw JSON object as your final answer, without any text or code fences around it.";
        private const string AnswerTool = "submit_answer";

        private enum Way { ToolsOnly, NoInstruction, Instruction, AnswerTool, SecondRequest, RetryWhenNotJson, NoTools }

        private sealed record Variant(Way Way, string Model, int Runs, string? Effort = null, bool DropThinking = false, bool Streaming = false, bool Chained = true)
        {
            public string Name => $"{Way}{(DropThinking ? " + thinking dropped" : "")}{(Streaming ? " + streaming" : "")} | {Model}{(Effort is null ? "" : " " + Effort)}";
        }

        private sealed record Result(Variant Variant, bool Answered, bool ExpectedCalls, string Verdict, long Milliseconds, RewritingHandler Handler);

        [TestMethod]
        public async Task Report()
        {
            const string Large = ModelDefinitions.MistralLarge;
            const string Small = ModelDefinitions.MistralSmall;

            List<Variant> variants = [];
            foreach (Way way in new[] { Way.NoInstruction, Way.Instruction, Way.AnswerTool, Way.SecondRequest, Way.RetryWhenNotJson })
            {
                variants.Add(new Variant(way, Large, 12, Chained: false));
                variants.Add(new Variant(way, Small, 12, "high"));
            }
            variants.Add(new Variant(Way.ToolsOnly, Small, 12, "high", DropThinking: true));
            variants.Add(new Variant(Way.ToolsOnly, Small, 12, "high"));
            variants.Add(new Variant(Way.Instruction, Small, 12, "high", Streaming: true));
            variants.Add(new Variant(Way.Instruction, Large, 6, Streaming: true, Chained: false));
            variants.Add(new Variant(Way.NoTools, Small, 4, "high"));
            variants.Add(new Variant(Way.NoTools, Large, 4, Chained: false));

            // Interleaved, so that a slow or limited moment of the API does not hit one variant only.
            Dictionary<string, SemaphoreSlim> gates = new() { [Large] = new(6), [Small] = new(5) };
            Result[] results = await Task.WhenAll(Enumerable.Range(0, 12)
                .SelectMany(run => variants.Where(variant => run < variant.Runs))
                .Select(async variant =>
                {
                    await gates[variant.Model].WaitAsync();
                    try
                    {
                        return await Run(variant);
                    }
                    finally
                    {
                        gates[variant.Model].Release();
                    }
                }));

            StringBuilder report = new("DIAG\n");
            foreach (Variant variant in variants.OrderBy(variant => variant.Model).ThenBy(variant => variant.Way))
            {
                Result[] all = results.Where(result => result.Variant == variant).ToArray();
                Result[] own = all.Where(result => !result.Verdict.StartsWith("ERROR")).ToArray();
                if (own.Length == 0)
                {
                    report.AppendLine($"COUNT {variant.Name}: only errors");
                    continue;
                }
                report.AppendLine($"COUNT {variant.Name}: answer {own.Count(result => result.Answered)}/{own.Length}, answer without extra calls {own.Count(result => result.Answered && result.ExpectedCalls)}/{own.Length}, errors {all.Length - own.Length}, avg {own.Average(result => result.Milliseconds):0} ms, avg {own.Average(result => result.Handler.Requests):0.0} requests, avg {own.Average(result => result.Handler.OutputTokens):0} output tokens, 429 {all.Sum(result => result.Handler.RateLimited)}");
            }
            foreach (Variant variant in variants)
            {
                Result[] own = results.Where(result => result.Variant == variant).ToArray();
                foreach (Result result in own.Where(result => result.Verdict != "OK").Take(3).Concat(own.Where(result => result.Verdict == "OK").Take(1)))
                {
                    report.AppendLine($"[{variant.Name}] {result.Verdict}\n{result.Handler.Report}");
                }
            }

            Assert.Fail(report.ToString());
        }

        private static async Task<Result> Run(Variant variant)
        {
            RewritingHandler handler = new(variant);
            List<string> calls = [];
            string verdict;
            bool answered = false;
            bool expected = false;
            long start = Environment.TickCount64;

            try
            {
                IChatClient client = new MistralClient(null, new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(180) }).Completions
                    .AsBuilder()
                    .UseFunctionInvocation(configure: invocation => invocation.MaximumIterationsPerRequest = 5)
                    .Build();

                using JsonDocument schema = JsonDocument.Parse(Schema);
                ChatOptions options = new()
                {
                    ModelId = variant.Model,
                    MaxOutputTokens = 2048,
                    Instructions = variant.Chained ? "You are a friendly assistant that answers questions about people." : null,
                    RawRepresentationFactory = _ => new ChatCompletionRequest { ReasoningEffort = variant.Effort },
                    ResponseFormat = ChatResponseFormat.ForJsonSchema(schema.RootElement.Clone()),
                    Tools = !variant.Chained
                        ? [AIFunctionFactory.Create((string personName) => { lock (calls) calls.Add("age"); return 47; }, "GetPersonAge", "Gets the age of the person whose name is specified.")]
                        :
                    [
                        AIFunctionFactory.Create((string personName) => { lock (calls) calls.Add("id"); return "P-8315"; }, "GetPersonId", "Gets the id of the person whose name is specified."),
                        AIFunctionFactory.Create((string personId) => { lock (calls) calls.Add("age"); return personId == "P-8315" ? "47" : "Unknown person id."; }, "GetPersonAge", "Gets the age of the person whose id is specified.")
                    ]
                };

                ChatMessage[] messages = [new ChatMessage(ChatRole.User, variant.Chained ? "How old is Alice?" : "How old is Alice? Call GetPersonAge to find out.")];
                ChatResponse response = variant.Streaming
                    ? await client.GetStreamingResponseAsync(messages, options).ToChatResponseAsync()
                    : await client.GetResponseAsync(messages, options);

                string called = string.Join(",", calls);
                expected = called == (variant.Chained ? "id,age" : "age");
                string text = response.Messages.Last().Text;
                string problem = variant.Way == Way.ToolsOnly ? (text.Contains("47") ? "" : "NO ANSWER") : Check(text);
                answered = problem == "";
                verdict = answered && expected ? "OK" : $"{(answered ? "EXTRA CALLS" : problem)}, calls {called}";
            }
            catch (Exception e)
            {
                verdict = "ERROR " + Shorten(e.GetType().Name + ": " + e.Message, 300);
            }

            return new Result(variant, answered, expected, verdict, Environment.TickCount64 - start, handler);
        }

        private static string Check(string text)
        {
            try
            {
                using JsonDocument answer = JsonDocument.Parse(text);
                return answer.RootElement.EnumerateObject().Count() != 2 || !answer.RootElement.TryGetProperty("name", out _) ? "WRONG FIELDS"
                    : answer.RootElement.GetProperty("age").GetInt32() != 47 ? "WRONG AGE " + answer.RootElement.GetProperty("age").GetInt32()
                    : "";
            }
            catch (Exception e)
            {
                return $"NOT JSON ({e.GetType().Name})";
            }
        }

        private static string Shorten(string text, int length)
        {
            text = text.Replace("\r", "").Replace("\n", "\\n");
            return text.Length <= length ? text : text[..(length - 80)] + " ... " + text[^75..];
        }

        /// <summary>
        /// Rewrites the request of the SDK to the way that is measured, and the response back to what the SDK expects.
        /// </summary>
        private sealed class RewritingHandler(Variant variant) : DelegatingHandler(new HttpClientHandler())
        {
            private readonly Way way = variant.Way;

            public StringBuilder Report { get; } = new();
            public int Requests { get; private set; }
            public int RateLimited { get; private set; }
            public int OutputTokens { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                JsonObject body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                JsonArray messages = body["messages"]!.AsArray();

                if (way != Way.Instruction && messages[0]!["role"]!.GetValue<string>() == "system")
                {
                    string system = messages[0]!["content"]!.GetValue<string>();
                    if (system == Instruction)
                    {
                        messages.RemoveAt(0);
                    }
                    else
                    {
                        messages[0]!["content"] = system.Replace("\n" + Instruction, "");
                    }
                }

                if (variant.DropThinking)
                {
                    foreach (JsonNode? sent in messages)
                    {
                        if (sent!["role"]!.GetValue<string>() == "assistant" && sent["content"] is JsonArray)
                        {
                            sent["content"] = "";
                        }
                    }
                }

                JsonNode? responseFormat = body["response_format"];
                switch (way)
                {
                    case Way.ToolsOnly:
                    case Way.SecondRequest:
                        body.Remove("response_format");
                        break;
                    case Way.NoTools:
                        body.Remove("tools");
                        body.Remove("tool_choice");
                        body.Remove("parallel_tool_calls");
                        break;
                    case Way.AnswerTool:
                        body.Remove("response_format");
                        body["tool_choice"] = "any";
                        body["tools"]!.AsArray().Add(JsonNode.Parse(@"{""type"":""function"",""function"":{""name"":""" + AnswerTool + @""",""description"":""Submits the final answer."",""strict"":true,""parameters"":" + Schema + "}}"));
                        break;
                }

                (HttpStatusCode status, JsonObject? response, string text) = await Send(request, body, cancellationToken);
                JsonObject? message = response?["choices"]?[0]?["message"]?.AsObject();
                JsonArray? toolCalls = message?["tool_calls"] as JsonArray;

                bool finished = message is not null && toolCalls is not { Count: > 0 };
                if (finished && (way == Way.SecondRequest || way == Way.RetryWhenNotJson && Check(TextOf(message!["content"])).StartsWith("NOT JSON")))
                {
                    // The tools stay in the request, but the model can't call them, so the API only allows the JSON.
                    body["response_format"] = responseFormat!.DeepClone();
                    body["tool_choice"] = "none";
                    (status, response, text) = await Send(request, body, cancellationToken);
                }
                else if (way == Way.AnswerTool && toolCalls is { Count: > 0 })
                {
                    JsonNode[] answers = toolCalls.Where(call => call!["function"]!["name"]!.GetValue<string>() == AnswerTool).Select(call => call!).ToArray();
                    foreach (JsonNode answer in answers)
                    {
                        toolCalls.Remove(answer);
                    }
                    if (toolCalls.Count == 0 && answers.Length > 0)
                    {
                        message!["content"] = answers[0]["function"]!["arguments"]!.GetValue<string>();
                        message["tool_calls"] = null;
                        response!["choices"]![0]!["finish_reason"] = "stop";
                    }
                    text = response!.ToJsonString();
                }

                return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json"), RequestMessage = request };
            }

            private static string TextOf(JsonNode? content) => content is JsonArray chunks
                ? string.Concat(chunks.Where(chunk => chunk!["type"]!.GetValue<string>() == "text").Select(chunk => chunk!["text"]!.GetValue<string>()))
                : content?.GetValue<string>() ?? "";

            private async Task<(HttpStatusCode Status, JsonObject? Response, string Text)> Send(HttpRequestMessage original, JsonObject body, CancellationToken cancellationToken)
            {
                Requests++;
                long start = Environment.TickCount64;
                HttpResponseMessage response;
                for (int attempt = 1; ; attempt++)
                {
                    HttpRequestMessage request = new(HttpMethod.Post, original.RequestUri) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
                    foreach (KeyValuePair<string, IEnumerable<string>> header in original.Headers)
                    {
                        request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }

                    start = Environment.TickCount64;
                    response = await base.SendAsync(request, cancellationToken);
                    if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == 8)
                    {
                        break;
                    }

                    RateLimited++;
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
                string text = await response.Content.ReadAsStringAsync(cancellationToken);
                JsonObject? json = null;

                try
                {
                    json = JsonNode.Parse(text) as JsonObject;
                    JsonNode choice = json!["choices"]![0]!;
                    OutputTokens += json["usage"]!["completion_tokens"]!.GetValue<int>();
                    Report.AppendLine($"    {(int)response.StatusCode} {Environment.TickCount64 - start}ms prompt_tokens={json["usage"]!["prompt_tokens"]} finish={choice["finish_reason"]} tokens={json["usage"]!["completion_tokens"]} content={Shorten(choice["message"]!["content"]?.ToJsonString() ?? "null", 330)} calls={Shorten(choice["message"]!["tool_calls"]?.ToJsonString() ?? "null", 200)}");
                }
                catch (Exception)
                {
                    Report.AppendLine($"    {(int)response.StatusCode} {Shorten(text, 330)}");
                }

                return (response.StatusCode, json, text);
            }
        }
    }
}
