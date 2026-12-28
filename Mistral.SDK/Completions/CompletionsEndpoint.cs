using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Mime;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Mistral.SDK.DTOs;
using ChatMessage = Mistral.SDK.DTOs.ChatMessage;

namespace Mistral.SDK.Completions
{
    public partial class CompletionsEndpoint : EndpointBase
    {
        /// <summary>
        /// Constructor of the api endpoint.  Rather than instantiating this yourself, access it through an instance of <see cref="MistralClient"/> as <see cref="MistralClient.Completions"/>.
        /// </summary>
        /// <param name="client"></param>
        internal CompletionsEndpoint(MistralClient client) : base(client) { }

        protected override string Endpoint => "chat/completions";

        /// <summary>
        /// Makes a non-streaming call to the completion API. Be sure to set stream to false in <param name="parameters"></param>.
        /// </summary>
        /// <param name="request"></param>
        /// <param name="cancellationToken"></param>
        /// <exception cref="HttpRequestException">Thrown if the request fails.</exception>
        /// <exception cref="GenerationFailedException">Thrown if Mistral ends the generation with an error, also after the request was repeated once.</exception>
        public async Task<ChatCompletionResponse> GetCompletionAsync(ChatCompletionRequest request, CancellationToken cancellationToken = default)
        {
            request.Stream = false;

            var response = await HttpRequest(Url, HttpMethod.Post, request, cancellationToken).ConfigureAwait(false);

            if (GenerationFailed(response))
            {
                response = await HttpRequest(Url, HttpMethod.Post, request, cancellationToken).ConfigureAwait(false);
                ThrowIfGenerationFailed(response);
            }

            response.ToolCalls = ResolveToolCalls(request, response.Choices.Select(c => c.Message));

            return response;
        }

        /// <summary>
        /// Makes a streaming call to the completion API using an IAsyncEnumerable. Be sure to set stream to true in <param name="request"></param>.
        /// </summary>
        /// <param name="request"></param>
        /// <param name="cancellationToken"></param>
        /// <exception cref="HttpRequestException">Thrown if the request fails, or if the server sends an error inside the stream, which can be after chunks were returned.</exception>
        /// <exception cref="GenerationFailedException">Thrown if Mistral ends the generation with an error. The content before the error is still returned.
        /// Without any content before the error, the request is repeated once first.</exception>
        public async IAsyncEnumerable<ChatCompletionResponse> StreamCompletionAsync(ChatCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            request.Stream = true;
            await foreach (var result in StreamWithRetryAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (result.Choices.Count > 0)
                    result.Choices[0].Delta.Role = ChatMessage.RoleEnum.Assistant;
                result.ToolCalls = ResolveToolCalls(request, result.Choices.Select(c => c.Delta));
                yield return result;
            }
        }

        /// <summary>
        /// Streams the chunks of a request, and repeats the request once when the generation fails before it has any content.
        /// Chunks without content are held back until there is content, so the caller never sees chunks of an attempt that is repeated.
        /// </summary>
        private async IAsyncEnumerable<ChatCompletionResponse> StreamWithRetryAsync(ChatCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            List<ChatCompletionResponse> heldBack = new List<ChatCompletionResponse>();
            bool hasContent = false;
            bool retried = false;
            bool retry;

            do
            {
                retry = false;

                await foreach (ChatCompletionResponse result in HttpStreamingRequest(Url, HttpMethod.Post, request, cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    FillMissingChoicesAndDeltas(result);

                    if (!hasContent && !retried && GenerationFailed(result))
                    {
                        heldBack.Clear();
                        retried = true;
                        retry = true;
                        break;
                    }

                    ThrowIfGenerationFailed(result);

                    heldBack.Add(result);
                    hasContent = hasContent || HasContent(result);

                    if (hasContent)
                    {
                        foreach (ChatCompletionResponse chunk in heldBack)
                            yield return chunk;
                        heldBack.Clear();
                    }
                }
            } while (retry);

            foreach (ChatCompletionResponse chunk in heldBack)
                yield return chunk;
        }

        /// <summary>
        /// Gives a streamed chunk without choices, such as a chunk that only has the usage, an empty list, and a choice without a delta an empty delta.
        /// </summary>
        private static void FillMissingChoicesAndDeltas(ChatCompletionResponse chunk)
        {
            chunk.Choices ??= new List<Choice>();
            foreach (Choice choice in chunk.Choices)
                choice.Delta ??= new ChatMessage();
        }

        /// <summary>
        /// Whether a streamed chunk has text, thinking or a tool call.
        /// </summary>
        private static bool HasContent(ChatCompletionResponse chunk) => chunk.Choices.Any(c =>
            !string.IsNullOrEmpty(c.Delta?.Content) || c.Delta?.ContentChunks is { Count: > 0 } || c.Delta?.ToolCalls is { Count: > 0 });

        private static bool GenerationFailed(ChatCompletionResponse response) =>
            response.Choices.Any(c => c.FinishReason == Choice.FinishReasonEnum.Error);

        /// <summary>
        /// Mistral can end a generation with an error in a response with HTTP status 200. What was written is not a complete answer,
        /// so this is reported as a <see cref="GenerationFailedException"/>, which is an <see cref="HttpRequestException"/> like an internal server error (HTTP 500).
        /// </summary>
        private static void ThrowIfGenerationFailed(ChatCompletionResponse response)
        {
            if (GenerationFailed(response))
            {
                throw new GenerationFailedException(
                    $"Mistral ended the generation with an error (finish_reason \"error\", model {response.Model}, response {response.Id}), which can happen occasionally. Please retry your request.");
            }
        }

        /// <summary>
        /// Matches the tool calls returned by the model to the tools of the request.
        /// Every call gets its own <see cref="Common.Function"/>, as the model can call the same tool several times and tools are reused between requests.
        /// </summary>
        private static List<Common.Function> ResolveToolCalls(ChatCompletionRequest request, IEnumerable<ChatMessage> messages)
        {
            List<Common.Function> toolCalls = new List<Common.Function>();
            foreach (ChatMessage message in messages)
            {
                if (message.ToolCalls is null) continue;
                foreach (ToolCall returnedTool in message.ToolCalls)
                {
                    // Later fragments of a call that is streamed in several chunks have no name.
                    if (string.IsNullOrEmpty(returnedTool?.Function?.Name)) continue;
                    Common.Tool tool = request.Tools?.FirstOrDefault(t => t.Function.Name == returnedTool.Function.Name);
                    if (tool != null)
                    {
                        toolCalls.Add(tool.Function.CreateCall(returnedTool.Id, returnedTool.Function.Arguments));
                    }
                }
            }

            return toolCalls;
        }
    }
}
