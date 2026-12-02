// © 2023, Worth Systems.

using Common.Settings.Configuration;
using JetBrains.Annotations;
using WebQueries.DataQuerying.Adapter.Interfaces;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataSending.Models.DTOs;
using WebQueries.MOBB.Models;
using WebQueries.Print.Models;
using WebQueries.Producten.Models;
using WebQueries.Properties;
using WebQueries.Register.v2;
using WebQueries.Versioning.Interfaces;
using ZgwModels.Enums;
using ZgwModels.Mapping.Enums.NotificatieApi;
using ZgwModels.Extensions;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.OpenKlant;
using ZgwModels.Mapping.Models.POCOs.OpenKlant.v2;

namespace WebQueries.Register.Interfaces
{
    /// <summary>
    /// The service to collect and send feedback about the current business activities to the dedicated external API endpoint.
    /// </summary>
    /// <seealso cref="IVersionDetails"/>
    public interface ITelemetryService : IVersionDetails
    {
        /// <inheritdoc cref="IQueryContext"/>
        internal IQueryContext QueryContext { get; }

        //internal INotifyService<NotifyData> NotifyService { get; }

        internal OmcConfiguration Omc { get; }

        /// <summary>
        /// Reports to external API service that notification of type <see cref="NotifyMethods"/> was sent to "Notify NL" service.
        /// </summary>
        /// <param name="reference"><inheritdoc cref="NotifyReference" path="/summary"/></param>
        /// <param name="notificationMethod">The notification method.</param>
        /// <param name="referenceAddress">Address like email or telephone number.</param>
        /// <param name="messages">The messages to be used during registration of this event.</param>
        /// <returns>
        ///   The response from an external Web API service.
        /// </returns>
        public async Task<HttpRequestResponse> ReportCompletionAsync(
            NotifyReference reference,
            NotifyMethods notificationMethod,
            string referenceAddress,
            params string[] messages)
        {
            try
            {
                this.QueryContext.SetNotification(reference.Notification);


                string json = GetNewCreateContactMomentJsonBody(reference, notificationMethod, messages);

                return await RegisterOnceAsync(json, reference.PartyId, reference.CaseId?.ToString() ?? string.Empty,
                    notificationMethod, reference.NotifyNotificationId);
            }
            catch (Exception ex)
            {
                return ex.Message.Contains("duplicate key value")
                    ? HttpRequestResponse.Failure("Duplicate key conflict in OpenKlant API")
                    : // For all other exceptions, just return failure
                    HttpRequestResponse.Failure(ex.Message);
            }
        }

        /// <summary>
        /// Reports to external API service that a MOBB / Berichtenbox notification of type <see cref="NotifyMethods"/>
        /// was sent to "Notify NL" service, creating a contactmoment linked to the Bericht (VTB message) itself
        /// rather than a Case.
        /// </summary>
        /// <param name="reference"><inheritdoc cref="MessageBoxNotifyReference" path="/summary"/></param>
        /// <param name="notificationMethod">The notification method.</param>
        /// <param name="referenceAddress">Address like email or telephone number.</param>
        /// <param name="messages">The messages to be used during registration of this event.</param>
        /// <returns>
        ///   The response from an external Web API service.
        /// </returns>
        /// <remarks>
        ///   First-version draft: unlike <see cref="ReportCompletionAsync"/>, this does not call
        ///   <see cref="IQueryContext.SetNotification"/> - there is no real <c>NotificationEvent</c> for a
        ///   MOBB/CloudEvent-driven send. If something downstream turns out to depend on
        ///   <c>QueryContext</c> having a notification set, this will need revisiting.
        /// </remarks>
        public async Task<HttpRequestResponse> ReportMessageBoxCompletionAsync(
            MessageBoxNotifyReference reference,
            NotifyMethods notificationMethod,
            [UsedImplicitly] string referenceAddress,
            params string[] messages)
        {
            try
            {
                string json = GetMessageBoxContactMomentJsonBody(reference, notificationMethod, messages);

                return await RegisterOnceAsync(json, reference.PartyId, reference.MessageId.ToString(),
                    notificationMethod, reference.NotifyNotificationId);
            }
            catch (Exception ex)
            {
                return ex.Message.Contains("duplicate key value")
                    ? HttpRequestResponse.Failure("Duplicate key conflict in OpenKlant API")
                    : // For all other exceptions, just return failure
                    HttpRequestResponse.Failure(ex.Message);
            }
        }

