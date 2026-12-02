// © 2026, Worth Systems.

using Common.Constants;
using Common.Settings.Configuration;
using Common.Settings.Extensions;
using Common.Tests.Utilities._TestHelpers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;
using System.Net;
using System.Text;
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
using ZgwModels.Mapping.Models.POCOs.OpenZaak.Documents;
using ZgwModels.Serialization.Interfaces;

namespace WebQueries.Tests.Unit.MOBB
{
    /// <summary>
    /// The Berichtenbox letter with <c>BERICHTENBOX_BRIEF_ZONDER_OPLEGBRIEF</c> switched on (#273).
    /// </summary>
    /// <remarks>
    ///   Kept apart from <see cref="MessageBoxScenarioImplementationTests"/> because the switch is a process-wide
    ///   environment variable.
    /// </remarks>
    [TestFixture]
    public sealed class MessageBoxScenarioLetterWithoutCoverLetterTests
    {
        private static readonly Guid s_messageUuid = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Uri s_messageTypeUri = new("https://openvtb.test/berichten/api/v1/berichttypen/33333333-3333-3333-3333-333333333333");
        private static readonly Guid s_firstDocument = Guid.Parse("55555555-5555-5555-5555-555555555555");
        private static readonly Guid s_secondDocument = Guid.Parse("66666666-6666-6666-6666-666666666666");
        private const string TestBsn = "123456789";

        private OmcConfiguration _configuration = null!;
        private Mock<IQueryContext> _mockedQueryContext = null!;
        private Mock<INotifyClient> _mockedNotifyClient = null!;
        private Mock<IServiceProvider> _mockedServiceProvider = null!;
        private IMessageBoxScenario _scenario = null!;

        [SetUp]
        public void SetupTests()
        {
            Environment.SetEnvironmentVariable(ConfigExtensions.MessageBoxLetterWithoutCoverLetter, "true");

            this._configuration = ConfigurationHandler.GetOmcConfigurationWith(ConfigurationHandler.TestLoaderTypesSetup.ValidEnvironment_v2);

            this._mockedQueryContext = new Mock<IQueryContext>(MockBehavior.Strict);
            this._mockedQueryContext
                .Setup(mock => mock.GetVtbMessageTypeAsync(s_messageTypeUri))
                .ReturnsAsync(new VtbMessageType
                {
                    Url = s_messageTypeUri,
                    MessageBoxType = "allowed-type",
                    IsInMyGovernmentMessageBox = false  // Straight to digitale post or a letter
                });
            this._mockedQueryContext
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
                .Returns(this._mockedQueryContext.Object);

            this._mockedNotifyClient = new Mock<INotifyClient>(MockBehavior.Strict);
            this._mockedNotifyClient
                .Setup(mock => mock.FindNotificationByReferenceAsync(It.IsAny<string>(), NotifyMethods.Letter))
                .ReturnsAsync(NotifyLookupResponse.NotFound());
            this._mockedNotifyClient
                .Setup(mock => mock.SendPrecompiledLetterAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<byte[]>>(), null))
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
            Environment.SetEnvironmentVariable(ConfigExtensions.MessageBoxLetterWithoutCoverLetter, null);
            Environment.SetEnvironmentVariable(ConfigExtensions.BrpUseTestAddress, null);
            Environment.SetEnvironmentVariable(ConfigExtensions.AspNetCoreEnvironment, null);
            this._configuration.Dispose();
        }

        #region Test data
        private static JsonElement BuildCloudEvent()
        {
            return JsonSerializer.SerializeToElement(new
            {
                type = "nl.overheid.berichten.bericht-gepubliceerd",
                subject = s_messageUuid.ToString()
            });
        }

        private static byte[] PdfOf(Guid documentUuid) => Encoding.ASCII.GetBytes($"%PDF-1.7 {documentUuid}");

        private void SetUpBericht(params Guid[] documentUuids)
        {
            this._mockedQueryContext
                .Setup(mock => mock.GetVtbMessageAsync(It.IsAny<Uri>()))
                .ReturnsAsync(new VtbMessage
                {
                    MessageText = "Hello citizen",
                    RecipientUrn = $"urn:nld:bsn:{TestBsn}",
                    MessageTypeUri = s_messageTypeUri,
                    Attachments = documentUuids
                        .Select(uuid => new VtbMessage.Attachment { InformationObjectUrn = $"urn:nld:informatieobject:uuid:{uuid}" })
                        .ToArray()
                });

            foreach (Guid documentUuid in documentUuids)
            {
                Uri downloadUri = new($"https://openzaak.test/documenten/{documentUuid}/download");

                this._mockedQueryContext
                    .Setup(mock => mock.GetDocumentAsync(documentUuid))
                    .ReturnsAsync(new SingularInformationObject { Content = downloadUri.AbsoluteUri, Filename = $"{documentUuid}.pdf" });
                this._mockedQueryContext
                    .Setup(mock => mock.GetDocumentContentAsync(downloadUri))
                    .ReturnsAsync(Convert.ToBase64String(PdfOf(documentUuid)));
            }
        }

