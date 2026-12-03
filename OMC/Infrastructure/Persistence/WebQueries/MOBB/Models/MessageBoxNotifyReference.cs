// © 2026, Worth Systems.

using System.Text.Json;
using System.Text.Json.Serialization;
using ZgwModels.Mapping.Models.Interfaces;

namespace WebQueries.MOBB.Models
{
    /// <summary>
    /// The set of data used to pass as a "reference" to "Notify NL" Web API service, for the MOBB / Berichtenbox scenario.
    /// </summary>
    /// <seealso cref="IJsonSerializable" />
    public struct MessageBoxNotifyReference : IJsonSerializable
    {
        /// <summary>
        /// The metadata of the CloudEvent that triggered this MOBB notification (see <see cref="EventMetadataOf"/>).
        /// </summary>
        /// <remarks>
        ///   Its "id" tells a redelivery of the same event (not sent again, #247) apart from a new event about the
        ///   same Bericht (sent). A reference from before #265 still holds the full CloudEvent and stays readable.
        /// </remarks>
        [JsonRequired]
        [JsonInclude]
        [JsonPropertyOrder(0)]
        public JsonElement CloudEvent { get; set; } = default;

        /// <summary>
        /// The UUID of the VTB message (Bericht) this notification was built from.
        /// </summary>
        [JsonRequired]
        [JsonInclude]
        [JsonPropertyOrder(1)]
        public Guid MessageId { get; set; } = Guid.Empty;

        /// <summary>
        /// The extracted GUID component from <see cref="ZgwModels.Mapping.Models.POCOs.OpenKlant.CommonPartyData.Uri"/>
        /// of the recipient, resolved from their BSN.
        /// </summary>
        [JsonRequired]
        [JsonInclude]
        [JsonPropertyOrder(2)]
        public Guid PartyId { get; set; } = Guid.Empty;

        /// <summary>
        /// The boolean flag indicating if it was sent to Logius Message Box.
        /// </summary>
        /// <remarks>
        ///   Not what drives the letter's "turn on the Berichtenbox" text: every fallback has this
        ///   <see langword="false"/>, also when the Berichtenbox failed for a technical reason or the berichttype is not
        ///   for the Berichtenbox at all. That is <see cref="GeenBerichtenbox"/> (#282).
        /// </remarks>
        [JsonRequired]
        [JsonInclude]
        [JsonPropertyOrder(3)]
        public bool Mobb { get; set; } = true;

        /// <summary>
        /// The boolean flag indicating a digitale-post (email) notification attempt failed before this
        /// send happened - only meaningful when this reference belongs to a letter fallback.
        /// </summary>
        /// <remarks>
        ///   Maps to the BPMN's "Was notificatie" flag on the email-failure contactmoment step, used to decide whether a
        ///   fallback letter template should include the "please fix your email address" text. Unlike
        ///   "Was voor MOBB", this genuinely cannot be derived from <see cref="Mobb"/> or the delivered
        ///   channel alone - it records a failed *prior* attempt on a different channel.
        /// </remarks>
        [JsonRequired]
        [JsonInclude]
        [JsonPropertyOrder(4)]
        public bool WasGefaaldeNotificatie { get; set; } = false;

        /// <summary>
        /// The Bericht's BerichtType (Open VTB), registered as the klantcontact's "hoofdOnderwerpType".
        /// </summary>
        /// <remarks>
        ///   Deliberately not [JsonRequired]: references minted before this field existed are still echoed back by
        ///   "Notify NL" on later delivery callbacks, and must keep deserializing.
        /// </remarks>
        [JsonInclude]
        [JsonPropertyOrder(5)]
        public Uri? MessageTypeUri { get; set; } = null;