        /// <summary>
        /// Reports to external API service that a printed letter was handed to "Notify NL" service,
        /// creating a contactmoment for the print job.
        /// </summary>
        /// <param name="reference"><inheritdoc cref="PrintNotifyReference" path="/summary"/></param>
        /// <param name="notificationMethod">The notification method.</param>
        /// <param name="messages">The messages to be used during registration of this event.</param>
        /// <returns>
        ///   The response from an external Web API service.
        /// </returns>
        /// <remarks>
        ///   Driven by the delivery receipt rather than by the send, exactly as the e-mail and SMS paths are:
        ///   a 201 from "Notify NL" only means the request was accepted, and a precompiled letter can still
        ///   fail PDF validation afterwards.
        ///   <para>
        ///     The "onderwerpobject" is built from the triggering object's payload rather than from a
        ///     <c>NotificationEvent</c>'s case, so there is no real notification to hand
        ///     <see cref="IQueryContext.SetNotification"/> - but one still has to be set, because the query
        ///     context's <c>IQueryBase</c> carries it and the registration calls dereference it.
        ///   </para>
        /// </remarks>
        public async Task<HttpRequestResponse> ReportPrintCompletionAsync(
            PrintNotifyReference reference,
            NotifyMethods notificationMethod,
            params string[] messages)
        {
            try
            {
                // Same reason ReportCompletionAsync calls SetNotification: the query context's IQueryBase
                // carries a notification that the registration calls dereference. A delivery receipt is not
                // a NotificationEvent, so the print flow supplies the object-scenario shape it actually is.
                this.QueryContext.SetNotification(new NotificationEvent
                {
                    Action = Actions.Create,
                    Channel = Channels.Objects,
                    Resource = Resources.Object,
                });

                string json = GetPrintContactMomentJsonBody(reference, notificationMethod, messages);

                // The printed PDF is attached in a second call: "maak-klantcontact" has no field for
                // attachments (MBO-1025 - requested by Den Haag, deferred), so the klantcontact has to
                // exist before its bijlage can point at it.
                return await RegisterOnceAsync(json, reference.PartyId, reference.SubjectObject?.ObjectId ?? string.Empty,
                    notificationMethod, reference.NotifyNotificationId, attachmentId: reference.AttachmentId);
            }
            catch (Exception ex)
            {
                return ex.Message.Contains("duplicate key value")
                    ? HttpRequestResponse.Failure("Duplicate key conflict in OpenKlant API")
                    : // For all other exceptions, just return failure
                    HttpRequestResponse.Failure(ex.Message);
            }
        }

