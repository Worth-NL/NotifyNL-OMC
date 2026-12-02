// © 2024, Worth Systems.

using System.Net;

namespace WebQueries.DataQuerying.Models.Responses
{
    /// <summary>
    /// Contains details of HTTP Response from a Web API service after sending to it
    /// <see cref="HttpMethod.Get"/>, <see cref="HttpMethod.Post"/> or similar HTTP Request.
    /// </summary>
    public readonly struct HttpRequestResponse
    {
        /// <summary>
        /// The affirmative status of the HTTP Request.
        /// </summary>
        public bool IsSuccess { get; }

        /// <summary>
        /// The negated status of the HTTP Request.
        /// </summary>
        public bool IsFailure => !this.IsSuccess;

        /// <summary>
        /// The JSON response from the Web API service.
        /// </summary>
        public string JsonResponse { get; }

        /// <summary>
        /// The HTTP status code the Web API service replied with.
        /// </summary>
        /// <remarks>
        ///   <see langword="null"/> when the call never produced a response at all - a timeout, a DNS or
        ///   TLS failure, or a cancellation - so a missing value means "no answer", not "answer without a
        ///   status".
        ///   <para>
        ///     Callers need this to tell a resource that genuinely is not there from a service that could
        ///     not be reached: the first must not be retried, the second must be.
        ///   </para>
        /// </remarks>
        public HttpStatusCode? StatusCode { get; }

        /// <summary>
        /// Whether a scenario handed something on, e.g. a notification to "Notify NL", rather than finishing without
        /// sending anything new. Decides between answering Open Notificaties with 201 and 202 (#277).
        /// </summary>
        public bool IsSent { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="HttpRequestResponse"/> struct.
        /// </summary>
        private HttpRequestResponse(bool isSuccess, string jsonResponse, HttpStatusCode? statusCode, bool isSent = false)
        {
            this.IsSuccess = isSuccess;
            this.JsonResponse = jsonResponse;
            this.StatusCode = statusCode;
            this.IsSent = isSent;
        }

        /// <summary>
        /// Success result.
        /// </summary>
        public static HttpRequestResponse Success(string jsonResponse, HttpStatusCode? statusCode = null)
            => new(true, jsonResponse, statusCode);

        /// <summary>
        /// Success result of a scenario that handed something on, e.g. a notification to "Notify NL".
        /// </summary>
        public static HttpRequestResponse Sent(string jsonResponse)
            => new(true, jsonResponse, statusCode: null, isSent: true);

        /// <summary>
        /// Failure result.
        /// </summary>
        public static HttpRequestResponse Failure(string jsonResponse, HttpStatusCode? statusCode = null)
            => new(false, jsonResponse, statusCode);
    }
}