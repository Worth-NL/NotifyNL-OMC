// © 2024, Worth Systems.

using Common.Constants;
using Common.Extensions;
using Common.Models.Responses;
using Common.Settings.Configuration;
using EventsHandler.Controllers.Base;
using EventsHandler.Services.Responding.Interfaces;
using Microsoft.AspNetCore.Mvc;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataSending.Clients.Factories;
using WebQueries.DataSending.Interfaces;
using WebQueries.DataSending.Models.DTOs;
using WebQueries.DataSending.Models.Reponses;
using WebQueries.Exceptions;
using WebQueries.MOBB.Interfaces;
using WebQueries.Print.Interfaces;
using WebQueries.Print.Models;
using WebQueries.Producten.Models;
using WebQueries.MOBB.Models;
using WebQueries.Register;
using WebQueries.Register.Interfaces;
using WebQueries.Tracing;
using ZgwModels.Enums;
using ZgwModels.Extensions;
using ZgwModels.Mapping.Enums.NotificatieApi;
using ZgwModels.Mapping.Enums.NotifyNL;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.NotifyNL;
using ZgwModels.Mapping.Models.POCOs.OpenVtb;
using ZgwModels.Serialization.Interfaces;

namespace EventsHandler.Services.Responding.v2
{
    /// <inheritdoc cref="GeneralResponder"/>
    /// <remarks>
    ///   Version: "OpenKlant" (2.0) Web API service | "OMC workflow" v2.
    /// </remarks>
    /// <seealso cref="IRespondingService"/>
    internal sealed class NotifyCallbackResponder : GeneralResponder
    {
        private readonly OmcConfiguration _configuration;
        private readonly IRespondingService<ProcessingResult> _responder;
        private readonly ITelemetryService _telemetry;
        private readonly INotifyService<NotifyData> _notifyService;
        private readonly IMessageBoxScenario _messageBoxScenario;
        private readonly IPrintScenario _printScenario;
        private readonly TraceEmitter _traceEmitter;

        /// <summary>
        /// Initializes a new instance of the <see cref="NotifyCallbackResponder"/> class.
        /// </summary>
        /// <param name="configuration">The configuration of the application.</param>
        /// <param name="serializer">The input de(serializing) service.</param>
        /// <param name="telemetry">The telemetry service registering API events.</param>
        /// <param name="notifyService">Fetches the original notification back from "Notify NL" by its id, so the delivery receipt can be recorded against what was actually sent.</param>
        /// <param name="messageBoxScenario">Used to continue the MOBB fallback chain when a delivery-receipt callback reports failure.</param>
        /// <param name="printScenario">Completes a print ("printstraat") delivery receipt: registers the contactmoment and removes the triggering object once the letter went out.</param>
        /// <param name="traceEmitter">Broadcasts this callback's outcome to the dashboard, correlated back to the original trace via <see cref="NotifyReference.TraceId"/>.</param>
        public NotifyCallbackResponder(OmcConfiguration configuration, ISerializationService serializer, ITelemetryService telemetry, INotifyService<NotifyData> notifyService, IMessageBoxScenario messageBoxScenario, IPrintScenario printScenario, TraceEmitter traceEmitter)  // Dependency Injection (DI)
            : base(serializer)
        {
            this._configuration = configuration;
            this._responder = this;  // NOTE: Shortcut to use interface methods faster ("NotifyResponder" parent derives from "IRespondingService<T>" interface)
            this._telemetry = telemetry;
            this._notifyService = notifyService;
            this._messageBoxScenario = messageBoxScenario;
            this._printScenario = printScenario;
            this._traceEmitter = traceEmitter;
        }

