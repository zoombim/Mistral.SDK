using Mistral.SDK.Converters;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text.Json.Serialization;
using Mistral.SDK.Extensions;

namespace Mistral.SDK.DTOs
{
    [JsonConverter(typeof(ChatCompletionRequestConverter))]
    public class ChatCompletionRequest
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ChatCompletionRequest" /> class.
        /// </summary>
        /// <param name="model">ID of the model to use. You can use the [List Available Models](/api#operation/listModels) API to see all of your available models, or see our [Model overview](/models) for model descriptions.  (required).</param>
        /// <param name="messages">The prompt(s) to generate completions for, encoded as a list of dict with role and content. The first prompt role should be &#x60;user&#x60; or &#x60;system&#x60;.  (required).</param>
        /// <param name="temperature">What sampling temperature to use, between 0.0 and 1.0. Higher values like 0.8 will make the output more random, while lower values like 0.2 will make it more focused and deterministic.  We generally recommend altering this or &#x60;top_p&#x60; but not both.  (default to null).</param>
        /// <param name="topP">Nucleus sampling, where the model considers the results of the tokens with &#x60;top_p&#x60; probability mass. So 0.1 means only the tokens comprising the top 10% probability mass are considered.  We generally recommend altering this or &#x60;temperature&#x60; but not both.  (default to null).</param>
        /// <param name="maxTokens">The maximum number of tokens to generate in the completion.  The token count of your prompt plus &#x60;max_tokens&#x60; cannot exceed the model&#39;s context length.  .</param>
        /// <param name="stream">Whether to stream back partial progress. If set, tokens will be sent as data-only server-sent events as they become available, with the stream terminated by a data: [DONE] message. Otherwise, the server will hold the request open until the timeout or until completion, with the response containing the full result as JSON.  (default to false).</param>
        /// <param name="parallelToolCalls">Whether to enable parallel function calling during tool use.  (default to true).</param>
        /// <param name="safePrompt">Whether to inject a safety prompt before all conversations.  (default to false).</param>
        /// <param name="randomSeed">The seed to use for random sampling. If set, different calls will generate deterministic results. .</param>
        /// <param name="responseFormat">The response format needed If set, the API will be forced to return the data in this mode</param>
        public ChatCompletionRequest(string model = default(string), List<ChatMessage> messages = default(List<ChatMessage>), decimal? temperature = default(decimal?), decimal? topP = default(decimal?), int? maxTokens = default(int?), bool? stream = false, bool parallelToolCalls = true, bool safePrompt = false, int? randomSeed = default(int?), ResponseFormat responseFormat = default)
        {
            this.Model = model;
            this.Messages = messages;
            this.Temperature = temperature;
            this.TopP = topP;
            this.MaxTokens = maxTokens;
            // use default value if no "stream" provided
            this.Stream = stream ?? false;
            this.ParallelToolCalls = parallelToolCalls;
            this.SafePrompt = safePrompt;
            this.RandomSeed = randomSeed;
            this.ResponseFormat = responseFormat;
        }
        /// <summary>
        /// ID of the model to use. You can use the [List Available Models](/api#operation/listModels) API to see all of your available models, or see our [Model overview](/models) for model descriptions. 
        /// </summary>
        /// <value>ID of the model to use. You can use the [List Available Models](/api#operation/listModels) API to see all of your available models, or see our [Model overview](/models) for model descriptions. </value>
        /// <example>mistral-tiny</example>
        [JsonPropertyName("model")]
        public string Model { get; set; }

        /// <summary>
        /// The prompt(s) to generate completions for, encoded as a list of dict with role and content. The first prompt role should be &#x60;user&#x60; or &#x60;system&#x60;. 
        /// </summary>
        /// <value>The prompt(s) to generate completions for, encoded as a list of dict with role and content. The first prompt role should be &#x60;user&#x60; or &#x60;system&#x60;. </value>
        /// <example>[{&quot;role&quot;:&quot;user&quot;,&quot;content&quot;:&quot;What is the best French cheese?&quot;}]</example>
        [JsonPropertyName("messages")]
        public List<ChatMessage> Messages { get; set; }

        /// <summary>
        /// What sampling temperature to use, between 0.0 and 1.0. Higher values like 0.8 will make the output more random, while lower values like 0.2 will make it more focused and deterministic.  We generally recommend altering this or &#x60;top_p&#x60; but not both. 
        /// </summary>
        /// <value>What sampling temperature to use, between 0.0 and 1.0. Higher values like 0.8 will make the output more random, while lower values like 0.2 will make it more focused and deterministic.  We generally recommend altering this or &#x60;top_p&#x60; but not both. </value>
        /// <example>0.7</example>
        [JsonPropertyName("temperature")]
        public decimal? Temperature { get; set; }

