using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Mistral.SDK.DTOs
{
    public class ToolCall
    {
        [JsonPropertyName("id")]
        public string Id { get; set; }

        [JsonPropertyName("type")]
        public string Type { get; set; }

        /// <summary>
        /// The position of the call in the reply. Shows which call a fragment belongs to when a call is streamed in several chunks.
        /// </summary>
        [JsonPropertyName("index")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Index { get; set; }

        [JsonPropertyName("function")]
        public ToolCallParameter Function { get; set; }

        internal ToolCall Clone() => (ToolCall)MemberwiseClone();
    }

    public class ToolCallParameter
    {
        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("arguments")]
        public JsonNode Arguments { get; set; }
    }
}