        /// <inheritdoc cref="GeneralResponder.HandleNotifyCallbackAsync(object)"/>
        internal override async Task<IActionResult> HandleNotifyCallbackAsync(object json)
        {
            try
            {
                DeliveryReceipt callback = Serializer.Deserialize<DeliveryReceipt>(json);
                FeedbackTypes status = callback.Status.ConvertToFeedbackStatus();

                if (string.IsNullOrEmpty(callback.Reference))
                {
                    return new AcceptedResult
                    {
                        Value = new { message = "No reference found. Unable to send telemetry." }
                    };
                }

                LogContactRegistration(callback, status);

                HttpRequestResponse? informResult = null;

                if (status is FeedbackTypes.Success or FeedbackTypes.Failure)
                {
                    // First-version draft: MOBB/Berichtenbox callbacks carry a MessageBoxNotifyReference
                    // instead of the standard NotifyReference, so they need their own contactmoment path.
                    if (await IsMessageBoxCallbackAsync(callback))
                    {
                        informResult = await InformUserAboutMessageBoxStatusAsync(callback, status);
                    }
                    else if (await IsPrintCallbackAsync(callback))
                    {
                        informResult = await InformUserAboutPrintStatusAsync(callback, status);
                    }
                    else if (await IsProductCallbackAsync(callback))
                    {
                        informResult = await InformUserAboutProductStatusAsync(callback, status);
                    }
                    else
                    {
                        (NotifyReference reference, NotifyMethods notificationMethod) = await ExtractCallbackDataAsync(callback);

                        EmitChannelConfirmationTrace(reference.TraceId, HandedOffAtUnixMs(reference.SentAtUnixMs, callback), notificationMethod, status);

                        HttpRequestResponse contactMomentResult = await InformUserAboutStatusAsync(callback, reference, notificationMethod, status);
                        EmitContactMomentTrace(reference.TraceId, HandedOffAtUnixMs(reference.SentAtUnixMs, callback), contactMomentResult);

                        informResult = contactMomentResult;
                    }
                }

                // If we have a telemetry result, base the HTTP response on that
                if (informResult != null)
                {
                    return new ObjectResult(new
                    {
                        success = informResult.Value.IsSuccess,
                        message = informResult.Value.JsonResponse
                    })
                    {
                        StatusCode = informResult.Value.IsFailure
                            ? StatusCodes.Status500InternalServerError
                            : StatusCodes.Status201Created
                    };
                }

                // Fallback when no telemetry call was made
                return new ObjectResult(new
                {
                    success = true,
                    message = "Callback processed successfully (no telemetry sent)."
                })
                {
                    StatusCode = StatusCodes.Status202Accepted
                };
            }
            catch (Exception ex)
            {
                // Centralized fallback for any unexpected errors
                var errorResponse = new
                {
                    statusCode = StatusCodes.Status500InternalServerError,
                    statusDescription = "[ERROR] Failed to process Notify callback",
                    details = new { message = ex.Message }
                };

                return new ObjectResult(errorResponse)
                {
                    StatusCode = StatusCodes.Status500InternalServerError
                };
            }
        }

        #region Helper methods
        private const string True = "true";
        private const string False = "false";

        private async Task<HttpRequestResponse> InformUserAboutStatusAsync(
            DeliveryReceipt callback, NotifyReference reference, NotifyMethods notificationMethod, FeedbackTypes feedbackType)
        {
            NotificationData notificationData = await GetNotificationDataAsync(reference, notificationMethod, callback.Id);

            // Register the new status of the notification (for the user)
            return await _telemetry.ReportCompletionAsync(
                reference,
                notificationMethod,
                callback.Recipient,
                messages: [
                    DetermineUserMessageSubject(feedbackType, notificationMethod,
                        notificationData.IsSuccess ? notificationData.Subject : string.Empty),
                    DetermineUserMessageBody(feedbackType, notificationMethod,
                        notificationData.IsSuccess ? notificationData.Body : string.Empty),
                    feedbackType == FeedbackTypes.Success ? True : False,
                    notificationData.IsSuccess ? notificationData.SentAt : string.Empty
                ]);
        }