        /// <summary>
        /// Nucleus sampling, where the model considers the results of the tokens with &#x60;top_p&#x60; probability mass. So 0.1 means only the tokens comprising the top 10% probability mass are considered.  We generally recommend altering this or &#x60;temperature&#x60; but not both. 
        /// </summary>
        /// <value>Nucleus sampling, where the model considers the results of the tokens with &#x60;top_p&#x60; probability mass. So 0.1 means only the tokens comprising the top 10% probability mass are considered.  We generally recommend altering this or &#x60;temperature&#x60; but not both. </value>
        /// <example>1</example>
        [JsonPropertyName("top_p")]
        public decimal? TopP { get; set; }

        /// <summary>
        /// The maximum number of tokens to generate in the completion.  The token count of your prompt plus &#x60;max_tokens&#x60; cannot exceed the model&#39;s context length.  
        /// </summary>
        /// <value>The maximum number of tokens to generate in the completion.  The token count of your prompt plus &#x60;max_tokens&#x60; cannot exceed the model&#39;s context length.  </value>
        /// <example>16</example>
        [JsonPropertyName("max_tokens")]
        public int? MaxTokens { get; set; }

        /// <summary>
        /// Whether to stream back partial progress. If set, tokens will be sent as data-only server-sent events as they become available, with the stream terminated by a data: [DONE] message. Otherwise, the server will hold the request open until the timeout or until completion, with the response containing the full result as JSON. 
        /// </summary>
        /// <value>Whether to stream back partial progress. If set, tokens will be sent as data-only server-sent events as they become available, with the stream terminated by a data: [DONE] message. Otherwise, the server will hold the request open until the timeout or until completion, with the response containing the full result as JSON. </value>
        [JsonPropertyName("stream")]
        public bool? Stream { get; set; }

        /// <summary>
        /// Whether to enable parallel function calling during tool use.
        /// </summary>
        [JsonPropertyName("parallel_tool_calls")]
        public bool ParallelToolCalls { get; set; }

        /// <summary>
        /// Whether to inject a safety prompt before all conversations. 
        /// </summary>
        /// <value>Whether to inject a safety prompt before all conversations. </value>
        [JsonPropertyName("safe_prompt")]
        public bool SafePrompt { get; set; }

        /// <summary>
        /// The seed to use for random sampling. If set, different calls will generate deterministic results. 
        /// </summary>
        /// <value>The seed to use for random sampling. If set, different calls will generate deterministic results. </value>
        [JsonPropertyName("random_seed")]
        public int? RandomSeed { get; set; }

        /// <summary>
        /// 
        /// </summary>
        [JsonPropertyName("response_format")]
        public ResponseFormat ResponseFormat { get; set; }

        
        [JsonPropertyName("tool_choice")]
        [JsonConverter(typeof(ToolChoiceTypeConverter))]
        public ToolChoiceType ToolChoice { get; set; } = ToolChoiceType.none;

        [JsonIgnore]
        public IList<Common.Tool> Tools { get; set; }

        [JsonPropertyName("tools")]
        private List<Common.Tool> ToolsForMistral => Tools?.ToList();

        /// <summary>
        /// Controls how much the model reasons before answering, e.g. "high" for full thinking traces or "none" to disable them.
        /// When <c>null</c>, the field is omitted and the model's default applies.
        /// </summary>
        /// <remarks>Only applies to models with adjustable reasoning, and the accepted values vary by model.
        /// See https://docs.mistral.ai/capabilities/reasoning
        /// <para>The levels that Mistral knows are in <see cref="ReasoningEffortLevels"/>.</para>
        /// <para>The chat client fills it when it is not set here: from <see cref="Completions.CompletionsEndpoint.ReasoningEffortOption"/>
        /// in <c>ChatOptions.AdditionalProperties</c>, and otherwise from <c>ChatOptions.Reasoning.Effort</c>. The level is sent as is
        /// and never changed to another one, so the API returns an error for a level that the model does not accept.</para></remarks>
        [JsonPropertyName("reasoning_effort")]
        public string ReasoningEffort { get; set; }

        /// <summary>
        /// Turns on prompt caching: requests with the same key can reuse the start of the prompt they have in common.
        /// Use a stable id, such as the id of a conversation, and never a secret or sensitive user data.
        /// When <c>null</c>, the field is omitted and no caching is requested.
        /// </summary>
        /// <remarks>A key makes a cache hit more likely, but does not guarantee one. Prompts are cached in blocks of 64 tokens, so
        /// shorter prompts have no cache hits. The number of reused tokens is in <see cref="PromptTokensDetails.CachedTokens"/>.
        /// See https://docs.mistral.ai/inference/conversations/advanced/prompt-caching</remarks>
        /// <example>conversation-42</example>
        [JsonPropertyName("prompt_cache_key")]
        public string PromptCacheKey { get; set; }
    }
}
