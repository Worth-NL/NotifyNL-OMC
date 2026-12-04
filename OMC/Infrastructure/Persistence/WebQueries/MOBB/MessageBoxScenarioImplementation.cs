using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Common.Constants;
using Common.Extensions;
using Common.Settings.Configuration;
using Common.Settings.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Notify.Models;
using WebQueries.BRP;
using WebQueries.BRP.Models;
using WebQueries.DataQuerying.Adapter.Interfaces;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataQuerying.Proxy.Interfaces;
using WebQueries.DataSending.Clients.Factories.Interfaces;
using WebQueries.DataSending.Clients.Interfaces;
using WebQueries.DataSending.Models.Reponses;
using WebQueries.Exceptions;
using WebQueries.MOBB.Interfaces;
using WebQueries.MOBB.Models;
using WebQueries.Register.Interfaces;
using WebQueries.Tracing;
using ZgwModels.Enums;
using ZgwModels.Extensions;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.OpenKlant;
using ZgwModels.Mapping.Models.POCOs.OpenVtb;
using ZgwModels.Mapping.Models.POCOs.OpenZaak.Documents;
using ZgwModels.Serialization.Interfaces;

namespace WebQueries.MOBB
{
    /// <summary>
    /// Handles the "Message" scenario: fetches a message from OpenVTB,
    /// validates it, and forwards it to the MOBB / Notify API.
    /// </summary>
    public class MessageBoxScenarioImplementation : IMessageBoxScenario
    {
        private const int MaxAttachments = 2;

        /// <summary>
        /// How the response of a step that was sent before starts; see <see cref="CheckNotAlreadySentAsync"/>.
        /// </summary>
        private const string AlreadySentPrefix = "Already sent:";

        /// <summary>
        /// The only Open VTB Berichten CloudEvent type that should trigger processing. Confirmed against
        /// https://github.com/maykinmedia/open-vtb/blob/main/docs/installation/cloud_events.rst: Berichten
        /// currently emits only two types, "bericht-geregistreerd" (fired on POST, before the message is
        /// necessarily available for consumption - e.g. a future publicatiedatum) and "bericht-gepubliceerd"
        /// (fired once the message is actually active). Any type other than "bericht-gepubliceerd" - including
        /// "bericht-geregistreerd" and any type Open VTB might add in the future (Taken already has 6 event
        /// types, so Berichten growing beyond 2 is plausible) - is treated as a safe no-op rather than
        /// processed, so an unrecognized future type degrades gracefully instead of being silently mishandled.
        /// </summary>
        private const string BerichtGepubliceerdType = "nl.overheid.berichten.bericht-gepubliceerd";

        private readonly IDataQueryService<NotificationEvent> _dataQuery;
        private readonly IHttpClientFactory<INotifyClient, string> _notifyClientFactory;
        private readonly ISerializationService _serializer;
        private readonly OmcConfiguration _configuration;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<MessageBoxScenarioImplementation> _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="MessageBoxScenarioImplementation"/> class.
        /// </summary>
        /// <param name="dataQuery">Resolves an <see cref="IQueryContext"/> for fetching Berichten/party/document data.</param>
        /// <param name="notifyClientFactory">Resolves an <see cref="INotifyClient"/> per send, keyed by message UUID.</param>
        /// <param name="serializer">(De)serializes the reference payload round-tripped through Notify NL.</param>
        /// <param name="configuration">The application configuration (whitelist, endpoints, template IDs).</param>
        /// <param name="serviceProvider">
        ///   Used to lazily resolve <see cref="BrpClient"/> only when the letter fallback is actually reached,
        ///   since BRP integration is optional and its constructor throws if not configured for this environment.
        /// </param>
        /// <param name="logger">The logger for this scenario.</param>
        public MessageBoxScenarioImplementation(
            IDataQueryService<NotificationEvent> dataQuery,
            IHttpClientFactory<INotifyClient, string> notifyClientFactory,
            ISerializationService serializer,
            OmcConfiguration configuration,
            IServiceProvider serviceProvider,
            ILogger<MessageBoxScenarioImplementation> logger)
        {
            _dataQuery = dataQuery;
            _notifyClientFactory = notifyClientFactory;
            _serializer = serializer;
            _configuration = configuration;
            _serviceProvider = serviceProvider;
            _logger = logger;
        }

