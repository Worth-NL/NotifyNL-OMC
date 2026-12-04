// © 2024, Worth Systems.

using WebQueries.Properties;

namespace WebQueries.DataSending.Models.Reponses
{
    /// <summary>
    /// Contains details of notification response from "Notify NL" Web API service.
    /// </summary>
    public readonly struct NotifySendResponse  // NOTE: "NotificationResponse" is restricted name of the model from "Notify.Models.Responses"
    {
        /// <summary>
        /// The affirmative status of the <see cref="NotifySendResponse"/>.
        /// </summary>
        public bool IsSuccess { get; }

        /// <summary>
        /// The negated status of the <see cref="NotifySendResponse"/>.
        /// </summary>
        public bool IsFailure => !this.IsSuccess;

        /// <summary>
        /// The error which occurred during the communication with "Notify NL".
        /// </summary>
        public string Error { get; }

        /// <summary>
        /// Whether "Notify NL" accepted a new notification: <see langword="false"/> when it had been sent before (#247),
        /// or when the send failed.
        /// </summary>
        public bool IsSent { get; }

        /// <summary>
        /// Whether "Notify NL" refused the notification because the e-mail address is invalid (#283). It answers that
        /// with a 400 "ValidationError" whose message is "email_address Not a valid email address".
        /// </summary>
        public bool IsInvalidEmailAddress
            => this.IsFailure &&
               this.Error?.Contains("email_address Not a valid email address", StringComparison.OrdinalIgnoreCase) == true;

        /// <summary>
        /// Initializes a new instance of the <see cref="NotifySendResponse"/> struct.
        /// </summary>
        private NotifySendResponse(bool isSuccess, string error, bool isSent = false)
        {
            this.IsSuccess = isSuccess;
            this.Error = error;
            this.IsSent = isSent;
        }

        /// <summary>
        /// Success result: "Notify NL" accepted the notification.
        /// </summary>
        public static NotifySendResponse Success()
            => new(true, string.Empty, isSent: true);

        /// <summary>
        /// Success result without sending: the notification had already been sent before (#247).
        /// </summary>
        public static NotifySendResponse AlreadySent()
            => new(true, string.Empty, isSent: false);

        /// <summary>
        /// Failure result.
        /// </summary>
        public static NotifySendResponse Failure_Unknown()
            => new(false, QueryResources.Response_ProcessingData_ERROR_DeliveryMethodUnknown);

        /// <summary>
        /// Failure result.
        /// </summary>
        public static NotifySendResponse Failure(string error)
            => new(false, error);
    }
}