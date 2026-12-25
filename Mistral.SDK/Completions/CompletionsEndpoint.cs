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
        public async Task<ChatCompletionResponse> GetCompletionAsync(ChatCompletionRequest request, CancellationToken cancellationToken = default)
        {
            request.Stream = false;

            var response = await HttpRequest(Url, HttpMethod.Post, request, cancellationToken).ConfigureAwait(false);

            response.ToolCalls = ResolveToolCalls(request, response.Choices.Select(c => c.Message));

            return response;
        }

        /// <summary>
        /// Makes a streaming call to the completion API using an IAsyncEnumerable. Be sure to set stream to true in <param name="request"></param>.
        /// </summary>
        /// <param name="request"></param>
        /// <param name="cancellationToken"></param>
        public async IAsyncEnumerable<ChatCompletionResponse> StreamCompletionAsync(ChatCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            request.Stream = true;
            await foreach (var result in HttpStreamingRequest(Url, HttpMethod.Post, request, cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                result.Choices.First().Delta.Role = ChatMessage.RoleEnum.Assistant;
                result.ToolCalls = ResolveToolCalls(request, result.Choices.Select(c => c.Delta));
                yield return result;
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
