using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Mistral.SDK.DTOs.Conversations
{
    /// <summary>
    /// The body of <c>POST /v1/conversations</c>, limited to what the chat client needs for web search.
    /// See https://docs.mistral.ai/api/endpoint/beta/conversations
    /// </summary>
    internal sealed class ConversationRequest
    {
        [JsonPropertyName("model")]
        public string Model { get; set; }

        /// <summary>
        /// The system prompt. This endpoint has no system messages.
        /// </summary>
        [JsonPropertyName("instructions")]
        public string Instructions { get; set; }

        [JsonPropertyName("inputs")]
        public List<ConversationInput> Inputs { get; set; } = [];

        [JsonPropertyName("tools")]
        public List<ConversationTool> Tools { get; set; } = [];

        [JsonPropertyName("completion_args")]
        public ConversationCompletionArgs CompletionArgs { get; set; }

        [JsonPropertyName("stream")]
        public bool Stream { get; set; }

        /// <summary>
        /// Always false, so Mistral does not keep the conversation. The default of the API is to keep it.
        /// </summary>
        [JsonPropertyName("store")]
        public bool Store { get; } = false;
    }

    /// <summary>
    /// One entry of the history: a message, a function call or the result of a function call.
    /// Only the properties of its <see cref="Type"/> are set, the others are left out of the JSON.
    /// </summary>
    internal sealed class ConversationInput(string type)
    {
        [JsonPropertyName("type")]
        public string Type { get; } = type;

        [JsonPropertyName("role")]
        public string Role { get; set; }

        /// <summary>
        /// The text of a message, or a list of <see cref="ChatMessageContentChunk"/>.
        /// </summary>
        [JsonPropertyName("content")]
        public object Content { get; set; }

        [JsonPropertyName("tool_call_id")]
        public string ToolCallId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("arguments")]
        public JsonNode Arguments { get; set; }

        [JsonPropertyName("result")]
        public string Result { get; set; }
    }

    internal sealed class ConversationTool(string type)
    {
        [JsonPropertyName("type")]
        public string Type { get; } = type;

        [JsonPropertyName("function")]
        public Common.Function Function { get; set; }
    }

    /// <summary>
    /// The settings of the completions endpoint that <c>/v1/conversations</c> accepts too. It rejects any other setting.
    /// </summary>
    internal sealed class ConversationCompletionArgs
    {
        [JsonPropertyName("temperature")]
        public decimal? Temperature { get; set; }

        [JsonPropertyName("top_p")]
        public decimal? TopP { get; set; }

        [JsonPropertyName("max_tokens")]
        public int? MaxTokens { get; set; }

        [JsonPropertyName("random_seed")]
        public int? RandomSeed { get; set; }

        [JsonPropertyName("stop")]
        public IList<string> Stop { get; set; }

        [JsonPropertyName("presence_penalty")]
        public float? PresencePenalty { get; set; }

        [JsonPropertyName("frequency_penalty")]
        public float? FrequencyPenalty { get; set; }

        [JsonPropertyName("response_format")]
        public ResponseFormat ResponseFormat { get; set; }

        [JsonPropertyName("tool_choice")]
        public ToolChoiceType ToolChoice { get; set; }

        [JsonPropertyName("reasoning_effort")]
        public string ReasoningEffort { get; set; }
    }
}