        /// <summary>
        /// Processes a CloudEvent by extracting the message UUID from the 'subject' field,
        /// fetching the full message from OpenVTB, validating it, and forwarding it to the MOBB API.
        /// </summary>
        /// <param name="cloudEvent">The full CloudEvent as a JsonElement.</param>
        /// <returns>An HTTP response wrapper indicating success or failure.</returns>
        /// <exception cref="ProcessingAbortedException">"Open VTB" is not configured.</exception>
        public async Task<HttpRequestResponse> ProcessCloudEventAsync(JsonElement cloudEvent)
        {
            ValidateOpenVtbIsConfigured();

            // Step 0: Only "bericht-gepubliceerd" means the message is actually active and ready to be
            // forwarded. Everything else (including "bericht-geregistreerd" and any not-yet-existing future
            // type) is intentionally ignored here - see the BerichtGepubliceerdType doc comment.
            string cloudEventType = cloudEvent.TryGetProperty("type", out JsonElement typeElement)
                ? typeElement.GetString() ?? string.Empty
                : string.Empty;

            if (!string.Equals(cloudEventType, BerichtGepubliceerdType, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation(
                    "MOBB CloudEvent type '{CloudEventType}' does not require action (only '{ExpectedType}' does); skipping.",
                    cloudEventType, BerichtGepubliceerdType);
                TraceContext.Emit("vtbcloudeventtype", "abort", $"CloudEvent type '{cloudEventType}' does not require action");
                return HttpRequestResponse.Success($"CloudEvent type '{cloudEventType}' does not require action.");
            }
            TraceContext.Emit("vtbcloudeventtype", "ok", cloudEventType);

            // Step 1: Extract the UUID from the CloudEvent 'subject' field
            if (!cloudEvent.TryGetProperty("subject", out JsonElement subjectElement))
            {
                TraceContext.Emit("vtbberichtid", "fail", "CloudEvent has no subject");
                return HttpRequestResponse.Failure("CloudEvent missing 'subject' property.");
            }

            string? subject = subjectElement.GetString();
            if (string.IsNullOrEmpty(subject) || !Guid.TryParse(subject, out Guid messageUuid))
            {
                _logger.LogWarning("MOBB CloudEvent had a missing/invalid 'subject' (expected a message UUID).");
                TraceContext.Emit("vtbberichtid", "fail", "subject is not a bericht UUID");
                return HttpRequestResponse.Failure($"Invalid UUID in 'subject': '{subject}'");
            }
            TraceContext.Emit("vtbberichtid", "ok", $"bericht {messageUuid}");

            _logger.LogInformation("Message {MessageId}: processing MOBB CloudEvent.", messageUuid);

            // Step 2: Create a dummy NotificationEvent to get an IQueryContext
            var dummyNotification = new NotificationEvent
            {
                MainObjectUri = new Uri($"http://temp.uri/{messageUuid}")
            };

            // Step 3: Get the query context from the dummy notification
            IQueryContext queryContext = _dataQuery.From(dummyNotification);

            // Step 4: Build the URI for the OpenVTB message endpoint
            string baseUrl = _configuration.ZGW.Endpoint.OpenVtb();
            Uri messageUri = new($"{baseUrl}/berichten/{messageUuid:D}");

            // Step 5: Fetch the VtbMessage using the context
            TraceContext.Emit("vtb", "start", $"Attempting to retrieve bericht {messageUuid}");
            VtbMessage messageData;
            try
            {
                messageData = await queryContext.GetVtbMessageAsync(messageUri);
            }
            catch (Exception exception)
            {
                TraceContext.Emit("vtb", "fail", exception.Message);
                throw;
            }

            TraceContext.Emit("vtb", "ok", $"bericht {messageUuid} retrieved");

            if (string.IsNullOrWhiteSpace(messageData.MessageText))
            {
                _logger.LogWarning("Message {MessageId}: text is empty/missing; dropping (no fallback).", messageUuid);
                TraceContext.Emit("vtbberichttekst", "abort", "bericht has no text");

                // Reported as a (no-op) success, like the non-actionable CloudEvent type above: this is a
                // permanent condition, so a Failure here would surface as HTTP 412 and make Open Notificaties
                // redeliver the same Bericht forever. Only genuinely retryable problems return Failure.
                return HttpRequestResponse.Success("Dropped: message text is empty or missing.");
            }

            TraceContext.Emit("vtbberichttekst", "ok", "bericht has text");

            // Step 5b: Fetch its BerichtType - since Open VTB 0.2.0 the Bericht only links to it, while the
            // Berichtenbox code and eligibility the steps below depend on live there
            if (messageData.MessageTypeUri.IsNullOrDefault())
            {
                _logger.LogWarning("Message {MessageId}: has no berichtType; dropping (no fallback).", messageUuid);
                TraceContext.Emit("vtbberichttype", "abort", "bericht has no berichttype");

                // Permanent condition - see the comment on the empty-text drop above.
                return HttpRequestResponse.Success("Dropped: message has no berichtType.");
            }

            VtbMessageType messageTypeData;
            try
            {
                messageTypeData = await queryContext.GetVtbMessageTypeAsync(messageData.MessageTypeUri);
            }
            catch (Exception exception)
            {
                TraceContext.Emit("vtb", "fail", exception.Message);
                throw;
            }

            // Step 6: Resolve the recipient's BSN and OpenKlant party - needed regardless of MOBB vs. fallback
            string? recipientBsn = ExtractBsnFromUrn(messageData.RecipientUrn);
            if (recipientBsn == null)
            {
                _logger.LogWarning("Message {MessageId}: recipient is not a citizen (no BSN in RecipientUrn); dropping (no fallback).", messageUuid);
                TraceContext.Emit("vtbontvanger", "abort", "recipient is not a citizen (no BSN in the recipient URN)");

                // Permanent condition - see the comment on the empty-text drop above.
                return HttpRequestResponse.Success("Dropped: recipient is not a citizen (BSN not found in RecipientUrn).");
            }

            // requireDigitalAddress: false - unlike classic ZGW scenarios (email/SMS only), MOBB has a postal
            // letter fallback for parties with zero digital addresses on file, so that must not be a hard
            // failure here; the party's identity is still resolved, just with an empty email/phone.
            //
            // createIfMissing: true - OMC's business flow does not guarantee a partij already exists for
            // this citizen, so a missing one is created on the fly rather than dropping the message.
            TraceContext.Emit("vtbontvanger", "ok", "recipient URN carries a BSN");

            TraceContext.Emit("openklant", "start", "Attempting to retrieve klant");
            CommonPartyData partyData;
            try
            {
                partyData = await queryContext.GetPartyDataAsync(caseUri: null, bsnNumber: recipientBsn, requireDigitalAddress: false, createIfMissing: true);
            }
            catch (Exception exception)
            {
                TraceContext.Emit("openklant", "fail", exception.Message);
                throw;
            }
            Guid partyId = partyData.Uri.GetGuid();
            TraceContext.Emit("openklant", "ok", "klant retrieved");

            _logger.LogDebug("Message {MessageId}: resolved recipient BSN (length {BsnLength}) to OpenKlant party {PartyId}.",
                messageUuid, recipientBsn.Length, partyId);

            // Step 7: Whitelist gate - applies regardless of delivery channel
            string? messageType = messageTypeData.MessageBoxType;
            if (string.IsNullOrEmpty(messageType) ||
                !_configuration.ZGW.Whitelist.VtbMessage_Types().IsAllowed(messageType))
            {
                _logger.LogWarning("Message {MessageId}: rejected by whitelist (MessageType '{MessageType}'); dropping (no fallback).",
                    messageUuid, messageType);
                TraceContext.Emit("vtbberichttype", "abort", $"berichttype '{messageType}' is not whitelisted");

                // Permanent condition - see the comment on the empty-text drop above. This mirrors the classic
                // ZGW scenarios, where a whitelist rejection raises AbortedNotifyingException (HTTP 206), not a
                // failure; that exception type lives in the EventsHandler assembly and cannot be used here.
                return HttpRequestResponse.Success($"Dropped: MessageType '{messageType}' not allowed by whitelist.");
            }

            TraceContext.Emit("vtbberichttype", "ok", $"berichttype '{messageType}' is whitelisted");

            // Step 8: MOBB? - if not eligible, fall back to digitale post (email) or a letter
            TraceContext.Emit("mobbgeschiktheid", "ok", messageTypeData.IsInMyGovernmentMessageBox
                ? "bericht is for the Berichtenbox"
                : "not for the Berichtenbox; falling back to digitale post or a letter");
            if (!messageTypeData.IsInMyGovernmentMessageBox)
            {
                _logger.LogInformation("Message {MessageId}: not eligible for MOBB inbox; going straight to digitale-post/letter fallback.", messageUuid);
                return await SendDigitalePostFallbackAsync(cloudEvent, messageUuid, recipientBsn, partyData, partyId, queryContext, messageData, isRedelivered: true, geenBerichtenbox: false);
            }

            // Step 9: The text goes out exactly as Open VTB has it, without anything added (#281)

            // Step 10: Build the reference (compressed & encoded CloudEvent + extras) and check it was not sent before
            //
            // NOTE: Before the attachments: a CloudEvent delivered again after the Bericht went out must not fail, or
            //       register a failed klantcontact, because an attachment was deleted or is unreachable since.
            string reference = await BuildReferenceAsync(cloudEvent, messageUuid, partyId, messageData.MessageTypeUri, mobb: true);

            INotifyClient notifyClient = _notifyClientFactory.GetHttpClient(messageUuid.ToString());

            if (await CheckNotAlreadySentAsync(notifyClient, reference, NotifyMethods.Mobb, messageUuid, "berichtenbox") is { } alreadyHandled)
            {
                return alreadyHandled;
            }

            // Step 11: Fetch attachments (maximum 2) as SingularInformationObject
            //
            // NOTE: A Bericht never goes out without its attachments (#271). One that may pass throws, so Open
            //       Notificaties delivers the CloudEvent again; one that a retry will not bring back registers a
            //       failed klantcontact naming the attachment and the reason, for an employee to pick up manually.
            List<SingularInformationObject> documents;
            try
            {
                documents = await FetchAttachmentsWithTraceAsync(queryContext, messageData.Attachments, requireFilename: true);
            }
            catch (AttachmentUnavailableException exception) when (exception.IsPermanent)
            {
                return await RegisterNotSentAsync(messageUuid, partyId, messageData, NotifyMethods.Mobb, wasGefaaldeNotificatie: false, exception);
            }

            // Step 12: Build the request payload for NotifyNL/MOBB
            var notifyAttachments = documents
                .Select(document => new Attachment { file = document.Content, filename = document.Filename })
                .ToList();

            // 0 to 2 attachments are allowed - a Bericht without any proceeds normally, matching the underlying
            // GovukNotify client's own (now-relaxed) validation.
            _logger.LogDebug("Message {MessageId}: {Count} attachment(s) collected.", messageUuid, notifyAttachments.Count);

            // Step 13: Send via the MessageBox proxy
            NotifySendResponse sendResponse = await notifyClient.SendMessageBoxNotificationAsync(
                recipientBsn,
                messageData.MessageText,
                messageType,
                messageData.Subject,
                notifyAttachments,
                reference);

            if (sendResponse.IsFailure)
            {
                // Notify NL did not accept the send, so nothing is queued there and nothing reached Logius: this says
                // nothing about the citizen's Berichtenbox, which is only known later, from the delivery-receipt
                // callback. Like every other scenario (BaseScenario), a Failure lets Open Notificaties deliver the
                // CloudEvent again (#243); the check against sending twice (#247) keeps that safe.
                TraceContext.Emit("berichtenbox", "fail", $"not accepted by Notify NL; NotificatieAPI delivers again: {sendResponse.Error}");
                _logger.LogWarning(
                    "Message {MessageId}: MOBB send not accepted by Notify NL ({Error}); returning a failure so Open Notificaties delivers the CloudEvent again.",
                    messageUuid, sendResponse.Error);
                return HttpRequestResponse.Failure($"MOBB send not accepted by Notify NL: {sendResponse.Error}");
            }

            _logger.LogInformation("Message {MessageId}: MOBB send accepted by Notify NL; awaiting delivery-receipt callback.", messageUuid);
            TraceContext.Emit("berichtenbox", "ok", "accepted by Notify NL");

            return HttpRequestResponse.Sent(
                $"Message forwarded to MOBB. UUID: {messageUuid}, Documents: {notifyAttachments.Count}");
        }

        /// <summary>
        /// Digitale post fallback for when a message is not (or no longer) eligible for MOBB delivery:
        /// sends an email notification if the recipient has a usable email address, otherwise falls
        /// back to a letter.
        /// </summary>
        /// <param name="cloudEvent">The CloudEvent; only its metadata goes into the reference, never its "data".</param>
        /// <param name="messageUuid">The UUID of the VTB message (Bericht).</param>
        /// <param name="recipientBsn">The recipient's BSN, for the BRP address of a letter.</param>
        /// <param name="partyData">The recipient's OpenKlant party, with the e-mail address to send to.</param>
        /// <param name="partyId">The resolved OpenKlant party GUID.</param>
        /// <param name="queryContext">The query context, for the Bericht's attachments on a letter.</param>
        /// <param name="messageData">The Bericht itself.</param>
        /// <param name="isRedelivered">
        ///   Whether a failure returned from here makes the trigger come again: <see langword="true"/> on the CloudEvent
        ///   path (Open Notificaties delivers again), <see langword="false"/> on the delivery-receipt path, where a
        ///   failed fallback does not fail the callback. Decides what happens when Notify NL does not accept the
        ///   e-mail (#243): fail and be delivered again, or go on to the letter rather than send nothing.
        /// </param>
        /// <param name="geenBerichtenbox">
        ///   Whether Logius refused the Berichtenbox because the citizen has none or no subscription; see
        ///   <see cref="MessageBoxNotifyReference.GeenBerichtenbox"/>.
        /// </param>
        private async Task<HttpRequestResponse> SendDigitalePostFallbackAsync(
            JsonElement cloudEvent, Guid messageUuid, string recipientBsn, CommonPartyData partyData, Guid partyId,
            IQueryContext queryContext, VtbMessage messageData, bool isRedelivered, bool geenBerichtenbox)
        {
            Guid emailTemplateId = _configuration.Notify.TemplateId.Email.MessageBox();
            if (emailTemplateId == Guid.Empty)
            {
                // No e-mail template configured: this gemeente does not use the e-mail step. Skipped like "no
                // e-mail address" - straight to the letter, and no (failed) contactmoment for the e-mail step.
                _logger.LogWarning(
                    "Message {MessageId}: e-mail step skipped, NOTIFY_TEMPLATEID_EMAIL_MESSAGEBOX is not set; going straight to letter fallback.",
                    messageUuid);
                TraceContext.Emit("notify-email", "abort", "e-mail step skipped: no e-mail template configured; falling back to a letter");
                return await SendLetterFallbackAsync(cloudEvent, messageUuid, partyId, recipientBsn, messageData, queryContext, wasGefaaldeNotificatie: false, isRedelivered, geenBerichtenbox);
            }

            if (string.IsNullOrEmpty(partyData.EmailAddress))
            {
                // BPMN: the digitale-post eligibility gateway ("Nee, geen digitale post") -> straight to letter. Nothing
                // was attempted, so no klantcontact for the e-mail step; but the gemeente does send e-mails, so the
                // letter asks the citizen to add an e-mail address (#283).
                _logger.LogInformation("Message {MessageId}: no email address on file; going straight to letter fallback.", messageUuid);
                TraceContext.Emit("mobbemailadres", "abort", "no e-mail address on file; falling back to a letter");
                return await SendLetterFallbackAsync(
                    cloudEvent, messageUuid, partyId, recipientBsn, messageData, queryContext, wasGefaaldeNotificatie: false, isRedelivered,
                    geenBerichtenbox, askForEmailAddress: true);
            }

            TraceContext.Emit("mobbemailadres", "ok", "e-mail address on file");

            Dictionary<string, object> personalization = new()
            {
                ["klant.voornaam"] = partyData.Name,
                ["klant.voorvoegselAchternaam"] = partyData.SurnamePrefix,
                ["klant.achternaam"] = partyData.Surname,

                // Like the letter: the template may tell the citizen to turn on the Berichtenbox; a template that does
                // not use it is fine, as Notify NL ignores personalisation it does not need
                ["wasMOBB"] = geenBerichtenbox
            };

            string reference = await BuildReferenceAsync(cloudEvent, messageUuid, partyId, messageData.MessageTypeUri, mobb: false, geenBerichtenbox: geenBerichtenbox);

            INotifyClient notifyClient = _notifyClientFactory.GetHttpClient(messageUuid.ToString());

            if (await CheckNotAlreadySentAsync(notifyClient, reference, NotifyMethods.Email, messageUuid, "notify-email") is { } alreadyHandled)
            {
                return alreadyHandled;
            }

            NotifySendResponse sendResponse;
            try
            {
                sendResponse = await notifyClient.SendEmailAsync(
                    partyData.EmailAddress,
                    emailTemplateId.ToString(),
                    personalization,
                    reference);
            }
            catch (Exception exception)
            {
                // Notify NL could not be reached at all (no connection, a timeout): not accepted either, so handled
                // the same way rather than ending the fallback chain without a letter (#283)
                _logger.LogWarning(exception, "Message {MessageId}: digitale-post (email) send could not reach Notify NL.", messageUuid);
                sendResponse = NotifySendResponse.Failure(exception.Message);
            }

            if (sendResponse.IsInvalidEmailAddress)
            {
                // The citizen's e-mail address is wrong, and trying again will not change that: like an e-mail that
                // bounced, a failed klantcontact, and the letter asks the citizen to correct the address (#283)
                TraceContext.Emit("notify-email", "fail", "e-mail address refused by Notify NL as invalid; falling back to a letter");
                _logger.LogWarning(
                    "Message {MessageId}: digitale-post (email) refused by Notify NL, the e-mail address is invalid; falling back to letter.",
                    messageUuid);
                return await SendLetterAndRegisterFailedEmailAsync(
                    cloudEvent, messageUuid, partyId, recipientBsn, messageData, queryContext, isRedelivered, geenBerichtenbox,
                    askForEmailAddress: true, UxMessages.Reasons.InvalidEmailAddress, "e-mail address is invalid");
            }

            if (sendResponse.IsFailure && isRedelivered)
            {
                // Notify NL did not accept the e-mail: a technical problem, not a failed delivery. Delivered again by
                // Open Notificaties rather than costing the citizen a paper letter (#243).
                TraceContext.Emit("notify-email", "fail", $"not accepted by Notify NL; NotificatieAPI delivers again: {sendResponse.Error}");
                _logger.LogWarning(
                    "Message {MessageId}: digitale-post (email) send not accepted by Notify NL ({Error}); returning a failure so Open Notificaties delivers the CloudEvent again.",
                    messageUuid, sendResponse.Error);
                return HttpRequestResponse.Failure($"Digitale post (email) send not accepted by Notify NL: {sendResponse.Error}");
            }

            if (sendResponse.IsFailure &&
                await notifyClient.FindNotificationByReferenceAsync(reference, NotifyMethods.Email) is { IsSuccess: true, Exists: true } recheck)
            {
                // Delivery-receipt path: a timeout or a 5xx does not mean Notify NL did not take the e-mail, and it may
                // have sent it anyway. Then its own delivery receipt drives the rest, and no letter goes out as well.
                // When this check fails too, Notify NL is down and the letter below most likely fails with it (#283).
                _logger.LogInformation(
                    "Message {MessageId}: digitale-post (email) send failed ({Error}), but Notify NL has it as notification {NotificationId}; awaiting its delivery receipt.",
                    messageUuid, sendResponse.Error, recheck.NotificationId);
                TraceContext.Emit("notify-email", "ok", $"send failed, but Notify NL has it as notification {recheck.NotificationId}");

                return HttpRequestResponse.Sent("Digitale post (email) notification sent.");
            }

            if (sendResponse.IsFailure)
            {
                // Delivery-receipt path: nothing delivers this again, so the letter rather than nothing at all. Not
                // as a failed notificatie: the e-mail was never sent, so the letter must not say it failed. The
                // citizen and the gemeente did want the e-mail, so a failed klantcontact says it was not sent (#283).
                TraceContext.Emit("notify-email", "fail", $"not accepted by Notify NL, falling back to a letter: {sendResponse.Error}");
                _logger.LogWarning(
                    "Message {MessageId}: digitale-post (email) send not accepted by Notify NL ({Error}); falling back to letter, as nothing delivers this again.",
                    messageUuid, sendResponse.Error);
                return await SendLetterAndRegisterFailedEmailAsync(
                    cloudEvent, messageUuid, partyId, recipientBsn, messageData, queryContext, isRedelivered, geenBerichtenbox,
                    askForEmailAddress: false, UxMessages.Reasons.NotSent, $"not accepted by Notify NL: {sendResponse.Error}");
            }

            _logger.LogInformation("Message {MessageId}: digitale-post (email) send accepted by Notify NL; awaiting delivery-receipt callback.", messageUuid);
            TraceContext.Emit("notify-email", "ok", "digitale post accepted by Notify NL");

            return HttpRequestResponse.Sent("Digitale post (email) notification sent.");
        }

        /// <summary>
        /// Letter fallback for when the recipient has no usable email address. The postal address is
        /// sourced from BRP (Basisregistratie Personen) rather than OpenKlant - BRP is the intended
        /// single source of truth for postal addresses used in letters (unlike the older, name-only
        /// BRP enrichment described in docs/integraties/brp-haalcentraal.md, which predates this use
        /// case and is stale with respect to it).
        /// </summary>
        /// <remarks>
        /// Sends via the template-based <see cref="INotifyClient.SendLetterAsync"/> (same mechanism the
        /// classic ZGW scenarios already use), with the original Bericht's own attachments (if any)
        /// carried over. This is a deliberate trade-off vs. a precompiled-PDF send: Notify NL renders the
        /// letter server-side from <see cref="GetLetterPersonalization"/>'s placeholders rather than from
        /// a PDF OMC builds itself, so no OMC-side PDF generation is needed - but the letter's layout is
        /// whatever the <c>MessageBoxLetter</c> template defines, not a copy of the Bericht's own formatting.
        /// <para>
        /// NOTE (flagged, not resolved): docs/api-documentatie/notify-nl-api-documentatie-rest.md's "Brief
        /// versturen" section is marked "(toekomstig)" with an explicit caveat that letter sending is not
        /// yet supported in the Netherlands. That doc predates the <c>POST v2/notifications/letter</c>
        /// schema this method was built against, so it may simply be stale - but if it is still accurate,
        /// a real send here will fail at the Notify NL API itself (surfaced as a normal
        /// <see cref="NotifySendResponse.IsFailure"/>, not a crash). Worth confirming with NotifyNL/the
        /// team before relying on this in production.
        /// </para>
        /// </remarks>
        /// <param name="cloudEvent">The CloudEvent; only its metadata goes into the reference, never its "data".</param>
        /// <param name="messageUuid">The UUID of the VTB message (Bericht).</param>
        /// <param name="partyId">The resolved OpenKlant party GUID.</param>
        /// <param name="recipientBsn">The recipient's BSN, for the BRP address of the letter.</param>
        /// <param name="messageData">The Bericht itself.</param>
        /// <param name="queryContext">The query context, for the Bericht's attachments.</param>
        /// <param name="wasGefaaldeNotificatie">Whether a failed e-mail came before this letter.</param>
        /// <param name="isRedelivered">
        ///   Whether a failure returned from here makes the trigger come again; see <see cref="SendDigitalePostFallbackAsync"/>.
        /// </param>
        /// <param name="geenBerichtenbox">
        ///   Whether Logius refused the Berichtenbox because the citizen has none or no subscription; see
        ///   <see cref="MessageBoxNotifyReference.GeenBerichtenbox"/>.
        /// </param>
        /// <param name="askForEmailAddress">
        ///   Whether the letter asks the citizen to add or correct an e-mail address, because the e-mail step had none
        ///   or an invalid one (#283). Only in the personalisation, like <paramref name="wasGefaaldeNotificatie"/>; never
        ///   in the reference, so the letter's reference does not change.
        /// </param>
        private async Task<HttpRequestResponse> SendLetterFallbackAsync(
            JsonElement cloudEvent, Guid messageUuid, Guid partyId, string recipientBsn,
            VtbMessage messageData, IQueryContext queryContext, bool wasGefaaldeNotificatie, bool isRedelivered,
            bool geenBerichtenbox, bool askForEmailAddress = false)
        {
            _logger.LogInformation("Message {MessageId}: attempting letter fallback (was notificatie failed: {WasGefaaldeNotificatie}).",
                messageUuid, wasGefaaldeNotificatie);

            // A gemeente that switched the oplegbrief off gets the attachment itself as the letter (#273), never the
            // template letter below - also not for a Bericht without attachments, which then is not sent at all.
            if (ConfigExtensions.IsMessageBoxLetterWithoutCoverLetterEnabled())
            {
                return await SendLetterWithoutCoverLetterAsync(
                    cloudEvent, messageUuid, partyId, messageData, queryContext, wasGefaaldeNotificatie, isRedelivered,
                    geenBerichtenbox);
            }

            Adressering? adressering;

            TraceContext.Emit("brp", "start", "Attempting to retrieve the address for the letter");
            if (ConfigExtensions.IsBrpTestAddressEnabled() && ConfigExtensions.IsProductionEnvironment())
            {
                // Hard stop, also here: het OMC does not start like this, but a letter in production must never go to
                // the test address, whatever changed after startup.
                _logger.LogError(
                    "Message {MessageId}: {Variable} is switched on in production; refusing to send the letter to the test address.",
                    messageUuid, ConfigExtensions.BrpUseTestAddress);
                TraceContext.Emit("brp", "fail", $"{ConfigExtensions.BrpUseTestAddress} is switched on in production; letter not sent");
                return HttpRequestResponse.Failure(
                    $"{ConfigExtensions.BrpUseTestAddress} is switched on in production; the letter is not sent to the test address.");
            }

            if (ConfigExtensions.IsBrpTestAddressEnabled())
            {
                // Test environments without a BRP connection: BRP is not called, the letter goes to Worth Systems.
                _logger.LogWarning(
                    "Message {MessageId}: {Variable} is switched on; BRP is not called and the letter goes to the Worth Systems test address.",
                    messageUuid, ConfigExtensions.BrpUseTestAddress);
                TraceContext.Emit("brp", "ok", $"test address used ({ConfigExtensions.BrpUseTestAddress}); BRP not called");
                adressering = BrpTestAddress.Value;
            }
            else
            {
                try
                {
                    // Resolved lazily: BrpClient's constructor throws if BRP isn't configured for this
                    // environment (BRP integration is documented as optional), so this must not become a
                    // hard dependency of every MessageBox notification - only of the letter fallback.
                    BrpClient brpClient = _serviceProvider.GetRequiredService<BrpClient>();
                    string brpResponse = await brpClient.QueryPersonAsync(recipientBsn);

                    PersonenQueryResponse result = _serializer.Deserialize<PersonenQueryResponse>(brpResponse);
                    adressering = result.Personen is { Count: > 0 } personen ? personen[0].Adressering : null;
                    TraceContext.Emit("brp", "ok", "person retrieved");
                }
                catch (Exception exception)
                {
                    _logger.LogError(exception, "Message {MessageId}: BRP lookup for the letter fallback failed.", messageUuid);
                    TraceContext.Emit("brp", "fail", exception.Message);
                    return HttpRequestResponse.Failure(
                        $"Could not retrieve address data from BRP for the letter fallback: {exception.Message}");
                }
            }

            // NOTE: Never include actual BRP field values (name, address lines, etc.) in a returned
            // message - BRP data must only ever be processed in memory, never logged or stored, and
            // this result can end up in logs further up the call chain.
            if (adressering is not { Adresregel1: not (null or "") })
            {
                _logger.LogWarning("Message {MessageId}: BRP returned no usable address; cannot send a letter.", messageUuid);
                TraceContext.Emit("brpadres", "fail", "no usable address; no channel left");
                return HttpRequestResponse.Failure("BRP returned no usable address for this recipient; cannot send a letter.");
            }

            // The address itself is never traced - BRP data stays in memory only.
            TraceContext.Emit("brpadres", "ok", "usable address");

            // NOTE: Before the attachments, as for the Berichtenbox: a letter that already went out is not failed, or
            //       registered as not sent, because an attachment was deleted or is unreachable since.
            string reference = await BuildReferenceAsync(
                cloudEvent, messageUuid, partyId, messageData.MessageTypeUri, mobb: false, wasGefaaldeNotificatie, geenBerichtenbox);

            INotifyClient notifyClient = _notifyClientFactory.GetHttpClient(messageUuid.ToString());

            if (await CheckNotAlreadySentAsync(notifyClient, reference, NotifyMethods.Letter, messageUuid, "notify-post") is { } alreadyHandled)
            {
                return alreadyHandled;
            }

            // Reuse the same attachment-fetching helper the MOBB send path uses (Step 10); a letter can
            // carry the same base64 file content, just without the {file, filename} shape MOBB uses.
            //
            // NOTE: A letter never goes out without its attachments (#271). Every failure throws: on the CloudEvent
            //       path one that may pass is delivered again by Open Notificaties, and on the delivery-receipt path
            //       the klantcontact of the failed delivery names the attachment and the reason. Only a permanent one
            //       on the CloudEvent path is handled here, as nothing else would register it.
            List<SingularInformationObject> documents;
            try
            {
                documents = await FetchAttachmentsWithTraceAsync(queryContext, messageData.Attachments, requireFilename: false);
            }
            catch (AttachmentUnavailableException exception) when (isRedelivered && exception.IsPermanent)
            {
                return await RegisterNotSentAsync(messageUuid, partyId, messageData, NotifyMethods.Letter, wasGefaaldeNotificatie, exception);
            }
            List<string> attachmentContents = documents
                .Select(document => document.Content!)
                .ToList();

            Dictionary<string, object> personalization = GetLetterPersonalization(
                adressering.Value, messageData, wasGefaaldeNotificatie || askForEmailAddress, geenBerichtenbox);

            NotifySendResponse sendResponse = await notifyClient.SendLetterAsync(
                _configuration.Notify.TemplateId.MessageBoxLetter().ToString(),
                personalization,
                reference,
                attachmentContents.Count > 0 ? attachmentContents : null);

            if (sendResponse.IsFailure)
            {
                // BPMN: the letter/print delivery-outcome gateway ("Gelukt?") -> "Nee - Alleen technische
                // issues" -> only a failed contactmoment is created (handled by the caller); no further
                // fallback channel exists.
                _logger.LogWarning(
                    "Message {MessageId}: letter send REJECTED synchronously ({Error}); no further fallback channel exists for this Bericht.",
                    messageUuid, sendResponse.Error);
                TraceContext.Emit("notify-post", "fail", $"rejected by Notify NL, no fallback left: {sendResponse.Error}");
                return HttpRequestResponse.Failure($"Letter send rejected: {sendResponse.Error}");
            }

            _logger.LogInformation("Message {MessageId}: letter send accepted by Notify NL; awaiting delivery-receipt callback.", messageUuid);
            TraceContext.Emit("notify-post", "ok", "letter accepted by Notify NL");

            return HttpRequestResponse.Sent($"Letter notification sent. Attachments: {attachmentContents.Count}");
        }

        /// <summary>
        /// Letter fallback without an oplegbrief (#273): the Bericht's attachment is the letter itself, sent as a
        /// precompiled letter instead of through the <c>MessageBoxLetter</c> template.
        /// </summary>
        /// <remarks>
        ///   Only with <see cref="ConfigExtensions.MessageBoxLetterWithoutCoverLetter"/> switched on. With two attachments,
        ///   both PDFs are sent and "Notify NL" merges them into one letter, in the Bericht's order, so the address window
        ///   is read from the first attachment.
        ///   <para>
        ///     A Bericht without attachments has nothing to print as the letter, and the gemeente chose not to send the
        ///     template letter. So no letter is sent: like an attachment that cannot be used, a failed klantcontact says
        ///     why, for manual follow-up.
        ///   </para>
        ///   <para>
        ///     BRP is not called: a precompiled letter has no separate address, "Notify NL" reads it from the address
        ///     window of the PDF. So het OMC cannot guarantee the letter reaches the right address; a PDF without a
        ///     readable address comes back from "Notify NL" as "validation-failed", which becomes a failed klantcontact
        ///     through the delivery receipt.
        ///   </para>
        ///   <para>
        ///     Everything else is as for the template letter: never without its attachments, the check against sending
        ///     twice, and the klantcontact from the delivery receipt.
        ///   </para>
        /// </remarks>
        private async Task<HttpRequestResponse> SendLetterWithoutCoverLetterAsync(
            JsonElement cloudEvent, Guid messageUuid, Guid partyId, VtbMessage messageData, IQueryContext queryContext,
            bool wasGefaaldeNotificatie, bool isRedelivered, bool geenBerichtenbox)
        {
            _logger.LogInformation(
                "Message {MessageId}: {Variable} is switched on; sending the attachment as the letter, without an oplegbrief and without calling BRP.",
                messageUuid, ConfigExtensions.MessageBoxLetterWithoutCoverLetter);
            if (messageData.Attachments is not { Length: > 0 })
            {
                const string reason = "the Bericht has no attachment to send as the letter without an oplegbrief";

                // Delivery-receipt path: nothing delivers this again, so the klantcontact of the failed delivery says why
                if (!isRedelivered)
                {
                    throw new LetterNotSentException($"Letter not sent: {reason}.", UxMessages.Mobb.LetterNotSentNoAttachment);
                }

                return await RegisterFailedKlantcontactAsync(
                    messageUuid, partyId, messageData, NotifyMethods.Letter, wasGefaaldeNotificatie,
                    UxMessages.Mobb.LetterNotSentNoAttachment, $"letter not sent: {reason}");
            }

            TraceContext.Emit("brp", "ok", $"not called ({ConfigExtensions.MessageBoxLetterWithoutCoverLetter}): the address comes from the PDF");

            // NOTE: Checked before the attachments, like the template letter - see SendLetterFallbackAsync
            string reference = await BuildReferenceAsync(
                cloudEvent, messageUuid, partyId, messageData.MessageTypeUri, mobb: false, wasGefaaldeNotificatie, geenBerichtenbox);

            INotifyClient notifyClient = _notifyClientFactory.GetHttpClient(messageUuid.ToString());

            if (await CheckNotAlreadySentAsync(notifyClient, reference, NotifyMethods.Letter, messageUuid, "notify-post") is { } alreadyHandled)
            {
                return alreadyHandled;
            }

            // NOTE: Never without its attachments (#271): handled like the template letter - see SendLetterFallbackAsync
            List<SingularInformationObject> documents;
            try
            {
                documents = await FetchAttachmentsWithTraceAsync(queryContext, messageData.Attachments, requireFilename: false);
            }
            catch (AttachmentUnavailableException exception) when (isRedelivered && exception.IsPermanent)
            {
                return await RegisterNotSentAsync(messageUuid, partyId, messageData, NotifyMethods.Letter, wasGefaaldeNotificatie, exception);
            }

            // The Documenten API hands back Base64; the precompiled letter takes the raw bytes, like the printstraat
            List<byte[]> pdfContents = documents
                .Select(document => Convert.FromBase64String(document.Content!))
                .ToList();

            NotifySendResponse sendResponse = await notifyClient.SendPrecompiledLetterAsync(reference, pdfContents);

            if (sendResponse.IsFailure)
            {
                // Same as the template letter: the last channel, so no further fallback
                _logger.LogWarning(
                    "Message {MessageId}: letter without oplegbrief REJECTED synchronously ({Error}); no further fallback channel exists for this Bericht.",
                    messageUuid, sendResponse.Error);
                TraceContext.Emit("notify-post", "fail", $"rejected by Notify NL, no fallback left: {sendResponse.Error}");
                return HttpRequestResponse.Failure($"Letter without oplegbrief rejected: {sendResponse.Error}");
            }

            _logger.LogInformation("Message {MessageId}: letter without oplegbrief accepted by Notify NL; awaiting delivery-receipt callback.", messageUuid);
            TraceContext.Emit("notify-post", "ok", "letter without oplegbrief accepted by Notify NL");

            return HttpRequestResponse.Sent(
                $"Letter without oplegbrief sent as a precompiled letter. Attachments: {documents.Count}");
        }

        /// <summary>
        /// The letter after an e-mail that "Notify NL" did not accept, and the failed klantcontact of that e-mail (#283).
        /// </summary>
        /// <remarks>
        ///   The citizen wanted the e-mail and the gemeente wanted to send it, so the e-mail that did not go out is
        ///   registered, with the reason. Registered after the letter, so "verdereActieOndernomen" says whether the
        ///   letter took over; and only once the outcome is final: on the CloudEvent path a letter that fails is
        ///   delivered again by Open Notificaties, and the registration waits for that. Registered once, under
        ///   <see cref="MessageBoxNotifyReference.NotSentNotificationId"/>.
        ///   <para>
        ///     On the CloudEvent path a failed registration fails the whole, so Open Notificaties delivers it again; the
        ///     letter is then found as sent before. On the delivery-receipt path nothing delivers it again, so it is
        ///     logged and the letter's outcome returned.
        ///   </para>
        /// </remarks>
        /// <param name="cloudEvent">The CloudEvent; only its metadata goes into the reference, never its "data".</param>
        /// <param name="messageUuid">The UUID of the VTB message (Bericht).</param>
        /// <param name="partyId">The resolved OpenKlant party GUID.</param>
        /// <param name="recipientBsn">The recipient's BSN, for the BRP address of the letter.</param>
        /// <param name="messageData">The Bericht itself.</param>
        /// <param name="queryContext">The query context, for the Bericht's attachments.</param>
        /// <param name="isRedelivered">
        ///   Whether a failure returned from here makes the trigger come again; see <see cref="SendDigitalePostFallbackAsync"/>.
        /// </param>
        /// <param name="geenBerichtenbox">
        ///   Whether Logius refused the Berichtenbox because the citizen has none or no subscription; see
        ///   <see cref="MessageBoxNotifyReference.GeenBerichtenbox"/>.
        /// </param>
        /// <param name="askForEmailAddress">Whether the letter asks the citizen to correct their e-mail address.</param>
        /// <param name="reason">Why the e-mail was not sent, for the klantcontact: one of <see cref="UxMessages.Reasons"/>.</param>
        /// <param name="description">Why the e-mail was not sent, for the logs, the trace and the response.</param>
        private async Task<HttpRequestResponse> SendLetterAndRegisterFailedEmailAsync(
            JsonElement cloudEvent, Guid messageUuid, Guid partyId, string recipientBsn, VtbMessage messageData,
            IQueryContext queryContext, bool isRedelivered, bool geenBerichtenbox, bool askForEmailAddress, string reason,
            string description)
        {
            string body = $"{UxMessages.Email.FailureBody}\n\nReden: {reason}";
            description = $"digitale-post (email) not sent: {description}";

            HttpRequestResponse letter;
            try
            {
                letter = await SendLetterFallbackAsync(
                    cloudEvent, messageUuid, partyId, recipientBsn, messageData, queryContext, wasGefaaldeNotificatie: false,
                    isRedelivered, geenBerichtenbox, askForEmailAddress);
            }
            catch (Exception) when (!isRedelivered)
            {
                // The letter did not go out either, and nothing delivers this again: the e-mail's klantcontact for
                // manual follow-up, and the letter's own failure goes on as before
                await RegisterFailedKlantcontactAsync(
                    messageUuid, partyId, messageData, NotifyMethods.Email, wasGefaaldeNotificatie: false, body, description);
                throw;
            }

            if (letter.IsFailure && isRedelivered)
            {
                // Delivered again by Open Notificaties: registered then, once the letter's outcome is known
                return letter;
            }

            // A letter that is not sent but registered as such (e.g. an attachment that cannot be used) succeeds too
            bool letterWentOut = letter.IsSent || (letter.IsSuccess && letter.JsonResponse.StartsWith(AlreadySentPrefix));

            HttpRequestResponse registration = await RegisterFailedKlantcontactAsync(
                messageUuid, partyId, messageData, NotifyMethods.Email, wasGefaaldeNotificatie: false, body, description,
                furtherActionTaken: letterWentOut);

            if (registration.IsSuccess)
            {
                return letter;
            }

            if (isRedelivered)
            {
                return registration;
            }

            _logger.LogError("Message {MessageId}: {Registration}", messageUuid, registration.JsonResponse);
            return letter;
        }

        /// <summary>
        /// Registers a failed klantcontact for a Bericht that is not placed in the Berichtenbox or sent as a letter,
        /// because one of its attachments cannot be used and trying again will not change that (#271).
        /// </summary>
        /// <remarks>
        ///   A Bericht never goes out without its attachments. With "verdereActieOndernomen" false and the attachment
        ///   and the reason in the body, an employee can pick it up manually.
        ///   <para>
        ///     Success once registered, so Open Notificaties does not deliver the CloudEvent again for nothing. A
        ///     failed registration returns a failure, so it does deliver again and the registration is retried.
        ///   </para>
        /// </remarks>
        /// <param name="messageUuid">The UUID of the VTB message (Bericht).</param>
        /// <param name="partyId">The resolved OpenKlant party GUID.</param>
        /// <param name="messageData">The Bericht itself.</param>
        /// <param name="channel">The channel that is not sent: <see cref="NotifyMethods.Mobb"/> or <see cref="NotifyMethods.Letter"/>.</param>
        /// <param name="wasGefaaldeNotificatie">Whether a failed e-mail came before the letter that is not sent.</param>
        /// <param name="exception">The attachment that cannot be used, and why.</param>
        private async Task<HttpRequestResponse> RegisterNotSentAsync(
            Guid messageUuid, Guid partyId, VtbMessage messageData, NotifyMethods channel, bool wasGefaaldeNotificatie,
            AttachmentUnavailableException exception)
        {
            bool mobb = channel == NotifyMethods.Mobb;
            string what = mobb ? "Bericht not placed in the Berichtenbox" : "letter not sent";

            _logger.LogError(exception,
                "Message {MessageId}: {What}, {Attachment} cannot be used ({Reason}) and trying again will not change that.",
                messageUuid, what, exception.Attachment, exception.Reason);

            return await RegisterFailedKlantcontactAsync(
                messageUuid, partyId, messageData, channel, wasGefaaldeNotificatie,
                string.Format(
                    mobb ? UxMessages.Mobb.NotSentAttachmentUnavailable : UxMessages.Mobb.LetterNotSentAttachmentUnavailable,
                    exception.Attachment, exception.Reason),
                $"{what}: {exception.Attachment} cannot be used: {exception.Reason}");
        }

        /// <summary>
        /// Registers a failed klantcontact for a Bericht that is not sent through <paramref name="channel"/> for a
        /// reason that trying again will not change.
        /// </summary>
        /// <remarks>
        ///   Success once registered, so Open Notificaties does not deliver the CloudEvent again for nothing. A failed
        ///   registration returns a failure, so it does deliver again and the registration is retried.
        /// </remarks>
        /// <param name="messageUuid">The UUID of the VTB message (Bericht).</param>
        /// <param name="partyId">The resolved OpenKlant party GUID.</param>
        /// <param name="messageData">The Bericht itself.</param>
        /// <param name="channel">
        ///   The channel that is not sent: <see cref="NotifyMethods.Mobb"/>, <see cref="NotifyMethods.Email"/> or
        ///   <see cref="NotifyMethods.Letter"/>.
        /// </param>
        /// <param name="wasGefaaldeNotificatie">Whether a failed e-mail came before the letter that is not sent.</param>
        /// <param name="body">Why it was not sent, in Dutch: the body of the klantcontact.</param>
        /// <param name="description">Why it was not sent, for the logs, the trace and the response.</param>
        /// <param name="furtherActionTaken">
        ///   "verdereActieOndernomen": <see langword="true"/> when a next channel took over, e.g. the letter after an
        ///   e-mail that could not be sent; otherwise <see langword="false"/>, for manual follow-up.
        /// </param>
        private async Task<HttpRequestResponse> RegisterFailedKlantcontactAsync(
            Guid messageUuid, Guid partyId, VtbMessage messageData, NotifyMethods channel, bool wasGefaaldeNotificatie,
            string body, string description, bool furtherActionTaken = false)
        {
            bool mobb = channel == NotifyMethods.Mobb;

            if (furtherActionTaken)
            {
                _logger.LogWarning("Message {MessageId}: {Description}; registering a failed klantcontact.", messageUuid, description);
            }
            else
            {
                _logger.LogError(
                    "Message {MessageId}: {Description}; registering a failed klantcontact for manual follow-up.",
                    messageUuid, description);
            }

            // The e-mail step is traced by its caller already, as it goes on to the letter
            if (channel != NotifyMethods.Email)
            {
                TraceContext.Emit(channel == NotifyMethods.Mobb ? "berichtenbox" : "notify-post", "abort", description);
            }

            var reference = new MessageBoxNotifyReference
            {
                MessageId = messageUuid,
                PartyId = partyId,
                Mobb = mobb,
                WasGefaaldeNotificatie = wasGefaaldeNotificatie,
                MessageTypeUri = messageData.MessageTypeUri,

                // Nothing reached "Notify NL", so there is no id of its own: a fixed one lets a redelivered CloudEvent
                // find this klantcontact and complete it, instead of writing a second one
                NotifyNotificationId = MessageBoxNotifyReference.NotSentNotificationId
            };

            // Resolved lazily, like BRP: only this rare path needs it
            ITelemetryService telemetry = _serviceProvider.GetRequiredService<ITelemetryService>();

            HttpRequestResponse registration = await telemetry.ReportMessageBoxCompletionAsync(
                reference,
                channel,
                string.Empty,
                channel switch
                {
                    NotifyMethods.Mobb => UxMessages.Mobb.FailureSubject,
                    NotifyMethods.Email => UxMessages.Email.FailureSubject,
                    _ => UxMessages.Letter.FailureSubject
                },
                body,
                "false",       // indicatieContactGelukt
                string.Empty,  // plaatsgevondenOp: now
                furtherActionTaken ? "true" : "false");

            return registration.IsSuccess
                ? HttpRequestResponse.Success(furtherActionTaken
                    ? $"{description}; failed klantcontact registered."
                    : $"{description}; failed klantcontact registered for manual follow-up.")
                : HttpRequestResponse.Failure(
                    $"{description}, and the failed klantcontact could not be registered: {registration.JsonResponse}");
        }

        /// <summary>
        /// Builds the personalization dictionary for the MOBB letter fallback template from BRP's
        /// <see cref="Adressering"/> and the original Bericht's own subject/text.
        /// </summary>
        /// <remarks>
        /// <c>address_line_1</c>/<c>address_line_2</c>/<c>address_line_3</c> are Notify NL's confirmed
        /// reserved envelope-window keys, and the documented example maps them to [name, street,
        /// postcode+city] - matched here to <see cref="Adressering.Aanschrijfwijze"/>,
        /// <see cref="Adressering.Adresregel1"/>, <see cref="Adressering.Adresregel2"/> respectively.
        /// <c>bericht</c>, <c>wasMOBB</c>, and <c>wasNotificatie</c> are now CONFIRMED as the real
        /// <c>MessageBoxLetter</c> template's exact placeholder names (2026-08-18, live 400 response:
        /// "Missing personalisation: bericht, wasMOBB, wasNotificatie" - the original guesses
        /// <c>bericht.onderwerp</c>/<c>bericht.tekst</c>/<c>wasVoorMobb</c>/<c>wasGefaaldeNotificatie</c>
        /// were wrong).
        /// <para>
        /// TODO (still speculative): <c>bericht</c> is a single flat field, unlike the split subject/text
        /// used elsewhere - assumed here to be <see cref="VtbMessage.MessageText"/> alone (the letter body;
        /// the subject isn't included). Confirm this is what the template actually expects to render.
        /// </para>
        /// <para>
        /// <c>wasMOBB</c>/<c>wasNotificatie</c> are deliberately passed as booleans, not pre-rendered text:
        /// the BPMN's own annotation on this step says the letter template "moet conditionals in template
        /// hebben" (must have conditionals in the template) - e.g. Notify NL's <c>((flag??text))</c> syntax
        /// - so the Dutch upsell/reminder copy belongs in the template, not here. <c>wasMOBB</c> is only
        /// <see langword="true"/> when Logius refused the Berichtenbox because the citizen has none or no
        /// subscription, so the letter only then tells them to turn it on (#282); see
        /// <see cref="MessageBoxNotifyReference.GeenBerichtenbox"/>. <c>wasNotificatie</c> is
        /// <see langword="true"/> when the e-mail failed, or when there was no e-mail address or an invalid one, so
        /// the letter asks the citizen to check or add their e-mail address (#283).
        /// </para>
        /// </remarks>
        private static Dictionary<string, object> GetLetterPersonalization(
            Adressering adressering, VtbMessage messageData, bool wasNotificatie, bool geenBerichtenbox)
        {
            var personalization = new Dictionary<string, object>();
            int lineIndex = 1;

            personalization[$"address_line_{lineIndex++}"] =
                adressering.Aanschrijfwijze?.Naam ?? adressering.Aanhef ?? adressering.GebruikInLopendeTekst ?? string.Empty;
            personalization[$"address_line_{lineIndex++}"] = adressering.Adresregel1 ?? string.Empty;
            personalization[$"address_line_{lineIndex++}"] = adressering.Adresregel2 ?? string.Empty;

            if (!string.IsNullOrEmpty(adressering.Adresregel3))
            {
                personalization[$"address_line_{lineIndex++}"] = adressering.Adresregel3;
            }

            if (!string.IsNullOrEmpty(adressering.Land?.Omschrijving))
            {
                personalization[$"address_line_{lineIndex}"] = adressering.Land.Value.Omschrijving!;
            }

            personalization["bericht"] = messageData.MessageText;
            personalization["wasMOBB"] = geenBerichtenbox;
            personalization["wasNotificatie"] = wasNotificatie;

            return personalization;
        }

        /// <summary>
        /// Continues the fallback chain from an asynchronous delivery-receipt callback reporting that a
        /// previously-accepted send actually failed to deliver. See <see cref="IMessageBoxScenario.HandleDeliveryFailureAsync"/>.
        /// </summary>
        /// <remarks>
        ///   <paramref name="failedChannel"/> comes from NotifyNL's own callback <c>Type</c> field
        ///   (via <c>callback.Type.ConvertToNotifyMethod()</c>), so it is the actual reported channel -
        ///   not something derived from <see cref="MessageBoxNotifyReference.Mobb"/>/<see cref="MessageBoxNotifyReference.WasGefaaldeNotificatie"/>,
        ///   which alone cannot distinguish "this was the e-mail fallback" from "this was the eventual
        ///   letter fallback" (both currently have <c>Mobb == false</c>).
        /// </remarks>
        public async Task<HttpRequestResponse> HandleDeliveryFailureAsync(MessageBoxNotifyReference reference, NotifyMethods failedChannel)
        {
            _logger.LogWarning("Message {MessageId}: delivery-receipt callback reported FAILURE for channel {FailedChannel}.",
                reference.MessageId, ChannelName(failedChannel));

            if (failedChannel == NotifyMethods.Letter)
            {
                // BPMN: the letter/print delivery-outcome gateway ("Gelukt?") -> "Nee - Alleen technische
                // issues" -> only a failed contactmoment is created (handled by the caller); the print-street
                // activity's own annotation notes it currently has no further fallback path back to OMC.
                _logger.LogWarning("Message {MessageId}: letter delivery failed; no further fallback channel exists for this Bericht.",
                    reference.MessageId);
                return HttpRequestResponse.Failure(
                    "Letter delivery failed (reported via callback); no further fallback channel exists for this Bericht.");
            }

            if (failedChannel != NotifyMethods.Mobb && failedChannel != NotifyMethods.Email)
            {
                _logger.LogWarning(
                    "Message {MessageId}: delivery-failure callback reported an unrecognized/unsupported channel ('{FailedChannel}'); no fallback attempted.",
                    reference.MessageId, ChannelName(failedChannel));
                return HttpRequestResponse.Failure(
                    $"Delivery failure callback reported an unrecognized/unsupported channel ('{ChannelName(failedChannel)}') for a MOBB Bericht; no fallback was attempted.");
            }

            IQueryContext queryContext;
            VtbMessage messageData;
            string recipientBsn;
            CommonPartyData partyData;

            try
            {
                // Re-derive recipient identity from OpenVTB/OpenKlant using only the MessageId that
                // round-tripped through the reference - BSN is deliberately not stored in the reference
                // itself, matching why only PartyId (not BSN) is kept there for the OpenKlant side.
                (queryContext, messageData, recipientBsn, partyData) = await ResolveRecipientAsync(reference.MessageId);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception,
                    "Message {MessageId}: could not re-resolve recipient context for the delivery-failure fallback.", reference.MessageId);
                return HttpRequestResponse.Failure(
                    $"Could not re-resolve recipient context for the delivery-failure fallback: {exception.Message}");
            }

            if (failedChannel == NotifyMethods.Mobb)
            {
                // BPMN: the MOBB delivery-outcome gateway ("(Permanent) Success?") -> "Nee" -> the
                // MOBB-technical-failure contactmoment step -> same digitale-post/letter fallback chain as
                // MOBB-ineligibility or a synchronous send failure.
                _logger.LogInformation("Message {MessageId}: MOBB delivery failed; attempting digitale-post/letter fallback.", reference.MessageId);
                return await SendDigitalePostFallbackAsync(
                    reference.CloudEvent, reference.MessageId, recipientBsn, partyData, reference.PartyId, queryContext, messageData,
                    isRedelivered: false,
                    geenBerichtenbox: reference.NotifyReason == MessageBoxReasonCodes.NietActiefOfGeabonneerd);
            }

            // BPMN: the email delivery-outcome gateway ("Notificatie gelukt?") -> "Nee" -> the email-failure
            // contactmoment step (flag "Was notificatie") -> falls through to letter.
            _logger.LogInformation("Message {MessageId}: digitale-post (email) delivery failed; attempting letter fallback.", reference.MessageId);
            return await SendLetterFallbackAsync(
                reference.CloudEvent, reference.MessageId, reference.PartyId, recipientBsn, messageData, queryContext,
                wasGefaaldeNotificatie: true, isRedelivered: false, reference.GeenBerichtenbox);
        }

