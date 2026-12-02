// © 2024, Worth Systems.

using Common.Enums.Responses;
using Common.Models.Messages.Details;
using Common.Models.Responses;
using Common.Properties;
using EventsHandler.Properties;
using EventsHandler.Services.DataProcessing;
using EventsHandler.Services.DataProcessing.Interfaces;
using EventsHandler.Services.DataProcessing.Models.Responses;
using EventsHandler.Services.DataProcessing.Strategy.Base.Interfaces;
using EventsHandler.Services.DataProcessing.Strategy.Implementations.Products;
using EventsHandler.Services.DataProcessing.Strategy.Manager.Interfaces;
using EventsHandler.Services.Validation.Interfaces;
using Moq;
using WebQueries.DataSending.Models.Reponses;
using System.Text.Json;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataSending.Models.DTOs;
using WebQueries.Exceptions;
using WebQueries.KTO.Interfaces;
using WebQueries.MOBB.Interfaces;
using WebQueries.Print.Interfaces;
using WebQueries.Producten.Interfaces;
using WebQueries.Properties;
using WebQueries.Tracing;
using ZgwModels.Enums;
using ZgwModels.Exceptions;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Properties;
using ZgwModels.Serialization.Interfaces;
using ZgwModels.Tests.Unit._TestHelpers;

namespace EventsHandler.Tests.Unit.Services.DataProcessing
{
    [TestFixture]
    public sealed class NotifyProcessorTests
    {
        private Mock<ISerializationService> _mockedSerializer = null!;
        private Mock<IValidationService<NotificationEvent>> _mockedValidator = null!;
        private Mock<IScenariosResolver<INotifyScenario, NotificationEvent>> _mockedResolver = null!;
        private Mock<IKtoScenarioFactory> _mockedKtoScenarioFactory = null!;
        private Mock<IMessageBoxScenario> _mockedMessageBoxScenario = null!;
        private Mock<IPrintScenario> _mockedPrintScenario = null!;

        private Mock<IProductScenario> _mockedProductScenario = null!;
        private IProcessingService _processor = null!;

        [OneTimeSetUp]
        public void InitializeTests()
        {
            this._mockedSerializer = new Mock<ISerializationService>(MockBehavior.Strict);
            this._mockedValidator = new Mock<IValidationService<NotificationEvent>>(MockBehavior.Strict);
            this._mockedResolver = new Mock<IScenariosResolver<INotifyScenario, NotificationEvent>>(MockBehavior.Strict);
            this._mockedKtoScenarioFactory = new Mock<IKtoScenarioFactory>(MockBehavior.Strict);
            this._mockedMessageBoxScenario = new Mock<IMessageBoxScenario>(MockBehavior.Strict);
            this._mockedPrintScenario = new Mock<IPrintScenario>(MockBehavior.Strict);
            this._mockedProductScenario = new Mock<IProductScenario>(MockBehavior.Strict);

            // TraceEmitter is real (not mocked): a pure in-memory, no-op-when-unsubscribed broadcaster — nothing to fake.
            this._processor = new NotifyProcessor(this._mockedSerializer.Object, this._mockedValidator.Object, this._mockedResolver.Object, this._mockedKtoScenarioFactory.Object, this._mockedMessageBoxScenario.Object, this._mockedPrintScenario.Object, this._mockedProductScenario.Object, new TraceEmitter());
        }

        [SetUp]
        public void ResetTests()
        {
            // By default, Serializer would succeed
            this._mockedSerializer.Reset();
            this._mockedSerializer  // The trace identifier is derived from the notification (#247)
                .Setup(mock => mock.Serialize(It.IsAny<NotificationEvent>()))
                .Returns("{}");
            this._mockedSerializer
                .Setup(mock => mock.Deserialize<NotificationEvent>(
                    It.IsAny<object>()))
                .Returns(NotificationEventHandler.GetNotification_Real_CaseCreateScenario_TheHague().Deserialized);
            
            // By default, Validator would succeed
            this._mockedValidator.Reset();
            this._mockedValidator
                .Setup(mock => mock.Validate(
                    ref It.Ref<NotificationEvent>.IsAny))
                .Returns(HealthCheck.OK_Valid);

            this._mockedResolver.Reset();
        }

