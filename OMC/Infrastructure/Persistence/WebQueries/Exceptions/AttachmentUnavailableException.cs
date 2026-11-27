// © 2026, Worth Systems.

namespace WebQueries.Exceptions
{
    /// <summary>
    /// An attachment of a Bericht could not be fetched from the Documenten API.
    /// </summary>
    /// <remarks>
    ///   A letter never goes out without its attachments (#271):
    ///   <list type="bullet">
    ///     <item>On the CloudEvent path, a failure that may pass fails the notification, so Open Notificaties delivers
    ///       the CloudEvent again; a <see cref="IsPermanent"/> one registers a failed klantcontact instead.</item>
    ///     <item>On the delivery-receipt path nothing delivers it again, so no letter is sent and the klantcontact of
    ///       the failed delivery names the document, for manual follow-up.</item>
    ///   </list>
    /// </remarks>
    /// <seealso cref="HttpRequestException"/>
    public sealed class AttachmentUnavailableException : HttpRequestException
    {
        /// <summary>
        /// The UUID of the document (informatieobject) that could not be fetched.
        /// </summary>
        public Guid DocumentUuid { get; }

        /// <summary>
        /// Whether trying again will not change it: the document is not there, OMC may not read it, or its download
        /// link is broken. Otherwise it may pass, such as the Documenten API being unreachable, a 5xx or a timeout.
        /// </summary>
        public bool IsPermanent { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="AttachmentUnavailableException"/> class.
        /// </summary>
        /// <param name="documentUuid">The UUID of the document that could not be fetched.</param>
        /// <param name="innerException">Why it could not be fetched.</param>
        /// <param name="isPermanent">Whether trying again will not change it.</param>
        public AttachmentUnavailableException(Guid documentUuid, Exception innerException, bool isPermanent)
            : base($"Attachment {documentUuid} could not be fetched from the Documenten API: {innerException.Message}",
                   innerException,
                   (innerException as HttpRequestException)?.StatusCode)
        {
            this.DocumentUuid = documentUuid;
            this.IsPermanent = isPermanent;
        }
    }
}