        /// <summary>
        /// Re-fetches the VTB message by UUID and resolves the recipient's BSN + OpenKlant party data -
        /// the same lookups <see cref="ProcessCloudEventAsync"/>'s steps 2-6 perform, factored out so a
        /// delivery-failure callback (which only carries <see cref="MessageBoxNotifyReference.MessageId"/>,
        /// not the recipient's BSN) can redo them independently. Also returns the <see cref="IQueryContext"/>
        /// and <see cref="VtbMessage"/> themselves, since a subsequent letter fallback needs both (to fetch
        /// attachments and to build personalization) and re-deriving them a second time would be wasteful.
        /// </summary>
        private async Task<(IQueryContext QueryContext, VtbMessage MessageData, string RecipientBsn, CommonPartyData PartyData)> ResolveRecipientAsync(Guid messageUuid)
        {
            (IQueryContext queryContext, VtbMessage messageData) = await FetchMessageAsync(messageUuid);

            string? recipientBsn = ExtractBsnFromUrn(messageData.RecipientUrn);
            if (recipientBsn == null)
            {
                throw new InvalidOperationException("Recipient is not a citizen (BSN not found in RecipientUrn).");
            }

            // requireDigitalAddress: false / createIfMissing: true - see the matching comment in
            // ProcessCloudEventAsync; this callback-triggered re-resolution can also end up at the letter
            // fallback, and can equally be the first time OMC has resolved this citizen's partij.
            CommonPartyData partyData = await queryContext.GetPartyDataAsync(caseUri: null, bsnNumber: recipientBsn, requireDigitalAddress: false, createIfMissing: true);

            return (queryContext, messageData, recipientBsn, partyData);
        }

