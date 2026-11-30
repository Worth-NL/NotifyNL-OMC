// © 2024, Worth Systems.

using Common.Settings.Configuration;
using Common.Tests.Utilities._TestHelpers;
using EventsHandler.Exceptions;
using EventsHandler.Properties;
using EventsHandler.Services.DataProcessing.Models.Responses;
using EventsHandler.Services.DataProcessing.Strategy.Base;
using EventsHandler.Services.DataProcessing.Strategy.Base.Interfaces;
using EventsHandler.Services.DataProcessing.Strategy.Implementations;
using EventsHandler.Services.DataProcessing.Strategy.Implementations.Cases;
using EventsHandler.Services.DataProcessing.Strategy.Implementations.Cases.Base;
using Moq;
using WebQueries.DataQuerying.Adapter.Interfaces;
using WebQueries.DataQuerying.Models.Responses;
using WebQueries.DataQuerying.Proxy.Interfaces;
using WebQueries.DataSending.Interfaces;
using WebQueries.DataSending.Models.DTOs;
using WebQueries.DataSending.Models.Reponses;
using WebQueries.Properties;
using ZgwModels.Enums;
using ZgwModels.Mapping.Enums.OpenKlant;
using ZgwModels.Mapping.Models.POCOs.NotificatieApi;
using ZgwModels.Mapping.Models.POCOs.OpenKlant;
using ZgwModels.Mapping.Models.POCOs.OpenZaak;

namespace EventsHandler.Tests.Unit.Services.DataProcessing.Strategy.Base
{
    [TestFixture]
    public sealed class BaseStrategyTests
    {
        private readonly Mock<IQueryContext> _mockedQueryContext = new(MockBehavior.Strict);
        private readonly Mock<IDataQueryService<NotificationEvent>> _mockedQueryService = new(MockBehavior.Strict);
        private readonly Mock<INotifyService<NotifyData>> _mockedNotifyService = new(MockBehavior.Strict);

        private OmcConfiguration _testConfiguration = null!;

        [OneTimeSetUp]
        public void TestsInitialize()
        {
            this._testConfiguration = ConfigurationHandler.GetOmcConfigurationWith(ConfigurationHandler.TestLoaderTypesSetup.ValidEnvironment_v2);
        }

        [TearDown]
        public void TestsReset()
        {
            this._mockedQueryContext.Reset();
            this._mockedQueryService.Reset();
            this._mockedNotifyService.Reset();

            this._getDataVerified = false;
            this._processDataVerified = false;
        }

        [OneTimeTearDown]
        public void TestsCleanup()
        {
            this._testConfiguration.Dispose();
        }

        #region Test data
        private const string TestEmailAddress = "test@email.com";
        private const string TestPhoneNumber = "911";
        private const string CaseId = "ZAAK-2024-00000000001";
        #endregion

