using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.Extensions.AI;
using Mistral.SDK.Converters;
using Mistral.SDK.DTOs;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mistral.SDK.Completions
{
    public partial class CompletionsEndpoint : IChatClient
    {
        private const string DefaultSchemaName = "response_schema";
        private const string ToolsBeforeJsonInstruction = "If you need information that you do not have, call the tools to get it first. Only then output your final answer, as the raw JSON object without any text or code fences around it.";

        private static readonly Regex s_validFunctionCallIdRegex = new(@"^[a-zA-Z0-9]{9}\z");

        /// <summary>
        /// The key in <see cref="ChatOptions.AdditionalProperties"/> that sets <see cref="ChatCompletionRequest.PromptCacheKey"/>.
        /// The value has to be a non-empty string, anything else is ignored.
        /// </summary>
        public const string PromptCacheKeyOption = "prompt_cache_key";

        async Task<ChatResponse> IChatClient.GetResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions options, CancellationToken cancellationToken)
        {
            var response = await GetCompletionAsync(CreateRequest(messages, options), cancellationToken).ConfigureAwait(false);

            Microsoft.Extensions.AI.ChatMessage message = new(ChatRole.Assistant, ProcessResponseContent(response))
            {
                MessageId = response.Id ?? Guid.NewGuid().ToString("N"),
            };

            var completion = new ChatResponse(message)
            {
                ModelId = response.Model,
                ResponseId = response.Id,
                FinishReason = ToChatFinishReason(response.Choices.FirstOrDefault()?.FinishReason),
                RawRepresentation = response,
            };

            if (response.Usage is { } usage)
            {
                completion.Usage = ToUsageDetails(usage);
            }

            return completion;
        }

        async IAsyncEnumerable<ChatResponseUpdate> IChatClient.GetStreamingResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages, ChatOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ToolCallCollector toolCalls = new();
            ChatCompletionResponse lastResponse = null;

            await foreach (var response in StreamCompletionAsync(CreateRequest(messages, options), cancellationToken).ConfigureAwait(false))
            {
                lastResponse = response;

                foreach (var choice in response.Choices)
                {
                    ChatRole role = choice.Delta?.Role switch
                    {
                        DTOs.ChatMessage.RoleEnum.System => ChatRole.System,
                        DTOs.ChatMessage.RoleEnum.Assistant => ChatRole.Assistant,
                        _ => ChatRole.User,
                    };

                    var update = new ChatResponseUpdate(role, [])
                    {
                        MessageId = response.Id,
                        ModelId = response.Model,
                        RawRepresentation = response,
                        ResponseId = response.Id,
                        FinishReason = ToChatFinishReason(choice.FinishReason),
                    };

                    if (choice.Delta is not null)
                        AddMessageContents(choice.Delta, update.Contents);

                    foreach (AIContent toolCall in toolCalls.Add(choice))
                        update.Contents.Add(toolCall);

                    yield return update;
                }

                if (response.Usage is { } usage)
                {
                    yield return new ChatResponseUpdate()
                    {
                        Contents = new List<AIContent>()
                        {
                            new UsageContent(ToUsageDetails(usage))
                        },
                        MessageId = response.Id,
                        ModelId = response.Model,
                        ResponseId = response.Id,
                    };
                }
            }

            if (toolCalls.GetUnfinished() is { Count: > 0 } unfinished)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, unfinished)
                {
                    MessageId = lastResponse.Id,
                    ModelId = lastResponse.Model,
                    ResponseId = lastResponse.Id,
                };
            }
        }

        private ChatCompletionRequest CreateRequest(IEnumerable<Microsoft.Extensions.AI.ChatMessage> chatMessages, ChatOptions options)
        {
            ChatCompletionRequest request = options?.RawRepresentationFactory?.Invoke(this) as ChatCompletionRequest ?? new();

            request.Messages ??= [];

            if (options?.Instructions is { } instructions)
            {
                request.Messages.Add(new DTOs.ChatMessage(DTOs.ChatMessage.RoleEnum.System, instructions));
            }

            // Reasoning models start over after a tool result when their thinking is missing from the history, see
            // https://docs.mistral.ai/inference/conversations/reasoning. Only the thinking of the current turn is sent back,
            // because earlier turns may come from another model, and models without reasoning reject requests with thinking.
            List<Microsoft.Extensions.AI.ChatMessage> history = chatMessages.ToList();
            int lastUserMessage = history.FindLastIndex(m => m.Role == ChatRole.User);

            request.Messages.AddRange(history.SelectMany((m, index) =>
            {
                return ToChatMessageDTO(m, includeThinking: m.Role == ChatRole.Assistant && index > lastUserMessage);

                static IEnumerable<DTOs.ChatMessage> ToChatMessageDTO(Microsoft.Extensions.AI.ChatMessage m, bool includeThinking)
                {
                    DTOs.ChatMessage.RoleEnum role =
                        m.Role == ChatRole.System ? DTOs.ChatMessage.RoleEnum.System :
                        m.Role == ChatRole.Assistant ? DTOs.ChatMessage.RoleEnum.Assistant :
                        m.Role == ChatRole.Tool ? DTOs.ChatMessage.RoleEnum.Tool :
                        DTOs.ChatMessage.RoleEnum.User;

                    // We collect all multimodal chunks for this message
                    List<ChatMessageContentChunk> chunks = null;
                    List<ToolCall> toolCalls = null;

                    foreach (AIContent content in m.Contents)
                    {
                        switch (content)
                        {
                            case TextContent tc:
                                (chunks ??= []).Add(new ChatMessageContentChunk("text")
                                {
                                    Text = tc.Text
                                });
                                break;

                            case TextReasoningContent trc when includeThinking && !string.IsNullOrEmpty(trc.Text):
                                (chunks ??= []).Add(new ChatMessageContentChunk("thinking")
                                {
                                    Thinking = [new ChatMessageContentChunk("text") { Text = trc.Text }]
                                });
                                break;

                            case DataContent dc:
                                AddUrlChunk(ref chunks, dc.MediaType, dc.Uri);
                                break;

                            case UriContent uc:
                                AddUrlChunk(ref chunks, uc.MediaType, uc.Uri.AbsoluteUri);
                                break;

                            case FunctionCallContent fcc:
                                (toolCalls ??= []).Add(new()
                                {
                                    Id = fcc.CallId,
                                    Function = new ToolCallParameter()
                                    {
                                        Arguments = JsonSerializer.SerializeToNode(fcc.Arguments) ?? new JsonObject(), // required by Mistral
                                        Name = fcc.Name,
                                    }
                                });
                                break;

                            case FunctionResultContent frc:
                                yield return new DTOs.ChatMessage(frc.CallId, frc.CallId, frc.Result?.ToString());
                                break;
                        }
                    }

                    if (toolCalls is { Count: > 0 })
                    {
                        // A single text chunk keeps the string format, anything else is sent as an array.
                        bool isSingleText = chunks is { Count: 1 } && chunks[0].Type == "text";

                        yield return new DTOs.ChatMessage
                        {
                            Role = DTOs.ChatMessage.RoleEnum.Assistant,
                            Content = isSingleText ? chunks[0].Text : string.Empty,
                            ContentChunks = isSingleText ? null : chunks,
                            ToolCalls = toolCalls,
                        };
                        yield break;
                    }

                    // Send the main message (text or multimodal)
                    if (chunks == null || chunks.All(c => c.Type == "thinking"))
                        yield break;

                    // optimization: if it is only a text chunk, we keep the string format (backward compatible)
                    if (chunks.Count == 1 && chunks[0].Type == "text")
                    {
                        yield return new DTOs.ChatMessage(role, chunks[0].Text ?? string.Empty);
                    }
                    else
                    {
                        yield return new DTOs.ChatMessage()
                        {
                            Role = role,
                            Content = string.Empty, // kept for compatibility
                            ContentChunks = chunks  // will be serialized as an array
                        };
                    }
                }
            }));

            // Mistral has a bunch of requirements about the structure of messages. Try to avoid the most common issues.
            {
                const string EmptyMessage = "\u200b";

                // There needs to be at least one user or assistant message.
                if (request.Messages.Count == 0 ||
                    request.Messages.All(m => m.Role is not (DTOs.ChatMessage.RoleEnum.User or DTOs.ChatMessage.RoleEnum.Assistant)))
                {
                    request.Messages.Add(new DTOs.ChatMessage(DTOs.ChatMessage.RoleEnum.User, EmptyMessage));
                }

                // System messages should be at the beginning and consolidated into one message.
                // A message with several parts keeps its text in ContentChunks, so the text is taken from there.
                string systemMessage = string.Join("\n", request.Messages
                    .Where(m => m.Role == DTOs.ChatMessage.RoleEnum.System)
                    .Select(m => m.ContentChunks is { Count: > 0 }
                        ? string.Join("\n", m.ContentChunks.Where(c => c.Type == "text").Select(c => c.Text))
                        : m.Content));
                if (!string.IsNullOrWhiteSpace(systemMessage))
                {
                    request.Messages.RemoveAll(m => m.Role == DTOs.ChatMessage.RoleEnum.System);
                    request.Messages.Insert(0, new(DTOs.ChatMessage.RoleEnum.System, systemMessage));
                }

                // Function call IDs must be in a very specific format, nine [a-zA-Z0-9] characters. Other models use other
                // formats, so those IDs are converted. Calls and results without an ID are paired by their order.
                // The messages can belong to the caller, so copies are changed.
                int callsWithoutId = 0;
                int resultsWithoutId = 0;
                for (int i = 0; i < request.Messages.Count; i++)
                {
                    DTOs.ChatMessage m = request.Messages[i];
                    if (m.Role == DTOs.ChatMessage.RoleEnum.Tool)
                    {
                        DTOs.ChatMessage copy = m.Clone();
                        copy.ToolCallId = ToValidFunctionCallId(m.ToolCallId, ref resultsWithoutId);
                        copy.Name = m.Name == m.ToolCallId ? copy.ToolCallId : m.Name;
                        request.Messages[i] = copy;
                    }
                    else if (m.ToolCalls is { Count: > 0 })
                    {
                        resultsWithoutId = callsWithoutId;

                        DTOs.ChatMessage copy = m.Clone();
                        copy.ToolCalls = [];
                        foreach (ToolCall toolCall in m.ToolCalls)
                        {
                            ToolCall toolCallCopy = toolCall.Clone();
                            toolCallCopy.Id = ToValidFunctionCallId(toolCall.Id, ref callsWithoutId);
                            copy.ToolCalls.Add(toolCallCopy);
                        }
                        request.Messages[i] = copy;
                    }
                }

                // User messages should be consolidated so that two user messages don't appear in a row.
                for (int i = 0; i < request.Messages.Count - 1; i++)
                {
                    if (request.Messages[i].Role != DTOs.ChatMessage.RoleEnum.User)
                    {
                        continue;
                    }

                    int next = i + 1;
                    while (next < request.Messages.Count && request.Messages[next].Role == DTOs.ChatMessage.RoleEnum.User) next++;

                    if (i + 1 < next)
                    {
                        // When merging consecutive user messages, if one of them has ContentChunks, we merge the chunks.
                        for (int j = i + 1; j < next; j++)
                            MergeUserMessages(request.Messages[i], request.Messages[j]);
                        request.Messages.RemoveRange(i + 1, next - (i + 1));
                    }
                }

                // Tool messages must be followed by an assistant message if there's anything next.
                // The results of parallel tool calls are tool messages in a row and have to stay together.
                for (int i = 0; i < request.Messages.Count; i++)
                {
                    if (request.Messages[i].Role == DTOs.ChatMessage.RoleEnum.Tool &&
                        i + 1 < request.Messages.Count &&
                        request.Messages[i + 1].Role is not (DTOs.ChatMessage.RoleEnum.Assistant or DTOs.ChatMessage.RoleEnum.Tool))
                    {
                        request.Messages.Insert(i + 1, new DTOs.ChatMessage(DTOs.ChatMessage.RoleEnum.Assistant, EmptyMessage));
                    }
                }

                // The last message must not be Assistant.
                if (request.Messages[request.Messages.Count - 1].Role == DTOs.ChatMessage.RoleEnum.Assistant)
                {
                    request.Messages.Add(new DTOs.ChatMessage(DTOs.ChatMessage.RoleEnum.User, EmptyMessage));
                }
            }

            request.Model ??= options?.ModelId;
            request.Temperature ??= (decimal?)options?.Temperature;
            request.TopP ??= (decimal?)options?.TopP;
            request.MaxTokens ??= options?.MaxOutputTokens;
            request.PromptCacheKey ??= GetPromptCacheKey(options);
            request.ParallelToolCalls = options?.AllowMultipleToolCalls ?? request.ParallelToolCalls;
            request.RandomSeed ??= (int?)options?.Seed;
            request.ReasoningEffort ??= GetReasoningEffort(options);

            if (options?.ResponseFormat is ChatResponseFormatJson jsonFormat)
            {
                request.ResponseFormat ??= ToResponseFormatDTO(jsonFormat);
            }

            List<Common.Tool> tools = null;
            if (options?.Tools is not null)
            {
                tools = options
                    .Tools
                    .OfType<AIFunctionDeclaration>()
                    .Select(f => new Common.Tool(new Common.Function(
                        f.Name,
                        f.Description,
                        ToFunctionParameters(f.JsonSchema))))
                    .ToList();
            }

            if (tools is { Count: > 0 })
            {
                if (request.Tools is null)
                {
                    request.Tools = tools;
                }
                else
                {
                    tools.AddRange(request.Tools);
                    request.Tools = tools;
                }

                if (options.ToolMode is RequiredChatToolMode r)
                {
                    request.ToolChoice = ToolChoiceType.Any;
                }
                else if (options.ToolMode is AutoChatToolMode or null)
                {
                    request.ToolChoice = ToolChoiceType.Auto;
                }
                else if (options.ToolMode is NoneChatToolMode)
                {
                    request.ToolChoice = ToolChoiceType.none;
                }
            }

            // With tools and a schema, the API lets the model start with a tool call, the JSON or text. Without this instruction,
            // models sometimes skip the tools and return JSON with nulls, or start with text and never get to the JSON.
            // See https://github.com/mistralai/mistral-common/issues/560.
            if (request.ResponseFormat?.Type == ResponseFormat.ResponseFormatEnum.JSON_SCHEMA &&
                request.Tools is { Count: > 0 } &&
                request.ToolChoice != ToolChoiceType.none)
            {
                AddSystemInstruction(request.Messages, ToolsBeforeJsonInstruction);
            }

            return request;

            static void AddSystemInstruction(List<DTOs.ChatMessage> messages, string instruction)
            {
                // System messages are already consolidated into one message at the beginning.
                if (messages[0].Role == DTOs.ChatMessage.RoleEnum.System)
                {
                    messages[0] = new(DTOs.ChatMessage.RoleEnum.System, string.Join("\n", messages[0].Content, instruction));
                }
                else
                {
                    messages.Insert(0, new(DTOs.ChatMessage.RoleEnum.System, instruction));
                }
            }

            static ResponseFormat ToResponseFormatDTO(ChatResponseFormatJson jsonFormat)
            {
                if (jsonFormat.Schema is not { } schema)
                {
                    return new ResponseFormat() { Type = ResponseFormat.ResponseFormatEnum.JSON };
                }

                return new ResponseFormat()
                {
                    Type = ResponseFormat.ResponseFormatEnum.JSON_SCHEMA,
                    JsonSchema = new ResponseFormatJsonSchema()
                    {
                        // The API requires a name, but it is optional in ChatResponseFormat.ForJsonSchema.
                        Name = jsonFormat.SchemaName ?? DefaultSchemaName,
                        Description = jsonFormat.SchemaDescription,
                        Schema = schema,
                        Strict = true,
                    }
                };
            }

            static void MergeUserMessages(DTOs.ChatMessage into, DTOs.ChatMessage other)
            {
                bool intoHasChunks = into.ContentChunks is { Count: > 0 };
                bool otherHasChunks = other.ContentChunks is { Count: > 0 };

                // Fast path: plain text on both sides, keep the legacy string form.
                if (!intoHasChunks && !otherHasChunks)
                {
                    into.Content = string.Join("\n", into.Content, other.Content);
                    return;
                }

                // Otherwise normalise everything to chunks so no text is lost.
                var merged = new List<ChatMessageContentChunk>();
                AppendAsChunks(merged, into);
                AppendAsChunks(merged, other);

                into.ContentChunks = merged;
                into.Content = string.Empty;

                static void AppendAsChunks(List<ChatMessageContentChunk> target, DTOs.ChatMessage msg)
                {
                    bool hasChunks = msg.ContentChunks is { Count: > 0 };

                    // Content of a deserialized message repeats the text of its chunks, so it is not added twice.
                    if (!string.IsNullOrEmpty(msg.Content) &&
                        !(hasChunks && msg.Content == ChatMessageJsonConverter.GetText(msg.ContentChunks)))
                        target.Add(new ChatMessageContentChunk("text") { Text = msg.Content });

                    if (hasChunks)
                        target.AddRange(msg.ContentChunks);
                }
            }

            static void AddUrlChunk(ref List<ChatMessageContentChunk> chunks, string mediaType, string url)
            {
                bool isImage = mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
                (chunks ??= []).Add(new ChatMessageContentChunk(isImage ? "image_url" : "document_url")
                {
                    ImageUrl = isImage ? url : null,
                    DocumentUrl = !isImage ? url : null
                });
            }
        }

        /// <summary>
        /// Returns a valid ID as it is. Any other ID becomes nine characters taken from its hash, so that a call and its
        /// result stay paired and the history is the same on every turn.
        /// </summary>
        private static string ToValidFunctionCallId(string id, ref int missingIds)
        {
            // Mistral uses the text "null" for a call without an ID.
            if (string.IsNullOrWhiteSpace(id) || id == "null")
            {
                id = $"missing id {missingIds++}";
            }
            else if (s_validFunctionCallIdRegex.IsMatch(id))
            {
                return id;
            }

            const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

            using SHA256 sha256 = SHA256.Create();
            byte[] hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(id));
            return new string(hash.Take(9).Select(b => Characters[b % Characters.Length]).ToArray());
        }

        internal static List<AIContent> ProcessResponseContent(ChatCompletionResponse response)
        {
            List<AIContent> contents = new();

            foreach (var choice in response.Choices)
            {
                AddMessageContents(choice.Message, contents);
                contents.AddRange(ToolCallCollector.GetToolCalls(choice));
            }

            return contents;
        }

        private static string GetPromptCacheKey(ChatOptions options)
        {
            // Read as object, because TryGetValue<string> converts other types to a string.
            return options?.AdditionalProperties?.TryGetValue(PromptCacheKeyOption, out object value) == true &&
                value is string key && !string.IsNullOrWhiteSpace(key) ? key : null;
        }

        private static UsageDetails ToUsageDetails(Usage usage) => new UsageDetails()
        {
            InputTokenCount = usage.PromptTokens,
            OutputTokenCount = usage.CompletionTokens,
            TotalTokenCount = usage.TotalTokens,
            CachedInputTokenCount = usage.PromptTokensDetails?.CachedTokens
        };

        private static void AddMessageContents(DTOs.ChatMessage message, IList<AIContent> target)
        {
            if (message.ContentChunks is { Count: > 0 })
            {
                foreach (var chunk in message.ContentChunks)
                    AddContentFromChunk(chunk, target);
            }
            else if (!string.IsNullOrEmpty(message.Content))
            {
                target.Add(new TextContent(message.Content));
            }
        }

        private static void AddContentFromChunk(ChatMessageContentChunk chunk, IList<AIContent> target)
        {
            switch (chunk.Type)
            {
                case "thinking":
                    var thinkingText = string.Concat(
                        chunk.Thinking?
                            .Where(t => t.Type == "text" && t.Text is not null)
                            .Select(t => t.Text) ?? []);
                    if (!string.IsNullOrEmpty(thinkingText))
                        target.Add(new TextReasoningContent(thinkingText));
                    break;

                case "text":
                    if (chunk.Text is not null)
                        target.Add(new TextContent(chunk.Text));
                    break;
            }
        }

        private static ChatFinishReason? ToChatFinishReason(Choice.FinishReasonEnum? finishReason) => finishReason switch
        {
            Choice.FinishReasonEnum.Stop => ChatFinishReason.Stop,
            Choice.FinishReasonEnum.Length => ChatFinishReason.Length,
            Choice.FinishReasonEnum.ModelLength => ChatFinishReason.Length,
            Choice.FinishReasonEnum.ToolCalls => ChatFinishReason.ToolCalls,
            _ => null // All chunks of a stream but the last have no finish reason.
        };

        void IDisposable.Dispose() { }

        object IChatClient.GetService(Type serviceType, object serviceKey) =>
            serviceKey is not null ? null :
            serviceType == typeof(ChatClientMetadata) ? _metadata ??= new ChatClientMetadata(nameof(MistralClient), new Uri(Url)) :
            serviceType.IsInstanceOfType(this) ? this : null;

        private ChatClientMetadata _metadata;

        /// <summary>
        /// Copies the JSON schema of a tool and adds the members that Mistral expects when they are missing.
        /// </summary>
        internal static JsonObject ToFunctionParameters(JsonElement schema)
        {
            JsonObject parameters = new()
            {
                ["type"] = "object",
                ["required"] = new JsonArray(),
                ["properties"] = new JsonObject(),
            };

            foreach (JsonProperty member in schema.EnumerateObject())
            {
                // Mistral puts the schema in the prompt as text, where $schema only costs tokens.
                if (member.Name != "$schema")
                {
                    parameters[member.Name] = JsonSerializer.SerializeToNode(member.Value);
                }
            }

            return parameters;
        }
    }
}