        /// <summary>
        /// The name of a channel, for the logs.
        /// </summary>
        /// <remarks>
        ///   A fixed name per channel instead of the <see cref="NotifyMethods"/> value itself: CodeQL takes anything
        ///   that comes from <see cref="NotifyMethods.Email"/> for an e-mail address, by its name alone, and reports
        ///   logging it as an exposure of private information. A channel is never an address, and the default
        ///   CodeQL setup of this repository does not honour suppression comments.
        /// </remarks>
        private static string ChannelName(NotifyMethods channel) => channel switch
        {
            NotifyMethods.Mobb => "Mobb",
            NotifyMethods.Email => "E-mail",
            NotifyMethods.Letter => "Letter",
            NotifyMethods.Sms => "Sms",
            NotifyMethods.None => "None",
            _ => "Unknown"
        };

        /// <inheritdoc cref="IMessageBoxScenario.GetMessageAsync(Guid)"/>
        public async Task<VtbMessage> GetMessageAsync(Guid messageUuid)
        {
            (_, VtbMessage messageData) = await FetchMessageAsync(messageUuid);

            return messageData;
        }

        /// <summary>
        /// Fetches the VTB message (Bericht) by UUID from "Open VTB", for a step that only has the UUID from the reference.
        /// </summary>
        /// <returns>The query context it was fetched with, for any further lookups, and the Bericht.</returns>
        private async Task<(IQueryContext QueryContext, VtbMessage MessageData)> FetchMessageAsync(Guid messageUuid)
        {
            var dummyNotification = new NotificationEvent
            {
                MainObjectUri = new Uri($"http://temp.uri/{messageUuid}")
            };

            IQueryContext queryContext = _dataQuery.From(dummyNotification);

            string baseUrl = _configuration.ZGW.Endpoint.OpenVtb();
            Uri messageUri = new($"{baseUrl}/berichten/{messageUuid:D}");

            return (queryContext, await queryContext.GetVtbMessageAsync(messageUri));
        }

