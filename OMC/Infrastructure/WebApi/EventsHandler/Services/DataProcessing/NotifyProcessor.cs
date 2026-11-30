// © 2023, Worth Systems.

using Common.Models.Messages.Details;
using Common.Models.Messages.Details.Base;
using Common.Models.Responses;
using EventsHandler.Exceptions;
using EventsHandler.Properties;
using EventsHandler.Services.DataProcessing.Interfaces;
using EventsHandler.Services.DataProcessing.Models.Responses;
using EventsHandler.Services.DataProcessing.Strategy.Base.Interfaces;
using EventsHandler.Services.DataProcessing.Strategy.Manager.Interfaces;
using EventsHandler.Services.Validation.Interfaces;
using Notify.Exceptions;
using System.Text.Json;
using EventsHandler.Services.DataProcessing.Strategy.Implementations.Kto;
using EventsHandler.Services.DataProcessing.Strategy.Implementations.Print;
using EventsHandler.Services.DataProcessing.Strategy.Implementations.Products;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.Exceptions;
using WebQueries.KTO.Interfaces;
using WebQueries.MOBB.Interfaces;
using WebQueries.MOBB.Models;
using WebQueries.Print.Interfaces;
using WebQueries.Producten.Interfaces;
using WebQueries.Tracing;
using ZgwModels.Exceptions;
using ZgwModels.Enums;
using ZgwModels.Mapping.Enums.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Properties;
using ZgwModels.Serialization.Interfaces;

namespace EventsHandler.Services.DataProcessing
{
    /// <inheritdoc cref="IProcessingService"/>
    internal sealed class NotifyProcessor : IProcessingService
    {
        private readonly ISerializationService _serializer;
        private readonly IValidationService<NotificationEvent> _validator;
        private readonly IScenariosResolver<INotifyScenario, NotificationEvent> _resolver;
        private readonly IKtoScenarioFactory _ktoScenarioFactory;
        private readonly IMessageBoxScenario _messageBoxScenario;
        private readonly IPrintScenario _printScenario;
        private readonly IProductScenario _productScenario;
        private readonly TraceEmitter _traceEmitter;

        /// <summary>
        /// Initializes a new instance of the <see cref="NotifyProcessor"/> class.
        /// </summary>
        /// <param name="serializer">The input de(serializing) service.</param>
        /// <param name="validator">The input validating service.</param>
        /// <param name="resolver">The strategies resolving service.</param>
        /// <param name="ktoScenarioFactory">The strategy to send Kto</param>
        /// <param name="messageBoxScenario">The strategy to route MOBB/Berichten CloudEvents.</param>
        /// <param name="printScenario">The strategy to print and post a pre-composed PDF letter.</param>
        /// <param name="productScenario">The strategy to notify the owners of a newly created product.</param>
        /// <param name="traceEmitter">Broadcasts real-time processing steps to the dashboard.</param>
        public NotifyProcessor(
            ISerializationService serializer,
            IValidationService<NotificationEvent> validator,
            IScenariosResolver<INotifyScenario, NotificationEvent> resolver,
            IKtoScenarioFactory ktoScenarioFactory,
            IMessageBoxScenario messageBoxScenario,
            IPrintScenario printScenario,
            IProductScenario productScenario,
            TraceEmitter traceEmitter)  // Dependency Injection (DI)
        {
            this._serializer = serializer;
            this._validator = validator;
            this._resolver = resolver;
            this._ktoScenarioFactory = ktoScenarioFactory;
            this._messageBoxScenario = messageBoxScenario;
            this._printScenario = printScenario;
            this._productScenario = productScenario;
            this._traceEmitter = traceEmitter;
        }