        /// <summary>
        /// Registers the contactmoment for a print (printstraat) delivery receipt and, when the letter
        /// actually went out, removes the object that requested it.
        /// </summary>
        /// <remarks>
        ///   Mirrors <see cref="InformUserAboutStatusAsync"/> - the messages are built exactly the same way,
        ///   from the same delivery receipt and notification data - so a printed letter is recorded on the
        ///   same terms as an e-mail or SMS. The print flow deliberately registers nothing at send time.
        /// </remarks>
        private async Task<HttpRequestResponse> InformUserAboutPrintStatusAsync(DeliveryReceipt callback, FeedbackTypes feedbackType)
        {
            (PrintNotifyReference reference, NotifyMethods notificationMethod) = await ExtractPrintCallbackDataAsync(callback);

            OmcController.LogApiResponse(
                feedbackType == FeedbackTypes.Failure ? LogLevel.Warning : LogLevel.Information,
                $"[Print callback] Object {reference.ObjectId} (party {reference.PartyId}): channel {notificationMethod} reported {feedbackType}.");

            NotificationData notificationData = await GetObjectScenarioNotificationDataAsync(notificationMethod, callback.Id);

            return await _printScenario.HandleDeliveryCallbackAsync(
                reference,
                notificationMethod,
                succeeded: feedbackType == FeedbackTypes.Success,
                messages: [
                    // The object's own "contact_onderwerp" wins: for a precompiled letter the PDF is opaque
                    // to Notify NL, so its notification subject is the literal "Pre-compiled PDF" - useless
                    // to a citizen reading their contactmomenten. Everything else is resolved exactly as the
                    // e-mail and SMS paths resolve it.
                    reference.Subject.IsNotNullOrEmpty()
                        ? reference.Subject
                        : DetermineUserMessageSubject(feedbackType, notificationMethod,
                            notificationData.IsSuccess ? notificationData.Subject : string.Empty),
                    DetermineUserMessageBody(feedbackType, notificationMethod,
                        notificationData.IsSuccess ? notificationData.Body : string.Empty),
                    feedbackType == FeedbackTypes.Success ? True : False,
                    notificationData.IsSuccess ? notificationData.SentAt : string.Empty
                ]);
        }

        /// <summary>
        /// Resolves the dashboard trace this delivery receipt belongs to (if any — older
        /// in-flight sends from before this correlation existed won't have a <see cref="NotifyReference.TraceId"/>)
        /// and reports the channel-send stage's real outcome back to it — the stage that's been
        /// sitting in "pending" since the original scenario handed off to "Notify NL" (see
        /// EventsHandler.Services.DataProcessing.Strategy.Base.BaseScenario.ProcessDataAsync).
        /// This is genuinely the moment Notify NL confirms delivery, not the synchronous send.
        /// </summary>
        private void EmitChannelConfirmationTrace(string? traceId, long? sentAtUnixMs, NotifyMethods notificationMethod, FeedbackTypes feedbackType)
        {
            if (string.IsNullOrEmpty(traceId) || !this._traceEmitter.HasSubscribers)
            {
                return;
            }

            string channelStage = notificationMethod switch
            {
                NotifyMethods.Email => "notify-email",
                NotifyMethods.Sms => "notify-sms",
                NotifyMethods.Letter => "notify-post",
                _ => "kanaalresolutie"
            };
            string status = feedbackType == FeedbackTypes.Success ? "ok" : "fail";
            (long elapsedMs, string detail) = DescribeElapsedSinceSend(sentAtUnixMs, "confirmed by Notify NL");

            this._traceEmitter.Emit(new TraceEvent(traceId, channelStage, status, Scenario: null, Detail: detail, ElapsedMs: elapsedMs));
        }

        /// <summary>
        /// Reports the "contactmoment" stage's real outcome, based on whether the write to
        /// Contactmomenten/Klantinteracties itself succeeded — deliberately independent of the
        /// channel-send stage's status above: Notify NL confirming delivery doesn't guarantee
        /// the contactmoment write also succeeded, and a failed send still gets its own
        /// "delivery failed" message registered as a (successful) contactmoment.
        /// </summary>
        private void EmitContactMomentTrace(string? traceId, long? sentAtUnixMs, HttpRequestResponse contactMomentResult)
        {
            if (string.IsNullOrEmpty(traceId) || !this._traceEmitter.HasSubscribers)
            {
                return;
            }

            string status = contactMomentResult.IsSuccess ? "ok" : "fail";
            (long elapsedMs, string detail) = DescribeElapsedSinceSend(sentAtUnixMs,
                contactMomentResult.IsSuccess ? "contactmoment registered" : $"failed to register contactmoment: {contactMomentResult.JsonResponse}");

            this._traceEmitter.Emit(new TraceEvent(traceId, "contactmoment", status, Scenario: null, Detail: detail, ElapsedMs: elapsedMs));
        }

