// © 2026, Worth Systems.

using Common.Constants;
using Common.Extensions;
using Common.Settings.Configuration;
using Common.Tests.Utilities._TestHelpers;
using EventsHandler.Services.Responding;
using EventsHandler.Services.Responding.v2;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using System.Net;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataSending.Interfaces;
using WebQueries.DataSending.Models.DTOs;
using WebQueries.DataSending.Models.Reponses;
using WebQueries.Exceptions;
using WebQueries.MOBB.Interfaces;
using WebQueries.Print.Interfaces;
using WebQueries.MOBB.Models;
using WebQueries.Producten.Models;
using WebQueries.Register;
using WebQueries.Register.Interfaces;
using WebQueries.Tracing;
using ZgwModels.Enums;
using ZgwModels.Mapping.Enums.NotificatieApi;
using ZgwModels.Mapping.Enums.NotifyNL;
using ZgwModels.Mapping.Models.POCOs.NotifyNL;
using ZgwModels.Mapping.Models.POCOs.OpenVtb;
using ZgwModels.Serialization.Interfaces;

namespace EventsHandler.Tests.Unit.Services.Responding.v2
{
    [TestFixture]
    public sealed class NotifyCallbackResponderTests
    {
        private Mock<ISerializationService> _mockedSerializer = null!;
        private Mock<ITelemetryService> _mockedTelemetry = null!;
        private Mock<INotifyService<NotifyData>> _mockedNotifyService = null!;
        private Mock<IMessageBoxScenario> _mockedMessageBoxScenario = null!;
        private Mock<IPrintScenario> _mockedPrintScenario = null!;
        private TraceEmitter _traceEmitter = null!;

        private GeneralResponder _responder = null!;

        [SetUp]
        public void InitializeTests()
        {
            this._mockedSerializer = new Mock<ISerializationService>(MockBehavior.Strict);
            this._mockedTelemetry = new Mock<ITelemetryService>(MockBehavior.Strict);
            this._mockedNotifyService = new Mock<INotifyService<NotifyData>>(MockBehavior.Strict);
            this._mockedMessageBoxScenario = new Mock<IMessageBoxScenario>(MockBehavior.Strict);
            this._mockedPrintScenario = new Mock<IPrintScenario>(MockBehavior.Strict);

            this._mockedNotifyService
                .Setup(mock => mock.GetNotificationDataAsync(It.IsAny<NotifyData>(), It.IsAny<Guid>()))
                .ReturnsAsync(NotificationData.Failure("not needed for this test"));

            // A delivered Berichtenbox receipt fetches the Bericht again for its klantcontact (#280)
            this._mockedMessageBoxScenario
                .Setup(mock => mock.GetMessageAsync(It.IsAny<Guid>()))
                .ReturnsAsync(new VtbMessage { Subject = BerichtSubject, MessageText = BerichtText });

            OmcConfiguration configuration = ConfigurationHandler.GetOmcConfigurationWith(
                ConfigurationHandler.TestLoaderTypesSetup.BothValid_v2);

            this._traceEmitter = new TraceEmitter();

            this._responder = new NotifyCallbackResponder(
                configuration,
                this._mockedSerializer.Object,
                this._mockedTelemetry.Object,
                this._mockedNotifyService.Object,
                this._mockedMessageBoxScenario.Object,
                this._mockedPrintScenario.Object,
                this._traceEmitter);
        }

        #region Test data
        private const string BerichtSubject = "Uw aanvraag is ontvangen";
        private const string BerichtText = "We hebben uw aanvraag ontvangen en nemen binnen 8 weken een besluit.";
        private const string NotifyPlaceholder = "NotifyNL heeft geen inzicht in de inhoud van berichtenboxberichten";

        private static readonly Guid s_messageId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        private static readonly Guid s_partyId = Guid.Parse("44444444-4444-4444-4444-444444444444");

        /// <summary>
        /// A real GZip-compressed reference containing a "MessageId" property, so that the (non-mockable)
        /// raw JSON peek in <see cref="GeneralResponder.IsMessageBoxCallbackAsync"/> recognizes it as a
        /// MOBB / Berichtenbox reference. The actual deserialized shape is controlled separately via the
        /// mocked <see cref="ISerializationService.Deserialize{TModel}"/>.
        /// </summary>
        private static readonly string s_compressedMessageBoxReference =
            $"{{\"MessageId\":\"{s_messageId}\"}}".CompressGZipAsync(CancellationToken.None).GetAwaiter().GetResult();

