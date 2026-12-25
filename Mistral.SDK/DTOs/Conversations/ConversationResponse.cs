using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mistral.SDK.DTOs.Conversations
{
    /// <summary>
    /// The response of <c>/v1/conversations</c>. The chat client returns it as <c>ChatResponse.RawRepresentation</c>
    /// when web search is used.
    /// </summary>
    public class ConversationResponse
    {
        /// <summary>
        /// The id of the response. Mistral does not keep the conversation, so it can't be used to continue it.
        /// </summary>
        [JsonPropertyName("conversation_id")]
        public string ConversationId { get; set; }

        /// <summary>
        /// The searches, messages and function calls, in the order in which the model made them.
        /// </summary>
        [JsonPropertyName("outputs")]
        public List<ConversationOutput> Outputs { get; set; } = [];

        /// <summary>
        /// The used tokens and searches.
        /// </summary>
        [JsonPropertyName("usage")]
        public ConversationUsage Usage { get; set; }
    }

    /// <summary>
    /// A web search, message or function call in a <see cref="ConversationResponse"/>.
    /// </summary>
    public class ConversationOutput
    {
        /// <summary>
        /// <c>tool.execution</c> for a web search, <c>message.output</c> for a message, or <c>function.call</c>.
        /// </summary>
        [JsonPropertyName("type")]
        public string Type { get; set; }

        /// <summary>
        /// The id of the output.
        /// </summary>
        [JsonPropertyName("id")]
        public string Id { get; set; }

        /// <summary>
        /// The model that made the output.
        /// </summary>
        [JsonPropertyName("model")]
        public string Model { get; set; }

        /// <summary>
        /// The content of a message: a text, or chunks of type <c>text</c>, <c>thinking</c> and <c>tool_reference</c> (a source).
        /// </summary>
        [JsonPropertyName("content")]
        public JsonElement? Content { get; set; }

        /// <summary>
        /// The name of the tool or function.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; }

        /// <summary>
        /// The arguments of the web search or function call: an object, or a text with its JSON.
        /// </summary>
        [JsonPropertyName("arguments")]
        public JsonElement? Arguments { get; set; }

        /// <summary>
        /// The results of a web search, in a format that Mistral does not document.
        /// </summary>
        [JsonPropertyName("info")]
        public JsonElement? Info { get; set; }

        /// <summary>
        /// The id that links a function call to its result.
        /// </summary>
        [JsonPropertyName("tool_call_id")]
        public string ToolCallId { get; set; }
    }

    /// <summary>
    /// An event in the stream of <c>/v1/conversations</c>. The chat client returns it as
    /// <c>ChatResponseUpdate.RawRepresentation</c> when web search is used.
    /// </summary>
    /// <remarks>
    /// <see cref="ConversationOutput.Type"/> is the name of the event, such as <c>message.output.delta</c>,
    /// and the other inherited properties hold the piece of the output that the event adds.
    /// </remarks>
    public class ConversationStreamEvent : ConversationOutput
    {
        /// <summary>
        /// The id of the response, in <c>conversation.response.started</c>.
        /// </summary>
        [JsonPropertyName("conversation_id")]
        public string ConversationId { get; set; }

        /// <summary>
        /// The position of the output that the event belongs to.
        /// </summary>
        [JsonPropertyName("output_index")]
        public int OutputIndex { get; set; }

        /// <summary>
        /// The used tokens and searches, in <c>conversation.response.done</c>.
        /// </summary>
        [JsonPropertyName("usage")]
        public ConversationUsage Usage { get; set; }

        /// <summary>
        /// The error message, in <c>conversation.response.error</c>.
        /// </summary>
        [JsonPropertyName("message")]
        public string Message { get; set; }

        /// <summary>
        /// The error code, in <c>conversation.response.error</c>.
        /// </summary>
        [JsonPropertyName("code")]
        public int? Code { get; set; }
    }

    /// <summary>
    /// The usage of <c>/v1/conversations</c>, which also counts the web searches.
    /// </summary>
    public class ConversationUsage : Usage
    {
        /// <summary>
        /// The tokens of the search results. They are part of the total, but not of the prompt tokens.
        /// </summary>
        [JsonPropertyName("connector_tokens")]
        public int? ConnectorTokens { get; set; }

        /// <summary>
        /// How often each built-in tool was used, by its name.
        /// </summary>
        [JsonPropertyName("connectors")]
        public Dictionary<string, int> Connectors { get; set; }
    }
}
