using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Mistral.SDK.DTOs
{
    /// <summary>
    /// Represents a discrete chunk of content within a chat message, which may be text, an image, a document, or the model's thinking.
    /// </summary>
    /// <remarks>Use this class to encapsulate a single type of content for a chat message. The specific
    /// content is determined by the value of the Type property, and only the corresponding content property (Text,
    /// ImageUrl, DocumentUrl, or Thinking) should be populated for each instance.
    /// See Mistral cookbook: https://docs.mistral.ai/capabilities/vision and https://docs.mistral.ai/capabilities/reasoning</remarks>
    public sealed class ChatMessageContentChunk(string type)
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = type; // "text" | "image_url" | "document_url" | "thinking" ...

        [JsonPropertyName("text")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Text { get; set; }

        [JsonPropertyName("image_url")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ImageUrl { get; set; }

        [JsonPropertyName("document_url")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DocumentUrl { get; set; }

        /// <summary>
        /// The model's reasoning, as nested content chunks (typically text). Set when <see cref="Type"/> is "thinking".
        /// </summary>
        [JsonPropertyName("thinking")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ChatMessageContentChunk> Thinking { get; set; }
    }
}