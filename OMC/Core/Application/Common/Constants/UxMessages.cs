// © 2026, Worth Systems.

namespace Common.Constants
{
    /// <summary>
    /// The fixed texts OMC writes into a klantcontact ("onderwerp" and "inhoud") after a delivery status,
    /// per channel and outcome.
    /// </summary>
    /// <remarks>
    ///   On success they are only used when the subject or body of the sent notification can't be read back
    ///   from "Notify NL"; on failure they are always used. These used to be the "VARIABLES_UXMESSAGES_*"
    ///   settings, which are no longer read.
    /// </remarks>
    public static class UxMessages
    {
        /// <summary>
        /// The texts for an SMS.
        /// </summary>
        public static class Sms
        {
            /// <summary>
            /// The subject of a delivered SMS.
            /// </summary>
            public const string SuccessSubject = "Notificatie verzonden";

            /// <summary>
            /// The body of a delivered SMS.
            /// </summary>
            public const string SuccessBody = "Sms-notificatie succesvol verzonden.";

            /// <summary>
            /// The subject of an SMS that could not be delivered.
            /// </summary>
            public const string FailureSubject = "We konden uw notificatie niet afleveren.";

            /// <summary>
            /// The body of an SMS that could not be delivered.
            /// </summary>
            public const string FailureBody = "Het afleveren van een sms-bericht is niet gelukt. Controleer het telefoonnummer in uw profiel.";
        }

        /// <summary>
        /// The texts for an e-mail.
        /// </summary>
        public static class Email
        {
            /// <summary>
            /// The subject of a delivered e-mail.
            /// </summary>
            public const string SuccessSubject = "Notificatie verzonden";

            /// <summary>
            /// The body of a delivered e-mail.
            /// </summary>
            public const string SuccessBody = "E-mailnotificatie succesvol verzonden.";

            /// <summary>
            /// The subject of an e-mail that could not be delivered.
            /// </summary>
            public const string FailureSubject = "We konden uw notificatie niet afleveren.";

            /// <summary>
            /// The body of an e-mail that could not be delivered.
            /// </summary>
            public const string FailureBody = "Het afleveren van een e-mailbericht is niet gelukt. Controleer het e-mailadres in uw profiel.";
        }

        /// <summary>
        /// The texts for a letter.
        /// </summary>
        public static class Letter
        {
            /// <summary>
            /// The subject of a sent letter.
            /// </summary>
            public const string SuccessSubject = "Brief verzonden";

            /// <summary>
            /// The body of a sent letter.
            /// </summary>
            public const string SuccessBody = "De brief is verzonden.";

            /// <summary>
            /// The subject of a letter that could not be sent.
            /// </summary>
            public const string FailureSubject = "We konden uw brief niet versturen.";

            /// <summary>
            /// The body of a letter that could not be sent.
            /// </summary>
            public const string FailureBody = "Het versturen van de brief is niet gelukt.";
        }

        /// <summary>
        /// The texts for a message in the MijnOverheid Berichtenbox (MOBB).
        /// </summary>
        public static class Mobb
        {
            /// <summary>
            /// The subject of a message placed in the Berichtenbox.
            /// </summary>
            public const string SuccessSubject = "Bericht geplaatst";

            /// <summary>
            /// The body of a message placed in the Berichtenbox.
            /// </summary>
            public const string SuccessBody = "Het bericht staat in uw Berichtenbox van MijnOverheid.";

            /// <summary>
            /// The subject of a message that could not be placed in the Berichtenbox.
            /// </summary>
            public const string FailureSubject = "We konden uw bericht niet afleveren.";

            /// <summary>
            /// The body of a message that could not be placed in the Berichtenbox.
            /// </summary>
            public const string FailureBody = "Het bericht kon niet in uw Berichtenbox van MijnOverheid worden geplaatst.";

            /// <summary>
            /// Why a letter was not sent: an attachment could not be fetched, and a letter never goes out without its
            /// attachments. For the employee who follows it up, so it names the document. The body of the failed
            /// klantcontact of the letter itself, or added to the one of the failed delivery it should have followed.
            /// </summary>
            /// <remarks>
            ///   {0} - the UUID of the document (informatieobject).
            /// </remarks>
            public const string LetterNotSentAttachmentUnavailable =
                "De brief is niet verstuurd, omdat bijlage (informatieobject) {0} niet kon worden opgehaald " +
                "bij de Documenten API. Handmatige opvolging nodig.";
        }
    }
}
