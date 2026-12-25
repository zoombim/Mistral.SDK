using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;
using Mistral.SDK.DTOs.Conversations;

namespace Mistral.SDK.Completions
{
    /// <remarks>
    /// Web search only works on <c>/v1/conversations</c>, so the <see cref="IChatClient"/> sends its requests there when
    /// <see cref="ChatOptions.Tools"/> has a <see cref="HostedWebSearchTool"/>. Mistral does not keep the conversation:
    /// every request has the full history, the same as on <c>/v1/chat/completions</c>.
    /// <list type="bullet">
    /// <item><description>Mistral can charge for each search, on top of the tokens.</description></item>
    /// <item><description>A <see cref="NotSupportedException"/> is thrown for options that this endpoint does not accept.</description></item>
    /// <item><description>Searches are not sent back, only the text of earlier answers. When the model searches and calls a function in the same response, it can search again after the function result.</description></item>
    /// <item><description>The endpoint has no finish reason, so an answer that was cut off by <see cref="ChatOptions.MaxOutputTokens"/> also ends with <see cref="ChatFinishReason.Stop"/>.</description></item>
    /// </list>
    /// </remarks>
    public partial class CompletionsEndpoint
    {
        private string ConversationsUrl => string.Format(Client.ApiUrlFormat, Client.ApiVersion, "conversations");

        private static bool HasWebSearch(ChatOptions options) => options?.Tools?.Any(t => t is HostedWebSearchTool) is true;

        private async Task<ChatResponse> GetWebSearchResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions options, CancellationToken cancellationToken)
        {
            ConversationRequest request = CreateConversationRequest(messages, options);
            using HttpResponseMessage httpResponse = await HttpRequestRaw(ConversationsUrl, HttpMethod.Post, request, cancellationToken: cancellationToken).ConfigureAwait(false);
#if NET8_0_OR_GREATER
            string json = await httpResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
#else
            string json = await httpResponse.Content.ReadAsStringAsync().ConfigureAwait(false);
#endif
            ConversationResponse response = JsonSerializer.Deserialize<ConversationResponse>(json);

            List<AIContent> contents = [];
            bool hasFunctionCall = false;
            foreach (ConversationOutput output in response.Outputs)
            {
                switch (output.Type)
                {
                    case "tool.execution":
                        AddSearch(output, contents);
                        break;

                    case "message.output":
                        AddMessage(output.Content, contents);
                        break;

                    case "function.call":
                        contents.Add(ToFunctionCall(output.ToolCallId, output.Name, ToJson(output.Arguments)));
                        hasFunctionCall = true;
                        break;
                }
            }

            // ChatResponse.ConversationId stays empty: with it, callers would send only new messages next time.
            return new ChatResponse(new Microsoft.Extensions.AI.ChatMessage(ChatRole.Assistant, contents) { MessageId = response.ConversationId })
            {
                ResponseId = response.ConversationId,
                ModelId = response.Outputs.LastOrDefault(o => o.Model is not null)?.Model ?? request.Model,
                FinishReason = hasFunctionCall ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
                Usage = ToUsageDetails(response.Usage),
                RawRepresentation = response,
            };
        }

        private async IAsyncEnumerable<ChatResponseUpdate> StreamWebSearchResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ConversationRequest request = CreateConversationRequest(messages, options);
            Dictionary<string, StringBuilder> searchArguments = [];
            SortedDictionary<int, StreamedFunctionCall> functionCalls = new();
            string responseId = null;
            string model = request.Model;

