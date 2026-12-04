// © 2024, Worth Systems.

using NUnit.Framework;
using WebQueries.DataSending.Models.Reponses;

namespace WebQueries.Tests.Unit.DataSending.Models
{
    [TestFixture]
    public sealed class NotifySendResponseTests
    {
        private const string TestError = "Something went wrong sending to Notify";

        #region Success()
        [Test]
        public void Success_IsSuccess_IsTrue()
        {
            NotifySendResponse result = NotifySendResponse.Success();
            Assert.That(result.IsSuccess, Is.True);
        }

        [Test]
        public void Success_IsFailure_IsFalse()
        {
            NotifySendResponse result = NotifySendResponse.Success();
            Assert.That(result.IsFailure, Is.False);
        }

        [Test]
        public void Success_Error_IsEmpty()
        {
            NotifySendResponse result = NotifySendResponse.Success();
            Assert.That(result.Error, Is.Empty);
        }
        #endregion

        #region Failure(string)
        [Test]
        public void Failure_IsSuccess_IsFalse()
        {
            NotifySendResponse result = NotifySendResponse.Failure(TestError);
            Assert.That(result.IsSuccess, Is.False);
        }

        [Test]
        public void Failure_IsFailure_IsTrue()
        {
            NotifySendResponse result = NotifySendResponse.Failure(TestError);
            Assert.That(result.IsFailure, Is.True);
        }

        [Test]
        public void Failure_Error_ContainsProvidedMessage()
        {
            NotifySendResponse result = NotifySendResponse.Failure(TestError);
            Assert.That(result.Error, Is.EqualTo(TestError));
        }
        #endregion

        #region IsInvalidEmailAddress (#283)
        [TestCase("Status code: 400. Error: {\"status_code\":400,\"errors\":[{\"error\":\"ValidationError\",\"message\":\"email_address Not a valid email address\"}]}")]
        [TestCase("email_address not a valid email address")]
        public void Failure_InvalidEmailAddress_IsRecognised(string error)
        {
            Assert.That(NotifySendResponse.Failure(error).IsInvalidEmailAddress, Is.True);
        }

        [TestCase("Status code: 400. Error: Can't send to this recipient using a team-only API key")]
        [TestCase("Status code: 400. Error: phone_number Not a valid phone number")]
        [TestCase("Status code: 429. Error: Exceeded rate limit for key type LIVE of 3000 requests per 60 seconds")]
        [TestCase(TestError)]
        public void Failure_OtherError_IsNoInvalidEmailAddress(string error)
        {
            Assert.That(NotifySendResponse.Failure(error).IsInvalidEmailAddress, Is.False);
        }

        [Test]
        public void Success_IsNoInvalidEmailAddress()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NotifySendResponse.Success().IsInvalidEmailAddress, Is.False);
                Assert.That(default(NotifySendResponse).IsInvalidEmailAddress, Is.False);
            });
        }
        #endregion

        #region Failure_Unknown()
        [Test]
        public void FailureUnknown_IsSuccess_IsFalse()
        {
            NotifySendResponse result = NotifySendResponse.Failure_Unknown();
            Assert.That(result.IsSuccess, Is.False);
        }

        [Test]
        public void FailureUnknown_IsFailure_IsTrue()
        {
            NotifySendResponse result = NotifySendResponse.Failure_Unknown();
            Assert.That(result.IsFailure, Is.True);
        }

        [Test]
        public void FailureUnknown_Error_IsNotEmpty()
        {
            NotifySendResponse result = NotifySendResponse.Failure_Unknown();
            Assert.That(result.Error, Is.Not.Empty);
        }
        #endregion

        #region IsFailure is inverse of IsSuccess
        [Test]
        public void IsFailure_IsAlwaysInverseOfIsSuccess_ForSuccess()
        {
            NotifySendResponse result = NotifySendResponse.Success();
            Assert.That(result.IsFailure, Is.EqualTo(!result.IsSuccess));
        }

        [Test]
        public void IsFailure_IsAlwaysInverseOfIsSuccess_ForFailure()
        {
            NotifySendResponse result = NotifySendResponse.Failure(TestError);
            Assert.That(result.IsFailure, Is.EqualTo(!result.IsSuccess));
        }
        #endregion
    }
}
