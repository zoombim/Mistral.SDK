using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http.Headers;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Mistral.SDK.Converters;
using Mistral.SDK.DTOs;

namespace Mistral.SDK
{
    public abstract class EndpointBase
    {
        private const string UserAgent = "tghamm/mistral_sdk";
        private const int MaxUnknownTextLength = 2000;

        /// <summary>
        /// The internal reference to the Client, mostly used for authentication
        /// </summary>
        protected readonly MistralClient Client;

        /// <summary>
        /// Constructor of the api endpoint base, to be called from the constructor of any derived classes.
        /// </summary>
        /// <param name="client"></param>
        internal EndpointBase(MistralClient client)
        {
            this.Client = client;
        }
    
        /// <summary>
        /// The name of the endpoint, which is the final path segment in the API URL.  Must be overriden in a derived class.
        /// </summary>
        protected abstract string Endpoint { get; }

        /// <summary>
        /// Gets the URL of the endpoint, based on the base OpenAI API URL followed by the endpoint name.  For example "https://api.mistral.ai/v1/chat/completions"
        /// </summary>
        protected string Url => string.Format(Client.ApiUrlFormat, Client.ApiVersion, Endpoint);

        /// <summary>
        /// Sets the authorization and User-Agent headers on a single request. The HttpClient may be shared by several clients
        /// with different API keys, so its default headers are never changed.
        /// </summary>
        /// <param name="request">The request that is about to be sent</param>
        /// <exception cref="AuthenticationException">Thrown if there is no valid authentication.</exception>
        private void SetRequestHeaders(HttpRequestMessage request)
        {
            string apiKey = Client.Auth?.ApiKey;

            if (apiKey is null)
            {
                throw new AuthenticationException("You must provide API authentication.");
            }

            // A header on the request replaces the HttpClient's default header with the same name
            request.Headers.Add("Authorization", $"Bearer {apiKey}");

            if (!Client.HttpClient.DefaultRequestHeaders.Contains("User-Agent"))
            {
                request.Headers.Add("User-Agent", UserAgent);
            }
        }

        private string GetErrorMessage(string resultAsString, HttpResponseMessage response, string name, string description = "")
        {
            return $"Error at {name} ({description}) with HTTP status code: {response.StatusCode}. Content: {resultAsString ?? "<no content>"}";
        }

        /// <summary>
        /// Mistral or a gateway can send an error as an event of a stream that has already started, so with HTTP status 200.
        /// </summary>
        /// <exception cref="HttpRequestException">Thrown if the event is an error, with the message of the server.</exception>
        private static void ThrowIfError(SseEvent sseEvent)
        {
            bool isError = sseEvent.EventType == "error";
            string message = null;

            try
            {
                using JsonDocument document = JsonDocument.Parse(sseEvent.Data);
                JsonElement? root = document.RootElement;
                JsonElement? error = GetMember(root, "error");
                JsonElement? rootMessage = GetMember(root, "message");
                JsonElement? detail = GetMember(root, "detail");
                JsonElement? choices = GetMember(root, "choices");
                bool hasChoices = choices != null && !(choices.Value.ValueKind == JsonValueKind.Array && choices.Value.GetArrayLength() == 0);

                isError = isError || error != null ||
                    (!hasChoices && (rootMessage != null || detail != null || GetText(GetMember(root, "object")) == "error"));

                if (isError)
                {
                    message = GetText(rootMessage) ?? GetText(GetMember(error, "message")) ??
                        (error?.ValueKind == JsonValueKind.String ? GetText(error) : null) ?? GetText(detail);
                }
            }
            catch (JsonException)
            {
                // The data of an error event can be plain text. Any other event fails when it is read as a chunk.
            }

            if (isError)
            {
                string payload = Cut(sseEvent.Data);
                throw new HttpRequestException("Error in the streamed response: " +
                    (message == null ? payload : $"{Cut(message)}. Content: {payload}"));
            }
        }