        /// <summary>
        /// Builds the compressed &amp; Base64-encoded "reference" (CloudEvent + extras) to pass to NotifyNL.
        /// </summary>
        /// <param name="cloudEvent">The CloudEvent; only its metadata goes into the reference, never its "data".</param>
        /// <param name="messageUuid">The UUID of the VTB message (Bericht).</param>
        /// <param name="partyId">The resolved OpenKlant party GUID.</param>
        /// <param name="messageTypeUri">The Bericht's BerichtType, registered as the klantcontact's "hoofdOnderwerpType".</param>
        /// <param name="mobb">Whether this particular send actually went out via MOBB.</param>
        /// <param name="wasGefaaldeNotificatie">
        ///   Whether a digitale-post (email) attempt failed before this send happened - only meaningful
        ///   for a letter fallback reference; see <see cref="MessageBoxNotifyReference.WasGefaaldeNotificatie"/>.
        /// </param>
        /// <param name="geenBerichtenbox">
        ///   Whether Logius refused the Berichtenbox because the citizen has none or no subscription; see
        ///   <see cref="MessageBoxNotifyReference.GeenBerichtenbox"/>.
        /// </param>
        private async Task<string> BuildReferenceAsync(
            JsonElement cloudEvent, Guid messageUuid, Guid partyId, Uri messageTypeUri, bool mobb, bool wasGefaaldeNotificatie = false,
            bool geenBerichtenbox = false)
        {
            var referenceData = new MessageBoxNotifyReference
            {
                // Never the event's "data": it holds the citizen's BSN (#265)
                CloudEvent = MessageBoxNotifyReference.EventMetadataOf(cloudEvent),
                MessageId = messageUuid,
                PartyId = partyId,
                Mobb = mobb,
                WasGefaaldeNotificatie = wasGefaaldeNotificatie,
                MessageTypeUri = messageTypeUri,
                GeenBerichtenbox = geenBerichtenbox
            };

            return await _serializer.Serialize(referenceData).CompressGZipAsync(CancellationToken.None);
        }

