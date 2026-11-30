// © 2026, Worth Systems.

using System.Net;
using System.Text.Json;
using Common.Constants;

namespace WebQueries.Exceptions
{
    /// <summary>
    /// An attachment of a Bericht cannot be used: it could not be fetched from the Documenten API, or the Bericht does
    /// not say which document it is.
    /// </summary>
    /// <remarks>
    ///   A Bericht never goes out without its attachments, neither in the Berichtenbox nor as a letter (#271):
    ///   <list type="bullet">
    ///     <item>On the CloudEvent path, a failure that may pass fails the notification, so Open Notificaties delivers
    ///       the CloudEvent again; a <see cref="IsPermanent"/> one registers a failed klantcontact instead.</item>
    ///     <item>On the delivery-receipt path nothing delivers it again, so no letter is sent and the klantcontact of
    ///       the failed delivery names the attachment and the reason, for manual follow-up.</item>
    ///   </list>
    ///   A Bericht without attachments is not affected: it goes out as usual.
    /// </remarks>
    /// <seealso cref="HttpRequestException"/>
    public sealed class AttachmentUnavailableException : HttpRequestException
    {
        /// <summary>
        /// The attachment, as the klantcontact names it: the document's UUID, or what the Bericht holds instead.
        /// </summary>
        public string Attachment { get; }

        /// <summary>
        /// Why the attachment cannot be used, in Dutch, for the employee who follows the klantcontact up.
        /// </summary>
        public string Reason { get; }

        /// <summary>
        /// Whether trying again will not change it: the document is not there, OMC may not read it, it has no content,
        /// or the Bericht does not say which document it is. Otherwise it may pass, such as the Documenten API being
        /// unreachable, a 5xx or a timeout.
        /// </summary>
        public bool IsPermanent { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="AttachmentUnavailableException"/> class, for a document that
        /// could not be fetched from the Documenten API.
        /// </summary>
        /// <param name="documentUuid">The UUID of the document that could not be fetched.</param>
        /// <param name="innerException">Why it could not be fetched.</param>
        /// <param name="isPermanent">Whether trying again will not change it.</param>
        public AttachmentUnavailableException(Guid documentUuid, Exception innerException, bool isPermanent)
            : base($"Attachment {documentUuid} could not be fetched from the Documenten API: {innerException.Message}",
                   innerException,
                   (innerException as HttpRequestException)?.StatusCode)
        {
            this.Attachment = string.Format(UxMessages.Attachments.Document, documentUuid);
            this.Reason = ReasonFor(innerException, isPermanent);
            this.IsPermanent = isPermanent;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="AttachmentUnavailableException"/> class, for an attachment that
        /// trying again will not bring back: its document has no content, or the Bericht does not say which it is.
        /// </summary>
        /// <param name="attachment">The attachment, as the klantcontact names it.</param>
        /// <param name="reason">Why it cannot be used, in Dutch.</param>
        public AttachmentUnavailableException(string attachment, string reason)
            : base($"Attachment cannot be used: {attachment}: {reason}")
        {
            this.Attachment = attachment;
            this.Reason = reason;
            this.IsPermanent = true;
        }

        /// <summary>
        /// Why fetching the document failed, in Dutch.
        /// </summary>
        private static string ReasonFor(Exception exception, bool isPermanent)
        {
            return exception switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone } http =>
                    string.Format(UxMessages.Attachments.NotFound, (int)http.StatusCode!.Value),

                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } http =>
                    string.Format(UxMessages.Attachments.NoAccess, (int)http.StatusCode!.Value),

                HttpRequestException { StatusCode: { } statusCode } when isPermanent =>
                    string.Format(UxMessages.Attachments.Refused, (int)statusCode),

                HttpRequestException { StatusCode: { } statusCode } =>
                    string.Format(UxMessages.Attachments.TemporaryError, (int)statusCode),

                UriFormatException => UxMessages.Attachments.DownloadLinkInvalid,
                JsonException => UxMessages.Attachments.ResponseUnreadable,

                _ => UxMessages.Attachments.Unreachable
            };
        }
    }
}