        private void VerifyNoTemplateLetter()
        {
            this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()), Times.Never);
        }
        #endregion

        [Test]
        public async Task ProcessCloudEventAsync_OneAttachment_SendsItAsAPrecompiledLetter_WithoutBrp()
        {
            // Arrange
            SetUpBericht(s_firstDocument);

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert: no oplegbrief, and BRP is never resolved (the strict service provider has no setup for it)
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
                Assert.That(result.IsSent, Is.True);

                this._mockedNotifyClient.Verify(mock => mock.SendPrecompiledLetterAsync(
                    It.IsAny<string>(),
                    It.Is<IReadOnlyList<byte[]>>(pdfs => pdfs.Count == 1 && pdfs[0].SequenceEqual(PdfOf(s_firstDocument))),
                    null), Times.Once);
                VerifyNoTemplateLetter();
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_TwoAttachments_SendsBothInOrder_SoNotifyNLMergesThem()
        {
            // Arrange
            SetUpBericht(s_firstDocument, s_secondDocument);

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert: in the Bericht's order, as the address window is read from the first page
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);

                this._mockedNotifyClient.Verify(mock => mock.SendPrecompiledLetterAsync(
                    It.IsAny<string>(),
                    It.Is<IReadOnlyList<byte[]>>(pdfs =>
                        pdfs.Count == 2 &&
                        pdfs[0].SequenceEqual(PdfOf(s_firstDocument)) &&
                        pdfs[1].SequenceEqual(PdfOf(s_secondDocument))),
                    null), Times.Once);
                VerifyNoTemplateLetter();
            });
        }

        private Mock<ITelemetryService> SetUpTelemetry()
        {
            var mockedTelemetry = new Mock<ITelemetryService>(MockBehavior.Strict);
            mockedTelemetry
                .Setup(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()))
                .ReturnsAsync(HttpRequestResponse.Success("klantcontact created"));
            this._mockedServiceProvider
                .Setup(mock => mock.GetService(typeof(ITelemetryService)))
                .Returns(mockedTelemetry.Object);

            return mockedTelemetry;
        }

        private void VerifyNoLetterAtAll()
        {
            VerifyNoTemplateLetter();
            this._mockedNotifyClient.Verify(mock => mock.SendPrecompiledLetterAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<byte[]>>(), It.IsAny<string?>()), Times.Never);
        }

        [Test]
        public async Task ProcessCloudEventAsync_NoAttachments_SendsNoLetter_RegistersAFailedKlantcontactWithTheReason()
        {
            // NOTE: The gemeente chose no oplegbrief, so the attachment is the letter. Without one there is nothing to
            //       send, and the template letter is not sent instead: a failed klantcontact says why, for follow-up.

            // Arrange
            SetUpBericht();
            Mock<ITelemetryService> mockedTelemetry = SetUpTelemetry();

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);  // A retry will not bring an attachment
                Assert.That(result.IsSent, Is.False);

                VerifyNoLetterAtAll();

                mockedTelemetry.Verify(mock => mock.ReportMessageBoxCompletionAsync(
                    It.Is<MessageBoxNotifyReference>(reference => reference.MessageId == s_messageUuid && !reference.Mobb),
                    NotifyMethods.Letter,
                    It.IsAny<string>(),
                    It.Is<string[]>(messages =>
                        messages[0] == UxMessages.Letter.FailureSubject &&
                        messages[1] == UxMessages.Mobb.LetterNotSentNoAttachment &&
                        messages[2] == "false" &&    // indicatieContactGelukt
                        messages[4] == "false")),    // verdereActieOndernomen
                    Times.Once);
            });
        }

        [Test]
        public void HandleDeliveryFailureAsync_NoAttachments_SendsNoLetter_SaysWhyForTheKlantcontact()
        {
            // NOTE: After a failed e-mail nothing delivers the letter again, so the klantcontact of that failed e-mail
            //       says why no letter followed (see NotifyCallbackResponder)

            // Arrange
            SetUpBericht();
            var reference = new MessageBoxNotifyReference { MessageId = s_messageUuid, PartyId = Guid.NewGuid(), Mobb = false };

            // Act & Assert
            LetterNotSentException? exception = Assert.ThrowsAsync<LetterNotSentException>(() =>
                this._scenario.HandleDeliveryFailureAsync(reference, NotifyMethods.Email));

            Assert.Multiple(() =>
            {
                Assert.That(exception!.FollowUpNote, Is.EqualTo(UxMessages.Mobb.LetterNotSentNoAttachment));
                VerifyNoLetterAtAll();
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_SwitchedOff_SendsTheTemplateLetterWithItsAttachment()
        {
            // Arrange
            Environment.SetEnvironmentVariable(ConfigExtensions.MessageBoxLetterWithoutCoverLetter, null);
            Environment.SetEnvironmentVariable(ConfigExtensions.BrpUseTestAddress, "true");
            Environment.SetEnvironmentVariable(ConfigExtensions.AspNetCoreEnvironment, "Test");
            SetUpBericht(s_firstDocument);
            this._mockedNotifyClient
                .Setup(mock => mock.SendLetterAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>?>()))
                .ReturnsAsync(NotifySendResponse.Success());

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert: nothing changes for a gemeente that does not switch it on
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);

                this._mockedNotifyClient.Verify(mock => mock.SendLetterAsync(
                    It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<string>(),
                    It.Is<IEnumerable<string>?>(attachments => attachments != null && attachments.Count() == 1)), Times.Once);
                this._mockedNotifyClient.Verify(mock => mock.SendPrecompiledLetterAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyList<byte[]>>(), It.IsAny<string?>()), Times.Never);
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_AttachmentGone_SendsNoLetter_RegistersAFailedKlantcontactWithTheReason()
        {
            // NOTE: Never a letter without its attachments (#271), also without an oplegbrief

            // Arrange
            SetUpBericht(s_firstDocument);
            this._mockedQueryContext
                .Setup(mock => mock.GetDocumentAsync(s_firstDocument))
                .ThrowsAsync(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));

            Mock<ITelemetryService> mockedTelemetry = SetUpTelemetry();

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
                Assert.That(result.IsSent, Is.False);

                this._mockedNotifyClient.Verify(mock => mock.SendPrecompiledLetterAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyList<byte[]>>(), It.IsAny<string?>()), Times.Never);

                mockedTelemetry.Verify(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(),
                    NotifyMethods.Letter,
                    It.IsAny<string>(),
                    It.Is<string[]>(messages =>
                        messages[1] == string.Format(UxMessages.Mobb.LetterNotSentAttachmentUnavailable,
                            $"bijlage (informatieobject) {s_firstDocument}", "het document bestaat niet (meer) in de Documenten API (HTTP 404)") &&
                        messages[4] == "false")),
                    Times.Once);
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_AlreadySent_DoesNotSendTheLetterAgain()
        {
            // Arrange
            SetUpBericht(s_firstDocument);
            this._mockedNotifyClient
                .Setup(mock => mock.FindNotificationByReferenceAsync(It.IsAny<string>(), NotifyMethods.Letter))
                .ReturnsAsync(NotifyLookupResponse.Found("44444444-4444-4444-4444-444444444444", "received"));

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
                Assert.That(result.IsSent, Is.False);

                this._mockedNotifyClient.Verify(mock => mock.SendPrecompiledLetterAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyList<byte[]>>(), It.IsAny<string?>()), Times.Never);
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_AlreadySent_AttachmentGoneSince_RegistersNoFailedKlantcontact()
        {
            // Arrange: delivered again after the letter went out, and its document is gone by now
            SetUpBericht(s_firstDocument);
            this._mockedNotifyClient
                .Setup(mock => mock.FindNotificationByReferenceAsync(It.IsAny<string>(), NotifyMethods.Letter))
                .ReturnsAsync(NotifyLookupResponse.Found("44444444-4444-4444-4444-444444444444", "received"));
            this._mockedQueryContext
                .Setup(mock => mock.GetDocumentAsync(s_firstDocument))
                .ThrowsAsync(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));

            Mock<ITelemetryService> mockedTelemetry = SetUpTelemetry();

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert: the letter that went out stands
            Assert.Multiple(() =>
            {
                Assert.That(result.IsSuccess, Is.True, result.JsonResponse);
                Assert.That(result.JsonResponse, Does.Contain("Already sent"));

                this._mockedQueryContext.Verify(mock => mock.GetDocumentAsync(It.IsAny<Guid>()), Times.Never);
                mockedTelemetry.Verify(mock => mock.ReportMessageBoxCompletionAsync(
                    It.IsAny<MessageBoxNotifyReference>(), It.IsAny<NotifyMethods>(), It.IsAny<string>(), It.IsAny<string[]>()), Times.Never);
            });
        }

        [Test]
        public async Task ProcessCloudEventAsync_RejectedByNotify_ReturnsFailure()
        {
            // Arrange
            SetUpBericht(s_firstDocument);
            this._mockedNotifyClient
                .Setup(mock => mock.SendPrecompiledLetterAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<byte[]>>(), null))
                .ReturnsAsync(NotifySendResponse.Failure("400 BadRequestError"));

            // Act
            HttpRequestResponse result = await this._scenario.ProcessCloudEventAsync(BuildCloudEvent());

            // Assert
            Assert.That(result.IsFailure, Is.True);
        }

        [TestCase("1", true)]
        [TestCase(" TRUE ", true)]
        [TestCase("false", false)]
        [TestCase(null, false)]
        public void IsMessageBoxLetterWithoutCoverLetterEnabled_ReadsTheSwitch(string? value, bool expected)
        {
            Environment.SetEnvironmentVariable(ConfigExtensions.MessageBoxLetterWithoutCoverLetter, value);

            Assert.That(ConfigExtensions.IsMessageBoxLetterWithoutCoverLetterEnabled(), Is.EqualTo(expected));
        }
    }
}
