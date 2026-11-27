// © 2024, Worth Systems.

using Sentry;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataQuerying.Strategies.Interfaces;
using WebQueries.DataSending.Clients.Enums;
using WebQueries.DataSending.Interfaces;
using WebQueries.Exceptions;
using WebQueries.Logging;
using ZgwModels.Mapping.Models.Interfaces;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Serialization.Interfaces;

namespace WebQueries.DataQuerying.Strategies.Base
{
    /// <inheritdoc cref="IQueryBase"/>
    public sealed class QueryBase : IQueryBase
    {
        private readonly ISerializationService _serializer;
        private readonly IHttpNetworkService _networkService;

        /// <inheritdoc cref="IQueryBase.Notification"/>
        NotificationEvent IQueryBase.Notification { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="QueryBase"/> class.
        /// </summary>
        public QueryBase(ISerializationService serializer, IHttpNetworkService networkService)  // Dependency Injection (DI)
        {
            this._serializer = serializer;
            this._networkService = networkService;
        }

        #region Internal methods
        /// <inheritdoc cref="IQueryBase.ProcessGetAsync{TModel}(HttpClientTypes, Uri, string)"/>
        async Task<TModel> IQueryBase.ProcessGetAsync<TModel>(HttpClientTypes httpClientType, Uri uri, string fallbackErrorMessage)
        {
            HttpRequestResponse response = await this._networkService.GetAsync(httpClientType, uri);

            LogToSentry($"GET {uri} | Success: {response.IsSuccess} | Response: {response.JsonResponse}",
                response.IsSuccess ? SentryLevel.Info : SentryLevel.Error);

            return GetApiResult<TModel>(httpClientType, response, uri, fallbackErrorMessage);
        }

        /// <inheritdoc cref="IQueryBase.ProcessPostAsync{TModel}(HttpClientTypes, Uri, string, string)"/>
        async Task<TModel> IQueryBase.ProcessPostAsync<TModel>(HttpClientTypes httpClientType, Uri uri, string jsonBody, string fallbackErrorMessage)
        {
            HttpRequestResponse response = await this._networkService.PostAsync(httpClientType, uri, jsonBody);

            LogToSentry($"POST {uri} | Success: {response.IsSuccess} | Response: {response.JsonResponse}",
                response.IsSuccess ? SentryLevel.Info : SentryLevel.Error);

            return GetApiResult<TModel>(httpClientType, response, uri, fallbackErrorMessage);
        }

        /// <inheritdoc cref="IQueryBase.ProcessGetBinaryAsBase64Async(HttpClientTypes, Uri, string)"/>
        async Task<string> IQueryBase.ProcessGetBinaryAsBase64Async(HttpClientTypes httpClientType, Uri uri, string fallbackErrorMessage)
        {
            HttpRequestResponse response = await this._networkService.GetBinaryAsBase64Async(httpClientType, uri);

            LogToSentry($"GET (binary) {uri} | Success: {response.IsSuccess}",
                response.IsSuccess ? SentryLevel.Info : SentryLevel.Error);

            return response.IsSuccess
                ? response.JsonResponse
                // NOTE: The status is carried on the exception for the same reason as in GetApiResult().
                : throw new HttpRequestException(
                    GetMessage(response.JsonResponse, uri, fallbackErrorMessage), null, response.StatusCode);
        }
        #endregion

        #region Helper methods
        private TModel GetApiResult<TModel>(HttpClientTypes httpClientType, HttpRequestResponse response, Uri uri, string fallbackErrorMessage)
            where TModel : struct, IJsonSerializable
        {
                return response.IsSuccess
                    ? this._serializer.Deserialize<TModel>(response.JsonResponse)

                    // Logging errors
                    : httpClientType is HttpClientTypes.Telemetry_Contactmomenten
                        or HttpClientTypes.Telemetry_Klantinteracties

                        // Soft error: HTTP Status Code 206
                        ? throw new TelemetryException(GetMessage(response.JsonResponse, uri, fallbackErrorMessage))

                        // Hard error: HTTP Status Code 400
                        //
                        // NOTE: The status the service replied with is carried on the exception so callers can
                        // tell a resource that is not there from a service that could not be reached. Without
                        // it the two are indistinguishable, and one of them ends up either retried forever or
                        // dropped forever.
                        : throw new HttpRequestException(
                            GetMessage(response.JsonResponse, uri, fallbackErrorMessage), null, response.StatusCode);
        }

        /// <remarks>
        ///   This message ends up in the response to Open Notificaties and in Sentry, and the URI or response can
        ///   carry a BSN (e.g. an OpenKlant party search), so personal numbers are masked; the rest stays readable.
        /// </remarks>
        private static string GetMessage(string jsonResult, Uri uri, string fallbackErrorMessage)
        {
            return PersonalDataScrubber.Scrub($"{fallbackErrorMessage} | URI: {uri} | JSON response: {jsonResult}")!;
        }

        /// <remarks>
        ///   Masks personal numbers such as a BSN in the URI or response before it reaches Sentry.
        /// </remarks>
        private static void LogToSentry(string message, SentryLevel level = SentryLevel.Info)
        {
            SentrySdk.CaptureMessage(PersonalDataScrubber.Scrub(message)!, level);
        }
        #endregion
    }
}