        /// <summary>
        /// When the notification was handed to "Notify NL": from the reference when it still carries that moment
        /// (sent before #247), otherwise the receipt's own "created_at" - when "Notify NL" accepted it.
        /// </summary>
        internal static long? HandedOffAtUnixMs(long? sentAtUnixMs, DeliveryReceipt callback)
        {
            if (sentAtUnixMs is not null)
            {
                return sentAtUnixMs;
            }

            if (callback.CreatedAt == default)
            {
                return null;
            }

            DateTime createdAt = callback.CreatedAt.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(callback.CreatedAt, DateTimeKind.Utc)  // "Notify NL" reports UTC
                : callback.CreatedAt;

            return new DateTimeOffset(createdAt).ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// Computes how long it's been since the original scenario handed this notification off
        /// to "Notify NL" (if that moment was recorded), appending the elapsed time to
        /// <paramref name="outcomeText"/> for the trace's detail message.
        /// </summary>
        private static (long ElapsedMs, string Detail) DescribeElapsedSinceSend(long? sentAtUnixMs, string outcomeText)
        {
            if (sentAtUnixMs is not { } sentAt)
            {
                return (0, outcomeText);
            }

            long elapsedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - sentAt;

            // TimeSpan's custom "mm" format is a component (0-59), not a total — formatting
            // directly with "mm\:ss" would silently truncate any elapsed hours/days instead of
            // rolling them into the minutes shown. TotalMinutes doesn't have that problem.
            TimeSpan elapsed = TimeSpan.FromMilliseconds(elapsedMs);
            return (elapsedMs, $"{outcomeText} after {(int)elapsed.TotalMinutes}:{elapsed.Seconds:D2}");
        }

        /// <summary>
        /// "Product created" counterpart of <see cref="InformUserAboutStatusAsync"/>.
        /// </summary>
        /// <remarks>
        ///   The messages are built the same way, from what "Notify NL" actually rendered rather than from
        ///   what OMC asked it to render, so the contactmoment records what the owner really received.
        ///   <para>
        ///     Only receipts reach here. An owner with no address, or a send "Notify NL" refused, never
        ///     produced one and was registered at delivery time instead.
        ///   </para>
        /// </remarks>
        private async Task<HttpRequestResponse> InformUserAboutProductStatusAsync(
            DeliveryReceipt callback, FeedbackTypes feedbackType)
        {
            (ProductNotifyReference reference, NotifyMethods notificationMethod) =
                await ExtractProductCallbackDataAsync(callback);

            // The product reference carries the same trace correlation as a NotifyReference, so a receipt
            // closes its dashboard trace the same way the classic scenarios' receipts do.
            EmitChannelConfirmationTrace(reference.TraceId, HandedOffAtUnixMs(reference.SentAtUnixMs, callback), notificationMethod, feedbackType);

            // A product notification has no NotifyReference of its own to hand to the notify service, and
            // resolving the client from a default one throws while the cached client is still empty - which
            // silently swapped the rendered e-mail for the generic fallback text on the first receipt after
            // a start. The object-driven scenarios already have the shape that avoids it.
            NotificationData notificationData =
                await GetObjectScenarioNotificationDataAsync(notificationMethod, callback.Id);

            HttpRequestResponse contactMomentResult = await _telemetry.ReportProductCompletionAsync(
                reference,
                notificationMethod,
                messages:
                [
                    DetermineUserMessageSubject(feedbackType, notificationMethod,
                        notificationData.IsSuccess ? notificationData.Subject : string.Empty),
                    AppendFailureReason(
                        DetermineUserMessageBody(feedbackType, notificationMethod,
                            notificationData.IsSuccess ? notificationData.Body : string.Empty),
                        feedbackType, callback.Status),
                    feedbackType == FeedbackTypes.Success ? True : False,
                    notificationData.IsSuccess ? notificationData.SentAt : string.Empty
                ]);

            EmitContactMomentTrace(reference.TraceId, HandedOffAtUnixMs(reference.SentAtUnixMs, callback), contactMomentResult);

            return contactMomentResult;
        }

        /// <summary>
        /// Appends why "Notify NL" could not deliver, to the contactmoment of a failed delivery.
        /// </summary>
        /// <remarks>
        ///   The status is the only reason a delivery receipt carries. Without it, a mailbox that does not exist
        ///   and a mailbox that was temporarily full both read as the same generic failure.
        ///   <para>
        ///     The body is cut, not the reason, so a long e-mail still fits <see cref="ContactMomentContent.MaxLength"/>
        ///     with its reason intact.
        ///   </para>
        /// </remarks>
        private static string AppendFailureReason(string body, FeedbackTypes feedbackType, DeliveryStatuses status)
        {
            if (feedbackType != FeedbackTypes.Failure)
            {
                return body;
            }

            string reason = status switch
            {
                DeliveryStatuses.PermanentFailure => UxMessages.Reasons.PermanentFailure,
                DeliveryStatuses.TemporaryFailure => UxMessages.Reasons.TemporaryFailure,
                DeliveryStatuses.TechnicalFailure => UxMessages.Reasons.TechnicalFailure,
                DeliveryStatuses.ValidationFailed => UxMessages.Reasons.ValidationFailed,
                DeliveryStatuses.VirusScanFailed => UxMessages.Reasons.VirusScanFailed,
                _ => string.Format(UxMessages.Reasons.OtherStatus, status)
            };

            if (string.IsNullOrWhiteSpace(body))
            {
                return $"Reden: {reason}";
            }

            string suffix = $"\n\nReden: {reason}";

            return $"{ContactMomentContent.Truncate(body, ContactMomentContent.MaxLength - suffix.Length)}{suffix}";
        }

        /// <summary>
        /// MOBB / Berichtenbox counterpart of <see cref="InformUserAboutStatusAsync"/>.
        /// </summary>
        /// <remarks>
        ///   On a failure callback, this also continues the MOBB -> digitale-post -> letter fallback
        ///   chain (see <see cref="IMessageBoxScenario.HandleDeliveryFailureAsync"/>) - the "(Permanent)
        ///   Success?" / "Notificatie gelukt?" gateways in the BPMN evaluate this asynchronous delivery
        ///   status, not the synchronous send-call response already handled when the message was first sent.
        ///   <para>
        ///     The fallback runs before the contactmoment is registered, so the contactmoment can say whether OMC
        ///     really took further action ("verdereActieOndernomen"): only when the next channel was handed to
        ///     "Notify NL". A fallback that fails on the spot - no BRP address, a refused letter, a recipient that
        ///     does not resolve again - leaves "false", the record that calls for manual follow-up. When the letter
        ///     was not sent because an attachment could not be fetched, the body also names that document (#271).
        ///   </para>
        ///   <para>
        ///     Whether the Bericht was delivered is decided by the status alone; Logius' reason ("detailed_status_code")
        ///     only matters when it was not (#262). <see cref="MessageBoxReasonCodes.BerichtBestaatAl"/>: the citizen
        ///     already has it, so no fallback and no klantcontact. <see cref="MessageBoxReasonCodes.NietActiefOfGeabonneerd"/>:
        ///     not a failed contact, so no klantcontact once the next channel was started. Every other reason, and none,
        ///     is a failed klantcontact. A delivery with a warning is delivered, whatever its reason.
        ///   </para>
        ///   <para>
        ///     The HTTP response still reflects whether the registration itself succeeded. When it failed,
        ///     "Notify NL" retries this callback; the fallback then finds its own earlier send and does not send
        ///     again (#247), and the registration finds the klantcontact it already wrote, so only what is still
        ///     missing is done.
        ///   </para>
        /// </remarks>
        private async Task<HttpRequestResponse> InformUserAboutMessageBoxStatusAsync(DeliveryReceipt callback, FeedbackTypes feedbackType)
        {
            (MessageBoxNotifyReference reference, NotifyMethods notificationMethod) = await ExtractMessageBoxCallbackDataAsync(callback);

            OmcController.LogApiResponse(
                feedbackType == FeedbackTypes.Failure ? LogLevel.Warning : LogLevel.Information,
                $"[MOBB callback] Message {reference.MessageId} (party {reference.PartyId}): channel {notificationMethod} reported {feedbackType}.");

            // Whether the Bericht was delivered is decided by the status; Logius' reason only matters when it was not
            string? reason = feedbackType == FeedbackTypes.Failure && notificationMethod == NotifyMethods.Mobb
                ? callback.DetailedStatusCode
                : null;

            if (reason == MessageBoxReasonCodes.BerichtBestaatAl)
            {
                OmcController.LogApiResponse(
                    LogLevel.Information,
                    $"[MOBB callback] Message {reference.MessageId}: Logius reports {reason}; the citizen already has it, no fallback and no klantcontact.");

                return HttpRequestResponse.Success($"Bericht already delivered ({reason}); no fallback and no klantcontact.");
            }

            NotificationData notificationData = await GetObjectScenarioNotificationDataAsync(notificationMethod, callback.Id);

            (string subject, string body) = feedbackType == FeedbackTypes.Success && notificationMethod == NotifyMethods.Mobb
                ? await GetDeliveredBerichtContentAsync(reference.MessageId)
                : (notificationData.IsSuccess ? notificationData.Subject : string.Empty,
                   notificationData.IsSuccess ? notificationData.Body : string.Empty);

            (bool furtherActionTaken, string? followUpNote) = feedbackType == FeedbackTypes.Failure
                ? await ContinueMessageBoxFallbackAsync(reference, notificationMethod)
                : (false, null);

            // NOTE: Only when the next channel was started: it registers a klantcontact of its own. When it could not be,
            //       nothing more is coming for this Bericht, so the failed klantcontact is still registered as the record
            //       that calls for manual follow-up.
            if (reason == MessageBoxReasonCodes.NietActiefOfGeabonneerd && furtherActionTaken)
            {
                OmcController.LogApiResponse(
                    LogLevel.Information,
                    $"[MOBB callback] Message {reference.MessageId}: Logius reports {reason}; next channel started, no klantcontact for the Berichtenbox.");

                return HttpRequestResponse.Success($"No Berichtenbox or no subscription ({reason}); next channel started, no klantcontact.");
            }

            return await _telemetry.ReportMessageBoxCompletionAsync(
                reference,
                notificationMethod,
                callback.Recipient,
                messages: [
                    DetermineUserMessageSubject(feedbackType, notificationMethod, subject),
                    AppendFollowUpNote(
                        DetermineUserMessageBody(feedbackType, notificationMethod, body),
                        followUpNote),
                    feedbackType == FeedbackTypes.Success ? True : False,
                    notificationData.IsSuccess ? notificationData.SentAt : string.Empty,
                    furtherActionTaken ? True : False
                ]);
        }

        /// <summary>
        /// The subject and text of a Bericht delivered to the Berichtenbox, fetched from "Open VTB" again for its
        /// klantcontact.
        /// </summary>
        /// <remarks>
        ///   "Notify NL" does not keep the content of a Berichtenbox message: the body it returns is a placeholder
        ///   saying so, which every such klantcontact used to show (#280).
        ///   <para>
        ///     Never throws: when the Bericht cannot be fetched, both are empty, so the klantcontact gets the fixed
        ///     Berichtenbox texts rather than not being registered at all.
        ///   </para>
        /// </remarks>
        private async Task<(string Subject, string Body)> GetDeliveredBerichtContentAsync(Guid messageId)
        {
            try
            {
                VtbMessage message = await _messageBoxScenario.GetMessageAsync(messageId);

                return (message.Subject, message.MessageText);
            }
            catch (Exception exception)
            {
                OmcController.LogApiResponse(
                    LogLevel.Warning,
                    new ObjectResult(new { message = $"[MOBB callback] Message {messageId}: could not fetch the Bericht from Open VTB for its klantcontact, using the fixed texts: {exception.Message}" })
                    {
                        StatusCode = StatusCodes.Status500InternalServerError
                    });

                return (string.Empty, string.Empty);
            }
        }

        /// <summary>
        /// Attempts the next fallback channel for a MOBB Bericht after its delivery-receipt callback
        /// reported failure, and logs the outcome. Never throws - a fallback failure must not break the
        /// callback's own HTTP response to Notify NL.
        /// </summary>
        /// <returns>
        ///   FurtherActionTaken: <see langword="true"/> when the next channel was handed to "Notify NL" (now or by an
        ///   earlier attempt); <see langword="false"/> when no channel is left or the attempt failed.
        ///   <para>
        ///     FollowUpNote: why the next channel was not sent, for the employee who follows the klantcontact up;
        ///     <see langword="null"/> when there is nothing to add.
        ///   </para>
        /// </returns>
        private async Task<(bool FurtherActionTaken, string? FollowUpNote)> ContinueMessageBoxFallbackAsync(
            MessageBoxNotifyReference reference, NotifyMethods failedChannel)
        {
            try
            {
                HttpRequestResponse fallbackResult = await _messageBoxScenario.HandleDeliveryFailureAsync(reference, failedChannel);

                OmcController.LogApiResponse(
                    fallbackResult.IsFailure ? LogLevel.Error : LogLevel.Information,
                    new ObjectResult(new { message = $"[MOBB fallback] {fallbackResult.JsonResponse}" })
                    {
                        StatusCode = fallbackResult.IsFailure
                            ? StatusCodes.Status500InternalServerError
                            : StatusCodes.Status201Created
                    });

                return (fallbackResult.IsSuccess, null);
            }
            catch (AttachmentUnavailableException exception)
            {
                // NOTE: A letter never goes out without its attachments, and nothing delivers a delivery receipt's
                //       fallback again. So no letter: the klantcontact names the attachment and the reason instead,
                //       for manual follow-up (#271). Whether the failure may pass or not makes no difference here.
                OmcController.LogApiResponse(
                    LogLevel.Error,
                    new ObjectResult(new { message = $"[MOBB fallback] Letter not sent: {exception.Message}" })
                    {
                        StatusCode = StatusCodes.Status500InternalServerError
                    });

                return (false, $"Vervolg: {string.Format(UxMessages.Mobb.LetterNotSentAttachmentUnavailable, exception.Attachment, exception.Reason)}");
            }
            catch (LetterNotSentException exception)
            {
                // NOTE: Same as above for any other reason a retry will not change, e.g. a letter without an oplegbrief
                //       for a Bericht without attachments (#273): the klantcontact says why, for manual follow-up.
                OmcController.LogApiResponse(
                    LogLevel.Error,
                    new ObjectResult(new { message = $"[MOBB fallback] {exception.Message}" })
                    {
                        StatusCode = StatusCodes.Status500InternalServerError
                    });

                return (false, $"Vervolg: {exception.FollowUpNote}");
            }
            catch (Exception exception)
            {
                OmcController.LogApiResponse(
                    LogLevel.Error,
                    new ObjectResult(new { message = $"[MOBB fallback] Unhandled exception: {exception.Message}" })
                    {
                        StatusCode = StatusCodes.Status500InternalServerError
                    });

                return (false, null);
            }
        }

        /// <summary>
        /// Adds why the next channel of a MOBB Bericht was not sent to the body of the klantcontact.
        /// </summary>
        /// <remarks>
        ///   Like <see cref="AppendFailureReason"/>, the body is cut, not the note, so the note always fits
        ///   <see cref="ContactMomentContent.MaxLength"/> whole.
        /// </remarks>
        internal static string AppendFollowUpNote(string body, string? followUpNote)
        {
            if (string.IsNullOrWhiteSpace(followUpNote))
            {
                return body;
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                return followUpNote;
            }

            string suffix = $"\n\n{followUpNote}";

            return $"{ContactMomentContent.Truncate(body, ContactMomentContent.MaxLength - suffix.Length)}{suffix}";
        }

        private void LogContactRegistration(DeliveryReceipt callback, FeedbackTypes feedbackType)
        {
            try
            {
                ObjectResult response = this._responder.GetResponse(
                    feedbackType is FeedbackTypes.Success or FeedbackTypes.Info or FeedbackTypes.Failure
                        ? ProcessingResult.Success(GetDeliveryStatusLogMessage(callback))
                        : ProcessingResult.Failure(GetDeliveryStatusLogMessage(callback))
                );

                OmcController.LogApiResponse(
                    feedbackType == FeedbackTypes.Failure ? LogLevel.Error : LogLevel.Information,
                    response
                );
            }
            catch (Exception exception)
            {
                OmcController.LogApiResponse(
                    LogLevel.Error,
                    new ObjectResult(GetDeliveryErrorLogMessage(callback, exception))
                    {
                        StatusCode = StatusCodes.Status500InternalServerError
                    }
                );
            }
        }

        internal static string DetermineUserMessageSubject(
            FeedbackTypes feedbackType, NotifyMethods notificationMethod, string subject)
        {
            return feedbackType switch
            {
                FeedbackTypes.Success =>
                    string.IsNullOrEmpty(subject)  // Notify NL returns no subject (null) for an SMS
                        ? notificationMethod switch
                        {
                            NotifyMethods.Email => UxMessages.Email.SuccessSubject,
                            NotifyMethods.Sms => UxMessages.Sms.SuccessSubject,
                            NotifyMethods.Letter => UxMessages.Letter.SuccessSubject,
                            NotifyMethods.Mobb => UxMessages.Mobb.SuccessSubject,
                            _ => string.Empty
                        }
                        : subject  // Use the subject from the original notification if available
                    ,

                FeedbackTypes.Failure =>
                    notificationMethod switch
                    {
                        NotifyMethods.Email => UxMessages.Email.FailureSubject,
                        NotifyMethods.Sms => UxMessages.Sms.FailureSubject,
                        NotifyMethods.Letter => UxMessages.Letter.FailureSubject,
                        NotifyMethods.Mobb => UxMessages.Mobb.FailureSubject,
                        _ => string.Empty
                    },

                _ => string.Empty
            };
        }

        internal static string DetermineUserMessageBody(
            FeedbackTypes feedbackType, NotifyMethods notificationMethod, string body)
        {
            return feedbackType switch
            {
                FeedbackTypes.Success =>
                    string.IsNullOrEmpty(body)
                        ? notificationMethod switch
                        {
                            NotifyMethods.Email => UxMessages.Email.SuccessBody,
                            NotifyMethods.Sms => UxMessages.Sms.SuccessBody,
                            NotifyMethods.Letter => UxMessages.Letter.SuccessBody,
                            NotifyMethods.Mobb => UxMessages.Mobb.SuccessBody,
                            _ => string.Empty
                        }
                        : body  // Use the body from the original notification if available
                ,
                FeedbackTypes.Failure =>
                    notificationMethod switch
                    {
                        NotifyMethods.Email => UxMessages.Email.FailureBody,
                        NotifyMethods.Sms => UxMessages.Sms.FailureBody,
                        NotifyMethods.Letter => UxMessages.Letter.FailureBody,
                        NotifyMethods.Mobb => UxMessages.Mobb.FailureBody,
                        _ => string.Empty
                    },

                _ => string.Empty
            };
        }

        private async Task<NotificationData> GetNotificationDataAsync(
            NotifyReference reference, NotifyMethods notificationMethod, Guid notificationId)
        {
            try
            {
                var data = new NotifyData(notificationMethod, String.Empty, Guid.Empty, [], reference);
                return await this._notifyService.GetNotificationDataAsync(data, notificationId);
            }
            catch (Exception exception)
            {
                // Must not throw: EmitContactMomentTrace (called by InformUserAboutStatusAsync's
                // caller, right after it returns) would otherwise never run, leaving the dashboard's
                // "contactmoment" node stuck at "pending" forever for a request that already
                // finished. Same defensive shape as the MOBB counterpart below.
                return NotificationData.Failure(exception.Message);
            }
        }

        /// <summary>
        /// MOBB / Berichtenbox counterpart of <see cref="GetNotificationDataAsync"/>.
        /// </summary>
        /// <remarks>
        ///   <see cref="NotifyData"/> (and, transitively, <see cref="INotifyService{TPackage}.GetNotificationDataAsync"/>'s
        ///   static <c>INotifyClient</c> cache) requires a <see cref="NotifyReference"/> wrapping a real
        ///   <c>NotificationEvent</c>, which a MOBB/CloudEvent-driven send does not have. A throwaway, empty
        ///   <see cref="NotificationEvent"/> is built here purely to satisfy that type requirement - it is
        ///   never persisted or sent anywhere, only used in-memory for this one call.
        ///   <para>
        ///   Its <c>Channel</c> is deliberately set to <see cref="Channels.Objects"/> rather than left at the
        ///   default <c>Unknown</c>: <see cref="NotificationEventExtensions.GetOrganizationId"/> throws for
        ///   any channel it doesn't recognize (only <c>Cases</c>/<c>Decisions</c>/<c>Objects</c> resolve),
        ///   and for MOBB - which never has a real "Cases"/"Decisions" channel - this would otherwise throw
        ///   on every single call, not just an occasional cold-start. Confirmed safe: <see cref="NotificationClientFactory"/>
        ///   only uses this value for a log line, never to select which Notify NL account/credentials are used
        ///   (there is exactly one, configured globally via <c>NOTIFY_API_BASEURL</c>/<c>NOTIFY_API_KEY</c>), so
        ///   the returned "missing" organization ID has no effect beyond that log line.
        ///   </para>
        /// </remarks>
        /// <summary>
        /// Fetches the notification data for an object-driven scenario (MOBB/Berichtenbox, print or
        /// product created), none of which has a real <see cref="NotifyReference"/> to hand to the notify service.
        /// </summary>
        private async Task<NotificationData> GetObjectScenarioNotificationDataAsync(NotifyMethods notificationMethod, Guid notificationId)
        {
            try
            {
                var dummyReference = new NotifyReference
                {
                    Notification = new NotificationEvent { Channel = Channels.Objects }
                };

                var data = new NotifyData(notificationMethod, string.Empty, Guid.Empty, [], dummyReference);

                return await this._notifyService.GetNotificationDataAsync(data, notificationId);
            }
            catch (Exception exception)
            {
                return NotificationData.Failure(exception.Message);
            }
        }
        #endregion
    }
}