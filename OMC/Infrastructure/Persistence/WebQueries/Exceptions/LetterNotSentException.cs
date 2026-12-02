// © 2026, Worth Systems.

namespace WebQueries.Exceptions
{
    /// <summary>
    /// A Berichtenbox letter is not sent for a reason that trying again will not change, other than an attachment that
    /// cannot be used (see <see cref="AttachmentUnavailableException"/>).
    /// </summary>
    /// <remarks>
    ///   Thrown on the delivery-receipt path only, where nothing delivers the letter again: the klantcontact of the failed
    ///   delivery then carries <see cref="FollowUpNote"/>, for manual follow-up. On the CloudEvent path the scenario
    ///   registers its own failed klantcontact instead.
    /// </remarks>
    public sealed class LetterNotSentException : Exception
    {
        /// <summary>
        /// Why the letter was not sent, in Dutch, for the employee who follows the klantcontact up.
        /// </summary>
        public string FollowUpNote { get; }

        /// <summary>
        /// Initializes a new instance of the <see cref="LetterNotSentException"/> class.
        /// </summary>
        /// <param name="message">Why the letter was not sent, for the logs.</param>
        /// <param name="followUpNote">Why the letter was not sent, in Dutch, for the klantcontact.</param>
        public LetterNotSentException(string message, string followUpNote)
            : base(message)
        {
            this.FollowUpNote = followUpNote;
        }
    }
}