        /// <summary>
        /// The member of a JSON object, or null if there is no such member, its value is null, or the element is not an object.
        /// </summary>
        private static JsonElement? GetMember(JsonElement? element, string name) =>
            element?.ValueKind == JsonValueKind.Object && element.Value.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null
                ? value
                : (JsonElement?)null;

        /// <summary>
        /// The text of a JSON string, or the raw JSON of any other value.
        /// </summary>
        private static string GetText(JsonElement? element) =>
            element?.ValueKind == JsonValueKind.String ? element.Value.GetString() : element?.GetRawText();

        private static string Cut(string text) => text.Length > 2000 ? text.Substring(0, 2000) : text;

        protected async Task<ChatCompletionResponse> HttpRequest(string url = null, HttpMethod verb = null, object postData = null, CancellationToken cancellationToken = default)
        {
            using HttpResponseMessage response = await HttpRequestRaw(url, verb, postData, cancellationToken: cancellationToken).ConfigureAwait(false);
#if NET8_0_OR_GREATER
            string resultAsString = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
#else
            string resultAsString = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
#endif

            var res = await JsonSerializer.DeserializeAsync<ChatCompletionResponse>(
                new MemoryStream(Encoding.UTF8.GetBytes(resultAsString)), cancellationToken: cancellationToken)
                .ConfigureAwait(false); 

            return res;
        }

        protected async Task<HttpResponseMessage> HttpRequestRaw(string url = null, HttpMethod verb = null, object postData = null, bool streaming = false, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(url))
                url = this.Url;

            HttpResponseMessage response = null;
            string resultAsString = null;
            HttpRequestMessage req = new HttpRequestMessage(verb, url);
            SetRequestHeaders(req);

            if (postData != null)
            {
                if (postData is HttpContent)
                {
                    req.Content = postData as HttpContent;
                }
                else
                {
                    string jsonContent = JsonSerializer.Serialize(postData, new JsonSerializerOptions() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
                    var stringContent = new StringContent(jsonContent, Encoding.UTF8, "application/json");
                    req.Content = stringContent;
                }
            }
            response = await Client.HttpClient.SendAsync(req,
                streaming ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return response;
            }
            else
            {
                try
                {
#if NET8_0_OR_GREATER
                    resultAsString = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
#else
                    resultAsString = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
#endif
                }
                catch (Exception e)
                {
                    resultAsString =
                        "Additionally, the following error was thrown when attempting to read the response content: " +
                        e.ToString();
                }
                finally
                {
                    response.Dispose();
                }

                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    throw new AuthenticationException(
                        "Mistral rejected your authorization, most likely due to an invalid API Key. Full API response follows: " +
                        resultAsString);
                }
                else if (response.StatusCode == System.Net.HttpStatusCode.InternalServerError)
                {
                    throw new HttpRequestException(
                        "Mistral had an internal server error, which can happen occasionally.  Please retry your request.  " +
                        GetErrorMessage(resultAsString, response, url, url));
                }
                else
                {
                    throw new HttpRequestException(GetErrorMessage(resultAsString, response, url, url));
                }
            }
        }