        #region Test data
        private const string TestExceptionMessage = "Test exception message.";

        private static readonly string s_validNotification =
            NotificationEventHandler.GetNotification_Real_CaseUpdateScenario_TheHague();
        #endregion

        #region ProcessAsync() - no CloudEvent data in the result (#267)
        // The result's description goes into the response to Open Notificaties and into Sentry, and an Open VTB
        // event's "data" holds the citizen's BSN
        private const string CloudEventId = "66666666-6666-6666-6666-666666666666";

        private static readonly string s_berichtCloudEvent = JsonSerializer.Serialize(new
        {
            specversion = "1.0",
            id = CloudEventId,
            source = "urn:nld:oin:01823288444:berichtensysteem",
            type = "nl.overheid.berichten.bericht-gepubliceerd",
            subject = "55555555-5555-5555-5555-555555555555",
            time = "2026-01-01T00:00:00Z",
            datacontenttype = "application/json",
            data = new { onderwerp = "Uw aanvraag", publicatiedatum = "2026-01-01T00:00:00Z", ontvanger = "urn:nld:bsn:nummer:123456789" }
        });

        private static void AssertShowsTheEventMetadataOnly(ProcessingResult result)
        {
            Assert.Multiple(() =>
            {
                Assert.That(result.Description, Does.Contain(CloudEventId));
                Assert.That(result.Description, Does.Contain("55555555-5555-5555-5555-555555555555"), "subject");
                Assert.That(result.Description, Does.Not.Contain("urn:nld:bsn"));
                Assert.That(result.Description, Does.Not.Contain("ontvanger"));
                Assert.That(result.Description, Does.Not.Contain("Uw aanvraag"));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task ProcessAsync_BerichtCloudEvent_ResultShowsTheEventMetadataOnly(bool isSuccess)
        {
            // Arrange
            this._mockedMessageBoxScenario.Reset();
            this._mockedMessageBoxScenario
                .Setup(mock => mock.ProcessCloudEventAsync(It.IsAny<JsonElement>()))
                .ReturnsAsync(isSuccess ? HttpRequestResponse.Success("Message forwarded to MOBB.") : HttpRequestResponse.Failure("MOBB send not accepted by Notify NL"));

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_berichtCloudEvent);

            // Assert
            AssertShowsTheEventMetadataOnly(result);
        }

        [Test]
        public async Task ProcessAsync_BerichtCloudEvent_Exception_ResultShowsTheEventMetadataOnly()
        {
            // Arrange
            this._mockedMessageBoxScenario.Reset();
            this._mockedMessageBoxScenario
                .Setup(mock => mock.ProcessCloudEventAsync(It.IsAny<JsonElement>()))
                .ThrowsAsync(new HttpRequestException("Open VTB is not reachable"));

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_berichtCloudEvent);

            // Assert
            AssertShowsTheEventMetadataOnly(result);
        }

        [Test]
        public async Task ProcessAsync_UnsupportedCloudEvent_ResultShowsTheEventMetadataOnly()
        {
            // Act
            ProcessingResult result = await this._processor.ProcessAsync(
                s_berichtCloudEvent.Replace("nl.overheid.berichten.bericht-gepubliceerd", "nl.overheid.unknown.something"));

            // Assert
            AssertShowsTheEventMetadataOnly(result);
        }
        #endregion

        #region ProcessAsync()
        [Test]
        public async Task ProcessAsync_Failed_Deserialization_ReturnsProcessingResult_Skipped()
        {
            // Arrange
            this._mockedSerializer
                .Setup(mock => mock.Deserialize<NotificationEvent>(
                    It.IsAny<object>()))
                .Throws(() => new JsonException(TestExceptionMessage));  // NOTE: Overrule Serializer mock and make it fail

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 0, 0);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Skipped));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", TestExceptionMessage)
                    .Replace("{1}", "System.Object")));
            });
        }

        [Test]
        public async Task ProcessAsync_Failed_Validation_ReturnsProcessingResult_NotPossible()
        {
            // Arrange
            NotificationEvent notification = new()
            {
                Details = new ErrorDetails(TestExceptionMessage, string.Empty, [])
            };

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<NotificationEvent>(
                    It.IsAny<object>()))
                .Returns(notification);

            this._mockedValidator
                .Setup(mock => mock.Validate(
                    ref notification))
                .Returns(HealthCheck.ERROR_Invalid);  // NOTE: Overrule Validator mock and make it fail

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(new object());

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 0);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.NotPossible));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", ZgwResources.Deserialization_ERROR_NotDeserialized_Notification_Properties_Message)
                    .Replace("{1}", "System.Object")));
            });
        }

        [Test]
        public async Task ProcessAsync_Failed_Ping_ReturnsProcessingResult_Skipped()
        {
            // Arrange
            NotificationEvent notificationJson = NotificationEventHandler.GetNotification_Test_Ping();

            this._mockedSerializer
                .Setup(mock => mock.Deserialize<NotificationEvent>(
                    It.IsAny<object>()))
                .Returns(notificationJson);

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(notificationJson.Serialized());

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 0);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Skipped));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", ApiResources.Processing_ERROR_Notification_Test)
                    .Replace("{1}", "{\"actie\":\"-\",\"kanaal\":\"-\",\"resource\":\"-\",\"kenmerken\":{\"zaaktype\":null," +
                                    "\"bronorganisatie\":null,\"vertrouwelijkheidaanduiding\":null,\"objectType\":null,\"besluittype\":null," +
                                    "\"verantwoordelijkeOrganisatie\":null},\"hoofdObject\":\"http://some.hoofdobject.nl/\",\"resourceUrl\":" +
                                    "\"http://some.hoofdobject.nl/\",\"aanmaakdatum\":\"0001-01-01T00:00:00\"}")));
            });
        }

        [Test]
        public async Task ProcessAsync_Failed_UnknownScenario_ReturnsProcessingResult_Skipped()
        {
            // Arrange
            this._mockedResolver.Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .Throws<NotImplementedException>();

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 1);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Skipped));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", ApiResources.Processing_ERROR_Scenario_NotImplemented)
                    .Replace("{1}", s_validNotification)));
            });
        }

        [Test]
        public async Task ProcessAsync_Failed_InternalErrors_WhenResolvingScenario_ReturnsProcessingResult_Failure()
        {
            // Arrange
            this._mockedResolver.Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .Throws(() => new HttpRequestException(TestExceptionMessage));

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 1);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Failure));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", nameof(HttpRequestException) + $" | {TestExceptionMessage}")
                    .Replace("{1}", s_validNotification)));
            });
        }

        #region Product scenario
        private void SetupProductScenarioResolved()
        {
            // The marker scenario only routes; its BaseScenario members are never called on this path.
            this._mockedResolver
                .Setup(mock => mock.DetermineScenarioAsync(It.IsAny<NotificationEvent>()))
                .ReturnsAsync(new ProductCreatedScenario(null!, null!, null!));

            this._mockedProductScenario.Reset();
        }

        [TestCase(true)]
        [TestCase(false)]  // Nothing new sent, e.g. every eigenaar had been notified before
        public async Task ProcessAsync_ProductScenario_Succeeds_ReturnsSentOnlyWhenSomethingWasSent_WithTheScenariosMessage(bool isSent)
        {
            // Arrange
            const string message = "Product accepted; notifying 2 eigenaar(s).";
            SetupProductScenarioResolved();
            this._mockedProductScenario
                .Setup(mock => mock.ProcessProductAsync(It.IsAny<NotificationEvent>()))
                .ReturnsAsync(isSent ? HttpRequestResponse.Sent(message) : HttpRequestResponse.Success(message));

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(isSent ? ProcessingStatus.Sent : ProcessingStatus.Success));
                Assert.That(result.Description, Does.Contain("notifying 2 eigenaar(s)"));
                this._mockedProductScenario.Verify(mock => mock.ProcessProductAsync(It.IsAny<NotificationEvent>()), Times.Once);
            });
        }

        [Test]
        public async Task ProcessAsync_ProductScenario_Fails_ReturnsFailure()
        {
            // Arrange
            SetupProductScenarioResolved();
            this._mockedProductScenario
                .Setup(mock => mock.ProcessProductAsync(It.IsAny<NotificationEvent>()))
                .ReturnsAsync(HttpRequestResponse.Failure(TestExceptionMessage));

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Failure));
        }

        [Test]
        public async Task ProcessAsync_ProductScenario_Aborts_ReturnsAborted()
        {
            // NOTE: ProcessingAbortedException is how the WebQueries-layer scenarios say "decided not to send",
            //       e.g. a product type that is not whitelisted. It must answer 206, not fail into redelivery.

            // Arrange
            SetupProductScenarioResolved();
            this._mockedProductScenario
                .Setup(mock => mock.ProcessProductAsync(It.IsAny<NotificationEvent>()))
                .ThrowsAsync(new ProcessingAbortedException("Product type \"X\" is not whitelisted."));

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Aborted));
                Assert.That(result.Description, Does.Contain("not whitelisted"));
            });
        }
        #endregion

        [Test]
        public async Task ProcessAsync_PartyNotFound_ReturnsProcessingResult_Aborted()
        {
            // NOTE: A partij that does not exist for the BSN, KVK number or id looked up is absent data, not an
            //       outage. Every scenario reports it as aborted (206) so Open Notificaties does not redeliver it.

            // Arrange
            PartyNotFoundException partyNotFound = PartyNotFoundException.ForIdentifier("bsn");

            var mockedNotifyScenario = new Mock<INotifyScenario>(MockBehavior.Strict);
            mockedNotifyScenario
                .Setup(mock => mock.TryGetDataAsync(
                    It.IsAny<NotificationEvent>()))
                .ThrowsAsync(partyNotFound);

            this._mockedResolver
                .Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(mockedNotifyScenario.Object);

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Aborted));
                Assert.That(result.Description, Does.Contain("No partij found in OpenKlant for this BSN"));
            });
        }

        [Test]
        public async Task ProcessAsync_OpenKlantUnreachable_WhileGettingData_ReturnsProcessingResult_Failure()
        {
            // NOTE: The counterpart of the test above: a plain HttpRequestException is OpenKlant (or another
            //       service) failing, and has to stay a failure so the notification is retried.

            // Arrange
            var mockedNotifyScenario = new Mock<INotifyScenario>(MockBehavior.Strict);
            mockedNotifyScenario
                .Setup(mock => mock.TryGetDataAsync(
                    It.IsAny<NotificationEvent>()))
                .ThrowsAsync(new HttpRequestException(TestExceptionMessage));

            this._mockedResolver
                .Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(mockedNotifyScenario.Object);

            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Failure));
        }

        [Test]
        public async Task ProcessAsync_Failed_TryGetData_ReturnsProcessingResult_Failure()
        {
            // Arrange
            var mockedNotifyScenario = new Mock<INotifyScenario>(MockBehavior.Strict);
            mockedNotifyScenario
                .Setup(mock => mock.TryGetDataAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(QueryingDataResponse.Failure());
            
            this._mockedResolver
                .Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(mockedNotifyScenario.Object);
            
            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 1);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Failure));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", ApiResources.Processing_ERROR_Scenario_NotificationNotSent
                        .Replace("{0}", QueryResources.Response_QueryingData_ERROR_NotificationMethodMissing))
                    .Replace("{1}", s_validNotification)));
            });
        }

        [Test]
        public async Task ProcessAsync_Failed_ProcessData_ReturnsProcessingResult_Failure()
        {
            // Arrange
            var mockedNotifyScenario = new Mock<INotifyScenario>(MockBehavior.Strict);
            mockedNotifyScenario
                .Setup(mock => mock.TryGetDataAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(QueryingDataResponse.Success(
                [
                    new NotifyData(NotifyMethods.Email)
                ]));

            const string processingErrorText = "HTTP Bad Request";
            mockedNotifyScenario
                .Setup(mock => mock.ProcessDataAsync(
                    It.IsAny<NotificationEvent>(),
                    It.IsAny<IReadOnlyCollection<NotifyData>>()))
                .ReturnsAsync(ProcessingDataResponse.Failure(processingErrorText));
            
            this._mockedResolver
                .Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(mockedNotifyScenario.Object);
            
            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 1);

                Assert.That(result.Status, Is.EqualTo(ProcessingStatus.Failure));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", ApiResources.Processing_ERROR_Scenario_NotificationNotSent
                        .Replace("{0}", processingErrorText))
                    .Replace("{1}", s_validNotification)));
            });
        }

        [TestCase(true)]
        [TestCase(false)]  // Every package had already been sent before (#247)
        public async Task ProcessAsync_Success_ProcessData_ReturnsSent_OnlyWhenSomethingWasSent(bool isSent)
        {
            // Arrange
            var mockedNotifyScenario = new Mock<INotifyScenario>(MockBehavior.Strict);
            mockedNotifyScenario
                .Setup(mock => mock.TryGetDataAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(QueryingDataResponse.Success(
                [
                    new NotifyData(NotifyMethods.Email)
                ]));

            mockedNotifyScenario
                .Setup(mock => mock.ProcessDataAsync(
                    It.IsAny<NotificationEvent>(),
                    It.IsAny<IReadOnlyCollection<NotifyData>>()))
                .ReturnsAsync(ProcessingDataResponse.Success(isSent));
            
            this._mockedResolver
                .Setup(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()))
                .ReturnsAsync(mockedNotifyScenario.Object);
            
            // Act
            ProcessingResult result = await this._processor.ProcessAsync(s_validNotification);

            // Assert
            Assert.Multiple(() =>
            {
                VerifyMethodsCalls(1, 1, 1);

                Assert.That(result.Status, Is.EqualTo(isSent ? ProcessingStatus.Sent : ProcessingStatus.Success));
                Assert.That(result.Description, Is.EqualTo(CommonResources.Response_Processing_STATUS_NotificationOperation
                    .Replace("{0}", isSent
                        ? ApiResources.Processing_SUCCESS_Scenario_NotificationSent
                        : ApiResources.Processing_SUCCESS_Scenario_NotificationAlreadySent)
                    .Replace("{1}", s_validNotification)));
            });
        }
        #endregion

        #region Verify
        private void VerifyMethodsCalls(int deserializeInvokeCount, int validateInvokeCount, int determineScenarioInvokeCount)
        {
            this._mockedSerializer
                .Verify(mock => mock.Deserialize<NotificationEvent>(
                        It.IsAny<object>()),
                    Times.Exactly(deserializeInvokeCount));

            this._mockedValidator
                .Verify(mock => mock.Validate(
                        ref It.Ref<NotificationEvent>.IsAny),
                    Times.Exactly(validateInvokeCount));

            this._mockedResolver
                .Verify(mock => mock.DetermineScenarioAsync(
                    It.IsAny<NotificationEvent>()),
                Times.Exactly(determineScenarioInvokeCount));
        }
        #endregion
    }
}