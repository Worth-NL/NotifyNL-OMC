// © 2024, Worth Systems.

using NUnit.Framework;
using ZgwModels.Enums;
using ZgwModels.Extensions;
using ZgwModels.Mapping.Enums.NotifyNL;

namespace ZgwModels.Tests.Unit.Extensions
{
    [TestFixture]
    public sealed class DeliveryStatusesExtensionsTests
    {
        #region ConvertToFeedbackStatus
        // Success
        [TestCase(DeliveryStatuses.Delivered, FeedbackTypes.Success)]
        // Failures
        [TestCase(DeliveryStatuses.PermanentFailure, FeedbackTypes.Failure)]
        [TestCase(DeliveryStatuses.TemporaryFailure, FeedbackTypes.Failure)]
        [TestCase(DeliveryStatuses.TechnicalFailure, FeedbackTypes.Failure)]
        // Letter-only, and the one a precompiled PDF actually fails with - it has to register a
        // failed contactmoment like any other failure, not be ignored as an unknown status.
        [TestCase(DeliveryStatuses.ValidationFailed, FeedbackTypes.Failure)]
        [TestCase(DeliveryStatuses.VirusScanFailed, FeedbackTypes.Failure)]
        // Info
        [TestCase(DeliveryStatuses.Created, FeedbackTypes.Info)]
        [TestCase(DeliveryStatuses.Sending, FeedbackTypes.Info)]
        [TestCase(DeliveryStatuses.Pending, FeedbackTypes.Info)]
        [TestCase(DeliveryStatuses.Sent, FeedbackTypes.Info)]
        [TestCase(DeliveryStatuses.Accepted, FeedbackTypes.Info)]
        [TestCase(DeliveryStatuses.Received, FeedbackTypes.Info)]
        [TestCase(DeliveryStatuses.Cancelled, FeedbackTypes.Info)]
        public void ConvertToNotifyStatus_ForValidEnum_ReturnsExpectedConvertedValue(DeliveryStatuses testStartValue, FeedbackTypes expectedEndValue)
        {
            // Act
            FeedbackTypes actualValue = testStartValue.ConvertToFeedbackStatus();

            // Assert
            Assert.That(actualValue, Is.EqualTo(expectedEndValue));
        }

        [TestCase(DeliveryStatuses.Unknown, FeedbackTypes.Unknown)]
        [TestCase((DeliveryStatuses)666, FeedbackTypes.Unknown)]
        public void ConvertToNotifyStatus_ForInvalidEnum_ReturnsExpectedConvertedValue(DeliveryStatuses testStartValue, FeedbackTypes expectedEndValue)
        {
            // Act
            FeedbackTypes actualValue = testStartValue.ConvertToFeedbackStatus();

            // Assert
            Assert.That(actualValue, Is.EqualTo(expectedEndValue));
        }
        #endregion
    }
}