        /// <inheritdoc cref="IProcessingService.ProcessAsync(object)"/>
        async Task<ProcessingResult> IProcessingService.ProcessAsync(object json)
        {
            BaseEnhancedDetails details = InfoDetails.Empty;

            // What the result's description says about the incoming payload, and so what reaches the response to
            // Open Notificaties and Sentry. The whole notification, except for a CloudEvent (see below).
            object describedJson = json;

            try
            {
                // Step 1: Convert incoming object to JsonElement for inspection
                JsonElement jsonElement = json switch
                {
                    JsonElement je => je,
                    string jsonString => JsonDocument.Parse(jsonString).RootElement,  // Already raw JSON text – parse directly, don't re-encode it
                    _ => JsonDocument.Parse(JsonSerializer.Serialize(json)).RootElement
                };

                // Step 2: Check if this is a CloudEvent (has specversion, type, source, id)
                bool isCloudEvent = IsCloudEvent(jsonElement);

                if (isCloudEvent)
                {
                    // Step 2a: CloudEvent handling – bypass NotificationEvent deserialization
                    string cloudEventType = jsonElement.GetProperty("type").GetString() ?? string.Empty;

                    // Never the CloudEvent itself: an Open VTB event's "data" holds the citizen's BSN (#267)
                    describedJson = DescribeCloudEvent(jsonElement);

                    // Route based on CloudEvent type – Open VTB's Berichten component emits types prefixed
                    // "nl.overheid.berichten." (confirmed against https://github.com/maykinmedia/open-vtb/blob/main/docs/installation/cloud_events.rst).
                    // Which specific type (e.g. "bericht-gepubliceerd" vs. "bericht-geregistreerd") actually
                    // requires action is decided inside MessageBoxScenario, not here – this is only domain routing.
                    if (cloudEventType.StartsWith("nl.overheid.berichten.", StringComparison.OrdinalIgnoreCase))
                    {
                        // Traced like a ZGW notification, so the dashboard can follow a Bericht through its
                        // whole fallback chain. It arrives via Open Notificaties like every other event.
                        TraceContext.Start(this._traceEmitter);
                        TraceContext.SetScenario("message-box");
                        TraceContext.Emit("opennotificaties", "ok", cloudEventType);
                        TraceContext.Emit("output-patronen", "ok");

                        // Pass the entire CloudEvent (jsonElement) to the scenario
                        HttpRequestResponse response = await _messageBoxScenario.ProcessCloudEventAsync(jsonElement);
                        return ToProcessingResult(response, describedJson, details);
                    }
                    else
                    {
                        // Unsupported CloudEvent type – skip
                        return ProcessingResult.Skipped($"Unsupported CloudEvent type: {cloudEventType}", describedJson, details);
                    }
                }

                // Step 3: Not a CloudEvent – proceed with the existing notification flow
                // (deserialize into NotificationEvent, validate, test detection, etc.)

                // Step 3a: Deserialize the payload into NotificationEvent
                NotificationEvent notification = this._serializer.Deserialize<NotificationEvent>(jsonElement);
                details = notification.Details;

                // Step 3b: Validate deserialized notification
                if (this._validator.Validate(ref notification) is HealthCheck.ERROR_Invalid)
                {
                    return ProcessingResult.NotPossible(
                        ZgwResources.Deserialization_ERROR_NotDeserialized_Notification_Properties_Message,
                        json, notification.Details);
                }

                // Step 3c: Ping/test detection – silently skip
                if (IsTest(notification))
                {
                    return ProcessingResult.Skipped(
                        ApiResources.Processing_ERROR_Notification_Test, json, details);
                }

                // A real notification is entering the pipeline — start a trace for the dashboard
                // (no-op if nobody is watching; cleared in the finally block below regardless). Its identifier
                // is derived from the notification, because it ends up in the reference handed to "Notify NL"
                // and that reference has to be the same on every delivery of this notification (#247).
                TraceContext.Start(this._traceEmitter, seed: this._serializer.Serialize(notification));
                TraceContext.Emit("opennotificaties", "ok");
                TraceContext.Emit("output-patronen", "ok");

                // Step 3d: Determine business scenario
                INotifyScenario scenario = await this._resolver.DetermineScenarioAsync(notification);  // TODO: If failure, return ProcessingResult here (response pattern)

                // Step 3e: Special handling for Kto scenario
                if (scenario is KtoScenario)
                {
                    try
                    {
                        TraceContext.Emit("kto", "start", "Attempting to send KTO survey");
                        WebQueries.KTO.Models.KtoScenario ktoScenario = _ktoScenarioFactory.Create();
                        HttpRequestResponse ktoResponse = await ktoScenario.SendKtoAsync(notification);
                        TraceContext.Emit("kto", ktoResponse.IsFailure ? "fail" : "ok",
                            ktoResponse.IsFailure ? ktoResponse.JsonResponse : "KTO survey sent");

                        return ktoResponse.IsFailure
                            ? ProcessingResult.Failure(ktoResponse.JsonResponse, json, details)
                            : ProcessingResult.Sent("Successfully sent KTO to KTO provider", json, details);
                    }
                    catch (Exception ex)
                    {
                        TraceContext.Emit("kto", "fail", ex.Message);
                        throw new Exception(ex.Message);
                    }
                }

                // Step 3e-bis: Special handling for the Print scenario. Like the KTO branch above, this
                // bypasses TryGetDataAsync/ProcessDataAsync: nothing about it is template-and-channel
                // shaped, it always posts one already-composed PDF.
                if (scenario is PrintScenario)
                {
                    HttpRequestResponse printResponse = await this._printScenario.ProcessPrintAsync(notification);

                    return ToProcessingResult(printResponse, json, details);
                }

                // Step 3e-ter: Special handling for the Product scenario. Same reason as the two branches
                // above: a created product notifies every "eigenaar" it has and always by e-mail, so
                // neither TryGetDataAsync's single party nor its channel-from-preference switch applies.
                if (scenario is ProductCreatedScenario)
                {
                    HttpRequestResponse productResponse = await this._productScenario.ProcessProductAsync(notification);

                    return ToProcessingResult(productResponse, json, details);
                }

                // Step 3f: For all other scenarios – query external data (OpenZaak, etc.)
                QueryingDataResponse queryDataResponse;

                if ((queryDataResponse = await scenario.TryGetDataAsync(notification)).IsFailure)
                {
                    string message = string.Format(
                        ApiResources.Processing_ERROR_Scenario_NotificationNotSent,
                        queryDataResponse.Message);

                    return ProcessingResult.Failure(message, json, details);
                }

                // Step 3g: Process the data (e.g., send to Notify NL)
                ProcessingDataResponse processingDataResponse = await scenario.ProcessDataAsync(notification, queryDataResponse.Content);

                return processingDataResponse.IsFailure
                    ? ProcessingResult.Failure(
                        string.Format(ApiResources.Processing_ERROR_Scenario_NotificationNotSent,
                            processingDataResponse.Message), json, details)
                    : processingDataResponse.IsSent
                        ? ProcessingResult.Sent(ApiResources.Processing_SUCCESS_Scenario_NotificationSent, json, details)
                        : ProcessingResult.Success(ApiResources.Processing_SUCCESS_Scenario_NotificationAlreadySent, json, details);
            }
            catch (Exception exception)
            {
                // Most call sites only emit "start" before a register/gate call, not a
                // try/catch around every single one — without this, an exception here would
                // otherwise leave the dashboard's trace hanging on that step forever instead
                // of showing the failure. The message is the same text already returned to the
                // API caller below via HandleException, just surfaced live on the dashboard too.
                TraceContext.EmitPendingFailure(exception.Message);
                return HandleException(exception, describedJson, details);
            }
            finally
            {
                // Never leak this trace's ambient state into unrelated work on a reused context.
                TraceContext.Clear();
            }
        }

