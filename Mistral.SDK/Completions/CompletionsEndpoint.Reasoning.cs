using Microsoft.Extensions.AI;
using Mistral.SDK.DTOs;

namespace Mistral.SDK.Completions
{
    public partial class CompletionsEndpoint
    {
        /// <summary>
        /// The key in <see cref="ChatOptions.AdditionalProperties"/> that sets <see cref="ChatCompletionRequest.ReasoningEffort"/>
        /// to any level of <see cref="ReasoningEffortLevels"/>, also the ones that <see cref="ReasoningEffort"/> does not have.
        /// It wins over <see cref="ReasoningOptions.Effort"/>. The value has to be a non-empty string, anything else is ignored.
        /// </summary>
        public const string ReasoningEffortOption = "reasoning_effort";

        private static string GetReasoningEffort(ChatOptions options)
        {
            // Read as object, because TryGetValue<string> converts other types to a string.
            if (options?.AdditionalProperties?.TryGetValue(ReasoningEffortOption, out object value) == true &&
                value is string level && !string.IsNullOrWhiteSpace(level))
            {
                return level;
            }

            return options?.Reasoning?.Effort switch
            {
                ReasoningEffort.None => ReasoningEffortLevels.None,
                ReasoningEffort.Low => ReasoningEffortLevels.Low,
                ReasoningEffort.Medium => ReasoningEffortLevels.Medium,
                ReasoningEffort.High => ReasoningEffortLevels.High,
                ReasoningEffort.ExtraHigh => ReasoningEffortLevels.XHigh,
                _ => null
            };
        }
    }
}