            await foreach (ConversationStreamEvent streamEvent in StreamConversationAsync(request, cancellationToken).ConfigureAwait(false))
            {
                List<AIContent> contents = [];
                ChatFinishReason? finishReason = null;
                model = streamEvent.Model ?? model;

                switch (streamEvent.Type)
                {
                    case "conversation.response.started":
                        responseId = streamEvent.ConversationId;
                        break;

                    case "tool.execution.started":
                        // Shows that a search is running. The query is not complete yet, so the call is returned again with its results.
                        contents.Add(new WebSearchToolCallContent(streamEvent.Id));
                        searchArguments[streamEvent.Id] = new StringBuilder(ToJson(streamEvent.Arguments));
                        break;

                    case "tool.execution.delta" when searchArguments.TryGetValue(streamEvent.Id, out StringBuilder arguments):
                        arguments.Append(ToJson(streamEvent.Arguments));
                        break;

                    case "tool.execution.done" when searchArguments.TryGetValue(streamEvent.Id, out StringBuilder arguments):
                        AddSearch(
                            new ConversationOutput
                            {
                                Type = "tool.execution",
                                Id = streamEvent.Id,
                                Name = streamEvent.Name,
                                Arguments = JsonSerializer.SerializeToElement(arguments.ToString()),
                                Info = streamEvent.Info,
                            },
                            contents);
                        break;

                    case "message.output.delta":
                        AddMessage(streamEvent.Content, contents);
                        break;

                    case "function.call.delta":
                        if (!functionCalls.TryGetValue(streamEvent.OutputIndex, out StreamedFunctionCall functionCall))
                        {
                            functionCall = new StreamedFunctionCall(streamEvent.ToolCallId, streamEvent.Name);
                            functionCalls.Add(streamEvent.OutputIndex, functionCall);
                        }

                        functionCall.Arguments.Append(ToJson(streamEvent.Arguments));
                        break;

                    case "conversation.response.done":
                        contents.AddRange(functionCalls.Values.Select(c => ToFunctionCall(c.CallId, c.Name, c.Arguments.ToString())));
                        if (ToUsageDetails(streamEvent.Usage) is { } usage)
                            contents.Add(new UsageContent(usage));
                        finishReason = functionCalls.Count > 0 ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop;
                        break;

                    case "conversation.response.error":
                        throw new HttpRequestException($"Mistral stopped the response with error {streamEvent.Code}: {streamEvent.Message}");
                }

                if (contents.Count > 0 || finishReason is not null)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, contents)
                    {
                        MessageId = responseId,
                        ResponseId = responseId,
                        ModelId = model,
                        FinishReason = finishReason,
                        RawRepresentation = streamEvent,
                    };
                }

                if (finishReason is not null)
                    yield break;
            }

            // Without this, a lost connection looks like a complete answer, and function calls would go missing.
            throw new HttpRequestException("The stream of Mistral ended before the response was complete.");
        }

        private async IAsyncEnumerable<ConversationStreamEvent> StreamConversationAsync(
            ConversationRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            request.Stream = true;
            using HttpResponseMessage response = await HttpRequestRaw(ConversationsUrl, HttpMethod.Post, request, true, cancellationToken).ConfigureAwait(false);
#if NET8_0_OR_GREATER
            using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#else
            using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
#endif
            using StreamReader reader = new(stream);
            StringBuilder data = new();
            string line;
#if NET8_0_OR_GREATER
            while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) != null)
