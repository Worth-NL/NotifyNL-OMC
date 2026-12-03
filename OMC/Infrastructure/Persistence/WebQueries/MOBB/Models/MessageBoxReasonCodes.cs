// © 2026, Worth Systems.

namespace WebQueries.MOBB.Models
{
    /// <summary>
    /// The Logius VerwerkingsCodes that het OMC acts on, as "Notify NL" passes them on in the "detailed_status_code" of a
    /// Berichtenbox delivery receipt.
    /// </summary>
    /// <remarks>
    ///   Only meaningful when the receipt says the Bericht was not delivered: whether it was is decided by the status,
    ///   never by the code (a Bericht delivered with a warning has a code other than "Verwerkt"). Every other code, and
    ///   no code, is a failed delivery like any other.
    /// </remarks>
    public static class MessageBoxReasonCodes
    {
        /// <summary>
        /// The citizen has no active Berichtenbox, or no subscription to this organisation: no failed klantcontact, the
        /// Bericht goes on to the next channel.
        /// </summary>
        public const string NietActiefOfGeabonneerd = "NietActiefOfGeabonneerd";

        /// <summary>
        /// A Bericht with the same BerichtID was already delivered: the citizen has it, so nothing more is done.
        /// </summary>
        public const string BerichtBestaatAl = "BerichtBestaatAl";
    }
}
