// © 2024, Worth Systems.

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using JetBrains.Annotations;
using ZgwModels.Mapping.Enums.NotifyNL;
using ZgwModels.Mapping.Models.Interfaces;

namespace ZgwModels.Mapping.Models.POCOs.NotifyNL
{
    /// <summary>
    /// The delivery receipt coming from "Notify" Web API service.
    /// </summary>
    /// <remarks>
    /// When you send an email or text message, "Notify" will send a receipt to your callback URL with the status of the message.
    /// This is an automated method to get the status of messages. The callback message is formatted in JSON. All the values are
    /// strings, apart from the template version, which is a number.
    /// <para>
    ///   Source:
    ///
    ///   <code>
    ///     https://docs.notifications.service.gov.uk/rest-api.html#delivery-receipts
    ///   </code> 
    /// </para>
    /// </remarks>
    public struct DeliveryReceipt : IJsonSerializable
    {
        /// <summary>
        /// The default <see cref="DeliveryReceipt"/>.
        /// </summary>
        public static DeliveryReceipt Default { get; } = new();

        /// <summary>
        /// The "Notify" ID for the status receipts.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("id")]
        [JsonPropertyOrder(0)]
        public Guid Id { get; set; }

        /// <summary>
        /// The reference sent by the "Notify" Web API service.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("reference")]
        [JsonPropertyOrder(1)]
        public string? Reference { get; set; }

        /// <summary>
        /// The email address or phone number of the recipient.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("to")]
        [JsonPropertyOrder(2)]
        public string Recipient { get; set; } = string.Empty;

        /// <summary>
        /// The status of the notification.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("status")]
        [JsonPropertyOrder(3)]
        public DeliveryStatuses Status { get; set; }

        /// <summary>
        /// The time when the "Notify" Web API service sent the request.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("created_at")]
        [JsonPropertyOrder(4)]
        public DateTime CreatedAt { [UsedImplicitly] get; set; }

        /// <summary>
        /// The last time when the status of the notification was updated.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("completed_at")]
        [JsonPropertyOrder(5)]
        public DateTime CompletedAt { [UsedImplicitly] get; set; }

        /// <summary>
        /// The time when the notification was sent.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("sent_at")]
        [JsonPropertyOrder(6)]
        public DateTime SentAt { [UsedImplicitly] get; set; }

        /// <summary>
        /// The notification type.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("notification_type")]
        [JsonPropertyOrder(7)]
        public NotificationTypes Type { get; set; }

        /// <summary>
        /// The ID of the template that was used.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("template_id")]
        [JsonPropertyOrder(8)]
        public Guid TemplateId { [UsedImplicitly] get; set; }

        /// <summary>
        /// The version number of the template that was used.
        /// </summary>
        [Required]
        [JsonRequired]
        [JsonPropertyName("template_version")]
        [JsonPropertyOrder(9)]
        public int TemplateVersion { [UsedImplicitly] get; set; }

        /// <summary>
        /// Why the notification has its <see cref="Status"/>, when "Notify NL" knows: for a Berichtenbox message, the
        /// VerwerkingsCode Logius answered with (e.g. "NietActiefOfGeabonneerd", "BerichtBestaatAl", "Verwerkt").
        /// </summary>
        /// <remarks>
        ///   Optional: <see langword="null"/> when there is no reason, and absent from receipts of "Notify NL" versions
        ///   before it was added. Only meaningful together with <see cref="Status"/>: a message delivered with a warning
        ///   is <see cref="DeliveryStatuses.Delivered"/> with a code other than "Verwerkt".
        /// </remarks>
        [JsonPropertyName("detailed_status_code")]
        [JsonPropertyOrder(10)]
        public string? DetailedStatusCode { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="DeliveryReceipt"/> struct.
        /// </summary>
        public DeliveryReceipt()
        {
        }
    }
}