        #region Private helpers

        /// <summary>
        /// Rejects every Bericht when this deployment does not use "Open VTB".
        /// </summary>
        /// <remarks>
        ///   "Open VTB" is optional, and leaving its endpoint unset is how a deployment opts out. That is a
        ///   decision, not a defect, so a CloudEvent that arrives anyway (e.g. a subscription to the "berichten"
        ///   kanaal left in place) is aborted rather than failed: retrying it would only fail the same way.
        /// </remarks>
        /// <exception cref="ProcessingAbortedException">"Open VTB" is not configured.</exception>
        private void ValidateOpenVtbIsConfigured()
        {
            if (_configuration.ZGW.Endpoint.IsOpenVtbConfigured())
            {
                return;
            }

            const string reason =
                "Open VTB is not configured (ZGW_ENDPOINT_OPENVTB is not set), " +
                "so the Berichtenbox flow is disabled.";

            TraceContext.Emit("vtb", "abort", reason);
            _logger.LogInformation("{Reason} CloudEvent dropped without notifying anyone.", reason);

            throw new ProcessingAbortedException(reason);
        }

        /// <summary>
        /// Makes sure this exact send has not already been handed to "Notify NL", so the same Bericht delivered to OMC
        /// more than once - a redelivery by Open Notificaties, a retried or duplicate delivery-receipt callback -
        /// never reaches the citizen twice.
        /// </summary>
        /// <remarks>
        ///   The reference holds only the CloudEvent, the Bericht, the partij and the channel flags, so the same step
        ///   of the same Bericht always builds the same one; "Notify NL" matches it exactly. An earlier send that is
        ///   found is left to its own delivery receipt, which drives the rest of the fallback chain.
        ///   <para>
        ///     A lookup that fails is not a reason to send anyway: nothing would be known about an earlier send.
        ///   </para>
        /// </remarks>
        /// <returns>
        ///   <see langword="null"/> when nothing was sent before and the caller should send; otherwise the response
        ///   to return instead of sending.
        /// </returns>
        private async Task<HttpRequestResponse?> CheckNotAlreadySentAsync(
            INotifyClient notifyClient, string reference, NotifyMethods notificationMethod, Guid messageUuid, string channelStage)
        {
            NotifyLookupResponse lookup = await notifyClient.FindNotificationByReferenceAsync(reference, notificationMethod);

            if (lookup.IsFailure)
            {
                _logger.LogWarning("Message {MessageId}: could not check Notify NL for an earlier send ({Error}); not sending.",
                    messageUuid, lookup.Error);
                TraceContext.Emit(channelStage, "fail", $"could not check for an earlier send, not sending: {lookup.Error}");

                return HttpRequestResponse.Failure($"Could not check Notify NL for an earlier send of this Bericht: {lookup.Error}");
            }

            if (!lookup.Exists)
            {
                return null;
            }

            _logger.LogInformation("Message {MessageId}: already sent as notification {NotificationId} ({Status}); not sending it again.",
                messageUuid, lookup.NotificationId, lookup.Status);
            TraceContext.Emit(channelStage, "ok", $"already sent as notification {lookup.NotificationId} ({lookup.Status}); not sent again");

            return HttpRequestResponse.Success(
                $"{AlreadySentPrefix} notification {lookup.NotificationId} ({lookup.Status}); not sending it again.");
        }