        #region TryGetDataAsync()
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Email)]
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Sms)]
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Letter)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Email)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Sms)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Letter)]
        public void TryGetDataAsync_NotWhitelisted_ThrowsAbortedNotifyingException(Type scenarioType, DistributionChannels testNotifyMethod)
        {
            // Arrange
            GetNewMockedServices_TryGetData(testNotifyMethod, false, true);

            INotifyScenario scenario = ArrangeSpecificScenario(scenarioType);

            // TODO: Rewrite to check failures
            // Act & Assert
            Assert.Multiple(() =>
            {
                AbortedNotifyingException? exception =
                    Assert.ThrowsAsync<AbortedNotifyingException>(() => scenario.TryGetDataAsync(default));

                string expectedErrorMessage = ApiResources.Processing_ABORT_DoNotSendNotification_Whitelist_CaseTypeId
                    .Replace("{0}", "4")
                    // Get substring
                    [..(ApiResources.Processing_ABORT_DoNotSendNotification_Whitelist_CaseTypeId.Length -
                        ApiResources.Processing_ABORT_DoNotSendNotification_Whitelist_CaseTypeId.IndexOf("{1}", StringComparison.Ordinal))];

                Assert.That(exception?.Message.StartsWith(expectedErrorMessage), Is.True);
                Assert.That(exception?.Message.EndsWith(ApiResources.Processing_ABORT), Is.True);
                
                VerifyNewGetDataMethodCalls(1, 0, 0, 0);
            });
        }

        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Email)]  // NOTE: USER_WHITELIST_ZAAKCLOSE_IDS has set wildcard "*" in mocked settings
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Sms)]    // NOTE: USER_WHITELIST_ZAAKCLOSE_IDS has set wildcard "*" in mocked settings
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Letter)] // NOTE: USER_WHITELIST_ZAAKCLOSE_IDS has set wildcard "*" in mocked settings

        public async Task TryGetDataAsync_EverythingIsAllowed_ReturnsSuccess(Type scenarioType, DistributionChannels testNotifyMethod)
        {
            // Arrange
            GetNewMockedServices_TryGetData(testNotifyMethod, false, true);

            INotifyScenario scenario = ArrangeSpecificScenario(scenarioType);
            
            // Act
            QueryingDataResponse actualResult = await scenario.TryGetDataAsync(default);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResult.IsSuccess, Is.True);
                Assert.That(actualResult.Message, Is.EqualTo(QueryResources.Response_QueryingData_SUCCESS_DataRetrieved));
                Assert.That(actualResult.Content, Has.Count.EqualTo(1));

                VerifyNewGetDataMethodCalls(1, 0, 1, 1);
            });
        }

        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.None)]
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Unknown)]
        [TestCase(typeof(CaseCreatedScenario), (DistributionChannels)(-1))]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.None)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Unknown)]
        [TestCase(typeof(CaseStatusUpdatedScenario), (DistributionChannels)(-1))]
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.None)]
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Unknown)]
        [TestCase(typeof(CaseClosedScenario), (DistributionChannels)(-1))]
        public async Task TryGetDataAsync_Whitelisted_InformSetToTrue_WithUnknownNotifyMethod_ReturnsFailure(Type scenarioType, DistributionChannels invalidDistributionChannel)
        {
            // Arrange
            GetNewMockedServices_TryGetData(
                invalidDistributionChannel, true, true);

            INotifyScenario scenario = CreateScenario(scenarioType);

            // Act
            QueryingDataResponse actualResult = await scenario.TryGetDataAsync(default);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResult.IsSuccess, Is.False);
                Assert.That(actualResult.Message, Is.EqualTo(QueryResources.Response_QueryingData_ERROR_NotificationMethodMissing));
                Assert.That(actualResult.Content, Has.Count.EqualTo(0));

                VerifyNewGetDataMethodCalls(1, 0, 1, 1);
            });
        }
        
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Email, NotifyMethods.Email, 1, TestEmailAddress)]
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Sms, NotifyMethods.Sms, 1, TestPhoneNumber)]
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Letter, NotifyMethods.Letter, 1, "")]
        [TestCase(typeof(CaseCreatedScenario), DistributionChannels.Both, null, 2, TestEmailAddress + TestPhoneNumber)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Email, NotifyMethods.Email, 1, TestEmailAddress)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Sms, NotifyMethods.Sms, 1, TestPhoneNumber)]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Letter, NotifyMethods.Letter, 1, "")]
        [TestCase(typeof(CaseStatusUpdatedScenario), DistributionChannels.Both, null, 2, TestEmailAddress + TestPhoneNumber)]
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Email, NotifyMethods.Email, 1, TestEmailAddress)]
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Sms, NotifyMethods.Sms, 1, TestPhoneNumber)]
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Letter, NotifyMethods.Letter, 1, "")]
        [TestCase(typeof(CaseClosedScenario), DistributionChannels.Both, null, 2, TestEmailAddress + TestPhoneNumber)]
        public async Task TryGetDataAsync_Whitelisted_InformSetToTrue_WithValidNotifyMethod_Single_ReturnsSuccess(
            Type scenarioType, DistributionChannels testDistributionChannel, NotifyMethods? expectedNotificationMethod, int notifyDataCount, string expectedContactDetails)
        {
            // Arrange
            GetNewMockedServices_TryGetData(
                testDistributionChannel, true, true);

            INotifyScenario scenario = CreateScenario(scenarioType);

            // Act
            QueryingDataResponse actualResult = await scenario.TryGetDataAsync(default);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResult.IsSuccess, Is.True);
                Assert.That(actualResult.Message, Is.EqualTo(QueryResources.Response_QueryingData_SUCCESS_DataRetrieved));
                Assert.That(actualResult.Content, Has.Count.EqualTo(notifyDataCount));

                string contactDetails;

                if (testDistributionChannel == DistributionChannels.Both)
                {
                    NotifyData firstResult = actualResult.Content.First();
                    Assert.That(firstResult.NotificationMethod, Is.EqualTo(NotifyMethods.Email));
                    Assert.That(firstResult.TemplateId, Is.EqualTo(
                        DetermineTemplateId(scenarioType, firstResult.NotificationMethod, this._testConfiguration)));

                    NotifyData secondResult = actualResult.Content.Last();
                    Assert.That(secondResult.NotificationMethod, Is.EqualTo(NotifyMethods.Sms));
                    Assert.That(secondResult.TemplateId, Is.EqualTo(
                        DetermineTemplateId(scenarioType, secondResult.NotificationMethod, this._testConfiguration)));

                    contactDetails = firstResult.ContactDetails + secondResult.ContactDetails;
                }
                else
                {
                    NotifyData onlyResult = actualResult.Content.First();
                    Guid fetchedTemplateId = DetermineTemplateId(scenarioType, onlyResult.NotificationMethod,
                        this._testConfiguration);
                    Assert.That(onlyResult.NotificationMethod, Is.EqualTo(expectedNotificationMethod!.Value));
                    Assert.That(onlyResult.TemplateId, Is.EqualTo(fetchedTemplateId));

                    contactDetails = onlyResult.ContactDetails;
                }

                Assert.That(contactDetails, Is.EqualTo(expectedContactDetails));

                VerifyNewGetDataMethodCalls(1, 0, 1, 1);
            });
        }

        [Test]
        public void TryGetDataAsync_ForNotImplementedScenario_ThrowsNotImplementedException()
        {
            // Arrange
            INotifyScenario scenario = ArrangeSpecificScenario<NotImplementedScenario>();

            // Act & Assert
            Assert.Multiple(() =>
            {
                Assert.ThrowsAsync<NotImplementedException>(() => scenario.TryGetDataAsync(default));

                VerifyGetDataMethodCalls(0, 0, 0, 0);
            });
        }
        #endregion

        // TODO: Add GetPersonalization tests

        #region ProcessDataAsync()
        [TestCase(false, false, false)]  // Both had already been sent before (#247): nothing new, answered with 202
        [TestCase(true, false, true)]    // One of the two is new: answered with 201 (#277)
        [TestCase(true, true, true)]
        public async Task ProcessDataAsync_SendsEmailAndSms_IsSentOnlyWhenOneOfThemWasNew(bool isEmailNew, bool isSmsNew, bool expectedIsSent)
        {
            // Arrange
            NotifyData emailData = new(NotifyMethods.Email);
            NotifyData smsData = new(NotifyMethods.Sms);

            this._mockedNotifyService.Setup(mock => mock.SendEmailAsync(emailData))
                .ReturnsAsync(isEmailNew ? NotifySendResponse.Success() : NotifySendResponse.AlreadySent());
            this._mockedNotifyService.Setup(mock => mock.SendSmsAsync(smsData))
                .ReturnsAsync(isSmsNew ? NotifySendResponse.Success() : NotifySendResponse.AlreadySent());

            INotifyScenario scenario = ArrangeSpecificScenario(typeof(CaseCreatedScenario));

            // Act
            ProcessingDataResponse actualResponse = await scenario.ProcessDataAsync(default, [emailData, smsData]);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResponse.IsSuccess, Is.True);
                Assert.That(actualResponse.IsSent, Is.EqualTo(expectedIsSent));
            });
        }

        [TestCase(typeof(CaseCreatedScenario))]
        [TestCase(typeof(CaseStatusUpdatedScenario))]
        [TestCase(typeof(CaseClosedScenario))]
        public async Task ProcessDataAsync_EmptyNotifyData_ReturnsFailure(Type scenarioType)
        {
            // Arrange
            GetMockedServices_ProcessData(
                isSendingSuccessful: true);

            INotifyScenario scenario = ArrangeSpecificScenario(scenarioType);

            // Act
            ProcessingDataResponse actualResponse = await scenario.ProcessDataAsync(default, []);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResponse.IsSuccess, Is.False);
                Assert.That(actualResponse.Message, Is.EqualTo(ApiResources.Processing_ERROR_Scenario_MissingNotifyData));

                VerifyProcessDataMethodCalls(0, 0, 0);
            });
        }

        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.None)]
        [TestCase(typeof(CaseCreatedScenario), (NotifyMethods)(-1))]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.None)]
        [TestCase(typeof(CaseStatusUpdatedScenario), (NotifyMethods)(-1))]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.None)]
        [TestCase(typeof(CaseClosedScenario), (NotifyMethods)(-1))]
        public async Task ProcessDataAsync_ValidNotifyData_InvalidNotifyMethod_ReturnsFailure(
            Type scenarioType, NotifyMethods invalidNotifyMethod)
        {
            // Arrange
            NotifyData testData = new(invalidNotifyMethod);

            GetMockedServices_ProcessData(
                isSendingSuccessful: true,
                testData);

            INotifyScenario scenario = ArrangeSpecificScenario(scenarioType);

            // Act
            ProcessingDataResponse actualResponse = await scenario.ProcessDataAsync(default, [testData]);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResponse.IsFailure, Is.True);
                Assert.That(actualResponse.Message, Is.EqualTo(QueryResources.Response_ProcessingData_ERROR_DeliveryMethodUnknown));

                VerifyProcessDataMethodCalls(0, 0, 0);
            });
        }

        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.Email, 1, 0, 0)]
        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.Sms, 0, 1, 0)]
        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.Letter, 0, 0, 1)]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.Email, 1, 0, 0)]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.Sms, 0, 1, 0)]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.Letter, 0, 0, 1)]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.Email, 1, 0, 0)]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.Sms, 0, 1, 0)]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.Letter, 0, 0, 1)]
        public async Task ProcessDataAsync_ValidNotifyData_ValidNotifyMethod_SendingFailed_ReturnsFailure(
            Type scenarioType, NotifyMethods testNotifyMethod, int sendEmailInvokeCount, int sendSmsInvokeCount, int sendLetterInvokeCount)
        {
            // Arrange
            NotifyData testData = new(testNotifyMethod);

            GetMockedServices_ProcessData(
                isSendingSuccessful: false,
                emailNotifyData:     testNotifyMethod == NotifyMethods.Email ? testData : null,
                smsNotifyData: testNotifyMethod == NotifyMethods.Sms ? testData : null,
                letterNotifyData: testNotifyMethod == NotifyMethods.Letter ? testData : null);

            INotifyScenario scenario = ArrangeSpecificScenario(scenarioType);

            // Act
            ProcessingDataResponse actualResponse = await scenario.ProcessDataAsync(default, [testData]);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResponse.IsFailure, Is.True);
                Assert.That(actualResponse.Message, Is.EqualTo(SimulatedNotifyExceptionMessage));

                VerifyProcessDataMethodCalls(sendEmailInvokeCount, sendSmsInvokeCount, sendLetterInvokeCount);
            });
        }

        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.Email, 1, 0, 0)]
        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.Sms, 0, 1, 0)]
        [TestCase(typeof(CaseCreatedScenario), NotifyMethods.Letter, 0, 0, 1)]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.Email, 1, 0, 0)]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.Sms, 0, 1, 0)]
        [TestCase(typeof(CaseStatusUpdatedScenario), NotifyMethods.Letter, 0, 0, 1)]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.Email, 1, 0, 0)]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.Sms, 0, 1, 0)]
        [TestCase(typeof(CaseClosedScenario), NotifyMethods.Letter, 0, 0, 1)]
        public async Task ProcessDataAsync_ValidNotifyData_ValidNotifyMethod_SendingSuccessful_ReturnsSuccess(
            Type scenarioType, NotifyMethods testNotifyMethod, int sendEmailInvokeCount, int sendSmsInvokeCount, int sendLetterInvokeCount)
        {
            // Arrange
            NotifyData testData = new(testNotifyMethod);

            GetMockedServices_ProcessData(
                isSendingSuccessful: true,
                emailNotifyData:     testNotifyMethod == NotifyMethods.Email ? testData : null,
                smsNotifyData: testNotifyMethod == NotifyMethods.Sms ? testData : null,
                letterNotifyData: testNotifyMethod == NotifyMethods.Letter ? testData : null);

            INotifyScenario scenario = ArrangeSpecificScenario(scenarioType);

            // Act
            ProcessingDataResponse actualResponse = await scenario.ProcessDataAsync(default, [testData]);

            // Assert
            Assert.Multiple(() =>
            {
                Assert.That(actualResponse.IsSuccess, Is.True);
                Assert.That(actualResponse.Message, Is.EqualTo(ApiResources.Processing_SUCCESS_Scenario_DataProcessed));

                VerifyProcessDataMethodCalls(sendEmailInvokeCount, sendSmsInvokeCount, sendLetterInvokeCount);
            });
        }
        #endregion

        #region Setup
        private INotifyScenario ArrangeSpecificScenario<TScenario>()
            where TScenario : class
        {
            return ArrangeSpecificScenario(typeof(TScenario));
        }

        private INotifyScenario ArrangeSpecificScenario(Type scenarioType)
        {
            return (BaseScenario)Activator.CreateInstance(scenarioType,
                this._testConfiguration, this._mockedQueryService.Object, this._mockedNotifyService.Object)!;
        }

        private INotifyScenario CreateScenario(
            Type scenarioType)
        {
            var scenario = (INotifyScenario)Activator.CreateInstance(scenarioType,
                this._testConfiguration,
                this._mockedQueryService.Object, this._mockedNotifyService.Object)!;

            if (scenario is BaseCaseScenario baseScenario)
            {
                var caseStatusType = new CaseStatusType
                {
                    Identification = scenario switch
                    {
                        CaseCreatedScenario => "1",
                        CaseStatusUpdatedScenario => "2",
                        CaseClosedScenario => "3",
                        _ => "Unknown"
                    },
                    IsNotificationExpected = true,
                    IsFinalStatus = scenario is CaseClosedScenario,
                    SerialNumber = scenario switch
                    {
                        CaseCreatedScenario => 1,
                        CaseStatusUpdatedScenario => 2,
                        CaseClosedScenario => 3,
                        _ => 0
                    }
                };

                baseScenario.SetCaseStatusType(caseStatusType);
            }

            return scenario;
        }

        // Might be used in future tests
        //private void GetMockedServices_TryGetData(
        //    DistributionChannels testDistributionChannel, bool isCaseTypeIdWhitelisted, bool isNotificationExpected)
        //{
        //    // IQueryContext
        //    this._mockedQueryContext
        //        .Setup(mock => mock.GetLastCaseTypeAsync(
        //            It.IsAny<CaseStatuses?>()))
        //        .ReturnsAsync(new CaseType
        //        {
        //            Identification = isCaseTypeIdWhitelisted ? "1" : "4",
        //            IsNotificationExpected = isNotificationExpected
        //        });
            
        //    this._mockedQueryContext
        //        .Setup(mock => mock.GetCaseStatusesAsync(
        //            It.IsAny<Uri?>()))
        //        .ReturnsAsync(new CaseStatuses());

        //    this._mockedQueryContext
        //        .Setup(mock => mock.GetPartyDataAsync(
        //            It.IsAny<Uri?>(),
        //            It.IsAny<string?>(),
        //            It.IsAny<string?>()))
        //        .ReturnsAsync(new CommonPartyData
        //        {
        //            Name = "Alice",
        //            SurnamePrefix = "van",
        //            Surname = "Wonderland",
        //            DistributionChannel = testDistributionChannel,
        //            EmailAddress = TestEmailAddress,
        //            TelephoneNumber = TestPhoneNumber
        //        });
            
        //    this._mockedQueryContext
        //        .Setup(mock => mock.GetCaseAsync(
        //            It.IsAny<Uri?>()))
        //        .ReturnsAsync(new Case
        //        {
        //            Identification = CaseId
        //        });
            
        //    // IDataQueryService
        //    this._mockedQueryService
        //        .Setup(mock => mock.From(
        //            It.IsAny<NotificationEvent>()))
        //        .Returns(this._mockedQueryContext.Object);
        //}

        private void GetNewMockedServices_TryGetData(
            DistributionChannels testDistributionChannel, bool isCaseTypeIdWhitelisted, bool isNotificationExpected)
        {
            // IQueryContext
            this._mockedQueryContext
                .Setup(mock => mock.GetCaseStatusTypeAsync(
                    It.IsAny<Uri>()))
                .ReturnsAsync(new CaseStatusType
                {
                    Identification = isCaseTypeIdWhitelisted ? "1" : "4",
                    IsNotificationExpected = isNotificationExpected
                });

            this._mockedQueryContext
                .Setup(mock => mock.GetCaseStatusAsync(
                    It.IsAny<Uri>()))
                .ReturnsAsync(new CaseStatus());

            this._mockedQueryContext
                .Setup(mock => mock.GetPartyDataAsync(
                    It.IsAny<Uri?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>()))
                .ReturnsAsync(new CommonPartyData
                {
                    Name = "Alice",
                    SurnamePrefix = "van",
                    Surname = "Wonderland",
                    DistributionChannel = testDistributionChannel,
                    EmailAddress = TestEmailAddress,
                    TelephoneNumber = TestPhoneNumber
                });

            this._mockedQueryContext
                .Setup(mock => mock.GetCaseAsync(
                    It.IsAny<Uri?>()))
                .ReturnsAsync(new Case
                {
                    Identification = CaseId
                });

            // IDataQueryService
            this._mockedQueryService
                .Setup(mock => mock.From(
                    It.IsAny<NotificationEvent>()))
                .Returns(this._mockedQueryContext.Object);
        }

        private const string SimulatedNotifyExceptionMessage = "Some NotifyClientException";

        private void GetMockedServices_ProcessData(
            bool isSendingSuccessful, NotifyData? emailNotifyData = default, NotifyData? smsNotifyData = default, NotifyData? letterNotifyData = default)
        {
            // INotifyService
            this._mockedNotifyService.Setup(mock => mock.SendEmailAsync(emailNotifyData ?? It.IsAny<NotifyData>()))
                .ReturnsAsync(isSendingSuccessful ? NotifySendResponse.Success() : NotifySendResponse.Failure(SimulatedNotifyExceptionMessage));

            this._mockedNotifyService.Setup(mock => mock.SendSmsAsync(smsNotifyData ?? It.IsAny<NotifyData>()))
                .ReturnsAsync(isSendingSuccessful ? NotifySendResponse.Success() : NotifySendResponse.Failure(SimulatedNotifyExceptionMessage));

            this._mockedNotifyService.Setup(mock => mock.SendLetterAsync(letterNotifyData ?? It.IsAny<NotifyData>()))
                .ReturnsAsync(isSendingSuccessful ? NotifySendResponse.Success() : NotifySendResponse.Failure(SimulatedNotifyExceptionMessage));
        }

        private static Guid DetermineTemplateId<TStrategy>(TStrategy strategy, NotifyMethods notifyMethod, OmcConfiguration configuration)
            where TStrategy : Type
        {
            return strategy.Name switch
            {
                nameof(CaseCreatedScenario) =>
                    notifyMethod switch
                    {
                        NotifyMethods.Email => configuration.Notify.TemplateId.Email.ZaakCreate(),
                        NotifyMethods.Sms => configuration.Notify.TemplateId.Sms.ZaakCreate(),
                        NotifyMethods.Letter => configuration.Notify.TemplateId.Letter.ZaakCreate(),
                        _ => Guid.Empty
                    },

                nameof(CaseStatusUpdatedScenario) =>
                    notifyMethod switch
                    {
                        NotifyMethods.Email => configuration.Notify.TemplateId.Email.ZaakUpdate(),
                        NotifyMethods.Sms => configuration.Notify.TemplateId.Sms.ZaakUpdate(),
                        NotifyMethods.Letter => configuration.Notify.TemplateId.Letter.ZaakUpdate(),
                        _ => Guid.Empty
                    },

                nameof(CaseClosedScenario) =>
                    notifyMethod switch
                    {
                        NotifyMethods.Email => configuration.Notify.TemplateId.Email.ZaakClose(),
                        NotifyMethods.Sms => configuration.Notify.TemplateId.Sms.ZaakClose(),
                        NotifyMethods.Letter => configuration.Notify.TemplateId.Letter.ZaakClose(),
                        _ => Guid.Empty
                    },

                _ => Guid.Empty
            };
        }
        #endregion

        #region Verify
        private bool _getDataVerified;
        private bool _processDataVerified;

        private void VerifyGetDataMethodCalls(int fromInvokeCount, int getCaseTypeInvokeCount, int getPartyInvokeCount, int getCaseInvokeCount)
        {
            if (this._getDataVerified)
            {
                return;
            }
            
            // IDataQueryService
            this._mockedQueryService
                .Verify(mock => mock.From(
                    It.IsAny<NotificationEvent>()),
                Times.Exactly(fromInvokeCount));

            // IQueryContext
            this._mockedQueryContext  // Dependent queries
                .Verify(mock => mock.GetLastCaseTypeAsync(
                    It.IsAny<CaseStatuses?>()),
                Times.Exactly(getCaseTypeInvokeCount));
            this._mockedQueryContext
                .Verify(mock => mock.GetCaseStatusesAsync(
                    It.IsAny<Uri?>()),
                Times.Exactly(getCaseTypeInvokeCount));

            this._mockedQueryContext
                .Verify(mock => mock.GetPartyDataAsync(
                    It.IsAny<Uri?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>()),
                Times.Exactly(getPartyInvokeCount));

            this._mockedQueryContext
                .Verify(mock => mock.GetCaseAsync(
                    It.IsAny<Uri?>()),
                Times.Exactly(getCaseInvokeCount));

            this._getDataVerified = true;

            VerifyProcessDataMethodCalls(0, 0, 0);
        }

        private void VerifyNewGetDataMethodCalls(int fromInvokeCount, int getCaseTypeInvokeCount, int getPartyInvokeCount, int getCaseInvokeCount)
        {
            if (this._getDataVerified)
            {
                return;
            }

            // IDataQueryService
            this._mockedQueryService
                .Verify(mock => mock.From(
                        It.IsAny<NotificationEvent>()),
                    Times.Exactly(fromInvokeCount));

            // IQueryContext
            this._mockedQueryContext  // Dependent queries
                .Verify(mock => mock.GetCaseStatusTypeAsync(
                        It.IsAny<Uri>()),
                    Times.Exactly(getCaseTypeInvokeCount));
            this._mockedQueryContext
                .Verify(mock => mock.GetCaseStatusAsync(
                        It.IsAny<Uri>()),
                    Times.Exactly(getCaseTypeInvokeCount));

            this._mockedQueryContext
                .Verify(mock => mock.GetPartyDataAsync(
                        It.IsAny<Uri?>(),
                        It.IsAny<string?>(),
                        It.IsAny<string?>()),
                    Times.Exactly(getPartyInvokeCount));

            this._mockedQueryContext
                .Verify(mock => mock.GetCaseAsync(
                        It.IsAny<Uri?>()),
                    Times.Exactly(getCaseInvokeCount));

            this._getDataVerified = true;

            VerifyProcessDataMethodCalls(0, 0, 0);
        }

        private void VerifyProcessDataMethodCalls(int sendEmailInvokeCount, int sendSmsInvokeCount, int sendLetterInvokeCount)
        {
            if (this._processDataVerified)
            {
                return;
            }
            
            // INotifyService
            this._mockedNotifyService
                .Verify(mock => mock.SendEmailAsync(
                    It.IsAny<NotifyData>()),
                Times.Exactly(sendEmailInvokeCount));
            
            this._mockedNotifyService
                .Verify(mock => mock.SendSmsAsync(
                    It.IsAny<NotifyData>()),
                Times.Exactly(sendSmsInvokeCount));

            this._mockedNotifyService
                .Verify(mock => mock.SendLetterAsync(
                        It.IsAny<NotifyData>()),
                    Times.Exactly(sendLetterInvokeCount));

            this._processDataVerified = true;

            VerifyGetDataMethodCalls(0, 0, 0, 0);
        }
        #endregion
    }
}