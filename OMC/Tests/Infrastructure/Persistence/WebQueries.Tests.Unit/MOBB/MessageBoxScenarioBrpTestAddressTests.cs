// © 2026, Worth Systems.

using Common.Constants;
using Common.Settings.Configuration;
using Common.Settings.Extensions;
using Common.Tests.Utilities._TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using System.Net;
using System.Text.Json;
using WebQueries.DataQuerying.Adapter.Interfaces;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataQuerying.Proxy.Interfaces;
using WebQueries.DataSending.Clients.Factories.Interfaces;
using WebQueries.DataSending.Clients.Interfaces;
using WebQueries.DataSending.Models.Reponses;
using WebQueries.Exceptions;
using WebQueries.MOBB;
using WebQueries.MOBB.Interfaces;
using WebQueries.MOBB.Models;
using WebQueries.Register.Interfaces;
using ZgwModels.Enums;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.OpenKlant;
using ZgwModels.Mapping.Models.POCOs.OpenVtb;
using ZgwModels.Serialization.Interfaces;

namespace WebQueries.Tests.Unit.MOBB
{
    /// <summary>
    /// The Berichtenbox letter with <c>BRP_GEBRUIK_TESTADRES</c> switched on (#264).
    /// </summary>
    /// <remarks>
    ///   Kept apart from <see cref="MessageBoxScenarioImplementationTests"/> because the switch is a process-wide
    ///   environment variable.
    /// </remarks>
    [TestFixture]
    public sealed class MessageBoxScenarioBrpTestAddressTests
    {
        private static readonly Guid s_messageUuid = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Uri s_messageTypeUri = new("https://openvtb.test/berichten/api/v1/berichttypen/33333333-3333-3333-3333-333333333333");
        private const string TestBsn = "123456789";

        private OmcConfiguration _configuration = null!;
        private Mock<IQueryContext> _mockedQueryContext = null!;
        private Mock<INotifyClient> _mockedNotifyClient = null!;
        private Mock<IServiceProvider> _mockedServiceProvider = null!;
        private IMessageBoxScenario _scenario = null!;

        [SetUp]
        public void SetupTests()
        {
            Environment.SetEnvironmentVariable(ConfigExtensions.BrpUseTestAddress, "true");
            Environment.SetEnvironmentVariable(ConfigExtensions.AspNetCoreEnvironment, "Test");  // The test address is refused in production

            this._configuration = ConfigurationHandler.GetOmcConfigurationWith(ConfigurationHandler.TestLoaderTypesSetup.ValidEnvironment_v2);

            var mockedQueryContext = this._mockedQueryContext = new Mock<IQueryContext>(MockBehavior.Strict);
            mockedQueryContext
                .Setup(mock => mock.GetVtbMessageAsync(It.IsAny<Uri>()))
                .ReturnsAsync(new VtbMessage
                {
                    MessageText = "Hello citizen",
                    RecipientUrn = $"urn:nld:bsn:{TestBsn}",
                    MessageTypeUri = s_messageTypeUri
                });
            mockedQueryContext
                .Setup(mock => mock.GetVtbMessageTypeAsync(s_messageTypeUri))
                .ReturnsAsync(new VtbMessageType
                {
                    Url = s_messageTypeUri,
                    MessageBoxType = "allowed-type",
                    IsInMyGovernmentMessageBox = false
                });
            mockedQueryContext
                .Setup(mock => mock.GetPartyDataAsync(null, TestBsn, null, false, true))
                .ReturnsAsync(new CommonPartyData
                {
                    Uri = new Uri("https://openklant.test/partijen/22222222-2222-2222-2222-222222222222"),
                    Name = "Jane",
                    Surname = "Doe",
                    EmailAddress = string.Empty  // Straight to the letter
                });

            var mockedDataQuery = new Mock<IDataQueryService<NotificationEvent>>(MockBehavior.Strict);
            mockedDataQuery
                .Setup(mock => mock.From(It.IsAny<NotificationEvent>()))
                .Returns(mockedQueryContext.Object);

            this._mockedNotifyClient = new Mock<INotifyClient>(MockBehavior.Strict);
            this._mockedNotifyClient
                .Setup(mock => mock.FindNotificationByReferenceAsync(It.IsAny<string>(), NotifyMethods.Letter))
                .ReturnsAsync(NotifyLookupResponse.NotFound());
            this._mockedNotifyClient
                .Setup(mock => mock.SendLetterAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), null))
                .ReturnsAsync(NotifySendResponse.Success());