        #region Helper methods

        /// <summary>
        /// The processing result of a scenario that answers with an <see cref="HttpRequestResponse"/>: the Berichtenbox,
        /// the printstraat and products.
        /// </summary>
        /// <remarks>
        ///   <see cref="ProcessingResult.Sent"/> (201) when it handed something to "Notify NL";
        ///   <see cref="ProcessingResult.Success"/> (202) when it finished without sending anything new, such as a Bericht
        ///   that needs no action or was sent before (#277). The scenario's own message is carried through either way,
        ///   so a deliberate drop ("Dropped: ...") stays visible in the response and the logs.
        /// </remarks>
        private static ProcessingResult ToProcessingResult(HttpRequestResponse response, object json, BaseEnhancedDetails details)
        {
            return response.IsFailure ? ProcessingResult.Failure(response.JsonResponse, json, details)
                 : response.IsSent    ? ProcessingResult.Sent(response.JsonResponse, json, details)
                                      : ProcessingResult.Success(response.JsonResponse, json, details);
        }

        private static bool IsCloudEvent(JsonElement potentialCloudEvent)
        {
            return potentialCloudEvent.TryGetProperty("specversion", out _) &&
                   potentialCloudEvent.TryGetProperty("type", out _) &&
                   potentialCloudEvent.TryGetProperty("source", out _) &&
                   potentialCloudEvent.TryGetProperty("id", out _);
        }

        private static bool IsTest(NotificationEvent notification)
        {
            const string testUrl = "http://some.hoofdobject.nl/";

            return notification is
            {
                Channel: Channels.Unknown,
                Resource: Resources.Unknown
            } &&
            string.Equals(notification.MainObjectUri.AbsoluteUri, testUrl) &&
            string.Equals(notification.ResourceUri.AbsoluteUri, testUrl);
        }

        /// <summary>
        /// How a CloudEvent is shown in the processing result: the same metadata the Berichtenbox reference sends to
        /// "Notify NL" (#265), so it can be found in Open Notificaties by its "subject", and nothing from its "data".
        /// </summary>
        internal static string DescribeCloudEvent(JsonElement cloudEvent)
            => MessageBoxNotifyReference.EventMetadataOf(cloudEvent).GetRawText();

        private static ProcessingResult HandleException(Exception exception, object json, BaseEnhancedDetails details)
        {
            return exception switch
            {
                JsonException => ProcessingResult.Skipped(exception.Message, json, details),
                NotImplementedException => ProcessingResult.Skipped(ApiResources.Processing_ERROR_Scenario_NotImplemented, json, details),
                AbortedNotifyingException => ProcessingResult.Aborted(exception.Message, json, details),
                // The WebQueries-layer counterpart, thrown by scenarios that cannot reference this project.
                ProcessingAbortedException => ProcessingResult.Aborted(exception.Message, json, details),
                // A partij that does not exist for the BSN, KVK number or id looked up. Retrying cannot conjure
                // it up, so this aborts (206) in every scenario rather than failing into endless redelivery.
                // Must stay above any HttpRequestException arm: it is one, and an outage must still fail.
                PartyNotFoundException => ProcessingResult.Aborted(exception.Message, json, details),
                NotifyClientException => ProcessingResult.Failure(
                    string.Format(ApiResources.Processing_ERROR_Exception_Notify, exception.Message), json, details),
                _ => ProcessingResult.Failure(
                    string.Format(ApiResources.Processing_ERROR_Exception_Unhandled, exception.GetType().Name, exception.Message), json, details)
            };
        }

        #endregion
    }
}