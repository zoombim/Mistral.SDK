using System.Net.Http;

namespace Mistral.SDK
{
    /// <summary>
    /// Thrown when Mistral ends a generation with an error, in a response with HTTP status 200.
    /// What was written before the error is not a complete answer. This can happen occasionally.
    /// The request is first repeated once, unless a part of the answer was already returned from a stream.
    /// </summary>
    /// <remarks>
    /// It is an <see cref="HttpRequestException"/>, the same as for a request that fails, so code that already catches those keeps working.
    /// </remarks>
    public class GenerationFailedException : HttpRequestException
    {
        /// <summary>
        /// Creates the exception with a message that describes the failed generation.
        /// </summary>
        public GenerationFailedException(string message) : base(message)
        {
        }
    }
}
