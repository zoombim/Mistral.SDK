using System.Text.Json.Serialization;
using Mistral.SDK.Converters;

namespace Mistral.SDK.DTOs
{
    public class Choice
    {
        [JsonConverter(typeof(JsonPropertyNameEnumConverter<FinishReasonEnum>))]
        public enum FinishReasonEnum
        {
            /// <summary>
            /// Enum Stop for value: stop
            /// </summary>
            [JsonPropertyName("stop")]
            Stop = 1,

            /// <summary>
            /// Enum Length for value: length
            /// </summary>
            [JsonPropertyName("length")]
            Length = 2,

            /// <summary>
            /// Enum ModelLength for value: model_length
            /// </summary>
            [JsonPropertyName("model_length")]
            ModelLength = 3,

            [JsonPropertyName("tool_calls")]
            ToolCalls = 4,

            /// <summary>
            /// Mistral ended the generation with an error, in a response with HTTP status 200.
            /// <see cref="Completions.CompletionsEndpoint"/> repeats the request once or throws a <see cref="GenerationFailedException"/>, and never returns it.
            /// </summary>
            [JsonPropertyName("error")]
            Error = 5
        }

        /// <summary>
        /// Gets or Sets FinishReason
        /// </summary>
        [JsonPropertyName("finish_reason")]
        public FinishReasonEnum? FinishReason { get; set; }

        [JsonPropertyName("index")]
        public int Index { get; set; }

        /// <summary>
        /// Gets or Sets Message
        /// </summary>
        [JsonPropertyName("message")]
        public ChatMessage Message { get; set; }

        /// <summary>
        /// Gets or Sets Delta
        /// </summary>
        [JsonPropertyName("delta")]
        public ChatMessage Delta { get; set; }
    }
}