            var mockedNotifyClientFactory = new Mock<IHttpClientFactory<INotifyClient, string>>(MockBehavior.Strict);
            mockedNotifyClientFactory
                .Setup(mock => mock.GetHttpClient(It.IsAny<string>()))
                .Returns(this._mockedNotifyClient.Object);

            var mockedSerializer = new Mock<ISerializationService>(MockBehavior.Strict);
            mockedSerializer
                .Setup(mock => mock.Serialize(It.IsAny<MessageBoxNotifyReference>()))
                .Returns("test-reference");

            // Strict and without setups: BRP must not be resolved, let alone called.
            this._mockedServiceProvider = new Mock<IServiceProvider>(MockBehavior.Strict);

            this._scenario = new MessageBoxScenarioImplementation(
                mockedDataQuery.Object,
                mockedNotifyClientFactory.Object,
                mockedSerializer.Object,
                this._configuration,
                this._mockedServiceProvider.Object,
                NullLogger<MessageBoxScenarioImplementation>.Instance);
        }

        [TearDown]
        public void CleanUpTests()
        {
            Environment.SetEnvironmentVariable(ConfigExtensions.BrpUseTestAddress, null);
            Environment.SetEnvironmentVariable(ConfigExtensions.AspNetCoreEnvironment, null);
            this._configuration.Dispose();
        }

        [Test]
        public async Task ProcessCloudEventAsync_TestAddressOn_SendsTheLetterToWorthSystems_WithoutBrp()
        {
            // Arrange
            JsonElement cloudEvent = JsonSerializer.SerializeToElement(new
            {
                type = "nl.overheid.berichten.bericht-gepubliceerd",
                subject = s_messageUuid.ToString()
            });

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(cloudEvent);

            // Assert
            Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
            this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                It.IsAny<string>(),
                It.Is<Dictionary<string, object>>(personalization =>
                    (string)personalization["address_line_1"] == "Worth Systems t.a.v. OMC-test" &&
                    (string)personalization["address_line_2"] == "Laan van Vredenoord 11" &&
                    (string)personalization["address_line_3"] == "2289 DA Rijswijk"),
                It.IsAny<string>(),
                null), Times.Once);
        }

        [Test]
        public async Task HandleDeliveryFailureAsync_MobbFailed_EmailNotAcceptedByNotify_LetterDoesNotSayTheEmailFailed()
        {
            // NOTE: Notify NL did not accept the e-mail, so it was never sent: the letter goes out (#243), but not as
            //       a failed notificatie ("wasNotificatie"), which its template would tell the citizen.

            // Arrange
            this._mockedQueryContext
                .Setup(mock => mock.GetPartyDataAsync(null, TestBsn, null, false, true))
                .ReturnsAsync(new CommonPartyData
                {
                    Uri = new Uri("https://openklant.test/partijen/22222222-2222-2222-2222-222222222222"),
                    Name = "Jane",
                    Surname = "Doe",
                    EmailAddress = "citizen@example.com"
                });
            this._mockedNotifyClient
                .Setup(mock => mock.FindNotificationByReferenceAsync(It.IsAny<string>(), NotifyMethods.Email))
                .ReturnsAsync(NotifyLookupResponse.NotFound());
            this._mockedNotifyClient
                .Setup(mock => mock.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>()))
                .ReturnsAsync(NotifySendResponse.Failure("503 Service Unavailable"));

            var reference = new MessageBoxNotifyReference { MessageId = s_messageUuid, PartyId = Guid.NewGuid(), Mobb = true };

            // Act
            HttpRequestResponse result = await this._scenario.HandleDeliveryFailureAsync(reference, NotifyMethods.Mobb);

            // Assert
            Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
            this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                It.IsAny<string>(),
                It.Is<Dictionary<string, object>>(personalization => (bool)personalization["wasNotificatie"] == false),
                It.IsAny<string>(),
                null), Times.Once);
        }

        #region wasMOBB (#282)
        private void VerifyLetterSent(bool wasMobb, bool wasNotificatie)
        {
            this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                It.IsAny<string>(),
                It.Is<Dictionary<string, object>>(personalization =>
                    (bool)personalization["wasMOBB"] == wasMobb &&
                    (bool)personalization["wasNotificatie"] == wasNotificatie),
                It.IsAny<string>(),
                null), Times.Once);
        }

        [Test]
        public async Task ProcessCloudEventAsync_NotForTheBerichtenbox_LetterDoesNotAskToTurnOnTheBerichtenbox()
        {
            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
            VerifyLetterSent(wasMobb: false, wasNotificatie: false);
        }

        [Test]
        public async Task HandleDeliveryFailureAsync_NoBerichtenboxOrSubscription_NoEmail_LetterAsksToTurnOnTheBerichtenbox()
        {
            // Arrange
            var reference = new MessageBoxNotifyReference
            {
                MessageId = s_messageUuid,
                PartyId = Guid.NewGuid(),
                Mobb = true,
                NotifyReason = MessageBoxReasonCodes.NietActiefOfGeabonneerd
            };

            // Act
            HttpRequestResponse result = await this._scenario.HandleDeliveryFailureAsync(reference, NotifyMethods.Mobb);

            // Assert
            Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
            VerifyLetterSent(wasMobb: true, wasNotificatie: false);
        }

        [TestCase("TechnischProbleem")]
        [TestCase("OinInCPAKomtNietOvereenMetOinInBericht")]
        [TestCase("ebms-delivery-failed")]
        [TestCase(null)]
        public async Task HandleDeliveryFailureAsync_BerichtenboxFailedForAnotherReason_NoEmail_LetterDoesNotAskToTurnItOn(string? reason)
        {
            // NOTE: The citizen has a Berichtenbox, or nothing says otherwise: the problem was on our or Logius' side.

            // Arrange
            var reference = new MessageBoxNotifyReference { MessageId = s_messageUuid, PartyId = Guid.NewGuid(), Mobb = true, NotifyReason = reason };

            // Act
            HttpRequestResponse result = await this._scenario.HandleDeliveryFailureAsync(reference, NotifyMethods.Mobb);

            // Assert
            Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
            VerifyLetterSent(wasMobb: false, wasNotificatie: false);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task HandleDeliveryFailureAsync_EmailFailed_LetterAsksToTurnOnTheBerichtenbox_OnlyWhenTheEmailReferenceSaysSo(bool geenBerichtenbox)
        {
            // NOTE: The letter after a failed e-mail comes from the e-mail's own delivery receipt, so only its reference
            //       still knows why the Berichtenbox was not used.

            // Arrange
            var reference = new MessageBoxNotifyReference
            {
                MessageId = s_messageUuid,
                PartyId = Guid.NewGuid(),
                Mobb = false,
                GeenBerichtenbox = geenBerichtenbox
            };

            // Act
            HttpRequestResponse result = await this._scenario.HandleDeliveryFailureAsync(reference, NotifyMethods.Email);

            // Assert
            Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
            VerifyLetterSent(wasMobb: geenBerichtenbox, wasNotificatie: true);
        }
        #endregion

        private Guid SetUpAttachmentThatCannotBeFetched(HttpStatusCode statusCode = HttpStatusCode.BadGateway)
        {
            Guid documentUuid = Guid.Parse("55555555-5555-5555-5555-555555555555");

            this._mockedQueryContext
                .Setup(mock => mock.GetVtbMessageAsync(It.IsAny<Uri>()))
                .ReturnsAsync(new VtbMessage
                {
                    MessageText = "Hello citizen",
                    RecipientUrn = $"urn:nld:bsn:{TestBsn}",
                    MessageTypeUri = s_messageTypeUri,
                    Attachments = [new VtbMessage.Attachment { InformationObjectUrn = $"urn:nld:informatieobject:uuid:{documentUuid}" }]
                });
            this._mockedQueryContext
                .Setup(mock => mock.GetDocumentAsync(documentUuid))
                .ThrowsAsync(new HttpRequestException(statusCode.ToString(), null, statusCode));

            return documentUuid;
        }

        private static JsonElement BuildCloudEvent()
        {
            return JsonSerializer.SerializeToElement(new
            {
                type = "nl.overheid.berichten.bericht-gepubliceerd",
                subject = s_messageUuid.ToString()
            });
        }

        private Mock<ITelemetryService> SetUpTelemetry(HttpRequestResponse registration)
        {
            var mockedTelemetry = new Mock<ITelemetryService>(MockBehavior.Strict);
            mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(registration);

            this._mockedServiceProvider
                .Setup(mock => mock.GetService(typeof(ITelemetryService)))
                .Returns(mockedTelemetry.Object);

            return mockedTelemetry;
        }

        [TestCase(HttpStatusCode.BadGateway)]
        [TestCase(HttpStatusCode.NotFound)]
        public void HandleDeliveryFailureAsync_EmailFailed_AttachmentCannotBeFetched_SendsNoLetter_NamesTheDocument(HttpStatusCode statusCode)
        {
            // NOTE: A letter never goes out without its attachments, and nothing delivers a delivery receipt's
            //       fallback again. So no letter: the exception names the document for the klantcontact (#271).

            // Arrange
            Guid documentUuid = SetUpAttachmentThatCannotBeFetched(statusCode);
            var reference = new MessageBoxNotifyReference { MessageId = s_messageUuid, PartyId = Guid.NewGuid(), Mobb = false };

            // Act & Assert
            AttachmentUnavailableException? exception = Assert.ThrowsAsync<AttachmentUnavailableException>(() =>
                this._scenario.HandleDeliveryFailureAsync(reference, NotifyMethods.Email));

            Assert.Multiple(() =>
            {
                Assert.That(exception!.Attachment, Is.EqualTo($"bijlage (informatieobject) {documentUuid}"));
                this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                    It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);
            });
        }

        [Test]
        public void ProcessCloudEventAsync_LetterAttachmentCannotBeFetchedForNow_Throws_SoOpenNotificatiesDeliversAgain()
        {
            // Arrange
            SetUpAttachmentThatCannotBeFetched(HttpStatusCode.BadGateway);

            // Act & Assert
            Assert.ThrowsAsync<AttachmentUnavailableException>(() => this._scenario.ProcessCloudEventAsync(BuildCloudEvent()));

            this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);
        }

        [TestCase(HttpStatusCode.NotFound, "het document bestaat niet (meer) in de Documenten API (HTTP 404)")]
        [TestCase(HttpStatusCode.Forbidden, "het OMC heeft geen toegang tot het document in de Documenten API (HTTP 403)")]
        public async Task ProcessCloudEventAsync_LetterAttachmentPermanentlyUnavailable_SendsNoLetter_RegistersAFailedKlantcontact(
            HttpStatusCode statusCode, string reason)
        {
            // NOTE: Never a letter without its attachments. A retry will not bring this one back, so a failed klantcontact
            //       with the reason and "verdereActieOndernomen" false, for an employee to pick up manually (#271).

            // Arrange
            Guid documentUuid = SetUpAttachmentThatCannotBeFetched(statusCode);
            Mock<ITelemetryService> mockedTelemetry = SetUpTelemetry(HttpRequestResponse.Success("klantcontact created"));

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);  // Nothing for Open Notificaties to deliver again

                this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                    It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);

                mockedTelemetry.Verify(mock => mock.ReportMessageBoxCompletionAsync(
                    It.Is<MessageBoxNotifyReference>(reference => reference.MessageId == s_messageUuid && !reference.Mobb),
                    NotifyMethods.Letter,
                    It.IsAny<string>(),
                    It.Is<string[]>(messages =>
                        messages[0] == UxMessages.Letter.FailureSubject &&
                        messages[1] == string.Format(UxMessages.Mobb.LetterNotSentAttachmentUnavailable, $"bijlage (informatieobject) {documentUuid}", reason) &&
                        messages[2] == "false" &&    // indicatieContactGelukt
                        messages[4] == "false")),    // verdereActieOndernomen
                    Times.Once);
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_LetterAttachmentPermanentlyUnavailable_RegistrationFails_ReturnsFailure_SoItIsDeliveredAgain()
        {
            // Arrange
            SetUpAttachmentThatCannotBeFetched(HttpStatusCode.NotFound);
            SetUpTelemetry(HttpRequestResponse.Failure("OpenKlant unavailable"));

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsFailure, Is.True);
                this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                    It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_LetterAttachmentNamesNoDocument_SendsNoLetter_RegistersAFailedKlantcontact()
        {
            // NOTE: Until now such an attachment was silently left out, and the letter went without it.

            // Arrange
            this._mockedQueryContext
                .Setup(mock => mock.GetVtbMessageAsync(It.IsAny<Uri>()))
                .ReturnsAsync(new VtbMessage
                {
                    MessageText = "Hello citizen",
                    RecipientUrn = $"urn:nld:bsn:{TestBsn}",
                    MessageTypeUri = s_messageTypeUri,
                    Attachments = [new VtbMessage.Attachment { InformationObjectUrn = string.Empty }]
                });
            Mock<ITelemetryService> mockedTelemetry = SetUpTelemetry(HttpRequestResponse.Success("klantcontact created"));

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);

                this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                    It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);

                mockedTelemetry.Verify(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(),
                    NotifyMethods.Letter,
                    It.IsAny<string>(),
                    It.Is<string[]>(messages =>
                        messages[1] == string.Format(UxMessages.Mobb.LetterNotSentAttachmentUnavailable,
                            "bijlage 1 van het bericht", "de bijlage verwijst niet naar een informatieobject (geen URN)") &&
                        messages[4] == "false")),
                    Times.Once);
            });
        }

        [TestCase("Production")]
        [TestCase(null)]
        public async Task ProcessCloudEventAsync_TestAddressOnInProduction_RefusesTheLetter(string? environment)
        {
            // Arrange
            Environment.SetEnvironmentVariable(ConfigExtensions.AspNetCoreEnvironment, environment);

            JsonElement cloudEvent = JsonSerializer.SerializeToElement(new
            {
                type = "nl.overheid.berichten.bericht-gepubliceerd",
                subject = s_messageUuid.ToString()
            });

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(cloudEvent);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsFailure, Is.True);
                Assert.That(result.JsonResponse, Does.Contain("production"));
                this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                    It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);
            });
        }

        [TestCase("Production", true)]
        [TestCase(" production ", true)]
        [TestCase(null, true)]
        [TestCase("", true)]
        [TestCase("Test", false)]
        [TestCase("Staging", false)]
        [TestCase("Development", false)]
        public void IsProductionEnvironment_ReadsAspNetCoreEnvironment(string? value, bool expected)
        {
            Environment.SetEnvironmentVariable(ConfigExtensions.AspNetCoreEnvironment, value);

            Assert.That(ConfigExtensions.IsProductionEnvironment(), Is.EqualTo(expected));
        }

        [TestCase("1", true)]
        [TestCase(" TRUE ", true)]
        [TestCase("false", false)]
        [TestCase(null, false)]
        public void IsBrpTestAddressEnabled_ReadsTheSwitch(string? value, bool expected)
        {
            Environment.SetEnvironmentVariable(ConfigExtensions.BrpUseTestAddress, value);

            Assert.That(ConfigExtensions.IsBrpTestAddressEnabled(), Is.EqualTo(expected));
        }
    }
}