        /// <summary>
        /// Whether this fallback follows a Berichtenbox delivery that Logius refused because the citizen has no active
        /// Berichtenbox or no subscription (<see cref="MessageBoxReasonCodes.NietActiefOfGeabonneerd"/>).
        /// </summary>
        /// <remarks>
        ///   Drives the letter's "wasMOBB": only then does the letter tell the citizen to turn on the Berichtenbox (#282).
        ///   Carried in the reference of the e-mail too, because the letter after a failed e-mail comes from the e-mail's
        ///   own delivery receipt.
        ///   <para>
        ///     Not written when <see langword="false"/>, so every other reference stays exactly what it was before this
        ///     field existed: "Notify NL" matches references exactly to find an earlier send (#247). Not [JsonRequired],
        ///     so older references keep deserializing (as <see langword="false"/>).
        ///   </para>
        /// </remarks>
        [JsonInclude]
        [JsonPropertyOrder(6)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool GeenBerichtenbox { get; set; } = false;

        /// <summary>
        /// The id "Notify NL" gave this notification, filled in from the delivery receipt - never sent to "Notify NL".
        /// </summary>
        /// <remarks>
        ///   Written into the klantcontact's metadata, so a retried or duplicate delivery receipt finds the klantcontact
        ///   it already wrote instead of writing a second one. [JsonIgnore], because the reference handed to
        ///   "Notify NL" has to stay the same on every delivery of a notification (#247).
        /// </remarks>
        [JsonIgnore]
        public Guid NotifyNotificationId { get; set; } = Guid.Empty;

        /// <summary>
        /// The status "Notify NL" reported in the delivery receipt (e.g. "permanent-failure"), filled in from the receipt
        /// - never sent to "Notify NL".
        /// </summary>
        /// <remarks>
        ///   Written into the klantcontact's metadata as "notifyStatus". [JsonIgnore] for the same reason as
        ///   <see cref="NotifyNotificationId"/>.
        /// </remarks>
        [JsonIgnore]
        public string? NotifyStatus { get; set; } = null;

        /// <summary>
        /// The "detailed_status_code" of the delivery receipt: for a Berichtenbox message, Logius' VerwerkingsCode (see
        /// <see cref="MessageBoxReasonCodes"/>). Filled in from the receipt - never sent to "Notify NL".
        /// </summary>
        /// <remarks>
        ///   Written into the klantcontact's metadata as "notifyReden". [JsonIgnore] for the same reason as
        ///   <see cref="NotifyNotificationId"/>.
        /// </remarks>
        [JsonIgnore]
        public string? NotifyReason { get; set; } = null;

        /// <summary>
        /// The <see cref="NotifyNotificationId"/> of a failed klantcontact for a Bericht that never reached "Notify NL"
        /// (#271), which therefore has no id of its own.
        /// </summary>
        /// <remarks>
        ///   The klantcontact is looked up by partij, Bericht and kanaal before this id is compared, so one fixed value
        ///   is enough for a redelivered CloudEvent to find the failed klantcontact it already wrote, instead of writing
        ///   a second one.
        /// </remarks>
        public static readonly Guid NotSentNotificationId = Guid.AllBitsSet;

        /// <summary>
        /// Initializes a new instance of the <see cref="MessageBoxNotifyReference"/> struct.
        /// </summary>
        public MessageBoxNotifyReference()
        {
        }

        /// <summary>
        /// The CloudEvent attributes kept in the reference; everything else is left out.
        /// </summary>
        private static readonly string[] s_eventMetadata = ["specversion", "id", "source", "type", "subject", "time"];

        /// <summary>
        /// Only the metadata of a CloudEvent, as kept in <see cref="CloudEvent"/>.
        /// </summary>
        /// <remarks>
        ///   The reference goes to "Notify NL", and the event's "data" holds the Bericht's "ontvanger" (the citizen's
        ///   BSN) and "onderwerp". OMC never reads "data": it fetches the Bericht itself. An allowlist, so a new
        ///   attribute or extension Open VTB adds later is left out as well.
        /// </remarks>
        public static JsonElement EventMetadataOf(JsonElement cloudEvent)
        {
            if (cloudEvent.ValueKind != JsonValueKind.Object)
            {
                return cloudEvent;
            }

            Dictionary<string, JsonElement> metadata = [];
            foreach (string name in s_eventMetadata)
            {
                if (cloudEvent.TryGetProperty(name, out JsonElement value))
                {
                    metadata[name] = value;
                }
            }

            return JsonSerializer.SerializeToElement(metadata);
        }
    }
}
