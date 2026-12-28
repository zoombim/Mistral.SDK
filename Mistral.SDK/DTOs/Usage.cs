using System.Text.Json.Serialization;

namespace Mistral.SDK.DTOs
{
    public class Usage
    {
        [JsonPropertyName("prompt_tokens")]
        public int PromptTokens { get; set; }

        /// <summary>
        /// Gets or Sets CompletionTokens
        /// </summary>
        /// <example>93</example>
        [JsonPropertyName("completion_tokens")]
        public int CompletionTokens { get; set; }

        /// <summary>
        /// Gets or Sets TotalTokens
        /// </summary>
        /// <example>107</example>
        [JsonPropertyName("total_tokens")]
        public int TotalTokens { get; set; }

        /// <summary>
        /// Details about the prompt tokens, or <c>null</c> when the API does not return them.
        /// </summary>
        [JsonPropertyName("prompt_tokens_details")]
        public PromptTokensDetails PromptTokensDetails { get; set; }
    }

    /// <summary>
    /// Details about the prompt tokens in <see cref="Usage"/>.
    /// </summary>
    public class PromptTokensDetails
    {
        /// <summary>
        /// The number of prompt tokens that were read from the cache, see <see cref="ChatCompletionRequest.PromptCacheKey"/>.
        /// They are also counted in <see cref="Usage.PromptTokens"/>.
        /// </summary>
        /// <example>1024</example>
        [JsonPropertyName("cached_tokens")]
        public int? CachedTokens { get; set; }
    }
}