        /// <summary>
        /// <see cref="FetchAttachmentsAsync"/>, traced as a call to the Documenten API — only when the
        /// Bericht has attachments at all, so a Bericht without any doesn't show a call that never happens.
        /// </summary>
        private async Task<List<SingularInformationObject>> FetchAttachmentsWithTraceAsync(
            IQueryContext queryContext,
            VtbMessage.Attachment[]? attachments,
            bool requireFilename)
        {
            if (attachments is not { Length: > 0 })
            {
                return [];
            }

            TraceContext.Emit("documenten", "start", $"Attempting to retrieve {attachments.Length} attachment(s)");
            List<SingularInformationObject> documents;
            try
            {
                documents = await FetchAttachmentsAsync(queryContext, attachments, requireFilename);
            }
            catch (Exception exception)
            {
                TraceContext.Emit("documenten", "fail", exception.Message);
                throw;
            }
            TraceContext.Emit("documenten", "ok", $"{documents.Count} attachment(s) retrieved");

            return documents;
        }

        /// <summary>
        /// Fetches the attachments (bijlagen) of a Bericht from the Documenten API, in the Bericht's own order (there
        /// is no priority/ordering field), up to <see cref="MaxAttachments"/>.
        /// </summary>
        /// <remarks>
        ///   A Bericht never goes out without its attachments (#271), so every attachment that cannot be used throws
        ///   <see cref="AttachmentUnavailableException"/>: one that names no document, a document that cannot be
        ///   fetched, or one without content. A Bericht without attachments returns an empty list and goes out as usual.
        /// </remarks>
        /// <param name="queryContext">The query context for retrieving document metadata.</param>
        /// <param name="attachments">The list of attachments from the VTB message.</param>
        /// <param name="requireFilename">
        ///   <see langword="true"/> for the Berichtenbox, which needs a file name for every attachment; a letter does not.
        /// </param>
        /// <returns>The documents, each with its content.</returns>
        /// <exception cref="AttachmentUnavailableException">An attachment cannot be used.</exception>
        private async Task<List<SingularInformationObject>> FetchAttachmentsAsync(
            IQueryContext queryContext,
            VtbMessage.Attachment[]? attachments,
            bool requireFilename)
        {
            var documents = new List<SingularInformationObject>();

            if (attachments == null || attachments.Length == 0)
                return documents;

            for (int index = 0; index < attachments.Length && documents.Count < MaxAttachments; index++)
            {
                string? urn = attachments[index].InformationObjectUrn;
                string numbered = string.Format(UxMessages.Attachments.Numbered, index + 1);

                if (string.IsNullOrEmpty(urn))
                {
                    throw new AttachmentUnavailableException(numbered, UxMessages.Attachments.NoUrn);
                }

                Guid? documentUuid = ExtractUuidFromUrn(urn);
                if (!documentUuid.HasValue)
                {
                    throw new AttachmentUnavailableException(numbered, string.Format(UxMessages.Attachments.UrnWithoutUuid, urn));
                }

                SingularInformationObject document;
                try
                {
                    // Fetch document metadata from Documenten API
                    document = await queryContext.GetDocumentAsync(documentUuid.Value);

                    // "inhoud" is a download link on GET, not the file content itself (confirmed against
                    // the live Documenten API - see SingularInformationObject.Content's remarks), so the
                    // actual bytes need a second, explicit fetch before this is usable as a Notify attachment.
                    if (!string.IsNullOrEmpty(document.Content))
                    {
                        document.Content = await queryContext.GetDocumentContentAsync(new Uri(document.Content));
                    }
                }
                // NOTE: Whether trying again may change it (see IsPermanentAttachmentFailure) decides what the caller
                //       does: fail so Open Notificaties delivers again, or register a failed klantcontact.
                catch (Exception exception)
                {
                    throw new AttachmentUnavailableException(documentUuid.Value, exception, IsPermanentAttachmentFailure(exception));
                }

                string attachment = string.Format(UxMessages.Attachments.Document, documentUuid.Value);

                if (string.IsNullOrEmpty(document.Content))
                {
                    throw new AttachmentUnavailableException(attachment, UxMessages.Attachments.NoContent);
                }

                if (requireFilename && string.IsNullOrEmpty(document.Filename))
                {
                    throw new AttachmentUnavailableException(attachment, UxMessages.Attachments.NoFilename);
                }

                documents.Add(document);
            }

            return documents;
        }