        protected async IAsyncEnumerable<ChatCompletionResponse> HttpStreamingRequest(string url = null, HttpMethod verb = null, object postData = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            using HttpResponseMessage response = await HttpRequestRaw(url, verb, postData, true, cancellationToken).ConfigureAwait(false);


#if NET8_0_OR_GREATER
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
#else
            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
#endif
            using StreamReader reader = new StreamReader(stream);
            string line;
            SseEvent currentEvent = new SseEvent();
            HashSet<int> seenChoices = new HashSet<int>();
            HashSet<int> finishedChoices = new HashSet<int>();
            bool hasData = false;
            StringBuilder unknownText = new StringBuilder();
            
#if NET8_0_OR_GREATER
            TimeSpan idleTimeout = Client.StreamIdleTimeout;
            while ((line = await ReadStreamLineAsync(reader, idleTimeout, cancellationToken).ConfigureAwait(false)) != null || currentEvent.Data != null)
#else
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null || currentEvent.Data != null)
#endif
            {
                if (line?.StartsWith("event:", StringComparison.Ordinal) == true)
                {
                    currentEvent.EventType = line.Substring("event:".Length).Trim();
                }
                else if (!string.IsNullOrEmpty(line))
                {
                    // a comment starts with the colon, so its field name is empty
                    int colon = line.IndexOf(':');
                    string field = colon < 0 ? line : line.Substring(0, colon);
                    string value = colon < 0 ? string.Empty : line.Substring(colon + 1);

                    if (field == "data")
                    {
                        hasData = true;

                        if (value.StartsWith(" ", StringComparison.Ordinal))
                            value = value.Substring(1);

                        currentEvent.Data = currentEvent.Data == null ? value : currentEvent.Data + "\n" + value;

                        // The answer is complete. The server may hold the response open, so nothing more is read, not even the blank line.
                        if (currentEvent.Data.Trim() == "[DONE]")
                        {
                            yield break;
                        }
                    }
                    else if (field is not ("" or "event" or "id" or "retry"))
                    {
                        // Kept for the exception below, in case the response turns out not to be an event stream
                        if (unknownText.Length > 0 && unknownText.Length < MaxUnknownTextLength)
                            unknownText.Append('\n');
                        unknownText.Append(line, 0, Math.Min(line.Length, MaxUnknownTextLength - unknownText.Length));
                    }
                }
                else // an empty line, or the end of the body, indicates the end of an event
                {
                    if (string.IsNullOrWhiteSpace(currentEvent.Data))
                    {
                        currentEvent = new SseEvent();
                        continue;
                    }
                    else
                    {
                        ThrowIfError(currentEvent);

                        ChatCompletionResponse res;
                        try
                        {
                            res = await JsonSerializer.DeserializeAsync<ChatCompletionResponse>(
                                new MemoryStream(Encoding.UTF8.GetBytes(currentEvent.Data)), cancellationToken: cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (JsonException) when (line == null)
                        {
                            // The body ended in the middle of its last event
                            break;
                        }

                        foreach (Choice choice in res?.Choices ?? new List<Choice>())
                        {
                            seenChoices.Add(choice.Index);
                            if (choice.FinishReason != null)
                                finishedChoices.Add(choice.Index);
                        }

                        yield return res;
                    }

                    // Reset the current event for the next one
                    currentEvent = new SseEvent();
                }
            }

            if (!hasData && unknownText.Length > 0)
            {
                throw new HttpRequestException($"The response from {(string.IsNullOrEmpty(url) ? Url : url)} is not an event stream. Content: {unknownText}");
            }

            // The body ended without [DONE], so the stream is complete only when every choice has a finish_reason
            if (seenChoices.Count == 0 || finishedChoices.Count < seenChoices.Count)
            {
                throw new IOException("The streamed response ended before it was complete.");
            }
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// Reads one line of a streamed response. The time limit starts with the read, so it does not run while the caller is busy between two reads.
        /// </summary>
        /// <exception cref="TimeoutException">Thrown if no complete line arrives within <paramref name="idleTimeout"/>.</exception>
        private static async Task<string> ReadStreamLineAsync(StreamReader reader, TimeSpan idleTimeout, CancellationToken cancellationToken)
        {
            using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (idleTimeout != Timeout.InfiniteTimeSpan)
            {
                source.CancelAfter(idleTimeout);
            }

            try
            {
                return await reader.ReadLineAsync(source.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException e) when (source.IsCancellationRequested)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    // The caller gets its own token back, not the linked one
                    throw new TaskCanceledException(e.Message, e, cancellationToken);
                }

                throw new TimeoutException(
                    $"No complete line of the streamed response arrived within {idleTimeout}, the limit set by {nameof(MistralClient)}.{nameof(MistralClient.StreamIdleTimeout)}.", e);
            }
        }
#endif
    }
}