        /// <summary>
        /// Registers the contactmoment for one owner of a created product.
        /// </summary>
        /// <remarks>
        ///   Used for both outcomes. A delivered notification is registered from its delivery receipt, the
        ///   same way the e-mail and SMS scenarios do it; an owner who could not be reached at all, or
        ///   whose send "Notify NL" refused, is registered straight away, because no receipt is ever coming
        ///   for those.
        ///   <para>
        ///     The klantcontact hangs off the party, and the product is its "onderwerpobject" - no zaak is
        ///     involved anywhere in this flow.
        ///   </para>
        /// </remarks>
        /// <param name="reference">The reference identifying the product and the owner's party.</param>
        /// <param name="notificationMethod">The channel this reports on.</param>
        /// <param name="messages">Subject, body, whether contact succeeded, and when - built by the caller.</param>
        /// <returns>An HTTP response wrapper indicating success or failure.</returns>
        public async Task<HttpRequestResponse> ReportProductCompletionAsync(
            ProductNotifyReference reference,
            NotifyMethods notificationMethod,
            params string[] messages)
        {
            try
            {
                // Same reason ReportCompletionAsync and ReportPrintCompletionAsync do this: the query
                // context's IQueryBase carries a notification that the registration calls dereference, and
                // a delivery receipt is not one. The product flow supplies the shape it actually is.
                this.QueryContext.SetNotification(new NotificationEvent
                {
                    Action = Actions.Create,
                    Channel = Channels.Products,
                    Resource = Resources.Product,
                });

                string json = GetProductContactMomentJsonBody(reference, notificationMethod, messages);

                return await RegisterOnceAsync(json, reference.PartyId, reference.ProductId.ToString(),
                    notificationMethod, reference.NotifyNotificationId);
            }
            catch (Exception exception)
            {
                return exception.Message.Contains("duplicate key value")
                    ? HttpRequestResponse.Failure("Duplicate key conflict in OpenKlant API")
                    : HttpRequestResponse.Failure(exception.Message);
            }
        }