        /// <summary>
        /// Whether fetching an attachment failed for a reason that trying again will not change.
        /// </summary>
        /// <remarks>
        ///   Every 4xx but 408 and 429: the document is not there (404, 410), OMC may not read it (401, 403, e.g. its
        ///   confidentiality level) or the request itself is wrong. Also a download link that is not a URL, or a
        ///   response that cannot be read. A 5xx, 408, 429 or no response at all may pass, so it is not permanent.
        /// </remarks>
        private static bool IsPermanentAttachmentFailure(Exception exception)
        {
            return exception switch
            {
                HttpRequestException { StatusCode: { } statusCode } =>
                    (int)statusCode is >= 400 and < 500 &&
                    statusCode is not HttpStatusCode.RequestTimeout and not HttpStatusCode.TooManyRequests,

                UriFormatException or JsonException => true,

                _ => false
            };
        }

        /// <summary>
        /// Extracts a 9-digit BSN from a recipient URN string.
        /// Assumes the URN contains a ':bsn:XXXXXXXXX' segment.
        /// </summary>
        private static string? ExtractBsnFromUrn(string urn)
        {
            if (string.IsNullOrEmpty(urn))
                return null;

            string[] segments = urn.Split(':');
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (string.Equals(segments[i], "bsn", StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(segments[i + 1], "^[0-9]{9}$"))
                {
                    return segments[i + 1];
                }
            }

            return null;
        }

        /// <summary>
        /// Extracts a UUID from a URN string.
        /// Assumes the URN ends with ':uuid:XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX'.
        /// </summary>
        private static Guid? ExtractUuidFromUrn(string urn)
        {
            if (string.IsNullOrEmpty(urn))
                return null;

            string[] segments = urn.Split(':');
            for (int i = 0; i < segments.Length - 1; i++)
            {
                if (segments[i] == "uuid")
                {
                    string uuidStr = segments[i + 1];
                    if (Guid.TryParse(uuidStr, out Guid uuid))
                        return uuid;
                }
            }

            return null;
        }

        #endregion
    }
}