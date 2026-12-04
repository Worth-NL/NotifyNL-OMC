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
            /// Why a letter was not sent: an attachment cannot be used, and a letter never goes out without its
            /// attachments. For the employee who follows it up, so it names the attachment and the reason. The body of
            /// the failed klantcontact of the letter itself, or added to the one of the failed delivery it should have
            /// followed.
            /// </summary>
            /// <remarks>
            ///   {0} - the attachment (<see cref="Attachments.Document"/> and the like); {1} - the reason.
            /// </remarks>
            public const string LetterNotSentAttachmentUnavailable =
                "De brief is niet verstuurd, omdat {0} niet kon worden gebruikt: {1}. Handmatige opvolging nodig.";

            /// <summary>
            /// Why a letter was not sent: the letter goes without an oplegbrief, so it is the Bericht's attachment itself,
            /// and the Bericht has none (#273). The body of the failed klantcontact of the letter itself, or added to the
            /// one of the failed delivery it should have followed.
            /// </summary>
            public const string LetterNotSentNoAttachment =
                "De brief is niet verstuurd, omdat het bericht geen bijlage heeft. Brieven worden zonder oplegbrief " +
                "verstuurd, dus de bijlage is de brief. Handmatige opvolging nodig.";

            /// <summary>
            /// Why a Bericht was not placed in the Berichtenbox: an attachment cannot be used, and a Bericht never goes
            /// out without its attachments. The body of its failed klantcontact, for the employee who follows it up.
            /// </summary>
            /// <remarks>
            ///   {0} - the attachment (<see cref="Attachments.Document"/> and the like); {1} - the reason.
            /// </remarks>
            public const string NotSentAttachmentUnavailable =
                "Het bericht is niet in de Berichtenbox geplaatst, omdat {0} niet kon worden gebruikt: {1}. " +
                "Handmatige opvolging nodig.";
        }

        /// <summary>
        /// How a klantcontact names an attachment of a Bericht that cannot be used, and why.
        /// </summary>
        public static class Attachments
        {
            /// <summary>
            /// An attachment by its document. {0} - the UUID of the document (informatieobject).
            /// </summary>
            public const string Document = "bijlage (informatieobject) {0}";

            /// <summary>
            /// An attachment by its place in the Bericht, when it names no document. {0} - its number, from 1.
            /// </summary>
            public const string Numbered = "bijlage {0} van het bericht";

            /// <summary>
            /// The attachment names no document: its URN is empty.
            /// </summary>
            public const string NoUrn = "de bijlage verwijst niet naar een informatieobject (geen URN)";

            /// <summary>
            /// The attachment's URN holds no document UUID. {0} - the URN.
            /// </summary>
            public const string UrnWithoutUuid = "de URN van de bijlage ({0}) bevat geen UUID van een informatieobject";

            /// <summary>
            /// The document has no content to send.
            /// </summary>
            public const string NoContent = "het document heeft geen inhoud in de Documenten API";

            /// <summary>
            /// The document has no file name, which the Berichtenbox needs.
            /// </summary>
            public const string NoFilename = "het document heeft geen bestandsnaam in de Documenten API";

            /// <summary>
            /// The document is not there (404, 410). {0} - the HTTP status code.
            /// </summary>
            public const string NotFound = "het document bestaat niet (meer) in de Documenten API (HTTP {0})";

            /// <summary>
            /// OMC may not read the document (401, 403), e.g. its vertrouwelijkheidaanduiding. {0} - the HTTP status code.
            /// </summary>
            public const string NoAccess = "er is geen toegang tot het document in de Documenten API (HTTP {0})";

            /// <summary>
            /// The Documenten API refused the request with another 4xx. {0} - the HTTP status code.
            /// </summary>
            public const string Refused = "de Documenten API weigerde het verzoek (HTTP {0})";

            /// <summary>
            /// The document's download link is not a URL.
            /// </summary>
            public const string DownloadLinkInvalid = "de downloadlink van het document is geen geldige URL";

            /// <summary>
            /// The Documenten API's answer could not be read.
            /// </summary>
            public const string ResponseUnreadable = "het antwoord van de Documenten API kon niet worden gelezen";

            /// <summary>
            /// The Documenten API answered with an error that may pass (5xx, 408, 429). {0} - the HTTP status code.
            /// </summary>
            public const string TemporaryError = "de Documenten API gaf een mogelijk tijdelijke fout (HTTP {0})";

            /// <summary>
            /// The Documenten API did not answer at all.
            /// </summary>
            public const string Unreachable = "de Documenten API was niet bereikbaar";
        }

        /// <summary>
        /// Why a notification did not reach the citizen: added to the body of a failed klantcontact as "Reden: ...".
        /// </summary>
        /// <remarks>
        ///   Written for the employee and the citizen who read the klantcontact, so they never name a system (#281). The
        ///   technical detail, such as the error a request returned, goes to the log only.
        /// </remarks>
        public static class Reasons
        {
            /// <summary>
            /// The e-mail address does not exist or cannot be reached ("permanent-failure").
            /// </summary>
            public const string PermanentFailure = "het e-mailadres bestaat niet of kan niet worden bereikt (permanente fout)";

            /// <summary>
            /// The mailbox was full or unreachable for a while ("temporary-failure").
            /// </summary>
            public const string TemporaryFailure = "de mailbox was tijdelijk niet bereikbaar (tijdelijke fout)";

            /// <summary>
            /// Sending failed on a technical error ("technical-failure").
            /// </summary>
            public const string TechnicalFailure = "er is een technische fout opgetreden bij het versturen";

            /// <summary>
            /// The notification was refused after it was accepted, e.g. a PDF that does not meet the letter specification
            /// ("validation-failed").
            /// </summary>
            public const string ValidationFailed = "de notificatie is afgekeurd (validatiefout)";

            /// <summary>
            /// The virus scan found a virus in an attachment ("virus-scan-failed").
            /// </summary>
            public const string VirusScanFailed = "er is een virus gevonden in een bijlage";

            /// <summary>
            /// Any other failed delivery status. {0} - the status.
            /// </summary>
            public const string OtherStatus = "bezorgstatus: {0}";

            /// <summary>
            /// The recipient has no e-mail address to send the notification to.
            /// </summary>
            public const string NoEmailAddress = "er is geen e-mailadres bekend om deze notificatie naar te versturen";

            /// <summary>
            /// The e-mail address was refused as invalid before anything was sent (#283).
            /// </summary>
            public const string InvalidEmailAddress = "het e-mailadres is ongeldig";

            /// <summary>
            /// Whether the notification was sent before could not be checked, so it was not sent (#247).
            /// </summary>
            public const string AlreadySentUnknown = "er kon niet worden nagegaan of deze notificatie al verstuurd was";

            /// <summary>
            /// Sending was refused or failed on a technical error.
            /// </summary>
            public const string NotSent = "de notificatie kon door een technische fout niet worden verstuurd";
        }
    }
}