#else
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
#endif
            {
                // The "event:" lines are skipped, because the data has the name of the event too.
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    data.AppendLine(line.Substring("data:".Length));
                }
                else if (line.Length == 0 && data.Length > 0) // an empty line indicates the end of an event
                {
                    yield return JsonSerializer.Deserialize<ConversationStreamEvent>(data.ToString());
                    data.Clear();
                }
            }
        }

        /// <summary>
        /// Moves a request for <c>/v1/chat/completions</c> to the format of <c>/v1/conversations</c>, so that
        /// the history, tools and settings are handled the same way with and without web search.
        /// </summary>
        private ConversationRequest CreateConversationRequest(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions options)
        {
            ChatCompletionRequest completionRequest = CreateRequest(messages, options);
            ThrowIfNotSupported(options, completionRequest);

            ConversationRequest request = new()
            {
                Model = completionRequest.Model,
                CompletionArgs = new ConversationCompletionArgs
                {
                    Temperature = completionRequest.Temperature,
                    TopP = completionRequest.TopP,
                    MaxTokens = completionRequest.MaxTokens,
                    RandomSeed = completionRequest.RandomSeed,
                    Stop = options.StopSequences,
                    PresencePenalty = options.PresencePenalty,
                    FrequencyPenalty = options.FrequencyPenalty,
                    ResponseFormat = completionRequest.ResponseFormat,
                    ReasoningEffort = completionRequest.ReasoningEffort,
                    ToolChoice = options.ToolMode is NoneChatToolMode ? ToolChoiceType.none : ToolChoiceType.Auto,
                },
            };

            request.Tools.Add(new ConversationTool("web_search"));
            if (completionRequest.Tools is not null)
                request.Tools.AddRange(completionRequest.Tools.Select(t => new ConversationTool("function") { Function = t.Function }));

            foreach (DTOs.ChatMessage message in completionRequest.Messages)
            {
                object content = message.ContentChunks is { Count: > 0 } ? message.ContentChunks : message.Content;

                switch (message.Role)
                {
                    case DTOs.ChatMessage.RoleEnum.System:
                        request.Instructions = message.Content;
                        break;

                    case DTOs.ChatMessage.RoleEnum.Tool:
                        request.Inputs.Add(new ConversationInput("function.result") { ToolCallId = message.ToolCallId, Result = message.Content ?? string.Empty });
                        break;

                    default:
                        if (content is not (null or ""))
                        {
                            string role = message.Role == DTOs.ChatMessage.RoleEnum.Assistant ? "assistant" : "user";
                            request.Inputs.Add(new ConversationInput("message.input") { Role = role, Content = content });
                        }

                        foreach (ToolCall toolCall in message.ToolCalls ?? [])
                        {
                            request.Inputs.Add(new ConversationInput("function.call")
                            {
                                ToolCallId = toolCall.Id,
                                Name = toolCall.Function.Name,
                                Arguments = toolCall.Function.Arguments ?? new JsonObject(),
                            });
                        }
                        break;
                }
            }

            return request;
        }

        private static void ThrowIfNotSupported(ChatOptions options, ChatCompletionRequest request)
        {
            AITool otherTool = options.Tools.FirstOrDefault(t => t is not (HostedWebSearchTool or AIFunctionDeclaration));

            string notSupported =
                otherTool is not null ? $"The tool {otherTool.Name}" :
                options.Tools.Any(t => t is HostedWebSearchTool && t.AdditionalProperties.Count > 0) ? $"{nameof(HostedWebSearchTool)}.{nameof(AITool.AdditionalProperties)}" :
                options.ToolMode is RequiredChatToolMode ? nameof(RequiredChatToolMode) :
                options.ConversationId is not null ? $"{nameof(ChatOptions)}.{nameof(ChatOptions.ConversationId)}" :
                options.TopK is not null ? $"{nameof(ChatOptions)}.{nameof(ChatOptions.TopK)}" :
                !request.ParallelToolCalls ? $"Turning off {nameof(ChatOptions)}.{nameof(ChatOptions.AllowMultipleToolCalls)}" :
                request.SafePrompt ? $"{nameof(ChatCompletionRequest)}.{nameof(ChatCompletionRequest.SafePrompt)}" :
                null;

            if (notSupported is not null)
                throw new NotSupportedException($"{notSupported} is not supported by Mistral together with web search.");
        }

        private static FunctionCallContent ToFunctionCall(string callId, string name, string arguments) =>
            new(callId, name, string.IsNullOrWhiteSpace(arguments) ? null : JsonSerializer.Deserialize<Dictionary<string, object>>(arguments));

        /// <summary>
        /// Arguments are an object, or a text with its JSON.
        /// </summary>
        private static string ToJson(JsonElement? arguments) =>
            arguments is { ValueKind: JsonValueKind.Object } json ? json.GetRawText() : arguments?.GetString();

        private static UsageDetails ToUsageDetails(ConversationUsage usage)
        {
            if (usage is null)
                return null;

            UsageDetails details = new()
            {
                InputTokenCount = usage.PromptTokens,
                OutputTokenCount = usage.CompletionTokens,
                TotalTokenCount = usage.TotalTokens,
            };

            if (usage.ConnectorTokens is { } connectorTokens)
                (details.AdditionalCounts ??= [])["connector_tokens"] = connectorTokens;

            foreach (KeyValuePair<string, int> connector in usage.Connectors ?? [])
                (details.AdditionalCounts ??= [])[connector.Key] = connector.Value;

            return details;
        }

        private sealed class StreamedFunctionCall(string callId, string name)
        {
            public string CallId { get; } = callId;

            public string Name { get; } = name;

            public StringBuilder Arguments { get; } = new();
        }

        private static void AddSearch(ConversationOutput search, List<AIContent> target)
        {
            string id = search.Id ?? string.Empty;
            WebSearchToolCallContent call = new(id);
            if (GetString(ParseOrDefault(ToJson(search.Arguments)), "query") is { } query)
                call.Queries = [query];

            target.Add(call);
            target.Add(new WebSearchToolResultContent(id) { Outputs = GetPages(search.Info), RawRepresentation = search });
        }

        /// <summary>
        /// Reads the web pages that a search found. The result is a text with the JSON of all pages by their id.
        /// </summary>
        private static List<AIContent> GetPages(JsonElement? info)
        {
            List<AIContent> pages = [];
            JsonElement result = ParseOrDefault(GetString(info.GetValueOrDefault(), "result"));
            if (result.ValueKind != JsonValueKind.Object)
                return pages;

            foreach (JsonProperty page in result.EnumerateObject())
            {
                if (GetUrl(page.Value) is { } url)
                {
                    pages.Add(new UriContent(url, "text/html")
                    {
                        // Some models refer to a page with its id in the text of the answer.
                        AdditionalProperties = new AdditionalPropertiesDictionary { ["id"] = page.Name, ["title"] = GetString(page.Value, "title") },
                        RawRepresentation = page.Value,
                    });
                }
            }

            return pages;
        }

        /// <summary>
        /// Adds the content of a message: a text, a chunk or a list of chunks.
        /// </summary>
        private static void AddMessage(JsonElement? content, List<AIContent> target)
        {
            switch (content?.ValueKind)
            {
                case JsonValueKind.String:
                    AddText(content.Value.GetString(), target);
                    break;

                case JsonValueKind.Array:
                    foreach (JsonElement chunk in content.Value.EnumerateArray())
                        AddMessage(chunk, target);
                    break;

                case JsonValueKind.Object:
                    AddChunk(content.Value, target);
                    break;
            }
        }

        private static void AddText(string text, List<AIContent> target)
        {
            if (!string.IsNullOrEmpty(text))
                target.Add(new TextContent(text));
        }

        private static void AddChunk(JsonElement chunk, List<AIContent> target)
        {
            switch (GetString(chunk, "type"))
            {
                case "text":
                    AddText(GetString(chunk, "text"), target);
                    break;

                case "thinking" when chunk.TryGetProperty("thinking", out JsonElement parts) && parts.ValueKind == JsonValueKind.Array:
                    string thinking = string.Concat(parts.EnumerateArray().Select(p => GetString(p, "text")));
                    if (thinking.Length > 0)
                        target.Add(new TextReasoningContent(thinking));
                    break;

                case "tool_reference":
                    // A source follows the text that it belongs to. In a stream that text was already returned,
                    // so the annotation then gets a content of its own.
                    AIContent cited = target.LastOrDefault();
                    if (cited is not TextContent && cited?.GetType() != typeof(AIContent))
                    {
                        cited = new AIContent();
                        target.Add(cited);
                    }

                    (cited.Annotations ??= []).Add(new CitationAnnotation
                    {
                        Title = GetString(chunk, "title"),
                        Url = GetUrl(chunk),
                        Snippet = GetString(chunk, "description"),
                        ToolName = GetString(chunk, "tool"),
                        RawRepresentation = chunk,
                    });
                    break;
            }
        }

        private static string GetString(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(name, out JsonElement value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        private static Uri GetUrl(JsonElement element) =>
            Uri.TryCreate(GetString(element, "url"), UriKind.Absolute, out Uri url) ? url : null;

        /// <summary>
        /// Queries and results are only extra information, so an unexpected format must not fail the whole answer.
        /// </summary>
        private static JsonElement ParseOrDefault(string json)
        {
            try
            {
                return string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<JsonElement>(json);
            }
            catch (JsonException)
            {
                return default;
            }
        }
    }
}