        /// <summary>
        /// A real GZip-compressed reference WITHOUT a "MessageId" property, representing the standard
        /// (non-MOBB) <see cref="NotifyReference"/> shape - used to confirm the original callback path is
        /// still taken when a callback isn't for the MOBB / Berichtenbox scenario.
        /// </summary>
        private static readonly string s_compressedStandardReference =
            "{}".CompressGZipAsync(CancellationToken.None).GetAwaiter().GetResult();
        #endregion

        private static DeliveryReceipt BuildDeliveryReceipt(
            string reference, DeliveryStatuses status, NotificationTypes type, string? detailedStatusCode = null)
        {
            return new DeliveryReceipt
            {
                Id = Guid.NewGuid(),
                Reference = reference,
                Recipient = "citizen@example.com",
                Status = status,
                Type = type,
                DetailedStatusCode = detailedStatusCode
            };
        }

        [TestCase(NotificationTypes.Mobb, NotifyMethods.Mobb)]
        [TestCase(NotificationTypes.Email, NotifyMethods.Email)]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_Failure_InvokesFallback_WithReportedChannel(
            NotificationTypes callbackType, NotifyMethods expectedChannel)
        {
            // Arrange
            var reference = new MessageBoxNotifyReference { MessageId = s_messageId, PartyId = s_partyId };

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedMessageBoxReference, DeliveryStatuses.PermanentFailure, callbackType));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<MessageBoxNotifyReference>(It.IsAny<object>()))
                .Returns(reference);

            this._mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            this._mockedMessageBoxScenario
                .Setup(mock => mock.HandleDeliveryFailureAsync(It.IsAny<MessageBoxNotifyReference>(), expectedChannel))
                .ReturnsAsync(HttpRequestResponse.Success("fallback attempted"));

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.InstanceOf<ObjectResult>());

                this._mockedMessageBoxScenario.Verify(mock => mock.HandleDeliveryFailureAsync(
                    It.IsAny<MessageBoxNotifyReference>(), expectedChannel), Times.Once);
            });
        }

        private void ArrangeMessageBoxCallback(
            NotificationTypes callbackType, DeliveryStatuses status, List<string> calls,
            Func<Task<HttpRequestResponse>>? fallback = null, bool registrationSucceeds = true, string? detailedStatusCode = null)
        {
            var reference = new MessageBoxNotifyReference { MessageId = s_messageId, PartyId = s_partyId };

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedMessageBoxReference, status, callbackType, detailedStatusCode));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<MessageBoxNotifyReference>(It.IsAny<object>()))
                .Returns(reference);

            this._mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .Callback<MessageBoxNotifyReference, NotifyMethods, string, string[]>((_, _, _, messages) =>
                {
                    calls.Add("register");
                    this._reportedMessages = messages;
                })
                .ReturnsAsync(registrationSucceeds
                    ? HttpRequestResponse.Success("contactmoment created")
                    : HttpRequestResponse.Failure("OpenKlant unavailable"));

            this._mockedMessageBoxScenario
                .Setup(mock => mock.HandleDeliveryFailureAsync(It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>()))
                .Returns(() =>
                {
                    calls.Add("fallback");
                    return fallback?.Invoke() ?? Task.FromResult(HttpRequestResponse.Success("fallback sent"));
                });


        }

        #region UX messages
        [TestCase(FeedbackTypes.Success, NotifyMethods.Email, UxMessages.Email.SuccessSubject, UxMessages.Email.SuccessBody)]
        [TestCase(FeedbackTypes.Failure, NotifyMethods.Email, UxMessages.Email.FailureSubject, UxMessages.Email.FailureBody)]
        [TestCase(FeedbackTypes.Success, NotifyMethods.Sms, UxMessages.Sms.SuccessSubject, UxMessages.Sms.SuccessBody)]
        [TestCase(FeedbackTypes.Failure, NotifyMethods.Sms, UxMessages.Sms.FailureSubject, UxMessages.Sms.FailureBody)]
        [TestCase(FeedbackTypes.Success, NotifyMethods.Letter, UxMessages.Letter.SuccessSubject, UxMessages.Letter.SuccessBody)]
        [TestCase(FeedbackTypes.Failure, NotifyMethods.Letter, UxMessages.Letter.FailureSubject, UxMessages.Letter.FailureBody)]
        [TestCase(FeedbackTypes.Success, NotifyMethods.Mobb, UxMessages.Mobb.SuccessSubject, UxMessages.Mobb.SuccessBody)]
        [TestCase(FeedbackTypes.Failure, NotifyMethods.Mobb, UxMessages.Mobb.FailureSubject, UxMessages.Mobb.FailureBody)]
        public void DetermineUserMessage_NoSubjectOrBodyFromNotify_UsesTheFixedTextsOfTheChannel(
            FeedbackTypes feedbackType, NotifyMethods notificationMethod, string expectedSubject, string expectedBody)
        {
            // Act
            string subject = NotifyCallbackResponder.DetermineUserMessageSubject(feedbackType, notificationMethod, string.Empty);
            string body = NotifyCallbackResponder.DetermineUserMessageBody(feedbackType, notificationMethod, string.Empty);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(subject, Is.EqualTo(expectedSubject).And.Not.Empty);
                Assert.That(body, Is.EqualTo(expectedBody).And.Not.Empty);
            });
        }

        [TestCase(NotifyMethods.Email)]
        [TestCase(NotifyMethods.Sms)]
        [TestCase(NotifyMethods.Letter)]
        [TestCase(NotifyMethods.Mobb)]
        public void DetermineUserMessage_Success_KeepsTheSubjectAndBodyFromNotify(NotifyMethods notificationMethod)
        {
            // Act
            string subject = NotifyCallbackResponder.DetermineUserMessageSubject(FeedbackTypes.Success, notificationMethod, "Onderwerp");
            string body = NotifyCallbackResponder.DetermineUserMessageBody(FeedbackTypes.Success, notificationMethod, "Inhoud");

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(subject, Is.EqualTo("Onderwerp"));
                Assert.That(body, Is.EqualTo("Inhoud"));
            });
        }

        [TestCase(NotifyMethods.Sms, UxMessages.Sms.SuccessSubject, UxMessages.Sms.SuccessBody)]
        [TestCase(NotifyMethods.Email, UxMessages.Email.SuccessSubject, UxMessages.Email.SuccessBody)]
        public void DetermineUserMessage_Success_NullSubjectOrBodyFromNotify_UsesTheFixedTextsOfTheChannel(
            NotifyMethods notificationMethod, string expectedSubject, string expectedBody)
        {
            // NOTE: Notify NL returns "subject": null for an SMS, not an empty string.

            // Act
            string subject = NotifyCallbackResponder.DetermineUserMessageSubject(FeedbackTypes.Success, notificationMethod, null!);
            string body = NotifyCallbackResponder.DetermineUserMessageBody(FeedbackTypes.Success, notificationMethod, null!);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(subject, Is.EqualTo(expectedSubject));
                Assert.That(body, Is.EqualTo(expectedBody));
            });
        }

        [Test]
        public void DetermineUserMessage_FailedLetter_UsesTheLetterSubjectAsSubject()
        {
            // Act
            string subject = NotifyCallbackResponder.DetermineUserMessageSubject(FeedbackTypes.Failure, NotifyMethods.Letter, "Onderwerp");

            // Assert
            Assert.That(subject, Is.EqualTo(UxMessages.Letter.FailureSubject));
        }
        #endregion

        private string[]? _reportedMessages;

        // NOTE: A failed letter has no channel left, so its fallback reports Failure ("false") - see
        //       MessageBoxScenarioImplementationTests.
        [TestCase(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, "true")]   // e-mail or letter handed to Notify NL
        [TestCase(NotificationTypes.Email, DeliveryStatuses.PermanentFailure, "true")]  // the letter handed to Notify NL
        [TestCase(NotificationTypes.Mobb, DeliveryStatuses.Delivered, "false")]
        [TestCase(NotificationTypes.Email, DeliveryStatuses.Delivered, "false")]
        [TestCase(NotificationTypes.Letter, DeliveryStatuses.Delivered, "false")]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_PassesVerdereActieOndernomen_ByWhetherTheNextChannelWasSent(
            NotificationTypes callbackType, DeliveryStatuses status, string expectedFurtherActionTaken)
        {
            // Arrange
            ArrangeMessageBoxCallback(callbackType, status, []);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo(expectedFurtherActionTaken));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_FallbackFailsOnTheSpot_RegistersNoFurtherAction()
        {
            // Arrange: e.g. no BRP address, or Notify NL refusing the letter - nothing more is coming for this Bericht
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, [],
                fallback: () => Task.FromResult(HttpRequestResponse.Failure("BRP returned no usable address")));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert: "false" is the record that calls for manual follow-up
            Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo("false"));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_FallbackThrows_RegistersNoFurtherAction()
        {
            // Arrange
            ArrangeMessageBoxCallback(NotificationTypes.Email, DeliveryStatuses.PermanentFailure, [],
                fallback: () => throw new HttpRequestException("OpenVTB unavailable"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo("false"));
        }

        [TestCase(HttpStatusCode.BadGateway, false, "de Documenten API gaf een mogelijk tijdelijke fout (HTTP 502)")]
        [TestCase(HttpStatusCode.NotFound, true, "het document bestaat niet (meer) in de Documenten API (HTTP 404)")]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_AttachmentUnavailable_NamesTheDocumentInTheKlantcontact(
            HttpStatusCode statusCode, bool isPermanent, string reason)
        {
            // NOTE: No letter without its attachment: the klantcontact says why and which document, for manual follow-up (#271).

            // Arrange
            Guid documentUuid = Guid.Parse("55555555-5555-5555-5555-555555555555");
            ArrangeMessageBoxCallback(NotificationTypes.Email, DeliveryStatuses.PermanentFailure, [],
                fallback: () => throw new AttachmentUnavailableException(
                    documentUuid, new HttpRequestException(statusCode.ToString(), null, statusCode), isPermanent));

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                string? body = this._reportedMessages?.ElementAtOrDefault(1);

                Assert.That(body, Does.StartWith(UxMessages.Email.FailureBody));
                Assert.That(body, Does.EndWith(
                    $"Vervolg: De brief is niet verstuurd, omdat bijlage (informatieobject) {documentUuid} niet kon worden gebruikt: {reason}. Handmatige opvolging nodig."));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo("false"));

                // The registration succeeded, so Notify NL does not retry the callback
                Assert.That((result as ObjectResult)?.StatusCode, Is.Not.EqualTo(StatusCodes.Status500InternalServerError));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_LetterNotSent_SaysWhyInTheKlantcontact()
        {
            // NOTE: E.g. a letter without an oplegbrief for a Bericht without attachments (#273)

            // Arrange
            ArrangeMessageBoxCallback(NotificationTypes.Email, DeliveryStatuses.PermanentFailure, [],
                fallback: () => throw new LetterNotSentException("Letter not sent.", UxMessages.Mobb.LetterNotSentNoAttachment));

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                string? body = this._reportedMessages?.ElementAtOrDefault(1);

                Assert.That(body, Does.StartWith(UxMessages.Email.FailureBody));
                Assert.That(body, Does.EndWith($"Vervolg: {UxMessages.Mobb.LetterNotSentNoAttachment}"));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo("false"));  // verdereActieOndernomen

                // The registration succeeded, so Notify NL does not retry the callback
                Assert.That((result as ObjectResult)?.StatusCode, Is.Not.EqualTo(StatusCodes.Status500InternalServerError));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_OtherFallbackFailure_AddsNoFollowUpNote()
        {
            // Arrange
            ArrangeMessageBoxCallback(NotificationTypes.Email, DeliveryStatuses.PermanentFailure, [],
                fallback: () => throw new HttpRequestException("OpenVTB unavailable"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.That(this._reportedMessages?.ElementAtOrDefault(1), Is.EqualTo(UxMessages.Email.FailureBody));
        }

        [Test]
        public void AppendFollowUpNote_LongBody_CutsTheBody_KeepsTheNoteWhole()
        {
            // Arrange
            string body = new('x', ContactMomentContent.MaxLength);
            const string note = "Vervolg: handmatige opvolging nodig.";

            // Act
            string result = NotifyCallbackResponder.AppendFollowUpNote(body, note);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result, Has.Length.LessThanOrEqualTo(ContactMomentContent.MaxLength));
                Assert.That(result, Does.EndWith($"\n\n{note}"));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_Failure_RunsTheFallbackBeforeRegistering()
        {
            // Arrange
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, calls);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert: the contactmoment can only say whether further action was taken once it was attempted
            Assert.That(calls, Is.EqualTo(new[] { "fallback", "register" }));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_RegistrationFails_Returns500_SoNotifyRetriesTheCallback()
        {
            // Arrange: the retry is safe - the fallback finds its own earlier send and does not send again (#247)
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, [], registrationSucceeds: false);

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.That((result as ObjectResult)?.StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_HandsTheReceiptsNotifyIdToTheRegistration()
        {
            // Arrange: the klantcontact carries the Notify NL id, so a retried receipt finds it instead of writing another
            var reference = new MessageBoxNotifyReference { MessageId = s_messageId, PartyId = s_partyId };
            DeliveryReceipt receipt = BuildDeliveryReceipt(s_compressedMessageBoxReference, DeliveryStatuses.Delivered, NotificationTypes.Mobb);

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(receipt);
            this._mockedSerializer
                .Setup(mock => mock.Deserialize<MessageBoxNotifyReference>(It.IsAny<object>()))
                .Returns(reference);

            MessageBoxNotifyReference registered = default;
            this._mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .Callback<MessageBoxNotifyReference, NotifyMethods, string, string[]>((registeredReference, _, _, _) => registered = registeredReference)
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.That(registered.NotifyNotificationId, Is.EqualTo(receipt.Id));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_Success_DoesNotInvokeFallback()
        {
            // Arrange
            var reference = new MessageBoxNotifyReference { MessageId = s_messageId, PartyId = s_partyId };

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedMessageBoxReference, DeliveryStatuses.Delivered, NotificationTypes.Mobb));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<MessageBoxNotifyReference>(It.IsAny<object>()))
                .Returns(reference);

            this._mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            this._mockedMessageBoxScenario.Verify(mock => mock.HandleDeliveryFailureAsync(
                It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>()), Times.Never);
        }

        #region Logius' reason in the delivery receipt (#262)
        [Test]
        public async Task HandleNotifyCallbackAsync_MobbNietActiefOfGeabonneerd_StartsTheNextChannel_RegistersNoKlantcontact()
        {
            // Arrange
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, calls,
                detailedStatusCode: MessageBoxReasonCodes.NietActiefOfGeabonneerd);

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert: no Berichtenbox is not a failed contact; the next channel registers its own klantcontact
            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(new[] { "fallback" }));
                Assert.That((result as ObjectResult)?.StatusCode, Is.EqualTo(StatusCodes.Status201Created));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MobbNietActiefOfGeabonneerd_NextChannelNotStarted_StillRegistersTheFailedKlantcontact()
        {
            // Arrange: e.g. no BRP address - without a klantcontact nothing would show the citizen got nothing
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, calls,
                fallback: () => Task.FromResult(HttpRequestResponse.Failure("BRP returned no usable address")),
                detailedStatusCode: MessageBoxReasonCodes.NietActiefOfGeabonneerd);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert: the fallback runs once, then the failed klantcontact for manual follow-up
            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(new[] { "fallback", "register" }));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(2), Is.EqualTo("false"));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo("false"));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MobbBerichtBestaatAl_NoFallback_NoKlantcontact()
        {
            // Arrange
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, calls,
                detailedStatusCode: MessageBoxReasonCodes.BerichtBestaatAl);

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert: the citizen already has the Bericht
            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.Empty);
                Assert.That((result as ObjectResult)?.StatusCode, Is.EqualTo(StatusCodes.Status201Created));
            });
        }

        [TestCase("OinInCPAKomtNietOvereenMetOinInBericht")]
        [TestCase("TechnischProbleem")]
        [TestCase("BerichtTypeNietOndersteund")]
        [TestCase("ebms-delivery-failed")]
        [TestCase(null)]
        public async Task HandleNotifyCallbackAsync_MobbFailure_AnyOtherReason_StartsTheNextChannel_AndRegistersAFailedKlantcontact(
            string? detailedStatusCode)
        {
            // Arrange
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.PermanentFailure, calls,
                detailedStatusCode: detailedStatusCode);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(new[] { "fallback", "register" }));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(2), Is.EqualTo("false"));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(4), Is.EqualTo("true"));
            });
        }

        [TestCase("Verwerkt")]
        [TestCase("VerwerktMetWaarschuwing")]
        [TestCase(MessageBoxReasonCodes.NietActiefOfGeabonneerd)]
        [TestCase(MessageBoxReasonCodes.BerichtBestaatAl)]
        public async Task HandleNotifyCallbackAsync_MobbDelivered_WhateverTheReason_RegistersASuccessfulKlantcontact(string detailedStatusCode)
        {
            // Arrange: the status decides; e.g. a Bericht delivered with a warning ("PDF niet ondersteund")
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.Delivered, calls,
                detailedStatusCode: detailedStatusCode);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(calls, Is.EqualTo(new[] { "register" }));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(2), Is.EqualTo("true"));
            });
        }

        [TestCase(MessageBoxReasonCodes.NietActiefOfGeabonneerd)]
        [TestCase(MessageBoxReasonCodes.BerichtBestaatAl)]
        public async Task HandleNotifyCallbackAsync_FailedEmailFallback_LogiusReasonsDoNotApply_RegistersAFailedKlantcontact(string detailedStatusCode)
        {
            // Arrange: Logius' reasons are about the Berichtenbox only
            List<string> calls = [];
            ArrangeMessageBoxCallback(NotificationTypes.Email, DeliveryStatuses.PermanentFailure, calls,
                detailedStatusCode: detailedStatusCode);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.That(calls, Is.EqualTo(new[] { "fallback", "register" }));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_HandsTheReceiptsStatusAndReasonToTheRegistration()
        {
            // Arrange
            var reference = new MessageBoxNotifyReference { MessageId = s_messageId, PartyId = s_partyId };

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedMessageBoxReference, DeliveryStatuses.PermanentFailure,
                    NotificationTypes.Mobb, "OinInCPAKomtNietOvereenMetOinInBericht"));
            this._mockedSerializer
                .Setup(mock => mock.Deserialize<MessageBoxNotifyReference>(It.IsAny<object>()))
                .Returns(reference);
            this._mockedMessageBoxScenario
                .Setup(mock => mock.HandleDeliveryFailureAsync(It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>()))
                .ReturnsAsync(HttpRequestResponse.Success("fallback sent"));

            MessageBoxNotifyReference registered = default;
            this._mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .Callback<MessageBoxNotifyReference, NotifyMethods, string, string[]>((registeredReference, _, _, _) => registered = registeredReference)
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(registered.NotifyStatus, Is.EqualTo("permanent-failure"));
                Assert.That(registered.NotifyReason, Is.EqualTo("OinInCPAKomtNietOvereenMetOinInBericht"));
            });
        }
        #endregion

        #region The klantcontact of a delivered Berichtenbox bericht (#280)
        private void ArrangeNotifyReturns(string subject, string body)
        {
            this._mockedNotifyService
                .Setup(mock => mock.GetNotificationDataAsync(It.IsAny<NotifyData>(), It.IsAny<Guid>()))
                .ReturnsAsync(NotificationData.Success(new Notify.Models.Notification { subject = subject, body = body }));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MobbDelivered_UsesTheSubjectAndTextOfTheBericht_NotNotifysPlaceholder()
        {
            // Arrange: Notify NL does not keep the content of a Berichtenbox message
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.Delivered, []);
            ArrangeNotifyReturns(BerichtSubject, NotifyPlaceholder);

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(this._reportedMessages?.ElementAtOrDefault(0), Is.EqualTo(BerichtSubject));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(1), Is.EqualTo(BerichtText));

                this._mockedMessageBoxScenario.Verify(mock => mock.GetMessageAsync(s_messageId), Times.Once);
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MobbDelivered_BerichtCannotBeFetched_RegistersTheFixedTexts()
        {
            // Arrange
            ArrangeMessageBoxCallback(NotificationTypes.Mobb, DeliveryStatuses.Delivered, []);
            ArrangeNotifyReturns(BerichtSubject, NotifyPlaceholder);

            this._mockedMessageBoxScenario
                .Setup(mock => mock.GetMessageAsync(It.IsAny<Guid>()))
                .ThrowsAsync(new HttpRequestException("Open VTB unavailable"));

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert: the klantcontact is still registered, without Notify NL's placeholder
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.InstanceOf<ObjectResult>());
                Assert.That(((ObjectResult)result).StatusCode, Is.EqualTo(StatusCodes.Status201Created));

                Assert.That(this._reportedMessages?.ElementAtOrDefault(0), Is.EqualTo(UxMessages.Mobb.SuccessSubject));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(1), Is.EqualTo(UxMessages.Mobb.SuccessBody));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_MobbFallbackEmailDelivered_KeepsTheBodyFromNotify_WithoutFetchingTheBericht()
        {
            // Arrange: for an e-mail, Notify NL does keep what was sent
            ArrangeMessageBoxCallback(NotificationTypes.Email, DeliveryStatuses.Delivered, []);
            ArrangeNotifyReturns("E-mail onderwerp", "E-mail inhoud");

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(this._reportedMessages?.ElementAtOrDefault(0), Is.EqualTo("E-mail onderwerp"));
                Assert.That(this._reportedMessages?.ElementAtOrDefault(1), Is.EqualTo("E-mail inhoud"));

                this._mockedMessageBoxScenario.Verify(mock => mock.GetMessageAsync(It.IsAny<Guid>()), Times.Never);
            });
        }
        #endregion

        [Test]
        public async Task HandleNotifyCallbackAsync_MessageBoxCallback_FallbackThrows_DoesNotPropagate_StillReturnsTelemetryResult()
        {
            // Arrange
            var reference = new MessageBoxNotifyReference { MessageId = s_messageId, PartyId = s_partyId };

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedMessageBoxReference, DeliveryStatuses.TechnicalFailure, NotificationTypes.Mobb));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<MessageBoxNotifyReference>(It.IsAny<object>()))
                .Returns(reference);

            this._mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            this._mockedMessageBoxScenario
                .Setup(mock => mock.HandleDeliveryFailureAsync(It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>()))
                .ThrowsAsync(new InvalidOperationException("simulated fallback crash"));

            // Act
            IActionResult result = await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert - the callback's own HTTP response must still reflect the (successful) contactmoment registration
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.InstanceOf<ObjectResult>());

                var objectResult = (ObjectResult)result;
                Assert.That(objectResult.StatusCode, Is.EqualTo(StatusCodes.Status201Created));
            });
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_NonMessageBoxCallback_UsesOriginalPath_NeverTouchesMessageBoxScenario()
        {
            // Arrange - a "standard" reference has no "MessageId" property, so IsMessageBoxCallbackAsync's raw peek returns false
            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedStandardReference, DeliveryStatuses.Delivered, NotificationTypes.Email));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<NotifyReference>(It.IsAny<object>()))
                .Returns(new NotifyReference());

            this._mockedTelemetry
                .Setup(mock => mock.ReportCompletionAsync(
                    It.IsAny<NotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                this._mockedMessageBoxScenario.Verify(mock => mock.HandleDeliveryFailureAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>()), Times.Never);
                this._mockedTelemetry.Verify(mock => mock.ReportCompletionAsync(
                    It.IsAny<NotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()), Times.Once);
            });
        }

        [TestCase(true, "ok")]
        [TestCase(false, "fail")]
        public async Task HandleNotifyCallbackAsync_NonMessageBoxCallback_TracesContactMomentStage_ByItsOwnRegistrationOutcome_NotByNotifyFeedback(
            bool contactMomentWriteSucceeds, string expectedContactMomentStatus)
        {
            // Arrange - Notify NL reports a successful delivery either way; only the contactmoment
            // write's own outcome should decide the "contactmoment" trace stage's status, so a failed
            // write must still trace "fail" even though the send itself was "Delivered".
            const string traceId = "trace-under-test";
            (Guid _, System.Threading.Channels.ChannelReader<TraceEvent> reader) = this._traceEmitter.Subscribe();

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(s_compressedStandardReference, DeliveryStatuses.Delivered, NotificationTypes.Email));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<NotifyReference>(It.IsAny<object>()))
                .Returns(new NotifyReference { TraceId = traceId });

            this._mockedTelemetry
                .Setup(mock => mock.ReportCompletionAsync(
                    It.IsAny<NotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(contactMomentWriteSucceeds
                    ? HttpRequestResponse.Success("contactmoment created")
                    : HttpRequestResponse.Failure("contactmoment API rejected the write"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert - drain every event this callback emitted and find the "contactmoment" one
            var emitted = new List<TraceEvent>();
            while (reader.TryRead(out TraceEvent? traceEvent))
            {
                emitted.Add(traceEvent);
            }

            TraceEvent? contactMomentEvent = emitted.SingleOrDefault(e => e.Stage == "contactmoment");
            Assert.That(contactMomentEvent, Is.Not.Null, "Expected a 'contactmoment' trace event to be emitted.");
            Assert.That(contactMomentEvent!.Status, Is.EqualTo(expectedContactMomentStatus));

            // The channel-send stage always reflects Notify's own feedback ("Delivered" => "ok"),
            // independent of whether the contactmoment write succeeded.
            TraceEvent? channelEvent = emitted.SingleOrDefault(e => e.Stage == "notify-email");
            Assert.That(channelEvent, Is.Not.Null, "Expected a 'notify-email' trace event to be emitted.");
            Assert.That(channelEvent!.Status, Is.EqualTo("ok"));
        }

        [Test]
        public async Task HandleNotifyCallbackAsync_ProductCallback_LooksUpNotificationWithResolvableChannel_SoAColdClientCacheDoesNotForceTheFallbackText()
        {
            // Arrange - the notify service resolves its (static, cached) client from the reference's
            // notification, and throws for a channel it cannot map (as a default one is). A product
            // notification has no real NotifyReference, so the lookup has to hand over one that resolves.
            Guid productId = Guid.Parse("55555555-5555-5555-5555-555555555555");
            string compressedProductReference =
                $"{{\"ProductId\":\"{productId}\"}}".CompressGZipAsync(CancellationToken.None).GetAwaiter().GetResult();

            NotifyData? lookedUp = null;

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(compressedProductReference, DeliveryStatuses.Delivered, NotificationTypes.Email));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<ProductNotifyReference>(It.IsAny<object>()))
                .Returns(new ProductNotifyReference { ProductId = productId, PartyId = s_partyId });

            this._mockedNotifyService
                .Setup(mock => mock.GetNotificationDataAsync(It.IsAny<NotifyData>(), It.IsAny<Guid>()))
                .Callback<NotifyData, Guid>((data, _) => lookedUp = data)
                .ReturnsAsync(NotificationData.Failure("not needed for this test"));

            this._mockedTelemetry
                .Setup(mock => mock.ReportProductCompletionAsync(
                    It.IsAny<ProductNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(lookedUp, Is.Not.Null, "Expected the rendered notification to be looked up.");
                Assert.That(lookedUp!.Value.Reference.Notification.Channel, Is.Not.EqualTo(Channels.Unknown),
                    "A default channel makes the notify service throw while its client cache is still empty.");

                this._mockedTelemetry.Verify(mock => mock.ReportProductCompletionAsync(
                    It.IsAny<ProductNotifyReference>(), NotifyMethods.Email, It.IsAny<string[]>()), Times.Once);
            });
        }

        [TestCase(DeliveryStatuses.PermanentFailure, "bestaat niet")]
        [TestCase(DeliveryStatuses.TemporaryFailure, "tijdelijk")]
        [TestCase(DeliveryStatuses.TechnicalFailure, "technische fout")]
        public async Task HandleNotifyCallbackAsync_ProductCallback_FailedDelivery_StatesTheReasonInTheContactMomentAsync(
            DeliveryStatuses failureStatus, string expectedReasonFragment)
        {
            // Arrange
            Guid productId = Guid.Parse("55555555-5555-5555-5555-555555555555");
            string compressedProductReference =
                $"{{\"ProductId\":\"{productId}\"}}".CompressGZipAsync(CancellationToken.None).GetAwaiter().GetResult();

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<DeliveryReceipt>(It.IsAny<object>()))
                .Returns(BuildDeliveryReceipt(compressedProductReference, failureStatus, NotificationTypes.Email));

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<ProductNotifyReference>(It.IsAny<object>()))
                .Returns(new ProductNotifyReference { ProductId = productId, PartyId = s_partyId });

            this._mockedNotifyService
                .Setup(mock => mock.GetNotificationDataAsync(It.IsAny<NotifyData>(), It.IsAny<Guid>()))
                .ReturnsAsync(NotificationData.Failure("not needed for this test"));

            this._mockedTelemetry
                .Setup(mock => mock.ReportProductCompletionAsync(
                    It.IsAny<ProductNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("contactmoment created"));

            // Act
            await this._responder.HandleNotifyCallbackAsync(new object());

            // Assert
            this._mockedTelemetry.Verify(mock => mock.ReportProductCompletionAsync(
                It.IsAny<ProductNotifyReference>(), NotifyMethods.Email,
                It.Is<string[]>(messages => messages[2] == "false"
                                            && messages[1].Contains("Reden:")
                                            && messages[1].Contains(expectedReasonFragment))), Times.Once);
        }
    }
}