        /// <summary>
        /// Writes a klantcontact once: a delivery receipt that "Notify NL" retries or sends twice finishes the
        /// klantcontact it already wrote, instead of writing a second one.
        /// </summary>
        /// <remarks>
        ///   Writing a klantcontact takes more than one call: create it, then link OMC's actor (and, for a printed
        ///   letter, its PDF). When a later call fails, the receipt is answered with a failure so "Notify NL" retries
        ///   it - safe, because the retry looks the klantcontact up by the "Notify NL" notification id in its metadata
        ///   and only does what is still missing.
        ///   <para>
        ///     Without a notification id - a klantcontact for a send that never reached "Notify NL" - there is
        ///     nothing to look up by, so it is simply written. A Bericht that is not sent passes
        ///     <see cref="MessageBoxNotifyReference.NotSentNotificationId"/> instead, so it is written once too.
        ///   </para>
        /// </remarks>
        private async Task<HttpRequestResponse> RegisterOnceAsync(
            string json, Guid partyId, string subjectObjectId, NotifyMethods notificationMethod,
            Guid notifyNotificationId, Guid attachmentId = default)
        {
            Guid actorId = this.Omc.OMC.Actor.Id();
            ExistingKlantcontact? existing = null;

            if (notifyNotificationId != Guid.Empty)
            {
                KlantcontactResults found = await this.QueryContext.FindKlantcontactenAsync(
                    partyId, subjectObjectId, notificationMethod.ToKanaal());

                string notificationId = notifyNotificationId.ToString();

                foreach (ExistingKlantcontact klantcontact in found.Results)
                {
                    if (klantcontact.Metadata is { } metadata &&
                        metadata.TryGetValue(ContactRegistration.NotifyNotificationIdKey, out string? value) &&
                        string.Equals(value, notificationId, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = klantcontact;
                        break;
                    }
                }
            }

            Guid klantcontactId;
            bool isActorLinked;
            bool isAttachmentLinked;

            if (existing is { } earlier)
            {
                klantcontactId = earlier.Id;
                isActorLinked = earlier.Actors?.Any(actor => actor.Id == actorId) == true;
                isAttachmentLinked = earlier.Attachments is { Count: > 0 };
            }
            else
            {
                MaakKlantContact contactMoment = await this.QueryContext.CreateNewContactMomentAsync(json);

                klantcontactId = contactMoment.ContactMoment.ReferenceUri.GetGuid();
                isActorLinked = false;
                isAttachmentLinked = false;
            }

            if (!isActorLinked)
            {
                HttpRequestResponse linkResponse = await this.QueryContext.LinkActorToContactMomentAsync(
                    GetActorCustomerContactMomentJsonBody(actorId, klantcontactId));

                if (linkResponse.IsFailure)
                {
                    // A retry finds this klantcontact and only links what is still missing
                    return HttpRequestResponse.Failure(linkResponse.JsonResponse);
                }
            }

            if (attachmentId != Guid.Empty && !isAttachmentLinked)
            {
                HttpRequestResponse bijlageResponse = await this.QueryContext.CreateBijlageAsync(
                    GetBijlageJsonBody(klantcontactId, attachmentId));

                if (bijlageResponse.IsFailure)
                {
                    // Same: a retry finds this klantcontact and only attaches what is still missing
                    return HttpRequestResponse.Failure(bijlageResponse.JsonResponse);
                }
            }

            return HttpRequestResponse.Success(existing is null
                ? QueryResources.Registering_SUCCESS_NotificationSentToNotifyNL
                : $"Klantcontact {klantcontactId} was already registered for this delivery receipt; completed what was missing.");
        }

        #region Abstract

        /// <summary>
        /// Prepares a dedicated JSON body.
        /// </summary>
        /// <param name="actor"><inheritdoc cref="ContactMoment" path="/summary"/></param>
        /// <param name="customerContactMoment"><inheritdoc cref="NotifyReference" path="/summary"/></param>
        /// <returns>
        ///   The JSON content for HTTP Request Body.
        /// </returns>
        string GetActorCustomerContactMomentJsonBody(Guid actor, Guid customerContactMoment);

        /// <inheritdoc cref="ITelemetryService.GetNewCreateContactMomentJsonBody(NotifyReference, NotifyMethods, IReadOnlyList{string})"/>
        string GetNewCreateContactMomentJsonBody(
                NotifyReference reference, NotifyMethods notificationMethod,
                IReadOnlyList<string> messages)
            ;

        /// <summary>
        /// Prepares a dedicated JSON body for a MOBB / Berichtenbox contactmoment, linked to the
        /// Bericht (VTB message) itself instead of a Case.
        /// </summary>
        /// <param name="reference"><inheritdoc cref="MessageBoxNotifyReference" path="/summary"/></param>
        /// <param name="notificationMethod">The notification method.</param>
        /// <param name="messages">The messages.</param>
        /// <returns>
        ///   The JSON content for HTTP Request Body.
        /// </returns>
        string GetMessageBoxContactMomentJsonBody(
            MessageBoxNotifyReference reference, NotifyMethods notificationMethod,
            IReadOnlyList<string> messages);

        /// <summary>
        /// Prepares a dedicated JSON body for a print ("printstraat") contactmoment.
        /// </summary>
        /// <param name="reference"><inheritdoc cref="PrintNotifyReference" path="/summary"/></param>
        /// <param name="notificationMethod">The notification method.</param>
        /// <param name="messages">The messages.</param>
        /// <returns>
        ///   The JSON content for HTTP Request Body.
        /// </returns>
        string GetPrintContactMomentJsonBody(
            PrintNotifyReference reference, NotifyMethods notificationMethod,
            IReadOnlyList<string> messages);

        /// <summary>
        /// Prepares a dedicated JSON body for one owner of a created product.
        /// </summary>
        /// <param name="reference"><inheritdoc cref="ProductNotifyReference" path="/summary"/></param>
        /// <param name="notificationMethod">The notification method.</param>
        /// <param name="messages">The messages.</param>
        /// <returns>
        ///   The JSON content for HTTP Request Body.
        /// </returns>
        string GetProductContactMomentJsonBody(
            ProductNotifyReference reference, NotifyMethods notificationMethod,
            IReadOnlyList<string> messages);

        /// <summary>
        /// Prepares a dedicated JSON body linking a "bijlage" to an existing klantcontact.
        /// </summary>
        /// <param name="klantcontactUuid">The klantcontact the attachment belongs to.</param>
        /// <param name="documentUuid">The "enkelvoudiginformatieobject" holding the file.</param>
        /// <returns>
        ///   The JSON content for HTTP Request Body.
        /// </returns>
        string GetBijlageJsonBody(Guid klantcontactUuid, Guid documentUuid);

        #endregion
    }
}